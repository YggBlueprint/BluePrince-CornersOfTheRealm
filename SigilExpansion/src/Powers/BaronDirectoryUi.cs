using System;
using System.Collections.Generic;
using BluePrinceFramework.Interaction;
using BluePrinceRooms;
using Il2Cpp;
using Il2CppTMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.Powers
{
    public sealed class BaronCommissionEntry
    {
        public GameObject Engine;
        public string RoomName;
        public int GemCost;
        public Texture CardTexture;
        public bool IsDraftable;
        public bool IsUndiscovered;
        public bool IsEpilogue;
        public string EmptySlotLabel;
    }

    public sealed class BaronDirectoryPageSpec
    {
        public bool Visible;
        public int SlotCount;
        public readonly List<BaronCommissionEntry> Slots = new List<BaronCommissionEntry>(12);
    }

    /// <summary>
    /// Native-cloned Blue Prince Mount Holly Directory UI for The Baron's Commission (1x/day).
    ///
    /// Preserves the vanilla Room Directory's exact 12 sidebar panels, labels, and room slot layout,
    /// plus a 13th expansion section ("CORNERS OF THE REALM") directly beneath OUTER ROOMS:
    ///   PANEL 1..4  : ROOMS 001-012 .. ROOMS 037-046
    ///   PANEL 5..9  : BEDROOMS, HALLWAYS, GREEN ROOMS, SHOPS, RED ROOMS
    ///   PANEL 10..12: STUDIO ADDITIONS, FOUND FLOORPLANS, OUTER ROOMS
    ///   PANEL 13    : CORNERS OF THE REALM (expansion rooms + The Epilogue)
    ///   EXIT PANEL  : EXIT
    ///
    /// Eligible rooms render full-color and are hoverable/clickable; non-draftable rooms remain in
    /// their exact Room Directory slot greyed out (desaturated + dimmed) and cannot be selected.
    /// </summary>
    internal sealed class BaronDirectoryUi
    {
        public const int PanelCount = 13;
        public const int ExpansionPageIndex = 12;
        private const int ExitPanelIndex = PanelCount;
        private const string ExpansionPanelLabel = "CORNERS OF THE REALM";

        private const string ModalOwnerKey = "BaronCrestCommission.Directory";
        private const string PauseDirPath = "PAUSE/DIRECTORY";
        private const string PauseBgPath = "PAUSE/BLACK BACKGROUND";

        private static readonly Vector3 RigOrigin = new Vector3(30000f, -1000f, 0f);
        // Layer 28 = Document Light (unselected panels & cards), Layer 29 = Document Bright (selected/hovered panel & card),
        // Layer 10 = Mt Holly / COMMISSION header TMPs, Layer 0 = EMPTY SLOTS
        private const int DirLayerNormal = 28;
        private const int DirLayerBright = 29;
        private const int DirCameraMask = (1 << DirLayerNormal) | (1 << DirLayerBright) | (1 << 10) | (1 << 0);

        private static readonly Color TextDarkColor = new Color(0.06f, 0.09f, 0.14f, 1.0f);
        private static readonly Color GreyedCardColor = new Color(0.56f, 0.58f, 0.62f, 1.0f);
        private static readonly Color FallbackGreyedCardColor = new Color(0.32f, 0.34f, 0.38f, 1.0f);

        private GameObject _rigRoot;
        private Camera _dirCam;
        private GameObject _dirClone;
        private GameObject _bgClone;

        private readonly GameObject[] _panelGos = new GameObject[PanelCount];
        private readonly Collider[] _panelColliders = new Collider[PanelCount];
        private readonly TMP_Text[] _panelTexts = new TMP_Text[PanelCount];
        private readonly GameObject[] _panelArrows = new GameObject[PanelCount];

        private GameObject _exitPanelGo;
        private Collider _exitCollider;
        private GameObject _exitArrow;

        private readonly GameObject[] _slotGos = new GameObject[12];
        private readonly MeshRenderer[] _slotRenderers = new MeshRenderer[12];
        private readonly Material[] _slotMaterials = new Material[12];
        private readonly Collider[] _slotColliders = new Collider[12];
        private readonly Vector3[] _slotBaseScales = new Vector3[12];
        private readonly GameObject[] _emptySlotGos = new GameObject[12];
        private readonly TMP_Text[] _emptySlotTexts = new TMP_Text[12];

        private readonly BaronDirectoryPageSpec[] _pages = new BaronDirectoryPageSpec[PanelCount];
        private readonly Dictionary<IntPtr, Texture2D> _greyscaleCache = new Dictionary<IntPtr, Texture2D>(128);
        private int _selectedPageIndex;
        private int _hoveredPanelIndex = -1; // 0..PanelCount-1 = PANEL 1..13, ExitPanelIndex = EXIT PANEL
        private int _hoveredSlotIndex = -1;  // 0..11 = 12 SLOTS/1..12
        private bool _focusOnSidebar;

        private bool _isOpen;
        private int _openedFrame = -1;
        private Action<BaronCommissionEntry> _onSelect;
        private Action _onClose;

        public bool IsOpen => _isOpen;
        public int SelectedPageIndex => _selectedPageIndex;

        public void ResetForNewDay()
        {
            Close(invokeCallback: false);
            if (_rigRoot != null)
            {
                Object.Destroy(_rigRoot);
                _rigRoot = null;
            }
            foreach (var kv in _greyscaleCache)
            {
                if (kv.Value != null) Object.Destroy(kv.Value);
            }
            _greyscaleCache.Clear();

            _dirCam = null;
            _dirClone = null;
            _bgClone = null;
            for (int i = 0; i < PanelCount; i++)
            {
                _panelGos[i] = null;
                _panelColliders[i] = null;
                _panelTexts[i] = null;
                _panelArrows[i] = null;
                _pages[i] = null;
            }
            for (int i = 0; i < 12; i++)
            {
                _slotGos[i] = null;
                _slotRenderers[i] = null;
                _slotMaterials[i] = null;
                _slotColliders[i] = null;
                _emptySlotGos[i] = null;
                _emptySlotTexts[i] = null;
            }
            _exitPanelGo = null;
            _exitCollider = null;
            _exitArrow = null;
        }

        public bool Open(
            BaronDirectoryPageSpec[] pages,
            int initialPageIndex,
            Action<BaronCommissionEntry> onSelect,
            Action onClose)
        {
            if (pages == null || pages.Length < PanelCount) return false;
            if (!EnsureClonedRig()) return false;

            int firstVisible = -1;
            for (int i = 0; i < PanelCount; i++)
            {
                _pages[i] = pages[i];
                if (firstVisible < 0 && _pages[i] != null && _pages[i].Visible)
                    firstVisible = i;
            }
            if (firstVisible < 0) return false;

            int startPage = (initialPageIndex >= 0 && initialPageIndex < PanelCount && _pages[initialPageIndex] != null && _pages[initialPageIndex].Visible)
                ? initialPageIndex
                : firstVisible;

            _onSelect = onSelect;
            _onClose = onClose;
            _selectedPageIndex = startPage;
            _hoveredPanelIndex = -1;
            _hoveredSlotIndex = -1;
            _focusOnSidebar = false;
            _openedFrame = Time.frameCount;

            ConfigureSidebarPanels();
            ApplyPage(startPage);

            _rigRoot.SetActive(true);
            if (_dirClone != null) _dirClone.SetActive(true);
            if (_bgClone != null) _bgClone.SetActive(true);
            if (_dirCam != null) _dirCam.enabled = true;

            _isOpen = true;
            NativeBlueprintUi.SetModalOwner(ModalOwnerKey, true, blockTabMenu: true);
            NativeBlueprintUi.SetModalCursorIndex(5);
            return true;
        }

        public bool SelectPage(int pageIndex)
        {
            if (!_isOpen || pageIndex < 0 || pageIndex >= PanelCount) return false;
            if (_pages[pageIndex] == null || !_pages[pageIndex].Visible) return false;
            ApplyPage(pageIndex);
            return true;
        }

        public string GetPanelLabel(int panelIndex)
        {
            if (panelIndex < 0 || panelIndex >= PanelCount || _panelTexts[panelIndex] == null) return "";
            return _panelTexts[panelIndex].text ?? "";
        }

        public void Close(bool invokeCallback = true)
        {
            if (!_isOpen) return;
            _isOpen = false;
            _hoveredPanelIndex = -1;
            _hoveredSlotIndex = -1;
            _focusOnSidebar = false;

            if (_dirCam != null) _dirCam.enabled = false;
            if (_rigRoot != null) _rigRoot.SetActive(false);

            NativeBlueprintUi.SetModalOwner(ModalOwnerKey, false);

            var cb = _onClose;
            _onSelect = null;
            _onClose = null;
            if (invokeCallback)
            {
                try { cb?.Invoke(); }
                catch (Exception ex) { ExpansionCore.Log.Warning($"[BaronDirectoryUi] onClose error: {ex.Message}"); }
            }
        }

        /// <summary>
        /// Drives per-frame raycast hover, panel switching, card selection, and Esc/Right-Click close.
        /// Called every frame while open (returns immediately when closed).
        /// </summary>
        public void Tick()
        {
            if (!_isOpen) return;

            // Keep cursor cleanly unlocked & visible while browsing the Directory
            NativeBlueprintUi.SetCustomCursorLock(false);
            if (Cursor.lockState != CursorLockMode.None) Cursor.lockState = CursorLockMode.None;
            if (!Cursor.visible) Cursor.visible = true;

            // Ignore same-frame input from the click that opened the Directory
            if (Time.frameCount == _openedFrame) return;

            if (ExpansionInputService.IsUiCancelDown())
            {
                Close(invokeCallback: true);
                return;
            }

            if (_dirCam == null || !_dirCam.enabled) return;

            // Controller LB/RB (strictly L1/R1 shoulders — never D-pad Left/Right!) cycles visible category pages
            if (ExpansionInputService.IsShoulderNextDown() || ExpansionInputService.IsShoulderPrevDown())
            {
                int dirStep = ExpansionInputService.IsShoulderNextDown() ? 1 : -1;
                StepVisibleCategoryPage(dirStep, focusGridAfter: !_focusOnSidebar);
                return;
            }

            // Controller D-pad / Left Stick navigation:
            //   - In Room Grid: Left/Right/Up/Down steps spatially between eligible floorplans;
            //     pressing Left at the leftmost column moves focus onto the Category Sidebar.
            //   - On Category Sidebar: Up/Down switches category pages; Right (or Confirm) enters the Room Grid.
            Vector2Int nav = ExpansionInputService.GetNavigationPulse(includeKeyboardArrows: true);
            if (nav != Vector2Int.zero && _selectedPageIndex >= 0 && _selectedPageIndex < PanelCount && _pages[_selectedPageIndex] != null)
            {
                if (_focusOnSidebar)
                {
                    if (nav.y != 0)
                    {
                        StepSidebarFocus(nav.y < 0 ? 1 : -1);
                    }
                    else if (nav.x > 0)
                    {
                        EnterGridFromSidebar();
                    }
                }
                else
                {
                    int nextSlot = StepDirectorySlot(_selectedPageIndex, _hoveredSlotIndex, nav, allowWrap: false);
                    if (nextSlot >= 0)
                    {
                        SetHoveredSlotDirect(nextSlot);
                    }
                    else if (nav.x < 0)
                    {
                        EnterSidebarFromGrid();
                    }
                }
            }
            else if (!_focusOnSidebar && _hoveredSlotIndex < 0 && ExpansionInputService.IsControllerActive() &&
                     _selectedPageIndex >= 0 && _selectedPageIndex < PanelCount)
            {
                int firstSlot = FindFirstSelectableSlotOnPage(_selectedPageIndex);
                if (firstSlot >= 0)
                    SetHoveredSlotDirect(firstSlot);
                else
                    EnterSidebarFromGrid();
            }

            if (ExpansionInputService.IsUiConfirmOrKeyboardEnterDown())
            {
                if (_focusOnSidebar)
                {
                    if (_hoveredPanelIndex == ExitPanelIndex)
                    {
                        Close(invokeCallback: true);
                        return;
                    }
                    EnterGridFromSidebar();
                    return;
                }

                if (_hoveredSlotIndex >= 0 && _selectedPageIndex >= 0 && _selectedPageIndex < PanelCount && _pages[_selectedPageIndex] != null)
                {
                    var page = _pages[_selectedPageIndex];
                    if (_hoveredSlotIndex < page.Slots.Count)
                    {
                        var chosen = page.Slots[_hoveredSlotIndex];
                        if (chosen != null && !chosen.IsUndiscovered && chosen.IsDraftable && (chosen.Engine != null || chosen.IsEpilogue))
                        {
                            var selectCb = _onSelect;
                            Close(invokeCallback: true);
                            try { selectCb?.Invoke(chosen); }
                            catch (Exception ex) { ExpansionCore.Log.Error($"[BaronDirectoryUi] onSelect error: {ex}"); }
                            return;
                        }
                    }
                }
            }

            int newHoverPanel = -1;
            int newHoverSlot = -1;

            bool mouseMoved = ExpansionInputService.DidMouseMoveThisFrame();
            if (mouseMoved) _focusOnSidebar = false;
            bool useMouseHover = mouseMoved || !ExpansionInputService.IsControllerActive();
            if (useMouseHover)
            {
                Ray ray = _dirCam.ScreenPointToRay(Input.mousePosition);
                if (Physics.Raycast(ray, out RaycastHit hit, 100f, DirCameraMask, QueryTriggerInteraction.Collide))
                {
                    var hitCol = hit.collider;
                    if (hitCol != null)
                    {
                        if (_exitCollider != null && hitCol.Pointer == _exitCollider.Pointer)
                        {
                            newHoverPanel = ExitPanelIndex;
                        }
                        else
                        {
                            for (int i = 0; i < PanelCount; i++)
                            {
                                if (_pages[i] == null || !_pages[i].Visible) continue;
                                if (_panelColliders[i] != null && hitCol.Pointer == _panelColliders[i].Pointer)
                                {
                                    newHoverPanel = i;
                                    break;
                                }
                            }

                            if (newHoverPanel < 0 && _selectedPageIndex >= 0 && _selectedPageIndex < PanelCount && _pages[_selectedPageIndex] != null)
                            {
                                var curPage = _pages[_selectedPageIndex];
                                int slotCount = Math.Min(12, Math.Min(curPage.SlotCount, curPage.Slots.Count));
                                for (int s = 0; s < slotCount; s++)
                                {
                                    var entry = curPage.Slots[s];
                                    if (entry == null || entry.IsUndiscovered || !entry.IsDraftable) continue;
                                    if (_slotColliders[s] != null && hitCol.Pointer == _slotColliders[s].Pointer)
                                    {
                                        newHoverSlot = s;
                                        break;
                                    }
                                }
                            }
                        }
                    }
                }

                if (newHoverPanel != _hoveredPanelIndex)
                {
                    int prevPanel = _hoveredPanelIndex;
                    _hoveredPanelIndex = newHoverPanel;
                    RefreshPanelVisual(prevPanel);
                    RefreshPanelVisual(_hoveredPanelIndex);
                }

                if (newHoverSlot != _hoveredSlotIndex)
                {
                    SetHoveredSlotDirect(newHoverSlot);
                }
            }

            if (Input.GetMouseButtonDown(0))
            {
                if (_hoveredPanelIndex == ExitPanelIndex)
                {
                    Close(invokeCallback: true);
                    return;
                }

                if (_hoveredPanelIndex >= 0 && _hoveredPanelIndex < PanelCount &&
                    _pages[_hoveredPanelIndex] != null && _pages[_hoveredPanelIndex].Visible)
                {
                    if (_hoveredPanelIndex != _selectedPageIndex)
                    {
                        ApplyPage(_hoveredPanelIndex);
                    }
                    return;
                }

                if (_hoveredSlotIndex >= 0 && _selectedPageIndex >= 0 && _selectedPageIndex < PanelCount && _pages[_selectedPageIndex] != null)
                {
                    var page = _pages[_selectedPageIndex];
                    if (_hoveredSlotIndex < page.Slots.Count)
                    {
                        var chosen = page.Slots[_hoveredSlotIndex];
                        if (chosen != null && !chosen.IsUndiscovered && chosen.IsDraftable && (chosen.Engine != null || chosen.IsEpilogue))
                        {
                            var selectCb = _onSelect;
                            Close(invokeCallback: true);
                            try { selectCb?.Invoke(chosen); }
                            catch (Exception ex) { ExpansionCore.Log.Error($"[BaronDirectoryUi] onSelect error: {ex}"); }
                        }
                    }
                }
            }
        }

        private void SetHoveredSlotDirect(int slotIdx)
        {
            if (slotIdx == _hoveredSlotIndex) return;
            int prevSlot = _hoveredSlotIndex;
            _hoveredSlotIndex = slotIdx;
            RefreshSlotHoverVisual(prevSlot, hovered: false);
            RefreshSlotHoverVisual(_hoveredSlotIndex, hovered: true);
        }

        private int FindFirstSelectableSlotOnPage(int pageIdx)
        {
            if (pageIdx < 0 || pageIdx >= PanelCount || _pages[pageIdx] == null) return -1;
            var page = _pages[pageIdx];
            int count = Math.Min(12, Math.Min(page.SlotCount, page.Slots.Count));
            for (int s = 0; s < count; s++)
            {
                var e = page.Slots[s];
                if (e != null && !e.IsUndiscovered && e.IsDraftable && (e.Engine != null || e.IsEpilogue))
                    return s;
            }
            return -1;
        }

        private void StepSidebarFocus(int dirStep)
        {
            // Sidebar order: visible categories 0..PanelCount-1, followed by ExitPanelIndex at the bottom
            int totalSlots = PanelCount + 1; // index PanelCount == ExitPanelIndex
            int cur = (_hoveredPanelIndex >= 0 && _hoveredPanelIndex <= ExitPanelIndex)
                ? _hoveredPanelIndex
                : _selectedPageIndex;

            for (int k = 1; k <= totalSlots; k++)
            {
                int cand = ((cur + dirStep * k) % totalSlots + totalSlots) % totalSlots;
                if (cand == ExitPanelIndex)
                {
                    int prevPanel = _hoveredPanelIndex;
                    _focusOnSidebar = true;
                    SetHoveredSlotDirect(-1);
                    _hoveredPanelIndex = ExitPanelIndex;
                    RefreshPanelVisual(prevPanel);
                    RefreshPanelVisual(_selectedPageIndex);
                    RefreshPanelVisual(_hoveredPanelIndex);
                    World.NativeItemFoundShowcase.PlaySoftClickSound();
                    return;
                }

                if (_pages[cand] != null && _pages[cand].Visible)
                {
                    int prevPanel = _hoveredPanelIndex;
                    ApplyPage(cand);
                    _focusOnSidebar = true;
                    SetHoveredSlotDirect(-1);
                    _hoveredPanelIndex = cand;
                    RefreshPanelVisual(prevPanel);
                    RefreshPanelVisual(_hoveredPanelIndex);
                    return;
                }
            }
        }

        private void StepVisibleCategoryPage(int dirStep, bool focusGridAfter)
        {
            for (int k = 1; k <= PanelCount; k++)
            {
                int candPage = ((_selectedPageIndex + dirStep * k) % PanelCount + PanelCount) % PanelCount;
                if (_pages[candPage] != null && _pages[candPage].Visible)
                {
                    int prevPanel = _hoveredPanelIndex;
                    ApplyPage(candPage);
                    if (focusGridAfter)
                    {
                        _focusOnSidebar = false;
                        _hoveredPanelIndex = -1;
                        RefreshPanelVisual(prevPanel);
                        int firstSlot = FindFirstSelectableSlotOnPage(candPage);
                        SetHoveredSlotDirect(firstSlot);
                    }
                    else
                    {
                        _focusOnSidebar = true;
                        SetHoveredSlotDirect(-1);
                        _hoveredPanelIndex = candPage;
                        RefreshPanelVisual(prevPanel);
                        RefreshPanelVisual(_hoveredPanelIndex);
                    }
                    return;
                }
            }
        }

        private void EnterSidebarFromGrid()
        {
            _focusOnSidebar = true;
            SetHoveredSlotDirect(-1);
            int prevPanel = _hoveredPanelIndex;
            _hoveredPanelIndex = _selectedPageIndex;
            RefreshPanelVisual(prevPanel);
            RefreshPanelVisual(_hoveredPanelIndex);
            World.NativeItemFoundShowcase.PlaySoftClickSound();
        }

        private void EnterGridFromSidebar()
        {
            int firstSlot = FindFirstSelectableSlotOnPage(_selectedPageIndex);
            if (firstSlot < 0) return;
            _focusOnSidebar = false;
            int prevPanel = _hoveredPanelIndex;
            _hoveredPanelIndex = -1;
            RefreshPanelVisual(prevPanel);
            RefreshPanelVisual(_selectedPageIndex);
            SetHoveredSlotDirect(firstSlot);
            World.NativeItemFoundShowcase.PlaySoftClickSound();
        }

        private int StepDirectorySlot(int pageIdx, int curSlot, Vector2Int dir, bool allowWrap = true)
        {
            var page = _pages[pageIdx];
            int count = Math.Min(12, Math.Min(page.SlotCount, page.Slots.Count));
            if (count == 0) return -1;
            if (curSlot < 0 || curSlot >= count) return FindFirstSelectableSlotOnPage(pageIdx);

            // Use collider world positions for accurate 2D spatial stepping across whatever layout this page uses
            var curCol = _slotColliders[curSlot];
            if (curCol != null && _dirCam != null)
            {
                Vector3 curSp = _dirCam.WorldToScreenPoint(curCol.bounds.center);
                Vector2 desired = new Vector2(dir.x, dir.y).normalized;
                int best = -1;
                float bestScore = float.MaxValue;
                for (int s = 0; s < count; s++)
                {
                    if (s == curSlot) continue;
                    var e = page.Slots[s];
                    if (e == null || e.IsUndiscovered || !e.IsDraftable || (e.Engine == null && !e.IsEpilogue)) continue;
                    var sc = _slotColliders[s];
                    if (sc == null) continue;
                    Vector3 sp = _dirCam.WorldToScreenPoint(sc.bounds.center);
                    Vector2 delta = new Vector2(sp.x - curSp.x, sp.y - curSp.y);
                    float proj = Vector2.Dot(delta, desired);
                    if (proj <= 10f) continue;
                    float perp = Mathf.Abs(delta.x * desired.y - delta.y * desired.x);
                    float score = proj + perp * 2.2f;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        best = s;
                    }
                }
                if (best >= 0) return best;
            }

            if (!allowWrap) return -1;

            // Linear wrap fallback
            int step = (dir.x > 0 || dir.y < 0) ? 1 : -1;
            for (int off = 1; off < count; off++)
            {
                int cand = (curSlot + step * off + count) % count;
                var e = page.Slots[cand];
                if (e != null && !e.IsUndiscovered && e.IsDraftable && (e.Engine != null || e.IsEpilogue))
                    return cand;
            }
            return curSlot;
        }

        // ====================================================================
        // Lazy Native Cloning & Canonical Reset of /UI OVERLAY CAM/PAUSE/DIRECTORY
        // ====================================================================
        private bool EnsureClonedRig()
        {
            if (_rigRoot != null && _dirCam != null && _dirClone != null)
                return true;

            try
            {
                var uiOverlayCamGo = GameBridge.FindSceneObject("UI OVERLAY CAM");
                if (uiOverlayCamGo == null)
                {
                    ExpansionCore.Log.Warning("[BaronDirectoryUi] Could not find /UI OVERLAY CAM.");
                    return false;
                }

                Transform srcDirT = uiOverlayCamGo.transform.Find(PauseDirPath);
                if (srcDirT == null)
                {
                    ExpansionCore.Log.Warning("[BaronDirectoryUi] Could not find /UI OVERLAY CAM/PAUSE/DIRECTORY.");
                    return false;
                }
                Transform srcBgT = uiOverlayCamGo.transform.Find(PauseBgPath);

                _rigRoot = new GameObject("CotR_BaronDirectoryRig");
                _rigRoot.transform.position = RigOrigin;
                _rigRoot.transform.rotation = Quaternion.identity;
                _rigRoot.transform.localScale = Vector3.one;

                // Isolated Camera matching UI OVERLAY CAM exactly, at depth=8.0 (strictly above DRAFT CAM & Layer 13!)
                var camGo = new GameObject("CotR_BaronDirectoryCam");
                camGo.transform.SetParent(_rigRoot.transform, false);
                camGo.transform.localPosition = Vector3.zero;
                camGo.transform.localRotation = Quaternion.identity;
                _dirCam = camGo.AddComponent<Camera>();
                _dirCam.fieldOfView = 60f;
                _dirCam.orthographic = false;
                _dirCam.nearClipPlane = 0.1f;
                _dirCam.farClipPlane = 100f;
                _dirCam.clearFlags = CameraClearFlags.Depth;
                _dirCam.depth = 8.0f;
                _dirCam.cullingMask = DirCameraMask;
                _dirCam.enabled = false;

                // Clone vanilla PAUSE/BLACK BACKGROUND scrim directly into our isolated rig (keeping its Graphic & Canvas active!)
                bool hasNativeBgGraphic = false;
                if (srcBgT != null)
                {
                    _bgClone = Object.Instantiate(srcBgT.gameObject, _rigRoot.transform, false);
                    _bgClone.name = "BLACK BACKGROUND";
                    StripVanillaScripts(_bgClone, preserveUiGraphics: true);
                    _bgClone.transform.localPosition = srcBgT.localPosition;
                    _bgClone.transform.localRotation = srcBgT.localRotation;
                    _bgClone.transform.localScale = srcBgT.localScale;
                    var bgCanvas = _bgClone.GetComponent<Canvas>();
                    if (bgCanvas != null) bgCanvas.worldCamera = _dirCam;
                    var bgCg = _bgClone.GetComponent<CanvasGroup>();
                    if (bgCg != null) bgCg.alpha = 1f;
                    var bgImg = _bgClone.GetComponentInChildren<UnityEngine.UI.Graphic>(true);
                    if (bgImg != null)
                    {
                        bgImg.enabled = true;
                        Color c = bgImg.color;
                        if (c.a < 0.70f) bgImg.color = new Color(c.r, c.g, c.b, 0.86f);
                        hasNativeBgGraphic = true;
                    }
                    _bgClone.SetActive(true);
                }

                if (!hasNativeBgGraphic)
                {
                    var scrim = GameObject.CreatePrimitive(PrimitiveType.Quad);
                    scrim.name = "CotR_BaronDirScrim";
                    scrim.layer = DirLayerNormal;
                    scrim.transform.SetParent(_rigRoot.transform, false);
                    scrim.transform.localPosition = new Vector3(0f, 0f, 18.18f);
                    scrim.transform.localRotation = Quaternion.identity;
                    scrim.transform.localScale = new Vector3(48f, 28f, 1f);
                    var col = scrim.GetComponent<Collider>();
                    if (col != null) Object.Destroy(col);
                    var mr = scrim.GetComponent<MeshRenderer>();
                    if (mr != null)
                    {
                        var shader = Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default");
                        if (shader != null)
                        {
                            var mat = new Material(shader) { hideFlags = HideFlags.DontUnloadUnusedAsset };
                            mat.color = new Color(0.01f, 0.02f, 0.04f, 0.84f);
                            mr.sharedMaterial = mat;
                        }
                    }
                    _bgClone = scrim;
                }

                // Clone vanilla PAUSE/DIRECTORY directly into our isolated rig
                _dirClone = Object.Instantiate(srcDirT.gameObject, _rigRoot.transform, false);
                _dirClone.name = "DIRECTORY";
                _dirClone.transform.localPosition = Vector3.zero;
                _dirClone.transform.localRotation = Quaternion.identity;
                _dirClone.transform.localScale = Vector3.one;
                StripVanillaScripts(_dirClone, preserveUiGraphics: false);

                var escT = _dirClone.transform.Find("Escape listener");
                if (escT != null) escT.gameObject.SetActive(false);

                // Preserve EXACT vanilla two-layer lighting architecture:
                //   Document Light  -> Layer 28 (unselected panels, board, and floorplan cards)
                //   Document Bright -> Layer 29 (selected/hovered panel & hovered card)
                var light1 = _dirClone.transform.Find("Document Light")?.GetComponent<Light>();
                if (light1 != null)
                {
                    light1.enabled = true;
                    light1.cullingMask = 1 << DirLayerNormal;
                }
                var light2 = _dirClone.transform.Find("Document Bright")?.GetComponent<Light>();
                if (light2 != null)
                {
                    light2.enabled = true;
                    light2.cullingMask = 1 << DirLayerBright;
                }

                // Wire left-sidebar board & panels — DO NOT overwrite PANEL 1..12 labels!
                // They keep their exact vanilla Room Directory text (ROOMS 001-012 .. OUTER ROOMS).
                var dirBoardT = _dirClone.transform.Find("directory");
                if (dirBoardT != null)
                {
                    dirBoardT.gameObject.SetActive(true);
                    var clickBlocker = dirBoardT.Find("CLICK BLOCKER");
                    if (clickBlocker != null) clickBlocker.gameObject.SetActive(false);

                    // Keep authentic vanilla Mount Holly header ("MOUNT HOLLY" / "COMMISSION")
                    for (int c = 0; c < dirBoardT.childCount; c++)
                    {
                        var ch = dirBoardT.GetChild(c);
                        if (ch == null) continue;
                        var tmp = ch.GetComponent<TMP_Text>();
                        if (tmp == null) continue;
                        if (string.Equals(ch.name, "Mt Holly", StringComparison.OrdinalIgnoreCase))
                            tmp.text = "MOUNT HOLLY";
                        else if (string.Equals(ch.name, "DIRECTORY", StringComparison.OrdinalIgnoreCase))
                            tmp.text = "COMMISSION";
                    }

                    var panelsT = dirBoardT.Find("Panels");
                    if (panelsT != null)
                    {
                        panelsT.gameObject.SetActive(true);
                        for (int i = 0; i < 12; i++)
                        {
                            var pT = panelsT.Find($"PANEL {i + 1}");
                            if (pT == null) continue;
                            _panelGos[i] = pT.gameObject;
                            _panelGos[i].layer = DirLayerNormal;
                            _panelColliders[i] = EnsureRaycastableCollider(pT.gameObject);
                            _panelTexts[i] = pT.Find("TEXT")?.GetComponent<TMP_Text>();
                            if (_panelTexts[i] != null)
                                _panelTexts[i].color = TextDarkColor;
                            _panelArrows[i] = pT.Find("arrow")?.gameObject;
                            var defSel = pT.Find("Default_selector");
                            if (defSel != null) defSel.gameObject.SetActive(false);
                        }

                        var exitT = panelsT.Find("EXIT PANEL");
                        if (exitT != null)
                        {
                            _exitPanelGo = exitT.gameObject;
                            _exitPanelGo.layer = DirLayerNormal;
                            _exitPanelGo.SetActive(true);
                            _exitCollider = EnsureRaycastableCollider(_exitPanelGo);
                            _exitArrow = exitT.Find("arrow (1)")?.gameObject ?? exitT.Find("arrow")?.gameObject;
                            var exitDefSel = exitT.Find("Default_selector");
                            if (exitDefSel != null) exitDefSel.gameObject.SetActive(false);
                            var exitTmp = exitT.Find("TEXT")?.GetComponent<TMP_Text>();
                            if (exitTmp != null)
                                exitTmp.color = TextDarkColor;
                            if (_exitArrow != null) _exitArrow.SetActive(true);
                        }

                        // Synthesize PANEL 13 ("CORNERS OF THE REALM") directly from PANEL 12 and
                        // gently redistribute the 14 sidebar strips (PANEL 1..13 + EXIT PANEL) across
                        // the exact vanilla vertical span so all tabs sit cleanly inside the board.
                        var templatePanelGo = _panelGos[11] ?? _panelGos[0];
                        if (templatePanelGo != null)
                        {
                            var p13Go = Object.Instantiate(templatePanelGo, panelsT, false);
                            p13Go.name = "PANEL 13";
                            p13Go.layer = DirLayerNormal;
                            p13Go.SetActive(true);
                            StripVanillaScripts(p13Go, preserveUiGraphics: false);

                            _panelGos[ExpansionPageIndex] = p13Go;
                            _panelColliders[ExpansionPageIndex] = EnsureRaycastableCollider(p13Go);
                            var p13Tmp = p13Go.transform.Find("TEXT")?.GetComponent<TMP_Text>();
                            if (p13Tmp != null)
                            {
                                p13Tmp.text = ExpansionPanelLabel;
                                p13Tmp.color = TextDarkColor;
                                p13Tmp.enableWordWrapping = false;
                                float baseFont = p13Tmp.fontSize > 0.1f ? p13Tmp.fontSize : 4.2f;
                                p13Tmp.fontSize = baseFont * 0.86f;
                                p13Tmp.characterSpacing = -1.5f;
                                p13Tmp.ForceMeshUpdate(true, true);
                            }
                            _panelTexts[ExpansionPageIndex] = p13Tmp;
                            _panelArrows[ExpansionPageIndex] = p13Go.transform.Find("arrow")?.gameObject;
                            var p13DefSel = p13Go.transform.Find("Default_selector");
                            if (p13DefSel != null) p13DefSel.gameObject.SetActive(false);

                            // Redistribute PANEL 1..13 + EXIT PANEL uniformly across the exact vanilla X span
                            // (in `directory` local space, +X runs vertically downward on screen).
                            if (_panelGos[0] != null && _exitPanelGo != null)
                            {
                                float topX = _panelGos[0].transform.localPosition.x;
                                float botX = _exitPanelGo.transform.localPosition.x;
                                const int totalStrips = PanelCount + 1; // 13 tabs + EXIT PANEL
                                float stepX = (botX - topX) / (totalStrips - 1);
                                const float stripHeightScale = 0.925f;

                                for (int i = 0; i < PanelCount; i++)
                                {
                                    var pg = _panelGos[i];
                                    if (pg == null) continue;
                                    var lp = pg.transform.localPosition;
                                    pg.transform.localPosition = new Vector3(topX + stepX * i, lp.y, lp.z);
                                    var ls = pg.transform.localScale;
                                    pg.transform.localScale = new Vector3(ls.x, ls.y, ls.z * stripHeightScale);
                                }
                                var exLp = _exitPanelGo.transform.localPosition;
                                _exitPanelGo.transform.localPosition = new Vector3(botX, exLp.y, exLp.z);
                                var exLs = _exitPanelGo.transform.localScale;
                                _exitPanelGo.transform.localScale = new Vector3(exLs.x, exLs.y, exLs.z * stripHeightScale);
                            }
                        }
                    }
                }

                // Wire 4x3 room grid (12 SLOTS + EMPTY SLOTS)
                var slotsRoot = _dirClone.transform.Find("Slots");
                if (slotsRoot != null)
                {
                    slotsRoot.gameObject.SetActive(true);
                    var filledRoot = slotsRoot.Find("12 SLOTS");
                    var emptyRoot = slotsRoot.Find("EMPTY SLOTS");
                    if (filledRoot != null) filledRoot.gameObject.SetActive(true);
                    if (emptyRoot != null) emptyRoot.gameObject.SetActive(true);

                    for (int i = 0; i < 12; i++)
                    {
                        string num = (i + 1).ToString();
                        var sT = filledRoot != null ? filledRoot.Find(num) : null;
                        if (sT != null)
                        {
                            _slotGos[i] = sT.gameObject;
                            _slotBaseScales[i] = sT.localScale;
                            _slotRenderers[i] = sT.GetComponent<MeshRenderer>();
                            _slotMaterials[i] = ClonePrivateMaterial(sT.gameObject, $"CotR_BaronDirSlotMat_{i}");
                            if (_slotMaterials[i] != null) SetSlotMaterialTint(_slotMaterials[i], Color.white);
                            if (_slotRenderers[i] != null) _slotRenderers[i].enabled = true;
                            _slotColliders[i] = EnsureRaycastableCollider(sT.gameObject);
                            sT.gameObject.SetActive(false);
                        }

                        var eT = emptyRoot != null ? emptyRoot.Find(num) : null;
                        if (eT != null)
                        {
                            _emptySlotGos[i] = eT.gameObject;
                            _emptySlotTexts[i] = eT.Find("TEXT")?.GetComponent<TMP_Text>();
                            eT.gameObject.SetActive(false);
                        }
                    }
                }

                _dirClone.SetActive(false);
                _rigRoot.SetActive(false);
                ExpansionCore.DebugInfo("[BaronDirectoryUi] Cloned native Mount Holly Directory rig cleanly at X=30000 (vanilla labels preserved).");
                return true;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[BaronDirectoryUi] EnsureClonedRig error: {ex}");
                ResetForNewDay();
                return false;
            }
        }

        private static void StripVanillaScripts(GameObject root, bool preserveUiGraphics = false)
        {
            if (root == null) return;

            var fsms = root.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++)
            {
                if (fsms[i] != null)
                {
                    fsms[i].enabled = false;
                    Object.Destroy(fsms[i]);
                }
            }

            var proxies = root.GetComponentsInChildren<PlayMakerArrayListProxy>(true);
            for (int i = 0; i < proxies.Length; i++)
            {
                if (proxies[i] != null) Object.Destroy(proxies[i]);
            }

            var hashes = root.GetComponentsInChildren<PlayMakerHashTableProxy>(true);
            for (int i = 0; i < hashes.Length; i++)
            {
                if (hashes[i] != null) Object.Destroy(hashes[i]);
            }

            var mbs = root.GetComponentsInChildren<MonoBehaviour>(true);
            for (int i = 0; i < mbs.Length; i++)
            {
                var mb = mbs[i];
                if (mb == null) continue;
                if (mb.TryCast<TMP_Text>() != null || mb.TryCast<TMP_SubMesh>() != null) continue;
                if (preserveUiGraphics && mb.TryCast<UnityEngine.UI.Graphic>() != null) continue;
                mb.enabled = false;
            }
        }

        private static Collider EnsureRaycastableCollider(GameObject go)
        {
            if (go == null) return null;
            var bc = go.GetComponent<BoxCollider>();
            if (bc != null)
            {
                bc.enabled = true;
                Vector3 sz = bc.size;
                if (Mathf.Abs(sz.x) < 0.05f) sz.x = 0.25f;
                if (Mathf.Abs(sz.y) < 0.05f) sz.y = 0.25f;
                if (Mathf.Abs(sz.z) < 0.05f) sz.z = 0.25f;
                bc.size = sz;
                return bc;
            }
            return go.GetComponent<Collider>();
        }

        private static Material ClonePrivateMaterial(GameObject go, string matName)
        {
            if (go == null) return null;
            var mr = go.GetComponent<MeshRenderer>();
            if (mr == null || mr.sharedMaterial == null) return null;
            var cloned = new Material(mr.sharedMaterial)
            {
                name = matName,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            mr.sharedMaterial = cloned;
            return cloned;
        }

        private static void SetSlotMaterialTint(Material mat, Color color)
        {
            if (mat == null) return;
            // Sprites/Diffuse multiplies _Color * _RendererColor; keep _RendererColor white so tinting is exact!
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
            if (mat.HasProperty("_RendererColor")) mat.SetColor("_RendererColor", Color.white);
        }

        /// <summary>
        /// Lazily generates and caches a desaturated monochrome version of a floorplan card texture
        /// so non-draftable rooms appear unmistakably greyed out (never color-tinted mud) with zero per-frame allocs.
        /// </summary>
        private Texture GetOrCreateGreyscaleTexture(Texture src)
        {
            if (src == null) return null;
            IntPtr key = src.Pointer;
            if (_greyscaleCache.TryGetValue(key, out var cached) && cached != null)
                return cached;

            RenderTexture prevRt = RenderTexture.active;
            RenderTexture rt = null;
            try
            {
                int w = Math.Min(256, Math.Max(64, src.width));
                int h = Math.Min(256, Math.Max(64, src.height));
                rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                Graphics.Blit(src, rt);
                RenderTexture.active = rt;

                var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
                {
                    name = $"CotR_Grey_{src.name}",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                tex.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);

                var pixels = tex.GetPixels32();
                int len = pixels.Length;
                for (int i = 0; i < len; i++)
                {
                    Color32 c = pixels[i];
                    // Rec. 709 luminance with slight contrast softening so greyed-out blueprint cards read clearly as disabled
                    int lum = (c.r * 54 + c.g * 183 + c.b * 19) >> 8;
                    int muted = (lum * 175 + 24 * 255) / 255;
                    if (muted > 220) muted = 220;
                    byte g = (byte)muted;
                    pixels[i] = new Color32(g, g, g, c.a);
                }
                tex.SetPixels32(pixels);
                tex.Apply(false, true);

                _greyscaleCache[key] = tex;
                return tex;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[BaronDirectoryUi] Greyscale bake fallback for '{src.name}': {ex.Message}");
                return null;
            }
            finally
            {
                RenderTexture.active = prevRt;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
            }
        }

        private void ConfigureSidebarPanels()
        {
            for (int i = 0; i < PanelCount; i++)
            {
                bool active = _pages[i] != null && _pages[i].Visible;
                if (_panelGos[i] != null)
                    _panelGos[i].SetActive(active);

                if (active)
                    RefreshPanelVisual(i);
            }
            RefreshPanelVisual(ExitPanelIndex); // EXIT PANEL
        }

        private void ApplyPage(int pageIndex)
        {
            if (pageIndex < 0 || pageIndex >= PanelCount || _pages[pageIndex] == null || !_pages[pageIndex].Visible)
                return;

            int prevPage = _selectedPageIndex;
            _selectedPageIndex = pageIndex;
            RefreshPanelVisual(prevPage);
            RefreshPanelVisual(_selectedPageIndex);

            if (_hoveredSlotIndex >= 0)
            {
                RefreshSlotHoverVisual(_hoveredSlotIndex, hovered: false);
                _hoveredSlotIndex = -1;
            }

            var page = _pages[_selectedPageIndex];
            int slotCount = Math.Min(12, page.SlotCount);

            for (int s = 0; s < 12; s++)
            {
                if (s >= slotCount)
                {
                    if (_slotGos[s] != null) _slotGos[s].SetActive(false);
                    if (_emptySlotGos[s] != null) _emptySlotGos[s].SetActive(false);
                    continue;
                }

                var entry = s < page.Slots.Count ? page.Slots[s] : null;
                bool showEmpty = entry == null || entry.IsUndiscovered || entry.CardTexture == null;

                if (showEmpty)
                {
                    if (_slotGos[s] != null) _slotGos[s].SetActive(false);
                    if (_emptySlotGos[s] != null)
                    {
                        _emptySlotGos[s].SetActive(true);
                        if (_emptySlotTexts[s] != null)
                            _emptySlotTexts[s].text = entry?.EmptySlotLabel ?? "";
                    }
                    continue;
                }

                if (_emptySlotGos[s] != null)
                    _emptySlotGos[s].SetActive(false);

                if (_slotGos[s] != null)
                {
                    _slotGos[s].SetActive(true);
                    _slotGos[s].layer = DirLayerNormal;
                    _slotGos[s].transform.localScale = _slotBaseScales[s];

                    if (_slotMaterials[s] != null)
                    {
                        if (entry.IsDraftable)
                        {
                            _slotMaterials[s].mainTexture = entry.CardTexture;
                            SetSlotMaterialTint(_slotMaterials[s], Color.white);
                        }
                        else
                        {
                            Texture greyTex = GetOrCreateGreyscaleTexture(entry.CardTexture);
                            if (greyTex != null)
                            {
                                _slotMaterials[s].mainTexture = greyTex;
                                SetSlotMaterialTint(_slotMaterials[s], GreyedCardColor);
                            }
                            else
                            {
                                _slotMaterials[s].mainTexture = entry.CardTexture;
                                SetSlotMaterialTint(_slotMaterials[s], FallbackGreyedCardColor);
                            }
                        }
                    }

                    if (_slotRenderers[s] != null)
                        _slotRenderers[s].enabled = true;
                    if (_slotColliders[s] != null)
                        _slotColliders[s].enabled = entry.IsDraftable;
                }
            }
        }

        private void RefreshPanelVisual(int panelIdx)
        {
            if (panelIdx < 0) return;

            if (panelIdx == ExitPanelIndex)
            {
                bool hovered = _hoveredPanelIndex == ExitPanelIndex;
                if (_exitPanelGo != null)
                    _exitPanelGo.layer = hovered ? DirLayerBright : DirLayerNormal;
                if (_exitArrow != null)
                    _exitArrow.SetActive(true);
                return;
            }

            if (panelIdx >= PanelCount || _pages[panelIdx] == null || !_pages[panelIdx].Visible) return;

            bool exitFocused = _focusOnSidebar && _hoveredPanelIndex == ExitPanelIndex;
            bool isSelected = !exitFocused && panelIdx == _selectedPageIndex;
            bool isHovered = panelIdx == _hoveredPanelIndex;

            if (_panelGos[panelIdx] != null)
                _panelGos[panelIdx].layer = (isSelected || isHovered) ? DirLayerBright : DirLayerNormal;
            if (_panelArrows[panelIdx] != null)
                _panelArrows[panelIdx].SetActive(isSelected);
        }

        private void RefreshSlotHoverVisual(int slotIdx, bool hovered)
        {
            if (slotIdx < 0 || slotIdx >= 12 || _slotGos[slotIdx] == null) return;
            _slotGos[slotIdx].layer = hovered ? DirLayerBright : DirLayerNormal;
            _slotGos[slotIdx].transform.localScale = hovered
                ? _slotBaseScales[slotIdx] * 1.035f
                : _slotBaseScales[slotIdx];
        }
    }
}
