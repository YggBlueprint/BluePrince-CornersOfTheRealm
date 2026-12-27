using System;
using Il2CppBluePrince;
using Il2CppBluePrince.Inputs;
using Il2CppRewired;
using UnityEngine;

namespace BluePrinceFramework.Interaction
{
    /// <summary>
    /// Unified zero-allocation Rewired + Keyboard/Mouse input facade for Blue Prince mods.
    /// Routes through Blue Prince's live <see cref="Globals.rewPlayer"/> (with <see cref="ReInput"/> fallback)
    /// and <see cref="ControllerHelper.IsController"/> so custom world interactables, cloned 3D rigs,
    /// and 2D Canvas modals support controllers seamlessly alongside mouse and keyboard.
    /// </summary>
    public static class ExpansionInputService
    {
        // Verified Rewired action names from Blue Prince level0 InputManager
        public const string ActionInteract = "interact";
        public const string ActionBack = "back";
        public const string ActionEnter = "enter";
        public const string ActionUiSubmit = "UISubmit";
        public const string ActionUiCancel = "UICancel";
        public const string ActionUiHorizontal = "UIHorizontal";
        public const string ActionUiVertical = "UIVertical";
        public const string ActionUp = "up";
        public const string ActionDown = "down";
        public const string ActionLeft = "left";
        public const string ActionRight = "right";
        public const string ActionUpStick = "up_stick";
        public const string ActionDownStick = "down_stick";
        public const string ActionLeftStick = "left_stick";
        public const string ActionRightStick = "right_stick";
        public const string ActionBlueprintMenu = "blueprint menu";
        public const string ActionRoomDirectory = "room directory";
        public const string ActionSystemMenu = "system menu";
        public const string ActionPageUp = "pageup";
        public const string ActionPageDown = "pagedown";
        public const string ActionScreenLeft = "screen_left";
        public const string ActionScreenRight = "screen_right";
        public const string ActionUseItem = "use item";
        public const string ActionUseItem2 = "use item2";
        public const string ActionTopButton = "Top button";
        public const string ActionRightButton = "Right button";
        public const string ActionBottomButton = "Bottom button";
        public const string ActionLeftButton = "Left button";
        public const string ActionL1 = "L1 button";
        public const string ActionR1 = "R1 button";

        private const float StickDeadzone = 0.55f;
        private const float InitialRepeatDelay = 0.42f;
        private const float RepeatInterval = 0.14f;

        private static Il2CppRewired.Player _cachedPlayer;
        private static float _nextPlayerRetryAt;

        // Per-frame cached directional repeat state (so multiple callers in one frame see consistent pulses)
        private static int _navCachedFrame = -1;
        private static Vector2Int _navCachedPulse;
        private static Vector2Int _navHeldDir;
        private static float _navNextRepeatAt;

        // Mouse motion tracking so UIs can cleanly toggle between mouse hover and controller focus
        private static int _mouseCachedFrame = -1;
        private static Vector3 _lastMousePos;
        private static bool _mouseMovedThisFrame;
        private static bool _hasMousePos;

        public static void Reset()
        {
            _cachedPlayer = null;
            _nextPlayerRetryAt = 0f;
            _navCachedFrame = -1;
            _navCachedPulse = Vector2Int.zero;
            _navHeldDir = Vector2Int.zero;
            _navNextRepeatAt = 0f;
            _mouseCachedFrame = -1;
            _mouseMovedThisFrame = false;
            _hasMousePos = false;
        }

        public static Il2CppRewired.Player GetPlayer()
        {
            if (_cachedPlayer != null)
                return _cachedPlayer;

            float now = Time.unscaledTime;
            if (now < _nextPlayerRetryAt)
                return null;
            _nextPlayerRetryAt = now + 1.0f;

            try
            {
                var p = Globals.rewPlayer;
                if (p != null)
                {
                    _cachedPlayer = p;
                    return _cachedPlayer;
                }
            }
            catch { /* non-fatal */ }

            try
            {
                if (ReInput.isReady && ReInput.players != null)
                {
                    _cachedPlayer = ReInput.players.GetPlayer(0);
                    return _cachedPlayer;
                }
            }
            catch { /* non-fatal */ }

            return null;
        }

