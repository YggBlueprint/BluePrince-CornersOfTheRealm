using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using BluePrinceFramework.Assets;
using BluePrinceFramework.World;
using BluePrinceRooms;
using HarmonyLib;
using Il2Cpp;
using UnityEngine;
using UnityEngine.Rendering;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.Orindia
{
    /// <summary>
    /// Self-contained 3x3 underground Orindian Castle drafting engine (Priority 92).
    /// - Anchored at isolated underground Origin = (120, -45, 120) with 10m x 10m tile spacing.
    /// - Exposes dedicated `CotR_OrindianStation` and `Orindian Station` anchors at CenterSouth
    ///   (130, -43.6, 120) so OrindaMinecartPass can warp directly into the Vestibule safely.
    /// - Fixed tile (1, 0) = Orindian Vestibule with Return-to-Manor archway + 3 draft doorways.
    /// - Dedicated 7-room Orindian Blackprint draft pool (instantiating real BluePrinceRooms
    ///   templates via RoomRegistry.ByEngine when installed, or rich dark-obsidian vaulted
    ///   fallback chambers with colliders, dim torch lighting, centerpiece props, and lore plaques).
    /// - Native Blueprint Menu (Tab) 3x3 schematic, `/UI OVERLAY CAM` 3-choice Blackprint draft spread,
    ///   StonePlaque inscription reader, and native world hover hand cursor (`NativeBlueprintUi`).
    /// </summary>
    public sealed class OrindianCastleGrid : IExpansionModule
    {
        public string Name => "Orindian Castle 3x3 Grid";
        public int Priority => 92;

        // Public world geometry constants & state for BlackFlamesController, EffigyRitual, and OrindaMinecartPass
        // CRITICAL: Blue Prince's global out-of-bounds trigger `/MESH SAFETY NET` covers X∈[-159,227], Z∈[-229,380],
        // Y∈[-56.77, -41.09]! Placing B2 at (160, -26, 160) keeps the entire 3x3 castle 15m ABOVE `/MESH SAFETY NET`,
        // 12m BELOW Inner Sanctum (Y=-14.08), and 100m+ clear of all vanilla rooms and triggers.
        public static readonly Vector3 Origin = new Vector3(160f, -26f, 160f);
        public const float TileSize = 10f;
        public const int GridCols = 3;
        public const int GridRows = 3;

        // 78-meter (~22-second walk!) rocky cavern trail starts South of tile (1, 0) at (170, -26, 77),
        // with the cloned Art-Deco Cliff Elevator cab at Z = 76.2 and the Main Castle Door at Z = 155.0
        // leading into tile (1, 0) = (170, -26, 160).
        public const float CavernTrailLength = 78.0f;
        public static Vector3 CavernTrailStart => Origin + new Vector3(TileSize, 0f, -83.0f);
        public static Vector3 OrindianStationPosition => CavernTrailStart + new Vector3(0f, 1.15f, -0.8f);
        public static Vector3 RuinsApproachCenter => Origin + new Vector3(TileSize, 0f, -TileSize);
        public static bool IsPlayerInOrindianCastle { get; private set; }
        public static bool IsPlayerInEffigyChamber { get; private set; }
        public static Vector2Int CurrentOrindianTile { get; private set; } = new Vector2Int(1, 0);
        public static string CurrentOrindianRoomName { get; private set; } = "";
        public static Transform EffigyChamberRoot { get; private set; }
        public static Vector3 EffigyAltarPosition { get; private set; }

        public const int DirNorth = 0;
        public const int DirEast = 1;
        public const int DirSouth = 2;
        public const int DirWest = 3;

        private const string HoverCursorKey = "OrindianCastle.Interact";
        private const string DoorTagPrefix = "CotR_OrindianDoor_";
        private const string PlaqueTagPrefix = "CotR_OrindianPlaque_";
        private const string ReturnArchName = "CotR_OrindianReturnArch";

        private enum InteractHitKind
        {
            None,
            ReturnArch,
            Door,
            Plaque
        }

        private enum RoomShapeKind
        {
            DeadEnd,   // Base opening: South
            Straight,  // Base openings: North, South
            LTurn,     // Base openings: South, East
            TShape,    // Base openings: South, West, East
            FourWay    // Base openings: North, East, South, West
        }

        private sealed class OrindianRoomDef
        {
            public string Id;
            public string DisplayName;
            public string[] EngineAliases;
            public RoomShapeKind Shape;
            public int MinRow;
            public bool Unique;
            public string Headline;
            public string PlaqueTitle;
            public string PlaqueBody;
            public string BonusCounter;
            public int BonusAmount;
            public Color AccentColor;
        }

        private sealed class TileInstance
        {
            public int Col;
            public int Row;
            public OrindianRoomDef Def;
            public float Yaw;
            public bool[] OpenDirs = new bool[4]; // World-space N, E, S, W openings
            public GameObject Root;
            public GameObject[] DoorBarriers = new GameObject[4];
            public Vector3 PlaquePos;
            public bool IsCustomTemplate;
        }

        private static readonly OrindianRoomDef VestibuleDef = new OrindianRoomDef
        {
            Id = "orindian_vestibule",
            DisplayName = "Orindian Vestibule",
            EngineAliases = new[] { "ORINDIAN VESTIBULE", "ORINDIANVESTIBULE" },
            Shape = RoomShapeKind.TShape,
            MinRow = 0,
            Unique = true,
            Headline = "Subterranean landing of the Blackprint castle — lift shaft & rail siding.",
            PlaqueTitle = "ORINDIAN VESTIBULE — B2 LANDING",
            PlaqueBody =
                "Carved into black slate forty-five paces below the Manor's foundations:\n\n" +
                "\"When four exterior flames turn obsidian, the lower brake releases and the oldest rail spur opens. " +
                "Nine vaulted bays lie ahead—three paces deep from South to North. " +
                "At the northernmost rank sleeps the Effigy Chamber, sealed against any hand that has not claimed Scepter or Throne.\"",
            BonusCounter = null,
            BonusAmount = 0,
            AccentColor = new Color(0.45f, 0.48f, 0.62f, 1f)
        };

        private static readonly OrindianRoomDef SolitaryConfinementDef = new OrindianRoomDef
        {
            Id = "solitary_confinement",
            DisplayName = "Solitary Confinement",
            EngineAliases = new[] { "SOLITARY CONFINEMENT", "SOLITARYCONFINEMENT" },
            Shape = RoomShapeKind.DeadEnd,
            MinRow = 0,
            Unique = false,
            Headline = "A cramped, windowless basalt detention cell — a true dead end.",
            PlaqueTitle = null,
            PlaqueBody = null,
            BonusCounter = null,
            BonusAmount = 0,
            AccentColor = new Color(0.36f, 0.39f, 0.48f, 1f)
        };

        private static readonly OrindianRoomDef[] DraftPoolDefs =
        {
            new OrindianRoomDef
            {
                Id = "the_oubliette",
                DisplayName = "The Oubliette",
                EngineAliases = new[] { "THE OUBLIETTE", "THEOUBLIETTE", "OUBLIETTE" },
                Shape = RoomShapeKind.DeadEnd,
                MinRow = 0,
                Unique = true,
                Headline = "Sunken iron-grated shaft carved for silenced royal couriers — Cell II.",
                PlaqueTitle = null,
                PlaqueBody = null,
                BonusCounter = null,
                BonusAmount = 0,
                AccentColor = new Color(0.56f, 0.50f, 0.44f, 1f)
            },
            new OrindianRoomDef
            {
                Id = "the_cells",
                DisplayName = "The Cells",
                EngineAliases = new[] { "THE CELLS", "THECELLS", "CELLS" },
                Shape = RoomShapeKind.TShape,
                MinRow = 0,
                Unique = true,
                Headline = "Vaulted subterranean detention gallery — twin iron-barred cells & warden's ledger.",
                PlaqueTitle = null,
                PlaqueBody = null,
                BonusCounter = null,
                BonusAmount = 0,
                AccentColor = new Color(0.46f, 0.48f, 0.54f, 1f)
            },
            new OrindianRoomDef
            {
                Id = "torch_gallery",
                DisplayName = "Torch Gallery",
                EngineAliases = new[] { "TORCH GALLERY", "TORCHGALLERY" },
                Shape = RoomShapeKind.FourWay,
                MinRow = 0,
                Unique = true,
                Headline = "Grand four-way obsidian colonnade — three burning hearths and one cold brazier.",
                PlaqueTitle = null,
                PlaqueBody = null,
                BonusCounter = null,
                BonusAmount = 0,
                AccentColor = new Color(0.76f, 0.54f, 0.30f, 1f)
            },
            new OrindianRoomDef
            {
                Id = "royal_crypt",
                DisplayName = "Royal Crypt",
                EngineAliases = new[] { "ROYAL CRYPT", "ROYALCRYPT" },
                Shape = RoomShapeKind.LTurn,
                MinRow = 0,
                Unique = true,
                Headline = "Vaulted obsidian ossuary of Orinda Aries's last stewards — an unnamed empty sarcophagus.",
                PlaqueTitle = null,
                PlaqueBody = null,
                BonusCounter = null,
                BonusAmount = 0,
                AccentColor = new Color(0.50f, 0.42f, 0.70f, 1f)
            },
            new OrindianRoomDef
            {
                Id = "kings_chamber",
                DisplayName = "King's Chamber",
                EngineAliases = new[] { "KING'S CHAMBER", "KINGS CHAMBER", "KINGSCHAMBER" },
                Shape = RoomShapeKind.TShape,
                MinRow = 1,
                Unique = true,
                Headline = "Vaulted royal audience chamber & tactical map table (+10 Gold).",
                PlaqueTitle = "KING'S CHAMBER — ROYAL SEAL DECREE",
                PlaqueBody =
                    "An iron-bound decree stamped with the crest of Orinda Aries:\n\n" +
                    "\"Let none unseal the Effigy Chamber until the heir bears the Royal Scepter or has ascended the Throne of the Blue Prince. " +
                    "To shatter the idol before the crown is claimed would break the older oath of the house.\"",
                BonusCounter = "Gold",
                BonusAmount = 10,
                AccentColor = new Color(0.78f, 0.66f, 0.34f, 1f)
            },
            new OrindianRoomDef
            {
                Id = "sunken_aqueduct",
                DisplayName = "Sunken Aqueduct",
                EngineAliases = new[] { "SUNKEN AQUEDUCT", "SUNKENAQUEDUCT" },
                Shape = RoomShapeKind.Straight,
                MinRow = 0,
                Unique = true,
                Headline = "Echoing subterranean stone canal feeding the estate's hidden cisterns (+5 Steps).",
                PlaqueTitle = "SUNKEN AQUEDUCT — HYDROLOGIST'S MARK",
                PlaqueBody =
                    "Brass depth-markers riveted above the black channel:\n\n" +
                    "\"No pump upon Mt. Holly drains the river beyond the West Path, for its bed drinks from this subterranean vein. " +
                    "Only Verra's rose heatwave parches it dry.\"",
                BonusCounter = "Steps",
                BonusAmount = 5,
                AccentColor = new Color(0.34f, 0.56f, 0.68f, 1f)
            },
            new OrindianRoomDef
            {
                Id = "effigy_chamber",
                DisplayName = "Effigy Chamber",
                EngineAliases = new[] { "EFFIGY CHAMBER", "EFFIGYCHAMBER" },
                Shape = RoomShapeKind.DeadEnd,
                MinRow = 2, // Rank 3 only!
                Unique = true,
                Headline = "Rank 3 — Ancient sealed sanctum where the Cursed Effigy was born.",
                PlaqueTitle = "EFFIGY CHAMBER — THRESHOLD INSCRIPTION",
                PlaqueBody =
                    "Deep obsidian runes circle the central dais:\n\n" +
                    "\"Carved from the first shadow beneath Mt. Holly. Only one who bears the Royal Scepter or has ascended the Throne " +
                    "may unseal this altar—and only a blade forged of twin moons can end the curse.\"",
                BonusCounter = null,
                BonusAmount = 0,
                AccentColor = new Color(0.56f, 0.40f, 0.86f, 1f)
            }
        };

        // Singleton instance for clean static helpers
        private static OrindianCastleGrid _instance;

        /// <summary>
        /// Release (Alpha) gate: keeps the Orindian Ruins 3x3 drafting loop out of scope by
        /// mounting a custom "Work in Progress" timber board-up on the B2 Main Castle Doors and
        /// disabling door interaction/drafting, while preserving the Cliff Elevator descent,
        /// cavern approach, and return elevator. Debug builds retain full Orindian Draft behavior.
        /// </summary>
#if RELEASE
        public static bool IsAlphaDraftLocked => true;
#else
        private static bool _debugForceAlphaWipBoardUp;
        public static bool IsAlphaDraftLocked => _debugForceAlphaWipBoardUp;

        public static string DebugSetAlphaWipBoardUp(bool enabled)
        {
            _debugForceAlphaWipBoardUp = enabled;
            if (_instance != null)
            {
                _instance.SyncMainGateWipBoardUp();
                if (enabled)
                    _instance.CloseDraftModal();
            }
            return $"AlphaWipBoardUp={_debugForceAlphaWipBoardUp}, mainGatePresent={_instance != null && _instance._mainGateDoor != null}, boardUpSpawned={_instance != null && _instance._mainGateWipBoardUp != null}";
        }
#endif

        private const string DoorObjResource = "BluePrinceExpansion.Props.orindian_castle_door.obj";
        private const string ImpoundSealObjResource = "BluePrinceExpansion.Props.orindian_impound_seal.obj";
        private const string CavernApproachObjResource = "BluePrinceExpansion.Props.orindian_cavern_approach.obj";
        private const string WipBoardUpObjResource = "BluePrinceExpansion.Props.orindian_wip_boardup.obj";
        private const string WipBoardUpTexResource = "BluePrinceExpansion.Props.orindian_wip_boardup_tex.png";
        private const float WipBoardUpOutlineThickness = 0.0065f;

        private static Mesh _wipBoardUpMesh;
        private static Mesh _wipBoardUpHullMesh;
        private static List<string> _wipBoardUpGroups;
        private static Texture2D _wipBoardUpTex;
        private static Material[] _wipBoardUpMats;
        private static bool _wipBoardUpUsesBequest;

        private sealed class RetractingDoorAnim
        {
            public GameObject DoorGo;
            public Vector3 StartPos;
            public float Elapsed;
            public float Duration;
        }
        private readonly List<RetractingDoorAnim> _retractingDoors = new List<RetractingDoorAnim>(4);
        private const string VanillaCliffElevatorRelPath = "SOUTH SECTOR/_CLIFF AREA/_CLIFF TO CULL/_GAMEPLAY/to bake POST elevator/Cliff Elevator/Actual Elevator (to CULL)/Cliff Elevator";
        private const string VanillaUnderpassCastleRelPath = "WATCH TOWERS/_CULLABLE Watch Tower/Watch Towers/CASTLE CLOAK COURT - DESTROYED";

        private enum PreloadPhase
        {
            None,
            CreateRoots,
            BuildCollidersAndLights,
            CloneCliffElevator,
            CloneCastleRuins,
            SpawnMainGate,
            UploadCavernMesh,
            ReattachCavernMesh,
            Ready
        }

        private static readonly Dictionary<string, UploadedMeshData> _propMeshCache = new Dictionary<string, UploadedMeshData>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Material> _propMatCache = new Dictionary<string, Material>(StringComparer.Ordinal);

        private static readonly Dictionary<string, Color> PropPalette = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase)
        {
            { "basalt_dark",            new Color(0.08f, 0.09f, 0.12f, 1f) },
            { "basalt_mid",             new Color(0.15f, 0.17f, 0.22f, 1f) },
            { "basalt_trim",            new Color(0.24f, 0.26f, 0.34f, 1f) },
            { "door_wood",              new Color(0.15f, 0.11f, 0.12f, 1f) },
            { "iron_dark",              new Color(0.036f, 0.042f, 0.052f, 1f) },
            { "brass_gold",             new Color(0.80f, 0.63f, 0.32f, 1f) },
            { "violet_glow",            new Color(0.06f, 0.065f, 0.085f, 1f) },
            { "lantern_glow",           new Color(0.62f, 0.80f, 0.96f, 1f) },
            { "lantern_gate_glow",      new Color(0.92f, 0.80f, 0.60f, 1f) },
            { "floor_stone",            new Color(0.12f, 0.13f, 0.17f, 1f) },
            { "cage_wood",              new Color(0.20f, 0.14f, 0.10f, 1f) },
            { "cavern_void",            new Color(0.010f, 0.013f, 0.020f, 1f) },
            { "cavern_dark",            new Color(0.022f, 0.028f, 0.042f, 1f) },
            { "rock_slate",             new Color(0.046f, 0.056f, 0.080f, 1f) },
            { "blackwater_sea",         new Color(0.018f, 0.036f, 0.064f, 1f) },
            { "rock_highlight",         new Color(0.10f, 0.12f, 0.16f, 1f) },
            { "path_stone",             new Color(0.095f, 0.110f, 0.145f, 1f) },
            { "ruin_masonry",           new Color(0.142f, 0.162f, 0.210f, 1f) },
            { "ruin_masonry_dark",      new Color(0.088f, 0.102f, 0.136f, 1f) },
            { "ruin_masonry_weathered", new Color(0.116f, 0.134f, 0.175f, 1f) },
            { "ruin_trim",              new Color(0.195f, 0.218f, 0.278f, 1f) },
            { "scaffold_wood",          new Color(0.125f, 0.088f, 0.064f, 1f) },
        };

        private GameObject _castleRoot;
        private Transform _castleDoorsRoot;
        private GameObject _approachRoot;
        private GameObject _castleVistaRoot;
        private GameObject _mainGateDoor;
        private GameObject _mainGateImpoundBand;
        private GameObject _mainGateWipBoardUp;
        private GameObject _b2CavernStreamRoot;
        private bool _vestibuleImpoundedToday;
        private MeshFilter _cavernMainFilter;
        private MeshFilter _cavernHullFilter;
        private GameObject _clonedElevatorCab;
        private Vector3 _clonedElevatorRestLocalPos;
        private Transform _clonedDoor1;
        private Transform _clonedDoor2;
        private Quaternion _clonedDoor1OpenLocalRot;
        private Quaternion _clonedDoor1ClosedLocalRot;
        private Quaternion _clonedDoor2OpenLocalRot;
        private Quaternion _clonedDoor2ClosedLocalRot;
        private readonly TileInstance[,] _tiles = new TileInstance[GridCols, GridRows];
        private readonly HashSet<string> _draftedUniqueIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Throttled interaction raycast cache (~16 Hz idle; immediate on click/key)
        private float _nextInteractRaycastTime;
        private InteractHitKind _cachedHitKind;
        private int _cachedHitCol = -1;
        private int _cachedHitRow = -1;
        private int _cachedHitDir = -1;

        // Staged async preload state (zero overhead outside B2; builds off-thread during Cliff Elevator descent)
        private PreloadPhase _preloadPhase = PreloadPhase.None;
        private Task<RawMeshPayload> _cavernParseTask;
        private Transform _preloadCabSource;
        private float _preloadReadyAt;
        private bool _wasPlayerInOrindianCastle;

        // ~3s B2 Ascent cinematic state (back to Chess puzzle level + native disable & heavy mesh release)
        private bool _ascentActive;
        private float _ascentElapsed;
        private bool _ascentWarped;
        private float _ascentPlayerStartY;
        private Vector3 _ascentCabStartLocalPos;
        private Vector3 _ascentCabCenterXZ;
        private CharacterController _ascentCc;
        private FirstPersonController _ascentFpc;
        private float _ascentSavedGravity = 2f;
        private bool _ascentHasSavedGravity;

        private const string ElevatorAscentCueName = "OrindianElevatorAscent";

        // Genuine base-game elevator ascent sequence (~2.65s): bronze cab gate shut -> winch hoist -> arrival settle
        private static readonly World.LayeredSfxLayer[] ElevatorAscentLayers =
        {
            new World.LayeredSfxLayer("Metal Door Close",           0.00f, 0.58f, 0.10f, 0.50f, 0.02f, 0.16f, 1.06f, 1.02f),
            new World.LayeredSfxLayer("Mecha Boil Elevator",        0.28f, 2.30f, 0.15f, 0.62f, 0.18f, 0.30f, 0.90f, 1.04f),
            new World.LayeredSfxLayer("Foundation Elevator UpDown", 0.32f, 2.25f, 0.05f, 0.42f, 0.20f, 0.30f, 1.00f, 1.08f),
            new World.LayeredSfxLayer("West Gate Closed",           2.08f, 2.65f, 0.00f, 0.46f, 0.02f, 0.24f, 0.88f, 0.86f),
        };

        // Fast Minecart Pass travel transition to B2 (fades black while staged preload finishes)
        private bool _minecartTravelActive;
        private float _minecartTravelElapsed;
        private bool _minecartTravelWarped;
        private Vector3 _minecartTravelReturnPos;

        private Vector3 _savedReturnPos = new Vector3(35.0f, 1.15f, 12.2f);
        private bool _hasSavedReturnPos;

        // Nearby interaction state
        private bool _nearReturnArch;
        private int _nearDoorFromCol = -1;
        private int _nearDoorFromRow = -1;
        private int _nearDoorDir = -1;
        private TileInstance _nearPlaqueTile;
        private float _nextProximitySweep;

        // Active 3-choice Draft Table state (cloned native `/__SYSTEM/THE DRAFT` desk + fallback)
#if INCLUDE_WIP_B2
        private readonly OrindianDraftTableUi _draftTableUi = new OrindianDraftTableUi();
#endif

        public static bool IsOrindianRoomUnlocked(string roomId)
        {
            var list = ExpansionSaveState.Current.UnlockedOrindianRooms;
            if (list == null || string.IsNullOrEmpty(roomId)) return false;
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], roomId, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public static bool UnlockOrindianRoom(string roomId)
        {
            if (string.IsNullOrEmpty(roomId)) return false;
            if (ExpansionSaveState.Current.UnlockedOrindianRooms == null)
                ExpansionSaveState.Current.UnlockedOrindianRooms = new List<string>();
            if (IsOrindianRoomUnlocked(roomId)) return false;

            ExpansionSaveState.Current.UnlockedOrindianRooms.Add(roomId);
            ExpansionSaveState.Save();
            return true;
        }

        private static void PlayBlockedDoorThudSfx()
        {
#if INCLUDE_WIP_B2
            Rooms.OrindianVestibuleLogic.PlayBlockedRoofThudSfx();
#else
            var cam = BluePrinceFramework.Scene.GameSceneCache.GetPlayerCamera();
            Vector3 pos = cam != null ? cam.transform.position : Vector3.zero;
            World.ExpansionAudioService.PlayOneShot3D("TEMPsfx_doorlocked", pos, 0.62f, 0.86f, maxDist: 16f, bus: World.MixerBus.Gameplay);
#endif
        }
        private bool _draftModalOpen;
        private int _draftFromCol;
        private int _draftFromRow;
        private int _draftDir;
        private int _draftTargetCol;
        private int _draftTargetRow;
        private readonly List<OrindianRoomDef> _draftChoices = new List<OrindianRoomDef>();

        // Active Lore Plaque Modal state
        private bool _plaqueModalOpen;

        // Reflection cache for internal BluePrinceRooms.RoomRegistry.ByEngine(string)
        private static bool _roomRegistryLookedUp;
        private static MethodInfo _byEngineMethod;

        // Cached procedural materials (all HideFlags.DontUnloadUnusedAsset)
        private Material _floorMat;
        private Material _inlayMat;
        private Material _wallMat;
        private Material _pillarMat;
        private Material _ceilingMat;
        private Material _doorBarrierMat;
        private Material _doorSeamMat;
        private Material _returnArchMat;
        private Material _plaqueMat;
        private Material _propDarkMat;
        private Material _propAccentMat;

        private sealed class OrindianRuinsZone : IWorldZone
        {
            private readonly OrindianCastleGrid _owner;

            public OrindianRuinsZone(OrindianCastleGrid owner) => _owner = owner;

            public string Id => WorldZoneIds.OrindianRuins;
            public bool IsBaseZone => false;
            public bool IsTransitionSuppressed => _owner._ascentActive;

            public bool ContainsPosition(Vector3 worldPos) => IsPositionInsideOrindianBounds(worldPos);
            public void OnEnterZone(WorldZoneTransitionContext ctx) => _owner.OnEnterOrindianZone(ctx);
            public void OnExitZone(WorldZoneTransitionContext ctx) => _owner.OnExitOrindianZone(ctx);
            public void OnResetForNewDay() { }
        }

        private static bool IsPositionInsideOrindianBounds(Vector3 p)
        {
            float minX = Origin.x - 24f;
            float maxX = Origin.x + (GridCols - 1) * TileSize + 24f;
            float minZ = Origin.z - 90f;
            float maxZ = Origin.z + (GridRows - 1) * TileSize + 6f;
            return p.y >= Origin.y - 4f && p.y <= Origin.y + 8f &&
                   p.x >= minX && p.x <= maxX &&
                   p.z >= minZ && p.z <= maxZ;
        }

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            try
            {
                _instance = this;
                WorldZoneService.RegisterZone(new OrindianRuinsZone(this));
                ExpansionRegistry.MoraJaiHouseTriggered += OnMoraJaiHouseTriggered;
#if DEBUG
                DebugTools.DebugInspectorRegistry.RegisterProvider(DebugTools.DebugInspectCategory.Documents, list =>
                {
                    var defs = new List<OrindianRoomDef>(DraftPoolDefs.Length + 2) { VestibuleDef, SolitaryConfinementDef };
                    for (int i = 0; i < DraftPoolDefs.Length; i++) defs.Add(DraftPoolDefs[i]);
                    for (int i = 0; i < defs.Count; i++)
                    {
                        var def = defs[i];
                        if (def == null || string.IsNullOrWhiteSpace(def.PlaqueBody)) continue;
                        var captured = def;
                        string docName = "CotR_OrindiaPlaque_" + (captured.Id ?? "inscription");
                        list.Add(new DebugTools.DebugInspectEntry
                        {
                            Category = DebugTools.DebugInspectCategory.Documents,
                            ViewerKind = DebugTools.DebugViewerKind.Document,
                            Label = "[Plaque] " + (captured.PlaqueTitle ?? captured.Id),
                            File = "OrindianCastleGrid.cs",
                            Method = $"OpenPlaqueModal({captured.Id})",
                            DedupeKey = docName,
                            Open = () => { OpenPlaqueModal(captured); return World.NativeDocumentHelper.IsDocumentOpen(); }
                        });
                    }
                }, order: 300, providerKey: "OrindianCastleGrid.Plaques");
#endif
                ExpansionCore.DebugInfo("[OrindianCastleGrid] Initialized.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[OrindianCastleGrid] Initialize failed: {ex}");
            }
        }

        private void OnMoraJaiHouseTriggered(MoraJaiColor color)
        {
            if (color == MoraJaiColor.Pink && _b2CavernStreamRoot != null)
                _b2CavernStreamRoot.SetActive(false);
        }

        public void OnNewDay(int dayNumber)
        {
            try
            {
                CloseDraftModal();
#if INCLUDE_WIP_B2
                _draftTableUi.DestroyRigForNewDay();
#endif
                ClosePlaqueModal();
                AbortAscentCinematic();
                AbortMinecartTravel();
                NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                B2WorldIsolator.ResetForNewDay();
                CancelAndClearPreload();
                DestroyCastleHierarchy();

                IsPlayerInOrindianCastle = false;
                _wasPlayerInOrindianCastle = false;
                IsPlayerInEffigyChamber = false;
                CurrentOrindianTile = new Vector2Int(1, 0);
                CurrentOrindianRoomName = "";
                EffigyChamberRoot = null;
                EffigyAltarPosition = Vector3.zero;
                _nearReturnArch = false;
                _nearDoorFromCol = -1;
                _nearDoorFromRow = -1;
                _nearDoorDir = -1;
                _nearPlaqueTile = null;
                _hasSavedReturnPos = false;
                _vestibuleImpoundedToday = false;
                _mainGateImpoundBand = null;
                _mainGateWipBoardUp = null;
                _b2CavernStreamRoot = null;
                _nextProximitySweep = 0f;

                // Native lazy-load pattern: do NOT build B2 at day start!
                // B2 only begins preloading during the Cliff Elevator descent (or Minecart Pass travel).
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[OrindianCastleGrid] OnNewDay error: {ex}");
            }
        }

        public void OnUpdate()
        {
            try
            {
                if (GridManager.Instance == null)
                {
                    AbortAscentCinematic();
                    AbortMinecartTravel();
                    CancelAndClearPreload();
                    B2WorldIsolator.ResetForNewDay();
                    NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
#if INCLUDE_WIP_B2
                    _draftTableUi.ForceClose();
#endif
                    if (_draftModalOpen) CloseDraftModal();
                    if (_plaqueModalOpen) ClosePlaqueModal();
                    return;
                }

                if (_ascentActive)
                {
                    TickAscentCinematic();
                    return;
                }

                if (_minecartTravelActive)
                {
                    TickMinecartTravelToB2();
                    return;
                }

                // Advance time-sliced staged preload while descending the Cliff Elevator (<= 1 step/frame)
                if (_preloadPhase != PreloadPhase.None && _preloadPhase != PreloadPhase.Ready)
                {
                    TickStagedPreload();
                }
                else if (_preloadPhase == PreloadPhase.Ready && !IsPlayerInOrindianCastle && _preloadReadyAt > 0f &&
                         Time.unscaledTime - _preloadReadyAt > 30.0f)
                {
                    // Watchdog: player aborted ride / never entered B2 -> release cavern meshes & stay dormant
                    DeactivateAndReleaseCavernMeshes();
                }

                // Advance any smoothly descending Orindian Castle stone-and-iron doors
                if (_retractingDoors.Count > 0)
                {
                    float rdt = Mathf.Min(Time.deltaTime, 0.05f);
                    for (int i = _retractingDoors.Count - 1; i >= 0; i--)
                    {
                        var anim = _retractingDoors[i];
                        if (anim == null || anim.DoorGo == null)
                        {
                            _retractingDoors.RemoveAt(i);
                            continue;
                        }
                        anim.Elapsed += rdt;
                        float t = Mathf.Clamp01(anim.Elapsed / anim.Duration);
                        float ease = t * t * (3f - 2f * t);
                        anim.DoorGo.transform.position = anim.StartPos + new Vector3(0f, -3.45f * ease, 0f);
                        if (t >= 1f)
                        {
                            Object.Destroy(anim.DoorGo);
                            _retractingDoors.RemoveAt(i);
                        }
                    }
                }

                // Zero steady-state work outside B2 when B2 is unloaded/dormant
                if (!IsPlayerInOrindianCastle && !_wasPlayerInOrindianCastle && (_castleRoot == null || !_castleRoot.activeSelf))
                {
                    return;
                }

                if (Time.unscaledTime >= _nextProximitySweep)
                {
                    _nextProximitySweep = Time.unscaledTime + 0.25f;
                    UpdatePlayerCastleTracking();
                }

#if INCLUDE_WIP_B2
                // Cloned native Blue Prince Drafting Table UI (takes priority over world raycasts while open)
                if (_draftTableUi.IsOpen)
                {
                    NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                    _draftTableUi.OnUpdate();
                    return;
                }
#endif

                // Keyboard [1]-[3] shortcuts while fallback Blueprint Draft spread is open
                if (_draftModalOpen)
                {
                    NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                    if (!NativeBlueprintUi.HasActiveModal)
                    {
                        _draftModalOpen = false;
                    }
                    else
                    {
                        if (Input.GetKeyDown(KeyCode.Alpha1) && _draftChoices.Count >= 1) { CommitDraftChoice(0); return; }
                        if (Input.GetKeyDown(KeyCode.Alpha2) && _draftChoices.Count >= 2) { CommitDraftChoice(1); return; }
                        if (Input.GetKeyDown(KeyCode.Alpha3) && _draftChoices.Count >= 3) { CommitDraftChoice(2); return; }
                        return;
                    }
                }

                if (_plaqueModalOpen)
                {
                    NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                    if (!NativeBlueprintUi.HasActiveModal)
                    {
                        _plaqueModalOpen = false;
                    }
                    else
                    {
                        return;
                    }
                }

                if (!IsPlayerInOrindianCastle || NativeBlueprintUi.HasActiveModal || SigilUiController.IsBlueprintMenuOpen() || World.NativeDocumentHelper.IsDocumentOpen())
                {
#if INCLUDE_WIP_B2
                    bool showTabB2Map = IsPlayerInOrindianCastle &&
                                        !IsAlphaDraftLocked &&
                                        !_draftModalOpen &&
                                        !NativeBlueprintUi.HasActiveModal &&
                                        !World.NativeDocumentHelper.IsDocumentOpen() &&
                                        SigilUiController.IsBlueprintMenuOpen();
                    _draftTableUi.SetStandaloneBlueprintTabMap(showTabB2Map, showTabB2Map ? BuildPlacedTileSnapshot() : null, CurrentOrindianTile);
#endif
                    NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                    return;
                }
#if INCLUDE_WIP_B2
                _draftTableUi.SetStandaloneBlueprintTabMap(false, null, CurrentOrindianTile);
#endif

                // Native world hover hand cursor when aiming at undrafted Blackprint doorways, Return arch, or chamber plaques
                bool worldInteractDown = BluePrinceFramework.Interaction.ExpansionInputService.IsWorldInteractDown();
                bool wantsImmediateHit = Input.GetMouseButtonDown(0) || Input.GetKeyDown(KeyCode.E) || worldInteractDown ||
                                         Input.GetKeyDown(KeyCode.R) || Input.GetKeyDown(KeyCode.Q);
                if (wantsImmediateHit || Time.unscaledTime >= _nextInteractRaycastTime)
                {
                    _nextInteractRaycastTime = Time.unscaledTime + 0.06f;
                    _cachedHitKind = RaycastCastleInteractable(out _cachedHitCol, out _cachedHitRow, out _cachedHitDir);
                }
                InteractHitKind hitKind = _cachedHitKind;
                int hitCol = _cachedHitCol;
                int hitRow = _cachedHitRow;
                int hitDir = _cachedHitDir;
                NativeBlueprintUi.SetWorldHoverCursor(
                    HoverCursorKey,
                    hitKind != InteractHitKind.None,
                    hitKind == InteractHitKind.Plaque
                        ? BluePrinceFramework.UI.CursorArbitrator.CursorInspectEye
                        : BluePrinceFramework.UI.CursorArbitrator.CursorWorldHand);

                // Left-click or controller Interact crosshair interaction on doorways, return arch, or room lore plaques
                if ((Input.GetMouseButtonDown(0) || worldInteractDown) && hitKind != InteractHitKind.None)
                {
                    NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                    if (hitKind == InteractHitKind.ReturnArch)
                    {
                        ReturnToManorInternal();
                        return;
                    }
                    if (hitKind == InteractHitKind.Door)
                    {
                        OpenDraftForDoor(hitCol, hitRow, hitDir);
                        return;
                    }
                    if (hitKind == InteractHitKind.Plaque && InBounds(hitCol, hitRow) && _tiles[hitCol, hitRow] != null)
                    {
                        OpenPlaqueModal(_tiles[hitCol, hitRow].Def);
                        return;
                    }
                }

                // Silent keyboard/controller proximity fallback inside Orindian Castle
                if (Input.GetKeyDown(KeyCode.E) || worldInteractDown)
                {
                    if (hitKind == InteractHitKind.Door)
                    {
                        NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                        OpenDraftForDoor(hitCol, hitRow, hitDir);
                        return;
                    }
                    if (_nearDoorFromCol >= 0)
                    {
                        NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                        OpenDraftForDoor(_nearDoorFromCol, _nearDoorFromRow, _nearDoorDir);
                        return;
                    }
                }

                if ((_nearReturnArch || hitKind == InteractHitKind.ReturnArch) && Input.GetKeyDown(KeyCode.R))
                {
                    NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                    ReturnToManorInternal();
                    return;
                }

                if (Input.GetKeyDown(KeyCode.Q))
                {
                    if (hitKind == InteractHitKind.Plaque && InBounds(hitCol, hitRow) && _tiles[hitCol, hitRow] != null)
                    {
                        NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                        OpenPlaqueModal(_tiles[hitCol, hitRow].Def);
                        return;
                    }
                    if (_nearPlaqueTile != null)
                    {
                        NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                        OpenPlaqueModal(_nearPlaqueTile.Def);
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[OrindianCastleGrid] OnUpdate error: {ex}");
            }
        }


        // --------------------------------------------------------------------
        // Public Static Entry / Exit, Staged Preload & Coordinate API
        // --------------------------------------------------------------------
        public static Vector3 TileWorldCenter(int col, int row)
        {
            return Origin + new Vector3(col * TileSize, 0f, row * TileSize);
        }

        public static bool IsPreloadComplete => _instance != null && _instance._preloadPhase == PreloadPhase.Ready;

        public static void BeginStagedPreload(Transform cliffElevatorCabSource = null)
        {
            _instance?.BeginStagedPreloadInternal(cliffElevatorCabSource);
        }

        public static void PumpPreloadStep()
        {
            _instance?.TickStagedPreload();
        }

        public static void EnsureStationAndVestibuleReady()
        {
            _instance?.FinishStagedPreloadSynchronously();
        }

        public static void EnterOrindianCastle(Vector3 returnSurfacePos, bool keepFrozenUntilFade = false)
        {
            if (_instance == null) return;
            _instance.EnterOrindianCastleInternal(returnSurfacePos, keepFrozenUntilFade);
        }

#if DEBUG
        public static void DebugWarpToCastleGate()
        {
            if (_instance == null) return;
            var player = FindPlayer();
            Vector3 returnPos = (player != null && !IsPlayerInOrindianCastle)
                ? player.transform.position
                : _instance._savedReturnPos;
            _instance.EnterOrindianCastleInternal(returnPos, keepFrozenUntilFade: false, viaRailExpress: false, atCastleGate: true);
        }
#endif

        public static void RequestTravelToB2(Vector3 returnSurfacePos)
        {
            _instance?.BeginMinecartTravelToB2(returnSurfacePos);
        }

        public static void EnterB2ImmediatelyUnderBlackCurtain(Vector3 returnSurfacePos)
        {
            _instance?.EnterOrindianCastleInternal(returnSurfacePos, keepFrozenUntilFade: true, viaRailExpress: true);
        }

        /// <summary>
        /// Called when an external system (OrindaMinecartPass, Debug Menu teleport) warps the player
        /// straight out of B2 so vanilla Manor/Terrain isolation is immediately restored and B2 unloads.
        /// </summary>
        public static void NotifyExternalExit()
        {
            _instance?.HandleExternalExitInternal();
        }

        public static void RefreshDoorBulkheadsForTile(int col, int row)
        {
            _instance?.RefreshDoorBulkheadsForTileInternal(col, row);
        }

        private void MarkVestibuleImpoundedTodayInternal()
        {
            _vestibuleImpoundedToday = true;
            CloseDraftModal();
            EnsureMainGateImpoundBand();
            ExpansionCore.DebugInfo("[OrindianCastleGrid] Orindian Vestibule impounded via Fenn Aries Evidence Folder — B2 (1,0) Main Gate sealed for today.");
        }

        private void EnsureMainGateImpoundBand()
        {
            if (IsAlphaDraftLocked) return;
            if (!_vestibuleImpoundedToday || _mainGateDoor == null || _mainGateImpoundBand != null) return;
            var master = World.TravelMementoDisplay.FindNativeMaterial(null, "Bequest__MasterMaterial");
            var outline = World.TravelMementoDisplay.FindNativeMaterial(null, "Outline");
            _mainGateImpoundBand = World.TravelMementoDisplay.SpawnSculptedPropLocal(
                "CotR_MainGateImpoundBand",
                ImpoundSealObjResource,
                _mainGateDoor.transform,
                new Vector3(0f, 1.48f, -0.20f),
                Quaternion.identity,
                master,
                outline,
                outlineThickness: 0.0022f,
                colliderSize: Vector3.zero,
                colliderCenter: Vector3.zero);
        }

        private void SyncMainGateWipBoardUp()
        {
            if (!IsAlphaDraftLocked)
            {
                if (_mainGateWipBoardUp != null)
                {
                    Object.Destroy(_mainGateWipBoardUp);
                    _mainGateWipBoardUp = null;
                }
                return;
            }

            if (_mainGateDoor == null) return;
            if (_mainGateWipBoardUp != null)
            {
                if (!_mainGateWipBoardUp.activeSelf)
                    _mainGateWipBoardUp.SetActive(true);
                return;
            }

            EnsureWipBoardUpAssets();
            if (_wipBoardUpMesh == null || _wipBoardUpMats == null || _wipBoardUpMats.Length == 0)
                return;

            var boardRoot = new GameObject("CotR_MainGateWipBoardUp");
            boardRoot.transform.SetParent(_mainGateDoor.transform, false);
            boardRoot.transform.localPosition = Vector3.zero;
            boardRoot.transform.localRotation = Quaternion.identity;
            boardRoot.transform.localScale = Vector3.one;

            int lightLayer = LayerMask.NameToLayer("Light Layer 1");
            int noLightLayer = LayerMask.NameToLayer("NO LIGHT");

            var meshGo = new GameObject("Mesh");
            if (lightLayer >= 0) meshGo.layer = lightLayer;
            meshGo.transform.SetParent(boardRoot.transform, false);
            meshGo.AddComponent<MeshFilter>().sharedMesh = _wipBoardUpMesh;
            var mr = meshGo.AddComponent<MeshRenderer>();
            mr.sharedMaterials = _wipBoardUpMats;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = true;

            var outlineMat = FindNativeMaterial("Outline");
            if (_wipBoardUpHullMesh != null && outlineMat != null)
            {
                var hullGo = new GameObject("OUT_Mesh");
                if (noLightLayer >= 0) hullGo.layer = noLightLayer;
                hullGo.transform.SetParent(boardRoot.transform, false);
                hullGo.AddComponent<MeshFilter>().sharedMesh = _wipBoardUpHullMesh;
                var omr = hullGo.AddComponent<MeshRenderer>();
                omr.sharedMaterial = outlineMat;
                omr.shadowCastingMode = ShadowCastingMode.Off;
                omr.receiveShadows = false;
            }

            // Solid front bumper collider so player camera never clips into the protruding signboard
            var col = boardRoot.AddComponent<BoxCollider>();
            col.center = new Vector3(0f, 1.60f, -0.30f);
            col.size = new Vector3(2.86f, 2.20f, 0.18f);
            col.isTrigger = false;

            _mainGateWipBoardUp = boardRoot;
            ExpansionCore.DebugInfo("[OrindianCastleGrid] Mounted Alpha WIP board-up on B2 Orindian Castle Main Gate doors.");
        }

        private static void EnsureWipBoardUpAssets()
        {
            if (_wipBoardUpMesh == null)
            {
                try
                {
                    byte[] rawBytes = ReadEmbeddedResourceBytes(WipBoardUpObjResource);
                    if (rawBytes != null && rawBytes.Length > 0)
                    {
                        var raw = MeshAssetService.ParseObjPureBcl(rawBytes, new ObjParseOptions
                        {
                            Name = "CotR_OrindianWipBoardUp",
                            Axis = ObjAxisConvention.None,
                            DefaultMaterial = "mat_timber",
                            UseFileUvs = true,
                            PlanarUvScale = 0f,
                            PlanarUvOffset = 0f,
                            HullThickness = WipBoardUpOutlineThickness,
                            HullQuantScale = 2000f,
                            SkipOutlineGroup = g => string.Equals(g, "mat_placard", StringComparison.OrdinalIgnoreCase),
                            SkipEmptyGroups = false
                        });
                        var uploaded = MeshAssetService.UploadToUnity("CotR_OrindianWipBoardUp", raw);
                        if (uploaded != null && uploaded.MainMesh != null)
                        {
                            var vArr = uploaded.MainMesh.vertices;
                            var nArr = uploaded.MainMesh.normals;
                            var vertMats = new string[vArr.Length];
                            for (int s = 0; s < raw.SubTris.Length; s++)
                            {
                                string g = raw.Groups[s];
                                var tris = raw.SubTris[s];
                                for (int t = 0; t < tris.Length; t++) vertMats[tris[t]] = g;
                            }
                            uploaded.MainMesh.uv2 = ComputeWipBoardUpUv2(vArr, nArr, vertMats);
                            _wipBoardUpMesh = uploaded.MainMesh;
                            _wipBoardUpGroups = uploaded.Groups;
                            _wipBoardUpHullMesh = uploaded.HullMesh;
                        }
                    }
                    else
                    {
                        ExpansionCore.Log.Warning($"[OrindianCastleGrid] Missing WIP board-up OBJ '{WipBoardUpObjResource}'.");
                    }
                }
                catch (Exception ex)
                {
                    ExpansionCore.Log.Warning($"[OrindianCastleGrid] Failed loading WIP board-up OBJ: {ex.Message}");
                }
            }

            if (_wipBoardUpTex == null)
            {
                _wipBoardUpTex = EmbeddedAssetLoader.LoadTexture(
                    Assembly.GetExecutingAssembly(),
                    WipBoardUpTexResource,
                    mipChain: true,
                    filterMode: FilterMode.Bilinear,
                    wrapMode: TextureWrapMode.Clamp,
                    anisoLevel: 4);
            }

            if (_wipBoardUpMats != null && _wipBoardUpUsesBequest)
                return;

            var master = FindNativeMaterial("Bequest__MasterMaterial");
            if (_wipBoardUpMats != null && master == null)
                return;
            if (_wipBoardUpGroups == null || _wipBoardUpGroups.Count == 0)
                return;

            var mats = new Material[_wipBoardUpGroups.Count];
            for (int i = 0; i < _wipBoardUpGroups.Count; i++)
            {
                string g = _wipBoardUpGroups[i];
                if (master != null)
                {
                    var m = new Material(master)
                    {
                        name = "CotR_OrindianWipBoardUp_" + g,
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                    if (_wipBoardUpTex != null && m.HasProperty("_ColorTex"))
                        m.SetTexture("_ColorTex", _wipBoardUpTex);
                    if (m.HasProperty("_Color"))
                        m.SetColor("_Color", new Color(0.96f, 0.96f, 0.96f, 1f));

                    // Lift toon shadow floor so the notice board remains crisp and legible under dim cavern lantern light
                    float dirt = 0.20f;
                    float hashes = 0.24f;
                    float spec = 0.005f;
                    Color rampShadow = new Color(0.50f, 0.50f, 0.54f, 1f);

                    if (string.Equals(g, "mat_placard", StringComparison.OrdinalIgnoreCase))
                    {
                        dirt = 0.08f;
                        hashes = 0.10f;
                        spec = 0.005f;
                        rampShadow = new Color(0.68f, 0.67f, 0.70f, 1f);
                    }
                    else if (string.Equals(g, "mat_brass", StringComparison.OrdinalIgnoreCase))
                    {
                        dirt = 0.14f;
                        hashes = 0.16f;
                        spec = 0.065f;
                        rampShadow = new Color(0.56f, 0.54f, 0.52f, 1f);
                    }
                    else if (string.Equals(g, "mat_iron", StringComparison.OrdinalIgnoreCase))
                    {
                        dirt = 0.28f;
                        hashes = 0.34f;
                        spec = 0.025f;
                        rampShadow = new Color(0.46f, 0.47f, 0.52f, 1f);
                    }

                    if (m.HasProperty("_RampColor1")) m.SetColor("_RampColor1", rampShadow);
                    if (m.HasProperty("_OpacityDirt")) m.SetFloat("_OpacityDirt", dirt);
                    if (m.HasProperty("_OpacityHashes")) m.SetFloat("_OpacityHashes", hashes);
                    if (m.HasProperty("_SpecularOpacity")) m.SetFloat("_SpecularOpacity", spec);
                    mats[i] = m;
                }
                else
                {
                    Shader fallbackShader = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Texture");
                    mats[i] = new Material(fallbackShader)
                    {
                        name = "CotR_OrindianWipBoardUp_Fallback_" + g,
                        mainTexture = _wipBoardUpTex,
                        color = new Color(0.88f, 0.87f, 0.85f, 1f),
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                }
            }

            _wipBoardUpMats = mats;
            _wipBoardUpUsesBequest = master != null;
        }

        private static Vector2[] ComputeWipBoardUpUv2(Vector3[] verts, Vector3[] normals, string[] vertMats)
        {
            Rect plainUv2 = Rect.MinMaxRect(0.35f, 0.27f, 0.48f, 0.48f);
            Rect woodUv2  = Rect.MinMaxRect(0.52f, 0.27f, 0.73f, 0.48f);
            Rect roughUv2 = Rect.MinMaxRect(0.77f, 0.27f, 0.98f, 0.48f);

            var uv2 = new Vector2[verts.Length];
            for (int i = 0; i < verts.Length; i++)
            {
                string mat = vertMats[i] ?? "mat_timber";
                Rect r = plainUv2;
                if (string.Equals(mat, "mat_timber", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(mat, "mat_oak", StringComparison.OrdinalIgnoreCase))
                    r = woodUv2;
                else if (string.Equals(mat, "mat_iron", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(mat, "mat_brass", StringComparison.OrdinalIgnoreCase))
                    r = roughUv2;

                Vector3 p = verts[i];
                Vector3 n = normals[i];
                float ax = Mathf.Abs(n.x), ay = Mathf.Abs(n.y), az = Mathf.Abs(n.z);
                Vector2 box = ay >= ax && ay >= az ? new Vector2(p.x, p.z)
                            : ax >= az ? new Vector2(p.z, p.y)
                            : new Vector2(p.x, p.y);

                float tx = Mathf.Repeat(box.x * 0.55f, 1.0f);
                float ty = Mathf.Repeat(box.y * 0.55f, 1.0f);
                const float pad = 0.015f;
                uv2[i] = new Vector2(
                    Mathf.Lerp(r.xMin + pad, r.xMax - pad, tx),
                    Mathf.Lerp(r.yMin + pad, r.yMax - pad, ty));
            }
            return uv2;
        }

        private void RefreshDoorBulkheadsForTileInternal(int col, int row)
        {
            if (!InBounds(col, row)) return;
            var tile = _tiles[col, row];
            if (tile == null) return;

            bool unboltedAny = false;
            for (int d = 0; d < 4; d++)
            {
                var barrier = tile.DoorBarriers[d];
                if (barrier == null) continue;
                int nc = col + DirDx(d);
                int nr = row + DirDz(d);
                if (!InBounds(nc, nr) || _tiles[nc, nr] != null) continue;

                bool hasEligible = HasEligibleDraftChoices(nc, nr);
                var seal = barrier.transform.Find("CotR_UnexcavatedSeal");
                if (hasEligible && seal != null)
                {
                    Object.Destroy(seal.gameObject);
                    unboltedAny = true;
                }
                else if (!hasEligible && seal == null)
                {
                    AttachUnexcavatedBulkheadSeal(barrier.transform);
                }
            }

            if (unboltedAny)
            {
                PlayBlockedDoorThudSfx();
                ExpansionCore.DebugInfo($"[OrindianCastleGrid] Unbolted newly draftable B2 Castle Door(s) on tile ({col},{row}) live!");
            }
        }

        // --------------------------------------------------------------------
        // Staged Async Preloading (Off-Thread 4MB OBJ Parse + Time-Sliced Setup)
        // --------------------------------------------------------------------
        private void BeginStagedPreloadInternal(Transform cliffElevatorCabSource)
        {
            if (cliffElevatorCabSource != null)
                _preloadCabSource = cliffElevatorCabSource;

            if (_preloadPhase == PreloadPhase.Ready)
            {
                _preloadReadyAt = Time.unscaledTime;
                return;
            }
            if (_preloadPhase != PreloadPhase.None)
                return;

            StartCavernParseTaskIfNeeded();
            World.TravelMementoDisplay.PreloadSculptedPropAsync(DoorObjResource, 0.008f);
            World.TravelMementoDisplay.PreloadSculptedPropAsync(ImpoundSealObjResource, 0.0022f);
            _preloadPhase = (_castleRoot == null) ? PreloadPhase.CreateRoots : PreloadPhase.ReattachCavernMesh;
            _preloadReadyAt = 0f;
            ExpansionCore.DebugInfo($"[OrindianCastleGrid] Started staged B2 preload (phase={_preloadPhase}, dormantReentry={_castleRoot != null}).");
        }

        private void StartCavernParseTaskIfNeeded()
        {
            if (_propMeshCache.TryGetValue(CavernApproachObjResource, out var cached) &&
                cached != null && cached.MainMesh != null)
            {
                _cavernParseTask = null;
                return;
            }
            if (_cavernParseTask != null) return;

            byte[] rawBytes = ReadEmbeddedResourceBytes(CavernApproachObjResource);
            if (rawBytes == null || rawBytes.Length == 0)
            {
                ExpansionCore.Log.Warning($"[OrindianCastleGrid] Missing embedded OBJ '{CavernApproachObjResource}'.");
                return;
            }

            _cavernParseTask = Task.Run(() => ParseObjAndHullOffThread(rawBytes, 0.016f));
        }

        private void TickStagedPreload()
        {
            switch (_preloadPhase)
            {
                case PreloadPhase.CreateRoots:
                    CreateCastleRootsInactive();
                    _preloadPhase = PreloadPhase.BuildCollidersAndLights;
                    break;

                case PreloadPhase.BuildCollidersAndLights:
                    BuildApproachCollidersAndLights();
                    _preloadPhase = PreloadPhase.CloneCliffElevator;
                    break;

                case PreloadPhase.CloneCliffElevator:
                    SpawnClonedCliffElevator(CavernTrailStart + new Vector3(0f, 0f, -0.8f));
                    _preloadPhase = PreloadPhase.CloneCastleRuins;
                    break;

                case PreloadPhase.CloneCastleRuins:
                    SpawnClonedUnderpassCastleRuins();
                    _preloadPhase = PreloadPhase.SpawnMainGate;
                    break;

                case PreloadPhase.SpawnMainGate:
                    if (_tiles[1, 0] == null && _mainGateDoor == null)
                        _mainGateDoor = CreateDoorBarrier(1, -1, DirNorth, RuinsApproachCenter);
                    SyncMainGateWipBoardUp();
                    _preloadPhase = PreloadPhase.UploadCavernMesh;
                    break;

                case PreloadPhase.UploadCavernMesh:
                    if (_cavernParseTask != null && !_cavernParseTask.IsCompleted)
                        return; // Wait asynchronously without stalling the main thread!
                    FinishCavernMeshUploadAndSpawn();
                    _preloadPhase = PreloadPhase.Ready;
                    _preloadReadyAt = Time.unscaledTime;
                    ExpansionCore.DebugInfo($"[OrindianCastleGrid] Staged B2 preload complete (inactive, ready for curtain swap).");
                    break;

                case PreloadPhase.ReattachCavernMesh:
                    if (_cavernParseTask != null && !_cavernParseTask.IsCompleted)
                        return;
                    ReattachCavernMeshOnDormantRoot();
                    ResetClonedElevatorToOpenRest();
                    _preloadPhase = PreloadPhase.Ready;
                    _preloadReadyAt = Time.unscaledTime;
                    ExpansionCore.DebugInfo("[OrindianCastleGrid] Same-day B2 cavern mesh re-attached (ready for curtain swap).");
                    break;
            }
        }

        private void FinishStagedPreloadSynchronously()
        {
            if (_preloadPhase == PreloadPhase.None)
                BeginStagedPreloadInternal(null);

            int guard = 0;
            while (_preloadPhase != PreloadPhase.Ready && _preloadPhase != PreloadPhase.None && guard++ < 16)
            {
                if ((_preloadPhase == PreloadPhase.UploadCavernMesh || _preloadPhase == PreloadPhase.ReattachCavernMesh) &&
                    _cavernParseTask != null && !_cavernParseTask.IsCompleted)
                {
                    _cavernParseTask.Wait();
                }
                TickStagedPreload();
            }
        }

        private void CancelAndClearPreload()
        {
            _preloadPhase = PreloadPhase.None;
            _cavernParseTask = null;
            _preloadCabSource = null;
            _preloadReadyAt = 0f;
        }

        private void CreateCastleRootsInactive()
        {
            if (_castleRoot == null)
            {
                _castleRoot = new GameObject("OrindianCastleOrigin");
                _castleRoot.transform.position = Origin;
                // Keep entire B2 hierarchy INACTIVE during preload (0 renderers, 0 lights, 0 colliders!)
                _castleRoot.SetActive(false);

                // Unrotated world-space holder for all sculpted Orindian Castle Doors (zero tile-yaw mismatch!)
                var doorsGo = new GameObject("CotR_OrindianCastleDoors");
                doorsGo.transform.SetParent(_castleRoot.transform, false);
                doorsGo.transform.localPosition = Vector3.zero;
                doorsGo.transform.localRotation = Quaternion.identity;
                _castleDoorsRoot = doorsGo.transform;

                // Solid bedrock catch-floor ONLY beneath the 3x3 Castle interior (Z >= Origin.z - 5.5, North of Gatehouse)
                // so the player can NEVER fall into `/MESH SAFETY NET` inside drafted rooms, while NEVER creating an
                // invisible air-floor out over the 78m Blackwater viaduct chasm!
                var bedrock = new GameObject("CotR_OrindianBedrockFloor");
                bedrock.transform.SetParent(_castleRoot.transform, false);
                bedrock.transform.localPosition = new Vector3(TileSize, -0.50f, 10.0f);
                var bedBox = bedrock.AddComponent<BoxCollider>();
                bedBox.size = new Vector3(GridCols * TileSize + 12f, 0.80f, GridRows * TileSize + 12f);

                // Dedicated anchors on the Ruins Approach causeway
                var stationAnchorCotR = new GameObject("CotR_OrindianStation");
                stationAnchorCotR.transform.SetParent(_castleRoot.transform, false);
                stationAnchorCotR.transform.position = OrindianStationPosition;

                var stationAnchorMinecart = new GameObject("Orindian Station");
                stationAnchorMinecart.transform.SetParent(_castleRoot.transform, false);
                stationAnchorMinecart.transform.position = OrindianStationPosition;
            }

            if (_approachRoot == null)
            {
                _approachRoot = new GameObject("CotR_OrindianRuinsApproach");
                _approachRoot.transform.SetParent(_castleRoot.transform, false);
                _approachRoot.transform.position = CavernTrailStart;
                _approachRoot.transform.rotation = Quaternion.identity;
            }

            // Warm native material cache once
            FindNativeMaterial("Bequest__MasterMaterial");
            FindNativeMaterial("Outline");
        }

        private static float PathCenterX(float dist)
        {
            float t = Mathf.Clamp01(dist / CavernTrailLength);
            // Guard Mathf.Max(0f, ...) because float Mathf.Sin(Mathf.PI) == -8.74e-8f -> Pow(neg, 1.25f) == NaN!
            float env = Mathf.Pow(Mathf.Max(0f, Mathf.Sin(Mathf.PI * t)), 1.25f);
            return Mathf.Sin(t * Mathf.PI * 2.0f) * 6.2f * env;
        }

        // Exact mirror of path_half_width(dist) in Expansion/tools/build_orindian_cavern.py
        private static float PathHalfWidth(float dist)
        {
            if (dist <= 3.2f) return 3.55f;
            if (dist < 7.8f)
            {
                float u = (dist - 3.2f) / 4.6f;
                float s = u * u * (3f - 2f * u);
                return Mathf.Lerp(3.55f, 2.08f, s);
            }
            if (dist <= 69.0f) return 2.08f;
            if (dist < 74.0f)
            {
                float u = (dist - 69.0f) / 5.0f;
                float s = u * u * (3f - 2f * u);
                return Mathf.Lerp(2.08f, 4.35f, s);
            }
            return 4.35f;
        }

        // Computes an exact Unity-local curb point along the mirrored S-curve (OBJ X is negated -> localX = -PathCenterX(d)).
        private static Vector3 PathEdgePoint(float dist, float sideSign, float inset)
        {
            float dc = Mathf.Clamp(dist, 0f, CavernTrailLength);
            float lx = -PathCenterX(dc);
            float d0 = Mathf.Max(0f, dc - 0.15f);
            float d1 = Mathf.Min(CavernTrailLength, dc + 0.15f);
            Vector3 tang = new Vector3(-PathCenterX(d1) - (-PathCenterX(d0)), 0f, d1 - d0);
            if (tang.sqrMagnitude < 1e-6f) tang = Vector3.forward;
            else tang.Normalize();
            Vector3 right = new Vector3(tang.z, 0f, -tang.x).normalized;
            float hw = Mathf.Max(0.8f, PathHalfWidth(dc) - inset);
            return new Vector3(lx, 0f, dist) + right * (sideSign * hw);
        }

        private static void AddChordGuardWall(string name, Transform parent, Vector3 p0, Vector3 p1, float outwardSign, float thickness, float height)
        {
            Vector3 seg = p1 - p0;
            seg.y = 0f;
            float len = seg.magnitude;
            if (len < 1e-4f) return;
            Vector3 fwd = seg / len;
            Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);
            // Offset center outward by thickness/2 so the INNER solid face sits flush on the exact (p0 -> p1) curb line!
            Vector3 mid = (p0 + p1) * 0.5f + right * (outwardSign * thickness * 0.5f) + new Vector3(0f, height * 0.5f - 0.25f, 0f);
            Quaternion rot = Quaternion.LookRotation(fwd, Vector3.up);
            // Extend length by +0.60m (0.30m overlap at both ends) so adjacent chord walls interlock with ZERO gaps!
            AddInvisibleSolidBox(name, parent, mid, new Vector3(thickness, height, len + 0.60f), rot);
        }

        /// <summary>
        /// O(depth) lookup via direct Transform.Find on active/inactive scene roots (zero FindObjectsOfTypeAll scans!).
        /// </summary>
        private static Transform FindChildByRootAndRelPath(string rootPath, string relativePath)
        {
            var rootGo = GameObject.Find(rootPath);
            if (rootGo == null) return null;
            return rootGo.transform.Find(relativePath);
        }

        private void BuildApproachCollidersAndLights()
        {
            if (_approachRoot == null) return;

            // Continuous, zero-gap chord-connected floor & curb guardrails hugging the exact S-curve & smooth width tapers!
            // Inset 0.22m inside visual deck edge so the player stops solidly at the stone parapets/chains and can NEVER
            // step out onto empty air at any bend or taper!
            const float step = 1.0f;
            for (float d = -3.0f; d < CavernTrailLength - 0.01f; d += step)
            {
                float dNext = Mathf.Min(CavernTrailLength, d + step);
                float dMid = 0.5f * (d + dNext);
                float dc0 = Mathf.Clamp(d, 0f, CavernTrailLength);
                float dc1 = Mathf.Clamp(dNext, 0f, CavernTrailLength);
                Vector3 c0 = new Vector3(-PathCenterX(dc0), 0f, d);
                Vector3 c1 = new Vector3(-PathCenterX(dc1), 0f, dNext);
                Vector3 seg = c1 - c0;
                float segLen = Mathf.Max(0.2f, seg.magnitude);
                Quaternion segRot = Quaternion.LookRotation(seg.normalized, Vector3.up);

                float floorW = PathHalfWidth(Mathf.Clamp(dMid, 0f, CavernTrailLength)) * 2.0f;
                AddInvisibleSolidBox($"TrailFloor_{d:F0}", _approachRoot.transform, (c0 + c1) * 0.5f + new Vector3(0f, -0.35f, 0f), new Vector3(floorW, 0.70f, segLen + 0.35f), segRot);

                Vector3 l0 = PathEdgePoint(d, -1f, inset: 0.22f);
                Vector3 l1 = PathEdgePoint(dNext, -1f, inset: 0.22f);
                AddChordGuardWall($"TrailGuardL_{d:F0}", _approachRoot.transform, l0, l1, outwardSign: -1f, thickness: 1.0f, height: 4.5f);

                Vector3 r0 = PathEdgePoint(d, 1f, inset: 0.22f);
                Vector3 r1 = PathEdgePoint(dNext, 1f, inset: 0.22f);
                AddChordGuardWall($"TrailGuardR_{d:F0}", _approachRoot.transform, r0, r1, outwardSign: 1f, thickness: 1.0f, height: 4.5f);
            }

            // Dedicated rock-solid 1m-thick floor slab directly beneath the cloned Art-Deco Elevator landing (top flush at Y = Origin.y = -26.0)
            AddInvisibleSolidBox("ElevatorLandingPadFloor", _approachRoot.transform, new Vector3(0f, -0.50f, -0.4f), new Vector3(7.1f, 1.0f, 6.2f));
            // Sealed South backstop behind elevator (wide enough to overlap both left & right landing guardrails!)
            AddInvisibleSolidBox("TrailBackstop", _approachRoot.transform, new Vector3(0f, 2.0f, -3.4f), new Vector3(9.4f, 4.5f, 1.2f));
            // Sealed North Gatehouse flanking walls overlapping outer forecourt guardrails (X in [-5.4, -1.40] and [+1.40, +5.4], leaving 2.8m Main Doorway clear!)
            AddInvisibleSolidBox("GateWallColL", _approachRoot.transform, new Vector3(-3.40f, 2.4f, CavernTrailLength - 0.05f), new Vector3(4.00f, 4.8f, 1.10f));
            AddInvisibleSolidBox("GateWallColR", _approachRoot.transform, new Vector3( 3.40f, 2.4f, CavernTrailLength - 0.05f), new Vector3(4.00f, 4.8f, 1.10f));

            // Pre-gate B2 Cavern Subterranean Stream & West Culvert (Path B diegetic breadcrumb:
            // flows along West flank of forecourt Z=135..155 and dries live in sync with Mora-Jai Pink Heatwave!)
            BuildPreGateCavernStream();

            // Deep cold Underpass chiaroscuro lighting (3-band vertical gradient: pitch-black roof -> cold mist -> black abyss):
            // 2 sparse cold cyan-white survey lanterns on OUTER S-curve curbs + subtle warm-pale beacon at Gatehouse door.
            Color surveyLanternLight = new Color(0.55f, 0.70f, 0.92f, 1f);
            Color gateLanternLight = new Color(0.90f, 0.76f, 0.56f, 1f);
            float[] lanternDists = { 13.5f, 46.5f, 74.6f };
            float[] lanternSides = { -1.0f, 1.0f, 0.0f };
            for (int i = 0; i < lanternDists.Length; i++)
            {
                float d = lanternDists[i];
                float lx = -PathCenterX(d) + lanternSides[i] * 1.45f;
                bool isGate = i == lanternDists.Length - 1;
                var lg = new GameObject($"CavernSurveyLanternLight_{i}");
                lg.transform.SetParent(_approachRoot.transform, false);
                lg.transform.localPosition = new Vector3(lx, isGate ? 2.35f : 2.15f, d);
                var pt = lg.AddComponent<Light>();
                pt.type = LightType.Point;
                pt.color = isGate ? gateLanternLight : surveyLanternLight;
                pt.range = isGate ? 11.5f : 10.5f;
                pt.intensity = isGate ? 0.85f : 0.65f;
                pt.shadows = LightShadows.None;
                pt.cullingMask = ~0;
            }

            // Soft mid-band cold slate-blue mist backlighting behind the 1.38x ruined castle
            Vector3[] castleVistaLights =
            {
                new Vector3(0f, 18.0f, 146.0f),
                new Vector3(-18.0f, 22.0f, 160.0f),
            };
            for (int i = 0; i < castleVistaLights.Length; i++)
            {
                var lg = new GameObject($"CastleVistaLight_{i}");
                lg.transform.SetParent(_approachRoot.transform, false);
                lg.transform.localPosition = castleVistaLights[i];
                var pt = lg.AddComponent<Light>();
                pt.type = LightType.Point;
                pt.color = new Color(0.30f, 0.44f, 0.74f, 1f);
                pt.range = 125.0f;
                pt.intensity = 1.05f;
                pt.shadows = LightShadows.None;
                pt.cullingMask = ~0;
            }

            // Subtle cold abyssal-indigo reflection lights hovering above the subterranean Blackwater sea
            // so the gently rippled dark water & emerging basalt shoals catch eerie glints beneath the viaduct arches.
            Vector3[] blackwaterLights =
            {
                new Vector3(-9.0f, -8.5f, 24.0f),
                new Vector3( 9.5f, -8.5f, 52.0f),
            };
            for (int i = 0; i < blackwaterLights.Length; i++)
            {
                var lg = new GameObject($"BlackwaterShimmerLight_{i}");
                lg.transform.SetParent(_approachRoot.transform, false);
                lg.transform.localPosition = blackwaterLights[i];
                var pt = lg.AddComponent<Light>();
                pt.type = LightType.Point;
                pt.color = new Color(0.26f, 0.42f, 0.68f, 1f);
                pt.range = 52.0f;
                pt.intensity = 1.05f;
                pt.shadows = LightShadows.None;
                pt.cullingMask = ~0;
            }
        }

        private void BuildPreGateCavernStream()
        {
            if (_approachRoot == null || _b2CavernStreamRoot != null) return;
            var root = new GameObject("CotR_B2CavernStream");
            root.transform.SetParent(_approachRoot.transform, false);
            root.transform.localPosition = Vector3.zero;

            var sh = Shader.Find("Standard") ?? Shader.Find("Unlit/Color");
            var waterMat = new Material(sh)
            {
                name = "CotR_CavernStreamWater",
                color = new Color(0.08f, 0.16f, 0.28f, 1f),
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            if (waterMat.HasProperty("_Metallic")) waterMat.SetFloat("_Metallic", 0.25f);
            if (waterMat.HasProperty("_Glossiness")) waterMat.SetFloat("_Glossiness", 0.88f);

            // Narrow subterranean water runnel feeding the West grated culvert beneath Orindian Vestibule (Z = 62..78m along trail)
            CreateBox("StreamRunnel", root.transform, new Vector3(-2.55f, 0.03f, 70.5f), new Vector3(0.95f, 0.04f, 14.5f), waterMat, withCollider: false);
            CreateBox("CulvertPool", root.transform, new Vector3(-2.40f, 0.03f, 77.2f), new Vector3(1.45f, 0.04f, 1.35f), waterMat, withCollider: false);

            root.SetActive(!WeatherAndGroundsController.IsWestRiverEvaporated);
            _b2CavernStreamRoot = root;
        }

        private void FinishCavernMeshUploadAndSpawn()
        {
            UploadedMeshData data = ConsumeParsedCavernMesh();
            if (data == null || data.MainMesh == null || _approachRoot == null) return;

            var master = FindNativeMaterial("Bequest__MasterMaterial");
            var outline = FindNativeMaterial("Outline");
            var propGo = SpawnSculptedPropFromData(
                "OrindianCavernTrailMesh",
                data,
                _approachRoot.transform,
                CavernTrailStart,
                Quaternion.identity,
                master,
                outline);

            if (propGo != null)
            {
                var mainTr = propGo.transform.Find("Mesh");
                var hullTr = propGo.transform.Find("OUT_Mesh");
                _cavernMainFilter = mainTr != null ? mainTr.GetComponent<MeshFilter>() : null;
                _cavernHullFilter = hullTr != null ? hullTr.GetComponent<MeshFilter>() : null;
            }
        }

        private void ReattachCavernMeshOnDormantRoot()
        {
            UploadedMeshData data = ConsumeParsedCavernMesh();
            if (data == null || data.MainMesh == null) return;

            if (_cavernMainFilter != null) _cavernMainFilter.sharedMesh = data.MainMesh;
            if (_cavernHullFilter != null && data.HullMesh != null) _cavernHullFilter.sharedMesh = data.HullMesh;
        }

        private UploadedMeshData ConsumeParsedCavernMesh()
        {
            if (_propMeshCache.TryGetValue(CavernApproachObjResource, out var existing) &&
                existing != null && existing.MainMesh != null)
            {
                _cavernParseTask = null;
                return existing;
            }

            RawMeshPayload raw = null;
            if (_cavernParseTask != null)
            {
                try
                {
                    if (!_cavernParseTask.IsCompleted) _cavernParseTask.Wait();
                    raw = _cavernParseTask.Result;
                }
                catch (Exception ex)
                {
                    ExpansionCore.Log.Warning($"[OrindianCastleGrid] Off-thread cavern OBJ parse error: {ex.Message}");
                }
                _cavernParseTask = null;
            }

            if (raw != null)
            {
                var built = MeshAssetService.UploadToUnity(CavernApproachObjResource, raw);
                if (built != null)
                {
                    _propMeshCache[CavernApproachObjResource] = built;
                    return built;
                }
            }

            // Fallback to synchronous loader if needed
            return LoadCachedPropMesh(CavernApproachObjResource, 0.016f);
        }

        /// <summary>
        /// Mirrors Blue Prince's native _CULLABLE + EnvironmentPart.ClearEnvironmentMeshes() pattern:
        /// disables _castleRoot (0 CPU/GPU/physics cost while preserving drafted 3x3 rooms for same-day revisit)
        /// AND detaches/destroys the heavy 4.02 MB cavern MainMesh + HullMesh from RAM/VRAM.
        /// </summary>
        private void DeactivateAndReleaseCavernMeshes()
        {
            if (_castleRoot != null && _castleRoot.activeSelf)
                _castleRoot.SetActive(false);

            if (_cavernMainFilter != null) _cavernMainFilter.sharedMesh = null;
            if (_cavernHullFilter != null) _cavernHullFilter.sharedMesh = null;

            if (_propMeshCache.TryGetValue(CavernApproachObjResource, out var cavern) && cavern != null)
            {
                if (cavern.MainMesh != null) Object.Destroy(cavern.MainMesh);
                if (cavern.HullMesh != null) Object.Destroy(cavern.HullMesh);
                _propMeshCache.Remove(CavernApproachObjResource);
            }

            _cavernParseTask = null;
            _preloadPhase = PreloadPhase.None;
            _preloadReadyAt = 0f;
            IsPlayerInOrindianCastle = false;
            _wasPlayerInOrindianCastle = false;
            IsPlayerInEffigyChamber = false;
            CurrentOrindianRoomName = "";
            ExpansionCore.DebugInfo("[OrindianCastleGrid] B2 deactivated & 4MB cavern meshes released (drafted 3x3 rooms preserved dormant for today).");
        }

        private static bool TryGetWorldBoundsFromMesh(Transform t, out Bounds worldBounds)
        {
            worldBounds = default;
            if (t == null) return false;
            var mf = t.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) return false;

            Bounds lb = mf.sharedMesh.bounds;
            if (lb.size.sqrMagnitude < 1e-6f) return false;

            Vector3 c = lb.center;
            Vector3 e = lb.extents;
            Matrix4x4 m = t.localToWorldMatrix;

            Vector3 p0 = m.MultiplyPoint3x4(c + new Vector3(-e.x, -e.y, -e.z));
            worldBounds = new Bounds(p0, Vector3.zero);
            worldBounds.Encapsulate(m.MultiplyPoint3x4(c + new Vector3( e.x, -e.y, -e.z)));
            worldBounds.Encapsulate(m.MultiplyPoint3x4(c + new Vector3(-e.x,  e.y, -e.z)));
            worldBounds.Encapsulate(m.MultiplyPoint3x4(c + new Vector3( e.x,  e.y, -e.z)));
            worldBounds.Encapsulate(m.MultiplyPoint3x4(c + new Vector3(-e.x, -e.y,  e.z)));
            worldBounds.Encapsulate(m.MultiplyPoint3x4(c + new Vector3( e.x, -e.y,  e.z)));
            worldBounds.Encapsulate(m.MultiplyPoint3x4(c + new Vector3(-e.x,  e.y,  e.z)));
            worldBounds.Encapsulate(m.MultiplyPoint3x4(c + new Vector3( e.x,  e.y,  e.z)));
            return true;
        }

        private void SpawnClonedCliffElevator(Vector3 targetFloorPos)
        {
            Transform srcCab = _preloadCabSource != null
                ? _preloadCabSource
                : FindChildByRootAndRelPath("/TERRAIN", VanillaCliffElevatorRelPath);
            if (srcCab == null)
            {
                ExpansionCore.Log.Warning("[OrindianCastleGrid] Could not locate vanilla Cliff Elevator cab; spawning simple brass return pillar fallback.");
                EnsureMaterials();
                var fb = CreateBox(ReturnArchName, _approachRoot.transform, targetFloorPos - _approachRoot.transform.position + new Vector3(0f, 1.25f, -0.8f), new Vector3(0.45f, 2.5f, 0.45f), _returnArchMat, withCollider: true);
                var col = fb.GetComponent<BoxCollider>();
                if (col != null) col.isTrigger = true;
                return;
            }

            // CRITICAL: During the vanilla Cliff Elevator ride, LEVER FSM State 2 reparents `/__SYSTEM/FPS Home`
            // directly under the inner Cliff Elevator cab. Temporarily detach FPS Home (or the player transform)
            // back to active `/__SYSTEM` around `Object.Instantiate` so we NEVER clone the live player, its 7 cameras,
            // 5 controllers, or all despawned Keys/Gems parked under `FirstPersonCharacter`!
            Transform detachedRider = null;
            Transform detachedRiderParent = null;
            int detachedRiderSiblingIdx = 0;

            var playerGo = FindPlayer();
            if (playerGo != null)
            {
                Transform fpsHome = playerGo.transform.parent;
                Transform candidate = (fpsHome != null && fpsHome != srcCab && fpsHome.IsChildOf(srcCab))
                    ? fpsHome
                    : (playerGo.transform != srcCab && playerGo.transform.IsChildOf(srcCab) ? playerGo.transform : null);

                if (candidate != null)
                {
                    detachedRider = candidate;
                    detachedRiderParent = candidate.parent;
                    detachedRiderSiblingIdx = candidate.GetSiblingIndex();
                    var sysGo = GameBridge.FindSceneObject("__SYSTEM");
                    candidate.SetParent(sysGo != null ? sysGo.transform : null, worldPositionStays: true);
                    ExpansionCore.DebugInfo(
                        $"[OrindianCastleGrid] Temporarily detached '{candidate.name}' from '{detachedRiderParent.name}' while cloning Cliff Elevator cab.");
                }
            }

            GameObject clone;
            try
            {
                // Instantiate directly under inactive _approachRoot so cloned LEVER PlayMakerFSM / AudioSource
                // NEVER fires Awake()/OnEnable()/OnDisable() before we strip them!
                clone = Object.Instantiate(srcCab.gameObject, _approachRoot.transform, false);
            }
            finally
            {
                if (detachedRider != null && detachedRiderParent != null)
                {
                    detachedRider.SetParent(detachedRiderParent, worldPositionStays: true);
                    detachedRider.SetSiblingIndex(detachedRiderSiblingIdx);
                }
            }

            clone.name = "CotR_ClonedCliffElevatorCab";
            clone.transform.rotation = Quaternion.identity;
            clone.transform.localScale = srcCab.lossyScale;

            // Defense-in-depth: strip any unexpected non-cab rider (FPS Home, Camera, FirstPersonController,
            // AudioListener) BEFORE recursively activating cab children so hidden cameras or picked-up Keys/Gems
            // can never be woken inside B2.
            for (int i = clone.transform.childCount - 1; i >= 0; i--)
            {
                Transform ch = clone.transform.GetChild(i);
                if (ch == null || !IsNonCabRiderSubtree(ch)) continue;
                ExpansionCore.Log.Warning(
                    $"[OrindianCastleGrid] Stripped unexpected non-cab child '{ch.name}' from cloned Cliff Elevator cab.");
                ch.SetParent(null, false);
                ch.gameObject.SetActive(false);
                Object.Destroy(ch.gameObject);
            }

            // Ensure cab & children are active-self inside inactive _castleRoot
            clone.SetActive(true);
            var childTransforms = clone.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < childTransforms.Length; i++)
            {
                if (childTransforms[i] != null)
                    childTransforms[i].gameObject.SetActive(true);
            }

            // Strip PlayMakerFSMs, Animators, and AudioSources so the cloned cab is purely static scenery + clickable return lever
            var fsms = clone.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++)
                if (fsms[i] != null) Object.Destroy(fsms[i]);
            var anims = clone.GetComponentsInChildren<Animator>(true);
            for (int i = 0; i < anims.Length; i++)
                if (anims[i] != null) Object.Destroy(anims[i]);
            var audios = clone.GetComponentsInChildren<AudioSource>(true);
            for (int i = 0; i < audios.Length; i++)
                if (audios[i] != null) Object.Destroy(audios[i]);

            // Auto-orient cloned cab so Door1/Door2 ALWAYS face strictly North (+Z, straight onto the viaduct toward Orindian Castle!)
            // and LEVER sits behind the player (-Z, South) regardless of vanilla Cliff Elevator's original hierarchy yaw.
            var door1 = GameBridge.FindDeep(clone.transform, "Door1");
            var door2 = GameBridge.FindDeep(clone.transform, "Door2");
            var leverPre = GameBridge.FindDeep(clone.transform, "LEVER");
            if (door1 != null && door2 != null && leverPre != null)
            {
                Vector3 doorMid = (door1.position + door2.position) * 0.5f;
                Vector3 doorDir = doorMid - leverPre.position;
                doorDir.y = 0f;
                if (doorDir.sqrMagnitude > 0.01f)
                {
                    float deltaYaw = Vector3.SignedAngle(doorDir.normalized, Vector3.forward, Vector3.up);
                    float snapYaw = Mathf.Round(deltaYaw / 90f) * 90f;
                    if (Mathf.Abs(snapYaw) > 1f)
                    {
                        clone.transform.rotation = Quaternion.Euler(0f, snapYaw, 0f);
                        ExpansionCore.DebugInfo($"[OrindianCastleGrid] Rotated cloned Cliff Elevator by {snapYaw:F0} deg so doors face North (+Z) toward castle.");
                    }
                }
            }

            // Reset Door1/Door2 to their exact closed hinge pose (level2 identity) BEFORE measuring cab bounds
            // so open doors never skew alignment, and NEVER translate hinged doors sideways off their frame!
            _clonedDoor1 = door1;
            _clonedDoor2 = door2;
            _clonedDoor1ClosedLocalRot = Quaternion.identity;
            _clonedDoor2ClosedLocalRot = Quaternion.identity;
            _clonedDoor1OpenLocalRot = Quaternion.Euler(0f, 110f, 0f);
            _clonedDoor2OpenLocalRot = Quaternion.Euler(0f, -110f, 0f);
            if (door1 != null)
            {
                door1.localRotation = _clonedDoor1ClosedLocalRot;
                DisableAllColliders(door1);
            }
            if (door2 != null)
            {
                door2.localRotation = _clonedDoor2ClosedLocalRot;
                DisableAllColliders(door2);
            }

            // Align the offset cab geometry flush onto targetFloorPos using mesh-space world bounds
            // (works accurately even while _castleRoot is inactive during preload!)
            var renderers = clone.GetComponentsInChildren<MeshRenderer>(true);
            Bounds combined = default;
            bool hasBounds = false;
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null || !r.enabled) continue;
                if (!TryGetWorldBoundsFromMesh(r.transform, out var b)) continue;
                if (b.size.sqrMagnitude < 1e-5f || b.size.magnitude > 15f) continue;
                if (!hasBounds) { combined = b; hasBounds = true; }
                else combined.Encapsulate(b);
            }

            if (hasBounds)
            {
                Vector3 currentFloorAnchor = new Vector3(combined.center.x, combined.min.y + 0.05f, combined.center.z);
                clone.transform.position += (targetFloorPos - currentFloorAnchor);
            }
            else
            {
                var ptLight = GameBridge.FindDeep(clone.transform, "Point Light");
                Vector3 fallbackAnchor = ptLight != null ? ptLight.position + Vector3.down * 1.4f : clone.transform.position;
                clone.transform.position += (targetFloorPos - fallbackAnchor);
            }

            // Now swing Door1 (+110 deg) and Door2 (-110 deg) cleanly outward on their real hinges
            // (mirrors vanilla Cliff Elevator LEVER FSM's DotweenRotateTransformTo).
            if (door1 != null)
                door1.localRotation = _clonedDoor1OpenLocalRot;
            if (door2 != null)
                door2.localRotation = _clonedDoor2OpenLocalRot;

            _clonedElevatorCab = clone;
            _clonedElevatorRestLocalPos = clone.transform.localPosition;

            // Remove any non-door collider that might block walking North (+Z) out of the open doorway
            var allCols = clone.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < allCols.Length; i++)
            {
                var c = allCols[i];
                if (c == null) continue;
                string cn = c.name ?? "";
                if (cn.IndexOf("Door", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    cn.IndexOf("Lever", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    c.enabled = false;
                    continue;
                }
                // Disable any wall collider sitting directly across the North (+Z) doorway opening
                Vector3 colWorldPos = c.transform.position;
                if (c is BoxCollider bc) colWorldPos = c.transform.TransformPoint(bc.center);
                if (colWorldPos.z > targetFloorPos.z + 0.65f &&
                    Mathf.Abs(colWorldPos.x - targetFloorPos.x) < 1.15f &&
                    colWorldPos.y > targetFloorPos.y + 0.25f)
                {
                    c.enabled = false;
                }
            }

            // Attach the clickable Return-to-Chess-Level trigger onto the cloned brass LEVER!
            var lever = GameBridge.FindDeep(clone.transform, "LEVER");
            var returnTriggerGo = new GameObject(ReturnArchName);
            returnTriggerGo.transform.SetParent(clone.transform, true);
            returnTriggerGo.transform.position = lever != null
                ? new Vector3(lever.position.x, targetFloorPos.y + 1.25f, lever.position.z)
                : targetFloorPos + new Vector3(0f, 1.25f, -0.85f);
            var trigCol = returnTriggerGo.AddComponent<BoxCollider>();
            trigCol.size = new Vector3(1.1f, 2.2f, 1.1f);
            trigCol.isTrigger = true;

            ExpansionCore.DebugInfo($"[OrindianCastleGrid] Cloned real Art-Deco Cliff Elevator cab at {targetFloorPos} (boundsAligned={hasBounds}).");
        }

        private static bool IsNonCabRiderSubtree(Transform t)
        {
            if (t == null) return false;
            string n = t.name ?? "";
            if (string.Equals(n, "FPS Home", StringComparison.OrdinalIgnoreCase) ||
                n.IndexOf("FPSController", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            return t.GetComponentInChildren<FirstPersonController>(true) != null ||
                   t.GetComponentInChildren<Camera>(true) != null ||
                   t.GetComponentInChildren<AudioListener>(true) != null;
        }

        private void ResetClonedElevatorToOpenRest()
        {
            if (_clonedElevatorCab != null)
                _clonedElevatorCab.transform.localPosition = _clonedElevatorRestLocalPos;
            if (_clonedDoor1 != null)
                _clonedDoor1.localRotation = _clonedDoor1OpenLocalRot;
            if (_clonedDoor2 != null)
                _clonedDoor2.localRotation = _clonedDoor2OpenLocalRot;
        }

        private void SpawnClonedUnderpassCastleRuins()
        {
            // Direct O(depth) lookup under /UNDERGROUND (finds inactive _CULLABLE Watch Tower with ZERO FindObjectsOfTypeAll scans!)
            Transform srcCastle = FindChildByRootAndRelPath("/UNDERGROUND", VanillaUnderpassCastleRelPath);
            if (srcCastle == null)
            {
                ExpansionCore.Log.Warning("[OrindianCastleGrid] Could not locate vanilla Underpass 'CASTLE CLOAK COURT - DESTROYED' model.");
                return;
            }

            var clone = Object.Instantiate(srcCastle.gameObject, _approachRoot.transform, false);
            clone.name = "CotR_ClonedUnderpassCastleRuins";
            clone.transform.position = CavernTrailStart + new Vector3(0f, 0f, CavernTrailLength);
            // Match Dogubomb's iconic `The Underpass` viewing angle (+102 deg Y) at monumental 1.38x scale
            clone.transform.rotation = Quaternion.Euler(0f, 102f, 0f);
            clone.transform.localScale = new Vector3(1.38f, 1.38f, 1.38f);

            // Activate all children inside inactive _castleRoot
            clone.SetActive(true);
            var allTr = clone.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < allTr.Length; i++)
                if (allTr[i] != null) allTr[i].gameObject.SetActive(true);

            // Strip colliders, FSMs, lights & audio so the vista is pure scenic grandeur with zero interference
            var cols = clone.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++) if (cols[i] != null) Object.Destroy(cols[i]);
            var fsms = clone.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++) if (fsms[i] != null) Object.Destroy(fsms[i]);
            var lights = clone.GetComponentsInChildren<Light>(true);
            for (int i = 0; i < lights.Length; i++) if (lights[i] != null) Object.Destroy(lights[i]);
            var audios = clone.GetComponentsInChildren<AudioSource>(true);
            for (int i = 0; i < audios.Length; i++) if (audios[i] != null) Object.Destroy(audios[i]);

            // Align via mesh-space world bounds of `CASTLE FEST` (accurate even while _castleRoot is inactive!)
            var festTr = GameBridge.FindDeep(clone.transform, "CASTLE FEST");
            if (TryGetWorldBoundsFromMesh(festTr, out var b))
            {
                float targetCenterX = Origin.x + TileSize; // 170
                float targetMinY = Origin.y - 1.0f;        // -27
                float targetMinZ = Origin.z + 5.5f;        // 165.5
                Vector3 shift = new Vector3(
                    targetCenterX - b.center.x,
                    targetMinY - b.min.y,
                    targetMinZ - b.min.z);
                clone.transform.position += shift;
                ExpansionCore.DebugInfo($"[OrindianCastleGrid] Cloned real Underpass Castle Ruins (CASTLE FEST size={b.size}, aligned shift={shift}).");
            }
            else
            {
                ExpansionCore.DebugInfo("[OrindianCastleGrid] Cloned real Underpass Castle Ruins (default alignment).");
            }

            _castleVistaRoot = clone;
        }

        private static void DisableAllColliders(Transform root)
        {
            if (root == null) return;
            var cols = root.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++)
                if (cols[i] != null) cols[i].enabled = false;
        }

        private void EnterOrindianCastleInternal(Vector3 returnSurfacePos, bool keepFrozenUntilFade = false, bool viaRailExpress = false, bool atCastleGate = false)
        {
            // Guard against warping during the Mount Holly Estate dawn wake-up intro (before FirstPersonCharacter is enabled),
            // where vanilla's dawn intro FSM overwrites player Y/Z back to the Entrance Hall doorstep while leaving X=170 over the void.
            var playerCheck = FindPlayer();
            if (playerCheck != null)
            {
                var fpsCam = playerCheck.GetComponentInChildren<Camera>(true);
                if (fpsCam != null && !fpsCam.enabled)
                {
                    ExpansionCore.Log.Warning("[OrindianCastleGrid] Ignored B2 entry request while dawn wake-up intro is still active (FirstPersonCharacter camera disabled). Wait until Entrance Hall control is active and retry.");
                    return;
                }
            }

            // Finish staged preload if not already complete (normally already finished during elevator descent!)
            if (_preloadPhase != PreloadPhase.Ready)
                FinishStagedPreloadSynchronously();

            _savedReturnPos = returnSurfacePos;
            _hasSavedReturnPos = true;

            // 1. Transition cleanly via WorldZoneService (isolates Mt. Holly Manor or exits any other isolated zone,
            //    then invokes OrindianRuinsZone.OnEnterZone to apply abyssal atmosphere, enable _castleRoot,
            //    sync stream/impound band, and reset cloned elevator cab!)
            string reason = atCastleGate ? "DebugCastleGate" : (viaRailExpress ? "MinecartExpress" : "CliffElevator");
            if (!WorldZoneService.TransitionTo(WorldZoneIds.OrindianRuins, reason: reason))
            {
                // Already active in Orindian Ruins (e.g. re-entry warp) — ensure atmosphere & root are synced
                OnEnterOrindianZone(new WorldZoneTransitionContext(WorldZoneIds.OrindianRuins, WorldZoneIds.OrindianRuins, "ReEnter"));
            }

            Physics.SyncTransforms();

            // Exact 3-case B2 Rail Express landing when arriving via Orinda Minecart Pass after unlocking Express!
            Vector3 spawnPos = OrindianStationPosition;
            float spawnYaw = 0f;
            if (atCastleGate)
            {
                // Directly at the Main Castle Gate threshold (2.5m South of gate) facing North
                spawnPos = new Vector3(170.0f, -24.85f, 152.50f);
                spawnYaw = 0f;
            }
            else if (viaRailExpress && ExpansionSaveState.Current.OrindianRailExpressUnlocked)
            {
                if (_tiles[1, 0] != null)
                {
                    // Case 1: (1, 0) already drafted today -> North Signal Bay Turntable platform facing South
                    spawnPos = new Vector3(170.0f, -24.85f, 160.15f);
                    spawnYaw = 180f;
                }
                else
                {
                    // Cases 2 & 3: undrafted or impounded -> directly at Main Gate threshold (2.5m South of gate) facing North
                    spawnPos = new Vector3(170.0f, -24.85f, 152.50f);
                    spawnYaw = 0f;
                }
            }

            WarpPlayerSafely(spawnPos, setFacingYaw: true, facingYawDeg: spawnYaw, keepFrozen: keepFrozenUntilFade);

            IsPlayerInOrindianCastle = true;
            _wasPlayerInOrindianCastle = true;
            CurrentOrindianTile = new Vector2Int(1, 0);
            CurrentOrindianRoomName = _tiles[1, 0] != null ? _tiles[1, 0].Def.DisplayName : "Orindian Ruins";
            IsPlayerInEffigyChamber = false;

            ExpansionCore.DebugInfo($"[OrindianCastleGrid] Player placed in isolated B2 Orindian Ruins (viaRailExpress={viaRailExpress}, atCastleGate={atCastleGate}, pos={spawnPos}, yaw={spawnYaw}).");
        }

        private void ReturnToManorInternal()
        {
            BeginAscentToChessLevel();
        }

        private void OnEnterOrindianZone(WorldZoneTransitionContext ctx)
        {
            if (_preloadPhase != PreloadPhase.Ready)
                FinishStagedPreloadSynchronously();

            B2WorldIsolator.ApplyB2AbyssalAtmosphere();
            ResetClonedElevatorToOpenRest();
            if (_castleRoot != null && !_castleRoot.activeSelf)
                _castleRoot.SetActive(true);
            if (_b2CavernStreamRoot != null)
                _b2CavernStreamRoot.SetActive(!WeatherAndGroundsController.IsWestRiverEvaporated);
            SyncMainGateWipBoardUp();
            if (_vestibuleImpoundedToday)
                EnsureMainGateImpoundBand();

            IsPlayerInOrindianCastle = true;
            _wasPlayerInOrindianCastle = true;
        }

        private void OnExitOrindianZone(WorldZoneTransitionContext ctx)
        {
            CloseDraftModal();
            ClosePlaqueModal();
            NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
            if (ctx.IsExternalExit)
                AbortAscentCinematic();

            DeactivateAndReleaseCavernMeshes();
            IsPlayerInOrindianCastle = false;
            _wasPlayerInOrindianCastle = false;
            IsPlayerInEffigyChamber = false;
        }

        private void HandleExternalExitInternal()
        {
            if (WorldZoneService.IsZoneActive(WorldZoneIds.OrindianRuins))
            {
                WorldZoneService.ReturnToBaseZone(reason: "OrindianExternalExit", isExternalExit: true);
                EstateWeatherVisuals.NotifyReturnedToEstate();
                return;
            }
            if (!IsPlayerInOrindianCastle && (_castleRoot == null || !_castleRoot.activeSelf))
                return;

            OnExitOrindianZone(new WorldZoneTransitionContext(
                WorldZoneIds.OrindianRuins, WorldZoneIds.MountHollyManor, "OrindianExternalExit", isExternalExit: true));
        }

        // --------------------------------------------------------------------
        // ~3s B2 Ascent Animation Back to Chess Puzzle Level + Native Unload
        // --------------------------------------------------------------------
        private void BeginAscentToChessLevel()
        {
            if (_ascentActive) return;

            CloseDraftModal();
            ClosePlaqueModal();
            NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);

            var player = FindPlayer();
            if (player == null)
            {
                WorldZoneService.ReturnToBaseZone(reason: "B2AscentNoPlayer", ensureChessLevelReady: true);
                EstateWeatherVisuals.NotifyReturnedToEstate();
                B2WorldIsolator.EnsureChessElevatorLandingReady();
                return;
            }

            _ascentActive = true;
            _ascentElapsed = 0f;
            _ascentWarped = false;
            _ascentPlayerStartY = player.transform.position.y;
            _ascentCabStartLocalPos = _clonedElevatorCab != null ? _clonedElevatorCab.transform.localPosition : Vector3.zero;
            _ascentCabCenterXZ = CavernTrailStart + new Vector3(0f, 0f, -0.8f);

            _ascentCc = player.GetComponent<CharacterController>();
            _ascentFpc = player.GetComponent<FirstPersonController>();
            _ascentHasSavedGravity = false;
            if (_ascentFpc != null)
            {
                _ascentSavedGravity = _ascentFpc.m_GravityMultiplier;
                _ascentHasSavedGravity = true;
                _ascentFpc.m_GravityMultiplier = 0f;
                _ascentFpc.m_MoveDir = Vector3.zero;
            }
            // Keep CharacterController disabled throughout the lockstep ascent so FirstPersonController.FixedUpdate()
            // never bobs/fights the rising cab while FirstPersonController.Update() preserves free 360 camera look.
            if (_ascentCc != null) _ascentCc.enabled = false;

            PlayProceduralAscentAudio();
            ExpansionCore.DebugInfo("[OrindianCastleGrid] Starting ~3s B2 elevator ascent back to Chess puzzle level.");
        }

        private void TickAscentCinematic()
        {
            var player = FindPlayer();
            if (player == null)
            {
                AbortAscentCinematic();
                return;
            }

            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            _ascentElapsed += dt;
            float t = _ascentElapsed;

            // Phase 1 (0.00 -> 1.90s): Slide bronze elevator doors shut, lift cab smoothly upward (+4.6m)
            //                          with free 360 camera look, and fade to pitch black (1.00 -> 1.90s).
            // Phase 2 (1.90 -> 2.35s): Under pitch black: reset cloned cab, restore VanillaWorldSnapshot +
            //                          Chess puzzle level, warp player into Chess-level Cliff Elevator,
            //                          disable _castleRoot & release 4MB cavern meshes!
            // Phase 3 (2.35 -> 3.05s): Fade smoothly back in at the Chess puzzle level (~3.05s total).
            if (!_ascentWarped)
            {
                // Close hinged glass doors smoothly over 0.00 -> 0.55s
                float doorU = Mathf.Clamp01(t / 0.55f);
                float doorEase = doorU * doorU * (3f - 2f * doorU);
                if (_clonedDoor1 != null)
                    _clonedDoor1.localRotation = Quaternion.Slerp(_clonedDoor1OpenLocalRot, _clonedDoor1ClosedLocalRot, doorEase);
                if (_clonedDoor2 != null)
                    _clonedDoor2.localRotation = Quaternion.Slerp(_clonedDoor2OpenLocalRot, _clonedDoor2ClosedLocalRot, doorEase);

                // Smooth mechanical rise starting at 0.35s
                float riseT = Mathf.Max(0f, t - 0.35f);
                float riseY = 1.45f * riseT + 1.05f * riseT * riseT;
                float amp = Mathf.Lerp(0.008f, 0.020f, Mathf.Clamp01(riseT / 1.4f));
                Vector3 tremor = riseT > 0f
                    ? new Vector3(Mathf.Sin(t * 48f) * amp, 0f, Mathf.Cos(t * 41f) * amp)
                    : Vector3.zero;

                if (_clonedElevatorCab != null)
                    _clonedElevatorCab.transform.localPosition = _ascentCabStartLocalPos + new Vector3(0f, riseY, 0f) + tremor;

                if (_ascentFpc != null)
                    _ascentFpc.m_MoveDir = Vector3.zero;

                Vector3 nextPos = player.transform.position;
                nextPos.y = _ascentPlayerStartY + riseY;
                // Keep player gently inside the ascending cab
                Vector2 off = new Vector2(nextPos.x - _ascentCabCenterXZ.x, nextPos.z - _ascentCabCenterXZ.z);
                if (off.sqrMagnitude > 0.65f * 0.65f)
                {
                    off = off.normalized * 0.65f;
                    nextPos.x = _ascentCabCenterXZ.x + off.x;
                    nextPos.z = _ascentCabCenterXZ.z + off.y;
                }

                player.transform.position = nextPos;
                Physics.SyncTransforms();

                if (t >= 1.00f)
                {
                    float fade = Mathf.Clamp01((t - 1.00f) / 0.88f);
                    NativeBlueprintUi.SetScreenCurtain(fade);
                }

                if (t >= 1.90f)
                {
                    NativeBlueprintUi.SetScreenCurtain(1f);

                    // Reset cloned cab to rest/open before disabling B2
                    ResetClonedElevatorToOpenRest();

                    // Transition back to Mount Holly Manor via WorldZoneService (deactivates _castleRoot & releases
                    // 4.02 MB cavern meshes, restores vanilla camera/fog/cullers skipping Precipice conflicts),
                    // re-sync any active Mora-Jai weather, and dock Candle Room/Gas Joint cleanly at the Cliff Elevator!
                    WorldZoneService.ReturnToBaseZone(reason: "B2ElevatorAscent", ensureChessLevelReady: true);
                    EstateWeatherVisuals.NotifyReturnedToEstate();
                    B2WorldIsolator.EnsureChessElevatorLandingReady();
                    Physics.SyncTransforms();

                    // Resolve Chess-level Cliff Elevator landing position & block immediate descent retrigger
                    B2WorldIsolator.TryResolveChessElevatorLanding(_hasSavedReturnPos, _savedReturnPos, out Vector3 chessLanding);
                    BlackFlamesController.BlockElevatorRetrigger(6.0f);

                    RestoreAscentFpcGravity();
                    if (_ascentCc != null) _ascentCc.enabled = true;
                    WarpPlayerSafely(chessLanding, setFacingYaw: false, facingYawDeg: 0f, keepFrozen: false);
                    ExpansionCore.DebugInfo($"[OrindianCastleGrid] Returned player to Chess-level Cliff Elevator at {chessLanding}.");

                    _ascentWarped = true;
                }
                return;
            }

            if (t < 2.35f)
            {
                NativeBlueprintUi.SetScreenCurtain(1f);
                return;
            }

            float fadeOut = 1f - Mathf.Clamp01((t - 2.35f) / 0.70f);
            NativeBlueprintUi.SetScreenCurtain(fadeOut);

            if (t >= 3.05f)
            {
                FinishAscentCinematic();
            }
        }

        private void RestoreAscentFpcGravity()
        {
            if (_ascentFpc != null)
            {
                if (_ascentHasSavedGravity)
                    _ascentFpc.m_GravityMultiplier = _ascentSavedGravity;
                _ascentFpc.m_MoveDir = Vector3.zero;
            }
            _ascentHasSavedGravity = false;
        }

        private void FinishAscentCinematic()
        {
            NativeBlueprintUi.SetScreenCurtain(0f);
            RestoreAscentFpcGravity();
            if (_ascentCc != null) _ascentCc.enabled = true;
            World.ExpansionAudioService.StopLayeredCue(ElevatorAscentCueName);
            _ascentCc = null;
            _ascentFpc = null;
            _ascentActive = false;
            _ascentWarped = false;
        }

        private void AbortAscentCinematic()
        {
            if (!_ascentActive) return;
            ResetClonedElevatorToOpenRest();
            FinishAscentCinematic();
        }

        private void PlayProceduralAscentAudio()
        {
            try
            {
                World.ExpansionAudioService.PlayLayeredCue(
                    ElevatorAscentCueName,
                    ElevatorAscentLayers,
                    World.MixerBus.BackgroundFx);
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[OrindianCastleGrid] Ascent audio note: {ex.Message}");
            }
        }

        // --------------------------------------------------------------------
        // Fast Minecart Pass Travel Transition Into B2 (Under Brief Black Curtain)
        // --------------------------------------------------------------------
        private void BeginMinecartTravelToB2(Vector3 returnSurfacePos)
        {
            if (_minecartTravelActive || _ascentActive) return;
            _minecartTravelActive = true;
            _minecartTravelElapsed = 0f;
            _minecartTravelWarped = false;
            _minecartTravelReturnPos = returnSurfacePos;
            BeginStagedPreloadInternal(null);
        }

        private void TickMinecartTravelToB2()
        {
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            _minecartTravelElapsed += dt;

            if (!_minecartTravelWarped)
            {
                float fadeIn = Mathf.Clamp01(_minecartTravelElapsed / 0.35f);
                NativeBlueprintUi.SetScreenCurtain(fadeIn);

                if (_preloadPhase != PreloadPhase.Ready)
                    TickStagedPreload();

                if (fadeIn >= 1f && _preloadPhase == PreloadPhase.Ready)
                {
                    EnterOrindianCastleInternal(_minecartTravelReturnPos, keepFrozenUntilFade: false, viaRailExpress: true);
                    _minecartTravelWarped = true;
                    _minecartTravelElapsed = 0f;
                }
                return;
            }

            float fadeOut = 1f - Mathf.Clamp01(_minecartTravelElapsed / 0.45f);
            NativeBlueprintUi.SetScreenCurtain(fadeOut);
            if (_minecartTravelElapsed >= 0.45f)
            {
                NativeBlueprintUi.SetScreenCurtain(0f);
                _minecartTravelActive = false;
                _minecartTravelWarped = false;
            }
        }

        private void AbortMinecartTravel()
        {
            if (!_minecartTravelActive) return;
            NativeBlueprintUi.SetScreenCurtain(0f);
            _minecartTravelActive = false;
            _minecartTravelWarped = false;
        }

        // --------------------------------------------------------------------
        // Player Tracking & Doorway / Plaque Proximity
        // --------------------------------------------------------------------
        private void UpdatePlayerCastleTracking()
        {
            var player = FindPlayer();
            if (player == null)
            {
                IsPlayerInOrindianCastle = false;
                IsPlayerInEffigyChamber = false;
                return;
            }

            Vector3 p = player.transform.position;
            bool insideBounds = IsPositionInsideOrindianBounds(p);

            IsPlayerInOrindianCastle = insideBounds;
            _nearReturnArch = false;
            _nearDoorFromCol = -1;
            _nearDoorFromRow = -1;
            _nearDoorDir = -1;
            _nearPlaqueTile = null;

            if (!insideBounds)
            {
                IsPlayerInEffigyChamber = false;
                if (_wasPlayerInOrindianCastle && !_ascentActive)
                {
                    _wasPlayerInOrindianCastle = false;
                    WorldZoneService.ReturnToBaseZone(reason: "OrindianBoundsGuard", isExternalExit: true);
                    EstateWeatherVisuals.NotifyReturnedToEstate();
                }
                return;
            }

            _wasPlayerInOrindianCastle = true;

            // Guarantee B2 is active if somehow warped in directly
            if (_castleRoot == null || !_castleRoot.activeSelf)
            {
                FinishStagedPreloadSynchronously();
                if (_castleRoot != null && !_castleRoot.activeSelf)
                    _castleRoot.SetActive(true);
            }

            // Cull the exterior cloned Underpass Castle Ruins vista cleanly the moment the player steps INSIDE
            // the drafted 3x3 keep (Z >= Origin.z - 4.7f), just like Blue Prince's native `_CULLABLE` groups!
            if (_castleVistaRoot != null)
            {
                bool showVista = p.z < Origin.z - 4.7f;
                if (_castleVistaRoot.activeSelf != showVista)
                    _castleVistaRoot.SetActive(showVista);
            }

            // Check if player is currently standing on the 78m rocky cavern trail (South of Z = Origin.z - 5)
            bool onApproach = p.z < Origin.z - 5.0f;
            if (onApproach)
            {
                CurrentOrindianTile = new Vector2Int(1, 0);
                CurrentOrindianRoomName = "Orindian Ruins";
                IsPlayerInEffigyChamber = false;

                Vector3 elevPos = CavernTrailStart + new Vector3(0f, 1.2f, -0.8f);
                if (Vector3.Distance(p, elevPos) <= 2.9f)
                    _nearReturnArch = true;

                if (!IsAlphaDraftLocked && _mainGateDoor != null && Vector3.Distance(p, _mainGateDoor.transform.position + Vector3.up * 1.4f) <= 3.4f)
                {
                    _nearDoorFromCol = 1;
                    _nearDoorFromRow = -1;
                    _nearDoorDir = DirNorth;
                }
                return;
            }

            int col = Mathf.Clamp(Mathf.RoundToInt((p.x - Origin.x) / TileSize), 0, GridCols - 1);
            int row = Mathf.Clamp(Mathf.RoundToInt((p.z - Origin.z) / TileSize), 0, GridRows - 1);
            CurrentOrindianTile = new Vector2Int(col, row);

            var tile = _tiles[col, row];
            CurrentOrindianRoomName = tile != null ? tile.Def.DisplayName : "Orindian Keep";
            IsPlayerInEffigyChamber = tile != null && string.Equals(tile.Def.Id, "effigy_chamber", StringComparison.OrdinalIgnoreCase);

            // Check closest undrafted doorway barrier across current tile
            if (tile != null)
            {
                float bestDoorDist = 3.1f;
                for (int d = 0; d < 4; d++)
                {
                    var barrier = tile.DoorBarriers[d];
                    if (barrier == null) continue;
                    float dist = Vector3.Distance(p, barrier.transform.position + Vector3.up * 1.4f);
                    if (dist < bestDoorDist)
                    {
                        bestDoorDist = dist;
                        _nearDoorFromCol = col;
                        _nearDoorFromRow = row;
                        _nearDoorDir = d;
                    }
                }

                // Check room lore plaque proximity
                if (tile.PlaquePos != Vector3.zero && Vector3.Distance(p, tile.PlaquePos) <= 2.9f)
                {
                    _nearPlaqueTile = tile;
                }
            }
        }

        private InteractHitKind RaycastCastleInteractable(out int hitCol, out int hitRow, out int hitDir)
        {
            hitCol = -1;
            hitRow = -1;
            hitDir = -1;

            var cam = ExpansionSceneCache.GetPlayerCamera();
            if (cam == null) return InteractHitKind.None;

            // Use RaycastAll so invisible room triggers never swallow clicks on Orindian Castle Doors or the Elevator!
            var hits = Physics.RaycastAll(
                cam.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f)),
                5.0f,
                ~0,
                QueryTriggerInteraction.Collide);
            if (hits == null || hits.Length == 0) return InteractHitKind.None;

            InteractHitKind bestKind = InteractHitKind.None;
            int bestC = -1, bestR = -1, bestD = -1;
            float bestDist = float.MaxValue;
            float closestSolidWallDist = float.MaxValue;

            for (int i = 0; i < hits.Length; i++)
            {
                var col = hits[i].collider;
                if (col == null) continue;
                float d = hits[i].distance;

                InteractHitKind k = InteractHitKind.None;
                int c = -1, r = -1, dir = -1;

                for (Transform t = col.transform; t != null; t = t.parent)
                {
                    string n = t.name ?? "";
                    if (n == ReturnArchName)
                    {
                        k = InteractHitKind.ReturnArch;
                        break;
                    }
                    if (!IsAlphaDraftLocked && n.StartsWith(DoorTagPrefix, StringComparison.Ordinal))
                    {
                        var parts = n.Substring(DoorTagPrefix.Length).Split('_');
                        if (parts.Length == 3 &&
                            int.TryParse(parts[0], out int fc) &&
                            int.TryParse(parts[1], out int fr) &&
                            int.TryParse(parts[2], out int fd))
                        {
                            k = InteractHitKind.Door;
                            c = fc; r = fr; dir = fd;
                            break;
                        }
                    }
                    if (n.StartsWith(PlaqueTagPrefix, StringComparison.Ordinal))
                    {
                        var parts = n.Substring(PlaqueTagPrefix.Length).Split('_');
                        if (parts.Length == 2 &&
                            int.TryParse(parts[0], out int pc) &&
                            int.TryParse(parts[1], out int pr) &&
                            InBounds(pc, pr) && _tiles[pc, pr] != null)
                        {
                            k = InteractHitKind.Plaque;
                            c = pc; r = pr;
                            break;
                        }
                    }
                }

                if (k != InteractHitKind.None)
                {
                    if (d < bestDist)
                    {
                        bestDist = d;
                        bestKind = k;
                        bestC = c; bestR = r; bestD = dir;
                    }
                }
                else if (!col.isTrigger && d < closestSolidWallDist)
                {
                    closestSolidWallDist = d;
                }
            }

            if (bestKind == InteractHitKind.None || closestSolidWallDist + 0.25f < bestDist)
                return InteractHitKind.None;

            hitCol = bestC;
            hitRow = bestR;
            hitDir = bestD;
            return bestKind;
        }

        // --------------------------------------------------------------------
        // 3-Choice Orindian Blackprint Drafting (Native Blueprint Spread)
        // --------------------------------------------------------------------
        private void OpenDraftForDoor(int fromCol, int fromRow, int dir)
        {
            if (IsAlphaDraftLocked) return;

            int tc = fromCol + DirDx(dir);
            int tr = fromRow + DirDz(dir);
            if (!InBounds(tc, tr)) return;

            // Already drafted (remove barrier if stale)
            if (_tiles[tc, tr] != null)
            {
                RemoveDoorBarrier(fromCol, fromRow, dir);
                return;
            }

            // If Orindian Vestibule was impounded into Fenn Aries Evidence Folder today, Main Gate stays bolted!
            if (tc == 1 && tr == 0 && _vestibuleImpoundedToday)
            {
                EnsureMainGateImpoundBand();
                PlayBlockedDoorThudSfx();
                return;
            }

            _draftFromCol = fromCol;
            _draftFromRow = fromRow;
            _draftDir = dir;
            _draftTargetCol = tc;
            _draftTargetRow = tr;

            BuildDraftChoices(tc, tr);
            if (_draftChoices.Count == 0)
            {
                // Unexcavated Iron Bulkhead: 0 eligible unlocked Blackprints remaining — dull solid iron clunk!
                PlayBlockedDoorThudSfx();
                return;
            }

#if INCLUDE_WIP_B2
            int entryFromDir = OppositeDir(dir);
            var offers = BuildCardOffersForCurrentChoices(tc, tr, entryFromDir);

            var placedTiles = BuildPlacedTileSnapshot();

            // Orindian Vestibule at (1, 0) is strictly a self-contained Visit #1 B2 chamber;
            // Fenn Aries Evidence Folder B2 impoundment applies to deeper Ruins chambers (e.g. The Cells).
            bool canImpound = !(tc == 1 && tr == 0) && FennAriesEvidenceFolder.CanImpoundFromOrindianDraft();
            bool canRedraw = CountEligibleUnlockedRooms(tc, tr) > CountNonFillerChoices();

            if (_draftTableUi.Open(
                offers,
                placedTiles,
                CurrentOrindianTile,
                new Vector2Int(tc, tr),
                onSelected: (idx, chosenYaw) => CommitDraftChoice(idx, chosenYaw),
                onCancelled: () => { _draftModalOpen = false; },
                canImpound: canImpound,
                onImpound: idx =>
                {
                    // Always impound Orindian Vestibule at (1, 0), never a Solitary Confinement filler copy!
                    OrindianRoomDef def = null;
                    if (idx >= 0 && idx < _draftChoices.Count &&
                        !string.Equals(_draftChoices[idx].Id, SolitaryConfinementDef.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        def = _draftChoices[idx];
                    }
                    else
                    {
                        for (int i = 0; i < _draftChoices.Count; i++)
                        {
                            if (!string.Equals(_draftChoices[i].Id, SolitaryConfinementDef.Id, StringComparison.OrdinalIgnoreCase))
                            {
                                def = _draftChoices[i];
                                break;
                            }
                        }
                    }
                    if (def != null)
                    {
                        string engineName = (def.EngineAliases != null && def.EngineAliases.Length > 0) ? def.EngineAliases[0] : def.DisplayName.ToUpperInvariant();
                        FennAriesEvidenceFolder.TryImpoundOrindianRoom(engineName, def.DisplayName);
                    }
                    _draftModalOpen = false;
                },
                canRedraw: canRedraw,
                onRedraw: () =>
                {
                    var prevShown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < _draftChoices.Count; i++)
                        if (!string.Equals(_draftChoices[i].Id, SolitaryConfinementDef.Id, StringComparison.OrdinalIgnoreCase))
                            prevShown.Add(_draftChoices[i].Id);
                    BuildDraftChoices(tc, tr, excludeIds: prevShown);
                    return BuildCardOffersForCurrentChoices(tc, tr, entryFromDir);
                }))
            {
                _draftModalOpen = true;
                return;
            }

            ExpansionCore.Log.Warning($"[OrindianCastleGrid] Could not open native OrindianDraftTableUi for tile {ColLetter(tc)}{tr + 1}.");
#else
            PlayBlockedDoorThudSfx();
#endif
        }

