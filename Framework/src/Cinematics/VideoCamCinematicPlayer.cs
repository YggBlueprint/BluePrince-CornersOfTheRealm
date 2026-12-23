using System;
using System.Collections.Generic;
using System.IO;
using BluePrinceFramework.Assets;
using Il2CppFuryStudios.VideoDatabase;
using UnityEngine;
using UnityEngine.Video;

namespace BluePrinceCinematics
{
    public sealed class VideoPlaybackOptions
    {
        /// <summary>Audio volume on /VIDEO CAM's AudioSource (vanilla default is 0.715f).</summary>
        public float Volume = 0.715f;

        /// <summary>Fade-to-black duration before switching to /VIDEO CAM (skipped if screen is already black).</summary>
        public float FadeInBlackSeconds = 0.45f;

        /// <summary>Fade-from-black duration once frame 0 of the video is prepared and playing.</summary>
        public float RevealSeconds = 0.40f;

        /// <summary>Fade-to-black duration when the video ends or is skipped.</summary>
        public float EndFadeOutSeconds = 0.45f;

        /// <summary>Fade-from-black duration returning to gameplay (ignored if HoldBlackOnEnd is true).</summary>
        public float ReturnRevealSeconds = 0.55f;

        /// <summary>Whether the player can skip playback with Esc or Space.</summary>
        public bool AllowSkip = true;

        /// <summary>Minimum seconds of playback before skip input is accepted.</summary>
        public float SkipUnlockDelay = 1.0f;

        /// <summary>Whether to loop playback until skipped or stopped.</summary>
        public bool Loop = false;

        /// <summary>Duck currently playing Cosimo.Music track during video and restore afterward.</summary>
        public bool DuckMusic = true;

        /// <summary>Keep Cosimo.Music stopped after video finishes instead of restoring previous track.</summary>
        public bool KeepMusicStopped = false;

        /// <summary>Keep screen black after video finishes (useful for chaining into CutsceneDirector steps).</summary>
        public bool HoldBlackOnEnd = false;

        /// <summary>True when invoked inside CutsceneDirector (player freeze/unfreeze owned by director).</summary>
        public bool ManagedByDirector = false;

        /// <summary>Optional hard safety timeout in seconds (<= 0 uses clip length + 5s).</summary>
        public float MaxDurationSeconds = 0f;

        /// <summary>Optional start offset in seconds (> 0 seeks behind the black curtain before revealing).</summary>
        public double StartTimeSeconds = 0.0;

        /// <summary>Optional stop timestamp in seconds (> StartTimeSeconds fades out cleanly before clip end).</summary>
        public double EndTimeSeconds = 0.0;

        /// <summary>Optional callback invoked when playback ends: arg is true if skipped, false if finished naturally.</summary>
        public Action<bool> OnCompleted;
    }

    /// <summary>
    /// Plays pre-rendered 1080p H.264/AAC (.mp4) files or vanilla CinematicsDatabase VideoClips
    /// by reusing Blue Prince's native /VIDEO CAM stage:
    ///   - /VIDEO CAM (isolated Camera at Y = -1000, depth 1.0, FOV 60)
    ///   - /VIDEO CAM/Cinematic Player (16:9 Layer 27 Plane, VideoTexture shader, VideoPlayer MaterialOverride)
    ///   - /VIDEO CAM/Cinematic Player/backdrop (cull) (Matte 1 / Matte 2 ultrawide pillarbox bars)
    ///   - /VIDEO CAM AudioSource (routed to Master Mixer 'Background Fx')
    /// </summary>
    public static class VideoCamCinematicPlayer
    {
        private enum Phase
        {
            Idle = 0,
            FadeToBlack = 1,
            Preparing = 2,
            Seeking = 3,
            Reveal = 4,
            Playing = 5,
            FadeOutEnd = 6,
            FadeBackToWorld = 7
        }

        private const float PrepareTimeoutSeconds = 10.0f;
        private const float SeekTimeoutSeconds = 6.0f;

