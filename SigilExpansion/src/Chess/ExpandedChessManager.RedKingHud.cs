using System;
using System.Collections.Generic;
using System.Reflection;
using BluePrinceRooms;
using HarmonyLib;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using Il2CppHutongGames.PlayMaker.Actions;
using Il2CppTMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.Chess
{
    public sealed partial class ExpandedChessManager : IExpansionModule
    {
        // ====================================================================
        // Canonical 8 Distinct Fenn Rubies (Crown Rubies)
        //   6 Vanilla Safes : Boudoir, Drawing Room, Office, Study, Bomb Shelter,
        //                     and Underground Watch Tower (Gear Tunnel safe).
        //                     (Drafting Studio's miniature safe has Red Letter #2 only — no ruby!)
        //   2 Expansion     : Reddington Shop ("Resplendent Red Ruby") +
        //                     Interrogation Room locked filing cabinet.
        // ====================================================================
        public const string RubyIdBoudoir       = "BOUDOIR";
        public const string RubyIdDrawingRoom   = "DRAWING ROOM";
        public const string RubyIdOffice        = "OFFICE";
        public const string RubyIdStudy         = "STUDY";
        public const string RubyIdBombShelter   = "BOMB SHELTER";
        public const string RubyIdWatchTower    = "UNDERGROUND_WATCH_TOWER";
        public const string RubyIdReddington    = "REDDINGTON_CROWN_RUBY";
        public const string RubyIdInterrogation = "INTERROGATION_CROWN_RUBY";

        public static readonly string[] AllCanonicalRubyIds =
        {
            RubyIdBoudoir,
            RubyIdDrawingRoom,
            RubyIdOffice,
            RubyIdStudy,
            RubyIdBombShelter,
            RubyIdWatchTower,
            RubyIdReddington,
            RubyIdInterrogation
        };

        private sealed class PendingCrownRubyPickup
        {
            public string CanonicalId;
            public bool SuppressGem;
        }

        private sealed class SafeRubyAnchor
        {
            public string CanonicalId;
            public Transform AnchorTransform;
            public Transform RoomRoot;
        }

        // Harmony patch & runtime pickup tracking state
        private static bool _redKingRubyHooksPatched;
        private static int _rubiesWithheldFromGemsToday;
        private static readonly Dictionary<int, PendingCrownRubyPickup> _pendingCrownRubyPickups =
            new Dictionary<int, PendingCrownRubyPickup>(8);
        private static readonly HashSet<int> _suppressGemUpdateEventRubyIds = new HashSet<int>();
        private readonly List<SafeRubyAnchor> _safeRubyAnchorsToday = new List<SafeRubyAnchor>(10);
        private Transform _watchTowerAnchorTf;
        private Transform _bombShelterAnchorTf;
        private FsmGameObject _cachedShelterSafeVar;
        private bool _shelterSafeVarResolved;

        // Verified canonical world coordinates of the two below-ground safe ruby spawners
        // (separated by ~83 m: Watch Tower sits under the Manor at (20.26, -5.53, 74.74);
        // Bomb Shelter sits beneath the Outer Room West of the Manor at (-36.61, -8.85, 13.78)).
        private static readonly Vector3 WatchTowerCanonicalRubyPos = new Vector3(20.261f, -5.534f, 74.740f);
        private static readonly Vector3 BombShelterCanonicalRubyPos = new Vector3(-36.61f, -8.85f, 13.78f);

        // Native Layer-23 HUD counter (container under /__SYSTEM/HUD matching Gems/Keys/Gold/Bones,
        // positioned cleanly in /__SYSTEM/HUD/Holly's top-right slot and shifting left
        // automatically whenever Throne of the Blue Prince's Holly counter is active).
        private const float RedKingHudSoloIconX        = 5.35f;
        private const float RedKingHudWithHollyIconX   = 3.10f;
        private const float RedKingHudIconY            = -992.67f;
        private const float RedKingHudIconZ            = 14.12f;
        private const float RedKingHudTextY            = -985.70f;
        private const float RedKingHudTextZ            = 27.50f;
        private const float RedKingHudTextRightOffset  = 0.72f;
        private static readonly Vector3 RedKingHudIconBaseScale = new Vector3(0.30f, 0.30f, 0.30f);
        private static readonly Vector3 RedKingHudTextBaseScale = new Vector3(0.51f, 0.51f, 0.51f);
        private static readonly Color RedKingRubyIconCrimson         = new Color(0.95f, 0.16f, 0.22f, 1.0f);
        private static readonly Color RedKingHudTextNormalColor      = Color.white;
        private static readonly Color RedKingHudTextCompleteColor    = new Color(1.00f, 0.85f, 0.56f, 1.0f);

        private GameObject _redKingHudRoot;
        private Transform _redKingHudIconTf;
        private Transform _redKingHudTextTf;
        private TMP_Text _redKingHudTmp;
        private GameObject _cachedHudHollyGo;
        private GameObject _cachedHudStepsGo;
        private float _redKingHudRetryAt;
        private int _redKingHudLastDisplayedCount = -1;
        private bool _redKingHudLastHollyActive;
        private bool _redKingHudSupportsSlash;
        private float _redKingHudPulseTimer;
        private const float RedKingHudPulseDuration = 0.28f;
        private static Material _redKingRubyIconMat;

        public static bool IsRedKingChallengeActiveToday =>
            !RedTrialFailedToday &&
            string.Equals(ActiveRedTrialToday, TrialRedKing, StringComparison.OrdinalIgnoreCase);

        public static int CountRubiesWithheldFromGemsToday() => _rubiesWithheldFromGemsToday;

        public static bool HasPendingCrownRubyPickup(GameObject rubyGo) =>
            rubyGo != null && _pendingCrownRubyPickups.ContainsKey(rubyGo.GetInstanceID());

        // ====================================================================
        // Harmony Hooks for All 7 In-World GEM CROWN RUBY Pickups
        //   - SetParent.OnEnter (`Gem Ruby` -> `Click`): captures source room /
        //     Watch Tower / Interrogation Room BEFORE the ruby is reparented to
        //     FPS Camera, and decides distinctness + Red King Gem suppression.
        //   - SetFsmInt.OnEnter (`Gem Ruby` -> `State 2`, `Gem Adjustment Amount`):
        //     registers the distinct ruby pickup, pulses the Fenn Ruby HUD counter,
        //     and suppresses spendable Gem gain during the Red King challenge.
        //   - SendEvent.OnEnter (`Gem Ruby` -> `State 2`, `Update`):
        //     skips notifying `/__SYSTEM/HUD/Gems` when Gem gain is suppressed
        //     so `Gem #` never ticks up or flickers.
        // ====================================================================
        private static void PatchRedKingRubyHooksIfNeeded(HarmonyLib.Harmony harmony)
        {
            if (_redKingRubyHooksPatched || harmony == null) return;
            try
            {
                var setParentTarget = typeof(SetParent).GetMethod("OnEnter", BindingFlags.Public | BindingFlags.Instance);
                var setParentPrefix = typeof(ExpandedChessManager).GetMethod(
                    nameof(CrownRuby_SetParent_OnEnter_Prefix), BindingFlags.NonPublic | BindingFlags.Static);
                if (setParentTarget != null && setParentPrefix != null)
                    harmony.Patch(setParentTarget, prefix: new HarmonyMethod(setParentPrefix));

                var setIntTarget = typeof(SetFsmInt).GetMethod("OnEnter", BindingFlags.Public | BindingFlags.Instance);
                var setIntPrefix = typeof(ExpandedChessManager).GetMethod(
                    nameof(CrownRuby_SetFsmInt_OnEnter_Prefix), BindingFlags.NonPublic | BindingFlags.Static);
                if (setIntTarget != null && setIntPrefix != null)
                    harmony.Patch(setIntTarget, prefix: new HarmonyMethod(setIntPrefix));

                var sendEventTarget = typeof(SendEvent).GetMethod("OnEnter", BindingFlags.Public | BindingFlags.Instance);
                var sendEventPrefix = typeof(ExpandedChessManager).GetMethod(
                    nameof(CrownRuby_SendEvent_OnEnter_Prefix), BindingFlags.NonPublic | BindingFlags.Static);
                if (sendEventTarget != null && sendEventPrefix != null)
                    harmony.Patch(sendEventTarget, prefix: new HarmonyMethod(sendEventPrefix));

                _redKingRubyHooksPatched = true;
                ExpansionCore.DebugInfo("[ExpandedChess] Patched PlayMaker SetParent / SetFsmInt / SendEvent hooks for Crown Ruby tracking & Red King gem suppression.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[ExpandedChess] Failed patching Crown Ruby PlayMaker hooks: {ex}");
            }
        }

        private static bool IsCrownRubyGameObject(GameObject go)
        {
            if (go == null) return false;
            string n = go.name;
            if (string.IsNullOrEmpty(n)) return false;
            return n.IndexOf("GEM CROWN RUBY", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("InterrogationCrownRuby", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void CrownRuby_SetParent_OnEnter_Prefix(SetParent __instance)
        {
            try
            {
                if (__instance == null) return;
                var owner = __instance.Owner;
                if (!IsCrownRubyGameObject(owner)) return;

                var state = __instance.State;
                if (state == null || !string.Equals(state.Name, "Click", StringComparison.Ordinal))
                    return;

                var fsm = __instance.Fsm;
                if (fsm == null || !string.Equals(fsm.Name, "Gem Ruby", StringComparison.Ordinal))
                    return;

                string canonicalId = ResolveCanonicalCrownRubyId(owner);
                bool isNewDistinct = !string.IsNullOrEmpty(canonicalId) && !_rubiesPickedUpToday.Contains(canonicalId);
                bool suppressGem = IsRedKingChallengeActiveToday && isNewDistinct;

                _pendingCrownRubyPickups[owner.GetInstanceID()] = new PendingCrownRubyPickup
                {
                    CanonicalId = canonicalId,
                    SuppressGem = suppressGem
                };

                ExpansionCore.DebugInfo(
                    $"[ExpandedChess] Crown Ruby clicked: obj='{owner.name}', canonical='{canonicalId}', newDistinct={isNewDistinct}, suppressGem={suppressGem}.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[ExpandedChess] CrownRuby SetParent prefix error: {ex.Message}");
            }
        }

        private static bool CrownRuby_SetFsmInt_OnEnter_Prefix(SetFsmInt __instance)
        {
            try
            {
                if (__instance == null) return true;
                var varName = __instance.variableName;
                if (varName == null || !string.Equals(varName.Value, "Gem Adjustment Amount", StringComparison.Ordinal))
                    return true;

                var owner = __instance.Owner;
                if (!IsCrownRubyGameObject(owner)) return true;

                var state = __instance.State;
                if (state == null || !string.Equals(state.Name, "State 2", StringComparison.Ordinal))
                    return true;

                int ownerId = owner.GetInstanceID();
                string canonicalId;
                bool suppressGem;

                if (_pendingCrownRubyPickups.TryGetValue(ownerId, out var pending))
                {
                    _pendingCrownRubyPickups.Remove(ownerId);
                    canonicalId = pending.CanonicalId;
                    suppressGem = pending.SuppressGem;
                }
                else
                {
                    canonicalId = ResolveCanonicalCrownRubyId(owner);
                    bool isNewDistinct = !string.IsNullOrEmpty(canonicalId) && !_rubiesPickedUpToday.Contains(canonicalId);
                    suppressGem = IsRedKingChallengeActiveToday && isNewDistinct;
                }

                // Re-verify distinctness at commit time so two simultaneous clicks on copies can never double-count
                bool added = NotifyRedRubyPickedUpToday(canonicalId, withheldGem: suppressGem);
                if (suppressGem && !added)
                    suppressGem = false;

                if (suppressGem)
                {
                    _suppressGemUpdateEventRubyIds.Add(ownerId);
                    __instance.Finish();
                    return false;
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[ExpandedChess] CrownRuby SetFsmInt prefix error: {ex.Message}");
            }
            return true;
        }

        private static bool CrownRuby_SendEvent_OnEnter_Prefix(SendEvent __instance)
        {
            if (_suppressGemUpdateEventRubyIds.Count == 0) return true;
            try
            {
                if (__instance == null) return true;
                var owner = __instance.Owner;
                if (owner == null) return true;

                int ownerId = owner.GetInstanceID();
                if (!_suppressGemUpdateEventRubyIds.Contains(ownerId)) return true;

                var state = __instance.State;
                if (state == null || !string.Equals(state.Name, "State 2", StringComparison.Ordinal))
                    return true;

                string evName = __instance.sendEvent != null ? __instance.sendEvent.Name : null;
                if (!string.Equals(evName, "Update", StringComparison.Ordinal))
                    return true;

                _suppressGemUpdateEventRubyIds.Remove(ownerId);
                __instance.Finish();
                return false;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[ExpandedChess] CrownRuby SendEvent prefix error: {ex.Message}");
            }
            return true;
        }

        // ====================================================================
        // Canonical Source Resolution (Distinctness Across All Duplicate Paths)
        // ====================================================================
        private static string CanonicalizeSafeRoomKey(string rawName)
        {
            string clean = CleanRoomName(rawName);
            if (string.IsNullOrEmpty(clean)) return "";

            if (clean.Equals("Boudoir", StringComparison.OrdinalIgnoreCase))
                return RubyIdBoudoir;
            if (clean.Equals("Drawing Room", StringComparison.OrdinalIgnoreCase))
                return RubyIdDrawingRoom;
            if (clean.Equals("Office", StringComparison.OrdinalIgnoreCase))
                return RubyIdOffice;
            if (clean.Equals("Study", StringComparison.OrdinalIgnoreCase))
                return RubyIdStudy;
            if (clean.Equals("Bomb Shelter", StringComparison.OrdinalIgnoreCase) ||
                clean.Equals("Shelter", StringComparison.OrdinalIgnoreCase))
                return RubyIdBombShelter;
            if (clean.IndexOf("Interrogation", StringComparison.OrdinalIgnoreCase) >= 0)
                return RubyIdInterrogation;
            if (clean.IndexOf("Watch Tower", StringComparison.OrdinalIgnoreCase) >= 0)
                return RubyIdWatchTower;
            return "";
        }

        private void ResetSafeRubyAnchorCaches()
        {
            _safeRubyAnchorsToday.Clear();
            _watchTowerAnchorTf = null;
            _bombShelterAnchorTf = null;
            _cachedShelterSafeVar = null;
            _shelterSafeVarResolved = false;
        }

        private void EnsureWatchTowerRubyAnchorCached()
        {
            if (_watchTowerAnchorTf != null) return;
            var ug = ExpansionSceneCache.GetUndergroundRoot();
            if (ug == null) return;

            Transform spwn = ug.transform.Find("WATCH TOWERS/_CULLABLE Watch Tower/_GAMEPLAY/Safe Content/CROWN RUBY SPWN");
            if (spwn != null)
            {
                _watchTowerAnchorTf = spwn;
                _safeRubyAnchorsToday.Add(new SafeRubyAnchor
                {
                    CanonicalId = RubyIdWatchTower,
                    AnchorTransform = spwn,
                    RoomRoot = ug.transform
                });
                ExpansionCore.DebugInfo($"[ExpandedChess] Registered Underground Watch Tower Crown Ruby anchor at {spwn.position}.");
            }
        }

        /// <summary>
        /// Bomb Shelter's <c>SAFE</c> immediately reparents itself out of <c>Bomb Shelter(Clone)</c>
        /// onto <c>/Global Manager/SAFE</c> in its <c>State 9</c> startup (and stores itself in
        /// <c>/Global Manager</c> FSM variable <c>SHELTER SAFE</c>) so the time-lock timer keeps
        /// ticking while the Outer Room is culled. Resolve its live <c>CROWN RUBY SPWN</c> directly
        /// from <c>SHELTER SAFE</c> / <c>/Global Manager/SAFE</c> so Bomb Shelter never falls back
        /// to its surface room root (9+ m above the bunker safe) or collides with Watch Tower.
        /// </summary>
        private Transform EnsureBombShelterRubyAnchorCached()
        {
            if (_bombShelterAnchorTf != null) return _bombShelterAnchorTf;

            var gmFsm = BluePrinceFramework.Scene.GameSceneCache.GetGlobalManagerFsm();
            if (gmFsm == null) return null;

            if (!_shelterSafeVarResolved)
            {
                _shelterSafeVarResolved = true;
                _cachedShelterSafeVar = gmFsm.FsmVariables?.FindFsmGameObject("SHELTER SAFE");
            }

            GameObject safeGo = _cachedShelterSafeVar != null ? _cachedShelterSafeVar.Value : null;
            if (safeGo == null)
            {
                Transform childSafe = gmFsm.transform.Find("SAFE");
                if (childSafe != null) safeGo = childSafe.gameObject;
            }
            if (safeGo == null) return null;

            Transform spwn = safeGo.transform.Find("Safe Contents/CROWN RUBY SPWN") ?? safeGo.transform;
            _bombShelterAnchorTf = spwn;
            // Replace any earlier roomRoot fallback anchor for Bomb Shelter so only the live safe anchor remains
            for (int i = _safeRubyAnchorsToday.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_safeRubyAnchorsToday[i]?.CanonicalId, RubyIdBombShelter, StringComparison.OrdinalIgnoreCase))
                    _safeRubyAnchorsToday.RemoveAt(i);
            }
            _safeRubyAnchorsToday.Add(new SafeRubyAnchor
            {
                CanonicalId = RubyIdBombShelter,
                AnchorTransform = spwn,
                RoomRoot = safeGo.transform
            });
            ExpansionCore.DebugInfo(
                $"[ExpandedChess] Registered Bomb Shelter Crown Ruby anchor from '{safeGo.name}' at {spwn.position}.");
            return spwn;
        }

        private void RegisterSafeRubyAnchor(Transform roomRoot, string cleanName)
        {
            if (roomRoot == null || string.IsNullOrEmpty(cleanName)) return;
            string canonicalKey = CanonicalizeSafeRoomKey(cleanName);
            if (string.IsNullOrEmpty(canonicalKey)) return;

            int roomId = roomRoot.gameObject.GetInstanceID();
            if (!_seenSafeRubyRoomIds.Add(roomId)) return;

            // Bomb Shelter's SAFE reparents itself onto /Global Manager/SAFE immediately on spawn;
            // prefer that live anchor before falling back to roomRoot (which sits ~9 m above the safe).
            if (string.Equals(canonicalKey, RubyIdBombShelter, StringComparison.OrdinalIgnoreCase))
            {
                if (EnsureBombShelterRubyAnchorCached() != null)
                    return;
            }

            // Locate the safe's CROWN RUBY SPWN transform inside this room instance (supports multiple copies
            // from Chamber of Mirrors, Corarica Permafrost, Baron's Commission, and Blessing of the Monk —
            // all copies map to the exact same canonicalKey so duplicates can NEVER double-count!)
            Transform spwn = FindSafeRubyAnchorTransform(roomRoot);
            _safeRubyAnchorsToday.Add(new SafeRubyAnchor
            {
                CanonicalId = canonicalKey,
                AnchorTransform = spwn != null ? spwn : roomRoot,
                RoomRoot = roomRoot
            });
            ExpansionCore.DebugInfo(
                $"[ExpandedChess] Registered Crown Ruby safe anchor '{canonicalKey}' for room instance '{roomRoot.name}' (anchor='{(spwn != null ? spwn.name : roomRoot.name)}').");
        }

        private static Transform FindSafeRubyAnchorTransform(Transform roomRoot)
        {
            // Fast O(depth) checks for exact verified vanilla safe paths first
            Transform exact =
                roomRoot.Find("_GAMEPLAY/SAFE BOUDOIR/Safe Content/CROWN RUBY SPWN") ??
                roomRoot.Find("_GAMEPLAY/Safe B/Safe Content/CROWN RUBY SPWN (1)") ??
                roomRoot.Find("_GAMEPLAY/SECRET COMPARTMENT/Safe B/Safe Content/CROWN RUBY SPWN") ??
                roomRoot.Find("_GAMEPLAY/Safe Content/CROWN RUBY SPWN") ??
                roomRoot.Find("_CULLABLE/_GAMEPLAY/SAFE/Safe Contents/CROWN RUBY SPWN");
            if (exact != null) return exact;

            // One-shot fallback inside newly placed room only
            var transforms = roomRoot.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < transforms.Length; i++)
            {
                var t = transforms[i];
                if (t == null) continue;
                string n = t.name ?? "";
                if (n.IndexOf("CROWN RUBY SPWN", StringComparison.OrdinalIgnoreCase) >= 0)
                    return t;
            }
            return null;
        }

        private static string ResolveCanonicalCrownRubyId(GameObject rubyGo)
        {
            if (rubyGo == null) return "";

            // 1. Explicit expansion cabinet ruby check
            if ((rubyGo.name ?? "").IndexOf("InterrogationCrownRuby", StringComparison.OrdinalIgnoreCase) >= 0)
                return RubyIdInterrogation;

            // 2. Walk transform ancestors (covers baked Bomb Shelter ruby, /Global Manager/SAFE, Interrogation Room ruby, and any parented safe ruby)
            for (Transform cur = rubyGo.transform.parent; cur != null; cur = cur.parent)
            {
                string nm = cur.name ?? "";
                if (nm.IndexOf("WATCH TOWER", StringComparison.OrdinalIgnoreCase) >= 0)
                    return RubyIdWatchTower;
                if (nm.Equals("SAFE", StringComparison.OrdinalIgnoreCase) &&
                    cur.parent != null &&
                    (cur.parent.name ?? "").Equals("Global Manager", StringComparison.OrdinalIgnoreCase))
                    return RubyIdBombShelter;
                string key = CanonicalizeSafeRoomKey(nm);
                if (!string.IsNullOrEmpty(key))
                    return key;
            }

            // 3. Spatial match against registered CROWN RUBY SPWN anchors (covers PoolManager PmtSpawn unparented
            //    GEM CROWN RUBY instances in Boudoir, Drawing Room, Office, Study, Bomb Shelter, and Watch Tower!)
            Vector3 pos = rubyGo.transform.position;
            if (_instance != null)
            {
                _instance.EnsureWatchTowerRubyAnchorCached();
                _instance.EnsureBombShelterRubyAnchorCached();
                string bestKey = "";
                float bestSqrDist = 6.25f; // 2.5m max radius from safe spawner
                for (int i = 0; i < _instance._safeRubyAnchorsToday.Count; i++)
                {
                    var anchor = _instance._safeRubyAnchorsToday[i];
                    if (anchor?.AnchorTransform == null) continue;
                    float dSq = (anchor.AnchorTransform.position - pos).sqrMagnitude;
                    if (dSq < bestSqrDist)
                    {
                        bestSqrDist = dSq;
                        bestKey = anchor.CanonicalId;
                    }
                }
                if (!string.IsNullOrEmpty(bestKey))
                    return bestKey;
            }

            // 4. Below-ground position fallback — disambiguate Watch Tower vs Bomb Shelter spatially!
            //    (Both safes sit below Y = -5: Watch Tower at (20.26, -5.53, 74.74) and Bomb Shelter's
            //    underground bunker safe beneath the Outer Room around (-34.5, -8.85, 4.3).)
            if (pos.y < -4.0f)
            {
                float watchSq = (pos - WatchTowerCanonicalRubyPos).sqrMagnitude;
                float shelterSq = (pos - BombShelterCanonicalRubyPos).sqrMagnitude;
                if (watchSq <= 144.0f && watchSq <= shelterSq)
                    return RubyIdWatchTower;
                if (shelterSq <= 225.0f || pos.x < -15.0f)
                    return RubyIdBombShelter;
                if (pos.y < -5.0f)
                    return RubyIdWatchTower;
            }

            // 5. Spatial room-box lookup inside Room Spawn Pools (handles any newly spawned room before sweep)
            var pool = ExpansionSceneCache.GetRoomSpawnPools();
            if (pool != null)
            {
                Transform poolTf = pool.transform;
                for (int i = 0; i < poolTf.childCount; i++)
                {
                    var ch = poolTf.GetChild(i);
                    if (ch == null || !ch.gameObject.activeInHierarchy) continue;
                    string key = CanonicalizeSafeRoomKey(ch.name);
                    if (string.IsNullOrEmpty(key)) continue;

                    Vector3 delta = pos - ch.position;
                    if (Mathf.Abs(delta.x) <= 5.5f && Mathf.Abs(delta.z) <= 5.5f && Mathf.Abs(delta.y) <= 4.5f)
                        return key;
                }
            }

            // 6. Final fallback: player's current room name
            string curRoomKey = CanonicalizeSafeRoomKey(ExpansionSceneCache.GetCurrentRoomName());
            if (!string.IsNullOrEmpty(curRoomKey))
                return curRoomKey;

            return "";
        }

        // ====================================================================
        // Native Layer-23 Fenn Ruby HUD Counter
        // ====================================================================
        private void ResetRedKingHudOnNewDay()
        {
            _rubiesWithheldFromGemsToday = 0;
            _pendingCrownRubyPickups.Clear();
            _suppressGemUpdateEventRubyIds.Clear();
            ResetSafeRubyAnchorCaches();

            if (_redKingHudRoot != null)
            {
                Object.Destroy(_redKingHudRoot);
                _redKingHudRoot = null;
            }
            _redKingHudIconTf = null;
            _redKingHudTextTf = null;
            _redKingHudTmp = null;
            _cachedHudHollyGo = null;
            _cachedHudStepsGo = null;
            _redKingHudRetryAt = 0f;
            _redKingHudLastDisplayedCount = -1;
            _redKingHudLastHollyActive = false;
            _redKingHudSupportsSlash = false;
            _redKingHudPulseTimer = 0f;
        }

        private void NotifyRedKingHudCounterChanged(bool pulse)
        {
            _redKingHudLastDisplayedCount = -1;
            if (pulse)
                _redKingHudPulseTimer = RedKingHudPulseDuration;
        }

        private void TickRedKingHud()
        {
            if (!IsRedKingChallengeActiveToday)
            {
                if (_redKingHudRoot != null && _redKingHudRoot.activeSelf)
                    _redKingHudRoot.SetActive(false);
                return;
            }

            if (!EnsureRedKingHudBuilt())
                return;

            // Keep hidden until the morning HUD has woken up (matches /__SYSTEM/HUD/Steps activation)
            bool hudReady = _cachedHudStepsGo == null || _cachedHudStepsGo.activeInHierarchy;
            if (!hudReady)
            {
                if (_redKingHudRoot.activeSelf)
                    _redKingHudRoot.SetActive(false);
                return;
            }

            if (!_redKingHudRoot.activeSelf)
            {
                _redKingHudRoot.SetActive(true);
                _redKingHudLastDisplayedCount = -1;
            }

            // Shift smoothly left of Throne of the Blue Prince's Holly counter whenever Holly is active
            bool hollyActive = _cachedHudHollyGo != null && _cachedHudHollyGo.activeInHierarchy;
            if (hollyActive != _redKingHudLastHollyActive)
            {
                _redKingHudLastHollyActive = hollyActive;
                ApplyRedKingHudSlotPosition(hollyActive);
            }

            int count = CountRubiesPickedUpToday();
            if (count != _redKingHudLastDisplayedCount)
            {
                _redKingHudLastDisplayedCount = count;
                if (_redKingHudTmp != null)
                {
                    _redKingHudTmp.text = _redKingHudSupportsSlash
                        ? $"{count}/{KingRubiesRequired}"
                        : count.ToString();
                    _redKingHudTmp.color = count >= KingRubiesRequired
                        ? RedKingHudTextCompleteColor
                        : RedKingHudTextNormalColor;
                    _redKingHudTmp.ForceMeshUpdate(true, true);
                }
            }

            if (_redKingHudPulseTimer > 0f)
            {
                _redKingHudPulseTimer = Mathf.Max(0f, _redKingHudPulseTimer - Time.unscaledDeltaTime);
                float u = 1f - (_redKingHudPulseTimer / RedKingHudPulseDuration);
                float bump = Mathf.Sin(Mathf.Clamp01(u) * Mathf.PI) * 0.24f;
                if (_redKingHudIconTf != null)
                    _redKingHudIconTf.localScale = RedKingHudIconBaseScale * (1f + bump);
                if (_redKingHudTextTf != null)
                    _redKingHudTextTf.localScale = RedKingHudTextBaseScale * (1f + bump * 0.65f);
                if (_redKingHudPulseTimer <= 0f)
                {
                    if (_redKingHudIconTf != null) _redKingHudIconTf.localScale = RedKingHudIconBaseScale;
                    if (_redKingHudTextTf != null) _redKingHudTextTf.localScale = RedKingHudTextBaseScale;
                }
            }
        }

        private void ApplyRedKingHudSlotPosition(bool hollyActive)
        {
            float iconX = hollyActive ? RedKingHudWithHollyIconX : RedKingHudSoloIconX;
            if (_redKingHudIconTf != null)
                _redKingHudIconTf.localPosition = new Vector3(iconX, RedKingHudIconY, RedKingHudIconZ);
            if (_redKingHudTextTf != null)
            {
                // Project icon center from Z=14.12 onto the TMP plane Z=27.50 (camera at 0,-1000,0)
                // and place the left edge of the digit at +0.72 world units (exact match to Holly # & Gem #!)
                float projectedIconX = iconX * (RedKingHudTextZ / RedKingHudIconZ);
                _redKingHudTextTf.localPosition = new Vector3(projectedIconX + RedKingHudTextRightOffset, RedKingHudTextY, RedKingHudTextZ);
            }
        }

        private bool EnsureRedKingHudBuilt()
        {
            if (_redKingHudRoot != null)
                return true;

            float now = Time.unscaledTime;
            if (now < _redKingHudRetryAt)
                return false;

            var sysRoot = GameBridge.FindSceneObject("__SYSTEM");
            Transform hudTf = sysRoot != null ? sysRoot.transform.Find("HUD") : null;
            if (hudTf == null)
            {
                _redKingHudRetryAt = now + 2.0f;
                return false;
            }

            Transform gemsIconTf = hudTf.Find("Gems/Gems Icon");
            if (gemsIconTf == null)
            {
                _redKingHudRetryAt = now + 2.0f;
                return false;
            }

            var hollyTf = hudTf.Find("Holly");
            _cachedHudHollyGo = hollyTf != null ? hollyTf.gameObject : null;
            var stepsTf = hudTf.Find("Steps");
            _cachedHudStepsGo = stepsTf != null ? stepsTf.gameObject : null;

            // Container root at (0,0,0) under /__SYSTEM/HUD (matching Gems, Keys, Gold, Bones)
            var root = new GameObject("CotR_RedKingRubyHud");
            root.layer = 23;
            root.transform.SetParent(hudTf, false);
            root.transform.localPosition = Vector3.zero;
            root.transform.localRotation = Quaternion.identity;
            root.transform.localScale = Vector3.one;

            // 1. Crimson Diamond Icon (cloned from Gems Icon with its child Gem # stripped)
            var iconGo = Object.Instantiate(gemsIconTf.gameObject, root.transform, false);
            iconGo.name = "Ruby Icon";
            iconGo.layer = 23;
            StripPlayMakerFromClone(iconGo);
            var oldNum = iconGo.transform.Find("Gem #");
            if (oldNum != null)
                Object.Destroy(oldNum.gameObject);
            iconGo.transform.localRotation = gemsIconTf.localRotation;
            iconGo.transform.localScale = RedKingHudIconBaseScale;
            iconGo.SetActive(true);

            var iconMr = iconGo.GetComponent<MeshRenderer>();
            if (iconMr != null)
            {
                iconMr.enabled = true;
                EnsureRedKingRubyIconMaterial(iconMr.sharedMaterial);
                if (_redKingRubyIconMat != null)
                    iconMr.sharedMaterial = _redKingRubyIconMat;
            }

            // 2. Crisp Layer-23 Counter Number (cloned from Holly # / Gem # with clean zero margins)
            Transform numTemplateTf = (hollyTf != null ? hollyTf.Find("Holly #") : null) ?? gemsIconTf.Find("Gem #");
            if (numTemplateTf != null)
            {
                var numGo = Object.Instantiate(numTemplateTf.gameObject, root.transform, false);
                numGo.name = "Ruby #";
                numGo.layer = 23;
                StripPlayMakerFromClone(numGo);
                numGo.transform.localRotation = Quaternion.identity;
                numGo.transform.localScale = RedKingHudTextBaseScale;

                var rt = numGo.GetComponent<RectTransform>();
                if (rt != null)
                {
                    rt.pivot = new Vector2(0f, 0.5f);
                    rt.sizeDelta = new Vector2(8f, 3f);
                }

                var tmp = numGo.GetComponent<TMP_Text>();
                if (tmp != null)
                {
                    tmp.margin = Vector4.zero;
                    tmp.alignment = TextAlignmentOptions.MidlineLeft;
                    tmp.enableAutoSizing = false;
                    tmp.fontSize = 24.55f;
                    tmp.enableWordWrapping = false;
                    _redKingHudTmp = tmp;
                    _redKingHudSupportsSlash = tmp.font != null && tmp.font.HasCharacter('/');
                    tmp.text = _redKingHudSupportsSlash ? $"0/{KingRubiesRequired}" : "0";
                    tmp.color = RedKingHudTextNormalColor;
                    tmp.ForceMeshUpdate(true, true);
                }

                numGo.SetActive(true);
                _redKingHudTextTf = numGo.transform;
            }

            _redKingHudIconTf = iconGo.transform;
            bool hollyActive = _cachedHudHollyGo != null && _cachedHudHollyGo.activeInHierarchy;
            _redKingHudLastHollyActive = hollyActive;
            ApplyRedKingHudSlotPosition(hollyActive);

            root.SetActive(false);
            _redKingHudRoot = root;
            _redKingHudLastDisplayedCount = -1;
            ExpansionCore.DebugInfo(
                $"[ExpandedChess] Built native Layer-23 Red King Fenn Ruby HUD counter (slashGlyph={_redKingHudSupportsSlash}, hollyActive={hollyActive}).");
            return true;
        }

        private static void EnsureRedKingRubyIconMaterial(Material srcMat)
        {
            if (_redKingRubyIconMat != null || srcMat == null) return;

            Texture mainTex = srcMat.mainTexture;
            Shader spriteShader = Shader.Find("Sprites/Default");
            var mat = spriteShader != null
                ? new Material(spriteShader)
                : new Material(srcMat);
            mat.name = "CotR_RedKingRubyHudIcon";
            mat.hideFlags = HideFlags.DontUnloadUnusedAsset;
            if (mainTex != null && mat.HasProperty("_MainTex"))
                mat.SetTexture("_MainTex", mainTex);
            if (mat.HasProperty("_Color"))
                mat.SetColor("_Color", RedKingRubyIconCrimson);
            _redKingRubyIconMat = mat;
        }

        // ====================================================================
        // Live-Verification Debug Helpers
        // ====================================================================
#if DEBUG
        public static string DebugGetRedKingHudStatus()
        {
            if (_instance == null) return "no-instance";
            bool rootExists = _instance._redKingHudRoot != null;
            bool rootActive = rootExists && _instance._redKingHudRoot.activeInHierarchy;
            string txt = _instance._redKingHudTmp != null ? _instance._redKingHudTmp.text : "(null)";
            bool hollyActive = _instance._cachedHudHollyGo != null && _instance._cachedHudHollyGo.activeInHierarchy;
            Vector3 lp = _instance._redKingHudIconTf != null ? _instance._redKingHudIconTf.localPosition : Vector3.zero;
            string collected = string.Join(",", _rubiesPickedUpToday);
            return $"active={IsRedKingChallengeActiveToday} count={_rubiesPickedUpToday.Count}/{KingRubiesRequired} " +
                   $"withheld={_rubiesWithheldFromGemsToday} gems={GameBridge.Count("Gems")} " +
                   $"hudExists={rootExists} hudActive={rootActive} hudText='{txt}' hollyActive={hollyActive} " +
                   $"iconPos=({lp.x:F2},{lp.y:F2},{lp.z:F2}) anchors={_instance._safeRubyAnchorsToday.Count} collected=[{collected}]";
        }

        public static void DebugClearRubiesToday()
        {
            _rubiesPickedUpToday.Clear();
            _rubiesWithheldFromGemsToday = 0;
            _pendingCrownRubyPickups.Clear();
            _suppressGemUpdateEventRubyIds.Clear();
            _instance?.NotifyRedKingHudCounterChanged(pulse: false);
        }

        public static bool DebugSimulateCrownRubyPickup(string canonicalId)
        {
            if (string.IsNullOrWhiteSpace(canonicalId)) return false;
            string key = CanonicalizeSafeRoomKey(canonicalId);
            if (string.IsNullOrEmpty(key)) key = canonicalId.Trim().ToUpperInvariant();
            bool isNew = !_rubiesPickedUpToday.Contains(key);
            bool suppress = IsRedKingChallengeActiveToday && isNew;
            bool added = NotifyRedRubyPickedUpToday(key, withheldGem: suppress);
            if (!suppress)
                GameBridge.Give("Gems", 1, sound: false);
            return added;
        }
#endif
    }
}
