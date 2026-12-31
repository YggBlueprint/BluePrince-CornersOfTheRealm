using System;
using System.Collections.Generic;
using BluePrinceExpansion.Powers;
using BluePrinceRooms;
using HarmonyLib;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using Il2CppPathologicalGames;
using Il2CppTMPro;
using UnityEngine;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.Rooms
{
    /// <summary>
    /// Gameplay & atmospheric module for the custom Pink Dead-End room "Oasis" (Verra realm).
    /// - Registers "OASIS" as a Pink room in <see cref="SigilManager"/>.
    /// - Enriches every placed Oasis with animated shimmering mirage water, gentle caustic light pulse,
    ///   and rising aqua/rose-gold mirage shimmer motes above the octagonal pool.
    /// - Registers click effect "expansion.oasis_mirage_pool":
    ///     1. Locks the player and forcibly moves them forward over the basin rim toward the pool center
    ///        while tilting their gaze into the water.
    ///     2. Plays a layered procedural stereo water splash + submersion sound and smoothly fades to
    ///        pitch black as the player descends into the water.
    ///     3. Under pitch black:
    ///          - If 1 Oasis is in the estate: immediately auto-drafts a second Oasis (no player input)
    ///            onto a random unoccupied 5x9 estate slot with its single doorway guaranteed to face an
    ///            unoccupied in-bounds tile (never off an estate edge, never into an already-present room)
    ///            and equipped with a fully functional drafting door, updates THE GRID / Map Tile, and
    ///            warps the player to the new Oasis before fading in. If every remaining empty slot is
    ///            completely surrounded by already-drafted rooms/edges, falls back to an empty slot whose
    ///            doorway lines up with an open doorway on an adjacent drafted room (opening that adjacent
    ///            door cleanly without creating a drafting door into the existing room).
    ///          - If 2+ Oases are in the estate: maintains a persistent deterministic cycle across all
    ///            drafted Oases (e.g. 1 -> 2 -> 3 -> 1; drafting a 4th updates to 1 -> 2 -> 3 -> 4 -> 1)
    ///            and warps the player to the next Oasis in the cycle before fading in.
    /// </summary>
    public sealed partial class OasisLogic : IExpansionModule
    {
        public string Name => "OasisLogic";
        public int Priority => 70;

        private enum DivePhase
        {
            None = 0,
            ApproachingPool = 1,
            SubmergingAndFadeOut = 2,
            BlackHold = 3,
            EmergingFromPool = 4,
            SteppingDownStairs = 5
        }

        private sealed class OasisVisualRig
        {
            public Transform RoomTransform;
            public MeshRenderer PoolRenderer;
            public Material WaterMaterial;
            public bool UsingStylizedPoolShader;
            public GameObject WaterFxRoot;
            public AnimatedRippleRing[] RippleRings;
            public AnimatedFoamCollar[] FoamCollars;
            public Light PoolGlowLight;
            public float BaseLightIntensity;
            public ParticleSystem MistParticles;
            public float PhaseOffset;
        }

        private static OasisLogic _instance;

        // Oasis geometry constants (verified against make_oasis_blender.py & ObjModelLoader.cs):
        // Local -Z is South doorway (-4.35 .. -4.92), pool center is (0, 0.355, +0.20), outer step r = 1.98m.
        private static readonly Vector3 PoolCenterLocal = new Vector3(0f, 0.355f, 0.20f);
        private static readonly Vector3 ArrivalPadLocal = new Vector3(0f, 0f, -2.62f);
        private static readonly Vector3 OuterRoomPos = new Vector3(-33.7815f, -1.328f, 10.1183f);

        private static readonly string[] DirectionKeys = { "NORTH", "EAST", "SOUTH", "WEST" };
        private static readonly int[] DirDCol = { 0, 1, 0, -1 }; // 0=N, 1=E, 2=S, 3=W
        private static readonly int[] DirDRank = { 1, 0, -1, 0 };
        private static readonly Vector3[] PhysLocalDirs =
        {
            new Vector3(0f, 0f, -1f), // 0: Corridor WallNorth (-Z)
            new Vector3(-1f, 0f, 0f), // 1: Corridor WallEast  (-X)
            new Vector3(0f, 0f,  1f), // 2: Corridor WallSouth (+Z)
            new Vector3( 1f, 0f, 0f), // 3: Corridor WallWest  (+X)
        };
#if DEBUG
        private static bool _debugForceFallbackOnly;
#endif

        // Dive animation timings
        private const float ApproachDuration = 0.72f;
        private const float SubmergeDuration = 0.96f;
        private const float BlackHoldMinDuration = 0.68f;
        private const float BlackHoldMaxDuration = 2.10f;
        private const float EmergeDuration = 0.74f;
        private const float StepOutDuration = 1.08f;
        private const float PoolStepArcMeters = 0.24f;
        private const float SubmergeDepthMeters = 0.82f;
        private const float EmergeSubmergeDepthMeters = 0.56f;
        private const float PoolWadeEdgeLocalZ = -0.45f;

        // Per-day state
        private readonly List<int> _oasisCycleIds = new List<int>(8);
        private readonly Dictionary<int, OasisVisualRig> _visualRigs = new Dictionary<int, OasisVisualRig>(8);
        private readonly List<int> _deadRigIds = new List<int>(4);
        private readonly Dictionary<int, Transform> _activeOasisMap = new Dictionary<int, Transform>(8);
        private readonly List<int> _newCycleIdsScratch = new List<int>(4);

        private int _lastCheckedRoomCount = -1;
        private int _lastCheckedPoolChildren = -1;
        private float _nextVisualScanAt;

        // Cached scene objects (invalidated on NewDay)
        private GameObject _theGridGo;
        private PlayMakerFSM _gridDataFsm;
        private PlayMakerFSM _planManagementFsm;
        private Transform _roomEnginesRoot;

        // Active dive cinematic state
        private DivePhase _phase = DivePhase.None;
        private float _phaseElapsed;
        private Transform _sourceOasis;
        private Transform _destOasis;
        private bool _destResolved;
        private bool _playedSubmergeSfx;
        private bool _playedEmergeSfx;
        private int _exitStepsPlayed;
        private bool _postDraftDoorVerified;

        private GameObject _lockedPlayer;
        private CharacterController _lockedCc;
        private FirstPersonController _lockedFpc;
        private Camera _lockedCam;

        private Vector3 _diveStartPos;
        private Quaternion _diveStartRot;
        private float _diveStartPitch;
        private Vector3 _divePoolCenterWorld;
        private Quaternion _diveTargetYawRot;

        private Vector3 _destPoolCenterWorld;
        private Vector3 _destWadeEdgeWorld;
        private Vector3 _destStandPos;
        private Quaternion _destFaceRot;

        // Procedural & vanilla water audio + shared particle assets (cached once with DontUnloadUnusedAsset)
        private static AudioSource _sfxSource;
        private static Texture2D _softMoteTex;
        private static Material _moteMat;

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
            SigilManager.RegisterPinkRoom("OASIS");
            RoomLogicApi.RegisterEffect("expansion.oasis_mirage_pool", OnOasisPoolClicked);
            ExpansionRegistry.DraftedRoomChanged += OnDraftedRoomChanged;
            ExpansionCore.DebugInfo("[OasisLogic] Registered Pink room 'OASIS' and effect 'expansion.oasis_mirage_pool'.");
        }

        public void OnNewDay(int dayNumber)
        {
            AbortDive(restoreControls: false);
            _oasisCycleIds.Clear();
            _visualRigs.Clear();
            _lastCheckedRoomCount = -1;
            _lastCheckedPoolChildren = -1;
            _nextVisualScanAt = Time.unscaledTime + 0.37f;
            _theGridGo = null;
            _gridDataFsm = null;
            _planManagementFsm = null;
            _roomEnginesRoot = null;
        }

        private void OnDraftedRoomChanged(string roomName)
        {
            // Force a fresh cycle & visual rig check whenever a new room is drafted/entered
            _lastCheckedRoomCount = -1;
            _lastCheckedPoolChildren = -1;
            if (GridManager.Instance != null)
            {
                SyncOasisCycleAndVisuals(force: true);
            }

            if (IsOasisRoomName(roomName))
            {
                World.ExpansionAudioService.PlayVanillaGroup("Blessings of the Ajeran", fadeIn: 6.0f, oncePerDay: true, targetVolume: 0.16f);
                World.ExpansionAudioService.StartParallelStem("Blessings of the Ajeran", "Blessings of the Ajeran A", true);
            }
        }

        public void OnUpdate()
        {
            var gm = GridManager.Instance;
            if (gm == null)
            {
                if (_phase != DivePhase.None)
                    AbortDive(restoreControls: false);
                return;
            }

            if (_phase != DivePhase.None)
            {
                try
                {
                    float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
                    TickDive(dt);
                }
                catch (Exception ex)
                {
                    ExpansionCore.Log.Error($"[OasisLogic] TickDive failed: {ex}");
                    AbortDive(restoreControls: true);
                }
            }

            // Light throttled discovery for newly drafted Oases (updates cycle order & attaches water shimmer/motes)
            float now = Time.unscaledTime;
            if (now >= _nextVisualScanAt)
            {
                _nextVisualScanAt = now + 0.43f;
                SyncOasisCycleAndVisuals(force: false);
            }

            // Animate shimmering water + gentle pool caustic glow on active Oasis instances (O(k) where k <= ~6)
            if (_visualRigs.Count > 0)
            {
                TickVisualRigs(now);
            }
        }


        // --------------------------------------------------------------------
        // Pool Click Entry Point
        // --------------------------------------------------------------------

        private void OnOasisPoolClicked(RoomContext ctx)
        {
            try
            {
                if (_phase != DivePhase.None) return;
                if (NativeBlueprintUi.HasActiveModal) return;

                var player = ExpansionSceneCache.GetPlayerObject();
                if (player == null)
                {
                    ExpansionCore.Log.Warning("[OasisLogic] Could not locate 'FPSController - Prince' for pool dive.");
                    return;
                }

                Vector3 playerPos = player.transform.position;
                Transform currentRoom = ctx?.Instance;
                if (currentRoom != null && Vector3.Distance(playerPos, currentRoom.position) > 8.0f)
                    currentRoom = null;

                if (currentRoom == null)
                {
                    // Resolve the active Oasis the player is actually standing inside (critical for Outer Room
                    // Oases where GridManager.LastRoom does not update, and after Manor <-> Outer Room warps).
                    SyncOasisCycleAndVisuals(force: true);
                    float bestDist = 8.0f;
                    foreach (var kv in _activeOasisMap)
                    {
                        var cand = kv.Value;
                        if (cand == null || !cand.gameObject.activeInHierarchy) continue;
                        float d = Vector3.Distance(playerPos, cand.position);
                        if (d < bestDist)
                        {
                            bestDist = d;
                            currentRoom = cand;
                        }
                    }
                }

                if (currentRoom == null)
                {
                    var gm = GridManager.Instance;
                    if (gm != null && gm.LastRoom != null && IsOasisRoomName(gm.LastRoom.name) &&
                        Vector3.Distance(playerPos, gm.LastRoom.transform.position) <= 8.0f)
                    {
                        currentRoom = gm.LastRoom.transform;
                    }
                }
                if (currentRoom == null) return;

                // If this is the Outer Room Oasis and Pink Drought has drained its basin, do not dive!
                if (IsDrainedOuterOasis(currentRoom))
                    return;

                StartPoolDive(currentRoom, player);
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[OasisLogic] OnOasisPoolClicked failed: {ex}");
                AbortDive(restoreControls: true);
            }
        }

        private void StartPoolDive(Transform currentOasis, GameObject player)
        {
            _sourceOasis = currentOasis;
            _destOasis = null;
            _destResolved = false;
            _playedSubmergeSfx = false;
            _playedEmergeSfx = false;
            _exitStepsPlayed = 0;
            _postDraftDoorVerified = false;

            _lockedPlayer = player;
            _lockedCc = player.GetComponent<CharacterController>();
            _lockedFpc = player.GetComponent<FirstPersonController>();
            _lockedCam = ExpansionSceneCache.GetPlayerCamera() ?? Camera.main;

            _diveStartPos = player.transform.position;
            _diveStartRot = player.transform.rotation;
            _diveStartPitch = _lockedCam != null ? NormalizeSignedAngle(_lockedCam.transform.localEulerAngles.x) : 0f;

            // Horizontal world center of the octagonal mirage pool
            Vector3 poolWorld = currentOasis.TransformPoint(PoolCenterLocal);
            _divePoolCenterWorld = new Vector3(poolWorld.x, _diveStartPos.y, poolWorld.z);

            Vector3 horizDir = _divePoolCenterWorld - _diveStartPos;
            horizDir.y = 0f;
            _diveTargetYawRot = horizDir.sqrMagnitude > 0.01f
                ? Quaternion.LookRotation(horizDir.normalized, Vector3.up)
                : _diveStartRot;

            // Lock player controls & hide cursor cleanly
            if (_lockedFpc != null)
            {
                _lockedFpc.m_MoveDir = Vector3.zero;
                _lockedFpc.enabled = false;
            }
            if (_lockedCc != null)
                _lockedCc.enabled = false;

            NativeBlueprintUi.SetScreenCurtain(0f);
            EnforcePlayerLock(_diveStartPos, _diveStartRot, _diveStartPitch);

            _phase = DivePhase.ApproachingPool;
            _phaseElapsed = 0f;

            ExpansionCore.DebugInfo($"[OasisLogic] Started Mirage Pool dive in '{currentOasis.name}'.");
        }

        // --------------------------------------------------------------------
        // Pool Dive State Machine
        // --------------------------------------------------------------------

        private void TickDive(float dt)
        {
            if (_lockedPlayer == null)
            {
                AbortDive(restoreControls: false);
                return;
            }

            _phaseElapsed += dt;

            switch (_phase)
            {
                case DivePhase.ApproachingPool:
                {
                    float u = Mathf.Clamp01(_phaseElapsed / ApproachDuration);
                    float smooth = u * u * (3f - 2f * u);

                    // Move horizontally into the pool center while stepping smoothly up over the basin steps
                    Vector3 horiz = Vector3.Lerp(_diveStartPos, _divePoolCenterWorld, smooth);
                    float stepArc = Mathf.Sin(u * Mathf.PI) * PoolStepArcMeters;
                    Vector3 pos = new Vector3(horiz.x, _diveStartPos.y + stepArc, horiz.z);

                    Quaternion rot = Quaternion.Slerp(_diveStartRot, _diveTargetYawRot, Mathf.Clamp01(u * 1.45f));
                    float pitch = Mathf.Lerp(_diveStartPitch, 26f, smooth);

                    EnforcePlayerLock(pos, rot, pitch);

                    if (_phaseElapsed >= ApproachDuration)
                    {
                        _phase = DivePhase.SubmergingAndFadeOut;
                        _phaseElapsed = 0f;
                        if (!_playedSubmergeSfx)
                        {
                            _playedSubmergeSfx = true;
                            SetDiveLowPass(22000f);
                            PlayVanillaWaterSfx("Water 1", 0.72f);
                            PlayVanillaWaterSfx("Water 3", 0.52f);
                            World.ExpansionAudioService.StartParallelStem("Blessings of the Ajeran", "Blessings of the Ajeran B", true);
                        }
                    }
                    break;
                }

                case DivePhase.SubmergingAndFadeOut:
                {
                    float u = Mathf.Clamp01(_phaseElapsed / SubmergeDuration);
                    // Gentle easing downward into the turquoise water
                    float sinkEase = u * u * (3f - 2f * u);
                    SetDiveLowPass(Mathf.Lerp(22000f, 420f, sinkEase));
                    float curY = _diveStartPos.y - SubmergeDepthMeters * sinkEase;
                    Vector3 pos = new Vector3(_divePoolCenterWorld.x, curY, _divePoolCenterWorld.z);
                    float pitch = Mathf.Lerp(26f, 44f, sinkEase);

                    EnforcePlayerLock(pos, _diveTargetYawRot, pitch);

                    // Fade smoothly to pitch black as the player sinks beneath the surface
                    float fadeU = Mathf.Clamp01((_phaseElapsed - 0.10f) / (SubmergeDuration - 0.14f));
                    float fade = fadeU * fadeU * (3f - 2f * fadeU);
                    NativeBlueprintUi.SetScreenCurtain(fade);

                    if (_phaseElapsed >= SubmergeDuration)
                    {
                        NativeBlueprintUi.SetScreenCurtain(1f);
                        _phase = DivePhase.BlackHold;
                        _phaseElapsed = 0f;
                    }
                    break;
                }

                case DivePhase.BlackHold:
                {
                    NativeBlueprintUi.SetScreenCurtain(1f);

                    if (!_destResolved)
                    {
                        _destResolved = true;
                        ResolveDestinationUnderBlackout();
                    }

                    // Keep player cleanly positioned submerged in the destination pool center under blackout
                    if (_destOasis != null)
                    {
                        Vector3 holdPos = new Vector3(_destPoolCenterWorld.x, _destStandPos.y - EmergeSubmergeDepthMeters, _destPoolCenterWorld.z);
                        EnforcePlayerLock(holdPos, _destFaceRot, 28f);
                    }

                    bool floorReady = IsDestinationFloorReady();
                    bool readyToReveal = (_phaseElapsed >= BlackHoldMinDuration && floorReady)
                                         || (_phaseElapsed >= BlackHoldMaxDuration);

                    if (readyToReveal)
                    {
                        if (!_postDraftDoorVerified && _destOasis != null)
                        {
                            _postDraftDoorVerified = true;
                            SyncHudToOasis(_destOasis);
                        }

                        _phase = DivePhase.EmergingFromPool;
                        _phaseElapsed = 0f;
                        _exitStepsPlayed = 0;
                        if (!_playedEmergeSfx)
                        {
                            _playedEmergeSfx = true;
                            PlayVanillaWaterSfx("Water 2", 0.62f);
                            PlayVanillaWaterSfx("Glassysoft 1", 0.36f);
                        }
                    }
                    break;
                }

                case DivePhase.EmergingFromPool:
                {
                    float u = Mathf.Clamp01(_phaseElapsed / EmergeDuration);

                    // Fade curtain out smoothly as the player breaches the water surface
                    float fadeU = Mathf.Clamp01(_phaseElapsed / (EmergeDuration * 0.86f));
                    float curtain = 1f - SmoothStep01(fadeU);
                    NativeBlueprintUi.SetScreenCurtain(curtain);
                    SetDiveLowPass(Mathf.Lerp(420f, 22000f, u));

                    // Wade forward gently from pool center toward the South rim while rising out of the water
                    float wadeU = u * u;
                    Vector3 horiz = Vector3.Lerp(_destPoolCenterWorld, _destWadeEdgeWorld, wadeU);
                    float riseEase = 1f - Mathf.Pow(Mathf.Max(0f, 1f - u), 2.0f);
                    float curY = Mathf.Lerp(_destStandPos.y - EmergeSubmergeDepthMeters, _destStandPos.y + 0.16f, riseEase);
                    float pitch = Mathf.Lerp(28f, 16f, SmoothStep01(u));

                    Vector3 pos = new Vector3(horiz.x, curY, horiz.z);
                    EnforcePlayerLock(pos, _destFaceRot, pitch);

                    if (_phaseElapsed >= EmergeDuration)
                    {
                        NativeBlueprintUi.SetScreenCurtain(0f);
                        SetDiveLowPass(22000f);
                        _phase = DivePhase.SteppingDownStairs;
                        _phaseElapsed = 0f;
                    }
                    break;
                }

                case DivePhase.SteppingDownStairs:
                {
                    float u = Mathf.Clamp01(_phaseElapsed / StepOutDuration);

                    // C1-continuous cubic Hermite progression (m0 = 0.90 matches wade exit speed, m1 = 0 stops smoothly)
                    float u2 = u * u;
                    float u3 = u2 * u;
                    float horizS = -1.10f * u3 + 1.20f * u2 + 0.90f * u;

                    Vector3 horiz = Vector3.Lerp(_destWadeEdgeWorld, _destStandPos, horizS);
                    float zLocal = Mathf.Lerp(PoolWadeEdgeLocalZ, ArrivalPadLocal.z, horizS);

                    // Follow the real Oasis coping rim (+0.38m) -> Tier 2 step (+0.26m) -> Tier 1 step (+0.12m) -> floor (0.00m)
                    float stairOffset = EvaluateExitStairOffset(zLocal, u);
                    Vector3 pos = new Vector3(horiz.x, _destStandPos.y + stairOffset, horiz.z);

                    // Glance slightly down while crossing the rim & descending the two stairs, then level gaze toward the doorway
                    float pitch;
                    if (u < 0.45f)
                    {
                        pitch = Mathf.Lerp(16f, 13f, SmoothStep01(u / 0.45f));
                    }
                    else
                    {
                        pitch = Mathf.Lerp(13f, 0f, SmoothStep01((u - 0.45f) / 0.55f));
                    }

                    EnforcePlayerLock(pos, _destFaceRot, pitch);

                    // Trigger crisp vanilla stone footsteps as the player lands on Tier 2, Tier 1, and the sandstone floor
                    if (_exitStepsPlayed < 1 && zLocal <= -1.26f)
                    {
                        _exitStepsPlayed = 1;
                        PlayVanillaWaterSfx("Stone 1", 0.36f);
                    }
                    else if (_exitStepsPlayed < 2 && zLocal <= -1.48f)
                    {
                        _exitStepsPlayed = 2;
                        PlayVanillaWaterSfx("Stone 2", 0.38f);
                    }
                    else if (_exitStepsPlayed < 3 && zLocal <= -1.72f)
                    {
                        _exitStepsPlayed = 3;
                        PlayVanillaWaterSfx("Stone 3", 0.36f);
                    }

                    if (_phaseElapsed >= StepOutDuration)
                    {
                        FinishDive();
                    }
                    break;
                }
            }
        }

        private void ResolveDestinationUnderBlackout()
        {
            int srcId = _sourceOasis != null ? _sourceOasis.GetInstanceID() : 0;

            // 1. Sync authoritative active Oasis list & persistent cycle order
            SyncOasisCycleAndVisuals(force: true);

            Transform targetOasis = null;

            if (_oasisCycleIds.Count <= 1)
            {
                // CASE 1: Only ONE Oasis currently in the estate -> auto-draft a 2nd Oasis onto a random valid empty slot!
                Transform spawned = TryAutoDraftSecondOasis();
                if (spawned != null)
                {
                    targetOasis = spawned;
                    // Immediately register the newly drafted Oasis next in the cycle (1 -> 2 -> 1)
                    int newId = spawned.GetInstanceID();
                    if (!_oasisCycleIds.Contains(newId))
                        _oasisCycleIds.Add(newId);
                    _activeOasisMap[newId] = spawned;
                    EnsureVisualRig(spawned);
                    ExpansionCore.DebugInfo($"[OasisLogic] Auto-drafted 2nd Oasis '{spawned.name}'; cycle count is now {_oasisCycleIds.Count}.");
                }
                else
                {
                    // Edge safeguard: estate is completely full with zero valid empty tile/door pairs
                    targetOasis = _sourceOasis;
                    ExpansionCore.Log.Warning("[OasisLogic] No valid empty estate slot available to auto-draft a second Oasis.");
                }
            }
            else
            {
                // CASE 2: Two or more Oases -> follow the persistent deterministic cycle (1 -> 2 -> ... -> N -> 1)
                int curIdx = srcId != 0 ? _oasisCycleIds.IndexOf(srcId) : -1;
                if (curIdx < 0 && _sourceOasis != null)
                {
                    // Fallback match by proximity if InstanceID wasn't matched
                    for (int i = 0; i < _oasisCycleIds.Count; i++)
                    {
                        if (_activeOasisMap.TryGetValue(_oasisCycleIds[i], out var t) && t != null &&
                            Vector3.Distance(t.position, _sourceOasis.position) < 2.0f)
                        {
                            curIdx = i;
                            break;
                        }
                    }
                }

                int nextIdx = curIdx >= 0 ? (curIdx + 1) % _oasisCycleIds.Count : 0;
                int nextId = _oasisCycleIds[nextIdx];
                _activeOasisMap.TryGetValue(nextId, out targetOasis);

                ExpansionCore.DebugInfo($"[OasisLogic] Cycling Oasis {curIdx + 1}/{_oasisCycleIds.Count} -> {nextIdx + 1}/{_oasisCycleIds.Count} ('{targetOasis?.name}').");
            }

            if (targetOasis == null)
                targetOasis = _sourceOasis;

            _destOasis = targetOasis;
            PrepareDestinationOasis(targetOasis);
        }

        private void PrepareDestinationOasis(Transform targetRoom)
        {
            if (targetRoom == null) return;

            // Ensure surface Manor GridManager & /TERRAIN are active (e.g. if arriving from Outer Room)
            BluePrinceFramework.Player.PlayerControlService.EnsureSurfaceWorldReady();

            // Synchronize vanilla exterior/interior culling, GridManager outdoor state, House Colliders,
            // and REEF SWAPPERS when crossing between Manor and Outer Room (CharacterController is disabled
            // during the dive so Unity does not fire OnTriggerExit/Enter on vanilla boundary triggers!).
            SyncWorldStateForOasisArrival(_sourceOasis, targetRoom);

            // Wake room visuals, colliders, and Addressables meshes
            if (!targetRoom.gameObject.activeSelf)
                targetRoom.gameObject.SetActive(true);

            var cullable = targetRoom.Find("_CULLABLE");
            if (cullable != null && !cullable.gameObject.activeSelf)
                cullable.gameObject.SetActive(true);

            var colliders = targetRoom.Find("_COLLIDERS");
            if (colliders != null && !colliders.gameObject.activeSelf)
                colliders.gameObject.SetActive(true);

            var roomComp = targetRoom.GetComponent<Room>();
            if (roomComp != null)
            {
                try
                {
                    AddressablesManager.Instance?.SetRoomMeshes(roomComp);
                    roomComp.TurnOn();
                }
                catch { /* non-fatal */ }
            }

            Physics.SyncTransforms();

            // Compute exact flat floor landing spot on the clear sandstone pad between pool and doorway,
            // plus pool center & wade-edge anchors so the player emerges from the water and walks down the pool's stairs.
            Vector3 padWorld = targetRoom.TransformPoint(ArrivalPadLocal);
            float floorY = ProbeFloorY(padWorld, targetRoom.position.y);
            float standOffset = ComputePlayerStandingOffset(_lockedCc);
            float standY = floorY + standOffset;
            _destStandPos = new Vector3(padWorld.x, standY, padWorld.z);

            Vector3 poolWorld = targetRoom.TransformPoint(new Vector3(PoolCenterLocal.x, 0f, PoolCenterLocal.z));
            _destPoolCenterWorld = new Vector3(poolWorld.x, standY, poolWorld.z);

            Vector3 wadeWorld = targetRoom.TransformPoint(new Vector3(PoolCenterLocal.x, 0f, PoolWadeEdgeLocalZ));
            _destWadeEdgeWorld = new Vector3(wadeWorld.x, standY, wadeWorld.z);

            // Face outward from the pool toward the Oasis doorway so the exit / draftable door is immediately framed!
            Vector3 towardDoor = -targetRoom.forward;
            towardDoor.y = 0f;
            _destFaceRot = towardDoor.sqrMagnitude > 0.001f
                ? Quaternion.LookRotation(towardDoor.normalized, Vector3.up)
                : targetRoom.rotation;

            // Pre-position player immediately so THE GRID tile triggers and GridManager room culling update under blackout
            if (_lockedPlayer != null)
            {
                _lockedPlayer.transform.position = _destStandPos;
                _lockedPlayer.transform.rotation = _destFaceRot;
                Physics.SyncTransforms();
            }
        }

        private void SyncWorldStateForOasisArrival(Transform sourceRoom, Transform targetRoom)
        {
            if (targetRoom == null) return;

            bool toOuter = IsOuterRoomOasis(targetRoom);
            bool fromOuter = sourceRoom != null && IsOuterRoomOasis(sourceRoom);

            try
            {
                var gm = GridManager.Instance;
                var cullGridGo = BluePrinceFramework.Scene.GameSceneCache.FindTopLevelSceneObject("CULL GRID - GROUNDS/UNDERGROUND");
                Transform cullGridTf = cullGridGo != null ? cullGridGo.transform : null;

                if (toOuter)
                {
                    // 1. Transition GridManager from indoor room state to canonical outdoor state so all
                    //    ExternalObjects sectors (WEST/SOUTH/DRIVE/EAST) and _onlyForOutside Addressables
                    //    CollisionTriggers arm and load full 3D geometry instead of staying culled!
                    if (gm != null)
                    {
                        if (gm.CurrentState != GridState.NORMAL)
                            gm.CurrentState = GridState.NORMAL;
                        var entranceRoom = gm.GetRoom(2, 0);
                        if (entranceRoom != null)
                        {
                            gm._lastRoomCoordinate = new Vector2Int(2, 0);
                            gm.LastRoom = entranceRoom;
                            gm._wasPlayerOutside = false;
                        }
                        try { gm.EnableAllExterior(true); } catch { }
                        try { CollisionTrigger.EnvironmentChangeAction?.Invoke(false); } catch { }
                    }

                    // 2. Fire native Tile Exit on vanilla House Collider triggers (bypassed because CC is disabled
                    //    during the dive) and swap REEF SWAPPERS from Inside -> Outside so full 3D grounds
                    //    replace distant tree/reef cutouts.
                    if (cullGridTf != null)
                    {
                        SendTriggerTransitionIfNeeded(cullGridTf, "Terain Trigger Colliders/House Collider", expectedState: "Out", sendEvent: "Tile Exit");
                        SendTriggerTransitionIfNeeded(cullGridTf, "Terain Trigger Colliders/House Collider except for Entrance Hall", expectedState: "Out", sendEvent: "Tile Exit");
                        SendTriggerTransitionIfNeeded(cullGridTf, "Terain Trigger Colliders/House Collider outs from Entrance Hall (1)", expectedState: "Out", sendEvent: "Tile Exit");
                        SetFsmStateIfNeeded(cullGridTf, "Cull - West Side Fake/REEF SWAPPERS", targetState: "Outside");
                    }

                    // 3. Wake /TERRAIN, West/South/Drive/East sectors, stream Addressables EnvironmentParts,
                    //    and ensure real 3D West Path trees/structures are active while fake billboards are off.
                    var terrain = ExpansionSceneCache.GetTerrainRoot();
                    if (terrain != null)
                    {
                        if (!terrain.activeSelf) terrain.SetActive(true);
                        var terrainCuller = terrain.GetComponent<Culler>();
                        if (terrainCuller != null)
                        {
                            terrainCuller.CullingType = CullingState.Forced_on;
                            try { terrainCuller.TurnOn(); } catch { }
                        }

                        Transform tTf = terrain.transform;
                        var tCols = tTf.Find("_COLLIDERS");
                        if (tCols != null && !tCols.gameObject.activeSelf) tCols.gameObject.SetActive(true);

                        string[] sectors = { "WEST SECTOR", "SOUTH SECTOR", "DRIVE SECTOR", "EAST SECTOR" };
                        for (int i = 0; i < sectors.Length; i++)
                        {
                            var secTf = tTf.Find(sectors[i]);
                            if (secTf == null) continue;
                            if (!secTf.gameObject.activeSelf) secTf.gameObject.SetActive(true);
                            Culler secCuller = secTf.GetComponent<ExternalObjects>() ?? secTf.GetComponent<Culler>();
                            if (secCuller != null)
                            {
                                if (secCuller.CullingType == CullingState.Forced_off)
                                    secCuller.CullingType = CullingState.Auto;
                                try { secCuller.TurnOn(); } catch { }
                            }
                            var envPart = secTf.GetComponent<EnvironmentPart>();
                            if (envPart != null)
                            {
                                try { AddressablesManager.Instance?.SetEnvironmentMeshes(envPart); } catch { }
                            }
                        }

                        SetRelActive(tTf, "bilboard WEST fake", false);
                        SetRelActive(tTf, "DRIVE SECTOR/ALWAYS ON/ONLY FROM HOUSE", false);
                        SetRelActive(tTf, "DRIVE SECTOR/HIDE FROM HOUSE", true);
                        SetRelActive(tTf, "SOUTH SECTOR/_CLIFF AREA/_CLIFF TO CULL/FAKE TREES from camp", false);
                        SetRelActive(tTf, "SOUTH SECTOR/_MAIN AREA/_CULLABLE - main area/CULLABLE FROM WEST PATH", true);
                        SetRelActive(tTf, "SOUTH SECTOR/_MAIN AREA/_CULLABLE - main area/CULLABLE FROM WEST PATH/Cull from Camp and in house", true);
                        SetRelActive(tTf, "SOUTH SECTOR/_MAIN AREA/_CULLABLE - main area/CULLABLE FROM WEST PATH/Cyprus - edge bilboard (do not bake)", false);
                        SetRelActive(tTf, "WEST SECTOR/_SOUTH RIVER/BRIDGE PATH/TREES/Real Trees (to cull)", true);
                        SetRelActive(tTf, "WEST SECTOR/_SOUTH RIVER/BRIDGE PATH/TREES/Corner Real Trees", true);
                        SetRelActive(tTf, "WEST SECTOR/_SOUTH RIVER/BRIDGE PATH/ROCKS/Rocks - Cull from Entrance", true);
                    }

                    var mansion = BluePrinceFramework.Scene.GameSceneCache.GetMansionRoot();
                    if (mansion != null)
                    {
                        if (!mansion.activeSelf) mansion.SetActive(true);
                        SetRelActive(mansion.transform, "_STATIC - mansion", true);
                        SetRelActive(mansion.transform, "_STATIC - mansion/NonEntrance", true);
                        SetRelActive(mansion.transform, "_STATIC - mansion/WSideFacade", true);
                    }

                    var standalone = BluePrinceFramework.Scene.GameSceneCache.FindTopLevelSceneObject("Standalone Rooms");
                    if (standalone != null && !standalone.activeSelf)
                        standalone.SetActive(true);

                    var dayGo = BluePrinceFramework.Scene.GameSceneCache.FindTopLevelSceneObject("DAY");
                    if (dayGo != null)
                        SetRelActive(dayGo.transform, "Outdoor Lights", true);

                    ExpansionCore.DebugInfo("[OasisLogic] Synced full outdoor Grounds & West Sector state for Outer Room Oasis arrival.");
                }
                else
                {
                    // Arriving at a Manor Oasis: sync GridManager tile coordinate & LastRoom immediately so
                    // indoor room culling and neighboring doorways wake cleanly.
                    if (gm != null)
                    {
                        if (gm.CurrentState != GridState.NORMAL)
                            gm.CurrentState = GridState.NORMAL;
                        try { gm.EnableRoomColliders(); } catch { }

                        var roomComp = targetRoom.GetComponent<Room>();
                        GetManorGridOrigin(out float originX, out float originZ);
                        float gx = (targetRoom.position.x - originX) / 10f;
                        float gz = (targetRoom.position.z - originZ) / 10f;
                        int col = Mathf.RoundToInt(gx);
                        int rank = Mathf.RoundToInt(gz);
                        if (col >= 0 && col < 5 && rank >= 0 && rank < 9 &&
                            Mathf.Abs(gx - col) <= 0.35f && Mathf.Abs(gz - rank) <= 0.35f)
                        {
                            gm._lastRoomCoordinate = new Vector2Int(col, rank);
                            if (roomComp != null) gm.LastRoom = roomComp;
                            gm._wasPlayerOutside = false;
                        }
                    }

                    // Hide exterior West Manor facade whenever arriving inside the Manor so it never
                    // clips into West-wing (Column A) Manor rooms after arriving from West Path / Outer Room.
                    var mansion = BluePrinceFramework.Scene.GameSceneCache.GetMansionRoot();
                    if (mansion != null)
                        SetRelActive(mansion.transform, "_STATIC - mansion/WSideFacade", false);

                    if (fromOuter && cullGridTf != null)
                    {
                        // Fire native Tile Enter on House Collider triggers and swap REEF SWAPPERS back to Inside
                        // so Manor window/interior culling matches walking indoors normally.
                        SendTriggerTransitionIfNeeded(cullGridTf, "Terain Trigger Colliders/House Collider", expectedState: "State 1", sendEvent: "Tile Enter");
                        SendTriggerTransitionIfNeeded(cullGridTf, "Terain Trigger Colliders/House Collider except for Entrance Hall", expectedState: "State 1", sendEvent: "Tile Enter");
                        SetFsmStateIfNeeded(cullGridTf, "Cull - West Side Fake/REEF SWAPPERS", targetState: "Inside");
                        ExpansionCore.DebugInfo("[OasisLogic] Synced indoor Manor trigger state for Outer Room -> Manor Oasis arrival.");
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[OasisLogic] SyncWorldStateForOasisArrival note: {ex.Message}");
            }
        }

        private static void SendTriggerTransitionIfNeeded(Transform root, string relPath, string expectedState, string sendEvent)
        {
            if (root == null) return;
            var tf = root.Find(relPath);
            if (tf == null) return;
            var fsm = tf.GetComponent<PlayMakerFSM>();
            if (fsm == null) return;
            if (!string.Equals(fsm.ActiveStateName, expectedState, StringComparison.Ordinal))
            {
                try { fsm.SendEvent(sendEvent); } catch { }
            }
        }

        private static void SetFsmStateIfNeeded(Transform root, string relPath, string targetState)
        {
            if (root == null) return;
            var tf = root.Find(relPath);
            if (tf == null) return;
            var fsm = tf.GetComponent<PlayMakerFSM>();
            if (fsm == null) return;
            if (!string.Equals(fsm.ActiveStateName, targetState, StringComparison.Ordinal))
            {
                try { fsm.Fsm?.SetState(targetState); } catch { }
            }
        }

        private static void SetRelActive(Transform root, string relPath, bool active)
        {
            if (root == null) return;
            var tf = root.Find(relPath);
            if (tf != null && tf.gameObject.activeSelf != active)
                tf.gameObject.SetActive(active);
        }

        private bool IsDestinationFloorReady()
        {
            if (_destOasis == null) return true;
            Vector3 probe = new Vector3(_destStandPos.x, _destOasis.position.y + 1.4f, _destStandPos.z);
            if (Physics.Raycast(probe, Vector3.down, out RaycastHit hit, 3.0f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                float standOffset = ComputePlayerStandingOffset(_lockedCc);
                float standY = hit.point.y + standOffset;
                _destStandPos = new Vector3(_destStandPos.x, standY, _destStandPos.z);
                _destPoolCenterWorld = new Vector3(_destPoolCenterWorld.x, standY, _destPoolCenterWorld.z);
                _destWadeEdgeWorld = new Vector3(_destWadeEdgeWorld.x, standY, _destWadeEdgeWorld.z);
                return true;
            }
            return false;
        }

        private void FinishDive()
        {
            NativeBlueprintUi.SetScreenCurtain(0f);
            if (_sfxSource != null)
            {
                _sfxSource.pitch = 1.0f;
                _sfxSource.volume = 1.0f;
            }

            if (_lockedPlayer != null && _destOasis != null)
            {
                _lockedPlayer.transform.position = _destStandPos;
                _lockedPlayer.transform.rotation = _destFaceRot;
                Physics.SyncTransforms();
            }

            if (_lockedCam != null)
                _lockedCam.transform.localRotation = Quaternion.identity;

            if (_lockedCc != null) _lockedCc.enabled = true;
            if (_lockedFpc != null)
            {
                _lockedFpc.m_MoveDir = Vector3.zero;
                _lockedFpc.enabled = true;
                try
                {
                    if (_lockedFpc.m_MouseLook != null && _lockedPlayer != null && _lockedCam != null)
                        _lockedFpc.m_MouseLook.Init(_lockedPlayer.transform, _lockedCam.transform);
                }
                catch { /* non-fatal */ }
            }

            NativeBlueprintUi.SetGlobalCursorIndex(2);
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;

            Transform finishedDest = _destOasis;
            _phase = DivePhase.None;
            _phaseElapsed = 0f;
            _exitStepsPlayed = 0;
            _sourceOasis = null;
            _destOasis = null;
            _lockedPlayer = null;
            _lockedCc = null;
            _lockedFpc = null;
            _lockedCam = null;

            if (finishedDest != null)
            {
                SyncHudToOasis(finishedDest);
                if (IsOuterRoomOasis(finishedDest))
                {
                    // Re-confirm GridManager outdoor state once CC is re-enabled at the Outer Room
                    var gm = GridManager.Instance;
                    if (gm != null)
                    {
                        try { gm.EnableAllExterior(true); } catch { }
                    }
                }
            }

            ExpansionCore.DebugInfo($"[OasisLogic] Completed Mirage Pool dive arrival at '{finishedDest?.name}' ({_destStandPos}).");
        }

        private void AbortDive(bool restoreControls)
        {
            NativeBlueprintUi.SetScreenCurtain(0f);
            if (_sfxSource != null)
            {
                _sfxSource.pitch = 1.0f;
                _sfxSource.volume = 1.0f;
            }

            if (restoreControls)
            {
                if (_lockedCc != null) _lockedCc.enabled = true;
                if (_lockedFpc != null)
                {
                    _lockedFpc.m_MoveDir = Vector3.zero;
                    _lockedFpc.enabled = true;
                    try
                    {
                        if (_lockedFpc.m_MouseLook != null && _lockedPlayer != null && _lockedCam != null)
                            _lockedFpc.m_MouseLook.Init(_lockedPlayer.transform, _lockedCam.transform);
                    }
                    catch { /* non-fatal */ }
                }
                NativeBlueprintUi.SetGlobalCursorIndex(2);
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
            }

            _phase = DivePhase.None;
            _phaseElapsed = 0f;
            _exitStepsPlayed = 0;
            _sourceOasis = null;
            _destOasis = null;
            _lockedPlayer = null;
            _lockedCc = null;
            _lockedFpc = null;
            _lockedCam = null;
        }

        private void EnforcePlayerLock(Vector3 worldPos, Quaternion worldRot, float camPitchDeg)
        {
            if (_lockedFpc != null)
            {
                if (_lockedFpc.enabled) _lockedFpc.enabled = false;
                _lockedFpc.m_MoveDir = Vector3.zero;
            }
            if (_lockedCc != null && _lockedCc.enabled)
                _lockedCc.enabled = false;

            if (_lockedPlayer != null)
            {
                _lockedPlayer.transform.position = worldPos;
                _lockedPlayer.transform.rotation = worldRot;
                Physics.SyncTransforms();
            }

            if (_lockedCam != null)
                _lockedCam.transform.localRotation = Quaternion.Euler(camPitchDeg, 0f, 0f);

            if (Cursor.lockState != CursorLockMode.Locked)
                Cursor.lockState = CursorLockMode.Locked;
            if (Cursor.visible)
                Cursor.visible = false;
            NativeBlueprintUi.SetGlobalCursorIndex(0);
        }

        // --------------------------------------------------------------------
        // Automatic 2nd Oasis Drafting & Grid/Door Integration
        // --------------------------------------------------------------------

        private Transform TryAutoDraftSecondOasis()
        {
            try
            {
                EnsureGridAndDraftRefs();

                if (_theGridGo == null || _roomEnginesRoot == null)
                {
                    ExpansionCore.Log.Warning("[OasisLogic] Missing THE GRID or The Room Engines; cannot auto-draft Oasis.");
                    return null;
                }

                Transform oasisEngineT = _roomEnginesRoot.Find("OASIS");
                if (oasisEngineT == null)
                {
                    ExpansionCore.Log.Warning("[OasisLogic] Could not find /__SYSTEM/The Room Engines/OASIS.");
                    return null;
                }

                var engineFsm = oasisEngineT.GetComponent<PlayMakerFSM>();
                GameObject template = engineFsm?.FsmVariables.FindFsmGameObject("Room Prefab")?.Value;
                if (template == null)
                {
                    ExpansionCore.Log.Warning("[OasisLogic] OASIS Room Engine has null 'Room Prefab'.");
                    return null;
                }

                // 1. Build authoritative 5x9 occupancy grid
                bool[,] occupied = BuildManorOccupancyGrid();

                // 2. Primary pass: collect all empty slots (col, rank) that have at least one valid
                //    functional drafting-door direction:
                //    - Slot itself is empty (not already drafted, not Entrance Hall C1, not Antechamber C9)
                //    - Door faces an in-bounds neighbor tile (NOT off an estate edge)
                //    - Neighbor tile is ALSO empty (NOT toward any already-present room)
                var validSlots = new List<(int col, int rank, List<int> dirs)>(40);
#if DEBUG
                bool skipPrimary = _debugForceFallbackOnly;
#else
                const bool skipPrimary = false;
#endif
                if (!skipPrimary)
                {
                    for (int rank = 0; rank < 9; rank++)
                    {
                        for (int col = 0; col < 5; col++)
                        {
                            if (occupied[col, rank]) continue;

                            int tileIdx = rank * 5 + col + 1;
                            Transform tileTf = _theGridGo.transform.Find($"Tile {tileIdx}");
                            if (tileTf == null) continue;

                            var dirs = new List<int>(4);
                            for (int dir = 0; dir < 4; dir++)
                            {
                                int nCol = col + DirDCol[dir];
                                int nRank = rank + DirDRank[dir];
                                if (nCol < 0 || nCol >= 5 || nRank < 0 || nRank >= 9) continue; // edge safeguard
                                if (occupied[nCol, nRank]) continue;                             // already-present room safeguard
                                dirs.Add(dir);
                            }

                            if (dirs.Count > 0)
                                validSlots.Add((col, rank, dirs));
                        }
                    }
                }

                if (validSlots.Count > 0)
                {
                    // Pick uniformly at random among valid empty slots, then uniformly among its valid door directions
                    var chosen = validSlots[UnityEngine.Random.Range(0, validSlots.Count)];
                    int doorWorldDir = chosen.dirs[UnityEngine.Random.Range(0, chosen.dirs.Count)];

                    return SpawnAndRegisterOasisAt(
                        template,
                        engineFsm,
                        chosen.col,
                        chosen.rank,
                        doorWorldDir,
                        connectToExistingRoom: false,
                        adjacentDoorTf: null);
                }

                // 3. Fallback pass: empty spots still exist, but every empty spot is surrounded by
                //    already-drafted rooms/edges. Allow empty slots whose Oasis doorway lines up with
                //    an open doorway on an adjacent already-drafted room (opening that doorway cleanly
                //    and never creating a drafting door into an existing room).
                Transform[,] roomGrid = BuildManorRoomGrid();
                var fallbackSlots = CollectExistingDoorwayFallbackSlots(occupied, roomGrid);
                if (fallbackSlots.Count == 0)
                    return null;

                var chosenFallback = fallbackSlots[UnityEngine.Random.Range(0, fallbackSlots.Count)];
                var chosenDir = chosenFallback.dirs[UnityEngine.Random.Range(0, chosenFallback.dirs.Count)];

                ExpansionCore.DebugInfo(
                    $"[OasisLogic] No empty-to-empty Oasis slot available; using open-doorway fallback at " +
                    $"{(char)('A' + chosenFallback.col)}{chosenFallback.rank + 1} dir={chosenDir.dir} " +
                    $"(adjDoor='{(chosenDir.doorTf != null ? chosenDir.doorTf.name : "open-arch")}').");

                return SpawnAndRegisterOasisAt(
                    template,
                    engineFsm,
                    chosenFallback.col,
                    chosenFallback.rank,
                    chosenDir.dir,
                    connectToExistingRoom: true,
                    adjacentDoorTf: chosenDir.doorTf);
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[OasisLogic] TryAutoDraftSecondOasis failed: {ex}");
                return null;
            }
        }

        private List<(int col, int rank, List<(int dir, Transform doorTf)> dirs)> CollectExistingDoorwayFallbackSlots(
            bool[,] occupied,
            Transform[,] roomGrid)
        {
            var fallbackSlots = new List<(int col, int rank, List<(int dir, Transform doorTf)> dirs)>(16);
            if (_theGridGo == null) return fallbackSlots;

            for (int rank = 0; rank < 9; rank++)
            {
                for (int col = 0; col < 5; col++)
                {
                    if (occupied[col, rank]) continue;

                    int tileIdx = rank * 5 + col + 1;
                    Transform tileTf = _theGridGo.transform.Find($"Tile {tileIdx}");
                    if (tileTf == null) continue;

                    var dirs = new List<(int dir, Transform doorTf)>(4);
                    for (int dir = 0; dir < 4; dir++)
                    {
                        int nCol = col + DirDCol[dir];
                        int nRank = rank + DirDRank[dir];
                        if (nCol < 0 || nCol >= 5 || nRank < 0 || nRank >= 9) continue;
                        if (!occupied[nCol, nRank]) continue;

                        Transform neighborRoom = roomGrid[nCol, nRank];
                        int neighborFacingDir = (dir + 2) % 4;
                        if (HasOpenDoorwayFacing(neighborRoom, nCol, nRank, neighborFacingDir, out Transform matchingDoorTf))
                        {
                            dirs.Add((dir, matchingDoorTf));
                        }
                    }

                    if (dirs.Count > 0)
                        fallbackSlots.Add((col, rank, dirs));
                }
            }

            return fallbackSlots;
        }

        private Transform[,] BuildManorRoomGrid()
        {
            var rooms = new Transform[5, 9];
            var entrance = ExpansionSceneCache.GetEntranceHall();
            if (entrance != null)
                rooms[2, 0] = entrance.transform;

            GetManorGridOrigin(out float originX, out float originZ);

            void RegisterRoom(Transform t)
            {
                if (t == null || !t.gameObject.activeInHierarchy) return;
                Vector3 p = t.position;
                if (p.y < -4.0f) return;
                if (IsOuterRoomOasis(t)) return;

                float gx = (p.x - originX) / 10f;
                float gz = (p.z - originZ) / 10f;
                int c = Mathf.RoundToInt(gx);
                int r = Mathf.RoundToInt(gz);
                if (c >= 0 && c < 5 && r >= 0 && r < 9 &&
                    Mathf.Abs(gx - c) <= 0.35f && Mathf.Abs(gz - r) <= 0.35f)
                {
                    if (rooms[c, r] == null)
                        rooms[c, r] = t;
                }
            }

            var pool = ExpansionSceneCache.GetRoomSpawnPools();
            if (pool != null)
            {
                Transform pt = pool.transform;
                for (int i = 0; i < pt.childCount; i++)
                    RegisterRoom(pt.GetChild(i));
            }

            var gm = GridManager.Instance;
            if (gm != null && gm.InstantiatedRoomList != null)
            {
                var list = gm.InstantiatedRoomList;
                for (int i = 0; i < list.Count; i++)
                    if (list[i] != null) RegisterRoom(list[i].transform);
            }

            return rooms;
        }

        private static int WorldSideFromHorizontalDelta(Vector3 delta)
        {
            // 0 = North (+Z), 1 = East (+X), 2 = South (-Z), 3 = West (-X)
            if (Mathf.Abs(delta.z) >= Mathf.Abs(delta.x))
                return delta.z >= 0f ? 0 : 2;
            return delta.x >= 0f ? 1 : 3;
        }

        private static bool IsGreenhouseBrickWallBroken()
        {
            var gpm = ExpansionSceneCache.GetPersistentFsm();
            if (gpm == null || gpm.FsmVariables == null) return false;
            var v = gpm.FsmVariables.FindFsmBool("BrickWall-GreenHouse")
                 ?? gpm.FsmVariables.FindFsmBool("BrickWall-Greenhouse");
            return v != null && v.Value;
        }

        private static bool HasOpenDoorwayFacing(
            Transform neighborRoom,
            int nCol,
            int nRank,
            int neighborFacingDir,
            out Transform matchingDoorTf)
        {
            matchingDoorTf = null;
            if (neighborRoom == null || !neighborRoom.gameObject.activeInHierarchy)
                return false;

            // Never connect fallback Oasis to Antechamber (C9): its sliding doors are puzzle-gated.
            if (nCol == 2 && nRank == 8)
                return false;

            Vector3 roomCenter = neighborRoom.position;

            // 1. Reject if the neighbor room has an active DeadEnd marker on neighborFacingDir
            //    (solid wall or metadata-only side like The Foundation's elevator back wall).
            Transform deadEndsTf = FennAriesWindowTape.FindGameplayChild(neighborRoom, "DeadEnds");
            if (deadEndsTf != null)
            {
                for (int i = 0; i < deadEndsTf.childCount; i++)
                {
                    var de = deadEndsTf.GetChild(i);
                    if (de == null || !de.gameObject.activeInHierarchy) continue;
                    Vector3 delta = de.position - roomCenter;
                    delta.y = 0f;
                    float major = Mathf.Max(Mathf.Abs(delta.x), Mathf.Abs(delta.z));
                    float minor = Mathf.Min(Mathf.Abs(delta.x), Mathf.Abs(delta.z));
                    if (major >= 3.2f && major <= 5.6f && minor <= 1.2f &&
                        WorldSideFromHorizontalDelta(delta) == neighborFacingDir)
                    {
                        return false;
                    }
                }
            }

            // 2. Check active cardinal door objects under _GAMEPLAY/_DOORS (plus WindowSwap/_GAMEPLAY/_DOORS
            //    and Corarica's synthesized CotR_PreservedEntryDoor child).
            bool sawInactiveDoorOnSide = false;

            bool TryInspectDoorCandidate(Transform d, out Transform acceptedDoor, out bool rejectedByBrickWall)
            {
                acceptedDoor = null;
                rejectedByBrickWall = false;
                if (d == null) return false;

                string dn = d.name ?? "";
                if (dn.IndexOf("Door", StringComparison.OrdinalIgnoreCase) < 0) return false;
                if (dn.IndexOf("Blocker", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    dn.IndexOf("DeadEnd", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    dn.IndexOf("Garage", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    dn.IndexOf("Facade", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    dn.IndexOf("antedoor", StringComparison.OrdinalIgnoreCase) >= 0)
                    return false;

                Vector3 delta = d.position - roomCenter;
                delta.y = 0f;
                float major = Mathf.Max(Mathf.Abs(delta.x), Mathf.Abs(delta.z));
                float minor = Mathf.Min(Mathf.Abs(delta.x), Mathf.Abs(delta.z));
                if (major < 3.2f || major > 5.6f || minor > 1.2f) return false;
                if (WorldSideFromHorizontalDelta(delta) != neighborFacingDir) return false;

                if (!d.gameObject.activeInHierarchy)
                {
                    // Ignore bare inactive entry-threshold stubs on Corridor-based rooms; only flag real doors.
                    if (d.Find("Door Code") != null)
                        sawInactiveDoorOnSide = true;
                    return false;
                }

                // Greenhouse's bricked-up doorway is solid until broken.
                if ((dn.IndexOf("Greenhouse", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     d.CompareTag("GreenHouseDoor")) &&
                    !IsGreenhouseBrickWallBroken())
                {
                    rejectedByBrickWall = true;
                    return false;
                }

                acceptedDoor = d;
                return true;
            }

            Transform[] doorContainers =
            {
                FennAriesWindowTape.FindGameplayChild(neighborRoom, "_DOORS"),
                neighborRoom.Find("_CULLABLE/_NON STATIC/WindowSwap/_GAMEPLAY/_DOORS")
            };

            for (int c = 0; c < doorContainers.Length; c++)
            {
                Transform container = doorContainers[c];
                if (container == null) continue;
                for (int i = 0; i < container.childCount; i++)
                {
                    if (TryInspectDoorCandidate(container.GetChild(i), out var found, out bool bricked))
                    {
                        matchingDoorTf = found;
                        return true;
                    }
                    if (bricked) return false;
                }
            }

            Transform preservedEntry = neighborRoom.Find("CotR_PreservedEntryDoor");
            if (TryInspectDoorCandidate(preservedEntry, out var preservedFound, out bool preservedBricked))
            {
                matchingDoorTf = preservedFound;
                return true;
            }
            if (preservedBricked) return false;

            if (sawInactiveDoorOnSide)
                return false;

            // 3. Fallback for rooms with an open doorway arch that lacks a Door child on this side
            //    (e.g. an entry archway with no active DeadEnd marker or DeadEnd1 blocker).
            var roomComp = neighborRoom.GetComponent<Room>() ?? neighborRoom.GetComponentInChildren<Room>(true);
            if (roomComp != null)
            {
                int metaOffset = FennAriesWindowTape.DetectRoomMetaLocalOffset(neighborRoom);
                WallType[] wt = { roomComp.WallNorth, roomComp.WallEast, roomComp.WallSouth, roomComp.WallWest };
                for (int i = 0; i < 4; i++)
                {
                    if (wt[i] != WallType.Door) continue;
                    int phys = (i + metaOffset) & 3;
                    Vector3 worldDir = neighborRoom.TransformDirection(PhysLocalDirs[phys]);
                    worldDir.y = 0f;
                    if (worldDir.sqrMagnitude < 0.01f) continue;
                    if (WorldSideFromHorizontalDelta(worldDir) != neighborFacingDir) continue;

                    // Verify no external DeadEnd1 wall blocker sits on this boundary
                    Vector3 boundaryCenter = roomCenter + new Vector3(DirDCol[neighborFacingDir] * 4.85f, 1.35f, DirDRank[neighborFacingDir] * 4.85f);
                    var hits = Physics.OverlapBox(boundaryCenter, new Vector3(0.75f, 1.1f, 0.75f), Quaternion.identity, ~0, QueryTriggerInteraction.Collide);
                    if (hits != null)
                    {
                        for (int h = 0; h < hits.Length; h++)
                        {
                            var hitCol = hits[h];
                            if (hitCol == null) continue;
                            Transform cur = hitCol.transform;
                            for (int depth = 0; depth < 4 && cur != null; depth++, cur = cur.parent)
                            {
                                if (cur.CompareTag("deadend") ||
                                    cur.name.IndexOf("DeadEnd", StringComparison.OrdinalIgnoreCase) >= 0)
                                    return false;
                            }
                        }
                    }

                    return true;
                }
            }

            return false;
        }

        private Transform SpawnAndRegisterOasisAt(
            GameObject template,
            PlayMakerFSM engineFsm,
            int col,
            int rank,
            int doorWorldDir,
            bool connectToExistingRoom = false,
            Transform adjacentDoorTf = null)
        {
            int tileIndex = rank * 5 + col + 1;
            Transform tileTf = _theGridGo.transform.Find($"Tile {tileIndex}");
            if (tileTf == null) return null;

            GetManorGridOrigin(out float originX, out float originZ);
            Vector3 worldPos = new Vector3(originX + col * 10f, 0f, originZ + rank * 10f);
            if (tileTf != null)
                worldPos = new Vector3(tileTf.position.x, 0f, tileTf.position.z);

            // Oasis local -Z is the South doorway (verified in walls.obj & verified-locations.md):
            //   doorWorldDir 2 (S) -> rotSteps 0 (0°),   card NORTH (notch bottom/South)
            //   doorWorldDir 3 (W) -> rotSteps 1 (90°),  card EAST  (notch left/West)
            //   doorWorldDir 0 (N) -> rotSteps 2 (180°), card SOUTH (notch top/North)
            //   doorWorldDir 1 (E) -> rotSteps 3 (270°), card WEST  (notch right/East)
            int rotSteps = (doorWorldDir + 2) % 4;
            Quaternion roomRot = Quaternion.Euler(0f, rotSteps * 90f, 0f);

            // 1. Prime PLAN MANAGEMENT & THE GRID tile variables BEFORE spawning so Door Code's Begin/Direction reads
            //    the exact 4 neighbor tiles around this newly drafted Oasis!
            PrimeGridAndPlanManagementForTile(col, rank, tileIndex, tileTf.gameObject, engineFsm, rotSteps);

            // 2. Spawn Oasis under __SYSTEM/Room Spawn Pools/ via native SpawnPool (or Instantiate fallback)
            GameObject roomPools = ExpansionSceneCache.GetRoomSpawnPools();
            GameObject spawnedGo = null;

            if (roomPools != null)
            {
                var spawnPool = roomPools.GetComponent<SpawnPool>();
                if (spawnPool != null)
                {
                    try
                    {
                        Transform t = spawnPool.Spawn(template.transform, worldPos, roomRot);
                        if (t != null) spawnedGo = t.gameObject;
                    }
                    catch (Exception ex)
                    {
                        ExpansionCore.DebugInfo($"[OasisLogic] SpawnPool.Spawn note (using Instantiate fallback): {ex.Message}");
                    }
                }
            }

            if (spawnedGo == null)
            {
                Transform parent = roomPools != null ? roomPools.transform : null;
                spawnedGo = Object.Instantiate(template, worldPos, roomRot, parent);
                spawnedGo.name = template.name + "(Clone)";
            }

            spawnedGo.transform.position = worldPos;
            spawnedGo.transform.rotation = roomRot;
            spawnedGo.SetActive(true);

            // 3. Configure Oasis doorway:
            //    - Facing an EMPTY neighbor tile -> clickable drafting door ("S Door (Mirage)").
            //    - Facing an EXISTING room's open doorway -> clean open passage with ZERO drafting Door Code,
            //      while keeping S DeadEnd OFF so the neighbor's door opens instead of spawning a DeadEnd wall!
            if (connectToExistingRoom)
            {
                EnsureOpenPassageWithoutDraftingDoor(spawnedGo.transform);
            }
            else
            {
                EnsureFunctionalDraftingDoor(spawnedGo.transform, doorWorldDir, col, rank, tileIndex);
            }

            // 4. Mark Tile {tileIndex} occupied (TILE ROOM NAME = "Oasis") & reveal its Blueprint Map Tile!
            var tileFsm = tileTf.GetComponent<PlayMakerFSM>();
            if (tileFsm != null)
            {
                var nameVar = tileFsm.FsmVariables.FindFsmString("TILE ROOM NAME");
                if (nameVar != null) nameVar.Value = "Oasis";
            }

            UpdateBlueprintMapTile(tileTf, tileIndex, engineFsm, rotSteps);

            // 5. Register with GridManager if Room.Start hasn't already added it, and wake Addressables / LIGHTS FSM
            var roomComp = spawnedGo.GetComponent<Room>();
            var gm = GridManager.Instance;
            if (roomComp != null && gm != null && gm.InstantiatedRoomList != null)
            {
                bool alreadyListed = false;
                var list = gm.InstantiatedRoomList;
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i] != null && list[i].Pointer == roomComp.Pointer)
                    {
                        alreadyListed = true;
                        break;
                    }
                }
                if (!alreadyListed)
                {
                    try { list.Add(roomComp); } catch { /* non-fatal */ }
                }

                try { AddressablesManager.Instance?.SetRoomMeshes(roomComp); } catch { /* non-fatal */ }
            }

            // 6. Trigger native room initialization ("Begin") so LIGHTS FSM, Door Code, and Room scripts wake up
            var rootFsms = spawnedGo.GetComponents<PlayMakerFSM>();
            for (int i = 0; i < rootFsms.Length; i++)
            {
                try { rootFsms[i]?.SendEvent("Begin"); } catch { }
            }

            // Prime TargetTile on the aligned adjacent room's door BEFORE triggering checkdoors so CHECK DOORS 2
            // definitely reads our newly occupied Tile {tileIndex} ("Oasis") and swings open cleanly.
            if (connectToExistingRoom && adjacentDoorTf != null)
            {
                PrimeAdjacentDoorTargetTile(adjacentDoorTf, tileTf.gameObject);
            }

            // Notify any existing adjacent room doors bordering this newly occupied tile:
            // - Doors facing our 3 closed Oasis walls seal cleanly into DeadEnds.
            // - A door aligned with our open South doorway (S DeadEnd OFF) transitions via CHECK DOORS 2 -> Open z Door!
            NotifyAdjacentExistingDoors(col, rank);

            // Guarantee the aligned adjacent room's door opens even if it was not registered in PLAN MANAGEMENT/doorlist
            // (e.g. Entrance Hall doors or custom/preserved room doors), and can never trigger a draft into Oasis.
            if (connectToExistingRoom && adjacentDoorTf != null)
            {
                EnsureAdjacentDoorOpens(adjacentDoorTf, tileIndex, tileTf.gameObject);
            }

            char colChar = (char)('A' + col);
            string[] dirNames = { "North", "East", "South", "West" };
            ExpansionCore.DebugInfo(
                $"[OasisLogic] Auto-drafted Oasis at {colChar}{rank + 1} (Tile {tileIndex}, pos={worldPos}) " +
                $"facing {dirNames[doorWorldDir]} (rot={rotSteps * 90}°, connectToExisting={connectToExistingRoom}).");

            return spawnedGo.transform;
        }

        private void PrimeGridAndPlanManagementForTile(
            int col,
            int rank,
            int tileIndex,
            GameObject tileGo,
            PlayMakerFSM engineFsm,
            int rotSteps)
        {
            GameObject FindTile(int c, int r)
            {
                if (c < 0 || c >= 5 || r < 0 || r >= 9 || _theGridGo == null) return null;
                int idx = r * 5 + c + 1;
                return _theGridGo.transform.Find($"Tile {idx}")?.gameObject;
            }

            if (_planManagementFsm != null)
            {
                var v = _planManagementFsm.FsmVariables;
                SetFsmGo(v, "NorthTile", FindTile(col, rank + 1));
                SetFsmGo(v, "EastTile", FindTile(col + 1, rank));
                SetFsmGo(v, "SouthTile", FindTile(col, rank - 1));
                SetFsmGo(v, "WestTile", FindTile(col - 1, rank));
                SetFsmStr(v, "PLAN1 - ROOM NAME", "Oasis");
                SetFsmGo(v, "PLAN1 - ENGINE", engineFsm != null ? engineFsm.gameObject : null);

                Texture mapTex = engineFsm?.FsmVariables.FindFsmTexture(DirectionKeys[rotSteps])?.Value;
                if (mapTex != null)
                {
                    SetFsmTex(v, "PLAN1 - MAP", mapTex);
                    SetFsmTex(v, "PLAN4 - MAP", mapTex);
                }
            }

            if (_gridDataFsm != null)
            {
                var gv = _gridDataFsm.FsmVariables;
                SetFsmInt(gv, "Target Tile", tileIndex);
                SetFsmGo(gv, "TargetTile-Gameobject", tileGo);
                SetFsmStr(gv, "TargetTile-String", $"Tile {tileIndex}");
            }
        }

        /// <summary>
        /// Guarantees that the auto-drafted Oasis's single doorway has a live, clickable Blue Prince door
        /// (complete with Door Code PlayMakerFSM, door leaf mesh, lock, handle, and DeadEndFinder) positioned
        /// flush in the Oasis doorway opening and oriented toward <paramref name="doorWorldDir"/> so Door Code's
        /// Direction state binds to the exact empty neighbor tile.
        /// </summary>
        private static string GetOasisCoordKey(Transform tf)
        {
            if (tf == null) return "";
            Vector3 p = tf.position;
            if (p.x < 5.0f && p.y > -10.0f) return "OUTER";
            return $"{Mathf.RoundToInt(p.x / 10f)},{Mathf.RoundToInt(p.z / 10f)}";
        }

        internal static void CaptureQuickSave(QuickSave.WorldAndRoomsQuickSaveData dst)
        {
            if (dst == null || _instance == null) return;
            dst.OasisCycleCoords = new List<string>(_instance._oasisCycleIds.Count);
            for (int i = 0; i < _instance._oasisCycleIds.Count; i++)
            {
                if (_instance._activeOasisMap.TryGetValue(_instance._oasisCycleIds[i], out var tf) && tf != null)
                {
                    string k = GetOasisCoordKey(tf);
                    if (!string.IsNullOrEmpty(k)) dst.OasisCycleCoords.Add(k);
                }
            }
        }

        internal static void RestoreQuickSave(QuickSave.WorldAndRoomsQuickSaveData src)
        {
            if (src == null || _instance == null) return;
            _instance._oasisCycleIds.Clear();
            _instance._visualRigs.Clear();
            _instance._activeOasisMap.Clear();
            _instance._lastCheckedRoomCount = -1;
            _instance._lastCheckedPoolChildren = -1;
            _instance._nextVisualScanAt = 0f;

            // Rebuild missing runtime "S Door (Mirage)" on any QuickLoaded auto-drafted Oasis whose
            // template S Door was deactivated without a Door Code FSM, and restore cycle order!
            var pool = ExpansionSceneCache.GetRoomSpawnPools();
            if (pool == null) return;

            _instance.EnsureGridAndDraftRefs();
            bool[,] occupied = _instance.BuildManorOccupancyGrid();
            GetManorGridOrigin(out float originX, out float originZ);

            var byCoord = new Dictionary<string, Transform>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < pool.transform.childCount; i++)
            {
                var ch = pool.transform.GetChild(i);
                if (ch == null || !ch.gameObject.activeInHierarchy) continue;
                if (ch.name.IndexOf("Oasis", StringComparison.OrdinalIgnoreCase) < 0) continue;

                byCoord[GetOasisCoordKey(ch)] = ch;

                // Repair missing "S Door (Mirage)" if S Door was disabled by LayoutManager without Door Code,
                // ONLY when the neighbor tile in doorWorldDir is in-bounds and UNOCCUPIED (never draft into an existing room!).
                if (IsOuterRoomOasis(ch)) continue;
                var doorsRoot = ch.Find("_GAMEPLAY/_DOORS");
                if (doorsRoot != null)
                {
                    var sDoor = doorsRoot.Find("S Door");
                    var mirage = doorsRoot.Find("S Door (Mirage)");
                    bool sHasCode = sDoor != null && sDoor.Find("Door Code")?.GetComponent<PlayMakerFSM>() != null;
                    if (mirage == null && sDoor != null && !sDoor.gameObject.activeSelf && !sHasCode)
                    {
                        int col = Mathf.Clamp(Mathf.RoundToInt((ch.position.x - originX) / 10f), 0, 4);
                        int rank = Mathf.Clamp(Mathf.RoundToInt((ch.position.z - originZ) / 10f), 0, 8);
                        int tileIdx = rank * 5 + col + 1;
                        int rotSteps = ((Mathf.RoundToInt(ch.eulerAngles.y / 90f) % 4) + 4) % 4;
                        int doorWorldDir = (rotSteps + 2) % 4; // Local -Z (South) rotated by room yaw
                        int nCol = col + DirDCol[doorWorldDir];
                        int nRank = rank + DirDRank[doorWorldDir];
                        if (nCol >= 0 && nCol < 5 && nRank >= 0 && nRank < 9 && !occupied[nCol, nRank])
                        {
                            _instance.EnsureFunctionalDraftingDoor(ch, doorWorldDir, col, rank, tileIdx);
                        }
                    }
                }
            }

            if (src.OasisCycleCoords != null)
            {
                for (int i = 0; i < src.OasisCycleCoords.Count; i++)
                {
                    if (byCoord.TryGetValue(src.OasisCycleCoords[i], out var tf) && tf != null)
                    {
                        int id = tf.GetInstanceID();
                        if (!_instance._oasisCycleIds.Contains(id))
                        {
                            _instance._oasisCycleIds.Add(id);
                            _instance._activeOasisMap[id] = tf;
                        }
                    }
                }
            }
        }

        private void EnsureFunctionalDraftingDoor(
            Transform roomTf,
            int doorWorldDir,
            int col,
            int rank,
            int tileIndex)
        {
            var doorsRoot = roomTf.Find("_GAMEPLAY/_DOORS");
            if (doorsRoot == null)
            {
                ExpansionCore.Log.Warning("[OasisLogic] Spawned Oasis is missing _GAMEPLAY/_DOORS.");
                return;
            }

            Transform sDoor = doorsRoot.Find("S Door");
            Transform nDoor = doorsRoot.Find("N Door");

            // Check if S Door already has a Door Code PlayMakerFSM; if not (e.g. Corridor's bare entry frame),
            // clone N Door (Corridor's full functional drafting door) in its place!
            bool sDoorHasCode = sDoor != null && sDoor.Find("Door Code")?.GetComponent<PlayMakerFSM>() != null;
            if (!sDoorHasCode && nDoor != null)
            {
                if (sDoor != null)
                    sDoor.gameObject.SetActive(false);

                GameObject cloned = Object.Instantiate(nDoor.gameObject, doorsRoot);
                cloned.name = "S Door (Mirage)";
                sDoor = cloned.transform;
                ExpansionCore.DebugInfo("[OasisLogic] Cloned functional drafting door from N Door for auto-drafted Oasis.");
            }

            if (sDoor == null) return;

            // Place the door cleanly inside the Oasis doorway threshold (local (0, 0, -4.33))
            // and align its world yaw to match Door Code's Direction state:
            //   0=North -> 180°, 1=East -> 270°, 2=South -> 0°, 3=West -> 90°
            Vector3 desiredDoorWorldPos = roomTf.TransformPoint(new Vector3(0f, 0f, -4.33f));
            float desiredDoorWorldYaw = ((doorWorldDir + 2) % 4) * 90f;

            sDoor.position = desiredDoorWorldPos;
            sDoor.rotation = Quaternion.Euler(0f, desiredDoorWorldYaw, 0f);
            sDoor.gameObject.SetActive(true);

            // Sync streamed door meshes from N Door if S Door is missing mesh filters
            if (nDoor != null && sDoor != nDoor)
            {
                var srcFilters = nDoor.GetComponentsInChildren<MeshFilter>(true);
                var dstFilters = sDoor.GetComponentsInChildren<MeshFilter>(true);
                for (int i = 0; i < dstFilters.Length && i < srcFilters.Length; i++)
                {
                    if (dstFilters[i] != null && srcFilters[i] != null &&
                        dstFilters[i].sharedMesh == null && srcFilters[i].sharedMesh != null)
                    {
                        dstFilters[i].sharedMesh = srcFilters[i].sharedMesh;
                        dstFilters[i].gameObject.layer = srcFilters[i].gameObject.layer;
                    }
                }
            }

            // Explicitly prime Door Code variables so even before its 0.4s Wait finishes it points at the exact neighbor tile
            Transform doorCodeTf = sDoor.Find("Door Code");
            if (doorCodeTf != null)
            {
                doorCodeTf.gameObject.SetActive(true);
                var dcFsm = doorCodeTf.GetComponent<PlayMakerFSM>();
                if (dcFsm != null)
                {
                    int nCol = col + DirDCol[doorWorldDir];
                    int nRank = rank + DirDRank[doorWorldDir];
                    int neighborTileIdx = nRank * 5 + nCol + 1;
                    GameObject neighborTileGo = _theGridGo != null
                        ? _theGridGo.transform.Find($"Tile {neighborTileIdx}")?.gameObject
                        : null;

                    var dv = dcFsm.FsmVariables;
                    SetFsmInt(dv, "current tile", tileIndex);
                    SetFsmInt(dv, "target tile", neighborTileIdx);
                    SetFsmGo(dv, "TargetTile", neighborTileGo);
                    SetFsmFloat(dv, "Cardinal Direction", desiredDoorWorldYaw);
                    SetFsmBool(dv, "outerdraft", false);
                    SetFsmBool(dv, "LOCKED", false);
                }
            }

            // Guarantee DeadEnds markers exist on the 3 CLOSED sides (N, E, W in room-local coords)
            // and are OFF on the open doorway side (S in room-local coords)!
            EnsureOasisDeadEndMarkers(roomTf);
        }

        /// <summary>
        /// Configures an auto-drafted Oasis whose doorway aligns with an already-present adjacent room's
        /// open doorway: removes/disables any drafting Door Code on the Oasis side so it can never trigger
        /// a draft into the existing room, while keeping S DeadEnd OFF and N/E/W DeadEnds ON.
        /// </summary>
        private void EnsureOpenPassageWithoutDraftingDoor(Transform roomTf)
        {
            var doorsRoot = roomTf.Find("_GAMEPLAY/_DOORS");
            if (doorsRoot != null)
            {
                string[] disableDoors = { "N Door", "E Door", "W Door", "S Door (Mirage)" };
                for (int i = 0; i < disableDoors.Length; i++)
                {
                    Transform d = doorsRoot.Find(disableDoors[i]);
                    if (d != null) d.gameObject.SetActive(false);
                }

                Transform sDoor = doorsRoot.Find("S Door");
                if (sDoor != null)
                {
                    Transform sDoorCode = sDoor.Find("Door Code");
                    if (sDoorCode != null)
                    {
                        sDoorCode.gameObject.SetActive(false);
                        sDoor.gameObject.SetActive(false);
                    }
                    else
                    {
                        // Corridor's bare entry frame has no Door Code or door leaf; keep it clean & open.
                        sDoor.gameObject.SetActive(true);
                    }
                }
            }

            EnsureOasisDeadEndMarkers(roomTf);
        }

        private static void EnsureOasisDeadEndMarkers(Transform roomTf)
        {
            var deadEndsRoot = roomTf.Find("_GAMEPLAY/DeadEnds");
            if (deadEndsRoot != null)
            {
                Transform sDead = deadEndsRoot.Find("S DeadEnd");
                if (sDead != null) sDead.gameObject.SetActive(false);

                string[] closedNames = { "N DeadEnd", "E DeadEnd", "W DeadEnd" };
                for (int i = 0; i < closedNames.Length; i++)
                {
                    Transform d = deadEndsRoot.Find(closedNames[i]);
                    if (d != null) d.gameObject.SetActive(true);
                }
            }
        }

        private static bool IsDoorWaitingForCheck(string stateName)
        {
            return string.Equals(stateName, "Wait", StringComparison.Ordinal) ||
                   string.Equals(stateName, "Wait 2", StringComparison.Ordinal) ||
                   string.Equals(stateName, "Hover", StringComparison.Ordinal) ||
                   string.Equals(stateName, "Hover 2", StringComparison.Ordinal) ||
                   string.Equals(stateName, "Wait Security", StringComparison.Ordinal);
        }

        private static void PrimeAdjacentDoorTargetTile(Transform adjacentDoorTf, GameObject newTileGo)
        {
            if (adjacentDoorTf == null || newTileGo == null) return;
            try
            {
                Transform doorCodeTf = adjacentDoorTf.Find("Door Code");
                var dcFsm = doorCodeTf != null ? doorCodeTf.GetComponent<PlayMakerFSM>() : null;
                if (dcFsm?.FsmVariables == null) return;

                var tt = dcFsm.FsmVariables.FindFsmGameObject("TargetTile");
                if (tt != null && tt.Value == null)
                    tt.Value = newTileGo;
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[OasisLogic] PrimeAdjacentDoorTargetTile note: {ex.Message}");
            }
        }

        private static void EnsureAdjacentDoorOpens(Transform adjacentDoorTf, int newTileIdx, GameObject newTileGo)
        {
            if (adjacentDoorTf == null) return;
            try
            {
                Transform doorCodeTf = adjacentDoorTf.Find("Door Code");
                if (doorCodeTf == null || !doorCodeTf.gameObject.activeInHierarchy) return;

                var dcFsm = doorCodeTf.GetComponent<PlayMakerFSM>();
                if (dcFsm == null) return;

                string beforeState = dcFsm.ActiveStateName ?? "";
                if (IsDoorWaitingForCheck(beforeState))
                {
                    // Ensure TargetTile points at our newly occupied Oasis tile so CHECK DOORS 2 recognizes it.
                    if (newTileGo != null && dcFsm.FsmVariables != null)
                        SetFsmGo(dcFsm.FsmVariables, "TargetTile", newTileGo);

                    try { dcFsm.SendEvent("checkdoors"); } catch { }

                    string afterState = dcFsm.ActiveStateName ?? "";
                    if (IsDoorWaitingForCheck(afterState))
                    {
                        // Direct fallback if this door variant doesn't accept checkdoors from its current state:
                        // enter Open z Door (or broadcast Open Sesame directly) and strip clickable draft collider.
                        bool transitioned = false;
                        try
                        {
                            dcFsm.Fsm?.SetState("Open z Door");
                            transitioned = string.Equals(dcFsm.ActiveStateName, "Open z Door", StringComparison.Ordinal);
                        }
                        catch { }

                        if (!transitioned)
                        {
                            var childFsms = doorCodeTf.GetComponentsInChildren<PlayMakerFSM>(true);
                            for (int i = 0; i < childFsms.Length; i++)
                            {
                                if (childFsms[i] != null && childFsms[i] != dcFsm)
                                {
                                    try { childFsms[i].SendEvent("Open Sesame"); } catch { }
                                }
                            }
                            var dcCol = doorCodeTf.GetComponent<Collider>();
                            if (dcCol != null) dcCol.enabled = false;
                            dcFsm.enabled = false;
                        }
                    }

                    ExpansionCore.DebugInfo(
                        $"[OasisLogic] Aligned adjacent door '{adjacentDoorTf.name}' (Tile {newTileIdx}): " +
                        $"state '{beforeState}' -> '{dcFsm.ActiveStateName}'.");
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[OasisLogic] EnsureAdjacentDoorOpens warning: {ex.Message}");
            }
        }

        private void UpdateBlueprintMapTile(Transform tileTf, int tileIndex, PlayMakerFSM engineFsm, int rotSteps)
        {
            try
            {
                Transform mapTile = tileTf.Find($"Map Tile {tileIndex}");
                if (mapTile == null && tileTf.childCount > 0)
                    mapTile = tileTf.GetChild(0);
                if (mapTile == null) return;

                Texture tex = engineFsm?.FsmVariables.FindFsmTexture(DirectionKeys[rotSteps])?.Value
                              ?? engineFsm?.FsmVariables.FindFsmTexture("NORTH")?.Value;

                var mr = mapTile.GetComponent<MeshRenderer>();
                if (mr != null && tex != null)
                {
                    mr.material.mainTexture = tex;
                    mr.enabled = true;
                }

                mapTile.gameObject.SetActive(true);

                // Also update Map Tile FSM's Room Engine & texture variables if present
                var mtFsm = mapTile.GetComponent<PlayMakerFSM>();
                if (mtFsm != null)
                {
                    var mv = mtFsm.FsmVariables;
                    if (engineFsm != null) SetFsmGo(mv, "Room Engine", engineFsm.gameObject);
                    if (tex != null)
                    {
                        SetFsmTex(mv, "North Facing Texture", tex);
                        SetFsmTex(mv, "East Facing Texture", tex);
                        SetFsmTex(mv, "South Facing Texture", tex);
                        SetFsmTex(mv, "West Facing Texture", tex);
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[OasisLogic] UpdateBlueprintMapTile failed for Tile {tileIndex}: {ex.Message}");
            }
        }

        private void NotifyAdjacentExistingDoors(int newCol, int newRank)
        {
            try
            {
                // Ask any already-placed doors bordering our new Oasis tile to re-run their CHECK DOORS 2 pass
                // so a closed Oasis wall cleanly seals an adjacent unopened door into a dead end instead of overlapping!
                GetManorGridOrigin(out float originX, out float originZ);
                Vector3 tileCenter = new Vector3(originX + newCol * 10f, 0f, originZ + newRank * 10f);

                var doorsListGo = GameObject.Find("/__SYSTEM/THE DRAFT/PLAN MANAGEMENT/doorlist");
                var proxy = doorsListGo != null ? doorsListGo.GetComponent<PlayMakerArrayListProxy>() : null;
                var arr = proxy?.arrayList;
                if (arr == null) return;

                for (int i = 0; i < arr.Count; i++)
                {
                    var obj = arr[i];
                    if (obj == null) continue;
                    var go = obj.TryCast<GameObject>();
                    if (go == null || !go.activeInHierarchy) continue;

                    Vector3 delta = go.transform.position - tileCenter;
                    delta.y = 0f;
                    // Doors on the boundary of this tile sit ~5.0–5.7m from the tile center
                    if (delta.sqrMagnitude > 36f) continue;

                    var fsm = go.GetComponent<PlayMakerFSM>();
                    if (fsm != null && IsDoorWaitingForCheck(fsm.ActiveStateName))
                    {
                        try { fsm.SendEvent("checkdoors"); } catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[OasisLogic] NotifyAdjacentExistingDoors note: {ex.Message}");
            }
        }

        private bool[,] BuildManorOccupancyGrid()
        {
            bool[,] occ = new bool[5, 9];
            occ[2, 0] = true; // C1: Entrance Hall (always occupied)
            occ[2, 8] = true; // C9: Antechamber (always occupied)

            // Source 1: Authoritative THE GRID tiles (Tile 1..45)
            if (_theGridGo != null)
            {
                Transform gridT = _theGridGo.transform;
                for (int rank = 0; rank < 9; rank++)
                {
                    for (int col = 0; col < 5; col++)
                    {
                        int tileIdx = rank * 5 + col + 1;
                        Transform tileTf = gridT.Find($"Tile {tileIdx}");
                        if (tileTf == null) continue;

                        var fsm = tileTf.GetComponent<PlayMakerFSM>();
                        string roomName = fsm?.FsmVariables.FindFsmString("TILE ROOM NAME")?.Value;
                        if (!string.IsNullOrWhiteSpace(roomName))
                        {
                            occ[col, rank] = true;
                            continue;
                        }

                        Transform mapTile = tileTf.Find($"Map Tile {tileIdx}");
                        if (mapTile != null && mapTile.gameObject.activeSelf)
                            occ[col, rank] = true;
                    }
                }
            }

            // Source 2: Active rooms in __SYSTEM/Room Spawn Pools/ and GridManager.InstantiatedRoomList
            GetManorGridOrigin(out float originX, out float originZ);

            void MarkTransform(Transform t)
            {
                if (t == null || !t.gameObject.activeInHierarchy) return;
                Vector3 p = t.position;
                if (p.y < -4.0f) return;
                if (IsOuterRoomOasis(t)) return;

                float gx = (p.x - originX) / 10f;
                float gz = (p.z - originZ) / 10f;
                int c = Mathf.RoundToInt(gx);
                int r = Mathf.RoundToInt(gz);
                if (c >= 0 && c < 5 && r >= 0 && r < 9 &&
                    Mathf.Abs(gx - c) <= 0.35f && Mathf.Abs(gz - r) <= 0.35f)
                {
                    occ[c, r] = true;
                }
            }

            var pool = ExpansionSceneCache.GetRoomSpawnPools();
            if (pool != null)
            {
                Transform pt = pool.transform;
                for (int i = 0; i < pt.childCount; i++)
                    MarkTransform(pt.GetChild(i));
            }

            var gm = GridManager.Instance;
            if (gm != null && gm.InstantiatedRoomList != null)
            {
                var list = gm.InstantiatedRoomList;
                for (int i = 0; i < list.Count; i++)
                    if (list[i] != null) MarkTransform(list[i].transform);
            }

            return occ;
        }

        private void SyncHudToOasis(Transform oasisTf)
        {
            try
            {
                if (oasisTf == null) return;
                GetManorGridOrigin(out float originX, out float originZ);
                float gx = (oasisTf.position.x - originX) / 10f;
                float gz = (oasisTf.position.z - originZ) / 10f;
                int col = Mathf.RoundToInt(gx);
                int rank = Mathf.RoundToInt(gz);
                bool inManor = col >= 0 && col < 5 && rank >= 0 && rank < 9 &&
                               Mathf.Abs(gx - col) <= 0.35f && Mathf.Abs(gz - rank) <= 0.35f;

                if (inManor)
                {
                    EnsureGridAndDraftRefs();
                    int tileIdx = rank * 5 + col + 1;
                    if (_gridDataFsm != null)
                    {
                        SetFsmInt(_gridDataFsm.FsmVariables, "Current Tile", tileIdx);
                        SetFsmInt(_gridDataFsm.FsmVariables, "Current Rank", rank + 1);
                    }
                }

                // Update bottom-right room HUD label to "Oasis" (vanilla Title Case) cleanly
                var roomTextGo = GameObject.Find("/__SYSTEM/HUD/Room Text");
                if (roomTextGo != null)
                {
                    var tmp = roomTextGo.GetComponent<TextMeshPro>();
                    if (tmp != null) tmp.text = "Oasis";
                    var fsm = roomTextGo.GetComponent<PlayMakerFSM>();
                    if (fsm != null) SetFsmStr(fsm.FsmVariables, "Current Room", "Oasis");
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[OasisLogic] SyncHudToOasis note: {ex.Message}");
            }
        }

        // --------------------------------------------------------------------
        // Consistent Persistent Oasis Cycle & Visual Shimmer Rig Discovery
        // --------------------------------------------------------------------

        private void SyncOasisCycleAndVisuals(bool force)
        {
            var gm = GridManager.Instance;
            int instCount = gm != null && gm.InstantiatedRoomList != null ? gm.InstantiatedRoomList.Count : 0;
            var pool = ExpansionSceneCache.GetRoomSpawnPools();
            int poolCount = pool != null ? pool.transform.childCount : 0;

            if (!force && instCount == _lastCheckedRoomCount && poolCount == _lastCheckedPoolChildren)
                return;

            _lastCheckedRoomCount = instCount;
            _lastCheckedPoolChildren = poolCount;

            _activeOasisMap.Clear();

            void InspectTransform(Transform t)
            {
                if (t == null || !t.gameObject.activeInHierarchy) return;
                if (t.position.y < -50f) return;
                if (!IsOasisRoomName(t.name)) return;

                int id = t.GetInstanceID();
                if (!_activeOasisMap.ContainsKey(id))
                    _activeOasisMap[id] = t;
            }

            if (pool != null)
            {
                Transform pt = pool.transform;
                for (int i = 0; i < pt.childCount; i++)
                {
                    Transform child = pt.GetChild(i);
                    if (child == null) continue;
                    InspectTransform(child);

                    if (!IsOasisRoomName(child.name) && child.childCount > 0 &&
                        child.name.IndexOf("Pool", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        for (int j = 0; j < child.childCount; j++)
                            InspectTransform(child.GetChild(j));
                    }
                }
            }

            if (gm != null && gm.InstantiatedRoomList != null)
            {
                var rooms = gm.InstantiatedRoomList;
                for (int i = 0; i < rooms.Count; i++)
                {
                    var r = rooms[i];
                    if (r != null) InspectTransform(r.transform);
                }
            }

            // Also scan /Standalone Rooms (depth 2) in case an Outer Room Oasis is parented under Standalone Rooms
            var standaloneGo = BluePrinceFramework.Scene.GameSceneCache.FindTopLevelSceneObject("Standalone Rooms");
            if (standaloneGo != null)
            {
                Transform st = standaloneGo.transform;
                for (int i = 0; i < st.childCount; i++)
                {
                    Transform ch = st.GetChild(i);
                    if (ch == null) continue;
                    InspectTransform(ch);
                    for (int j = 0; j < ch.childCount; j++)
                        InspectTransform(ch.GetChild(j));
                }
            }

            // 1. Prune any Oasis IDs that are no longer active OR are a drained Outer Room Oasis during Pink Drought
            //    (drained Outer Room Oasis has no water, so indoor mirage dives must never warp to it!)
            for (int i = _oasisCycleIds.Count - 1; i >= 0; i--)
            {
                if (!_activeOasisMap.TryGetValue(_oasisCycleIds[i], out var t) || t == null || IsDrainedOuterOasis(t))
                    _oasisCycleIds.RemoveAt(i);
            }

            // 2. Append newly discovered wet Oases to the END of the cycle so existing links (1->2->3) never break!
            _newCycleIdsScratch.Clear();
            foreach (var kv in _activeOasisMap)
            {
                if (IsDrainedOuterOasis(kv.Value)) continue;
                if (!_oasisCycleIds.Contains(kv.Key))
                    _newCycleIdsScratch.Add(kv.Key);
            }

            if (_newCycleIdsScratch.Count > 1)
                _newCycleIdsScratch.Sort();

            for (int i = 0; i < _newCycleIdsScratch.Count; i++)
            {
                int newId = _newCycleIdsScratch[i];
                _oasisCycleIds.Add(newId);
            }

            // 3. Attach shimmering water + mirage motes to any newly seen active Oasis
            foreach (var kv in _activeOasisMap)
            {
                if (!_visualRigs.ContainsKey(kv.Key))
                    EnsureVisualRig(kv.Value);
            }
        }

        // --------------------------------------------------------------------
        // Oasis Atmospheric Visuals (Mirage Water Shimmer + Pool Caustic Pulse + Motes)
        // --------------------------------------------------------------------

        private void EnsureVisualRig(Transform oasisTf)
        {
            if (oasisTf == null) return;
            int id = oasisTf.GetInstanceID();
            if (_visualRigs.ContainsKey(id)) return;

            var rig = new OasisVisualRig
            {
                RoomTransform = oasisTf,
                PhaseOffset = (Math.Abs(id) % 360) * 0.01745f
            };

            try
            {
                var cullable = oasisTf.Find("_CULLABLE") ?? oasisTf;

                // 1. Locate the mirage_water material on Custom mirage_pool and upgrade it to Blue Prince's
                //    native animated StylizedWaterOld shader (falling back cleanly to UV shimmer if not yet loaded)
                Transform poolPart = cullable.Find("Custom mirage_pool");
                if (poolPart != null)
                {
                    var mr = poolPart.GetComponent<MeshRenderer>();
                    if (mr != null)
                    {
                        rig.PoolRenderer = mr;
                        if (!TryUpgradePoolWaterMaterial(mr, rig))
                        {
                            var mats = mr.materials;
                            for (int i = 0; i < mats.Length; i++)
                            {
                                var m = mats[i];
                                if (m != null && m.name != null &&
                                    m.name.IndexOf("mirage_water", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    rig.WaterMaterial = m;
                                    break;
                                }
                            }
                        }
                    }
                }

                // 1b. Attach flowing translucent turtle streams, ballistic droplets, soft splashes & expanding pool ripples
                rig.WaterFxRoot = EnsureTurtleWaterFx(cullable, rig);
                if (rig.WaterFxRoot != null && IsDrainedOuterOasis(oasisTf))
                    rig.WaterFxRoot.SetActive(false);

                // 2. Locate the turquoise pool-caustic point light (local pos ~(0, 1.75, 0.2)) for gentle caustic breathing
                var lights = cullable.GetComponentsInChildren<Light>(true);
                for (int i = 0; i < lights.Length; i++)
                {
                    var l = lights[i];
                    if (l == null || l.type != LightType.Point) continue;
                    // Identify the turquoise accent light (G & B higher than R)
                    if (l.color.b > l.color.r + 0.08f && l.color.g > l.color.r + 0.08f)
                    {
                        rig.PoolGlowLight = l;
                        rig.BaseLightIntensity = l.intensity;
                        break;
                    }
                }

                // 3. Attach delicate rising aqua / rose-gold mirage shimmer motes right over the water surface
                Transform existingMotes = cullable.Find("CotR_OasisMirageMotes");
                if (existingMotes == null)
                {
                    rig.MistParticles = CreateMirageMotes(cullable);
                }
                else
                {
                    rig.MistParticles = existingMotes.GetComponent<ParticleSystem>();
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[OasisLogic] EnsureVisualRig note: {ex.Message}");
            }

            _visualRigs[id] = rig;
        }

        private static ParticleSystem CreateMirageMotes(Transform parent)
        {
            var go = new GameObject("CotR_OasisMirageMotes");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(PoolCenterLocal.x, PoolCenterLocal.y + 0.08f, PoolCenterLocal.z);
            go.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f); // Emit gently upward (+Y)

            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = ps.main;
            main.loop = true;
            main.playOnAwake = true;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.startLifetime = CurveRange(main.startLifetime, 2.6f, 4.4f);
            main.startSpeed = CurveRange(main.startSpeed, 0.10f, 0.24f);
            main.startSize = CurveRange(main.startSize, 0.035f, 0.085f);
            main.startColor = GradRange(
                main.startColor,
                new Color(0.56f, 0.94f, 0.90f, 0.55f),  // luminous turquoise mist
                new Color(0.98f, 0.80f, 0.86f, 0.45f)); // soft Verra rose-gold glint
            main.maxParticles = 32;

            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = CurveConst(emission.rateOverTime, 7.0f);

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Circle;
            shape.radius = 1.05f;

            var vel = ps.velocityOverLifetime;
            vel.enabled = true;
            vel.x = CurveRange(vel.x, -0.04f, 0.04f);
            vel.y = CurveRange(vel.y, -0.04f, 0.04f);
            vel.z = CurveRange(vel.z, 0.06f, 0.14f);

            var colOverLife = ps.colorOverLifetime;
            colOverLife.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[]
                {
                    new GradientColorKey(new Color(0.65f, 0.96f, 0.93f), 0f),
                    new GradientColorKey(new Color(0.98f, 0.86f, 0.82f), 1f)
                },
                new[]
                {
                    new GradientAlphaKey(0f, 0f),
                    new GradientAlphaKey(0.65f, 0.22f),
                    new GradientAlphaKey(0.45f, 0.72f),
                    new GradientAlphaKey(0f, 1f)
                });
            colOverLife.color = new ParticleSystem.MinMaxGradient(grad);

            var rend = go.GetComponent<ParticleSystemRenderer>();
            if (rend != null)
            {
                rend.sharedMaterial = EnsureMoteMaterial();
                rend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                rend.receiveShadows = false;
            }

            ps.Play();
            return ps;
        }

        private static ParticleSystem.MinMaxCurve CurveConst(ParticleSystem.MinMaxCurve c, float val)
        {
            c.mode = ParticleSystemCurveMode.Constant;
            c.constant = val;
            return c;
        }

        private static ParticleSystem.MinMaxCurve CurveRange(ParticleSystem.MinMaxCurve c, float min, float max)
        {
            c.mode = ParticleSystemCurveMode.TwoConstants;
            c.constantMin = min;
            c.constantMax = max;
            return c;
        }

        private static ParticleSystem.MinMaxGradient GradRange(ParticleSystem.MinMaxGradient g, Color min, Color max)
        {
            g.mode = ParticleSystemGradientMode.TwoColors;
            g.colorMin = min;
            g.colorMax = max;
            return g;
        }

        private static Material EnsureMoteMaterial()
        {
            if (_moteMat != null) return _moteMat;

            if (_softMoteTex == null)
            {
                const int sz = 32;
                _softMoteTex = new Texture2D(sz, sz, TextureFormat.RGBA32, false);
                _softMoteTex.hideFlags = HideFlags.DontUnloadUnusedAsset;
                var px = new Color[sz * sz];
                float half = (sz - 1) * 0.5f;
                for (int y = 0; y < sz; y++)
                {
                    for (int x = 0; x < sz; x++)
                    {
                        float dx = (x - half) / half;
                        float dy = (y - half) / half;
                        float d = Mathf.Sqrt(dx * dx + dy * dy);
                        float a = Mathf.Clamp01(1f - d);
                        a = a * a * (3f - 2f * a);
                        px[y * sz + x] = new Color(1f, 1f, 1f, a);
                    }
                }
                _softMoteTex.SetPixels(px);
                _softMoteTex.Apply();
            }

            Shader sh = Shader.Find("Legacy Shaders/Particles/Additive")
                        ?? Shader.Find("Sprites/Default")
                        ?? Shader.Find("Unlit/Transparent");
            _moteMat = new Material(sh) { name = "CotR_OasisMirageMoteMat" };
            _moteMat.mainTexture = _softMoteTex;
            _moteMat.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return _moteMat;
        }

        private void TickVisualRigs(float now)
        {
            _deadRigIds.Clear();
            bool anyWetActive = false;

            foreach (var kv in _visualRigs)
            {
                var rig = kv.Value;
                if (rig == null || rig.RoomTransform == null)
                {
                    _deadRigIds.Add(kv.Key);
                    continue;
                }

                if (!rig.RoomTransform.gameObject.activeInHierarchy) continue;

                // Skip water shimmer, streams & turquoise caustic breathing when this Outer Room Oasis is drained dry
                if (IsDrainedOuterOasis(rig.RoomTransform))
                {
                    if (rig.WaterFxRoot != null && rig.WaterFxRoot.activeSelf)
                        rig.WaterFxRoot.SetActive(false);
                    continue;
                }

                anyWetActive = true;
                if (rig.WaterFxRoot != null && !rig.WaterFxRoot.activeSelf)
                    rig.WaterFxRoot.SetActive(true);

                // If pool water wasn't upgraded on initial rig setup (e.g. before Terrain streamed), retry throttled
                if (!rig.UsingStylizedPoolShader && rig.PoolRenderer != null)
                {
                    TryUpgradePoolWaterMaterial(rig.PoolRenderer, rig);
                }

                float t = now + rig.PhaseOffset;

                // Fallback gentle UV shimmer if StylizedWaterOld isn't active on this pool
                if (!rig.UsingStylizedPoolShader && rig.WaterMaterial != null && rig.WaterMaterial.HasProperty("_ColorTex"))
                {
                    float ox = Mathf.Sin(t * 0.42f) * 0.022f + Mathf.Cos(t * 0.19f) * 0.014f;
                    float oy = Mathf.Cos(t * 0.36f) * 0.022f + Mathf.Sin(t * 0.23f) * 0.014f;
                    rig.WaterMaterial.SetTextureOffset("_ColorTex", new Vector2(ox, oy));
                }

                // Soft turquoise caustic pulse on pool light
                if (rig.PoolGlowLight != null && rig.BaseLightIntensity > 0.001f)
                {
                    float pulse = 1f + 0.22f * Mathf.Sin(t * 1.65f) + 0.08f * Mathf.Sin(t * 3.1f);
                    rig.PoolGlowLight.intensity = rig.BaseLightIntensity * pulse;
                }

                // Animate gently expanding concentric ripples & splash foam collars for all 4 fountain turtles
                TickRigRipplesAndFoam(rig, now);
            }

            if (anyWetActive)
            {
                TickTurtleStreamMaterials(now);
            }

            for (int i = 0; i < _deadRigIds.Count; i++)
                _visualRigs.Remove(_deadRigIds[i]);
        }

        // --------------------------------------------------------------------
        // Vanilla Water Splash & IL2CPP-Safe Submersion Audio Attenuation
        // --------------------------------------------------------------------

        private static void EnsureSfxSource()
        {
            if (_sfxSource == null)
            {
                var go = new GameObject("CotR_OasisWaterAudio");
                Object.DontDestroyOnLoad(go);
                _sfxSource = go.AddComponent<AudioSource>();
                _sfxSource.playOnAwake = false;
                _sfxSource.spatialBlend = 0f;
                _sfxSource.pitch = 1.0f;
                _sfxSource.volume = 1.0f;
                World.ExpansionAudioService.BindMixerGroup(_sfxSource, World.MixerBus.BackgroundFx);
            }
            else if (_sfxSource.outputAudioMixerGroup == null)
            {
                World.ExpansionAudioService.BindMixerGroup(_sfxSource, World.MixerBus.BackgroundFx);
            }
        }

        private static void SetDiveLowPass(float cutoffHz)
        {
            // AudioLowPassFilter is stripped in Blue Prince's IL2CPP build; emulate underwater
            // submersion dampening via smooth pitch & volume attenuation instead.
            EnsureSfxSource();
            if (_sfxSource != null)
            {
                float clamped = Mathf.Clamp(cutoffHz, 420f, 22000f);
                float submergeT = Mathf.Clamp01((22000f - clamped) / (22000f - 420f));
                _sfxSource.pitch = Mathf.Lerp(1.0f, 0.72f, submergeT);
                _sfxSource.volume = Mathf.Lerp(1.0f, 0.58f, submergeT);
            }
        }

        private static void PlayVanillaWaterSfx(string clipName, float volume)
        {
            var clip = World.ExpansionAudioService.GetClip(clipName);
            if (clip != null) PlaySfx(clip, volume);
        }

        private static void PlaySfx(AudioClip clip, float volume)
        {
            if (clip == null) return;
            try
            {
                EnsureSfxSource();
                _sfxSource.PlayOneShot(clip, volume);
                World.ExpansionAudioService.RecordOneShot(clip, _sfxSource.pitch, World.MixerBus.BackgroundFx, "2D");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[OasisLogic] PlaySfx error: {ex.Message}");
            }
        }

        // --------------------------------------------------------------------
        // Helpers
        // --------------------------------------------------------------------

        private void EnsureGridAndDraftRefs()
        {
            if (_theGridGo == null)
            {
                _theGridGo = GameObject.Find("/__SYSTEM/THE GRID");
                if (_theGridGo != null)
                {
                    var fsms = _theGridGo.GetComponents<PlayMakerFSM>();
                    for (int i = 0; i < fsms.Length; i++)
                    {
                        if (fsms[i] != null && (fsms[i].FsmName == "GRID DATA" || fsms[i].FsmVariables.FindFsmInt("Target Tile") != null))
                        {
                            _gridDataFsm = fsms[i];
                            break;
                        }
                    }
                }
            }

            if (_planManagementFsm == null)
            {
                var pmGo = GameObject.Find("/__SYSTEM/THE DRAFT/PLAN MANAGEMENT");
                if (pmGo != null)
                    _planManagementFsm = pmGo.GetComponent<PlayMakerFSM>();
            }

            if (_roomEnginesRoot == null)
            {
                var engGo = ExpansionSceneCache.GetRoomEngines();
                if (engGo != null) _roomEnginesRoot = engGo.transform;
            }
        }

        private static void GetManorGridOrigin(out float originX, out float originZ)
        {
            originX = 15f;
            originZ = 15f;
            var entrance = ExpansionSceneCache.GetEntranceHall();
            if (entrance != null)
            {
                originX = entrance.transform.position.x - 20f;
                originZ = entrance.transform.position.z;
            }
        }

        private static bool IsOasisRoomName(string name)
        {
            string upper = BluePrinceRooms.CustomRoom.StripTemplatePrefix(name).ToUpperInvariant();
            if (upper == "OASIS") return true;
            if (upper.StartsWith("OASIS(", StringComparison.Ordinal)) return true;
            if (upper.StartsWith("OASIS ", StringComparison.Ordinal)) return true;
            return false;
        }

        private static float ProbeFloorY(Vector3 worldPos, float fallbackY)
        {
            Vector3 start = new Vector3(worldPos.x, fallbackY + 1.5f, worldPos.z);
            if (Physics.Raycast(start, Vector3.down, out RaycastHit hit, 3.5f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                return hit.point.y;
            return fallbackY;
        }

        private static float ComputePlayerStandingOffset(CharacterController cc)
        {
            if (cc == null) return 1.02f;
            return (cc.height * 0.5f) - cc.center.y + Mathf.Max(cc.skinWidth, 0.01f);
        }

        private static float SmoothStep01(float x)
        {
            float c = Mathf.Clamp01(x);
            return c * c * (3f - 2f * c);
        }

        /// <summary>
        /// Evaluates the vertical offset (above flat room floor standing height) as the player walks
        /// out of the Oasis basin along local -Z:
        ///   -0.45 .. -1.12: stepping up from submerged basin floor (+0.16m) onto coping rim (+0.38m)
        ///   -1.12 .. -1.38: stepping down onto Tier 2 sandstone stair tread (+0.26m)
        ///   -1.38 .. -1.60: stepping down onto Tier 1 sandstone stair tread (+0.12m)
        ///   -1.60 .. -2.62: stepping down onto flat sandstone floor (0.00m) and finishing stride
        /// </summary>
        private static float EvaluateExitStairOffset(float zLocal, float phaseU)
        {
            float baseH;
            if (zLocal >= -1.12f)
            {
                float t = SmoothStep01((PoolWadeEdgeLocalZ - zLocal) / (PoolWadeEdgeLocalZ - (-1.12f)));
                baseH = Mathf.Lerp(0.16f, 0.38f, t);
            }
            else if (zLocal >= -1.38f)
            {
                float t = SmoothStep01((-1.14f - zLocal) / 0.18f);
                baseH = Mathf.Lerp(0.38f, 0.26f, t);
            }
            else if (zLocal >= -1.60f)
            {
                float t = SmoothStep01((-1.39f - zLocal) / 0.15f);
                baseH = Mathf.Lerp(0.26f, 0.12f, t);
            }
            else
            {
                float t = SmoothStep01((-1.61f - zLocal) / 0.18f);
                baseH = Mathf.Lerp(0.12f, 0.00f, t);
            }

            float bobEnv = SmoothStep01(phaseU / 0.12f) * (1f - SmoothStep01((phaseU - 0.78f) / 0.20f));
            float bob = Mathf.Sin(phaseU * Mathf.PI * 7.0f) * 0.020f * bobEnv;
            return baseH + bob;
        }

        private static float NormalizeSignedAngle(float deg)
        {
            float a = deg % 360f;
            if (a > 180f) a -= 360f;
            if (a < -180f) a += 360f;
            return a;
        }

        private static void SetFsmGo(FsmVariables vars, string name, GameObject val)
        {
            var v = vars?.FindFsmGameObject(name);
            if (v != null) v.Value = val;
        }

        private static void SetFsmStr(FsmVariables vars, string name, string val)
        {
            var v = vars?.FindFsmString(name);
            if (v != null) v.Value = val;
        }

        private static void SetFsmInt(FsmVariables vars, string name, int val)
        {
            var v = vars?.FindFsmInt(name);
            if (v != null) v.Value = val;
        }

        private static void SetFsmFloat(FsmVariables vars, string name, float val)
        {
            var v = vars?.FindFsmFloat(name);
            if (v != null) v.Value = val;
        }

        private static void SetFsmBool(FsmVariables vars, string name, bool val)
        {
            var v = vars?.FindFsmBool(name);
            if (v != null) v.Value = val;
        }

        private static void SetFsmTex(FsmVariables vars, string name, Texture val)
        {
            var v = vars?.FindFsmTexture(name);
            if (v != null) v.Value = val;
        }

        // --------------------------------------------------------------------
        // Live Verification Helpers (callable via debug tooling execute_csharp)
        // --------------------------------------------------------------------

        public static bool IsOuterRoomOasis(Transform t)
        {
            if (t == null) return false;
            Vector3 p = t.position;
            // Matches both /Standalone Rooms/Standard Room Spwn (-39.16, -2.34, 13.82) and /Standalone Rooms (-35.62, -1.38, 11.37),
            // completely disjoint from the 5x9 Manor grid (X >= 10).
            return p.x <= -26.0f && p.x >= -48.0f && p.z >= 2.0f && p.z <= 22.0f;
        }

        private static bool IsDrainedOuterOasis(Transform t)
        {
            return IsOuterRoomOasis(t) &&
                   (WeatherAndGroundsController.IsWestRiverEvaporated || World.WestSpringCisternController.IsOuterOasisDrained);
        }

        public static Transform GetOuterRoomOasisTransform()
        {
            var inst = _instance;
            if (inst == null) return null;
            foreach (var kv in inst._activeOasisMap)
            {
                if (kv.Value != null && kv.Value.gameObject.activeInHierarchy && IsOuterRoomOasis(kv.Value))
                    return kv.Value;
            }
            return null;
        }

#if DEBUG
        public static void DebugSetForceFallbackOnly(bool enabled)
        {
            _debugForceFallbackOnly = enabled;
        }

        public static string DebugInspectFallbackCandidates()
        {
            if (_instance == null) return "no_instance";
            _instance.EnsureGridAndDraftRefs();
            bool[,] occ = _instance.BuildManorOccupancyGrid();
            Transform[,] grid = _instance.BuildManorRoomGrid();
            var list = _instance.CollectExistingDoorwayFallbackSlots(occ, grid);
            string[] dirNames = { "N", "E", "S", "W" };
            var parts = new List<string>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                var item = list[i];
                var dParts = new List<string>(item.dirs.Count);
                for (int j = 0; j < item.dirs.Count; j++)
                {
                    var d = item.dirs[j];
                    string doorName = d.doorTf != null ? d.doorTf.name : "open-arch";
                    dParts.Add($"{dirNames[d.dir]}({doorName})");
                }
                parts.Add($"{(char)('A' + item.col)}{item.rank + 1}:[{string.Join(",", dParts)}]");
            }
            return $"count={list.Count} | {string.Join(" ; ", parts)}";
        }

        public static void DebugSyncCycle()
        {
            _instance?.SyncOasisCycleAndVisuals(force: true);
        }

        public static string DebugInspectOasisState()
        {
            if (_instance == null) return "no_instance";
            _instance.SyncOasisCycleAndVisuals(force: true);
            GetManorGridOrigin(out float ox, out float oz);

            var parts = new List<string>(_instance._oasisCycleIds.Count + 2);
            parts.Add($"phase={_instance._phase}");
            parts.Add($"count={_instance._oasisCycleIds.Count}");
            for (int i = 0; i < _instance._oasisCycleIds.Count; i++)
            {
                int id = _instance._oasisCycleIds[i];
                if (_instance._activeOasisMap.TryGetValue(id, out var t) && t != null)
                {
                    int col = Mathf.RoundToInt((t.position.x - ox) / 10f);
                    int rank = Mathf.RoundToInt((t.position.z - oz) / 10f);
                    string coord = (col >= 0 && col < 5 && rank >= 0 && rank < 9)
                        ? $"{(char)('A' + col)}{rank + 1}"
                        : $"({t.position.x:0.0},{t.position.z:0.0})";
                    float yaw = ((Mathf.RoundToInt(t.eulerAngles.y) % 360) + 360) % 360;
                    parts.Add($"#{i + 1}:{coord}[id={id},yaw={yaw}]");
                }
            }
            return string.Join(" | ", parts);
        }

        public static string DebugTriggerCurrentOasisDive()
        {
            if (_instance == null) return "no_instance";
            var player = ExpansionSceneCache.GetPlayerObject();
            if (player == null) return "no_player";

            _instance.SyncOasisCycleAndVisuals(force: true);
            Transform nearest = null;
            float bestDist = float.MaxValue;
            foreach (var kv in _instance._activeOasisMap)
            {
                if (kv.Value == null) continue;
                float d = Vector3.Distance(player.transform.position, kv.Value.position);
                if (d < bestDist)
                {
                    bestDist = d;
                    nearest = kv.Value;
                }
            }
            if (nearest == null || bestDist > 8.0f)
                return $"not_in_oasis(bestDist={bestDist:0.0})";

            _instance.StartPoolDive(nearest, player);
            return $"started_dive_in_{nearest.name}";
        }
#endif
    }
}