        /// <summary>True when the player's last active input device is a gamepad/controller.</summary>
        public static bool IsControllerActive()
        {
            try
            {
                if (ControllerHelper.IsController())
                    return true;
            }
            catch { /* non-fatal */ }

            try
            {
                var handler = Globals.buttonImagesHandler;
                if (handler != null && handler.isJoystick)
                    return true;
            }
            catch { /* non-fatal */ }

            return false;
        }

        /// <summary>True if the OS mouse cursor moved meaningfully on the current frame.</summary>
        public static bool DidMouseMoveThisFrame()
        {
            int frame = Time.frameCount;
            if (_mouseCachedFrame == frame)
                return _mouseMovedThisFrame;

            _mouseCachedFrame = frame;
            Vector3 pos = Input.mousePosition;
            if (!_hasMousePos)
            {
                _hasMousePos = true;
                _lastMousePos = pos;
                _mouseMovedThisFrame = false;
                return false;
            }

            float sqr = (pos - _lastMousePos).sqrMagnitude;
            _lastMousePos = pos;
            _mouseMovedThisFrame = sqr > 4.0f;
            return _mouseMovedThisFrame;
        }

        public static bool GetButtonDown(string actionName)
        {
            if (string.IsNullOrEmpty(actionName)) return false;
            var p = GetPlayer();
            if (p == null) return false;
            try { return p.GetButtonDown(actionName); }
            catch { return false; }
        }

        public static bool GetButton(string actionName)
        {
            if (string.IsNullOrEmpty(actionName)) return false;
            var p = GetPlayer();
            if (p == null) return false;
            try { return p.GetButton(actionName); }
            catch { return false; }
        }

        public static bool GetButtonUp(string actionName)
        {
            if (string.IsNullOrEmpty(actionName)) return false;
            var p = GetPlayer();
            if (p == null) return false;
            try { return p.GetButtonUp(actionName); }
            catch { return false; }
        }

        public static float GetAxis(string actionName)
        {
            if (string.IsNullOrEmpty(actionName)) return 0f;
            var p = GetPlayer();
            if (p == null) return 0f;
            try { return p.GetAxis(actionName); }
            catch { return 0f; }
        }

        /// <summary>
        /// True on the frame the player triggers primary world interact via controller or Rewired binding
        /// (pairs safely with <c>Input.GetMouseButtonDown(0)</c> via <c>||</c>).
        /// </summary>
        public static bool IsWorldInteractDown()
        {
            return GetButtonDown(ActionInteract) || (IsControllerActive() && GetButtonDown(ActionBottomButton));
        }

        /// <summary>
        /// True on the frame the player triggers a secondary world action on controller (X/Square / use item2).
        /// </summary>
        public static bool IsWorldSecondaryDown()
        {
            return IsControllerActive() && (GetButtonDown(ActionUseItem2) || GetButtonDown(ActionLeftButton));
        }

        /// <summary>
        /// True on the frame the player confirms the currently focused UI element via controller
        /// (explicitly excludes raw Mouse0 clicks so mouse clicks outside buttons never confirm a stale focus index).
        /// </summary>
        public static bool IsUiConfirmDown()
        {
            if (Input.GetMouseButtonDown(0))
                return false;

            if (GetButtonDown(ActionEnter) || GetButtonDown(ActionUiSubmit))
                return true;

            if (IsControllerActive() && (GetButtonDown(ActionInteract) || GetButtonDown(ActionBottomButton)))
                return true;

            return false;
        }

        /// <summary>
        /// True on the frame the player confirms or dismisses a simple modal via keyboard Enter/Space OR controller Confirm.
        /// </summary>
        public static bool IsUiConfirmOrKeyboardEnterDown()
        {
            return IsUiConfirmDown()
                || Input.GetKeyDown(KeyCode.Return)
                || Input.GetKeyDown(KeyCode.KeypadEnter)
                || Input.GetKeyDown(KeyCode.Space);
        }

        /// <summary>
        /// True on the frame the player cancels/closes a UI screen via Escape, Right-Click, or Rewired Back/UICancel.
        /// </summary>
        public static bool IsUiCancelDown(bool allowRightClick = true)
        {
            if (Input.GetKeyDown(KeyCode.Escape))
                return true;
            if (allowRightClick && Input.GetMouseButtonDown(1))
                return true;
            if (GetButtonDown(ActionBack) || GetButtonDown(ActionUiCancel))
                return true;
            if (IsControllerActive() && GetButtonDown(ActionRightButton))
                return true;
            return false;
        }

