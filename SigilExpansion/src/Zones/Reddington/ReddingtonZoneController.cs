using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using BluePrinceExpansion.Chess;
using BluePrinceExpansion.Orindia;
using BluePrinceFramework.World;
using BluePrinceRooms;
using Il2Cpp;
using UnityEngine;
using UnityEngine.Rendering;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// Isolated playable Village of Reddington expansion zone (Priority 66):
    /// - Entry A (One-Way): Active Green Mora-Jai + Nuance Paraglider thumbnail -> drops Simon at Glider Terrace
    ///   with no car and no path back; Calling It A Day triggers Anne Babbage's morning rescue letter.
    /// - Entry B (Two-Way): Unlocking the Driver's License (via Anne Babbage's letter + shattering Red Rook)
    ///   lets Simon drive the real vanilla Garage car (cloned directly from Garage's readable combined meshes +
    ///   Left Door + Car Trunk) from an opened Garage to Reddington's West Side Parking Alley and back.
    /// - Daily Scratches (non-persisted): Each driving trip adds 1 fresh paint scrape to the car (max 2/day),
    ///   applied identically to BOTH the parked car in Reddington and the car in the Manor Garage, buffed out overnight.
    /// - Weather Reactivity: Purple Mora-Jai Rain swings open the shuttered Reddington Gift Shop beneath its
    ///   wrought-iron umbrella-and-3-raindrops sign and shifts Reddington into a glistening downpour.
    /// </summary>
    public sealed partial class ReddingtonZoneController : IExpansionModule
    {
        public string Name => "Village of Reddington";
        public int Priority => 66;

        // Remote isolated origin far away from Mount Holly Estate (zero terrain/room overlap!)
        public static readonly Vector3 ReddingtonOrigin = new Vector3(400.0f, 50.0f, 400.0f);
        // Quiet West Offshoot ("Upper Alley") lateral offset for Hartley Ruota's Estate (off the Mainway civic axis!)
        public const float ValetOffsetX = -24.0f;

        private const string ResPrefixModels = "BluePrinceExpansion.Reddington.Models.";
        private const string ResPrefixTex = "BluePrinceExpansion.Reddington.Textures.";

        private static readonly string[] ObjParts =
        {
            "reddington_market",
            "reddington_alley",
            "reddington_valet_exterior",
            "reddington_valet_interior",
            "reddington_giftshop_closed",
            "reddington_giftshop_open",
            "reddington_backdrop",
            "reddington_landmarks"
        };

        // Verified Unity-space local anchors matching reddington_manifest.json (relative to ReddingtonOrigin)
        private static readonly Vector3 LocalGliderSpawn = new Vector3(0.0f, 0.08f, -5.2f);
        private static readonly Vector3 LocalCarParkPos = new Vector3(-9.15f, 0.0f, 1.55f);
        private const float CarParkYawDeg = 90.0f; // Nose pointing +X East toward Market Square
        private static readonly Vector3 LocalCarArrivalPos = new Vector3(-6.95f, 0.08f, 2.95f);

        private const string HoverCursorKey = "Reddington.Interact";
        private const int CarKeysCursorIndex = 24; // Verified native /Global Manager Cursors[24] = "24-carkeys"
        private const string TagReddingtonCar = "CotR_Reddington_ReturnCar";
        private const string TagGarageCarDrive = "CotR_Garage_DriveToReddington";

        // Native 3D Anne Babbage morning letters on Entrance Hall table.
        // Note: /ROOMS/Entrance Hall has world rotation Y=180° (localEuler -180,0,-180), so local (+X, +Z) maps to
        // world (-X, -Z) — the open South-West quadrant of the round marble tabletop, cleanly clear of both the
        // North (+Z) Travel Memento brass crescent inlay and the South/South-East vanilla morning letters & Mantis's dice.
        private const string AnneRescueDocName = "CotR_Reddington_AnneRescue - doc";
        private const string AnneLicenseFollowUpDocName = "CotR_Reddington_AnneLicense - doc";
        private static readonly Vector3 AnneLetterLocalPos = new Vector3(0.42f, 1.09f, 0.38f);
        private static readonly Vector3 AnneLetterLocalEuler = new Vector3(0f, 45f, 0f);

        // Materials that should NEVER receive inverted-hull outlines (matches Round 3 Dual-Lineset look)
        private static readonly HashSet<string> SkipOutlineMaterials = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "mountain_slate", "mountain_foothill", "cliff_rock", "grass_moss", "valley_meadow_far", "valley_road", "valley_water",
            "distant_manor", "distant_manor_wall", "distant_manor_roof", "distant_manor_bastion", "botanical_glass_far", "distant_window_glow",
            "sign_synka", "sign_ruffington", "sign_giftshop_closed", "sign_provisioner", "sign_mainway", "sign_upper_alley", "sign_noticeboard",
            "sign_featherfall", "sign_boardwalk", "sign_trinsdale", "sign_botanical", "lab_glass", "conservatory_glass",
            "pine_dark", "pine_deep", "pine_mid",
            "steam_wisp", "glass_dark", "snowglobe_glass", "glow_amber", "glow_shop",
            "glow_valet_win", "glow_window", "lamp_banker_amber",
            "wood_floor", "wood_floor_alt", "belfry_shadow", "vine_holly",
            "bazaar_void_black", "bazaar_stone_deep", "bazaar_crimson_deep",
            "valet_wood_floor", "valet_wallpaper_blue", "valet_plaster_cream",
            "valet_stair_runner", "firebox_soot", "art_mtholly_blueprint", "art_foyer_painting", "art_newspaper",
            "plaster_valet", "glove_white", "wax_seal_red", "stone_moss", "garden_soil",
            "shutter_blue", "shutter_green"
        };

        // Pure .NET BCL parsed geometry structs (ZERO UnityEngine / Il2Cpp calls on Task.Run threads!)
        private sealed class MtlDef
        {
            public float R = 0.65f, G = 0.65f, B = 0.65f;
            public float Alpha = 1.0f;
            public bool Emissive;
            public float EmR, EmG, EmB;
            public string TexFile;
        }

        private sealed class RawPartMesh
        {
            public string PartName;
            public float[] Verts;
            public float[] Normals;
            public float[] Uv1;
            public float[] Uv2;
            public float[] Uv3;
            public float[] Uv4;
            public int[][] SubTris;
            public List<string> MatNames;
            public float[] HullVerts;
            public int[] HullTris;
        }

        private sealed class UploadedPartMesh
        {
            public string PartName;
            public Mesh MainMesh;
            public Mesh HullMesh;
            public List<string> MatNames;
        }

        // Cross-day persistent caches (parsed once per process!)
        private static readonly object ParseLock = new object();
        private static Task<Dictionary<string, RawPartMesh>> _parseTask;
        private static Dictionary<string, MtlDef> _parsedMtls;
        private static Dictionary<string, RawPartMesh> _parsedParts;
        private static BluePrinceFramework.Assets.VanillaPropManifest _valetManifest;
        private static BluePrinceFramework.Assets.VanillaPropManifest _outdoorManifest;
        private static BluePrinceFramework.Assets.VanillaPropManifest _giftShopManifest;
        private static List<string> _vanillaRequiredAssets;
        private static bool _vanillaAssetsRequested;
        private static bool _vanillaPacksBuilt;
        private static RawPartMesh _parsedVanillaCar;
        private static RawPartMesh _parsedValetPropsMain;
        private static RawPartMesh _parsedValetPropsOut;
        private static RawPartMesh _parsedOutdoorPropsMain;
        private static RawPartMesh _parsedOutdoorPropsOut;
        private static RawPartMesh _parsedGiftShopPropsMain;
        private static RawPartMesh _parsedGiftShopPropsOut;
        private static Dictionary<string, UploadedPartMesh> _uploadedParts;
        private static UploadedPartMesh _uploadedVanillaCar;
        private static UploadedPartMesh _uploadedVanillaCarOutlines;
        private static UploadedPartMesh _uploadedValetPropsMain;
        private static UploadedPartMesh _uploadedValetPropsOut;
        private static UploadedPartMesh _uploadedOutdoorPropsMain;
        private static UploadedPartMesh _uploadedOutdoorPropsOut;
        private static UploadedPartMesh _uploadedGiftShopPropsMain;
        private static UploadedPartMesh _uploadedGiftShopPropsOut;
        private static bool _valetInteriorNeedsSouthJamb;
        private readonly struct WeatherSpecularEntry
        {
            public readonly Material Mat;
            public readonly float DrySpec;
            public readonly float RainSpec;

            public WeatherSpecularEntry(Material mat, float drySpec, float rainSpec)
            {
                Mat = mat;
                DrySpec = drySpec;
                RainSpec = rainSpec;
            }
        }

        private static readonly Dictionary<string, Material> _matCache = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);
        private static readonly List<WeatherSpecularEntry> _weatherSpecMaterials = new List<WeatherSpecularEntry>(96);
        private static readonly Dictionary<string, Material> _vanillaMatCache = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);
        private static bool _valetVanillaMatsCached;
        private static readonly Dictionary<string, Texture2D> _texCache = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        private static Material _outlineMat;
        private static Material _scratchMetalMat;
        private static Material _scratchPrimerMat;
        private static Material _reddingtonSkyboxMat;
        private static AudioClip _ambienceWindyClip;
        private static AudioClip _ambienceRainyClip;
        private static AudioClip _carDoorShutClip;
        private static AudioClip _carEngineStartDriveClip;

        // Exact meter-space alignment of reddington_vanilla_car.bin inside Garage/_COLLIDERS/Car Collider
        // (verified from extract_garage_car.py bounds: cx=-0.01298, miny=0.00723, cz=-0.16831 divided by scale 1.1, 1.05, 1.05)
        private static readonly Vector3 GarageCarMeshOffsetLocal = new Vector3(-0.01180f, 0.00689f, -0.16029f);
        // Driver eye anchor inside reddington_vanilla_car.bin local meter space (wheels Y=0, nose +Z, left -X):
        // centered behind steering wheel (X=-0.45, Y=[1.15..1.60], Z=[-0.28..0.02]), cleanly below roof (Y=2.00)
        private static readonly Vector3 DriverEyeCarLocal = new Vector3(-0.44f, 1.72f, -0.56f);

        private enum CarDrivePhase
        {
            Idle = 0,
            EnterFadeToBlack = 1,
            SeatedFadeIn = 2,
            EngineStart = 3,
            DriveForwardAndFadeOut = 4,
            ArrivalFadeIn = 5
        }

        private enum CarDriveDirection
        {
            GarageToReddington = 0,
            ReddingtonToGarage = 1
        }

        private sealed class CutBakedCarRecord
        {
            public MeshFilter Filter;
            public Mesh OriginalMesh;
            public Mesh CarFreeMesh;
        }

        private struct HiddenRendererState
        {
            public Renderer Renderer;
            public bool WasEnabled;
        }

        private const float CarEnterFadeOutDur = 0.45f;
        private const float CarSeatedFadeInDur = 0.40f;
        private const float CarEngineStartDur = 1.55f;
        private const float CarDriveForwardDur = 2.30f;
        private const float CarDriveFadeStart = 1.15f;
        private const float CarDriveFadeEnd = 2.12f;
        private const float CarDriveForwardMeters = 5.10f;
        private const float CarArrivalFadeInDur = 0.55f;

        private static ReddingtonZoneController _instance;

        public static bool IsInReddington { get; private set; }
        public static bool IsDriveSequenceActive => _instance != null && (_instance._carDrivePhase != CarDrivePhase.Idle || _instance._glidePhase != GlideArrivalPhase.Idle || _instance._pendingEntry);
        public static bool IsPlayerIndoorsInReddington => IsInReddington && _instance != null && _instance._hartleyInteriorBlend >= 0.55f;
        public static bool IsPlayerUnderCoverInReddington => IsInReddington && _instance != null && _instance._underReddingtonCover;
        public static bool ArrivedByCarToday { get; private set; }
        public static int CarScratchesToday { get; private set; }

        // Per-day scene objects (destroyed/reset on OnNewDay)
        private GameObject _zoneRoot;
        private GameObject _giftShopClosedGo;
        private GameObject _giftShopOpenGo;
        private GameObject _reddingtonCarRoot;
        private GameObject _reddingtonCarScratchRoot;
        private GameObject _weatherParticlesGo;
        private AudioSource _ambienceAudio;
        private AudioSource _vanExtBedAudio;
        private AudioSource _valetIndoorAudio;
        private AudioSource _valetClockAudio;
        private AudioSource _valetHearthAudio;
        private float _nextBellTowerTime;
        private float _nextPhantomStepTime;
        private int _phantomStepIndex;
        private bool _enteredValetCourtyardToday;
        private bool _reddingtonMusicPlayedToday;
        private string _activeReddingtonMusicGroup;
        private Light _sunLight;
        private Light _giftShopAlcoveLight;
        private Light _giftShopWindowLight;
        private readonly List<Light> _localLights = new List<Light>(24);

        // Garage car & return-to-garage state (non-persisted per day)
        private Transform _lastGarageRoom;
        private Vector3 _garageReturnPlayerPos;
        private float _garageReturnPlayerYaw;
        private GameObject _garageScratchRoot;
        private GameObject _garageDriveColliderGo;
        private float _nextGarageCheckAt;

        // Cached per-Garage Left Door references (zero-alloc O(1) car-door-open check!)
        private Transform _cachedDoorGarageRoom;
        private Transform _cachedLeftDoorTf;
        private BoxCollider _cachedLeftDoorCollider;
        private PlayMakerFSM _cachedLeftDoorFsm;
        private Transform _cachedLeftDoorBone;
        private Transform _cachedLeftDoorOrgBone;
        private Transform _cachedCarNoteTf;

        // Cinematic Garage <-> Reddington car drive-out sequence state
        private CarDrivePhase _carDrivePhase = CarDrivePhase.Idle;
        private CarDriveDirection _carDriveDir = CarDriveDirection.GarageToReddington;
        private float _carDriveElapsed;
        private bool _carDriveEngineStarted;
        private bool _carDriveStaticSwapped;
        private GameObject _garageDriveCarGo;
        private GameObject _garageDriveCarScratchRoot;
        private Transform _activeDriveCarTf;
        private Collider _reddingtonReturnCollider;
        private AudioSource _carDriveAudioSource;
        private Vector3 _carDriveStartPos;
        private Quaternion _carDriveStartRot;
        private Vector3 _carDriveForward;
        private Vector3 _carDriveCamLocalPos;
        private FirstPersonController _carDriveFpc;
        private CharacterController _carDriveCc;
        private bool _carDriveFpcWasEnabled;
        private bool _carDriveCcWasEnabled;
        private Collider _carDriveDisabledCarCol;
        private bool _carDriveCarColWasEnabled;
        private readonly List<CutBakedCarRecord> _garageCarCutRecords = new List<CutBakedCarRecord>(4);
        private Transform _garageCarCutRoom;
        private readonly List<HiddenRendererState> _hiddenGarageCarRenderers = new List<HiddenRendererState>(24);

        // Morning letter & Reddington end-of-day detection state
        private bool _anneLetterSpawnedToday;
        private bool _debugForceSpawnAnneLetter;
        private float _nextLetterSpawnAttempt;
        private float _letterDayPollUntil;
        private bool _rescueEndedDayRecordedToday;
        private GameObject _cachedEndOfDayChecksGo;
        private GameObject _cachedEndOfDayHistoryGo;
        private PlayMakerFSM _cachedDayFsm;

        // Cached camera & pending warp state
        private Camera _cachedMainCam;
        private bool _pendingEntry;
        private bool _pendingByCar;
        private float _pendingCurtainTimer;
        private float _nextWeatherSyncAt;
        private bool _wasInsideHartleys;
        private bool _underReddingtonCover;
        private float _nextReddingtonCoverProbeAt;
        private float _hartleyInteriorBlend;
        private bool _isRainCached;
        private MoraJaiColor _activeWeatherColor = MoraJaiColor.None;
        private Color _activeExtSunColor = SunExtDryColor;
        private float _activeExtSunIntensity = SunExtDryIntensity;
        private float _activeSkyBaseExposure = 0.94f;
        private float _activeAmbienceBaseVol = 0.07f;
        private float _activeExtBedBaseVol = 0.20f;
        private float _activeExtBedBasePitch = 1.0f;
        private int _appliedRainSpecularState = -1;
        private Color _savedAmbientLight;
        private bool _hasSavedAmbientLight;
        private Material _savedVanillaSkybox;
        private bool _hasSavedVanillaSkybox;
        private SkyboxRenderer _cachedSkyboxRenderer;
        private Color _savedSkyGradient;
        private bool _hasSavedSkyGradient;

        public const string DriversLicenseUnlockId = "drivers_license";

        private sealed class ReddingtonZone : IWorldZone
        {
            private readonly ReddingtonZoneController _owner;

            public ReddingtonZone(ReddingtonZoneController owner) => _owner = owner;

            public string Id => WorldZoneIds.Reddington;
            public bool IsBaseZone => false;
            public bool IsTransitionSuppressed => _owner._carDrivePhase != CarDrivePhase.Idle || _owner._glidePhase != GlideArrivalPhase.Idle || _owner._pendingEntry;

            public bool ContainsPosition(Vector3 worldPos) => IsPositionInsideReddingtonBounds(worldPos);
            public void OnEnterZone(WorldZoneTransitionContext ctx) => _owner.OnEnterReddingtonZone(ctx);
            public void OnExitZone(WorldZoneTransitionContext ctx) => _owner.OnExitReddingtonZone(ctx);
            public void OnResetForNewDay() { }
        }

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
            WorldZoneService.RegisterZone(new ReddingtonZone(this));
            RegisterDriversLicensePermanentUnlock();
