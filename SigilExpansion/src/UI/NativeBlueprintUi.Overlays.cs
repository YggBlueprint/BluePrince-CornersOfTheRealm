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
        public static void CloseActiveModal()
        {
            if (_activeModalRoot != null)
            {
                Object.Destroy(_activeModalRoot);
                _activeModalRoot = null;
            }
            _activeContentRect = null;
            _activeButtons.Clear();
            _hoveredButton = null;
            _focusedButtonIndex = -1;
            _modalUsingControllerFocus = false;
            ClearErajaWatchRefs(fadeAmbience: true);
            ClearMoraJaiInspectRefs();

            string owner = _activeModalOwnerKey;
            _activeModalOwnerKey = null;
            _activeModalCloseWhenBlueprintCloses = false;
            var onClose = _activeModalOnClose;
            _activeModalOnClose = null;

            if (!string.IsNullOrEmpty(owner))
                SetModalOwner(owner, false);

            try { onClose?.Invoke(); } catch { /* ignore */ }
        }

        // --------------------------------------------------------------------
        // Topmost Blueprint Map-Target Prompt
        // --------------------------------------------------------------------
        public static void HideTooltip()
        {
            if (_tooltipRoot != null && _tooltipRoot.activeSelf)
                _tooltipRoot.SetActive(false);
        }

        public static void ShowTopBanner(string text)
        {
            if (!EnsureCanvas()) return;
            EnsureAssets();
            EnsureFonts();

            if (_topBannerRoot == null)
            {
                // Bare crisp Blueprint serif line tucked cleanly in the dark top margin (clear of Reddington, MOUNT HOLLY ESTATE, and Day XX)
                _topBannerTmp = CreateCanvasText("CotR_TopBanner", _canvasRect, new Vector2(105f, 522f), new Vector2(920f, 32f),
                    "", UiFontKind.Serif, 15.5f, new Color(0.95f, 0.97f, 1.0f, 0.92f), TextAlignmentOptions.Center, FontStyles.Bold, charSpacing: 2.0f);
                _topBannerRoot = _topBannerTmp.gameObject;
            }

            _topBannerRoot.SetActive(true);
            if (_topBannerTmp != null) _topBannerTmp.text = (text ?? "").ToUpperInvariant();
        }

        public static void HideTopBanner()
        {
            if (_topBannerRoot != null && _topBannerRoot.activeSelf)
                _topBannerRoot.SetActive(false);
        }

        /// <summary>
        /// Displays the compact white-ink Reddington horizon icon perched flush on the top blueprint
        /// border line (above Columns D-E, up-left of "MOUNT HOLLY ESTATE BLUEPRINT") during Nuance
        /// Paraglider targeting when Green Mora-Jai wind is active (zero spoiler text).
        /// </summary>

        // --------------------------------------------------------------------
        // 5. Topmost Screen Flash (Replaces OnGUI flash)
        // --------------------------------------------------------------------
        public static void TriggerScreenFlash(Color color, float durationSeconds = 1.25f)
        {
            if (!EnsureCanvas()) return;
            EnsureAssets();

            _flashColor = color;
            _flashDuration = Mathf.Max(0.2f, durationSeconds);
            _flashTimer = _flashDuration;

            if (_flashGo == null)
            {
                _flashImg = CreateFullStretchRawImage("CotR_ScreenFlash", _canvasRect, _texWhite, color);
                _flashGo = _flashImg.gameObject;
            }
            _flashGo.SetActive(true);
            _flashImg.color = color;
        }

        private static void TickFlash()
        {
            if (_flashGo == null || !_flashGo.activeSelf || _flashImg == null) return;
            _flashTimer -= Time.unscaledDeltaTime;
            if (_flashTimer <= 0f)
            {
                _flashGo.SetActive(false);
                return;
            }
            float alpha = Mathf.Clamp01(_flashTimer / _flashDuration) * _flashColor.a;
            _flashImg.color = new Color(_flashColor.r, _flashColor.g, _flashColor.b, alpha);
        }

        private static void DestroyFlash()
        {
            if (_flashGo != null) { Object.Destroy(_flashGo); _flashGo = null; _flashImg = null; }
            if (_curtainGo != null) { Object.Destroy(_curtainGo); _curtainGo = null; _curtainImg = null; }
        }

        // --------------------------------------------------------------------
        // 5b. Bare Centered Display Banners (Vanilla "Gambit of the Queen" & Drafting Studio Styles)
        // --------------------------------------------------------------------

        /// <summary>
        /// Displays a bare centered Cost/Tradeoff display banner (zero box, zero backdrop — modeled
        /// directly after Blue Prince's "GAMBIT OF THE QUEEN / -5 [Steps] +2 [Keys]").
        /// Use strictly when an effect unexpectedly deducts resources, locks doors, or breaks a vow.
        /// </summary>
        public static void ShowCostTradeoffBanner(
            string titleLine1,
            string titleLine2,
            string costLine,
            float holdSeconds = 2.4f,
            Color? titleTint = null,
            Color? costTint = null)
        {
            if (!EnsureCanvas()) return;
            HideCenterBanner();

            var root = new GameObject("CotR_CenterDisplayBanner");
            root.transform.SetParent(_canvasRect, false);
            var rt = root.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = new Vector2(0f, 18f);
            rt.sizeDelta = new Vector2(1280f, 360f);

            var cg = root.AddComponent<CanvasGroup>();
            cg.alpha = 0f;
            cg.interactable = false;
            cg.blocksRaycasts = false;

            Color tCol = titleTint ?? Color.white;
            Color cCol = costTint ?? new Color(0.97f, 0.97f, 0.98f, 0.98f);
            Color shCol = new Color(0f, 0f, 0f, 0.88f);

            string l1 = (titleLine1 ?? "").ToUpperInvariant();
            string l2 = (titleLine2 ?? "").ToUpperInvariant();
            string cost = (costLine ?? "").ToUpperInvariant();

            bool hasLine2 = !string.IsNullOrWhiteSpace(l2);
            float y1 = hasLine2 ? 68f : 34f;
            float y2 = -4f;
            float yCost = hasLine2 ? -76f : -46f;

            // Bold condensed Charcuterie display title with crisp shadow sibling
            AddShadowedBannerText(rt, "Title1", l1, new Vector2(0f, y1), new Vector2(1160f, 92f),
                UiFontKind.Charcuterie, 74f, tCol, shCol, charSpacing: 2.2f, shadowOffset: new Vector2(3.5f, -3.5f));

            if (hasLine2)
            {
                AddShadowedBannerText(rt, "Title2", l2, new Vector2(0f, y2), new Vector2(1160f, 92f),
                    UiFontKind.Charcuterie, 74f, tCol, shCol, charSpacing: 2.2f, shadowOffset: new Vector2(3.5f, -3.5f));
            }

            if (!string.IsNullOrWhiteSpace(cost))
            {
                AddShadowedBannerText(rt, "CostLine", cost, new Vector2(0f, yCost), new Vector2(1200f, 64f),
                    UiFontKind.Serif, 38f, cCol, shCol, charSpacing: 3.5f, shadowOffset: new Vector2(2.8f, -2.8f));
            }

            _centerBannerGo = root;
            _centerBannerCg = cg;
            _centerBannerElapsed = 0f;
            _centerBannerHold = Mathf.Max(1.0f, holdSeconds);
            root.transform.SetAsLastSibling();
        }

        /// <summary>
        /// Displays a bare centered Draft-Pool / Meta-Game architectural banner (zero box, zero backdrop —
        /// modeled directly after Drafting Studio's "YOU HAVE SUCCESSFULLY ADDED / CLOCK TOWER / PERMANENTLY / TO YOUR DRAFT POOL").
        /// Use strictly for invisible draft-pool mutations where no immediate physical change is visible.
        /// </summary>
        public static void ShowDraftPoolBanner(
            string leadLine,
            string roomName,
            string subLine1,
            string subLine2,
            float holdSeconds = 2.8f)
        {
            if (!EnsureCanvas()) return;
            HideCenterBanner();

            var root = new GameObject("CotR_CenterDisplayBanner");
            root.transform.SetParent(_canvasRect, false);
            var rt = root.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = new Vector2(0f, 12f);
            rt.sizeDelta = new Vector2(1440f, 400f);

            var cg = root.AddComponent<CanvasGroup>();
            cg.alpha = 0f;
            cg.interactable = false;
            cg.blocksRaycasts = false;

            Color mainCol = new Color(0.98f, 0.99f, 1.0f, 0.99f);
            Color subCol = new Color(0.94f, 0.96f, 0.99f, 0.96f);
            Color shCol = new Color(0f, 0f, 0f, 0.88f);

            if (!string.IsNullOrWhiteSpace(leadLine))
            {
                AddShadowedBannerText(rt, "Lead", leadLine.ToUpperInvariant(), new Vector2(0f, 118f), new Vector2(1380f, 56f),
                    UiFontKind.Architect, 34f, subCol, shCol, charSpacing: 3.0f, shadowOffset: new Vector2(2.8f, -2.8f));
            }

            if (!string.IsNullOrWhiteSpace(roomName))
            {
                AddShadowedBannerText(rt, "RoomTitle", roomName.ToUpperInvariant(), new Vector2(0f, 38f), new Vector2(1380f, 108f),
                    UiFontKind.Architect, 76f, mainCol, shCol, charSpacing: 4.5f, shadowOffset: new Vector2(3.8f, -3.8f));
            }

            if (!string.IsNullOrWhiteSpace(subLine1))
            {
                AddShadowedBannerText(rt, "Sub1", subLine1.ToUpperInvariant(), new Vector2(0f, -44f), new Vector2(1380f, 56f),
                    UiFontKind.Architect, 34f, subCol, shCol, charSpacing: 3.0f, shadowOffset: new Vector2(2.8f, -2.8f));
            }

            if (!string.IsNullOrWhiteSpace(subLine2))
            {
                AddShadowedBannerText(rt, "Sub2", subLine2.ToUpperInvariant(), new Vector2(0f, -98f), new Vector2(1380f, 56f),
                    UiFontKind.Architect, 34f, subCol, shCol, charSpacing: 3.0f, shadowOffset: new Vector2(2.8f, -2.8f));
            }

            _centerBannerGo = root;
            _centerBannerCg = cg;
            _centerBannerElapsed = 0f;
            _centerBannerHold = Mathf.Max(1.2f, holdSeconds);
            root.transform.SetAsLastSibling();
        }

        private static void AddShadowedBannerText(
            RectTransform parent,
            string name,
            string text,
            Vector2 pos,
            Vector2 size,
            UiFontKind fontKind,
            float fontSize,
            Color fillCol,
            Color shadowCol,
            float charSpacing,
            Vector2 shadowOffset)
        {
            var sh = CreateCanvasText(name + "_Shadow", parent, pos + shadowOffset, size,
                text, fontKind, fontSize, shadowCol, TextAlignmentOptions.Center, FontStyles.Bold, charSpacing);
            if (sh != null) sh.raycastTarget = false;

            var fg = CreateCanvasText(name, parent, pos, size,
                text, fontKind, fontSize, fillCol, TextAlignmentOptions.Center, FontStyles.Bold, charSpacing);
            if (fg != null) fg.raycastTarget = false;
        }

        public static void HideCenterBanner()
        {
            if (_centerBannerGo != null)
            {
                Object.Destroy(_centerBannerGo);
                _centerBannerGo = null;
                _centerBannerCg = null;
            }
            _centerBannerElapsed = 0f;
            _centerBannerHold = 0f;
        }

        private static void TickCenterBanner()
        {
            if (_centerBannerGo == null || _centerBannerCg == null) return;

            _centerBannerElapsed += Time.unscaledDeltaTime;
            float total = CenterBannerFadeIn + _centerBannerHold + CenterBannerFadeOut;
            if (_centerBannerElapsed >= total)
            {
                HideCenterBanner();
                return;
            }

            float alpha;
            if (_centerBannerElapsed < CenterBannerFadeIn)
                alpha = Mathf.Clamp01(_centerBannerElapsed / CenterBannerFadeIn);
            else if (_centerBannerElapsed <= CenterBannerFadeIn + _centerBannerHold)
                alpha = 1f;
            else
                alpha = Mathf.Clamp01(1f - (_centerBannerElapsed - CenterBannerFadeIn - _centerBannerHold) / CenterBannerFadeOut);

            _centerBannerCg.alpha = alpha;
        }

        /// <summary>Smooth pitch-black cinematic screen curtain (0 = hidden, 1 = opaque black).</summary>
        public static void SetScreenCurtain(float alpha)
        {
            float a = Mathf.Clamp01(alpha);
            if (a <= 0.002f)
            {
                if (_curtainGo != null && _curtainGo.activeSelf) _curtainGo.SetActive(false);
                return;
            }
            if (!EnsureCanvas()) return;
            EnsureAssets();

            if (_curtainGo == null)
            {
                _curtainImg = CreateFullStretchRawImage("CotR_ScreenCurtain", _canvasRect, _texWhite, new Color(0f, 0f, 0f, a));
                _curtainGo = _curtainImg.gameObject;
            }
            _curtainGo.transform.SetAsLastSibling();
            if (!_curtainGo.activeSelf) _curtainGo.SetActive(true);
            _curtainImg.color = new Color(0f, 0f, 0f, a);

            // Keep active Permanent Unlock Banner strictly above the black curtain so it fades cleanly over black!
            if (_permUnlockBannerGo != null && _permUnlockBannerGo.activeSelf)
                _permUnlockBannerGo.transform.SetAsLastSibling();
        }

        public static Color MoraJaiColorToUnity(MoraJaiColor color)
        {
            return color switch
            {
                MoraJaiColor.Blue => new Color(0.24f, 0.54f, 0.92f, 1f),
                MoraJaiColor.Red => new Color(0.80f, 0.24f, 0.24f, 1f),
                MoraJaiColor.Purple => new Color(0.56f, 0.34f, 0.78f, 1f),
                MoraJaiColor.Yellow => new Color(0.92f, 0.78f, 0.24f, 1f),
                MoraJaiColor.Green => new Color(0.26f, 0.68f, 0.38f, 1f),
                MoraJaiColor.Pink => new Color(0.88f, 0.50f, 0.68f, 1f),
                MoraJaiColor.Orange => new Color(0.90f, 0.52f, 0.20f, 1f),
                MoraJaiColor.Black => new Color(0.14f, 0.15f, 0.20f, 1f),
                _ => new Color(0.22f, 0.26f, 0.34f, 0.65f)
            };
        }

        // --------------------------------------------------------------------
        // 6. Reddington Snowglobe — Native Royal-Scepter-Pattern 8-Color Picker
        // --------------------------------------------------------------------
        // Matches vanilla `/UI OVERLAY CAM/.../ROYAL SCEPTER` dot order + Pink (8 Realm colors):
        // Blue, Purple (Bedrooms), Orange (Hallways), Green, Yellow (Shops), Red, Pink, Black.
        private static readonly MoraJaiColor[] SnowglobePickerColors =
        {
            MoraJaiColor.Blue,
            MoraJaiColor.Purple,
            MoraJaiColor.Orange,
            MoraJaiColor.Green,
            MoraJaiColor.Yellow,
            MoraJaiColor.Red,
            MoraJaiColor.Pink,
            MoraJaiColor.Black
        };

        // Ground-truth vanilla Royal Scepter dot RGBs (verified live from `ROYAL SCEPTER/.../buttons/colors/*`),
        // plus Pink calibrated to the exact painterly luminance/saturation of vanilla's palette.
        private static Color GetRoyalScepterDotColor(MoraJaiColor color)
        {
            return color switch
            {
                MoraJaiColor.Blue => new Color(0.055f, 0.498f, 0.757f, 1f),
                MoraJaiColor.Purple => new Color(0.459f, 0.282f, 0.604f, 1f),
                MoraJaiColor.Orange => new Color(0.784f, 0.490f, 0.063f, 1f),
                MoraJaiColor.Green => new Color(0.200f, 0.557f, 0.122f, 1f),
                MoraJaiColor.Yellow => new Color(0.635f, 0.584f, 0.220f, 1f),
                MoraJaiColor.Red => new Color(0.773f, 0.000f, 0.051f, 1f),
                MoraJaiColor.Pink => new Color(0.780f, 0.365f, 0.545f, 1f),
                MoraJaiColor.Black => new Color(0.025f, 0.028f, 0.036f, 1f),
                _ => new Color(0.22f, 0.26f, 0.34f, 1f)
            };
        }

        private static Color GetSnowglobeDomeTintColor(MoraJaiColor color)
        {
            return color switch
            {
                MoraJaiColor.Blue => new Color(0.28f, 0.66f, 0.96f, 1f),
                MoraJaiColor.Purple => new Color(0.62f, 0.42f, 0.86f, 1f),
                MoraJaiColor.Orange => new Color(0.94f, 0.62f, 0.20f, 1f),
                MoraJaiColor.Green => new Color(0.32f, 0.76f, 0.34f, 1f),
                MoraJaiColor.Yellow => new Color(0.92f, 0.84f, 0.34f, 1f),
                MoraJaiColor.Red => new Color(0.90f, 0.22f, 0.24f, 1f),
                MoraJaiColor.Pink => new Color(0.94f, 0.54f, 0.72f, 1f),
                MoraJaiColor.Black => new Color(0.36f, 0.40f, 0.50f, 1f),
                _ => Color.clear
            };
        }

        private static string GetSnowglobeSkyDescription(MoraJaiColor color, bool lockedToday)
        {
            if (lockedToday)
            {
                return color switch
                {
                    MoraJaiColor.Blue => "A <color=#58B2EE>clear cobalt gleam</color> brightens\nMount Holly today.",
                    MoraJaiColor.Purple => "<color=#A67ED6>Valley rain</color> is falling\nover Mount Holly today.",
                    MoraJaiColor.Orange => "<color=#E8A240>Alpine snowfall</color> is drifting\nover Mount Holly today.",
                    MoraJaiColor.Green => "<color=#60C44E>Highland winds</color> are sweeping\nacross Mount Holly today.",
                    MoraJaiColor.Yellow => "<color=#DFCC56>Rolling thunder</color> gathers\nover Mount Holly today.",
                    MoraJaiColor.Red => "A <color=#E44A52>crimson dusk</color> has settled\nover Mount Holly today.",
                    MoraJaiColor.Pink => "A <color=#ED8EB8>rose-gold heat</color> warms\nMount Holly today.",
                    MoraJaiColor.Black => "A <color=#A6B0C4>still slate fog</color> veils\nMount Holly today.",
                    _ => "Skies of the chosen color gather\nover Mount Holly today."
                };
            }

            return color switch
            {
                MoraJaiColor.Blue => "A <color=#58B2EE>clear cobalt gleam</color> will brighten\nMount Holly today.",
                MoraJaiColor.Purple => "<color=#A67ED6>Valley rain</color> will fall\nover Mount Holly today.",
                MoraJaiColor.Orange => "<color=#E8A240>Alpine snowfall</color> will drift\nover Mount Holly today.",
                MoraJaiColor.Green => "<color=#60C44E>Highland winds</color> will sweep\nacross Mount Holly today.",
                MoraJaiColor.Yellow => "<color=#DFCC56>Rolling thunder</color> will gather\nover Mount Holly today.",
                MoraJaiColor.Red => "A <color=#E44A52>crimson dusk</color> will settle\nover Mount Holly today.",
                MoraJaiColor.Pink => "A <color=#ED8EB8>rose-gold heat</color> will warm\nMount Holly today.",
                MoraJaiColor.Black => "A <color=#A6B0C4>still slate fog</color> will veil\nMount Holly today.",
                _ => "Skies of the chosen color will gather\nover Mount Holly today."
            };
        }

        /// <summary>
        /// Opens the native Royal-Scepter-pattern 8-color weather picker for the Entrance Hall
        /// Reddington Snowglobe:
        /// - Full-screen dark scrim with zero enclosing box.
        /// - Left half: large floating Snowglobe whose glass dome subtly previews the selected sky color.
        /// - Right half: Royal Scepter typography (eyebrow, stepped drop-cap VersicaSerif title,
        ///   Versica SDF dynamic color effect line, instruction line, 8 circular white-ringed color dots
        ///   with upward `Default_selector` caret, hidden-until-selected `CONFIRM` button, and quiet closing line).
        /// - Once confirmed for the day, displays vanilla's `None Left Text` read-only layout.
        /// </summary>
        public static void ShowSnowglobeColorPicker(
            string ownerKey,
            Texture2D snowglobeArtTex,
            MoraJaiColor activeColorToday,
            bool lockedToday,
            Action<MoraJaiColor> onSelectColor,
            Action onClose = null)
        {
            if (!PrepareCanvasModal(ownerKey, closeWhenBlueprintCloses: false, onClose: onClose, scrimAlpha: 0.87f))
                return;

            var contentGo = CreateUiObject("SnowglobeInspectContent", _activeModalRoot.transform);
            _activeContentRect = contentGo.GetComponent<RectTransform>();
            _activeContentRect.anchorMin = new Vector2(0.5f, 0.5f);
            _activeContentRect.anchorMax = new Vector2(0.5f, 0.5f);
            _activeContentRect.anchoredPosition = Vector2.zero;
            _activeContentRect.sizeDelta = new Vector2(1560f, 840f);
            _activeButtons.Clear();
            _hoveredButton = null;

            // LEFT HALF: Large dramatic floating Snowglobe (matching Royal Scepter's left-staged hero object)
            const float artSize = 560f;
            var artCenter = new Vector2(-420f, 8f);
            // Measured glass dome center inside reddington_snowglobe_art.png (512x512): dx=-0.0010, dy=+0.0967, diam=0.7051
            var domeCenter = artCenter + new Vector2(-0.0010f * artSize, 0.0967f * artSize);
            float domeDiam = 0.695f * artSize;

            var domeGlowImg = CreateRawImage("SnowglobeDomeGlow", _activeContentRect, domeCenter,
                new Vector2(domeDiam * 1.48f, domeDiam * 1.48f), _texDomeGlowSdf ?? _texCircleSdf, Color.clear);
            domeGlowImg.raycastTarget = false;

            if (snowglobeArtTex != null)
            {
                var artImg = CreateRawImage("SnowglobeArt", _activeContentRect, artCenter,
                    new Vector2(artSize, artSize), snowglobeArtTex, Color.white);
                artImg.raycastTarget = false;
            }

            var domeSheenImg = CreateRawImage("SnowglobeDomeSheen", _activeContentRect, domeCenter,
                new Vector2(domeDiam, domeDiam), _texDomeSkySheenSdf ?? _texCircleSdf, Color.clear);
            domeSheenImg.raycastTarget = false;

            // RIGHT HALF: Exact Royal Scepter typographic & interactive column
            const float rx = 250f;
            const float rw = 820f;

            // Small tracked uppercase eyebrow (mirrors Royal Scepter's `AN AJERAN` in `dArchitect SDF`)
            CreateCanvasText("Eyebrow", _activeContentRect, new Vector2(rx - 44f, 268f), new Vector2(rw, 38f),
                "A KEEPSAKE", UiFontKind.Architect, 22f, new Color(0.94f, 0.96f, 0.99f, 0.92f),
                TextAlignmentOptions.Center, FontStyles.Normal, charSpacing: 7.5f);

            // Stepped 2-line drop-cap VersicaSerif title (mirrors `R`OYAL / `S`CEPTER)
            var title1 = CreateCanvasText("Title1", _activeContentRect, new Vector2(rx - 48f, 198f), new Vector2(rw, 108f),
                "<size=96>R</size>EDDINGTON", UiFontKind.Serif, 64f, Color.white,
                TextAlignmentOptions.Center, FontStyles.Bold, charSpacing: 3.0f);
            title1.enableWordWrapping = false;

            var title2 = CreateCanvasText("Title2", _activeContentRect, new Vector2(rx + 56f, 118f), new Vector2(rw, 104f),
                "<size=96>S</size>NOWGLOBE", UiFontKind.Serif, 60f, Color.white,
                TextAlignmentOptions.Center, FontStyles.Bold, charSpacing: 3.0f);
            title2.enableWordWrapping = false;

            // Dynamic effect line (mirrors Royal Scepter's `COLOR description default` / `COLOR description COLOR` in `Versica SDF`)
            var skyDescTmp = CreateCanvasText("ColorDescription", _activeContentRect, new Vector2(rx, 18f), new Vector2(780f, 86f),
                GetSnowglobeSkyDescription(activeColorToday, lockedToday), UiFontKind.BrushScript, 34f,
                new Color(0.97f, 0.98f, 1.0f, 0.98f), TextAlignmentOptions.Center, FontStyles.Normal, charSpacing: 0f);

            // Instruction / already-adjusted line (mirrors Royal Scepter's `Description (3)` / `nonDescription (3)`)
            string ruleText = lockedToday
                ? "You have already adjusted the\nReddington Snowglobe's color today."
                : "Once per day, you may select a new color\nto adjust the Reddington Snowglobe.";
            CreateCanvasText("RuleLine", _activeContentRect, new Vector2(rx, lockedToday ? -86f : -66f), new Vector2(780f, 76f),
                ruleText, UiFontKind.BrushScript, 29f, new Color(0.92f, 0.94f, 0.98f, 0.92f),
                TextAlignmentOptions.Center, FontStyles.Normal, charSpacing: 0f);

            // Helper to subtly shift the left snowglobe dome preview glow & upper sky sheen
            void ApplyDomeColorPreview(MoraJaiColor c)
            {
                if (c == MoraJaiColor.None)
                {
                    domeGlowImg.color = Color.clear;
                    domeSheenImg.color = Color.clear;
                    return;
                }
                Color tint = GetSnowglobeDomeTintColor(c);
                bool isBlack = c == MoraJaiColor.Black;
                domeGlowImg.color = new Color(tint.r, tint.g, tint.b, isBlack ? 0.22f : 0.28f);
                domeSheenImg.color = new Color(tint.r, tint.g, tint.b, isBlack ? 0.30f : 0.24f);
            }

            ApplyDomeColorPreview(activeColorToday);

            // Quiet closing italic/script line (mirrors "Tomorrow, you will begin the day with Royal Scepter within your grasp.")
            CreateCanvasText("FooterLine", _activeContentRect, new Vector2(rx, -322f), new Vector2(780f, 76f),
                "Tomorrow, the glass will clear anew\nupon the Entrance Hall table.",
                UiFontKind.BrushScript, 29f, new Color(0.88f, 0.91f, 0.96f, 0.88f),
                TextAlignmentOptions.Center, FontStyles.Normal, charSpacing: 0f);

            if (lockedToday)
            {
                // Vanilla `None Left Text` read-only state: no picker buttons or Confirm, just a single calm settled color dot
                if (activeColorToday != MoraJaiColor.None)
                {
                    var settledRoot = CreateUiObject("SettledColorDot", _activeContentRect);
                    var settledRt = settledRoot.GetComponent<RectTransform>();
                    settledRt.anchorMin = new Vector2(0.5f, 0.5f);
                    settledRt.anchorMax = new Vector2(0.5f, 0.5f);
                    settledRt.anchoredPosition = new Vector2(rx, -186f);
                    settledRt.sizeDelta = new Vector2(60f, 60f);

                    var ring = CreateRawImage("WhiteOutline", settledRt, Vector2.zero, new Vector2(56f, 56f),
                        _texCircleSdf ?? _texWhite, new Color(1f, 1f, 1f, 0.94f));
                    ring.raycastTarget = false;

                    var dot = CreateRawImage("ColorDot", settledRt, Vector2.zero, new Vector2(46f, 46f),
                        _texCircleSdf ?? _texWhite, GetRoyalScepterDotColor(activeColorToday));
                    dot.raycastTarget = false;
                }
                return;
            }

            // Interactive 8-color Royal Scepter circular dot row + hidden-until-selected `CONFIRM` button
            MoraJaiColor pendingColor = MoraJaiColor.None;
            int selectedIdx = -1;
            int count = SnowglobePickerColors.Length;
            var dotScaleRects = new RectTransform[count];
            var dotRingImgs = new RawImage[count];
            var dotArrowImgs = new RawImage[count];
            var dotBindings = new UiButtonBinding[count];

            UiButtonBinding confirmBtn = CreateRoyalButton(
                "ConfirmSnowglobeBtn",
                _activeContentRect,
                new Vector2(rx, -236f),
                new Vector2(224f, 52f),
                "CONFIRM",
                enabled: false,
                onClick: () =>
                {
                    if (pendingColor == MoraJaiColor.None) return;
                    MoraJaiColor committed = pendingColor;
                    CloseActiveModal();
                    try { onSelectColor?.Invoke(committed); }
                    catch (Exception ex) { ExpansionCore.Log.Error($"[SnowglobePicker] Select callback error: {ex}"); }
                },
                fontSize: 23f);

            // Start hidden until a dot is clicked (exact vanilla `CONFIRM BUTTON` -> `EnableConfirm` flow!)
            if (confirmBtn.Rect != null)
                confirmBtn.Rect.gameObject.SetActive(false);

            void RefreshDotVisual(int index, bool isHovered)
            {
                bool isSel = index == selectedIdx;
                if (dotScaleRects[index] != null)
                {
                    float s = isSel ? 1.14f : (isHovered ? 1.10f : 1.0f);
                    dotScaleRects[index].localScale = new Vector3(s, s, 1f);
                }
                if (dotRingImgs[index] != null)
                {
                    dotRingImgs[index].color = (isSel || isHovered)
                        ? Color.white
                        : new Color(0.96f, 0.97f, 1.0f, 0.86f);
                }
                if (dotArrowImgs[index] != null)
                {
                    dotArrowImgs[index].color = isSel
                        ? new Color(1f, 1f, 1f, 0.96f)
                        : (isHovered ? new Color(1f, 1f, 1f, 0.42f) : Color.clear);
                }
            }

            const float ringSize = 56f;
            const float dotSize = 46f;
            const float hitSize = 68f;
            const float pitch = 74f;
            const float rowY = -148f;
            float startX = rx - (count - 1) * pitch * 0.5f;

            for (int i = 0; i < count; i++)
            {
                int idx = i;
                MoraJaiColor col = SnowglobePickerColors[i];
                float x = startX + i * pitch;

                var hitGo = CreateUiObject($"ScepterDot_{col}", _activeContentRect);
                var hitRt = hitGo.GetComponent<RectTransform>();
                hitRt.anchorMin = new Vector2(0.5f, 0.5f);
                hitRt.anchorMax = new Vector2(0.5f, 0.5f);
                hitRt.anchoredPosition = new Vector2(x, rowY);
                hitRt.sizeDelta = new Vector2(hitSize, hitSize);

                var visualGo = CreateUiObject("DotVisual", hitRt);
                var visualRt = visualGo.GetComponent<RectTransform>();
                visualRt.anchorMin = new Vector2(0.5f, 0.5f);
                visualRt.anchorMax = new Vector2(0.5f, 0.5f);
                visualRt.anchoredPosition = Vector2.zero;
                visualRt.sizeDelta = new Vector2(ringSize, ringSize);
                dotScaleRects[i] = visualRt;

                // Vanilla Royal Scepter `white outline` circle (size ratio ~1.21x matching 19/16)
                var ringImg = CreateRawImage("WhiteOutline", visualRt, Vector2.zero, new Vector2(ringSize, ringSize),
                    _texCircleSdf ?? _texWhite, new Color(0.96f, 0.97f, 1.0f, 0.86f));
                ringImg.raycastTarget = false;
                dotRingImgs[i] = ringImg;

                // Vanilla Royal Scepter solid circular color dot
                var fillImg = CreateRawImage("ColorDot", visualRt, Vector2.zero, new Vector2(dotSize, dotSize),
                    _texCircleSdf ?? _texWhite, GetRoyalScepterDotColor(col));
                fillImg.raycastTarget = false;

                // Vanilla Royal Scepter `Default_selector` upward white caret beneath the selected dot
                var arrowImg = CreateRawImage("SelectorArrow", hitRt, new Vector2(0f, -38f), new Vector2(16f, 11f),
                    _texUpArrowSdf ?? _texWhite, Color.clear);
                arrowImg.raycastTarget = false;
                dotArrowImgs[i] = arrowImg;

                var binding = new UiButtonBinding
                {
                    Rect = hitRt,
                    BgImage = null,
                    Enabled = true,
                    Selected = false,
                    OnHoverChanged = hovered => RefreshDotVisual(idx, hovered),
                    OnClick = () =>
                    {
                        World.NativeItemFoundShowcase.PlaySoftClickSound();
                        int prevIdx = selectedIdx;
                        selectedIdx = idx;
                        pendingColor = col;

                        if (prevIdx >= 0 && prevIdx < count)
                        {
                            dotBindings[prevIdx].Selected = false;
                            RefreshDotVisual(prevIdx, isHovered: dotBindings[prevIdx] == _hoveredButton);
                        }
                        dotBindings[idx].Selected = true;
                        RefreshDotVisual(idx, isHovered: true);

                        if (skyDescTmp != null)
                            skyDescTmp.text = GetSnowglobeSkyDescription(col, lockedToday: false);

                        ApplyDomeColorPreview(col);

                        if (confirmBtn != null)
                        {
                            confirmBtn.Enabled = true;
                            if (confirmBtn.Rect != null && !confirmBtn.Rect.gameObject.activeSelf)
                                confirmBtn.Rect.gameObject.SetActive(true);
                            ApplyButtonVisual(confirmBtn, isHovered: confirmBtn == _hoveredButton);
                        }
                    }
                };
                dotBindings[i] = binding;
                _activeButtons.Add(binding);
            }
        }

    }
}
