using System;
using Il2Cpp;
using Il2CppBluePrince.Inputs;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace BluePrinceFramework.UI
{
    /// <summary>
    /// Lightweight bridge for registering custom Blueprint Menu elements onto Blue Prince's native
    /// <c>/UI OVERLAY CAM/MENU/Blue Print </c> <see cref="ControllerSelector"/> so gamepad D-pad/stick
    /// positional navigation can seamlessly reach expansion icons alongside vanilla Blueprint icons.
    /// Avoids IL2CPP delegate marshaling by polling <see cref="IsSelected"/> against <see cref="ControllerSelector.CurrentSelection"/>.
    /// </summary>
    public static class BlueprintSelectorBridge
    {
        private static IntPtr _cachedGridPtr = IntPtr.Zero;
        private static ControllerSelector _cachedBpSelector;
        private static float _nextLookupRetryAt;
        private static ControllerSelector _cachedDraftSelector;
        private static ControllerSelector _cachedDraftAbilitiesSelector;
        private static float _nextDraftLookupRetryAt;

        public static void Reset()
        {
            _cachedGridPtr = IntPtr.Zero;
            _cachedBpSelector = null;
            _nextLookupRetryAt = 0f;
            _cachedDraftSelector = null;
            _cachedDraftAbilitiesSelector = null;
            _nextDraftLookupRetryAt = 0f;
        }

        private static void EnsureFreshGrid()
        {
            var gm = GridManager.Instance;
            IntPtr ptr = gm != null ? gm.Pointer : IntPtr.Zero;
            if (ptr != _cachedGridPtr)
            {
                _cachedGridPtr = ptr;
                _cachedBpSelector = null;
                _nextLookupRetryAt = 0f;
                _cachedDraftSelector = null;
                _cachedDraftAbilitiesSelector = null;
                _nextDraftLookupRetryAt = 0f;
            }
        }

        public static ControllerSelector GetBlueprintSelector()
        {
            EnsureFreshGrid();

            if (_cachedBpSelector != null)
                return _cachedBpSelector;

            if (Time.unscaledTime < _nextLookupRetryAt)
                return null;
            _nextLookupRetryAt = Time.unscaledTime + 1.5f;

            try
            {
                var bpGo = GameObject.Find("/UI OVERLAY CAM/MENU/Blue Print ");
                if (bpGo != null)
                    _cachedBpSelector = bpGo.GetComponent<ControllerSelector>();
            }
            catch { /* non-fatal */ }

            return _cachedBpSelector;
        }

        /// <summary>
        /// Resolves vanilla <c>/__SYSTEM/THE DRAFT/anchor/DRAFT UI/Draft Controller Selector</c>
        /// (cached per scene with 1.5s negative-cache backoff).
        /// </summary>
        public static ControllerSelector GetDraftControllerSelector()
        {
            EnsureFreshGrid();
            if (_cachedDraftSelector != null)
                return _cachedDraftSelector;

            if (Time.unscaledTime < _nextDraftLookupRetryAt)
                return null;
            _nextDraftLookupRetryAt = Time.unscaledTime + 1.5f;

            try
            {
                var go = GameObject.Find("/__SYSTEM/THE DRAFT/anchor/DRAFT UI/Draft Controller Selector");
                if (go != null)
                {
                    _cachedDraftSelector = go.GetComponent<ControllerSelector>();
                    var ab = go.transform.Find("Draft abilities Selector");
                    if (ab != null)
                        _cachedDraftAbilitiesSelector = ab.GetComponent<ControllerSelector>();
                }
            }
            catch { /* non-fatal */ }

            return _cachedDraftSelector;
        }

        /// <summary>
        /// Resolves vanilla <c>Draft abilities Selector</c> under <c>Draft Controller Selector</c>.
        /// </summary>
        public static ControllerSelector GetDraftAbilitiesSelector()
        {
            if (_cachedDraftAbilitiesSelector == null)
                GetDraftControllerSelector();
            return _cachedDraftAbilitiesSelector;
        }

        /// <summary>
        /// Ensures <paramref name="targetGo"/> has a <see cref="BoxCollider"/> and <see cref="ControllerSelectable"/>
        /// and registers it into the vanilla Blueprint <see cref="ControllerSelector"/>.
        /// </summary>
        public static ControllerSelectable EnsureRegistered(GameObject targetGo, Vector3 fallbackColliderSize)
        {
            if (targetGo == null) return null;
            var bpSel = GetBlueprintSelector();
            if (bpSel == null) return null;
            return EnsureRegisteredOnSelector(bpSel, targetGo, fallbackColliderSize);
        }

        /// <summary>
        /// Generic helper: ensures <paramref name="targetGo"/> has a <see cref="BoxCollider"/> and
        /// <see cref="ControllerSelectable"/> and registers it into any vanilla <see cref="ControllerSelector"/>
        /// (e.g., Shop Menus, Workshop Table, Room Info Window, or Blueprint Menu).
        /// </summary>
        public static ControllerSelectable EnsureRegisteredOnSelector(
            ControllerSelector selector,
            GameObject targetGo,
            Vector3 fallbackColliderSize)
        {
            if (selector == null || targetGo == null) return null;

            try
            {
                var box = targetGo.GetComponent<BoxCollider>();
                if (box == null)
                {
                    box = targetGo.AddComponent(Il2CppType.Of<BoxCollider>()).Cast<BoxCollider>();
                    box.size = fallbackColliderSize;
                    box.center = Vector3.zero;
                    box.isTrigger = true;
                }

                var sel = targetGo.GetComponent<ControllerSelectable>();
                if (sel == null)
                    sel = targetGo.AddComponent(Il2CppType.Of<ControllerSelectable>()).Cast<ControllerSelectable>();

                sel.TargetFSM = null;
                sel.FSMEvent_Select = "";
                sel.FSMEvent_Deselect = "";
                sel.FSMEvent_Use = "";
                sel.CanSelect = true;
                sel.CanNavigate = true;
                sel.AutoRegisterIntoParent = false;
                sel.TargetSelector = selector;

                if (!selector.Contains(sel))
                    selector.RegisterSelectable(sel);

                return sel;
            }
            catch (Exception ex)
            {
                FrameworkCore.LogWarning($"[BlueprintSelectorBridge] EnsureRegisteredOnSelector('{targetGo.name}') failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Updates whether a registered <see cref="ControllerSelectable"/> can be navigated to / selected.
        /// </summary>
        public static void SetSelectableEnabled(ControllerSelectable selectable, bool enabled)
        {
            if (selectable == null) return;
            try
            {
                if (selectable.CanSelect != enabled) selectable.CanSelect = enabled;
                if (selectable.CanNavigate != enabled) selectable.CanNavigate = enabled;
            }
            catch { /* non-fatal */ }
        }

        /// <summary>
        /// Positions a world-space proxy <see cref="ControllerSelectable"/> so its center and <see cref="BoxCollider"/>
        /// bounds match <paramref name="screenRectPx"/> at <paramref name="depth"/> from <paramref name="cam"/>,
        /// then refreshes <see cref="ControllerSelectable.SetupCenter"/> so vanilla positional navigation matches the visual icon.
        /// </summary>
        public static void SetProxyWorldRect(
            ControllerSelectable selectable,
            Camera cam,
            Rect screenRectPx,
            float depth)
        {
            if (selectable == null || cam == null) return;
            try
            {
                var tf = selectable.transform;
                Vector3 centerWorld = cam.ScreenToWorldPoint(new Vector3(screenRectPx.center.x, screenRectPx.center.y, depth));
                Vector3 minWorld = cam.ScreenToWorldPoint(new Vector3(screenRectPx.xMin, screenRectPx.yMin, depth));
                Vector3 maxWorld = cam.ScreenToWorldPoint(new Vector3(screenRectPx.xMax, screenRectPx.yMax, depth));

                tf.position = centerWorld;

                var box = selectable.GetComponent<BoxCollider>();
                if (box != null)
                {
                    Vector3 lossy = tf.lossyScale;
                    float sx = Mathf.Max(0.001f, Mathf.Abs(lossy.x));
                    float sy = Mathf.Max(0.001f, Mathf.Abs(lossy.y));
                    float sz = Mathf.Max(0.001f, Mathf.Abs(lossy.z));
                    float worldW = Mathf.Max(0.05f, Mathf.Abs(maxWorld.x - minWorld.x));
                    float worldH = Mathf.Max(0.05f, Mathf.Abs(maxWorld.y - minWorld.y));
                    box.center = Vector3.zero;
                    box.size = new Vector3(worldW / sx, worldH / sy, 0.25f / sz);
                }

                selectable.SetupCenter();
            }
            catch { /* non-fatal */ }
        }

        /// <summary>
        /// Configures vanilla <see cref="ControllerSelectable.ExplicitNavigation"/> so D-pad/stick directions
        /// follow exact visual ordering instead of letting positional heuristics skip icons.
        /// </summary>
        public static void SetExplicitNavigation(
            ControllerSelectable selectable,
            ControllerSelectable up,
            ControllerSelectable down,
            ControllerSelectable left,
            ControllerSelectable right,
            bool useExplicit = true)
        {
            if (selectable == null) return;
            try
            {
                var nav = selectable.ExplicitNavigation;
                if (nav == null)
                {
                    nav = new SelectableExplicitNavigation();
                    selectable.ExplicitNavigation = nav;
                }
                nav.UseExplicit = useExplicit;
                nav.Up = up;
                nav.Down = down;
                nav.Left = left;
                nav.Right = right;
            }
            catch { /* non-fatal */ }
        }

        /// <summary>
        /// Returns true when the Blueprint <see cref="ControllerSelector"/> is currently active and
        /// its focused selection is <paramref name="selectable"/>.
        /// </summary>
        public static bool IsSelected(ControllerSelectable selectable)
        {
            if (selectable == null) return false;
            var bpSel = GetBlueprintSelector();
            return IsSelectedOn(bpSel, selectable);
        }

        /// <summary>
        /// Returns true when <paramref name="selector"/> is actively driven by controller or keyboard navigation
        /// rather than mouse hover raycasting (vanilla <see cref="ControllerSelector"/> populates
        /// <see cref="ControllerSelector.CurrentSelection"/> on mouse hover too while <c>_mouseMoved == true</c>).
        /// </summary>
        public static bool IsSelectorInNavigationMode(ControllerSelector selector)
        {
            if (selector == null) return false;
            try
            {
                if (!selector.IsActive) return false;
                if (selector._mouseMoved) return false;
                return selector.NavigationEnabled
                    || selector._wasController
                    || BluePrinceFramework.Interaction.ExpansionInputService.IsControllerActive();
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Returns true when <paramref name="selector"/> is currently active in controller/keyboard navigation mode
        /// and focused on <paramref name="selectable"/> (returns false during pure mouse-hover raycasting so
        /// mouse left-clicks are never swallowed as controller focus).
        /// </summary>
        public static bool IsSelectedOn(ControllerSelector selector, ControllerSelectable selectable)
        {
            if (selector == null || selectable == null) return false;

            try
            {
                if (!IsSelectorInNavigationMode(selector)) return false;
                var cur = selector.CurrentSelection;
                return cur != null && cur.Pointer == selectable.Pointer;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Returns true when whichever <see cref="ControllerSelector"/> is currently active on the vanilla stack
        /// is in controller/keyboard navigation mode and has <paramref name="selectable"/> focused.
        /// </summary>
        public static bool IsSelectedOnActiveSelector(ControllerSelectable selectable)
        {
            if (selectable == null) return false;

            try
            {
                if (!ControllerSelector.HasActive()) return false;
                var active = ControllerSelector.CurrentActive;
                return IsSelectedOn(active, selectable);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Returns the 0-based card index (0..2) currently focused on vanilla <c>DRAFT UI</c>'s
        /// <see cref="ControllerSelector"/> in controller/keyboard navigation mode, or -1 otherwise.
        /// </summary>
        public static int GetFocusedVanillaDraftPlanIndex()
        {
            try
            {
                if (!ControllerSelector.HasActive()) return -1;
                var cur = ControllerSelector.CurrentActive;
                if (!IsSelectorInNavigationMode(cur)) return -1;
                var sel = cur.CurrentSelection;
                if (sel == null || sel.gameObject == null) return -1;

                string n = sel.gameObject.name;
                if (string.Equals(n, "DRAFT PLAN 1", StringComparison.OrdinalIgnoreCase)) return 0;
                if (string.Equals(n, "DRAFT PLAN 2", StringComparison.OrdinalIgnoreCase)) return 1;
                if (string.Equals(n, "DRAFT PLAN 3", StringComparison.OrdinalIgnoreCase)) return 2;
            }
            catch { /* non-fatal */ }

            return -1;
        }
    }
}
