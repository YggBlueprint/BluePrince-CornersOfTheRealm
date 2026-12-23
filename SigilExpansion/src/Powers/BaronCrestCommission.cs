using System;
using System.Collections.Generic;
using BluePrinceRooms;
using HarmonyLib;
using Il2Cpp;
using UnityEngine;

namespace BluePrinceExpansion.Powers
{
    /// <summary>
    /// Crest of Mount Holly Permanent Power — The Baron's Commission (1x/Day, Priority 41).
    ///
    /// - Active permanently once `ExpansionSaveState.Current.MountHollyCrestForged == true`
    ///   (zero steady-state per-frame overhead when unforged or already spent today).
    /// - While drafting (Manor or Outer Room), displays a crisp cobalt Crest icon (`COMMISSION / Baron's Seal`)
    ///   in the right-hand `DRAFTING ABILITY ICONS` stack directly beneath any active vanilla abilities
    ///   (and beneath Fenn Aries `EXHIBIT` if both are active simultaneously).
    /// - Clicking opens the native cloned Mount Holly Directory (`BaronDirectoryUi`) preserving the exact
    ///   vanilla Room Directory sidebar labels (`ROOMS 001-012` .. `OUTER ROOMS`) and canonical room slots
    ///   (e.g., Treasure Trove in `FOUND FLOORPLANS`, The Armory in `SHOPS`, etc.).
    /// - Non-draftable rooms (fixed rooms, already drafted/offered/locked rooms, edge-only rooms on interior
    ///   tiles, Garage outside West Wing A4..A8 North/West, Secret Garden outside West/East Wing A3..A8 &amp; E3..E8,
    ///   Conservatory outside corners, Outer Rooms inside the Manor, etc.) remain in their canonical slots greyed
    ///   out and cannot be selected.
    /// - T-shape (3-door) rooms are explicitly permitted in the 4 outer corners (`A1, E1, A9, E9`), trusting
    ///   the base game's `CHECK DOORS` logic to place door blockers on the off-edge threshold.
    /// - Selecting an eligible room stamps it onto the drafting desk (Slot 3, or Slot 2 if Fenn Aries already
    ///   exhibited into Slot 3 this draft) and ONLY consumes today's 1x charge once drafted.
    /// </summary>
    public sealed class BaronCrestCommission : IExpansionModule
    {
        public string Name => "Baron's Commission";
        public int Priority => 41; // Immediately after FennAriesEvidenceFolder (40)

        private const int DraftIconSlotIndex = 3;

        [Flags]
        private enum DeckPosFlags
        {
            None            = 0,
            Center          = 1 << 0,
            Front           = 1 << 1,
            Corner          = 1 << 2,
            NorthPierce     = 1 << 3,
            SouthPierce     = 1 << 4,
            EdgeCreepWest   = 1 << 5,
            EdgeCreepEast   = 1 << 6,
            EdgeCreepAny    = 1 << 7,
            EdgeAdvanceWest = 1 << 8,
            EdgeAdvanceEast = 1 << 9,
            EdgeRetreatWest = 1 << 10,
            EdgeRetreatEast = 1 << 11,
            EdgePierceWest  = 1 << 12,
            EdgePierceEast  = 1 << 13,
            EdgePierceAny   = 1 << 14,
        }

        private readonly BaronDirectoryUi _directoryUi = new BaronDirectoryUi();

        // Exact 30 vanilla positional decks (intentionally EXCLUDES LIBRARY LIST* so locked/unfound
        // rooms never leak and edge/corner positional metadata stays 100% accurate).
        private static readonly (string Name, DeckPosFlags Flag)[] PositionalManorDecks =
        {
            ("CENTER - Tier 1",             DeckPosFlags.Center),
            ("CENTER - Tier 1 G",           DeckPosFlags.Center),
            ("CENTER - Tier 2",             DeckPosFlags.Center),
            ("CENTER - Tier 2 G",           DeckPosFlags.Center),
            ("CENTER - Tier 3",             DeckPosFlags.Center),
            ("CENTER - Tier 3 G",           DeckPosFlags.Center),
            ("FRONT - Tier 1",              DeckPosFlags.Front),
            ("FRONT - Tier 1 G",            DeckPosFlags.Front),
            ("FRONTBACK - RARE",            DeckPosFlags.Front),
            ("FRONTBACK G - RARE",          DeckPosFlags.Front),
            ("CORNER - Tier 1",             DeckPosFlags.Corner),
            ("CORNER - Tier 1 G",           DeckPosFlags.Corner),
            ("CORNER - RARE",               DeckPosFlags.Corner),
            ("CORNER - RARE G",             DeckPosFlags.Corner),
            ("NORTH PIERCE",                DeckPosFlags.NorthPierce),
            ("NORTH PIERCE G",              DeckPosFlags.NorthPierce),
            ("SOUTH PIERCE",                DeckPosFlags.SouthPierce),
            ("EDGECREEP WEST",              DeckPosFlags.EdgeCreepWest),
            ("EDGECREEP EAST",              DeckPosFlags.EdgeCreepEast),
            ("EDGECREEP - RARE",            DeckPosFlags.EdgeCreepAny),
            ("EDGECREEP - RARE G",          DeckPosFlags.EdgeCreepAny),
            ("EDGE ADVANCE WESTWING - G",   DeckPosFlags.EdgeAdvanceWest),
            ("EDGE ADVANCE EASTWING - G",   DeckPosFlags.EdgeAdvanceEast),
            ("EDGE RETREAT WESTWING -  G",  DeckPosFlags.EdgeRetreatWest),
            ("EDGE RETREAT EASTTWING -  G", DeckPosFlags.EdgeRetreatEast),
            ("EDGEPIERCE WEST",             DeckPosFlags.EdgePierceWest),
            ("EDGEPIERCE EAST",             DeckPosFlags.EdgePierceEast),
            ("EDGEPIERCE G",                DeckPosFlags.EdgePierceAny),
            ("EDGEPIERCE - RARE",           DeckPosFlags.EdgePierceAny),
            ("EDGEPIERCE - RARE G",         DeckPosFlags.EdgePierceAny),
        };

        // Canonical fallback for /__SYSTEM/The Room Engines `Directory` ArrayList (indices 1..110)
        private static readonly string[] CanonicalDirectoryNames =
        {
            "Slot Zero",
            // PANEL 1: ROOMS 001-012 (1..12)
            "THE FOUNDATION", "ENTRANCE HALL", "SPARE ROOM", "ROTUNDA", "PARLOR", "BILLIARD ROOM",
            "GALLERY", "ROOM 8", "CLOSET", "WALK-IN CLOSET", "ATTIC", "STOREROOM",
            // PANEL 2: ROOMS 013-024 (13..24)
            "NOOK", "GARAGE", "MUSIC ROOM", "LOCKER ROOM", "DEN", "WINE CELLAR",
            "TROPHY ROOM", "BALLROOM", "PANTRY", "RUMPUS ROOM", "VAULT", "OFFICE",
            // PANEL 3: ROOMS 025-036 (25..36)
            "DRAWING ROOM", "STUDY", "LIBRARY", "CHAMBER OF MIRRORS", "THE POOL", "DRAFTING STUDIO",
            "UTILITY CLOSET", "BOILER ROOM", "PUMP ROOM", "SECURITY", "WORKSHOP", "LABORATORY",
            // PANEL 4: ROOMS 037-046 (37..46)
            "SAUNA", "COAT CHECK", "MAIL ROOM", "FREEZER", "DINING ROOM", "OBSERVATORY",
            "CONFERENCE ROOM", "AQUARIUM", "ANTECHAMBER", "ROOM 46",
            // PANEL 5: BEDROOMS (47..54)
            "BEDROOM", "BOUDOIR", "GUEST BEDROOM", "NURSERY", "SERVANT'S QUARTERS", "BUNK ROOM",
            "HER LADYSHIP'S CHAMBER", "MASTER BEDROOM",
            // PANEL 6: HALLWAYS (55..62)
            "HALLWAY", "WEST WING HALL", "EAST WING HALL", "CORRIDOR", "PASSAGEWAY", "SECRET PASSAGE",
            "FOYER", "GREAT HALL",
            // PANEL 7: GREEN ROOMS (63..70)
            "TERRACE", "PATIO", "COURTYARD", "CLOISTER", "VERANDA", "GREENHOUSE",
            "MORNING ROOM", "SECRET GARDEN",
            // PANEL 8: SHOPS (71..78)
            "COMMISSARY", "KITCHEN", "LOCKSMITH", "SHOWROOM", "LAUNDRY ROOM", "BOOKSHOP",
            "THE ARMORY", "GIFT SHOP",
            // PANEL 9: RED ROOMS (79..86)
            "LAVATORY", "CHAPEL", "MAID'S CHAMBER", "ARCHIVES", "GYMNASIUM", "DARKROOM",
            "WEIGHT ROOM", "FURNACE",
            // PANEL 10: STUDIO ADDITIONS (87..94)
            "DOVECOTE", "THE KENNEL", "CLOCK TOWER", "CLASSROOM", "SOLARIUM", "DORMITORY",
            "VESTIBULE", "CASINO",
            // PANEL 11: FOUND FLOORPLANS (95..102)
            "PLANETARIUM", "MECHANARIUM", "TREASURE TROVE", "THRONE ROOM", "LOST & FOUND", "CONSERVATORY",
            "TUNNEL", "CLOSED EXHIBIT",
            // PANEL 12: OUTER ROOMS (103..110)
            "TOOLSHED", "BOMB SHELTER", "SCHOOLHOUSE", "SHRINE", "ROOT CELLAR", "HOVEL",
            "TRADING POST", "TOMB",
        };

