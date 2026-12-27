using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using BluePrinceRooms;
using Il2Cpp;
using UnityEngine;
using UnityEngine.Rendering;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// East Garden Hedge Maze — Solution 3 (Mary's Marigold Path) reward sequence & persistent letter.
    ///
    /// When the player reaches the 8th Marigold (Purple, dead-end cell (2,3) at X=66.60, Z=39.45):
    ///   1. Smoothly turns 180 deg South to frame the straight 12.25m hedge corridor to entrance S2.
    ///   2. A large custom Mute Swan statue (adapted from the Nursery goose) awkwardly waddles straight
    ///      down the corridor carrying a sealed violet-waxed envelope in its beak.
    ///   3. Stops deadpan in front of Simon, tips awkwardly forward, drops the letter onto the ground,
    ///      rocks upright, and awkwardly waddles backwards toward S2 before fading to black.
    ///   4. On fade-in, the Swan is gone and only the sealed letter remains — permanently re-readable
    ///      in Blue Prince's native 3D `/UI OVERLAY CAM/UI Documents` viewer across all future days.
    /// </summary>
    public sealed class EastGardenMaryRewardController : IExpansionModule
    {
        public string Name => "East Garden Mary Reward";
        public int Priority => 64;

        private const string SwanObjRes = "BluePrinceExpansion.Props.east_maze_swan.obj";
        private const string LetterObjRes = "BluePrinceExpansion.Props.east_maze_mary_letter.obj";
        private const string MaryLetterDocName = "CotR_EastGarden_MaryLetter - doc";
        private const string MenuLockOwner = "EastGardenMaryReward.Cutscene";

        // Exact cell (2,3) corridor center & entrance S2 coordinates (matching EastGardenHedgeMazeController 1:1)
        // Maze South wall is at Z=27.20 (south face Z=26.99); SouthLamp_E is at (68.60, 25.80).
        // Starting at X=68.15, Z=26.05 hides the Swan 100% behind the East hedge pier before walking left-to-right into S2.
        private const float CorridorX = 66.60f;
        private const float PlayerAlcoveZ = 39.45f;
        private const float SwanSideStartX = 68.15f;
        private const float SwanStartZ = 26.05f;
        private const float SwanStopZ = 36.75f;
        private const float LetterRestZ = 37.82f;
        private const float LetterRestY = 0.025f;

        // Exact beak tip in local Swan OBJ space (from Blender build log: (-0.026, 1.635, 0.554))
        private static readonly Vector3 BeakHoldLocalPos = new Vector3(-0.024f, 1.605f, 0.625f);
        private static readonly Vector3 BeakHoldLocalEuler = new Vector3(24f, 0f, 6f);

        private enum CutscenePhase
        {
            Idle,
            TurnToEntrance,
            EmptyPause,
            SideEnterAndTurn,
            WaddleApproach,
            PauseAndDrop,
            WaddleRetreatAndFade,
            BlackHold,
            FadeIn
        }

        // Pure managed OBJ parse payload (ZERO UnityEngine / Il2Cpp calls on Task.Run threads!)
        private sealed class RawMeshPayload
        {
            public float[] Verts;
            public float[] Normals;
            public float[] Uv1;
            public int[][] SubTris;
            public List<string> Groups;
            public float[] HullVerts;
            public int[] HullTris;
        }

        private sealed class UploadedMesh
        {
            public Mesh MainMesh;
            public Mesh HullMesh;
            public List<string> Groups;
        }

        private sealed class RewardParseBundle
        {
            public RawMeshPayload Swan;
            public RawMeshPayload Letter;
        }

        private static EastGardenMaryRewardController _instance;

        // Cross-day persistent GPU caches (loaded & uploaded once per process)
        private static Task<RewardParseBundle> _parseTask;
        private static UploadedMesh _cachedSwan;
        private static UploadedMesh _cachedLetter;
        private static Material _cachedBequestMaster;
        private static Material _cachedOutlineMat;
        private static readonly Dictionary<string, Material> _matCache = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);

        // Per-day scene objects
        private GameObject _root;
        private GameObject _swanGo;
        private GameObject _letterPropGo;
        private BoxCollider _letterCollider;
        private bool _letterRegisteredToday;
        private bool _uiDocBuiltToday;
        private bool _parseQueuedToday;
        private float _parseReadyTime;
        private float _nextPersistentCheckAt;

        // Cutscene runtime state
        private CutscenePhase _phase = CutscenePhase.Idle;
        public static bool IsSequenceActive => _instance != null && (_instance._phase != CutscenePhase.Idle || _instance._pendingTrigger);
        private float _phaseElapsed;
        private bool _pendingTrigger;
        private bool _pendingForceReplay;
        private bool _isReplayRun;
        private FirstPersonController _frozenFps;
        private CharacterController _playerCc;
        private bool _wasFpsEnabled;
        private bool _savedCanMove;
        private bool _savedCanRotate;
        private Transform _playerTf;
        private Transform _camTf;
        private Camera _playerCam;
        private float _savedFov = 60f;
        private bool _hasSavedFov;
        private Camera _hudOverlayCam;
        private bool _savedHudCamEnabled;
        private bool _hudHiddenByCutscene;
        private bool _musicDippedForDrop;
        private Vector3 _turnStartPos;
        private Vector3 _turnTargetPos;
        private Quaternion _turnStartPlayerRot;
        private Quaternion _turnTargetPlayerRot;
        private Quaternion _turnStartCamRot;
        private Quaternion _turnTargetCamRot;

        // Waddle step audio & letter drop state
        private int _lastWaddleStepIdx;
        private bool _playedIntroThud1;
        private bool _playedIntroThud2;
        private bool _playedPivotThud1;
        private bool _playedPivotThud2;
        private bool _letterReleased;
        private bool _playedSettleThud;
        private float _dropElapsed;
        private Vector3 _dropStartWorldPos;
        private Quaternion _dropStartWorldRot;
        private Vector3 _dropEndWorldPos;
        private Quaternion _dropEndWorldRot;

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
#if DEBUG
            DebugTools.DebugInspectorRegistry.RegisterDocument(
                "Mary's Letter (East Garden)",
                MaryLetterDocName,
                DebugOpenLetter,
                order: 170,
                sourceFile: "EastGardenMaryRewardController.cs",
                sourceMethod: "EnsureNativeLetterDocumentBuilt");