        private static Phase _phase = Phase.Idle;
        private static float _phaseElapsed;
        private static float _playElapsed;
        private static bool _wasSkipped;
        private static bool _startedPlaying;
        private static double _seekTargetTime;
        private static long _seekTargetFrame;
        private static int _seekReadyFrames;
        private static VideoPlaybackOptions _options;

        // Pending media
        private static bool _useUrl;
        private static string _pendingUrl;
        private static VideoClip _pendingClip;
        private static string _activeLabel;
        private static string _activeTempVideoPath;
        private static readonly List<string> _pendingTempDeletions = new List<string>(4);
        private const string TempVideoPrefix = "bp_cinematic_";

        // Cached CinematicsDatabase
        private static VideosScriptableObject _cachedDb;
        private static bool _dbSearched;

        // Saved vanilla /VIDEO CAM state for 100% clean restore
        private static CinematicsSceneCache.VideoCamRig _rig;
        private static bool _savedVideoCamEnabled;
        private static bool _savedFsmEnabled;
        private static bool _savedQuadRendererEnabled;
        private static bool _savedBackdropActive;
        private static bool _savedSkipCodeActive;
        private static bool _savedTimedBlackActive;
        private static float _savedAudioVolume;
        private static bool _savedLooping;
        private static VideoTimeUpdateMode _savedTimeUpdateMode;
        private static Camera _disabledPlayerCam;
        private static bool _savedPlayerCamEnabled;
        private static bool _duckedMusic;

        public static bool IsPlaying => _phase != Phase.Idle;
        public static string ActiveLabel => _activeLabel;
        public static float PlaybackElapsed => _playElapsed;

        /// <summary>
        /// Plays an external H.264/AAC .mp4 file on vanilla /VIDEO CAM via VideoSource.Url.
        /// Resolves loose filesystem paths first (dev override / absolute path), then falls back
        /// to streaming from mounted `.pak` archives (e.g. `expansion_videos.pak` -> `videos/<name>`).
        /// </summary>
        public static bool PlayFile(string mp4Path, VideoPlaybackOptions options = null)
        {
            if (string.IsNullOrWhiteSpace(mp4Path))
            {
                CinematicsMod.LogWarning("VideoCamCinematicPlayer.PlayFile called with empty path.");
                return false;
            }

            FlushPendingTempDeletions();

            string resolved = ResolveVideoPath(mp4Path);
            string tempExtractedPath = null;
            string label = Path.GetFileName(mp4Path);

            if (File.Exists(resolved))
            {
                label = Path.GetFileName(resolved);
            }
            else if (TryExtractVideoFromPak(mp4Path, out tempExtractedPath))
            {
                resolved = tempExtractedPath;
            }
            else
            {
                CinematicsMod.LogWarning($"VideoCamCinematicPlayer.PlayFile: file not found loose at '{resolved}' or in mounted .pak archives for '{mp4Path}'.");
                return false;
            }

            string uri = new Uri(Path.GetFullPath(resolved)).AbsoluteUri;
            bool started = BeginInternal(useUrl: true, url: uri, clip: null, label: label, options: options);
            if (started)
            {
                _activeTempVideoPath = tempExtractedPath;
            }
            else if (!string.IsNullOrEmpty(tempExtractedPath))
            {
                TryDeleteTempFile(tempExtractedPath);
            }
            return started;
        }

        /// <summary>
        /// Plays any vanilla CinematicsDatabase clip by name (e.g., "_INTRO", "GROTTO", "WIRES", "ALZARA 1").
        /// </summary>
        public static bool PlayVanillaClip(string clipName, VideoPlaybackOptions options = null)
        {
            if (string.IsNullOrWhiteSpace(clipName))
                return false;

            VideoClip clip = FindVanillaClip(clipName);
            if (clip == null)
            {
                CinematicsMod.LogWarning($"VideoCamCinematicPlayer.PlayVanillaClip: '{clipName}' not found in CinematicsDatabase.");
                return false;
            }

            return BeginInternal(useUrl: false, url: null, clip: clip, label: clipName, options: options);
        }

