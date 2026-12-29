using System;
using BluePrinceRooms;
using HarmonyLib;
using Il2Cpp;
using UnityEngine;

namespace BluePrinceExpansion
{
    /// <summary>
    /// Fenn Aries Realm Sigil Power — Evidence Folder (Priority 40).
    /// Uses Blue Prince's native Dovecote/Dancer drafting pattern (ZERO hotkeys, ZERO pop-up modals):
    /// - While drafting with an empty Evidence Folder: places a crisp hand-inked crimson folder icon
    ///   at a rock-solid static anchor beneath each of the 3 offered floorplans (never moves on card hover).
    ///   Clicking a folder icon impounds that floorplan directly into the Evidence Folder.
    /// - During any later draft that day: displays a single wax-sealed crimson folder icon cleanly
    ///   beside Draft Slot 3 (with the impounded room's name). Validates doorway compatibility against
    ///   the current threshold's Cardinal Direction & grid tile so a room can NEVER be placed without
    ///   a doorway facing back toward the player.
    /// - When an edge-windowed room (e.g. Veranda, Terrace, Corridor, Bedroom) is drafted inside the
    ///   manor via the Evidence Folder, seals all interior-facing windows with Red Fenn Aries Evidence
    ///   / Police Tape + blackout backing + safety collider.
    /// </summary>
    public sealed class FennAriesEvidenceFolder : IExpansionModule, ISigilPower
    {
        public string Name => "Fenn Aries Evidence Folder";
        public int Priority => 40;

        public RealmId Realm => RealmId.FennAries;
        public string ShortSummary =>
            "A crimson dossier bound in Fenn Aries twine. While drafting, a single floorplan may be impounded—and produced again when needed most.";
        public bool HasDirectActivation => false;
        public string ActivationButtonLabel => "";

        private sealed class DraftChoice
        {
            public int SlotIndex; // 1..3
            public GameObject Engine;
            public string RoomName;
            public int GemCost;
        }

        private static readonly string[] DirectionKeys = { "NORTH", "EAST", "SOUTH", "WEST" };
        private static readonly System.Collections.Generic.Dictionary<long, Texture2D> _rotatedTexCache =
            new System.Collections.Generic.Dictionary<long, Texture2D>();

        // Static DRAFT UI local coordinates for Option A: top-right solid wall corner of each DRAFT PLAN 1..3 card frame
        // (DRAFT PLAN 1..3 centers are X = -0.850, 0.914, 2.674; Y = 0.923; Z = 4.589; half-size = 0.809 -> top-right = centerX+0.691, Y=1.673)
        private static readonly Vector3[] StaticImpoundLocalAnchors =
        {
            new Vector3(-0.159f, 1.673f, 4.589f),
            new Vector3( 1.605f, 1.673f, 4.589f),
            new Vector3( 3.365f, 1.673f, 4.589f),
        };
        // Ordered top-to-bottom matching /__SYSTEM/THE DRAFT/anchor/DRAFT UI/Drafting Actions/DRAFTING ABILITY ICONS:
        // SLOT 5 (+0.393), SLOT 1 (+0.313), SLOT 0 (+0.233), SLOT 2 (+0.153), SLOT 3 (+0.073),
        // SLOT 4 (-0.007), SLOT 6 (-0.087), SLOT 7 (-0.167), plus virtual Slot 9 (-0.247) directly under SLOT 7.
        private static readonly float[] AbilitySlotLocalYs =
        {
            0.393f, 0.313f, 0.233f, 0.153f, 0.073f, -0.007f, -0.087f, -0.167f, -0.247f
        };
        private const float AbilityIconLocalX = 1.048f - 0.1074f;   // Exact vanilla ICON center X in DRAFTING ABILITY ICONS local space
        private const float AbilityIconLocalYOffset = 0.0174f;      // Exact vanilla ICON center Y offset
        private const float AbilityIconLocalZ = 1.0833f - 0.0004f;  // Exact vanilla ICON center Z

        private enum SlotMaskKind
        {
            None,
            Archived,
            Darkroom
        }

        private GameObject _draftUiRoot;
        private PlayMakerFSM _draftUiFsm;
        private GameObject _draftSelector;
        private PlayMakerFSM _draftSelectorFsm;
        private PlayMakerFSM _drawNewFloorPlansFsm;
        private PlayMakerFSM _diceClickFsm;
        private Camera _draftCam;
        private Camera _draftAbilitiesCam;
        private Transform _abilityObjectsRoot;
        private Transform _abilityIconsRoot;
        private readonly Collider[] _draftPlanColliders = new Collider[3];
        private readonly MeshRenderer[] _draftPlanRenderers = new MeshRenderer[3];
        private readonly PlayMakerFSM[] _rotateSlotFsms = new PlayMakerFSM[3];
        private PlayMakerFSM _planManagementFsm;
        private PlayMakerFSM _gridFsm;
        private Transform _roomEnginesRoot;
        private PlayMakerArrayListProxy _outerRoomsPool;
        private PlayMakerFSM _outerRoomTileFsm;
        private PlayMakerFSM _standaloneDoorCodeFsm;
        private Transform _standaloneCullingRoot;
        private Transform _pickupSpawnPoolsRoot;
        private float _nextOuterRefLookupTime;
        private bool _standaloneNonOuterRerouted;

        private bool _draftUiActive;
        private bool _redrawHidden;
        private int _draftSessionId;
        private int _confiscatedSessionId = -1;
        private float _nextPollTime;
        private float _nextDraftRefLookupTime;

        // Cached 5x9 neighbor doorway snapshot (recomputed at most once per draft session)
        private int _neighborCacheSessionId = -1;
        private readonly bool[,] _neighborOccupied = new bool[5, 9];
        private readonly int[,] _neighborDoorMask = new int[5, 9];
        private readonly int[] _validRotScratch = new int[4];
        private readonly int[] _validScoreScratch = new int[4];
        private readonly int[] _validOffEdgeScratch = new int[4];

        // Per-session locked screen anchors (once DRAFT UI finishes sliding in, icons stay 100% motionless!)
        private int _lockedPosSessionId = -1;
        private Vector3 _lastDraftUiPos;
        private int _stableFrames;
        private readonly Vector2[] _lockedImpoundScreenPos = new Vector2[3];
        private Vector2 _lockedSealedScreenPos;

        private readonly DraftChoice[] _currentChoices = new DraftChoice[3];

        private static FennAriesEvidenceFolder _instance;

        private GameObject _storedEngine;
        private string _storedEngineName = "";
        private string _storedRoomName = "";
        private int _storedGemCost;
        private Texture _storedCardTexture;
        private readonly Texture[] _storedDirTextures = new Texture[4];
        private bool _storedIsOrindianBlackprint;
        private bool[] _storedPrefabDoors;
        private bool[] _storedPrefabWindows;
        private bool[] _storedPrefabEntryDoors;
        private string _retrievedRoomName = "";
        private int _retrievedRoomInstanceId;
        private int _retrievedRoomCol = -1;
        private int _retrievedRoomRank = -1;
        private int _usesRemainingToday = 1;
        private bool _exhibitedInCurrentDraft;
        private int _exhibitedSessionId = -1;

        public static int UsesRemainingToday => _instance != null ? Math.Max(0, _instance._usesRemainingToday) : 0;

        public static void GrantMandateBonusUseToday()
        {
            if (_instance == null) return;
            _instance._usesRemainingToday++;
            ExpansionCore.DebugInfo($"[FennAriesEvidenceFolder] Mandate of the Realms -> +1 folder use ({_instance._usesRemainingToday} remaining today).");
        }

        public static bool HasStoredRoom =>
            _instance != null && _instance._storedEngine != null && _instance._usesRemainingToday > 0;

        public static string StoredRoomName =>
            HasStoredRoom ? _instance._storedRoomName : "";

        public static Texture StoredCardTexture =>
            HasStoredRoom ? _instance.GetStoredCardTexture() : null;

        // Pending post-spawn verification & Red Fenn Aries Evidence Window Tape application
        private bool _awaitingProducedRoomSpawn;
        private int _pendingProducedSlot = 3;
        private bool _pendingApplyWindowTape = true;
        private GameObject _pendingProducedEngine;
        private string _pendingProducedRoomName = "";
        private string _pendingProducedEngineName = "";
        private int _pendingProducedCol = -1;
        private int _pendingProducedRank = -1;
        private int _pendingProducedRotSteps;
        private int _pendingProducedEntryWorldSide = -1;
        private bool _pendingProducedStandalone;
        private bool[] _pendingProducedDoors;
        private bool[] _pendingProducedWindows;
        private bool[] _pendingProducedEntryDoors;
        private float _pendingProducedDeadline;
        private int _pendingSettleRoomId;
        private float _pendingSettleReadyAt;
        private GameObject _tempCenterTier1Engine;
        private readonly System.Collections.Generic.HashSet<int> _preProduceRoomIds = new System.Collections.Generic.HashSet<int>();
        private readonly System.Collections.Generic.HashSet<int> _preProducePickupIds = new System.Collections.Generic.HashSet<int>();
        private readonly System.Collections.Generic.List<Transform> _manorOuterRooms = new System.Collections.Generic.List<Transform>();
        private readonly System.Collections.Generic.HashSet<int> _alignedOuterRoomIds = new System.Collections.Generic.HashSet<int>();
        private readonly System.Collections.Generic.HashSet<int> _gridProxyOuterRoomIds = new System.Collections.Generic.HashSet<int>();

        public static bool CanImpoundFromOrindianDraft()
        {
            return _instance != null
                && SigilManager.IsEquipped(RealmId.FennAries)
                && _instance._usesRemainingToday > 0
                && _instance._storedEngine == null;
        }

        public static bool TryImpoundOrindianRoom(string engineName, string displayName)
        {
            return _instance != null && _instance.ImpoundOrindianRoomInternal(engineName, displayName);
        }

        internal static void CaptureQuickSave(QuickSave.PowersQuickSaveData dst)
        {
            if (dst == null || _instance == null) return;
            dst.FennUsesRemaining = _instance._usesRemainingToday;
            dst.FennStoredEngineName = _instance._storedEngine != null ? (_instance._storedEngineName ?? _instance._storedEngine.name ?? "") : "";
            dst.FennStoredRoomName = _instance._storedRoomName ?? "";
            dst.FennStoredGemCost = _instance._storedGemCost;
            dst.FennStoredIsOrindianBlackprint = _instance._storedIsOrindianBlackprint;
            dst.FennRetrievedRoomName = _instance._retrievedRoomName ?? "";
            dst.FennRetrievedCol = _instance._retrievedRoomCol;
            dst.FennRetrievedRank = _instance._retrievedRoomRank;
        }

        internal static void RestoreQuickSave(QuickSave.PowersQuickSaveData src)
        {
            if (src == null || _instance == null) return;
            _instance._usesRemainingToday = Math.Max(0, src.FennUsesRemaining);
            _instance._storedEngine = null;
            _instance._storedEngineName = "";
            _instance._storedRoomName = "";
            _instance._storedGemCost = 0;
            _instance._storedCardTexture = null;
            for (int i = 0; i < 4; i++) _instance._storedDirTextures[i] = null;
            _instance._storedIsOrindianBlackprint = false;

            if (!string.IsNullOrWhiteSpace(src.FennStoredEngineName))
            {
                var eng = BluePrinceFramework.Rooms.DraftPoolService.FindRoomEngine(src.FennStoredEngineName);
                if (eng != null)
                {
                    _instance._storedEngine = eng;
                    _instance._storedEngineName = src.FennStoredEngineName;
                    _instance._storedRoomName = !string.IsNullOrWhiteSpace(src.FennStoredRoomName) ? src.FennStoredRoomName : eng.name;
                    _instance._storedGemCost = src.FennStoredGemCost;
                    _instance._storedIsOrindianBlackprint = src.FennStoredIsOrindianBlackprint;

                    var fsm = eng.GetComponent<PlayMakerFSM>();
                    if (fsm?.FsmVariables != null)
                    {
                        _instance._storedDirTextures[0] = fsm.FsmVariables.FindFsmTexture("NORTH")?.Value;
                        _instance._storedDirTextures[1] = fsm.FsmVariables.FindFsmTexture("EAST")?.Value;
                        _instance._storedDirTextures[2] = fsm.FsmVariables.FindFsmTexture("SOUTH")?.Value;
                        _instance._storedDirTextures[3] = fsm.FsmVariables.FindFsmTexture("WEST")?.Value;
                        _instance._storedCardTexture = _instance._storedDirTextures[0]
                            ?? _instance._storedDirTextures[1]
                            ?? _instance._storedDirTextures[2]
                            ?? _instance._storedDirTextures[3];
                    }
                }
            }

            _instance._retrievedRoomName = src.FennRetrievedRoomName ?? "";
            _instance._retrievedRoomInstanceId = 0;
            _instance._retrievedRoomCol = src.FennRetrievedCol;
            _instance._retrievedRoomRank = src.FennRetrievedRank;

            // Re-apply Fenn Aries red evidence Window Tape immediately to any restored retrieved room
            if (!string.IsNullOrEmpty(_instance._retrievedRoomName) &&
                _instance._retrievedRoomCol >= 0 && _instance._retrievedRoomRank >= 0)
            {
                var pool = ExpansionSceneCache.GetRoomSpawnPools();
                if (pool != null)
                {
                    GetManorGridOrigin(out float originX, out float originZ);
                    float tx = originX + _instance._retrievedRoomCol * 10f;
                    float tz = originZ + _instance._retrievedRoomRank * 10f;
                    for (int i = 0; i < pool.transform.childCount; i++)
                    {
                        var ch = pool.transform.GetChild(i);
                        if (ch == null || !ch.gameObject.activeInHierarchy) continue;
                        Vector3 pos = ch.position;
                        if (Mathf.Abs(pos.x - tx) <= 2.5f && Mathf.Abs(pos.z - tz) <= 2.5f && pos.y > -4f)
                        {
                            _instance._retrievedRoomInstanceId = ch.GetInstanceID();
                            int actualWorldSteps = ((Mathf.RoundToInt(ch.eulerAngles.y / 90f) % 4) + 4) % 4;
                            int mapRotSteps = (actualWorldSteps + 2) % 4;
                            FennAriesWindowTape.ApplyIfNeeded(
                                ch, _instance._retrievedRoomName,
                                _instance._retrievedRoomCol, _instance._retrievedRoomRank,
                                mapRotSteps, null, null, fromRoomEntry: true);
                            break;
                        }
                    }
                }
            }
        }

#if DEBUG
        /// <summary>
        /// Developer debug helper: places any room engine under `/__SYSTEM/The Room Engines/`
        /// directly into the Evidence Folder, ensures Fenn Aries is active for today, and clears
        /// any prior daily consumption/session lock so it can be exhibited in the next draft.
        /// </summary>
        internal static string DebugImpoundRoomInternal(string roomName)
        {
            if (_instance == null)
                return "ERROR: FennAriesEvidenceFolder module is not initialized.";
            return _instance.ImpoundRoomForDebugInternal(roomName);
        }

        private string ImpoundRoomForDebugInternal(string roomName)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(roomName))
                    return "ERROR: roomName is required (e.g. \"VERANDA\").";

                if (GridManager.Instance == null)
                    return "ERROR: Not inside Mount Holly Estate (GridManager.Instance is null).";

                EnsureReferences();

                if (_roomEnginesRoot == null)
                    return "ERROR: Could not locate /__SYSTEM/The Room Engines.";

                GameObject engineGo = ResolveEngineByNameOrDisplay(roomName, out string suggestions);
                if (engineGo == null)
                {
                    return string.IsNullOrEmpty(suggestions)
                        ? $"ERROR: Room engine '{roomName}' not found under /__SYSTEM/The Room Engines."
                        : $"ERROR: Room engine '{roomName}' not found. Close matches: {suggestions}";
                }

                var efsm = engineGo.GetComponent<PlayMakerFSM>();
                string displayName = efsm?.FsmVariables.FindFsmString("ROOM NAME")?.Value;
                if (string.IsNullOrEmpty(displayName))
                    displayName = engineGo.name;

                if (IsOuterRoomEngine(engineGo, displayName))
                    return $"ERROR: Outer Room '{displayName}' cannot be impounded into the Evidence Folder.";

                // Cancel any prior active exhibition / pending spawn state cleanly
                if (_exhibitedInCurrentDraft)
                    CancelActiveExhibition(reignoreStored: false);
                _awaitingProducedRoomSpawn = false;
                _pendingSettleRoomId = 0;
                _pendingSettleReadyAt = 0f;
                CleanupTempCenterTier1Injection();

                // Release any previously stored different room back to RoomDraftHelper
                if (_storedEngine != null && _storedEngine.Pointer != engineGo.Pointer)
                {
                    try
                    {
                        if (_storedIsOrindianBlackprint)
                            PruneEngineFromCenterTier1(_storedEngine);
                        var helper = GameBridge.Find<RoomDraftHelper>(h => h != null);
                        helper?.UnignoreRoom(_storedEngine);
                    }
                    catch { /* safeguard */ }
                }

                _storedEngine = engineGo;
                _storedEngineName = engineGo.name;
                _storedRoomName = displayName;
                _storedGemCost = efsm?.FsmVariables.FindFsmInt("GEM COST")?.Value ?? 0;
                _storedCardTexture = ResolveCardTextureForEngine(engineGo, draftSlot: 0);
                _storedIsOrindianBlackprint = (engineGo.name ?? "").IndexOf("ORINDIAN", StringComparison.OrdinalIgnoreCase) >= 0;
                InspectEngineWalls(_storedEngine, out _storedPrefabDoors, out _storedPrefabWindows, out _storedPrefabEntryDoors);

                if (_usesRemainingToday <= 0) _usesRemainingToday = 1;
                _retrievedRoomName = "";
                _retrievedRoomInstanceId = 0;
                _retrievedRoomCol = -1;
                _retrievedRoomRank = -1;
                _confiscatedSessionId = -1;
                _exhibitedInCurrentDraft = false;
                _exhibitedSessionId = -1;

                RemoveEngineFromActiveDraftPool(_storedEngine);
                SigilManager.DebugForceEquipToday(RealmId.FennAries);

                if (_draftUiActive)
                    UpdateDovecoteFolderIcons();
                else
                    _nextPollTime = 0f;

                string msg = $"Evidence Folder now holds '{_storedRoomName}' (ready for next draft).";
                ExpansionCore.DebugInfo($"[FennAriesEvidenceFolder] [Debug] {msg} (engine='{_storedEngineName}', gems={_storedGemCost})");
                return msg;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[FennAriesEvidenceFolder] DebugImpoundRoomInternal('{roomName}') failed: {ex.Message}");
                return $"ERROR: Exception while impounding '{roomName}': {ex.Message}";
            }
        }

        /// <summary>
        /// Developer testing helper: forces any room engine under `/__SYSTEM/The Room Engines/`
        /// into an active Draft UI slot (default Slot 1, 0 gem cost) with a validated doorway rotation
        /// and post-spawn yaw check, without mutating real Fenn Aries Evidence Folder gameplay state.
        /// </summary>
        internal static string DebugForceDraftRoomInternal(string roomName, int slot = 1, bool zeroGemCost = true)
        {
            if (_instance == null)
                return "ERROR: FennAriesEvidenceFolder module is not initialized.";
            return _instance.ForceDraftRoomInternal(roomName, slot, zeroGemCost);
        }

        private string ForceDraftRoomInternal(string roomName, int slot, bool zeroGemCost)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(roomName))
                    return "ERROR: roomName is required (e.g. \"CHAPEL\", \"PARLOR\", \"OASIS\").";

                if (GridManager.Instance == null)
                    return "ERROR: Not inside Mount Holly Estate (GridManager.Instance is null).";

                slot = Mathf.Clamp(slot, 1, 3);
                EnsureReferences();

                if (!CheckDraftUiActive())
                    return "ERROR: Draft UI is not active. Call move_to_door + interact_with_door first.";

                if (_roomEnginesRoot == null)
                    return "ERROR: Could not locate /__SYSTEM/The Room Engines.";

                GameObject engineGo = ResolveEngineByNameOrDisplay(roomName, out string suggestions);
                if (engineGo == null)
                {
                    return string.IsNullOrEmpty(suggestions)
                        ? $"ERROR: Room engine '{roomName}' not found under /__SYSTEM/The Room Engines."
                        : $"ERROR: Room engine '{roomName}' not found. Close matches: {suggestions}";
                }

                var engineFsm = engineGo.GetComponent<PlayMakerFSM>();
                string displayName = engineFsm?.FsmVariables.FindFsmString("ROOM NAME")?.Value;
                if (string.IsNullOrEmpty(displayName)) displayName = engineGo.name;

                InspectEngineWalls(engineGo, out var doors, out var windows, out var entryDoors);
                if (!TryFindValidRotationForWalls(
                    doors,
                    windows,
                    displayName,
                    out int rotSteps,
                    out int validRotCount,
                    out int cardinalSteps,
                    out int targetCol,
                    out int targetRank,
                    out bool standalone,
                    out string blockReason,
                    allowInteriorWindows: true,
                    entryDoors: entryDoors))
                {
                    return $"ERROR: {blockReason} (Try drafting from Entrance Hall N Door or an interior threshold.)";
                }

                var helper = GameBridge.Find<RoomDraftHelper>(h => h != null);
                if (helper != null)
                    helper.UnignoreRoom(engineGo);

                var poolRem = engineFsm?.FsmVariables.FindFsmBool("POOL REMOVAL");
                if (poolRem != null) poolRem.Value = false;

                WriteEngineToDraftSlot(
                    slot,
                    engineGo,
                    rotSteps,
                    cardinalSteps,
                    out string resolvedRoomName,
                    out int appliedGemCost,
                    overrideGemCost: zeroGemCost ? 0 : (int?)null,
                    validRots: _validRotScratch,
                    validRotCount: validRotCount,
                    clearMaskState: true);

                if (standalone && !IsOuterRoomEngine(engineGo, resolvedRoomName))
                    SetStandaloneDoorAllowNonOuterSpawn(true);

                // Ensure room engine is recognized by PLAN MANAGEMENT during spawn without leaking into pool
                CleanupTempCenterTier1Injection();
                bool isOrindianOnly = (engineGo.name ?? "").IndexOf("ORINDIAN", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!isOrindianOnly)
                {
                    if (EnsureEngineInActiveDraftLists(engineGo))
                        _tempCenterTier1Engine = engineGo;
                }
                else
                {
                    PruneEngineFromCenterTier1(engineGo);
                }

                _preProduceRoomIds.Clear();
                var existingPool = ExpansionSceneCache.GetRoomSpawnPools();
                if (existingPool != null)
                {
                    for (int i = 0; i < existingPool.transform.childCount; i++)
                    {
                        var ch = existingPool.transform.GetChild(i);
                        if (ch != null && ch.gameObject.activeInHierarchy && ch.position.y > -50f)
                            _preProduceRoomIds.Add(ch.GetInstanceID());
                    }
                }
                SnapshotPreProducePickups();

                _awaitingProducedRoomSpawn = true;
                _pendingProducedSlot = slot;
                _pendingApplyWindowTape = false;
                _pendingProducedEngine = engineGo;
                _pendingProducedRoomName = resolvedRoomName;
                _pendingProducedEngineName = engineGo.name;
                _pendingProducedCol = targetCol;
                _pendingProducedRank = targetRank;
                _pendingProducedRotSteps = rotSteps;
                _pendingProducedEntryWorldSide = (cardinalSteps + 2) % 4;
                _pendingProducedStandalone = standalone;
                _pendingProducedDoors = doors;
                _pendingProducedWindows = windows;
                _pendingProducedEntryDoors = entryDoors;
                _pendingProducedDeadline = Time.unscaledTime + 30.0f;
                _pendingSettleRoomId = 0;
                _pendingSettleReadyAt = 0f;

                string msg =
                    $"OK: Forced '{resolvedRoomName}' (engine='{engineGo.name}') into Draft Slot {slot} " +
                    $"(rot={rotSteps * 90}°, card={cardinalSteps * 90}°, tile=({targetCol},{targetRank}), gemCost={appliedGemCost}). " +
                    $"Call select_draft_choice(index={slot - 1}) to draft.";
                ExpansionCore.DebugInfo($"[DebugForceDraft] {msg}");
                return msg;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[DebugForceDraft] Failed forcing '{roomName}': {ex.Message}");
                return $"ERROR: Exception while forcing '{roomName}': {ex.Message}";
            }
        }
