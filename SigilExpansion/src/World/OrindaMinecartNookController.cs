using System;
using System.Collections.Generic;
using System.Reflection;
using BluePrinceExpansion.Orindia;
using BluePrinceExpansion.Powers;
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
    /// Physical Orinda Aries Minecart Nooks & Cinematic Subterranean Rail Ride (Priority 32).
    /// - Entrance Hall (SE corner, behind twin white square columns): concealed behind vanilla wainscoting
    ///   until the Orinda Aries Train Pass memento is unlocked (acquired); once unlocked, the rough-hewn stone
    ///   & timber mine spur, warm amber lantern, and parked Orindian Transit Minecart remain present whenever
    ///   inside the Manor (restoring the exterior facade cleanly when stepping outside).
    /// - Sanctum Tunnel (East curved wall at Z≈95.5, ~8m BEFORE the Red Door Side Tunnel):
    ///   * Before unlocking the memento: sealed by a solid riveted iron bulkhead stamped with the canonical
    ///     Orinda Aries Sigil Core atop crossed rails, unlit lantern, and emerging iron rail stubs.
    ///   * Once unlocked: bulkhead retracted, warm amber lantern lit, minecart parked snugly in bore.
    /// - Full-width blocking colliders across both bores prevent players from walking past the cart into the tunnel.
    /// - Hovering and clicking either minecart is ONLY allowed while the player is actively carrying the
    ///   Orinda Aries Train Pass memento today; clicking swings open its hinged rear iron door, fades to black,
    ///   plays a rolling minecart-on-tracks sound while safely streaming the destination, and fades in standing
    ///   in front of the destination minecart (going directly to B2 Orindian Station once OrindianRailExpressUnlocked is true).
    /// </summary>
    public sealed class OrindaMinecartNookController : IExpansionModule
    {
        public string Name => "OrindaMinecartNookController";
        public int Priority => 32;

        // Verified world coordinates from level2 geometry audit:
        // Entrance Hall SE corner south wall plane sits at Z = 9.42, X in [37.94..39.36] (clear of Vase 1 at X=37.59 and both columns at Z≈10.8..11.2)
        public static readonly Vector3 EntranceNookOrigin = new Vector3(38.65f, 0.00f, 9.42f);
        public const float EntranceNookYaw = 180f; // local +Z plunges South (-Z), local -Z opens North (+Z) into Entrance Hall
        public static readonly Vector3 EntranceExitAnchor = new Vector3(37.90f, 0.00f, 11.75f);
        public const float EntranceExitYaw = -30f;

        // Sanctum Tunnel East curved wall at Z = 95.50 (~8m BEFORE Red Door Side Tunnel on West wall at Z=103..105!)
        // Visual deck of Tunnel Segemnt 2 verified via UnityPy at world Y = -14.076m (while Round Tunnel COLLIDER floor sits at -14.27m).
        // Placing SanctumNookOrigin flush with the visual deck (-14.076m) seats the rails/deck cleanly on the tunnel floor
        // and lets SanctumWallCutLocalMin.y (+0.010m) keep 100% of the vanilla visual floor intact!
        public static readonly Vector3 SanctumNookOrigin = new Vector3(-6.32f, -14.076f, 95.50f);
        public const float SanctumNookYaw = 82f; // local +Z plunges East-Northeast into clear underground space; local -Z opens WSW into tunnel
        public static readonly Vector3 SanctumExitAnchor = new Vector3(-8.22f, -14.25f, 95.28f);
        public const float SanctumExitYaw = -12f; // faces NNW directly toward the approaching Red Door Side Tunnel!

        // Cart mount position inside each nook (local space): wheels sit on rail crown Y=0.077, nose points +Z into darkness,
        // rear hinged tailgate sits at Z = 0.46 - 0.69 = -0.23m snugly wedged in the tight bore mouth!
        private static readonly Vector3 CartLocalPos = new Vector3(0.0f, 0.077f, 0.46f);
        private static readonly Vector3 DoorHingeLocalPos = new Vector3(0.415f, 0.310f, -0.690f);
        private const float DoorOpenAngleDeg = -108f; // swings outward along -Z toward player in Unity left-handed coords

        private static OrindaMinecartNookController _instance;

        private enum RidePhase
        {
            Idle = 0,
            DoorSwingOpen = 1,
            FadeToBlack = 2,
            RollingInDark = 3,
            FadeIn = 4
        }

        private enum RideDestination
        {
            SanctumTunnel = 0,
            EntranceHall = 1,
            OrindianStationB2 = 2
        }

        private sealed class CutMeshRecord
        {
            public MeshFilter Filter;
            public MeshCollider Collider;
            public Mesh OriginalMesh;
            public Mesh CutMesh;
        }

        private sealed class NookRig
        {
            public GameObject Root;
            public GameObject CartRoot;
            public Transform DoorPivot;
            public Collider CartInteractCollider;
            public GameObject BulkheadGo; // Sanctum Tunnel Option 2 solid bulkhead only
            public Light LanternLight;
            public Material LanternGlassMat;
            public Vector3 CartWorldCenter;
        }

        // Process-wide cached meshes, materials & textures
        private static readonly Dictionary<string, UploadedMeshData> _meshCache = new Dictionary<string, UploadedMeshData>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Material> _nookMatCache = new Dictionary<string, Material>(StringComparer.Ordinal);
        private static Material _masterBequestMat;
        private static Material _outlineMat;
        private static Material _unlitColorMat;

        private const string MinecartRollingCueName = "MinecartRollingOnTracks";
        private const string MinecartDoorSwingCueName = "MinecartIronDoorSwing";

        private static readonly LayeredSfxLayer[] MinecartDoorSwingLayers =
        {
            new LayeredSfxLayer("Slide into Place - Generic Click Metal Small 07 A", 0.00f, 0.55f, 0.00f, 0.56f, 0.01f, 0.14f, 0.94f, 0.94f),
            new LayeredSfxLayer("Orchard_Gate_Open",                                 0.04f, 0.82f, 0.18f, 0.52f, 0.04f, 0.24f, 0.86f, 0.82f),
        };

        // Pure base-game layered minecart ride on iron rails (~3.68s):
        // accelerates along narrow-gauge rails -> cruises with deep tunnel bed rumble & subtle axle clatter -> decelerates into heavy iron bumper stop.
        private static readonly LayeredSfxLayer[] MinecartRideLayers =
        {
            // Core rolling minecart on rails (vanilla Rail Joint MineCart audio)
            new LayeredSfxLayer("Basement Puller A",  0.00f, 3.25f, 0.40f, 0.95f, 0.25f, 0.65f, 0.84f, 1.14f, 0f, useRideSpeedPitch: true),
            // Deep subterranean tunnel & rail-bed rumble
            new LayeredSfxLayer("UnderGear 2",        0.00f, 3.20f, 0.35f, 0.48f, 0.32f, 0.75f, 0.76f, 0.94f, 0f, useRideSpeedPitch: true),
            // Subtle metallic iron wheel/axle chain clatter
            new LayeredSfxLayer("chain pulley loop",  0.12f, 2.95f, 0.10f, 0.26f, 0.32f, 0.75f, 0.76f, 1.06f, 0f, useRideSpeedPitch: true),
            // Subterranean tunnel air rush
            new LayeredSfxLayer("Windy Shaft",        0.15f, 3.00f, 0.00f, 0.36f, 0.40f, 0.75f, 0.85f, 1.10f, 0f, useRideSpeedPitch: true),
            // Arrival heavy iron bumper stop clunk & brake settle (replaces old synthetic sine-sweep bloop)
            new LayeredSfxLayer("West Gate Closed",   2.82f, 3.68f, 0.00f, 0.78f, 0.01f, 0.30f, 0.90f, 0.90f),
            new LayeredSfxLayer("Puller Handle A",    2.92f, 3.68f, 0.00f, 0.52f, 0.01f, 0.25f, 0.84f, 0.84f),
        };

        // Per-day scene state
        private NookRig _entranceRig;
        private NookRig _sanctumRig;
        private readonly List<CutMeshRecord> _entranceCutRecords = new List<CutMeshRecord>(8);
        private readonly List<CutMeshRecord> _entranceExteriorCutRecords = new List<CutMeshRecord>(8);
        private readonly List<CutMeshRecord> _sanctumCutRecords = new List<CutMeshRecord>(4);
        private Collider _entranceWallCollider;
        private Collider _sanctumWallCollider;
        private bool _entranceBuilt;
        private bool _sanctumBuilt;
        private bool _entranceOpened;
        private bool _playerInsideManorForNook = true;
        private bool _sanctumNookOpen;
        private bool _lastPassUnlocked;
        private float _nextBuildCheckAt;

        // Exact 3D world-space subtraction boxes for the Entrance Hall SE minecart nook:
        // 1. Interior south wall cutout (strictly inside trim casing X[37.95..39.35], Y[-0.12..2.36], Z[9.15..9.65]):
        //    clips tall pilasters (Layer 14 / NO LIGHT CENTER), wide baseboards (Layer 2), and giant south wall quads
        //    (Layer 13 / NO LIGHT SOUTH) cleanly to the exact doorway rectangle with zero hanging ribbons or wall gaps.
        // 2. Exterior facade clearance (X[37.80..39.50], Y[-0.15..2.55], Z[7.05..9.36]):
        //    clips exterior porch/wall/balustrade meshes (mansion Entrance, BP Mansion Standard - RIGHT, REVERSE FRONT FACADE)
        //    ONLY while the player is inside the Manor (Z >= 9.05..9.35); restored 100% untouched whenever outside!
        // 3. Interior floor cavity cutout (strictly BEHIND south wall threshold Z[9.00..9.42], X[37.95..39.35], Y[-0.15..0.15]):
        //    trims Entrance Hall's checkered floor (_Combined Mesh [Layer 2 - No Shadows], which extends south to Z=9.079 at Y=0.000)
        //    cleanly at the doorway threshold so it never protrudes into the stone mine spur or z-fights underneath the minecart!
        private static readonly Vector3 EntranceWallCutMin = new Vector3(37.95f, -0.12f, 9.15f);
        private static readonly Vector3 EntranceWallCutMax = new Vector3(39.35f, 2.36f, 9.65f);
        private static readonly Vector3 EntranceFloorCutMin = new Vector3(37.95f, -0.15f, 9.00f);
        private static readonly Vector3 EntranceFloorCutMax = new Vector3(39.35f, 0.15f, 9.42f);
        private static readonly Vector3 EntranceExteriorCutMin = new Vector3(37.80f, -0.15f, 7.05f);
        private static readonly Vector3 EntranceExteriorCutMax = new Vector3(39.50f, 2.55f, 9.36f);

        // Exact 8-plane chamfered-arch subtraction bounds in Sanctum Tunnel Nook local space
        // (origin = SanctumNookOrigin at visual floor Y = -14.076m, yaw = SanctumNookYaw = 82 deg):
        // - Lower bound ly = +0.010m stays strictly ABOVE the untouched vanilla visual tunnel floor (ly = 0.000m)
        //   while cleanly removing the raised east rail/curb beam (ly <= +0.195m, lz in [-0.870..-0.600]),
        //   sloped lower wall, curved wall panels, and horizontal conduit pipes inside the arched bore opening.
        // - Any <=10mm rail base stub below ly=+0.010m is completely buried inside our +14mm steel threshold deck plate,
        //   and flanking steel cheek buttresses / rail-abutment shoes (|lx| in [0.73..1.06], lz in [-0.90..+0.14]) seal
        //   both sides of the lower cut and encase the severed curb-rail ends 100% airtight.
        // - Upper 45-deg arch chamfers (|lx| + (ly - 1.24) <= 1.10 -> r_max ~ 0.83m) stay strictly outside the
        //   r = 0.74m inner bore and strictly inside the r = 1.06m bolted steel arch collar.
        private static readonly Vector3 SanctumWallCutLocalMin = new Vector3(-0.75f, 0.010f, -0.89f);
        private static readonly Vector3 SanctumWallCutLocalMax = new Vector3(0.75f, 1.99f, 1.25f);
        private const float SanctumArchSpringY = 1.24f;
        private const float SanctumArchChamferDist = 0.78f; // (|lx| + (ly - 1.24)) * 0.7071 <= 0.78m

        // Active cinematic ride state
        private RidePhase _ridePhase = RidePhase.Idle;
        private RideDestination _rideDest;
        private NookRig _departRig;
        private NookRig _arriveRig;
        private float _phaseElapsed;
        private bool _warpDispatched;
        private bool _closingArrivalDoor;
        private float _arrivalDoorCloseT;
        private FirstPersonController _frozenFpc;
        private bool _frozenFpcWasEnabled;
        private Transform _lookPlayerTf;
        private Transform _lookCamTf;
        private Quaternion _lookStartPlayerRot;
        private Quaternion _lookTargetPlayerRot;
        private Quaternion _lookStartCamLocalRot;
        private Quaternion _lookTargetCamLocalRot;
        private bool _hasLookTarget;

        private const float DoorSwingDuration = 0.72f;
        private const float FadeOutDuration = 0.62f;
        private const float RollingMinDuration = 2.40f;
        private const float FadeInDuration = 0.72f;

        public static bool IsRideActive => _instance != null && _instance._ridePhase != RidePhase.Idle;

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
        }

        public void OnNewDay(int dayNumber)
        {
            ResetDayState();
            EnsureSharedTemplates();
            _nextBuildCheckAt = Time.unscaledTime + 0.43f; // staggered prime offset per bp-il2cpp-performance
        }


        public void OnUpdate()
        {
            if (GridManager.Instance == null) return;

            try
            {
                if (_ridePhase != RidePhase.Idle)
                {
                    TickRideSequence();
                    return;
                }

                // Smoothly swing arrival door shut behind player right after exiting
                if (_closingArrivalDoor && _arriveRig != null && _arriveRig.DoorPivot != null)
                {
                    _arrivalDoorCloseT += Mathf.Min(Time.unscaledDeltaTime, 0.05f) / 0.85f;
                    float t = Mathf.Clamp01(_arrivalDoorCloseT);
                    float eased = t * t * (3f - 2f * t);
                    _arriveRig.DoorPivot.localRotation = Quaternion.Euler(0f, Mathf.Lerp(DoorOpenAngleDeg * 0.88f, 0f, eased), 0f);
                    if (t >= 1f)
                    {
                        _closingArrivalDoor = false;
                        ExpansionAudioService.PlayOneShot2D("Slide into Place - Generic Click Metal Small 07 A", 0.38f, 0.92f, MixerBus.Gameplay);
                    }
                }

                float now = Time.unscaledTime;

                // 1. Lazy-build Entrance Hall & Sanctum Tunnel nooks (O(depth) scene lookup, never FindObjectsOfTypeAll)
                if ((!_entranceBuilt || !_sanctumBuilt) && now >= _nextBuildCheckAt)
                {
                    _nextBuildCheckAt = now + 0.67f;
                    if (_masterBequestMat == null || _outlineMat == null || _unlitColorMat == null)
                        EnsureSharedTemplates();
                    if (_masterBequestMat != null)
                    {
                        if (!_entranceBuilt) TryBuildEntranceHallNook();
                        if (!_sanctumBuilt) TryBuildSanctumTunnelNook();
                    }
                }

                // 2. React immediately whenever Orinda Aries Train Pass unlock status or inside-Manor state changes
                //    (both tunnels and parked minecarts stay present once the memento is unlocked;
                //     world interaction & [E] / locked clunk are handled via WorldInteractionService!)
                bool insideChanged = UpdatePlayerInsideManorForNook();
                bool passUnlocked = IsTrainPassUnlocked();
                if (passUnlocked != _lastPassUnlocked || insideChanged)
                {
                    _lastPassUnlocked = passUnlocked;
                    SyncNookStates(passUnlocked);
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[OrindaMinecartNook] OnUpdate error: {ex.Message}");
            }
        }

        // =====================================================================
        // Public & Debug API
        // =====================================================================

        /// <summary>True once the player has permanently unlocked the Orinda Aries Train Pass memento (tunnels &amp; carts present).</summary>
        public static bool IsTrainPassUnlocked()
        {
            return SigilManager.IsAcquired(RealmId.OrindaAries) || SigilManager.IsEquipped(RealmId.OrindaAries);
        }

        /// <summary>True only while the player is actively carrying the Orinda Aries Train Pass memento today (carts interactable).</summary>
        public static bool IsTrainPassActive()
        {
            return SigilManager.IsEquipped(RealmId.OrindaAries);
        }

        public static void BeginCinematicReturnToEntranceHallFromB2()
        {
            if (_instance == null) return;
            _instance.StartDirectFadeRide(RideDestination.EntranceHall);
        }

        public static bool TriggerRideFromEntranceHall()
        {
            if (_instance == null) return false;
            if (!_instance._entranceBuilt) _instance.TryBuildEntranceHallNook();
            if (_instance._entranceRig == null) return false;
            _instance._playerInsideManorForNook = true;
            _instance.SyncNookStates(true);
            _instance.StartRideFromRig(_instance._entranceRig);
            return true;
        }

        public static bool TriggerRideFromSanctumTunnel()
        {
            if (_instance == null) return false;
            if (!_instance._sanctumBuilt) _instance.TryBuildSanctumTunnelNook();
            if (_instance._sanctumRig == null) return false;
            _instance.SyncNookStates(true);
            _instance.StartRideFromRig(_instance._sanctumRig);
            return true;
        }

#if DEBUG
        public static string GetDebugSummary()
        {
            if (_instance == null) return "OrindaMinecartNookController not initialized";
            return $"passUnlocked={IsTrainPassUnlocked()} passCarried={IsTrainPassActive()} " +
                   $"ehBuilt={_instance._entranceBuilt} ehOpen={_instance._entranceOpened} " +
                   $"stBuilt={_instance._sanctumBuilt} stOpen={_instance._sanctumNookOpen} " +
                   $"b2Express={ExpansionSaveState.Current.OrindianRailExpressUnlocked} phase={_instance._ridePhase}";
        }
#endif

        // =====================================================================
        // Day Reset & State Sync
        // =====================================================================

        private void ResetDayState()
        {
            CancelActiveRide();

            RestoreCutMeshes(_entranceCutRecords);
            RestoreCutMeshes(_entranceExteriorCutRecords);
            RestoreCutMeshes(_sanctumCutRecords);
            _entranceCutRecords.Clear();
            _entranceExteriorCutRecords.Clear();
            _sanctumCutRecords.Clear();

            if (_entranceRig?.Root != null) Object.Destroy(_entranceRig.Root);
            if (_sanctumRig?.Root != null) Object.Destroy(_sanctumRig.Root);
            _entranceRig = null;
            _sanctumRig = null;
            _entranceWallCollider = null;
            _sanctumWallCollider = null;
            _entranceBuilt = false;
            _sanctumBuilt = false;
            _entranceOpened = false;
            _playerInsideManorForNook = true;
            _sanctumNookOpen = false;
            _lastPassUnlocked = false;
            _closingArrivalDoor = false;
        }

        private bool UpdatePlayerInsideManorForNook()
        {
            if (!_entranceBuilt) return false;
            var playerTf = ExpansionSceneCache.GetPlayerTransform();
            if (playerTf == null) return false;
            Vector3 p = playerTf.position;
            bool next = _playerInsideManorForNook
                ? (p.z >= 9.05f && p.y >= -2.5f)
                : (p.z >= 9.35f && p.y >= -2.5f);
            if (next == _playerInsideManorForNook) return false;
            _playerInsideManorForNook = next;
            return true;
        }

        private void SyncNookStates(bool nookUnlocked)
        {
            // 1. Entrance Hall SE Nook: seamlessly closed vanilla wall when !nookUnlocked OR when standing outside the Manor
            //    (so neither the nook shell nor the exterior facade cutout ever shows from the front porch/driveway!).
            bool showEntranceNook = nookUnlocked && _playerInsideManorForNook;
            if (_entranceBuilt && _entranceRig != null && _entranceRig.Root != null)
            {
                if (_entranceOpened != showEntranceNook)
                {
                    _entranceOpened = showEntranceNook;
                    ApplyCutState(_entranceCutRecords, cutActive: showEntranceNook);
                    ApplyCutState(_entranceExteriorCutRecords, cutActive: showEntranceNook);
                }
                _entranceRig.Root.SetActive(showEntranceNook);
                if (showEntranceNook && _entranceRig.DoorPivot != null)
                    _entranceRig.DoorPivot.localRotation = Quaternion.identity;
            }

            // 2. Sanctum Tunnel Pre-Red-Door Nook: ALWAYS visible!
            //    !nookUnlocked => Option 2 Sealed Solid Iron Bulkhead + unlit lantern + NO cart
            //     nookUnlocked => Bulkhead retracted + warm amber lantern lit + snug collision-blocking cart parked in mouth!
            if (_sanctumBuilt && _sanctumRig != null && _sanctumRig.Root != null)
            {
                _sanctumNookOpen = nookUnlocked;
                _sanctumRig.Root.SetActive(true);
                if (_sanctumRig.BulkheadGo != null)
                    _sanctumRig.BulkheadGo.SetActive(!nookUnlocked);
                if (_sanctumRig.CartRoot != null)
                    _sanctumRig.CartRoot.SetActive(nookUnlocked);
                if (nookUnlocked && _sanctumRig.DoorPivot != null)
                    _sanctumRig.DoorPivot.localRotation = Quaternion.identity;
                if (_sanctumRig.LanternLight != null)
                    _sanctumRig.LanternLight.enabled = nookUnlocked;
                if (_sanctumRig.LanternGlassMat != null)
                {
                    Color col = nookUnlocked ? new Color(0.92f, 0.66f, 0.28f, 1f) : new Color(0.16f, 0.20f, 0.24f, 1f);
                    if (_sanctumRig.LanternGlassMat.HasProperty("_Color"))
                        _sanctumRig.LanternGlassMat.SetColor("_Color", col);
                }
            }
        }

        // =====================================================================
        // Nook Construction (Entrance Hall SE & Sanctum Tunnel Pre-Red-Door)
        // =====================================================================

        private void TryBuildEntranceHallNook()
        {
            var ehGo = ExpansionSceneCache.GetEntranceHall();
            if (ehGo == null) return;

            // Locate & prepare exact 3D box-clipped cutouts on Entrance Hall SE south wall meshes
            // (X in [37.95..39.35], Y in [-0.12..2.36], Z in [9.15..9.65]).
            // Exact polygon clipping removes tall pilaster ribbons & wide baseboard strips inside the opening
            // while preserving 100% of the wall west of Vase 1, east corner trim, and upper wall above the lintel!
            Transform baked = ehGo.transform.Find("_Static/Baked");
            string[] bakedTargets =
            {
                "_Combined Mesh [Layer 14 - Cast Recieve]",
                "_Combined Mesh [Layer 2 - Cast Recieve]",
                "_Combined Mesh [Layer 13 - Cast Recieve]",
                "_Combined Mesh [NO LIGHT SOUTH]",
                "_Combined Mesh [NO LIGHT CENTER]"
            };
            if (baked != null)
            {
                for (int i = 0; i < bakedTargets.Length; i++)
                {
                    var tf = baked.Find(bakedTargets[i]);
                    if (tf == null) continue;
                    var mf = tf.GetComponent<MeshFilter>();
                    if (mf != null && mf.sharedMesh != null && mf.sharedMesh.isReadable)
                        PrepareBoxClippedCutRecord(_entranceCutRecords, mf, EntranceWallCutMin, EntranceWallCutMax);
                }

                // Also clip Entrance Hall checkered floor strictly behind the south wall plane (Z in [9.00..9.42])
                // so it stops cleanly at the doorway threshold and never z-fights beneath the parked minecart.
                var floorTf = baked.Find("_Combined Mesh [Layer 2 - No Shadows]");
                if (floorTf != null)
                {
                    var floorMf = floorTf.GetComponent<MeshFilter>();
                    if (floorMf != null && floorMf.sharedMesh != null && floorMf.sharedMesh.isReadable)
                        PrepareBoxClippedCutRecord(_entranceCutRecords, floorMf, EntranceFloorCutMin, EntranceFloorCutMax);
                }
            }

            // Also prepare inside-Manor-only exterior facade clearance cuts for the nook cavity behind the south wall
            // (Z in [7.05..9.36]): prevents front porch masonry, BP Mansion Standard - RIGHT shelf, and REVERSE FRONT FACADE
            // balustrade from poking through the minecart while inside Entrance Hall, and restores untouched vanilla when outside!
            PrepareEntranceExteriorClearanceCuts();

            // Keep vanilla Entrance Hall - COLLIDER 100% UNTOUCHED so player can never slip past the nook or Vase 1 into void!
            // Cache it solely so our proximity hover raycast can see the minecart through the open SE doorway window.
            var ehColTf = ehGo.transform.Find("_COLLIDERS/Entrance Hall - COLLIDER");
            if (ehColTf != null)
                _entranceWallCollider = ehColTf.GetComponent<Collider>();

            // Build Nook & Minecart rig parented cleanly under Entrance Hall so native room culling manages it automatically!
            var root = new GameObject("CotR_OrindaEntranceHallNook");
            root.transform.SetParent(ehGo.transform, false);
            root.transform.position = EntranceNookOrigin;
            root.transform.rotation = Quaternion.Euler(0f, EntranceNookYaw, 0f);

            var rig = new NookRig { Root = root };

            // Nook stone/timber shell
            Texture2D stoneTex = LoadPropTexture("BluePrinceExpansion.Props.orinda_nook_stone_tex.png");
            SpawnObjProp("EntranceNookShell", "BluePrinceExpansion.Props.orinda_nook_entrance_hall.obj", stoneTex,
                root.transform, Vector3.zero, Quaternion.identity, hullThickness: 0.009f,
                out Material lanternGlassMat);
            rig.LanternGlassMat = lanternGlassMat;

            // Warm tungsten amber lantern point light calibrated for Bequest toon ramp (no white-hot blowout!)
            var lightGo = new GameObject("EH_NookLanternLight");
            lightGo.transform.SetParent(root.transform, false);
            lightGo.transform.localPosition = new Vector3(0.0f, 1.70f, 0.36f);
            var lt = lightGo.AddComponent<Light>();
            lt.type = LightType.Point;
            lt.color = new Color(1.0f, 0.66f, 0.30f);
            lt.intensity = 0.88f;
            lt.range = 2.95f;
            lt.shadows = LightShadows.None;
            rig.LanternLight = lt;

            // Floor safety collider under threshold & tracks
            AddBoxColliderChild(root.transform, "EH_NookFloorCol", new Vector3(0f, -0.05f, 0.20f), new Vector3(1.50f, 0.10f, 2.20f));

            // Full-width collision-blocking wall across the bore behind/around the cart so player can NEVER slip past into the tunnel!
            AddBoxColliderChild(root.transform, "EH_TunnelBlockCol", new Vector3(0f, 1.15f, 0.85f), new Vector3(1.60f, 2.30f, 1.45f));

            // Spawn the parked Orindian Transit Minecart with hinged rear door
            BuildMinecartInRig(rig, root.transform);

            _entranceRig = rig;
            _entranceBuilt = true;
            var initPlayerTf = ExpansionSceneCache.GetPlayerTransform();
            if (initPlayerTf != null)
                _playerInsideManorForNook = initPlayerTf.position.z >= 9.25f && initPlayerTf.position.y >= -2.5f;
            _lastPassUnlocked = IsTrainPassUnlocked();
            SyncNookStates(_lastPassUnlocked);
            ExpansionCore.DebugInfo($"[OrindaMinecartNook] Built Entrance Hall SE Nook (wallCuts={_entranceCutRecords.Count}, extCuts={_entranceExteriorCutRecords.Count}, open={_entranceOpened}).");
        }

        private void TryBuildSanctumTunnelNook()
        {
            var ug = ExpansionSceneCache.GetUndergroundRoot();
            if (ug == null) return;
            var stCull = ug.transform.Find("Sanctum Tunnel/_CULLABLE - sanctum tunnel");
            if (stCull == null) return;

            // Wait until Tunnel Segemnt 2 mesh is present (it's in sharedassets2, so normally ready immediately)
            var seg2Tf = stCull.Find("_STATIC/LAYER 2/Tunnel Segemnt 2");
            if (seg2Tf == null) return;
            var seg2Mf = seg2Tf.GetComponent<MeshFilter>();
            if (seg2Mf == null || seg2Mf.sharedMesh == null) return;

            // Exact 8-plane chamfered-arch polygon subtraction in Sanctum Nook local space:
            // removes every wall panel, curb, and horizontal conduit face inside the arched bore opening while
            // keeping adjacent curved tunnel segments & floor 100% airtight behind the bolted steel arch collar!
            if (seg2Mf.sharedMesh.isReadable)
                PrepareSanctumArchClippedCutRecord(_sanctumCutRecords, seg2Mf);

            var outTunnelTf = stCull.Find("_STATIC/NO LIGHT/OUT_Round Tunnel");
            if (outTunnelTf != null)
            {
                var outMf = outTunnelTf.GetComponent<MeshFilter>();
                if (outMf != null && outMf.sharedMesh != null && outMf.sharedMesh.isReadable)
                    PrepareSanctumArchClippedCutRecord(_sanctumCutRecords, outMf);
            }

            // Keep vanilla Round Tunnel COLLIDER 100% UNTOUCHED!
            // Its curved East wall panels are ~4.35m long each (Z=91.19..95.49 and Z=95.49..99.88), so cutting
            // triangles out of Round Tunnel COLLIDER would open multi-meter void holes north & south of the cart!
            // Leaving it untouched guarantees 100% airtight vanilla collision all along the wall AND prevents
            // venturing into the dark bore; we cache it so the minecart hover raycast passes through the arch window.
            var stColTf = stCull.Find("_COLLIDERS/_Audio Colliders/Round Tunnel COLLIDER");
            if (stColTf != null)
                _sanctumWallCollider = stColTf.GetComponent<Collider>();

            // Always apply the tunnel wall opening cut (since the Sanctum Tunnel nook is physically built into the tunnel wall
            // from Day 1 — sealed by Option 2 Solid Bulkhead before Train Pass, open with minecart after!)
            ApplyCutState(_sanctumCutRecords, cutActive: true);

            var root = new GameObject("CotR_OrindaSanctumTunnelNook");
            root.transform.SetParent(stCull, false);
            root.transform.position = SanctumNookOrigin;
            root.transform.rotation = Quaternion.Euler(0f, SanctumNookYaw, 0f);

            var rig = new NookRig { Root = root };

            Texture2D tunnelTex = LoadPropTexture("BluePrinceExpansion.Props.orinda_nook_tunnel_tex.png");

            // Riveted circular steel bore shell + arch collar + keystone shield + hanging lantern + emerging rails
            SpawnObjProp("SanctumNookShell", "BluePrinceExpansion.Props.orinda_nook_sanctum_tunnel.obj", tunnelTex,
                root.transform, Vector3.zero, Quaternion.identity, hullThickness: 0.010f,
                out Material lanternGlassMat);
            rig.LanternGlassMat = lanternGlassMat;

            // Option 2: Sealed Solid Riveted Iron Bulkhead Shutter (with canonical Orinda Core-over-Rails shield)
            var bulkheadGo = SpawnObjProp("SanctumNookBulkhead", "BluePrinceExpansion.Props.orinda_nook_sanctum_bulkhead.obj", tunnelTex,
                root.transform, Vector3.zero, Quaternion.identity, hullThickness: 0.008f,
                out _);
            if (bulkheadGo != null)
            {
                AddBoxColliderChild(bulkheadGo.transform, "BulkheadBlockCol", new Vector3(0f, 1.05f, -0.06f), new Vector3(1.56f, 2.10f, 0.25f));
                rig.BulkheadGo = bulkheadGo;
            }

            // Warm tungsten amber signal lantern light calibrated for Bequest toon ramp (no white-hot blowout!)
            var lightGo = new GameObject("ST_NookLanternLight");
            lightGo.transform.SetParent(root.transform, false);
            lightGo.transform.localPosition = new Vector3(0.0f, 1.60f, 0.24f);
            var lt = lightGo.AddComponent<Light>();
            lt.type = LightType.Point;
            lt.color = new Color(1.0f, 0.64f, 0.28f);
            lt.intensity = 0.85f;
            lt.range = 3.25f;
            lt.shadows = LightShadows.None;
            rig.LanternLight = lt;

            // Floor safety collider inside bore (kept behind Round Tunnel COLLIDER east wall at Z=-0.65 so walkway stays smooth)
            // + full-width tunnel-blocking collider behind/around the minecart
            AddBoxColliderChild(root.transform, "ST_NookFloorCol", new Vector3(0f, -0.05f, 0.45f), new Vector3(1.60f, 0.10f, 1.80f));
            AddBoxColliderChild(root.transform, "ST_TunnelBlockCol", new Vector3(0f, 1.08f, 0.85f), new Vector3(1.60f, 2.16f, 1.45f));

            // Spawn the parked Orindian Transit Minecart with hinged rear door
            BuildMinecartInRig(rig, root.transform);

            _sanctumRig = rig;
            _sanctumBuilt = true;
            SyncNookStates(IsTrainPassUnlocked());
            ExpansionCore.DebugInfo($"[OrindaMinecartNook] Built Sanctum Tunnel Pre-Red-Door Nook at {SanctumNookOrigin} (cutMeshes={_sanctumCutRecords.Count}, open={_sanctumNookOpen}).");
        }

        private void BuildMinecartInRig(NookRig rig, Transform nookRoot)
        {
            var cartRoot = new GameObject("CotR_OrindianMinecart");
            cartRoot.transform.SetParent(nookRoot, false);
            cartRoot.transform.localPosition = CartLocalPos;
            cartRoot.transform.localRotation = Quaternion.identity;

            Texture2D cartTex = LoadPropTexture("BluePrinceExpansion.Props.orinda_minecart_tex.png");
            SpawnObjProp("MinecartBody", "BluePrinceExpansion.Props.orinda_minecart_body.obj", cartTex,
                cartRoot.transform, Vector3.zero, Quaternion.identity, hullThickness: 0.006f, out _);

            // Hinged rear tailgate door pivoted at exact left hinge pin
            var doorPivot = new GameObject("DoorHingePivot");
            doorPivot.transform.SetParent(cartRoot.transform, false);
            doorPivot.transform.localPosition = DoorHingeLocalPos;
            doorPivot.transform.localRotation = Quaternion.identity;

            SpawnObjProp("MinecartRearDoor", "BluePrinceExpansion.Props.orinda_minecart_door.obj", cartTex,
                doorPivot.transform, Vector3.zero, Quaternion.identity, hullThickness: 0.005f, out _);

            // Solid cart collider (blocks player + serves as clean hover/click target!)
            var interactGo = new GameObject("CotR_MinecartInteractCollider");
            interactGo.transform.SetParent(cartRoot.transform, false);
            interactGo.transform.localPosition = new Vector3(0f, 0.62f, -0.05f);
            var box = interactGo.AddComponent<BoxCollider>();
            box.size = new Vector3(1.24f, 1.24f, 1.56f);

            rig.CartRoot = cartRoot;
            rig.DoorPivot = doorPivot.transform;
            rig.CartInteractCollider = box;
            rig.CartWorldCenter = cartRoot.transform.position + Vector3.up * 0.62f;

            // Register minecart with unified WorldInteractionService (supports LMB & [E], ignores nook wall & player colliders!)
            var capturedRig = rig;
            BluePrinceFramework.Interaction.WorldInteractionService.Instance.Register(
                new BluePrinceFramework.Interaction.DelegateWorldInteractable(
                    box,
                    maxDistance: 4.8f,
                    onClick: () => OnMinecartInteractClicked(capturedRig),
                    canInteract: () => CanInteractWithMinecartRig(capturedRig),
                    allowKeyE: true,
                    ignoreOccluder: occluder => ShouldIgnoreMinecartOccluder(capturedRig, occluder)));
        }

        private bool CanInteractWithMinecartRig(NookRig rig)
        {
            if (rig == null || rig.CartRoot == null || !rig.CartRoot.activeInHierarchy) return false;
            if (!IsTrainPassUnlocked()) return false;
            bool isEntrance = (rig == _entranceRig);
            if (isEntrance && !_entranceOpened) return false;
            if (!isEntrance && !_sanctumNookOpen) return false;
            var cam = ExpansionSceneCache.GetPlayerCamera();
            if (cam == null || rig.Root == null) return false;
            // Ensure camera is on the walkable front side of the nook (negative local Z in nook frame)
            return rig.Root.transform.InverseTransformPoint(cam.transform.position).z < 0.25f;
        }

        private bool ShouldIgnoreMinecartOccluder(NookRig rig, Collider occluder)
        {
            if (occluder == null) return true;
            Collider passThroughWall = (rig == _entranceRig) ? _entranceWallCollider : _sanctumWallCollider;
            if (occluder == passThroughWall) return true;
            Transform playerTf = ExpansionSceneCache.GetPlayerTransform();
            return playerTf != null && occluder.transform.IsChildOf(playerTf);
        }

        private void OnMinecartInteractClicked(NookRig rig)
        {
            if (rig == null || _ridePhase != RidePhase.Idle) return;
            if (!IsTrainPassActive())
            {
                // Train Pass unlocked but not carried today -> crisp 3D metallic locked clunk!
                ExpansionAudioService.PlayOneShot3D("DOOR-LOCK_GEN-HDF-09763", rig.CartWorldCenter, 0.58f, 0.94f, 12f, MixerBus.Gameplay);
                return;
            }
            StartRideFromRig(rig);
        }

        private void PrepareEntranceExteriorClearanceCuts()
        {
            var terrain = ExpansionSceneCache.GetTerrainRoot();
            if (terrain != null)
            {
                string[] terrainTargets =
                {
                    "SOUTH SECTOR/mansion Entrance",
                    "SOUTH SECTOR/mansion Entrance/BAKE LAYERS/_Combined Mesh [mansion entrance - NO LIGHT]",
                    "SOUTH SECTOR/REVERSE FRONT FACADE",
                    "SOUTH SECTOR/REVERSE FRONT FACADE/_Combined Mesh [REVERSE GRASS - BAKE]"
                };
                for (int i = 0; i < terrainTargets.Length; i++)
                {
                    var tf = terrain.transform.Find(terrainTargets[i]);
                    if (tf == null) continue;
                    var mf = tf.GetComponent<MeshFilter>();
                    if (mf != null && mf.sharedMesh != null && mf.sharedMesh.isReadable)
                        PrepareBoxClippedCutRecord(_entranceExteriorCutRecords, mf, EntranceExteriorCutMin, EntranceExteriorCutMax);
                }
            }

            var mansion = GameBridge.FindSceneObject("/THE MANSION");
            if (mansion != null)
            {
                string[] mansionTargets =
                {
                    "_STATIC - mansion/NonEntrance/BP Mansion Standard - RIGHT",
                    "_STATIC - mansion/NonEntrance/BP Mansion Standard - RIGHT/OUT_Right"
                };
                for (int i = 0; i < mansionTargets.Length; i++)
                {
                    var tf = mansion.transform.Find(mansionTargets[i]);
                    if (tf == null) continue;
                    var mf = tf.GetComponent<MeshFilter>();
                    if (mf != null && mf.sharedMesh != null && mf.sharedMesh.isReadable)
                        PrepareBoxClippedCutRecord(_entranceExteriorCutRecords, mf, EntranceExteriorCutMin, EntranceExteriorCutMax);
                }
            }
        }

        // =====================================================================
        // Surgical Readable-Mesh Opening Predicates & Exact 3D Box Clipper
        // =====================================================================

        private struct ClipVert
        {
            public Vector3 LocalPos;
            public Vector3 WorldPos;
            public Vector3 Normal;
            public Vector4 Tangent;
            public Vector2 Uv;
            public Vector2 Uv2;
            public Vector2 Uv3;
            public Vector2 Uv4;
            public Color32 Color;
        }

        private static ClipVert LerpClipVert(in ClipVert a, in ClipVert b, float t)
        {
            Vector3 nrm = Vector3.Lerp(a.Normal, b.Normal, t);
            if (nrm.sqrMagnitude > 1e-8f) nrm.Normalize();
            return new ClipVert
            {
                LocalPos = Vector3.Lerp(a.LocalPos, b.LocalPos, t),
                WorldPos = Vector3.Lerp(a.WorldPos, b.WorldPos, t),
                Normal = nrm,
                Tangent = Vector4.Lerp(a.Tangent, b.Tangent, t),
                Uv = Vector2.Lerp(a.Uv, b.Uv, t),
                Uv2 = Vector2.Lerp(a.Uv2, b.Uv2, t),
                Uv3 = Vector2.Lerp(a.Uv3, b.Uv3, t),
                Uv4 = Vector2.Lerp(a.Uv4, b.Uv4, t),
                Color = Color32.Lerp(a.Color, b.Color, t)
            };
        }

        private static void AppendClipVert(List<ClipVert> list, in ClipVert v)
        {
            int count = list.Count;
            if (count > 0 && (list[count - 1].WorldPos - v.WorldPos).sqrMagnitude < 1e-10f)
                return;
            list.Add(v);
        }

        private static void SplitPolyByAxisPlane(
            List<ClipVert> poly,
            int axis,
            float planeVal,
            bool keepGreaterAsInside,
            List<ClipVert> insideOut,
            List<ClipVert> outsideOut)
        {
            insideOut.Clear();
            outsideOut.Clear();
            int n = poly.Count;
            if (n < 3) return;

            ClipVert prev = poly[n - 1];
            float prevCoord = axis == 0 ? prev.WorldPos.x : (axis == 1 ? prev.WorldPos.y : prev.WorldPos.z);
            float dPrev = keepGreaterAsInside ? (prevCoord - planeVal) : (planeVal - prevCoord);
            bool prevIn = dPrev >= 0f;

            for (int i = 0; i < n; i++)
            {
                ClipVert cur = poly[i];
                float curCoord = axis == 0 ? cur.WorldPos.x : (axis == 1 ? cur.WorldPos.y : cur.WorldPos.z);
                float dCur = keepGreaterAsInside ? (curCoord - planeVal) : (planeVal - curCoord);
                bool curIn = dCur >= 0f;

                if (prevIn && curIn)
                {
                    AppendClipVert(insideOut, cur);
                }
                else if (!prevIn && !curIn)
                {
                    AppendClipVert(outsideOut, cur);
                }
                else if (prevIn && !curIn)
                {
                    float denom = dPrev - dCur;
                    float t = denom > 1e-8f ? Mathf.Clamp01(dPrev / denom) : 0.5f;
                    ClipVert mid = LerpClipVert(prev, cur, t);
                    AppendClipVert(insideOut, mid);
                    AppendClipVert(outsideOut, mid);
                    AppendClipVert(outsideOut, cur);
                }
                else
                {
                    float denom = dCur - dPrev;
                    float t = denom > 1e-8f ? Mathf.Clamp01(-dPrev / denom) : 0.5f;
                    ClipVert mid = LerpClipVert(prev, cur, t);
                    AppendClipVert(outsideOut, mid);
                    AppendClipVert(insideOut, mid);
                    AppendClipVert(insideOut, cur);
                }

                prev = cur;
                dPrev = dCur;
                prevIn = curIn;
            }

            if (insideOut.Count > 1 && (insideOut[0].WorldPos - insideOut[insideOut.Count - 1].WorldPos).sqrMagnitude < 1e-10f)
                insideOut.RemoveAt(insideOut.Count - 1);
            if (outsideOut.Count > 1 && (outsideOut[0].WorldPos - outsideOut[outsideOut.Count - 1].WorldPos).sqrMagnitude < 1e-10f)
                outsideOut.RemoveAt(outsideOut.Count - 1);
        }

        private static float ComputePolyArea(List<ClipVert> poly)
        {
            if (poly.Count < 3) return 0f;
            Vector3 p0 = poly[0].WorldPos;
            float area = 0f;
            for (int i = 1; i < poly.Count - 1; i++)
                area += Vector3.Cross(poly[i].WorldPos - p0, poly[i + 1].WorldPos - p0).magnitude * 0.5f;
            return area;
        }

        /// <summary>
        /// Exact 6-plane Sutherland-Hodgman 3D AABB subtraction on a readable Unity Mesh:
        /// removes the exact intersection of every overlapping triangle with [boxMin, boxMax] while preserving
        /// every outside portion with linearly interpolated normals, tangents, UVs, lightmap UV2s, and vertex colors.
        /// </summary>
        private static void PrepareBoxClippedCutRecord(List<CutMeshRecord> list, MeshFilter mf, Vector3 boxMin, Vector3 boxMax)
        {
            if (mf == null) return;
            Mesh src = mf.sharedMesh;
            Transform tf = mf.transform;
            if (src == null || tf == null || !src.isReadable) return;

            var srcVerts = src.vertices;
            if (srcVerts == null || srcVerts.Length == 0) return;
            int vCount = srcVerts.Length;

            var srcNormals = src.normals;
            var srcTangents = src.tangents;
            var srcUv = src.uv;
            var srcUv2 = src.uv2;
            var srcUv3 = src.uv3;
            var srcUv4 = src.uv4;
            var srcColors = src.colors32;

            bool hasNormals = srcNormals != null && srcNormals.Length == vCount;
            bool hasTangents = srcTangents != null && srcTangents.Length == vCount;
            bool hasUv = srcUv != null && srcUv.Length == vCount;
            bool hasUv2 = srcUv2 != null && srcUv2.Length == vCount;
            bool hasUv3 = srcUv3 != null && srcUv3.Length == vCount;
            bool hasUv4 = srcUv4 != null && srcUv4.Length == vCount;
            bool hasColors = srcColors != null && srcColors.Length == vCount;

            var worldVerts = new Vector3[vCount];
            var outVerts = new List<Vector3>(vCount + 128);
            var outNormals = hasNormals ? new List<Vector3>(vCount + 128) : null;
            var outTangents = hasTangents ? new List<Vector4>(vCount + 128) : null;
            var outUv = hasUv ? new List<Vector2>(vCount + 128) : null;
            var outUv2 = hasUv2 ? new List<Vector2>(vCount + 128) : null;
            var outUv3 = hasUv3 ? new List<Vector2>(vCount + 128) : null;
            var outUv4 = hasUv4 ? new List<Vector2>(vCount + 128) : null;
            var outColors = hasColors ? new List<Color32>(vCount + 128) : null;

            for (int i = 0; i < vCount; i++)
            {
                Vector3 lv = srcVerts[i];
                worldVerts[i] = tf.TransformPoint(lv);
                outVerts.Add(lv);
                if (hasNormals) outNormals.Add(srcNormals[i]);
                if (hasTangents) outTangents.Add(srcTangents[i]);
                if (hasUv) outUv.Add(srcUv[i]);
                if (hasUv2) outUv2.Add(srcUv2[i]);
                if (hasUv3) outUv3.Add(srcUv3[i]);
                if (hasUv4) outUv4.Add(srcUv4[i]);
                if (hasColors) outColors.Add(srcColors[i]);
            }

            int subCount = src.subMeshCount;
            bool anyModified = false;
            var newSubTris = new int[subCount][];

            var curInside = new List<ClipVert>(12);
            var nextInside = new List<ClipVert>(12);
            var outsidePieces = new List<ClipVert>[6];
            for (int p = 0; p < 6; p++) outsidePieces[p] = new List<ClipVert>(10);

            int[] planeAxes = { 0, 0, 1, 1, 2, 2 };
            float[] planeVals = { boxMin.x, boxMax.x, boxMin.y, boxMax.y, boxMin.z, boxMax.z };
            bool[] planeGreater = { true, false, true, false, true, false };

            for (int s = 0; s < subCount; s++)
            {
                var tris = src.GetTriangles(s);
                if (tris == null || tris.Length < 3)
                {
                    newSubTris[s] = tris ?? Array.Empty<int>();
                    continue;
                }

                var kept = new List<int>(tris.Length);
                for (int i = 0; i < tris.Length; i += 3)
                {
                    int i0 = tris[i], i1 = tris[i + 1], i2 = tris[i + 2];
                    Vector3 w0 = worldVerts[i0];
                    Vector3 w1 = worldVerts[i1];
                    Vector3 w2 = worldVerts[i2];

                    float txMin = Mathf.Min(w0.x, Mathf.Min(w1.x, w2.x));
                    float txMax = Mathf.Max(w0.x, Mathf.Max(w1.x, w2.x));
                    if (txMax <= boxMin.x || txMin >= boxMax.x) { kept.Add(i0); kept.Add(i1); kept.Add(i2); continue; }
                    float tyMin = Mathf.Min(w0.y, Mathf.Min(w1.y, w2.y));
                    float tyMax = Mathf.Max(w0.y, Mathf.Max(w1.y, w2.y));
                    if (tyMax <= boxMin.y || tyMin >= boxMax.y) { kept.Add(i0); kept.Add(i1); kept.Add(i2); continue; }
                    float tzMin = Mathf.Min(w0.z, Mathf.Min(w1.z, w2.z));
                    float tzMax = Mathf.Max(w0.z, Mathf.Max(w1.z, w2.z));
                    if (tzMax <= boxMin.z || tzMin >= boxMax.z) { kept.Add(i0); kept.Add(i1); kept.Add(i2); continue; }

                    curInside.Clear();
                    curInside.Add(new ClipVert
                    {
                        LocalPos = srcVerts[i0], WorldPos = w0,
                        Normal = hasNormals ? srcNormals[i0] : Vector3.up,
                        Tangent = hasTangents ? srcTangents[i0] : Vector4.zero,
                        Uv = hasUv ? srcUv[i0] : Vector2.zero,
                        Uv2 = hasUv2 ? srcUv2[i0] : Vector2.zero,
                        Uv3 = hasUv3 ? srcUv3[i0] : Vector2.zero,
                        Uv4 = hasUv4 ? srcUv4[i0] : Vector2.zero,
                        Color = hasColors ? srcColors[i0] : new Color32(255, 255, 255, 255)
                    });
                    curInside.Add(new ClipVert
                    {
                        LocalPos = srcVerts[i1], WorldPos = w1,
                        Normal = hasNormals ? srcNormals[i1] : Vector3.up,
                        Tangent = hasTangents ? srcTangents[i1] : Vector4.zero,
                        Uv = hasUv ? srcUv[i1] : Vector2.zero,
                        Uv2 = hasUv2 ? srcUv2[i1] : Vector2.zero,
                        Uv3 = hasUv3 ? srcUv3[i1] : Vector2.zero,
                        Uv4 = hasUv4 ? srcUv4[i1] : Vector2.zero,
                        Color = hasColors ? srcColors[i1] : new Color32(255, 255, 255, 255)
                    });
                    curInside.Add(new ClipVert
                    {
                        LocalPos = srcVerts[i2], WorldPos = w2,
                        Normal = hasNormals ? srcNormals[i2] : Vector3.up,
                        Tangent = hasTangents ? srcTangents[i2] : Vector4.zero,
                        Uv = hasUv ? srcUv[i2] : Vector2.zero,
                        Uv2 = hasUv2 ? srcUv2[i2] : Vector2.zero,
                        Uv3 = hasUv3 ? srcUv3[i2] : Vector2.zero,
                        Uv4 = hasUv4 ? srcUv4[i2] : Vector2.zero,
                        Color = hasColors ? srcColors[i2] : new Color32(255, 255, 255, 255)
                    });

                    for (int p = 0; p < 6; p++)
                    {
                        outsidePieces[p].Clear();
                        if (curInside.Count < 3) continue;
                        SplitPolyByAxisPlane(curInside, planeAxes[p], planeVals[p], planeGreater[p], nextInside, outsidePieces[p]);
                        var tmp = curInside;
                        curInside = nextInside;
                        nextInside = tmp;
                    }

                    // If nothing actually entered the box interior, keep original triangle untouched!
                    if (curInside.Count < 3 || ComputePolyArea(curInside) < 1e-7f)
                    {
                        kept.Add(i0); kept.Add(i1); kept.Add(i2);
                        continue;
                    }

                    anyModified = true;

                    // Emit every clipped piece lying strictly outside [boxMin, boxMax]
                    for (int p = 0; p < 6; p++)
                    {
                        var piece = outsidePieces[p];
                        int pc = piece.Count;
                        if (pc < 3 || ComputePolyArea(piece) < 1e-7f) continue;

                        int baseIdx = outVerts.Count;
                        for (int k = 0; k < pc; k++)
                        {
                            var cv = piece[k];
                            outVerts.Add(cv.LocalPos);
                            if (hasNormals) outNormals.Add(cv.Normal);
                            if (hasTangents) outTangents.Add(cv.Tangent);
                            if (hasUv) outUv.Add(cv.Uv);
                            if (hasUv2) outUv2.Add(cv.Uv2);
                            if (hasUv3) outUv3.Add(cv.Uv3);
                            if (hasUv4) outUv4.Add(cv.Uv4);
                            if (hasColors) outColors.Add(cv.Color);
                        }
                        for (int k = 1; k < pc - 1; k++)
                        {
                            kept.Add(baseIdx);
                            kept.Add(baseIdx + k);
                            kept.Add(baseIdx + k + 1);
                        }
                    }
                }
                newSubTris[s] = kept.ToArray();
            }

            if (!anyModified) return;

            var cloned = new Mesh
            {
                name = src.name + "_CotR_Clipped",
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            if (outVerts.Count > 65535) cloned.indexFormat = IndexFormat.UInt32;
            cloned.vertices = outVerts.ToArray();
            if (hasNormals) cloned.normals = outNormals.ToArray();
            if (hasTangents) cloned.tangents = outTangents.ToArray();
            if (hasUv) cloned.uv = outUv.ToArray();
            if (hasUv2) cloned.uv2 = outUv2.ToArray();
            if (hasUv3) cloned.uv3 = outUv3.ToArray();
            if (hasUv4) cloned.uv4 = outUv4.ToArray();
            if (hasColors) cloned.colors32 = outColors.ToArray();
            cloned.subMeshCount = subCount;
            for (int s = 0; s < subCount; s++)
                cloned.SetTriangles(newSubTris[s], s);
            cloned.RecalculateBounds();

            list.Add(new CutMeshRecord
            {
                Filter = mf,
                Collider = null,
                OriginalMesh = src,
                CutMesh = cloned
            });
        }

        private static void SplitPolyByPlane(
            List<ClipVert> poly,
            Vector3 normal,
            float planeOffset,
            List<ClipVert> insideOut,
            List<ClipVert> outsideOut)
        {
            insideOut.Clear();
            outsideOut.Clear();
            int n = poly.Count;
            if (n < 3) return;

            ClipVert prev = poly[n - 1];
            float dPrev = Vector3.Dot(normal, prev.WorldPos) - planeOffset;
            bool prevIn = dPrev >= 0f;

            for (int i = 0; i < n; i++)
            {
                ClipVert cur = poly[i];
                float dCur = Vector3.Dot(normal, cur.WorldPos) - planeOffset;
                bool curIn = dCur >= 0f;

                if (prevIn && curIn)
                {
                    AppendClipVert(insideOut, cur);
                }
                else if (!prevIn && !curIn)
                {
                    AppendClipVert(outsideOut, cur);
                }
                else if (prevIn && !curIn)
                {
                    float denom = dPrev - dCur;
                    float t = denom > 1e-8f ? Mathf.Clamp01(dPrev / denom) : 0.5f;
                    ClipVert mid = LerpClipVert(prev, cur, t);
                    AppendClipVert(insideOut, mid);
                    AppendClipVert(outsideOut, mid);
                    AppendClipVert(outsideOut, cur);
                }
                else
                {
                    float denom = dCur - dPrev;
                    float t = denom > 1e-8f ? Mathf.Clamp01(-dPrev / denom) : 0.5f;
                    ClipVert mid = LerpClipVert(prev, cur, t);
                    AppendClipVert(outsideOut, mid);
                    AppendClipVert(insideOut, mid);
                    AppendClipVert(insideOut, cur);
                }

                prev = cur;
                dPrev = dCur;
                prevIn = curIn;
            }

            if (insideOut.Count > 1 && (insideOut[0].WorldPos - insideOut[insideOut.Count - 1].WorldPos).sqrMagnitude < 1e-10f)
                insideOut.RemoveAt(insideOut.Count - 1);
            if (outsideOut.Count > 1 && (outsideOut[0].WorldPos - outsideOut[outsideOut.Count - 1].WorldPos).sqrMagnitude < 1e-10f)
                outsideOut.RemoveAt(outsideOut.Count - 1);
        }

        private static Vector3 WorldToSanctumNookLocal(Vector3 worldPos)
        {
            Vector3 rel = worldPos - SanctumNookOrigin;
            float rad = -SanctumNookYaw * Mathf.Deg2Rad;
            float c = Mathf.Cos(rad);
            float s = Mathf.Sin(rad);
            return new Vector3(rel.x * c + rel.z * s, rel.y, -rel.x * s + rel.z * c);
        }

        /// <summary>
        /// Exact 8-plane Sutherland-Hodgman chamfered-arch subtraction in Sanctum Tunnel Nook local space:
        /// removes curved wall panels, lower curbs, and horizontal conduit/ledge faces strictly inside the bore
        /// opening while keeping adjacent 4.35m tunnel panels & floor 100% airtight behind the bolted arch collar.
        /// </summary>
        private static void PrepareSanctumArchClippedCutRecord(List<CutMeshRecord> list, MeshFilter mf)
        {
            if (mf == null) return;
            Mesh src = mf.sharedMesh;
            Transform tf = mf.transform;
            if (src == null || tf == null || !src.isReadable) return;

            var srcVerts = src.vertices;
            if (srcVerts == null || srcVerts.Length == 0) return;
            int vCount = srcVerts.Length;

            var srcNormals = src.normals;
            var srcTangents = src.tangents;
            var srcUv = src.uv;
            var srcUv2 = src.uv2;
            var srcUv3 = src.uv3;
            var srcUv4 = src.uv4;
            var srcColors = src.colors32;

            bool hasNormals = srcNormals != null && srcNormals.Length == vCount;
            bool hasTangents = srcTangents != null && srcTangents.Length == vCount;
            bool hasUv = srcUv != null && srcUv.Length == vCount;
            bool hasUv2 = srcUv2 != null && srcUv2.Length == vCount;
            bool hasUv3 = srcUv3 != null && srcUv3.Length == vCount;
            bool hasUv4 = srcUv4 != null && srcUv4.Length == vCount;
            bool hasColors = srcColors != null && srcColors.Length == vCount;

            var nookVerts = new Vector3[vCount];
            var outVerts = new List<Vector3>(vCount + 256);
            var outNormals = hasNormals ? new List<Vector3>(vCount + 256) : null;
            var outTangents = hasTangents ? new List<Vector4>(vCount + 256) : null;
            var outUv = hasUv ? new List<Vector2>(vCount + 256) : null;
            var outUv2 = hasUv2 ? new List<Vector2>(vCount + 256) : null;
            var outUv3 = hasUv3 ? new List<Vector2>(vCount + 256) : null;
            var outUv4 = hasUv4 ? new List<Vector2>(vCount + 256) : null;
            var outColors = hasColors ? new List<Color32>(vCount + 256) : null;

            for (int i = 0; i < vCount; i++)
            {
                Vector3 lv = srcVerts[i];
                nookVerts[i] = WorldToSanctumNookLocal(tf.TransformPoint(lv));
                outVerts.Add(lv);
                if (hasNormals) outNormals.Add(srcNormals[i]);
                if (hasTangents) outTangents.Add(srcTangents[i]);
                if (hasUv) outUv.Add(srcUv[i]);
                if (hasUv2) outUv2.Add(srcUv2[i]);
                if (hasUv3) outUv3.Add(srcUv3[i]);
                if (hasUv4) outUv4.Add(srcUv4[i]);
                if (hasColors) outColors.Add(srcColors[i]);
            }

            Vector3 bMin = SanctumWallCutLocalMin;
            Vector3 bMax = SanctumWallCutLocalMax;
            const float invSqrt2 = 0.70710678f;
            // Inside half-space condition for each plane: Dot(planeNormals[p], nookPos) - planeOffsets[p] >= 0
            // Planes 6 & 7 enforce: (+lx + (ly - springY)) * invSqrt2 <= chamferDist  <=>  Dot((-invSqrt2, -invSqrt2, 0), p) >= -(chamferDist + springY * invSqrt2)
            float chamferOffset = -(SanctumArchChamferDist + SanctumArchSpringY * invSqrt2);
            Vector3[] planeNormals =
            {
                new Vector3( 1f, 0f, 0f),
                new Vector3(-1f, 0f, 0f),
                new Vector3( 0f, 1f, 0f),
                new Vector3( 0f,-1f, 0f),
                new Vector3( 0f, 0f, 1f),
                new Vector3( 0f, 0f,-1f),
                new Vector3(-invSqrt2, -invSqrt2, 0f),
                new Vector3( invSqrt2, -invSqrt2, 0f)
            };
            float[] planeOffsets =
            {
                 bMin.x,
                -bMax.x,
                 bMin.y,
                -bMax.y,
                 bMin.z,
                -bMax.z,
                chamferOffset,
                chamferOffset
            };

            int subCount = src.subMeshCount;
            bool anyModified = false;
            var newSubTris = new int[subCount][];

            var curInside = new List<ClipVert>(16);
            var nextInside = new List<ClipVert>(16);
            var outsidePieces = new List<ClipVert>[8];
            for (int p = 0; p < 8; p++) outsidePieces[p] = new List<ClipVert>(12);

            for (int s = 0; s < subCount; s++)
            {
                var tris = src.GetTriangles(s);
                if (tris == null || tris.Length < 3)
                {
                    newSubTris[s] = tris ?? Array.Empty<int>();
                    continue;
                }

                var kept = new List<int>(tris.Length);
                for (int i = 0; i < tris.Length; i += 3)
                {
                    int i0 = tris[i], i1 = tris[i + 1], i2 = tris[i + 2];
                    Vector3 n0 = nookVerts[i0];
                    Vector3 n1 = nookVerts[i1];
                    Vector3 n2 = nookVerts[i2];

                    float txMin = Mathf.Min(n0.x, Mathf.Min(n1.x, n2.x));
                    float txMax = Mathf.Max(n0.x, Mathf.Max(n1.x, n2.x));
                    if (txMax <= bMin.x || txMin >= bMax.x) { kept.Add(i0); kept.Add(i1); kept.Add(i2); continue; }
                    float tyMin = Mathf.Min(n0.y, Mathf.Min(n1.y, n2.y));
                    float tyMax = Mathf.Max(n0.y, Mathf.Max(n1.y, n2.y));
                    if (tyMax <= bMin.y || tyMin >= bMax.y) { kept.Add(i0); kept.Add(i1); kept.Add(i2); continue; }
                    float tzMin = Mathf.Min(n0.z, Mathf.Min(n1.z, n2.z));
                    float tzMax = Mathf.Max(n0.z, Mathf.Max(n1.z, n2.z));
                    if (tzMax <= bMin.z || tzMin >= bMax.z) { kept.Add(i0); kept.Add(i1); kept.Add(i2); continue; }

                    curInside.Clear();
                    curInside.Add(new ClipVert
                    {
                        LocalPos = srcVerts[i0], WorldPos = n0,
                        Normal = hasNormals ? srcNormals[i0] : Vector3.up,
                        Tangent = hasTangents ? srcTangents[i0] : Vector4.zero,
                        Uv = hasUv ? srcUv[i0] : Vector2.zero,
                        Uv2 = hasUv2 ? srcUv2[i0] : Vector2.zero,
                        Uv3 = hasUv3 ? srcUv3[i0] : Vector2.zero,
                        Uv4 = hasUv4 ? srcUv4[i0] : Vector2.zero,
                        Color = hasColors ? srcColors[i0] : new Color32(255, 255, 255, 255)
                    });
                    curInside.Add(new ClipVert
                    {
                        LocalPos = srcVerts[i1], WorldPos = n1,
                        Normal = hasNormals ? srcNormals[i1] : Vector3.up,
                        Tangent = hasTangents ? srcTangents[i1] : Vector4.zero,
                        Uv = hasUv ? srcUv[i1] : Vector2.zero,
                        Uv2 = hasUv2 ? srcUv2[i1] : Vector2.zero,
                        Uv3 = hasUv3 ? srcUv3[i1] : Vector2.zero,
                        Uv4 = hasUv4 ? srcUv4[i1] : Vector2.zero,
                        Color = hasColors ? srcColors[i1] : new Color32(255, 255, 255, 255)
                    });
                    curInside.Add(new ClipVert
                    {
                        LocalPos = srcVerts[i2], WorldPos = n2,
                        Normal = hasNormals ? srcNormals[i2] : Vector3.up,
                        Tangent = hasTangents ? srcTangents[i2] : Vector4.zero,
                        Uv = hasUv ? srcUv[i2] : Vector2.zero,
                        Uv2 = hasUv2 ? srcUv2[i2] : Vector2.zero,
                        Uv3 = hasUv3 ? srcUv3[i2] : Vector2.zero,
                        Uv4 = hasUv4 ? srcUv4[i2] : Vector2.zero,
                        Color = hasColors ? srcColors[i2] : new Color32(255, 255, 255, 255)
                    });

                    for (int p = 0; p < 8; p++)
                    {
                        outsidePieces[p].Clear();
                        if (curInside.Count < 3) continue;
                        SplitPolyByPlane(curInside, planeNormals[p], planeOffsets[p], nextInside, outsidePieces[p]);
                        var tmp = curInside;
                        curInside = nextInside;
                        nextInside = tmp;
                    }

                    if (curInside.Count < 3 || ComputePolyArea(curInside) < 1e-7f)
                    {
                        kept.Add(i0); kept.Add(i1); kept.Add(i2);
                        continue;
                    }

                    anyModified = true;

                    for (int p = 0; p < 8; p++)
                    {
                        var piece = outsidePieces[p];
                        int pc = piece.Count;
                        if (pc < 3 || ComputePolyArea(piece) < 1e-7f) continue;

                        int baseIdx = outVerts.Count;
                        for (int k = 0; k < pc; k++)
                        {
                            var cv = piece[k];
                            outVerts.Add(cv.LocalPos);
                            if (hasNormals) outNormals.Add(cv.Normal);
                            if (hasTangents) outTangents.Add(cv.Tangent);
                            if (hasUv) outUv.Add(cv.Uv);
                            if (hasUv2) outUv2.Add(cv.Uv2);
                            if (hasUv3) outUv3.Add(cv.Uv3);
                            if (hasUv4) outUv4.Add(cv.Uv4);
                            if (hasColors) outColors.Add(cv.Color);
                        }
                        for (int k = 1; k < pc - 1; k++)
                        {
                            kept.Add(baseIdx);
                            kept.Add(baseIdx + k);
                            kept.Add(baseIdx + k + 1);
                        }
                    }
                }
                newSubTris[s] = kept.ToArray();
            }

            if (!anyModified) return;

            var cloned = new Mesh
            {
                name = src.name + "_CotR_ArchClipped",
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            if (outVerts.Count > 65535) cloned.indexFormat = IndexFormat.UInt32;
            cloned.vertices = outVerts.ToArray();
            if (hasNormals) cloned.normals = outNormals.ToArray();
            if (hasTangents) cloned.tangents = outTangents.ToArray();
            if (hasUv) cloned.uv = outUv.ToArray();
            if (hasUv2) cloned.uv2 = outUv2.ToArray();
            if (hasUv3) cloned.uv3 = outUv3.ToArray();
            if (hasUv4) cloned.uv4 = outUv4.ToArray();
            if (hasColors) cloned.colors32 = outColors.ToArray();
            cloned.subMeshCount = subCount;
            for (int s = 0; s < subCount; s++)
                cloned.SetTriangles(newSubTris[s], s);
            cloned.RecalculateBounds();

            list.Add(new CutMeshRecord
            {
                Filter = mf,
                Collider = null,
                OriginalMesh = src,
                CutMesh = cloned
            });
        }

        private static void ApplyCutState(List<CutMeshRecord> list, bool cutActive)
        {
            for (int i = 0; i < list.Count; i++)
            {
                var rec = list[i];
                Mesh target = cutActive ? rec.CutMesh : rec.OriginalMesh;
                if (target == null) continue;
                if (rec.Filter != null) rec.Filter.sharedMesh = target;
                if (rec.Collider != null) rec.Collider.sharedMesh = target;
            }
        }

        private static void RestoreCutMeshes(List<CutMeshRecord> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                var rec = list[i];
                if (rec.OriginalMesh != null)
                {
                    if (rec.Filter != null) rec.Filter.sharedMesh = rec.OriginalMesh;
                    if (rec.Collider != null) rec.Collider.sharedMesh = rec.OriginalMesh;
                }
                if (rec.CutMesh != null)
                    Object.Destroy(rec.CutMesh);
            }
        }

        // =====================================================================
        // Cinematic Minecart Ride State Machine
        // =====================================================================

        private void StartRideFromRig(NookRig departRig)
        {
            if (departRig == null || _ridePhase != RidePhase.Idle) return;

            bool fromEntrance = (departRig == _entranceRig);
            if (fromEntrance)
            {
                bool expressB2 = ExpansionSaveState.Current.OrindianRailExpressUnlocked
                              && ExpansionSaveState.Current.OrindianCastleUnlocked;
                _rideDest = expressB2 ? RideDestination.OrindianStationB2 : RideDestination.SanctumTunnel;
            }
            else
            {
                _rideDest = RideDestination.EntranceHall;
            }

            _departRig = departRig;
            _arriveRig = _rideDest == RideDestination.EntranceHall ? _entranceRig
                       : _rideDest == RideDestination.SanctumTunnel ? _sanctumRig
                       : null;

            FreezePlayerForRide();
            SetupCameraLookAt(departRig.CartWorldCenter + Vector3.down * 0.12f);

            // Play metallic latch + vanilla iron gate swing creak spatialized at the minecart door
            ExpansionAudioService.PlayLayeredCue3D(
                MinecartDoorSwingCueName,
                MinecartDoorSwingLayers,
                departRig.CartWorldCenter,
                maxDist: 14f,
                bus: MixerBus.Gameplay);

            _phaseElapsed = 0f;
            _warpDispatched = false;
            _closingArrivalDoor = false;
            _ridePhase = RidePhase.DoorSwingOpen;
            ExpansionCore.DebugInfo($"[OrindaMinecartNook] Starting minecart ride: {(fromEntrance ? "Entrance Hall" : "Sanctum Tunnel")} -> {_rideDest}.");
        }

        private void StartDirectFadeRide(RideDestination dest)
        {
            if (_ridePhase != RidePhase.Idle) return;
            _departRig = null;
            _rideDest = dest;
            _arriveRig = dest == RideDestination.EntranceHall ? _entranceRig : _sanctumRig;

            FreezePlayerForRide();
            _hasLookTarget = false;
            _phaseElapsed = 0f;
            _warpDispatched = false;
            _closingArrivalDoor = false;
            _ridePhase = RidePhase.FadeToBlack;
            StartRollingAudio();
        }

        private void TickRideSequence()
        {
            // Keep player frozen and cursor hidden during the ride
            if (_frozenFpc != null && _frozenFpc.enabled)
            {
                _frozenFpc.m_MoveDir = Vector3.zero;
                _frozenFpc.enabled = false;
            }
            NativeBlueprintUi.SetGlobalCursorIndex(0);
            if (Cursor.lockState != CursorLockMode.Locked) Cursor.lockState = CursorLockMode.Locked;
            if (Cursor.visible) Cursor.visible = false;

            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            _phaseElapsed += dt;

            switch (_ridePhase)
            {
                case RidePhase.DoorSwingOpen:
                {
                    float u = Mathf.Clamp01(_phaseElapsed / DoorSwingDuration);
                    float eased = 1f - (1f - u) * (1f - u) * (1f - u);
                    if (_departRig != null && _departRig.DoorPivot != null)
                        _departRig.DoorPivot.localRotation = Quaternion.Euler(0f, Mathf.Lerp(0f, DoorOpenAngleDeg, eased), 0f);

                    if (_hasLookTarget)
                    {
                        float lu = u * u * (3f - 2f * u);
                        if (_lookPlayerTf != null) _lookPlayerTf.rotation = Quaternion.Slerp(_lookStartPlayerRot, _lookTargetPlayerRot, lu);
                        if (_lookCamTf != null) _lookCamTf.localRotation = Quaternion.Slerp(_lookStartCamLocalRot, _lookTargetCamLocalRot, lu);
                    }

                    if (u >= 1f)
                    {
                        _phaseElapsed = 0f;
                        _ridePhase = RidePhase.FadeToBlack;
                        StartRollingAudio();
                    }
                    break;
                }

                case RidePhase.FadeToBlack:
                {
                    float a = Mathf.Clamp01(_phaseElapsed / FadeOutDuration);
                    NativeBlueprintUi.SetScreenCurtain(a * a * (3f - 2f * a));
                    if (a >= 1f)
                    {
                        NativeBlueprintUi.SetScreenCurtain(1f);
                        _phaseElapsed = 0f;
                        _ridePhase = RidePhase.RollingInDark;
                        DispatchDestinationWarp();
                    }
                    break;
                }

                case RidePhase.RollingInDark:
                {
                    NativeBlueprintUi.SetScreenCurtain(1f);

                    // Wait for BOTH the atmospheric rolling-on-tracks beat AND any deferred Addressables streaming
                    bool warpDone = !OrindaMinecartPass.IsWarpPending;
                    if ((_phaseElapsed >= RollingMinDuration && warpDone) || _phaseElapsed >= 5.5f)
                    {
                        // Reset departed cart door back to closed; open arrival cart door slightly so it swings shut behind player!
                        if (_departRig != null && _departRig.DoorPivot != null)
                            _departRig.DoorPivot.localRotation = Quaternion.identity;

                        // Refresh arrival rig ref in case Sanctum Tunnel nook was just activated/built during warp
                        if (_rideDest == RideDestination.SanctumTunnel)
                        {
                            if (!_sanctumBuilt) TryBuildSanctumTunnelNook();
                            _arriveRig = _sanctumRig;
                        }
                        else if (_rideDest == RideDestination.EntranceHall)
                        {
                            if (!_entranceBuilt) TryBuildEntranceHallNook();
                            _playerInsideManorForNook = true;
                            _arriveRig = _entranceRig;
                        }

                        SyncNookStates(IsTrainPassUnlocked());

                        if (_arriveRig != null && _arriveRig.DoorPivot != null)
                        {
                            _arriveRig.DoorPivot.localRotation = Quaternion.Euler(0f, DoorOpenAngleDeg * 0.88f, 0f);
                            _closingArrivalDoor = true;
                            _arrivalDoorCloseT = 0f;
                        }

                        _phaseElapsed = 0f;
                        _ridePhase = RidePhase.FadeIn;
                    }
                    break;
                }

                case RidePhase.FadeIn:
                {
                    float u = Mathf.Clamp01(_phaseElapsed / FadeInDuration);
                    float a = 1f - (u * u * (3f - 2f * u));
                    NativeBlueprintUi.SetScreenCurtain(a);
                    if (u >= 1f)
                    {
                        NativeBlueprintUi.SetScreenCurtain(0f);
                        ReleasePlayerAfterRide();
                        _ridePhase = RidePhase.Idle;
                    }
                    break;
                }
            }
        }

        private void DispatchDestinationWarp()
        {
            if (_warpDispatched) return;
            _warpDispatched = true;

            try
            {
                if (_rideDest == RideDestination.OrindianStationB2)
                {
                    CustomZoneTransitionController.SuppressNextStepDeduction();
                    OrindianCastleGrid.EnterB2ImmediatelyUnderBlackCurtain(EntranceExitAnchor);
                }
                else if (_rideDest == RideDestination.SanctumTunnel)
                {
                    OrindaMinecartPass.ExecuteWarpToSanctumTunnelNook(SanctumExitAnchor, SanctumExitYaw);
                }
                else
                {
                    OrindaMinecartPass.ExecuteWarpToEntranceHallNook(EntranceExitAnchor, EntranceExitYaw);
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[OrindaMinecartNook] Destination warp failed: {ex}");
            }
        }

        private void FreezePlayerForRide()
        {
            var player = ExpansionSceneCache.GetPlayerObject();
            if (player != null)
            {
                _frozenFpc = player.GetComponent<FirstPersonController>();
                _frozenFpcWasEnabled = _frozenFpc != null && _frozenFpc.enabled;
                if (_frozenFpc != null)
                {
                    _frozenFpc.m_MoveDir = Vector3.zero;
                    _frozenFpc.enabled = false;
                }
            }
            NativeBlueprintUi.SetGlobalCursorIndex(0);
        }

        private void ReleasePlayerAfterRide()
        {
            var player = ExpansionSceneCache.GetPlayerObject();
            var fpc = _frozenFpc != null ? _frozenFpc : (player != null ? player.GetComponent<FirstPersonController>() : null);
            if (player != null && fpc != null)
            {
                if (_rideDest == RideDestination.SanctumTunnel || _rideDest == RideDestination.EntranceHall)
                {
                    float arrivalYaw = _rideDest == RideDestination.SanctumTunnel ? SanctumExitYaw : EntranceExitYaw;
                    player.transform.rotation = Quaternion.Euler(0f, arrivalYaw, 0f);
                    var cam = Camera.main;
                    if (cam != null)
                    {
                        cam.transform.localRotation = Quaternion.identity;
                        if (fpc.m_MouseLook != null)
                            fpc.m_MouseLook.Init(player.transform, cam.transform);
                    }
                }
                fpc.m_MoveDir = Vector3.zero;
                if (_frozenFpcWasEnabled || _rideDest != RideDestination.OrindianStationB2)
                    fpc.enabled = true;
            }
            _frozenFpc = null;
            _frozenFpcWasEnabled = false;
            _hasLookTarget = false;
            NativeBlueprintUi.SetGlobalCursorIndex(2);
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }

        private void CancelActiveRide()
        {
            ExpansionAudioService.StopLayeredCue(MinecartRollingCueName);
            if (_ridePhase != RidePhase.Idle)
            {
                NativeBlueprintUi.SetScreenCurtain(0f);
                ReleasePlayerAfterRide();
            }
            _ridePhase = RidePhase.Idle;
            _departRig = null;
            _arriveRig = null;
            _warpDispatched = false;
        }

        private void SetupCameraLookAt(Vector3 targetWorldPos)
        {
            _hasLookTarget = false;
            var player = ExpansionSceneCache.GetPlayerTransform();
            var cam = Camera.main;
            if (player == null || cam == null) return;

            Vector3 toTarget = targetWorldPos - cam.transform.position;
            if (toTarget.sqrMagnitude < 0.05f) return;

            Vector3 flat = new Vector3(toTarget.x, 0f, toTarget.z);
            if (flat.sqrMagnitude < 0.01f) return;

            _lookPlayerTf = player;
            _lookCamTf = cam.transform;
            _lookStartPlayerRot = player.rotation;
            _lookTargetPlayerRot = Quaternion.LookRotation(flat.normalized, Vector3.up);
            _lookStartCamLocalRot = cam.transform.localRotation;

            float horiz = flat.magnitude;
            float pitchDeg = -Mathf.Atan2(toTarget.y, horiz) * Mathf.Rad2Deg;
            pitchDeg = Mathf.Clamp(pitchDeg, -35f, 35f);
            _lookTargetCamLocalRot = Quaternion.Euler(pitchDeg, 0f, 0f);
            _hasLookTarget = true;
        }

        // =====================================================================
        // Audio: Rolling Minecart on Iron Tracks (Pure Base-Game Sample Layers)
        // =====================================================================

        private void StartRollingAudio()
        {
            ExpansionAudioService.PlayLayeredCue(MinecartRollingCueName, MinecartRideLayers, MixerBus.BackgroundFx);
        }

#if DEBUG
        public static void DebugPreviewRollingAudio()
        {
            ExpansionAudioService.PlayLayeredCue(MinecartRollingCueName, MinecartRideLayers, MixerBus.BackgroundFx);
        }
#endif

        // =====================================================================
        // Embedded OBJ & Bequest Material / Outline Helpers
        // =====================================================================

        private static void EnsureSharedTemplates()
        {
            if (_masterBequestMat != null && _outlineMat != null && _unlitColorMat != null) return;
            if (_masterBequestMat == null) _masterBequestMat = BequestMaterialLibrary.GetBequestMaster();
            if (_outlineMat == null) _outlineMat = BequestMaterialLibrary.GetOutlineMaterial();
            if (_unlitColorMat == null)
            {
                var sh = Shader.Find("Unlit/Color") ?? Shader.Find("Sprites/Default");
                if (sh != null)
                {
                    _unlitColorMat = new Material(sh) { name = "CotR_NookUnlitTemplate", hideFlags = HideFlags.DontUnloadUnusedAsset };
                }
            }
        }

        private static GameObject SpawnObjProp(
            string name,
            string objResource,
            Texture2D tex,
            Transform parent,
            Vector3 localPos,
            Quaternion localRot,
            float hullThickness,
            out Material lanternGlassMat)
        {
            lanternGlassMat = null;
            var cached = LoadEmbeddedObj(objResource, hullThickness);
            if (cached == null || cached.MainMesh == null) return null;

            int lightLayer = LayerMask.NameToLayer("Light Layer 1");
            if (lightLayer < 0) lightLayer = 0;
            int noLightLayer = LayerMask.NameToLayer("NO LIGHT");
            if (noLightLayer < 0) noLightLayer = lightLayer;

            var go = new GameObject(name);
            go.layer = lightLayer;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = localRot;

            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = cached.MainMesh;
            var mr = go.AddComponent<MeshRenderer>();

            int gCount = cached.Groups.Count;
            var mats = new Material[gCount];
            for (int i = 0; i < gCount; i++)
            {
                string g = cached.Groups[i];
                if (g.IndexOf("void", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    var vm = CreateUnlitMat("CotR_VoidBlack", new Color(0.01f, 0.012f, 0.016f, 1f));
                    mats[i] = vm;
                }
                else if (g.IndexOf("lantern_glass", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         g.IndexOf("headlamp", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    var gm = CreateUnlitMat("CotR_LanternGlow_" + g, new Color(0.92f, 0.66f, 0.28f, 1f));
                    if (g.IndexOf("lantern_glass", StringComparison.OrdinalIgnoreCase) >= 0)
                        lanternGlassMat = gm;
                    mats[i] = gm;
                }
                else
                {
                    mats[i] = CreateBequestMat("CotR_NookMat_" + g, tex, g);
                }
            }
            mr.sharedMaterials = mats;

            if (cached.HullMesh != null && _outlineMat != null)
            {
                var outGo = new GameObject(name + "_OUT");
                outGo.layer = noLightLayer;
                outGo.transform.SetParent(go.transform, false);
                var omf = outGo.AddComponent<MeshFilter>();
                omf.sharedMesh = cached.HullMesh;
                var omr = outGo.AddComponent<MeshRenderer>();
                omr.sharedMaterial = _outlineMat;
                omr.shadowCastingMode = ShadowCastingMode.Off;
                omr.receiveShadows = false;
            }

            return go;
        }

        private static Material CreateUnlitMat(string name, Color color)
        {
            string key = $"U|{name}|{color.r:F3}|{color.g:F3}|{color.b:F3}|{color.a:F3}";
            if (_nookMatCache.TryGetValue(key, out var cached) && cached != null)
                return cached;

            var sh = Shader.Find("Unlit/Color") ?? Shader.Find("Sprites/Default");
            var m = _unlitColorMat != null ? new Material(_unlitColorMat) : new Material(sh);
            m.name = name;
            m.hideFlags = HideFlags.DontUnloadUnusedAsset;
            if (m.HasProperty("_Color")) m.SetColor("_Color", color);
            _nookMatCache[key] = m;
            return m;
        }

        private static Material CreateBequestMat(string name, Texture2D tex, string groupName)
        {
            int texId = tex != null ? tex.GetInstanceID() : 0;
            string key = $"B|{name}|{groupName}|{texId}";
            if (_nookMatCache.TryGetValue(key, out var cached) && cached != null)
                return cached;

            Material m;
            if (_masterBequestMat != null)
            {
                m = new Material(_masterBequestMat);
            }
            else
            {
                m = new Material(Shader.Find("Standard"));
            }
            m.name = name;
            m.hideFlags = HideFlags.DontUnloadUnusedAsset;

            if (tex != null)
            {
                if (m.HasProperty("_ColorTex")) m.SetTexture("_ColorTex", tex);
                else if (m.HasProperty("_MainTex")) m.SetTexture("_MainTex", tex);
            }
            if (m.HasProperty("_Color")) m.SetColor("_Color", Color.white);

            // Calibrate Bequest specular & dirt/hatching per material class (per material class)
            bool isBrass = groupName.IndexOf("brass", StringComparison.OrdinalIgnoreCase) >= 0;
            bool isIron = groupName.IndexOf("iron", StringComparison.OrdinalIgnoreCase) >= 0
                       || groupName.IndexOf("steel", StringComparison.OrdinalIgnoreCase) >= 0
                       || groupName.IndexOf("bulkhead", StringComparison.OrdinalIgnoreCase) >= 0;
            float spec = isBrass ? 0.045f : (isIron ? 0.018f : 0.005f);
            if (m.HasProperty("_SpecularOpacity")) m.SetFloat("_SpecularOpacity", spec);
            if (m.HasProperty("_OpacityDirt")) m.SetFloat("_OpacityDirt", isIron ? 0.16f : 0.14f);
            if (m.HasProperty("_OpacityHashes")) m.SetFloat("_OpacityHashes", 0.15f);
            _nookMatCache[key] = m;
            return m;
        }

        private static Texture2D LoadPropTexture(string resName) =>
            EmbeddedAssetLoader.LoadTexture(Assembly.GetExecutingAssembly(), resName, mipChain: true, filterMode: FilterMode.Bilinear, wrapMode: TextureWrapMode.Clamp, anisoLevel: 4);

        private static UploadedMeshData LoadEmbeddedObj(string resourceName, float hullThickness)
        {
            string key = $"{resourceName}|{hullThickness:F4}";
            if (_meshCache.TryGetValue(key, out var existing)) return existing;

            try
            {
                byte[] rawBytes = EmbeddedAssetLoader.ReadBytes(Assembly.GetExecutingAssembly(), resourceName);
                if (rawBytes == null || rawBytes.Length == 0)
                {
                    ExpansionCore.Log.Warning($"[OrindaMinecartNook] Missing embedded OBJ resource: {resourceName}");
                    return null;
                }

                var raw = MeshAssetService.ParseObjPureBcl(rawBytes, new ObjParseOptions
                {
                    Name = resourceName,
                    Axis = ObjAxisConvention.NegateX,
                    DefaultMaterial = "default",
                    UseFileUvs = true,
                    PlanarUvScale = 1f,
                    PlanarUvOffset = 0.5f,
                    HullThickness = hullThickness > 0.0001f ? hullThickness : 0f,
                    HullQuantScale = 2000f,
                    SkipOutlineGroup = g =>
                        g.IndexOf("void", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        g.IndexOf("glass", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        g.IndexOf("headlamp", StringComparison.OrdinalIgnoreCase) >= 0,
                    SkipEmptyGroups = false
                });
                var data = MeshAssetService.UploadToUnity(resourceName, raw);
                if (data == null || data.MainMesh == null) return null;

                var vArr = data.MainMesh.vertices;
                var nArr = data.MainMesh.normals;
                var vertMats = new string[vArr.Length];
                for (int s = 0; s < raw.SubTris.Length; s++)
                {
                    string g = raw.Groups[s];
                    var tris = raw.SubTris[s];
                    for (int t = 0; t < tris.Length; t++) vertMats[tris[t]] = g;
                }
                data.MainMesh.uv2 = ComputeBoxUv2(vArr, nArr, vertMats, data.MainMesh.bounds);

                _meshCache[key] = data;
                return data;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[OrindaMinecartNook] Failed loading '{resourceName}': {ex.Message}");
                return null;
            }
        }

        private static Vector2[] ComputeBoxUv2(Vector3[] verts, Vector3[] normals, string[] vertMats, Bounds bounds)
        {
            Rect plainUv2 = Rect.MinMaxRect(0.35f, 0.27f, 0.48f, 0.48f);
            Rect woodUv2 = Rect.MinMaxRect(0.52f, 0.27f, 0.73f, 0.48f);
            Rect roughUv2 = Rect.MinMaxRect(0.77f, 0.27f, 0.98f, 0.48f);

            float span = Mathf.Max(0.25f, Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z)));
            Vector3 center = bounds.center;
            var uv2 = new Vector2[verts.Length];

            for (int i = 0; i < verts.Length; i++)
            {
                string mat = vertMats[i] ?? "default";
                Rect r = plainUv2;
                if (mat.IndexOf("stone", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    mat.IndexOf("iron", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    mat.IndexOf("steel", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    mat.IndexOf("bulkhead", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    mat.IndexOf("brass", StringComparison.OrdinalIgnoreCase) >= 0)
                    r = roughUv2;
                else if (mat.IndexOf("wood", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         mat.IndexOf("timber", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         mat.IndexOf("tie", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         mat.IndexOf("leather", StringComparison.OrdinalIgnoreCase) >= 0)
                    r = woodUv2;

                Vector3 rel = (verts[i] - center) / span;
                Vector3 n = normals[i];
                float ax = Mathf.Abs(n.x), ay = Mathf.Abs(n.y), az = Mathf.Abs(n.z);
                Vector2 box = ay >= ax && ay >= az ? new Vector2(rel.x, rel.z)
                            : ax >= az ? new Vector2(rel.z, rel.y)
                            : new Vector2(rel.x, rel.y);

                float hw = r.width * 0.36f, hh = r.height * 0.36f;
                uv2[i] = new Vector2(
                    Mathf.Clamp(r.center.x + box.x * hw * 1.4f, r.xMin + 0.012f, r.xMax - 0.012f),
                    Mathf.Clamp(r.center.y + box.y * hh * 1.4f, r.yMin + 0.012f, r.yMax - 0.012f));
            }
            return uv2;
        }

        private static void AddBoxColliderChild(Transform parent, string name, Vector3 localPos, Vector3 size)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            var bc = go.AddComponent<BoxCollider>();
            bc.size = size;
        }
    }
}
