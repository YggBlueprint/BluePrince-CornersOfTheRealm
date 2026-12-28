using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using BluePrinceFramework.Rooms;
using BluePrinceRooms;
using HarmonyLib;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion
{
    /// <summary>
    /// Verra Realm Sigil Power — Turtleback Rosary / Sacred Chapel (Priority 50).
    /// While Verra is attuned:
    /// - Chapel becomes a Pink room (Sacred Chapel), recoloring its floorplan/map border rose-pink.
    /// - A hand-sculpted cel-shaded Verra Turtle Offering Bowl rests dead-center atop the Chapel's
    ///   real stone altar (aligned dynamically to the flanking candelabras & altar surface).
    /// - Clicking the Turtle Offering Bowl directly offers 2 Ivory Dice (up to 4 tiers/day, ZERO popups),
    ///   physically placing each offered pair of cel-shaded ivory dice inside the turtle's rose-stone basin:
    ///     Tier 1: Major Luck Blessing (+3 LUCK today)
    ///     Tier 2: Adds 2 copies of OASIS to today's draft pool
    ///     Tier 3: Spawns the Chapel Mini-Shrine (full native Shrine offering menu, single-blessing limit,
    ///             with 1st & 2nd 46-Gold overrides granting the 6-day Blessing of the Hewam)
    ///     Tier 4: Adds 2 more copies of OASIS to today's draft pool
    /// </summary>
    public sealed class VerraSacredChapel : IExpansionModule, ISigilPower
    {
        public string Name => "Verra Sacred Chapel";
        public int Priority => 50;

        public RealmId Realm => RealmId.Verra;
        public string ShortSummary =>
            "You feel more pious already. Perhaps the Chapel remembers older vows—and humble offerings cast in pairs.";
        public bool HasDirectActivation => false;
        public string ActivationButtonLabel => "";

        private static readonly string[] CardTextureVars =
        {
            "NORTH", "EAST", "SOUTH", "WEST",
            "NORTH_textless", "EAST_textless", "SOUTH_textless", "WEST_textless",
            "Floor Plan", "DRAFT", "MAP"
        };

        private const string SacredChapelDescription =
            "Sanctified by the devout warmth of Verra, this candlelit sacristy now welcomes pilgrims in earnest. A carved rose-stone turtle basin rests upon the altar for those who would cast humble offerings of ivory dice in pairs.";

        private const string BowlObjectName = "CotR_Verra_TurtleBowl";
        private const string MiniShrineObjectName = "CotR_Verra_MiniShrine";
        private const string HoverCursorKey = "VerraSacredChapel.Altar";
        private const string MiniShrineHoverKey = "VerraSacredChapel.MiniShrine";
        private const string BowlResourceName = "BluePrinceExpansion.Props.verra_turtle_bowl.obj";
        private const string VanillaIvoryDiceTemplatePath = "You Found Text/You Found Ivory Dice/Mag Anchor/IVORY DICE/Ivory Dice";
        private const string VanillaIvoryDiceFallbackPath = "You Found Text/You Found Ivory Die/Mag Anchor/IVORY DICE/Ivory Dice";
        private const float BasinDieLocalSize = 0.036f;
        private Il2CppStructArray<RaycastHit> _chapelHitBuffer;
        private const string MiniShrineAddressablesKey = "Assets/Fury Studios/Modified Terrains/Meshes/WEST SECTOR.asset";
        private static Mesh _cachedMiniShrineMainMesh;
        private static Mesh _cachedMiniShrineHullMesh;
        private const int MiniShrineGoldCost = 46;
        private const int MiniShrineRequiredOfferings = 2;
        private const int MajorLuckTierBonus = 3;
        private const string HewamBlessingId = "Hewam";
        // Matches vanilla Shrine duration (Blessing Days = 5 -> displays 6 days in BLESSING MENU)
        private const int HewamBlessingDaysStored = 5;

        // Scaled cleanly to fit the open front crimson runner cloth (Z=[2.912..3.148]) with ~4.6–6.7 cm
        // clearance from every vanilla altar wax candle in Candles L4 ALTAR [SMC Asset]
        private const float BowlScale = 0.62f;

        // Schoolhouse-style gradual drip: inject 1 Oasis immediately per offering tier, then drip each
        // remaining copy in after 2 more drafts (or immediately if the player drafts an Oasis or nears a full house).
        private const int OasisDripDrawInterval = 2;
        private const int OasisLateDayFlushDraw = 35;

        private static VerraSacredChapel _instance;

        // 8 natural resting positions inside the concave rose-stone basin (local to bowl root, Y = bottom-face seat)
        private static readonly Vector3[] BasinDiceLocalPositions =
        {
            new Vector3(-0.025f, 0.105f,  0.015f),
            new Vector3( 0.025f, 0.105f, -0.016f),
            new Vector3(-0.056f, 0.115f, -0.050f),
            new Vector3( 0.056f, 0.114f,  0.050f),
            new Vector3(-0.002f, 0.110f,  0.078f),
            new Vector3( 0.002f, 0.110f, -0.078f),
            new Vector3(-0.078f, 0.123f,  0.018f),
            new Vector3( 0.078f, 0.123f, -0.018f)
        };

        private static readonly float[] BasinDiceYaws = { 24f, -38f, 62f, -15f, 112f, -74f, 41f, -52f };

        // 90-degree orthogonal face rotations so offered vanilla Ivory Dice display varied symbol faces upward
        private static readonly Vector3[] BasinDiceFaceEulers =
        {
            new Vector3(  0f, 0f,   0f),
            new Vector3( 90f, 0f,   0f),
            new Vector3(  0f, 0f,  90f),
            new Vector3(180f, 0f,   0f),
            new Vector3(-90f, 0f,   0f),
            new Vector3(  0f, 0f, -90f),
            new Vector3( 90f, 0f,  90f),
            new Vector3(  0f, 0f, 180f)
        };

        private int _tiersCompletedToday;
        private bool _insideChapel;
        private bool _chapelMetadataPatched;
        private string _origChapelHeadline;
        private string _origChapelType;
        private string _origChapelDescription;
        private float _nextMetaSyncTime;
        private float _nextBowlRetryTime;
        private Transform _placedChapelRoot;
        private bool _dawnPreloadQueued;
        private float _dawnPreloadAt;
        private int _pinkCardPatchCursor;

        private readonly Dictionary<string, Texture> _origChapelTextures = new Dictionary<string, Texture>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Texture2D> _pinkChapelTextures = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        private readonly List<GameObject> _spawnedBowls = new List<GameObject>();
        private GameObject _activeChapelBowl;
        private int _renderedDiceCountOnActiveBowl;
        private Mesh _cachedVanillaDieMesh;
        private Mesh _cachedVanillaDieOutlineMesh;
        private Material _cachedVanillaDieMat;
        private Material _cachedVanillaDieOutlineMat;
        private Vector3 _cachedVanillaDieOutlineLocalOffset;
        private GameObject _activeMiniShrine;
        private GameObject _activeMiniShrineCoinSink;
        private Material _miniShrineStoneMat;
        private bool _miniShrineUnlockedToday;
        private int _miniShrineGoldOfferingsToday;
        private bool _blessingOfTheHewamToday;
        private int _majorLuckBonusToday;
        private bool _hewamPersistenceSynced;
        private float _hewamSyncAfterTime;

        // Cached native Shrine UI & Blessing UI references (O(depth) lookup under /UI OVERLAY CAM)
        private GameObject _uiOverlayCamGo;
        private GameObject _shrineMenuGo;
        private PlayMakerFSM _shrineMenuFsm;
        private GameObject _shrineTextWindowGo;
        private PlayMakerFSM _shrineUseBtnFsm;
        private PlayMakerFSM _shrineGoldNumFsm;
        private TextMeshPro _shrineGoldNumTmp;
        private GameObject _blessingSplashGo;
        private PlayMakerFSM _blessingSplashFsm;
        private GameObject _blessingMenuGo;
        private GameObject _blessingPopupGo;
        private PlayMakerFSM _blessingSetFsm;
        private Transform _shrineCam1Tf;
        private Transform _shrineCam2Tf;
        private Transform _shrineResetCam1Tf;
        private Transform _shrineResetCam2Tf;

        // Saved Outer Room Shrine camera anchor poses & Offering Click ref (restored after Mini-Shrine closes)
        private bool _shrinePoseCached;
        private Vector3 _origCam1LocalPos;
        private Quaternion _origCam1LocalRot;
        private Quaternion _origCam2LocalRot;
        private Vector3 _origResetCam1LocalPos;
        private Quaternion _origResetCam1LocalRot;
        private Quaternion _origResetCam2LocalRot;
        private GameObject _origOfferingClickRef;

        private bool _miniShrineMenuOpen;
        private float _miniShrineMenuOpenedAt;
        private bool _interceptedCurrentConfirmation;
        private bool _hewamUiCloned;
        private PlayMakerFSM _luckCalcFsm;
        private FsmInt _luckIntVar;
        private Camera _cachedMainCam;

        public static bool IsBlessingOfTheHewamActive => _instance != null && _instance._blessingOfTheHewamToday;

        internal static void CaptureQuickSave(QuickSave.PowersQuickSaveData dst)
        {
            if (dst == null || _instance == null) return;
            dst.VerraTiersCompleted = _instance._tiersCompletedToday;
            dst.VerraMiniShrineUnlocked = _instance._miniShrineUnlockedToday;
            dst.VerraMiniShrineGoldOfferings = _instance._miniShrineGoldOfferingsToday;
            dst.VerraBlessingOfHewam = _instance._blessingOfTheHewamToday;
            dst.VerraMajorLuckBonus = _instance._majorLuckBonusToday;
            dst.VerraPendingOasisDripDraws = new List<int>(_instance._pendingOasisDripDraws);
            dst.VerraLastScheduledDripDraw = _instance._lastScheduledDripDraw;
        }

        internal static void RestoreQuickSave(QuickSave.PowersQuickSaveData src)
        {
            if (src == null || _instance == null) return;
            _instance._tiersCompletedToday = src.VerraTiersCompleted;
            _instance._miniShrineUnlockedToday = src.VerraMiniShrineUnlocked;
            _instance._miniShrineGoldOfferingsToday = src.VerraMiniShrineGoldOfferings;
            _instance._blessingOfTheHewamToday = src.VerraBlessingOfHewam;
            _instance._majorLuckBonusToday = src.VerraMajorLuckBonus;
            _instance._pendingOasisDripDraws.Clear();
            if (src.VerraPendingOasisDripDraws != null)
                _instance._pendingOasisDripDraws.AddRange(src.VerraPendingOasisDripDraws);
            _instance._lastScheduledDripDraw = src.VerraLastScheduledDripDraw;
            _instance._hewamPersistenceSynced = false;
            _instance._hewamSyncAfterTime = 0f;
            _instance._nextMetaSyncTime = 0f;
            _instance._nextBowlRetryTime = 0f;
            _instance._placedChapelRoot = null;
        }

        internal static void RefreshAfterQuickLoad()
        {
            if (_instance == null) return;
            _instance._hewamPersistenceSynced = _instance.SyncPersistedHewamBlessingOnDawn(skipBlessingSetWait: true);
            if (!_instance._hewamPersistenceSynced)
                _instance._hewamSyncAfterTime = Time.unscaledTime + 0.35f;
            if (SigilManager.IsEquipped(RealmId.Verra))
            {
                var pool = ExpansionSceneCache.GetRoomSpawnPools();
                if (pool != null)
                {
                    for (int i = 0; i < pool.transform.childCount; i++)
                    {
                        var ch = pool.transform.GetChild(i);
                        if (ch != null && ch.gameObject.activeInHierarchy &&
                            ch.name.IndexOf("Chapel", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            _instance._placedChapelRoot = ch;
                            break;
                        }
                    }
                }
                _instance._nextMetaSyncTime = 0f;
                _instance._nextBowlRetryTime = 0f;
            }
        }

#if DEBUG
        public static void DebugSetHewamBlessing(bool active)
        {
            if (_instance == null) return;
            _instance._blessingOfTheHewamToday = active;
            if (active)
            {
                _instance._miniShrineUnlockedToday = true;
                _instance._miniShrineGoldOfferingsToday = MiniShrineRequiredOfferings;
                _instance.WriteHewamToPersistentBlessing(true);
            }
            else
            {
                _instance._miniShrineGoldOfferingsToday = 0;
                _instance.WriteHewamToPersistentBlessing(false);
            }
            ExpansionCore.DebugInfo($"[VerraSacredChapel] DebugSetHewamBlessing({active}).");
        }

        public static void DebugSpawnMiniShrineInCurrentChapel()
        {
            if (_instance == null) return;
            _instance._miniShrineUnlockedToday = true;
            var gm = GridManager.Instance;
            if (gm != null && gm.LastRoom != null)
                _instance.TryEnsureMiniShrineInChapel(gm.LastRoom.transform);
        }
#endif

        private readonly List<int> _pendingOasisDripDraws = new List<int>(4);
        private PlayMakerFSM _planManagementFsm;
        private FsmInt _dailyDrawCountVar;
        private float _planMgmtRetryAt;
        private int _lastScheduledDripDraw;
        private int _lastObservedOasisInstances;
        private int _lastCheckedInstantiatedCount;

        private const string HewamBlessingDescription =
            "May this great house stand blest in hearth and hall.\nThe quiet gaze of the Hewam abides upon your estate.";

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
            ExpansionRegistry.DraftedRoomChanged += OnDraftedRoomChanged;
            ExpansionRegistry.RoomPlaced += OnRoomPlaced;
            SigilManager.RegisterPinkRoom("OASIS");
            SigilManager.RegisterPinkRoom("SACRED CHAPEL");
#if DEBUG
            DebugTools.DebugInspectorRegistry.Register(
                DebugTools.DebugInspectCategory.Misc,
                DebugTools.DebugViewerKind.BlueprintModal,
                "[Blessing] Blessing of the Hewam",
                () => DebugTools.DebugInspectorRegistry.ShowCardOverlay(
                    artResourceName: null,
                    eyebrow: "BLESSING OF THE",
                    title: "Hewam",
                    line1: "SHRINE BLESSING INSPECT TEXT",
                    line2: "",
                    body: HewamBlessingDescription),
                dedupeKey: "Misc::BlessingOfTheHewam",
                order: 160,
                sourceFile: "VerraSacredChapel.cs",
                sourceMethod: "HewamBlessingDescription");
#endif
        }

        private void OnRoomPlaced(Transform roomRoot, string roomName)
        {
            if (roomRoot == null || string.IsNullOrEmpty(roomName)) return;
            if (roomName.IndexOf("Chapel", StringComparison.OrdinalIgnoreCase) < 0) return;

            _placedChapelRoot = roomRoot;
            _nextBowlRetryTime = 0f;
            if (SigilManager.IsEquipped(RealmId.Verra))
            {
                World.TravelMementoDisplay.PreloadSculptedPropAsync(BowlResourceName, 0.0026f);
            }
        }

        public void OnNewDay(int dayNumber)
        {
            _tiersCompletedToday = 0;
            _insideChapel = false;
            _chapelMetadataPatched = false;
            _origChapelHeadline = null;
            _origChapelType = null;
            _origChapelDescription = null;
            _origChapelTextures.Clear();
            _nextMetaSyncTime = Time.unscaledTime + 0.53f;
            _nextBowlRetryTime = Time.unscaledTime + 0.13f;
            _placedChapelRoot = null;
            _dawnPreloadQueued = false;
            _dawnPreloadAt = Time.unscaledTime + 2.15f;
            _pinkCardPatchCursor = 0;
            _activeChapelBowl = null;
            _renderedDiceCountOnActiveBowl = 0;
            _cachedVanillaDieMesh = null;
            _cachedVanillaDieOutlineMesh = null;
            _cachedVanillaDieMat = null;
            _cachedVanillaDieOutlineMat = null;
            _cachedVanillaDieOutlineLocalOffset = Vector3.zero;
            _activeMiniShrine = null;
            _activeMiniShrineCoinSink = null;
            _miniShrineUnlockedToday = false;
            _miniShrineGoldOfferingsToday = 0;
            _blessingOfTheHewamToday = false;
            _majorLuckBonusToday = 0;
            _hewamPersistenceSynced = false;
            _hewamSyncAfterTime = Time.unscaledTime + 2.45f;
            _uiOverlayCamGo = null;
            _shrineMenuGo = null;
            _shrineMenuFsm = null;
            _shrineTextWindowGo = null;
            _shrineUseBtnFsm = null;
            _shrineGoldNumFsm = null;
            _shrineGoldNumTmp = null;
            _blessingSplashGo = null;
            _blessingSplashFsm = null;
            _blessingMenuGo = null;
            _blessingPopupGo = null;
            _blessingSetFsm = null;
            _shrineCam1Tf = null;
            _shrineCam2Tf = null;
            _shrineResetCam1Tf = null;
            _shrineResetCam2Tf = null;
            _shrinePoseCached = false;
            _origOfferingClickRef = null;
            _miniShrineMenuOpen = false;
            _miniShrineMenuOpenedAt = 0f;
            _interceptedCurrentConfirmation = false;
            _hewamUiCloned = false;
            _luckCalcFsm = null;
            _luckIntVar = null;
            _cachedMainCam = null;
            _pendingOasisDripDraws.Clear();
            _planManagementFsm = null;
            _dailyDrawCountVar = null;
            _planMgmtRetryAt = 0f;
            _lastScheduledDripDraw = 0;
            _lastObservedOasisInstances = 0;
            _lastCheckedInstantiatedCount = 0;
            DestroySpawnedBowls();
            NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
            NativeBlueprintUi.SetWorldHoverCursor(MiniShrineHoverKey, false);
        }

        public string GetStatusLine()
        {
            if (!SigilManager.IsEquipped(RealmId.Verra))
                return "Dormant";
            if (_tiersCompletedToday >= 4)
                return "The turtle basin rests full until dawn.";
            return "A warm rose-gold stillness follows your steps toward the Chapel.";
        }

        public bool CanActivateNow(out string reasonIfNot)
        {
            reasonIfNot = "Make offerings directly at the Chapel's stone altar.";
            return false;
        }

        public void Activate() { }

        /// <summary>
        /// Direct, zero-popup offering when clicking the Turtle Offering Bowl atop the Chapel altar.
        /// </summary>
        private void TryOfferPairOfDiceAtAltar()
        {
            if (!SigilManager.IsEquipped(RealmId.Verra)) return;

            if (_tiersCompletedToday >= 4)
                return;

            int dice = GameBridge.Count("Bones");
            if (dice < 2)
            {
                World.NativeItemFoundShowcase.PlaySoftClickSound();
                return;
            }

            if (!GameBridge.Give("Bones", -2, sound: true))
                return;

            _tiersCompletedToday++;
            SyncOfferedDiceInActiveBowl();

            // Sacred Chapel harmonic escalation via Blessings of the Ajeran parallel stems
            World.ExpansionAudioService.PlayVanillaGroup("Blessings of the Ajeran", fadeIn: 5.0f, oncePerDay: false, targetVolume: 0.22f);
            if (_tiersCompletedToday <= 2)
            {
                World.ExpansionAudioService.StartParallelStem("Blessings of the Ajeran", "Blessings of the Ajeran B", true);
            }
            else
            {
                World.ExpansionAudioService.StartParallelStem("Blessings of the Ajeran", "Blessings of the Ajeran C", true);
                World.ExpansionAudioService.PlayOneShot2D("Altar Rising", 0.58f, 1.0f, World.MixerBus.BackgroundFx);
            }

            switch (_tiersCompletedToday)
            {
                case 1:
                    ApplyMajorLuckBlessing(MajorLuckTierBonus);
                    World.ExpansionAudioService.PlayOneShot2D("Altar Rising", 0.50f, 1.06f, World.MixerBus.BackgroundFx);
                    NativeBlueprintUi.ShowDraftPoolBanner(
                        "YOU HAVE RECEIVED",
                        "MAJOR LUCK",
                        "FORTUNE SMILES",
                        "FOR THE REST OF TODAY",
                        holdSeconds: 2.8f);
                    break;

                case 2:
                    ScheduleOasisPoolOffer(2);
                    NativeBlueprintUi.ShowDraftPoolBanner(
                        "YOU HAVE ADDED",
                        "OASIS",
                        "+2 COPIES",
                        "TO TODAY'S DRAFT POOL",
                        holdSeconds: 2.8f);
                    break;

                case 3:
                    _miniShrineUnlockedToday = true;
                    World.ExpansionAudioService.PlayOneShot2D("Altar Rising", 0.56f, 1.0f, World.MixerBus.BackgroundFx);
                    var gm = GridManager.Instance;
                    if (gm != null && gm.LastRoom != null)
                        TryEnsureMiniShrineInChapel(gm.LastRoom.transform);
                    break;

                case 4:
                    ScheduleOasisPoolOffer(2);
                    NativeBlueprintUi.ShowDraftPoolBanner(
                        "YOU HAVE ADDED",
                        "OASIS",
                        "+2 COPIES",
                        "TO TODAY'S DRAFT POOL",
                        holdSeconds: 2.8f);
                    break;
            }

            ExpansionCore.DebugInfo($"[VerraSacredChapel] Completed direct altar offering tier {_tiersCompletedToday}/4.");
        }

        private void OnDraftedRoomChanged(string roomName)
        {
            try
            {
                TryProcessPendingOasisDrips();

                _insideChapel = !string.IsNullOrEmpty(roomName) &&
                                roomName.IndexOf("Chapel", StringComparison.OrdinalIgnoreCase) >= 0;

                if (!_insideChapel)
                {
                    _activeChapelBowl = null;
                    _activeMiniShrine = null;
                    _activeMiniShrineCoinSink = null;
                    _renderedDiceCountOnActiveBowl = 0;
                    NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                    NativeBlueprintUi.SetWorldHoverCursor(MiniShrineHoverKey, false);
                    return;
                }

                if (SigilManager.IsEquipped(RealmId.Verra))
                {
                    // Quietly preload WEST SECTOR AddressablesMeshData so Tier 3 Mini-Shrine clones with zero hitch
                    BluePrinceFramework.Assets.VanillaMeshProvider.Instance.RequestAsset(MiniShrineAddressablesKey);

                    var gm = GridManager.Instance;
                    if (gm != null && gm.LastRoom != null)
                    {
                        _placedChapelRoot = gm.LastRoom.transform;
                        TryEnsureTurtleBowlInChapel(gm.LastRoom.transform, allowSyncFallback: false);
                        if (_miniShrineUnlockedToday)
                            TryEnsureMiniShrineInChapel(gm.LastRoom.transform, allowSyncFallback: false);
                    }

                    if (!_chapelMetadataPatched)
                        SyncChapelEngineMetadata(true, maxTexturesThisFrame: 1);
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[VerraSacredChapel] OnDraftedRoomChanged error: {ex.Message}");
            }
        }

        public void OnUpdate()
        {
            try
            {
                if (GridManager.Instance == null || BluePrinceFramework.Persistence.QuickSaveRuntimeGate.IsQuickLoadActive) return;

                if (_miniShrineMenuOpen)
                    TickMiniShrineMenuSession();

                if (!_hewamPersistenceSynced && Time.unscaledTime >= _hewamSyncAfterTime)
                {
                    if (SyncPersistedHewamBlessingOnDawn())
                        _hewamPersistenceSynced = true;
                    else
                        _hewamSyncAfterTime = Time.unscaledTime + 0.45f;
                }

                bool verraEquipped = SigilManager.IsEquipped(RealmId.Verra);

                // Pre-warm Chapel bowl off-thread once post-load dawn settles so first draft is instant
                if (verraEquipped && !_dawnPreloadQueued && Time.unscaledTime >= _dawnPreloadAt)
                {
                    _dawnPreloadQueued = true;
                    World.TravelMementoDisplay.PreloadSculptedPropAsync(BowlResourceName, 0.0026f);
                }

                // Finish staggered 1-texture-per-frame pink card recoloring without GPU ReadPixels spikes
                if (verraEquipped && !_chapelMetadataPatched && _pinkCardPatchCursor > 0)
                {
                    SyncChapelEngineMetadata(true, maxTexturesThisFrame: 1);
                }

                if (Time.unscaledTime >= _nextMetaSyncTime)
                {
                    _nextMetaSyncTime = Time.unscaledTime + 1.0f;

                    if (_pendingOasisDripDraws.Count > 0)
                        TryProcessPendingOasisDrips();

                    if (verraEquipped != _chapelMetadataPatched)
                        SyncChapelEngineMetadata(verraEquipped, maxTexturesThisFrame: 1);
                    else if (verraEquipped && NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen())
                        RefreshLiveBlueprintChapelTiles(true);
                }

                // Progressive pre-door-open spawn: place the Turtle Bowl the instant Chapel is drafted & ready
                if (verraEquipped && _placedChapelRoot != null && _placedChapelRoot.gameObject.activeInHierarchy &&
                    (_activeChapelBowl == null || (_miniShrineUnlockedToday && _activeMiniShrine == null)) &&
                    Time.unscaledTime >= _nextBowlRetryTime)
                {
                    _nextBowlRetryTime = Time.unscaledTime + 0.12f;
                    if (_activeChapelBowl == null)
                        TryEnsureTurtleBowlInChapel(_placedChapelRoot, allowSyncFallback: false);
                    if (_miniShrineUnlockedToday && _activeMiniShrine == null)
                        TryEnsureMiniShrineInChapel(_placedChapelRoot, allowSyncFallback: false);
                }

                if (!verraEquipped || !_insideChapel)
                {
                    NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                    NativeBlueprintUi.SetWorldHoverCursor(MiniShrineHoverKey, false);
                    return;
                }

                // Fallback retry if player entered a Chapel that wasn't tracked via RoomPlaced
                if ((_activeChapelBowl == null || (_miniShrineUnlockedToday && _activeMiniShrine == null)) && Time.unscaledTime >= _nextBowlRetryTime)
                {
                    _nextBowlRetryTime = Time.unscaledTime + 0.15f;
                    var gm = GridManager.Instance;
                    if (gm != null && gm.LastRoom != null)
                    {
                        _placedChapelRoot = gm.LastRoom.transform;
                        if (_activeChapelBowl == null)
                            TryEnsureTurtleBowlInChapel(gm.LastRoom.transform, allowSyncFallback: false);
                        if (_miniShrineUnlockedToday && _activeMiniShrine == null)
                            TryEnsureMiniShrineInChapel(gm.LastRoom.transform, allowSyncFallback: false);
                    }
                }

                if (_miniShrineMenuOpen || NativeBlueprintUi.HasActiveModal || NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen())
                {
                    NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                    NativeBlueprintUi.SetWorldHoverCursor(MiniShrineHoverKey, false);
                    return;
                }

                bool canUseMiniShrine = _miniShrineUnlockedToday && _activeMiniShrine != null && !HasAnyActiveBlessing();
                bool hoveringShrine = canUseMiniShrine && IsAimingAtMiniShrine();
                bool hoveringAltar = !hoveringShrine && _tiersCompletedToday < 4 && IsAimingAtChapelAltar();
                NativeBlueprintUi.SetWorldHoverCursor(MiniShrineHoverKey, hoveringShrine);
                NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, hoveringAltar);

                if (Input.GetMouseButtonDown(0) || Input.GetKeyDown(KeyCode.E) || BluePrinceFramework.Interaction.ExpansionInputService.IsWorldInteractDown())
                {
                    if (hoveringShrine)
                        TryOpenMiniShrineMenu();
                    else if (hoveringAltar)
                        TryOfferPairOfDiceAtAltar();
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[VerraSacredChapel] OnUpdate error: {ex.Message}");
            }
        }


        // --------------------------------------------------------------------
        // Sculpted Cel-Shaded Verra Turtle Offering Bowl on the Chapel Altar
        // --------------------------------------------------------------------
        private void TryEnsureTurtleBowlInChapel(Transform roomRoot, bool allowSyncFallback = true)
        {
            if (roomRoot == null) return;

            var existing = GameBridge.FindDeep(roomRoot, BowlObjectName);
            if (existing != null)
            {
                _activeChapelBowl = existing.gameObject;
                SyncOfferedDiceInActiveBowl();
                return;
            }

            if (!allowSyncFallback && !World.TravelMementoDisplay.IsSculptedPropReady(BowlResourceName, 0.0026f))
                return;

            if (!TryFindChapelAltarSurface(roomRoot, out Vector3 worldPos, out Quaternion worldRot))
                return;

            try
            {
                var master = World.TravelMementoDisplay.FindNativeMaterial(roomRoot, "Bequest__MasterMaterial");
                var outline = World.TravelMementoDisplay.FindNativeMaterial(roomRoot, "Outline");
                if (master == null) return;

                Transform parent = roomRoot.Find("_CULLABLE") ?? roomRoot;
                var bowlRoot = World.TravelMementoDisplay.SpawnSculptedProp(
                    BowlObjectName,
                    BowlResourceName,
                    parent,
                    worldPos,
                    worldRot,
                    master,
                    outline,
                    outlineThickness: 0.0026f,
                    colliderSize: new Vector3(0.56f, 0.34f, 0.62f),
                    colliderCenter: new Vector3(0f, 0.14f, 0.02f));
                if (bowlRoot == null) return;

                bowlRoot.transform.localScale = Vector3.one * BowlScale;
                _spawnedBowls.Add(bowlRoot);
                _activeChapelBowl = bowlRoot;
                _renderedDiceCountOnActiveBowl = 0;
                SyncOfferedDiceInActiveBowl();

                ExpansionCore.DebugInfo($"[VerraSacredChapel] Placed Turtle Offering Bowl on Chapel altar at {worldPos}.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[VerraSacredChapel] Failed spawning Turtle Offering Bowl: {ex.Message}");
            }
        }

        private bool TryResolveVanillaDieAssets(Transform roomRoot)
        {
            if (_cachedVanillaDieMesh != null && _cachedVanillaDieMat != null)
                return true;

            if (EnsureUiOverlayRoot())
            {
                var overlayTf = _uiOverlayCamGo.transform;
                Transform templateTf = overlayTf.Find(VanillaIvoryDiceTemplatePath)
                    ?? overlayTf.Find(VanillaIvoryDiceFallbackPath);
                if (templateTf != null)
                {
                    var mf = templateTf.GetComponent<MeshFilter>();
                    var mr = templateTf.GetComponent<MeshRenderer>();
                    if (mf != null && mf.sharedMesh != null)
                        _cachedVanillaDieMesh = mf.sharedMesh;
                    if (mr != null && mr.sharedMaterial != null)
                        _cachedVanillaDieMat = mr.sharedMaterial;

                    var outTf = templateTf.Find("OUT_Ivory Cube");
                    if (outTf != null)
                    {
                        var outMf = outTf.GetComponent<MeshFilter>();
                        var outMr = outTf.GetComponent<MeshRenderer>();
                        if (outMf != null && outMf.sharedMesh != null)
                            _cachedVanillaDieOutlineMesh = outMf.sharedMesh;
                        if (outMr != null && outMr.sharedMaterial != null)
                            _cachedVanillaDieOutlineMat = outMr.sharedMaterial;
                        _cachedVanillaDieOutlineLocalOffset = outTf.localPosition;
                    }
                }
            }

            if (_cachedVanillaDieMat == null && roomRoot != null)
                _cachedVanillaDieMat = World.TravelMementoDisplay.FindNativeMaterial(roomRoot, "Bequest__MasterMaterial");
            if (_cachedVanillaDieOutlineMat == null && roomRoot != null)
                _cachedVanillaDieOutlineMat = World.TravelMementoDisplay.FindNativeMaterial(roomRoot, "Outline");

            if (_cachedVanillaDieMesh == null)
            {
                var allMeshes = Resources.FindObjectsOfTypeAll<Mesh>();
                if (allMeshes != null)
                {
                    for (int i = 0; i < allMeshes.Length; i++)
                    {
                        var m = allMeshes[i];
                        if (m == null) continue;
                        if (_cachedVanillaDieMesh == null && string.Equals(m.name, "Ivory Cube", StringComparison.Ordinal))
                            _cachedVanillaDieMesh = m;
                        else if (_cachedVanillaDieOutlineMesh == null && string.Equals(m.name, "OUT_Ivory Cube", StringComparison.Ordinal))
                            _cachedVanillaDieOutlineMesh = m;
                        if (_cachedVanillaDieMesh != null && _cachedVanillaDieOutlineMesh != null)
                            break;
                    }
                }
            }

            return _cachedVanillaDieMesh != null && _cachedVanillaDieMat != null;
        }

        private void SyncOfferedDiceInActiveBowl()
        {
            if (_activeChapelBowl == null) return;
            int targetDice = Mathf.Clamp(_tiersCompletedToday * 2, 0, BasinDiceLocalPositions.Length);
            if (targetDice <= _renderedDiceCountOnActiveBowl) return;

            Transform roomRoot = _activeChapelBowl.transform.root;
            if (!TryResolveVanillaDieAssets(roomRoot)) return;

            Bounds meshBounds = _cachedVanillaDieMesh.bounds;
            float rawSize = Mathf.Max(meshBounds.size.x, Mathf.Max(meshBounds.size.y, meshBounds.size.z));
            if (rawSize < 0.001f) rawSize = 0.0441f;
            float dieScale = BasinDieLocalSize / rawSize;
            float dieHalfHeight = BasinDieLocalSize * 0.5f;
            Vector3 centerOffset = -meshBounds.center * dieScale;

            int lightLayer = LayerMask.NameToLayer("Light Layer 1");
            int noLightLayer = LayerMask.NameToLayer("NO LIGHT");

            for (int i = _renderedDiceCountOnActiveBowl; i < targetDice; i++)
            {
                string dieName = $"CotR_OfferedDie_{i}";
                if (_activeChapelBowl.transform.Find(dieName) != null)
                    continue;

                var diePivot = new GameObject(dieName);
                diePivot.transform.SetParent(_activeChapelBowl.transform, false);
                diePivot.transform.localPosition = BasinDiceLocalPositions[i] + new Vector3(0f, dieHalfHeight, 0f);
                diePivot.transform.localRotation = Quaternion.Euler(0f, BasinDiceYaws[i], 0f) * Quaternion.Euler(BasinDiceFaceEulers[i]);

                var meshGo = new GameObject("IvoryCube");
                if (lightLayer >= 0) meshGo.layer = lightLayer;
                meshGo.transform.SetParent(diePivot.transform, false);
                meshGo.transform.localPosition = centerOffset;
                meshGo.transform.localRotation = Quaternion.identity;
                meshGo.transform.localScale = Vector3.one * dieScale;
                meshGo.AddComponent<MeshFilter>().sharedMesh = _cachedVanillaDieMesh;
                var mr = meshGo.AddComponent<MeshRenderer>();
                mr.sharedMaterial = _cachedVanillaDieMat;
                mr.shadowCastingMode = ShadowCastingMode.On;
                mr.receiveShadows = true;

                if (_cachedVanillaDieOutlineMesh != null && _cachedVanillaDieOutlineMat != null)
                {
                    var outGo = new GameObject("OUT_IvoryCube");
                    if (noLightLayer >= 0) outGo.layer = noLightLayer;
                    outGo.transform.SetParent(meshGo.transform, false);
                    outGo.transform.localPosition = _cachedVanillaDieOutlineLocalOffset;
                    outGo.transform.localRotation = Quaternion.identity;
                    outGo.transform.localScale = Vector3.one;
                    outGo.AddComponent<MeshFilter>().sharedMesh = _cachedVanillaDieOutlineMesh;
                    var outMr = outGo.AddComponent<MeshRenderer>();
                    outMr.sharedMaterial = _cachedVanillaDieOutlineMat;
                    outMr.shadowCastingMode = ShadowCastingMode.Off;
                    outMr.receiveShadows = false;
                }
            }
            _renderedDiceCountOnActiveBowl = targetDice;
        }

        /// <summary>
        /// Dynamically resolves the exact center-front tabletop surface of the Chapel's real stone altar
        /// using its flanking `Triple CandleStick` props (or `Chapel Altar` bounds + downward raycast),
        /// guaranteeing flush placement in any room rotation!
        /// </summary>
        private static bool TryFindChapelAltarSurface(Transform roomRoot, out Vector3 worldPos, out Quaternion worldRot)
        {
            worldPos = Vector3.zero;
            worldRot = Quaternion.identity;
            if (roomRoot == null) return false;

            var renderers = roomRoot.GetComponentsInChildren<Renderer>(true);
            var candleBounds = new List<Bounds>();
            bool hasCentralAltar = false;
            Bounds centralAltarBounds = default;
            bool hasAltarBounds = false;
            Bounds altarBounds = default;

            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                string n = r.gameObject.name ?? "";
                if (n.StartsWith("OUT_", StringComparison.OrdinalIgnoreCase) ||
                    n.StartsWith("INK_", StringComparison.OrdinalIgnoreCase)) continue;

                if (n.IndexOf("Triple CandleStick", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (r.bounds.size.sqrMagnitude > 0.001f)
                        candleBounds.Add(r.bounds);
                }
                else if (string.Equals(n, "Central Altar", StringComparison.OrdinalIgnoreCase))
                {
                    if (r.bounds.size.sqrMagnitude > 0.01f)
                    {
                        centralAltarBounds = r.bounds;
                        hasCentralAltar = true;
                    }
                }
                else if (n.IndexOf("Chapel Altar", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (r.bounds.size.sqrMagnitude > 0.01f)
                    {
                        if (!hasAltarBounds) { altarBounds = r.bounds; hasAltarBounds = true; }
                        else altarBounds.Encapsulate(r.bounds);
                    }
                }
            }

            Vector3 roomCenter = roomRoot.position;

            // Tier 1 (Exact!): Midpoint of the two `Triple CandleStick EXP` candelabras resting on the altar top,
            // shifted forward 0.188m perpendicularly onto the open front crimson runner cloth (Z~3.060 in Chapel local)
            // so the 0.62x bowl rests 100% on flat cloth (Z>=2.912) with 4.6-6.7cm clearance from all wax candles,
            // and seated at Central Altar's crimson cloth top Y (1.019m + 1mm; fallback candelabra base + 9mm cloth).
            if (candleBounds.Count >= 2)
            {
                Bounds a = candleBounds[0];
                Bounds b = candleBounds[1];
                Vector3 mid = (a.center + b.center) * 0.5f;
                float clothTopY = hasCentralAltar
                    ? centralAltarBounds.max.y + 0.001f
                    : Mathf.Min(a.min.y, b.min.y) + 0.009f;

                Vector3 toCenter = roomCenter - mid;
                toCenter.y = 0f;
                Vector3 along = b.center - a.center;
                along.y = 0f;

                Vector3 toAisle;
                if (along.sqrMagnitude > 0.01f)
                {
                    toAisle = Vector3.Cross(Vector3.up, along).normalized;
                    if (Vector3.Dot(toAisle, toCenter) < 0f)
                        toAisle = -toAisle;
                }
                else
                {
                    toAisle = toCenter.sqrMagnitude > 0.001f ? toCenter.normalized : -roomRoot.right;
                }

                Vector3 candidate = new Vector3(mid.x, clothTopY, mid.z) + toAisle * 0.188f;
                worldPos = candidate;
                worldRot = Quaternion.LookRotation(toAisle, Vector3.up);
                return true;
            }

            // Tier 1b: `Central Altar` mesh bounds directly (tabletop + crimson cloth runner)
            if (hasCentralAltar)
            {
                Vector3 c = centralAltarBounds.center;
                Vector3 toAisle = roomCenter - c;
                toAisle.y = 0f;
                if (toAisle.sqrMagnitude < 0.001f) toAisle = -roomRoot.right;
                toAisle.Normalize();

                float clothTopY = centralAltarBounds.max.y + 0.001f;
                worldPos = new Vector3(c.x, clothTopY, c.z) + toAisle * 0.122f;
                worldRot = Quaternion.LookRotation(toAisle, Vector3.up);
                return true;
            }

            // Tier 2: `Chapel Altar` mesh bounds + downward surface raycast
            if (hasAltarBounds)
            {
                Vector3 c = altarBounds.center;
                Vector3 toAisle = roomCenter - c;
                toAisle.y = 0f;
                if (toAisle.sqrMagnitude < 0.001f) toAisle = -roomRoot.right;
                toAisle.Normalize();

                float approxTableY = roomCenter.y + 1.02f;
                Vector3 candidate = new Vector3(c.x, approxTableY, c.z) + toAisle * 1.20f;
                if (TrySnapToAltarTop(candidate, approxTableY, out float snappedY))
                    candidate.y = snappedY;

                worldPos = candidate;
                worldRot = Quaternion.LookRotation(toAisle, Vector3.up);
                return true;
            }

            return false;
        }

        private static bool TrySnapToAltarTop(Vector3 xzAnchor, float expectedY, out float hitY)
        {
            hitY = expectedY;
            Vector3 origin = new Vector3(xzAnchor.x, expectedY + 0.35f, xzAnchor.z);
            if (Physics.Raycast(origin, Vector3.down, out var hit, 0.70f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                if (Mathf.Abs(hit.point.y - expectedY) <= 0.16f)
                {
                    hitY = hit.point.y;
                    return true;
                }
            }
            return false;
        }

        private void DestroySpawnedBowls()
        {
            for (int i = 0; i < _spawnedBowls.Count; i++)
            {
                if (_spawnedBowls[i] != null)
                    Object.Destroy(_spawnedBowls[i]);
            }
            _spawnedBowls.Clear();
        }

        // --------------------------------------------------------------------
        // Tier 3 Reward: Miniature Outer Room Shrine Statue (Full Shrine + 46g x 2 -> Hewam)
        // --------------------------------------------------------------------
        private void TryEnsureMiniShrineInChapel(Transform roomRoot, bool allowSyncFallback = true)
        {
            if (roomRoot == null) return;

            var existing = GameBridge.FindDeep(roomRoot, MiniShrineObjectName);
            if (existing != null)
            {
                _activeMiniShrine = existing.gameObject;
                EnsureMiniShrineCoinSink(_activeMiniShrine.transform);
                EnsureMiniShrineChildrenActive(_activeMiniShrine.transform);
                return;
            }

            if (!EnsureMiniShrineMeshesBuilt())
                return;

            if (!TryFindChapelMiniShrineSurface(roomRoot, out Vector3 worldPos, out Quaternion worldRot))
                return;

            try
            {
                var master = World.TravelMementoDisplay.FindNativeMaterial(roomRoot, "Bequest__MasterMaterial");
                var outline = World.TravelMementoDisplay.FindNativeMaterial(roomRoot, "Outline");
                if (master == null) return;

                Transform parent = roomRoot.Find("_CULLABLE") ?? roomRoot;
                var shrineRoot = SpawnRuntimeMiniShrineProp(
                    MiniShrineObjectName,
                    parent,
                    worldPos,
                    worldRot,
                    master,
                    outline,
                    colliderSize: new Vector3(0.62f, 0.68f, 0.48f),
                    colliderCenter: new Vector3(0f, 0.34f, 0f));
                if (shrineRoot == null) return;

                // Bind native Stone_Master (matching the Outer Room Shrine Statue's exact stone shading)
                ApplyMiniShrineStoneMaterial(shrineRoot.transform, roomRoot);

                _spawnedBowls.Add(shrineRoot);
                _activeMiniShrine = shrineRoot;
                EnsureMiniShrineCoinSink(shrineRoot.transform);

                ExpansionCore.DebugInfo($"[VerraSacredChapel] Spawned miniature Outer Room Shrine statue (cloned at runtime) at {worldPos}.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[VerraSacredChapel] Failed spawning Chapel Mini-Shrine: {ex.Message}");
            }
        }

        private static bool EnsureMiniShrineMeshesBuilt()
        {
            if (_cachedMiniShrineMainMesh != null) return true;
            var provider = BluePrinceFramework.Assets.VanillaMeshProvider.Instance;
            provider.RequestAsset(MiniShrineAddressablesKey);
            if (!provider.IsAssetReady(MiniShrineAddressablesKey)) return false;

            if (!provider.TryGetMesh(MiniShrineAddressablesKey, "Shrine Statue", out var srcMesh) || srcMesh == null)
                return false;

            var mg = provider.GetManagedMesh(srcMesh);
            if (mg == null || mg.Verts == null || mg.Verts.Length == 0) return false;

            float cx = 0.5f * (mg.Min.x + mg.Max.x);
            float minY = mg.Min.y;
            float cz = 0.5f * (mg.Min.z + mg.Max.z);
            float scale = 0.640f / Mathf.Max(1e-5f, mg.Max.y - mg.Min.y);

            int vc = mg.Verts.Length;
            var verts = new Vector3[vc];
            var norms = new Vector3[vc];
            var uv2 = new Vector2[vc];
            var allTris = new List<int>(vc * 3);

            for (int i = 0; i < vc; i++)
            {
                var v = mg.Verts[i];
                // Vanilla Shrine Statue in WEST SECTOR.asset faces +Z; rotate 180 deg around Y (det = +1)
                // so its front faces -Z, matching TryFindChapelMiniShrineSurface, CoinSink, and SHRINE MENU camera.
                var p = new Vector3(-(v.x - cx) * scale, (v.y - minY) * scale, -(v.z - cz) * scale);
                verts[i] = p;
                var n = mg.Normals[i];
                norms[i] = n.sqrMagnitude > 1e-6f ? new Vector3(-n.x, n.y, -n.z).normalized : Vector3.up;
                // Rough-stone UV2 swatch matching Bequest__MasterMaterial
                uv2[i] = new Vector2(0.435f, 0.375f);
            }
            for (int s = 0; s < mg.SubTris.Length; s++)
            {
                var st = mg.SubTris[s];
                if (st == null) continue;
                for (int k = 0; k < st.Length; k++) allTris.Add(st[k]);
            }

            var mainMesh = new Mesh
            {
                name = "CotR_Verra_MiniShrine_Main",
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            mainMesh.SetVertices(verts);
            mainMesh.SetNormals(norms);
            mainMesh.SetUVs(0, mg.Uv0);
            mainMesh.SetUVs(1, uv2);
            mainMesh.SetUVs(2, uv2);
            mainMesh.SetTriangles(allTris.ToArray(), 0);
            mainMesh.RecalculateBounds();
            _cachedMiniShrineMainMesh = mainMesh;

            // Smooth inverted-hull outline (0.0020m)
            var acc = new Dictionary<(int, int, int), Vector3>(vc);
            for (int i = 0; i < vc; i++)
            {
                var p = verts[i];
                var key = ((int)Math.Round(p.x * 1000f), (int)Math.Round(p.y * 1000f), (int)Math.Round(p.z * 1000f));
                acc[key] = acc.TryGetValue(key, out var cur) ? cur + norms[i] : norms[i];
            }
            var hVerts = new Vector3[vc];
            for (int i = 0; i < vc; i++)
            {
                var p = verts[i];
                var key = ((int)Math.Round(p.x * 1000f), (int)Math.Round(p.y * 1000f), (int)Math.Round(p.z * 1000f));
                Vector3 d = acc[key];
                d = d.sqrMagnitude > 1e-6f ? d.normalized : norms[i];
                hVerts[i] = p + d * 0.0020f;
            }
            var hTris = new int[allTris.Count];
            for (int i = 0; i + 2 < allTris.Count; i += 3)
            {
                hTris[i] = allTris[i];
                hTris[i + 1] = allTris[i + 2];
                hTris[i + 2] = allTris[i + 1];
            }
            var hullMesh = new Mesh
            {
                name = "CotR_Verra_MiniShrine_OUT",
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            hullMesh.SetVertices(hVerts);
            hullMesh.SetTriangles(hTris, 0);
            hullMesh.RecalculateNormals();
            hullMesh.RecalculateBounds();
            _cachedMiniShrineHullMesh = hullMesh;
            return true;
        }

        private static GameObject SpawnRuntimeMiniShrineProp(
            string name,
            Transform parent,
            Vector3 worldPos,
            Quaternion worldRot,
            Material master,
            Material outline,
            Vector3 colliderSize,
            Vector3 colliderCenter)
        {
            var root = new GameObject(name);
            root.transform.SetParent(parent, false);
            root.transform.position = worldPos;
            root.transform.rotation = worldRot;

            int lightLayer = LayerMask.NameToLayer("Light Layer 1");
            int noLightLayer = LayerMask.NameToLayer("NO LIGHT");

            var meshGo = new GameObject("Mesh");
            meshGo.layer = lightLayer >= 0 ? lightLayer : 9;
            meshGo.transform.SetParent(root.transform, false);
            meshGo.AddComponent<MeshFilter>().sharedMesh = _cachedMiniShrineMainMesh;
            var mr = meshGo.AddComponent<MeshRenderer>();
            mr.sharedMaterial = master;
            mr.shadowCastingMode = ShadowCastingMode.On;
            mr.receiveShadows = true;

            if (_cachedMiniShrineHullMesh != null && outline != null)
            {
                var outGo = new GameObject("OUT_Mesh");
                if (noLightLayer >= 0) outGo.layer = noLightLayer;
                outGo.transform.SetParent(root.transform, false);
                outGo.AddComponent<MeshFilter>().sharedMesh = _cachedMiniShrineHullMesh;
                var omr = outGo.AddComponent<MeshRenderer>();
                omr.sharedMaterial = outline;
                omr.shadowCastingMode = ShadowCastingMode.Off;
                omr.receiveShadows = false;
            }

            var bc = root.AddComponent<BoxCollider>();
            bc.isTrigger = true;
            bc.size = colliderSize;
            bc.center = colliderCenter;
            return root;
        }

        private void ApplyMiniShrineStoneMaterial(Transform shrineRoot, Transform roomRoot)
        {
            if (shrineRoot == null) return;
            var meshTf = shrineRoot.Find("Mesh");
            var mr = meshTf != null ? meshTf.GetComponent<MeshRenderer>() : null;
            if (mr == null) return;

            // Use Bequest__MasterMaterial (whose _DirtTex is Materials_Atlas, matching ComputeBoxUv2's
            // rough-stone UV2 swatch) tinted to the exact vanilla Shrine Statue Color_Atlas stone grey (118,118,118)
            // — never Stone_Master, whose _DirtTex is wallpaper_atlas and prints floral wallpaper onto custom UV2s!
            if (_miniShrineStoneMat == null)
            {
                var master = BluePrinceFramework.Assets.BequestMaterialLibrary.GetBequestMaster();
                if (master != null)
                {
                    _miniShrineStoneMat = BluePrinceFramework.Assets.BequestMaterialLibrary.CreateBequestMaterial(
                        "CotR_MiniShrine_CarvedStone",
                        new Color(0.50f, 0.51f, 0.54f, 1f),
                        colorTex: null,
                        specularOpacity: 0.0f,
                        explicitMaster: master);
                    if (_miniShrineStoneMat.HasProperty("_OpacityDirt"))
                        _miniShrineStoneMat.SetFloat("_OpacityDirt", 0.42f);
                    if (_miniShrineStoneMat.HasProperty("_OpacityHashes"))
                        _miniShrineStoneMat.SetFloat("_OpacityHashes", 0.55f);
                }
            }

            if (_miniShrineStoneMat != null)
                mr.sharedMaterial = _miniShrineStoneMat;
        }

        private void EnsureMiniShrineCoinSink(Transform shrineRoot)
        {
            if (shrineRoot == null) return;
            var existing = shrineRoot.Find("CotR_MiniShrine_CoinSink");
            if (existing != null)
            {
                _activeMiniShrineCoinSink = existing.gameObject;
                return;
            }
            var sink = new GameObject("CotR_MiniShrine_CoinSink");
            sink.transform.SetParent(shrineRoot, false);
            sink.transform.localPosition = new Vector3(0f, 0.23f, -0.10f);
            _activeMiniShrineCoinSink = sink;
        }

        private static void EnsureMiniShrineChildrenActive(Transform shrineRoot)
        {
            if (shrineRoot == null) return;
            string[] names = { "Mesh", "OUT_Mesh" };
            for (int i = 0; i < names.Length; i++)
            {
                var ch = shrineRoot.Find(names[i]);
                if (ch != null && !ch.gameObject.activeSelf)
                    ch.gameObject.SetActive(true);
            }
        }

        private static bool TryFindChapelMiniShrineSurface(Transform roomRoot, out Vector3 worldPos, out Quaternion worldRot)
        {
            worldPos = Vector3.zero;
            worldRot = Quaternion.identity;
            if (roomRoot == null) return false;

            // Preferred: rest cleanly atop the Chapel's right-flank side table (`Collider Chapel Table Side R`)
            var sideTableTf = GameBridge.FindDeep(roomRoot, "Collider Chapel Table Side R")
                           ?? GameBridge.FindDeep(roomRoot, "Collider Chapel Table Side L");
            if (sideTableTf != null)
            {
                var box = sideTableTf.GetComponent<BoxCollider>();
                if (box != null)
                {
                    Bounds b = box.bounds;
                    Vector3 center = new Vector3(b.center.x, b.max.y + 0.002f, b.center.z);
                    Vector3 toCenter = roomRoot.position - center;
                    toCenter.y = 0f;
                    if (toCenter.sqrMagnitude < 0.01f) toCenter = roomRoot.forward;
                    toCenter.Normalize();
                    // Baked Mini-Shrine mesh front faces -Z -> align -forward toward aisle so statue faces the room
                    worldPos = center;
                    worldRot = Quaternion.LookRotation(-toCenter, Vector3.up);
                    return true;
                }
            }

            // Fallback: offset neatly to the right of the central Chapel altar
            if (TryFindChapelAltarSurface(roomRoot, out Vector3 altarPos, out Quaternion altarRot))
            {
                Vector3 right = altarRot * Vector3.right;
                Vector3 candidate = altarPos + right * 2.20f;
                if (Physics.Raycast(candidate + Vector3.up * 0.6f, Vector3.down, out var hit, 1.5f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    candidate.y = hit.point.y + 0.002f;
                worldPos = candidate;
                worldRot = altarRot * Quaternion.Euler(0f, 180f, 0f);
                return true;
            }

            return false;
        }

        private void ApplyMajorLuckBlessing(int delta)
        {
            if (delta <= 0) return;
            try
            {
                if (_luckIntVar == null)
                {
                    var sys = GameBridge.FindSceneObject("__SYSTEM");
                    var luckTf = sys != null ? sys.transform.Find("Luck Calculator") : null;
                    if (luckTf != null)
                    {
                        var fsms = luckTf.GetComponents<PlayMakerFSM>();
                        for (int i = 0; i < fsms.Length; i++)
                        {
                            var v = fsms[i]?.FsmVariables?.FindFsmInt("LUCK");
                            if (v != null)
                            {
                                _luckCalcFsm = fsms[i];
                                _luckIntVar = v;
                                break;
                            }
                        }
                    }
                }

                if (_luckIntVar != null)
                {
                    _luckIntVar.Value += delta;
                    _majorLuckBonusToday += delta;
                    ExpansionCore.DebugInfo($"[VerraSacredChapel] Tier 1 Major Luck applied (+{delta} LUCK -> {_luckIntVar.Value}).");
                }
                else
                {
                    ExpansionCore.Log.Warning("[VerraSacredChapel] Could not locate '/__SYSTEM/Luck Calculator' LUCK variable.");
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[VerraSacredChapel] ApplyMajorLuckBlessing failed: {ex.Message}");
            }
        }

        private Camera GetMainCamera()
        {
            if (_cachedMainCam == null)
                _cachedMainCam = ExpansionSceneCache.GetFirstPersonCamera();
            return (_cachedMainCam != null && _cachedMainCam.isActiveAndEnabled) ? _cachedMainCam : null;
        }

        private IntPtr _cachedBlessingFsmPtr;
        private FsmString _cachedBlessingVar;

        private bool HasAnyActiveBlessing()
        {
            if (_blessingOfTheHewamToday) return true;
            var pers = ExpansionSceneCache.GetPersistentFsm();
            IntPtr ptr = pers != null ? pers.Pointer : IntPtr.Zero;
            if (ptr != _cachedBlessingFsmPtr)
            {
                _cachedBlessingFsmPtr = ptr;
                _cachedBlessingVar = pers != null && pers.FsmVariables != null ? pers.FsmVariables.FindFsmString("Blessing") : null;
            }
            return _cachedBlessingVar != null && !string.IsNullOrWhiteSpace(_cachedBlessingVar.Value);
        }

        private bool SyncPersistedHewamBlessingOnDawn(bool skipBlessingSetWait = false)
        {
            try
            {
                // Vanilla `/DAY/BLESSING SET` waits 2.0s in State 1 before decrementing `Blessing Days`
                // and clearing expired blessings. Wait until it advances past State 1 so we read the
                // post-decrement day count and never resurrect an expired Hewam blessing!
                if (!skipBlessingSetWait)
                {
                    if (_blessingSetFsm == null)
                    {
                        var bsGo = GameBridge.FindSceneObject("BLESSING SET");
                        if (bsGo != null) _blessingSetFsm = bsGo.GetComponent<PlayMakerFSM>();
                    }
                    if (_blessingSetFsm != null &&
                        string.Equals(_blessingSetFsm.ActiveStateName, "State 1", StringComparison.Ordinal))
                    {
                        return false;
                    }
                }

                var pers = ExpansionSceneCache.GetPersistentFsm();
                if (pers == null || pers.FsmVariables == null) return false;
                var blessingVar = pers.FsmVariables.FindFsmString("Blessing");
                if (blessingVar == null) return true;

                if (!string.Equals(blessingVar.Value, HewamBlessingId, StringComparison.OrdinalIgnoreCase))
                {
                    _blessingOfTheHewamToday = false;
                    return true;
                }

                _blessingOfTheHewamToday = true;
                EnsureHewamBlessingUiEntries();
                if (!_hewamUiCloned || _blessingMenuGo == null)
                    return false;

                RefreshNativeBlessingMenuActive(true);
                var daysVar = pers.FsmVariables.FindFsmInt("Blessing Days");
                int daysVal = daysVar != null ? daysVar.Value : 0;
                ExpansionCore.DebugInfo($"[VerraSacredChapel] Restored persisted Blessing of the Hewam on dawn (Blessing Days={daysVal}, displayed={daysVal + 1}).");
                return true;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[VerraSacredChapel] SyncPersistedHewamBlessingOnDawn error: {ex.Message}");
                return false;
            }
        }

        private void WriteHewamToPersistentBlessing(bool active)
        {
            try
            {
                var pers = ExpansionSceneCache.GetPersistentFsm();
                if (pers == null || pers.FsmVariables == null) return;

                var blessingVar = pers.FsmVariables.FindFsmString("Blessing");
                var daysVar = pers.FsmVariables.FindFsmInt("Blessing Days");
                var offeringVar = pers.FsmVariables.FindFsmInt("Offering");

                if (active)
                {
                    if (blessingVar != null) blessingVar.Value = HewamBlessingId;
                    if (daysVar != null) daysVar.Value = HewamBlessingDaysStored;
                    if (offeringVar != null) offeringVar.Value = MiniShrineGoldCost;
                    EnsureHewamBlessingUiEntries();
                    RefreshNativeBlessingMenuActive(true);
                }
                else
                {
                    if (blessingVar != null && string.Equals(blessingVar.Value, HewamBlessingId, StringComparison.OrdinalIgnoreCase))
                    {
                        blessingVar.Value = "";
                        if (daysVar != null) daysVar.Value = 0;
                        if (offeringVar != null) offeringVar.Value = 0;
                        RefreshNativeBlessingMenuActive(false);
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[VerraSacredChapel] WriteHewamToPersistentBlessing({active}) error: {ex.Message}");
            }
        }

        private bool EnsureUiOverlayRoot()
        {
            if (_uiOverlayCamGo != null && _uiOverlayCamGo.transform.Find("MENU/Blue Print /BLESSING MENU") != null)
                return true;

            _uiOverlayCamGo = null;

            // Prefer Mount Holly Estate's Blueprint root ancestor so we never bind level1's 2-child UI OVERLAY CAM.
            var bpGo = NativeBlueprintUi.BlueprintMenuGo;
            if (bpGo != null && bpGo.transform.parent != null && bpGo.transform.parent.parent != null)
            {
                var candidate = bpGo.transform.parent.parent.gameObject;
                if (candidate.transform.Find("MENU/Blue Print /BLESSING MENU") != null)
                {
                    _uiOverlayCamGo = candidate;
                    return true;
                }
            }

            var uiCam = NativeBlueprintUi.UiCamera;
            if (uiCam != null && uiCam.transform.Find("MENU/Blue Print /BLESSING MENU") != null)
            {
                _uiOverlayCamGo = uiCam.gameObject;
                return true;
            }

            var direct = GameBridge.FindSceneObject("UI OVERLAY CAM");
            if (direct != null && direct.transform.Find("MENU/Blue Print /BLESSING MENU") != null)
            {
                _uiOverlayCamGo = direct;
                return true;
            }

            return false;
        }

        private void EnsureHewamBlessingUiEntries()
        {
            if (_hewamUiCloned && _blessingMenuGo != null && _blessingPopupGo != null) return;
            if (!EnsureUiOverlayRoot()) return;

            try
            {
                var overlayTf = _uiOverlayCamGo.transform;
                if (_blessingMenuGo == null)
                {
                    var menuTf = overlayTf.Find("MENU/Blue Print /BLESSING MENU");
                    if (menuTf != null) _blessingMenuGo = menuTf.gameObject;
                }
                if (_blessingPopupGo == null)
                {
                    var popTf = overlayTf.Find("BLESSING TEXT POP UP");
                    if (popTf != null) _blessingPopupGo = popTf.gameObject;
                }

                // 1. Blueprint Menu BLESSING MENU -> The Blessings/Hewam
                if (_blessingMenuGo != null)
                {
                    var theBlessings = _blessingMenuGo.transform.Find("The Blessings");
                    if (theBlessings != null && theBlessings.Find(HewamBlessingId) == null)
                    {
                        var monkTemplate = theBlessings.Find("Monk");
                        if (monkTemplate != null)
                        {
                            var clone = Object.Instantiate(monkTemplate.gameObject, theBlessings, false);
                            clone.name = HewamBlessingId;
                            clone.transform.localPosition = monkTemplate.localPosition;
                            clone.transform.localRotation = monkTemplate.localRotation;
                            clone.transform.localScale = monkTemplate.localScale;
                            var titleTf = clone.transform.Find("Blessing Title");
                            var titleTmp = titleTf != null ? titleTf.GetComponent<TMP_Text>() : null;
                            if (titleTmp != null)
                                titleTmp.text = "BLESSING OF\n     THE HEWAM";
                            clone.SetActive(false);
                        }
                    }
                }

                // 2. Native click-to-inspect BLESSING TEXT POP UP/Hewam
                if (_blessingPopupGo != null)
                {
                    var popRoot = _blessingPopupGo.transform;
                    if (popRoot.Find(HewamBlessingId) == null)
                    {
                        var monkPop = popRoot.Find("Monk");
                        if (monkPop != null)
                        {
                            var clone = Object.Instantiate(monkPop.gameObject, popRoot, false);
                            clone.name = HewamBlessingId;
                            clone.transform.localPosition = monkPop.localPosition;
                            clone.transform.localRotation = monkPop.localRotation;
                            clone.transform.localScale = monkPop.localScale;

                            var headerTf = clone.transform.Find("Blessing of the");
                            var headerTmp = headerTf != null ? headerTf.GetComponent<TMP_Text>() : null;
                            if (headerTmp != null) headerTmp.text = "    Blessing of the";

                            var nameTf = clone.transform.Find("BLESSING NAME");
                            var nameTmp = nameTf != null ? nameTf.GetComponent<TMP_Text>() : null;
                            if (nameTmp != null)
                            {
                                nameTmp.text = "<size=11>H</size>ewam";
                                nameTf.localPosition = new Vector3(
                                    nameTf.localPosition.x - 0.055f,
                                    nameTf.localPosition.y,
                                    nameTf.localPosition.z);
                            }

                            var descTf = clone.transform.Find("Description");
                            var descTmp = descTf != null ? descTf.GetComponent<TMP_Text>() : null;
                            if (descTmp != null)
                                descTmp.text = HewamBlessingDescription;

                            clone.SetActive(false);
                        }
                    }
                }

                _hewamUiCloned = _blessingMenuGo != null && _blessingPopupGo != null;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[VerraSacredChapel] EnsureHewamBlessingUiEntries failed: {ex.Message}");
            }
        }

        private void RefreshNativeBlessingMenuActive(bool active)
        {
            if (_blessingMenuGo == null)
                EnsureHewamBlessingUiEntries();
            if (_blessingMenuGo == null) return;

            if (active)
            {
                if (_blessingMenuGo.activeSelf)
                    _blessingMenuGo.SetActive(false);
                _blessingMenuGo.SetActive(true);
            }
            else
            {
                _blessingMenuGo.SetActive(false);
            }
        }

        private bool EnsureShrineUiCached()
        {
            if (_shrineMenuGo != null && _shrineMenuFsm != null && _shrineUseBtnFsm != null && _shrineGoldNumFsm != null)
                return true;
            if (!EnsureUiOverlayRoot()) return false;

            var overlayTf = _uiOverlayCamGo.transform;
            var shrineTf = overlayTf.Find("SHRINE MENU");
            if (shrineTf == null) return false;

            _shrineMenuGo = shrineTf.gameObject;
            _shrineMenuFsm = _shrineMenuGo.GetComponent<PlayMakerFSM>();

            var textWinTf = shrineTf.Find("TEXT WINDOW");
            _shrineTextWindowGo = textWinTf != null ? textWinTf.gameObject : null;

            var useBtnTf = shrineTf.Find("TEXT WINDOW/2 Button Spread/USE BUTTON");
            _shrineUseBtnFsm = useBtnTf != null ? useBtnTf.GetComponent<PlayMakerFSM>() : null;

            var goldNumTf = shrineTf.Find("TEXT WINDOW/Gold NUMBER");
            _shrineGoldNumFsm = goldNumTf != null ? goldNumTf.GetComponent<PlayMakerFSM>() : null;
            _shrineGoldNumTmp = goldNumTf != null ? goldNumTf.GetComponent<TextMeshPro>() : null;

            _shrineCam1Tf = shrineTf.Find("CAM 1");
            _shrineCam2Tf = _shrineCam1Tf != null ? _shrineCam1Tf.Find("CAM 2") : null;
            _shrineResetCam1Tf = shrineTf.Find("Reset Cam 1");
            _shrineResetCam2Tf = _shrineResetCam1Tf != null ? _shrineResetCam1Tf.Find("Reset Cam 2") : null;

            var blessingTf = overlayTf.Find("BLESSING");
            _blessingSplashGo = blessingTf != null ? blessingTf.gameObject : null;
            _blessingSplashFsm = _blessingSplashGo != null ? _blessingSplashGo.GetComponent<PlayMakerFSM>() : null;

            if (!_shrinePoseCached && _shrineCam1Tf != null && _shrineCam2Tf != null && _shrineResetCam1Tf != null && _shrineResetCam2Tf != null)
            {
                _origCam1LocalPos = _shrineCam1Tf.localPosition;
                _origCam1LocalRot = _shrineCam1Tf.localRotation;
                _origCam2LocalRot = _shrineCam2Tf.localRotation;
                _origResetCam1LocalPos = _shrineResetCam1Tf.localPosition;
                _origResetCam1LocalRot = _shrineResetCam1Tf.localRotation;
                _origResetCam2LocalRot = _shrineResetCam2Tf.localRotation;
                _shrinePoseCached = true;
            }

            return _shrineMenuGo != null && _shrineMenuFsm != null && _shrineUseBtnFsm != null && _shrineGoldNumFsm != null;
        }

        private void TryOpenMiniShrineMenu()
        {
            if (!_miniShrineUnlockedToday || _activeMiniShrine == null || _miniShrineMenuOpen) return;
            if (HasAnyActiveBlessing()) return;

            if (!EnsureShrineUiCached())
            {
                ExpansionCore.Log.Warning("[VerraSacredChapel] Native '/UI OVERLAY CAM/SHRINE MENU' not found.");
                return;
            }

            // Do not hijack if the native Shrine menu or Blessing splash is already active
            if (_shrineMenuGo.activeSelf || (_blessingSplashGo != null && _blessingSplashGo.activeSelf))
                return;

            try
            {
                // Reposition SHRINE MENU's CAM 1 / CAM 2 to frame the Chapel Mini-Shrine cleanly on the left half
                // while TEXT WINDOW occupies the right half, and set Reset Cam 1 / 2 to the player's current pose.
                Transform shrineTf = _activeMiniShrine.transform;
                Vector3 aisleDir = -shrineTf.forward;
                aisleDir.y = 0f;
                if (aisleDir.sqrMagnitude < 0.001f) aisleDir = Vector3.forward;
                aisleDir.Normalize();
                Vector3 viewerRight = Vector3.Cross(Vector3.up, -aisleDir).normalized;

                // FirstPersonCharacter sits ~0.60m above FPSController root, so place CAM 1 at shrineY + 0.14m
                // (eye level ~shrineY + 0.74m) and shift right so the 0.64m statue sits centered on the left half.
                Vector3 lookTarget = shrineTf.position + Vector3.up * 0.32f + viewerRight * 0.28f;
                Vector3 camPos = shrineTf.position + aisleDir * 1.18f + Vector3.up * 0.14f + viewerRight * 0.28f;
                Vector3 eyePos = camPos + Vector3.up * 0.60f;
                Vector3 lookDir = (lookTarget - eyePos).normalized;
                Vector3 flatLook = new Vector3(lookDir.x, 0f, lookDir.z);
                if (flatLook.sqrMagnitude < 0.0001f) flatLook = -aisleDir;

                if (_shrineCam1Tf != null)
                {
                    _shrineCam1Tf.position = camPos;
                    _shrineCam1Tf.rotation = Quaternion.LookRotation(flatLook.normalized, Vector3.up);
                }
                if (_shrineCam2Tf != null)
                {
                    float pitchDeg = -Mathf.Asin(Mathf.Clamp(lookDir.y, -0.95f, 0.95f)) * Mathf.Rad2Deg;
                    _shrineCam2Tf.localPosition = Vector3.zero;
                    _shrineCam2Tf.localRotation = Quaternion.Euler(pitchDeg, 0f, 0f);
                }

                var playerTf = ExpansionSceneCache.GetPlayerTransform();
                var cam = GetMainCamera();
                if (_shrineResetCam1Tf != null && playerTf != null)
                {
                    _shrineResetCam1Tf.position = playerTf.position;
                    _shrineResetCam1Tf.rotation = Quaternion.Euler(0f, playerTf.eulerAngles.y, 0f);
                }
                if (_shrineResetCam2Tf != null && cam != null)
                {
                    _shrineResetCam2Tf.localPosition = Vector3.zero;
                    _shrineResetCam2Tf.localRotation = Quaternion.Euler(cam.transform.localEulerAngles.x, 0f, 0f);
                }

                // Point SHRINE MENU's Offering Click ref to our isolated empty CoinSink child (NEVER _activeMiniShrine!),
                // because SHRINE MENU's Cam Move Back runs ActivateChildren(Offering Click, false) to clear coins —
                // pointing it at _activeMiniShrine previously deactivated the Mini-Shrine's Mesh, OUT_Mesh, and Lights!
                EnsureMiniShrineCoinSink(_activeMiniShrine.transform);
                var offeringClickVar = _shrineMenuFsm.FsmVariables.FindFsmGameObject("Offering Click");
                if (offeringClickVar != null)
                {
                    _origOfferingClickRef = offeringClickVar.Value;
                    offeringClickVar.Value = _activeMiniShrineCoinSink;
                }

                var offerInt = _shrineGoldNumFsm.FsmVariables.FindFsmInt("Offering");
                if (offerInt != null) offerInt.Value = 0;
                if (_shrineGoldNumTmp != null) _shrineGoldNumTmp.text = "0";

                NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                NativeBlueprintUi.SetWorldHoverCursor(MiniShrineHoverKey, false);

                _miniShrineMenuOpen = true;
                _miniShrineMenuOpenedAt = Time.unscaledTime;
                _interceptedCurrentConfirmation = false;
                _shrineMenuGo.SetActive(true);

                ExpansionCore.DebugInfo("[VerraSacredChapel] Opened native SHRINE MENU for Chapel Mini-Shrine.");
            }
            catch (Exception ex)
            {
                _miniShrineMenuOpen = false;
                RestoreShrineCameraAnchors();
                ExpansionCore.Log.Warning($"[VerraSacredChapel] TryOpenMiniShrineMenu failed: {ex.Message}");
            }
        }

        private void TickMiniShrineMenuSession()
        {
            // 1. Race-free guard for the 1st & 2nd exact 46-Gold Hewam offerings:
            //    While Offering == 46 (and < 2 Hewam offerings today), keep BLESSING's FSM disabled so even if
            //    USE BUTTON transitions Click -> CONFIRM within a single frame, vanilla BLESSING never fires.
            if (!_interceptedCurrentConfirmation && _shrineGoldNumFsm != null && _shrineMenuGo != null && _shrineMenuGo.activeSelf)
            {
                var offerVar = _shrineGoldNumFsm.FsmVariables.FindFsmInt("Offering");
                int offering = offerVar != null ? offerVar.Value : 0;
                bool isHewamAmount = offering == MiniShrineGoldCost && _miniShrineGoldOfferingsToday < MiniShrineRequiredOfferings;

                if (_blessingSplashFsm != null && _blessingSplashFsm.enabled == isHewamAmount)
                    _blessingSplashFsm.enabled = !isHewamAmount;

                if (isHewamAmount)
                {
                    string useState = _shrineUseBtnFsm != null ? _shrineUseBtnFsm.ActiveStateName : "";
                    bool splashTriggered = _blessingSplashGo != null && _blessingSplashGo.activeSelf;
                    if (splashTriggered ||
                        string.Equals(useState, "Click", StringComparison.Ordinal) ||
                        string.Equals(useState, "CONFIRM", StringComparison.Ordinal))
                    {
                        _interceptedCurrentConfirmation = true;

                        if (_blessingSplashGo != null && _blessingSplashGo.activeSelf)
                            _blessingSplashGo.SetActive(false);
                        if (_blessingSplashFsm != null)
                            _blessingSplashFsm.enabled = true;
                        if (_shrineTextWindowGo != null)
                            _shrineTextWindowGo.SetActive(false);
                        if (offerVar != null) offerVar.Value = 0;
                        if (_shrineGoldNumTmp != null) _shrineGoldNumTmp.text = "0";
                        if (_shrineMenuFsm != null) _shrineMenuFsm.SendEvent("deactivate");

                        CompleteMiniShrineHewamOffering();
                    }
                }
            }

            // 2. Once both SHRINE MENU and BLESSING splash finish and deactivate, restore Outer Room Shrine camera anchors
            if (Time.unscaledTime - _miniShrineMenuOpenedAt >= 0.25f)
            {
                bool menuActive = _shrineMenuGo != null && _shrineMenuGo.activeSelf;
                bool splashActive = _blessingSplashGo != null && _blessingSplashGo.activeSelf;
                if (!menuActive && !splashActive)
                {
                    RestoreShrineCameraAnchors();
                    _miniShrineMenuOpen = false;
                    _interceptedCurrentConfirmation = false;
                    ExpansionCore.DebugInfo("[VerraSacredChapel] Closed Mini-Shrine menu and restored SHRINE MENU camera anchors.");
                }
            }
        }

        private void RestoreShrineCameraAnchors()
        {
            if (_blessingSplashFsm != null)
                _blessingSplashFsm.enabled = true;

            if (_shrinePoseCached)
            {
                if (_shrineCam1Tf != null)
                {
                    _shrineCam1Tf.localPosition = _origCam1LocalPos;
                    _shrineCam1Tf.localRotation = _origCam1LocalRot;
                }
                if (_shrineCam2Tf != null)
                {
                    _shrineCam2Tf.localPosition = Vector3.zero;
                    _shrineCam2Tf.localRotation = _origCam2LocalRot;
                }
                if (_shrineResetCam1Tf != null)
                {
                    _shrineResetCam1Tf.localPosition = _origResetCam1LocalPos;
                    _shrineResetCam1Tf.localRotation = _origResetCam1LocalRot;
                }
                if (_shrineResetCam2Tf != null)
                {
                    _shrineResetCam2Tf.localPosition = Vector3.zero;
                    _shrineResetCam2Tf.localRotation = _origResetCam2LocalRot;
                }
            }

            if (_shrineMenuFsm != null)
            {
                var offeringClickVar = _shrineMenuFsm.FsmVariables.FindFsmGameObject("Offering Click");
                if (offeringClickVar != null)
                    offeringClickVar.Value = _origOfferingClickRef;
            }

            if (_activeMiniShrine != null)
                EnsureMiniShrineChildrenActive(_activeMiniShrine.transform);
        }

        private void CompleteMiniShrineHewamOffering()
        {
            if (!_miniShrineUnlockedToday || _blessingOfTheHewamToday) return;

            int gold = GameBridge.Count("Gold");
            if (gold < MiniShrineGoldCost)
            {
                World.ExpansionAudioService.PlayOneShot2D("Pickup&Clicks45 - Soft Click", 0.42f, 0.92f, World.MixerBus.Gameplay);
                return;
            }

            if (!GameBridge.Give("Gold", -MiniShrineGoldCost, sound: true))
                return;

            _miniShrineGoldOfferingsToday++;
            if (_miniShrineGoldOfferingsToday >= MiniShrineRequiredOfferings)
            {
                _blessingOfTheHewamToday = true;
                WriteHewamToPersistentBlessing(true);
                World.ExpansionAudioService.PlayOneShot2D("Flames of Blue 3", 0.72f, 1.0f, World.MixerBus.BackgroundFx);
                World.ExpansionAudioService.StartParallelStem("Blessings of the Ajeran", "Blessings of the Ajeran C", true);
                NativeBlueprintUi.ShowDraftPoolBanner(
                    "YOU HAVE RECEIVED",
                    "BLESSING OF THE HEWAM",
                    "BLEST",
                    "UPON THIS GREAT HOUSE",
                    holdSeconds: 3.4f);
                ExpansionCore.DebugInfo("[VerraSacredChapel] Granted 6-day Blessing of the Hewam (2/2 offerings of 46 Gold via Mini-Shrine).");
            }
            else
            {
                World.ExpansionAudioService.PlayOneShot2D("Coin Up", 0.60f, 0.96f, World.MixerBus.Gameplay);
                World.ExpansionAudioService.StartParallelStem("Blessings of the Ajeran", "Blessings of the Ajeran B", true);
                ExpansionCore.DebugInfo($"[VerraSacredChapel] Mini-Shrine Hewam gold offering {_miniShrineGoldOfferingsToday}/{MiniShrineRequiredOfferings} ({MiniShrineGoldCost} Gold).");
            }
        }

        private bool IsAimingAtMiniShrine()
        {
            var cam = GetMainCamera();
            if (cam == null || _activeMiniShrine == null)
            {
                BluePrinceFramework.Interaction.WorldHoverMagnet.ClearTarget(MiniShrineHoverKey);
                return false;
            }
            if ((cam.transform.position - _activeMiniShrine.transform.position).sqrMagnitude > 28f)
            {
                BluePrinceFramework.Interaction.WorldHoverMagnet.ClearTarget(MiniShrineHoverKey);
                return false;
            }

            if (_chapelHitBuffer == null)
                _chapelHitBuffer = new Il2CppStructArray<RaycastHit>(32);

            var ray = cam.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
            int hitCount = Physics.RaycastNonAlloc(ray, _chapelHitBuffer, 4.0f, ~0, QueryTriggerInteraction.Collide);
            for (int pass = 0; pass < 2; pass++)
            {
                if (pass == 1)
                {
                    if (!BluePrinceFramework.Interaction.ExpansionInputService.IsControllerActive()) break;
                    hitCount = Physics.SphereCastNonAlloc(ray, 0.24f, _chapelHitBuffer, 4.2f, ~0, QueryTriggerInteraction.Collide);
                }
                if (hitCount <= 0) continue;

                float bestShrineDist = float.MaxValue;
                float closestSolidDist = float.MaxValue;
                Collider matchedCol = null;
                for (int i = 0; i < hitCount; i++)
                {
                    var col = _chapelHitBuffer[i].collider;
                    if (col == null) continue;
                    float d = _chapelHitBuffer[i].distance;

                    bool isShrine = false;
                    for (var t = col.transform; t != null; t = t.parent)
                    {
                        if (t.gameObject == _activeMiniShrine || t.name == MiniShrineObjectName)
                        {
                            isShrine = true;
                            break;
                        }
                    }

                    if (isShrine)
                    {
                        if (d < bestShrineDist) { bestShrineDist = d; matchedCol = col; }
                    }
                    else if (!col.isTrigger && d < closestSolidDist)
                    {
                        closestSolidDist = d;
                    }
                }

                if (bestShrineDist < float.MaxValue && bestShrineDist <= closestSolidDist + 0.30f)
                {
                    if (matchedCol != null)
                        BluePrinceFramework.Interaction.WorldHoverMagnet.SetActiveTarget(MiniShrineHoverKey, matchedCol);
                    else
                        BluePrinceFramework.Interaction.WorldHoverMagnet.SetActiveTarget(MiniShrineHoverKey, _activeMiniShrine, _activeMiniShrine.transform.position);
                    return true;
                }
            }

            BluePrinceFramework.Interaction.WorldHoverMagnet.ClearTarget(MiniShrineHoverKey);
            return false;
        }

        private bool IsAimingAtChapelAltar()
        {
            var cam = GetMainCamera();
            if (cam == null)
            {
                BluePrinceFramework.Interaction.WorldHoverMagnet.ClearTarget(HoverCursorKey);
                return false;
            }
            if (_activeChapelBowl != null && (cam.transform.position - _activeChapelBowl.transform.position).sqrMagnitude > 28f)
            {
                BluePrinceFramework.Interaction.WorldHoverMagnet.ClearTarget(HoverCursorKey);
                return false;
            }

            // Use RaycastNonAlloc so invisible Chapel room/audio triggers never swallow aiming at the Turtle Bowl or altar!
            if (_chapelHitBuffer == null)
                _chapelHitBuffer = new Il2CppStructArray<RaycastHit>(32);

            var ray = cam.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
            int hitCount = Physics.RaycastNonAlloc(ray, _chapelHitBuffer, 4.2f, ~0, QueryTriggerInteraction.Collide);
            for (int pass = 0; pass < 2; pass++)
            {
                if (pass == 1)
                {
                    if (!BluePrinceFramework.Interaction.ExpansionInputService.IsControllerActive()) break;
                    hitCount = Physics.SphereCastNonAlloc(ray, 0.24f, _chapelHitBuffer, 4.4f, ~0, QueryTriggerInteraction.Collide);
                }
                if (hitCount <= 0) continue;

                float bestAltarDist = float.MaxValue;
                float closestSolidDist = float.MaxValue;
                Collider matchedCol = null;

                for (int i = 0; i < hitCount; i++)
                {
                    var col = _chapelHitBuffer[i].collider;
                    if (col == null) continue;
                    float d = _chapelHitBuffer[i].distance;

                    bool isAltarHit = false;
                    for (var t = col.transform; t != null; t = t.parent)
                    {
                        string n = t.name ?? "";
                        if (n == BowlObjectName) { isAltarHit = true; break; }
                        if (n.IndexOf("altar", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            n.IndexOf("offering", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            isAltarHit = true;
                            break;
                        }
                    }

                    if (isAltarHit)
                    {
                        if (d < bestAltarDist) { bestAltarDist = d; matchedCol = col; }
                    }
                    else if (!col.isTrigger && d < closestSolidDist)
                    {
                        closestSolidDist = d;
                    }
                }

                if (bestAltarDist < float.MaxValue && bestAltarDist <= closestSolidDist + 0.16f)
                {
                    if (matchedCol != null)
                        BluePrinceFramework.Interaction.WorldHoverMagnet.SetActiveTarget(HoverCursorKey, matchedCol);
                    else if (_activeChapelBowl != null)
                        BluePrinceFramework.Interaction.WorldHoverMagnet.SetActiveTarget(HoverCursorKey, _activeChapelBowl, _activeChapelBowl.transform.position);
                    return true;
                }
            }

            BluePrinceFramework.Interaction.WorldHoverMagnet.ClearTarget(HoverCursorKey);
            return false;
        }

        // --------------------------------------------------------------------
        // Pink Room Conversion: Engine Metadata + Rose-Pink Floorplan/Map Borders!
        // --------------------------------------------------------------------
        private void SyncChapelEngineMetadata(bool makeSacred, int maxTexturesThisFrame = 6)
        {
            var chapel = GameObject.Find("/__SYSTEM/The Room Engines/CHAPEL");
            var fsm = chapel != null ? chapel.GetComponent<PlayMakerFSM>() : null;
            if (fsm == null) return;

            var headline = fsm.FsmVariables.FindFsmString("HEADLINE");
            var typeStr = fsm.FsmVariables.FindFsmString("TYPE");
            var descStr = fsm.FsmVariables.FindFsmString("DESCRIPTION");

            if (makeSacred)
            {
                if (headline != null)
                {
                    if (_origChapelHeadline == null) _origChapelHeadline = headline.Value;
                    headline.Value = "<color=#E57BB2>Sacred Chapel</color>";
                }
                if (typeStr != null)
                {
                    if (_origChapelType == null) _origChapelType = typeStr.Value;
                    typeStr.Value = "  <size=4> </size> Entry, <color=#E57BB2>Pink Room</color>";
                }
                if (descStr != null)
                {
                    if (_origChapelDescription == null) _origChapelDescription = descStr.Value;
                    descStr.Value = SacredChapelDescription;
                }

                // Swap CHAPEL's red-bordered floorplan/map card textures to Verra rose-pink borders!
                // Stagger GPU ReadPixels recoloring to at most maxTexturesThisFrame newly-built textures per frame.
                int recoloredThisCall = 0;
                bool allDone = true;
                for (int i = 0; i < CardTextureVars.Length; i++)
                {
                    string key = CardTextureVars[i];
                    var tv = fsm.FsmVariables.FindFsmTexture(key);
                    if (tv == null || tv.Value == null) continue;

                    if (!_origChapelTextures.ContainsKey(key))
                        _origChapelTextures[key] = tv.Value;

                    if (!_pinkChapelTextures.TryGetValue(key, out var pinkTex) || pinkTex == null)
                    {
                        // Reuse already-recolored texture if another slot shares the exact same source Texture asset
                        IntPtr srcPtr = _origChapelTextures[key].Pointer;
                        foreach (var kv in _origChapelTextures)
                        {
                            if (kv.Value != null && kv.Value.Pointer == srcPtr &&
                                _pinkChapelTextures.TryGetValue(kv.Key, out var existingPink) && existingPink != null)
                            {
                                pinkTex = existingPink;
                                _pinkChapelTextures[key] = pinkTex;
                                break;
                            }
                        }

                        if (pinkTex == null)
                        {
                            if (recoloredThisCall >= maxTexturesThisFrame)
                            {
                                allDone = false;
                                continue;
                            }
                            pinkTex = RecolorCardBorderToPink(_origChapelTextures[key]);
                            if (pinkTex != null) _pinkChapelTextures[key] = pinkTex;
                            recoloredThisCall++;
                        }
                    }

                    if (pinkTex != null) tv.Value = pinkTex;
                }

                _pinkCardPatchCursor = allDone ? CardTextureVars.Length : (_pinkCardPatchCursor + 1);
                if (allDone)
                {
                    RefreshLiveBlueprintChapelTiles(true);
                    _chapelMetadataPatched = true;
                }
            }
            else if (_chapelMetadataPatched || _pinkCardPatchCursor > 0)
            {
                if (headline != null && _origChapelHeadline != null) headline.Value = _origChapelHeadline;
                if (typeStr != null && _origChapelType != null) typeStr.Value = _origChapelType;
                if (descStr != null && _origChapelDescription != null) descStr.Value = _origChapelDescription;

                foreach (var kv in _origChapelTextures)
                {
                    var tv = fsm.FsmVariables.FindFsmTexture(kv.Key);
                    if (tv != null && kv.Value != null) tv.Value = kv.Value;
                }

                RefreshLiveBlueprintChapelTiles(false);
                _chapelMetadataPatched = false;
                _pinkCardPatchCursor = 0;
            }
        }

        private void RefreshLiveBlueprintChapelTiles(bool usePink)
        {
            if (_origChapelTextures.Count == 0 || _pinkChapelTextures.Count == 0) return;

            try
            {
                GameObject[] roots =
                {
                    NativeBlueprintUi.BlueprintMenuGo,
                    GameObject.Find("/UI OVERLAY CAM/ROOM INFO"),
                    GameObject.Find("/UI OVERLAY CAM/Map HOlder")
                };

                for (int r = 0; r < roots.Length; r++)
                {
                    if (roots[r] == null) continue;
                    var renderers = roots[r].GetComponentsInChildren<MeshRenderer>(true);
                    for (int i = 0; i < renderers.Length; i++)
                    {
                        var mr = renderers[i];
                        if (mr == null || mr.sharedMaterial == null || !mr.sharedMaterial.HasProperty("_MainTex")) continue;
                        var curTex = mr.sharedMaterial.mainTexture;
                        if (curTex == null) continue;

                        foreach (var kv in _origChapelTextures)
                        {
                            if (!_pinkChapelTextures.TryGetValue(kv.Key, out var pinkTex) || pinkTex == null) continue;
                            if (usePink && curTex.Pointer == kv.Value.Pointer)
                            {
                                mr.material.mainTexture = pinkTex;
                                break;
                            }
                            if (!usePink && curTex.Pointer == pinkTex.Pointer)
                            {
                                mr.material.mainTexture = kv.Value;
                                break;
                            }
                        }
                    }
                }
            }
            catch { /* non-fatal */ }
        }

        private static Texture2D RecolorCardBorderToPink(Texture src)
        {
            if (src == null) return null;
            RenderTexture rt = null;
            RenderTexture prev = RenderTexture.active;
            try
            {
                int w = Mathf.Clamp(src.width, 64, 512);
                int h = Mathf.Clamp(src.height, 64, 512);
                rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                Graphics.Blit(src, rt);
                RenderTexture.active = rt;

                var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
                {
                    name = (src.name ?? "Chapel") + "_Pink",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);

                var px = tex.GetPixels32();
                int marginX = Mathf.Max(8, Mathf.RoundToInt(w * 0.115f));
                int marginY = Mathf.Max(8, Mathf.RoundToInt(h * 0.115f));

                for (int y = 0; y < h; y++)
                {
                    bool inBandY = y < marginY || y >= h - marginY;
                    int row = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        if (!inBandY && x >= marginX && x < w - marginX) continue;
                        var c = px[row + x];
                        if (c.r > 85 && c.r > c.g + 42 && c.r > c.b + 42)
                        {
                            float lum = Mathf.Clamp01(c.r / 185f);
                            px[row + x] = new Color32(
                                (byte)Mathf.Clamp(Mathf.RoundToInt(216f * lum + 24f), 0, 255),
                                (byte)Mathf.Clamp(Mathf.RoundToInt(114f * lum + 12f), 0, 255),
                                (byte)Mathf.Clamp(Mathf.RoundToInt(164f * lum + 18f), 0, 255),
                                c.a);
                        }
                    }
                }

                tex.SetPixels32(px);
                tex.Apply();
                return tex;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[VerraSacredChapel] RecolorCardBorderToPink failed: {ex.Message}");
                return null;
            }
            finally
            {
                RenderTexture.active = prev;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
            }
        }

        // --------------------------------------------------------------------
        // Schoolhouse-Style Gradual Drip + Live PLAN PICKER Pool Injection
        // --------------------------------------------------------------------
        private void ScheduleOasisPoolOffer(int totalCopies)
        {
            if (totalCopies <= 0) return;

            int curDraw = GetCurrentDailyDrawCount();
            _lastObservedOasisInstances = CountActiveOasisInstances(forceScan: true);

            // Late-day safeguard: if the manor is already nearly full, add every copy immediately.
            if (curDraw >= OasisLateDayFlushDraw)
            {
                int flushedLists = DraftPoolService.AddRoomCopies("OASIS", totalCopies, allowDuplicates: true);
                ExpansionCore.DebugInfo(
                    $"[VerraSacredChapel] Late-day draw ({curDraw}) — injected all {totalCopies}x OASIS immediately across {flushedLists} PLAN PICKER list(s).");
                return;
            }

            // Always inject 1 copy immediately so the next door can already draw Oasis,
            // then drip the remaining copy(ies) in as the player drafts more rooms (or drafts an Oasis).
            int immediateLists = DraftPoolService.AddRoomCopies("OASIS", 1, allowDuplicates: true);
            int queued = totalCopies - 1;
            for (int i = 0; i < queued; i++)
            {
                int nextTarget = Math.Max(curDraw, _lastScheduledDripDraw) + OasisDripDrawInterval;
                _lastScheduledDripDraw = nextTarget;
                _pendingOasisDripDraws.Add(nextTarget);
            }

            ExpansionCore.DebugInfo(
                $"[VerraSacredChapel] Oasis offering applied (draw={curDraw}): injected 1x OASIS immediately into {immediateLists} list(s), queued {queued} for gradual drip (pending={_pendingOasisDripDraws.Count}).");
        }

        private void TryProcessPendingOasisDrips()
        {
            if (_pendingOasisDripDraws.Count == 0) return;

            int curDraw = GetCurrentDailyDrawCount();
            int newlyDraftedOases = 0;
            int activeOases = CountActiveOasisInstances(forceScan: false);
            if (activeOases > _lastObservedOasisInstances)
            {
                newlyDraftedOases = activeOases - _lastObservedOasisInstances;
                _lastObservedOasisInstances = activeOases;
            }

            int copiesToRelease = 0;
            if (curDraw >= OasisLateDayFlushDraw)
            {
                copiesToRelease = _pendingOasisDripDraws.Count;
                _pendingOasisDripDraws.Clear();
            }
            else
            {
                // Release 1 queued copy per newly drafted Oasis so chaining Oases never stalls.
                while (newlyDraftedOases > 0 && _pendingOasisDripDraws.Count > 0)
                {
                    _pendingOasisDripDraws.RemoveAt(0);
                    copiesToRelease++;
                    newlyDraftedOases--;
                }

                // Release any queued copies whose DAILY DRAW COUNT milestone has been reached.
                while (_pendingOasisDripDraws.Count > 0 && curDraw >= _pendingOasisDripDraws[0])
                {
                    _pendingOasisDripDraws.RemoveAt(0);
                    copiesToRelease++;
                }
            }

            if (copiesToRelease > 0)
            {
                int lists = DraftPoolService.AddRoomCopies("OASIS", copiesToRelease, allowDuplicates: true);
                ExpansionCore.DebugInfo(
                    $"[VerraSacredChapel] Gradual drip released +{copiesToRelease}x OASIS at draw={curDraw} into {lists} PLAN PICKER list(s) ({_pendingOasisDripDraws.Count} remaining).");
            }
        }

        private int GetCurrentDailyDrawCount()
        {
            if (_dailyDrawCountVar == null && Time.unscaledTime >= _planMgmtRetryAt)
            {
                var pmGo = GameObject.Find("/__SYSTEM/THE DRAFT/PLAN MANAGEMENT");
                if (pmGo != null)
                {
                    var fsms = pmGo.GetComponents<PlayMakerFSM>();
                    for (int i = 0; i < fsms.Length; i++)
                    {
                        var v = fsms[i]?.FsmVariables?.FindFsmInt("DAILY DRAW COUNT");
                        if (v != null)
                        {
                            _planManagementFsm = fsms[i];
                            _dailyDrawCountVar = v;
                            break;
                        }
                    }
                }
                if (_dailyDrawCountVar == null)
                    _planMgmtRetryAt = Time.unscaledTime + 2.0f;
            }

            if (_planManagementFsm != null && _dailyDrawCountVar != null)
                return _dailyDrawCountVar.Value;

            var gm = GridManager.Instance;
            return gm != null && gm.InstantiatedRoomList != null ? gm.InstantiatedRoomList.Count : 0;
        }

        private int CountActiveOasisInstances(bool forceScan)
        {
            var gm = GridManager.Instance;
            if (gm == null || gm.InstantiatedRoomList == null) return _lastObservedOasisInstances;

            var rooms = gm.InstantiatedRoomList;
            int count = rooms.Count;
            if (!forceScan && count == _lastCheckedInstantiatedCount)
                return _lastObservedOasisInstances;

            _lastCheckedInstantiatedCount = count;
            int oases = 0;
            for (int i = 0; i < count; i++)
            {
                var r = rooms[i];
                if (r == null || !r.gameObject.activeInHierarchy) continue;
                string n = r.name;
                if (!string.IsNullOrEmpty(n) && n.IndexOf("OASIS", StringComparison.OrdinalIgnoreCase) >= 0)
                    oases++;
            }
            return oases;
        }

#if DEBUG
        /// <summary>
        /// Live verification helper:
        /// returns exact OASIS counts across every active draft list, pending drip milestones, and current DAILY DRAW COUNT.
        /// </summary>
        public static string DebugInspectOasisDraftPool()
        {
            var oasisGo = DraftPoolService.FindRoomEngine("OASIS");
            var lists = DraftPoolService.DefaultActiveDraftLists;
            if (oasisGo == null)
                return "oasisEngine=False";

            var parts = new List<string>(lists.Length + 4);
            for (int i = 0; i < lists.Length; i++)
            {
                int count = DraftPoolService.CountRoomCopies(oasisGo, lists[i]);
                parts.Add($"{lists[i]}={count}");
            }

            if (_instance != null)
            {
                parts.Add($"tiers={_instance._tiersCompletedToday}");
                parts.Add($"draw={_instance.GetCurrentDailyDrawCount()}");
                parts.Add($"pendingDrips=[{string.Join(",", _instance._pendingOasisDripDraws)}]");
            }
            return string.Join(" | ", parts);
        }

        /// <summary>
        /// Live verification helper:
        /// runs one direct altar offering tier (same code path as clicking the Turtle Offering Bowl).
        /// </summary>
        public static string DebugOfferDicePairAtAltar()
        {
            if (_instance == null) return "no_instance";
            _instance.TryOfferPairOfDiceAtAltar();
            return DebugInspectShrineState();
        }

        public static string DebugOpenMiniShrineMenu()
        {
            if (_instance == null) return "no_instance";
            _instance.TryOpenMiniShrineMenu();
            return DebugInspectShrineState();
        }

        public static string DebugInspectShrineState()
        {
            if (_instance == null) return "no_instance";
            var pers = ExpansionSceneCache.GetPersistentFsm();
            string curBless = pers?.FsmVariables?.FindFsmString("Blessing")?.Value ?? "";
            int curDays = pers?.FsmVariables?.FindFsmInt("Blessing Days")?.Value ?? -1;
            int curOffer = pers?.FsmVariables?.FindFsmInt("Offering")?.Value ?? -1;
            int luckVal = -1;
            if (_instance._luckIntVar != null)
            {
                luckVal = _instance._luckIntVar.Value;
            }
            else
            {
                var sys = GameBridge.FindSceneObject("__SYSTEM");
                var luckTf = sys != null ? sys.transform.Find("Luck Calculator") : null;
                if (luckTf != null)
                {
                    var fsms = luckTf.GetComponents<PlayMakerFSM>();
                    for (int i = 0; i < fsms.Length; i++)
                    {
                        var v = fsms[i]?.FsmVariables?.FindFsmInt("LUCK");
                        if (v != null) { luckVal = v.Value; break; }
                    }
                }
            }
            return $"tiers={_instance._tiersCompletedToday} | majorLuckBonus={_instance._majorLuckBonusToday} (LUCK={luckVal}) | " +
                   $"miniShrineSpawned={_instance._miniShrineUnlockedToday} (go={_instance._activeMiniShrine != null}) | " +
                   $"menuOpen={_instance._miniShrineMenuOpen} | hewamOfferings={_instance._miniShrineGoldOfferingsToday}/2 | " +
                   $"hewamActive={_instance._blessingOfTheHewamToday} | hasAnyBlessing={_instance.HasAnyActiveBlessing()} | " +
                   $"persBlessing='{curBless}' days={curDays} offering={curOffer}";
        }
#endif
    }
}
