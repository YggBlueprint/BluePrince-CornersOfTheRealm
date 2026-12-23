using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using BluePrinceExpansion.Quests;
using BluePrinceRooms;
using Il2Cpp;
using UnityEngine;
using UnityEngine.Rendering;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    public enum BelvedereWeather
    {
        Normal = 0,
        Snow = 1,
        Drought = 2
    }

    /// <summary>
    /// Integrates the 2×5 (50m × 20m) Belvedere behind Room 46 directly into Mount Holly Estate (level2).
    ///
    /// World Coordinates (verified against level2):
    ///   - Origin: (35.0, 0.0, 100.0) -> spans World X=[10..60], Y=0.0, Z=[100..120].
    ///   - Protruding Room 46 occupies C10: World X=[30..40], Z=[100..110] (matches /ROOMS/Antechamber/Room 46 at (35,0,105)).
    ///   - Corner Tunnel Portals: A9->A10 at (15.0, 0.0, 100.0) & E9->E10 at (55.0, 0.0, 100.0).
    ///   - Room 46 West Foyer Exterior Door & Brass Alcove Lever: (30.0, 0.0, 102.5) / (29.8, 1.45, 103.5).
    ///   - Octagonal Moon-Dial Gazebo (with canonical Rogue Moon finial): centered at (35.0, 0.0, 116.0).
    ///   - North Moon Shard Cradle: (35.0, 2.02, 116.0).
    ///   - Mary's Corarica Winter Letter: (36.42, 1.62, 114.58).
    ///   - East Wing Shovel Dig Bed: (53.2, 0.35, 116.9).
    ///
    /// Modular Runtime & Weather Architecture:
    ///   - 4 permanent OBJ bundles (ground, room46, gazebo, props) + 1 toggleable Orange Snow overlay OBJ,
    ///     all parsed off-thread via pure-BCL Task.Run (zero UnityEngine/Il2Cpp calls on worker threads).
    ///   - Normal (default, zero snow) -> Orange Snow (snow overlay ON + snow textures) -> Pink Drought (water OFF + parched turf).
    ///   - Hides vanilla Clock Tower placeholder buildings behind Room 46 (/DAY/_Clocktower - Roofview/Roofview/...)
    ///     and Room 46 exterior rock clutter (/ROOMS/Room 46 Terrain/{Westside,East Side,House Facade}) so the real
    ///     Belvedere is visible from the Clock Tower starting Day 1!
    /// </summary>
    public sealed partial class BelvedereController : IExpansionModule
    {
        public string Name => "The Belvedere (Behind Room 46)";
        public int Priority => 63;

        // Embedded OBJ resource names (auto-embedded by BluePrinceExpansion.csproj)
        private const string ResPrefixModels = "BluePrinceExpansion.Belvedere.Models.";
        private const string ResPrefixTex = "BluePrinceExpansion.Belvedere.Textures.";

        private const string ObjGround = ResPrefixModels + "belvedere_ground.obj";
        private const string ObjRoom46 = ResPrefixModels + "belvedere_room46.obj";
        private const string ObjR46DoorWest = ResPrefixModels + "belvedere_r46_door_west.obj";
        private const string ObjR46DoorEast = ResPrefixModels + "belvedere_r46_door_east.obj";
        private const string ObjGHDoorWest = ResPrefixModels + "belvedere_gh_door_west.obj";
        private const string ObjGHDoorEast = ResPrefixModels + "belvedere_gh_door_east.obj";
        private const string ObjGazebo = ResPrefixModels + "belvedere_gazebo.obj";
        private const string ObjProps = ResPrefixModels + "belvedere_props.obj";
        private const string ObjSnowOverlay = ResPrefixModels + "belvedere_snow_overlay.obj";
        private const string ManifestVanillaProps = ResPrefixModels + "belvedere_vanilla_props.manifest.json";

        // Rank 9 Tunnel Gatehouse & B9/D9 Arched Double Oak Doors kinematics
        private const float TunnelArchDoorOpenAngleDeg = 92.0f;
        private const float TunnelDoorAnimSpeed = 0.78f;

        // Room 46 Rotating Fireplace + Exterior North Rear Double Oak Doors kinematics
        private static readonly Vector3 R46NorthDoorWestHingePos = new Vector3(-0.795f, 0.0f, 9.60f);
        private static readonly Vector3 R46NorthDoorEastHingePos = new Vector3(+0.795f, 0.0f, 9.60f);
        private const float R46NorthDoorOpenAngleDeg = 90.0f;
        private static readonly Vector3 FireplacePivotWorldPos = new Vector3(33.90f, 0.0f, 108.24f);
        private const float FireplaceOpenAngleDeg = 102.0f;
        private const float FireplaceAnimDur = 2.25f;

        // East Garden <-> Belvedere two-sided shortcut connector OBJs (all local to BelvedereOrigin)
        private const string ObjConnCove           = ResPrefixModels + "en_connector_cove.obj";
        private const string ObjConnOverlookCavern = ResPrefixModels + "en_connector_overlook_cavern.obj";
        private const string ObjConnRockIntact     = ResPrefixModels + "en_connector_rock_intact.obj";
        private const string ObjConnRockSmash      = ResPrefixModels + "en_connector_rock_smashed.obj";
        private const string ObjConnGateStatic     = ResPrefixModels + "en_connector_gate_static.obj";
        private const string ObjConnGateLeafSouth  = ResPrefixModels + "en_connector_gate_leaf_south.obj";
        private const string ObjConnGateLeafNorth  = ResPrefixModels + "en_connector_gate_leaf_north.obj";
        private const string ObjConnGateBar        = ResPrefixModels + "en_connector_gate_bar.obj";

        // Exact hinge pivots & sliding bar travel for smooth Orchard-style animated gate opening
        private static readonly Vector3 SEGateSouthHingePos = new Vector3(25.0f, 0.0f, 2.35f);
        private static readonly Vector3 SEGateNorthHingePos = new Vector3(25.0f, 0.0f, 4.65f);
        private static readonly Vector3 SEGateBarClosedPos  = new Vector3(24.83f, 1.18f, 3.325f);
        private static readonly Vector3 SEGateBarOpenPos    = new Vector3(24.83f, 1.18f, 1.175f);
        private const float SEGateOpenAngleDeg = 82.0f;
        private const float SEGateBarSlideDur  = 0.45f;
        private const float SEGateSwingStart   = 0.38f;
        private const float SEGateSwingDur     = 2.18f; // Matches Orchard_Gate_Open (2.415s) weighty swing!
        private const float SEGateNorthStagger = 0.08f;
        private const float SEGateAnimTotalDur = 2.66f;

        // Verified level2 world coordinates
        public static readonly Vector3 BelvedereOrigin = new Vector3(35.0f, 0.0f, 100.0f);
        public static readonly Vector3 ArrivalA10Pos = new Vector3(14.2f, 0.08f, 104.8f);
        public static readonly Vector3 ArrivalE10Pos = new Vector3(55.8f, 0.08f, 104.8f);
        public static readonly Vector3 WestFoyerOutsidePos = new Vector3(35.0f, 0.08f, 111.8f);
        public static readonly Vector3 Room46InsideFoyerPos = new Vector3(35.0f, 0.08f, 105.0f);
        public static readonly Vector3 MoonShardCradleWorldPos = new Vector3(35.0f, 2.02f, 116.0f);
        public static readonly Vector3 EastRockApproachPos = new Vector3(62.05f, 0.08f, 89.2f);
        public static readonly Vector3 NorthSEGateApproachPos = new Vector3(53.8f, 0.08f, 106.2f);

        // Local-space interaction anchors (relative to BelvedereOrigin)
        private static readonly Vector3 LocalLeverPos = new Vector3(1.72f, 1.48f, 9.76f);
        private static readonly Vector3 LocalNorthDoorOutPos = new Vector3(0.00f, 1.15f, 9.74f);
        private static readonly Vector3 LocalMaryLetterPos = new Vector3(1.26f, 1.594f, 14.44f);
        private static readonly Color MaryBlueEnvelopeColor = new Color(0.14f, 0.28f, 0.56f, 1f);
        private const string TexEffigyChamberCard = "BluePrinceExpansion.OrindiaCards.effigy_chamber-north.png";
        private static Texture2D _effigyChamberCardTex;
        private static readonly Vector3 LocalPondInscriptionPos = new Vector3(-5.05f, 0.0965f, 12.90f);
        private static readonly Vector3 LocalDigBedPos = new Vector3(18.20f, 0.42f, 15.90f);
        private static readonly Vector3 LocalEastRockPos = new Vector3(27.05f, 1.65f, -6.55f);
        private static readonly Vector3 LocalSEGateBarPos = new Vector3(24.68f, 1.18f, 3.50f);

        private const string TagLever = "CotR_Belvedere_Room46Lever";
        private const string TagNorthDoorOut = "CotR_Belvedere_Room46DoorOut";
        private const string TagFireplaceDoor = "CotR_Belvedere_Room46Fireplace";
        private const string TagMaryLetter = "CotR_Belvedere_MaryLetter";
        private const string TagDigBed = "CotR_Belvedere_DigBed";
        private const string TagBuriedSketch = "CotR_Belvedere_BuriedSketch";
        private const string TagEastFissuredRock = "CotR_Belvedere_EastFissuredRock";
        private const string TagSEGateBar = "CotR_Belvedere_SEGateBar";
        private const string MaryLetterDocName = "CotR_Belvedere_MaryLetter - doc";
        public const string BelvedereUnlockId = "belvedere";

        // Split these named OBJ sub-objects into separate toggleable child GameObjects
        private static readonly HashSet<string> SplitObjectNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Reflecting_Basins_Water",
            "Gazebo_Lunar_Crystal",
            "Parterres_Wildflower_Accents",
            "E11_Shovel_DigBed_Earth",
            "Rank9_TunnelDark",
            "Tunnel_VaultInterior"
        };

        // Material -> Texture + Fallback Color palette (calibrated for Bequest__MasterMaterial)
        private sealed class MatSpec
        {
            public string TexName;
            public Color Tint;
            public bool Emissive;
            public bool TranslucentGlass;
            public bool Water;
            public bool RoughSurface;
            public bool SkipOutline;
        }

        private static readonly Dictionary<string, MatSpec> MaterialSpecs = new Dictionary<string, MatSpec>(StringComparer.OrdinalIgnoreCase)
        {
            ["Mat_Flagstone_Normal"] = new MatSpec { TexName = "flagstone_normal.png", Tint = new Color(0.84f, 0.86f, 0.90f, 1f), RoughSurface = false },
            ["Mat_Turf_Normal"]      = new MatSpec { TexName = "turf_normal.png",      Tint = new Color(0.74f, 0.82f, 0.72f, 1f), RoughSurface = false },
            ["Mat_Boxwood_Normal"]   = new MatSpec { TexName = "boxwood_snow.png",     Tint = new Color(0.42f, 0.58f, 0.44f, 1f), RoughSurface = false },
            ["Mat_Limestone"]        = new MatSpec { TexName = "limestone_ashlar.png", Tint = new Color(0.84f, 0.83f, 0.80f, 1f), RoughSurface = false },
            ["Mat_LimestoneTrim"]    = new MatSpec { TexName = "limestone_trim.png",   Tint = new Color(0.82f, 0.83f, 0.85f, 1f), RoughSurface = false },
            ["Mat_FlowerEngravings"] = new MatSpec { TexName = "west_loggia_flower_engravings.png", Tint = new Color(0.84f, 0.85f, 0.86f, 1f), RoughSurface = false, SkipOutline = true },
            ["Mat_QuoinSlate"]       = new MatSpec { TexName = "quoin_slate.png",      Tint = new Color(0.78f, 0.82f, 0.88f, 1f), RoughSurface = false },
            ["Mat_SlateRoof"]        = new MatSpec { TexName = "slate_roof.png",       Tint = new Color(0.76f, 0.82f, 0.90f, 1f), RoughSurface = false },
            ["Mat_Verdigris"]        = new MatSpec { TexName = "verdigris_dome.png",   Tint = new Color(0.78f, 0.88f, 0.86f, 1f), RoughSurface = false },
            ["Mat_VerdigrisRib"]     = new MatSpec { TexName = "verdigris_rib.png",    Tint = new Color(0.76f, 0.84f, 0.82f, 1f), RoughSurface = false },
            ["Mat_GazeboMedallion"]  = new MatSpec { TexName = "gazebo_medallion.png", Tint = new Color(0.86f, 0.83f, 0.75f, 1f), RoughSurface = false },
            ["Mat_OakDoor"]          = new MatSpec { TexName = "oak_door.png",         Tint = new Color(0.68f, 0.56f, 0.44f, 1f), RoughSurface = false },
            ["Mat_DigEarth"]         = new MatSpec { TexName = "dig_earth.png",        Tint = new Color(0.76f, 0.68f, 0.60f, 1f), RoughSurface = false },
            ["Mat_Brass"]            = new MatSpec { TexName = "brass_aged.png",       Tint = new Color(0.92f, 0.86f, 0.72f, 1f), RoughSurface = false },
            ["Mat_Marble"]           = new MatSpec { TexName = "marble_veined.png",    Tint = new Color(0.86f, 0.86f, 0.84f, 1f), RoughSurface = false },
            ["Mat_WroughtIron"]      = new MatSpec { TexName = "wrought_iron.png",     Tint = new Color(0.74f, 0.78f, 0.84f, 1f), RoughSurface = false },
            ["Mat_LetterCream"]      = new MatSpec { TexName = null,                   Tint = new Color(0.90f, 0.85f, 0.75f, 1f), RoughSurface = false },
            ["Mat_TwineBlue"]        = new MatSpec { TexName = null,                   Tint = new Color(0.14f, 0.36f, 0.76f, 1f), RoughSurface = false },
            ["Mat_WaxRed"]           = new MatSpec { TexName = null,                   Tint = new Color(0.68f, 0.14f, 0.16f, 1f), RoughSurface = false },
            ["Mat_Wildflower"]       = new MatSpec { TexName = null,                   Tint = new Color(0.84f, 0.82f, 0.88f, 1f), RoughSurface = false, SkipOutline = true },
            ["Mat_BasinDryStone"]    = new MatSpec { TexName = "limestone_ashlar.png", Tint = new Color(0.62f, 0.58f, 0.52f, 1f), RoughSurface = false },
            ["Mat_CliffRock"]        = new MatSpec { TexName = null,                   Tint = new Color(0.30f, 0.33f, 0.37f, 1f), RoughSurface = false },
            ["Mat_TunnelRock"]       = new MatSpec { TexName = "tunnel_rock.png",      Tint = new Color(0.76f, 0.80f, 0.86f, 1f), RoughSurface = false, SkipOutline = true },
            ["Mat_TunnelOutcrop"]    = new MatSpec { TexName = "tunnel_rock.png",      Tint = new Color(0.56f, 0.60f, 0.66f, 1f), RoughSurface = false },
            ["Mat_TunnelTimber"]     = new MatSpec { TexName = "tunnel_timber.png",    Tint = new Color(0.74f, 0.68f, 0.62f, 1f), RoughSurface = false },
            ["Mat_GorgeCliffRock"]   = new MatSpec { TexName = null,                   Tint = new Color(0.35f, 0.39f, 0.44f, 1f), RoughSurface = false },
            ["Mat_FissureRock"]      = new MatSpec { TexName = null,                   Tint = new Color(0.46f, 0.44f, 0.39f, 1f), RoughSurface = false },
            ["Mat_FissureDark"]      = new MatSpec { TexName = null,                   Tint = new Color(0.03f, 0.04f, 0.06f, 1f), RoughSurface = false, SkipOutline = true },
            ["Mat_Snow"]             = new MatSpec { TexName = "snow_ground.png",      Tint = new Color(0.82f, 0.86f, 0.92f, 1f), RoughSurface = false, SkipOutline = true },
            ["Mat_TunnelDark"]       = new MatSpec { TexName = null,                   Tint = new Color(0.06f, 0.08f, 0.11f, 1f), RoughSurface = false, SkipOutline = true },
            ["Mat_Water"]            = new MatSpec { TexName = null,                   Tint = new Color(0.10f, 0.21f, 0.33f, 0.80f), Water = true, SkipOutline = true },
            ["Mat_GlassWindow"]      = new MatSpec { TexName = null,                   Tint = new Color(0.56f, 0.43f, 0.24f, 1.00f), TranslucentGlass = true, SkipOutline = true },
            ["Mat_LanternGlow"]      = new MatSpec { TexName = null,                   Tint = new Color(0.76f, 0.54f, 0.24f, 1f), Emissive = true, SkipOutline = true },
            ["Mat_CandleFlame"]      = new MatSpec { TexName = null,                   Tint = new Color(1.00f, 0.86f, 0.46f, 1f), Emissive = true, SkipOutline = true },
            ["Mat_LunarCrystal"]     = new MatSpec { TexName = null,                   Tint = new Color(1.00f, 0.93f, 0.66f, 1f), Emissive = true, SkipOutline = true },
        };

        // Pure .NET BCL mesh payload (ZERO UnityEngine / Il2Cpp types touched on Task.Run threads!)
        private sealed class RawObjectChunk
        {
            public string ObjectKey; // "Main" or split object name
            public float[] MainVerts;
            public float[] MainNormals;
            public float[] MainUv1;
            public float[] MainUv2;
            public int[][] MainSubTris;
            public List<string> Groups;
            public float[] HullVerts;
            public int[] HullTris;
        }

        private sealed class UploadedChunk
        {
            public string ObjectKey;
            public Mesh MainMesh;
            public Mesh HullMesh;
            public List<string> Groups;
        }

        private static BelvedereController _instance;

        // Cross-day persistent caches (parsed once per process!)
        private static readonly Dictionary<string, List<UploadedChunk>> _bundleCache = new Dictionary<string, List<UploadedChunk>>();
        private static readonly Dictionary<string, Task<List<RawObjectChunk>>> _parseTasks = new Dictionary<string, Task<List<RawObjectChunk>>>();
        private static BluePrinceFramework.Assets.VanillaPropManifest _vanillaPropsManifest;
        private static List<string> _vanillaPropsRequiredAssets;
        private static bool _vanillaPropsManifestAttempted;
        private static UploadedChunk _vanillaPropsMainUploaded;
        private static UploadedChunk _vanillaPropsOutUploaded;
        private static readonly Dictionary<string, Material> _vanillaLiveMatCache = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);
        private static bool _vanillaLiveMatsScanned;
        private static readonly Dictionary<string, Material> _matCache = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Texture2D> _texCache = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        private static AudioClip _cachedOrchardGateClip;
        private static AudioClip _cachedBarSlideClip;
        private static AudioClip _cachedFireplaceGrindClip;
        private static bool _audioClipsSearched;
        private static UploadedChunk _cachedWallGapSealChunk;
        private static UploadedChunk _cachedWallGapEaveSealChunk;
        private static UploadedChunk _cachedTunnelOakDoorsChunk;
        private static UploadedChunk _cachedOrindianStairCliffChunk;
        private static UploadedChunk _cachedOrindianSWGapSealChunk;
        private static UploadedChunk _cachedOrindianNECliffShoulderChunk;
        private static UploadedChunk _cachedRiverCutCliffMaskChunk;
        private static UploadedChunk _cachedNEHeadlandCliffChunk;
        private static UploadedChunk _cachedSEGateSouthGapSealChunk;
        private static UploadedChunk _cachedFireplaceBackingChunk;

        // Per-day scene objects
        private GameObject _root;
        private GameObject _maryLetterDocAnchor;
        private GameObject _pondWaterTableInscriptionGo;
        private GameObject _pondWaterTableSubmergedHintGo;
        private GameObject _groundGo;
        private GameObject _room46Go;
        private GameObject _room46WingGo;
        private GameObject _rank9RoofGo;
        private GameObject _gazeboGo;
        private GameObject _propsGo;
        private GameObject _snowOverlayGo;
        private GameObject _waterGo;
        private GameObject _wildflowersGo;
        private GameObject _digBedEarthGo;
        private GameObject _digBedEarthOutlineGo;
        private GameObject _digBedDugHoleGo;
        private GameObject _buriedSketchDocAnchor;
        private GameObject _digBedInteractColGo;
        private GameObject _buriedSketchInteractColGo;
        private static Mesh _cachedDugPitMesh;
        private static Material _cachedDugPitMat;
        private static Material _cachedDugPitFloorMat;
        private static Texture2D _cachedDustPuffTex;
        private static Material _cachedDustPuffMat;

        // Vanilla-style shovel dig sequence (fade-out + Quick-Dig/Quick-JackHammer SFX + pit swap + fade-in)
        private enum DigSequencePhase { Idle = 0, FadeOut = 1, HoldBlack = 2, FadeIn = 3 }
        private DigSequencePhase _digPhase = DigSequencePhase.Idle;
        private float _digPhaseElapsed;
        private bool _digWorldSwapped;
        private FirstPersonController _digFrozenFps;
        private bool _digWasFpsEnabled;
        private const float DigFadeOutDur = 0.50f;
        private const float DigHoldBlackDur = 0.70f;
        private const float DigFadeInDur = 0.50f;
        private GameObject _allowanceTokenGo;
        private Collider _allowanceTokenCol;
        private int _northBalustradeColId;
        private int _eastBalustradeNorthColId;
        private PlayMakerFSM _cachedGlobalManagerFsm;
        private GameObject _vanillaBotanicalGo;
        private bool _vanillaBotanicalAttached;
        private Animator[] _gardenBirdAnims;
        private float[] _gardenBirdNextActionAt;
        private static readonly int AnimBirdAction = Animator.StringToHash("Action");
        private static readonly int[] PerchedBirdActions = { 0, 1, 2, 3, 4 };
        private GameObject _moonShardCrystalGo;
        private Light _foyerCoachLight;
        private Light _crystalLight;

        // Room 46 Rotating Fireplace, Exterior North Rear Double Oak Doors & Cloned Vanilla Wall Lever
        private GameObject _r46NorthDoorWestGo;
        private GameObject _r46NorthDoorEastGo;
        private bool _r46DoorsAttached;
        private GameObject _vanillaHearthLeverGo;
        private Animator _vanillaLeverAnimator;
        private bool _vanillaLeverAttached;
        private GameObject _r46LeverInteractGo;
        private GameObject _r46PassageBlockerColGo;
        private GameObject _r46NorthDoorInteractGo;
        private GameObject _redTrialSentinelRoot;
        private string _redTrialSentinelPieceKind = "";
        private AudioSource _r46DoorAudioSource;
        private Room _antechamberRoom;
        private GameObject _antechamberStaticGo;
        private GameObject _antechamberLightsGo;
        private GameObject _antechamberTopSpotGo;
        private bool _hidAntechamberUpperForBelvedere;
        private GameObject _vanillaRoom46Go;
        private Collider _room46WallCollider;
        private bool _ignoringRoom46Wall;
        private bool _forcingAntechamberOn;
        private bool _manorInteriorRestoredOnEntry;
        private bool _fireplaceExtracted;
        private GameObject _fireplacePivotGo;
        private GameObject _fireplaceInteractColGo;
        private Collider _fireplaceInteractCol;
        private bool _ignoringFireplaceCol;
        private bool _fireplaceTargetOpen;
        private float _fireplaceProgress;
        private bool _fireplaceAnimActive;
        private bool _fireplaceGrindSoundPlayed;
        private bool _antechamberDoorsUnlockedToday;
        private Transform _antechamberDoorsTf;
        private GameObject _antechamberCameraGo;
        private GameObject _room46YonWindowLightGo;
        private Light _room46YonWindowLight;
        private GameObject _room46VolumetricLightGo;

        // East Garden <-> Belvedere Connector scene objects, state colliders & animated gate pivots
        private GameObject _connCoveGo;
        private GameObject _connRockIntactGo;
        private GameObject _connRockSmashedGo;
        private GameObject _connGateStaticGo;
        private GameObject _connGateLeafSouthGo;
        private GameObject _connGateLeafNorthGo;
        private GameObject _connGateBarGo;
        private AudioSource _seGateAudioSource;
        private GameObject _eastRockBlockerColGo;
        private GameObject _seGateBlockerColGo;
        private GameObject _seGateBarInteractGo;
        private bool _connectorAttached;
        private bool _gateAnimActive;
        private bool _gateSwingSoundPlayed;
        private float _gateAnimElapsed;

        // Rank 9 North-Facing Tunnel Passages (0=A9, 1=B9, 2=D9, 3=E9):
        // Replaces the solid white/limestone Rank 9 back wall behind drafted Rank 9 Tunnels (preserving vanilla
        // Tunnel Rank 9 Cubby before Orange Mora-Jai, and opening a real walkable arched passage into the snowy
        // Belvedere after Orange Mora-Jai is activated!).
        private sealed class Rank9TunnelSlot
        {
            public string Label;
            public int GridCol;
            public float LocalCenterX;
            public float DoorArchCenterX;
            public float DoorHingeZ;
            public bool IsCornerGatehouse;
            public GameObject WallPlugGo;
            public GameObject OpenDecorGo;
            public GameObject DoorWestGo;
            public GameObject DoorEastGo;
            public GameObject BackBlockerColGo;
            public GameObject FrontDoorBlockerColGo;
            public GameObject RampColGo;
            public GameObject FrontInteractColGo;
            public Light VestibuleLight;
            public GameObject TunnelRoomGo;
            public Room TunnelRoomComp;
            public GameObject TunnelCubbyGo;
            public bool HasTunnel;
            public bool PassageOpen;
            public bool CubbyHiddenByUs;
            public bool ForcingTunnelOn;
            public float DoorOpenProgress;
            public bool OpenSoundPlayed;
        }

        private readonly Rank9TunnelSlot[] _tunnelSlots = new Rank9TunnelSlot[]
        {
            new Rank9TunnelSlot { Label = "A9", GridCol = 0, LocalCenterX = -20.0f, DoorArchCenterX = -20.8f, DoorHingeZ = 3.22f, IsCornerGatehouse = true },
            new Rank9TunnelSlot { Label = "B9", GridCol = 1, LocalCenterX = -10.0f, DoorArchCenterX = -10.0f, DoorHingeZ = 0.16f, IsCornerGatehouse = false },
            new Rank9TunnelSlot { Label = "D9", GridCol = 3, LocalCenterX = +10.0f, DoorArchCenterX = +10.0f, DoorHingeZ = 0.16f, IsCornerGatehouse = false },
            new Rank9TunnelSlot { Label = "E9", GridCol = 4, LocalCenterX = +20.0f, DoorArchCenterX = +20.8f, DoorHingeZ = 3.22f, IsCornerGatehouse = true },
        };
        private bool _tunnelDoorsAttached;
        private bool _anyTunnelDoorAnimating;

        private readonly List<GameObject> _interactables = new List<GameObject>(14);
        private readonly List<MeshFilter> _terrainHillMeshFilters = new List<MeshFilter>(4);
        private readonly List<MeshFilter> _terrainIntruderMeshFilters = new List<MeshFilter>(4);
        private readonly Dictionary<int, Mesh> _patchedTerrainBySourceId = new Dictionary<int, Mesh>(6);
        private readonly HashSet<int> _patchedTerrainResultIds = new HashSet<int>();
        private GameObject _cachedDayRoot;
        private GameObject _cachedRoomsRoot;
        private GameObject _orindianCliffPlinthGo;
        private GameObject _overlookVanillaCavernGo;
        private bool _terrainMeshLookupDone;
        private Collider _terrainMainCollider;
        private CharacterController _cachedPlayerCc;
        private bool _ignoringTerrainWall;
        private bool _initialParsesQueued;
        private bool _moonShardVisible;
        private bool _inBelvedere;
        private float _parseReadyTime;
        private float _nextSlowTick;

        // Belvedere weather-reactive ambient & music state
        private AudioSource _gardenWindAudio;
        private AudioSource _gardenBasinWaterAudio;
        private float _gardenWindBaseVol = 0.16f;
        private bool _wasInBelvedere;
        private bool _belvedereMusicTriggeredToday;
        private bool _starsUnseenTriggeredToday;
        private string _activeBelvedereMusicGroup;

        private BelvedereWeather _currentWeather = BelvedereWeather.Normal;

        public static BelvedereWeather CurrentWeather => _instance != null ? _instance._currentWeather : BelvedereWeather.Normal;

        internal static bool IsBalustradeSafetyAirHit(int colliderInstanceId, float hitWorldY)
        {
            if (_instance == null || colliderInstanceId == 0 || hitWorldY <= 1.08f) return false;
            return colliderInstanceId == _instance._northBalustradeColId ||
                   colliderInstanceId == _instance._eastBalustradeNorthColId;
        }

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
            ExpansionRegistry.MoraJaiHouseTriggered += OnMoraJaiHouseTriggered;

            PermanentUnlockManager.Register(new PermanentUnlockDefinition
            {
                Id = BelvedereUnlockId,
                Eyebrow = "THE",
                Title = "Belvedere",
                UnlockedLine1 = "HAS BEEN <b><size=128%>PERMANENTLY</size></b> UNLOCKED",
                UnlockedLine2 = "AND ADDED TO YOUR ESTATE.",
                BenefitDescription = "Unlocks all Antechamber doors\nwhen Room 46 is reached.",
                ArtResourceName = "belvedere_art.png",
                IconResourceName = "belvedere_icon.png",
                UnlockAudioClipName = "Flames of Blue 3",
                IsUnlockedOverride = () => ExpansionSaveState.Current.Room46BelvedereUnlocked,
                OnUnlockedPersisted = () => { ExpansionSaveState.Current.Room46BelvedereUnlocked = true; }
            });