#if INCLUDE_WIP_B2
        private readonly OrindianDraftTableUi.PlacedTileInfo[,] _placedTileSnapshotBuf =
            new OrindianDraftTableUi.PlacedTileInfo[GridCols, GridRows];

        private OrindianDraftTableUi.PlacedTileInfo[,] BuildPlacedTileSnapshot()
        {
            for (int c = 0; c < GridCols; c++)
            {
                for (int r = 0; r < GridRows; r++)
                {
                    var tile = _tiles[c, r];
                    _placedTileSnapshotBuf[c, r] = tile != null
                        ? new OrindianDraftTableUi.PlacedTileInfo { RoomId = tile.Def.Id, Yaw = tile.Yaw }
                        : default;
                }
            }
            return _placedTileSnapshotBuf;
        }

        private List<OrindianDraftTableUi.CardOffer> BuildCardOffersForCurrentChoices(int tc, int tr, int entryFromDir)
        {
            var offers = new List<OrindianDraftTableUi.CardOffer>(_draftChoices.Count);
            for (int i = 0; i < _draftChoices.Count; i++)
            {
                var def = _draftChoices[i];
                ResolveBestOrientation(def.Shape, tc, tr, entryFromDir, out float bestYaw, out _);
                var validYaws = ResolveValidOrientations(def.Shape, entryFromDir);
                string engineName = (def.EngineAliases != null && def.EngineAliases.Length > 0) ? def.EngineAliases[0] : def.DisplayName.ToUpperInvariant();
                offers.Add(new OrindianDraftTableUi.CardOffer
                {
                    RoomId = def.Id,
                    EngineName = engineName,
                    DisplayName = def.DisplayName,
                    OrientationYaw = bestYaw,
                    ValidYaws = validYaws,
                    AccentColor = def.AccentColor
                });
            }
            return offers;
        }
