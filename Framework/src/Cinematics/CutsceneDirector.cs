using System;
using System.Collections.Generic;
using Il2Cpp;
using UnityEngine;

namespace BluePrinceCinematics
{
    public struct CutsceneWaypoint
    {
        public Vector3 Position;
        public Vector3 LookAt;
        public float Fov;

        public CutsceneWaypoint(Vector3 position, Vector3 lookAt, float fov = 60f)
        {
            Position = position;
            LookAt = lookAt;
            Fov = fov;
        }
    }

    public enum CutsceneStepKind
    {
        Wait,
        FadeToBlack,
        FadeFromBlack,
        SetBlack,
        CutCamera,
        MoveCamera,
        DollyPath,
        EasePlayerLook,
        MoveTransform,
        RotateTransform,
        SetActive,
        PlayMusic,
        DuckMusic,
        RestoreMusic,
        PlaySfx,
        PlayVideoFile,
        PlayVanillaVideo,
        ReleaseCamera,
        Callback
    }

    public sealed class CutsceneStep
    {
        public CutsceneStepKind Kind;
        public float Duration;
        public float FloatA;
        public float FloatB;
        public bool BoolA;
        public bool BoolB;
        public Vector3 VecA;
        public Vector3 VecB;
        public Vector3 VecC;
        public Vector3 VecD;
        public string StringA;
        public string StringB;
        public Transform TargetTransform;
        public GameObject TargetGameObject;
        public CutsceneWaypoint[] Waypoints;
        public VideoPlaybackOptions VideoOptions;
        public Action OnInvoke;
    }

    /// <summary>
    /// Declarative fluent builder for in-engine real-time & hybrid (in-engine -> /VIDEO CAM) cutscenes.
    /// </summary>
    public sealed class CutsceneSequence
    {
        public string Name;
        public bool AllowSkip = false;
        public float SkipUnlockDelay = 1.0f;
        public bool HideCursor = true;
        public Action<bool> OnCompleted;
        internal readonly List<CutsceneStep> Steps = new List<CutsceneStep>(16);

        public CutsceneSequence(string name)
        {
            Name = string.IsNullOrEmpty(name) ? "Cutscene" : name;
        }

        public CutsceneSequence WithSkip(bool allowSkip = true, float unlockDelay = 1.0f)
        {
            AllowSkip = allowSkip;
            SkipUnlockDelay = unlockDelay;
            return this;
        }

        public CutsceneSequence OnDone(Action<bool> onCompleted)
        {
            OnCompleted = onCompleted;
            return this;
        }

        public CutsceneSequence Wait(float seconds)
        {
            Steps.Add(new CutsceneStep { Kind = CutsceneStepKind.Wait, Duration = Mathf.Max(0f, seconds) });
            return this;
        }

        public CutsceneSequence FadeToBlack(float duration = 0.65f)
        {
            Steps.Add(new CutsceneStep { Kind = CutsceneStepKind.FadeToBlack, Duration = Mathf.Max(0.01f, duration) });
            return this;
        }

        public CutsceneSequence FadeFromBlack(float duration = 0.75f)
        {
            Steps.Add(new CutsceneStep { Kind = CutsceneStepKind.FadeFromBlack, Duration = Mathf.Max(0.01f, duration) });
            return this;
        }

        public CutsceneSequence SetBlack(float alpha)
        {
            Steps.Add(new CutsceneStep { Kind = CutsceneStepKind.SetBlack, FloatA = Mathf.Clamp01(alpha) });
            return this;
        }

        public CutsceneSequence CutCamera(Vector3 worldPos, Vector3 worldEuler, float fov = 60f)
        {
            Steps.Add(new CutsceneStep
            {
                Kind = CutsceneStepKind.CutCamera,
                VecA = worldPos,
                VecB = worldEuler,
                FloatA = fov,
                BoolA = false
            });
            return this;
        }

        public CutsceneSequence CutCameraLookAt(Vector3 worldPos, Vector3 lookAtWorldPos, float fov = 60f)
        {
            Steps.Add(new CutsceneStep
            {
                Kind = CutsceneStepKind.CutCamera,
                VecA = worldPos,
                VecB = lookAtWorldPos,
                FloatA = fov,
                BoolA = true
            });
            return this;
        }

