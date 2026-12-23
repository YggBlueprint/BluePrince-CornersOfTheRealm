using System;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using UnityEngine;
using UnityEngine.Video;
using UnityStandardAssets.Characters.FirstPerson;

namespace BluePrinceCinematics
{
    /// <summary>
    /// Cached scene/rig lookups for BluePrinceCinematics.
    /// Automatically invalidates whenever GridManager.Instance.Pointer changes (scene/day reload)
    /// and applies a 2.5s negative-cache backoff so missing objects never cause per-frame scans.
    /// </summary>
    public static class CinematicsSceneCache
    {
        private const float NegativeBackoffSeconds = 2.5f;

        private static IntPtr _cachedGridPtr;

        // Player & cursor
        private static GameObject _playerGo;
        private static float _playerRetryAt;
        private static FirstPersonController _fpc;
        private static Camera _playerCam;

        private static PlayMakerFSM _globalManagerFsm;
        private static FsmInt _newCursorInt;
        private static float _globalManagerRetryAt;

        // Layer 13 HUD overlay camera
        private static Camera _hudOverlayCam;
        private static float _hudOverlayRetryAt;

        // Vanilla /VIDEO CAM stage
        private static GameObject _videoCamGo;
        private static Camera _videoCamCamera;
        private static AudioSource _videoCamAudio;
        private static PlayMakerFSM _videoCamFsm;
        private static GameObject _cinematicPlayerGo;
        private static VideoPlayer _videoPlayer;
        private static MeshRenderer _videoQuadRenderer;
        private static GameObject _backdropGo;
        private static GameObject _timedBlackGo;
        private static GameObject _skipCodeGo;
        private static float _videoCamRetryAt;

        public static void Invalidate()
        {
            _cachedGridPtr = IntPtr.Zero;
            _playerGo = null;
            _playerRetryAt = 0f;
            _fpc = null;
            _playerCam = null;

            _globalManagerFsm = null;
            _newCursorInt = null;
            _globalManagerRetryAt = 0f;

            _hudOverlayCam = null;
            _hudOverlayRetryAt = 0f;

            _videoCamGo = null;
            _videoCamCamera = null;
            _videoCamAudio = null;
            _videoCamFsm = null;
            _cinematicPlayerGo = null;
            _videoPlayer = null;
            _videoQuadRenderer = null;
            _backdropGo = null;
            _timedBlackGo = null;
            _skipCodeGo = null;
            _videoCamRetryAt = 0f;
        }

        private static void CheckSceneValidity()
        {
            var gm = GridManager.Instance;
            IntPtr ptr = gm != null ? gm.Pointer : IntPtr.Zero;
            if (ptr != _cachedGridPtr)
            {
                Invalidate();
                _cachedGridPtr = ptr;
            }
        }

        public static bool IsInEstateScene()
        {
            return GridManager.Instance != null;
        }

        public static GameObject GetPlayerObject()
        {
            CheckSceneValidity();
            if (_playerGo != null) return _playerGo;
            if (Time.unscaledTime < _playerRetryAt) return null;

            _playerGo = GameObject.Find("/__SYSTEM/FPS Home/FPSController - Prince");
            if (_playerGo == null)
                _playerGo = GameObject.Find("FPSController - Prince");

            if (_playerGo != null)
            {
                _fpc = _playerGo.GetComponent<FirstPersonController>();
                Transform camTf = _playerGo.transform.Find("FirstPersonCharacter");
                if (camTf != null)
                    _playerCam = camTf.GetComponent<Camera>();
            }
            else
            {
                _playerRetryAt = Time.unscaledTime + NegativeBackoffSeconds;
            }

            return _playerGo;
        }

        public static FirstPersonController GetFirstPersonController()
        {
            if (_fpc != null)
            {
                CheckSceneValidity();
                if (_fpc != null) return _fpc;
            }
            var go = GetPlayerObject();
            if (go != null && _fpc == null)
                _fpc = go.GetComponent<FirstPersonController>();
            return _fpc;
        }

        public static Camera GetPlayerCamera()
        {
            if (_playerCam != null)
            {
                CheckSceneValidity();
                if (_playerCam != null) return _playerCam;
            }
            var go = GetPlayerObject();
            if (go != null && _playerCam == null)
            {
                Transform camTf = go.transform.Find("FirstPersonCharacter");
                if (camTf != null)
                    _playerCam = camTf.GetComponent<Camera>();
            }
            return _playerCam;
        }

        public static int GetNewCursorIndex()
        {
            ResolveGlobalManager();
            return _newCursorInt != null ? _newCursorInt.Value : -1;
        }

