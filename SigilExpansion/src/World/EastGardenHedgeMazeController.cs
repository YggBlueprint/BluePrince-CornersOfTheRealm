using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Threading.Tasks;
using BluePrinceFramework.Assets;
using BluePrinceRooms;
using Il2Cpp;
using UnityEngine;
using UnityEngine.Rendering;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// Integrates the formally verified Rev. 2 East Garden Hedge Maze & 2x2 Wildflower Carpets
    /// into Mount Holly Estate (level2, GroundPanel 2c..8c: X=[61.20..70.80], Z=[27.20..86.70], Y=0.00).
    ///
    /// Features:
    ///   - 5 x 17 braided labyrinth (101 walkable edges, 7 exits: S1-S3, N1-N3, ST aligned to vanilla
    ///     Stone Arbor & Man Statue B at Z=46.44m — vanilla statue & arbor stay untouched in level2!).
    ///   - 74 curb-less 2x2 full-path-width wildflower carpets (296 instanced sub-tiles built from
    ///     12 lean reusable OBJs: 4 species x 3 organic variants, tinted across all 8 canonical colors
    ///     and combined into 4 static spatial chunks for ultra-low draw calls).
    ///   - 100% pure-managed off-thread OBJ parsing (zero UnityEngine/Il2Cpp calls on Task.Run).
    ///   - Silent puzzle tracking (ZERO per-step audio cues on any path; rewards TBD -> debug text on succeed):
    ///       1. Solution 1 (No Red Flowers -> ST): Unique start S3 (4,0) -> ST (4,5) [West Arch, 14 cells;
    ///          2 tempting straight-North Red Rose corridors at (4,1) and (3,3)].
    ///       2. Solution 2 (Rosewary / No Roses -> ST): Unique start N3 (4,16) -> ST (4,5) [34 cells].
    ///          Halfway through (~17 unique Rose-free cells), starts Auravei's music progression
    ///          (`Baroness 1` -> `Baroness 2`).
    ///       3. Solution 3 (Mary's Path: ST -> Bu,Or,Bu,Bk,Bu,Rd,Bu,Pu Marigolds): 45-step 3-Island route
    ///          requiring 180° backtracking + North Lawn & South Lawn re-entries. After the 5th Marigold
    ///          (`N1`, Bu-M), starts Mary's music progression (`Southward Swan` -> `Departure`).
    /// </summary>
    public sealed class EastGardenHedgeMazeController : IExpansionModule
    {
        public string Name => "East Garden Hedge Maze";
        public int Priority => 63;

        // Maze grid bounds matching verify_maze.py & export_maze_assets.py 1:1 (shifted east of Manor stone plinth at X=61.85!)
        private const int Cols = 5;
        private const int Rows = 17;
        private const float XMin = 62.10f;
        private const float ZMin = 27.20f;
        private const float CellW = 1.80f;
        private const float CellL = 3.50f;
        private const float XMax = XMin + Cols * CellW; // 71.10
        private const float ZMax = ZMin + Rows * CellL; // 86.70
        private const float HedgeT = 0.36f;
        private const float HedgeColH = 3.10f;

        private static readonly Vector3 MazeAnchor = new Vector3(66.60f, 0.00f, 56.95f);

        private const string HedgesObjRes = "BluePrinceExpansion.Props.east_maze_hedges.obj";
        private const string LampsObjRes = "BluePrinceExpansion.Props.east_maze_lamps.obj";

        // Species indices: 0=R(Rose), 1=M(Marigold), 2=L(Lily), 3=T(Tulip)
        // Color indices:   0=Bu, 1=Or, 2=Bk, 3=Rd, 4=Pu, 5=Yl, 6=Pk, 7=Wh
        private const int ColorBu = 0, ColorOr = 1, ColorBk = 2, ColorRd = 3, ColorPu = 4;
        private const int SpeciesR = 0, SpeciesM = 1;

        private static readonly string[] SpeciesCodes = { "R", "M", "L", "T" };
        private static readonly string[] ColorCodes = { "Bu", "Or", "Bk", "Rd", "Pu", "Yl", "Pk", "Wh" };
        private static readonly int[] MaryColorSeq = { ColorBu, ColorOr, ColorBu, ColorBk, ColorBu, ColorRd, ColorBu, ColorPu };

        // Calibrated for live Unity Bequest__MasterMaterial _ColorTex under Mount Holly exterior twilight!
        private static readonly Color[] PetalColors =
        {
            new Color(0.20f, 0.48f, 0.94f, 1f), // 0: Bu (Mt. Holly Cobalt Blue)
            new Color(0.96f, 0.48f, 0.10f, 1f), // 1: Or (Corarica Marigold Orange)
            new Color(0.11f, 0.12f, 0.17f, 1f), // 2: Bk (Orinda Aries Velvety Charcoal-Black)
            new Color(0.86f, 0.14f, 0.18f, 1f), // 3: Rd (Fenn Aries Crimson Red)
            new Color(0.58f, 0.24f, 0.88f, 1f), // 4: Pu (Eraja Royal Violet)
            new Color(0.95f, 0.82f, 0.18f, 1f), // 5: Yl (Arch Aries Saffron Yellow)
            new Color(0.92f, 0.46f, 0.68f, 1f), // 6: Pk (Verra Dusty Rose-Pink)
            new Color(0.92f, 0.90f, 0.84f, 1f), // 7: Wh (Mora-Jai Warm Ivory)
        };

        // Exact 101 verified open edges from verify_maze.py (c1, r1, c2, r2)
        private static readonly int[,] OpenEdges =
        {
            { 0, 0, 0, 1 }, { 0, 0, 1, 0 }, { 0, 1, 0, 2 }, { 0, 1, 1, 1 },
            { 0, 2, 1, 2 }, { 0, 3, 0, 4 }, { 0, 3, 1, 3 }, { 0, 4, 0, 5 },
            { 0, 4, 1, 4 }, { 0, 5, 0, 6 }, { 0, 5, 1, 5 }, { 0, 6, 0, 7 },
            { 0, 6, 1, 6 }, { 0, 7, 0, 8 }, { 0, 8, 0, 9 }, { 0, 9, 0, 10 },
            { 0, 10, 0, 11 }, { 0, 11, 0, 12 }, { 0, 12, 0, 13 }, { 0, 13, 0, 14 },
            { 0, 14, 0, 15 }, { 0, 15, 0, 16 }, { 0, 16, 1, 16 }, { 1, 0, 2, 0 },
            { 1, 1, 1, 2 }, { 1, 2, 1, 3 }, { 1, 4, 1, 5 }, { 1, 4, 2, 4 },
            { 1, 6, 2, 6 }, { 1, 7, 2, 7 }, { 1, 8, 1, 9 }, { 1, 8, 2, 8 },
            { 1, 9, 1, 10 }, { 1, 10, 1, 11 }, { 1, 10, 2, 10 }, { 1, 11, 1, 12 },
            { 1, 12, 2, 12 }, { 1, 13, 1, 14 }, { 1, 13, 2, 13 }, { 1, 14, 1, 15 },
            { 1, 14, 2, 14 }, { 1, 15, 2, 15 }, { 1, 16, 2, 16 }, { 2, 0, 2, 1 },
            { 2, 1, 2, 2 }, { 2, 2, 2, 3 }, { 2, 4, 2, 5 }, { 2, 4, 3, 4 },
            { 2, 5, 2, 6 }, { 2, 6, 2, 7 }, { 2, 6, 3, 6 }, { 2, 7, 2, 8 },
            { 2, 8, 2, 9 }, { 2, 9, 2, 10 }, { 2, 9, 3, 9 }, { 2, 10, 2, 11 },
            { 2, 10, 3, 10 }, { 2, 11, 2, 12 }, { 2, 11, 3, 11 }, { 2, 12, 3, 12 },
            { 2, 13, 2, 14 }, { 2, 13, 3, 13 }, { 2, 14, 2, 15 }, { 2, 14, 3, 14 },
            { 2, 15, 3, 15 }, { 2, 16, 3, 16 }, { 3, 0, 3, 1 }, { 3, 0, 4, 0 },
            { 3, 1, 3, 2 }, { 3, 2, 3, 3 }, { 3, 2, 4, 2 }, { 3, 3, 3, 4 },
            { 3, 4, 4, 4 }, { 3, 5, 3, 6 }, { 3, 5, 4, 5 }, { 3, 6, 3, 7 },
            { 3, 7, 3, 8 }, { 3, 7, 4, 7 }, { 3, 8, 4, 8 }, { 3, 9, 3, 10 },
            { 3, 10, 4, 10 }, { 3, 11, 3, 12 }, { 3, 11, 4, 11 }, { 3, 12, 3, 13 },
            { 3, 12, 4, 12 }, { 3, 13, 3, 14 }, { 3, 14, 4, 14 }, { 3, 15, 3, 16 },
            { 3, 15, 4, 15 }, { 4, 0, 4, 1 }, { 4, 1, 4, 2 }, { 4, 2, 4, 3 },
            { 4, 3, 4, 4 }, { 4, 5, 4, 6 }, { 4, 6, 4, 7 }, { 4, 8, 4, 9 },
            { 4, 9, 4, 10 }, { 4, 11, 4, 12 }, { 4, 12, 4, 13 }, { 4, 13, 4, 14 },
            { 4, 15, 4, 16 },
        };

        // Exact 74 verified flower cells from verify_maze.py (c, r, colorIdx, speciesIdx)
        private static readonly int[,] FlowerDefs =
        {
            { 0, 0, 3, 1 }, { 0, 1, 7, 3 }, { 0, 2, 6, 3 }, { 0, 3, 5, 2 },
            { 0, 4, 3, 3 }, { 0, 6, 3, 2 }, { 0, 7, 6, 2 }, { 0, 8, 0, 3 },
            { 0, 9, 2, 0 }, { 0, 10, 1, 2 }, { 0, 11, 5, 0 }, { 0, 13, 4, 3 },
            { 0, 14, 7, 0 }, { 0, 15, 3, 0 }, { 0, 16, 0, 1 }, { 1, 0, 5, 1 },
            { 1, 1, 0, 0 }, { 1, 2, 4, 0 }, { 1, 3, 2, 3 }, { 1, 4, 6, 1 },
            { 1, 5, 3, 0 }, { 1, 6, 7, 1 }, { 1, 7, 1, 1 }, { 1, 8, 2, 3 },
            { 1, 9, 4, 2 }, { 1, 10, 2, 2 }, { 1, 11, 1, 2 }, { 1, 12, 3, 2 },
            { 1, 13, 0, 3 }, { 1, 14, 3, 2 }, { 1, 16, 6, 1 }, { 2, 0, 0, 1 },
            { 2, 1, 3, 0 }, { 2, 2, 6, 0 }, { 2, 3, 4, 1 }, { 2, 4, 1, 3 },
            { 2, 6, 6, 0 }, { 2, 7, 0, 1 }, { 2, 9, 1, 3 }, { 2, 10, 1, 0 },
            { 2, 11, 4, 3 }, { 2, 13, 5, 2 }, { 2, 14, 0, 0 }, { 2, 15, 0, 2 },
            { 2, 16, 2, 1 }, { 3, 0, 0, 0 }, { 3, 1, 5, 3 }, { 3, 2, 2, 2 },
            { 3, 3, 3, 0 }, { 3, 4, 2, 0 }, { 3, 5, 7, 2 }, { 3, 6, 0, 0 },
            { 3, 7, 3, 3 }, { 3, 8, 6, 2 }, { 3, 9, 3, 2 }, { 3, 10, 3, 3 },
            { 3, 11, 7, 2 }, { 3, 12, 7, 0 }, { 3, 13, 7, 3 }, { 3, 14, 4, 2 },
            { 3, 15, 5, 3 }, { 3, 16, 3, 0 }, { 4, 0, 7, 1 }, { 4, 1, 3, 0 },
            { 4, 3, 7, 3 }, { 4, 4, 5, 2 }, { 4, 7, 1, 2 }, { 4, 8, 6, 3 },
            { 4, 9, 0, 2 }, { 4, 11, 5, 3 }, { 4, 12, 6, 2 }, { 4, 14, 2, 3 },
            { 4, 15, 7, 2 }, { 4, 16, 3, 3 },
        };

        // Fast O(1) lookup grids built once statically
        private static readonly bool[,] OpenEast = new bool[Cols - 1, Rows];
        private static readonly bool[,] OpenNorth = new bool[Cols, Rows - 1];
        private static readonly sbyte[,] CellColor = new sbyte[Cols, Rows];
        private static readonly sbyte[,] CellSpecies = new sbyte[Cols, Rows];

        static EastGardenHedgeMazeController()
        {
            for (int c = 0; c < Cols; c++)
                for (int r = 0; r < Rows; r++)
                {
                    CellColor[c, r] = -1;
                    CellSpecies[c, r] = -1;
                }

            int edgeCount = OpenEdges.GetLength(0);
            for (int i = 0; i < edgeCount; i++)
            {
                int c1 = OpenEdges[i, 0], r1 = OpenEdges[i, 1];
                int c2 = OpenEdges[i, 2], r2 = OpenEdges[i, 3];
                if (c2 == c1 + 1 && r1 == r2) OpenEast[c1, r1] = true;
                else if (c1 == c2 + 1 && r1 == r2) OpenEast[c2, r1] = true;
                else if (r2 == r1 + 1 && c1 == c2) OpenNorth[c1, r1] = true;
                else if (r1 == r2 + 1 && c1 == c2) OpenNorth[c1, r2] = true;
            }

            int flCount = FlowerDefs.GetLength(0);
            for (int i = 0; i < flCount; i++)
            {
                int c = FlowerDefs[i, 0], r = FlowerDefs[i, 1];
                CellColor[c, r] = (sbyte)FlowerDefs[i, 2];
                CellSpecies[c, r] = (sbyte)FlowerDefs[i, 3];
            }
        }

        private sealed class MazeParseBundle
        {
            public RawMeshPayload Hedges;
            public RawMeshPayload Lamps;
            public RawMeshPayload[] WildflowerChunks; // 4 spatial chunks along Z (rows 0..3, 4..7, 8..11, 12..16)
        }

        private static EastGardenHedgeMazeController _instance;

        // Cross-day persistent GPU caches (parsed & uploaded once per process!)
        private static Task<MazeParseBundle> _parseTask;
        private static UploadedMeshData _cachedHedges;
        private static UploadedMeshData _cachedLamps;
        private static UploadedMeshData[] _cachedWfChunks;
        private static Texture2D _cachedBoxwoodTex;
        private static Shader _cachedBequestWindShader;
        private static Material _cachedWildflowerWindOutlineMat;
        private static Mesh _cachedRecessedRank7Mesh;
        private static float _nextWindLookupAt;
        private static readonly Dictionary<string, Material> _matCache = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);

        // Subtle sheltered-hedge-maze GPU wind sway parameters (Bequest Standard Detail - Wind):
        //   - Vertex Color.r pins roots (Y <= 0.14m -> 0) and ramps smoothly to 1.0 on the upper half/blooms (Y >= 0.46m).
        //   - Low _WindFreq (0.35 rad/m -> ~18m wavelength) keeps all 4 sub-tiles in each 2x2 patch moving cohesively in one
        //     unified gentle breeze direction (eliminating high-frequency opposite-phase pulsing between quadrants!).
        private const float FlowerWindStr = 0.013f;
        private const float FlowerWindSpeed = 14.0f;
        private const float FlowerWindFreq = 0.35f;

        // Per-day scene objects & tracking state
        private GameObject _root;
        private GameObject _collidersRoot;
        private MeshFilter _hedgesMainMf;
        private MeshFilter _hedgesHullMf;
        private MeshFilter _lampsMainMf;
        private MeshFilter _lampsHullMf;
        private readonly MeshFilter[] _wfMainMfs = new MeshFilter[4];
        private readonly MeshFilter[] _wfHullMfs = new MeshFilter[4];
        private readonly Light[] _mazeLanternLights = new Light[4];
        private readonly float[] _mazeLanternZs = { 25.92f, 25.72f, 45.32f, 47.42f };

        // Secret Garden Z-band carve-out state & per-day cached carved meshes (Option 3: zero doorway pop!)
        private bool _carveActive;
        private int _carveSgCount;
        private readonly float[] _carveSgZs = new float[4];
        private int _builtCarveSignature;
        private Mesh _carvedHedgesMain;
        private Mesh _carvedHedgesHull;
        private Mesh _carvedLampsMain;
        private Mesh _carvedLampsHull;
        private readonly Mesh[] _carvedWfMain = new Mesh[4];
        private readonly Mesh[] _carvedWfHull = new Mesh[4];

        private bool _spawnedToday;
        private bool _bouldersClearedToday;
        private bool _terrainTargetsDiscovered;
        private bool _parseQueuedToday;
        private float _parseReadyTime;
        private float _nextSlowTick;
        private float _nextTrackTick;

        // Cached East-edge intruding boulders + Addressables combined meshes holding their baked OUT_BOULDER outlines
        private readonly List<GameObject> _intrudingBoulders = new List<GameObject>(5);
        private readonly List<MeshFilter> _outlineCombinedFilters = new List<MeshFilter>(2);
        private readonly Dictionary<int, Mesh> _patchedOutlineBySourceId = new Dictionary<int, Mesh>(4);
        private readonly HashSet<int> _patchedOutlineResultIds = new HashSet<int>();

        // Cached GroundPanel 4c/Stone Arbor MeshFilter + clipped mesh cache so the circular arbor base/SW plinth
        // never protrudes through the closed hedge corner (Outer_E_S X=71.10 / WallH_4 Z=44.70) into cell (4,4)!
        private MeshFilter _stoneArborFilter;
        private readonly Dictionary<int, Mesh> _patchedArborBySourceId = new Dictionary<int, Mesh>(2);
        private readonly HashSet<int> _patchedArborResultIds = new HashSet<int>();

        // Puzzle tracking state (zero-alloc flat fields + fixed bool[] arrays!)
        private const int LocOutside = -1;
        private const int LocSouthLawn = -2;
        private const int LocNorthLawn = -3;

        private int _lastLoc = LocOutside; // 0..84 = c + r*5, or Loc* sentinel

        // Solution 1 (No Red Flowers -> Statue)
        private bool _sol1Armed;
        private bool _sol1Valid;
        private int _sol1UniqueCount;
        private readonly bool[] _sol1Visited = new bool[Cols * Rows];