        public CutsceneSequence MoveCamera(
            Vector3 startPos, Vector3 endPos,
            Vector3 startLookAt, Vector3 endLookAt,
            float duration,
            float startFov = 60f, float endFov = 60f,
            bool smoothStep = true)
        {
            Steps.Add(new CutsceneStep
            {
                Kind = CutsceneStepKind.MoveCamera,
                VecA = startPos,
                VecB = endPos,
                VecC = startLookAt,
                VecD = endLookAt,
                Duration = Mathf.Max(0.01f, duration),
                FloatA = startFov,
                FloatB = endFov,
                BoolA = smoothStep
            });
            return this;
        }

        public CutsceneSequence DollyPath(CutsceneWaypoint[] waypoints, float duration, bool smoothStep = true)
        {
            Steps.Add(new CutsceneStep
            {
                Kind = CutsceneStepKind.DollyPath,
                Waypoints = waypoints,
                Duration = Mathf.Max(0.01f, duration),
                BoolA = smoothStep
            });
            return this;
        }

        public CutsceneSequence EasePlayerLook(Vector3 lookAtWorldPos, float duration = 0.85f)
        {
            Steps.Add(new CutsceneStep
            {
                Kind = CutsceneStepKind.EasePlayerLook,
                VecA = lookAtWorldPos,
                Duration = Mathf.Max(0.01f, duration)
            });
            return this;
        }

        public CutsceneSequence MoveTransform(Transform target, Vector3 endPos, float duration, bool localSpace = true, bool smoothStep = true)
        {
            Steps.Add(new CutsceneStep
            {
                Kind = CutsceneStepKind.MoveTransform,
                TargetTransform = target,
                VecB = endPos,
                Duration = Mathf.Max(0.01f, duration),
                BoolA = localSpace,
                BoolB = smoothStep
            });
            return this;
        }

        public CutsceneSequence RotateTransform(Transform target, Vector3 endEuler, float duration, bool localSpace = true, bool smoothStep = true)
        {
            Steps.Add(new CutsceneStep
            {
                Kind = CutsceneStepKind.RotateTransform,
                TargetTransform = target,
                VecB = endEuler,
                Duration = Mathf.Max(0.01f, duration),
                BoolA = localSpace,
                BoolB = smoothStep
            });
            return this;
        }

        public CutsceneSequence SetActive(GameObject target, bool active)
        {
            Steps.Add(new CutsceneStep
            {
                Kind = CutsceneStepKind.SetActive,
                TargetGameObject = target,
                BoolA = active
            });
            return this;
        }

        public CutsceneSequence PlayMusic(string trackGroupId, float fadeIn = 1.5f)
        {
            Steps.Add(new CutsceneStep { Kind = CutsceneStepKind.PlayMusic, StringA = trackGroupId, FloatA = fadeIn });
            return this;
        }

        public CutsceneSequence DuckMusic(float fadeOut = 0.8f)
        {
            Steps.Add(new CutsceneStep { Kind = CutsceneStepKind.DuckMusic, FloatA = fadeOut });
            return this;
        }

        public CutsceneSequence RestoreMusic(float fadeIn = 1.2f)
        {
            Steps.Add(new CutsceneStep { Kind = CutsceneStepKind.RestoreMusic, FloatA = fadeIn });
            return this;
        }

        public CutsceneSequence PlaySfx(string clipName, float volume = 0.85f, string mixerBus = "Background Fx")
        {
            Steps.Add(new CutsceneStep { Kind = CutsceneStepKind.PlaySfx, StringA = clipName, StringB = mixerBus, FloatA = volume });
            return this;
        }

        /// <summary>
        /// Hybrid handoff: plays a pre-rendered .mp4 file on vanilla /VIDEO CAM mid-sequence
        /// (mirroring Room 46's in-engine door swing -> THE-TRUE-ENDING.m4v).
        /// </summary>
        public CutsceneSequence PlayVideoFile(string mp4Path, VideoPlaybackOptions options = null)
        {
            Steps.Add(new CutsceneStep
            {
                Kind = CutsceneStepKind.PlayVideoFile,
                StringA = mp4Path,
                VideoOptions = options
            });
            return this;
        }

        public CutsceneSequence PlayVanillaVideo(string clipName, VideoPlaybackOptions options = null)
        {
            Steps.Add(new CutsceneStep
            {
                Kind = CutsceneStepKind.PlayVanillaVideo,
                StringA = clipName,
                VideoOptions = options
            });
            return this;
        }

        public CutsceneSequence ReleaseCamera()
        {
            Steps.Add(new CutsceneStep { Kind = CutsceneStepKind.ReleaseCamera });
            return this;
        }

