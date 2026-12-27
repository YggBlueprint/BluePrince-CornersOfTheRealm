using System;
using System.Collections.Generic;
using BluePrinceExpansion.World;
using BluePrinceFramework.Interaction;
using BluePrinceFramework.UI;
using BluePrinceRooms;
using Il2Cpp;
using Il2CppBluePrince.Inputs;
using Il2CppTMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.Chess
{
    public sealed partial class ExpandedChessManager : IExpansionModule
    {
        // --------------------------------------------------------------------
        // Blueprint (`Tab`) Menu Red Chess Challenge Indicator
        //
        // Clones vanilla `/UI OVERLAY CAM/MENU/Blue Print /CHESS` as a sibling
        // (`CotR_RED_CHESS`) positioned cleanly below the Blessing / Curse card and
        // centered above the INVENTORY header (`x ≈ 1402..1664, y ≈ 298..359` @ 1080p):
        //   - Clear of Experiment Post-It Note (above regular CHESS, x <= 1367)
        //   - Clear of resting Blessing / Curse card above (y <= 275)
        //   - Clear of INVENTORY header & grid below (y >= 392)
        //   - Clear of Steps/Keys/Gems/Gold/Dice to the right (x >= 1765)
        //   - Temporarily yields while the player hovers a Shrine Blessing so its
        //     hover Description Box stays 100% unobstructed.
        //
        // Clicking the indicator opens `NativeChessPopup` in Blueprint-child read-only
        // mode so the player can re-read the active challenge's terms and live status,
        // then returns seamlessly to the Blueprint Menu on CLOSE / click / Esc / Tab.
        // --------------------------------------------------------------------
        private const string RedChessBpHoverKey = "ExpandedChess.BlueprintIndicator";
        private static readonly Vector3 RedChessBpLocalOffsetFromVanilla = new Vector3(-2.70f, 0f, -0.68f);

        private static readonly Color BpRedIconActiveColor = new Color(0.95f, 0.24f, 0.25f, 1.0f);
        private static readonly Color BpRedIconFailedColor = new Color(0.56f, 0.29f, 0.30f, 0.92f);
        private static readonly Color BpRedTitleNormalColor = new Color(0.98f, 0.93f, 0.93f, 1f);
        private static readonly Color BpRedTitleHoverColor = new Color(1.00f, 0.42f, 0.42f, 1f);
        private static readonly Color BpRedTitleFailedColor = new Color(0.66f, 0.56f, 0.57f, 1f);
        private static readonly Color BpRedTitleFailedHoverColor = new Color(0.90f, 0.52f, 0.52f, 1f);

        private sealed class BlueprintRedChessSlot
        {
            public string TrialId;
            public GameObject ContainerGo;
            public BoxCollider HitCollider;
            public ControllerSelectable Selectable;
            public MeshRenderer IconRenderer;
            public TMP_Text TitleTmp;
            public GameObject HighlightGo;
        }

        private GameObject _bpRedChessRoot;
        private GameObject _bpBlessingDescBoxGo;
        private readonly Dictionary<string, BlueprintRedChessSlot> _bpRedChessSlots =
            new Dictionary<string, BlueprintRedChessSlot>(StringComparer.OrdinalIgnoreCase);
        private string _bpRedChessShownTrialId = "";
        private bool _bpRedChessShownFailed;
        private bool _bpRedChessHovered;
        private float _bpRedChessRetryAt;

        private static Material _bpRedChessIconMat;
        private static Material _bpRedChessIconFailedMat;

        private void ResetRedChessBlueprintIndicatorOnNewDay()
        {
            if (_bpRedChessRoot != null)
            {
                Object.Destroy(_bpRedChessRoot);
                _bpRedChessRoot = null;
            }
            _bpBlessingDescBoxGo = null;
            _bpRedChessSlots.Clear();
            _bpRedChessShownTrialId = "";
            _bpRedChessShownFailed = false;
            _bpRedChessHovered = false;
            _bpRedChessRetryAt = 0f;
            NativeBlueprintUi.SetBlueprintHoverCursor(RedChessBpHoverKey, false);
        }

        private static string GetDisplayedBlueprintRedTrialId(out bool isArmedForTomorrow)
        {
            if (!string.IsNullOrEmpty(ActiveRedTrialToday))
            {
                isArmedForTomorrow = false;
                return ActiveRedTrialToday;
            }

            string armed = ExpansionSaveState.Current != null ? ExpansionSaveState.Current.ArmedRedChessTrial : null;
            if (!string.IsNullOrEmpty(armed))
            {
                isArmedForTomorrow = true;
                return armed;
            }

            isArmedForTomorrow = false;
            return null;
        }

        private void TickRedChessBlueprintIndicator()
        {
            string trialId = GetDisplayedBlueprintRedTrialId(out bool isArmedForTomorrow);
            if (string.IsNullOrEmpty(trialId))
            {
                if (_bpRedChessRoot != null && _bpRedChessRoot.activeSelf)
                    _bpRedChessRoot.SetActive(false);
                if (_bpRedChessHovered)
                    ClearRedChessBlueprintHover();
                _bpRedChessShownTrialId = "";
                return;
            }

            if (!NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen())
            {
                if (_bpRedChessHovered)
                    ClearRedChessBlueprintHover();
                return;
            }

            if (!EnsureRedChessBlueprintIndicatorBuilt())
                return;

            // Yield cleanly while the player hovers a Shrine Blessing so its hover Description Box stays unobstructed.
            if (_bpBlessingDescBoxGo != null && _bpBlessingDescBoxGo.activeInHierarchy)
            {
                if (_bpRedChessRoot.activeSelf)
                    _bpRedChessRoot.SetActive(false);
                if (_bpRedChessHovered)
                    ClearRedChessBlueprintHover();
                return;
            }

            bool failed = !isArmedForTomorrow && RedTrialFailedToday;
            if (!_bpRedChessRoot.activeSelf ||
                !string.Equals(_bpRedChessShownTrialId, trialId, StringComparison.OrdinalIgnoreCase) ||
                _bpRedChessShownFailed != failed)
            {
                SyncRedChessBlueprintSlotVisual(trialId, failed);
            }

            if (NativeBlueprintUi.HasActiveModal || NativeChessPopup.IsActiveOrJustClosed)
            {
                if (_bpRedChessHovered)
                    ClearRedChessBlueprintHover();
                return;
            }

            if (!_bpRedChessSlots.TryGetValue(trialId, out var slot) || slot == null || slot.HitCollider == null)
                return;

            var uiCam = NativeBlueprintUi.UiCamera;
            if (uiCam == null) return;

            bool ctrlSel = BlueprintSelectorBridge.IsSelected(slot.Selectable);
            Ray ray = uiCam.ScreenPointToRay(Input.mousePosition);
            bool mouseHit = slot.HitCollider.enabled && slot.HitCollider.Raycast(ray, out _, 100f);
            bool hit = ctrlSel || mouseHit;

            if (hit != _bpRedChessHovered)
            {
                _bpRedChessHovered = hit;
                ApplyRedChessSlotHoverVisual(slot, hit, failed);
                NativeBlueprintUi.SetBlueprintHoverCursor(RedChessBpHoverKey, hit);
            }

            if ((mouseHit && Input.GetMouseButtonDown(0)) || (ctrlSel && ExpansionInputService.IsUiConfirmDown()))
            {
                ClearRedChessBlueprintHover();
                NativeItemFoundShowcase.PlaySoftClickSound();
                OpenActiveRedTrialInspectFromBlueprint(trialId, isArmedForTomorrow);
            }
        }

        private bool EnsureRedChessBlueprintIndicatorBuilt()
        {
            if (_bpRedChessRoot != null)
                return true;

            float now = Time.unscaledTime;
            if (now < _bpRedChessRetryAt)
                return false;

            var bpGo = NativeBlueprintUi.BlueprintMenuGo;
            if (bpGo == null)
            {
                _bpRedChessRetryAt = now + 1.0f;
                return false;
            }

            var vanillaChessTf = bpGo.transform.Find("CHESS");
            if (vanillaChessTf == null)
            {
                _bpRedChessRetryAt = now + 2.0f;
                return false;
            }

            var clone = Object.Instantiate(vanillaChessTf.gameObject, bpGo.transform, false);
            clone.name = "CotR_RED_CHESS";
            clone.transform.localPosition = vanillaChessTf.localPosition + RedChessBpLocalOffsetFromVanilla;
            clone.transform.localRotation = vanillaChessTf.localRotation;
            clone.transform.localScale = vanillaChessTf.localScale;
            clone.SetActive(false);

            StripPlayMakerFromClone(clone);

            _bpRedChessSlots.Clear();
            RegisterRedChessBlueprintSlot(clone.transform, "PAWN",   TrialRedPawn);
            RegisterRedChessBlueprintSlot(clone.transform, "KNIGHT", TrialRedKnight);
            RegisterRedChessBlueprintSlot(clone.transform, "BISHOP", TrialRedBishop);
            RegisterRedChessBlueprintSlot(clone.transform, "ROOK",   TrialRedRook);
            RegisterRedChessBlueprintSlot(clone.transform, "QUEEN",  TrialRedQueen);
            RegisterRedChessBlueprintSlot(clone.transform, "KING",   TrialRedKing);

            if (_bpRedChessSlots.Count == 0)
            {
                Object.Destroy(clone);
                _bpRedChessRetryAt = now + 2.0f;
                return false;
            }

            _bpRedChessRoot = clone;
            var blessDescTf = bpGo.transform.Find("BLESSING MENU/Blessing Default/Description Box");
            _bpBlessingDescBoxGo = blessDescTf != null ? blessDescTf.gameObject : null;
            _bpRedChessShownTrialId = "";
            ExpansionCore.DebugInfo($"[ExpandedChess] Built Blueprint Menu Red Chess indicator ({_bpRedChessSlots.Count}/6 pieces).");
            return true;
        }

        private void RegisterRedChessBlueprintSlot(Transform root, string childName, string trialId)
        {
            var pieceTf = root.Find(childName);
            if (pieceTf == null) return;

            pieceTf.gameObject.SetActive(false);

            var col = pieceTf.GetComponent<BoxCollider>();
            MeshRenderer iconMr = null;
            var iconTf = pieceTf.Find("chess icon");
            if (iconTf != null)
            {
                // Normalize icon X/Z so every piece sits at a uniform left column with generous
                // clearance before the title block (matching vanilla ROOK's icon-to-text gap).
                iconTf.localPosition = new Vector3(-1.08f, -5.49f, -0.97f);
                iconMr = iconTf.GetComponent<MeshRenderer>();
                if (iconMr != null && iconMr.sharedMaterial != null)
                    EnsureBlueprintRedIconMaterials(iconMr.sharedMaterial);
            }

            TMP_Text titleTmp = null;
            var titleTf = pieceTf.Find("chess title");
            if (titleTf != null)
            {
                // Shift the TMP rect right of the icon (matching vanilla ROOK's -0.485 shift with
                // extra margin for wider silhouettes like Knight/Bishop/Queen) so text is centered
                // cleanly in the space right of the icon and can never overlap it.
                titleTf.localPosition = new Vector3(-0.56f, -5.55f, -1.072f);
                titleTmp = titleTf.GetComponent<TMP_Text>();
                if (titleTmp != null)
                {
                    titleTmp.enableWordWrapping = false;
                    titleTmp.enableAutoSizing = true;
                    titleTmp.fontSizeMin = 17f;
                    titleTmp.fontSizeMax = 22.5f;
                    titleTmp.alignment = TextAlignmentOptions.Center;
                    titleTmp.margin = new Vector4(19.334f, 1.162f, -15.50f, -1.626f);
                    titleTmp.text = RedTrialBlueprintTitle(trialId);
                    titleTmp.color = BpRedTitleNormalColor;
                    titleTmp.ForceMeshUpdate(true, true);
                }
            }

            var hlTf = pieceTf.Find("Highlight_selector_room");
            GameObject hlGo = hlTf != null ? hlTf.gameObject : null;
            if (hlGo != null)
                hlGo.SetActive(false);

            var sel = BlueprintSelectorBridge.EnsureRegistered(pieceTf.gameObject, new Vector3(1.5f, 0.7f, 0.5f));
            _bpRedChessSlots[trialId] = new BlueprintRedChessSlot
            {
                TrialId = trialId,
                ContainerGo = pieceTf.gameObject,
                HitCollider = col,
                Selectable = sel,
                IconRenderer = iconMr,
                TitleTmp = titleTmp,
                HighlightGo = hlGo
            };
        }

        private void SyncRedChessBlueprintSlotVisual(string activeTrialId, bool failed)
        {
            _bpRedChessShownTrialId = activeTrialId ?? "";
            _bpRedChessShownFailed = failed;

            if (_bpRedChessRoot == null) return;
            if (!_bpRedChessRoot.activeSelf)
                _bpRedChessRoot.SetActive(true);

            for (int i = 0; i < AllRedTrials.Length; i++)
            {
                string id = AllRedTrials[i];
                if (!_bpRedChessSlots.TryGetValue(id, out var slot) || slot?.ContainerGo == null)
                    continue;

                bool show = string.Equals(id, activeTrialId, StringComparison.OrdinalIgnoreCase);
                if (slot.ContainerGo.activeSelf != show)
                    slot.ContainerGo.SetActive(show);

                if (!show)
                {
                    if (slot.HighlightGo != null && slot.HighlightGo.activeSelf)
                        slot.HighlightGo.SetActive(false);
                    continue;
                }

                if (slot.IconRenderer != null)
                {
                    Material targetMat = failed ? _bpRedChessIconFailedMat : _bpRedChessIconMat;
                    if (targetMat != null)
                        slot.IconRenderer.sharedMaterial = targetMat;
                }

                if (slot.TitleTmp != null)
                {
                    slot.TitleTmp.text = RedTrialBlueprintTitle(id);
                    slot.TitleTmp.ForceMeshUpdate(true, true);
                }

                ApplyRedChessSlotHoverVisual(slot, _bpRedChessHovered, failed);
            }
        }

        private static void ApplyRedChessSlotHoverVisual(BlueprintRedChessSlot slot, bool hovered, bool failed)
        {
            if (slot == null) return;
            if (slot.HighlightGo != null && slot.HighlightGo.activeSelf != hovered)
                slot.HighlightGo.SetActive(hovered);
            if (slot.TitleTmp != null)
            {
                slot.TitleTmp.color = failed
                    ? (hovered ? BpRedTitleFailedHoverColor : BpRedTitleFailedColor)
                    : (hovered ? BpRedTitleHoverColor : BpRedTitleNormalColor);
            }
        }

        private void ClearRedChessBlueprintHover()
        {
            _bpRedChessHovered = false;
            NativeBlueprintUi.SetBlueprintHoverCursor(RedChessBpHoverKey, false);

            if (!string.IsNullOrEmpty(_bpRedChessShownTrialId) &&
                _bpRedChessSlots.TryGetValue(_bpRedChessShownTrialId, out var slot))
            {
                ApplyRedChessSlotHoverVisual(slot, hovered: false, failed: _bpRedChessShownFailed);
            }
        }

        private void OpenActiveRedTrialInspectFromBlueprint(string trialId, bool isArmedForTomorrow)
        {
            string piece = FriendlyPieceName(trialId);
            string title = RedTrialPopupTitle(trialId);
            string body = RedTrialConciseDescription(trialId, armsForTomorrow: isArmedForTomorrow);
            string statusPrompt = BuildBlueprintInspectPrompt(trialId, isArmedForTomorrow);

            NativeChessPopup.ShowBoundRedChallenge(
                piece,
                title,
                body,
                statusPrompt,
                useCrimsonPiece: true,
                onClose: null,
                fromBlueprintMenu: true);
        }

        private string BuildBlueprintInspectPrompt(string trialId, bool isArmedForTomorrow)
        {
            if (isArmedForTomorrow)
                return "Begins tomorrow morning.";

            if (RedTrialFailedToday)
            {
                return trialId switch
                {
                    TrialRedPawn => "Vow broken — a Red Room was drafted today.",
                    TrialRedQueen => "Vow broken — a non-Blue room was drafted today.",
                    TrialRedRook => "Caught by the Shadow today.",
                    _ => "Challenge failed today."
                };
            }

            switch (trialId)
            {
                case TrialRedKing:
                    return $"Active challenge. Rubies today: {CountRubiesPickedUpToday()}/{KingRubiesRequired}.";
                case TrialRedQueen:
                    return $"Active challenge. Blue rooms: {CountFullManorTiles()}/{QueenFullManorTiles}.";
                case TrialRedBishop:
                    return GameBridge.Count("Gold") >= BishopGoldRequired
                        ? "500 Gold ready — reach Room 46."
                        : "Active challenge.";
                case TrialRedKnight:
                    return HasAllRedKnightWeapons()
                        ? "All armaments held — reach Room 46."
                        : "Active challenge.";
                default:
                    return "Active challenge.";
            }
        }

        private static string RedTrialBlueprintTitle(string id) => id switch
        {
            TrialRedPawn   => "BURDEN OF\nTHE PAWN",
            TrialRedKnight => "ARSENAL OF\nTHE KNIGHT",
            TrialRedBishop => "TITHE OF\nTHE BISHOP",
            TrialRedRook   => "SHADOW OF\nTHE ROOK",
            TrialRedQueen  => "COURT OF\nTHE QUEEN",
            TrialRedKing   => "CROWN OF\nTHE KING",
            _ => id
        };

        private static void EnsureBlueprintRedIconMaterials(Material srcMat)
        {
            if (srcMat == null) return;

            // Vanilla chess icons use `Unlit/UnlitTwoSidedVC` (vertex-color only, ignoring `_Color`),
            // with `ui-atlas` as `mainTexture`. Cloning onto `Sprites/Default` preserves exact atlas
            // alpha-cutout while allowing crisp crimson tinting via `_Color`!
            Texture mainTex = srcMat.mainTexture;
            Shader spriteShader = Shader.Find("Sprites/Default");

            if (_bpRedChessIconMat == null)
            {
                var mat = spriteShader != null
                    ? new Material(spriteShader)
                    : new Material(srcMat);
                mat.name = "CotR_BlueprintRedChessIcon";
                mat.hideFlags = HideFlags.DontUnloadUnusedAsset;
                if (mainTex != null && mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", mainTex);
                if (mat.HasProperty("_Color")) mat.SetColor("_Color", BpRedIconActiveColor);
                _bpRedChessIconMat = mat;
            }

            if (_bpRedChessIconFailedMat == null)
            {
                var mat = spriteShader != null
                    ? new Material(spriteShader)
                    : new Material(srcMat);
                mat.name = "CotR_BlueprintRedChessIconFailed";
                mat.hideFlags = HideFlags.DontUnloadUnusedAsset;
                if (mainTex != null && mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", mainTex);
                if (mat.HasProperty("_Color")) mat.SetColor("_Color", BpRedIconFailedColor);
                _bpRedChessIconFailedMat = mat;
            }
        }

        private static void StripPlayMakerFromClone(GameObject root)
        {
            var fsms = root.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++)
            {
                if (fsms[i] != null)
                    Object.Destroy(fsms[i]);
            }

            var mbs = root.GetComponentsInChildren<MonoBehaviour>(true);
            for (int i = 0; i < mbs.Length; i++)
            {
                var mb = mbs[i];
                if (mb == null) continue;
                string typeName = mb.GetIl2CppType()?.Name ?? "";
                if (typeName.IndexOf("PlayMaker", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    typeName.IndexOf("Fsm", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Object.Destroy(mb);
                }
            }
        }

        // --------------------------------------------------------------------
        // Live-Verification Debug Helpers
        // --------------------------------------------------------------------
#if DEBUG
        public static bool DebugActivateRedTrialToday(string trialId)
        {
            if (_instance == null || string.IsNullOrWhiteSpace(trialId)) return false;
            _instance.ActivateRedTrialNow(trialId.Trim(), isDawnStart: false);
            return true;
        }

        public static void DebugClearActiveRedTrialToday()
        {
            ActiveRedTrialToday = "";
            RedTrialFailedToday = false;
            if (ExpansionSaveState.Current != null)
                ExpansionSaveState.Current.ArmedRedChessTrial = "";
            World.BelvedereController.NotifyRedTrialChanged();
            World.TravelMementoDisplay.RefreshAllTableDisplays();
        }

        public static string DebugGetRedChessBlueprintIndicatorRect()
        {
            if (_instance == null || _instance._bpRedChessRoot == null || !_instance._bpRedChessRoot.activeInHierarchy)
                return "inactive";

            string id = _instance._bpRedChessShownTrialId;
            if (string.IsNullOrEmpty(id) || !_instance._bpRedChessSlots.TryGetValue(id, out var slot) || slot?.HitCollider == null)
                return "no-slot";

            var uiCam = NativeBlueprintUi.UiCamera;
            if (uiCam == null) return "no-cam";

            Bounds b = slot.HitCollider.bounds;
            Vector3 c = b.center;
            Vector3 e = b.extents;
            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;
            for (int sx = -1; sx <= 1; sx += 2)
            {
                for (int sy = -1; sy <= 1; sy += 2)
                {
                    for (int sz = -1; sz <= 1; sz += 2)
                    {
                        Vector3 sp = uiCam.WorldToScreenPoint(new Vector3(c.x + sx * e.x, c.y + sy * e.y, c.z + sz * e.z));
                        if (sp.x < minX) minX = sp.x;
                        if (sp.x > maxX) maxX = sp.x;
                        if (sp.y < minY) minY = sp.y;
                        if (sp.y > maxY) maxY = sp.y;
                    }
                }
            }
            float cx = (minX + maxX) * 0.5f;
            float cy = (minY + maxY) * 0.5f;
            return $"trial={id} failed={RedTrialFailedToday} rect=({minX:F0},{minY:F0})-({maxX:F0},{maxY:F0}) center=({cx:F0},{cy:F0})";
        }
#endif
    }
}