#if DEBUG
            RegisterBelvedereDebugDocuments();
#endif
        }

        public void OnNewDay(int dayNumber)
        {
            try
            {
                CleanupDayObjects();

                _terrainMainCollider = null;
                _terrainHillMeshFilters.Clear();
                _terrainIntruderMeshFilters.Clear();
                _patchedTerrainBySourceId.Clear();
                _patchedTerrainResultIds.Clear();
                _cachedDayRoot = null;
                _cachedRoomsRoot = null;
                _cachedGlobalManagerFsm = null;
                _orindianCliffPlinthGo = null;
                _overlookVanillaCavernGo = null;
                _terrainMeshLookupDone = false;
                _cachedPlayerCc = null;
                _ignoringTerrainWall = false;
                _antechamberRoom = null;
                _antechamberStaticGo = null;
                _antechamberLightsGo = null;
                _antechamberTopSpotGo = null;
                _hidAntechamberUpperForBelvedere = false;
                _vanillaRoom46Go = null;
                _room46WallCollider = null;
                _ignoringRoom46Wall = false;
                _forcingAntechamberOn = false;
                _manorInteriorRestoredOnEntry = false;
                _fireplaceExtracted = false;
                bool unlocked = IsBelvedereUnlocked;
                _fireplaceTargetOpen = unlocked;
                _fireplaceProgress = unlocked ? 1.0f : 0f;
                _fireplaceAnimActive = false;
                _fireplaceGrindSoundPlayed = false;
                _antechamberDoorsUnlockedToday = false;
                _antechamberDoorsTf = null;
                _antechamberCameraGo = null;
                _room46YonWindowLightGo = null;
                _room46YonWindowLight = null;
                _room46VolumetricLightGo = null;
                _initialParsesQueued = false;
                _moonShardVisible = false;
                _inBelvedere = false;
                _wasInBelvedere = false;
                _belvedereMusicTriggeredToday = false;
                _starsUnseenTriggeredToday = false;
                _activeBelvedereMusicGroup = null;
                _currentWeather = BelvedereWeather.Normal;
                _parseReadyTime = Time.unscaledTime + 1.55f; // staggered from EastGardenPergola (1.25f)
                _nextSlowTick = Time.unscaledTime + 0.53f;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[Belvedere] OnNewDay error: {ex.Message}");
            }
        }

        private void CleanupDayObjects()
        {
            AbortDigSequence(restoreControl: false);
            SetAntechamberUpperHiddenForBelvedere(false);
            ExteriorVisibilityCoordinator.UnregisterOrindianCavernRoots();
            if (_root != null) Object.Destroy(_root);
            if (_orindianCliffPlinthGo != null) Object.Destroy(_orindianCliffPlinthGo);
            if (_fireplacePivotGo != null) Object.Destroy(_fireplacePivotGo);
            _root = null;
            _maryLetterDocAnchor = null;
            _buriedSketchDocAnchor = null;
            _digBedInteractColGo = null;
            _buriedSketchInteractColGo = null;
            _pondWaterTableInscriptionGo = null;
            _pondWaterTableSubmergedHintGo = null;
            _groundGo = null;
            _room46Go = null;
            _room46WingGo = null;
            _rank9RoofGo = null;
            _gazeboGo = null;
            _propsGo = null;
            _snowOverlayGo = null;
            _waterGo = null;
            _wildflowersGo = null;
            _digBedEarthGo = null;
            _digBedEarthOutlineGo = null;
            _digBedDugHoleGo = null;
            _allowanceTokenGo = null;
            _allowanceTokenCol = null;
            _northBalustradeColId = 0;
            _eastBalustradeNorthColId = 0;
            _vanillaBotanicalGo = null;
            _vanillaBotanicalAttached = false;
            _gardenBirdAnims = null;
            _gardenBirdNextActionAt = null;
            _moonShardCrystalGo = null;
            _foyerCoachLight = null;
            _crystalLight = null;
            _r46NorthDoorWestGo = null;
            _r46NorthDoorEastGo = null;
            _r46DoorsAttached = false;
            _vanillaHearthLeverGo = null;
            _vanillaLeverAnimator = null;
            _vanillaLeverAttached = false;
            _r46LeverInteractGo = null;
            _r46PassageBlockerColGo = null;
            _r46NorthDoorInteractGo = null;
            _redTrialSentinelRoot = null;
            _redTrialSentinelPieceKind = "";
            _r46DoorAudioSource = null;
            _fireplacePivotGo = null;
            _fireplaceInteractColGo = null;
            _fireplaceInteractCol = null;
            _ignoringFireplaceCol = false;
            _connCoveGo = null;
            _connRockIntactGo = null;
            _connRockSmashedGo = null;
            _connGateStaticGo = null;
            _connGateLeafSouthGo = null;
            _connGateLeafNorthGo = null;
            _connGateBarGo = null;
            _seGateAudioSource = null;
            _gardenWindAudio = null;
            _gardenBasinWaterAudio = null;
            _eastRockBlockerColGo = null;
            _seGateBlockerColGo = null;
            _seGateBarInteractGo = null;
            _orindianCliffPlinthGo = null;
            _overlookVanillaCavernGo = null;
            _connectorAttached = false;
            _gateAnimActive = false;
            _gateSwingSoundPlayed = false;
            _gateAnimElapsed = 0f;
            _tunnelDoorsAttached = false;
            _anyTunnelDoorAnimating = false;
            for (int i = 0; i < _tunnelSlots.Length; i++)
            {
                var s = _tunnelSlots[i];
                if (s.ForcingTunnelOn && s.TunnelRoomComp != null)
                {
                    try
                    {
                        if (s.TunnelRoomComp.CullingType == CullingState.Forced_on)
                        {
                            s.TunnelRoomComp.CullingType = CullingState.Auto;
                            s.TunnelRoomComp.AutoBehaviour();
                        }
                    }
                    catch { }
                }
                s.WallPlugGo = null;
                s.OpenDecorGo = null;
                s.DoorWestGo = null;
                s.DoorEastGo = null;
                s.BackBlockerColGo = null;
                s.FrontDoorBlockerColGo = null;
                s.RampColGo = null;
                s.FrontInteractColGo = null;
                s.VestibuleLight = null;
                s.TunnelRoomGo = null;
                s.TunnelRoomComp = null;
                s.TunnelCubbyGo = null;
                s.HasTunnel = false;
                s.PassageOpen = false;
                s.CubbyHiddenByUs = false;
                s.ForcingTunnelOn = false;
                s.DoorOpenProgress = 0f;
                s.OpenSoundPlayed = false;
            }
            _interactables.Clear();
        }

        private void OnMoraJaiHouseTriggered(MoraJaiColor color)
        {
            if (color == MoraJaiColor.Orange)
                SetWeatherMode(BelvedereWeather.Snow);
            else if (color == MoraJaiColor.Pink)
                SetWeatherMode(BelvedereWeather.Drought);
            else
                SetWeatherMode(BelvedereWeather.Normal);

            SyncRank9TunnelPassages(immediate: false);
        }

        private bool _suspendedAntechamberHideForQuickSave;

        internal static void SuspendAntechamberHideForQuickSave()
        {
            if (_instance == null) return;
            _instance._suspendedAntechamberHideForQuickSave = _instance._hidAntechamberUpperForBelvedere;
            if (_instance._hidAntechamberUpperForBelvedere)
                _instance.SetAntechamberUpperHiddenForBelvedere(false);
        }

        internal static void ResumeAntechamberHideAfterQuickSave()
        {
            if (_instance == null || !_instance._suspendedAntechamberHideForQuickSave) return;
            _instance._suspendedAntechamberHideForQuickSave = false;
            _instance.SetAntechamberUpperHiddenForBelvedere(true);
        }

        internal static void CaptureQuickSave(QuickSave.BelvedereQuickSaveData dst)
        {
            if (dst == null || _instance == null) return;
            dst.WasInBelvedere = _instance._inBelvedere || _instance._wasInBelvedere;
            dst.CurrentWeather = (int)_instance._currentWeather;
            dst.MoonShardVisible = _instance._moonShardVisible;
            dst.FireplaceTargetOpen = _instance._fireplaceTargetOpen;
            dst.FireplaceProgress = _instance._fireplaceProgress;
            dst.AntechamberDoorsUnlockedToday = _instance._antechamberDoorsUnlockedToday;
            dst.BelvedereMusicTriggeredToday = _instance._belvedereMusicTriggeredToday;
            dst.StarsUnseenTriggeredToday = _instance._starsUnseenTriggeredToday;
        }

        internal static void RestoreQuickSave(QuickSave.BelvedereQuickSaveData src)
        {
            if (src == null || _instance == null) return;
            _instance._currentWeather = (BelvedereWeather)src.CurrentWeather;
            _instance._moonShardVisible = src.MoonShardVisible;
            _instance._fireplaceTargetOpen = src.FireplaceTargetOpen || IsBelvedereUnlocked;
            _instance._fireplaceProgress = _instance._fireplaceTargetOpen ? Mathf.Max(src.FireplaceProgress, IsBelvedereUnlocked ? 1f : src.FireplaceProgress) : src.FireplaceProgress;
            _instance._antechamberDoorsUnlockedToday = src.AntechamberDoorsUnlockedToday;
            _instance._belvedereMusicTriggeredToday = src.BelvedereMusicTriggeredToday;
            _instance._starsUnseenTriggeredToday = src.StarsUnseenTriggeredToday;
            _instance._inBelvedere = src.WasInBelvedere;
            _instance._wasInBelvedere = src.WasInBelvedere;

            // Start OBJ parses immediately (skip 1.55s startup stagger) so Belvedere floor colliders
            // are ready before Phase 4 PlayerManager.RestoreCoroutine raycasts for ground!
            _instance._parseReadyTime = 0f;
            if (!_instance._initialParsesQueued)
            {
                _instance._initialParsesQueued = true;
                EnsureParseStarted(ObjGround, 0.014f);
                EnsureParseStarted(ObjRoom46, 0.016f);
                EnsureParseStarted(ObjR46DoorWest, 0.011f);
                EnsureParseStarted(ObjR46DoorEast, 0.011f);
                EnsureParseStarted(ObjGHDoorWest, 0.011f);
                EnsureParseStarted(ObjGHDoorEast, 0.011f);
                EnsureParseStarted(ObjGazebo, 0.012f);
                EnsureParseStarted(ObjProps, 0.013f);
                EnsureParseStarted(ObjSnowOverlay, 0.0f);
                EnsureParseStarted(ObjConnCove, 0.014f);
                EnsureParseStarted(ObjConnOverlookCavern, 0.015f);
                EnsureParseStarted(ObjConnRockIntact, 0.015f);
                EnsureParseStarted(ObjConnRockSmash, 0.013f);
                EnsureParseStarted(ObjConnGateStatic, 0.011f);
                EnsureParseStarted(ObjConnGateLeafSouth, 0.010f);
                EnsureParseStarted(ObjConnGateLeafNorth, 0.010f);
                EnsureParseStarted(ObjConnGateBar, 0.010f);
                EnsureVanillaPropsParseStarted();
            }
            if (_instance._root == null)
                _instance.BuildBelvedereIfReady();
            _instance.ApplyWeatherVisuals();
            _instance.ApplyConnectorStates();
            _instance.SyncRank9TunnelPassages(immediate: true);
        }

        internal static void RefreshAfterQuickLoad()
        {
            if (_instance == null) return;
            _instance._nextSlowTick = 0f;
            _instance.ApplyWeatherVisuals();
            _instance.ApplyConnectorStates();
            _instance.SyncRank9TunnelPassages(immediate: true);
            SetMoonShardCrystalVisible(_instance._moonShardVisible);
        }

        public static void SetWeatherMode(BelvedereWeather mode)
        {
            if (_instance == null) return;
            _instance._currentWeather = mode;
            if (mode == BelvedereWeather.Snow)
                EnsureParseStarted(ObjSnowOverlay, 0.0f);
            _instance.ApplyWeatherVisuals();
            ExpansionCore.DebugInfo($"[Belvedere] Weather variant set to {mode}.");
        }

        public static void SetMoonShardCrystalVisible(bool visible)
        {
            if (_instance == null) return;
            _instance._moonShardVisible = visible;
            if (_instance._moonShardCrystalGo != null)
                _instance._moonShardCrystalGo.SetActive(visible);
            if (_instance._crystalLight != null)
                _instance._crystalLight.enabled = visible;
        }

        public static bool IsEastNorthRockSmashed => ExpansionSaveState.Current.EastNorthRockSmashed;
        public static bool IsNorthEastGateUnlocked => ExpansionSaveState.Current.NorthEastGateUnlocked;

        public static void SetEastNorthRockSmashed(bool smashed, bool persistSave = true)
        {
            bool wasSmashed = ExpansionSaveState.Current.EastNorthRockSmashed;
            ExpansionSaveState.Current.EastNorthRockSmashed = smashed;
            if (persistSave) ExpansionSaveState.Save();
            _instance?.ApplyConnectorStates();
            if (!wasSmashed && smashed && _instance != null && _instance._root != null)
                _instance.SpawnRockDustBurst(_instance._root.transform.TransformPoint(LocalEastRockPos));
            ExpansionCore.DebugInfo($"[Belvedere] East-North fissured rock set to {(smashed ? "SMASHED" : "INTACT")}.");
        }

        public static void SetNorthEastGateUnlocked(bool unlocked, bool persistSave = true, bool animate = true)
        {
            bool wasUnlocked = ExpansionSaveState.Current.NorthEastGateUnlocked;
            ExpansionSaveState.Current.NorthEastGateUnlocked = unlocked;
            if (persistSave) ExpansionSaveState.Save();

            if (_instance != null)
            {
                if (unlocked && animate && !wasUnlocked && _instance._connectorAttached)
                    _instance.StartGateOpenAnimation();
                else
                    _instance.ApplyConnectorStates();
            }
            ExpansionCore.DebugInfo($"[Belvedere] Belvedere SE Iron Gate set to {(unlocked ? "OPEN" : "BARRED")}.");
        }

