using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BluePrinceFramework.UI;
using BluePrinceRooms;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion
{
    public static partial class NativeBlueprintUi
    {
        // --------------------------------------------------------------------
        // 4a. Crisp 2D Upright Sigil Strip Indicators & Blueprint Clock & Auto-Close
        // --------------------------------------------------------------------
        private static GameObject CreateBlueprintSelectionBrackets(Transform parent, Color bracketColor, float thickness = 2.6f, float armLen = 10f)
        {
            var frameGo = CreateUiObject("HoverBrackets", parent);
            var frt = frameGo.GetComponent<RectTransform>();
            frt.anchorMin = Vector2.zero;
            frt.anchorMax = Vector2.one;
            frt.offsetMin = new Vector2(-5f, -5f);
            frt.offsetMax = new Vector2(5f, 5f);

            // Subtle luminous backing glow + 4 crisp white-gold L-corner brackets (clear on both mouse & controller)
            var glow = CreateFullStretchRawImage("Glow", frt, _texWhite, new Color(1.0f, 0.94f, 0.56f, 0.16f));
            glow.raycastTarget = false;

            void AddCorner(string name, Vector2 anchor, Vector2 pivot, Vector2 hSize, Vector2 vSize)
            {
                var h = CreateRawImage(name + "_H", frt, Vector2.zero, hSize, _texWhite, bracketColor);
                h.raycastTarget = false;
                h.rectTransform.anchorMin = anchor;
                h.rectTransform.anchorMax = anchor;
                h.rectTransform.pivot = pivot;
                h.rectTransform.anchoredPosition = Vector2.zero;

                var v = CreateRawImage(name + "_V", frt, Vector2.zero, vSize, _texWhite, bracketColor);
                v.raycastTarget = false;
                v.rectTransform.anchorMin = anchor;
                v.rectTransform.anchorMax = anchor;
                v.rectTransform.pivot = pivot;
                v.rectTransform.anchoredPosition = Vector2.zero;
            }

            AddCorner("TL", new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(armLen, thickness), new Vector2(thickness, armLen));
            AddCorner("TR", new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(armLen, thickness), new Vector2(thickness, armLen));
            AddCorner("BL", new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(armLen, thickness), new Vector2(thickness, armLen));
            AddCorner("BR", new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(armLen, thickness), new Vector2(thickness, armLen));

            frameGo.SetActive(false);
            return frameGo;
        }

        public static void SetSigilIndicator(int index, Rect iconScreenRect, bool attuned, MoraJaiColor[] moraJaiCorners, bool hovered = false)
        {
            if (index < 0 || index > 8) return;
            if (!attuned)
            {
                if (index < _sigilIndicators.Count && _sigilIndicators[index].Root != null)
                    _sigilIndicators[index].Root.SetActive(false);
                return;
            }
            if (!EnsureCanvas()) return;
            EnsureAssets();

            while (_sigilIndicators.Count <= index)
            {
                var rootGo = CreateUiObject($"CotR_SigilInd_{_sigilIndicators.Count}", _canvasRect);
                var rt = rootGo.GetComponent<RectTransform>();
                rt.anchorMin = new Vector2(0.5f, 0.5f);
                rt.anchorMax = new Vector2(0.5f, 0.5f);
                rt.sizeDelta = new Vector2(64f, 24f);

                // Sleek understated pale-gold underline + tiny centered diamond pip neatly below the icon bounds
                var barGo = CreateUiObject("AttunedUnderline", rt);
                var barRt = barGo.GetComponent<RectTransform>();
                barRt.anchorMin = new Vector2(0.5f, 0.5f);
                barRt.anchorMax = new Vector2(0.5f, 0.5f);
                barRt.anchoredPosition = Vector2.zero;
                barRt.sizeDelta = new Vector2(38f, 10f);
                var barFill = CreateRawImage("Bar", barRt, Vector2.zero, new Vector2(30f, 2.5f), _texWhite, new Color(0.98f, 0.86f, 0.42f, 0.95f));
                var pip = CreateRawImage("Pip", barRt, Vector2.zero, new Vector2(6.5f, 6.5f), _texWhite, new Color(1.0f, 0.94f, 0.65f, 1f));
                pip.rectTransform.localEulerAngles = new Vector3(0f, 0f, 45f);
                barGo.SetActive(false);

                // Crisp luminous Blueprint selection bracket frame centered over the Sigil icon when hovered/selected
                var hoverHolder = CreateUiObject("SigilHoverHolder", rt);
                var hoverHolderRt = hoverHolder.GetComponent<RectTransform>();
                hoverHolderRt.anchorMin = new Vector2(0.5f, 0.5f);
                hoverHolderRt.anchorMax = new Vector2(0.5f, 0.5f);
                hoverHolderRt.sizeDelta = new Vector2(56f, 56f);
                var hoverFrame = CreateBlueprintSelectionBrackets(hoverHolderRt, new Color(1.0f, 0.96f, 0.62f, 0.98f), thickness: 2.8f, armLen: 12f);

                // 4 tiny crisp upright Mora-Jai corner pips tucked cleanly right below the underline
                var pips = new RawImage[4];
                Vector2[] pipOffsets =
                {
                    new Vector2(-13.5f, -11f),
                    new Vector2(-4.5f,  -11f),
                    new Vector2( 4.5f,  -11f),
                    new Vector2( 13.5f, -11f)
                };
                for (int k = 0; k < 4; k++)
                {
                    pips[k] = CreateRawImage($"MJPip_{k}", rt, pipOffsets[k], new Vector2(6f, 6f), _texWhite, Color.clear);
                    pips[k].gameObject.SetActive(false);
                }

                rootGo.SetActive(false);
                _sigilIndicators.Add(new SigilIndicatorSlot
                {
                    Root = rootGo,
                    Rect = rt,
                    AttunedBar = barGo,
                    BarFillRect = barFill.rectTransform,
                    BarFillImg = barFill,
                    PipImg = pip,
                    HoverFrameGo = hoverFrame,
                    HoverFrameRect = hoverHolderRt,
                    MoraJaiPips = pips
                });
            }

            var slot = _sigilIndicators[index];
            Vector2 canvasSz = _canvasRect.sizeDelta;
            float sw = Mathf.Max(1f, Screen.width);
            float sh = Mathf.Max(1f, Screen.height);

            // Anchor directly centered horizontally on iconScreenRect.center.x, right beneath iconScreenRect.yMin!
            float cx = (iconScreenRect.center.x / sw - 0.5f) * canvasSz.x;
            float bottomY = (iconScreenRect.yMin / sh - 0.5f) * canvasSz.y - 7f;
            float iconCenterY = (iconScreenRect.center.y / sh - 0.5f) * canvasSz.y;
            slot.Rect.anchoredPosition = new Vector2(cx, bottomY);

            float iconCanvasW = (iconScreenRect.width / sw) * canvasSz.x;
            float iconCanvasH = (iconScreenRect.height / sh) * canvasSz.y;
            if (slot.BarFillRect != null)
                slot.BarFillRect.sizeDelta = new Vector2(Mathf.Clamp(iconCanvasW * (hovered ? 0.92f : 0.72f), 20f, 52f), hovered ? 3.5f : 2.5f);
            if (slot.BarFillImg != null)
                slot.BarFillImg.color = hovered ? new Color(1.0f, 0.98f, 0.72f, 1.0f) : new Color(0.98f, 0.86f, 0.42f, 0.95f);
            if (slot.PipImg != null)
            {
                slot.PipImg.color = hovered ? Color.white : new Color(1.0f, 0.94f, 0.65f, 1f);
                slot.PipImg.rectTransform.sizeDelta = hovered ? new Vector2(8.5f, 8.5f) : new Vector2(6.5f, 6.5f);
            }
            if (slot.HoverFrameRect != null && slot.HoverFrameGo != null)
            {
                slot.HoverFrameRect.anchoredPosition = new Vector2(0f, iconCenterY - bottomY);
                slot.HoverFrameRect.sizeDelta = new Vector2(Mathf.Clamp(iconCanvasW, 38f, 76f), Mathf.Clamp(iconCanvasH, 38f, 76f));
                if (slot.HoverFrameGo.activeSelf != hovered)
                    slot.HoverFrameGo.SetActive(hovered);
            }

            slot.AttunedBar.SetActive(true);

            // Keep the Sigil strip clean — no corner squares beneath the Mora-Jai icon
            for (int k = 0; k < 4; k++)
            {
                if (slot.MoraJaiPips[k].gameObject.activeSelf)
                    slot.MoraJaiPips[k].gameObject.SetActive(false);
            }

            if (!slot.Root.activeSelf) slot.Root.SetActive(true);
        }

        public static void HideSigilIndicators()
        {
            for (int i = 0; i < _sigilIndicators.Count; i++)
            {
                if (_sigilIndicators[i].Root != null && _sigilIndicators[i].Root.activeSelf)
                    _sigilIndicators[i].Root.SetActive(false);
            }
        }

        // --------------------------------------------------------------------
        // 4a-2. Expansion Permanent Unlock Blueprint Icons & Cinematic / Inspect Overlays
        // --------------------------------------------------------------------
        public static void SetPermanentUnlockIcon(int slotIndex, Rect screenRectPx, Texture2D iconTex, bool hovered)
        {
            if (slotIndex < 0 || slotIndex > 12 || iconTex == null) return;
            if (!EnsureCanvas()) return;
            EnsureAssets();

            while (_permUnlockIcons.Count <= slotIndex)
            {
                var img = CreateRawImage(
                    $"CotR_PermUnlockIcon_{_permUnlockIcons.Count}",
                    _canvasRect,
                    Vector2.zero,
                    new Vector2(38f, 38f),
                    iconTex,
                    new Color(0.95f, 0.97f, 1.0f, 0.94f));
                img.gameObject.SetActive(false);
                _permUnlockIcons.Add(new PermUnlockIconSlot
                {
                    Root = img.gameObject,
                    Rect = img.rectTransform,
                    Img = img
                });
            }

            var slot = _permUnlockIcons[slotIndex];
            Vector2 canvasSz = _canvasRect.sizeDelta;
            float sw = Mathf.Max(1f, Screen.width);
            float sh = Mathf.Max(1f, Screen.height);

            float cx = (screenRectPx.center.x / sw - 0.5f) * canvasSz.x;
            float cy = (screenRectPx.center.y / sh - 0.5f) * canvasSz.y;
            float cw = Mathf.Clamp((screenRectPx.width / sw) * canvasSz.x, 22f, 64f);
            float ch = Mathf.Clamp((screenRectPx.height / sh) * canvasSz.y, 22f, 64f);

            slot.Rect.anchoredPosition = new Vector2(cx, cy);
            slot.Rect.sizeDelta = new Vector2(cw, ch);
            slot.Rect.localScale = Vector3.one;
            if (slot.Img.texture != iconTex) slot.Img.texture = iconTex;
            slot.Img.color = hovered
                ? new Color(1.00f, 0.94f, 0.52f, 1.0f)
                : new Color(0.95f, 0.97f, 1.0f, 0.94f);

            if (!slot.Root.activeSelf) slot.Root.SetActive(true);
        }

        public static void HidePermanentUnlockIconsFrom(int startIndex)
        {
            int start = Mathf.Max(0, startIndex);
            for (int i = start; i < _permUnlockIcons.Count; i++)
            {
                if (_permUnlockIcons[i].Root != null && _permUnlockIcons[i].Root.activeSelf)
                    _permUnlockIcons[i].Root.SetActive(false);
            }
        }

        public static void HidePermanentUnlockIcons()
        {
            HidePermanentUnlockIconsFrom(0);
            HideMountHollyCrestIcon();
        }

        public static void SetMountHollyCrestIcon(Rect screenRectPx, Texture2D iconTex, bool active, bool hovered)
        {
            if (iconTex == null) return;
            if (!EnsureCanvas()) return;
            EnsureAssets();

            if (_mountHollyCrestIcon == null || _mountHollyCrestIcon.Root == null)
            {
                var img = CreateRawImage(
                    "CotR_MountHollyCrestIcon",
                    _canvasRect,
                    Vector2.zero,
                    new Vector2(46f, 46f),
                    iconTex,
                    new Color(0.97f, 0.99f, 1.00f, 1.00f));
                img.gameObject.SetActive(false);
                _mountHollyCrestIcon = new PermUnlockIconSlot
                {
                    Root = img.gameObject,
                    Rect = img.rectTransform,
                    Img = img
                };
            }

            Vector2 canvasSz = _canvasRect.sizeDelta;
            float sw = Mathf.Max(1f, Screen.width);
            float sh = Mathf.Max(1f, Screen.height);

            float cx = (screenRectPx.center.x / sw - 0.5f) * canvasSz.x;
            float cy = (screenRectPx.center.y / sh - 0.5f) * canvasSz.y;
            float cw = Mathf.Clamp((screenRectPx.width / sw) * canvasSz.x, 28f, 76f);
            float ch = Mathf.Clamp((screenRectPx.height / sh) * canvasSz.y, 28f, 76f);

            _mountHollyCrestIcon.Rect.anchoredPosition = new Vector2(cx, cy);
            _mountHollyCrestIcon.Rect.sizeDelta = new Vector2(cw, ch);
            _mountHollyCrestIcon.Rect.localScale = Vector3.one;
            if (_mountHollyCrestIcon.Img.texture != iconTex) _mountHollyCrestIcon.Img.texture = iconTex;
            _mountHollyCrestIcon.Img.color = (active && hovered)
                ? new Color(1.00f, 0.94f, 0.52f, 1.0f)
                : new Color(0.97f, 0.99f, 1.00f, 1.00f);

            if (!_mountHollyCrestIcon.Root.activeSelf) _mountHollyCrestIcon.Root.SetActive(true);
        }

        public static void HideMountHollyCrestIcon()
        {
            if (_mountHollyCrestIcon != null && _mountHollyCrestIcon.Root != null && _mountHollyCrestIcon.Root.activeSelf)
                _mountHollyCrestIcon.Root.SetActive(false);
            SetSigilIndicator(8, default, false, null);
        }

        /// <summary>
        /// Presents the full-screen vanilla-style Permanent Addition unlock screen (matching Apple Orchard /
        /// Gemstone Cavern: pure black backdrop, stylized hand-inked architectural vignette on the left,
        /// Versica brush-script title + Hand Script SDF copy on the right). Renders strictly above CotR_ScreenCurtain.
        /// </summary>
        public static void ShowPermanentUnlockBanner(
            Texture2D artTex,
            string eyebrow,
            string title,
            string unlockedLine1,
            string unlockedLine2,
            string benefitDescription)
        {
            if (!EnsureCanvas()) return;
            EnsureAssets();
            EnsureFonts();

            if (_permUnlockBannerGo != null)
            {
                Object.Destroy(_permUnlockBannerGo);
                _permUnlockBannerGo = null;
                _permUnlockBannerCg = null;
            }

            _permUnlockBannerGo = CreateUiObject("CotR_PermanentUnlockBanner", _canvasRect);
            var rootRt = _permUnlockBannerGo.GetComponent<RectTransform>();
            rootRt.anchorMin = Vector2.zero;
            rootRt.anchorMax = Vector2.one;
            rootRt.offsetMin = Vector2.zero;
            rootRt.offsetMax = Vector2.zero;

            _permUnlockBannerCg = _permUnlockBannerGo.AddComponent<CanvasGroup>();
            _permUnlockBannerCg.alpha = 1f;
            _permUnlockBannerCg.interactable = false;
            _permUnlockBannerCg.blocksRaycasts = false;

            BuildPermanentUnlockComposition(rootRt, artTex, eyebrow, title, unlockedLine1, unlockedLine2, benefitDescription);
            _permUnlockBannerGo.transform.SetAsLastSibling();
        }

        public static void SetPermanentUnlockBannerAlpha(float alpha)
        {
            if (_permUnlockBannerCg != null)
                _permUnlockBannerCg.alpha = Mathf.Clamp01(alpha);
            if (_permUnlockBannerGo != null && _permUnlockBannerGo.activeSelf)
                _permUnlockBannerGo.transform.SetAsLastSibling();
        }

        public static void HidePermanentUnlockBanner()
        {
            if (_permUnlockBannerGo != null)
            {
                Object.Destroy(_permUnlockBannerGo);
                _permUnlockBannerGo = null;
                _permUnlockBannerCg = null;
            }
        }

        /// <summary>
        /// Opens the Blueprint (`Tab`) Menu click-to-inspect overlay for an unlocked expansion Permanent Addition
        /// (paralleling vanilla's ORCHARD / GEMSTONE / WEST GATE inspect cards under INVENTORY INSPECT).
        /// </summary>
        public static void ShowPermanentUnlockInspectOverlay(
            string ownerKey,
            Texture2D artTex,
            string eyebrow,
            string title,
            string unlockedLine1,
            string unlockedLine2,
            string benefitDescription,
            bool closeWhenBlueprintCloses = true,
            Action onClose = null)
        {
            if (!PrepareCanvasModal(ownerKey, closeWhenBlueprintCloses, onClose, scrimAlpha: 0.94f)) return;

            var contentGo = CreateUiObject("PermUnlockInspectContent", _activeModalRoot.transform);
            _activeContentRect = contentGo.GetComponent<RectTransform>();
            _activeContentRect.anchorMin = new Vector2(0.5f, 0.5f);
            _activeContentRect.anchorMax = new Vector2(0.5f, 0.5f);
            _activeContentRect.anchoredPosition = Vector2.zero;
            _activeContentRect.sizeDelta = new Vector2(1680f, 840f);

            BuildPermanentUnlockComposition(_activeContentRect, artTex, eyebrow, title, unlockedLine1, unlockedLine2, benefitDescription);
        }

        private static void BuildPermanentUnlockComposition(
            RectTransform parent,
            Texture2D artTex,
            string eyebrow,
            string title,
            string unlockedLine1,
            string unlockedLine2,
            string benefitDescription)
        {
            // Left half: hand-inked architectural vignette floating cleanly on pitch black
            if (artTex != null)
            {
                float maxW = 840f;
                float maxH = 650f;
                float aspect = artTex.width / (float)Mathf.Max(1, artTex.height);
                float w = maxW;
                float h = w / Mathf.Max(0.25f, aspect);
                if (h > maxH)
                {
                    h = maxH;
                    w = h * aspect;
                }

                CreateRawImage(
                    "UnlockArtwork",
                    parent,
                    new Vector2(-395f, -8f),
                    new Vector2(w, h),
                    artTex,
                    Color.white);
            }

            // Right half: exact Apple Orchard / Gemstone Cavern typographic hierarchy
            const float rx = 415f;
            const float rw = 820f;

            if (!string.IsNullOrWhiteSpace(eyebrow))
            {
                CreateCanvasText(
                    "Eyebrow",
                    parent,
                    new Vector2(rx, 206f),
                    new Vector2(rw, 44f),
                    eyebrow.ToUpperInvariant(),
                    UiFontKind.Serif,
                    26f,
                    new Color(0.95f, 0.96f, 0.98f, 0.96f),
                    TextAlignmentOptions.Center,
                    FontStyles.Bold,
                    charSpacing: 6f);
            }

            var titleTmp = CreateCanvasText(
                "Title",
                parent,
                new Vector2(rx, 118f),
                new Vector2(rw, 134f),
                title ?? "",
                UiFontKind.BrushScript,
                96f,
                Color.white,
                TextAlignmentOptions.Center,
                FontStyles.Normal,
                charSpacing: 1.5f);
            titleTmp.enableAutoSizing = true;
            titleTmp.fontSizeMin = 52f;
            titleTmp.fontSizeMax = 98f;
            titleTmp.enableWordWrapping = false;

            if (!string.IsNullOrWhiteSpace(unlockedLine1))
            {
                CreateCanvasText(
                    "UnlockedLine1",
                    parent,
                    new Vector2(rx, 14f),
                    new Vector2(rw, 58f),
                    unlockedLine1,
                    UiFontKind.Serif,
                    24f,
                    new Color(0.95f, 0.96f, 0.98f, 0.96f),
                    TextAlignmentOptions.Center,
                    FontStyles.Normal,
                    charSpacing: 3.5f);
            }

            if (!string.IsNullOrWhiteSpace(unlockedLine2))
            {
                CreateCanvasText(
                    "UnlockedLine2",
                    parent,
                    new Vector2(rx, -30f),
                    new Vector2(rw, 48f),
                    unlockedLine2,
                    UiFontKind.Serif,
                    23f,
                    new Color(0.93f, 0.95f, 0.98f, 0.94f),
                    TextAlignmentOptions.Center,
                    FontStyles.Normal,
                    charSpacing: 3.5f);
            }

            if (!string.IsNullOrWhiteSpace(benefitDescription))
            {
                float descY = string.IsNullOrWhiteSpace(unlockedLine2) ? -114f : -158f;
                var descTmp = CreateCanvasText(
                    "BenefitDescription",
                    parent,
                    new Vector2(rx, descY),
                    new Vector2(rw - 60f, 150f),
                    benefitDescription,
                    UiFontKind.Prose,
                    29f,
                    new Color(0.94f, 0.96f, 0.99f, 0.96f),
                    TextAlignmentOptions.Center,
                    FontStyles.Normal,
                    charSpacing: 1.0f);
                descTmp.lineSpacing = 12f;
            }
        }

        public static Texture2D LoadEmbeddedPermanentUnlockPng(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return null;
            if (_permUnlockTexCache.TryGetValue(fileName, out var cached) && cached != null)
                return cached;

            try
            {
                string resName = "BluePrinceExpansion.PermanentUnlocks." + fileName;
                byte[] bytes = BluePrinceFramework.Assets.EmbeddedAssetLoader.ReadBytes(Assembly.GetExecutingAssembly(), resName);
                if (bytes == null || bytes.Length == 0) return null;

                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false)
                {
                    name = "CotR_PermUnlock_" + fileName,
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };

                if (!ImageConversion.LoadImage(tex, bytes, markNonReadable: false))
                {
                    Object.Destroy(tex);
                    return null;
                }

                _permUnlockTexCache[fileName] = tex;
                return tex;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[NativeBlueprintUi] Failed loading embedded permanent unlock asset '{fileName}': {ex.Message}");
                return null;
            }
        }

        private static void ClearErajaWatchRefs(bool fadeAmbience)
        {
            if (fadeAmbience && _erajaStartedSacredAmbience)
                World.ExpansionAudioService.FadeGroup("The Sacred Hour Ambience", 0f, 3.0f, play: false);

            _erajaEmblemRect = null;
            _erajaHourHandRect = null;
            _erajaMinHandRect = null;
            _erajaHourShadowRect = null;
            _erajaMinShadowRect = null;
            _erajaMoonGlowImg = null;
            _erajaKeyGlintImg = null;
            _erajaKeyGlintRect = null;
            _erajaKeyGlintBasePos = Vector2.zero;
            _erajaDustCoverGo = null;
            _erajaDustCoverRect = null;
            _erajaKeyCaretGo = null;
            _erajaKeyCaretRect = null;
            _erajaKeyControllerFocused = false;
            _erajaLastClockMinutes = -1f;
            _erajaPrevObservedMinutes = -1f;
            _erajaSacredGlowAlpha = 0f;
            _erajaStrikePulse = 0f;
            _erajaPendingBellTimer = -1f;
            _erajaSacredActive = false;
            _erajaCoverOpen = false;
            _erajaFlipProgress = 0f;
            _erajaWatchHovered = false;
            _erajaStartedSacredAmbience = false;
        }

        private static bool IsErajaSacredInteractive()
        {
            return _erajaEmblemRect != null && _erajaDustCoverGo != null && (_erajaSacredActive || _erajaCoverOpen);
        }

#if DEBUG
        public static bool DebugToggleErajaSacredCover()
        {
            if (!IsErajaSacredInteractive()) return false;
            ToggleErajaSacredDustCover();
            return _erajaCoverOpen;
        }

        public static string DebugGetErajaSacredState()
        {
            float mins = Powers.ErajaAlarmClock.GetLiveElapsedManorMinutes();
            bool caretOn = _erajaKeyCaretGo != null && _erajaKeyCaretGo.activeSelf;
            return $"open={_erajaEmblemRect != null} mins={mins:F2} sacred={_erajaSacredActive} glow={_erajaSacredGlowAlpha:F2} cover={_erajaCoverOpen} flip={_erajaFlipProgress:F2} hovered={_erajaWatchHovered} keyFocused={_erajaKeyControllerFocused} caretActive={caretOn}";
        }
#endif

        private static void ToggleErajaSacredDustCover()
        {
            if (_erajaDustCoverGo == null) return;
            _erajaCoverOpen = !_erajaCoverOpen;
            if (_erajaCoverOpen)
            {
                World.ExpansionAudioService.PlayOneShot2D("Winding_Dial_3", 0.40f, 1.08f, World.MixerBus.Gameplay);
                World.ExpansionAudioService.PlayOneShot2D("Sigil_Winding_Dial_5", 0.30f, 1.15f, World.MixerBus.Gameplay);
            }
            else
            {
                World.ExpansionAudioService.PlayOneShot2D("Winding_Dial_3", 0.30f, 0.90f, World.MixerBus.Gameplay);
            }
        }

        private static void AttachErajaAnalogHands(RectTransform emblemRect, float emblemSize)
        {
            if (emblemRect == null) return;

            var texHour = LoadEmbeddedMementoPng("eraja_hand_hour.png");
            var texMin = LoadEmbeddedMementoPng("eraja_hand_minute.png");
            var texCap = LoadEmbeddedMementoPng("eraja_pivot_cap.png");
            if (texHour == null || texMin == null) return;

            var texMoonGlow = LoadEmbeddedMementoPng("eraja_sacred_moon_glow.png");
            var texKeyGlint = LoadEmbeddedMementoPng("eraja_sacred_key_glint.png");
            var texDustCover = LoadEmbeddedMementoPng("eraja_sacred_cover.png");

            Vector2 centerPos = new Vector2(ErajaDialCenterOffsetNormX * emblemSize, ErajaDialCenterOffsetNormY * emblemSize);
            Vector2 shadowShift = new Vector2(2.8f, -3.5f) * (emblemSize / 512f);
            Vector3 dialEuler = new Vector3(0f, 0f, ErajaDialPlanePhiDeg);
            Vector3 dialScale = new Vector3(ErajaDialPlaneScaleX, ErajaDialPlaneScaleY, 1f);
            Vector2 spriteSize = new Vector2(emblemSize, emblemSize);
            Color shadowTint = new Color(0.07f, 0.05f, 0.03f, 0.34f);

            // 0. Rogue Moon Sacred Hour violet-gold luminescence (renders beneath brass hands!)
            _erajaMoonGlowImg = null;
            if (texMoonGlow != null)
            {
                _erajaMoonGlowImg = CreateRawImage(
                    "ErajaSacredMoonGlow",
                    emblemRect,
                    Vector2.zero,
                    spriteSize,
                    texMoonGlow,
                    new Color(1f, 1f, 1f, 0f));
                _erajaMoonGlowImg.raycastTarget = false;
            }

            // 1. Subtle drop-shadow plane shifted down-right in watch-face space
            var shadowPlaneGo = CreateUiObject("ErajaDialShadowPlane", emblemRect);
            var shadowPlaneRt = shadowPlaneGo.GetComponent<RectTransform>();
            shadowPlaneRt.anchorMin = new Vector2(0.5f, 0.5f);
            shadowPlaneRt.anchorMax = new Vector2(0.5f, 0.5f);
            shadowPlaneRt.pivot = new Vector2(0.5f, 0.5f);
            shadowPlaneRt.anchoredPosition = centerPos + shadowShift;
            shadowPlaneRt.sizeDelta = Vector2.zero;
            shadowPlaneRt.localEulerAngles = dialEuler;
            shadowPlaneRt.localScale = dialScale;

            var hourShadowImg = CreateRawImage("HourHandShadow", shadowPlaneRt, Vector2.zero, spriteSize, texHour, shadowTint);
            var minShadowImg = CreateRawImage("MinuteHandShadow", shadowPlaneRt, Vector2.zero, spriteSize, texMin, shadowTint);
            if (texCap != null)
            {
                var capShadowImg = CreateRawImage("PivotCapShadow", shadowPlaneRt, Vector2.zero, spriteSize, texCap, shadowTint);
                capShadowImg.rectTransform.localEulerAngles = new Vector3(0f, 0f, ErajaDialPlanePsiDeg);
            }

            // 2. Main perspective-foreshortened dial plane holding crisp burnished brass hands + center boss
            var dialPlaneGo = CreateUiObject("ErajaDialPlane", emblemRect);
            var dialPlaneRt = dialPlaneGo.GetComponent<RectTransform>();
            dialPlaneRt.anchorMin = new Vector2(0.5f, 0.5f);
            dialPlaneRt.anchorMax = new Vector2(0.5f, 0.5f);
            dialPlaneRt.pivot = new Vector2(0.5f, 0.5f);
            dialPlaneRt.anchoredPosition = centerPos;
            dialPlaneRt.sizeDelta = Vector2.zero;
            dialPlaneRt.localEulerAngles = dialEuler;
            dialPlaneRt.localScale = dialScale;

            var hourImg = CreateRawImage("HourHand", dialPlaneRt, Vector2.zero, spriteSize, texHour, Color.white);
            var minImg = CreateRawImage("MinuteHand", dialPlaneRt, Vector2.zero, spriteSize, texMin, Color.white);
            if (texCap != null)
            {
                var capImg = CreateRawImage("PivotCap", dialPlaneRt, Vector2.zero, spriteSize, texCap, Color.white);
                capImg.rectTransform.localEulerAngles = new Vector3(0f, 0f, ErajaDialPlanePsiDeg);
            }

            // 3. Winding-key specular glint (appears during Sacred Hour 1:30-1:59 PM as a subtle tactile cue!)
            _erajaKeyGlintImg = null;
            _erajaKeyGlintRect = null;
            if (texKeyGlint != null)
            {
                _erajaKeyGlintBasePos = new Vector2(ErajaKeyGlintOffsetNormX * emblemSize, ErajaKeyGlintOffsetNormY * emblemSize);
                float glintSize = emblemSize * (98f / 512f);
                _erajaKeyGlintImg = CreateRawImage(
                    "ErajaSacredKeyGlint",
                    emblemRect,
                    _erajaKeyGlintBasePos,
                    new Vector2(glintSize, glintSize),
                    texKeyGlint,
                    new Color(1f, 1f, 1f, 0f));
                _erajaKeyGlintImg.raycastTarget = false;
                _erajaKeyGlintRect = _erajaKeyGlintImg.rectTransform;
            }

            // 4. Hidden antique brushed-brass inner dust cover with Mary's Erajan inscription (flips open on click at 1:30!)
            _erajaDustCoverGo = null;
            _erajaDustCoverRect = null;
            if (texDustCover != null && emblemRect.parent != null)
            {
                var coverImg = CreateRawImage(
                    "ErajaSacredDustCover",
                    emblemRect.parent,
                    emblemRect.anchoredPosition,
                    spriteSize,
                    texDustCover,
                    Color.white);
                coverImg.raycastTarget = false;
                _erajaDustCoverRect = coverImg.rectTransform;
                _erajaDustCoverRect.localScale = new Vector3(0f, 1f, 1f);
                _erajaDustCoverGo = coverImg.gameObject;
                _erajaDustCoverGo.SetActive(false);

                // 5. Crisp white downward caret above the winding key (or flipped cover) when focused via controller
                _erajaKeyCaretGo = CreateDownCaretMarker("ErajaKeyFocusCaret", emblemRect.parent, new Vector2(24f, 18f), out _erajaKeyCaretRect);
                _erajaKeyCaretGo.SetActive(false);
            }

            _erajaEmblemRect = emblemRect;
            _erajaHourShadowRect = hourShadowImg.rectTransform;
            _erajaMinShadowRect = minShadowImg.rectTransform;
            _erajaHourHandRect = hourImg.rectTransform;
            _erajaMinHandRect = minImg.rectTransform;
            _erajaKeyControllerFocused = false;
            _erajaLastClockMinutes = -1f;
            _erajaCoverOpen = false;
            _erajaFlipProgress = 0f;
            _erajaWatchHovered = false;
            _erajaPendingBellTimer = -1f;
            _erajaStrikePulse = 0f;
            _erajaStartedSacredAmbience = false;

            float initialMins = Powers.ErajaAlarmClock.GetLiveElapsedManorMinutes();
            _erajaPrevObservedMinutes = initialMins;
            _erajaSacredActive = initialMins >= ErajaSacredStartMinutes && initialMins < ErajaSacredEndMinutes;
            _erajaSacredGlowAlpha = _erajaSacredActive ? 0.35f : 0f;
            if (_erajaSacredActive)
            {
                // Soft hairspring click when opening the pocket watch during the Sacred Hour
                World.ExpansionAudioService.PlayOneShot2D("Winding_Dial_3", 0.26f, 1.15f, World.MixerBus.Gameplay);
            }

            TickErajaWatchHands(force: true);
        }

        private static void TickErajaWatchHands(bool force = false)
        {
            if (_erajaHourHandRect == null && _erajaMinHandRect == null) return;

            float elapsedMinutes = Powers.ErajaAlarmClock.GetLiveElapsedManorMinutes();
            float dt = Mathf.Min(0.1f, Time.unscaledDeltaTime);

            // 1. Update analog watch hand rotation whenever time advances >= 0.02 min
            if (force || Mathf.Abs(elapsedMinutes - _erajaLastClockMinutes) >= 0.02f)
            {
                _erajaLastClockMinutes = elapsedMinutes;
                float totalMins = 480.0f + Mathf.Max(0f, elapsedMinutes); // 8:00 AM = 480 min
                float minAngleDeg = (totalMins % 60f) * 6f;
                float hourAngleDeg = ((totalMins / 60f) % 12f) * 30f;

                Vector3 hourEuler = new Vector3(0f, 0f, ErajaDialPlanePsiDeg - hourAngleDeg);
                Vector3 minEuler = new Vector3(0f, 0f, ErajaDialPlanePsiDeg - minAngleDeg);

                if (_erajaHourHandRect != null) _erajaHourHandRect.localEulerAngles = hourEuler;
                if (_erajaMinHandRect != null) _erajaMinHandRect.localEulerAngles = minEuler;
                if (_erajaHourShadowRect != null) _erajaHourShadowRect.localEulerAngles = hourEuler;
                if (_erajaMinShadowRect != null) _erajaMinShadowRect.localEulerAngles = minEuler;
            }

            // 2. Detect live Sacred Hour strike (crossing 1:30 PM / 330.0 min while inspecting the watch!)
            bool crossedSacredHourLive = _erajaPrevObservedMinutes >= 0f &&
                                         _erajaPrevObservedMinutes < ErajaSacredStartMinutes &&
                                         elapsedMinutes >= ErajaSacredStartMinutes &&
                                         elapsedMinutes < ErajaSacredEndMinutes;
            _erajaPrevObservedMinutes = elapsedMinutes;
            _erajaSacredActive = elapsedMinutes >= ErajaSacredStartMinutes && elapsedMinutes < ErajaSacredEndMinutes;

            if (crossedSacredHourLive)
            {
                _erajaStrikePulse = 1.0f;
                _erajaPendingBellTimer = 0.55f;
                World.ExpansionAudioService.PlayLayeredCue("Eraja Sacred Hour Chime", ErajaSacredHourStrikeLayers, World.MixerBus.BackgroundFx);
                if (World.ExpansionAudioService.PlayVanillaGroup("The Sacred Hour Ambience", fadeIn: 4.5f, oncePerDay: false, targetVolume: 0.14f))
                    _erajaStartedSacredAmbience = true;
                ExpansionCore.DebugInfo($"[NativeBlueprintUi] Eraja pocket watch struck the Sacred Hour ({Powers.ErajaAlarmClock.FormatElapsedMinutes(elapsedMinutes)}) live — Rogue Moon illuminated & dust cover unlatched!");
            }

            // 3. Delayed distant reverberant Manor bell (~0.55s after miniature pocket-watch chime)
            if (_erajaPendingBellTimer > 0f)
            {
                _erajaPendingBellTimer -= dt;
                if (_erajaPendingBellTimer <= 0f)
                {
                    _erajaPendingBellTimer = -1f;
                    var player = ExpansionSceneCache.GetPlayerTransform();
                    Vector3 bellPos = player != null ? player.position + Vector3.up * 8.0f : Vector3.up * 8.0f;
                    World.ExpansionAudioService.PlayReverbOneShot(
                        "Dinner Bell",
                        bellPos,
                        0.30f,
                        0.68f,
                        AudioReverbPreset.StoneCorridor,
                        1.0f,
                        32.0f,
                        World.MixerBus.BackgroundFx);
                }
            }

            // 4. Smoothly animate Rogue Moon violet-gold luminescence & brass winding-key glint
            float targetGlow = _erajaSacredActive ? 1f : 0f;
            float fadeRate = _erajaSacredActive ? 1.45f : 0.85f;
            _erajaSacredGlowAlpha = Mathf.MoveTowards(_erajaSacredGlowAlpha, targetGlow, dt * fadeRate);
            if (_erajaStrikePulse > 0f)
                _erajaStrikePulse = Mathf.Max(0f, _erajaStrikePulse - dt * 0.68f);

            float t = Time.unscaledTime;
            float breathe = 0.82f + 0.18f * Mathf.Sin(t * 2.15f);
            float hoverBoost = (_erajaWatchHovered && _erajaSacredActive && !_erajaCoverOpen) ? 0.18f : 0f;

            if (_erajaMoonGlowImg != null)
            {
                float moonA = Mathf.Clamp01(_erajaSacredGlowAlpha * (breathe * 0.88f + hoverBoost) + _erajaStrikePulse * 0.35f);
                _erajaMoonGlowImg.color = new Color(1f, 1f, 1f, moonA);
            }

            if (_erajaKeyGlintImg != null && _erajaKeyGlintRect != null)
            {
                float twinkle = 0.66f + 0.34f * Mathf.Sin(t * 3.1f + 0.8f);
                float keyA = Mathf.Clamp01(_erajaSacredGlowAlpha * (twinkle * 0.86f + hoverBoost * 1.15f) + _erajaStrikePulse * 0.45f);
                _erajaKeyGlintImg.color = new Color(1f, 1f, 1f, keyA);

                float keyScale = (0.90f + 0.14f * twinkle) * (1f + (_erajaWatchHovered ? 0.18f : 0f) + _erajaStrikePulse * 0.28f);
                _erajaKeyGlintRect.localScale = new Vector3(keyScale, keyScale, 1f);
                _erajaKeyGlintRect.localEulerAngles = new Vector3(0f, 0f, Mathf.Sin(t * 1.4f) * 14f + _erajaStrikePulse * 35f);

                // Subtle micro-tremble right as the hairspring unlatches at 1:30 PM
                if (_erajaStrikePulse > 0.01f)
                {
                    float tremble = Mathf.Sin(t * 44f) * 2.6f * _erajaStrikePulse;
                    _erajaKeyGlintRect.anchoredPosition = _erajaKeyGlintBasePos + new Vector2(tremble, tremble * 0.35f);
                }
                else
                {
                    _erajaKeyGlintRect.anchoredPosition = _erajaKeyGlintBasePos;
                }
            }

            // 5. Smooth 3D card-flip animation between live pocket watch face and engraved inner dust cover
            float targetFlip = _erajaCoverOpen ? 1f : 0f;
            if (Mathf.Abs(_erajaFlipProgress - targetFlip) > 0.0005f || force)
            {
                _erajaFlipProgress = Mathf.MoveTowards(_erajaFlipProgress, targetFlip, dt / ErajaFlipDuration);
                bool showCover = _erajaFlipProgress >= 0.5f;

                if (_erajaEmblemRect != null)
                {
                    if (_erajaEmblemRect.gameObject.activeSelf == showCover)
                        _erajaEmblemRect.gameObject.SetActive(!showCover);
                    if (!showCover)
                    {
                        float sx = Mathf.Max(0.001f, Mathf.Cos(_erajaFlipProgress * Mathf.PI));
                        _erajaEmblemRect.localScale = new Vector3(sx, 1f, 1f);
                    }
                }

                if (_erajaDustCoverGo != null && _erajaDustCoverRect != null)
                {
                    if (_erajaDustCoverGo.activeSelf != showCover)
                        _erajaDustCoverGo.SetActive(showCover);
                    if (showCover)
                    {
                        float sx = Mathf.Max(0.001f, Mathf.Cos((1f - _erajaFlipProgress) * Mathf.PI));
                        _erajaDustCoverRect.localScale = new Vector3(sx, 1f, 1f);
                    }
                }
            }

            UpdateErajaKeyCaretVisual();
        }

        private static void InitializeErajaControllerFocus()
        {
            if (!_modalUsingControllerFocus || !IsErajaSacredInteractive())
            {
                _erajaKeyControllerFocused = false;
                UpdateErajaKeyCaretVisual();
                return;
            }

            if (!HasAnyEnabledModalButton())
            {
                _erajaKeyControllerFocused = true;
                _focusedButtonIndex = -1;
                _erajaWatchHovered = true;
            }
            else
            {
                _erajaKeyControllerFocused = false;
            }

            UpdateErajaKeyCaretVisual();
        }

        private static void UpdateErajaKeyCaretVisual()
        {
            if (_erajaKeyCaretGo == null || _erajaKeyCaretRect == null || _erajaEmblemRect == null)
                return;

            bool midFlip = _erajaFlipProgress > 0.08f && _erajaFlipProgress < 0.92f;
            bool showCaret = _erajaKeyControllerFocused && _modalUsingControllerFocus && IsErajaSacredInteractive() && !midFlip;

            if (_erajaKeyCaretGo.activeSelf != showCaret)
                _erajaKeyCaretGo.SetActive(showCaret);

            if (!showCaret) return;

            if (_erajaCoverOpen)
            {
                // When flipped open to Mary's inscription, place caret cleanly above the top hinge of the brass cover
                _erajaKeyCaretRect.anchoredPosition = _erajaEmblemRect.anchoredPosition +
                    new Vector2(0f, _erajaEmblemRect.sizeDelta.y * 0.435f + 14f);
            }
            else
            {
                // Point directly down onto the glinting brass winding key in the lower-left velvet tray
                _erajaKeyCaretRect.anchoredPosition = _erajaEmblemRect.anchoredPosition +
                    _erajaKeyGlintBasePos + new Vector2(0f, 38f);
            }
            _erajaKeyCaretGo.transform.SetAsLastSibling();
        }

        /// <summary>
        /// Opens Blue Prince's native Blueprint Menu (`Tab`) cleanly from world interactions
        /// (e.g. Blueprint Map targeting) via `/UI OVERLAY CAM/MENU` FSM's `press b`.
        /// </summary>
        public static void OpenVanillaBlueprintMenu()
        {
            try
            {
                if (IsBlueprintMenuVisibleOnScreen()) return;
                EnsureUiRefs();
                GameObject menuGo = _blueprintMenuGo != null && _blueprintMenuGo.transform.parent != null
                    ? _blueprintMenuGo.transform.parent.gameObject
                    : (_uiCam != null ? _uiCam.transform.Find("MENU")?.gameObject : null);
                var menuFsm = menuGo != null ? menuGo.GetComponent<PlayMakerFSM>() : null;
                if (menuFsm != null)
                    menuFsm.SendEvent("press b");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[NativeBlueprintUi] OpenVanillaBlueprintMenu note: {ex.Message}");
            }
        }

        /// <summary>
        /// Cleanly dismisses Blue Prince's open Blueprint Menu (`Tab`) when triggering a world action
        /// (like Eraja's Alarm Clock Rest or Orinda's Minecart Pass) so world feedback never overlaps the map!
        /// </summary>
        public static void CloseVanillaBlueprintMenu()
        {
            try
            {
                if (!IsBlueprintMenuVisibleOnScreen()) return;

                // If /UI OVERLAY CAM/MENU is currently parked in "State 11" for a Blueprint overlay or map targeting,
                // return it to "Menu State" first so "press b" cleanly dismisses the Blueprint Menu!
                _blueprintMenuPauseOwners.Clear();
                ResumeBlueprintMenuIfPaused();

                HideTooltip();
                HideParagliderMapCursor(restoreBlueprintPointer: false);
                HideSigilIndicators();
                HidePermanentUnlockIcons();

                // Ground-truth level2 /UI OVERLAY CAM/MENU FSM transitions:
                // - In "Menu State" (normal Tab Blueprint): "press b" -> State 4 -> RegisterClosed -> QuickUnfreeze!
                // - In "State 7" (Drafting Map Blueprint):  "press b" -> Turn Map Off!
                // - Global fallbacks: "deactivate", "disable".
                string[] closeEvents = { "press b", "Turn Map Off", "deactivate", "disable", "CLOSE", "Close", "CLOSE MENU", "Close Menu", "TAB", "Tab", "EXIT", "Exit", "Map Close", "BACK", "Back" };
                GameObject menuGo = _blueprintMenuGo != null && _blueprintMenuGo.transform.parent != null
                    ? _blueprintMenuGo.transform.parent.gameObject
                    : (_uiCam != null ? _uiCam.transform.Find("MENU")?.gameObject : null);
                GameObject mainMenuBackGo = _blueprintMenuGo != null
                    ? _blueprintMenuGo.transform.Find("TEXT/<< (main menu)")?.gameObject
                    : null;
                GameObject escapeMenuGo = _uiCam != null
                    ? _uiCam.transform.Find("Escape Menu (Esc Press)")?.gameObject
                    : null;
                var gmFsm = BluePrinceFramework.Scene.GameSceneCache.GetGlobalManagerFsm();
                GameObject globalMgrGo = gmFsm != null ? gmFsm.gameObject : null;
                GameObject[] targets =
                {
                    menuGo,
                    _blueprintMenuGo,
                    mainMenuBackGo,
                    escapeMenuGo,
                    globalMgrGo
                };

                bool fired = false;
                for (int t = 0; t < targets.Length && !fired; t++)
                {
                    var go = targets[t];
                    if (go == null) continue;
                    var fsms = go.GetComponents<PlayMakerFSM>();
                    for (int f = 0; f < fsms.Length && !fired; f++)
                    {
                        var fsm = fsms[f];
                        if (fsm == null || fsm.Fsm == null || fsm.Fsm.ActiveState == null) continue;
                        var transitions = fsm.Fsm.ActiveState.Transitions;
                        if (transitions == null) continue;
                        for (int c = 0; c < closeEvents.Length && !fired; c++)
                        {
                            for (int tr = 0; tr < transitions.Length; tr++)
                            {
                                string evName = transitions[tr]?.EventName;
                                if (!string.IsNullOrEmpty(evName) &&
                                    string.Equals(evName, closeEvents[c], StringComparison.OrdinalIgnoreCase))
                                {
                                    fsm.SendEvent(evName);
                                    fired = true;
                                    break;
                                }
                            }
                        }
                    }
                }

                // Fallback: send verified vanilla "press b" directly to /UI OVERLAY CAM/MENU FSM only when in an open menu state
                if (!fired && menuGo != null)
                {
                    var menuFsm = menuGo.GetComponent<PlayMakerFSM>();
                    if (menuFsm != null)
                    {
                        string st = menuFsm.ActiveStateName ?? "";
                        bool alreadyClosingOrIdle =
                            string.Equals(st, "State 4", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(st, "RegisterClosed", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(st, "QuickUnfreeze", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(st, "Turn Map Off", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(st, "State 1", StringComparison.OrdinalIgnoreCase);
                        if (!alreadyClosingOrIdle)
                        {
                            menuFsm.SendEvent("press b");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[NativeBlueprintUi] CloseVanillaBlueprintMenu note: {ex.Message}");
            }
        }

    }
}
