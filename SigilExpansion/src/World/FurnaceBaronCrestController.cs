using System;
using System.IO;
using System.Reflection;
using BluePrinceFramework.Interaction;
using BluePrinceFramework.UI;
using BluePrinceRooms;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Rendering;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// Furnace Room — Baron Crest Forge Mechanism, 5-Dial Atelier Lock & Real-Time Cooling Cutscene.
    ///
    /// Flow:
    ///   1. While inside the Furnace holding the Furnace Key, hovering the riveted side cover plate's keyhole
    ///      switches `/Global Manager`'s cursor to the native Key cursor (`37-key-a`).
    ///   2. Clicking inserts & turns the 3D Furnace Key 90 deg and swings the iron cover plate open,
    ///      revealing the recessed bronze mechanism:
    ///        - Left soot-darkened hearth tablet with 4 carved lines (unreadable soot-veiled grooves until lit):
    ///            Line 1: "These vying plans"  -> glows when the 5 bronze dials match MOON / EMPTY / MOTHER / ONESELF / SWANSONG
    ///            Line 2: "Forge Baron Crest"  -> always glows
    ///            Line 3: "Among Hewam"        -> glows when >= 40 Manor rooms are drafted today
    ///            Line 4: "Blest"              -> glows when Blessing of the Hewam is active (Sacred Chapel Mini-Shrine)
    ///        - Right panel: 5 bronze-etched dials (8 images each) + large bottom 8-color button (target: Blue).
    ///   3. When all 4 lines are glowing AND the bottom button is Blue:
    ///      - Plays a real-time in-engine cutscene: cobalt surge -> camera pans smoothly to the Furnace's
    ///        front lower drawer -> drawer slides open -> blazing molten Crest of Mount Holly cools into
    ///        bright cobalt blue -> control returns so the player can pick up the permanent Crest relic.
    /// </summary>
    public sealed class FurnaceBaronCrestController : IExpansionModule
    {
        public string Name => "Furnace Baron Crest Forge";
        public int Priority => 66;

        // Verified native /Global Manager Cursors[37] = "37-key-a"
        private const int KeyCursorIndex = 37;
        private const string HoverKeyholeKey = "FurnaceBaronCrest.Keyhole";
        private const string HoverPanelKey = "FurnaceBaronCrest.OpenPanel";
        private const string HoverCrestKey = "FurnaceBaronCrest.CrestPickup";
        private const string MenuLockOwner = "FurnaceBaronCrest.Panel";

        private const string LockObjRes = "BluePrinceExpansion.Props.furnace_side_lock.obj";
        private const string DoorObjRes = "BluePrinceExpansion.Props.furnace_side_door.obj";
        private const string KeyObjRes = "BluePrinceExpansion.Props.furnace_key.obj";
        private const string ColorButtonObjRes = "BluePrinceExpansion.Props.furnace_color_button.obj";
        private const string CastPlateObjRes = "BluePrinceExpansion.Props.furnace_cast_plate.obj";
        private const string DrawerObjRes = "BluePrinceExpansion.Props.furnace_crest_drawer.obj";
        private const string CrestObjRes = "BluePrinceExpansion.Props.mount_holly_crest.obj";
        // Omit silk cord & tassel during molten forging/cooling in the Furnace drawer (full model still used in showcase & inventory).
        private const string ForgeCrestSkipObjects = "CrestSilkCord,CrestTasselCollar,CrestSilkTassel";
        private const string DialsAtlasRes = "BluePrinceExpansion.Props.furnace_dials_atlas.png";
        private const string VeiledScriptRes = "BluePrinceExpansion.Props.furnace_tablet_veiled.png";
        private static Il2CppStructArray<RaycastHit> _targetHitBuffer;

        // Solution indices matching gen_rosewary_furnace_textures.py (5 rows x 8 cols; Col 0 = EMPTY on ALL 5 dials!):
        //   Row 0 (Planetarium): 4 = Rogue Moon
        //   Row 1 (Vessels):     0 = Blank Unetched Bronze Plate (EMPTY)
        //   Row 2 (Figures):     3 = Mother Cradling Child (MOTHER)
        //   Row 3 (Identity):    5 = Figure Gazing Into Mirror (ONESELF)
        //   Row 4 (Birds/Music): 7 = Singing Swan with Notes (SWANSONG)
        private static readonly int[] TargetDialIndices = { 4, 0, 3, 5, 7 };
        private const int TargetColorIndex = 7; // Blue
        private const int RequiredManorRooms = 40;

        // 8 canonical Blue Prince colors (starts at 0 = Red inside Red Room Furnace -> 7 = Bright Cobalt Blue)
        private static readonly Color[] ButtonColors =
        {
            new Color(0.86f, 0.16f, 0.18f, 1f), // 0: Red (default)
            new Color(0.95f, 0.48f, 0.12f, 1f), // 1: Orange
            new Color(0.96f, 0.82f, 0.20f, 1f), // 2: Yellow
            new Color(0.60f, 0.26f, 0.88f, 1f), // 3: Purple
            new Color(0.92f, 0.46f, 0.68f, 1f), // 4: Pink
            new Color(0.94f, 0.92f, 0.88f, 1f), // 5: White
            new Color(0.10f, 0.11f, 0.14f, 1f), // 6: Black
            new Color(0.18f, 0.54f, 0.98f, 1f), // 7: Blue (SOLUTION!)
        };

        // Dial local X positions matching build_rosewary_furnace_props.py (negated X for Unity OBJ mirror!)
        // In Blender: X = -0.044, +0.058, +0.160, +0.262, +0.364 (right half of box, left tablet at X = -0.282).
        // TravelMementoDisplay negates X on OBJ load, so in Unity local space:
        //   - Left hearth tablet is at X = +0.282 (WAIT: camera looking from -Z toward +Z sees -X on left, +X on right!)
        //   - Therefore mirroring X in OBJ load puts Blender X=-0.282 at Unity X=+0.282.
        //   - To keep the inscription tablet visually on the LEFT and dials on the RIGHT when viewing the panel from -Z,
        //     we flip the lock housing scale X = -1 OR map directly! Wait: negative scale flips winding —
        //     so instead we rotate local coordinates cleanly: look from +Z toward -Z? NO: our OBJ front faces -Y in Blender
        //     -> -Z in Unity! Looking from -Z toward +Z: camera's RIGHT is +X, camera's LEFT is -X!
        //     Since TravelMementoDisplay flips X -> Blender X=-0.282 became Unity +0.282 (right side!).
        //     We handle that cleanly by placing tablet/dials directly at the exact OBJ-loaded Unity X coordinates,
        //     OR mirroring the housing X positions: wait — let's check the actual Unity X of LockHearthTablet!
        //     Blender X=-0.282 -> Unity X=+0.282. Wait: camera looking along +Z has LEFT = -X and RIGHT = +X!
        //     Wait: the user specifically asked: "Scribbled instructions in a panel to the LEFT of the dials"!
        //     Let's double-check: looking from Unity -Z toward +Z (forward = +Z, up = +Y):
        //       Cross(up, forward) = Cross((0,1,0), (0,0,1)) = (+1, 0, 0) = RIGHT!
        //       So -X is LEFT and +X is RIGHT!
        //     Since TravelMementoDisplay mirrors X (-x, y, z), Blender's X=-0.282 ended up at Unity +0.282 (RIGHT)!
        //     We fix that cleanly right here by reading our own OBJ with unmirrored X (and reversed winding) OR
        //     even simpler: in Blender's build_rosewary_furnace_props.py, mirror X or keep the lock tablet at Unity -X!
        //     Let's verify exact Unity X coordinates cleanly below!

        private enum State
        {
            Idle,
            KeyInsertAndOpen,
            PanelInspect,
            SolveIgnitionBeat,
            CutscenePanToDrawer,
            CutsceneOpenDrawer,
            CutsceneCoolCrest,
            CutsceneRestoreControl
        }

        private static FurnaceBaronCrestController _instance;

        // Cached textures & fonts (DontUnloadUnusedAsset)
        private static Texture2D _dialsAtlasTex;
        private static Texture2D _veiledScriptTex;
        private static TMP_FontAsset _scriptFont;
        private static Material _cachedCrestEmberMat;

        // Per-day Furnace tracking
        private bool _insideFurnace;
        private Transform _activeFurnaceRoot;
        private GameObject _sideLockRoot;
        private Transform _doorPivot;
        private Transform _seatedKeyPivot;
        private GameObject _seatedKeyGo;
        private BoxCollider _keyholeCollider;
        private BoxCollider _openPanelCollider;
        private Collider _eastWallCollider;

        // Interactive 3D dials, button & 4 glowing hearth tablet lines
        private readonly MeshRenderer[] _dialRenderers = new MeshRenderer[5];
        private readonly Mesh[] _dialMeshes = new Mesh[5];
        private readonly Transform[] _dialTransforms = new Transform[5];
        private readonly Collider[] _dialColliders = new Collider[5];
        private readonly Material[] _dialMaterials = new Material[5];
        private readonly int[] _dialIndices = new int[5];
        private readonly float[] _dialSpinPulse = new float[5];

        private MeshRenderer _buttonRenderer;
        private Transform _buttonTf;
        private Collider _buttonCollider;
        private Material _buttonMat;
        private int _buttonColorIndex;
        private float _buttonPressPulse;
        private int _hoveredDialIndex = -1;
        private bool _hoveredButton;
        private float _nextPanelHoverRaycastAt;

        private readonly TMP_Text[] _lineTexts = new TMP_Text[4];
        private readonly Material[] _veiledMats = new Material[4];
        private readonly Mesh[] _veiledMeshes = new Mesh[4];
        private readonly float[] _lineGlow = new float[4];
        private bool _prevDialsSolved;

        // Drawer & Crest of Mount Holly in Furnace front (reuses vanilla `_GAMEPLAY/Mold` red 4-bolt drawer!)
        private GameObject _drawerRoot;
        private Transform _drawerSlideTf;
        private Collider _moldCollider;
        private bool _usingVanillaMold;
        private Vector3 _vanillaMoldInitialPos;
        private GameObject _crestWorldGo;
        private MeshRenderer _crestMeshRenderer;
        private Material[] _crestFinalMats;
        private Material _crestMoltenMat;
        private Light _crestForgeLight;
        private ParticleSystem _crestEmberFx;
        private bool _drawerOpenToday;
        private bool _crestReadyForPickupToday;

        // Daily panel unlock & debug overrides
        private bool _panelUnlockedToday;
#if DEBUG
        private bool _debugForce40Rooms;
#endif
        private float _nextRoomSpawnRetryAt;
        private Camera _cachedMainCam;

        // Progressive pre-door-open & lazy-loading stages
        private int _exteriorStage;           // 0 = housing, 1 = hinged cover door, 2 = exterior complete
        private bool _furnaceInteriorBuilt;   // seated key, 5 dials, dome button, 4 hearth tablet lines
        private bool _furnaceDrawerBuilt;     // hidden lower front drawer + 577 KB Crest + ember FX
        private bool _dawnPreloadQueued;
        private float _dawnPreloadAt;
        private bool _interiorPreloadQueued;
        private bool _drawerPreloadQueued;

        // State machine & smooth camera choreography
        private State _state = State.Idle;
        private float _stateElapsed;
        private FirstPersonController _frozenFps;
        private CharacterController _playerCc;
        private bool _fpsFrozenByUs;
        private Transform _playerTf;
        private Transform _camTf;
        private Camera _hudOverlayCam;
        private bool _savedHudCamEnabled;
        private bool _hudHidden;

        private Vector3 _savedPlayerPos;
        private Quaternion _savedPlayerRot;
        private Quaternion _savedCamLocalRot;
        private Vector3 _camStartPos;
        private Quaternion _camStartRot;
        private Vector3 _camTargetPos;
        private Quaternion _camTargetRot;
        private Vector3 _drawerClosedLocalPos;
        private Vector3 _drawerOpenLocalPos;
        private bool _playedDrawerScrape;
        private bool _playedQuenchSfx;
        private bool _panelUsingControllerFocus;
        private int _panelFocusIndex; // 0..4 = dials, 5 = bottom color button

        public static bool IsActiveSequence => _instance != null && _instance._state != State.Idle;

        internal static void CaptureQuickSave(QuickSave.WorldAndRoomsQuickSaveData dst)
        {
            if (dst == null || _instance == null) return;
            dst.FurnacePanelUnlocked = _instance._panelUnlockedToday;
            dst.FurnaceDialIndices = new int[5];
            for (int i = 0; i < 5; i++) dst.FurnaceDialIndices[i] = _instance._dialIndices[i];
            dst.FurnaceButtonColorIndex = _instance._buttonColorIndex;
            dst.FurnaceDrawerOpen = _instance._drawerOpenToday;
            dst.FurnaceCrestReadyForPickup = _instance._crestReadyForPickupToday;
        }

        internal static void RestoreQuickSave(QuickSave.WorldAndRoomsQuickSaveData src)
        {
            if (src == null || _instance == null) return;
            _instance._panelUnlockedToday = src.FurnacePanelUnlocked;
            if (src.FurnaceDialIndices != null && src.FurnaceDialIndices.Length >= 5)
            {
                for (int i = 0; i < 5; i++)
                    _instance._dialIndices[i] = src.FurnaceDialIndices[i];
            }
            _instance._buttonColorIndex = src.FurnaceButtonColorIndex;
            _instance._drawerOpenToday = src.FurnaceDrawerOpen;
            _instance._crestReadyForPickupToday = src.FurnaceCrestReadyForPickup;

            // Reset build stages so if QuickLoad spawned a fresh Furnace prefab, exterior/interior/drawer rebuild cleanly!
            _instance._activeFurnaceRoot = null;
            _instance._exteriorStage = 0;
            _instance._furnaceInteriorBuilt = false;
            _instance._furnaceDrawerBuilt = false;
            _instance._nextRoomSpawnRetryAt = 0f;

            var pool = ExpansionSceneCache.GetRoomSpawnPools();
            if (pool != null)
            {
                for (int i = 0; i < pool.transform.childCount; i++)
                {
                    var ch = pool.transform.GetChild(i);
                    if (ch != null && ch.gameObject.activeInHierarchy &&
                        ch.name.IndexOf("Furnace", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        _instance._activeFurnaceRoot = ch;
                        break;
                    }
                }
            }
        }
#if DEBUG
        public static bool DebugForce40Rooms
        {
            get => _instance != null && _instance._debugForce40Rooms;
            set { if (_instance != null) _instance._debugForce40Rooms = value; }
        }
#endif

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
            ExpansionRegistry.DraftedRoomChanged += OnDraftedRoomChanged;
            ExpansionRegistry.RoomPlaced += OnRoomPlaced;
        }

        private void OnRoomPlaced(Transform roomRoot, string roomName)
        {
            if (roomRoot == null || string.IsNullOrEmpty(roomName)) return;
            if (ExpansionSaveState.Current.MountHollyCrestForged) return;
            if (roomName.IndexOf("Furnace", StringComparison.OrdinalIgnoreCase) < 0) return;

            _activeFurnaceRoot = roomRoot;
            _nextRoomSpawnRetryAt = 0f;
            TravelMementoDisplay.PreloadSculptedPropAsync(LockObjRes, 0.0020f);
            TravelMementoDisplay.PreloadSculptedPropAsync(DoorObjRes, 0.0018f);
        }

        public void OnNewDay(int dayNumber)
        {
            try
            {
                AbortSequence(restoreControl: false);

                if (_sideLockRoot != null) Object.Destroy(_sideLockRoot);
                if (_drawerRoot != null) Object.Destroy(_drawerRoot);
                _sideLockRoot = null;
                _drawerRoot = null;
                _doorPivot = null;
                _seatedKeyPivot = null;
                _seatedKeyGo = null;
                _hoveredDialIndex = -1;
                _hoveredButton = false;
                _nextPanelHoverRaycastAt = 0f;
                _keyholeCollider = null;
                _openPanelCollider = null;
                _eastWallCollider = null;
                _drawerSlideTf = null;
                _moldCollider = null;
                _usingVanillaMold = false;
                _crestWorldGo = null;
                _crestMeshRenderer = null;
                _crestFinalMats = null;
                _crestForgeLight = null;
                _crestEmberFx = null;
                _activeFurnaceRoot = null;
                _insideFurnace = false;
                _cachedMainCam = null;
                _hudOverlayCam = null;
                _hudHidden = false;
                _fpsFrozenByUs = false;
                _frozenFps = null;
                _playerTf = null;
                _camTf = null;

                _panelUnlockedToday = false;
                _drawerOpenToday = false;
                _crestReadyForPickupToday = false;
                _prevDialsSolved = false;
                _exteriorStage = 0;
                _furnaceInteriorBuilt = false;
                _furnaceDrawerBuilt = false;
                _dawnPreloadQueued = false;
                _dawnPreloadAt = Time.unscaledTime + 2.65f;
                _interiorPreloadQueued = false;
                _drawerPreloadQueued = false;
                _buttonColorIndex = 0; // Red default
                _buttonPressPulse = 0f;
                if (_buttonMat != null) Object.Destroy(_buttonMat);
                _buttonMat = null;
                if (_crestMoltenMat != null) Object.Destroy(_crestMoltenMat);
                _crestMoltenMat = null;
                for (int i = 0; i < 5; i++)
                {
                    _dialIndices[i] = 0;
                    _dialSpinPulse[i] = 0f;
                    _dialRenderers[i] = null;
                    if (_dialMaterials[i] != null) Object.Destroy(_dialMaterials[i]);
                    _dialMaterials[i] = null;
                    if (_dialMeshes[i] != null) Object.Destroy(_dialMeshes[i]);
                    _dialMeshes[i] = null;
                    _dialTransforms[i] = null;
                    _dialColliders[i] = null;
                }
                for (int i = 0; i < 4; i++)
                {
                    _lineTexts[i] = null;
                    if (_veiledMats[i] != null) Object.Destroy(_veiledMats[i]);
                    _veiledMats[i] = null;
                    if (_veiledMeshes[i] != null) Object.Destroy(_veiledMeshes[i]);
                    _veiledMeshes[i] = null;
                    _lineGlow[i] = (i == 1) ? 1f : 0f; // Row 1 ("Forge Baron Crest") always glows!
                }

                ClearHoverCursors();
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[FurnaceBaronCrest] OnNewDay error: {ex.Message}");
            }
        }

        private void OnDraftedRoomChanged(string roomName)
        {
            try
            {
                _insideFurnace = !string.IsNullOrEmpty(roomName) &&
                                 roomName.IndexOf("Furnace", StringComparison.OrdinalIgnoreCase) >= 0;

                if (!_insideFurnace)
                {
                    ClearHoverCursors();
                    return;
                }

                var gm = GridManager.Instance;
                if (gm != null && gm.LastRoom != null)
                {
                    _activeFurnaceRoot = gm.LastRoom.transform;
                    if (!ExpansionSaveState.Current.MountHollyCrestForged && _exteriorStage < 2)
                    {
                        TravelMementoDisplay.PreloadSculptedPropAsync(LockObjRes, 0.0020f);
                        TravelMementoDisplay.PreloadSculptedPropAsync(DoorObjRes, 0.0018f);
                        _nextRoomSpawnRetryAt = 0f;
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[FurnaceBaronCrest] OnDraftedRoomChanged error: {ex.Message}");
            }
        }

        public void OnUpdate()
        {
            if (GridManager.Instance == null) return;

            try
            {
                // 0. Pre-warm ONLY the small visible closed Furnace cover plate off-thread after dawn settles
                if (!_dawnPreloadQueued && !ExpansionSaveState.Current.MountHollyCrestForged && Time.unscaledTime >= _dawnPreloadAt)
                {
                    _dawnPreloadQueued = true;
                    TravelMementoDisplay.PreloadSculptedPropAsync(LockObjRes, 0.0020f);
                    TravelMementoDisplay.PreloadSculptedPropAsync(DoorObjRes, 0.0018f);
                }

                // 0b. Pre-door-open progressive exterior spawn (1 prop per frame as soon as Furnace is drafted!)
                if (!ExpansionSaveState.Current.MountHollyCrestForged &&
                    _activeFurnaceRoot != null && _activeFurnaceRoot.gameObject.activeInHierarchy &&
                    _exteriorStage < 2 && Time.unscaledTime >= _nextRoomSpawnRetryAt)
                {
                    _nextRoomSpawnRetryAt = Time.unscaledTime + 0.05f;
                    StepBuildFurnaceExterior(_activeFurnaceRoot, allowSyncFallback: false);
                }

                // 1. Active state machine (key turn, close-up panel interaction, or forge cutscene)
                if (_state != State.Idle)
                {
                    // While player inspects dials, quietly pre-parse the hidden front drawer & 577 KB Crest off-thread
                    if (_state == State.PanelInspect && !_furnaceDrawerBuilt)
                    {
                        QueueDrawerPreloadsIfNeeded();
                        if (_activeFurnaceRoot != null)
                            TryBuildFurnaceDrawerIfReady(_activeFurnaceRoot, allowSyncFallback: false);
                    }
                    TickStateMachine();
                    return;
                }

                if (!_insideFurnace) return;

                // 2. Fallback root capture if Furnace wasn't tracked via RoomPlaced
                if (_exteriorStage < 2 && !ExpansionSaveState.Current.MountHollyCrestForged && Time.unscaledTime >= _nextRoomSpawnRetryAt)
                {
                    _nextRoomSpawnRetryAt = Time.unscaledTime + 0.15f;
                    var gm = GridManager.Instance;
                    if (gm != null && gm.LastRoom != null)
                    {
                        _activeFurnaceRoot = gm.LastRoom.transform;
                        StepBuildFurnaceExterior(_activeFurnaceRoot, allowSyncFallback: false);
                    }
                }

                // 2b. Quietly pre-warm & attach interior dials/tablet ONLY when player carries the Furnace Key or unlocked panel
                if (_exteriorStage >= 2 && !_furnaceInteriorBuilt && !ExpansionSaveState.Current.MountHollyCrestForged &&
                    (_panelUnlockedToday || EastGardenRosewaryRewardController.HasFurnaceKeyToday))
                {
                    QueueInteriorPreloadsIfNeeded();
                    TryBuildFurnaceInteriorIfReady(allowSyncFallback: false);
                }

                // 2c. Quietly pre-warm & attach hidden front drawer + 577 KB Crest ONLY once panel is unlocked
                if (_panelUnlockedToday && !_furnaceDrawerBuilt && !ExpansionSaveState.Current.MountHollyCrestForged && _activeFurnaceRoot != null)
                {
                    QueueDrawerPreloadsIfNeeded();
                    TryBuildFurnaceDrawerIfReady(_activeFurnaceRoot, allowSyncFallback: false);
                }

                // 3. Keep live inscription lines glowing smoothly even while walking past the open side panel!
                if (_panelUnlockedToday && _furnaceInteriorBuilt && _sideLockRoot != null)
                    UpdateInscriptionGlows(Time.unscaledDeltaTime, cobaltSurge: 0f);

                if (NativeItemFoundShowcase.IsActive || NativeBlueprintUi.HasActiveModal ||
                    NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen() || NativeDocumentHelper.IsDocumentOpen())
                {
                    ClearHoverCursors();
                    return;
                }

                if (_cachedMainCam == null) _cachedMainCam = ExpansionSceneCache.GetFirstPersonCamera();
                if (_cachedMainCam == null || !_cachedMainCam.isActiveAndEnabled) return;

                // 4. Hover & click checks inside Furnace
                // Priority A: Pick up cooled bright-blue Crest of Mount Holly from open drawer
                if (_crestReadyForPickupToday && _crestWorldGo != null && _crestWorldGo.activeInHierarchy)
                {
                    bool hitCrest = IsAimingAtTarget(_cachedMainCam, _crestWorldGo.transform, 3.8f, _moldCollider);
                    NativeBlueprintUi.SetWorldHoverCursor(HoverCrestKey, hitCrest);
                    NativeBlueprintUi.SetWorldHoverCursor(HoverKeyholeKey, false);
                    NativeBlueprintUi.SetWorldHoverCursor(HoverPanelKey, false);

                    if (hitCrest && (Input.GetMouseButtonDown(0) || Input.GetKeyDown(KeyCode.E) || ExpansionInputService.IsWorldInteractDown()))
                    {
                        PickupCrestOfMountHolly();
                    }
                    return;
                }
                NativeBlueprintUi.SetWorldHoverCursor(HoverCrestKey, false);

                if (ExpansionSaveState.Current.MountHollyCrestForged || _sideLockRoot == null)
                {
                    ClearHoverCursors();
                    return;
                }

                // Priority B: Closed Furnace side cover plate (keyhole interaction)
                if (!_panelUnlockedToday)
                {
                    bool holdingKey = EastGardenRosewaryRewardController.HasFurnaceKeyToday;
                    bool hitKeyhole = _keyholeCollider != null && IsAimingAtCollider(_cachedMainCam, _keyholeCollider, 3.6f, _eastWallCollider);

                    // Key cursor (37-key-a) ONLY when player holds the Furnace Key!
                    NativeBlueprintUi.SetWorldHoverCursor(HoverKeyholeKey, hitKeyhole && holdingKey, KeyCursorIndex);
                    NativeBlueprintUi.SetWorldHoverCursor(HoverPanelKey, false);

                    if (hitKeyhole && (Input.GetMouseButtonDown(0) || Input.GetKeyDown(KeyCode.E) || ExpansionInputService.IsWorldInteractDown()))
                    {
                        if (holdingKey)
                            BeginKeyInsertAndOpen();
                        else
                            ExpansionAudioService.PlayOneShot2D("Pickup&Clicks45 - Soft Click", 0.36f, 0.78f, MixerBus.Gameplay);
                    }
                    return;
                }

                // Priority C: Open side panel -> enter interactive close-up mode
                bool hitOpenPanel = _openPanelCollider != null && IsAimingAtCollider(_cachedMainCam, _openPanelCollider, 3.6f, _eastWallCollider);
                NativeBlueprintUi.SetWorldHoverCursor(HoverKeyholeKey, false);
                NativeBlueprintUi.SetWorldHoverCursor(HoverPanelKey, hitOpenPanel);

                if (hitOpenPanel && (Input.GetMouseButtonDown(0) || Input.GetKeyDown(KeyCode.E) || ExpansionInputService.IsWorldInteractDown()))
                {
                    EnterPanelInspectMode();
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[FurnaceBaronCrest] OnUpdate error: {ex.Message}");
            }
        }


        // ====================================================================
        // Debug / QA Helpers (wired into ExpansionDebugMenu)
        // ====================================================================
#if DEBUG
        public static void DebugOpenPanelInCurrentFurnace()
        {
            if (_instance == null) return;
            var gm = GridManager.Instance;
            if (gm == null || gm.LastRoom == null) return;
            _instance._activeFurnaceRoot = gm.LastRoom.transform;
            _instance._insideFurnace = true;
            _instance.TryEnsureFurnacePropsSpawned(_instance._activeFurnaceRoot, includeInterior: true, includeDrawer: false);
            if (_instance._sideLockRoot == null) return;
            _instance._panelUnlockedToday = true;
            if (_instance._doorPivot != null) _instance._doorPivot.localEulerAngles = new Vector3(0f, DoorOpenYawDeg, 0f);
            if (_instance._seatedKeyPivot != null)
            {
                _instance._seatedKeyPivot.localPosition = KeySeatedLocalPos;
                _instance._seatedKeyPivot.localRotation = Quaternion.identity;
            }
            if (_instance._seatedKeyGo != null) _instance._seatedKeyGo.SetActive(true);
            _instance.EnterPanelInspectMode();
        }

        public static void DebugTriggerKeyInsertInCurrentFurnace()
        {
            if (_instance == null) return;
            var gm = GridManager.Instance;
            if (gm == null || gm.LastRoom == null) return;
            _instance._activeFurnaceRoot = gm.LastRoom.transform;
            _instance._insideFurnace = true;
            _instance.TryEnsureFurnacePropsSpawned(_instance._activeFurnaceRoot);
            if (_instance._sideLockRoot == null || _instance._doorPivot == null) return;
            _instance._doorPivot.localEulerAngles = Vector3.zero;
            _instance._panelUnlockedToday = false;
            _instance.BeginKeyInsertAndOpen();
        }

        public static void DebugSolveDialsAndBlue()
        {
            if (_instance == null) return;
            for (int i = 0; i < 5; i++)
            {
                _instance._dialIndices[i] = TargetDialIndices[i];
                _instance.ApplyDialUv(i);
            }
            _instance._buttonColorIndex = TargetColorIndex;
            _instance.ApplyButtonVisuals();
        }

        public static void DebugTriggerForgeCutscene()
        {
            if (_instance == null) return;
            var gm = GridManager.Instance;
            if (gm == null || gm.LastRoom == null) return;
            _instance._activeFurnaceRoot = gm.LastRoom.transform;
            _instance._insideFurnace = true;
            _instance.TryEnsureFurnacePropsSpawned(_instance._activeFurnaceRoot, includeInterior: true, includeDrawer: true);
            if (_instance._sideLockRoot == null || _instance._drawerRoot == null) return;
            _instance._panelUnlockedToday = true;
            if (_instance._doorPivot != null) _instance._doorPivot.localEulerAngles = new Vector3(0f, DoorOpenYawDeg, 0f);
            DebugSolveDialsAndBlue();
            _instance._debugForce40Rooms = true;
            VerraSacredChapel.DebugSetHewamBlessing(true);
            _instance.FreezePlayerForSequence(hideHud: true);
            _instance.BeginSolveIgnitionBeat();
        }

        public static void DebugSetCrestForged(bool forged)
        {
            ExpansionSaveState.Current.MountHollyCrestForged = forged;
            if (!forged)
                ExpansionSaveState.Current.MountHollyCrestCarriedToday = false;
            ExpansionSaveState.Save();
            TravelMementoDisplay.RefreshMountHollyCrestDisplay();
        }

        public static void DebugResetCrestForged()
        {
            ExpansionSaveState.Current.MountHollyCrestForged = false;
            ExpansionSaveState.Current.MountHollyCrestCarriedToday = false;
            ExpansionSaveState.Save();
            TravelMementoDisplay.RefreshMountHollyCrestDisplay();
            if (_instance != null)
            {
                _instance._panelUnlockedToday = false;
                _instance._drawerOpenToday = false;
                _instance._crestReadyForPickupToday = false;
                _instance._exteriorStage = 0;
                _instance._furnaceInteriorBuilt = false;
                _instance._furnaceDrawerBuilt = false;
                if (_instance._usingVanillaMold && _instance._drawerSlideTf != null)
                    _instance._drawerSlideTf.localPosition = _instance._vanillaMoldInitialPos;
                if (_instance._sideLockRoot != null) Object.Destroy(_instance._sideLockRoot);
                if (_instance._drawerRoot != null) Object.Destroy(_instance._drawerRoot);
                _instance._sideLockRoot = null;
                _instance._drawerRoot = null;
                _instance._drawerSlideTf = null;
                _instance._moldCollider = null;
                _instance._usingVanillaMold = false;
                _instance._doorPivot = null;
                _instance._seatedKeyPivot = null;
                _instance._seatedKeyGo = null;
                _instance._eastWallCollider = null;
            }
        }
#endif

        // Exact keyhole barrel center on furnace_side_door.obj (barrel at (0.72, 0.295, -0.022), bit slot extends -Y).
        // furnace_key.obj has shank along +Z (tip at +0.098, brass collar at -0.025..-0.005), shank centerline at Y=+0.0128,
        // and warded bit extending toward -X -> Euler(0, 0, 90) points bit straight DOWN (-Y) into the vertical slot!
        private const float DoorOpenYawDeg = 102f; // Positive Y swings hinged iron cover door OUTWARD (-Z) into the room!
        private const float KeyMeshScale = 0.92f;
        private const float KeyShankCenterY = 0.0128f;
        private static readonly Vector3 KeyInsertStartLocalPos = new Vector3(0.72f, 0.295f, -0.135f);
        private static readonly Vector3 KeySeatedLocalPos = new Vector3(0.72f, 0.295f, -0.022f);

        // ====================================================================
        // Spawning Furnace Side Lock, 5 Dials, 4 Glowing Lines & Front Drawer
        // (Progressive 1-prop-per-frame exterior before door opens + lazy hidden interior/drawer!)
        // ====================================================================
        private void TryEnsureFurnacePropsSpawned(Transform furnaceRoom, bool includeInterior = true, bool includeDrawer = true)
        {
            if (furnaceRoom == null) return;
            if (ExpansionSaveState.Current.MountHollyCrestForged) return;

            while (_exteriorStage < 2)
            {
                int prev = _exteriorStage;
                StepBuildFurnaceExterior(furnaceRoom, allowSyncFallback: true);
                if (_exteriorStage == prev) return;
            }

            if (includeInterior && !_furnaceInteriorBuilt)
                TryBuildFurnaceInteriorIfReady(allowSyncFallback: true);

            if (includeDrawer && !_furnaceDrawerBuilt)
                TryBuildFurnaceDrawerIfReady(furnaceRoom, allowSyncFallback: true);
        }

        private void StepBuildFurnaceExterior(Transform furnaceRoom, bool allowSyncFallback)
        {
            if (furnaceRoom == null || _exteriorStage >= 2) return;
            if (ExpansionSaveState.Current.MountHollyCrestForged) return;

            var master = TravelMementoDisplay.FindNativeMaterial(furnaceRoom, "Bequest__MasterMaterial");
            var outline = TravelMementoDisplay.FindNativeMaterial(furnaceRoom, "Outline");
            if (master == null) return;

            Transform parent = furnaceRoom.Find("_STATIC") ?? furnaceRoom;

            // Stage 0: Side Lock iron housing (98 KB) + open-panel trigger
            if (_exteriorStage == 0)
            {
                if (!allowSyncFallback && !TravelMementoDisplay.IsSculptedPropReady(LockObjRes, 0.0020f))
                    return;

                // Furnace East wall mesh (Layer 2 - Just Receive) sits at X=+1.963 (pipe runs above at Y=1.623..1.675,
                // Furnace Grate begins at Z=-0.334). Lock backplate extends to local +Z=+0.060, so X=1.91 seats it
                // flush (~7mm embedded) into the wall with zero gap, while Z=-1.10 keeps the +102 deg open door clear.
                _sideLockRoot = new GameObject("CotR_Furnace_SideLock");
                _sideLockRoot.transform.SetParent(parent, false);
                _sideLockRoot.transform.localPosition = new Vector3(1.91f, 0.96f, -1.10f);
                _sideLockRoot.transform.localRotation = Quaternion.Euler(0f, 90f, 0f);

                // Cache vanilla East wall collider (stands 29cm inward at X=1.671 for the overhead pipe) so hover raycasts
                // aren't occluded when aiming at the wall-mounted side lock.
                var eastWallColTf = furnaceRoom.Find("_COLLIDERS/wall collider (1)");
                _eastWallCollider = eastWallColTf != null ? eastWallColTf.GetComponent<Collider>() : null;

                var housingGo = TravelMementoDisplay.SpawnSculptedPropLocal(
                    "LockHousing",
                    LockObjRes,
                    _sideLockRoot.transform,
                    Vector3.zero,
                    Quaternion.identity,
                    master,
                    outline,
                    outlineThickness: 0.0020f,
                    colliderSize: Vector3.zero,
                    colliderCenter: Vector3.zero);
                // Eliminate hard-edged cel specular discs on the flat bronze backplate under nearby point lights
                DisableSpecularOnProp(housingGo);

                // Open-panel trigger collider (re-entering inspect mode once unlocked)
                var openColGo = new GameObject("OpenPanelTrigger");
                openColGo.transform.SetParent(_sideLockRoot.transform, false);
                openColGo.transform.localPosition = new Vector3(0f, 0.28f, -0.04f);
                _openPanelCollider = openColGo.AddComponent<BoxCollider>();
                _openPanelCollider.size = new Vector3(0.92f, 0.54f, 0.12f);
                _openPanelCollider.isTrigger = true;

                _exteriorStage = 1;
                return; // Defer hinged door spawn to next frame so each frame stays <1 ms!
            }

            // Stage 1: Hinged iron cover door (34 KB) + keyhole trigger collider
            if (_exteriorStage == 1)
            {
                if (_sideLockRoot == null) { _exteriorStage = 0; return; }
                if (!allowSyncFallback && !TravelMementoDisplay.IsSculptedPropReady(DoorObjRes, 0.0018f))
                    return;

                var pivotGo = new GameObject("LockDoorPivot");
                pivotGo.transform.SetParent(_sideLockRoot.transform, false);
                pivotGo.transform.localPosition = new Vector3(-0.445f, 0f, -0.056f);
                _doorPivot = pivotGo.transform;

                TravelMementoDisplay.SpawnSculptedPropLocal(
                    "LockDoor",
                    DoorObjRes,
                    _doorPivot,
                    Vector3.zero,
                    Quaternion.identity,
                    master,
                    outline,
                    outlineThickness: 0.0018f,
                    colliderSize: Vector3.zero,
                    colliderCenter: Vector3.zero);

                // Keyhole trigger collider on the closed door (covers the whole side plate for generous aiming!)
                var khColGo = new GameObject("KeyholeTrigger");
                khColGo.transform.SetParent(_doorPivot, false);
                khColGo.transform.localPosition = new Vector3(0.445f, 0.28f, -0.02f);
                _keyholeCollider = khColGo.AddComponent<BoxCollider>();
                _keyholeCollider.size = new Vector3(0.92f, 0.56f, 0.14f);
                _keyholeCollider.isTrigger = true;

                if (_panelUnlockedToday)
                    _doorPivot.localEulerAngles = new Vector3(0f, DoorOpenYawDeg, 0f);

                _exteriorStage = 2;
                ExpansionCore.DebugInfo("[FurnaceBaronCrest] Spawned Furnace side keyhole cover plate (interior & drawer deferred).");
            }
        }

        private void QueueInteriorPreloadsIfNeeded()
        {
            if (_interiorPreloadQueued) return;
            _interiorPreloadQueued = true;
            TravelMementoDisplay.PreloadSculptedPropAsync(KeyObjRes, 0.0010f);
            TravelMementoDisplay.PreloadSculptedPropAsync(ColorButtonObjRes, 0.0010f);
            if (_dialsAtlasTex == null) TravelMementoDisplay.QueueEmbeddedTextureDecode(DialsAtlasRes, mipChain: false);
            if (_veiledScriptTex == null) TravelMementoDisplay.QueueEmbeddedTextureDecode(VeiledScriptRes, mipChain: false);
        }

        private void QueueDrawerPreloadsIfNeeded()
        {
            if (_drawerPreloadQueued) return;
            _drawerPreloadQueued = true;
            TravelMementoDisplay.PreloadSculptedPropAsync(CastPlateObjRes, 0.0012f);
            TravelMementoDisplay.PreloadSculptedPropAsync(DrawerObjRes, 0.0020f);
            TravelMementoDisplay.PreloadSculptedPropAsync(CrestObjRes, 0.0010f, skipObjects: ForgeCrestSkipObjects);
        }

        private void TryBuildFurnaceInteriorIfReady(bool allowSyncFallback)
        {
            if (_furnaceInteriorBuilt || _sideLockRoot == null || _doorPivot == null) return;

            if (!allowSyncFallback)
            {
                if (!TravelMementoDisplay.IsSculptedPropReady(KeyObjRes, 0.0010f)) return;
                if (!TravelMementoDisplay.IsSculptedPropReady(ColorButtonObjRes, 0.0010f)) return;
                if (_dialsAtlasTex == null && !TravelMementoDisplay.TryGetCachedEmbeddedTexture(DialsAtlasRes, out _dialsAtlasTex))
                {
                    TravelMementoDisplay.QueueEmbeddedTextureDecode(DialsAtlasRes, mipChain: false);
                    return;
                }
                if (_veiledScriptTex == null && !TravelMementoDisplay.TryGetCachedEmbeddedTexture(VeiledScriptRes, out _veiledScriptTex))
                {
                    TravelMementoDisplay.QueueEmbeddedTextureDecode(VeiledScriptRes, mipChain: false);
                    return;
                }
            }

            var master = TravelMementoDisplay.FindNativeMaterial(_activeFurnaceRoot, "Bequest__MasterMaterial");
            var outline = TravelMementoDisplay.FindNativeMaterial(_activeFurnaceRoot, "Outline");
            if (master == null) return;

            EnsureTexturesAndFont();

            // 3D Furnace Key mounted under a barrel-aligned pivot so it slides straight into the keyhole
            // with its warded bit pointing down (-Y) and turns cleanly 90 deg clockwise around its own shank axis!
            var keyPivotGo = new GameObject("SeatedFurnaceKeyPivot");
            keyPivotGo.transform.SetParent(_doorPivot, false);
            keyPivotGo.transform.localPosition = KeySeatedLocalPos;
            keyPivotGo.transform.localRotation = Quaternion.identity;
            _seatedKeyPivot = keyPivotGo.transform;

            _seatedKeyGo = TravelMementoDisplay.SpawnSculptedPropLocal(
                "SeatedFurnaceKey",
                KeyObjRes,
                _seatedKeyPivot,
                new Vector3(0f, -KeyShankCenterY * KeyMeshScale, 0f),
                Quaternion.identity,
                master,
                outline,
                outlineThickness: 0.0010f,
                colliderSize: Vector3.zero,
                colliderCenter: Vector3.zero);
            if (_seatedKeyGo != null)
            {
                _seatedKeyGo.transform.localScale = Vector3.one * KeyMeshScale;
                _seatedKeyGo.SetActive(_panelUnlockedToday);
            }

            // Build the 5 bronze-etched interactive dials, bottom 8-color button, and 4 glowing left-tablet lines
            BuildInteractiveDials(_sideLockRoot.transform);
            BuildColorDomeButton(_sideLockRoot.transform, master, outline);
            BuildHearthInscriptionTablet(_sideLockRoot.transform);

            _furnaceInteriorBuilt = true;
            ExpansionCore.DebugInfo("[FurnaceBaronCrest] Attached recessed Furnace dials, inscription tablet & seated key.");
        }

        private void TryBuildFurnaceDrawerIfReady(Transform furnaceRoom, bool allowSyncFallback)
        {
            if (_furnaceDrawerBuilt || furnaceRoom == null) return;

            if (!allowSyncFallback)
            {
                if (!TravelMementoDisplay.IsSculptedPropReady(CastPlateObjRes, 0.0012f)) return;
                if (!TravelMementoDisplay.IsSculptedPropReady(DrawerObjRes, 0.0020f)) return;
                if (!TravelMementoDisplay.IsSculptedPropReady(CrestObjRes, 0.0010f, skipObjects: ForgeCrestSkipObjects)) return;
            }

            var master = TravelMementoDisplay.FindNativeMaterial(furnaceRoom, "Bequest__MasterMaterial");
            var outline = TravelMementoDisplay.FindNativeMaterial(furnaceRoom, "Outline");
            if (master == null) return;

            BuildFurnaceCrestDrawer(furnaceRoom, master, outline);
            _furnaceDrawerBuilt = _drawerRoot != null;
            if (_furnaceDrawerBuilt)
                ExpansionCore.DebugInfo("[FurnaceBaronCrest] Attached Furnace front lower Crest forge bed onto vanilla Mold drawer.");
        }

        private void BuildInteractiveDials(Transform panelRoot)
        {
            // Transparent shader so only the circular bronze medallion renders & spins (zero dark square around dials!).
            // Note: Sprites/Default ignores _MainTex_ST, so each dial owns a dedicated 4-vert mesh whose UVs are updated directly.
            Shader dialShader = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Transparent") ?? Shader.Find("Unlit/Texture");
            float[] dialXs = { -0.044f, 0.058f, 0.160f, 0.262f, 0.364f };

            for (int i = 0; i < 5; i++)
            {
                var dialGo = new GameObject($"CotR_FurnaceDial_{i}");
                dialGo.transform.SetParent(panelRoot, false);
                dialGo.transform.localPosition = new Vector3(dialXs[i], 0.365f, -0.027f);
                dialGo.transform.localRotation = Quaternion.identity;

                var faceGo = new GameObject("Face");
                faceGo.transform.SetParent(dialGo.transform, false);
                faceGo.transform.localPosition = Vector3.zero;
                faceGo.transform.localRotation = Quaternion.identity;
                faceGo.transform.localScale = new Vector3(0.088f, 0.088f, 1f);

                var mesh = new Mesh
                {
                    name = $"CotR_FurnaceDialMesh_{i}",
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                mesh.vertices = new Vector3[]
                {
                    new Vector3(-0.5f, -0.5f, 0f),
                    new Vector3( 0.5f, -0.5f, 0f),
                    new Vector3( 0.5f,  0.5f, 0f),
                    new Vector3(-0.5f,  0.5f, 0f)
                };
                mesh.normals = new Vector3[]
                {
                    -Vector3.forward, -Vector3.forward, -Vector3.forward, -Vector3.forward
                };
                mesh.triangles = new int[] { 0, 3, 2, 0, 2, 1 };

                var mf = faceGo.AddComponent<MeshFilter>();
                mf.sharedMesh = mesh;

                var mr = faceGo.AddComponent<MeshRenderer>();
                var mat = new Material(dialShader)
                {
                    name = $"CotR_FurnaceDialMat_{i}",
                    hideFlags = HideFlags.DontUnloadUnusedAsset,
                    mainTexture = _dialsAtlasTex,
                    color = Color.white
                };
                mr.sharedMaterial = mat;

                var col = dialGo.AddComponent<BoxCollider>();
                col.size = new Vector3(0.100f, 0.100f, 0.05f);
                col.isTrigger = true;

                _dialTransforms[i] = dialGo.transform;
                _dialRenderers[i] = mr;
                _dialMeshes[i] = mesh;
                _dialMaterials[i] = mat;
                _dialColliders[i] = col;
                ApplyDialUv(i);
            }
        }

        private void ApplyDialUv(int dialIndex)
        {
            if (dialIndex < 0 || dialIndex >= 5) return;
            var mesh = _dialMeshes[dialIndex];
            if (mesh == null) return;
            int col = ((_dialIndices[dialIndex] % 8) + 8) % 8;
            // Row 0 is top of PNG (UV y = 0.8..1.0), Row 4 is bottom (UV y = 0.0..0.2).
            // Small 1% inset prevents bilinear bleeding from neighboring atlas cells.
            float u0 = (col + 0.01f) / 8f;
            float u1 = (col + 0.99f) / 8f;
            float v0 = (4 - dialIndex + 0.01f) / 5f;
            float v1 = (4 - dialIndex + 0.99f) / 5f;
            mesh.uv = new Vector2[]
            {
                new Vector2(u0, v0),
                new Vector2(u1, v0),
                new Vector2(u1, v1),
                new Vector2(u0, v1)
            };
        }

        private void BuildColorDomeButton(Transform panelRoot, Material master, Material outline)
        {
            var btnRoot = new GameObject("CotR_FurnaceColorButton");
            btnRoot.transform.SetParent(panelRoot, false);
            btnRoot.transform.localPosition = new Vector3(0.160f, 0.155f, -0.022f);
            _buttonTf = btnRoot.transform;

            var btnProp = TravelMementoDisplay.SpawnSculptedPropLocal(
                "ColorButtonMesh",
                ColorButtonObjRes,
                btnRoot.transform,
                Vector3.zero,
                Quaternion.identity,
                master,
                outline,
                outlineThickness: 0.0010f,
                colliderSize: Vector3.zero,
                colliderCenter: Vector3.zero);

            Shader domeSh = Shader.Find("Standard") ?? Shader.Find("Unlit/Color");
            _buttonMat = new Material(domeSh) // perf-ok: created once per Furnace interior build
            {
                name = "CotR_FurnaceColorButtonMat",
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            if (_buttonMat.HasProperty("_Glossiness")) _buttonMat.SetFloat("_Glossiness", 0.78f);
            if (_buttonMat.HasProperty("_Metallic")) _buttonMat.SetFloat("_Metallic", 0.12f);
            _buttonMat.EnableKeyword("_EMISSION");

            if (btnProp != null)
            {
                var meshTf = btnProp.transform.Find("Mesh");
                var mr = meshTf != null ? meshTf.GetComponent<MeshRenderer>() : null;
                if (mr != null)
                {
                    _buttonRenderer = mr;
                    var mats = mr.sharedMaterials;
                    bool boundDome = false;
                    for (int i = 0; i < mats.Length; i++)
                    {
                        if (mats[i] != null && mats[i].name != null &&
                            mats[i].name.IndexOf("glass", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            mats[i] = _buttonMat;
                            boundDome = true;
                        }
                    }
                    if (!boundDome && mats.Length > 0)
                        mats[mats.Length - 1] = _buttonMat;
                    mr.sharedMaterials = mats;
                }
            }

            var col = btnRoot.AddComponent<BoxCollider>();
            col.size = new Vector3(0.148f, 0.148f, 0.06f);
            col.isTrigger = true;
            _buttonCollider = col;

            ApplyButtonVisuals();
        }

        private void ApplyButtonVisuals()
        {
            Color c = ButtonColors[((_buttonColorIndex % ButtonColors.Length) + ButtonColors.Length) % ButtonColors.Length];
            if (_buttonMat != null)
            {
                _buttonMat.color = c;
                if (_buttonMat.HasProperty("_Color")) _buttonMat.SetColor("_Color", c);
                if (_buttonMat.HasProperty("_EmissionColor")) _buttonMat.SetColor("_EmissionColor", c * 0.62f);
            }
        }

        private void BuildHearthInscriptionTablet(Transform panelRoot)
        {
            // 3 balanced lines mirroring the 45-letter Atelier stanza:
            //   Line 1: "These vying plans" (3 x 5-letter veiled word clusters when unlit)
            //   Line 2: "Forge Baron Crest" (always glowing)
            //   Line 3: "Among Hewam" + "blest" on the SAME horizontal line, each independently illuminated!
            string[] lines =
            {
                "These vying plans",
                "Forge Baron Crest",
                "Among Hewam",
                "blest"
            };
            float[] lineXs = { -0.282f, -0.282f, -0.335f, -0.168f };
            float[] lineYs = {  0.400f,  0.280f,  0.160f,  0.160f };
            float[] veilXs = { -0.282f, -0.282f, -0.326f, -0.178f };
            float[] veilWidths = { 0.274f, 0.274f, 0.178f, 0.072f };
            float[] textBoxWidths = { 0.302f, 0.302f, 0.210f, 0.092f };
            TextAlignmentOptions[] aligns =
            {
                TextAlignmentOptions.Center,
                TextAlignmentOptions.Center,
                TextAlignmentOptions.Right,
                TextAlignmentOptions.Left
            };

            Shader spriteShader = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Transparent");
            TMP_FontAsset font = _scriptFont;

            for (int i = 0; i < 4; i++)
            {
                float lx = lineXs[i];
                float ly = lineYs[i];

                // 1. Soot-veiled unreadable etched grooves (per-row UV slice from 512x512 4-row atlas so
                //    Line 1 unmistakably shows three 5-letter word blocks even before illumination!)
                var veilGo = new GameObject($"CotR_VeiledLine_{i}");
                veilGo.transform.SetParent(panelRoot, false);
                veilGo.transform.localPosition = new Vector3(veilXs[i], ly, -0.015f);
                veilGo.transform.localRotation = Quaternion.identity;
                veilGo.transform.localScale = new Vector3(veilWidths[i], 0.068f, 1f);

                // Row 0 is top of PNG (UV v = 0.75..1.00), Row 3 is bottom (UV v = 0.00..0.25)
                float v0 = (3 - i + 0.02f) / 4f;
                float v1 = (3 - i + 0.98f) / 4f;
                var vMesh = new Mesh
                {
                    name = $"CotR_VeiledLineMesh_{i}",
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                vMesh.vertices = new Vector3[]
                {
                    new Vector3(-0.5f, -0.5f, 0f),
                    new Vector3( 0.5f, -0.5f, 0f),
                    new Vector3( 0.5f,  0.5f, 0f),
                    new Vector3(-0.5f,  0.5f, 0f)
                };
                vMesh.normals = new Vector3[]
                {
                    -Vector3.forward, -Vector3.forward, -Vector3.forward, -Vector3.forward
                };
                vMesh.uv = new Vector2[]
                {
                    new Vector2(0.01f, v0),
                    new Vector2(0.99f, v0),
                    new Vector2(0.99f, v1),
                    new Vector2(0.01f, v1)
                };
                vMesh.triangles = new int[] { 0, 3, 2, 0, 2, 1 };
                veilGo.AddComponent<MeshFilter>().sharedMesh = vMesh;
                _veiledMeshes[i] = vMesh;

                var vMat = new Material(spriteShader)
                {
                    name = $"CotR_VeiledScriptMat_{i}",
                    hideFlags = HideFlags.DontUnloadUnusedAsset,
                    mainTexture = _veiledScriptTex,
                    color = new Color(0.84f, 0.76f, 0.68f, i == 1 ? 0f : 0.82f)
                };
                veilGo.AddComponent<MeshRenderer>().sharedMaterial = vMat;
                _veiledMats[i] = vMat;

                // 2. Glowing handwritten TMP line (completely invisible at glow == 0; large bold blazing script when lit!)
                var textGo = new GameObject($"CotR_GlowLine_{i}");
                textGo.transform.SetParent(panelRoot, false);
                textGo.transform.localPosition = new Vector3(lx, ly, -0.017f);
                textGo.transform.localRotation = Quaternion.identity;

                var tmp = textGo.AddComponent<TextMeshPro>();
                if (font != null) tmp.font = font;
                tmp.text = lines[i];
                tmp.fontSize = 0.35f;
                tmp.fontStyle = FontStyles.Bold;
                tmp.alignment = aligns[i];
                tmp.enableWordWrapping = false;
                var rt = tmp.rectTransform;
                rt.sizeDelta = new Vector2(textBoxWidths[i], 0.082f);
                tmp.margin = Vector4.zero;
                tmp.color = new Color(1.0f, 0.74f, 0.30f, i == 1 ? 1f : 0f);
                tmp.ForceMeshUpdate(true, true);

                _lineTexts[i] = tmp;
                _lineGlow[i] = (i == 1) ? 1f : 0f;
            }
        }

        private void BuildFurnaceCrestDrawer(Transform furnaceRoom, Material master, Material outline)
        {
            Transform vanillaMold = furnaceRoom != null ? furnaceRoom.Find("_GAMEPLAY/Mold") : null;
            Transform crestMountParent;
            Vector3 crestLocalPos;

            if (vanillaMold != null)
            {
                // Reuse vanilla Furnace's built-in red 4-bolt sliding casting drawer (`_GAMEPLAY/Mold`)!
                // Closed localPosition is (0.0199, 0.5418, +0.231); sliding to Z=-0.46 opens the red bolted plate itself
                // out of the Furnace hearth so the drawer never materializes out of solid wall!
                _usingVanillaMold = true;
                _vanillaMoldInitialPos = vanillaMold.localPosition;
                _drawerClosedLocalPos = _vanillaMoldInitialPos;
                _drawerOpenLocalPos = new Vector3(_vanillaMoldInitialPos.x, _vanillaMoldInitialPos.y, -0.46f);
                _drawerSlideTf = vanillaMold;
                _moldCollider = vanillaMold.GetComponent<Collider>();
                if (_drawerOpenToday)
                    _drawerSlideTf.localPosition = _drawerOpenLocalPos;

                // Mount our Crest + thin dark sand-cast bed plate + forge FX as a child of vanilla Mold,
                // compensating for Mold's 180-deg Y rotation and 1.1907 Y scale so proportions match Furnace room space 1:1.
                _drawerRoot = new GameObject("CotR_Furnace_CrestDrawerRoot");
                _drawerRoot.transform.SetParent(vanillaMold, false);
                float invScaleY = vanillaMold.localScale.y > 0.01f ? (1f / vanillaMold.localScale.y) : 1f;
                _drawerRoot.transform.localPosition = new Vector3(0f, 0.050f, 0f);
                _drawerRoot.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
                _drawerRoot.transform.localScale = new Vector3(1f, invScaleY, 1f);

                // Sculpted foundry sand-cast iron mold bed covering the vanilla key indentation beneath the Baron's Crest
                var castPlate = TravelMementoDisplay.SpawnSculptedPropLocal(
                    "ForgeSandCastPlate",
                    CastPlateObjRes,
                    _drawerRoot.transform,
                    new Vector3(0f, 0.001f, -0.02f),
                    Quaternion.identity,
                    master,
                    outline,
                    outlineThickness: 0.0012f,
                    colliderSize: Vector3.zero,
                    colliderCenter: Vector3.zero);
                if (castPlate != null)
                    DisableSpecularOnProp(castPlate);

                crestMountParent = _drawerRoot.transform;
                crestLocalPos = new Vector3(0f, 0.012f, -0.04f);
            }
            else
            {
                // Fallback if vanilla `_GAMEPLAY/Mold` is ever absent
                _usingVanillaMold = false;
                Transform fallbackParent = furnaceRoom.Find("_STATIC") ?? furnaceRoom;
                _drawerRoot = new GameObject("CotR_Furnace_CrestDrawerRoot");
                _drawerRoot.transform.SetParent(fallbackParent, false);
                _drawerRoot.transform.localPosition = Vector3.zero;
                _drawerRoot.transform.localRotation = Quaternion.identity;

                _drawerClosedLocalPos = new Vector3(0.02f, 0.46f, 0.26f);
                _drawerOpenLocalPos = new Vector3(0.02f, 0.46f, -0.44f);

                var drawerGo = TravelMementoDisplay.SpawnSculptedPropLocal(
                    "DrawerTray",
                    DrawerObjRes,
                    _drawerRoot.transform,
                    _drawerOpenToday ? _drawerOpenLocalPos : _drawerClosedLocalPos,
                    Quaternion.identity,
                    master,
                    outline,
                    outlineThickness: 0.0020f,
                    colliderSize: Vector3.zero,
                    colliderCenter: Vector3.zero);
                if (drawerGo == null) return;
                DisableSpecularOnProp(drawerGo);
                _drawerSlideTf = drawerGo.transform;
                crestMountParent = _drawerSlideTf;
                crestLocalPos = new Vector3(0f, 0.060f, -0.06f);
            }

            // Hero 3D Crest of Mount Holly resting face-up on the forge casting bed (bare forged metal without silk cord/tassel!)
            _crestWorldGo = TravelMementoDisplay.SpawnSculptedPropLocal(
                "CotR_MountHollyCrest_WorldProp",
                CrestObjRes,
                crestMountParent,
                crestLocalPos,
                Quaternion.identity,
                master,
                outline,
                outlineThickness: 0.0010f,
                colliderSize: new Vector3(0.42f, 0.24f, 0.44f),
                colliderCenter: new Vector3(0f, 0.08f, 0f),
                skipObjects: ForgeCrestSkipObjects);

            if (_crestWorldGo != null)
            {
                var meshTf = _crestWorldGo.transform.Find("Mesh");
                _crestMeshRenderer = meshTf != null ? meshTf.GetComponent<MeshRenderer>() : null;
                if (_crestMeshRenderer != null)
                {
                    _crestFinalMats = _crestMeshRenderer.sharedMaterials;
                    Shader unlitCol = Shader.Find("Unlit/Color") ?? Shader.Find("Standard");
                    _crestMoltenMat = new Material(unlitCol)
                    {
                        name = "CotR_CrestMoltenCooldownMat",
                        hideFlags = HideFlags.DontUnloadUnusedAsset,
                        color = new Color(1.0f, 0.85f, 0.45f, 1f)
                    };
                }
                _crestWorldGo.SetActive(_drawerOpenToday && _crestReadyForPickupToday);
            }

            // Dynamic forge glow light inside drawer
            var lGo = new GameObject("CrestForgeLight");
            lGo.transform.SetParent(crestMountParent, false);
            lGo.transform.localPosition = crestLocalPos + new Vector3(0f, 0.22f, 0f);
            _crestForgeLight = lGo.AddComponent<Light>();
            _crestForgeLight.type = LightType.Point;
            _crestForgeLight.color = new Color(1.0f, 0.52f, 0.14f, 1f);
            _crestForgeLight.intensity = 0f;
            _crestForgeLight.range = 2.4f;
            _crestForgeLight.shadows = LightShadows.None;

            // Subtle rising ember/steam sparks ParticleSystem inside drawer
            var fxGo = new GameObject("CrestEmberParticles");
            fxGo.transform.SetParent(crestMountParent, false);
            fxGo.transform.localPosition = crestLocalPos + new Vector3(0f, 0.03f, 0f);
            fxGo.transform.localEulerAngles = new Vector3(-90f, 0f, 0f);
            _crestEmberFx = fxGo.AddComponent<ParticleSystem>();
            var main = _crestEmberFx.main;
            main.startLifetime = CurveConst(main.startLifetime, 1.25f);
            main.startSpeed = CurveConst(main.startSpeed, 0.32f);
            main.startSize = CurveConst(main.startSize, 0.018f);
            main.startColor = GradConst(main.startColor, new Color(1.0f, 0.62f, 0.18f, 0.92f));
            main.gravityModifier = CurveConst(main.gravityModifier, -0.08f);
            main.maxParticles = 48;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            var em = _crestEmberFx.emission;
            em.rateOverTime = CurveConst(em.rateOverTime, 0f);
            var shape = _crestEmberFx.shape;
            shape.shapeType = ParticleSystemShapeType.Circle;
            shape.radius = 0.14f;
            var psr = fxGo.GetComponent<ParticleSystemRenderer>();
            if (psr != null)
            {
                if (_cachedCrestEmberMat == null)
                {
                    Shader pSh = Shader.Find("Particles/Standard Unlit") ?? Shader.Find("Sprites/Default");
                    if (pSh != null)
                    {
                        _cachedCrestEmberMat = new Material(pSh)
                        {
                            name = "CotR_CrestEmberMat",
                            hideFlags = HideFlags.DontUnloadUnusedAsset,
                            color = new Color(1.0f, 0.72f, 0.28f, 0.95f)
                        };
                    }
                }
                if (_cachedCrestEmberMat != null)
                    psr.sharedMaterial = _cachedCrestEmberMat;
            }
            _crestEmberFx.Stop();

            // Keep drawer hidden until unlocked/cutscene opens it so it never interferes with vanilla Furnace Mold!
            _drawerRoot.SetActive(_drawerOpenToday);
        }

        // ====================================================================
        // Condition Evaluation (4 Inscription Lines + Blue Button)
        // ====================================================================
        private bool AreDialsCorrect()
        {
            for (int i = 0; i < 5; i++)
            {
                if (_dialIndices[i] != TargetDialIndices[i]) return false;
            }
            return true;
        }

        private bool IsAmongHewamMet()
        {
#if DEBUG
            if (_debugForce40Rooms) return true;
#endif
            return CountDraftedManorRooms() >= RequiredManorRooms;
        }

        private static bool IsBlestMet()
        {
            return VerraSacredChapel.IsBlessingOfTheHewamActive;
        }

        private static int CountDraftedManorRooms()
        {
            var gm = GridManager.Instance;
            var inst = gm != null ? gm.InstantiatedRoomList : null;
            if (inst == null) return 0;

            int count = 0;
            for (int i = 0; i < inst.Count; i++)
            {
                var r = inst[i];
                if (r == null) continue;
                Vector3 p = r.transform.position;
                // Count valid rooms on the 5x9 Manor grid (X in [9.8..59.8], Z in [9.8..99.8])
                if (p.x >= 9.5f && p.x <= 60.5f && p.z >= 9.5f && p.z <= 100.5f && p.y > -3.0f && p.y < 6.0f)
                    count++;
            }
            return count;
        }

        private void UpdateInscriptionGlows(float dt, float cobaltSurge)
        {
            bool dialsOk = AreDialsCorrect();
            if (dialsOk && !_prevDialsSolved && _panelUnlockedToday)
            {
                ExpansionAudioService.PlayOneShot2D("Key Up 2", 0.50f, 0.88f, MixerBus.Gameplay);
            }
            _prevDialsSolved = dialsOk;

            bool[] met =
            {
                dialsOk,           // Row 0: "These vying plans"
                true,              // Row 1: "Forge Baron Crest" (always glows!)
                IsAmongHewamMet(), // Row 2: "Among Hewam" (>= 40 rooms)
                IsBlestMet()       // Row 3: "Blest" (Blessing of the Hewam)
            };

            Color amberGlow = new Color(1.00f, 0.72f, 0.28f, 1f);
            Color cobaltGlow = new Color(0.32f, 0.76f, 1.00f, 1f);
            Color activeTint = Color.Lerp(amberGlow, cobaltGlow, cobaltSurge);

            for (int i = 0; i < 4; i++)
            {
                float target = met[i] ? 1f : 0f;
                _lineGlow[i] = Mathf.MoveTowards(_lineGlow[i], target, dt * 1.45f);
                float g = _lineGlow[i];

                if (_lineTexts[i] != null)
                {
                    float pulse = g > 0.5f ? (0.94f + 0.06f * Mathf.Sin(Time.unscaledTime * 3.1f + i * 1.3f)) : 1f;
                    _lineTexts[i].color = new Color(activeTint.r * pulse, activeTint.g * pulse, activeTint.b * pulse, g);
                }
                if (_veiledMats[i] != null)
                {
                    _veiledMats[i].color = new Color(0.75f, 0.68f, 0.62f, (1f - g) * 0.78f);
                }
            }
        }

        // ====================================================================
        // State Machine: Key Turn -> Interactive Panel -> Forge Cutscene
        // ====================================================================
        private void BeginKeyInsertAndOpen()
        {
            if (_sideLockRoot == null || _doorPivot == null) return;
            if (!_furnaceInteriorBuilt)
                TryBuildFurnaceInteriorIfReady(allowSyncFallback: true);
            QueueDrawerPreloadsIfNeeded();

            ClearHoverCursors();
            EastGardenRosewaryRewardController.MarkKeyInsertedIntoFurnace();
            _panelUnlockedToday = true;

            FreezePlayerForSequence(hideHud: false);
            SetupCameraLerpToPanel();

            if (_seatedKeyPivot != null)
            {
                _seatedKeyPivot.localPosition = KeyInsertStartLocalPos;
                _seatedKeyPivot.localRotation = Quaternion.Euler(0f, 0f, 90f);
            }
            if (_seatedKeyGo != null)
                _seatedKeyGo.SetActive(true);

            ExpansionAudioService.PlayOneShot2D("Key Up 2", 0.56f, 0.90f, MixerBus.Gameplay);
            _state = State.KeyInsertAndOpen;
            _stateElapsed = 0f;
        }

        private void EnterPanelInspectMode()
        {
            if (_sideLockRoot == null) return;
            if (!_furnaceInteriorBuilt)
                TryBuildFurnaceInteriorIfReady(allowSyncFallback: true);
            QueueDrawerPreloadsIfNeeded();

            ClearHoverCursors();
            FreezePlayerForSequence(hideHud: false);
            SetupCameraLerpToPanel();
            if (_camTf != null)
            {
                _camTf.position = _camTargetPos;
                _camTf.rotation = _camTargetRot;
            }
            UnlockMouseForPanel(true);
            _panelUsingControllerFocus = ExpansionInputService.IsControllerActive();
            _panelFocusIndex = 0;
            ExpansionInputService.ResetNavigationRepeat();
            _state = State.PanelInspect;
            _stateElapsed = 0f;
        }

        private void BeginSolveIgnitionBeat()
        {
            if (!_furnaceDrawerBuilt && _activeFurnaceRoot != null)
                TryBuildFurnaceDrawerIfReady(_activeFurnaceRoot, allowSyncFallback: true);

            UnlockMouseForPanel(false);
            NativeBlueprintUi.SetGlobalCursorIndex(0);
            SetHudHidden(true);
            // Play Flames of Blue 3 ONCE here (20s musical stinger spans the entire ignition -> drawer -> cooling arc).
            ExpansionAudioService.PlayOneShot2D("Flames of Blue 3", 0.72f, 1.0f, MixerBus.Gameplay);
            _state = State.SolveIgnitionBeat;
            _stateElapsed = 0f;
            _playedDrawerScrape = false;
            _playedQuenchSfx = false;
        }

        private void TickStateMachine()
        {
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            _stateElapsed += dt;

            // Keep FPS frozen while in panel inspect / cutscene (guards against QuickUnfreeze!)
            if (_frozenFps != null)
            {
                _frozenFps.m_CanMove = false;
                _frozenFps.m_CanRotate = false;
            }

            switch (_state)
            {
                case State.KeyInsertAndOpen:
                    TickKeyInsertAndOpen(dt);
                    break;
                case State.PanelInspect:
                    TickPanelInspect(dt);
                    break;
                case State.SolveIgnitionBeat:
                    TickSolveIgnitionBeat(dt);
                    break;
                case State.CutscenePanToDrawer:
                    TickCutscenePanToDrawer(dt);
                    break;
                case State.CutsceneOpenDrawer:
                    TickCutsceneOpenDrawer(dt);
                    break;
                case State.CutsceneCoolCrest:
                    TickCutsceneCoolCrest(dt);
                    break;
                case State.CutsceneRestoreControl:
                    TickCutsceneRestoreControl(dt);
                    break;
            }
        }

        private void TickKeyInsertAndOpen(float dt)
        {
            // 0.0..0.55s: camera frames panel & key slides into keyhole
            // 0.55..1.05s: key turns 90 deg clockwise with iron clunk
            // 1.05..2.05s: hinged iron cover door swings outward (+102 deg) into the room
            float tCam = Mathf.Clamp01(_stateElapsed / 0.75f);
            float smCam = tCam * tCam * (3f - 2f * tCam);
            if (_camTf != null)
            {
                _camTf.position = Vector3.Lerp(_camStartPos, _camTargetPos, smCam);
                _camTf.rotation = Quaternion.Slerp(_camStartRot, _camTargetRot, smCam);
            }

            if (_seatedKeyPivot != null)
            {
                if (_stateElapsed <= 0.55f)
                {
                    float ti = Mathf.Clamp01(_stateElapsed / 0.55f);
                    _seatedKeyPivot.localPosition = Vector3.Lerp(
                        KeyInsertStartLocalPos,
                        KeySeatedLocalPos,
                        ti * ti * (3f - 2f * ti));
                    _seatedKeyPivot.localRotation = Quaternion.Euler(0f, 0f, 90f);
                }
                else if (_stateElapsed <= 1.05f)
                {
                    float tt = Mathf.Clamp01((_stateElapsed - 0.55f) / 0.50f);
                    // Rotate 90 deg clockwise around shank axis (from vertical bit-down 90 deg -> horizontal 0 deg)
                    float ang = Mathf.Lerp(90f, 0f, tt * tt * (3f - 2f * tt));
                    _seatedKeyPivot.localPosition = KeySeatedLocalPos;
                    _seatedKeyPivot.localRotation = Quaternion.Euler(0f, 0f, ang);
                }
                else
                {
                    _seatedKeyPivot.localPosition = KeySeatedLocalPos;
                    _seatedKeyPivot.localRotation = Quaternion.identity;
                }
            }

            if (_stateElapsed >= 1.05f && _doorPivot != null)
            {
                if (!_playedDrawerScrape)
                {
                    _playedDrawerScrape = true;
                    ExpansionAudioService.PlayOneShot2D("Safe Open 1", 0.48f, 1.05f, MixerBus.Gameplay);
                }
                float td = Mathf.Clamp01((_stateElapsed - 1.05f) / 0.95f);
                float smD = td * td * (3f - 2f * td);
                _doorPivot.localEulerAngles = new Vector3(0f, Mathf.Lerp(0f, DoorOpenYawDeg, smD), 0f);
            }

            UpdateInscriptionGlows(dt, cobaltSurge: 0f);

            if (_stateElapsed >= 2.08f)
            {
                _playedDrawerScrape = false;
                UnlockMouseForPanel(true);
                _panelUsingControllerFocus = ExpansionInputService.IsControllerActive();
                _panelFocusIndex = 0;
                ExpansionInputService.ResetNavigationRepeat();
                _state = State.PanelInspect;
                _stateElapsed = 0f;
            }
        }

        private void TickPanelInspect(float dt)
        {
            // Keep Blueprint Menu closed if player hits Tab
            if (NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen())
            {
                ExitPanelInspectMode();
                return;
            }

            if (ExpansionInputService.IsUiCancelDown(allowRightClick: false))
            {
                ExitPanelInspectMode();
                return;
            }

            // Maintain unlocked UI pointer (CustomCursorRenderer.LateUpdate overrides Cursor.lockState unless unlocked!)
            NativeBlueprintUi.SetCustomCursorLock(false);
            if (Cursor.lockState != CursorLockMode.None || !Cursor.visible)
                UnlockMouseForPanel(true);

            UpdateInscriptionGlows(dt, cobaltSurge: 0f);
            AnimatePanelMicroFeedback(dt);

            if (ExpansionInputService.DidMouseMoveThisFrame())
                _panelUsingControllerFocus = false;

            // Controller / keyboard navigation across the 5 dials (0..4) + bottom color button (5).
            // Left/Right strictly moves focus between dials/button and NEVER rotates the target dial on that frame.
            Vector2Int nav = ExpansionInputService.GetNavigationPulse(includeKeyboardArrows: true);
            int ctrlStepDir = 0;
            if (nav.x != 0)
            {
                _panelUsingControllerFocus = true;
                _panelFocusIndex = (_panelFocusIndex + (nav.x > 0 ? 1 : -1) + 6) % 6;
                NativeItemFoundShowcase.PlaySoftClickSound();
            }
            else
            {
                if (nav.y > 0 || ExpansionInputService.IsUiConfirmDown() || ExpansionInputService.IsUseItemDown() || ExpansionInputService.IsShoulderNextDown())
                    ctrlStepDir = 1;
                else if (nav.y < 0 || ExpansionInputService.IsUseItem2Down() || ExpansionInputService.IsShoulderPrevDown())
                    ctrlStepDir = -1;

                if (ctrlStepDir != 0)
                    _panelUsingControllerFocus = true;
            }

            if (_panelUsingControllerFocus)
            {
                _hoveredDialIndex = _panelFocusIndex < 5 ? _panelFocusIndex : -1;
                _hoveredButton = (_panelFocusIndex == 5);
                NativeBlueprintUi.SetGlobalCursorIndex(5);

                if (ctrlStepDir != 0)
                {
                    if (_hoveredButton)
                    {
                        _buttonColorIndex = (_buttonColorIndex + ctrlStepDir + ButtonColors.Length) % ButtonColors.Length;
                        _buttonPressPulse = 1f;
                        ApplyButtonVisuals();
                        ExpansionAudioService.PlayOneShot2D("Pickup&Clicks77 - BequestClick", 0.62f, 0.86f + _buttonColorIndex * 0.03f, MixerBus.Gameplay);
                    }
                    else if (_hoveredDialIndex >= 0 && _hoveredDialIndex < 5)
                    {
                        _dialIndices[_hoveredDialIndex] = (_dialIndices[_hoveredDialIndex] + ctrlStepDir + 8) % 8;
                        _dialSpinPulse[_hoveredDialIndex] = 1f;
                        ApplyDialUv(_hoveredDialIndex);
                        ExpansionAudioService.PlayOneShot2D("Pickup&Clicks77 - BequestClick", 0.55f, 1.04f, MixerBus.Gameplay);
                    }
                }
            }

            // Live hover feedback (5-POINTER cursor + subtle scale highlight) & click raycast on the 5 dials and bottom button
            bool leftClick = Input.GetMouseButtonDown(0);
            bool rightClick = Input.GetMouseButtonDown(1);
            float now = Time.unscaledTime;
            bool shouldSweep = leftClick || rightClick || (!_panelUsingControllerFocus && now >= _nextPanelHoverRaycastAt);

            if (shouldSweep && _cachedMainCam != null)
            {
                _nextPanelHoverRaycastAt = now + 0.04f;
                Ray ray = _cachedMainCam.ScreenPointToRay(Input.mousePosition);
                var hits = Physics.RaycastAll(ray, 3.0f, ~0, QueryTriggerInteraction.Collide);
                int newHoverDial = -1;
                bool newHoverButton = false;
                bool hitPanelHousing = false;

                if (hits != null)
                {
                    for (int h = 0; h < hits.Length; h++)
                    {
                        var col = hits[h].collider;
                        if (col == null) continue;
                        if (col == _openPanelCollider) hitPanelHousing = true;
                        if (col == _buttonCollider) newHoverButton = true;
                        for (int d = 0; d < 5; d++)
                        {
                            if (col == _dialColliders[d])
                                newHoverDial = d;
                        }
                    }
                }

                _hoveredDialIndex = newHoverDial;
                _hoveredButton = newHoverButton;
                bool hoveringInteractive = newHoverDial >= 0 || newHoverButton;
                NativeBlueprintUi.SetGlobalCursorIndex(hoveringInteractive ? 5 : 1);

                if (leftClick || rightClick)
                {
                    if (newHoverButton)
                    {
                        int dir = leftClick ? 1 : -1;
                        _buttonColorIndex = (_buttonColorIndex + dir + ButtonColors.Length) % ButtonColors.Length;
                        _buttonPressPulse = 1f;
                        ApplyButtonVisuals();
                        ExpansionAudioService.PlayOneShot2D("Pickup&Clicks77 - BequestClick", 0.62f, 0.86f + _buttonColorIndex * 0.03f, MixerBus.Gameplay);
                    }
                    else if (newHoverDial >= 0)
                    {
                        int dir = leftClick ? 1 : -1;
                        _dialIndices[newHoverDial] = (_dialIndices[newHoverDial] + dir + 8) % 8;
                        _dialSpinPulse[newHoverDial] = 1f;
                        ApplyDialUv(newHoverDial);
                        ExpansionAudioService.PlayOneShot2D("Pickup&Clicks77 - BequestClick", 0.55f, 1.04f, MixerBus.Gameplay);
                    }
                    else if (rightClick && !hitPanelHousing)
                    {
                        // Only dismiss on RMB clearly outside the side lock housing (never when slightly missing a dial!)
                        ExitPanelInspectMode();
                        return;
                    }
                }
            }

            // Check full solve condition: ALL 4 lines glowing AND button == Blue!
            bool solved = AreDialsCorrect() && IsAmongHewamMet() && IsBlestMet() && _buttonColorIndex == TargetColorIndex;
            if (solved)
            {
                // Brief 0.65s settle beat so rapid clicking never feels jarring
                if (_stateElapsed >= 0.65f)
                    BeginSolveIgnitionBeat();
            }
            else
            {
                _stateElapsed = 0f;
            }
        }

        private void AnimatePanelMicroFeedback(float dt)
        {
            for (int i = 0; i < 5; i++)
            {
                if (_dialSpinPulse[i] > 0f)
                {
                    _dialSpinPulse[i] = Mathf.Max(0f, _dialSpinPulse[i] - dt * 6.5f);
                    if (_dialTransforms[i] != null)
                        _dialTransforms[i].localEulerAngles = new Vector3(0f, 0f, _dialSpinPulse[i] * -24f);
                }
                if (_dialTransforms[i] != null)
                {
                    float targetScale = (_hoveredDialIndex == i) ? 1.06f : 1.0f;
                    float cur = _dialTransforms[i].localScale.x;
                    float next = Mathf.MoveTowards(cur, targetScale, dt * 1.4f);
                    if (Mathf.Abs(next - cur) > 0.0005f)
                        _dialTransforms[i].localScale = new Vector3(next, next, 1f);
                }
            }
            if (_buttonPressPulse > 0f)
            {
                _buttonPressPulse = Mathf.Max(0f, _buttonPressPulse - dt * 6.0f);
                if (_buttonTf != null)
                    _buttonTf.localPosition = new Vector3(0.160f, 0.155f, -0.022f + _buttonPressPulse * 0.012f);
            }
            if (_buttonTf != null)
            {
                float targetScale = _hoveredButton ? 1.05f : 1.0f;
                float cur = _buttonTf.localScale.x;
                float next = Mathf.MoveTowards(cur, targetScale, dt * 1.2f);
                if (Mathf.Abs(next - cur) > 0.0005f)
                    _buttonTf.localScale = new Vector3(next, next, next);
            }
        }

        private void TickSolveIgnitionBeat(float dt)
        {
            float t = Mathf.Clamp01(_stateElapsed / 1.15f);
            UpdateInscriptionGlows(dt, cobaltSurge: t);
            if (_buttonMat != null)
            {
                Color baseBlue = ButtonColors[TargetColorIndex];
                Color surgeBlue = Color.Lerp(baseBlue, new Color(0.45f, 0.85f, 1.0f, 1f), t);
                _buttonMat.color = surgeBlue;
                if (_buttonMat.HasProperty("_Color")) _buttonMat.SetColor("_Color", surgeBlue);
            }

            if (t >= 1f)
            {
                // Prepare smooth camera arc to frame the Furnace's front lower drawer!
                if (_camTf != null && _activeFurnaceRoot != null)
                {
                    _camStartPos = _camTf.position;
                    _camStartRot = _camTf.rotation;
                    Vector3 lookPt = _activeFurnaceRoot.TransformPoint(new Vector3(0.02f, 0.52f, -0.52f));
                    _camTargetPos = _activeFurnaceRoot.TransformPoint(new Vector3(0.02f, 1.42f, -1.52f));
                    _camTargetRot = Quaternion.LookRotation((lookPt - _camTargetPos).normalized, Vector3.up);
                }

                // Activate the forge bed & start the Crest blazing white-orange molten hot inside the vanilla red-bolted Mold drawer!
                if (_drawerRoot != null) _drawerRoot.SetActive(true);
                if (_drawerSlideTf != null)
                {
                    if (_usingVanillaMold)
                        _drawerClosedLocalPos = _drawerSlideTf.localPosition;
                    else
                        _drawerSlideTf.localPosition = _drawerClosedLocalPos;
                }
                if (_crestWorldGo != null) _crestWorldGo.SetActive(true);
                ApplyMoltenMaterialToCrest(1.0f);

                _state = State.CutscenePanToDrawer;
                _stateElapsed = 0f;
            }
        }

        private void TickCutscenePanToDrawer(float dt)
        {
            float t = Mathf.Clamp01(_stateElapsed / 1.25f);
            float sm = t * t * (3f - 2f * t);
            if (_camTf != null)
            {
                _camTf.position = Vector3.Lerp(_camStartPos, _camTargetPos, sm);
                _camTf.rotation = Quaternion.Slerp(_camStartRot, _camTargetRot, sm);
            }
            if (t >= 1f)
            {
                // Crisp 1.64s heavy metal drawer slide (no lingering stone rumble over Flames of Blue 3)
                ExpansionAudioService.PlayOneShot2D("Deposit Box Open", 0.50f, 0.90f, MixerBus.Gameplay);
                if (_crestEmberFx != null)
                {
                    var em = _crestEmberFx.emission;
                    em.rateOverTime = CurveConst(em.rateOverTime, 26f);
                    _crestEmberFx.Play();
                }
                _state = State.CutsceneOpenDrawer;
                _stateElapsed = 0f;
            }
        }

        private void TickCutsceneOpenDrawer(float dt)
        {
            float t = Mathf.Clamp01(_stateElapsed / 1.70f);
            float sm = t * t * (3f - 2f * t);
            if (_drawerSlideTf != null)
                _drawerSlideTf.localPosition = Vector3.Lerp(_drawerClosedLocalPos, _drawerOpenLocalPos, sm);

            // Blazing molten orange flicker inside the sliding drawer
            float flick = 2.8f + 0.55f * Mathf.Sin(Time.unscaledTime * 19.0f);
            if (_crestForgeLight != null)
            {
                _crestForgeLight.color = new Color(1.0f, 0.52f, 0.14f, 1f);
                _crestForgeLight.intensity = Mathf.Lerp(0.4f, flick, sm);
            }
            ApplyMoltenMaterialToCrest(1.0f);

            if (t >= 1f)
            {
                _drawerOpenToday = true;
                _state = State.CutsceneCoolCrest;
                _stateElapsed = 0f;
            }
        }

        private void TickCutsceneCoolCrest(float dt)
        {
            // 3.5s blazing white-orange -> molten amber -> deep indigo -> bright cobalt blue cooling!
            float t = Mathf.Clamp01(_stateElapsed / 3.50f);
            if (!_playedQuenchSfx && t >= 0.25f)
            {
                _playedQuenchSfx = true;
                // Distinct vanilla cooling steam hiss (do NOT replay Flames of Blue 3 while the initial 20s cue is still playing!)
                ExpansionAudioService.PlayOneShot2D("Single Sauna Steam Shot", 0.48f, 1.0f, MixerBus.Gameplay);
            }

            if (t < 0.88f)
            {
                float coolT = t / 0.88f;
                ApplyMoltenMaterialToCrest(1f - coolT);
                if (_crestForgeLight != null)
                {
                    _crestForgeLight.color = EvaluateCoolingColor(coolT);
                    _crestForgeLight.intensity = Mathf.Lerp(3.1f, 1.55f, coolT);
                }
                if (_crestEmberFx != null)
                {
                    var main = _crestEmberFx.main;
                    main.startColor = GradConst(main.startColor, EvaluateCoolingColor(coolT));
                    var em = _crestEmberFx.emission;
                    em.rateOverTime = CurveConst(em.rateOverTime, Mathf.Lerp(26f, 4f, coolT));
                }
            }
            else
            {
                // Snap cleanly onto the calibrated bright-cobalt Bequest__MasterMaterial!
                RestoreFinalBlueCrestMaterials();
                if (_crestForgeLight != null)
                {
                    _crestForgeLight.color = new Color(0.14f, 0.44f, 1.0f, 1f);
                    _crestForgeLight.intensity = 0.62f;
                }
                if (_crestEmberFx != null)
                {
                    var em = _crestEmberFx.emission;
                    em.rateOverTime = CurveConst(em.rateOverTime, 0f);
                }
            }

            if (t >= 1f)
            {
                _crestReadyForPickupToday = true;
                // Position player cleanly facing the open Furnace drawer before restoring control!
                if (_playerTf != null && _activeFurnaceRoot != null)
                {
                    Vector3 standPos = _activeFurnaceRoot.TransformPoint(new Vector3(0.02f, _playerTf.position.y - _activeFurnaceRoot.position.y, -1.52f));
                    Vector3 lookDir = _activeFurnaceRoot.TransformPoint(new Vector3(0.02f, 0.52f, -0.50f)) - standPos;
                    Vector3 flatDir = new Vector3(lookDir.x, 0f, lookDir.z);
                    if (flatDir.sqrMagnitude > 0.001f)
                        _playerTf.rotation = Quaternion.LookRotation(flatDir.normalized, Vector3.up);
                    if (_playerCc != null) _playerCc.enabled = false;
                    _playerTf.position = standPos;
                    if (_playerCc != null) _playerCc.enabled = true;
                }
                _state = State.CutsceneRestoreControl;
                _stateElapsed = 0f;
            }
        }

        private void TickCutsceneRestoreControl(float dt)
        {
            if (_stateElapsed >= 0.30f)
            {
                // Restore FPS camera cleanly looking down slightly at the glowing blue Crest inside the open drawer
                if (_camTf != null)
                {
                    _camTf.localPosition = _frozenFps != null ? _frozenFps.m_OriginalCameraPosition : new Vector3(0f, 0.6f, 0f);
                    _camTf.localRotation = Quaternion.Euler(28f, 0f, 0f);
                }
                RestorePlayerAfterSequence();
                _state = State.Idle;
            }
        }

        private static Color EvaluateCoolingColor(float coolT)
        {
            // 0.0 = incandescent white-orange -> 0.35 = blazing orange -> 0.68 = deep violet-indigo -> 1.0 = bright cobalt blue!
            if (coolT < 0.35f)
                return Color.Lerp(new Color(1.0f, 0.92f, 0.65f, 1f), new Color(1.0f, 0.44f, 0.10f, 1f), coolT / 0.35f);
            if (coolT < 0.68f)
                return Color.Lerp(new Color(1.0f, 0.44f, 0.10f, 1f), new Color(0.24f, 0.24f, 0.72f, 1f), (coolT - 0.35f) / 0.33f);
            return Color.Lerp(new Color(0.24f, 0.24f, 0.72f, 1f), new Color(0.18f, 0.58f, 1.00f, 1f), (coolT - 0.68f) / 0.32f);
        }

        private void ApplyMoltenMaterialToCrest(float heat)
        {
            if (_crestMeshRenderer == null || _crestMoltenMat == null) return;
            _crestMoltenMat.color = EvaluateCoolingColor(1f - Mathf.Clamp01(heat));
            int count = _crestFinalMats != null ? _crestFinalMats.Length : 1;
            var arr = new Material[count];
            for (int i = 0; i < count; i++) arr[i] = _crestMoltenMat;
            _crestMeshRenderer.sharedMaterials = arr;
        }

        private void RestoreFinalBlueCrestMaterials()
        {
            if (_crestMeshRenderer != null && _crestFinalMats != null)
                _crestMeshRenderer.sharedMaterials = _crestFinalMats;
        }

        // ====================================================================
        // Picking Up the Cooled Bright-Blue Crest of Mount Holly
        // ====================================================================
        private void PickupCrestOfMountHolly()
        {
            ClearHoverCursors();
            _crestReadyForPickupToday = false;
            if (_crestWorldGo != null) _crestWorldGo.SetActive(false);
            if (_crestForgeLight != null) _crestForgeLight.intensity = 0f;

            SigilManager.NotifyMountHollyCrestForgedToday();
            EastGardenRosewaryRewardController.NotifyCrestForged();
            TravelMementoDisplay.RefreshMountHollyCrestDisplay();

            MementoFoundShowcase.ShowMountHollyCrest(isFirstDiscovery: true);

            ExpansionCore.DebugInfo("[FurnaceBaronCrest] Player picked up the permanent Crest of Mount Holly!");
        }

        // ====================================================================
        // Camera, Player Freeze & MouseLook Anti-Snapback Helpers
        // ====================================================================
        private void SetupCameraLerpToPanel()
        {
            if (_camTf == null || _sideLockRoot == null) return;
            _camStartPos = _camTf.position;
            _camStartRot = _camTf.rotation;

            // Stand ~0.88m directly in front of the center of the recessed bronze panel
            Vector3 panelCenter = _sideLockRoot.transform.TransformPoint(new Vector3(0.0f, 0.28f, 0.0f));
            _camTargetPos = _sideLockRoot.transform.TransformPoint(new Vector3(0.0f, 0.28f, -0.88f));
            _camTargetRot = Quaternion.LookRotation((panelCenter - _camTargetPos).normalized, Vector3.up);
        }

        private void FreezePlayerForSequence(bool hideHud)
        {
            if (_cachedMainCam == null) _cachedMainCam = ExpansionSceneCache.GetFirstPersonCamera();
            _camTf = _cachedMainCam != null ? _cachedMainCam.transform : null;

            var player = ExpansionSceneCache.GetPlayerObject() ?? GameBridge.FindSceneObject("FPSController - Prince");
            _playerTf = player != null ? player.transform : null;
            _frozenFps = player != null ? player.GetComponent<FirstPersonController>() : null;
            _playerCc = player != null ? player.GetComponent<CharacterController>() : null;

            if (!_fpsFrozenByUs)
            {
                if (_playerTf != null)
                {
                    _savedPlayerPos = _playerTf.position;
                    _savedPlayerRot = _playerTf.rotation;
                }
                if (_camTf != null)
                    _savedCamLocalRot = _camTf.localRotation;
            }

            if (_frozenFps != null)
            {
                _frozenFps.m_MoveDir = Vector3.zero;
                _frozenFps.m_CanMove = false;
                _frozenFps.m_CanRotate = false;
                _frozenFps.enabled = false;
                _fpsFrozenByUs = true;
            }

            // Lock vanilla Escape & Tab menu FSMs so pressing Esc closes this panel WITHOUT opening Pause Menu!
            NativeBlueprintUi.SetVanillaMenuLock(MenuLockOwner, true, blockEscape: true, blockTab: true);
            ControllerFocusBlocker.SetBlocked(MenuLockOwner, true);
            NativeBlueprintUi.SetGlobalCursorIndex(0);
            if (hideHud) SetHudHidden(true);
        }

        private void ExitPanelInspectMode()
        {
            UnlockMouseForPanel(false);
            if (_camTf != null)
            {
                _camTf.localPosition = _frozenFps != null ? _frozenFps.m_OriginalCameraPosition : new Vector3(0f, 0.6f, 0f);
                _camTf.localRotation = _savedCamLocalRot;
            }
            RestorePlayerAfterSequence();
            _state = State.Idle;
        }

        private void RestorePlayerAfterSequence()
        {
            SetHudHidden(false);
            NativeBlueprintUi.SetVanillaMenuLock(MenuLockOwner, false);
            ControllerFocusBlocker.SetBlocked(MenuLockOwner, false);
            _panelUsingControllerFocus = false;
            UnlockMouseForPanel(false);

            if (_frozenFps == null || _playerTf == null)
            {
                var player = ExpansionSceneCache.GetPlayerObject() ?? GameBridge.FindSceneObject("FPSController - Prince");
                if (player != null)
                {
                    _playerTf = player.transform;
                    _frozenFps = player.GetComponent<FirstPersonController>();
                }
            }
            if (_camTf == null)
            {
                var cam = ExpansionSceneCache.GetFirstPersonCamera();
                if (cam != null) _camTf = cam.transform;
            }

            if (_frozenFps != null)
            {
                _frozenFps.m_MoveDir = Vector3.zero;
                var ml = _frozenFps.m_MouseLook;
                if (_playerTf != null && _camTf != null && ml != null)
                {
                    try
                    {
                        ml.lockCursor = true;
                        ml.m_cursorIsLocked = true;
                        ml.m_lockWait = 0;
                        ml.Init(_playerTf, _camTf);
                        ml.ForceTargetRotation(_playerTf, _camTf);
                        ml.UpdateCursorLock();
                    }
                    catch { /* ignore */ }
                }
                _frozenFps.m_CanMove = true;
                _frozenFps.m_CanRotate = true;
                _frozenFps.enabled = true;
            }

            _fpsFrozenByUs = false;
            NativeBlueprintUi.SetGlobalCursorIndex(2); // 2-CURSOR_FAINT exploration reticle
        }

        private void AbortSequence(bool restoreControl)
        {
            if (_state == State.Idle) return;
            _hoveredDialIndex = -1;
            _hoveredButton = false;
            _panelUsingControllerFocus = false;
            _state = State.Idle;
            NativeBlueprintUi.SetVanillaMenuLock(MenuLockOwner, false);
            ControllerFocusBlocker.SetBlocked(MenuLockOwner, false);
            if (restoreControl)
                RestorePlayerAfterSequence();
            else
            {
                _fpsFrozenByUs = false;
                SetHudHidden(false);
            }
        }

        private static void UnlockMouseForPanel(bool unlock)
        {
            if (unlock)
            {
                NativeBlueprintUi.SetCustomCursorLock(false);
                NativeBlueprintUi.SetGlobalCursorIndex(5); // 5-POINTER
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
            else
            {
                NativeBlueprintUi.SetCustomCursorLock(true);
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
            }
        }

        private void SetHudHidden(bool hide)
        {
            if (hide == _hudHidden) return;
            if (_hudOverlayCam == null)
            {
                var go = GameObject.Find("/__SYSTEM/HUD/UI OVERLAY CAM - on top Layer 13");
                if (go != null) _hudOverlayCam = go.GetComponent<Camera>();
            }
            if (_hudOverlayCam == null) return;

            if (hide)
            {
                _savedHudCamEnabled = _hudOverlayCam.enabled;
                _hudOverlayCam.enabled = false;
                _hudHidden = true;
            }
            else
            {
                _hudOverlayCam.enabled = _savedHudCamEnabled;
                _hudHidden = false;
            }
        }

        private static void ClearHoverCursors()
        {
            NativeBlueprintUi.SetWorldHoverCursor(HoverKeyholeKey, false);
            NativeBlueprintUi.SetWorldHoverCursor(HoverPanelKey, false);
            NativeBlueprintUi.SetWorldHoverCursor(HoverCrestKey, false);
            WorldHoverMagnet.ClearTarget(HoverKeyholeKey);
            WorldHoverMagnet.ClearTarget(HoverPanelKey);
            WorldHoverMagnet.ClearTarget(HoverCrestKey);
        }

        // ====================================================================
        // Raycast & Asset Helpers
        // ====================================================================
        private static bool IsAimingAtCollider(Camera cam, Collider target, float maxDist, Collider ignoreCollider = null)
        {
            if (cam == null || target == null) return false;
            return WorldHoverMagnet.IsAimingAtColliderWithGrace(HoverPanelKey, cam, target, maxDist, ignoreCollider);
        }

        private static bool IsAimingAtTarget(Camera cam, Transform targetRoot, float maxDist, Collider ignoreCollider = null)
        {
            if (cam == null || targetRoot == null) return false;
            if ((cam.transform.position - targetRoot.position).sqrMagnitude > (maxDist + 1.5f) * (maxDist + 1.5f))
                return false;

            if (_targetHitBuffer == null)
                _targetHitBuffer = new Il2CppStructArray<RaycastHit>(32);

            var ray = cam.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
            int hitCount = Physics.RaycastNonAlloc(ray, _targetHitBuffer, maxDist, ~0, QueryTriggerInteraction.Collide);
            for (int pass = 0; pass < 2; pass++)
            {
                if (pass == 1)
                {
                    if (!ExpansionInputService.IsControllerActive()) break;
                    hitCount = Physics.SphereCastNonAlloc(ray, 0.22f, _targetHitBuffer, maxDist, ~0, QueryTriggerInteraction.Collide);
                }
                if (hitCount <= 0) continue;

                float bestTarget = float.MaxValue;
                float closestSolid = float.MaxValue;
                Collider matchedCol = null;
                for (int i = 0; i < hitCount; i++)
                {
                    var c = _targetHitBuffer[i].collider;
                    if (c == null || c == ignoreCollider) continue;
                    float d = _targetHitBuffer[i].distance;
                    bool match = false;
                    for (var t = c.transform; t != null; t = t.parent)
                    {
                        if (t == targetRoot) { match = true; break; }
                    }
                    if (match) { if (d < bestTarget) { bestTarget = d; matchedCol = c; } }
                    else if (!c.isTrigger && d < closestSolid) closestSolid = d;
                }
                if (bestTarget < float.MaxValue && bestTarget <= closestSolid + 0.18f)
                {
                    WorldHoverMagnet.SetActiveTarget(HoverCrestKey, matchedCol != null ? matchedCol.gameObject : targetRoot.gameObject, targetRoot.position, matchedCol);
                    return true;
                }
            }
            WorldHoverMagnet.ClearTarget(HoverCrestKey);
            return false;
        }

        private static void EnsureTexturesAndFont()
        {
            if (_dialsAtlasTex == null)
            {
                if (!TravelMementoDisplay.TryGetCachedEmbeddedTexture(DialsAtlasRes, out _dialsAtlasTex) || _dialsAtlasTex == null)
                    _dialsAtlasTex = LoadEmbeddedPng(DialsAtlasRes);
            }
            if (_veiledScriptTex == null)
            {
                if (!TravelMementoDisplay.TryGetCachedEmbeddedTexture(VeiledScriptRes, out _veiledScriptTex) || _veiledScriptTex == null)
                    _veiledScriptTex = LoadEmbeddedPng(VeiledScriptRes);
            }
            if (_scriptFont == null)
            {
                _scriptFont = ExpansionSceneCache.GetHandScriptFont();
            }
        }

        private static ParticleSystem.MinMaxCurve CurveConst(ParticleSystem.MinMaxCurve c, float val)
        {
            c.mode = ParticleSystemCurveMode.Constant;
            c.constant = val;
            return c;
        }

        private static ParticleSystem.MinMaxGradient GradConst(ParticleSystem.MinMaxGradient g, Color col)
        {
            g.mode = ParticleSystemGradientMode.Color;
            g.color = col;
            return g;
        }

        private static readonly Dictionary<int, Material> _matteMaterialCopies = new Dictionary<int, Material>(8);

        private static void DisableSpecularOnProp(GameObject propGo)
        {
            if (propGo == null) return;
            var meshTf = propGo.transform.Find("Mesh");
            var mr = meshTf != null ? meshTf.GetComponent<MeshRenderer>() : propGo.GetComponentInChildren<MeshRenderer>();
            if (mr == null) return;
            var mats = mr.sharedMaterials;
            if (mats == null || mats.Length == 0) return;

            bool changed = false;
            var replaced = new Material[mats.Length];
            for (int i = 0; i < mats.Length; i++)
            {
                var m = mats[i];
                replaced[i] = m;
                if (m == null || !m.HasProperty("_SpecularOpacity")) continue;
                int id = m.GetInstanceID();
                if (!_matteMaterialCopies.TryGetValue(id, out var matteCopy) || matteCopy == null)
                {
                    matteCopy = new Material(m) // perf-ok: cached once per shared material ID in _matteMaterialCopies
                    {
                        name = (m.name ?? "FurnacePropMat") + "_Matte",
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                    matteCopy.SetFloat("_SpecularOpacity", 0f);
                    _matteMaterialCopies[id] = matteCopy;
                }
                replaced[i] = matteCopy;
                changed = true;
            }
            if (changed)
                mr.sharedMaterials = replaced;
        }

        private static Texture2D LoadEmbeddedPng(string resName) =>
            BluePrinceFramework.Assets.EmbeddedAssetLoader.LoadTexture(
                Assembly.GetExecutingAssembly(), resName, mipChain: false, FilterMode.Bilinear, TextureWrapMode.Clamp);
    }
}