        public CutsceneSequence Callback(Action action)
        {
            Steps.Add(new CutsceneStep { Kind = CutsceneStepKind.Callback, OnInvoke = action });
            return this;
        }
    }

    /// <summary>
    /// Standalone real-time & hybrid cutscene director (zero allocations per frame when idle or active).
    /// </summary>
    public static class CutsceneDirector
    {
        private static CutsceneSequence _active;
        private static int _stepIndex;
        private static float _stepElapsed;
        private static float _totalElapsed;
        private static bool _stepInitialized;
        private static bool _waitingForVideo;
        private static bool _videoFinishedFlag;
        private static bool _wasSkipped;

        // Scratch state for active interpolation step (zero heap allocations)
        private static float _fadeStartAlpha;
        private static Vector3 _startPos;
        private static Quaternion _startRot;
        private static Quaternion _targetRot;
        private static Transform _lookPlayerTf;
        private static Transform _lookCamTf;
        private static Quaternion _lookStartPlayerRot;
        private static Quaternion _lookTargetPlayerRot;
        private static Quaternion _lookStartCamLocalRot;
        private static Quaternion _lookTargetCamLocalRot;

        public static bool IsPlaying => _active != null;
        public static string ActiveSequenceName => _active != null ? _active.Name : null;

        public static bool Play(CutsceneSequence sequence)
        {
            if (sequence == null || sequence.Steps.Count == 0)
            {
                CinematicsMod.LogWarning("CutsceneDirector.Play called with empty sequence.");
                return false;
            }

            if (_active != null || VideoCamCinematicPlayer.IsPlaying)
            {
                CinematicsMod.LogWarning($"CutsceneDirector busy; cannot start '{sequence.Name}'.");
                return false;
            }

            if (!CinematicsSceneCache.IsInEstateScene())
            {
                CinematicsMod.LogWarning("CutsceneDirector.Play requires Mount Holly Estate (level2).");
                return false;
            }

            _active = sequence;
            _stepIndex = 0;
            _stepElapsed = 0f;
            _totalElapsed = 0f;
            _stepInitialized = false;
            _waitingForVideo = false;
            _videoFinishedFlag = false;
            _wasSkipped = false;

            CutsceneCameraRig.FreezePlayer(hideCursor: sequence.HideCursor);
            CinematicsMod.LogDebug($"CutsceneDirector started '{sequence.Name}' ({sequence.Steps.Count} steps).");
            return true;
        }

        public static void Abort(bool restoreWorldControl = true)
        {
            if (_active == null) return;

            var seq = _active;
            _active = null;
            _waitingForVideo = false;
            _stepInitialized = false;

            if (VideoCamCinematicPlayer.IsPlaying)
                VideoCamCinematicPlayer.Abort(restoreWorldControl: false);

            if (restoreWorldControl)
            {
                CutsceneCameraRig.UnfreezePlayer(restoreCursor: true);
                CutsceneCurtain.ClearImmediate();
            }

            if (seq.OnCompleted != null)
            {
                try { seq.OnCompleted(true); } catch (Exception ex) { CinematicsMod.LogWarning($"Cutscene OnCompleted error: {ex.Message}"); }
            }
        }

        public static void ResetOnSceneChange()
        {
            _active = null;
            _stepIndex = 0;
            _stepElapsed = 0f;
            _totalElapsed = 0f;
            _stepInitialized = false;
            _waitingForVideo = false;
        }

        internal static void Tick()
        {
            if (_active == null) return;

            if (!CinematicsSceneCache.IsInEstateScene())
            {
                Abort(restoreWorldControl: false);
                return;
            }

            float dt = Time.unscaledDeltaTime;
            if (dt > 0.1f) dt = 0.1f;
            _totalElapsed += dt;

            if (!_waitingForVideo && _active.AllowSkip && _totalElapsed >= _active.SkipUnlockDelay)
            {
                if (Input.GetKeyDown(KeyCode.Escape))
                {
                    _wasSkipped = true;
                    Abort(restoreWorldControl: true);
                    return;
                }
            }

            // Advance through instant steps in the same frame (capped to prevent runaway loops)
            int safety = 0;
            while (_active != null && _stepIndex < _active.Steps.Count && safety++ < 16)
            {
                var step = _active.Steps[_stepIndex];
                if (!_stepInitialized)
                {
                    _stepInitialized = true;
                    _stepElapsed = 0f;
                    bool completedInstantly = BeginStep(step);
                    if (completedInstantly)
                    {
                        AdvanceStep();
                        continue;
                    }
                    return;
                }

                _stepElapsed += dt;
                bool done = TickStep(step);
                if (done)
                {
                    AdvanceStep();
                    dt = 0f;
                    continue;
                }
                return;
            }

            if (_active != null && _stepIndex >= _active.Steps.Count)
                FinishSequence();
        }

