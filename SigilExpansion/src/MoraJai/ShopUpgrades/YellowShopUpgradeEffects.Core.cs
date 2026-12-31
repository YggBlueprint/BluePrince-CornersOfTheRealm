using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using BluePrinceExpansion.World;
using BluePrinceFramework.Rooms;
using BluePrinceRooms;
using HarmonyLib;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using Il2CppHutongGames.PlayMaker.Actions;
using Il2CppPathologicalGames;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion
{
    /// <summary>
    /// Gameplay effects, unified shop discount/heist Harmony hooks, Tomorrow deliveries,
    /// dynamic rarity/drafting rules, and debug helpers for all 21 Yellow Mora-Jai Shop Upgrades.
    /// </summary>
    public sealed partial class YellowShopUpgrades
    {
        private sealed class CatalogItemDef
        {
            public string DisplayName;
            public string PickedUpPrefabName;
            public string IconPrefabName;
            public int PriceGold;
        }

        private enum ChefMealReward
        {
            Keys,
            Gems,
            Gold,
            Fruit,
            DirtPile
        }

        private sealed class ChefFeastMealDef
        {
            public string MenuName;
            public int PriceGold;
            public string FeastTextName;       // Child under /UI OVERLAY CAM/FEAST Menu/Dinner TEXT/
            public string DishMeshName;        // Vanilla mesh in Dining Room.asset (rooms_assets_all)
            public string DishOutlineMeshName; // Paired OUT_* outline mesh in Dining Room.asset
            public string ExtraBaseMeshName;   // Optional bowl/plate mesh (e.g. "Bowl" under Golden Soup)
            public string ExtraBaseOutName;    // Paired outline for ExtraBaseMeshName
            public bool IsZUpFbx;              // True for Blender FBX Z-up meshes (needs -90° X rotation)
            public float TargetWidthMeters;    // Auto-normalized horizontal size on top of Tray B
            public string BonusRoomToken;      // Room name granting bonus reward (matching native FEAST Menu text)
            public int BaseSteps;
            public ChefMealReward RewardKind;
            public int BaseAmount;
            public int BonusAmount;
        }

        private sealed class DiscountPriceSlot
        {
            public TMP_Text Tmp;
            public int SlotIndex; // 1..7 if detectable, else 0
            public bool Overridden;
            public string OriginalText;
            public string LastAppliedText;
            public bool SavedWrap;
            public bool OriginalWrap;
            public TextOverflowModes OriginalOverflow;
        }

        private sealed class ShopPriceCache
        {
            public GameObject MenuGo;
            public string ShopKey;
            public readonly List<DiscountPriceSlot> PriceSlots = new List<DiscountPriceSlot>(8);
            public readonly HashSet<IntPtr> FsmOwnerPtrs = new HashSet<IntPtr>();
            public readonly Dictionary<IntPtr, int> OwnerToSlotIndex = new Dictionary<IntPtr, int>();
            public bool HasAnyOverridden;
        }

        // Exact verified canonical sharedassets2 prefabs for Tinker's Locksmith (20g Workshop Contraptions)
        private static readonly CatalogItemDef[] WorkshopContraptions =
        {
            new CatalogItemDef { DisplayName = "POWER HAMMER",        PickedUpPrefabName = "POWER HAMMER",         IconPrefabName = "Power Hammer Icon",        PriceGold = 20 },
            new CatalogItemDef { DisplayName = "BURNING GLASS",       PickedUpPrefabName = "BURNING GLASS",        IconPrefabName = "Burning Glass Icon",       PriceGold = 20 },
            new CatalogItemDef { DisplayName = "ELECTROMAGNET",       PickedUpPrefabName = "Powerd Electromagnet", IconPrefabName = "ElectroMagnet Icon",       PriceGold = 20 },
            new CatalogItemDef { DisplayName = "LUCKY PURSE",         PickedUpPrefabName = "LUCKY PURSE",          IconPrefabName = "Lucky Purse Icon",         PriceGold = 20 },
            new CatalogItemDef { DisplayName = "JACK HAMMER",         PickedUpPrefabName = "JACK HAMMER",          IconPrefabName = "Jack Hammer Icon",         PriceGold = 20 },
            new CatalogItemDef { DisplayName = "DOWSING ROD",         PickedUpPrefabName = "DOWSING ROD",          IconPrefabName = "Dowsing Rod Icon",         PriceGold = 20 },
            new CatalogItemDef { DisplayName = "PICK SOUND AMP",      PickedUpPrefabName = "PICK SOUND AMPLIFIED", IconPrefabName = "Pick Sound Amplifier Icon",PriceGold = 20 },
            new CatalogItemDef { DisplayName = "DETECTOR SHOVEL",     PickedUpPrefabName = "DETECTOR SHOVEL",      IconPrefabName = "Detector Shovel Icon",     PriceGold = 20 },
        };

        // Exact verified canonical sharedassets2 prefabs for Black-Market Commissary (5th rare tool slot)
        private static readonly CatalogItemDef[] BlackMarketTools =
        {
            new CatalogItemDef { DisplayName = "METAL DETECTOR",      PickedUpPrefabName = "METAL DETECTOR",       IconPrefabName = "Metal Detector Icon",      PriceGold = 16 },
            new CatalogItemDef { DisplayName = "SHOVEL",              PickedUpPrefabName = "SHOVEL",               IconPrefabName = "Shovel Icon",              PriceGold = 12 },
            new CatalogItemDef { DisplayName = "SLEDGE HAMMER",       PickedUpPrefabName = "SLEDGE HAMMER",        IconPrefabName = "Sledge Hammer Icon",       PriceGold = 12 },
            new CatalogItemDef { DisplayName = "COMPASS",             PickedUpPrefabName = "COMPASS",              IconPrefabName = "Compass Icon",             PriceGold = 10 },
            new CatalogItemDef { DisplayName = "ORNATE COMPASS",      PickedUpPrefabName = "ORNATE COMPASS",       IconPrefabName = "Ornate Compass Icon",      PriceGold = 24 },
        };

        // Exact verified canonical sharedassets2 prefabs for Garrison Armory (Tomorrow random Armory stock)
        private static readonly CatalogItemDef[] ArmoryStockItems =
        {
            new CatalogItemDef { DisplayName = "Morning Star",        PickedUpPrefabName = "MORNING STAR",         IconPrefabName = "Morning Star Icon",        PriceGold = 8  },
            new CatalogItemDef { DisplayName = "Self-Igniting Torch", PickedUpPrefabName = "TORCH",                IconPrefabName = "Torch Icon",               PriceGold = 8  },
            new CatalogItemDef { DisplayName = "Knight's Shield",     PickedUpPrefabName = "KNIGHTS SHIELD",       IconPrefabName = "Knights Shield Icon",      PriceGold = 10 },
            new CatalogItemDef { DisplayName = "The Axe",             PickedUpPrefabName = "THE AXE",              IconPrefabName = "The Axe Icon",             PriceGold = 20 },
        };

        // Joya's Kitchen rotating vanilla Blessing of the Chef special meals (authentic descriptions, graphics & effects!)
        private static readonly ChefFeastMealDef[] BlessingOfTheChefMeals =
        {
            new ChefFeastMealDef
            {
                MenuName = "KEY LIME PIE",
                PriceGold = 8,
                FeastTextName = "KEYLIME TEXT",
                DishMeshName = "Keylime Pie",
                DishOutlineMeshName = "OUT Keylime Pie",
                IsZUpFbx = true,
                TargetWidthMeters = 0.34f,
                BonusRoomToken = "Locksmith",
                BaseSteps = 5,
                RewardKind = ChefMealReward.Keys,
                BaseAmount = 1,
                BonusAmount = 1
            },
            new ChefFeastMealDef
            {
                MenuName = "SLOPPY JIM",
                PriceGold = 8,
                FeastTextName = "SLOPPY JIM TEXT",
                DishMeshName = "Sloppy Jim",
                DishOutlineMeshName = "OUT Sloppy Jim",
                IsZUpFbx = true,
                TargetWidthMeters = 0.35f,
                BonusRoomToken = "Gymnasium",
                BaseSteps = 5,
                RewardKind = ChefMealReward.Gems,
                BaseAmount = 1,
                BonusAmount = 1
            },
            new ChefFeastMealDef
            {
                MenuName = "GOLDEN SUNRISE SOUP",
                PriceGold = 3,
                FeastTextName = "GOLDEN SOUP TEXT",
                DishMeshName = "golden SOup",
                DishOutlineMeshName = "OUT_golden soup",
                ExtraBaseMeshName = "Bowl",
                ExtraBaseOutName = "OUT_Bowl",
                IsZUpFbx = false,
                TargetWidthMeters = 0.36f,
                BonusRoomToken = "Morning Room",
                BaseSteps = 5,
                RewardKind = ChefMealReward.Gold,
                BaseAmount = 5,
                BonusAmount = 5
            },
            new ChefFeastMealDef
            {
                MenuName = "FRUIT COCKTAIL",
                PriceGold = 6,
                FeastTextName = "FRUIT COCKTAIL TEXT",
                DishMeshName = "Fruit Cocktail",
                DishOutlineMeshName = "Fruit OUT",
                IsZUpFbx = true,
                TargetWidthMeters = 0.22f,
                BonusRoomToken = "Wine Cellar",
                BaseSteps = 5,
                RewardKind = ChefMealReward.Fruit,
                BaseAmount = 2,
                BonusAmount = 2
            },
            new ChefFeastMealDef
            {
                MenuName = "MUDSLIDE ICECREAM",
                PriceGold = 5,
                FeastTextName = "MUDSLIDE TEXT",
                DishMeshName = "Ice Cream Bowl",
                DishOutlineMeshName = "OUT_Bowl",
                IsZUpFbx = true,
                TargetWidthMeters = 0.34f,
                BonusRoomToken = "Freezer",
                BaseSteps = 5,
                RewardKind = ChefMealReward.DirtPile,
                BaseAmount = 1,
                BonusAmount = 1
            },
        };

        private static readonly string[] ChefFruitPrefabNames =
        {
            "APPLE WITH LEAF",
            "ORANGE",
            "BANANA",
            "GREEN APPLE"
        };

        private static readonly string[] ArmoryDraftPoolLists =
        {
            "CENTER - Tier 1 G",
            "CORNER - Tier 1 G",
            "EDGE ADVANCE WESTWING - G",
            "EDGE ADVANCE EASTWING - G",
            "EDGE RETREAT WESTWING -  G",
            "EDGE RETREAT EASTTWING -  G",
            "EDGEPIERCE G"
        };

        private static readonly string[] IndependentBookshopLists =
        {
            "CORNER - RARE",
            "CORNER - RARE G",
            "CENTER - Tier 3",
            "EDGECREEP - RARE",
            "EDGEPIERCE - RARE"
        };

        private static readonly HashSet<string> KnownGreenRoomNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "TERRACE", "PATIO", "COURTYARD", "CLOISTER", "VERANDA", "GREENHOUSE",
            "MORNING ROOM", "SECRET GARDEN", "CONSERVATORY", "SOLARIUM",
            "AQUARIUM", "CORRIYARD", "INDOOR NURSERY", "THE BELVEDERE", "BELVEDERE"
        };

        private static readonly HashSet<string> KnownBlackprintNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "THE ARMORY", "ARMORY", "THRONE ROOM", "TREASURE TROVE", "ARIES COURT",
            "ORINDIAN RUINS", "ORINDIAN VESTIBULE", "CLOISTER OF ORINDIA"
        };

        // Static Harmony IntCompare intercept bridge (1ns fast-path when disarmed!)
        private static bool _shopPriceHarmonyPatched;
        private static volatile bool _priceInterceptArmed;
        private static string _armedShopKey;
        private static int _armedShopVariant;
        private static int _armedParamValue; // clearance slot / discount amount / discount pct
        private static HashSet<IntPtr> _armedFsmOwnerPtrs;
        private static Dictionary<IntPtr, int> _armedOwnerToSlot;

        // Cached per-day runtime state
        private readonly Dictionary<IntPtr, ShopPriceCache> _priceCaches = new Dictionary<IntPtr, ShopPriceCache>();
        private ShopPriceCache _activePriceCache;

        private int _clearanceCommissarySlot = 1; // 1..4 rolled daily
        private CatalogItemDef _dailyBlackMarketTool;
        private CatalogItemDef _dailyTinkerContraption;
        private ChefFeastMealDef _dailyJoyaMeal;
        private GameObject _lastKitchenRoomGo;
        private GameObject _lastBookshopRoomGo;
        private GameObject _joyaFeastFrameGo;
        private GameObject _joyaFeastTextGo;
        private string _joyaFeastTextBuiltFor;
        private GameObject _joyaFeastDish3DGo;
        private GameObject _joyaFeastDishBuiltForRoom;
        private string _joyaFeastDishBuiltForMeal;

        // Forbidden Bookshop (v3) diegetic spooky black leather tome resting atop the Bookshop display table
        private const string ForbiddenTomeObjectName = "CotR_ForbiddenTomeProp";
        private const string ForbiddenTomeHoverKey = "YellowShop.ForbiddenTome";
        private GameObject _forbiddenTomeRoot;
        private BoxCollider _forbiddenTomeCollider;
        private Light _forbiddenTomeLight;
        private bool _forbiddenTomeHovered;
        private static Material _cachedBlackLeatherMat;
        private static Material _cachedCrimsonRibbonMat;
        private static Material _cachedTarnishedBrassMat;

        private bool _blackMarketToolBoughtToday;
        private bool _joyaMealBoughtToday;
        private bool _tinkerContraptionBoughtToday;
        private bool _celestialAlmanacBoughtToday;
        private bool _forbiddenTomeTakenToday;
        private bool _souvenirParcelTakenToday;
        private bool _snowglobeBoughtToday;

        private bool _showroomHeistLockedToday;
        private bool _showroomHeistPendingClose;
        private bool _showroomHeistExitSent;
        private float _showroomHeistTriggerTime;
        private float _showroomHeistExitSentAt;
        private GameObject _showroomHeistMenuGo;
        private GameObject _lastShowroomRoomGo;
        private int _showroomGoldSpentToday;
        private readonly List<Collider> _disabledHeistMenuColliders = new List<Collider>(6);
        private readonly List<(Transform GuardTf, float TargetYaw, float StartTime)> _poppingFakeGuards = new List<(Transform, float, float)>(4);
        private static Mesh _cachedFakeGuardMesh;
        private static Material _cachedFakeGuardMat;
        private const string FakeGuardAddressablesKey = "Assets/Fury Studios/Modified Rooms/Meshes/Closed Exhibit.asset";
        private const string FakeGuardsContainerName = "CotR_ShowroomHeistGuards";

        private bool _forbiddenRareDraftPending;

        // Pending Tomorrow deliveries on dawn
        private bool _dawnDeliveriesChecked;
        private float _nextDawnDeliveryRetry;
        private float _nextEngineSyncRetry;
        private float _stepsHudBecameActiveAt;
        private int _currentDayNum = 1;

        // Cached HUD & DAY FSM references (O(depth) lookup under /__SYSTEM and /DAY — zero global scans!)
        private FsmInt _goldHudVar;
        private FsmInt _keysHudVar;
        private GameObject _stepsHudGo;
        private PlayMakerFSM _dayFsm;
        private float _nextHudVarLookup;
        private int _lastTrackedGold = -1;
        private int _lastTrackedKeys = -1;
        private float _nextEmergencyKeyCheck;
        private int _lastEmergencyKeyTier = -1; // 0=Common(0 keys), 1=Unusual(1-2), 2=Rare(3+)

        // Robust shop purchase tracking (grace window after menu close + native Kitchen Menu FSM counters)
        private string _recentOpenShopKey;
        private int _recentOpenShopVariant;
        private float _recentOpenShopGraceUntil;
        private float _suppressGoldTrackingUntil;
        private PlayMakerFSM _kitchenMenuFsm;
        private FsmInt _kitchenPurchaseCountVar;
        private FsmInt _kitchenSalesCountVar;
        private int _lastKitchenPurchaseCount = -1;
        private int _lastKitchenSalesCount = -1;
        private float _lastKitchenSynergyTriggerTime = -10f;

        // Entrance Hall Souvenir Gift-Wrapped Parcel (Souvenir Gift Shop v1 Tomorrow delivery)
        private const string SouvenirParcelObjectName = "CotR_SouvenirGiftParcel";
        private const string SouvenirParcelHoverKey = "YellowShop.SouvenirParcel";
        private GameObject _souvenirParcelRoot;
        private GameObject _souvenirParcelClosedGo;
        private GameObject _souvenirParcelOpenGo;
        private BoxCollider _souvenirParcelCollider;
        private bool _souvenirParcelHovered;
        private bool _souvenirParcelOpenedToday;
        private int _souvenirParcelSpawnRetries;
        private float _nextSouvenirParcelSpawnRetry;

        // Cached DRAFT UI / PLAN MANAGEMENT / THE GRID watcher for Forbidden Bookshop & Botanical Gift Shop
        private GameObject _draftUiGo;
        private PlayMakerFSM _draftUiFsm;
        private FsmBool _draftUiAreDraftingVar;
        private PlayMakerFSM _planManagementFsm;
        private PlayMakerFSM _gridDataFsm;
        private float _nextDraftUiLookup;
        private bool _wasDraftUiActive;
        private bool _botanicalStandingWaiverActive;
        private bool _botanicalAdjacentWaiverActive;
        private float _botanicalAdjacentWaiverArmedAt;
        private bool _forbiddenWaiverActive;
        private float _forbiddenWaiverArmedAt;
        private readonly List<(string EngineName, FsmInt GemVar, int OriginalCost, bool IsGreenRoom)> _tempWaivedGemCosts = new List<(string, FsmInt, int, bool)>(24);

        // Cached Gift Shop souvenir count & Trophy count
        private float _nextTrophyCountRefresh;
        private int _cachedTrophyCount;
        private int _cachedGiftSouvenirCount;
        private bool _lastGarrisonArmoryInside;

        // ============================================================================================
        // 1. INITIALIZATION & DAILY RESET
        // ============================================================================================

        private void InitializeShopUpgradeEffects(HarmonyLib.Harmony harmony)
        {
            if (_shopPriceHarmonyPatched || harmony == null) return;
            try
            {
                var target = typeof(IntCompare).GetMethod("OnEnter", BindingFlags.Public | BindingFlags.Instance);
                var prefix = typeof(YellowShopUpgrades).GetMethod(nameof(ShopPrice_IntCompare_Prefix), BindingFlags.NonPublic | BindingFlags.Static);
                if (target != null && prefix != null)
                {
                    harmony.Patch(target, prefix: new HarmonyMethod(prefix));
                    _shopPriceHarmonyPatched = true;
                    ExpansionCore.DebugInfo("[YellowShopUpgrades] Patched PlayMaker IntCompare.OnEnter for shop discounts & Showroom Heist.");
                }

                var startDraftTarget = typeof(RoomDraftHelper).GetMethod(nameof(RoomDraftHelper.StartDraft), BindingFlags.Public | BindingFlags.Instance);
                var startRedraftTarget = typeof(RoomDraftHelper).GetMethod(nameof(RoomDraftHelper.StartRedraft), BindingFlags.Public | BindingFlags.Instance);
                var draftPrefix = typeof(YellowShopUpgrades).GetMethod(nameof(BotanicalGiftShop_StartDraft_Prefix), BindingFlags.NonPublic | BindingFlags.Static);
                if (draftPrefix != null)
                {
                    if (startDraftTarget != null)
                        harmony.Patch(startDraftTarget, prefix: new HarmonyMethod(draftPrefix));
                    if (startRedraftTarget != null)
                        harmony.Patch(startRedraftTarget, prefix: new HarmonyMethod(draftPrefix));
                    ExpansionCore.DebugInfo("[YellowShopUpgrades] Patched RoomDraftHelper.StartDraft & StartRedraft for Botanical Gift Shop adjacency gem waiver.");
                }

                var performValTarget = typeof(RoomDraftHelper).GetMethod(nameof(RoomDraftHelper.PerformValidation), BindingFlags.Public | BindingFlags.Instance);
                var performValPostfix = typeof(YellowShopUpgrades).GetMethod(nameof(ForbiddenTome_PerformValidation_Postfix), BindingFlags.NonPublic | BindingFlags.Static);
                if (performValTarget != null && performValPostfix != null)
                {
                    harmony.Patch(performValTarget, postfix: new HarmonyMethod(performValPostfix));
                    ExpansionCore.DebugInfo("[YellowShopUpgrades] Patched RoomDraftHelper.PerformValidation for Forbidden Tome Free Rare Slot 3 injection.");
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[YellowShopUpgrades] IntCompare patch failed: {ex.Message}");
            }
        }

        private void ResetDailyUpgradeEffects(int dayNumber)
        {
            RestoreAllShopPriceOverrides();
            DisarmShopPriceIntercepts();
            RestoreTemporaryWaivedGemCosts();

            _priceCaches.Clear();
            _activePriceCache = null;

            _currentDayNum = Math.Max(1, dayNumber);
            _blackMarketToolBoughtToday = false;
            _joyaMealBoughtToday = false;
            _lastKitchenRoomGo = null;
            _lastBookshopRoomGo = null;
            SetForbiddenTomeHover(false);
            _forbiddenTomeRoot = null;
            _forbiddenTomeCollider = null;
            _forbiddenTomeLight = null;
            DestroyJoyaFeastUiClones();
            DestroyGiftshopPopupClone();
            _joyaFeastDish3DGo = null;
            _joyaFeastDishBuiltForRoom = null;
            _joyaFeastDishBuiltForMeal = null;
            _tinkerContraptionBoughtToday = false;
            _celestialAlmanacBoughtToday = false;
            _forbiddenTomeTakenToday = false;
            _souvenirParcelTakenToday = false;
            _snowglobeBoughtToday = false;
            RestoreDisabledHeistMenuColliders();
            _showroomHeistLockedToday = false;
            _showroomHeistPendingClose = false;
            _showroomHeistExitSent = false;
            _showroomHeistTriggerTime = 0f;
            _showroomHeistExitSentAt = 0f;
            _showroomHeistMenuGo = null;
            _lastShowroomRoomGo = null;
            _showroomGoldSpentToday = 0;
            _poppingFakeGuards.Clear();
            _forbiddenRareDraftPending = false;

            _goldHudVar = null;
            _keysHudVar = null;
            _stepsHudGo = null;
            _dayFsm = null;
            _lastTrackedGold = -1;
            _lastTrackedKeys = -1;
            _lastEmergencyKeyTier = -1;
            _recentOpenShopKey = null;
            _recentOpenShopVariant = 0;
            _recentOpenShopGraceUntil = 0f;
            _suppressGoldTrackingUntil = 0f;
            _kitchenMenuFsm = null;
            _kitchenPurchaseCountVar = null;
            _kitchenSalesCountVar = null;
            _lastKitchenPurchaseCount = -1;
            _lastKitchenSalesCount = -1;
            _lastKitchenSynergyTriggerTime = -10f;
            _draftUiGo = null;
            _draftUiFsm = null;
            _draftUiAreDraftingVar = null;
            _planManagementFsm = null;
            _gridDataFsm = null;
            _wasDraftUiActive = false;
            _botanicalStandingWaiverActive = false;
            _botanicalAdjacentWaiverActive = false;
            _forbiddenWaiverActive = false;
            _botanicalAdjacentWaiverArmedAt = 0f;
            _lastGarrisonArmoryInside = false;

            DestroyEntranceSouvenirParcel();
            _souvenirParcelOpenedToday = false;
            _souvenirParcelSpawnRetries = 0;
            _nextSouvenirParcelSpawnRetry = 0f;

            float now = Time.unscaledTime;
            _nextHudVarLookup = now + 0.31f;
            _nextEmergencyKeyCheck = now + 0.53f;
            _nextDraftUiLookup = now + 0.43f;
            _nextTrophyCountRefresh = now + 0.67f;
            _dawnDeliveriesChecked = false;
            _stepsHudBecameActiveAt = 0f;
            _nextDawnDeliveryRetry = now + 0.85f;
            _nextEngineSyncRetry = now + 0.15f;

            // Deterministic per-day shop rolls seeded by day + slot
            int seed = _currentDayNum * 7919 + Math.Max(1, GameBridge.SaveSlot()) * 313;
            var rng = new System.Random(seed);
            _clearanceCommissarySlot = rng.Next(1, 5); // 1..4
            _dailyJoyaMeal = BlessingOfTheChefMeals[rng.Next(BlessingOfTheChefMeals.Length)];
            _dailyBlackMarketTool = PickUnownedCatalogItem(BlackMarketTools, rng);
            _dailyTinkerContraption = PickUnownedCatalogItem(WorkshopContraptions, rng);

            // Apply daily structural draft-pool upgrades (Independent Bookshop, Squire's Armory)
            ApplyDailyDraftPoolUpgrades();
        }

        private void OnShopUpgradeConfirmedImmediate(ShopDef shop, int variant, int previousVariant = 0)
        {
            if (shop == null) return;

            // Reset cached shop price overrides / hover popups so switching variants takes effect immediately
            RestoreAllShopPriceOverrides();
            DisarmShopPriceIntercepts();
            HideJoyaFeastHoverVisuals();
            HideGiftshopHoverPopup();

            if (shop.Key == "LOCKSMITH")
            {
                if (previousVariant == 2 && variant != 2)
                {
                    var eng = FindShopRoomEngine(shop);
                    if (eng != null) RemoveEngineFromPickerList("RARITY BUMP MAJOR", eng);
                }
                _lastEmergencyKeyTier = -1; // force immediate rarity sync if entering v2, or clear cached tier if leaving
            }
            else if (shop.Key == "BOOKSHOP")
            {
                if (previousVariant == 1 && variant != 1)
                {
                    var eng = FindShopRoomEngine(shop);
                    if (eng != null) DraftPoolService.RemoveRoom(eng, IndependentBookshopLists, setPoolRemoval: false);
                }
                if (variant == 1)
                    ApplyDailyDraftPoolUpgrades();

                if (previousVariant == 3 && variant != 3 && _forbiddenTomeRoot != null)
                {
                    SetForbiddenTomeHover(false);
                    Object.Destroy(_forbiddenTomeRoot);
                    _forbiddenTomeRoot = null;
                    _forbiddenTomeCollider = null;
                    _forbiddenTomeLight = null;
                }
                if (variant == 3 && _lastBookshopRoomGo != null)
                    SpawnForbiddenTomeInBookshop(_lastBookshopRoomGo.transform);
            }
            else if (shop.Key == "ARMORY")
            {
                if (previousVariant == 1 && variant != 1 && GetActiveChessPower() != 2)
                {
                    var eng = FindShopRoomEngine(shop);
                    if (eng != null) DraftPoolService.RemoveRoom(eng, ArmoryDraftPoolLists, setPoolRemoval: false);
                }
                if (variant == 1)
                    ApplyDailyDraftPoolUpgrades();

                if (previousVariant == 3 && variant != 3)
                {
                    _lastGarrisonArmoryInside = false;
                    if (_saveData != null && _saveData.EndedInGarrisonArmory && _saveData.EndedInGarrisonArmoryDay == _currentDayNum)
                    {
                        _saveData.EndedInGarrisonArmory = false;
                        _saveData.EndedInGarrisonArmoryDay = 0;
                        SaveUpgradedShopsForSlot();
                    }
                }
                if (variant == 3 && _currentShop?.Key == "ARMORY")
                    OnRoomChangedForEffects("THE ARMORY", shop);
            }
            else if (shop.Key == "GIFTSHOP")
            {
                SyncBotanicalGiftShopStandingWaiver(_currentShop);
            }

            SyncAllMenuRowVisibility();
        }

        // ============================================================================================
        // 2. PER-FRAME EFFECTS TICK (ZERO-ALLOC, THROTTLED)
        // ============================================================================================

        private void TickShopUpgradeEffects()
        {
            float now = Time.unscaledTime;

            // 0. Ensure persisted shop upgrade cards/metadata are applied to Room Engines as soon as SaveSlot is ready
            // (O(1) pointer check once applied — zero per-frame overhead after dawn sync!)
            var gm = GridManager.Instance;
            if (gm != null && _appliedEnginesGridPtr != gm.Pointer && now >= _nextEngineSyncRetry)
            {
                _nextEngineSyncRetry = now + 0.25f;
                ApplyAllPersistedShopUpgradesToEngines();
            }

            // 1. Resolve cached HUD / DAY references once per day via O(depth) Transform.Find (zero global scans!)
            if ((_goldHudVar == null || _keysHudVar == null || _stepsHudGo == null || _dayFsm == null) && now >= _nextHudVarLookup)
            {
                _nextHudVarLookup = now + 1.5f;
                ResolveHudResourceVars();
            }

            // 2. Deliver pending Tomorrow rewards ONLY once /__SYSTEM/HUD/Steps is active and /DAY dawn setup has settled
            if (!_dawnDeliveriesChecked && now >= _nextDawnDeliveryRetry)
                TryDeliverPendingTomorrowRewards(now);

            // 2b. Retry Entrance Hall Souvenir Parcel spawn if Entrance Hall was not yet ready at dawn
            if (_dawnDeliveriesChecked && _souvenirParcelRoot == null && !_souvenirParcelOpenedToday &&
                _saveData.PendingSouvenirParcelDay > 0 && _currentDayNum > _saveData.PendingSouvenirParcelDay &&
                now >= _nextSouvenirParcelSpawnRetry)
            {
                TrySpawnOrFallbackEntranceSouvenirParcel(now);
            }

            // 2c. Tick physical Entrance Hall Souvenir Gift-Wrapped Parcel hover/click interaction
            if (_souvenirParcelRoot != null && !_souvenirParcelOpenedToday)
                TickEntranceSouvenirParcelInteraction();

            // 2c2. Tick Forbidden Bookshop diegetic black leather tome hover/click & subtle crimson pulse
            if (_forbiddenTomeRoot != null && !_forbiddenTomeTakenToday)
                TickForbiddenTomeInteraction(now);

            // 2d. Poll native Kitchen Menu purchase counters (catches 0-gold Coupon/Arch Aries purchases & close-frame timing!)
            TickKitchenNativePurchaseCounter(now);

            // 2e. Showroom Heist deferred menu close (wait for item grant, close natively via Exit Sign, then lock & spawn fake guards)
            if (_showroomHeistPendingClose)
                TickShowroomHeistClose(now);

            // 2f. Spring-loaded Closed Exhibit fake guard pop-up animation inside Showroom
            if (_poppingFakeGuards.Count > 0)
                TickShowroomFakeGuardPopups(now);

            // 3. Emergency Keysmith dynamic rarity (runs only when Locksmith v2 is owned and Keys count changes)
            if (GetShopUpgradeVariant("LOCKSMITH") == 2 && _keysHudVar != null && now >= _nextEmergencyKeyCheck)
            {
                _nextEmergencyKeyCheck = now + 0.55f;
                int keys = _keysHudVar.Value;
                if (keys != _lastTrackedKeys)
                {
                    _lastTrackedKeys = keys;
                    SyncEmergencyKeysmithRarity(keys);
                }
            }

            // 4. Draft UI watcher for Forbidden Bookshop (v3) & Botanical Gift Shop (v2)
            bool needDraftWatcher = _forbiddenRareDraftPending ||
                                    _botanicalAdjacentWaiverActive ||
                                    _tempWaivedGemCosts.Count > 0 ||
                                    (GetShopUpgradeVariant("GIFTSHOP") == 2 && _currentShop?.Key == "GIFTSHOP");
            if (needDraftWatcher || _wasDraftUiActive)
                TickDraftUiHooks(now);
        }

        private void TryDeliverPendingTomorrowRewards(float now)
        {
            if (BluePrinceFramework.Persistence.QuickSaveRuntimeGate.IsQuickLoadActive)
            {
                _nextDawnDeliveryRetry = now + 0.45f;
                return;
            }
            if (_stepsHudGo == null || _dayFsm == null)
                ResolveHudResourceVars();

            // CRITICAL: /__SYSTEM/HUD/Steps starts INACTIVE in level2 and is only activated when /DAY reaches
            // State 24 ("Mouse On"). PlayMaker drops SendEvent("Update") on inactive GameObjects!
            // Wait until Steps is activeInHierarchy AND /DAY has finished all vanilla dawn steps/gold/gem setup
            // (settled in "Wait for Reset", or a safe 2.5s fallback after Steps becomes active).
            if (_stepsHudGo == null || !_stepsHudGo.activeInHierarchy)
            {
                _nextDawnDeliveryRetry = now + 0.45f;
                return;
            }

            if (_stepsHudBecameActiveAt <= 0f)
                _stepsHudBecameActiveAt = now;

            bool daySettled = (_dayFsm != null && string.Equals(_dayFsm.ActiveStateName, "Wait for Reset", StringComparison.OrdinalIgnoreCase))
                || (now >= _stepsHudBecameActiveAt + 2.5f);
            if (!daySettled)
            {
                _nextDawnDeliveryRetry = now + 0.35f;
                return;
            }

            if (GameBridge.Count("Steps") < 0 || GameBridge.Count("Gold") < 0)
            {
                _nextDawnDeliveryRetry = now + 0.5f;
                return;
            }

            int liveDay = GameBridge.Day();
            if (liveDay > 0)
                _currentDayNum = liveDay;

            _dawnDeliveriesChecked = true;
            SyncUpgradedShopsForSlot();

            bool dirty = false;
            var msgs = new List<string>(4);

            // A. Breakfast Kitchen: +10 Steps tomorrow
            if (_saveData.PendingBreakfastSteps > 0 && _currentDayNum > _saveData.PendingBreakfastDay)
            {
                int steps = _saveData.PendingBreakfastSteps;
                if (GameBridge.Give("Steps", steps, sound: true))
                {
                    msgs.Add($"Breakfast Kitchen: +{steps} Steps");
                    _saveData.PendingBreakfastSteps = 0;
                    _saveData.PendingBreakfastDay = 0;
                    dirty = true;
                }
                else
                {
                    // Retry later rather than dropping the reward
                    _dawnDeliveriesChecked = false;
                    _nextDawnDeliveryRetry = now + 0.75f;
                }
            }

            // B. Duty-Free Showroom: 25% Gold rebate tomorrow (up to +20g)
            if (_saveData.PendingDutyFreeGold > 0 && _currentDayNum > _saveData.PendingDutyFreeDay)
            {
                int gold = _saveData.PendingDutyFreeGold;
                if (GameBridge.Give("Gold", gold, sound: true))
                {
                    msgs.Add($"Duty-Free Rebate: +{gold} Gold");
                    _saveData.PendingDutyFreeGold = 0;
                    _saveData.PendingDutyFreeDay = 0;
                    dirty = true;
                }
            }

            // C. Souvenir Gift Shop: Physical Gift-Wrapped Parcel delivered to the Entrance Hall tomorrow!
            if (_saveData.PendingSouvenirParcelDay > 0 && _currentDayNum > _saveData.PendingSouvenirParcelDay)
            {
                if (TrySpawnEntranceSouvenirParcel())
                {
                    msgs.Add("Souvenir Parcel placed in Entrance Hall");
                }
                else
                {
                    _souvenirParcelSpawnRetries = 1;
                    _nextSouvenirParcelSpawnRetry = now + 0.75f;
                }
            }

            // D. Garrison Armory: Ended previous day inside The Armory -> 1 random Armory item!
            if (_saveData.EndedInGarrisonArmory && _currentDayNum > _saveData.EndedInGarrisonArmoryDay)
            {
                var item = ArmoryStockItems[UnityEngine.Random.Range(0, ArmoryStockItems.Length)];
                if (GrantCatalogItemToInventory(item))
                    msgs.Add($"Garrison Armory: {item.DisplayName}");
                _saveData.EndedInGarrisonArmory = false;
                _saveData.EndedInGarrisonArmoryDay = 0;
                dirty = true;
            }

            if (dirty)
                SaveUpgradedShopsForSlot();

            if (msgs.Count > 0)
                ExpansionCore.DebugInfo($"[YellowShopUpgrades] Delivered dawn shop bonuses (Day {_currentDayNum}): {string.Join("  •  ", msgs)}");
        }

        private void ResolveHudResourceVars()
        {
            // O(depth) lookup under always-active /__SYSTEM (finds inactive children like HUD/Steps with zero global scan!)
            var sys = GameObject.Find("/__SYSTEM");
            if (sys != null)
            {
                Transform sysTf = sys.transform;
                if (_stepsHudGo == null)
                {
                    var stepsTf = sysTf.Find("HUD/Steps");
                    if (stepsTf != null) _stepsHudGo = stepsTf.gameObject;
                }
                if (_goldHudVar == null)
                {
                    var goldTf = sysTf.Find("HUD/Gold");
                    if (goldTf != null)
                    {
                        var fsms = goldTf.GetComponents<PlayMakerFSM>();
                        for (int i = 0; i < fsms.Length; i++)
                        {
                            var v = fsms[i]?.FsmVariables?.FindFsmInt("GOLD");
                            if (v != null) { _goldHudVar = v; _lastTrackedGold = v.Value; break; }
                        }
                    }
                }
                if (_keysHudVar == null)
                {
                    var keysTf = sysTf.Find("HUD/Keys");
                    if (keysTf != null)
                    {
                        var fsms = keysTf.GetComponents<PlayMakerFSM>();
                        for (int i = 0; i < fsms.Length; i++)
                        {
                            var v = fsms[i]?.FsmVariables?.FindFsmInt("KEYS");
                            if (v != null) { _keysHudVar = v; break; }
                        }
                    }
                }
            }

            if (_dayFsm == null)
            {
                var dayGo = GameObject.Find("/DAY");
                if (dayGo != null)
                    _dayFsm = dayGo.GetComponent<PlayMakerFSM>();
            }
        }

        private void ResolveKitchenMenuPurchaseVars()
        {
            _kitchenMenuFsm = null;
            _kitchenPurchaseCountVar = null;
            _kitchenSalesCountVar = null;
            _lastKitchenPurchaseCount = -1;
            _lastKitchenSalesCount = -1;

            for (int i = 0; i < _menuStates.Count; i++)
            {
                if (_menuStates[i].Shop.Key == "KITCHEN" && _menuStates[i].MenuGo != null)
                {
                    var fsms = _menuStates[i].MenuGo.GetComponents<PlayMakerFSM>();
                    for (int f = 0; f < fsms.Length; f++)
                    {
                        var fsm = fsms[f];
                        if (fsm == null) continue;
                        var ints = fsm.FsmVariables?.IntVariables;
                        if (ints == null) continue;
                        FsmInt kp = null;
                        FsmInt sl = null;
                        for (int v = 0; v < ints.Length; v++)
                        {
                            var iv = ints[v];
                            if (iv == null || string.IsNullOrEmpty(iv.Name)) continue;
                            if (kp == null && string.Equals(iv.Name, "Kitchen PURCHASE", StringComparison.OrdinalIgnoreCase))
                                kp = iv;
                            else if (sl == null && string.Equals(iv.Name, "Sales", StringComparison.OrdinalIgnoreCase))
                                sl = iv;
                        }
                        if (kp != null || sl != null)
                        {
                            _kitchenMenuFsm = fsm;
                            _kitchenPurchaseCountVar = kp;
                            _kitchenSalesCountVar = sl;
                            _lastKitchenPurchaseCount = kp != null ? kp.Value : -1;
                            _lastKitchenSalesCount = sl != null ? sl.Value : -1;
                            break;
                        }
                    }
                    break;
                }
            }
        }

        private void TickKitchenNativePurchaseCounter(float now)
        {
            int kitchenVariant = GetShopUpgradeVariant("KITCHEN");
            if (kitchenVariant != 1 && kitchenVariant != 2) return;
            if (_kitchenPurchaseCountVar == null && _kitchenSalesCountVar == null) return;

            bool purchased = false;
            if (_kitchenPurchaseCountVar != null)
            {
                int cur = _kitchenPurchaseCountVar.Value;
                if (_lastKitchenPurchaseCount >= 0 && cur > _lastKitchenPurchaseCount)
                    purchased = true;
                _lastKitchenPurchaseCount = cur;
            }
            if (_kitchenSalesCountVar != null)
            {
                int cur = _kitchenSalesCountVar.Value;
                if (_lastKitchenSalesCount >= 0 && cur > _lastKitchenSalesCount)
                    purchased = true;
                _lastKitchenSalesCount = cur;
            }

            if (purchased)
                TriggerKitchenFoodPurchaseSynergies(kitchenVariant);
        }


        // ============================================================================================
        // 3. ROOM ENTRY & GARRISON ARMORY TRACKING
        // ============================================================================================

        private void OnRoomChangedForEffects(string roomName, ShopDef currentShop)
        {
            // Garrison Armory (Armory v3): track whether player currently stands inside The Armory
            if (GetShopUpgradeVariant("ARMORY") == 3)
            {
                bool insideArmory = currentShop != null && currentShop.Key == "ARMORY";
                if (insideArmory != _lastGarrisonArmoryInside)
                {
                    _lastGarrisonArmoryInside = insideArmory;
                    int liveDay = GameBridge.Day();
                    if (liveDay > 0) _currentDayNum = liveDay;
                    _saveData.EndedInGarrisonArmory = insideArmory;
                    _saveData.EndedInGarrisonArmoryDay = insideArmory ? Math.Max(1, _currentDayNum) : 0;
                    SaveUpgradedShopsForSlot();
                }
            }

            // Botanical Gift Shop (v2): immediately waive Green Room gem costs while standing inside Botanical Gift Shop
            // so PLAN MANAGEMENT reads GEM COST = 0 natively (hides gem badge & works even at 0 Gems held / across rerolls).
            SyncBotanicalGiftShopStandingWaiver(currentShop);
        }

        private static string GetStableShopCoordKey(string shopKey, GameObject roomGo)
        {
            if (roomGo == null) return shopKey ?? "";
            Vector3 p = roomGo.transform.position;
            return $"{shopKey}@{Mathf.RoundToInt(p.x / 10f)},{Mathf.RoundToInt(p.z / 10f)}";
        }

        internal static void SuspendTemporaryWaiversForQuickSave()
        {
            if (_instance == null) return;
            _instance._botanicalStandingWaiverActive = false;
            _instance._botanicalAdjacentWaiverActive = false;
            _instance._forbiddenWaiverActive = false;
            _instance.RestoreTemporaryWaivedGemCosts();
        }

        internal static void ResumeTemporaryWaiversAfterQuickSave()
        {
            if (_instance == null) return;
            _instance.SyncBotanicalGiftShopStandingWaiver(_instance._currentShop);
        }

        internal static void CaptureQuickSave(QuickSave.YellowShopsQuickSaveData dst)
        {
            if (dst == null || _instance == null) return;
            dst.YellowActiveToday = _instance._yellowActiveToday;
            dst.PurchasedDiskToday = _instance._purchasedToday;
            dst.PurchasedInMenuName = _instance._purchasedInMenuName ?? "";
            dst.EnteredShopCoordsToday = new List<string>(_instance._enteredShopCoordsToday);

            dst.BlackMarketToolBoughtToday = _instance._blackMarketToolBoughtToday;
            dst.JoyaMealBoughtToday = _instance._joyaMealBoughtToday;
            dst.TinkerContraptionBoughtToday = _instance._tinkerContraptionBoughtToday;
            dst.CelestialAlmanacBoughtToday = _instance._celestialAlmanacBoughtToday;
            dst.ForbiddenTomeTakenToday = _instance._forbiddenTomeTakenToday;
            dst.SouvenirParcelTakenToday = _instance._souvenirParcelTakenToday;
            dst.SnowglobeBoughtToday = _instance._snowglobeBoughtToday;
            dst.SouvenirParcelOpenedToday = _instance._souvenirParcelOpenedToday;

            dst.ShowroomHeistLockedToday = _instance._showroomHeistLockedToday;
            dst.ShowroomGoldSpentToday = _instance._showroomGoldSpentToday;
            dst.ForbiddenRareDraftPending = _instance._forbiddenRareDraftPending;
            dst.DawnDeliveriesChecked = _instance._dawnDeliveriesChecked;
        }

        internal static void RestoreQuickSave(QuickSave.YellowShopsQuickSaveData src)
        {
            if (src == null || _instance == null) return;
            _instance._yellowActiveToday = src.YellowActiveToday;
            _instance._purchasedToday = src.PurchasedDiskToday;
            _instance._purchasedInMenuName = src.PurchasedInMenuName ?? "";
            _instance._enteredShopCoordsToday.Clear();
            if (src.EnteredShopCoordsToday != null)
            {
                for (int i = 0; i < src.EnteredShopCoordsToday.Count; i++)
                    if (!string.IsNullOrWhiteSpace(src.EnteredShopCoordsToday[i]))
                        _instance._enteredShopCoordsToday.Add(src.EnteredShopCoordsToday[i]);
            }

            _instance._blackMarketToolBoughtToday = src.BlackMarketToolBoughtToday;
            _instance._joyaMealBoughtToday = src.JoyaMealBoughtToday;
            _instance._tinkerContraptionBoughtToday = src.TinkerContraptionBoughtToday;
            _instance._celestialAlmanacBoughtToday = src.CelestialAlmanacBoughtToday;
            _instance._forbiddenTomeTakenToday = src.ForbiddenTomeTakenToday;
            _instance._souvenirParcelTakenToday = src.SouvenirParcelTakenToday;
            _instance._snowglobeBoughtToday = src.SnowglobeBoughtToday;
            _instance._souvenirParcelOpenedToday = src.SouvenirParcelOpenedToday;

            _instance._showroomHeistLockedToday = src.ShowroomHeistLockedToday;
            _instance._showroomGoldSpentToday = src.ShowroomGoldSpentToday;
            _instance._forbiddenRareDraftPending = src.ForbiddenRareDraftPending;
            _instance._dawnDeliveriesChecked = src.DawnDeliveriesChecked;

            _instance._botanicalStandingWaiverActive = false;
            _instance._botanicalAdjacentWaiverActive = false;
            _instance._forbiddenWaiverActive = false;
            _instance._tempWaivedGemCosts.Clear();
            _instance._lastGarrisonArmoryInside = _saveData != null && _saveData.EndedInGarrisonArmory;
            _instance._lastTrackedGold = -1;
            _instance._lastTrackedKeys = -1;
        }

        internal static void RefreshAfterQuickLoad()
        {
            if (_instance == null) return;
            // Re-latch Kitchen native purchase counters to the QuickLoaded FSM values so restored
            // purchases never false-trigger Herb Kitchen / Breakfast Kitchen synergies!
            if (_instance._kitchenPurchaseCountVar != null)
                _instance._lastKitchenPurchaseCount = _instance._kitchenPurchaseCountVar.Value;
            if (_instance._kitchenSalesCountVar != null)
                _instance._lastKitchenSalesCount = _instance._kitchenSalesCountVar.Value;

            _instance._lastTrackedGold = GameBridge.Count("Gold");
            _instance._lastTrackedKeys = GameBridge.Count("Keys");
            _instance.SyncBotanicalGiftShopStandingWaiver(_instance._currentShop);
        }

        private void OnShopRoomEnteredEffects(ShopDef shop, GameObject roomGo)
        {
            if (shop == null || roomGo == null) return;
            int variant = GetShopUpgradeVariant(shop.Key);
            if (shop.Key == "SHOWROOM")
                _lastShowroomRoomGo = roomGo;
            if (shop.Key == "KITCHEN")
                _lastKitchenRoomGo = roomGo;
            if (shop.Key == "BOOKSHOP")
                _lastBookshopRoomGo = roomGo;

            if (variant <= 0) return;

            string coordKey = GetStableShopCoordKey(shop.Key, roomGo);
            bool firstVisitToInstance = _enteredShopCoordsToday.Add(coordKey);

            // Forbidden Bookshop (v3): place diegetic spooky black leather Forbidden Tome atop the existing books on the display table
            if (shop.Key == "BOOKSHOP" && variant == 3)
            {
                SpawnForbiddenTomeInBookshop(roomGo.transform);
            }

            // Duty-Free Showroom (v2): doors are always unlocked
            if (shop.Key == "SHOWROOM" && variant == 2)
            {
                GameBridge.UnlockDoors(roomGo.transform);
            }

            // Showroom Heist (v3): preload Closed Exhibit mesh for fake guards; if alarm already tripped today, keep counter & doors locked
            if (shop.Key == "SHOWROOM" && variant == 3)
            {
                BluePrinceFramework.Assets.VanillaMeshProvider.Instance.RequestAsset(FakeGuardAddressablesKey);
                if (_showroomHeistLockedToday)
                {
                    DisableShopCounterColliders(roomGo.transform);
                    SpawnShowroomHeistFakeGuards(roomGo.transform, animate: false);
                }
            }

            if (!firstVisitToInstance) return;

            // Black-Market Commissary (v3): 3 Gold entry toll, or locks the far door!
            if (shop.Key == "COMMISSARY" && variant == 3)
            {
                int gold = GameBridge.Count("Gold");
                if (gold >= 3)
                {
                    GameBridge.Give("Gold", -3, sound: true);
                    NativeBlueprintUi.ShowCostTradeoffBanner(
                        "BLACK-MARKET", "COMMISSARY", "-3 GOLD",
                        holdSeconds: 2.2f,
                        costTint: new Color(0.98f, 0.87f, 0.45f, 1f));
                }
                else
                {
                    LockOneFarDoorInRoom(roomGo.transform);
                    NativeBlueprintUi.ShowCostTradeoffBanner(
                        "BLACK-MARKET", "COMMISSARY", "FAR DOOR LOCKED",
                        holdSeconds: 2.4f,
                        titleTint: new Color(0.96f, 0.48f, 0.48f, 1f));
                }
            }

            // Apprentice Locksmith (v1): spawn a free Brass Key pickup inside Locksmith
            if (shop.Key == "LOCKSMITH" && variant == 1)
            {
                SpawnFreeBrassKeyInLocksmith(roomGo.transform, shop);
            }
        }

        private static void SpawnFreeBrassKeyInLocksmith(Transform roomRoot, ShopDef shop)
        {
            if (roomRoot == null) return;
            try
            {
                // Lay a canonical vanilla bronze Key pickup (KEY A..E) flat on Locksmith's wooden counter
                // right in front of Click Locksmith Collider (z=+0.855) so it is directly pickable.
                // Never auto-increment Keys and never show a toast message.
                Vector3 worldPos;
                var trophySpwn = GameBridge.FindDeep(roomRoot, "ROOM TROPHY SPWN");
                if (trophySpwn != null)
                {
                    worldPos = trophySpwn.position
                        + roomRoot.right * -0.09f
                        + roomRoot.forward * -0.025f
                        + Vector3.up * 0.022f;
                }
                else
                {
                    worldPos = roomRoot.TransformPoint(new Vector3(-0.18f, 1.228f, 0.38f));
                }

                // KEY A's mesh stands vertical along Y and flattest along Z, so +90 deg X lays it flat on the counter
                Quaternion worldRot = roomRoot.rotation * Quaternion.Euler(90f, 32f, 0f);

                Transform spawned = TrySpawnKeyFromPickupPool(worldPos, worldRot);
                if (spawned != null)
                    ExpansionCore.DebugInfo($"[YellowShopUpgrades] Apprentice Locksmith placed bronze Key pickup ('{spawned.name}') on Locksmith counter at {worldPos}.");
                else
                    ExpansionCore.Log.Warning("[YellowShopUpgrades] Apprentice Locksmith could not find canonical KEY A..E prefab in Pickup pool.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[YellowShopUpgrades] Apprentice Locksmith key spawn failed: {ex.Message}");
            }
        }

        private static Transform TrySpawnKeyFromPickupPool(Vector3 worldPos, Quaternion worldRot)
        {
            try
            {
                var pool = PoolManager.Pools["Pickup"];
                if (pool == null || pool._prefabPools == null) return null;
                var list = pool._prefabPools;
                string[] preferred = { "KEY A", "KEY B", "KEY C", "KEY D", "KEY E" };
                for (int p = 0; p < preferred.Length; p++)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        var pp = list[i];
                        if (pp == null || pp.prefab == null) continue;
                        if (string.Equals(pp.prefab.name, preferred[p], StringComparison.OrdinalIgnoreCase))
                            return pool.Spawn(pp.prefab, worldPos, worldRot);
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[YellowShopUpgrades] TrySpawnKeyFromPickupPool failed: {ex.Message}");
            }
            return null;
        }

        private static void LockOneFarDoorInRoom(Transform roomRoot)
        {
            if (roomRoot == null) return;
            var doors = roomRoot.Find("_GAMEPLAY/_DOORS");
            if (doors == null) return;

            var player = ExpansionSceneCache.GetPlayerTransform();
            Vector3 playerPos = player != null ? player.position : roomRoot.position;

            PlayMakerFSM farthestDoorFsm = null;
            float maxDistSq = -1f;

            var fsms = doors.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++)
            {
                var f = fsms[i];
                if (f == null || f.gameObject.name != "Door Code") continue;
                var locked = f.FsmVariables.FindFsmBool("LOCKED");
                if (locked == null) continue;
                float dSq = (f.transform.position - playerPos).sqrMagnitude;
                if (dSq > maxDistSq)
                {
                    maxDistSq = dSq;
                    farthestDoorFsm = f;
                }
            }

            if (farthestDoorFsm != null)
            {
                var locked = farthestDoorFsm.FsmVariables.FindFsmBool("LOCKED");
                if (locked != null) locked.Value = true;
                ExpansionAudioService.PlayOneShot2D("Lock_Door_Turn", 0.65f, 1.0f, MixerBus.Gameplay);
            }
        }

        private static void LockAllDoorsInRoom(Transform roomRoot)
        {
            if (roomRoot == null) return;
            var doors = roomRoot.Find("_GAMEPLAY/_DOORS");
            if (doors == null) return;

            var fsms = doors.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++)
            {
                var f = fsms[i];
                if (f == null || f.gameObject.name != "Door Code") continue;
                var locked = f.FsmVariables.FindFsmBool("LOCKED");
                if (locked != null) locked.Value = true;
            }
        }

        private static void DisableShopCounterColliders(Transform roomRoot)
        {
            if (roomRoot == null) return;
            var cols = roomRoot.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++)
            {
                var c = cols[i];
                if (c == null) continue;
                string n = c.gameObject.name ?? "";
                if (string.Equals(n, "Showroom Collider", StringComparison.OrdinalIgnoreCase) ||
                    (n.IndexOf("Click", StringComparison.OrdinalIgnoreCase) >= 0 &&
                     n.IndexOf("Showroom", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    c.enabled = false;
                }
            }
        }

        // ============================================================================================
        // 4. OPEN SHOP MENU EFFECTS: DISCOUNTS, HEIST, PURCHASE TRACKING
        // ============================================================================================

        private void OnNoShopMenuOpenEffects()
        {
            DisarmShopPriceIntercepts();
            if (_activePriceCache != null)
            {
                RestoreShopPriceOverrides(_activePriceCache);
                _activePriceCache = null;
            }
            if (_goldHudVar != null)
            {
                int curGold = _goldHudVar.Value;
                float now = Time.unscaledTime;
                if (_lastTrackedGold >= 0 && curGold < _lastTrackedGold &&
                    now <= _recentOpenShopGraceUntil && now > _suppressGoldTrackingUntil &&
                    !string.IsNullOrEmpty(_recentOpenShopKey))
                {
                    int spent = _lastTrackedGold - curGold;
                    _lastTrackedGold = curGold;
                    OnVanillaShopPurchaseDetected(_recentOpenShopKey, _recentOpenShopVariant, spent);
                }
                else
                {
                    _lastTrackedGold = curGold;
                }
            }
        }

        private void OnShopMenuOpenEffects(ShopMenuState state)
        {
            string key = state.Shop.Key;
            int variant = GetShopUpgradeVariant(key);
            float now = Time.unscaledTime;

            _recentOpenShopKey = key;
            _recentOpenShopVariant = variant;
            _recentOpenShopGraceUntil = now + 1.5f;

            // Showroom Heist (v3): if alarm already tripped today, close Showroom Menu cleanly via native Exit Sign
            if (key == "SHOWROOM" && variant == 3 && _showroomHeistLockedToday)
            {
                CloseShopMenuCleanly(state.MenuGo);
                return;
            }

            // While Showroom Heist is waiting for the stolen item grant to finish and exit cleanly, do not re-arm discounts
            if (key == "SHOWROOM" && variant == 3 && _showroomHeistPendingClose)
            {
                DisarmShopPriceIntercepts();
                return;
            }

            // Refresh Trophy & Gift Shop souvenir counts (throttled every 1.2s while Gift Shop menu is open)
            if (key == "GIFTSHOP" && now >= _nextTrophyCountRefresh)
            {
                _nextTrophyCountRefresh = now + 1.2f;
                _cachedTrophyCount = CountOwnedTrophies();
                _cachedGiftSouvenirCount = CountOwnedGiftShopSouvenirs(state.MenuGo);
            }

            // Track Gold decreases while Kitchen or Showroom menu is open (for Breakfast Kitchen, Herb Kitchen, Duty-Free Showroom)
            if (_goldHudVar != null)
            {
                int curGold = _goldHudVar.Value;
                if (_lastTrackedGold >= 0 && curGold < _lastTrackedGold && now > _suppressGoldTrackingUntil)
                {
                    int spent = _lastTrackedGold - curGold;
                    _lastTrackedGold = curGold;
                    OnVanillaShopPurchaseDetected(key, variant, spent);
                }
                else
                {
                    _lastTrackedGold = curGold;
                }
            }

            // Dynamic Price Discounts & Showroom Heist Intercept
            bool hasPriceRule =
                (key == "COMMISSARY" && variant == 1) || // Clearance: 1 slot 50% OFF
                (key == "SHOWROOM" && variant == 1) ||   // Patron's Showroom: 20% OFF
                (key == "SHOWROOM" && variant == 3 && !_showroomHeistLockedToday) || // Showroom Heist: FREE (1 item)
                (key == "ARMORY" && variant == 2) ||     // Quartermaster's Armory: -2g / Blackprint (max -8g)
                (key == "GIFTSHOP" && variant == 3);     // Patron's Gift Shop: -10% / Trophy (max 50%)

            if (!hasPriceRule)
            {
                DisarmShopPriceIntercepts();
                if (_activePriceCache != null)
                {
                    RestoreShopPriceOverrides(_activePriceCache);
                    _activePriceCache = null;
                }
                return;
            }

            var cache = GetOrBuildShopPriceCache(state.MenuGo, key);
            if (_activePriceCache != null && _activePriceCache != cache)
                RestoreShopPriceOverrides(_activePriceCache);
            _activePriceCache = cache;

            int paramVal = 0;
            if (key == "COMMISSARY" && variant == 1)
                paramVal = _clearanceCommissarySlot;
            else if (key == "ARMORY" && variant == 2)
                paramVal = Math.Min(8, CountDraftedBlackprints() * 2);
            else if (key == "GIFTSHOP" && variant == 3)
                paramVal = Math.Min(50, _cachedTrophyCount * 10);

            // Arm IntCompare intercept
            _armedShopKey = key;
            _armedShopVariant = variant;
            _armedParamValue = paramVal;
            _armedFsmOwnerPtrs = cache.FsmOwnerPtrs;
            _armedOwnerToSlot = cache.OwnerToSlotIndex;
            _priceInterceptArmed = cache.FsmOwnerPtrs.Count > 0 &&
                !(key == "ARMORY" && variant == 2 && paramVal <= 0) &&
                !(key == "GIFTSHOP" && variant == 3 && paramVal <= 0);

            ApplyShopPriceVisuals(cache, key, variant, paramVal);
        }

        private void OnVanillaShopPurchaseDetected(string shopKey, int variant, int spentGold)
        {
            if (spentGold <= 0) return;

            int liveDay = GameBridge.Day();
            if (liveDay > 0) _currentDayNum = liveDay;

            if (shopKey == "KITCHEN")
            {
                TriggerKitchenFoodPurchaseSynergies(variant);
            }
            else if (shopKey == "SHOWROOM" && variant == 2)
            {
                _showroomGoldSpentToday += spentGold;
                int rebate = Math.Min(20, (int)Math.Round(_showroomGoldSpentToday * 0.25));
                if (rebate > _saveData.PendingDutyFreeGold || _saveData.PendingDutyFreeDay != _currentDayNum)
                {
                    _saveData.PendingDutyFreeGold = rebate;
                    _saveData.PendingDutyFreeDay = _currentDayNum;
                    SaveUpgradedShopsForSlot();
                }
            }
        }

        private void TriggerKitchenFoodPurchaseSynergies(int kitchenVariant)
        {
            // Deduplicate if both native Kitchen Menu counter and Gold decrease fire for the same purchase
            float now = Time.unscaledTime;
            if (now - _lastKitchenSynergyTriggerTime < 0.25f) return;
            _lastKitchenSynergyTriggerTime = now;

            int liveDay = GameBridge.Day();
            if (liveDay > 0) _currentDayNum = liveDay;

            // Breakfast Kitchen (v1): purchasing any food starts tomorrow with +10 Steps
            if (kitchenVariant == 1)
            {
                if (_saveData.PendingBreakfastSteps < 10 || _saveData.PendingBreakfastDay != _currentDayNum)
                {
                    _saveData.PendingBreakfastSteps = 10;
                    _saveData.PendingBreakfastDay = _currentDayNum;
                    SaveUpgradedShopsForSlot();
                    ExpansionCore.DebugInfo($"[YellowShopUpgrades] Breakfast Kitchen food purchase recorded on Day {_currentDayNum} — queued +10 Steps for tomorrow.");
                }
            }
            // Herb Kitchen (v2): +1 extra Step per Green Room in the house today
            else if (kitchenVariant == 2)
            {
                int greenCount = CountDraftedGreenRooms();
                int bonus = greenCount;
                if (bonus > 0)
                    GameBridge.Give("Steps", bonus, sound: true);
            }
        }


        // ============================================================================================
        // 9. SHARED VANILLA HELPERS (PREFABS, STARS, LUCK, TROPHIES, PICKER LISTS, COUNTS)
        // ============================================================================================

        private static CatalogItemDef PickUnownedCatalogItem(CatalogItemDef[] catalog, System.Random rng)
        {
            if (catalog == null || catalog.Length == 0) return null;
            var available = new List<CatalogItemDef>(catalog.Length);
            for (int i = 0; i < catalog.Length; i++)
            {
                if (!HasInventoryItem(catalog[i].PickedUpPrefabName))
                    available.Add(catalog[i]);
            }
            var pool = available.Count > 0 ? available : new List<CatalogItemDef>(catalog);
            return pool[rng.Next(pool.Count)];
        }

        private static bool HasInventoryItem(string prefabName) =>
            BluePrinceFramework.Player.PlayerInventoryService.HasItem(prefabName);

        private static bool GrantCatalogItemToInventory(CatalogItemDef item)
        {
            if (item == null) return false;
            var pickedPrefab = FindVanillaPrefabByName(item.PickedUpPrefabName);
            var iconPrefab = FindVanillaPrefabByName(item.IconPrefabName);
            if (pickedPrefab == null)
            {
                ExpansionCore.Log.Warning($"[YellowShopUpgrades] Canonical prefab '{item.PickedUpPrefabName}' not found.");
                return false;
            }
            bool ok = AddVanillaItemPrefabsToInventory(pickedPrefab, iconPrefab);
            if (ok)
                ExpansionAudioService.PlayOneShot2D("cash_register_cha_ching", 0.65f, 1.0f, MixerBus.Gameplay);
            return ok;
        }

        private static GameObject FindVanillaPrefabByName(string exactName) =>
            BluePrinceFramework.Player.PlayerInventoryService.FindVanillaPrefabByName(exactName);

        private static void EnsureHudStarsActive()
        {
            var hud = GameBridge.FindSceneObject("HUD");
            if (hud == null) return;
            var stars = hud.transform.Find("Stars");
            if (stars != null && !stars.gameObject.activeSelf)
                stars.gameObject.SetActive(true);
        }

        private static void ApplySmallLuckBoost()
        {
            var sys = GameObject.Find("/__SYSTEM");
            var luckTf = sys != null ? sys.transform.Find("Luck Calculator") : null;
            if (luckTf == null) return;
            var fsms = luckTf.GetComponents<PlayMakerFSM>();
            for (int i = 0; i < fsms.Length; i++)
            {
                var v = fsms[i]?.FsmVariables?.FindFsmInt("LUCK");
                if (v != null)
                {
                    v.Value += 1;
                    ExpansionCore.DebugInfo($"[YellowShopUpgrades] Mt. Holly Snowglobe incremented Luck Calculator LUCK -> {v.Value}.");
                    return;
                }
            }
        }

        private static int GetActiveChessPower()
        {
            var fsm = ExpansionSceneCache.GetPersistentFsm();
            var v = fsm != null ? fsm.FsmVariables.FindFsmInt("Chess Power") : null;
            return v != null ? v.Value : 0;
        }

        private static int CountOwnedTrophies()
        {
            var fsm = ExpansionSceneCache.GetPersistentFsm();
            if (fsm == null) return 0;
            int count = 0;
            var bools = fsm.FsmVariables.BoolVariables;
            if (bools != null)
            {
                for (int i = 0; i < bools.Length; i++)
                {
                    var b = bools[i];
                    if (b != null && b.Value && b.Name != null &&
                        b.Name.StartsWith("Trophy ", StringComparison.OrdinalIgnoreCase))
                        count++;
                }
            }
            var tday = fsm.FsmVariables.FindFsmInt("TDay Trophies");
            if (tday != null && tday.Value > count)
                count = tday.Value;
            return count;
        }

        private static int CountOwnedGiftShopSouvenirs(GameObject giftshopMenuGo)
        {
            if (giftshopMenuGo == null) return 0;
            var ownedParent = giftshopMenuGo.transform.Find("OWNED tags");
            if (ownedParent == null) return 0;
            int owned = 0;
            for (int i = 0; i < ownedParent.childCount; i++)
            {
                var ch = ownedParent.GetChild(i);
                if (ch != null && ch.gameObject.activeSelf)
                    owned++;
            }
            return owned;
        }

        private static int CountDraftedGreenRooms()
        {
            var gm = GridManager.Instance;
            var inst = gm != null ? gm.InstantiatedRoomList : null;
            if (inst == null) return 0;
            int count = 0;
            for (int i = 0; i < inst.Count; i++)
            {
                var r = inst[i];
                if (r == null) continue;
                string rn = CleanRoomName(r.name);
                if (KnownGreenRoomNames.Contains(rn) ||
                    (rn.IndexOf("Kitchen", StringComparison.OrdinalIgnoreCase) >= 0 && GetShopUpgradeVariant("KITCHEN") == 2) ||
                    (rn.IndexOf("Gift", StringComparison.OrdinalIgnoreCase) >= 0 && GetShopUpgradeVariant("GIFTSHOP") == 2))
                {
                    count++;
                }
            }
            return count;
        }

        private static int CountDraftedBlackprints()
        {
            var gm = GridManager.Instance;
            var inst = gm != null ? gm.InstantiatedRoomList : null;
            if (inst == null) return 0;
            int count = 0;
            for (int i = 0; i < inst.Count; i++)
            {
                var r = inst[i];
                if (r == null) continue;
                string rn = CleanRoomName(r.name);
                if (KnownBlackprintNames.Contains(rn))
                    count++;
            }
            return count;
        }

        private static string CleanRoomName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            int idx = raw.IndexOf("(Clone)", StringComparison.OrdinalIgnoreCase);
            string s = idx >= 0 ? raw.Substring(0, idx) : raw;
            return s.Trim();
        }

        private static void AddEngineToPickerList(string listName, GameObject engineGo)
        {
            DraftPoolService.AddEngineToPickerList(listName, engineGo, allowDuplicate: false);
        }

        private static void RemoveEngineFromPickerList(string listName, GameObject engineGo)
        {
            DraftPoolService.RemoveEngineFromPickerList(listName, engineGo);
        }

        private static void AddEngineToDraftHelperCategory(string categoryProp, GameObject engineGo)
        {
            if (string.IsNullOrEmpty(categoryProp) || engineGo == null) return;
            var gm = GridManager.Instance;
            var helper = gm != null ? gm.GetComponent<RoomDraftHelper>() : null;
            if (helper == null) return;
            var list = GameBridge.CategoryList(helper, categoryProp);
            if (list == null) return;
            for (int i = 0; i < list.Count; i++)
                if (list[i] != null && list[i].Pointer == engineGo.Pointer) return;
            list.Add(engineGo);
        }

        private static void RemoveEngineFromDraftHelperCategory(string categoryProp, GameObject engineGo)
        {
            if (string.IsNullOrEmpty(categoryProp) || engineGo == null) return;
            var gm = GridManager.Instance;
            var helper = gm != null ? gm.GetComponent<RoomDraftHelper>() : null;
            if (helper == null) return;
            var list = GameBridge.CategoryList(helper, categoryProp);
            if (list == null) return;
            IntPtr targetPtr = engineGo.Pointer;
            for (int i = list.Count - 1; i >= 0; i--)
                if (list[i] != null && list[i].Pointer == targetPtr)
                    list.RemoveAt(i);
        }

        // ============================================================================================
        // 10. DEBUG / LIVE VERIFICATION HELPERS (DEBUG TOOLING)
        // ============================================================================================

