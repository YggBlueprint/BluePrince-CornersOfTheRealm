using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BluePrinceFramework.Interaction;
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
    public sealed class BlueprintActionButton
    {
        public string Label;
        public bool Primary;
        public bool Enabled = true;
        public Action OnClick;
    }

    /// <summary>
    /// Native Blue Prince uGUI / `/UI OVERLAY CAM` UI toolkit:
    /// - ZERO Unity IMGUI (`OnGUI`) calls anywhere.
    /// - Renders overlays strictly above ALL game cameras (`UI OVERLAY CAM`, Layer 13 HUD/Blueprint
    ///   foreground `DEN` / `OUTER ROOM` / `PERMANENT ADDITIONS`, `Map Camera`, `DRAFT CAM`) using
    ///   a dedicated `Canvas` (`RenderMode.ScreenSpaceOverlay`, `sortingOrder = 500`) + `RawImage` +
    ///   `TextMeshProUGUI` powered by Blue Prince's live loaded `VersicaSerif SDF` & `Hand Script BOLD`.
    /// - Models the Sigil Inspect Overlay directly after Blue Prince's native `ROYAL SCEPTER`
    ///   (`TEXT/INVENTORY INSPECT`): dark ~86% scrim, zero chunky box, large dramatic Realm Emblem on
    ///   the left, floating poetic serif/script typography on the right, and crisp thin-white-bordered
    ///   dark `CONFIRM` / `ATTUNE` / `RELEASE` buttons.
    /// - Uses `RectTransformUtility.RectangleContainsScreenPoint` for 100% reliable pointer hit-testing
    ///   without depending on a uGUI `EventSystem`.
    /// </summary>
    public static partial class NativeBlueprintUi
    {
        private const string UiOverlayCamPath = "/UI OVERLAY CAM";
        private const string BlueprintMenuPath = "/UI OVERLAY CAM/MENU/Blue Print ";

        private sealed class UiButtonBinding
        {
            public RectTransform Rect;
            public RawImage BgImage;
            public TextMeshProUGUI LabelTmp;
            public Texture2D NormalTex;
            public Texture2D HoverTex;
            public Texture2D SelectedTex;
            public Texture2D DisabledTex;
            public bool Enabled;
            public bool Selected;
            public Action OnClick;
            public Action<bool> OnHoverChanged;
        }

        // Cached scene references (reset on new day)
        private static Camera _uiCam;
        private static Camera _uiLayer13Cam;
        private static GameObject _blueprintMenuGo;
        private static GameObject _sigilsContainerGo;
        private static int _uiLayer = 5;
        private static float _nextLookupTime;

        // Topmost ScreenSpaceOverlay Canvas (strictly above Layer 13 & all cameras!)
        private static GameObject _canvasGo;
        private static Canvas _canvas;
        private static RectTransform _canvasRect;

        // Discovered native TMP SDF fonts + clean white-face materials (DontUnloadUnusedAsset)
        private static bool _fontsLookedUp;
        private static TMP_FontAsset _fontSerif;
        private static TMP_FontAsset _fontProse;
        private static TMP_FontAsset _fontScript;
        private static TMP_FontAsset _fontBrushScript;
        private static TMP_FontAsset _fontArchitect;
        private static TMP_FontAsset _fontCharcuterie;
        private static TMP_FontAsset _fontModern1820;
        private static TMP_FontAsset _fontFallback;
        private static Material _matFontSerif;
        private static Material _matFontProse;
        private static Material _matFontScript;
        private static Material _matFontBrushScript;
        private static Material _matFontArchitect;
        private static Material _matFontCharcuterie;
        private static Material _matFontModern1820;

        // Shared modal & FPS lock coordination
        private static readonly HashSet<string> _modalOwners = new HashSet<string>(StringComparer.Ordinal);
        private static bool _pausedFps;
        private static FirstPersonController _cachedFps;
        private static CursorLockMode _savedCursorLock = CursorLockMode.Locked;
        private static bool _savedCursorVisible;

        // Centralized reference-counted lock for vanilla Tab (/UI OVERLAY CAM/MENU) & Escape (/UI OVERLAY CAM/Escape Menu (Esc Press)) FSMs
        private static readonly HashSet<string> _escapeMenuLockOwners = new HashSet<string>(StringComparer.Ordinal);
        private static readonly HashSet<string> _tabMenuLockOwners = new HashSet<string>(StringComparer.Ordinal);
        private static readonly HashSet<string> _blueprintMenuPauseOwners = new HashSet<string>(StringComparer.Ordinal);
        private static PlayMakerFSM _vanillaTabMenuFsm;
        private static PlayMakerFSM _vanillaEscapeMenuFsm;
        private static bool _disabledVanillaTabMenu;
        private static bool _disabledVanillaEscapeMenu;
        private static bool _pausedBlueprintMenu;
        private static int _tabMenuReenableAfterFrame = -1;
        private static int _escapeMenuReenableAfterFrame = -1;
        private static int _blueprintMenuResumeAfterFrame = -1;

        private static float _nextAutoCloseBpAt;

        // Camera-mounted Layer-10 (Clickable) raycast shield preventing world PlayMaker `MousePickEvent`
        // objects (such as Entrance Hall `ENTRANCE TIP - doc`) from receiving hover/click events behind
        // open ScreenSpaceOverlay modals, held for 2 extra frames after dismissal to absorb click-through.
        private static GameObject _worldClickShieldGo;
        private static int _worldClickShieldHoldUntilFrame = -1;
        private static int _lastModalClosedFrame = -1;

        public static bool WasModalClosedRecently => Time.frameCount <= _lastModalClosedFrame + 2;

        // Active modal container on the topmost Canvas
        private static GameObject _activeModalRoot;
        private static RectTransform _activeContentRect;
        private static string _activeModalOwnerKey;
        private static bool _activeModalCloseWhenBlueprintCloses;
        private static Action _activeModalOnClose;
        private static int _activeModalOpenedFrame = -1;
        private static readonly List<UiButtonBinding> _activeButtons = new List<UiButtonBinding>();
        private static UiButtonBinding _hoveredButton;
        private static int _focusedButtonIndex = -1;
        private static bool _modalUsingControllerFocus;
        private static int _moraJaiControllerCornerCursor;

        // Unused legacy hover tooltip slot (intentionally kept empty — zero hover tooltip boxes)
        private static GameObject _tooltipRoot;

        // Topmost Blueprint Map-Targeting Banner (for Nuance Paraglider)
        private static GameObject _topBannerRoot;
        private static TextMeshProUGUI _topBannerTmp;

        // Optional Reddington watercolor thumbnail during Nuance Paraglider Map Targeting (Green Mora-Jai active!)
        private static GameObject _reddingtonThumbRoot;
        private static RectTransform _reddingtonThumbRect;
        private static RawImage _reddingtonThumbImg;
        private static Texture2D _texReddingtonThumb;
        private static Action _reddingtonThumbOnClick;

        // Custom 2D memento art cursors during Blueprint Map Targeting (Nuance Paraglider & Corarica Scroll)
        // Exact verified center of the central brass medallion circle in nuance.png (512x512): (284, 279) top-down
        private const float ParagliderCursorSize = 96f;
        private static readonly Vector2 ParagliderCirclePivot = new Vector2(284f / 512f, (512f - 279f) / 512f);
        // Exact verified center of the orange snowflake wax seal in corarica.png (512x512): (250, 244) top-down
        private const float CoraricaCursorSize = 104f;
        private static readonly Vector2 CoraricaSealPivot = new Vector2(250f / 512f, (512f - 244f) / 512f);
        private static GameObject _paragliderCursorRoot;
        private static RectTransform _paragliderCursorRect;
        private static RawImage _paragliderCursorImg;
        private static bool _paragliderCursorActive;

        // First-person Option B Shoulder-Swept Paraglider Wings overlay (renders beneath CotR_ScreenCurtain!)
        private static readonly Vector2 ParagliderWingSize = new Vector2(820f, 1093f);
        private static readonly Vector2 ParagliderWingPivot = new Vector2(0.66f, 0.10f);
        private static readonly Vector2 ParagliderLeftWingOpenPos = new Vector2(-584f, -464f);
        private static readonly Vector2 ParagliderRightWingOpenPos = new Vector2(584f, -464f);
        private static Texture2D _texParagliderWingLeft;
        private static GameObject _paragliderWingsRoot;
        private static RectTransform _paragliderLeftWingRect;
        private static RectTransform _paragliderRightWingRect;
        private static RawImage _paragliderLeftWingImg;
        private static RawImage _paragliderRightWingImg;

        // Topmost 2D Upright Sigil Strip Indicators (aligned cleanly from live rendered bounds!)
        private sealed class SigilIndicatorSlot
        {
            public GameObject Root;
            public RectTransform Rect;
            public GameObject AttunedBar;
            public RectTransform BarFillRect;
            public RawImage BarFillImg;
            public RawImage PipImg;
            public GameObject HoverFrameGo;
            public RectTransform HoverFrameRect;
            public RawImage[] MoraJaiPips;
        }
        private static readonly List<SigilIndicatorSlot> _sigilIndicators = new List<SigilIndicatorSlot>();

        // Topmost Expansion Permanent Unlock Blueprint Icons (smaller icons to the left of the Sigils row)
        private sealed class PermUnlockIconSlot
        {
            public GameObject Root;
            public RectTransform Rect;
            public RawImage Img;
        }
        private static readonly List<PermUnlockIconSlot> _permUnlockIcons = new List<PermUnlockIconSlot>();
        private static PermUnlockIconSlot _mountHollyCrestIcon;
        private static readonly Dictionary<string, Texture2D> _permUnlockTexCache = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);

        // Topmost Permanent Unlock Cinematic Overlay (renders above CotR_ScreenCurtain during unlock fanfare)
        private static GameObject _permUnlockBannerGo;
        private static CanvasGroup _permUnlockBannerCg;

        // Live Analog Watch Hands & Sacred Hour (1:30 PM) Easter Egg on Eraja's pocket watch inspect modal
        private const float ErajaDialCenterOffsetNormX = 0.083173f;
        private const float ErajaDialCenterOffsetNormY = 0.021347f;
        private const float ErajaDialPlanePhiDeg = -78.4260f;
        private const float ErajaDialPlaneScaleX = 0.412481f;
        private const float ErajaDialPlaneScaleY = 0.335612f;
        private const float ErajaDialPlanePsiDeg = 93.2151f;
        private const float ErajaKeyGlintOffsetNormX = -0.21875f;  // (144 / 512) - 0.5
        private const float ErajaKeyGlintOffsetNormY = -0.15625f;  // 0.5 - (336 / 512)
        private const float ErajaSacredStartMinutes = 330.0f;      // 1:30 PM (8:00 AM + 330 min)
        private const float ErajaSacredEndMinutes = 360.0f;        // 2:00 PM
        private const float ErajaFlipDuration = 0.38f;
        private static readonly World.LayeredSfxLayer[] ErajaSacredHourStrikeLayers =
        {
            new World.LayeredSfxLayer("Winding_Dial_3", startTime: 0.00f, endTime: 1.35f, clipOffset: 0.0f, peakVolume: 0.42f, fadeIn: 0.02f, fadeOut: 0.35f, pitchStart: 1.12f),
            new World.LayeredSfxLayer("key chime III",  startTime: 0.04f, endTime: 3.40f, clipOffset: 0.0f, peakVolume: 0.36f, fadeIn: 0.08f, fadeOut: 1.85f, pitchStart: 1.04f),
        };
        private static RectTransform _erajaEmblemRect;
        private static RectTransform _erajaHourHandRect;
        private static RectTransform _erajaMinHandRect;
        private static RectTransform _erajaHourShadowRect;
        private static RectTransform _erajaMinShadowRect;
        private static RawImage _erajaMoonGlowImg;
        private static RawImage _erajaKeyGlintImg;
        private static RectTransform _erajaKeyGlintRect;
        private static Vector2 _erajaKeyGlintBasePos;
        private static GameObject _erajaDustCoverGo;
        private static RectTransform _erajaDustCoverRect;
        private static GameObject _erajaKeyCaretGo;
        private static RectTransform _erajaKeyCaretRect;
        private static bool _erajaKeyControllerFocused;
        private static float _erajaLastClockMinutes = -1f;
        private static float _erajaPrevObservedMinutes = -1f;
        private static float _erajaSacredGlowAlpha;
        private static float _erajaStrikePulse;
        private static float _erajaPendingBellTimer = -1f;
        private static bool _erajaSacredActive;
        private static bool _erajaCoverOpen;
        private static float _erajaFlipProgress;
        private static bool _erajaWatchHovered;
        private static bool _erajaStartedSacredAmbience;

        // Interactive Mora-Jai Charm corner panes (clicking multi-colored corners cycles room colors live)
        private static RawImage _moraJaiEmblemImg;
        private static RectTransform _moraJaiEmblemRect;
        private static UiButtonBinding _moraJaiInvokeBtn;
        private static TextMeshProUGUI _moraJaiFooterTmp;
        private static CanvasGroup _moraJaiRightColumnCg;
        private static GameObject _moraJaiCornerCaretGo;
        private static RectTransform _moraJaiCornerCaretRect;
        private static GameObject _moraJaiChangeColorPromptGo;
        private static Image _moraJaiChangeColorBtnImg;
        private static TextMeshProUGUI _moraJaiChangeColorFallbackTmp;
        private static int _moraJaiPromptCachedControllerState = -1;
        private static int _moraJaiHoveredCorner = -1;
        private static bool _moraJaiInteractive;

        // Mora-Jai Charm opening-box animation sequence (crack open + colored glow + auto-close Blueprint)
        private const float MoraJaiOpenAnticipationDur = 0.14f;
        private const float MoraJaiOpenLiftEnd = 0.86f;
        private const float MoraJaiOpenOutcomeAt = 0.22f;
        private const float MoraJaiOpenFadeStart = 1.48f;
        private const float MoraJaiOpenTotalDur = 1.92f;
        private static bool _moraJaiOpeningActive;
        private static float _moraJaiOpenElapsed;
        private static bool _moraJaiOutcomeFired;
        private static bool _moraJaiBlueprintCloseSent;
        private static MoraJaiColor _moraJaiOpenColor = MoraJaiColor.None;
        private static Color _moraJaiGlowOuterColor = Color.white;
        private static Color _moraJaiGlowCoreColor = Color.white;
        private static Action _moraJaiPendingOutcomeCallback;
        private static CanvasGroup _moraJaiModalCg;
        private static GameObject _moraJaiOpenRigGo;
        private static RectTransform _moraJaiBaseRect;
        private static RectTransform _moraJaiHingeOuterRect;
        private static RectTransform _moraJaiHingeInnerRect;
        private static RectTransform _moraJaiHaloRect;
        private static RawImage _moraJaiHaloImg;
        private static RawImage _moraJaiSeamGlowImg;
        private static RawImage _moraJaiSeamCoreImg;
        private static RawImage _moraJaiFrontSpillImg;
        private static float _moraJaiRigScale = 1f;

        // Topmost Dovecote-style Draft Card Action Icons (used by Fenn Aries Evidence Folder — zero popups/hotkeys!)
        private sealed class DraftIconSlot
        {
            public GameObject Root;
            public RectTransform Rect;
            public RawImage Img;
            public RawImage CardShadowImg;
            public RawImage CardImg;
            public RectTransform CardRect;
            public RawImage FrontImg;
            public GameObject LabelRoot;
            public RectTransform LabelRect;
            public TextMeshProUGUI LabelHeaderShadowTmp;
            public TextMeshProUGUI LabelHeaderTmp;
            public TextMeshProUGUI LabelSubShadowTmp;
            public TextMeshProUGUI LabelSubTmp;
            public Collider SuppressColliderOnHover;
            public float BaseLabelOffsetX = 114f;
            public GameObject FocusCaretGo;
            public RectTransform FocusCaretRect;
            public GameObject CardTabProxyGo;
            public Il2CppBluePrince.Inputs.ControllerSelectable CardTabSelectable;
            public GameObject AbilityProxyGo;
            public Il2CppBluePrince.Inputs.ControllerSelectable AbilitySelectable;
            public Vector2 LastScreenPosPx;
            public bool LastSealedState;
            public Color BaseTint = Color.white;
            public bool Enabled = true;
            public string HoverTitle;
            public string HoverSub;
            public Action OnClick;
        }
        private static readonly List<DraftIconSlot> _draftIcons = new List<DraftIconSlot>();
        private static Camera _cachedDraftCam;
        private static Transform _cachedDraftUiTf;
        private static readonly Il2CppBluePrince.Inputs.ControllerSelectable[] _cachedDraftPlanSelectables =
            new Il2CppBluePrince.Inputs.ControllerSelectable[3];
        private static readonly bool[] _savedDraftPlanUseExplicit = new bool[3];
        private static readonly bool[] _hasSavedDraftPlanUseExplicit = new bool[3];
        private static float _cachedDraftCardDepth = 4.59f;
        private static float _cachedDraftAbilityDepth = 2.90f;
        private static int _hoveredDraftIconIdx = -1;
        private static int _ctrlFocusedDraftIconIdx = -1;
        private static int _pendingDraftCardFocusIdx = -1;
        private static int _pendingDraftCardFocusFrame = -1;
        private static Il2CppBluePrince.Inputs.ControllerSelector _suppressedDraftSelector;
        private static Il2CppBluePrince.Inputs.ControllerSelector _suppressedAbilitiesSelector;
        private static int _suppressDraftSelectorUntilFrame = -1;
        private static int _lastDraftAbilityNavSig = -1;
        private static Collider _suppressedDraftCollider;
        private static int _suppressDraftColliderUntilFrame = -1;
        private static float _suppressDraftColliderUntilTime = -1f;
        private static bool _waitForMouseReleaseToRestoreCollider;
        private static Texture2D _texFolderEmpty;
        private static Texture2D _texFolderSealed;
        private static Texture2D _texFolderSealedBack;
        private static Texture2D _texFolderSealedFront;
        private static Texture2D _texDownCaret;
        private static Texture2D _texAriesBack;
        private static Texture2D _texAriesFront;

        // Topmost Arch Aries Shop Loyalty Card HUD (bottom-center ONLY while an eligible store is open)
        private static GameObject _archAriesShopRoot;
        private static RectTransform _archAriesShopCardContainer;
        private static RawImage _archAriesShopGlowImg;
        private static RawImage _archAriesShopCardImg;
        private static Texture2D _texArchAriesGlow;
        private static int _archAriesShopShownPunches = -1;
        private static float _archAriesShopBounceTimer;

        // Topmost Screen Flash & Blackout Curtain RawImages
        private static GameObject _flashGo;
        private static RawImage _flashImg;
        private static float _flashTimer;
        private static float _flashDuration;
        private static Color _flashColor;
        private static GameObject _curtainGo;
        private static RawImage _curtainImg;

        // Topmost Bare Centered Display Banner (Cost/Tradeoff like "GAMBIT OF THE QUEEN" & Draft-Pool like Drafting Studio)
        private static GameObject _centerBannerGo;
        private static CanvasGroup _centerBannerCg;
        private static float _centerBannerElapsed;
        private static float _centerBannerHold;
        private const float CenterBannerFadeIn = 0.22f;
        private const float CenterBannerFadeOut = 0.58f;

        // Cached procedural UI textures (all HideFlags.DontUnloadUnusedAsset)
        private static bool _assetsReady;
        private static Texture2D _texWhite;
        private static Texture2D _texRoyalBtn;
        private static Texture2D _texRoyalBtnHover;
        private static Texture2D _texRoyalBtnSelected;
        private static Texture2D _texRoyalBtnDisabled;
        private static Texture2D _texCircleSdf;
        private static Texture2D _texUpArrowSdf;
        private static Texture2D _texDomeGlowSdf;
        private static Texture2D _texDomeSkySheenSdf;
        private static readonly Dictionary<RealmId, Texture2D> _realmEmblemCache = new Dictionary<RealmId, Texture2D>();

        public static bool HasActiveModal => _activeModalRoot != null || _modalOwners.Count > 0;

        public static bool HasActiveModalOtherThan(string ignoredOwnerKey)
        {
            if (_activeModalRoot != null) return true;
            if (_modalOwners.Count == 0) return false;
            if (!string.IsNullOrEmpty(ignoredOwnerKey) && _modalOwners.Contains(ignoredOwnerKey))
                return _modalOwners.Count > 1;
            return true;
        }
        public static bool IsMoraJaiOpeningActive => _moraJaiOpeningActive;
        public static bool IsAnyDraftIconHovered => _hoveredDraftIconIdx >= 0;
        public static Camera UiCamera => EnsureUiRefs() ? _uiCam : null;
        public static GameObject BlueprintMenuGo => EnsureUiRefs() ? _blueprintMenuGo : null;
        public static GameObject SigilsContainerGo => EnsureUiRefs() ? _sigilsContainerGo : null;
        public static int UiLayer => EnsureUiRefs() ? _uiLayer : 5;

        /// <summary>
        /// Resolves the exact UI Camera rendering a given Unity layer (distinguishing `/UI OVERLAY CAM`
        /// from `/__SYSTEM/HUD/UI OVERLAY CAM - on top Layer 13` so WorldToScreenPoint has zero parallax error).
        /// </summary>
        public static Camera GetCameraForLayer(int layer)
        {
            EnsureUiRefs();
            int mask = 1 << layer;

            if (_uiLayer13Cam == null)
            {
                var l13Go = GameObject.Find("/__SYSTEM/HUD/UI OVERLAY CAM - on top Layer 13");
                if (l13Go != null) _uiLayer13Cam = l13Go.GetComponent<Camera>();
            }

            if (layer == 13 && _uiLayer13Cam != null && _uiLayer13Cam.enabled && (_uiLayer13Cam.cullingMask & mask) != 0)
                return _uiLayer13Cam;
            if (_uiCam != null && _uiCam.enabled && (_uiCam.cullingMask & mask) != 0)
                return _uiCam;
            if (_uiLayer13Cam != null && _uiLayer13Cam.enabled && (_uiLayer13Cam.cullingMask & mask) != 0)
                return _uiLayer13Cam;

            var all = Camera.allCameras;
            for (int i = 0; i < all.Length; i++)
            {
                var c = all[i];
                if (c != null && c.enabled && (c.cullingMask & mask) != 0 &&
                    c.name.IndexOf("UI OVERLAY", StringComparison.OrdinalIgnoreCase) >= 0)
                    return c;
            }
            return _uiCam;
        }

        public static void ResetForNewDay()
        {
            CloseActiveModal();
            HideTooltip();
            HideTopBanner();
            HideReddingtonGlideThumbnail();
            HideParagliderMapCursor(restoreBlueprintPointer: false);
            HideParagliderWings();
            HideSigilIndicators();
            HidePermanentUnlockIcons();
            HidePermanentUnlockBanner();
            HideAllDraftIcons();
            HideArchAriesShopCard();
            HideCenterBanner();
            DestroyFlash();
            ReleaseAllModals();
            ClearAllWorldHoverCursors();
            ClearAllBlueprintHoverCursors(restoreBlueprintPointer: false);

            if (_canvasGo != null)
            {
                Object.Destroy(_canvasGo);
                _canvasGo = null;
                _canvas = null;
                _canvasRect = null;
                _tooltipRoot = null;
                _topBannerRoot = null;
                _reddingtonThumbRoot = null;
                _reddingtonThumbRect = null;
                _reddingtonThumbImg = null;
                _reddingtonThumbOnClick = null;
                _paragliderCursorRoot = null;
                _paragliderCursorRect = null;
                _paragliderCursorImg = null;
                _paragliderCursorActive = false;
                _paragliderWingsRoot = null;
                _paragliderLeftWingRect = null;
                _paragliderRightWingRect = null;
                _paragliderLeftWingImg = null;
                _paragliderRightWingImg = null;
                _sigilIndicators.Clear();
                _permUnlockIcons.Clear();
                _mountHollyCrestIcon = default;
                _permUnlockBannerGo = null;
                _permUnlockBannerCg = null;
                ClearErajaWatchRefs(fadeAmbience: false);
                ClearMoraJaiInspectRefs();
                _draftIcons.Clear();
                _cachedDraftCam = null;
                _cachedDraftUiTf = null;
                for (int i = 0; i < _cachedDraftPlanSelectables.Length; i++)
                {
                    _cachedDraftPlanSelectables[i] = null;
                    _savedDraftPlanUseExplicit[i] = false;
                    _hasSavedDraftPlanUseExplicit[i] = false;
                }
                _hoveredDraftIconIdx = -1;
                _ctrlFocusedDraftIconIdx = -1;
                _pendingDraftCardFocusIdx = -1;
                _pendingDraftCardFocusFrame = -1;
                _suppressedDraftSelector = null;
                _suppressedAbilitiesSelector = null;
                _suppressDraftSelectorUntilFrame = -1;
                _lastDraftAbilityNavSig = -1;
                RestoreSuppressedDraftCollider(forceImmediate: true);
                _archAriesShopRoot = null;
                _archAriesShopCardContainer = null;
                _archAriesShopGlowImg = null;
                _archAriesShopCardImg = null;
                _archAriesShopShownPunches = -1;
                _archAriesShopBounceTimer = 0f;
                _flashGo = null;
                _flashImg = null;
                _centerBannerGo = null;
                _centerBannerCg = null;
            }

            _uiCam = null;
            _uiLayer13Cam = null;
            _blueprintMenuGo = null;
            _sigilsContainerGo = null;
            _vanillaTabMenuFsm = null;
            _vanillaEscapeMenuFsm = null;
            _disabledVanillaTabMenu = false;
            _disabledVanillaEscapeMenu = false;
            _pausedBlueprintMenu = false;
            _tabMenuReenableAfterFrame = -1;
            _escapeMenuReenableAfterFrame = -1;
            _blueprintMenuResumeAfterFrame = -1;
            _escapeMenuLockOwners.Clear();
            _tabMenuLockOwners.Clear();
            _blueprintMenuPauseOwners.Clear();
            _cachedFps = null;
            if (_worldClickShieldGo != null)
            {
                Object.Destroy(_worldClickShieldGo);
                _worldClickShieldGo = null;
            }
            _worldClickShieldHoldUntilFrame = -1;
            _lastModalClosedFrame = -1;
            CursorArbitrator.Reset();
            _nextAutoCloseBpAt = 0f;
            _fontsLookedUp = false;
            _nextLookupTime = 0f;
            _bpVisibleCachedFrame = -1;
            _bpVisibleCachedValue = false;
        }

        private static int _bpVisibleCachedFrame = -1;
        private static bool _bpVisibleCachedValue;

        /// <summary>
        /// True ONLY when the Blueprint Menu (`Tab`) is genuinely slid onto screen in `UI OVERLAY CAM`.
        /// Critical: `/UI OVERLAY CAM/MENU/Blue Print ` stays `activeInHierarchy == true` off-screen at Y ≈ -1116
        /// during gameplay, so viewport bounds check is mandatory!
        /// Cached once per frame so 8+ modules querying visibility in OnUpdate share a single IL2CPP check.
        /// </summary>
        public static bool IsBlueprintMenuVisibleOnScreen()
        {
            int frame = Time.frameCount;
            if (frame == _bpVisibleCachedFrame) return _bpVisibleCachedValue;

            bool vis = false;
            if (EnsureUiRefs() && _uiCam != null && _blueprintMenuGo != null && _blueprintMenuGo.activeInHierarchy)
            {
                Transform anchor = (_sigilsContainerGo != null && _sigilsContainerGo.activeInHierarchy)
                    ? _sigilsContainerGo.transform
                    : _blueprintMenuGo.transform;

                Vector3 vp = _uiCam.WorldToViewportPoint(anchor.position);
                vis = vp.z > 0.1f && vp.x >= -0.25f && vp.x <= 1.25f && vp.y >= -0.25f && vp.y <= 1.25f;
            }

            _bpVisibleCachedFrame = frame;
            _bpVisibleCachedValue = vis;
            return vis;
        }

        public static void InvalidateBlueprintVisibilityCache()
        {
            _bpVisibleCachedFrame = -1;
        }

        public static void Tick()
        {
            if (GridManager.Instance == null)
            {
                if (_activeModalRoot != null) CloseActiveModal();
                HideTooltip();
                HideTopBanner();
                HideParagliderMapCursor(restoreBlueprintPointer: false);
                HideParagliderWings();
                HideArchAriesShopCard();
                HideCenterBanner();
                return;
            }

            TickFlash();
            TickCenterBanner();
            TickArchAriesShopCard();
            TickVanillaMenuLocks();
            TickWorldClickShield();

            if (_modalOwners.Count > 0)
            {
                // CRITICAL: Blue Prince's CustomCursorRenderer.LateUpdate() on `Brightness cam` locks the OS cursor
                // AND pins the rendered cursor to (960, 540) whenever CustomCursorRenderer.LockCursor == true!
                SetCustomCursorLock(false);
                if (Cursor.lockState != CursorLockMode.None)
                    Cursor.lockState = CursorLockMode.None;
                if (!Cursor.visible)
                    Cursor.visible = true;

                // Keep native unlocked UI cursor active if vanilla FSMs (e.g. Blueprint QuickUnfreeze) reset it
                var nc = CursorArbitrator.GetCachedNewCursorVar();
                if (nc != null && nc.Value != CursorArbitrator.ModalDesiredCursor)
                    nc.Value = CursorArbitrator.ModalDesiredCursor;

                bool isWorldModal = !(_activeModalRoot != null && _activeModalCloseWhenBlueprintCloses) && _blueprintMenuPauseOwners.Count == 0;
                if (isWorldModal)
                {
                    // Prevent vanilla QuickUnfreeze from re-enabling FPS movement/mouse-look behind an open world modal
                    var fps = FindFpsController();
                    if (fps != null && fps.enabled)
                    {
                        fps.m_MoveDir = Vector3.zero;
                        fps.enabled = false;
                        _pausedFps = true;
                    }

                    // Dismiss vanilla Blueprint Menu if opened (Tab/B) behind a world-triggered modal
                    if (IsBlueprintMenuVisibleOnScreen() && Time.unscaledTime >= _nextAutoCloseBpAt)
                    {
                        _nextAutoCloseBpAt = Time.unscaledTime + 0.25f;
                        CloseVanillaBlueprintMenu();
                    }
                }
            }

            if (_activeModalRoot != null && _activeModalCloseWhenBlueprintCloses && !_moraJaiOpeningActive && !IsBlueprintMenuVisibleOnScreen())
            {
                CloseActiveModal();
                return;
            }

            if (_activeModalRoot == null)
            {
                TickDraftIcons();
                return;
            }

            TickErajaWatchHands();

            if (_moraJaiOpeningActive)
            {
                if (Time.frameCount != _activeModalOpenedFrame && ExpansionInputService.IsUiCancelDown())
                {
                    FinishMoraJaiOpenSequenceImmediate();
                    return;
                }
                TickMoraJaiOpenSequence();
                return;
            }

            // Never allow the opening click or key press (from an earlier-priority module in the same Update)
            // to immediately dismiss the newly opened modal on the exact same frame!
            if (Time.frameCount == _activeModalOpenedFrame)
                return;

            if (ExpansionInputService.IsUiCancelDown())
            {
                CloseActiveModal();
                return;
            }

            UpdateCanvasPointerInteraction();
        }

        // --------------------------------------------------------------------
        // Native Cursor Arbitration (delegated to BluePrinceFramework.UI.CursorArbitrator)
        // --------------------------------------------------------------------
        public static void SetWorldHoverCursor(string ownerKey, bool hovering, int cursorIndex = 3)
            => CursorArbitrator.SetWorldHoverCursor(ownerKey, hovering, cursorIndex);

        private static void ClearAllWorldHoverCursors()
            => CursorArbitrator.ClearAllWorldHoverCursors();

        public static void SetBlueprintHoverCursor(string ownerKey, bool hovering)
            => CursorArbitrator.SetBlueprintHoverCursor(ownerKey, hovering);

        private static void ClearAllBlueprintHoverCursors(bool restoreBlueprintPointer = false)
            => CursorArbitrator.ClearAllBlueprintHoverCursors(restoreBlueprintPointer);

        internal static void SetGlobalCursorIndex(int cursorIndex)
            => CursorArbitrator.SetGlobalCursorIndex(cursorIndex);

        internal static void SetModalCursorIndex(int cursorIndex)
            => CursorArbitrator.SetModalCursorIndex(cursorIndex);

        internal static void ResetModalCursorIndex()
            => CursorArbitrator.ResetModalCursorIndex();

        internal static void SetCustomCursorLock(bool locked)
            => CursorArbitrator.SetCustomCursorLock(locked);

        private static FsmInt GetCachedNewCursorVar()
            => CursorArbitrator.GetCachedNewCursorVar();

        private static void ApplyCursorIndex(int cursorIndex)
            => CursorArbitrator.ApplyCursorIndex(cursorIndex);

        // --------------------------------------------------------------------
        // Centralized Vanilla Tab / Escape Menu Lock (Ref-Counted, 1-Frame Deferred Restore)
        // --------------------------------------------------------------------
        /// <summary>
        /// Acquires or releases a reference-counted lock disabling `/UI OVERLAY CAM/Escape Menu (Esc Press)`
        /// and/or `/UI OVERLAY CAM/MENU` (Tab) while an expansion pop-up, inspect card, showcase, drafting
        /// table, or cinematic is active. Re-enabling is deferred by 1 frame after the last owner releases
        /// so the closing `Esc` or `Tab` press never leaks into vanilla menus on the same frame.
        /// </summary>
        public static void SetVanillaMenuLock(
            string ownerKey,
            bool active,
            bool blockEscape = true,
            bool blockTab = true,
            bool pauseBlueprintMenu = false)
        {
            if (string.IsNullOrEmpty(ownerKey)) return;

            try
            {
                if (active)
                {
                    if (blockEscape)
                    {
                        _escapeMenuLockOwners.Add(ownerKey);
                        _escapeMenuReenableAfterFrame = -1;
                    }
                    if (blockTab)
                    {
                        _tabMenuLockOwners.Add(ownerKey);
                        _tabMenuReenableAfterFrame = -1;
                        if (IsBlueprintMenuVisibleOnScreen())
                            CloseVanillaBlueprintMenu();
                    }
                    if (pauseBlueprintMenu)
                    {
                        _blueprintMenuPauseOwners.Add(ownerKey);
                        _blueprintMenuResumeAfterFrame = -1;
                    }

                    EnsureVanillaMenuFsms();
                    if (_escapeMenuLockOwners.Count > 0 && _vanillaEscapeMenuFsm != null && _vanillaEscapeMenuFsm.enabled)
                    {
                        _vanillaEscapeMenuFsm.enabled = false;
                        _disabledVanillaEscapeMenu = true;
                    }
                    // Only disable /UI OVERLAY CAM/MENU once the Blueprint has actually finished sliding off-screen;
                    // disabling it on the same frame as CloseVanillaBlueprintMenu() freezes its FSM mid-close!
                    if (_tabMenuLockOwners.Count > 0 && !IsBlueprintMenuVisibleOnScreen() && _vanillaTabMenuFsm != null && _vanillaTabMenuFsm.enabled)
                    {
                        _vanillaTabMenuFsm.enabled = false;
                        _disabledVanillaTabMenu = true;
                    }
                    // For Blueprint-child overlays & map targeting: register a native BluePrince.UI.UIScreen
                    // (exact same mechanism as vanilla INVENTORY INSPECT). /UI OVERLAY CAM/MENU's "Check" state
                    // runs UIScreenActiveAction and bounces Tab/Esc/B right back to Menu State without ever
                    // disabling /UI OVERLAY CAM/MENU or Blue Print's ControllerSelector!
                    if (_blueprintMenuPauseOwners.Count > 0 && _tabMenuLockOwners.Count == 0 && IsBlueprintMenuVisibleOnScreen())
                    {
                        ControllerFocusBlocker.SetUiScreenOwner("NativeBlueprintUi.PauseBpMenu", true);
                        _pausedBlueprintMenu = true;
                    }
                }
                else
                {
                    if (_escapeMenuLockOwners.Remove(ownerKey) && _escapeMenuLockOwners.Count == 0 && _disabledVanillaEscapeMenu)
                        _escapeMenuReenableAfterFrame = Time.frameCount;

                    if (_tabMenuLockOwners.Remove(ownerKey) && _tabMenuLockOwners.Count == 0 && _disabledVanillaTabMenu)
                        _tabMenuReenableAfterFrame = Time.frameCount;

                    if (_blueprintMenuPauseOwners.Remove(ownerKey) && _blueprintMenuPauseOwners.Count == 0 && _pausedBlueprintMenu)
                        _blueprintMenuResumeAfterFrame = Time.frameCount;
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[NativeBlueprintUi] SetVanillaMenuLock('{ownerKey}', {active}) warning: {ex.Message}");
            }
        }

        private static void ResumeBlueprintMenuIfPaused()
        {
            if (!_pausedBlueprintMenu) return;
            _pausedBlueprintMenu = false;
            _blueprintMenuResumeAfterFrame = -1;

            try
            {
                ControllerFocusBlocker.SetUiScreenOwner("NativeBlueprintUi.PauseBpMenu", false);
                if (IsBlueprintMenuVisibleOnScreen())
                    ControllerFocusBlocker.ReapplySavedSelection(4);
            }
            catch { /* non-fatal */ }
        }

        private static void EnsureVanillaMenuFsms()
        {
            if (_vanillaTabMenuFsm != null && _vanillaEscapeMenuFsm != null) return;
            var uiCam = UiCamera;
            if (uiCam == null) return;

            if (_vanillaTabMenuFsm == null)
            {
                var tf = uiCam.transform.Find("MENU");
                if (tf != null) _vanillaTabMenuFsm = tf.GetComponent<PlayMakerFSM>();
            }
            if (_vanillaEscapeMenuFsm == null)
            {
                var tf = uiCam.transform.Find("Escape Menu (Esc Press)");
                if (tf != null) _vanillaEscapeMenuFsm = tf.GetComponent<PlayMakerFSM>();
            }
        }

        private static void TickVanillaMenuLocks()
        {
            int frame = Time.frameCount;

            if (_escapeMenuLockOwners.Count > 0)
            {
                if (_vanillaEscapeMenuFsm == null) EnsureVanillaMenuFsms();
                if (_vanillaEscapeMenuFsm != null && _vanillaEscapeMenuFsm.enabled)
                {
                    _vanillaEscapeMenuFsm.enabled = false;
                    _disabledVanillaEscapeMenu = true;
                }
            }
            else if (_disabledVanillaEscapeMenu && _escapeMenuReenableAfterFrame >= 0 && frame > _escapeMenuReenableAfterFrame)
            {
                if (_vanillaEscapeMenuFsm != null)
                    _vanillaEscapeMenuFsm.enabled = true;
                _disabledVanillaEscapeMenu = false;
                _escapeMenuReenableAfterFrame = -1;
            }

            if (_tabMenuLockOwners.Count > 0)
            {
                if (_vanillaTabMenuFsm == null) EnsureVanillaMenuFsms();
                if (!IsBlueprintMenuVisibleOnScreen() && _vanillaTabMenuFsm != null && _vanillaTabMenuFsm.enabled)
                {
                    _vanillaTabMenuFsm.enabled = false;
                    _disabledVanillaTabMenu = true;
                }
            }
            else if (_disabledVanillaTabMenu && _tabMenuReenableAfterFrame >= 0 && frame > _tabMenuReenableAfterFrame)
            {
                if (_vanillaTabMenuFsm != null)
                    _vanillaTabMenuFsm.enabled = true;
                _disabledVanillaTabMenu = false;
                _tabMenuReenableAfterFrame = -1;
            }

            if (_blueprintMenuPauseOwners.Count > 0 && _tabMenuLockOwners.Count == 0)
            {
                if (IsBlueprintMenuVisibleOnScreen() && !_pausedBlueprintMenu)
                {
                    ControllerFocusBlocker.SetUiScreenOwner("NativeBlueprintUi.PauseBpMenu", true);
                    _pausedBlueprintMenu = true;
                }
            }
            else if (_pausedBlueprintMenu && _blueprintMenuResumeAfterFrame >= 0 && frame > _blueprintMenuResumeAfterFrame)
            {
                ResumeBlueprintMenuIfPaused();
            }
        }

        private static void RestoreVanillaMenuLocksImmediate()
        {
            _escapeMenuLockOwners.Clear();
            _tabMenuLockOwners.Clear();
            _blueprintMenuPauseOwners.Clear();
            _escapeMenuReenableAfterFrame = -1;
            _tabMenuReenableAfterFrame = -1;
            _blueprintMenuResumeAfterFrame = -1;

            if (_disabledVanillaEscapeMenu && _vanillaEscapeMenuFsm != null)
                _vanillaEscapeMenuFsm.enabled = true;
            _disabledVanillaEscapeMenu = false;

            if (_disabledVanillaTabMenu && _vanillaTabMenuFsm != null)
                _vanillaTabMenuFsm.enabled = true;
            _disabledVanillaTabMenu = false;

            ResumeBlueprintMenuIfPaused();
        }

        // --------------------------------------------------------------------
        // Shared Modal Cursor / FPS Ownership
        // --------------------------------------------------------------------
        public static void SetModalOwner(string ownerKey, bool active, bool blockTabMenu = true)
        {
            if (string.IsNullOrEmpty(ownerKey)) return;

            int before = _modalOwners.Count;
            if (active) _modalOwners.Add(ownerKey);
            else _modalOwners.Remove(ownerKey);
            int after = _modalOwners.Count;

            if (active)
            {
                // Capture underlying Blueprint ControllerSelector selection BEFORE SetVanillaMenuLock sends
                // "deactivate" (State 11 disables Blue Print's ControllerSelector component immediately!).
                ControllerFocusBlocker.SetBlocked(ownerKey, true);
                SetVanillaMenuLock(ownerKey, true, blockEscape: true, blockTab: blockTabMenu, pauseBlueprintMenu: !blockTabMenu);
                ExpansionInputService.ResetNavigationRepeat();
            }
            else
            {
                SetVanillaMenuLock(ownerKey, false);
                ControllerFocusBlocker.SetBlocked(ownerKey, false);
            }

            if (before == 0 && after > 0)
            {
                ClearAllWorldHoverCursors();
                ClearAllBlueprintHoverCursors(restoreBlueprintPointer: false);
                _savedCursorLock = Cursor.lockState;
                _savedCursorVisible = Cursor.visible;

                var fps = FindFpsController();
                if (fps != null && fps.enabled)
                {
                    fps.m_MoveDir = Vector3.zero;
                    fps.enabled = false;
                    _pausedFps = true;
                }

                // Switch /Global Manager & CustomCursorRenderer from locked reticle (2/3) to unlocked UI cursor
                SetCustomCursorLock(false);
                ApplyCursorIndex(CursorArbitrator.ModalDesiredCursor);
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = !ExpansionInputService.IsControllerActive();

                // Immediately shield world Layer-10 PlayMaker MousePickEvent colliders behind non-Blueprint modals
                if (blockTabMenu)
                    SetWorldClickShieldActive(true);
            }
            else if (before > 0 && after == 0)
            {
                _lastModalClosedFrame = Time.frameCount;
                // Keep world click shield alive for 2 extra frames so the closing click never falls through
                // to underlying world MousePickEvent props (like Entrance Hall's `ENTRANCE TIP - doc`)!
                if (_worldClickShieldGo != null && _worldClickShieldGo.activeSelf)
                    _worldClickShieldHoldUntilFrame = Time.frameCount + 2;

                CursorArbitrator.ResetModalCursorIndex();
                if (_pausedFps)
                {
                    var fps = FindFpsController();
                    if (fps != null) fps.enabled = true;
                    _pausedFps = false;
                }

                if (!IsBlueprintMenuVisibleOnScreen() && !FennAriesEvidenceFolder.IsVanillaDraftActive())
                {
                    SetCustomCursorLock(true);
                    ApplyCursorIndex(2);
                    Cursor.lockState = CursorLockMode.Locked;
                    Cursor.visible = false;
                }
                else
                {
                    // Returning to Blueprint Menu or Drafting Desk: keep cursor unlocked & restore vanilla idle arrow (`1-CURSOR`)
                    SetCustomCursorLock(false);
                    ApplyCursorIndex(1);
                    Cursor.lockState = CursorLockMode.None;
                    Cursor.visible = !ExpansionInputService.IsControllerActive();
                }
            }
        }

        public static void ReleaseAllModals()
        {
            _modalOwners.Clear();
            ControllerFocusBlocker.ReleaseAll();
            CursorArbitrator.ResetModalCursorIndex();
            RestoreVanillaMenuLocksImmediate();
            if (_pausedFps)
            {
                var fps = FindFpsController();
                if (fps != null) fps.enabled = true;
                _pausedFps = false;
            }
            SetCustomCursorLock(!IsBlueprintMenuVisibleOnScreen());
            SetWorldClickShieldActive(false);
            _worldClickShieldHoldUntilFrame = -1;
        }

        private static void SetWorldClickShieldActive(bool active)
        {
            if (active)
            {
                var cam = ExpansionSceneCache.GetFirstPersonCamera();
                if (cam == null) return;

                if (_worldClickShieldGo == null)
                {
                    _worldClickShieldGo = new GameObject("CotR_ModalWorldClickShield");
                    _worldClickShieldGo.layer = 10; // Clickable — intercepts Layer-10 & Default-mask MousePickEvent raycasts
                    var bc = _worldClickShieldGo.AddComponent<BoxCollider>();
                    bc.size = new Vector3(4.0f, 4.0f, 0.04f);
                    bc.center = Vector3.zero;
                    bc.isTrigger = false;
                }

                if (_worldClickShieldGo.transform.parent != cam.transform)
                    _worldClickShieldGo.transform.SetParent(cam.transform, false);

                float dist = Mathf.Max(0.18f, cam.nearClipPlane + 0.10f);
                _worldClickShieldGo.transform.localPosition = new Vector3(0f, 0f, dist);
                _worldClickShieldGo.transform.localRotation = Quaternion.identity;
                _worldClickShieldGo.transform.localScale = Vector3.one;
                if (!_worldClickShieldGo.activeSelf)
                    _worldClickShieldGo.SetActive(true);
            }
            else
            {
                if (_worldClickShieldGo != null && _worldClickShieldGo.activeSelf)
                    _worldClickShieldGo.SetActive(false);
            }
        }

        private static void TickWorldClickShield()
        {
            bool wantForModal = _modalOwners.Count > 0 && !(_activeModalRoot != null && _activeModalCloseWhenBlueprintCloses) && _blueprintMenuPauseOwners.Count == 0;
            bool wantForHold = _worldClickShieldHoldUntilFrame >= 0 && Time.frameCount <= _worldClickShieldHoldUntilFrame;
            if (wantForModal)
            {
                _worldClickShieldHoldUntilFrame = -1;
                SetWorldClickShieldActive(true);
            }
            else if (wantForHold)
            {
                SetWorldClickShieldActive(true);
            }
            else
            {
                _worldClickShieldHoldUntilFrame = -1;
                SetWorldClickShieldActive(false);
            }
        }


        // --------------------------------------------------------------------
        // Internal Canvas Modal Setup & Pointer Hit-Testing
        // --------------------------------------------------------------------
        private static bool PrepareCanvasModal(string ownerKey, bool closeWhenBlueprintCloses, Action onClose, float scrimAlpha)
        {
            if (!EnsureCanvas()) return false;
            EnsureAssets();
            EnsureFonts();
            HideTooltip();

            string newOwnerKey = string.IsNullOrEmpty(ownerKey) ? "NativeBlueprintUi.Modal" : ownerKey;

            // Acquire new modal ownership BEFORE tearing down any existing modal so modal-to-modal transitions
            // (e.g. Dual Board Menu -> Red Chess List -> Trial Inspect -> Back) never drop _modalOwners to 0,
            // preventing cursor lock/center-warp and 1-frame FirstPersonController flicker.
            SetModalOwner(newOwnerKey, true, blockTabMenu: !closeWhenBlueprintCloses);

            if (_activeModalRoot != null)
            {
                if (string.Equals(_activeModalOwnerKey, newOwnerKey, StringComparison.Ordinal))
                    _activeModalOwnerKey = null;
                CloseActiveModal();
            }

            if (!closeWhenBlueprintCloses && IsBlueprintMenuVisibleOnScreen())
            {
                _nextAutoCloseBpAt = Time.unscaledTime + 0.25f;
                CloseVanillaBlueprintMenu();
            }

            _activeModalOwnerKey = newOwnerKey;
            _activeModalCloseWhenBlueprintCloses = closeWhenBlueprintCloses;
            _activeModalOnClose = onClose;
            _activeModalOpenedFrame = Time.frameCount;
            _focusedButtonIndex = -1;
            _modalUsingControllerFocus = ExpansionInputService.IsControllerActive();
            _moraJaiControllerCornerCursor = -1;
            _erajaKeyControllerFocused = false;
            ExpansionInputService.ResetNavigationRepeat();
            SetModalOwner(_activeModalOwnerKey, true, blockTabMenu: !closeWhenBlueprintCloses);

            _activeModalRoot = CreateUiObject("CotR_ModalRoot", _canvasRect);
            var rootRt = _activeModalRoot.GetComponent<RectTransform>();
            rootRt.anchorMin = Vector2.zero;
            rootRt.anchorMax = Vector2.one;
            rootRt.offsetMin = Vector2.zero;
            rootRt.offsetMax = Vector2.zero;

            // Full-screen dark scrim dimming EVERYTHING behind it (including Layer 13 DEN / OUTER ROOM / PERMANENT ADDITIONS!)
            CreateFullStretchRawImage("Scrim", rootRt, _texWhite, new Color(0.015f, 0.030f, 0.060f, scrimAlpha));
            return true;
        }

        private static void UpdateCanvasPointerInteraction()
        {
            Vector2 mouse = new Vector2(Input.mousePosition.x, Input.mousePosition.y);
            bool mouseMoved = ExpansionInputService.DidMouseMoveThisFrame();
            Vector2Int nav = ExpansionInputService.GetNavigationPulse(includeKeyboardArrows: true);

            if (nav != Vector2Int.zero)
                _modalUsingControllerFocus = true;
            else if (mouseMoved && !ExpansionInputService.IsControllerActive())
                _modalUsingControllerFocus = false;

            // Mouse hit-testing (always active when mouse is used, syncs focus on hover)
            UiButtonBinding mouseHitBtn = null;
            int mouseHitIdx = -1;
            for (int i = _activeButtons.Count - 1; i >= 0; i--)
            {
                var b = _activeButtons[i];
                if (b.Rect == null || !b.Rect.gameObject.activeInHierarchy) continue;
                if (RectTransformUtility.RectangleContainsScreenPoint(b.Rect, mouse, null))
                {
                    mouseHitBtn = b;
                    mouseHitIdx = i;
                    break;
                }
            }

            if (mouseMoved && mouseHitIdx >= 0)
            {
                _modalUsingControllerFocus = false;
                _focusedButtonIndex = mouseHitIdx;
                _erajaKeyControllerFocused = false;
            }

            // Eraja Sacred Hour (1:30-1:59 PM) controller selection between right-side REST button & left-side winding key
            bool erajaSacredNow = IsErajaSacredInteractive();
            bool consumedNavForEraja = false;
            if (!erajaSacredNow || !_modalUsingControllerFocus)
            {
                _erajaKeyControllerFocused = false;
            }
            else
            {
                bool hasEnabledBtn = HasAnyEnabledModalButton();
                if (!hasEnabledBtn)
                {
                    _erajaKeyControllerFocused = true;
                    _focusedButtonIndex = -1;
                    consumedNavForEraja = nav != Vector2Int.zero;
                }
                else if (!_erajaKeyControllerFocused && nav.x < 0)
                {
                    _erajaKeyControllerFocused = true;
                    _focusedButtonIndex = -1;
                    consumedNavForEraja = true;
                }
                else if (_erajaKeyControllerFocused && nav.x > 0)
                {
                    _erajaKeyControllerFocused = false;
                    _focusedButtonIndex = FindFirstSelectableButtonIndex();
                    consumedNavForEraja = true;
                }
                else if (_erajaKeyControllerFocused && nav != Vector2Int.zero)
                {
                    consumedNavForEraja = true;
                }
            }

            if (_modalUsingControllerFocus && !_erajaKeyControllerFocused && _activeButtons.Count > 0)
            {
                if (_focusedButtonIndex < 0 || _focusedButtonIndex >= _activeButtons.Count || !IsButtonSelectable(_activeButtons[_focusedButtonIndex]))
                    _focusedButtonIndex = FindFirstSelectableButtonIndex();

                if (!consumedNavForEraja && nav != Vector2Int.zero && _focusedButtonIndex >= 0)
                    _focusedButtonIndex = StepModalButtonFocus(_focusedButtonIndex, nav);
            }

            UiButtonBinding visualHoverBtn = _modalUsingControllerFocus
                ? (!_erajaKeyControllerFocused && _focusedButtonIndex >= 0 && _focusedButtonIndex < _activeButtons.Count ? _activeButtons[_focusedButtonIndex] : null)
                : mouseHitBtn;

            if (_hoveredButton != visualHoverBtn)
            {
                var prev = _hoveredButton;
                _hoveredButton = visualHoverBtn;
                if (prev != null) ApplyButtonVisual(prev, isHovered: false);
                if (_hoveredButton != null) ApplyButtonVisual(_hoveredButton, isHovered: true);
            }

            // Eraja Sacred Hour (1:30-1:59 PM) unlatched pocket-watch hover & click/controller flip interaction
            bool hoveringErajaWatch = false;
            if (mouseHitBtn == null && erajaSacredNow)
            {
                var watchTargetRt = (_erajaDustCoverGo != null && _erajaDustCoverGo.activeInHierarchy)
                    ? _erajaDustCoverRect
                    : _erajaEmblemRect;
                if (watchTargetRt != null && RectTransformUtility.RectangleContainsScreenPoint(watchTargetRt, mouse, null))
                    hoveringErajaWatch = true;
            }
            _erajaWatchHovered = hoveringErajaWatch || (_erajaKeyControllerFocused && _modalUsingControllerFocus);
            if (_erajaEmblemRect != null)
                UpdateErajaKeyCaretVisual();

            if (erajaSacredNow && (ExpansionInputService.IsUseItemDown() || ExpansionInputService.IsUseItem2Down()))
            {
                ToggleErajaSacredDustCover();
                UpdateErajaKeyCaretVisual();
                return;
            }

            // Mora-Jai Charm interactive corner panes (mouse hover + directional/LB/RB selection caret + [Y] Change Color prompt)
            int hitMoraJaiCorner = -1;
            int hoveredCycleCorner = -1;
            if (mouseHitBtn == null && _moraJaiInteractive && _moraJaiEmblemRect != null)
            {
                hitMoraJaiCorner = HitTestMoraJaiCorner(_moraJaiEmblemRect, mouse);
                if (hitMoraJaiCorner >= 0 && MoraJaiHouseManager.CanCycleUiCorner(hitMoraJaiCorner))
                    hoveredCycleCorner = hitMoraJaiCorner;
            }

            if (_moraJaiInteractive && _modalUsingControllerFocus)
            {
                if (_moraJaiControllerCornerCursor < 0 || !MoraJaiHouseManager.CanCycleUiCorner(_moraJaiControllerCornerCursor))
                    _moraJaiControllerCornerCursor = FindFirstCycleableMoraJaiCorner();

                if (_moraJaiControllerCornerCursor >= 0)
                {
                    if (ExpansionInputService.IsShoulderNextDown())
                        _moraJaiControllerCornerCursor = FindNextCycleableMoraJaiCorner(_moraJaiControllerCornerCursor, +1);
                    else if (ExpansionInputService.IsShoulderPrevDown())
                        _moraJaiControllerCornerCursor = FindNextCycleableMoraJaiCorner(_moraJaiControllerCornerCursor, -1);
                    else if (nav != Vector2Int.zero)
                        _moraJaiControllerCornerCursor = StepMoraJaiCornerCursor(_moraJaiControllerCornerCursor, nav);

                    if (hoveredCycleCorner < 0 && MoraJaiHouseManager.CanCycleUiCorner(_moraJaiControllerCornerCursor))
                        hoveredCycleCorner = _moraJaiControllerCornerCursor;

                    if (ExpansionInputService.IsUseItemDown() || ExpansionInputService.IsUseItem2Down())
                    {
                        HandleMoraJaiCornerClick(_moraJaiControllerCornerCursor);
                        UpdateMoraJaiControllerChrome();
                        return;
                    }
                }
            }

            if (_moraJaiInteractive)
                UpdateMoraJaiControllerChrome();

            if (hoveredCycleCorner != _moraJaiHoveredCorner)
            {
                _moraJaiHoveredCorner = hoveredCycleCorner;
                RefreshMoraJaiInspectVisuals(updateTextAndButton: false);
            }

            // Controller Confirm (A / Cross / Enter — never fires on Mouse0)
            if (ExpansionInputService.IsUiConfirmDown())
            {
                if (_erajaKeyControllerFocused && erajaSacredNow)
                {
                    ToggleErajaSacredDustCover();
                    UpdateErajaKeyCaretVisual();
                    return;
                }

                if (_activeButtons.Count > 0)
                {
                    int idx = _focusedButtonIndex >= 0 && _focusedButtonIndex < _activeButtons.Count
                        ? _focusedButtonIndex
                        : FindFirstSelectableButtonIndex();
                    if (idx >= 0 && idx < _activeButtons.Count && _activeButtons[idx].Enabled)
                    {
                        var cb = _activeButtons[idx].OnClick;
                        try { cb?.Invoke(); }
                        catch (Exception ex) { ExpansionCore.Log.Error($"[NativeBlueprintUi] Button callback error: {ex}"); }
                        return;
                    }
                    // Keep Mora-Jai inspect open while multi-colored corners can be tuned (Y changes color, B closes)
                    if (_moraJaiInteractive && HasAnyCycleableMoraJaiCorner())
                        return;
                    // No enabled action buttons (e.g. greyed-out REST/INVOKE) -> dismiss modal cleanly on Confirm
                    CloseActiveModal();
                    return;
                }

                if (_moraJaiInteractive && HasAnyCycleableMoraJaiCorner())
                    return;

                // Info-only inspect modal (e.g. Permanent Unlock / Relic card with 0 buttons) -> dismiss cleanly on Confirm
                CloseActiveModal();
                return;
            }

            if (Input.GetMouseButtonDown(0))
            {
                if (mouseHitBtn != null)
                {
                    if (mouseHitBtn.Enabled)
                    {
                        var cb = mouseHitBtn.OnClick;
                        try { cb?.Invoke(); }
                        catch (Exception ex) { ExpansionCore.Log.Error($"[NativeBlueprintUi] Button callback error: {ex}"); }
                    }
                    return;
                }

                if (hoveringErajaWatch)
                {
                    ToggleErajaSacredDustCover();
                    return;
                }

                if (_moraJaiInteractive && hitMoraJaiCorner >= 0)
                {
                    if (MoraJaiHouseManager.CanCycleUiCorner(hitMoraJaiCorner))
                        HandleMoraJaiCornerClick(hitMoraJaiCorner);
                    return;
                }

                // On Royal-Scepter-style floating overlays, clicking anywhere off the buttons closes cleanly
                CloseActiveModal();
            }
        }

        private static bool IsButtonSelectable(UiButtonBinding b)
        {
            return b != null && b.Enabled && b.Rect != null && b.Rect.gameObject.activeInHierarchy;
        }

        private static bool HasAnyEnabledModalButton()
        {
            for (int i = 0; i < _activeButtons.Count; i++)
            {
                if (IsButtonSelectable(_activeButtons[i]))
                    return true;
            }
            return false;
        }

        private static GameObject CreateDownCaretMarker(string name, Transform parent, Vector2 size, out RectTransform caretRt)
        {
            if (_texDownCaret == null)
                _texDownCaret = BuildDownCaretTexture();

            var root = CreateUiObject(name, parent);
            caretRt = root.GetComponent<RectTransform>();
            caretRt.anchorMin = new Vector2(0.5f, 0.5f);
            caretRt.anchorMax = new Vector2(0.5f, 0.5f);
            caretRt.pivot = new Vector2(0.5f, 0.5f);
            caretRt.sizeDelta = size;

            // Crisp hand-inked dark backing + drop shadow so white caret pops cleanly on both dark velvet & pale ivory tiles
            var shadow = CreateRawImage("CaretShadow", caretRt, new Vector2(1.6f, -2.6f), size + new Vector2(5f, 4f), _texDownCaret, new Color(0f, 0f, 0f, 0.55f));
            shadow.raycastTarget = false;
            var outline = CreateRawImage("CaretInkOutline", caretRt, new Vector2(0f, -0.4f), size + new Vector2(6f, 5f), _texDownCaret, new Color(0.03f, 0.04f, 0.07f, 0.94f));
            outline.raycastTarget = false;
            var fill = CreateRawImage("CaretFill", caretRt, Vector2.zero, size, _texDownCaret, Color.white);
            fill.raycastTarget = false;
            return root;
        }

        private static Sprite TryGetNativeButtonSprite(string actionRef)
        {
            try
            {
                var handler = Il2CppBluePrince.Globals.buttonImagesHandler;
                if (handler == null || !handler.loaded) return null;
                var sp = handler.GetButtonImage(actionRef);
                if (sp == null) return null;
                if (handler.notFoundSprite != null && sp.Pointer == handler.notFoundSprite.Pointer)
                    return null;
                return sp;
            }
            catch
            {
                return null;
            }
        }

        private static int FindFirstSelectableButtonIndex()
        {
            for (int i = 0; i < _activeButtons.Count; i++)
            {
                if (IsButtonSelectable(_activeButtons[i]))
                    return i;
            }
            return _activeButtons.Count > 0 ? 0 : -1;
        }

        private static int StepModalButtonFocus(int currentIdx, Vector2Int dir)
        {
            int count = _activeButtons.Count;
            if (count <= 1) return currentIdx;

            var cur = _activeButtons[currentIdx];
            Vector2 curPos = cur != null && cur.Rect != null ? cur.Rect.anchoredPosition : Vector2.zero;
            Vector2 desired = new Vector2(dir.x, dir.y).normalized;

            int bestIdx = -1;
            float bestScore = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                if (i == currentIdx || !IsButtonSelectable(_activeButtons[i])) continue;
                Vector2 delta = _activeButtons[i].Rect.anchoredPosition - curPos;
                float proj = Vector2.Dot(delta, desired);
                if (proj <= 8f) continue;
                float perp = Mathf.Abs(delta.x * desired.y - delta.y * desired.x);
                float score = proj + perp * 2.2f;
                if (score < bestScore)
                {
                    bestScore = score;
                    bestIdx = i;
                }
            }

            if (bestIdx >= 0)
                return bestIdx;

            // Linear wrap fallback for 1D strips/stacks
            int step = (dir.x > 0 || dir.y < 0) ? 1 : -1;
            for (int offset = 1; offset < count; offset++)
            {
                int cand = (currentIdx + step * offset + count) % count;
                if (IsButtonSelectable(_activeButtons[cand]))
                    return cand;
            }
            return currentIdx;
        }

        private static bool HasAnyCycleableMoraJaiCorner()
        {
            for (int i = 0; i < 4; i++)
            {
                if (MoraJaiHouseManager.CanCycleUiCorner(i))
                    return true;
            }
            return false;
        }

        private static int FindFirstCycleableMoraJaiCorner()
        {
            for (int i = 0; i < 4; i++)
            {
                if (MoraJaiHouseManager.CanCycleUiCorner(i))
                    return i;
            }
            return -1;
        }

        private static int FindNextCycleableMoraJaiCorner(int start, int step)
        {
            int baseIdx = start < 0 ? (step > 0 ? 3 : 0) : start;
            for (int i = 1; i <= 4; i++)
            {
                int cand = ((baseIdx + step * i) % 4 + 4) % 4;
                if (MoraJaiHouseManager.CanCycleUiCorner(cand))
                    return cand;
            }
            return (start >= 0 && MoraJaiHouseManager.CanCycleUiCorner(start)) ? start : -1;
        }

        private static int StepMoraJaiCornerCursor(int currentCorner, Vector2Int dir)
        {
            if (currentCorner < 0 || !MoraJaiHouseManager.CanCycleUiCorner(currentCorner))
                return FindFirstCycleableMoraJaiCorner();

            // Corner 2x2 grid coordinates: [0=A9(TL)=(0,1), 1=E9(TR)=(1,1), 2=A1(BL)=(0,0), 3=E1(BR)=(1,0)]
            int curCol = currentCorner & 1;
            int curRow = currentCorner < 2 ? 1 : 0;
            Vector2 desired = new Vector2(dir.x, dir.y).normalized;

            int bestCorner = -1;
            float bestScore = float.MaxValue;
            for (int c = 0; c < 4; c++)
            {
                if (c == currentCorner || !MoraJaiHouseManager.CanCycleUiCorner(c)) continue;
                int col = c & 1;
                int row = c < 2 ? 1 : 0;
                Vector2 delta = new Vector2(col - curCol, row - curRow);
                float proj = Vector2.Dot(delta, desired);
                if (proj <= 0.1f) continue;
                float perp = Mathf.Abs(delta.x * desired.y - delta.y * desired.x);
                float score = proj + perp * 1.5f;
                if (score < bestScore)
                {
                    bestScore = score;
                    bestCorner = c;
                }
            }

            if (bestCorner >= 0)
                return bestCorner;

            int wrapStep = (dir.x > 0 || dir.y < 0) ? +1 : -1;
            return FindNextCycleableMoraJaiCorner(currentCorner, wrapStep);
        }

        private static void AttachMoraJaiInteractiveCorners(RawImage emblemImg, UiButtonBinding invokeBtn, TextMeshProUGUI footerTmp, CanvasGroup rightColumnCg)
        {
            _moraJaiEmblemImg = emblemImg;
            _moraJaiEmblemRect = emblemImg != null ? emblemImg.rectTransform : null;
            _moraJaiInvokeBtn = invokeBtn;
            _moraJaiFooterTmp = footerTmp;
            _moraJaiRightColumnCg = rightColumnCg;
            _moraJaiHoveredCorner = -1;
            _moraJaiInteractive = _moraJaiEmblemRect != null;
            _moraJaiPromptCachedControllerState = -1;

            if (_moraJaiInteractive)
            {
                EnsureMoraJaiCornerMaskMaps(null);

                // Crisp downward caret directly over the currently focused multi-colored corner pane (controller mode)
                _moraJaiCornerCaretGo = CreateDownCaretMarker("MoraJaiCornerFocusCaret", _moraJaiEmblemRect, new Vector2(22f, 16f), out _moraJaiCornerCaretRect);
                _moraJaiCornerCaretGo.SetActive(false);

                // Bare native inline prompt below the Mora-Jai charm matching vanilla `[Y] Upgrade Disk` style
                var promptParent = _moraJaiEmblemRect.parent != null ? _moraJaiEmblemRect.parent : _activeContentRect;
                var promptGo = CreateUiObject("MoraJaiChangeColorPrompt", promptParent);
                var promptRt = promptGo.GetComponent<RectTransform>();
                promptRt.anchorMin = new Vector2(0.5f, 0.5f);
                promptRt.anchorMax = new Vector2(0.5f, 0.5f);
                promptRt.pivot = new Vector2(0.5f, 0.5f);
                promptRt.anchoredPosition = new Vector2(
                    _moraJaiEmblemRect.anchoredPosition.x,
                    _moraJaiEmblemRect.anchoredPosition.y - _moraJaiEmblemRect.sizeDelta.y * 0.5f - 34f);
                promptRt.sizeDelta = new Vector2(300f, 48f);

                var btnGo = CreateUiObject("ButtonIcon", promptRt);
                var btnRt = btnGo.GetComponent<RectTransform>();
                btnRt.anchorMin = new Vector2(0.5f, 0.5f);
                btnRt.anchorMax = new Vector2(0.5f, 0.5f);
                btnRt.anchoredPosition = new Vector2(-94f, 0f);
                btnRt.sizeDelta = new Vector2(46f, 46f);
                _moraJaiChangeColorBtnImg = btnGo.AddComponent<Image>();
                _moraJaiChangeColorBtnImg.preserveAspect = true;
                _moraJaiChangeColorBtnImg.raycastTarget = false;
                _moraJaiChangeColorBtnImg.color = Color.white;

                _moraJaiChangeColorFallbackTmp = CreateCanvasText(
                    "ButtonFallback",
                    promptRt,
                    new Vector2(-94f, 0f),
                    new Vector2(48f, 42f),
                    "[Y]",
                    UiFontKind.Serif,
                    22f,
                    Color.white,
                    TextAlignmentOptions.Center,
                    FontStyles.Bold,
                    charSpacing: 1f);
                _moraJaiChangeColorFallbackTmp.gameObject.SetActive(false);

                var lblShadow = CreateCanvasText(
                    "LabelShadow",
                    promptRt,
                    new Vector2(31.5f, -2.0f),
                    new Vector2(190f, 38f),
                    "Change Color",
                    UiFontKind.Modern1820,
                    27f,
                    new Color(0f, 0f, 0f, 0.88f),
                    TextAlignmentOptions.Left,
                    FontStyles.Bold,
                    charSpacing: -0.3f);
                lblShadow.enableWordWrapping = false;

                var lbl = CreateCanvasText(
                    "Label",
                    promptRt,
                    new Vector2(30f, 0f),
                    new Vector2(190f, 38f),
                    "Change Color",
                    UiFontKind.Modern1820,
                    27f,
                    new Color(0.97f, 0.98f, 1.0f, 0.96f),
                    TextAlignmentOptions.Left,
                    FontStyles.Bold,
                    charSpacing: -0.3f);
                lbl.enableWordWrapping = false;

                _moraJaiChangeColorPromptGo = promptGo;
                _moraJaiChangeColorPromptGo.SetActive(false);

                _moraJaiControllerCornerCursor = FindFirstCycleableMoraJaiCorner();
                if (_modalUsingControllerFocus && _moraJaiControllerCornerCursor >= 0)
                {
                    _moraJaiHoveredCorner = _moraJaiControllerCornerCursor;
                    RefreshMoraJaiInspectVisuals(updateTextAndButton: false);
                }
                UpdateMoraJaiControllerChrome();
            }
        }

        private static void UpdateMoraJaiControllerChrome()
        {
            bool showChrome = _moraJaiInteractive &&
                              !_moraJaiOpeningActive &&
                              _modalUsingControllerFocus &&
                              _moraJaiEmblemRect != null &&
                              _moraJaiControllerCornerCursor >= 0 &&
                              MoraJaiHouseManager.CanCycleUiCorner(_moraJaiControllerCornerCursor);

            if (_moraJaiCornerCaretGo != null && _moraJaiCornerCaretRect != null)
            {
                if (_moraJaiCornerCaretGo.activeSelf != showChrome)
                    _moraJaiCornerCaretGo.SetActive(showChrome);

                if (showChrome && EnsureMoraJaiCornerMaskMaps(null))
                {
                    Rect r = _moraJaiEmblemRect.rect;
                    Vector2 uvCenter = _moraJaiCornerUvCenters[_moraJaiControllerCornerCursor];
                    float uvTopY = _moraJaiCornerUvTopY[_moraJaiControllerCornerCursor];
                    float cx = r.x + uvCenter.x * r.width;
                    float cy = r.y + uvTopY * r.height + 16f;
                    _moraJaiCornerCaretRect.anchoredPosition = new Vector2(cx, cy);
                    _moraJaiCornerCaretGo.transform.SetAsLastSibling();
                }
            }

            if (_moraJaiChangeColorPromptGo != null)
            {
                if (_moraJaiChangeColorPromptGo.activeSelf != showChrome)
                    _moraJaiChangeColorPromptGo.SetActive(showChrome);

                if (showChrome)
                {
                    var handler = Il2CppBluePrince.Globals.buttonImagesHandler;
                    int ctrlType = handler != null ? (int)handler.currentControllerType : -1;
                    int ctrlState = (ExpansionInputService.IsControllerActive() ? 1 : 0) | ((ctrlType + 2) << 1);
                    if (ctrlState != _moraJaiPromptCachedControllerState)
                    {
                        _moraJaiPromptCachedControllerState = ctrlState;
                        var sp = TryGetNativeButtonSprite(ExpansionInputService.ActionUseItem);
                        if (_moraJaiChangeColorBtnImg != null)
                        {
                            bool hasSprite = sp != null;
                            _moraJaiChangeColorBtnImg.sprite = sp;
                            if (_moraJaiChangeColorBtnImg.gameObject.activeSelf != hasSprite)
                                _moraJaiChangeColorBtnImg.gameObject.SetActive(hasSprite);
                            if (_moraJaiChangeColorFallbackTmp != null && _moraJaiChangeColorFallbackTmp.gameObject.activeSelf == hasSprite)
                                _moraJaiChangeColorFallbackTmp.gameObject.SetActive(!hasSprite);
                        }
                    }
                }
            }
        }

        private static void ClearMoraJaiInspectRefs()
        {
            _moraJaiEmblemImg = null;
            _moraJaiEmblemRect = null;
            _moraJaiInvokeBtn = null;
            _moraJaiFooterTmp = null;
            _moraJaiRightColumnCg = null;
            _moraJaiCornerCaretGo = null;
            _moraJaiCornerCaretRect = null;
            _moraJaiChangeColorPromptGo = null;
            _moraJaiChangeColorBtnImg = null;
            _moraJaiChangeColorFallbackTmp = null;
            _moraJaiPromptCachedControllerState = -1;
            _moraJaiControllerCornerCursor = -1;
            _moraJaiHoveredCorner = -1;
            _moraJaiInteractive = false;

            _moraJaiOpeningActive = false;
            _moraJaiOpenElapsed = 0f;
            _moraJaiOutcomeFired = false;
            _moraJaiBlueprintCloseSent = false;
            _moraJaiOpenColor = MoraJaiColor.None;
            _moraJaiPendingOutcomeCallback = null;
            _moraJaiModalCg = null;
            _moraJaiOpenRigGo = null;
            _moraJaiBaseRect = null;
            _moraJaiHingeOuterRect = null;
            _moraJaiHingeInnerRect = null;
            _moraJaiHaloRect = null;
            _moraJaiHaloImg = null;
            _moraJaiSeamGlowImg = null;
            _moraJaiSeamCoreImg = null;
            _moraJaiFrontSpillImg = null;
            _moraJaiRigScale = 1f;
        }

        /// <summary>
        /// Plays the Mora-Jai Charm opening animation right inside the Inspect overlay:
        /// splits the box into its rope-carved base cavity + 4-corner-tinted lid, cracks the lid slightly
        /// ajar with a colored glow &amp; light beams shining out of the seam, triggers the color outcome,
        /// and then smoothly auto-closes both the inspect overlay and the Blueprint Menu so the
        /// "Something ..." message displays cleanly at the bottom of the screen.
        /// </summary>
        public static bool BeginMoraJaiOpenSequence(MoraJaiColor color, Action onTriggerOutcome)
        {
            if (_moraJaiOpeningActive || color == MoraJaiColor.None || _activeModalRoot == null || _moraJaiEmblemRect == null)
                return false;

            var baseTex = LoadEmbeddedMementoPng("mora_jai_base.png");
            var lidTex = GetMoraJaiLidTexture(color, paneGlowBoost: 0.24f);
            var glowTex = LoadEmbeddedMementoPng("mora_jai_seam_glow.png");
            var coreTex = LoadEmbeddedMementoPng("mora_jai_seam_core.png");
            if (baseTex == null || lidTex == null || glowTex == null || coreTex == null)
                return false;

            _moraJaiInteractive = false;
            _moraJaiHoveredCorner = -1;
            if (_moraJaiCornerCaretGo != null && _moraJaiCornerCaretGo.activeSelf)
                _moraJaiCornerCaretGo.SetActive(false);
            if (_moraJaiChangeColorPromptGo != null && _moraJaiChangeColorPromptGo.activeSelf)
                _moraJaiChangeColorPromptGo.SetActive(false);
            _activeButtons.Clear();
            _hoveredButton = null;

            _moraJaiOpeningActive = true;
            _moraJaiOpenElapsed = 0f;
            _moraJaiOutcomeFired = false;
            _moraJaiBlueprintCloseSent = false;
            _moraJaiOpenColor = color;
            _moraJaiPendingOutcomeCallback = onTriggerOutcome;
            GetMoraJaiGlowPalette(color, out _moraJaiGlowOuterColor, out _moraJaiGlowCoreColor);

            _moraJaiModalCg = _activeModalRoot.GetComponent<CanvasGroup>() ?? _activeModalRoot.AddComponent<CanvasGroup>();
            _moraJaiModalCg.alpha = 1f;
            _moraJaiModalCg.interactable = false;
            _moraJaiModalCg.blocksRaycasts = false;

            Vector2 size = _moraJaiEmblemRect.sizeDelta;
            _moraJaiRigScale = Mathf.Max(0.25f, size.x / 512f);

            var rigParent = _moraJaiEmblemRect.parent != null ? _moraJaiEmblemRect.parent : _activeContentRect;
            _moraJaiOpenRigGo = CreateUiObject("MoraJaiOpenRig", rigParent);
            var rigRt = _moraJaiOpenRigGo.GetComponent<RectTransform>();
            rigRt.anchorMin = new Vector2(0.5f, 0.5f);
            rigRt.anchorMax = new Vector2(0.5f, 0.5f);
            rigRt.anchoredPosition = _moraJaiEmblemRect.anchoredPosition;
            rigRt.sizeDelta = size;
            rigRt.localEulerAngles = Vector3.zero;
            rigRt.localScale = Vector3.one;
            // Place right where RealmEmblem was (behind any right-column UI while right column fades out)
            rigRt.SetSiblingIndex(_moraJaiEmblemRect.GetSiblingIndex());

            // Layer 0: Soft colored ambient halo behind the box
            _moraJaiHaloImg = CreateRawImage("MoraJaiHalo", rigRt, Vector2.zero, size * 1.18f, glowTex,
                new Color(_moraJaiGlowOuterColor.r, _moraJaiGlowOuterColor.g, _moraJaiGlowOuterColor.b, 0f));
            _moraJaiHaloRect = _moraJaiHaloImg.rectTransform;

            // Layer 1: Rope-carved box base + knotted cord + dark hollow cavity
            var baseImg = CreateRawImage("MoraJaiBase", rigRt, Vector2.zero, size, baseTex, Color.white);
            _moraJaiBaseRect = baseImg.rectTransform;

            // Layer 2a: Volumetric colored glow & light rays pouring out of the open L-shaped crack
            _moraJaiSeamGlowImg = CreateRawImage("MoraJaiSeamGlow", rigRt, Vector2.zero, size, glowTex,
                new Color(_moraJaiGlowOuterColor.r, _moraJaiGlowOuterColor.g, _moraJaiGlowOuterColor.b, 0f));

            // Layer 2b: Bright incandescent inner crack core nestled right inside the opened mouth
            _moraJaiSeamCoreImg = CreateRawImage("MoraJaiSeamCore", rigRt, Vector2.zero, size, coreTex,
                new Color(_moraJaiGlowCoreColor.r, _moraJaiGlowCoreColor.g, _moraJaiGlowCoreColor.b, 0f));

            // Layer 3: Back-hinged front 3x3 lid plate (top/back hinge edge pinned at 0px; front edge swings open!)
            // Exact hinge midpoint P_hinge in 512px Unity Y-up coords: H0=(-104,+154), H1=(+156,+120) -> (+26,+137)
            Vector2 hingePivotPx = new Vector2(26f * _moraJaiRigScale, 137f * _moraJaiRigScale);
            var hingeOuterGo = CreateUiObject("MoraJaiHingeOuter", rigRt);
            _moraJaiHingeOuterRect = hingeOuterGo.GetComponent<RectTransform>();
            _moraJaiHingeOuterRect.anchorMin = new Vector2(0.5f, 0.5f);
            _moraJaiHingeOuterRect.anchorMax = new Vector2(0.5f, 0.5f);
            _moraJaiHingeOuterRect.anchoredPosition = hingePivotPx;
            _moraJaiHingeOuterRect.sizeDelta = Vector2.zero;
            _moraJaiHingeOuterRect.localEulerAngles = Vector3.zero;
            _moraJaiHingeOuterRect.localScale = Vector3.one;

            var hingeInnerGo = CreateUiObject("MoraJaiHingeInner", _moraJaiHingeOuterRect);
            _moraJaiHingeInnerRect = hingeInnerGo.GetComponent<RectTransform>();
            _moraJaiHingeInnerRect.anchorMin = new Vector2(0.5f, 0.5f);
            _moraJaiHingeInnerRect.anchorMax = new Vector2(0.5f, 0.5f);
            _moraJaiHingeInnerRect.anchoredPosition = Vector2.zero;
            _moraJaiHingeInnerRect.sizeDelta = Vector2.zero;
            _moraJaiHingeInnerRect.localEulerAngles = Vector3.zero;
            _moraJaiHingeInnerRect.localScale = Vector3.one;

            CreateRawImage("MoraJaiLid", _moraJaiHingeInnerRect, -hingePivotPx, size, lidTex, Color.white);

            // Layer 4: Delicate rim spill kissing the open lid edge (keeps crisp ink rope lines readable)
            _moraJaiFrontSpillImg = CreateRawImage("MoraJaiFrontSpill", rigRt, Vector2.zero, size, glowTex,
                new Color(_moraJaiGlowOuterColor.r, _moraJaiGlowOuterColor.g, _moraJaiGlowOuterColor.b, 0f));

            // Hide original static single-image emblem seamlessly (t=0 Base+Lid matches 1:1)
            _moraJaiEmblemImg.gameObject.SetActive(false);

            // Authentic mechanical keepsake-box clasp unlatch & opening foley
            World.ExpansionAudioService.PlayOneShot2D("Deposit Box Open", 0.50f, 1.12f, World.MixerBus.Gameplay);
            ExpansionCore.DebugInfo($"[NativeBlueprintUi] Started Mora-Jai Charm opening animation ({color}).");
            return true;
        }

        private static void TickMoraJaiOpenSequence()
        {
            if (!_moraJaiOpeningActive) return;

            float dt = Mathf.Min(0.05f, Time.unscaledDeltaTime);
            _moraJaiOpenElapsed += dt;
            float t = _moraJaiOpenElapsed;

            // Gently fade out right-side text & INVOKE button over first 0.36s so focus lands on the glowing box
            if (_moraJaiRightColumnCg != null)
            {
                float rightFade = 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / 0.36f));
                _moraJaiRightColumnCg.alpha = rightFade;
            }

            // Fire the actual Mora-Jai House outcome right as the lid unlatches & light begins pouring out
            if (!_moraJaiOutcomeFired && t >= MoraJaiOpenOutcomeAt)
            {
                _moraJaiOutcomeFired = true;
                var cb = _moraJaiPendingOutcomeCallback;
                _moraJaiPendingOutcomeCallback = null;
                try { cb?.Invoke(); }
                catch (Exception ex) { ExpansionCore.Log.Error($"[NativeBlueprintUi] Mora-Jai open outcome callback error: {ex}"); }
            }

            // Compute smooth mechanical lid opening curve (0 -> 1)
            float openT;
            if (t < MoraJaiOpenAnticipationDur)
            {
                float a = Mathf.Clamp01(t / MoraJaiOpenAnticipationDur);
                openT = 0.04f * a * a;
            }
            else
            {
                float u = Mathf.Clamp01((t - MoraJaiOpenAnticipationDur) / (MoraJaiOpenLiftEnd - MoraJaiOpenAnticipationDur));
                // Smooth cubic ease-out with gentle spring settle (overshoots ~1.04 then settles to 1.0)
                float inv = 1f - u;
                float easeOut = 1f - inv * inv * inv;
                float settle = Mathf.Sin(u * Mathf.PI) * 0.045f * inv;
                openT = easeOut + settle;
            }

            // Subtle living breath once the lid has popped ajar
            float holdBreath = t > MoraJaiOpenLiftEnd
                ? Mathf.Sin((t - MoraJaiOpenLiftEnd) * 4.2f) * 0.045f
                : 0f;

            // Apply exact 3D isometric back-hinged affine transform via 2x2 SVD:
            // keeps the entire back/top hinge line H0(-104,+154)->H1(+156,+120) 100% stationary while
            // swinging the front/bottom edge smoothly open along box normal N=(-0.63,+0.78)!
            if (_moraJaiHingeOuterRect != null && _moraJaiHingeInnerRect != null)
            {
                float swingAmt = Mathf.Max(0f, openT + holdBreath * 0.25f);
                ApplyMoraJaiBackHingePose(swingAmt);
            }

            // Colored light blooming out of the open seam (ramps smoothly with lid separation + gentle shimmer)
            float glowStrength = Mathf.Clamp01(openT * 1.12f) * (1f + holdBreath * 1.15f);
            if (_moraJaiHaloImg != null && _moraJaiHaloRect != null)
            {
                _moraJaiHaloImg.color = new Color(_moraJaiGlowOuterColor.r, _moraJaiGlowOuterColor.g, _moraJaiGlowOuterColor.b, Mathf.Clamp01(glowStrength * 0.50f));
                float haloScale = 1.0f + glowStrength * 0.08f;
                _moraJaiHaloRect.localScale = new Vector3(haloScale, haloScale, 1f);
            }
            if (_moraJaiSeamGlowImg != null)
            {
                _moraJaiSeamGlowImg.color = new Color(_moraJaiGlowOuterColor.r, _moraJaiGlowOuterColor.g, _moraJaiGlowOuterColor.b, Mathf.Clamp01(glowStrength * 0.92f));
            }
            if (_moraJaiSeamCoreImg != null)
            {
                _moraJaiSeamCoreImg.color = new Color(_moraJaiGlowCoreColor.r, _moraJaiGlowCoreColor.g, _moraJaiGlowCoreColor.b, Mathf.Clamp01(glowStrength * 0.95f));
            }
            if (_moraJaiFrontSpillImg != null)
            {
                _moraJaiFrontSpillImg.color = new Color(_moraJaiGlowOuterColor.r, _moraJaiGlowOuterColor.g, _moraJaiGlowOuterColor.b, Mathf.Clamp01(glowStrength * 0.20f));
            }

            // Begin closing vanilla Blueprint Menu behind the fading dark scrim, then fade modal smoothly out
            if (t >= MoraJaiOpenFadeStart)
            {
                if (!_moraJaiBlueprintCloseSent)
                {
                    _moraJaiBlueprintCloseSent = true;
                    CloseVanillaBlueprintMenu();
                }

                float fadeU = Mathf.Clamp01((t - MoraJaiOpenFadeStart) / (MoraJaiOpenTotalDur - MoraJaiOpenFadeStart));
                if (_moraJaiModalCg != null)
                {
                    float invF = 1f - fadeU;
                    _moraJaiModalCg.alpha = invF * invF;
                }
            }

            if (t >= MoraJaiOpenTotalDur)
            {
                FinishMoraJaiOpenSequenceImmediate();
            }
        }

        private static void ApplyMoraJaiBackHingePose(float openT)
        {
            if (openT <= 0.0001f)
            {
                _moraJaiHingeOuterRect.localEulerAngles = Vector3.zero;
                _moraJaiHingeOuterRect.localScale = Vector3.one;
                _moraJaiHingeInnerRect.localEulerAngles = Vector3.zero;
                return;
            }

            // Back hinge axis u = normalize(H1 - H0) in 512px Unity Y-up coords
            const float ux = 0.991553f;
            const float uy = -0.129664f;
            // Closed front vector V = F0(-194,-120) - H0(-104,+154) = (-90, -274), |V| = 288.4025
            const float vx = -90f;
            const float vy = -274f;
            const float vlen = 288.402497f;
            // Box lid outward normal in Unity Y-up coords (up-and-left)
            const float nx = -0.63f;
            const float ny = 0.78f;
            const float maxOpenDeg = 8.8f;

            float theta = maxOpenDeg * openT * Mathf.Deg2Rad;
            float cosT = Mathf.Cos(theta);
            float sinT = Mathf.Sin(theta);
            float v2x = cosT * vx + sinT * vlen * nx;
            float v2y = cosT * vy + sinT * vlen * ny;

            // Forward 2x2 matrix M = [u, V2] * [u, V]^-1
            const float det = ux * vy - uy * vx;
            const float inv00 = vy / det;
            const float inv01 = -vx / det;
            const float inv10 = -uy / det;
            const float inv11 = ux / det;

            float a = ux * inv00 + v2x * inv10;
            float b = ux * inv01 + v2x * inv11;
            float c = uy * inv00 + v2y * inv10;
            float d = uy * inv01 + v2y * inv11;

            // Closed-form 2x2 SVD: M = R(alpha) * diag(sx, sy) * R(beta)
            float e = (a + d) * 0.5f;
            float f = (a - d) * 0.5f;
            float g = (c + b) * 0.5f;
            float h = (c - b) * 0.5f;

            float q = Mathf.Sqrt(e * e + h * h);
            float r = Mathf.Sqrt(f * f + g * g);
            float sx = q + r;
            float sy = q - r;

            float sumAng = Mathf.Atan2(h, e);
            float diffAng = Mathf.Atan2(g, f);
            float alphaDeg = 0.5f * (sumAng + diffAng) * Mathf.Rad2Deg;
            float betaDeg = 0.5f * (sumAng - diffAng) * Mathf.Rad2Deg;

            _moraJaiHingeOuterRect.localEulerAngles = new Vector3(0f, 0f, alphaDeg);
            _moraJaiHingeOuterRect.localScale = new Vector3(sx, sy, 1f);
            _moraJaiHingeInnerRect.localEulerAngles = new Vector3(0f, 0f, betaDeg);
        }

        private static void FinishMoraJaiOpenSequenceImmediate()
        {
            if (!_moraJaiOutcomeFired)
            {
                _moraJaiOutcomeFired = true;
                var cb = _moraJaiPendingOutcomeCallback;
                _moraJaiPendingOutcomeCallback = null;
                try { cb?.Invoke(); }
                catch (Exception ex) { ExpansionCore.Log.Error($"[NativeBlueprintUi] Mora-Jai open outcome callback error: {ex}"); }
            }

            if (!_moraJaiBlueprintCloseSent)
            {
                _moraJaiBlueprintCloseSent = true;
                CloseVanillaBlueprintMenu();
            }

            CloseActiveModal();
        }