        private static bool BeginStep(CutsceneStep step)
        {
            switch (step.Kind)
            {
                case CutsceneStepKind.Wait:
                    return step.Duration <= 0.001f;

                case CutsceneStepKind.SetBlack:
                    CutsceneCurtain.SetAlpha(step.FloatA);
                    return true;

                case CutsceneStepKind.FadeToBlack:
                case CutsceneStepKind.FadeFromBlack:
                    _fadeStartAlpha = CutsceneCurtain.CurrentAlpha;
                    return false;

                case CutsceneStepKind.CutCamera:
                {
                    Quaternion rot = step.BoolA
                        ? SafeLookRotation(step.VecB - step.VecA)
                        : Quaternion.Euler(step.VecB);
                    CutsceneCameraRig.AcquireCutsceneCamera(step.VecA, rot, step.FloatA);
                    return true;
                }

                case CutsceneStepKind.MoveCamera:
                {
                    Quaternion rot = SafeLookRotation(step.VecC - step.VecA);
                    CutsceneCameraRig.AcquireCutsceneCamera(step.VecA, rot, step.FloatA);
                    return false;
                }

                case CutsceneStepKind.DollyPath:
                {
                    if (step.Waypoints == null || step.Waypoints.Length == 0)
                        return true;
                    var w0 = step.Waypoints[0];
                    CutsceneCameraRig.AcquireCutsceneCamera(w0.Position, SafeLookRotation(w0.LookAt - w0.Position), w0.Fov);
                    return step.Waypoints.Length == 1;
                }

                case CutsceneStepKind.EasePlayerLook:
                {
                    var player = CinematicsSceneCache.GetPlayerObject();
                    var pcam = CinematicsSceneCache.GetPlayerCamera();
                    if (player == null || pcam == null) return true;

                    _lookPlayerTf = player.transform;
                    _lookCamTf = pcam.transform;
                    _lookStartPlayerRot = _lookPlayerTf.rotation;
                    _lookStartCamLocalRot = _lookCamTf.localRotation;

                    Vector3 toTarget = step.VecA - _lookCamTf.position;
                    Vector3 flat = new Vector3(toTarget.x, 0f, toTarget.z);
                    float yaw = flat.sqrMagnitude > 0.0001f
                        ? Mathf.Atan2(flat.x, flat.z) * Mathf.Rad2Deg
                        : _lookPlayerTf.eulerAngles.y;
                    float horiz = Mathf.Sqrt(flat.x * flat.x + flat.z * flat.z);
                    float pitch = -Mathf.Atan2(toTarget.y, Mathf.Max(0.01f, horiz)) * Mathf.Rad2Deg;
                    pitch = Mathf.Clamp(pitch, -80f, 80f);

                    _lookTargetPlayerRot = Quaternion.Euler(0f, yaw, 0f);
                    _lookTargetCamLocalRot = Quaternion.Euler(pitch, 0f, 0f);
                    return false;
                }

                case CutsceneStepKind.MoveTransform:
                {
                    if (step.TargetTransform == null) return true;
                    _startPos = step.BoolA ? step.TargetTransform.localPosition : step.TargetTransform.position;
                    return false;
                }

                case CutsceneStepKind.RotateTransform:
                {
                    if (step.TargetTransform == null) return true;
                    _startRot = step.BoolA ? step.TargetTransform.localRotation : step.TargetTransform.rotation;
                    _targetRot = Quaternion.Euler(step.VecB);
                    return false;
                }

                case CutsceneStepKind.SetActive:
                    if (step.TargetGameObject != null)
                        step.TargetGameObject.SetActive(step.BoolA);
                    return true;

                case CutsceneStepKind.PlayMusic:
                    CinematicsAudioBridge.PlayMusicGroup(step.StringA, step.FloatA);
                    return true;

                case CutsceneStepKind.DuckMusic:
                    CinematicsAudioBridge.DuckCurrentMusic(step.FloatA);
                    return true;

                case CutsceneStepKind.RestoreMusic:
                    CinematicsAudioBridge.RestoreDuckedMusic(step.FloatA);
                    return true;

                case CutsceneStepKind.PlaySfx:
                    CinematicsAudioBridge.PlayVanillaSfx(step.StringA, step.FloatA, step.StringB);
                    return true;

                case CutsceneStepKind.ReleaseCamera:
                    CutsceneCameraRig.ReleaseCutsceneCamera();
                    return true;

                case CutsceneStepKind.Callback:
                    if (step.OnInvoke != null)
                    {
                        try { step.OnInvoke(); } catch (Exception ex) { CinematicsMod.LogWarning($"Cutscene callback error: {ex.Message}"); }
                    }
                    return true;

                case CutsceneStepKind.PlayVideoFile:
                case CutsceneStepKind.PlayVanillaVideo:
                {
                    var opts = CloneForDirector(step.VideoOptions);
                    _waitingForVideo = true;
                    _videoFinishedFlag = false;
                    opts.OnCompleted = _ => { _videoFinishedFlag = true; };

                    bool started = step.Kind == CutsceneStepKind.PlayVideoFile
                        ? VideoCamCinematicPlayer.PlayFile(step.StringA, opts)
                        : VideoCamCinematicPlayer.PlayVanillaClip(step.StringA, opts);

                    if (!started)
                    {
                        _waitingForVideo = false;
                        return true;
                    }
                    return false;
                }

                default:
                    return true;
            }
        }

