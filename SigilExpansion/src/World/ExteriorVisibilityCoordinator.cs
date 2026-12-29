using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using BluePrinceRooms;
using Il2Cpp;
using UnityEngine;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// Single-source-of-truth Exterior Visibility, Sector Culling & Fail-Loud Trigger Calibration Coordinator
    /// for Mount Holly Estate (Priority 61 — runs immediately before EastGardenPergolaController & BelvedereController).
    ///
    /// Eliminates fragmented multi-controller thresholds & slow-tick pop delays by centralizing:
    ///   1. Sightline-Before-Threshold activation: pre-activates & pre-streams East Garden (`ONLY FROM HOUSE`,
    ///      `ESideFacade`), Orindian Ruins (`_COURT CLIFF / ORINDIAN RUINS / ACTUAL RUINS`, `Alternate Views`,
    ///      `CotR_OverlookUnifiedCavern`), and hides `ONLY FROM GATE` starting at the Front Driveway sightline
    ///      (`X[48..73.5], Z[-18..22]`) — well before entering the Conservatory Pergola.
    ///   2. Occluded-Only Side-Sector culling: keeps `WEST SECTOR` and `_NORTH EAST SECTOR` active on the open
    ///      South Front Driveway (`Z < 5.0`), hiding them cleanly only inside the enclosed Pergola / East Garden /
    ///      Belvedere (`Z >= 5.0`).
    ///   3. Fail-loud multi-BoxCollider trigger calibration via `TriggerCalibrationHelper`: expands
    ///      `Trigger Court Cliff` (`Z[-22..128]`), shrinks Room 46 triggers, shifts `Fog Swap Collider - Reddington`,
    ///      and shrinks BOTH `House Collider` and all 4 BoxColliders on `House Collider except for Entrance Hall`
    ///      (using the direct path `/CULL GRID - GROUNDS/UNDERGROUND/Terain Trigger Colliders` since the root
    ///      GameObject's literal `m_Name` contains a forward slash). Logs a `[WARNING]` if any expected trigger
    ///      fails to calibrate within 5 s of day start.
    ///   4. Live diagnostic helper `SnapshotVisibilityState()` for live visibility diagnostics.
    /// </summary>
    public sealed class ExteriorVisibilityCoordinator : IExpansionModule
    {
        public string Name => "Exterior Visibility & Trigger Coordinator";
        public int Priority => 61;

        private static ExteriorVisibilityCoordinator _instance;

        // Cached vanilla roots & visibility containers (discovered once per day via O(depth) Transform.Find)
        private bool _sceneDiscovered;
        private Culler _terrainCuller;
        private GameObject _driveSectorGo;
        private Culler _driveSectorExt;
        private EnvironmentPart _driveSectorEnvPart;
        private MeshFilter _eastGroundPanelProbeMf;
        private GameObject _southSectorGo;
        private Culler _southSectorExt;
        private GameObject _eastSectorGo;
        private Culler _eastSectorExt;
        private GameObject _hideFromHouseGo;
        private GameObject _mansionEntranceGo;
        private GameObject _cliffToCullGo;
        private GameObject _hideFromCampAndStreamGo;
        private GameObject _cullableFromWestPathGo;
        private GameObject _cullableFromCliffBridgeGo;
        private GameObject _onlyFromHouseGo;
        private GameObject _ofhDriveBridgeGo;
        private GameObject _ofhDriveBridge1Go;
        private GameObject _onlyFromRoadGo;
        private GameObject _onlyFromGateGo;
        private GameObject _mansionRootGo;
        private GameObject _mansionStaticGo;
        private GameObject _eSideFacadeGo;
        private readonly GameObject[] _eastFacadeRankSlots = new GameObject[9]; // ESideFacade/1 .. 9
        private readonly GameObject[] _eastFacadeRankMeshes = new GameObject[8]; // ESideFacade/1/Rank1 .. 8/Rank8
        private GameObject _eastFacadeRank9Go;
        private GameObject _nonEntranceGo;
        private GameObject _mansionLeftGo;
        private GameObject _mansionRightGo;
        private PlayMakerFSM _houseColliderFsm;

        private GameObject _courtCliffGo;
        private EnvironmentPart _courtCliffEnvPart;
        private GameObject _orindianRuinsGo;
        private GameObject _orindianActualRuinsGo;
        private MeshFilter _orindianActualRuinsMf;
        private GameObject _orindianRuinsRocksGo;
        private GameObject _orindianRuinsColGo;
        private GameObject _orindianAltViewsGo;

        private GameObject _northEastSectorGo;
        private Culler _northEastSectorExt;
        private GameObject _westSectorGo;
        private Culler _westSectorExt;
        private GameObject _grassEdgeGo;
        private GameObject _terrainWestGo;
        private GameObject _terrainWestTopGo;
        private GameObject _westNorthRiverDriveGo;
        private GameObject _groundPanel8cTreeGo;
        private GameObject _groundPanel8cDeadTreeGo;
        private readonly List<GameObject> _floatingNeTrees = new List<GameObject>(24);

        // Registered custom Overlook/Cavern roots owned by BelvedereController
        private GameObject _orindianCliffPlinthGo;
        private GameObject _overlookVanillaCavernGo;

        // East-wing Secret Garden <-> East Garden mutual-exclusion coordinator
        private sealed class EastSecretGardenEntry
        {
            public int InstanceId;
            public GameObject Root;
            public GameObject FacadeGo;
            public Vector3 Pos;
            public Collider WestDoorCollider;
            public Vector3 WestDoorClosedPos;
            public Collider[] AllColliders;
            public Renderer[] AllRenderers;
            public Light[] AllLights;
            public bool Suppressed;
            public readonly List<Collider> SuppressedColliders = new List<Collider>(64);
            public readonly List<Renderer> SuppressedRenderers = new List<Renderer>(128);
            public readonly List<Light> SuppressedLights = new List<Light>(16);
        }

        private GameObject _eastGroundPanelsGo;
        private readonly GameObject[] _eastGroundPanelSlots = new GameObject[7]; // GroundPanel 2c..8c
        private readonly GameObject[] _eastGroundPanelMeshes = new GameObject[7]; // GroundPanel 2c..8c Mesh
        private readonly List<GameObject> _eastGardenOverlayRoots = new List<GameObject>(8);
        private readonly List<EastSecretGardenEntry> _eastSecretGardens = new List<EastSecretGardenEntry>(2);
        private int _lastInstRoomCount = -1;
        private IntPtr _lastCheckedLastRoomPtr = IntPtr.Zero;
        private bool _insideEastSecretGarden;
        private bool _outsideEastGardenWithSg;
        private bool _forceOutsideEastGardenOnce;

        // Cached shrunk (X <= 59.7 for East Garden) vs expanded (X <= 76.0 for East-wing Secret Garden) BoxCollider
        // shapes on House Collider & House Collider except for Entrance Hall so walking past X=59.7 inside an
        // East-wing Secret Garden never exits House Collider and never pops ONLY_FROM_ROAD/GATE/HIDE_FROM_HOUSE/Cyprus trees!
        private struct HouseTriggerBoundsPair
        {
            public BoxCollider Col;
            public Vector3 ShrunkCenter;
            public Vector3 ShrunkSize;
            public Vector3 ExpandedCenter;
            public Vector3 ExpandedSize;
        }
        private struct RankOverlayRoot
        {
            public GameObject Root;
            public int Rank;
        }
        private readonly List<RankOverlayRoot> _eastGardenRankOverlayRoots = new List<RankOverlayRoot>(6);
        private readonly float[] _sgZScratch = new float[4];
        private int _sgRankMask;

        private readonly List<HouseTriggerBoundsPair> _houseTriggerPairs = new List<HouseTriggerBoundsPair>(6);
        private bool _houseTriggersExpandedForSg;

        // Visibility state flags
        private bool _forcedOnlyFromHouse;
        private bool _forcedESideFacade;
        private bool _forcedDriveSectorExt;
        private bool _forcedSouthSectorExt;
        private bool _forcedEastSectorExt;
        private bool _hidOnlyFromRoad;
        private bool _hidOnlyFromGate;
        private bool _hidEastFacadeRank9;
        private bool _eastFacadeRank9WasActive;

        private bool _playerInOrindianRuins;
        private bool _forcingCliffVista;
        private bool _hidDriveSectorForOrindian;
        private bool _hidGrassEdgeForOrindian;
        private bool _hidNorthEastSector;
        private bool _northEastSectorWasActive;
        private bool _hidWestSector;
        private bool _westSectorWasActive;
        private bool _hidTerrainWest;
        private bool _terrainWestWasActive;
        private bool _terrainWestTopWasActive;
        private bool _westNorthRiverDriveWasActive;

        // Fail-loud trigger calibration flags
        private bool _calCourtCliff;
        private bool _calRoom46;
        private bool _calFogSwap;
        private bool _calCullGridHouse;
        private bool _loggedCalibrationTimeoutWarning;
        private float _dayStartedAt;
        private float _nextSlowTick;
        private float _nextCourtCliffStreamRetry;
        private float _nextDriveSectorStreamRetry;

        public static bool IsPlayerInOrindianRuins => _instance != null && _instance._playerInOrindianRuins;
        public static bool IsCourtCliffActive => _instance != null && _instance._courtCliffGo != null && _instance._courtCliffGo.activeInHierarchy;
        public static bool IsInsideEastSecretGarden => _instance != null && _instance._insideEastSecretGarden;

        /// <summary>
        /// Registers an East Garden world root (Hedge Maze, Ambiance, Mary Letter, Rosewary Statue Cavity,
        /// Gardener's Graft Statue Vine) so it hides cleanly whenever the player enters or peers into an
        /// East-wing Secret Garden, and restores automatically once they leave Secret Garden.
        /// </summary>
        public static void RegisterEastGardenOverlayRoot(GameObject root)
        {
            var inst = _instance;
            if (inst == null || root == null) return;
            for (int i = inst._eastGardenOverlayRoots.Count - 1; i >= 0; i--)
            {
                var existing = inst._eastGardenOverlayRoots[i];
                if (existing == null)
                {
                    inst._eastGardenOverlayRoots.RemoveAt(i);
                }
                else if (existing.GetInstanceID() == root.GetInstanceID())
                {
                    if (root.activeSelf == inst._insideEastSecretGarden)
                        root.SetActive(!inst._insideEastSecretGarden);
                    return;
                }
            }
            inst._eastGardenOverlayRoots.Add(root);
            if (root.activeSelf == inst._insideEastSecretGarden)
                root.SetActive(!inst._insideEastSecretGarden);
        }

        /// <summary>
        /// Registers a rank-specific East Garden world prop (e.g., Mary's Letter at Rank 3, Rosewary Statue
        /// Cavity & Gardener's Graft Statue Vine at Rank 4) so it stays hidden while indoors ONLY when an
        /// East-wing Secret Garden occupies that same rank, and restores automatically outside in East Garden.
        /// </summary>
        public static void RegisterEastGardenRankOverlayRoot(GameObject root, int rank)
        {
            var inst = _instance;
            if (inst == null || root == null) return;
            for (int i = inst._eastGardenRankOverlayRoots.Count - 1; i >= 0; i--)
            {
                var existing = inst._eastGardenRankOverlayRoots[i].Root;
                if (existing == null)
                {
                    inst._eastGardenRankOverlayRoots.RemoveAt(i);
                }
                else if (existing.GetInstanceID() == root.GetInstanceID())
                {
                    inst._eastGardenRankOverlayRoots[i] = new RankOverlayRoot { Root = root, Rank = rank };
                    inst.SyncEastGardenRankOverlays();
                    return;
                }
            }
            inst._eastGardenRankOverlayRoots.Add(new RankOverlayRoot { Root = root, Rank = rank });
            inst.SyncEastGardenRankOverlays();
        }

#if DEBUG
        /// <summary>
        /// Signals that a debug warp is moving the player directly into the East Garden exterior so
        /// even warping from a Rank 4 Secret Garden to Exit ST transitions cleanly into OutsideEastGarden mode.
        /// </summary>
        public static void NotifyDebugWarpToEastGarden()
        {
            var inst = _instance;
            if (inst == null) return;
            inst._forceOutsideEastGardenOnce = true;
        }
#endif

        /// <summary>
        /// Registers BelvedereController's unified Overlook Cavern & NE Stone Mound roots so visibility
        /// stays 100% synchronized with `_COURT CLIFF` and `ACTUAL RUINS` in one place.
        /// </summary>
        public static void RegisterOrindianCavernRoots(GameObject cliffPlinthGo, GameObject vanillaCavernGo)
        {
            if (_instance == null) return;
            _instance._orindianCliffPlinthGo = cliffPlinthGo;
            _instance._overlookVanillaCavernGo = vanillaCavernGo;
            if (_instance._orindianRuinsRocksGo != null && _instance._orindianRuinsRocksGo.activeSelf)
                _instance._orindianRuinsRocksGo.SetActive(false);
        }

        public static void UnregisterOrindianCavernRoots()
        {
            if (_instance == null) return;
            _instance._orindianCliffPlinthGo = null;
            _instance._overlookVanillaCavernGo = null;
        }

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
        }

        public void OnNewDay(int dayNumber)
        {
            _sceneDiscovered = false;
            _terrainCuller = null;
            _driveSectorGo = null;
            _driveSectorExt = null;
            _driveSectorEnvPart = null;
            _eastGroundPanelProbeMf = null;
            _southSectorGo = null;
            _southSectorExt = null;
            _eastSectorGo = null;
            _eastSectorExt = null;
            _hideFromHouseGo = null;
            _mansionEntranceGo = null;
            _cliffToCullGo = null;
            _hideFromCampAndStreamGo = null;
            _cullableFromWestPathGo = null;
            _cullableFromCliffBridgeGo = null;
            _onlyFromHouseGo = null;
            _ofhDriveBridgeGo = null;
            _ofhDriveBridge1Go = null;
            _onlyFromRoadGo = null;
            _onlyFromGateGo = null;
            _mansionRootGo = null;
            _mansionStaticGo = null;
            _eSideFacadeGo = null;
            Array.Clear(_eastFacadeRankSlots, 0, _eastFacadeRankSlots.Length);
            Array.Clear(_eastFacadeRankMeshes, 0, _eastFacadeRankMeshes.Length);
            _eastFacadeRank9Go = null;
            _nonEntranceGo = null;
            _mansionLeftGo = null;
            _mansionRightGo = null;
            _houseColliderFsm = null;

            _courtCliffGo = null;
            _courtCliffEnvPart = null;
            _orindianRuinsGo = null;
            _orindianActualRuinsGo = null;
            _orindianActualRuinsMf = null;
            _orindianRuinsRocksGo = null;
            _orindianRuinsColGo = null;
            _orindianAltViewsGo = null;

            _northEastSectorGo = null;
            _northEastSectorExt = null;
            _westSectorGo = null;
            _westSectorExt = null;
            _grassEdgeGo = null;
            _terrainWestGo = null;
            _terrainWestTopGo = null;
            _westNorthRiverDriveGo = null;
            _groundPanel8cTreeGo = null;
            _groundPanel8cDeadTreeGo = null;
            _floatingNeTrees.Clear();

            _orindianCliffPlinthGo = null;
            _overlookVanillaCavernGo = null;

            _eastGroundPanelsGo = null;
            Array.Clear(_eastGroundPanelSlots, 0, _eastGroundPanelSlots.Length);
            Array.Clear(_eastGroundPanelMeshes, 0, _eastGroundPanelMeshes.Length);
            _eastGardenOverlayRoots.Clear();
            _eastGardenRankOverlayRoots.Clear();
            _eastSecretGardens.Clear();
            _sgRankMask = 0;
            _lastInstRoomCount = -1;
            _lastCheckedLastRoomPtr = IntPtr.Zero;
            _insideEastSecretGarden = false;
            _outsideEastGardenWithSg = false;
            _forceOutsideEastGardenOnce = false;
            _houseTriggerPairs.Clear();
            _houseTriggersExpandedForSg = false;

            _forcedOnlyFromHouse = false;
            _forcedESideFacade = false;
            _forcedDriveSectorExt = false;
            _forcedSouthSectorExt = false;
            _forcedEastSectorExt = false;
            _hidOnlyFromRoad = false;
            _hidOnlyFromGate = false;
            _hidEastFacadeRank9 = false;
            _eastFacadeRank9WasActive = false;

            _playerInOrindianRuins = false;
            _forcingCliffVista = false;
            _hidDriveSectorForOrindian = false;
            _hidGrassEdgeForOrindian = false;
            _hidNorthEastSector = false;
            _northEastSectorWasActive = false;
            _hidWestSector = false;
            _westSectorWasActive = false;
            _hidTerrainWest = false;
            _terrainWestWasActive = false;
            _terrainWestTopWasActive = false;
            _westNorthRiverDriveWasActive = false;

            _calCourtCliff = false;
            _calRoom46 = false;
            _calFogSwap = false;
            _calCullGridHouse = false;
            _loggedCalibrationTimeoutWarning = false;

            float now = Time.unscaledTime;
            _dayStartedAt = now;
            _nextSlowTick = now + 0.43f; // Staggered prime offset (Pergola=0.40s/0.30s, Belvedere=0.53s/0.37s)
            _nextCourtCliffStreamRetry = 0f;
            _nextDriveSectorStreamRetry = 0f;
        }

        public void OnUpdate()
        {
            if (GridManager.Instance == null) return;

            try
            {
                float now = Time.unscaledTime;
                if (now >= _nextSlowTick)
                {
                    _nextSlowTick = now + 0.43f;
                    if (!_sceneDiscovered)
                        DiscoverExteriorSceneRoots();
                    TryCalibrateAllExteriorTriggers(now);
                }

                // Change-driven discovery of any East-wing Secret Garden (Col 5, X >= 49.5)
                RefreshEastSecretGardensIfNeeded();

                // Per-frame O(1) visibility continuity (zero allocations, zero slow-tick pop lag!)
                if (_sceneDiscovered)
                {
                    var player = ExpansionSceneCache.GetPlayerTransform();
                    if (player != null)
                    {
                        Vector3 p = player.position;
                        UpdateEastSecretGardenOverlap(p);
                        UpdatePlayerInOrindianRuinsState(p);
                        UpdateEastAndFacadeVisibility(p);
                        UpdateCliffsideAndSectorVisibility(p);
                        UpdateOverlookCavernUndergroundGuard(p);
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[ExteriorVisibility] OnUpdate error: {ex.Message}");
            }
        }


        // --------------------------------------------------------------------
        // One-Shot O(depth) Scene Discovery
        // --------------------------------------------------------------------
        private void DiscoverExteriorSceneRoots()
        {
            var terrainRoot = ExpansionSceneCache.GetTerrainRoot();
            if (terrainRoot == null) return;
            Transform terrainTf = terrainRoot.transform;

            _sceneDiscovered = true;
            _terrainCuller = terrainRoot.GetComponent<Culler>();

            var dsTr = terrainTf.Find("DRIVE SECTOR");
            if (dsTr != null)
            {
                _driveSectorGo = dsTr.gameObject;
                _driveSectorExt = _driveSectorGo.GetComponent<ExternalObjects>() ?? _driveSectorGo.GetComponent<Culler>();
                _driveSectorEnvPart = _driveSectorGo.GetComponent<EnvironmentPart>();
                var hfhTr = dsTr.Find("HIDE FROM HOUSE");
                _hideFromHouseGo = hfhTr != null ? hfhTr.gameObject : null;
            }

            var ssTr = terrainTf.Find("SOUTH SECTOR");
            if (ssTr != null)
            {
                _southSectorGo = ssTr.gameObject;
                _southSectorExt = _southSectorGo.GetComponent<ExternalObjects>() ?? _southSectorGo.GetComponent<Culler>();
                var meTr = ssTr.Find("mansion Entrance");
                _mansionEntranceGo = meTr != null ? meTr.gameObject : null;
                var ctcTr = ssTr.Find("_CLIFF AREA/_CLIFF TO CULL");
                if (ctcTr != null)
                {
                    _cliffToCullGo = ctcTr.gameObject;
                    var hfcsTr = ctcTr.Find("HIDE FROM CAMP & STREAM");
                    _hideFromCampAndStreamGo = hfcsTr != null ? hfcsTr.gameObject : null;
                }
                var cfwpTr = ssTr.Find("_MAIN AREA/_CULLABLE - main area/CULLABLE FROM WEST PATH");
                if (cfwpTr != null)
                {
                    _cullableFromWestPathGo = cfwpTr.gameObject;
                    var cfcbTr = cfwpTr.Find("CULLABLE FROM DRIVE/CULLABLE FROM CLIFF & BRIDGE");
                    _cullableFromCliffBridgeGo = cfcbTr != null ? cfcbTr.gameObject : null;
                }
            }

            var esTr = terrainTf.Find("EAST SECTOR");
            if (esTr != null)
            {
                _eastSectorGo = esTr.gameObject;
                _eastSectorExt = _eastSectorGo.GetComponent<ExternalObjects>() ?? _eastSectorGo.GetComponent<Culler>();
            }

            var ofhTr = terrainTf.Find("DRIVE SECTOR/ALWAYS ON/ONLY FROM HOUSE");
            _onlyFromHouseGo = ofhTr != null ? ofhTr.gameObject : null;
            if (ofhTr != null)
            {
                var egpTr = ofhTr.Find("GROUND PANELS");
                _eastGroundPanelsGo = egpTr != null ? egpTr.gameObject : null;
                if (egpTr != null)
                {
                    for (int rank = 2; rank <= 8; rank++)
                    {
                        var slotTr = egpTr.Find($"GroundPanel {rank}c");
                        _eastGroundPanelSlots[rank - 2] = slotTr != null ? slotTr.gameObject : null;
                        if (slotTr != null)
                        {
                            var meshTr = slotTr.Find($"GroundPanel {rank}c Mesh");
                            _eastGroundPanelMeshes[rank - 2] = meshTr != null ? meshTr.gameObject : null;
                            if (rank == 4 && meshTr != null)
                                _eastGroundPanelProbeMf = meshTr.GetComponent<MeshFilter>();
                        }
                    }
                }
                var dbTr = ofhTr.Find("SIDE GRASS - East/_Combined Mesh [NOLIGHT - EAST SIDEGRASS nopanel]/DRIVE BRIDGE");
                _ofhDriveBridgeGo = dbTr != null ? dbTr.gameObject : null;
                var db1Tr = ofhTr.Find("SIDE GRASS - East/_Combined Mesh [NOLIGHT - EAST SIDEGRASS nopanel]/DRIVE BRIDGE (1)");
                _ofhDriveBridge1Go = db1Tr != null ? db1Tr.gameObject : null;
            }
            var ofrTr = terrainTf.Find("DRIVE SECTOR/ALWAYS ON/ONLY FROM ROAD");
            _onlyFromRoadGo = ofrTr != null ? ofrTr.gameObject : null;
            var ofgTr = terrainTf.Find("DRIVE SECTOR/ALWAYS ON/ONLY FROM GATE");
            _onlyFromGateGo = ofgTr != null ? ofgTr.gameObject : null;

            var mansionRoot = BluePrinceFramework.Scene.GameSceneCache.GetMansionRoot();
            _mansionRootGo = mansionRoot;
            if (mansionRoot != null)
            {
                var staticTr = mansionRoot.transform.Find("_STATIC - mansion");
                _mansionStaticGo = staticTr != null ? staticTr.gameObject : null;
                var esfTr = mansionRoot.transform.Find("_STATIC - mansion/ESideFacade");
                _eSideFacadeGo = esfTr != null ? esfTr.gameObject : null;
                if (esfTr != null)
                {
                    for (int rank = 1; rank <= 9; rank++)
                    {
                        var slotTr = esfTr.Find($"{rank}");
                        _eastFacadeRankSlots[rank - 1] = slotTr != null ? slotTr.gameObject : null;
                        if (rank <= 8)
                        {
                            var rankTr = slotTr != null ? slotTr.Find($"Rank{rank}") : null;
                            _eastFacadeRankMeshes[rank - 1] = rankTr != null ? rankTr.gameObject : null;
                        }
                    }
                }
                var r9East = mansionRoot.transform.Find("_STATIC - mansion/ESideFacade/9/Rank9");
                _eastFacadeRank9Go = r9East != null ? r9East.gameObject : null;
                var nonEnt = mansionRoot.transform.Find("_STATIC - mansion/NonEntrance");
                _nonEntranceGo = nonEnt != null ? nonEnt.gameObject : null;
                if (nonEnt != null)
                {
                    var leftTr = nonEnt.Find("BP Mansion Standard - LEFT");
                    _mansionLeftGo = leftTr != null ? leftTr.gameObject : null;
                    var rightTr = nonEnt.Find("BP Mansion Standard - RIGHT");
                    _mansionRightGo = rightTr != null ? rightTr.gameObject : null;
                }
            }

            var ccTf = terrainTf.Find("EAST SECTOR/_COURT CLIFF");
            if (ccTf != null)
            {
                _courtCliffGo = ccTf.gameObject;
                _courtCliffEnvPart = _courtCliffGo.GetComponentInChildren<EnvironmentPart>(true);
                var orTf = ccTf.Find("ORINDIAN RUINS");
                if (orTf != null)
                {
                    _orindianRuinsGo = orTf.gameObject;
                    var arTf = orTf.Find("ACTUAL RUINS");
                    if (arTf != null)
                    {
                        _orindianActualRuinsGo = arTf.gameObject;
                        _orindianActualRuinsMf = arTf.GetComponent<MeshFilter>();
                        var rocksTf = arTf.Find("ROCKS");
                        if (rocksTf != null) _orindianRuinsRocksGo = rocksTf.gameObject;
                    }
                    var colTf = orTf.Find("COLLIDER");
                    if (colTf != null) _orindianRuinsColGo = colTf.gameObject;
                    var avTf = orTf.Find("Alternate Views");
                    if (avTf != null) _orindianAltViewsGo = avTf.gameObject;
                }
            }

            var gp8Tree = terrainTf.Find("DRIVE SECTOR/ALWAYS ON/ONLY FROM HOUSE/GROUND PANELS/GroundPanel 8c/TREE C (6)");
            if (gp8Tree != null)
            {
                _groundPanel8cTreeGo = gp8Tree.gameObject;
                if (_groundPanel8cTreeGo.activeSelf)
                    _groundPanel8cTreeGo.SetActive(false);
            }

            var gp8DeadTree = terrainTf.Find("DRIVE SECTOR/ALWAYS ON/ONLY FROM HOUSE/GROUND PANELS/GroundPanel 8c/Tree_Leafy_01_LOD2 (15)");
            if (gp8DeadTree != null)
            {
                _groundPanel8cDeadTreeGo = gp8DeadTree.gameObject;
                if (_groundPanel8cDeadTreeGo.activeSelf)
                    _groundPanel8cDeadTreeGo.SetActive(false);
            }

            var neTf = terrainTf.Find("_NORTH EAST SECTOR");
            if (neTf != null)
            {
                _northEastSectorGo = neTf.gameObject;
                _northEastSectorExt = _northEastSectorGo.GetComponent<ExternalObjects>() ?? _northEastSectorGo.GetComponent<Culler>();
            }

            var wsTf = terrainTf.Find("WEST SECTOR");
            if (wsTf != null)
            {
                _westSectorGo = wsTf.gameObject;
                _westSectorExt = _westSectorGo.GetComponent<ExternalObjects>() ?? _westSectorGo.GetComponent<Culler>();
            }

            var geTf = terrainTf.Find("GRASS EDGE");
            if (geTf != null) _grassEdgeGo = geTf.gameObject;

            var twTf = terrainTf.Find("WEST SECTOR/Terrain - West ");
            if (twTf != null) _terrainWestGo = twTf.gameObject;
            var twtTf = terrainTf.Find("WEST SECTOR/Terrain - West  Top - just recieve");
            if (twtTf != null) _terrainWestTopGo = twtTf.gameObject;
            var wnrTf = terrainTf.Find("WEST SECTOR/_NORTH RIVER/Terrain - DriveWAY");
            if (wnrTf != null) _westNorthRiverDriveGo = wnrTf.gameObject;

            var sbTf = terrainTf.Find("DRIVE SECTOR/ALWAYS ON/ONLY FROM HOUSE/Spherical Bilboards (do not bake)");
            if (sbTf != null)
            {
                int childCount = sbTf.childCount;
                for (int i = 0; i < childCount; i++)
                {
                    var tt = sbTf.GetChild(i);
                    if (tt != null && tt.position.z >= 94.5f)
                    {
                        var go = tt.gameObject;
                        _floatingNeTrees.Add(go);
                        // Hide immediately on discovery (not lazily at X >= 48) so back-of-East-Garden
                        // floating billboard trees never pop out mid-walk when approaching the thorny arch!
                        if (go.activeSelf) go.SetActive(false);
                    }
                }
            }
        }

        // --------------------------------------------------------------------
        // Fail-Loud Multi-BoxCollider Exterior Trigger Calibration
        // --------------------------------------------------------------------
        private void TryCalibrateAllExteriorTriggers(float now)
        {
            if (_calCourtCliff && _calRoom46 && _calFogSwap && _calCullGridHouse)
                return;

            // 1. Expand /Addressables Triggers/Trigger Court Cliff to Z[-22..128] so _COURT CLIFF pre-streams
            //    BEFORE entering the Conservatory Pergola (zero delayed Addressables pop-in!)
            if (!_calCourtCliff)
            {
                var addrRoot = GameObject.Find("/Addressables Triggers");
                if (addrRoot != null)
                {
                    int n = TriggerCalibrationHelper.SetAllTriggersWorldBounds(
                        addrRoot.transform.Find("Trigger Court Cliff"),
                        5.0f, 108.0f, -5.0f, 12.0f, -22.0f, 128.0f);
                    if (n > 0)
                    {
                        _calCourtCliff = true;
                        ExpansionCore.DebugInfo("[ExteriorVisibility] Expanded Trigger Court Cliff to X[5..108], Z[-22..128].");
                    }
                }
            }

            // 2. Shrink Room 46's 4 overhanging triggers strictly to Room 46 interior X[30.35..39.65], Z[100.35..109.45]
            if (!_calRoom46)
            {
                var sysRoot = GameObject.Find("/__SYSTEM");
                if (sysRoot != null)
                {
                    var gridTf = sysRoot.transform.Find("THE GRID");
                    if (gridTf != null)
                    {
                        int n = 0;
                        n += TriggerCalibrationHelper.ShrinkAllTriggersXZ(gridTf.Find("46 Cull - terrain"), 30.35f, 39.65f, 100.35f, 109.45f);
                        n += TriggerCalibrationHelper.ShrinkAllTriggersXZ(gridTf.Find("46 Cull - facade"),  30.35f, 39.65f, 102.90f, 109.45f);
                        n += TriggerCalibrationHelper.ShrinkAllTriggersXZ(gridTf.Find("RANK 10"),           30.35f, 39.65f, 100.35f, 109.45f);
                        n += TriggerCalibrationHelper.ShrinkAllTriggersXZ(gridTf.Find("Tile 46"),           30.35f, 39.65f, 100.35f, 109.45f);
                        if (n >= 4)
                        {
                            _calRoom46 = true;
                            ExpansionCore.DebugInfo($"[ExteriorVisibility] Shrunk {n} Room 46 interior trigger collider(s).");
                        }
                    }
                }
            }

            // 3. Shrink Fog Swap Collider - Reddington eastward out of East Garden (X[73.5..98.1])
            if (!_calFogSwap)
            {
                var terrainRoot = ExpansionSceneCache.GetTerrainRoot();
                if (terrainRoot != null)
                {
                    var fogTf = terrainRoot.transform.Find("EAST SECTOR/_GROTTO/_GROTTO GAMEPLAY/Fog Swap Collider - Reddington");
                    if (fogTf != null)
                    {
                        // Fog Swap Collider starts active=False until Grotto opens; set local bounds directly if inactive
                        if (fogTf.gameObject.activeInHierarchy)
                        {
                            if (TriggerCalibrationHelper.ShrinkAllTriggersXZ(fogTf, 73.5f, 98.1f, 47.9f, 106.5f) > 0)
                                _calFogSwap = true;
                        }
                        else
                        {
                            var cols = fogTf.GetComponents<BoxCollider>();
                            if (cols != null && cols.Length > 0)
                            {
                                for (int i = 0; i < cols.Length; i++)
                                    TriggerCalibrationHelper.SetBoxColliderWorldBounds(cols[i], 73.5f, 98.1f, -5.0f, 15.6f, 47.9f, 106.5f);
                                _calFogSwap = true;
                            }
                        }
                    }
                }
            }

            // 4. Shrink House Collider & ALL 4 BoxColliders on House Collider except for Entrance Hall out of East Garden.
            //    CRITICAL: Root GameObject's literal m_Name is "CULL GRID - GROUNDS/UNDERGROUND" (contains '/'),
            //    so ALWAYS look up Terain Trigger Colliders directly rather than "/CULL GRID - GROUNDS"!
            if (!_calCullGridHouse)
            {
                var trigGo = GameObject.Find("/CULL GRID - GROUNDS/UNDERGROUND/Terain Trigger Colliders");
                if (trigGo != null && trigGo.activeInHierarchy)
                {
                    var trigRoot = trigGo.transform;
                    var hcTf = trigRoot.Find("House Collider");
                    var hceTf = trigRoot.Find("House Collider except for Entrance Hall");
                    if (hcTf != null && hceTf != null && hcTf.gameObject.activeInHierarchy && hceTf.gameObject.activeInHierarchy)
                    {
                        _houseTriggerPairs.Clear();
                        int hcCount = CalibrateHouseTriggerWithSgExpansion(hcTf, 15.8f, 59.7f, 76.0f, 10.4f, 99.7f, fixedXZ: true);
                        int hceCount = CalibrateHouseTriggerWithSgExpansion(hceTf, 0f, 59.7f, 76.0f, 0f, 99.7f, fixedXZ: false);
                        if (hcCount > 0)
                        {
                            _houseColliderFsm = hcTf.GetComponent<PlayMakerFSM>();
                            _calCullGridHouse = true;
                            if (_insideEastSecretGarden)
                                SetHouseTriggersExpandedForSecretGarden(true);
                            ExpansionCore.DebugInfo($"[ExteriorVisibility] Calibrated /CULL GRID - GROUNDS House triggers out of East Garden (House Collider={hcCount}, House Collider except for Entrance Hall={hceCount} BoxCollider(s), expandablePairs={_houseTriggerPairs.Count}).");
                        }
                    }
                }
            }

            // Fail-loud safeguard: warn once after 5s if any expected exterior trigger failed to calibrate
            if (!_loggedCalibrationTimeoutWarning && (now - _dayStartedAt) >= 5.0f)
            {
                if (!_calCourtCliff || !_calRoom46 || !_calFogSwap || !_calCullGridHouse)
                {
                    _loggedCalibrationTimeoutWarning = true;
                    ExpansionCore.Log.Warning(
                        $"[ExteriorVisibility] Trigger calibration incomplete after 5s! " +
                        $"CourtCliff={_calCourtCliff}, Room46={_calRoom46}, FogSwap={_calFogSwap}, CullGridHouse={_calCullGridHouse}. " +
                        $"Check level2 trigger paths or activeInHierarchy state.");
                }
            }
        }

        // --------------------------------------------------------------------
        // Dynamic House Collider Expansion Helper (East-Wing Secret Garden)
        // --------------------------------------------------------------------
        private int CalibrateHouseTriggerWithSgExpansion(
            Transform tf,
            float fixedMinX, float shrunkMaxX, float expandedMaxX,
            float fixedMinZ, float maxAllowedZ,
            bool fixedXZ)
        {
            if (tf == null || !tf.gameObject.activeInHierarchy) return 0;
            var cols = tf.GetComponents<BoxCollider>();
            if (cols == null) return 0;
            int count = 0;
            for (int i = 0; i < cols.Length; i++)
            {
                var bc = cols[i];
                if (bc == null || !bc.enabled) continue;
                Bounds b = bc.bounds;
                if (b.size.sqrMagnitude < 0.01f) continue;

                float minX = fixedXZ ? fixedMinX : b.min.x;
                float minZ = fixedXZ ? fixedMinZ : b.min.z;
                float maxZ = fixedXZ ? maxAllowedZ : Mathf.Min(b.max.z, maxAllowedZ);
                if (maxZ <= minZ + 0.1f) maxZ = minZ + 0.1f;

                bool overlapsEast = fixedXZ || b.max.x > shrunkMaxX + 0.01f;
                float expMaxX = overlapsEast ? Mathf.Max(b.max.x, expandedMaxX) : b.max.x;
                float shrMaxX = fixedXZ ? shrunkMaxX : Mathf.Min(b.max.x, shrunkMaxX);
                if (shrMaxX <= minX + 0.1f) shrMaxX = minX + 0.1f;

                if (overlapsEast)
                {
                    TriggerCalibrationHelper.SetBoxColliderWorldBounds(bc, minX, expMaxX, b.min.y, b.max.y, minZ, maxZ);
                    Vector3 expCenter = bc.center;
                    Vector3 expSize = bc.size;

                    TriggerCalibrationHelper.SetBoxColliderWorldBounds(bc, minX, shrMaxX, b.min.y, b.max.y, minZ, maxZ);
                    Vector3 shrCenter = bc.center;
                    Vector3 shrSize = bc.size;

                    _houseTriggerPairs.Add(new HouseTriggerBoundsPair
                    {
                        Col = bc,
                        ShrunkCenter = shrCenter,
                        ShrunkSize = shrSize,
                        ExpandedCenter = expCenter,
                        ExpandedSize = expSize,
                    });
                    count++;
                }
                else if (maxZ < b.max.z - 0.01f)
                {
                    TriggerCalibrationHelper.SetBoxColliderWorldBounds(bc, minX, shrMaxX, b.min.y, b.max.y, minZ, maxZ);
                    count++;
                }
            }
            return count;
        }

        private void SetHouseTriggersExpandedForSecretGarden(bool expanded)
        {
            if (_houseTriggersExpandedForSg == expanded) return;
            _houseTriggersExpandedForSg = expanded;
            for (int i = 0; i < _houseTriggerPairs.Count; i++)
            {
                var p = _houseTriggerPairs[i];
                if (p.Col == null) continue;
                p.Col.center = expanded ? p.ExpandedCenter : p.ShrunkCenter;
                p.Col.size = expanded ? p.ExpandedSize : p.ShrunkSize;
            }
        }

        // --------------------------------------------------------------------
        // East-Wing Secret Garden <-> East Garden Mutual-Exclusion Coordinator
        // --------------------------------------------------------------------
        internal static void ResetRoomCachesAfterQuickLoad()
        {
            if (_instance == null) return;
            _instance._eastSecretGardens.Clear();
            _instance._lastInstRoomCount = -1;
            _instance._lastCheckedLastRoomPtr = IntPtr.Zero;
        }

        private void RefreshEastSecretGardensIfNeeded()
        {
            var gm = GridManager.Instance;
            if (gm == null) return;
            var instList = gm.InstantiatedRoomList;
            int count = instList != null ? instList.Count : 0;
            var lr = gm.LastRoom;
            IntPtr lrPtr = lr != null ? lr.Pointer : IntPtr.Zero;

            if (count == _lastInstRoomCount && lrPtr == _lastCheckedLastRoomPtr) return;
            _lastInstRoomCount = count;
            _lastCheckedLastRoomPtr = lrPtr;

            if (lr != null)
                TryRegisterEastSecretGardenRoom(lr.gameObject);

            if (instList != null)
            {
                for (int i = 0; i < count; i++)
                {
                    var r = instList[i];
                    if (r != null)
                        TryRegisterEastSecretGardenRoom(r.gameObject);
                }
            }
        }

        private void TryRegisterEastSecretGardenRoom(GameObject go)
        {
            if (go == null) return;
            string rName = go.name;
            if (string.IsNullOrEmpty(rName) || rName.IndexOf("Secret Garden", StringComparison.OrdinalIgnoreCase) < 0)
                return;

            Vector3 pos = go.transform.position;
            // Strictly East Wing (Column 5 centers at X=55.0); West Wing (X=15.0) & unplaced pool rooms (Y<-50) are untouched.
            if (pos.y <= -50f || pos.x < 49.5f) return;

            int id = go.GetInstanceID();
            for (int j = 0; j < _eastSecretGardens.Count; j++)
            {
                if (_eastSecretGardens[j].InstanceId == id)
                {
                    _eastSecretGardens[j].Pos = pos;
                    return;
                }
            }

            var entry = new EastSecretGardenEntry
            {
                InstanceId = id,
                Root = go,
                Pos = pos,
                AllColliders = go.GetComponentsInChildren<Collider>(true),
                AllRenderers = go.GetComponentsInChildren<Renderer>(true),
                AllLights = go.GetComponentsInChildren<Light>(true),
            };

                var facadeTf = go.transform.Find("SecretGarden Facade");
                if (facadeTf != null)
                    entry.FacadeGo = facadeTf.gameObject;

                // Cache West doorway collider (on East-wing Secret Garden, local No Light S Door faces West at X ~ 50.5)
            var wDoorTf = go.transform.Find("_GAMEPLAY/_DOORS/No Light S Door/Door Code/Door Quads/DOOR COLLIDER");
            if (wDoorTf != null && Mathf.Abs(wDoorTf.position.x - (pos.x - 4.5f)) < 1.5f)
            {
                entry.WestDoorCollider = wDoorTf.GetComponent<Collider>();
                entry.WestDoorClosedPos = wDoorTf.position;
            }

            _eastSecretGardens.Add(entry);
            ExpansionCore.DebugInfo(
                $"[ExteriorVisibility] Registered East-wing Secret Garden '{rName}' at ({pos.x:F1}, {pos.y:F1}, {pos.z:F1}) " +
                $"(cols={entry.AllColliders?.Length ?? 0}, rends={entry.AllRenderers?.Length ?? 0}, westDoor={entry.WestDoorCollider != null}).");

            SyncEastGardenCarveAndRankVisuals();

            if (_outsideEastGardenWithSg)
                SuppressEastSecretGardenEntry(entry);
        }

        private void SyncEastGardenCarveAndRankVisuals()
        {
            int mask = 0;
            int n = 0;
            for (int i = 0; i < _eastSecretGardens.Count; i++)
            {
                var e = _eastSecretGardens[i];
                if (e.Root == null) continue;
                if (n < _sgZScratch.Length)
                    _sgZScratch[n++] = e.Pos.z;
                int rank = Mathf.RoundToInt((e.Pos.z - 5f) / 10f);
                if (rank >= 2 && rank <= 8)
                    mask |= (1 << rank);
            }
            _sgRankMask = mask;

            // Carve ONLY Secret Garden's Z-band while indoors (so adjacent rooms like Veranda ALWAYS see the
            // Hedge Maze at every angle/position with ZERO doorway pop!). Outside in East Garden -> full uncut maze!
            bool carved = (n > 0) && !_outsideEastGardenWithSg;
            EastGardenHedgeMazeController.SetSecretGardenCarveMode(carved, _sgZScratch, n);
            SyncEastGardenRankOverlays();
            SyncEastGroundPanelsForCurrentMode();
        }

        private void SyncEastGardenRankOverlays()
        {
            bool carved = (_eastSecretGardens.Count > 0) && !_outsideEastGardenWithSg;
            for (int i = _eastGardenRankOverlayRoots.Count - 1; i >= 0; i--)
            {
                var item = _eastGardenRankOverlayRoots[i];
                if (item.Root == null)
                {
                    _eastGardenRankOverlayRoots.RemoveAt(i);
                    continue;
                }
                bool hideForSgRank = carved && item.Rank >= 2 && item.Rank <= 8 && (_sgRankMask & (1 << item.Rank)) != 0;
                if (item.Root.activeSelf == hideForSgRank)
                    item.Root.SetActive(!hideForSgRank);
            }
        }

        private void SyncEastGroundPanelsForCurrentMode()
        {
            if (_eastGroundPanelsGo != null && !_eastGroundPanelsGo.activeSelf)
                _eastGroundPanelsGo.SetActive(true);

            bool carved = (_eastSecretGardens.Count > 0) && !_outsideEastGardenWithSg;
            for (int rank = 2; rank <= 8; rank++)
            {
                int idx = rank - 2;
                bool hideRank = carved && (_sgRankMask & (1 << rank)) != 0;
                var slot = _eastGroundPanelSlots[idx];
                if (slot != null && slot.activeSelf == hideRank)
                    slot.SetActive(!hideRank);
                var mesh = _eastGroundPanelMeshes[idx];
                if (!hideRank && mesh != null && !mesh.activeSelf)
                    mesh.SetActive(true);
            }
        }

        private void UpdateEastSecretGardenOverlap(Vector3 p)
        {
            // Prune destroyed Secret Garden entries defensively
            for (int i = _eastSecretGardens.Count - 1; i >= 0; i--)
            {
                if (_eastSecretGardens[i].Root == null)
                    _eastSecretGardens.RemoveAt(i);
            }

            if (_eastSecretGardens.Count == 0)
            {
                if (_insideEastSecretGarden)
                    SetInsideEastSecretGardenState(false);
                if (_outsideEastGardenWithSg)
                    _outsideEastGardenWithSg = false;
                if (_sgRankMask != 0)
                    SyncEastGardenCarveAndRankVisuals();
                _forceOutsideEastGardenOnce = false;
                return;
            }

            if (_forceOutsideEastGardenOnce)
            {
                _forceOutsideEastGardenOnce = false;
                if (_insideEastSecretGarden)
                    SetInsideEastSecretGardenState(false);
                SetOutsideEastGardenWithSgState(true);
                SyncEastGroundPanelsForCurrentMode();
                return;
            }

            if (_insideEastSecretGarden)
            {
                if (!IsPlayerInAnyEastSecretGarden(p, currentlyInside: true))
                {
                    SetInsideEastSecretGardenState(false);
                    if (IsPlayerInEastGardenExterior(p, currentlyOutside: false))
                        SetOutsideEastGardenWithSgState(true);
                }
                else
                {
                    // Keep ONLY Secret Garden's occupied rank GroundPanel hidden while keeping all neighboring
                    // ranks' grass floors (e.g. Rank 3 / Rank 5 Veranda) continuously intact!
                    SyncEastGroundPanelsForCurrentMode();
                }
            }
            else if (_outsideEastGardenWithSg)
            {
                if (!IsPlayerInEastGardenExterior(p, currentlyOutside: true))
                {
                    SetOutsideEastGardenWithSgState(false);
                    if (IsPlayerInAnyEastSecretGarden(p, currentlyInside: false))
                        SetInsideEastSecretGardenState(true);
                }
                else
                {
                    // Keep all 7 panels & grass floor meshes intact outside in the East Garden!
                    SyncEastGroundPanelsForCurrentMode();
                }
            }
            else
            {
                if (IsPlayerInAnyEastSecretGarden(p, currentlyInside: false))
                {
                    SetInsideEastSecretGardenState(true);
                }
                else if (IsPlayerInEastGardenExterior(p, currentlyOutside: false))
                {
                    SetOutsideEastGardenWithSgState(true);
                }
                else
                {
                    // Indoors outside Secret Garden (e.g. Veranda / Conservatory): keep all non-SG ranks'
                    // GroundPanels & grass meshes intact while Secret Garden's own rank stays cleanly hidden!
                    SyncEastGroundPanelsForCurrentMode();
                }
            }
        }

        private bool IsPlayerInAnyEastSecretGarden(Vector3 p, bool currentlyInside)
        {
            if (p.y < -2.5f || p.y > 6.5f) return false;

            bool lastRoomIsSg = false;
            bool checkedLastRoom = false;

            for (int i = 0; i < _eastSecretGardens.Count; i++)
            {
                var entry = _eastSecretGardens[i];
                if (entry.Root == null) continue;

                float dx = p.x - entry.Pos.x;
                float dz = Mathf.Abs(p.z - entry.Pos.z);

                // 1. Inside Secret Garden's Col 5 foyer tile (X ~ [49.4..60.2], |Z - sgZ| <= 4.85):
                //    Strictly bounded inside the N/S doorway jambs (doorway plane at dz = 4.62..5.0) so stepping
                //    across the threshold into an adjacent East-wing room (e.g. Rank 3/5 Veranda) immediately
                //    restores the Hedge Maze BEFORE looking out Veranda's East window!
                if (dx >= -5.6f && dx <= 5.2f && dz <= 4.85f)
                    return true;

                // 2. Already inside Secret Garden -> wider extrusion envelope STRICTLY east of the Manor wall
                //    (dx > 5.0, X > 60.0) out to Rotating Niche & the breakable brick-wall cubby (dz = 6.4).
                //    Never extends into X <= 60.0 where adjacent Rank +/- 1 rooms (e.g. Veranda) sit!
                if (currentlyInside && dx > 5.0f && dx <= 22.0f && dz <= 7.8f)
                    return true;

                // 3. Standing in Col 4 directly facing an OPEN West doorway into Secret Garden
                if (dx >= -10.5f && dx < -5.6f && dz <= 2.4f && IsSecretGardenWestDoorOpen(entry))
                    return true;

                // 4. Direct teleport into Secret Garden's extrusion (strictly dx > 5.0) while LastRoom is Secret Garden
                if (!currentlyInside && dx > 5.0f && dx <= 22.0f && dz <= 7.8f)
                {
                    if (!checkedLastRoom)
                    {
                        checkedLastRoom = true;
                        string lr = ExpansionSceneCache.GetCurrentRoomName();
                        lastRoomIsSg = !string.IsNullOrEmpty(lr) &&
                                       lr.IndexOf("Secret Garden", StringComparison.OrdinalIgnoreCase) >= 0;
                    }
                    if (lastRoomIsSg) return true;
                }
            }
            return false;
        }

        private static bool IsSecretGardenWestDoorOpen(EastSecretGardenEntry entry)
        {
            var col = entry.WestDoorCollider;
            if (col == null) return true;
            if (!col.enabled || !col.gameObject.activeInHierarchy) return true;
            // If the door panel swung open via animation/PlayMaker rotation, its collider world position shifts away
            return (col.transform.position - entry.WestDoorClosedPos).sqrMagnitude > 0.12f;
        }

        private static bool IsPlayerInEastGardenExterior(Vector3 p, bool currentlyOutside)
        {
            float minX = currentlyOutside ? 59.5f : 59.8f;
            float minZ = currentlyOutside ? 1.0f : 2.0f;
            float maxZ = currentlyOutside ? 108.0f : 106.0f;
            return p.y > -3.5f && p.y < 6.0f &&
                   p.x >= minX && p.x <= 80.0f &&
                   p.z >= minZ && p.z <= maxZ;
        }

        private void SetInsideEastSecretGardenState(bool inside)
        {
            if (_insideEastSecretGarden == inside) return;
            _insideEastSecretGarden = inside;

            // Expand House Collider & House Collider except for Entrance Hall back to vanilla X <= 76.0 while inside
            // an East-wing Secret Garden so advancing past X=59.7 toward the back wall never exits House Collider and
            // never pops ONLY_FROM_HOUSE/ROAD/GATE, HIDE_FROM_HOUSE, or Cyprus background trees!
            SetHouseTriggersExpandedForSecretGarden(inside);

            // Toggle collider-only / ambiance overlay roots (MazeHedgeColliders, EastGardenSafetyColliders, Ambiance)
            // Visual hedges & wildflowers stay continuously visible via Z-band carving (ZERO doorway pop!).
            for (int i = _eastGardenOverlayRoots.Count - 1; i >= 0; i--)
            {
                var go = _eastGardenOverlayRoots[i];
                if (go == null)
                {
                    _eastGardenOverlayRoots.RemoveAt(i);
                    continue;
                }
                if (go.activeSelf == inside)
                    go.SetActive(!inside);
            }

            SyncEastGroundPanelsForCurrentMode();

            if (!inside)
            {
                // Ensure Secret Garden's local exterior facade copy is deactivated on exit (covers fast-travel/warp
                // exits that bypass vanilla's `Facade Trigger exit` collider and would otherwise leave faint outlines
                // visible through neighboring East-wing windows like Veranda).
                for (int i = 0; i < _eastSecretGardens.Count; i++)
                {
                    var fg = _eastSecretGardens[i].FacadeGo;
                    if (fg != null && fg.activeSelf)
                        fg.SetActive(false);
                }
            }

            ExpansionCore.DebugInfo($"[ExteriorVisibility] East-wing Secret Garden interior mode -> {(inside ? "ENTERED (East Garden colliders hidden; Z-band carved)" : "EXITED (East Garden colliders restored)")}.");
        }

        private void SetOutsideEastGardenWithSgState(bool outside)
        {
            if (_outsideEastGardenWithSg == outside) return;
            _outsideEastGardenWithSg = outside;

            // Outside in East Garden -> restore full uncut Hedge Maze, all 7 GroundPanels & rank props;
            // returning indoors -> re-engage Z-band carve-out so both Veranda & Secret Garden stay spotless!
            SyncEastGardenCarveAndRankVisuals();

            for (int i = 0; i < _eastSecretGardens.Count; i++)
            {
                var entry = _eastSecretGardens[i];
                if (entry.Root == null) continue;
                if (outside)
                    SuppressEastSecretGardenEntry(entry);
                else
                    RestoreEastSecretGardenEntry(entry);
            }

            ExpansionCore.DebugInfo($"[ExteriorVisibility] East Garden exterior mode (with East Secret Garden) -> {(outside ? "ENTERED (full maze restored; Secret Garden suppressed)" : "EXITED (Secret Garden restored; Z-band carved)")}.");
        }

        private static void SuppressEastSecretGardenEntry(EastSecretGardenEntry entry)
        {
            if (entry.Suppressed || entry.Root == null) return;
            entry.Suppressed = true;
            entry.SuppressedColliders.Clear();
            entry.SuppressedRenderers.Clear();
            entry.SuppressedLights.Clear();

            // Disable only currently-enabled Colliders/Renderers/Lights (never SetActive(false)!) so PlayMakerFSMs
            // never fire OnDisable/OnEnable resets and runtime puzzle state (smashed brick wall, levers, dug dirt) is 100% preserved!
            if (entry.AllColliders != null)
            {
                for (int i = 0; i < entry.AllColliders.Length; i++)
                {
                    var c = entry.AllColliders[i];
                    if (c != null && c.enabled)
                    {
                        c.enabled = false;
                        entry.SuppressedColliders.Add(c);
                    }
                }
            }
            if (entry.AllRenderers != null)
            {
                for (int i = 0; i < entry.AllRenderers.Length; i++)
                {
                    var r = entry.AllRenderers[i];
                    if (r != null && r.enabled)
                    {
                        r.enabled = false;
                        entry.SuppressedRenderers.Add(r);
                    }
                }
            }
            if (entry.AllLights != null)
            {
                for (int i = 0; i < entry.AllLights.Length; i++)
                {
                    var l = entry.AllLights[i];
                    if (l != null && l.enabled)
                    {
                        l.enabled = false;
                        entry.SuppressedLights.Add(l);
                    }
                }
            }
        }

        private static void RestoreEastSecretGardenEntry(EastSecretGardenEntry entry)
        {
            if (!entry.Suppressed) return;
            entry.Suppressed = false;

            for (int i = 0; i < entry.SuppressedColliders.Count; i++)
            {
                var c = entry.SuppressedColliders[i];
                if (c != null) c.enabled = true;
            }
            for (int i = 0; i < entry.SuppressedRenderers.Count; i++)
            {
                var r = entry.SuppressedRenderers[i];
                if (r != null) r.enabled = true;
            }
            for (int i = 0; i < entry.SuppressedLights.Count; i++)
            {
                var l = entry.SuppressedLights[i];
                if (l != null) l.enabled = true;
            }

            entry.SuppressedColliders.Clear();
            entry.SuppressedRenderers.Clear();
            entry.SuppressedLights.Clear();
        }

        // --------------------------------------------------------------------
        // Per-Frame O(1) East Garden, ONLY FROM * & Manor Facade Visibility
        // --------------------------------------------------------------------
        // Ranks 1..9, Columns A..E occupy X[10..60], Z[10..100] (Room 46 at Z[100..110] is intentionally outside).
        // Calibrated House Collider spans X[15.8..59.7], Z[10.4..99.7]; ESideFacade colliders start at X >= 59.8.
        private static bool IsInsideManorInterior(Vector3 p)
        {
            return p.y > -3.5f && p.x >= 9.8f && p.x <= 59.75f && p.z >= 9.8f && p.z <= 99.75f;
        }

        private static bool IsInsideRoom46Interior(Vector3 p)
        {
            return p.y > -1.5f && p.y < 5.5f && p.x >= 30.2f && p.x <= 39.8f && p.z >= 99.75f && p.z <= 109.55f;
        }

        private static void SyncGridManagerToExteriorIfStuck()
        {
            var gm = GridManager.Instance;
            if (gm == null || gm.CurrentState != GridState.NORMAL) return;
            if (!gm.IsPlayerOutside || gm.IsPlayerActuallyOutside) return;

            try
            {
                var entranceRoom = gm.GetRoom(2, 0);
                if (entranceRoom != null)
                {
                    gm._lastRoomCoordinate = new Vector2Int(2, 0);
                    gm.LastRoom = entranceRoom;
                    gm._wasPlayerOutside = false;
                }
                gm.EnableAllExterior(true);
                CollisionTrigger.EnvironmentChangeAction?.Invoke(false);
                ExpansionCore.DebugInfo("[ExteriorVisibility] Synced GridManager from indoor-exit wait state to canonical outdoor state (IsPlayerActuallyOutside).");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[ExteriorVisibility] SyncGridManagerToExteriorIfStuck note: {ex.Message}");
            }
        }

        private static void ForceSectorCullerOn(Culler culler, ref bool forcedFlag)
        {
            if (culler == null) return;
            if (culler.CullingType != CullingState.Forced_on || !culler._last_enabled)
            {
                culler.CullingType = CullingState.Forced_on;
                try { culler.TurnOn(); } catch { }
                forcedFlag = true;
            }
        }

        private static void ReleaseForcedSectorCuller(Culler culler, ref bool forcedFlag)
        {
            if (!forcedFlag) return;
            forcedFlag = false;
            if (culler == null) return;
            if (culler.CullingType == CullingState.Forced_on)
            {
                culler.CullingType = CullingState.Auto;
                try { culler.AutoBehaviour(); } catch { }
            }
        }

        private void UpdateEastAndFacadeVisibility(Vector3 p)
        {
            if (BluePrinceFramework.World.MountHollyManorZone.Instance.IsIsolated)
                return;

            bool inManorInterior = IsInsideManorInterior(p) || _insideEastSecretGarden;
            bool insideRoom46 = IsInsideRoom46Interior(p);
            bool inOrindian = _playerInOrindianRuins;

            // 1. ONLY FROM ROAD (hidden inside gardens; fake East Garden proxy tris are stripped by EastGardenPergolaController)
            //    & ONLY FROM GATE (vanilla proxy for East Garden trees when ONLY FROM HOUSE is OFF — keep hidden across
            //    the ENTIRE Front Grounds region where ONLY FROM HOUSE is forced ON so its 6 back-of-East-Garden proxy
            //    trees `TREE UI 56..61` never double-draw and then pop out at X=48 / Z=-18 when approaching the thorny arch!)
            //    CRITICAL: Exclude `inOrindian` from ALL East Garden / Front Grounds / Surface Exterior Recovery envelopes!
            //    Vanilla `Cull - For Court Access/OFF Box` (Z=39.85, just past the Grotto Techno Door) sets `DRIVE SECTOR`,
            //    `_NORTH EAST SECTOR`, and `WEST SECTOR` to `Forced_off` and disables `GRASS EDGE`. Orindian Ruins' fissure
            //    and dais extend into X[62.7..86.0], Z[58..107] — letting `inGardens` or `inSurfaceExteriorEnvelope` match
            //    there forces `DRIVE SECTOR` ON (popping its green hillside & `Road Rocks` directly across the fissure and
            //    re-enabling `ONLY FROM GATE`'s floating tree cutouts behind the Throne Room dais).
            bool inEastGroundsOrCampsite = (p.y <= 0.5f) && (
                (p.x >= 84.0f && p.z >= -45.0f && p.z <= 55.0f) ||
                (p.x >= 78.5f && p.z >= -45.0f && p.z <= 16.0f));
            bool inGardens = !inManorInterior && !inOrindian && (p.y > -3.5f) && (p.z >= 18.0f && p.z <= 125.0f && p.x >= 5.0f && p.x <= 86.0f);
            var terrainRoot = ExpansionSceneCache.GetTerrainRoot();
            bool terrainActive = terrainRoot != null && terrainRoot.activeSelf;

            // Extend South Front Grounds Y cutoff to -12.5f ONLY while vanilla keeps /TERRAIN active (Grounds Cliff
            // Elevator stairs/landing at Y=-3.5..-8.0) so ONLY FROM HOUSE / ONLY FROM GATE never toggle mid-staircase,
            // while never churning /TERRAIN children once vanilla's underground entrance cull boxes disable /TERRAIN.
            bool inSurfaceFrontGrounds = p.y > -3.5f && p.x >= -15.0f && p.x <= 78.5f && p.z >= -55.0f && p.z < 9.8f;
            bool inSubsurfaceCliffStairs = terrainActive && p.y > -12.5f && p.y <= -3.5f && p.x >= -15.0f && p.x <= 78.5f && p.z >= -55.0f && p.z < 9.8f;
            bool nearFrontGroundsOrGarden = !inManorInterior && !inOrindian && !inEastGroundsOrCampsite && (
                inSurfaceFrontGrounds ||
                inSubsurfaceCliffStairs ||
                (p.y > -4.5f && p.x >= 59.8f && p.x <= 78.5f && p.z >= -18.0f && p.z <= 112.0f) ||
                (p.y > -4.5f && p.x >= 8.0f && p.x <= 78.5f && p.z >= 99.8f && p.z <= 122.0f));
            bool inEastApproachOrGardens = inGardens || nearFrontGroundsOrGarden;

            // 1b. Surface Exterior Recovery (Belvedere -> East Garden -> Front Driveway):
            //     Walking out of the Manor via Room 46 or a Rank 9 Tunnel into the Belvedere and then into the East Garden
            //     bypasses Entrance Hall's `Exiting House Box` / `Cull - Entrance/ON Box`, leaves `46 Cull - terrain`'s
            //     `Out 2` setting `/TERRAIN` Culler to `Auto` (instead of day-start `Forced_on`), and leaves `DRIVE SECTOR`'s
            //     edge-triggered `EnvironmentPart` (which streams `GroundPanel 2c..8c Mesh` — the East Garden floor!) and
            //     `DRIVE SECTOR` / `SOUTH SECTOR` / `EAST SECTOR` `ExternalObjects` unloaded/culled, alongside disabled
            //     `mansion Entrance` / `NonEntrance` / `_CLIFF TO CULL` / `HIDE FROM HOUSE`.
            //     Strictly gated to `p.y > -3.5f && !inManorInterior && !insideRoom46 && !inOrindian` so South Basement (`Y <= -3.5`),
            //     Manor interior, Room 46 (`46 Cull - terrain`), and Blackbridge Grotto / Orindian Ruins are never disturbed.
            bool inSurfaceExteriorEnvelope = !inManorInterior && !insideRoom46 && !inOrindian && !inEastGroundsOrCampsite && (p.y > -3.5f) && (
                inGardens ||
                inSurfaceFrontGrounds ||
                (p.x >= 59.8f && p.x <= 78.5f && p.z >= -18.0f && p.z <= 112.0f) ||
                (p.x >= 8.0f && p.x <= 78.5f && p.z >= 99.8f && p.z <= 122.0f));

            // 0. Ensure /THE MANSION root is active anywhere inside the Manor interior or on the surface grounds
            //    outside Blackbridge Grotto / Overlook (repairs Cull - Grotto/ON Box if bypassed via flight/warp).
            if (!_playerInOrindianRuins && (inManorInterior || inSurfaceExteriorEnvelope))
            {
                if (_mansionRootGo == null)
                    _mansionRootGo = BluePrinceFramework.Scene.GameSceneCache.GetMansionRoot();
                if (_mansionRootGo != null && !_mansionRootGo.activeSelf)
                    _mansionRootGo.SetActive(true);
            }

            if (inSurfaceExteriorEnvelope)
            {
                // If the player exited the Manor through Room 46 / Belvedere / Rank 9 Tunnel instead of
                // Entrance Hall's front steps, GridManager remains stuck in IsWaitingForNextRoom=true /
                // IsPlayerActuallyOutside=false (with _lastRoomCoordinate=(2,8) Antechamber or Rank 9),
                // leaving ALL 5 ExternalObjects sectors (DRIVE/SOUTH/EAST/WEST/_NORTH EAST) culled off
                // and _onlyForOutside Addressables CollisionTriggers disarmed even after reaching East Garden
                // or walking out onto Front Driveway / West Path!
                // Re-anchoring _lastRoomCoordinate to Entrance Hall (2,0) with _wasPlayerOutside=false lets
                // GridManager's own StateTick() execute its canonical outside transition cleanly once.
                SyncGridManagerToExteriorIfStuck();

                if (terrainRoot != null && !terrainRoot.activeSelf)
                    terrainRoot.SetActive(true);
                if (_terrainCuller != null && (_terrainCuller.CullingType != CullingState.Forced_on || !_terrainCuller._last_enabled))
                {
                    _terrainCuller.CullingType = CullingState.Forced_on;
                    try { _terrainCuller.TurnOn(); } catch { }
                }

                if (_grassEdgeGo != null && !_grassEdgeGo.activeSelf)
                    _grassEdgeGo.SetActive(true);

                if (_driveSectorGo != null && !_driveSectorGo.activeSelf)
                    _driveSectorGo.SetActive(true);
                ForceSectorCullerOn(_driveSectorExt, ref _forcedDriveSectorExt);

                // Pre-stream DRIVE SECTOR Addressables meshes (GroundPanel 2c..8c East Garden floor, Stone Arbor, SIDE GRASS)
                // whenever unloaded by GridManager's edge logic (e.g. arriving via Room 46 / Belvedere from North edge)
                bool needsDriveStream = _driveSectorEnvPart != null &&
                    (!_driveSectorEnvPart.IsSet ||
                     (_eastGroundPanelProbeMf != null && _eastGroundPanelProbeMf.sharedMesh == null));
                if (needsDriveStream && Time.unscaledTime >= _nextDriveSectorStreamRetry)
                {
                    _nextDriveSectorStreamRetry = Time.unscaledTime + 2.0f;
                    try { AddressablesManager.Instance?.SetEnvironmentMeshes(_driveSectorEnvPart); }
                    catch { }
                }

                if (_southSectorGo != null && !_southSectorGo.activeSelf)
                    _southSectorGo.SetActive(true);
                ForceSectorCullerOn(_southSectorExt, ref _forcedSouthSectorExt);

                if (_eastSectorGo != null && !_eastSectorGo.activeSelf)
                    _eastSectorGo.SetActive(true);
                ForceSectorCullerOn(_eastSectorExt, ref _forcedEastSectorExt);

                // Ensure full exterior Manor house shell & front Entrance wing are active (repairs `Cull - Entrance/OFF Box`,
                // `Cull - Grotto/ON Box`, and bypassed `House Collider` / `Cull - Cliff Area` triggers)
                if (_mansionRootGo != null && !_mansionRootGo.activeSelf)
                    _mansionRootGo.SetActive(true);
                if (_mansionStaticGo != null && !_mansionStaticGo.activeSelf)
                    _mansionStaticGo.SetActive(true);
                if (_nonEntranceGo != null && !_nonEntranceGo.activeSelf)
                    _nonEntranceGo.SetActive(true);
                if (_mansionLeftGo != null && !_mansionLeftGo.activeSelf)
                    _mansionLeftGo.SetActive(true);
                if (_mansionRightGo != null && !_mansionRightGo.activeSelf)
                    _mansionRightGo.SetActive(true);
                if (_mansionEntranceGo != null && !_mansionEntranceGo.activeSelf)
                    _mansionEntranceGo.SetActive(true);
                if (_hideFromHouseGo != null && !_hideFromHouseGo.activeSelf)
                    _hideFromHouseGo.SetActive(true);
                if (_cliffToCullGo != null && !_cliffToCullGo.activeSelf)
                    _cliffToCullGo.SetActive(true);
                if (_hideFromCampAndStreamGo != null && !_hideFromCampAndStreamGo.activeSelf)
                    _hideFromCampAndStreamGo.SetActive(true);
                if (_cullableFromWestPathGo != null && !_cullableFromWestPathGo.activeSelf)
                    _cullableFromWestPathGo.SetActive(true);
                if (_cullableFromCliffBridgeGo != null && !_cullableFromCliffBridgeGo.activeSelf)
                    _cullableFromCliffBridgeGo.SetActive(true);

                // Keep East Garden GroundPanels 2c..8c active even when no East-wing Secret Garden is drafted
                SyncEastGroundPanelsForCurrentMode();
            }
            else if (_forcedDriveSectorExt || _forcedSouthSectorExt || _forcedEastSectorExt)
            {
                ReleaseForcedSectorCuller(_driveSectorExt, ref _forcedDriveSectorExt);
                ReleaseForcedSectorCuller(_southSectorExt, ref _forcedSouthSectorExt);
                ReleaseForcedSectorCuller(_eastSectorExt, ref _forcedEastSectorExt);
            }

            if (_onlyFromRoadGo != null)
            {
                if (inGardens)
                {
                    if (_onlyFromRoadGo.activeSelf)
                    {
                        _onlyFromRoadGo.SetActive(false);
                        _hidOnlyFromRoad = true;
                    }
                }
                else if (_hidOnlyFromRoad && p.z < 4.0f)
                {
                    _hidOnlyFromRoad = false;
                    if (!inOrindian && p.y > -4.5f && !_onlyFromRoadGo.activeSelf)
                        _onlyFromRoadGo.SetActive(true);
                }
            }

            if (_onlyFromGateGo != null)
            {
                if (inEastApproachOrGardens)
                {
                    if (_onlyFromGateGo.activeSelf)
                    {
                        _onlyFromGateGo.SetActive(false);
                        _hidOnlyFromGate = true;
                    }
                }
                else if (_hidOnlyFromGate)
                {
                    _hidOnlyFromGate = false;
                    if (!inManorInterior && !inOrindian && p.y > -4.5f && !_onlyFromGateGo.activeSelf)
                        _onlyFromGateGo.SetActive(true);
                }
            }

            // 2. Manor East exterior facade (/THE MANSION/_STATIC - mansion/ESideFacade) active strictly outside
            //    the Manor interior: South Front Driveway approach (Z < 9.8), Pergola, East Garden & East-North Cove.
            //    All 9 ESideFacade rank meshes extend into X[38.96..61.79], so ESideFacade must NEVER activate indoors!
            bool inEastApproachOrCove = !inManorInterior && !inOrindian && (p.y > -3.5f) && (
                (p.x >= 48.0f && p.x <= 77.2f && p.z >= -18.0f && p.z < 9.8f) ||
                (p.x >= 59.8f && p.x <= 77.2f && p.z >= -18.0f && p.z <= 112.0f));
            if (_eSideFacadeGo != null)
            {
                if (inEastApproachOrCove)
                {
                    if (!_eSideFacadeGo.activeSelf)
                    {
                        _eSideFacadeGo.SetActive(true);
                        _forcedESideFacade = true;
                    }
                    // Vanilla /THE MANSION/FACADE ENGINE (Facade 5) disables ESideFacade/{rank}/Rank{rank}
                    // alongside GroundPanel {rank}c whenever Secret Garden is drafted on East Wing Ranks 2..8.
                    // Because East Garden suppresses Secret Garden's visuals outside, keep all Rank 1..9
                    // exterior facade slots & Rank 1..8 meshes active while outside so the Manor East wall never has a skybox hole!
                    for (int i = 0; i < _eastFacadeRankSlots.Length; i++)
                    {
                        var slotGo = _eastFacadeRankSlots[i];
                        if (slotGo != null && !slotGo.activeSelf)
                            slotGo.SetActive(true);
                    }
                    for (int i = 0; i < _eastFacadeRankMeshes.Length; i++)
                    {
                        var rankGo = _eastFacadeRankMeshes[i];
                        if (rankGo != null && !rankGo.activeSelf)
                            rankGo.SetActive(true);
                    }
                }
                else if (_forcedESideFacade || inManorInterior)
                {
                    bool inBelvedere = (p.y > -2.0f && p.x >= 8.5f && p.x <= 59.8f && p.z >= 99.6f && p.z <= 122.5f);
                    if ((inManorInterior || inBelvedere) && _eSideFacadeGo.activeSelf)
                        _eSideFacadeGo.SetActive(false);
                    if (_forcedESideFacade)
                        _forcedESideFacade = false;
                }
            }

            // 3. Hide backface-culled East Rank 9 facade shell (House09) strictly while inside Belvedere;
            //    always ensure it is active in East Approach / Cove / East Garden so walking out of Belvedere
            //    never leaves Rank 9 of the East facade missing even if it was inactive on entry!
            if (_eastFacadeRank9Go != null)
            {
                bool insideBelvedere = p.y > -2.0f && p.x >= 8.5f && p.x <= 59.8f && p.z >= 99.6f && p.z <= 122.5f;
                if (insideBelvedere)
                {
                    if (!_hidEastFacadeRank9)
                    {
                        _eastFacadeRank9WasActive = _eastFacadeRank9Go.activeSelf;
                        _hidEastFacadeRank9 = true;
                    }
                    if (_eastFacadeRank9Go.activeSelf)
                        _eastFacadeRank9Go.SetActive(false);
                }
                else if (inEastApproachOrCove)
                {
                    if (!_eastFacadeRank9Go.activeSelf)
                        _eastFacadeRank9Go.SetActive(true);
                    _hidEastFacadeRank9 = false;
                }
                else if (_hidEastFacadeRank9)
                {
                    _eastFacadeRank9Go.SetActive(_eastFacadeRank9WasActive);
                    _hidEastFacadeRank9 = false;
                }
            }

            // 4. ONLY FROM HOUSE (real East Garden GroundPanel 2c..8c, Stone Arbor, Man Statue B, Small boat)
            //    Keep its duplicate/extended Manor-window white stone balustrades (DRIVE BRIDGE & DRIVE BRIDGE (1),
            //    X[67.7..84.7]) hidden whenever outdoors — the real /TERRAIN/SOUTH SECTOR/_CLIFF AREA/DRIVE BRIDGE
            //    is already active outside, and DRIVE BRIDGE (1) otherwise floats over Private Drive's boulders and pops!
            if (_ofhDriveBridgeGo != null && _ofhDriveBridgeGo.activeSelf != inManorInterior)
                _ofhDriveBridgeGo.SetActive(inManorInterior);
            if (_ofhDriveBridge1Go != null && _ofhDriveBridge1Go.activeSelf != inManorInterior)
                _ofhDriveBridge1Go.SetActive(inManorInterior);

            if (_onlyFromHouseGo == null) return;

            if (inEastGroundsOrCampsite || inOrindian)
            {
                if (_onlyFromHouseGo.activeSelf)
                    _onlyFromHouseGo.SetActive(false);
                _forcedOnlyFromHouse = false;
                return;
            }

            // Keep ONLY FROM HOUSE active across the entire Front Grounds (X[-15..78.5], Z[-55..9.8]) so
            // East Garden's background trees east of the Pergola (TREE UI 63/64/68/69/70, GroundPanel 2c TREE C)
            // are already visible from Entrance Hall / Fountain and never pop in while walking east toward the vines!
            if (nearFrontGroundsOrGarden)
            {
                if (!_onlyFromHouseGo.activeSelf)
                    _onlyFromHouseGo.SetActive(true);
                _forcedOnlyFromHouse = true;
            }
            else if (_forcedOnlyFromHouse)
            {
                if (!inManorInterior && _onlyFromHouseGo.activeSelf)
                    _onlyFromHouseGo.SetActive(false);
                _forcedOnlyFromHouse = false;
            }
        }

        // --------------------------------------------------------------------
        // Per-Frame O(1) Cliff Vista, Orindian Ruins & Occluded Side-Sector Culling
        // --------------------------------------------------------------------
        private void UpdatePlayerInOrindianRuinsState(Vector3 p)
        {
            if (BluePrinceFramework.World.MountHollyManorZone.Instance.IsIsolated)
                return;

            // Distinguish Blackbridge Grotto / Orindian Ruins Overlook visitors (X >= 74, or elevated Overlook dais
            // X[62.5..74.0], Y >= 2.20, Z >= 75) from East Garden / Belvedere explorers (X < 74, ground Y < 2.20)
            // so standing on the western edge of the elevated Overlook floor (Y ~ 2.69..3.6) never flips
            // _playerInOrindianRuins off, while warping back to East Garden/Belvedere flips it off immediately.
            // Between Z[14.5..48] (Blackbridge Grotto hall & tunnel), sync _playerInOrindianRuins directly with vanilla's
            // `Cull - Court Cliff (once revealed)` ON/OFF boxes (Z[14.7..16.0] / Z[13.0..14.0]) via _courtCliffGo.activeSelf so
            // walking back toward Grotto never prematurely strips _COURT CLIFF and leaves the tunnel leading into void!
            bool courtCliffActive = _courtCliffGo != null && _courtCliffGo.activeSelf;
            if (!_insideEastSecretGarden && p.y > -9.5f && p.z >= 14.5f && p.z <= 115.0f)
            {
                if (p.x >= 74.0f && (p.z >= 48.0f || courtCliffActive))
                    _playerInOrindianRuins = true;
                else if (p.x >= 74.0f && !courtCliffActive)
                    _playerInOrindianRuins = false;
                else if (p.x >= 62.5f && p.y >= 2.20f && p.z >= 75.0f && courtCliffActive)
                    _playerInOrindianRuins = true;
                else if (p.x < 62.5f || (p.x < 74.0f && p.y < 2.20f))
                    _playerInOrindianRuins = false;
            }
            else
            {
                _playerInOrindianRuins = false;
            }
        }

        private void UpdateCliffsideAndSectorVisibility(Vector3 p)
        {
            if (BluePrinceFramework.World.MountHollyManorZone.Instance.IsIsolated)
                return;

            // Sightline-Before-Threshold bounds: active from South Front Driveway approach (Z < 9.8),
            // Pergola & East Garden (X >= 59.8), Belvedere & Room 46 (Z >= 99.8), Antechamber north door,
            // AND East/North-wing Manor rooms (Columns D-E X >= 40 or Ranks 8-9 Z >= 80, e.g. Veranda/Terrace/
            // Conservatory/Rank 9 windows) looking out over East Garden's North Lawn & NE Cliff.
            // All ACTUAL RUINS (X >= 65.72) and CotR_OverlookUnifiedCavern (X >= 60.36) geometry sits strictly
            // outside the Manor interior (X <= 60.0), and wantsSideSectorsHidden stays false indoors.
            // Keep COURT_CLIFF / ACTUAL_RUINS / CliffPlinth active across Ranks 2-7 East-wing Secret Gardens too
            // (they sit at Z >= 85, far north of Ranks 2-7!) so the distant cliff above the hedge in neighboring
            // Veranda windows never pops across the Secret Garden doorway; suppress only when inside a Rank 8 Secret Garden.
            bool suppressCliffForRank8Sg = _insideEastSecretGarden && (_sgRankMask & (1 << 8)) != 0;
            bool inManorInterior = IsInsideManorInterior(p) || _insideEastSecretGarden;
            bool inAntechamberNorthDoor = p.y > -3.5f && p.z >= 96.0f && p.z <= 100.0f && p.x >= 30.0f && p.x <= 40.0f;
            bool inManorEastOrNorthView = inManorInterior && !suppressCliffForRank8Sg && (p.x >= 40.0f || p.z >= 80.0f);
            var terrainRoot = ExpansionSceneCache.GetTerrainRoot();
            bool terrainActive = terrainRoot != null && terrainRoot.activeSelf;

            // Extend South Front Grounds Y cutoff to -10.0f ONLY while vanilla already keeps /TERRAIN active
            // (Grounds Cliff Elevator stairs/landing at Y=-3.5..-8.0, Z[-36..-21]) so _COURT CLIFF never toggles
            // on the exact Y=-3.5 step where vanilla's Trigger Reservoir / Trigger Basement fire.
            // Once vanilla's underground entrance cull boxes (`OFF box clif to basement`, Fountain `OFF Box (2)`,
            // or Foundation `EXITING THE HOUSE from below`) deactivate /TERRAIN, never force /TERRAIN back ON below
            // Y=-3.5 — South Basement (X[19..67], Y[-13.7..-2.9], Z[-20.7..9.8]) directly overlaps this X/Z envelope!
            bool wantsSurfaceCliffVista = p.y > -3.5f && (
                (p.z >= 99.8f && p.x >= 6.0f && p.x <= 72.5f) ||
                inAntechamberNorthDoor ||
                inManorEastOrNorthView ||
                (!inManorInterior && p.z >= -18.0f && p.z <= 112.0f && p.x >= 59.8f && p.x <= 76.0f) ||
                (!inManorInterior && p.z >= -48.0f && p.z < 9.8f && p.x >= 10.0f && p.x <= 76.0f));
            bool wantsSubsurfaceCliffStairsVista = terrainActive && !inManorInterior &&
                p.y > -10.0f && p.y <= -3.5f && p.z >= -48.0f && p.z < 9.8f && p.x >= 10.0f && p.x <= 76.0f;
            bool wantsCliffVista = !_playerInOrindianRuins && !suppressCliffForRank8Sg &&
                (wantsSurfaceCliffVista || wantsSubsurfaceCliffStairsVista);

            // Occluded-Only Side-Sector Culling: keep WEST SECTOR & _NORTH EAST SECTOR active on open South Front Driveway
            // and inside Manor rooms (never hide west/north-east sectors when a player may look through other windows)
            bool wantsSideSectorsHidden = wantsCliffVista && (
                p.z >= 99.8f ||
                inAntechamberNorthDoor ||
                (p.x >= 59.8f && p.z >= 5.0f));

            // Keep Alternate Views strictly OFF on the South Front Driveway / Private Drive (Z < 10.0) and in
            // Ranks 1-7 East-wing Manor rooms looking SE toward Campsite/Orchard: vanilla's `orindian view`
            // bakes a 10,858-vert proxy ridge over Campsite/Orchard (X[95..205], Z[-51..30]).
            // Activate Alternate Views once enclosed inside the Pergola/East Garden (Z >= 10.0), Belvedere,
            // Antechamber north door, or Rank 8-9 Manor rooms looking NE/N toward the North Gorge.
            bool wantsAltViews = wantsCliffVista && (
                inAntechamberNorthDoor ||
                (!inManorInterior && p.z >= 10.0f) ||
                (inManorInterior && p.z >= 80.0f));

            if (wantsCliffVista)
            {
                RestoreOrindianSuppressedDriveSector();
                _forcingCliffVista = true;

                if (wantsSurfaceCliffVista && (!inManorInterior || inAntechamberNorthDoor) && terrainRoot != null && !terrainRoot.activeSelf)
                    terrainRoot.SetActive(true);

                if (_courtCliffGo != null && !_courtCliffGo.activeSelf)
                    _courtCliffGo.SetActive(true);
                if (_orindianRuinsGo != null && !_orindianRuinsGo.activeSelf)
                    _orindianRuinsGo.SetActive(true);
                if (_orindianAltViewsGo != null && _orindianAltViewsGo.activeSelf != wantsAltViews)
                    _orindianAltViewsGo.SetActive(wantsAltViews);
                if (_orindianActualRuinsGo != null && !_orindianActualRuinsGo.activeSelf)
                    _orindianActualRuinsGo.SetActive(true);
                if (_orindianRuinsRocksGo != null && _orindianRuinsRocksGo.activeSelf)
                    _orindianRuinsRocksGo.SetActive(false);
                // Keep vanilla ORINDIAN RUINS/COLLIDER disabled while standing on the lower East/Belvedere floor
                // (Y < 1.35, X < 72.5): its one-sided Overlook rim wall drops to Y=1.64..1.76m over the NE East Garden
                // corner and can one-way trap a 2.0m-tall CharacterController walking underneath it!
                // Re-enables immediately (O(1) per-frame) whenever elevated or approaching the Overlook.
                bool suppressOverlookColliderOnGardenFloor = (p.y < 1.35f && p.x < 72.5f);
                if (_orindianRuinsColGo != null && _orindianRuinsColGo.activeSelf == suppressOverlookColliderOnGardenFloor)
                    _orindianRuinsColGo.SetActive(!suppressOverlookColliderOnGardenFloor);
                if (_orindianCliffPlinthGo != null && !_orindianCliffPlinthGo.activeSelf)
                    _orindianCliffPlinthGo.SetActive(true);
                if (_overlookVanillaCavernGo != null && _overlookVanillaCavernGo.activeSelf)
                    _overlookVanillaCavernGo.SetActive(false);
                if (_groundPanel8cTreeGo != null && _groundPanel8cTreeGo.activeSelf)
                    _groundPanel8cTreeGo.SetActive(false);
                if (_groundPanel8cDeadTreeGo != null && _groundPanel8cDeadTreeGo.activeSelf)
                    _groundPanel8cDeadTreeGo.SetActive(false);

                // Throttled Addressables pre-stream retry until ACTUAL RUINS mesh is bound
                bool needsStream = (_orindianActualRuinsMf == null || _orindianActualRuinsMf.sharedMesh == null);
                if (needsStream && Time.unscaledTime >= _nextCourtCliffStreamRetry && _courtCliffEnvPart != null)
                {
                    _nextCourtCliffStreamRetry = Time.unscaledTime + 2.0f;
                    try { AddressablesManager.Instance?.SetEnvironmentMeshes(_courtCliffEnvPart); }
                    catch { }
                }

                if (wantsSideSectorsHidden)
                    HideSideSectors();
                else
                    RestoreSideSectors();

                for (int i = 0; i < _floatingNeTrees.Count; i++)
                {
                    var t = _floatingNeTrees[i];
                    if (t != null && t.activeSelf)
                        t.SetActive(false);
                }
            }
            else if (_playerInOrindianRuins)
            {
                if (_orindianActualRuinsGo != null && !_orindianActualRuinsGo.activeSelf)
                    _orindianActualRuinsGo.SetActive(true);
                if (_orindianRuinsRocksGo != null && _orindianRuinsRocksGo.activeSelf)
                    _orindianRuinsRocksGo.SetActive(false);
                if (_orindianRuinsColGo != null && !_orindianRuinsColGo.activeSelf)
                    _orindianRuinsColGo.SetActive(true);
                if (_orindianAltViewsGo != null && !_orindianAltViewsGo.activeSelf)
                    _orindianAltViewsGo.SetActive(true);
                if (_orindianCliffPlinthGo != null && !_orindianCliffPlinthGo.activeSelf)
                    _orindianCliffPlinthGo.SetActive(true);
                if (_overlookVanillaCavernGo != null && !_overlookVanillaCavernGo.activeSelf)
                    _overlookVanillaCavernGo.SetActive(true);

                // Past Blackbridge Grotto's Techno Door (`Cull - For Court Access/OFF Box` at Z=39.85),
                // vanilla forces `DRIVE SECTOR` off and disables `GRASS EDGE` so DRIVE SECTOR's hillside
                // (`_Combined Mesh [WATER - JUST RECEIEVE]`, `Road Rocks`) and `ONLY FROM GATE` tree cutouts
                // never intersect the Orindian Ruins fissure or float behind the Throne Room dais.
                // Enforce this past Z>=42.0f too (covers QuickLoad / warps bypassing the OFF Box) and release
                // cleanly if walking back south of `ON Box` (Z<38.5f) or exiting Orindian Ruins.
                if (p.z >= 42.0f)
                {
                    if (_driveSectorExt != null && _driveSectorExt.CullingType != CullingState.Forced_off)
                    {
                        _driveSectorExt.CullingType = CullingState.Forced_off;
                        try { _driveSectorExt.TurnOff(); } catch { }
                        _hidDriveSectorForOrindian = true;
                    }
                    if (_driveSectorGo != null && _driveSectorGo.activeSelf)
                    {
                        _driveSectorGo.SetActive(false);
                        _hidDriveSectorForOrindian = true;
                    }
                    if (_grassEdgeGo != null && _grassEdgeGo.activeSelf)
                    {
                        _grassEdgeGo.SetActive(false);
                        _hidGrassEdgeForOrindian = true;
                    }
                }
                else if (p.z < 38.5f)
                {
                    RestoreOrindianSuppressedDriveSector();
                }

                HideWestSectorOnly();
                _forcingCliffVista = false;
            }
            else if (_forcingCliffVista || _hidNorthEastSector || _hidWestSector || _hidTerrainWest || _hidDriveSectorForOrindian || _hidGrassEdgeForOrindian)
            {
                RestoreOrindianSuppressedDriveSector();
                // CRITICAL: Only deactivate _COURT CLIFF / AlternateViews when WE forced them on from
                // the East/Belvedere side (_forcingCliffVista == true)! When exiting _playerInOrindianRuins
                // southward into Blackbridge Grotto, only _hidWestSector/_hidTerrainWest are true — vanilla's
                // `Cull - For Court Access` ON/OFF boxes own _COURT CLIFF there, so tearing it down here
                // deletes the Orindian Ruins while standing inside the Grotto tunnel!
                if (_forcingCliffVista)
                {
                    _forcingCliffVista = false;
                    if (_orindianActualRuinsGo != null && !_orindianActualRuinsGo.activeSelf)
                        _orindianActualRuinsGo.SetActive(true);
                    if (_orindianRuinsRocksGo != null && _orindianRuinsRocksGo.activeSelf)
                        _orindianRuinsRocksGo.SetActive(false);
                    if (_orindianRuinsColGo != null && !_orindianRuinsColGo.activeSelf)
                        _orindianRuinsColGo.SetActive(true);
                    if (_orindianCliffPlinthGo != null && _orindianCliffPlinthGo.activeSelf)
                        _orindianCliffPlinthGo.SetActive(false);
                    if (_orindianAltViewsGo != null && _orindianAltViewsGo.activeSelf)
                        _orindianAltViewsGo.SetActive(false);
                    if (_courtCliffGo != null && _courtCliffGo.activeSelf)
                        _courtCliffGo.SetActive(false);
                }
                else if (!(p.x >= 74.0f && p.z >= 14.5f && p.z <= 55.0f))
                {
                    // Player left Orindian Ruins Overlook via flight/teleport (not via Grotto tunnel):
                    // clear lingering Overlook Alternate Views / _COURT CLIFF so proxy ridges never bleed over Campsite/Orchard!
                    if (_orindianAltViewsGo != null && _orindianAltViewsGo.activeSelf)
                        _orindianAltViewsGo.SetActive(false);
                    if (_courtCliffGo != null && _courtCliffGo.activeSelf)
                        _courtCliffGo.SetActive(false);
                }

                RestoreSideSectors();
            }
        }

        private void UpdateOverlookCavernUndergroundGuard(Vector3 p)
        {
            if (_orindianCliffPlinthGo == null) return;
            bool shouldShowCavern = p.y > -11.5f && _courtCliffGo != null && _courtCliffGo.activeInHierarchy;
            if (_orindianCliffPlinthGo.activeSelf != shouldShowCavern)
                _orindianCliffPlinthGo.SetActive(shouldShowCavern);
            if (_overlookVanillaCavernGo != null)
            {
                bool shouldShowVanillaShell = shouldShowCavern && _playerInOrindianRuins;
                if (_overlookVanillaCavernGo.activeSelf != shouldShowVanillaShell)
                    _overlookVanillaCavernGo.SetActive(shouldShowVanillaShell);
            }
            if (shouldShowCavern && _orindianRuinsRocksGo != null && _orindianRuinsRocksGo.activeSelf)
                _orindianRuinsRocksGo.SetActive(false);
        }

        private void HideSideSectors()
        {
            if (_northEastSectorGo != null)
            {
                if (!_hidNorthEastSector)
                {
                    _northEastSectorWasActive = _northEastSectorGo.activeSelf;
                    _hidNorthEastSector = true;
                }
                if (_northEastSectorGo.activeSelf)
                    _northEastSectorGo.SetActive(false);
            }
            HideWestSectorOnly();
        }

        private void HideWestSectorOnly()
        {
            if (_westSectorGo != null)
            {
                if (!_hidWestSector)
                {
                    _westSectorWasActive = _westSectorGo.activeSelf;
                    _hidWestSector = true;
                }
                if (_westSectorGo.activeSelf)
                    _westSectorGo.SetActive(false);
            }

            if (!_hidTerrainWest && (_terrainWestGo != null || _terrainWestTopGo != null || _westNorthRiverDriveGo != null))
            {
                _terrainWestWasActive = _terrainWestGo != null && _terrainWestGo.activeSelf;
                _terrainWestTopWasActive = _terrainWestTopGo != null && _terrainWestTopGo.activeSelf;
                _westNorthRiverDriveWasActive = _westNorthRiverDriveGo != null && _westNorthRiverDriveGo.activeSelf;
                _hidTerrainWest = true;
            }
            if (_terrainWestGo != null && _terrainWestGo.activeSelf)
                _terrainWestGo.SetActive(false);
            if (_terrainWestTopGo != null && _terrainWestTopGo.activeSelf)
                _terrainWestTopGo.SetActive(false);
            if (_westNorthRiverDriveGo != null && _westNorthRiverDriveGo.activeSelf)
                _westNorthRiverDriveGo.SetActive(false);
        }

        private void RestoreOrindianSuppressedDriveSector()
        {
            if (_hidDriveSectorForOrindian)
            {
                _hidDriveSectorForOrindian = false;
                if (_driveSectorExt != null && _driveSectorExt.CullingType == CullingState.Forced_off)
                {
                    _driveSectorExt.CullingType = CullingState.Auto;
                    try { _driveSectorExt.AutoBehaviour(); } catch { }
                }
                else if (_driveSectorGo != null && !_driveSectorGo.activeSelf)
                {
                    _driveSectorGo.SetActive(true);
                }
            }
            if (_hidGrassEdgeForOrindian)
            {
                _hidGrassEdgeForOrindian = false;
                if (_grassEdgeGo != null && !_grassEdgeGo.activeSelf)
                    _grassEdgeGo.SetActive(true);
            }
        }

        private void RestoreSideSectors()
        {
            if (_hidNorthEastSector && _northEastSectorGo != null)
            {
                _northEastSectorGo.SetActive(_northEastSectorWasActive);
                _hidNorthEastSector = false;
                if (_northEastSectorGo.activeInHierarchy && _northEastSectorExt != null)
                {
                    if (_northEastSectorExt.CullingType == CullingState.Forced_off)
                        _northEastSectorExt.CullingType = CullingState.Auto;
                    if (_northEastSectorExt.CullingType == CullingState.Auto)
                    {
                        try { _northEastSectorExt.AutoBehaviour(); } catch { }
                    }
                }
            }
            if (_hidWestSector && _westSectorGo != null)
            {
                _westSectorGo.SetActive(_westSectorWasActive);
                _hidWestSector = false;
                if (_westSectorGo.activeInHierarchy && _westSectorExt != null)
                {
                    if (_westSectorExt.CullingType == CullingState.Forced_off)
                        _westSectorExt.CullingType = CullingState.Auto;
                    if (_westSectorExt.CullingType == CullingState.Auto)
                    {
                        try { _westSectorExt.AutoBehaviour(); } catch { }
                    }
                }
            }
            if (_hidTerrainWest)
            {
                if (_terrainWestGo != null) _terrainWestGo.SetActive(_terrainWestWasActive);
                if (_terrainWestTopGo != null) _terrainWestTopGo.SetActive(_terrainWestTopWasActive);
                if (_westNorthRiverDriveGo != null) _westNorthRiverDriveGo.SetActive(_westNorthRiverDriveWasActive);
                _hidTerrainWest = false;
            }
        }

        // --------------------------------------------------------------------
        // Live Diagnostic Snapshot (for live visibility diagnostics)
        // --------------------------------------------------------------------
        public static string SnapshotVisibilityState()
        {
            var inst = _instance;
            if (inst == null) return "Error=CoordinatorNotInitialized";

            var sb = new StringBuilder(384);
            var player = ExpansionSceneCache.GetPlayerTransform();
            if (player != null)
            {
                Vector3 p = player.position;
                sb.AppendFormat(CultureInfo.InvariantCulture, "Pos=({0:F2},{1:F2},{2:F2});", p.x, p.y, p.z);
            }
            else
            {
                sb.Append("Pos=None;");
            }

            sb.Append("HouseColliderCalibrated=").Append(inst._calCullGridHouse).Append(';');
            sb.Append("HouseColliderState=").Append(inst._houseColliderFsm != null ? (inst._houseColliderFsm.ActiveStateName ?? "?") : "Null").Append(';');
            AppendActive(sb, "TERRAIN", ExpansionSceneCache.GetTerrainRoot());
            AppendCuller(sb, "TerrainCuller", inst._terrainCuller);
            AppendActive(sb, "DRIVE_SECTOR", inst._driveSectorGo);
            AppendCuller(sb, "DriveSectorExt", inst._driveSectorExt);
            sb.Append("DriveSectorEnvSet=").Append(inst._driveSectorEnvPart != null ? (inst._driveSectorEnvPart.IsSet ? "True" : "False") : "Null").Append(';');
            sb.Append("GP4cMesh=").Append(inst._eastGroundPanelProbeMf != null && inst._eastGroundPanelProbeMf.sharedMesh != null ? "Loaded" : "Null").Append(';');
            AppendCuller(sb, "SouthSectorExt", inst._southSectorExt);
            AppendCuller(sb, "EastSectorExt", inst._eastSectorExt);
            AppendActive(sb, "THE_MANSION", inst._mansionRootGo);
            AppendActive(sb, "MansionStatic", inst._mansionStaticGo);
            AppendActive(sb, "MansionEntrance", inst._mansionEntranceGo);
            AppendActive(sb, "NonEntrance", inst._nonEntranceGo);
            AppendActive(sb, "GRASS_EDGE", inst._grassEdgeGo);
            AppendCuller(sb, "NorthEastSectorExt", inst._northEastSectorExt);
            AppendCuller(sb, "WestSectorExt", inst._westSectorExt);
            AppendActive(sb, "ESideFacade", inst._eSideFacadeGo);
            AppendActive(sb, "ESideFacadeRank9", inst._eastFacadeRank9Go);
            AppendActive(sb, "ONLY_FROM_HOUSE", inst._onlyFromHouseGo);
            AppendActive(sb, "HIDE_FROM_HOUSE", inst._hideFromHouseGo);
            AppendActive(sb, "CLIFF_TO_CULL", inst._cliffToCullGo);
            AppendActive(sb, "OFH_DRIVE_BRIDGE1", inst._ofhDriveBridge1Go);
            AppendActive(sb, "ONLY_FROM_ROAD", inst._onlyFromRoadGo);
            AppendActive(sb, "ONLY_FROM_GATE", inst._onlyFromGateGo);
            AppendActive(sb, "COURT_CLIFF", inst._courtCliffGo);
            AppendActive(sb, "ACTUAL_RUINS", inst._orindianActualRuinsGo);
            AppendActive(sb, "AlternateViews", inst._orindianAltViewsGo);
            AppendActive(sb, "CliffPlinth", inst._orindianCliffPlinthGo);
            AppendActive(sb, "NORTH_EAST_SECTOR", inst._northEastSectorGo);
            AppendActive(sb, "WEST_SECTOR", inst._westSectorGo);
            AppendActive(sb, "EAST_GROUND_PANELS", inst._eastGroundPanelsGo);
            sb.Append("EastSGCount=").Append(inst._eastSecretGardens.Count).Append(';');
            sb.Append("InEastSG=").Append(inst._insideEastSecretGarden).Append(';');
            sb.Append("OutEastSG=").Append(inst._outsideEastGardenWithSg).Append(';');
            return sb.ToString();
        }

        private static void AppendActive(StringBuilder sb, string key, GameObject go)
        {
            sb.Append(key).Append('=');
            sb.Append(go != null ? (go.activeInHierarchy ? "True" : "False") : "Null");
            sb.Append(';');
        }

        private static void AppendCuller(StringBuilder sb, string key, Culler culler)
        {
            sb.Append(key).Append('=');
            if (culler == null)
                sb.Append("Null");
            else
                sb.Append(culler.CullingType).Append('/').Append(culler._last_enabled ? "On" : "Off");
            sb.Append(';');
        }
    }
}