#if DEBUG
            RegisterReddingtonDebugInspector();
#endif
        }

        private static void RegisterDriversLicensePermanentUnlock()
        {
            PermanentUnlockManager.Register(new PermanentUnlockDefinition
            {
                Id = DriversLicenseUnlockId,
                Eyebrow = "A very credible",
                Title = "Driver's License",
                UnlockedLine1 = "HAS BEEN <b><size=128%>PERMANENTLY</size></b> UNLOCKED",
                UnlockedLine2 = "AND ADDED TO YOUR ESTATE.",
                BenefitDescription = "Grants round-trip access to Reddington\n using the estate motorcar in an opened Garage.",
                ArtResourceName = "drivers_license_art.png",
                IconResourceName = "drivers_license_icon.png",
                UnlockAudioClipName = "Flames of Blue 3",
                IsUnlockedOverride = () => ExpansionSaveState.Current.DriversLicenseUnlocked,
                OnUnlockedPersisted = () => { ExpansionSaveState.Current.DriversLicenseUnlocked = true; }
            });
        }

        public void OnNewDay(int dayNumber)
        {
            try
            {
                NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                CleanupDayObjects();
                ResetReddingtonShopsForNewDay();
                ResetReddingtonNewspaperForNewDay();
                ResetValetPuzzleForNewDay();

                IsInReddington = false;
                ArrivedByCarToday = false;
                CarScratchesToday = 0; // Explicitly NOT persisted between days!
                _lastGarageRoom = null;
                _garageScratchRoot = null;
                _garageDriveColliderGo = null;
                _cachedMainCam = null;
                _pendingEntry = false;
                _anneLetterSpawnedToday = false;
                _debugForceSpawnAnneLetter = false;
                _rescueEndedDayRecordedToday = false;
                if (_hasSavedAmbientLight)
                {
                    RenderSettings.ambientLight = _savedAmbientLight;
                    _hasSavedAmbientLight = false;
                }
                RestoreReddingtonSkybox();
                _cachedSkyboxRenderer = null;
                _wasInsideHartleys = false;
                _underReddingtonCover = false;
                _nextReddingtonCoverProbeAt = 0f;
                _hartleyInteriorBlend = 0f;
                _isRainCached = false;
                _activeWeatherColor = MoraJaiColor.None;
                _activeExtSunColor = SunExtDryColor;
                _activeExtSunIntensity = SunExtDryIntensity;
                _activeSkyBaseExposure = 0.94f;
                _activeAmbienceBaseVol = 0.07f;
                _activeExtBedBaseVol = 0.20f;
                _activeExtBedBasePitch = 1.0f;
                _appliedRainSpecularState = -1;
                _enteredValetCourtyardToday = false;
                _reddingtonMusicPlayedToday = false;
                _activeReddingtonMusicGroup = null;
                _phantomStepIndex = 0;

                float now = Time.unscaledTime;
                _nextGarageCheckAt = now + 0.53f;
                _nextLetterSpawnAttempt = now + 1.37f;
                _letterDayPollUntil = now + 15.0f;
                _nextWeatherSyncAt = now + 0.71f;

                // Queue background pure-BCL OBJ parsing slightly after post-load GC settles
                EnsureBackgroundParseStarted();
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[Reddington] OnNewDay error: {ex}");
            }
        }

        private void CleanupDayObjects()
        {
            CancelGarageCarDriveSequence();
            CancelGlideArrivalSequence();
            _glideWindAudio = null;
            _glideHudCam = null;
            if (_garageCarCutRecords.Count > 0)
            {
                for (int i = 0; i < _garageCarCutRecords.Count; i++)
                {
                    var rec = _garageCarCutRecords[i];
                    if (rec.Filter != null && rec.OriginalMesh != null && rec.Filter.sharedMesh == rec.CarFreeMesh)
                        rec.Filter.sharedMesh = rec.OriginalMesh;
                    if (rec.CarFreeMesh != null)
                        Object.Destroy(rec.CarFreeMesh);
                }
                _garageCarCutRecords.Clear();
            }
            _garageCarCutRoom = null;
            if (_carDriveAudioSource != null)
            {
                Object.Destroy(_carDriveAudioSource.gameObject);
                _carDriveAudioSource = null;
            }
            _cachedDoorGarageRoom = null;
            _cachedLeftDoorTf = null;
            _cachedLeftDoorCollider = null;
            _cachedLeftDoorFsm = null;
            _cachedLeftDoorBone = null;
            _cachedLeftDoorOrgBone = null;
            _cachedCarNoteTf = null;

            if (_zoneRoot != null)
            {
                Object.Destroy(_zoneRoot);
                _zoneRoot = null;
            }
            if (_garageScratchRoot != null)
            {
                Object.Destroy(_garageScratchRoot);
                _garageScratchRoot = null;
            }
            if (_garageDriveColliderGo != null)
            {
                Object.Destroy(_garageDriveColliderGo);
                _garageDriveColliderGo = null;
            }
            _giftShopClosedGo = null;
            _giftShopOpenGo = null;
            _reddingtonCarRoot = null;
            _reddingtonCarScratchRoot = null;
            _weatherParticlesGo = null;
            _ambienceAudio = null;
            _vanExtBedAudio = null;
            _valetIndoorAudio = null;
            _valetClockAudio = null;
            _valetHearthAudio = null;
            _sunLight = null;
            _giftShopAlcoveLight = null;
            _giftShopWindowLight = null;
            _cloudRotatorTf = null;
            _valleyMistTf = null;
            _localLights.Clear();
            CleanupValetPuzzleDayObjects();
            _cachedEndOfDayChecksGo = null;
            _cachedEndOfDayHistoryGo = null;
            _cachedDayFsm = null;
            _rescueEndedDayRecordedToday = false;
            _pendingDriversLicenseShowcase = false;
            _pendingDriversLicensePermBanner = false;
            CustomInventoryIconRegistry.ClearItem("DriversLicense");
        }

        private const string DriversLicenseResource = "BluePrinceExpansion.Props.drivers_license.obj";
        private bool _pendingDriversLicenseShowcase;
        private bool _pendingDriversLicensePermBanner;

        private static bool ShowDriversLicenseShowcase(bool previewHold = false)
        {
            return NativeItemFoundShowcase.ShowEmbeddedProp(
                DriversLicenseResource,
                "A VALLEY PERMIT",
                "<size=122%>D</size>RIVER'S <size=122%>L</size>ICENSE",
                "Take the estate motorcar in an opened Garage to reach Reddington.",
                pitchDeg: -12f,
                isFirstDiscovery: true,
                previewHold: previewHold);
        }