        /// <summary>
        /// Requests a graceful skip (fades out and restores state).
        /// </summary>
        public static void RequestSkip()
        {
            if (_phase == Phase.Reveal || _phase == Phase.Playing || _phase == Phase.Preparing || _phase == Phase.Seeking)
            {
                _wasSkipped = true;
                EnterPhase(Phase.FadeOutEnd);
            }
        }

        /// <summary>
        /// Immediately stops video playback and restores /VIDEO CAM & player state.
        /// </summary>
        public static void Abort(bool restoreWorldControl = true)
        {
            if (_phase == Phase.Idle) return;

            var cb = _options != null ? _options.OnCompleted : null;
            bool managed = _options != null && _options.ManagedByDirector;
            bool keepMusicStopped = _options != null && _options.KeepMusicStopped;

            RestoreVideoCamRig();

            if (_duckedMusic)
            {
                _duckedMusic = false;
                if (!keepMusicStopped)
                    CinematicsAudioBridge.RestoreDuckedMusic(0.5f);
            }

            if (restoreWorldControl && !managed)
                CutsceneCameraRig.UnfreezePlayer(restoreCursor: true);

            if (restoreWorldControl)
                CutsceneCurtain.ClearImmediate();

            ClearState();

            if (cb != null)
            {
                try { cb(true); } catch (Exception ex) { CinematicsMod.LogWarning($"OnCompleted callback error: {ex.Message}"); }
            }
        }

        public static void ResetOnSceneChange()
        {
            _phase = Phase.Idle;
            _options = null;
            _activeLabel = null;
            _disabledPlayerCam = null;
            _duckedMusic = false;
            _rig = default;
            _cachedDb = null;
            _dbSearched = false;
            CleanupActiveTempVideo();
        }

        internal static void Tick()
        {
            if (_phase == Phase.Idle) return;

            if (!CinematicsSceneCache.IsInEstateScene())
            {
                Abort(restoreWorldControl: false);
                return;
            }

            float dt = Time.unscaledDeltaTime;
            if (dt > 0.1f) dt = 0.1f;
            _phaseElapsed += dt;

            switch (_phase)
            {
                case Phase.FadeToBlack:
                    TickFadeToBlack();
                    break;
                case Phase.Preparing:
                    TickPreparing();
                    break;
                case Phase.Seeking:
                    TickSeeking();
                    break;
                case Phase.Reveal:
                    TickReveal(dt);
                    break;
                case Phase.Playing:
                    TickPlaying(dt);
                    break;
                case Phase.FadeOutEnd:
                    TickFadeOutEnd();
                    break;
                case Phase.FadeBackToWorld:
                    TickFadeBackToWorld();
                    break;
            }
        }