        /// <summary>True on the frame the player presses Left Bumper / L1 on a controller.</summary>
        public static bool IsShoulderPrevDown()
        {
            return IsControllerActive() && GetButtonDown(ActionL1);
        }

        /// <summary>True on the frame the player presses Right Bumper / R1 on a controller.</summary>
        public static bool IsShoulderNextDown()
        {
            return IsControllerActive() && GetButtonDown(ActionR1);
        }

        /// <summary>True on the frame the player presses Next Page / Right Shoulder (RB/R1/pageup/screen_right).</summary>
        public static bool IsPageNextDown()
        {
            return GetButtonDown(ActionPageUp)
                || GetButtonDown(ActionScreenRight)
                || (IsControllerActive() && GetButtonDown(ActionR1));
        }

        /// <summary>True on the frame the player presses Prev Page / Left Shoulder (LB/L1/pagedown/screen_left).</summary>
        public static bool IsPagePrevDown()
        {
            return GetButtonDown(ActionPageDown)
                || GetButtonDown(ActionScreenLeft)
                || (IsControllerActive() && GetButtonDown(ActionL1));
        }

        /// <summary>True on the frame the player presses the Blueprint Map toggle (Tab or Rewired blueprint menu).</summary>
        public static bool IsBlueprintToggleDown()
        {
            return Input.GetKeyDown(KeyCode.Tab) || GetButtonDown(ActionBlueprintMenu);
        }

        /// <summary>True on the frame the player presses primary contextual ability (e.g., Rotate / X / use item).</summary>
        public static bool IsUseItemDown()
        {
            return GetButtonDown(ActionUseItem) || (IsControllerActive() && GetButtonDown(ActionLeftButton));
        }

        /// <summary>True on the frame the player presses secondary contextual ability (e.g., Redraw / Y / use item2).</summary>
        public static bool IsUseItem2Down()
        {
            return GetButtonDown(ActionUseItem2) || (IsControllerActive() && GetButtonDown(ActionTopButton));
        }

        /// <summary>
        /// Returns a 4-way discrete navigation pulse (<c>x ∈ {-1,0,1}</c>, <c>y ∈ {-1,0,1}</c>, where +y is UP)
        /// from controller D-pad / left stick (with vanilla-matched initial delay + repeat cadence).
        /// Callers may optionally also include keyboard Arrow/WASD keys.
        /// </summary>
        public static Vector2Int GetNavigationPulse(bool includeKeyboardArrows = false, bool includeWasd = false)
        {
            Vector2Int controllerPulse = GetControllerNavigationPulseInternal();
            if (controllerPulse != Vector2Int.zero)
                return controllerPulse;

            int kx = 0;
            int ky = 0;
            if (includeKeyboardArrows)
            {
                if (Input.GetKeyDown(KeyCode.LeftArrow)) kx = -1;
                else if (Input.GetKeyDown(KeyCode.RightArrow)) kx = 1;
                if (Input.GetKeyDown(KeyCode.UpArrow)) ky = 1;
                else if (Input.GetKeyDown(KeyCode.DownArrow)) ky = -1;
            }
            if (includeWasd && kx == 0 && ky == 0)
            {
                if (Input.GetKeyDown(KeyCode.A)) kx = -1;
                else if (Input.GetKeyDown(KeyCode.D)) kx = 1;
                if (Input.GetKeyDown(KeyCode.W)) ky = 1;
                else if (Input.GetKeyDown(KeyCode.S)) ky = -1;
            }
            return new Vector2Int(kx, ky);
        }

        /// <summary>Resets held navigation repeat state (call when opening a modal so held stick doesn't instantly jump).</summary>
        public static void ResetNavigationRepeat()
        {
            _navHeldDir = Vector2Int.zero;
            _navNextRepeatAt = Time.unscaledTime + 0.20f;
            _navCachedFrame = -1;
            _navCachedPulse = Vector2Int.zero;
        }