#if DEBUG
        public static void DebugPreviewDriversLicenseShowcase() => ShowDriversLicenseShowcase(previewHold: true);

        private void RegisterReddingtonDebugInspector()
        {
            RegisterReddingtonShopDebugEntries();
            RegisterReddingtonNewspaperDebugEntries();
            RegisterReddingtonGarageDebugEntries();
            RegisterReddingtonValetDebugEntries();

            DebugTools.DebugInspectorRegistry.Register(
                DebugTools.DebugInspectCategory.Showcases,
                DebugTools.DebugViewerKind.ItemShowcase,
                "[Showcase] Driver's License",
                () => ShowDriversLicenseShowcase(previewHold: true),
                dedupeKey: "Showcase::DriversLicense",
                order: 280,
                sourceFile: "ReddingtonZoneController.cs",
                sourceMethod: "ShowDriversLicenseShowcase");
        }
#endif

        public void OnUpdate()
        {
            if (GridManager.Instance == null) return;
            if (BluePrinceFramework.Persistence.QuickSaveRuntimeGate.IsQuickLoadActive) return;

            try
            {
                // 0. Show native 3D "You Found" Driver's License reveal right after Anne Babbage's letter closes,
                //    followed by the canonical Belvedere-style Permanent Unlock unveiling!
                if (_pendingDriversLicenseShowcase && !NativeDocumentHelper.IsDocumentOpen() && !NativeItemFoundShowcase.IsActive)
                {
                    _pendingDriversLicenseShowcase = false;
                    ShowDriversLicenseShowcase(previewHold: false);
                }
                else if (_pendingDriversLicensePermBanner && !_pendingDriversLicenseShowcase &&
                         !NativeDocumentHelper.IsDocumentOpen() && !NativeItemFoundShowcase.IsActive &&
                         !PermanentUnlockManager.IsSequenceRunning)
                {
                    _pendingDriversLicensePermBanner = false;
                    PermanentUnlockManager.TriggerUnlock(
                        DriversLicenseUnlockId,
                        preFadeAnimDelay: 0.25f,
                        forceReplayEvenIfUnlocked: true);
                }

                // 1a. Tick cinematic Garage-to-Reddington car drive-out sequence
                if (_carDrivePhase != CarDrivePhase.Idle)
                {
                    TickGarageCarDriveSequence();
                    return;
                }

                // 1a-2. Tick cinematic first-person paraglider approach into Reddington Market
                if (_glidePhase != GlideArrivalPhase.Idle)
                {
                    UpdateReddingtonSceneryMotion();
                    TickGlideArrivalSequence();
                    return;
                }

                // 1b. Complete pending entry once background pure-BCL OBJ parse finishes
                if (_pendingEntry)
                {
                    TickPendingEntry();
                    return;
                }

                // 2. Spawn Anne Babbage's morning letter on the Entrance Hall table if earned
                if (!_anneLetterSpawnedToday && Time.unscaledTime >= _nextLetterSpawnAttempt)
                {
                    _nextLetterSpawnAttempt = Time.unscaledTime + 1.25f;
                    TrySpawnAnneMorningLetter();
                }

                // 3. Inside Reddington: handle parked-car return interaction, Market Square shops & live weather/indoor lighting sync
                //    (Out-of-bounds exit watchdog is owned centrally by WorldZoneService.OnUpdate!)
                if (IsInReddington)
                {
                    if (Time.unscaledTime >= _nextWeatherSyncAt)
                    {
                        _nextWeatherSyncAt = Time.unscaledTime + 0.25f;
                        ApplyReddingtonWeatherState();
                        if (!_rescueEndedDayRecordedToday && !ExpansionSaveState.Current.DriversLicenseUnlocked)
                            CheckEndOfDayWhileInReddington();
                    }
                    UpdateHartleyInteriorLighting(snap: false);
                    UpdateReddingtonSceneryMotion();
                    if (_openShopId != ReddingtonShopId.None)
                    {
                        TickOpenReddingtonShopMenu();
                        return;
                    }
                    UpdateReddingtonShopTriggers();
                    UpdateValetPuzzleInteraction();
                    UpdateReddingtonCarReturnInteraction();
                    return;
                }
                else if (_zoneRoot != null && _zoneRoot.activeSelf)
                {
                    _zoneRoot.SetActive(false);
                }

                // 4. Outside Reddington: ONLY check Garage driving hook when Driver's License is unlocked
                //    AND player is inside the Garage (zero per-frame cost anywhere else in the manor!)
                if (ExpansionSaveState.Current.DriversLicenseUnlocked)
                {
                    UpdateGarageDriveHook();
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[Reddington] OnUpdate error: {ex.Message}");
            }
        }


        // ====================================================================
        // Public Entry Points (NuanceParaglider, Garage Car, Debug Menu)
        // ====================================================================

        /// <summary>
        /// One-way glide into Reddington (active Green Mora-Jai + Nuance Paraglider).
        /// Marks Anne Babbage's rescue letter pending for the next morning after calling it a day.
        /// </summary>
        public static void EnterReddingtonByGlider()
        {
            if (_instance == null) return;
            _instance.BeginEntry(byCar: false);
        }

#if DEBUG
        public static string GetGarageCarDebugStatus()
        {
            if (_instance == null) return "ReddingtonZoneController not initialized";
            var gar = _instance._lastGarageRoom != null ? _instance._lastGarageRoom : FindActiveGarageRoom();
            if (gar == null) return "garage=null";
            bool gDoor = IsGarageDoorOpen(gar);
            bool cDoor = _instance.IsGarageCarDoorOpen(gar);
            string fsmState = _instance._cachedLeftDoorFsm != null ? _instance._cachedLeftDoorFsm.ActiveStateName : "null";
            bool colEn = _instance._cachedLeftDoorCollider != null && _instance._cachedLeftDoorCollider.enabled;
            float boneAng = _instance._cachedLeftDoorBone != null ? Quaternion.Angle(_instance._cachedLeftDoorBone.localRotation, Quaternion.identity) : -1f;
            float orgAng = _instance._cachedLeftDoorOrgBone != null ? Quaternion.Angle(_instance._cachedLeftDoorOrgBone.localRotation, Quaternion.identity) : -1f;
            bool noteAct = _instance._cachedCarNoteTf != null && _instance._cachedCarNoteTf.gameObject.activeInHierarchy;
            bool driveColAct = _instance._garageDriveColliderGo != null && _instance._garageDriveColliderGo.activeInHierarchy;
            return $"license={ExpansionSaveState.Current.DriversLicenseUnlocked} garageDoorOpen={gDoor} carDoorOpen={cDoor} " +
                   $"leftDoorFsm={fsmState} leftDoorColEnabled={colEn} boneAng={boneAng:F1} orgAng={orgAng:F1} " +
                   $"carNoteActive={noteAct} driveColliderActive={driveColAct} phase={_instance._carDrivePhase}";
        }

        /// <summary>
        /// Developer debug helper: immediately enter Reddington (optionally by car or rainy).
        /// </summary>
        public static void DebugEnterReddington(bool byCar, bool forceRain)
        {
            if (_instance == null) return;
            if (forceRain)
                MoraJaiHouseManager.DebugForceActivateColor(MoraJaiColor.Purple);
            if (byCar)
            {
                ExpansionSaveState.Current.DriversLicenseUnlocked = true;
                ExpansionSaveState.Save();
                if (_instance._lastGarageRoom == null)
                    _instance._lastGarageRoom = FindActiveGarageRoom();
            }
            _instance.BeginEntry(byCar);
        }

        public static void DebugGrantDriversLicenseAndSpawnLetter()
        {
            ExpansionSaveState.Current.HasVisitedReddington = true;
            ExpansionSaveState.Current.AnneReddingtonLetterPending = true;
            ExpansionSaveState.Current.DriversLicenseUnlocked = true;
            ExpansionSaveState.Save();
            if (_instance != null)
            {
                _instance._debugForceSpawnAnneLetter = true;
                _instance._anneLetterSpawnedToday = false;
                _instance._nextLetterSpawnAttempt = 0f;
            }
        }

        public static void DebugAddCarScratch()
        {
            if (_instance == null) return;
            _instance.IncrementCarScratches();
        }

        public static void DebugWarpInsideReddington(float lx, float ly, float lz, float yawDeg)
        {
            WarpPlayerClean(ReddingtonOrigin + new Vector3(lx, ly, lz), yawDeg);
        }
#endif

        private void BeginEntry(bool byCar)
        {
            if (byCar)
                ExpansionAudioService.PlayOneShot2D("Car Door", 0.72f, 1.0f, MixerBus.Gameplay);
            else
                FreezePlayerForGlideArrival();

            EnsureBackgroundParseStarted();
            _pendingEntry = true;
            _pendingByCar = byCar;
            _pendingCurtainTimer = byCar ? 0.25f : 0.42f;
            NativeBlueprintUi.SetScreenCurtain(1f);
        }

        private void TickPendingEntry()
        {
            if (_parseTask != null && !_parseTask.IsCompleted)
                return;
            if (!AreReddingtonVanillaAssetsReady())
                return;

            _pendingCurtainTimer -= Time.unscaledDeltaTime;
            if (_pendingCurtainTimer > 0f)
                return;

            _pendingEntry = false;
            bool startGlideArrival = !_pendingByCar;
            try
            {
                CompleteEntryToReddington(_pendingByCar, snapshotReturnPose: true, skipPlayerWarp: startGlideArrival);
                if (startGlideArrival && IsInReddington)
                {
                    if (BeginGlideArrivalSequence())
                        return;

                    // Safe fallback if glide arrival rig could not initialize
                    Vector3 fallbackPos = ReddingtonOrigin + LocalGliderSpawn + new Vector3(0f, 1.05f, 0f);
                    WarpPlayerClean(fallbackPos, 0.0f);
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[Reddington] CompleteEntryToReddington failed: {ex}");
            }

            if (startGlideArrival)
                ReleasePlayerAfterGlideArrival();
            NativeBlueprintUi.SetScreenCurtain(0f);
        }

        private void CompleteEntryToReddington(bool byCar, bool snapshotReturnPose = true, bool skipPlayerWarp = false)
        {
            // Snapshot return pose in Garage BEFORE isolating if arriving by car
            if (byCar && snapshotReturnPose)
            {
                if (_lastGarageRoom == null)
                    _lastGarageRoom = FindActiveGarageRoom();

                var player = ExpansionSceneCache.GetPlayerObject();
                if (player != null)
                {
                    _garageReturnPlayerPos = player.transform.position;
                    _garageReturnPlayerYaw = player.transform.eulerAngles.y;
                }
                else if (_lastGarageRoom != null)
                {
                    _garageReturnPlayerPos = _lastGarageRoom.TransformPoint(new Vector3(-1.4f, 0.12f, -0.2f));
                    _garageReturnPlayerYaw = _lastGarageRoom.eulerAngles.y + 90f;
                }
            }

            // Build zone geometry (uploads parsed meshes once per process)
            EnsureZoneBuilt();
            if (_zoneRoot == null)
            {
                ExpansionCore.Log.Error("[Reddington] Zone root failed to build — aborting entry.");
                return;
            }

            // If driving: clone the EXACT vanilla Garage car BEFORE isolating the Manor rooms!
            if (byCar)
            {
                ArrivedByCarToday = true;
                IncrementCarScratches();
                EnsureReddingtonCarSpawned();
            }
            else
            {
                ArrivedByCarToday = false;
                if (_reddingtonCarRoot != null)
                    _reddingtonCarRoot.SetActive(false);
            }

            // Record that Simon has visited Reddington at least once (rescue letter itself is armed
            // only if the player actually calls it a day while inside Reddington).
            if (!ExpansionSaveState.Current.HasVisitedReddington)
            {
                ExpansionSaveState.Current.HasVisitedReddington = true;
                ExpansionSaveState.Save();
            }

            // Transition cleanly via WorldZoneService (isolates Mt. Holly Manor or exits any other isolated zone,
            // then invokes ReddingtonZone.OnEnterZone to activate CotR_ReddingtonZone, weather, skybox & audio!)
            if (!WorldZoneService.TransitionTo(WorldZoneIds.Reddington, reason: byCar ? "GarageCarDrive" : "Paraglider"))
            {
                // Already active in Reddington (e.g. debug re-entry) — refresh weather/shelves directly
                OnEnterReddingtonZone(new WorldZoneTransitionContext(WorldZoneIds.Reddington, WorldZoneIds.Reddington, "ReEnter"));
            }

            if (!skipPlayerWarp)
            {
                // Warp player cleanly onto verified floor anchor with exact facing
                Vector3 spawnPos = byCar
                    ? ReddingtonOrigin + LocalCarArrivalPos + new Vector3(0f, 1.05f, 0f)
                    : ReddingtonOrigin + LocalGliderSpawn + new Vector3(0f, 1.05f, 0f);
                float spawnYaw = byCar ? 82.0f : 0.0f; // Car: look East into Market; Glider: look North at Bell Tower

                WarpPlayerClean(spawnPos, spawnYaw);
            }
            ExpansionCore.DebugInfo($"[Reddington] Entered Reddington (byCar={byCar}, scratchesToday={CarScratchesToday}, weather={WeatherAndGroundsController.ActiveWeatherColor}).");
        }

        private void DriveBackToGarage()
        {
            if (!IsInReddington) return;

            NativeBlueprintUi.SetScreenCurtain(1f);
            try
            {
                ExpansionAudioService.PlayOneShot2D("Car Door", 0.72f, 0.96f, MixerBus.Gameplay);
                CompleteReturnToGarageUnderBlack();
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[Reddington] DriveBackToGarage failed: {ex}");
            }
            finally
            {
                NativeBlueprintUi.SetScreenCurtain(0f);
            }
        }

        /// <summary>
        /// Immediately re-syncs Reddington's skybox, fog, lighting, shops, and audio whenever
        /// EstateWeatherVisuals changes the active Mora-Jai weather while the player is in Reddington.
        /// </summary>
        internal static void NotifyWeatherChanged()
        {
            if (_instance == null || !IsInReddington) return;
            _instance._appliedRainSpecularState = -1;
            _instance.ApplyReddingtonWeatherState();
        }

        /// <summary>
        /// Re-asserts Reddington's camera/fog/skybox/weather after QuickSave temporarily lifted
        /// Mount Holly Manor isolation to snapshot the true Manor cullers/lights/colliders.
        /// </summary>
        internal static void ReapplyAtmosphereAfterQuickSave()
        {
            if (_instance == null || !IsInReddington) return;
            _instance._appliedRainSpecularState = -1;
            _instance.ApplyReddingtonWeatherState();
        }

        internal static void CaptureQuickSave(QuickSave.ReddingtonQuickSaveData dst)
        {
            if (dst == null || _instance == null) return;
            dst.IsInReddington = IsInReddington;
            dst.ArrivedByCarToday = ArrivedByCarToday;
            dst.CarScratchesToday = CarScratchesToday;
            dst.GarageReturnPos = new[] { _instance._garageReturnPlayerPos.x, _instance._garageReturnPlayerPos.y, _instance._garageReturnPlayerPos.z };
            dst.GarageReturnYaw = _instance._garageReturnPlayerYaw;

            dst.EnteredValetCourtyardToday = _instance._enteredValetCourtyardToday;
            dst.ReddingtonMusicPlayedToday = _instance._reddingtonMusicPlayedToday;
            dst.AnneLetterSpawnedToday = _instance._anneLetterSpawnedToday;
            dst.RescueEndedDayRecordedToday = _instance._rescueEndedDayRecordedToday;

            dst.PurchasedOfferKeys = new List<string>();
            foreach (var kv in _instance._dailyShopOffers)
            {
                var list = kv.Value;
                if (list == null) continue;
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i] != null && list[i].PurchasedToday)
                        dst.PurchasedOfferKeys.Add($"{(int)kv.Key}:{(int)list[i].Kind}:{list[i].DisplayName}");
                }
            }

            dst.LockedTodayEditionKey = _instance._lockedTodayEditionKey ?? "";
            dst.LockedTodayEditionDay = _instance._lockedTodayEditionDay;
            dst.LockedTodayArrivedByCar = _instance._lockedTodayArrivedByCar;

            dst.ValetDigits = new int[4];
            for (int i = 0; i < 4; i++)
                dst.ValetDigits[i] = _instance._valetDigits[i];
            dst.ValetDrawerUnlocked = _instance._valetDrawerUnlocked;
        }

        internal static void RestoreQuickSave(QuickSave.ReddingtonQuickSaveData src)
        {
            if (src == null || _instance == null) return;
            ArrivedByCarToday = src.ArrivedByCarToday;
            CarScratchesToday = Mathf.Clamp(src.CarScratchesToday, 0, 2);
            if (src.GarageReturnPos != null && src.GarageReturnPos.Length >= 3)
                _instance._garageReturnPlayerPos = new Vector3(src.GarageReturnPos[0], src.GarageReturnPos[1], src.GarageReturnPos[2]);
            _instance._garageReturnPlayerYaw = src.GarageReturnYaw;

            _instance._enteredValetCourtyardToday = src.EnteredValetCourtyardToday;
            _instance._reddingtonMusicPlayedToday = src.ReddingtonMusicPlayedToday;
            _instance._anneLetterSpawnedToday = src.AnneLetterSpawnedToday;
            _instance._rescueEndedDayRecordedToday = src.RescueEndedDayRecordedToday;

            _instance._lockedTodayEditionKey = string.IsNullOrEmpty(src.LockedTodayEditionKey) ? null : src.LockedTodayEditionKey;
            _instance._lockedTodayEditionDay = src.LockedTodayEditionDay;
            _instance._lockedTodayArrivedByCar = src.LockedTodayArrivedByCar;

            if (src.ValetDigits != null && src.ValetDigits.Length >= 4)
            {
                for (int i = 0; i < 4; i++)
                {
                    _instance._valetDigits[i] = Mathf.Clamp(src.ValetDigits[i], 0, 9);
                    float ang = WheelAngleOffsetDeg + _instance._valetDigits[i] * 36f;
                    _instance._wheelCurrentAngles[i] = ang;
                    _instance._wheelTargetAngles[i] = ang;
                }
            }
            _instance._valetDrawerUnlocked = src.ValetDrawerUnlocked || ExpansionSaveState.Current.ReddingtonValetMementoSlotUnlocked;
            if (_instance._valetDrawerUnlocked)
                _instance._drawerOpenProgress = 1f;

            // Regenerate daily shop offers deterministically and re-apply saved PurchasedToday flags
            _instance._dailyShopStockGenerated = false;
            _instance._dailyShopOffers.Clear();
            _instance.EnsureDailyShopStockGenerated();
            if (src.PurchasedOfferKeys != null && src.PurchasedOfferKeys.Count > 0)
            {
                var purchasedSet = new HashSet<string>(src.PurchasedOfferKeys, StringComparer.OrdinalIgnoreCase);
                foreach (var kv in _instance._dailyShopOffers)
                {
                    var list = kv.Value;
                    if (list == null) continue;
                    for (int i = 0; i < list.Count; i++)
                    {
                        var offer = list[i];
                        if (offer == null) continue;
                        string key = $"{(int)kv.Key}:{(int)offer.Kind}:{offer.DisplayName}";
                        if (purchasedSet.Contains(key))
                            offer.PurchasedToday = true;
                    }
                }
            }

            // If player was inside Reddington when QuickSaved, build CotR_ReddingtonZone geometry &
            // colliders NOW (Phase 3) so Phase 4 PlayerManager.RestoreCoroutine raycasts onto solid floor!
            // Manor isolation itself happens in OnAfterQuickLoad after Phase 4 finishes settling Manor.
            if (src.IsInReddington)
            {
                _instance.EnsureZoneBuilt();
                if (_instance._zoneRoot != null && !_instance._zoneRoot.activeSelf)
                    _instance._zoneRoot.SetActive(true);

                _instance._lastGarageRoom = FindActiveGarageRoom();
                if (ArrivedByCarToday)
                {
                    _instance.EnsureReddingtonCarSpawned();
                }
                else if (_instance._reddingtonCarRoot != null)
                {
                    _instance._reddingtonCarRoot.SetActive(false);
                }

                Physics.SyncTransforms();
            }
        }

        internal static void FinalizeInReddingtonAfterQuickLoad(QuickSave.ReddingtonQuickSaveData src)
        {
            if (src == null || !src.IsInReddington || _instance == null) return;

            // Manor & Player are now 100% settled by Phase 4 while still behind LoadScreenMask's black curtain.
            // Transition cleanly into Reddington via WorldZoneService so MountHollyManorZone snapshots the
            // settled Manor state and isolates it cleanly (restorable when driving/returning to Mt. Holly!).
            if (!WorldZoneService.TransitionTo(WorldZoneIds.Reddington, reason: "QuickLoad"))
            {
                _instance.OnEnterReddingtonZone(new WorldZoneTransitionContext(
                    WorldZoneIds.Reddington, WorldZoneIds.Reddington, "QuickLoad"));
            }

            Physics.SyncTransforms();
            var fpc = BluePrinceFramework.Scene.GameSceneCache.GetFirstPersonController();
            if (fpc != null)
                fpc.m_MoveDir = Vector3.zero;

            ExpansionCore.DebugInfo(
                $"[Reddington] Restored live Reddington session via QuickLoad (byCar={ArrivedByCarToday}, scratches={CarScratchesToday}, weather={WeatherAndGroundsController.ActiveWeatherColor}).");
        }

        /// <summary>
        /// Requests a clean return to Mount Holly Manor via <see cref="WorldZoneService"/> if Reddington is active.
        /// </summary>
        public static void NotifyExternalExit()
        {
            if (WorldZoneService.IsZoneActive(WorldZoneIds.Reddington))
            {
                WorldZoneService.ReturnToBaseZone(reason: "ReddingtonExternalExit", isExternalExit: true);
            }
            else if (_instance != null && (IsInReddington || (_instance._zoneRoot != null && _instance._zoneRoot.activeSelf)))
            {
                _instance.OnExitReddingtonZone(new WorldZoneTransitionContext(
                    WorldZoneIds.Reddington, WorldZoneIds.MountHollyManor, "ReddingtonExternalExit", isExternalExit: true));
            }
        }

        private static bool IsPositionInsideReddingtonBounds(Vector3 worldPos)
        {
            Vector3 lp = worldPos - ReddingtonOrigin;
            return lp.x >= -120f && lp.x <= 120f &&
                   lp.y >= -45f && lp.y <= 90f &&
                   lp.z >= -120f && lp.z <= 160f;
        }

        private void OnEnterReddingtonZone(WorldZoneTransitionContext ctx)
        {
            if (_zoneRoot != null && !_zoneRoot.activeSelf)
                _zoneRoot.SetActive(true);
            IsInReddington = true;
            EnsureEndOfDayRefsCached();
            SyncProvisionerShelfDisplays();

            // Apply Reddington sky/fog/weather (Rainy vs Windy) + material wetness + ambient unseen-town audio
            _appliedRainSpecularState = -1;
            ApplyReddingtonWeatherState();
            StartAmbienceAudio();
        }

        private void OnExitReddingtonZone(WorldZoneTransitionContext ctx)
        {
            if (ctx.IsExternalExit)
            {
                if (_pendingEntry)
                {
                    _pendingEntry = false;
                    NativeBlueprintUi.SetScreenCurtain(0f);
                }
                if (_carDrivePhase != CarDrivePhase.Idle)
                {
                    CancelGarageCarDriveSequence();
                }
                if (_glidePhase != GlideArrivalPhase.Idle || _glidePlayerFrozen)
                {
                    CancelGlideArrivalSequence();
                }
            }

            NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
            NativeBlueprintUi.SetWorldHoverCursor(ValetPuzzleHoverCursorKey, false);
            OnLeavingReddingtonShopsCleanup();

            if (_ambienceAudio != null && _ambienceAudio.isPlaying)
                _ambienceAudio.Stop();
            if (_vanExtBedAudio != null && _vanExtBedAudio.isPlaying)
                _vanExtBedAudio.Stop();
            if (_valetIndoorAudio != null && _valetIndoorAudio.isPlaying)
                _valetIndoorAudio.Stop();

            if (!string.IsNullOrEmpty(_activeReddingtonMusicGroup))
            {
                var tm = ExpansionAudioService.GetTrackManager();
                if (tm != null && tm.IsGroupPlaying(_activeReddingtonMusicGroup))
                    ExpansionAudioService.FadeGroup(_activeReddingtonMusicGroup, 0f, 3.0f, play: false);
                _activeReddingtonMusicGroup = null;
            }

            if (_zoneRoot != null && _zoneRoot.activeSelf)
                _zoneRoot.SetActive(false);

            if (_hasSavedAmbientLight)
            {
                RenderSettings.ambientLight = _savedAmbientLight;
                _hasSavedAmbientLight = false;
            }
            RestoreReddingtonSkybox();
            _wasInsideHartleys = false;
            _underReddingtonCover = false;
            _hartleyInteriorBlend = 0f;
            IsInReddington = false;
            EstateWeatherVisuals.NotifyReturnedToEstate();
        }

        private void CompleteReturnToGarageUnderBlack()
        {
            if (!IsInReddington) return;

            // Transition back to Mount Holly Manor via WorldZoneService (deactivates CotR_ReddingtonZone
            // & Reddington_Sun, restores skybox/ambient light, and restores Mt. Holly Estate & Garage!)
            WorldZoneService.ReturnToBaseZone(reason: "ReddingtonCarReturn", isExternalExit: false);

            // Return trip adds another scratch (capped at 2/day, never persisted)
            IncrementCarScratches();

            // Ensure Garage _CULLABLE is awake and refresh scratches on the real Garage car!
            if (_lastGarageRoom == null)
                _lastGarageRoom = FindActiveGarageRoom();
            if (_lastGarageRoom != null)
            {
                var cull = _lastGarageRoom.Find("_CULLABLE");
                if (cull != null && !cull.gameObject.activeSelf)
                    cull.gameObject.SetActive(true);
                ApplyScratchesToGarageCar(_lastGarageRoom);
            }

            Vector3 dest = _garageReturnPlayerPos.sqrMagnitude > 1f
                ? _garageReturnPlayerPos + new Vector3(0f, 0.25f, 0f)
                : (_lastGarageRoom != null
                    ? _lastGarageRoom.TransformPoint(new Vector3(-1.35f, 1.05f, -0.2f))
                    : new Vector3(0f, 1.2f, 0f));

            WarpPlayerClean(dest, _garageReturnPlayerYaw, ensureSurfaceReady: true);
            ExpansionCore.DebugInfo($"[Reddington] Drove back to Mt. Holly Garage (scratchesToday={CarScratchesToday}/2).");
        }


        // ====================================================================
        // Safe Player Warp (Correct MouseLook Facing & Zero Gravity Glitches)
        // ====================================================================

        private static void WarpPlayerClean(Vector3 targetPos, float yawDeg, bool ensureSurfaceReady = false) =>
            BluePrinceFramework.Player.PlayerControlService.TeleportImmediate(
                targetPos,
                yawDeg,
                ensureSurfaceReady: ensureSurfaceReady);

    }
}