#if DEBUG
        public static string DebugGetMoraJaiOpenState()
        {
            return $"opening={_moraJaiOpeningActive} elapsed={_moraJaiOpenElapsed:F2} color={_moraJaiOpenColor} outcomeFired={_moraJaiOutcomeFired} bpCloseSent={_moraJaiBlueprintCloseSent}";
        }

        public static string DebugGetMoraJaiInvokeButtonScreenPoint()
        {
            if (_moraJaiInvokeBtn == null || _moraJaiInvokeBtn.Rect == null || !_moraJaiInvokeBtn.Rect.gameObject.activeInHierarchy)
                return "INACTIVE";
            Vector3 center = _moraJaiInvokeBtn.Rect.TransformPoint(_moraJaiInvokeBtn.Rect.rect.center);
            return $"{Mathf.RoundToInt(center.x)},{Mathf.RoundToInt(center.y)}";
        }
#endif

        private static void HandleMoraJaiCornerClick(int uiCornerIdx)
        {
            MoraJaiColor prevMatch = MoraJaiHouseManager.MatchedCornerColor;
            if (!MoraJaiHouseManager.TryCycleUiCornerColor(uiCornerIdx, out MoraJaiColor nextColor))
                return;

            string clickClip = $"Button Light {(uiCornerIdx & 3) + 1}";
            World.ExpansionAudioService.PlayOneShot2D(clickClip, 0.55f, 1.0f, World.MixerBus.Gameplay);

            if (prevMatch == MoraJaiColor.None && MoraJaiHouseManager.MatchedCornerColor != MoraJaiColor.None)
                World.ExpansionAudioService.PlayOneShot2D("key chime III", 0.26f, 1.06f, World.MixerBus.Gameplay);

            RefreshMoraJaiInspectVisuals(updateTextAndButton: true);
            ExpansionCore.DebugInfo($"[NativeBlueprintUi] Cycled Mora-Jai corner {uiCornerIdx} -> {nextColor} (match={MoraJaiHouseManager.MatchedCornerColor}).");
        }

        private static void RefreshMoraJaiInspectVisuals(bool updateTextAndButton)
        {
            if (!_moraJaiInteractive || _moraJaiEmblemImg == null) return;

            var corners = SigilUiController.GetLiveMoraJaiCorners();
            var tex = GetMoraJaiMementoTexture(corners, _moraJaiHoveredCorner);
            if (tex != null)
                _moraJaiEmblemImg.texture = tex;

            if (!updateTextAndButton) return;

            if (_moraJaiInvokeBtn != null)
            {
                var power = ExpansionRegistry.GetPower(RealmId.MoraJai);
                string reason = "";
                bool canNow = power != null && power.CanActivateNow(out reason);

                _moraJaiInvokeBtn.Enabled = canNow;
                ApplyButtonVisual(_moraJaiInvokeBtn, _hoveredButton == _moraJaiInvokeBtn);

                if (_moraJaiFooterTmp != null)
                {
                    if (canNow)
                        _moraJaiFooterTmp.text = "All four panes resonate in a single hue — the charm is ready.";
                    else if (!string.IsNullOrWhiteSpace(reason))
                        _moraJaiFooterTmp.text = reason;
                    else
                        _moraJaiFooterTmp.text = "The four panes watch the farthest corners of the estate in silence.";
                }
            }
        }

