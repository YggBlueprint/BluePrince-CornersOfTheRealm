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
        // 1. Royal-Scepter-Style Sigil Inspect Overlay (Zero Box, Floating Emblem + Poetic Typography)
        // --------------------------------------------------------------------
        public static void ShowSigilInspectOverlay(
            string ownerKey,
            RealmId realm,
            string eyebrow,
            string titleLine1,
            string titleLine2,
            string leadLine,
            string hintLine,
            string footerLine,
            Color accentColor,
            IList<BlueprintActionButton> actions,
            MoraJaiColor[] optionalMoraJaiCorners = null,
            bool closeWhenBlueprintCloses = true,
            Action onClose = null)
        {
            if (!PrepareCanvasModal(ownerKey, closeWhenBlueprintCloses, onClose, scrimAlpha: 0.87f)) return;

            // Invisible safe-zone container (clicking outside this broad region dismisses cleanly!)
            var contentGo = CreateUiObject("InspectContent", _activeModalRoot.transform);
            _activeContentRect = contentGo.GetComponent<RectTransform>();
            _activeContentRect.anchorMin = new Vector2(0.5f, 0.5f);
            _activeContentRect.anchorMax = new Vector2(0.5f, 0.5f);
            _activeContentRect.anchoredPosition = Vector2.zero;
            _activeContentRect.sizeDelta = new Vector2(1560f, 840f);

            // LEFT SIDE: Large dramatic floating Realm Travel Memento (exact Royal Scepter composition!)
            Texture2D emblemTex = GetRealmMementoTexture(realm, accentColor, optionalMoraJaiCorners);
            Texture fennStoredCard = (realm == RealmId.FennAries) ? FennAriesEvidenceFolder.StoredCardTexture : null;
            bool useLayeredFennPeek = fennStoredCard != null && _texAriesBack != null && _texAriesFront != null;

            const float emblemSize = 580f;
            var emblemImg = CreateRawImage(
                "RealmEmblem",
                _activeContentRect,
                new Vector2(-415f, 10f),
                new Vector2(emblemSize, emblemSize),
                useLayeredFennPeek ? _texAriesBack : emblemTex,
                Color.white);
            emblemImg.rectTransform.localEulerAngles = Vector3.zero;

            if (useLayeredFennPeek)
            {
                const float cardScale = 0.66f;
                const float cardDx = 0.23f;
                const float cardDy = 0.16f;
                const float cardAngleZ = -22f;

                var peekSh = CreateRawImage(
                    "PeekCardShadow",
                    emblemImg.rectTransform,
                    new Vector2(emblemSize * (cardDx + 0.022f), emblemSize * (cardDy - 0.025f)),
                    new Vector2(emblemSize * (cardScale + 0.02f), emblemSize * (cardScale + 0.02f)),
                    _texWhite,
                    new Color(0.01f, 0.02f, 0.04f, 0.50f));
                peekSh.rectTransform.localEulerAngles = new Vector3(0f, 0f, cardAngleZ);

                var peekCard = CreateRawImage(
                    "PeekCard",
                    emblemImg.rectTransform,
                    new Vector2(emblemSize * cardDx, emblemSize * cardDy),
                    new Vector2(emblemSize * cardScale, emblemSize * cardScale),
                    _texWhite,
                    Color.white);
                peekCard.texture = fennStoredCard;
                peekCard.rectTransform.localEulerAngles = new Vector3(0f, 0f, cardAngleZ);

                var frontCover = CreateRawImage(
                    "FrontCover",
                    emblemImg.rectTransform,
                    Vector2.zero,
                    new Vector2(emblemSize, emblemSize),
                    _texAriesFront,
                    Color.white);
                frontCover.rectTransform.localEulerAngles = Vector3.zero;
            }
            else if (realm == RealmId.Eraja)
            {
                AttachErajaAnalogHands(emblemImg.rectTransform, emblemSize);
            }

            // RIGHT SIDE: Floating directly over the dark scrim — exact Royal Scepter typographic layout!
            var rightColGo = CreateUiObject("InspectRightColumn", _activeContentRect);
            var rightColRt = rightColGo.GetComponent<RectTransform>();
            rightColRt.anchorMin = Vector2.zero;
            rightColRt.anchorMax = Vector2.one;
            rightColRt.offsetMin = Vector2.zero;
            rightColRt.offsetMax = Vector2.zero;
            var rightColCg = rightColGo.AddComponent<CanvasGroup>();
            rightColCg.alpha = 1f;
            rightColCg.interactable = false;
            rightColCg.blocksRaycasts = false;

            float rx = 250f;
            float rw = 820f;

            // Small tracked uppercase eyebrow (like "AN AJERAN")
            Color eyebrowCol = Color.Lerp(accentColor, new Color(0.68f, 0.88f, 1.0f, 1f), 0.42f);
            CreateCanvasText("Eyebrow", rightColRt, new Vector2(rx, 265f), new Vector2(rw, 44f),
                (eyebrow ?? "").ToUpperInvariant(), UiFontKind.Serif, 24f, eyebrowCol,
                TextAlignmentOptions.Center, FontStyles.Bold, charSpacing: 8f);

            // Bold large serif Title (like "ROYAL" / "SCEPTER" with slight stepped offset)
            if (string.IsNullOrWhiteSpace(titleLine2))
            {
                CreateCanvasText("Title1", rightColRt, new Vector2(rx, 185f), new Vector2(rw, 110f),
                    (titleLine1 ?? "").ToUpperInvariant(), UiFontKind.Serif, 82f, Color.white,
                    TextAlignmentOptions.Center, FontStyles.Bold, charSpacing: 4f);
            }
            else
            {
                CreateCanvasText("Title1", rightColRt, new Vector2(rx - 44f, 200f), new Vector2(rw, 96f),
                    titleLine1.ToUpperInvariant(), UiFontKind.Serif, 82f, Color.white,
                    TextAlignmentOptions.Center, FontStyles.Bold, charSpacing: 3f);
                CreateCanvasText("Title2", rightColRt, new Vector2(rx + 66f, 118f), new Vector2(rw, 96f),
                    titleLine2.ToUpperInvariant(), UiFontKind.Serif, 82f, Color.white,
                    TextAlignmentOptions.Center, FontStyles.Bold, charSpacing: 3f);
            }

            // Poetic lead line (like "Blueprints are more common today.")
            CreateCanvasText("LeadLine", rightColRt, new Vector2(rx, 18f), new Vector2(rw - 40f, 82f),
                leadLine ?? "", UiFontKind.Script, 36f, new Color(0.96f, 0.97f, 0.99f, 0.98f),
                TextAlignmentOptions.Center, FontStyles.Normal, charSpacing: 0f);

            // Mysterious discovery hint (like "Once per day, you may select a new color...")
            if (!string.IsNullOrWhiteSpace(hintLine))
            {
                CreateCanvasText("HintLine", rightColRt, new Vector2(rx, -88f), new Vector2(rw - 50f, 115f),
                    hintLine, UiFontKind.Serif, 30f, new Color(0.90f, 0.93f, 0.98f, 0.94f),
                    TextAlignmentOptions.Center, FontStyles.Italic, charSpacing: 0.5f);
            }

            // Crisp thin-white-bordered dark buttons matching Royal Scepter's `CONFIRM` button!
            UiButtonBinding firstActionBtn = null;
            int count = actions != null ? actions.Count : 0;
            if (count > 0)
            {
                float btnW = 240f;
                float btnH = 56f;
                float gap = 28f;
                float totalW = count * btnW + (count - 1) * gap;
                float startX = rx - totalW * 0.5f + btnW * 0.5f;
                float btnY = -205f;

                for (int i = 0; i < count; i++)
                {
                    var act = actions[i];
                    var btn = CreateRoyalButton($"ActionBtn_{i}", rightColRt,
                        new Vector2(startX + i * (btnW + gap), btnY), new Vector2(btnW, btnH),
                        act.Label, act.Enabled, act.OnClick, 24f);
                    if (i == 0) firstActionBtn = btn;
                }
            }

            if (realm == RealmId.Eraja)
            {
                InitializeErajaControllerFocus();
            }

            if (realm == RealmId.MoraJai && optionalMoraJaiCorners != null)
            {
                AttachMoraJaiInteractiveCorners(emblemImg, firstActionBtn, null, rightColCg);
            }
        }
    }
}