#endif

        private static List<float> ResolveValidOrientations(RoomShapeKind shape, int mustOpenDir)
        {
            var yaws = new List<float>(4);
            var dirs = GetBaseOpenings(shape);
            for (int rot = 0; rot < 4; rot++)
            {
                bool opensToEntry = dirs[(mustOpenDir - rot + 4) % 4];
                if (opensToEntry)
                    yaws.Add(rot * 90f);
            }
            return yaws;
        }

        private int CountNonFillerChoices()
        {
            int count = 0;
            for (int i = 0; i < _draftChoices.Count; i++)
                if (!string.Equals(_draftChoices[i].Id, SolitaryConfinementDef.Id, StringComparison.OrdinalIgnoreCase))
                    count++;
            return count;
        }

        private bool HasEligibleDraftChoices(int targetCol, int targetRow)
        {
            if (!InBounds(targetCol, targetRow)) return false;
            if (targetCol == 1 && targetRow == 0)
                return !_vestibuleImpoundedToday && !_draftedUniqueIds.Contains(VestibuleDef.Id);
            // Any inner doorway always draws 3 cards (padded with Solitary Confinement dead-ends when < 3 rooms remain)
            return true;
        }

        private int CountEligibleUnlockedRooms(int targetCol, int targetRow)
        {
            int count = 0;
            for (int i = 0; i < DraftPoolDefs.Length; i++)
            {
                var def = DraftPoolDefs[i];
                if (def.MinRow > targetRow) continue;
                if (def.Unique && _draftedUniqueIds.Contains(def.Id)) continue;
                if (!IsOrindianRoomUnlocked(def.Id)) continue;
                count++;
            }
            return count;
        }

        private void BuildDraftChoices(int targetCol, int targetRow, HashSet<string> excludeIds = null)
        {
            _draftChoices.Clear();

            // Main Gate (1, 0): offers Orindian Vestibule + Solitary Confinement dead-end fillers to reach 3 cards
            if (targetCol == 1 && targetRow == 0)
            {
                if (_vestibuleImpoundedToday || _draftedUniqueIds.Contains(VestibuleDef.Id))
                    return;
                _draftChoices.Add(VestibuleDef);
                while (_draftChoices.Count < 3)
                    _draftChoices.Add(SolitaryConfinementDef);
                return;
            }

            var eligible = new List<OrindianRoomDef>();
            OrindianRoomDef effigyDef = null;

            for (int i = 0; i < DraftPoolDefs.Length; i++)
            {
                var def = DraftPoolDefs[i];
                if (def.MinRow > targetRow) continue;
                if (def.Unique && _draftedUniqueIds.Contains(def.Id)) continue;
                if (!IsOrindianRoomUnlocked(def.Id)) continue;
                if (excludeIds != null && excludeIds.Contains(def.Id)) continue;

                if (string.Equals(def.Id, "effigy_chamber", StringComparison.OrdinalIgnoreCase))
                {
                    effigyDef = def;
                    continue;
                }
                eligible.Add(def);
            }

            // Guarantee unlocked Effigy Chamber appears in Rank 3 (row == 2) drafts until drafted
            if (targetRow == 2 && effigyDef != null)
                _draftChoices.Add(effigyDef);

            // Fisher-Yates shuffle remaining unlocked eligible rooms
            for (int i = eligible.Count - 1; i > 0; i--)
            {
                int j = UnityEngine.Random.Range(0, i + 1);
                var tmp = eligible[i];
                eligible[i] = eligible[j];
                eligible[j] = tmp;
            }

            for (int i = 0; i < eligible.Count && _draftChoices.Count < 3; i++)
                _draftChoices.Add(eligible[i]);

            // Always pad to 3 floorplan cards with Solitary Confinement true dead-ends whenever < 3 rooms remain!
            while (_draftChoices.Count < 3)
                _draftChoices.Add(SolitaryConfinementDef);
        }

        private void CommitDraftChoice(int choiceIdx, float overrideYaw = -1f)
        {
            if (choiceIdx < 0 || choiceIdx >= _draftChoices.Count) return;

            var def = _draftChoices[choiceIdx];
            int tc = _draftTargetCol;
            int tr = _draftTargetRow;
            int entryFromDir = OppositeDir(_draftDir);

            ResolveBestOrientation(def.Shape, tc, tr, entryFromDir, out float yaw, out bool[] openDirs);
            if (overrideYaw >= 0f)
            {
                int rot = ((Mathf.RoundToInt(overrideYaw / 90f) % 4) + 4) % 4;
                var baseDirs = GetBaseOpenings(def.Shape);
                var rotated = new bool[4];
                for (int d = 0; d < 4; d++) rotated[(d + rot) % 4] = baseDirs[d];
                if (rotated[entryFromDir])
                {
                    yaw = rot * 90f;
                    openDirs = rotated;
                }
            }

            // Spawn the new chamber
            SpawnTile(tc, tr, def, yaw, openDirs);
            if (def != null)
            {
                string canonical = (def.EngineAliases != null && def.EngineAliases.Length > 0)
                    ? def.EngineAliases[0]
                    : def.DisplayName;
                ExpansionSaveState.RecordDraftedExpansionRoom(canonical);
            }

#if INCLUDE_WIP_B2
            // Latch Vestibule wing shutter open for today when drafting into (0, 0) or (2, 0)
            if (tr == 0 && (tc == 0 || tc == 2))
                Rooms.OrindianVestibuleLogic.NotifyWingDraftedToday(isEastWing: tc == 2);
#endif

            // Remove the doorway barrier we drafted through and any touching neighbor barriers
            RemoveDoorBarrier(_draftFromCol, _draftFromRow, _draftDir);
            for (int d = 0; d < 4; d++)
            {
                if (!openDirs[d]) continue;
                int nc = tc + DirDx(d);
                int nr = tr + DirDz(d);
                if (InBounds(nc, nr) && _tiles[nc, nr] != null)
                {
                    RemoveDoorBarrier(nc, nr, OppositeDir(d));
                }
            }

            if (def.Unique)
                _draftedUniqueIds.Add(def.Id);

            // Refresh any remaining doorways across drafted tiles in case pool just emptied
            for (int c = 0; c < GridCols; c++)
                for (int r = 0; r < GridRows; r++)
                    if (_tiles[c, r] != null)
                        RefreshDoorBulkheadsForTileInternal(c, r);

            if (!string.IsNullOrEmpty(def.BonusCounter) && def.BonusAmount != 0)
            {
                GameBridge.Give(def.BonusCounter, def.BonusAmount, sound: true);
            }

            CloseDraftModal();
            Physics.SyncTransforms();
        }

        private void CloseDraftModal()
        {
            bool wasTableOpen = false;
#if INCLUDE_WIP_B2
            wasTableOpen = _draftTableUi.IsOpen;
            if (wasTableOpen)
                _draftTableUi.ForceClose();
#endif
            if (!_draftModalOpen) return;
            _draftModalOpen = false;
            if (!wasTableOpen)
                NativeBlueprintUi.CloseActiveModal();
        }

        private void OpenPlaqueModal(OrindianRoomDef def)
        {
            if (def == null || string.IsNullOrWhiteSpace(def.PlaqueBody)) return;
            string docName = "CotR_OrindiaPlaque_" + (def.Id ?? "inscription");
            string title = def.PlaqueTitle ?? "Orindian Inscription";
            string body = def.PlaqueBody;
            string[] pages = { $"ORINDIAN CASTLE - CARVED INSCRIPTION\n{title}\n\n{body}" };

            var uiDoc = World.NativeDocumentHelper.CreateMultiPageLetter(
                docName,
                pages,
                includeLetterheadOnPage1: false,
                envelopeCoverText: null,
                hideEnvelopeStamp: true,
                preferredFontHint: "typewriter",
                fontSizeScale: 0.96f,
                paperTint: new Color(0.84f, 0.85f, 0.88f, 1f),
                inkColor: new Color(0.11f, 0.13f, 0.17f, 1f));

            if (uiDoc == null || !World.NativeDocumentHelper.OpenVirtualDocument(docName, closeBlueprintMenuFirst: true))
                ExpansionCore.Log.Warning($"[OrindianCastleGrid] Could not open native 3D plaque document '{docName}'.");
        }

        private void ClosePlaqueModal()
        {
            if (!_plaqueModalOpen) return;
            _plaqueModalOpen = false;
            NativeBlueprintUi.CloseActiveModal();
        }

        // --------------------------------------------------------------------
        // Tile Spawning: Real BluePrinceRooms Template OR Vaulted Obsidian Fallback
        // --------------------------------------------------------------------
        private void SpawnTile(int col, int row, OrindianRoomDef def, float yaw, bool[] openDirs)
        {
            Vector3 center = TileWorldCenter(col, row);
            var tile = new TileInstance
            {
                Col = col,
                Row = row,
                Def = def,
                Yaw = yaw,
                OpenDirs = openDirs
            };

            GameObject customInstance = TryInstantiateCustomTemplate(def, center, yaw, _castleRoot.transform);
            if (customInstance != null)
            {
                tile.Root = customInstance;
                tile.IsCustomTemplate = true;
                EnsureCustomTemplateFloorSafety(customInstance.transform);

                // Only attach lore plaque position / clickable trigger for rooms that actually define PlaqueBody
                // (Effigy Chamber is handled directly by EffigyRitual's central altar)
                if (!string.IsNullOrWhiteSpace(def.PlaqueBody) &&
                    !string.Equals(def.Id, "effigy_chamber", StringComparison.OrdinalIgnoreCase))
                {
                    tile.PlaquePos = AttachCustomTemplateLoreTrigger(customInstance.transform, def.Id, col, row, center);
#if INCLUDE_WIP_B2
                    B2RoomTorchFxController.AttachToRoom(def.Id, customInstance.transform);
#endif
                }
                else
                {
                    tile.PlaquePos = Vector3.zero;
                }
                ExpansionCore.DebugInfo($"[OrindianCastleGrid] Instantiated custom BluePrinceRooms template for '{def.DisplayName}' at ({col},{row}) worldYaw={yaw}.");
            }
            else
            {
                tile.Root = BuildProceduralVaultedChamber(tile, center);
            }

            // Place sculpted cel-shaded Orindian Castle Doors in UNROTATED world space on every undrafted open edge,
            // and seal out-of-bounds / mismatched-neighbor custom-template doorway cutouts with solid lit masonry!
            for (int d = 0; d < 4; d++)
            {
                if (!openDirs[d]) continue;
                int nc = col + DirDx(d);
                int nr = row + DirDz(d);
                bool isMainGateThreshold = (col == 1 && row == 0 && d == DirSouth);
                if (!InBounds(nc, nr))
                {
                    if (tile.IsCustomTemplate && !isMainGateThreshold && tile.Root != null)
                        SpawnCustomDoorwayMasonrySeal(center, d, tile.Root.transform);
                    continue;
                }
                if (_tiles[nc, nr] != null)
                {
                    if (tile.IsCustomTemplate && !_tiles[nc, nr].OpenDirs[OppositeDir(d)] && tile.Root != null)
                        SpawnCustomDoorwayMasonrySeal(center, d, tile.Root.transform);
                    continue;
                }

                tile.DoorBarriers[d] = CreateDoorBarrier(col, row, d, center);
            }

            _tiles[col, row] = tile;

#if INCLUDE_WIP_B2
            if (string.Equals(def.Id, "orindian_vestibule", StringComparison.OrdinalIgnoreCase) && tile.Root != null)
            {
                Rooms.OrindianVestibuleLogic.RegisterVestibuleInstance(tile.Root.transform, isB2: true);
            }

            if (string.Equals(def.Id, "the_cells", StringComparison.OrdinalIgnoreCase) && tile.Root != null)
            {
                // Compute rotation-safe local bitmask of undrafted in-bounds onward B2 exits (NEVER blocks entry door!)
                int rotSteps = ((Mathf.RoundToInt(yaw / 90f) % 4) + 4) % 4;
                int barredLocalMask = 0;
                for (int d = 0; d < 4; d++)
                {
                    if (!openDirs[d]) continue;
                    int nc = col + DirDx(d);
                    int nr = row + DirDz(d);
                    if (!InBounds(nc, nr) || _tiles[nc, nr] != null) continue;
                    int localDir = ((d - rotSteps) % 4 + 4) % 4;
                    if (localDir == 1 || localDir == 2 || localDir == 3)
                        barredLocalMask |= (1 << localDir);
                }
                Rooms.TheCellsLogic.RegisterCellsInstance(tile.Root.transform, isB2: true, col, row, barredLocalMask);
            }

            if (string.Equals(def.Id, "the_oubliette", StringComparison.OrdinalIgnoreCase) && tile.Root != null)
            {
                Rooms.TheOublietteLogic.RegisterOublietteInstance(tile.Root.transform, isB2: true);
            }

            if (string.Equals(def.Id, "torch_gallery", StringComparison.OrdinalIgnoreCase) && tile.Root != null)
            {
                Rooms.TorchGalleryLogic.RegisterTorchGalleryInstance(tile.Root.transform, isB2: true);
            }

            if (string.Equals(def.Id, "royal_crypt", StringComparison.OrdinalIgnoreCase) && tile.Root != null)
            {
                Rooms.RoyalCryptLogic.RegisterRoyalCryptInstance(tile.Root.transform, isB2: true);
            }
#endif

            if (string.Equals(def.Id, "effigy_chamber", StringComparison.OrdinalIgnoreCase))
            {
                EffigyChamberRoot = tile.Root.transform;
                EffigyAltarPosition = center + new Vector3(0f, 0f, 0f);
            }
        }

        private static Vector3 AttachCustomTemplateLoreTrigger(Transform roomRoot, string defId, int col, int row, Vector3 tileCenter)
        {
            if (roomRoot == null) return Vector3.zero;
            Transform cullable = roomRoot.Find("_CULLABLE") ?? roomRoot;

            // Locate the authored focal lore prop for each B2 custom room template
            Transform propTf = null;
            Vector3 minSize = new Vector3(0.75f, 0.90f, 0.75f);
            if (string.Equals(defId, "kings_chamber", StringComparison.OrdinalIgnoreCase))
            {
                propTf = cullable.Find("Custom decree_lectern") ?? GameBridge.FindDeep(cullable, "decree_lectern");
                minSize = new Vector3(0.85f, 1.35f, 0.85f);
            }
            else if (string.Equals(defId, "sunken_aqueduct", StringComparison.OrdinalIgnoreCase))
            {
                propTf = cullable.Find("Vanilla Open Book - Middle")
                    ?? cullable.Find("Open Book - Middle")
                    ?? GameBridge.FindDeep(cullable, "Open Book");
                minSize = new Vector3(0.55f, 0.55f, 0.55f);
            }

            Vector3 worldCenter = tileCenter + new Vector3(0f, 1.15f, 0f);
            Vector3 boxSize = minSize;

            if (propTf != null)
            {
                var rends = propTf.GetComponentsInChildren<Renderer>(true);
                bool hasBounds = false;
                Bounds b = default;
                for (int i = 0; i < rends.Length; i++)
                {
                    var r = rends[i];
                    if (r == null || r.name.StartsWith("OUT_", StringComparison.OrdinalIgnoreCase) ||
                        r.name.StartsWith("INK_", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!hasBounds) { b = r.bounds; hasBounds = true; }
                    else b.Encapsulate(r.bounds);
                }

                if (hasBounds)
                {
                    worldCenter = b.center;
                    boxSize = new Vector3(
                        Mathf.Max(b.size.x + 0.16f, minSize.x),
                        Mathf.Max(b.size.y + 0.18f, minSize.y),
                        Mathf.Max(b.size.z + 0.16f, minSize.z));
                }
                else
                {
                    worldCenter = propTf.position + Vector3.up * 0.45f;
                }
            }

            var triggerGo = new GameObject($"{PlaqueTagPrefix}{col}_{row}");
            triggerGo.transform.SetParent(roomRoot, false);
            triggerGo.transform.position = worldCenter;
            triggerGo.transform.rotation = Quaternion.identity;
            var box = triggerGo.AddComponent<BoxCollider>();
            box.size = boxSize;
            box.isTrigger = true;
            return worldCenter;
        }

        private static GameObject TryInstantiateCustomTemplate(OrindianRoomDef def, Vector3 worldPos, float yaw, Transform parent)
        {
            if (def.EngineAliases == null || def.EngineAliases.Length == 0) return null;

            GameObject templatePrefab = null;

            // 1. Query BluePrinceRooms.RoomRegistry.ByEngine(alias) via cached reflection
            if (!_roomRegistryLookedUp)
            {
                _roomRegistryLookedUp = true;
                try
                {
                    var regType = typeof(CustomRoom).Assembly.GetType("BluePrinceRooms.RoomRegistry");
                    _byEngineMethod = regType?.GetMethod("ByEngine", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                }
                catch (Exception ex)
                {
                    ExpansionCore.DebugInfo($"[OrindianCastleGrid] RoomRegistry reflection note: {ex.Message}");
                }
            }

            if (_byEngineMethod != null)
            {
                for (int i = 0; i < def.EngineAliases.Length; i++)
                {
                    try
                    {
                        var room = _byEngineMethod.Invoke(null, new object[] { def.EngineAliases[i] }) as CustomRoom;
                        if (room != null && room.Template != null)
                        {
                            templatePrefab = room.Template;
                            break;
                        }
                    }
                    catch { /* keep checking aliases */ }
                }
            }

            // 2. Fallback: look directly under BluePrinceRooms Templates holder by TemplatePrefix
            if (templatePrefab == null)
            {
                for (int i = 0; i < def.EngineAliases.Length; i++)
                {
                    string alias = def.EngineAliases[i];
                    string cotrName = "CotR " + alias;
                    string defName = CustomRoom.TemplatePrefix + alias;
                    var found = GameBridge.Find<Transform>(t =>
                        string.Equals(t.name, cotrName, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(t.name, defName, StringComparison.OrdinalIgnoreCase));
                    if (found != null)
                    {
                        templatePrefab = found.gameObject;
                        break;
                    }
                }
            }

            if (templatePrefab == null) return null;

            // Verified directly against all 7 Orindian custom room `walls.obj` meshes after ObjModelLoader's Z-mirror:
            // Unity-local South = -Z, North = +Z, East = +X, West = -X -> matches world space 1:1 at `yaw` (ZERO +180 offset!).
            float templateYaw = ((yaw % 360f) + 360f) % 360f;
            var inst = Object.Instantiate(templatePrefab, worldPos, Quaternion.Euler(0f, templateYaw, 0f), parent);
            inst.name = $"CotR_OrindianTile_{def.Id}";
            inst.SetActive(true);

            var cull = inst.transform.Find("_CULLABLE");
            if (cull != null)
            {
                cull.gameObject.SetActive(true);
                // Ensure custom room lights illuminate cleanly inside B2 even without Manor LIGHTS FSM
                var lights = cull.GetComponentsInChildren<Light>(true);
                for (int i = 0; i < lights.Length; i++)
                {
                    var l = lights[i];
                    if (l == null) continue;
                    if (l.gameObject.name.StartsWith("Custom ", StringComparison.Ordinal))
                    {
                        l.enabled = true;
                        l.cullingMask = ~0;
                    }
                    else
                    {
                        l.enabled = false;
                        l.intensity = 0f;
                    }
                }
            }

            var cols = inst.transform.Find("_COLLIDERS");
            if (cols != null) cols.gameObject.SetActive(true);

            // CRITICAL: Strip ALL vanilla DoorBuilder doors & PlayMaker drafting FSMs so B2 doorways NEVER
            // trigger Blue Prince's vanilla Manor draft pool or spawn vanilla rooms in Manor corners!
            var gameplay = inst.transform.Find("_GAMEPLAY");
            if (gameplay != null)
            {
                var vanillaDoors = gameplay.Find("_DOORS");
                if (vanillaDoors != null) Object.Destroy(vanillaDoors.gameObject);

                var deadEnds = gameplay.Find("DeadEnds");
                if (deadEnds != null) Object.Destroy(deadEnds.gameObject);

                var fsms = gameplay.GetComponentsInChildren<PlayMakerFSM>(true);
                for (int i = 0; i < fsms.Length; i++)
                    if (fsms[i] != null) Object.Destroy(fsms[i]);
            }

            // Also strip any root PlayMakerFSMs / Room grid registration components that assume Manor coordinates
            var rootFsms = inst.GetComponents<PlayMakerFSM>();
            for (int i = 0; i < rootFsms.Length; i++)
                if (rootFsms[i] != null) Object.Destroy(rootFsms[i]);

            return inst;
        }

        private static void EnsureCustomTemplateFloorSafety(Transform roomRoot)
        {
            if (roomRoot == null) return;
            // Solid floor slab with top flush at localY = 0.00m and slight margin across doorways
            var safety = new GameObject("CotR_SafetyFloorCollider");
            safety.transform.SetParent(roomRoot, false);
            safety.transform.localPosition = new Vector3(0f, -0.25f, 0f);
            var box = safety.AddComponent<BoxCollider>();
            box.size = new Vector3(TileSize + 0.6f, 0.50f, TileSize + 0.6f);
        }

        private GameObject BuildProceduralVaultedChamber(TileInstance tile, Vector3 worldCenter)
        {
            EnsureMaterials();

            var root = new GameObject($"CotR_OrindianChamber_{tile.Col}_{tile.Row}_{tile.Def.Id}");
            root.transform.SetParent(_castleRoot.transform, false);
            root.transform.position = worldCenter;

            // 1. Solid dark-basalt floor slab (top at localY = 0)
            CreateBox("Floor", root.transform, new Vector3(0f, -0.20f, 0f), new Vector3(TileSize, 0.40f, TileSize), _floorMat, withCollider: true);

            // Subtle raised inner stone border inlay
            CreateBox("FloorInlay", root.transform, new Vector3(0f, 0.01f, 0f), new Vector3(6.4f, 0.02f, 6.4f), _inlayMat, withCollider: false);

            // 2. Coffered dark-slate ceiling slab + cross-beams
            CreateBox("Ceiling", root.transform, new Vector3(0f, 4.45f, 0f), new Vector3(TileSize, 0.30f, TileSize), _ceilingMat, withCollider: true);
            CreateBox("BeamNS", root.transform, new Vector3(0f, 4.18f, 0f), new Vector3(0.42f, 0.32f, TileSize - 0.4f), _pillarMat, withCollider: false);
            CreateBox("BeamEW", root.transform, new Vector3(0f, 4.18f, 0f), new Vector3(TileSize - 0.4f, 0.32f, 0.42f), _pillarMat, withCollider: false);

            // 3. Four corner architectural pillars
            float pOff = 4.45f;
            CreateBox("Pillar_NE", root.transform, new Vector3(pOff, 2.2f, pOff), new Vector3(0.65f, 4.4f, 0.65f), _pillarMat, withCollider: true);
            CreateBox("Pillar_NW", root.transform, new Vector3(-pOff, 2.2f, pOff), new Vector3(0.65f, 4.4f, 0.65f), _pillarMat, withCollider: true);
            CreateBox("Pillar_SE", root.transform, new Vector3(pOff, 2.2f, -pOff), new Vector3(0.65f, 4.4f, 0.65f), _pillarMat, withCollider: true);
            CreateBox("Pillar_SW", root.transform, new Vector3(-pOff, 2.2f, -pOff), new Vector3(0.65f, 4.4f, 0.65f), _pillarMat, withCollider: true);

            // 4. Four perimeter walls (either solid basalt or walkable arched doorway opening)
            for (int d = 0; d < 4; d++)
            {
                bool shouldBeOpen = tile.OpenDirs[d];
                int nc = tile.Col + DirDx(d);
                int nr = tile.Row + DirDz(d);
                bool isMainGateThreshold = (tile.Col == 1 && tile.Row == 0 && d == DirSouth);
                if (!InBounds(nc, nr) && !isMainGateThreshold)
                    shouldBeOpen = false;
                else if (InBounds(nc, nr) && _tiles[nc, nr] != null && !_tiles[nc, nr].OpenDirs[OppositeDir(d)])
                    shouldBeOpen = false;

                BuildWallSide(root.transform, d, shouldBeOpen);
            }

            // 5. Dim atmospheric wall torch lighting (total room intensity ~1.7 <= 3.0, zero harsh shadows)
            Color torchCol = string.Equals(tile.Def.Id, "effigy_chamber", StringComparison.OrdinalIgnoreCase)
                ? new Color(0.56f, 0.68f, 1.0f, 1f)
                : new Color(0.95f, 0.66f, 0.38f, 1f);

            SpawnSconce(root.transform, new Vector3(-3.8f, 2.55f, 0f), torchCol, 0.85f);
            SpawnSconce(root.transform, new Vector3(3.8f, 2.55f, 0f), torchCol, 0.85f);

            // 6. Thematic room centerpiece & lore plaque
            BuildRoomCenterpiece(root.transform, tile.Def);

            if (!string.IsNullOrEmpty(tile.Def.PlaqueTitle))
            {
                var master = World.TravelMementoDisplay.FindNativeMaterial(null, "Bequest__MasterMaterial");
                var outline = World.TravelMementoDisplay.FindNativeMaterial(null, "Outline");
                Vector3 plaqueLocal = new Vector3(3.6f, 0.0f, 3.6f);
                var plaque = World.TravelMementoDisplay.SpawnSculptedPropLocal(
                    $"{PlaqueTagPrefix}{tile.Col}_{tile.Row}",
                    "BluePrinceExpansion.Props.orindian_lore_plaque.obj",
                    root.transform,
                    plaqueLocal,
                    Quaternion.Euler(0f, -135f, 0f),
                    master,
                    outline,
                    outlineThickness: 0.0045f,
                    colliderSize: new Vector3(0.84f, 1.65f, 0.42f),
                    colliderCenter: new Vector3(0f, 0.82f, 0f));
                if (plaque != null)
                {
                    var pCol = plaque.GetComponent<BoxCollider>();
                    if (pCol != null) pCol.isTrigger = false;
                }
                tile.PlaquePos = worldCenter + new Vector3(3.6f, 1.25f, 3.6f);
            }

            return root;
        }

        private void BuildWallSide(Transform parent, int dir, bool hasDoorOpening)
        {
            const float wallH = 4.4f;
            const float wallT = 0.30f;
            const float edge = 4.85f;
            const float doorW = 2.8f;
            const float doorH = 3.2f;

            bool northSouth = (dir == DirNorth || dir == DirSouth);
            float sign = (dir == DirNorth || dir == DirEast) ? 1f : -1f;

            if (!hasDoorOpening)
            {
                Vector3 pos = northSouth ? new Vector3(0f, wallH * 0.5f, sign * edge) : new Vector3(sign * edge, wallH * 0.5f, 0f);
                Vector3 sz = northSouth ? new Vector3(TileSize, wallH, wallT) : new Vector3(wallT, wallH, TileSize);
                CreateBox($"Wall_{DirName(dir)}", parent, pos, sz, _wallMat, withCollider: true);
                return;
            }

            // Left segment, right segment, and top lintel around walkable 2.8m x 3.2m opening
            float sideW = (TileSize - doorW) * 0.5f; // 3.6m
            float sideOff = (doorW + sideW) * 0.5f;  // 3.2m
            float lintelH = wallH - doorH;           // 1.2m

            if (northSouth)
            {
                CreateBox($"Wall_{DirName(dir)}_L", parent, new Vector3(-sideOff, wallH * 0.5f, sign * edge), new Vector3(sideW, wallH, wallT), _wallMat, withCollider: true);
                CreateBox($"Wall_{DirName(dir)}_R", parent, new Vector3(sideOff, wallH * 0.5f, sign * edge), new Vector3(sideW, wallH, wallT), _wallMat, withCollider: true);
                CreateBox($"Wall_{DirName(dir)}_Top", parent, new Vector3(0f, doorH + lintelH * 0.5f, sign * edge), new Vector3(doorW, lintelH, wallT), _wallMat, withCollider: true);
            }
            else
            {
                CreateBox($"Wall_{DirName(dir)}_L", parent, new Vector3(sign * edge, wallH * 0.5f, -sideOff), new Vector3(wallT, wallH, sideW), _wallMat, withCollider: true);
                CreateBox($"Wall_{DirName(dir)}_R", parent, new Vector3(sign * edge, wallH * 0.5f, sideOff), new Vector3(wallT, wallH, sideW), _wallMat, withCollider: true);
                CreateBox($"Wall_{DirName(dir)}_Top", parent, new Vector3(sign * edge, doorH + lintelH * 0.5f, 0f), new Vector3(wallT, lintelH, doorW), _wallMat, withCollider: true);
            }
        }

        /// <summary>
        /// Plugs an out-of-bounds or solid-neighbor doorway cutout on a custom BluePrinceRooms B2 template
        /// with solid cel-shaded stone masonry matching the room's wall material so players never see or walk
        /// into the black B2 void.
        /// </summary>
        private void SpawnCustomDoorwayMasonrySeal(Vector3 tileCenter, int worldDir, Transform tileRoot)
        {
            if (tileRoot == null) return;
            bool northSouth = (worldDir == DirNorth || worldDir == DirSouth);
            float sign = (worldDir == DirNorth || worldDir == DirEast) ? 1f : -1f;
            float offset = 4.92f;

            Vector3 worldPos = northSouth
                ? new Vector3(tileCenter.x, tileCenter.y + 1.62f, tileCenter.z + sign * offset)
                : new Vector3(tileCenter.x + sign * offset, tileCenter.y + 1.62f, tileCenter.z);
            Vector3 worldScale = northSouth
                ? new Vector3(2.45f, 3.24f, 0.34f)
                : new Vector3(0.34f, 3.24f, 2.45f);

            Material sealMat = _wallMat;
            try
            {
                var cull = tileRoot.Find("_CULLABLE");
                var wallsVis = cull != null ? cull.Find("Custom walls") : null;
                var wallsMr = wallsVis != null ? wallsVis.GetComponent<MeshRenderer>() : null;
                if (wallsMr != null && wallsMr.sharedMaterial != null)
                    sealMat = wallsMr.sharedMaterial;
            }
            catch { }

            var plug = GameObject.CreatePrimitive(PrimitiveType.Cube);
            plug.name = $"CotR_MasonrySeal_{DirName(worldDir)}";
            plug.transform.position = worldPos;
            plug.transform.rotation = Quaternion.identity;
            plug.transform.localScale = worldScale;
            plug.transform.SetParent(tileRoot, worldPositionStays: true);
            var mr = plug.GetComponent<MeshRenderer>();
            if (mr != null && sealMat != null)
                mr.sharedMaterial = sealMat;
        }

        /// <summary>
        /// Spawns a sculpted cel-shaded 3D Orindian Castle Door (`orindian_castle_door.obj`) at the EXACT
        /// world-space tile edge under unrotated `_castleDoorsRoot` so doorway visuals & clicks always align 1:1!
        /// </summary>
        private GameObject CreateDoorBarrier(int fromCol, int fromRow, int dir, Vector3 fromCenter)
        {
            bool northSouth = (dir == DirNorth || dir == DirSouth);
            float sign = (dir == DirNorth || dir == DirEast) ? 1f : -1f;
            float offset = 4.94f;

            Vector3 worldPos = northSouth
                ? new Vector3(fromCenter.x, fromCenter.y, fromCenter.z + sign * offset)
                : new Vector3(fromCenter.x + sign * offset, fromCenter.y, fromCenter.z);
            Quaternion worldRot = northSouth ? Quaternion.identity : Quaternion.Euler(0f, 90f, 0f);

            Transform parent = _castleDoorsRoot != null ? _castleDoorsRoot : _castleRoot.transform;
            var master = World.TravelMementoDisplay.FindNativeMaterial(null, "Bequest__MasterMaterial");
            var outline = World.TravelMementoDisplay.FindNativeMaterial(null, "Outline");

            Vector3 localPos = parent.InverseTransformPoint(worldPos);
            Quaternion localRot = Quaternion.Inverse(parent.rotation) * worldRot;
            var door = World.TravelMementoDisplay.SpawnSculptedPropLocal(
                $"{DoorTagPrefix}{fromCol}_{fromRow}_{dir}",
                DoorObjResource,
                parent,
                localPos,
                localRot,
                master,
                outline,
                outlineThickness: 0.008f,
                colliderSize: Vector3.zero,
                colliderCenter: Vector3.zero);

            if (door == null)
            {
                EnsureMaterials();
                door = CreateBox($"{DoorTagPrefix}{fromCol}_{fromRow}_{dir}", parent, worldPos - parent.position + Vector3.up * 1.6f,
                    northSouth ? new Vector3(2.8f, 3.2f, 0.24f) : new Vector3(0.24f, 3.2f, 2.8f), _doorBarrierMat, withCollider: true);
                return door;
            }

            // Solid door collider blocking passage until drafted AND accepting crosshair clicks
            var col = door.AddComponent<BoxCollider>();
            col.center = new Vector3(0f, 1.60f, 0f);
            col.size = new Vector3(2.82f, 3.20f, 0.44f);
            col.isTrigger = false;

            // If 0 eligible unlocked Blackprints remain for the target tile, bolt an Unexcavated Iron Bulkhead seal across the door!
            int tc = fromCol + DirDx(dir);
            int tr = fromRow + DirDz(dir);
            if (!(fromCol == 1 && fromRow == -1 && dir == DirNorth) && !HasEligibleDraftChoices(tc, tr))
            {
                AttachUnexcavatedBulkheadSeal(door.transform);
            }

            return door;
        }

        private void AttachUnexcavatedBulkheadSeal(Transform doorRoot)
        {
            if (doorRoot == null || doorRoot.Find("CotR_UnexcavatedSeal") != null) return;
            var master = World.TravelMementoDisplay.FindNativeMaterial(null, "Bequest__MasterMaterial");
            var outline = World.TravelMementoDisplay.FindNativeMaterial(null, "Outline");
            World.TravelMementoDisplay.SpawnSculptedPropLocal(
                "CotR_UnexcavatedSeal",
                "BluePrinceExpansion.Props.orindian_unexcavated_seal.obj",
                doorRoot,
                new Vector3(0f, 1.48f, 0f),
                Quaternion.identity,
                master,
                outline,
                outlineThickness: 0.0055f,
                colliderSize: Vector3.zero,
                colliderCenter: Vector3.zero);
        }

        private void RemoveDoorBarrier(int col, int row, int dir)
        {
            // Handle the Main Castle Door leading from the Ruins Approach (1, -1) into tile (1, 0)
            if (col == 1 && row == -1 && dir == DirNorth)
            {
                if (_mainGateDoor != null)
                {
                    StartRetractDoorBarrier(_mainGateDoor);
                    _mainGateDoor = null;
                }
                return;
            }

            if (!InBounds(col, row)) return;
            var tile = _tiles[col, row];
            if (tile == null) return;
            if (tile.DoorBarriers[dir] != null)
            {
                StartRetractDoorBarrier(tile.DoorBarriers[dir]);
                tile.DoorBarriers[dir] = null;
            }
        }

        private void StartRetractDoorBarrier(GameObject doorGo)
        {
            if (doorGo == null) return;
            // Immediately disable colliders & rename off DoorTagPrefix so player walks straight through & raycasts ignore it
            doorGo.name = "CotR_RetractingDoor";
            var cols = doorGo.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++)
            {
                if (cols[i] != null) cols[i].enabled = false;
            }
            Vector3 startPos = doorGo.transform.position;
            World.ExpansionAudioService.PlayOneShot3D("Antechamber Door 1", startPos + Vector3.up * 1.4f, 0.62f, 0.92f, 18f, World.MixerBus.BackgroundFx);
            _retractingDoors.Add(new RetractingDoorAnim
            {
                DoorGo = doorGo,
                StartPos = startPos,
                Elapsed = 0f,
                Duration = 0.85f
            });
        }

        private void BuildRoomCenterpiece(Transform parent, OrindianRoomDef def)
        {
            switch (def.Id)
            {
                case "effigy_chamber":
                    // Stepped circular obsidian dais (EffigyRitual spawns the glowing Effigy Seal & Altar atop this!)
                    CreateBox("DaisBase", parent, new Vector3(0f, 0.14f, 0f), new Vector3(3.4f, 0.28f, 3.4f), _pillarMat, withCollider: true);
                    CreateBox("DaisTop", parent, new Vector3(0f, 0.34f, 0f), new Vector3(2.2f, 0.16f, 2.2f), _propDarkMat, withCollider: true);
                    break;
                case "royal_crypt":
                    CreateBox("SarcophagusBase", parent, new Vector3(0f, 0.45f, 0f), new Vector3(1.4f, 0.90f, 2.6f), _propDarkMat, withCollider: true);
                    CreateBox("SarcophagusLid", parent, new Vector3(0f, 0.98f, 0f), new Vector3(1.52f, 0.16f, 2.72f), _pillarMat, withCollider: true);
                    break;
                case "kings_chamber":
                    CreateBox("WarTable", parent, new Vector3(0f, 0.46f, 0f), new Vector3(2.4f, 0.92f, 1.5f), _propDarkMat, withCollider: true);
                    CreateBox("MapInlay", parent, new Vector3(0f, 0.94f, 0f), new Vector3(2.1f, 0.04f, 1.2f), _propAccentMat, withCollider: false);
                    break;
                case "sunken_aqueduct":
                    CreateBox("CanalBorderL", parent, new Vector3(-1.35f, 0.28f, 0f), new Vector3(0.24f, 0.56f, 6.2f), _pillarMat, withCollider: true);
                    CreateBox("CanalBorderR", parent, new Vector3(1.35f, 0.28f, 0f), new Vector3(0.24f, 0.56f, 6.2f), _pillarMat, withCollider: true);
                    CreateBox("DarkWaterSurface", parent, new Vector3(0f, 0.16f, 0f), new Vector3(2.46f, 0.04f, 6.0f), _doorSeamMat, withCollider: false);
                    break;
                case "the_cells":
                    for (int b = -2; b <= 2; b++)
                        CreateBox($"CellBar_{b}", parent, new Vector3(b * 0.42f, 1.5f, 2.6f), new Vector3(0.08f, 3.0f, 0.08f), _propDarkMat, withCollider: true);
                    break;
                case "the_oubliette":
                    CreateBox("GrateRim", parent, new Vector3(0f, 0.12f, 0f), new Vector3(2.4f, 0.24f, 2.4f), _pillarMat, withCollider: true);
                    CreateBox("PitDarkness", parent, new Vector3(0f, 0.25f, 0f), new Vector3(1.9f, 0.02f, 1.9f), _propDarkMat, withCollider: false);
                    break;
                case "torch_gallery":
                    CreateBox("GalleryPedestal", parent, new Vector3(0f, 0.55f, 0f), new Vector3(0.9f, 1.1f, 0.9f), _pillarMat, withCollider: true);
                    CreateBox("GalleryFlameStone", parent, new Vector3(0f, 1.22f, 0f), new Vector3(0.45f, 0.26f, 0.45f), _propAccentMat, withCollider: false);
                    break;
            }
        }

        private void SpawnSconce(Transform parent, Vector3 localPos, Color lightColor, float intensity)
        {
            CreateBox("SconceBracket", parent, localPos + new Vector3(0f, -0.18f, 0f), new Vector3(0.16f, 0.36f, 0.16f), _propDarkMat, withCollider: false);
            var lightGo = new GameObject("TorchLight");
            lightGo.transform.SetParent(parent, false);
            lightGo.transform.localPosition = localPos;
            var pt = lightGo.AddComponent<Light>();
            pt.type = LightType.Point;
            pt.color = lightColor;
            pt.range = 10.5f;
            pt.intensity = intensity;
            pt.shadows = LightShadows.None;
        }

        private static GameObject CreateBox(string name, Transform parent, Vector3 localPos, Vector3 localScale, Material mat, bool withCollider)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = localScale;
            var col = go.GetComponent<Collider>();
            if (!withCollider && col != null) Object.Destroy(col);
            var mr = go.GetComponent<MeshRenderer>();
            if (mr != null && mat != null) mr.sharedMaterial = mat;
            return go;
        }

        // --------------------------------------------------------------------
        // Room Rotation & Connectivity Math
        // --------------------------------------------------------------------
        private void ResolveBestOrientation(RoomShapeKind shape, int col, int row, int mustOpenDir, out float bestYaw, out bool[] bestOpen)
        {
            bestYaw = 0f;
            bestOpen = new bool[4];
            bestOpen[mustOpenDir] = true;

            int bestScore = int.MinValue;
            for (int rot = 0; rot < 4; rot++)
            {
                var dirs = GetBaseOpenings(shape);
                var rotated = new bool[4];
                for (int d = 0; d < 4; d++)
                    rotated[(d + rot) % 4] = dirs[d];

                if (!rotated[mustOpenDir]) continue;

                // Prefer orientations whose other openings point into valid undrafted interior tiles
                int score = 0;
                for (int d = 0; d < 4; d++)
                {
                    if (!rotated[d]) continue;
                    int nc = col + DirDx(d);
                    int nr = row + DirDz(d);
                    if (!InBounds(nc, nr)) score -= 4;
                    else if (_tiles[nc, nr] == null) score += 3;
                    else if (_tiles[nc, nr].OpenDirs[OppositeDir(d)]) score += 2;
                    else score -= 1;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    bestYaw = rot * 90f;
                    bestOpen = rotated;
                }
            }
        }

        private static bool[] GetBaseOpenings(RoomShapeKind shape)
        {
            // Order: [0]=North, [1]=East, [2]=South, [3]=West
            // Matches BluePrinceRooms VALID_SHAPES: deadend=S, straight=NS, corner=SW, t=ESW, fourway=NESW
            return shape switch
            {
                RoomShapeKind.DeadEnd => new[] { false, false, true, false },
                RoomShapeKind.Straight => new[] { true, false, true, false },
                RoomShapeKind.LTurn => new[] { false, false, true, true },
                RoomShapeKind.TShape => new[] { false, true, true, true },
                RoomShapeKind.FourWay => new[] { true, true, true, true },
                _ => new[] { false, false, true, false }
            };
        }

        private void DestroyCastleHierarchy()
        {
            for (int i = 0; i < _retractingDoors.Count; i++)
            {
                if (_retractingDoors[i]?.DoorGo != null)
                    Object.Destroy(_retractingDoors[i].DoorGo);
            }
            _retractingDoors.Clear();
            if (_castleRoot != null)
            {
                Object.Destroy(_castleRoot);
                _castleRoot = null;
            }
            _castleDoorsRoot = null;
            _approachRoot = null;
            _castleVistaRoot = null;
            _mainGateDoor = null;
            _mainGateImpoundBand = null;
            _mainGateWipBoardUp = null;
            _cavernMainFilter = null;
            _cavernHullFilter = null;
            _clonedElevatorCab = null;
            _clonedDoor1 = null;
            _clonedDoor2 = null;

            // Release the heavy 4.02 MB cavern meshes on day reset so RAM/VRAM stays clean until next descent
            if (_propMeshCache.TryGetValue(CavernApproachObjResource, out var cavern) && cavern != null)
            {
                if (cavern.MainMesh != null) Object.Destroy(cavern.MainMesh);
                if (cavern.HullMesh != null) Object.Destroy(cavern.HullMesh);
                _propMeshCache.Remove(CavernApproachObjResource);
            }

            for (int c = 0; c < GridCols; c++)
                for (int r = 0; r < GridRows; r++)
                    _tiles[c, r] = null;
            _draftedUniqueIds.Clear();
        }

        private static void WarpPlayerSafely(Vector3 targetPos, bool setFacingYaw = false, float facingYawDeg = 0f, bool keepFrozen = false)
        {
            var player = FindPlayer();
            if (player == null) return;

            Physics.SyncTransforms();
            Vector3 safePos = targetPos;
            // Raycast from chest height (+0.35m, strictly BELOW any elevator roof!) so we hit the real floorboard/pad
            if (Physics.Raycast(targetPos + Vector3.up * 0.35f, Vector3.down, out var hit, 3.5f, ~0, QueryTriggerInteraction.Ignore))
                safePos = hit.point + Vector3.up * 1.15f;

            BluePrinceFramework.Player.PlayerControlService.TeleportImmediate(
                safePos,
                facingYawDeg,
                setFacingYaw: setFacingYaw,
                keepFrozen: keepFrozen,
                forceTargetRotation: true);
        }

        // --------------------------------------------------------------------
        // Embedded Sculpted OBJ Loader + Native Bequest Cel & Outline Dressing
        // --------------------------------------------------------------------
        private static void AddInvisibleSolidBox(string name, Transform parent, Vector3 localPos, Vector3 size, Quaternion? localRot = null)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            if (localRot.HasValue) go.transform.localRotation = localRot.Value;
            var box = go.AddComponent<BoxCollider>();
            box.size = size;
            box.isTrigger = false;
        }

        private static GameObject SpawnSculptedProp(
            string goName,
            string resourceName,
            Transform parent,
            Vector3 worldPos,
            Quaternion worldRot,
            Material master,
            Material outline,
            float outlineThickness)
        {
            var data = LoadCachedPropMesh(resourceName, outlineThickness);
            return SpawnSculptedPropFromData(goName, data, parent, worldPos, worldRot, master, outline);
        }

        private static GameObject SpawnSculptedPropFromData(
            string goName,
            UploadedMeshData data,
            Transform parent,
            Vector3 worldPos,
            Quaternion worldRot,
            Material master,
            Material outline)
        {
            if (data == null || data.MainMesh == null) return null;

            var root = new GameObject(goName);
            root.transform.SetParent(parent, false);
            root.transform.position = worldPos;
            root.transform.rotation = worldRot;

            int lightLayer = LayerMask.NameToLayer("Light Layer 1");
            int noLightLayer = LayerMask.NameToLayer("NO LIGHT");

            var meshGo = new GameObject("Mesh");
            if (lightLayer >= 0) meshGo.layer = lightLayer;
            meshGo.transform.SetParent(root.transform, false);
            meshGo.AddComponent<MeshFilter>().sharedMesh = data.MainMesh;
            meshGo.AddComponent<MeshRenderer>().sharedMaterials = BuildPropMaterials(data.Groups, master, outline);

            if (data.HullMesh != null && outline != null)
            {
                var hullGo = new GameObject("OUT_Mesh");
                if (noLightLayer >= 0) hullGo.layer = noLightLayer;
                hullGo.transform.SetParent(root.transform, false);
                hullGo.AddComponent<MeshFilter>().sharedMesh = data.HullMesh;
                hullGo.AddComponent<MeshRenderer>().sharedMaterial = outline;
            }

            return root;
        }

        private static byte[] ReadEmbeddedResourceBytes(string resourceName) =>
            EmbeddedAssetLoader.ReadBytes(Assembly.GetExecutingAssembly(), resourceName);

        /// <summary>
        /// Thread-safe pure-BCL OBJ + inverted-hull parser (zero UnityEngine/Il2Cpp calls off-thread).
        /// Runs on a background Task thread during the Cliff Elevator descent so the 4.02 MB cavern OBJ causes ZERO stutter.
        /// </summary>
        private static RawMeshPayload ParseObjAndHullOffThread(byte[] rawBytes, float hullThickness)
        {
            return MeshAssetService.ParseObjPureBcl(rawBytes, new ObjParseOptions
            {
                Axis = ObjAxisConvention.NegateX,
                DefaultMaterial = "basalt_dark",
                UseFileUvs = false,
                PlanarUvScale = 0.25f,
                PlanarUvOffset = 0.5f,
                Uv2ForMaterial = curMat =>
                {
                    bool rough = curMat.Contains("basalt") || curMat.Contains("floor") || curMat.Contains("iron") ||
                                 curMat.Contains("cavern") || curMat.Contains("rock") || curMat.Contains("path") || curMat.Contains("ruin");
                    return rough ? (0.875f, 0.375f) : (0.415f, 0.375f);
                },
                HullThickness = hullThickness,
                HullQuantScale = 1000f,
                SkipOutlineGroup = g =>
                    string.Equals(g, "blackwater_sea", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(g, "cavern_void", StringComparison.OrdinalIgnoreCase),
                SkipEmptyGroups = false
            });
        }

        private static UploadedMeshData LoadCachedPropMesh(string resourceName, float hullThickness)
        {
            if (_propMeshCache.TryGetValue(resourceName, out var cached) && cached != null && cached.MainMesh != null)
                return cached;

            try
            {
                byte[] rawBytes = ReadEmbeddedResourceBytes(resourceName);
                if (rawBytes == null || rawBytes.Length == 0)
                {
                    ExpansionCore.Log.Warning($"[OrindianCastleGrid] Missing embedded OBJ '{resourceName}'.");
                    return null;
                }

                var raw = ParseObjAndHullOffThread(rawBytes, hullThickness);
                var data = MeshAssetService.UploadToUnity(resourceName, raw);
                if (data != null)
                    _propMeshCache[resourceName] = data;
                return data;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[OrindianCastleGrid] LoadCachedPropMesh('{resourceName}') failed: {ex.Message}");
                return null;
            }
        }

        private static Material[] BuildPropMaterials(List<string> groups, Material master, Material outline)
        {
            var mats = new Material[groups.Count];
            for (int i = 0; i < groups.Count; i++)
            {
                string key = groups[i];
                if (_propMatCache.TryGetValue(key, out var existing) && existing != null)
                {
                    mats[i] = existing;
                    continue;
                }

                Color c = PropPalette.TryGetValue(key, out var palCol) ? palCol : new Color(0.20f, 0.21f, 0.26f, 1f);
                Material m;
                if (key == "lantern_glow" || key == "lantern_gate_glow")
                {
                    var sh = Shader.Find("Unlit/Color") ?? Shader.Find("Standard");
                    m = new Material(sh) { name = "CotR_Orindia_" + key, color = c, hideFlags = HideFlags.DontUnloadUnusedAsset };
                }
                else if (string.Equals(key, "blackwater_sea", StringComparison.OrdinalIgnoreCase))
                {
                    // Dark glossy obsidian water ("Children of Blackwater") catching cold subterranean specular glints
                    var sh = Shader.Find("Standard") ?? Shader.Find("Unlit/Color");
                    m = new Material(sh) { name = "CotR_Orindia_" + key, color = c, hideFlags = HideFlags.DontUnloadUnusedAsset };
                    if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0.28f);
                    if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", 0.86f);
                }
                else if (master != null)
                {
                    float spec = string.Equals(key, "brass_gold", StringComparison.OrdinalIgnoreCase)
                        ? 0.035f
                        : (string.Equals(key, "iron_dark", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(key, "door_wood", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(key, "cage_wood", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(key, "scaffold_wood", StringComparison.OrdinalIgnoreCase)
                            ? 0.005f
                            : 0.0f);
                    m = BequestMaterialLibrary.CreateBequestMaterial("CotR_Orindia_" + key, c, colorTex: null, specularOpacity: spec, explicitMaster: master);
                    if (m.HasProperty("_OpacityHashes")) m.SetFloat("_OpacityHashes", 0f);
                    if (m.HasProperty("_OpacityDirt")) m.SetFloat("_OpacityDirt", 0.14f);
                }
                else
                {
                    m = new Material(Shader.Find("Standard") ?? Shader.Find("Unlit/Color"))
                    {
                        name = "CotR_Orindia_" + key,
                        color = c,
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                }

                _propMatCache[key] = m;
                mats[i] = m;
            }
            return mats;
        }

        private static Material FindNativeMaterial(string exactName)
        {
            return exactName == "Bequest__MasterMaterial"
                ? BequestMaterialLibrary.GetBequestMaster()
                : BequestMaterialLibrary.GetOutlineMaterial();
        }

        // --------------------------------------------------------------------
        // Material Initialization & Pure Helpers
        // --------------------------------------------------------------------
        private void EnsureMaterials()
        {
            if (_floorMat != null) return;
            var std = Shader.Find("Standard") ?? Shader.Find("Unlit/Color");
            var unlit = Shader.Find("Unlit/Color") ?? std;

            _floorMat = MakeMat(std, "CotR_OrindiaFloor", new Color(0.11f, 0.11f, 0.14f, 1f));
            _inlayMat = MakeMat(std, "CotR_OrindiaInlay", new Color(0.16f, 0.16f, 0.21f, 1f));
            _wallMat = MakeMat(std, "CotR_OrindiaWall", new Color(0.13f, 0.13f, 0.17f, 1f));
            _pillarMat = MakeMat(std, "CotR_OrindiaPillar", new Color(0.09f, 0.09f, 0.12f, 1f));
            _ceilingMat = MakeMat(std, "CotR_OrindiaCeiling", new Color(0.08f, 0.08f, 0.11f, 1f));
            _doorBarrierMat = MakeMat(std, "CotR_OrindiaDoorBarrier", new Color(0.08f, 0.08f, 0.14f, 1f));
            _doorSeamMat = MakeMat(unlit, "CotR_OrindiaDoorSeam", new Color(0.42f, 0.30f, 0.78f, 1f));
            _returnArchMat = MakeMat(std, "CotR_OrindiaReturnArch", new Color(0.19f, 0.17f, 0.14f, 1f));
            _plaqueMat = MakeMat(std, "CotR_OrindiaPlaque", new Color(0.18f, 0.18f, 0.23f, 1f));
            _propDarkMat = MakeMat(std, "CotR_OrindiaPropDark", new Color(0.07f, 0.07f, 0.09f, 1f));
            _propAccentMat = MakeMat(std, "CotR_OrindiaPropAccent", new Color(0.46f, 0.38f, 0.24f, 1f));
        }

        private static Material MakeMat(Shader shader, string name, Color color)
        {
            return new Material(shader)
            {
                name = name,
                color = color,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
        }

        private static bool InBounds(int c, int r) => c >= 0 && c < GridCols && r >= 0 && r < GridRows;
        private static int OppositeDir(int d) => (d + 2) % 4;
        private static int DirDx(int d) => d == DirEast ? 1 : (d == DirWest ? -1 : 0);
        private static int DirDz(int d) => d == DirNorth ? 1 : (d == DirSouth ? -1 : 0);
        private static string DirName(int d) => d switch { DirNorth => "North", DirEast => "East", DirSouth => "South", _ => "West" };
        private static string ColLetter(int c) => c == 0 ? "A" : (c == 1 ? "B" : "C");

        private static GameObject FindPlayer() => ExpansionSceneCache.GetPlayerObject();
    }
}
