using System;
using System.Collections.Generic;
using BluePrinceExpansion.World;
using BluePrinceFramework.Interaction;
using Il2Cpp;
using Il2CppTMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.Chess
{
    /// <summary>
    /// Native 3D Chess confirmation popup cloned directly from Blue Prince's vanilla
    /// `/UI OVERLAY CAM/CHESS PIECES` reward rig, serving BOTH:
    ///   1. Base-Game Chess Power mode (Entrance Hall Blue pieces): renders the exact untouched
    ///      vanilla per-piece layout (title, description, Bishop gold / Queen steps+key icons,
    ///      original slate Bequest_Desat 3D piece, and "Do you accept this power?").
    ///   2. Red Chess Challenge mode (Red pieces): keeps the exact same native frame, Spot Light,
    ///      and YES / NO plaques, swaps the 3D piece to rich crimson red, displays concise
    ///      Red Challenge copy, and asks "Do you accept this challenge?".
    /// </summary>
    public static class NativeChessPopup
    {
        private const string ModalOwnerKey = "ExpandedChess.NativePopup";
        private const string VanillaTemplateRelPath = "CHESS PIECES";

        private static readonly Color CrimsonPieceColor = new Color(0.76f, 0.14f, 0.14f, 1f);
        private static readonly Color HoverRedTextColor = new Color(0.84f, 0.11f, 0.11f, 1f);

        private static readonly string[] PieceKeys = { "pawn", "knight", "bishop", "rook", "queen", "king" };
        private static readonly string[] PieceContainerNames = { "PAWN", "KNIGHT", "BISHOP", "ROOK", "QUEEN", "KING" };
        private static readonly string[] PieceModelNames = { "Big Pawn", "Big Knight", "Big Bishop (1)", "Big Rook", "Big Queen", "Big King" };

        private sealed class PieceSlot
        {
            public GameObject ContainerGo;
            public MeshRenderer PieceRenderer;
            public Material OriginalMat;
            public readonly List<GameObject> VanillaExtraChildren = new List<GameObject>();
        }

        private static GameObject _rigRoot;
        private static readonly Dictionary<string, PieceSlot> _pieceSlots =
            new Dictionary<string, PieceSlot>(StringComparer.OrdinalIgnoreCase);

        private static TMP_Text _redTitleTmp;
        private static TMP_Text _redBodyTmp;
        private static TMP_Text _promptTmp;
        private static TMP_Text _yesTmp;
        private static TMP_Text _noTmp;
        private static BoxCollider _useButtonCol;
        private static BoxCollider _noButtonCol;
        private static Light _spotLight;
        private static float _redBodyDefaultFontSize = 3.2f;
        private static string _noDefaultText = "NO";
        private static float _noDefaultFontSize = 7.0f;
        private static Vector4 _noDefaultMargin;
        private static TextAlignmentOptions _noDefaultAlignment = TextAlignmentOptions.TopLeft;
        private static Vector3 _yesDefaultLocalPos;
        private static Vector3 _noDefaultLocalPos;
        private static Vector3 _yesBtnDefaultLocalPos;
        private static Vector3 _noBtnDefaultLocalPos;

        private static Material _redPieceMat;
        private static Texture2D _redPieceTex;

        private static bool _active;
        private static bool _isBoundMode;
        private static bool _openedFromBlueprint;
        private static Transform _parkedMenuTf;
        private static Vector3 _savedMenuLocalPos;
        private static Camera _parkedMapCam;
        private static bool _savedMapCamEnabled;
        private static Camera _parkedRoomSelCam;
        private static bool _savedRoomSelCamEnabled;
        private static int _openedFrame = -1;
        private static int _closedFrame = -100;
        private static int _hoveredButton; // 0 = none, 1 = YES, 2 = NO
        private static Action _onAccept;
        private static Action _onDecline;

        public static bool IsActive => _active;

        /// <summary>
        /// True while the popup is open OR during the 1-frame cooldown right after closing,
        /// preventing the closing click on YES / NO from immediately re-triggering a world chess piece click.
        /// </summary>
        public static bool IsActiveOrJustClosed => _active || Time.frameCount <= _closedFrame + 1;

        public static void Reset()
        {
            Close(invokeDecline: false);

            if (_rigRoot != null)
            {
                Object.Destroy(_rigRoot);
                _rigRoot = null;
            }

            _pieceSlots.Clear();
            _redTitleTmp = null;
            _redBodyTmp = null;
            _promptTmp = null;
            _yesTmp = null;
            _noTmp = null;
            _useButtonCol = null;
            _noButtonCol = null;
            _spotLight = null;
            _hoveredButton = 0;
            _closedFrame = -100;
        }

        /// <summary>
        /// Opens the exact base-game Chess Power selection popup ("Do you accept this power?")
        /// with vanilla's untouched piece typography, icons, and slate 3D chess piece.
        /// </summary>
        public static bool ShowBasePower(string pieceKind, Action onAccept, Action onDecline = null)
        {
            return ShowInternal(
                pieceKind,
                isCrimson: false,
                useCrimsonMaterial: false,
                isBound: false,
                redTitleText: null,
                redBodyText: null,
                promptText: "Do you accept this power?",
                onAccept: onAccept,
                onDecline: onDecline);
        }

        /// <summary>
        /// Opens a read-only base-game Chess Power popup for a piece still bound to the Precipice
        /// (e.g. Banner of the King prior to castling): hides YES, shows the bound prompt, and centers CLOSE.
        /// </summary>
        public static bool ShowBoundBasePower(string pieceKind, string boundPromptText, Action onClose = null)
        {
            return ShowInternal(
                pieceKind,
                isCrimson: false,
                useCrimsonMaterial: false,
                isBound: true,
                redTitleText: null,
                redBodyText: null,
                promptText: string.IsNullOrEmpty(boundPromptText) ? "Bound to the Precipice." : boundPromptText,
                onAccept: null,
                onDecline: onClose);
        }

        /// <summary>
        /// Opens the Red Chess Challenge confirmation popup ("Do you accept this challenge?")
        /// with a crimson 3D chess piece and concise challenge copy.
        /// </summary>
        public static bool ShowRedChallenge(
            string pieceKind,
            string titleText,
            string bodyText,
            Action onAccept,
            Action onDecline = null,
            string promptText = "Do you accept this challenge?")
        {
            return ShowInternal(
                pieceKind,
                isCrimson: true,
                useCrimsonMaterial: true,
                isBound: false,
                redTitleText: titleText,
                redBodyText: bodyText,
                promptText: string.IsNullOrEmpty(promptText) ? "Do you accept this challenge?" : promptText,
                onAccept: onAccept,
                onDecline: onDecline);
        }

        /// <summary>
        /// Opens a read-only Red Chess popup (hides YES and centers CLOSE), used both for the
        /// sealed Red King prior to defeating the other five Red pieces and for revealing
        /// or inspecting a permanently unlocked Red Chess reward.
        /// </summary>
        public static bool ShowBoundRedChallenge(
            string pieceKind,
            string titleText,
            string bodyText,
            string promptText,
            bool useCrimsonPiece = true,
            Action onClose = null,
            bool fromBlueprintMenu = false)
        {
            return ShowInternal(
                pieceKind,
                isCrimson: true,
                useCrimsonMaterial: useCrimsonPiece,
                isBound: true,
                redTitleText: titleText,
                redBodyText: bodyText,
                promptText: string.IsNullOrEmpty(promptText) ? "Sealed." : promptText,
                onAccept: null,
                onDecline: onClose,
                fromBlueprintMenu: fromBlueprintMenu);
        }

        private static bool ShowInternal(
            string pieceKind,
            bool isCrimson,
            bool useCrimsonMaterial,
            bool isBound,
            string redTitleText,
            string redBodyText,
            string promptText,
            Action onAccept,
            Action onDecline,
            bool fromBlueprintMenu = false)
        {
            try
            {
                if (!EnsureRigBuilt())
                    return false;

                if (NativeBlueprintUi.HasActiveModal && !_active)
                    NativeBlueprintUi.CloseActiveModal();

                string normPiece = (pieceKind ?? "rook").Trim().ToLowerInvariant();
                if (!_pieceSlots.ContainsKey(normPiece))
                    normPiece = "rook";

                for (int i = 0; i < PieceKeys.Length; i++)
                {
                    string key = PieceKeys[i];
                    if (!_pieceSlots.TryGetValue(key, out var slot) || slot?.ContainerGo == null)
                        continue;

                    bool selected = string.Equals(key, normPiece, StringComparison.OrdinalIgnoreCase);
                    slot.ContainerGo.SetActive(selected);
                    if (!selected) continue;

                    // Base-game mode shows vanilla's exact per-piece title/text/icons; Red mode hides them
                    for (int e = 0; e < slot.VanillaExtraChildren.Count; e++)
                    {
                        var extra = slot.VanillaExtraChildren[e];
                        if (extra != null)
                            extra.SetActive(!isCrimson);
                    }

                    // Apply either crimson red material or original base-game Bequest_Desat material
                    if (slot.PieceRenderer != null)
                    {
                        if (useCrimsonMaterial && _redPieceMat != null)
                            slot.PieceRenderer.sharedMaterial = _redPieceMat;
                        else if (slot.OriginalMat != null)
                            slot.PieceRenderer.sharedMaterial = slot.OriginalMat;
                    }
                }

                if (_redTitleTmp != null)
                {
                    _redTitleTmp.gameObject.SetActive(isCrimson);
                    if (isCrimson)
                    {
                        _redTitleTmp.text = (redTitleText ?? "").ToUpperInvariant();
                        _redTitleTmp.ForceMeshUpdate(true, true);
                    }
                }

                if (_redBodyTmp != null)
                {
                    _redBodyTmp.gameObject.SetActive(isCrimson);
                    if (isCrimson)
                    {
                        string body = redBodyText ?? "";
                        int len = body.Length;
                        bool hasBreak = body.IndexOf("\n\n", StringComparison.Ordinal) >= 0;
                        float scale = (len > 140 || hasBreak) ? 0.74f : (len > 95 ? 0.84f : 1.0f);
                        float topMargin = hasBreak ? 2.05f : 2.32f;
                        _redBodyTmp.fontSize = _redBodyDefaultFontSize * scale;
                        _redBodyTmp.margin = new Vector4(8.02f, topMargin, 8.38f, -1.20f);
                        _redBodyTmp.text = body;
                        _redBodyTmp.ForceMeshUpdate(true, true);
                    }
                }

                if (_promptTmp != null)
                {
                    _promptTmp.text = promptText ?? "Do you accept this power?";
                    _promptTmp.ForceMeshUpdate(true, true);
                }

                if (_yesTmp != null)
                {
                    _yesTmp.color = Color.white;
                    _yesTmp.gameObject.SetActive(!isBound);
                }
                if (_noTmp != null)
                {
                    _noTmp.color = Color.white;
                    _noTmp.text = isBound ? "CLOSE" : _noDefaultText;
                    _noTmp.fontSize = isBound ? 6.0f : _noDefaultFontSize;
                    _noTmp.alignment = isBound ? TextAlignmentOptions.Top : _noDefaultAlignment;
                    _noTmp.margin = isBound
                        ? new Vector4(0f, _noDefaultMargin.y, 0f, _noDefaultMargin.w)
                        : _noDefaultMargin;
                    Vector3 noPos = _noDefaultLocalPos;
                    if (isBound)
                        noPos.x = (_yesBtnDefaultLocalPos.x + _noBtnDefaultLocalPos.x) * 0.5f;
                    _noTmp.transform.localPosition = noPos;
                    _noTmp.ForceMeshUpdate(true, true);
                }
                if (_spotLight != null) _spotLight.enabled = true;
                if (_useButtonCol != null)
                {
                    _useButtonCol.enabled = !isBound;
                    _useButtonCol.gameObject.SetActive(!isBound);
                }
                if (_noButtonCol != null)
                {
                    _noButtonCol.enabled = true;
                    Vector3 noBtnPos = _noBtnDefaultLocalPos;
                    if (isBound)
                        noBtnPos.x = (_yesBtnDefaultLocalPos.x + _noBtnDefaultLocalPos.x) * 0.5f;
                    _noButtonCol.transform.localPosition = noBtnPos;
                }

                _isBoundMode = isBound;
                _openedFromBlueprint = fromBlueprintMenu;
                _onAccept = isBound ? null : onAccept;
                _onDecline = onDecline;
                _hoveredButton = 0;
                _openedFrame = Time.frameCount;
                _active = true;

                // Acquire modal ownership first (pausing /UI OVERLAY CAM/MENU FSM while Blueprint is still on screen),
                // then temporarily park MENU off-screen so Blue Print never Z-clips through CotR_ChessPopup's BackDrop.
                NativeBlueprintUi.SetModalOwner(ModalOwnerKey, true, blockTabMenu: !fromBlueprintMenu);
                if (fromBlueprintMenu)
                {
                    ParkBlueprintMenuOffscreen();
                }

                _rigRoot.SetActive(true);
                return true;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[NativeChessPopup] Show('{pieceKind}', crimson={isCrimson}) failed: {ex}");
                Close(invokeDecline: false);
                return false;
            }
        }

        public static void Close(bool invokeDecline = false)
        {
            bool wasActive = _active;
            bool wasFromBlueprint = _openedFromBlueprint;
            var declineCb = invokeDecline ? _onDecline : null;

            _active = false;
            _isBoundMode = false;
            _openedFromBlueprint = false;
            _closedFrame = Time.frameCount;
            _onAccept = null;
            _onDecline = null;
            _hoveredButton = 0;

            if (_yesTmp != null) _yesTmp.color = Color.white;
            if (_noTmp != null) _noTmp.color = Color.white;

            if (_rigRoot != null && _rigRoot.activeSelf)
                _rigRoot.SetActive(false);

            if (wasFromBlueprint || _parkedMenuTf != null)
                RestoreParkedBlueprintMenu();

            if (wasActive)
                NativeBlueprintUi.SetModalOwner(ModalOwnerKey, false);

            if (declineCb != null)
            {
                try { declineCb(); }
                catch (Exception ex) { ExpansionCore.Log.Error($"[NativeChessPopup] onDecline error: {ex}"); }
            }
        }

        public static void Tick()
        {
            if (!_active) return;

            if (_rigRoot == null || !_rigRoot.activeInHierarchy)
            {
                Close(invokeDecline: false);
                return;
            }

            // Ignore input on the same frame the world click opened the popup
            if (Time.frameCount == _openedFrame)
                return;

            if (ExpansionInputService.IsUiCancelDown() ||
                (_openedFromBlueprint && ExpansionInputService.IsBlueprintToggleDown()))
            {
                NativeItemFoundShowcase.PlaySoftClickSound();
                Close(invokeDecline: true);
                return;
            }

            // Controller / keyboard Left-Right navigation between YES (1) and NO / CLOSE (2)
            Vector2Int nav = ExpansionInputService.GetNavigationPulse(includeKeyboardArrows: true);
            if (_hoveredButton == 0 && ExpansionInputService.IsControllerActive())
            {
                _hoveredButton = _isBoundMode ? 2 : 1;
                if (_yesTmp != null) _yesTmp.color = _hoveredButton == 1 ? HoverRedTextColor : Color.white;
                if (_noTmp != null) _noTmp.color = _hoveredButton == 2 ? HoverRedTextColor : Color.white;
            }

            if (nav.x != 0 || nav.y != 0)
            {
                int nextBtn = _isBoundMode ? 2 : (nav.x < 0 ? 1 : (nav.x > 0 ? 2 : (_hoveredButton == 1 ? 2 : 1)));
                if (nextBtn != _hoveredButton)
                {
                    _hoveredButton = nextBtn;
                    if (_yesTmp != null) _yesTmp.color = _hoveredButton == 1 ? HoverRedTextColor : Color.white;
                    if (_noTmp != null) _noTmp.color = _hoveredButton == 2 ? HoverRedTextColor : Color.white;
                }
            }

            if (ExpansionInputService.IsUiConfirmOrKeyboardEnterDown())
            {
                int chosen = _isBoundMode ? 2 : (_hoveredButton != 0 ? _hoveredButton : 1);
                TriggerButton(chosen);
                return;
            }

            int hitBtn = HitTestPopupButton();
            if (ExpansionInputService.DidMouseMoveThisFrame() || hitBtn != 0)
            {
                if (hitBtn != _hoveredButton && (hitBtn != 0 || !ExpansionInputService.IsControllerActive()))
                {
                    _hoveredButton = hitBtn;
                    if (_yesTmp != null) _yesTmp.color = hitBtn == 1 ? HoverRedTextColor : Color.white;
                    if (_noTmp != null) _noTmp.color = hitBtn == 2 ? HoverRedTextColor : Color.white;
                }
            }

            if (Input.GetMouseButtonDown(0))
            {
                if (hitBtn != 0)
                    TriggerButton(hitBtn);
                else if (_isBoundMode && _openedFromBlueprint)
                    TriggerButton(2);
            }
        }

        private static void ParkBlueprintMenuOffscreen()
        {
            var uiCam = NativeBlueprintUi.UiCamera;
            if (uiCam == null) return;

            if (_parkedMenuTf == null)
            {
                var menuTf = uiCam.transform.Find("MENU");
                if (menuTf != null)
                {
                    _parkedMenuTf = menuTf;
                    _savedMenuLocalPos = menuTf.localPosition;
                    menuTf.localPosition = new Vector3(_savedMenuLocalPos.x, -100f, _savedMenuLocalPos.z);
                    NativeBlueprintUi.InvalidateBlueprintVisibilityCache();
                }
            }

            if (_parkedMapCam == null)
            {
                var mapCamTf = uiCam.transform.Find("Map HOlder/Map Camera");
                var mapCam = mapCamTf != null ? mapCamTf.GetComponent<Camera>() : null;
                if (mapCam != null)
                {
                    _parkedMapCam = mapCam;
                    _savedMapCamEnabled = mapCam.enabled;
                    mapCam.enabled = false;
                }
            }

            if (_parkedRoomSelCam == null)
            {
                var selCamTf = uiCam.transform.Find("Room Selection Camera (Temp)");
                var selCam = selCamTf != null ? selCamTf.GetComponent<Camera>() : null;
                if (selCam != null)
                {
                    _parkedRoomSelCam = selCam;
                    _savedRoomSelCamEnabled = selCam.enabled;
                    selCam.enabled = false;
                }
            }
        }

        private static void RestoreParkedBlueprintMenu()
        {
            if (_parkedMenuTf != null)
            {
                _parkedMenuTf.localPosition = _savedMenuLocalPos;
                _parkedMenuTf = null;
                NativeBlueprintUi.InvalidateBlueprintVisibilityCache();
            }

            if (_parkedMapCam != null)
            {
                _parkedMapCam.enabled = _savedMapCamEnabled;
                _parkedMapCam = null;
            }

            if (_parkedRoomSelCam != null)
            {
                _parkedRoomSelCam.enabled = _savedRoomSelCamEnabled;
                _parkedRoomSelCam = null;
            }
        }

        /// <summary>
        /// Programmatic button trigger (1 = YES, 2 = NO) used by both mouse clicks and automated live verification.
        /// </summary>
        public static bool TriggerButton(int buttonIndex)
        {
            if (!_active) return false;
            if (buttonIndex == 1)
            {
                if (_isBoundMode) return false;
                NativeItemFoundShowcase.PlaySoftClickSound();
                var acceptCb = _onAccept;
                Close(invokeDecline: false);
                try { acceptCb?.Invoke(); }
                catch (Exception ex) { ExpansionCore.Log.Error($"[NativeChessPopup] onAccept error: {ex}"); }
                return true;
            }
            if (buttonIndex == 2)
            {
                NativeItemFoundShowcase.PlaySoftClickSound();
                Close(invokeDecline: true);
                return true;
            }
            return false;
        }

        /// <summary>
        /// Zero-allocation hit test against YES / NO plaques via direct Collider.Raycast on UI OVERLAY CAM.
        /// </summary>
        public static int HitTestScreenPoint(Vector3 screenPos)
        {
            var uiCam = NativeBlueprintUi.UiCamera;
            if (uiCam == null) return 0;

            Ray ray = uiCam.ScreenPointToRay(screenPos);
            if (_useButtonCol != null && _useButtonCol.enabled && _useButtonCol.Raycast(ray, out _, 100f))
                return 1;
            if (_noButtonCol != null && _noButtonCol.enabled && _noButtonCol.Raycast(ray, out _, 100f))
                return 2;
            return 0;
        }

        private static int HitTestPopupButton() => HitTestScreenPoint(Input.mousePosition);

        private static bool EnsureRigBuilt()
        {
            if (_rigRoot != null)
                return true;

            Camera uiCam = NativeBlueprintUi.UiCamera;
            if (uiCam == null)
            {
                var camGo = GameObject.Find("/UI OVERLAY CAM");
                if (camGo != null) uiCam = camGo.GetComponent<Camera>();
            }
            if (uiCam == null) return false;

            Transform templateTf = uiCam.transform.Find(VanillaTemplateRelPath);
            if (templateTf == null)
            {
                ExpansionCore.Log.Warning("[NativeChessPopup] Could not find /UI OVERLAY CAM/CHESS PIECES template.");
                return false;
            }

            _rigRoot = Object.Instantiate(templateTf.gameObject, uiCam.transform, false);
            _rigRoot.name = "CotR_ChessPopup";
            _rigRoot.SetActive(false);

            StripVanillaBehaviorScripts(_rigRoot);

            var receivedTf = _rigRoot.transform.Find("YOU RECIEVED");
            if (receivedTf != null)
                Object.Destroy(receivedTf.gameObject);

            var lightTf = _rigRoot.transform.Find("Spot Light");
            if (lightTf != null)
            {
                lightTf.gameObject.SetActive(true);
                _spotLight = lightTf.GetComponent<Light>();
            }

            var defaultTf = _rigRoot.transform.Find("Default");
            if (defaultTf == null)
            {
                ExpansionCore.Log.Warning("[NativeChessPopup] Cloned rig missing 'Default' container.");
                Reset();
                return false;
            }
            defaultTf.gameObject.SetActive(true);

            var promptTf = defaultTf.Find("Do you accept");
            if (promptTf != null)
            {
                _promptTmp = promptTf.GetComponent<TMP_Text>();
                if (_promptTmp != null)
                {
                    _promptTmp.alignment = TextAlignmentOptions.Top;
                    _promptTmp.margin = new Vector4(0f, 1.97f, 0f, -3.53f);
                    var prt = _promptTmp.rectTransform;
                    if (prt != null)
                        prt.anchoredPosition = new Vector2(-1.70f, prt.anchoredPosition.y);
                }
            }

            var spreadTf = defaultTf.Find("2 Button Spread");
            if (spreadTf != null)
            {
                spreadTf.gameObject.SetActive(true);
                var yesTf = spreadTf.Find("yeS");
                if (yesTf != null)
                {
                    _yesTmp = yesTf.GetComponent<TMP_Text>();
                    _yesDefaultLocalPos = yesTf.localPosition;
                }
                var noTf = spreadTf.Find("NO");
                if (noTf != null)
                {
                    _noTmp = noTf.GetComponent<TMP_Text>();
                    _noDefaultLocalPos = noTf.localPosition;
                    if (_noTmp != null)
                    {
                        if (!string.IsNullOrEmpty(_noTmp.text))
                            _noDefaultText = _noTmp.text;
                        _noDefaultFontSize = _noTmp.fontSize;
                        _noDefaultMargin = _noTmp.margin;
                        _noDefaultAlignment = _noTmp.alignment;
                    }
                }

                var useBtnTf = spreadTf.Find("USE BUTTON");
                var noBtnTf = spreadTf.Find("NO BUTTON");
                if (useBtnTf != null)
                {
                    StripAllMonoBehavioursOn(useBtnTf.gameObject);
                    _useButtonCol = useBtnTf.GetComponent<BoxCollider>();
                    _yesBtnDefaultLocalPos = useBtnTf.localPosition;
                }
                if (noBtnTf != null)
                {
                    StripAllMonoBehavioursOn(noBtnTf.gameObject);
                    _noButtonCol = noBtnTf.GetComponent<BoxCollider>();
                    _noBtnDefaultLocalPos = noBtnTf.localPosition;
                }
            }

            // Clone ROOK's Title and Text under Default exclusively for Red Challenge mode
            // (leaving ROOK's own children intact for Base Power mode!)
            var rookContainer = _rigRoot.transform.Find("ROOK");
            if (rookContainer != null)
            {
                var rookTitle = rookContainer.Find("Title");
                if (rookTitle != null)
                {
                    var titleClone = Object.Instantiate(rookTitle.gameObject, defaultTf, false);
                    titleClone.name = "CotR_RedTitle";
                    titleClone.SetActive(false);
                    _redTitleTmp = titleClone.GetComponent<TMP_Text>();
                    if (_redTitleTmp != null)
                    {
                        _redTitleTmp.enableWordWrapping = false;
                        _redTitleTmp.enableAutoSizing = true;
                        _redTitleTmp.fontSizeMin = 4.6f;
                        _redTitleTmp.fontSizeMax = 7.8f;
                        _redTitleTmp.margin = new Vector4(33.40f, 1.05f, -16.98f, -3.53f);
                    }
                }

                var rookText = rookContainer.Find("Text");
                if (rookText != null)
                {
                    var textClone = Object.Instantiate(rookText.gameObject, defaultTf, false);
                    textClone.name = "CotR_RedBody";
                    textClone.SetActive(false);
                    _redBodyTmp = textClone.GetComponent<TMP_Text>();
                    if (_redBodyTmp != null)
                    {
                        _redBodyDefaultFontSize = _redBodyTmp.fontSize > 0.1f ? _redBodyTmp.fontSize : 3.2f;
                        _redBodyTmp.enableWordWrapping = true;
                        _redBodyTmp.margin = new Vector4(8.02f, 2.32f, 8.38f, -1.20f);
                    }
                }
            }

            // Index all 6 piece containers, keeping vanilla text/icons intact for Base Power mode
            // and building the shared crimson Bequest material for Red Challenge mode.
            _pieceSlots.Clear();
            for (int i = 0; i < PieceKeys.Length; i++)
            {
                string key = PieceKeys[i];
                var containerTf = _rigRoot.transform.Find(PieceContainerNames[i]);
                if (containerTf == null) continue;

                var slot = new PieceSlot { ContainerGo = containerTf.gameObject };
                string expectedModel = PieceModelNames[i];

                for (int c = 0; c < containerTf.childCount; c++)
                {
                    var child = containerTf.GetChild(c);
                    if (child == null) continue;

                    bool isPieceModel = string.Equals(child.name, expectedModel, StringComparison.OrdinalIgnoreCase) ||
                                        child.name.StartsWith("Big ", StringComparison.OrdinalIgnoreCase);
                    if (isPieceModel)
                    {
                        child.gameObject.SetActive(true);
                        var mr = child.GetComponent<MeshRenderer>();
                        if (mr != null)
                        {
                            slot.PieceRenderer = mr;
                            slot.OriginalMat = mr.sharedMaterial;
                            EnsureCrimsonMaterial(slot.OriginalMat);
                        }
                    }
                    else
                    {
                        slot.VanillaExtraChildren.Add(child.gameObject);
                    }
                }

                containerTf.gameObject.SetActive(false);
                _pieceSlots[key] = slot;
            }

            if (_redTitleTmp == null || _redBodyTmp == null || _promptTmp == null || _useButtonCol == null || _noButtonCol == null)
            {
                ExpansionCore.Log.Warning(
                    $"[NativeChessPopup] Missing expected UI node (title={_redTitleTmp != null}, body={_redBodyTmp != null}, " +
                    $"prompt={_promptTmp != null}, yesCol={_useButtonCol != null}, noCol={_noButtonCol != null}).");
                Reset();
                return false;
            }

            ExpansionCore.DebugInfo($"[NativeChessPopup] Built cloned native CHESS PIECES popup ({_pieceSlots.Count}/6 pieces, Base + Red modes).");
            return true;
        }

        private static void StripVanillaBehaviorScripts(GameObject root)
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

        private static void StripAllMonoBehavioursOn(GameObject go)
        {
            var mbs = go.GetComponents<MonoBehaviour>();
            for (int i = 0; i < mbs.Length; i++)
            {
                if (mbs[i] != null)
                    Object.Destroy(mbs[i]);
            }
        }

        private static void EnsureCrimsonMaterial(Material srcMat)
        {
            if (_redPieceMat != null || srcMat == null) return;
            _redPieceTex = BuildSolidRedTexture(CrimsonPieceColor);
            var m = new Material(srcMat)
            {
                name = "CotR_ChessPopup_BequestCrimson",
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };

            if (m.HasProperty("_ColorTex")) m.SetTexture("_ColorTex", _redPieceTex);
            if (m.HasProperty("_Saturation")) m.SetFloat("_Saturation", 1.0f);
            if (m.HasProperty("_Color")) m.SetColor("_Color", new Color(0.92f, 0.92f, 0.92f, 1f));
            if (m.HasProperty("_SpecularOpacity")) m.SetFloat("_SpecularOpacity", 0.005f);
            _redPieceMat = m;
        }

        private static Texture2D BuildSolidRedTexture(Color c)
        {
            if (_redPieceTex != null) return _redPieceTex;
            var tex = new Texture2D(4, 4, TextureFormat.RGBA32, false)
            {
                name = "CotR_ChessPopup_CrimsonTex",
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            var px = new Color[16];
            for (int i = 0; i < px.Length; i++) px[i] = c;
            tex.SetPixels(px);
            tex.Apply(false, false);
            return tex;
        }
    }
}
