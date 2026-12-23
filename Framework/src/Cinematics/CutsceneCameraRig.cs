using System;
using Il2Cpp;
using UnityEngine;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceCinematics
{
    /// <summary>
    /// Manages player freeze, dedicated cutscene camera spawning, DistanceCullingManager.referenceCamera
    /// handoff, and FirstPersonController.m_MouseLook re-synchronization so the camera never snaps back.
    /// </summary>
    public static class CutsceneCameraRig
    {
        // Verified culling mask of vanilla FirstPersonCharacter in level2 (0x0FFFFF57)
        private const int DefaultPlayerCullingMask = 268435287;

        private static bool _playerFrozen;
        private static FirstPersonController _frozenFpc;
        private static bool _savedFpcEnabled;
        private static bool _savedCanMove;
        private static bool _savedCanRotate;
        private static int _savedCursorIndex = 2;
        private static Camera _hiddenHudCam;
        private static bool _savedHudCamEnabled;

        private static GameObject _cutsceneCamGo;
        private static Camera _cutsceneCam;
        private static Camera _savedPlayerCam;
        private static bool _savedPlayerCamEnabled;
        private static Camera _savedCullingRefCam;
        private static bool _swappedCullingRef;

        public static bool IsPlayerFrozen => _playerFrozen;
        public static bool IsUsingCutsceneCamera => _cutsceneCam != null && _cutsceneCam.enabled;
        public static Camera ActiveCutsceneCamera => _cutsceneCam;

        public static void FreezePlayer(bool hideCursor = true, bool hideHud = true)
        {
            if (_playerFrozen) return;

            var fpc = CinematicsSceneCache.GetFirstPersonController();
            if (fpc != null)
            {
                _frozenFpc = fpc;
                _savedFpcEnabled = fpc.enabled;
                _savedCanMove = fpc.m_CanMove;
                _savedCanRotate = fpc.m_CanRotate;
                fpc.m_CanMove = false;
                fpc.m_CanRotate = false;
                fpc.enabled = false;
            }

            if (hideCursor)
            {
                int cur = CinematicsSceneCache.GetNewCursorIndex();
                _savedCursorIndex = cur > 0 ? cur : 2;
                CinematicsSceneCache.SetNewCursorIndex(0);
            }

            if (hideHud)
            {
                var hudCam = CinematicsSceneCache.GetHudOverlayCamera();
                if (hudCam != null)
                {
                    _hiddenHudCam = hudCam;
                    _savedHudCamEnabled = hudCam.enabled;
                    hudCam.enabled = false;
                }
            }

            _playerFrozen = true;
        }

        public static void UnfreezePlayer(bool restoreCursor = true)
        {
            ReleaseCutsceneCamera();

            if (!_playerFrozen) return;
            _playerFrozen = false;

            if (_hiddenHudCam != null)
            {
                try { _hiddenHudCam.enabled = _savedHudCamEnabled; } catch { }
                _hiddenHudCam = null;
            }

            if (_frozenFpc != null)
            {
                try
                {
                    var playerTf = _frozenFpc.transform;
                    var cam = CinematicsSceneCache.GetPlayerCamera();
                    if (playerTf != null && cam != null && _frozenFpc.m_MouseLook != null)
                    {
                        // CRITICAL: Re-sync MouseLook internal target quaternions so camera never snaps back!
                        _frozenFpc.m_MouseLook.Init(playerTf, cam.transform);
                    }
                    _frozenFpc.m_CanMove = _savedCanMove;
                    _frozenFpc.m_CanRotate = _savedCanRotate;
                    _frozenFpc.enabled = _savedFpcEnabled;
                }
                catch (Exception ex)
                {
                    CinematicsMod.LogWarning($"UnfreezePlayer restore error: {ex.Message}");
                }
            }
            _frozenFpc = null;

            if (restoreCursor)
                CinematicsSceneCache.SetNewCursorIndex(_savedCursorIndex > 0 ? _savedCursorIndex : 2);
        }

        /// <summary>
        /// Activates a dedicated cutscene Camera cloned from FirstPersonCharacter's rendering settings
        /// and updates DistanceCullingManager.referenceCamera so distant areas do not cull out.
        /// </summary>
        public static Camera AcquireCutsceneCamera(Vector3 worldPos, Quaternion worldRot, float fov = 60f)
        {
            var playerCam = CinematicsSceneCache.GetPlayerCamera();

            if (_cutsceneCamGo == null || _cutsceneCam == null)
            {
                _cutsceneCamGo = new GameObject("BPCinematics_CutsceneCamera");
                _cutsceneCam = _cutsceneCamGo.AddComponent<Camera>();
                _cutsceneCam.cullingMask = playerCam != null ? playerCam.cullingMask : DefaultPlayerCullingMask;
                _cutsceneCam.nearClipPlane = playerCam != null ? playerCam.nearClipPlane : 0.08f;
                _cutsceneCam.farClipPlane = playerCam != null ? playerCam.farClipPlane : 1000f;
                _cutsceneCam.clearFlags = playerCam != null ? playerCam.clearFlags : CameraClearFlags.Skybox;
                _cutsceneCam.backgroundColor = playerCam != null ? playerCam.backgroundColor : Color.black;
                _cutsceneCam.depth = playerCam != null ? playerCam.depth : 0f;
                _cutsceneCam.allowHDR = playerCam != null && playerCam.allowHDR;
                _cutsceneCam.allowMSAA = playerCam != null && playerCam.allowMSAA;
            }

            _cutsceneCamGo.transform.position = worldPos;
            _cutsceneCamGo.transform.rotation = worldRot;
            _cutsceneCam.fieldOfView = fov;
            _cutsceneCam.enabled = true;
            _cutsceneCamGo.SetActive(true);

            if (playerCam != null && _savedPlayerCam == null)
            {
                _savedPlayerCam = playerCam;
                _savedPlayerCamEnabled = playerCam.enabled;
                playerCam.enabled = false;
            }

            // Swap DistanceCullingManager.referenceCamera (paralleling vanilla Gemstone Cavern Add!)
            if (!_swappedCullingRef && DistanceCullingManager.exists && DistanceCullingManager.instance != null)
            {
                _savedCullingRefCam = DistanceCullingManager.instance.referenceCamera;
                DistanceCullingManager.instance.referenceCamera = _cutsceneCam;
                _swappedCullingRef = true;
            }

            return _cutsceneCam;
        }

        public static void SetCutsceneCameraPose(Vector3 worldPos, Quaternion worldRot, float fov)
        {
            if (_cutsceneCamGo == null || _cutsceneCam == null)
            {
                AcquireCutsceneCamera(worldPos, worldRot, fov);
                return;
            }
            _cutsceneCamGo.transform.position = worldPos;
            _cutsceneCamGo.transform.rotation = worldRot;
            _cutsceneCam.fieldOfView = fov;
        }

        public static void ReleaseCutsceneCamera()
        {
            if (_swappedCullingRef)
            {
                _swappedCullingRef = false;
                if (DistanceCullingManager.exists && DistanceCullingManager.instance != null)
                {
                    Camera restore = _savedCullingRefCam != null ? _savedCullingRefCam : _savedPlayerCam;
                    if (restore != null)
                        DistanceCullingManager.instance.referenceCamera = restore;
                }
                _savedCullingRefCam = null;
            }

            if (_savedPlayerCam != null)
            {
                _savedPlayerCam.enabled = _savedPlayerCamEnabled;
                _savedPlayerCam = null;
            }

            if (_cutsceneCamGo != null)
            {
                try { Object.Destroy(_cutsceneCamGo); } catch { }
                _cutsceneCamGo = null;
                _cutsceneCam = null;
            }
        }

        public static void ResetOnSceneChange()
        {
            _playerFrozen = false;
            _frozenFpc = null;
            _hiddenHudCam = null;
            _savedPlayerCam = null;
            _savedCullingRefCam = null;
            _swappedCullingRef = false;
            _cutsceneCamGo = null;
            _cutsceneCam = null;
        }
    }
}