#if DEBUG
        public static void DebugWarpToBelvedere()
        {
            if (_instance == null) return;
            _instance.WarpPlayerTo(ArrivalA10Pos, yawDeg: 38f, ensureTerrainOn: true);
        }

        public static void DebugWarpToEastRock()
        {
            if (_instance == null) return;
            _instance.WarpPlayerTo(EastRockApproachPos, yawDeg: 0f, ensureTerrainOn: true);
        }

        public static void DebugWarpToNorthSEGate()
        {
            if (_instance == null) return;
            _instance.WarpPlayerTo(NorthSEGateApproachPos, yawDeg: 122f, ensureTerrainOn: true);
        }

        public static void DebugWarpToEastGardenWide()
        {
            if (_instance == null) return;
            _instance.WarpPlayerTo(new Vector3(64.2f, 0.08f, 79.5f), yawDeg: 34f, ensureTerrainOn: true);
        }

        public static void DebugWarpToOverlook()
        {
            if (_instance == null) return;
            _instance.WarpPlayerTo(new Vector3(80.2f, 1.75f, 95.4f), yawDeg: 292f, ensureTerrainOn: true);
        }

        public static void DebugWarpToRoom46NorthDoor()
        {
            if (_instance == null) return;
            _instance.WarpPlayerTo(new Vector3(35.0f, 0.08f, 112.4f), yawDeg: 180f, ensureTerrainOn: true);
        }

        public static void DebugWarpToRoom46Fireplace()
        {
            if (_instance == null) return;
            _instance.EnsureRoom46LoadedAndForcedOn(forceActivateRoom46: true);
            _instance.WarpPlayerTo(new Vector3(35.0f, 0.08f, 104.8f), yawDeg: 0f, ensureTerrainOn: true);
        }

        public static void DebugWarpToBelvedereDigBed()
        {
            if (_instance == null) return;
            // Stand on East flagstone path just SW of the E11 dig bed (world 53.2, 0.2, 115.9), facing NE toward it
            _instance.WarpPlayerTo(new Vector3(51.4f, 0.08f, 114.2f), yawDeg: 45f, ensureTerrainOn: true);
        }

        public static string DebugResetBelvedereDigBed()
        {
            ExpansionSaveState.SyncForCurrentSlot();
            ExpansionSaveState.Current.BelvedereDigClaimed = false;
            ExpansionSaveState.Save();
            if (_instance != null)
            {
                _instance.AbortDigSequence(restoreControl: true);
                _instance.SyncDigBedVisualState(_instance._currentWeather == BelvedereWeather.Snow);
            }
            return "OK: BelvedereDigClaimed=false";
        }
