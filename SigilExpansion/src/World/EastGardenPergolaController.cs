using System;
using System.Collections.Generic;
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
    /// Integrates the approved Option C Verdigris-Bronze Thorny Conservatory Pergola
    /// bridging Mt. Holly Manor's Front Driveway (X=69.2, Y=-2.44, Z=0.8..3.2) uphill into
    /// the East Garden (GroundPanel 2c..8c, Y=0.00, Z=21.2..95.5).
    ///
    /// Modular Runtime Architecture:
    ///   - east_vine_tunnel_shell.obj      (76.7k tris) — Always active permanent conservatory shell.
    ///   - east_vine_thorns_blocker.obj    (81.3k tris) — LOCKED state impenetrable thorny barricade.
    ///   - east_vine_blooms_canopy.obj     (105.2k tris) — UNLOCKED state grudgingly parted Victorian rose arch.
    ///
    /// Performance & Streaming Discipline:
    ///   - All OBJ parsing & smooth-normal inverted-hull generation runs off-thread on Task.Run
    ///     with zero UnityEngine calls, uploading cleanly on the main thread when ready.
    ///   - Surgically patches ONLY the ~24 invisible wall triangles in `THE Terrain Main COLLIDER`
    ///     at the entrance doorway and gently depresses the grassy knoll vertices inside the tunnel
    ///     floor footprint on `Terrain - Main Area` (901 tris).
    ///   - Keeps `/TERRAIN/DRIVE SECTOR/ALWAYS ON/ONLY FROM HOUSE` active whenever the player is
    ///     near the East Driveway, inside the Conservatory, or exploring the East Garden so
    ///     GroundPanel 2c..8c, Stone Arbor, Man Statue B, and Small boat stay visible & solid.
    /// </summary>
    public sealed class EastGardenPergolaController : IExpansionModule
    {
        public string Name => "East Garden Conservatory Pergola";
        public int Priority => 62;

        // Embedded resource names (auto-embedded by BluePrinceExpansion.csproj ..\assets\props\*.obj)
        private const string ShellObjResource = "BluePrinceExpansion.Props.east_vine_tunnel_shell.obj";
        private const string LockedObjResource = "BluePrinceExpansion.Props.east_vine_thorns_blocker.obj";
        private const string UnlockedObjResource = "BluePrinceExpansion.Props.east_vine_blooms_canopy.obj";

        // Verified ground-truth site placement (level2 Front Driveway cleft -> GroundPanel 2c)
        public static readonly Vector3 PergolaOrigin = new Vector3(69.20f, -1.40f, 3.20f);
        public static readonly Vector3 DrivewayApproachWarpPos = new Vector3(69.20f, -2.42f, -3.40f);
        public static readonly Vector3 EastGardenArrivalPos = new Vector3(69.20f, 0.02f, 22.80f);

        private const float TunnelLen = 18.0f;
        private const float TunnelRise = 1.40f;
        private const float CurveAmp = 1.35f;

        private const string HoverCursorKey = "EastGardenPergola.Locked";
        private const string LockedColliderName = "CotR_EastPergola_LockedBlocker";

        // Muted Mt. Holly twilight palette (~45% desaturated & darkened vs studio preview so the
        // conservatory blends natively with Blue Prince's cool slate-blue East Garden surroundings!)
        private static readonly Dictionary<string, Color> MatPalette = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase)
        {
            // Permanent Conservatory Shell
            ["StonePlinth"]    = new Color(0.32f, 0.37f, 0.43f, 1f),
            ["StoneTrim"]      = new Color(0.37f, 0.43f, 0.50f, 1f),
            ["ThresholdStone"] = new Color(0.25f, 0.30f, 0.36f, 1f),
            ["StoneRelief"]    = new Color(0.24f, 0.29f, 0.35f, 1f),
            ["StoneCrevice"]   = new Color(0.08f, 0.10f, 0.14f, 1f),
            ["Flagstone"]      = new Color(0.25f, 0.29f, 0.34f, 1f),
            ["FlagstoneDark"]  = new Color(0.19f, 0.23f, 0.27f, 1f),
            ["VerdigrisIron"]  = new Color(0.21f, 0.31f, 0.28f, 1f),
            ["VerdigrisDark"]  = new Color(0.14f, 0.22f, 0.20f, 1f),
            ["WroughtIron"]    = new Color(0.11f, 0.13f, 0.16f, 1f),
            ["GlassPane"]      = new Color(0.46f, 0.56f, 0.65f, 0.16f),
            ["GlassCrack"]     = new Color(0.04f, 0.05f, 0.07f, 1f),
            ["MossGreen"]      = new Color(0.18f, 0.26f, 0.19f, 1f),
            ["AmberGlow"]      = new Color(0.74f, 0.52f, 0.24f, 1f),
            ["AmberGlowRear"]  = new Color(0.58f, 0.40f, 0.18f, 1f),
            ["OuterVine"]      = new Color(0.19f, 0.17f, 0.14f, 1f),

            // Locked Thorny Briars & Unlocked Parted Canes (muted dusk umber-charcoal)
            ["BriarBark"]      = new Color(0.22f, 0.19f, 0.16f, 1f),
            ["BriarDark"]      = new Color(0.17f, 0.15f, 0.13f, 1f),
            ["ThornTip"]       = new Color(0.15f, 0.13f, 0.11f, 1f),
            ["RosebudDark"]    = new Color(0.22f, 0.10f, 0.13f, 1f),
            ["RoseSepal"]      = new Color(0.15f, 0.21f, 0.17f, 1f),

            // Unlocked Victorian Mt. Holly Roses & Leaves (restrained dusty twilight tones)
            ["BloomCrimson"]     = new Color(0.36f, 0.15f, 0.19f, 1f),
            ["BloomCrimsonCore"] = new Color(0.21f, 0.08f, 0.11f, 1f),
            ["BloomCream"]       = new Color(0.66f, 0.63f, 0.57f, 1f),
            ["BloomCreamCore"]   = new Color(0.47f, 0.43f, 0.36f, 1f),
            ["BloomBlush"]       = new Color(0.58f, 0.42f, 0.37f, 1f),
            ["BloomBlushCore"]   = new Color(0.39f, 0.26f, 0.22f, 1f),
            ["RoseLeafDark"]     = new Color(0.15f, 0.26f, 0.20f, 1f),
            ["RoseLeafSage"]     = new Color(0.20f, 0.31f, 0.24f, 1f),
        };

        // Pure .NET BCL payload — ZERO UnityEngine / Il2Cpp types touched on background thread!
        private sealed class RawMeshPayload
        {
            public float[] MainVerts;    // length = vCount * 3 (x,y,z)
            public float[] MainNormals;  // length = vCount * 3 (nx,ny,nz)
            public float[] MainUv1;      // length = vCount * 2 (u,v)
            public float[] MainUv2;      // length = vCount * 2 (u,v)
            public int[][] MainSubTris;
            public List<string> Groups;
            public float[] HullVerts;    // length = vCount * 3 (x,y,z)
            public int[] HullTris;
        }

        private sealed class UploadedPropMesh
        {
            public Mesh MainMesh;
            public Mesh HullMesh;
            public List<string> Groups;
        }

        private static EastGardenPergolaController _instance;

        // Cross-day persistent GPU mesh & material caches (parsed once per process!)
        private static readonly Dictionary<string, UploadedPropMesh> _meshCache = new Dictionary<string, UploadedPropMesh>();
        private static readonly Dictionary<string, Task<RawMeshPayload>> _parseTasks = new Dictionary<string, Task<RawMeshPayload>>();
        private static readonly Dictionary<string, Material> _matCache = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);
        private static UploadedPropMesh _cachedApproachStairsMesh;
        private static UploadedPropMesh _cachedSouthWallMesh;
        private static Mesh _cachedArborStep1EastMesh;
        private static Mesh _cachedArborStep1NwMesh;
        private static Mesh _cachedArborPlatformEastMesh;
        private static Mesh _cachedArborPlatformNwMesh;

        // Per-day scene objects
        private GameObject _root;
        private GameObject _shellGo;
        private GameObject _lockedGo;
        private GameObject _unlockedGo;
        private GameObject _lockedBlockerColGo;
        private GameObject _unlockedJambColsGo;

        private Collider _terrainMainCollider;
        private CharacterController _cachedPlayerCc;
        private bool _ignoringTerrainWall;
        private bool _siteLookupDone;
        private bool _wires1Extended;
        private bool _desiredUnlocked;
        private bool _appliedUnlocked;
        private bool _slotUnlockSynced;
        private bool _eastGardenMusicTriggeredToday;
        private bool _inEastGardenMusicZone;
        private bool _eastGardenMusicOwned;
        private bool _initialParsesQueued;
        private float _parseReadyTime;
        private float _nextSlowTick;

        // Cached site MeshFilters & patched mesh caches so dynamically streamed Addressables meshes
        // (grass knoll, East Sliver, Road Rocks, intruding bush/boulders, and the base-game power pole)
        // stay cleanly patched even if AddressablesManager re-binds the original sharedMesh later!
        private readonly List<MeshFilter> _grassMeshFilters = new List<MeshFilter>(6);
        private readonly List<MeshFilter> _intruderMeshFilters = new List<MeshFilter>(10);
        private readonly HashSet<int> _onlyFromHouseIntruderIds = new HashSet<int>();
        private readonly HashSet<int> _onlyFromRoadIntruderIds = new HashSet<int>();
        private readonly HashSet<int> _poleRelocationIntruderIds = new HashSet<int>();
        private readonly HashSet<int> _driveApproachIntruderIds = new HashSet<int>();
        private readonly List<GameObject> _disabledObstacles = new List<GameObject>(6);
        private readonly Dictionary<int, Mesh> _patchedMeshBySourceId = new Dictionary<int, Mesh>(12);
        private readonly HashSet<int> _patchedResultIds = new HashSet<int>();

        public static bool IsUnlocked => _instance != null ? _instance._desiredUnlocked : ExpansionSaveState.Current.EastGardenUnlocked;

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
        }

        public void OnNewDay(int dayNumber)
        {
            try
            {
                NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                CleanupDayObjects();

                _siteLookupDone = false;
                _wires1Extended = false;
                _grassMeshFilters.Clear();
                _intruderMeshFilters.Clear();
                _onlyFromHouseIntruderIds.Clear();
                _onlyFromRoadIntruderIds.Clear();
                _poleRelocationIntruderIds.Clear();
                _driveApproachIntruderIds.Clear();
                _disabledObstacles.Clear();
                _patchedMeshBySourceId.Clear();
                _patchedResultIds.Clear();
                _terrainMainCollider = null;
                _cachedPlayerCc = null;
                _ignoringTerrainWall = false;
                _desiredUnlocked = ExpansionSaveState.IsSlotLoaded && ExpansionSaveState.Current.EastGardenUnlocked;
                _appliedUnlocked = false;
                _slotUnlockSynced = ExpansionSaveState.IsSlotLoaded;
                _eastGardenMusicTriggeredToday = false;
                _inEastGardenMusicZone = false;
                _eastGardenMusicOwned = false;
                _initialParsesQueued = false;
                _parseReadyTime = Time.unscaledTime + 1.25f;
                _nextSlowTick = Time.unscaledTime + 0.4f;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[EastGardenPergola] OnNewDay error: {ex.Message}");
            }
        }

        private void CleanupDayObjects()
        {
            if (_root != null) Object.Destroy(_root);
            _root = null;
            _shellGo = null;
            _lockedGo = null;
            _unlockedGo = null;
            _lockedBlockerColGo = null;
            _unlockedJambColsGo = null;
        }

        /// <summary>Called when Green Mora-Jai House unlocks the East Garden or toggled from the Debug Menu.</summary>
        public static void SetUnlockedState(bool unlocked, bool persistSave = false)
        {
            if (persistSave)
            {
                ExpansionSaveState.Current.EastGardenUnlocked = unlocked;
                ExpansionSaveState.Save();
            }

            if (_instance == null) return;
            _instance._slotUnlockSynced = true;
            bool newlyUnlocked = unlocked && !_instance._desiredUnlocked;
            _instance._desiredUnlocked = unlocked;
            EnsureParseStarted(unlocked ? UnlockedObjResource : LockedObjResource, 0.0085f);
            _instance.TrySyncVisualState();
            if (newlyUnlocked)
                ExpansionAudioService.PlayOneShot2D("Orchard_Gate_Open", 0.72f, 1.0f, MixerBus.Gameplay);
            ExpansionCore.DebugInfo($"[EastGardenPergola] State set to {(unlocked ? "UNLOCKED (Blooms)" : "LOCKED (Thorns)")}.");
        }

#if DEBUG
        /// <summary>Debug teleport right onto the Front Driveway facing the Conservatory entrance mouth.</summary>
        public static void DebugWarpToPergolaApproach()
        {
            BluePrinceFramework.Player.PlayerControlService.EnsureSurfaceWorldReady();

            var player = ExpansionSceneCache.GetPlayerObject();
            if (player == null) return;

            var fpc = player.GetComponent<FirstPersonController>();
            var cc = player.GetComponent<CharacterController>();
            if (fpc != null) fpc.enabled = false;
            if (cc != null) cc.enabled = false;

            player.transform.position = DrivewayApproachWarpPos + new Vector3(0f, 1.05f, 0f);
            player.transform.rotation = Quaternion.Euler(0f, 0f, 0f); // Facing North (+Z) directly at the Pergola

            // Also ensure outdoor terrain is enabled if teleporting from indoors
            // (ONLY FROM HOUSE stays OFF on the Driveway so its distant billboard cliff/trees never float above Private Drive)
            var terrain = ExpansionSceneCache.GetTerrainRoot() ?? GameObject.Find("/TERRAIN");
            if (terrain != null && !terrain.activeSelf) terrain.SetActive(true);

            if (cc != null) cc.enabled = true;
            if (fpc != null) fpc.enabled = true;

            GameBridge.ShowMessage("[Debug] Warped to East Garden Conservatory approach.", 3.0f);
        }