        private static bool TickStep(CutsceneStep step)
        {
            switch (step.Kind)
            {
                case CutsceneStepKind.Wait:
                    return _stepElapsed >= step.Duration;

                case CutsceneStepKind.FadeToBlack:
                {
                    float t = Mathf.Clamp01(_stepElapsed / step.Duration);
                    CutsceneCurtain.SetAlpha(Mathf.Lerp(_fadeStartAlpha, 1f, t));
                    return t >= 1f;
                }

                case CutsceneStepKind.FadeFromBlack:
                {
                    float t = Mathf.Clamp01(_stepElapsed / step.Duration);
                    CutsceneCurtain.SetAlpha(Mathf.Lerp(_fadeStartAlpha, 0f, t));
                    return t >= 1f;
                }

                case CutsceneStepKind.MoveCamera:
                {
                    float raw = Mathf.Clamp01(_stepElapsed / step.Duration);
                    float t = step.BoolA ? SmoothStep(raw) : raw;
                    Vector3 pos = Vector3.Lerp(step.VecA, step.VecB, t);
                    Vector3 look = Vector3.Lerp(step.VecC, step.VecD, t);
                    float fov = Mathf.Lerp(step.FloatA, step.FloatB, t);
                    CutsceneCameraRig.SetCutsceneCameraPose(pos, SafeLookRotation(look - pos), fov);
                    return raw >= 1f;
                }

                case CutsceneStepKind.DollyPath:
                {
                    float raw = Mathf.Clamp01(_stepElapsed / step.Duration);
                    float t = step.BoolA ? SmoothStep(raw) : raw;
                    SampleCatmullRom(step.Waypoints, t, out Vector3 pos, out Vector3 look, out float fov);
                    CutsceneCameraRig.SetCutsceneCameraPose(pos, SafeLookRotation(look - pos), fov);
                    return raw >= 1f;
                }

                case CutsceneStepKind.EasePlayerLook:
                {
                    if (_lookPlayerTf == null || _lookCamTf == null) return true;
                    float raw = Mathf.Clamp01(_stepElapsed / step.Duration);
                    float t = SmoothStep(raw);
                    _lookPlayerTf.rotation = Quaternion.Slerp(_lookStartPlayerRot, _lookTargetPlayerRot, t);
                    _lookCamTf.localRotation = Quaternion.Slerp(_lookStartCamLocalRot, _lookTargetCamLocalRot, t);
                    return raw >= 1f;
                }

                case CutsceneStepKind.MoveTransform:
                {
                    if (step.TargetTransform == null) return true;
                    float raw = Mathf.Clamp01(_stepElapsed / step.Duration);
                    float t = step.BoolB ? SmoothStep(raw) : raw;
                    Vector3 cur = Vector3.Lerp(_startPos, step.VecB, t);
                    if (step.BoolA) step.TargetTransform.localPosition = cur;
                    else step.TargetTransform.position = cur;
                    return raw >= 1f;
                }

                case CutsceneStepKind.RotateTransform:
                {
                    if (step.TargetTransform == null) return true;
                    float raw = Mathf.Clamp01(_stepElapsed / step.Duration);
                    float t = step.BoolB ? SmoothStep(raw) : raw;
                    Quaternion cur = Quaternion.Slerp(_startRot, _targetRot, t);
                    if (step.BoolA) step.TargetTransform.localRotation = cur;
                    else step.TargetTransform.rotation = cur;
                    return raw >= 1f;
                }

                case CutsceneStepKind.PlayVideoFile:
                case CutsceneStepKind.PlayVanillaVideo:
                {
                    if (_videoFinishedFlag || !VideoCamCinematicPlayer.IsPlaying)
                    {
                        _waitingForVideo = false;
                        return true;
                    }
                    return false;
                }

                default:
                    return true;
            }
        }

