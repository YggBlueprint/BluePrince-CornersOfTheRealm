using System;
using BluePrinceExpansion.World;
using BluePrinceFramework.Interaction;
using BluePrinceFramework.UI;
using Il2Cpp;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.Rooms
{
    /// <summary>
    /// Native 3D 4-wheel combination padlock cloned directly from Blue Prince's Apple Orchard Gate
    /// (<c>Orchard Lock</c>) and staged in front of <c>/UI OVERLAY CAM</c> for the Interrogation Room's
    /// padlocked red filing cabinet.
    /// Always starts at <c>0000</c> and automatically unlocks the moment Baron Sinclair's planned
    /// interrogation date (<c>1106</c> MMDD or <c>0611</c> DDMM) is dialed — popping the shackle open
    /// and dropping the padlock out of frame just like the Orchard Gate lock before sliding the drawer open.
    /// </summary>
    internal sealed class InterrogationPadlockUi
    {
        private const string ModalOwnerKey = "InterrogationPadlock";
        private const string OrchardLockPath =
            "/TERRAIN/EAST SECTOR/_CAMPSITE/CAMPSITE SOUTH CULL/Orchard Gameplay/Orchard Gate/lock anchor (1)/Rotate Anchor/Orchard Lock";

        private const int LayerUiDocs = 28;
        private const int LayerNoLight = 27;

        // Calibrated directly from live Orchard Lock screenshots & level2 initial state:
        // Each Numbers A..D wheel mesh has its own baked zero-digit Z angle in level2,
        // and decreasing local Z by 36 deg advances the displayed digit by +1 (e.g. 7 -> 8).
        private static readonly float[] DigitZeroAnglesZ = { -72f, 180f, 108f, 36f };
        private const float AngleStepPerDigit = -36f;

        private static readonly Color ArrowIdleColor = new Color(0.90f, 0.88f, 0.84f, 1f);
        private static readonly Color ArrowHoverColor = new Color(1.00f, 0.96f, 0.72f, 1f);
        private static readonly Color ArrowOutlineColor = new Color(0.05f, 0.05f, 0.06f, 1f);

        private bool _isOpen;
        private int _openedFrame = -1;
        private Action _onUnlockedCallback;

        // Cached per-day cloned 3D padlock rig under /UI OVERLAY CAM
        private Camera _uiCam;
        private GameObject _stageRoot;
        private Transform _pivotTf;
        private Vector3 _pivotRestLocalPos;
        private Quaternion _pivotRestLocalRot;
        private Mesh _arrowTriangleMesh;
        private Material _arrowOutlineMat;
        private Transform _lockRoot;
        private Transform _lockBodyTf;
        private Transform _lockRingTf;
        private Vector3 _lockBodyRestLocalPos;
        private Vector3 _lockRingRestLocalPos;
        private const float ShacklePopLiftZ = -0.032f; // Local -Z is straight UP on Orchard Lock

        private readonly Transform[] _wheels = new Transform[4];
        private readonly GameObject[] _wheelArrowGroups = new GameObject[4];
        private readonly Transform[] _leftArrowTf = new Transform[4];
        private readonly Transform[] _rightArrowTf = new Transform[4];
        private readonly Vector3[] _leftArrowBaseScale = new Vector3[4];
        private readonly Vector3[] _rightArrowBaseScale = new Vector3[4];
        private readonly Material[] _leftArrowMat = new Material[4];
        private readonly Material[] _rightArrowMat = new Material[4];

        private readonly Collider[] _upColliders = new Collider[4];   // Right side (>), increments digit (+1)
        private readonly Collider[] _downColliders = new Collider[4]; // Left side (<), decrements digit (-1)
        private Collider _buttonCollider;                              // Top shackle pull hitbox
        private Collider _bodyCollider;                                // Lock body backing hitbox

        private readonly int[] _digits = new int[4];
        private readonly float[] _currentAngles = new float[4];
        private int _selectedWheel;
        private int _hoveredWheel = -1;
        private int _hoveredDir; // -1 = left (<), +1 = right (>), 0 = none
        private bool _hoveredButton;
        private bool _usingControllerFocus;

        // Short diegetic animations (wrong-code rattle, auto-unlock settle, shackle pop, & Orchard-style lock drop)
        private float _shakeTimer;
        private float _autoUnlockDelay;
        private bool _unlocking;
        private bool _dropSfxPlayed;
        private float _unlockTimer;
        private const float ShacklePopEnd = 0.22f;
        private const float DropStartTime = 0.42f;
        private const float UnlockAnimDuration = 0.90f;

        public bool IsOpen => _isOpen;

        public void ResetForNewDay()
        {
            Close(restoreCursor: false);
            for (int i = 0; i < 4; i++)
            {
                if (_leftArrowMat[i] != null) { Object.Destroy(_leftArrowMat[i]); _leftArrowMat[i] = null; }
                if (_rightArrowMat[i] != null) { Object.Destroy(_rightArrowMat[i]); _rightArrowMat[i] = null; }
            }
            if (_arrowOutlineMat != null)
            {
                Object.Destroy(_arrowOutlineMat);
                _arrowOutlineMat = null;
            }
            if (_arrowTriangleMesh != null)
            {
                Object.Destroy(_arrowTriangleMesh);
                _arrowTriangleMesh = null;
            }
            if (_stageRoot != null)
            {
                Object.Destroy(_stageRoot);
                _stageRoot = null;
            }
            _uiCam = null;
            _pivotTf = null;
            _lockRoot = null;
            _lockBodyTf = null;
            _lockRingTf = null;
            _buttonCollider = null;
            _bodyCollider = null;
            for (int i = 0; i < 4; i++)
            {
                _wheels[i] = null;
                _wheelArrowGroups[i] = null;
                _leftArrowTf[i] = null;
                _rightArrowTf[i] = null;
                _upColliders[i] = null;
                _downColliders[i] = null;
            }
            _digits[0] = 0;
            _digits[1] = 0;
            _digits[2] = 0;
            _digits[3] = 0;
            _selectedWheel = 0;
        }

        public bool Open(Action onUnlocked)
        {
            if (_isOpen || NativeDocumentHelper.IsDocumentOpen())
                return false;

            if (!EnsureStageBuilt())
            {
                ExpansionCore.Log.Warning("[InterrogationPadlock] Could not build cloned Orchard Lock stage.");
                return false;
            }

            _onUnlockedCallback = onUnlocked;
            _isOpen = true;
            _openedFrame = Time.frameCount;
            _unlocking = false;
            _dropSfxPlayed = false;
            _unlockTimer = 0f;
            _autoUnlockDelay = 0f;
            _shakeTimer = 0f;
            _selectedWheel = 0;
            _hoveredWheel = -1;
            _hoveredDir = 0;
            _hoveredButton = false;
            _usingControllerFocus = ExpansionInputService.IsControllerActive();
            ExpansionInputService.ResetNavigationRepeat();

            if (_pivotTf != null)
            {
                _pivotTf.localPosition = _pivotRestLocalPos;
                _pivotTf.localRotation = _pivotRestLocalRot;
            }
            if (_lockBodyTf != null)
                _lockBodyTf.localPosition = _lockBodyRestLocalPos;
            if (_lockRingTf != null)
                _lockRingTf.localPosition = _lockRingRestLocalPos;

            // Always start cleanly at 0000 whenever opened
            for (int i = 0; i < 4; i++)
            {
                _digits[i] = 0;
                _currentAngles[i] = DigitToAngleZ(i, 0);
                ApplyWheelAngle(i, _currentAngles[i]);
                if (_wheelArrowGroups[i] != null)
                    _wheelArrowGroups[i].SetActive(true);
            }
            UpdateArrowHighlights(-1, 0);

            _stageRoot.SetActive(true);
            Physics.SyncTransforms();

            NativeBlueprintUi.SetModalOwner(ModalOwnerKey, true, blockTabMenu: true);
            CursorArbitrator.SetModalCursorIndex(CursorArbitrator.CursorMenuArrow);

            ExpansionAudioService.PlayOneShot2D("Pickup&Clicks84 - DeepKnock", 0.42f, 1.08f, MixerBus.Gameplay);
            return true;
        }

        public void Close(bool restoreCursor = true)
        {
            if (!_isOpen) return;
            _isOpen = false;
            _unlocking = false;
            _dropSfxPlayed = false;
            _unlockTimer = 0f;
            _autoUnlockDelay = 0f;
            _shakeTimer = 0f;
            _hoveredWheel = -1;
            _hoveredDir = 0;
            _hoveredButton = false;

            if (_stageRoot != null)
                _stageRoot.SetActive(false);

            if (restoreCursor)
                NativeBlueprintUi.SetModalOwner(ModalOwnerKey, false);
        }

#if DEBUG
        /// <summary>Debug/verification helper: sets the 4 padlock wheels directly and auto-triggers unlock if valid.</summary>
        internal void DebugSetDigits(int a, int b, int c, int d, bool submit = false)
        {
            _digits[0] = ((a % 10) + 10) % 10;
            _digits[1] = ((b % 10) + 10) % 10;
            _digits[2] = ((c % 10) + 10) % 10;
            _digits[3] = ((d % 10) + 10) % 10;
            for (int i = 0; i < 4; i++)
            {
                _currentAngles[i] = DigitToAngleZ(i, _digits[i]);
                ApplyWheelAngle(i, _currentAngles[i]);
            }
            if (_isOpen && !_unlocking)
            {
                if (IsCorrectCode())
                    BeginUnlockSequence();
                else if (submit)
                    TriggerWrongCodeRattle();
            }
        }

        /// <summary>Debug/verification helper: raycasts a normalized viewport point (0..1, 0..1) and optionally clicks it.</summary>
        internal string DebugPointerAt(float normX, float normY, bool click)
        {
            if (!_isOpen || _uiCam == null) return "closed";
            Vector3 screenPos = new Vector3(normX * Screen.width, normY * Screen.height, 0f);
            HitTestScreenPoint(screenPos, out int wheel, out int dir, out bool button, out bool body);
            if (click)
            {
                if (button) TrySubmitCode();
                else if (wheel >= 0 && dir != 0)
                {
                    _selectedWheel = wheel;
                    StepWheel(wheel, dir);
                }
                else if (!body) Close(restoreCursor: true);
            }
            return $"wheel={wheel},dir={dir},button={button},body={body},digits={_digits[0]}{_digits[1]}{_digits[2]}{_digits[3]},open={_isOpen}";
        }
#endif

        public void OnUpdate()
        {
            if (!_isOpen) return;

            if (GridManager.Instance == null || _stageRoot == null)
            {
                Close(restoreCursor: false);
                return;
            }

            float dt = Math.Min(Time.unscaledDeltaTime, 0.05f);

            // 1. Animate 3D wheel rotation smoothly toward target digits
            for (int i = 0; i < 4; i++)
            {
                float target = DigitToAngleZ(i, _digits[i]);
                float cur = _currentAngles[i];
                float diff = Mathf.DeltaAngle(cur, target);
                if (Mathf.Abs(diff) > 0.05f)
                {
                    float step = Mathf.Sign(diff) * Mathf.Min(Mathf.Abs(diff), 360f * dt);
                    _currentAngles[i] = cur + step;
                    ApplyWheelAngle(i, _currentAngles[i]);
                }
            }

            // 2. Animate wrong-code rattle
            if (_shakeTimer > 0f && _lockBodyTf != null)
            {
                _shakeTimer = Mathf.Max(0f, _shakeTimer - dt);
                float t = _shakeTimer / 0.30f;
                float amp = 0.0085f * t;
                float offset = Mathf.Sin(t * Mathf.PI * 10f) * amp;
                _lockBodyTf.localPosition = _lockBodyRestLocalPos + new Vector3(offset, 0f, 0f);
                if (_shakeTimer <= 0f)
                    _lockBodyTf.localPosition = _lockBodyRestLocalPos;
            }

            // 2b. Brief settle beat once the final correct digit is dialed, then auto-unlock immediately
            if (_autoUnlockDelay > 0f && !_unlocking)
            {
                _autoUnlockDelay -= dt;
                if (_autoUnlockDelay <= 0f)
                    BeginUnlockSequence();
                return;
            }

            // 3. Animate Orchard-style shackle pop-open + gravity drop out of frame, then hand off to world drawer open
            if (_unlocking)
            {
                _unlockTimer += dt;

                // Phase A: Crisp vertical shackle pop-open along local -Z with subtle spring overshoot + body recoil (0.00..0.22s)
                float popU = Mathf.Clamp01(_unlockTimer / ShacklePopEnd);
                float x = popU - 1f;
                // Standard EaseOutBack (s = 1.2f): peaks ~1.05 then settles cleanly at 1.0
                float popCurve = popU < 1f ? (1f + 2.2f * x * x * x + 1.2f * x * x) : 1f;
                if (_lockRingTf != null)
                {
                    _lockRingTf.localPosition = _lockRingRestLocalPos + new Vector3(0f, 0f, ShacklePopLiftZ * popCurve);
                }
                if (_lockBodyTf != null)
                {
                    // Subtle downward spring recoil on the lock body (+Z is DOWN) that settles back cleanly
                    float recoil = Mathf.Sin(popU * Mathf.PI) * (1f - popU) * 0.0055f;
                    _lockBodyTf.localPosition = _lockBodyRestLocalPos + new Vector3(0f, 0f, recoil);
                }

                // Phase C: Smooth gravity drop + gentle tilt completely off-screen (0.42..0.90s)
                if (_unlockTimer >= DropStartTime && _pivotTf != null)
                {
                    if (!_dropSfxPlayed)
                    {
                        _dropSfxPlayed = true;
                        ExpansionAudioService.PlayOneShot2D("Pickup&Clicks84 - DeepKnock", 0.50f, 0.90f, MixerBus.Gameplay);
                    }
                    float dropT = _unlockTimer - DropStartTime;
                    float fallDist = 0.5f * 12.0f * dropT * dropT;
                    float swayX = 0.06f * dropT;
                    _pivotTf.localPosition = _pivotRestLocalPos + new Vector3(swayX, -fallDist, 0.05f * dropT);
                    _pivotTf.localRotation = Quaternion.Euler(10f * dropT, 0f, -16f * dropT) * _pivotRestLocalRot;
                }

                if (_unlockTimer >= UnlockAnimDuration)
                {
                    var cb = _onUnlockedCallback;
                    _onUnlockedCallback = null;
                    Close(restoreCursor: true);
                    try { cb?.Invoke(); }
                    catch (Exception ex) { ExpansionCore.Log.Error($"[InterrogationPadlock] Unlock callback failed: {ex}"); }
                }
                return;
            }

            // Ignore input on the exact opening frame so the world click never bleeds through
            if (Time.frameCount <= _openedFrame + 1)
                return;

            // 4. Dismiss on Escape, Right-Click, or Controller Back
            if (ExpansionInputService.IsUiCancelDown())
            {
                Close(restoreCursor: true);
                return;
            }

            // 5. Controller & keyboard navigation + direct digit entry (0..9, arrows/WASD/D-pad/stick, Enter/Space/A)
            HandleKeyboardAndControllerInput();

            // 6. Raycast mouse pointer through /UI OVERLAY CAM directly against padlock Collider.Raycast
            HandlePointerInput();
        }

        private void HandleKeyboardAndControllerInput()
        {
            Vector2Int nav = ExpansionInputService.GetNavigationPulse(includeKeyboardArrows: true, includeWasd: true);
            if (nav != Vector2Int.zero)
            {
                _usingControllerFocus = true;
                if (nav.y > 0)
                    _selectedWheel = (_selectedWheel + 3) % 4;
                else if (nav.y < 0)
                    _selectedWheel = (_selectedWheel + 1) % 4;
                else if (nav.x > 0)
                    StepWheel(_selectedWheel, +1);
                else if (nav.x < 0)
                    StepWheel(_selectedWheel, -1);

                UpdateArrowHighlights(_selectedWheel, nav.x);
            }
            else if (ExpansionInputService.IsUiConfirmOrKeyboardEnterDown())
            {
                TrySubmitCode();
            }

            for (int d = 0; d <= 9; d++)
            {
                if (Input.GetKeyDown(KeyCode.Alpha0 + d) || Input.GetKeyDown(KeyCode.Keypad0 + d))
                {
                    SetWheelDigit(_selectedWheel, d);
                    _selectedWheel = (_selectedWheel + 1) % 4;
                    if (_usingControllerFocus)
                        UpdateArrowHighlights(_selectedWheel, 0);
                    break;
                }
            }
        }

        /// <summary>
        /// Zero-allocation direct Collider.Raycast hit test (avoids IL2CPP Physics.RaycastNonAlloc array marshaling).
        /// </summary>
        private void HitTestScreenPoint(Vector3 screenPos, out int wheelIndex, out int wheelDir, out bool hitButton, out bool hitBody)
        {
            wheelIndex = -1;
            wheelDir = 0;
            hitButton = false;
            hitBody = false;

            if (_uiCam == null) return;

            Ray ray = _uiCam.ScreenPointToRay(screenPos);
            float bestDist = float.MaxValue;

            // 1. Wheel left (<) and right (>) hitboxes take highest priority
            for (int w = 0; w < 4; w++)
            {
                var up = _upColliders[w];
                if (up != null && up.enabled && up.Raycast(ray, out RaycastHit upHit, 20f))
                {
                    hitBody = true;
                    if (upHit.distance < bestDist)
                    {
                        bestDist = upHit.distance;
                        wheelIndex = w;
                        wheelDir = +1;
                        hitButton = false;
                    }
                }

                var dn = _downColliders[w];
                if (dn != null && dn.enabled && dn.Raycast(ray, out RaycastHit dnHit, 20f))
                {
                    hitBody = true;
                    if (dnHit.distance < bestDist)
                    {
                        bestDist = dnHit.distance;
                        wheelIndex = w;
                        wheelDir = -1;
                        hitButton = false;
                    }
                }
            }

            // 2. Top shackle submit collider
            if (_buttonCollider != null && _buttonCollider.enabled && _buttonCollider.Raycast(ray, out RaycastHit btnHit, 20f))
            {
                hitBody = true;
                if (btnHit.distance < bestDist)
                {
                    bestDist = btnHit.distance;
                    hitButton = true;
                    wheelIndex = -1;
                    wheelDir = 0;
                }
            }

            // 3. Backing lock body hitbox (prevents clicks on blank metal from dismissing the padlock)
            if (!hitBody && _bodyCollider != null && _bodyCollider.enabled && _bodyCollider.Raycast(ray, out _, 20f))
                hitBody = true;
        }

        private void HandlePointerInput()
        {
            HitTestScreenPoint(Input.mousePosition, out int newHoverWheel, out int newHoverDir, out bool newHoverButton, out bool hitPadlockAnywhere);

            if (ExpansionInputService.DidMouseMoveThisFrame() && !ExpansionInputService.IsControllerActive())
                _usingControllerFocus = false;

            if (_usingControllerFocus)
            {
                if (_hoveredWheel != _selectedWheel || _hoveredDir != 0)
                {
                    _hoveredWheel = _selectedWheel;
                    _hoveredDir = 0;
                    UpdateArrowHighlights(_selectedWheel, 0);
                }
            }
            else if (newHoverWheel != _hoveredWheel || newHoverDir != _hoveredDir)
            {
                _hoveredWheel = newHoverWheel;
                _hoveredDir = newHoverDir;
                UpdateArrowHighlights(newHoverWheel, newHoverDir);
            }
            _hoveredButton = newHoverButton;

            bool interactiveHover = newHoverWheel >= 0 || newHoverButton;
            CursorArbitrator.SetModalCursorIndex(interactiveHover ? CursorArbitrator.CursorUiPointer : CursorArbitrator.CursorMenuArrow);

            // Scroll wheel spins hovered wheel smoothly
            float scroll = Input.mouseScrollDelta.y;
            if (newHoverWheel >= 0 && Mathf.Abs(scroll) > 0.05f)
            {
                _selectedWheel = newHoverWheel;
                StepWheel(newHoverWheel, scroll > 0f ? +1 : -1);
            }

            if (Input.GetMouseButtonDown(0))
            {
                if (newHoverButton)
                {
                    TrySubmitCode();
                }
                else if (newHoverWheel >= 0 && newHoverDir != 0)
                {
                    _selectedWheel = newHoverWheel;
                    StepWheel(newHoverWheel, newHoverDir);
                }
                else if (!hitPadlockAnywhere)
                {
                    // Click outside padlock margins dismisses cleanly (matching vanilla EXITCLICK)
                    Close(restoreCursor: true);
                }
            }
        }

        private void UpdateArrowHighlights(int hoveredWheel, int hoveredDir)
        {
            for (int w = 0; w < 4; w++)
            {
                bool wheelFocusedBoth = _usingControllerFocus && w == hoveredWheel && hoveredDir == 0;
                bool leftHot = wheelFocusedBoth || (w == hoveredWheel && hoveredDir < 0);
                bool rightHot = wheelFocusedBoth || (w == hoveredWheel && hoveredDir > 0);
                float hotScale = wheelFocusedBoth ? 1.24f : 1.32f;

                if (_leftArrowTf[w] != null)
                    _leftArrowTf[w].localScale = _leftArrowBaseScale[w] * (leftHot ? hotScale : 1.0f);
                if (_rightArrowTf[w] != null)
                    _rightArrowTf[w].localScale = _rightArrowBaseScale[w] * (rightHot ? hotScale : 1.0f);

                if (_leftArrowMat[w] != null)
                    SetArrowMaterialColor(_leftArrowMat[w], leftHot ? ArrowHoverColor : ArrowIdleColor);
                if (_rightArrowMat[w] != null)
                    SetArrowMaterialColor(_rightArrowMat[w], rightHot ? ArrowHoverColor : ArrowIdleColor);
            }
        }

        private static void SetArrowMaterialColor(Material mat, Color color)
        {
            if (mat == null) return;
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
            if (mat.HasProperty("_RendererColor")) mat.SetColor("_RendererColor", color);
        }

        private void StepWheel(int wheelIndex, int delta)
        {
            if (wheelIndex < 0 || wheelIndex >= 4 || _unlocking || _autoUnlockDelay > 0f) return;
            _digits[wheelIndex] = (_digits[wheelIndex] + delta + 10) % 10;
            ExpansionAudioService.PlayOneShot2D("Pickup&Clicks88 - Mono", 0.42f, 0.96f + wheelIndex * 0.03f, MixerBus.Gameplay);
            CheckAutoUnlock();
        }

        private void SetWheelDigit(int wheelIndex, int digit)
        {
            if (wheelIndex < 0 || wheelIndex >= 4 || _unlocking || _autoUnlockDelay > 0f) return;
            int clamped = ((digit % 10) + 10) % 10;
            if (_digits[wheelIndex] == clamped) return;
            _digits[wheelIndex] = clamped;
            ExpansionAudioService.PlayOneShot2D("Pickup&Clicks88 - Mono", 0.42f, 0.96f + wheelIndex * 0.03f, MixerBus.Gameplay);
            CheckAutoUnlock();
        }

        private bool IsCorrectCode()
        {
            // Baron Herbert S. Sinclair's planned interrogation date: November 6 (1106 MMDD or 0611 DDMM)
            bool matchMmdd = _digits[0] == 1 && _digits[1] == 1 && _digits[2] == 0 && _digits[3] == 6;
            bool matchDdmm = _digits[0] == 0 && _digits[1] == 6 && _digits[2] == 1 && _digits[3] == 1;
            return matchMmdd || matchDdmm;
        }

        private void CheckAutoUnlock()
        {
            if (!IsCorrectCode() || _unlocking || _autoUnlockDelay > 0f)
                return;

            // Hide arrows immediately and let the final wheel finish clicking into place (~0.16s), then auto-unlock!
            _autoUnlockDelay = 0.16f;
            for (int w = 0; w < 4; w++)
            {
                if (_wheelArrowGroups[w] != null)
                    _wheelArrowGroups[w].SetActive(false);
            }
            CursorArbitrator.SetModalCursorIndex(CursorArbitrator.CursorMenuArrow);
        }

        private void TrySubmitCode()
        {
            if (_unlocking || _autoUnlockDelay > 0f) return;
            if (IsCorrectCode())
                BeginUnlockSequence();
            else
                TriggerWrongCodeRattle();
        }

        private void BeginUnlockSequence()
        {
            if (_unlocking) return;
            _unlocking = true;
            _dropSfxPlayed = false;
            _unlockTimer = 0f;
            _autoUnlockDelay = 0f;
            for (int w = 0; w < 4; w++)
            {
                if (_wheelArrowGroups[w] != null)
                    _wheelArrowGroups[w].SetActive(false);
            }

            ExpansionSaveState.Current.InterrogationCabinetUnlocked = true;
            ExpansionSaveState.Save();

            ExpansionAudioService.PlayOneShot2D("DoorUnlock2", 0.68f, 1.04f, MixerBus.Gameplay);
#if DEBUG
            ExpansionCore.DebugInfo($"[InterrogationPadlock] Auto-unlocked with code {_digits[0]}{_digits[1]}{_digits[2]}{_digits[3]}!");
#endif
        }

        private void TriggerWrongCodeRattle()
        {
            _shakeTimer = 0.30f;
            ExpansionAudioService.PlayOneShot2D("Locker Try", 0.55f, 1.05f, MixerBus.Gameplay);
        }

        private static float DigitToAngleZ(int wheelIndex, int digit) => DigitZeroAnglesZ[wheelIndex] + digit * AngleStepPerDigit;

        private void ApplyWheelAngle(int wheelIndex, float zDeg)
        {
            var tf = _wheels[wheelIndex];
            if (tf == null) return;
            tf.localRotation = Quaternion.Euler(0f, 0f, zDeg);
        }

        private bool EnsureStageBuilt()
        {
            if (_stageRoot != null && _uiCam != null)
                return true;

            _uiCam = NativeBlueprintUi.UiCamera;
            if (_uiCam == null)
            {
                var uiCamGo = GameObject.Find("/UI OVERLAY CAM");
                if (uiCamGo != null) _uiCam = uiCamGo.GetComponent<Camera>();
            }
            if (_uiCam == null) return false;

            var srcOrchardLock = FindOrchardLockTemplate();
            if (srcOrchardLock == null)
            {
                ExpansionCore.Log.Warning("[InterrogationPadlock] Vanilla 'Orchard Lock' not found in scene.");
                return false;
            }

            _stageRoot = new GameObject("CotR_InterrogationPadlockStage");
            _stageRoot.layer = LayerUiDocs;
            _stageRoot.transform.SetParent(_uiCam.transform, false);
            _stageRoot.transform.localPosition = Vector3.zero;
            _stageRoot.transform.localRotation = Quaternion.identity;
            _stageRoot.transform.localScale = Vector3.one;

            // Dedicated Layer-28 lighting illuminating only our 3D padlock cleanly
            CreateStageLight(_stageRoot.transform, "PadlockKeyLight", new Vector3(0.45f, 0.45f, 0.35f), new Color(1.0f, 0.96f, 0.90f), 0.92f, 7f);
            CreateStageLight(_stageRoot.transform, "PadlockFillLight", new Vector3(-0.55f, -0.25f, 0.45f), new Color(0.84f, 0.90f, 1.0f), 0.32f, 7f);

            // Pivot centered in front of /UI OVERLAY CAM:
            // On Orchard Lock: local +Y is the front dial face, local -Z is UP (shackle), local +Z is DOWN (wheels A->D).
            var pivotGo = new GameObject("PadlockPivot");
            pivotGo.layer = LayerUiDocs;
            pivotGo.transform.SetParent(_stageRoot.transform, false);
            _pivotRestLocalPos = new Vector3(0f, -0.04f, 1.25f);
            _pivotRestLocalRot = Quaternion.LookRotation(new Vector3(0f, -1f, 0f), new Vector3(0f, 0f, -1f));
            pivotGo.transform.localPosition = _pivotRestLocalPos;
            pivotGo.transform.localRotation = _pivotRestLocalRot;
            pivotGo.transform.localScale = Vector3.one * 3.8f;
            _pivotTf = pivotGo.transform;

            var cloneGo = Object.Instantiate(srcOrchardLock, pivotGo.transform, false);
            cloneGo.name = "CotR_OrchardLockClone";
            cloneGo.SetActive(true);
            _lockRoot = cloneGo.transform;

            // Strip every vanilla PlayMakerFSM & Animator so our clone is 100% self-contained
            var fsms = cloneGo.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++)
                Object.DestroyImmediate(fsms[i]);

            _lockBodyTf = _lockRoot.Find("Lock");
            _lockRingTf = _lockRoot.Find("Lock Ring");

            // Center clone cleanly on Lock body
            Vector3 bodyOffset = _lockBodyTf != null ? _lockBodyTf.localPosition : new Vector3(-0.3895f, -0.3378f, -0.1279f);
            _lockRoot.localPosition = -bodyOffset;
            _lockRoot.localRotation = Quaternion.identity;
            _lockRoot.localScale = Vector3.one;

            _lockBodyRestLocalPos = _lockBodyTf != null ? _lockBodyTf.localPosition : Vector3.zero;
            _lockRingRestLocalPos = _lockRingTf != null ? _lockRingTf.localPosition : Vector3.zero;

            // Canonical layer & renderer reset across every child
            SetSubtreeLayersAndRenderers(cloneGo.transform);

            if (_lockBodyTf != null)
            {
                var selectorTf = _lockBodyTf.Find("Selector (orchard)");
                if (selectorTf != null) selectorTf.gameObject.SetActive(false);

                // Disable vanilla static-batched arrow graphics & paper-thin collider stubs
                var graphicsTf = _lockBodyTf.Find("Graphics");
                if (graphicsTf != null) graphicsTf.gameObject.SetActive(false);

                string[] vanillaStubs = { "A up", "A Down", "B up", "B Down", "C up", "C Down", "D up", "D Down", "Button" };
                for (int s = 0; s < vanillaStubs.Length; s++)
                {
                    var stub = _lockBodyTf.Find(vanillaStubs[s]);
                    if (stub != null) stub.gameObject.SetActive(false);
                }

                string[] wheelNames = { "Numbers A", "Numbers B", "Numbers C", "Numbers D" };
                float[] defaultWheelZ = { -0.0305f, -0.0040f, 0.0212f, 0.0474f };

                for (int i = 0; i < 4; i++)
                {
                    _wheels[i] = _lockBodyTf.Find(wheelNames[i]);
                    float wz = _wheels[i] != null ? _wheels[i].localPosition.z : defaultWheelZ[i];

                    // Build crisp double-sided inked < > side arrows directly on Lock face (Locker max Y = +0.00885)
                    var rowGroup = new GameObject($"CotR_WheelArrows_{i}");
                    rowGroup.layer = LayerUiDocs;
                    rowGroup.transform.SetParent(_lockBodyTf, false);
                    rowGroup.transform.localPosition = new Vector3(-0.0031f, 0.0128f, wz);
                    rowGroup.transform.localRotation = Quaternion.identity;
                    rowGroup.transform.localScale = Vector3.one;
                    _wheelArrowGroups[i] = rowGroup;

                    CreateSideArrow(rowGroup.transform, isLeft: true, i);
                    CreateSideArrow(rowGroup.transform, isLeft: false, i);

                    // Clean non-overlapping left (<, -1) and right (>, +1) hitboxes spanning the wheel half + flanking arrow
                    // On Lock: local +X is screen LEFT, local -X is screen RIGHT; wheel center X = -0.0031.
                    _downColliders[i] = CreateLocalBoxHitbox(_lockBodyTf, $"PadlockWheelLeft_{i}", new Vector3(0.022f, 0.014f, wz), new Vector3(0.048f, 0.034f, 0.023f));
                    _upColliders[i] = CreateLocalBoxHitbox(_lockBodyTf, $"PadlockWheelRight_{i}", new Vector3(-0.028f, 0.014f, wz), new Vector3(0.048f, 0.034f, 0.023f));
                }

                // Shackle pull-to-test hitbox covering the curved top shackle (Lock body top is z = -0.0625)
                _buttonCollider = CreateLocalBoxHitbox(_lockBodyTf, "PadlockShackleHitbox", new Vector3(-0.003f, 0.002f, -0.106f), new Vector3(0.125f, 0.060f, 0.088f));

                // Backing lock body collider so clicking blank metal on the padlock never dismisses the overlay
                _bodyCollider = CreateLocalBoxHitbox(_lockBodyTf, "PadlockBodyHitbox", new Vector3(0f, -0.005f, 0.014f), new Vector3(0.140f, 0.055f, 0.165f));
            }

            _stageRoot.SetActive(false);
            return true;
        }

        private void CreateSideArrow(Transform rowParent, bool isLeft, int wheelIndex)
        {
            if (_arrowTriangleMesh == null)
                _arrowTriangleMesh = BuildArrowTriangleMesh();

            Shader unlitSh = Shader.Find("Unlit/Color") ?? Shader.Find("Sprites/Default");
            if (_arrowOutlineMat == null)
            {
                _arrowOutlineMat = new Material(unlitSh) { hideFlags = HideFlags.DontUnloadUnusedAsset };
                SetArrowMaterialColor(_arrowOutlineMat, ArrowOutlineColor);
            }

            // In Lock space: +X is screen LEFT, -X is screen RIGHT, +Y faces camera, -Z is UP.
            // Wheel window half-width is ~0.021m; place flanking arrows at +/-0.031m on brushed metal face.
            var rootGo = new GameObject(isLeft ? $"CotR_ArrowLeft_{wheelIndex}" : $"CotR_ArrowRight_{wheelIndex}");
            rootGo.layer = LayerUiDocs;
            rootGo.transform.SetParent(rowParent, false);
            rootGo.transform.localPosition = new Vector3(isLeft ? 0.031f : -0.031f, 0f, 0f);
            rootGo.transform.localRotation = isLeft ? Quaternion.identity : Quaternion.Euler(0f, 180f, 0f);
            rootGo.transform.localScale = Vector3.one;

            // Bold hand-inked outline backing triangle
            var outGo = new GameObject("Outline");
            outGo.layer = LayerNoLight;
            outGo.transform.SetParent(rootGo.transform, false);
            outGo.transform.localPosition = new Vector3(0f, -0.0006f, 0f);
            outGo.transform.localRotation = Quaternion.identity;
            outGo.transform.localScale = new Vector3(1.38f, 1f, 1.38f);
            AttachArrowRenderer(outGo, _arrowTriangleMesh, _arrowOutlineMat);

            // Crisp unlit foreground triangle (highlights on hover)
            var fillGo = new GameObject("Fill");
            fillGo.layer = LayerUiDocs;
            fillGo.transform.SetParent(rootGo.transform, false);
            fillGo.transform.localPosition = Vector3.zero;
            fillGo.transform.localRotation = Quaternion.identity;
            fillGo.transform.localScale = Vector3.one;

            var fillMat = new Material(unlitSh) { hideFlags = HideFlags.DontUnloadUnusedAsset };
            SetArrowMaterialColor(fillMat, ArrowIdleColor);
            AttachArrowRenderer(fillGo, _arrowTriangleMesh, fillMat);

            if (isLeft)
            {
                _leftArrowTf[wheelIndex] = rootGo.transform;
                _leftArrowBaseScale[wheelIndex] = rootGo.transform.localScale;
                _leftArrowMat[wheelIndex] = fillMat;
            }
            else
            {
                _rightArrowTf[wheelIndex] = rootGo.transform;
                _rightArrowBaseScale[wheelIndex] = rootGo.transform.localScale;
                _rightArrowMat[wheelIndex] = fillMat;
            }
        }

        private static void AttachArrowRenderer(GameObject go, Mesh mesh, Material mat)
        {
            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.enabled = true;
            mr.lightProbeUsage = LightProbeUsage.Off;
            mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
        }

        private static Mesh BuildArrowTriangleMesh()
        {
            // Double-sided triangle in Lock's XZ plane pointing along +X (screen LEFT when unrotated).
            var m = new Mesh { name = "CotR_PadlockSideArrowTri" };
            m.hideFlags = HideFlags.DontUnloadUnusedAsset;
            m.vertices = new[]
            {
                new Vector3( 0.0052f, 0f,  0.0000f), // tip
                new Vector3(-0.0040f, 0f, -0.0052f), // top-back
                new Vector3(-0.0040f, 0f,  0.0052f), // bottom-back
            };
            m.triangles = new[] { 0, 1, 2, 0, 2, 1 };
            m.RecalculateNormals();
            m.RecalculateBounds();
            return m;
        }

        private static BoxCollider CreateLocalBoxHitbox(Transform parent, string name, Vector3 localCenter, Vector3 size)
        {
            var go = new GameObject(name);
            go.layer = LayerUiDocs;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localCenter;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;
            var box = go.AddComponent<BoxCollider>();
            box.center = Vector3.zero;
            box.size = size;
            box.isTrigger = true;
            return box;
        }

        private static GameObject FindOrchardLockTemplate()
        {
            var direct = GameObject.Find(OrchardLockPath);
            if (direct != null) return direct;

            // Inactive parent hierarchy fallback (one-shot on first padlock open per day)
            var terrain = GameObject.Find("/TERRAIN");
            if (terrain != null)
            {
                var rel = terrain.transform.Find("EAST SECTOR/_CAMPSITE/CAMPSITE SOUTH CULL/Orchard Gameplay/Orchard Gate/lock anchor (1)/Rotate Anchor/Orchard Lock");
                if (rel != null) return rel.gameObject;
            }

            var all = Resources.FindObjectsOfTypeAll<Transform>(); // perf-ok: one-shot cached per day
            for (int i = 0; i < all.Length; i++)
            {
                var tr = all[i];
                if (tr != null && string.Equals(tr.name, "Orchard Lock", StringComparison.Ordinal) && tr.Find("Lock") != null)
                    return tr.gameObject;
            }
            return null;
        }

        private static void SetSubtreeLayersAndRenderers(Transform root)
        {
            var transforms = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < transforms.Length; i++)
            {
                var tr = transforms[i];
                if (tr == null) continue;
                bool isOutline = tr.name != null && tr.name.StartsWith("OUT_", StringComparison.OrdinalIgnoreCase);
                tr.gameObject.layer = isOutline ? LayerNoLight : LayerUiDocs;
            }

            var renderers = root.GetComponentsInChildren<MeshRenderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var mr = renderers[i];
                if (mr == null) continue;
                mr.enabled = true;
                mr.lightProbeUsage = LightProbeUsage.Off;
                mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;
            }
        }

        private static void CreateStageLight(Transform parent, string name, Vector3 localPos, Color color, float intensity, float range)
        {
            var go = new GameObject(name);
            go.layer = LayerUiDocs;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            var l = go.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = color;
            l.intensity = intensity;
            l.range = range;
            l.shadows = LightShadows.None;
            l.cullingMask = 1 << LayerUiDocs;
        }
    }
}