#endif

        public void OnUpdate()
        {
            if (GridManager.Instance == null) return;

            try
            {
                // 0. Kick off pure-managed background OBJ parses once post-load settles
                if (!_initialParsesQueued && Time.unscaledTime >= _parseReadyTime)
                {
                    _initialParsesQueued = true;
                    EnsureParseStarted(ObjGround, 0.014f);
                    EnsureParseStarted(ObjRoom46, 0.016f);
                    EnsureParseStarted(ObjR46DoorWest, 0.011f);
                    EnsureParseStarted(ObjR46DoorEast, 0.011f);
                    EnsureParseStarted(ObjGHDoorWest, 0.011f);
                    EnsureParseStarted(ObjGHDoorEast, 0.011f);
                    EnsureParseStarted(ObjGazebo, 0.012f);
                    EnsureParseStarted(ObjProps, 0.013f);
                    EnsureParseStarted(ObjSnowOverlay, 0.0f);
                    EnsureParseStarted(ObjConnCove, 0.014f);
                    EnsureParseStarted(ObjConnOverlookCavern, 0.015f);
                    EnsureParseStarted(ObjConnRockIntact, 0.015f);
                    EnsureParseStarted(ObjConnRockSmash, 0.013f);
                    EnsureParseStarted(ObjConnGateStatic, 0.011f);
                    EnsureParseStarted(ObjConnGateLeafSouth, 0.010f);
                    EnsureParseStarted(ObjConnGateLeafNorth, 0.010f);
                    EnsureParseStarted(ObjConnGateBar, 0.010f);
                    EnsureVanillaPropsParseStarted();
                }

                // 1. Upload & assemble Belvedere once base bundles finish parsing
                if (_root == null)
                {
                    BuildBelvedereIfReady();
                }
                else
                {
                    // Lazy-attach snow overlay, vanilla botanical pack, Room 46 hinged North doors, vanilla Wall Lever & East-North connector once parsed
                    if (_snowOverlayGo == null)
                        TryAttachSnowOverlay();
                    if (!_vanillaBotanicalAttached)
                        TrySpawnVanillaBotanicalPack();
                    if (!_r46DoorsAttached)
                        TryAttachRoom46NorthDoors();
                    if (!_tunnelDoorsAttached)
                        TryAttachTunnelArchDoors();
                    if (!_vanillaLeverAttached)
                        TryAttachVanillaHearthLever();
                    if (!_connectorAttached)
                        TryAttachEastNorthConnector();
                    if (_gateAnimActive)
                        UpdateGateOpenAnimation();
                    if (_fireplaceAnimActive)
                        UpdateFireplacePassageAnimation();
                    if (_anyTunnelDoorAnimating)
                        UpdateTunnelArchDoorAnimations();
                    if (_digPhase != DigSequencePhase.Idle)
                        UpdateDigSequence();
                    if (_inBelvedere && _gardenBirdAnims != null)
                        TickGardenSongbirds();
                }

                // 2. Throttled slow tick (~3 Hz): hide vanilla placeholders, sync unlocked lever/door state, ensure fireplace split, detect Tunnel arrival
                float now = Time.unscaledTime;
                if (now >= _nextSlowTick)
                {
                    _nextSlowTick = now + 0.37f;
                    MaintainPlaceholdersAndExterior();
                    SyncUnlockedPassageStateIfNeeded();
                    SyncRedChallengeArchwaySentinel();
                    EnsureRoom46FireplaceExtracted();
                    CheckCornerTunnelWalkout();
                }

                // 3. Per-frame O(1) terrain + Room 46 wall collider bypass & Room 46 / underground visibility
                //    (Shared exterior sector / cliff vista / trigger calibration is owned by ExteriorVisibilityCoordinator!)
                UpdateTerrainWallBypass();
                UpdateRoom46AndUndergroundVisibility();
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[Belvedere] OnUpdate error: {ex.Message}");
            }
        }


    }
}