        private static bool BeginInternal(bool useUrl, string url, VideoClip clip, string label, VideoPlaybackOptions options)
        {
            if (_phase != Phase.Idle)
            {
                CinematicsMod.LogWarning($"VideoCamCinematicPlayer already playing '{_activeLabel}'; ignoring '{label}'.");
                return false;
            }

            if (!CinematicsSceneCache.IsInEstateScene())
            {
                CinematicsMod.LogWarning("VideoCamCinematicPlayer requires Mount Holly Estate (level2) to be loaded.");
                return false;
            }

            var rig = CinematicsSceneCache.GetVideoCamRig();
            if (!rig.IsValid)
            {
                CinematicsMod.LogWarning("VideoCamCinematicPlayer: /VIDEO CAM rig not found in scene.");
                return false;
            }

            _rig = rig;
            _options = options ?? new VideoPlaybackOptions();
            _useUrl = useUrl;
            _pendingUrl = url;
            _pendingClip = clip;
            _activeLabel = label;
            _wasSkipped = false;
            _startedPlaying = false;
            _playElapsed = 0f;

            // Snapshot original /VIDEO CAM state before touching anything
            _savedVideoCamEnabled = rig.Camera.enabled;
            _savedFsmEnabled = rig.Fsm != null && rig.Fsm.enabled;
            _savedQuadRendererEnabled = rig.QuadRenderer.enabled;
            _savedBackdropActive = rig.BackdropGo != null && rig.BackdropGo.activeSelf;
            _savedSkipCodeActive = rig.SkipCodeGo != null && rig.SkipCodeGo.activeSelf;
            _savedTimedBlackActive = rig.TimedBlackGo != null && rig.TimedBlackGo.activeSelf;
            _savedAudioVolume = rig.AudioSource != null ? rig.AudioSource.volume : 0.715f;
            _savedLooping = rig.VideoPlayer.isLooping;
            _savedTimeUpdateMode = rig.VideoPlayer.timeUpdateMode;

            if (!_options.ManagedByDirector)
                CutsceneCameraRig.FreezePlayer(hideCursor: true);

            if (_options.DuckMusic)
            {
                CinematicsAudioBridge.DuckCurrentMusic(Mathf.Max(0.25f, _options.FadeInBlackSeconds));
                _duckedMusic = true;
            }

            // Pause vanilla /VIDEO CAM FSM so it never fights our VideoPlayer
            if (rig.Fsm != null)
                rig.Fsm.enabled = false;

            if (CutsceneCurtain.CurrentAlpha >= 0.99f || _options.FadeInBlackSeconds <= 0.01f)
            {
                CutsceneCurtain.SetAlpha(1f);
                BeginPrepareVideo();
            }
            else
            {
                EnterPhase(Phase.FadeToBlack);
            }

            CinematicsMod.LogDebug($"VideoCamCinematicPlayer starting '{_activeLabel}' (urlMode={_useUrl}).");
            return true;
        }

        private static void TickFadeToBlack()
        {
            float dur = Mathf.Max(0.01f, _options.FadeInBlackSeconds);
            float t = Mathf.Clamp01(_phaseElapsed / dur);
            CutsceneCurtain.SetAlpha(t);
            if (t >= 1f)
                BeginPrepareVideo();
        }

        private static void BeginPrepareVideo()
        {
            try
            {
                var vp = _rig.VideoPlayer;
                vp.Stop();
                vp.playOnAwake = false;
                vp.waitForFirstFrame = true;
                vp.skipOnDrop = true;
                vp.isLooping = _options.Loop;
                vp.timeUpdateMode = VideoTimeUpdateMode.UnscaledGameTime;
                vp.renderMode = VideoRenderMode.MaterialOverride;
                vp.targetMaterialProperty = "_MainTex";

                if (_rig.AudioSource != null)
                {
                    vp.audioOutputMode = VideoAudioOutputMode.AudioSource;
                    vp.controlledAudioTrackCount = 1;
                    vp.EnableAudioTrack(0, true);
                    vp.SetTargetAudioSource(0, _rig.AudioSource);
                    _rig.AudioSource.volume = 0f;
                    _rig.AudioSource.enabled = true;
                }
                else
                {
                    vp.audioOutputMode = VideoAudioOutputMode.Direct;
                }

                if (_useUrl)
                {
                    vp.clip = null;
                    vp.source = VideoSource.Url;
                    vp.url = _pendingUrl;
                }
                else
                {
                    vp.url = string.Empty;
                    vp.source = VideoSource.VideoClip;
                    vp.clip = _pendingClip;
                }

                vp.Prepare();
                EnterPhase(Phase.Preparing);
            }
            catch (Exception ex)
            {
                CinematicsMod.LogWarning($"VideoCamCinematicPlayer.BeginPrepareVideo failed: {ex.Message}");
                Abort(restoreWorldControl: true);
            }
        }

        private static void TickPreparing()
        {
            var vp = _rig.VideoPlayer;
            if (vp == null)
            {
                Abort(restoreWorldControl: true);
                return;
            }

            if (vp.isPrepared)
            {
                ActivateVideoStageAndPlay();
                return;
            }

            if (_phaseElapsed >= PrepareTimeoutSeconds)
            {
                CinematicsMod.LogWarning($"VideoCamCinematicPlayer timed out preparing '{_activeLabel}' after {PrepareTimeoutSeconds:0.0}s.");
                Abort(restoreWorldControl: true);
            }
        }