#if DEBUG
        public static string DebugGetMoraJaiCornerScreenPoint(int uiCornerIdx)
        {
            if (!_moraJaiInteractive || _moraJaiEmblemRect == null || uiCornerIdx < 0 || uiCornerIdx > 3)
                return "INACTIVE";
            if (!EnsureMoraJaiCornerMaskMaps(null))
                return "NO_MASK";

            Vector2 uv = _moraJaiCornerUvCenters[uiCornerIdx];
            Rect r = _moraJaiEmblemRect.rect;
            Vector3 local = new Vector3(r.x + uv.x * r.width, r.y + uv.y * r.height, 0f);
            Vector3 screenPt = _moraJaiEmblemRect.TransformPoint(local);
            return $"{Mathf.RoundToInt(screenPt.x)},{Mathf.RoundToInt(screenPt.y)}";
        }

        public static string DebugGetMoraJaiInspectUiState()
        {
            bool btnEn = _moraJaiInvokeBtn != null && _moraJaiInvokeBtn.Enabled;
            string footer = _moraJaiFooterTmp != null ? _moraJaiFooterTmp.text : "";
            bool caretOn = _moraJaiCornerCaretGo != null && _moraJaiCornerCaretGo.activeSelf;
            bool promptOn = _moraJaiChangeColorPromptGo != null && _moraJaiChangeColorPromptGo.activeSelf;
            string spName = (_moraJaiChangeColorBtnImg != null && _moraJaiChangeColorBtnImg.sprite != null)
                ? _moraJaiChangeColorBtnImg.sprite.name
                : "none";
            return $"interactive={_moraJaiInteractive} hovered={_moraJaiHoveredCorner} ctrlCorner={_moraJaiControllerCornerCursor} caretActive={caretOn} promptActive={promptOn} promptSprite={spName} invokeEnabled={btnEn} footer='{footer}'";
        }