#if DEBUG
        public static bool EnableYellowShopStockDebug()
        {
            if (_instance == null) return false;
            _instance._yellowActiveToday = true;
            _instance._purchasedToday = false;
            _instance._purchasedInMenuName = null;
            _instance.SyncAllMenuRowVisibility();
            return true;
        }

        public static bool ClickOpenShopMenuRowDebug()
        {
            if (_instance == null) return false;
            if (!_instance._menusResolved) _instance.ResolveShopMenus();
            for (int i = 0; i < _instance._menuStates.Count; i++)
            {
                var st = _instance._menuStates[i];
                if (st.MenuGo != null && st.MenuGo.activeInHierarchy)
                {
                    if (!st.Built) _instance.BuildMenuRows(st);
                    _instance.UpdateMenuVisualState(st);
                    _instance.TryPurchaseDiskFromShop(st.Shop);
                    return _instance._purchasedToday;
                }
            }
            return false;
        }

        public static bool ClickOpenShopSpecialRowDebug()
        {
            if (_instance == null) return false;
            if (!_instance._menusResolved) _instance.ResolveShopMenus();
            for (int i = 0; i < _instance._menuStates.Count; i++)
            {
                var st = _instance._menuStates[i];
                if (st.MenuGo != null && st.MenuGo.activeInHierarchy)
                {
                    if (!st.Built) _instance.BuildMenuRows(st);
                    _instance.UpdateMenuVisualState(st);
                    _instance.TryPurchaseSpecialMenuRow(st);
                    return true;
                }
            }
            return false;
        }

        public static bool SetShopUpgradeDebug(string shopKey, int variantNumber)
        {
            SyncUpgradedShopsForSlot();
            var shop = FindShopByKey(shopKey) ?? FindShopByRoomName(shopKey);
            if (shop == null || variantNumber < 1 || variantNumber > 3) return false;

            int previousVariant = GetShopUpgradeVariant(shop.Key);
            _upgradedShopVariants[shop.Key] = variantNumber;
            SaveUpgradedShopsForSlot();
            ApplyShopUpgradeToEngine(shop, variantNumber);
            _instance?.OnShopUpgradeConfirmedImmediate(shop, variantNumber, previousVariant);
            MoraJaiHouseManager.InvalidateRoomColorCache();
            return true;
        }