        // Exact vanilla PAUSE/DIRECTORY order + PLAN PICKER unlock bool names for PANEL 10 (STUDIO ADDITIONS)
        private static readonly (string RoomName, string PickerBool)[] StudioAdditionDefs =
        {
            ("DOVECOTE",    "Dovecote Added"),
            ("THE KENNEL",  "The Kennel Added"),
            ("CLOCK TOWER", "Clock Tower Added"),
            ("CLASSROOM",   "Classroom Added"),
            ("SOLARIUM",    "Solarium Added"),
            ("DORMITORY",   "Dormitory Added"),
            ("VESTIBULE",   "Vestibule Added"),
            ("CASINO",      "Casino Added"),
        };

        // Exact vanilla PAUSE/DIRECTORY FSM order + PLAN PICKER unlock bool names for PANEL 11 (FOUND FLOORPLANS)
        private static readonly (string RoomName, string PickerBool)[] FoundFloorplanDefs =
        {
            ("PLANETARIUM",    "Planerarium Added"), // Vanilla typo in PLAN PICKER
            ("MECHANARIUM",    "Mechanarium Added"),
            ("TREASURE TROVE", "Treasure Trove Added"),
            ("THRONE ROOM",    "Throne Room Added"),
            ("TUNNEL",         "Tunnel Added"),
            ("CONSERVATORY",   "Conservatory Added"),
            ("LOST & FOUND",   "Lost&Found Added"),  // Vanilla no-space name in PLAN PICKER
            ("CLOSED EXHIBIT", "Closed Exhibit Added"),
        };

        private static readonly HashSet<string> ExcludedFixedEngines = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ENTRANCE HALL",
            "ANTECHAMBER",
            "ROOM 46",
            "ORINDIAN_CASTLE_ONLY",
            "DESCENT VESTIBULE",
            "GUARDHOUSE",
            "AUDIENCE HALL",
            "EFFIGY CHAMBER",
        };

        // Expansion rooms surfaced in Panel 13 ("CORNERS OF THE REALM") once drafted at least once.
        // All 10 non-finale rooms are draftable in the Manor; EFFIGY CHAMBER stays greyed out (fixed B2 finale),
        // leaving room for THE EPILOGUE as the final slot (max 12 cards in the 4x3 grid).
        private static readonly string[] ExpansionDirectoryRooms =
        {
            "OASIS",
            "INTERROGATION ROOM",
            "ORINDIAN VESTIBULE",
            "THE CELLS",
            "THE OUBLIETTE",
            "TORCH GALLERY",
            "ROYAL CRYPT",
            "SUNKEN AQUEDUCT",
            "KING'S CHAMBER",
            "SOLITARY CONFINEMENT",
            "EFFIGY CHAMBER",
        };

        private static BaronCrestCommission _instance;

        private int _usesRemainingToday = 1;
        private bool _throneCommissionedToday;
        private bool _draftUiActive;
        private bool _redrawHidden;
        private float _nextPollTime;

        // Deferred DRAFT PLAN 1..3 collider restore so clicks inside the Directory never fall through
        private bool _awaitingDraftColliderRestore;
        private bool _waitForMouseReleaseToRestoreColliders;
        private int _restoreDraftCollidersAfterFrame = -1;
        private float _restoreDraftCollidersAfterTime = -1f;

        // Pending stamped room in current draft (refunded if player drafts another slot or rerolls)
        private bool _commissionedInCurrentDraft;
        private bool _commissionedIsEpilogue;
        private int _commissionedSlot = 3;
        private GameObject _commissionedEngine;
        private string _commissionedRoomName = "";
        private bool _commissionedStandalone;
        private bool _commissionedPrevPoolRemoval;
        private int _lastDraftTargetCol = -1;
        private int _lastDraftTargetRank = -1;
        private int _lastDraftCardinalSteps;

        // Per-day cached scene references (O(depth) under /__SYSTEM and /Global Persitent Manager, zero FindObjectsOfTypeAll!)
        private Transform _planPickerRoot;
        private PlayMakerFSM _planPickerFsm;
        private PlayMakerFSM _planManagementFsm;
        private Transform _roomEnginesRoot;
        private PlayMakerArrayListProxy _directoryNamesProxy;
        private PlayMakerArrayListProxy _outerRoomsProxy;
        private PlayMakerHashTableProxy _roomRecordsProxy;
        private readonly List<(PlayMakerArrayListProxy Proxy, DeckPosFlags Flag)> _manorDeckProxies =
            new List<(PlayMakerArrayListProxy, DeckPosFlags)>(32);
        private bool _pickerCachedForDay;
        private float _nextPickerRetryAt;

        // Reusable scratch containers (zero per-frame allocs)
        private readonly HashSet<IntPtr> _offeredPtrsScratch = new HashSet<IntPtr>();
        private readonly Dictionary<IntPtr, DeckPosFlags> _activeManorFlagsScratch = new Dictionary<IntPtr, DeckPosFlags>(160);
        private readonly HashSet<IntPtr> _activeOuterPtrsScratch = new HashSet<IntPtr>();
        private readonly BaronDirectoryPageSpec[] _pageSpecs = new BaronDirectoryPageSpec[BaronDirectoryUi.PanelCount];
        private int _lastBuiltDraftableCount;

        public static bool IsUsedToday => _instance != null && _instance._usesRemainingToday <= 0;
        public static int UsesRemainingToday => _instance != null ? Math.Max(0, _instance._usesRemainingToday) : 0;
        public static bool WasThroneCommissionedToday =>
            _instance != null && (
                _instance._throneCommissionedToday
                || (_instance._commissionedInCurrentDraft && (
                    _instance._commissionedRoomName.IndexOf("THRONE", StringComparison.OrdinalIgnoreCase) >= 0
                    || (_instance._commissionedEngine != null && (_instance._commissionedEngine.name ?? "").IndexOf("THRONE", StringComparison.OrdinalIgnoreCase) >= 0))));