#endif

        private static UiButtonBinding CreateRoyalButton(
            string name, Transform parent, Vector2 pos, Vector2 size,
            string label, bool enabled, Action onClick, float fontSize)
        {
            var img = CreateRawImage(name, parent, pos, size, enabled ? _texRoyalBtn : _texRoyalBtnDisabled, Color.white);
            var tmp = CreateCanvasText("Label", img.rectTransform, Vector2.zero, size - new Vector2(20f, 8f),
                (label ?? "").ToUpperInvariant(), UiFontKind.Serif, fontSize,
                enabled ? Color.white : new Color(0.65f, 0.68f, 0.74f, 0.55f),
                TextAlignmentOptions.Center, FontStyles.Bold, charSpacing: 3.5f);
            tmp.enableWordWrapping = false;
            tmp.enableAutoSizing = true;
            tmp.fontSizeMin = 14f;
            tmp.fontSizeMax = fontSize;

            var binding = new UiButtonBinding
            {
                Rect = img.rectTransform,
                BgImage = img,
                LabelTmp = tmp,
                NormalTex = _texRoyalBtn,
                HoverTex = _texRoyalBtnHover,
                SelectedTex = _texRoyalBtnSelected,
                DisabledTex = _texRoyalBtnDisabled,
                Enabled = enabled,
                OnClick = onClick
            };
            _activeButtons.Add(binding);
            return binding;
        }

        private static void ApplyButtonVisual(UiButtonBinding b, bool isHovered)
        {
            if (b == null) return;
            if (b.OnHoverChanged != null)
            {
                try { b.OnHoverChanged(isHovered); } catch { /* ignore */ }
            }
            if (b.BgImage == null) return;
            if (!b.Enabled)
            {
                b.BgImage.texture = b.DisabledTex;
                if (b.LabelTmp != null) b.LabelTmp.color = new Color(0.65f, 0.68f, 0.74f, 0.52f);
                return;
            }

            if (b.Selected)
                b.BgImage.texture = b.SelectedTex;
            else if (isHovered)
                b.BgImage.texture = b.HoverTex;
            else
                b.BgImage.texture = b.NormalTex;

            if (b.LabelTmp != null)
                b.LabelTmp.color = b.Selected ? new Color(1.0f, 0.96f, 0.80f, 1f) : Color.white;
        }

        // --------------------------------------------------------------------
        // Canvas & TextMeshProUGUI Primitives (Always Clean Crisp Face Color!)
        // --------------------------------------------------------------------
        private enum UiFontKind { Serif, Prose, Script, Architect, BrushScript, Charcuterie, Modern1820 }

        private static bool EnsureCanvas()
        {
            if (_canvasGo != null && _canvas != null) return true;

            _canvasGo = new GameObject("CotR_TopmostOverlayCanvas");
            Object.DontDestroyOnLoad(_canvasGo);

            _canvas = _canvasGo.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 500; // Strictly above UI OVERLAY CAM, Layer 13, Map Camera & DRAFT CAM!

            var scaler = _canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            _canvasRect = _canvasGo.GetComponent<RectTransform>();
            return true;
        }

        private static GameObject CreateUiObject(string name, Transform parent)
        {
            var go = new GameObject(name);
            go.AddComponent<RectTransform>();
            go.transform.SetParent(parent, false);
            return go;
        }

        private static RawImage CreateRawImage(string name, Transform parent, Vector2 pos, Vector2 size, Texture2D tex, Color color)
        {
            var go = CreateUiObject(name, parent);
            var rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;

            var img = go.AddComponent<RawImage>();
            img.texture = tex;
            img.color = color;
            img.raycastTarget = false;
            return img;
        }

        private static RawImage CreateFullStretchRawImage(string name, Transform parent, Texture2D tex, Color color)
        {
            var go = CreateUiObject(name, parent);
            var rt = go.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            var img = go.AddComponent<RawImage>();
            img.texture = tex;
            img.color = color;
            img.raycastTarget = false;
            return img;
        }

        private static TextMeshProUGUI CreateCanvasText(
            string name, Transform parent, Vector2 pos, Vector2 size,
            string text, UiFontKind fontKind, float fontSize, Color color,
            TextAlignmentOptions alignment, FontStyles style, float charSpacing)
        {
            EnsureFonts();
            var go = CreateUiObject(name, parent);
            var rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;

            var tmp = go.AddComponent<TextMeshProUGUI>();
            TMP_FontAsset font = fontKind switch
            {
                UiFontKind.Prose => _fontProse ?? _fontSerif ?? _fontFallback,
                UiFontKind.Script => _fontScript ?? _fontProse ?? _fontSerif ?? _fontFallback,
                UiFontKind.BrushScript => _fontBrushScript ?? _fontScript ?? _fontProse ?? _fontSerif ?? _fontFallback,
                UiFontKind.Architect => _fontArchitect ?? _fontSerif ?? _fontFallback,
                UiFontKind.Charcuterie => _fontCharcuterie ?? _fontSerif ?? _fontFallback,
                UiFontKind.Modern1820 => _fontModern1820 ?? _fontProse ?? _fontSerif ?? _fontFallback,
                _ => _fontSerif ?? _fontFallback
            };
            Material cleanMat = fontKind switch
            {
                UiFontKind.Prose => _matFontProse ?? _matFontSerif,
                UiFontKind.Script => _matFontScript ?? _matFontProse ?? _matFontSerif,
                UiFontKind.BrushScript => _matFontBrushScript ?? _matFontScript ?? _matFontSerif,
                UiFontKind.Architect => _matFontArchitect ?? _matFontSerif,
                UiFontKind.Charcuterie => _matFontCharcuterie ?? _matFontSerif,
                UiFontKind.Modern1820 => _matFontModern1820 ?? _matFontProse ?? _matFontSerif,
                _ => _matFontSerif
            };

            if (font != null) tmp.font = font;
            if (cleanMat != null) tmp.fontSharedMaterial = cleanMat;

            tmp.fontSize = fontSize;
            tmp.color = color;
            tmp.alignment = alignment;
            tmp.fontStyle = style;
            tmp.characterSpacing = charSpacing;
            tmp.enableWordWrapping = true;
            tmp.richText = true;
            tmp.raycastTarget = false;
            tmp.text = text ?? "";
            return tmp;
        }

        // --------------------------------------------------------------------
        // Scene Ref & Native TMP Font Discovery (With Clean White-Face Material Clones!)
        // --------------------------------------------------------------------
        private static bool EnsureUiRefs()
        {
            if (_uiCam != null && _blueprintMenuGo != null) return true;
            if (Time.unscaledTime < _nextLookupTime) return _uiCam != null;
            _nextLookupTime = Time.unscaledTime + 1.0f;

            var camGo = GameObject.Find(UiOverlayCamPath);
            if (camGo == null)
            {
                var cams = Resources.FindObjectsOfTypeAll<Camera>(); // perf-ok: ~10 Camera objects, throttled 1s until cached
                for (int i = 0; i < cams.Length; i++)
                {
                    var c = cams[i];
                    if (c != null && c.gameObject.scene.IsValid() && string.Equals(c.name, "UI OVERLAY CAM", StringComparison.OrdinalIgnoreCase))
                    {
                        camGo = c.gameObject;
                        break;
                    }
                }
            }
            if (camGo != null) _uiCam = camGo.GetComponent<Camera>();

            _blueprintMenuGo = GameObject.Find(BlueprintMenuPath);
            if (_blueprintMenuGo == null && camGo != null)
            {
                var t = GameBridge.FindDeep(camGo.transform, "Blue Print ");
                if (t != null) _blueprintMenuGo = t.gameObject;
            }

            if (_blueprintMenuGo != null)
            {
                var sig = GameBridge.FindDeep(_blueprintMenuGo.transform, "sigils container");
                if (sig != null)
                {
                    _sigilsContainerGo = sig.gameObject;
                    _uiLayer = _sigilsContainerGo.layer;
                }
                else
                {
                    _uiLayer = _blueprintMenuGo.layer;
                }
            }

            return _uiCam != null;
        }

        private static void EnsureFonts()
        {
            if (_fontsLookedUp && _fontFallback != null) return;
            _fontsLookedUp = true;

            try
            {
                TMP_FontAsset margo = null;
                TMP_FontAsset remington = null;
                TMP_FontAsset typeMessy = null;
                TMP_FontAsset modern1820 = null;
                TMP_FontAsset anyMixedCase = null;

                var allTmps = Resources.FindObjectsOfTypeAll<TextMeshPro>();
                for (int i = 0; i < allTmps.Length; i++)
                {
                    var t = allTmps[i];
                    if (t == null || t.font == null) continue;
                    string fn = t.font.name ?? "";
                    if (_fontFallback == null) _fontFallback = t.font;
                    if (_fontSerif == null && fn.IndexOf("VersicaSerif", StringComparison.OrdinalIgnoreCase) >= 0) _fontSerif = t.font;
                    if (_fontBrushScript == null &&
                        fn.IndexOf("Versica", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        fn.IndexOf("Serif", StringComparison.OrdinalIgnoreCase) < 0 &&
                        HasMixedCaseGlyphs(t.font))
                        _fontBrushScript = t.font;
                    if (_fontScript == null && fn.IndexOf("Hand Script", StringComparison.OrdinalIgnoreCase) >= 0) _fontScript = t.font;
                    if (_fontArchitect == null && fn.IndexOf("Architect", StringComparison.OrdinalIgnoreCase) >= 0) _fontArchitect = t.font;
                    if (_fontCharcuterie == null && fn.IndexOf("Charcuterie", StringComparison.OrdinalIgnoreCase) >= 0) _fontCharcuterie = t.font;
                    if (_fontModern1820 == null && fn.IndexOf("1820modern", StringComparison.OrdinalIgnoreCase) >= 0) _fontModern1820 = t.font;

                    // VersicaSerif SDF is uppercase-only (causing lowercase fallback to sans-serif + distorted '-' and '\'').
                    // Discover a true mixed-case Blue Prince serif/typewriter prose font for documents & body copy!
                    if (margo == null && fn.IndexOf("Margo", StringComparison.OrdinalIgnoreCase) >= 0 && HasMixedCaseGlyphs(t.font))
                        margo = t.font;
                    else if (remington == null && fn.IndexOf("remington", StringComparison.OrdinalIgnoreCase) >= 0 && HasMixedCaseGlyphs(t.font))
                        remington = t.font;
                    else if (typeMessy == null && fn.IndexOf("TypeMessy", StringComparison.OrdinalIgnoreCase) >= 0 && HasMixedCaseGlyphs(t.font))
                        typeMessy = t.font;
                    else if (modern1820 == null && fn.IndexOf("1820modern", StringComparison.OrdinalIgnoreCase) >= 0 && HasMixedCaseGlyphs(t.font))
                        modern1820 = t.font;
                    else if (anyMixedCase == null &&
                             fn.IndexOf("Versica", StringComparison.OrdinalIgnoreCase) < 0 &&
                             fn.IndexOf("Frames", StringComparison.OrdinalIgnoreCase) < 0 &&
                             fn.IndexOf("Ornaments", StringComparison.OrdinalIgnoreCase) < 0 &&
                             fn.IndexOf("Hand", StringComparison.OrdinalIgnoreCase) < 0 &&
                             fn.IndexOf("Architect", StringComparison.OrdinalIgnoreCase) < 0 &&
                             HasMixedCaseGlyphs(t.font))
                        anyMixedCase = t.font;
                }

                _fontProse = margo ?? remington ?? typeMessy ?? modern1820 ?? anyMixedCase ?? _fontSerif ?? _fontFallback;

                _matFontSerif = MakeCleanFontMaterial(_fontSerif ?? _fontFallback, "CotR_CleanSerifMat");
                _matFontProse = MakeCleanFontMaterial(_fontProse ?? _fontSerif ?? _fontFallback, "CotR_CleanProseMat");
                _matFontScript = MakeCleanFontMaterial(_fontScript ?? _fontProse ?? _fontSerif ?? _fontFallback, "CotR_CleanScriptMat");
                _matFontBrushScript = MakeCleanFontMaterial(_fontBrushScript ?? _fontScript ?? _fontSerif ?? _fontFallback, "CotR_CleanBrushScriptMat");
                _matFontArchitect = MakeCleanFontMaterial(_fontArchitect ?? _fontSerif ?? _fontFallback, "CotR_CleanArchMat");
                _matFontCharcuterie = MakeCleanFontMaterial(_fontCharcuterie ?? _fontSerif ?? _fontFallback, "CotR_CleanCharcuterieMat", outlineWidth: 0f);
                _matFontModern1820 = MakeCleanFontMaterial(_fontModern1820 ?? _fontProse ?? _fontSerif ?? _fontFallback, "CotR_CleanModern1820Mat", outlineWidth: 0f);
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[NativeBlueprintUi] Font discovery note: {ex.Message}");
            }
        }

        private static bool HasMixedCaseGlyphs(TMP_FontAsset font)
        {
            if (font == null) return false;
            try
            {
                return font.HasCharacter('a', false, false) &&
                       font.HasCharacter('e', false, false) &&
                       font.HasCharacter('A', false, false) &&
                       font.HasCharacter('\'', false, false);
            }
            catch
            {
                return false;
            }
        }

        private static Material MakeCleanFontMaterial(TMP_FontAsset font, string matName, float outlineWidth = 0.04f)
        {
            if (font == null || font.material == null) return null;
            var mat = new Material(font.material)
            {
                name = matName,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            if (mat.HasProperty("_FaceColor")) mat.SetColor("_FaceColor", Color.white);
            if (mat.HasProperty("_FaceDilate")) mat.SetFloat("_FaceDilate", 0f);
            if (mat.HasProperty("_OutlineWidth")) mat.SetFloat("_OutlineWidth", outlineWidth);
            if (outlineWidth > 0f && mat.HasProperty("_OutlineColor"))
                mat.SetColor("_OutlineColor", new Color(0.02f, 0.03f, 0.06f, 0.85f));
            return mat;
        }

        private static FirstPersonController FindFpsController()
        {
            if (_cachedFps != null) return _cachedFps;
            var p = ExpansionSceneCache.GetPlayerObject() ?? GameBridge.FindSceneObject("FPSController - Prince");
            if (p != null) _cachedFps = p.GetComponent<FirstPersonController>();
            return _cachedFps;
        }

    }
}