#if DEBUG
        private bool _sol1SucceededToday;
#endif

        // Solution 2 (Rosewary / No Roses -> Statue + Auravei Music Progression halfway!)
        private bool _sol2Armed;
        private bool _sol2Valid;
        private int _sol2UniqueCount;
        private readonly bool[] _sol2Visited = new bool[Cols * Rows];
        private int _sol2MusicStage; // 0=none, 1=Baroness 1 (halfway), 2=Baroness 2 (final stretch/climax)
        private float _sol2Baroness1StartedAt;
#if DEBUG
        private bool _sol2SucceededToday;
#endif

        // Solution 3 (Mary's Path: ST -> 8 Marigolds + Mary Music Progression after 5th Marigold!)
        private bool _maryArmed;
        private int _maryProgress; // 0..8
        private int _maryMusicStage; // 0=none, 1=Southward Swan (after 5th Marigold), 2=Departure (after 7th/8th)
#if DEBUG
        private bool _sol3SucceededToday;
#endif

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
        }

        internal static void CaptureQuickSave(QuickSave.WorldAndRoomsQuickSaveData dst)
        {
            if (dst == null || _instance == null) return;
            dst.EastGardenSol1Armed = _instance._sol1Armed;
            dst.EastGardenSol1Valid = _instance._sol1Valid;
            dst.EastGardenSol1UniqueCount = _instance._sol1UniqueCount;
            dst.EastGardenSol1Visited = (bool[])_instance._sol1Visited.Clone();
            dst.EastGardenSol2Armed = _instance._sol2Armed;
            dst.EastGardenSol2Valid = _instance._sol2Valid;
            dst.EastGardenSol2UniqueCount = _instance._sol2UniqueCount;
            dst.EastGardenSol2Visited = (bool[])_instance._sol2Visited.Clone();
            dst.EastGardenMaryArmed = _instance._maryArmed;
            dst.EastGardenMaryProgress = _instance._maryProgress;
        }

        internal static void RestoreQuickSave(QuickSave.WorldAndRoomsQuickSaveData src)
        {
            if (src == null || _instance == null) return;
            _instance._sol1Armed = src.EastGardenSol1Armed;
            _instance._sol1Valid = src.EastGardenSol1Valid;
            _instance._sol1UniqueCount = src.EastGardenSol1UniqueCount;
            Array.Clear(_instance._sol1Visited, 0, _instance._sol1Visited.Length);
            if (src.EastGardenSol1Visited != null)
                Array.Copy(src.EastGardenSol1Visited, _instance._sol1Visited, Math.Min(src.EastGardenSol1Visited.Length, _instance._sol1Visited.Length));

            _instance._sol2Armed = src.EastGardenSol2Armed;
            _instance._sol2Valid = src.EastGardenSol2Valid;
            _instance._sol2UniqueCount = src.EastGardenSol2UniqueCount;
            Array.Clear(_instance._sol2Visited, 0, _instance._sol2Visited.Length);
            if (src.EastGardenSol2Visited != null)
                Array.Copy(src.EastGardenSol2Visited, _instance._sol2Visited, Math.Min(src.EastGardenSol2Visited.Length, _instance._sol2Visited.Length));

            _instance._maryArmed = src.EastGardenMaryArmed;
            _instance._maryProgress = src.EastGardenMaryProgress;
            _instance._lastLoc = LocOutside;
        }

        public void OnNewDay(int dayNumber)
        {
            try
            {
                if (_root != null) Object.Destroy(_root);
                _root = null;
                _collidersRoot = null;
                _hedgesMainMf = null;
                _hedgesHullMf = null;
                _lampsMainMf = null;
                _lampsHullMf = null;
                Array.Clear(_wfMainMfs, 0, _wfMainMfs.Length);
                Array.Clear(_wfHullMfs, 0, _wfHullMfs.Length);
                Array.Clear(_mazeLanternLights, 0, _mazeLanternLights.Length);
                DestroyCarvedMeshes();
                _carveActive = false;
                _carveSgCount = 0;
                _builtCarveSignature = 0;
                _spawnedToday = false;
                _bouldersClearedToday = false;
                _terrainTargetsDiscovered = false;
                _intrudingBoulders.Clear();
                _outlineCombinedFilters.Clear();
                _patchedOutlineBySourceId.Clear();
                _patchedOutlineResultIds.Clear();
                _stoneArborFilter = null;
                _patchedArborBySourceId.Clear();
                _patchedArborResultIds.Clear();
                _parseQueuedToday = false;
                _parseReadyTime = Time.unscaledTime + 1.85f; // staggered cleanly after Pergola (1.25s) & Belvedere (1.55s)
                _nextSlowTick = Time.unscaledTime + 0.53f;
                _nextTrackTick = Time.unscaledTime + 0.37f;

                ResetAllPuzzleTrackers();
#if DEBUG
                _sol1SucceededToday = false;
                _sol2SucceededToday = false;
                _sol3SucceededToday = false;
#endif
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[EastGardenMaze] OnNewDay error: {ex.Message}");
            }
        }

        private void ResetAllPuzzleTrackers()
        {
            _lastLoc = LocOutside;
            _sol1Armed = false;
            _sol1Valid = false;
            _sol1UniqueCount = 0;
            Array.Clear(_sol1Visited, 0, _sol1Visited.Length);

            _sol2Armed = false;
            _sol2Valid = false;
            _sol2UniqueCount = 0;
            Array.Clear(_sol2Visited, 0, _sol2Visited.Length);
            _sol2MusicStage = 0;
            _sol2Baroness1StartedAt = 0f;

            _maryArmed = false;
            _maryProgress = 0;
            _maryMusicStage = 0;
        }

        public void OnUpdate()
        {
            if (GridManager.Instance == null) return;

            float now = Time.unscaledTime;

            try
            {
                // 1. Kick off pure-managed off-thread parse once per process (deferred past day-start GC)
                if (!_parseQueuedToday && now >= _parseReadyTime)
                {
                    _parseQueuedToday = true;
                    EnsureParseStarted();
                }

                // 2. Spawn hedges, 2x2 wildflower carpets, lamps & colliders once parsed
                if (!_spawnedToday && _parseQueuedToday)
                {
                    TryBuildMazeScene();
                }

                // 3. Slow O(depth) tick (~1.6 Hz): hide the 5 intruding vanilla East-edge boulders & strip their
                //    baked OUT_BOULDER A outlines from streamed Background East 5 / 7 Addressables combined meshes
                if (now >= _nextSlowTick)
                {
                    _nextSlowTick = now + 0.61f;
                    MaintainIntrudingEastBoulderClearing();
                }

                // 4. Throttled ~10 Hz O(1) player position & 3-solution state tracker (immediate early-out outside East Garden!)
                if (now >= _nextTrackTick)
                {
                    _nextTrackTick = now + 0.10f;
                    UpdatePuzzleTracking(now);
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[EastGardenMaze] OnUpdate error: {ex.Message}");
            }
        }


        // ====================================================================
        // Puzzle State Machine & Music Progressions (Zero Step Audio!)
        // ====================================================================
        private void UpdatePuzzleTracking(float now)
        {
            if (ExteriorVisibilityCoordinator.IsInsideEastSecretGarden)
                return;

            var playerTf = ExpansionSceneCache.GetPlayerTransform();
            if (playerTf == null) return;

            Vector3 p = playerTf.position;
            // Immediate O(1) early-return when player is anywhere outside the East Garden envelope
            if (p.y < -1.5f || p.y > 4.5f || p.x < 59.5f || p.x > 75.5f || p.z < 20.0f || p.z > 96.0f)
                return;

            // Optional timed evolution of Auravei's music progression (`Baroness 1` 65s intro -> `Baroness 2` full loop)
            if (_sol2MusicStage == 1 && _sol2Armed && _sol2Valid && (now - _sol2Baroness1StartedAt) >= 60.0f)
            {
                _sol2MusicStage = 2;
                ExpansionAudioService.PlayVanillaGroup("Baroness 2", fadeIn: 4.0f, oncePerDay: false, targetVolume: 0.28f);
                ExpansionCore.DebugInfo("[EastGardenMaze] Path 2 (Rosewary) Auravei music evolved -> Baroness 2.");
            }

            int loc = ClassifyLocation(p.x, p.z);
            if (loc == _lastLoc) return;

            HandleLocationTransition(_lastLoc, loc, now);
            _lastLoc = loc;
        }

        private static int ClassifyLocation(float x, float z)
        {
            if (z < ZMin - 0.15f) return LocSouthLawn;
            if (z > ZMax + 0.15f) return LocNorthLawn;

            // Stone Arbor / Statue rotunda right outside Exit ST (c=4, r=5, walkable across full 6-column platform)
            if (x >= XMax - 0.10f && z >= 42.5f && z <= 50.0f)
                return 4 + 5 * Cols;

            if (x < XMin - 0.15f || x > XMax + 0.15f) return LocOutside;

            int c = (int)Math.Floor((x - XMin) / CellW);
            int r = (int)Math.Floor((z - ZMin) / CellL);
            if (c < 0) c = 0; else if (c >= Cols) c = Cols - 1;
            if (r < 0) r = 0; else if (r >= Rows) r = Rows - 1;
            return c + r * Cols;
        }

        private void HandleLocationTransition(int prevLoc, int newLoc, float now)
        {
            const int statueIdx = 4 + 5 * Cols; // (4, 5) = ST

            // --- Exterior Lawns ---
            if (newLoc == LocSouthLawn || newLoc == LocNorthLawn)
            {
                // Stepping outside onto South/North Lawn resets inbound Sol 1 & Sol 2 attempts,
                // while PRESERVING Solution 3 (Mary's Path) cleanly across exterior lawn re-entries!
                _sol1Armed = false;
                _sol1Valid = false;
                _sol2Armed = false;
                _sol2Valid = false;
                return;
            }

            if (newLoc < 0) return;

            int c = newLoc % Cols;
            int r = newLoc / Cols;
            sbyte col = CellColor[c, r];
            sbyte sp = CellSpecies[c, r];

            // --- Entering Maze From Exterior Lawn -> Arm Inbound Solutions 1 & 2 ---
            if (prevLoc == LocSouthLawn || prevLoc == LocNorthLawn)
            {
                _sol1Armed = true;
                _sol1Valid = true;
                _sol1UniqueCount = 0;
                Array.Clear(_sol1Visited, 0, _sol1Visited.Length);

                _sol2Armed = true;
                _sol2Valid = true;
                _sol2UniqueCount = 0;
                Array.Clear(_sol2Visited, 0, _sol2Visited.Length);
                _sol2MusicStage = 0;
            }

            // --- SOLUTION 1: No Red Flowers -> Statue ---
            if (_sol1Armed && _sol1Valid)
            {
                if (col == ColorRd)
                {
                    _sol1Valid = false; // Completely silent!
                }
                else
                {
                    if (!_sol1Visited[newLoc])
                    {
                        _sol1Visited[newLoc] = true;
                        _sol1UniqueCount++;
                    }
                    if (newLoc == statueIdx && _sol1UniqueCount >= 10)
                    {
                        _sol1Armed = false;
#if DEBUG
                        _sol1SucceededToday = true;
                        ExpansionCore.DebugInfo("[EastGardenMaze] Solution 1 (No Red Flowers) reached Stone Arbor -> triggering The Gardener's Graft.");
#endif
                        GardenersGraftController.TryTriggerHedgeMazeUnlock();
                    }
                }
            }

            // --- SOLUTION 2: Rosewary (No Roses -> Statue) + Auravei Music Progression Halfway ---
            if (_sol2Armed && _sol2Valid)
            {
                if (sp == SpeciesR)
                {
                    _sol2Valid = false; // Completely silent!
                }
                else
                {
                    if (!_sol2Visited[newLoc])
                    {
                        _sol2Visited[newLoc] = true;
                        _sol2UniqueCount++;

                        // Halfway through the 34-cell Rosewary path (~17 unique Rose-free cells):
                        // Start Lady Auravei's themed music progression (`Baroness 1` -> `Baroness 2`)!
                        if (_sol2MusicStage == 0 && _sol2UniqueCount >= 17)
                        {
                            _sol2MusicStage = 1;
                            _sol2Baroness1StartedAt = now;
                            ExpansionAudioService.PlayVanillaGroup("Baroness 1", fadeIn: 4.0f, oncePerDay: false, targetVolume: 0.26f);
                            ExpansionCore.DebugInfo("[EastGardenMaze] Path 2 (Rosewary) halfway reached -> starting Auravei progression (Baroness 1).");
                        }
                        else if (_sol2MusicStage == 1 && _sol2UniqueCount >= 28)
                        {
                            _sol2MusicStage = 2;
                            ExpansionAudioService.PlayVanillaGroup("Baroness 2", fadeIn: 4.5f, oncePerDay: false, targetVolume: 0.28f);
                            ExpansionCore.DebugInfo("[EastGardenMaze] Path 2 (Rosewary) final stretch -> Auravei progression (Baroness 2).");
                        }
                    }

                    if (newLoc == statueIdx && _sol2UniqueCount >= 22)
                    {
                        _sol2Armed = false;
#if DEBUG
                        _sol2SucceededToday = true;
#endif
                        if (_sol2MusicStage < 2)
                        {
                            _sol2MusicStage = 2;
                            ExpansionAudioService.PlayVanillaGroup("Baroness 2", fadeIn: 3.5f, oncePerDay: false, targetVolume: 0.28f);
                        }
#if DEBUG
                        ExpansionCore.DebugInfo("[EastGardenMaze] Solution 2 (Rosewary: No Roses) reached Stone Arbor -> opening statue plinth cavity for Furnace Key.");
#endif
                        EastGardenRosewaryRewardController.TriggerRosewaryStatueReveal();
                    }
                }
            }

            // --- SOLUTION 3: Mary's Path (ST -> Bu, Or, Bu, Bk, Bu, Rd, Bu, Pu Marigolds) ---
            if (newLoc == statueIdx)
            {
                // Stepping into Statue clearing arms/resets Mary's Path silently
                _maryArmed = true;
                _maryProgress = 0;
                _maryMusicStage = 0;
                return;
            }

            if (_maryArmed && sp == SpeciesM)
            {
                if (_maryProgress < MaryColorSeq.Length && col == MaryColorSeq[_maryProgress])
                {
                    _maryProgress++;
                    // ZERO per-step audio cues! Only start Mary's music progression after the 5th Marigold!
                    if (_maryProgress == 5 && _maryMusicStage == 0)
                    {
                        _maryMusicStage = 1;
                        ExpansionAudioService.PlayVanillaGroup("Southward Swan", fadeIn: 4.0f, oncePerDay: false, targetVolume: 0.26f);
                        ExpansionCore.DebugInfo("[EastGardenMaze] Path 3 (Mary's Path) 5th Marigold reached -> starting Mary progression (Southward Swan).");
                    }
                    else if (_maryProgress == 7 && _maryMusicStage < 2)
                    {
                        _maryMusicStage = 2;
                        ExpansionAudioService.PlayVanillaGroup("Departure", fadeIn: 4.5f, oncePerDay: false, targetVolume: 0.28f);
                        ExpansionCore.DebugInfo("[EastGardenMaze] Path 3 (Mary's Path) 7th Marigold reached -> Mary progression (Departure).");
                    }
                    else if (_maryProgress == MaryColorSeq.Length)
                    {
                        _maryArmed = false;
#if DEBUG
                        _sol3SucceededToday = true;
#endif
                        if (_maryMusicStage < 2)
                        {
                            _maryMusicStage = 2;
                            ExpansionAudioService.PlayVanillaGroup("Departure", fadeIn: 3.5f, oncePerDay: false, targetVolume: 0.28f);
                        }
#if DEBUG
                        ExpansionCore.DebugInfo("[EastGardenMaze] Solution 3 (Mary's Path) reached final Purple Marigold -> triggering Swan cutscene & Mary's Letter.");
#endif
                        EastGardenMaryRewardController.TryTriggerMaryPathCutscene();
                    }
                }
                else
                {
                    // Wrong-color Marigold -> silent reset (must return to Statue ST to re-arm)
                    _maryArmed = false;
                    _maryProgress = 0;
                }
            }
        }

        // ====================================================================
        // Debug Actions & E2E Verification Helpers
        // ====================================================================
#if DEBUG
        public static void DebugWarpToSouthLawn()
        {
            EastGardenPergolaController.SetUnlockedState(true, persistSave: false);
            ExteriorVisibilityCoordinator.NotifyDebugWarpToEastGarden();
            BluePrinceFramework.Player.PlayerControlService.EnsureSurfaceWorldReady();
            WarpPlayer(new Vector3(66.60f, 1.05f, 22.40f), 0f);
            GameBridge.ShowMessage("[Debug] Warped to East Garden Hedge Maze (South Lawn).", 3.0f);
        }

        public static void DebugWarpToStatue()
        {
            EastGardenPergolaController.SetUnlockedState(true, persistSave: false);
            ExteriorVisibilityCoordinator.NotifyDebugWarpToEastGarden();
            BluePrinceFramework.Player.PlayerControlService.EnsureSurfaceWorldReady();
            WarpPlayer(new Vector3(69.80f, 1.05f, 46.45f), 90f);
            GameBridge.ShowMessage("[Debug] Warped to East Garden Hedge Maze (Exit ST / Man Statue B).", 3.0f);
        }

        public static string DebugGetStatus()
        {
            var inst = _instance;
            if (inst == null) return "EastGardenMaze: no instance";
            string locStr = inst._lastLoc >= 0
                ? $"({inst._lastLoc % Cols},{inst._lastLoc / Cols})"
                : (inst._lastLoc == LocSouthLawn ? "SOUTH_LAWN" : inst._lastLoc == LocNorthLawn ? "NORTH_LAWN" : "OUTSIDE");
            return $"spawned={inst._spawnedToday} bouldersCleared={inst._bouldersClearedToday} loc={locStr} " +
                   $"sol1(armed={inst._sol1Armed},ok={inst._sol1Valid},n={inst._sol1UniqueCount},won={inst._sol1SucceededToday}) " +
                   $"sol2(armed={inst._sol2Armed},ok={inst._sol2Valid},n={inst._sol2UniqueCount},mus={inst._sol2MusicStage},won={inst._sol2SucceededToday}) " +
                   $"sol3(armed={inst._maryArmed},step={inst._maryProgress}/8,mus={inst._maryMusicStage},won={inst._sol3SucceededToday})";
        }

        /// <summary>
        /// Steps the live puzzle state machine through the exact verified cells of Solution 1, 2, or 3
        /// for automated debug verification (exercises the exact same HandleLocationTransition code path!).
        /// </summary>
        public static string DebugSimulateSolution(int solutionIndex)
        {
            var inst = _instance;
            if (inst == null) return "ERR: no instance";
            float now = Time.unscaledTime;
            inst.ResetAllPuzzleTrackers();

            int[] steps;
            if (solutionIndex == 1)
            {
                int[,] p = { {4,0},{3,0},{3,1},{3,2},{4,2},{4,3},{4,4},{3,4},{2,4},{2,5},{2,6},{3,6},{3,5},{4,5} };
                steps = PackSteps(LocSouthLawn, p);
            }
            else if (solutionIndex == 2)
            {
                int[,] p = {
                    {4,16},{4,15},{3,15},{2,15},{1,15},{1,14},{1,13},{2,13},{3,13},{3,14},{4,14},{4,13},{4,12},{4,11},
                    {3,11},{2,11},{2,12},{1,12},{1,11},{1,10},{1,9},{1,8},{2,8},{2,9},{3,9},{3,10},{4,10},{4,9},{4,8},
                    {3,8},{3,7},{4,7},{4,6},{4,5}
                };
                steps = PackSteps(LocNorthLawn, p);
            }
            else if (solutionIndex == 3)
            {
                steps = new[] {
                    4+5*Cols, 3+5*Cols, 3+6*Cols, 2+6*Cols, 2+7*Cols, 1+7*Cols, 2+7*Cols,
                    2+8*Cols, 2+9*Cols, 2+10*Cols, 2+11*Cols, 2+12*Cols, 3+12*Cols, 3+13*Cols,
                    2+13*Cols, 2+14*Cols, 2+15*Cols, 3+15*Cols, 3+16*Cols, 2+16*Cols,
                    LocNorthLawn,
                    0+16*Cols, 0+15*Cols, 0+14*Cols, 0+13*Cols, 0+12*Cols, 0+11*Cols, 0+10*Cols,
                    0+9*Cols, 0+8*Cols, 0+7*Cols, 0+6*Cols, 0+5*Cols, 0+4*Cols, 0+3*Cols,
                    1+3*Cols, 1+2*Cols, 0+2*Cols, 0+1*Cols, 0+0*Cols,
                    LocSouthLawn,
                    2+0*Cols, 2+1*Cols, 2+2*Cols, 2+3*Cols
                };
            }
            else return "ERR: invalid solutionIndex (use 1, 2, or 3)";

            int prev = LocOutside;
            for (int i = 0; i < steps.Length; i++)
            {
                inst.HandleLocationTransition(prev, steps[i], now);
                prev = steps[i];
                inst._lastLoc = prev;
            }
            return DebugGetStatus();
        }
#endif

        private static int[] PackSteps(int startLawn, int[,] cells)
        {
            int n = cells.GetLength(0);
            var arr = new int[n + 1];
            arr[0] = startLawn;
            for (int i = 0; i < n; i++)
                arr[i + 1] = cells[i, 0] + cells[i, 1] * Cols;
            return arr;
        }

        private static void WarpPlayer(Vector3 pos, float yawDeg)
        {
            var player = ExpansionSceneCache.GetPlayerObject();
            if (player == null) return;
            var fpc = player.GetComponent<FirstPersonController>();
            var cc = player.GetComponent<CharacterController>();
            if (fpc != null) fpc.enabled = false;
            if (cc != null) cc.enabled = false;

            player.transform.position = pos;
            player.transform.rotation = Quaternion.Euler(0f, yawDeg, 0f);
            var terrain = ExpansionSceneCache.GetTerrainRoot() ?? GameObject.Find("/TERRAIN");
            if (terrain != null && !terrain.activeSelf) terrain.SetActive(true);

            if (cc != null) cc.enabled = true;
            if (fpc != null) fpc.enabled = true;
        }

        // ====================================================================
        // Vanilla East-Edge Intruding Boulder & Baked Outline Clearing
        // ====================================================================
        private void MaintainIntrudingEastBoulderClearing()
        {
            if (!_terrainTargetsDiscovered)
            {
                var terrain = ExpansionSceneCache.GetTerrainRoot();
                if (terrain == null) return;
                var gp = terrain.transform.Find("DRIVE SECTOR/ALWAYS ON/ONLY FROM HOUSE/GROUND PANELS");
                if (gp == null) return;

                string[] boulderPaths =
                {
                    "GroundPanel 5c/BOULDER A (8)",
                    "GroundPanel 7c/GroundPanel 7c Mesh/BOULDER A (4)",
                    "GroundPanel 7c/GroundPanel 7c Mesh/BOULDER A (5)",
                    "GroundPanel 7c/GroundPanel 7c Mesh/BOULDER A (6)",
                    "GroundPanel 7c/GroundPanel 7c Mesh/BOULDER A (7)",
                    // Bare dead tree at (71.88, -0.11, 88.22) whose trunk/branches clip straight through
                    // CotR_OverlookUnifiedCavern's Overlook_NEStoneMound / StoneMoundBlocker_E:
                    "GroundPanel 8c/Tree_Leafy_01_LOD2 (15)",
                    // Vanilla stone bench at (71.90, 0.00, 86.12) half-buried in Overlook_NEStoneMound
                    // poking out sliced past the East Garden Hedge Maze NE corner (X=71.10, Z=86.70):
                    "GroundPanel 8c/Stone Bench (2)",
                };

                for (int i = 0; i < boulderPaths.Length; i++)
                {
                    var tf = gp.Find(boulderPaths[i]);
                    if (tf != null) _intrudingBoulders.Add(tf.gameObject);
                }

                string[] outlineMeshPaths =
                {
                    "GroundPanel 5c/_NOLIGHT/_Combined Mesh [Background East 5]",
                    "GroundPanel 7c/_NOLIGHT/_Combined Mesh [Background East 7]",
                    "GroundPanel 8c/_NOLIGHT/_Combined Mesh [Background East 8]",
                };

                for (int i = 0; i < outlineMeshPaths.Length; i++)
                {
                    var tf = gp.Find(outlineMeshPaths[i]);
                    if (tf == null) continue;
                    var mf = tf.GetComponent<MeshFilter>();
                    if (mf != null) _outlineCombinedFilters.Add(mf);
                }

                var arborTf = gp.Find("GroundPanel 4c/Stone Arbor");
                if (arborTf != null)
                    _stoneArborFilter = arborTf.GetComponent<MeshFilter>();

                _terrainTargetsDiscovered = true;
                _bouldersClearedToday = _intrudingBoulders.Count > 0;
                ExpansionCore.DebugInfo($"[EastGardenMaze] Discovered {_intrudingBoulders.Count} intruding East-edge boulders, {_outlineCombinedFilters.Count} combined outline meshes, stoneArbor={_stoneArborFilter != null}.");
            }

            // 1. Keep all 5 standalone intruding boulders hidden even if a culling trigger re-enables them
            for (int i = 0; i < _intrudingBoulders.Count; i++)
            {
                var go = _intrudingBoulders[i];
                if (go != null && go.activeSelf) go.SetActive(false);
            }

            // 2. Patch streamed Addressables Background East 5 / 7 Outline submeshes once loaded (or re-bound)
            for (int i = 0; i < _outlineCombinedFilters.Count; i++)
            {
                var mf = _outlineCombinedFilters[i];
                if (mf == null) continue;
                var src = mf.sharedMesh;
                if (src == null || !src.isReadable) continue;

                int srcId = src.GetInstanceID();
                if (_patchedOutlineResultIds.Contains(srcId)) continue;
                if (_patchedOutlineBySourceId.TryGetValue(srcId, out var cached))
                {
                    if (cached != null) mf.sharedMesh = cached;
                    continue;
                }

                PatchIntrudingBoulderOutlines(mf, src, srcId);
            }

            // 3. Patch streamed Addressables GroundPanel 4c/Stone Arbor so its circular steps, platform & SW column
            //    plinth never poke through the closed hedge corner (Outer_E_S X=71.10 / WallH_4 Z=44.70) into cell (4,4)
            if (_stoneArborFilter != null)
            {
                var src = _stoneArborFilter.sharedMesh;
                if (src != null && src.isReadable)
                {
                    int srcId = src.GetInstanceID();
                    if (!_patchedArborResultIds.Contains(srcId))
                    {
                        if (_patchedArborBySourceId.TryGetValue(srcId, out var cachedArbor))
                        {
                            if (cachedArbor != null) _stoneArborFilter.sharedMesh = cachedArbor;
                        }
                        else
                        {
                            PatchStoneArborCell44Clip(_stoneArborFilter, src, srcId);
                        }
                    }
                }
            }
        }

        private struct ArborClipVert
        {
            public Vector3 WorldPos;
            public Vector3 LocalPos;
            public Vector3 Normal;
            public Vector4 Tangent;
            public Color32 Color;
            public Vector2 Uv1;
            public Vector2 Uv2;
            public Vector2 Uv3;
            public Vector2 Uv4;
            public int OrigIdx; // >= 0 for untouched original vertex index, -1 for newly interpolated split vertex
        }

        private void PatchStoneArborCell44Clip(MeshFilter mf, Mesh src, int srcId)
        {
            try
            {
                // Cut planes buried 16-20cm inside solid opaque boxwood hedge walls so zero seams show from
                // cell (4,4), cell (4,5) Exit ST, outside Outer_E_S, or above the 2.15m hedge top:
                //   Outer_E_S spans X[70.92..71.28], WallH_4 spans Z[44.52..44.88], top Y ~ 2.16m.
                const float cutX = 71.08f;
                const float cutY = 1.95f;
                const float cutZ = 44.68f;

                Transform tf = mf.transform;
                Vector3[] srcVerts = src.vertices;
                int vLen = srcVerts != null ? srcVerts.Length : 0;
                if (vLen == 0)
                {
                    _patchedArborBySourceId[srcId] = null;
                    return;
                }

                Vector3[] srcNormals = src.normals;
                Vector4[] srcTangents = src.tangents;
                Color32[] srcColors = src.colors32;
                Vector2[] srcUv1 = src.uv;
                Vector2[] srcUv2 = src.uv2;
                Vector2[] srcUv3 = src.uv3;
                Vector2[] srcUv4 = src.uv4;

                bool hasNormals = srcNormals != null && srcNormals.Length == vLen;
                bool hasTangents = srcTangents != null && srcTangents.Length == vLen;
                bool hasColors = srcColors != null && srcColors.Length == vLen;
                bool hasUv1 = srcUv1 != null && srcUv1.Length == vLen;
                bool hasUv2 = srcUv2 != null && srcUv2.Length == vLen;
                bool hasUv3 = srcUv3 != null && srcUv3.Length == vLen;
                bool hasUv4 = srcUv4 != null && srcUv4.Length == vLen;

                var worldVerts = new Vector3[vLen];
                for (int i = 0; i < vLen; i++)
                    worldVerts[i] = tf.TransformPoint(srcVerts[i]);

                var outVerts = new List<Vector3>(vLen + 256);
                for (int i = 0; i < vLen; i++) outVerts.Add(srcVerts[i]);

                List<Vector3> outNormals = hasNormals ? new List<Vector3>(vLen + 256) : null;
                if (hasNormals) for (int i = 0; i < vLen; i++) outNormals.Add(srcNormals[i]);

                List<Vector4> outTangents = hasTangents ? new List<Vector4>(vLen + 256) : null;
                if (hasTangents) for (int i = 0; i < vLen; i++) outTangents.Add(srcTangents[i]);

                List<Color32> outColors = hasColors ? new List<Color32>(vLen + 256) : null;
                if (hasColors) for (int i = 0; i < vLen; i++) outColors.Add(srcColors[i]);

                List<Vector2> outUv1 = hasUv1 ? new List<Vector2>(vLen + 256) : null;
                if (hasUv1) for (int i = 0; i < vLen; i++) outUv1.Add(srcUv1[i]);

                List<Vector2> outUv2 = hasUv2 ? new List<Vector2>(vLen + 256) : null;
                if (hasUv2) for (int i = 0; i < vLen; i++) outUv2.Add(srcUv2[i]);

                List<Vector2> outUv3 = hasUv3 ? new List<Vector2>(vLen + 256) : null;
                if (hasUv3) for (int i = 0; i < vLen; i++) outUv3.Add(srcUv3[i]);

                List<Vector2> outUv4 = hasUv4 ? new List<Vector2>(vLen + 256) : null;
                if (hasUv4) for (int i = 0; i < vLen; i++) outUv4.Add(srcUv4[i]);

                int subCount = src.subMeshCount;
                var outSubTris = new int[subCount][];
                int droppedTris = 0;
                int splitTris = 0;

                var polyTri = new List<ArborClipVert>(3);
                var polyA = new List<ArborClipVert>(8);
                var polyB = new List<ArborClipVert>(8);
                var polyC = new List<ArborClipVert>(8);
                var polyTmp = new List<ArborClipVert>(8);

                for (int s = 0; s < subCount; s++)
                {
                    int[] tris = src.GetTriangles(s);
                    var kept = new List<int>(tris != null ? tris.Length + 256 : 0);
                    if (tris != null)
                    {
                        for (int t = 0; t + 2 < tris.Length; t += 3)
                        {
                            int i0 = tris[t], i1 = tris[t + 1], i2 = tris[t + 2];
                            Vector3 w0 = worldVerts[i0], w1 = worldVerts[i1], w2 = worldVerts[i2];

                            // Fast path: completely outside the forbidden box {x<cutX && z<cutZ && y<cutY}
                            if ((w0.x >= cutX && w1.x >= cutX && w2.x >= cutX) ||
                                (w0.z >= cutZ && w1.z >= cutZ && w2.z >= cutZ) ||
                                (w0.y >= cutY && w1.y >= cutY && w2.y >= cutY))
                            {
                                kept.Add(i0);
                                kept.Add(i1);
                                kept.Add(i2);
                                continue;
                            }

                            // Completely inside the forbidden box -> drop triangle cleanly
                            if (w0.x < cutX && w0.z < cutZ && w0.y < cutY &&
                                w1.x < cutX && w1.z < cutZ && w1.y < cutY &&
                                w2.x < cutX && w2.z < cutZ && w2.y < cutY)
                            {
                                droppedTris++;
                                continue;
                            }

                            // Straddles the forbidden box -> exact disjoint union of 3 convex regions:
                            //   A: y >= cutY
                            //   B: y <= cutY && x >= cutX
                            //   C: y <= cutY && x <= cutX && z >= cutZ
                            splitTris++;
                            polyTri.Clear();
                            polyTri.Add(MakeArborClipVert(i0, worldVerts, srcVerts, srcNormals, srcTangents, srcColors, srcUv1, srcUv2, srcUv3, srcUv4, hasNormals, hasTangents, hasColors, hasUv1, hasUv2, hasUv3, hasUv4));
                            polyTri.Add(MakeArborClipVert(i1, worldVerts, srcVerts, srcNormals, srcTangents, srcColors, srcUv1, srcUv2, srcUv3, srcUv4, hasNormals, hasTangents, hasColors, hasUv1, hasUv2, hasUv3, hasUv4));
                            polyTri.Add(MakeArborClipVert(i2, worldVerts, srcVerts, srcNormals, srcTangents, srcColors, srcUv1, srcUv2, srcUv3, srcUv4, hasNormals, hasTangents, hasColors, hasUv1, hasUv2, hasUv3, hasUv4));

                            ClipArborPolyAxis(polyTri, polyA, 1, cutY, keepGreater: true, tf);
                            EmitArborClipPoly(polyA, kept, outVerts, outNormals, outTangents, outColors, outUv1, outUv2, outUv3, outUv4);

                            ClipArborPolyAxis(polyTri, polyTmp, 1, cutY, keepGreater: false, tf);
                            if (polyTmp.Count >= 3)
                            {
                                ClipArborPolyAxis(polyTmp, polyB, 0, cutX, keepGreater: true, tf);
                                EmitArborClipPoly(polyB, kept, outVerts, outNormals, outTangents, outColors, outUv1, outUv2, outUv3, outUv4);

                                ClipArborPolyAxis(polyTmp, polyA, 0, cutX, keepGreater: false, tf);
                                if (polyA.Count >= 3)
                                {
                                    ClipArborPolyAxis(polyA, polyC, 2, cutZ, keepGreater: true, tf);
                                    EmitArborClipPoly(polyC, kept, outVerts, outNormals, outTangents, outColors, outUv1, outUv2, outUv3, outUv4);
                                }
                            }
                        }
                    }
                    outSubTris[s] = kept.ToArray();
                }

                if (droppedTris == 0 && splitTris == 0)
                {
                    _patchedArborBySourceId[srcId] = null;
                    return;
                }

                var patched = new Mesh
                {
                    name = src.name + "_CotR_ClippedCell44",
                    hideFlags = HideFlags.DontUnloadUnusedAsset,
                    indexFormat = outVerts.Count > 65535 ? IndexFormat.UInt32 : src.indexFormat,
                };
                patched.vertices = outVerts.ToArray();
                if (hasNormals) patched.normals = outNormals.ToArray();
                if (hasTangents) patched.tangents = outTangents.ToArray();
                if (hasColors) patched.colors32 = outColors.ToArray();
                if (hasUv1) patched.uv = outUv1.ToArray();
                if (hasUv2) patched.uv2 = outUv2.ToArray();
                if (hasUv3) patched.uv3 = outUv3.ToArray();
                if (hasUv4) patched.uv4 = outUv4.ToArray();

                patched.subMeshCount = subCount;
                for (int s = 0; s < subCount; s++)
                    patched.SetTriangles(outSubTris[s], s);
                patched.RecalculateBounds();

                mf.sharedMesh = patched;
                _patchedArborBySourceId[srcId] = patched;
                _patchedArborResultIds.Add(patched.GetInstanceID());
                ExpansionCore.DebugInfo($"[EastGardenMaze] Clipped Stone Arbor out of closed cell (4,4) (dropped={droppedTris}, split={splitTris}, verts={vLen}->{outVerts.Count}).");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[EastGardenMaze] Stone Arbor cell (4,4) clip failed: {ex.Message}");
                _patchedArborBySourceId[srcId] = null;
            }
        }

        private static ArborClipVert MakeArborClipVert(
            int idx,
            Vector3[] worldVerts, Vector3[] localVerts,
            Vector3[] normals, Vector4[] tangents, Color32[] colors,
            Vector2[] uv1, Vector2[] uv2, Vector2[] uv3, Vector2[] uv4,
            bool hasN, bool hasT, bool hasC, bool hasU1, bool hasU2, bool hasU3, bool hasU4)
        {
            return new ArborClipVert
            {
                WorldPos = worldVerts[idx],
                LocalPos = localVerts[idx],
                Normal = hasN ? normals[idx] : Vector3.up,
                Tangent = hasT ? tangents[idx] : new Vector4(1f, 0f, 0f, 1f),
                Color = hasC ? colors[idx] : new Color32(255, 255, 255, 255),
                Uv1 = hasU1 ? uv1[idx] : Vector2.zero,
                Uv2 = hasU2 ? uv2[idx] : Vector2.zero,
                Uv3 = hasU3 ? uv3[idx] : Vector2.zero,
                Uv4 = hasU4 ? uv4[idx] : Vector2.zero,
                OrigIdx = idx,
            };
        }

        private static float GetAxisCoord(Vector3 p, int axis) => axis == 0 ? p.x : (axis == 1 ? p.y : p.z);

        private static ArborClipVert LerpArborClipVert(ArborClipVert a, ArborClipVert b, float t, Transform tf)
        {
            Vector3 wp = Vector3.Lerp(a.WorldPos, b.WorldPos, t);
            Vector3 n = Vector3.Lerp(a.Normal, b.Normal, t);
            float nSq = n.sqrMagnitude;
            if (nSq > 1e-8f) n /= Mathf.Sqrt(nSq);

            Vector3 txyz = Vector3.Lerp(new Vector3(a.Tangent.x, a.Tangent.y, a.Tangent.z), new Vector3(b.Tangent.x, b.Tangent.y, b.Tangent.z), t);
            float tSq = txyz.sqrMagnitude;
            if (tSq > 1e-8f) txyz /= Mathf.Sqrt(tSq);

            return new ArborClipVert
            {
                WorldPos = wp,
                LocalPos = tf.InverseTransformPoint(wp),
                Normal = n,
                Tangent = new Vector4(txyz.x, txyz.y, txyz.z, a.Tangent.w),
                Color = Color32.Lerp(a.Color, b.Color, t),
                Uv1 = Vector2.Lerp(a.Uv1, b.Uv1, t),
                Uv2 = Vector2.Lerp(a.Uv2, b.Uv2, t),
                Uv3 = Vector2.Lerp(a.Uv3, b.Uv3, t),
                Uv4 = Vector2.Lerp(a.Uv4, b.Uv4, t),
                OrigIdx = -1,
            };
        }

        private static void ClipArborPolyAxis(List<ArborClipVert> input, List<ArborClipVert> output, int axis, float val, bool keepGreater, Transform tf)
        {
            output.Clear();
            int n = input.Count;
            if (n < 3) return;

            for (int i = 0; i < n; i++)
            {
                ArborClipVert cur = input[i];
                ArborClipVert nxt = input[(i + 1) % n];
                float dCur = GetAxisCoord(cur.WorldPos, axis) - val;
                float dNxt = GetAxisCoord(nxt.WorldPos, axis) - val;
                bool curIn = keepGreater ? (dCur >= 0f) : (dCur <= 0f);
                bool nxtIn = keepGreater ? (dNxt >= 0f) : (dNxt <= 0f);

                if (curIn)
                {
                    output.Add(cur);
                    if (!nxtIn)
                    {
                        float denom = dCur - dNxt;
                        float t = Mathf.Abs(denom) < 1e-7f ? 0f : Mathf.Clamp01(dCur / denom);
                        output.Add(LerpArborClipVert(cur, nxt, t, tf));
                    }
                }
                else if (nxtIn)
                {
                    float denom = dCur - dNxt;
                    float t = Mathf.Abs(denom) < 1e-7f ? 0f : Mathf.Clamp01(dCur / denom);
                    output.Add(LerpArborClipVert(cur, nxt, t, tf));
                }
            }
        }

        private static void EmitArborClipPoly(
            List<ArborClipVert> poly, List<int> keptTris,
            List<Vector3> outVerts, List<Vector3> outNormals, List<Vector4> outTangents, List<Color32> outColors,
            List<Vector2> outUv1, List<Vector2> outUv2, List<Vector2> outUv3, List<Vector2> outUv4)
        {
            int n = poly.Count;
            if (n < 3) return;

            int v0 = ResolveClipVertIndex(poly[0], outVerts, outNormals, outTangents, outColors, outUv1, outUv2, outUv3, outUv4);
            int prev = ResolveClipVertIndex(poly[1], outVerts, outNormals, outTangents, outColors, outUv1, outUv2, outUv3, outUv4);
            for (int i = 2; i < n; i++)
            {
                int cur = ResolveClipVertIndex(poly[i], outVerts, outNormals, outTangents, outColors, outUv1, outUv2, outUv3, outUv4);
                keptTris.Add(v0);
                keptTris.Add(prev);
                keptTris.Add(cur);
                prev = cur;
            }
        }

        private static int ResolveClipVertIndex(
            ArborClipVert v,
            List<Vector3> outVerts, List<Vector3> outNormals, List<Vector4> outTangents, List<Color32> outColors,
            List<Vector2> outUv1, List<Vector2> outUv2, List<Vector2> outUv3, List<Vector2> outUv4)
        {
            if (v.OrigIdx >= 0) return v.OrigIdx;
            int idx = outVerts.Count;
            outVerts.Add(v.LocalPos);
            if (outNormals != null) outNormals.Add(v.Normal);
            if (outTangents != null) outTangents.Add(v.Tangent);
            if (outColors != null) outColors.Add(v.Color);
            if (outUv1 != null) outUv1.Add(v.Uv1);
            if (outUv2 != null) outUv2.Add(v.Uv2);
            if (outUv3 != null) outUv3.Add(v.Uv3);
            if (outUv4 != null) outUv4.Add(v.Uv4);
            return idx;
        }

        private void PatchIntrudingBoulderOutlines(MeshFilter mf, Mesh src, int srcId)
        {
            try
            {
                var mr = mf.GetComponent<MeshRenderer>();
                var mats = mr != null ? mr.sharedMaterials : null;
                int subCount = src.subMeshCount;
                Vector3[] verts = src.vertices;
                Transform tf = mf.transform;

                int[][] filteredSubTris = null;
                int totalRemovedTris = 0;

                for (int s = 0; s < subCount; s++)
                {
                    // Only touch Outline submeshes (preserve grass tufts and bushes outside XMax!)
                    bool isOutlineSub = false;
                    if (mats != null && s < mats.Length && mats[s] != null)
                    {
                        string mn = mats[s].name;
                        if (mn.IndexOf("Outline", StringComparison.OrdinalIgnoreCase) >= 0)
                            isOutlineSub = true;
                    }
                    if (!isOutlineSub) continue;

                    int[] tris = src.GetTriangles(s);
                    if (tris == null || tris.Length < 3) continue;

                    // Drop whole connected OUT_BOULDER components that intrude west of XMax + 0.05m (71.15m)
                    // so BOULDER A (4..8) outlines vanish completely with zero orphan/sliced triangles,
                    // while BOULDER A (9) outside the hedge (X >= 71.63m) stays 100% intact!
                    int vLen = verts.Length;
                    var parent = new int[vLen];
                    for (int i = 0; i < vLen; i++) parent[i] = i;

                    var worldVerts = new Vector3[vLen];
                    var used = new bool[vLen];
                    for (int t = 0; t < tris.Length; t++) used[tris[t]] = true;

                    var posWeld = new Dictionary<(int, int, int), int>(512);
                    for (int i = 0; i < vLen; i++)
                    {
                        if (!used[i]) continue;
                        Vector3 wp = tf.TransformPoint(verts[i]);
                        worldVerts[i] = wp;
                        var key = (Mathf.RoundToInt(wp.x * 50f), Mathf.RoundToInt(wp.y * 50f), Mathf.RoundToInt(wp.z * 50f));
                        if (posWeld.TryGetValue(key, out int prev))
                            UnionFindMerge(parent, i, prev);
                        else
                            posWeld[key] = i;
                    }

                    for (int t = 0; t < tris.Length; t += 3)
                    {
                        UnionFindMerge(parent, tris[t], tris[t + 1]);
                        UnionFindMerge(parent, tris[t + 1], tris[t + 2]);
                    }

                    var intrudingRoots = new HashSet<int>();
                    for (int i = 0; i < vLen; i++)
                    {
                        if (!used[i]) continue;
                        Vector3 wp = worldVerts[i];
                        // 1) GroundPanel 5c/7c OUT_BOULDER components intruding west of XMax + 0.05m (71.15m)
                        // 2) GroundPanel 8c baked Outline components of hidden Tree_Leafy_01_LOD2 (15)
                        //    spanning X[69.63..74.82], Z[85.34..90.87] inside Overlook_NEStoneMound
                        if (wp.x < XMax + 0.05f || (wp.z >= 85.0f && wp.z <= 91.5f && wp.x <= 75.5f))
                            intrudingRoots.Add(UnionFindRoot(parent, i));
                    }

                    if (intrudingRoots.Count == 0) continue;

                    var kept = new List<int>(tris.Length);
                    int removedInSub = 0;
                    for (int t = 0; t < tris.Length; t += 3)
                    {
                        int i0 = tris[t], i1 = tris[t + 1], i2 = tris[t + 2];
                        if (intrudingRoots.Contains(UnionFindRoot(parent, i0)))
                        {
                            removedInSub++;
                            continue;
                        }
                        kept.Add(i0);
                        kept.Add(i1);
                        kept.Add(i2);
                    }

                    if (removedInSub > 0)
                    {
                        if (filteredSubTris == null) filteredSubTris = new int[subCount][];
                        filteredSubTris[s] = kept.ToArray();
                        totalRemovedTris += removedInSub;
                    }
                }

                if (totalRemovedTris > 0 && filteredSubTris != null)
                {
                    var patched = Object.Instantiate(src);
                    patched.name = src.name + "_CotR_NoIntrudingOutlines";
                    patched.hideFlags = HideFlags.DontUnloadUnusedAsset;
                    for (int s = 0; s < subCount; s++)
                    {
                        if (filteredSubTris[s] != null)
                            patched.SetTriangles(filteredSubTris[s], s);
                    }
                    patched.RecalculateBounds();
                    mf.sharedMesh = patched;
                    _patchedOutlineBySourceId[srcId] = patched;
                    _patchedOutlineResultIds.Add(patched.GetInstanceID());
                    ExpansionCore.DebugInfo($"[EastGardenMaze] Stripped {totalRemovedTris} intruding OUT_BOULDER outline tris from '{mf.gameObject.name}'.");
                }
                else
                {
                    _patchedOutlineBySourceId[srcId] = null;
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[EastGardenMaze] Outline patch on '{mf.gameObject.name}' failed: {ex.Message}");
                _patchedOutlineBySourceId[srcId] = null;
            }
        }

        private static int UnionFindRoot(int[] parent, int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }

        private static void UnionFindMerge(int[] parent, int a, int b)
        {
            int ra = UnionFindRoot(parent, a);
            int rb = UnionFindRoot(parent, b);
            if (ra != rb) parent[ra] = rb;
        }

        // ====================================================================
        // Scene Assembly: Hedges, 4-Chunk 2x2 Wildflower Carpets, Lamps & Colliders
        // ====================================================================
        private void TryBuildMazeScene()
        {
            if (_cachedHedges == null || _cachedLamps == null || _cachedWfChunks == null)
            {
                if (_parseTask == null || !_parseTask.IsCompleted) return;
                if (_parseTask.IsFaulted || _parseTask.Result == null)
                {
                    ExpansionCore.Log.Warning($"[EastGardenMaze] Background parse failed: {_parseTask.Exception?.GetBaseException()?.Message}");
                    _spawnedToday = true;
                    return;
                }

                var bundle = _parseTask.Result;
                _cachedHedges = UploadRawMesh("CotR_EastMaze_Hedges", bundle.Hedges);
                _cachedLamps = UploadRawMesh("CotR_EastMaze_Lamps", bundle.Lamps);
                _cachedWfChunks = new UploadedMeshData[bundle.WildflowerChunks.Length];
                for (int i = 0; i < bundle.WildflowerChunks.Length; i++)
                    _cachedWfChunks[i] = UploadRawMesh($"CotR_EastMaze_WFChunk_{i}", bundle.WildflowerChunks[i], bakeFlowerWindMask: true);
            }

            var master = FindNativeMaterial("Bequest__MasterMaterial");
            var outline = FindNativeMaterial("Outline");
            if (master == null) return; // Wait until scene materials finish loading

            EnsureBoxwoodTexture();

            _root = new GameObject("CotR_EastGardenHedgeMaze");
            _root.transform.position = Vector3.zero;
            _root.transform.rotation = Quaternion.identity;

            // 1. Sculpted Boxwood Hedges + Welded Arches (anchored at MazeAnchor)
            var hedgesGo = SpawnMeshChild("MazeHedges", _cachedHedges, _root.transform, MazeAnchor, master, outline, castShadows: true);
            CacheMeshFilters(hedgesGo, out _hedgesMainMf, out _hedgesHullMf);

            // 2. 4 Spatial Chunks of Combined 2x2 Full-Path-Width Wildflower Carpets (world-space coords)
            //    Uses a matched GPU wind-sway outline material so ink outlines stay 100% locked to swaying petals!
            var wfOutline = GetOrCreateWildflowerWindOutlineMaterial(master, outline);
            var wfParent = new GameObject("WildflowerCarpets");
            wfParent.transform.SetParent(_root.transform, false);
            for (int i = 0; i < _cachedWfChunks.Length && i < 4; i++)
            {
                if (_cachedWfChunks[i] != null)
                {
                    var wfGo = SpawnMeshChild($"WFChunk_{i}", _cachedWfChunks[i], wfParent.transform, Vector3.zero, master, wfOutline, castShadows: false);
                    CacheMeshFilters(wfGo, out _wfMainMfs[i], out _wfHullMfs[i]);
                }
            }

            // 3. 2 South Lawn Estate Lamp Posts + 2 Stone Arbor Brass Floor Lanterns + Restrained Warm PointLights
            var lampsGo = SpawnMeshChild("MazeLamps", _cachedLamps, _root.transform, MazeAnchor, master, outline, castShadows: false);
            CacheMeshFilters(lampsGo, out _lampsMainMf, out _lampsHullMf);
            BuildMazeLanternLights(_root.transform);

            // 4. Crisp Airtight BoxCollider Walls Along All Solid Hedge Edges (All 101 Open Links + 7 Exits Clear!)
            BuildMazeColliders(_root.transform);

            // 5. Surgically recess ESideFacade/7/Rank7's protruding semicircular turret (vanilla X<=64.13)
            //    to X<=61.76 so it stays cleanly west of Outer_W (X=61.91) and never blocks col 0 (Z=72..78)!
            RecessRank7TurretFromMaze();

            // 6. Register ONLY the invisible MazeHedgeColliders with ExteriorVisibilityCoordinator so entering
            //    an East-wing Secret Garden disables blocking colliders with ZERO visual pop; visuals stay
            //    continuously rendered via Z-band carving (`SetSecretGardenCarveMode`).
            if (_collidersRoot != null)
                ExteriorVisibilityCoordinator.RegisterEastGardenOverlayRoot(_collidersRoot);

            _spawnedToday = true;
            if (_carveActive && _carveSgCount > 0)
                ApplySecretGardenCarveMeshes();
            ExpansionCore.DebugInfo("[EastGardenMaze] Spawned Rev. 2 5x17 Hedge Maze, 296 instanced 2x2 wildflower sub-tiles (4 chunks), 4 lamps & colliders.");
        }

        private static void RecessRank7TurretFromMaze()
        {
            try
            {
                var mansion = GameBridge.FindSceneObject("/THE MANSION");
                if (mansion == null) return;
                var rank7Tf = mansion.transform.Find("_STATIC - mansion/ESideFacade/7/Rank7");
                if (rank7Tf == null) return;
                var mf = rank7Tf.GetComponent<MeshFilter>();
                if (mf == null) return;
                var src = mf.sharedMesh;
                if (src == null) return;

                if (_cachedRecessedRank7Mesh != null)
                {
                    if (src.GetInstanceID() != _cachedRecessedRank7Mesh.GetInstanceID())
                        mf.sharedMesh = _cachedRecessedRank7Mesh;
                    return;
                }

                if (!src.isReadable) return;

                Vector3[] verts = src.vertices;
                Vector3[] normals = src.normals;
                bool hasNormals = normals != null && normals.Length == verts.Length;
                const float xBase = 60.65f;
                const float xCompress = 0.32f;
                int modified = 0;

                for (int i = 0; i < verts.Length; i++)
                {
                    Vector3 wp = rank7Tf.TransformPoint(verts[i]);
                    if (wp.x <= xBase || wp.z < 70.80f || wp.z > 79.20f) continue;

                    float wZ = 1.0f;
                    if (wp.z < 71.20f) wZ = (wp.z - 70.80f) / 0.40f;
                    else if (wp.z > 78.80f) wZ = (79.20f - wp.z) / 0.40f;

                    float scale = Mathf.Lerp(1.0f, xCompress, wZ);
                    wp.x = xBase + (wp.x - xBase) * scale;
                    verts[i] = rank7Tf.InverseTransformPoint(wp);

                    if (hasNormals && scale > 0.05f)
                    {
                        Vector3 wn = rank7Tf.TransformDirection(normals[i]);
                        wn.x /= scale;
                        float lenSq = wn.sqrMagnitude;
                        if (lenSq > 1e-8f)
                            normals[i] = rank7Tf.InverseTransformDirection(wn / Mathf.Sqrt(lenSq));
                    }
                    modified++;
                }

                if (modified == 0) return;

                var patched = Object.Instantiate(src);
                patched.name = src.name + "_CotR_RecessedTurret";
                patched.hideFlags = HideFlags.DontUnloadUnusedAsset;
                patched.vertices = verts;
                if (hasNormals) patched.normals = normals;
                patched.RecalculateBounds();

                _cachedRecessedRank7Mesh = patched;
                mf.sharedMesh = patched;
                ExpansionCore.DebugInfo($"[EastGardenMaze] Recessed ESideFacade/7/Rank7 turret ({modified} verts) clear of Outer_W & col 0.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[EastGardenMaze] Rank7 turret recession failed: {ex.Message}");
            }
        }

        private void BuildMazeLanternLights(Transform parent)
        {
            var lightRoot = new GameObject("MazeLanternLights");
            lightRoot.transform.SetParent(parent, false);
            Color amber = new Color(0.96f, 0.66f, 0.32f, 1f);

            // Asymmetric South Lawn garden lamps: low carved limestone pier lantern (W) + tall Victorian crook-neck estate lamp (E)
            _mazeLanternLights[0] = AddPointLight(lightRoot.transform, "SouthLamp_W", new Vector3(64.32f, 1.24f, 25.92f), amber, 0.72f, 4.2f);
            _mazeLanternLights[1] = AddPointLight(lightRoot.transform, "SouthLamp_E", new Vector3(68.59f, 2.15f, 26.06f), amber, 0.85f, 4.8f);

            // Asymmetric Stone Arbor sanctuary lamps: slender standing lantern (SW) + petite angled floor lantern (NW)
            // Restrained warm intensity so Man Statue B's limestone dais glows warmly without blowing out to white!
            _mazeLanternLights[2] = AddPointLight(lightRoot.transform, "ArborLantern_S", new Vector3(71.78f, 1.72f, 45.32f), amber, 0.56f, 3.6f);
            _mazeLanternLights[3] = AddPointLight(lightRoot.transform, "ArborLantern_N", new Vector3(72.02f, 1.02f, 47.42f), amber, 0.40f, 3.0f);
        }

        private static Light AddPointLight(Transform parent, string name, Vector3 worldPos, Color col, float intensity, float range)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = worldPos;
            var l = go.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = col;
            l.intensity = intensity;
            l.range = range;
            l.shadows = LightShadows.None;
            return l;
        }

        private void BuildMazeColliders(Transform parent)
        {
            var colRoot = new GameObject("MazeHedgeColliders");
            colRoot.transform.SetParent(parent, false);
            _collidersRoot = colRoot;
            const float ht = HedgeT;

            // 1. West solid outer wall (X = XMin)
            AddColBox(colRoot.transform, "Outer_W", XMin, 0.5f * (ZMin + ZMax), ht, (ZMax - ZMin) + ht);

            // 1b. Continuous West Manor Facade & Alley Guard (X[60.50..62.05], Z[20.50..86.95], Y[0..3.80]):
            //     - Covers the hollow protruding bay on ESideFacade/2/Rank2 (visual X<=61.81, collider stops at 60.99)
            //       on the South Lawn so the player cannot walk inside its backface-culled wall cavity.
            //     - Seals the entire ~0.93m backstage alley between ESideFacade (X=60.99) and Outer_W (X=61.92)
            //       from both South and North Lawns so the player cannot walk behind the hedge wall or clip into
            //       ESideFacade/7/Rank7's collider-less protruding bay (Z=72..78), while staying west of Outer_W's
            //       east face (X=62.28) so S1 / col 0 and North Lawn (Z>86.95) remain 100% clear.
            AddColBoxY(colRoot.transform, "WestManorAlleyGuard", 61.275f, 1.90f, 53.725f, 1.55f, 3.80f, 66.45f);

            // 1c. Solid colliders for all 4 asymmetric East Garden maze lamps (east_maze_lamps.obj)
            AddColBoxY(colRoot.transform, "LampCol_SouthW", 64.32f, 0.72f, 25.92f, 0.54f, 1.44f, 0.54f);
            AddColBoxY(colRoot.transform, "LampCol_SouthE", 68.76f, 1.38f, 25.72f, 0.44f, 2.76f, 0.44f);
            AddColBoxY(colRoot.transform, "LampCol_ArborS", 71.78f, 1.35f, 45.32f, 0.34f, 1.24f, 0.34f);
            AddColBoxY(colRoot.transform, "LampCol_ArborN", 72.02f, 0.98f, 47.42f, 0.28f, 0.50f, 0.28f);

            // 2. East outer wall (X = XMax), open ONLY at Exit ST (r=5: Z=[44.70..48.20])
            //    Plus solid arch piers for add_grand_statue_arch_x (wall_t=0.42m, open_w=2.50m -> piers reach Z=45.20 & Z=47.70)
            //    so the player cannot walk inside the 32cm hollow boxwood piers flanking Exit ST!
            const float archWallT = 0.46f;
            float stZ0 = ZMin + 5f * CellL;
            float stZ1 = ZMin + 6f * CellL;
            AddColBox(colRoot.transform, "Outer_E_S", XMax, 0.5f * (ZMin + stZ0), ht, (stZ0 - ZMin) + ht);
            AddColBox(colRoot.transform, "Outer_E_N", XMax, 0.5f * (stZ1 + ZMax), ht, (ZMax - stZ1) + ht);
            AddColBox(colRoot.transform, "ST_ArchPier_S", XMax, 0.5f * (stZ0 + 45.22f), archWallT, 45.22f - stZ0);
            AddColBox(colRoot.transform, "ST_ArchPier_N", XMax, 0.5f * (47.68f + stZ1), archWallT, stZ1 - 47.68f);

            // 3. South & North welded arch facade walls (Z=ZMin & Z=ZMax, visual wall_t=0.42m, open_w=1.28m, y_spring=1.24m).
            //    At eye height (Y=1.66m), the semicircular arch intrados curves inward to ac +/- 0.483m (outline +/- 0.468m).
            //    Extend all 4 facade pier runs (West, col 1, col 3, East) to ac +/- 0.44m (0.88m clear collider opening vs
            //    0.36m player capsule diameter) with Z-thickness 0.46m so the player walks smoothly through S1-S3 / N1-N3
            //    while keeping the camera cleanly outside the curved boxwood spandrels & inward-facing black Outline hull!
            const float archOpenHalf = 0.44f;
            float s1Cx = XMin + 0.5f * CellW;
            float s2Cx = XMin + 2.5f * CellW;
            float s3Cx = XMin + 4.5f * CellW;
            float outerWMin = XMin - ht * 0.5f;
            float outerEMax = XMax + ht * 0.5f;
            float[,] facadeSpans =
            {
                { outerWMin,            s1Cx - archOpenHalf }, // West pier (west of S1/N1)
                { s1Cx + archOpenHalf,  s2Cx - archOpenHalf }, // Col 1 pier (between S1/N1 and S2/N2)
                { s2Cx + archOpenHalf,  s3Cx - archOpenHalf }, // Col 3 pier (between S2/N2 and S3/N3)
                { s3Cx + archOpenHalf,  outerEMax           }, // East pier (east of S3/N3)
            };
            string[] facadeNames = { "West", "1", "3", "East" };
            for (int i = 0; i < facadeNames.Length; i++)
            {
                float x0 = facadeSpans[i, 0];
                float x1 = facadeSpans[i, 1];
                float cx = 0.5f * (x0 + x1);
                float sx = x1 - x0;
                AddColBox(colRoot.transform, $"Outer_S_{facadeNames[i]}", cx, ZMin, sx, archWallT);
                AddColBox(colRoot.transform, $"Outer_N_{facadeNames[i]}", cx, ZMax, sx, archWallT);
            }

            // 4. Merged interior vertical (E-W blocking) walls
            for (int c = 0; c < Cols - 1; c++)
            {
                float wx = XMin + (c + 1) * CellW;
                int r = 0;
                while (r < Rows)
                {
                    if (!OpenEast[c, r])
                    {
                        int r0 = r;
                        while (r < Rows && !OpenEast[c, r]) r++;
                        float z0 = ZMin + r0 * CellL - ht * 0.5f;
                        float z1 = ZMin + r * CellL + ht * 0.5f;
                        AddColBox(colRoot.transform, $"WallV_{c}_{r0}", wx, 0.5f * (z0 + z1), ht, z1 - z0);
                    }
                    else r++;
                }
            }

            // 5. Merged interior horizontal (N-S blocking) walls
            for (int r = 0; r < Rows - 1; r++)
            {
                float wz = ZMin + (r + 1) * CellL;
                int c = 0;
                while (c < Cols)
                {
                    if (!OpenNorth[c, r])
                    {
                        int c0 = c;
                        while (c < Cols && !OpenNorth[c, r]) c++;
                        float x0 = XMin + c0 * CellW - ht * 0.5f;
                        float x1 = XMin + c * CellW + ht * 0.5f;
                        AddColBox(colRoot.transform, $"WallH_{r}_{c0}", 0.5f * (x0 + x1), wz, x1 - x0, ht);
                    }
                    else c++;
                }
            }
        }

        private static void AddColBox(Transform parent, string name, float cx, float cz, float sx, float sz)
        {
            AddColBoxY(parent, name, cx, HedgeColH * 0.5f, cz, sx, HedgeColH, sz);
        }

        private static void AddColBoxY(Transform parent, string name, float cx, float cy, float cz, float sx, float sy, float sz)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = new Vector3(cx, cy, cz);
            var box = go.AddComponent<BoxCollider>();
            box.size = new Vector3(sx, sy, sz);
        }

        // ====================================================================
        // Pure-Managed Off-Thread OBJ Parsing & 4-Chunk Wildflower Combiner
        // ====================================================================
        private static void EnsureParseStarted()
        {
            if (_parseTask != null) return;

            byte[] hedgeBytes = ReadEmbeddedResourceBytes(HedgesObjRes);
            byte[] lampBytes = ReadEmbeddedResourceBytes(LampsObjRes);
            var wfBytes = new byte[4, 3][];
            for (int sp = 0; sp < 4; sp++)
            {
                for (int v = 0; v < 3; v++)
                    wfBytes[sp, v] = ReadEmbeddedResourceBytes($"BluePrinceExpansion.Props.east_maze_wf_{SpeciesCodes[sp]}_{v}.obj");
            }

            if (hedgeBytes == null)
            {
                ExpansionCore.Log.Warning($"[EastGardenMaze] Missing embedded resource '{HedgesObjRes}'.");
                return;
            }

            // Capture only pure managed byte[] arrays into Task.Run — ZERO UnityEngine/Il2Cpp calls off-thread!
            _parseTask = Task.Run(() => ParseAllOffThread(hedgeBytes, lampBytes, wfBytes));
        }

        private static MazeParseBundle ParseAllOffThread(byte[] hedgeBytes, byte[] lampBytes, byte[,][] wfBytes)
        {
            var bundle = new MazeParseBundle();
            bundle.Hedges = ParseUnityObjOffThread(hedgeBytes, hullThickness: 0.015f, outlineOnlyPetal: false);
            bundle.Lamps = lampBytes != null ? ParseUnityObjOffThread(lampBytes, hullThickness: 0.008f, outlineOnlyPetal: false) : null;

            // Parse the 12 lean reusable wildflower sub-tile variants once in pure BCL memory
            var wfRaw = new RawMeshPayload[4, 3];
            for (int sp = 0; sp < 4; sp++)
            {
                for (int v = 0; v < 3; v++)
                {
                    if (wfBytes[sp, v] != null)
                        wfRaw[sp, v] = ParseUnityObjOffThread(wfBytes[sp, v], hullThickness: 0.0030f, outlineOnlyPetal: true);
                }
            }

            // Combine all 296 instanced 2x2 wildflower sub-tiles into 4 clean spatial chunks along Z!
            // Chunk 0: rows 0..3 | Chunk 1: rows 4..7 | Chunk 2: rows 8..11 | Chunk 3: rows 12..16
            bundle.WildflowerChunks = new RawMeshPayload[4];
            for (int ch = 0; ch < 4; ch++)
            {
                int rStart = ch * 4;
                int rEnd = (ch == 3) ? Rows : (rStart + 4);
                bundle.WildflowerChunks[ch] = BuildWildflowerChunkOffThread(wfRaw, rStart, rEnd);
            }

            return bundle;
        }

        private static RawMeshPayload BuildWildflowerChunkOffThread(RawMeshPayload[,] wfRaw, int rStart, int rEnd)
        {
            var verts = new List<float>(65536);
            var nrms = new List<float>(65536);
            var uv1s = new List<float>(44000);
            var uv2s = new List<float>(44000);
            var hullVerts = new List<float>(40000);
            var hullTris = new List<int>(40000);

            // Fixed 11 material slots: Petal_0..Petal_7, Foliage, Stamen, WildGrass
            var groups = new List<string>(11);
            var subTris = new List<List<int>>(11);
            for (int ci = 0; ci < 8; ci++) { groups.Add($"Petal_{ColorCodes[ci]}"); subTris.Add(new List<int>(8192)); }
            groups.Add("Foliage");   subTris.Add(new List<int>(16384));
            groups.Add("Stamen");    subTris.Add(new List<int>(2048));
            groups.Add("WildGrass"); subTris.Add(new List<int>(16384));

            int vCount = 0;
            int hvCount = 0;

            for (int r = rStart; r < rEnd; r++)
            {
                for (int c = 0; c < Cols; c++)
                {
                    sbyte col = CellColor[c, r];
                    sbyte sp = CellSpecies[c, r];
                    if (col < 0 || sp < 0) continue;

                    float cx = XMin + (c + 0.5f) * CellW;
                    float cz = ZMin + (r + 0.5f) * CellL;
                    var rng = new System.Random((c * 73856093) ^ (r * 19349663) ^ (col * 83492791) ^ (sp * 297121507) ^ 909);

                    bool isSouthExit = (r == 0) && (c == 0 || c == 2 || c == 4);
                    bool isNorthExit = (r == Rows - 1) && (c == 0 || c == 2 || c == 4);
                    bool isStatue = (c == 4 && r == 5);
                    bool isBeforeArbor = (c == 3 && r == 5);

                    bool hasW = (c == 0) || !OpenEast[c - 1, r];
                    bool hasE = (c == Cols - 1 && !isStatue) || (c < Cols - 1 && !OpenEast[c, r]);
                    bool hasS = (r == 0 && !isSouthExit) || (r > 0 && !OpenNorth[c, r - 1]);
                    bool hasN = (r == Rows - 1 && !isNorthExit) || (r < Rows - 1 && !OpenNorth[c, r]);

                    float oxW = hasW ? 0.25f : 0.31f;
                    float oxE = hasE ? 0.25f : 0.31f;
                    float ozS = hasS ? 0.34f : 0.44f;
                    float ozN = hasN ? 0.34f : 0.44f;
                    if (isSouthExit) ozS = 0.42f;
                    if (isNorthExit) ozN = 0.42f;
                    // On (3, 5) White Lily directly west of vanilla Stone Arbor Step 1 (center (73.20, 46.33),
                    // visual outer radius 4.062m reaching X=69.146m), center the carpet cleanly in the 1.47m
                    // grass lane (X[67.68..69.15]) with inset oxW/oxE so zero blooms clip the West hedge or stone step.
                    if (isBeforeArbor) { oxW = 0.20f; oxE = 0.22f; }

                    // Shuffled 90-degree quadrant base rotations
                    float[] baseRots = { 0f, (float)(Math.PI * 0.5), (float)Math.PI, (float)(Math.PI * 1.5) };
                    for (int k = 3; k > 0; k--)
                    {
                        int j = rng.Next(k + 1);
                        float tmp = baseRots[k]; baseRots[k] = baseRots[j]; baseRots[j] = tmp;
                    }

                    for (int ix = 0; ix < 2; ix++)
                    {
                        for (int iz = 0; iz < 2; iz++)
                        {
                            int qIdx = ix * 2 + iz;
                            int varIdx = (c * 7 + r * 13 + ix * 3 + iz * 5) % 3;
                            var src = wfRaw[sp, varIdx];
                            if (src == null) continue;

                            // Critic-recommended +/-7.5cm XZ jitter across sub-tile centerlines so axial lanes look 100% seamless!
                            float jx = (float)(rng.NextDouble() * 0.15 - 0.075);
                            float jz = (float)(rng.NextDouble() * 0.16 - 0.080);
                            float tx = (ix == 0 ? cx - oxW : cx + oxE) + jx;
                            float tz = (iz == 0 ? cz - ozS : cz + ozN) + jz;
                            if (hasW && tx < cx - 0.39f) tx = cx - 0.39f;
                            if (hasE && tx > cx + 0.39f) tx = cx + 0.39f;
                            if (isBeforeArbor)
                            {
                                if (tx < cx - 0.20f) tx = cx - 0.20f;
                                if (tx > cx + 0.24f) tx = cx + 0.24f;
                            }

                            float yaw = baseRots[qIdx] + (float)((rng.NextDouble() * 32.0 - 16.0) * Math.PI / 180.0);
                            float scXZ = 0.90f + (float)(rng.NextDouble() * 0.22);
                            float scY = 0.88f + (float)(rng.NextDouble() * 0.24);
                            float cosY = (float)Math.Cos(yaw);
                            float sinY = (float)Math.Sin(yaw);

                            int srcVCount = src.Verts.Length / 3;
                            int baseV = vCount;
                            for (int i = 0; i < srcVCount; i++)
                            {
                                int o = i * 3;
                                float vx = src.Verts[o] * scXZ;
                                float vy = src.Verts[o + 1] * scY;
                                float vz = src.Verts[o + 2] * scXZ;
                                verts.Add(vx * cosY + vz * sinY + tx);
                                verts.Add(vy);
                                verts.Add(-vx * sinY + vz * cosY + tz);

                                float nx = src.Normals[o];
                                float ny = src.Normals[o + 1];
                                float nz = src.Normals[o + 2];
                                nrms.Add(nx * cosY + nz * sinY);
                                nrms.Add(ny);
                                nrms.Add(-nx * sinY + nz * cosY);

                                int uo = i * 2;
                                uv1s.Add(src.Uv1[uo]); uv1s.Add(src.Uv1[uo + 1]);
                                uv2s.Add(src.Uv2[uo]); uv2s.Add(src.Uv2[uo + 1]);
                            }
                            vCount += srcVCount;

                            // Map submeshes into chunk's unified material slots
                            for (int s = 0; s < src.Groups.Count; s++)
                            {
                                string gName = src.Groups[s];
                                int dstSlot;
                                if (string.Equals(gName, "Petal", StringComparison.OrdinalIgnoreCase)) dstSlot = col;
                                else if (string.Equals(gName, "Stamen", StringComparison.OrdinalIgnoreCase)) dstSlot = 9;
                                else if (string.Equals(gName, "WildGrass", StringComparison.OrdinalIgnoreCase)) dstSlot = 10;
                                else dstSlot = 8; // Foliage

                                var dstList = subTris[dstSlot];
                                var st = src.SubTris[s];
                                for (int t = 0; t < st.Length; t++)
                                    dstList.Add(baseV + st[t]);
                            }

                            // Append petal-only thin inverted hull
                            if (src.HullVerts != null && src.HullTris != null && src.HullTris.Length > 0)
                            {
                                int srcHV = src.HullVerts.Length / 3;
                                int baseHV = hvCount;
                                for (int i = 0; i < srcHV; i++)
                                {
                                    int o = i * 3;
                                    float vx = src.HullVerts[o] * scXZ;
                                    float vy = src.HullVerts[o + 1] * scY;
                                    float vz = src.HullVerts[o + 2] * scXZ;
                                    hullVerts.Add(vx * cosY + vz * sinY + tx);
                                    hullVerts.Add(vy);
                                    hullVerts.Add(-vx * sinY + vz * cosY + tz);
                                }
                                hvCount += srcHV;
                                for (int t = 0; t < src.HullTris.Length; t++)
                                    hullTris.Add(baseHV + src.HullTris[t]);
                            }
                        }
                    }
                }
            }

            if (vCount == 0) return null;

            var finalGroups = new List<string>(11);
            var finalTris = new List<int[]>(11);
            for (int s = 0; s < groups.Count; s++)
            {
                if (subTris[s].Count == 0) continue;
                finalGroups.Add(groups[s]);
                finalTris.Add(subTris[s].ToArray());
            }

            return new RawMeshPayload
            {
                Verts = verts.ToArray(),
                Normals = nrms.ToArray(),
                Uv1 = uv1s.ToArray(),
                Uv2 = uv2s.ToArray(),
                SubTris = finalTris.ToArray(),
                Groups = finalGroups,
                HullVerts = hullVerts.Count > 0 ? hullVerts.ToArray() : null,
                HullTris = hullTris.Count > 0 ? hullTris.ToArray() : null,
            };
        }

        private static RawMeshPayload ParseUnityObjOffThread(byte[] rawBytes, float hullThickness, bool outlineOnlyPetal)
        {
            return MeshAssetService.ParseObjPureBcl(rawBytes, new ObjParseOptions
            {
                Axis = ObjAxisConvention.None,
                DefaultMaterial = "BoxwoodHedge",
                UseFileUvs = true,
                PlanarUvScale = 0.35f,
                PlanarUvOffset = 0f,
                Uv2ForMaterial = mat =>
                {
                    bool rough = mat.IndexOf("Iron", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 mat.IndexOf("Brass", StringComparison.OrdinalIgnoreCase) >= 0;
                    return rough ? (0.875f, 0.375f) : (0.415f, 0.375f);
                },
                HullThickness = hullThickness,
                HullQuantScale = 1000f,
                SkipOutlineGroup = g => !ShouldOutline(g, outlineOnlyPetal),
                SkipEmptyGroups = false
            });
        }

        private static bool ShouldOutline(string matName, bool outlineOnlyPetal)
        {
            if (string.Equals(matName, "AmberGlow", StringComparison.OrdinalIgnoreCase)) return false;
            if (outlineOnlyPetal) return string.Equals(matName, "Petal", StringComparison.OrdinalIgnoreCase);
            return true;
        }

        // ====================================================================
        // GPU Mesh Upload & Bequest Material Palette (Main Thread Only!)
        // ====================================================================
        private static byte ComputeFlowerWindMaskByte(float y)
        {
            // Pin stalk roots & lower stems firmly in the ground (0..0.14m -> 0), then smoothly ramp sway
            // across the upper half of the stem and flower heads (0.14..0.46m -> 0..255).
            float t = Mathf.Clamp01((y - 0.14f) / 0.32f);
            float w = t * t * (3f - 2f * t);
            return (byte)Mathf.RoundToInt(w * 255f);
        }

        private static UploadedMeshData UploadRawMesh(string name, RawMeshPayload raw, bool bakeFlowerWindMask = false)
        {
            var uploaded = MeshAssetService.UploadToUnity(name, raw);
            if (uploaded == null || !bakeFlowerWindMask) return uploaded;

            if (uploaded.MainMesh != null && raw.Verts != null)
            {
                int vCount = raw.Verts.Length / 3;
                var mCols = new Color32[vCount];
                for (int i = 0; i < vCount; i++)
                {
                    byte wb = ComputeFlowerWindMaskByte(raw.Verts[i * 3 + 1]);
                    mCols[i] = new Color32(wb, wb, wb, 255);
                }
                uploaded.MainMesh.colors32 = mCols;
            }
            if (uploaded.HullMesh != null && raw.HullVerts != null)
            {
                int hvCount = raw.HullVerts.Length / 3;
                var hCols = new Color32[hvCount];
                for (int i = 0; i < hvCount; i++)
                {
                    byte wb = ComputeFlowerWindMaskByte(raw.HullVerts[i * 3 + 1]);
                    hCols[i] = new Color32(wb, wb, wb, 255);
                }
                uploaded.HullMesh.colors32 = hCols;
            }
            return uploaded;
        }

        private GameObject SpawnMeshChild(string name, UploadedMeshData data, Transform parent, Vector3 localPos, Material master, Material outline, bool castShadows)
        {
            if (data == null || data.MainMesh == null) return null;
            int lightLayer = LayerMask.NameToLayer("Light Layer 1");
            int noLightLayer = LayerMask.NameToLayer("NO LIGHT");

            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            if (lightLayer >= 0) go.layer = lightLayer;

            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = data.MainMesh;
            var mr = go.AddComponent<MeshRenderer>();
            var mats = new Material[data.Groups.Count];
            for (int i = 0; i < data.Groups.Count; i++)
                mats[i] = GetOrCreateMaterial(data.Groups[i], master);
            mr.sharedMaterials = mats;
            mr.shadowCastingMode = castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
            mr.receiveShadows = true;

            if (data.HullMesh != null && outline != null)
            {
                var outGo = new GameObject("OUT_Mesh");
                outGo.transform.SetParent(go.transform, false);
                if (noLightLayer >= 0) outGo.layer = noLightLayer;
                var omf = outGo.AddComponent<MeshFilter>();
                omf.sharedMesh = data.HullMesh;
                var omr = outGo.AddComponent<MeshRenderer>();
                omr.sharedMaterial = outline;
                omr.shadowCastingMode = ShadowCastingMode.Off;
                omr.receiveShadows = false;
            }

            return go;
        }

        // ====================================================================
        // Option 3: Zero-Pop Secret Garden Z-Band Carve-Out (Indoors) vs Full Maze (Outdoors)
        // ====================================================================
        private static void CacheMeshFilters(GameObject go, out MeshFilter mainMf, out MeshFilter hullMf)
        {
            mainMf = null;
            hullMf = null;
            if (go == null) return;
            mainMf = go.GetComponent<MeshFilter>();
            var outTf = go.transform.Find("OUT_Mesh");
            if (outTf != null) hullMf = outTf.GetComponent<MeshFilter>();
        }

        /// <summary>
        /// Switches the East Garden Hedge Maze visuals between:
        ///   - carved == true (indoors when East-wing Secret Garden(s) exist): keeps all other ranks of the
        ///     Hedge Maze 100% visible (e.g. from adjacent Veranda windows & right across the doorway!) while
        ///     cleanly clipping out only Secret Garden's Z-band ([sgZ - 4.95 .. sgZ + 4.95]) and breakable
        ///     brick-wall cubby pocket ([X 65.5..69.2, Z sgZ - 7.1 .. sgZ - 4.95]).
        ///   - carved == false (no East Secret Garden OR player is outside in the East Garden): binds the
        ///     full uncut cached Hedge Maze meshes.
        /// </summary>
        public static void SetSecretGardenCarveMode(bool carved, float[] sgZs, int sgCount)
        {
            var inst = _instance;
            if (inst == null) return;

            int clampedCount = carved && sgZs != null ? Math.Min(sgCount, inst._carveSgZs.Length) : 0;
            bool changed = (inst._carveActive != carved) || (inst._carveSgCount != clampedCount);
            if (!changed && carved)
            {
                for (int i = 0; i < clampedCount; i++)
                {
                    if (Mathf.Abs(inst._carveSgZs[i] - sgZs[i]) > 0.25f)
                    {
                        changed = true;
                        break;
                    }
                }
            }
            if (!changed) return;

            inst._carveActive = carved && clampedCount > 0;
            inst._carveSgCount = clampedCount;
            for (int i = 0; i < clampedCount; i++)
                inst._carveSgZs[i] = sgZs[i];

            if (!inst._spawnedToday) return;

            if (inst._carveActive)
                inst.ApplySecretGardenCarveMeshes();
            else
                inst.RestoreFullMazeMeshes();
        }

        private void RestoreFullMazeMeshes()
        {
            if (_cachedHedges != null)
            {
                if (_hedgesMainMf != null) _hedgesMainMf.sharedMesh = _cachedHedges.MainMesh;
                if (_hedgesHullMf != null) _hedgesHullMf.sharedMesh = _cachedHedges.HullMesh;
            }
            if (_cachedLamps != null)
            {
                if (_lampsMainMf != null) _lampsMainMf.sharedMesh = _cachedLamps.MainMesh;
                if (_lampsHullMf != null) _lampsHullMf.sharedMesh = _cachedLamps.HullMesh;
            }
            if (_cachedWfChunks != null)
            {
                for (int i = 0; i < _cachedWfChunks.Length && i < 4; i++)
                {
                    var ch = _cachedWfChunks[i];
                    if (ch == null) continue;
                    if (_wfMainMfs[i] != null) _wfMainMfs[i].sharedMesh = ch.MainMesh;
                    if (_wfHullMfs[i] != null) _wfHullMfs[i].sharedMesh = ch.HullMesh;
                }
            }
            for (int i = 0; i < _mazeLanternLights.Length; i++)
            {
                if (_mazeLanternLights[i] != null && !_mazeLanternLights[i].enabled)
                    _mazeLanternLights[i].enabled = true;
            }
        }

        private void ApplySecretGardenCarveMeshes()
        {
            int sig = _carveSgCount;
            for (int i = 0; i < _carveSgCount; i++)
                sig = (sig * 397) ^ Mathf.RoundToInt(_carveSgZs[i] * 10f);

            if (sig != _builtCarveSignature || _carvedHedgesMain == null)
            {
                DestroyCarvedMeshes();
                _builtCarveSignature = sig;

                if (_cachedHedges != null)
                {
                    _carvedHedgesMain = BuildCarvedMazeMesh(_cachedHedges.MainMesh, MazeAnchor, _carveSgZs, _carveSgCount);
                    _carvedHedgesHull = BuildCarvedMazeMesh(_cachedHedges.HullMesh, MazeAnchor, _carveSgZs, _carveSgCount);
                }
                if (_cachedLamps != null)
                {
                    _carvedLampsMain = BuildCarvedMazeMesh(_cachedLamps.MainMesh, MazeAnchor, _carveSgZs, _carveSgCount);
                    _carvedLampsHull = BuildCarvedMazeMesh(_cachedLamps.HullMesh, MazeAnchor, _carveSgZs, _carveSgCount);
                }
                if (_cachedWfChunks != null)
                {
                    for (int i = 0; i < _cachedWfChunks.Length && i < 4; i++)
                    {
                        var ch = _cachedWfChunks[i];
                        if (ch == null) continue;
                        _carvedWfMain[i] = BuildCarvedMazeMesh(ch.MainMesh, Vector3.zero, _carveSgZs, _carveSgCount);
                        _carvedWfHull[i] = BuildCarvedMazeMesh(ch.HullMesh, Vector3.zero, _carveSgZs, _carveSgCount);
                    }
                }
                ExpansionCore.DebugInfo($"[EastGardenMaze] Built Z-band carved Hedge Maze meshes for {_carveSgCount} East-wing Secret Garden(s).");
            }

            if (_hedgesMainMf != null && _carvedHedgesMain != null) _hedgesMainMf.sharedMesh = _carvedHedgesMain;
            if (_hedgesHullMf != null && _carvedHedgesHull != null) _hedgesHullMf.sharedMesh = _carvedHedgesHull;
            if (_lampsMainMf != null && _carvedLampsMain != null) _lampsMainMf.sharedMesh = _carvedLampsMain;
            if (_lampsHullMf != null && _carvedLampsHull != null) _lampsHullMf.sharedMesh = _carvedLampsHull;

            for (int i = 0; i < 4; i++)
            {
                if (_wfMainMfs[i] != null && _carvedWfMain[i] != null) _wfMainMfs[i].sharedMesh = _carvedWfMain[i];
                if (_wfHullMfs[i] != null && _carvedWfHull[i] != null) _wfHullMfs[i].sharedMesh = _carvedWfHull[i];
            }

            for (int i = 0; i < _mazeLanternLights.Length; i++)
            {
                var l = _mazeLanternLights[i];
                if (l == null) continue;
                bool hideLight = false;
                float lz = _mazeLanternZs[i];
                for (int s = 0; s < _carveSgCount; s++)
                {
                    if (Mathf.Abs(lz - _carveSgZs[s]) <= 5.2f)
                    {
                        hideLight = true;
                        break;
                    }
                }
                if (l.enabled == hideLight) l.enabled = !hideLight;
            }
        }

        private void DestroyCarvedMeshes()
        {
            if (_carvedHedgesMain != null) { Object.Destroy(_carvedHedgesMain); _carvedHedgesMain = null; }
            if (_carvedHedgesHull != null) { Object.Destroy(_carvedHedgesHull); _carvedHedgesHull = null; }
            if (_carvedLampsMain != null) { Object.Destroy(_carvedLampsMain); _carvedLampsMain = null; }
            if (_carvedLampsHull != null) { Object.Destroy(_carvedLampsHull); _carvedLampsHull = null; }
            for (int i = 0; i < 4; i++)
            {
                if (_carvedWfMain[i] != null) { Object.Destroy(_carvedWfMain[i]); _carvedWfMain[i] = null; }
                if (_carvedWfHull[i] != null) { Object.Destroy(_carvedWfHull[i]); _carvedWfHull[i] = null; }
            }
        }

        private struct CarveVert
        {
            public Vector3 Pos;
            public Vector3 Normal;
            public Vector2 Uv1;
            public Vector2 Uv2;
            public Color32 Color;
            public int OrigIdx;
        }

        private static Mesh BuildCarvedMazeMesh(Mesh src, Vector3 worldOffset, float[] sgZs, int sgCount)
        {
            if (src == null || sgCount <= 0) return src;
            Vector3[] srcVerts = src.vertices;
            int vLen = srcVerts != null ? srcVerts.Length : 0;
            if (vLen == 0) return src;

            // Quick AABB check: if this mesh doesn't overlap ANY Secret Garden Z-band, reuse src untouched!
            Bounds lb = src.bounds;
            float meshMinZ = lb.min.z + worldOffset.z;
            float meshMaxZ = lb.max.z + worldOffset.z;
            bool overlapsAny = false;
            for (int k = 0; k < sgCount; k++)
            {
                float sgZ = sgZs[k];
                if (meshMaxZ >= sgZ - 7.15f && meshMinZ <= sgZ + 5.05f)
                {
                    overlapsAny = true;
                    break;
                }
            }
            if (!overlapsAny) return null; // caller falls back to original sharedMesh

            Vector3[] srcNormals = src.normals;
            Vector2[] srcUv1 = src.uv;
            Vector2[] srcUv2 = src.uv2;
            Color32[] srcColors = src.colors32;
            bool hasNormals = srcNormals != null && srcNormals.Length == vLen;
            bool hasUv1 = srcUv1 != null && srcUv1.Length == vLen;
            bool hasUv2 = srcUv2 != null && srcUv2.Length == vLen;
            bool hasColors = srcColors != null && srcColors.Length == vLen;

            var outVerts = new List<Vector3>(vLen + 512);
            for (int i = 0; i < vLen; i++) outVerts.Add(srcVerts[i]);
            List<Vector3> outNormals = hasNormals ? new List<Vector3>(vLen + 512) : null;
            if (hasNormals) for (int i = 0; i < vLen; i++) outNormals.Add(srcNormals[i]);
            List<Vector2> outUv1 = hasUv1 ? new List<Vector2>(vLen + 512) : null;
            if (hasUv1) for (int i = 0; i < vLen; i++) outUv1.Add(srcUv1[i]);
            List<Vector2> outUv2 = hasUv2 ? new List<Vector2>(vLen + 512) : null;
            if (hasUv2) for (int i = 0; i < vLen; i++) outUv2.Add(srcUv2[i]);
            List<Color32> outColors = hasColors ? new List<Color32>(vLen + 512) : null;
            if (hasColors) for (int i = 0; i < vLen; i++) outColors.Add(srcColors[i]);

            int subCount = src.subMeshCount;
            var outSubTris = new int[subCount][];
            var polyIn = new List<CarveVert>(4);
            var polySouth = new List<CarveVert>(8);
            var polyNorth = new List<CarveVert>(8);

            // Half-width 4.95m places the vertical cut plane cleanly inside Secret Garden's solid
            // South brick wall (Z = sgZ - 5.0) and North hedge/wall (Z = sgZ + 5.0)!
            const float halfBand = 4.95f;
            const float cubbyMinX = 65.4f;
            const float cubbyMaxX = 69.2f;
            const float cubbySouthExtra = 2.25f; // reaches sgZ - 7.20 behind L1 BrickWall

            for (int s = 0; s < subCount; s++)
            {
                int[] tris = src.GetTriangles(s);
                var kept = new List<int>(tris != null ? tris.Length : 0);
                if (tris != null)
                {
                    for (int t = 0; t + 2 < tris.Length; t += 3)
                    {
                        int i0 = tris[t], i1 = tris[t + 1], i2 = tris[t + 2];
                        float z0 = srcVerts[i0].z + worldOffset.z;
                        float z1 = srcVerts[i1].z + worldOffset.z;
                        float z2 = srcVerts[i2].z + worldOffset.z;
                        float tMinZ = Mathf.Min(z0, Mathf.Min(z1, z2));
                        float tMaxZ = Mathf.Max(z0, Mathf.Max(z1, z2));

                        // Find if triangle intersects any Secret Garden carve band
                        int hitSg = -1;
                        bool inCubbyX = false;
                        for (int k = 0; k < sgCount; k++)
                        {
                            float sgZ = sgZs[k];
                            float bandLo = sgZ - halfBand;
                            float bandHi = sgZ + halfBand;
                            if (tMaxZ > bandLo && tMinZ < bandHi)
                            {
                                hitSg = k;
                                break;
                            }
                            if (tMaxZ > sgZ - halfBand - cubbySouthExtra && tMinZ < bandLo)
                            {
                                float x0 = srcVerts[i0].x + worldOffset.x;
                                float x1 = srcVerts[i1].x + worldOffset.x;
                                float x2 = srcVerts[i2].x + worldOffset.x;
                                float tMinX = Mathf.Min(x0, Mathf.Min(x1, x2));
                                float tMaxX = Mathf.Max(x0, Mathf.Max(x1, x2));
                                if (tMaxX > cubbyMinX && tMinX < cubbyMaxX)
                                {
                                    hitSg = k;
                                    inCubbyX = true;
                                    break;
                                }
                            }
                        }

                        if (hitSg < 0)
                        {
                            kept.Add(i0); kept.Add(i1); kept.Add(i2);
                            continue;
                        }

                        float cLo = sgZs[hitSg] - halfBand - (inCubbyX ? cubbySouthExtra : 0f);
                        float cHi = sgZs[hitSg] + halfBand;

                        // Fully inside carve band -> drop completely
                        if (tMinZ >= cLo && tMaxZ <= cHi)
                            continue;

                        // Straddles cLo and/or cHi -> clip cleanly against both Z planes!
                        polyIn.Clear();
                        polyIn.Add(MakeCarveVert(i0, srcVerts, srcNormals, srcUv1, srcUv2, srcColors, hasNormals, hasUv1, hasUv2, hasColors));
                        polyIn.Add(MakeCarveVert(i1, srcVerts, srcNormals, srcUv1, srcUv2, srcColors, hasNormals, hasUv1, hasUv2, hasColors));
                        polyIn.Add(MakeCarveVert(i2, srcVerts, srcNormals, srcUv1, srcUv2, srcColors, hasNormals, hasUv1, hasUv2, hasColors));

                        float localLo = cLo - worldOffset.z;
                        float localHi = cHi - worldOffset.z;

                        if (tMinZ < cLo)
                        {
                            ClipCarvePolyZ(polyIn, localLo, keepLess: true, polySouth);
                            EmitCarvePoly(polySouth, kept, outVerts, outNormals, outUv1, outUv2, outColors);
                        }
                        if (tMaxZ > cHi)
                        {
                            ClipCarvePolyZ(polyIn, localHi, keepLess: false, polyNorth);
                            EmitCarvePoly(polyNorth, kept, outVerts, outNormals, outUv1, outUv2, outColors);
                        }
                    }
                }
                outSubTris[s] = kept.ToArray();
            }

            var mesh = new Mesh { name = src.name + "_SGCarved" };
            mesh.hideFlags = HideFlags.DontUnloadUnusedAsset;
            if (outVerts.Count > 65000) mesh.indexFormat = IndexFormat.UInt32;
            mesh.vertices = outVerts.ToArray();
            if (hasNormals) mesh.normals = outNormals.ToArray();
            if (hasUv1) mesh.uv = outUv1.ToArray();
            if (hasUv2) mesh.uv2 = outUv2.ToArray();
            if (hasColors) mesh.colors32 = outColors.ToArray();
            mesh.subMeshCount = subCount;
            for (int s = 0; s < subCount; s++)
                mesh.SetTriangles(outSubTris[s], s);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static CarveVert MakeCarveVert(
            int idx,
            Vector3[] verts, Vector3[] normals, Vector2[] uv1, Vector2[] uv2, Color32[] cols,
            bool hasN, bool hasU1, bool hasU2, bool hasC)
        {
            return new CarveVert
            {
                Pos = verts[idx],
                Normal = hasN ? normals[idx] : Vector3.up,
                Uv1 = hasU1 ? uv1[idx] : Vector2.zero,
                Uv2 = hasU2 ? uv2[idx] : Vector2.zero,
                Color = hasC ? cols[idx] : new Color32(255, 255, 255, 255),
                OrigIdx = idx,
            };
        }

        private static void ClipCarvePolyZ(List<CarveVert> input, float planeZ, bool keepLess, List<CarveVert> output)
        {
            output.Clear();
            int n = input.Count;
            if (n < 3) return;
            for (int i = 0; i < n; i++)
            {
                CarveVert a = input[i];
                CarveVert b = input[(i + 1) % n];
                bool aIn = keepLess ? (a.Pos.z <= planeZ) : (a.Pos.z >= planeZ);
                bool bIn = keepLess ? (b.Pos.z <= planeZ) : (b.Pos.z >= planeZ);
                if (aIn && bIn)
                {
                    output.Add(b);
                }
                else if (aIn && !bIn)
                {
                    output.Add(LerpCarveVert(a, b, planeZ));
                }
                else if (!aIn && bIn)
                {
                    output.Add(LerpCarveVert(a, b, planeZ));
                    output.Add(b);
                }
            }
        }

        private static CarveVert LerpCarveVert(CarveVert a, CarveVert b, float planeZ)
        {
            float dz = b.Pos.z - a.Pos.z;
            float t = Mathf.Abs(dz) > 1e-6f ? Mathf.Clamp01((planeZ - a.Pos.z) / dz) : 0.5f;
            return new CarveVert
            {
                Pos = Vector3.Lerp(a.Pos, b.Pos, t),
                Normal = Vector3.Lerp(a.Normal, b.Normal, t).normalized,
                Uv1 = Vector2.Lerp(a.Uv1, b.Uv1, t),
                Uv2 = Vector2.Lerp(a.Uv2, b.Uv2, t),
                Color = Color32.Lerp(a.Color, b.Color, t),
                OrigIdx = -1,
            };
        }

        private static void EmitCarvePoly(
            List<CarveVert> poly, List<int> keptTris,
            List<Vector3> outVerts, List<Vector3> outNormals,
            List<Vector2> outUv1, List<Vector2> outUv2, List<Color32> outColors)
        {
            int n = poly.Count;
            if (n < 3) return;
            int idx0 = ResolveCarveVertIndex(poly[0], outVerts, outNormals, outUv1, outUv2, outColors);
            for (int i = 1; i + 1 < n; i++)
            {
                int idx1 = ResolveCarveVertIndex(poly[i], outVerts, outNormals, outUv1, outUv2, outColors);
                int idx2 = ResolveCarveVertIndex(poly[i + 1], outVerts, outNormals, outUv1, outUv2, outColors);
                keptTris.Add(idx0);
                keptTris.Add(idx1);
                keptTris.Add(idx2);
            }
        }

        private static int ResolveCarveVertIndex(
            CarveVert v,
            List<Vector3> outVerts, List<Vector3> outNormals,
            List<Vector2> outUv1, List<Vector2> outUv2, List<Color32> outColors)
        {
            if (v.OrigIdx >= 0) return v.OrigIdx;
            int idx = outVerts.Count;
            outVerts.Add(v.Pos);
            outNormals?.Add(v.Normal);
            outUv1?.Add(v.Uv1);
            outUv2?.Add(v.Uv2);
            outColors?.Add(v.Color);
            return idx;
        }

        private static Material GetOrCreateMaterial(string matName, Material master)
        {
            if (_matCache.TryGetValue(matName, out var cached) && cached != null)
                return cached;

            Material mat;
            if (string.Equals(matName, "AmberGlow", StringComparison.OrdinalIgnoreCase))
            {
                var unlit = Shader.Find("Unlit/Color");
                mat = unlit != null ? new Material(unlit) : new Material(master);
                mat.color = new Color(0.68f, 0.48f, 0.22f, 1f);
                mat.hideFlags = HideFlags.DontUnloadUnusedAsset;
                _matCache[matName] = mat;
                return mat;
            }

            mat = new Material(master);
            mat.name = "CotR_EastMaze_" + matName;
            mat.hideFlags = HideFlags.DontUnloadUnusedAsset;
            mat.enableInstancing = true;

            Color tint = new Color(0.20f, 0.34f, 0.24f, 1f);
            float spec = 0.0f;
            float dirt = 0.08f;
            float hashes = 0.0f;
            bool usesCustomTex = false;
            bool applyFlowerWind = false;

            if (string.Equals(matName, "BoxwoodHedge", StringComparison.OrdinalIgnoreCase))
            {
                // Hand-inked Secret Garden overlapping boxwood foliage (zero Hatches_Atlas decal bleed!)
                tint = new Color(0.92f, 0.96f, 0.92f, 1f);
                spec = 0.0f;
                dirt = 0.14f;
                hashes = 0.0f;
                if (_cachedBoxwoodTex != null && mat.HasProperty("_ColorTex"))
                {
                    mat.SetTexture("_ColorTex", _cachedBoxwoodTex);
                    usesCustomTex = true;
                }
            }
            else if (matName.StartsWith("LimestoneTrim", StringComparison.OrdinalIgnoreCase))
            {
                tint = new Color(0.76f, 0.80f, 0.86f, 1f);
                spec = 0.0f;
                dirt = 0.18f;
                hashes = 0.0f;
                var stoneTex = GetOrLoadPropTex("eg_tex_limestone_trim.png");
                if (stoneTex != null && mat.HasProperty("_ColorTex"))
                {
                    mat.SetTexture("_ColorTex", stoneTex);
                    usesCustomTex = true;
                }
            }
            else if (matName.StartsWith("Petal_", StringComparison.OrdinalIgnoreCase))
            {
                string code = matName.Substring(6);
                int idx = Array.IndexOf(ColorCodes, code);
                if (idx >= 0 && idx < PetalColors.Length) tint = PetalColors[idx];
                spec = (idx == ColorBk) ? 0.015f : 0.0f; // subtle matte velvety finish on petals
                dirt = 0.02f;
                hashes = 0.0f;
                applyFlowerWind = true;
            }
            else if (string.Equals(matName, "Foliage", StringComparison.OrdinalIgnoreCase))
            {
                tint = new Color(0.15f, 0.32f, 0.20f, 1f);
                spec = 0.0f;
                dirt = 0.05f;
                applyFlowerWind = true;
            }
            else if (string.Equals(matName, "WildGrass", StringComparison.OrdinalIgnoreCase))
            {
                tint = new Color(0.13f, 0.28f, 0.20f, 1f);
                spec = 0.0f;
                dirt = 0.05f;
                applyFlowerWind = true;
            }
            else if (string.Equals(matName, "Stamen", StringComparison.OrdinalIgnoreCase))
            {
                tint = new Color(0.92f, 0.74f, 0.22f, 1f);
                spec = 0.0f;
                dirt = 0.02f;
                applyFlowerWind = true;
            }
            else if (string.Equals(matName, "WroughtIron", StringComparison.OrdinalIgnoreCase))
            {
                tint = new Color(0.76f, 0.80f, 0.86f, 1f);
                spec = 0.015f;
                dirt = 0.16f;
                var ironTex = GetOrLoadPropTex("eg_tex_wrought_iron.png");
                if (ironTex != null && mat.HasProperty("_ColorTex"))
                {
                    mat.SetTexture("_ColorTex", ironTex);
                    usesCustomTex = true;
                }
                else tint = new Color(0.14f, 0.16f, 0.20f, 1f);
            }
            else if (string.Equals(matName, "AntiqueBrass", StringComparison.OrdinalIgnoreCase))
            {
                tint = new Color(0.86f, 0.82f, 0.72f, 1f);
                spec = 0.035f;
                dirt = 0.12f;
                var brassTex = GetOrLoadPropTex("eg_tex_antique_brass.png");
                if (brassTex != null && mat.HasProperty("_ColorTex"))
                {
                    mat.SetTexture("_ColorTex", brassTex);
                    usesCustomTex = true;
                }
                else tint = new Color(0.56f, 0.44f, 0.22f, 1f);
            }

            // CRITICAL: Bequest__MasterMaterial reads albedo from _ColorTex (NOT _Color)!
            // Assign a solid 4x4 Texture2D so non-boxwood materials never inherit the Mansion palette atlas!
            if (!usesCustomTex && mat.HasProperty("_ColorTex"))
                mat.SetTexture("_ColorTex", BequestMaterialLibrary.GetSolidTexture(tint));

            if (applyFlowerWind && _cachedBequestWindShader != null)
            {
                mat.shader = _cachedBequestWindShader;
                if (mat.HasProperty("_WindStr")) mat.SetFloat("_WindStr", FlowerWindStr);
                if (mat.HasProperty("_WindSpeed")) mat.SetFloat("_WindSpeed", FlowerWindSpeed);
                if (mat.HasProperty("_WindFreq")) mat.SetFloat("_WindFreq", FlowerWindFreq);
            }

            if (mat.HasProperty("_Color")) mat.SetColor("_Color", tint);
            else mat.color = tint;
            if (mat.HasProperty("_RampOffset")) mat.SetFloat("_RampOffset", 0f);
            if (mat.HasProperty("_SpecularOpacity")) mat.SetFloat("_SpecularOpacity", spec);
            if (mat.HasProperty("_OpacityDirt")) mat.SetFloat("_OpacityDirt", dirt);
            if (mat.HasProperty("_OpacityHashes")) mat.SetFloat("_OpacityHashes", hashes);

            _matCache[matName] = mat;
            return mat;
        }

        private static Material GetOrCreateWildflowerWindOutlineMaterial(Material master, Material fallbackOutline)
        {
            if (_cachedWildflowerWindOutlineMat != null) return _cachedWildflowerWindOutlineMat;
            if (master == null || _cachedBequestWindShader == null) return fallbackOutline;

            var mat = new Material(master)
            {
                name = "CotR_EastMaze_WildflowerOutline_Wind",
                hideFlags = HideFlags.DontUnloadUnusedAsset,
                enableInstancing = true
            };
            mat.shader = _cachedBequestWindShader;

            if (mat.HasProperty("_ColorTex")) mat.SetTexture("_ColorTex", BequestMaterialLibrary.GetSolidTexture(Color.black));
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.black);
            if (mat.HasProperty("_RampColor1")) mat.SetColor("_RampColor1", Color.black);
            if (mat.HasProperty("_RampColor2")) mat.SetColor("_RampColor2", Color.black);
            if (mat.HasProperty("_RimColor")) mat.SetColor("_RimColor", Color.black);
            if (mat.HasProperty("_RimWidth")) mat.SetFloat("_RimWidth", 0f);
            if (mat.HasProperty("_SpecularOpacity")) mat.SetFloat("_SpecularOpacity", 0f);
            if (mat.HasProperty("_SpecularLevel")) mat.SetFloat("_SpecularLevel", 0f);
            if (mat.HasProperty("_OpacityDirt")) mat.SetFloat("_OpacityDirt", 0f);
            if (mat.HasProperty("_OpacityHashes")) mat.SetFloat("_OpacityHashes", 0f);
            if (mat.HasProperty("_OpacityLightmap")) mat.SetFloat("_OpacityLightmap", 0f);
            if (mat.HasProperty("_WindStr")) mat.SetFloat("_WindStr", FlowerWindStr);
            if (mat.HasProperty("_WindSpeed")) mat.SetFloat("_WindSpeed", FlowerWindSpeed);
            if (mat.HasProperty("_WindFreq")) mat.SetFloat("_WindFreq", FlowerWindFreq);

            _cachedWildflowerWindOutlineMat = mat;
            return mat;
        }

        private static void EnsureBoxwoodTexture()
        {
            if (_cachedBoxwoodTex != null) return;
            _cachedBoxwoodTex = GetOrLoadPropTex("east_maze_boxwood_tex.png");
        }

        private static Texture2D GetOrLoadPropTex(string fileName)
        {
            return EmbeddedAssetLoader.LoadTexture(
                Assembly.GetExecutingAssembly(),
                "BluePrinceExpansion.Props." + fileName,
                mipChain: true,
                filterMode: FilterMode.Bilinear,
                wrapMode: TextureWrapMode.Repeat);
        }

        private static Material FindNativeMaterial(string name)
        {
            if (_cachedBequestWindShader == null)
            {
                float now = Time.unscaledTime;
                if (now >= _nextWindLookupAt)
                {
                    _nextWindLookupAt = now + 3.0f;
                    _cachedBequestWindShader = Shader.Find("Bequest_v20/Bequest Standard (Detail) - Wind");
                    if (_cachedBequestWindShader == null)
                    {
                        var all = Resources.FindObjectsOfTypeAll<Material>(); // perf-ok: one-shot wind shader cache with 3s backoff
                        for (int i = 0; i < all.Length; i++)
                        {
                            var m = all[i];
                            if (m != null && m.shader != null &&
                                string.Equals(m.shader.name, "Bequest_v20/Bequest Standard (Detail) - Wind", StringComparison.Ordinal))
                            {
                                _cachedBequestWindShader = m.shader;
                                break;
                            }
                        }
                    }
                }
            }
            return string.Equals(name, "Bequest__MasterMaterial", StringComparison.Ordinal)
                ? BequestMaterialLibrary.GetBequestMaster()
                : BequestMaterialLibrary.GetOutlineMaterial();
        }

        private static byte[] ReadEmbeddedResourceBytes(string resourceName) =>
            EmbeddedAssetLoader.ReadBytes(Assembly.GetExecutingAssembly(), resourceName);
    }
}