        private static void ActivateVideoStageAndPlay()
        {
            try
            {
                // Disable whichever world camera is active (player cam or cutscene cam)
                if (CutsceneCameraRig.IsUsingCutsceneCamera && CutsceneCameraRig.ActiveCutsceneCamera != null)
                {
                    CutsceneCameraRig.ActiveCutsceneCamera.enabled = false;
                }
                else
                {
                    var pcam = CinematicsSceneCache.GetPlayerCamera();
                    if (pcam != null)
                    {
                        _disabledPlayerCam = pcam;
                        _savedPlayerCamEnabled = pcam.enabled;
                        pcam.enabled = false;
                    }
                }

                if (!_rig.Root.activeSelf) _rig.Root.SetActive(true);
                if (!_rig.CinematicPlayerGo.activeSelf) _rig.CinematicPlayerGo.SetActive(true);
                if (_rig.BackdropGo != null) _rig.BackdropGo.SetActive(true);
                if (_rig.TimedBlackGo != null) _rig.TimedBlackGo.SetActive(false);
                if (_rig.SkipCodeGo != null) _rig.SkipCodeGo.SetActive(false);

                _rig.QuadRenderer.enabled = true;
                _rig.Camera.enabled = true;

                _seekTargetTime = 0.0;
                _seekTargetFrame = 0;
                _seekReadyFrames = 0;

                if (_options.StartTimeSeconds > 0.01 && _rig.VideoPlayer.canSetTime)
                {
                    double clipLen = _rig.VideoPlayer.length;
                    _seekTargetTime = clipLen > 1.0
                        ? Math.Min(_options.StartTimeSeconds, clipLen - 0.5)
                        : _options.StartTimeSeconds;
                    float fps = _rig.VideoPlayer.frameRate > 1f ? _rig.VideoPlayer.frameRate : 24f;
                    _seekTargetFrame = (long)(_seekTargetTime * fps);

                    CutsceneCurtain.SetAlpha(1f);
                    if (_rig.AudioSource != null) _rig.AudioSource.volume = 0f;

                    _rig.VideoPlayer.time = _seekTargetTime;
                    _rig.VideoPlayer.Play();
                    EnterPhase(Phase.Seeking);
                    CinematicsMod.LogDebug($"VideoCamCinematicPlayer seeking '{_activeLabel}' to {_seekTargetTime:0.00}s (targetFrame={_seekTargetFrame}).");
                    return;
                }

                _rig.VideoPlayer.Play();
                BeginRevealOrPlay();
            }
            catch (Exception ex)
            {
                CinematicsMod.LogWarning($"ActivateVideoStageAndPlay failed: {ex.Message}");
                Abort(restoreWorldControl: true);
            }
        }

        private static void TickSeeking()
        {
            var vp = _rig.VideoPlayer;
            if (vp == null)
            {
                Abort(restoreWorldControl: true);
                return;
            }

            CutsceneCurtain.SetAlpha(1f);
            if (_rig.AudioSource != null)
                _rig.AudioSource.volume = 0f;

            double curTime = vp.time;
            long curFrame = vp.frame;
            bool reachedTarget =
                curTime >= _seekTargetTime - 0.5 &&
                curFrame >= 0 &&
                (_seekTargetFrame <= 0 || curFrame >= _seekTargetFrame - 24);

            if (reachedTarget)
            {
                _seekReadyFrames++;
                if (_seekReadyFrames >= 2)
                {
                    CinematicsMod.LogDebug($"VideoCamCinematicPlayer seek landed on '{_activeLabel}' at time={curTime:0.00}s frame={curFrame} (elapsed={_phaseElapsed:0.00}s).");
                    BeginRevealOrPlay();
                    return;
                }
            }

            if (_phaseElapsed >= SeekTimeoutSeconds)
            {
                CinematicsMod.LogWarning($"VideoCamCinematicPlayer seek timed out on '{_activeLabel}' (curTime={curTime:0.00}s, curFrame={curFrame}, target={_seekTargetTime:0.00}s); revealing anyway.");
                BeginRevealOrPlay();
            }
        }

