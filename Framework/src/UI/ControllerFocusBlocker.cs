using System;
using System.Collections.Generic;
using Il2Cpp;
using Il2CppBluePrince.Inputs;
using Il2CppBluePrince.UI;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BluePrinceFramework.UI
{
    /// <summary>
    /// Ref-counted native <see cref="ControllerSelector"/> priority-stack blocker.
    /// Mirrors Blue Prince's own <c>/UI OVERLAY CAM/MENU/Blue Print /TEXT/INVENTORY INSPECT/Dummy selector</c>:
    /// while any custom expansion modal is open, enabling this single high-priority empty selector
    /// cleanly pauses underlying vanilla <see cref="ControllerSelector"/>s (Blueprint Menu, Document Exit,
    /// Page Turn Buttons, Pause) so controller D-pad/stick/Back/Confirm inputs never bleed through.
    /// </summary>
    public static class ControllerFocusBlocker
    {
        public const string BlockerObjectName = "BpFramework_ControllerFocusBlocker";
        public const string UiScreenObjectName = "BpFramework_ModalUiScreen";

        private static readonly HashSet<string> _owners = new HashSet<string>(StringComparer.Ordinal);
        private static readonly HashSet<string> _uiScreenOwners = new HashSet<string>(StringComparer.Ordinal);
        private static IntPtr _cachedGridPtr = IntPtr.Zero;
        private static GameObject _blockerGo;
        private static ControllerSelector _blockerSelector;
        private static GameObject _uiScreenGo;
        private static int _uiScreenReleaseAfterFrame = -1;

        // Snapshot of the underlying vanilla ControllerSelector + focused item so closing
        // any expansion modal restores focus directly back onto the inspected item (matching vanilla).
        private static ControllerSelector _savedPrevSelector;
        private static ControllerSelectable _savedPrevSelection;
        private static bool _savedPrevWasController;
        private static int _restoreAttemptsLeft;
        private static int _savedSnapshotExpiresFrame;

        public static bool IsBlocked => _owners.Count > 0;

        public static void Reset()
        {
            _owners.Clear();
            _uiScreenOwners.Clear();
            _uiScreenReleaseAfterFrame = -1;
            _savedPrevSelector = null;
            _savedPrevSelection = null;
            _savedPrevWasController = false;
            _restoreAttemptsLeft = 0;
            _savedSnapshotExpiresFrame = -1;
            if (_blockerGo != null)
            {
                try { Object.Destroy(_blockerGo); } catch { /* non-fatal */ }
            }
            if (_uiScreenGo != null)
            {
                try { Object.Destroy(_uiScreenGo); } catch { /* non-fatal */ }
            }
            _blockerGo = null;
            _blockerSelector = null;
            _uiScreenGo = null;
            _cachedGridPtr = IntPtr.Zero;
        }

        public static void SetBlocked(string ownerKey, bool blocked)
        {
            if (string.IsNullOrEmpty(ownerKey)) return;

            EnsureFresh();
            int before = _owners.Count;
            bool changed = blocked ? _owners.Add(ownerKey) : _owners.Remove(ownerKey);
            int after = _owners.Count;

            if (before == 0 && after > 0)
                CapturePreviousSelection();

            SetUiScreenOwner(ownerKey, blocked);

            if (!changed && (_blockerGo == null || _blockerGo.activeSelf == (after > 0)))
                return;

            SyncBlockerState();
        }

        /// <summary>
        /// Ref-counted native <see cref="UIScreen"/> ownership (matching vanilla <c>INVENTORY INSPECT</c>)
        /// so <c>/UI OVERLAY CAM/MENU</c>'s <c>Check</c> (<c>UIScreenActiveAction</c>) blocks <c>Tab</c>/<c>Esc</c>/<c>B</c>
        /// from closing Blueprint behind an overlay without ever disabling <c>Blue Print </c>'s <see cref="ControllerSelector"/>.
        /// Release is held for 1 extra frame so the closing button press never leaks into Blueprint on the same frame.
        /// </summary>
        public static void SetUiScreenOwner(string ownerKey, bool active)
        {
            if (string.IsNullOrEmpty(ownerKey)) return;
            EnsureFresh();

            if (active)
            {
                _uiScreenOwners.Add(ownerKey);
                _uiScreenReleaseAfterFrame = -1;
                if (_uiScreenGo == null)
                    CreateUiScreen();
                if (_uiScreenGo != null && !_uiScreenGo.activeSelf)
                {
                    try { _uiScreenGo.SetActive(true); } catch { /* non-fatal */ }
                }
            }
            else
            {
                _uiScreenOwners.Remove(ownerKey);
                if (_uiScreenOwners.Count == 0 && _uiScreenGo != null && _uiScreenGo.activeSelf)
                    _uiScreenReleaseAfterFrame = Time.frameCount;
            }
        }

        public static void ReleaseAll()
        {
            _owners.Clear();
            _uiScreenOwners.Clear();
            _uiScreenReleaseAfterFrame = -1;
            if (_uiScreenGo != null && _uiScreenGo.activeSelf)
            {
                try { _uiScreenGo.SetActive(false); } catch { /* non-fatal */ }
            }
            SyncBlockerState();
        }

        /// <summary>
        /// Re-arms restoration of the most recently saved vanilla <see cref="ControllerSelectable"/>
        /// after an underlying vanilla menu FSM (such as <c>/UI OVERLAY CAM/MENU</c> resuming from
        /// <c>State 11</c> to <c>Menu State</c>) re-enables its <see cref="ControllerSelector"/> on a later frame.
        /// </summary>
        public static void ReapplySavedSelection(int frames = 8)
        {
            if (_owners.Count > 0) return;
            if (_savedPrevSelector == null || _savedPrevSelection == null) return;
            if (_savedSnapshotExpiresFrame >= 0 && Time.frameCount > _savedSnapshotExpiresFrame)
            {
                ClearSavedSnapshot();
                return;
            }

            _restoreAttemptsLeft = Math.Max(_restoreAttemptsLeft, Math.Max(1, frames));
            if (TryRestoreSavedSelection())
            {
                // Keep trying for 2 more frames in case Menu State's OnEnable/Update runs later in this frame
                _restoreAttemptsLeft = Math.Min(_restoreAttemptsLeft, 2);
            }
        }

        private static void ClearSavedSnapshot()
        {
            _savedPrevSelector = null;
            _savedPrevSelection = null;
            _savedPrevWasController = false;
            _restoreAttemptsLeft = 0;
            _savedSnapshotExpiresFrame = -1;
        }

        /// <summary>
        /// Called once per frame from <see cref="FrameworkMod.OnUpdate"/> to finish restoring
        /// the previously focused vanilla <see cref="ControllerSelectable"/> if <c>OnFocus()</c>
        /// or a vanilla menu FSM re-enable ran after our blocker deactivated.
        /// </summary>
        public static void Tick()
        {
            if (_uiScreenOwners.Count == 0 && _uiScreenReleaseAfterFrame >= 0 && Time.frameCount > _uiScreenReleaseAfterFrame)
            {
                _uiScreenReleaseAfterFrame = -1;
                if (_uiScreenGo != null && _uiScreenGo.activeSelf)
                {
                    try { _uiScreenGo.SetActive(false); } catch { /* non-fatal */ }
                }
            }

            if (_owners.Count > 0)
            {
                _restoreAttemptsLeft = 0;
                return;
            }

            if (_restoreAttemptsLeft > 0)
            {
                _restoreAttemptsLeft--;
                if (TryRestoreSavedSelection())
                {
                    // Allow one trailing frame to survive any same-frame OnEnable/Update reset
                    if (_restoreAttemptsLeft > 1)
                        _restoreAttemptsLeft = 1;
                }
            }

            if (_restoreAttemptsLeft <= 0 && _savedPrevSelector != null &&
                _savedSnapshotExpiresFrame >= 0 && Time.frameCount > _savedSnapshotExpiresFrame)
            {
                ClearSavedSnapshot();
            }
        }

        /// <summary>
        /// Returns true when a vanilla <see cref="ControllerSelector"/> (other than our own blocker)
        /// is currently active — used by <c>WorldInteractionService</c> to pause 3D world clicks while
        /// vanilla menus, shops, padlocks, or "You Found" popups own controller focus.
        /// </summary>
        public static bool IsVanillaSelectorActive()
        {
            try
            {
                if (!ControllerSelector.HasActive())
                    return false;

                var current = ControllerSelector.CurrentActive;
                if (current == null)
                    return false;

                if (_blockerSelector != null && current.Pointer == _blockerSelector.Pointer)
                    return false;

                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void EnsureFresh()
        {
            var gm = GridManager.Instance;
            IntPtr ptr = gm != null ? gm.Pointer : IntPtr.Zero;
            if (ptr != _cachedGridPtr)
            {
                _cachedGridPtr = ptr;
                _blockerGo = null;
                _blockerSelector = null;
                _uiScreenGo = null;
                _uiScreenReleaseAfterFrame = -1;
                ClearSavedSnapshot();
            }
        }

        private static void CapturePreviousSelection()
        {
            ClearSavedSnapshot();

            try
            {
                ControllerSelector active = ControllerSelector.HasActive() ? ControllerSelector.CurrentActive : null;
                if (active != null && _blockerSelector != null && active.Pointer == _blockerSelector.Pointer)
                    active = null;

                // Belt-and-suspenders: if the Blueprint selector still holds a selection even before CurrentActive settles
                if (active == null)
                {
                    var bpSel = BlueprintSelectorBridge.GetBlueprintSelector();
                    if (bpSel != null && bpSel.CurrentSelection != null)
                        active = bpSel;
                }

                if (active == null)
                    return;

                var sel = active.CurrentSelection;
                bool wasController = (!active._mouseMoved && (active.NavigationEnabled || active._wasController))
                    || BluePrinceFramework.Interaction.ExpansionInputService.IsControllerActive();
                if (sel != null && wasController)
                {
                    _savedPrevSelector = active;
                    _savedPrevSelection = sel;
                    _savedPrevWasController = true;
                    _savedSnapshotExpiresFrame = -1;
                }
            }
            catch { /* non-fatal */ }
        }

        private static bool TryRestoreSavedSelection()
        {
            if (_savedPrevSelector == null || _savedPrevSelection == null)
                return false;

            try
            {
                if (!_savedPrevSelector.isActiveAndEnabled || !_savedPrevSelector.IsActive)
                    return false;
                if (!_savedPrevSelection.isActiveAndEnabled || !_savedPrevSelection.CanSelect)
                    return false;

                bool wantController = _savedPrevWasController || BluePrinceFramework.Interaction.ExpansionInputService.IsControllerActive();
                if (!wantController)
                {
                    ClearSavedSnapshot();
                    return true;
                }

                _savedPrevSelector._lastMousePos = new Vector2(Input.mousePosition.x, Input.mousePosition.y);
                _savedPrevSelector.ResetMouseFlag();
                _savedPrevSelector._wasController = true;

                var cur = _savedPrevSelector.CurrentSelection;
                if (cur != null && cur.Pointer == _savedPrevSelection.Pointer && _savedPrevSelection.IsSelected)
                    return true;

                _savedPrevSelector.SelectInGroup(_savedPrevSelection);
                var after = _savedPrevSelector.CurrentSelection;
                return after != null && after.Pointer == _savedPrevSelection.Pointer;
            }
            catch
            {
                return false;
            }
        }

        private static void SyncBlockerState()
        {
            bool wantActive = _owners.Count > 0;
            if (!wantActive)
            {
                bool wasActive = _blockerGo != null && _blockerGo.activeSelf;
                if (wasActive)
                {
                    try { _blockerGo.SetActive(false); } catch { /* non-fatal */ }
                }
                if (wasActive && _savedPrevSelector != null && _savedPrevSelection != null)
                {
                    // Keep snapshot alive across the next ~12 frames so deferred vanilla menu resumes
                    // (e.g. /UI OVERLAY CAM/MENU transitioning State 11 -> Menu State on frame +1) still restore cleanly.
                    _savedSnapshotExpiresFrame = Time.frameCount + 12;
                    _restoreAttemptsLeft = 10;
                    TryRestoreSavedSelection();
                }
                return;
            }

            if (_blockerGo == null)
                CreateBlocker();

            if (_blockerGo != null && !_blockerGo.activeSelf)
            {
                try { _blockerGo.SetActive(true); } catch { /* non-fatal */ }
            }
        }

        private static void CreateUiScreen()
        {
            try
            {
                var go = new GameObject(UiScreenObjectName);
                go.SetActive(false);

                var uiCam = GameObject.Find("/UI OVERLAY CAM");
                if (uiCam != null)
                    go.transform.SetParent(uiCam.transform, false);

                var screen = go.AddComponent(Il2CppType.Of<UIScreen>()).Cast<UIScreen>();
                screen.NotifyOpenOnEnable = true;
                screen.NotifyCloseOnDisable = true;
                screen.BlockRaycasts = false;

                _uiScreenGo = go;
            }
            catch (Exception ex)
            {
                FrameworkCore.LogWarning($"[ControllerFocusBlocker] Failed to create UIScreen: {ex.Message}");
            }
        }

        private static void CreateBlocker()
        {
            try
            {
                var go = new GameObject(BlockerObjectName);
                go.SetActive(false);

                // Parent under /UI OVERLAY CAM when available so it cleans up naturally with level2
                var uiCam = GameObject.Find("/UI OVERLAY CAM");
                if (uiCam != null)
                    go.transform.SetParent(uiCam.transform, false);

                var sel = go.AddComponent(Il2CppType.Of<ControllerSelector>()).Cast<ControllerSelector>();
                sel.Priority = 999;
                sel.StopPlayerMovements = true;
                sel.CanInput = true;
                sel.ForceActive = true;
                sel.FocusOnEnable = true;
                sel.DefaultSelectionIsNull = false;
                sel.CanNextSelectorInheritID = true;
                sel.InheritLastSelectionID = false;
                sel.CanNavigate = false;
                sel.SelectHorizontal = false;
                sel.SelectVertical = false;
                sel.UseKeyboardNavigation = false;
                sel.CanBack = false;
                sel.AutoDisableOnBack = false;
                sel.BackOnNullClick = false;
                sel.DisableDocumentBack = true;
                sel.DisableTurnPages = true;
                sel.CheckForNullInteract = false;
                sel.Selectables = new Il2CppReferenceArray<ControllerSelectable>(0);

                _blockerGo = go;
                _blockerSelector = sel;
            }
            catch (Exception ex)
            {
                FrameworkCore.LogWarning($"[ControllerFocusBlocker] Failed to create blocker selector: {ex.Message}");
            }
        }
    }
}
