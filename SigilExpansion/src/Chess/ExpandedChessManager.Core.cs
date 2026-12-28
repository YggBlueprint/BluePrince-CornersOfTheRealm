using System;
using System.Collections.Generic;
using BluePrinceExpansion.World;
using BluePrinceRooms;
using HarmonyLib;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using Il2CppTMPro;
using UnityEngine;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.Chess
{
    /// <summary>
    /// Expanded Blue &amp; Red Chess module (Priority 80):
    ///
    /// 1. BLUE CHESS (triggered when Blue Mora-Jai Corners paint White chess pieces Royal Blue):
    ///    - Completing Blue Chess at the underground Chess Chamber permanently places a sculpted
    ///      Pedestal Chess Board in the Entrance Hall.
    ///    - Each morning BEFORE the 1st room is drafted, clicking the Entrance Hall Chess Board
    ///      lets the player inspect and switch between the 6 base-game Chess Powers
    ///      (1=Pawn, 2=Knight, 3=Bishop, 4=Rook, 5=Queen, 6=King). Locks silently after the 1st draft.
    ///
    /// 2. RED CHESS — THE 6 PILLARS OF FENN ARIES (triggered when Red Mora-Jai Corners paint Black pieces Crimson):
    ///    - Selecting any of the 6 Red pieces opens an explicit native confirmation screen explaining
    ///      the exact challenge goal, restrictions, failure rules, and Accept / Decline choice.
    ///    - All 6 trials culminate upon entering Room 46, triggering a dramatic shattering vignette
    ///      that permanently breaks that crimson piece on the underground Chess Board:
    ///        * RedPawn   : Curse Mode enabled + 0 Red Rooms drafted (arms for next dawn if rooms already drafted).
    ///        * RedKnight : Hold Morning Star + Knight's Shield + Self-Igniting Torch + 1 forged/martial weapon.
    ///        * RedBishop : Carry 500+ Gold (500 Gold donated to the resistance upon entering Room 46).
    ///        * RedRook   : Alzara's Stalking Shadow — never re-enter a visited room &amp; never look back, or fail the day.
    ///        * RedQueen  : Full Blue Court — all 45/45 Manor tiles drafted as Blue rooms (partially blue rooms like Aquarium count as Blue).
    ///        * RedKing   : Reclaim all 8 Crown Rubies (6 vanilla safes + 2 expansion rubies) + Power Hammer + 8 Gems.
    /// </summary>
    public sealed partial class ExpandedChessManager : IExpansionModule
    {
        public string Name => "Expanded Chess";
        public int Priority => 80;

        // 6 Red Chess Resistance Trials
        public const string TrialRedPawn = "RedPawn";
        public const string TrialRedKnight = "RedKnight";
        public const string TrialRedBishop = "RedBishop";
        public const string TrialRedRook = "RedRook";
        public const string TrialRedQueen = "RedQueen";
        public const string TrialRedKing = "RedKing";

        public static readonly string[] AllRedTrials =
        {
            TrialRedPawn, TrialRedKnight, TrialRedBishop, TrialRedRook, TrialRedQueen, TrialRedKing
        };

        public static readonly string[] MinorRedTrials =
        {
            TrialRedPawn, TrialRedKnight, TrialRedBishop, TrialRedRook, TrialRedQueen
        };

        // 6 Base-game Chess Powers (exact /Global Persitent Manager `Chess Power` FsmInt mapping)
        public const int BasePowerNone = 0;
        public const int BasePowerPawn = 1;
        public const int BasePowerKnight = 2;
        public const int BasePowerBishop = 3;
        public const int BasePowerRook = 4;
        public const int BasePowerQueen = 5;
        public const int BasePowerKing = 6;

        // Vanilla /Global Persitent Manager `Castle` FsmInt becomes 110 once the player has castled
        // in the Precipice Chess Chamber and opened the door behind the Bishop.
        public const int VanillaCastleSolvedValue = 110;

        private const int BishopGoldRequired = 500;
        private const int KingRubiesRequired = 8;
        private const int QueenFullManorTiles = 45;

        private const string EntranceChessPropName = "CotR_EntranceChessBoard";
        private const string EntranceChessResource = "BluePrinceExpansion.Props.entrance_chess_board.obj";
        private const string EntranceHoverKey = "ExpandedChess.EntranceBoard";

        public const string EntranceChessBoardUnlockId = "entrance_chess_board";
        public const string EntranceChessBlueUnlockId = "entrance_chess_blue";
        public const string EntranceChessRedUnlockId = "entrance_chess_red";

        private enum PendingChessUnlockColor
        {
            None = 0,
            Blue = 1,
            Red = 2
        }

        // Entrance Hall South-East foyer area — centered cleanly in front of the East striped bench with full clearance
        private static readonly Vector3 EntranceChessLocalOffset = new Vector3(2.40f, 0.0f, -2.55f);

        private static readonly Color RoyalBlueTint = new Color(0x2B / 255f, 0x6C / 255f, 0xE0 / 255f, 1f);
        private static readonly Color CrimsonRedTint = new Color(0xC8 / 255f, 0x2E / 255f, 0x2E / 255f, 1f);
        private static readonly Color BoundStoneTint = new Color(0x6E / 255f, 0x72 / 255f, 0x78 / 255f, 1f);

        private sealed class VanillaPieceTemplate
        {
            public Mesh MainMesh;
            public Mesh OutlineMesh;
            public Vector3 OutlineLocalPos;
            public Quaternion OutlineLocalRot;
            public Vector3 OutlineLocalScale;
        }

        // Cross-day persistent cache of native vanilla Blue Prince chess piece meshes (same models as Chess Puzzle Room)
        private static readonly Dictionary<string, VanillaPieceTemplate> _vanillaPieceTemplates =
            new Dictionary<string, VanillaPieceTemplate>(StringComparer.OrdinalIgnoreCase);
        private static Material _entranceBluePieceMat;
        private static Material _entranceRedPieceMat;
        private static Material _entranceBoundStoneMat;
        private static Texture2D _entranceBlueTex;
        private static Texture2D _entranceRedTex;
        private static Texture2D _entranceBoundStoneTex;
        private GameObject _entrancePiecesRoot;
        private Material _cachedBoardMasterMat;
        private Material _cachedBoardOutlineMat;
        private bool _entrancePiecesPopulated;
        private bool _entranceKingWasUnlocked;

        private static IntPtr _cachedCastleFsmPtr;
        private static Il2CppHutongGames.PlayMaker.FsmInt _cachedCastleFsmInt;
        private static IntPtr _cachedChessPowerFsmPtr;
        private static Il2CppHutongGames.PlayMaker.FsmInt _cachedChessPowerFsmInt;
        private static IntPtr _cachedGlobalMgrFsmPtr;
        private static Il2CppHutongGames.PlayMaker.FsmString _cachedKingColorFsmString;
        private static float _kingColorRetryAt;

        private static readonly HashSet<string> VanillaSafeRubyRooms = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "BOUDOIR",
            "DRAWING ROOM",
            "OFFICE",
            "BOMB SHELTER",
            "SHELTER",
            "STUDY"
        };

        private static readonly string[] ArmoryListsForKnight =
        {
            "CENTER - Tier 1 G",
            "CORNER - Tier 1 G",
            "EDGE ADVANCE WESTWING - G",
            "EDGE ADVANCE EASTWING - G",
            "EDGE RETREAT WESTWING -  G",
            "EDGE RETREAT EASTTWING -  G",
            "EDGEPIERCE G"
        };

        private static readonly string[] ChessPieceKeywords =
        {
            "king", "queen", "rook", "bishop", "knight", "pawn", "chess"
        };

        private static readonly string[] ExcludedRendererKeywords =
        {
            "out_", "ink_", "wall", "floor", "ceiling", "door", "roof", "window", "frame",
            "carpet", "rug", "light", "candle", "flame", "stair",
            "backing", "tape", "shield", "bust", "shadow", "panel", "icon", "slip", "blocker", "collider", "spawn"
        };

        private static readonly HashSet<string> FallbackRedRooms = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CHAPEL", "LAVATORY", "GYMNASIUM", "DARKROOM", "WEIGHT ROOM", "FURNACE",
            "ARCHIVES", "MAID'S CHAMBER", "MAIDS CHAMBER", "INTERROGATION ROOM", "CLOSED EXHIBIT"
        };

        private static readonly HashSet<string> FallbackBlueRooms = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ENTRANCE HALL", "ANTECHAMBER", "ROOM 46", "THRONE OF THE BLUE PRINCE",
            "AQUARIUM", "GOLDFISH AQUARIUM", "STARFISH AQUARIUM", "ELECTRIC EEL AQUARIUM",
            "SPARE ROOM", "CLASSROOM", "DOVECOTE", "THE KENNEL", "PLANETARIUM",
            "PARLOR", "BILLIARD ROOM", "DEN", "NOOK", "CLOSET", "STOREROOM", "PANTRY", "GARAGE",
            "STUDY", "LIBRARY", "MUSIC ROOM", "OFFICE", "MAIL ROOM", "UTILITY CLOSET", "BOILER ROOM",
            "PUMP ROOM", "WORKSHOP", "LABORATORY", "OBSERVATORY", "DRAFTING STUDIO", "CONSERVATORY",
            "VAULT", "COAT CHECK", "TROPHY ROOM", "BALLROOM", "GALLERY", "ROOM 8", "ATELIER",
            "CHAMBER OF MIRRORS", "MECHANARIUM", "FOUNDATION", "THE FOUNDATION", "LOCKER ROOM", "WINE CELLAR",
            "ROTUNDA", "CLOCK TOWER", "THE POOL", "SAUNA", "FREEZER", "DINING ROOM", "CONFERENCE ROOM",
            "DRAWING ROOM", "WALK-IN CLOSET", "ATTIC", "RUMPUS ROOM", "SECURITY", "SHELTER", "BOMB SHELTER",
            "SCHOOLHOUSE", "SHRINE", "TOOLSHED"
        };

        // Static live state & instance pointer for Debug Menu hooks
        private static ExpandedChessManager _instance;
        public static bool BlueChessActiveToday { get; private set; }
        public static bool RedChessActiveToday { get; private set; }
        public static string ActiveRedTrialToday { get; private set; } = "";
        public static bool RedTrialFailedToday { get; private set; }

        internal static void CaptureQuickSave(QuickSave.ChessQuickSaveData dst)
        {
            if (dst == null || _instance == null) return;
            dst.BlueChessActiveToday = BlueChessActiveToday;
            dst.RedChessActiveToday = RedChessActiveToday;
            dst.ActiveRedTrialToday = ActiveRedTrialToday ?? "";
            dst.RedTrialFailedToday = RedTrialFailedToday;
            dst.BluePowerSwitchedToday = _instance._bluePowerSwitchedToday;
            dst.AdvancedEntranceBluePowerId = _instance._advancedEntranceBluePowerId;
            dst.RedTrialLockedForToday = _instance._redTrialLockedForToday;
            dst.AdvancedEntranceRedTrialId = _instance._advancedEntranceRedTrialId ?? "";

            dst.DraftedNewRoomToday = _instance._draftedNewRoomToday;
            dst.DraftedRedRoomToday = _instance._draftedRedRoomToday;
            dst.DraftedNonBlueManorRoomToday = _instance._draftedNonBlueManorRoomToday;

            dst.RubiesPickedUpToday = new List<string>(_rubiesPickedUpToday);
            dst.RubiesWithheldFromGemsToday = _rubiesWithheldFromGemsToday;

            dst.RookVisitedTileKeys = new List<int>(_instance._rookVisitedTileKeys);
            dst.RookVisitedRoomKeys = new List<string>(_instance._rookVisitedRoomKeys);
            dst.RookCurrentTileCol = _instance._rookCurrentTileCol;
            dst.RookCurrentTileRank = _instance._rookCurrentTileRank;
            dst.RookDistinctRoomsEntered = _instance._rookDistinctRoomsEntered;
            dst.RookHasActiveDoor = _instance._rookHasActiveDoor;
            dst.RookClearedSouthThreshold = _instance._rookClearedSouthThreshold;
            dst.RookDoorEntryPos = new[] { _instance._rookDoorEntryPos.x, _instance._rookDoorEntryPos.y, _instance._rookDoorEntryPos.z };
            dst.RookEntryForwardXZ = new[] { _instance._rookEntryForwardXZ.x, _instance._rookEntryForwardXZ.y, _instance._rookEntryForwardXZ.z };
            dst.RookShadowCatchTriggered = _instance._rookShadowCatchTriggered;
        }

        internal static void RestoreQuickSave(QuickSave.ChessQuickSaveData src)
        {
            if (src == null || _instance == null) return;
            BlueChessActiveToday = src.BlueChessActiveToday;
            RedChessActiveToday = src.RedChessActiveToday;
            ActiveRedTrialToday = src.ActiveRedTrialToday ?? "";
            RedTrialFailedToday = src.RedTrialFailedToday;

            _instance._dawnSetupApplied = true;
            _instance._bluePowerSwitchedToday = src.BluePowerSwitchedToday;
            _instance._advancedEntranceBluePowerId = src.AdvancedEntranceBluePowerId;
            _instance._redTrialLockedForToday = src.RedTrialLockedForToday;
            _instance._advancedEntranceRedTrialId = src.AdvancedEntranceRedTrialId ?? "";

            _instance._draftedNewRoomToday = src.DraftedNewRoomToday;
            _instance._draftedRedRoomToday = src.DraftedRedRoomToday;
            _instance._draftedNonBlueManorRoomToday = src.DraftedNonBlueManorRoomToday;

            _rubiesPickedUpToday.Clear();
            if (src.RubiesPickedUpToday != null)
            {
                for (int i = 0; i < src.RubiesPickedUpToday.Count; i++)
                    if (!string.IsNullOrWhiteSpace(src.RubiesPickedUpToday[i]))
                        _rubiesPickedUpToday.Add(src.RubiesPickedUpToday[i]);
            }
            _rubiesWithheldFromGemsToday = src.RubiesWithheldFromGemsToday;

            _instance._rookVisitedTileKeys.Clear();
            if (src.RookVisitedTileKeys != null)
            {
                for (int i = 0; i < src.RookVisitedTileKeys.Count; i++)
                    _instance._rookVisitedTileKeys.Add(src.RookVisitedTileKeys[i]);
            }
            _instance._rookVisitedRoomKeys.Clear();
            if (src.RookVisitedRoomKeys != null)
            {
                for (int i = 0; i < src.RookVisitedRoomKeys.Count; i++)
                    if (!string.IsNullOrWhiteSpace(src.RookVisitedRoomKeys[i]))
                        _instance._rookVisitedRoomKeys.Add(src.RookVisitedRoomKeys[i]);
            }
            _instance._rookCurrentTileCol = src.RookCurrentTileCol;
            _instance._rookCurrentTileRank = src.RookCurrentTileRank;
            _instance._rookDistinctRoomsEntered = src.RookDistinctRoomsEntered;
            _instance._rookHasActiveDoor = src.RookHasActiveDoor;
            _instance._rookClearedSouthThreshold = src.RookClearedSouthThreshold;
            if (src.RookDoorEntryPos != null && src.RookDoorEntryPos.Length >= 3)
                _instance._rookDoorEntryPos = new Vector3(src.RookDoorEntryPos[0], src.RookDoorEntryPos[1], src.RookDoorEntryPos[2]);
            if (src.RookEntryForwardXZ != null && src.RookEntryForwardXZ.Length >= 3)
                _instance._rookEntryForwardXZ = new Vector3(src.RookEntryForwardXZ[0], src.RookEntryForwardXZ[1], src.RookEntryForwardXZ[2]);
            _instance._rookShadowCatchTriggered = src.RookShadowCatchTriggered;
            _instance._rookCatchPhase = RookCatchPhase.None;

            // Rebuild scanned room caches cleanly on next tick without re-triggering fail banners
            _instance._seenDraftedRoomIds.Clear();
            _instance._seenSafeRubyRoomIds.Clear();
            _instance.ResetSafeRubyAnchorCaches();
            _instance._manorGridCells.Clear();
            _instance._lastScannedPoolChildCount = -1;
            _instance._lastScannedInstantiatedCount = -1;
            _instance._redKingHudLastDisplayedCount = -1;

            if (string.Equals(ActiveRedTrialToday, TrialRedPawn, StringComparison.OrdinalIgnoreCase))
            {
                RenderSettings.fogColor = new Color(0.18f, 0.03f, 0.04f, 1f);
            }
        }

        internal static void RefreshAfterQuickLoad()
        {
            if (_instance == null) return;
            _instance.RefreshEntranceBoardPieces();
            _instance._bpRedChessShownTrialId = "__dirty__";
            _instance._nextEntranceBoardRetry = 0f;
            _instance.ResetBakedChessTrackingForReload();
            if (BlueChessActiveToday)
            {
                _instance.EnsureLitTileMaterial(isBlue: true);
                _instance._nextTintSweep = Time.unscaledTime + 0.15f;
                _instance._nextBakeRetryAt = Time.unscaledTime + 0.25f;
                _instance.TintChessPieces(isBlueMode: true, forceDiscover: true);
            }
            if (RedChessActiveToday)
            {
                _instance.EnsureLitTileMaterial(isBlue: false);
                _instance._nextTintSweep = Time.unscaledTime + 0.15f;
                _instance._nextBakeRetryAt = Time.unscaledTime + 0.25f;
                _instance.TintChessPieces(isBlueMode: false, forceDiscover: true);
            }
        }

        private bool _initialized;
        private bool _dawnSetupApplied;
        private bool _bluePowerSwitchedToday;
        private int _advancedEntranceBluePowerId;
        private bool _redTrialLockedForToday;
        private string _advancedEntranceRedTrialId = "";

        // Entrance Hall Chess Board piece references & smooth advance animation
        private readonly Dictionary<int, Transform> _entranceBluePieceTransforms =
            new Dictionary<int, Transform>();
        private readonly Dictionary<string, Transform> _entranceRedPieceTransforms =
            new Dictionary<string, Transform>(StringComparer.OrdinalIgnoreCase);
        private Transform _animPieceTf;
        private Vector3 _animStartPos;
        private Vector3 _animEndPos;
        private Quaternion _animStartRot;
        private Quaternion _animEndRot;
        private float _animElapsed;
        private const float PieceAdvanceDuration = 0.48f;

        // Cached scene refs (invalidated every day)
        private Camera _cachedMainCam;
        private GameObject _entranceChessGo;
        private Vector3 _entranceChessWorldPos;
        private bool _entranceChessBuilt;
        private float _nextEntranceBoardRetry;
        private bool _wasInChessChamber;

        // Room color & draft tracking
        private readonly Dictionary<string, HashSet<string>> _roomColorsCache = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        private GameObject _cachedPlanPickerGo;
        private PlayMakerFSM _cachedPlanPickerFsm;
        private bool _colorCacheBuilt;
        private bool _colorCachePostUpgrades;
        private float _colorCacheRetryAt;
        private readonly HashSet<int> _seenDraftedRoomIds = new HashSet<int>();
        private readonly HashSet<int> _seenSafeRubyRoomIds = new HashSet<int>();
        private static readonly HashSet<string> _rubiesPickedUpToday = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<int> _manorGridCells = new HashSet<int>();
        private bool _draftedNewRoomToday;
        private bool _draftedRedRoomToday;
        private bool _draftedNonBlueManorRoomToday;
        private int _lastScannedPoolChildCount = -1;
        private int _lastScannedInstantiatedCount = -1;

        // Chess piece tinting cache (both standalone renderers AND baked SMC room meshes)
        private sealed class BakedChessSpec
        {
            public readonly string RoomName;
            public readonly bool IsWhite;
            public readonly int VertexCount;
            public readonly int SubMeshCount;
            public readonly int SubMeshIndex;
            public readonly int SubMeshIndexCount;
            public readonly int IndexStart;
            public readonly int IndexCount;

            public BakedChessSpec(string roomName, bool isWhite, int vertexCount, int subMeshCount, int subMeshIndex, int subMeshIndexCount, int indexStart, int indexCount)
            {
                RoomName = roomName;
                IsWhite = isWhite;
                VertexCount = vertexCount;
                SubMeshCount = subMeshCount;
                SubMeshIndex = subMeshIndex;
                SubMeshIndexCount = subMeshIndexCount;
                IndexStart = indexStart;
                IndexCount = indexCount;
            }
        }

        private sealed class OriginalBakedMeshRecord
        {
            public MeshFilter Filter;
            public MeshRenderer Renderer;
            public Mesh OriginalMesh;
            public Mesh ClonedMesh;
            public Material[] OriginalMaterials;
            public Material[] PaintedMaterials;
            public Material PaintedMaterial;
            public int PaintedMaterialIndex;
        }

        private sealed class TrackedBakedChessRoom
        {
            public int Key;
            public Transform RoomTf;
            public Room RoomComp;
            public string CleanName;
            public bool IsBlueMode;
            public bool IsOuterRoom;
            public List<BakedChessSpec> Specs;
            public List<OriginalBakedMeshRecord> Records;
            public bool WasLoaded;
            public int LoadedScanAttempts;
        }

        // Complete ground-truth table of all 32 vanilla chess piece rooms (16 White + 16 Black)
        // verified directly against BLUE PRINCE_Data/StreamingAssets/aa/.../rooms_assets_all*.bundle
        private static readonly BakedChessSpec[] AllVanillaBakedChessSpecs =
        {
            // --- 16 WHITE CHESS PIECE ROOMS (painted Royal Blue on Blue Mora-Jai) ---
            new BakedChessSpec("Bedroom",               true,   4921, 5, 0,   6435,   2862, 1335),
            new BakedChessSpec("Den",                   true,  18264, 7, 0,   7707,    390, 1335),
            new BakedChessSpec("Dining Room",           true,  61617, 4, 1,  24030,      0, 1335),
            new BakedChessSpec("Drawing Room",          true,  55494, 3, 1,   8271,   3468, 1335),
            new BakedChessSpec("Freezer",               true,   1168, 4, 0,   1512,      0, 1335),
            new BakedChessSpec("Freezer",               true,   1014, 3, 0,   1335,      0, 1335),
            new BakedChessSpec("Guest Bedroom",         true,   9663, 4, 0,  15906,   4737, 1335),
            new BakedChessSpec("Nursery",               true,   5989, 2, 0,   8295,   6960, 1335),
            new BakedChessSpec("Storeroom",             true,   5445, 1, 0,   9207,    786, 1335),
            new BakedChessSpec("Observatory",           true,   9154, 5, 0,   1965,      0, 1965),
            new BakedChessSpec("Security",              true,  37669, 9, 0,   1965,      0, 1965),
            new BakedChessSpec("Attic",                 true,   5618, 4, 3,   1500,      0, 1500),
            new BakedChessSpec("Chapel",                true,  63157, 2, 0,  42276,  34296, 1500),
            new BakedChessSpec("Nook",                  true,   9230, 3, 2,   1872,      0, 1872),
            new BakedChessSpec("Vault",                 true,  20292, 2, 0,  32487,      0, 1872),
            new BakedChessSpec("Her Ladyships Chamber", true,  39653, 4, 0,  84792,   9462, 1248),
            new BakedChessSpec("Office",                true,   6090, 1, 0,   9774,      0, 1668),

            // --- 16 BLACK CHESS PIECE ROOMS (painted Crimson Red on Red Mora-Jai) ---
            new BakedChessSpec("Bunk Room",             false,  4105, 3, 0,   2670,      0, 2670),
            new BakedChessSpec("Dormitory",             false, 15972, 3, 0,   1335,      0, 1335),
            new BakedChessSpec("Drafting Studio",       false, 30990, 6, 0,   1551,      0, 1335),
            new BakedChessSpec("Lost & Found",          false,   393, 1, 0,   1335,      0, 1335),
            new BakedChessSpec("Parlor",                false,  7416, 7, 1,   1335,      0, 1335),
            new BakedChessSpec("Secret Passage",        false,  4917, 2, 0,   5883,      0, 1335),
            new BakedChessSpec("Solarium",              false,  1685, 2, 0,   1335,      0, 1335),
            new BakedChessSpec("Walk-In Closet",        false, 13203, 5, 0,   1335,      0, 1335),
            new BakedChessSpec("The Armory",            false, 33305, 4, 3,   1974,      0, 1974),
            new BakedChessSpec("Treasure Trove",        false, 14025, 4, 0,  10632,      0, 1974),
            new BakedChessSpec("Bookshop",              false, 55465, 5, 0,  76158,  74658, 1500),
            new BakedChessSpec("Rumpus Room",           false,  3318, 3, 0,   1500,      0, 1500),
            new BakedChessSpec("Clock Tower",           false, 17658, 4, 0,  25479,      0, 1872),
            new BakedChessSpec("Conservatory",          false,  1190, 1, 0,   1872,      0, 1872),
            new BakedChessSpec("Study",                 false, 25666, 9, 0,   2262,      0, 1248),
            new BakedChessSpec("Study",                 false,  9382, 8, 1,   1464,    216, 1248),
            new BakedChessSpec("Throne Room",           false, 33073, 5, 0,   1668,      0, 1668),
            new BakedChessSpec("Throne Room",           false,  1082, 1, 0,   1668,      0, 1668)
        };

        private static readonly Dictionary<string, List<BakedChessSpec>> BakedChessSpecsByRoom = BuildBakedSpecsLookup();
        private static readonly Dictionary<string, bool> RoomChessPieceIsWhite = BuildRoomColorLookup();

        private static Dictionary<string, List<BakedChessSpec>> BuildBakedSpecsLookup()
        {
            var dict = new Dictionary<string, List<BakedChessSpec>>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < AllVanillaBakedChessSpecs.Length; i++)
            {
                var spec = AllVanillaBakedChessSpecs[i];
                if (!dict.TryGetValue(spec.RoomName, out var list))
                {
                    list = new List<BakedChessSpec>(2);
                    dict[spec.RoomName] = list;
                }
                list.Add(spec);
            }
            if (dict.TryGetValue("Her Ladyships Chamber", out var hlc))
            {
                dict["Her Ladyship's Chamber"] = hlc;
                dict["Ladyship's Chamber"] = hlc;
            }
            if (dict.TryGetValue("The Armory", out var arm)) dict["Armory"] = arm;
            if (dict.TryGetValue("Throne Room", out var thr)) dict["Throne of the Blue Prince"] = thr;
            if (dict.TryGetValue("Security", out var sec)) dict["Security Room"] = sec;
            if (dict.TryGetValue("Lost & Found", out var lf)) dict["Lost and Found"] = lf;
            if (dict.TryGetValue("Walk-In Closet", out var wic)) dict["Walk In Closet"] = wic;
            if (dict.TryGetValue("Guest Bedroom", out var gb))
            {
                dict["Geist Bedroom"] = gb;
                dict["Quest Bedroom"] = gb;
                dict["Guess Bedroom"] = gb;
            }
            if (dict.TryGetValue("Nursery", out var nur))
            {
                dict["Nurse's Station"] = nur;
                dict["Nurses Station"] = nur;
                dict["Indoor Nursery"] = nur;
            }
            if (dict.TryGetValue("Nook", out var nk))
            {
                dict["Reading Nook"] = nk;
                dict["Breakfast Nook"] = nk;
            }
            if (dict.TryGetValue("Parlor", out var par)) dict["Funeral Parlor"] = par;
            return dict;
        }

        private static Dictionary<string, bool> BuildRoomColorLookup()
        {
            var dict = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < AllVanillaBakedChessSpecs.Length; i++)
                dict[AllVanillaBakedChessSpecs[i].RoomName] = AllVanillaBakedChessSpecs[i].IsWhite;
            dict["Her Ladyship's Chamber"] = true;
            dict["Ladyship's Chamber"] = true;
            dict["Security Room"] = true;
            dict["Geist Bedroom"] = true;
            dict["Quest Bedroom"] = true;
            dict["Guess Bedroom"] = true;
            dict["Nurse's Station"] = true;
            dict["Nurses Station"] = true;
            dict["Indoor Nursery"] = true;
            dict["Reading Nook"] = true;
            dict["Breakfast Nook"] = true;
            dict["Armory"] = false;
            dict["Throne of the Blue Prince"] = false;
            dict["Lost and Found"] = false;
            dict["Walk In Closet"] = false;
            dict["Funeral Parlor"] = false;
            return dict;
        }

        private readonly HashSet<int> _tintedBlueRenderers = new HashSet<int>();
        private readonly HashSet<int> _tintedRedRenderers = new HashSet<int>();
        private readonly HashSet<int> _paintedBakedFilterIds = new HashSet<int>();
        private readonly List<TrackedBakedChessRoom> _trackedBakedChessRooms = new List<TrackedBakedChessRoom>(16);
        private readonly HashSet<int> _trackedBakedRoomKeys = new HashSet<int>();
        private readonly HashSet<int> _scannedStandaloneRoomIds = new HashSet<int>();
        private int _lastBlueChessPoolCount = -1;
        private int _lastRedChessPoolCount = -1;
        private Transform _cachedStandaloneCullingTf;
        private float _standaloneCullingRetryAt;
        private readonly List<OriginalBakedMeshRecord> _originalBakedMeshes = new List<OriginalBakedMeshRecord>();
        private readonly Dictionary<int, (Renderer Renderer, Material[] OriginalMats)> _originalMaterialsByRendererId =
            new Dictionary<int, (Renderer, Material[])>();
        private Texture2D _blueSolidTex;
        private Texture2D _redSolidTex;
        private readonly Dictionary<int, Material> _blueMatCache = new Dictionary<int, Material>();
        private readonly Dictionary<int, Material> _redMatCache = new Dictionary<int, Material>();
        private float _nextTintSweep;
        private float _nextBakeRetryAt;
        private float _nextLogicSweep;

        // Precipice chessboard bright Blue / Red lit tile override & solve detection cache (zero per-frame allocs)
        private PlayMakerFSM _cachedChessFsm;
        private PlayMakerFSM _cachedInitialClickFsm;
        private float _chessFsmRetryAt;
        private readonly FsmBool[] _chessSlotOn = new FsmBool[6];
        private readonly FsmGameObject[] _chessSlotSquare = new FsmGameObject[6];
        private readonly FsmGameObject[] _chessSlotFound = new FsmGameObject[6];
        private bool _handledCurrentChessSolve;
        private PendingChessUnlockColor _pendingPermanentUnlockColor;
        private float _pendingUnlockWaitStartedAt;
        private float _solveAnimState4EnteredAt;
        private readonly Dictionary<int, MeshRenderer> _tileRendererCache = new Dictionary<int, MeshRenderer>(45);
        private Material _unlitBoardMat;
        private Material _vanillaLitTileMat;
        private Material _blueLitTileMat;
        private Material _redLitTileMat;

        private enum RookCatchPhase
        {
            None = 0,
            CatchBlackout = 1,
            CallItANightScreen = 2,
            FadeToEndOfDay = 3,
            WaitingForDiary = 4
        }

        // Red Rook: Alzara's Stalking Shadow state
        private readonly HashSet<string> _rookVisitedRoomKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<int> _rookVisitedTileKeys = new HashSet<int>();
        private string _rookCurrentRoomKey = "";
        private int _rookCurrentTileCol = -1;
        private int _rookCurrentTileRank = -1;
        private int _rookDistinctRoomsEntered;
        private bool _rookHasActiveDoor;
        private bool _rookClearedSouthThreshold;
        private float _rookDoorMaxDist = 11.5f;
        private Vector3 _rookDoorEntryPos;
        private Vector3 _rookEntryForwardXZ;
        private float _rookEnteredAt;
        private float _rookGraceSeconds = 0.75f;
        private float _rookLookBackHoldSeconds;
        private int _rookWarnStepStage;
        private float _rookLastWarnStepAt;
        private float _rookNextFootstepAt;
        private bool _rookShadowCatchTriggered;
        private bool _rookCatchIsLookBack;
        private RookCatchPhase _rookCatchPhase;
        private float _rookCatchPhaseStartedAt;
        private float _rookCurtainReleaseAt;
        private bool _rookContinuePromptShown;
        private int _rookSwarmNextIndex;
        private float _rookSwarmStartedAt;
        private Vector3 _rookSwarmAnchorPos;
        private Vector3 _rookSwarmFromDirXZ;
        private Vector3 _rookSwarmRightXZ;
        private GameObject _rookAlzaraVoGo;
        private UnityEngine.Video.VideoPlayer _rookAlzaraVoPlayer;
        private AudioSource _rookAlzaraVoAudio;
        private bool _rookAlzaraVoStartedPlaying;
        private bool _rookAlzaraVoSeekSettled;
        private float _rookAlzaraVoFadeInStartAt;
        private bool _rookAlzaraVoPausedByTimeScale;
        private bool _rookAlzaraVoFadingOut;
        private float _rookAlzaraVoFadeStartAt;
        private float _rookAlzaraVoFadeStartVol;
        private Camera _rookCachedVideoCam;
        private static UnityEngine.Video.VideoClip _cachedAlzara3Clip;
        private static bool _alzara3ClipSearched;
        private GameObject _rookEndScreenGo;
        private GameObject _rookEndScreenPromptGo;
        private Camera _rookHiddenHudCam;
        private FirstPersonController _rookCachedFpc;
        private PlayMakerFSM _rookCachedDayFsm;
        private GameObject _rookCachedEndOfDayHistoryGo;

        // Room 46 Shatter Vignette playback state
        private bool _vignetteActive;
        private float _vignetteTimer;
        private string _vignettePieceId = "";
        private bool _vignetteRevealReward;
        private AudioSource _sfxSource;
        private static AudioClip _shatterClip;
        private static AudioClip _footstepClip;

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            if (_initialized) return;
            _initialized = true;
            _instance = this;

            RegisterPermanentUnlocks();
            PatchRedKingRubyHooksIfNeeded(harmony);
            ExpansionRegistry.MoraJaiHouseTriggered += OnMoraJaiHouseTriggered;
            ExpansionRegistry.DraftedRoomChanged += OnDraftedRoomChanged;
            ExpansionRegistry.RoomPlaced += OnRoomPlaced;
