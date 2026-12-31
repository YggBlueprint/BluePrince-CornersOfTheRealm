using System;
using System.Collections.Generic;
using BluePrinceRooms;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using Il2CppPathologicalGames;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.Powers
{
    /// <summary>
    /// Corarica Realm Sigil Power — Permafrost Charter (Priority 45).
    /// Once per day while Corarica is equipped, opens native Blueprint Map targeting using the
    /// snowflake-sealed Corarica scroll (`corarica.png`) as the pointer. Clicking any drafted
    /// non-permanent Manor room freezes it in frost for tomorrow:
    ///   1. Immediately drapes the base game's Freezer Frost asset (`/__SYSTEM/HUD/ICE OVERLAY/IceOverlay`)
    ///      over that room's `Map Tile N` on Layer 5 (visible across all Blueprint &amp; Drafting maps).
    ///   2. Persists the sealed room's engine, prefab, tile coordinate, and yaw in per-slot save state.
    ///   3. On the next dawn (1 day only, unless sealed again), spawns that room in place on its exact
    ///      tile like a temporary 1-day Foundation—synced with THE GRID, Map Tile, Rooms in House,
    ///      lights/paintings, and adjacent doors (without the Frost overlay, which is reserved for
    ///      rooms sealed today).
    /// </summary>
    public sealed class CoraricaPermafrost : IExpansionModule, ISigilPower
    {
        public string Name => "Corarica Permafrost Charter";
        public int Priority => 45;

        public RealmId Realm => RealmId.Corarica;
        public string ShortSummary =>
            "Once per day, stamp a drafted room upon the Blueprint with the Corarica scroll to freeze it in place until tomorrow.";
        public bool HasDirectActivation => true;
        public string ActivationButtonLabel => "Seal Room in Frost";

        private static readonly Vector3 OuterRoomPos = new Vector3(-33.7815f, -1.328f, 10.1183f);
        private const string FrostOverlayChildName = "CotR_Corarica_FrostOverlay";
        private const int MapTileLayer = 5;

        private sealed class DraftedRoomCandidate
        {
            public string DisplayName;
            public string EngineName;
            public string PrefabName;
            public string Coord;
            public int Col;
            public int Rank;
            public int Yaw;
            public Transform RoomTransform;
        }

        private static CoraricaPermafrost _instance;

        private readonly List<DraftedRoomCandidate> _candidates = new List<DraftedRoomCandidate>();
        private readonly List<GameObject> _spawnedFrostOverlays = new List<GameObject>();

        private int _usesRemainingToday = 1;
        private readonly List<string> _sealedTodayCoords = new List<string>(2);
        private string _sealedTodayDisplayName = "";
        private string _sealedTodayCoord = "";

        private bool _awaitingDayResolution;
        private float _nextDayPollAt;
        private float _dayPollUntil;

        private bool _pendingMorningSpawn;
        private float _morningSpawnAt;
        private int _morningSpawnAttempts;

        private bool _pendingPostSpawnRefresh;
        private int _postSpawnRefreshFrame;
        private bool _pendingUpgradeSync;
        private float _upgradeSyncAt;

        // Defer preserved room root `Begin` FSM events until vanilla PLAN PICKER finishes its dawn
        // chain (5s State 1 wait -> upgrades -> 2s Axed Room 1 wait -> Axed Room 1..3 -> Repellent).
        // Rooms like The Pool, Greenhouse, Throne Room (ascended), Pool Hall, and Her Ladyship's Chamber
        // immediately send Global Transition events to PLAN PICKER on `Begin`, which otherwise yanks
        // PLAN PICKER into a dead-end state and silently aborts Axed Room 1..3 for the entire day!
        private readonly List<GameObject> _pendingBeginRooms = new List<GameObject>(2);
        private float _nextBeginPollAt;
        private float _beginFallbackDeadline;

        private readonly List<(GameObject RoomGo, int TileIdx, GameObject EngineGo, int Yaw)> _preservedSpawnedRooms =
            new List<(GameObject, int, GameObject, int)>(2);
        private readonly List<Transform> _preservedRoomTfs = new List<Transform>(2);
        private GameObject _preservedRoomGo;
        private Transform _preservedRoomTf;
        private int _preservedTileIdx;
        private string _preservedDisplayName = "";
        private string _preservedEngineName = "";
        private string _preservedCoord = "";

        private GameObject _cachedTheGrid;
        private GameObject _cachedIceOverlayTemplate;

        public static int UsesRemainingToday => _instance != null ? Math.Max(0, _instance._usesRemainingToday) : 0;

        public static void GrantMandateBonusUseToday()
        {
            if (_instance == null) return;
            _instance._usesRemainingToday++;
            ExpansionCore.DebugInfo($"[CoraricaPermafrost] Mandate of the Realms -> +1 room freeze use ({_instance._usesRemainingToday} remaining today).");
        }

        public static bool IsPreservedRoomTransform(Transform ch)
        {
            if (ch == null || _instance == null)
                return false;
            if (_instance._preservedRoomTf != null && ch == _instance._preservedRoomTf)
                return true;
            for (int i = 0; i < _instance._preservedRoomTfs.Count; i++)
                if (_instance._preservedRoomTfs[i] == ch)
                    return true;
            return false;
        }

        internal static void CaptureQuickSave(QuickSave.PowersQuickSaveData dst)
        {
            if (dst == null || _instance == null) return;
            dst.CoraricaUsesRemaining = _instance._usesRemainingToday;
            dst.CoraricaSealedTodayCoords = new List<string>(_instance._sealedTodayCoords);
            dst.CoraricaSealedTodayDisplayName = _instance._sealedTodayDisplayName ?? "";
            dst.CoraricaSealedTodayCoord = _instance._sealedTodayCoord ?? "";
            dst.CoraricaPreservedTileIndices = new List<int>(_instance._preservedSpawnedRooms.Count);
            for (int i = 0; i < _instance._preservedSpawnedRooms.Count; i++)
                dst.CoraricaPreservedTileIndices.Add(_instance._preservedSpawnedRooms[i].TileIdx);
            if (dst.CoraricaPreservedTileIndices.Count == 0 && _instance._preservedTileIdx > 0)
                dst.CoraricaPreservedTileIndices.Add(_instance._preservedTileIdx);
        }

        internal static void RestoreQuickSave(QuickSave.PowersQuickSaveData src)
        {
            if (src == null || _instance == null) return;
            _instance.ClearFrostOverlays();
            _instance._usesRemainingToday = Math.Max(0, src.CoraricaUsesRemaining);
            _instance._sealedTodayCoords.Clear();
            if (src.CoraricaSealedTodayCoords != null)
                _instance._sealedTodayCoords.AddRange(src.CoraricaSealedTodayCoords);
            _instance._sealedTodayDisplayName = src.CoraricaSealedTodayDisplayName ?? "";
            _instance._sealedTodayCoord = src.CoraricaSealedTodayCoord ?? "";

            // Re-attach map frost overlays for any rooms sealed earlier today
            for (int i = 0; i < _instance._sealedTodayCoords.Count; i++)
            {
                string coord = _instance._sealedTodayCoords[i];
                if (string.IsNullOrWhiteSpace(coord) || coord.Length < 2) continue;
                int col = char.ToUpperInvariant(coord[0]) - 'A';
                if (col < 0 || col > 4) continue;
                if (!int.TryParse(coord.Substring(1), out int oneBasedRank) || oneBasedRank < 1 || oneBasedRank > 9) continue;
                _instance.AttachBaseGameFrostOverlay((oneBasedRank - 1) * 5 + col + 1);
            }

            // Suppress duplicate morning spawn — QuickLoad's LayoutManager already restored all rooms!
            _instance._awaitingDayResolution = false;
            _instance._pendingMorningSpawn = false;
            _instance._pendingPostSpawnRefresh = false;
            _instance._pendingUpgradeSync = false;
            _instance._pendingBeginRooms.Clear();
            _instance._nextBeginPollAt = 0f;
            _instance._beginFallbackDeadline = 0f;
            ExpansionSceneCache.MarkPlanPickerDawnSetupComplete();

            // Re-link preserved room transforms so SigilManager.CheckDraftLock ignores preserved overnight rooms
            _instance._preservedSpawnedRooms.Clear();
            _instance._preservedRoomTfs.Clear();
            _instance._preservedRoomGo = null;
            _instance._preservedRoomTf = null;
            _instance._preservedTileIdx = 0;

            var pool = ExpansionSceneCache.GetRoomSpawnPools();
            if (src.CoraricaPreservedTileIndices != null && pool != null)
            {
                GetManorGridOrigin(out float originX, out float originZ);
                for (int i = 0; i < src.CoraricaPreservedTileIndices.Count; i++)
                {
                    int tileIdx = src.CoraricaPreservedTileIndices[i];
                    if (tileIdx < 1 || tileIdx > 45) continue;
                    int col = (tileIdx - 1) % 5;
                    int rank = (tileIdx - 1) / 5;
                    float targetX = originX + col * 10f;
                    float targetZ = originZ + rank * 10f;
                    for (int c = 0; c < pool.transform.childCount; c++)
                    {
                        var ch = pool.transform.GetChild(c);
                        if (ch == null || !ch.gameObject.activeInHierarchy) continue;
                        Vector3 pos = ch.position;
                        if (Mathf.Abs(pos.x - targetX) <= 2.5f && Mathf.Abs(pos.z - targetZ) <= 2.5f && pos.y > -4f)
                        {
                            _instance._preservedRoomTfs.Add(ch);
                            _instance._preservedSpawnedRooms.Add((ch.gameObject, tileIdx, null, 0));
                            if (_instance._preservedRoomTf == null)
                            {
                                _instance._preservedRoomTf = ch;
                                _instance._preservedRoomGo = ch.gameObject;
                                _instance._preservedTileIdx = tileIdx;
                            }
                            break;
                        }
                    }
                }
            }
        }

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
            ResetRuntimeState();
        }

        public void OnNewDay(int dayNumber)
        {
            ResetRuntimeState();
            // Do NOT evaluate on Frame 1 of scene load:
            // 1. On Continue from Main Menu, GameBridge.Day() can still be 0 until Easy Save finishes loading.
            // 2. On Call It A Day (Day N -> Day N+1 reload), Global Persistent Manager's `DAY` still holds
            //    yesterday's day N for a brief beat before the dawn FSM increments it to N+1!
            _awaitingDayResolution = true;
            _nextDayPollAt = Time.unscaledTime + 0.35f;
            _dayPollUntil = Time.unscaledTime + 15.0f;
        }

        private void ResetRuntimeState()
        {
            ClearFrostOverlays();
            _candidates.Clear();
            _usesRemainingToday = 1;
            _sealedTodayCoords.Clear();
            _sealedTodayDisplayName = "";
            _sealedTodayCoord = "";
            _awaitingDayResolution = false;
            _nextDayPollAt = 0f;
            _dayPollUntil = 0f;
            _pendingMorningSpawn = false;
            _morningSpawnAt = 0f;
            _morningSpawnAttempts = 0;
            _pendingPostSpawnRefresh = false;
            _postSpawnRefreshFrame = -1;
            _pendingUpgradeSync = false;
            _upgradeSyncAt = 0f;
            _pendingBeginRooms.Clear();
            _nextBeginPollAt = 0f;
            _beginFallbackDeadline = 0f;
            _preservedSpawnedRooms.Clear();
            _preservedRoomTfs.Clear();
            _preservedRoomGo = null;
            _preservedRoomTf = null;
            _preservedTileIdx = 0;
            _preservedDisplayName = "";
            _preservedEngineName = "";
            _preservedCoord = "";
            _cachedTheGrid = null;
            _cachedIceOverlayTemplate = null;
        }

        private void EvaluatePendingOvernightFreeze(int dayNumber)
        {
            var save = ExpansionSaveState.Current;
            if (save == null || string.IsNullOrWhiteSpace(save.CoraricaFrozenEngineName) || save.CoraricaFrozenOnDay <= 0)
                return;

            if (save.CoraricaFrozenCol < 0 || save.CoraricaFrozenCol > 4 ||
                save.CoraricaFrozenRank < 0 || save.CoraricaFrozenRank > 8)
            {
                ClearSavedFreezeData();
                return;
            }

            // Expire once the preserved day has passed (strictly 1-day Foundation unless re-sealed)
            if (save.CoraricaPreservedForDay > 0 && dayNumber > save.CoraricaPreservedForDay)
            {
                ExpansionCore.DebugInfo($"[CoraricaPermafrost] Day {dayNumber}: previous frozen room '{save.CoraricaFrozenRoomName}' (preserved for Day {save.CoraricaPreservedForDay}) has thawed.");
                ClearSavedFreezeData();
                return;
            }

            // Preserve on the next day (or same preserved day if day was reloaded)
            if (dayNumber > save.CoraricaFrozenOnDay ||
                (save.CoraricaPreservedForDay > 0 && dayNumber == save.CoraricaPreservedForDay))
            {
                if (save.CoraricaPreservedForDay != dayNumber)
                {
                    save.CoraricaPreservedForDay = dayNumber;
                    ExpansionSaveState.Save();
                }

                _pendingMorningSpawn = true;
                _morningSpawnAt = Time.unscaledTime + 0.45f;
                _morningSpawnAttempts = 0;
                ExpansionCore.DebugInfo(
                    $"[CoraricaPermafrost] Day {dayNumber}: scheduling preserved room '{save.CoraricaFrozenRoomName}' " +
                    $"(sealed on Day {save.CoraricaFrozenOnDay}) for morning placement.");
            }
        }

        private static void ClearSavedFreezeData()
        {
            var save = ExpansionSaveState.Current;
            if (save == null) return;
            save.CoraricaFrozenRoomName = "";
            save.CoraricaFrozenEngineName = "";
            save.CoraricaFrozenCol = -1;
            save.CoraricaFrozenRank = -1;
            save.CoraricaFrozenYaw = 0;
            save.CoraricaFrozenOnDay = 0;
            save.CoraricaPreservedForDay = 0;
            save.CoraricaExtraFrozenRooms?.Clear();
            ExpansionSaveState.Save();
        }

        public void OnUpdate()
        {
            // Zero per-frame cost during normal gameplay once today's morning check & restore are done
            if (!_awaitingDayResolution && !_pendingMorningSpawn && !_pendingPostSpawnRefresh &&
                !_pendingUpgradeSync && _pendingBeginRooms.Count == 0)
                return;

            if (GridManager.Instance == null || BluePrinceFramework.Persistence.QuickSaveRuntimeGate.IsQuickLoadActive)
                return;

            try
            {
                float now = Time.unscaledTime;

                if (_awaitingDayResolution && now >= _nextDayPollAt)
                {
                    _nextDayPollAt = now + 0.25f;

                    if (ExpansionSaveState.IsSlotLoaded)
                    {
                        var save = ExpansionSaveState.Current;
                        if (save == null || string.IsNullOrWhiteSpace(save.CoraricaFrozenEngineName) || save.CoraricaFrozenOnDay <= 0)
                        {
                            _awaitingDayResolution = false;
                            return;
                        }

                        int liveDay = GameBridge.Day();
                        if (liveDay > save.CoraricaFrozenOnDay)
                        {
                            _awaitingDayResolution = false;
                            EvaluatePendingOvernightFreeze(liveDay);
                        }
                        else if (now >= _dayPollUntil)
                        {
                            _awaitingDayResolution = false;
                            ExpansionCore.DebugInfo(
                                $"[CoraricaPermafrost] Dawn check ended with liveDay={liveDay} <= frozenOnDay={save.CoraricaFrozenOnDay} (same day reloaded; keeping freeze pending).");
                        }
                    }
                    else if (now >= _dayPollUntil)
                    {
                        _awaitingDayResolution = false;
                    }
                }

                if (_pendingMorningSpawn && now >= _morningSpawnAt)
                {
                    _morningSpawnAttempts++;
                    if (TrySpawnPreservedRoom())
                    {
                        _pendingMorningSpawn = false;
                        _pendingPostSpawnRefresh = true;
                        _postSpawnRefreshFrame = Time.frameCount + 2;
                        _pendingUpgradeSync = true;
                        _upgradeSyncAt = now + 6.5f;
                    }
                    else if (_morningSpawnAttempts >= 12)
                    {
                        _pendingMorningSpawn = false;
                        ExpansionCore.Log.Warning("[CoraricaPermafrost] Timed out waiting for grid/engines to spawn preserved room.");
                    }
                    else
                    {
                        _morningSpawnAt = now + 0.55f;
                    }
                }

                if (_pendingPostSpawnRefresh && Time.frameCount >= _postSpawnRefreshFrame)
                {
                    _pendingPostSpawnRefresh = false;
                    FinishPostSpawnRefresh();
                }

                if (_pendingBeginRooms.Count > 0 && now >= _nextBeginPollAt)
                {
                    bool planPickerReady = ExpansionSceneCache.IsPlanPickerDawnSetupComplete();
                    bool timedOut = _beginFallbackDeadline > 0f && now >= _beginFallbackDeadline;
                    if (planPickerReady || timedOut)
                    {
                        var roomGo = _pendingBeginRooms[0];
                        _pendingBeginRooms.RemoveAt(0);
                        if (roomGo != null)
                        {
                            var roomFsm = FindMainFsm(roomGo);
                            if (roomFsm != null)
                            {
                                try { roomFsm.SendEvent("Begin"); } catch { /* non-fatal */ }
                            }
                            ExpansionCore.DebugInfo(
                                $"[CoraricaPermafrost] Fired deferred 'Begin' on preserved room '{roomGo.name}' " +
                                $"(planPickerReady={planPickerReady}, timedOut={timedOut}, remaining={_pendingBeginRooms.Count}).");
                        }
                        // Stagger additional preserved rooms slightly so any PLAN PICKER global branch finishes cleanly
                        _nextBeginPollAt = _pendingBeginRooms.Count > 0 ? now + 0.15f : 0f;
                    }
                    else
                    {
                        _nextBeginPollAt = now + 0.25f;
                    }
                }

                if (_pendingUpgradeSync && (ExpansionSceneCache.IsPlanPickerDawnSetupComplete() || now >= _upgradeSyncAt))
                {
                    _pendingUpgradeSync = false;
                    RefreshPreservedMapVisualsAfterUpgradePass();
                }
            }
            catch (Exception ex)
            {
                _awaitingDayResolution = false;
                _pendingMorningSpawn = false;
                _pendingPostSpawnRefresh = false;
                _pendingUpgradeSync = false;
                _pendingBeginRooms.Clear();
                ExpansionCore.Log.Error($"[CoraricaPermafrost] OnUpdate error: {ex}");
            }
        }


        // --------------------------------------------------------------------
        // ISigilPower — Blueprint Map Targeting with Corarica Scroll Cursor
        // --------------------------------------------------------------------
        public string GetStatusLine()
        {
            if (!SigilManager.IsEquipped(RealmId.Corarica))
                return "Unequipped";
            if (_usesRemainingToday <= 0)
                return $"Permafrost Charter: Sealed {_sealedTodayDisplayName} ({_sealedTodayCoord}) for tomorrow";
            if (_sealedTodayCoords.Count > 0)
                return $"Permafrost Charter: Sealed {_sealedTodayDisplayName} ({_sealedTodayCoord}) • {_usesRemainingToday} freeze remaining today";
            if (!string.IsNullOrEmpty(_preservedDisplayName))
                return $"Permafrost Charter: {_preservedDisplayName} ({_preservedCoord}) preserved today • Seal ready ({_usesRemainingToday})";
            return _usesRemainingToday == 1
                ? "Permafrost Charter: Ready (1 room freeze remaining today)"
                : $"Permafrost Charter: Ready ({_usesRemainingToday} room freezes remaining today)";
        }

        public bool CanActivateNow(out string reasonIfNot)
        {
            if (!SigilManager.IsEquipped(RealmId.Corarica))
            {
                reasonIfNot = "Equip the Corarica Permafrost Charter first.";
                return false;
            }
            if (_usesRemainingToday <= 0)
            {
                reasonIfNot = $"{_sealedTodayDisplayName} ({_sealedTodayCoord}) is already sealed in frost until tomorrow.";
                return false;
            }

            RefreshEligibleDraftedRooms();
            if (_candidates.Count == 0)
            {
                reasonIfNot = "Draft at least one room on the Manor grid before sealing it in frost.";
                return false;
            }

            reasonIfNot = "";
            return true;
        }

        public void Activate()
        {
            try
            {
                if (!CanActivateNow(out _))
                    return;

                RefreshEligibleDraftedRooms();
                if (_candidates.Count == 0)
                    return;

                if (SigilUiController.IsBlueprintMenuOpen())
                {
                    SigilUiController.BeginBlueprintMapTargeting(
                        "CORARICA PERMAFROST CHARTER — CLICK A DRAFTED ROOM (ESC TO CANCEL)",
                        coord => TrySealRoomAtCoord(coord),
                        useParagliderCursor: false,
                        useCoraricaScrollCursor: true,
                        closeBlueprintOnConsume: false);
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[CoraricaPermafrost] Activate failed: {ex}");
            }
        }

        private bool TrySealRoomAtCoord(string coord)
        {
            if (string.IsNullOrWhiteSpace(coord)) return false;
            if (_usesRemainingToday <= 0 || !SigilManager.IsEquipped(RealmId.Corarica)) return true;

            for (int i = 0; i < _sealedTodayCoords.Count; i++)
            {
                if (string.Equals(_sealedTodayCoords[i], coord, StringComparison.OrdinalIgnoreCase))
                    return false; // Already sealed this tile today
            }

            RefreshEligibleDraftedRooms();

            DraftedRoomCandidate match = null;
            for (int i = 0; i < _candidates.Count; i++)
            {
                if (string.Equals(_candidates[i].Coord, coord, StringComparison.OrdinalIgnoreCase))
                {
                    match = _candidates[i];
                    break;
                }
            }

            if (match == null)
                return false;

            int today = GameBridge.Day();
            var save = ExpansionSaveState.Current;
            if (_sealedTodayCoords.Count == 0)
            {
                save.CoraricaFrozenRoomName = match.DisplayName;
                save.CoraricaFrozenEngineName = match.EngineName;
                save.CoraricaFrozenCol = match.Col;
                save.CoraricaFrozenRank = match.Rank;
                save.CoraricaFrozenYaw = match.Yaw;
                save.CoraricaFrozenOnDay = today;
                save.CoraricaPreservedForDay = today + 1;
                save.CoraricaExtraFrozenRooms?.Clear();
            }
            else
            {
                if (save.CoraricaExtraFrozenRooms == null)
                    save.CoraricaExtraFrozenRooms = new List<CoraricaFrozenSlot>();
                save.CoraricaExtraFrozenRooms.Add(new CoraricaFrozenSlot
                {
                    RoomName = match.DisplayName,
                    EngineName = match.EngineName,
                    Col = match.Col,
                    Rank = match.Rank,
                    Yaw = match.Yaw,
                    FrozenOnDay = today
                });
            }
            ExpansionSaveState.Save();

            _awaitingDayResolution = false;
            _usesRemainingToday = Math.Max(0, _usesRemainingToday - 1);
            _sealedTodayCoords.Add(match.Coord);
            _sealedTodayDisplayName = match.DisplayName;
            _sealedTodayCoord = match.Coord;

            int tileIdx = match.Rank * 5 + match.Col + 1;
            AttachBaseGameFrostOverlay(tileIdx);

            // Tactile wax-seal stamp + bright crystalline frost chime via vanilla AudioClips
            World.ExpansionAudioService.PlayOneShot2D("put_down_stone_II", 0.36f, 1.25f, World.MixerBus.Gameplay);
            World.ExpansionAudioService.PlayOneShot2D("ice melting", 0.52f, 1.40f, World.MixerBus.Gameplay);

            ExpansionCore.DebugInfo(
                $"[CoraricaPermafrost] Sealed '{match.DisplayName}' (engine='{match.EngineName}', prefab='{match.PrefabName}') " +
                $"at {match.Coord} (Tile {tileIdx}, yaw={match.Yaw}) for Day {today + 1} ({_usesRemainingToday} remaining today).");
            return true;
        }

        // --------------------------------------------------------------------
        // Debug / Automated E2E Verification Entry Points (single-call safe)
        // --------------------------------------------------------------------
#if DEBUG
        public static bool DebugSealCoord(string coord)
        {
            return _instance != null && _instance.TrySealRoomAtCoord(coord);
        }

        public static bool DebugForceSpawnSavedRoomNow()
        {
            if (_instance == null) return false;
            bool ok = _instance.TrySpawnPreservedRoom();
            if (ok)
            {
                _instance._pendingMorningSpawn = false;
                _instance._pendingPostSpawnRefresh = true;
                _instance._postSpawnRefreshFrame = Time.frameCount + 2;
            }
            return ok;
        }

        public static bool DebugTestOvernightPreserve(string engineName, int col, int rank, int yaw)
        {
            if (_instance == null) return false;
            int today = GameBridge.Day();
            var s = ExpansionSaveState.Current;
            s.CoraricaFrozenRoomName = engineName;
            s.CoraricaFrozenEngineName = (engineName ?? "").ToUpperInvariant();
            s.CoraricaFrozenCol = col;
            s.CoraricaFrozenRank = rank;
            s.CoraricaFrozenYaw = yaw;
            s.CoraricaFrozenOnDay = Math.Max(1, today - 1);
            s.CoraricaPreservedForDay = today;
            return DebugForceSpawnSavedRoomNow();
        }

        public static void DebugClearFreeze()
        {
            ClearSavedFreezeData();
            if (_instance != null)
            {
                _instance.ClearFrostOverlays();
                _instance._usesRemainingToday = 1;
                _instance._sealedTodayCoords.Clear();
                _instance._sealedTodayDisplayName = "";
                _instance._sealedTodayCoord = "";
            }
        }

        public static string DebugGetStateSummary()
        {
            if (_instance == null) return "no-instance";
            var s = ExpansionSaveState.Current;
            return $"usesRemaining={_instance._usesRemainingToday}, sealedCount={_instance._sealedTodayCoords.Count} ({_instance._sealedTodayDisplayName}@{_instance._sealedTodayCoord}), " +
                   $"preserved={_instance._preservedDisplayName}@{_instance._preservedCoord} (go={(_instance._preservedRoomGo != null ? _instance._preservedRoomGo.name : "null")}), " +
                   $"saved={s.CoraricaFrozenRoomName}/{s.CoraricaFrozenEngineName} col={s.CoraricaFrozenCol} rank={s.CoraricaFrozenRank} yaw={s.CoraricaFrozenYaw} onDay={s.CoraricaFrozenOnDay} forDay={s.CoraricaPreservedForDay}, " +
                   $"extras={s.CoraricaExtraFrozenRooms?.Count ?? 0}, frostCount={_instance._spawnedFrostOverlays.Count}";
        }
#endif

        // --------------------------------------------------------------------
        // Base-Game Freezer Frost Overlay Reuse (`/__SYSTEM/HUD/ICE OVERLAY/IceOverlay`)
        // --------------------------------------------------------------------
        private GameObject GetIceOverlayTemplate()
        {
            if (_cachedIceOverlayTemplate != null)
                return _cachedIceOverlayTemplate;

            var hudGo = GameObject.Find("/__SYSTEM/HUD") ?? GameObject.Find("__SYSTEM/HUD");
            if (hudGo != null)
            {
                var iceTf = hudGo.transform.Find("ICE OVERLAY/IceOverlay");
                if (iceTf != null)
                {
                    _cachedIceOverlayTemplate = iceTf.gameObject;
                    return _cachedIceOverlayTemplate;
                }
            }
            return null;
        }

        private GameObject GetTheGrid()
        {
            if (_cachedTheGrid != null) return _cachedTheGrid;
            _cachedTheGrid = GameObject.Find("/__SYSTEM/THE GRID") ?? GameObject.Find("__SYSTEM/THE GRID");
            return _cachedTheGrid;
        }

        private void AttachBaseGameFrostOverlay(int tileIdx)
        {
            if (tileIdx < 1 || tileIdx > 45) return;

            var gridGo = GetTheGrid();
            if (gridGo == null) return;

            var tileTf = gridGo.transform.Find($"Tile {tileIdx}");
            var mapTileTf = tileTf != null ? tileTf.Find($"Map Tile {tileIdx}") : null;
            if (mapTileTf == null) return;

            // Avoid duplicate overlays on the exact same tile
            var existing = mapTileTf.Find(FrostOverlayChildName);
            if (existing != null)
            {
                existing.gameObject.SetActive(true);
                return;
            }

            var template = GetIceOverlayTemplate();
            if (template == null)
            {
                ExpansionCore.Log.Warning("[CoraricaPermafrost] Could not find /__SYSTEM/HUD/ICE OVERLAY/IceOverlay template.");
                return;
            }

            // Group all 4 inward-facing IceOverlay edges under one clean container on Map Tile N (Layer 5).
            // Map Tile N sits at Ry(180) with X,Z in [-5, +5]. IceOverlay's native quad has normal = +Y,
            // X in [-1, 1], Z in [-0.625, +0.625] (flat ice cap at -Z, icicles pointing toward +Z).
            var root = new GameObject(FrostOverlayChildName);
            root.layer = MapTileLayer;
            root.transform.SetParent(mapTileTf, false);
            root.transform.localPosition = Vector3.zero;
            root.transform.localRotation = Quaternion.identity;
            root.transform.localScale = Vector3.one;

            Material sharedMat = null;
            var templateMr = template.GetComponent<MeshRenderer>();
            if (templateMr != null && templateMr.sharedMaterial != null)
            {
                sharedMat = new Material(templateMr.sharedMaterial) { hideFlags = HideFlags.DontUnloadUnusedAsset };
                if (sharedMat.HasProperty("_Color")) sharedMat.SetColor("_Color", Color.white);
                if (sharedMat.HasProperty("_RendererColor")) sharedMat.SetColor("_RendererColor", Color.white);
            }

            // 4 edges wrapping the 10x10m tile, each rotated around Y so icicles point cleanly inward toward tile center.
            // Slight Y stagger (+0.01m per edge) eliminates alpha z-fighting at corners.
            const float edgeOffset = 3.45f;
            Vector3 edgeScale = new Vector3(5.30f, 1.0f, 2.95f);
            Vector3[] edgePositions =
            {
                new Vector3(0f, 0.18f, -edgeOffset), // North (top edge, icicles point +Z inward)
                new Vector3(0f, 0.19f,  edgeOffset), // South (bottom edge, icicles point -Z inward)
                new Vector3(-edgeOffset, 0.20f, 0f), // East (right edge, icicles point +X inward)
                new Vector3( edgeOffset, 0.21f, 0f), // West (left edge, icicles point -X inward)
            };
            float[] edgeYaws = { 0f, 180f, 90f, 270f };
            string[] edgeNames = { "Frost_N", "Frost_S", "Frost_E", "Frost_W" };

            for (int i = 0; i < 4; i++)
            {
                var edge = Object.Instantiate(template, root.transform, false);
                edge.name = edgeNames[i];
                edge.layer = MapTileLayer;
                edge.transform.localPosition = edgePositions[i];
                edge.transform.localRotation = Quaternion.Euler(0f, edgeYaws[i], 0f);
                edge.transform.localScale = edgeScale;

                var mr = edge.GetComponent<MeshRenderer>();
                if (mr != null)
                {
                    mr.enabled = true;
                    if (sharedMat != null)
                        mr.sharedMaterial = sharedMat;
                }
                edge.SetActive(true);
            }

            root.SetActive(true);
            _spawnedFrostOverlays.Add(root);
        }

        private void ClearFrostOverlays()
        {
            for (int i = 0; i < _spawnedFrostOverlays.Count; i++)
            {
                if (_spawnedFrostOverlays[i] != null)
                    Object.Destroy(_spawnedFrostOverlays[i]);
            }
            _spawnedFrostOverlays.Clear();
        }

        // --------------------------------------------------------------------
        // Eligible Drafted Room Discovery (Matches NuanceParaglider Grid Mapping)
        // --------------------------------------------------------------------
        private void RefreshEligibleDraftedRooms()
        {
            _candidates.Clear();
            var seenIds = new HashSet<int>();
            GetManorGridOrigin(out float originX, out float originZ);

            var pool = ExpansionSceneCache.GetRoomSpawnPools();
            if (pool != null)
            {
                Transform poolT = pool.transform;
                for (int i = 0; i < poolT.childCount; i++)
                    TryAddCandidate(poolT.GetChild(i), originX, originZ, seenIds);
            }

            var gm = GridManager.Instance;
            var instList = gm?.InstantiatedRoomList;
            if (instList != null)
            {
                for (int i = 0; i < instList.Count; i++)
                {
                    var r = instList[i];
                    if (r != null) TryAddCandidate(r.transform, originX, originZ, seenIds);
                }
            }
        }

        private void TryAddCandidate(Transform ch, float originX, float originZ, HashSet<int> seenIds)
        {
            if (ch == null || !ch.gameObject.activeInHierarchy) return;
            if (!seenIds.Add(ch.gameObject.GetInstanceID())) return;

            if (Vector3.Distance(ch.position, OuterRoomPos) < 2.5f) return;
            if (ch.position.y < -4.0f) return;

            if (!TryWorldPosToColRank(ch.position, originX, originZ, out int col, out int rank))
                return;

            // Never allow freezing fixed/permanent Manor rooms (Entrance Hall C1, Antechamber C9, Foundation, Room 46)
            if ((col == 2 && rank == 0) || (col == 2 && rank == 8))
                return;

            string rawName = ch.name ?? "";
            string prefabName = StripCloneSuffix(rawName);
            if (IsPermanentNonFreezableRoom(prefabName))
                return;

            int tileIdx = rank * 5 + col + 1;
            string engineName = ResolveEngineNameForRoom(tileIdx, prefabName, ch);
            if (string.IsNullOrEmpty(engineName) || IsPermanentNonFreezableRoom(engineName))
                return;

            string displayName = ResolveDisplayName(engineName, tileIdx, prefabName);
            int yawSteps = (((int)Mathf.Round(ch.eulerAngles.y / 90f) % 4) + 4) % 4;
            int yaw = yawSteps * 90;
            char colChar = (char)('A' + col);

            _candidates.Add(new DraftedRoomCandidate
            {
                DisplayName = displayName,
                EngineName = engineName,
                PrefabName = prefabName,
                Coord = $"{colChar}{rank + 1}",
                Col = col,
                Rank = rank,
                Yaw = yaw,
                RoomTransform = ch
            });
        }

        private static bool IsPermanentNonFreezableRoom(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return true;
            string n = name.Trim();
            return n.Equals("Entrance Hall", StringComparison.OrdinalIgnoreCase) ||
                   n.Equals("ENTRANCE HALL", StringComparison.OrdinalIgnoreCase) ||
                   n.Equals("Antechamber", StringComparison.OrdinalIgnoreCase) ||
                   n.Equals("ANTECHAMBER", StringComparison.OrdinalIgnoreCase) ||
                   n.Equals("Room 46", StringComparison.OrdinalIgnoreCase) ||
                   n.Equals("ROOM 46", StringComparison.OrdinalIgnoreCase) ||
                   n.Equals("The Foundation", StringComparison.OrdinalIgnoreCase) ||
                   n.Equals("THE FOUNDATION", StringComparison.OrdinalIgnoreCase) ||
                   n.Equals("Foundation", StringComparison.OrdinalIgnoreCase);
        }

        private string ResolveEngineNameForRoom(int tileIdx, string prefabName, Transform roomTf)
        {
            var gridGo = GetTheGrid();
            var enginesGo = ExpansionSceneCache.GetRoomEngines();

            // 1. Canonical: Map Tile N's PlayMakerFSM holds `Room Engine` pointing straight at `/__SYSTEM/The Room Engines/<NAME>`
            if (gridGo != null && tileIdx >= 1 && tileIdx <= 45)
            {
                var tileTf = gridGo.transform.Find($"Tile {tileIdx}");
                var mapTileTf = tileTf != null ? tileTf.Find($"Map Tile {tileIdx}") : null;
                var mapFsm = mapTileTf != null ? FindMainFsm(mapTileTf.gameObject) : null;
                var engObj = mapFsm?.FsmVariables?.FindFsmGameObject("Room Engine")?.Value;
                if (engObj != null && !string.IsNullOrWhiteSpace(engObj.name))
                    return engObj.name;

                // 2. Tile N's `TILE ROOM NAME` matched against The Room Engines
                var tileFsm = tileTf != null ? FindMainFsm(tileTf.gameObject) : null;
                string tileRoomName = tileFsm?.FsmVariables?.FindFsmString("TILE ROOM NAME")?.Value;
                if (!string.IsNullOrWhiteSpace(tileRoomName) && enginesGo != null)
                {
                    var direct = enginesGo.transform.Find(tileRoomName.Trim().ToUpperInvariant());
                    if (direct != null) return direct.name;
                }
            }

            // 3. Re-sealing today's preserved room directly
            if (roomTf != null && roomTf == _preservedRoomTf && !string.IsNullOrEmpty(_preservedEngineName))
                return _preservedEngineName;

            // 4. Match prefabName against /__SYSTEM/The Room Engines/*
            if (enginesGo != null && !string.IsNullOrWhiteSpace(prefabName))
            {
                string upper = prefabName.Trim().ToUpperInvariant();
                var direct = enginesGo.transform.Find(upper);
                if (direct != null) return direct.name;

                var withThe = enginesGo.transform.Find("THE " + upper);
                if (withThe != null) return withThe.name;

                // Scan engines comparing Room Prefab name or ROOM NAME
                Transform engRoot = enginesGo.transform;
                for (int i = 0; i < engRoot.childCount; i++)
                {
                    var ch = engRoot.GetChild(i);
                    if (ch == null) continue;
                    var fsm = FindMainFsm(ch.gameObject);
                    if (fsm?.FsmVariables == null) continue;
                    var pf = fsm.FsmVariables.FindFsmGameObject("Room Prefab")?.Value
                        ?? fsm.FsmVariables.FindFsmGameObject("RoomPrefabRef")?.Value;
                    if (pf != null && string.Equals(pf.name, prefabName, StringComparison.OrdinalIgnoreCase))
                        return ch.name;
                    string rn = fsm.FsmVariables.FindFsmString("ROOM NAME")?.Value;
                    if (!string.IsNullOrWhiteSpace(rn) && string.Equals(rn.Trim(), prefabName, StringComparison.OrdinalIgnoreCase))
                        return ch.name;
                }
            }

            return "";
        }

        private string ResolveDisplayName(string engineName, int tileIdx, string fallbackPrefab)
        {
            var enginesGo = ExpansionSceneCache.GetRoomEngines();
            if (enginesGo != null && !string.IsNullOrEmpty(engineName))
            {
                var engTf = enginesGo.transform.Find(engineName);
                var subFsm = ResolveActiveUpgradeSubEngineFsm(engTf);
                var fsm = subFsm ?? (engTf != null ? FindMainFsm(engTf.gameObject) : null);
                string rn = fsm?.FsmVariables?.FindFsmString("ROOM NAME")?.Value;
                if (!string.IsNullOrWhiteSpace(rn))
                    return rn.Trim();
            }

            var gridGo = GetTheGrid();
            if (gridGo != null && tileIdx >= 1 && tileIdx <= 45)
            {
                var tileTf = gridGo.transform.Find($"Tile {tileIdx}");
                var tileFsm = tileTf != null ? FindMainFsm(tileTf.gameObject) : null;
                string trn = tileFsm?.FsmVariables?.FindFsmString("TILE ROOM NAME")?.Value;
                if (!string.IsNullOrWhiteSpace(trn))
                    return trn.Trim();
            }

            return !string.IsNullOrWhiteSpace(fallbackPrefab) ? fallbackPrefab : engineName;
        }

        // Exact vanilla PLAN PICKER -> Floorplan Upgrade mapping for all 15 upgradeable base rooms (59 sub-engines).
        // Vanilla PLAN PICKER waits 5.0s at dawn before mutating parent Room Engines via /__SYSTEM/Floorplan Upgrade,
        // so resolving the active child sub-engine directly gives immediate upgraded map textures & ROOM NAME at dawn.
        private static readonly Dictionary<string, (string GpmVar, string[] SubEngines)> VanillaUpgradeTable =
            new Dictionary<string, (string, string[])>(StringComparer.OrdinalIgnoreCase)
            {
                ["STOREROOM"] = ("Upgrade Storeroom", new[]
                {
                    "STOREROOM (keys)", "STOREROOM (gems)", "STOREROOM (coins)"
                }),
                ["SPARE ROOM"] = ("Upgrade Spare Room", new[]
                {
                    "SPARE BEDROOM", "SPARE GREENROOM", "SPARE HALL",
                    "SERVANT'S SPARE QUARTERS", "HER LADYSHIP'S SPARE ROOM", "SPARE MASTER BEDROOM",
                    "SPARE FOYER", "SPARE SECRET PASSAGE", "SPARE GREAT HALL",
                    "SPARE VERANDA", "SPARE TERRACE", "SPARE PATIO"
                }),
                ["MAIL ROOM"] = ("Upgrade Mail Room", new[]
                {
                    "MAIL ROOM (sameday)", "MAIL ROOM (nocontact)", "MAIL ROOM (freight)"
                }),
                ["COURTYARD"] = ("Upgrade Courtyard", new[]
                {
                    "COURTYARD (gems)", "COURTYARD (digs)", "COURTYARD (corriyard)"
                }),
                ["BUNK ROOM"] = ("Upgrade Bunk Room", new[]
                {
                    "BUNK ROOM keys", "BUNK ROOM gems", "BUNK ROOM coins"
                }),
                ["CLOSET"] = ("Upgrade Closet", new[]
                {
                    "HALLWAY CLOSET", "BEDROOM CLOSET", "EMPTY CLOSET"
                }),
                ["HALLWAY"] = ("Upgrade Hallway", new[]
                {
                    "HALLWAY (1key)", "HALLWAY (1trunk)", "HALLWAY (Tomorrow)"
                }),
                ["BOUDOIR"] = ("Upgrade Boudoir", new[]
                {
                    "BOUDOIR (walk)", "BOUDOIR (par)", "BOUDOIR (obs)"
                }),
                ["PARLOR"] = ("Upgrade Parlor", new[]
                {
                    "PARLOR (3gems)", "PARLOR (windup)", "FUNERAL PARLOR"
                }),
                ["BILLIARD ROOM"] = ("Upgrade Billiard", new[]
                {
                    "SPEAKEASY", "BREAK ROOM", "POOL HALL"
                }),
                ["GUEST BEDROOM"] = ("Upgrade Guest Bedroom", new[]
                {
                    "GUESS BEDROOM", "QUEST BEDROOM", "GEIST BEDROOM"
                }),
                ["NURSERY"] = ("Upgrade Nursery", new[]
                {
                    "NURSERY10", "NURSES STATION", "INDOOR NURSERY"
                }),
                ["AQUARIUM"] = ("Upgrade Aquarium", new[]
                {
                    "AQUARIUM (golfish)", "AQUARIUM (starfish)", "AQUARIUM (electric eel)"
                }),
                ["NOOK"] = ("Upgrade Nook", new[]
                {
                    "NOOK (2keys)", "BREAKFAST NOOK", "READING NOOK"
                }),
                ["CLOISTER"] = ("Upgrade Cloister", new[]
                {
                    "CLOISTER OF DAUJA", "CLOISTER OF DRAXUS", "CLOISTER OF JOYA", "CLOISTER OF LYDIA",
                    "CLOISTER OF MILA", "CLOISTER OF ORINDA", "CLOISTER OF RYNNA", "CLOISTER OF VEIA"
                }),
            };

        private static PlayMakerFSM ResolveActiveUpgradeSubEngineFsm(Transform engTf)
        {
            if (engTf == null || engTf.childCount == 0)
                return null;

            if (!VanillaUpgradeTable.TryGetValue(engTf.name, out var entry))
                return null;

            var gpmFsm = ExpansionSceneCache.GetPersistentFsm();
            if (gpmFsm?.FsmVariables == null)
                return null;

            int level = gpmFsm.FsmVariables.FindFsmInt(entry.GpmVar)?.Value ?? 0;
            if (level < 1 || level > entry.SubEngines.Length)
                return null;

            string subName = entry.SubEngines[level - 1];
            var subTf = engTf.Find(subName);
            return subTf != null ? FindMainFsm(subTf.gameObject) : null;
        }

        // --------------------------------------------------------------------
        // Morning Overnight Preservation (Temporary 1-Day Foundation Spawner)
        // --------------------------------------------------------------------
        private bool TrySpawnPreservedRoom()
        {
            var save = ExpansionSaveState.Current;
            if (save == null || string.IsNullOrWhiteSpace(save.CoraricaFrozenEngineName))
                return true;

            bool ok = TrySpawnSinglePreservedSlot(
                save.CoraricaFrozenRoomName,
                save.CoraricaFrozenEngineName,
                save.CoraricaFrozenCol,
                save.CoraricaFrozenRank,
                save.CoraricaFrozenYaw);
            if (!ok) return false;

            if (save.CoraricaExtraFrozenRooms != null)
            {
                for (int i = 0; i < save.CoraricaExtraFrozenRooms.Count; i++)
                {
                    var extra = save.CoraricaExtraFrozenRooms[i];
                    if (extra == null || string.IsNullOrWhiteSpace(extra.EngineName)) continue;
                    TrySpawnSinglePreservedSlot(extra.RoomName, extra.EngineName, extra.Col, extra.Rank, extra.Yaw);
                }
            }
            return true;
        }

        private bool TrySpawnSinglePreservedSlot(string savedRoomName, string savedEngineName, int col, int rank, int savedYaw)
        {
            if (col < 0 || col > 4 || rank < 0 || rank > 8)
                return true;

            var pool = ExpansionSceneCache.GetRoomSpawnPools();
            var enginesGo = ExpansionSceneCache.GetRoomEngines();
            var gridGo = GetTheGrid();
            if (pool == null || enginesGo == null || gridGo == null)
                return false;

            int tileIdx = rank * 5 + col + 1;
            var tileTf = gridGo.transform.Find($"Tile {tileIdx}");
            if (tileTf == null)
                return false;

            // Safety: never overwrite Entrance Hall, Antechamber, The Foundation, or any already-occupied tile!
            var tileFsm = FindMainFsm(tileTf.gameObject);
            string existingTileName = tileFsm?.FsmVariables?.FindFsmString("TILE ROOM NAME")?.Value;
            if (!string.IsNullOrWhiteSpace(existingTileName) || (col == 2 && rank == 0) || (col == 2 && rank == 8))
            {
                ExpansionCore.Log.Warning(
                    $"[CoraricaPermafrost] Tile {tileIdx} is already occupied ('{existingTileName}'); skipping frozen room '{savedRoomName}'.");
                return true;
            }

            var engTf = enginesGo.transform.Find(savedEngineName)
                ?? enginesGo.transform.Find(savedEngineName.ToUpperInvariant());
            var engFsm = engTf != null ? FindMainFsm(engTf.gameObject) : null;
            if (engTf == null || engFsm == null)
            {
                ExpansionCore.Log.Warning($"[CoraricaPermafrost] Room Engine '{savedEngineName}' not found.");
                return false;
            }

            GameObject prefab = engFsm.FsmVariables.FindFsmGameObject("Room Prefab")?.Value
                ?? engFsm.FsmVariables.FindFsmGameObject("RoomPrefabRef")?.Value;
            if (prefab == null)
            {
                ExpansionCore.Log.Warning($"[CoraricaPermafrost] Room Engine '{engTf.name}' has null Room Prefab.");
                return false;
            }

            // 1. Bind PLAN MANAGEMENT & THE GRID target tile context BEFORE Instantiate/SetActive so
            //    room Awake/OnEnable FSMs (ART paintings & _Lights TileLayer) read this exact tile!
            SetTargetTileContext(gridGo, tileTf.gameObject, tileIdx, rank + 1);

            // 2. Spawn the preserved room cleanly under Room Spawn Pools at exact tile position & yaw
            GetManorGridOrigin(out float originX, out float originZ);
            Vector3 worldPos = new Vector3(originX + col * 10f, 0f, originZ + rank * 10f);
            int yaw = (((savedYaw / 90) % 4) + 4) % 4 * 90;
            Quaternion worldRot = Quaternion.Euler(0f, yaw, 0f);

            var roomGo = Object.Instantiate(prefab, pool.transform);
            roomGo.name = prefab.name + "(Clone)";
            roomGo.transform.position = worldPos;
            roomGo.transform.rotation = worldRot;

            var upgradeSubFsm = ResolveActiveUpgradeSubEngineFsm(engTf);
            var visualEngFsm = upgradeSubFsm ?? engFsm;

            // Mark preserved transform BEFORE SetActive so SigilManager.CheckDraftLock ignores it!
            _preservedSpawnedRooms.Add((roomGo, tileIdx, engTf.gameObject, yaw));
            _preservedRoomTfs.Add(roomGo.transform);
            string upgradedRoomName = upgradeSubFsm?.FsmVariables?.FindFsmString("ROOM NAME")?.Value;
            string displayName = !string.IsNullOrWhiteSpace(upgradedRoomName)
                ? upgradedRoomName.Trim()
                : (!string.IsNullOrWhiteSpace(savedRoomName)
                    ? savedRoomName
                    : (engFsm.FsmVariables.FindFsmString("ROOM NAME")?.Value ?? engTf.name));
            string coord = $"{(char)('A' + col)}{rank + 1}";
            if (_preservedRoomGo == null)
            {
                _preservedRoomGo = roomGo;
                _preservedRoomTf = roomGo.transform;
                _preservedTileIdx = tileIdx;
                _preservedDisplayName = displayName;
                _preservedEngineName = engTf.name;
                _preservedCoord = coord;
            }

            roomGo.SetActive(true);

            // 3. Fire room Begin FSM (deferred until PLAN PICKER completes dawn Axed Room 1..3 + Repellent,
            //    so rooms that fire PLAN PICKER global events on Begin — The Pool, Greenhouse, Throne Room,
            //    Pool Hall, Her Ladyship's Chamber — never abort PLAN PICKER's dawn setup!) + stream meshes
            if (ExpansionSceneCache.IsPlanPickerDawnSetupComplete())
            {
                var roomFsm = FindMainFsm(roomGo);
                if (roomFsm != null)
                {
                    try { roomFsm.SendEvent("Begin"); } catch { /* non-fatal */ }
                }
            }
            else
            {
                _pendingBeginRooms.Add(roomGo);
                float now = Time.unscaledTime;
                if (_nextBeginPollAt <= 0f)
                    _nextBeginPollAt = now + 0.25f;
                if (_beginFallbackDeadline <= 0f)
                    _beginFallbackDeadline = now + 15.0f;
                ExpansionCore.DebugInfo(
                    $"[CoraricaPermafrost] Deferred 'Begin' for preserved room '{roomGo.name}' until PLAN PICKER finishes dawn setup.");
            }

            var roomComp = roomGo.GetComponent<Room>();
            if (roomComp != null)
            {
                try { AddressablesManager.Instance?.SetRoomMeshes(roomComp); } catch { /* non-fatal */ }
                var gm = GridManager.Instance;
                if (gm != null && gm.InstantiatedRoomList != null && !gm.InstantiatedRoomList.Contains(roomComp))
                    gm.InstantiatedRoomList.Add(roomComp);
            }

            // 4. Sync Tile N occupancy, Map Tile N directional texture, and Rooms in House
            //    (Do NOT attach the Frost overlay here: it is reserved strictly for rooms sealed today.)
            SyncPreservedTileAndMap(tileTf, engTf.gameObject, visualEngFsm, displayName, yaw);
            AddEngineToRoomsInHouse(engTf.gameObject);

            // 5. Initialize preserved room doors + reconcile with already-present dawn neighbors (Entrance Hall, Foundation, Antechamber)
            InitializePreservedRoomDoors(gridGo, roomGo, col, rank, yaw, worldPos);

            ExpansionCore.DebugInfo(
                $"[CoraricaPermafrost] Preserved '{displayName}' ({engTf.name}) at {coord} " +
                $"(Tile {tileIdx}, yaw={yaw}) from yesterday's frost.");
            return true;
        }

        private void FinishPostSpawnRefresh()
        {
            if (_preservedSpawnedRooms.Count == 0)
                return;

            var gridGo = GetTheGrid();
            if (gridGo == null) return;

            for (int i = 0; i < _preservedSpawnedRooms.Count; i++)
            {
                var (roomGo, tileIdx, engineGo, _) = _preservedSpawnedRooms[i];
                if (roomGo == null || tileIdx < 1 || tileIdx > 45) continue;
                var tileTf = gridGo.transform.Find($"Tile {tileIdx}");
                if (tileTf == null) continue;
                int rank = (tileIdx - 1) / 5;
                SetTargetTileContext(gridGo, tileTf.gameObject, tileIdx, rank + 1);
                RefreshRoomArtAndLights(roomGo, tileTf.gameObject);

                // Belt-and-suspenders: ensure Map Tile N's Room Engine stays bound after its first Start() frame
                if (engineGo != null)
                {
                    var mapTileTf = tileTf.Find($"Map Tile {tileIdx}");
                    var mapFsm = mapTileTf != null ? FindMainFsm(mapTileTf.gameObject) : null;
                    if (mapFsm?.FsmVariables != null)
                        SetGoVar(mapFsm.FsmVariables, "Room Engine", engineGo);
                }
            }
        }

        private void RefreshPreservedMapVisualsAfterUpgradePass()
        {
            if (_preservedSpawnedRooms.Count == 0)
                return;

            var gridGo = GetTheGrid();
            if (gridGo == null) return;

            for (int i = 0; i < _preservedSpawnedRooms.Count; i++)
            {
                var (roomGo, tileIdx, engineGo, yaw) = _preservedSpawnedRooms[i];
                if (roomGo == null || engineGo == null || tileIdx < 1 || tileIdx > 45) continue;
                var tileTf = gridGo.transform.Find($"Tile {tileIdx}");
                if (tileTf == null) continue;

                // After PLAN PICKER's 5s Wait + Floorplan Upgrade (and any mod upgrade listeners),
                // re-sync Map Tile N's directional texture and TILE ROOM NAME from the live upgraded engine.
                var upgradeSubFsm = ResolveActiveUpgradeSubEngineFsm(engineGo.transform);
                var liveEngFsm = FindMainFsm(engineGo);
                var visualEngFsm = upgradeSubFsm ?? liveEngFsm;
                if (visualEngFsm == null) continue;

                string liveRoomName = visualEngFsm.FsmVariables?.FindFsmString("ROOM NAME")?.Value;
                if (!string.IsNullOrWhiteSpace(liveRoomName))
                    liveRoomName = liveRoomName.Trim();

                SyncPreservedTileAndMap(tileTf, engineGo, visualEngFsm, liveRoomName, yaw);
                if (i == 0 && !string.IsNullOrWhiteSpace(liveRoomName))
                    _preservedDisplayName = liveRoomName;
            }
        }

        private static void SetTargetTileContext(GameObject gridGo, GameObject tileGo, int tileIdx, int oneBasedRank)
        {
            if (gridGo == null || tileGo == null) return;
            string tileName = $"Tile {tileIdx}";
            var mapTileGo = tileGo.transform.Find($"Map Tile {tileIdx}")?.gameObject;

            var gridFsm = FindMainFsm(gridGo);
            if (gridFsm?.FsmVariables != null)
            {
                SetIntVar(gridFsm.FsmVariables, "Target Tile", tileIdx);
                SetIntVar(gridFsm.FsmVariables, "Taret Rank", oneBasedRank);
                SetGoVar(gridFsm.FsmVariables, "TargetTile-Gameobject", tileGo);
                SetGoVar(gridFsm.FsmVariables, "TargetTileChild", mapTileGo);
                var ts = gridFsm.FsmVariables.FindFsmString("TargetTile-String");
                if (ts != null) ts.Value = tileName;
            }

            var pmGo = GameObject.Find("/__SYSTEM/THE DRAFT/PLAN MANAGEMENT");
            var pmFsm = pmGo != null ? FindMainFsm(pmGo) : null;
            if (pmFsm?.FsmVariables != null)
            {
                SetGoVar(pmFsm.FsmVariables, "RotatorTarget", tileGo);
                SetIntVar(pmFsm.FsmVariables, "TargetTile", tileIdx);
                SetIntVar(pmFsm.FsmVariables, "TargetRank", oneBasedRank);
                SetGoVar(pmFsm.FsmVariables, "MapTile", mapTileGo);
                SetGoVar(pmFsm.FsmVariables, "TargetTileChild", mapTileGo);
            }
        }

        private static void SyncPreservedTileAndMap(Transform tileTf, GameObject engineGo, PlayMakerFSM visualEngFsm, string roomName, int yaw)
        {
            var tileFsm = FindMainFsm(tileTf.gameObject);
            if (tileFsm?.FsmVariables != null)
            {
                if (!string.IsNullOrWhiteSpace(roomName))
                {
                    var rn = tileFsm.FsmVariables.FindFsmString("TILE ROOM NAME")
                        ?? tileFsm.FsmVariables.FindFsmString("Room Name")
                        ?? tileFsm.FsmVariables.FindFsmString("ROOM NAME");
                    if (rn != null) rn.Value = roomName;
                }

                var filled = tileFsm.FsmVariables.FindFsmBool("Filled")
                    ?? tileFsm.FsmVariables.FindFsmBool("Occupied");
                if (filled != null) filled.Value = true;
            }

            // Resolve Map Tile N child
            Transform mapTileTf = null;
            for (int i = 0; i < tileTf.childCount; i++)
            {
                var ch = tileTf.GetChild(i);
                if (ch != null && ch.name.StartsWith("Map Tile ", StringComparison.OrdinalIgnoreCase))
                {
                    mapTileTf = ch;
                    break;
                }
            }
            if (mapTileTf == null) return;

            // Activate Map Tile N BEFORE assigning FsmVariables so PlayMakerFSM.Awake() does not wipe `Room Engine` back to null!
            if (!mapTileTf.gameObject.activeSelf)
                mapTileTf.gameObject.SetActive(true);

            string dirVar = yaw switch
            {
                90 => "EAST",
                180 => "SOUTH",
                270 => "WEST",
                _ => "NORTH"
            };
            var tex = visualEngFsm?.FsmVariables?.FindFsmTexture(dirVar)?.Value;

            var mr = mapTileTf.GetComponent<MeshRenderer>();
            if (mr != null && tex != null)
                mr.material.mainTexture = tex;

            var mapFsm = FindMainFsm(mapTileTf.gameObject);
            if (mapFsm?.FsmVariables != null)
            {
                SetGoVar(mapFsm.FsmVariables, "Room Engine", engineGo);
            }
        }

        private static void AddEngineToRoomsInHouse(GameObject engineGo)
        {
            if (engineGo == null) return;
            var rihGo = GameObject.Find("/__SYSTEM/Room Lists/Rooms in House");
            var proxy = rihGo != null ? rihGo.GetComponent<PlayMakerArrayListProxy>() : null;
            if (proxy?.arrayList != null && !proxy.arrayList.Contains(engineGo))
                proxy.arrayList.Add(engineGo);
        }

        private static void RefreshRoomArtAndLights(GameObject roomGo, GameObject tileGo)
        {
            if (roomGo == null || tileGo == null) return;

            var tileFsm = FindMainFsm(tileGo);
            var expectedArt = tileFsm?.FsmVariables?.FindFsmMaterial("Tile Art")?.Value;
            int expectedLayer = tileFsm?.FsmVariables?.FindFsmInt("TileLayer")?.Value ?? 0;

            Transform gp = roomGo.transform.Find("_GAMEPLAY") ?? roomGo.transform.Find("_GAMEPLAY ");
            if (gp != null)
            {
                for (int i = 0; i < gp.childCount; i++)
                {
                    var child = gp.GetChild(i);
                    if (child == null || child.name.IndexOf("ART", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    var artFsm = FindMainFsm(child.gameObject);
                    var roomArtVar = artFsm?.FsmVariables?.FindFsmMaterial("This Room's Art");
                    if (roomArtVar == null) continue;
                    if (roomArtVar.Value == null || (expectedArt != null && roomArtVar.Value != expectedArt))
                    {
                        try { artFsm.Fsm?.SetState("State 1"); } catch { }
                    }
                }
            }

            Transform cull = roomGo.transform.Find("_CULLABLE");
            if (cull != null && expectedLayer > 0)
            {
                for (int i = 0; i < cull.childCount; i++)
                {
                    var child = cull.GetChild(i);
                    if (child == null || child.name.IndexOf("Light", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    var lightsFsm = FindMainFsm(child.gameObject);
                    var layerVar = lightsFsm?.FsmVariables?.FindFsmInt("TileLayer");
                    if (layerVar != null && layerVar.Value != expectedLayer)
                    {
                        try { lightsFsm.Fsm?.SetState("State 1"); } catch { }
                    }
                }
            }
        }

        private static readonly int[] DirDx = { 0, 1, 0, -1 }; // 0=N, 1=E, 2=S, 3=W
        private static readonly int[] DirDz = { 1, 0, -1, 0 };
        // Canonical world yaw & Door Code Cardinal Direction per world exit direction (verified from THE GRID.md & live doors):
        //   0=North (+Z) -> 180, 1=East (+X) -> 270, 2=South (-Z) -> 0, 3=West (-X) -> 90
        private static readonly float[] DoorWorldYawForDir = { 180f, 270f, 0f, 90f };
        private const string SynthesizedEntryDoorName = "CotR_PreservedEntryDoor";

        private void InitializePreservedRoomDoors(GameObject gridGo, GameObject roomGo, int col, int rank, int yaw, Vector3 roomCenter)
        {
            int myTileIdx = rank * 5 + col + 1;

            // Build current dawn occupancy map (Entrance Hall C1, Antechamber C9, Foundation if present, and our frozen tile)
            bool[,] occupancy = new bool[5, 9];
            occupancy[2, 0] = true; // C1 Entrance Hall
            occupancy[2, 8] = true; // C9 Antechamber
            occupancy[col, rank] = true;

            for (int t = 1; t <= 45; t++)
            {
                var tf = gridGo.transform.Find($"Tile {t}");
                var f = tf != null ? FindMainFsm(tf.gameObject) : null;
                string rn = f?.FsmVariables?.FindFsmString("TILE ROOM NAME")?.Value;
                if (!string.IsNullOrWhiteSpace(rn))
                {
                    int tc = (t - 1) % 5;
                    int tr = (t - 1) / 5;
                    occupancy[tc, tr] = true;
                }
            }

            var planMgmt = GameObject.Find("/__SYSTEM/THE DRAFT/PLAN MANAGEMENT");
            var doorsListGo = GameObject.Find("/__SYSTEM/Room Lists/THE DOORS LIST");
            var doorstlist = GameObject.Find("/__SYSTEM/THE DRAFT/PLAN MANAGEMENT/doorlist");
            var doorlistProxy = doorstlist != null ? doorstlist.GetComponent<PlayMakerArrayListProxy>() : null;
            var digEngineGo = GameObject.Find("/__SYSTEM/Utility/Dig Engine");
            var antelockGo = GameObject.Find("/ROOMS/Antechamber/NON STATIC/Antechamber Sliding Doors");

            // Track which world directions our preserved room actually has an open passage on,
            // and which ones already have a physical Door Code object under _DOORS.
            var myOpenDirs = new HashSet<int>();
            var existingDoorDirs = new HashSet<int>();
            // Every drafted room enters via its local South threshold (world direction (2 + yaw/90) % 4)
            int entryWorldDir = ((2 + (yaw / 90)) % 4 + 4) % 4;
            myOpenDirs.Add(entryWorldDir);

            Transform doorsContainer = roomGo.transform.Find("_GAMEPLAY/_DOORS")
                ?? roomGo.transform.Find("_GAMEPLAY /_DOORS");

            if (doorsContainer != null)
            {
                for (int i = 0; i < doorsContainer.childCount; i++)
                {
                    var doorTf = doorsContainer.GetChild(i);
                    if (doorTf == null || !doorTf.gameObject.activeSelf) continue;
                    var doorCodeTf = doorTf.Find("Door Code");
                    if (doorCodeTf == null) continue;

                    int? worldDirOpt = GetDoorWorldDirFromPosition(doorTf, roomCenter)
                        ?? GetDoorWorldDirFromName(doorTf.name, yaw);
                    if (!worldDirOpt.HasValue) continue;
                    int worldDir = worldDirOpt.Value;
                    myOpenDirs.Add(worldDir);
                    existingDoorDirs.Add(worldDir);

                    int nCol = col + DirDx[worldDir];
                    int nRank = rank + DirDz[worldDir];
                    bool inBounds = nCol >= 0 && nCol <= 4 && nRank >= 0 && nRank <= 8;

                    if (!inBounds)
                    {
                        // Match vanilla Door Code CHECK DOORS -> State 10 -> DeadEndFinder (PmtSpawn DeadEnd1):
                        // seal off-edge perimeter doorways with the base-game barred DeadEnd1 blocker instead of
                        // leaving an open doorway to the outside void.
                        if (!IsNoDeadEndBlockerRoom(_preservedDisplayName))
                        {
                            PlaceDoorDeadEnd(doorTf, doorCodeTf, roomCenter, worldDir);
                        }
                        doorTf.gameObject.SetActive(false);
                        continue;
                    }

                    int neighborTileIdx = nRank * 5 + nCol + 1;
                    bool neighborOccupied = occupancy[nCol, nRank];

                    if (neighborOccupied)
                    {
                        // Neighbor already exists at dawn (Entrance Hall, Antechamber, or Foundation).
                        // Reconcile cleanly so we never leave a duplicate drafting door or open into a wall!
                        bool neighborHasMatchingOpening = ReconcileDawnNeighborDoor(nCol, nRank, (worldDir + 2) % 4, myHasOpening: true);
                        if (neighborHasMatchingOpening)
                        {
                            doorCodeTf.gameObject.SetActive(false);
                        }
                        else
                        {
                            if (!IsNoDeadEndBlockerRoom(_preservedDisplayName))
                            {
                                PlaceDoorDeadEnd(doorTf, doorCodeTf, roomCenter, worldDir);
                            }
                            doorTf.gameObject.SetActive(false);
                        }
                        continue;
                    }

                    // Neighbor tile is EMPTY at dawn -> wire Door Code cleanly into Wait 2 + PLAN MANAGEMENT/doorlist
                    ConfigureDraftableDoorCode(
                        doorTf, doorCodeTf, gridGo, planMgmt, doorsListGo, doorstlist, doorlistProxy,
                        digEngineGo, antelockGo, myTileIdx, neighborTileIdx, DoorWorldYawForDir[worldDir], resetLockState: false);
                }
            }

            // CRITICAL: Vanilla non-Foundation room prefabs omit a Door object on their local South entry
            // threshold (assuming the room you drafted from already supplied the door). When a frozen room
            // spawns at dawn with an EMPTY neighbor on its entry side (e.g. Tunnel at C6 yaw=180 facing empty C7),
            // synthesize a canonical draftable door from Entrance Hall's W Door (Basic Frame A + Door Code + DeadEndFinder)!
            if (!existingDoorDirs.Contains(entryWorldDir))
            {
                int eCol = col + DirDx[entryWorldDir];
                int eRank = rank + DirDz[entryWorldDir];
                bool eInBounds = eCol >= 0 && eCol <= 4 && eRank >= 0 && eRank <= 8;
                if (!eInBounds)
                {
                    if (!IsNoDeadEndBlockerRoom(_preservedDisplayName))
                    {
                        Vector3 edgePos = roomCenter + new Vector3(DirDx[entryWorldDir] * 5f, 0f, DirDz[entryWorldDir] * 5f);
                        PlaceDeadEnd(edgePos, entryWorldDir);
                    }
                }
                else if (!occupancy[eCol, eRank])
                {
                    int eNeighborTileIdx = eRank * 5 + eCol + 1;
                    TrySynthesizeEntryDoor(
                        roomGo, roomCenter, entryWorldDir, myTileIdx, eNeighborTileIdx,
                        gridGo, planMgmt, doorsListGo, doorstlist, doorlistProxy, digEngineGo, antelockGo);
                }
                else
                {
                    bool neighborHasOpening = ReconcileDawnNeighborDoor(eCol, eRank, (entryWorldDir + 2) % 4, myHasOpening: true);
                    if (!neighborHasOpening && !IsNoDeadEndBlockerRoom(_preservedDisplayName))
                    {
                        Vector3 edgePos = roomCenter + new Vector3(DirDx[entryWorldDir] * 5f, 0f, DirDz[entryWorldDir] * 5f);
                        PlaceDeadEnd(edgePos, entryWorldDir);
                    }
                }
            }

            // Reconcile ALL 4 cardinal neighbors that already exist at dawn (covers our open local-South
            // entry threshold AND any solid wall facing Entrance Hall / Foundation / Antechamber!)
            for (int dir = 0; dir < 4; dir++)
            {
                int nCol = col + DirDx[dir];
                int nRank = rank + DirDz[dir];
                if (nCol < 0 || nCol > 4 || nRank < 0 || nRank > 8) continue;
                if (!occupancy[nCol, nRank]) continue;

                bool myHasOpening = myOpenDirs.Contains(dir);
                ReconcileDawnNeighborDoor(nCol, nRank, (dir + 2) % 4, myHasOpening);
            }
        }

        private static void ConfigureDraftableDoorCode(
            Transform doorTf,
            Transform doorCodeTf,
            GameObject gridGo,
            GameObject planMgmt,
            GameObject doorsListGo,
            GameObject doorstlist,
            PlayMakerArrayListProxy doorlistProxy,
            GameObject digEngineGo,
            GameObject antelockGo,
            int myTileIdx,
            int neighborTileIdx,
            float cardinalDir,
            bool resetLockState)
        {
            var fsm = FindMainFsm(doorCodeTf.gameObject);
            if (fsm == null) return;

            var vars = fsm.FsmVariables;
            if (vars != null)
            {
                SetGoVar(vars, "Plan Management", planMgmt);
                SetGoVar(vars, "THE GRID", gridGo);
                SetGoVar(vars, "The Grid", gridGo);
                SetGoVar(vars, "The Doors List", doorsListGo);
                SetGoVar(vars, "doorstlist", doorstlist);
                SetGoVar(vars, "me", doorCodeTf.gameObject);
                if (digEngineGo != null) SetGoVar(vars, "Dig Engine", digEngineGo);
                if (antelockGo != null) SetGoVar(vars, "antelock", antelockGo);

                // DeadEndFinder sits either directly under doorTf (most rooms) OR nested under Door Code (e.g. Tunnel's L4 W Door).
                // Leaving DeadEndFinder null leaves deadendistance=0 (< 1.0), causing CHECK DOORS 2 -> State 4 to misbranch
                // into Greenhouse/CreateDeadEnd2 instead of Open z Door!
                var defTf = doorTf.Find("DeadEndFinder")
                    ?? doorCodeTf.Find("DeadEndFinder")
                    ?? FindDescendantByName(doorTf, "DeadEndFinder");
                if (defTf != null) SetGoVar(vars, "DeadEndFinder", defTf.gameObject);

                var deadDistVar = vars.FindFsmFloat("deadendistance");
                if (deadDistVar != null) deadDistVar.Value = 99f;

                var targetTileTf = gridGo.transform.Find($"Tile {neighborTileIdx}");
                if (targetTileTf != null)
                    SetGoVar(vars, "TargetTile", targetTileTf.gameObject);
                // Vanilla Door Code stores this room's own tile index in `target tile` (used for Dig Rooms & THE DOORS LIST),
                // while `TargetTile` (FsmGameObject) points to the neighboring tile that CHECK DOORS 2 monitors.
                SetIntVar(vars, "target tile", myTileIdx);
                SetIntVar(vars, "current tile", myTileIdx);

                var cdVar = vars.FindFsmFloat("Cardinal Direction");
                if (cdVar != null) cdVar.Value = cardinalDir;

                var preVar = vars.FindFsmBool("precheck");
                if (preVar != null) preVar.Value = true;

                if (resetLockState)
                {
                    var lockedVar = vars.FindFsmBool("LOCKED");
                    if (lockedVar != null) lockedVar.Value = false;
                    var secVar = vars.FindFsmBool("Security");
                    if (secVar != null) secVar.Value = false;
                    var pickVar = vars.FindFsmBool("Pick Tried");
                    if (pickVar != null) pickVar.Value = false;
                    var foundVar = vars.FindFsmBool("foundation");
                    if (foundVar != null) foundVar.Value = false;
                    var found0Var = vars.FindFsmBool("foundation0");
                    if (found0Var != null) found0Var.Value = false;
                }
            }

            // CRITICAL: Register Door Code in `/__SYSTEM/THE DRAFT/PLAN MANAGEMENT/doorlist` (NOT `/__SYSTEM/Room Lists/THE DOORS LIST`,
            // which stores int tile indices). PLAN MANAGEMENT State 54 broadcasts `checkdoors` to every GameObject in `doorlist`
            // whenever a room is drafted, which triggers CHECK DOORS 2 -> Open z Door -> Open Sesame when an adjacent room connects!
            if (doorlistProxy?.arrayList != null && !doorlistProxy.arrayList.Contains(doorCodeTf.gameObject))
                doorlistProxy.arrayList.Add(doorCodeTf.gameObject);

            try { fsm.Fsm?.SetState("Wait 2"); } catch { /* non-fatal */ }
        }

        private static Transform FindDescendantByName(Transform root, string targetName)
        {
            if (root == null || string.IsNullOrEmpty(targetName)) return null;
            for (int i = 0; i < root.childCount; i++)
            {
                var ch = root.GetChild(i);
                if (ch == null) continue;
                if (string.Equals(ch.name, targetName, StringComparison.Ordinal))
                    return ch;
                var nested = FindDescendantByName(ch, targetName);
                if (nested != null) return nested;
            }
            return null;
        }

        private static void TrySynthesizeEntryDoor(
            GameObject roomGo,
            Vector3 roomCenter,
            int entryWorldDir,
            int myTileIdx,
            int neighborTileIdx,
            GameObject gridGo,
            GameObject planMgmt,
            GameObject doorsListGo,
            GameObject doorstlist,
            PlayMakerArrayListProxy doorlistProxy,
            GameObject digEngineGo,
            GameObject antelockGo)
        {
            var eh = ExpansionSceneCache.GetEntranceHall();
            if (eh == null) return;

            Transform ehDoors = eh.transform.Find("_GAMEPLAY/_DOORS");
            Transform template = null;
            if (ehDoors != null)
            {
                Transform wDoor = ehDoors.Find("W Door");
                Transform nDoor = ehDoors.Find("N Door");
                Transform eDoor = ehDoors.Find("E Door");
                if (wDoor != null && wDoor.gameObject.activeSelf) template = wDoor;
                else if (nDoor != null && nDoor.gameObject.activeSelf) template = nDoor;
                else if (eDoor != null && eDoor.gameObject.activeSelf) template = eDoor;
                else template = wDoor ?? nDoor ?? eDoor;
            }
            if (template == null)
            {
                ExpansionCore.Log.Warning("[CoraricaPermafrost] Could not locate Entrance Hall door template for preserved entry door.");
                return;
            }

            Vector3 worldPos = roomCenter + new Vector3(DirDx[entryWorldDir] * 4.326f, 0f, DirDz[entryWorldDir] * 4.326f);
            float worldYaw = DoorWorldYawForDir[entryWorldDir];
            Quaternion worldRot = Quaternion.Euler(0f, worldYaw, 0f);

            var clone = Object.Instantiate(template.gameObject);
            clone.name = SynthesizedEntryDoorName;
            clone.transform.position = worldPos;
            clone.transform.rotation = worldRot;
            clone.transform.localScale = new Vector3(1.0627f, 1.0f, 1.0f);
            clone.transform.SetParent(roomGo.transform, worldPositionStays: true);
            clone.SetActive(true);

            var doorCodeTf = clone.transform.Find("Door Code");
            if (doorCodeTf != null)
            {
                doorCodeTf.gameObject.SetActive(true);
                var quads = doorCodeTf.Find("Door Quads");
                if (quads != null) quads.localRotation = Quaternion.identity;

                ConfigureDraftableDoorCode(
                    clone.transform, doorCodeTf, gridGo, planMgmt, doorsListGo, doorstlist, doorlistProxy,
                    digEngineGo, antelockGo, myTileIdx, neighborTileIdx, worldYaw, resetLockState: true);
            }

            ExpansionCore.DebugInfo(
                $"[CoraricaPermafrost] Synthesized entry door on '{roomGo.name}' dir={entryWorldDir} (yaw={worldYaw}, targetTile={neighborTileIdx}).");
        }

        /// <summary>
        /// Checks an already-present dawn neighbor (Entrance Hall, The Foundation, Antechamber) for a
        /// doorway pointing into our preserved room. If found: removes its drafting door leaf (so the
        /// player walks straight into the preserved room instead of overwriting it!), and places a
        /// DeadEnd wall if our preserved room has a closed wall on that side.
        /// Returns true if the neighbor has an open/doorway connection facing us.
        /// </summary>
        private bool ReconcileDawnNeighborDoor(int nCol, int nRank, int neighborDoorWorldDir, bool myHasOpening)
        {
            GameObject neighborGo = FindActiveRoomAtGrid(nCol, nRank);
            if (neighborGo == null) return false;

            // Entrance Hall (C1) has N(0), E(1), W(3); Antechamber (C9) has N/E/S/W
            bool isEntranceHall = nCol == 2 && nRank == 0;
            bool isAntechamber = nCol == 2 && nRank == 8;

            Vector3 nCenter = neighborGo.transform.position;
            Transform doorsContainer = neighborGo.transform.Find("_GAMEPLAY/_DOORS")
                ?? neighborGo.transform.Find("_GAMEPLAY /_DOORS");

            Transform matchingDoorTf = null;
            Transform matchingDoorCodeTf = null;
            if (doorsContainer != null)
            {
                for (int i = 0; i < doorsContainer.childCount; i++)
                {
                    var d = doorsContainer.GetChild(i);
                    if (d == null) continue;
                    var dc = d.Find("Door Code");
                    if (dc == null) continue;
                    int? wd = GetDoorWorldDirFromPosition(d, nCenter)
                        ?? GetDoorWorldDirFromName(d.name, Mathf.RoundToInt(neighborGo.transform.eulerAngles.y));
                    if (wd.HasValue && wd.Value == neighborDoorWorldDir)
                    {
                        matchingDoorTf = d;
                        matchingDoorCodeTf = dc;
                        break;
                    }
                }
            }

            if (matchingDoorTf != null)
            {
                if (matchingDoorTf.gameObject.activeSelf)
                {
                    if (myHasOpening)
                    {
                        // Keep the doorway frame intact while removing the drafting door leaf so you walk straight in
                        if (matchingDoorCodeTf != null)
                            matchingDoorCodeTf.gameObject.SetActive(false);
                    }
                    else
                    {
                        matchingDoorTf.gameObject.SetActive(false);
                        Vector3 edgePos = nCenter + new Vector3(DirDx[neighborDoorWorldDir] * 5f, 0f, DirDz[neighborDoorWorldDir] * 5f);
                        PlaceDeadEnd(edgePos, neighborDoorWorldDir);
                    }
                }
                return true;
            }

            if (isEntranceHall)
                return neighborDoorWorldDir == 0 || neighborDoorWorldDir == 1 || neighborDoorWorldDir == 3;
            if (isAntechamber)
                return true;

            // Check neighbor's own local South entry threshold (open doorway frame with no S Door leaf)
            int nYawSteps = (((int)Mathf.Round(neighborGo.transform.eulerAngles.y / 90f) % 4) + 4) % 4;
            int nEntryDir = (2 + nYawSteps) % 4;
            return nEntryDir == neighborDoorWorldDir;
        }

        private GameObject FindActiveRoomAtGrid(int col, int rank)
        {
            if (col == 2 && rank == 0)
                return ExpansionSceneCache.GetEntranceHall();

            GetManorGridOrigin(out float originX, out float originZ);
            float tx = originX + col * 10f;
            float tz = originZ + rank * 10f;

            var pool = ExpansionSceneCache.GetRoomSpawnPools();
            if (pool != null)
            {
                Transform pt = pool.transform;
                for (int i = 0; i < pt.childCount; i++)
                {
                    var ch = pt.GetChild(i);
                    if (ch == null || !ch.gameObject.activeInHierarchy || ch == _preservedRoomTf) continue;
                    if (Mathf.Abs(ch.position.x - tx) < 2.5f && Mathf.Abs(ch.position.z - tz) < 2.5f && ch.position.y > -4f)
                        return ch.gameObject;
                }
            }

            if (col == 2 && rank == 8)
                return GameObject.Find("/ROOMS/Antechamber") ?? GameObject.Find("Antechamber");

            return null;
        }

        private static bool IsNoDeadEndBlockerRoom(string roomName)
        {
            if (string.IsNullOrWhiteSpace(roomName)) return false;
            string n = roomName.Trim();
            return n.Equals("Closed Exhibit", StringComparison.OrdinalIgnoreCase) ||
                   n.Equals("CLOSED EXHIBIT", StringComparison.OrdinalIgnoreCase);
        }

        private static void PlaceDoorDeadEnd(Transform doorTf, Transform doorCodeTf, Vector3 roomCenter, int worldDir)
        {
            Transform defTf = null;
            if (doorTf != null)
            {
                defTf = doorTf.Find("DeadEndFinder")
                    ?? (doorCodeTf != null ? doorCodeTf.Find("DeadEndFinder") : null)
                    ?? FindDescendantByName(doorTf, "DeadEndFinder");
            }

            if (defTf != null)
            {
                PlaceDeadEnd(defTf.position, defTf.rotation);
            }
            else
            {
                Vector3 edgePos = roomCenter + new Vector3(DirDx[worldDir] * 5f, 0f, DirDz[worldDir] * 5f);
                PlaceDeadEnd(edgePos, worldDir);
            }
        }

        private static void PlaceDeadEnd(Vector3 worldPos, int direction)
        {
            int dir = ((direction % 4) + 4) % 4;
            PlaceDeadEnd(worldPos, Quaternion.Euler(0f, DoorWorldYawForDir[dir], 0f));
        }

        private static void PlaceDeadEnd(Vector3 worldPos, Quaternion worldRot)
        {
            try
            {
                var spGo = GameObject.Find("/__SYSTEM/OtherPrefab Spawn Pools");
                var sp = spGo != null ? spGo.GetComponent<SpawnPool>() : null;
                if (sp != null)
                {
                    sp.Spawn("DeadEnd1", worldPos, worldRot);
                }
                else
                {
                    ExpansionCore.Log.Warning("[CoraricaPermafrost] PlaceDeadEnd: /__SYSTEM/OtherPrefab Spawn Pools not found.");
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[CoraricaPermafrost] PlaceDeadEnd warning: {ex.Message}");
            }
        }

        // --------------------------------------------------------------------
        // Helpers
        // --------------------------------------------------------------------
        private static void GetManorGridOrigin(out float originX, out float originZ)
        {
            originX = 15f;
            originZ = 15f;
            var entrance = ExpansionSceneCache.GetEntranceHall();
            if (entrance != null)
            {
                originX = entrance.transform.position.x - 20f;
                originZ = entrance.transform.position.z;
            }
        }

        private static bool TryWorldPosToColRank(Vector3 worldPos, float originX, float originZ, out int col, out int rank)
        {
            float gx = (worldPos.x - originX) / 10f;
            float gz = (worldPos.z - originZ) / 10f;
            col = Mathf.RoundToInt(gx);
            rank = Mathf.RoundToInt(gz);
            if (Mathf.Abs(gx - col) > 0.35f || Mathf.Abs(gz - rank) > 0.35f)
                return false;
            return col >= 0 && col <= 4 && rank >= 0 && rank <= 8;
        }

        private static string StripCloneSuffix(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            int idx = name.IndexOf("(Clone)", StringComparison.OrdinalIgnoreCase);
            return (idx >= 0 ? name.Substring(0, idx) : name).Trim();
        }

        private static int? GetDoorWorldDirFromPosition(Transform doorTf, Vector3 roomCenter)
        {
            if (doorTf == null) return null;
            float dx = doorTf.position.x - roomCenter.x;
            float dz = doorTf.position.z - roomCenter.z;
            if (Mathf.Abs(dx) < 1.0f && Mathf.Abs(dz) < 1.0f) return null;
            if (Mathf.Abs(dz) >= Mathf.Abs(dx))
                return dz > 0f ? 0 : 2;
            return dx > 0f ? 1 : 3;
        }

        private static int? GetDoorWorldDirFromName(string doorName, int roomYaw)
        {
            if (string.IsNullOrEmpty(doorName)) return null;
            int baseDir = -1;
            if (doorName.IndexOf("N Door", StringComparison.OrdinalIgnoreCase) >= 0) baseDir = 0;
            else if (doorName.IndexOf("E Door", StringComparison.OrdinalIgnoreCase) >= 0) baseDir = 1;
            else if (doorName.IndexOf("S Door", StringComparison.OrdinalIgnoreCase) >= 0) baseDir = 2;
            else if (doorName.IndexOf("W Door", StringComparison.OrdinalIgnoreCase) >= 0) baseDir = 3;
            if (baseDir < 0) return null;
            int steps = Mathf.RoundToInt(roomYaw / 90f);
            return ((baseDir + steps) % 4 + 4) % 4;
        }

        private static PlayMakerFSM FindMainFsm(GameObject go)
        {
            if (go == null) return null;
            var fsms = go.GetComponents<PlayMakerFSM>();
            if (fsms == null || fsms.Length == 0) return null;
            for (int i = 0; i < fsms.Length; i++)
            {
                if (fsms[i] != null && string.Equals(fsms[i].FsmName, "FSM", StringComparison.OrdinalIgnoreCase))
                    return fsms[i];
            }
            return fsms[0];
        }

        private static void SetGoVar(FsmVariables vars, string name, GameObject val)
        {
            var v = vars.FindFsmGameObject(name);
            if (v != null && val != null) v.Value = val;
        }

        private static void SetIntVar(FsmVariables vars, string name, int val)
        {
            var v = vars.FindFsmInt(name);
            if (v != null) v.Value = val;
        }
    }
}