        private static Vector2Int GetControllerNavigationPulseInternal()
        {
            int frame = Time.frameCount;
            if (_navCachedFrame == frame)
                return _navCachedPulse;

            _navCachedFrame = frame;
            _navCachedPulse = Vector2Int.zero;

            var p = GetPlayer();
            if (p == null)
            {
                _navHeldDir = Vector2Int.zero;
                return Vector2Int.zero;
            }

            // 1. Check crisp digital edge triggers first (D-pad / stick-pulse actions) — only when controller active
            //    so keyboard WASD doesn't double-fire for callers that handle keyboard separately.
            bool ctrl = IsControllerActive();
            if (ctrl)
            {
                try
                {
                    int dx = 0;
                    int dy = 0;
                    if (p.GetButtonDown(ActionLeft) || p.GetButtonDown(ActionLeftStick)) dx = -1;
                    else if (p.GetButtonDown(ActionRight) || p.GetButtonDown(ActionRightStick)) dx = 1;
                    if (p.GetButtonDown(ActionUp) || p.GetButtonDown(ActionUpStick)) dy = 1;
                    else if (p.GetButtonDown(ActionDown) || p.GetButtonDown(ActionDownStick)) dy = -1;

                    if (dx != 0 || dy != 0)
                    {
                        // Enforce single dominant axis so diagonal stick flicks never fire both X and Y on the same frame
                        if (dx != 0 && dy != 0)
                        {
                            float curX = Mathf.Abs(p.GetAxis(ActionUiHorizontal));
                            float curY = Mathf.Abs(p.GetAxis(ActionUiVertical));
                            if (curX < 0.05f && curY < 0.05f)
                            {
                                curX = Mathf.Abs(p.GetAxis("Move Horizontal"));
                                curY = Mathf.Abs(p.GetAxis("Move Vertical"));
                            }
                            if (curX >= curY) dy = 0;
                            else dx = 0;
                        }
                        var dir = new Vector2Int(dx, dy);
                        _navHeldDir = dir;
                        _navNextRepeatAt = Time.unscaledTime + InitialRepeatDelay;
                        _navCachedPulse = dir;
                        return dir;
                    }
                }
                catch { /* non-fatal */ }
            }

            // 2. Read continuous UI / Move axes for smooth stick & held D-pad repeat
            float ax = 0f;
            float ay = 0f;
            if (ctrl)
            {
                try
                {
                    ax = p.GetAxis(ActionUiHorizontal);
                    ay = p.GetAxis(ActionUiVertical);
                    if (Mathf.Abs(ax) < StickDeadzone && Mathf.Abs(ay) < StickDeadzone)
                    {
                        float mx = p.GetAxis("Move Horizontal");
                        float my = p.GetAxis("Move Vertical");
                        if (Mathf.Abs(mx) >= StickDeadzone || Mathf.Abs(my) >= StickDeadzone)
                        {
                            ax = mx;
                            ay = my;
                        }
                    }

                    // Also treat held digital D-pad actions as continuous direction for hold-repeat
                    if (Mathf.Abs(ax) < StickDeadzone)
                    {
                        if (p.GetButton(ActionLeft)) ax = -1f;
                        else if (p.GetButton(ActionRight)) ax = 1f;
                    }
                    if (Mathf.Abs(ay) < StickDeadzone)
                    {
                        if (p.GetButton(ActionUp)) ay = 1f;
                        else if (p.GetButton(ActionDown)) ay = -1f;
                    }
                }
                catch { /* non-fatal */ }
            }

            Vector2Int curDir = Vector2Int.zero;
            float absX = Mathf.Abs(ax);
            float absY = Mathf.Abs(ay);
            if (absX >= StickDeadzone || absY >= StickDeadzone)
            {
                if (absX >= absY)
                    curDir = new Vector2Int(ax > 0f ? 1 : -1, 0);
                else
                    curDir = new Vector2Int(0, ay > 0f ? 1 : -1);
            }

            if (curDir == Vector2Int.zero)
            {
                _navHeldDir = Vector2Int.zero;
                return Vector2Int.zero;
            }

            float now = Time.unscaledTime;
            if (curDir != _navHeldDir)
            {
                _navHeldDir = curDir;
                _navNextRepeatAt = now + InitialRepeatDelay;
                _navCachedPulse = curDir;
                return curDir;
            }

            if (now >= _navNextRepeatAt)
            {
                _navNextRepeatAt = now + RepeatInterval;
                _navCachedPulse = curDir;
                return curDir;
            }

            return Vector2Int.zero;
        }
    }
}