        /// <summary>
        /// Sets /Global Manager's verified NewCursor index:
        /// 0 = 0-INVIS, 1 = 1-CURSOR, 2 = 2-CURSOR_FAINT (exploration), 3 = 3-HAND, 5 = 5-POINTER.
        /// </summary>
        public static void SetNewCursorIndex(int cursorIndex)
        {
            ResolveGlobalManager();
            if (_newCursorInt != null)
                _newCursorInt.Value = cursorIndex;
        }

        public static Camera GetHudOverlayCamera()
        {
            CheckSceneValidity();
            if (_hudOverlayCam != null) return _hudOverlayCam;
            if (Time.unscaledTime < _hudOverlayRetryAt) return null;

            GameObject go = GameObject.Find("/__SYSTEM/HUD/UI OVERLAY CAM - on top Layer 13");
            if (go != null)
                _hudOverlayCam = go.GetComponent<Camera>();

            if (_hudOverlayCam == null)
                _hudOverlayRetryAt = Time.unscaledTime + NegativeBackoffSeconds;
            return _hudOverlayCam;
        }

        private static void ResolveGlobalManager()
        {
            CheckSceneValidity();
            if (_newCursorInt != null && _globalManagerFsm != null) return;
            if (Time.unscaledTime < _globalManagerRetryAt) return;

            GameObject gmGo = GameObject.Find("/Global Manager");
            if (gmGo != null)
            {
                _globalManagerFsm = gmGo.GetComponent<PlayMakerFSM>();
                if (_globalManagerFsm != null && _globalManagerFsm.FsmVariables != null)
                    _newCursorInt = _globalManagerFsm.FsmVariables.FindFsmInt("NewCursor");
            }

            if (_newCursorInt == null)
                _globalManagerRetryAt = Time.unscaledTime + NegativeBackoffSeconds;
        }

        public struct VideoCamRig
        {
            public GameObject Root;
            public Camera Camera;
            public AudioSource AudioSource;
            public PlayMakerFSM Fsm;
            public GameObject CinematicPlayerGo;
            public VideoPlayer VideoPlayer;
            public MeshRenderer QuadRenderer;
            public GameObject BackdropGo;
            public GameObject TimedBlackGo;
            public GameObject SkipCodeGo;

            public bool IsValid =>
                Root != null && Camera != null && CinematicPlayerGo != null &&
                VideoPlayer != null && QuadRenderer != null;
        }

        public static VideoCamRig GetVideoCamRig()
        {
            CheckSceneValidity();
            if (_videoCamGo == null && Time.unscaledTime >= _videoCamRetryAt)
            {
                _videoCamGo = GameObject.Find("/VIDEO CAM");
                if (_videoCamGo != null)
                {
                    _videoCamCamera = _videoCamGo.GetComponent<Camera>();
                    _videoCamAudio = _videoCamGo.GetComponent<AudioSource>();
                    _videoCamFsm = _videoCamGo.GetComponent<PlayMakerFSM>();

                    Transform cpTf = _videoCamGo.transform.Find("Cinematic Player");
                    if (cpTf != null)
                    {
                        _cinematicPlayerGo = cpTf.gameObject;
                        _videoPlayer = _cinematicPlayerGo.GetComponent<VideoPlayer>();
                        _videoQuadRenderer = _cinematicPlayerGo.GetComponent<MeshRenderer>();

                        Transform bdTf = cpTf.Find("backdrop (cull)");
                        if (bdTf != null) _backdropGo = bdTf.gameObject;
                    }

                    Transform tbTf = _videoCamGo.transform.Find("TIMED BLACK");
                    if (tbTf != null) _timedBlackGo = tbTf.gameObject;

                    Transform scTf = _videoCamGo.transform.Find("Skip Code");
                    if (scTf != null) _skipCodeGo = scTf.gameObject;
                }
                else
                {
                    _videoCamRetryAt = Time.unscaledTime + NegativeBackoffSeconds;
                }
            }

            return new VideoCamRig
            {
                Root = _videoCamGo,
                Camera = _videoCamCamera,
                AudioSource = _videoCamAudio,
                Fsm = _videoCamFsm,
                CinematicPlayerGo = _cinematicPlayerGo,
                VideoPlayer = _videoPlayer,
                QuadRenderer = _videoQuadRenderer,
                BackdropGo = _backdropGo,
                TimedBlackGo = _timedBlackGo,
                SkipCodeGo = _skipCodeGo
            };
        }
    }
}
