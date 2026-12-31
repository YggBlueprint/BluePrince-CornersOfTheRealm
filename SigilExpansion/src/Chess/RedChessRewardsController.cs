using System;
using System.Collections.Generic;
using System.Reflection;
using BluePrinceExpansion.Powers;
using BluePrinceExpansion.World;
using BluePrinceRooms;
using HarmonyLib;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using Il2CppHutongGames.PlayMaker.Actions;
using UnityEngine;

namespace BluePrinceExpansion.Chess
{
    /// <summary>
    /// Implements all 6 permanent Red Chess rewards (Priority 81, immediately after ExpandedChessManager):
    ///   1. Red Pawn   : Maid's Chamber no longer reduces item spawn rates (bypasses `Luck Alter` action 0).
    ///   2. Red Knight : The Axe gains +2 permanent uses (cap 3 -> 5; bonus uses stored in per-slot
    ///                   `BonusAxedRooms` without mutating vanilla ES3 `Axed Room 1..3`).
    ///   3. Red Bishop : Chapel no longer removes 1 Gold on entry (bypasses `TITHES` State 6 deduction while
    ///                   preserving base Piety of the Bishop's +30 Gold first-entry bonus).
    ///   4. Red Rook   : Archives no longer hides a drafted floorplan (sets `PLAN MANAGEMENT` `OFF_ARCHIVES = true`).
    ///   5. Red Queen  : Drafting a Blue Room from a Red Room (including Aquarium, partially-Red rooms,
    ///                   and Red-upgraded rooms) costs 0 Gems. Dynamically waives Blue Room Engine
    ///                   `GEM COST` while standing in a Red Room (outside the Blueprint/Directory menu)
    ///                   and restores exact base/Axed costs upon leaving or opening the Directory.
    ///   6. Red King   : Mandate of the Realms — drafting the Throne Room (base or ascended Throne of the
    ///                   Blue Prince) grants +1 use (this day only) to Corarica Permafrost Charter, Fenn Aries
    ///                   Evidence Folder, Nuance Paraglider, and The Baron's Commission (unless Throne was commissioned).
    ///                   Mora-Jai Charm is intentionally excluded.
    /// </summary>
    public sealed class RedChessRewardsController : IExpansionModule
    {
        public string Name => "Red Chess Rewards";
        public int Priority => 81;

        public const int MaxBonusAxeUses = 2;
        public const int TotalMaxAxeUsesWithRedKnight = 5;

        private static readonly HashSet<string> CanonicalBlueRooms = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ENTRANCE HALL", "ANTECHAMBER", "ROOM 46", "THRONE OF THE BLUE PRINCE",
            "PARLOR", "BILLIARD ROOM", "DEN", "NOOK", "CLOSET", "STOREROOM", "PANTRY", "GARAGE",
            "STUDY", "LIBRARY", "MUSIC ROOM", "OFFICE", "MAIL ROOM", "UTILITY CLOSET", "BOILER ROOM",
            "PUMP ROOM", "WORKSHOP", "LABORATORY", "OBSERVATORY", "DRAFTING STUDIO", "CONSERVATORY",
            "VAULT", "COAT CHECK", "TROPHY ROOM", "BALLROOM", "GALLERY", "ROOM 8", "ATELIER",
            "CHAMBER OF MIRRORS", "MECHANARIUM", "FOUNDATION", "THE FOUNDATION", "LOCKER ROOM", "WINE CELLAR",
            "ROTUNDA", "CLOCK TOWER", "THE POOL", "SAUNA", "FREEZER", "DINING ROOM", "CONFERENCE ROOM",
            "DRAWING ROOM", "WALK-IN CLOSET", "ATTIC", "RUMPUS ROOM", "SECURITY", "SHELTER", "SCHOOLHOUSE"
        };

        private static RedChessRewardsController _instance;
        private static bool _harmonyPatched;

        // 1ns fast-path reward flags (refreshed on NewDay, SlotLoad, and Shatter)
        private static bool _pawnActive;
        private static bool _knightActive;
        private static bool _bishopActive;
        private static bool _rookActive;
        private static bool _queenActive;
        private static bool _kingActive;

        // Per-day runtime state
        private bool _flagsSyncedForDay;
        private bool _rookArchivesDisabledToday;
        private bool _dawnEnginePassDone;
        private float _dawnEnginePassAt;
        private float _dawnEngineFallbackAt;
        private float _nextSlowCheckAt;

        // Red Queen dynamic Red-room -> Blue-room 0-Gem waiver state
        private bool _queenStandingWaiverActive;
        private bool _queenColorCachePostUpgradesSynced;
        private string _lastQueenRoomName;
        private bool _lastQueenBpVisible;
        private readonly List<(string EngineName, FsmInt GemVar, int OriginalCost)> _queenTempWaivedCosts = new List<(string, FsmInt, int)>();

