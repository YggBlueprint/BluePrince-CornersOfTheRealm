using System;
using BluePrinceRooms;
using Il2Cpp;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    public sealed partial class ReddingtonZoneController : IExpansionModule
    {
        // ====================================================================
        // Valet's Estate Upstairs Study Puzzle — "The Valet's Walk Home" (3-2-4-8)
        //
        // 100% self-contained inside the Village of Reddington (solvable on Visit 1):
        //   1. Market Square Umbrella Signboard  -> 3 brass raindrops
        //   2. East High Street Synka Co. Works  -> 2 towering iron smokestacks
        //   3. Stepped Alley Village Noticeboard -> 5 flyers minus 1 crimson Ruffington Press broadside = 4
        //   4. Valet East Gatepost Brass Mailbox -> Envelope addressed to No. 8, Upper Alley = 8
        //
        // Hardware & Diegetic Payoff:
        //   - Four tactile 3D brass number wheels (0-9) + brass drawer pull mounted cleanly
        //     on Hartley's upstairs Desk Stationery Cabinet (X=+2.815, Y=9.88, Z=+60.34).
        //   - Three native 3D readable documents (NativeDocumentHelper):
        //       * Upstairs Open Desk Journal (Hartley's Oct 29 note + Herbert's 4-stop verse)
        //       * Valet Gatepost Brass Mailbox Envelope (Herbert's Nov 1 letter to No. 8)
        //       * Courtyard Stone Bench Open Pocketbook (Hartley's atmospheric valet jottings)
        //     (The Mainway Village Noticeboard is read directly in-world from its crisp 2D card texture.)
        //   - Solving (3-2-4-8) unlocks & slides open the walnut lower drawer with native SFX,
        //     and reveals the sculpted 3D Reddington Valet Kit Travel Patch (+1 permanent
        //     Travel Memento slot + Entrance Hall backpack patch + Reddington Herald headline).
        // ====================================================================

        private const string ValetPuzzleHoverCursorKey = "Reddington.ValetPuzzle";

        private const string DocNameDeskJournal     = "CotR_Reddington_DeskJournal - doc";
        private const string DocNameGateMailbox     = "CotR_Reddington_GateMailbox - doc";
        private const string DocNameBenchPocketbook = "CotR_Reddington_BenchPocketbook - doc";

        private static readonly int[] ValetSolutionDigits = { 3, 2, 4, 8 };

        // Left-to-right Z positions when standing at Hartley's desk facing East (+X):
        // Facing +X means Left = +Z (North) and Right = -Z (South), matching valet_lock_escutcheon.obj (9.2cm pitch).
        private static readonly float[] ValetWheelLocalZs = { +60.478f, +60.386f, +60.294f, +60.202f };
        private static readonly string[] ValetWheelRoman = { "I", "II", "III", "IV" };

        private const string ValetEscutcheonObjRes   = "BluePrinceExpansion.Props.valet_lock_escutcheon.obj";
        private const string ValetWheelObjRes        = "BluePrinceExpansion.Props.valet_lock_wheel.obj";
        private const string ValetDeskDrawerObjRes   = "BluePrinceExpansion.Props.valet_desk_drawer.obj";
        private const string ValetDrawerHandleObjRes = "BluePrinceExpansion.Props.valet_drawer_handle.obj";
        private const string ValetGateShieldObjRes   = "BluePrinceExpansion.Props.valet_gatepost_shield.obj";
        private const string ValetGateMailboxObjRes  = "BluePrinceExpansion.Props.valet_gatepost_mailbox.obj";
        private const string ValetGateLetterObjRes   = "BluePrinceExpansion.Props.valet_gatepost_letter.obj";

        private static readonly Vector3 DeskCabinetFrontPos  = new Vector3(+2.798f, 9.884f, +60.340f);
        private static readonly Vector3 DrawerClosedLocalPos = new Vector3(+2.830f, 9.804f, +60.340f);
        private static readonly Vector3 DrawerOpenLocalPos   = new Vector3(+2.580f, 9.804f, +60.340f);
        // Tilt the 10-sided brass drum up by 24 deg so the active digit faces straight toward a standing player's eye
        private const float WheelAngleOffsetDeg = -24f;

        // Cached per-day puzzle state & scene references
        private readonly int[] _valetDigits = new int[4];
        private readonly float[] _wheelCurrentAngles = new float[4];
        private readonly float[] _wheelTargetAngles = new float[4];
        private readonly Collider[] _wheelCols = new Collider[4];
        private readonly Transform[] _wheelDrumTfs = new Transform[4];

        private GameObject _valetPuzzleRoot;
        private Transform _slidingDrawerTf;
        private Transform _drawerHandleTf;
        private Collider _drawerHandleCol;
        private GameObject _drawerPatchGo;
        private Collider _drawerPatchCol;

        private Collider _mailboxTriggerCol;
        private Collider _pocketbookTriggerCol;
        private Collider _deskJournalTriggerCol;

        private bool _valetDrawerUnlocked;
        private float _drawerOpenProgress;
        private float _drawerHandleTugTimer;
        private float _autoUnlockSettleAt = -1f;
        private bool _valetPatchSpawnedInDrawer;
        private bool _valetDocsPrebuilt;
        private static TMP_FontAsset _cachedBrassFont;

        // ====================================================================
        // Lifecycle & Cleanup
        // ====================================================================

        private void ResetValetPuzzleForNewDay()
        {
            CleanupValetPuzzleDayObjects();

            bool alreadySolved = ExpansionSaveState.Current.ReddingtonValetMementoSlotUnlocked;
            for (int i = 0; i < 4; i++)
            {
                int d = alreadySolved ? ValetSolutionDigits[i] : 0;
                _valetDigits[i] = d;
                _wheelCurrentAngles[i] = d * 36f + WheelAngleOffsetDeg;
                _wheelTargetAngles[i] = d * 36f + WheelAngleOffsetDeg;
            }
            _valetDrawerUnlocked = alreadySolved;
            _drawerOpenProgress = alreadySolved ? 1f : 0f;
            _drawerHandleTugTimer = 0f;
            _autoUnlockSettleAt = -1f;
            _valetPatchSpawnedInDrawer = false;
            _valetDocsPrebuilt = false;
        }

        private void CleanupValetPuzzleDayObjects()
        {
            NativeBlueprintUi.SetWorldHoverCursor(ValetPuzzleHoverCursorKey, false);

            _valetPuzzleRoot = null;
            _slidingDrawerTf = null;
            _drawerHandleTf = null;
            _drawerHandleCol = null;
            _drawerPatchGo = null;
            _drawerPatchCol = null;
            _mailboxTriggerCol = null;
            _pocketbookTriggerCol = null;
            _deskJournalTriggerCol = null;
            _valetPatchSpawnedInDrawer = false;
            _valetDocsPrebuilt = false;

            for (int i = 0; i < 4; i++)
            {
                _wheelCols[i] = null;
                _wheelDrumTfs[i] = null;
            }
        }

        // ====================================================================
        // 3D Desk Brass Combination Lock, Sliding Drawer & Village Document Triggers
        // ====================================================================

        private void BuildValetPuzzleObjects(Transform zoneRoot, Transform valetRoot, Material masterMat)
        {
            if (zoneRoot == null || valetRoot == null) return;

            // Preload the sculpted Reddington Travel Patch asynchronously while player climbs up from Market Square
            TravelMementoDisplay.PreloadSculptedPropAsync(ValetClaspController.SilverClaspResource, 0.0008f);

            _valetPuzzleRoot = new GameObject("Reddington_ValetPuzzle");
            _valetPuzzleRoot.transform.SetParent(valetRoot, false);

            BuildVillageDocumentTriggers(_valetPuzzleRoot.transform);
            BuildGatepostHeroProps(_valetPuzzleRoot.transform, masterMat);
            BuildDeskCabinetLockAndDrawer(_valetPuzzleRoot.transform, masterMat);
        }

        private void BuildGatepostHeroProps(Transform valetParent, Material masterMat)
        {
            Material master = masterMat ?? FindBequestMasterMaterial();
            EnsureOutlineMaterial();

            var gateRoot = new GameObject("Gatepost_HeroProps");
            gateRoot.transform.SetParent(valetParent, false);

            // Right Gatepost South face sits at X=+2.15, Z=+43.76 (y_gate 44.20 - half pillar 0.44), ground Y=5.20.
            // 1. Canonical Tier-4 Sinclair Heraldic Shield (above mailbox, center Y=7.30 = Z_VALET_YARD + 2.10)
            var shieldGo = TravelMementoDisplay.SpawnSculptedPropLocal(
                "Gatepost_SinclairShield",
                ValetGateShieldObjRes,
                gateRoot.transform,
                new Vector3(+2.15f, 7.30f, +43.76f),
                Quaternion.identity,
                master,
                _outlineMat,
                outlineThickness: 0.0018f,
                colliderSize: Vector3.zero,
                colliderCenter: Vector3.zero);
            CalibrateGatepostProp(shieldGo);

            // 2. Sculpted Edwardian Brass & Wrought-Iron Wall Mailbox (center Y=6.55 -> bottom corbels at 6.30 clear 6.26 stone parapet!)
            var mailboxGo = TravelMementoDisplay.SpawnSculptedPropLocal(
                "Gatepost_BrassMailbox",
                ValetGateMailboxObjRes,
                gateRoot.transform,
                new Vector3(+2.15f, 6.55f, +43.76f),
                Quaternion.identity,
                master,
                _outlineMat,
                outlineThickness: 0.0020f,
                colliderSize: Vector3.zero,
                colliderCenter: Vector3.zero);
            CalibrateGatepostProp(mailboxGo);

            // 3. Organically Puffed & Wax-Sealed Cream Envelope emerging cleanly from the recessed mail slot!
            var letterGo = TravelMementoDisplay.SpawnSculptedPropLocal(
                "Gatepost_SealedEnvelope",
                ValetGateLetterObjRes,
                gateRoot.transform,
                new Vector3(+2.170f, 6.820f, +43.642f),
                Quaternion.Euler(-13f, -3f, -12f),
                master,
                _outlineMat,
                outlineThickness: 0.0010f,
                colliderSize: Vector3.zero,
                colliderCenter: Vector3.zero);
            CalibrateGatepostProp(letterGo);
        }

        private static void CalibrateGatepostProp(GameObject go)
        {
            if (go == null) return;
            var mrs = go.GetComponentsInChildren<MeshRenderer>(true);
            for (int i = 0; i < mrs.Length; i++)
            {
                var mr = mrs[i];
                if (mr == null) continue;
                mr.lightProbeUsage = LightProbeUsage.Off;
                mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                var mats = mr.sharedMaterials;
                if (mats == null) continue;
                for (int j = 0; j < mats.Length; j++)
                {
                    var m = mats[j];
                    if (m == null) continue;
                    if (m.HasProperty("_RampOffset")) m.SetFloat("_RampOffset", 0f);
                    if (m.HasProperty("_OpacityHashes")) m.SetFloat("_OpacityHashes", 0f);
                    if (m.HasProperty("_SpecularOpacity"))
                    {
                        string mn = m.name ?? string.Empty;
                        if (mn.IndexOf("paper", StringComparison.OrdinalIgnoreCase) >= 0)
                            m.SetFloat("_SpecularOpacity", 0.000f);
                        else if (mn.IndexOf("dial", StringComparison.OrdinalIgnoreCase) >= 0)
                            m.SetFloat("_SpecularOpacity", 0.012f);
                        else if (mn.IndexOf("wax", StringComparison.OrdinalIgnoreCase) >= 0)
                            m.SetFloat("_SpecularOpacity", 0.085f);
                        else if (mn.IndexOf("iron", StringComparison.OrdinalIgnoreCase) >= 0)
                            m.SetFloat("_SpecularOpacity", 0.028f);
                        else if (mn.IndexOf("brass", StringComparison.OrdinalIgnoreCase) >= 0)
                            m.SetFloat("_SpecularOpacity", 0.045f);
                    }
                }
            }
        }

        private void BuildVillageDocumentTriggers(Transform valetParent)
        {
            // 1. Valet East Gatepost Brass Mailbox + Wax-Sealed Cream Envelope (+2.15, 6.65, +43.62 in valetRoot local space)
            _mailboxTriggerCol = CreateTriggerZone(
                valetParent,
                "CotR_Reddington_GateMailbox",
                new Vector3(+2.15f, 6.65f, +43.62f),
                new Vector3(0.56f, 0.72f, 0.42f),
                Vector3.zero);
            RegisterValetInteractable(_mailboxTriggerCol, () => OpenValetPuzzleDocument(DocNameGateMailbox), hoverCursorIndex: BluePrinceFramework.UI.CursorArbitrator.CursorInspectEye);

            // 2. Courtyard Stone Bench Open Leather Pocketbook (-1.14, 5.95, +51.30 in valetRoot local space)
            _pocketbookTriggerCol = CreateTriggerZone(
                valetParent,
                "CotR_Reddington_BenchPocketbook",
                new Vector3(-1.14f, 5.95f, +51.30f),
                new Vector3(0.50f, 0.24f, 0.42f),
                new Vector3(0f, 26f, 0f));
            RegisterValetInteractable(_pocketbookTriggerCol, () => OpenValetPuzzleDocument(DocNameBenchPocketbook), hoverCursorIndex: BluePrinceFramework.UI.CursorArbitrator.CursorInspectEye);

            // 3. Upstairs Study Desk Open Leather Journal (+2.76, 9.79, +61.14 in valetRoot local space — clear of Stationery Cabinet!)
            _deskJournalTriggerCol = CreateTriggerZone(
                valetParent,
                "CotR_Reddington_DeskJournal",
                new Vector3(+2.76f, 9.79f, +61.14f),
                new Vector3(0.42f, 0.16f, 0.48f),
                Vector3.zero);
            RegisterValetInteractable(_deskJournalTriggerCol, () => OpenValetPuzzleDocument(DocNameDeskJournal), canInteract: IsPlayerInValetStudyRoom, hoverCursorIndex: BluePrinceFramework.UI.CursorArbitrator.CursorInspectEye);
        }

        private bool IsPlayerInValetStudyRoom()
        {
            var cam = ExpansionSceneCache.GetPlayerCamera();
            if (cam == null) return false;
            Vector3 lp = cam.transform.position - ReddingtonOrigin;
            float vx = lp.x - ValetOffsetX;
            // West of stairwell partition wall at local X=3.55m so staircase never reaches study desk
            return lp.z >= 57.0f && lp.z <= 64.8f && lp.y >= 8.2f && vx >= 0.0f && vx <= 3.50f;
        }

        private void RegisterValetInteractable(Collider col, Action onClick, Func<bool> canInteract = null, Action onRightClick = null, int priority = 2, int hoverCursorIndex = BluePrinceFramework.UI.CursorArbitrator.CursorWorldHand)
        {
            if (col == null) return;
            BluePrinceFramework.Interaction.WorldInteractionService.Instance.Register(
                new BluePrinceFramework.Interaction.DelegateWorldInteractable(
                    col,
                    maxDistance: 3.8f,
                    onClick: onClick,
                    canInteract: () => _valetPuzzleRoot != null && _valetPuzzleRoot.activeInHierarchy && (canInteract == null || canInteract()),
                    hoverCursorIndex: hoverCursorIndex,
                    allowKeyE: true,
                    onRightClick: onRightClick,
                    priority: priority,
                    occlusionTolerance: 0.12f,
                    ignoreEnclosingSolid: true));
        }

        private static BoxCollider CreateTriggerZone(Transform parent, string name, Vector3 localPos, Vector3 size, Vector3 localEuler)
        {
            var go = new GameObject(name);
            go.layer = 10; // Clickable interaction layer
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localEulerAngles = localEuler;
            var bc = go.AddComponent<BoxCollider>();
            bc.size = size;
            bc.isTrigger = true;
            return bc;
        }

        private void BuildDeskCabinetLockAndDrawer(Transform parent, Material masterMat)
        {
            Material master = masterMat ?? FindBequestMasterMaterial();
            EnsureOutlineMaterial();
            TMP_FontAsset brassFont = FindBrassDigitFont();

            var lockRoot = new GameObject("DeskCabinet_BrassLock");
            lockRoot.transform.SetParent(parent, false);

            // 1. Sculpted Synka Brass Escutcheon Plate + recessed lower walnut cabinet cavity (valet_lock_escutcheon.obj)
            var escGo = TravelMementoDisplay.SpawnSculptedPropLocal(
                "Escutcheon_Assembly",
                ValetEscutcheonObjRes,
                lockRoot.transform,
                DeskCabinetFrontPos,
                Quaternion.identity,
                master,
                _outlineMat,
                outlineThickness: 0.0008f,
                colliderSize: Vector3.zero,
                colliderCenter: Vector3.zero);
            DisableValetProbes(escGo);

            // 2. Four Cylindrical 10-Faceted Knurled Brass Tumbler Drums (I..IV from Left/+Z to Right/-Z)
            bool solved = _valetDrawerUnlocked;
            for (int i = 0; i < 4; i++)
            {
                float wz = ValetWheelLocalZs[i];
                int startDigit = solved ? ValetSolutionDigits[i] : _valetDigits[i];
                _wheelCurrentAngles[i] = startDigit * 36f + WheelAngleOffsetDeg;
                _wheelTargetAngles[i] = startDigit * 36f + WheelAngleOffsetDeg;
                Vector3 wheelPos = new Vector3(DeskCabinetFrontPos.x - 0.010f, DeskCabinetFrontPos.y - 0.002f, wz);

                var wheelGo = new GameObject($"BrassWheel_{i + 1}");
                wheelGo.layer = 10;
                wheelGo.transform.SetParent(lockRoot.transform, false);
                wheelGo.transform.localPosition = wheelPos;

                // Generous, non-overlapping click box (8.4cm wide along Z, 7.8cm tall along Y)
                var wCol = wheelGo.AddComponent<BoxCollider>();
                wCol.size = new Vector3(0.068f, 0.078f, 0.084f);
                wCol.isTrigger = true;
                _wheelCols[i] = wCol;
                int wheelIdx = i;
                RegisterValetInteractable(
                    wCol,
                    onClick: () => StepValetWheel(wheelIdx, +1),
                    canInteract: () => !_valetDrawerUnlocked && IsPlayerInValetStudyRoom(),
                    onRightClick: () => StepValetWheel(wheelIdx, -1),
                    priority: 3);

                // True rotating 10-sided engraved brass drum pivot (rotates around local Z axle by +digit * 36 deg)
                var drumPivot = new GameObject("DrumPivot");
                drumPivot.transform.SetParent(wheelGo.transform, false);
                drumPivot.transform.localRotation = Quaternion.Euler(0f, 0f, _wheelCurrentAngles[i]);
                _wheelDrumTfs[i] = drumPivot.transform;

                var wheelMeshGo = TravelMementoDisplay.SpawnSculptedPropLocal(
                    $"DrumMesh_{i + 1}",
                    ValetWheelObjRes,
                    drumPivot.transform,
                    Vector3.zero,
                    Quaternion.identity,
                    master,
                    _outlineMat,
                    outlineThickness: 0.0005f,
                    colliderSize: Vector3.zero,
                    colliderCenter: Vector3.zero);
                DisableValetProbes(wheelMeshGo);

                // Subtle Roman numeral index plate (I, II, III, IV) directly above each tumbler window
                var labelGo = new GameObject($"WheelLabel_{i + 1}");
                labelGo.transform.SetParent(lockRoot.transform, false);
                labelGo.transform.localPosition = new Vector3(DeskCabinetFrontPos.x - 0.0120f, DeskCabinetFrontPos.y + 0.044f, wz);
                labelGo.transform.localEulerAngles = new Vector3(0f, 90f, 0f);
                var lTmp = labelGo.AddComponent<TextMeshPro>();
                if (brassFont != null) lTmp.font = brassFont;
                lTmp.text = ValetWheelRoman[i];
                lTmp.fontSize = 0.145f;
                lTmp.fontStyle = FontStyles.Bold;
                lTmp.alignment = TextAlignmentOptions.Center;
                lTmp.color = new Color(0.14f, 0.10f, 0.05f, 0.92f);
                lTmp.enableWordWrapping = false;
                var lRt = lTmp.rectTransform;
                if (lRt != null) lRt.sizeDelta = new Vector2(0.050f, 0.022f);
            }

            // 3. Sculpted Beveled Sliding Lower Walnut Drawer (valet_desk_drawer.obj, slides West -X out over the desk!)
            var drawerGo = new GameObject("DeskCabinet_SlidingDrawer");
            drawerGo.transform.SetParent(parent, false);
            drawerGo.transform.localPosition = _valetDrawerUnlocked ? DrawerOpenLocalPos : DrawerClosedLocalPos;
            _slidingDrawerTf = drawerGo.transform;

            var drawerMeshGo = TravelMementoDisplay.SpawnSculptedPropLocal(
                "DrawerBody_Mesh",
                ValetDeskDrawerObjRes,
                drawerGo.transform,
                Vector3.zero,
                Quaternion.identity,
                master,
                _outlineMat,
                outlineThickness: 0.0008f,
                colliderSize: Vector3.zero,
                colliderCenter: Vector3.zero);
            DisableValetProbes(drawerMeshGo);

            // Central sculpted curved antique-brass drawer bail handle (tugs independently when locked!)
            var handleGo = new GameObject("Drawer_BrassHandle");
            handleGo.layer = 10;
            handleGo.transform.SetParent(drawerGo.transform, false);
            handleGo.transform.localPosition = new Vector3(-0.052f, 0.000f, 0.000f);
            _drawerHandleTf = handleGo.transform;

            var handleMeshGo = TravelMementoDisplay.SpawnSculptedPropLocal(
                "HandleBail_Mesh",
                ValetDrawerHandleObjRes,
                handleGo.transform,
                Vector3.zero,
                Quaternion.identity,
                master,
                _outlineMat,
                outlineThickness: 0.0005f,
                colliderSize: Vector3.zero,
                colliderCenter: Vector3.zero);
            DisableValetProbes(handleMeshGo);

            var hCol = handleGo.AddComponent<BoxCollider>();
            hCol.size = new Vector3(0.062f, 0.054f, 0.220f);
            hCol.isTrigger = true;
            _drawerHandleCol = hCol;
            RegisterValetInteractable(
                hCol,
                onClick: TryPullValetDrawerHandle,
                canInteract: () => !_valetDrawerUnlocked && IsPlayerInValetStudyRoom(),
                priority: 3);

            if (_valetDrawerUnlocked && !ExpansionSaveState.Current.ReddingtonValetMementoSlotUnlocked)
            {
                TrySpawnReddingtonPatchInDrawer();
            }
        }

        private static void DisableValetProbes(GameObject go)
        {
            if (go == null) return;
            var mrs = go.GetComponentsInChildren<MeshRenderer>(true);
            for (int i = 0; i < mrs.Length; i++)
            {
                if (mrs[i] != null)
                {
                    mrs[i].lightProbeUsage = LightProbeUsage.Off;
                    mrs[i].reflectionProbeUsage = ReflectionProbeUsage.Off;
                }
            }
        }

        private static TMP_FontAsset FindBrassDigitFont()
        {
            if (_cachedBrassFont != null) return _cachedBrassFont;

            var fonts = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
            TMP_FontAsset fallback = null;
            for (int i = 0; i < fonts.Length; i++)
            {
                var f = fonts[i];
                if (f == null || string.IsNullOrEmpty(f.name)) continue;
                if (f.name.IndexOf("VersicaSerif", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    _cachedBrassFont = f;
                    return _cachedBrassFont;
                }
                if (fallback == null && f.name.IndexOf("Serif", StringComparison.OrdinalIgnoreCase) >= 0)
                    fallback = f;
            }
            _cachedBrassFont = fallback ?? (fonts.Length > 0 ? fonts[0] : null);
            return _cachedBrassFont;
        }

        private void TrySpawnReddingtonPatchInDrawer()
        {
            if (_valetPatchSpawnedInDrawer || _slidingDrawerTf == null) return;
            if (ExpansionSaveState.Current.ReddingtonValetMementoSlotUnlocked) return;

            if (!TravelMementoDisplay.IsSculptedPropReady(ValetClaspController.SilverClaspResource, 0.0008f))
            {
                TravelMementoDisplay.PreloadSculptedPropAsync(ValetClaspController.SilverClaspResource, 0.0008f);
                return;
            }

            var master = FindBequestMasterMaterial();
            EnsureOutlineMaterial();
            if (master == null) return;

            // Place the sculpted alpine Reddington Travel Patch cleanly centered on the velvet bed inside the open drawer,
            // oriented 100% upright facing West (-X) and pitched gently up so "REDDINGTON / VALET KIT" reads crisply!
            var patchGo = TravelMementoDisplay.SpawnSculptedPropLocal(
                "CotR_Reddington_ValetTravelPatch",
                ValetClaspController.SilverClaspResource,
                _slidingDrawerTf,
                new Vector3(+0.070f, -0.004f, 0.000f),
                Quaternion.Euler(0f, -90f, +14f),
                master,
                _outlineMat,
                outlineThickness: 0.0008f,
                colliderSize: new Vector3(0.22f, 0.14f, 0.22f),
                colliderCenter: new Vector3(0f, 0.03f, 0f));

            if (patchGo != null)
            {
                patchGo.layer = 10;
                patchGo.transform.localScale = Vector3.one * 1.18f;
                var col = patchGo.GetComponent<BoxCollider>();
                if (col != null)
                {
                    col.isTrigger = true;
                    _drawerPatchCol = col;
                }
                else
                {
                    var bc = patchGo.AddComponent<BoxCollider>();
                    bc.size = new Vector3(0.22f, 0.14f, 0.22f);
                    bc.center = new Vector3(0f, 0.03f, 0f);
                    bc.isTrigger = true;
                    _drawerPatchCol = bc;
                }

                // Disable estate light probes so the spruce-navy embroidered twill catches Lamp_ValetBanker cleanly
                var mrs = patchGo.GetComponentsInChildren<MeshRenderer>(true);
                for (int i = 0; i < mrs.Length; i++)
                {
                    if (mrs[i] != null)
                    {
                        mrs[i].lightProbeUsage = LightProbeUsage.Off;
                        mrs[i].reflectionProbeUsage = ReflectionProbeUsage.Off;
                    }
                }

                _drawerPatchGo = patchGo;
                _valetPatchSpawnedInDrawer = true;
                RegisterValetInteractable(
                    _drawerPatchCol,
                    onClick: CollectReddingtonTravelPatch,
                    canInteract: () => _valetDrawerUnlocked && _drawerOpenProgress >= 0.65f &&
                                       !ExpansionSaveState.Current.ReddingtonValetMementoSlotUnlocked &&
                                       IsPlayerInValetStudyRoom(),
                    priority: 4);
                ExpansionCore.DebugInfo("[Reddington.ValetPuzzle] Spawned sculpted Reddington Travel Patch inside open study drawer.");
            }
        }

        // ====================================================================
        // Per-Frame Animation & Zero-Alloc World Interaction (Only Inside Reddington)
        // ====================================================================

        private void UpdateValetPuzzleInteraction()
        {
            if (_valetPuzzleRoot == null || !_valetPuzzleRoot.activeInHierarchy)
                return;

            // 1. Tick smooth 3D wheel drum rotation, drawer handle tug recoil, sliding drawer & auto-unlock settle
            TickValetPuzzleAnimations();

            // 2. Spawn patch inside open drawer if async OBJ preload finished just after unlocking
            if (_valetDrawerUnlocked && !_valetPatchSpawnedInDrawer && !ExpansionSaveState.Current.ReddingtonValetMementoSlotUnlocked)
            {
                TrySpawnReddingtonPatchInDrawer();
            }
        }

        private void TickValetPuzzleAnimations()
        {
            float dt = Time.deltaTime;

            // 1. Smooth physical 36-deg cylindrical brass drum rotation around local Z axle
            for (int i = 0; i < 4; i++)
            {
                if (_wheelDrumTfs[i] != null && Mathf.Abs(_wheelCurrentAngles[i] - _wheelTargetAngles[i]) > 0.05f)
                {
                    _wheelCurrentAngles[i] = Mathf.MoveTowards(_wheelCurrentAngles[i], _wheelTargetAngles[i], dt * 380f);
                    _wheelDrumTfs[i].localRotation = Quaternion.Euler(0f, 0f, _wheelCurrentAngles[i]);
                }
            }

            // 2. Locked drawer handle tug recoil
            if (_drawerHandleTugTimer > 0f && _drawerHandleTf != null)
            {
                _drawerHandleTugTimer = Mathf.Max(0f, _drawerHandleTugTimer - dt);
                float u = _drawerHandleTugTimer / 0.16f;
                float tug = Mathf.Sin(u * Mathf.PI) * 0.006f;
                _drawerHandleTf.localPosition = new Vector3(-0.052f - tug, 0f, 0f);
            }

            // 3. Auto-unlock after brief 0.45s settle when all 4 wheels match 3-2-4-8
            if (!_valetDrawerUnlocked && _autoUnlockSettleAt > 0f && Time.unscaledTime >= _autoUnlockSettleAt)
            {
                _autoUnlockSettleAt = -1f;
                if (IsValetCodeMatched())
                    UnlockValetDeskDrawer();
            }

            // 4. Smooth walnut drawer slide-out animation
            if (_valetDrawerUnlocked && _drawerOpenProgress < 1f)
            {
                _drawerOpenProgress = Mathf.Clamp01(_drawerOpenProgress + dt / 0.85f);
                float eased = 1f - Mathf.Pow(1f - _drawerOpenProgress, 3f);
                if (_slidingDrawerTf != null)
                    _slidingDrawerTf.localPosition = Vector3.Lerp(DrawerClosedLocalPos, DrawerOpenLocalPos, eased);
            }
        }

        private bool IsValetCodeMatched()
        {
            return _valetDigits[0] == ValetSolutionDigits[0] &&
                   _valetDigits[1] == ValetSolutionDigits[1] &&
                   _valetDigits[2] == ValetSolutionDigits[2] &&
                   _valetDigits[3] == ValetSolutionDigits[3];
        }

        private void StepValetWheel(int wheelIdx, int delta)
        {
            if ((uint)wheelIdx >= 4u || _valetDrawerUnlocked) return;

            int step = delta >= 0 ? 1 : -1;
            _valetDigits[wheelIdx] = (_valetDigits[wheelIdx] + step + 10) % 10;
            _wheelTargetAngles[wheelIdx] += step * 36f;

            Vector3 wheelPos = _wheelDrumTfs[wheelIdx] != null
                ? _wheelDrumTfs[wheelIdx].position
                : (_valetPuzzleRoot != null ? _valetPuzzleRoot.transform.position : Vector3.zero);
            ExpansionAudioService.PlayOneShot3D("Pickup&Clicks68 - MystClick", wheelPos, 0.62f, 0.96f + wheelIdx * 0.03f, maxDist: 10f, bus: MixerBus.Gameplay);

            if (IsValetCodeMatched())
                _autoUnlockSettleAt = Time.unscaledTime + 0.45f;
            else
                _autoUnlockSettleAt = -1f;
        }

        private void TryPullValetDrawerHandle()
        {
            if (_valetDrawerUnlocked) return;

            if (IsValetCodeMatched())
            {
                _autoUnlockSettleAt = -1f;
                UnlockValetDeskDrawer();
            }
            else
            {
                _drawerHandleTugTimer = 0.16f;
                Vector3 handlePos = _drawerHandleTf != null
                    ? _drawerHandleTf.position
                    : (_slidingDrawerTf != null ? _slidingDrawerTf.position : Vector3.zero);
                ExpansionAudioService.PlayOneShot3D("DOOR-LOCK_GEN-HDF-09763", handlePos, 0.55f, 1.05f, maxDist: 10f, bus: MixerBus.Gameplay);
            }
        }

        private void UnlockValetDeskDrawer()
        {
            if (_valetDrawerUnlocked) return;
            _valetDrawerUnlocked = true;
            _drawerOpenProgress = 0f;
            _autoUnlockSettleAt = -1f;

            Vector3 drawerPos = _slidingDrawerTf != null
                ? _slidingDrawerTf.position
                : (_valetPuzzleRoot != null ? _valetPuzzleRoot.transform.position : Vector3.zero);
            ExpansionAudioService.PlayOneShot3D("DoorUnlock2", drawerPos, 0.72f, 1.02f, maxDist: 12f, bus: MixerBus.Gameplay);
            ExpansionAudioService.PlayOneShot3D("Wood Drawer", drawerPos, 0.78f, 0.96f, maxDist: 12f, bus: MixerBus.Gameplay);

            TrySpawnReddingtonPatchInDrawer();
#if DEBUG
            ExpansionCore.DebugInfo("[Reddington.ValetPuzzle] Unlocked Hartley's upstairs Desk Stationery Cabinet (3-2-4-8)!");
#endif
        }

        private void CollectReddingtonTravelPatch()
        {
            if (ExpansionSaveState.Current.ReddingtonValetMementoSlotUnlocked) return;

            NativeBlueprintUi.SetWorldHoverCursor(ValetPuzzleHoverCursorKey, false);

            if (_drawerPatchGo != null)
            {
                Object.Destroy(_drawerPatchGo);
                _drawerPatchGo = null;
            }
            _drawerPatchCol = null;

            ExpansionSaveState.Current.ReddingtonValetMementoSlotUnlocked = true;
            ExpansionSaveState.Save();
            TravelMementoDisplay.RefreshValetClaspDisplay();

            // Clear today's locked Herald key if player hasn't opened it yet so the Valet Study edition can print on future visits
            ExpansionCore.DebugInfo("[Reddington.ValetPuzzle] Collected Reddington Valet Kit Travel Patch (+1 permanent Travel Memento slot!).");

            ShowValetSilverPatchShowcase(previewHold: false);
        }

        private static bool ShowValetSilverPatchShowcase(bool previewHold = false)
        {
            return NativeItemFoundShowcase.ShowEmbeddedProp(
                objResourceName: ValetClaspController.SilverClaspResource,
                kicker: "THE VALET'S",
                titleRich: "<size=122%>T</size>RAVEL <size=122%>P</size>ATCH",
                description: "Alpine spruce-navy twill stitched with the Reddington bell tower. Sewn onto your pack, it makes room for one additional travel memento each morning.",
                pitchDeg: -68f,
                isFirstDiscovery: true,
                previewHold: previewHold);
        }

#if DEBUG
        private void RegisterReddingtonValetDebugEntries()
        {
            bool OpenValetDoc(string docName)
            {
                EnsureValetPuzzleDocumentsBuilt();
                return NativeDocumentHelper.OpenVirtualDocument(docName, closeBlueprintMenuFirst: false);
            }

            DebugTools.DebugInspectorRegistry.RegisterDocument(
                "Hartley's Desk Journal (Reddington)",
                DocNameDeskJournal,
                () => OpenValetDoc(DocNameDeskJournal),
                order: 250,
                sourceFile: "ReddingtonZoneController.ValetPuzzle.cs",
                sourceMethod: "EnsureValetPuzzleDocumentsBuilt");

            DebugTools.DebugInspectorRegistry.RegisterDocument(
                "Gatepost Mailbox Letter (Herbert to Hartley)",
                DocNameGateMailbox,
                () => OpenValetDoc(DocNameGateMailbox),
                order: 252,
                sourceFile: "ReddingtonZoneController.ValetPuzzle.cs",
                sourceMethod: "EnsureValetPuzzleDocumentsBuilt");

            DebugTools.DebugInspectorRegistry.RegisterDocument(
                "Courtyard Bench Pocketbook (H.R.)",
                DocNameBenchPocketbook,
                () => OpenValetDoc(DocNameBenchPocketbook),
                order: 253,
                sourceFile: "ReddingtonZoneController.ValetPuzzle.cs",
                sourceMethod: "EnsureValetPuzzleDocumentsBuilt");

            DebugTools.DebugInspectorRegistry.Register(
                DebugTools.DebugInspectCategory.Showcases,
                DebugTools.DebugViewerKind.ItemShowcase,
                "[Showcase] Valet's Travel Patch (Reddington)",
                () => ShowValetSilverPatchShowcase(previewHold: true),
                dedupeKey: "Showcase::ValetSilverPatch",
                order: 262,
                sourceFile: "ReddingtonZoneController.ValetPuzzle.cs",
                sourceMethod: "ShowValetSilverPatchShowcase");
        }
#endif

        // ====================================================================
        // Native 3D Readable Documents (Desk Journal, Gate Mailbox, Bench Pocketbook)
        // ====================================================================

        private void EnsureValetPuzzleDocumentsBuilt()
        {
            if (_valetDocsPrebuilt) return;
            _valetDocsPrebuilt = true;

            Color warmCreamPaper = new Color(0.95f, 0.92f, 0.85f, 1f);
            Color darkInk        = new Color(0.14f, 0.12f, 0.10f, 1f);

            // 1. Hartley's Open Desk Journal (2 pages — Hartley's Oct 29 entry + Herbert's 4-stop verse)
            string[] journalPages =
            {
                "October 29, 1993\n\n" +
                "His Lordship summoned me to the Study before supper and insisted on fitting my " +
                "desk cabinet with one of his Synka four-wheel brass catches before my trunks go " +
                "down to Reddington.\n\n" +
                "Inside the lower drawer he tucked the spare Reddington travel patch I had stitched " +
                "for his old canvas pack - meant for whichever young heir next carries it through " +
                "the estate.\n\n" +
                "\"Forty years of my riddles, Hartley,\" he told me with that familiar glint, \"and " +
                "you would leave a gift unlatched?\" He refused to speak the four figures aloud, " +
                "pasting only the verse opposite.\n\n" +
                "I turned the brass open before my tea grew cold. Should young Master Simon ever " +
                "climb the alley, I trust his eyes will serve him just as well.\n\n" +
                "    - Hartley Ruota",

                "THE VALET'S WALK HOME\n\n" +
                "Four turns of brass from Square to Gate,\n" +
                "Read left to right as footsteps climb:\n\n" +
                "I.  Begin in Market Square beneath the iron shelter that opens only to the rain - " +
                "count what falls even when the wind blows dry.\n\n" +
                "II. Turn east down High Street where our family's banner stands - count the dark " +
                "chimneys breathing into the valley mist.\n\n" +
                "III. Climb beneath the Bell Tower to the oak noticeboard, and tally every sheet " +
                "pinned there - save the crimson broadside from Press Lane.\n\n" +
                "IV. Last, pause outside your own iron gate: take the figure the postman left " +
                "sealed in brass - the quiet address you have kept all these years atop Upper Alley.\n\n" +
                "    - H.S.S."
            };
            NativeDocumentHelper.CreateMultiPageLetter(
                DocNameDeskJournal,
                journalPages,
                magnifiedSecrets: null,
                magFov: 10.5f,
                includeLetterheadOnPage1: false,
                envelopeCoverText: null,
                hideEnvelopeStamp: true,
                preferredFontHint: "hartley",
                fontSizeScale: 0.90f,
                paperTint: warmCreamPaper,
                inkColor: darkInk,
                pageFontHints: new[] { "hartley", "herbert" });

            // 2. East Gatepost Brass Mailbox Envelope (Envelope Page 0 showing "No. 8, Upper Alley" + Herbert's Nov 1 letter!)
            string[] mailboxPages =
            {
                "Mount Holly Estate\n" +
                "November 1, 1993\n\n" +
                "My dear Hartley,\n\n" +
                "The deeds to the lake house on Trinsdale Lake are signed and filed with McGuire, " +
                "McKinley & McDougal. After forty years of climbing Upper Alley back from Mt. Holly, " +
                "a quiet shore of your own is long overdue - yours outright, with no conditions.\n\n" +
                "Before you shut up the hillside house for good, leave the spare travel patch under " +
                "its brass catch in your upstairs study for young Simon. Forty years of patience have " +
                "taught you better than anyone that the boy learns sharpest when he opens a lock himself.\n\n" +
                "With every gratitude for a lifetime of quiet fidelity,\n\n" +
                "    Herbert S. Sinclair"
            };
            NativeDocumentHelper.CreateMultiPageLetter(
                DocNameGateMailbox,
                mailboxPages,
                magnifiedSecrets: null,
                magFov: 10.5f,
                includeLetterheadOnPage1: true,
                envelopeCoverText: "Mr. Hartley Ruota\nNo. 8, Upper Alley\nReddington",
                hideEnvelopeStamp: false,
                preferredFontHint: "herbert",
                fontSizeScale: 0.90f,
                paperTint: warmCreamPaper,
                inkColor: darkInk);

            // 3. Courtyard Stone Bench Open Leather Pocketbook (concise valet jottings beside folded wool coat)
            string[] pocketbookPages =
            {
                "Pocket Memorandum - H.R.\n\n" +
                "- Check the East Square umbrella shop next time rain sweeps down from Mt. Perma.\n" +
                "- Collect His Lordship's final letter from the brass mailbox at the gatepost.\n" +
                "- Pack the remaining Trinsdale Lake papers from the upstairs study desk.\n" +
                "- Leave the front door unlatched, in case Master Simon comes calling."
            };
            NativeDocumentHelper.CreateMultiPageLetter(
                DocNameBenchPocketbook,
                pocketbookPages,
                magnifiedSecrets: null,
                magFov: 10.5f,
                includeLetterheadOnPage1: false,
                envelopeCoverText: null,
                hideEnvelopeStamp: true,
                preferredFontHint: "hartley",
                fontSizeScale: 0.94f,
                paperTint: warmCreamPaper,
                inkColor: darkInk);
        }

        private void OpenValetPuzzleDocument(string docName)
        {
            if (NativeDocumentHelper.IsDocumentOpen() || NativeBlueprintUi.HasActiveModal)
                return;

            EnsureValetPuzzleDocumentsBuilt();
            NativeDocumentHelper.OpenVirtualDocument(docName, closeBlueprintMenuFirst: true);
        }

        // ====================================================================
        // Debug / Live E2E Verification Hooks (debug verification)
        // ====================================================================

#if DEBUG
        public static string DebugGetValetPuzzleStatus()
        {
            if (_instance == null) return "ReddingtonZoneController=null";
            return $"inReddington={IsInReddington} digits={_instance._valetDigits[0]}-{_instance._valetDigits[1]}-{_instance._valetDigits[2]}-{_instance._valetDigits[3]} " +
                   $"drawerUnlocked={_instance._valetDrawerUnlocked} openProgress={_instance._drawerOpenProgress:F2} " +
                   $"patchInDrawer={_instance._drawerPatchGo != null} patchCollected={ExpansionSaveState.Current.ReddingtonValetMementoSlotUnlocked} " +
                   $"maxSlots={SigilManager.MaxActiveSlotsWithoutCrest()}";
        }

        public static void DebugSetValetWheelDigit(int wheelIdx, int digit)
        {
            if (_instance == null || (uint)wheelIdx >= 4u) return;
            int d = ((digit % 10) + 10) % 10;
            _instance._valetDigits[wheelIdx] = d;
            float angle = d * 36f + WheelAngleOffsetDeg;
            _instance._wheelCurrentAngles[wheelIdx] = angle;
            _instance._wheelTargetAngles[wheelIdx] = angle;
            if (_instance._wheelDrumTfs[wheelIdx] != null)
                _instance._wheelDrumTfs[wheelIdx].localRotation = Quaternion.Euler(0f, 0f, angle);
            if (_instance.IsValetCodeMatched() && !_instance._valetDrawerUnlocked)
                _instance._autoUnlockSettleAt = Time.unscaledTime + 0.45f;
        }

        public static void DebugStepValetWheel(int wheelIdx, int delta)
        {
            _instance?.StepValetWheel(wheelIdx, delta);
        }

        public static void DebugPullValetDrawerHandle()
        {
            _instance?.TryPullValetDrawerHandle();
        }

        public static void DebugCollectReddingtonPatch()
        {
            _instance?.CollectReddingtonTravelPatch();
        }

        public static void DebugOpenValetDocument(string key)
        {
            if (_instance == null || string.IsNullOrEmpty(key)) return;
            switch (key.ToLowerInvariant())
            {
                case "journal": _instance.OpenValetPuzzleDocument(DocNameDeskJournal); break;
                case "mailbox": _instance.OpenValetPuzzleDocument(DocNameGateMailbox); break;
                case "pocket":  _instance.OpenValetPuzzleDocument(DocNameBenchPocketbook); break;
            }
        }

        public static void DebugResetValetPuzzle()
        {
            ExpansionSaveState.Current.ReddingtonValetMementoSlotUnlocked = false;
            ExpansionSaveState.Save();
            TravelMementoDisplay.RefreshValetClaspDisplay();
            if (_instance != null)
            {
                _instance._valetDrawerUnlocked = false;
                _instance._drawerOpenProgress = 0f;
                _instance._autoUnlockSettleAt = -1f;
                for (int i = 0; i < 4; i++)
                {
                    _instance._valetDigits[i] = 0;
                    _instance._wheelCurrentAngles[i] = WheelAngleOffsetDeg;
                    _instance._wheelTargetAngles[i] = WheelAngleOffsetDeg;
                    if (_instance._wheelDrumTfs[i] != null)
                        _instance._wheelDrumTfs[i].localRotation = Quaternion.Euler(0f, 0f, WheelAngleOffsetDeg);
                }
                if (_instance._slidingDrawerTf != null)
                    _instance._slidingDrawerTf.localPosition = DrawerClosedLocalPos;
                if (_instance._drawerPatchGo != null)
                {
                    Object.Destroy(_instance._drawerPatchGo);
                    _instance._drawerPatchGo = null;
                }
                _instance._drawerPatchCol = null;
                _instance._valetPatchSpawnedInDrawer = false;
            }
        }
#endif
    }
}
