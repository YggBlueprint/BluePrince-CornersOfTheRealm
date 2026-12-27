using System;
using BluePrinceExpansion.Chess;
using BluePrinceExpansion.World;
using BluePrinceFramework.Interaction;
using BluePrinceFramework.Player;
using BluePrinceRooms;
using HarmonyLib;
using Il2Cpp;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.Rooms
{
    /// <summary>
    /// Gameplay module for the custom Red Dead-End room "Interrogation Room" (Fenn Aries bureau chamber).
    /// - Registers click effect "expansion.interrogation_red_letter_8":
    ///     Opens Red Letter #3 (the Missing 8th Red Letter — Philip White's Sep 5, 1987 letter to Herbert,
    ///     seized from the Orchard by Detective Bon Margle) in the native `/UI OVERLAY CAM` document viewer,
    ///     marks <see cref="ExpansionSaveData.EighthRedLetterRead"/> = true, and exposes the 8th Red Envelope
    ///     directly inside the Blueprint Menu's `RED ENVELOPES/` container.
    /// - Registers click effect "expansion.interrogation_margle_journal":
    ///     Opens Detective Bon Margle's 4-page Case Journal (Dec 1992 Denny Revane interrogation,
    ///     Sep 1993 failed Eraja arrest, Oct 6 Orchard recovery & summons, and Nov 6 final entry).
    /// - Registers click effect "expansion.interrogation_summons_notice":
    ///     Opens the October 6, 1993 Notice of Interrogation served to Baron Herbert S. Sinclair
    ///     (30-day statutory noble notice for Nov 6, 1993).
    /// - Registers click effect "expansion.interrogation_margle_madness":
    ///     Opens Detective Bon Margle's 3-page "A New Clue" marginalia notes directly on page 1.
    /// - Registers click effect "expansion.interrogation_a_new_clue":
    ///     Opens Detective Bon Margle's cloned copy of "A NEW CLUE - doc" in the native document viewer
    ///     with the Mt. Holly Library Simon P. Jones bookplate & checkout card stripped.
    /// </summary>
    public sealed class InterrogationRoomLogic : IExpansionModule
    {
        public string Name => "InterrogationRoomLogic";
        public int Priority => 75;

        private const string CabinetRubyId = "INTERROGATION_CROWN_RUBY";
        private const float DrawerSlideDistance = 0.50f;
        private const float WorldLockUnhookDuration = 0.14f;
        private const float WorldLockSwingDuration = 0.34f;
        private const float WorldDrawerSlideDelay = 0.40f;
        private const float WorldDrawerSlideDuration = 0.66f;
        private const float DrawerPostOpenArmDelay = 0.22f;

        // Pivot-relative resting pose for the unhooked steel locking bar leaning neatly against the cabinet's rear-East flank
        // (behind cabinet_note_1 at Z=3.23..3.51, with padlock facing +X outward and zero cabinet carcass clipping).
        private static readonly Vector3 LockPivotAnchorLocalPos = new Vector3(-2.55f, 0.08f, 3.00f);
        // Runtime anti-z-fighting clearance for legacy baked red_cabinet_lock.obj (bounds.max.y <= 1.585m),
        // whose top retaining hook was coplanar with red_filing_cabinet's top hasp bracket at Y = 1.582m
        // and only 2mm behind its front face (Z = 2.988m vs 2.990m). Auto-skips once re-exported from Blender.
        private static readonly Vector3 LockCoplanarGuardOffset = new Vector3(0f, 0.012f, -0.012f);
        private static readonly Vector3 LockUnhookOffset = new Vector3(0.02f, 0.045f, -0.075f);
        private static readonly Vector3 LockSetAsideOffset = new Vector3(0.525f, -0.077f, 0.60f);
        private static readonly Quaternion LockSetAsideLocalRot = Quaternion.Euler(5.5f, -88f, 0f);

        private static InterrogationRoomLogic _instance;
        private static readonly InterrogationPadlockUi _padlockUi = new InterrogationPadlockUi();
        internal static bool IsPadlockOpen => _padlockUi.IsOpen;
        private bool _enteredToday;
        private bool _rubyPickedUpToday;

        internal static void CaptureQuickSave(QuickSave.WorldAndRoomsQuickSaveData dst)
        {
            if (dst == null || _instance == null) return;
            dst.InterrogationRubyPickedUpToday = _instance._rubyPickedUpToday;
            dst.InterrogationEnteredToday = _instance._enteredToday;
        }

        internal static void RestoreQuickSave(QuickSave.WorldAndRoomsQuickSaveData src)
        {
            if (src == null || _instance == null) return;
            _instance._rubyPickedUpToday = src.InterrogationRubyPickedUpToday;
            _instance._enteredToday = src.InterrogationEnteredToday;
            _instance._cabinetRoomInstance = null;
            _instance._cabinetDrawerTf = null;
            _instance._cabinetLockPivot = null;
            _instance._cabinetLockTf = null;
            _instance._cabinetRubyInstance = null;
            _instance._animatingUnlock = false;
        }

        // Per-day cached cabinet rig in the placed Interrogation Room
        private Transform _cabinetRoomInstance;
        private Transform _cabinetDrawerTf;
        private Transform _cabinetLockPivot;
        private Transform _cabinetLockTf;
        private GameObject _cabinetEnvelopeRoot;
        private GameObject _cabinetRubyRoot;
        private Transform _cabinetRubyAnchorTf;
        private GameObject _cabinetRubyInstance;
        private Collider _cabinetRubyCol;
        private PlayMakerFSM _cabinetRubyFsm;
        private Vector3 _drawerClosedLocalPos;
        private Vector3 _lockPivotRestLocalPos;
        private Quaternion _lockPivotRestLocalRot;

        private Collider _lockedCabinetCol;
        private Collider _envelopeCol;

        // World-space unlock animation & strict drawer-open interaction gating
        private bool _animatingUnlock;
        private bool _lockUnhookSfxPlayed;
        private bool _lockSettleSfxPlayed;
        private bool _drawerSlideSfxPlayed;
        private bool _drawerInteractableArmed;
        private float _worldAnimTimer;
        private float _drawerOpenProgress;
        private float _interactArmCountdown;
        private float _rubyPostPickupCleanupTimer;

        private static bool IsCabinetUnlocked => ExpansionSaveState.Current.InterrogationCabinetUnlocked;

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
#if DEBUG
            _debugInstance = this;
            DebugTools.DebugInspectorRegistry.RegisterDocument(
                "Margle: Red Letter 8",
                RedLetter8DocName,
                () => { OpenRedLetter8(); return NativeDocumentHelper.IsDocumentOpen(); },
                order: 50,
                sourceFile: "InterrogationRoomLogic.cs",
                sourceMethod: "OpenRedLetter8");
            DebugTools.DebugInspectorRegistry.RegisterDocument(
                "Margle's Journal",
                MargleJournalDocName,
                () => { OpenMargleJournal(); return NativeDocumentHelper.IsDocumentOpen(); },
                order: 51,
                sourceFile: "InterrogationRoomLogic.cs",
                sourceMethod: "OpenMargleJournal");
            DebugTools.DebugInspectorRegistry.RegisterDocument(
                "Summons Notice",
                SummonsNoticeDocName,
                () => { OpenSummonsNotice(); return NativeDocumentHelper.IsDocumentOpen(); },
                order: 52,
                sourceFile: "InterrogationRoomLogic.cs",
                sourceMethod: "OpenSummonsNotice");
            DebugTools.DebugInspectorRegistry.RegisterDocument(
                "Margle Madness Notes",
                MargleMadnessDocName,
                () => { OpenMargleMadnessNotes(); return NativeDocumentHelper.IsDocumentOpen(); },
                order: 53,
                sourceFile: "InterrogationRoomLogic.cs",
                sourceMethod: "OpenMargleMadnessNotes");
#endif
            RoomLogicApi.RegisterEffect("expansion.interrogation_red_letter_8", OnRedLetter8Clicked);
            RoomLogicApi.RegisterEffect("expansion.interrogation_margle_journal", OnMargleJournalClicked);
            RoomLogicApi.RegisterEffect("expansion.interrogation_summons_notice", OnSummonsNoticeClicked);
            RoomLogicApi.RegisterEffect("expansion.interrogation_margle_madness", OnMargleMadnessClicked);
            RoomLogicApi.RegisterEffect("expansion.interrogation_a_new_clue", OnANewClueClicked);
            RoomLogicApi.RoomPlaced += OnRoomPlaced;
            RoomLogicApi.RoomEntered += OnRoomEntered;
            ExpansionRegistry.DraftedRoomChanged += OnDraftedRoomChanged;
            SigilUiController.RegisterEighthRedEnvelopeCallback(OpenRedLetter8);
            ExpansionCore.DebugInfo("[InterrogationRoomLogic] Registered Interrogation Room document effects (Red Letter III, Margle Journal, Summons Notice, Margle Madness Notes, A New Clue).");
        }

        public void OnNewDay(int dayNumber)
        {
            _enteredToday = false;
            _rubyPickedUpToday = false;
            UnregisterCabinetInteractables();
            _cabinetRoomInstance = null;
            _cabinetDrawerTf = null;
            _cabinetLockPivot = null;
            _cabinetLockTf = null;
            _cabinetEnvelopeRoot = null;
            _cabinetRubyRoot = null;
            _cabinetRubyAnchorTf = null;
            _cabinetRubyInstance = null;
            _cabinetRubyCol = null;
            _cabinetRubyFsm = null;
            _animatingUnlock = false;
            _lockUnhookSfxPlayed = false;
            _lockSettleSfxPlayed = false;
            _drawerSlideSfxPlayed = false;
            _drawerInteractableArmed = false;
            _worldAnimTimer = 0f;
            _drawerOpenProgress = 0f;
            _interactArmCountdown = 0f;
            _rubyPostPickupCleanupTimer = 0f;

            _padlockUi.ResetForNewDay();
            SigilUiController.RegisterEighthRedEnvelopeCallback(OpenRedLetter8);
        }

        private static bool IsInterrogationRoom(RoomContext ctx)
        {
            var eng = ctx?.Room?.Package?.EngineName;
            return !string.IsNullOrEmpty(eng) &&
                   string.Equals(eng, "INTERROGATION ROOM", StringComparison.OrdinalIgnoreCase);
        }

        private void OnRoomPlaced(RoomContext ctx)
        {
            if (IsInterrogationRoom(ctx))
            {
                EnsureAntiClimbBlockers(ctx.Instance);
                EnsureOutlinePolish(ctx.Instance);
                EnsureCabinetRig(ctx.Instance);
            }
        }

        private void OnRoomEntered(RoomContext ctx, bool firstEnter)
        {
            if (IsInterrogationRoom(ctx))
            {
                EnsureAntiClimbBlockers(ctx.Instance);
                EnsureOutlinePolish(ctx.Instance);
                EnsureCabinetRig(ctx.Instance);
            }
        }

        /// <summary>
        /// Disables RoomFramework's 11mm inverted-hull outlines on fine/flat clutter parts
        /// (`madness_clutter`: 11:04 clock hands, chalk spool, thin pencils; `madness_web`: 3mm red yarn,
        /// pushpins, flat wall-spill sheets) where `lines: false` skips InkLines but still generated bloated OUT_ hulls.
        /// </summary>
        private static void EnsureOutlinePolish(Transform roomInstance)
        {
            if (roomInstance == null) return;
            try
            {
                var cullable = roomInstance.Find("_CULLABLE");
                if (cullable == null) return;

                var outClutter = cullable.Find("OUT_Custom madness_clutter");
                if (outClutter != null && outClutter.gameObject.activeSelf)
                    outClutter.gameObject.SetActive(false);

                var outWeb = cullable.Find("OUT_Custom madness_web");
                if (outWeb != null && outWeb.gameObject.activeSelf)
                    outWeb.gameObject.SetActive(false);
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[InterrogationRoomLogic] EnsureOutlinePolish note: {ex.Message}");
            }
        }

        /// <summary>
        /// Replaces low/hollow furniture step-up physics (wastebasket, chairs, open under-table bay,
        /// ajar desk drawer, credenza, crates, radiator) with vanilla-style floor-to-chest BoxColliders
        /// on Layer 2 (Ignore Raycast) so CharacterController cannot climb onto them while click
        /// raycasts (Physics.DefaultRaycastLayers) pass straight through to tabletop &amp; drawer props.
        /// </summary>
        private static void EnsureAntiClimbBlockers(Transform roomInstance)
        {
            if (roomInstance == null) return;
            try
            {
                var colRoot = roomInstance.Find("_COLLIDERS");
                if (colRoot == null) return;
                if (colRoot.Find("CotR_AntiClimbBlockers") != null) return;

                var cullableRoot = roomInstance.Find("_CULLABLE") ?? roomInstance;

                // Disable non-clickable floor clutter MeshCollider (crumpled paper wads & tapered wastebasket)
                // so walking the floor is completely smooth; the wastebasket gets a solid tall blocker below.
                var clutterCol = colRoot.Find("Custom madness_clutter Collider");
                if (clutterCol != null)
                    clutterCol.gameObject.SetActive(false);

                const int IgnoreRaycastLayer = 2;
                var holder = new GameObject("CotR_AntiClimbBlockers");
                holder.layer = IgnoreRaycastLayer;
                holder.transform.SetParent(cullableRoot, false);
                holder.transform.localPosition = Vector3.zero;
                holder.transform.localRotation = Quaternion.identity;
                holder.transform.localScale = Vector3.one;

                void AddBlocker(string name, Vector3 center, Vector3 size, float yawDeg = 0f)
                {
                    var go = new GameObject(name);
                    go.layer = IgnoreRaycastLayer;
                    go.transform.SetParent(holder.transform, false);
                    go.transform.localPosition = center;
                    go.transform.localRotation = Quaternion.Euler(0f, yawDeg, 0f);
                    go.transform.localScale = Vector3.one;
                    var box = go.AddComponent<BoxCollider>();
                    box.center = Vector3.zero;
                    box.size = size;
                }

                // Interrogation table + protruding ajar drawer (prevents walking under lip / climbing drawer & tabletop)
                AddBlocker("Blocker_InterrogationTable", new Vector3(-0.30f, 0.80f, 0.15f), new Vector3(1.78f, 1.60f, 1.08f));
                AddBlocker("Blocker_AjarDrawer", new Vector3(0.07f, 0.80f, -0.53f), new Vector3(0.66f, 1.60f, 0.30f));

                // Chairs, stool & overflowing wastebasket
                AddBlocker("Blocker_WoodChair", new Vector3(-0.06f, 0.80f, -0.81f), new Vector3(0.48f, 1.60f, 0.48f), -26f);
                AddBlocker("Blocker_StudyChairB", new Vector3(-0.46f, 0.80f, 1.20f), new Vector3(0.52f, 1.60f, 0.52f), 164f);
                AddBlocker("Blocker_Wastebasket", new Vector3(0.96f, 0.80f, 1.48f), new Vector3(0.42f, 1.60f, 0.42f));
                AddBlocker("Blocker_SimpleChair", new Vector3(-2.78f, 0.80f, 0.92f), new Vector3(0.46f, 1.60f, 0.46f), 112f);
                AddBlocker("Blocker_DraftingStool", new Vector3(-2.82f, 0.80f, -1.78f), new Vector3(0.44f, 1.60f, 0.44f), 28f);

                // West credenza, NE crates/boxes, and East steam radiator
                AddBlocker("Blocker_WestCredenza", new Vector3(-3.63f, 0.80f, -1.325f), new Vector3(0.72f, 1.60f, 2.09f));
                AddBlocker("Blocker_NECrate", new Vector3(1.28f, 0.80f, 3.48f), new Vector3(0.62f, 1.60f, 0.62f), -12f);
                AddBlocker("Blocker_NEBoxes", new Vector3(3.34f, 0.80f, 2.55f), new Vector3(0.64f, 1.60f, 0.56f), -28f);
                AddBlocker("Blocker_EastRadiator", new Vector3(3.92f, 0.80f, -0.97f), new Vector3(0.26f, 1.60f, 1.82f));

                // Reparent cleanly under _COLLIDERS preserving world/room transform (Corridor _COLLIDERS is 180 deg Y)
                holder.transform.SetParent(colRoot, true);
                ExpansionCore.DebugInfo("[InterrogationRoomLogic] Installed 11 Layer-2 anti-climb furniture blockers and disabled floor clutter collider.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[InterrogationRoomLogic] EnsureAntiClimbBlockers failed: {ex.Message}");
            }
        }

        private void OnDraftedRoomChanged(string roomName)
        {
            if (string.IsNullOrWhiteSpace(roomName)) return;
            if (roomName.IndexOf("INTERROGATION", StringComparison.OrdinalIgnoreCase) < 0) return;

            if (_enteredToday) return;
            _enteredToday = true;

            // Rescued unused 3-stage evolving suite `Under the Blackbridge Open` (blackbridgeopenA -> B -> C)
            // on first discovery; poignant `Departure` revisit callback once Red Letter III has been read!
            if (ExpansionSaveState.Current.EighthRedLetterRead)
            {
                ExpansionAudioService.PlayVanillaGroup("Departure", fadeIn: 8.0f, oncePerDay: true, targetVolume: 0.22f);
            }
            else if (ExpansionAudioService.EnsureBlackbridgeOpenRevived())
            {
                ExpansionAudioService.PlayVanillaGroup("Under the Blackbridge Open", fadeIn: 4.0f, oncePerDay: true);
                ExpansionAudioService.SetEvolvingLevel("Under the Blackbridge Open", 0);
            }
        }

        public void OnUpdate()
        {
            _padlockUi.OnUpdate();

            if (GridManager.Instance == null)
                return;

            float dt = Math.Min(Time.deltaTime, 0.05f);

            // 1. Animate physical lock drop & smooth filing-cabinet drawer slide-out
            if (_animatingUnlock)
            {
                if (_cabinetDrawerTf == null)
                {
                    _animatingUnlock = false;
                    return;
                }

                _worldAnimTimer += dt;

                // Phase 1: Unhook the vertical steel locking bar cleanly from the top bracket, then swing & lean it aside
                // against the right flank of the red cabinet (zero floor clipping, zero drawer intersection!)
                if (_cabinetLockPivot != null)
                {
                    if (!_lockUnhookSfxPlayed)
                    {
                        _lockUnhookSfxPlayed = true;
                        ExpansionAudioService.PlayOneShot2D("Pickup&Clicks84 - DeepKnock", 0.36f, 1.18f, MixerBus.Gameplay);
                    }

                    if (_worldAnimTimer <= WorldLockUnhookDuration)
                    {
                        float u = Mathf.Clamp01(_worldAnimTimer / WorldLockUnhookDuration);
                        float ease = 1f - (1f - u) * (1f - u);
                        _cabinetLockPivot.localPosition = _lockPivotRestLocalPos + LockUnhookOffset * ease;
                        _cabinetLockPivot.localRotation = Quaternion.Slerp(_lockPivotRestLocalRot, Quaternion.Euler(3.5f, 0f, 0f) * _lockPivotRestLocalRot, ease);
                    }
                    else
                    {
                        float u = Mathf.Clamp01((_worldAnimTimer - WorldLockUnhookDuration) / WorldLockSwingDuration);
                        // Smoothstep S-curve for natural weight as the bar swings aside and settles onto the floor
                        float smooth = u * u * (3f - 2f * u);
                        Vector3 startPos = _lockPivotRestLocalPos + LockUnhookOffset;
                        Vector3 endPos = LockPivotAnchorLocalPos + LockSetAsideOffset;
                        Vector3 arcPos = Vector3.Lerp(startPos, endPos, smooth);
                        // Gentle outward arc (-Z) and lift (+Y) mid-swing so the bar clears the cabinet corner cleanly
                        float arcBell = Mathf.Sin(u * Mathf.PI);
                        arcPos.y += 0.04f * arcBell;
                        arcPos.z -= 0.08f * arcBell;
                        _cabinetLockPivot.localPosition = arcPos;
                        _cabinetLockPivot.localRotation = Quaternion.Slerp(
                            Quaternion.Euler(3.5f, 0f, 0f) * _lockPivotRestLocalRot,
                            LockSetAsideLocalRot * _lockPivotRestLocalRot,
                            smooth);

                        if (u >= 1f && !_lockSettleSfxPlayed)
                        {
                            _lockSettleSfxPlayed = true;
                            ExpansionAudioService.PlayOneShot2D("Pickup&Clicks84 - DeepKnock", 0.30f, 0.82f, MixerBus.Gameplay);
                        }
                    }
                }

                // Phase 2: Slide the 3rd filing drawer smoothly South (-Z) revealing Red Letter III + Crown Ruby #8
                if (_worldAnimTimer >= WorldDrawerSlideDelay)
                {
                    if (!_drawerSlideSfxPlayed)
                    {
                        _drawerSlideSfxPlayed = true;
                        ExpansionAudioService.PlayOneShot2D("Locker Open A", 0.55f, 1.0f, MixerBus.Gameplay);
                        ExpansionAudioService.PlayOneShot2D("Wood Drawer", 0.48f, 0.92f, MixerBus.Gameplay);
                    }

                    float slideU = Mathf.Clamp01((_worldAnimTimer - WorldDrawerSlideDelay) / WorldDrawerSlideDuration);
                    float eased = 1f - (1f - slideU) * (1f - slideU) * (1f - slideU);
                    _drawerOpenProgress = eased;
                    _cabinetDrawerTf.localPosition = _drawerClosedLocalPos + new Vector3(0f, 0f, -DrawerSlideDistance * eased);

                    if (slideU >= 1f)
                    {
                        _drawerOpenProgress = 1f;
                        _animatingUnlock = false;
                        _interactArmCountdown = DrawerPostOpenArmDelay;
                        Physics.SyncTransforms();
                    }
                }
                return;
            }

            // 2. Post-slide settle delay before arming drawer item colliders & vanilla ruby FSM
            if (_interactArmCountdown > 0f)
            {
                _interactArmCountdown -= dt;
                if (_interactArmCountdown <= 0f)
                    SetDrawerItemsInteractable(true);
                return;
            }

            // 3. Detect when the player picks up our cloned vanilla GEM CROWN RUBY (vanilla FSM reparents it to FPS Camera
            //    for its spinning flight animation, increments Gems +1, plays Gem Up, and despawns it).
            if (_drawerInteractableArmed && !_rubyPickedUpToday && _cabinetRubyInstance != null)
            {
                bool reparented = _cabinetRubyInstance.transform.parent != _cabinetRubyAnchorTf;
                bool deactivated = !_cabinetRubyInstance.activeInHierarchy;
                if (reparented || deactivated)
                {
                    OnVanillaCabinetRubyPickedUp();
                }
            }

            // 4. Clean up non-pooled GEM CROWN RUBY clone after its vanilla flight animation completes (in case PmtDeSpawn skips)
            if (_rubyPostPickupCleanupTimer > 0f)
            {
                _rubyPostPickupCleanupTimer -= dt;
                if (_rubyPostPickupCleanupTimer <= 0f && _cabinetRubyInstance != null)
                {
                    Object.Destroy(_cabinetRubyInstance);
                    _cabinetRubyInstance = null;
                    _cabinetRubyCol = null;
                    _cabinetRubyFsm = null;
                }
            }
        }

        private void UnregisterCabinetInteractables()
        {
            var svc = WorldInteractionService.Instance;
            if (svc == null) return;
            if (_lockedCabinetCol != null) { svc.Unregister(_lockedCabinetCol); _lockedCabinetCol = null; }
            if (_envelopeCol != null) { svc.Unregister(_envelopeCol); _envelopeCol = null; }
        }

        /// <summary>
        /// Wires the 3-part Red Filing Cabinet (carcass, sliding 3rd drawer, removable locking bar + padlock),
        /// cloned vanilla Red Letter envelope, and Office-scaled vanilla <c>GEM CROWN RUBY</c> + golden
        /// <c>Casing</c> inside the placed Interrogation Room.
        /// </summary>
        private void EnsureCabinetRig(Transform roomInstance)
        {
            if (roomInstance == null) return;
            if (_cabinetRoomInstance == roomInstance && _cabinetDrawerTf != null)
            {
                SyncCabinetVisualState();
                return;
            }

            try
            {
                UnregisterCabinetInteractables();
                _cabinetRoomInstance = roomInstance;

                var cullable = roomInstance.Find("_CULLABLE") ?? roomInstance;
                var colRoot = roomInstance.Find("_COLLIDERS");

                _cabinetDrawerTf = cullable.Find("Custom red_cabinet_drawer");
                _cabinetLockPivot = cullable.Find("CotR_CabinetLockPivot");
                _cabinetLockTf = _cabinetLockPivot != null
                    ? _cabinetLockPivot.Find("Custom red_cabinet_lock")
                    : cullable.Find("Custom red_cabinet_lock");

                if (_cabinetDrawerTf == null)
                {
                    ExpansionCore.Log.Warning("[InterrogationRoomLogic] 'Custom red_cabinet_drawer' not found under _CULLABLE.");
                    return;
                }

                // Disable static baked MeshColliders for moving/removable cabinet sub-parts so no ghost colliders linger
                if (colRoot != null)
                {
                    string[] staleCols =
                    {
                        "Custom red_cabinet_lock Collider",
                        "Custom red_cabinet_drawer Collider"
                    };
                    for (int i = 0; i < staleCols.Length; i++)
                    {
                        var sc = colRoot.Find(staleCols[i]);
                        if (sc != null) sc.gameObject.SetActive(false);
                    }
                }

                // Custom OBJ drawer starts at localPosition (0,0,0); if QuickLoad's HierarchyDiffEngine
                // already restored an open drawer offset before EnsureCabinetRig ran, anchor closed pos at zero
                // so SyncCabinetVisualState never double-displaces the drawer by -1.0m!
                Vector3 rawDrawerPos = _cabinetDrawerTf.localPosition;
                _drawerClosedLocalPos = (IsCabinetUnlocked && rawDrawerPos.sqrMagnitude > 0.04f)
                    ? Vector3.zero
                    : rawDrawerPos;

                // Parent BluePrinceRooms' sibling outline/ink meshes (`OUT_Custom *`, `INK_Custom *`) onto their
                // moving/removable parent so no black ghost outline stays behind when the lock swings aside or drawer slides!
                ParentOutlineSiblings(cullable, "red_cabinet_drawer", _cabinetDrawerTf);
                ParentOutlineSiblings(cullable, "red_cabinet_lock", _cabinetLockTf);

                // Wrap the locking bar mesh in a pivot anchored at its base so we can cleanly unhook and lean it
                // against the cabinet's right side without orbiting around room origin (0,0,0).
                if (_cabinetLockTf != null && _cabinetLockPivot == null)
                {
                    var pivotGo = new GameObject("CotR_CabinetLockPivot");
                    pivotGo.layer = _cabinetLockTf.gameObject.layer;
                    pivotGo.transform.SetParent(cullable, false);
                    pivotGo.transform.localPosition = LockPivotAnchorLocalPos;
                    pivotGo.transform.localRotation = Quaternion.identity;
                    pivotGo.transform.localScale = Vector3.one;
                    _cabinetLockTf.SetParent(pivotGo.transform, worldPositionStays: true);
                    _cabinetLockPivot = pivotGo.transform;
                }
                // Auto-skipped runtime z-fighting guard: if the baked red_cabinet_lock.obj still has its top hook
                // coplanar with red_filing_cabinet's top hasp bracket (Y = 1.582m), lift & step it forward by 12mm
                // in its locked rest pose so the brushed-steel clasp sits cleanly over the dark-steel hasp.
                Vector3 lockGuardOffset = Vector3.zero;
                if (_cabinetLockTf != null)
                {
                    var lockMf = _cabinetLockTf.GetComponent<MeshFilter>();
                    if (lockMf != null && lockMf.sharedMesh != null && lockMf.sharedMesh.bounds.max.y <= 1.585f)
                        lockGuardOffset = LockCoplanarGuardOffset;
                }
                _lockPivotRestLocalPos = LockPivotAnchorLocalPos + lockGuardOffset;
                _lockPivotRestLocalRot = Quaternion.identity;

                // Moving Layer-2 (Ignore Raycast) physical blocker on the sliding drawer so player collides cleanly
                // with the open drawer without obstructing click raycasts to the envelope & ruby inside.
                if (_cabinetDrawerTf.Find("CotR_DrawerSolidBlocker") == null)
                {
                    var solidGo = new GameObject("CotR_DrawerSolidBlocker");
                    solidGo.layer = 2;
                    solidGo.transform.SetParent(_cabinetDrawerTf, false);
                    solidGo.transform.localPosition = new Vector3(-2.55f, 0.96f, 3.33f);
                    solidGo.transform.localRotation = Quaternion.identity;
                    solidGo.transform.localScale = Vector3.one;
                    var solidBox = solidGo.AddComponent<BoxCollider>();
                    solidBox.center = Vector3.zero;
                    solidBox.size = new Vector3(0.64f, 0.34f, 0.58f);
                }

                // Spawn authentic cloned vanilla Red Envelope (left) and Office-scaled Casing + GEM CROWN RUBY (right)
                SpawnCabinetRedEnvelope(_cabinetDrawerTf);
                SpawnCabinetCrownRuby(_cabinetDrawerTf);

                // Register locked cabinet padlock trigger (opens 3D combination padlock starting at 0000)
                if (_cabinetLockTf != null)
                {
                    var lockHitGo = _cabinetLockTf.Find("CotR_LockedCabinetHitbox")?.gameObject;
                    if (lockHitGo == null)
                    {
                        lockHitGo = new GameObject("CotR_LockedCabinetHitbox");
                        lockHitGo.layer = 10;
                        lockHitGo.transform.SetParent(_cabinetLockTf, false);
                        lockHitGo.transform.localPosition = new Vector3(-2.55f, 0.96f, 2.98f);
                        lockHitGo.transform.localRotation = Quaternion.identity;
                        lockHitGo.transform.localScale = Vector3.one;
                        var box = lockHitGo.AddComponent<BoxCollider>();
                        box.center = Vector3.zero;
                        box.size = new Vector3(0.72f, 1.32f, 0.24f);
                        box.isTrigger = true;
                        _lockedCabinetCol = box;
                    }
                    else
                    {
                        _lockedCabinetCol = lockHitGo.GetComponent<Collider>();
                    }

                    if (_lockedCabinetCol != null)
                    {
                        WorldInteractionService.Instance.Register(new DelegateWorldInteractable(
                            _lockedCabinetCol,
                            maxDistance: 3.6f,
                            onClick: OpenCabinetPadlock,
                            canInteract: () => !IsCabinetUnlocked && !_animatingUnlock && !_padlockUi.IsOpen,
                            allowKeyE: true));
                    }
                }

                // Register inspectable cloned vanilla Red Letter III envelope trigger (strictly gated on open drawer!)
                if (_cabinetEnvelopeRoot != null)
                {
                    var envCol = _cabinetEnvelopeRoot.GetComponent<BoxCollider>() ?? _cabinetEnvelopeRoot.AddComponent<BoxCollider>();
                    envCol.center = new Vector3(-0.008f, 0.01f, -0.011f);
                    envCol.size = new Vector3(0.42f, 0.09f, 0.25f);
                    envCol.isTrigger = true;
                    _envelopeCol = envCol;

                    WorldInteractionService.Instance.Register(new DelegateWorldInteractable(
                        _envelopeCol,
                        maxDistance: 3.6f,
                        onClick: OpenRedLetter8FromCabinet,
                        canInteract: () => IsCabinetUnlocked && _drawerInteractableArmed && !_padlockUi.IsOpen && !NativeDocumentHelper.IsDocumentOpen(),
                        hoverCursorIndex: BluePrinceFramework.UI.CursorArbitrator.CursorInspectEye,
                        allowKeyE: true));
                }

                SyncCabinetVisualState();
                ExpansionCore.DebugInfo($"[InterrogationRoomLogic] Wired Red Filing Cabinet rig (unlocked={IsCabinetUnlocked}, rubyReady={!_rubyPickedUpToday}).");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[InterrogationRoomLogic] EnsureCabinetRig failed: {ex}");
            }
        }

        private void SetDrawerItemsInteractable(bool interactable)
        {
            _drawerInteractableArmed = interactable;
            if (_envelopeCol != null)
                _envelopeCol.enabled = interactable;

            bool rubyLive = interactable && !_rubyPickedUpToday && _cabinetRubyInstance != null &&
                            _cabinetRubyInstance.transform.parent == _cabinetRubyAnchorTf;
            if (_cabinetRubyCol != null)
                _cabinetRubyCol.enabled = rubyLive;
            if (_cabinetRubyFsm != null)
                _cabinetRubyFsm.enabled = rubyLive;
        }

        private void SyncCabinetVisualState()
        {
            if (_cabinetDrawerTf == null) return;

            if (IsCabinetUnlocked)
            {
                if (_lockedCabinetCol != null)
                    _lockedCabinetCol.enabled = false;

                if (_cabinetEnvelopeRoot != null)
                    _cabinetEnvelopeRoot.SetActive(true);
                if (_cabinetRubyRoot != null)
                    _cabinetRubyRoot.SetActive(true);

                if (!_animatingUnlock)
                {
                    if (_cabinetLockTf != null)
                        _cabinetLockTf.gameObject.SetActive(true);
                    if (_cabinetLockPivot != null)
                    {
                        _cabinetLockPivot.localPosition = LockPivotAnchorLocalPos + LockSetAsideOffset;
                        _cabinetLockPivot.localRotation = LockSetAsideLocalRot * _lockPivotRestLocalRot;
                    }
                    _drawerOpenProgress = 1f;
                    _cabinetDrawerTf.localPosition = _drawerClosedLocalPos + new Vector3(0f, 0f, -DrawerSlideDistance);
                    SetDrawerItemsInteractable(true);
                }
                else
                {
                    SetDrawerItemsInteractable(false);
                }
            }
            else
            {
                if (_cabinetLockTf != null)
                    _cabinetLockTf.gameObject.SetActive(true);
                if (_cabinetLockPivot != null)
                {
                    _cabinetLockPivot.localPosition = _lockPivotRestLocalPos;
                    _cabinetLockPivot.localRotation = _lockPivotRestLocalRot;
                }
                if (_lockedCabinetCol != null)
                    _lockedCabinetCol.enabled = true;
                _drawerOpenProgress = 0f;
                _interactArmCountdown = 0f;
                _cabinetDrawerTf.localPosition = _drawerClosedLocalPos;

                // Keep drawer contents completely inactive & non-interactable while the drawer is closed
                SetDrawerItemsInteractable(false);
                if (_cabinetEnvelopeRoot != null)
                    _cabinetEnvelopeRoot.SetActive(false);
                if (_cabinetRubyRoot != null)
                    _cabinetRubyRoot.SetActive(false);
            }
        }

        /// <summary>
        /// Clones the authentic vanilla 3D Red Letter envelope (<c>Safe Content/RED LETTER UNDERGROUND - doc/Red Envelope</c>,
        /// identical mesh &amp; crimson <c>Bequest_UW Saturated</c> material to the Office Safe) at the exact Office Safe scale
        /// (<c>0.7324</c>) onto the left half of the open filing cabinet drawer tray.
        /// </summary>
        private void SpawnCabinetRedEnvelope(Transform drawerTf)
        {
            var existing = drawerTf.Find("CotR_CabinetRedEnvelope");
            if (existing != null)
            {
                _cabinetEnvelopeRoot = existing.gameObject;
                return;
            }

            GameObject envSrc = null;
            var ug = ExpansionSceneCache.GetUndergroundRoot();
            Transform wtEnv = ug != null
                ? ug.transform.Find("WATCH TOWERS/_CULLABLE Watch Tower/_GAMEPLAY/Safe Content/RED LETTER UNDERGROUND - doc/Red Envelope")
                : null;
            if (wtEnv != null)
                envSrc = wtEnv.gameObject;

            if (envSrc == null)
            {
                var all = Resources.FindObjectsOfTypeAll<Transform>(); // perf-ok: one-shot cached per room placement
                for (int i = 0; i < all.Length; i++)
                {
                    var tr = all[i];
                    if (tr != null && string.Equals(tr.name, "Red Envelope", StringComparison.Ordinal) && tr.GetComponent<MeshFilter>() != null)
                    {
                        envSrc = tr.gameObject;
                        break;
                    }
                }
            }

            if (envSrc == null)
            {
                ExpansionCore.Log.Warning("[InterrogationRoomLogic] Vanilla 'Red Envelope' template not found; cannot spawn cabinet letter.");
                return;
            }

            int roomVisualLayer = drawerTf.gameObject.layer;
            const int NoLightLayer = 27;
            const float OfficeEnvelopeScale = 0.7324f; // Exact vanilla Office Safe Red Letter world scale

            _cabinetEnvelopeRoot = new GameObject("CotR_CabinetRedEnvelope");
            _cabinetEnvelopeRoot.layer = 10;
            _cabinetEnvelopeRoot.transform.SetParent(drawerTf, false);
            _cabinetEnvelopeRoot.transform.localPosition = new Vector3(-2.63f, 0.996f, 3.29f);
            _cabinetEnvelopeRoot.transform.localRotation = Quaternion.Euler(0f, 10f, 0f);
            _cabinetEnvelopeRoot.transform.localScale = Vector3.one * OfficeEnvelopeScale;

            var cloneGo = Object.Instantiate(envSrc, _cabinetEnvelopeRoot.transform, false);
            cloneGo.name = "RedEnvelope_Mesh";
            cloneGo.SetActive(true);
            StripRuntimeScripts(cloneGo);
            cloneGo.transform.localPosition = Vector3.zero;
            cloneGo.transform.localRotation = Quaternion.identity;
            cloneGo.transform.localScale = Vector3.one;
            SetVisualLayers(cloneGo.transform, roomVisualLayer, NoLightLayer);

            // Lift cleanly so bottom face of Envelope Blank rests flush on the tray surface (Y = 0.995)
            var mf = cloneGo.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null)
            {
                float minY = mf.sharedMesh.bounds.min.y;
                if (minY < 0f)
                    cloneGo.transform.localPosition = new Vector3(0f, -minY + 0.002f, 0f);
            }
        }

        /// <summary>
        /// Clones the canonical vanilla Safe golden 4-legged <c>Casing</c> and the real vanilla
        /// <c>GEM CROWN RUBY</c> pickup prefab (with its native Layer-10 facet Spot Light and
        /// native <c>Gem Ruby</c> PlayMakerFSM flight-to-camera pickup animation) at the EXACT
        /// Office Safe proportions (<c>Casing = 0.674, 0.668, 0.8266</c>, <c>Ruby = 0.4977, 0.4789, 0.5344</c>).
        /// </summary>
        private void SpawnCabinetCrownRuby(Transform drawerTf)
        {
            var existing = drawerTf.Find("CotR_CabinetCrownRuby");
            if (existing != null)
            {
                _cabinetRubyRoot = existing.gameObject;
                _cabinetRubyAnchorTf = existing.Find("CrownRubySpawnAnchor");
                if (_cabinetRubyAnchorTf != null && _cabinetRubyAnchorTf.childCount > 0)
                {
                    _cabinetRubyInstance = _cabinetRubyAnchorTf.GetChild(0).gameObject;
                    _cabinetRubyCol = _cabinetRubyInstance.GetComponent<Collider>();
                    _cabinetRubyFsm = _cabinetRubyInstance.GetComponent<PlayMakerFSM>();
                }
                return;
            }

            GameObject casingSrc = null;
            var ug = ExpansionSceneCache.GetUndergroundRoot();
            Transform wtSafe = ug != null
                ? ug.transform.Find("WATCH TOWERS/_CULLABLE Watch Tower/_GAMEPLAY/Safe Content")
                : null;
            if (wtSafe != null)
            {
                Transform cTf = wtSafe.Find("Casing");
                if (cTf != null) casingSrc = cTf.gameObject;
            }
            if (casingSrc == null)
            {
                var terrain = GameObject.Find("/TERRAIN");
                Transform orchardCasing = terrain != null
                    ? terrain.transform.Find("EAST SECTOR/_APPLE ORCHARD/Back Orchard (cull)/Shed Props/GemCasing")
                    : null;
                if (orchardCasing != null) casingSrc = orchardCasing.gameObject;
            }

            var crownRubyPrefab = PlayerInventoryService.FindVanillaPrefabByName("GEM CROWN RUBY");
            if (crownRubyPrefab == null)
            {
                ExpansionCore.Log.Warning("[InterrogationRoomLogic] Canonical vanilla 'GEM CROWN RUBY' prefab not found; cannot spawn cabinet ruby.");
                return;
            }

            int roomVisualLayer = drawerTf.gameObject.layer;
            const int NoLightLayer = 27;

            // Seated flush on the right side of the dark steel drawer tray (Y = 0.995, X = -2.35, Z = 3.29)
            _cabinetRubyRoot = new GameObject("CotR_CabinetCrownRuby");
            _cabinetRubyRoot.layer = roomVisualLayer;
            _cabinetRubyRoot.transform.SetParent(drawerTf, false);
            _cabinetRubyRoot.transform.localPosition = new Vector3(-2.35f, 0.995f, 3.29f);
            _cabinetRubyRoot.transform.localRotation = Quaternion.Euler(0f, -15f, 0f);
            _cabinetRubyRoot.transform.localScale = Vector3.one;

            // 1. Golden 4-legged safe display stand at EXACT Office Safe scale (0.674, 0.668, 0.8266)
            float casingCenterY = 0.025f;
            if (casingSrc != null)
            {
                var casingGo = Object.Instantiate(casingSrc, _cabinetRubyRoot.transform, false);
                casingGo.name = "SafeCasing";
                casingGo.SetActive(true);
                StripRuntimeScripts(casingGo);
                casingGo.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f);
                casingGo.transform.localScale = new Vector3(0.674f, 0.668f, 0.8266f);
                SetVisualLayers(casingGo.transform, roomVisualLayer, NoLightLayer);

                var cMf = casingGo.GetComponent<MeshFilter>();
                if (cMf != null && cMf.sharedMesh != null)
                {
                    Bounds b = cMf.sharedMesh.bounds;
                    Matrix4x4 m = Matrix4x4.TRS(Vector3.zero, casingGo.transform.localRotation, casingGo.transform.localScale);
                    float lowest = float.MaxValue;
                    for (int sx = -1; sx <= 1; sx += 2)
                        for (int sy = -1; sy <= 1; sy += 2)
                            for (int sz = -1; sz <= 1; sz += 2)
                            {
                                Vector3 pt = m.MultiplyPoint3x4(b.center + new Vector3(sx * b.extents.x, sy * b.extents.y, sz * b.extents.z));
                                if (pt.y < lowest) lowest = pt.y;
                            }
                    if (lowest < float.MaxValue) casingCenterY = -lowest + 0.001f;
                }
                casingGo.transform.localPosition = new Vector3(0f, casingCenterY, 0f);
            }

            // 2. Parent anchor matching Office Safe's `CROWN RUBY SPWN` scale (0.4977, 0.4789, 0.5344) and -0.010m seating offset.
            //    Hosting the real vanilla `GEM CROWN RUBY` prefab as a child preserves exact Office scale even after
            //    the prefab's `Size Reset` FSM state runs, while keeping its native Layer-10 Spot Light (range 0.11)
            //    and native `Gem Ruby` PlayMakerFSM flight-to-camera pickup animation & +1 Gem grant!
            var anchorGo = new GameObject("CrownRubySpawnAnchor");
            anchorGo.layer = 10;
            anchorGo.transform.SetParent(_cabinetRubyRoot.transform, false);
            anchorGo.transform.localPosition = new Vector3(0f, casingCenterY - 0.010f, 0f);
            anchorGo.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f);
            anchorGo.transform.localScale = new Vector3(0.4977f, 0.4789f, 0.5344f);
            _cabinetRubyAnchorTf = anchorGo.transform;

            if (!_rubyPickedUpToday)
            {
                var rubyGo = Object.Instantiate(crownRubyPrefab, _cabinetRubyAnchorTf, false);
                rubyGo.name = "CotR_InterrogationCrownRuby";
                rubyGo.transform.localPosition = Vector3.zero;
                rubyGo.transform.localRotation = Quaternion.identity;
                rubyGo.transform.localScale = Vector3.one;

                // Disable collider & PlayMakerFSM until the drawer is completely open
                _cabinetRubyCol = rubyGo.GetComponent<Collider>();
                _cabinetRubyFsm = rubyGo.GetComponent<PlayMakerFSM>();
                if (_cabinetRubyCol != null) _cabinetRubyCol.enabled = false;
                if (_cabinetRubyFsm != null) _cabinetRubyFsm.enabled = false;

                rubyGo.SetActive(true);
                _cabinetRubyInstance = rubyGo;
            }
        }

        private static void ParentOutlineSiblings(Transform cullable, string partStem, Transform targetParent)
        {
            if (cullable == null || targetParent == null || string.IsNullOrEmpty(partStem)) return;
            var outTf = cullable.Find($"OUT_Custom {partStem}");
            if (outTf != null) outTf.SetParent(targetParent, worldPositionStays: true);
            var inkTf = cullable.Find($"INK_Custom {partStem}");
            if (inkTf != null) inkTf.SetParent(targetParent, worldPositionStays: true);
        }

        private static void StripRuntimeScripts(GameObject root)
        {
            if (root == null) return;
            var fsms = root.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++)
                if (fsms[i] != null) Object.Destroy(fsms[i]);
            var cols = root.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++)
                if (cols[i] != null) Object.Destroy(cols[i]);
            var lights = root.GetComponentsInChildren<Light>(true);
            for (int i = 0; i < lights.Length; i++)
                if (lights[i] != null) Object.Destroy(lights[i]);
        }

        private static void SetVisualLayers(Transform root, int visualLayer, int outlineLayer)
        {
            var tfs = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < tfs.Length; i++)
            {
                var t = tfs[i];
                if (t == null) continue;
                bool isOut = t.name != null && t.name.StartsWith("OUT_", StringComparison.OrdinalIgnoreCase);
                t.gameObject.layer = isOut ? outlineLayer : visualLayer;
            }
            var mrs = root.GetComponentsInChildren<MeshRenderer>(true);
            for (int i = 0; i < mrs.Length; i++)
            {
                var mr = mrs[i];
                if (mr == null) continue;
                mr.enabled = true;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;
            }
        }

        private void OpenCabinetPadlock()
        {
            if (IsCabinetUnlocked || _animatingUnlock || _padlockUi.IsOpen)
                return;

            if (!_padlockUi.Open(TriggerWorldCabinetOpen))
            {
                // Fallback only if vanilla Orchard Lock template is unavailable
                ExpansionSaveState.Current.InterrogationCabinetUnlocked = true;
                ExpansionSaveState.Save();
                TriggerWorldCabinetOpen();
            }
        }

        private void TriggerWorldCabinetOpen()
        {
            if (_cabinetDrawerTf == null)
            {
                // Fallback if triggered outside the Interrogation Room (e.g. debug helper)
                OpenRedLetter8FromCabinet();
                return;
            }

            _animatingUnlock = true;
            _lockUnhookSfxPlayed = false;
            _lockSettleSfxPlayed = false;
            _drawerSlideSfxPlayed = false;
            _worldAnimTimer = 0f;
            _drawerOpenProgress = 0f;
            _interactArmCountdown = 0f;
            if (_lockedCabinetCol != null)
                _lockedCabinetCol.enabled = false;

            // Show drawer contents visually as the drawer glides out, but keep colliders & ruby FSM disabled
            // until the drawer finishes sliding open + post-open settle delay!
            SetDrawerItemsInteractable(false);
            if (_cabinetEnvelopeRoot != null)
                _cabinetEnvelopeRoot.SetActive(true);
            if (_cabinetRubyRoot != null)
                _cabinetRubyRoot.SetActive(true);

            ExpansionCore.DebugInfo("[InterrogationRoomLogic] Cabinet unlocked — dropping lock bar and sliding 3rd drawer open!");
        }

        private void OnVanillaCabinetRubyPickedUp()
        {
            if (_rubyPickedUpToday) return;
            _rubyPickedUpToday = true;
            _rubyPostPickupCleanupTimer = 1.4f;

            if (ExpansionSaveState.Current.ClaimedExpansionRedRubies == null)
                ExpansionSaveState.Current.ClaimedExpansionRedRubies = new System.Collections.Generic.List<string>();
            if (!ExpansionSaveState.Current.ClaimedExpansionRedRubies.Contains(CabinetRubyId))
            {
                ExpansionSaveState.Current.ClaimedExpansionRedRubies.Add(CabinetRubyId);
                ExpansionSaveState.Save();
            }

            // When picked up via the real vanilla GEM CROWN RUBY FSM, ExpandedChessManager's unified
            // Click/State 2 hook records the pickup and suppresses spendable Gem gain during Red King.
            // Only report directly here if the ruby was picked up via a non-FSM fallback path.
            if (!ExpandedChessManager.HasPendingCrownRubyPickup(_cabinetRubyInstance))
                ExpandedChessManager.NotifyRedRubyPickedUpToday(CabinetRubyId);
            ExpansionCore.DebugInfo($"[InterrogationRoomLogic] Picked up missing Orindian Crown Ruby #8 via vanilla GEM CROWN RUBY pickup ('{CabinetRubyId}', today={ExpandedChessManager.CountRubiesPickedUpToday()}/8).");
        }