        // Mandate of the Realms state
        private bool _mandateTriggeredToday;
        private int _lastInstantiatedRoomCount = -1;
        private bool _dawnRoomCountBaselineCaptured;
        private PlayMakerFSM _cachedPlanManagementFsm;
        private PlayMakerFSM _cachedPlanPickerFsm;

        internal static void SuspendTemporaryWaiversForQuickSave()
        {
            if (_instance == null) return;
            if (_instance._queenStandingWaiverActive || _instance._queenTempWaivedCosts.Count > 0)
            {
                _instance._queenStandingWaiverActive = false;
                _instance.RestoreRedQueenWaivedGemCosts();
            }
        }

        internal static void ResumeTemporaryWaiversAfterQuickSave()
        {
            if (_instance == null) return;
            _instance._lastQueenRoomName = null;
            if (_queenActive && _instance._dawnEnginePassDone)
            {
                _instance.SyncRedQueenStandingWaiver(
                    ExpansionSceneCache.GetCurrentRoomName(),
                    NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen());
            }
        }

        internal static void CaptureQuickSave(QuickSave.ChessQuickSaveData dst)
        {
            if (dst == null || _instance == null) return;
            dst.MandateTriggeredToday = _instance._mandateTriggeredToday;
        }

        internal static void RestoreQuickSave(QuickSave.ChessQuickSaveData src)
        {
            if (src == null || _instance == null) return;
            RefreshFlagsFromSave();
            _instance._flagsSyncedForDay = true;
            _instance._mandateTriggeredToday = src.MandateTriggeredToday;
            _instance._queenStandingWaiverActive = false;
            _instance._queenTempWaivedCosts.Clear();
            _instance._lastQueenRoomName = null;
            _instance._dawnEnginePassDone = true;
            _instance._dawnRoomCountBaselineCaptured = true;
            ExpansionSceneCache.MarkPlanPickerDawnSetupComplete();
            var gm = GridManager.Instance;
            _instance._lastInstantiatedRoomCount = gm?.InstantiatedRoomList != null ? gm.InstantiatedRoomList.Count : 0;
            if (_rookActive && !_instance._rookArchivesDisabledToday)
                _instance.ApplyRedRookArchivesUnlock();
        }

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
            PatchPlayMakerHooksIfNeeded(harmony);
            ExpansionCore.DebugInfo("[RedChessRewards] Initialized.");
        }

        public void OnNewDay(int dayNumber)
        {
            _flagsSyncedForDay = false;
            _rookArchivesDisabledToday = false;
            _dawnEnginePassDone = false;
            // PLAN PICKER dawn setup runs State 1 (5.0s Wait) -> upgrades -> Axed Room 1 (2.0s Wait) ->
            // Axed Room 1..3 -> Repellent -> Repelled Room Total / State 3 (~7s+ total).
            _dawnEnginePassAt = Time.unscaledTime + 1.0f;
            _dawnEngineFallbackAt = Time.unscaledTime + 15.0f;
            _nextSlowCheckAt = Time.unscaledTime + 0.37f;
            _queenStandingWaiverActive = false;
            _queenColorCachePostUpgradesSynced = false;
            _lastQueenRoomName = null;
            _lastQueenBpVisible = false;
            _queenTempWaivedCosts.Clear();

            _mandateTriggeredToday = false;
            _lastInstantiatedRoomCount = -1;
            _dawnRoomCountBaselineCaptured = false;
            _cachedPlanManagementFsm = null;
            _cachedPlanPickerFsm = null;

            RefreshFlagsFromSave();
        }

        public void OnUpdate()
        {
            var gm = GridManager.Instance;
            if (gm == null || BluePrinceFramework.Persistence.QuickSaveRuntimeGate.IsQuickLoadActive) return;

            if (!_flagsSyncedForDay && ExpansionSaveState.IsSlotLoaded)
            {
                _flagsSyncedForDay = true;
                RefreshFlagsFromSave();
            }

            // Red Queen fast-path: O(1) pointer/frame-cached check so stepping into a Red Room
            // immediately waives Blue Room gem costs before the player clicks any doorway.
            if (_queenActive && _dawnEnginePassDone)
            {
                string curRoom = ExpansionSceneCache.GetCurrentRoomName();
                bool bpOpen = NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen();
                bool postUpgrades = ExpandedChessManager.IsRoomColorCachePostUpgrades;
                bool needCacheResync = postUpgrades && !_queenColorCachePostUpgradesSynced;
                if (needCacheResync
                    || bpOpen != _lastQueenBpVisible
                    || !string.Equals(curRoom, _lastQueenRoomName, StringComparison.Ordinal))
                {
                    _lastQueenRoomName = curRoom;
                    _lastQueenBpVisible = bpOpen;
                    if (postUpgrades) _queenColorCachePostUpgradesSynced = true;
                    SyncRedQueenStandingWaiver(curRoom, bpOpen);
                }
            }
            else if (!_queenActive && _queenStandingWaiverActive)
            {
                _queenStandingWaiverActive = false;
                RestoreRedQueenWaivedGemCosts();
            }

            float now = Time.unscaledTime;
            if (now < _nextSlowCheckAt) return;
            _nextSlowCheckAt = now + 0.37f;

            try
            {
                // 1. Red Rook: disable Archives redaction as soon as PLAN MANAGEMENT is ready
                if (_rookActive && !_rookArchivesDisabledToday)
                    ApplyRedRookArchivesUnlock();

                // 2. Red Knight (bonus Axed rooms) + Red Queen (arm Red->Blue 0-Gem waiver) once PLAN PICKER finishes
                if (!_dawnEnginePassDone && (_knightActive || _queenActive) && now >= _dawnEnginePassAt)
                {
                    if (IsPlanPickerFinishedDawnSetup() || now >= _dawnEngineFallbackAt)
                    {
                        _dawnEnginePassDone = true;
                        if (_knightActive) ApplyBonusAxedRoomsAtDawn();
                        if (_queenActive)
                        {
                            _lastQueenRoomName = null;
                            SyncRedQueenStandingWaiver(
                                ExpansionSceneCache.GetCurrentRoomName(),
                                NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen());
                        }
                    }
                    else
                    {
                        _dawnEnginePassAt = now + 0.4f;
                    }
                }

                // 3. Red King: Mandate of the Realms (watch for drafting the Throne Room — base or ascended)
                if (_kingActive && !_mandateTriggeredToday)
                    PollForThroneDraftMandate(gm);
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[RedChessRewards] OnUpdate error: {ex.Message}");
            }
        }


        public static void RefreshFlagsFromSave()
        {
            if (!ExpansionSaveState.IsSlotLoaded)
            {
                _pawnActive = _knightActive = _bishopActive = _rookActive = _queenActive = _kingActive = false;
                return;
            }

            _pawnActive   = ExpandedChessManager.IsRedPieceShattered(ExpandedChessManager.TrialRedPawn);
            _knightActive = ExpandedChessManager.IsRedPieceShattered(ExpandedChessManager.TrialRedKnight);
            _bishopActive = ExpandedChessManager.IsRedPieceShattered(ExpandedChessManager.TrialRedBishop);
            _rookActive   = ExpandedChessManager.IsRedPieceShattered(ExpandedChessManager.TrialRedRook);
            _queenActive  = ExpandedChessManager.IsRedPieceShattered(ExpandedChessManager.TrialRedQueen);
            _kingActive   = ExpandedChessManager.IsRedPieceShattered(ExpandedChessManager.TrialRedKing);
        }

        /// <summary>
        /// Called immediately when a Red Chess piece shatters in Room 46 (or via debug) so its
        /// permanent reward takes effect right away without waiting for tomorrow's dawn.
        /// </summary>
        public static void OnRedPieceShattered(string pieceId)
        {
            RefreshFlagsFromSave();
            if (_instance == null) return;

            try
            {
                if (string.Equals(pieceId, ExpandedChessManager.TrialRedRook, StringComparison.OrdinalIgnoreCase))
                    _instance.ApplyRedRookArchivesUnlock();
                else if (string.Equals(pieceId, ExpandedChessManager.TrialRedKnight, StringComparison.OrdinalIgnoreCase))
                    _instance.ApplyBonusAxedRoomsAtDawn();
                else if (string.Equals(pieceId, ExpandedChessManager.TrialRedQueen, StringComparison.OrdinalIgnoreCase))
                {
                    _instance._lastQueenRoomName = null;
                    _instance.SyncRedQueenStandingWaiver(
                        ExpansionSceneCache.GetCurrentRoomName(),
                        NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen());
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[RedChessRewards] OnRedPieceShattered('{pieceId}') error: {ex.Message}");
            }
        }

        // ====================================================================
        // Harmony PlayMaker Patches (Zero-Alloc 1ns Early-Exit Fast Paths)
        // ====================================================================

        private static void PatchPlayMakerHooksIfNeeded(HarmonyLib.Harmony harmony)
        {
            if (_harmonyPatched || harmony == null) return;
            try
            {
                var setBoolTarget = typeof(SetFsmBool).GetMethod("OnEnter", BindingFlags.Public | BindingFlags.Instance);
                var setBoolPrefix = typeof(RedChessRewardsController).GetMethod(nameof(SetFsmBool_OnEnter_Prefix), BindingFlags.NonPublic | BindingFlags.Static);
                if (setBoolTarget != null && setBoolPrefix != null)
                    harmony.Patch(setBoolTarget, prefix: new HarmonyMethod(setBoolPrefix));

                var intCompareTarget = typeof(IntCompare).GetMethod("OnEnter", BindingFlags.Public | BindingFlags.Instance);
                var intComparePrefix = typeof(RedChessRewardsController).GetMethod(nameof(IntCompare_OnEnter_Prefix), BindingFlags.NonPublic | BindingFlags.Static);
                if (intCompareTarget != null && intComparePrefix != null)
                    harmony.Patch(intCompareTarget, prefix: new HarmonyMethod(intComparePrefix));

                var setIntTarget = typeof(SetFsmInt).GetMethod("OnEnter", BindingFlags.Public | BindingFlags.Instance);
                var setIntPrefix = typeof(RedChessRewardsController).GetMethod(nameof(SetFsmInt_OnEnter_Prefix), BindingFlags.NonPublic | BindingFlags.Static);
                if (setIntTarget != null && setIntPrefix != null)
                    harmony.Patch(setIntTarget, prefix: new HarmonyMethod(setIntPrefix));

                _harmonyPatched = true;
                ExpansionCore.DebugInfo("[RedChessRewards] Patched PlayMaker SetFsmBool / IntCompare / SetFsmInt hooks.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[RedChessRewards] Harmony patch failed: {ex}");
            }
        }

        /// <summary>
        /// Red Pawn: intercepts Action 0 (`SetFsmBool("maid", true)`) of Maid's Chamber `Luck Alter`
        /// and transitions immediately to `State 5` via `FINISHED` before `Luck Calculator.LUCK` is reduced.
        /// </summary>
        private static bool SetFsmBool_OnEnter_Prefix(SetFsmBool __instance)
        {
            if (!_pawnActive) return true;
            try
            {
                if (__instance == null) return true;
                var varName = __instance.variableName;
                if (varName == null || !string.Equals(varName.Value, "maid", StringComparison.Ordinal))
                    return true;

                var state = __instance.State;
                if (state == null || !string.Equals(state.Name, "Luck Alter", StringComparison.Ordinal))
                    return true;

                ExpansionCore.DebugInfo("[RedChessRewards] Red Pawn active -> suppressed Maid's Chamber Luck Alter penalty.");
                __instance.Fsm?.Event("FINISHED");
                return false;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[RedChessRewards] Red Pawn SetFsmBool prefix error: {ex.Message}");
                return true;
            }
        }

        /// <summary>
        /// Handles two zero-alloc intercepts:
        ///   - Red Bishop: neutralizes Chapel `TITHES` `State 6` (`Current Gold` check) by zeroing the local
        ///     copy so it takes the native `evac -> State 1` exit without deducting 1 Gold or disturbing Base Bishop.
        ///   - Red Knight: raises The Armory's `The Axe Replacement*` local `The Axe Uses` check from 3 -> 5
        ///     without ever mutating `Global Persitent Manager`.
        /// </summary>
        private static void IntCompare_OnEnter_Prefix(IntCompare __instance)
        {
            if (!_bishopActive && !_knightActive) return;
            try
            {
                if (__instance == null) return;
                var int1 = __instance.integer1;
                if (int1 == null) return;

                // 1. Red Bishop: Chapel TITHES State 6 ("Current Gold")
                if (_bishopActive && string.Equals(int1.Name, "Current Gold", StringComparison.Ordinal))
                {
                    var owner = __instance.Owner;
                    var state = __instance.State;
                    if (owner != null && string.Equals(owner.name, "TITHES", StringComparison.Ordinal)
                        && state != null && string.Equals(state.Name, "State 6", StringComparison.Ordinal))
                    {
                        int1.Value = 0;
                        ExpansionCore.DebugInfo("[RedChessRewards] Red Bishop active -> skipped Chapel 1 Gold tithe.");
                        return;
                    }
                }

                // 2. Red Knight: The Armory "The Axe Replacement*" local check on "The Axe Uses"
                if (_knightActive && string.Equals(int1.Name, "The Axe Uses", StringComparison.Ordinal))
                {
                    var state = __instance.State;
                    if (state != null && state.Name != null
                        && state.Name.StartsWith("The Axe Replacement", StringComparison.Ordinal))
                    {
                        int bonusUsed = ExpansionSaveState.Current.BonusAxedRooms?.Count ?? 0;
                        int vanillaUses = Math.Max(0, int1.Value);
                        int totalUses = vanillaUses + bonusUsed;
                        if (vanillaUses >= 3 && totalUses < TotalMaxAxeUsesWithRedKnight)
                        {
                            // Keep Armory's local copy below 3 so vanilla's own <3 / <=2 branch spawns The Axe
                            int1.Value = 2;
                            ExpansionCore.DebugInfo($"[RedChessRewards] Red Knight active -> allowed Armory Axe stock (uses {totalUses}/{TotalMaxAxeUsesWithRedKnight}).");
                        }
                        else if (totalUses >= TotalMaxAxeUsesWithRedKnight)
                        {
                            int1.Value = Math.Max(3, totalUses);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[RedChessRewards] IntCompare prefix error: {ex.Message}");
            }
        }

        /// <summary>
        /// Red Knight: intercepts `/UI OVERLAY CAM/ROOM INFO/Info Window/THE AXE - hover/axe yes / no/2 Button Spread/USE BUTTON`
        /// `State 6` when vanilla `The Axe Uses` is already >= 3 (bonus uses 4 & 5).
        /// Records the newly Axed Room Engine into `ExpansionSaveState.Current.BonusAxedRooms`, keeps vanilla
        /// `The Axe Uses == 3` and `Axed Room 1..3` untouched, and jumps cleanly to `State 2` (chop SFX + fade-in).
        /// </summary>
        private static bool SetFsmInt_OnEnter_Prefix(SetFsmInt __instance)
        {
            if (!_knightActive) return true;
            try
            {
                if (__instance == null) return true;
                var varName = __instance.variableName;
                if (varName == null || !string.Equals(varName.Value, "The Axe Uses", StringComparison.Ordinal))
                    return true;

                var state = __instance.State;
                if (state == null || !string.Equals(state.Name, "State 6", StringComparison.Ordinal))
                    return true;

                var owner = __instance.Owner;
                if (owner == null || !string.Equals(owner.name, "USE BUTTON", StringComparison.Ordinal))
                    return true;

                var persFsm = ExpansionSceneCache.GetPersistentFsm();
                int vanillaUses = persFsm?.FsmVariables?.FindFsmInt("The Axe Uses")?.Value ?? 0;
                if (vanillaUses < 3)
                    return true; // Vanilla uses 1..3 run 100% natively!

                var bonusList = ExpansionSaveState.Current.BonusAxedRooms;
                if (bonusList == null)
                {
                    bonusList = new List<string>();
                    ExpansionSaveState.Current.BonusAxedRooms = bonusList;
                }

                string engineName = __instance.Fsm?.Variables?.FindFsmString("Room Engine Name")?.Value ?? "";
                if (string.IsNullOrWhiteSpace(engineName))
                {
                    var engineGo = __instance.Fsm?.Variables?.FindFsmGameObject("Room Engine")?.Value;
                    if (engineGo != null) engineName = engineGo.name ?? "";
                }

                if (!string.IsNullOrWhiteSpace(engineName))
                {
                    bool alreadyStored = false;
                    for (int i = 0; i < bonusList.Count; i++)
                    {
                        if (string.Equals(bonusList[i], engineName, StringComparison.OrdinalIgnoreCase))
                        {
                            alreadyStored = true;
                            break;
                        }
                    }

                    if (!alreadyStored && bonusList.Count < MaxBonusAxeUses)
                    {
                        bonusList.Add(engineName.Trim());
                        ExpansionSaveState.Save();
                        ExpansionCore.DebugInfo($"[RedChessRewards] Red Knight bonus Axe use {bonusList.Count}/{MaxBonusAxeUses} saved for '{engineName}' (vanilla Axed Room 1..3 untouched).");
                    }

                    SetRoomEngineGemCostZero(engineName);
                }

                // Skip overwriting Global Persistent `The Axe Uses` and skip State 7/8/9 (`Axed Room 1..3`),
                // jumping straight to State 2 (chop SFX + fade-in -> State 12 close).
                __instance.Fsm?.SetState("State 2");
                return false;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[RedChessRewards] Red Knight SetFsmInt prefix error: {ex.Message}");
                return true;
            }
        }

        // ====================================================================
        // Red Rook (Archives), Red Knight (Bonus Axed Dawn), Red Queen (Red -> Blue 0-Gem)
        // ====================================================================

        private PlayMakerFSM GetPlanManagementFsm()
        {
            if (_cachedPlanManagementFsm != null) return _cachedPlanManagementFsm;
            var go = GameBridge.FindSceneObject("/__SYSTEM/THE DRAFT/PLAN MANAGEMENT");
            if (go != null) _cachedPlanManagementFsm = go.GetComponent<PlayMakerFSM>();
            return _cachedPlanManagementFsm;
        }

        private PlayMakerFSM GetPlanPickerFsm()
        {
            if (_cachedPlanPickerFsm != null) return _cachedPlanPickerFsm;
            var go = GameBridge.FindSceneObject("/__SYSTEM/THE DRAFT/PLAN PICKER");
            if (go != null) _cachedPlanPickerFsm = go.GetComponent<PlayMakerFSM>();
            return _cachedPlanPickerFsm;
        }

        private bool IsPlanPickerFinishedDawnSetup()
        {
            return ExpansionSceneCache.IsPlanPickerDawnSetupComplete();
        }

        private void ApplyRedRookArchivesUnlock()
        {
            var pm = GetPlanManagementFsm();
            if (pm == null) return;
            var offArchives = pm.FsmVariables?.FindFsmBool("OFF_ARCHIVES");
            if (offArchives != null)
            {
                offArchives.Value = true;
                _rookArchivesDisabledToday = true;
                ExpansionCore.DebugInfo("[RedChessRewards] Red Rook active -> set PLAN MANAGEMENT OFF_ARCHIVES = true.");
            }
        }

        private void ApplyBonusAxedRoomsAtDawn()
        {
            var bonusList = ExpansionSaveState.Current.BonusAxedRooms;
            if (bonusList == null || bonusList.Count == 0) return;

            for (int i = 0; i < bonusList.Count; i++)
            {
                string name = bonusList[i];
                if (!string.IsNullOrWhiteSpace(name))
                    SetRoomEngineGemCostZero(name);
            }
        }

        private static void SetRoomEngineGemCostZero(string engineName)
        {
            var root = ExpansionSceneCache.GetRoomEngines();
            if (root == null || string.IsNullOrWhiteSpace(engineName)) return;

            Transform tf = root.transform.Find(engineName);
            if (tf == null)
            {
                for (int i = 0; i < root.transform.childCount; i++)
                {
                    var ch = root.transform.GetChild(i);
                    if (ch != null && string.Equals(ch.name, engineName, StringComparison.OrdinalIgnoreCase))
                    {
                        tf = ch;
                        break;
                    }
                }
            }
            if (tf == null) return;

            var fsm = tf.GetComponent<PlayMakerFSM>();
            var gemCost = fsm?.FsmVariables?.FindFsmInt("GEM COST");
            if (gemCost != null && gemCost.Value != 0)
            {
                gemCost.Value = 0;
                ExpansionCore.DebugInfo($"[RedChessRewards] Applied Red Knight bonus Axe (GEM COST = 0) to '{tf.name}'.");
            }
        }

        private void SyncRedQueenStandingWaiver(string currentRoomName, bool blueprintMenuOpen)
        {
            bool shouldWaive = _queenActive
                && !blueprintMenuOpen
                && ExpandedChessManager.IsRedRoomName(currentRoomName);

            if (shouldWaive)
            {
                if (!_queenStandingWaiverActive)
                {
                    _queenStandingWaiverActive = true;
                    WaiveAllBlueRoomGemCosts(currentRoomName);
                }
            }
            else if (_queenStandingWaiverActive)
            {
                _queenStandingWaiverActive = false;
                RestoreRedQueenWaivedGemCosts();
            }
        }

        private void WaiveAllBlueRoomGemCosts(string sourceRedRoom)
        {
            var root = ExpansionSceneCache.GetRoomEngines();
            if (root == null) return;

            bool throneAscended = BlueMarigoldController.HasAscendedThrone();
            int waivedCount = 0;

            for (int i = 0; i < root.transform.childCount; i++)
            {
                var ch = root.transform.GetChild(i);
                if (ch == null) continue;

                var fsm = ch.GetComponent<PlayMakerFSM>();
                if (fsm == null || fsm.FsmVariables == null) continue;

                var gemCost = fsm.FsmVariables.FindFsmInt("GEM COST");
                if (gemCost == null || gemCost.Value <= 0) continue;

                // Never temporarily waive (and later restore!) a room permanently Axed to 0 Gems
                if (ExpansionSceneCache.IsRoomEngineAxed(ch.name)) continue;

                if (!IsBlueRoomEngine(ch.name, fsm, throneAscended)) continue;

                bool alreadyTracked = false;
                for (int k = 0; k < _queenTempWaivedCosts.Count; k++)
                {
                    if (_queenTempWaivedCosts[k].GemVar == gemCost)
                    {
                        alreadyTracked = true;
                        break;
                    }
                }
                if (alreadyTracked) continue;

                _queenTempWaivedCosts.Add((ch.name, gemCost, gemCost.Value));
                gemCost.Value = 0;
                waivedCount++;
            }

            if (waivedCount > 0)
                ExpansionCore.DebugInfo($"[RedChessRewards] Red Queen waived GEM COST -> 0 on {waivedCount} Blue Room(s) while in Red Room '{sourceRedRoom}'.");
        }

        private void RestoreRedQueenWaivedGemCosts()
        {
            if (_queenTempWaivedCosts.Count == 0) return;

            int restored = 0;
            for (int i = 0; i < _queenTempWaivedCosts.Count; i++)
            {
                var (engineName, gemVar, orig) = _queenTempWaivedCosts[i];
                if (gemVar != null && gemVar.Value == 0 && !ExpansionSceneCache.IsRoomEngineAxed(engineName))
                {
                    gemVar.Value = orig;
                    restored++;
                }
            }
            _queenTempWaivedCosts.Clear();
            ExpansionCore.DebugInfo($"[RedChessRewards] Red Queen restored GEM COST on {restored} Blue Room(s).");
        }

        private static bool IsBlueRoomEngine(string engineName, PlayMakerFSM fsm, bool throneAscended)
        {
            if (string.Equals(engineName, "THRONE ROOM", StringComparison.OrdinalIgnoreCase))
                return throneAscended;

            string roomName = fsm.FsmVariables.FindFsmString("ROOM NAME")?.Value ?? engineName;
            if (ExpandedChessManager.IsBlueRoomName(roomName) || ExpandedChessManager.IsBlueRoomName(engineName))
                return true;

            string typeStr = fsm.FsmVariables.FindFsmString("TYPE")?.Value ?? "";
            if (!string.IsNullOrEmpty(typeStr))
            {
                if (typeStr.IndexOf("Blueprint", StringComparison.OrdinalIgnoreCase) >= 0
                    || typeStr.IndexOf("#0093ec", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
                return false;
            }

            return CanonicalBlueRooms.Contains(roomName) || CanonicalBlueRooms.Contains(engineName);
        }

        // ====================================================================
        // Red King — Mandate of the Realms
        // ====================================================================

        private void PollForThroneDraftMandate(GridManager gm)
        {
            var list = gm.InstantiatedRoomList;
            if (list == null) return;
            int count = list.Count;

            // Capture baseline room count after dawn setup (so Corarica Permafrost-restored rooms
            // standing at dawn before any room is drafted do not falsely trigger "drafting" Mandate).
            if (!_dawnRoomCountBaselineCaptured)
            {
                if (!SigilManager.SlotsLockedForToday)
                {
                    _lastInstantiatedRoomCount = count;
                    return;
                }
                _dawnRoomCountBaselineCaptured = true;
                if (_lastInstantiatedRoomCount < 0)
                    _lastInstantiatedRoomCount = Math.Max(0, count - 1);
            }

            if (count <= _lastInstantiatedRoomCount) return;

            for (int i = _lastInstantiatedRoomCount; i < count; i++)
            {
                var r = list[i];
                if (r == null) continue;
                string nm = r.name ?? "";
                if (nm.IndexOf("Throne", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    _lastInstantiatedRoomCount = count;
                    TriggerMandateOfTheRealms();
                    return;
                }
            }

            _lastInstantiatedRoomCount = count;
        }

        private void TriggerMandateOfTheRealms()
        {
            if (_mandateTriggeredToday) return;
            _mandateTriggeredToday = true;

            bool throneCommissioned = BaronCrestCommission.WasThroneCommissionedToday;

            CoraricaPermafrost.GrantMandateBonusUseToday();
            FennAriesEvidenceFolder.GrantMandateBonusUseToday();
            NuanceParaglider.GrantMandateBonusUseToday();
            if (!throneCommissioned)
                BaronCrestCommission.GrantMandateBonusUseToday();

            // Subtle, wordless regal audio cue (no text banner spam)
            ExpansionAudioService.PlayOneShot2D("Flames of Blue 3", 0.42f, 1.0f, MixerBus.Gameplay);

            ExpansionCore.DebugInfo(
                $"[RedChessRewards] MANDATE OF THE REALMS triggered upon drafting the Throne Room! " +
                $"+1 daily use granted to Permafrost Charter, Evidence Folder, Paraglider" +
                (throneCommissioned
                    ? " (Baron's Commission excluded because the Throne Room was commissioned)."
                    : ", and Baron's Commission."));
        }

#if DEBUG
        public static string DebugStatus()
        {
            int bonusAxed = ExpansionSaveState.Current.BonusAxedRooms?.Count ?? 0;
            return $"Pawn={_pawnActive} Knight={_knightActive}(bonusAxed={bonusAxed}/2) Bishop={_bishopActive} " +
                   $"Rook={_rookActive}(offArch={_instance?._rookArchivesDisabledToday}) Queen={_queenActive}(waived={_instance?._queenTempWaivedCosts.Count}, inRed={_instance?._queenStandingWaiverActive}) " +
                   $"King={_kingActive}(mandate={_instance?._mandateTriggeredToday}, throneComm={BaronCrestCommission.WasThroneCommissionedToday}) | " +
                   $"Uses: Permafrost={CoraricaPermafrost.UsesRemainingToday}, Folder={FennAriesEvidenceFolder.UsesRemainingToday}, " +
                   $"Paraglider={NuanceParaglider.UsesRemainingToday}, Commission={BaronCrestCommission.UsesRemainingToday}";
        }

        /// <summary>
        /// Non-destructive live E2E smoke test: exercises Red Rook, Red Queen, Red King 5/5 gate,
        /// and Mandate of the Realms in memory (without saving to disk), then reports results.
        /// </summary>
        public static string DebugRunLiveVerification()
        {
            if (_instance == null) return "ERR: no instance";

            var savedShattered = new List<string>(ExpansionSaveState.Current.ShatteredRedChessPieces);
            var sb = new System.Text.StringBuilder();
            try
            {
                // 1. Verify Red King locked at 4/5 and unlocked at 5/5
                ExpansionSaveState.Current.ShatteredRedChessPieces.Clear();
                ExpansionSaveState.Current.ShatteredRedChessPieces.Add(ExpandedChessManager.TrialRedPawn);
                ExpansionSaveState.Current.ShatteredRedChessPieces.Add(ExpandedChessManager.TrialRedKnight);
                ExpansionSaveState.Current.ShatteredRedChessPieces.Add(ExpandedChessManager.TrialRedBishop);
                ExpansionSaveState.Current.ShatteredRedChessPieces.Add(ExpandedChessManager.TrialRedRook);
                bool gateAt4 = !ExpandedChessManager.AreAllFiveMinorRedPiecesShattered();

                ExpansionSaveState.Current.ShatteredRedChessPieces.Add(ExpandedChessManager.TrialRedQueen);
                bool gateAt5 = ExpandedChessManager.AreAllFiveMinorRedPiecesShattered();
                sb.Append($"Gate(4/5 locked={gateAt4}, 5/5 open={gateAt5}); ");

                // 2. Verify Red Rook sets OFF_ARCHIVES = true
                OnRedPieceShattered(ExpandedChessManager.TrialRedRook);
                bool offArch = _instance.GetPlanManagementFsm()?.FsmVariables?.FindFsmBool("OFF_ARCHIVES")?.Value ?? false;
                sb.Append($"RedRook(OFF_ARCHIVES={offArch}); ");

                // 3. Verify Red Queen waives Blue Room GEM COST while in a Red Room (Chapel, Aquarium)
                //    and restores exact original costs upon leaving or opening Blueprint menu, while leaving non-Blue (Cloister) untouched.
                int vaultBefore = ReadEngineGemCost("VAULT");
                int ballBefore = ReadEngineGemCost("BALLROOM");
                int obsBefore = ReadEngineGemCost("OBSERVATORY");
                int aqBefore = ReadEngineGemCost("AQUARIUM");
                int cloisterBefore = ReadEngineGemCost("CLOISTER");
                OnRedPieceShattered(ExpandedChessManager.TrialRedQueen);
                _instance.SyncRedQueenStandingWaiver("Chapel(Clone)", blueprintMenuOpen: false);
                int vaultInRed = ReadEngineGemCost("VAULT");
                int ballInRed = ReadEngineGemCost("BALLROOM");
                int obsInRed = ReadEngineGemCost("OBSERVATORY");
                int aqInRed = ReadEngineGemCost("AQUARIUM");
                int cloisterInRed = ReadEngineGemCost("CLOISTER");
                _instance.SyncRedQueenStandingWaiver("Chapel(Clone)", blueprintMenuOpen: true);
                int vaultBpOpen = ReadEngineGemCost("VAULT");
                _instance.SyncRedQueenStandingWaiver("Aquarium(Clone)", blueprintMenuOpen: false);
                int ballInAq = ReadEngineGemCost("BALLROOM");
                _instance.SyncRedQueenStandingWaiver("Entrance Hall", blueprintMenuOpen: false);
                int vaultRestored = ReadEngineGemCost("VAULT");
                int ballRestored = ReadEngineGemCost("BALLROOM");
                sb.Append($"RedQueen(Chapel: VAULT {vaultBefore}->{vaultInRed}->{vaultRestored}, BALL {ballBefore}->{ballInRed}->{ballRestored}, OBS {obsBefore}->{obsInRed}, AQ {aqBefore}->{aqInRed}, CLOISTER {cloisterBefore}->{cloisterInRed}; BpOpen={vaultBpOpen}; InAq: BALL={ballInAq}); ");

                // 4. Verify Mandate of the Realms (+1 Permafrost/Folder/Paraglider/Commission, Mora-Jai untouched)
                ExpansionSaveState.Current.ShatteredRedChessPieces.Add(ExpandedChessManager.TrialRedKing);
                RefreshFlagsFromSave();
                int p0 = CoraricaPermafrost.UsesRemainingToday;
                int f0 = FennAriesEvidenceFolder.UsesRemainingToday;
                int g0 = NuanceParaglider.UsesRemainingToday;
                int c0 = BaronCrestCommission.UsesRemainingToday;
                _instance._mandateTriggeredToday = false;
                _instance.TriggerMandateOfTheRealms();
                sb.Append($"Mandate(Permafrost {p0}->{CoraricaPermafrost.UsesRemainingToday}, Folder {f0}->{FennAriesEvidenceFolder.UsesRemainingToday}, Paraglider {g0}->{NuanceParaglider.UsesRemainingToday}, Commission {c0}->{BaronCrestCommission.UsesRemainingToday})");
            }
            finally
            {
                // Restore original save list cleanly in memory (never writes test data to disk!)
                _instance._queenStandingWaiverActive = false;
                _instance.RestoreRedQueenWaivedGemCosts();
                ExpansionSaveState.Current.ShatteredRedChessPieces.Clear();
                ExpansionSaveState.Current.ShatteredRedChessPieces.AddRange(savedShattered);
                RefreshFlagsFromSave();
            }

            return sb.ToString();
        }

        private static int ReadEngineGemCost(string engineName)
        {
            var root = ExpansionSceneCache.GetRoomEngines();
            var tf = root != null ? root.transform.Find(engineName) : null;
            return tf?.GetComponent<PlayMakerFSM>()?.FsmVariables?.FindFsmInt("GEM COST")?.Value ?? -1;
        }
#endif
    }
}