        private static void AdvanceStep()
        {
            _stepIndex++;
            _stepElapsed = 0f;
            _stepInitialized = false;
        }

        private static void FinishSequence()
        {
            var seq = _active;
            bool skipped = _wasSkipped;
            _active = null;
            _stepInitialized = false;
            _waitingForVideo = false;

            CutsceneCameraRig.UnfreezePlayer(restoreCursor: true);
            CutsceneCurtain.ClearImmediate();

            CinematicsMod.LogDebug($"CutsceneDirector finished '{seq.Name}' (skipped={skipped}).");
            if (seq.OnCompleted != null)
            {
                try { seq.OnCompleted(skipped); } catch (Exception ex) { CinematicsMod.LogWarning($"Cutscene OnCompleted error: {ex.Message}"); }
            }
        }

        private static VideoPlaybackOptions CloneForDirector(VideoPlaybackOptions src)
        {
            var dst = new VideoPlaybackOptions();
            if (src != null)
            {
                dst.Volume = src.Volume;
                dst.FadeInBlackSeconds = src.FadeInBlackSeconds;
                dst.RevealSeconds = src.RevealSeconds;
                dst.EndFadeOutSeconds = src.EndFadeOutSeconds;
                dst.ReturnRevealSeconds = src.ReturnRevealSeconds;
                dst.AllowSkip = src.AllowSkip;
                dst.SkipUnlockDelay = src.SkipUnlockDelay;
                dst.Loop = src.Loop;
                dst.DuckMusic = src.DuckMusic;
                dst.KeepMusicStopped = src.KeepMusicStopped;
                dst.HoldBlackOnEnd = src.HoldBlackOnEnd;
                dst.MaxDurationSeconds = src.MaxDurationSeconds;
            }
            else
            {
                dst.HoldBlackOnEnd = true;
            }
            dst.ManagedByDirector = true;
            return dst;
        }

        private static float SmoothStep(float t)
        {
            return t * t * (3f - 2f * t);
        }

        private static Quaternion SafeLookRotation(Vector3 forward)
        {
            if (forward.sqrMagnitude < 0.0001f)
                return Quaternion.identity;
            return Quaternion.LookRotation(forward.normalized, Vector3.up);
        }

        private static void SampleCatmullRom(CutsceneWaypoint[] pts, float u, out Vector3 pos, out Vector3 look, out float fov)
        {
            int count = pts.Length;
            if (count == 1)
            {
                pos = pts[0].Position;
                look = pts[0].LookAt;
                fov = pts[0].Fov;
                return;
            }

            float scaled = Mathf.Clamp01(u) * (count - 1);
            int seg = Mathf.Min(Mathf.FloorToInt(scaled), count - 2);
            float t = scaled - seg;

            int i0 = Mathf.Max(seg - 1, 0);
            int i1 = seg;
            int i2 = seg + 1;
            int i3 = Mathf.Min(seg + 2, count - 1);

            pos = CatmullRomVec3(pts[i0].Position, pts[i1].Position, pts[i2].Position, pts[i3].Position, t);
            look = CatmullRomVec3(pts[i0].LookAt, pts[i1].LookAt, pts[i2].LookAt, pts[i3].LookAt, t);
            fov = Mathf.Lerp(pts[i1].Fov, pts[i2].Fov, t);
        }

        private static Vector3 CatmullRomVec3(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            float t2 = t * t;
            float t3 = t2 * t;
            return 0.5f * (
                (2f * p1) +
                (-p0 + p2) * t +
                (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 +
                (-p0 + 3f * p1 - 3f * p2 + p3) * t3
            );
        }
    }
}
