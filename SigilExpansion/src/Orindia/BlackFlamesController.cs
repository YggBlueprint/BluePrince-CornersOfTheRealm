using System;
using System.Collections.Generic;
using BluePrinceFramework.Interaction;
using BluePrinceFramework.UI;
using BluePrinceRooms;
using HarmonyLib;
using Il2Cpp;
using UnityEngine;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.Orindia
{
    /// <summary>
    /// Orindian Black Flames & Chess Elevator B2 Controller (Priority 90).
    /// - Listens to Mora-Jai Black Fog (WeatherAndGroundsController.IsBlackFogActive / MoraJaiHouseTriggered(Black)).
    /// - Awakens the 4 dormant Orindian Braziers at Orindian Ruins [0], Aries Court [1],
    ///   Treasure Trove [2], and Throne Room [3].
    /// - Snuffing & blackening each brazier persists ExpansionSaveState.Current.BlackenedFlames[idx] = true
    ///   and visibly tints `/TERRAIN/_GAMEPLAY (terrain)/GAS FLAMES/Calm Fire Right (1..4)` pitch obsidian-violet.
    /// - Once all 4 flames burn Black, permanently unlocks OrindianCastleUnlocked and adds a
    ///   "Descend to B2 — Orindian Castle" prompt at the Cliff Elevator / Chess Chamber.
    /// </summary>
    public sealed class BlackFlamesController : IExpansionModule
    {
        public string Name => "Orindian Black Flames Controller";
        public int Priority => 90;

        private sealed class BrazierSite
        {
            public int Index;
            public string DisplayName;
            public string[] RoomNeedles;
            public Vector3 LocalOffset;
            public bool IsDraftedRoom;
        }

        private static readonly BrazierSite[] Sites =
        {
            new BrazierSite
            {
                Index = 0,
                DisplayName = "Orindian Ruins",
                RoomNeedles = Array.Empty<string>(),
                LocalOffset = Vector3.zero,
                IsDraftedRoom = false
            },
            new BrazierSite
            {
                Index = 1,
                DisplayName = "Aries Court",
                RoomNeedles = Array.Empty<string>(),
                LocalOffset = Vector3.zero,
                IsDraftedRoom = false
            },
            new BrazierSite
            {
                Index = 2,
                DisplayName = "Treasure Trove",
                RoomNeedles = new[] { "Treasure Trove", "TREASURE TROVE" },
                LocalOffset = new Vector3(-0.45f, 0.25f, -0.45f),
                IsDraftedRoom = true
            },
            new BrazierSite
            {
                Index = 3,
                DisplayName = "Throne Room",
                RoomNeedles = new[] { "Throne Room", "THRONE ROOM", "Throne of the Blue Prince", "THRONE OF THE BLUE PRINCE" },
                LocalOffset = new Vector3(0.0f, 0.25f, 0.25f),
                IsDraftedRoom = true
            }
        };

        // Live-verified world anchors for the two fixed world brazier sites:
        // - Site 0: Surface Orindian Ruins summit plaza beside the stepped stone dais (flat tiled stone, clear of Throne Room floorplan pedestal at 77.3, 3.36, 95.2)
        // - Site 1: Underground Aries Court Burial Chamber nave floor directly East of the 1:30 Clock Tomb (`Castle Coffin` at -15.37, -21.50, -22.53)
        private static readonly Vector3 OrindianRuinsWorldAnchor = new Vector3(80.50f, 1.99f, 94.80f);
        private static readonly Vector3 AriesCourtFallbackAnchor = new Vector3(-11.20f, -21.78f, -22.53f);
        private static readonly Vector3 AriesCoffinToBrazierWorldOffset = new Vector3(4.15f, 0.0f, 0.0f);
        private const string AriesCastleSecretRelPath = "Candle Room/_CULLABLE - candle room/_STATIC/cullabe - PRECiPICE/Chess Room/_GAMEPLAY/Castle Secret";
        private const string OrindianRuinsActualRelPath = "EAST SECTOR/_COURT CLIFF/ORINDIAN RUINS/ACTUAL RUINS";

        private const string BrazierPrefix = "CotR_OrindianBrazier_";
        private const string GasFlamesRootPath = "/TERRAIN/_GAMEPLAY (terrain)/GAS FLAMES";
        private const string CliffElevatorPath = "/TERRAIN/SOUTH SECTOR/_CLIFF AREA/_CLIFF TO CULL/_GAMEPLAY/to bake POST elevator/Cliff Elevator";
        private const string CliffFakeSwapPath = "/TERRAIN/SOUTH SECTOR/_CLIFF AREA/_CLIFF TO CULL/_GAMEPLAY/to bake POST elevator/Cliff CLIFF (fake swap)";
        private const string CliffRealPath = "/TERRAIN/SOUTH SECTOR/_CLIFF AREA/_CLIFF TO CULL/_GAMEPLAY/to bake POST elevator/Cliff CLIFF (real)";
        private const string ShaftMeshPath = "/TERRAIN/SOUTH SECTOR/_CLIFF AREA/_CLIFF TO CULL/_GAMEPLAY/to bake POST elevator/Cliff CLIFF (fake swap)/Cliff Elevator shaft";
        private const string CliffSwap2Path = "/TERRAIN/SOUTH SECTOR/_CLIFF AREA/_CLIFF TO CULL/_GAMEPLAY/to bake POST elevator/Cliff CLIFF (fake swap)/Cliff Elevator shaft/Cliff CLIFF (real) (1)";
        private const string ShaftFloorColliderPath = "/TERRAIN/SOUTH SECTOR/_CLIFF AREA/_CLIFF TO CULL/_GAMEPLAY/to bake POST elevator/Cliff CLIFF (fake swap)/Cliff Elevator shaft/Shaft Floor Collider";
        private const string GasJointMeshPath = "/UNDERGROUND/Candle Room/_CULLABLE - gas joint/Gas Joint";

        private static readonly Color ObsidianFlameCore = new Color(0.06f, 0.03f, 0.10f, 0.96f);
        private static readonly Color ObsidianVioletGlow = new Color(0.32f, 0.12f, 0.56f, 1.0f);
        private static readonly Color ObsidianLightColor = new Color(0.26f, 0.09f, 0.48f, 1.0f);

        private static BlackFlamesController _instance;

        private bool _initialized;
        private bool _blackFogTriggeredToday;
        private bool _unlockReconciledForDay;
        private readonly GameObject[] _spawnedBraziers = new GameObject[4];
        private readonly Transform[] _brazierFlameCores = new Transform[4];
        private readonly Collider[] _brazierBodyCols = new Collider[4];
        private readonly Collider[] _brazierAimCols = new Collider[4];
        private readonly bool[] _exteriorFlameBlackened = new bool[4];

        private Transform _cachedCliffElevator;
        private Transform _cachedInnerElev;
        private Transform _cachedElevatorLever;
        private PlayMakerFSM _cachedLeverFsm;
        private Transform _cachedElevatorLight;
        private Transform _cachedElevatorDoor1;
        private Transform _cachedElevatorDoor2;
        private Vector3 _cachedDoor1ClosedLocal;
        private Vector3 _cachedDoor2ClosedLocal;
        private Quaternion _cachedDoor1ClosedRot;
        private Quaternion _cachedDoor2ClosedRot;
        private bool _hasCachedClosedDoors;
#if DEBUG
        private Transform _cachedChessChamber;
#endif
        private Transform _cachedOrindianRuinsActual;
        private Transform _cachedAriesCastleSecret;
        private Transform _cachedAriesCoffin;
        private bool _elevatorChildrenResolved;
        private float _nextElevatorLookupTime;
        private float _nextAnchorLookupTime;
        private float _nextSweepTime;
        private float _nextFlameSyncTime;
        private int _nearbyBrazierIdx = -1;
#if DEBUG
        private bool _nearChessChamber;
#endif

        // Real vanilla Cliff Elevator ride monitoring (piggybacks on the real elevator ride down to Chess level)
        private bool _elevRideTracking;
        private bool _elevWasDescending;
        private float _elevPeakY;
        private float _elevLastY;
        private float _elevLastTrackTime;
        private float _elevOuterStartY;
        private float _elevInnerStartY;
        private float _elevRetriggerBlockedUntil;
        private PlayMakerFSM _prePausedLeverFsm;
        private float _prePausedLeverAt;

        // Sudden Screeching Drop cinematic state (triggers near end of deceleration BEFORE doors open, keeps full 360 camera look!)
        private const float FalseStopHoldSeconds = 0.36f;
        private bool _cinematicActive;
        private float _cinematicElapsed;
        private float _cinematicPostWarpElapsed;
        private bool _cinematicDropAudioPlayed;
        private bool _cinematicDropGeometryCleared;
        private bool _cinematicWarped;
        private Vector3 _cinematicReturnPos;
        private Vector3 _cinematicCabCenterStart;
        private Vector3 _cinematicPlayerRelOffset;
        private float _cinematicPlayerStartY;
        private Transform _cinematicMovedElev;
        private Vector3 _cinematicElevStart;
        private CharacterController _cinematicCc;
        private FirstPersonController _cinematicFpc;
        private float _cinematicSavedGravity = 2f;
        private bool _cinematicHasSavedGravity;
        private CameraClearFlags _cinematicSavedCamClearFlags;
        private Color _cinematicSavedCamBgColor;
        private bool _cinematicHasSavedCamClear;
        private readonly List<PlayMakerFSM> _disabledElevFsms = new List<PlayMakerFSM>();
        private readonly List<Animator> _disabledElevAnimators = new List<Animator>();
        private readonly List<Collider> _disabledSafetyNetCols = new List<Collider>();
        private readonly List<Renderer> _disabledDropRenderers = new List<Renderer>();
        private readonly List<(MeshFilter Filter, Mesh OriginalMesh)> _swappedLandingMeshes = new List<(MeshFilter, Mesh)>();
        private readonly Dictionary<int, Mesh> _landingCutoutMeshCache = new Dictionary<int, Mesh>();
        private Collider _disabledShaftFloorCol;
        private GameObject _lowerShaftExtensionGo;
        private Mesh _cachedLowerShaftWallMesh;
        private Mesh _cachedLowerShaftRibMesh;
        private Material _cachedLowerShaftWallMat;
        private Material _cachedLowerShaftRibMat;
        private const string SuddenDropCueName = "OrindianSuddenDrop";

        // Pure base-game layered elevator-drop soundscape (~3.65s):
        //   0.00-0.85s: sharp iron brake pin snap & mechanical latch failure
        //   0.03-2.05s: heavy stone-on-stone shaft grinding + overspeeding elevator machinery + rushing shaft wind
        //   1.86-3.65s: cavernous bottom crash, tumbling stone rubble & iron cab slam (all long clips fade cleanly!)
        private static readonly World.LayeredSfxLayer[] SuddenDropLayers =
        {
            new World.LayeredSfxLayer("broken_lever_I",            0.00f, 0.90f, 0.00f, 0.78f, 0.005f, 0.45f, 0.85f, 0.85f),
            new World.LayeredSfxLayer("Puller Handle A",           0.02f, 0.85f, 0.00f, 0.62f, 0.005f, 0.40f, 0.72f, 0.72f),
            new World.LayeredSfxLayer("stone grind II",            0.03f, 2.06f, 0.55f, 0.82f, 0.12f,  0.18f, 0.82f, 1.14f, 1.92f),
            new World.LayeredSfxLayer("Stone_Open_Room_8_I",       0.06f, 2.05f, 0.25f, 0.64f, 0.12f,  0.17f, 0.86f, 1.10f, 1.92f),
            new World.LayeredSfxLayer("Foundation Elevator UpDown",0.04f, 2.05f, 0.55f, 0.50f, 0.14f,  0.18f, 0.92f, 1.24f, 1.92f),
            new World.LayeredSfxLayer("Windy Shaft",               0.10f, 2.05f, 0.00f, 0.68f, 0.35f,  0.17f, 0.95f, 1.32f, 1.92f),
            new World.LayeredSfxLayer("Wall Brick Longer II",      1.88f, 3.60f, 0.00f, 0.62f, 0.01f,  0.82f, 0.70f, 0.70f),
            new World.LayeredSfxLayer("UnderGear 1",               1.86f, 3.65f, 0.45f, 0.76f, 0.04f,  0.78f, 0.68f, 0.68f),
            new World.LayeredSfxLayer("West Gate Closed",          1.90f, 3.20f, 0.00f, 0.70f, 0.01f,  0.50f, 0.72f, 0.72f),
        };

        // Cached runtime assets (all HideFlags.DontUnloadUnusedAsset)
        private readonly Dictionary<int, Material> _blackFlameMatCache = new Dictionary<int, Material>();

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            try
            {
                _instance = this;
                if (_initialized) return;
                _initialized = true;

                ExpansionRegistry.MoraJaiHouseTriggered += OnMoraJaiHouseTriggered;
                ExpansionRegistry.DraftedRoomChanged += OnDraftedRoomChanged;
                ExpansionRegistry.RoomPlaced += OnRoomPlaced;
                ExpansionCore.DebugInfo("[BlackFlamesController] Initialized.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[BlackFlamesController] Initialize failed: {ex}");
            }
        }

        /// <summary>Blocks automatic B2 elevator drop re-triggering for a cooldown window (used when ascending back to Chess level).</summary>
        public static void BlockElevatorRetrigger(float seconds)
        {
            if (_instance == null) return;
            _instance._elevRetriggerBlockedUntil = Mathf.Max(_instance._elevRetriggerBlockedUntil, Time.unscaledTime + seconds);
            _instance.ResetElevatorRideTracking();
        }

#if DEBUG
        /// <summary>Debug helper: returns compact live state of Black Fog, 4 flames, and spawned brazier positions.</summary>
        public static string DebugGetBrazierStatus()
        {
            EnsureBlackenedFlamesArray();
            var f = ExpansionSaveState.Current.BlackenedFlames;
            bool fog = _instance != null && _instance.IsBlackFogActiveNow();
            var sb = new System.Text.StringBuilder(256);
            sb.Append($"fog={fog} castleUnlocked={ExpansionSaveState.Current.OrindianCastleUnlocked} nearby={(_instance != null ? _instance._nearbyBrazierIdx : -1)}");
            for (int i = 0; i < 4; i++)
            {
                var go = _instance != null ? _instance._spawnedBraziers[i] : null;
                sb.Append($" | [{i}:{Sites[i].DisplayName} lit={f[i]} spawned={(go != null)}");
                if (go != null)
                {
                    Vector3 p = go.transform.position;
                    sb.Append($" active={go.activeInHierarchy} pos=({p.x:F2},{p.y:F2},{p.z:F2})");
                }
                sb.Append("]");
            }
            return sb.ToString();
        }

        /// <summary>Debug helper: explicitly sets/restores the 4 Black Flame save flags without clobbering user progress.</summary>
        public static string DebugSetBlackFlamesState(bool f0, bool f1, bool f2, bool f3, bool castleUnlocked)
        {
            EnsureBlackenedFlamesArray();
            ExpansionSaveState.Current.BlackenedFlames[0] = f0;
            ExpansionSaveState.Current.BlackenedFlames[1] = f1;
            ExpansionSaveState.Current.BlackenedFlames[2] = f2;
            ExpansionSaveState.Current.BlackenedFlames[3] = f3;
            ExpansionSaveState.Current.OrindianCastleUnlocked = castleUnlocked;
            ExpansionSaveState.Save();
            if (_instance != null)
            {
                for (int i = 0; i < 4; i++)
                {
                    if (ExpansionSaveState.Current.BlackenedFlames[i])
                    {
                        _instance.DestroyBrazier(i);
                    }
                    else
                    {
                        _instance._exteriorFlameBlackened[i] = false;
                        // Destroy any previously extinguished in-place pedestal so a fresh lit brazier can respawn
                        if (_instance._spawnedBraziers[i] != null && (_instance._brazierAimCols[i] == null || !_instance._brazierAimCols[i].enabled))
                            _instance.DestroyBrazier(i);
                    }
                }
                _instance._nearbyBrazierIdx = -1;
                _instance.EvaluateSiteProximityAndSpawns();
                _instance.SyncExteriorBlackFlames();
            }
            return DebugGetBrazierStatus();
        }

        /// <summary>Debug helper: force-blackens all 4 Orindian flames, unlocks Orindian Castle, and tints exterior flames.</summary>
        public static void DebugForceEnableAllBlackFlames()
        {
            EnsureBlackenedFlamesArray();
            for (int i = 0; i < 4; i++)
            {
                ExpansionSaveState.Current.BlackenedFlames[i] = true;
                _instance?.DestroyBrazier(i);
            }
            ExpansionSaveState.Current.OrindianCastleUnlocked = true;
            ExpansionSaveState.Save();
            _instance?.SyncExteriorBlackFlames();
            GameBridge.ShowMessage("[Debug] All 4 Black Flames enabled — Orindian Castle B2 unlocked.", 4.0f);
        }

        /// <summary>Debug helper: resets all 4 Orindian flames to unlit, locks Orindian Castle B2, and respawns active braziers for re-testing.</summary>
        public static void DebugResetAllBlackFlames()
        {
            EnsureBlackenedFlamesArray();
            for (int i = 0; i < 4; i++)
            {
                ExpansionSaveState.Current.BlackenedFlames[i] = false;
                if (_instance != null)
                {
                    _instance.DestroyBrazier(i);
                    _instance._exteriorFlameBlackened[i] = false;
                }
            }
            ExpansionSaveState.Current.OrindianCastleUnlocked = false;
            ExpansionSaveState.Save();
            if (_instance != null)
            {
                _instance._nearbyBrazierIdx = -1;
                if (_instance.IsBlackFogActiveNow())
                    World.TravelMementoDisplay.PreloadSculptedPropAsync(BrazierResource, 0.0045f);
                _instance.EvaluateSiteProximityAndSpawns();
            }
            GameBridge.ShowMessage("[Debug] All 4 Black Flames reset (0/4) — braziers ready to re-test.", 4.0f);
        }
#endif

        public void OnNewDay(int dayNumber)
        {
            try
            {
                _blackFogTriggeredToday = false;
                _unlockReconciledForDay = false;
                _nearbyBrazierIdx = -1;
#if DEBUG
                _nearChessChamber = false;
#endif
                _cachedCliffElevator = null;
                _cachedInnerElev = null;
                _cachedElevatorLever = null;
                _cachedLeverFsm = null;
                _cachedElevatorLight = null;
                _cachedElevatorDoor1 = null;
                _cachedElevatorDoor2 = null;
                _hasCachedClosedDoors = false;
#if DEBUG
                _cachedChessChamber = null;
#endif
                _cachedOrindianRuinsActual = null;
                _cachedAriesCastleSecret = null;
                _cachedAriesCoffin = null;
                _elevatorChildrenResolved = false;
                _nextElevatorLookupTime = 0f;
                _nextAnchorLookupTime = 0f;
                float now = Time.unscaledTime;
                _nextSweepTime = now + 0.17f;
                _nextFlameSyncTime = now + 1.13f;
                ResetElevatorRideTracking();
                _elevRetriggerBlockedUntil = 0f;
                AbortElevatorCinematic();

                for (int i = 0; i < 4; i++)
                {
                    DestroyBrazier(i);
                    _exteriorFlameBlackened[i] = false;
                }

                EnsureBlackenedFlamesArray();
                SyncExteriorBlackFlames();

                // Reconcile unlock flag in case all 4 were blackened previously (retried in OnUpdate if slot wasn't loaded yet)
                if (ExpansionSaveState.IsSlotLoaded)
                {
                    _unlockReconciledForDay = true;
                    if (CountBlackenedFlames() >= 4 && !ExpansionSaveState.Current.OrindianCastleUnlocked)
                    {
                        ExpansionSaveState.Current.OrindianCastleUnlocked = true;
                        ExpansionSaveState.Save();
                    }
                }

                ExpansionCore.DebugInfo($"[BlackFlamesController] Day {dayNumber}: {CountBlackenedFlames()}/4 flames blackened, CastleUnlocked={ExpansionSaveState.Current.OrindianCastleUnlocked}.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[BlackFlamesController] OnNewDay error: {ex}");
            }
        }

        public void OnUpdate()
        {
            try
            {
                if (GridManager.Instance == null)
                {
                    AbortElevatorCinematic();
                    return;
                }

                if (_cinematicActive)
                {
                    TickElevatorCinematic();
                    return;
                }

                EnsureBlackenedFlamesArray();

                float t = Time.unscaledTime;

                // Periodically apply persistent exterior blackening until all required exterior flames are located
                if (t >= _nextFlameSyncTime)
                {
                    _nextFlameSyncTime = t + 2.0f;
                    if (!_unlockReconciledForDay && ExpansionSaveState.IsSlotLoaded)
                    {
                        _unlockReconciledForDay = true;
                        if (CountBlackenedFlames() >= 4 && !ExpansionSaveState.Current.OrindianCastleUnlocked)
                        {
                            ExpansionSaveState.Current.OrindianCastleUnlocked = true;
                            ExpansionSaveState.Save();
                        }
                    }
                    SyncExteriorBlackFlames();
                }

                // Periodic proximity & brazier spawn sweep
                if (t >= _nextSweepTime)
                {
                    _nextSweepTime = t + 0.35f;
                    EvaluateSiteProximityAndSpawns();
                    EvaluateB2DescentProximity();
                }

                // Monitor the REAL vanilla Cliff Elevator ride: let the player ride it normally,
                // and trigger the sudden screeching drop as it reaches & pauses at the Chess level!
                MonitorVanillaCliffElevatorRide();

#if DEBUG
                // Optional silent [V] shortcut when already down inside the Chess Chamber
                bool canDescendB2 = ExpansionSaveState.Current.OrindianCastleUnlocked && !OrindianCastleGrid.IsPlayerInOrindianCastle;
                if (canDescendB2 && _nearChessChamber && Input.GetKeyDown(KeyCode.V))
                {
                    BeginSuddenElevatorDrop(FindPlayer(), Vector3.zero, withElevCab: false);
                }
#endif
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[BlackFlamesController] OnUpdate error: {ex}");
            }
        }


        private void OnMoraJaiHouseTriggered(MoraJaiColor color)
        {
            try
            {
                if (color != MoraJaiColor.Black) return;
                _blackFogTriggeredToday = true;
                World.TravelMementoDisplay.PreloadSculptedPropAsync(BrazierResource, 0.0045f);
                EvaluateSiteProximityAndSpawns();
                ExpansionCore.DebugInfo("[BlackFlamesController] Black Fog active — dormant Orindian Braziers awakened.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[BlackFlamesController] OnMoraJaiHouseTriggered error: {ex}");
            }
        }

        private void OnRoomPlaced(Transform roomRoot, string roomName)
        {
            try
            {
                if (roomRoot == null || string.IsNullOrEmpty(roomName) || !IsBlackFogActiveNow()) return;
                TrySpawnDraftedRoomBrazier(roomRoot, roomName);
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[BlackFlamesController] OnRoomPlaced error: {ex}");
            }
        }

        private void OnDraftedRoomChanged(string roomName)
        {
            try
            {
                if (string.IsNullOrEmpty(roomName)) return;
                if (IsBlackFogActiveNow())
                {
                    var gm = GridManager.Instance;
                    if (gm != null && gm.LastRoom != null)
                        TrySpawnDraftedRoomBrazier(gm.LastRoom.transform, roomName);
                }
                EvaluateB2DescentProximity();
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[BlackFlamesController] OnDraftedRoomChanged error: {ex}");
            }
        }

        private bool IsBlackFogActiveNow()
        {
            return _blackFogTriggeredToday || WeatherAndGroundsController.IsBlackFogActive;
        }

        // --------------------------------------------------------------------
        // 4 Orindian Braziers: Detection, Spawning & Blackening
        // --------------------------------------------------------------------
        private void EvaluateSiteProximityAndSpawns()
        {
            _nearbyBrazierIdx = -1;
            if (!IsBlackFogActiveNow()) return;

            var player = FindPlayer();
            if (player == null) return;
            Vector3 pPos = player.transform.position;

            // Prune any destroyed room-parented braziers
            for (int i = 0; i < 4; i++)
            {
                if (_spawnedBraziers[i] == null)
                    UnregisterBrazierInteraction(i);
            }

            // 1. Drafted Manor / Outer Room sites: Treasure Trove [2] & Throne Room / Throne of the Blue Prince [3]
            if (!ExpansionSaveState.Current.BlackenedFlames[2] && _spawnedBraziers[2] == null ||
                !ExpansionSaveState.Current.BlackenedFlames[3] && _spawnedBraziers[3] == null)
            {
                var gm = GridManager.Instance;
                if (gm != null && gm.LastRoom != null)
                    TrySpawnDraftedRoomBrazier(gm.LastRoom.transform, gm.LastRoom.name ?? "");

                var pool = ExpansionSceneCache.GetRoomSpawnPools();
                if (pool != null)
                {
                    for (int i = 0; i < pool.transform.childCount; i++)
                    {
                        var ch = pool.transform.GetChild(i);
                        if (ch == null || !ch.gameObject.activeInHierarchy) continue;
                        if (ch.position.y < -50f) continue; // Ignore parked/recycled templates at (-1000, -1000, -1000)
                        TrySpawnDraftedRoomBrazier(ch, ch.name ?? "");
                    }
                }
            }

            // 2. Fixed world sites: Surface Orindian Ruins [0] & Underground Aries Court [1]
            bool allowAnchorLookup = Time.unscaledTime >= _nextAnchorLookupTime;
            bool triedLookup = false;

            // Site 0: Surface Orindian Ruins cliff sanctuary (/TERRAIN/EAST SECTOR/_COURT CLIFF/ORINDIAN RUINS)
            if (!ExpansionSaveState.Current.BlackenedFlames[0] && _spawnedBraziers[0] == null && pPos.y > -8.0f)
            {
                if (_cachedOrindianRuinsActual == null && allowAnchorLookup)
                {
                    triedLookup = true;
                    var terrain = ExpansionSceneCache.GetTerrainRoot();
                    if (terrain != null)
                        _cachedOrindianRuinsActual = terrain.transform.Find(OrindianRuinsActualRelPath);
                }

                float sqDist = (pPos - OrindianRuinsWorldAnchor).sqrMagnitude;
                if (sqDist <= 38.0f * 38.0f &&
                    (_cachedOrindianRuinsActual == null || _cachedOrindianRuinsActual.gameObject.activeInHierarchy))
                {
                    if (TryResolveSafeFloor(OrindianRuinsWorldAnchor, out Vector3 ruinsFloor))
                    {
                        // Do not parent to ORINDIAN RUINS (its transform has negative Z scale -0.64!)
                        SpawnBrazierAt(0, ruinsFloor, parent: null);
                    }
                }
            }

            // Site 1: Underground Aries Court Burial Chamber (/UNDERGROUND/Candle Room/.../Castle Secret)
            if (!ExpansionSaveState.Current.BlackenedFlames[1] && _spawnedBraziers[1] == null && pPos.y < -10.0f)
            {
                if (_cachedAriesCastleSecret == null && allowAnchorLookup)
                {
                    triedLookup = true;
                    var ug = ExpansionSceneCache.GetUndergroundRoot();
                    if (ug != null)
                    {
                        _cachedAriesCastleSecret = ug.transform.Find(AriesCastleSecretRelPath);
                        if (_cachedAriesCastleSecret != null)
                            _cachedAriesCoffin = _cachedAriesCastleSecret.Find("Castle Coffin");
                    }
                }

                if (_cachedAriesCastleSecret != null && _cachedAriesCastleSecret.gameObject.activeInHierarchy)
                {
                    Vector3 targetAnchor = _cachedAriesCoffin != null
                        ? (_cachedAriesCoffin.position + AriesCoffinToBrazierWorldOffset)
                        : AriesCourtFallbackAnchor;

                    if ((pPos - targetAnchor).sqrMagnitude <= 28.0f * 28.0f &&
                        TryResolveSafeFloor(targetAnchor, out Vector3 ariesFloor))
                    {
                        SpawnBrazierAt(1, ariesFloor, parent: _cachedAriesCastleSecret);
                    }
                }
            }

            if (triedLookup)
                _nextAnchorLookupTime = Time.unscaledTime + 4.0f;

            // 3. Pick closest active un-blackened brazier within interaction radius
            float bestDistSq = 4.6f * 4.6f;
            for (int i = 0; i < 4; i++)
            {
                if (ExpansionSaveState.Current.BlackenedFlames[i]) continue;
                var go = _spawnedBraziers[i];
                if (go == null || !go.activeInHierarchy) continue;
                float dSq = (pPos - go.transform.position).sqrMagnitude;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    _nearbyBrazierIdx = i;
                }
            }
        }

        private void TrySpawnDraftedRoomBrazier(Transform roomRoot, string roomName)
        {
            if (roomRoot == null || string.IsNullOrEmpty(roomName)) return;
            if (roomRoot.position.y < -50f) return;

            for (int s = 2; s <= 3; s++)
            {
                if (ExpansionSaveState.Current.BlackenedFlames[s] || _spawnedBraziers[s] != null) continue;
                if (!MatchesAnyNeedle(roomName, Sites[s].RoomNeedles)) continue;

                World.TravelMementoDisplay.PreloadSculptedPropAsync(BrazierResource, 0.0045f);
                if (!World.TravelMementoDisplay.IsSculptedPropReady(BrazierResource, 0.0045f)) continue;

                Vector3 worldProbe = roomRoot.TransformPoint(Sites[s].LocalOffset);
                Vector3 floorPos = TryResolveSafeFloor(worldProbe, out Vector3 hitPos)
                    ? hitPos
                    : new Vector3(worldProbe.x, roomRoot.position.y + 0.015f, worldProbe.z);

                SpawnBrazierAt(s, floorPos, parent: roomRoot);
            }
        }

        private const string BrazierResource = "BluePrinceExpansion.Props.orindian_brazier.obj";

        private void SpawnBrazierAt(int idx, Vector3 floorPos, Transform parent)
        {
            if (idx < 0 || idx >= 4) return;
            if (_spawnedBraziers[idx] != null) return;
            World.TravelMementoDisplay.PreloadSculptedPropAsync(BrazierResource, 0.0045f);
            if (!World.TravelMementoDisplay.IsSculptedPropReady(BrazierResource, 0.0045f)) return;

            var master = World.TravelMementoDisplay.FindNativeMaterial(null, "Bequest__MasterMaterial");
            var outline = World.TravelMementoDisplay.FindNativeMaterial(null, "Outline");

            var root = World.TravelMementoDisplay.SpawnSculptedProp(
                BrazierPrefix + idx,
                BrazierResource,
                parent,
                floorPos,
                Quaternion.identity,
                master,
                outline,
                outlineThickness: 0.0045f,
                colliderSize: Vector3.zero,
                colliderCenter: Vector3.zero);
            if (root == null) return;

            // Keep world scale strictly (1, 1, 1) even if parented under a room/zone container
            if (parent != null)
            {
                Vector3 ls = parent.lossyScale;
                if (Mathf.Abs(ls.x - 1f) > 0.01f || Mathf.Abs(ls.y - 1f) > 0.01f || Mathf.Abs(ls.z - 1f) > 0.01f)
                {
                    root.transform.SetParent(null, worldPositionStays: true);
                    root.transform.localScale = Vector3.one;
                }
            }

            // Physically accurate solid pedestal collider (0.72 x 1.06 x 0.72m matching orindian_brazier.obj)
            // + non-blocking trigger sphere covering the obsidian bowl & flame for effortless crosshair aiming
            var bodyCol = root.AddComponent<BoxCollider>();
            bodyCol.center = new Vector3(0f, 0.53f, 0f);
            bodyCol.size = new Vector3(0.72f, 1.06f, 0.72f);
            bodyCol.isTrigger = false;

            var aimCol = root.AddComponent<SphereCollider>();
            aimCol.center = new Vector3(0f, 0.80f, 0f);
            aimCol.radius = 0.68f;
            aimCol.isTrigger = true;

            _brazierBodyCols[idx] = bodyCol;
            _brazierAimCols[idx] = aimCol;

            // Register BOTH aim sphere and pedestal collider with WorldInteractionService for shared
            // RaycastNonAlloc trigger-piercing, modal/document gating, and Mouse+KB + Controller WorldHoverMagnet parity.
            // Intentionally allow interacting with any already-spawned un-blackened brazier even if weather
            // is later changed away from Black Fog via Reddington Snowglobe.
            int capturedIdx = idx;
            Func<bool> canInteract = () =>
                !ExpansionSaveState.Current.BlackenedFlames[capturedIdx] &&
                _spawnedBraziers[capturedIdx] != null &&
                _spawnedBraziers[capturedIdx].activeInHierarchy;
            Action onClick = () => SnuffAndBlackenBrazier(capturedIdx);

            WorldInteractionService.Instance.Register(new DelegateWorldInteractable(
                targetCollider: aimCol,
                maxDistance: 4.8f,
                onClick: onClick,
                canInteract: canInteract,
                hoverCursorIndex: CursorArbitrator.CursorWorldHand,
                allowKeyE: true,
                priority: 3,
                occlusionTolerance: 0.14f,
                ignoreEnclosingSolid: true,
                ignoredColliders: new Collider[] { bodyCol }));

            WorldInteractionService.Instance.Register(new DelegateWorldInteractable(
                targetCollider: bodyCol,
                maxDistance: 4.8f,
                onClick: onClick,
                canInteract: canInteract,
                hoverCursorIndex: CursorArbitrator.CursorWorldHand,
                allowKeyE: true,
                priority: 2,
                occlusionTolerance: 0.14f,
                ignoreEnclosingSolid: true,
                ignoredColliders: new Collider[] { aimCol }));

            // Clone live vanilla Blue Prince Calm Fire ParticleSystem into the carved obsidian bowl
            // (strip PlayMakerFSMs & colliders, then tint obsidian-violet!)
            Transform liveFlame = TryCloneBlackFlameIntoBowl(root.transform);
            _brazierFlameCores[idx] = null;

            // Subtle dark-violet glow light (low intensity, no shadows)
            var lightGo = new GameObject("BrazierLight");
            lightGo.transform.SetParent(root.transform, false);
            lightGo.transform.localPosition = new Vector3(0f, 1.32f, 0f);
            var pt = lightGo.AddComponent<Light>();
            pt.type = LightType.Point;
            pt.color = ObsidianVioletGlow;
            pt.range = 6.0f;
            pt.intensity = 1.15f;
            pt.shadows = LightShadows.None;

            // Acoustic breadcrumb in dense Black Fog: low-pitched 3D brazier flame loop
            var torchClip = World.ExpansionAudioService.GetClip("torch loop");
            if (torchClip != null)
            {
                var aGo = new GameObject("CotR_BrazierFlameAudio");
                aGo.transform.SetParent(root.transform, false);
                aGo.transform.localPosition = new Vector3(0f, 1.0f, 0f);
                var src = aGo.AddComponent<AudioSource>();
                src.clip = torchClip;
                src.loop = true;
                src.playOnAwake = false;
                src.spatialBlend = 1.0f;
                World.ExpansionAudioService.ApplyZeroTail3DRolloff(src, 1.8f, 14.0f);
                src.volume = 0.26f;
                src.pitch = 0.82f;
                World.ExpansionAudioService.BindMixerGroup(src, World.MixerBus.BackgroundFx);
                src.Play();
            }

            _spawnedBraziers[idx] = root;

            ExpansionCore.DebugInfo($"[BlackFlamesController] Spawned sculpted Orindian Brazier [{idx}] ({Sites[idx].DisplayName}) at {floorPos} (parent={parent?.name ?? "root"}, liveFlame={liveFlame != null}).");
        }

        private Transform TryCloneBlackFlameIntoBowl(Transform brazierRoot)
        {
            try
            {
                // O(depth) lookup via ExpansionSceneCache.GetTerrainRoot() first so cloning works even while underground (when /TERRAIN is inactive)!
                Transform gasFlamesTf = null;
                var terrain = ExpansionSceneCache.GetTerrainRoot();
                if (terrain != null)
                    gasFlamesTf = terrain.transform.Find("_GAMEPLAY (terrain)/GAS FLAMES");
                if (gasFlamesTf == null)
                {
                    var gasFlamesRoot = GameObject.Find(GasFlamesRootPath);
                    if (gasFlamesRoot != null) gasFlamesTf = gasFlamesRoot.transform;
                }
                if (gasFlamesTf == null) return null;

                Transform srcFlame = gasFlamesTf.Find("Calm Fire Right (1)")
                    ?? GameBridge.FindDeep(gasFlamesTf, "Calm Fire Right (1)");
                if (srcFlame == null) return null;

                var cloneGo = Object.Instantiate(srcFlame.gameObject, brazierRoot, false);
                cloneGo.name = "CotR_BlackFlameParticles";
                cloneGo.transform.localPosition = new Vector3(0f, 0.94f, 0f);
                cloneGo.transform.localRotation = Quaternion.identity;
                cloneGo.transform.localScale = Vector3.one * 0.68f;

                // Strip any vanilla PlayMakerFSMs or colliders so the cloned flame never triggers GAS FLAMES scripts
                var fsms = cloneGo.GetComponentsInChildren<PlayMakerFSM>(true);
                for (int i = 0; i < fsms.Length; i++)
                    if (fsms[i] != null) Object.Destroy(fsms[i]);
                var cols = cloneGo.GetComponentsInChildren<Collider>(true);
                for (int i = 0; i < cols.Length; i++)
                    if (cols[i] != null) Object.Destroy(cols[i]);

                cloneGo.SetActive(true);
                ApplyObsidianFlameVisual(cloneGo.transform);

                var systems = cloneGo.GetComponentsInChildren<ParticleSystem>(true);
                for (int i = 0; i < systems.Length; i++)
                {
                    if (systems[i] != null)
                        systems[i].Play(true);
                }
                return cloneGo.transform;
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[BlackFlamesController] Live flame clone note: {ex.Message}");
                return null;
            }
        }

        private void UnregisterBrazierInteraction(int idx)
        {
            if (idx < 0 || idx >= 4) return;
            if (_brazierAimCols[idx] != null)
            {
                WorldInteractionService.Instance.Unregister(_brazierAimCols[idx]);
                _brazierAimCols[idx] = null;
            }
            if (_brazierBodyCols[idx] != null)
            {
                WorldInteractionService.Instance.Unregister(_brazierBodyCols[idx]);
                _brazierBodyCols[idx] = null;
            }
        }

        private void SnuffAndBlackenBrazier(int idx)
        {
            if (idx < 0 || idx >= 4) return;
            EnsureBlackenedFlamesArray();
            if (ExpansionSaveState.Current.BlackenedFlames[idx]) return;

            ExpansionSaveState.Current.BlackenedFlames[idx] = true;
            ExpansionSaveState.Save();

            Vector3 sfxPos = _spawnedBraziers[idx] != null ? _spawnedBraziers[idx].transform.position + Vector3.up * 0.95f : Vector3.zero;
            ExtinguishBrazierInPlace(idx);
            _nearbyBrazierIdx = -1;

            if (sfxPos != Vector3.zero)
                World.ExpansionAudioService.PlayOneShot3D("Gas Hiss", sfxPos, 0.65f, 0.78f, 18f, World.MixerBus.BackgroundFx);
            else
                World.ExpansionAudioService.PlayOneShot2D("Gas Hiss", 0.58f, 0.78f, World.MixerBus.BackgroundFx);
            World.ExpansionAudioService.PlayOneShot2D("Special Event A", 0.62f, 0.92f, World.MixerBus.Gameplay);

            // Immediately tint the corresponding exterior Blue Flame pitch Black
            _exteriorFlameBlackened[idx] = false;
            SyncExteriorBlackFlames();

            int count = CountBlackenedFlames();
            ExpansionCore.DebugInfo($"[BlackFlamesController] Blackened flame [{idx}] ({Sites[idx].DisplayName}) — {count}/4.");

            if (count >= 4 && !ExpansionSaveState.Current.OrindianCastleUnlocked)
            {
                ExpansionSaveState.Current.OrindianCastleUnlocked = true;
                ExpansionSaveState.Save();

                ExpansionCore.DebugInfo("[BlackFlamesController] All 4 flames blackened! OrindianCastleUnlocked = true.");
            }
        }

        private void ExtinguishBrazierInPlace(int idx)
        {
            var root = _spawnedBraziers[idx];
            if (root == null) return;

            var flameTf = root.transform.Find("CotR_BlackFlameParticles");
            if (flameTf != null)
            {
                var systems = flameTf.GetComponentsInChildren<ParticleSystem>(true);
                for (int i = 0; i < systems.Length; i++)
                    if (systems[i] != null) systems[i].Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                flameTf.gameObject.SetActive(false);
            }

            var lightTf = root.transform.Find("BrazierLight");
            if (lightTf != null) lightTf.gameObject.SetActive(false);

            var audioTf = root.transform.Find("CotR_BrazierFlameAudio");
            if (audioTf != null)
            {
                var src = audioTf.GetComponent<AudioSource>();
                if (src != null) src.Stop();
                audioTf.gameObject.SetActive(false);
            }

            // Disable aiming trigger sphere and unregister interactions while leaving the solid carved stone pedestal in place
            var aimSphere = root.GetComponent<SphereCollider>();
            if (aimSphere != null) aimSphere.enabled = false;
            UnregisterBrazierInteraction(idx);
            _brazierFlameCores[idx] = null;
        }

        private void DestroyBrazier(int idx)
        {
            UnregisterBrazierInteraction(idx);
            if (_spawnedBraziers[idx] != null)
            {
                Object.Destroy(_spawnedBraziers[idx]);
                _spawnedBraziers[idx] = null;
            }
            _brazierFlameCores[idx] = null;
        }

        // --------------------------------------------------------------------
        // Persistent Exterior Blue Flame Visual Blackening (Calm Fire Right 1..4)
        // --------------------------------------------------------------------
        private void SyncExteriorBlackFlames()
        {
            EnsureBlackenedFlamesArray();
            var flags = ExpansionSaveState.Current.BlackenedFlames;

            bool anyPending = false;
            for (int i = 0; i < 4; i++)
            {
                if (flags[i] && !_exteriorFlameBlackened[i])
                {
                    anyPending = true;
                    break;
                }
            }
            if (!anyPending) return;

            // Direct O(depth) lookup under /TERRAIN — zero Resources.FindObjectsOfTypeAll<Transform>() scans!
            var gasFlamesRoot = GameObject.Find(GasFlamesRootPath);
            if (gasFlamesRoot == null)
            {
                var terrain = ExpansionSceneCache.GetTerrainRoot();
                if (terrain != null)
                {
                    var found = terrain.transform.Find("_GAMEPLAY (terrain)/GAS FLAMES");
                    if (found != null) gasFlamesRoot = found.gameObject;
                }
            }
            if (gasFlamesRoot == null) return;

            for (int i = 0; i < 4; i++)
            {
                if (!flags[i] || _exteriorFlameBlackened[i]) continue;

                string exactName = $"Calm Fire Right ({i + 1})";
                var child = gasFlamesRoot.transform.Find(exactName) ?? GameBridge.FindDeep(gasFlamesRoot.transform, exactName);
                if (child == null) continue;

                ApplyObsidianFlameVisual(child);
                _exteriorFlameBlackened[i] = true;
                ExpansionCore.DebugInfo($"[BlackFlamesController] Applied persistent Black Flame tint to '{exactName}'.");
            }
        }

        private void ApplyObsidianFlameVisual(Transform flameRoot)
        {
            if (flameRoot == null) return;

            // 1. Tint Lights dark obsidian-violet
            var lights = flameRoot.GetComponentsInChildren<Light>(true);
            for (int i = 0; i < lights.Length; i++)
            {
                var l = lights[i];
                if (l == null) continue;
                l.color = ObsidianLightColor;
                l.intensity = Mathf.Min(l.intensity, 1.35f);
            }

            // 2. Tint ParticleSystems dark obsidian-violet
            try
            {
                var systems = flameRoot.GetComponentsInChildren<ParticleSystem>(true);
                for (int i = 0; i < systems.Length; i++)
                {
                    var ps = systems[i];
                    if (ps == null) continue;
                    var main = ps.main;
                    var grad = new Gradient();
                    grad.SetKeys(
                        new GradientColorKey[] { new GradientColorKey(ObsidianFlameCore, 0f), new GradientColorKey(new Color(0.14f, 0.05f, 0.22f, 1f), 1f) },
                        new GradientAlphaKey[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0.85f, 1f) });
                    main.startColor = new ParticleSystem.MinMaxGradient(grad);
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[BlackFlamesController] ParticleSystem tint note: {ex.Message}");
            }

            // 3. Tint Renderer / ParticleSystemRenderer materials dark obsidian-violet
            var renderers = flameRoot.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null) continue;
                var mats = r.sharedMaterials;
                if (mats == null || mats.Length == 0) continue;

                var replaced = new Material[mats.Length];
                for (int m = 0; m < mats.Length; m++)
                {
                    var src = mats[m];
                    if (src == null) continue;
                    int key = src.GetInstanceID();
                    if (!_blackFlameMatCache.TryGetValue(key, out var mat) || mat == null)
                    {
                        mat = new Material(src)
                        {
                            name = "CotR_BlackFlame_" + src.name,
                            hideFlags = HideFlags.DontUnloadUnusedAsset
                        };
                        if (mat.HasProperty("_Color")) mat.SetColor("_Color", ObsidianFlameCore);
                        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", ObsidianFlameCore);
                        if (mat.HasProperty("_TintColor")) mat.SetColor("_TintColor", ObsidianVioletGlow * 0.55f);
                        if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", ObsidianVioletGlow * 0.45f);
                        _blackFlameMatCache[key] = mat;
                    }
                    replaced[m] = mat;
                }
                r.sharedMaterials = replaced;
            }
        }

        // --------------------------------------------------------------------
        // Real Vanilla Cliff Elevator Ride Monitor & Sudden Chess-Level Drop
        // --------------------------------------------------------------------
        private void EvaluateB2DescentProximity()
        {
#if DEBUG
            _nearChessChamber = false;
#endif
            if (!ExpansionSaveState.Current.OrindianCastleUnlocked) return;
            if (OrindianCastleGrid.IsPlayerInOrindianCastle) return;

            var player = FindPlayer();
            if (player == null) return;
            Vector3 pPos = player.transform.position;

            // Lazily cache vanilla Cliff Elevator hierarchy via O(depth) /TERRAIN path (zero FindObjectsOfTypeAll scans!)
            if (_cachedCliffElevator == null && Time.unscaledTime >= _nextElevatorLookupTime)
            {
                _nextElevatorLookupTime = Time.unscaledTime + 4.0f;
                var elevGo = GameObject.Find(CliffElevatorPath);
                if (elevGo != null)
                {
                    _cachedCliffElevator = elevGo.transform;
                }
                else
                {
                    var terrain = ExpansionSceneCache.GetTerrainRoot();
                    if (terrain != null)
                    {
                        _cachedCliffElevator = terrain.transform.Find(
                            "SOUTH SECTOR/_CLIFF AREA/_CLIFF TO CULL/_GAMEPLAY/to bake POST elevator/Cliff Elevator");
                    }
                }
            }
            if (_cachedCliffElevator != null && !_elevatorChildrenResolved)
            {
                _elevatorChildrenResolved = true;
                _cachedInnerElev = _cachedCliffElevator.Find("Actual Elevator (to CULL)/Cliff Elevator")
                    ?? GameBridge.FindDeep(_cachedCliffElevator, "Actual Elevator (to CULL)");
                Transform cabRoot = _cachedInnerElev != null ? _cachedInnerElev : _cachedCliffElevator;
                if (cabRoot != null)
                {
                    _cachedElevatorLever = GameBridge.FindDeep(cabRoot, "LEVER");
                    if (_cachedElevatorLever != null)
                        _cachedLeverFsm = _cachedElevatorLever.GetComponent<PlayMakerFSM>();
                    _cachedElevatorLight = GameBridge.FindDeep(cabRoot, "Point Light");
                    _cachedElevatorDoor1 = GameBridge.FindDeep(cabRoot, "Door1");
                    _cachedElevatorDoor2 = GameBridge.FindDeep(cabRoot, "Door2");
                }
            }

#if DEBUG
            // Track if player is already standing inside the Chess Chamber (/UNDERGROUND/Candle Room)
            var gm = GridManager.Instance;
            if (gm != null && gm.LastRoom != null)
            {
                string rn = gm.LastRoom.name ?? "";
                if (rn.IndexOf("Candle Room", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    rn.IndexOf("Chess", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    _nearChessChamber = true;
                    return;
                }
            }

            if (_cachedChessChamber == null)
            {
                var crGo = ExpansionSceneCache.GetCandleRoom();
                if (crGo != null) _cachedChessChamber = crGo.transform;
            }
            if (_cachedChessChamber != null && _cachedChessChamber.gameObject.activeInHierarchy &&
                Vector3.Distance(pPos, _cachedChessChamber.position) <= 13.0f)
            {
                _nearChessChamber = true;
            }
#endif
        }

        private void ResetElevatorRideTracking(bool restorePrePausedLeverFsm = true)
        {
            if (restorePrePausedLeverFsm && _prePausedLeverFsm != null)
            {
                _prePausedLeverFsm.enabled = true;
                _prePausedLeverFsm = null;
            }
            _prePausedLeverAt = 0f;
            _elevRideTracking = false;
            _elevWasDescending = false;
            _elevPeakY = 0f;
            _elevLastY = 0f;
            _elevLastTrackTime = 0f;
            _elevOuterStartY = 0f;
            _elevInnerStartY = 0f;
        }

        /// <summary>
        /// Piggybacks cleanly on Blue Prince's real vanilla Cliff Elevator ride:
        /// - Never hijacks clicking the elevator lever at the top.
        /// - Watches the real cab's live Y position while the player rides down inside it.
        /// - Pre-pauses the LEVER PlayMakerFSM during State 3 (~2.2m above the Chess landing, well BEFORE
        ///   Wait(10s) transitions to DARE CHECK -> Doors Open Back Up) while vanilla State 2's DOTween
        ///   continues smoothly gliding the cab to localY = 36.40 with Door1/Door2 100% sealed shut.
        /// - Once the cab reaches the Chess landing, holds a tense false-stop beat and triggers the sudden
        ///   screeching drop straight down to B2!
        /// </summary>
        private void MonitorVanillaCliffElevatorRide()
        {
            if (!ExpansionSaveState.Current.OrindianCastleUnlocked || OrindianCastleGrid.IsPlayerInOrindianCastle)
            {
                if (_elevRideTracking || _prePausedLeverFsm != null) ResetElevatorRideTracking();
                return;
            }

            float now = Time.unscaledTime;
            if (now < _elevRetriggerBlockedUntil)
            {
                if (_elevRideTracking || _prePausedLeverFsm != null) ResetElevatorRideTracking();
                return;
            }

            if (_cachedCliffElevator == null) return;
            var player = FindPlayer();
            if (player == null) return;

            // Physical center of the Art-Deco cab (Point Light is dead-center of the cab; LEVER sits ~0.95m South)
            Vector3 cabCenter;
            if (_cachedElevatorLight != null)
                cabCenter = _cachedElevatorLight.position;
            else if (_cachedElevatorLever != null)
                cabCenter = _cachedElevatorLever.position + new Vector3(0f, 0.7f, 0.95f);
            else
                cabCenter = _cachedCliffElevator.position;

            Vector3 pPos = player.transform.position;
            float dx = pPos.x - cabCenter.x;
            float dz = pPos.z - cabCenter.z;
            float xzSq = dx * dx + dz * dz;
            float dyPlayer = Mathf.Abs(pPos.y - cabCenter.y);

            bool insideCab = xzSq <= (2.65f * 2.65f) && dyPlayer <= 3.1f;
            if (!insideCab)
            {
                if (_elevRideTracking || _prePausedLeverFsm != null) ResetElevatorRideTracking();
                return;
            }

            float cabY = _cachedElevatorLever != null ? _cachedElevatorLever.position.y : cabCenter.y;
            if (!_elevRideTracking)
            {
                _elevRideTracking = true;
                _elevWasDescending = false;
                _elevPeakY = cabY;
                _elevLastY = cabY;
                _elevLastTrackTime = now;
                _elevOuterStartY = _cachedCliffElevator.position.y;
                _elevInnerStartY = _cachedInnerElev != null ? _cachedInnerElev.position.y : _elevOuterStartY;
                return;
            }

            float dt = now - _elevLastTrackTime;
            if (dt < 0.025f) return;

            if (cabY > _elevPeakY) _elevPeakY = cabY;
            float vy = (cabY - _elevLastY) / dt;
            float totalDrop = _elevPeakY - cabY;

            _elevLastY = cabY;
            _elevLastTrackTime = now;

            bool hasLandingGap = TryGetCabHeightAboveChessLanding(out float gapAboveLanding);

            // CRITICAL (prevents doors twitching open then slamming shut):
            // Vanilla LEVER FSM runs State 2 (DotweenMoveTransformTo 17s + Wait 7s) -> State 3 (SendEvent "activate" + Wait 10s)
            // -> DARE CHECK -> Doors Open Back Up (DotweenRotateTransformTo Door1 +100 deg + door open SFX).
            // Because Wait(7s)+Wait(10s) can expire slightly BEFORE the DOTween finishes its final ~0.5m ease-out,
            // we pre-pause LEVER FSM as soon as the descending cab is <= 2.2m above Chess level (safely inside State 3
            // AFTER SendEvent("activate") has fired at ~7.7m up, and ~2s BEFORE Doors Open Back Up can trigger).
            // DOTween runs independently of PlayMakerFSM, so the cab keeps gliding smoothly down to localY = 36.40
            // with Door1 & Door2 100% sealed shut!
            if (_elevWasDescending && totalDrop >= 5.0f && _prePausedLeverFsm == null && _cachedLeverFsm != null && _cachedLeverFsm.enabled)
            {
                string leverSt = _cachedLeverFsm.ActiveStateName ?? "";
                bool approachingDoorOpen =
                    (hasLandingGap && gapAboveLanding <= 2.2f && gapAboveLanding >= -1.5f) ||
                    string.Equals(leverSt, "DARE CHECK", StringComparison.Ordinal);
                if (approachingDoorOpen)
                {
                    if (!_hasCachedClosedDoors)
                    {
                        if (_cachedElevatorDoor1 != null)
                        {
                            _cachedDoor1ClosedLocal = _cachedElevatorDoor1.localPosition;
                            _cachedDoor1ClosedRot = _cachedElevatorDoor1.localRotation;
                        }
                        if (_cachedElevatorDoor2 != null)
                        {
                            _cachedDoor2ClosedLocal = _cachedElevatorDoor2.localPosition;
                            _cachedDoor2ClosedRot = _cachedElevatorDoor2.localRotation;
                        }
                        _hasCachedClosedDoors = (_cachedElevatorDoor1 != null || _cachedElevatorDoor2 != null);
                    }
                    _cachedLeverFsm.enabled = false;
                    _prePausedLeverFsm = _cachedLeverFsm;
                    _prePausedLeverAt = now;
                    ExpansionCore.DebugInfo(
                        $"[BlackFlamesController] Pre-paused LEVER FSM in '{leverSt}' at gap={gapAboveLanding:F2}m so doors stay 100% sealed.");
                }
            }

            // Fire the sudden drop right as the cab smoothly settles flush on the Chess landing
            // (with a safety fallback timeout in case DOTween ever stalls while pre-paused).
            bool prePauseTimedOut = _prePausedLeverFsm != null && (now - _prePausedLeverAt) >= 3.2f;
            bool atChessLanding = hasLandingGap
                ? ((gapAboveLanding <= 0.12f && gapAboveLanding >= -1.5f) ||
                   (gapAboveLanding <= 0.35f && Mathf.Abs(vy) < 0.04f) ||
                   prePauseTimedOut)
                : (totalDrop >= 10.0f && Mathf.Abs(vy) < 0.08f);

            if (_elevWasDescending && totalDrop >= 5.0f && atChessLanding)
            {
                var handoffFsm = _prePausedLeverFsm;
                _prePausedLeverFsm = null;
                ResetElevatorRideTracking(restorePrePausedLeverFsm: false);
                BeginSuddenElevatorDrop(player, cabCenter, withElevCab: true, prePausedLeverFsm: handoffFsm);
                return;
            }

            if (vy < -0.22f)
            {
                _elevWasDescending = true;

                // Record exact closed Door1/Door2 local positions & hinge rotations while mid-descent (doors guaranteed 100% shut!)
                if (totalDrop >= 1.5f && !_hasCachedClosedDoors)
                {
                    if (_cachedElevatorDoor1 != null)
                    {
                        _cachedDoor1ClosedLocal = _cachedElevatorDoor1.localPosition;
                        _cachedDoor1ClosedRot = _cachedElevatorDoor1.localRotation;
                    }
                    if (_cachedElevatorDoor2 != null)
                    {
                        _cachedDoor2ClosedLocal = _cachedElevatorDoor2.localPosition;
                        _cachedDoor2ClosedRot = _cachedElevatorDoor2.localRotation;
                    }
                    _hasCachedClosedDoors = (_cachedElevatorDoor1 != null || _cachedElevatorDoor2 != null);
                }

                // Begin off-thread 4MB OBJ parse + time-sliced inactive B2 staging as soon as elevator starts descending!
                if (totalDrop >= 0.8f)
                    OrindianCastleGrid.BeginStagedPreload(_cachedInnerElev ?? _cachedCliffElevator);
                return;
            }
            else if (vy > 0.25f)
            {
                // Player is riding UP instead of down
                _elevWasDescending = false;
            }
        }

        private void BeginSuddenElevatorDrop(GameObject player, Vector3 cabCenter, bool withElevCab, PlayMakerFSM prePausedLeverFsm = null)
        {
            if (_cinematicActive) return;

            if (player == null)
            {
                if (prePausedLeverFsm != null) prePausedLeverFsm.enabled = true;
                OrindianCastleGrid.EnterOrindianCastle(new Vector3(35.0f, 1.15f, 12.2f));
                return;
            }

            // Reparent FPS Home back to /__SYSTEM BEFORE kicking off any fallback B2 preload or moving
            // _cachedCliffElevator so FPS Home is never cloned into B2, never double-moved, and never disabled
            // when _CLIFF TO CULL turns off during B2 isolation.
            B2WorldIsolator.RestoreFpsHomeParent();

            // Kick off (or continue) off-thread B2 preload during the drop (zero hitch even for [V] shortcut!)
            OrindianCastleGrid.BeginStagedPreload(_cachedInnerElev ?? _cachedCliffElevator);

            _cinematicReturnPos = player.transform.position;
            _cinematicCabCenterStart = withElevCab ? cabCenter : player.transform.position;
            _cinematicPlayerStartY = player.transform.position.y;
            _cinematicElapsed = withElevCab ? 0f : FalseStopHoldSeconds;
            _cinematicPostWarpElapsed = 0f;
            _cinematicDropAudioPlayed = false;
            _cinematicDropGeometryCleared = false;
            _cinematicWarped = false;
            _cinematicHasSavedCamClear = false;
            _cinematicActive = true;

            // Temporarily pause `/MESH SAFETY NET` (Y in [-56.77, -41.09]) so plunging down the shaft from
            // the Chess level (already at Y ~ -22..-28) NEVER triggers the out-of-bounds fall-through kill!
            _disabledSafetyNetCols.Clear();
            var safetyNet = GameObject.Find("/MESH SAFETY NET") ?? GameBridge.FindSceneObject("MESH SAFETY NET");
            if (safetyNet != null)
            {
                var netCols = safetyNet.GetComponentsInChildren<Collider>(true);
                for (int i = 0; i < netCols.Length; i++)
                {
                    if (netCols[i] != null && netCols[i].enabled)
                    {
                        netCols[i].enabled = false;
                        _disabledSafetyNetCols.Add(netCols[i]);
                    }
                }
            }

            // Determine which elevator transform actually animates vertically.
            // Vanilla LEVER FSM's DotweenMoveTransformTo animates outer _cachedCliffElevator (localY 53.84 -> 36.40);
            // _cachedInnerElev is a child with localPosition = Vector3.zero, so its world delta always equals outerDelta!
            _cinematicMovedElev = null;
            _disabledElevFsms.Clear();
            if (prePausedLeverFsm != null)
                _disabledElevFsms.Add(prePausedLeverFsm);
            _disabledElevAnimators.Clear();
            _cinematicPlayerRelOffset = Vector3.zero;
            if (withElevCab && _cachedCliffElevator != null)
            {
                // Reparent FPS Home back to /__SYSTEM first so moving _cachedCliffElevator doesn't double-move
                // the player and deactivating _CLIFF TO CULL during B2 isolation can never disable FPS Home!
                B2WorldIsolator.RestoreFpsHomeParent();

                _cinematicMovedElev = _cachedCliffElevator;
                if (_cachedInnerElev != null)
                    _cachedInnerElev.localPosition = Vector3.zero;
                _cinematicElevStart = _cinematicMovedElev.position;

                // Pause ALL vanilla elevator PlayMakerFSMs & Animators and kill any residual ease-out DOTween
                // on BOTH outer and inner elevator transforms so:
                // 1) Door1/Door2 NEVER start swinging open before the drop!
                // 2) No DOTween/Animator/FSM fights our analytical drop position -> cab & player fall in 100% lockstep!
                // CRITICAL: Keep FirstPersonController ENABLED so the player has full 360 camera look!
                var fsms = _cachedCliffElevator.GetComponentsInChildren<PlayMakerFSM>(true);
                for (int i = 0; i < fsms.Length; i++)
                {
                    var fsm = fsms[i];
                    if (fsm != null && fsm.enabled)
                    {
                        fsm.enabled = false;
                        _disabledElevFsms.Add(fsm);
                    }
                }
                var anims = _cachedCliffElevator.GetComponentsInChildren<Animator>(true);
                for (int i = 0; i < anims.Length; i++)
                {
                    var anim = anims[i];
                    if (anim != null && anim.enabled)
                    {
                        anim.enabled = false;
                        _disabledElevAnimators.Add(anim);
                    }
                }
                try
                {
                    Il2CppDG.Tweening.DOTween.Kill(_cachedCliffElevator, false);
                    if (_cachedInnerElev != null) Il2CppDG.Tweening.DOTween.Kill(_cachedInnerElev, false);
                    if (_cachedElevatorDoor1 != null) Il2CppDG.Tweening.DOTween.Kill(_cachedElevatorDoor1, false);
                    if (_cachedElevatorDoor2 != null) Il2CppDG.Tweening.DOTween.Kill(_cachedElevatorDoor2, false);
                }
                catch { }

                // Pin doors at their exact mid-descent closed pose (already 100% closed since LEVER FSM was pre-paused)
                if (_hasCachedClosedDoors)
                {
                    if (_cachedElevatorDoor1 != null)
                    {
                        _cachedElevatorDoor1.localPosition = _cachedDoor1ClosedLocal;
                        _cachedElevatorDoor1.localRotation = _cachedDoor1ClosedRot;
                    }
                    if (_cachedElevatorDoor2 != null)
                    {
                        _cachedElevatorDoor2.localPosition = _cachedDoor2ClosedLocal;
                        _cachedElevatorDoor2.localRotation = _cachedDoor2ClosedRot;
                    }
                }

                // Pre-build & spawn the dark subterranean lower shaft extension strictly below floor level (Y <= -24.85)
                // and pre-warm the landing cutout mesh so the actual plunge transition has zero frame hitch!
                SpawnLowerShaftExtension();

                // Capture exact cab-to-player offset (gently clamped inside cab bounds) for 0.000m lockstep descent!
                Vector3 rel = player.transform.position - _cinematicElevStart;
                Vector2 relFromCenter = new Vector2(
                    player.transform.position.x - _cinematicCabCenterStart.x,
                    player.transform.position.z - _cinematicCabCenterStart.z);
                if (relFromCenter.sqrMagnitude > 0.58f * 0.58f)
                {
                    Vector2 clamped = relFromCenter.normalized * 0.58f;
                    rel.x += (clamped.x - relFromCenter.x);
                    rel.z += (clamped.y - relFromCenter.y);
                }
                _cinematicPlayerRelOffset = rel;
            }

            _cinematicCc = player.GetComponent<CharacterController>();
            _cinematicFpc = player.GetComponent<FirstPersonController>();
            _cinematicHasSavedGravity = false;
            if (_cinematicFpc != null)
            {
                _cinematicSavedGravity = _cinematicFpc.m_GravityMultiplier;
                _cinematicHasSavedGravity = true;
                _cinematicFpc.m_GravityMultiplier = 0f;
                _cinematicFpc.m_MoveDir = Vector3.zero;
            }
            // Keep CharacterController disabled for the entire lockstep drop so FirstPersonController.FixedUpdate()
            // cannot nudge or bounce the player independently of the falling cab, while FirstPersonController.Update()
            // still runs RotateView() for 100% free 360 camera look!
            if (_cinematicCc != null) _cinematicCc.enabled = false;

            if (!withElevCab)
            {
                _cinematicDropAudioPlayed = true;
                PlayProceduralElevatorDropAudio();
            }

            ExpansionCore.DebugInfo(
                $"[BlackFlamesController] Intercepted Chess-level arrival at Y={_cinematicPlayerStartY:F2} (leverState={_cachedLeverFsm?.ActiveStateName ?? "?"}) " +
                $"with doors sealed (prePaused={prePausedLeverFsm != null}; free 360 look active)!");
        }

        private void TickElevatorCinematic()
        {
            var player = FindPlayer();
            if (player == null)
            {
                AbortElevatorCinematic();
                return;
            }

            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            _cinematicElapsed += dt;
            float t = _cinematicElapsed;

            // Phase 0 (0.00 -> 0.36s): Tense silent false-stop at Chess level with doors SEALED SHUT!
            // Phase 1 (0.36 -> 2.24s): Brake SNAP & accelerating screeching drop in exact cab+player lockstep!
            //                          FirstPersonController stays ENABLED -> full 360 camera look!
            // Phase 2 (1.41 -> 2.24s): Fade to pitch black right at the heavy cavernous impact.
            // Phase 3 (2.28 -> 2.91s): Under pitch black: restore vanilla Cliff Elevator flush on Chess landing +
            //                          restore landing mesh + FSMs + Animators, warp player into cloned B2 elevator!
            // Phase 4 (2.91 -> 4.26s): Silent atmospheric fade-in facing North toward the Orindian Castle (show, don't tell!).
            if (!_cinematicWarped)
            {
                if (_cinematicFpc != null)
                    _cinematicFpc.m_MoveDir = Vector3.zero;

                // Keep doors pinned shut (position + hinge rotation) throughout false-stop and drop
                if (_hasCachedClosedDoors)
                {
                    if (_cachedElevatorDoor1 != null)
                    {
                        _cachedElevatorDoor1.localPosition = _cachedDoor1ClosedLocal;
                        _cachedElevatorDoor1.localRotation = _cachedDoor1ClosedRot;
                    }
                    if (_cachedElevatorDoor2 != null)
                    {
                        _cachedElevatorDoor2.localPosition = _cachedDoor2ClosedLocal;
                        _cachedElevatorDoor2.localRotation = _cachedDoor2ClosedRot;
                    }
                }

                float fallT = t - FalseStopHoldSeconds;
                if (fallT < 0f)
                {
                    // Silent false-stop tension beat: cab & player hold completely still
                    if (_cinematicMovedElev != null)
                    {
                        _cinematicMovedElev.position = _cinematicElevStart;
                        player.transform.position = _cinematicElevStart + _cinematicPlayerRelOffset;
                    }
                    return;
                }

                if (!_cinematicDropGeometryCleared)
                {
                    _cinematicDropGeometryCleared = true;
                    if (_cinematicMovedElev != null)
                        HideElevatorLandingPadOnly();

                    // Switch camera clear flags to pitch-dark subterranean abyss during the plunge so
                    // daytime skybox can never leak through the lower shaft while cliff rock renderers are hidden.
                    var mainCam = ExpansionSceneCache.GetFirstPersonCamera();
                    if (mainCam != null && !_cinematicHasSavedCamClear)
                    {
                        _cinematicSavedCamClearFlags = mainCam.clearFlags;
                        _cinematicSavedCamBgColor = mainCam.backgroundColor;
                        _cinematicHasSavedCamClear = true;
                        mainCam.clearFlags = CameraClearFlags.SolidColor;
                        mainCam.backgroundColor = new Color(0.008f, 0.012f, 0.022f, 1f);
                    }
                }

                if (!_cinematicDropAudioPlayed)
                {
                    _cinematicDropAudioPlayed = true;
                    PlayProceduralElevatorDropAudio();
                }

                float dropY = -(3.5f * fallT + 6.9f * fallT * fallT);
                float amp = Mathf.Lerp(0.016f, 0.042f, Mathf.Clamp01(fallT / 1.55f));
                Vector3 cabShudder = new Vector3(
                    Mathf.Sin(fallT * 68f) * amp,
                    0f,
                    Mathf.Cos(fallT * 57f + 0.9f) * amp);

                if (_cinematicMovedElev != null)
                {
                    Vector3 targetElevPos = _cinematicElevStart + new Vector3(0f, dropY, 0f) + cabShudder;
                    _cinematicMovedElev.position = targetElevPos;
                    // Exact sub-millimeter lockstep with the falling cab!
                    player.transform.position = targetElevPos + _cinematicPlayerRelOffset;
                }
                else
                {
                    Vector3 p = player.transform.position;
                    p.y = _cinematicPlayerStartY + dropY;
                    player.transform.position = p;
                }
                Physics.SyncTransforms();

                if (fallT >= 1.05f)
                {
                    float fade = Mathf.Clamp01((fallT - 1.05f) / 0.82f);
                    NativeBlueprintUi.SetScreenCurtain(fade);
                }

                if (fallT >= 1.92f)
                {
                    NativeBlueprintUi.SetScreenCurtain(1f);

                    // Hold pitch black seamlessly until async off-thread preload finishes (usually already done!)
                    if (!OrindianCastleGrid.IsPreloadComplete)
                    {
                        OrindianCastleGrid.PumpPreloadStep();
                        return;
                    }

                    RestoreVanillaCliffElevator();
                    RestoreFpcGravity();
                    if (_cinematicCc != null) _cinematicCc.enabled = true;

                    // CRITICAL (under 100% opaque black curtain): restore the true vanilla FirstPersonCharacter
                    // camera clearFlags/backgroundColor BEFORE EnterOrindianCastle -> MountHollyManorZone.EnterIsolation()
                    // snapshots the camera! Otherwise MountHollyManorZone snapshots our temporary plunge solid-black
                    // backgroundColor (0.008, 0.012, 0.022, 1.0) instead of vanilla (0.192, 0.302, 0.475, 0.020)
                    // and permanently corrupts the camera color upon returning from B2.
                    RestoreCameraClearForSnapshot();

                    // Isolate vanilla Manor/Terrain/Underground, activate B2, and warp player into cloned elevator cab facing North (0 deg)!
                    OrindianCastleGrid.EnterOrindianCastle(_cinematicReturnPos, keepFrozenUntilFade: false);

                    // Player is now safely at Y = -24.85 (16m ABOVE /MESH SAFETY NET) -> safe to restore safety net!
                    RestoreSafetyNetColliders();
                    _cinematicWarped = true;
                    _cinematicPostWarpElapsed = 0f;
                }
                return;
            }

            _cinematicPostWarpElapsed += dt;

            // Hold pitch black briefly while impact echoes die down (0.00 -> 0.63s post-warp)
            if (_cinematicPostWarpElapsed < 0.63f)
            {
                NativeBlueprintUi.SetScreenCurtain(1f);
                return;
            }

            float fadeOut = 1f - Mathf.Clamp01((_cinematicPostWarpElapsed - 0.63f) / 1.35f);
            NativeBlueprintUi.SetScreenCurtain(fadeOut);

            if (_cinematicPostWarpElapsed >= 2.03f)
            {
                FinishElevatorCinematic();
            }
        }

        private void HideElevatorLandingPadOnly()
        {
            _swappedLandingMeshes.Clear();
            _disabledDropRenderers.Clear();
            _disabledShaftFloorCol = null;

            try
            {
                var floorColGo = GameObject.Find(ShaftFloorColliderPath);
                if (floorColGo != null)
                {
                    var col = floorColGo.GetComponent<Collider>();
                    if (col != null && col.enabled)
                    {
                        col.enabled = false;
                        _disabledShaftFloorCol = col;
                    }
                }

                // Cut ALL triangles (both horizontal landing floor AND vertical pit curb) directly beneath
                // the elevator footprint on Cliff Elevator shaft in world space, leaving the upper shaft
                // beams, stairs, and Gas Joint doorway threshold 100% intact.
                SwapLandingCutoutMesh(ShaftMeshPath);

                // Hide exterior cliff rock renderers (Cliff CLIFF fake swap / real / swap 2) whose rock ledges
                // and sloped cliff faces cut straight through the drop shaft column at Y = -25..-48!
                // Disable ONLY MeshRenderer.enabled (never SetActive(false), since Cliff Elevator shaft is a child!).
                DisableRendererTemporarily(CliffFakeSwapPath);
                DisableRendererTemporarily(CliffSwap2Path);
                DisableRendererTemporarily(CliffRealPath);
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[BlackFlamesController] HideElevatorLandingPadOnly note: {ex.Message}");
            }
        }

        private void DisableRendererTemporarily(string scenePath)
        {
            var go = GameObject.Find(scenePath);
            if (go == null) return;
            var mr = go.GetComponent<Renderer>();
            if (mr != null && mr.enabled)
            {
                mr.enabled = false;
                _disabledDropRenderers.Add(mr);
            }
        }

        private void SwapLandingCutoutMesh(string scenePath)
        {
            var go = GameObject.Find(scenePath);
            if (go == null) return;
            var mf = go.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) return;
            var orig = mf.sharedMesh;
            if (!orig.isReadable) return;

            int key = orig.GetInstanceID();
            if (!_landingCutoutMeshCache.TryGetValue(key, out var cutout) || cutout == null)
            {
                cutout = BuildMeshWithoutElevatorLanding(orig, go.transform.localToWorldMatrix);
                if (cutout == null) return;
                _landingCutoutMeshCache[key] = cutout;
            }

            mf.sharedMesh = cutout;
            _swappedLandingMeshes.Add((mf, orig));
        }

        private static Mesh BuildMeshWithoutElevatorLanding(Mesh src, Matrix4x4 localToWorld)
        {
            var verts = src.vertices;
            var tris = src.triangles;
            if (verts == null || tris == null || tris.Length < 3) return null;

            var kept = new List<int>(tris.Length);
            for (int i = 0; i + 2 < tris.Length; i += 3)
            {
                int i0 = tris[i];
                int i1 = tris[i + 1];
                int i2 = tris[i + 2];
                Vector3 w0 = localToWorld.MultiplyPoint3x4(verts[i0]);
                Vector3 w1 = localToWorld.MultiplyPoint3x4(verts[i1]);
                Vector3 w2 = localToWorld.MultiplyPoint3x4(verts[i2]);

                float maxY = Mathf.Max(w0.y, Mathf.Max(w1.y, w2.y));
                if (maxY <= -24.10f)
                {
                    float cx = (w0.x + w1.x + w2.x) * (1f / 3f);
                    float cz = (w0.z + w1.z + w2.z) * (1f / 3f);

                    // World-space shaft drop column directly under the elevator footprint
                    // (removes both horizontal floor slab AND vertical pit curb/apron while keeping
                    // upper shaft walls, stairs, and outer perimeter beams 100% intact).
                    if (cx >= 54.4f && cx <= 59.4f && cz >= -52.5f && cz <= -47.2f)
                        continue;
                }

                kept.Add(i0);
                kept.Add(i1);
                kept.Add(i2);
            }

            if (kept.Count == tris.Length) return null;

            var clone = new Mesh
            {
                name = src.name + "_NoLandingCutout",
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            clone.vertices = verts;
            var normals = src.normals;
            if (normals != null && normals.Length == verts.Length) clone.normals = normals;
            var uvs = src.uv;
            if (uvs != null && uvs.Length == verts.Length) clone.uv = uvs;
            var uv2 = src.uv2;
            if (uv2 != null && uv2.Length == verts.Length) clone.uv2 = uv2;
            var tangents = src.tangents;
            if (tangents != null && tangents.Length == verts.Length) clone.tangents = tangents;
            var colors = src.colors;
            if (colors != null && colors.Length == verts.Length) clone.colors = colors;
            clone.triangles = kept.ToArray();
            clone.bounds = src.bounds;
            return clone;
        }

        private void SpawnLowerShaftExtension()
        {
            DestroyLowerShaftExtension();
            try
            {
                if (_cachedLowerShaftWallMesh == null)
                    _cachedLowerShaftWallMesh = BuildLowerShaftWallMesh(sides: 8, radius: 2.65f, depth: 42.0f);
                if (_cachedLowerShaftRibMesh == null)
                    _cachedLowerShaftRibMesh = BuildLowerShaftRibsMesh(sides: 8, outerRadius: 2.64f, innerRadius: 2.46f, depth: 42.0f, ribSpacing: 3.5f, ribHeight: 0.26f);

                if (_cachedLowerShaftWallMat == null)
                {
                    var std = Shader.Find("Standard");
                    if (std != null)
                    {
                        _cachedLowerShaftWallMat = new Material(std)
                        {
                            name = "CotR_LowerShaftStoneMat",
                            hideFlags = HideFlags.DontUnloadUnusedAsset
                        };
                        _cachedLowerShaftWallMat.SetColor("_Color", new Color(0.065f, 0.072f, 0.088f, 1f));
                        if (_cachedLowerShaftWallMat.HasProperty("_Glossiness")) _cachedLowerShaftWallMat.SetFloat("_Glossiness", 0.05f);
                        if (_cachedLowerShaftWallMat.HasProperty("_Metallic")) _cachedLowerShaftWallMat.SetFloat("_Metallic", 0.0f);
                    }
                }
                if (_cachedLowerShaftRibMat == null)
                {
                    var std = Shader.Find("Standard");
                    if (std != null)
                    {
                        _cachedLowerShaftRibMat = new Material(std)
                        {
                            name = "CotR_LowerShaftIronRibMat",
                            hideFlags = HideFlags.DontUnloadUnusedAsset
                        };
                        _cachedLowerShaftRibMat.SetColor("_Color", new Color(0.028f, 0.032f, 0.042f, 1f));
                        if (_cachedLowerShaftRibMat.HasProperty("_Glossiness")) _cachedLowerShaftRibMat.SetFloat("_Glossiness", 0.12f);
                        if (_cachedLowerShaftRibMat.HasProperty("_Metallic")) _cachedLowerShaftRibMat.SetFloat("_Metallic", 0.15f);
                    }
                }

                var root = new GameObject("CotR_LowerShaftExtension");
                // Center dead on the Cliff Elevator cab axis (56.94, -49.62), top strictly below Chess floor (-24.64)
                root.transform.position = new Vector3(56.94f, -24.85f, -49.62f);
                root.transform.rotation = Quaternion.Euler(0f, 22.5f, 0f);
                // Put on Layer 11 (Light Layer 1, same layer as cab Point Light) so the cab's warm lamp
                // illuminates the dark stone shaft & rushing iron ribs right outside the glass windows!
                root.layer = 11;

                var wallGo = new GameObject("ShaftWall");
                wallGo.transform.SetParent(root.transform, false);
                wallGo.layer = 11;
                var wallMf = wallGo.AddComponent<MeshFilter>();
                wallMf.sharedMesh = _cachedLowerShaftWallMesh;
                var wallMr = wallGo.AddComponent<MeshRenderer>();
                if (_cachedLowerShaftWallMat != null) wallMr.sharedMaterial = _cachedLowerShaftWallMat;
                wallMr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                wallMr.receiveShadows = false;

                var ribGo = new GameObject("ShaftRibs");
                ribGo.transform.SetParent(root.transform, false);
                ribGo.layer = 11;
                var ribMf = ribGo.AddComponent<MeshFilter>();
                ribMf.sharedMesh = _cachedLowerShaftRibMesh;
                var ribMr = ribGo.AddComponent<MeshRenderer>();
                if (_cachedLowerShaftRibMat != null) ribMr.sharedMaterial = _cachedLowerShaftRibMat;
                ribMr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                ribMr.receiveShadows = false;

                _lowerShaftExtensionGo = root;
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[BlackFlamesController] SpawnLowerShaftExtension note: {ex.Message}");
            }
        }

        private void DestroyLowerShaftExtension()
        {
            if (_lowerShaftExtensionGo != null)
            {
                Object.Destroy(_lowerShaftExtensionGo);
                _lowerShaftExtensionGo = null;
            }
        }

        private static Mesh BuildLowerShaftWallMesh(int sides, float radius, float depth)
        {
            var verts = new List<Vector3>(sides * 4 + sides + 1);
            var norms = new List<Vector3>(sides * 4 + sides + 1);
            var tris = new List<int>(sides * 9);

            for (int i = 0; i < sides; i++)
            {
                float a0 = (i / (float)sides) * Mathf.PI * 2f;
                float a1 = ((i + 1) / (float)sides) * Mathf.PI * 2f;
                float x0 = Mathf.Cos(a0) * radius;
                float z0 = Mathf.Sin(a0) * radius;
                float x1 = Mathf.Cos(a1) * radius;
                float z1 = Mathf.Sin(a1) * radius;

                Vector3 n = new Vector3(-(x0 + x1), 0f, -(z0 + z1)).normalized;
                int baseIdx = verts.Count;
                verts.Add(new Vector3(x0, 0f, z0));
                verts.Add(new Vector3(x1, 0f, z1));
                verts.Add(new Vector3(x1, -depth, z1));
                verts.Add(new Vector3(x0, -depth, z0));
                norms.Add(n);
                norms.Add(n);
                norms.Add(n);
                norms.Add(n);

                // Inward-facing winding (visible from inside the shaft tube)
                tris.Add(baseIdx + 0);
                tris.Add(baseIdx + 2);
                tris.Add(baseIdx + 1);
                tris.Add(baseIdx + 0);
                tris.Add(baseIdx + 3);
                tris.Add(baseIdx + 2);
            }

            // Solid bottom abyss cap at y = -depth (upward-facing normal)
            int centerIdx = verts.Count;
            verts.Add(new Vector3(0f, -depth, 0f));
            norms.Add(Vector3.up);
            for (int i = 0; i < sides; i++)
            {
                float a = (i / (float)sides) * Mathf.PI * 2f;
                verts.Add(new Vector3(Mathf.Cos(a) * radius, -depth, Mathf.Sin(a) * radius));
                norms.Add(Vector3.up);
            }
            for (int i = 0; i < sides; i++)
            {
                int v0 = centerIdx + 1 + i;
                int v1 = centerIdx + 1 + ((i + 1) % sides);
                tris.Add(centerIdx);
                tris.Add(v1);
                tris.Add(v0);
            }

            var mesh = new Mesh
            {
                name = "CotR_LowerShaftWallMesh",
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            mesh.vertices = verts.ToArray();
            mesh.normals = norms.ToArray();
            mesh.triangles = tris.ToArray();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh BuildLowerShaftRibsMesh(int sides, float outerRadius, float innerRadius, float depth, float ribSpacing, float ribHeight)
        {
            var verts = new List<Vector3>();
            var norms = new List<Vector3>();
            var tris = new List<int>();

            float halfH = ribHeight * 0.5f;
            for (float y = -2.2f; y > -depth + 1.0f; y -= ribSpacing)
            {
                float yTop = y + halfH;
                float yBot = y - halfH;
                for (int i = 0; i < sides; i++)
                {
                    float a0 = (i / (float)sides) * Mathf.PI * 2f;
                    float a1 = ((i + 1) / (float)sides) * Mathf.PI * 2f;
                    float c0 = Mathf.Cos(a0), s0 = Mathf.Sin(a0);
                    float c1 = Mathf.Cos(a1), s1 = Mathf.Sin(a1);

                    Vector3 inN = new Vector3(-(c0 + c1), 0f, -(s0 + s1)).normalized;

                    // Inner vertical face of collar rib
                    AddQuad(verts, norms, tris,
                        new Vector3(c0 * innerRadius, yTop, s0 * innerRadius),
                        new Vector3(c1 * innerRadius, yTop, s1 * innerRadius),
                        new Vector3(c1 * innerRadius, yBot, s1 * innerRadius),
                        new Vector3(c0 * innerRadius, yBot, s0 * innerRadius),
                        inN, flip: true);

                    // Top ledge face (visible when looking down)
                    AddQuad(verts, norms, tris,
                        new Vector3(c0 * outerRadius, yTop, s0 * outerRadius),
                        new Vector3(c1 * outerRadius, yTop, s1 * outerRadius),
                        new Vector3(c1 * innerRadius, yTop, s1 * innerRadius),
                        new Vector3(c0 * innerRadius, yTop, s0 * innerRadius),
                        Vector3.up, flip: true);

                    // Bottom ledge face (visible when looking up)
                    AddQuad(verts, norms, tris,
                        new Vector3(c0 * innerRadius, yBot, s0 * innerRadius),
                        new Vector3(c1 * innerRadius, yBot, s1 * innerRadius),
                        new Vector3(c1 * outerRadius, yBot, s1 * outerRadius),
                        new Vector3(c0 * outerRadius, yBot, s0 * outerRadius),
                        Vector3.down, flip: true);
                }
            }

            var mesh = new Mesh
            {
                name = "CotR_LowerShaftRibsMesh",
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            mesh.vertices = verts.ToArray();
            mesh.normals = norms.ToArray();
            mesh.triangles = tris.ToArray();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static void AddQuad(List<Vector3> verts, List<Vector3> norms, List<int> tris,
            Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector3 normal, bool flip)
        {
            int b = verts.Count;
            verts.Add(p0); verts.Add(p1); verts.Add(p2); verts.Add(p3);
            norms.Add(normal); norms.Add(normal); norms.Add(normal); norms.Add(normal);
            if (flip)
            {
                tris.Add(b + 0); tris.Add(b + 2); tris.Add(b + 1);
                tris.Add(b + 0); tris.Add(b + 3); tris.Add(b + 2);
            }
            else
            {
                tris.Add(b + 0); tris.Add(b + 1); tris.Add(b + 2);
                tris.Add(b + 0); tris.Add(b + 2); tris.Add(b + 3);
            }
        }

        private void RestoreElevatorLandingPad()
        {
            DestroyLowerShaftExtension();

            for (int i = 0; i < _disabledDropRenderers.Count; i++)
            {
                if (_disabledDropRenderers[i] != null)
                    _disabledDropRenderers[i].enabled = true;
            }
            _disabledDropRenderers.Clear();

            for (int i = 0; i < _swappedLandingMeshes.Count; i++)
            {
                var entry = _swappedLandingMeshes[i];
                if (entry.Filter != null && entry.OriginalMesh != null)
                    entry.Filter.sharedMesh = entry.OriginalMesh;
            }
            _swappedLandingMeshes.Clear();

            if (_disabledShaftFloorCol != null)
            {
                _disabledShaftFloorCol.enabled = true;
                _disabledShaftFloorCol = null;
            }
        }

        private bool TryGetCabHeightAboveChessLanding(out float gapAboveLanding)
        {
            gapAboveLanding = 999f;
            if (_cachedCliffElevator == null) return false;
            // Measure directly against vanilla LEVER FSM's exact State 2 destination localY (36.40f,
            // where cab Floor Collider top Y = -24.606 rests flush on the -24.643 stone landing floor).
            // NOTE: NEVER use Shaft Floor Collider's Mesh.bounds.max.y (-20.0234), which is the top of its 4.6m shaft walls!
            float innerLocalY = _cachedInnerElev != null ? _cachedInnerElev.localPosition.y : 0f;
            gapAboveLanding = (_cachedCliffElevator.localPosition.y + innerLocalY) - B2WorldIsolator.CliffElevatorBottomLocalY;
            return true;
        }

        private void RestoreVanillaCliffElevator()
        {
            RestoreElevatorLandingPad();

            for (int i = 0; i < _disabledElevAnimators.Count; i++)
            {
                if (_disabledElevAnimators[i] != null)
                    _disabledElevAnimators[i].enabled = true;
            }
            _disabledElevAnimators.Clear();
            for (int i = 0; i < _disabledElevFsms.Count; i++)
            {
                if (_disabledElevFsms[i] != null)
                    _disabledElevFsms[i].enabled = true;
            }
            _disabledElevFsms.Clear();

            if (_cinematicMovedElev != null)
            {
                // Snap vanilla Cliff Elevator flush onto its exact Chess puzzle level resting position
                // (outer localY = 36.40, inner localPos = zero, Door1 open +100 deg, LEVER FSM settled in Prestate 2).
                B2WorldIsolator.AlignCliffElevatorAtChessLevel(openDoorForChessLevel: true, syncLeverFsmToBottom: true);
                if (B2WorldIsolator.TryResolveChessElevatorLanding(false, Vector3.zero, out Vector3 alignedReturn))
                    _cinematicReturnPos = alignedReturn;
                _cinematicMovedElev = null;
            }
        }

        private void RestoreSafetyNetColliders()
        {
            for (int i = 0; i < _disabledSafetyNetCols.Count; i++)
            {
                if (_disabledSafetyNetCols[i] != null)
                    _disabledSafetyNetCols[i].enabled = true;
            }
            _disabledSafetyNetCols.Clear();
        }

        private void RestoreFpcGravity()
        {
            if (_cinematicFpc != null)
            {
                if (_cinematicHasSavedGravity)
                    _cinematicFpc.m_GravityMultiplier = _cinematicSavedGravity;
                _cinematicFpc.m_MoveDir = Vector3.zero;
            }
            _cinematicHasSavedGravity = false;
        }

        private void RestoreCameraClearForSnapshot()
        {
            if (!_cinematicHasSavedCamClear) return;
            _cinematicHasSavedCamClear = false;
            var mainCam = ExpansionSceneCache.GetFirstPersonCamera();
            if (mainCam != null)
            {
                mainCam.clearFlags = _cinematicSavedCamClearFlags;
                mainCam.backgroundColor = _cinematicSavedCamBgColor;
            }
        }

        private void RestoreCameraClearIfAborted()
        {
            if (!_cinematicHasSavedCamClear) return;
            _cinematicHasSavedCamClear = false;
            if (OrindianCastleGrid.IsPlayerInOrindianCastle) return;
            var mainCam = ExpansionSceneCache.GetFirstPersonCamera();
            if (mainCam != null)
            {
                mainCam.clearFlags = _cinematicSavedCamClearFlags;
                mainCam.backgroundColor = _cinematicSavedCamBgColor;
            }
        }

        private void FinishElevatorCinematic()
        {
            NativeBlueprintUi.SetScreenCurtain(0f);
            RestoreVanillaCliffElevator();
            B2WorldIsolator.RestoreCliffElevatorDisabledMenus();
            RestoreFpcGravity();
            RestoreSafetyNetColliders();
            RestoreCameraClearIfAborted();
            if (_cinematicCc != null) _cinematicCc.enabled = true;

            _cinematicCc = null;
            _cinematicFpc = null;
            _cinematicActive = false;
            _cinematicDropGeometryCleared = false;
            _elevRetriggerBlockedUntil = Time.unscaledTime + 5.0f;
            ResetElevatorRideTracking();
        }

        private void AbortElevatorCinematic()
        {
            if (!_cinematicActive) return;
            World.ExpansionAudioService.StopLayeredCue(SuddenDropCueName);
            FinishElevatorCinematic();
        }

        private void PlayProceduralElevatorDropAudio()
        {
            try
            {
                // Duck any surface/B1 underscore and trigger our pure base-game stone-grinding elevator drop cue
                World.ExpansionAudioService.StopAllMusic(1.5f);
                World.ExpansionAudioService.PlayLayeredCue(SuddenDropCueName, SuddenDropLayers, World.MixerBus.BackgroundFx);
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[BlackFlamesController] Sudden drop audio note: {ex.Message}");
            }
        }

#if DEBUG
        public static void DebugPreviewSuddenDropAudio()
        {
            World.ExpansionAudioService.PlayLayeredCue(SuddenDropCueName, SuddenDropLayers, World.MixerBus.BackgroundFx);
        }
#endif

        // --------------------------------------------------------------------
        // Helpers & Runtime Materials
        // --------------------------------------------------------------------
        private static void EnsureBlackenedFlamesArray()
        {
            if (ExpansionSaveState.Current.BlackenedFlames == null || ExpansionSaveState.Current.BlackenedFlames.Length != 4)
                ExpansionSaveState.Current.BlackenedFlames = new bool[4];
        }

        private static int CountBlackenedFlames()
        {
            EnsureBlackenedFlamesArray();
            int n = 0;
            for (int i = 0; i < 4; i++)
                if (ExpansionSaveState.Current.BlackenedFlames[i]) n++;
            return n;
        }

        private static bool MatchesAnyNeedle(string haystack, string[] needles)
        {
            if (string.IsNullOrEmpty(haystack) || needles == null) return false;
            for (int i = 0; i < needles.Length; i++)
            {
                if (haystack.IndexOf(needles[i], StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private static Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<RaycastHit> _floorProbeHits;

        private static bool TryResolveSafeFloor(Vector3 anchorPos, out Vector3 floorPos)
        {
            floorPos = anchorPos;
            var player = FindPlayer();
            Transform playerRoot = player != null ? player.transform : null;

            if (_floorProbeHits == null)
                _floorProbeHits = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<RaycastHit>(12);

            int count = Physics.RaycastNonAlloc(
                anchorPos + Vector3.up * 2.0f,
                Vector3.down,
                _floorProbeHits,
                6.5f,
                Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore);

            float bestDist = float.MaxValue;
            bool found = false;
            for (int i = 0; i < count; i++)
            {
                var h = _floorProbeHits[i];
                var col = h.collider;
                if (col == null) continue;
                if (playerRoot != null && (col.transform == playerRoot || col.transform.IsChildOf(playerRoot)))
                    continue;
                if (h.normal.y < 0.65f)
                    continue;
                if (h.distance < bestDist)
                {
                    bestDist = h.distance;
                    floorPos = h.point;
                    found = true;
                }
            }
            return found;
        }

        private static GameObject FindPlayer() => ExpansionSceneCache.GetPlayerObject();
    }
}