        private static void BeginRevealOrPlay()
        {
            _startedPlaying = true;
            _playElapsed = 0f;

            if (_options.RevealSeconds <= 0.01f)
            {
                CutsceneCurtain.SetAlpha(0f);
                if (_rig.AudioSource != null) _rig.AudioSource.volume = _options.Volume;
                EnterPhase(Phase.Playing);
            }
            else
            {
                EnterPhase(Phase.Reveal);
            }
        }

        private static void TickReveal(float dt)
        {
            _playElapsed += dt;
            float dur = Mathf.Max(0.01f, _options.RevealSeconds);
            float t = Mathf.Clamp01(_phaseElapsed / dur);
            CutsceneCurtain.SetAlpha(1f - t);
            if (_rig.AudioSource != null)
                _rig.AudioSource.volume = Mathf.Lerp(0f, _options.Volume, t);

            if (CheckSkipOrEnd()) return;

            if (t >= 1f)
            {
                CutsceneCurtain.SetAlpha(0f);
                if (_rig.AudioSource != null) _rig.AudioSource.volume = _options.Volume;
                EnterPhase(Phase.Playing);
            }
        }

        private static void TickPlaying(float dt)
        {
            _playElapsed += dt;
            CheckSkipOrEnd();
        }

        private static bool CheckSkipOrEnd()
        {
            if (_options.AllowSkip && _playElapsed >= _options.SkipUnlockDelay)
            {
                if (Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.Space))
                {
                    _wasSkipped = true;
                    EnterPhase(Phase.FadeOutEnd);
                    return true;
                }
            }

            if (_options.Loop) return false;

            var vp = _rig.VideoPlayer;
            if (vp == null)
            {
                EnterPhase(Phase.FadeOutEnd);
                return true;
            }

            bool finished = false;
            ulong fc = vp.frameCount;
            if (fc > 1 && vp.frame >= (long)(fc - 1))
                finished = true;
            else if (_startedPlaying && _playElapsed > 0.5f && !vp.isPlaying)
                finished = true;
            else if (_options.EndTimeSeconds > _seekTargetTime + 0.5 && vp.time >= _options.EndTimeSeconds)
                finished = true;
            else if (_options.MaxDurationSeconds > 0f && _playElapsed >= _options.MaxDurationSeconds)
                finished = true;
            else if (vp.length > 0.25 && _playElapsed >= (float)Math.Max(1.0, vp.length - _seekTargetTime) + 1.5f)
                finished = true;

            if (finished)
            {
                EnterPhase(Phase.FadeOutEnd);
                return true;
            }

            return false;
        }

        private static void TickFadeOutEnd()
        {
            float dur = Mathf.Max(0.01f, _options.EndFadeOutSeconds);
            float t = Mathf.Clamp01(_phaseElapsed / dur);
            CutsceneCurtain.SetAlpha(t);
            if (_rig.AudioSource != null)
                _rig.AudioSource.volume = Mathf.Lerp(_options.Volume, 0f, t);

            if (t < 1f) return;

            CutsceneCurtain.SetAlpha(1f);
            RestoreVideoCamRig();

            if (_duckedMusic)
            {
                _duckedMusic = false;
                if (!_options.KeepMusicStopped)
                    CinematicsAudioBridge.RestoreDuckedMusic(1.2f);
            }

            if (_options.HoldBlackOnEnd)
            {
                FinishPlayback();
                return;
            }

            if (!_options.ManagedByDirector)
                CutsceneCameraRig.UnfreezePlayer(restoreCursor: true);

            if (_options.ReturnRevealSeconds <= 0.01f)
            {
                CutsceneCurtain.ClearImmediate();
                FinishPlayback();
            }
            else
            {
                EnterPhase(Phase.FadeBackToWorld);
            }
        }

        private static void TickFadeBackToWorld()
        {
            float dur = Mathf.Max(0.01f, _options.ReturnRevealSeconds);
            float t = Mathf.Clamp01(_phaseElapsed / dur);
            CutsceneCurtain.SetAlpha(1f - t);
            if (t >= 1f)
            {
                CutsceneCurtain.ClearImmediate();
                FinishPlayback();
            }
        }