#endif

        private GameObject ResolveEngineByNameOrDisplay(string query, out string suggestions)
        {
            suggestions = "";
            if (_roomEnginesRoot == null || string.IsNullOrWhiteSpace(query)) return null;

            string trimmed = query.Trim();
            var direct = _roomEnginesRoot.Find(trimmed) ?? _roomEnginesRoot.Find(trimmed.ToUpperInvariant());
            if (direct != null) return direct.gameObject;

            string normQuery = NormalizeKey(trimmed);
            var closeMatches = new System.Collections.Generic.List<string>();

            for (int i = 0; i < _roomEnginesRoot.childCount; i++)
            {
                var ch = _roomEnginesRoot.GetChild(i);
                if (ch == null) continue;

                string engName = ch.name ?? "";
                if (string.Equals(engName, trimmed, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(NormalizeKey(engName), normQuery, StringComparison.OrdinalIgnoreCase))
                    return ch.gameObject;

                var fsm = ch.GetComponent<PlayMakerFSM>();
                string roomDisp = fsm?.FsmVariables.FindFsmString("ROOM NAME")?.Value ?? "";
                if (!string.IsNullOrEmpty(roomDisp) &&
                    (string.Equals(roomDisp, trimmed, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(NormalizeKey(roomDisp), normQuery, StringComparison.OrdinalIgnoreCase)))
                    return ch.gameObject;

                if (closeMatches.Count < 5 && normQuery.Length >= 3 &&
                    (NormalizeKey(engName).Contains(normQuery) || NormalizeKey(roomDisp).Contains(normQuery)))
                {
                    closeMatches.Add(string.IsNullOrEmpty(roomDisp) ? engName : $"{engName} ({roomDisp})");
                }
            }

            if (closeMatches.Count > 0)
                suggestions = string.Join(", ", closeMatches);
            return null;
        }

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
            ExpansionRegistry.DraftedRoomChanged += OnDraftedRoomChanged;
            ResetDailyState();
        }

        public void OnNewDay(int dayNumber)
        {
            ResetDailyState();
            _draftUiRoot = null;
            _draftUiFsm = null;
            _draftSelector = null;
            _draftSelectorFsm = null;
            _drawNewFloorPlansFsm = null;
            _diceClickFsm = null;
            _draftCam = null;
            _draftAbilitiesCam = null;
            _abilityObjectsRoot = null;
            _abilityIconsRoot = null;
            for (int i = 0; i < 3; i++)
            {
                _draftPlanColliders[i] = null;
                _draftPlanRenderers[i] = null;
                _rotateSlotFsms[i] = null;
            }
            _planManagementFsm = null;
            _gridFsm = null;
            _roomEnginesRoot = null;
            _outerRoomsPool = null;
            _outerRoomTileFsm = null;
            _standaloneDoorCodeFsm = null;
            _standaloneCullingRoot = null;
            _pickupSpawnPoolsRoot = null;
            _nextOuterRefLookupTime = 0f;
            _standaloneNonOuterRerouted = false;
        }

        private void ResetDailyState()
        {
            if (_storedEngine != null)
            {
                try
                {
                    if (_storedIsOrindianBlackprint)
                        PruneEngineFromCenterTier1(_storedEngine);
                    var helper = GameBridge.Find<RoomDraftHelper>(h => h != null);
                    helper?.UnignoreRoom(_storedEngine);
                }
                catch { /* scene may already be unloading */ }
            }
            if (_tempCenterTier1Engine != null)
            {
                PruneEngineFromCenterTier1(_tempCenterTier1Engine);
                _tempCenterTier1Engine = null;
            }
            _preProduceRoomIds.Clear();
            _preProducePickupIds.Clear();
            _manorOuterRooms.Clear();
            _alignedOuterRoomIds.Clear();
            _gridProxyOuterRoomIds.Clear();
            _draftUiActive = false;
            _redrawHidden = false;
            _draftSessionId = 0;
            _confiscatedSessionId = -1;
            _neighborCacheSessionId = -1;
            _lockedPosSessionId = -1;
            _stableFrames = 0;
            _storedEngine = null;
            _storedEngineName = "";
            _storedRoomName = "";
            _storedGemCost = 0;
            _storedCardTexture = null;
            for (int i = 0; i < 4; i++) _storedDirTextures[i] = null;
            _storedIsOrindianBlackprint = false;
            _storedPrefabDoors = null;
            _storedPrefabWindows = null;
            _storedPrefabEntryDoors = null;
            _retrievedRoomName = "";
            _retrievedRoomInstanceId = 0;
            _retrievedRoomCol = -1;
            _retrievedRoomRank = -1;
            _usesRemainingToday = 1;
            _exhibitedInCurrentDraft = false;
            _exhibitedSessionId = -1;
            _awaitingProducedRoomSpawn = false;
            _pendingProducedSlot = 3;
            _pendingApplyWindowTape = true;
            _pendingProducedEngine = null;
            _pendingProducedRoomName = "";
            _pendingProducedEngineName = "";
            _pendingProducedEntryWorldSide = -1;
            _pendingSettleRoomId = 0;
            _pendingSettleReadyAt = 0f;
            for (int i = 0; i < 3; i++) _currentChoices[i] = null;
            NativeBlueprintUi.HideDraftIcons();
        }

        public string GetStatusLine()
        {
            if (!SigilManager.IsEquipped(RealmId.FennAries))
                return "Dormant";
            if (_usesRemainingToday <= 0)
                return $"The folder has served its writ today ({_retrievedRoomName}).";
            if (_storedEngine != null)
                return _usesRemainingToday > 1
                    ? $"Within the folder rests '{_storedRoomName}' ({_usesRemainingToday} uses remaining today)."
                    : $"Within the folder rests '{_storedRoomName}'.";
            return _usesRemainingToday > 1
                ? $"Look beneath the offered floorplans when drafting ({_usesRemainingToday} uses remaining today)."
                : "Look beneath the offered floorplans when drafting.";
        }

        public bool CanActivateNow(out string reasonIfNot)
        {
            reasonIfNot = "Used directly beside the offered floorplans while drafting.";
            return false;
        }

        public void Activate() { }

        public void OnUpdate()
        {
            try
            {
                // Watch after producing a room from the folder to verify rotation & tape interior windows
                if (_awaitingProducedRoomSpawn)
                {
                    if (_draftSelector != null && _draftSelector.activeInHierarchy)
                    {
                        // Keep deadline alive while the player is still viewing the draft screen
                        _pendingProducedDeadline = Time.unscaledTime + 15.0f;
                    }

                    if (Time.unscaledTime > _pendingProducedDeadline)
                    {
                        if (_exhibitedInCurrentDraft)
                            CancelActiveExhibition(reignoreStored: true);
                        else
                        {
                            _awaitingProducedRoomSpawn = false;
                            CleanupTempCenterTier1Injection();
                        }
                    }
                    else
                    {
                        TryFinalizeProducedRoomInstance();
                    }
                }

                if (!SigilManager.IsEquipped(RealmId.FennAries) || _usesRemainingToday <= 0)
                {
                    if (_draftUiActive)
                    {
                        _draftUiActive = false;
                        NativeBlueprintUi.HideDraftIcons();
                    }
                    return;
                }

                // Hide custom draft icons immediately on the exact frame a vanilla redraw (Ivory Dice, Study, etc.)
                // starts, without waiting for the 0.12s poll or falsely ending the draft session.
                if (_draftUiActive)
                {
                    if (IsDraftRedrawAnimatingInternal())
                    {
                        if (!_redrawHidden)
                        {
                            _redrawHidden = true;
                            NativeBlueprintUi.HideDraftIcons();
                        }
                        return;
                    }
                    if (_redrawHidden)
                    {
                        _redrawHidden = false;
                        _nextPollTime = 0f;
                    }
                }

                if (Time.unscaledTime < _nextPollTime) return;
                _nextPollTime = Time.unscaledTime + 0.12f;

                bool nowActive = CheckDraftUiActive() && !NativeBlueprintUi.HasActiveModal;
                if (nowActive && IsDraftRedrawAnimatingInternal())
                {
                    _draftUiActive = true;
                    _redrawHidden = true;
                    NativeBlueprintUi.HideDraftIcons();
                    return;
                }
                if (nowActive && !_draftUiActive)
                {
                    _draftSessionId++;
                    _lockedPosSessionId = -1;
                    _stableFrames = 0;
                    _neighborCacheSessionId = -1;
                    if (_exhibitedInCurrentDraft && _exhibitedSessionId != _draftSessionId)
                        CancelActiveExhibition(reignoreStored: true);
                    RefreshDraftChoices();
                    UpdateDovecoteFolderIcons();
                }
                else if (nowActive)
                {
                    RefreshDraftChoices();
                    UpdateDovecoteFolderIcons();
                }
                else if (!nowActive && _draftUiActive)
                {
                    NativeBlueprintUi.HideDraftIcons();
                    for (int i = 0; i < 3; i++) _currentChoices[i] = null;

                    if (_exhibitedInCurrentDraft)
                    {
                        if (WasExhibitedRoomDrafted())
                        {
                            ConfirmExhibitedRoomConsumed();
                        }
                        else
                        {
                            CancelActiveExhibition(reignoreStored: true);
                        }
                    }
                    else if (!_awaitingProducedRoomSpawn)
                    {
                        CleanupTempCenterTier1Injection();
                    }
                }

                _draftUiActive = nowActive;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[FennAriesEvidenceFolder] OnUpdate error: {ex.Message}");
            }
        }


        private void OnDraftedRoomChanged(string roomName)
        {
            if (_manorOuterRooms.Count > 0)
                RefreshTrackedManorOuterRooms();

            if (_awaitingProducedRoomSpawn)
            {
                TryFinalizeProducedRoomInstance();
                if (_awaitingProducedRoomSpawn)
                    return; // Wait for the post-spawn settle window to complete cleanly
            }

            // Event-driven safety net (zero per-frame cost): whenever the player steps into either the
            // Evidence-Folder-produced room or any strictly edge-windowed room (Veranda/Terrace/Patio/etc.)
            // placed off the manor perimeter, verify its live geometry & seal interior-facing windows!
            try
            {
                var gm = GridManager.Instance;
                var lr = gm != null ? gm.LastRoom : null;
                if (lr == null) return;

                string clean = MoraJaiHouseManager.CleanRoomName(lr.name);
                if (string.IsNullOrEmpty(clean)) return;

                if (!TryComputeGridTileFromWorldPos(lr.transform.position, out int col, out int rank))
                    return;

                bool matchesRetrievedName =
                    !string.IsNullOrEmpty(_retrievedRoomName) &&
                    string.Equals(clean, _retrievedRoomName, StringComparison.OrdinalIgnoreCase);

                bool matchesRetrieved = false;
                if (matchesRetrievedName)
                {
                    if (_retrievedRoomInstanceId != 0)
                        matchesRetrieved = lr.transform.GetInstanceID() == _retrievedRoomInstanceId;
                    else if (_retrievedRoomCol >= 0 && _retrievedRoomRank >= 0)
                        matchesRetrieved = col == _retrievedRoomCol && rank == _retrievedRoomRank;
                    else
                        matchesRetrieved = true;
                }

                // When the room was NOT produced from the Evidence Folder, only run the safety-net fallback
                // (e.g., after a mid-day QuickSave reload) if Fenn Aries is equipped AND a strictly edge-windowed
                // room (Veranda/Terrace/Patio/Greenhouse/Conservatory/Morning Room) sits strictly in the manor interior;
                // never tape normally drafted interior rooms (like Solarium) or edge rooms!
                bool isStrictInterior = col >= 1 && col <= 3 && rank >= 1 && rank <= 7;
                bool matchesInteriorEdgeFallback =
                    !matchesRetrieved &&
                    SigilManager.IsEquipped(RealmId.FennAries) &&
                    isStrictInterior &&
                    FennAriesWindowTape.IsStrictlyEdgeWindowRoom(clean);

                if (!matchesRetrieved && !matchesInteriorEdgeFallback)
                    return;

                // Convert world eulerAngles.y back to map rotation steps (worldYaw = (mapRot + 2) * 90°).
                int actualWorldSteps = ((Mathf.RoundToInt(lr.transform.eulerAngles.y / 90f) % 4) + 4) % 4;
                int mapRotSteps = (actualWorldSteps + 2) % 4;
                FennAriesWindowTape.ApplyIfNeeded(lr.transform, clean, col, rank, mapRotSteps, null, null, fromRoomEntry: true);
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[FennAriesEvidenceFolder] OnDraftedRoomChanged window-tape check error: {ex.Message}");
            }
        }

        // --------------------------------------------------------------------
        // Dovecote / Dancer-Style Static Draft Icons (Zero Hover Movement, Zero Pop-Ups!)
        // --------------------------------------------------------------------
        private void UpdateDovecoteFolderIcons()
        {
            if (_usesRemainingToday <= 0 || !SigilManager.IsEquipped(RealmId.FennAries))
            {
                NativeBlueprintUi.HideDraftIcons();
                return;
            }

            UpdateStableScreenAnchors();

            // State 1: Folder empty -> place crisp non-moving crimson folder tab tucked onto the top-right corner of each card frame
            if (_storedEngine == null)
            {
                bool anyShown = false;
                for (int i = 0; i < 3; i++)
                {
                    var choice = _currentChoices[i];
                    if (choice == null || choice.Engine == null || IsImpoundForbidden(choice.Engine, choice.RoomName))
                    {
                        NativeBlueprintUi.HideDraftIcon(i);
                        continue;
                    }

                    Vector2 iconScreenPos = _lockedImpoundScreenPos[i];
                    var captured = choice;
                    SlotMaskKind maskKind = GetSlotMaskKind(i, out _);
                    string hoverSub;
                    if (maskKind == SlotMaskKind.Archived)
                        hoverSub = "Impound Archived Floorplan";
                    else if (maskKind == SlotMaskKind.Darkroom)
                        hoverSub = "Impound Darkened Floorplan";
                    else
                    {
                        string roomTitle = string.IsNullOrEmpty(captured.RoomName) ? captured.Engine.name : captured.RoomName;
                        hoverSub = $"Impound {roomTitle}";
                    }

                    NativeBlueprintUi.SetDraftIcon(
                        i,
                        iconScreenPos,
                        sealedState: false,
                        hoverTitle: "Evidence Folder",
                        hoverSub: hoverSub,
                        onClick: () => ConfiscateChoice(captured),
                        enabled: true,
                        caption: null,
                        peekingCardTexture: null,
                        labelHeader: null,
                        suppressColliderOnHover: _draftPlanColliders[i]);
                    anyShown = true;
                }

                if (!anyShown) NativeBlueprintUi.HideDraftIcons();
                return;
            }

            // State 2: Room already impounded in THIS draft -> stay quiet until a later draft
            if (_draftSessionId <= _confiscatedSessionId)
            {
                NativeBlueprintUi.HideDraftIcons();
                return;
            }

            // State 2b: Already exhibited into Slot 3 in this draft -> stay hidden while Slot 3 still holds it;
            // if a reroll (Ivory Dice / Study / Classroom / Ink Well) replaced Slot 3, restore folder immediately!
            if (_exhibitedInCurrentDraft)
            {
                var slot3Engine = _currentChoices[2]?.Engine;
                if (slot3Engine != null && slot3Engine.Pointer == _storedEngine.Pointer)
                {
                    NativeBlueprintUi.HideDraftIcons();
                    return;
                }
                CancelActiveExhibition(reignoreStored: true);
            }

            // State 3: Room impounded from an earlier draft -> snap cleanly into the first unused right-column ability slot!
            // Hide only extra slots (1..3) so slot 0 preserves its hover state cleanly across 0.12s updates (zero hover flicker!).
            NativeBlueprintUi.HideDraftIconsFrom(1);
            bool canPlace = TryFindValidPlacementRotation(out int validRotSteps, out _, out int validCardSteps, out _, out _, out _, out string blockReason);
            int preferredDir = canPlace ? ((validRotSteps - validCardSteps + 4) % 4) : -1;
            Texture peekTex = GetStoredCardTexture(preferredDir);
            Vector2 dynamicSealedPos = ComputeDynamicSealedRightColumnScreenPos();

            string exhibitSub = blockReason;
            if (canPlace)
            {
                if (_storedGemCost <= 0)
                {
                    exhibitSub = "Exhibit from Evidence Folder";
                }
                else
                {
                    string gemLabel = _storedGemCost == 1 ? "1 Gem" : $"{_storedGemCost} Gems";
                    bool hovelActive = _draftUiFsm != null && (_draftUiFsm.FsmVariables.FindFsmBool("hovel")?.Value == true);
                    if (hovelActive)
                    {
                        exhibitSub = $"Exhibit ({gemLabel} / Hovel Steps)";
                    }
                    else
                    {
                        int curGems = GameBridge.Count("Gems");
                        exhibitSub = (curGems < 0 || curGems >= _storedGemCost)
                            ? $"Exhibit from Evidence Folder ({gemLabel})"
                            : $"Exhibit ({gemLabel} — you have {curGems})";
                    }
                }
            }

            NativeBlueprintUi.SetDraftIcon(
                0,
                dynamicSealedPos,
                sealedState: true,
                hoverTitle: _storedRoomName,
                hoverSub: exhibitSub,
                onClick: canPlace
                    ? (Action)InjectStoredRoomIntoSlot3
                    : () => World.NativeItemFoundShowcase.PlaySoftClickSound(),
                enabled: canPlace,
                caption: _storedRoomName,
                peekingCardTexture: peekTex,
                labelHeader: "EXHIBIT");
        }

        private Texture GetStoredCardTexture(int preferredDirSteps = -1)
        {
            if (preferredDirSteps >= 0 && preferredDirSteps < 4 && _storedDirTextures[preferredDirSteps] != null)
                return _storedDirTextures[preferredDirSteps];
            if (_storedCardTexture != null) return _storedCardTexture;
            if (_storedEngine == null) return null;
            _storedCardTexture = ResolveCardTextureForEngine(_storedEngine, draftSlot: 0);
            return _storedCardTexture;
        }

        private Texture ResolveCardTextureForEngine(GameObject engineGo, int draftSlot)
        {
            for (int i = 0; i < 4; i++) _storedDirTextures[i] = null;
            if (engineGo != null)
            {
                var efsm = engineGo.GetComponent<PlayMakerFSM>();
                if (efsm != null)
                {
                    var vars = efsm.FsmVariables;
                    Texture firstFound = null;
                    for (int d = 0; d < DirectionKeys.Length; d++)
                    {
                        Texture dt = vars.FindFsmTexture(DirectionKeys[d])?.Value;
                        _storedDirTextures[d] = dt;
                        if (firstFound == null && dt != null) firstFound = dt;
                    }
                    if (_storedDirTextures[0] != null) return _storedDirTextures[0];
                    if (firstFound != null) return firstFound;
                }
            }

            if (draftSlot >= 1 && draftSlot <= 3)
            {
                if (_planManagementFsm != null)
                {
                    var vars = _planManagementFsm.FsmVariables;
                    Texture t = vars.FindFsmTexture($"PLAN{draftSlot} - DRAFT")?.Value
                             ?? vars.FindFsmTexture($"PLAN{draftSlot} - MAP")?.Value;
                    if (t != null) return t;
                }
                if (_draftUiRoot != null)
                {
                    var planT = _draftUiRoot.transform.Find($"DRAFT PLAN {draftSlot}");
                    var mr = planT != null ? planT.GetComponent<MeshRenderer>() : null;
                    if (mr != null && mr.material != null && mr.material.mainTexture != null)
                        return mr.material.mainTexture;
                }
            }
            return null;
        }

        /// <summary>
        /// Projects fixed, non-scaling DRAFT UI local anchors (never MeshRenderer bounds of DRAFT PLAN 1..3!)
        /// and freezes the screen coordinates once DRAFT UI finishes its slide-in animation so hovering
        /// a floorplan card NEVER shifts the corner folder icons by even a single pixel.
        /// </summary>
        private void UpdateStableScreenAnchors()
        {
            if (_lockedPosSessionId == _draftSessionId)
                return;

            EnsureReferences();

            // Fallback screen positions (16:9 normalized, top-right corners of the 3 cards)
            float[] fallbackImpoundX = { 0.467f, 0.655f, 0.842f };
            for (int i = 0; i < 3; i++)
                _lockedImpoundScreenPos[i] = new Vector2(Screen.width * fallbackImpoundX[i], Screen.height * 0.816f);
            _lockedSealedScreenPos = new Vector2(Screen.width * 0.902f, Screen.height * 0.635f);

            if (_draftUiRoot == null || _draftCam == null || !_draftCam.enabled)
                return;

            Transform uiT = _draftUiRoot.transform;

            for (int i = 0; i < 3; i++)
            {
                Vector3 worldAnchor = uiT.TransformPoint(StaticImpoundLocalAnchors[i]);
                Vector3 sp = _draftCam.WorldToScreenPoint(worldAnchor);
                if (sp.z > 0.05f && sp.x > 40f && sp.x < Screen.width - 40f && sp.y > 40f && sp.y < Screen.height - 40f)
                    _lockedImpoundScreenPos[i] = new Vector2(sp.x, sp.y);
            }

            // Lock corner positions for the rest of this draft session once DRAFT UI stops sliding in
            Vector3 curPos = uiT.position;
            if ((curPos - _lastDraftUiPos).sqrMagnitude < 0.0004f)
            {
                _stableFrames++;
                if (_stableFrames >= 2)
                    _lockedPosSessionId = _draftSessionId;
            }
            else
            {
                _stableFrames = 0;
            }
            _lastDraftUiPos = curPos;
        }

        /// <summary>
        /// Dynamically snaps the Sealed "EXHIBIT" folder icon into the first unused vertical slot directly
        /// beneath whatever vanilla drafting abilities are currently active in the right-hand column
        /// (falling back to SLOT 0 when no vanilla abilities are active, or virtual Slot 9 under SLOT 7 when all 8 are filled).
        /// </summary>
        private Vector2 ComputeDynamicSealedRightColumnScreenPos()
        {
            EnsureReferences();

            Camera projCam = (_draftAbilitiesCam != null && _draftAbilitiesCam.enabled) ? _draftAbilitiesCam : _draftCam;
            if (_abilityIconsRoot == null || projCam == null || !projCam.enabled)
                return _lockedSealedScreenPos;

            int lowestOccupiedSlot = -1;
            if (_abilityObjectsRoot != null)
            {
                int childCount = _abilityObjectsRoot.childCount;
                for (int i = 0; i < childCount; i++)
                {
                    var ch = _abilityObjectsRoot.GetChild(i);
                    if (ch == null || !ch.gameObject.activeInHierarchy) continue;

                    string n = ch.name;
                    if (string.Equals(n, "Temp", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(n, "old backup", StringComparison.OrdinalIgnoreCase))
                        continue;

                    // Skip ability objects whose visual TEXT child is currently suppressed (e.g. Knight's Shield without Red Rooms)
                    var txtTf = ch.Find("TEXT");
                    if (txtTf != null && !txtTf.gameObject.activeSelf)
                        continue;

                    float localY = _abilityIconsRoot.InverseTransformPoint(ch.position).y;
                    int bestIdx = -1;
                    float bestDist = 0.045f;
                    for (int s = 0; s < 8; s++)
                    {
                        float d = Mathf.Abs(localY - AbilitySlotLocalYs[s]);
                        if (d < bestDist)
                        {
                            bestDist = d;
                            bestIdx = s;
                        }
                    }
                    if (bestIdx > lowestOccupiedSlot)
                        lowestOccupiedSlot = bestIdx;
                }
            }

            // If no vanilla abilities are active, sit at SLOT 0 (index 2, natural right-margin center);
            // otherwise snap directly beneath the lowest active vanilla ability (up to virtual Slot 9 at index 8).
            int targetSlot = lowestOccupiedSlot < 0
                ? 2
                : Mathf.Clamp(lowestOccupiedSlot + 1, 0, AbilitySlotLocalYs.Length - 1);

            Vector3 localPos = new Vector3(
                AbilityIconLocalX,
                AbilitySlotLocalYs[targetSlot] + AbilityIconLocalYOffset,
                AbilityIconLocalZ);
            Vector3 worldPos = _abilityIconsRoot.TransformPoint(localPos);
            Vector3 sp = projCam.WorldToScreenPoint(worldPos);
            if (sp.z > 0.05f && sp.x > 40f && sp.x < Screen.width - 20f && sp.y > 40f && sp.y < Screen.height - 40f)
            {
                _lockedSealedScreenPos = new Vector2(sp.x, sp.y);
                return _lockedSealedScreenPos;
            }
            return _lockedSealedScreenPos;
        }

        // --------------------------------------------------------------------
        // Vanilla Draft Pool Detection & Doorway / Rotation Compatibility
        // --------------------------------------------------------------------
        private bool CheckDraftUiActive()
        {
            if (NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen())
                return false;

            if ((_draftSelector == null || _draftUiRoot == null || _draftCam == null || _planManagementFsm == null || _gridFsm == null) &&
                Time.unscaledTime >= _nextDraftRefLookupTime)
            {
                _nextDraftRefLookupTime = Time.unscaledTime + 1.0f;
                EnsureReferences();
            }

            if (_draftCam == null || !_draftCam.enabled || !_draftCam.gameObject.activeInHierarchy)
                return false;
            if (_draftUiRoot == null || !_draftUiRoot.activeInHierarchy)
                return false;

            // Blue Prince activates Draft Controller Selector specifically when a draft spread is open for selection
            if (_draftSelector == null || !_draftSelector.activeInHierarchy)
                return false;

            bool hasPlanEngine = _planManagementFsm != null &&
                _planManagementFsm.FsmVariables.FindFsmGameObject("PLAN1 - ENGINE")?.Value != null;
            var plan1 = _draftUiRoot.transform.Find("DRAFT PLAN 1");
            if (!hasPlanEngine && (plan1 == null || !plan1.gameObject.activeInHierarchy))
                return false;

            return true;
        }

        private void EnsureReferences()
        {
            if (_planManagementFsm == null)
            {
                var pm = GameObject.Find("/__SYSTEM/THE DRAFT/PLAN MANAGEMENT");
                if (pm != null) _planManagementFsm = pm.GetComponent<PlayMakerFSM>();
            }
            if (_gridFsm == null)
            {
                var grid = GameObject.Find("/__SYSTEM/THE GRID");
                if (grid != null) _gridFsm = grid.GetComponent<PlayMakerFSM>();
            }
            if (_roomEnginesRoot == null)
            {
                var engines = ExpansionSceneCache.GetRoomEngines();
                if (engines != null) _roomEnginesRoot = engines.transform;
            }
            if (_draftUiRoot == null)
                _draftUiRoot = GameObject.Find("/__SYSTEM/THE DRAFT/anchor/DRAFT UI");
            if (_draftUiFsm == null && _draftUiRoot != null)
                _draftUiFsm = _draftUiRoot.GetComponent<PlayMakerFSM>();
            // Transform.Find locates Draft Controller Selector even while inactive (GameObject.Find misses it!)
            if (_draftSelector == null && _draftUiRoot != null)
            {
                var selT = _draftUiRoot.transform.Find("Draft Controller Selector");
                if (selT != null) _draftSelector = selT.gameObject;
            }
            if (_draftSelectorFsm == null && _draftSelector != null)
                _draftSelectorFsm = _draftSelector.GetComponent<PlayMakerFSM>();
            if (_drawNewFloorPlansFsm == null && _draftUiRoot != null)
            {
                var drawT = _draftUiRoot.transform.Find("Draw New Floor Plans");
                if (drawT != null) _drawNewFloorPlansFsm = drawT.GetComponent<PlayMakerFSM>();
            }
            if (_abilityObjectsRoot == null && _draftUiRoot != null)
                _abilityObjectsRoot = _draftUiRoot.transform.Find("Drafting Actions/Drafting Ability Objects");
            if (_diceClickFsm == null && _abilityObjectsRoot != null)
            {
                var diceClickT = _abilityObjectsRoot.Find("DICE (slot x)/CLICK fsm");
                if (diceClickT != null) _diceClickFsm = diceClickT.GetComponent<PlayMakerFSM>();
            }
            if (_abilityIconsRoot == null && _draftUiRoot != null)
                _abilityIconsRoot = _draftUiRoot.transform.Find("Drafting Actions/DRAFTING ABILITY ICONS");
            if (_draftUiRoot != null)
            {
                for (int i = 0; i < 3; i++)
                {
                    if (_draftPlanColliders[i] == null || _draftPlanRenderers[i] == null)
                    {
                        var planT = _draftUiRoot.transform.Find($"DRAFT PLAN {i + 1}");
                        if (planT != null)
                        {
                            if (_draftPlanColliders[i] == null) _draftPlanColliders[i] = planT.GetComponent<Collider>();
                            if (_draftPlanRenderers[i] == null) _draftPlanRenderers[i] = planT.GetComponent<MeshRenderer>();
                        }
                    }
                    if (_rotateSlotFsms[i] == null)
                    {
                        var rotT = _draftUiRoot.transform.Find($"Draw New Floor Plans/ROTATION/Rotate {i + 1}");
                        if (rotT != null) _rotateSlotFsms[i] = rotT.GetComponent<PlayMakerFSM>();
                    }
                }
            }
            if (_draftCam == null)
            {
                var dcGo = GameObject.Find("/__SYSTEM/THE DRAFT/DRAFT CAM");
                if (dcGo != null) _draftCam = dcGo.GetComponent<Camera>();
            }
            if (_draftAbilitiesCam == null && _draftCam != null && _draftCam.transform.parent != null)
            {
                var abCamT = _draftCam.transform.parent.Find("DRAFT CAM_just abilities");
                if (abCamT != null) _draftAbilitiesCam = abCamT.GetComponent<Camera>();
            }
        }

        private void EnsureOuterRoomReferences()
        {
            if (_outerRoomsPool != null && _outerRoomTileFsm != null && _standaloneCullingRoot != null && _standaloneDoorCodeFsm != null) return;
            if (Time.unscaledTime < _nextOuterRefLookupTime) return;
            _nextOuterRefLookupTime = Time.unscaledTime + 2.0f;

            if (_outerRoomsPool == null || _standaloneCullingRoot == null || _standaloneDoorCodeFsm == null)
            {
                var standaloneRoot = GameObject.Find("/Standalone Rooms");
                if (standaloneRoot != null)
                {
                    if (_outerRoomsPool == null)
                    {
                        var outerPoolT = standaloneRoot.transform.Find("Rustic Door/Rustic Door/Outer Draft Code/OUTER ROOMS");
                        if (outerPoolT != null)
                            _outerRoomsPool = outerPoolT.GetComponent<PlayMakerArrayListProxy>();
                    }
                    if (_standaloneDoorCodeFsm == null)
                    {
                        var doorCodeT = standaloneRoot.transform.Find("Rustic Door/Rustic Door/Standalone Door Code");
                        if (doorCodeT != null)
                            _standaloneDoorCodeFsm = doorCodeT.GetComponent<PlayMakerFSM>();
                    }
                    if (_standaloneCullingRoot == null)
                    {
                        _standaloneCullingRoot = standaloneRoot.transform.Find("Standalone Culling");
                    }
                }
            }
            if (_outerRoomTileFsm == null)
            {
                var uiCam = GameObject.Find("/UI OVERLAY CAM");
                var outerTileT = uiCam != null
                    ? uiCam.transform.Find("MENU/Blue Print /Tile Hovers/OUTER ROOM")
                    : null;
                if (outerTileT != null)
                    _outerRoomTileFsm = outerTileT.GetComponent<PlayMakerFSM>();
            }
        }

        /// <summary>
        /// Vanilla `Standalone Door Code` -> `State 5` only proceeds to `Cavern Room` -> `Monk Room`
        /// when `berry pick == true` or `Blessing Name == "Monk"`, and otherwise falls back via event `"4"`
        /// to `Tomb` (literally spawning the Tomb when Evidence Folder or Baron's Commission drafts any
        /// non-Outer room like Oasis into the Outer Room!). Rerouting `State 5` event `"4"` -> `Cavern Room`
        /// lets any non-Outer room spawn cleanly at `Standard Room Spwn` while all 8 vanilla Outer Rooms
        /// continue branching directly out of `Which Room` untouched.
        /// </summary>
        private void SetStandaloneDoorAllowNonOuterSpawn(bool allow)
        {
            if (_standaloneNonOuterRerouted == allow && _standaloneDoorCodeFsm != null)
                return;
            try
            {
                if (_standaloneDoorCodeFsm == null)
                {
                    _nextOuterRefLookupTime = 0f;
                    EnsureOuterRoomReferences();
                }
                var fsm = _standaloneDoorCodeFsm?.Fsm;
                if (fsm == null) return;

                var state5 = fsm.GetState("State 5");
                var target = fsm.GetState(allow ? "Cavern Room" : "Tomb");
                if (state5 == null || target == null) return;

                var tr = state5.Transitions;
                for (int i = 0; i < tr.Length; i++)
                {
                    if (tr[i] != null && string.Equals(tr[i].EventName, "4", StringComparison.Ordinal))
                    {
                        tr[i].ToState = target.Name;
                        tr[i].ToFsmState = target;
                        _standaloneNonOuterRerouted = allow;
                        ExpansionCore.DebugInfo($"[FennAriesEvidenceFolder] Standalone Door Code State 5 '4' -> '{target.Name}'.");
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[FennAriesEvidenceFolder] SetStandaloneDoorAllowNonOuterSpawn({allow}) note: {ex.Message}");
            }
        }

        private SlotMaskKind GetSlotMaskKind(int slotIndex0to2, out Texture maskTex)
        {
            maskTex = null;
            if (slotIndex0to2 < 0 || slotIndex0to2 > 2) return SlotMaskKind.None;

            var mr = _draftPlanRenderers[slotIndex0to2];
            Texture curTex = mr != null && mr.material != null ? mr.material.mainTexture : null;
            string texName = curTex != null ? (curTex.name ?? "") : "";
            if (string.Equals(texName, "archivetile", StringComparison.OrdinalIgnoreCase))
            {
                maskTex = curTex;
                return SlotMaskKind.Archived;
            }
            if (string.Equals(texName, "black", StringComparison.OrdinalIgnoreCase))
            {
                maskTex = curTex;
                return SlotMaskKind.Darkroom;
            }

            if (_planManagementFsm != null)
            {
                int archivedPick = _planManagementFsm.FsmVariables.FindFsmInt("ArchivedPick")?.Value ?? 0;
                if (archivedPick == slotIndex0to2 + 1)
                {
                    maskTex = curTex;
                    return SlotMaskKind.Archived;
                }
                if (_planManagementFsm.FsmVariables.FindFsmBool("Dark Darkroom")?.Value == true)
                {
                    maskTex = curTex;
                    return SlotMaskKind.Darkroom;
                }
            }

            var rotFsm = _rotateSlotFsms[slotIndex0to2];
            if (rotFsm != null && rotFsm.FsmVariables.FindFsmBool("dark darkroom")?.Value == true)
            {
                maskTex = curTex;
                return SlotMaskKind.Archived;
            }

            return SlotMaskKind.None;
        }

        private bool IsCurrentDraftStandalone()
        {
            EnsureReferences();
            if (_planManagementFsm != null && _planManagementFsm.FsmVariables.FindFsmBool("Standalone")?.Value == true)
                return true;
            TryReadLiveTargetTileFromDraftPlan(out bool planCardOuter);
            return planCardOuter;
        }

        private void RefreshDraftChoices()
        {
            EnsureReferences();

            for (int slot = 1; slot <= 3; slot++)
            {
                GameObject engineGo = null;
                string roomName = "";
                int gemCost = 0;

                if (_planManagementFsm != null)
                {
                    var vars = _planManagementFsm.FsmVariables;
                    engineGo = vars.FindFsmGameObject($"PLAN{slot} - ENGINE")?.Value;
                    roomName = vars.FindFsmString($"PLAN{slot} - ROOM NAME")?.Value ?? "";
                    var gemVar = vars.FindFsmInt($"PLAN{slot} - GEM COST") ?? vars.FindFsmInt($"PLAN{slot} - GEMCOST");
                    if (gemVar != null) gemCost = gemVar.Value;
                }

                if (engineGo == null && _draftUiRoot != null)
                {
                    var planT = _draftUiRoot.transform.Find($"DRAFT PLAN {slot}");
                    if (planT != null && planT.gameObject.activeInHierarchy)
                    {
                        var planFsm = planT.GetComponent<PlayMakerFSM>();
                        if (planFsm != null)
                            engineGo = planFsm.FsmVariables.FindFsmGameObject($"Plan {slot} Engine")?.Value;
                        if (engineGo == null)
                        {
                            var mr = planT.GetComponent<MeshRenderer>();
                            string texName = mr?.material?.mainTexture?.name ?? "";
                            if (!string.IsNullOrEmpty(texName))
                                engineGo = ResolveEngineFromTextureName(texName);
                        }
                    }
                }

                if (engineGo != null)
                {
                    var efsm = engineGo.GetComponent<PlayMakerFSM>();
                    if (string.IsNullOrEmpty(roomName) && efsm != null)
                        roomName = efsm.FsmVariables.FindFsmString("ROOM NAME")?.Value ?? engineGo.name;
                    if (gemCost == 0 && efsm != null)
                        gemCost = efsm.FsmVariables.FindFsmInt("GEM COST")?.Value ?? 0;
                    if (string.IsNullOrEmpty(roomName))
                        roomName = engineGo.name;
                }

                _currentChoices[slot - 1] = engineGo != null
                    ? new DraftChoice { SlotIndex = slot, Engine = engineGo, RoomName = roomName, GemCost = gemCost }
                    : null;
            }
        }

        /// <summary>
        /// Reads the Room Prefab's base (0° rotation) N/E/S/W doorway, window, and enterable-entry layout.
        /// <paramref name="entryDoors"/> intersects <paramref name="doors"/> with the engine's vanilla
        /// <c>RotatorTarget</c> (and excludes known sealed/blocked North doors on spawn like Mechanarium
        /// and Secret Passage) so rooms whose <c>Room.Wall*</c> marks a solid dead-end wall, closed gate,
        /// or sealed inner drum as <c>WallType.Door</c> (Boiler Room, Closed Exhibit, The Foundation,
        /// Rotunda, Mechanarium, Tunnel, Room 8, Secret Passage) are never placed un-enterable.
        /// </summary>
        private static void InspectEngineWalls(
            GameObject engineGo,
            out bool[] doors,
            out bool[] windows,
            out bool[] entryDoors)
        {
            doors = new bool[4];
            windows = new bool[4];
            entryDoors = new bool[4];
            if (engineGo == null) return;

            var efsm = engineGo.GetComponent<PlayMakerFSM>();
            GameObject prefab = efsm?.FsmVariables.FindFsmGameObject("Room Prefab")?.Value;

            bool foundDoors = false;
            if (prefab != null)
            {
                var roomComp = prefab.GetComponent<Room>();
                if (roomComp != null)
                {
                    WallType[] wt = { roomComp.WallNorth, roomComp.WallEast, roomComp.WallSouth, roomComp.WallWest };
                    for (int i = 0; i < 4; i++)
                    {
                        doors[i] = wt[i] == WallType.Door;
                        windows[i] = wt[i] == WallType.Window;
                        if (doors[i]) foundDoors = true;
                    }
                }

                if (!foundDoors)
                {
                    var doorsT = FennAriesWindowTape.FindGameplayChild(prefab.transform, "_DOORS");
                    if (doorsT != null)
                    {
                        string[] names = { "N Door", "E Door", "S Door", "W Door" };
                        for (int i = 0; i < 4; i++)
                        {
                            var d = doorsT.Find(names[i]);
                            if (d != null && d.gameObject.activeSelf)
                            {
                                doors[i] = true;
                                foundDoors = true;
                            }
                        }
                    }
                }
            }

            // Determine vanilla RotatorTarget allowed entry sides
            var rotTarget = efsm?.FsmVariables.FindFsmGameObject("RotatorTarget")?.Value;
            string rtName = rotTarget != null ? (rotTarget.name ?? "").ToLowerInvariant() : "";
            bool[] rotAllowed = null;
            if (rtName.Contains("4") || rtName.Contains("four"))
                rotAllowed = new[] { true, true, true, true };
            else if (rtName.Contains("straight"))
                rotAllowed = new[] { true, false, true, false };
            else if (rtName.Contains("dead"))
                rotAllowed = new[] { false, false, true, false };
            else if (rtName.Contains("t ") || rtName.StartsWith("t"))
                rotAllowed = new[] { false, true, true, true };
            else if (rtName.Contains("l ") || rtName.Contains("corner"))
                rotAllowed = new[] { false, false, true, true };

            if (!foundDoors)
            {
                if (rotAllowed != null)
                {
                    for (int i = 0; i < 4; i++) doors[i] = rotAllowed[i];
                }
                else
                {
                    // Conservative safe default: base entry door on South
                    doors[2] = true;
                }
            }

            // Compute enterable entry sides by intersecting prefab doors with RotatorTarget
            bool anyEntry = false;
            for (int i = 0; i < 4; i++)
            {
                entryDoors[i] = doors[i] && (rotAllowed == null || rotAllowed[i]);
                if (entryDoors[i]) anyEntry = true;
            }
            if (!anyEntry)
            {
                for (int i = 0; i < 4; i++) entryDoors[i] = doors[i];
            }

            // Straight-rotator rooms whose North side starts blocked on spawn (Mechanarium's N DeadEnd
            // when Gear Rooms == 0; Secret Passage's closed Bookshelf Door) must enter from South.
            string normEng = NormalizeKey(engineGo.name);
            if (normEng == "MECHANARIUM" || normEng == "SECRETPASSAGE")
            {
                entryDoors[0] = false;
                entryDoors[1] = false;
                entryDoors[2] = true;
                entryDoors[3] = false;
            }
        }

        /// <summary>
        /// Evaluates whether the impounded room can be safely placed at the current doorway.
        /// Guarantees that the chosen rotation puts an actual enterable doorway facing back toward the
        /// player (entryWorldSide) AND avoids pointing any doorway off the 5x9 manor perimeter.
        /// </summary>
        private bool TryFindValidPlacementRotation(
            out int bestRotSteps,
            out int validCount,
            out int cardinalSteps,
            out int targetCol,
            out int targetRank,
            out bool standalone,
            out string blockReason)
        {
            EnsureReferences();
            if (_storedEngine == null)
            {
                bestRotSteps = 0;
                validCount = 0;
                cardinalSteps = 0;
                targetCol = -1;
                targetRank = -1;
                standalone = false;
                blockReason = "The Evidence Folder lies empty.";
                return false;
            }

            if (_storedPrefabDoors == null || _storedPrefabEntryDoors == null)
                InspectEngineWalls(_storedEngine, out _storedPrefabDoors, out _storedPrefabWindows, out _storedPrefabEntryDoors);

            return TryFindValidRotationForWalls(
                _storedPrefabDoors,
                _storedPrefabWindows,
                _storedRoomName,
                out bestRotSteps,
                out validCount,
                out cardinalSteps,
                out targetCol,
                out targetRank,
                out standalone,
                out blockReason,
                entryDoors: _storedPrefabEntryDoors);
        }

        private bool TryFindValidRotationForWalls(
            bool[] prefabDoors,
            bool[] prefabWindows,
            string roomLabel,
            out int bestRotSteps,
            out int validCount,
            out int cardinalSteps,
            out int targetCol,
            out int targetRank,
            out bool standalone,
            out string blockReason,
            bool allowInteriorWindows = true,
            bool allowOffEdgeDoors = true,
            bool[] entryDoors = null)
        {
            bestRotSteps = 0;
            validCount = 0;
            cardinalSteps = 0;
            targetCol = -1;
            targetRank = -1;
            standalone = false;
            blockReason = "This impounded floorplan cannot face a doorway toward this threshold.";

            EnsureReferences();
            if (prefabDoors == null)
                return false;

            // Resolve TargetTile, Standalone, and the live drafting Cardinal Direction (0=N, 1=E, 2=S, 3=W).
            // CRITICAL:
            // 1. PLAN MANAGEMENT's own "Cardinal Direction" variable is unused/always 0 in level2!
            // 2. PLAN MANAGEMENT's "TargetTile" int is STALE while Draft UI is open (it still holds the
            //    PREVIOUS draft's tile until a card is clicked!).
            // Live ground truth for the active draft lives on /__SYSTEM/THE GRID ("Target Tile",
            // "Current Tile", and "Cardinal Direction" where 180=N, 270=E, 0=S, 90=W) and on
            // DRAFT PLAN 1's FsmGameObject("TargetTile") ("Map Tile <N>" or "OUTER ROOM").
            if (_planManagementFsm != null)
            {
                var standVar = _planManagementFsm.FsmVariables.FindFsmBool("Standalone");
                if (standVar != null) standalone = standVar.Value;
            }

            int planCardTile = TryReadLiveTargetTileFromDraftPlan(out bool planCardOuter);
            if (planCardOuter)
                standalone = true;

            int gridTargetTile = 0;
            if (!standalone && _gridFsm != null)
            {
                var gridTargetVar = _gridFsm.FsmVariables.FindFsmInt("Target Tile");
                if (gridTargetVar != null) gridTargetTile = gridTargetVar.Value;
            }

            int targetTile = 0;
            bool targetTileIsLive = false;
            if (!standalone)
            {
                if (planCardTile >= 1 && planCardTile <= 45)
                {
                    targetTile = planCardTile;
                    targetTileIsLive = true;
                }
                else if (gridTargetTile >= 1 && gridTargetTile <= 45)
                {
                    targetTile = gridTargetTile;
                    targetTileIsLive = true;
                }
                else if (_planManagementFsm != null)
                {
                    var tileVar = _planManagementFsm.FsmVariables.FindFsmInt("TargetTile");
                    if (tileVar != null && tileVar.Value >= 1 && tileVar.Value <= 45)
                        targetTile = tileVar.Value;
                }
            }

            bool hasGridTile = !standalone && targetTile >= 1 && targetTile <= 45;
            if (hasGridTile)
            {
                targetCol = (targetTile - 1) % 5;
                targetRank = (targetTile - 1) / 5;
            }

            bool resolvedDir = false;
            if (hasGridTile && targetTileIsLive && _gridFsm != null)
            {
                int currentTile = _gridFsm.FsmVariables.FindFsmInt("Current Tile")?.Value ?? 0;
                if (currentTile >= 1 && currentTile <= 45)
                {
                    int curCol = (currentTile - 1) % 5;
                    int curRank = (currentTile - 1) / 5;
                    int dc = targetCol - curCol;
                    int dr = targetRank - curRank;
                    if (dc == 0 && dr == 1)       { cardinalSteps = 0; resolvedDir = true; } // North (+rank)
                    else if (dc == 1 && dr == 0)  { cardinalSteps = 1; resolvedDir = true; } // East (+col)
                    else if (dc == 0 && dr == -1) { cardinalSteps = 2; resolvedDir = true; } // South (-rank)
                    else if (dc == -1 && dr == 0) { cardinalSteps = 3; resolvedDir = true; } // West (-col)
                }
            }
            if (!resolvedDir && _gridFsm != null)
            {
                var gridCardVar = _gridFsm.FsmVariables.FindFsmFloat("Cardinal Direction");
                if (gridCardVar != null)
                {
                    // THE GRID Direction state FloatCompare values: 180=North(0), 270=East(1), 0=South(2), 90=West(3)
                    cardinalSteps = (((Mathf.RoundToInt(gridCardVar.Value / 90f) + 2) % 4) + 4) % 4;
                    resolvedDir = true;
                }
            }
            if (!resolvedDir)
            {
                var cam = Camera.main;
                if (cam != null)
                    cardinalSteps = ((Mathf.RoundToInt(cam.transform.eulerAngles.y / 90f) % 4) + 4) % 4;
            }

            int entryWorldSide = (cardinalSteps + 2) % 4; // Side of the new room facing back toward the player!
            if (!hasGridTile && !standalone && TryInferTargetGridTileFromContext(cardinalSteps, out int inferredCol, out int inferredRank))
            {
                targetCol = inferredCol;
                targetRank = inferredRank;
                hasGridTile = true;
            }

            if (hasGridTile)
                RefreshNeighborGridSnapshot();

            int[] candidateOrder =
            {
                cardinalSteps,
                (cardinalSteps + 1) % 4,
                (cardinalSteps + 3) % 4,
                (cardinalSteps + 2) % 4
            };

            int minOffEdgeDoors = int.MaxValue;
            for (int c = 0; c < 4; c++)
            {
                int rot = candidateOrder[c];

                // HARD CHECK 1: Entry side facing back toward the player MUST be an open enterable doorway!
                bool[] validEntries = entryDoors ?? prefabDoors;
                int localEntry = (entryWorldSide - rot + 4) % 4;
                if (!validEntries[localEntry])
                    continue;

                // Count doorways opening off the outer 5x9 estate edge.
                // Normal impound-slot redraws reject off-edge doors strictly (allowOffEdgeDoors == false),
                // whereas Evidence Folder placement allows them as a penalized fallback (e.g. 3-door/4-door
                // rooms in corners or straight rooms into outer edges — vanilla's CHECK DOORS replaces off-edge
                // doors with solid dead ends!).
                int offEdgeDoorCount = 0;
                if (hasGridTile)
                {
                    for (int ls = 0; ls < 4; ls++)
                    {
                        if (!prefabDoors[ls]) continue;
                        int ws = (ls + rot) % 4;
                        if (ws == entryWorldSide) continue;
                        if (IsWorldSideOutsideManor(targetCol, targetRank, ws))
                            offEdgeDoorCount++;
                    }
                    if (offEdgeDoorCount > 0 && !allowOffEdgeDoors)
                        continue;

                    // When redrawing a normal replacement slot (not producing from the Evidence Folder),
                    // preserve vanilla Blue Prince's rule that windowed walls must face the estate exterior.
                    if (!allowInteriorWindows && prefabWindows != null)
                    {
                        bool windowFacesInterior = false;
                        for (int ls = 0; ls < 4; ls++)
                        {
                            if (!prefabWindows[ls]) continue;
                            int ws = (ls + rot) % 4;
                            if (!IsWorldSideOutsideManor(targetCol, targetRank, ws))
                            {
                                windowFacesInterior = true;
                                break;
                            }
                        }
                        if (windowFacesInterior)
                            continue;
                    }
                }

                int score = -80 * offEdgeDoorCount;
                // Gentle tiebreaker for forward alignment (never overrides exterior windows or open doorways!)
                if (rot == cardinalSteps) score += 10;

                // Strongly prefer orientations where windows naturally face outside the estate perimeter
                // (+40 per exterior window cleanly outweighs the +10 forward tiebreaker so single-window rooms
                // like Veranda/Corridor along N/S edges naturally face outside instead of needing tape!)
                if (hasGridTile && prefabWindows != null)
                {
                    for (int ls = 0; ls < 4; ls++)
                    {
                        if (!prefabWindows[ls]) continue;
                        int ws = (ls + rot) % 4;
                        if (IsWorldSideOutsideManor(targetCol, targetRank, ws))
                            score += 40;
                    }
                }

                // Prefer orientations whose non-entry doorways connect to an adjacent room's open doorway
                // or open into an unexplored tile rather than dead-ending into an adjacent room's solid wall.
                if (hasGridTile)
                {
                    for (int ls = 0; ls < 4; ls++)
                    {
                        if (!prefabDoors[ls]) continue;
                        int ws = (ls + rot) % 4;
                        if (ws == entryWorldSide) continue;
                        int nc = targetCol + (ws == 1 ? 1 : (ws == 3 ? -1 : 0));
                        int nr = targetRank + (ws == 0 ? 1 : (ws == 2 ? -1 : 0));
                        if (nc < 0 || nc > 4 || nr < 0 || nr > 8) continue;

                        if (!_neighborOccupied[nc, nr])
                        {
                            score += 15;
                        }
                        else
                        {
                            int oppSideBit = 1 << ((ws + 2) & 3);
                            if ((_neighborDoorMask[nc, nr] & oppSideBit) != 0)
                                score += 28;
                            else
                                score -= 15;
                        }
                    }
                }

                if (offEdgeDoorCount < minOffEdgeDoors)
                    minOffEdgeDoors = offEdgeDoorCount;

                // Insert into scratch list sorted by descending score (stable tiebreak by candidateOrder)
                int insertAt = validCount;
                while (insertAt > 0 && score > _validScoreScratch[insertAt - 1])
                {
                    _validScoreScratch[insertAt] = _validScoreScratch[insertAt - 1];
                    _validRotScratch[insertAt] = _validRotScratch[insertAt - 1];
                    _validOffEdgeScratch[insertAt] = _validOffEdgeScratch[insertAt - 1];
                    insertAt--;
                }
                _validScoreScratch[insertAt] = score;
                _validRotScratch[insertAt] = rot;
                _validOffEdgeScratch[insertAt] = offEdgeDoorCount;
                validCount++;
            }

            // Keep only minimum-off-edge orientations in the Dancer/Rotator list (e.g. if a 0-off-edge
            // orientation exists, don't offer rotations that needlessly point doors off the edge; in a corner
            // with a 3-door room, offer the 1-off-edge orientations and omit the 2-off-edge orientation).
            if (validCount > 1)
            {
                int kept = 0;
                for (int i = 0; i < validCount; i++)
                {
                    if (_validOffEdgeScratch[i] <= minOffEdgeDoors)
                    {
                        _validRotScratch[kept] = _validRotScratch[i];
                        _validScoreScratch[kept] = _validScoreScratch[i];
                        _validOffEdgeScratch[kept] = _validOffEdgeScratch[i];
                        kept++;
                    }
                }
                if (kept > 0) validCount = kept;
            }

            if (validCount == 0)
            {
                blockReason = $"Cannot place '{roomLabel}' here — no valid orientation connects its doorway safely.";
                return false;
            }

            bestRotSteps = _validRotScratch[0];
            blockReason = "";
            return true;
        }

        private void RefreshNeighborGridSnapshot()
        {
            if (_neighborCacheSessionId == _draftSessionId)
                return;
            _neighborCacheSessionId = _draftSessionId;

            for (int c = 0; c < 5; c++)
            {
                for (int r = 0; r < 9; r++)
                {
                    _neighborOccupied[c, r] = false;
                    _neighborDoorMask[c, r] = 0;
                }
            }

            // Entrance Hall (C1 = col 2, rank 0) always has N/E/W doors
            _neighborOccupied[2, 0] = true;
            _neighborDoorMask[2, 0] = (1 << 0) | (1 << 1) | (1 << 3);

            // Antechamber (C9 = col 2, rank 8) sits at the top center with E/S/W/N thresholds
            _neighborOccupied[2, 8] = true;
            _neighborDoorMask[2, 8] = (1 << 1) | (1 << 2) | (1 << 3);

            var pool = ExpansionSceneCache.GetRoomSpawnPools();
            if (pool == null) return;

            int childCount = pool.transform.childCount;
            for (int i = 0; i < childCount; i++)
            {
                var ch = pool.transform.GetChild(i);
                if (ch == null || !ch.gameObject.activeInHierarchy) continue;
                Vector3 p = ch.position;
                if (p.y < -50f) continue;

                if (!TryComputeGridTileFromWorldPos(p, out int col, out int rank))
                    continue;

                _neighborOccupied[col, rank] = true;
                int mask = ComputeLiveRoomWorldDoorMask(ch);
                _neighborDoorMask[col, rank] |= mask;
            }
        }

        private static int ComputeLiveRoomWorldDoorMask(Transform roomRoot)
        {
            int mask = 0;
            int metaOffset = FennAriesWindowTape.DetectRoomMetaLocalOffset(roomRoot);
            var roomComp = roomRoot.GetComponent<Room>();
            if (roomComp != null)
            {
                WallType[] wt = { roomComp.WallNorth, roomComp.WallEast, roomComp.WallSouth, roomComp.WallWest };
                for (int i = 0; i < 4; i++)
                {
                    if (wt[i] == WallType.Door)
                    {
                        int physSide = (i + metaOffset) & 3;
                        int ws = PhysLocalToWorldSide(roomRoot, physSide);
                        mask |= 1 << ws;
                    }
                }
            }
            if (mask == 0)
            {
                var doorsT = FennAriesWindowTape.FindGameplayChild(roomRoot, "_DOORS");
                if (doorsT != null)
                {
                    for (int i = 0; i < doorsT.childCount; i++)
                    {
                        var d = doorsT.GetChild(i);
                        if (d == null || !d.gameObject.activeSelf) continue;
                        Vector3 wd = d.position - roomRoot.position;
                        if (Mathf.Abs(wd.x) < 2.0f && Mathf.Abs(wd.z) < 2.0f) continue;
                        int ws = Mathf.Abs(wd.z) >= Mathf.Abs(wd.x)
                            ? (wd.z >= 0f ? 0 : 2)
                            : (wd.x >= 0f ? 1 : 3);
                        mask |= 1 << ws;
                    }
                }
            }
            return mask;
        }

        private int TryReadLiveTargetTileFromDraftPlan(out bool isOuterRoom)
        {
            isOuterRoom = false;
            if (_draftUiRoot == null) return 0;

            var plan1 = _draftUiRoot.transform.Find("DRAFT PLAN 1");
            if (plan1 == null) return 0;

            var fsm = plan1.GetComponent<PlayMakerFSM>();
            var targetGo = fsm?.FsmVariables.FindFsmGameObject("TargetTile")?.Value;
            if (targetGo == null) return 0;

            string n = targetGo.name ?? "";
            if (n.IndexOf("OUTER", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                isOuterRoom = true;
                return 0;
            }

            // Expected format from THE GRID -> Send Target Tiles: "Map Tile <1..45>" or "Tile <1..45>"
            int idx = n.IndexOf("Tile ", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                string tail = n.Substring(idx + 5).Trim();
                if (int.TryParse(tail, out int tileNum) && tileNum >= 1 && tileNum <= 45)
                    return tileNum;
            }
            return 0;
        }

        private static bool IsWorldSideOutsideManor(int col, int rank, int worldSide)
        {
            return worldSide switch
            {
                0 => rank >= 8,
                1 => col >= 4,
                2 => rank <= 0,
                3 => col <= 0,
                _ => false
            };
        }

        private GameObject ResolveEngineFromTextureName(string texName)
        {
            if (_roomEnginesRoot == null || string.IsNullOrWhiteSpace(texName)) return null;
            string normTex = NormalizeKey(texName);

            for (int i = 0; i < _roomEnginesRoot.childCount; i++)
            {
                var child = _roomEnginesRoot.GetChild(i);
                if (child == null) continue;
                var fsm = child.GetComponent<PlayMakerFSM>();
                if (fsm == null) continue;

                for (int d = 0; d < DirectionKeys.Length; d++)
                {
                    var t = fsm.FsmVariables.FindFsmTexture(DirectionKeys[d])?.Value;
                    if (t != null && string.Equals(t.name, texName, StringComparison.OrdinalIgnoreCase))
                        return child.gameObject;
                }

                string normEngine = NormalizeKey(child.name);
                if (normEngine.Length >= 3 && normTex.StartsWith(normEngine, StringComparison.OrdinalIgnoreCase))
                    return child.gameObject;
            }
            return null;
        }

        private static string NormalizeKey(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            var chars = new char[raw.Length];
            int n = 0;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (char.IsLetterOrDigit(c)) chars[n++] = char.ToUpperInvariant(c);
            }
            return new string(chars, 0, n);
        }

        private static bool IsImpoundForbidden(GameObject engineGo, string roomName)
        {
            if (IsOuterRoomEngine(engineGo, roomName))
                return true;
            string eng = NormalizeKey(engineGo != null ? engineGo.name : "");
            string disp = NormalizeKey(roomName);
            return eng == "GARAGE" || disp == "GARAGE"
                || eng == "SECRETGARDEN" || disp == "SECRETGARDEN";
        }

        private void ConfiscateChoice(DraftChoice choice)
        {
            if (IsDraftRedrawAnimatingInternal())
                return;
            if (choice == null || choice.Engine == null || IsImpoundForbidden(choice.Engine, choice.RoomName))
                return;
            _storedEngine = choice.Engine;
            _storedEngineName = choice.Engine.name;
            _storedRoomName = string.IsNullOrEmpty(choice.RoomName) ? choice.Engine.name : choice.RoomName;
            _storedGemCost = choice.GemCost;
            _storedCardTexture = ResolveCardTextureForEngine(choice.Engine, choice.SlotIndex);
            InspectEngineWalls(_storedEngine, out _storedPrefabDoors, out _storedPrefabWindows, out _storedPrefabEntryDoors);
            _confiscatedSessionId = _draftSessionId;
            _exhibitedInCurrentDraft = false;

            // 1. Remove the impounded floorplan from today's active drafting pool
            RemoveEngineFromActiveDraftPool(_storedEngine);

            // 2. Redraw this exact draft slot with a fresh eligible room right in the current draft
            string redrawnName = RedrawSlotAfterImpound(choice);

            NativeBlueprintUi.HideDraftIcons();
            RefreshDraftChoices();
            World.ExpansionAudioService.PlayOneShot2D("Organic Paper Book Open 01 C", 0.65f, 1.0f, World.MixerBus.Gameplay);
            World.ExpansionAudioService.PlayOneShot2D("Pickup&Clicks08 - Big Click", 0.55f, 1.0f, World.MixerBus.Gameplay);
            ExpansionCore.DebugInfo($"[FennAriesEvidenceFolder] Impounded '{_storedRoomName}' (engine='{_storedEngineName}', gems={_storedGemCost}) from slot {choice.SlotIndex}; removed from pool; redrew '{redrawnName}' in draft session {_draftSessionId}.");
        }

        private void RemoveEngineFromActiveDraftPool(GameObject engineGo)
        {
            if (engineGo == null) return;
            try
            {
                // Native RoomDraftHelper ignore filter (stops RoomDraftHelper from dealing it again today)
                var helper = GameBridge.Find<RoomDraftHelper>(h => h != null);
                if (helper != null)
                    helper.IgnoreRoom(engineGo);

                // PlayMaker engine flag
                var efsm = engineGo.GetComponent<PlayMakerFSM>();
                var poolRem = efsm?.FsmVariables.FindFsmBool("POOL REMOVAL");
                if (poolRem != null) poolRem.Value = true;

                // Also prune from active tier/placement & OUTER ROOMS PlayMakerArrayListProxy decks (preserving category color lists!)
                var proxies = Resources.FindObjectsOfTypeAll<PlayMakerArrayListProxy>();
                for (int i = 0; i < proxies.Length; i++)
                {
                    var px = proxies[i];
                    if (px == null || px.arrayList == null || !px.gameObject.scene.IsValid()) continue;
                    string n = px.gameObject.name ?? "";
                    bool isDraftDeck =
                        n.IndexOf("Tier", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("PIERCE", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("EDGE", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("CORNER", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("CENTER", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("RANK", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("OUTER ROOMS", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!isDraftDeck) continue;

                    var list = px.arrayList;
                    for (int j = list.Count - 1; j >= 0; j--)
                    {
                        var item = list[j];
                        if (item != null && item.Pointer == engineGo.Pointer)
                            list.RemoveAt(j);
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[FennAriesEvidenceFolder] RemoveEngineFromActiveDraftPool note: {ex.Message}");
            }
        }

        private string RedrawSlotAfterImpound(DraftChoice impoundedChoice)
        {
            if (impoundedChoice == null) return "";
            int slot = impoundedChoice.SlotIndex; // 1..3
            SlotMaskKind prevMask = GetSlotMaskKind(slot - 1, out Texture prevMaskTex);

            // Collect currently offered engines so we never redraw a duplicate of Slot 1/2/3 or the impounded room
            var excluded = new System.Collections.Generic.HashSet<IntPtr>();
            if (impoundedChoice.Engine != null) excluded.Add(impoundedChoice.Engine.Pointer);
            for (int i = 0; i < 3; i++)
            {
                if (_currentChoices[i]?.Engine != null)
                    excluded.Add(_currentChoices[i].Engine.Pointer);
            }

            GameObject candidate = null;
            int chosenRotSteps = 0;
            int chosenValidCount = 0;
            int chosenCardSteps = 0;

            try
            {
                // When impounding inside the Outer Room draft, draw the replacement strictly from the Outer Room pool!
                if (IsCurrentDraftStandalone())
                {
                    EnsureOuterRoomReferences();
                    var outerDeck = _outerRoomsPool?.arrayList;
                    if (outerDeck != null && outerDeck.Count > 0)
                    {
                        int start = UnityEngine.Random.Range(0, outerDeck.Count);
                        for (int k = 0; k < outerDeck.Count; k++)
                        {
                            var obj = outerDeck[(start + k) % outerDeck.Count];
                            var go = obj != null ? obj.TryCast<GameObject>() : null;
                            if (go == null || excluded.Contains(go.Pointer)) continue;

                            var efsm = go.GetComponent<PlayMakerFSM>();
                            if (efsm?.FsmVariables.FindFsmBool("POOL REMOVAL")?.Value == true) continue;
                            int gc = efsm?.FsmVariables.FindFsmInt("GEM COST")?.Value ?? 0;
                            if (slot == 1 && gc > 0) continue;

                            InspectEngineWalls(go, out var cDoors, out var cWins, out var cEntries);
                            if (TryFindValidRotationForWalls(cDoors, cWins, go.name, out int rSteps, out int vCount, out int cSteps, out _, out _, out _, out _, allowInteriorWindows: true, entryDoors: cEntries))
                            {
                                candidate = go;
                                chosenRotSteps = rSteps;
                                chosenValidCount = vCount;
                                chosenCardSteps = cSteps;
                                break;
                            }
                        }
                    }
                }
                else
                {
                    var helper = GameBridge.Find<RoomDraftHelper>(h => h != null);
                    if (helper != null)
                    {
                        // Slot 1 in Blue Prince is always 0-gem; Slots 2-3 preserve free if impounded was 0-gem, else ANY
                        RoomCostType primaryCost = (slot == 1 || impoundedChoice.GemCost == 0) ? RoomCostType.FREE : RoomCostType.ANY;
                        RoomCostType[] costAttempts = primaryCost == RoomCostType.FREE
                            ? new[] { RoomCostType.FREE, RoomCostType.ANY }
                            : new[] { RoomCostType.ANY, RoomCostType.FREE };

                        for (int a = 0; a < costAttempts.Length && candidate == null; a++)
                        {
                            for (int tries = 0; tries < 4 && candidate == null; tries++)
                            {
                                GameObject picked = null;
                                try { picked = helper.RedraftSlot(slot - 1, costAttempts[a]); }
                                catch { picked = null; }

                                if (picked == null || excluded.Contains(picked.Pointer)) continue;
                                InspectEngineWalls(picked, out var cDoors, out var cWins, out var cEntries);
                                if (TryFindValidRotationForWalls(cDoors, cWins, picked.name, out int rSteps, out int vCount, out int cSteps, out _, out _, out _, out _, allowInteriorWindows: false, allowOffEdgeDoors: false, entryDoors: cEntries))
                                {
                                    candidate = picked;
                                    chosenRotSteps = rSteps;
                                    chosenValidCount = vCount;
                                    chosenCardSteps = cSteps;
                                }
                            }
                        }

                        // Fallback: pick a random eligible room directly from helper.Common / Rare / CommonGems if RedraftSlot returned null/duplicate
                        if (candidate == null)
                        {
                            Il2CppSystem.Collections.ArrayList[] fallbackDecks =
                            {
                                helper.Common?.arrayList,
                                helper.Rare?.arrayList,
                                helper.CommonGems?.arrayList,
                                helper.RareGems?.arrayList
                            };
                            for (int d = 0; d < fallbackDecks.Length && candidate == null; d++)
                            {
                                var deck = fallbackDecks[d];
                                if (deck == null || deck.Count == 0) continue;
                                int start = UnityEngine.Random.Range(0, deck.Count);
                                for (int k = 0; k < deck.Count; k++)
                                {
                                    var obj = deck[(start + k) % deck.Count];
                                    var go = obj != null ? obj.TryCast<GameObject>() : null;
                                    if (go == null || excluded.Contains(go.Pointer)) continue;

                                    var efsm = go.GetComponent<PlayMakerFSM>();
                                    if (efsm?.FsmVariables.FindFsmBool("POOL REMOVAL")?.Value == true) continue;
                                    int gc = efsm?.FsmVariables.FindFsmInt("GEM COST")?.Value ?? 0;
                                    if (slot == 1 && gc > 0) continue;

                                    InspectEngineWalls(go, out var cDoors, out var cWins, out var cEntries);
                                    if (TryFindValidRotationForWalls(cDoors, cWins, go.name, out int rSteps, out int vCount, out int cSteps, out _, out _, out _, out _, allowInteriorWindows: false, allowOffEdgeDoors: false, entryDoors: cEntries))
                                    {
                                        candidate = go;
                                        chosenRotSteps = rSteps;
                                        chosenValidCount = vCount;
                                        chosenCardSteps = cSteps;
                                        break;
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[FennAriesEvidenceFolder] RedrawSlotAfterImpound error: {ex.Message}");
            }

            if (candidate == null) return "";

            WriteEngineToDraftSlot(
                slot,
                candidate,
                chosenRotSteps,
                chosenCardSteps,
                out string redrawnRoomName,
                out _,
                validRots: _validRotScratch,
                validRotCount: chosenValidCount,
                preserveMaskTex: prevMask != SlotMaskKind.None ? prevMaskTex : null,
                clearMaskState: false);
            return redrawnRoomName;
        }

        private void WriteEngineToDraftSlot(
            int slot,
            GameObject engineGo,
            int rotSteps,
            int cardinalSteps,
            out string roomName,
            out int gemCost,
            int? overrideGemCost = null,
            int[] validRots = null,
            int validRotCount = 0,
            Texture preserveMaskTex = null,
            bool clearMaskState = false)
        {
            var engineFsm = engineGo.GetComponent<PlayMakerFSM>();
            roomName = engineFsm?.FsmVariables.FindFsmString("ROOM NAME")?.Value;
            if (string.IsNullOrEmpty(roomName)) roomName = engineGo.name;
            gemCost = overrideGemCost ?? (engineFsm?.FsmVariables.FindFsmInt("GEM COST")?.Value ?? 0);

            // Ensure rooms that lack native E/W/S map textures (e.g. Veranda, Greenhouse, Outer Rooms)
            // have crisp 90°/180°/270°-rotated textures populated on the Room Engine so both PLAN<slot> - MAP
            // and Map Tile <N>'s TextureCompare render the exact horizontal/rotated orientation on the Blueprint Map!
            InspectEngineWalls(engineGo, out var engDoors, out var engWindows, out _);
            EnsureDirectionalTexturesForEngine(engineFsm, engDoors);

            // Populate all 3 Dancer/Rotator slots (a, b, c) from validated orientations so rotating never
            // cycles back onto stale textures/angles from whichever room previously occupied this draft slot.
            // Verified live on PLAN MANAGEMENT: PLAN<slot> - ROTATIONa holds the count of rotatable orientations
            // (0 when non-rotatable / 1 orientation, 2 for 2 orientations, 3 for 3 orientations), while b/c are 0.
            int rotA = (validRots != null && validRotCount >= 1) ? validRots[0] : rotSteps;
            int rotB = (validRots != null && validRotCount >= 2) ? validRots[1] : rotA;
            int rotC = (validRots != null && validRotCount >= 3) ? validRots[2] : rotA;
            int rotOptionCount = validRotCount >= 2 ? Mathf.Min(validRotCount, 3) : 0;

            // Outer Rooms (EnvironmentPart, no Room component) have their entry doorway at local +Z,
            // which is 180° opposite standard Manor rooms (local -Z). Adding +180° to PLAN<slot> - ROTATION AMOUNT
            // when drafting an Outer Room inside the Manor guarantees PLAN MANAGEMENT spawns it at the exact right
            // world yaw on Frame 0—so unparented pickups in /__SYSTEM/Pickup Spawn Pools (Toolshed tools, Root Cellar
            // dig spots, Hovel/Schoolhouse/Trading Post pickups) spawn inside the room instead of 180° behind it!
            bool outerManorFlip = !IsCurrentDraftStandalone() && IsOuterRoomEngine(engineGo);
            int spawnRotA = outerManorFlip ? ((rotA + 2) & 3) : rotA;
            int spawnRotB = outerManorFlip ? ((rotB + 2) & 3) : rotB;
            int spawnRotC = outerManorFlip ? ((rotC + 2) & 3) : rotC;

            ResolveTexturesForRotation(engineFsm, rotA, cardinalSteps, out Texture mapTexA, out Texture draftTexA);
            ResolveTexturesForRotation(engineFsm, rotB, cardinalSteps, out Texture mapTexB, out Texture draftTexB);
            ResolveTexturesForRotation(engineFsm, rotC, cardinalSteps, out Texture mapTexC, out Texture draftTexC);

            if (_planManagementFsm != null)
            {
                var vars = _planManagementFsm.FsmVariables;
                SetFsmGo(vars, $"PLAN{slot} - ENGINE", engineGo);
                SetFsmStr(vars, $"PLAN{slot} - ROOM NAME", roomName);
                SetFsmInt(vars, $"PLAN{slot} - GEMCOST", gemCost);
                SetFsmInt(vars, $"PLAN{slot} - GEM COST", gemCost);

                SetFsmInt(vars, $"PLAN{slot} - ROTATION AMOUNT", spawnRotA * 90);
                SetFsmInt(vars, $"PLAN{slot} - ROTATION AMOUNTa", spawnRotA * 90);
                SetFsmInt(vars, $"PLAN{slot} - ROTATION AMOUNTb", spawnRotB * 90);
                SetFsmInt(vars, $"PLAN{slot} - ROTATION AMOUNTc", spawnRotC * 90);
                SetFsmInt(vars, $"PLAN{slot} - ROTATIONa", rotOptionCount);
                SetFsmInt(vars, $"PLAN{slot} - ROTATIONb", 0);
                SetFsmInt(vars, $"PLAN{slot} - ROTATIONc", 0);

                if (draftTexA != null)
                {
                    SetFsmTex(vars, $"PLAN{slot} - DRAFT", draftTexA);
                    SetFsmTex(vars, $"PLAN{slot} - DRAFTa", draftTexA);
                }
                if (draftTexB != null) SetFsmTex(vars, $"PLAN{slot} - DRAFTb", draftTexB);
                if (draftTexC != null) SetFsmTex(vars, $"PLAN{slot} - DRAFTc", draftTexC);

                if (mapTexA != null)
                {
                    SetFsmTex(vars, $"PLAN{slot} - MAP", mapTexA);
                    SetFsmTex(vars, $"PLAN{slot} - MAPa", mapTexA);
                }
                if (mapTexB != null) SetFsmTex(vars, $"PLAN{slot} - MAPb", mapTexB);
                if (mapTexC != null) SetFsmTex(vars, $"PLAN{slot} - MAPc", mapTexC);

                if (clearMaskState)
                {
                    var archVar = vars.FindFsmInt("ArchivedPick");
                    if (archVar != null && archVar.Value == slot)
                        archVar.Value = 0;
                }
            }

            if (slot >= 1 && slot <= 3)
            {
                var rotFsm = _rotateSlotFsms[slot - 1];
                if (rotFsm != null)
                {
                    var rv = rotFsm.FsmVariables;
                    SetFsmInt(rv, $"plan{slot} - rotationa", rotOptionCount);
                    SetFsmInt(rv, "rotation amount", spawnRotA * 90);
                    if (clearMaskState)
                    {
                        var darkVar = rv.FindFsmBool("dark darkroom");
                        if (darkVar != null) darkVar.Value = false;
                        var rArch = rv.FindFsmInt("archived pick");
                        if (rArch != null && rArch.Value == slot) rArch.Value = 0;
                    }
                }
            }

            Texture visibleCardTex = preserveMaskTex ?? draftTexA;
            if (_draftUiRoot != null)
            {
                var planT = _draftUiRoot.transform.Find($"DRAFT PLAN {slot}");
                if (planT != null)
                {
                    var mr = planT.GetComponent<MeshRenderer>();
                    if (mr != null && visibleCardTex != null)
                        mr.material.mainTexture = visibleCardTex;

                    var pFsm = planT.GetComponent<PlayMakerFSM>();
                    if (pFsm != null)
                    {
                        var pv = pFsm.FsmVariables;
                        SetFsmGo(pv, $"Plan {slot} Engine", engineGo);
                        SetFsmInt(pv, "Gem Cost", gemCost);
                        if (slot == 3) SetFsmInt(pv, "Plan 3 Gems Total", gemCost);
                        if (visibleCardTex != null) SetFsmTex(pv, "ThisTexture", visibleCardTex);
                    }

                    UpdateGemIndicators(planT, gemCost);
                }

                if (slot == 3)
                {
                    var plan2 = _draftUiRoot.transform.Find("DRAFT PLAN 2");
                    var p2Fsm = plan2 != null ? plan2.GetComponent<PlayMakerFSM>() : null;
                    if (p2Fsm != null)
                        SetFsmInt(p2Fsm.FsmVariables, "Plan 3 Gems Total", gemCost);
                }
            }
        }

        private static void ResolveTexturesForRotation(
            PlayMakerFSM engineFsm,
            int rotSteps,
            int cardinalSteps,
            out Texture mapTex,
            out Texture draftTex)
        {
            int normRot = ((rotSteps % 4) + 4) % 4;
            int draftRelSteps = (normRot - cardinalSteps + 4) % 4;
            string mapDirKey = DirectionKeys[normRot];
            string draftDirKey = DirectionKeys[draftRelSteps];

            Texture northTex = engineFsm?.FsmVariables.FindFsmTexture("NORTH")?.Value;
            mapTex = engineFsm?.FsmVariables.FindFsmTexture(mapDirKey)?.Value ?? northTex;

            // Draft cards must NEVER show pixel-rotated textures (vanilla *_textless still carries the
            // room title text, so a 90°/270° rotated texture puts the title sideways). Every valid entry
            // orientation has a native upright texture; if a synthesized map fallback ever lands here,
            // fall back cleanly to the native upright NORTH texture.
            Texture candDraft = engineFsm?.FsmVariables.FindFsmTexture(draftDirKey)?.Value;
            if (candDraft != null && !IsSynthesizedRotatedTexture(candDraft))
                draftTex = candDraft;
            else if (northTex != null && !IsSynthesizedRotatedTexture(northTex))
                draftTex = northTex;
            else
                draftTex = candDraft ?? northTex ?? mapTex;
        }

        private static bool IsSynthesizedRotatedTexture(Texture tex)
        {
            if (tex == null) return false;
            string n = tex.name;
            return !string.IsNullOrEmpty(n) && n.IndexOf("_cotr_rot", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// Synthesizes and caches 90°/180°/270° rotated cardinal map textures ONLY for Room Engines that
        /// genuinely lack an orientation (null slots like Veranda/Greenhouse E/W or Secret Garden S, or
        /// identical texture references reused across non-door-equivalent orientations like Tunnel/Outer Rooms).
        /// Rooms that already ship 4 distinct native textures (including shifted-filename vanilla rooms like
        /// Boiler Room, Morning Room, Room 8) and door-symmetric pairs (The Kennel, Ballroom, Corridor, Spare
        /// Room, 4-ways) are left 100% untouched so their native upright card art &amp; text are never corrupted.
        /// </summary>
        private static void EnsureDirectionalTexturesForEngine(PlayMakerFSM engineFsm, bool[] prefabDoors)
        {
            if (engineFsm == null) return;
            try
            {
                var vars = engineFsm.FsmVariables;
                EnsureDirectionalSlotFamily(vars, "", prefabDoors, preferTextlessForRotated: true);
                EnsureDirectionalSlotFamily(vars, "_textless", prefabDoors, preferTextlessForRotated: false);
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[FennAriesEvidenceFolder] EnsureDirectionalTexturesForEngine note: {ex.Message}");
            }
        }

        private static void EnsureDirectionalSlotFamily(
            Il2CppHutongGames.PlayMaker.FsmVariables vars,
            string suffix,
            bool[] prefabDoors,
            bool preferTextlessForRotated)
        {
            var slotVars = new Il2CppHutongGames.PlayMaker.FsmTexture[4];
            var slotTex = new Texture[4];
            int nonNullCount = 0;
            for (int d = 0; d < 4; d++)
            {
                slotVars[d] = vars.FindFsmTexture(DirectionKeys[d] + suffix);
                slotTex[d] = slotVars[d]?.Value;
                if (slotTex[d] != null) nonNullCount++;
            }
            if (nonNullCount == 0) return;

            // If all 4 directional slots are already populated with pairwise distinct textures
            // (including Boiler Room, Morning Room, Room 8 whose vanilla filenames have shifted -e/-w suffixes),
            // never overwrite them!
            if (nonNullCount == 4)
            {
                bool allDistinct = true;
                for (int a = 0; a < 4 && allDistinct; a++)
                {
                    for (int b = a + 1; b < 4; b++)
                    {
                        if (slotTex[a].Pointer == slotTex[b].Pointer)
                        {
                            allDistinct = false;
                            break;
                        }
                    }
                }
                if (allDistinct) return;
            }

            // Anchor strictly by FSM slot index (preferring NORTH = 0), NEVER by filename suffix.
            int anchorDir = -1;
            Texture anchorTex = null;
            if (slotTex[0] != null && !IsSynthesizedRotatedTexture(slotTex[0]))
            {
                anchorDir = 0;
                Texture textlessNorth = preferTextlessForRotated ? vars.FindFsmTexture("NORTH_textless")?.Value : null;
                anchorTex = (textlessNorth != null && !IsSynthesizedRotatedTexture(textlessNorth)) ? textlessNorth : slotTex[0];
            }
            else
            {
                for (int d = 0; d < 4; d++)
                {
                    if (slotTex[d] != null && !IsSynthesizedRotatedTexture(slotTex[d]))
                    {
                        anchorDir = d;
                        anchorTex = slotTex[d];
                        break;
                    }
                }
            }
            if (anchorTex == null || anchorDir < 0) return;

            for (int d = 0; d < 4; d++)
            {
                var fsmTex = slotVars[d];
                if (fsmTex == null || d == anchorDir) continue;

                Texture cur = slotTex[d];
                bool needsSynth = false;
                if (cur == null)
                {
                    needsSynth = true;
                }
                else if (!IsSynthesizedRotatedTexture(cur))
                {
                    // Only synthesize if this slot duplicates an earlier slot's exact Texture object
                    // AND their doorway layouts are NOT equivalent (ignoring windows so The Kennel /
                    // Ballroom / Corridor / Spare Room retain their native upright E/W & N/S art).
                    for (int prev = 0; prev < d; prev++)
                    {
                        if (slotTex[prev] != null && slotTex[prev].Pointer == cur.Pointer)
                        {
                            if (!AreDoorOrientationsEquivalent(prefabDoors, prev, d))
                                needsSynth = true;
                            break;
                        }
                    }
                }

                if (!needsSynth) continue;

                int cwSteps = (d - anchorDir + 4) % 4;
                if (cwSteps == 0)
                {
                    fsmTex.Value = anchorTex;
                    continue;
                }

                string dirChar = d switch { 0 => "n", 1 => "e", 2 => "s", _ => "w" };
                Texture2D rotated = GetOrCreateRotatedTexture(anchorTex, cwSteps, dirChar + suffix);
                if (rotated != null)
                    fsmTex.Value = rotated;
            }
        }

        private static bool AreDoorOrientationsEquivalent(bool[] doors, int rotA, int rotB)
        {
            if (doors == null || doors.Length < 4) return rotA == rotB;
            for (int ws = 0; ws < 4; ws++)
            {
                int la = (ws - rotA + 4) % 4;
                int lb = (ws - rotB + 4) % 4;
                if (doors[la] != doors[lb]) return false;
            }
            return true;
        }

        private static Texture2D GetOrCreateRotatedTexture(Texture srcTex, int cwSteps, string tag)
        {
            if (srcTex == null) return null;
            cwSteps = ((cwSteps % 4) + 4) % 4;
            if (cwSteps == 0) return srcTex as Texture2D;

            long cacheKey = ((long)srcTex.GetInstanceID() << 2) | (uint)cwSteps;
            if (_rotatedTexCache.TryGetValue(cacheKey, out var cached) && cached != null)
                return cached;

            int w = Mathf.Clamp(srcTex.width, 64, 1024);
            int h = Mathf.Clamp(srcTex.height, 64, 1024);
            // Cards are square (512x512); enforce square dimension for clean 90°/270° transposition
            int size = Mathf.Max(w, h);

            var prevRt = RenderTexture.active;
            RenderTexture rt = null;
            try
            {
                rt = new RenderTexture(size, size, 0, RenderTextureFormat.ARGB32);
                rt.Create();
                Graphics.Blit(srcTex, rt);
                RenderTexture.active = rt;

                var readTex = new Texture2D(size, size, TextureFormat.RGBA32, false);
                readTex.ReadPixels(new Rect(0, 0, size, size), 0, 0, false);
                var srcPx = readTex.GetPixels32();
                UnityEngine.Object.Destroy(readTex);

                var dstPx = new Color32[size * size];
                for (int y = 0; y < size; y++)
                {
                    int srcRow = y * size;
                    for (int x = 0; x < size; x++)
                    {
                        int nx, ny;
                        switch (cwSteps)
                        {
                            case 1: // 90° CW: Top->Right, Right->Bottom, Bottom->Left, Left->Top
                                nx = y;
                                ny = (size - 1) - x;
                                break;
                            case 2: // 180°
                                nx = (size - 1) - x;
                                ny = (size - 1) - y;
                                break;
                            default: // 270° CW (90° CCW): Top->Left, Right->Top, Bottom->Right, Left->Bottom
                                nx = (size - 1) - y;
                                ny = x;
                                break;
                        }
                        dstPx[ny * size + nx] = srcPx[srcRow + x];
                    }
                }

                var result = new Texture2D(size, size, TextureFormat.RGBA32, false)
                {
                    name = $"{srcTex.name}-{tag}_cotr_rot{cwSteps * 90}",
                    hideFlags = HideFlags.DontUnloadUnusedAsset,
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };
                result.SetPixels32(dstPx);
                result.Apply(false, true);

                _rotatedTexCache[cacheKey] = result;
                return result;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[FennAriesEvidenceFolder] GetOrCreateRotatedTexture failed for '{srcTex.name}' ({cwSteps * 90}°): {ex.Message}");
                return null;
            }
            finally
            {
                RenderTexture.active = prevRt;
                if (rt != null)
                {
                    rt.Release();
                    UnityEngine.Object.Destroy(rt);
                }
            }
        }

        private void InjectStoredRoomIntoSlot3()
        {
            EnsureReferences();
            if (IsDraftRedrawAnimatingInternal())
                return;

            if (_storedEngine == null && _roomEnginesRoot != null && !string.IsNullOrEmpty(_storedEngineName))
            {
                var found = _roomEnginesRoot.Find(_storedEngineName);
                if (found != null) _storedEngine = found.gameObject;
            }

            if (_storedEngine == null)
            {
                NativeBlueprintUi.HideDraftIcons();
                return;
            }

            // Re-verify valid doorway rotation right at click time!
            if (!TryFindValidPlacementRotation(
                out int rotSteps,
                out int validRotCount,
                out int cardinalSteps,
                out int targetCol,
                out int targetRank,
                out bool standalone,
                out _))
            {
                World.NativeItemFoundShowcase.PlaySoftClickSound();
                return;
            }

            // Unignore in RoomDraftHelper & clear POOL REMOVAL so PLAN MANAGEMENT places it cleanly
            var helper = GameBridge.Find<RoomDraftHelper>(h => h != null);
            if (helper != null)
                helper.UnignoreRoom(_storedEngine);

            var engineFsm = _storedEngine.GetComponent<PlayMakerFSM>();
            var poolRem = engineFsm?.FsmVariables.FindFsmBool("POOL REMOVAL");
            if (poolRem != null) poolRem.Value = false;

            WriteEngineToDraftSlot(
                3,
                _storedEngine,
                rotSteps,
                cardinalSteps,
                out string roomName,
                out _,
                validRots: _validRotScratch,
                validRotCount: validRotCount,
                clearMaskState: true);

            if (standalone && !IsOuterRoomEngine(_storedEngine, roomName))
                SetStandaloneDoorAllowNonOuterSpawn(true);

            // CRITICAL: NEVER inject ORINDIAN_CASTLE_ONLY Blackprints into "CENTER - Tier 1" (prevents Main Estate pool leaks!)
            // Also track temporary CENTER - Tier 1 injection for edge-only / Outer rooms so we prune it back out once this draft completes!
            CleanupTempCenterTier1Injection();
            if (!_storedIsOrindianBlackprint)
            {
                if (EnsureEngineInActiveDraftLists(_storedEngine))
                    _tempCenterTier1Engine = _storedEngine;
            }
            else
            {
                PruneEngineFromCenterTier1(_storedEngine);
            }

            // Snapshot already-spawned rooms so TryFinalizeProducedRoomInstance can identify the newly spawned room
            // even if TargetTile wasn't reported by PLAN MANAGEMENT
            _preProduceRoomIds.Clear();
            var existingPool = ExpansionSceneCache.GetRoomSpawnPools();
            if (existingPool != null)
            {
                for (int i = 0; i < existingPool.transform.childCount; i++)
                {
                    var ch = existingPool.transform.GetChild(i);
                    if (ch != null && ch.gameObject.activeInHierarchy && ch.position.y > -50f)
                        _preProduceRoomIds.Add(ch.GetInstanceID());
                }
            }
            SnapshotPreProducePickups();

            // Defer _usedToday consumption until Slot 3 is ACTUALLY drafted!
            // If the player picks Slot 1/2 or rerolls (Ivory Dice / Study / Classroom / Ink Well),
            // the Evidence Folder keeps the room safely for a later draft.
            _exhibitedInCurrentDraft = true;
            _exhibitedSessionId = _draftSessionId;
            _awaitingProducedRoomSpawn = true;
            _pendingProducedSlot = 3;
            _pendingApplyWindowTape = true;
            _pendingProducedEngine = _storedEngine;
            _pendingProducedRoomName = roomName;
            _pendingProducedEngineName = _storedEngineName;
            _pendingProducedCol = targetCol;
            _pendingProducedRank = targetRank;
            _pendingProducedRotSteps = rotSteps;
            _pendingProducedEntryWorldSide = (cardinalSteps + 2) % 4;
            _pendingProducedStandalone = standalone;
            _pendingProducedDoors = _storedPrefabDoors;
            _pendingProducedWindows = _storedPrefabWindows;
            _pendingProducedEntryDoors = _storedPrefabEntryDoors;
            _pendingProducedDeadline = Time.unscaledTime + 30.0f;
            _pendingSettleRoomId = 0;
            _pendingSettleReadyAt = 0f;

            NativeBlueprintUi.HideDraftIcons();
            RefreshDraftChoices();
            World.ExpansionAudioService.PlayOneShot2D("Paper (MAP) Unroll 1", 0.68f, 1.0f, World.MixerBus.Gameplay);
            ExpansionCore.DebugInfo($"[FennAriesEvidenceFolder] Exhibited '{roomName}' into Draft Slot 3 (rot={rotSteps * 90}°, validRots={validRotCount}, card={cardinalSteps * 90}°, tile=({targetCol},{targetRank}), standalone={standalone}) — awaiting draft confirmation.");
        }

        private bool WasExhibitedRoomDrafted()
        {
            if (!_exhibitedInCurrentDraft || _storedEngine == null) return false;

            // For Standalone / Outer Room drafts, `PLAN MANAGEMENT`'s `Pick` int may remain stale from
            // an earlier Manor draft; check the authoritative `OUTER ROOM` tile engine & `PLAN1 - ENGINE` first!
            if (_pendingProducedStandalone)
            {
                EnsureOuterRoomReferences();
                var outerEng = _outerRoomTileFsm?.FsmVariables.FindFsmGameObject("Room Engine")?.Value;
                if (outerEng != null && outerEng.Pointer == _storedEngine.Pointer)
                    return true;
                var plan1Eng = _planManagementFsm?.FsmVariables.FindFsmGameObject("PLAN1 - ENGINE")?.Value;
                if (plan1Eng != null && plan1Eng.Pointer == _storedEngine.Pointer)
                    return true;
                return false;
            }

            if (_planManagementFsm != null)
            {
                int pick = _planManagementFsm.FsmVariables.FindFsmInt("Pick")?.Value ?? 0;
                var slot3Eng = _planManagementFsm.FsmVariables.FindFsmGameObject("PLAN3 - ENGINE")?.Value;
                if (pick == 3 && slot3Eng != null && slot3Eng.Pointer == _storedEngine.Pointer)
                    return true;
                if (pick == 1 || pick == 2)
                    return false;
            }

            return false;
        }

        private void ConfirmExhibitedRoomConsumed()
        {
            if (!_exhibitedInCurrentDraft) return;

            _retrievedRoomName = !string.IsNullOrEmpty(_pendingProducedRoomName) ? _pendingProducedRoomName : _storedRoomName;
            _retrievedRoomInstanceId = 0;
            _retrievedRoomCol = _pendingProducedCol;
            _retrievedRoomRank = _pendingProducedRank;
            _storedEngine = null;
            _storedEngineName = "";
            _storedRoomName = "";
            _storedGemCost = 0;
            _storedCardTexture = null;
            for (int i = 0; i < 4; i++) _storedDirTextures[i] = null;
            _storedIsOrindianBlackprint = false;
            _storedPrefabDoors = null;
            _storedPrefabWindows = null;
            _storedPrefabEntryDoors = null;
            _usesRemainingToday = Math.Max(0, _usesRemainingToday - 1);
            _exhibitedInCurrentDraft = false;
            _exhibitedSessionId = -1;

            if (_pendingProducedStandalone)
            {
                _awaitingProducedRoomSpawn = false;
                CleanupTempCenterTier1Injection();
            }

            NativeBlueprintUi.HideDraftIcons();
            ExpansionCore.DebugInfo($"[FennAriesEvidenceFolder] Confirmed '{_retrievedRoomName}' drafted from Evidence Folder (standalone={_pendingProducedStandalone}); folder spent for today.");
        }

        private void CancelActiveExhibition(bool reignoreStored)
        {
            if (!_exhibitedInCurrentDraft) return;
            _exhibitedInCurrentDraft = false;
            _exhibitedSessionId = -1;
            _awaitingProducedRoomSpawn = false;
            _pendingSettleRoomId = 0;
            CleanupTempCenterTier1Injection();

            if (reignoreStored && _storedEngine != null)
            {
                try
                {
                    var helper = GameBridge.Find<RoomDraftHelper>(h => h != null);
                    helper?.IgnoreRoom(_storedEngine);
                    var efsm = _storedEngine.GetComponent<PlayMakerFSM>();
                    var poolRem = efsm?.FsmVariables.FindFsmBool("POOL REMOVAL");
                    if (poolRem != null) poolRem.Value = true;
                }
                catch { /* safeguard */ }
            }

            ExpansionCore.DebugInfo($"[FennAriesEvidenceFolder] Exhibition of '{_storedRoomName}' was not drafted (picked another slot or rerolled) — kept safely inside Evidence Folder.");
        }

        /// <summary>
        /// After the player clicks Slot 3 and the impounded room spawns into Room Spawn Pools,
        /// ensures its world Y rotation matches the validated doorway orientation and applies Red
        /// Fenn Aries Evidence / Police Tape across any interior-facing windows.
        /// </summary>
        private void TryFinalizeProducedRoomInstance()
        {
            if (!_awaitingProducedRoomSpawn || _pendingProducedStandalone) return;

            var pool = ExpansionSceneCache.GetRoomSpawnPools();
            if (pool == null) return;

            GetManorGridOrigin(out float originX, out float originZ);
            bool hasTargetTile = _pendingProducedCol >= 0 && _pendingProducedRank >= 0;
            float targetX = originX + _pendingProducedCol * 10f;
            float targetZ = originZ + _pendingProducedRank * 10f;

            for (int i = 0; i < pool.transform.childCount; i++)
            {
                var ch = pool.transform.GetChild(i);
                if (ch == null || !ch.gameObject.activeInHierarchy) continue;

                // Only inspect rooms spawned AFTER the player clicked Produce (never stale pre-existing rooms!)
                if (_preProduceRoomIds.Contains(ch.GetInstanceID())) continue;

                Vector3 p = ch.position;
                if (p.y < -50f) continue;

                bool matchedByPos = hasTargetTile && Mathf.Abs(p.x - targetX) <= 2.2f && Mathf.Abs(p.z - targetZ) <= 2.2f;

                string clean = MoraJaiHouseManager.CleanRoomName(ch.name);
                bool nameMatch =
                    string.Equals(clean, _pendingProducedRoomName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(clean, _pendingProducedEngineName, StringComparison.OrdinalIgnoreCase);

                if (!nameMatch)
                {
                    if (matchedByPos)
                    {
                        // Player picked Slot 1 or Slot 2 at the exact target tile instead of our Slot 3 produced room
                        if (_exhibitedInCurrentDraft)
                            CancelActiveExhibition(reignoreStored: true);
                        else
                        {
                            _awaitingProducedRoomSpawn = false;
                            _pendingSettleRoomId = 0;
                            CleanupTempCenterTier1Injection();
                        }
                        return;
                    }
                    continue;
                }

                // Confirm consumption immediately once our exhibited room actually spawns
                if (_exhibitedInCurrentDraft)
                    ConfirmExhibitedRoomConsumed();

                // Outer Rooms placed inside the Manor (Root Cellar, Hovel, Toolshed, Schoolhouse,
                // Bomb Shelter, Trading Post, Shrine) use EnvironmentPart (NOT Room) and detach their
                // _CULLABLE child onto /Standalone Rooms/Standalone Culling on frame 2.
                // Reattach _CULLABLE, disable its Standalone Culling FSM, and start loading its
                // EnvironmentPart Addressables meshes IMMEDIATELY before the settle wait & yaw fix!
                bool isManorOuterRoom = TryRepairManorOuterRoom(ch, clean);

                // Wait ~0.25s after the newly spawned room appears so PlayMaker Start/Awake FSMs
                // (e.g., Garage's post-spawn rotation, Morning Room's WHOLE ROOM FLIP, and WINDOW SWAP)
                // finish settling before we verify doorway alignment and apply Red Evidence Window Tape.
                int roomId = ch.GetInstanceID();
                if (_pendingSettleRoomId != roomId)
                {
                    _pendingSettleRoomId = roomId;
                    _pendingSettleReadyAt = Time.unscaledTime + 0.25f;
                    return;
                }
                if (Time.unscaledTime < _pendingSettleReadyAt)
                    return;

                // Re-verify _CULLABLE stays parented under ch right before yaw rotation & alignment
                // (catches any NextFrameEvent that ran between initial detection and settle completion)
                if (isManorOuterRoom)
                    TryRepairManorOuterRoom(ch, clean);

                int col = _pendingProducedCol;
                int rank = _pendingProducedRank;
                if (!TryComputeGridTileFromWorldPos(p, out int actualCol, out int actualRank))
                {
                    if (col < 0 || rank < 0) continue;
                }
                else
                {
                    col = actualCol;
                    rank = actualRank;
                }

                // Respect the final PLAN<slot> - ROTATION AMOUNT (including any manual Dancer/Compass rotation made after producing)
                int expectedSteps = _pendingProducedRotSteps;
                if (_planManagementFsm != null)
                {
                    var finalRot = _planManagementFsm.FsmVariables.FindFsmInt($"PLAN{_pendingProducedSlot} - ROTATION AMOUNT");
                    if (finalRot != null)
                        expectedSteps = ((Mathf.RoundToInt(finalRot.Value / 90f) % 4) + 4) % 4;
                }

                // Verify in real world-space that the spawned room's doorway actually connects back to the player's
                // entry threshold! PLAN MANAGEMENT spawns onto Tile N (rot 0°) and rotates by PLAN<slot> - ROTATION AMOUNT,
                // so properly oriented rooms are NEVER blindly spun 180°. Only correct yaw if the entry side has no door!
                float yawBeforeFix = ch.eulerAngles.y;
                if (EnsureSpawnedRoomFacesEntry(ch, clean, col, rank, _pendingProducedEntryWorldSide, _pendingProducedEntryDoors ?? _pendingProducedDoors, out int correctedMapRotSteps))
                {
                    expectedSteps = correctedMapRotSteps;
                    float deltaYaw = Mathf.DeltaAngle(yawBeforeFix, ch.eulerAngles.y);
                    if (Mathf.Abs(deltaYaw) > 1f)
                        TransformSpawnedPickupsForRoom(ch, deltaYaw, Vector3.zero);
                }

                // For Outer Rooms whose prefab entry doorway isn't at local +Z = +5.0m (Schoolhouse, Bomb Shelter,
                // Trading Post, Shrine), shift direct children in local Z so the doorway sits flush with the Manor door
                // while keeping ch.position pinned at the exact Manor grid tile center!
                // Then register a lightweight Il2Cpp.Room grid proxy at the tile center so GridManager recognizes the
                // player as indoors (IsPlayerOutside == false) and keeps adjacent Manor rooms (like Hallways) rendered
                // when looking back through the doorway!
                if (isManorOuterRoom)
                {
                    // Outer Rooms carry +180° spawn yaw relative to standard Manor map rotations
                    expectedSteps = (((Mathf.RoundToInt(ch.eulerAngles.y / 90f) % 4) + 4) % 4 + 2) % 4;
                    ApplyOuterRoomDoorwayAlignment(ch, clean);
                    EnsureOuterRoomGridProxy(ch, clean, col, rank);
                    TrackManorOuterRoom(ch);
                }

                // Always sync Map Tile <N> + Textless overlay to the final expectedSteps (guarantees synthesized
                // horizontal/rotated textures for edge rooms like Veranda/Greenhouse/Outer Rooms appear cleanly on Map)
                SyncMapTileTextureAfterYawFix(col, rank, expectedSteps, _pendingProducedEngine);

                // Apply Red Fenn Aries Evidence / Police Tape over any interior-facing windows (real Evidence Folder only)
                if (_pendingApplyWindowTape)
                {
                    _retrievedRoomInstanceId = ch.GetInstanceID();
                    _retrievedRoomCol = col;
                    _retrievedRoomRank = rank;
                    FennAriesWindowTape.ApplyIfNeeded(
                        ch,
                        clean,
                        col,
                        rank,
                        expectedSteps,
                        _pendingProducedDoors,
                        _pendingProducedWindows);
                }

                _awaitingProducedRoomSpawn = false;
                _pendingSettleRoomId = 0;
                CleanupTempCenterTier1Injection();
                return;
            }
        }

        /// <summary>
        /// Repairs an Outer Room (Root Cellar, Hovel, Toolshed, Schoolhouse, Bomb Shelter, Trading Post,
        /// Shrine) spawned inside the Manor:
        /// 1. Neutralizes `_CULLABLE`'s PlayMakerFSM so it stops reparenting under inactive
        ///    `/Standalone Rooms/Standalone Culling`, and rescues `_CULLABLE` back onto `roomRoot`
        ///    if its NextFrameEvent already detached it (restoring exact prefab local transform
        ///    so subsequent yaw alignment rotates visuals and colliders together).
        /// 2. Triggers `AddressablesManager.Instance.SetEnvironmentMeshes(envPart)` because Outer
        ///    Rooms carry `EnvironmentPart` rather than `Room`, so Manor `GridManager` never loads
        ///    their `AddressablesMeshReferences`.
        /// </summary>
        private bool TryRepairManorOuterRoom(Transform roomRoot, string cleanName)
        {
            if (roomRoot == null) return false;
            var envPart = roomRoot.GetComponent<EnvironmentPart>();
            if (envPart == null || roomRoot.GetComponent<Room>() != null)
                return false;

            try
            {
                Transform cullable = roomRoot.Find("_CULLABLE");
                bool rescuedFromStandalone = false;

                if (cullable == null)
                {
                    if (_standaloneCullingRoot == null)
                        EnsureOuterRoomReferences();

                    if (_standaloneCullingRoot != null)
                    {
                        Vector3 roomPos = roomRoot.position;
                        float bestSq = 16.0f; // Within 4.0m of the Manor tile center (West Path is >45m away)
                        int cc = _standaloneCullingRoot.childCount;
                        for (int i = 0; i < cc; i++)
                        {
                            var cand = _standaloneCullingRoot.GetChild(i);
                            if (cand == null) continue;
                            if (!string.Equals(cand.name, "_CULLABLE", StringComparison.OrdinalIgnoreCase)) continue;
                            float sq = (cand.position - roomPos).sqrMagnitude;
                            if (sq <= bestSq)
                            {
                                bestSq = sq;
                                cullable = cand;
                            }
                        }
                        if (cullable != null)
                            rescuedFromStandalone = true;
                    }
                }

                if (cullable != null)
                {
                    // Disable the Standalone Culling reparent FSM on _CULLABLE so it never detaches again
                    var fsms = cullable.GetComponents<PlayMakerFSM>();
                    if (fsms != null)
                    {
                        for (int i = 0; i < fsms.Length; i++)
                        {
                            var fsm = fsms[i];
                            if (fsm == null || !fsm.enabled) continue;
                            if (fsm.FsmVariables.FindFsmGameObject("Standalone Culling") != null)
                                fsm.enabled = false;
                        }
                    }

                    if (cullable.parent != roomRoot)
                    {
                        float shiftZ = _alignedOuterRoomIds.Contains(roomRoot.GetInstanceID())
                            ? GetOuterRoomDoorwayLocalZShift(cleanName)
                            : 0f;
                        cullable.SetParent(roomRoot, worldPositionStays: false);
                        cullable.localPosition = new Vector3(0f, 0f, shiftZ);
                        cullable.localRotation = Quaternion.identity;
                        cullable.localScale = Vector3.one;
                    }

                    if (!cullable.gameObject.activeSelf)
                        cullable.gameObject.SetActive(true);

                    if (rescuedFromStandalone)
                    {
                        ExpansionCore.DebugInfo($"[FennAriesEvidenceFolder] Rescued '{cleanName}' _CULLABLE from /Standalone Rooms/Standalone Culling back onto manor room.");
                    }
                }

                if (!envPart.IsSet && !envPart.IsLoading)
                {
                    var mgr = AddressablesManager.Instance;
                    if (mgr != null) mgr.SetEnvironmentMeshes(envPart);
                    else envPart.SetEnvironmentMeshes();
                    ExpansionCore.DebugInfo($"[FennAriesEvidenceFolder] Loaded EnvironmentPart Addressables meshes for manor-placed Outer Room '{cleanName}'.");
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[FennAriesEvidenceFolder] TryRepairManorOuterRoom('{cleanName}') error: {ex.Message}");
            }

            return true;
        }

        private void ApplyOuterRoomDoorwayAlignment(Transform roomRoot, string cleanName)
        {
            if (roomRoot == null) return;
            int id = roomRoot.GetInstanceID();
            if (!_alignedOuterRoomIds.Add(id)) return;

            float deltaZ = GetOuterRoomDoorwayLocalZShift(cleanName);
            if (Mathf.Abs(deltaZ) < 0.01f) return;

            int cc = roomRoot.childCount;
            for (int i = 0; i < cc; i++)
            {
                var child = roomRoot.GetChild(i);
                if (child == null || child.GetComponent<Room>() != null) continue;
                child.localPosition += new Vector3(0f, 0f, deltaZ);
            }
            // Also shift any unparented pickups spawned into /__SYSTEM/Pickup Spawn Pools for this room
            TransformSpawnedPickupsForRoom(roomRoot, 0f, roomRoot.forward * deltaZ);
            ExpansionCore.DebugInfo($"[FennAriesEvidenceFolder] Aligned manor-placed Outer Room '{cleanName}' doorway by localZ={deltaZ:+0.000;-0.000}m.");
        }

        private static bool IsOuterRoomName(string rawName)
        {
            string key = NormalizeKey(rawName);
            if (string.IsNullOrEmpty(key)) return false;
            return key == "TOOLSHED"
                || key == "BOMBSHELTER"
                || key == "SHELTER"
                || key == "SCHOOLHOUSE"
                || key == "SHRINE"
                || key == "ROOTCELLAR"
                || key == "HOVEL"
                || key == "TRADINGPOST"
                || key == "TOMB";
        }

        private static bool IsOuterRoomEngine(GameObject engineGo, string roomName = null)
        {
            if (IsOuterRoomName(roomName))
                return true;
            if (engineGo == null)
                return false;
            if (IsOuterRoomName(engineGo.name))
                return true;

            var efsm = engineGo.GetComponent<PlayMakerFSM>();
            if (efsm != null)
            {
                string disp = efsm.FsmVariables.FindFsmString("ROOM NAME")?.Value;
                if (IsOuterRoomName(disp))
                    return true;

                GameObject prefab = efsm.FsmVariables.FindFsmGameObject("Room Prefab")?.Value;
                if (prefab != null && prefab.GetComponent<EnvironmentPart>() != null && prefab.GetComponent<Room>() == null)
                    return true;
            }
            return false;
        }

        private Transform GetPickupSpawnPoolsRoot()
        {
            if (_pickupSpawnPoolsRoot != null) return _pickupSpawnPoolsRoot;
            var sys = GameObject.Find("/__SYSTEM");
            if (sys != null)
                _pickupSpawnPoolsRoot = sys.transform.Find("Pickup Spawn Pools");
            return _pickupSpawnPoolsRoot;
        }

        private void SnapshotPreProducePickups()
        {
            _preProducePickupIds.Clear();
            var pool = GetPickupSpawnPoolsRoot();
            if (pool == null) return;
            int cc = pool.childCount;
            for (int i = 0; i < cc; i++)
            {
                var ch = pool.GetChild(i);
                if (ch != null && ch.gameObject.activeInHierarchy)
                    _preProducePickupIds.Add(ch.GetInstanceID());
            }
        }

        /// <summary>
        /// Keeps unparented room pickups in <c>/__SYSTEM/Pickup Spawn Pools</c> aligned whenever a
        /// newly spawned room receives a post-spawn yaw correction or doorway local-Z shift.
        /// </summary>
        private void TransformSpawnedPickupsForRoom(Transform roomRoot, float deltaYawDeg, Vector3 worldShift)
        {
            if (roomRoot == null) return;
            bool doRot = Mathf.Abs(deltaYawDeg) > 0.5f;
            bool doShift = worldShift.sqrMagnitude > 0.0001f;
            if (!doRot && !doShift) return;

            var pool = GetPickupSpawnPoolsRoot();
            if (pool == null) return;

            Vector3 pivot = roomRoot.position;
            Quaternion q = doRot ? Quaternion.Euler(0f, deltaYawDeg, 0f) : Quaternion.identity;
            int moved = 0;

            int cc = pool.childCount;
            for (int i = 0; i < cc; i++)
            {
                var item = pool.GetChild(i);
                if (item == null || !item.gameObject.activeInHierarchy) continue;
                if (_preProducePickupIds.Contains(item.GetInstanceID())) continue;

                Vector3 rel = item.position - pivot;
                if (rel.x * rel.x + rel.z * rel.z > 196.0f) continue; // Within 14m horizontal radius of room center

                Vector3 pos = item.position;
                if (doRot)
                {
                    pos = pivot + (q * (pos - pivot));
                    item.rotation = q * item.rotation;
                }
                if (doShift)
                {
                    pos += worldShift;
                }
                item.position = pos;
                moved++;
            }

            if (moved > 0)
            {
                ExpansionCore.DebugInfo($"[FennAriesEvidenceFolder] Relocated {moved} spawned pickup(s) in Pickup Spawn Pools for '{roomRoot.name}' (dYaw={deltaYawDeg:F0}°, shift=({worldShift.x:F2},{worldShift.z:F2})).");
            }
        }

        /// <summary>
        /// Registers a lightweight child <see cref="Room"/> proxy at the exact Manor grid tile center
        /// for a Manor-placed Outer Room (which only carries <see cref="EnvironmentPart"/>, not <see cref="Room"/>).
        /// Without this proxy, <c>GridManager.GetRoom(col, rank)</c> returns <c>null</c> when the player steps
        /// inside the Outer Room, flipping <c>IsPlayerOutside = true</c> and culling adjacent Manor rooms (e.g.
        /// turning the Hallway behind the player into void/trees). Keeping the proxy on a renderer-free child
        /// with <c>AddressableData == null</c> avoids any conflict with <see cref="EnvironmentPart"/> mesh loading
        /// and ensures walking past the back wall of oversized Outer Rooms never culls the Outer Room itself.
        /// </summary>
        private void EnsureOuterRoomGridProxy(Transform roomRoot, string cleanName, int col, int rank)
        {
            if (roomRoot == null) return;
            int id = roomRoot.GetInstanceID();
            if (!_gridProxyOuterRoomIds.Add(id)) return;

            try
            {
                // Avoid double-registration if a Room proxy already exists
                if (roomRoot.GetComponentInChildren<Room>(true) != null)
                    return;

                var gm = GridManager.Instance;
                if (gm == null) return;

                var proxyGo = new GameObject(roomRoot.name);
                proxyGo.SetActive(false);

                var proxyTf = proxyGo.transform;
                proxyTf.SetParent(roomRoot, false);
                proxyTf.localPosition = Vector3.zero;
                proxyTf.localRotation = Quaternion.identity;
                proxyTf.localScale = Vector3.one;

                // All Outer Rooms have their single entry doorway at local +Z, which corresponds to
                // WallNorth in Room.CalculateRotations() (yaw=0° -> World North +Z, yaw=90° -> World East +X,
                // yaw=180° -> World South -Z, yaw=270° -> World West -X).
                var roomComp = proxyGo.AddComponent<Room>();
                roomComp.WallNorth = WallType.Door;
                roomComp.WallEast = WallType.Closed;
                roomComp.WallSouth = WallType.Closed;
                roomComp.WallWest = WallType.Closed;
                roomComp.SnapToGrid = false;
                roomComp.RoomSize = 10f;
                roomComp.MinPlayerY = GetOuterRoomMinPlayerY(cleanName);
                roomComp.CullingType = CullingState.Forced_on;
                roomComp.AffectedByEnableColliders = false;

                proxyGo.SetActive(true);
                roomComp.CalculateRotations();

                bool inGrid = col >= 0 && col <= 4 && rank >= 0 && rank <= 8 && gm.GetRoom(col, rank) != null;
                if (!inGrid)
                {
                    gm.AutoRegisterRoom(roomComp, false);
                }
                if (gm.InstantiatedRoomList != null && !gm.InstantiatedRoomList.Contains(roomComp))
                {
                    gm.InstantiatedRoomList.Add(roomComp);
                }

                ExpansionCore.DebugInfo($"[FennAriesEvidenceFolder] Registered GridManager Room proxy for manor-placed Outer Room '{cleanName}' at ({col},{rank}) yaw={roomRoot.eulerAngles.y:F0}° minY={roomComp.MinPlayerY:F1}.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[FennAriesEvidenceFolder] EnsureOuterRoomGridProxy('{cleanName}') error: {ex.Message}");
            }
        }

        private static float GetOuterRoomMinPlayerY(string cleanName)
        {
            string key = NormalizeKey(cleanName);
            return key switch
            {
                "BOMBSHELTER" => -12.0f,
                "SHELTER" => -12.0f,
                "SHRINE" => -6.0f,
                "ROOTCELLAR" => -4.0f,
                _ => -2.0f
            };
        }

        private static float GetOuterRoomDoorwayLocalZShift(string cleanName)
        {
            string key = NormalizeKey(cleanName);
            return key switch
            {
                "SCHOOLHOUSE" => -0.82f,
                "BOMBSHELTER" => 0.884f,
                "SHELTER" => 0.884f,
                "TRADINGPOST" => -1.96f,
                "SHRINE" => -7.83f,
                _ => 0f // Root Cellar, Hovel, Toolshed already have entry doorways at local +Z = +5.00m
            };
        }

        private void TrackManorOuterRoom(Transform roomRoot)
        {
            if (roomRoot == null) return;
            for (int i = 0; i < _manorOuterRooms.Count; i++)
            {
                if (_manorOuterRooms[i] != null && _manorOuterRooms[i].Pointer == roomRoot.Pointer)
                    return;
            }
            _manorOuterRooms.Add(roomRoot);
        }

        private void RefreshTrackedManorOuterRooms()
        {
            for (int i = _manorOuterRooms.Count - 1; i >= 0; i--)
            {
                var t = _manorOuterRooms[i];
                if (t == null)
                {
                    _manorOuterRooms.RemoveAt(i);
                    continue;
                }
                TryRepairManorOuterRoom(t, MoraJaiHouseManager.CleanRoomName(t.name));
            }
        }

        private static bool EnsureSpawnedRoomFacesEntry(
            Transform roomRoot,
            string cleanName,
            int col,
            int rank,
            int entryWorldSide,
            bool[] validEntryMetaDoors,
            out int correctedMapRotSteps)
        {
            correctedMapRotSteps = 0;
            if (roomRoot == null || entryWorldSide < 0 || entryWorldSide > 3) return false;

            bool[] physDoors = new bool[4]; // 0=-Z, 1=-X, 2=+Z, 3=+X
            int metaOffset = FennAriesWindowTape.DetectRoomMetaLocalOffset(roomRoot);

            // Prefer RotatorTarget-filtered validEntryMetaDoors so solid dead-end walls or gated doors
            // marked WallType.Door on Room (Boiler Room N, Closed Exhibit N, Foundation N, Rotunda N/E,
            // Mechanarium N/E/W, Tunnel N, Room 8 E, Secret Passage N) are never treated as enterable.
            bool anyDoor = false;
            if (validEntryMetaDoors != null && validEntryMetaDoors.Length >= 4)
            {
                for (int i = 0; i < 4; i++)
                {
                    if (validEntryMetaDoors[i])
                    {
                        physDoors[(i + metaOffset) & 3] = true;
                        anyDoor = true;
                    }
                }
            }
            if (!anyDoor)
            {
                var roomComp = roomRoot.GetComponent<Room>();
                if (roomComp != null)
                {
                    WallType[] wt = { roomComp.WallNorth, roomComp.WallEast, roomComp.WallSouth, roomComp.WallWest };
                    for (int i = 0; i < 4; i++)
                    {
                        if (wt[i] == WallType.Door)
                        {
                            physDoors[(i + metaOffset) & 3] = true;
                            anyDoor = true;
                        }
                    }
                }
            }
            if (!anyDoor) return false;

            if (HasPhysicalDoorFacingWorldSide(roomRoot, physDoors, entryWorldSide))
                return false;

            // Only rotate if the spawned yaw somehow left a non-door wall facing the player's entry threshold;
            // pick the entry-connecting yaw with the fewest off-edge doorways (prefers 0, falls back cleanly in corners).
            float origYaw = roomRoot.eulerAngles.y;
            int bestStep = -1;
            int bestOffEdge = int.MaxValue;
            for (int step = 0; step < 4; step++)
            {
                float candidateYaw = step * 90f;
                roomRoot.eulerAngles = new Vector3(roomRoot.eulerAngles.x, candidateYaw, roomRoot.eulerAngles.z);
                if (!HasPhysicalDoorFacingWorldSide(roomRoot, physDoors, entryWorldSide))
                    continue;

                int offEdgeCount = 0;
                for (int ps = 0; ps < 4; ps++)
                {
                    if (!physDoors[ps]) continue;
                    int ws = PhysLocalToWorldSide(roomRoot, ps);
                    if (ws == entryWorldSide) continue;
                    if (IsWorldSideOutsideManor(col, rank, ws)) offEdgeCount++;
                }
                if (offEdgeCount < bestOffEdge)
                {
                    bestOffEdge = offEdgeCount;
                    bestStep = step;
                    if (offEdgeCount == 0) break;
                }
            }

            if (bestStep >= 0)
            {
                float chosenYaw = bestStep * 90f;
                roomRoot.eulerAngles = new Vector3(roomRoot.eulerAngles.x, chosenYaw, roomRoot.eulerAngles.z);
                // Tile 1..45 have identity rotation (0°), so PLAN MANAGEMENT rotates rooms by mapRotSteps * 90°.
                correctedMapRotSteps = bestStep;
                ExpansionCore.DebugInfo($"[FennAriesEvidenceFolder] Corrected spawned '{cleanName}' yaw {origYaw:F0}° -> {chosenYaw:F0}° (mapRot={correctedMapRotSteps * 90}°, offEdgeDoors={bestOffEdge}) so doorway connects to entry side {entryWorldSide}.");
                return true;
            }

            roomRoot.eulerAngles = new Vector3(roomRoot.eulerAngles.x, origYaw, roomRoot.eulerAngles.z);
            return false;
        }

        private void SyncMapTileTextureAfterYawFix(int col, int rank, int mapRotSteps, GameObject engineGo)
        {
            if (col < 0 || col > 4 || rank < 0 || rank > 8 || engineGo == null) return;
            try
            {
                var efsm = engineGo.GetComponent<PlayMakerFSM>();
                int normRot = ((mapRotSteps % 4) + 4) % 4;
                Texture correctedTex = efsm?.FsmVariables.FindFsmTexture(DirectionKeys[normRot])?.Value
                                       ?? efsm?.FsmVariables.FindFsmTexture("NORTH")?.Value;
                Texture correctedTextless = efsm?.FsmVariables.FindFsmTexture(DirectionKeys[normRot] + "_textless")?.Value
                                            ?? correctedTex;
                if (correctedTex == null) return;

                int tileNum = rank * 5 + col + 1;
                if (_gridFsm != null)
                {
                    var mapTileT = _gridFsm.transform.Find($"Tile {tileNum}/Map Tile {tileNum}");
                    if (mapTileT != null)
                    {
                        var mr = mapTileT.GetComponent<MeshRenderer>();
                        if (mr != null && mr.material != null)
                            mr.material.mainTexture = correctedTex;

                        var mtFsm = mapTileT.GetComponent<PlayMakerFSM>();
                        if (mtFsm != null)
                        {
                            var mv = mtFsm.FsmVariables;
                            SetFsmTex(mv, "North Facing Texture", correctedTex);
                            SetFsmTex(mv, "TextureN", correctedTex);
                            var tE = efsm?.FsmVariables.FindFsmTexture(DirectionKeys[(normRot + 1) & 3])?.Value;
                            var tS = efsm?.FsmVariables.FindFsmTexture(DirectionKeys[(normRot + 2) & 3])?.Value;
                            var tW = efsm?.FsmVariables.FindFsmTexture(DirectionKeys[(normRot + 3) & 3])?.Value;
                            if (tE != null) { SetFsmTex(mv, "East Facing Texture", tE); SetFsmTex(mv, "TextureE", tE); }
                            if (tS != null) { SetFsmTex(mv, "South Facing Texture", tS); SetFsmTex(mv, "TextureS", tS); }
                            if (tW != null) { SetFsmTex(mv, "West Facing Texture", tW); SetFsmTex(mv, "TextureW", tW); }
                        }

                        var textlessOverlayT = mapTileT.Find("Map Tile Textless Overlay(Clone)/Textless overlay");
                        var ovMr = textlessOverlayT != null ? textlessOverlayT.GetComponent<MeshRenderer>() : null;
                        if (ovMr != null && ovMr.material != null && correctedTextless != null)
                            ovMr.material.mainTexture = correctedTextless;
                    }
                }
                if (_planManagementFsm != null)
                {
                    SetFsmTex(_planManagementFsm.FsmVariables, $"PLAN{_pendingProducedSlot} - MAP", correctedTex);
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[FennAriesEvidenceFolder] SyncMapTileTextureAfterYawFix note: {ex.Message}");
            }
        }

        private static bool HasPhysicalDoorFacingWorldSide(Transform roomRoot, bool[] physDoors, int targetWorldSide)
        {
            for (int ps = 0; ps < 4; ps++)
            {
                if (physDoors[ps] && PhysLocalToWorldSide(roomRoot, ps) == targetWorldSide)
                    return true;
            }
            return false;
        }

        private static int PhysLocalToWorldSide(Transform roomRoot, int physSide)
        {
            Vector3 localDir = physSide switch
            {
                0 => Vector3.back,    // -Z
                1 => Vector3.left,    // -X
                2 => Vector3.forward, // +Z
                _ => Vector3.right    // +X
            };
            Vector3 wd = roomRoot.TransformDirection(localDir);
            if (Mathf.Abs(wd.z) >= Mathf.Abs(wd.x))
                return wd.z >= 0f ? 0 : 2; // +Z=N(0), -Z=S(2)
            return wd.x >= 0f ? 1 : 3;     // +X=E(1), -X=W(3)
        }

        private void CleanupTempCenterTier1Injection()
        {
            if (_tempCenterTier1Engine == null) return;
            PruneEngineFromCenterTier1(_tempCenterTier1Engine);
            _tempCenterTier1Engine = null;
        }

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

        private static bool TryComputeGridTileFromWorldPos(Vector3 worldPos, out int col, out int rank)
        {
            GetManorGridOrigin(out float originX, out float originZ);
            float gx = (worldPos.x - originX) / 10f;
            float gz = (worldPos.z - originZ) / 10f;
            col = Mathf.RoundToInt(gx);
            rank = Mathf.RoundToInt(gz);
            if (col < 0 || col > 4 || rank < 0 || rank > 8) return false;
            return Mathf.Abs(gx - col) <= 0.35f && Mathf.Abs(gz - rank) <= 0.35f;
        }

        private static bool TryInferTargetGridTileFromContext(int cardinalSteps, out int targetCol, out int targetRank)
        {
            targetCol = -1;
            targetRank = -1;

            Vector3 refPos;
            var gm = GridManager.Instance;
            if (gm != null && gm.LastRoom != null)
            {
                refPos = gm.LastRoom.transform.position;
            }
            else
            {
                var player = ExpansionSceneCache.GetPlayerTransform();
                if (player == null) return false;
                refPos = player.position;
            }

            GetManorGridOrigin(out float originX, out float originZ);
            int curCol = Mathf.RoundToInt((refPos.x - originX) / 10f);
            int curRank = Mathf.RoundToInt((refPos.z - originZ) / 10f);
            if (curCol < 0 || curCol > 4 || curRank < 0 || curRank > 8)
                return false;

            int dc = cardinalSteps == 1 ? 1 : (cardinalSteps == 3 ? -1 : 0);
            int dr = cardinalSteps == 0 ? 1 : (cardinalSteps == 2 ? -1 : 0);
            int nc = curCol + dc;
            int nr = curRank + dr;
            if (nc < 0 || nc > 4 || nr < 0 || nr > 8)
                return false;

            targetCol = nc;
            targetRank = nr;
            return true;
        }

        private bool ImpoundOrindianRoomInternal(string engineName, string displayName)
        {
            if (!CanImpoundFromOrindianDraft() || string.IsNullOrWhiteSpace(engineName))
                return false;

            EnsureReferences();
            GameObject engineGo = null;
            if (_roomEnginesRoot != null)
            {
                var found = _roomEnginesRoot.Find(engineName);
                if (found != null) engineGo = found.gameObject;
                if (engineGo == null)
                {
                    string targetNorm = NormalizeKey(engineName);
                    for (int i = 0; i < _roomEnginesRoot.childCount; i++)
                    {
                        var ch = _roomEnginesRoot.GetChild(i);
                        if (ch == null) continue;
                        if (string.Equals(NormalizeKey(ch.name), targetNorm, StringComparison.OrdinalIgnoreCase))
                        {
                            engineGo = ch.gameObject;
                            break;
                        }
                    }
                }
            }

            if (engineGo == null)
            {
                ExpansionCore.Log.Warning($"[FennAriesEvidenceFolder] Could not resolve Room Engine '{engineName}' for B2 impound.");
                return false;
            }

            _storedEngine = engineGo;
            _storedEngineName = engineGo.name;
            _storedRoomName = !string.IsNullOrWhiteSpace(displayName) ? displayName : engineGo.name;
            var efsm = engineGo.GetComponent<PlayMakerFSM>();
            _storedGemCost = efsm?.FsmVariables.FindFsmInt("GEM COST")?.Value ?? 0;
            _storedCardTexture = ResolveCardTextureForEngine(engineGo, draftSlot: 0);
            _storedIsOrindianBlackprint = true;
            _exhibitedInCurrentDraft = false;
            InspectEngineWalls(engineGo, out _storedPrefabDoors, out _storedPrefabWindows, out _storedPrefabEntryDoors);
            if (_storedPrefabDoors == null)
                _storedPrefabDoors = new[] { false, true, true, true }; // Fallback T-Shape (E, S, W)
            if (_storedPrefabEntryDoors == null)
                _storedPrefabEntryDoors = _storedPrefabDoors;

            PruneEngineFromCenterTier1(engineGo);
            ExpansionCore.DebugInfo($"[FennAriesEvidenceFolder] Impounded B2 Blackprint '{_storedRoomName}' (engine='{_storedEngineName}') into Evidence Folder.");
            return true;
        }

        private static void PruneEngineFromCenterTier1(GameObject engineGo)
        {
            if (engineGo == null) return;
            try
            {
                var proxies = Resources.FindObjectsOfTypeAll<PlayMakerArrayListProxy>();
                for (int i = 0; i < proxies.Length; i++)
                {
                    var px = proxies[i];
                    if (px == null || px.arrayList == null || !px.gameObject.scene.IsValid()) continue;
                    if (!string.Equals(px.gameObject.name, "CENTER - Tier 1", StringComparison.OrdinalIgnoreCase)) continue;
                    var list = px.arrayList;
                    for (int j = list.Count - 1; j >= 0; j--)
                    {
                        if (list[j] != null && list[j].Pointer == engineGo.Pointer)
                            list.RemoveAt(j);
                    }
                    break;
                }
            }
            catch { /* safeguard */ }
        }

        private static bool EnsureEngineInActiveDraftLists(GameObject engineGo)
        {
            if (engineGo == null) return false;
            try
            {
                var proxies = Resources.FindObjectsOfTypeAll<PlayMakerArrayListProxy>();
                for (int i = 0; i < proxies.Length; i++)
                {
                    var px = proxies[i];
                    if (px == null || px.arrayList == null || !px.gameObject.scene.IsValid()) continue;
                    if (!string.Equals(px.gameObject.name, "CENTER - Tier 1", StringComparison.OrdinalIgnoreCase)) continue;
                    var list = px.arrayList;
                    bool exists = false;
                    for (int j = 0; j < list.Count; j++)
                    {
                        if (list[j] != null && list[j].Pointer == engineGo.Pointer) { exists = true; break; }
                    }
                    if (!exists)
                    {
                        list.Add(engineGo);
                        return true;
                    }
                    return false;
                }
            }
            catch { /* safeguard */ }
            return false;
        }

        private static void UpdateGemIndicators(Transform planSlot, int gemCost)
        {
            if (planSlot == null) return;
            Transform gemsContainer = planSlot.Find("Gems");
            Transform stepsContainer = planSlot.Find("Steps");
            bool hovelStepsActive = stepsContainer != null && stepsContainer.gameObject.activeSelf;

            if (gemsContainer != null && !hovelStepsActive)
                gemsContainer.gameObject.SetActive(gemCost > 0);

            Transform gemsRoot = (gemsContainer != null ? gemsContainer.Find("GEMS") : null) ?? planSlot.Find("GEMS");
            if (gemsRoot == null) return;
            gemsRoot.gameObject.SetActive(gemCost > 0 && !hovelStepsActive);
            for (int g = 1; g <= 5; g++)
            {
                var gemObj = gemsRoot.Find($"GEM {g}");
                if (gemObj != null)
                    gemObj.gameObject.SetActive(g <= gemCost);
            }
        }

        private static void SetFsmGo(Il2CppHutongGames.PlayMaker.FsmVariables vars, string name, GameObject val)
        {
            var v = vars.FindFsmGameObject(name);
            if (v != null) v.Value = val;
        }

        private static void SetFsmStr(Il2CppHutongGames.PlayMaker.FsmVariables vars, string name, string val)
        {
            var v = vars.FindFsmString(name);
            if (v != null) v.Value = val;
        }

        private static void SetFsmInt(Il2CppHutongGames.PlayMaker.FsmVariables vars, string name, int val)
        {
            var v = vars.FindFsmInt(name);
            if (v != null) v.Value = val;
        }

        private static void SetFsmTex(Il2CppHutongGames.PlayMaker.FsmVariables vars, string name, Texture val)
        {
            var v = vars.FindFsmTexture(name);
            if (v != null) v.Value = val;
        }

        // ====================================================================
        // Shared Internal Drafting Bridge (Reused by BaronCrestCommission)
        // ====================================================================

        private static readonly World.LayeredSfxLayer[] BaronCommissionStampLayers =
        {
            new World.LayeredSfxLayer("put_down_stone_II", startTime: 0.00f, endTime: 0.52f, clipOffset: 0.0f, peakVolume: 0.48f, fadeIn: 0.005f, fadeOut: 0.08f, pitchStart: 0.90f),
            new World.LayeredSfxLayer("Paper (MAP) Unroll 1", startTime: 0.05f, endTime: 1.45f, clipOffset: 0.0f, peakVolume: 0.58f, fadeIn: 0.03f, fadeOut: 0.25f, pitchStart: 1.00f),
        };

        internal static bool IsFennExhibitButtonCurrentlyShown =>
            _instance != null
            && _instance._draftUiActive
            && !_instance.IsDraftRedrawAnimatingInternal()
            && SigilManager.IsEquipped(RealmId.FennAries)
            && _instance._usesRemainingToday > 0
            && _instance._storedEngine != null
            && !_instance._exhibitedInCurrentDraft;

        internal static bool IsVanillaDraftActive()
        {
            return _instance != null && _instance.CheckDraftUiActive();
        }

        /// <summary>
        /// True while a vanilla re-draft animation (Ivory Dice, Study, Drawing Room, Classroom, Inkwell,
        /// Rook, Crown) is playing and vanilla has locked draft input / hidden the Ivory Dice prompt.
        /// Keeps custom right-column abilities (Baron's Seal, Fenn Aries Exhibit) hidden and unclickable
        /// in exact lockstep with vanilla's re-draft animation without falsely ending the draft session.
        /// </summary>
        internal static bool IsDraftRedrawAnimating()
        {
            return _instance != null && _instance.IsDraftRedrawAnimatingInternal();
        }

        private bool IsDraftRedrawAnimatingInternal()
        {
            if (_draftSelector == null || !_draftSelector.activeInHierarchy)
                return false;

            // 1. /__SYSTEM/THE DRAFT/anchor/DRAFT UI/Draw New Floor Plans:
            //    Idle ONLY in "State 1" (initial draft) or "Activate selector" (post-redraw).
            //    Any other active state (State 2..6, REDRAW 1..3) means floorplans are mid-redraw.
            if (_drawNewFloorPlansFsm != null && _drawNewFloorPlansFsm.enabled && _drawNewFloorPlansFsm.gameObject.activeInHierarchy)
            {
                string drawState = _drawNewFloorPlansFsm.ActiveStateName;
                if (!string.IsNullOrEmpty(drawState)
                    && !string.Equals(drawState, "State 1", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(drawState, "Activate selector", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            // 2. /__SYSTEM/THE DRAFT/anchor/DRAFT UI/Draft Controller Selector:
            //    Enters "Disable inputs" (Ivory Dice) or "Temp disable" (Study/other redraws) while
            //    activeInHierarchy remains true.
            if (_draftSelectorFsm != null && _draftSelectorFsm.enabled && _draftSelectorFsm.gameObject.activeInHierarchy)
            {
                string selState = _draftSelectorFsm.ActiveStateName;
                if (string.Equals(selState, "Disable inputs", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(selState, "Temp disable", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            // 3. /__SYSTEM/THE DRAFT/anchor/DRAFT UI/Drafting Actions/Drafting Ability Objects/DICE (slot x)/CLICK fsm:
            //    Stays out of "Wait"/"Hover"/"enable" until the dice roll finishes and DICE TEXT returns,
            //    ensuring right-column icons reappear together with Ivory Dice in their final slot (zero slot jump).
            if (_diceClickFsm != null && _diceClickFsm.enabled && _diceClickFsm.gameObject.activeInHierarchy)
            {
                string diceState = _diceClickFsm.ActiveStateName;
                if (!string.IsNullOrEmpty(diceState)
                    && !string.Equals(diceState, "Wait", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(diceState, "Hover", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(diceState, "enable", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        internal static bool IsCurrentDraftStandaloneStatic()
        {
            return _instance != null && _instance.IsCurrentDraftStandalone();
        }

        internal static void RefreshNeighborSnapshotForCommission()
        {
            if (_instance == null) return;
            _instance.EnsureReferences();
            _instance._neighborCacheSessionId = -1;
            _instance.RefreshNeighborGridSnapshot();
        }

        internal static bool TryComputeRightColumnAbilityPos(int extraSlotOffset, out Vector2 screenPosPx)
        {
            screenPosPx = new Vector2(Screen.width * 0.902f, Screen.height * 0.55f);
            if (_instance == null) return false;
            return _instance.TryComputeRightColumnAbilityPosInternal(extraSlotOffset, out screenPosPx);
        }

        private bool TryComputeRightColumnAbilityPosInternal(int extraSlotOffset, out Vector2 screenPosPx)
        {
            screenPosPx = new Vector2(Screen.width * 0.902f, Screen.height * 0.55f);
            EnsureReferences();

            Camera projCam = (_draftAbilitiesCam != null && _draftAbilitiesCam.enabled) ? _draftAbilitiesCam : _draftCam;
            if (_abilityIconsRoot == null || projCam == null || !projCam.enabled)
                return false;

            int lowestOccupiedSlot = -1;
            if (_abilityObjectsRoot != null)
            {
                int childCount = _abilityObjectsRoot.childCount;
                for (int i = 0; i < childCount; i++)
                {
                    var ch = _abilityObjectsRoot.GetChild(i);
                    if (ch == null || !ch.gameObject.activeInHierarchy) continue;

                    string n = ch.name;
                    if (string.Equals(n, "Temp", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(n, "old backup", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var txtTf = ch.Find("TEXT");
                    if (txtTf != null && !txtTf.gameObject.activeSelf)
                        continue;

                    float localY = _abilityIconsRoot.InverseTransformPoint(ch.position).y;
                    int bestIdx = -1;
                    float bestDist = 0.045f;
                    for (int s = 0; s < 8; s++)
                    {
                        float d = Mathf.Abs(localY - AbilitySlotLocalYs[s]);
                        if (d < bestDist)
                        {
                            bestDist = d;
                            bestIdx = s;
                        }
                    }
                    if (bestIdx > lowestOccupiedSlot)
                        lowestOccupiedSlot = bestIdx;
                }
            }

            int baseSlot = lowestOccupiedSlot < 0 ? 2 : (lowestOccupiedSlot + 1);
            int targetSlot = baseSlot + Math.Max(0, extraSlotOffset);
            float targetLocalY = targetSlot < AbilitySlotLocalYs.Length
                ? AbilitySlotLocalYs[targetSlot]
                : (AbilitySlotLocalYs[AbilitySlotLocalYs.Length - 1] - 0.08f * (targetSlot - (AbilitySlotLocalYs.Length - 1)));

            Vector3 localPos = new Vector3(
                AbilityIconLocalX,
                targetLocalY + AbilityIconLocalYOffset,
                AbilityIconLocalZ);
            Vector3 worldPos = _abilityIconsRoot.TransformPoint(localPos);
            Vector3 sp = projCam.WorldToScreenPoint(worldPos);
            if (sp.z > 0.05f && sp.x > 40f && sp.x < Screen.width - 20f && sp.y > 40f && sp.y < Screen.height - 40f)
            {
                screenPosPx = new Vector2(sp.x, sp.y);
                return true;
            }
            return false;
        }

        internal static void GetOfferedEnginePointers(System.Collections.Generic.HashSet<IntPtr> outPtrs)
        {
            if (outPtrs == null || _instance == null) return;
            _instance.EnsureReferences();
            if (_instance._planManagementFsm == null) return;
            var vars = _instance._planManagementFsm.FsmVariables;
            for (int slot = 1; slot <= 3; slot++)
            {
                var eng = vars.FindFsmGameObject($"PLAN{slot} - ENGINE")?.Value;
                if (eng != null) outPtrs.Add(eng.Pointer);
            }
        }

        internal static bool IsOuterRoomEngineStatic(GameObject engineGo, string roomName = null)
        {
            return IsOuterRoomEngine(engineGo, roomName);
        }

        internal static bool IsGarageEngine(GameObject engineGo)
        {
            if (engineGo == null) return false;
            string eng = NormalizeKey(engineGo.name);
            if (eng == "GARAGE") return true;
            var efsm = engineGo.GetComponent<PlayMakerFSM>();
            string disp = NormalizeKey(efsm?.FsmVariables.FindFsmString("ROOM NAME")?.Value ?? "");
            return disp == "GARAGE";
        }

        internal static bool IsSecretGardenEngine(GameObject engineGo)
        {
            if (engineGo == null) return false;
            string eng = NormalizeKey(engineGo.name);
            if (eng == "SECRETGARDEN") return true;
            var efsm = engineGo.GetComponent<PlayMakerFSM>();
            string disp = NormalizeKey(efsm?.FsmVariables.FindFsmString("ROOM NAME")?.Value ?? "");
            return disp == "SECRETGARDEN";
        }

        /// <summary>
        /// Vanilla Garage Manor placement rules (verified via PLAN PICKER's EDGE ADVANCE WESTWING - G,
        /// EDGEPIERCE WEST, EDGEPIERCE EAST, EDGE RETREAT WESTWING - G, and Garage TerrainCode):
        ///   - Manor only (not Outer Room)
        ///   - West Wing (col 0 = A), Ranks 4..8 (0-based rank 3..7 = A4..A8)
        ///   - Drafting North (cardinalSteps == 0, CREEP from A3..A7) or West (cardinalSteps == 3, PIERCE from B4..B8);
        ///     Garage has no North interior door, so South retreat from A5..A9 is never permitted.
        /// </summary>
        internal static bool IsGaragePlacementAllowed(bool standalone, int targetCol, int targetRank, int cardinalSteps)
        {
            return !standalone
                && targetCol == 0
                && targetRank >= 3 && targetRank <= 7
                && (cardinalSteps == 0 || cardinalSteps == 3);
        }

        /// <summary>
        /// Vanilla Secret Garden Key restriction (verified via
        /// /UI OVERLAY CAM/Locked Door/Fly In Folders/Key Fly In/SECRET GARDEN KEY "Tile Names" proxy):
        ///   Exact 12 allowed Manor tiles:
        ///     West Wing: Tile 11 (A3), Tile 16 (A4), Tile 21 (A5), Tile 26 (A6), Tile 31 (A7), Tile 36 (A8)
        ///     East Wing: Tile 15 (E3), Tile 20 (E4), Tile 25 (E5), Tile 30 (E6), Tile 35 (E7), Tile 40 (E8)
        ///   Excludes Ranks 1-2 (A1/A2/E1/E2 front facade &amp; thorny arch), Rank 9 corners (A9/E9), interior
        ///   columns (B..D), and Outer Room drafts.
        /// </summary>
        internal static bool IsSecretGardenPlacementAllowed(bool standalone, int targetCol, int targetRank)
        {
            return !standalone
                && (targetCol == 0 || targetCol == 4)
                && targetRank >= 2 && targetRank <= 7;
        }

        internal static bool TryGetCurrentDraftLocation(
            out bool standalone,
            out int targetCol,
            out int targetRank,
            out int cardinalSteps)
        {
            standalone = false;
            targetCol = -1;
            targetRank = -1;
            cardinalSteps = 0;

            if (_instance == null) return false;
            _instance.EnsureReferences();

            if (_instance._planManagementFsm != null)
            {
                var standVar = _instance._planManagementFsm.FsmVariables.FindFsmBool("Standalone");
                if (standVar != null) standalone = standVar.Value;
            }

            int planCardTile = _instance.TryReadLiveTargetTileFromDraftPlan(out bool planCardOuter);
            if (planCardOuter)
                standalone = true;

            int gridTargetTile = 0;
            if (!standalone && _instance._gridFsm != null)
            {
                var gridTargetVar = _instance._gridFsm.FsmVariables.FindFsmInt("Target Tile");
                if (gridTargetVar != null) gridTargetTile = gridTargetVar.Value;
            }

            int targetTile = 0;
            bool targetTileIsLive = false;
            if (!standalone)
            {
                if (planCardTile >= 1 && planCardTile <= 45)
                {
                    targetTile = planCardTile;
                    targetTileIsLive = true;
                }
                else if (gridTargetTile >= 1 && gridTargetTile <= 45)
                {
                    targetTile = gridTargetTile;
                    targetTileIsLive = true;
                }
                else if (_instance._planManagementFsm != null)
                {
                    var tileVar = _instance._planManagementFsm.FsmVariables.FindFsmInt("TargetTile");
                    if (tileVar != null && tileVar.Value >= 1 && tileVar.Value <= 45)
                        targetTile = tileVar.Value;
                }
            }

            bool hasGridTile = !standalone && targetTile >= 1 && targetTile <= 45;
            if (hasGridTile)
            {
                targetCol = (targetTile - 1) % 5;
                targetRank = (targetTile - 1) / 5;
            }

            bool resolvedDir = false;
            if (hasGridTile && targetTileIsLive && _instance._gridFsm != null)
            {
                int currentTile = _instance._gridFsm.FsmVariables.FindFsmInt("Current Tile")?.Value ?? 0;
                if (currentTile >= 1 && currentTile <= 45)
                {
                    int curCol = (currentTile - 1) % 5;
                    int curRank = (currentTile - 1) / 5;
                    int dc = targetCol - curCol;
                    int dr = targetRank - curRank;
                    if (dc == 0 && dr == 1)       { cardinalSteps = 0; resolvedDir = true; }
                    else if (dc == 1 && dr == 0)  { cardinalSteps = 1; resolvedDir = true; }
                    else if (dc == 0 && dr == -1) { cardinalSteps = 2; resolvedDir = true; }
                    else if (dc == -1 && dr == 0) { cardinalSteps = 3; resolvedDir = true; }
                }
            }
            if (!resolvedDir && _instance._gridFsm != null)
            {
                var gridCardVar = _instance._gridFsm.FsmVariables.FindFsmFloat("Cardinal Direction");
                if (gridCardVar != null)
                {
                    cardinalSteps = (((Mathf.RoundToInt(gridCardVar.Value / 90f) + 2) % 4) + 4) % 4;
                    resolvedDir = true;
                }
            }
            if (!resolvedDir)
            {
                var cam = Camera.main;
                if (cam != null)
                    cardinalSteps = ((Mathf.RoundToInt(cam.transform.eulerAngles.y / 90f) % 4) + 4) % 4;
            }

            if (!hasGridTile && !standalone && TryInferTargetGridTileFromContext(cardinalSteps, out int inferredCol, out int inferredRank))
            {
                targetCol = inferredCol;
                targetRank = inferredRank;
                hasGridTile = true;
            }

            return standalone || hasGridTile;
        }

        internal static bool TryValidateRoomForCurrentDraft(
            GameObject engineGo,
            bool allowInteriorWindows,
            out int bestRotSteps,
            out int validRotCount,
            out int cardinalSteps,
            out int targetCol,
            out int targetRank,
            out bool standalone,
            out Texture orientedCardTex,
            bool allowOffEdgeDoors = false)
        {
            bestRotSteps = 0;
            validRotCount = 0;
            cardinalSteps = 0;
            targetCol = -1;
            targetRank = -1;
            standalone = false;
            orientedCardTex = null;

            if (_instance == null || engineGo == null) return false;
            _instance.EnsureReferences();

            InspectEngineWalls(engineGo, out var doors, out var windows, out var entryDoors);
            if (!_instance.TryFindValidRotationForWalls(
                doors,
                windows,
                engineGo.name,
                out bestRotSteps,
                out validRotCount,
                out cardinalSteps,
                out targetCol,
                out targetRank,
                out standalone,
                out _,
                allowInteriorWindows: allowInteriorWindows,
                allowOffEdgeDoors: allowOffEdgeDoors,
                entryDoors: entryDoors))
            {
                return false;
            }

            var efsm = engineGo.GetComponent<PlayMakerFSM>();
            if (efsm != null)
            {
                ResolveTexturesForRotation(efsm, bestRotSteps, cardinalSteps, out Texture mapTex, out Texture draftTex);
                orientedCardTex = draftTex ?? mapTex;
            }
            return true;
        }

        internal static bool TryCommissionRoomIntoDraftSlot(
            GameObject engineGo,
            out int assignedSlot,
            out string resolvedRoomName,
            out int resolvedGemCost,
            out bool standalone)
        {
            assignedSlot = 3;
            resolvedRoomName = "";
            resolvedGemCost = 0;
            standalone = false;

            if (_instance == null || engineGo == null) return false;
            return _instance.TryCommissionRoomIntoDraftSlotInternal(engineGo, out assignedSlot, out resolvedRoomName, out resolvedGemCost, out standalone);
        }

        private bool TryCommissionRoomIntoDraftSlotInternal(
            GameObject engineGo,
            out int assignedSlot,
            out string resolvedRoomName,
            out int resolvedGemCost,
            out bool standalone)
        {
            EnsureReferences();
            // If Fenn Aries already exhibited into Slot 3 in this draft, stamp Baron's Commission into Slot 2 instead
            assignedSlot = (_exhibitedInCurrentDraft && _pendingProducedSlot == 3) ? 2 : 3;
            resolvedRoomName = "";
            resolvedGemCost = 0;
            standalone = false;

            InspectEngineWalls(engineGo, out var doors, out var windows, out var entryDoors);

            TryGetCurrentDraftLocation(out bool curStandalone, out int curCol, out int curRank, out int curCardSteps);
            if (!curStandalone && IsOuterRoomEngine(engineGo))
                return false;
            if (IsGarageEngine(engineGo) && !IsGaragePlacementAllowed(curStandalone, curCol, curRank, curCardSteps))
                return false;
            if (IsSecretGardenEngine(engineGo) && !IsSecretGardenPlacementAllowed(curStandalone, curCol, curRank))
                return false;
            bool allowInteriorWin = curStandalone || IsGarageEngine(engineGo);
            // Allow off-edge doors for all commissioned rooms (4-ways, Straights, T-rooms, etc.);
            // TryFindValidRotationForWalls still prefers minimum-off-edge orientations and base-game
            // CHECK DOORS places door blockers on any off-edge doorway.
            const bool allowOffEdge = true;

            if (!TryFindValidRotationForWalls(
                doors,
                windows,
                engineGo.name,
                out int rotSteps,
                out int validRotCount,
                out int cardinalSteps,
                out int targetCol,
                out int targetRank,
                out standalone,
                out _,
                allowInteriorWindows: allowInteriorWin,
                allowOffEdgeDoors: allowOffEdge,
                entryDoors: entryDoors))
            {
                return false;
            }

            var engineFsm = engineGo.GetComponent<PlayMakerFSM>();
            var poolRem = engineFsm?.FsmVariables.FindFsmBool("POOL REMOVAL");
            if (poolRem != null) poolRem.Value = false;

            WriteEngineToDraftSlot(
                assignedSlot,
                engineGo,
                rotSteps,
                cardinalSteps,
                out resolvedRoomName,
                out resolvedGemCost,
                validRots: _validRotScratch,
                validRotCount: validRotCount,
                clearMaskState: true);

            if (standalone && !IsOuterRoomEngine(engineGo, resolvedRoomName))
                SetStandaloneDoorAllowNonOuterSpawn(true);

            // CRITICAL: NEVER inject ORINDIAN_CASTLE_ONLY Blackprints into "CENTER - Tier 1" (prevents Main Estate pool leaks!)
            // Track temporary CENTER - Tier 1 injection for vanilla non-center rooms so we prune it back out once this draft completes.
            CleanupTempCenterTier1Injection();
            if (IsOrindianBlackprintEngineName(engineGo.name))
            {
                PruneEngineFromCenterTier1(engineGo);
            }
            else if (EnsureEngineInActiveDraftLists(engineGo))
            {
                _tempCenterTier1Engine = engineGo;
            }

            // Snapshot pre-spawn rooms/pickups so post-spawn rotation finalization works identically to Evidence Folder
            _preProduceRoomIds.Clear();
            var existingPool = ExpansionSceneCache.GetRoomSpawnPools();
            if (existingPool != null)
            {
                for (int i = 0; i < existingPool.transform.childCount; i++)
                {
                    var ch = existingPool.transform.GetChild(i);
                    if (ch != null && ch.gameObject.activeInHierarchy && ch.position.y > -50f)
                        _preProduceRoomIds.Add(ch.GetInstanceID());
                }
            }
            SnapshotPreProducePickups();

            if (!_exhibitedInCurrentDraft)
            {
                _awaitingProducedRoomSpawn = true;
                _pendingProducedSlot = assignedSlot;
                _pendingApplyWindowTape = false;
                _pendingProducedEngine = engineGo;
                _pendingProducedRoomName = resolvedRoomName;
                _pendingProducedEngineName = engineGo.name;
                _pendingProducedCol = targetCol;
                _pendingProducedRank = targetRank;
                _pendingProducedRotSteps = rotSteps;
                _pendingProducedEntryWorldSide = (cardinalSteps + 2) % 4;
                _pendingProducedStandalone = standalone;
                _pendingProducedDoors = doors;
                _pendingProducedWindows = windows;
                _pendingProducedEntryDoors = entryDoors;
                _pendingProducedDeadline = Time.unscaledTime + 30.0f;
                _pendingSettleRoomId = 0;
                _pendingSettleReadyAt = 0f;
            }

            RefreshDraftChoices();
            World.ExpansionAudioService.PlayLayeredCue(
                "BaronCommissionStamp",
                BaronCommissionStampLayers,
                bus: World.MixerBus.Gameplay);
            ExpansionCore.DebugInfo($"[BaronCrestCommission] Stamped '{resolvedRoomName}' into Draft Slot {assignedSlot} (rot={rotSteps * 90}°, validRots={validRotCount}, card={cardinalSteps * 90}°, tile=({targetCol},{targetRank}), standalone={standalone}).");
            return true;
        }

        internal static bool WasCommissionedRoomDrafted(int assignedSlot, GameObject commissionedEngine, bool standalone)
        {
            if (_instance == null || commissionedEngine == null) return false;
            _instance.EnsureReferences();

            if (standalone)
            {
                _instance.EnsureOuterRoomReferences();
                var outerEng = _instance._outerRoomTileFsm?.FsmVariables.FindFsmGameObject("Room Engine")?.Value;
                if (outerEng != null && outerEng.Pointer == commissionedEngine.Pointer)
                    return true;
                var plan1Eng = _instance._planManagementFsm?.FsmVariables.FindFsmGameObject("PLAN1 - ENGINE")?.Value;
                if (plan1Eng != null && plan1Eng.Pointer == commissionedEngine.Pointer)
                    return true;
                return false;
            }

            if (_instance._planManagementFsm != null)
            {
                int pick = _instance._planManagementFsm.FsmVariables.FindFsmInt("Pick")?.Value ?? 0;
                var slotEng = _instance._planManagementFsm.FsmVariables.FindFsmGameObject($"PLAN{assignedSlot} - ENGINE")?.Value;
                if (pick == assignedSlot && slotEng != null && slotEng.Pointer == commissionedEngine.Pointer)
                    return true;
                if (pick >= 1 && pick <= 3 && pick != assignedSlot)
                    return false;
            }

            return false;
        }

        internal static void CleanupCommissionTempPoolInjection()
        {
            _instance?.CleanupTempCenterTier1Injection();
        }

        private static bool IsOrindianBlackprintEngineName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            string n = name.Trim().ToUpperInvariant();
            return n == "ORINDIAN VESTIBULE"
                || n == "THE CELLS"
                || n == "THE OUBLIETTE"
                || n == "TORCH GALLERY"
                || n == "ROYAL CRYPT"
                || n == "SUNKEN AQUEDUCT"
                || n == "KING'S CHAMBER"
                || n == "KINGS CHAMBER"
                || n == "SOLITARY CONFINEMENT"
                || n == "EFFIGY CHAMBER"
                || n.IndexOf("ORINDIAN", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// Stamps the virtual "The Epilogue" floorplan card directly onto the Baron's Commission
        /// drafting slot (Slot 3, or Slot 2 if Fenn Aries already exhibited into Slot 3) without
        /// adding any engine into PLAN PICKER or The Room Engines.
        /// </summary>
        internal static bool TryStampEpilogueIntoDraftSlot(
            GameObject virtualEngine,
            Texture cardTex,
            out int assignedSlot,
            out PlayMakerFSM draftPlanFsm,
            out PlayMakerFSM draftUiFsm,
            out Camera draftCam)
        {
            assignedSlot = 3;
            draftPlanFsm = null;
            draftUiFsm = null;
            draftCam = null;

            if (_instance == null || virtualEngine == null || cardTex == null) return false;
            return _instance.TryStampEpilogueIntoDraftSlotInternal(
                virtualEngine, cardTex, out assignedSlot, out draftPlanFsm, out draftUiFsm, out draftCam);
        }

        private bool TryStampEpilogueIntoDraftSlotInternal(
            GameObject virtualEngine,
            Texture cardTex,
            out int assignedSlot,
            out PlayMakerFSM draftPlanFsm,
            out PlayMakerFSM draftUiFsm,
            out Camera draftCam)
        {
            EnsureReferences();
            assignedSlot = (_exhibitedInCurrentDraft && _pendingProducedSlot == 3) ? 2 : 3;
            draftPlanFsm = null;
            draftUiFsm = _draftUiFsm;
            draftCam = _draftCam;

            if (_draftUiRoot == null || _planManagementFsm == null) return false;

            var pmVars = _planManagementFsm.FsmVariables;
            SetFsmGo(pmVars, $"PLAN{assignedSlot} - ENGINE", virtualEngine);
            SetFsmStr(pmVars, $"PLAN{assignedSlot} - ROOM NAME", "THE EPILOGUE");
            SetFsmInt(pmVars, $"PLAN{assignedSlot} - GEMCOST", 0);
            SetFsmInt(pmVars, $"PLAN{assignedSlot} - GEM COST", 0);
            SetFsmInt(pmVars, $"PLAN{assignedSlot} - ROTATIONa", 0);
            SetFsmInt(pmVars, $"PLAN{assignedSlot} - ROTATIONb", 0);
            SetFsmInt(pmVars, $"PLAN{assignedSlot} - ROTATIONc", 0);
            SetFsmTex(pmVars, $"PLAN{assignedSlot} - DRAFT", cardTex);
            SetFsmTex(pmVars, $"PLAN{assignedSlot} - DRAFTa", cardTex);
            SetFsmTex(pmVars, $"PLAN{assignedSlot} - MAP", cardTex);
            SetFsmTex(pmVars, $"PLAN{assignedSlot} - MAPa", cardTex);

            var archVar = pmVars.FindFsmInt("ArchivedPick");
            if (archVar != null && archVar.Value == assignedSlot)
                archVar.Value = 0;

            if (assignedSlot >= 1 && assignedSlot <= 3)
            {
                var rotFsm = _rotateSlotFsms[assignedSlot - 1];
                if (rotFsm != null)
                {
                    var rv = rotFsm.FsmVariables;
                    SetFsmInt(rv, $"plan{assignedSlot} - rotationa", 0);
                    var darkVar = rv.FindFsmBool("dark darkroom");
                    if (darkVar != null) darkVar.Value = false;
                    var rArch = rv.FindFsmInt("archived pick");
                    if (rArch != null && rArch.Value == assignedSlot) rArch.Value = 0;
                }
            }

            var planT = _draftUiRoot.transform.Find($"DRAFT PLAN {assignedSlot}");
            if (planT != null)
            {
                var mr = planT.GetComponent<MeshRenderer>();
                if (mr != null)
                    mr.material.mainTexture = cardTex;

                var fsms = planT.GetComponents<PlayMakerFSM>();
                PlayMakerFSM pFsm = null;
                if (fsms != null)
                {
                    for (int f = 0; f < fsms.Length; f++)
                    {
                        if (fsms[f] != null && string.Equals(fsms[f].FsmName, "FSM", StringComparison.OrdinalIgnoreCase))
                        {
                            pFsm = fsms[f];
                            break;
                        }
                    }
                    if (pFsm == null && fsms.Length > 0) pFsm = fsms[0];
                }
                if (pFsm != null)
                {
                    draftPlanFsm = pFsm;
                    var pv = pFsm.FsmVariables;
                    SetFsmGo(pv, $"Plan {assignedSlot} Engine", virtualEngine);
                    SetFsmInt(pv, "Gem Cost", 0);
                    if (assignedSlot == 3) SetFsmInt(pv, "Plan 3 Gems Total", 0);
                    SetFsmTex(pv, "ThisTexture", cardTex);
                }

                UpdateGemIndicators(planT, 0);
            }

            if (assignedSlot == 3)
            {
                var plan2 = _draftUiRoot.transform.Find("DRAFT PLAN 2");
                var p2Fsm = plan2 != null ? plan2.GetComponent<PlayMakerFSM>() : null;
                if (p2Fsm != null)
                    SetFsmInt(p2Fsm.FsmVariables, "Plan 3 Gems Total", 0);
            }

            RefreshDraftChoices();
            World.ExpansionAudioService.PlayLayeredCue(
                "BaronCommissionStamp",
                BaronCommissionStampLayers,
                bus: World.MixerBus.Gameplay);
            ExpansionCore.DebugInfo($"[BaronCrestCommission] Stamped virtual 'THE EPILOGUE' into Draft Slot {assignedSlot}.");
            return draftPlanFsm != null;
        }

        internal static void SetDraftPlanCollidersEnabled(bool enabled)
        {
            if (_instance == null) return;
            _instance.EnsureReferences();
            for (int i = 0; i < 3; i++)
            {
                var col = _instance._draftPlanColliders[i];
                if (col != null)
                {
                    try { col.enabled = enabled; } catch { }
                }
            }
        }
    }
}