#if DEBUG
        private static InterrogationRoomLogic _debugInstance;
        internal static void DebugOpenPadlock() => _padlockUi.Open(() => _debugInstance?.TriggerWorldCabinetOpen());
        internal static void DebugSetPadlockDigits(int a, int b, int c, int d, bool submit = false) =>
            _padlockUi.DebugSetDigits(a, b, c, d, submit);
        internal static string DebugPadlockPointerAt(float normX, float normY, bool click) =>
            _padlockUi.DebugPointerAt(normX, normY, click);
        internal static void DebugPickupCabinetRuby()
        {
            if (_debugInstance == null) return;
            if (_debugInstance._cabinetRubyFsm != null && _debugInstance._cabinetRubyFsm.enabled)
                _debugInstance._cabinetRubyFsm.SendEvent("click");
            else
                _debugInstance.OnVanillaCabinetRubyPickedUp();
        }
        internal static void DebugSetCabinetUnlocked(bool unlocked)
        {
            ExpansionSaveState.Current.InterrogationCabinetUnlocked = unlocked;
            ExpansionSaveState.Save();
            _debugInstance?.SyncCabinetVisualState();
        }
#endif


        private const string RedLetter8DocName = "CotR_Interrogation_RedLetter8 - doc";
        private const string MargleJournalDocName = "CotR_Interrogation_MargleJournal - doc";
        private const string SummonsNoticeDocName = "CotR_Interrogation_SummonsNotice - doc";
        private const string MargleMadnessDocName = "CotR_Interrogation_MargleMadness - doc";
        private const string ANewClueDocName = "CotR_Interrogation_ANewClue - doc";

        public static void OpenRedLetter8()
        {
            string[] pages =
            {
                "Baron Sinclair,\n\n" +
                "Forgive the ink and the haste; Randolph informs me the terminals remain sealed, and I would not " +
                "trust a single wire beneath this house even if they were not.\n\n" +
                "We are all accounted for below the water. The detective came and went from the Library on the " +
                "third without suspecting how thin the floor was beneath his boots. For that, and for the quiet " +
                "courage it took to let us rehearse beneath your roof, you have a debt none of us can repay.",

                "The Crown itself is safe - we have already pried " +
                "the eight rubies from their setting so the whole can never be rule over us again. " +
                "Keep them scattered and safe, Herbert - until we find a way to destroy them.\n\n" +
                "<i>Marigold</i> was adamant that we set stones of blue in the crown. An awkward way to apologize to her son, I suspect.\n\n" +
                "Should the Guard come knocking again, remember that you know nothing of <i>Paul Withers</i>, and that " +
                "playing the fool keeps us all safe. May we meet again under bluer skies.\n\n" +
                "                                        - P. W."
            };

            var uiDoc = NativeDocumentHelper.CreateRedLetter(
                RedLetter8DocName,
                envelopeNumeral: "3",
                page1DateHeader: "Sept. 5, 1987",
                pageBodies: pages,
                magnifiedSecrets: null);

            if (uiDoc == null || !NativeDocumentHelper.OpenVirtualDocument(RedLetter8DocName, closeBlueprintMenuFirst: true))
                ExpansionCore.Log.Warning("[InterrogationRoomLogic] Could not open native 3D document for Red Letter #3.");
        }

        public static void OpenMargleJournal()
        {
            string[] pages =
            {
                "CASE FILE 87-0221 - MARIGOLD / ROYAL MUSEUM CROWN\n" +
                "December 1992  |  Reddington Bureau\n\n" +
                "Six years of cold ink, and the first crack comes from a drunk gardener.\n\n" +
                "The constables brought in one Denny Revane last week - formerly of Mt. Holly Estate, dismissed " +
                "in March for moonshining and misconduct. They caught him trying to fence a cut ruby matching the " +
                "Royal Museum's missing Orindian Crown. Under questioning, Revane admitted he stole two of the eight " +
                "stones from Baron Sinclair's private quarters in August of '91, sold the first in Reddington this " +
                "past summer, and kept the second until now.\n\n" +
                "He also claims he lifted eight incriminating letters from the same room, returned most for hush " +
                "money, and left one hidden out in the Orchard. The Bureau Chief refuses a manor warrant on a sacked " +
                "servant's word. Still, Revane confirms what I suspected in '87: Mary Jones is alive, and went south to Eraja.",

                "ERAJA DISPATCH - OUTCOME: BLOCKED\n" +
                "September 1993  |  Southern Border / Eraja\n\n" +
                "Four months wasted in the rain.\n\n" +
                "We located her trail south of Fjaerstrom, and the two resurfaced rubies gave us every reason to " +
                "move. Yet the moment we pressed the local magistrate for an arrest order, the doors shut in our " +
                "faces. Two Erajan noble houses intervened directly through the Foreign Ministry - citing diplomatic " +
                "asylum and demanding sworn, authenticated physical proof linking Mary Jones to the Royal Museum theft.\n\n" +
                "A disgraced groundskeeper's hearsay is nothing to them. Without a document in hand - and a witness " +
                "of standing willing to swear to its authenticity - Eraja will shield her indefinitely.\n\n" +
                "I am returning north to Reddington. Outbuildings beyond the manor wall require no seal from the " +
                "Lord Magistrate. I will inspect the Orchard myself.",

                "EXHIBIT III RECOVERED - SUMMONS ISSUED\n" +
                "October 6, 1993  |  Reddington Bureau\n\n" +
                "Revane was not lying.\n\n" +
                "Tucked inside the Orchard shed I found the missing third envelope - unmistakably the work of Philip " +
                "White (we still hold his intake statement from November '86), addressed directly to Baron Herbert " +
                "Sinclair. It confirms Sinclair harbored the heist cell beneath Mt. Holly and took custody of the " +
                "Crown's eight rubies.\n\n" +
                "It is more than enough to compel the Baron to sit across from me. Yet White was careful: he calls " +
                "Mary only 'M.' and 'Marigold.' Erajan lawyers will call it a hearsay without Herbert Sinclair's " +
                "signed confession authenticating the letter and implicating his niece.\n\n" +
                "Under the Noble Privilege Act, a sitting Baron must be granted one full month's formal notice. I " +
                "served the writ this morning - October 6.\n\n" +
                "In a month from now, Baron Sinclair sits under this lamp.",

                "CASE STATUS: SUSPENDED\n" +
                "Final Entry\n\n" +
                "He beat me by forty-eight hours.\n\n" +
                "Word reached the Bureau yesterday that Baron Herbert S. Sinclair died in the early hours of " +
                "November 4, was buried on the fifth, and that his house manager evacuated the entire today - " +
                "the exact day of his summons. The estate physician calls it heart failure, citing his age. " +
                "I know better. His solicitors finalized a revised will on October 7, the day after I " +
                "served my writ.\n\n" +
                "He knew he had thirty days. He spent them finishing whatever labyrinth he built for the boy, and " +
                "then closed the door permanently so I could never force a word from him about Mary.\n\n" +
                "The Bureau Chief will probably have my badge for this. Just in case - I'll keep the letter and ruby " +
                "safe here so that some young upstart doesn't inherit all my work on the case. "
            };

            var uiDoc = NativeDocumentHelper.CreateMultiPageLetter(
                MargleJournalDocName,
                pages,
                magnifiedSecrets: null,
                magFov: 10.0f,
                includeLetterheadOnPage1: false,
                envelopeCoverText: "CASE FILE 87-0221\nDet. Bon Margle",
                hideEnvelopeStamp: true,
                preferredFontHint: "typewriter_neat",
                fontSizeScale: 0.85f,
                paperTint: new Color(0.93f, 0.90f, 0.84f, 1f),
                envelopeTint: new Color(0.54f, 0.48f, 0.42f, 1f),
                inkColor: new Color(0.11f, 0.09f, 0.08f, 1f));

            if (uiDoc == null || !NativeDocumentHelper.OpenVirtualDocument(MargleJournalDocName, closeBlueprintMenuFirst: true))
                ExpansionCore.Log.Warning("[InterrogationRoomLogic] Could not open native 3D document for Margle Journal.");
        }

        public static void OpenSummonsNotice()
        {
            string[] pages =
            {
                "FENN ARIES SECURITY BUREAU - OFFICE OF THE RED GUARD\n" +
                "WRIT OF NOBLE SUMMONS & COMPULSORY INTERROGATION\n\n" +
                "Date of Issue: October 6, 1993\n" +
                "Addressed To: Baron Herbert S. Sinclair, Mt. Holly Estate\n" +
                "(Thirty [30] Days Statutory Notice - Noble Privilege Act)\n" +
                "Presiding Officer: Detective Bon Margle, Special Investigations\n\n" +
                "RE: ROYAL MUSEUM OF FENN (CASE #87-0221) - HARBORING OF FUGITIVES & POSSESSION OF CROWN PROPERTY\n\n" +
                "By authority of the Central Security Directorate, you are hereby commanded to present yourself at " +
                "the Reddington Bureau Interrogation Chambers a month hence, to answer " +
                "under oath regarding seized correspondence (Exhibit III) recovered from Mt. Holly Estate grounds " +
                "and testimony pertaining to the September 2, 1987 theft of the Crown of Orindia.\n\n" +
                "Failure to appear on the appointed date shall constitute forfeiture of noble immunity and immediate " +
                "seizure of Mt. Holly Estate and its holdings.\n\n" +
                "Signed: Det. B. Margle\n" +
                "<i>[DECEASED PRIOR TO APPEARANCE - FILE SEALED]</i>"
            };

            var uiDoc = NativeDocumentHelper.CreateMultiPageLetter(
                SummonsNoticeDocName,
                pages,
                magnifiedSecrets: null,
                magFov: 10.0f,
                includeLetterheadOnPage1: false,
                envelopeCoverText: "WRIT OF NOBLE SUMMONS\nOct 6, 1993",
                hideEnvelopeStamp: true,
                preferredFontHint: "typewriter_neat",
                fontSizeScale: 0.78f,
                paperTint: new Color(0.95f, 0.92f, 0.87f, 1f),
                envelopeTint: new Color(0.78f, 0.34f, 0.32f, 1f),
                inkColor: new Color(0.16f, 0.05f, 0.05f, 1f));

            if (uiDoc == null || !NativeDocumentHelper.OpenVirtualDocument(SummonsNoticeDocName, closeBlueprintMenuFirst: true))
                ExpansionCore.Log.Warning("[InterrogationRoomLogic] Could not open native 3D document for Summons Notice.");
        }

        public static void OpenMargleMadnessNotes()
        {
            string[] pages =
            {
                "Bought three copies at Reddington Bookshop. Tore one apart to pin the spreads side by side. " +
                "The detective in the illustrations wears MY coat, MY hat, and carries a directory missing " +
                "twenty-two rooms. She is laughing at me in paperback.\n\n" +
                "Cross-checked the Suspect List against Central Registry: Bo Lee, Christoph Clarke, Charles Riscal, " +
                "Sandra Dillon, Frond Mayford, Richard Scott, Rose Bali. ZERO records. NOT ONE OF THEM EXISTS.\n\n" +
                "WHO IS BO LEE?! Why are twelve-year-olds on a royal heist suspect list?! " +
                "One page says 'the suspect is minor.' Another says 'major.' WHICH ONE IS IT?!",

                "CIPHER ATTEMPT #14  (03:40 a.m. - Third Pot of Coffee)\n\n" +
                "MERRY / MARY. GATES / GAITS. RIGHT / WRITE. Homophones in a children's picture book?! " +
                "I have twenty years in Special Investigations and I am reading nursery rhymes with a " +
                "magnifying glass at three in the morning.\n\n" +
                "Route 8. Stop. Keep Left. To Tanner Fork. Dead End. X-Y-Z-A-B-C. Draft the sixes? " +
                "I pinned every ripped page to the north wall and tied red twine between every matching word " +
                "until the spool ran dry. The Bureau Chief looked through the observation glass, shook his head, " +
                "and confiscated my spare red pencils.\n\n" +
                "I know she hid the answer in plain sight. Every corner in that house points back to this book.",

                "If I had a new clue I'd know what to do.\n" +
                "If I had a new clue I'd know what to do.\n" +
                "If I had a new clue I'd know what to do.\n" +
                "if i had a new clue i'd know what to do\n" +
                "IF I HAD A NEW CLUE I'D KNOW WHAT TO DO\n" +
                "IF I HAD A NEW CLUE I'D KNOW WHAT TO DO!!\n\n" +
                "CHECK THE SIGNS. CHECK THE CORNERS. CHECK THE BOOKS.\n" +
                "THERE IS NO BO LEE. THERE IS NO TANNER FORK.\n" +
                "THE DETECTIVE IN THE BOOK NEVER SOLVES IT EITHER.\n\n" +
                "If I had a new clue... I'd know what to do."
            };

            var uiDoc = NativeDocumentHelper.CreateMultiPageLetter(
                MargleMadnessDocName,
                pages,
                magnifiedSecrets: null,
                magFov: 10.0f,
                includeLetterheadOnPage1: false,
                envelopeCoverText: null,
                hideEnvelopeStamp: true,
                preferredFontHint: "margle",
                fontSizeScale: 0.90f,
                paperTint: new Color(0.95f, 0.91f, 0.75f, 1f),
                inkColor: new Color(0.18f, 0.05f, 0.05f, 1f));

            if (uiDoc == null || !NativeDocumentHelper.OpenVirtualDocument(MargleMadnessDocName, closeBlueprintMenuFirst: true))
                ExpansionCore.Log.Warning("[InterrogationRoomLogic] Could not open native 3D document for Margle Madness Notes.");
        }

        public static void OpenANewClueBook()
        {
            var uiDoc = NativeDocumentHelper.CreateANewClueCopy(ANewClueDocName, stripLibraryCheckout: true);
            if (uiDoc == null || !NativeDocumentHelper.OpenVirtualDocument(ANewClueDocName, closeBlueprintMenuFirst: true))
                ExpansionCore.Log.Warning($"[InterrogationRoomLogic] Could not open Interrogation Room copy '{ANewClueDocName}'.");
        }

        private void OnRedLetter8Clicked(RoomContext ctx)
        {
            try
            {
                if (!IsCabinetUnlocked)
                {
                    OpenCabinetPadlock();
                    return;
                }

                OpenRedLetter8FromCabinet();
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[InterrogationRoomLogic] OnRedLetter8Clicked failed: {ex}");
            }
        }

        private static void OpenRedLetter8FromCabinet()
        {
            try
            {
                bool firstRead = !ExpansionSaveState.Current.EighthRedLetterRead;
                ExpansionSaveState.Current.EighthRedLetterRead = true;
                ExpansionSaveState.Save();

                ExpansionAudioService.PlayOneShot2D("Paper (MAP) UP 1", 0.50f, 1.0f, MixerBus.Gameplay);
                if (firstRead && ExpansionAudioService.EnsureBlackbridgeOpenRevived())
                {
                    ExpansionAudioService.PlayVanillaGroup("Under the Blackbridge Open", fadeIn: 2.0f, oncePerDay: false);
                    ExpansionAudioService.SetEvolvingLevel("Under the Blackbridge Open", 2);
                }

                SigilUiController.RegisterEighthRedEnvelopeCallback(OpenRedLetter8);
                OpenRedLetter8();

                ExpansionCore.DebugInfo($"[InterrogationRoomLogic] Opened 8th Red Letter (firstRead={firstRead}).");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[InterrogationRoomLogic] OpenRedLetter8FromCabinet failed: {ex}");
            }
        }

        private void OnMargleJournalClicked(RoomContext ctx)
        {
            try
            {
                ExpansionAudioService.PlayOneShot2D("Paper (MAP) UP 1", 0.50f, 1.0f, MixerBus.Gameplay);
                if (!ExpansionSaveState.Current.EighthRedLetterRead && ExpansionAudioService.EnsureBlackbridgeOpenRevived())
                    ExpansionAudioService.SetEvolvingLevel("Under the Blackbridge Open", 1);
                OpenMargleJournal();
                ExpansionCore.DebugInfo("[InterrogationRoomLogic] Opened Detective Bon Margle's Case Journal.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[InterrogationRoomLogic] OnMargleJournalClicked failed: {ex}");
            }
        }

        private void OnSummonsNoticeClicked(RoomContext ctx)
        {
            try
            {
                ExpansionAudioService.PlayOneShot2D("Page Up 2", 0.50f, 1.0f, MixerBus.Gameplay);
                OpenSummonsNotice();
                ExpansionCore.DebugInfo("[InterrogationRoomLogic] Opened Oct 6, 1993 Notice of Interrogation.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[InterrogationRoomLogic] OnSummonsNoticeClicked failed: {ex}");
            }
        }

        private void OnMargleMadnessClicked(RoomContext ctx)
        {
            try
            {
                ExpansionAudioService.PlayOneShot2D("Page Up 2", 0.50f, 1.0f, MixerBus.Gameplay);
                OpenMargleMadnessNotes();
                ExpansionCore.DebugInfo("[InterrogationRoomLogic] Opened Detective Bon Margle's 'A New Clue' marginalia notes.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[InterrogationRoomLogic] OnMargleMadnessClicked failed: {ex}");
            }
        }

        private void OnANewClueClicked(RoomContext ctx)
        {
            try
            {
                OpenANewClueBook();
                ExpansionCore.DebugInfo("[InterrogationRoomLogic] Opened Interrogation Room copy of 'A NEW CLUE' from desk.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[InterrogationRoomLogic] OnANewClueClicked failed: {ex}");
            }
        }
    }
}