        private static void FinishPlayback()
        {
            var cb = _options != null ? _options.OnCompleted : null;
            bool skipped = _wasSkipped;
            string finishedLabel = _activeLabel;

            ClearState();
            CinematicsMod.LogDebug($"VideoCamCinematicPlayer finished '{finishedLabel}' (skipped={skipped}).");

            if (cb != null)
            {
                try { cb(skipped); } catch (Exception ex) { CinematicsMod.LogWarning($"OnCompleted callback error: {ex.Message}"); }
            }
        }

        private static void RestoreVideoCamRig()
        {
            try
            {
                if (_rig.VideoPlayer != null)
                {
                    _rig.VideoPlayer.Stop();
                    _rig.VideoPlayer.url = string.Empty;
                    _rig.VideoPlayer.clip = null;
                    _rig.VideoPlayer.source = VideoSource.VideoClip;
                    _rig.VideoPlayer.isLooping = _savedLooping;
                    _rig.VideoPlayer.timeUpdateMode = _savedTimeUpdateMode;
                }
                if (_rig.QuadRenderer != null)
                    _rig.QuadRenderer.enabled = _savedQuadRendererEnabled;
                if (_rig.BackdropGo != null)
                    _rig.BackdropGo.SetActive(_savedBackdropActive);
                if (_rig.TimedBlackGo != null)
                    _rig.TimedBlackGo.SetActive(_savedTimedBlackActive);
                if (_rig.SkipCodeGo != null)
                    _rig.SkipCodeGo.SetActive(_savedSkipCodeActive);
                if (_rig.AudioSource != null)
                    _rig.AudioSource.volume = _savedAudioVolume;
                if (_rig.Camera != null)
                    _rig.Camera.enabled = _savedVideoCamEnabled;
                if (_rig.Fsm != null)
                    _rig.Fsm.enabled = _savedFsmEnabled;

                if (CutsceneCameraRig.IsUsingCutsceneCamera && CutsceneCameraRig.ActiveCutsceneCamera != null)
                {
                    CutsceneCameraRig.ActiveCutsceneCamera.enabled = true;
                }
                else if (_disabledPlayerCam != null)
                {
                    _disabledPlayerCam.enabled = _savedPlayerCamEnabled;
                    _disabledPlayerCam = null;
                }
            }
            catch (Exception ex)
            {
                CinematicsMod.LogWarning($"RestoreVideoCamRig error: {ex.Message}");
            }
        }

        private static void ClearState()
        {
            _phase = Phase.Idle;
            _phaseElapsed = 0f;
            _playElapsed = 0f;
            _options = null;
            _pendingUrl = null;
            _pendingClip = null;
            _activeLabel = null;
            _startedPlaying = false;
            _wasSkipped = false;
            _seekTargetTime = 0.0;
            _seekTargetFrame = 0;
            _seekReadyFrames = 0;
            CleanupActiveTempVideo();
        }

        internal static void CleanupOrphanedTempVideos()
        {
            try
            {
                string tempDir = Path.GetTempPath();
                if (string.IsNullOrEmpty(tempDir) || !Directory.Exists(tempDir)) return;
                string[] leftovers = Directory.GetFiles(tempDir, TempVideoPrefix + "*.mp4", SearchOption.TopDirectoryOnly);
                for (int i = 0; i < leftovers.Length; i++)
                {
                    try { File.Delete(leftovers[i]); } catch { }
                }
            }
            catch { }
        }

