using System;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace BluePrinceCinematics
{
    /// <summary>
    /// Embedded runtime host for Blue Prince cinematics (hosted inside YggBp-Framework.dll):
    ///   - VideoCamCinematicPlayer: reuses vanilla /VIDEO CAM for external .mp4 (VideoSource.Url) or vanilla clips
    ///   - CutsceneDirector: declarative in-engine real-time &amp; hybrid cutscene choreographer
    /// </summary>
    public static class CinematicsMod
    {
        private static MelonLogger.Instance _log;
        private static IntPtr _lastGridPtr;

        internal static void Initialize(MelonLogger.Instance logger)
        {
            _log = logger;
            VideoCamCinematicPlayer.CleanupOrphanedTempVideos();
            LogDebug("BluePrinceCinematics runtime initialized inside YggBp-Framework (/VIDEO CAM + CutsceneDirector).");
        }

        internal static void Tick()
        {
            // Early-exit when outside Mount Holly Estate
            var gm = GridManager.Instance;
            IntPtr ptr = gm != null ? gm.Pointer : IntPtr.Zero;
            if (ptr != _lastGridPtr)
            {
                _lastGridPtr = ptr;
                if (ptr == IntPtr.Zero)
                {
                    ResetAllState();
                    return;
                }
            }

            if (ptr == IntPtr.Zero) return;

            // Zero allocations when idle
            if (VideoCamCinematicPlayer.IsPlaying)
                VideoCamCinematicPlayer.Tick();

            if (CutsceneDirector.IsPlaying)
                CutsceneDirector.Tick();
        }

        internal static void ResetAllState()
        {
            CutsceneDirector.ResetOnSceneChange();
            VideoCamCinematicPlayer.ResetOnSceneChange();
            CutsceneCameraRig.ResetOnSceneChange();
            CinematicsAudioBridge.ResetSceneState();
            CinematicsSceneCache.Invalidate();
            CutsceneCurtain.ClearImmediate();
        }

#if DEBUG
        // =====================================================================
        // Static Debug Verification Entry Points (single-expression!)
        // =====================================================================

        public static string PlayVideoFile(string mp4Path)
        {
            bool ok = VideoCamCinematicPlayer.PlayFile(mp4Path);
            return ok ? $"OK: playing file '{mp4Path}' on /VIDEO CAM" : $"ERR: failed to play '{mp4Path}'";
        }

        public static string PlayVanillaVideo(string clipName)
        {
            bool ok = VideoCamCinematicPlayer.PlayVanillaClip(clipName);
            return ok ? $"OK: playing vanilla clip '{clipName}' on /VIDEO CAM" : $"ERR: failed to play '{clipName}'";
        }

        public static string SkipActive()
        {
            if (VideoCamCinematicPlayer.IsPlaying)
            {
                VideoCamCinematicPlayer.RequestSkip();
                return "OK: skip requested on VideoCamCinematicPlayer";
            }
            if (CutsceneDirector.IsPlaying)
            {
                CutsceneDirector.Abort(restoreWorldControl: true);
                return "OK: aborted CutsceneDirector";
            }
            return "IDLE";
        }

        public static string GetStatus()
        {
            return $"videoPlaying={VideoCamCinematicPlayer.IsPlaying}({VideoCamCinematicPlayer.ActiveLabel ?? "none"}) " +
                   $"directorPlaying={CutsceneDirector.IsPlaying}({CutsceneDirector.ActiveSequenceName ?? "none"}) " +
                   $"curtainAlpha={CutsceneCurtain.CurrentAlpha:0.00} frozen={CutsceneCameraRig.IsPlayerFrozen}";
        }

        /// <summary>
        /// Built-in 4-second live verification test: gentle in-engine push-in in Entrance Hall
        /// confirming CutsceneCameraRig, DistanceCullingManager handoff, curtain fade, and MouseLook restore.
        /// </summary>
        public static string RunSmokeCameraTest()
        {
            var seq = new CutsceneSequence("SmokeCameraTest")
                .WithSkip(true, 0.5f)
                .FadeToBlack(0.35f)
                .CutCameraLookAt(
                    worldPos: new Vector3(35.0f, 3.2f, 11.2f),
                    lookAtWorldPos: new Vector3(35.0f, 1.8f, 19.5f),
                    fov: 60f)
                .FadeFromBlack(0.35f)
                .MoveCamera(
                    startPos: new Vector3(35.0f, 3.2f, 11.2f),
                    endPos: new Vector3(35.0f, 2.2f, 15.8f),
                    startLookAt: new Vector3(35.0f, 1.8f, 19.5f),
                    endLookAt: new Vector3(35.0f, 1.6f, 19.5f),
                    duration: 6.0f,
                    startFov: 60f,
                    endFov: 48f)
                .FadeToBlack(0.35f)
                .ReleaseCamera()
                .FadeFromBlack(0.45f);

            bool ok = CutsceneDirector.Play(seq);
            return ok ? "OK: SmokeCameraTest started" : "ERR: SmokeCameraTest failed to start";
        }
#endif

        internal static void LogInfo(string msg)
        {
            if (_log != null) _log.Msg($"[Cinematics] {msg}");
        }

        internal static void LogDebug(string msg)
        {
            if (_log != null && BluePrinceFramework.FrameworkCore.IsVerboseEnabled)
                _log.Msg($"[Cinematics] {msg}");
        }

        internal static void LogDebug(ref BluePrinceFramework.FrameworkCore.DebugLogHandler handler)
        {
            if (_log != null && handler.IsEnabled)
                _log.Msg($"[Cinematics] {handler.ToStringAndClear()}");
        }

        internal static void LogWarning(string msg)
        {
            if (_log != null) _log.Warning($"[Cinematics] {msg}");
        }
    }
}