#endif

        public void OnUpdate()
        {
            if (GridManager.Instance == null) return;

            try
            {
                // 0a. Re-sync persisted unlock state once ExpansionSaveState finishes loading the active slot
                //     (on cold Continue from Main Menu, OnNewDay(0) runs before SlotSaveStore resolves the profile slot!)
                if (!_slotUnlockSynced &&
                    ExpansionSaveState.IsSlotLoaded &&
                    !BluePrinceFramework.Persistence.QuickSaveRuntimeGate.IsQuickLoadActive)
                {
                    _slotUnlockSynced = true;
                    bool savedUnlocked = ExpansionSaveState.Current.EastGardenUnlocked;
                    if (savedUnlocked != _desiredUnlocked)
                    {
                        _desiredUnlocked = savedUnlocked;
                        if (_initialParsesQueued)
                            EnsureParseStarted(_desiredUnlocked ? UnlockedObjResource : LockedObjResource, 0.0085f);
                        if (_root != null)
                            TrySyncVisualState();
                    }
                }

                // 0. Kick off pure-managed background OBJ parse once post-load scene initialization settles
                if (!_initialParsesQueued && Time.unscaledTime >= _parseReadyTime)
                {
                    _initialParsesQueued = true;
                    EnsureParseStarted(ShellObjResource, 0.011f);
                    EnsureParseStarted(_desiredUnlocked ? UnlockedObjResource : LockedObjResource, 0.0085f);
                }

                // 1. Upload background-parsed OBJs & assemble root once ready
                if (_root == null)
                {
                    BuildPergolaRootIfReady();
                }
                else
                {
                    TrySyncVisualState();
                }

                // 2. Throttled slow check (~3 Hz): discover site MeshFilters once & patch newly-streamed Addressables meshes
                //    (Exterior visibility for ONLY FROM *, ESideFacade, and _COURT CLIFF is owned by ExteriorVisibilityCoordinator!)
                float now = Time.unscaledTime;
                if (now >= _nextSlowTick)
                {
                    _nextSlowTick = now + 0.30f;
                    if (!_siteLookupDone)
                        DiscoverSiteTerrainAndObstacles();
                    PatchPendingStreamedSiteMeshes();

                    var playerTf = ExpansionSceneCache.GetPlayerTransform();
                    if (playerTf != null)
                    {
                        Vector3 p = playerTf.position;
                        bool inEastGarden = p.y > -2.0f && p.x >= 60.0f && p.x <= 78.0f && p.z >= 18.0f && p.z <= 96.0f;
                        if (inEastGarden && !_inEastGardenMusicZone)
                        {
                            if (_desiredUnlocked && !_eastGardenMusicTriggeredToday)
                            {
                                _eastGardenMusicTriggeredToday = true;
                                if (ExpansionAudioService.PlayVanillaGroup("In Fog We Are Lost", fadeIn: 8.0f, oncePerDay: true))
                                {
                                    _eastGardenMusicOwned = true;
                                    ExpansionAudioService.StartParallelStem("In Fog We Are Lost", "In Fog We Are Lost A", true);
                                }
                            }
                        }
                        else if (!inEastGarden && _inEastGardenMusicZone && _eastGardenMusicOwned)
                        {
                            _eastGardenMusicOwned = false;
                            var tm = ExpansionAudioService.GetTrackManager();
                            if (tm != null && tm.IsGroupPlaying("In Fog We Are Lost"))
                                ExpansionAudioService.FadeGroup("In Fog We Are Lost", 0f, 6.0f, play: false);
                        }
                        _inEastGardenMusicZone = inEastGarden;
                    }
                }

                // 3. Per-frame O(1) doorway wall bypass (THE Terrain Main COLLIDER is m_IsReadable=false,
                // so Physics.IgnoreCollision opens ONLY the Conservatory approach/tunnel zone cleanly!)
                UpdateDoorwayCollisionBypass();
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[EastGardenPergola] OnUpdate error: {ex.Message}");
            }
        }


        // --------------------------------------------------------------------
        // Scene Assembly, Approach Stairs, Walkable Colliders & Warm Lanterns
        // --------------------------------------------------------------------
        private void BuildPergolaRootIfReady()
        {
            var shellData = TryGetUploadedMesh(ShellObjResource);
            if (shellData == null) return;

            string activeBotanicalRes = _desiredUnlocked ? UnlockedObjResource : LockedObjResource;
            var botData = TryGetUploadedMesh(activeBotanicalRes);
            if (botData == null) return;

            var master = FindNativeMaterial("Bequest__MasterMaterial");
            var outline = FindNativeMaterial("Outline");

            _root = new GameObject("CotR_EastGardenConservatory");
            _root.transform.position = PergolaOrigin;
            _root.transform.rotation = Quaternion.identity;

            // 1. Permanent 18m Verdigris Conservatory Shell
            _shellGo = SpawnPropChild("Shell", shellData, _root.transform, master, outline);

            // 2. Active Botanical State (Locked Thorns OR Unlocked Victorian Roses)
            if (_desiredUnlocked)
            {
                _unlockedGo = SpawnPropChild("UnlockedBlooms", botData, _root.transform, master, outline);
            }
            else
            {
                _lockedGo = SpawnPropChild("LockedThorns", botData, _root.transform, master, outline);
            }
            _appliedUnlocked = _desiredUnlocked;

            // 3. Matching 5-Step Weathered-Slate Driveway Approach Staircase (Y=-2.44 -> -1.40, Z=0.80 -> 3.20)
            BuildDrivewayApproachStairs(_root.transform, master, outline);

            // 3b. Formal Mt. Holly Limestone Plinth & Clipped Twilight Boxwood Hedgerow along EastSouthGuard_W
            //     (World X[59.85..66.85], Z=20.38) turning the bare invisible south lawn guard into a diegetic
            //     garden boundary and screening the sunken driveway grass-cut trench & basement planks beyond Z=20.0!
            BuildEastGardenSouthBoundaryWall(_root.transform, master, outline);

            // 4. Walkable S-Curve Floor Ramp, Side Knee-Walls, East Garden Safety Floor & State Colliders
            BuildConservatoryAndGardenColliders(_root.transform);

            // 5. Warm 2150K Amber Interior Lantern Point Lights (matching our 9.4/10 Blender lighting!)
            BuildInteriorAmberLanternLights(_root.transform);

            // 6. Pergola StoneCorridor & Open East Garden Forest spatial audio + reverb zones
            BuildPergolaAudio(_root.transform);

            ApplyColliderState(_desiredUnlocked);
            ExpansionCore.DebugInfo($"[EastGardenPergola] Spawned Option C Conservatory at {PergolaOrigin} (state={(_desiredUnlocked ? "UNLOCKED" : "LOCKED")}).");
        }

        private static void BuildPergolaAudio(Transform parent)
        {
            var audioRoot = new GameObject("CotR_EastPergolaAudio");
            audioRoot.transform.SetParent(parent, false);

            var tunRevGo = new GameObject("CotR_Pergola_Reverb");
            tunRevGo.transform.SetParent(audioRoot.transform, false);
            tunRevGo.transform.localPosition = new Vector3(0f, 1.5f, 9.0f);
            var tunRz = tunRevGo.AddComponent<AudioReverbZone>();
            tunRz.reverbPreset = AudioReverbPreset.StoneCorridor;
            tunRz.minDistance = 4f;
            tunRz.maxDistance = 11f;

            var windClip = ExpansionAudioService.GetClip("west_path_ext_light_wind");
            if (windClip != null)
            {
                var windGo = new GameObject("CotR_Pergola_TunnelWind");
                windGo.transform.SetParent(audioRoot.transform, false);
                windGo.transform.localPosition = new Vector3(0f, 1.8f, 9.0f);
                var src = windGo.AddComponent<AudioSource>();
                src.clip = windClip;
                src.loop = true;
                src.playOnAwake = false;
                src.spatialBlend = 1.0f;
                ExpansionAudioService.ApplyZeroTail3DRolloff(src, 3.0f, 14.0f);
                src.volume = 0.15f;
                ExpansionAudioService.BindMixerGroup(src, MixerBus.ExteriorAmbience);
                ExpansionAudioService.RegisterProximity3DLoop(src, 14.0f);
            }

            var egRevGo = new GameObject("CotR_EastGarden_Reverb");
            egRevGo.transform.SetParent(audioRoot.transform, false);
            egRevGo.transform.localPosition = new Vector3(0f, 1.5f, 34.0f);
            var egRz = egRevGo.AddComponent<AudioReverbZone>();
            egRz.reverbPreset = AudioReverbPreset.Forest;
            egRz.minDistance = 10f;
            egRz.maxDistance = 38f;

            var egClip = ExpansionAudioService.GetClip("west_path_ozark_take_3_loop_A");
            if (egClip != null)
            {
                var egGo = new GameObject("CotR_EastGarden_Ambience");
                egGo.transform.SetParent(audioRoot.transform, false);
                egGo.transform.localPosition = new Vector3(0f, 1.8f, 34.0f);
                var src = egGo.AddComponent<AudioSource>();
                src.clip = egClip;
                src.loop = true;
                src.playOnAwake = false;
                src.spatialBlend = 1.0f;
                ExpansionAudioService.ApplyZeroTail3DRolloff(src, 6.0f, 32.0f);
                src.volume = 0.18f;
                ExpansionAudioService.BindMixerGroup(src, MixerBus.ExteriorAmbience);
                ExpansionAudioService.RegisterProximity3DLoop(src, 32.0f);
            }
        }

        private void TrySyncVisualState()
        {
            if (_root == null) return;

            bool target = _desiredUnlocked;
            if (target)
            {
                if (_unlockedGo == null)
                {
                    var unlockedData = TryGetUploadedMesh(UnlockedObjResource);
                    if (unlockedData == null) return; // Still parsing off-thread
                    var master = FindNativeMaterial("Bequest__MasterMaterial");
                    var outline = FindNativeMaterial("Outline");
                    _unlockedGo = SpawnPropChild("UnlockedBlooms", unlockedData, _root.transform, master, outline);
                }
            }
            else
            {
                if (_lockedGo == null)
                {
                    var lockedData = TryGetUploadedMesh(LockedObjResource);
                    if (lockedData == null) return;
                    var master = FindNativeMaterial("Bequest__MasterMaterial");
                    var outline = FindNativeMaterial("Outline");
                    _lockedGo = SpawnPropChild("LockedThorns", lockedData, _root.transform, master, outline);
                }
            }

            if (_lockedGo != null && _lockedGo.activeSelf != !target)
                _lockedGo.SetActive(!target);
            if (_unlockedGo != null && _unlockedGo.activeSelf != target)
                _unlockedGo.SetActive(target);

            if (_appliedUnlocked != target)
            {
                _appliedUnlocked = target;
                ApplyColliderState(target);
                if (target) NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
            }
        }

        private void ApplyColliderState(bool unlocked)
        {
            if (_lockedBlockerColGo != null)
                _lockedBlockerColGo.SetActive(!unlocked);
            if (_unlockedJambColsGo != null)
                _unlockedJambColsGo.SetActive(unlocked);
        }

        private void BuildDrivewayApproachStairs(Transform parent, Material master, Material outline)
        {
            var stairsRoot = new GameObject("DrivewayApproachStairs");
            stairsRoot.transform.SetParent(parent, false);

            // Sculpted, ink-outlined Cloister-style weathered slate stairs & stepped ashlar cheek walls
            // (replaces raw Unity PrimitiveType.Cube blocks with beveled bullnose treads, molded coping & OUT_Mesh ink!)
            if (_cachedApproachStairsMesh == null)
                _cachedApproachStairsMesh = BuildDrivewayApproachStairsMesh();
            if (_cachedApproachStairsMesh != null)
                SpawnPropChild("ApproachStairsVisual", _cachedApproachStairsMesh, stairsRoot.transform, master, outline);

            const float startZ = -2.40f;
            const float endZ = -0.445f;
            const float totalDrop = 1.12f;

            // Flanking solid cheek-wall colliders + full-height invisible parapet guards
            for (int side = -1; side <= 1; side += 2)
            {
                AddInvisibleBox(
                    side < 0 ? "CheekWall_L" : "CheekWall_R",
                    stairsRoot.transform,
                    new Vector3(side * 2.12f, -0.42f, -1.45f),
                    new Vector3(0.48f, 1.38f, 2.10f),
                    Quaternion.identity);

                // Full-height invisible parapet guard atop each cheek wall (overlapping 0.35m into WallL_0/WallR_0)
                // so the player can NEVER step up onto the low cheek-wall coping from the top stairs and drop outside!
                AddInvisibleBox(
                    side < 0 ? "CheekGuard_L" : "CheekGuard_R",
                    stairsRoot.transform,
                    new Vector3(side * 2.12f, 1.20f, -1.30f),
                    new Vector3(0.50f, 4.60f, 2.50f),
                    Quaternion.identity);
            }

            // Single smooth sloped ramp BoxCollider over the 5 approach steps so CharacterController walks effortlessly
            var rampGo = new GameObject("ApproachRampCollider");
            rampGo.transform.SetParent(stairsRoot.transform, false);
            rampGo.transform.localPosition = new Vector3(0f, -0.71f, -1.44f);
            float slopeDeg = -Mathf.Atan2(totalDrop, endZ - startZ) * Mathf.Rad2Deg;
            rampGo.transform.localRotation = Quaternion.Euler(slopeDeg, 0f, 0f);
            var rampBox = rampGo.AddComponent<BoxCollider>();
            rampBox.size = new Vector3(4.40f, 0.24f, 2.30f);

            // Solid entrance threshold slab bridging the top of ApproachRampCollider (local Z=-0.445) cleanly into
            // FloorSeg_0 (local Z=0.0..+0.42) so there is ZERO void slit across World Z=2.85..3.15!
            AddInvisibleBox("ApproachThresholdLanding", stairsRoot.transform, new Vector3(0f, -0.18f, -0.05f), new Vector3(4.80f, 0.36f, 0.94f), Quaternion.identity);

            // Solid flat Driveway landing apron collider right at the foot of the stairs (local Z=-4.8..-0.3, top at world Y=-2.45)
            // so when Physics.IgnoreCollision bypasses THE Terrain Main COLLIDER's invisible wall, the driveway underfoot stays 100% solid!
            AddInvisibleBox("DrivewayLandingPad", stairsRoot.transform, new Vector3(0f, -1.20f, -2.55f), new Vector3(5.60f, 0.30f, 4.50f), Quaternion.identity);
        }

        private static UploadedPropMesh BuildDrivewayApproachStairsMesh()
        {
            var verts = new List<float>(4096);
            var nrms = new List<float>(4096);
            var uv1s = new List<float>(2048);
            var uv2s = new List<float>(2048);
            var groups = new List<string>(6);
            var subTris = new List<List<int>>(6);
            int vCount = 0;

            const float plainU = 0.415f, plainV = 0.375f;

            List<int> GetMatList(string matName)
            {
                int idx = groups.IndexOf(matName);
                if (idx >= 0) return subTris[idx];
                groups.Add(matName);
                var list = new List<int>(512);
                subTris.Add(list);
                return list;
            }

            void AddLocalBox(string matName, float x0, float x1, float y0, float y1, float z0, float z1, float uvScale = 0.38f)
            {
                var tris = GetMatList(matName);
                void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 n, bool horizontal)
                {
                    int bIdx = vCount;
                    Vector3[] qv = { a, b, c, d };
                    for (int i = 0; i < 4; i++)
                    {
                        verts.Add(qv[i].x); verts.Add(qv[i].y); verts.Add(qv[i].z);
                        nrms.Add(n.x); nrms.Add(n.y); nrms.Add(n.z);
                        if (horizontal)
                        {
                            uv1s.Add(qv[i].x * uvScale); uv1s.Add(qv[i].z * uvScale);
                        }
                        else
                        {
                            uv1s.Add((qv[i].x + qv[i].z) * uvScale); uv1s.Add(qv[i].y * uvScale);
                        }
                        uv2s.Add(plainU); uv2s.Add(plainV);
                        vCount++;
                    }
                    tris.Add(bIdx); tris.Add(bIdx + 1); tris.Add(bIdx + 2);
                    tris.Add(bIdx); tris.Add(bIdx + 2); tris.Add(bIdx + 3);
                }

                AddQuad(new Vector3(x1, y0, z1), new Vector3(x1, y1, z1), new Vector3(x0, y1, z1), new Vector3(x0, y0, z1), Vector3.forward, false);
                AddQuad(new Vector3(x0, y0, z0), new Vector3(x0, y1, z0), new Vector3(x1, y1, z0), new Vector3(x1, y0, z0), Vector3.back, false);
                AddQuad(new Vector3(x0, y1, z0), new Vector3(x0, y1, z1), new Vector3(x1, y1, z1), new Vector3(x1, y1, z0), Vector3.up, true);
                AddQuad(new Vector3(x0, y0, z1), new Vector3(x0, y0, z0), new Vector3(x1, y0, z0), new Vector3(x1, y0, z1), Vector3.down, true);
                AddQuad(new Vector3(x1, y0, z0), new Vector3(x1, y1, z0), new Vector3(x1, y1, z1), new Vector3(x1, y0, z1), Vector3.right, false);
                AddQuad(new Vector3(x0, y0, z1), new Vector3(x0, y1, z1), new Vector3(x0, y1, z0), new Vector3(x0, y0, z0), Vector3.left, false);
            }

            // 5 wide Cloister-style weathered slate steps with overhanging bullnose tread slabs & ashlar risers
            // Stop cleanly at endZ = -0.445f (5mm shy of Shell_StoneTrim at Z=-0.440) and topY = -0.015f (15mm below
            // Shell_StoneTrim base Y=0.000) to eliminate Z-fighting and pier-coping penetration at the Pergola entrance.
            const int stepCount = 5;
            const float startZ = -2.40f;
            const float endZ = -0.445f;
            const float totalDrop = 1.12f;
            const float topClearanceY = -0.015f;
            float run = (endZ - startZ) / stepCount;
            float rise = (totalDrop + topClearanceY) / stepCount;

            // Asymmetric weathered stone slab splits across the 3.77m stair width (5mm shy of +/-1.89m cheek walls
            // to prevent coplanar Z=-0.445 overlap at the top-step/cheek-wall junction).
            float[,] slabSplits =
            {
                { -1.885f, -0.62f, 0.74f, 1.885f },
                { -1.885f, -0.88f, 0.48f, 1.885f },
                { -1.885f, -0.42f, 0.92f, 1.885f },
                { -1.885f, -0.78f, 0.56f, 1.885f },
                { -1.885f, -0.52f, 0.84f, 1.885f },
            };

            for (int i = 0; i < stepCount; i++)
            {
                float topY = -totalDrop + (i + 1) * rise;
                float botY = -totalDrop - 0.16f;
                float z0 = startZ + i * run;
                float z1 = (i == stepCount - 1) ? endZ : (z0 + run + 0.04f);

                // Recessed ashlar riser masonry backing (10mm shy of +/-1.89m cheek walls)
                AddLocalBox("StonePlinth", -1.880f, 1.880f, botY, topY - 0.065f, z0 + 0.03f, z1, uvScale: 0.42f);

                // 3 hand-laid weathered slate tread slabs per step with overhanging bullnose lip (-0.025m overhang!)
                for (int k = 0; k < 3; k++)
                {
                    float sx0 = slabSplits[i, k] + (k > 0 ? 0.012f : 0f);
                    float sx1 = slabSplits[i, k + 1] - (k < 2 ? 0.012f : 0f);
                    string treadMat = ((i + k) % 2 == 0) ? "Flagstone" : "ThresholdStone";
                    AddLocalBox(treadMat, sx0, sx1, topY - 0.068f, topY, z0 - 0.025f, z1, uvScale: 0.46f);
                }
            }

            // Narrow backing apron under the Pergola threshold lip (X[-1.60..+1.60], Z[-0.445..-0.385], Y below -0.025)
            // so zero gap is visible between the top step and Shell_Threshold while staying 100% clear of the piers (|X|>=1.62).
            AddLocalBox("StonePlinth", -1.60f, 1.60f, -totalDrop - 0.16f, -0.028f, -0.445f, -0.385f, uvScale: 0.42f);

            // Flanking Cloister-grade stepped ashlar cheek walls with overhanging molded coping & driveway end piers!
            for (int side = -1; side <= 1; side += 2)
            {
                float cx = side * 2.12f;
                // Slightly asymmetric pier heights (West side +5cm weathered difference)
                float pierTop = side < 0 ? -0.14f : -0.19f;
                float upperTop = side < 0 ? 0.24f : 0.21f;

                // Lower driveway end-pier (Z=-2.50..-1.88)
                AddLocalBox("StonePlinth", cx - 0.26f, cx + 0.26f, -1.26f, pierTop, -2.50f, -1.88f, uvScale: 0.42f);
                AddLocalBox("StoneTrim",   cx - 0.31f, cx + 0.31f, pierTop, pierTop + 0.09f, -2.55f, -1.83f, uvScale: 0.42f);
                // Stepped upper cheek wall abutting the Pergola stone plinths cleanly at Z=-0.445 (5mm shy of Shell_StoneTrim!)
                AddLocalBox("StonePlinth", cx - 0.23f, cx + 0.23f, -1.26f, upperTop, -1.90f, -0.445f, uvScale: 0.42f);
                AddLocalBox("StoneTrim",   cx - 0.28f, cx + 0.28f, upperTop, upperTop + 0.085f, -1.94f, -0.445f, uvScale: 0.42f);
                // Base plinth molding along exterior lawn edge
                AddLocalBox("StoneTrim",   cx - 0.30f, cx + 0.30f, -1.26f, -0.96f, -2.52f, -0.445f, uvScale: 0.42f);
            }

            return BuildUploadedProceduralMesh("CotR_EastPergola_ApproachStairs", verts, nrms, uv1s, uv2s, groups, subTris, hullThickness: 0.013f);
        }

        private void BuildConservatoryAndGardenColliders(Transform parent)
        {
            var colRoot = new GameObject("WalkableColliders");
            colRoot.transform.SetParent(parent, false);

            // 1. Segmented smooth walkable floor + side knee-wall colliders along the 18m S-curve.
            //    Use 24 segments (max bend 8.58 deg) with wide 4.80m floor overhang (0.68m past the +/-1.72m knee-wall
            //    inner faces) and generous chord overlaps (>1.65x the outer-bend V-wedge requirement) so neither FloorSeg
            //    nor WallL/WallR can EVER open an outer-bend wedge gap!
            const int segs = 24;
            for (int i = 0; i < segs; i++)
            {
                float t0 = i / (float)segs;
                float t1 = (i + 1) / (float)segs;
                Vector3 p0 = LocalCurvePos(t0);
                Vector3 p1 = LocalCurvePos(t1);
                Vector3 mid = (p0 + p1) * 0.5f;
                Vector3 d = p1 - p0;
                float len = d.magnitude + 0.60f;
                Quaternion rot = Quaternion.LookRotation(d.normalized, Vector3.up);

                // Floor slab collider (top sits flush with flagstone surface, extending well beneath both stone knee-walls)
                AddInvisibleBox($"FloorSeg_{i}", colRoot.transform, mid + new Vector3(0f, -0.18f, 0f), new Vector3(4.80f, 0.36f, len), rot);

                // Side wall colliders flush with the +/-1.72m architectural plinth/knee-wall inner faces
                Vector3 flatDelta = new Vector3(d.x, 0f, d.z);
                Vector3 flatDir = flatDelta.normalized;
                Vector3 right = Vector3.Cross(Vector3.up, flatDir).normalized;
                Quaternion wallRot = Quaternion.LookRotation(flatDir, Vector3.up);
                float wallLen = flatDelta.magnitude + 0.72f;
                AddInvisibleBox($"WallL_{i}", colRoot.transform, mid - right * 2.05f + new Vector3(0f, 1.8f, 0f), new Vector3(0.66f, 3.8f, wallLen), wallRot);
                AddInvisibleBox($"WallR_{i}", colRoot.transform, mid + right * 2.05f + new Vector3(0f, 1.8f, 0f), new Vector3(0.66f, 3.8f, wallLen), wallRot);
            }

            // 1b. Backup Perimeter Enclosure Colliders (belt-and-suspenders fallback sealing the exterior flanks
            //     between the arch plinths/cheek-walls and the surrounding boulder / Main Gate / terrain void!)
            //     - PerimeterGuard_SouthEast: spans world X[71.00..76.00], Z[1.90..3.50] — seals the right-side gap
            //       between CheekWall_R/plinth and the big grey boulder while leaving the birdbath lawn (Z<=0.5) clear!
            AddInvisibleBox("PerimeterGuard_SouthEast", colRoot.transform, new Vector3(4.30f, 1.00f, -0.50f), new Vector3(5.00f, 5.00f, 1.60f), Quaternion.identity);
            //     - PerimeterGuard_SouthWest: spans world X[64.00..67.40], Z[1.10..3.60] — overlaps Gate Pillars & CheekWall_L!
            AddInvisibleBox("PerimeterGuard_SouthWest", colRoot.transform, new Vector3(-3.50f, 1.00f, -0.85f), new Vector3(3.40f, 5.00f, 2.50f), Quaternion.identity);
            //     - Backup outer containment shell flanking the 18m conservatory tunnel (second barrier outside WallL/WallR)
            const int backupSegs = 12;
            for (int i = 0; i < backupSegs; i++)
            {
                float t0 = i / (float)backupSegs;
                float t1 = (i + 1) / (float)backupSegs;
                Vector3 p0 = LocalCurvePos(t0);
                Vector3 p1 = LocalCurvePos(t1);
                Vector3 mid = (p0 + p1) * 0.5f;
                Vector3 d = p1 - p0;
                Vector3 flatDelta = new Vector3(d.x, 0f, d.z);
                Vector3 flatDir = flatDelta.normalized;
                Vector3 right = Vector3.Cross(Vector3.up, flatDir).normalized;
                Quaternion rot = Quaternion.LookRotation(flatDir, Vector3.up);
                float bLen = flatDelta.magnitude + 1.20f;
                AddInvisibleBox($"PerimeterBackup_L_{i}", colRoot.transform, mid - right * 2.85f + new Vector3(0f, 1.6f, 0f), new Vector3(0.70f, 5.0f, bLen), rot);
                AddInvisibleBox($"PerimeterBackup_R_{i}", colRoot.transform, mid + right * 2.85f + new Vector3(0f, 1.6f, 0f), new Vector3(0.70f, 5.0f, bLen), rot);
            }

            // 2. Smooth exit landing slab connecting Pergola North exit (local Z=18.0, Y=1.40 -> world Z=21.2, Y=0.0) onto GroundPanel 2c
            AddInvisibleBox("NorthExitLanding", colRoot.transform, new Vector3(0f, 1.24f, 18.75f), new Vector3(4.80f, 0.32f, 2.50f), Quaternion.identity);

            // 3. LOCKED State impenetrable briar barricade collider (overlaps deep into CheekGuard_L/R & WallL_0/WallR_0!)
            _lockedBlockerColGo = new GameObject(LockedColliderName);
            _lockedBlockerColGo.transform.SetParent(colRoot.transform, false);
            _lockedBlockerColGo.transform.localPosition = new Vector3(0f, 2.20f, 0.30f);
            var lockBox = _lockedBlockerColGo.AddComponent<BoxCollider>();
            lockBox.size = new Vector3(4.40f, 4.40f, 0.96f);

            // 4. UNLOCKED State parted vine jamb colliders (leaving a crisp ~1.76m groomed Gothic central passage, overlapping outward into walls!)
            _unlockedJambColsGo = new GameObject("UnlockedJambColliders");
            _unlockedJambColsGo.transform.SetParent(colRoot.transform, false);
            AddInvisibleBox("JambL", _unlockedJambColsGo.transform, new Vector3(-1.55f, 2.0f, 0.25f), new Vector3(1.34f, 4.2f, 1.25f), Quaternion.identity);
            AddInvisibleBox("JambR", _unlockedJambColsGo.transform, new Vector3( 1.55f, 2.0f, 0.25f), new Vector3(1.34f, 4.2f, 1.25f), Quaternion.identity);

            // 5. East Garden safety walkable floor + perimeter guards (GroundPanel 2c..8c: world X[60.0, 72.0], Z[20.0, 90.0], Y=0.00)
            // Placed in world coordinates relative to PergolaOrigin (69.20, -1.40, 3.20)
            var gardenCols = new GameObject("EastGardenSafetyColliders");
            gardenCols.transform.SetParent(colRoot.transform, false);
            gardenCols.transform.position = Vector3.zero;
            gardenCols.transform.rotation = Quaternion.identity;

            // Continuous safety floor slightly beneath GroundPanel 2c..8c mesh surface (top at Y=-0.02) so player can NEVER fall through any seam!
            AddInvisibleBox("EastGardenFloor", gardenCols.transform, new Vector3(66.0f, -0.27f, 58.6f), new Vector3(12.0f, 0.50f, 77.4f), Quaternion.identity);
            // East stone balustrade inner rail guard split cleanly around the Stone Arbor archway (Z=44.95..47.75)
            // so the player can walk right up onto the Stone Arbor platform to the statue dais & open Furnace Key drawer,
            // while remaining 100% blocked from walking behind the balustrade north & south of the arbor!
            AddInvisibleBox("EastBalustradeWall_S", gardenCols.transform, new Vector3(71.60f, 1.4f, 32.725f), new Vector3(0.55f, 3.4f, 24.45f), Quaternion.identity);
            AddInvisibleBox("EastBalustradeWall_N", gardenCols.transform, new Vector3(71.60f, 1.4f, 71.225f), new Vector3(0.55f, 3.4f, 46.95f), Quaternion.identity);
            // West Manor exterior wall guard (X=60.1)
            AddInvisibleBox("EastManorWall", gardenCols.transform, new Vector3(60.05f, 2.0f, 58.0f), new Vector3(0.55f, 4.6f, 76.5f), Quaternion.identity);
            // North boundary is owned by BelvedereController (flanking cliff buttresses + Power-Hammer fissured rock formation at Z=94.2..98.2)
            // South boundary flanks east & west of the Conservatory exit (overlapping tightly into WallL_11 & WallR_11,
            // leaving X[67.45..70.95] cleanly open for the tunnel exit!), aligned flush with the South Hedgerow!
            AddInvisibleBox("EastSouthGuard_W", gardenCols.transform, new Vector3(63.65f, 1.5f, 20.65f), new Vector3(7.60f, 3.6f, 1.40f), Quaternion.identity);
            AddInvisibleBox("EastSouthGuard_E", gardenCols.transform, new Vector3(72.95f, 1.5f, 20.75f), new Vector3(4.00f, 3.6f, 1.30f), Quaternion.identity);

            // 5b. Solid walkable steps, platform, 6 columns & statue pedestal colliders for vanilla Stone Arbor
            //     (GroundPanel 4c/Stone Arbor is an ONLY FROM HOUSE vista prop with zero native colliders, so without
            //     these the player walks waist-deep through its Y=+0.74m stone floor and inside its hollow NW/SW columns!)
            BuildStoneArborColliders(gardenCols.transform);

            // Register EastGardenSafetyColliders (EastManorWall X=60.05, EastGardenFloor Y=-0.02, EastBalustradeWall
            // X=71.60, StoneArborColliders) so walking inside an East-wing Secret Garden is 100% unobstructed!
            ExteriorVisibilityCoordinator.RegisterEastGardenOverlayRoot(gardenCols);
        }

        private static void BuildStoneArborColliders(Transform parent)
        {
            var arborCols = new GameObject("StoneArborColliders");
            arborCols.transform.SetParent(parent, false);
            arborCols.transform.position = Vector3.zero;
            arborCols.transform.rotation = Quaternion.identity;

            Vector3 arborCenter = new Vector3(73.200f, 0f, 46.330f);

            // Split each 16-sided convex frustum into two convex pieces (East: worldX >= 71.08, NW: worldX <= 71.14 & worldZ >= 44.68)
            // matching EastGardenHedgeMazeController's cell (4,4) Stone Arbor mesh clip so ZERO invisible step/platform
            // colliders protrude into closed hedge-maze cell (4,4) while keeping Exit ST (4,5), (4,6) & East platform 100% seamless!
            const float localCutXEast = 71.08f - 73.200f; // -2.12f
            const float localCutXNwMax = 71.14f - 73.200f; // -2.06f (6cm overlap across X=71.10 inside Exit ST)
            const float localCutZNwMin = 44.68f - 46.330f; // -1.65f

            if (_cachedArborStep1EastMesh == null)
                _cachedArborStep1EastMesh = CreateClippedFrustumColliderMesh("CotR_StoneArbor_Step1_East", 16, 4.24f, 3.94f, -0.05f, 0.29f, localCutXEast, 100f, -100f, 100f);
            if (_cachedArborStep1NwMesh == null)
                _cachedArborStep1NwMesh = CreateClippedFrustumColliderMesh("CotR_StoneArbor_Step1_NW", 16, 4.24f, 3.94f, -0.05f, 0.29f, -100f, localCutXNwMax, localCutZNwMin, 100f);
            if (_cachedArborPlatformEastMesh == null)
                _cachedArborPlatformEastMesh = CreateClippedFrustumColliderMesh("CotR_StoneArbor_Platform_East", 16, 3.82f, 3.36f, 0.26f, 0.74f, localCutXEast, 100f, -100f, 100f);
            if (_cachedArborPlatformNwMesh == null)
                _cachedArborPlatformNwMesh = CreateClippedFrustumColliderMesh("CotR_StoneArbor_Platform_NW", 16, 3.82f, 3.36f, 0.26f, 0.74f, -100f, localCutXNwMax, localCutZNwMin, 100f);

            AddConvexMeshCollider("StoneArbor_Step1_East", arborCols.transform, arborCenter, _cachedArborStep1EastMesh);
            AddConvexMeshCollider("StoneArbor_Step1_NW", arborCols.transform, arborCenter, _cachedArborStep1NwMesh);
            AddConvexMeshCollider("StoneArbor_Platform_East", arborCols.transform, arborCenter, _cachedArborPlatformEastMesh);
            AddConvexMeshCollider("StoneArbor_Platform_NW", arborCols.transform, arborCenter, _cachedArborPlatformNwMesh);

            // All 6 octagonal Stone Arbor columns (plinth radius 0.542..0.552m; full cylinder spans Y=0.66..5.14m).
            // SW column is nudged +0.068m N with r=0.50m (south face Z=44.51 vs WallH_4 south face Z=44.52) so it never
            // pokes into cell (4,4) while still sealing 100% of the visible SW column inside Exit ST (X[70.33..71.26], Z[44.93..45.43]).
            // Leaves 0.813m clear passage between WallV_3_6 and NW column (vs 0.46m player capsule diameter).
            AddInvisibleCapsule("StoneArbor_Col_SW", arborCols.transform, new Vector3(70.815f, 2.90f, 45.010f), 0.50f, 5.60f);
            AddInvisibleCapsule("StoneArbor_Col_NW", arborCols.transform, new Vector3(70.803f, 2.90f, 47.692f), 0.56f, 5.60f);
            AddInvisibleCapsule("StoneArbor_Col_S",  arborCols.transform, new Vector3(73.209f, 2.90f, 43.570f), 0.56f, 5.60f);
            AddInvisibleCapsule("StoneArbor_Col_N",  arborCols.transform, new Vector3(73.171f, 2.90f, 49.084f), 0.56f, 5.60f);
            AddInvisibleCapsule("StoneArbor_Col_SE", arborCols.transform, new Vector3(75.597f, 2.90f, 44.968f), 0.56f, 5.60f);
            AddInvisibleCapsule("StoneArbor_Col_NE", arborCols.transform, new Vector3(75.570f, 2.90f, 47.732f), 0.56f, 5.60f);

            // Central Man Statue B stone pedestal & statue silhouette (radius 0.96m, Y=0.74..4.75m)
            AddInvisibleCapsule("StoneArbor_StatuePedestal", arborCols.transform, new Vector3(73.200f, 2.60f, 46.330f), 0.96f, 5.40f);

            // Airtight 5-segment perimeter rail guards connecting the 6 Stone Arbor columns (SW->S->SE->NE->N->NW)
            // so the player can freely walk onto the Stone Arbor platform right up to the statue dais & around the colonnade,
            // while NEVER being able to step off the unrailed eastern platform edge onto unfloored vista grass!
            AddArborChordGuard("StoneArbor_Guard_SW_S",  arborCols.transform, new Vector2(70.815f, 45.010f), new Vector2(73.209f, 43.570f));
            AddArborChordGuard("StoneArbor_Guard_S_SE",  arborCols.transform, new Vector2(73.209f, 43.570f), new Vector2(75.597f, 44.968f));
            AddArborChordGuard("StoneArbor_Guard_SE_NE", arborCols.transform, new Vector2(75.597f, 44.968f), new Vector2(75.570f, 47.732f));
            AddArborChordGuard("StoneArbor_Guard_NE_N",  arborCols.transform, new Vector2(75.570f, 47.732f), new Vector2(73.171f, 49.084f));
            AddArborChordGuard("StoneArbor_Guard_N_NW",  arborCols.transform, new Vector2(73.171f, 49.084f), new Vector2(70.803f, 47.692f));
        }

        private static void AddArborChordGuard(string name, Transform parent, Vector2 a, Vector2 b)
        {
            Vector2 delta = b - a;
            float len = delta.magnitude + 0.50f; // +25cm overlap into both flanking column capsules
            Vector2 mid = 0.5f * (a + b);
            float yawDeg = Mathf.Atan2(delta.x, delta.y) * Mathf.Rad2Deg;
            AddInvisibleBox(name, parent, new Vector3(mid.x, 2.30f, mid.y), new Vector3(0.45f, 4.40f, len), Quaternion.Euler(0f, yawDeg, 0f));
        }

        private static Mesh CreateClippedFrustumColliderMesh(
            string name, int sides, float rBottom, float rTop, float yBottom, float yTop,
            float minX, float maxX, float minZ, float maxZ)
        {
            var botRing = BuildClippedRing2D(sides, rBottom, minX, maxX, minZ, maxZ);
            var topRing = BuildClippedRing2D(sides, rTop, minX, maxX, minZ, maxZ);
            int bn = botRing.Count;
            int tn = topRing.Count;

            var mesh = new Mesh { name = name, hideFlags = HideFlags.DontUnloadUnusedAsset };
            var verts = new Vector3[bn + tn];
            for (int i = 0; i < bn; i++)
                verts[i] = new Vector3(botRing[i].x, yBottom, botRing[i].y);
            for (int i = 0; i < tn; i++)
                verts[bn + i] = new Vector3(topRing[i].x, yTop, topRing[i].y);

            var tris = new List<int>((bn + tn) * 6);
            // Bottom cap (-Y outward; ring is CCW in XZ so (0, i, i+1) faces -Y)
            for (int i = 1; i + 1 < bn; i++)
            {
                tris.Add(0);
                tris.Add(i);
                tris.Add(i + 1);
            }
            // Top cap (+Y outward; (0, i+1, i) faces +Y)
            for (int i = 1; i + 1 < tn; i++)
            {
                tris.Add(bn);
                tris.Add(bn + i + 1);
                tris.Add(bn + i);
            }
            // Side triangles bridging bottom & top rings around perimeter (PhysX convex hull uses full vertex cloud)
            for (int i = 0; i < bn; i++)
            {
                int b0 = i;
                int b1 = (i + 1) % bn;
                int t0 = bn + ((i * tn) / bn);
                int t1 = bn + ((((i + 1) % bn) * tn) / bn);
                tris.Add(b0); tris.Add(t0); tris.Add(b1);
                if (t0 != t1)
                {
                    tris.Add(b1); tris.Add(t0); tris.Add(t1);
                }
            }

            mesh.vertices = verts;
            mesh.triangles = tris.ToArray();
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static List<Vector2> BuildClippedRing2D(int sides, float radius, float minX, float maxX, float minZ, float maxZ)
        {
            var poly = new List<Vector2>(sides + 4);
            for (int i = 0; i < sides; i++)
            {
                float ang = (2f * Mathf.PI * i) / sides;
                poly.Add(new Vector2(radius * Mathf.Cos(ang), radius * Mathf.Sin(ang)));
            }
            poly = ClipRing2D(poly, isX: true, val: minX, keepGreater: true);
            poly = ClipRing2D(poly, isX: true, val: maxX, keepGreater: false);
            poly = ClipRing2D(poly, isX: false, val: minZ, keepGreater: true);
            poly = ClipRing2D(poly, isX: false, val: maxZ, keepGreater: false);
            return poly;
        }

        private static List<Vector2> ClipRing2D(List<Vector2> input, bool isX, float val, bool keepGreater)
        {
            var output = new List<Vector2>(input.Count + 2);
            int n = input.Count;
            if (n < 3) return output;

            for (int i = 0; i < n; i++)
            {
                Vector2 cur = input[i];
                Vector2 nxt = input[(i + 1) % n];
                float dCur = (isX ? cur.x : cur.y) - val;
                float dNxt = (isX ? nxt.x : nxt.y) - val;
                bool curIn = keepGreater ? (dCur >= 0f) : (dCur <= 0f);
                bool nxtIn = keepGreater ? (dNxt >= 0f) : (dNxt <= 0f);

                if (curIn)
                {
                    output.Add(cur);
                    if (!nxtIn)
                    {
                        float denom = dCur - dNxt;
                        float t = Mathf.Abs(denom) < 1e-7f ? 0f : Mathf.Clamp01(dCur / denom);
                        output.Add(Vector2.Lerp(cur, nxt, t));
                    }
                }
                else if (nxtIn)
                {
                    float denom = dCur - dNxt;
                    float t = Mathf.Abs(denom) < 1e-7f ? 0f : Mathf.Clamp01(dCur / denom);
                    output.Add(Vector2.Lerp(cur, nxt, t));
                }
            }
            return output;
        }

        private static void AddConvexMeshCollider(string name, Transform parent, Vector3 localPos, Mesh mesh)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = Quaternion.identity;
            var mc = go.AddComponent<MeshCollider>();
            mc.sharedMesh = mesh;
            mc.convex = true;
            mc.isTrigger = false;
        }

        private static void AddInvisibleCapsule(string name, Transform parent, Vector3 localPos, float radius, float height)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = Quaternion.identity;
            var cap = go.AddComponent<CapsuleCollider>();
            cap.direction = 1; // Y-axis
            cap.radius = radius;
            cap.height = height;
            cap.isTrigger = false;
        }

        private void BuildEastGardenSouthBoundaryWall(Transform parent, Material master, Material outline)
        {
            if (_cachedSouthWallMesh == null)
                _cachedSouthWallMesh = BuildEastGardenSouthBoundaryMesh();
            if (_cachedSouthWallMesh != null)
                SpawnPropChild("EastGardenSouthHedgerow", _cachedSouthWallMesh, parent, master, outline);
        }

        private static UploadedPropMesh BuildEastGardenSouthBoundaryMesh()
        {
            var verts = new List<float>(4096);
            var nrms = new List<float>(4096);
            var uv1s = new List<float>(2048);
            var uv2s = new List<float>(2048);
            var groups = new List<string>(6);
            var subTris = new List<List<int>>(6);
            int vCount = 0;

            const float plainU = 0.415f, plainV = 0.375f;
            const float roughU = 0.875f, roughV = 0.375f;

            // Convert world coordinates to PergolaOrigin (69.20, -1.40, 3.20) local space
            float ox = PergolaOrigin.x, oy = PergolaOrigin.y, oz = PergolaOrigin.z;

            List<int> GetMatList(string matName)
            {
                int idx = groups.IndexOf(matName);
                if (idx >= 0) return subTris[idx];
                groups.Add(matName);
                var list = new List<int>(1024);
                subTris.Add(list);
                return list;
            }

            void AddWorldBox(string matName, float x0, float x1, float y0, float y1, float z0, float z1, bool rough)
            {
                var tris = GetMatList(matName);
                float u2 = rough ? roughU : plainU;
                float v2 = rough ? roughV : plainV;
                float lx0 = x0 - ox, lx1 = x1 - ox;
                float ly0 = y0 - oy, ly1 = y1 - oy;
                float lz0 = z0 - oz, lz1 = z1 - oz;

                // 6 outward-facing quads in Unity LH clockwise winding
                void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 n)
                {
                    int bIdx = vCount;
                    Vector3[] qv = { a, b, c, d };
                    for (int i = 0; i < 4; i++)
                    {
                        verts.Add(qv[i].x); verts.Add(qv[i].y); verts.Add(qv[i].z);
                        nrms.Add(n.x); nrms.Add(n.y); nrms.Add(n.z);
                        uv1s.Add((qv[i].x + qv[i].z) * 0.44f); uv1s.Add(qv[i].y * 0.44f);
                        uv2s.Add(u2); uv2s.Add(v2);
                        vCount++;
                    }
                    tris.Add(bIdx); tris.Add(bIdx + 1); tris.Add(bIdx + 2);
                    tris.Add(bIdx); tris.Add(bIdx + 2); tris.Add(bIdx + 3);
                }

                // +Z (North, facing East Garden), -Z (South), +Y (Top), -Y (Bottom), +X (East), -X (West)
                AddQuad(new Vector3(lx1, ly0, lz1), new Vector3(lx1, ly1, lz1), new Vector3(lx0, ly1, lz1), new Vector3(lx0, ly0, lz1), Vector3.forward);
                AddQuad(new Vector3(lx0, ly0, lz0), new Vector3(lx0, ly1, lz0), new Vector3(lx1, ly1, lz0), new Vector3(lx1, ly0, lz0), Vector3.back);
                AddQuad(new Vector3(lx0, ly1, lz0), new Vector3(lx0, ly1, lz1), new Vector3(lx1, ly1, lz1), new Vector3(lx1, ly1, lz0), Vector3.up);
                AddQuad(new Vector3(lx0, ly0, lz1), new Vector3(lx0, ly0, lz0), new Vector3(lx1, ly0, lz0), new Vector3(lx1, ly0, lz1), Vector3.down);
                AddQuad(new Vector3(lx1, ly0, lz0), new Vector3(lx1, ly1, lz0), new Vector3(lx1, ly1, lz1), new Vector3(lx1, ly0, lz1), Vector3.right);
                AddQuad(new Vector3(lx0, ly0, lz1), new Vector3(lx0, ly1, lz1), new Vector3(lx0, ly1, lz0), new Vector3(lx0, ly0, lz0), Vector3.left);
            }

            // 1. Continuous Cloister-grade ashlar limestone dwarf wall + stepped base footing & overhanging coping
            //    (spans Manor wall X=59.85 -> Conservatory plinth X=66.85; lush vanilla Secret Garden Leaves E boxwood
            //     hedgerow & 3D Vines from EastGardenAmbianceController crown this stone wall organically — zero blocky icospheres!)
            AddWorldBox("StoneTrim",   59.85f, 66.85f, -0.35f, 0.14f, 19.96f, 20.82f, rough: false);
            AddWorldBox("StonePlinth", 59.85f, 66.85f,  0.14f, 0.52f, 20.04f, 20.74f, rough: false);
            AddWorldBox("StoneTrim",   59.85f, 66.85f,  0.50f, 0.62f, 19.94f, 20.84f, rough: false);

            // 2. Three estate limestone piers with subtle asymmetric heights & stepped cornice moldings
            //    (West Manor junction pier slightly taller 1.62m; Center pier 1.54m crowned by vanilla Leaves E dome;
            //     East Conservatory junction pier 1.46m stepping organically into the Pergola cheek!)
            float[] pierXs = { 60.26f, 63.45f, 66.62f };
            float[] pierHs = {  1.62f,  1.54f,  1.46f };
            for (int i = 0; i < pierXs.Length; i++)
            {
                float px = pierXs[i];
                float ph = pierHs[i];
                AddWorldBox("StoneTrim",   px - 0.39f, px + 0.39f, -0.35f, 0.20f, 19.92f, 20.86f, rough: false);
                AddWorldBox("StonePlinth", px - 0.34f, px + 0.34f,  0.20f, ph,    19.98f, 20.80f, rough: false);
                AddWorldBox("StoneTrim",   px - 0.41f, px + 0.41f,  ph,    ph + 0.11f, 19.91f, 20.87f, rough: false);
                AddWorldBox("StonePlinth", px - 0.25f, px + 0.25f,  ph + 0.11f, ph + 0.20f, 20.12f, 20.66f, rough: false);
            }

            // 3. Subtle recessed shadow core inside the vanilla Leaves E hedgerow bays (keeps sunken driveway trench
            //    100% light-tight while remaining completely enveloped inside the lush vanilla boxwood foliage!)
            float[,] bays = { { 60.56f, 63.14f }, { 63.76f, 66.32f } };
            for (int b = 0; b < 2; b++)
            {
                AddWorldBox("RoseLeafDark", bays[b, 0], bays[b, 1], 0.56f, 1.48f, 20.22f, 20.56f, rough: false);
            }

            return BuildUploadedProceduralMesh("CotR_EastGarden_SouthHedgerow", verts, nrms, uv1s, uv2s, groups, subTris, hullThickness: 0.014f);
        }

        private static UploadedPropMesh BuildUploadedProceduralMesh(
            string meshName,
            List<float> verts, List<float> nrms, List<float> uv1s, List<float> uv2s,
            List<string> groups, List<List<int>> subTris, float hullThickness)
        {
            int vCount = verts.Count / 3;
            var mainVerts = verts.ToArray();
            var mainNormals = nrms.ToArray();
            var mainSubTris = new int[subTris.Count][];
            int hullTriCount = 0;
            for (int s = 0; s < subTris.Count; s++)
            {
                mainSubTris[s] = subTris[s].ToArray();
                hullTriCount += mainSubTris[s].Length;
            }

            var smooth = new Dictionary<(int, int, int), (float x, float y, float z)>(vCount);
            for (int i = 0; i < vCount; i++)
            {
                int o = i * 3;
                var key = ((int)Math.Round(mainVerts[o] * 500f), (int)Math.Round(mainVerts[o + 1] * 500f), (int)Math.Round(mainVerts[o + 2] * 500f));
                if (smooth.TryGetValue(key, out var acc))
                    smooth[key] = (acc.x + mainNormals[o], acc.y + mainNormals[o + 1], acc.z + mainNormals[o + 2]);
                else
                    smooth[key] = (mainNormals[o], mainNormals[o + 1], mainNormals[o + 2]);
            }

            var hullVerts = new float[vCount * 3];
            for (int i = 0; i < vCount; i++)
            {
                int o = i * 3;
                var key = ((int)Math.Round(mainVerts[o] * 500f), (int)Math.Round(mainVerts[o + 1] * 500f), (int)Math.Round(mainVerts[o + 2] * 500f));
                var acc = smooth[key];
                float lenSq = acc.x * acc.x + acc.y * acc.y + acc.z * acc.z;
                float dx = mainNormals[o], dy = mainNormals[o + 1], dz = mainNormals[o + 2];
                if (lenSq > 1e-8f)
                {
                    float inv = 1f / (float)Math.Sqrt(lenSq);
                    dx = acc.x * inv; dy = acc.y * inv; dz = acc.z * inv;
                }
                hullVerts[o]     = mainVerts[o]     + dx * hullThickness;
                hullVerts[o + 1] = mainVerts[o + 1] + dy * hullThickness;
                hullVerts[o + 2] = mainVerts[o + 2] + dz * hullThickness;
            }

            var hullTris = new int[hullTriCount];
            int write = 0;
            for (int s = 0; s < mainSubTris.Length; s++)
            {
                var tris = mainSubTris[s];
                for (int i = 0; i < tris.Length; i += 3)
                {
                    hullTris[write++] = tris[i];
                    hullTris[write++] = tris[i + 2];
                    hullTris[write++] = tris[i + 1];
                }
            }

            var raw = new RawMeshPayload
            {
                MainVerts = mainVerts,
                MainNormals = mainNormals,
                MainUv1 = uv1s.ToArray(),
                MainUv2 = uv2s.ToArray(),
                MainSubTris = mainSubTris,
                Groups = groups,
                HullVerts = hullVerts,
                HullTris = hullTris
            };
            return UploadRawMesh(meshName, raw);
        }

        private void BuildInteriorAmberLanternLights(Transform parent)
        {
            var lightsRoot = new GameObject("AmberLanternLights");
            lightsRoot.transform.SetParent(parent, false);

            // Soft, muted 2300K twilight lantern pools (~half previous intensity so the tunnel blends with Mt. Holly!)
            AddPointLight("HeroLantern_L", lightsRoot.transform, new Vector3(-1.32f, 2.28f, 1.75f), new Color(0.94f, 0.64f, 0.32f), 0.95f, 4.6f);
            AddPointLight("HeroLantern_R", lightsRoot.transform, new Vector3( 1.32f, 2.28f, 1.75f), new Color(0.94f, 0.64f, 0.32f), 0.95f, 4.6f);

            // Three gentle interior lantern accents guiding the player uphill along the 18m curved conservatory
            float[] ts = { 0.34f, 0.62f, 0.88f };
            for (int i = 0; i < ts.Length; i++)
            {
                Vector3 p = LocalCurvePos(ts[i]);
                AddPointLight($"TunnelLantern_{i}", lightsRoot.transform, p + new Vector3(0f, 2.55f, 0f), new Color(0.90f, 0.60f, 0.30f), 0.58f, 4.8f);
            }
        }

        private static Vector3 LocalCurvePos(float t)
        {
            float tc = Mathf.Clamp01(t);
            float sPi = Mathf.Max(0f, Mathf.Sin(Mathf.PI * tc));
            // Note: OBJ import negates X to match Unity left-handed coords, so match that exact X sign here!
            float x = -CurveAmp * Mathf.Pow(sPi, 1.3f) * Mathf.Sin(2.0f * Mathf.PI * tc);
            float z = TunnelLen * tc;
            float y = TunnelRise * (3.0f * tc * tc - 2.0f * tc * tc * tc);
            return new Vector3(x, y, z);
        }

        // --------------------------------------------------------------------
        // Surgical Grass Knoll Cut, Intruder Clearing, Power Pole & Wire Relocation
        // --------------------------------------------------------------------
        private void DiscoverSiteTerrainAndObstacles()
        {
            var terrainRoot = ExpansionSceneCache.GetTerrainRoot();
            if (terrainRoot == null) return;
            Transform terrainTf = terrainRoot.transform;

            var mainColTf = terrainTf.Find("_COLLIDERS/THE Terrain Main COLLIDER");
            if (mainColTf == null) return;
            _siteLookupDone = true;

            _terrainMainCollider = mainColTf.GetComponent<Collider>();

            // Cache all visual grass hill MeshFilters via O(depth) Transform.Find (finds inactive children too!)
            CacheMeshFilter(_grassMeshFilters, terrainTf, "SOUTH SECTOR/_MAIN AREA/_CULLABLE - main area/Terrain - Main Area");
            CacheMeshFilter(_grassMeshFilters, terrainTf, "DRIVE SECTOR/ALWAYS ON/BAKE LAYERS/WATER - NO SHADOWS/_Combined Mesh [WATER - JUST RECEIEVE]");
            CacheMeshFilter(_grassMeshFilters, terrainTf, "DRIVE SECTOR/ALWAYS ON/ONLY FROM HOUSE/SIDE GRASS - East/_Combined Mesh [NOLIGHT - EAST SIDEGRASS nopanel]");
            CacheMeshFilter(_grassMeshFilters, terrainTf, "DRIVE SECTOR/ALWAYS ON/ONLY FROM HOUSE/SIDE GRASS - East/_Combined Mesh [NOLIGHT - EAST SIDEGRASS nopanel]/Terrain - Main Area East Sliver");
            CacheMeshFilter(_grassMeshFilters, terrainTf, "DRIVE SECTOR/ALWAYS ON/ONLY FROM HOUSE/SIDE GRASS - East/_Combined Mesh [NOLIGHT - EAST SIDEGRASS nopanel]/Terrain - Main Area");

            // Cache Addressables combined & rock meshes containing Road Rocks, intruding bush/boulders, and the base-game power pole
            CacheMeshFilter(_intruderMeshFilters, terrainTf, "DRIVE SECTOR/ALWAYS ON/BAKE LAYERS/WATER - CAST RECIEVE/Road Rocks");
            CacheMeshFilter(_intruderMeshFilters, terrainTf, "DRIVE SECTOR/HIDE FROM JUST CAMP/BAKE LAYERS/_Combined Mesh [WATER - NO SHADOWS]", _poleRelocationIntruderIds);
            CacheMeshFilter(_intruderMeshFilters, terrainTf, "DRIVE SECTOR/HIDE FROM JUST CAMP/BAKE LAYERS/_Combined Mesh [NO LIGHT]", _poleRelocationIntruderIds);
            CacheMeshFilter(_intruderMeshFilters, terrainTf, "DRIVE SECTOR/ALWAYS ON/ONLY FROM HOUSE/BAKE LAYERS/_Combined Mesh [WATER - JUST CAST]", _onlyFromHouseIntruderIds);
            CacheMeshFilter(_intruderMeshFilters, terrainTf, "DRIVE SECTOR/ALWAYS ON/ONLY FROM HOUSE/BAKE LAYERS/_Combined Mesh [WATER - NO SHADOWS]", _onlyFromHouseIntruderIds);
            CacheMeshFilter(_intruderMeshFilters, terrainTf, "DRIVE SECTOR/ALWAYS ON/ONLY FROM HOUSE/BAKE LAYERS/_Combined Mesh [NO LIGHT]", _onlyFromHouseIntruderIds);
            // Strip ONLY FROM ROAD's fake duplicate Stone Arbor & pine forest inside East Garden (X[55..84.3], Z>=17.5)
            // while preserving its Private Drive curb (Z[4.4..8.2]) and distant Grotto trees (X>=84.5)!
            CacheMeshFilter(_intruderMeshFilters, terrainTf, "DRIVE SECTOR/ALWAYS ON/ONLY FROM ROAD/BAKE LAYERS/_Combined Mesh [only from road NO LIGHT]", _onlyFromRoadIntruderIds);
            // Clear whole rock & grass tufts poking up through the stone DrivewayApproachStairs (Steps 0-1, world Z[0.80..1.72])
            CacheMeshFilter(_intruderMeshFilters, terrainTf, "DRIVE SECTOR/HIDE FROM HOUSE/HIDE FROM CAMP (and house)/ROCKS/Rock Cluster Drive 2/_Combined Mesh [Rock Cluster Drive 2 Cast Receive]", _driveApproachIntruderIds);
            CacheMeshFilter(_intruderMeshFilters, terrainTf, "DRIVE SECTOR/HIDE FROM HOUSE/HIDE FROM CAMP (and house)/ROCKS/Rock Cluster Drive 2/_Combined Mesh [Rock Cluster Drive 2 NO LIGHT]", _driveApproachIntruderIds);
            CacheMeshFilter(_intruderMeshFilters, terrainTf, "DRIVE SECTOR/HIDE FROM HOUSE/HIDE FROM CAMP (and house)/GRASS/Drive Grass House/_Combined Mesh [Drive Grass House]", _driveApproachIntruderIds);

            // Extend the 8 West-side overhead power wires (Wires 1/Cube..Cube (7)) from the old pole position (70.0, 13.0)
            // to the relocated pole at (+5.60, -0.35, -2.45) so they never dangle severed in mid-air above the Pergola roof!
            ExtendWestPowerWiresToRelocatedPole(terrainTf);

            // Hide standalone props clipping directly into the left plinth, stairs, or East conservatory glass wall
            CacheAndDisableObstacle(terrainTf, "DRIVE SECTOR/DRIVEWAY TREES/Tree_Leafy_01_LOD2 (14)");
            CacheAndDisableObstacle(terrainTf, "DRIVE SECTOR/HIDE FROM HOUSE/BAKE LAYERS/NO LIGHT (to be baked)/BUSHES/WILD BUSH");
            CacheAndDisableObstacle(terrainTf, "DRIVE SECTOR/HIDE FROM JUST CAMP/BAKE LAYERS/WATER - CAST RECIEVE/BOULDER A (1)");
            CacheAndDisableObstacle(terrainTf, "DRIVE SECTOR/HIDE FROM JUST CAMP/BAKE LAYERS/WATER - Shadows only/Rock ShadowCaster (6)");
        }

        private static void CacheMeshFilter(List<MeshFilter> list, Transform terrainTf, string relativePath, HashSet<int> tagIds = null)
        {
            var tf = terrainTf.Find(relativePath);
            if (tf == null) return;
            var mf = tf.GetComponent<MeshFilter>();
            if (mf != null)
            {
                list.Add(mf);
                tagIds?.Add(mf.GetInstanceID());
            }
        }

        private void CacheAndDisableObstacle(Transform terrainTf, string relativePath)
        {
            var tf = terrainTf.Find(relativePath);
            if (tf == null) return;
            var go = tf.gameObject;
            _disabledObstacles.Add(go);
            if (go.activeSelf) go.SetActive(false);
        }

        private void ExtendWestPowerWiresToRelocatedPole(Transform terrainTf)
        {
            if (_wires1Extended) return;
            var wiresTf = terrainTf.Find("DRIVE SECTOR/HIDE FROM HOUSE/BAKE LAYERS/NO LIGHT (to be baked)/Wires 1");
            if (wiresTf == null) return;

            Vector3 poleShift = new Vector3(5.60f, -0.35f, -2.45f);
            int extended = 0;
            int childCount = wiresTf.childCount;
            for (int i = 0; i < childCount; i++)
            {
                var t = wiresTf.GetChild(i);
                if (t == null) continue;

                // Each wire is a stretched unit Cube along its local X axis connecting Manor (X~53.6) -> Old Pole (X~70.0)
                Vector3 pNeg = t.TransformPoint(new Vector3(-0.5f, 0f, 0f));
                Vector3 pPos = t.TransformPoint(new Vector3( 0.5f, 0f, 0f));
                Vector3 manorEnd = pNeg.x < pPos.x ? pNeg : pPos;
                Vector3 poleEnd  = pNeg.x < pPos.x ? pPos : pNeg;

                // Idempotency guard: skip if already extended past X=72.5 or not one of the Manor->Pole wires
                if (manorEnd.x > 60.0f || poleEnd.x < 68.0f || poleEnd.x > 72.5f) continue;

                Vector3 oldDir = poleEnd - manorEnd;
                float oldLen = oldDir.magnitude;
                if (oldLen < 2.0f) continue;

                Vector3 newPoleEnd = poleEnd + poleShift;
                Vector3 newDir = newPoleEnd - manorEnd;
                float newLen = newDir.magnitude;
                if (newLen < 2.0f) continue;

                t.position = (manorEnd + newPoleEnd) * 0.5f;
                t.rotation = Quaternion.FromToRotation(oldDir / oldLen, newDir / newLen) * t.rotation;
                Vector3 ls = t.localScale;
                ls.x *= (newLen / oldLen);
                t.localScale = ls;
                extended++;
            }

            _wires1Extended = true;
            if (extended > 0)
                ExpansionCore.DebugInfo($"[EastGardenPergola] Extended {extended} West-side power wires cleanly to relocated pole.");
        }

        private void PatchPendingStreamedSiteMeshes()
        {
            // Keep cached clipping obstacles disabled even if a vanilla culling trigger tries to re-enable them
            for (int i = 0; i < _disabledObstacles.Count; i++)
            {
                var obs = _disabledObstacles[i];
                if (obs != null && obs.activeSelf)
                    obs.SetActive(false);
            }

            // 1. Depress grass hill meshes (including Terrain - Main Area East Sliver!) cleanly below Conservatory flagstones
            for (int m = 0; m < _grassMeshFilters.Count; m++)
            {
                var mf = _grassMeshFilters[m];
                if (mf == null) continue;
                var src = mf.sharedMesh;
                if (src == null || !src.isReadable) continue;
                int id = src.GetInstanceID();
                if (_patchedResultIds.Contains(id)) continue;
                if (_patchedMeshBySourceId.TryGetValue(id, out var cachedGrass))
                {
                    if (cachedGrass != null) mf.sharedMesh = cachedGrass;
                    continue;
                }

                try
                {
                    Transform tf = mf.transform;
                    bool isEastSideGrass = mf.gameObject.name.IndexOf("EAST SIDEGRASS", StringComparison.OrdinalIgnoreCase) >= 0;
                    bool isMainTerrain = string.Equals(mf.gameObject.name, "Terrain - Main Area", StringComparison.OrdinalIgnoreCase);

                    if (isEastSideGrass)
                    {
                        // Grass tuft cards: remove tufts inside EastNorth_Cove, past Z=99.8, or strictly inside the
                        // Pergola corridor footprint (leaving outer east hillside grass tufts intact on the restored slope!).
                        Vector3[] verts = src.vertices;
                        int subCount = src.subMeshCount;
                        int[][] filteredSubTris = null;
                        int removedTris = 0;

                        for (int s = 0; s < subCount; s++)
                        {
                            int[] tris = src.GetTriangles(s);
                            List<int> kept = null;
                            for (int ti = 0; ti < tris.Length; ti += 3)
                            {
                                int i0 = tris[ti], i1 = tris[ti + 1], i2 = tris[ti + 2];
                                Vector3 p0 = tf.TransformPoint(verts[i0]);
                                Vector3 p1 = tf.TransformPoint(verts[i1]);
                                Vector3 p2 = tf.TransformPoint(verts[i2]);

                                if (ShouldDropEastGrassVert(p0) || ShouldDropEastGrassVert(p1) || ShouldDropEastGrassVert(p2))
                                {
                                    if (kept == null)
                                    {
                                        kept = new List<int>(tris.Length);
                                        for (int k = 0; k < ti; k++) kept.Add(tris[k]);
                                    }
                                    removedTris++;
                                    continue;
                                }

                                if (kept != null)
                                {
                                    kept.Add(i0);
                                    kept.Add(i1);
                                    kept.Add(i2);
                                }
                            }

                            if (kept != null)
                            {
                                if (filteredSubTris == null) filteredSubTris = new int[subCount][];
                                filteredSubTris[s] = kept.ToArray();
                            }
                        }

                        if (removedTris > 0)
                        {
                            var patched = Object.Instantiate(src);
                            patched.name = src.name + "_CotR_Cut";
                            patched.hideFlags = HideFlags.DontUnloadUnusedAsset;
                            for (int s = 0; s < subCount; s++)
                            {
                                if (filteredSubTris[s] != null)
                                    patched.SetTriangles(filteredSubTris[s], s);
                            }
                            patched.RecalculateBounds();
                            mf.sharedMesh = patched;
                            _patchedMeshBySourceId[id] = patched;
                            _patchedResultIds.Add(patched.GetInstanceID());
                            ExpansionCore.DebugInfo($"[EastGardenPergola] Cut grass tufts on '{mf.gameObject.name}' ({removedTris} tuft tris removed).");
                        }
                        else
                        {
                            _patchedMeshBySourceId[id] = null;
                        }
                    }
                    else
                    {
                        // Continuous grass terrain surface (`Terrain - Main Area`, `always on WATER - JUST RECEIEVE`,
                        // `Terrain - Main Area East Sliver`): adaptively subdivide ONLY the coarse low-poly triangles
                        // crossing the Pergola corridor (T-junction-free green closure) so we depress strictly the
                        // Pergola bed and feather back to 100% original vanilla hillside within ~0.9m of the east plinth!
                        // That keeps the East Garden stone balustrade, relocated utility pole, and hillside pines 100% grounded.
                        var patched = BuildSubdividedPergolaTerrainMesh(src, tf, isMainTerrain, out int lowered, out int removedTris, out int addedVerts);
                        if (patched != null)
                        {
                            mf.sharedMesh = patched;
                            _patchedMeshBySourceId[id] = patched;
                            _patchedResultIds.Add(patched.GetInstanceID());
                            ExpansionCore.DebugInfo($"[EastGardenPergola] Cut subdivided terrain on '{mf.gameObject.name}' (+{addedVerts} verts, {lowered} lowered, {removedTris} cliff/curb tris removed).");
                        }
                        else
                        {
                            _patchedMeshBySourceId[id] = null;
                        }
                    }
                }
                catch (Exception ex)
                {
                    ExpansionCore.Log.Warning($"[EastGardenPergola] Grass cut on '{mf.gameObject.name}' failed: {ex.Message}");
                }
            }

            // 2. Relocate the base-game power pole (+5.6m East, -2.45m South along the exact collinear wire line!)
            //    AND clear intruding Road Rocks, bush & boulder geometry strictly inside our Conservatory's interior corridor!
            for (int m = 0; m < _intruderMeshFilters.Count; m++)
            {
                var mf = _intruderMeshFilters[m];
                if (mf == null) continue;
                var src = mf.sharedMesh;
                if (src == null || !src.isReadable) continue;
                int id = src.GetInstanceID();
                if (_patchedResultIds.Contains(id)) continue;
                if (_patchedMeshBySourceId.TryGetValue(id, out var cachedIntruder))
                {
                    if (cachedIntruder != null) mf.sharedMesh = cachedIntruder;
                    continue;
                }

                try
                {
                    // Materialize as managed Vector3[] once for Pass A pole relocation
                    Vector3[] verts = src.vertices;
                    Transform tf = mf.transform;
                    var isPoleVert = new bool[verts.Length];
                    int poleMoved = 0;
                    int removedTris = 0;
                    int mfId = mf.GetInstanceID();
                    bool isOnlyFromHouseMesh = _onlyFromHouseIntruderIds.Contains(mfId);
                    bool isOnlyFromRoadMesh = _onlyFromRoadIntruderIds.Contains(mfId);
                    bool hasRelocatablePole = _poleRelocationIntruderIds.Contains(mfId);
                    bool isDriveApproachIntruder = _driveApproachIntruderIds.Contains(mfId);
                    bool isDriveApproachRock = isDriveApproachIntruder && mf.gameObject.name.IndexOf("Rock", StringComparison.OrdinalIgnoreCase) >= 0;
                    bool isRoadRocks = string.Equals(mf.gameObject.name, "Road Rocks", StringComparison.OrdinalIgnoreCase);

                    if (hasRelocatablePole)
                    {
                        for (int i = 0; i < verts.Length; i++)
                        {
                            Vector3 wp = tf.TransformPoint(verts[i]);

                            // A. Base-game Power Pole (`HIDE FROM JUST CAMP/_Combined Mesh [WATER - NO SHADOWS]`, 4,504 verts
                            //    strictly in X[69.79..70.19], Y[0.78..9.80], Z[12.35..13.56]) and the pole-ends of the 8 East
                            //    overhead power wires (`HIDE FROM JUST CAMP/_Combined Mesh [NO LIGHT]`, 96 verts strictly in
                            //    X[69.94..70.09], Y[3.61..7.93], Z[12.41..13.48]).
                            //    Restrict strictly to these two meshes & tight pole bounds so adjacent boulders/outlines
                            //    (e.g. ONLY FROM HOUSE [WATER - JUST CAST]/[NO LIGHT] boulder at X[68.76..69.87], Z[11.87..12.71]
                            //    and East-flank boulder outline at X[70.48..74.82], Y<=2.53) are NEVER partially shifted/stretched!
                            if (wp.y >= 0.70f && wp.x >= 69.75f && wp.x <= 70.25f && wp.z >= 12.30f && wp.z <= 13.60f)
                            {
                                // Uniform shift onto the preserved natural eastern hillside (ground Y=+1.11 at (75.60, 10.50),
                                // placing the pole's bolted metal base Y[0.43..1.49] firmly embedded -0.68m into the turf!).
                                wp.x += 5.60f;
                                wp.y -= 0.35f;
                                wp.z -= 2.45f;
                                verts[i] = tf.InverseTransformPoint(wp);
                                isPoleVert[i] = true;
                                poleMoved++;
                            }
                        }
                    }

                    // B. Cleanly REMOVE (omit from submesh index buffers — zero stretched vertical boulder curtains!)
                    //    (1) ONLY FROM HOUSE perspective backdrop strips (floating forest cards Z=104..149 & mountain billboards Z=221..291),
                    //        north-facing East Garden balustrade/ivy (Z=97.5..101.6), and buried East balustrade panels
                    //        north of the Z=88.44..89.36 pier inside OrindianRuins_CliffPlinth;
                    //    (2) Intruding Road Rocks, bushes, interior boulders, West-flank boulder (X[64.3..68.2], Z[6.3..10.3]),
                    //        AND East-flank boulder (X[70.35..75.0], Z[10.5..15.0], Y<=2.65) cleanly without ever slicing mid-mesh!
                    int subCount = src.subMeshCount;
                    int[][] filteredSubTris = null;
                    // For Road Rocks, propagate intruder drops to whole connected boulder components (maxX <= 76.5m)
                    // so boulders flanking the SE Pergola window (e.g. X[70.00..73.49] & X[71.32..75.92]) are removed
                    // cleanly as whole pieces instead of being sliced open into hollow shells!
                    HashSet<(int, int, int)> roadRockDropVertKeys = null;
                    if (isRoadRocks)
                        roadRockDropVertKeys = BuildRoadRocksWholeBoulderDropKeys(src, verts, tf);

                    for (int s = 0; s < subCount; s++)
                    {
                        int[] tris = src.GetTriangles(s);
                        List<int> kept = null;
                        for (int ti = 0; ti < tris.Length; ti += 3)
                        {
                            int i0 = tris[ti], i1 = tris[ti + 1], i2 = tris[ti + 2];
                            Vector3 p0 = tf.TransformPoint(verts[i0]);
                            Vector3 p1 = tf.TransformPoint(verts[i1]);
                            Vector3 p2 = tf.TransformPoint(verts[i2]);

                            bool dropTri = false;
                            if (roadRockDropVertKeys != null &&
                                (roadRockDropVertKeys.Contains(QuantizeRockVert(p0)) ||
                                 roadRockDropVertKeys.Contains(QuantizeRockVert(p1)) ||
                                 roadRockDropVertKeys.Contains(QuantizeRockVert(p2))))
                            {
                                dropTri = true;
                            }
                            else if (isDriveApproachIntruder)
                            {
                                dropTri = isDriveApproachRock
                                    ? (ShouldDropDriveApproachRockVert(p0) || ShouldDropDriveApproachRockVert(p1) || ShouldDropDriveApproachRockVert(p2))
                                    : (ShouldDropDriveApproachGrassVert(p0) || ShouldDropDriveApproachGrassVert(p1) || ShouldDropDriveApproachGrassVert(p2));
                            }
                            else if (isOnlyFromRoadMesh &&
                                (ShouldDropOnlyFromRoadProxyVert(p0) || ShouldDropOnlyFromRoadProxyVert(p1) || ShouldDropOnlyFromRoadProxyVert(p2)))
                            {
                                dropTri = true;
                            }
                            else if (isOnlyFromHouseMesh &&
                                (ShouldDropOnlyFromHouseNorthVert(p0) || ShouldDropOnlyFromHouseNorthVert(p1) || ShouldDropOnlyFromHouseNorthVert(p2)))
                            {
                                dropTri = true;
                            }
                            else if (!isPoleVert[i0] && !isPoleVert[i1] && !isPoleVert[i2])
                            {
                                if (ShouldDropPergolaIntruderVert(p0) || ShouldDropPergolaIntruderVert(p1) || ShouldDropPergolaIntruderVert(p2))
                                {
                                    dropTri = true;
                                }
                                else
                                {
                                    float minX = Mathf.Min(p0.x, Mathf.Min(p1.x, p2.x));
                                    float maxX = Mathf.Max(p0.x, Mathf.Max(p1.x, p2.x));
                                    float minZ = Mathf.Min(p0.z, Mathf.Min(p1.z, p2.z));
                                    float maxZ = Mathf.Max(p0.z, Mathf.Max(p1.z, p2.z));
                                    if (!(maxX < 66.2f || minX > 72.2f || maxZ < 1.8f || minZ > 21.0f))
                                    {
                                        float cz = Mathf.Clamp((p0.z + p1.z + p2.z) / 3f, 3.2f, 21.2f);
                                        float ct = Mathf.Clamp01((cz - PergolaOrigin.z) / TunnelLen);
                                        Vector3 curveC = PergolaOrigin + LocalCurvePos(ct);
                                        if (!(maxX < curveC.x - 2.35f || minX > curveC.x + 2.35f))
                                        {
                                            float maxY = Mathf.Max(p0.y, Mathf.Max(p1.y, p2.y));
                                            float minY = Mathf.Min(p0.y, Mathf.Min(p1.y, p2.y));
                                            if (maxY > curveC.y - 0.10f && minY < curveC.y + 3.20f)
                                                dropTri = true;
                                        }
                                    }
                                }
                            }

                            if (dropTri)
                            {
                                if (kept == null)
                                {
                                    kept = new List<int>(tris.Length);
                                    for (int k = 0; k < ti; k++) kept.Add(tris[k]);
                                }
                                removedTris++;
                                continue;
                            }

                            if (kept != null)
                            {
                                kept.Add(i0);
                                kept.Add(i1);
                                kept.Add(i2);
                            }
                        }

                        if (kept != null)
                        {
                            if (filteredSubTris == null) filteredSubTris = new int[subCount][];
                            filteredSubTris[s] = kept.ToArray();
                        }
                    }

                    if (poleMoved > 0 || removedTris > 0)
                    {
                        Mesh patched;
                        int capTris = 0;
                        if (isRoadRocks)
                        {
                            patched = BuildPatchedRoadRocksMeshWithWestNotchCap(src, tf, filteredSubTris, out capTris);
                        }
                        else
                        {
                            patched = Object.Instantiate(src);
                            patched.name = src.name + "_CotR_Cleared";
                            patched.hideFlags = HideFlags.DontUnloadUnusedAsset;
                            if (poleMoved > 0)
                                patched.vertices = verts;
                            if (filteredSubTris != null)
                            {
                                for (int s = 0; s < subCount; s++)
                                {
                                    if (filteredSubTris[s] != null)
                                        patched.SetTriangles(filteredSubTris[s], s);
                                }
                            }
                            patched.RecalculateBounds();
                        }
                        mf.sharedMesh = patched;
                        _patchedMeshBySourceId[id] = patched;
                        _patchedResultIds.Add(patched.GetInstanceID());
                        ExpansionCore.DebugInfo($"[EastGardenPergola] Patched '{mf.gameObject.name}': poleVertsMoved={poleMoved}, intruderAndBackdropTrisRemoved={removedTris}{(capTris > 0 ? $", notchCapTris={capTris}" : "")}.");
                    }
                    else
                    {
                        _patchedMeshBySourceId[id] = null;
                    }
                }
                catch (Exception ex)
                {
                    ExpansionCore.Log.Warning($"[EastGardenPergola] Intruder/pole patch on '{mf.gameObject.name}' failed: {ex.Message}");
                }
            }
        }

        private static (int, int, int) QuantizeRockVert(Vector3 wp)
        {
            return (Mathf.RoundToInt(wp.x * 50f), Mathf.RoundToInt(wp.y * 50f), Mathf.RoundToInt(wp.z * 50f));
        }

        private static Mesh BuildPatchedRoadRocksMeshWithWestNotchCap(
            Mesh src, Transform tf, int[][] filteredSubTris, out int capTris)
        {
            // Seal the open inverted-V west notch on the preserved vanilla Road Rocks boulder (X[71.32..75.92],
            // Z[2.61..6.76]) exposed when the adjacent entrance-blocking boulder (X[70.00..73.49]) is removed.
            // Appends 5 flat-shaded triangles directly to Road Rocks so material, UV2, lighting, and shadows match 1:1.
            capTris = 0;
            Vector3[] srcVerts = src.vertices;
            int vLen = srcVerts != null ? srcVerts.Length : 0;
            int subCount = src.subMeshCount;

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

            var verts = new List<Vector3>(vLen + 24);
            for (int i = 0; i < vLen; i++) verts.Add(srcVerts[i]);

            List<Vector3> normals = hasNormals ? new List<Vector3>(vLen + 24) : null;
            if (hasNormals) for (int i = 0; i < vLen; i++) normals.Add(srcNormals[i]);

            List<Vector4> tangents = hasTangents ? new List<Vector4>(vLen + 24) : null;
            if (hasTangents) for (int i = 0; i < vLen; i++) tangents.Add(srcTangents[i]);

            List<Color32> colors = hasColors ? new List<Color32>(vLen + 24) : null;
            if (hasColors) for (int i = 0; i < vLen; i++) colors.Add(srcColors[i]);

            List<Vector2> uv1 = hasUv1 ? new List<Vector2>(vLen + 24) : null;
            if (hasUv1) for (int i = 0; i < vLen; i++) uv1.Add(srcUv1[i]);

            List<Vector2> uv2 = hasUv2 ? new List<Vector2>(vLen + 24) : null;
            if (hasUv2) for (int i = 0; i < vLen; i++) uv2.Add(srcUv2[i]);

            List<Vector2> uv3 = hasUv3 ? new List<Vector2>(vLen + 24) : null;
            if (hasUv3) for (int i = 0; i < vLen; i++) uv3.Add(srcUv3[i]);

            List<Vector2> uv4 = hasUv4 ? new List<Vector2>(vLen + 24) : null;
            if (hasUv4) for (int i = 0; i < vLen; i++) uv4.Add(srcUv4[i]);

            // Snap each notch boundary anchor to the exact existing Road Rocks vertex (within 0.20m) for zero seam crack
            Vector3[] targetAnchors =
            {
                new Vector3(72.86f, -2.76f, 2.82f), // A: front lower edge
                new Vector3(72.68f, -1.32f, 3.70f), // B: front mid-notch
                new Vector3(72.80f,  0.08f, 4.12f), // C: V-notch apex
                new Vector3(71.62f, -1.40f, 5.24f), // D: rear lower notch
                new Vector3(71.32f, -0.60f, 5.92f), // E: rear shoulder
            };
            var matchedWorld = new Vector3[targetAnchors.Length];
            var matchedIdx = new int[targetAnchors.Length];
            var bestDistSq = new float[targetAnchors.Length];
            for (int k = 0; k < targetAnchors.Length; k++)
            {
                matchedWorld[k] = targetAnchors[k];
                matchedIdx[k] = -1;
                bestDistSq[k] = 0.04f; // 0.20m max snap radius
            }

            for (int i = 0; i < vLen; i++)
            {
                Vector3 wp = tf.TransformPoint(srcVerts[i]);
                if (wp.x < 71.0f || wp.x > 73.2f || wp.z < 2.5f || wp.z > 6.2f) continue;
                for (int k = 0; k < targetAnchors.Length; k++)
                {
                    float dSq = (wp - targetAnchors[k]).sqrMagnitude;
                    if (dSq < bestDistSq[k])
                    {
                        bestDistSq[k] = dSq;
                        matchedWorld[k] = wp;
                        matchedIdx[k] = i;
                    }
                }
            }

            int refIdx = matchedIdx[2] >= 0 ? matchedIdx[2] : (matchedIdx[1] >= 0 ? matchedIdx[1] : 0);
            int[] baseSub0 = (filteredSubTris != null && subCount > 0 && filteredSubTris[0] != null)
                ? filteredSubTris[0]
                : (subCount > 0 ? src.GetTriangles(0) : Array.Empty<int>());
            var sub0List = new List<int>(baseSub0.Length + 24);
            for (int i = 0; i < baseSub0.Length; i++) sub0List.Add(baseSub0[i]);

            if (matchedIdx[2] >= 0 && subCount > 0)
            {
                Vector3 wA = matchedWorld[0];
                Vector3 wB = matchedWorld[1];
                Vector3 wC = matchedWorld[2];
                Vector3 wD = matchedWorld[3];
                Vector3 wE = matchedWorld[4];
                // Convex rock shoulder + grounded base deeply buried below the grass (Y=-2.76) and >=0.70m east of Pergola plinth
                Vector3 wM  = new Vector3(71.95f, -1.25f, 4.15f);
                Vector3 wG1 = new Vector3(71.95f, -2.76f, 3.65f);
                Vector3 wG2 = new Vector3(71.60f, -2.76f, 5.25f);
                Vector3 wF  = new Vector3(71.50f, -2.76f, 5.92f);
                Vector3 outwardRef = new Vector3(-1f, 0.20f, -0.35f);

                AppendFlatRockCapTri(wB, wM,  wC,  outwardRef, tf, refIdx, verts, normals, tangents, colors, uv1, uv2, uv3, uv4, sub0List);
                AppendFlatRockCapTri(wC, wM,  wD,  outwardRef, tf, refIdx, verts, normals, tangents, colors, uv1, uv2, uv3, uv4, sub0List);
                AppendFlatRockCapTri(wA, wG1, wB,  outwardRef, tf, refIdx, verts, normals, tangents, colors, uv1, uv2, uv3, uv4, sub0List);
                AppendFlatRockCapTri(wB, wG1, wM,  outwardRef, tf, refIdx, verts, normals, tangents, colors, uv1, uv2, uv3, uv4, sub0List);
                AppendFlatRockCapTri(wM, wG1, wG2, outwardRef, tf, refIdx, verts, normals, tangents, colors, uv1, uv2, uv3, uv4, sub0List);
                AppendFlatRockCapTri(wM, wG2, wD,  outwardRef, tf, refIdx, verts, normals, tangents, colors, uv1, uv2, uv3, uv4, sub0List);
                AppendFlatRockCapTri(wD, wG2, wE,  outwardRef, tf, refIdx, verts, normals, tangents, colors, uv1, uv2, uv3, uv4, sub0List);
                AppendFlatRockCapTri(wE, wG2, wF,  outwardRef, tf, refIdx, verts, normals, tangents, colors, uv1, uv2, uv3, uv4, sub0List);
                capTris = 8;
            }

            var patched = new Mesh
            {
                name = src.name + "_CotR_Cleared",
                hideFlags = HideFlags.DontUnloadUnusedAsset,
                indexFormat = verts.Count > 65535 ? IndexFormat.UInt32 : src.indexFormat,
            };
            patched.vertices = verts.ToArray();
            if (hasNormals) patched.normals = normals.ToArray();
            if (hasTangents) patched.tangents = tangents.ToArray();
            if (hasColors) patched.colors32 = colors.ToArray();
            if (hasUv1) patched.uv = uv1.ToArray();
            if (hasUv2) patched.uv2 = uv2.ToArray();
            if (hasUv3) patched.uv3 = uv3.ToArray();
            if (hasUv4) patched.uv4 = uv4.ToArray();

            patched.subMeshCount = subCount;
            if (subCount > 0)
                patched.SetTriangles(sub0List.ToArray(), 0);
            for (int s = 1; s < subCount; s++)
            {
                int[] st = (filteredSubTris != null && filteredSubTris[s] != null)
                    ? filteredSubTris[s]
                    : src.GetTriangles(s);
                patched.SetTriangles(st, s);
            }
            patched.RecalculateBounds();
            return patched;
        }

        private static void AppendFlatRockCapTri(
            Vector3 w0, Vector3 w1, Vector3 w2, Vector3 outwardRef, Transform tf, int refIdx,
            List<Vector3> verts, List<Vector3> normals, List<Vector4> tangents, List<Color32> colors,
            List<Vector2> uv1, List<Vector2> uv2, List<Vector2> uv3, List<Vector2> uv4, List<int> tris)
        {
            Vector3 fn = Vector3.Cross(w1 - w0, w2 - w0);
            if (fn.sqrMagnitude < 1e-8f) return;
            fn.Normalize();
            if (Vector3.Dot(fn, outwardRef) < 0f)
            {
                Vector3 tmp = w1;
                w1 = w2;
                w2 = tmp;
                fn = -fn;
            }

            Vector3 localN = tf.InverseTransformDirection(fn).normalized;
            int bIdx = verts.Count;
            Vector3[] ws = { w0, w1, w2 };
            for (int i = 0; i < 3; i++)
            {
                verts.Add(tf.InverseTransformPoint(ws[i]));
                if (normals != null) normals.Add(localN);
                if (tangents != null) tangents.Add(tangents[refIdx]);
                if (colors != null) colors.Add(colors[refIdx]);
                if (uv1 != null) uv1.Add(uv1[refIdx]);
                if (uv2 != null) uv2.Add(uv2[refIdx]);
                if (uv3 != null) uv3.Add(uv3[refIdx]);
                if (uv4 != null) uv4.Add(uv4[refIdx]);
            }
            tris.Add(bIdx);
            tris.Add(bIdx + 1);
            tris.Add(bIdx + 2);
        }

        private static HashSet<(int, int, int)> BuildRoadRocksWholeBoulderDropKeys(Mesh src, Vector3[] verts, Transform tf)
        {
            // Collect all Road Rocks triangles near the Pergola corridor (X[64..77], Z[1.5..16.5]) and flood-fill
            // vertex-adjacent components. Any component that touches ShouldDropPergolaIntruderVert AND stays within
            // maxX <= 76.5m (protecting the large eastern cliff wall at X[74.23..83.88]) is dropped as a whole boulder.
            var adj = new Dictionary<(int, int, int), List<(int, int, int)>>(512);
            var seeds = new HashSet<(int, int, int)>();
            int subCount = src.subMeshCount;
            for (int s = 0; s < subCount; s++)
            {
                int[] tris = src.GetTriangles(s);
                for (int ti = 0; ti < tris.Length; ti += 3)
                {
                    Vector3 p0 = tf.TransformPoint(verts[tris[ti]]);
                    Vector3 p1 = tf.TransformPoint(verts[tris[ti + 1]]);
                    Vector3 p2 = tf.TransformPoint(verts[tris[ti + 2]]);
                    float maxX = Mathf.Max(p0.x, Mathf.Max(p1.x, p2.x));
                    float minX = Mathf.Min(p0.x, Mathf.Min(p1.x, p2.x));
                    float maxZ = Mathf.Max(p0.z, Mathf.Max(p1.z, p2.z));
                    float minZ = Mathf.Min(p0.z, Mathf.Min(p1.z, p2.z));
                    if (maxX < 64.0f || minX > 85.0f || maxZ < 1.0f || minZ > 21.5f) continue;

                    var k0 = QuantizeRockVert(p0);
                    var k1 = QuantizeRockVert(p1);
                    var k2 = QuantizeRockVert(p2);
                    AddRockEdge(adj, k0, k1);
                    AddRockEdge(adj, k1, k2);
                    AddRockEdge(adj, k2, k0);

                    if (ShouldDropPergolaIntruderVert(p0)) seeds.Add(k0);
                    if (ShouldDropPergolaIntruderVert(p1)) seeds.Add(k1);
                    if (ShouldDropPergolaIntruderVert(p2)) seeds.Add(k2);
                }
            }

            if (seeds.Count == 0) return null;

            var visited = new HashSet<(int, int, int)>();
            var dropKeys = new HashSet<(int, int, int)>();
            var queue = new Queue<(int, int, int)>();
            var comp = new List<(int, int, int)>(128);

            foreach (var seed in seeds)
            {
                if (visited.Contains(seed)) continue;
                comp.Clear();
                queue.Clear();
                visited.Add(seed);
                queue.Enqueue(seed);
                int maxQx = seed.Item1;

                while (queue.Count > 0)
                {
                    var cur = queue.Dequeue();
                    comp.Add(cur);
                    if (cur.Item1 > maxQx) maxQx = cur.Item1;
                    if (!adj.TryGetValue(cur, out var nbs)) continue;
                    for (int i = 0; i < nbs.Count; i++)
                    {
                        var nb = nbs[i];
                        if (visited.Add(nb))
                            queue.Enqueue(nb);
                    }
                }

                // Protect large eastern cliff formations (maxX > 76.5m) from whole-component removal
                if (maxQx <= Mathf.RoundToInt(76.5f * 50f))
                {
                    for (int i = 0; i < comp.Count; i++)
                        dropKeys.Add(comp[i]);
                }
            }

            return dropKeys.Count > 0 ? dropKeys : null;
        }

        private static void AddRockEdge(Dictionary<(int, int, int), List<(int, int, int)>> adj, (int, int, int) a, (int, int, int) b)
        {
            if (a.Equals(b)) return;
            if (!adj.TryGetValue(a, out var la)) { la = new List<(int, int, int)>(6); adj[a] = la; }
            la.Add(b);
            if (!adj.TryGetValue(b, out var lb)) { lb = new List<(int, int, int)>(6); adj[b] = lb; }
            lb.Add(a);
        }

        private static bool IsBuriedNorthCurbFlangeVert(Vector3 wp)
        {
            return wp.x >= 62.80f && wp.x <= 66.20f && wp.z >= 2.52f && wp.z <= 2.66f && wp.y >= -1.85f && wp.y <= -1.45f;
        }

        private static bool ShouldDropDriveApproachRockVert(Vector3 wp)
        {
            // Whole isolated boulder in Rock Cluster Drive 2 (Cast Receive + NO LIGHT outline) at X[69.61..71.03], Z[0.21..1.85]
            // protruding +0.38m above ApproachStep_0/1 on the right side of DrivewayApproachStairs (next rock is at X>=71.78).
            return wp.x >= 69.50f && wp.x <= 71.20f && wp.z >= 0.15f && wp.z <= 1.95f && wp.y >= -2.85f && wp.y <= -1.75f;
        }

        private static bool ShouldDropDriveApproachGrassVert(Vector3 wp)
        {
            // Grass tufts in Drive Grass House poking up through DrivewayApproachStairs Steps 0-4 (world X[67.15..71.25], Z[0.72..3.20]).
            return wp.x >= 67.10f && wp.x <= 71.30f && wp.z >= 0.72f && wp.z <= 3.20f && wp.y >= -2.55f && wp.y <= -1.00f;
        }

        private static bool ShouldDropNorthCliffWaterVert(Vector3 wp)
        {
            // Drop hillside triangles extending strictly north of the Z=100.0 flat East Garden lawn edge
            // (extended across X[50..235], Z(100.15..195] so distant NE valley billboards never float)
            // AND elevated eastern bank triangles (X>=76.5, Y>0.35) overlapping Orindian Ruins,
            // while preserving all 6 flat Y=0.00 lawn triangles (X[60..77], Z[90..100]) 100% intact!
            if (wp.x >= 50.0f && wp.x <= 235.0f && wp.z > 100.15f && wp.z <= 195.0f)
                return true;
            if (wp.x >= 76.5f && wp.x <= 92.0f && wp.z >= 84.0f && wp.z <= 105.0f && wp.y > 0.35f)
                return true;
            return false;
        }

        private static bool ShouldDropOnlyFromRoadProxyVert(Vector3 wp)
        {
            // Strip ONLY FROM ROAD's low-detail fake duplicate Stone Arbor & giant pine wall inside East Garden
            // (X[58..84], Z[19..105]) and distant northern forest cards (Z[105..134]), while preserving the
            // natural Bequest_Bush cluster (X[72.82..76.69], Z[4.45..8.22]) seated cleanly on the restored hillside!
            if (wp.x >= 55.0f && wp.x <= 84.3f && wp.z >= 17.5f) return true;
            if (wp.z >= 101.6f && wp.x >= 25.0f && wp.x <= 125.0f) return true;
            return false;
        }

        private static bool ShouldDropOnlyFromHouseNorthVert(Vector3 wp)
        {
            // 1. All floating north-of-garden forest cards (Z=104..149), boulders (Z=103..115), and mountain billboards (Z=221..291)
            if (wp.z >= 101.60f) return true;
            // 2. Vanilla East Garden north-facing balustrade, piers, ivy & buried rocks inside OrindianRuins_CliffPlinth
            if (wp.z >= 97.50f && wp.x >= 55.0f && wp.x <= 86.0f) return true;
            // 3. East-edge balustrade panels & Z=88.45..89.36 pier buried inside OrindianRuins_CliffPlinth NE shoulder
            if (wp.z >= 88.20f && wp.x >= 71.8f && wp.x <= 76.0f) return true;
            // 4. Distant east-side perspective forest/mountain cards (X>=90, all Z) that float mid-air over
            //    Private Drive, Blackbridge Grotto & the eastern alpine valley when ONLY FROM HOUSE is active!
            if (wp.x >= 90.0f) return true;
            return false;
        }

        private static bool ShouldDropEastGrassVert(Vector3 wp)
        {
            if (wp.z >= 99.80f) return true;
            if (wp.x >= 59.5f && wp.x <= 64.2f && wp.z >= 91.5f && wp.z <= 101.5f) return true;
            if (wp.x >= 64.2f && wp.z >= 87.5f) return true;
            // Drop hillside grass tufts strictly inside the Pergola corridor footprint (X within 2.45m of centerline),
            // preserving natural grass tufts across the restored eastern hillside (X >= curveX + 2.45m)!
            if (wp.z >= 2.8f && wp.z <= 20.4f && wp.x >= 65.5f && wp.x <= 73.2f)
            {
                float t = Mathf.Clamp01((wp.z - PergolaOrigin.z) / TunnelLen);
                Vector3 curveW = PergolaOrigin + LocalCurvePos(t);
                if (Mathf.Abs(wp.x - curveW.x) <= 2.45f)
                    return true;
            }
            return false;
        }

        private static Mesh BuildSubdividedPergolaTerrainMesh(
            Mesh src, Transform tf, bool isMainTerrain,
            out int loweredCount, out int removedTris, out int addedVerts)
        {
            loweredCount = 0;
            removedTris = 0;
            addedVerts = 0;

            Vector3[] srcVerts = src.vertices;
            int vLen = srcVerts != null ? srcVerts.Length : 0;
            if (vLen == 0) return null;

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

            var verts = new List<Vector3>(vLen + 1024);
            var worldVerts = new List<Vector3>(vLen + 1024);
            for (int i = 0; i < vLen; i++)
            {
                verts.Add(srcVerts[i]);
                worldVerts.Add(tf.TransformPoint(srcVerts[i]));
            }

            List<Vector3> normals = hasNormals ? new List<Vector3>(vLen + 1024) : null;
            if (hasNormals) for (int i = 0; i < vLen; i++) normals.Add(srcNormals[i]);

            List<Vector4> tangents = hasTangents ? new List<Vector4>(vLen + 1024) : null;
            if (hasTangents) for (int i = 0; i < vLen; i++) tangents.Add(srcTangents[i]);

            List<Color32> colors = hasColors ? new List<Color32>(vLen + 1024) : null;
            if (hasColors) for (int i = 0; i < vLen; i++) colors.Add(srcColors[i]);

            List<Vector2> uv1 = hasUv1 ? new List<Vector2>(vLen + 1024) : null;
            if (hasUv1) for (int i = 0; i < vLen; i++) uv1.Add(srcUv1[i]);

            List<Vector2> uv2 = hasUv2 ? new List<Vector2>(vLen + 1024) : null;
            if (hasUv2) for (int i = 0; i < vLen; i++) uv2.Add(srcUv2[i]);

            List<Vector2> uv3 = hasUv3 ? new List<Vector2>(vLen + 1024) : null;
            if (hasUv3) for (int i = 0; i < vLen; i++) uv3.Add(srcUv3[i]);

            List<Vector2> uv4 = hasUv4 ? new List<Vector2>(vLen + 1024) : null;
            if (hasUv4) for (int i = 0; i < vLen; i++) uv4.Add(srcUv4[i]);

            int subCount = src.subMeshCount;
            var subTris = new List<int>[subCount];
            for (int s = 0; s < subCount; s++)
            {
                int[] raw = src.GetTriangles(s);
                var list = new List<int>(raw != null ? raw.Length + 256 : 0);
                if (raw != null)
                {
                    for (int ti = 0; ti + 2 < raw.Length; ti += 3)
                    {
                        int i0 = raw[ti], i1 = raw[ti + 1], i2 = raw[ti + 2];
                        Vector3 p0 = worldVerts[i0], p1 = worldVerts[i1], p2 = worldVerts[i2];
                        bool drop = (isMainTerrain && s == 2)
                            ? (IsBuriedNorthCurbFlangeVert(p0) || IsBuriedNorthCurbFlangeVert(p1) || IsBuriedNorthCurbFlangeVert(p2))
                            : (ShouldDropNorthCliffWaterVert(p0) || ShouldDropNorthCliffWaterVert(p1) || ShouldDropNorthCliffWaterVert(p2));
                        if (drop)
                        {
                            removedTris++;
                            continue;
                        }
                        list.Add(i0);
                        list.Add(i1);
                        list.Add(i2);
                    }
                }
                subTris[s] = list;
            }

            // 3-level adaptive T-junction-free midpoint subdivision strictly on non-curb triangles overlapping
            // the Pergola corridor X[64.0..76.5], Z[2.0..21.5] with XZ edge length > 1.10m.
            for (int lvl = 0; lvl < 3; lvl++)
            {
                var selectedBySub = new HashSet<int>[subCount];
                var splitQEdges = new HashSet<((int, int, int), (int, int, int))>();
                int selectedTotal = 0;

                for (int s = 0; s < subCount; s++)
                {
                    if (isMainTerrain && s == 2) continue;
                    var tris = subTris[s];
                    for (int ti = 0; ti + 2 < tris.Count; ti += 3)
                    {
                        int a = tris[ti], b = tris[ti + 1], c = tris[ti + 2];
                        Vector3 va = worldVerts[a], vb = worldVerts[b], vc = worldVerts[c];
                        float maxX = Mathf.Max(va.x, Mathf.Max(vb.x, vc.x));
                        float minX = Mathf.Min(va.x, Mathf.Min(vb.x, vc.x));
                        if (maxX < 64.0f || minX > 76.5f) continue;
                        float maxZ = Mathf.Max(va.z, Mathf.Max(vb.z, vc.z));
                        float minZ = Mathf.Min(va.z, Mathf.Min(vb.z, vc.z));
                        if (maxZ < 2.0f || minZ > 21.5f) continue;
                        float maxY = Mathf.Max(va.y, Mathf.Max(vb.y, vc.y));
                        float minY = Mathf.Min(va.y, Mathf.Min(vb.y, vc.y));
                        if (maxY < -3.0f || minY > 5.0f) continue;

                        float e0 = (va.x - vb.x) * (va.x - vb.x) + (va.z - vb.z) * (va.z - vb.z);
                        float e1 = (vb.x - vc.x) * (vb.x - vc.x) + (vb.z - vc.z) * (vb.z - vc.z);
                        float e2 = (vc.x - va.x) * (vc.x - va.x) + (vc.z - va.z) * (vc.z - va.z);
                        if (e0 <= 1.21f && e1 <= 1.21f && e2 <= 1.21f) continue;

                        if (selectedBySub[s] == null) selectedBySub[s] = new HashSet<int>();
                        selectedBySub[s].Add(ti);
                        selectedTotal++;
                        splitQEdges.Add(QuantizeTerrainEdge(va, vb));
                        splitQEdges.Add(QuantizeTerrainEdge(vb, vc));
                        splitQEdges.Add(QuantizeTerrainEdge(vc, va));
                    }
                }

                if (selectedTotal == 0) break;

                var edgeMidCache = new Dictionary<(int, int), int>(selectedTotal * 3);
                for (int s = 0; s < subCount; s++)
                {
                    if (isMainTerrain && s == 2) continue;
                    var tris = subTris[s];
                    var sel = selectedBySub[s];
                    var nextTris = new List<int>(tris.Count + (sel != null ? sel.Count * 9 : 32));

                    for (int ti = 0; ti + 2 < tris.Count; ti += 3)
                    {
                        int a = tris[ti], b = tris[ti + 1], c = tris[ti + 2];
                        if (sel != null && sel.Contains(ti))
                        {
                            int ab = GetOrAddTerrainMidpoint(a, b, edgeMidCache, verts, worldVerts, normals, tangents, colors, uv1, uv2, uv3, uv4);
                            int bc = GetOrAddTerrainMidpoint(b, c, edgeMidCache, verts, worldVerts, normals, tangents, colors, uv1, uv2, uv3, uv4);
                            int ca = GetOrAddTerrainMidpoint(c, a, edgeMidCache, verts, worldVerts, normals, tangents, colors, uv1, uv2, uv3, uv4);
                            nextTris.Add(a);  nextTris.Add(ab); nextTris.Add(ca);
                            nextTris.Add(ab); nextTris.Add(b);  nextTris.Add(bc);
                            nextTris.Add(ca); nextTris.Add(bc); nextTris.Add(c);
                            nextTris.Add(ab); nextTris.Add(bc); nextTris.Add(ca);
                            continue;
                        }

                        // Green closure on adjacent un-subdivided triangles sharing a split edge (zero T-junctions!)
                        bool sAb = splitQEdges.Contains(QuantizeTerrainEdge(worldVerts[a], worldVerts[b]));
                        bool sBc = splitQEdges.Contains(QuantizeTerrainEdge(worldVerts[b], worldVerts[c]));
                        bool sCa = splitQEdges.Contains(QuantizeTerrainEdge(worldVerts[c], worldVerts[a]));
                        int cnt = (sAb ? 1 : 0) + (sBc ? 1 : 0) + (sCa ? 1 : 0);
                        if (cnt == 0)
                        {
                            nextTris.Add(a); nextTris.Add(b); nextTris.Add(c);
                        }
                        else if (cnt == 1)
                        {
                            if (sAb)
                            {
                                int m = GetOrAddTerrainMidpoint(a, b, edgeMidCache, verts, worldVerts, normals, tangents, colors, uv1, uv2, uv3, uv4);
                                nextTris.Add(a); nextTris.Add(m); nextTris.Add(c);
                                nextTris.Add(m); nextTris.Add(b); nextTris.Add(c);
                            }
                            else if (sBc)
                            {
                                int m = GetOrAddTerrainMidpoint(b, c, edgeMidCache, verts, worldVerts, normals, tangents, colors, uv1, uv2, uv3, uv4);
                                nextTris.Add(a); nextTris.Add(b); nextTris.Add(m);
                                nextTris.Add(a); nextTris.Add(m); nextTris.Add(c);
                            }
                            else
                            {
                                int m = GetOrAddTerrainMidpoint(c, a, edgeMidCache, verts, worldVerts, normals, tangents, colors, uv1, uv2, uv3, uv4);
                                nextTris.Add(a); nextTris.Add(b); nextTris.Add(m);
                                nextTris.Add(m); nextTris.Add(b); nextTris.Add(c);
                            }
                        }
                        else if (cnt == 2)
                        {
                            if (!sAb)
                            {
                                int mbc = GetOrAddTerrainMidpoint(b, c, edgeMidCache, verts, worldVerts, normals, tangents, colors, uv1, uv2, uv3, uv4);
                                int mca = GetOrAddTerrainMidpoint(c, a, edgeMidCache, verts, worldVerts, normals, tangents, colors, uv1, uv2, uv3, uv4);
                                nextTris.Add(a);   nextTris.Add(b);   nextTris.Add(mbc);
                                nextTris.Add(a);   nextTris.Add(mbc); nextTris.Add(mca);
                                nextTris.Add(mca); nextTris.Add(mbc); nextTris.Add(c);
                            }
                            else if (!sBc)
                            {
                                int mab = GetOrAddTerrainMidpoint(a, b, edgeMidCache, verts, worldVerts, normals, tangents, colors, uv1, uv2, uv3, uv4);
                                int mca = GetOrAddTerrainMidpoint(c, a, edgeMidCache, verts, worldVerts, normals, tangents, colors, uv1, uv2, uv3, uv4);
                                nextTris.Add(a);   nextTris.Add(mab); nextTris.Add(mca);
                                nextTris.Add(mab); nextTris.Add(b);   nextTris.Add(c);
                                nextTris.Add(mab); nextTris.Add(c);   nextTris.Add(mca);
                            }
                            else
                            {
                                int mab = GetOrAddTerrainMidpoint(a, b, edgeMidCache, verts, worldVerts, normals, tangents, colors, uv1, uv2, uv3, uv4);
                                int mbc = GetOrAddTerrainMidpoint(b, c, edgeMidCache, verts, worldVerts, normals, tangents, colors, uv1, uv2, uv3, uv4);
                                nextTris.Add(a);   nextTris.Add(mab); nextTris.Add(c);
                                nextTris.Add(mab); nextTris.Add(b);   nextTris.Add(mbc);
                                nextTris.Add(mab); nextTris.Add(mbc); nextTris.Add(c);
                            }
                        }
                        else
                        {
                            int ab = GetOrAddTerrainMidpoint(a, b, edgeMidCache, verts, worldVerts, normals, tangents, colors, uv1, uv2, uv3, uv4);
                            int bc = GetOrAddTerrainMidpoint(b, c, edgeMidCache, verts, worldVerts, normals, tangents, colors, uv1, uv2, uv3, uv4);
                            int ca = GetOrAddTerrainMidpoint(c, a, edgeMidCache, verts, worldVerts, normals, tangents, colors, uv1, uv2, uv3, uv4);
                            nextTris.Add(a);  nextTris.Add(ab); nextTris.Add(ca);
                            nextTris.Add(ab); nextTris.Add(b);  nextTris.Add(bc);
                            nextTris.Add(ca); nextTris.Add(bc); nextTris.Add(c);
                            nextTris.Add(ab); nextTris.Add(bc); nextTris.Add(ca);
                        }
                    }

                    subTris[s] = nextTris;
                }
            }

            int totalVerts = verts.Count;
            addedVerts = totalVerts - vLen;

            // Snapshot original quantized world positions BEFORE depression so split-seam vertices weld cleanly.
            var origKeys = new (int, int, int)[totalVerts];
            for (int i = 0; i < totalVerts; i++)
            {
                Vector3 wp = worldVerts[i];
                origKeys[i] = QuantizeTerrainVert(wp);

                // Tuck the cobblestone curb corner (T843/T844/T855/T856 at X=67.51, Z=1.81) cleanly inside CheekWall_L
                if (isMainTerrain && wp.x >= 67.30f && wp.x <= 67.70f && wp.z >= 1.50f && wp.z <= 2.10f && wp.y >= -2.75f && wp.y <= -1.10f)
                {
                    wp.x = 67.10f;
                    if (wp.y > -2.15f) wp.y = -2.15f;
                    worldVerts[i] = wp;
                    verts[i] = tf.InverseTransformPoint(wp);
                    loweredCount++;
                    continue;
                }
                // Tuck the north-edge vertices of the driveway stone curb cleanly inside the white estate wall
                if (isMainTerrain && wp.z >= 2.40f && wp.z <= 2.52f && wp.y >= -1.30f && wp.y <= -1.05f)
                {
                    if (wp.x >= 65.20f && wp.x <= 65.55f)
                    {
                        wp.z = 1.80f;
                        worldVerts[i] = wp;
                        verts[i] = tf.InverseTransformPoint(wp);
                        loweredCount++;
                        continue;
                    }
                    if (wp.x >= 62.80f && wp.x <= 63.15f)
                    {
                        wp.z = 2.15f;
                        worldVerts[i] = wp;
                        verts[i] = tf.InverseTransformPoint(wp);
                        loweredCount++;
                        continue;
                    }
                }

                // Tight asymmetric Pergola corridor depression:
                //   - Inside corridor & plinths (|dx| <= 2.15m): floorY - 0.32m (zero floor pokes!)
                //   - East flank (dx > 0): smoothstep back to 100% original vanilla hillside by dx = 3.05m
                //     (preserving ground under the stone balustrade, utility pole, and all hillside pines!)
                //   - West flank (dx < 0): smoothstep back to original Y by |dx| = 3.60m
                if (wp.z >= 2.2f && wp.z <= 20.8f && wp.x >= 63.0f && wp.x <= 76.0f)
                {
                    if (wp.z >= 19.7f && wp.y <= 0.05f)
                    {
                        if (wp.x >= 67.2f && wp.x <= 71.4f && wp.y > -0.08f)
                        {
                            wp.y = -0.08f;
                            worldVerts[i] = wp;
                            verts[i] = tf.InverseTransformPoint(wp);
                            loweredCount++;
                        }
                        continue;
                    }
                    if (wp.x <= 60.5f && wp.y <= 0.05f) continue;

                    float t = Mathf.Clamp01((wp.z - PergolaOrigin.z) / TunnelLen);
                    Vector3 curveW = PergolaOrigin + LocalCurvePos(t);
                    float dx = wp.x - curveW.x;
                    float adx = Mathf.Abs(dx);
                    const float innerHw = 2.15f;
                    float outerHw = dx > 0f ? 3.05f : 3.60f;
                    if (adx <= outerHw)
                    {
                        float targetY = curveW.y - 0.32f;
                        if (adx > innerHw)
                        {
                            float u = (adx - innerHw) / (outerHw - innerHw);
                            float smooth = u * u * (3f - 2f * u);
                            targetY = Mathf.Lerp(targetY, wp.y, smooth);
                        }
                        if (wp.z < 3.2f)
                        {
                            float uz = (3.2f - wp.z);
                            targetY = Mathf.Lerp(targetY, wp.y, uz);
                        }
                        if (wp.y > targetY)
                        {
                            wp.y = targetY;
                            worldVerts[i] = wp;
                            verts[i] = tf.InverseTransformPoint(wp);
                            loweredCount++;
                        }
                    }
                }
            }

            // Weld coincident split-seam vertices to their minimum lowered Y (100% watertight seams!)
            if (loweredCount > 0)
            {
                var minYByKey = new Dictionary<(int, int, int), float>(totalVerts);
                for (int i = 0; i < totalVerts; i++)
                {
                    float wy = worldVerts[i].y;
                    var k = origKeys[i];
                    if (!minYByKey.TryGetValue(k, out float curMin) || wy < curMin)
                        minYByKey[k] = wy;
                }
                for (int i = 0; i < totalVerts; i++)
                {
                    Vector3 wp = worldVerts[i];
                    float targetY = minYByKey[origKeys[i]];
                    if (wp.y > targetY + 0.001f)
                    {
                        wp.y = targetY;
                        worldVerts[i] = wp;
                        verts[i] = tf.InverseTransformPoint(wp);
                        loweredCount++;
                    }
                }
            }

            if (loweredCount == 0 && removedTris == 0 && addedVerts == 0)
                return null;

            var patched = new Mesh
            {
                name = src.name + "_CotR_Cut",
                hideFlags = HideFlags.DontUnloadUnusedAsset,
                indexFormat = totalVerts > 65535 ? IndexFormat.UInt32 : src.indexFormat,
            };
            patched.vertices = verts.ToArray();
            if (hasNormals) patched.normals = normals.ToArray();
            if (hasTangents) patched.tangents = tangents.ToArray();
            if (hasColors) patched.colors32 = colors.ToArray();
            if (hasUv1) patched.uv = uv1.ToArray();
            if (hasUv2) patched.uv2 = uv2.ToArray();
            if (hasUv3) patched.uv3 = uv3.ToArray();
            if (hasUv4) patched.uv4 = uv4.ToArray();

            patched.subMeshCount = subCount;
            for (int s = 0; s < subCount; s++)
                patched.SetTriangles(subTris[s].ToArray(), s);
            if (loweredCount > 0)
                patched.RecalculateNormals();
            patched.RecalculateBounds();
            return patched;
        }

        private static (int, int, int) QuantizeTerrainVert(Vector3 wp)
        {
            return (Mathf.RoundToInt(wp.x * 100f), Mathf.RoundToInt(wp.y * 100f), Mathf.RoundToInt(wp.z * 100f));
        }

        private static ((int, int, int), (int, int, int)) QuantizeTerrainEdge(Vector3 a, Vector3 b)
        {
            var ka = QuantizeTerrainVert(a);
            var kb = QuantizeTerrainVert(b);
            return CompareQVert(ka, kb) <= 0 ? (ka, kb) : (kb, ka);
        }

        private static int CompareQVert((int, int, int) a, (int, int, int) b)
        {
            if (a.Item1 != b.Item1) return a.Item1 < b.Item1 ? -1 : 1;
            if (a.Item2 != b.Item2) return a.Item2 < b.Item2 ? -1 : 1;
            if (a.Item3 != b.Item3) return a.Item3 < b.Item3 ? -1 : 1;
            return 0;
        }

        private static int GetOrAddTerrainMidpoint(
            int a, int b,
            Dictionary<(int, int), int> edgeCache,
            List<Vector3> verts, List<Vector3> worldVerts,
            List<Vector3> normals, List<Vector4> tangents, List<Color32> colors,
            List<Vector2> uv1, List<Vector2> uv2, List<Vector2> uv3, List<Vector2> uv4)
        {
            var key = a < b ? (a, b) : (b, a);
            if (edgeCache.TryGetValue(key, out int existing))
                return existing;

            int idx = verts.Count;
            verts.Add((verts[a] + verts[b]) * 0.5f);
            worldVerts.Add((worldVerts[a] + worldVerts[b]) * 0.5f);
            if (normals != null) normals.Add((normals[a] + normals[b]).normalized);
            if (tangents != null)
            {
                Vector4 ta = tangents[a], tb = tangents[b];
                Vector3 xyz = new Vector3(ta.x + tb.x, ta.y + tb.y, ta.z + tb.z);
                if (xyz.sqrMagnitude > 1e-8f) xyz.Normalize();
                tangents.Add(new Vector4(xyz.x, xyz.y, xyz.z, ta.w));
            }
            if (colors != null)
            {
                Color32 ca = colors[a], cb = colors[b];
                colors.Add(new Color32(
                    (byte)((ca.r + cb.r) >> 1),
                    (byte)((ca.g + cb.g) >> 1),
                    (byte)((ca.b + cb.b) >> 1),
                    (byte)((ca.a + cb.a) >> 1)));
            }
            if (uv1 != null) uv1.Add((uv1[a] + uv1[b]) * 0.5f);
            if (uv2 != null) uv2.Add((uv2[a] + uv2[b]) * 0.5f);
            if (uv3 != null) uv3.Add((uv3[a] + uv3[b]) * 0.5f);
            if (uv4 != null) uv4.Add((uv4[a] + uv4[b]) * 0.5f);

            edgeCache[key] = idx;
            return idx;
        }

        private static bool ShouldDropPergolaIntruderVert(Vector3 wp)
        {
            if (wp.z < 1.5f || wp.z > 20.8f || wp.y < -2.3f || wp.y > 2.65f) return false;
            // Clear the west-flanking boulder (X[64.3..68.2], Z[6.3..10.3]), mid-tunnel ONLY FROM HOUSE boulder
            // (X[68.70..71.54], Z[8.26..11.31], Y<=2.04), AND east-flanking boulder (X[70.35..75.0], Z[10.5..15.0], Y<=2.65)
            // as whole pieces so none is ever sliced mid-mesh!
            if (wp.z >= 6.3f && wp.z <= 10.3f && wp.x >= 64.3f && wp.x <= 68.2f && wp.y <= 2.2f) return true;
            if (wp.z >= 8.2f && wp.z <= 11.4f && wp.x >= 68.6f && wp.x <= 71.7f && wp.y <= 2.15f) return true;
            if (wp.z >= 10.5f && wp.z <= 15.0f && wp.x >= 70.35f && wp.x <= 75.0f && wp.y <= 2.65f) return true;

            // Tight 2.20m lateral radius clears clipping entrance boulders while preserving the authentic
            // vanilla Road Rocks boulder (X[71.32..75.92], Z[2.61..6.76]) +0.41m clear of the east plinth!
            float t = Mathf.Clamp01((wp.z - PergolaOrigin.z) / TunnelLen);
            Vector3 curveW = PergolaOrigin + LocalCurvePos(t);
            return Mathf.Abs(wp.x - curveW.x) <= 2.20f;
        }

        private void UpdateDoorwayCollisionBypass()
        {
            if (_terrainMainCollider == null) return;

            if (_cachedPlayerCc == null)
            {
                var player = ExpansionSceneCache.GetPlayerObject();
                if (player != null) _cachedPlayerCc = player.GetComponent<CharacterController>();
                if (_cachedPlayerCc == null) return;
            }

            Vector3 p = _cachedPlayerCc.transform.position;
            // Unified bypass covering:
            //   1. Strictly INSIDE the stone approach stairs & mouth (X[67.15..71.25], Z[-0.6..4.5]) — NEVER outside
            //      CheekWall_L/R on the driveway grass, so vanilla's terrain wall remains an extra barrier on both flanks!
            //   2. Inside the enclosed 18m curved Conservatory tunnel (X[66.2..72.2], Z[3.8..22.0])
            //   3. East Garden & East-North curved cove (X[60.0..75.0], Z[20.5..109.0])
            //   4. Belvedere (X[8.5..61.5], Z[99.0..122.0])
            bool inZone = (p.y > -3.4f) && (
                (p.x >= 67.15f && p.x <= 71.25f && p.z >= -0.6f && p.z <= 4.5f) ||
                (p.x >= 66.0f && p.x <= 72.4f && p.z >= 3.8f && p.z <= 22.0f) ||
                (p.x >= 60.0f && p.x <= 75.0f && p.z >= 20.5f && p.z <= 109.0f) ||
                (p.x >= 8.5f && p.x <= 61.5f && p.z >= 99.0f && p.z <= 122.0f));

            if (inZone != _ignoringTerrainWall)
            {
                _ignoringTerrainWall = inZone;
                Physics.IgnoreCollision(_cachedPlayerCc, _terrainMainCollider, inZone);
            }
        }

        // --------------------------------------------------------------------
        // Off-Thread OBJ & Smooth Inverted-Hull Parser (Zero Main-Thread Stutter)
        // --------------------------------------------------------------------
        private static void EnsureParseStarted(string resourceName, float hullThickness)
        {
            if (_meshCache.ContainsKey(resourceName)) return;
            if (_parseTasks.ContainsKey(resourceName)) return;

            byte[] rawBytes = ReadEmbeddedResourceBytes(resourceName);
            if (rawBytes == null || rawBytes.Length == 0)
            {
                ExpansionCore.Log.Warning($"[EastGardenPergola] Missing embedded OBJ resource '{resourceName}'.");
                return;
            }

            _parseTasks[resourceName] = Task.Run(() => ParseObjAndHullOffThread(resourceName, rawBytes, hullThickness));
        }

        private static UploadedPropMesh TryGetUploadedMesh(string resourceName)
        {
            if (_meshCache.TryGetValue(resourceName, out var cached) && cached != null && cached.MainMesh != null)
                return cached;

            if (!_parseTasks.TryGetValue(resourceName, out var task) || !task.IsCompleted)
                return null;

            _parseTasks.Remove(resourceName);
            if (task.IsFaulted || task.Result == null)
            {
                ExpansionCore.Log.Warning($"[EastGardenPergola] Background parse failed for '{resourceName}': {task.Exception?.GetBaseException()?.Message}");
                return null;
            }

            var uploaded = UploadRawMesh(resourceName, task.Result);
            if (uploaded != null)
                _meshCache[resourceName] = uploaded;
            return uploaded;
        }

        private static byte[] ReadEmbeddedResourceBytes(string resourceName)
            => BluePrinceFramework.Assets.EmbeddedAssetLoader.ReadBytes(Assembly.GetExecutingAssembly(), resourceName);

        /// <summary>
        /// 100% pure .NET BCL OBJ + smooth inverted-hull parser.
        /// CRITICAL IL2CPP RULE: NEVER touch ANY UnityEngine.* or Il2Cpp.* struct/static (such as Vector3.zero
        /// or Vector3.up) on a background Task.Run thread, or Boehm GC will abort with
        /// "Fatal error in GC: Collecting from unknown thread"!
        /// </summary>
        private static RawMeshPayload ParseObjAndHullOffThread(string resourceName, byte[] rawBytes, float hullThickness)
        {
            bool isShell = string.Equals(resourceName, ShellObjResource, StringComparison.Ordinal);
            var raw = BluePrinceFramework.Assets.MeshAssetService.ParseObjPureBcl(rawBytes, new BluePrinceFramework.Assets.ObjParseOptions
            {
                Axis = BluePrinceFramework.Assets.ObjAxisConvention.NegateX,
                DefaultMaterial = "StonePlinth",
                UseFileUvs = false,
                PlanarUvScale = 0.25f,
                PlanarUvOffset = 0.5f,
                Uv2ForMaterial = mat =>
                {
                    bool rough = mat.IndexOf("Stone", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 mat.IndexOf("Flagstone", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 mat.IndexOf("Briar", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 mat.IndexOf("Verdigris", StringComparison.OrdinalIgnoreCase) >= 0;
                    return rough ? (0.875f, 0.375f) : (0.415f, 0.375f);
                },
                HullThickness = isShell ? 0f : hullThickness,
                SkipOutlineGroup = SkipOutlineForMaterial,
                SkipEmptyGroups = false
            });
            if (raw == null) return null;

            float[] hullVerts = raw.HullVerts;
            int[] hullTris = raw.HullTris;

            if (isShell)
            {
                // Auto-skipped pure-BCL Z-fight guard for pre-reexport east_vine_tunnel_shell.obj:
                // Pull the threshold mortar sub-bed (Shell_StoneCrevice) 20mm shy of both front entrance plinth
                // bases (|X|>=1.61, Z=-0.440) so Shell_StoneCrevice never Z-fights coplanarly with Shell_StoneTrim.
                ApplyShellThresholdCreviceZFightFix(raw.Verts, raw.SubTris, raw.Groups);
                if (hullThickness > 0.0005f)
                {
                    BluePrinceFramework.Assets.MeshAssetService.BuildSmoothInvertedHullPureBcl(
                        raw.Verts, raw.Normals, raw.SubTris, raw.Groups,
                        hullThickness, SkipOutlineForMaterial,
                        out hullVerts, out hullTris);
                }
            }

            return new RawMeshPayload
            {
                MainVerts = raw.Verts,
                MainNormals = raw.Normals,
                MainUv1 = raw.Uv1,
                MainUv2 = raw.Uv2,
                MainSubTris = raw.SubTris,
                Groups = raw.Groups,
                HullVerts = hullVerts,
                HullTris = hullTris
            };
        }

        private static void ApplyShellThresholdCreviceZFightFix(float[] verts, int[][] subTris, List<string> groups)
        {
            if (verts == null || subTris == null || groups == null) return;
            int crevSub = -1;
            for (int s = 0; s < groups.Count && s < subTris.Length; s++)
            {
                if (string.Equals(groups[s], "StoneCrevice", StringComparison.OrdinalIgnoreCase))
                {
                    crevSub = s;
                    break;
                }
            }
            if (crevSub < 0) return;

            var tris = subTris[crevSub];
            if (tris == null || tris.Length == 0) return;

            var visited = new HashSet<int>();
            for (int i = 0; i < tris.Length; i++)
            {
                int vi = tris[i];
                if (!visited.Add(vi)) continue;
                int o = vi * 3;
                float x = verts[o];
                float y = verts[o + 1];
                float z = verts[o + 2];
                float ax = x < 0f ? -x : x;
                // Target strictly the front entrance threshold mortar box (|X| in [1.59..1.80], Y in [-0.04..0.07], Z in [-0.46..+0.36])
                if (y >= -0.04f && y <= 0.07f && z >= -0.46f && z <= 0.36f)
                {
                    if (ax > 1.59f && ax <= 1.80f)
                        verts[o] = x >= 0f ? 1.59f : -1.59f;
                    if (z < -0.420f && ax <= 1.80f)
                        verts[o + 2] = -0.420f;
                }
            }
        }

        private static bool SkipOutlineForMaterial(string matName)
        {
            return string.Equals(matName, "GlassPane", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(matName, "GlassCrack", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(matName, "AmberGlow", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(matName, "AmberGlowRear", StringComparison.OrdinalIgnoreCase);
        }

        private static UploadedPropMesh UploadRawMesh(string resourceName, RawMeshPayload raw)
        {
            if (raw == null || raw.MainVerts == null || raw.MainVerts.Length == 0) return null;
            var uploaded = BluePrinceFramework.Assets.MeshAssetService.UploadToUnity(resourceName, new BluePrinceFramework.Assets.RawMeshPayload
            {
                Name = resourceName,
                Verts = raw.MainVerts,
                Normals = raw.MainNormals,
                Uv1 = raw.MainUv1,
                Uv2 = raw.MainUv2,
                SubTris = raw.MainSubTris,
                Groups = raw.Groups,
                HullVerts = raw.HullVerts,
                HullTris = raw.HullTris
            });
            return uploaded != null
                ? new UploadedPropMesh { MainMesh = uploaded.MainMesh, HullMesh = uploaded.HullMesh, Groups = uploaded.Groups }
                : null;
        }

        // --------------------------------------------------------------------
        // Native Bequest Cel + Translucent Glass + Emissive Lantern Materials
        // --------------------------------------------------------------------
        private static GameObject SpawnPropChild(string childName, UploadedPropMesh data, Transform parent, Material master, Material outline)
        {
            var go = new GameObject(childName);
            go.transform.SetParent(parent, false);

            int lightLayer = LayerMask.NameToLayer("Light Layer 1");
            int noLightLayer = LayerMask.NameToLayer("NO LIGHT");

            var meshGo = new GameObject("Mesh");
            if (lightLayer >= 0) meshGo.layer = lightLayer;
            meshGo.transform.SetParent(go.transform, false);
            meshGo.AddComponent<MeshFilter>().sharedMesh = data.MainMesh;

            var mats = new Material[data.Groups.Count];
            for (int i = 0; i < data.Groups.Count; i++)
                mats[i] = GetOrCreateMaterial(data.Groups[i], master);
            meshGo.AddComponent<MeshRenderer>().sharedMaterials = mats;

            if (data.HullMesh != null && outline != null)
            {
                var hullGo = new GameObject("OUT_Mesh");
                if (noLightLayer >= 0) hullGo.layer = noLightLayer;
                hullGo.transform.SetParent(go.transform, false);
                hullGo.AddComponent<MeshFilter>().sharedMesh = data.HullMesh;
                hullGo.AddComponent<MeshRenderer>().sharedMaterial = outline;
            }

            return go;
        }

        private static Material GetOrCreateMaterial(string key, Material master)
        {
            if (_matCache.TryGetValue(key, out var existing) && existing != null)
                return existing;

            Color c = MatPalette.TryGetValue(key, out var palCol) ? palCol : new Color(0.32f, 0.36f, 0.42f, 1f);
            Material m;

            if (string.Equals(key, "AmberGlow", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(key, "AmberGlowRear", StringComparison.OrdinalIgnoreCase))
            {
                var sh = Shader.Find("Unlit/Color") ?? Shader.Find("Sprites/Default") ?? Shader.Find("Standard");
                m = new Material(sh) { name = "CotR_EastPergola_" + key, color = c, hideFlags = HideFlags.DontUnloadUnusedAsset };
            }
            else if (string.Equals(key, "GlassPane", StringComparison.OrdinalIgnoreCase))
            {
                // Clean translucent dusty slate-blue conservatory glass (non-pink built-in Standard Fade)
                var sh = Shader.Find("Standard") ?? Shader.Find("Sprites/Default");
                m = new Material(sh) { name = "CotR_EastPergola_GlassPane", color = c, hideFlags = HideFlags.DontUnloadUnusedAsset };
                m.SetFloat("_Mode", 2f); // Fade
                m.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                m.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                m.SetInt("_ZWrite", 0);
                m.DisableKeyword("_ALPHATEST_ON");
                m.EnableKeyword("_ALPHABLEND_ON");
                m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                m.renderQueue = 3000;
                if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", 0.72f);
                if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0.05f);
            }
            else if (master != null)
            {
                m = new Material(master) { name = "CotR_EastPergola_" + key, hideFlags = HideFlags.DontUnloadUnusedAsset };
                var painted = ResolvePaintedTextureForKey(key, out Color texTint);
                if (painted != null)
                {
                    if (m.HasProperty("_ColorTex")) m.SetTexture("_ColorTex", painted);
                    if (m.HasProperty("_Color")) m.SetColor("_Color", texTint);
                }
                else
                {
                    if (m.HasProperty("_ColorTex")) m.SetTexture("_ColorTex", BequestMaterialLibrary.GetSolidTexture(c));
                    if (m.HasProperty("_Color")) m.SetColor("_Color", Color.white);
                }
                if (m.HasProperty("_RampOffset")) m.SetFloat("_RampOffset", 0f);
                if (m.HasProperty("_OpacityHashes")) m.SetFloat("_OpacityHashes", 0f);
                if (m.HasProperty("_OpacityDirt")) m.SetFloat("_OpacityDirt", 0.16f);
                bool isIron = string.Equals(key, "WroughtIron", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(key, "VerdigrisIron", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(key, "VerdigrisDark", StringComparison.OrdinalIgnoreCase);
                if (m.HasProperty("_SpecularOpacity")) m.SetFloat("_SpecularOpacity", isIron ? 0.015f : 0.0f);
            }
            else
            {
                var sh = Shader.Find("Standard") ?? Shader.Find("Unlit/Color");
                m = new Material(sh) { name = "CotR_EastPergola_" + key, color = c, hideFlags = HideFlags.DontUnloadUnusedAsset };
            }

            _matCache[key] = m;
            return m;
        }

        private static Texture2D ResolvePaintedTextureForKey(string key, out Color tint)
        {
            tint = Color.white;
            string texFile = null;
            if (string.Equals(key, "StonePlinth", StringComparison.OrdinalIgnoreCase))
            {
                texFile = "eg_tex_limestone_ashlar.png";
                tint = new Color(0.76f, 0.80f, 0.86f, 1f);
            }
            else if (string.Equals(key, "StoneTrim", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(key, "StoneRelief", StringComparison.OrdinalIgnoreCase))
            {
                texFile = "eg_tex_limestone_trim.png";
                tint = string.Equals(key, "StoneTrim", StringComparison.OrdinalIgnoreCase)
                    ? new Color(0.76f, 0.82f, 0.88f, 1f)
                    : new Color(0.60f, 0.66f, 0.74f, 1f);
            }
            else if (string.Equals(key, "ThresholdStone", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(key, "Flagstone", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(key, "FlagstoneDark", StringComparison.OrdinalIgnoreCase))
            {
                texFile = "eg_tex_flagstone_slate.png";
                tint = string.Equals(key, "FlagstoneDark", StringComparison.OrdinalIgnoreCase)
                    ? new Color(0.62f, 0.68f, 0.74f, 1f)
                    : new Color(0.78f, 0.82f, 0.88f, 1f);
            }
            else if (string.Equals(key, "VerdigrisIron", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(key, "VerdigrisDark", StringComparison.OrdinalIgnoreCase))
            {
                texFile = "eg_tex_verdigris.png";
                tint = string.Equals(key, "VerdigrisDark", StringComparison.OrdinalIgnoreCase)
                    ? new Color(0.64f, 0.76f, 0.72f, 1f)
                    : new Color(0.84f, 0.94f, 0.90f, 1f);
            }
            else if (string.Equals(key, "WroughtIron", StringComparison.OrdinalIgnoreCase))
            {
                texFile = "eg_tex_wrought_iron.png";
                tint = new Color(0.74f, 0.78f, 0.84f, 1f);
            }
            else if (string.Equals(key, "BriarBark", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(key, "BriarDark", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(key, "ThornTip", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(key, "OuterVine", StringComparison.OrdinalIgnoreCase))
            {
                texFile = "eg_tex_briar_bark.png";
                tint = string.Equals(key, "BriarDark", StringComparison.OrdinalIgnoreCase)
                    ? new Color(0.72f, 0.68f, 0.64f, 1f)
                    : new Color(0.88f, 0.84f, 0.80f, 1f);
            }
            else if (string.Equals(key, "MossGreen", StringComparison.OrdinalIgnoreCase))
            {
                // Soft painterly mottled velvet moss texture (no oversized boxwood leaf print on small floor moss pads!)
                texFile = "eg_tex_flagstone_slate.png";
                tint = new Color(0.32f, 0.50f, 0.34f, 1f);
            }
            else if (string.Equals(key, "RoseLeafDark", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(key, "RoseLeafSage", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(key, "RoseSepal", StringComparison.OrdinalIgnoreCase))
            {
                texFile = "east_maze_boxwood_tex.png";
                tint = string.Equals(key, "RoseLeafSage", StringComparison.OrdinalIgnoreCase)
                    ? new Color(0.98f, 1.00f, 0.96f, 1f)
                    : new Color(0.84f, 0.90f, 0.84f, 1f);
            }

            if (texFile == null) return null;
            return EmbeddedAssetLoader.LoadTexture(
                Assembly.GetExecutingAssembly(),
                "BluePrinceExpansion.Props." + texFile,
                mipChain: true,
                filterMode: FilterMode.Bilinear,
                wrapMode: TextureWrapMode.Repeat);
        }

        private static Material FindNativeMaterial(string exactName) =>
            exactName == "Bequest__MasterMaterial"
                ? BequestMaterialLibrary.GetBequestMaster()
                : BequestMaterialLibrary.GetOutlineMaterial();

        private static void AddInvisibleBox(string name, Transform parent, Vector3 localPos, Vector3 size, Quaternion localRot)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = localRot;
            var box = go.AddComponent<BoxCollider>();
            box.size = size;
            box.isTrigger = false;
        }

        private static void AddPointLight(string name, Transform parent, Vector3 localPos, Color col, float intensity, float range)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            var l = go.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = col;
            l.intensity = intensity;
            l.range = range;
            l.shadows = LightShadows.None;
        }
    }
}