        private static bool TryExtractVideoFromPak(string rawPath, out string tempFilePath)
        {
            tempFilePath = null;
            string fileName = Path.GetFileName(rawPath);
            if (string.IsNullOrWhiteSpace(fileName)) return false;

            string pakKey = null;
            string normRaw = rawPath.Replace('\\', '/').TrimStart('/');
            if (PakAssetStore.Exists("videos/" + fileName))
                pakKey = "videos/" + fileName;
            else if (PakAssetStore.Exists("BluePrinceCinematics.Videos." + fileName))
                pakKey = "BluePrinceCinematics.Videos." + fileName;
            else if (PakAssetStore.Exists(normRaw))
                pakKey = normRaw;

            if (pakKey == null) return false;

            string ext = Path.GetExtension(fileName);
            if (string.IsNullOrEmpty(ext)) ext = ".mp4";
            string dest = Path.Combine(Path.GetTempPath(), TempVideoPrefix + Guid.NewGuid().ToString("N") + ext);

            if (PakAssetStore.ExtractToFile(pakKey, dest))
            {
                tempFilePath = dest;
                return true;
            }

            TryDeleteTempFile(dest);
            return false;
        }

        private static void CleanupActiveTempVideo()
        {
            if (!string.IsNullOrEmpty(_activeTempVideoPath))
            {
                string path = _activeTempVideoPath;
                _activeTempVideoPath = null;
                TryDeleteTempFile(path);
            }
            FlushPendingTempDeletions();
        }

        private static void TryDeleteTempFile(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // Media Foundation may still be closing the file handle briefly after VideoPlayer.Stop()
                if (!_pendingTempDeletions.Contains(path))
                    _pendingTempDeletions.Add(path);
            }
        }

        private static void FlushPendingTempDeletions()
        {
            for (int i = _pendingTempDeletions.Count - 1; i >= 0; i--)
            {
                string p = _pendingTempDeletions[i];
                try
                {
                    if (!File.Exists(p))
                    {
                        _pendingTempDeletions.RemoveAt(i);
                        continue;
                    }
                    File.Delete(p);
                    _pendingTempDeletions.RemoveAt(i);
                }
                catch { }
            }
        }

        private static void EnterPhase(Phase next)
        {
            _phase = next;
            _phaseElapsed = 0f;
        }

        private static string ResolveVideoPath(string rawPath)
        {
            if (Path.IsPathRooted(rawPath))
                return rawPath;

            // Check Mods/CornersOfTheRealm/Videos/<rawPath>, legacy Mods/BluePrinceCinematics/Videos/<rawPath>, then Mods/<rawPath>
            string modsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods");
            string candidate1 = Path.Combine(modsDir, "CornersOfTheRealm", "Videos", rawPath);
            if (File.Exists(candidate1)) return candidate1;

            string candidate2 = Path.Combine(modsDir, "BluePrinceCinematics", "Videos", rawPath);
            if (File.Exists(candidate2)) return candidate2;

            string candidate3 = Path.Combine(modsDir, rawPath);
            if (File.Exists(candidate3)) return candidate3;

            return Path.GetFullPath(rawPath);
        }

        private static VideoClip FindVanillaClip(string clipName)
        {
            if (!_dbSearched)
            {
                _dbSearched = true;
                try
                {
                    var dbs = Resources.FindObjectsOfTypeAll<VideosScriptableObject>();
                    if (dbs != null && dbs.Length > 0)
                        _cachedDb = dbs[0];
                }
                catch (Exception ex)
                {
                    CinematicsMod.LogWarning($"FindVanillaClip DB lookup failed: {ex.Message}");
                }
            }

            if (_cachedDb != null && _cachedDb.videoList != null)
            {
                var list = _cachedDb.videoList;
                for (int i = 0; i < list.Count; i++)
                {
                    var entry = list[i];
                    if (entry == null || string.IsNullOrEmpty(entry.name)) continue;
                    if (string.Equals(entry.name, clipName, StringComparison.OrdinalIgnoreCase) && entry.defaultClip != null)
                        return entry.defaultClip;
                }
            }

            // Fallback: scan loaded VideoClips directly (one-shot on demand, never per-frame)
            try
            {
                var clips = Resources.FindObjectsOfTypeAll<VideoClip>();
                if (clips != null)
                {
                    for (int i = 0; i < clips.Length; i++)
                    {
                        var c = clips[i];
                        if (c != null && string.Equals(c.name, clipName, StringComparison.OrdinalIgnoreCase))
                            return c;
                    }
                }
            }
            catch { }

            return null;
        }
    }
}
