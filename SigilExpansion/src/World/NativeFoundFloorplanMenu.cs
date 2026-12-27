using System;
using BluePrinceFramework.Interaction;
using BluePrinceRooms;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using Il2CppTMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// Native Blue Prince "You found a secret Floorplan!" pickup UI (Priority 22).
    /// Clones vanilla `/UI OVERLAY CAM/UI Documents/MINI MENUS/Throne Room Find - menu` verbatim
    /// (unrolled 3D `Blueprint Unrolled A 2` + `OUT_Blueprint Unrolled A`, `FLOORPLAN 1 (1)` card,
    /// `Document Light`, `BLACK BACKGROUND (4)`, `1820modern SDF` prompt `TEXT`, and native
    /// `2 Button Spread (2)` `YES BUTTON` / `NO BUTTON`), strips all vanilla PlayMakerFSMs so
    /// vanilla Throne Room flags are never touched, swaps the floorplan card texture & room title,
    /// and drives YES / NO hover & click cleanly via `UI OVERLAY CAM` raycasting.
    /// </summary>
    public sealed class NativeFoundFloorplanMenu : IExpansionModule
    {
        public string Name => "Native Found Floorplan Menu";
        public int Priority => 22;

        private const string TemplatePath = "/UI OVERLAY CAM/UI Documents/MINI MENUS/Throne Room Find - menu";
        private const string ModalOwnerKey = "NativeFoundFloorplanMenu";

        private static NativeFoundFloorplanMenu _instance;

        private GameObject _clonedMenuGo;
        private Camera _uiOverlayCam;
        private MeshRenderer _cardRenderer;
        private Material _clonedCardMat;
        private TextMeshPro _promptTmp;
        private string _templatePromptText;

        private Transform _yesBtnTf;
        private Transform _noBtnTf;
        private MeshRenderer _yesBtnMr;
        private MeshRenderer _noBtnMr;
        private TextMeshPro _yesTmp;
        private TextMeshPro _noTmp;
        private Color _yesBaseColor = Color.white;
        private Color _noBaseColor = Color.white;
        private Vector3 _yesBaseScale = Vector3.one;
        private Vector3 _noBaseScale = Vector3.one;

        private bool _isOpen;
        private int _openedFrame = -1;
        private int _hoveredBtn; // 0 = none, 1 = YES, 2 = NO
        private Action _onAccept;
        private Action _onDecline;

        public static bool IsOpen => _instance != null && _instance._isOpen;

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
        }

        public void OnNewDay(int dayNumber)
        {
            CloseInternal(invokeDecline: false);
            if (_clonedMenuGo != null)
            {
                Object.Destroy(_clonedMenuGo);
                _clonedMenuGo = null;
            }
            if (_clonedCardMat != null)
            {
                Object.Destroy(_clonedCardMat);
                _clonedCardMat = null;
            }
            _uiOverlayCam = null;
            _cardRenderer = null;
            _promptTmp = null;
            _templatePromptText = null;
            _yesBtnTf = null;
            _noBtnTf = null;
            _yesBtnMr = null;
            _noBtnMr = null;
            _yesTmp = null;
            _noTmp = null;
        }

        public static bool Show(
            string roomDisplayName,
            Texture2D floorplanCardTex,
            Action onAccept,
            Action onDecline = null,
            bool isDelvingPool = false)
        {
            var inst = _instance;
            if (inst == null) return false;
            return inst.OpenMenu(roomDisplayName, floorplanCardTex, onAccept, onDecline, isDelvingPool);
        }

        /// <summary>
        /// Formats a native Found Floorplan prompt (either standalone <c>Throne Room Find - menu</c>
        /// or letter-embedded <c>Closed Exhibit Find - menu</c>), substituting the room display name
        /// and optionally styling "delving" in dark Blackprint ink for Orindian Ruins B2 floorplans.
        /// </summary>
        public static string FormatFoundFloorplanPrompt(
            string templateText,
            string templateRoomToken,
            string roomDisplayName,
            bool isDelvingPool,
            bool darkBackdrop = true)
        {
            string upperName = (roomDisplayName ?? "FLOORPLAN").Trim().ToUpperInvariant();
            string result;
            if (!string.IsNullOrEmpty(templateText) &&
                !string.IsNullOrEmpty(templateRoomToken) &&
                templateText.IndexOf(templateRoomToken, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                result = ReplaceCaseInsensitive(templateText, templateRoomToken, upperName);
            }
            else
            {
                result =
                    "You found a secret Floorplan!\n\n" +
                    "<size=1>Would you like to <b><size=1.2>permanently</b></size> add\n" +
                    $"</size><size=1.5><b>{upperName}</b></size>\n" +
                    "to your drafting pool?";
            }

            if (isDelvingPool)
            {
                // Standalone Throne Room Find - menu sits over a dark scrim (`BLACK BACKGROUND (4)`),
                // so use readable shadowed obsidian-slate (#636C7B); letter-embedded Closed Exhibit Find - menu
                // sits over open daylight sky, where deep Blackprint ink (#14161D) reads with crisp contrast.
                string styledDelving = darkBackdrop
                    ? "<b><color=#636C7B>delving</color></b>"
                    : "<b><color=#14161D>delving</color></b>";
                if (result.IndexOf("drafting", StringComparison.OrdinalIgnoreCase) >= 0)
                    result = ReplaceCaseInsensitive(result, "drafting", styledDelving);
            }

            return result;
        }

#if DEBUG
        public static bool DebugAcceptCurrent()
        {
            var inst = _instance;
            if (inst == null || !inst._isOpen) return false;
            inst.ConfirmAccept();
            return true;
        }

        public static bool DebugDeclineCurrent()
        {
            var inst = _instance;
            if (inst == null || !inst._isOpen) return false;
            inst.ConfirmDecline();
            return true;
        }

        public static void DebugForceClose()
        {
            var inst = _instance;
            if (inst != null && inst._isOpen)
                inst.CloseInternal(invokeDecline: false);
        }
#endif

        private bool OpenMenu(string roomDisplayName, Texture2D floorplanCardTex, Action onAccept, Action onDecline, bool isDelvingPool)
        {
            if (_isOpen)
                CloseInternal(invokeDecline: false);

            if (!EnsureClonedMenu())
            {
                ExpansionCore.Log.Warning("[NativeFoundFloorplanMenu] Could not clone vanilla 'Throne Room Find - menu'.");
                return false;
            }

            try
            {
                // 1. Update prompt TMP text preserving vanilla's exact rich-text tags & spacing
                string upperName = (roomDisplayName ?? "FLOORPLAN").Trim().ToUpperInvariant();
                if (_promptTmp != null)
                {
                    _promptTmp.text = FormatFoundFloorplanPrompt(_templatePromptText, "THRONE ROOM", upperName, isDelvingPool, darkBackdrop: true);
                    _promptTmp.ForceMeshUpdate(true, true);
                }

                // 2. Swap the floorplan card texture on FLOORPLAN 1 (1)
                if (_cardRenderer != null && floorplanCardTex != null)
                {
                    if (_clonedCardMat == null)
                    {
                        var srcMat = _cardRenderer.sharedMaterial;
                        _clonedCardMat = srcMat != null
                            ? new Material(srcMat) { name = "CotR_FoundFloorplanCardMat", hideFlags = HideFlags.DontUnloadUnusedAsset }
                            : new Material(Shader.Find("Unlit/Texture") ?? Shader.Find("Sprites/Default")) { name = "CotR_FoundFloorplanCardMat", hideFlags = HideFlags.DontUnloadUnusedAsset };
                    }
                    _clonedCardMat.mainTexture = floorplanCardTex;
                    if (_clonedCardMat.HasProperty("_MainTex")) _clonedCardMat.SetTexture("_MainTex", floorplanCardTex);
                    if (_clonedCardMat.HasProperty("_BaseMap")) _clonedCardMat.SetTexture("_BaseMap", floorplanCardTex);
                    if (_clonedCardMat.HasProperty("_ColorTex")) _clonedCardMat.SetTexture("_ColorTex", floorplanCardTex);
                    if (_clonedCardMat.HasProperty("_Color")) _clonedCardMat.SetColor("_Color", Color.white);
                    _cardRenderer.sharedMaterial = _clonedCardMat;
                    _cardRenderer.enabled = true;
                }

                // 3. Force canonical active visual state across the cloned rig
                EnsureChildrenActive(_clonedMenuGo.transform);
                var exitClick = _clonedMenuGo.transform.Find("EXITCLICK");
                if (exitClick != null) exitClick.gameObject.SetActive(false);

                _onAccept = onAccept;
                _onDecline = onDecline;
                _hoveredBtn = ExpansionInputService.IsControllerActive() ? 1 : 0;
                ApplyButtonHoverVisuals(_hoveredBtn);

                // 4. Acquire NativeBlueprintUi modal lock (freezes FPS, unlocks mouse, sets cursor & blocks Tab/Esc)
                NativeBlueprintUi.SetModalCursorIndex(1);
                NativeBlueprintUi.SetModalOwner(ModalOwnerKey, true, blockTabMenu: true);

                _clonedMenuGo.SetActive(true);
                _isOpen = true;
                _openedFrame = Time.frameCount;

                ExpansionAudioService.PlayOneShot2D("Paper (MAP) Unroll 1", 0.65f, 1.0f, MixerBus.Gameplay);
                ExpansionCore.DebugInfo($"[NativeFoundFloorplanMenu] Opened native Found Floorplan menu for '{upperName}'.");
                return true;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[NativeFoundFloorplanMenu] OpenMenu failed: {ex}");
                CloseInternal(invokeDecline: false);
                return false;
            }
        }

        private bool EnsureClonedMenu()
        {
            if (_clonedMenuGo != null && _uiOverlayCam != null)
                return true;

            var uiCamGo = GameObject.Find("/UI OVERLAY CAM");
            if (uiCamGo != null)
                _uiOverlayCam = uiCamGo.GetComponent<Camera>();

            var template = GameObject.Find(TemplatePath);
            if (template == null)
                return false;

            var clone = Object.Instantiate(template, template.transform.parent, false);
            clone.name = "CotR_FoundFloorplanMenu";
            clone.SetActive(false);

            // Force canonical level2 transform from Throne Room Find - menu
            clone.transform.localPosition = new Vector3(-0.001f, -0.022f, 4.852f);
            clone.transform.localRotation = template.transform.localRotation;
            clone.transform.localScale = new Vector3(2.103f, 0.114f, 1.955f);

            // Strip ALL vanilla PlayMakerFSMs so vanilla Throne Room flags/events can never fire!
            var fsms = clone.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++)
            {
                if (fsms[i] != null)
                    Object.Destroy(fsms[i]);
            }

            // Disable vanilla EXITCLICK (we handle Esc / NO BUTTON cleanly in C#)
            var exitClick = clone.transform.Find("EXITCLICK");
            if (exitClick != null)
                exitClick.gameObject.SetActive(false);

            // Cache card renderer, prompt TMP, and YES/NO buttons
            var cardTf = clone.transform.Find("FLOORPLAN 1 (1)");
            if (cardTf != null)
                _cardRenderer = cardTf.GetComponent<MeshRenderer>();

            var textTf = clone.transform.Find("TEXT");
            if (textTf != null)
            {
                _promptTmp = textTf.GetComponent<TextMeshPro>();
                if (_promptTmp != null)
                    _templatePromptText = _promptTmp.text;
            }

            var spread = clone.transform.Find("2 Button Spread (2)");
            if (spread != null)
            {
                _yesBtnTf = spread.Find("YES BUTTON");
                _noBtnTf = spread.Find("NO BUTTON");
                if (_yesBtnTf != null)
                {
                    _yesBtnMr = _yesBtnTf.GetComponent<MeshRenderer>();
                    _yesBaseScale = _yesBtnTf.localScale;
                }
                if (_noBtnTf != null)
                {
                    _noBtnMr = _noBtnTf.GetComponent<MeshRenderer>();
                    _noBaseScale = _noBtnTf.localScale;
                }

                var yesLabelTf = spread.Find("YES");
                var noLabelTf = spread.Find("NO");
                if (yesLabelTf != null)
                {
                    _yesTmp = yesLabelTf.GetComponent<TextMeshPro>();
                    if (_yesTmp != null) _yesBaseColor = _yesTmp.color;
                }
                if (noLabelTf != null)
                {
                    _noTmp = noLabelTf.GetComponent<TextMeshPro>();
                    if (_noTmp != null) _noBaseColor = _noTmp.color;
                }
            }

            _clonedMenuGo = clone;
            return true;
        }

        private static void EnsureChildrenActive(Transform root)
        {
            if (root == null) return;
            for (int i = 0; i < root.childCount; i++)
            {
                var child = root.GetChild(i);
                if (child == null) continue;
                if (string.Equals(child.name, "EXITCLICK", StringComparison.OrdinalIgnoreCase)) continue;
                child.gameObject.SetActive(true);
                var mr = child.GetComponent<MeshRenderer>();
                if (mr != null) mr.enabled = true;
                var light = child.GetComponent<Light>();
                if (light != null) light.enabled = true;
                EnsureChildrenActive(child);
            }
        }

        public void OnUpdate()
        {
            if (!_isOpen) return;
            if (GridManager.Instance == null || _clonedMenuGo == null || !_clonedMenuGo.activeInHierarchy)
            {
                CloseInternal(invokeDecline: false);
                return;
            }

            // Ignore input on the exact frame the menu opened so the opening click never leaks into YES/NO
            if (Time.frameCount == _openedFrame)
                return;

            // Escape, Right-Click, or Controller Back cleanly declines (same as clicking NO)
            if (ExpansionInputService.IsUiCancelDown())
            {
                ConfirmDecline();
                return;
            }

            // Controller / keyboard Left-Right navigation between YES (1) and NO (2)
            Vector2Int nav = ExpansionInputService.GetNavigationPulse(includeKeyboardArrows: true);
            if (nav.x != 0 || nav.y != 0)
            {
                int nextBtn = _hoveredBtn == 1 ? 2 : 1;
                if (nav.x < 0) nextBtn = 1;
                else if (nav.x > 0) nextBtn = 2;
                if (nextBtn != _hoveredBtn)
                {
                    _hoveredBtn = nextBtn;
                    ApplyButtonHoverVisuals(_hoveredBtn);
                }
            }

            if (ExpansionInputService.IsUiConfirmOrKeyboardEnterDown())
            {
                int chosen = _hoveredBtn != 0 ? _hoveredBtn : 1;
                if (chosen == 1) ConfirmAccept();
                else ConfirmDecline();
                return;
            }

            // Raycast from UI OVERLAY CAM onto YES BUTTON / NO BUTTON BoxColliders
            int hitBtn = RaycastButtons();
            if (ExpansionInputService.DidMouseMoveThisFrame() || hitBtn != 0)
            {
                if (hitBtn != _hoveredBtn && (hitBtn != 0 || !ExpansionInputService.IsControllerActive()))
                {
                    _hoveredBtn = hitBtn;
                    ApplyButtonHoverVisuals(hitBtn);
                    NativeBlueprintUi.SetModalCursorIndex(hitBtn != 0 ? 5 : 1);
                }
            }

            if (hitBtn != 0 && Input.GetMouseButtonDown(0))
            {
                if (hitBtn == 1)
                    ConfirmAccept();
                else
                    ConfirmDecline();
            }
        }


        private int RaycastButtons()
        {
            if (_uiOverlayCam == null) return 0;

            Ray ray = _uiOverlayCam.ScreenPointToRay(Input.mousePosition);
            var hits = Physics.RaycastAll(ray, 30f, ~0, QueryTriggerInteraction.Collide);
            for (int i = 0; i < hits.Length; i++)
            {
                var t = hits[i].transform;
                if (t == null) continue;
                if (_yesBtnTf != null && (t == _yesBtnTf || t.IsChildOf(_yesBtnTf)))
                    return 1;
                if (_noBtnTf != null && (t == _noBtnTf || t.IsChildOf(_noBtnTf)))
                    return 2;
            }
            return 0;
        }

        private void ApplyButtonHoverVisuals(int hovered)
        {
            Color hoverCol = new Color(0.56f, 0.80f, 1.0f, 1f);
            if (_yesTmp != null)
                _yesTmp.color = hovered == 1 ? hoverCol : _yesBaseColor;
            if (_noTmp != null)
                _noTmp.color = hovered == 2 ? hoverCol : _noBaseColor;

            if (_yesBtnTf != null)
                _yesBtnTf.localScale = hovered == 1 ? _yesBaseScale * 1.06f : _yesBaseScale;
            if (_noBtnTf != null)
                _noBtnTf.localScale = hovered == 2 ? _noBaseScale * 1.06f : _noBaseScale;
        }

        private void ConfirmAccept()
        {
            var cb = _onAccept;
            ExpansionAudioService.PlayOneShot2D("Special Event A", 0.56f, 1.02f, MixerBus.Gameplay);
            ExpansionAudioService.PlayOneShot2D("Paper (MAP) Unroll 1", 0.48f, 1.08f, MixerBus.Gameplay);
            CloseInternal(invokeDecline: false);
            try { cb?.Invoke(); }
            catch (Exception ex) { ExpansionCore.Log.Error($"[NativeFoundFloorplanMenu] onAccept error: {ex}"); }
        }

        private void ConfirmDecline()
        {
            ExpansionAudioService.PlayOneShot2D("Paper (MAP) Unroll 1", 0.36f, 0.90f, MixerBus.Gameplay);
            CloseInternal(invokeDecline: true);
        }

        private void CloseInternal(bool invokeDecline)
        {
            var declineCb = invokeDecline ? _onDecline : null;
            _onAccept = null;
            _onDecline = null;

            bool wasOpen = _isOpen;
            _isOpen = false;
            _hoveredBtn = 0;
            ApplyButtonHoverVisuals(0);

            if (_clonedMenuGo != null && _clonedMenuGo.activeSelf)
                _clonedMenuGo.SetActive(false);

            if (wasOpen)
            {
                NativeBlueprintUi.ResetModalCursorIndex();
                NativeBlueprintUi.SetModalOwner(ModalOwnerKey, false);
            }

            if (declineCb != null)
            {
                try { declineCb(); }
                catch (Exception ex) { ExpansionCore.Log.Error($"[NativeFoundFloorplanMenu] onDecline error: {ex}"); }
            }
        }

        private static string ReplaceCaseInsensitive(string src, string oldVal, string newVal)
        {
            int idx = src.IndexOf(oldVal, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return src;
            return src.Substring(0, idx) + newVal + src.Substring(idx + oldVal.Length);
        }
    }
}