#if DEBUG
            RegisterChessDebugInspector();
#endif
            ExpansionCore.DebugInfo("[ExpandedChess] Initialized (Entrance Hall Chess Board + 6 Red Resistance Trials).");
        }

        public void OnNewDay(int dayNumber)
        {
            try
            {
                BlueChessActiveToday = false;
                RedChessActiveToday = false;
                ActiveRedTrialToday = "";
                RedTrialFailedToday = false;

                _dawnSetupApplied = false;
                _bluePowerSwitchedToday = false;
                _advancedEntranceBluePowerId = BasePowerNone;
                _redTrialLockedForToday = false;
                _advancedEntranceRedTrialId = "";
                _entranceBluePieceTransforms.Clear();
                _entranceRedPieceTransforms.Clear();
                _animPieceTf = null;
                _animElapsed = 0f;
                _cachedMainCam = null;

                if (_entranceChessGo != null)
                {
                    Object.Destroy(_entranceChessGo);
                    _entranceChessGo = null;
                }
                _entrancePiecesRoot = null;
                _entranceChessBuilt = false;
                _entrancePiecesPopulated = false;
                _entranceKingWasUnlocked = false;
                _cachedCastleFsmPtr = IntPtr.Zero;
                _cachedCastleFsmInt = null;
                _cachedChessPowerFsmPtr = IntPtr.Zero;
                _cachedChessPowerFsmInt = null;
                _cachedGlobalMgrFsmPtr = IntPtr.Zero;
                _cachedKingColorFsmString = null;
                _kingColorRetryAt = 0f;
                _entranceChessWorldPos = Vector3.zero;
                _wasInChessChamber = false;

                _roomColorsCache.Clear();
                _cachedPlanPickerGo = null;
                _cachedPlanPickerFsm = null;
                _colorCacheBuilt = false;
                _colorCachePostUpgrades = false;
                _colorCacheRetryAt = 0f;
                _seenDraftedRoomIds.Clear();
                _seenSafeRubyRoomIds.Clear();
                _rubiesPickedUpToday.Clear();
                _manorGridCells.Clear();
                _draftedNewRoomToday = false;
                _draftedRedRoomToday = false;
                _draftedNonBlueManorRoomToday = false;
                _lastScannedPoolChildCount = -1;
                _lastScannedInstantiatedCount = -1;

                _tintedBlueRenderers.Clear();
                _tintedRedRenderers.Clear();
                _paintedBakedFilterIds.Clear();
                _trackedBakedChessRooms.Clear();
                _trackedBakedRoomKeys.Clear();
                _scannedStandaloneRoomIds.Clear();
                _lastBlueChessPoolCount = -1;
                _lastRedChessPoolCount = -1;
                _cachedStandaloneCullingTf = null;
                _standaloneCullingRetryAt = 0f;
                DestroyClonedBakedMeshesOnNewDay();
                _originalMaterialsByRendererId.Clear();

                _cachedChessFsm = null;
                _cachedInitialClickFsm = null;
                _chessFsmRetryAt = 0f;
                for (int i = 0; i < 6; i++)
                {
                    _chessSlotOn[i] = null;
                    _chessSlotSquare[i] = null;
                    _chessSlotFound[i] = null;
                }
                _handledCurrentChessSolve = false;
                _pendingPermanentUnlockColor = PendingChessUnlockColor.None;
                _pendingUnlockWaitStartedAt = 0f;
                _solveAnimState4EnteredAt = 0f;
                _tileRendererCache.Clear();
                _unlitBoardMat = null;
                _vanillaLitTileMat = null;

                ResetRookShadowState();
                _vignetteActive = false;
                _vignetteTimer = 0f;
                _vignettePieceId = "";
                _sfxSource = null;

                NativeChessPopup.Reset();
                ResetRedChessBlueprintIndicatorOnNewDay();
                ResetRedKingHudOnNewDay();
                NativeBlueprintUi.SetWorldHoverCursor(EntranceHoverKey, false);
                NativeBlueprintUi.SetScreenCurtain(0f);

                float now = Time.unscaledTime;
                _nextEntranceBoardRetry = now + 0.43f;
                _nextLogicSweep = now + 0.31f;
                _nextTintSweep = 0f;
                _nextBakeRetryAt = 0f;

                EnsureSaveListsValid();
                ExpansionCore.DebugInfo(
                    $"[ExpandedChess] Day {dayNumber} reset. EntranceBoardUnlocked={ExpansionSaveState.Current.EntranceHallChessBoardUnlocked}, " +
                    $"ArmedRed='{ExpansionSaveState.Current.ArmedRedChessTrial}', Shattered={ExpansionSaveState.Current.ShatteredRedChessPieces.Count}/6.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[ExpandedChess] OnNewDay error: {ex}");
            }
        }

        public void OnUpdate()
        {
            try
            {
                var gm = GridManager.Instance;
                if (gm == null) return;

                NativeChessPopup.Tick();
                TickRedChessBlueprintIndicator();
                TickRedKingHud();
                if (_animPieceTf != null)
                    TickEntrancePieceAdvanceAnimation(Time.unscaledDeltaTime);

                float now = Time.unscaledTime;

                if (_vignetteActive)
                    TickShatterVignette(Time.unscaledDeltaTime);

                if ((!_colorCacheBuilt || !_colorCachePostUpgrades) && now >= _colorCacheRetryAt)
                    TryBuildRoomColorCache(now);

                // Activate any armed Red Trial at dawn once day state & save slot are loaded
                if (!_dawnSetupApplied)
                    ApplyDawnArmedTrialIfReady();

                // Spawn Entrance Hall Chess Board once Blue Chess OR Red Chess is permanently unlocked
                bool shouldHaveBoard = ExpansionSaveState.Current.EntranceHallChessBoardUnlocked || HasRedChessBoardUnlocked();
                if (shouldHaveBoard && now >= _nextEntranceBoardRetry)
                {
                    if (!_entranceChessBuilt)
                    {
                        _nextEntranceBoardRetry = now + 0.65f;
                        TrySpawnEntranceHallChessBoard();
                    }
                    else if (!_entrancePiecesPopulated && _entranceChessGo != null)
                    {
                        _nextEntranceBoardRetry = now + 0.65f;
                        RefreshEntranceBoardPieces();
                    }
                }

                // Tick Stalking Shadow pursuit while Red Rook is active, AND continue ticking the
                // catch -> CALL IT A NIGHT -> end-of-day handoff even after RedTrialFailedToday flips true.
                bool rookActive = string.Equals(ActiveRedTrialToday, TrialRedRook, StringComparison.OrdinalIgnoreCase);
                if ((rookActive && (!RedTrialFailedToday || _rookShadowCatchTriggered)) || _rookCatchPhase != RookCatchPhase.None)
                {
                    TickRedRookStalkingShadow(now, Time.unscaledDeltaTime);
                }

                // Underground Chess Chamber proximity
                bool inChess = IsPlayerInChessChamber();
                if (inChess && !_wasInChessChamber)
                {
                    _wasInChessChamber = true;
                    HideAlreadyShatteredRedPiecesOnBoard();
                }
                else if (!inChess && _wasInChessChamber)
                {
                    _wasInChessChamber = false;
                }

                // Color bright white activated Precipice board tiles Royal Blue / Crimson Red
                // whenever their matched house piece is painted Blue or Red today, and watch for
                // an all-6-Blue or all-6-Red solve to trigger the Entrance Hall Chess Board Permanent Unlock
                // once vanilla's regular chess solve animation finishes!
                if (inChess && (BlueChessActiveToday || RedChessActiveToday))
                {
                    SyncPrecipiceLitTileColors(now);
                    TickPrecipiceChessSolveDetection(now);
                }

                // Always tick pending Permanent Unlock handoff even while Solution Angle / Exit Angle moves the camera
                if (_pendingPermanentUnlockColor != PendingChessUnlockColor.None)
                {
                    TickPendingChessPermanentUnlock(now);
                }

                bool canInteractWorld = !_vignetteActive && !PermanentUnlockManager.IsSequenceRunning && !NativeChessPopup.IsActiveOrJustClosed && !NativeBlueprintUi.HasActiveModal && !NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen();

                if (canInteractWorld)
                {
                    // Entrance Hall Chess Board (Blue pieces before 1st draft; Red pieces — standing & fallen — always!)
                    if (_entranceChessBuilt && _entranceChessGo != null)
                    {
                        TickEntranceChessBoardInteraction();
                    }
                    else
                    {
                        NativeBlueprintUi.SetWorldHoverCursor(EntranceHoverKey, false);
                    }
                }
                else
                {
                    NativeBlueprintUi.SetWorldHoverCursor(EntranceHoverKey, false);
                }

                // Periodic room & trial evaluation sweep (0.5s, change-gated)
                if (now >= _nextLogicSweep)
                {
                    _nextLogicSweep = now + 0.5f;
                    ScanNewlyDraftedRooms(force: false);
                    CheckTrackedSafeRubiesPickedUpToday();
                    EvaluateActiveRedTrial();

                    if (_entranceChessBuilt && _entrancePiecesPopulated &&
                        ExpansionSaveState.Current.EntranceHallChessBoardUnlocked &&
                        IsCastleSolved() != _entranceKingWasUnlocked)
                    {
                        RefreshEntranceBoardPieces();
                    }
                }

                // Event-driven room discovery + lightweight Addressables streaming sync for all chess rooms.
                // Distant rooms unload their meshes (Room.IsRoomSet == false, sharedMesh == null) and reload
                // original meshes when the player approaches; never permanently blacklist an unloaded room,
                // and immediately re-bind cached split meshes / tinted materials upon reload.
                if (BlueChessActiveToday || RedChessActiveToday)
                {
                    bool forceDiscover = (_nextTintSweep > 0f && now >= _nextTintSweep);
                    bool pollStreaming = (now >= _nextBakeRetryAt);
                    if (forceDiscover || pollStreaming)
                    {
                        _nextTintSweep = 0f;
                        _nextBakeRetryAt = now + 0.25f;
                        if (BlueChessActiveToday) TintChessPieces(isBlueMode: true, forceDiscover: forceDiscover);
                        if (RedChessActiveToday) TintChessPieces(isBlueMode: false, forceDiscover: forceDiscover);
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[ExpandedChess] OnUpdate error: {ex}");
            }
        }


        // --------------------------------------------------------------------
        // Event Hooks
        // --------------------------------------------------------------------
        private void OnMoraJaiHouseTriggered(MoraJaiColor color)
        {
            try
            {
                if (color == MoraJaiColor.Blue)
                {
                    BlueChessActiveToday = true;
                    EnsureLitTileMaterial(isBlue: true);
                    _nextTintSweep = Time.unscaledTime + 0.15f;
                    _nextBakeRetryAt = Time.unscaledTime + 0.25f;
                    TintChessPieces(isBlueMode: true, forceDiscover: true);
                    ExpansionCore.DebugInfo("[ExpandedChess] Blue Chess awakened via Mora-Jai Blue corners.");
                }
                else if (color == MoraJaiColor.Red)
                {
                    RedChessActiveToday = true;
                    EnsureLitTileMaterial(isBlue: false);
                    _nextTintSweep = Time.unscaledTime + 0.15f;
                    _nextBakeRetryAt = Time.unscaledTime + 0.25f;
                    TintChessPieces(isBlueMode: false, forceDiscover: true);
                    HideAlreadyShatteredRedPiecesOnBoard();
                    ExpansionCore.DebugInfo("[ExpandedChess] Red Chess awakened via Mora-Jai Red corners.");
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[ExpandedChess] OnMoraJaiHouseTriggered error: {ex}");
            }
        }

        private void OnRoomPlaced(Transform roomRoot, string roomName)
        {
            try
            {
                ScanNewlyDraftedRooms(force: true);
                SigilManager.CheckDraftLock();
                if (BlueChessActiveToday || RedChessActiveToday)
                {
                    _nextTintSweep = Time.unscaledTime + 0.15f;
                    _nextBakeRetryAt = Time.unscaledTime + 0.25f;
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[ExpandedChess] OnRoomPlaced error: {ex}");
            }
        }

        private void OnDraftedRoomChanged(string roomName)
        {
            try
            {
                ScanNewlyDraftedRooms(force: true);

                if (!RedTrialFailedToday && string.Equals(ActiveRedTrialToday, TrialRedRook, StringComparison.OrdinalIgnoreCase))
                {
                    HandleRookRoomTransition(roomName);
                }

                EvaluateActiveRedTrial();

                if (BlueChessActiveToday || RedChessActiveToday)
                {
                    ResetUnpaintedLoadedScanAttempts();
                    _nextTintSweep = Time.unscaledTime + 0.15f;
                    _nextBakeRetryAt = Time.unscaledTime + 0.20f;
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[ExpandedChess] OnDraftedRoomChanged error: {ex}");
            }
        }

        // --------------------------------------------------------------------
        // Dawn Armed Trial Activation (Curse Mode for Red Pawn, Shadow for Red Rook, etc.)
        // --------------------------------------------------------------------
        private void ApplyDawnArmedTrialIfReady()
        {
            if (BluePrinceFramework.Persistence.QuickSaveRuntimeGate.IsQuickLoadActive) return;
            if (!ExpansionSaveState.IsSlotLoaded) return;
            EnsureSaveListsValid();

            string armed = ExpansionSaveState.Current.ArmedRedChessTrial;
            if (string.IsNullOrEmpty(armed))
            {
                _dawnSetupApplied = true;
                return;
            }

            if (GameBridge.Count("Steps") <= 0) return;
            // Wait until /__SYSTEM/HUD/Steps is active (after DAY finishes morning step bonuses)
            var sysRoot = GameBridge.FindSceneObject("__SYSTEM");
            var hudStepsTf = sysRoot != null ? sysRoot.transform.Find("HUD/Steps") : null;
            if (hudStepsTf == null || !hudStepsTf.gameObject.activeInHierarchy) return;

            _dawnSetupApplied = true;

            // Consume the armed flag for today so the player is never permanently locked into a challenge on future days
            ExpansionSaveState.Current.ArmedRedChessTrial = "";
            ExpansionSaveState.Save();

            _redTrialLockedForToday = true;
            _advancedEntranceRedTrialId = armed;
            ActivateRedTrialNow(armed, isDawnStart: true);
            if (_entrancePiecesPopulated)
                StartAdvanceEntranceRedPiece(armed);
        }

        private void ActivateRedTrialNow(string trialId, bool isDawnStart)
        {
            if (string.IsNullOrEmpty(trialId)) return;

            ActiveRedTrialToday = trialId;
            RedTrialFailedToday = false;

            if (string.Equals(trialId, TrialRedPawn, StringComparison.OrdinalIgnoreCase))
            {
                ApplySameDayCurseMode();
                SigilManager.ClearCarriedMementosForRedPawn();
                ExpansionCore.DebugInfo("[ExpandedChess] Red Pawn active: Curse Mode enabled + all Travel Mementos disabled + 0 Red Rooms.");
            }
            else if (string.Equals(trialId, TrialRedRook, StringComparison.OrdinalIgnoreCase))
            {
                ArmRookShadowForCurrentRoom(isDawnStart);
                ExpansionCore.DebugInfo("[ExpandedChess] Red Rook active: Alzara's Stalking Shadow armed.");
            }
            else if (string.Equals(trialId, TrialRedQueen, StringComparison.OrdinalIgnoreCase))
            {
                ExpansionCore.DebugInfo("[ExpandedChess] Red Queen active: Full Blue Court (45/45 Blue rooms; partially blue rooms allowed).");
            }

            World.BelvedereController.NotifyRedTrialChanged();
        }

        /// <summary>
        /// Engages vanilla Blue Prince Curse Mode mechanics strictly for today's run without
        /// overwriting permanent `CURSE MODE` on `/Global Persitent Manager` (so normal saves never lock into Curse Mode).
        /// Verified against DAY FSM State 70 (CURSE MODE CHECK).
        /// </summary>
        private static void ApplySameDayCurseMode()
        {
            try
            {
                var sysRoot = GameBridge.FindSceneObject("__SYSTEM");

                // 1. Enable real vanilla Curse drafting penalties on PLAN MANAGEMENT
                var pm = (sysRoot != null ? sysRoot.transform.Find("THE DRAFT/PLAN MANAGEMENT")?.gameObject : null)
                    ?? GameBridge.FindSceneObject("PLAN MANAGEMENT");
                if (pm != null)
                {
                    var fsms = pm.GetComponents<PlayMakerFSM>();
                    for (int i = 0; i < fsms.Length; i++)
                    {
                        var v = fsms[i]?.FsmVariables?.FindFsmBool("Curse");
                        if (v != null) { v.Value = true; break; }
                    }
                }

                // 2. Set steps to canonical Curse Mode starting steps (13) via /__SYSTEM/HUD/Steps
                //    (Never use bare GameBridge.FindSceneObject("Steps"): 17 unrelated icon/stair objects share that name!)
                const int curseSteps = 13;
                int beforeSteps = GameBridge.Count("Steps");
                bool updatedViaHud = false;
                if (beforeSteps >= 0)
                {
                    int delta = curseSteps - beforeSteps;
                    if (delta == 0)
                    {
                        updatedViaHud = true;
                    }
                    else if (GameBridge.Give("Steps", delta, sound: false))
                    {
                        updatedViaHud = GameBridge.Count("Steps") == curseSteps;
                    }
                }

                if (!updatedViaHud)
                {
                    var stepsGo = sysRoot != null ? sysRoot.transform.Find("HUD/Steps")?.gameObject : null;
                    if (stepsGo != null)
                    {
                        var fsms = stepsGo.GetComponents<PlayMakerFSM>();
                        for (int i = 0; i < fsms.Length; i++)
                        {
                            var vars = fsms[i]?.FsmVariables;
                            var sv = vars?.FindFsmInt("STEPS");
                            if (sv != null)
                            {
                                sv.Value = curseSteps;
                                var targetVar = vars.FindFsmInt("target steps");
                                if (targetVar != null) targetVar.Value = curseSteps;
                                var oldVar = vars.FindFsmInt("old steps");
                                if (oldVar != null) oldVar.Value = curseSteps;
                                break;
                            }
                        }

                        var updaterTf = stepsGo.transform.Find("Step Updater");
                        var updaterFsm = updaterTf != null ? updaterTf.GetComponent<PlayMakerFSM>() : null;
                        if (updaterFsm != null && updaterFsm.gameObject.activeInHierarchy)
                            updaterFsm.SendEvent("Update");

                        var numTf = stepsGo.transform.Find("Steps Icon/step rotator/Steps #");
                        var tmp = numTf != null ? numTf.GetComponent<TextMeshPro>() : stepsGo.GetComponentInChildren<TextMeshPro>(true);
                        if (tmp != null) tmp.text = curseSteps.ToString();
                    }
                }

                ExpansionCore.DebugInfo(
                    $"[ExpandedChess] Red Pawn Curse Mode: Steps {beforeSteps} -> {GameBridge.Count("Steps")} (viaHud={updatedViaHud}).");

                // 3. Mirror vanilla Blueprint Curse badge (1 day — current day only) & subtle cursed dusk fog
                var bp = NativeBlueprintUi.BlueprintMenuGo;
                if (bp != null)
                {
                    var bless = bp.transform.Find("BLESSING MENU");
                    if (bless != null) bless.gameObject.SetActive(false);
                    var curse = bp.transform.Find("CURSE");
                    if (curse != null)
                    {
                        curse.gameObject.SetActive(true);

                        var pfsm = ExpansionSceneCache.GetPersistentFsm();
                        string persBlessing = pfsm?.FsmVariables?.FindFsmString("Blessing")?.Value ?? "";
                        int persDays = pfsm?.FsmVariables?.FindFsmInt("Blessing Days")?.Value ?? 0;
                        bool hasLongerVanillaCurse =
                            string.Equals(persBlessing.Trim(), "Curse", StringComparison.OrdinalIgnoreCase) && persDays > 0;
                        if (!hasLongerVanillaCurse)
                        {
                            var timeNumTf = curse.Find("Blessing Default (1)/Small Box/TIME NUMBER");
                            var timeNumTmp = timeNumTf != null ? timeNumTf.GetComponent<TMP_Text>() : null;
                            if (timeNumTmp != null)
                            {
                                timeNumTmp.text = "1";
                                timeNumTmp.ForceMeshUpdate(true, true);
                            }
                        }
                    }
                }

                RenderSettings.fogColor = new Color(0.1255f, 0.0f, 0.0118f, 1.0f);
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[ExpandedChess] ApplySameDayCurseMode warning: {ex.Message}");
            }
        }

        private static bool HasRedChessBoardUnlocked()
        {
            var cur = ExpansionSaveState.Current;
            if (cur == null) return false;
            if (cur.RedChessBoardUnlocked) return true;
            if (cur.ShatteredRedChessPieces != null && cur.ShatteredRedChessPieces.Count > 0) return true;
            if (!string.IsNullOrEmpty(cur.ArmedRedChessTrial)) return true;
            return false;
        }


        // --------------------------------------------------------------------
        // Developer Debug Helpers (used exclusively by [F] ExpansionDebugMenu)
        // --------------------------------------------------------------------
#if DEBUG
        public static void DebugUnlockEntranceHallChessBoard()
        {
            PermanentUnlockManager.PersistUnlock(EntranceChessBlueUnlockId, saveNow: true);
            ExpansionSaveState.Current.EntranceHallChessBoardUnlocked = true;
            ExpansionSaveState.Save();
            _instance?.TrySpawnEntranceHallChessBoard();
        }

        public static void DebugUnlockRedChessBoard()
        {
            PermanentUnlockManager.PersistUnlock(EntranceChessRedUnlockId, saveNow: true);
            ExpansionSaveState.Current.RedChessBoardUnlocked = true;
            ExpansionSaveState.Save();
            _instance?.TrySpawnEntranceHallChessBoard();
        }

        public static bool DebugTriggerChessPermanentUnlockSequence(bool isBlue, bool forceReplay = false)
        {
            string id = isBlue ? EntranceChessBlueUnlockId : EntranceChessRedUnlockId;
            return PermanentUnlockManager.TriggerUnlock(id, preFadeAnimDelay: 0.55f, cameraLookTarget: null, forceReplayEvenIfUnlocked: forceReplay);
        }

        public static void DebugToggleSampleDefeatedRedPieces()
        {
            EnsureSaveListsValid();
            var list = ExpansionSaveState.Current.ShatteredRedChessPieces;
            if (list.Count > 0)
            {
                list.Clear();
            }
            else
            {
                list.Add(TrialRedPawn);
                list.Add(TrialRedRook);
            }
            ExpansionSaveState.Current.RedChessBoardUnlocked = true;
            ExpansionSaveState.Save();
            _instance?.TrySpawnEntranceHallChessBoard();
        }

        public static void DebugOpenRedChessMenu()
        {
            DebugUnlockRedChessBoard();
            RedChessActiveToday = true;
            _instance?.OpenRedTrialInspectConfirm(TrialRedKing);
        }

        public static void DebugOpenRedTrialConfirm(string trialId)
        {
            RedChessActiveToday = true;
            _instance?.OpenRedTrialInspectConfirm(trialId);
        }

        public static void DebugOpenEntranceChessMenu()
        {
            DebugUnlockEntranceHallChessBoard();
            int cur = GetCurrentBaseChessPower();
            _instance?.OpenBaseChessPowerConfirm(cur >= BasePowerPawn && cur <= BasePowerKing ? cur : BasePowerKing);
        }

        public static void DebugOpenBasePowerConfirm(int powerId)
        {
            DebugUnlockEntranceHallChessBoard();
            _instance?.OpenBaseChessPowerConfirm(powerId);
        }

        public static void DebugToggleAll8RubiesToday()
        {
            if (_rubiesPickedUpToday.Count >= KingRubiesRequired)
            {
                _rubiesPickedUpToday.Clear();
                _rubiesWithheldFromGemsToday = 0;
            }
            else
            {
                for (int i = 0; i < AllCanonicalRubyIds.Length; i++)
                    _rubiesPickedUpToday.Add(AllCanonicalRubyIds[i]);
                _rubiesWithheldFromGemsToday = KingRubiesRequired;
            }
            _instance?.NotifyRedKingHudCounterChanged(pulse: true);
        }
#endif

#if DEBUG
        private static readonly (string Name, Vector3 LocalPos, Vector3 LocalEuler)[] CanonicalSmallPieces =
        {
            ("Pawn Piece",   new Vector3(33.114f, -14.0417f, 21.808f),  new Vector3(0f, 159.0402f, 0f)),
            ("Knight Piece", new Vector3(33.083f, -14.049f,  21.668f),  new Vector3(0f, 159.0402f, 0f)),
            ("Bishop Piece", new Vector3(32.933f, -14.042f,  21.704f),  new Vector3(0f,  96.9137f, 0f)),
            ("King Piece",   new Vector3(31.798f, -14.044f,  21.793f),  new Vector3(0f, 207.4167f, 0f)),
            ("Rook Piece",   new Vector3(31.963f, -14.0423f, 21.7231f), new Vector3(0f, 159.0402f, 0f)),
            ("Queen Piece",  new Vector3(31.829f, -14.038f,  21.584f),  new Vector3(0f, 180.5511f, 0f))
        };

        private static readonly (string Name, Vector3 LocalPos)[] CanonicalChessPanels =
        {
            ("Chess Panel-pawn",   new Vector3( 6.4879f, -24.401f, 51.057f)),
            ("Chess Panel-knight", new Vector3(24.57f,   -24.192f, 60.63f)),
            ("Chess Panel-queen",  new Vector3(43.47f,   -24.185f, 59.89f)),
            ("Chess Panel-king",   new Vector3(62.7898f, -24.38f,  49.2941f)),
            ("Chess Panel-bishop", new Vector3(40.6273f, -24.38f,  60.129f)),
            ("Chess Panel-rook",   new Vector3(72.315f,  -24.174f, 15.619f))
        };

        private static readonly (string Name, Vector3 LocalPos, Vector3 LocalEuler)[] CanonicalBigPieces =
        {
            ("Big Pawn",   new Vector3(39.774f, -14.94f,  18.261f), new Vector3(0f, 132.4144f, 0f)),
            ("Big Knight", new Vector3(37.45f,  -14.94f,  15.095f), new Vector3(0f, 132.4144f, 0f)),
            ("Big Bishop", new Vector3(27.192f, -14.791f, 15.193f), new Vector3(0f, 155.4145f, 0f)),
            ("Big Queen",  new Vector3(34.32f,  -14.88f,  13.26f),  new Vector3(0f, 136.1351f, 0f)),
            ("Big King",   new Vector3(30.435f, -14.88f,  13.291f), new Vector3(0f, 198.2868f, 0f)),
            ("Big Rook",   new Vector3(25.056f, -14.922f, 18.331f), new Vector3(0f, 155.4145f, 0f))
        };

        /// <summary>
        /// Resets the Precipice underground Chess Puzzle room (not the Entrance Hall board) back to its
        /// canonical unsolved base state: all 6 small chess pieces returned to their starting off-table
        /// positions, all 45 board squares cleared & unlit, ChessGameManager & CHESS FSM & initial click
        /// reset, Chess Panels closed at base positions, Big Pieces hidden & restored, and any Blue/Red
        /// chess piece tinting & same-day Precipice locks cleared.
        /// </summary>
        public static bool DebugResetPrecipiceChessPuzzle()
        {
            return _instance != null && _instance.ResetPrecipiceChessPuzzleInternal();
        }

        private bool ResetPrecipiceChessPuzzleInternal()
        {
            try
            {
                // 1. Close any open chess popups / native solution overlays
                NativeChessPopup.Reset();
                _handledCurrentChessSolve = false;
                _pendingPermanentUnlockColor = PendingChessUnlockColor.None;
                _pendingUnlockWaitStartedAt = 0f;
                _solveAnimState4EnteredAt = 0f;

                Transform uiRoot = NativeBlueprintUi.UiCamera != null
                    ? NativeBlueprintUi.UiCamera.transform
                    : GameObject.Find("/UI OVERLAY CAM")?.transform;
                if (uiRoot != null)
                {
                    SetChildActive(uiRoot, "CHESS SOLUTION", false);
                    SetChildActive(uiRoot, "CHESS PIECES", false);
                }

                // 2. Locate Precipice Chess Room via O(depth) lookup under /UNDERGROUND
                var ug = ExpansionSceneCache.GetUndergroundRoot();
                Transform chessRoom = ug != null
                    ? ug.transform.Find("Candle Room/_CULLABLE - candle room/_STATIC/cullabe - PRECiPICE/Chess Room")
                    : null;
                if (chessRoom == null)
                {
                    ExpansionCore.Log.Warning("[ExpandedChess] Could not locate Precipice Chess Room to reset.");
                    return false;
                }

                Transform gameplay = chessRoom.Find("_GAMEPLAY");
                Transform cgmTf = gameplay != null ? gameplay.Find("ChessGameManager") : null;
                var cgm = cgmTf != null ? cgmTf.GetComponent<ChessGameManager>() : null;

                // 3. Exit active table camera/puzzle cleanly if player triggered reset mid-puzzle
                bool wasInPuzzle = cgm != null && cgm.isGameActive;
                if (cgm != null)
                {
                    try { cgm.DisablePuzzle(); } catch { }
                    cgm.isGameActive = false;
                    cgm.currentPiece = null;
                    cgm._hoveredPiece = -1;
                    cgm._selectedPiece = -1;
                    cgm._selectedCell = -1;
                    cgm.pawnPos = 0;
                    cgm.knightPos = 0;
                    cgm.bishopPos = 0;
                    cgm.kingPos = 0;
                    cgm.rookPos = 0;
                    cgm.queenPos = 0;

                    ClearChessCellList(cgm.Cells);
                    ClearChessCellList(cgm.OffTableCells);
                    ClearChessCellList(cgm._allCells);
                    if (cgm.LeftDrop != null) { cgm.LeftDrop.AssignedPiece = null; try { cgm.LeftDrop.SetSelection(false); } catch { } }
                    if (cgm.RightDrop != null) { cgm.RightDrop.AssignedPiece = null; try { cgm.RightDrop.SetSelection(false); } catch { } }
                }

                if (wasInPuzzle)
                {
                    var player = ExpansionSceneCache.GetPlayerObject();
                    if (player != null)
                    {
                        var fpc = player.GetComponent<FirstPersonController>();
                        if (fpc != null) fpc.enabled = true;
                    }
                    var gmObj = GameObject.Find("/Global Manager");
                    if (gmObj != null)
                    {
                        var gmFsms = gmObj.GetComponents<PlayMakerFSM>();
                        for (int i = 0; i < gmFsms.Length; i++)
                        {
                            var nc = gmFsms[i]?.FsmVariables?.FindFsmInt("NewCursor");
                            if (nc != null) { nc.Value = 2; break; }
                        }
                    }
                }

                // 4. Reset all 45 ChessTable squares (unassign, hide highlights, send 'deactivate' to clear lit tile material)
                Transform chessTable = gameplay != null ? gameplay.Find("ChessTable") : null;
                if (chessTable != null)
                {
                    for (int tileIdx = 1; tileIdx <= 45; tileIdx++)
                    {
                        Transform tileTf = chessTable.Find(tileIdx.ToString());
                        if (tileTf == null) continue;
                        var cell = tileTf.GetComponent<ChessCell>();
                        if (cell != null)
                        {
                            cell.AssignedPiece = null;
                            try { cell.SetSelection(false); } catch { }
                        }
                        var hl = tileTf.Find("Highlight_selector");
                        if (hl != null && hl.gameObject.activeSelf) hl.gameObject.SetActive(false);

                        var tileFsms = tileTf.GetComponents<PlayMakerFSM>();
                        for (int f = 0; f < tileFsms.Length; f++)
                        {
                            var tfsm = tileFsms[f];
                            if (tfsm == null) continue;
                            tfsm.enabled = true;
                            try
                            {
                                if (tfsm.gameObject.activeInHierarchy)
                                    tfsm.SendEvent("deactivate");
                                else if (tfsm.Fsm != null)
                                    tfsm.Fsm.SetState("State 1");
                            }
                            catch { }
                        }
                    }
                }

                // Clear drop zone highlights
                Transform dropZones = gameplay != null ? gameplay.Find("Drop zones") : null;
                if (dropZones != null)
                {
                    SetChildActive(dropZones, "drop_left/drop_left (highlight)", false);
                    SetChildActive(dropZones, "drop_right/drop_right (highlight)", false);
                }

                // 5. Restore all 6 small chess pieces back to their exact canonical off-table Precipice spots
                Transform smallPiecesRoot = gameplay != null ? gameplay.Find("CHESS PIECES") : null;
                if (smallPiecesRoot != null)
                {
                    smallPiecesRoot.gameObject.SetActive(true);
                    smallPiecesRoot.localPosition = new Vector3(5.0738f, -2.9574f, 4.7767f);
                    smallPiecesRoot.localRotation = Quaternion.Euler(0f, 2.6352f, 0f);
                    smallPiecesRoot.localScale = new Vector3(0.8181f, 0.8181f, 0.8181f);

                    for (int i = 0; i < CanonicalSmallPieces.Length; i++)
                    {
                        var spec = CanonicalSmallPieces[i];
                        Transform pTf = smallPiecesRoot.Find(spec.Name);
                        if (pTf == null) continue;

                        KillTweenSafe(pTf);
                        pTf.gameObject.SetActive(true);
                        pTf.localPosition = spec.LocalPos;
                        pTf.localRotation = Quaternion.Euler(spec.LocalEuler);

                        var cp = pTf.GetComponent<ChessPiece>();
                        if (cp != null)
                        {
                            cp.initialPosition = pTf.position;
                            cp.initialRotation = pTf.rotation;
                            cp.targetPosition = pTf.position;
                            cp.targetRotation = pTf.rotation;
                            cp.AssignedCell = null;
                            try { cp.SetSelection(false); } catch { }
                            try { cp.SetCollisions(true); } catch { }

                            if (cgm != null && cgm.OffTableCells != null && cgm.OffTableCells.Count > 0)
                            {
                                try
                                {
                                    var offCell = cgm.GetClosestFree(pTf.position, cgm.OffTableCells, cp);
                                    if (offCell != null)
                                    {
                                        try { offCell.RecalculateTargetPoint(); } catch { }
                                        offCell.AssignPiece(cp);
                                        // Keep piece snapped cleanly at canonical spot
                                        cp.targetPosition = pTf.position;
                                        cp.targetRotation = pTf.rotation;
                                    }
                                }
                                catch { }
                            }
                        }

                        var renderers = pTf.GetComponentsInChildren<Renderer>(true);
                        for (int r = 0; r < renderers.Length; r++)
                            if (renderers[r] != null) renderers[r].enabled = true;

                        SetChildActive(pTf, "Highlight_selector", false);
                        SetChildActive(pTf, "Highlight_selector #2", true);

                        // Reset child OUT_* PlayMakerFSM to Prestate
                        var pieceFsms = pTf.GetComponentsInChildren<PlayMakerFSM>(true);
                        for (int f = 0; f < pieceFsms.Length; f++)
                            ResetFsmStateSafe(pieceFsms[f], "Prestate");
                    }
                }

                // 6. Reset CHESS FSM variables & state
                Transform chessFsmTf = cgmTf != null ? cgmTf.Find("CHESS FSM") : null;
                if (chessFsmTf != null)
                {
                    chessFsmTf.gameObject.SetActive(true);
                    var cfsm = chessFsmTf.GetComponent<PlayMakerFSM>();
                    if (cfsm != null)
                    {
                        cfsm.enabled = true;
                        if (cfsm.FsmVariables != null)
                        {
                            var bools = cfsm.FsmVariables.BoolVariables;
                            if (bools != null)
                                for (int i = 0; i < bools.Length; i++)
                                    if (bools[i] != null) bools[i].Value = false;

                            var ints = cfsm.FsmVariables.IntVariables;
                            if (ints != null)
                                for (int i = 0; i < ints.Length; i++)
                                    if (ints[i] != null) ints[i].Value = 0;

                            var floats = cfsm.FsmVariables.FloatVariables;
                            if (floats != null)
                                for (int i = 0; i < floats.Length; i++)
                                    if (floats[i] != null) floats[i].Value = 0f;

                            var strs = cfsm.FsmVariables.StringVariables;
                            if (strs != null)
                                for (int i = 0; i < strs.Length; i++)
                                    if (strs[i] != null) strs[i].Value = "";

                            var gos = cfsm.FsmVariables.GameObjectVariables;
                            if (gos != null)
                                for (int i = 0; i < gos.Length; i++)
                                    if (gos[i] != null) gos[i].Value = null;
                        }
                        ResetFsmStateSafe(cfsm, "State 1");
                    }
                }

                // 7. Reset initial click & exit/camera helper objects
                if (gameplay != null)
                {
                    Transform initClick = gameplay.Find("initial click");
                    if (initClick != null)
                    {
                        initClick.gameObject.SetActive(true);
                        var cols = initClick.GetComponents<BoxCollider>();
                        for (int i = 0; i < cols.Length; i++)
                            if (cols[i] != null) cols[i].enabled = true;
                        ResetFsmStateSafe(initClick.GetComponent<PlayMakerFSM>(), "Prestate");
                    }

                    Transform leftExit = gameplay.Find("Left - Exit Collider");
                    if (leftExit != null)
                    {
                        ResetFsmStateSafe(leftExit.GetComponent<PlayMakerFSM>(), "Prestate");
                        leftExit.gameObject.SetActive(false);
                    }
                    Transform rightExit = gameplay.Find("Right - Exit Collider");
                    if (rightExit != null)
                    {
                        ResetFsmStateSafe(rightExit.GetComponent<PlayMakerFSM>(), "Prestate");
                        rightExit.gameObject.SetActive(false);
                    }

                    SetChildActive(gameplay, "Chess Angle Reference", false);
                    SetChildActive(gameplay, "Exit Angle", false);
                    SetChildActive(gameplay, "Solution Angle", false);

                    // Restore Castle Secret wall/panels & pause CASTLECHECK so a permanent save Castle=true
                    // flag does not immediately re-open the Bishop wall or swap Big King/Big Rook on reset.
                    Transform castleCheck = gameplay.Find("CASTLECHECK");
                    if (castleCheck != null)
                    {
                        var ccFsm = castleCheck.GetComponent<PlayMakerFSM>();
                        if (ccFsm != null)
                            ccFsm.enabled = false;
                    }

                    SetChildActive(gameplay, "Fake Bishop Wall", true);
                    SetChildActive(gameplay, "Bishop Footstool", true);
                    SetChildActive(gameplay, "Castle Side Panels", true);
                    SetChildActive(gameplay, "Castle Secret", false);
                }

                // 8. Deactivate Big Pieces + Animation + CASTLE FIRST (before restoring Chess Panels!)
                //    so Animation's State 1 OnEnter cannot re-fire DOTween and raise Chess Panels back to Y=5.71!
                Transform bigPiecesRoot = chessRoom.Find("Big Pieces");
                if (bigPiecesRoot != null)
                {
                    Transform animTf = bigPiecesRoot.Find("Animation");
                    if (animTf != null)
                        animTf.gameObject.SetActive(false);

                    Transform castleTf = bigPiecesRoot.Find("CASTLE");
                    if (castleTf != null)
                        castleTf.gameObject.SetActive(false);

                    bigPiecesRoot.gameObject.SetActive(false);
                    KillTweenSafe(bigPiecesRoot);

                    if (animTf != null)
                    {
                        var animFsm = animTf.GetComponent<PlayMakerFSM>();
                        if (animFsm != null)
                        {
                            var doneVar = animFsm.FsmVariables?.FindFsmBool("done it");
                            if (doneVar != null) doneVar.Value = false;
                            if (animFsm.Fsm != null) animFsm.Fsm.RestartOnEnable = true;
                            ResetFsmStateSafe(animFsm, "State 1");
                        }
                    }

                    if (castleTf != null)
                    {
                        var castleFsm = castleTf.GetComponent<PlayMakerFSM>();
                        if (castleFsm != null)
                        {
                            if (castleFsm.Fsm != null) castleFsm.Fsm.RestartOnEnable = true;
                            ResetFsmStateSafe(castleFsm, "State 9");
                        }
                    }

                    for (int i = 0; i < CanonicalBigPieces.Length; i++)
                    {
                        var bSpec = CanonicalBigPieces[i];
                        Transform bp = bigPiecesRoot.Find(bSpec.Name);
                        if (bp == null) continue;
                        KillTweenSafe(bp);
                        bp.gameObject.SetActive(true);
                        bp.localPosition = bSpec.LocalPos;
                        bp.localRotation = Quaternion.Euler(bSpec.LocalEuler);

                        var rs = bp.GetComponentsInChildren<Renderer>(true);
                        for (int r = 0; r < rs.Length; r++)
                            if (rs[r] != null) rs[r].enabled = true;

                        var cs = bp.GetComponentsInChildren<BoxCollider>(true);
                        for (int c = 0; c < cs.Length; c++)
                            if (cs[c] != null) cs[c].enabled = true;

                        var bpFsm = bp.GetComponent<PlayMakerFSM>();
                        if (bpFsm != null && bpFsm.Fsm != null) bpFsm.Fsm.RestartOnEnable = true;
                        ResetFsmStateSafe(bpFsm, "Prestate");
                    }
                }

                // 9. Restore Chess Panels (stone alcove doors) back to closed canonical positions AFTER Animation is off
                Transform panelsRoot = chessRoom.Find("Chess Panels");
                if (panelsRoot != null)
                {
                    KillTweenSafe(panelsRoot);
                    panelsRoot.gameObject.SetActive(true);
                    panelsRoot.localPosition = Vector3.zero;
                    panelsRoot.localRotation = Quaternion.identity;

                    for (int i = 0; i < CanonicalChessPanels.Length; i++)
                    {
                        var pSpec = CanonicalChessPanels[i];
                        Transform panel = panelsRoot.Find(pSpec.Name);
                        if (panel == null) continue;
                        KillTweenSafe(panel);
                        panel.gameObject.SetActive(true);
                        panel.localPosition = pSpec.LocalPos;
                    }
                    Transform queenInner = panelsRoot.Find("Chess Panel-queen/Chess Panel (6)");
                    if (queenInner != null)
                    {
                        KillTweenSafe(queenInner);
                        queenInner.gameObject.SetActive(true);
                        queenInner.localPosition = new Vector3(0f, -24.012f, 0f);
                    }
                }

                // 10. Restore any Blue/Red Mora-Jai tinted materials & clear same-day Precipice chess state
                RestoreOriginalChessPieceMaterials();
                BlueChessActiveToday = false;
                RedChessActiveToday = false;
                ActiveRedTrialToday = "";
                RedTrialFailedToday = false;
                _redTrialLockedForToday = false;
                _nextTintSweep = 0f;
                _wasInChessChamber = false;
                World.BelvedereController.NotifyRedTrialChanged();
                World.TravelMementoDisplay.RefreshAllTableDisplays();

                Physics.SyncTransforms();
                ExpansionCore.DebugInfo("[ExpandedChess] Reset Precipice Chess Puzzle to canonical base state.");
                GameBridge.ShowMessage("[Debug] Precipice Chess Puzzle reset to base state.", 3.2f);
                return true;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[ExpandedChess] DebugResetPrecipiceChessPuzzle error: {ex}");
                return false;
            }
        }
#endif

        private void ResetBakedChessTrackingForReload()
        {
            DestroyClonedBakedMeshesOnNewDay();
            _paintedBakedFilterIds.Clear();
            _trackedBakedChessRooms.Clear();
            _trackedBakedRoomKeys.Clear();
            _scannedStandaloneRoomIds.Clear();
            _lastBlueChessPoolCount = -1;
            _lastRedChessPoolCount = -1;
            _cachedStandaloneCullingTf = null;
            _standaloneCullingRetryAt = 0f;
            _tintedBlueRenderers.Clear();
            _tintedRedRenderers.Clear();
            _originalMaterialsByRendererId.Clear();
            _nextBakeRetryAt = 0f;
        }

        private void ResetUnpaintedLoadedScanAttempts()
        {
            for (int i = 0; i < _trackedBakedChessRooms.Count; i++)
            {
                var entry = _trackedBakedChessRooms[i];
                if (entry != null && (entry.Records.Count == 0 || entry.Specs.Count > 1))
                    entry.LoadedScanAttempts = 0;
            }
        }

        private void RestoreOriginalChessPieceMaterials()
        {
            for (int i = 0; i < _originalBakedMeshes.Count; i++)
            {
                var rec = _originalBakedMeshes[i];
                if (rec == null) continue;
                try
                {
                    if (rec.Filter != null && rec.OriginalMesh != null)
                        rec.Filter.sharedMesh = rec.OriginalMesh;
                    if (rec.Renderer != null && rec.OriginalMaterials != null && rec.OriginalMaterials.Length > 0)
                        rec.Renderer.sharedMaterials = rec.OriginalMaterials;
                    if (rec.ClonedMesh != null)
                        Object.Destroy(rec.ClonedMesh);
                }
                catch { }
            }
            _originalBakedMeshes.Clear();
            _paintedBakedFilterIds.Clear();
            _trackedBakedChessRooms.Clear();
            _trackedBakedRoomKeys.Clear();
            _scannedStandaloneRoomIds.Clear();
            _lastBlueChessPoolCount = -1;
            _lastRedChessPoolCount = -1;
            _nextBakeRetryAt = 0f;

            foreach (var kv in _originalMaterialsByRendererId)
            {
                var r = kv.Value.Renderer;
                var orig = kv.Value.OriginalMats;
                if (r != null && orig != null && orig.Length > 0)
                {
                    try { r.sharedMaterials = orig; } catch { }
                }
            }
            _tintedBlueRenderers.Clear();
            _tintedRedRenderers.Clear();
            _originalMaterialsByRendererId.Clear();
        }

        private static void ClearChessCellList(Il2CppSystem.Collections.Generic.List<ChessCell> cells)
        {
            if (cells == null) return;
            for (int i = 0; i < cells.Count; i++)
            {
                var cell = cells[i];
                if (cell == null) continue;
                cell.AssignedPiece = null;
                try { cell.SetSelection(false); } catch { }
            }
        }

        private static void ResetFsmStateSafe(PlayMakerFSM fsm, string targetState)
        {
            if (fsm == null) return;
            try
            {
                fsm.enabled = true;
                if (fsm.Fsm != null && !string.IsNullOrEmpty(targetState))
                    fsm.Fsm.SetState(targetState);
            }
            catch { }
        }

        private static void KillTweenSafe(Transform tf)
        {
            if (tf == null) return;
            try { Il2CppDG.Tweening.ShortcutExtensions.DOKill(tf, false); } catch { }
            try { Il2CppDG.Tweening.DOTween.Kill(tf, false); } catch { }
            try { Il2CppDG.Tweening.DOTween.Kill(tf.gameObject, false); } catch { }
        }
    }
}