#endif

        public static int TotalUpgradableShops => AllShops.Length;

        public static bool AreAllShopsAtVariant(int variantNumber)
        {
            if (variantNumber == 0)
                return _upgradedShopVariants.Count == 0;
            if (variantNumber < 1 || variantNumber > 3) return false;
            for (int i = 0; i < AllShops.Length; i++)
            {
                if (!_upgradedShopVariants.TryGetValue(AllShops[i].Key, out int v) || v != variantNumber)
                    return false;
            }
            return true;
        }

#if DEBUG
        public static bool SetAllShopUpgradesDebug(int variantNumber)
        {
            if (variantNumber < 1 || variantNumber > 3) return false;
            SyncUpgradedShopsForSlot();
            for (int i = 0; i < AllShops.Length; i++)
            {
                var shop = AllShops[i];
                int previousVariant = GetShopUpgradeVariant(shop.Key);
                _upgradedShopVariants[shop.Key] = variantNumber;
                ApplyShopUpgradeToEngine(shop, variantNumber);
                _instance?.OnShopUpgradeConfirmedImmediate(shop, variantNumber, previousVariant);
            }
            SaveUpgradedShopsForSlot();
            MoraJaiHouseManager.InvalidateRoomColorCache();
            _instance?.RestoreAllShopPriceOverrides();
            _instance?.SyncAllMenuRowVisibility();
            ExpansionCore.DebugInfo($"[YellowShopUpgrades] [Debug] Upgraded all {AllShops.Length} shops to Variant {variantNumber}.");
            return true;
        }

        public static bool ClearShopUpgradesDebug()
        {
            SyncUpgradedShopsForSlot();
            _upgradedShopVariants.Clear();
            _lastReupgradedShopKey = null;
            RestoreAllShopEnginesToVanilla();
            SaveUpgradedShopsForSlot();
            DisarmShopPriceIntercepts();
            if (_instance != null)
            {
                _instance._lastEmergencyKeyTier = -1;
                _instance.SyncBotanicalGiftShopStandingWaiver(_instance._currentShop);
                if (_instance._forbiddenTomeRoot != null)
                {
                    _instance.SetForbiddenTomeHover(false);
                    Object.Destroy(_instance._forbiddenTomeRoot);
                    _instance._forbiddenTomeRoot = null;
                    _instance._forbiddenTomeCollider = null;
                    _instance._forbiddenTomeLight = null;
                }
                _instance.RestoreAllShopPriceOverrides();
                _instance.SyncAllMenuRowVisibility();
            }
            MoraJaiHouseManager.InvalidateRoomColorCache();
            ExpansionCore.DebugInfo("[YellowShopUpgrades] [Debug] Reset all shop upgrades to none (vanilla).");
            return true;
        }

        public static bool GrantShopUpgradeDiskDebug(bool showShowcase = false)
        {
            try
            {
                SyncUpgradedShopsForSlot();
                return GrantShopUpgradeDiskToInventory(showShowcase);
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[YellowShopUpgrades] GrantShopUpgradeDiskDebug failed: {ex}");
                return false;
            }
        }
