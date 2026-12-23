using System;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace BluePrinceCinematics
{
    /// <summary>
    /// Standalone full-screen ScreenSpaceOverlay fade curtain (sortingOrder = 510) above Layer 13.
    /// Zero allocations once initialized; immune to scene fog, post-processing, and camera swaps.
    /// </summary>
    public static class CutsceneCurtain
    {
        private const string CanvasName = "BPCinematics_ScreenCurtainCanvas";
        private const int OverlaySortingOrder = 510;

        private static GameObject _canvasGo;
        private static Image _curtainImage;
        private static float _currentAlpha;

        public static float CurrentAlpha => _currentAlpha;

        public static void SetAlpha(float alpha)
        {
            float clamped = Mathf.Clamp01(alpha);
            _currentAlpha = clamped;

            if (clamped <= 0.0005f)
            {
                if (_canvasGo != null && _canvasGo.activeSelf)
                {
                    if (_curtainImage != null)
                        _curtainImage.color = new Color(0f, 0f, 0f, 0f);
                    _canvasGo.SetActive(false);
                }
                return;
            }

            EnsureCreated();
            if (_canvasGo == null || _curtainImage == null) return;

            if (!_canvasGo.activeSelf)
                _canvasGo.SetActive(true);
            _curtainImage.color = new Color(0f, 0f, 0f, clamped);
        }

        public static void ClearImmediate()
        {
            SetAlpha(0f);
        }

        public static void Destroy()
        {
            _currentAlpha = 0f;
            if (_canvasGo != null)
            {
                try { Object.Destroy(_canvasGo); } catch { }
            }
            _canvasGo = null;
            _curtainImage = null;
        }

        private static void EnsureCreated()
        {
            if (_canvasGo != null && _curtainImage != null) return;

            _canvasGo = new GameObject(CanvasName);
            _canvasGo.hideFlags = HideFlags.DontUnloadUnusedAsset;
            Object.DontDestroyOnLoad(_canvasGo);

            var canvas = _canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = OverlaySortingOrder;

            var scaler = _canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);

            var imgGo = new GameObject("CurtainImage");
            imgGo.transform.SetParent(_canvasGo.transform, false);

            var rt = imgGo.AddComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            _curtainImage = imgGo.AddComponent<Image>();
            _curtainImage.color = new Color(0f, 0f, 0f, 0f);
            _curtainImage.raycastTarget = false;

            _canvasGo.SetActive(false);
        }
    }
}
