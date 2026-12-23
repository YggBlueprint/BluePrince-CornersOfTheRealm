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
        public static void ShowReddingtonGlideThumbnail(Action onClicked)
        {
            if (!EnsureCanvas()) return;
            EnsureAssets();
            _reddingtonThumbOnClick = onClicked;

            if (_texReddingtonThumb == null)
            {
                try
                {
                    var asm = Assembly.GetExecutingAssembly();
                    byte[] bytes = BluePrinceFramework.Assets.EmbeddedAssetLoader.ReadBytes(asm, "BluePrinceExpansion.Reddington.Textures.tex_reddington_thumbnail.png");
                    if (bytes != null && bytes.Length > 0)
                    {
                        var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false)
                        {
                            name = "CotR_ReddingtonThumb",
                            hideFlags = HideFlags.DontUnloadUnusedAsset,
                            wrapMode = TextureWrapMode.Clamp,
                            filterMode = FilterMode.Bilinear
                        };
                        if (ImageConversion.LoadImage(tex, bytes, false))
                            _texReddingtonThumb = tex;
                        else
                            Object.Destroy(tex);
                    }
                }
                catch (Exception ex)
                {
                    ExpansionCore.Log.Warning($"[NativeBlueprintUi] Failed loading Reddington thumbnail: {ex.Message}");
                }
            }

            if (_texReddingtonThumb == null) return;

            float aspect = _texReddingtonThumb.height > 0
                ? (_texReddingtonThumb.width / (float)_texReddingtonThumb.height)
                : 1.595f;
            Vector2 anchorPos = new Vector2(-405f, 492f);
            float iconH = 38f;

            // Project exact top white blueprint border above Columns D-E (Tile Hover 44/45) via UI OVERLAY CAM
            // so the village baseline seats 100% flush on the white border line on 16:9, 16:10, and ultrawide!
            try
            {
                if (EnsureUiRefs() && _uiCam != null && _blueprintMenuGo != null && _canvasRect != null)
                {
                    Transform th = _blueprintMenuGo.transform.Find("Tile Hovers");
                    if (th != null)
                    {
                        Vector3 worldBorder = th.TransformPoint(new Vector3(0.772f, 0.004f, -0.9055f));
                        Vector3 worldD9 = th.TransformPoint(new Vector3(0.772f, 0.004f, -0.754f));
                        Vector3 worldD8 = th.TransformPoint(new Vector3(0.772f, 0.004f, -0.566f));

                        Vector3 spBorder = _uiCam.WorldToScreenPoint(worldBorder);
                        Vector3 spD9 = _uiCam.WorldToScreenPoint(worldD9);
                        Vector3 spD8 = _uiCam.WorldToScreenPoint(worldD8);

                        if (spBorder.z > 0.1f &&
                            RectTransformUtility.ScreenPointToLocalPointInRectangle(_canvasRect, new Vector2(spBorder.x, spBorder.y), null, out Vector2 ptBorder) &&
                            RectTransformUtility.ScreenPointToLocalPointInRectangle(_canvasRect, new Vector2(spD9.x, spD9.y), null, out Vector2 ptD9) &&
                            RectTransformUtility.ScreenPointToLocalPointInRectangle(_canvasRect, new Vector2(spD8.x, spD8.y), null, out Vector2 ptD8))
                        {
                            anchorPos = ptBorder;
                            float tileHCanvas = Mathf.Abs(ptD9.y - ptD8.y);
                            if (tileHCanvas > 20f)
                                iconH = Mathf.Clamp(tileHCanvas * 0.33f, 26f, 35f);
                        }
                    }
                }
            }
            catch { /* keep calibrated 16:9 fallback */ }

            Vector2 iconSize = new Vector2(iconH * aspect, iconH);

            if (_reddingtonThumbRoot == null)
            {
                _reddingtonThumbImg = CreateRawImage(
                    "CotR_ReddingtonGlideThumb",
                    _canvasRect,
                    anchorPos,
                    iconSize,
                    _texReddingtonThumb,
                    new Color(0.90f, 0.94f, 0.99f, 0.88f));
                _reddingtonThumbImg.raycastTarget = false;
                _reddingtonThumbRoot = _reddingtonThumbImg.gameObject;
                _reddingtonThumbRect = _reddingtonThumbImg.rectTransform;
                _reddingtonThumbRect.pivot = new Vector2(0.5f, 0.03f); // Baseline flush on top white frame!
            }
            else
            {
                _reddingtonThumbRect.pivot = new Vector2(0.5f, 0.03f);
                _reddingtonThumbRect.anchoredPosition = anchorPos;
                _reddingtonThumbRect.sizeDelta = iconSize;
            }

            _reddingtonThumbImg.color = new Color(0.90f, 0.94f, 0.99f, 0.88f);
            _reddingtonThumbRect.localScale = Vector3.one;
            _reddingtonThumbRoot.SetActive(true);
            if (_paragliderCursorActive && _paragliderCursorRect != null)
                _paragliderCursorRect.SetAsLastSibling();
        }

        public static void HideReddingtonGlideThumbnail()
        {
            _reddingtonThumbOnClick = null;
            if (_reddingtonThumbRoot != null && _reddingtonThumbRoot.activeSelf)
                _reddingtonThumbRoot.SetActive(false);
        }

        /// <summary>
        /// Replaces the Blueprint pointer with a compact 2D Paraglider cursor (`nuance.png`)
        /// whose click hotspot is aligned to the exact center of the brass medallion circle.
        /// </summary>
        public static void ShowParagliderMapCursor()
        {
            ShowCustomMapCursor("nuance.png", ParagliderCirclePivot, ParagliderCursorSize);
        }

        /// <summary>
        /// Replaces the Blueprint pointer with the snowflake-sealed Corarica scroll (`corarica.png`)
        /// whose click hotspot is aligned to the exact center of the orange snowflake wax seal.
        /// </summary>
        public static void ShowCoraricaScrollMapCursor()
        {
            ShowCustomMapCursor("corarica.png", CoraricaSealPivot, CoraricaCursorSize);
        }

        private static void ShowCustomMapCursor(string pngFileName, Vector2 pivot, float sizePx)
        {
            if (!EnsureCanvas()) return;
            EnsureAssets();

            var tex = LoadEmbeddedMementoPng(pngFileName);
            if (tex == null) return;

            if (_paragliderCursorRoot == null)
            {
                _paragliderCursorImg = CreateRawImage(
                    "CotR_ParagliderCursor",
                    _canvasRect,
                    Vector2.zero,
                    new Vector2(sizePx, sizePx),
                    tex,
                    Color.white);
                _paragliderCursorImg.raycastTarget = false;
                _paragliderCursorRoot = _paragliderCursorImg.gameObject;
                _paragliderCursorRect = _paragliderCursorImg.rectTransform;
                _paragliderCursorRect.anchorMin = new Vector2(0.5f, 0.5f);
                _paragliderCursorRect.anchorMax = new Vector2(0.5f, 0.5f);
                _paragliderCursorRect.pivot = pivot;
                _paragliderCursorRect.localEulerAngles = Vector3.zero;
            }
            else if (_paragliderCursorImg != null && _paragliderCursorRect != null)
            {
                _paragliderCursorImg.texture = tex;
                _paragliderCursorRect.sizeDelta = new Vector2(sizePx, sizePx);
                _paragliderCursorRect.pivot = pivot;
            }

            _paragliderCursorActive = true;
            _paragliderCursorRoot.SetActive(true);
            _paragliderCursorRect.SetAsLastSibling();
            TickParagliderMapCursor();
        }

        public static void TickParagliderMapCursor()
        {
            if (!_paragliderCursorActive || _paragliderCursorRoot == null || _paragliderCursorRect == null || _canvasRect == null)
                return;

            // Keep OS/vanilla cursor unlocked and invisible so only the Paraglider art shows while targeting
            if (Cursor.lockState != CursorLockMode.None)
                Cursor.lockState = CursorLockMode.None;
            if (Cursor.visible)
                Cursor.visible = false;
            var nc = GetCachedNewCursorVar();
            if (nc != null && nc.Value != 0)
                nc.Value = 0;

            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(_canvasRect, Input.mousePosition, null, out Vector2 localPt))
            {
                _paragliderCursorRect.anchoredPosition = localPt;
            }
        }

        public static void HideParagliderMapCursor(bool restoreBlueprintPointer = true)
        {
            bool wasActive = _paragliderCursorActive;
            _paragliderCursorActive = false;

            if (_paragliderCursorRoot != null && _paragliderCursorRoot.activeSelf)
                _paragliderCursorRoot.SetActive(false);

            if (wasActive && restoreBlueprintPointer && IsBlueprintMenuVisibleOnScreen())
            {
                ApplyCursorIndex(1);
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
        }

        private static Texture2D EnsureParagliderWingTexture()
        {
            if (_texParagliderWingLeft != null) return _texParagliderWingLeft;

            try
            {
                byte[] bytes = BluePrinceFramework.Assets.EmbeddedAssetLoader.ReadBytes(
                    Assembly.GetExecutingAssembly(),
                    "BluePrinceExpansion.Paraglider.wing_left.png");
                if (bytes == null || bytes.Length == 0) return null;

                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false)
                {
                    name = "CotR_ParagliderWingLeft",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };

                if (!ImageConversion.LoadImage(tex, bytes, markNonReadable: false))
                {
                    Object.Destroy(tex);
                    return null;
                }

                _texParagliderWingLeft = tex;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[NativeBlueprintUi] Failed loading Paraglider wing sprite: {ex.Message}");
            }

            return _texParagliderWingLeft;
        }

        /// <summary>
        /// Renders and animates the Option B shoulder-swept left &amp; right Paraglider wings on the
        /// topmost overlay canvas (strictly underneath `CotR_ScreenCurtain` so fade-to-black covers them cleanly).
        /// </summary>
        public static void SetParagliderWingsPose(
            float leftOpen,
            float rightOpen,
            float verticalOffsetPx = 0f,
            float extraSpreadDeg = 0f,
            float swayDeg = 0f,
            float alpha = 1f)
        {
            float clampedAlpha = Mathf.Clamp01(alpha);
            if (clampedAlpha <= 0.002f || (leftOpen <= 0.001f && rightOpen <= 0.001f))
            {
                HideParagliderWings();
                return;
            }

            if (!EnsureCanvas()) return;
            var tex = EnsureParagliderWingTexture();
            if (tex == null) return;

            if (_paragliderWingsRoot == null)
            {
                _paragliderWingsRoot = CreateUiObject("CotR_ParagliderWings", _canvasRect);
                var rootRt = _paragliderWingsRoot.GetComponent<RectTransform>();
                rootRt.anchorMin = Vector2.zero;
                rootRt.anchorMax = Vector2.one;
                rootRt.offsetMin = Vector2.zero;
                rootRt.offsetMax = Vector2.zero;

                _paragliderLeftWingImg = CreateRawImage(
                    "LeftWing",
                    rootRt,
                    ParagliderLeftWingOpenPos,
                    ParagliderWingSize,
                    tex,
                    Color.white);
                _paragliderLeftWingImg.raycastTarget = false;
                _paragliderLeftWingRect = _paragliderLeftWingImg.rectTransform;
                _paragliderLeftWingRect.anchorMin = new Vector2(0.5f, 0.5f);
                _paragliderLeftWingRect.anchorMax = new Vector2(0.5f, 0.5f);
                _paragliderLeftWingRect.pivot = ParagliderWingPivot;

                _paragliderRightWingImg = CreateRawImage(
                    "RightWing",
                    rootRt,
                    ParagliderRightWingOpenPos,
                    ParagliderWingSize,
                    tex,
                    Color.white);
                _paragliderRightWingImg.raycastTarget = false;
                _paragliderRightWingRect = _paragliderRightWingImg.rectTransform;
                _paragliderRightWingRect.anchorMin = new Vector2(0.5f, 0.5f);
                _paragliderRightWingRect.anchorMax = new Vector2(0.5f, 0.5f);
                _paragliderRightWingRect.pivot = ParagliderWingPivot;
            }

            if (!_paragliderWingsRoot.activeSelf)
                _paragliderWingsRoot.SetActive(true);

            // Keep wings strictly underneath the blackout curtain whenever curtain is active
            if (_curtainGo != null && _curtainGo.activeSelf)
                _curtainGo.transform.SetAsLastSibling();

            ApplySingleWingPose(_paragliderLeftWingRect, _paragliderLeftWingImg, isRight: false, leftOpen, verticalOffsetPx, extraSpreadDeg, swayDeg, clampedAlpha);
            ApplySingleWingPose(_paragliderRightWingRect, _paragliderRightWingImg, isRight: true, rightOpen, verticalOffsetPx, extraSpreadDeg, -swayDeg, clampedAlpha);
        }

        private static void ApplySingleWingPose(
            RectTransform rt,
            RawImage img,
            bool isRight,
            float open,
            float verticalOffsetPx,
            float extraSpreadDeg,
            float swayDeg,
            float alpha)
        {
            if (rt == null || img == null) return;
            float sign = isRight ? 1f : -1f;
            float clamped = Mathf.Clamp(open, 0f, 1.15f);

            // Folded pose tucks smoothly down/outward off the lower-left & lower-right screen corners
            Vector2 openPos = isRight ? ParagliderRightWingOpenPos : ParagliderLeftWingOpenPos;
            Vector2 foldedPos = openPos + new Vector2(sign * 340f, -390f);
            Vector2 pos = Vector2.LerpUnclamped(foldedPos, openPos, clamped);
            pos.y += verticalOffsetPx;

            // Left wing rotates +54 deg when folded -> 0 deg when open; mirrored for right wing
            float baseAngle = Mathf.LerpUnclamped(-sign * 54f, 0f, clamped);
            float angleZ = baseAngle + (-sign * extraSpreadDeg) + swayDeg;

            // Unfurling stretches the folded membrane horizontally from 0.38 -> 1.00 (with subtle elastic snap!)
            float scaleX = Mathf.LerpUnclamped(0.38f, 1.0f, clamped);
            float scaleY = Mathf.LerpUnclamped(0.84f, 1.0f, Mathf.Min(1f, clamped));

            rt.anchoredPosition = pos;
            rt.localEulerAngles = new Vector3(0f, 0f, angleZ);
            rt.localScale = new Vector3(isRight ? -scaleX : scaleX, scaleY, 1f);

            float wingAlpha = alpha * Mathf.Clamp01(clamped * 3.2f);
            img.color = new Color(1f, 1f, 1f, wingAlpha);
        }

        public static void HideParagliderWings()
        {
            if (_paragliderWingsRoot != null && _paragliderWingsRoot.activeSelf)
                _paragliderWingsRoot.SetActive(false);
        }

        /// <summary>
        /// Updates hover highlight and click trigger for the Reddington Paraglider thumbnail.
        /// Returns true if the click was consumed by the thumbnail.
        /// </summary>
        public static bool TickReddingtonGlideThumbnail()
        {
            if (_reddingtonThumbRoot == null || !_reddingtonThumbRoot.activeSelf || _reddingtonThumbRect == null)
                return false;

            // Gentle hit-area padding around the compact horizon icon so clicking with the Paraglider circle feels effortless
            bool over = false;
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(_reddingtonThumbRect, Input.mousePosition, null, out Vector2 lp))
            {
                Rect r = _reddingtonThumbRect.rect;
                over = lp.x >= r.xMin - 14f && lp.x <= r.xMax + 14f &&
                       lp.y >= r.yMin - 10f && lp.y <= r.yMax + 14f;
            }

            if (_reddingtonThumbImg != null)
            {
                _reddingtonThumbImg.color = over
                    ? Color.white
                    : new Color(0.90f, 0.94f, 0.99f, 0.88f);
            }
            _reddingtonThumbRect.localScale = over ? new Vector3(1.12f, 1.12f, 1f) : Vector3.one;

            if (over && Input.GetMouseButtonDown(0))
            {
                var cb = _reddingtonThumbOnClick;
                HideReddingtonGlideThumbnail();
                try { cb?.Invoke(); }
                catch (Exception ex) { ExpansionCore.Log.Error($"[NativeBlueprintUi] Reddington thumb click error: {ex}"); }
                return true;
            }
            return false;
        }

        // --------------------------------------------------------------------
        // 4b. Dovecote-Style Draft Card Icon Buttons (Fenn Aries Evidence Folder)
        // --------------------------------------------------------------------
        public static void SetDraftIcon(
            int slotIndex,
            Vector2 screenPosPx,
            bool sealedState,
            string hoverTitle,
            string hoverSub,
            Action onClick,
            bool enabled = true,
            string caption = null,
            Texture peekingCardTexture = null,
            string labelHeader = null,
            Collider suppressColliderOnHover = null,
            Texture customIconTexture = null,
            Color? customIconTint = null)
        {
            if (slotIndex < 0 || slotIndex > 4) return;
            if (!EnsureCanvas()) return;
            EnsureAssets();
            EnsureFonts();

            const float EmptyIconSize = 68f;   // Crisp corner tab tucked onto top-right corner of each card frame
            const float SealedIconSize = 76f;  // Matches vanilla right-column drafting ability icon footprint
            const float PeekCardScale = 0.66f;
            const float PeekCardDx = 0.23f;
            const float PeekCardDy = 0.16f;
            const float PeekCardAngleZ = -22f;

            while (_draftIcons.Count <= slotIndex)
            {
                var img = CreateRawImage($"CotR_DraftIcon_{_draftIcons.Count}", _canvasRect, Vector2.zero, new Vector2(EmptyIconSize, EmptyIconSize), _texFolderEmpty, Color.white);

                var cardSh = CreateRawImage(
                    "PeekCardShadow",
                    img.rectTransform,
                    new Vector2(SealedIconSize * (PeekCardDx + 0.022f), SealedIconSize * (PeekCardDy - 0.025f)),
                    new Vector2(SealedIconSize * (PeekCardScale + 0.02f), SealedIconSize * (PeekCardScale + 0.02f)),
                    _texWhite,
                    new Color(0.01f, 0.02f, 0.05f, 0.48f));
                cardSh.rectTransform.localEulerAngles = new Vector3(0f, 0f, PeekCardAngleZ);
                cardSh.gameObject.SetActive(false);

                var cardImg = CreateRawImage(
                    "PeekCard",
                    img.rectTransform,
                    new Vector2(SealedIconSize * PeekCardDx, SealedIconSize * PeekCardDy),
                    new Vector2(SealedIconSize * PeekCardScale, SealedIconSize * PeekCardScale),
                    _texWhite,
                    Color.white);
                cardImg.rectTransform.localEulerAngles = new Vector3(0f, 0f, PeekCardAngleZ);
                cardImg.gameObject.SetActive(false);

                var frontImg = CreateRawImage(
                    "FrontCover",
                    img.rectTransform,
                    Vector2.zero,
                    new Vector2(SealedIconSize, SealedIconSize),
                    _texFolderSealedFront ?? _texFolderSealed,
                    Color.white);
                frontImg.rectTransform.localEulerAngles = Vector3.zero;
                frontImg.gameObject.SetActive(false);

                // Vanilla-matched right-column two-line ability label:
                // Exact DICE/ROOK/KNIGHTS SHIELD TMP specs: CharcuterieBlock SDF (Bold+UpperCase, scaleX=1.191, charSpacing=-5.54)
                // + 1820modern SDF (Bold, scaleX=1.025, charSpacing=-0.3), zero outline, crisp black drop shadows at (+1, -3).
                var labelRoot = CreateUiObject("RightColumnLabel", img.rectTransform);
                var labelRt = labelRoot.GetComponent<RectTransform>();
                labelRt.anchorMin = new Vector2(0.5f, 0.5f);
                labelRt.anchorMax = new Vector2(0.5f, 0.5f);
                labelRt.anchoredPosition = new Vector2(114f, 0f);
                labelRt.sizeDelta = new Vector2(142f, 58f);

                var hdrShadow = CreateCanvasText("HeaderShadow", labelRt, new Vector2(1f, 9f), new Vector2(120f, 34f),
                    "EXHIBIT", UiFontKind.Charcuterie, 31f, new Color(0f, 0f, 0f, 0.94f), TextAlignmentOptions.BottomLeft, FontStyles.Bold | FontStyles.UpperCase, charSpacing: -5.54f);
                hdrShadow.rectTransform.anchorMin = new Vector2(0f, 0.5f);
                hdrShadow.rectTransform.anchorMax = new Vector2(0f, 0.5f);
                hdrShadow.rectTransform.pivot = new Vector2(0f, 0.5f);
                hdrShadow.rectTransform.anchoredPosition = new Vector2(1f, 10f);
                hdrShadow.rectTransform.localScale = new Vector3(1.191f, 1f, 1f);
                hdrShadow.enableWordWrapping = false;
                hdrShadow.enableAutoSizing = true;
                hdrShadow.fontSizeMin = 20f;
                hdrShadow.fontSizeMax = 31f;

                var hdr = CreateCanvasText("Header", labelRt, new Vector2(0f, 12f), new Vector2(120f, 34f),
                    "EXHIBIT", UiFontKind.Charcuterie, 31f, Color.white, TextAlignmentOptions.BottomLeft, FontStyles.Bold | FontStyles.UpperCase, charSpacing: -5.54f);
                hdr.rectTransform.anchorMin = new Vector2(0f, 0.5f);
                hdr.rectTransform.anchorMax = new Vector2(0f, 0.5f);
                hdr.rectTransform.pivot = new Vector2(0f, 0.5f);
                hdr.rectTransform.anchoredPosition = new Vector2(0f, 13f);
                hdr.rectTransform.localScale = new Vector3(1.191f, 1f, 1f);
                hdr.enableWordWrapping = false;
                hdr.enableAutoSizing = true;
                hdr.fontSizeMin = 20f;
                hdr.fontSizeMax = 31f;

                var subShadow = CreateCanvasText("SubShadow", labelRt, new Vector2(1f, -13f), new Vector2(140f, 28f),
                    "", UiFontKind.Modern1820, 23f, new Color(0f, 0f, 0f, 0.94f), TextAlignmentOptions.TopLeft, FontStyles.Bold, charSpacing: -0.3f);
                subShadow.rectTransform.anchorMin = new Vector2(0f, 0.5f);
                subShadow.rectTransform.anchorMax = new Vector2(0f, 0.5f);
                subShadow.rectTransform.pivot = new Vector2(0f, 0.5f);
                subShadow.rectTransform.anchoredPosition = new Vector2(1f, -13f);
                subShadow.rectTransform.localScale = new Vector3(1.025f, 1f, 1f);
                subShadow.enableWordWrapping = false;
                subShadow.enableAutoSizing = true;
                subShadow.fontSizeMin = 13f;
                subShadow.fontSizeMax = 23f;

                var sub = CreateCanvasText("Sub", labelRt, new Vector2(0f, -10f), new Vector2(140f, 28f),
                    "", UiFontKind.Modern1820, 23f, Color.white, TextAlignmentOptions.TopLeft, FontStyles.Bold, charSpacing: -0.3f);
                sub.rectTransform.anchorMin = new Vector2(0f, 0.5f);
                sub.rectTransform.anchorMax = new Vector2(0f, 0.5f);
                sub.rectTransform.pivot = new Vector2(0f, 0.5f);
                sub.rectTransform.anchoredPosition = new Vector2(0f, -10f);
                sub.rectTransform.localScale = new Vector3(1.025f, 1f, 1f);
                sub.enableWordWrapping = false;
                sub.enableAutoSizing = true;
                sub.fontSizeMin = 13f;
                sub.fontSizeMax = 23f;

                labelRoot.SetActive(false);
                img.gameObject.SetActive(false);
                _draftIcons.Add(new DraftIconSlot
                {
                    Root = img.gameObject,
                    Rect = img.rectTransform,
                    Img = img,
                    CardShadowImg = cardSh,
                    CardImg = cardImg,
                    CardRect = cardImg.rectTransform,
                    FrontImg = frontImg,
                    LabelRoot = labelRoot,
                    LabelRect = labelRt,
                    LabelHeaderShadowTmp = hdrShadow,
                    LabelHeaderTmp = hdr,
                    LabelSubShadowTmp = subShadow,
                    LabelSubTmp = sub
                });
            }

            var slot = _draftIcons[slotIndex];
            bool hasCustomTex = customIconTexture != null;
            bool showPeekCard = !hasCustomTex && sealedState && peekingCardTexture != null && _texFolderSealedBack != null && _texFolderSealedFront != null;
            float iconSize = sealedState ? SealedIconSize : EmptyIconSize;
            slot.Rect.sizeDelta = new Vector2(iconSize, iconSize);
            slot.BaseTint = customIconTint ?? Color.white;

            if (hasCustomTex)
            {
                slot.Img.texture = customIconTexture;
                if (slot.CardShadowImg != null && slot.CardShadowImg.gameObject.activeSelf) slot.CardShadowImg.gameObject.SetActive(false);
                if (slot.CardImg != null && slot.CardImg.gameObject.activeSelf) slot.CardImg.gameObject.SetActive(false);
                if (slot.FrontImg != null && slot.FrontImg.gameObject.activeSelf) slot.FrontImg.gameObject.SetActive(false);
            }
            else if (showPeekCard)
            {
                slot.Img.texture = _texFolderSealedBack;
                slot.CardImg.texture = peekingCardTexture;
                slot.FrontImg.texture = _texFolderSealedFront;
                slot.FrontImg.rectTransform.sizeDelta = new Vector2(iconSize, iconSize);
                slot.CardRect.sizeDelta = new Vector2(iconSize * PeekCardScale, iconSize * PeekCardScale);
                slot.CardRect.anchoredPosition = new Vector2(iconSize * PeekCardDx, iconSize * PeekCardDy);
                slot.CardShadowImg.rectTransform.sizeDelta = new Vector2(iconSize * (PeekCardScale + 0.02f), iconSize * (PeekCardScale + 0.02f));
                slot.CardShadowImg.rectTransform.anchoredPosition = new Vector2(iconSize * (PeekCardDx + 0.022f), iconSize * (PeekCardDy - 0.025f));
                if (!slot.CardShadowImg.gameObject.activeSelf) slot.CardShadowImg.gameObject.SetActive(true);
                if (!slot.CardImg.gameObject.activeSelf) slot.CardImg.gameObject.SetActive(true);
                if (!slot.FrontImg.gameObject.activeSelf) slot.FrontImg.gameObject.SetActive(true);
            }
            else
            {
                slot.Img.texture = sealedState ? _texFolderSealed : _texFolderEmpty;
                if (slot.CardShadowImg != null && slot.CardShadowImg.gameObject.activeSelf) slot.CardShadowImg.gameObject.SetActive(false);
                if (slot.CardImg != null && slot.CardImg.gameObject.activeSelf) slot.CardImg.gameObject.SetActive(false);
                if (slot.FrontImg != null && slot.FrontImg.gameObject.activeSelf) slot.FrontImg.gameObject.SetActive(false);
            }

            slot.Enabled = enabled;
            slot.HoverTitle = hoverTitle;
            slot.HoverSub = hoverSub;
            slot.OnClick = onClick;
            slot.SuppressColliderOnHover = suppressColliderOnHover;

            if (_hoveredDraftIconIdx != slotIndex)
            {
                slot.Rect.localScale = Vector3.one;
                ApplyDraftSlotTint(slot, enabled ? slot.BaseTint : new Color(0.55f, 0.55f, 0.60f, 0.46f), enabled);
            }
            else if (!enabled)
            {
                slot.Rect.localScale = Vector3.one;
                ApplyDraftSlotTint(slot, new Color(0.55f, 0.55f, 0.60f, 0.46f), false);
            }

            if (slot.LabelRoot != null)
            {
                bool showLabel = sealedState && !string.IsNullOrWhiteSpace(caption);
                if (slot.LabelRoot.activeSelf != showLabel)
                    slot.LabelRoot.SetActive(showLabel);
                if (showLabel)
                {
                    string hdrText = string.IsNullOrWhiteSpace(labelHeader) ? "EXHIBIT" : labelHeader.ToUpperInvariant();
                    string subText = FormatDraftRoomTitleCase(caption);
                    bool longHeader = hdrText.Length > 7;
                    float hdrWidth = longHeader ? 102f : 120f;
                    if (slot.LabelRect != null)
                        slot.LabelRect.anchoredPosition = new Vector2(longHeader ? 106f : 114f, 0f);
                    slot.LabelHeaderTmp.rectTransform.sizeDelta = new Vector2(hdrWidth, 34f);
                    slot.LabelHeaderShadowTmp.rectTransform.sizeDelta = new Vector2(hdrWidth, 34f);
                    slot.LabelHeaderTmp.fontSizeMin = longHeader ? 16f : 20f;
                    slot.LabelHeaderShadowTmp.fontSizeMin = longHeader ? 16f : 20f;
                    if (slot.LabelHeaderTmp.text != hdrText)
                    {
                        slot.LabelHeaderTmp.text = hdrText;
                        slot.LabelHeaderShadowTmp.text = hdrText;
                    }
                    if (slot.LabelSubTmp.text != subText)
                    {
                        slot.LabelSubTmp.text = subText;
                        slot.LabelSubShadowTmp.text = subText;
                    }
                    Color textColor = enabled
                        ? Color.white
                        : new Color(0.75f, 0.72f, 0.72f, 0.50f);
                    Color shadowColor = new Color(0f, 0f, 0f, enabled ? 0.92f : 0.42f);
                    slot.LabelHeaderTmp.color = textColor;
                    slot.LabelSubTmp.color = textColor;
                    slot.LabelHeaderShadowTmp.color = shadowColor;
                    slot.LabelSubShadowTmp.color = shadowColor;
                }
            }

            float nx = Mathf.Clamp(screenPosPx.x / Mathf.Max(1f, Screen.width), 0.04f, 0.96f);
            float ny = Mathf.Clamp(screenPosPx.y / Mathf.Max(1f, Screen.height), 0.06f, 0.94f);
            Vector2 canvasSz = _canvasRect.sizeDelta;
            slot.Rect.anchoredPosition = new Vector2((nx - 0.5f) * canvasSz.x, (ny - 0.5f) * canvasSz.y);

            if (!slot.Root.activeSelf) slot.Root.SetActive(true);
        }

        private static string FormatDraftRoomTitleCase(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string trimmed = raw.Trim();
            var chars = trimmed.ToCharArray();
            bool capNext = true;
            for (int i = 0; i < chars.Length; i++)
            {
                char c = chars[i];
                if (c == ' ' || c == '-' || c == '/')
                {
                    capNext = true;
                }
                else
                {
                    chars[i] = capNext ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c);
                    capNext = false;
                }
            }
            return new string(chars);
        }

        private static void RestoreSuppressedDraftCollider(bool forceImmediate = false)
        {
            if (_suppressedDraftCollider == null)
            {
                _suppressDraftColliderUntilFrame = -1;
                _suppressDraftColliderUntilTime = -1f;
                _waitForMouseReleaseToRestoreCollider = false;
                return;
            }

            if (!forceImmediate)
            {
                if (_waitForMouseReleaseToRestoreCollider &&
                    (Input.GetMouseButton(0) || Input.GetMouseButtonDown(0) || Input.GetMouseButtonUp(0)))
                    return;

                if (Time.frameCount <= _suppressDraftColliderUntilFrame || Time.unscaledTime < _suppressDraftColliderUntilTime)
                    return;
            }

            try { _suppressedDraftCollider.enabled = true; } catch { }
            _suppressedDraftCollider = null;
            _suppressDraftColliderUntilFrame = -1;
            _suppressDraftColliderUntilTime = -1f;
            _waitForMouseReleaseToRestoreCollider = false;
        }

        private static void ApplyDraftSlotTint(DraftIconSlot slot, Color tint, bool enabled)
        {
            if (slot == null) return;
            if (slot.Img != null) slot.Img.color = tint;
            if (slot.CardImg != null) slot.CardImg.color = tint;
            if (slot.FrontImg != null) slot.FrontImg.color = tint;
            if (slot.CardShadowImg != null)
                slot.CardShadowImg.color = new Color(0.01f, 0.02f, 0.05f, enabled ? 0.48f : 0.22f);
        }

        public static void HideDraftIcon(int slotIndex)
        {
            if (slotIndex < 0 || slotIndex >= _draftIcons.Count) return;
            var slot = _draftIcons[slotIndex];
            if (slot.Root != null && slot.Root.activeSelf)
                slot.Root.SetActive(false);
            slot.OnClick = null;
            slot.SuppressColliderOnHover = null;
            if (_hoveredDraftIconIdx == slotIndex)
            {
                RestoreSuppressedDraftCollider();
                _hoveredDraftIconIdx = -1;
                HideTooltip();
            }
        }

        public static void HideDraftIconsFrom(int startIndex)
        {
            // Scoped to Fenn Aries slots 0..2 so slot 3 (Baron's Commission) is independently managed
            int start = Mathf.Max(0, startIndex);
            int end = Math.Min(3, _draftIcons.Count);
            for (int i = start; i < end; i++)
                HideDraftIcon(i);
        }

        public static void HideDraftIcons()
        {
            // Scoped to Fenn Aries slots 0..2 so slot 3 (Baron's Commission) is independently managed
            RestoreSuppressedDraftCollider();
            int end = Math.Min(3, _draftIcons.Count);
            for (int i = 0; i < end; i++)
            {
                if (_draftIcons[i].Root != null && _draftIcons[i].Root.activeSelf)
                    _draftIcons[i].Root.SetActive(false);
                _draftIcons[i].OnClick = null;
                _draftIcons[i].SuppressColliderOnHover = null;
            }
            if (_hoveredDraftIconIdx >= 0 && _hoveredDraftIconIdx < 3)
            {
                _hoveredDraftIconIdx = -1;
                HideTooltip();
            }
        }

        public static void HideAllDraftIcons()
        {
            RestoreSuppressedDraftCollider();
            for (int i = 0; i < _draftIcons.Count; i++)
            {
                if (_draftIcons[i].Root != null && _draftIcons[i].Root.activeSelf)
                    _draftIcons[i].Root.SetActive(false);
                _draftIcons[i].OnClick = null;
                _draftIcons[i].SuppressColliderOnHover = null;
            }
            if (_hoveredDraftIconIdx >= 0)
            {
                _hoveredDraftIconIdx = -1;
                HideTooltip();
            }
        }

        private static void TickDraftIcons()
        {
            // Keep any click-suppressed DRAFT PLAN collider disabled until mouse release + grace frames elapse,
            // even after HideDraftIcons() runs inside the click callback (prevents same-frame click-through onto newly redrawn room!).
            if (_suppressedDraftCollider != null && _hoveredDraftIconIdx < 0)
                RestoreSuppressedDraftCollider(forceImmediate: false);

            if (_draftIcons.Count == 0) return;

            bool anyVisible = false;
            Vector2 mouse = new Vector2(Input.mousePosition.x, Input.mousePosition.y);
            int hitIdx = -1;

            for (int i = 0; i < _draftIcons.Count; i++)
            {
                var s = _draftIcons[i];
                if (s.Root == null || !s.Root.activeInHierarchy) continue;
                anyVisible = true;
                bool hit = RectTransformUtility.RectangleContainsScreenPoint(s.Rect, mouse, null) ||
                    (s.CardRect != null && s.CardRect.gameObject.activeInHierarchy &&
                     RectTransformUtility.RectangleContainsScreenPoint(s.CardRect, mouse, null)) ||
                    (s.LabelRect != null && s.LabelRoot != null && s.LabelRoot.activeInHierarchy &&
                     RectTransformUtility.RectangleContainsScreenPoint(s.LabelRect, mouse, null));
                if (hit)
                    hitIdx = i;
            }

            if (!anyVisible)
            {
                if (_hoveredDraftIconIdx >= 0)
                {
                    RestoreSuppressedDraftCollider();
                    _hoveredDraftIconIdx = -1;
                    HideTooltip();
                }
                return;
            }

            if (hitIdx != _hoveredDraftIconIdx)
            {
                RestoreSuppressedDraftCollider();
                if (_hoveredDraftIconIdx >= 0 && _hoveredDraftIconIdx < _draftIcons.Count && _draftIcons[_hoveredDraftIconIdx].Rect != null)
                {
                    var prev = _draftIcons[_hoveredDraftIconIdx];
                    prev.Rect.localScale = Vector3.one;
                    ApplyDraftSlotTint(prev, prev.Enabled ? prev.BaseTint : new Color(0.55f, 0.55f, 0.60f, 0.46f), prev.Enabled);
                }
                _hoveredDraftIconIdx = hitIdx;
                if (_hoveredDraftIconIdx >= 0)
                {
                    var cur = _draftIcons[_hoveredDraftIconIdx];
                    if (cur.SuppressColliderOnHover != null && cur.SuppressColliderOnHover.enabled)
                    {
                        cur.SuppressColliderOnHover.enabled = false;
                        _suppressedDraftCollider = cur.SuppressColliderOnHover;
                    }
                    if (cur.Enabled)
                    {
                        float hoverScale = (cur.LabelRoot != null && cur.LabelRoot.activeSelf) ? 1.07f : 1.14f;
                        cur.Rect.localScale = new Vector3(hoverScale, hoverScale, 1f);
                        ApplyDraftSlotTint(cur, new Color(1f, 0.98f, 0.90f, 1f), true);
                    }
                    else
                    {
                        cur.Rect.localScale = Vector3.one;
                        ApplyDraftSlotTint(cur, new Color(0.55f, 0.55f, 0.60f, 0.46f), false);
                    }
                }
            }

            if (_hoveredDraftIconIdx >= 0)
            {
                var s = _draftIcons[_hoveredDraftIconIdx];
                if (Input.GetMouseButtonDown(0))
                {
                    // Lock the underlying DRAFT PLAN collider off BEFORE invoking OnClick (which calls HideDraftIcons()),
                    // so vanilla PlayMaker/Draft Controller Selector cannot consume this same click frame or mouse-up on the redrawn card!
                    if (s.SuppressColliderOnHover != null)
                    {
                        if (s.SuppressColliderOnHover.enabled)
                            s.SuppressColliderOnHover.enabled = false;
                        _suppressedDraftCollider = s.SuppressColliderOnHover;
                    }
                    if (_suppressedDraftCollider != null)
                    {
                        _suppressDraftColliderUntilFrame = Time.frameCount + 4;
                        _suppressDraftColliderUntilTime = Time.unscaledTime + 0.18f;
                        _waitForMouseReleaseToRestoreCollider = true;
                    }

                    var cb = s.OnClick;
                    try { cb?.Invoke(); }
                    catch (Exception ex) { ExpansionCore.Log.Error($"[NativeBlueprintUi] Draft icon click error: {ex}"); }
                }
            }
        }

        // --------------------------------------------------------------------
        // 4c. Arch Aries Loyalty Card Shop Overlay (Horizontal Middle, Vertical Bottom)
        // --------------------------------------------------------------------
        public static void ShowArchAriesShopCard(int punches, bool triggerBounce = false)
        {
            punches = Mathf.Clamp(punches, 0, 7);
            if (!EnsureCanvas()) return;
            EnsureAssets();

            if (_archAriesShopRoot == null)
            {
                var baseTex = LoadEmbeddedMementoPng("arch_aries.png");
                if (baseTex == null) return;

                if (_texArchAriesGlow == null)
                    _texArchAriesGlow = BuildSoftRadialGlowTexture(128, new Color(0.98f, 0.84f, 0.36f, 1f));

                _archAriesShopRoot = CreateUiObject("CotR_ArchAriesShopCard", _canvasRect);
                var rootRt = _archAriesShopRoot.GetComponent<RectTransform>();
                rootRt.anchorMin = new Vector2(0.5f, 0f);
                rootRt.anchorMax = new Vector2(0.5f, 0f);
                rootRt.pivot = new Vector2(0.5f, 0f);
                rootRt.anchoredPosition = new Vector2(0f, 24f);
                rootRt.sizeDelta = new Vector2(240f, 216f);

                var containerGo = CreateUiObject("CardContainer", rootRt);
                _archAriesShopCardContainer = containerGo.GetComponent<RectTransform>();
                _archAriesShopCardContainer.anchorMin = new Vector2(0.5f, 0f);
                _archAriesShopCardContainer.anchorMax = new Vector2(0.5f, 0f);
                _archAriesShopCardContainer.pivot = new Vector2(0.5f, 0.5f);
                _archAriesShopCardContainer.anchoredPosition = new Vector2(0f, 108f);
                _archAriesShopCardContainer.sizeDelta = new Vector2(216f, 216f);

                // Warm radial golden halo behind the brass ticket when the next purchase is FREE
                _archAriesShopGlowImg = CreateRawImage(
                    "FreeGlow",
                    _archAriesShopCardContainer,
                    Vector2.zero,
                    new Vector2(288f, 288f),
                    _texArchAriesGlow,
                    new Color(1f, 0.90f, 0.45f, 0.34f));
                _archAriesShopGlowImg.gameObject.SetActive(false);

                // Subtle drop shadow for clean separation over any shop menu background
                CreateRawImage(
                    "DropShadow",
                    _archAriesShopCardContainer,
                    new Vector2(6f, -7f),
                    new Vector2(216f, 216f),
                    baseTex,
                    new Color(0.01f, 0.02f, 0.04f, 0.46f));

                // Dark circular hole backing (invisible behind solid brass; only visible through punched-out holes
                // so every punched notch reads crisply even over bright/marble shop menus)
                CreateRawImage(
                    "HoleBacking",
                    _archAriesShopCardContainer,
                    Vector2.zero,
                    new Vector2(214f, 214f),
                    baseTex,
                    new Color(0.04f, 0.03f, 0.02f, 0.72f));

                // Live dynamically punched Arch Aries brass card (0..7 holes punched top-to-bottom)
                _archAriesShopCardImg = CreateRawImage(
                    "CardArt",
                    _archAriesShopCardContainer,
                    Vector2.zero,
                    new Vector2(216f, 216f),
                    GetArchAriesMementoTexture(punches) ?? baseTex,
                    Color.white);

                _archAriesShopRoot.SetActive(false);
            }

            if (triggerBounce)
                _archAriesShopBounceTimer = 0.30f;

            if (_archAriesShopShownPunches != punches)
            {
                _archAriesShopShownPunches = punches;
                var tex = GetArchAriesMementoTexture(punches);
                if (tex != null && _archAriesShopCardImg != null)
                    _archAriesShopCardImg.texture = tex;

                bool isFree = punches >= 7;
                if (_archAriesShopGlowImg != null && _archAriesShopGlowImg.gameObject.activeSelf != isFree)
                    _archAriesShopGlowImg.gameObject.SetActive(isFree);
            }

            if (!_archAriesShopRoot.activeSelf)
            {
                _archAriesShopRoot.SetActive(true);
                if (_archAriesShopCardContainer != null)
                    _archAriesShopCardContainer.localScale = Vector3.one;
            }
        }

        public static void HideArchAriesShopCard()
        {
            if (_archAriesShopRoot != null && _archAriesShopRoot.activeSelf)
                _archAriesShopRoot.SetActive(false);
            _archAriesShopBounceTimer = 0f;
        }

        private static void TickArchAriesShopCard()
        {
            if (_archAriesShopRoot == null || !_archAriesShopRoot.activeSelf || _archAriesShopCardContainer == null)
                return;

            float scale = 1.0f;
            if (_archAriesShopBounceTimer > 0f)
            {
                _archAriesShopBounceTimer = Mathf.Max(0f, _archAriesShopBounceTimer - Time.unscaledDeltaTime);
                float t = 1f - (_archAriesShopBounceTimer / 0.30f);
                scale += 0.13f * Mathf.Sin(t * Mathf.PI);
            }

            if (_archAriesShopShownPunches >= 7)
            {
                float wave = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 3.1f);
                scale += 0.018f * (wave - 0.5f);
                if (_archAriesShopGlowImg != null)
                    _archAriesShopGlowImg.color = new Color(1f, 0.88f, 0.42f, 0.22f + 0.20f * wave);
            }

            _archAriesShopCardContainer.localScale = new Vector3(scale, scale, 1f);
        }

        private static Texture2D BuildSoftRadialGlowTexture(int size, Color tint)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "CotR_ArchAriesGlow",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            var pixels = new Color[size * size];
            float half = (size - 1) * 0.5f;
            float invHalf = 1f / Mathf.Max(1f, half);
            for (int y = 0; y < size; y++)
            {
                float dy = (y - half) * invHalf;
                for (int x = 0; x < size; x++)
                {
                    float dx = (x - half) * invHalf;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float a = Mathf.Clamp01(1f - r);
                    a = a * a * a;
                    pixels[y * size + x] = new Color(tint.r, tint.g, tint.b, a);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply(false, false);
            return tex;
        }

    }
}