        public static void GrantMandateBonusUseToday()
        {
            if (_instance == null) return;
            _instance._usesRemainingToday++;
            ExpansionCore.DebugInfo($"[BaronCrestCommission] Mandate of the Realms -> +1 commission use ({_instance._usesRemainingToday} remaining today).");
        }

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
            for (int i = 0; i < BaronDirectoryUi.PanelCount; i++)
                _pageSpecs[i] = new BaronDirectoryPageSpec();
            RoomLogicApi.RoomPlaced += OnCustomRoomPlaced;
        }

        private static void OnCustomRoomPlaced(RoomContext ctx)
        {
            if (BluePrinceFramework.Persistence.QuickSaveRuntimeGate.IsQuickLoadActive) return;
            if (ctx?.Room?.Package == null) return;
            string eng = ctx.Room.Package.EngineName;
            if (!string.IsNullOrWhiteSpace(eng))
                ExpansionSaveState.RecordDraftedExpansionRoom(eng);
        }

        internal static void CaptureQuickSave(QuickSave.PowersQuickSaveData dst)
        {
            if (dst == null || _instance == null) return;
            dst.BaronCommissionUsesRemaining = _instance._usesRemainingToday;
            dst.BaronThroneCommissionedToday = _instance._throneCommissionedToday;
        }

        internal static void RestoreQuickSave(QuickSave.PowersQuickSaveData src)
        {
            if (src == null || _instance == null) return;
            _instance._usesRemainingToday = Math.Max(0, src.BaronCommissionUsesRemaining);
            _instance._throneCommissionedToday = src.BaronThroneCommissionedToday;
            _instance._commissionedInCurrentDraft = false;
            _instance._commissionedIsEpilogue = false;
            _instance._commissionedEngine = null;
            _instance._commissionedRoomName = "";
        }

        internal static void NotifyEpilogueDrafted()
        {
            if (_instance == null) return;
            if (_instance._commissionedInCurrentDraft && _instance._commissionedIsEpilogue)
            {
                _instance._usesRemainingToday = Math.Max(0, _instance._usesRemainingToday - 1);
                _instance._commissionedInCurrentDraft = false;
                _instance._commissionedIsEpilogue = false;
                _instance._commissionedEngine = null;
                _instance._commissionedRoomName = "";
                ExpansionCore.DebugInfo($"[BaronCrestCommission] Confirmed 'THE EPILOGUE' drafted via Baron's Commission ({_instance._usesRemainingToday} remaining today).");
            }
        }

        public void OnNewDay(int day)
        {
            _directoryUi.ResetForNewDay();
            RestoreDraftCollidersNow();

            _usesRemainingToday = 1;
            _throneCommissionedToday = false;
            _draftUiActive = false;
            _redrawHidden = false;
            _commissionedInCurrentDraft = false;
            _commissionedIsEpilogue = false;
            _commissionedEngine = null;
            _commissionedRoomName = "";
            _commissionedStandalone = false;
            _commissionedPrevPoolRemoval = false;
            _commissionedSlot = 3;

            _planPickerRoot = null;
            _planPickerFsm = null;
            _planManagementFsm = null;
            _roomEnginesRoot = null;
            _directoryNamesProxy = null;
            _outerRoomsProxy = null;
            _roomRecordsProxy = null;
            _manorDeckProxies.Clear();
            _pickerCachedForDay = false;
            _nextPickerRetryAt = 0f;
            _nextPollTime = Time.unscaledTime + 0.17f;

            NativeBlueprintUi.HideDraftIcon(DraftIconSlotIndex);
        }

        public void OnUpdate()
        {
            if (GridManager.Instance == null) return;

            if (_awaitingDraftColliderRestore)
                TickDeferredDraftColliderRestore();

            if (_directoryUi.IsOpen)
            {
                if (!FennAriesEvidenceFolder.IsVanillaDraftActive())
                {
                    _directoryUi.Close(invokeCallback: true);
                }
                else
                {
                    _directoryUi.Tick();
                }
                return;
            }

            if (!ExpansionSaveState.Current.MountHollyCrestForged || SigilManager.AreMementosDisabledToday)
            {
                if (_draftUiActive)
                {
                    _draftUiActive = false;
                    NativeBlueprintUi.HideDraftIcon(DraftIconSlotIndex);
                }
                return;
            }

            if (_usesRemainingToday <= 0 && !_commissionedInCurrentDraft)
            {
                if (_draftUiActive)
                {
                    _draftUiActive = false;
                    NativeBlueprintUi.HideDraftIcon(DraftIconSlotIndex);
                }
                return;
            }

            // Match vanilla Ivory Dice / redraw UI pattern with zero frame lag: hide Baron's Seal
            // immediately while any re-draft animation is running, and force an instant refresh the
            // frame the re-draft & dice animations finish (without falsely ending the draft session).
            if (_draftUiActive)
            {
                if (FennAriesEvidenceFolder.IsDraftRedrawAnimating())
                {
                    if (!_redrawHidden)
                    {
                        _redrawHidden = true;
                        NativeBlueprintUi.HideDraftIcon(DraftIconSlotIndex);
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

            try
            {
                bool nowDraftActive = FennAriesEvidenceFolder.IsVanillaDraftActive();
                bool redrawAnimating = nowDraftActive && FennAriesEvidenceFolder.IsDraftRedrawAnimating();
                bool canShowDraftUi = nowDraftActive && !redrawAnimating && !NativeBlueprintUi.HasActiveModal;
                if (redrawAnimating) _redrawHidden = true;

                if (canShowDraftUi)
                {
                    if (_commissionedInCurrentDraft && WasCommissionedSlotOverwrittenByReroll())
                    {
                        CancelActiveCommission("rerolled mid-draft");
                    }

                    if (!_commissionedInCurrentDraft && _usesRemainingToday > 0)
                    {
                        ShowCommissionRightColumnIcon();
                    }
                    else
                    {
                        NativeBlueprintUi.HideDraftIcon(DraftIconSlotIndex);
                    }
                }
                else if (_draftUiActive && !nowDraftActive)
                {
                    NativeBlueprintUi.HideDraftIcon(DraftIconSlotIndex);

                    if (_commissionedInCurrentDraft)
                    {
                        if (FennAriesEvidenceFolder.WasCommissionedRoomDrafted(_commissionedSlot, _commissionedEngine, _commissionedStandalone))
                        {
                            string engNm = _commissionedEngine != null ? (_commissionedEngine.name ?? "") : "";
                            if (_commissionedRoomName.IndexOf("THRONE", StringComparison.OrdinalIgnoreCase) >= 0
                                || engNm.IndexOf("THRONE", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                _throneCommissionedToday = true;
                            }
                            _usesRemainingToday = Math.Max(0, _usesRemainingToday - 1);
                            _commissionedInCurrentDraft = false;
                            ExpansionCore.DebugInfo($"[BaronCrestCommission] Confirmed '{_commissionedRoomName}' drafted via Baron's Commission ({_usesRemainingToday} remaining today).");
                            _commissionedEngine = null;
                            _commissionedRoomName = "";
                        }
                        else
                        {
                            CancelActiveCommission("another floorplan was drafted");
                        }
                    }
                }
                else if (!canShowDraftUi)
                {
                    NativeBlueprintUi.HideDraftIcon(DraftIconSlotIndex);
                }

                _draftUiActive = nowDraftActive;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[BaronCrestCommission] OnUpdate error: {ex.Message}");
            }
        }


        private void ShowCommissionRightColumnIcon()
        {
            var crestTex = NativeBlueprintUi.LoadEmbeddedPermanentUnlockPng("mount_holly_crest_icon.png");
            if (crestTex == null) return;

            int extraOffset = FennAriesEvidenceFolder.IsFennExhibitButtonCurrentlyShown ? 1 : 0;
            if (!FennAriesEvidenceFolder.TryComputeRightColumnAbilityPos(extraOffset, out Vector2 screenPos))
                return;

            NativeBlueprintUi.SetDraftIcon(
                slotIndex: DraftIconSlotIndex,
                screenPosPx: screenPos,
                sealedState: true,
                hoverTitle: "The Baron's Commission",
                hoverSub: "Select any eligible floorplan from the Directory.",
                onClick: OpenCommissionDirectory,
                enabled: true,
                caption: "Baron's Seal",
                peekingCardTexture: null,
                labelHeader: "COMMISSION",
                suppressColliderOnHover: null,
                customIconTexture: crestTex,
                customIconTint: new Color(0.55f, 0.85f, 1.0f, 1.0f));
        }

        private void OpenCommissionDirectory()
        {
            if (_usesRemainingToday <= 0 || _commissionedInCurrentDraft || _directoryUi.IsOpen) return;
            if (!FennAriesEvidenceFolder.IsVanillaDraftActive()) return;
            if (FennAriesEvidenceFolder.IsDraftRedrawAnimating()) return;

            try
            {
                EnsurePickerReferences();
                FennAriesEvidenceFolder.RefreshNeighborSnapshotForCommission();

                bool hasLoc = FennAriesEvidenceFolder.TryGetCurrentDraftLocation(
                    out bool standalone,
                    out int targetCol,
                    out int targetRank,
                    out int cardinalSteps);

                if (!hasLoc)
                    standalone = FennAriesEvidenceFolder.IsCurrentDraftStandaloneStatic();

                _lastDraftTargetCol = targetCol;
                _lastDraftTargetRank = targetRank;
                _lastDraftCardinalSteps = cardinalSteps;

                BuildCanonicalDirectoryPages(standalone, targetCol, targetRank, cardinalSteps);

                _awaitingDraftColliderRestore = false;
                NativeBlueprintUi.HideAllDraftIcons();
                FennAriesEvidenceFolder.SetDraftPlanCollidersEnabled(false);

                int initialPage = standalone ? 11 : 0; // OUTER ROOMS for standalone drafts, ROOMS 001-012 for Manor
                if (!_directoryUi.Open(
                    pages: _pageSpecs,
                    initialPageIndex: initialPage,
                    onSelect: OnDirectoryRoomSelected,
                    onClose: OnDirectoryClosed))
                {
                    ArmDeferredDraftColliderRestore();
                    return;
                }
            }
            catch (Exception ex)
            {
                ArmDeferredDraftColliderRestore();
                ExpansionCore.Log.Error($"[BaronCrestCommission] OpenCommissionDirectory error: {ex}");
            }
        }

        private void OnDirectoryClosed()
        {
            ArmDeferredDraftColliderRestore();
        }

        private void ArmDeferredDraftColliderRestore()
        {
            FennAriesEvidenceFolder.SetDraftPlanCollidersEnabled(false);
            _awaitingDraftColliderRestore = true;
            _waitForMouseReleaseToRestoreColliders = true;
            _restoreDraftCollidersAfterFrame = Time.frameCount + 4;
            _restoreDraftCollidersAfterTime = Time.unscaledTime + 0.16f;
        }

        private void TickDeferredDraftColliderRestore()
        {
            if (!_awaitingDraftColliderRestore || _directoryUi.IsOpen) return;

            if (_waitForMouseReleaseToRestoreColliders)
            {
                if (Input.GetMouseButton(0) || Input.GetMouseButtonDown(0) || Input.GetMouseButtonUp(0))
                {
                    _restoreDraftCollidersAfterFrame = Math.Max(_restoreDraftCollidersAfterFrame, Time.frameCount + 3);
                    _restoreDraftCollidersAfterTime = Math.Max(_restoreDraftCollidersAfterTime, Time.unscaledTime + 0.10f);
                    return;
                }
                _waitForMouseReleaseToRestoreColliders = false;
            }

            if (Time.frameCount <= _restoreDraftCollidersAfterFrame || Time.unscaledTime < _restoreDraftCollidersAfterTime)
                return;

            RestoreDraftCollidersNow();
        }

        private void RestoreDraftCollidersNow()
        {
            _awaitingDraftColliderRestore = false;
            _waitForMouseReleaseToRestoreColliders = false;
            _restoreDraftCollidersAfterFrame = -1;
            _restoreDraftCollidersAfterTime = -1f;
            FennAriesEvidenceFolder.SetDraftPlanCollidersEnabled(true);
        }

        private void OnDirectoryRoomSelected(BaronCommissionEntry entry)
        {
            if (entry == null || !entry.IsDraftable) return;

            if (entry.IsEpilogue)
            {
                if (!EpilogueDraftController.TryStampEpilogue(
                    _lastDraftTargetCol,
                    _lastDraftTargetRank,
                    _lastDraftCardinalSteps,
                    out int epSlot,
                    out GameObject virtualEngine))
                {
                    ExpansionCore.Log.Warning("[BaronCrestCommission] Failed stamping 'THE EPILOGUE' into draft slot.");
                    return;
                }

                _commissionedInCurrentDraft = true;
                _commissionedIsEpilogue = true;
                _commissionedSlot = epSlot;
                _commissionedEngine = virtualEngine;
                _commissionedRoomName = "THE EPILOGUE";
                _commissionedStandalone = false;
                _commissionedPrevPoolRemoval = false;
                NativeBlueprintUi.HideDraftIcon(DraftIconSlotIndex);
                return;
            }

            if (entry.Engine == null) return;

            EpilogueDraftController.DisarmPendingEpilogue();
            var preFsm = entry.Engine.GetComponent<PlayMakerFSM>();
            bool prevPoolRemoval = preFsm?.FsmVariables.FindFsmBool("POOL REMOVAL")?.Value == true;

            if (!FennAriesEvidenceFolder.TryCommissionRoomIntoDraftSlot(
                entry.Engine,
                out int assignedSlot,
                out string resolvedName,
                out _,
                out bool standalone))
            {
                ExpansionCore.Log.Warning($"[BaronCrestCommission] Failed stamping '{entry.RoomName}' into draft slot.");
                return;
            }

            _commissionedInCurrentDraft = true;
            _commissionedIsEpilogue = false;
            _commissionedSlot = assignedSlot;
            _commissionedEngine = entry.Engine;
            _commissionedRoomName = !string.IsNullOrEmpty(resolvedName) ? resolvedName : entry.RoomName;
            _commissionedStandalone = standalone;
            _commissionedPrevPoolRemoval = prevPoolRemoval;
            NativeBlueprintUi.HideDraftIcon(DraftIconSlotIndex);
        }

        private bool WasCommissionedSlotOverwrittenByReroll()
        {
            if (_commissionedEngine == null) return true;
            EnsurePickerReferences();
            if (_planManagementFsm == null) return false;
            var cur = _planManagementFsm.FsmVariables.FindFsmGameObject($"PLAN{_commissionedSlot} - ENGINE")?.Value;
            return cur == null || cur.Pointer != _commissionedEngine.Pointer;
        }

        private void CancelActiveCommission(string reason)
        {
            if (!_commissionedInCurrentDraft) return;
            ExpansionCore.DebugInfo($"[BaronCrestCommission] Commission of '{_commissionedRoomName}' cancelled ({reason}) — 1x daily charge preserved.");
            if (_commissionedIsEpilogue)
            {
                EpilogueDraftController.DisarmPendingEpilogue();
            }
            else if (_commissionedEngine != null && _commissionedPrevPoolRemoval)
            {
                try
                {
                    var efsm = _commissionedEngine.GetComponent<PlayMakerFSM>();
                    var poolRem = efsm?.FsmVariables.FindFsmBool("POOL REMOVAL");
                    if (poolRem != null) poolRem.Value = true;
                }
                catch { }
            }
            _commissionedInCurrentDraft = false;
            _commissionedIsEpilogue = false;
            _commissionedEngine = null;
            _commissionedRoomName = "";
            _commissionedStandalone = false;
            _commissionedPrevPoolRemoval = false;
            FennAriesEvidenceFolder.CleanupCommissionTempPoolInjection();
        }

        // ====================================================================
        // Cached Scene References (O(depth), Zero Resources.FindObjectsOfTypeAll)
        // ====================================================================
        private void EnsurePickerReferences()
        {
            if (_pickerCachedForDay && _planPickerRoot != null && _planManagementFsm != null && _roomEnginesRoot != null)
                return;
            if (Time.unscaledTime < _nextPickerRetryAt)
                return;
            _nextPickerRetryAt = Time.unscaledTime + 2.0f;

            var sys = GameBridge.FindSceneObject("__SYSTEM");
            if (sys == null) return;

            _roomEnginesRoot = sys.transform.Find("The Room Engines");
            if (_roomEnginesRoot != null)
            {
                var proxies = _roomEnginesRoot.GetComponents<PlayMakerArrayListProxy>();
                if (proxies != null)
                {
                    for (int i = 0; i < proxies.Length; i++)
                    {
                        var px = proxies[i];
                        if (px == null) continue;
                        if (string.Equals(px.referenceName, "Directory", StringComparison.OrdinalIgnoreCase) || _directoryNamesProxy == null)
                            _directoryNamesProxy = px;
                    }
                }
            }

            var draftT = sys.transform.Find("THE DRAFT");
            if (draftT == null) return;

            var pmT = draftT.Find("PLAN MANAGEMENT");
            if (pmT != null) _planManagementFsm = pmT.GetComponent<PlayMakerFSM>();

            _planPickerRoot = draftT.Find("PLAN PICKER");
            if (_planPickerRoot == null) return;
            _planPickerFsm = _planPickerRoot.GetComponent<PlayMakerFSM>();

            _manorDeckProxies.Clear();
            for (int i = 0; i < PositionalManorDecks.Length; i++)
            {
                var t = _planPickerRoot.Find(PositionalManorDecks[i].Name);
                if (t == null) continue;
                var px = t.GetComponent<PlayMakerArrayListProxy>();
                if (px != null) _manorDeckProxies.Add((px, PositionalManorDecks[i].Flag));
            }

            var outerT = _planPickerRoot.Find("OUTER ROOMS") ?? _planPickerRoot.Find("STANDALONE ARRAY");
            if (outerT != null)
                _outerRoomsProxy = outerT.GetComponent<PlayMakerArrayListProxy>();
            if (_outerRoomsProxy == null)
            {
                var standaloneRoot = GameBridge.FindSceneObject("Standalone Rooms");
                var outerAlt = standaloneRoot != null ? standaloneRoot.transform.Find("Rustic Door/Rustic Door/Outer Draft Code/OUTER ROOMS") : null;
                if (outerAlt != null)
                    _outerRoomsProxy = outerAlt.GetComponent<PlayMakerArrayListProxy>();
            }

            var gpm = GameBridge.FindSceneObject("Global Persitent Manager");
            if (gpm != null)
            {
                var hashes = gpm.GetComponents<PlayMakerHashTableProxy>();
                if (hashes != null)
                {
                    for (int i = 0; i < hashes.Length; i++)
                    {
                        var h = hashes[i];
                        if (h != null && string.Equals(h.referenceName, "RoomRecords", StringComparison.OrdinalIgnoreCase))
                        {
                            _roomRecordsProxy = h;
                            break;
                        }
                    }
                }
            }

            _pickerCachedForDay = true;
        }

        // ====================================================================
        // Canonical 12-Panel Room Directory Population & Positional Legality
        // ====================================================================
        private void BuildCanonicalDirectoryPages(bool standalone, int targetCol, int targetRank, int cardinalSteps)
        {
            _offeredPtrsScratch.Clear();
            _activeManorFlagsScratch.Clear();
            _activeOuterPtrsScratch.Clear();
            _lastBuiltDraftableCount = 0;

            FennAriesEvidenceFolder.GetOfferedEnginePointers(_offeredPtrsScratch);

            // Index active Manor positional pool (used purely to resolve upgraded child sub-engines like Spare Bedroom / Break Room)
            for (int d = 0; d < _manorDeckProxies.Count; d++)
            {
                var (px, flag) = _manorDeckProxies[d];
                var list = px?.arrayList;
                if (list == null) continue;
                int count = list.Count;
                for (int i = 0; i < count; i++)
                {
                    var item = list[i];
                    var go = item != null ? item.TryCast<GameObject>() : null;
                    if (go == null) continue;
                    IntPtr ptr = go.Pointer;
                    if (_activeManorFlagsScratch.TryGetValue(ptr, out var existing))
                        _activeManorFlagsScratch[ptr] = existing | flag;
                    else
                        _activeManorFlagsScratch[ptr] = flag;
                }
            }

            // Index active Outer Rooms pool
            if (_outerRoomsProxy != null && _outerRoomsProxy.arrayList != null)
            {
                var oList = _outerRoomsProxy.arrayList;
                int oCount = oList.Count;
                for (int i = 0; i < oCount; i++)
                {
                    var item = oList[i];
                    var go = item != null ? item.TryCast<GameObject>() : null;
                    if (go != null) _activeOuterPtrsScratch.Add(go.Pointer);
                }
            }

            bool foundationAlreadyInHouse = HasFoundationInHouse();

            // Panels 1..9 (indices 0..8): exact vanilla Room Directory ranges
            BuildRangePage(0, 1, 12,  showNumberOnEmpty: true,  standalone, targetCol, targetRank, cardinalSteps, foundationAlreadyInHouse);
            BuildRangePage(1, 13, 24, showNumberOnEmpty: true,  standalone, targetCol, targetRank, cardinalSteps, foundationAlreadyInHouse);
            BuildRangePage(2, 25, 36, showNumberOnEmpty: true,  standalone, targetCol, targetRank, cardinalSteps, foundationAlreadyInHouse);
            BuildRangePage(3, 37, 46, showNumberOnEmpty: true,  standalone, targetCol, targetRank, cardinalSteps, foundationAlreadyInHouse);
            BuildRangePage(4, 47, 54, showNumberOnEmpty: false, standalone, targetCol, targetRank, cardinalSteps, foundationAlreadyInHouse); // BEDROOMS
            BuildRangePage(5, 55, 62, showNumberOnEmpty: false, standalone, targetCol, targetRank, cardinalSteps, foundationAlreadyInHouse); // HALLWAYS
            BuildRangePage(6, 63, 70, showNumberOnEmpty: false, standalone, targetCol, targetRank, cardinalSteps, foundationAlreadyInHouse); // GREEN ROOMS
            BuildRangePage(7, 71, 78, showNumberOnEmpty: false, standalone, targetCol, targetRank, cardinalSteps, foundationAlreadyInHouse); // SHOPS
            BuildRangePage(8, 79, 86, showNumberOnEmpty: false, standalone, targetCol, targetRank, cardinalSteps, foundationAlreadyInHouse); // RED ROOMS

            // Panel 10 (index 9): STUDIO ADDITIONS (matches vanilla Initial Setup - Drafting Additions)
            BuildUnlockableListPage(9, StudioAdditionDefs, standalone, targetCol, targetRank, cardinalSteps, foundationAlreadyInHouse);

            // Panel 11 (index 10): FOUND FLOORPLANS (matches vanilla Initial Setup - Found Floorplans)
            BuildUnlockableListPage(10, FoundFloorplanDefs, standalone, targetCol, targetRank, cardinalSteps, foundationAlreadyInHouse);

            // Panel 12 (index 11): OUTER ROOMS (103..110)
            BuildRangePage(11, 103, 110, showNumberOnEmpty: false, standalone, targetCol, targetRank, cardinalSteps, foundationAlreadyInHouse);
            bool westGateOpen = _planPickerFsm?.FsmVariables.FindFsmBool("West Gate Open")?.Value == true;
            bool anyOuterSeen = false;
            var outerPage = _pageSpecs[11];
            for (int i = 0; i < outerPage.Slots.Count; i++)
            {
                if (outerPage.Slots[i] != null && !outerPage.Slots[i].IsUndiscovered)
                {
                    anyOuterSeen = true;
                    break;
                }
            }
            outerPage.Visible = standalone || westGateOpen || anyOuterSeen;

            // Panel 13 (index 12): CORNERS OF THE REALM (previously drafted expansion rooms + The Epilogue)
            BuildExpansionPage(
                BaronDirectoryUi.ExpansionPageIndex,
                standalone,
                targetCol,
                targetRank,
                cardinalSteps,
                foundationAlreadyInHouse);
        }

        private void BuildExpansionPage(
            int pageIdx,
            bool standalone,
            int targetCol,
            int targetRank,
            int cardinalSteps,
            bool foundationAlreadyInHouse)
        {
            var page = _pageSpecs[pageIdx];
            page.Slots.Clear();

            for (int i = 0; i < ExpansionDirectoryRooms.Length; i++)
            {
                string dirName = ExpansionDirectoryRooms[i];
                if (!HasPreviouslyDraftedExpansionRoom(dirName))
                    continue;

                GameObject resolved = ResolveActiveEngineForDirectoryName(dirName, out _);
                if (resolved == null)
                    continue;

                var entry = EvaluateDirectoryRoom(
                    dirName,
                    emptyLabel: "",
                    forceUnlocked: true,
                    standalone,
                    targetCol,
                    targetRank,
                    cardinalSteps,
                    foundationAlreadyInHouse,
                    preResolvedEngine: resolved);
                page.Slots.Add(entry);
            }

            // Always include "THE EPILOGUE" as the final card on CORNERS OF THE REALM
            // (greyed out on Outer Room drafts, Security Doors, and doors without a physical keyhole)
            bool epilogueDraftable = !standalone && EpilogueDraftController.IsCurrentDoorEligibleForEpilogue(cardinalSteps);
            if (epilogueDraftable)
                _lastBuiltDraftableCount++;

            page.Slots.Add(new BaronCommissionEntry
            {
                Engine = null,
                RoomName = "THE EPILOGUE",
                GemCost = 0,
                CardTexture = EpilogueDraftController.GetCurrentCardTexture(),
                IsDraftable = epilogueDraftable,
                IsUndiscovered = false,
                IsEpilogue = true,
                EmptySlotLabel = ""
            });

            page.SlotCount = page.Slots.Count;
            page.Visible = page.Slots.Count > 0;
        }

        /// <summary>
        /// Returns true if the player has drafted this expansion room at least once (Manor or Orindian B2),
        /// checking per-slot ExpansionSaveState, BluePrinceRooms TimesPlaced, vanilla RoomRecords,
        /// and legacy B2 progression flags for pre-update saves.
        /// </summary>
        private bool HasPreviouslyDraftedExpansionRoom(string engineName)
        {
            if (string.IsNullOrWhiteSpace(engineName)) return false;

            if (ExpansionSaveState.HasRecordedDraftedExpansionRoom(engineName))
                return true;

            try
            {
                var custom = RoomLogicApi.GetRoomByEngine(engineName);
                if (custom != null && custom.TimesPlaced > 0)
                    return true;
            }
            catch { }

            if (IsRoomDiscoveredInRecordsStrict(engineName))
                return true;

            // Legacy-save fallback for players who already explored B2 chambers before DraftedExpansionRooms tracking
            var save = ExpansionSaveState.Current;
            if (save != null)
            {
                string key = ExpansionSaveState.CanonicalizeExpansionRoomKey(engineName);
                switch (key)
                {
                    case "ORINDIAN VESTIBULE":
                        return save.OrindianVestibuleUnsealed || save.OrindianRailExpressUnlocked
                            || (save.UnlockedOrindianRooms != null && save.UnlockedOrindianRooms.Count > 0);
                    case "THE CELLS":
                        return save.CellsWestUnlocked || save.CellsGrateReleased || save.CellsEastUnlocked;
                    case "THE OUBLIETTE":
                        return save.OublietteSluiceUnseized || save.OublietteCulvertExcavated
                            || save.OublietteSolved || save.OublietteCourierDispatchRead;
                    case "TORCH GALLERY":
                        return save.TorchGalleryPrismSeated || save.TorchGallerySolved || save.TorchGalleryCodicilRead;
                    case "ROYAL CRYPT":
                        return save.RoyalCryptStageIUnlatched || save.RoyalCryptSolved || save.RoyalCryptPedigreeRead;
                    case "EFFIGY CHAMBER":
                        return save.EffigyPurified;
                }
            }

            return false;
        }

        private void BuildRangePage(
            int pageIdx,
            int startNum,
            int endNum,
            bool showNumberOnEmpty,
            bool standalone,
            int targetCol,
            int targetRank,
            int cardinalSteps,
            bool foundationAlreadyInHouse)
        {
            var page = _pageSpecs[pageIdx];
            page.Slots.Clear();
            page.Visible = true;
            page.SlotCount = endNum - startNum + 1;

            for (int dirIdx = startNum; dirIdx <= endNum; dirIdx++)
            {
                string dirName = GetDirectoryNameAt(dirIdx);
                string emptyLabel = showNumberOnEmpty ? dirIdx.ToString("000") : "";
                var entry = EvaluateDirectoryRoom(
                    dirName,
                    emptyLabel,
                    forceUnlocked: true,
                    standalone,
                    targetCol,
                    targetRank,
                    cardinalSteps,
                    foundationAlreadyInHouse);
                page.Slots.Add(entry);
            }
        }

        private void BuildUnlockableListPage(
            int pageIdx,
            (string RoomName, string PickerBool)[] defs,
            bool standalone,
            int targetCol,
            int targetRank,
            int cardinalSteps,
            bool foundationAlreadyInHouse)
        {
            var page = _pageSpecs[pageIdx];
            page.Slots.Clear();

            for (int i = 0; i < defs.Length; i++)
            {
                string dirName = defs[i].RoomName;
                bool unlockedBool = _planPickerFsm?.FsmVariables.FindFsmBool(defs[i].PickerBool)?.Value == true;
                GameObject resolved = ResolveActiveEngineForDirectoryName(dirName, out bool inActivePool);
                bool discovered = unlockedBool || inActivePool || IsRoomDiscoveredInRecords(dirName);
                if (!discovered) continue;

                var entry = EvaluateDirectoryRoom(
                    dirName,
                    emptyLabel: "",
                    forceUnlocked: true,
                    standalone,
                    targetCol,
                    targetRank,
                    cardinalSteps,
                    foundationAlreadyInHouse,
                    preResolvedEngine: resolved);
                page.Slots.Add(entry);
            }

            page.SlotCount = page.Slots.Count;
            page.Visible = page.Slots.Count > 0;
        }

        private BaronCommissionEntry EvaluateDirectoryRoom(
            string dirName,
            string emptyLabel,
            bool forceUnlocked,
            bool standalone,
            int targetCol,
            int targetRank,
            int cardinalSteps,
            bool foundationAlreadyInHouse,
            GameObject preResolvedEngine = null)
        {
            GameObject engineGo = preResolvedEngine ?? ResolveActiveEngineForDirectoryName(dirName, out _);
            if (engineGo == null)
            {
                return new BaronCommissionEntry
                {
                    RoomName = dirName,
                    IsDraftable = false,
                    IsUndiscovered = true,
                    EmptySlotLabel = emptyLabel
                };
            }

            bool inManorPool = _activeManorFlagsScratch.ContainsKey(engineGo.Pointer);
            bool inOuterPool = _activeOuterPtrsScratch.Contains(engineGo.Pointer);
            bool discovered = forceUnlocked || inManorPool || inOuterPool || IsRoomDiscoveredInRecords(dirName);

            if (!discovered)
            {
                return new BaronCommissionEntry
                {
                    Engine = engineGo,
                    RoomName = dirName,
                    IsDraftable = false,
                    IsUndiscovered = true,
                    EmptySlotLabel = emptyLabel
                };
            }

            var efsm = engineGo.GetComponent<PlayMakerFSM>();
            string displayName = efsm?.FsmVariables.FindFsmString("ROOM NAME")?.Value;
            if (string.IsNullOrWhiteSpace(displayName)) displayName = dirName;
            int gemCost = Math.Max(0, efsm?.FsmVariables.FindFsmInt("GEM COST")?.Value ?? 0);
            Texture cardTex = ResolveDirectoryCardTexture(engineGo, efsm, dirName);

            bool draftable = IsEngineDraftableHere(
                engineGo,
                efsm,
                dirName,
                displayName,
                standalone,
                targetCol,
                targetRank,
                cardinalSteps,
                foundationAlreadyInHouse);

            if (draftable)
                _lastBuiltDraftableCount++;

            return new BaronCommissionEntry
            {
                Engine = engineGo,
                RoomName = displayName.Trim(),
                GemCost = gemCost,
                CardTexture = cardTex,
                IsDraftable = draftable,
                IsUndiscovered = false,
                EmptySlotLabel = emptyLabel
            };
        }

        /// <summary>
        /// Endgame Baron's Commission eligibility: nearly every room in the Mount Holly Directory is
        /// eligible (including rooms stored in the Evidence Folder, repelled/pool-removed/already-drafted
        /// rooms, non-PLAN-PICKER rooms like Room 8 or Pump Room before The Pool, cross-wing rooms, and
        /// 4-way/Straight/T rooms on edges &amp; corners), with exactly 6 exclusions:
        ///   1. Entrance Hall, Antechamber, Room 46 (plus Orindian B2 castle rooms).
        ///   2. The Foundation if a Foundation is already present in the house.
        ///   3. Garage unless in a location it would normally be allowed (West Wing A4..A8, North or West).
        ///   4. Secret Garden unless in a location the Secret Garden Key allows (West/East Wing A3..A8 or E3..E8).
        ///   5. Outer Rooms (Toolshed, Bomb Shelter, Schoolhouse, Shrine, Root Cellar, Hovel, Trading Post,
        ///      Tomb) unless drafting at the Outer Room.
        ///   6. Rooms with WallType.Window walls must still satisfy perimeter exterior window placement.
        /// </summary>
        private bool IsEngineDraftableHere(
            GameObject engineGo,
            PlayMakerFSM efsm,
            string dirName,
            string displayName,
            bool standalone,
            int targetCol,
            int targetRank,
            int cardinalSteps,
            bool foundationAlreadyInHouse)
        {
            if (engineGo == null || efsm == null) return false;

            string engName = (engineGo.name ?? "").Trim();
            string cleanDisp = (displayName ?? "").Trim();

            // Exclusion 1: Entrance Hall, Antechamber, Room 46 (and Orindian B2-only rooms)
            if (ExcludedFixedEngines.Contains(engName) ||
                ExcludedFixedEngines.Contains(dirName) ||
                ExcludedFixedEngines.Contains(cleanDisp))
            {
                return false;
            }

            // Exclusion 2: Foundation if there is already a Foundation in the house
            bool isFoundation =
                string.Equals(dirName, "THE FOUNDATION", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(engName, "THE FOUNDATION", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(engName, "FOUNDATION", StringComparison.OrdinalIgnoreCase);
            if (isFoundation && foundationAlreadyInHouse)
                return false;

            // Exclusion 3: Garage unless in a location it would usually be allowed (West Wing A4..A8, North or West)
            bool isGarage = FennAriesEvidenceFolder.IsGarageEngine(engineGo) ||
                            string.Equals(dirName, "GARAGE", StringComparison.OrdinalIgnoreCase);
            if (isGarage && !FennAriesEvidenceFolder.IsGaragePlacementAllowed(standalone, targetCol, targetRank, cardinalSteps))
                return false;

            // Exclusion 4: Secret Garden unless in a location the Secret Garden Key allows (West/East Wing A3..A8 or E3..E8)
            bool isSecretGarden = FennAriesEvidenceFolder.IsSecretGardenEngine(engineGo) ||
                                  string.Equals(dirName, "SECRET GARDEN", StringComparison.OrdinalIgnoreCase);
            if (isSecretGarden && !FennAriesEvidenceFolder.IsSecretGardenPlacementAllowed(standalone, targetCol, targetRank))
                return false;

            // Exclusion 5: Outer Rooms unless drafting at the Outer Room
            bool isOuterRoom = _activeOuterPtrsScratch.Contains(engineGo.Pointer) ||
                               FennAriesEvidenceFolder.IsOuterRoomEngineStatic(engineGo, dirName) ||
                               FennAriesEvidenceFolder.IsOuterRoomEngineStatic(engineGo, cleanDisp);
            if (isOuterRoom && !standalone)
                return false;

            // Exclusion 6: Rooms with walls marked WallType.Window must keep those windows on the Manor perimeter
            // (all off-edge doors are allowed so 4-way, Straight, and T-rooms work anywhere using base-game door blockers).
            return FennAriesEvidenceFolder.TryValidateRoomForCurrentDraft(
                engineGo,
                allowInteriorWindows: standalone || isGarage,
                out _, out _, out _, out _, out _, out _, out _,
                allowOffEdgeDoors: true);
        }

        private static bool HasFoundationInHouse()
        {
            var pool = ExpansionSceneCache.GetRoomSpawnPools();
            if (pool != null)
            {
                int cc = pool.transform.childCount;
                for (int i = 0; i < cc; i++)
                {
                    var ch = pool.transform.GetChild(i);
                    if (ch == null || !ch.gameObject.activeInHierarchy) continue;
                    if (ch.position.y < -50f) continue;
                    if (ch.name.IndexOf("Foundation", StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
            }
            return false;
        }

        private string GetDirectoryNameAt(int dirIndex)
        {
            if (_directoryNamesProxy != null && _directoryNamesProxy.arrayList != null &&
                dirIndex >= 0 && dirIndex < _directoryNamesProxy.arrayList.Count)
            {
                var item = _directoryNamesProxy.arrayList[dirIndex];
                if (item != null)
                {
                    string s = item.ToString();
                    if (!string.IsNullOrWhiteSpace(s))
                        return s.Trim();
                }
            }
            if (dirIndex >= 0 && dirIndex < CanonicalDirectoryNames.Length)
                return CanonicalDirectoryNames[dirIndex];
            return "";
        }

        /// <summary>
        /// Resolves a canonical Directory room name under /__SYSTEM/The Room Engines, automatically
        /// preferring any active or drafted upgraded child sub-engine (e.g., SPARE GREENROOM,
        /// ELECTRIC EEL AQUARIUM, CLOISTER OF ORINDA) over its un-upgraded parent.
        /// </summary>
        private GameObject ResolveActiveEngineForDirectoryName(string dirName, out bool isInActivePool)
        {
            isInActivePool = false;
            if (_roomEnginesRoot == null || string.IsNullOrWhiteSpace(dirName))
                return null;

            Transform baseT = _roomEnginesRoot.Find(dirName);
            if (baseT == null)
            {
                int cc = _roomEnginesRoot.childCount;
                for (int i = 0; i < cc; i++)
                {
                    var ch = _roomEnginesRoot.GetChild(i);
                    if (ch != null && string.Equals(ch.name.Trim(), dirName, StringComparison.OrdinalIgnoreCase))
                    {
                        baseT = ch;
                        break;
                    }
                }
            }
            if (baseT == null) return null;

            // Check upgraded child sub-engines first (e.g., SPARE ROOM -> SPARE VERANDA, CLOISTER -> CLOISTER OF ORINDA)
            int subCount = baseT.childCount;
            if (subCount > 0)
            {
                GameObject poolRemovedUpgrade = null;
                for (int i = 0; i < subCount; i++)
                {
                    var subT = baseT.GetChild(i);
                    if (subT == null) continue;
                    var subGo = subT.gameObject;
                    IntPtr subPtr = subGo.Pointer;

                    if (_activeManorFlagsScratch.ContainsKey(subPtr) ||
                        _activeOuterPtrsScratch.Contains(subPtr) ||
                        _offeredPtrsScratch.Contains(subPtr))
                    {
                        isInActivePool = _activeManorFlagsScratch.ContainsKey(subPtr) || _activeOuterPtrsScratch.Contains(subPtr);
                        return subGo;
                    }

                    if (poolRemovedUpgrade == null)
                    {
                        var subFsm = subGo.GetComponent<PlayMakerFSM>();
                        if (subFsm != null && subFsm.FsmVariables.FindFsmBool("POOL REMOVAL")?.Value == true)
                            poolRemovedUpgrade = subGo;
                    }
                }

                // If the base engine isn't in the active pool and an upgraded child was drafted today, display that upgrade
                IntPtr bPtr = baseT.gameObject.Pointer;
                bool baseActive = _activeManorFlagsScratch.ContainsKey(bPtr) || _activeOuterPtrsScratch.Contains(bPtr);
                if (!baseActive && poolRemovedUpgrade != null)
                {
                    isInActivePool = false;
                    return poolRemovedUpgrade;
                }
            }

            GameObject baseGo = baseT.gameObject;
            isInActivePool = _activeManorFlagsScratch.ContainsKey(baseGo.Pointer) ||
                             _activeOuterPtrsScratch.Contains(baseGo.Pointer);
            return baseGo;
        }

        private bool IsRoomDiscoveredInRecordsStrict(string dirName)
        {
            if (string.IsNullOrWhiteSpace(dirName)) return false;
            var ht = _roomRecordsProxy?.hashTable;
            if (ht == null) return false;
            return IsRoomDiscoveredInRecords(dirName);
        }

        private bool IsRoomDiscoveredInRecords(string dirName)
        {
            if (string.IsNullOrWhiteSpace(dirName)) return false;

            // Permanent Manor anchors are always visible in the Directory
            if (string.Equals(dirName, "ENTRANCE HALL", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(dirName, "THE FOUNDATION", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(dirName, "ANTECHAMBER", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(dirName, "ROOM 46", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var ht = _roomRecordsProxy?.hashTable;
            if (ht == null) return true;

            try
            {
                if (ht.ContainsKey(dirName))
                {
                    var val = ht[dirName];
                    if (val != null)
                    {
                        try { return val.Unbox<int>() > 0; }
                        catch
                        {
                            if (int.TryParse(val.ToString(), out int cnt))
                                return cnt > 0;
                        }
                    }
                }
            }
            catch { }

            return false;
        }

        private Texture ResolveDirectoryCardTexture(GameObject engineGo, PlayMakerFSM efsm, string dirName)
        {
            if (efsm == null) return null;

            // Match vanilla PAUSE/DIRECTORY: prefer canonical NORTH floorplan card
            Texture tex = efsm.FsmVariables.FindFsmTexture("NORTH")?.Value
                       ?? efsm.FsmVariables.FindFsmTexture("SOUTH")?.Value
                       ?? efsm.FsmVariables.FindFsmTexture("EAST")?.Value
                       ?? efsm.FsmVariables.FindFsmTexture("WEST")?.Value;
            return tex;
        }

        // ====================================================================
        // Debug / QA Helpers
        // ====================================================================
#if DEBUG
        public static void DebugResetToday()
        {
            if (_instance == null) return;
            _instance._usesRemainingToday = 1;
            _instance._throneCommissionedToday = false;
            _instance._commissionedInCurrentDraft = false;
            _instance._commissionedIsEpilogue = false;
            _instance._commissionedEngine = null;
            _instance._commissionedRoomName = "";
            EpilogueDraftController.DisarmPendingEpilogue();
            ExpansionCore.DebugInfo("[BaronCrestCommission] Debug reset daily Commission charge.");
        }

        public static string DebugOpenDirectory()
        {
            if (_instance == null) return "BaronCrestCommission not initialized.";
            if (!ExpansionSaveState.Current.MountHollyCrestForged || SigilManager.AreMementosDisabledToday)
                return SigilManager.AreMementosDisabledToday ? "Mementos are disabled under Burden of the Pawn." : "Crest of Mount Holly not forged yet.";
            if (!FennAriesEvidenceFolder.IsVanillaDraftActive())
                return "Draft UI is not currently active.";
            _instance.OpenCommissionDirectory();
            return _instance._directoryUi.IsOpen
                ? $"Opened native Baron's Commission Directory ({_instance._lastBuiltDraftableCount} draftable floorplans, activePanel='{_instance._directoryUi.GetPanelLabel(_instance._directoryUi.SelectedPageIndex)}')."
                : "Failed to open Baron's Commission Directory.";
        }

        public static string DebugSelectPage(int panelIndex)
        {
            if (_instance == null || !_instance._directoryUi.IsOpen)
                return "Baron's Commission Directory is not open.";
            if (!_instance._directoryUi.SelectPage(panelIndex))
                return $"Panel {panelIndex} is not visible or out of range.";
            var page = _instance._pageSpecs[panelIndex];
            int draftable = 0;
            int greyed = 0;
            var details = new List<string>(12);
            for (int i = 0; i < page.Slots.Count; i++)
            {
                var e = page.Slots[i];
                if (e == null || e.IsUndiscovered)
                {
                    details.Add($"{i + 1}:[EMPTY]");
                }
                else if (e.IsDraftable)
                {
                    draftable++;
                    details.Add($"{i + 1}:{e.RoomName}(OK)");
                }
                else
                {
                    greyed++;
                    details.Add($"{i + 1}:{e.RoomName}(GREY)");
                }
            }
            return $"Panel {panelIndex + 1} '{_instance._directoryUi.GetPanelLabel(panelIndex)}' (ok={draftable}, grey={greyed}): " + string.Join(", ", details);
        }

        public static string DebugGetPanelLabels()
        {
            if (_instance == null || !_instance._directoryUi.IsOpen)
                return "Baron's Commission Directory is not open.";
            var labels = new List<string>(BaronDirectoryUi.PanelCount);
            for (int i = 0; i < BaronDirectoryUi.PanelCount; i++)
            {
                bool vis = _instance._pageSpecs[i] != null && _instance._pageSpecs[i].Visible;
                labels.Add($"{i + 1}:'{_instance._directoryUi.GetPanelLabel(i)}'({(vis ? "vis" : "hid")})");
            }
            return string.Join(" | ", labels);
        }

        public static string DebugRecordDraftedExpansionRoom(string roomName)
        {
            if (string.IsNullOrWhiteSpace(roomName)) return "Room name required.";
            ExpansionSaveState.RecordDraftedExpansionRoom(roomName);
            return $"Recorded expansion room '{ExpansionSaveState.CanonicalizeExpansionRoomKey(roomName)}' as previously drafted.";
        }

        public static string DebugCommissionRoom(string roomName)
        {
            if (_instance == null) return "BaronCrestCommission not initialized.";
            if (!ExpansionSaveState.Current.MountHollyCrestForged || SigilManager.AreMementosDisabledToday)
                return SigilManager.AreMementosDisabledToday ? "Mementos are disabled under Burden of the Pawn." : "Crest of Mount Holly not forged yet.";
            if (!FennAriesEvidenceFolder.IsVanillaDraftActive())
                return "Draft UI is not currently active.";
            if (string.IsNullOrWhiteSpace(roomName))
                return "Room name required.";

            _instance.EnsurePickerReferences();
            FennAriesEvidenceFolder.RefreshNeighborSnapshotForCommission();
            bool hasLoc = FennAriesEvidenceFolder.TryGetCurrentDraftLocation(
                out bool standalone, out int targetCol, out int targetRank, out int cardinalSteps);
            if (!hasLoc) standalone = FennAriesEvidenceFolder.IsCurrentDraftStandaloneStatic();
            _instance._lastDraftTargetCol = targetCol;
            _instance._lastDraftTargetRank = targetRank;
            _instance._lastDraftCardinalSteps = cardinalSteps;
            _instance.BuildCanonicalDirectoryPages(standalone, targetCol, targetRank, cardinalSteps);

            BaronCommissionEntry match = null;
            for (int p = 0; p < BaronDirectoryUi.PanelCount && match == null; p++)
            {
                var page = _instance._pageSpecs[p];
                if (page == null || !page.Visible) continue;
                for (int i = 0; i < page.Slots.Count; i++)
                {
                    var e = page.Slots[i];
                    if (e == null || e.IsUndiscovered) continue;
                    if (string.Equals(e.RoomName, roomName.Trim(), StringComparison.OrdinalIgnoreCase) ||
                        (e.Engine != null && string.Equals(e.Engine.name, roomName.Trim(), StringComparison.OrdinalIgnoreCase)))
                    {
                        match = e;
                        break;
                    }
                }
            }
            if (match == null) return $"Room '{roomName}' not found in Directory.";
            if (!match.IsDraftable) return $"Room '{match.RoomName}' is greyed out (not draftable at tile=({targetCol},{targetRank}), dir={cardinalSteps}, standalone={standalone}).";

            if (_instance._directoryUi.IsOpen)
                _instance._directoryUi.Close(invokeCallback: true);
            else
                _instance.ArmDeferredDraftColliderRestore();

            _instance.OnDirectoryRoomSelected(match);
            return $"Commissioned '{match.RoomName}' into Draft Slot {_instance._commissionedSlot}.";
        }
#endif
    }
}