#endif

        public static string GetPendingTomorrowSummary()
        {
            SyncUpgradedShopsForSlot();
            int day = GameBridge.Day();
            bool stepsActive = _instance != null && _instance._stepsHudGo != null && _instance._stepsHudGo.activeInHierarchy;
            string dayState = _instance != null && _instance._dayFsm != null ? _instance._dayFsm.ActiveStateName : "null";
            bool parcelSpawned = _instance != null && _instance._souvenirParcelRoot != null;
            bool parcelOpened = _instance != null && _instance._souvenirParcelOpenedToday;
            return $"Day={day} | DawnChecked={_instance?._dawnDeliveriesChecked} | StepsActive={stepsActive} | DayState={dayState} | PendingBreakfast={_saveData.PendingBreakfastSteps}@d{_saveData.PendingBreakfastDay} | PendingParcel@d{_saveData.PendingSouvenirParcelDay} | ParcelSpawned={parcelSpawned} | ParcelOpened={parcelOpened} | PendingDutyFree={_saveData.PendingDutyFreeGold}@d{_saveData.PendingDutyFreeDay}";
        }

#if DEBUG
        public static string SimulateTomorrowDeliveryDebug(bool queueBreakfast, bool queueParcel)
        {
            if (_instance == null) return "no-instance";
            SyncUpgradedShopsForSlot();
            int day = Math.Max(2, GameBridge.Day());
            _instance._currentDayNum = day;
            if (queueBreakfast)
            {
                _saveData.PendingBreakfastSteps = 10;
                _saveData.PendingBreakfastDay = day - 1;
            }
            if (queueParcel)
            {
                _saveData.PendingSouvenirParcelDay = day - 1;
                _instance.DestroyEntranceSouvenirParcel();
                _instance._souvenirParcelOpenedToday = false;
            }
            _instance._dawnDeliveriesChecked = false;
            _instance._nextDawnDeliveryRetry = 0f;
            _instance.TryDeliverPendingTomorrowRewards(Time.unscaledTime);
            return GetPendingTomorrowSummary();
        }

        public static bool OpenEntranceSouvenirParcelDebug(int forcedRoll = -1)
        {
            if (_instance == null || _instance._souvenirParcelRoot == null || _instance._souvenirParcelOpenedToday)
                return false;
            _instance.OpenEntranceSouvenirParcel(forcedRoll);
            return true;
        }
#endif

        public static string GetStatusSummary()
        {
            SyncUpgradedShopsForSlot();
            var parts = new List<string>();
            for (int i = 0; i < AllShops.Length; i++)
            {
                var s = AllShops[i];
                if (_upgradedShopVariants.TryGetValue(s.Key, out int v) && v >= 1 && v <= 3)
                    parts.Add($"{s.DisplayName}={s.Variants[v - 1].Title}(v{v})");
            }
            int keyUsed = ReadUpgradeDisksInt("Key Used", "key Used");
            int queuedShopDisks = CountSentinelInUpgradeDiskQueue();
            string upgraded = parts.Count > 0 ? string.Join(", ", parts) : "none";
            bool yellow = _instance != null && _instance._yellowActiveToday;
            bool bought = _instance != null && _instance._purchasedToday;
            return $"Yellow={yellow} | BoughtToday={bought} | Upgraded={parts.Count}/{AllShops.Length} [{upgraded}] | QueuedShopDisks={queuedShopDisks} | LastKeyUsed={keyUsed}";
        }
    }
}