#endif
        }

        public void OnNewDay(int dayNumber)
        {
            try
            {
                AbortCutscene(restoreControl: false);

                if (_root != null) Object.Destroy(_root);
                _root = null;
                _swanGo = null;
                _letterPropGo = null;
                _letterCollider = null;
                _letterRegisteredToday = false;
                _uiDocBuiltToday = false;
                _pendingTrigger = false;
                _pendingForceReplay = false;
                _hudOverlayCam = null;
                _hudHiddenByCutscene = false;
                _musicDippedForDrop = false;
                _parseQueuedToday = false;
                _parseReadyTime = Time.unscaledTime + 2.15f;
                _nextPersistentCheckAt = Time.unscaledTime + 2.35f;
                EnsureNativeMaterialsCached();
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[EastGardenMaryReward] OnNewDay error: {ex.Message}");
            }
        }

        public void OnUpdate()
        {
            if (GridManager.Instance == null) return;

            float now = Time.unscaledTime;

            try
            {
                // 1. Active cutscene tick (priority path)
                if (_phase != CutscenePhase.Idle)
                {
                    TickCutscene();
                    return;
                }

                // 2. Pending cutscene trigger waiting for background OBJ parse / materials
                if (_pendingTrigger)
                {
                    EnsureParseStarted();
                    if (TryEnsureAssetsReady())
                    {
                        bool force = _pendingForceReplay;
                        _pendingTrigger = false;
                        _pendingForceReplay = false;
                        BeginCutscene(force);
                    }
                    return;
                }

                // 3. Fast early-out unless Mary's Path was already completed on this save and letter isn't spawned yet
                if (!ExpansionSaveState.Current.EastGardenMaryPathCompleted || _letterRegisteredToday)
                    return;

                if (!_parseQueuedToday && now >= _parseReadyTime)
                {
                    _parseQueuedToday = true;
                    EnsureParseStarted();
                }

                if (now >= _nextPersistentCheckAt)
                {
                    _nextPersistentCheckAt = now + 0.55f;
                    if (TryEnsureAssetsReady())
                        EnsureRestingLetterSpawnedAndRegistered();
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[EastGardenMaryReward] OnUpdate error: {ex.Message}");
            }
        }


        // ====================================================================
        // Public Triggers & Debug Helpers
        // ====================================================================

        /// <summary>
        /// Called by EastGardenHedgeMazeController when the player completes Solution 3 (8/8 Marigolds).
        /// Plays the Swan cutscene once per save; on repeat completions simply guarantees the letter is present.
        /// </summary>
        public static bool TryTriggerMaryPathCutscene(bool forceReplay = false)
        {
            var inst = _instance;
            if (inst == null) return false;
            if (inst._phase != CutscenePhase.Idle) return false;

            if (ExpansionSaveState.Current.EastGardenMaryPathCompleted && !forceReplay)
            {
                EnsureParseStarted();
                if (inst.TryEnsureAssetsReady())
                    inst.EnsureRestingLetterSpawnedAndRegistered();
                return false;
            }

            EnsureParseStarted();
            if (inst.TryEnsureAssetsReady())
            {
                inst.BeginCutscene(forceReplay);
                return true;
            }

            inst._pendingTrigger = true;
            inst._pendingForceReplay = forceReplay;
            return true;
        }

#if DEBUG
        public static void DebugWarpAndPlayCutscene()
        {
            var inst = _instance;
            if (inst == null) return;

            EastGardenPergolaController.SetUnlockedState(true, persistSave: false);
            BluePrinceFramework.Player.PlayerControlService.EnsureSurfaceWorldReady();

            // Warp player cleanly into cell (2,3) facing North toward the Purple Marigolds
            var player = ExpansionSceneCache.GetPlayerObject();
            if (player != null)
            {
                var fpc = player.GetComponent<FirstPersonController>();
                var cc = player.GetComponent<CharacterController>();
                if (fpc != null) fpc.enabled = false;
                if (cc != null) cc.enabled = false;

                player.transform.position = new Vector3(CorridorX, 1.05f, PlayerAlcoveZ);
                player.transform.rotation = Quaternion.Euler(0f, 0f, 0f);
                var cam = ResolvePlayerCamera(player);
                if (cam != null)
                {
                    cam.transform.localRotation = Quaternion.Euler(8f, 0f, 0f);
                    if (fpc != null)
                    {
                        try { fpc.m_MouseLook?.Init(player.transform, cam.transform); }
                        catch { /* ignore */ }
                    }
                }

                if (cc != null) cc.enabled = true;
                if (fpc != null) fpc.enabled = true;
            }

            // Ensure Mary's music cue is playing gently underneath
            ExpansionAudioService.PlayVanillaGroup("Departure", fadeIn: 2.5f, oncePerDay: false, targetVolume: 0.28f);
            TryTriggerMaryPathCutscene(forceReplay: true);
        }

        public static void DebugResetState()
        {
            var inst = _instance;
            if (inst != null)
            {
                inst.AbortCutscene(restoreControl: true);
                if (inst._letterPropGo != null)
                {
                    inst._letterPropGo.SetActive(false);
                }
                inst._letterRegisteredToday = false;
            }

            ExpansionSaveState.Current.EastGardenMaryPathCompleted = false;
            ExpansionSaveState.Current.EastGardenMaryLetterRead = false;
            ExpansionSaveState.Save();
            ExpansionCore.DebugInfo("[EastGardenMaryReward] Reset Mary's Path reward state.");
        }

        public static bool DebugOpenLetter()
        {
            var inst = _instance;
            if (inst == null) return false;
            EnsureParseStarted();
            if (inst.TryEnsureAssetsReady())
                inst.EnsureRestingLetterSpawnedAndRegistered();
            if (inst._letterPropGo != null && inst._letterPropGo.activeInHierarchy)
                return NativeDocumentHelper.OpenDocument(inst._letterPropGo);
            return NativeDocumentHelper.OpenVirtualDocument(MaryLetterDocName, closeBlueprintMenuFirst: true);
        }

        public static string DebugGetStatus()
        {
            var inst = _instance;
            if (inst == null) return "EastGardenMaryReward: no instance";
            float curFov = inst._playerCam != null ? inst._playerCam.fieldOfView : -1f;
            return $"phase={inst._phase} t={inst._phaseElapsed:F2}s fov={curFov:F1} hudHidden={inst._hudHiddenByCutscene} " +
                   $"completed={ExpansionSaveState.Current.EastGardenMaryPathCompleted} " +
                   $"read={ExpansionSaveState.Current.EastGardenMaryLetterRead} letterSpawned={inst._letterPropGo != null && inst._letterPropGo.activeSelf} " +
                   $"swanActive={inst._swanGo != null && inst._swanGo.activeSelf}";
        }
#endif

        private static Camera ResolvePlayerCamera(GameObject player)
        {
            if (player != null)
            {
                Transform camTf = player.transform.Find("FirstPersonCharacter");
                if (camTf != null)
                {
                    var c = camTf.GetComponent<Camera>();
                    if (c != null) return c;
                }
            }
            return Camera.main;
        }

        // ====================================================================
        // Cutscene State Machine (5 Beats)
        // ====================================================================
        private void BeginCutscene(bool forceReplay)
        {
            NativeBlueprintUi.CloseActiveModal();
            if (NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen())
                NativeBlueprintUi.CloseVanillaBlueprintMenu();

            // Persist completion immediately on legitimate trigger so an interrupted run never loses Mary's Path credit
            if (!forceReplay && !ExpansionSaveState.Current.EastGardenMaryPathCompleted)
            {
                ExpansionSaveState.Current.EastGardenMaryPathCompleted = true;
                ExpansionSaveState.Save();
            }

            EnsureRoot();

            // Clean up any existing Swan or resting letter from an earlier replay
            if (_swanGo != null)
            {
                Object.Destroy(_swanGo);
                _swanGo = null;
            }

            // Prepare native 3D document ahead of time (zero hitch when clicking later!)
            EnsureNativeLetterDocumentBuilt();

            // Build or reuse the physical letter prop, initially held in the Swan's beak
            EnsureLetterPropObject();
            if (_letterCollider != null)
                _letterCollider.enabled = false; // non-clickable until dropped & cutscene ends

            // Spawn the Mute Swan tucked out of sight behind the East hedge pier (camera-left of S2),
            // facing due West (270 deg) so it can waddle left-to-right into archway S2 after an eerie empty pause!
            _swanGo = BuildMeshObject("CotR_EastMaze_Swan", _cachedSwan, _root.transform, castShadows: true);
            _swanGo.transform.position = new Vector3(SwanSideStartX, 0f, SwanStartZ);
            _swanGo.transform.rotation = Quaternion.Euler(0f, 270f, 0f);
            _swanGo.SetActive(true);

            // Tuck sealed letter cleanly into the Swan's beak
            _letterPropGo.transform.SetParent(_swanGo.transform, false);
            _letterPropGo.transform.localPosition = BeakHoldLocalPos;
            _letterPropGo.transform.localRotation = Quaternion.Euler(BeakHoldLocalEuler);
            _letterPropGo.SetActive(true);

            // Freeze player, hide Layer 13 HUD & configure smooth 180-deg turn toward due South (yaw = 180)
            _isReplayRun = forceReplay;
            _musicDippedForDrop = false;
            FreezePlayerForCutscene();

            var playerObj = ExpansionSceneCache.GetPlayerObject();
            _playerTf = playerObj != null ? playerObj.transform : ExpansionSceneCache.GetPlayerTransform();
            _playerCc = playerObj != null ? playerObj.GetComponent<CharacterController>() : null;
            _playerCam = ResolvePlayerCamera(playerObj);
            _camTf = _playerCam != null ? _playerCam.transform : null;
            if (_playerCam != null)
            {
                _savedFov = _playerCam.fieldOfView;
                _hasSavedFov = true;
            }
            else
            {
                _savedFov = 60f;
                _hasSavedFov = false;
            }

            if (_playerTf != null)
            {
                _turnStartPos = _playerTf.position;
                _turnTargetPos = new Vector3(CorridorX, _playerTf.position.y, Mathf.Clamp(_playerTf.position.z, 39.20f, 39.85f));
                _turnStartPlayerRot = _playerTf.rotation;
                _turnTargetPlayerRot = Quaternion.Euler(0f, 180f, 0f);
            }
            if (_camTf != null)
            {
                _turnStartCamRot = _camTf.localRotation;
                _turnTargetCamRot = Quaternion.Euler(3.5f, 0f, 0f); // slight downward framing down the corridor
            }

            _phase = CutscenePhase.TurnToEntrance;
            _phaseElapsed = 0f;
            _lastWaddleStepIdx = -1;
            _playedIntroThud1 = false;
            _playedIntroThud2 = false;
            _playedPivotThud1 = false;
            _playedPivotThud2 = false;
            _letterReleased = false;
            _playedSettleThud = false;
            _dropElapsed = 0f;

            ExpansionCore.DebugInfo($"[EastGardenMaryReward] Starting Swan cutscene (forceReplay={forceReplay}, baseFov={_savedFov:F1}, hudHidden={_hudHiddenByCutscene}).");
        }

        private void TickCutscene()
        {
            // Keep player frozen and cursor hidden throughout
            if (_frozenFps != null && _frozenFps.enabled)
            {
                _frozenFps.m_MoveDir = Vector3.zero;
                _frozenFps.m_CanMove = false;
                _frozenFps.m_CanRotate = false;
                _frozenFps.enabled = false;
            }
            if (Cursor.lockState != CursorLockMode.Locked) Cursor.lockState = CursorLockMode.Locked;
            if (Cursor.visible) Cursor.visible = false;

            // Allow clean Esc / controller Cancel skip on replay runs only (first-time narrative moment stays unskippable)
            if (_isReplayRun && _phase != CutscenePhase.FadeIn && _phaseElapsed > 0.35f &&
                BluePrinceFramework.Interaction.ExpansionInputService.IsUiCancelDown(allowRightClick: false))
            {
                EnsureRestingLetterSpawnedAndRegistered();
                AbortCutscene(restoreControl: true);
                ExpansionCore.DebugInfo("[EastGardenMaryReward] Skipped Swan cutscene replay via Esc.");
                return;
            }

            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            _phaseElapsed += dt;

            switch (_phase)
            {
                case CutscenePhase.TurnToEntrance:
                    TickTurnToEntrance();
                    break;
                case CutscenePhase.EmptyPause:
                    TickEmptyPause();
                    break;
                case CutscenePhase.SideEnterAndTurn:
                    TickSideEnterAndTurn();
                    break;
                case CutscenePhase.WaddleApproach:
                    TickWaddleApproach();
                    break;
                case CutscenePhase.PauseAndDrop:
                    TickPauseAndDrop(dt);
                    break;
                case CutscenePhase.WaddleRetreatAndFade:
                    TickWaddleRetreatAndFade();
                    break;
                case CutscenePhase.BlackHold:
                    TickBlackHold();
                    break;
                case CutscenePhase.FadeIn:
                    TickFadeIn();
                    break;
            }
        }

        private void TickTurnToEntrance()
        {
            const float turnDelay = 0.35f;
            const float totalDur = 1.70f;

            if (!_playedIntroThud1 && _phaseElapsed >= 0.25f)
            {
                _playedIntroThud1 = true;
                ExpansionAudioService.PlayOneShot3D("put_down_stone_I", new Vector3(SwanSideStartX + 0.4f, 0.2f, SwanStartZ), 0.28f, 0.90f, 24f, MixerBus.Gameplay);
            }

            if (_phaseElapsed >= turnDelay)
            {
                float u = Mathf.Clamp01((_phaseElapsed - turnDelay) / (totalDur - turnDelay));
                float ease = u * u * (3f - 2f * u);

                if (_playerTf != null)
                {
                    bool ccWas = _playerCc != null && _playerCc.enabled;
                    if (ccWas) _playerCc.enabled = false;
                    _playerTf.position = Vector3.Lerp(_turnStartPos, _turnTargetPos, ease);
                    _playerTf.rotation = Quaternion.Slerp(_turnStartPlayerRot, _turnTargetPlayerRot, ease);
                    if (ccWas) _playerCc.enabled = true;
                }
                if (_camTf != null)
                {
                    _camTf.localRotation = Quaternion.Slerp(_turnStartCamRot, _turnTargetCamRot, ease);
                }
            }

            if (_phaseElapsed >= totalDur)
            {
                _phase = CutscenePhase.EmptyPause;
                _phaseElapsed = 0f;
            }
        }

        private void TickEmptyPause()
        {
            const float pauseDur = 0.95f;

            // Second faint off-screen stone clunk right before the Swan steps out from behind the East hedge pier
            if (!_playedIntroThud2 && _phaseElapsed >= 0.55f)
            {
                _playedIntroThud2 = true;
                ExpansionAudioService.PlayOneShot3D("put_down_stone_II", new Vector3(SwanSideStartX + 0.1f, 0.2f, SwanStartZ), 0.34f, 1.01f, 24f, MixerBus.Gameplay);
            }

            if (_phaseElapsed >= pauseDur)
            {
                _phase = CutscenePhase.SideEnterAndTurn;
                _phaseElapsed = 0f;
                _lastWaddleStepIdx = -1;
                _playedPivotThud1 = false;
                _playedPivotThud2 = false;
            }
        }

        private void TickSideEnterAndTurn()
        {
            const float walkEnd = 1.55f;
            const float preTurnPauseEnd = 1.95f;
            const float pivotEnd = 2.75f;
            const float stareEnd = 3.25f;
            const float stepsPerSec = 2.10f;

            if (_phaseElapsed < walkEnd)
            {
                // Sub-beat 1: Waddle stiffly left-to-right in side profile into the center of archway S2
                float u = Mathf.Clamp01(_phaseElapsed / walkEnd);
                float easeX = u < 0.12f
                    ? (u * u) / 0.12f * 0.5f + u * 0.5f
                    : (u > 0.88f ? 1f - ((1f - u) * (1f - u)) / 0.12f * 0.5f - (1f - u) * 0.5f : u);
                float x = Mathf.Lerp(SwanSideStartX, CorridorX, Mathf.Clamp01(easeX));

                float waddleEnv = Mathf.Clamp01(u / 0.10f) * Mathf.Clamp01((1f - u) / 0.12f);
                float phase = _phaseElapsed * stepsPerSec * Mathf.PI;
                float sinP = Mathf.Sin(phase);
                float cosP = Mathf.Cos(phase);
                float absSin = Mathf.Abs(sinP);

                if (_swanGo != null)
                {
                    float zOff = sinP * 0.050f * waddleEnv;
                    float yHop = absSin * 0.056f * waddleEnv;
                    float rollDeg = sinP * 9.5f * waddleEnv;
                    float yawDeg = cosP * 6.8f * waddleEnv;
                    float pitchDeg = absSin * 3.2f * waddleEnv;

                    _swanGo.transform.position = new Vector3(x, yHop, SwanStartZ + zOff);
                    _swanGo.transform.rotation = Quaternion.Euler(0f, 270f, 0f) * Quaternion.Euler(pitchDeg, yawDeg, rollDeg);
                }

                int stepIdx = (int)Mathf.Floor(_phaseElapsed * stepsPerSec);
                if (stepIdx > _lastWaddleStepIdx && u < 0.92f)
                {
                    _lastWaddleStepIdx = stepIdx;
                    string clip = (stepIdx % 2 == 0) ? "put_down_stone_I" : "put_down_stone_II";
                    float jitter = Mathf.Sin((stepIdx + 5) * 1.67f) * 0.03f;
                    float pitch = ((stepIdx % 2 == 0) ? 0.90f : 1.03f) + jitter;
                    ExpansionAudioService.PlayOneShot3D(clip, new Vector3(x, 0.15f, SwanStartZ), 0.34f, pitch, 24f, MixerBus.Gameplay);
                }
            }
            else if (_phaseElapsed < preTurnPauseEnd)
            {
                // Sub-beat 2: Deadpan freeze in crisp side profile centered inside archway S2
                if (_swanGo != null)
                {
                    _swanGo.transform.position = new Vector3(CorridorX, 0f, SwanStartZ);
                    _swanGo.transform.rotation = Quaternion.Euler(0f, 270f, 0f);
                }
            }
            else if (_phaseElapsed < pivotEnd)
            {
                // Sub-beat 3: Stiff 90-degree double-hop pivot (270 -> 360 deg) to face Simon directly down the corridor
                float u = Mathf.Clamp01((_phaseElapsed - preTurnPauseEnd) / (pivotEnd - preTurnPauseEnd));
                float ease = u * u * (3f - 2f * u);
                float yaw = Mathf.Lerp(270f, 360f, ease);
                float hop = Mathf.Abs(Mathf.Sin(u * Mathf.PI * 2f)) * 0.048f;
                float roll = Mathf.Sin(u * Mathf.PI * 2f) * 6.5f;

                if (_swanGo != null)
                {
                    _swanGo.transform.position = new Vector3(CorridorX, hop, SwanStartZ);
                    _swanGo.transform.rotation = Quaternion.Euler(0f, yaw, 0f) * Quaternion.Euler(0f, 0f, roll);
                }

                if (!_playedPivotThud1 && u >= 0.45f)
                {
                    _playedPivotThud1 = true;
                    ExpansionAudioService.PlayOneShot3D("put_down_stone_I", new Vector3(CorridorX, 0.15f, SwanStartZ), 0.38f, 0.92f, 24f, MixerBus.Gameplay);
                }
                if (!_playedPivotThud2 && u >= 0.92f)
                {
                    _playedPivotThud2 = true;
                    ExpansionAudioService.PlayOneShot3D("put_down_stone_II", new Vector3(CorridorX, 0.15f, SwanStartZ), 0.42f, 0.99f, 24f, MixerBus.Gameplay);
                }
            }
            else
            {
                // Sub-beat 4: Brief deadpan stare facing straight North (+Z) before marching forward
                if (_swanGo != null)
                {
                    _swanGo.transform.position = new Vector3(CorridorX, 0f, SwanStartZ);
                    _swanGo.transform.rotation = Quaternion.identity;
                }
            }

            if (_phaseElapsed >= stareEnd)
            {
                if (_swanGo != null)
                {
                    _swanGo.transform.position = new Vector3(CorridorX, 0f, SwanStartZ);
                    _swanGo.transform.rotation = Quaternion.identity;
                }
                _phase = CutscenePhase.WaddleApproach;
                _phaseElapsed = 0f;
                _lastWaddleStepIdx = -1;
            }
        }

        private void TickWaddleApproach()
        {
            const float dur = 6.0f;
            const float stepsPerSec = 2.15f;

            float u = Mathf.Clamp01(_phaseElapsed / dur);
            // Very gentle ease-in/out so the statue starts and stops stiffly like a heavy ceramic sculpture
            float zProgress = u < 0.08f
                ? (u * u) / 0.08f * 0.5f + u * 0.5f
                : (u > 0.92f ? 1f - ((1f - u) * (1f - u)) / 0.08f * 0.5f - (1f - u) * 0.5f : u);
            float z = Mathf.Lerp(SwanStartZ, SwanStopZ, Mathf.Clamp01(zProgress));

            // Envelope tapers the waddle down cleanly at the very end so it stops upright
            float waddleEnv = Mathf.Clamp01(u / 0.06f) * Mathf.Clamp01((1f - u) / 0.08f);
            float phase = _phaseElapsed * stepsPerSec * Mathf.PI;
            float sinP = Mathf.Sin(phase);
            float cosP = Mathf.Cos(phase);
            float absSin = Mathf.Abs(sinP);

            if (_swanGo != null)
            {
                float xOff = sinP * 0.055f * waddleEnv;
                float yHop = absSin * 0.058f * waddleEnv;
                float rollDeg = sinP * 9.8f * waddleEnv;
                float yawDeg = cosP * 7.2f * waddleEnv;
                float pitchDeg = absSin * 3.4f * waddleEnv;

                _swanGo.transform.position = new Vector3(CorridorX + xOff, yHop, z);
                _swanGo.transform.rotation = Quaternion.Euler(pitchDeg, yawDeg, rollDeg);
            }

            // Synchronized 3D heavy statue clunk on every footfall (subtle deterministic pitch jitter)
            int stepIdx = (int)Mathf.Floor(_phaseElapsed * stepsPerSec);
            if (stepIdx > _lastWaddleStepIdx && u < 0.95f)
            {
                _lastWaddleStepIdx = stepIdx;
                string clip = (stepIdx % 2 == 0) ? "put_down_stone_I" : "put_down_stone_II";
                float jitter = Mathf.Sin(stepIdx * 1.73f) * 0.03f;
                float pitch = ((stepIdx % 2 == 0) ? 0.91f : 1.04f) + jitter;
                float vol = Mathf.Lerp(0.28f, 0.56f, u);
                ExpansionAudioService.PlayOneShot3D(clip, new Vector3(CorridorX, 0.15f, z), vol, pitch, 20f, MixerBus.Gameplay);
            }

            // Subtle camera pitch + FOV push-in (60 -> 50 deg) as the tall ceramic statue draws close
            float smoothU = u * u * (3f - 2f * u);
            if (_camTf != null)
            {
                float camPitch = Mathf.Lerp(3.5f, 6.5f, smoothU);
                _camTf.localRotation = Quaternion.Euler(camPitch, 0f, 0f);
            }
            if (_playerCam != null && _hasSavedFov)
            {
                _playerCam.fieldOfView = Mathf.Lerp(_savedFov, _savedFov - 10f, smoothU);
            }

            if (_phaseElapsed >= dur)
            {
                if (_swanGo != null)
                {
                    _swanGo.transform.position = new Vector3(CorridorX, 0f, SwanStopZ);
                    _swanGo.transform.rotation = Quaternion.identity;
                }
                // Dip Departure briefly into eerie quiet so the envelope flutter & ceramic settle land cleanly
                ExpansionAudioService.FadeGroup("Departure", 0.04f, 0.75f);
                _musicDippedForDrop = true;
                _phase = CutscenePhase.PauseAndDrop;
                _phaseElapsed = 0f;
            }
        }

        private void TickPauseAndDrop(float dt)
        {
            const float pauseBeforeTip = 0.65f;
            const float tipDownEnd = 1.25f;
            const float releaseTime = 1.18f;
            const float rockUpStart = 1.45f;
            const float rockUpEnd = 2.15f;
            const float liftLookStart = 2.08f; // extra 0.28s beat on the landed letter before looking back up
            const float totalDur = 2.85f;

            // Swan awkward bow/tip forward to drop envelope, then stiff rock back upright
            float swanPitch = 0f;
            float swanY = 0f;
            if (_phaseElapsed >= pauseBeforeTip && _phaseElapsed < tipDownEnd)
            {
                float u = (_phaseElapsed - pauseBeforeTip) / (tipDownEnd - pauseBeforeTip);
                float ease = u * u * (3f - 2f * u);
                swanPitch = Mathf.Lerp(0f, 21f, ease);
                swanY = Mathf.Sin(u * Mathf.PI) * 0.025f;
            }
            else if (_phaseElapsed >= tipDownEnd && _phaseElapsed < rockUpStart)
            {
                swanPitch = 21f;
            }
            else if (_phaseElapsed >= rockUpStart && _phaseElapsed < rockUpEnd)
            {
                float u = (_phaseElapsed - rockUpStart) / (rockUpEnd - rockUpStart);
                float ease = u * u * (3f - 2f * u);
                swanPitch = Mathf.Lerp(21f, 0f, ease);
                swanY = Mathf.Sin(u * Mathf.PI) * 0.02f;
            }

            if (_swanGo != null)
            {
                _swanGo.transform.position = new Vector3(CorridorX, swanY, SwanStopZ);
                _swanGo.transform.rotation = Quaternion.Euler(swanPitch, 0f, 0f);
            }

            // Release the letter from the Swan's beak
            if (!_letterReleased && _phaseElapsed >= releaseTime && _letterPropGo != null)
            {
                _letterReleased = true;
                _dropElapsed = 0f;
                _dropStartWorldPos = _letterPropGo.transform.position;
                _dropStartWorldRot = _letterPropGo.transform.rotation;
                _dropEndWorldPos = new Vector3(CorridorX, LetterRestY, LetterRestZ);
                _dropEndWorldRot = Quaternion.Euler(0f, 166f, 0f); // faces slightly toward Simon

                _letterPropGo.transform.SetParent(_root.transform, true);
                ExpansionAudioService.PlayOneShot3D("Paper (MAP) UP 1", _dropStartWorldPos, 0.48f, 1.06f, 12f, MixerBus.Gameplay);
            }

            // Animate letter fluttering smoothly onto the ground in front of Simon
            if (_letterReleased && _letterPropGo != null && _dropElapsed < 0.62f)
            {
                _dropElapsed += dt;
                float u = Mathf.Clamp01(_dropElapsed / 0.62f);
                // Smooth gravity curve with subtle flutter sway
                float fall = u * u;
                Vector3 pos = Vector3.Lerp(_dropStartWorldPos, _dropEndWorldPos, u);
                pos.y = Mathf.Lerp(_dropStartWorldPos.y, _dropEndWorldPos.y, fall) + Mathf.Sin(u * Mathf.PI) * 0.07f;
                pos.x += Mathf.Sin(u * Mathf.PI * 2f) * 0.045f * (1f - u);
                _letterPropGo.transform.position = pos;
                _letterPropGo.transform.rotation = Quaternion.Slerp(_dropStartWorldRot, _dropEndWorldRot, u * u * (3f - 2f * u));
            }

            if (!_playedSettleThud && _phaseElapsed >= rockUpEnd - 0.05f)
            {
                _playedSettleThud = true;
                ExpansionAudioService.PlayOneShot3D("put_down_stone_II", new Vector3(CorridorX, 0.15f, SwanStopZ), 0.42f, 0.96f, 16f, MixerBus.Gameplay);
            }

            // Camera briefly glances down to see the dropped letter land (with extra 2-deg FOV tightening to 48 deg),
            // holds a quiet beat on the sealed envelope, then lifts back up to watch the Swan back away
            if (_camTf != null)
            {
                float camPitch = 6.5f;
                if (_phaseElapsed >= releaseTime && _phaseElapsed < liftLookStart)
                {
                    float u = Mathf.Clamp01((_phaseElapsed - releaseTime) / 0.62f);
                    camPitch = Mathf.Lerp(6.5f, 22f, u * u * (3f - 2f * u));
                }
                else if (_phaseElapsed >= liftLookStart)
                {
                    float u = Mathf.Clamp01((_phaseElapsed - liftLookStart) / (totalDur - liftLookStart));
                    camPitch = Mathf.Lerp(22f, 5.5f, u * u * (3f - 2f * u));
                }
                _camTf.localRotation = Quaternion.Euler(camPitch, 0f, 0f);
            }
            if (_playerCam != null && _hasSavedFov)
            {
                float fovT = Mathf.Clamp01(_phaseElapsed / tipDownEnd);
                _playerCam.fieldOfView = Mathf.Lerp(_savedFov - 10f, _savedFov - 12f, fovT * fovT * (3f - 2f * fovT));
            }

            if (_phaseElapsed >= totalDur)
            {
                if (_letterPropGo != null)
                {
                    _letterPropGo.transform.position = _dropEndWorldPos;
                    _letterPropGo.transform.rotation = _dropEndWorldRot;
                }
                _phase = CutscenePhase.WaddleRetreatAndFade;
                _phaseElapsed = 0f;
                _lastWaddleStepIdx = -1;
            }
        }

        private void TickWaddleRetreatAndFade()
        {
            const float dur = 5.4f;
            const float fadeStart = 3.65f;
            const float stepsPerSec = 2.05f;

            float u = Mathf.Clamp01(_phaseElapsed / dur);
            float z = Mathf.Lerp(SwanStopZ, SwanStartZ - 0.4f, u);

            float waddleEnv = Mathf.Clamp01(u / 0.07f);
            float phase = _phaseElapsed * stepsPerSec * Mathf.PI;
            float sinP = Mathf.Sin(phase);
            float cosP = Mathf.Cos(phase);
            float absSin = Mathf.Abs(sinP);

            // Deadpan backwards waddle — still facing straight North (+Z) toward the player!
            if (_swanGo != null)
            {
                float xOff = -sinP * 0.055f * waddleEnv;
                float yHop = absSin * 0.054f * waddleEnv;
                float rollDeg = -sinP * 9.5f * waddleEnv;
                float yawDeg = -cosP * 6.8f * waddleEnv;
                float pitchDeg = -absSin * 3.0f * waddleEnv;

                _swanGo.transform.position = new Vector3(CorridorX + xOff, yHop, z);
                _swanGo.transform.rotation = Quaternion.Euler(pitchDeg, yawDeg, rollDeg);
            }

            int stepIdx = (int)Mathf.Floor(_phaseElapsed * stepsPerSec);
            if (stepIdx > _lastWaddleStepIdx && _phaseElapsed < dur - 0.35f)
            {
                _lastWaddleStepIdx = stepIdx;
                string clip = (stepIdx % 2 == 0) ? "put_down_stone_I" : "put_down_stone_II";
                float jitter = Mathf.Sin((stepIdx + 17) * 1.91f) * 0.03f;
                float pitch = ((stepIdx % 2 == 0) ? 0.93f : 1.05f) + jitter;
                float vol = Mathf.Lerp(0.52f, 0.16f, u);
                ExpansionAudioService.PlayOneShot3D(clip, new Vector3(CorridorX, 0.15f, z), vol, pitch, 20f, MixerBus.Gameplay);
            }

            // Gently widen FOV back slightly (48 -> 55 deg) as the statue backs away into the corridor
            if (_playerCam != null && _hasSavedFov)
            {
                float easeU = u * u * (3f - 2f * u);
                _playerCam.fieldOfView = Mathf.Lerp(_savedFov - 12f, _savedFov - 5f, easeU);
            }

            if (_phaseElapsed >= fadeStart)
            {
                float fu = Mathf.Clamp01((_phaseElapsed - fadeStart) / (dur - fadeStart));
                NativeBlueprintUi.SetScreenCurtain(fu * fu * (3f - 2f * fu));
            }

            if (_phaseElapsed >= dur)
            {
                NativeBlueprintUi.SetScreenCurtain(1f);

                // Under full black: vanish the Swan, snap FOV cleanly back to gameplay default, and lock in clickable letter!
                if (_swanGo != null)
                {
                    Object.Destroy(_swanGo);
                    _swanGo = null;
                }

                if (_playerCam != null && _hasSavedFov)
                    _playerCam.fieldOfView = _savedFov;

                EnsureRestingLetterSpawnedAndRegistered();

                if (!ExpansionSaveState.Current.EastGardenMaryPathCompleted)
                {
                    ExpansionSaveState.Current.EastGardenMaryPathCompleted = true;
                    ExpansionSaveState.Save();
                }

                // Frame camera slightly downward toward the letter resting on the purple marigolds before fading back in
                if (_camTf != null)
                    _camTf.localRotation = Quaternion.Euler(22f, 0f, 0f);

                _phase = CutscenePhase.BlackHold;
                _phaseElapsed = 0f;
            }
        }

        private void TickBlackHold()
        {
            const float holdDur = 0.65f;
            NativeBlueprintUi.SetScreenCurtain(1f);
            if (_phaseElapsed >= holdDur)
            {
                // Swell Departure softly back in as we reveal Mary's lone sealed letter
                if (_musicDippedForDrop)
                {
                    _musicDippedForDrop = false;
                    ExpansionAudioService.FadeGroup("Departure", 0.28f, 1.5f);
                }
                _phase = CutscenePhase.FadeIn;
                _phaseElapsed = 0f;
            }
        }

        private void TickFadeIn()
        {
            const float fadeInDur = 1.25f;
            float u = Mathf.Clamp01(_phaseElapsed / fadeInDur);
            float alpha = 1f - (u * u * (3f - 2f * u));
            NativeBlueprintUi.SetScreenCurtain(alpha);

            if (_phaseElapsed >= fadeInDur)
            {
                NativeBlueprintUi.SetScreenCurtain(0f);
                _phase = CutscenePhase.Idle;
                RestorePlayerAfterCutscene();
                ExpansionCore.DebugInfo("[EastGardenMaryReward] Swan cutscene complete; Mary's letter now rests at (2,3).");
            }
        }

        private void AbortCutscene(bool restoreControl)
        {
            if (_phase == CutscenePhase.Idle && _frozenFps == null)
                return;

            _phase = CutscenePhase.Idle;
            _phaseElapsed = 0f;
            NativeBlueprintUi.SetScreenCurtain(0f);

            if (_swanGo != null)
            {
                Object.Destroy(_swanGo);
                _swanGo = null;
            }

            if (restoreControl)
                RestorePlayerAfterCutscene();
            else
            {
                NativeBlueprintUi.SetVanillaMenuLock(MenuLockOwner, false);
                _frozenFps = null;
                _playerCc = null;
                _wasFpsEnabled = false;
                _playerTf = null;
                _camTf = null;
                _playerCam = null;
                _hasSavedFov = false;
                _hudHiddenByCutscene = false;
                _musicDippedForDrop = false;
            }
        }

        private void FreezePlayerForCutscene()
        {
            NativeBlueprintUi.SetVanillaMenuLock(MenuLockOwner, true, blockEscape: true, blockTab: true);
            var player = ExpansionSceneCache.GetPlayerObject();
            _frozenFps = player != null ? player.GetComponent<FirstPersonController>() : null;
            _wasFpsEnabled = _frozenFps != null && _frozenFps.enabled;
            if (_frozenFps != null)
            {
                _savedCanMove = _frozenFps.m_CanMove;
                _savedCanRotate = _frozenFps.m_CanRotate;
                _frozenFps.m_MoveDir = Vector3.zero;
                _frozenFps.m_CanMove = false;
                _frozenFps.m_CanRotate = false;
                _frozenFps.enabled = false;
            }

            // Hide Layer 13 HUD camera (Steps/Gems/Coins/Keys) so top corners stay clean during the cinematic
            if (_hudOverlayCam == null)
            {
                var hudGo = GameObject.Find("/__SYSTEM/HUD/UI OVERLAY CAM - on top Layer 13");
                if (hudGo != null)
                    _hudOverlayCam = hudGo.GetComponent<Camera>();
            }
            if (_hudOverlayCam != null && !_hudHiddenByCutscene)
            {
                _savedHudCamEnabled = _hudOverlayCam.enabled;
                _hudOverlayCam.enabled = false;
                _hudHiddenByCutscene = true;
            }

            NativeBlueprintUi.SetGlobalCursorIndex(0);
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }

        private void RestorePlayerAfterCutscene()
        {
            NativeBlueprintUi.SetVanillaMenuLock(MenuLockOwner, false);

            if (_playerCam != null && _hasSavedFov)
            {
                try { _playerCam.fieldOfView = _savedFov; } catch { }
            }
            _hasSavedFov = false;

            if (_hudHiddenByCutscene && _hudOverlayCam != null)
            {
                try { _hudOverlayCam.enabled = _savedHudCamEnabled; } catch { }
            }
            _hudHiddenByCutscene = false;

            if (_musicDippedForDrop)
            {
                _musicDippedForDrop = false;
                ExpansionAudioService.FadeGroup("Departure", 0.28f, 1.0f);
            }

            if (_frozenFps != null)
            {
                if (_playerTf != null && _camTf != null)
                {
                    try { _frozenFps.m_MouseLook?.Init(_playerTf, _camTf); }
                    catch { /* ignore */ }
                }
                _frozenFps.m_CanMove = _savedCanMove;
                _frozenFps.m_CanRotate = _savedCanRotate;
                if (_wasFpsEnabled)
                    _frozenFps.enabled = true;
            }

            _frozenFps = null;
            _playerCc = null;
            _wasFpsEnabled = false;
            _playerTf = null;
            _camTf = null;
            _playerCam = null;
            _isReplayRun = false;

            if (!NativeBlueprintUi.HasActiveModal && !NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen())
            {
                NativeBlueprintUi.SetGlobalCursorIndex(2);
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
            }
        }

        // ====================================================================
        // Native 3D Letter Document & World Prop Registration
        // ====================================================================
        private void EnsureRestingLetterSpawnedAndRegistered()
        {
            EnsureRoot();
            EnsureNativeLetterDocumentBuilt();
            EnsureLetterPropObject();

            if (_letterPropGo != null)
            {
                _letterPropGo.transform.SetParent(_root.transform, false);
                _letterPropGo.transform.position = new Vector3(CorridorX, LetterRestY, LetterRestZ);
                _letterPropGo.transform.rotation = Quaternion.Euler(0f, 166f, 0f);
                _letterPropGo.SetActive(true);
            }

            if (_letterCollider != null)
                _letterCollider.enabled = true;

            if (!_letterRegisteredToday && _letterPropGo != null)
            {
                NativeDocumentHelper.RegisterWorldProp(_letterPropGo);
                NativeDocumentHelper.RegisterOnOpenedCallback(MaryLetterDocName, OnMaryLetterOpened);
                _letterRegisteredToday = true;
            }
        }

        private static void OnMaryLetterOpened()
        {
            if (!ExpansionSaveState.Current.EastGardenMaryLetterRead)
            {
                ExpansionSaveState.Current.EastGardenMaryLetterRead = true;
                ExpansionSaveState.Save();
            }
            ExpansionCore.DebugInfo("[EastGardenMaryReward] Opened Mary's East Garden Marigold letter.");
        }

        private void EnsureNativeLetterDocumentBuilt()
        {
            if (_uiDocBuiltToday) return;

            string[] pages =
            {
                "My dearest Simon,\n\n" +
                "If you are standing among the purple marigolds, then you have walked my whole life in miniature - " +
                "out from this house, into winter, into shadow, into crimson, and at last southward into violet.\n\n" +
                "For years I tried so hard to connect with you. I drew stories for your bedside; I tucked pieces of " +
                "myself into margins and frames. Yet I began to realize you could not even see the people in pictures " +
                "unless you thought it was part of a puzzle.",

                "At first that broke my heart. Then I understood the house that raised us both - and the careful, " +
                "searching mind you inherited from it.\n\n" +
                "So I stopped trying to wave from behind the glass. Instead, I forged my life and my struggles into " +
                "a puzzle you could experience for yourself, turning every exile and every choice into a path beneath " +
                "your feet, so that we could finally share a common truth.",

                "And now, at the end of this quiet garden, I finally feel like you can see me - understand me in a " +
                "way you never could have before.\n\n" +
                "Not as a photograph on a wall, nor a footnote in Herbert's ledgers, nor a ghost behind a red curtain, " +
                "but as your mother.\n\n" +
                "                 - Mary"
            };

            var uiDoc = NativeDocumentHelper.CreateMultiPageLetter(
                MaryLetterDocName,
                pages,
                magnifiedSecrets: null,
                magFov: 10.5f,
                includeLetterheadOnPage1: false,
                envelopeCoverText: "For Simon\nat the end of the marigolds",
                hideEnvelopeStamp: true,
                preferredFontHint: "mary",
                fontSizeScale: 0.94f,
                paperTint: new Color(0.95f, 0.92f, 0.86f, 1f),
                envelopeTint: new Color(0.90f, 0.87f, 0.94f, 1f),
                inkColor: new Color(0.14f, 0.11f, 0.18f, 1f));

            if (uiDoc != null)
                _uiDocBuiltToday = true;
        }

        private void EnsureLetterPropObject()
        {
            if (_letterPropGo != null) return;
            if (_cachedLetter == null) return;

            EnsureRoot();
            _letterPropGo = BuildMeshObject(MaryLetterDocName, _cachedLetter, _root.transform, castShadows: false);

            // Keep _letterPropGo's visual meshes on Light Layer 1 so estate lighting matches vanilla letters;
            // place the Clickable Layer-10 trigger collider on a dedicated child GameObject.
            var trigGo = new GameObject("MaryLetterTrigger");
            trigGo.layer = 10;
            trigGo.transform.SetParent(_letterPropGo.transform, false);
            trigGo.transform.localPosition = Vector3.zero;
            trigGo.transform.localRotation = Quaternion.identity;

            _letterCollider = trigGo.AddComponent<BoxCollider>();
            _letterCollider.center = new Vector3(0f, 0.03f, 0f);
            _letterCollider.size = new Vector3(0.36f, 0.10f, 0.28f);
            _letterCollider.isTrigger = true;
        }

        private void EnsureRoot()
        {
            if (_root == null)
            {
                _root = new GameObject("CotR_EastGardenMaryReward");
                _root.transform.position = Vector3.zero;
                _root.transform.rotation = Quaternion.identity;
                ExteriorVisibilityCoordinator.RegisterEastGardenRankOverlayRoot(_root, rank: 3);
            }
        }

        // ====================================================================
        // Pure-Managed Off-Thread OBJ Parsing & GPU Mesh/Material Caching
        // ====================================================================
        private static void EnsureParseStarted()
        {
            if (_cachedSwan != null && _cachedLetter != null) return;
            if (_parseTask != null) return;

            var asm = Assembly.GetExecutingAssembly();
            string swanTxt = ReadEmbeddedText(asm, SwanObjRes);
            string letterTxt = ReadEmbeddedText(asm, LetterObjRes);
            if (string.IsNullOrEmpty(swanTxt) || string.IsNullOrEmpty(letterTxt))
            {
                ExpansionCore.Log.Warning("[EastGardenMaryReward] Missing embedded Swan/Letter OBJ resources.");
                return;
            }

            _parseTask = Task.Run(() => new RewardParseBundle
            {
                Swan = ParseObjToRaw(swanTxt, outlineOffset: 0.011f),
                Letter = ParseObjToRaw(letterTxt, outlineOffset: 0.0045f),
            });
        }

        private bool TryEnsureAssetsReady()
        {
            if (_cachedSwan == null || _cachedLetter == null)
            {
                if (_parseTask == null || !_parseTask.IsCompleted) return false;
                if (_parseTask.IsFaulted || _parseTask.Result == null)
                {
                    ExpansionCore.Log.Warning($"[EastGardenMaryReward] OBJ parse failed: {_parseTask.Exception?.GetBaseException()?.Message}");
                    return false;
                }

                var b = _parseTask.Result;
                _cachedSwan = UploadRawMesh("CotR_EastMaze_SwanMesh", b.Swan);
                _cachedLetter = UploadRawMesh("CotR_EastMaze_MaryLetterMesh", b.Letter);
            }

            if (_cachedBequestMaster == null || _cachedOutlineMat == null)
                return false;

            return _cachedSwan != null && _cachedLetter != null && _cachedBequestMaster != null;
        }

        private static void EnsureNativeMaterialsCached()
        {
            if (_cachedBequestMaster != null && _cachedOutlineMat != null)
                return;

            var allMats = Resources.FindObjectsOfTypeAll<Material>();
            for (int i = 0; i < allMats.Length; i++)
            {
                var m = allMats[i];
                if (m == null) continue;
                if (_cachedBequestMaster == null && string.Equals(m.name, "Bequest__MasterMaterial", StringComparison.Ordinal))
                    _cachedBequestMaster = m;
                else if (_cachedOutlineMat == null && string.Equals(m.name, "Outline", StringComparison.Ordinal))
                    _cachedOutlineMat = m;
                if (_cachedBequestMaster != null && _cachedOutlineMat != null)
                    break;
            }
        }

        private GameObject BuildMeshObject(string goName, UploadedMesh data, Transform parent, bool castShadows)
        {
            int lightLayer = LayerMask.NameToLayer("Light Layer 1");
            if (lightLayer < 0) lightLayer = 0;
            int noLightLayer = LayerMask.NameToLayer("NO LIGHT");
            if (noLightLayer < 0) noLightLayer = 0;

            var go = new GameObject(goName);
            go.transform.SetParent(parent, false);
            go.layer = lightLayer;

            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = data.MainMesh;

            var mr = go.AddComponent<MeshRenderer>();
            var mats = new Material[data.Groups.Count];
            for (int i = 0; i < data.Groups.Count; i++)
                mats[i] = GetOrCreateMaterial(data.Groups[i]);
            mr.sharedMaterials = mats;
            mr.shadowCastingMode = castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
            mr.receiveShadows = true;

            if (data.HullMesh != null && _cachedOutlineMat != null)
            {
                var hullGo = new GameObject("OUT_" + goName);
                hullGo.transform.SetParent(go.transform, false);
                hullGo.layer = noLightLayer;
                var hmf = hullGo.AddComponent<MeshFilter>();
                hmf.sharedMesh = data.HullMesh;
                var hmr = hullGo.AddComponent<MeshRenderer>();
                hmr.sharedMaterial = _cachedOutlineMat;
                hmr.shadowCastingMode = ShadowCastingMode.Off;
                hmr.receiveShadows = false;
            }

            return go;
        }

        private static Material GetOrCreateMaterial(string matName)
        {
            if (_matCache.TryGetValue(matName, out var existing) && existing != null)
                return existing;

            Color col;
            float spec = 0.08f;
            switch (matName)
            {
                case "Mat_SwanWhite":
                    col = new Color(0.93f, 0.91f, 0.86f, 1f);
                    spec = 0.14f;
                    break;
                case "Mat_SwanBill":
                    col = new Color(0.90f, 0.48f, 0.12f, 1f);
                    spec = 0.16f;
                    break;
                case "Mat_SwanLore":
                    col = new Color(0.09f, 0.10f, 0.13f, 1f);
                    spec = 0.14f;
                    break;
                case "Mat_SwanEye":
                    col = new Color(0.04f, 0.05f, 0.07f, 1f);
                    spec = 0.28f;
                    break;
                case "Mat_SwanFeet":
                    col = new Color(0.16f, 0.18f, 0.22f, 1f);
                    spec = 0.06f;
                    break;
                case "Mat_LetterCream":
                    col = new Color(0.95f, 0.91f, 0.83f, 1f);
                    spec = 0.05f;
                    break;
                case "Mat_LetterFlap":
                    col = new Color(0.88f, 0.83f, 0.74f, 1f);
                    spec = 0.05f;
                    break;
                case "Mat_LetterWax":
                    col = new Color(0.50f, 0.20f, 0.76f, 1f);
                    spec = 0.18f;
                    break;
                default:
                    col = new Color(0.85f, 0.85f, 0.85f, 1f);
                    break;
            }

            var mat = new Material(_cachedBequestMaster)
            {
                name = "CotR_EastMaze_" + matName,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            var tex = MakeSolidTex(col, mat.name + "_Tex");
            if (mat.HasProperty("_ColorTex")) mat.SetTexture("_ColorTex", tex);
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.white);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);
            if (mat.HasProperty("_SpecularOpacity")) mat.SetFloat("_SpecularOpacity", spec);
            if (mat.HasProperty("_OpacityDirt")) mat.SetFloat("_OpacityDirt", 0f);
            if (mat.HasProperty("_OpacityHashes")) mat.SetFloat("_OpacityHashes", 0f);
            if (mat.HasProperty("_OpacityScratches")) mat.SetFloat("_OpacityScratches", 0f);

            _matCache[matName] = mat;
            return mat;
        }

        private static Texture2D MakeSolidTex(Color c, string name)
        {
            return BluePrinceFramework.Assets.BequestMaterialLibrary.GetSolidTexture(c);
        }

        private static string ReadEmbeddedText(Assembly asm, string resName)
        {
            byte[] bytes = BluePrinceFramework.Assets.EmbeddedAssetLoader.ReadBytes(asm, resName);
            return bytes != null ? System.Text.Encoding.UTF8.GetString(bytes) : null;
        }

        private static RawMeshPayload ParseObjToRaw(string objText, float outlineOffset)
        {
            using var sr = new StringReader(objText);
            var raw = BluePrinceFramework.Assets.MeshAssetService.ParseObjPureBcl(sr, new BluePrinceFramework.Assets.ObjParseOptions
            {
                Axis = BluePrinceFramework.Assets.ObjAxisConvention.None,
                DefaultMaterial = "Mat_Default",
                UseFileUvs = true,
                PlanarUvScale = 0f,
                PlanarUvOffset = 0f,
                HullThickness = outlineOffset,
                SkipEmptyGroups = true
            });
            if (raw == null) return null;
            return new RawMeshPayload
            {
                Verts = raw.Verts,
                Normals = raw.Normals,
                Uv1 = raw.Uv1,
                SubTris = raw.SubTris,
                Groups = raw.Groups,
                HullVerts = raw.HullVerts,
                HullTris = raw.HullTris,
            };
        }

        private static UploadedMesh UploadRawMesh(string name, RawMeshPayload raw)
        {
            var up = BluePrinceFramework.Assets.MeshAssetService.UploadToUnity(name, new BluePrinceFramework.Assets.RawMeshPayload
            {
                Name = name,
                Verts = raw.Verts,
                Normals = raw.Normals,
                Uv1 = raw.Uv1,
                Uv2 = raw.Uv1,
                SubTris = raw.SubTris,
                Groups = raw.Groups,
                HullVerts = raw.HullVerts,
                HullTris = raw.HullTris
            });
            return up != null ? new UploadedMesh { MainMesh = up.MainMesh, HullMesh = up.HullMesh, Groups = up.Groups } : null;
        }
    }
}
