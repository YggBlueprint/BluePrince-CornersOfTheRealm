using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using BluePrinceExpansion.World;
using BluePrinceFramework.Interaction;
using BluePrinceFramework.UI;
using BluePrinceRooms;
using HarmonyLib;
using Il2Cpp;
using Il2CppBluePrince.Inputs;
using Il2CppHutongGames.PlayMaker;
using Il2CppTMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion
{
    /// <summary>
    /// Yellow Mora-Jai Bonus — Native Shop Upgrade Disks &amp; 21 Permanent Shop Upgrades (Priority 65).
    ///
    /// Covers 7 upgradable Manor Shops (Laundry Room intentionally excluded):
    ///   1. Commissary  — Clearance / Cornerstore / Black-Market
    ///   2. Kitchen     — Breakfast / Herb / Joya's
    ///   3. Locksmith   — Apprentice / Emergency / Tinker's
    ///   4. Bookshop    — Independent / Scholar's / Forbidden
    ///   5. Showroom    — Patron's / Duty-Free / Showroom Heist
    ///   6. The Armory  — Squire's / Quartermaster's / Garrison
    ///   7. Gift Shop   — Souvenir / Botanical / Patron's
    ///
    /// Split across two partial files:
    /// - YellowShopUpgrades.cs       : definitions, Shop Menu row injection (Disk + special upgrade items),
    ///                                 The Armory physical counter disk, native Upgrade Terminal hook,
    ///                                 Room Engine patching, and per-slot persistence.
    /// - YellowShopUpgradeEffects.cs : all 21 permanent gameplay effects, unified IntCompare discount/heist
    ///                                 hooks, Tomorrow deliveries, dynamic rarity/draft rules, and debug helpers.
    /// </summary>
    public sealed partial class YellowShopUpgrades : IExpansionModule
    {
        public string Name => "Yellow Mora-Jai Shop Upgrades";
        public int Priority => 65;

        private const int UpgradeDiskCostGold = 15;
        private const int ShopDiskSentinelKey = 99;
        private const string SideFileName = "yellow_shop_upgrades.json";
        private const string SaveSectionKey = "yellow_shops";
        private const string DiskObjectName = "CotR_YellowShop_UpgradeDisk";
        private const string MenuRowObjectName = "CotR_YellowShop_MenuRow";
        private const string SpecialRowObjectName = "CotR_YellowShop_SpecialRow";
        private const string ProviderId = "YellowShopUpgrades";

        private static readonly string[] OrientationSlots = { "NORTH", "EAST", "SOUTH", "WEST" };
        private static readonly Color HoverHighlightColor = new Color(1.0f, 0.90f, 0.46f, 1.0f);
        private static readonly Color SoldOutTextColor = new Color(0.55f, 0.55f, 0.55f, 0.65f);
        private static readonly Color ForbiddenRowColor = new Color(0.95f, 0.46f, 0.46f, 1.0f);

        // Authentic Blue Prince dual-color half-border tints (Armory-style split: Top+Right secondary, Left+Bottom Shop yellow)
        private static readonly Color DualBorderGreen  = new Color(72f / 255f, 166f / 255f, 78f / 255f, 1f);
        private static readonly Color DualBorderOrange = new Color(214f / 255f, 128f / 255f, 54f / 255f, 1f);
        private static readonly Color DualBorderRed    = new Color(204f / 255f, 58f / 255f, 58f / 255f, 1f);
        private static readonly Color DualBorderBlue   = new Color(36f / 255f, 146f / 255f, 224f / 255f, 1f);

        private sealed class ShopVariantDef
        {
            public int Variant;
            public string Title;
            public string HeadlineRich;
            public string Description;
            public int GemCostOverride = -1;     // -1 = keep vanilla gem cost
            public string RarityOverride;        // null = keep vanilla rarity
            public string ExtraTypeTagRich;      // e.g. "<color=#D4884A>Hallway</color>"
            public string ExtraPickerList;       // e.g. "HALLWAYS LIST", "RED ROOMS LIST", "GREEN ROOMS LIST", "GEAR ROOMS", "BLUEPRINTS"
            public string ExtraCategoryProp;     // e.g. "Hallway", "Red", "Green", "Gear", "Blue"
            public Color? DualBorderColor;       // non-null => recolor Top+Right outer border half (like The Armory)
        }

        private sealed class ShopDef
        {
            public string Key;
            public string EngineName;
            public string DisplayName;
            public string MatchToken;
            public string MenuObjectName; // null or non-list for Armory physical counter disk
            public bool UsesPhysicalCounterDiskOnly;
            public string ResourcePrefix;
            public Vector3 FallbackLocalPos;
            public ShopVariantDef[] Variants;
        }

        private sealed class CustomMenuRow
        {
            public GameObject RowRoot;
            public Transform BoardTf;
            public Vector3 BoardBasePos;
            public Transform CoinTf;
            public Vector3 CoinBasePos;
            public RectTransform NameRt;
            public Vector2 NameBaseAnchored;
            public RectTransform PriceRt;
            public Vector2 PriceBaseAnchored;
            public Transform SoldOutTf;
            public Vector3 SoldOutBasePos;
            public Transform ColliderTf;
            public Vector3 ColliderBasePos;
            public BoxCollider Collider;
            public ControllerSelectable Selectable;
            public TMP_Text NameTmp;
            public TMP_Text PriceTmp;
            public Color BaseNameColor = Color.white;
            public Color BasePriceColor = Color.white;
            public float BaseNameFontSize;
            public string LastFittedLabel;
            public bool SoldOut;
            public GameObject SoldOutTag;
            public Vector3 BaseRowLocalPos;
            public int LastStackShift = int.MinValue;
            public bool Hovering;
        }

        private sealed class ShopMenuState
        {
            public ShopDef Shop;
            public GameObject MenuGo;
            public CustomMenuRow DiskRow;
            public CustomMenuRow SpecialRow;
            public GameObject ShowroomItem5Ref;
            public GameObject GiftshopItem7Ref;
            public Transform BookshopNoticeTf;
            public Vector3 BookshopNoticeBasePos;
            public readonly List<(Transform Tf, Vector3 BasePos)> KitchenBottomGroup = new List<(Transform, Vector3)>(8);
            public ControllerSelector NativeSelector;
            public bool NativeSelectorSearched;
            public bool Built;
        }

        private sealed class ShopUpgradeSaveData
        {
            public List<string> UpgradedShops { get; set; } = new List<string>();
            public Dictionary<string, int> ShopVariants { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            // Persisted Tomorrow effects (delivered on next dawn when currentDay > SavedDay)
            public int PendingBreakfastSteps { get; set; }
            public int PendingBreakfastDay { get; set; }

            public int PendingDutyFreeGold { get; set; }
            public int PendingDutyFreeDay { get; set; }

            public int PendingSouvenirParcelDay { get; set; }

            public bool EndedInGarrisonArmory { get; set; }
            public int EndedInGarrisonArmoryDay { get; set; }
        }

        private static readonly ShopDef[] AllShops =
        {
            new ShopDef
            {
                Key = "COMMISSARY",
                EngineName = "COMMISSARY",
                DisplayName = "Commissary",
                MatchToken = "Commissary",
                MenuObjectName = "Commissary Menu",
                ResourcePrefix = "commissary",
                FallbackLocalPos = new Vector3(0.42f, 1.18f, -1.72f),
                Variants = new[]
                {
                    new ShopVariantDef
                    {
                        Variant = 1,
                        Title = "Clearance Commissary",
                        HeadlineRich = "<color=#D2BE60>Clearance Commissary</color>",
                        Description = "Daily house markdowns on manor supplies. One random Commissary item each day is 50% OFF."
                    },
                    new ShopVariantDef
                    {
                        Variant = 2,
                        Title = "Cornerstore Commissary",
                        HeadlineRich = "<color=#D4884A>Cornerstore Commissary</color>",
                        Description = "A bustling corner thoroughfare stocked with house provisions. Costs no gems to draft.",
                        GemCostOverride = 0,
                        ExtraTypeTagRich = "<color=#D4884A>Hallway</color>",
                        ExtraPickerList = "HALLWAYS LIST",
                        ExtraCategoryProp = "Hallway",
                        DualBorderColor = DualBorderOrange
                    },
                    new ShopVariantDef
                    {
                        Variant = 3,
                        Title = "Black-Market Commissary",
                        HeadlineRich = "<color=#D64545>Black-Market Commissary</color>",
                        Description = "Backroom stock for those who can pay the toll. Costs no gems, adds a 5th rare tool slot, and charges 3 Gold on entry (or locks the far door).",
                        GemCostOverride = 0,
                        ExtraTypeTagRich = "<color=#D64545>Red Room</color>",
                        ExtraPickerList = "RED ROOMS LIST",
                        ExtraCategoryProp = "Red",
                        DualBorderColor = DualBorderRed
                    }
                }
            },
            new ShopDef
            {
                Key = "KITCHEN",
                EngineName = "KITCHEN",
                DisplayName = "Kitchen",
                MatchToken = "Kitchen",
                MenuObjectName = "Kitchen Menu",
                ResourcePrefix = "kitchen",
                FallbackLocalPos = new Vector3(0.28f, 1.06f, 1.04f),
                Variants = new[]
                {
                    new ShopVariantDef
                    {
                        Variant = 1,
                        Title = "Breakfast Kitchen",
                        HeadlineRich = "<color=#D2BE60>Breakfast Kitchen</color>",
                        Description = "Early-morning hearth service. Costs no gems; purchasing any food item here starts tomorrow with +10 Steps.",
                        GemCostOverride = 0
                    },
                    new ShopVariantDef
                    {
                        Variant = 2,
                        Title = "Herb Kitchen",
                        HeadlineRich = "<color=#52B74F>Herb Kitchen</color>",
                        Description = "Fresh conservatory herbs hanging above the stove. Buying food here restores +1 extra Step per Green Room in the house.",
                        ExtraTypeTagRich = "<color=#52B74F>Green Room</color>",
                        ExtraPickerList = "GREEN ROOMS LIST",
                        ExtraCategoryProp = "Green",
                        DualBorderColor = DualBorderGreen
                    },
                    new ShopVariantDef
                    {
                        Variant = 3,
                        Title = "Joya's Kitchen",
                        HeadlineRich = "<color=#E8B86A>Joya's Kitchen</color>",
                        Description = "Honoring the chef of the cloisters. Stocks a rotating Special Feast directly on the Kitchen Menu."
                    }
                }
            },
            new ShopDef
            {
                Key = "LOCKSMITH",
                EngineName = "LOCKSMITH",
                DisplayName = "Locksmith",
                MatchToken = "Locksmith",
                MenuObjectName = "Locksmith Menu",
                ResourcePrefix = "locksmith",
                FallbackLocalPos = new Vector3(0.42f, 1.21f, -0.41f),
                Variants = new[]
                {
                    new ShopVariantDef
                    {
                        Variant = 1,
                        Title = "Apprentice Locksmith",
                        HeadlineRich = "<color=#7CCEFF>Apprentice Locksmith</color>",
                        Description = "Freshly filed practice cuts left beside the vise. Spawns a free Brass Key pickup inside the Locksmith every time it is drafted."
                    },
                    new ShopVariantDef
                    {
                        Variant = 2,
                        Title = "Emergency Keysmith",
                        HeadlineRich = "<color=#D2BE60>Emergency Keysmith</color>",
                        Description = "Always close at hand when your keyring runs bare. Common at low keys, and rarer when holding many."
                    },
                    new ShopVariantDef
                    {
                        Variant = 3,
                        Title = "Tinker's Locksmith",
                        HeadlineRich = "<color=#B8E0F8>Tinker's Locksmith</color>",
                        Description = "Gears, springs, and salvaged inventions behind the counter. Stocks a random Workshop contraption for 20 Gold.",
                        ExtraTypeTagRich = "Mechanical",
                        ExtraPickerList = "GEAR ROOMS",
                        ExtraCategoryProp = "Gear"
                    }
                }
            },
            new ShopDef
            {
                Key = "BOOKSHOP",
                EngineName = "BOOKSHOP",
                DisplayName = "Bookshop",
                MatchToken = "Bookshop",
                MenuObjectName = "Bookshop Menu",
                ResourcePrefix = "bookshop",
                FallbackLocalPos = new Vector3(-0.72f, 1.13f, -1.10f),
                Variants = new[]
                {
                    new ShopVariantDef
                    {
                        Variant = 1,
                        Title = "Independent Bookshop",
                        HeadlineRich = "<color=#D2BE60>Independent Bookshop</color>",
                        Description = "No longer bound to the Library wing. Bookshop can now be drafted from any doorway in the manor."
                    },
                    new ShopVariantDef
                    {
                        Variant = 2,
                        Title = "Scholar's Bookshop",
                        HeadlineRich = "<color=#0093EC>Scholar's Bookshop</color>",
                        Description = "An archive of charts and architectural monographs. Stocks a repeatable Celestial Almanac (10 Gold) granting +1 Star.",
                        ExtraTypeTagRich = "<color=#0093EC>Blueprint</color>",
                        ExtraPickerList = "BLUEPRINTS",
                        ExtraCategoryProp = "Blue",
                        DualBorderColor = DualBorderBlue
                    },
                    new ShopVariantDef
                    {
                        Variant = 3,
                        Title = "Forbidden Bookshop",
                        HeadlineRich = "<color=#D64545>Forbidden Bookshop</color>",
                        Description = "A crimson-lit restricted section. A black leather Forbidden Tome rests on the display table: reading it costs 10 Steps, guaranteeing a Rare floorplan at no gem cost on your next draft.",
                        ExtraTypeTagRich = "<color=#D64545>Red Room</color>",
                        ExtraPickerList = "RED ROOMS LIST",
                        ExtraCategoryProp = "Red",
                        DualBorderColor = DualBorderRed
                    }
                }
            },
            new ShopDef
            {
                Key = "SHOWROOM",
                EngineName = "SHOWROOM",
                DisplayName = "Showroom",
                MatchToken = "Showroom",
                MenuObjectName = "Showroom Menu",
                ResourcePrefix = "showroom",
                FallbackLocalPos = new Vector3(0.24f, 1.49f, 0.01f),
                Variants = new[]
                {
                    new ShopVariantDef
                    {
                        Variant = 1,
                        Title = "Patron's Showroom",
                        HeadlineRich = "<color=#D2BE60>Patron's Showroom</color>",
                        Description = "Preferred estate patronage. Lowers Gem Cost from 2 to 1 and discounts all Showroom prices by 20%.",
                        GemCostOverride = 1
                    },
                    new ShopVariantDef
                    {
                        Variant = 2,
                        Title = "Duty-Free Showroom",
                        HeadlineRich = "<color=#D4884A>Duty-Free Showroom</color>",
                        Description = "An open luxury concourse with doors always unlocked. Refunds 25% of Gold spent here tomorrow (up to +20 Gold).",
                        ExtraTypeTagRich = "<color=#D4884A>Hallway</color>",
                        ExtraPickerList = "HALLWAYS LIST",
                        ExtraCategoryProp = "Hallway",
                        DualBorderColor = DualBorderOrange
                    },
                    new ShopVariantDef
                    {
                        Variant = 3,
                        Title = "Showroom Heist",
                        HeadlineRich = "<color=#D64545>Showroom Heist</color>",
                        Description = "Smash-and-grab elegance. Lets you steal 1 Showroom item for free—tripping the alarm and immediately locking the shop and both doors.",
                        ExtraTypeTagRich = "<color=#D64545>Red Room</color>",
                        ExtraPickerList = "RED ROOMS LIST",
                        ExtraCategoryProp = "Red",
                        DualBorderColor = DualBorderRed
                    }
                }
            },
            new ShopDef
            {
                Key = "ARMORY",
                EngineName = "THE ARMORY",
                DisplayName = "The Armory",
                MatchToken = "Armory",
                MenuObjectName = "Armory Menu",
                UsesPhysicalCounterDiskOnly = true,
                ResourcePrefix = "armory",
                FallbackLocalPos = new Vector3(0.0f, 1.02f, 0.35f),
                Variants = new[]
                {
                    new ShopVariantDef
                    {
                        Variant = 1,
                        Title = "Squire's Armory",
                        HeadlineRich = "<color=#D8D4C8>Squire's Armory</color>",
                        Description = "An arsenal kept ready for any banner. Remains in your drafting pool even without the Knight Chess Power."
                    },
                    new ShopVariantDef
                    {
                        Variant = 2,
                        Title = "Quartermaster's Armory",
                        HeadlineRich = "<color=#D2BE60>Quartermaster's Armory</color>",
                        Description = "Orindian requisitions honored across the manor. Every Blackprint drafted today reduces Armory prices by 2 Gold (up to -8 Gold, min 1 Gold)."
                    },
                    new ShopVariantDef
                    {
                        Variant = 3,
                        Title = "Garrison Armory",
                        HeadlineRich = "<color=#E8B86A>Garrison Armory</color>",
                        Description = "Bunks beside the weapon racks. If you end the day inside The Armory, start tomorrow carrying 1 random item from The Armory's stock."
                    }
                }
            },
            new ShopDef
            {
                Key = "GIFTSHOP",
                EngineName = "GIFT SHOP",
                DisplayName = "Gift Shop",
                MatchToken = "Gift",
                MenuObjectName = "Giftshop Menu",
                ResourcePrefix = "giftshop",
                FallbackLocalPos = new Vector3(0.35f, 1.12f, -1.20f),
                Variants = new[]
                {
                    new ShopVariantDef
                    {
                        Variant = 1,
                        Title = "Souvenir Gift Shop",
                        HeadlineRich = "<color=#D2BE60>Souvenir Gift Shop</color>",
                        Description = "A keepsake for the morning ahead. Offers a free Gift-Wrapped Parcel each day—delivered to the Entrance Hall tomorrow (contains 1 Gem or 2 Keys)."
                    },
                    new ShopVariantDef
                    {
                        Variant = 2,
                        Title = "Botanical Gift Shop",
                        HeadlineRich = "<color=#52B74F>Botanical Gift Shop</color>",
                        Description = "A conservatory pavilion of pressed blooms. Adjacent Green Rooms cost no gems.",
                        RarityOverride = "Unusual",
                        ExtraTypeTagRich = "<color=#52B74F>Green Room</color>",
                        ExtraPickerList = "GREEN ROOMS LIST",
                        ExtraCategoryProp = "Green",
                        DualBorderColor = DualBorderGreen
                    },
                    new ShopVariantDef
                    {
                        Variant = 3,
                        Title = "Patron's Gift Shop",
                        HeadlineRich = "<color=#7CCEFF>Patron's Gift Shop</color>",
                        Description = "Honoring Mount Holly's collectors. Discounts Gift Shop prices by 10% per Trophy (max 50%), and once 3+ souvenirs are owned, stocks a Mt. Holly Snowglobe (15 Gold) granting +Luck."
                    }
                }
            }
        };

        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        private sealed class OriginalEngineSnapshot
        {
            public Texture[] Cards = new Texture[4];
            public Texture[] TextlessCards = new Texture[4];
            public string Headline;
            public string Description;
            public string Type;
            public string Rarity;
            public int GemCost;
            public int RarityOverride;
        }

        private static readonly Dictionary<string, int> _upgradedShopVariants = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Texture2D> _overlayCache = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Texture[]> _originalTextlessCache = new Dictionary<string, Texture[]>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, OriginalEngineSnapshot> _originalEngineCache = new Dictionary<string, OriginalEngineSnapshot>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Texture2D[]> _compositedCardCache = new Dictionary<string, Texture2D[]>(StringComparer.OrdinalIgnoreCase);

        private static ShopUpgradeSaveData _saveData = new ShopUpgradeSaveData();
        private static int _loadedSlot = -1;
        private static IntPtr _appliedEnginesGridPtr = IntPtr.Zero;
        private static GameObject _cachedUpgradeDiskPrefab;
        private static GameObject _cachedUpgradeDiskIconPrefab;
        private static string _lastReupgradedShopKey;
        private static YellowShopUpgrades _instance;

        public static int GetShopUpgradeVariant(string shopKeyOrName)
        {
            if (string.IsNullOrWhiteSpace(shopKeyOrName)) return 0;
            var def = FindShopByRoomName(shopKeyOrName);
            string key = def != null ? def.Key : shopKeyOrName.Trim();
            return _upgradedShopVariants.TryGetValue(key, out int v) && v >= 1 && v <= 3 ? v : 0;
        }

        public static IReadOnlyCollection<string> UpgradedShops => _upgradedShopVariants.Keys;

        private readonly HashSet<string> _enteredShopCoordsToday = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<GameObject> _spawnedCounterProps = new List<GameObject>();
        private readonly List<ShopMenuState> _menuStates = new List<ShopMenuState>(7);

        private bool _yellowActiveToday;
        private bool _purchasedToday;
        private string _purchasedInMenuName;
        private ShopDef _currentShop;
        private Camera _uiOverlayCam;
        private Transform _uiOverlayRoot;
        private bool _menusResolved;
        private float _nextMenuResolveTime;
        private float _ignoreClicksUntil;

        private const string ArmoryDiskHoverKey = "YellowShop.ArmoryDisk";
        private GameObject _armoryDiskRoot;
        private BoxCollider _armoryDiskCollider;
        private bool _armoryDiskHovered;
        private Camera _cachedMainCam;

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
            ExpansionRegistry.MoraJaiHouseTriggered += OnMoraJaiHouseTriggered;
            ExpansionRegistry.DraftedRoomChanged += OnDraftedRoomChanged;
            UpgradeTerminalApi.RegisterOfferProvider(ProviderId, priority: 100, TryBuildShopUpgradeOffer);
            InitializeShopUpgradeEffects(harmony);
#if DEBUG
            RegisterShopUpgradeDebugInspector();
#endif
        }

        public void OnNewDay(int dayNumber)
        {
            _yellowActiveToday = false;
            _purchasedToday = false;
            _purchasedInMenuName = null;
            _currentShop = null;
            _uiOverlayCam = null;
            _uiOverlayRoot = null;
            _cachedMainCam = null;
            _menusResolved = false;
            _nextMenuResolveTime = Time.unscaledTime + 0.19f;
            _ignoreClicksUntil = 0f;
            _armoryDiskRoot = null;
            _armoryDiskCollider = null;
            _armoryDiskHovered = false;

            _enteredShopCoordsToday.Clear();
            _originalTextlessCache.Clear();
            _originalEngineCache.Clear();
            _appliedEnginesGridPtr = IntPtr.Zero;

            DestroyCounterProps();
            DestroyMenuRows();

            SyncUpgradedShopsForSlot();
            ApplyAllPersistedShopUpgradesToEngines();
            ResetDailyUpgradeEffects(dayNumber);
        }

        private void OnMoraJaiHouseTriggered(MoraJaiColor color)
        {
            if (color != MoraJaiColor.Yellow) return;
            _yellowActiveToday = true;
            ExpansionCore.DebugInfo("[YellowShopUpgrades] Yellow Mora-Jai active — 'SHOP UPGRADE DISK' (15 Gold, 1/day) stocked in all 7 Shops.");

            if (_currentShop != null && !_purchasedToday)
            {
                var gm = GridManager.Instance;
                if (gm != null && gm.LastRoom != null)
                    SpawnCounterDiskForShop(gm.LastRoom.transform, _currentShop);
            }

            SyncAllMenuRowVisibility();
        }

        private void OnDraftedRoomChanged(string roomName)
        {
            try
            {
                SyncUpgradedShopsForSlot();
                ApplyAllPersistedShopUpgradesToEngines();

                _currentShop = FindShopByRoomName(roomName);

                // Always notify Garrison Armory tracker whenever current room changes (entering or leaving Armory!)
                OnRoomChangedForEffects(roomName, _currentShop);

                if (_currentShop == null)
                    return;

                var gm = GridManager.Instance;
                var roomGo = gm != null && gm.LastRoom != null ? gm.LastRoom.gameObject : null;

                if (roomGo != null)
                    OnShopRoomEnteredEffects(_currentShop, roomGo);

                // Display a 3D Shop Upgrade Disk on the shop counter (interactive in The Armory, decorative in list-menu shops)
                if (_yellowActiveToday && !_purchasedToday && roomGo != null)
                    SpawnCounterDiskForShop(roomGo.transform, _currentShop);
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[YellowShopUpgrades] OnDraftedRoomChanged error: {ex.Message}");
            }
        }

        public void OnUpdate()
        {
            try
            {
                if (GridManager.Instance == null)
                {
                    DisarmShopPriceIntercepts();
                    _loadedSlot = -1;
                    _appliedEnginesGridPtr = IntPtr.Zero;
                    return;
                }

                // Always tick pending Tomorrow deliveries, Emergency Keysmith rarity, Draft UI hooks, and active Shop effects
                TickShopUpgradeEffects();

                bool needMenus = _yellowActiveToday || _upgradedShopVariants.Count > 0;
                if (!needMenus) return;

                if (!_menusResolved)
                {
                    if (Time.unscaledTime < _nextMenuResolveTime) return;
                    ResolveShopMenus();
                    if (!_menusResolved)
                    {
                        _nextMenuResolveTime = Time.unscaledTime + 1.5f;
                        return;
                    }
                }

                // Tick physical clickable disk inside The Armory when standing there
                TickArmoryCounterDiskInteraction();

                // Track showcase active state so dismissing the showcase doesn't click-through onto a shop row
                if (NativeItemFoundShowcase.IsActive)
                {
                    _ignoreClicksUntil = Time.unscaledTime + 0.18f;
                    ClearAllMenuHoverStates();
                    DisarmShopPriceIntercepts();
                    return;
                }

                if (NativeBlueprintUi.HasActiveModal || NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen())
                {
                    ClearAllMenuHoverStates();
                    DisarmShopPriceIntercepts();
                    return;
                }

                // Check if any of the 7 Shop Menus is currently open
                ShopMenuState openState = null;
                for (int i = 0; i < _menuStates.Count; i++)
                {
                    var st = _menuStates[i];
                    if (st.MenuGo != null && st.MenuGo.activeInHierarchy)
                    {
                        openState = st;
                        break;
                    }
                }

                if (openState == null)
                {
                    ClearAllMenuHoverStates();
                    OnNoShopMenuOpenEffects();
                    return;
                }

                // Apply dynamic price discounts, Showroom Heist guard, and Gold purchase tracking for the open menu
                OnShopMenuOpenEffects(openState);

                // Armory Menu uses individual item popups rather than a list menu (its Upgrade Disk is physical in-room)
                if (openState.Shop.UsesPhysicalCounterDiskOnly)
                {
                    ClearAllMenuHoverStates();
                    return;
                }

                // Lazily inject native custom rows (Upgrade Disk + Special Upgrade Item) on first open
                if (!openState.Built)
                    BuildMenuRows(openState);

                UpdateMenuVisualState(openState);
                TickOpenMenuCustomRowRaycast(openState);
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[YellowShopUpgrades] OnUpdate error: {ex.Message}");
            }
        }


        // ============================================================================================
        // 1. NATIVE SHOP MENU ITEM INJECTION (UPGRADE DISK + SPECIAL UPGRADE ITEMS)
        // ============================================================================================

        private void ResolveShopMenus()
        {
            var uiGo = GameObject.Find("/UI OVERLAY CAM");
            if (uiGo == null) return;

            _uiOverlayRoot = uiGo.transform;
            _uiOverlayCam = uiGo.GetComponent<Camera>();
            _menuStates.Clear();

            for (int i = 0; i < AllShops.Length; i++)
            {
                var shop = AllShops[i];
                if (string.IsNullOrEmpty(shop.MenuObjectName)) continue;
                var menuTf = _uiOverlayRoot.Find(shop.MenuObjectName);
                if (menuTf == null) continue;

                _menuStates.Add(new ShopMenuState
                {
                    Shop = shop,
                    MenuGo = menuTf.gameObject
                });
            }

            _menusResolved = _menuStates.Count > 0;
            ResolveKitchenMenuPurchaseVars();
        }

        private void BuildMenuRows(ShopMenuState state)
        {
            state.Built = true;
            if (state.MenuGo == null || _uiOverlayRoot == null) return;

            try
            {
                var menuTf = state.MenuGo.transform;
                var oldDisk = menuTf.Find(MenuRowObjectName);
                if (oldDisk != null) Object.Destroy(oldDisk.gameObject);
                var oldSpec = menuTf.Find(SpecialRowObjectName);
                if (oldSpec != null) Object.Destroy(oldSpec.gameObject);

                string key = state.Shop.Key;
                if (key == "SHOWROOM")
                {
                    var item5 = menuTf.Find("Prices and Item Names/Item 5 Name");
                    state.ShowroomItem5Ref = item5 != null ? item5.gameObject : null;
                }
                else if (key == "GIFTSHOP")
                {
                    var board7 = menuTf.Find("Static UI/Board 7");
                    state.GiftshopItem7Ref = board7 != null ? board7.gameObject : null;
                }
                else if (key == "BOOKSHOP")
                {
                    var notice = menuTf.Find("LIBRARY NOTICE");
                    if (notice != null)
                    {
                        state.BookshopNoticeTf = notice;
                        state.BookshopNoticeBasePos = notice.localPosition;
                    }
                }
                else if (key == "KITCHEN")
                {
                    state.KitchenBottomGroup.Clear();
                    var km = menuTf.Find("Static UI/kitchenmenu");
                    if (km != null)
                    {
                        string[] bottomNames = { "Line Divider", "TODAY'S", "Main Course", "Main Course Name", "Fine Print", "Flourish", "Forx Icon" };
                        for (int i = 0; i < bottomNames.Length; i++)
                        {
                            var child = km.Find(bottomNames[i]);
                            if (child != null)
                                state.KitchenBottomGroup.Add((child, child.localPosition));
                        }
                    }
                }

                if (key == "KITCHEN")
                {
                    state.DiskRow = BuildSingleKitchenParchmentRow(menuTf, MenuRowObjectName, "UPGRADE DISK", UpgradeDiskCostGold.ToString(), slotIndex: 0);
                    state.SpecialRow = BuildSingleKitchenParchmentRow(menuTf, SpecialRowObjectName, "CLOISTER FEAST", "12", slotIndex: 1);
                }
                else
                {
                    state.DiskRow = BuildSingleChalkboardRow(state.Shop, menuTf, MenuRowObjectName, "SHOP UPGRADE DISK", UpgradeDiskCostGold.ToString());
                    if (ShopHasSpecialMenuRowCapability(key))
                        state.SpecialRow = BuildSingleChalkboardRow(state.Shop, menuTf, SpecialRowObjectName, "SPECIAL ITEM", "10");
                }

                UpdateMenuVisualState(state);
                ExpansionCore.DebugInfo($"[YellowShopUpgrades] Built custom menu rows for '{state.Shop.MenuObjectName}'.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[YellowShopUpgrades] BuildMenuRows('{state.Shop.MenuObjectName}') failed: {ex.Message}");
            }
        }

        private static bool ShopHasSpecialMenuRowCapability(string shopKey)
        {
            return shopKey == "COMMISSARY" || shopKey == "KITCHEN" || shopKey == "LOCKSMITH" ||
                   shopKey == "BOOKSHOP" || shopKey == "GIFTSHOP";
        }

        private CustomMenuRow BuildSingleChalkboardRow(ShopDef shop, Transform menuTf, string rowObjName, string defaultLabel, string defaultPrice)
        {
            var row = new CustomMenuRow();
            string key = shop.Key;
            bool isBookshop = key == "BOOKSHOP";
            bool isGiftshop = key == "GIFTSHOP";

            var rowRoot = new GameObject(rowObjName);
            rowRoot.transform.SetParent(menuTf, false);
            rowRoot.transform.localRotation = Quaternion.identity;
            rowRoot.transform.localScale = Vector3.one;

            Transform commissaryTf = _uiOverlayRoot.Find("Commissary Menu");
            Transform giftshopTf = _uiOverlayRoot.Find("Giftshop Menu");

            Vector3 rowOffset = isBookshop ? new Vector3(0f, 0.56f, 0f) : Vector3.zero;
            rowRoot.transform.localPosition = rowOffset;
            row.BaseRowLocalPos = rowOffset;

            // 1. Wooden Plank Backdrop — always clone Board 1 (4) which is guaranteed active & visible on every menu
            Transform boardSrc = giftshopTf != null ? giftshopTf.Find("Static UI/Board 1 (4)") : null;
            if (boardSrc != null)
            {
                var boardClone = Object.Instantiate(boardSrc.gameObject, rowRoot.transform, false);
                boardClone.name = "Board_" + rowObjName;
                boardClone.SetActive(true);
                Vector3 bPos = isGiftshop
                    ? new Vector3(-2.88f, -4.90f, 5.72f)
                    : (isBookshop ? new Vector3(-2.88f, -3.72f, 5.72f) : new Vector3(-2.79f, -1.58f, 5.72f));
                boardClone.transform.localPosition = bPos;
                boardClone.transform.localRotation = boardSrc.localRotation;
                boardClone.transform.localScale = boardSrc.localScale;
                row.BoardTf = boardClone.transform;
                row.BoardBasePos = bPos;
            }

            // 2. Native Gold Coin Icon
            Transform coinSrc = FindLowestCoin(menuTf) ?? FindLowestCoin(commissaryTf);
            if (coinSrc != null)
            {
                var coinClone = Object.Instantiate(coinSrc.gameObject, rowRoot.transform, false);
                coinClone.name = "Coin_" + rowObjName;
                coinClone.SetActive(true);
                Vector3 cPos = isGiftshop
                    ? new Vector3(-4.41f, -4.74f, 5.39f)
                    : (isBookshop ? new Vector3(-4.53f, -3.56f, 5.42f) : new Vector3(-4.46f, -1.66f, 5.40f));
                coinClone.transform.localPosition = cPos;
                coinClone.transform.localRotation = coinSrc.localRotation;
                coinClone.transform.localScale = coinSrc.localScale;
                row.CoinTf = coinClone.transform;
                row.CoinBasePos = cPos;
            }

            // 3. Item Name TMP + Item Price TMP
            Transform nameSrc = isGiftshop
                ? menuTf.Find("Prices and Item Names/Item 7 Name")
                : (isBookshop
                    ? menuTf.Find("Prices and Item Names/Item 6 Name")
                    : (menuTf.Find("Prices and Item Names/Item 4 Name") ?? commissaryTf?.Find("Prices and Item Names/Item 4 Name")));
            Transform priceSrc = isGiftshop
                ? menuTf.Find("Prices and Item Names/Item 7 Price")
                : (isBookshop
                    ? menuTf.Find("Prices and Item Names/Item 6 Price")
                    : (menuTf.Find("Prices and Item Names/Item 4 Price") ?? commissaryTf?.Find("Prices and Item Names/Item 4 Price")));

            if (nameSrc != null)
            {
                var nameClone = Object.Instantiate(nameSrc.gameObject, rowRoot.transform, false);
                nameClone.name = "ItemName_" + rowObjName;
                nameClone.SetActive(true);
                StripComponentsForMenuClone(nameClone);

                var rt = nameClone.GetComponent<RectTransform>();
                if (rt != null)
                {
                    Vector2 ap = isGiftshop
                        ? new Vector2(-4.70f, -3.32f)
                        : (isBookshop ? new Vector2(-4.44f, -2.56f) : new Vector2(-4.76f, -1.14f));
                    rt.anchoredPosition = ap;
                    nameClone.transform.localPosition = new Vector3(nameClone.transform.localPosition.x, nameClone.transform.localPosition.y, nameSrc.localPosition.z);
                    row.NameRt = rt;
                    row.NameBaseAnchored = ap;
                }

                var tmp = nameClone.GetComponent<TMP_Text>();
                if (tmp != null)
                {
                    row.BaseNameFontSize = tmp.fontSize;
                    tmp.text = defaultLabel;
                    tmp.ForceMeshUpdate(true, true);
                    row.NameTmp = tmp;
                    row.BaseNameColor = tmp.color;
                }
            }

            if (priceSrc != null)
            {
                var priceClone = Object.Instantiate(priceSrc.gameObject, rowRoot.transform, false);
                priceClone.name = "ItemPrice_" + rowObjName;
                priceClone.SetActive(true);
                StripComponentsForMenuClone(priceClone);

                var rt = priceClone.GetComponent<RectTransform>();
                if (rt != null)
                {
                    Vector2 ap = isGiftshop
                        ? new Vector2(-16.39f, -2.75f)
                        : (isBookshop ? new Vector2(-16.57f, -2.03f) : new Vector2(-16.39f, -0.60f));
                    rt.anchoredPosition = ap;
                    priceClone.transform.localPosition = new Vector3(priceClone.transform.localPosition.x, priceClone.transform.localPosition.y, priceSrc.localPosition.z);
                    row.PriceRt = rt;
                    row.PriceBaseAnchored = ap;
                }

                var tmp = priceClone.GetComponent<TMP_Text>();
                if (tmp != null)
                {
                    tmp.text = defaultPrice;
                    tmp.ForceMeshUpdate(true, true);
                    row.PriceTmp = tmp;
                    row.BasePriceColor = tmp.color;
                }
            }

            // 4. Native "Sold Out." stamp
            Transform soldSrc = giftshopTf != null
                ? ((isBookshop || isGiftshop) ? giftshopTf.Find("OWNED tags/OWNED SLOT 7") : giftshopTf.Find("OWNED tags/OWNED SLOT 6"))
                : null;
            if (soldSrc != null)
            {
                var soldClone = Object.Instantiate(soldSrc.gameObject, rowRoot.transform, false);
                soldClone.name = "SoldOut_" + rowObjName;
                StripComponentsForMenuClone(soldClone);

                Vector3 sPos = isGiftshop
                    ? new Vector3(-0.36f, -3.68f, -0.01f)
                    : (isBookshop ? new Vector3(-0.35f, -2.95f, -0.01f) : new Vector3(-0.25f, -1.55f, 0f));
                soldClone.transform.localPosition = sPos;
                soldClone.transform.localRotation = soldSrc.localRotation;
                soldClone.transform.localScale = soldSrc.localScale;
                row.SoldOutTf = soldClone.transform;
                row.SoldOutBasePos = sPos;

                var soldTmp = soldClone.GetComponentInChildren<TMP_Text>(true);
                if (soldTmp != null)
                {
                    soldTmp.text = "Sold Out.";
                    soldTmp.ForceMeshUpdate(true, true);
                }

                soldClone.SetActive(false);
                row.SoldOutTag = soldClone;
            }

            // 5. Layer-10 Click Collider
            Transform colSrc = isGiftshop
                ? menuTf.Find("Colliders/Collider 7")
                : (isBookshop
                    ? menuTf.Find("Colliders/Collider 6")
                    : (menuTf.Find("Colliders/Collider 4") ?? commissaryTf?.Find("Colliders/Collider 4")));
            if (colSrc != null)
            {
                var colClone = Object.Instantiate(colSrc.gameObject, rowRoot.transform, false);
                colClone.name = "Collider_" + rowObjName;
                colClone.layer = 10;
                colClone.SetActive(true);
                StripComponentsForMenuClone(colClone);

                for (int i = colClone.transform.childCount - 1; i >= 0; i--)
                    Object.Destroy(colClone.transform.GetChild(i).gameObject);

                Vector3 colPos = isGiftshop
                    ? new Vector3(0.26f, -3.32f, 1.37f)
                    : (isBookshop ? new Vector3(2.42f, -2.58f, 1.36f) : new Vector3(0.262f, -1.18f, 1.790f));
                colClone.transform.localPosition = colPos;
                colClone.transform.localRotation = colSrc.localRotation;
                colClone.transform.localScale = colSrc.localScale;
                row.ColliderTf = colClone.transform;
                row.ColliderBasePos = colPos;

                var bc = colClone.GetComponent<BoxCollider>();
                if (bc != null)
                {
                    bc.enabled = true;
                    bc.isTrigger = true;
                    row.Collider = bc;
                }
            }

            row.RowRoot = rowRoot;
            rowRoot.SetActive(false);
            return row;
        }

        private CustomMenuRow BuildSingleKitchenParchmentRow(Transform menuTf, string rowObjName, string defaultLabel, string defaultPrice, int slotIndex)
        {
            var row = new CustomMenuRow();
            var rowRoot = new GameObject(rowObjName);
            rowRoot.transform.SetParent(menuTf, false);
            rowRoot.transform.localPosition = Vector3.zero;
            rowRoot.transform.localRotation = Quaternion.identity;
            rowRoot.transform.localScale = Vector3.one;
            row.BaseRowLocalPos = Vector3.zero;

            Transform kitchenPrices = menuTf.Find("Static UI/kitchenmenu/Prices and Item Names");
            Transform nameSrc = kitchenPrices?.Find("Item 3 Name");
            Transform priceSrc = kitchenPrices?.Find("Item 3 Price");

            if (kitchenPrices != null && nameSrc != null && priceSrc != null)
            {
                var textGroup = new GameObject(rowObjName + "_Text");
                textGroup.transform.SetParent(kitchenPrices, false);
                textGroup.transform.localPosition = Vector3.zero;
                textGroup.transform.localRotation = Quaternion.identity;
                textGroup.transform.localScale = Vector3.one;

                var nameClone = Object.Instantiate(nameSrc.gameObject, textGroup.transform, false);
                nameClone.name = "ItemName_" + rowObjName;
                nameClone.SetActive(true);
                StripComponentsForMenuClone(nameClone);
                var nrt = nameClone.GetComponent<RectTransform>();
                if (nrt != null)
                {
                    Vector2 ap = new Vector2(nrt.anchoredPosition.x, 2.66f);
                    nrt.anchoredPosition = ap;
                    nameClone.transform.localPosition = new Vector3(nameClone.transform.localPosition.x, nameClone.transform.localPosition.y, nameSrc.localPosition.z);
                    row.NameRt = nrt;
                    row.NameBaseAnchored = ap;
                }
                var ntmp = nameClone.GetComponent<TMP_Text>();
                if (ntmp != null)
                {
                    ntmp.text = defaultLabel;
                    ntmp.ForceMeshUpdate(true, true);
                    row.NameTmp = ntmp;
                    row.BaseNameColor = ntmp.color;
                }

                var priceClone = Object.Instantiate(priceSrc.gameObject, textGroup.transform, false);
                priceClone.name = "ItemPrice_" + rowObjName;
                priceClone.SetActive(true);
                StripComponentsForMenuClone(priceClone);
                var prt = priceClone.GetComponent<RectTransform>();
                if (prt != null)
                {
                    Vector2 ap = new Vector2(prt.anchoredPosition.x, 3.23f);
                    prt.anchoredPosition = ap;
                    priceClone.transform.localPosition = new Vector3(priceClone.transform.localPosition.x, priceClone.transform.localPosition.y, priceSrc.localPosition.z);
                    row.PriceRt = prt;
                    row.PriceBaseAnchored = ap;
                }
                var ptmp = priceClone.GetComponent<TMP_Text>();
                if (ptmp != null)
                {
                    ptmp.text = defaultPrice;
                    ptmp.ForceMeshUpdate(true, true);
                    row.PriceTmp = ptmp;
                    row.BasePriceColor = ptmp.color;
                }

                textGroup.transform.SetParent(rowRoot.transform, worldPositionStays: true);
            }

            // Kitchen uses crisp printed strikethrough + "SOLD" directly on the parchment instead of Giftshop's mismatched perspective tag
            row.SoldOutTag = null;

            Transform colSrc = menuTf.Find("Colliders/Collider 3");
            if (colSrc != null)
            {
                var colClone = Object.Instantiate(colSrc.gameObject, rowRoot.transform, false);
                colClone.name = "Collider_" + rowObjName;
                colClone.layer = 10;
                colClone.SetActive(true);
                StripComponentsForMenuClone(colClone);
                for (int i = colClone.transform.childCount - 1; i >= 0; i--)
                    Object.Destroy(colClone.transform.GetChild(i).gameObject);

                Vector3 colPos = new Vector3(-0.788f, 0.34f, 5.48f);
                colClone.transform.localPosition = colPos;
                colClone.transform.localRotation = colSrc.localRotation;
                colClone.transform.localScale = colSrc.localScale;
                row.ColliderTf = colClone.transform;
                row.ColliderBasePos = colPos;

                var bc = colClone.GetComponent<BoxCollider>();
                if (bc != null)
                {
                    bc.enabled = true;
                    bc.isTrigger = true;
                    row.Collider = bc;
                }
            }

            row.RowRoot = rowRoot;
            rowRoot.SetActive(false);
            return row;
        }

        private static Transform FindLowestCoin(Transform menuTf)
        {
            if (menuTf == null) return null;
            var staticUi = menuTf.Find("Static UI");
            if (staticUi == null) return null;

            Transform lowest = null;
            float minY = float.MaxValue;
            for (int i = 0; i < staticUi.childCount; i++)
            {
                var ch = staticUi.GetChild(i);
                if (ch != null && ch.name.StartsWith("Coin", StringComparison.OrdinalIgnoreCase))
                {
                    if (ch.localPosition.y < minY)
                    {
                        minY = ch.localPosition.y;
                        lowest = ch;
                    }
                }
            }
            return lowest;
        }

        private static void StripComponentsForMenuClone(GameObject go)
        {
            if (go == null) return;
            var fsms = go.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++)
                if (fsms[i] != null) Object.Destroy(fsms[i]);

            var mbs = go.GetComponentsInChildren<MonoBehaviour>(true);
            for (int i = 0; i < mbs.Length; i++)
            {
                var mb = mbs[i];
                if (mb == null) continue;
                if (mb.TryCast<TMP_Text>() != null) continue;
                string typeName = mb.GetIl2CppType()?.Name ?? "";
                if (typeName.IndexOf("TextMeshPro", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    typeName.IndexOf("TMP_", StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;
                Object.Destroy(mb);
            }
        }

        private void UpdateMenuVisualState(ShopMenuState state)
        {
            if (state == null) return;
            string key = state.Shop.Key;

            // 1. Determine Special Upgrade Row availability & text
            bool showSpecial = TryGetSpecialMenuRowSpec(
                key,
                out string specLabel,
                out string specPriceText,
                out bool specSoldOut,
                out bool specIsForbiddenStyle);

            // 2. Determine Shop Upgrade Disk Row availability (available even after all 7 shops are upgraded to re-upgrade a shop)
            bool boughtDiskHere = _purchasedToday && string.Equals(_purchasedInMenuName, state.Shop.MenuObjectName, StringComparison.OrdinalIgnoreCase);
            bool showDisk = _yellowActiveToday && (!_purchasedToday || boughtDiskHere);
            // If Showroom Heist locked the shop today, hide custom rows too
            if (key == "SHOWROOM" && _showroomHeistLockedToday)
            {
                showDisk = false;
                showSpecial = false;
            }

            // 3. Position rows with exact perspective-matched per-depth offsets so Coin/Board/Text/Collider stay locked!
            bool isKitchen = key == "KITCHEN";
            bool isGiftshop = key == "GIFTSHOP";
            int baseShiftIdx = 0;
            if (key == "SHOWROOM" && state.ShowroomItem5Ref != null && state.ShowroomItem5Ref.activeSelf)
                baseShiftIdx = 1;
            else if (isGiftshop && state.GiftshopItem7Ref != null && !state.GiftshopItem7Ref.activeSelf)
                baseShiftIdx = -1; // Tuck cleanly into hidden Slot 7 (Cursed Coffers) so there is no gap or bottom clipping!

            if (state.SpecialRow != null && state.SpecialRow.RowRoot != null)
            {
                if (state.SpecialRow.RowRoot.activeSelf != showSpecial)
                    state.SpecialRow.RowRoot.SetActive(showSpecial);
                if (!showSpecial)
                    BlueprintSelectorBridge.SetSelectableEnabled(state.SpecialRow.Selectable, false);

                if (showSpecial)
                {
                    ApplyRowStackOffset(state.SpecialRow, baseShiftIdx, isKitchen, isGiftshop);

                    string displayLabel = (isKitchen && specSoldOut) ? $"<s>{specLabel}</s>" : specLabel;
                    string displayPrice = (isKitchen && specSoldOut) ? $"<s>{specPriceText}</s>" : specPriceText;

                    if (state.SpecialRow.NameTmp != null && !string.Equals(state.SpecialRow.NameTmp.text, displayLabel, StringComparison.Ordinal))
                    {
                        state.SpecialRow.NameTmp.text = displayLabel;
                        state.SpecialRow.LastFittedLabel = null;
                        state.SpecialRow.NameTmp.ForceMeshUpdate(true, true);
                    }
                    if (!isKitchen && state.SpecialRow.NameTmp != null &&
                        !string.Equals(state.SpecialRow.LastFittedLabel, displayLabel, StringComparison.Ordinal))
                    {
                        FitChalkboardRowLabelFontSize(state.SpecialRow, isGiftshop);
                        state.SpecialRow.LastFittedLabel = displayLabel;
                    }
                    if (state.SpecialRow.PriceTmp != null && !string.Equals(state.SpecialRow.PriceTmp.text, displayPrice, StringComparison.Ordinal))
                    {
                        state.SpecialRow.PriceTmp.text = displayPrice;
                        state.SpecialRow.PriceTmp.ForceMeshUpdate(true, true);
                    }

                    ApplyRowSoldOutAndColors(
                        state.SpecialRow,
                        specSoldOut,
                        specIsForbiddenStyle ? ForbiddenRowColor : state.SpecialRow.BaseNameColor,
                        allowHoverWhenSoldOut: isGiftshop);
                }
            }

            if (state.DiskRow != null && state.DiskRow.RowRoot != null)
            {
                if (state.DiskRow.RowRoot.activeSelf != showDisk)
                    state.DiskRow.RowRoot.SetActive(showDisk);
                if (!showDisk)
                    BlueprintSelectorBridge.SetSelectableEnabled(state.DiskRow.Selectable, false);

                if (showDisk)
                {
                    int diskShiftIdx = baseShiftIdx + (showSpecial ? 1 : 0);
                    ApplyRowStackOffset(state.DiskRow, diskShiftIdx, isKitchen, isGiftshop);

                    if (isKitchen)
                    {
                        string dLabel = boughtDiskHere ? "<s>UPGRADE DISK</s>" : "UPGRADE DISK";
                        string dPrice = boughtDiskHere ? $"<s>{UpgradeDiskCostGold}</s>" : UpgradeDiskCostGold.ToString();
                        if (state.DiskRow.NameTmp != null && !string.Equals(state.DiskRow.NameTmp.text, dLabel, StringComparison.Ordinal))
                        {
                            state.DiskRow.NameTmp.text = dLabel;
                            state.DiskRow.NameTmp.ForceMeshUpdate(true, true);
                        }
                        if (state.DiskRow.PriceTmp != null && !string.Equals(state.DiskRow.PriceTmp.text, dPrice, StringComparison.Ordinal))
                        {
                            state.DiskRow.PriceTmp.text = dPrice;
                            state.DiskRow.PriceTmp.ForceMeshUpdate(true, true);
                        }
                    }

                    ApplyRowSoldOutAndColors(state.DiskRow, boughtDiskHere, state.DiskRow.BaseNameColor);
                }
            }

            // Shift Bookshop LIBRARY NOTICE & Kitchen bottom parchment section cleanly so zero text ever overlaps!
            int visibleCount = (showDisk ? 1 : 0) + (showSpecial ? 1 : 0);
            if (state.BookshopNoticeTf != null)
            {
                Vector3 desiredNotice = visibleCount > 0
                    ? state.BookshopNoticeBasePos + new Vector3(0f, -1.05f * visibleCount, 0f)
                    : state.BookshopNoticeBasePos;
                if ((state.BookshopNoticeTf.localPosition - desiredNotice).sqrMagnitude > 0.0001f)
                    state.BookshopNoticeTf.localPosition = desiredNotice;
            }
            if (isKitchen && state.KitchenBottomGroup.Count > 0)
            {
                // kitchenmenu is rotated ~92 deg around Z, so localPosition.x is UP(+)/DOWN(-) along the parchment face!
                // (localPosition.y is depth normal to Physical Menu — never touch y or text hides behind the parchment!)
                float shiftDownX = visibleCount >= 2 ? -0.46f : (visibleCount == 1 ? -0.14f : 0f);
                for (int i = 0; i < state.KitchenBottomGroup.Count; i++)
                {
                    var (tf, basePos) = state.KitchenBottomGroup[i];
                    if (tf == null) continue;
                    Vector3 desired = basePos + new Vector3(shiftDownX, 0f, 0f);
                    if ((tf.localPosition - desired).sqrMagnitude > 0.0001f)
                        tf.localPosition = desired;
                }
            }
        }

        private static void ApplyRowStackOffset(CustomMenuRow row, int stackIdx, bool isKitchen, bool isGiftshop)
        {
            if (row == null || row.LastStackShift == stackIdx) return;
            row.LastStackShift = stackIdx;

            if (isKitchen)
            {
                // Parchment menu text uses RectTransform anchoredPosition in Kitchen's local parchment plane
                float textStep = -0.68f * stackIdx;
                float colStep = -0.56f * stackIdx;
                if (row.NameRt != null)
                    row.NameRt.anchoredPosition = row.NameBaseAnchored + new Vector2(0f, textStep);
                if (row.PriceRt != null)
                    row.PriceRt.anchoredPosition = row.PriceBaseAnchored + new Vector2(0f, textStep);
                if (row.ColliderTf != null)
                    row.ColliderTf.localPosition = row.ColliderBasePos + new Vector3(0f, colStep, 0f);
                return;
            }

            // Perspective-exact per-depth steps under /UI OVERLAY CAM (Board z=5.72, Coin z=5.40, Text/Collider z=1.38)
            float boardStep = (isGiftshop ? -1.02f : -1.18f) * stackIdx;
            float coinStep = (isGiftshop ? -1.00f : -1.15f) * stackIdx;
            float textStepUi = (isGiftshop ? -0.74f : -0.85f) * stackIdx;

            if (row.BoardTf != null)
                row.BoardTf.localPosition = row.BoardBasePos + new Vector3(0f, boardStep, 0f);
            if (row.CoinTf != null)
                row.CoinTf.localPosition = row.CoinBasePos + new Vector3(0f, coinStep, 0f);
            if (row.NameRt != null)
                row.NameRt.anchoredPosition = row.NameBaseAnchored + new Vector2(0f, textStepUi);
            if (row.PriceRt != null)
                row.PriceRt.anchoredPosition = row.PriceBaseAnchored + new Vector2(0f, textStepUi);
            if (row.ColliderTf != null)
                row.ColliderTf.localPosition = row.ColliderBasePos + new Vector3(0f, textStepUi, 0f);
            if (row.SoldOutTf != null)
                row.SoldOutTf.localPosition = row.SoldOutBasePos + new Vector3(0f, textStepUi, 0f);
        }

        private static void FitChalkboardRowLabelFontSize(CustomMenuRow row, bool isGiftshop)
        {
            if (row == null || row.NameTmp == null || row.BaseNameFontSize <= 0f) return;
            var tmp = row.NameTmp;
            tmp.fontSize = row.BaseNameFontSize;
            tmp.ForceMeshUpdate(true, true);

            // Subtract empty-string preferredWidth (constant RectTransform margin offset) so ratio reflects pure glyph width.
            string refSample = isGiftshop ? "SWIM BIRD PLUSHIE" : "COMPASS / SHOVEL!!";
            float padW = tmp.GetPreferredValues("").x;
            float pureRef = tmp.GetPreferredValues(refSample).x - padW;
            float pureCur = tmp.GetPreferredValues(tmp.text ?? "").x - padW;
            float maxW = isGiftshop ? pureRef * 0.90f : pureRef * 0.96f;
            if (pureRef > 0.01f && pureCur > maxW)
            {
                tmp.fontSize = Mathf.Max(4.5f, row.BaseNameFontSize * (maxW / pureCur));
                tmp.ForceMeshUpdate(true, true);
            }
        }

        private static void ApplyRowSoldOutAndColors(CustomMenuRow row, bool soldOut, Color normalNameColor, bool allowHoverWhenSoldOut = false)
        {
            if (row == null) return;
            row.SoldOut = soldOut;

            if (row.SoldOutTag != null && row.SoldOutTag.activeSelf != soldOut)
                row.SoldOutTag.SetActive(soldOut);

            bool wantCollider = !soldOut || allowHoverWhenSoldOut;
            if (row.Collider != null && row.Collider.enabled != wantCollider)
                row.Collider.enabled = wantCollider;
            BlueprintSelectorBridge.SetSelectableEnabled(row.Selectable, wantCollider && row.RowRoot != null && row.RowRoot.activeSelf);

            if (soldOut)
            {
                if (row.NameTmp != null && row.NameTmp.color != SoldOutTextColor)
                    row.NameTmp.color = SoldOutTextColor;
                if (row.PriceTmp != null && row.PriceTmp.color != SoldOutTextColor)
                    row.PriceTmp.color = SoldOutTextColor;
            }
            else if (!row.Hovering)
            {
                if (row.NameTmp != null && row.NameTmp.color != normalNameColor)
                    row.NameTmp.color = normalNameColor;
                if (row.PriceTmp != null && row.PriceTmp.color != row.BasePriceColor)
                    row.PriceTmp.color = row.BasePriceColor;
            }
        }

        private void TickOpenMenuCustomRowRaycast(ShopMenuState state)
        {
            if (_uiOverlayCam == null)
                _uiOverlayCam = _uiOverlayRoot != null ? _uiOverlayRoot.GetComponent<Camera>() : null;
            if (_uiOverlayCam == null) return;

            // Lazily wire custom shop rows into the vanilla shop menu's native ControllerSelector
            if (state.NativeSelector == null && state.MenuGo != null)
            {
                if (!state.NativeSelectorSearched)
                {
                    state.NativeSelectorSearched = true;
                    state.NativeSelector = state.MenuGo.GetComponentInChildren<ControllerSelector>(true)
                                        ?? state.MenuGo.GetComponentInParent<ControllerSelector>();
                }
                if (state.NativeSelector == null && ControllerSelector.HasActive())
                {
                    var activeSel = ControllerSelector.CurrentActive;
                    if (activeSel != null && activeSel.gameObject != null &&
                        !string.Equals(activeSel.gameObject.name, ControllerFocusBlocker.BlockerObjectName, StringComparison.Ordinal))
                        state.NativeSelector = activeSel;
                }
            }
            if (state.NativeSelector != null)
            {
                if (state.SpecialRow != null && state.SpecialRow.Selectable == null && state.SpecialRow.Collider != null)
                {
                    state.SpecialRow.Selectable = BlueprintSelectorBridge.EnsureRegisteredOnSelector(
                        state.NativeSelector, state.SpecialRow.Collider.gameObject, new Vector3(4.0f, 0.8f, 0.25f));
                }
                if (state.DiskRow != null && state.DiskRow.Selectable == null && state.DiskRow.Collider != null)
                {
                    state.DiskRow.Selectable = BlueprintSelectorBridge.EnsureRegisteredOnSelector(
                        state.NativeSelector, state.DiskRow.Collider.gameObject, new Vector3(4.0f, 0.8f, 0.25f));
                }
            }

            var ray = _uiOverlayCam.ScreenPointToRay(Input.mousePosition);
            bool clicked = Time.unscaledTime >= _ignoreClicksUntil && Input.GetMouseButtonDown(0);
            bool ctrlConfirm = Time.unscaledTime >= _ignoreClicksUntil && ExpansionInputService.IsUiConfirmDown();

            // 1. Check Special Upgrade Row
            bool specialHit = false;
            if (state.SpecialRow != null && state.SpecialRow.RowRoot != null && state.SpecialRow.RowRoot.activeSelf &&
                state.SpecialRow.Collider != null && state.SpecialRow.Collider.enabled)
            {
                BlueprintSelectorBridge.SetSelectableEnabled(state.SpecialRow.Selectable, true);
                bool rayHit = state.SpecialRow.Collider.Raycast(ray, out _, 60f);
                bool ctrlHit = BlueprintSelectorBridge.IsSelectedOn(state.NativeSelector, state.SpecialRow.Selectable);
                specialHit = rayHit || ctrlHit;
                bool prevHover = state.SpecialRow.Hovering;
                SetRowHover(state.SpecialRow, specialHit);
                if (state.SpecialRow.Hovering != prevHover)
                    OnSpecialRowHoverChanged(state, state.SpecialRow.Hovering);
                if (((rayHit && clicked) || (ctrlHit && ctrlConfirm)) && !state.SpecialRow.SoldOut)
                {
                    SetRowHover(state.SpecialRow, false);
                    OnSpecialRowHoverChanged(state, false);
                    TryPurchaseSpecialMenuRow(state);
                    return;
                }
            }
            else if (state.SpecialRow != null)
            {
                BlueprintSelectorBridge.SetSelectableEnabled(state.SpecialRow.Selectable, false);
                bool prevHover = state.SpecialRow.Hovering;
                SetRowHover(state.SpecialRow, false);
                if (prevHover)
                    OnSpecialRowHoverChanged(state, false);
            }

            // 2. Check Shop Upgrade Disk Row
            bool canBuyDisk = !_purchasedToday;
            if (!specialHit && canBuyDisk && state.DiskRow != null && state.DiskRow.RowRoot != null &&
                state.DiskRow.RowRoot.activeSelf && state.DiskRow.Collider != null && state.DiskRow.Collider.enabled)
            {
                BlueprintSelectorBridge.SetSelectableEnabled(state.DiskRow.Selectable, true);
                bool rayHit = state.DiskRow.Collider.Raycast(ray, out _, 60f);
                bool ctrlHit = BlueprintSelectorBridge.IsSelectedOn(state.NativeSelector, state.DiskRow.Selectable);
                bool diskHit = rayHit || ctrlHit;
                SetRowHover(state.DiskRow, diskHit);
                if ((rayHit && clicked) || (ctrlHit && ctrlConfirm))
                {
                    SetRowHover(state.DiskRow, false);
                    TryPurchaseDiskFromShop(state.Shop);
                }
            }
            else if (state.DiskRow != null)
            {
                BlueprintSelectorBridge.SetSelectableEnabled(state.DiskRow.Selectable, false);
                SetRowHover(state.DiskRow, false);
            }
        }

        private static void SetRowHover(CustomMenuRow row, bool hovering)
        {
            if (row == null || row.Hovering == hovering) return;
            row.Hovering = hovering;

            if (!row.SoldOut)
            {
                if (row.NameTmp != null)
                    row.NameTmp.color = hovering ? HoverHighlightColor : row.BaseNameColor;
                if (row.PriceTmp != null)
                    row.PriceTmp.color = hovering ? HoverHighlightColor : row.BasePriceColor;
            }

            if (hovering)
                NativeItemFoundShowcase.PlaySoftClickSound();
        }

        private void ClearAllMenuHoverStates()
        {
            for (int i = 0; i < _menuStates.Count; i++)
            {
                SetRowHover(_menuStates[i].DiskRow, false);
                bool wasSpecialHover = _menuStates[i].SpecialRow != null && _menuStates[i].SpecialRow.Hovering;
                SetRowHover(_menuStates[i].SpecialRow, false);
                if (wasSpecialHover)
                    OnSpecialRowHoverChanged(_menuStates[i], false);
            }
            HideJoyaFeastHoverVisuals();
            HideGiftshopHoverPopup();
        }

        private void SyncAllMenuRowVisibility()
        {
            for (int i = 0; i < _menuStates.Count; i++)
                UpdateMenuVisualState(_menuStates[i]);
        }

        private void DestroyMenuRows()
        {
            for (int i = 0; i < _menuStates.Count; i++)
            {
                if (_menuStates[i].DiskRow?.RowRoot != null)
                    Object.Destroy(_menuStates[i].DiskRow.RowRoot);
                if (_menuStates[i].SpecialRow?.RowRoot != null)
                    Object.Destroy(_menuStates[i].SpecialRow.RowRoot);
            }
            _menuStates.Clear();
        }

        private void TryPurchaseDiskFromShop(ShopDef shop)
        {
            if (shop == null || _purchasedToday) return;

            int gold = GameBridge.Count("Gold");
            if (gold < UpgradeDiskCostGold)
            {
                NativeItemFoundShowcase.PlaySoftClickSound();
                return;
            }

            _suppressGoldTrackingUntil = Time.unscaledTime + 0.35f;
            if (!GameBridge.Give("Gold", -UpgradeDiskCostGold, sound: true))
                return;

            if (!GrantShopUpgradeDiskToInventory(showShowcase: true))
            {
                GameBridge.Give("Gold", UpgradeDiskCostGold, sound: false);
                ExpansionCore.Log.Warning("[YellowShopUpgrades] Could not add Shop Upgrade Disk to native inventory; refunded Gold.");
                return;
            }

            _purchasedToday = true;
            _purchasedInMenuName = shop.MenuObjectName;
            _armoryDiskHovered = false;
            _armoryDiskRoot = null;
            _armoryDiskCollider = null;
            DestroyCounterProps();
            SyncAllMenuRowVisibility();

            ExpansionCore.DebugInfo($"[YellowShopUpgrades] Purchased 'SHOP UPGRADE DISK' from {shop.DisplayName} for {UpgradeDiskCostGold} Gold — bring to any Estate Computer.");
        }

        // ============================================================================================
        // 2. 3D FLOPPY DISK ON SHOP COUNTER (INTERACTIVE IN THE ARMORY; DECORATIVE IN LIST-MENU SHOPS)
        // ============================================================================================

        private void SpawnCounterDiskForShop(Transform roomRoot, ShopDef shop)
        {
            if (roomRoot == null || shop == null) return;
            if (roomRoot.Find(DiskObjectName) != null) return;

            try
            {
                var root = new GameObject(DiskObjectName);
                root.transform.SetParent(roomRoot, false);

                Vector3 localPos = shop.FallbackLocalPos;
                var trophySpwn = GameBridge.FindDeep(roomRoot, "ROOM TROPHY SPWN");
                if (trophySpwn != null)
                {
                    Vector3 rel = roomRoot.InverseTransformPoint(trophySpwn.position);
                    localPos = rel + new Vector3(0.32f, 0.02f, 0.0f);
                }

                root.transform.localPosition = localPos;
                root.transform.localRotation = Quaternion.Euler(90f, 18f, 0f);

                int lightLayer1 = LayerMask.NameToLayer("Light Layer 1");
                if (lightLayer1 < 0) lightLayer1 = 11;
                GameObject visual = CreateShopDiskVisual(root.transform, targetLayer: lightLayer1);
                if (visual != null)
                {
                    visual.transform.localPosition = Vector3.zero;
                    visual.transform.localRotation = Quaternion.identity;
                    visual.transform.localScale = Vector3.one;
                }

                // In The Armory (which uses physical pedestals instead of a list menu), make the disk directly clickable!
                if (shop.UsesPhysicalCounterDiskOnly)
                {
                    var bc = root.AddComponent<BoxCollider>();
                    bc.center = Vector3.zero;
                    bc.size = new Vector3(0.30f, 0.30f, 0.16f);
                    bc.isTrigger = true;
                    _armoryDiskRoot = root;
                    _armoryDiskCollider = bc;
                    _armoryDiskHovered = false;
                }

                _spawnedCounterProps.Add(root);
                ExpansionCore.DebugInfo($"[YellowShopUpgrades] Spawned 3D Shop Upgrade Disk in {shop.DisplayName} (interactive={shop.UsesPhysicalCounterDiskOnly}) at local {localPos}.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[YellowShopUpgrades] Failed spawning counter disk: {ex.Message}");
            }
        }

        private void SetArmoryDiskHover(bool hovering)
        {
            if (_armoryDiskHovered == hovering) return;
            _armoryDiskHovered = hovering;
            NativeBlueprintUi.SetWorldHoverCursor(ArmoryDiskHoverKey, hovering);
        }

        private void TickArmoryCounterDiskInteraction()
        {
            if (!_yellowActiveToday || _purchasedToday ||
                _armoryDiskRoot == null || _armoryDiskCollider == null || _currentShop == null || !_currentShop.UsesPhysicalCounterDiskOnly)
            {
                SetArmoryDiskHover(false);
                return;
            }

            if (NativeItemFoundShowcase.IsActive || NativeBlueprintUi.HasActiveModal || NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen())
            {
                SetArmoryDiskHover(false);
                return;
            }

            if (_cachedMainCam == null || !_cachedMainCam.isActiveAndEnabled)
                _cachedMainCam = ExpansionSceneCache.GetPlayerCamera();
            if (_cachedMainCam == null)
            {
                SetArmoryDiskHover(false);
                return;
            }

            // O(1) squared-distance gate before forgiving aim check
            Vector3 camPos = _cachedMainCam.transform.position;
            Vector3 diskPos = _armoryDiskRoot.transform.position;
            if ((camPos - diskPos).sqrMagnitude > 20.25f) // 4.5m max interact distance (with sticky slack)
            {
                SetArmoryDiskHover(false);
                WorldHoverMagnet.ClearTarget("YellowShopUpgrades.ArmoryDisk");
                return;
            }

            bool hit = WorldHoverMagnet.IsAimingAtColliderWithGrace(
                "YellowShopUpgrades.ArmoryDisk", _cachedMainCam, _armoryDiskCollider, 4.0f);
            SetArmoryDiskHover(hit);

            if (hit && Time.unscaledTime >= _ignoreClicksUntil && (Input.GetMouseButtonDown(0) || Input.GetKeyDown(KeyCode.E) || ExpansionInputService.IsWorldInteractDown()))
            {
                SetArmoryDiskHover(false);
                WorldHoverMagnet.ClearTarget("YellowShopUpgrades.ArmoryDisk");
                TryPurchaseDiskFromShop(_currentShop);
            }
        }

        private static GameObject CreateShopDiskVisual(Transform parent, int targetLayer)
        {
            EnsureVanillaDiskPrefabsCached();

            Transform srcFloppy = _cachedUpgradeDiskPrefab != null
                ? _cachedUpgradeDiskPrefab.transform.Find("Floppy Disk")
                : null;

            if (srcFloppy == null)
            {
                var uiCam = GameObject.Find("/UI OVERLAY CAM");
                if (uiCam != null)
                    srcFloppy = uiCam.transform.Find("You Found Text/You Found Upgrade Disk/Mag Anchor/Floppy Disk");
            }

            if (srcFloppy == null) return null;

            var clone = Object.Instantiate(srcFloppy.gameObject, parent, false);
            clone.name = "ShopFloppyDisk";
            clone.SetActive(true);

            var fsms = clone.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++)
                if (fsms[i] != null) Object.Destroy(fsms[i]);

            var cols = clone.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++)
                if (cols[i] != null) Object.Destroy(cols[i]);

            var tmps = clone.GetComponentsInChildren<TMP_Text>(true);
            for (int i = 0; i < tmps.Length; i++)
            {
                var t = tmps[i];
                if (t == null) continue;
                if (t.gameObject.name.IndexOf("Floorplan", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    t.text = "SHOP";
                    t.ForceMeshUpdate(true, true);
                }
                else if (t.gameObject.name.IndexOf("Upgrade Disk", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    t.text = "UPGRADE DISK";
                    t.ForceMeshUpdate(true, true);
                }
            }

            int noLightLayer = LayerMask.NameToLayer("NO LIGHT");
            if (noLightLayer < 0) noLightLayer = 27;

            if (targetLayer >= 0)
                SetLayerRecursive(clone.transform, targetLayer);

            var renderers = clone.GetComponentsInChildren<MeshRenderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null) continue;

                string n = r.gameObject.name;
                bool isOut = n.IndexOf("OUT", StringComparison.OrdinalIgnoreCase) >= 0;
                if (isOut)
                {
                    r.gameObject.layer = noLightLayer;
                    continue;
                }
                if (targetLayer >= 0)
                    r.gameObject.layer = targetLayer;

                if (n.IndexOf("Text", StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;

                var mat = r.material;
                if (mat != null)
                {
                    if (mat.HasProperty("_Color"))
                        mat.SetColor("_Color", new Color(0.96f, 0.85f, 0.46f, 1f));
                    else if (mat.HasProperty("_BaseColor"))
                        mat.SetColor("_BaseColor", new Color(0.96f, 0.85f, 0.46f, 1f));
                }
            }

            return clone;
        }

        private static void SetLayerRecursive(Transform t, int layer)
        {
            if (t == null) return;
            t.gameObject.layer = layer;
            for (int i = 0; i < t.childCount; i++)
                SetLayerRecursive(t.GetChild(i), layer);
        }

        private void DestroyCounterProps()
        {
            for (int i = 0; i < _spawnedCounterProps.Count; i++)
            {
                if (_spawnedCounterProps[i] != null)
                    Object.Destroy(_spawnedCounterProps[i]);
            }
            _spawnedCounterProps.Clear();
            _armoryDiskRoot = null;
            _armoryDiskCollider = null;
            SetArmoryDiskHover(false);
        }

        // ============================================================================================
        // 3. GRANTING NATIVE VANILLA UPGRADE DISK TO INVENTORY & /__SYSTEM/UPGRADE DISKS
        // ============================================================================================

        private static bool GrantShopUpgradeDiskToInventory(bool showShowcase)
        {
            EnsureVanillaDiskPrefabsCached();
            if (_cachedUpgradeDiskPrefab == null || _cachedUpgradeDiskIconPrefab == null)
            {
                ExpansionCore.Log.Warning($"[YellowShopUpgrades] Canonical Upgrade Disk prefabs missing (disk={_cachedUpgradeDiskPrefab?.name ?? "null"}, icon={_cachedUpgradeDiskIconPrefab?.name ?? "null"}).");
                return false;
            }

            if (!AddVanillaItemPrefabsToInventory(_cachedUpgradeDiskPrefab, _cachedUpgradeDiskIconPrefab))
                return false;

            var udFsm = GetUpgradeDisksFsm();
            if (udFsm != null)
            {
                var keyVar = udFsm.FsmVariables.FindFsmInt("Key") ?? udFsm.FsmVariables.FindFsmInt("key");
                if (keyVar != null) keyVar.Value = ShopDiskSentinelKey;
                udFsm.SendEvent("activate");
            }
            else
            {
                ExpansionCore.Log.Warning("[YellowShopUpgrades] Could not locate /__SYSTEM/Upgrade Disks FSM.");
            }

            if (showShowcase)
            {
                ShowShopUpgradeDiskShowcase(previewHold: false);
            }

            ExpansionCore.DebugInfo("[YellowShopUpgrades] Added native UPGRADE DISK + Upgrade Disk Icon + sentinel key 99 to inventory.");
            return true;
        }

        private static bool ShowShopUpgradeDiskShowcase(bool previewHold)
        {
            return NativeItemFoundShowcase.ShowCustomVisual(
                (parent, layer) => CreateShopDiskVisual(parent, layer),
                getLocalBounds: null,
                kicker: "A SHOP",
                titleRich: "<size=132%>U</size>PGRADE <size=132%>D</size>ISK",
                description: "Insert into one of the Estate Terminals\nto <b>permanently</b> upgrade one of\nyour Shop Floorplans.",
                pitchDeg: -14f,
                isFirstDiscovery: true,
                targetExtent: 0.145f,
                previewHold: previewHold);
        }

#if DEBUG
        private static void RegisterShopUpgradeDebugInspector()
        {
            // 1. Gift Shop special items (read directly from GetGiftshopSpecialCardInfo — zero duplication!)
            DebugTools.DebugInspectorRegistry.RegisterProvider(DebugTools.DebugInspectCategory.Cards, list =>
            {
                int[] variants = { 1, 2 };
                for (int i = 0; i < variants.Length; i++)
                {
                    int v = variants[i];
                    var info = GetGiftshopSpecialCardInfo(v);
                    // Strip inline TMP <size=...> formatting tags used only on the compact Gift Shop chalkboard
                    string cleanBody = System.Text.RegularExpressions.Regex.Replace(info.Body ?? "", "<size=[^>]+>", "").Replace("\n\n", "\n");
                    list.Add(new DebugTools.DebugInspectEntry
                    {
                        Category = DebugTools.DebugInspectCategory.Cards,
                        ViewerKind = DebugTools.DebugViewerKind.BlueprintModal,
                        Label = "[Shop] " + info.Title,
                        File = "YellowShopUpgradeEffects.SpecialShops.cs",
                        Method = $"GetGiftshopSpecialCardInfo({v})",
                        DedupeKey = "GiftShopSpecial::" + v,
                        Open = () => DebugTools.DebugInspectorRegistry.ShowCardOverlay(
                            artResourceName: info.ArtResource,
                            eyebrow: (info.Subtitle ?? "").Replace("\n", " ").ToUpperInvariant(),
                            title: info.Title,
                            line1: "GIFT SHOP SPECIAL",
                            line2: "",
                            body: cleanBody)
                    });
                }
            }, order: 310, providerKey: "YellowShopUpgrades.GiftshopSpecials");

            // 2. All 21 Permanent Shop Upgrades (7 shops x 3 variants, read directly from AllShops)
            DebugTools.DebugInspectorRegistry.RegisterProvider(DebugTools.DebugInspectCategory.Cards, list =>
            {
                for (int s = 0; s < AllShops.Length; s++)
                {
                    var shop = AllShops[s];
                    if (shop?.Variants == null) continue;
                    for (int v = 0; v < shop.Variants.Length; v++)
                    {
                        var varDef = shop.Variants[v];
                        if (varDef == null) continue;
                        var capturedShop = shop;
                        var capturedVar = varDef;
                        string extra = !string.IsNullOrEmpty(capturedVar.ExtraTypeTagRich)
                            ? capturedVar.ExtraTypeTagRich
                            : "";
                        if (capturedVar.GemCostOverride >= 0)
                            extra = string.IsNullOrEmpty(extra)
                                ? $"{capturedVar.GemCostOverride} GEMS"
                                : $"{extra}  •  {capturedVar.GemCostOverride} GEMS";

                        list.Add(new DebugTools.DebugInspectEntry
                        {
                            Category = DebugTools.DebugInspectCategory.Cards,
                            ViewerKind = DebugTools.DebugViewerKind.BlueprintModal,
                            Label = $"[Shop Upgrade] {capturedVar.Title}",
                            File = "YellowShopUpgrades.cs",
                            Method = $"AllShops[{capturedShop.Key}].Variants[{capturedVar.Variant}]",
                            DedupeKey = $"ShopUpgrade::{capturedShop.Key}::{capturedVar.Variant}",
                            Open = () => DebugTools.DebugInspectorRegistry.ShowCardOverlay(
                                artResourceName: null,
                                eyebrow: $"{capturedShop.DisplayName.ToUpperInvariant()} UPGRADE ({capturedVar.Variant}/3)",
                                title: capturedVar.Title,
                                line1: capturedVar.HeadlineRich ?? capturedVar.Title,
                                line2: extra,
                                body: capturedVar.Description ?? "",
                                overrideTexture: LoadOverlayTexture(capturedShop.ResourcePrefix, capturedVar.Variant))
                        });
                    }
                }
            }, order: 500, providerKey: "YellowShopUpgrades.AllShopVariants");

            // 3. Shop Upgrade Disk 3D pickup showcase
            DebugTools.DebugInspectorRegistry.Register(
                DebugTools.DebugInspectCategory.Showcases,
                DebugTools.DebugViewerKind.ItemShowcase,
                "[Showcase] Shop Upgrade Disk",
                () => ShowShopUpgradeDiskShowcase(previewHold: true),
                dedupeKey: "Showcase::ShopUpgradeDisk",
                order: 350,
                sourceFile: "YellowShopUpgrades.cs",
                sourceMethod: "ShowShopUpgradeDiskShowcase");
        }
#endif

        private static bool AddVanillaItemPrefabsToInventory(GameObject pickedUpPrefab, GameObject iconPrefab)
        {
            bool ok = BluePrinceFramework.Player.PlayerInventoryService.GrantVanillaItemPrefabs(pickedUpPrefab, iconPrefab);
            if (!ok)
                ExpansionCore.Log.Warning("[YellowShopUpgrades] Inventory (PickedUp) ArrayList not found.");
            return ok;
        }

        private static void EnsureVanillaDiskPrefabsCached()
        {
            if (_cachedUpgradeDiskPrefab != null && _cachedUpgradeDiskIconPrefab != null)
                return;

            var all = Resources.FindObjectsOfTypeAll<GameObject>(); // perf-ok: one-shot on click/pickup only
            GameObject diskFallback = null;
            GameObject iconFallback = null;

            for (int i = 0; i < all.Length; i++)
            {
                var go = all[i];
                if (go == null) continue;
                string name = go.name;

                if (_cachedUpgradeDiskPrefab == null && string.Equals(name, "UPGRADE DISK", StringComparison.Ordinal))
                {
                    if (!go.scene.IsValid() && go.transform.parent == null)
                        _cachedUpgradeDiskPrefab = go;
                    else if (diskFallback == null)
                        diskFallback = go;
                }
                else if (_cachedUpgradeDiskIconPrefab == null && string.Equals(name, "Upgrade Disk Icon", StringComparison.Ordinal))
                {
                    if (!go.scene.IsValid() && go.transform.parent == null)
                        _cachedUpgradeDiskIconPrefab = go;
                    else if (iconFallback == null)
                        iconFallback = go;
                }

                if (_cachedUpgradeDiskPrefab != null && _cachedUpgradeDiskIconPrefab != null)
                    break;
            }

            if (_cachedUpgradeDiskPrefab == null) _cachedUpgradeDiskPrefab = diskFallback;
            if (_cachedUpgradeDiskIconPrefab == null) _cachedUpgradeDiskIconPrefab = iconFallback;
        }

        // ============================================================================================
        // 4. NATIVE ESTATE COMPUTER UPGRADE TERMINAL HOOK (3 CHOICES PER SHOP)
        // ============================================================================================

        private static UpgradeOffer TryBuildShopUpgradeOffer()
        {
            SyncUpgradedShopsForSlot();
            ApplyAllPersistedShopUpgradesToEngines();

            int keyUsed = ReadUpgradeDisksInt("Key Used", "key Used");
            bool poppedByEngine = keyUsed == ShopDiskSentinelKey;
            bool isShopDisk = poppedByEngine || IsFirstInUpgradeDiskQueue(ShopDiskSentinelKey);
            if (!isShopDisk)
                return null;

            var shop = PickShopToUpgrade(out bool isReupgrade);
            if (shop == null)
                return null;

            var engineGo = FindShopRoomEngine(shop);
            if (engineGo == null)
            {
                ExpansionCore.Log.Warning($"[YellowShopUpgrades] Could not find Room Engine '{shop.EngineName}'.");
                return null;
            }

            var engineFsm = engineGo.GetComponent<PlayMakerFSM>();
            if (engineFsm == null)
            {
                ExpansionCore.Log.Warning($"[YellowShopUpgrades] Room Engine '{shop.EngineName}' has no PlayMakerFSM.");
                return null;
            }

            CaptureOriginalShopTextures(shop, engineFsm);

            // On first-time upgrade, NORTH is the vanilla shop card; on re-upgrade, NORTH is the shop's current upgraded card,
            // while GetOriginalTextless preserves the clean vanilla base for compositing all 3 upgrade options without doubling.
            Texture baseCard = engineFsm.FsmVariables.FindFsmTexture("NORTH")?.Value
                ?? engineFsm.FsmVariables.FindFsmTexture("NORTH_textless")?.Value;
            Texture baseTextless = GetOriginalTextless(shop, 0, engineFsm) ?? baseCard;

            var variantCards = new Texture[3];
            for (int i = 0; i < 3; i++)
            {
                var ov = LoadOverlayTexture(shop.ResourcePrefix, i + 1);
                variantCards[i] = CompositeCardTexture(baseTextless, ov, shop.Variants[i].DualBorderColor) ?? baseCard;
            }

            int currentVariant = GetShopUpgradeVariant(shop.Key);
            ExpansionCore.DebugInfo($"[YellowShopUpgrades] Presenting native 3-option terminal upgrade for '{shop.DisplayName}' (KeyUsed={keyUsed}, reupgrade={isReupgrade}, currentVariant={currentVariant}).");

            return new UpgradeOffer
            {
                DisplayName = shop.DisplayName.ToUpperInvariant(),
                RoomEngine = engineGo,
                BaseCard = baseCard,
                VariantCards = variantCards,
                OnConfirmed = choice => ConfirmShopUpgrade(shop, choice, poppedByEngine),
                OnClosed = confirmed => ClearConsumedSentinelKey(confirmed)
            };
        }

        private static ShopDef PickShopToUpgrade(out bool isReupgrade)
        {
            isReupgrade = false;
            var allEligible = new List<ShopDef>(AllShops.Length);
            var draftedTodayEligible = new List<ShopDef>(AllShops.Length);

            var gm = GridManager.Instance;
            var inst = gm != null ? gm.InstantiatedRoomList : null;

            for (int i = 0; i < AllShops.Length; i++)
            {
                var s = AllShops[i];
                if (_upgradedShopVariants.ContainsKey(s.Key)) continue;
                allEligible.Add(s);

                if (inst != null)
                {
                    for (int j = 0; j < inst.Count; j++)
                    {
                        var r = inst[j];
                        if (r != null && r.name.IndexOf(s.MatchToken, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            draftedTodayEligible.Add(s);
                            break;
                        }
                    }
                }
            }

            var pool = draftedTodayEligible.Count > 0 ? draftedTodayEligible : allEligible;
            if (pool.Count > 0)
                return pool[UnityEngine.Random.Range(0, pool.Count)];

            // All 7 shops are already upgraded: mirror vanilla Post Upgrade Disks (random already-upgraded shop, noRepeat)
            isReupgrade = true;
            var reupgradePool = new List<ShopDef>(AllShops.Length);
            for (int i = 0; i < AllShops.Length; i++)
            {
                var s = AllShops[i];
                if (AllShops.Length > 1 && string.Equals(s.Key, _lastReupgradedShopKey, StringComparison.OrdinalIgnoreCase))
                    continue;
                reupgradePool.Add(s);
            }
            if (reupgradePool.Count == 0)
            {
                for (int i = 0; i < AllShops.Length; i++)
                    reupgradePool.Add(AllShops[i]);
            }
            if (reupgradePool.Count == 0) return null;
            return reupgradePool[UnityEngine.Random.Range(0, reupgradePool.Count)];
        }

        private static void ConfirmShopUpgrade(ShopDef shop, int variantNumber, bool poppedByEngine = false)
        {
            if (shop == null || variantNumber < 1 || variantNumber > 3) return;

            int previousVariant = GetShopUpgradeVariant(shop.Key);
            if (previousVariant > 0)
                _lastReupgradedShopKey = shop.Key;

            _upgradedShopVariants[shop.Key] = variantNumber;
            SaveUpgradedShopsForSlot();
            ExpansionSaveState.Save();

            ApplyShopUpgradeToEngine(shop, variantNumber);
            _instance?.OnShopUpgradeConfirmedImmediate(shop, variantNumber, previousVariant);
            MoraJaiHouseManager.InvalidateRoomColorCache();

            var v = shop.Variants[variantNumber - 1];
            string verb = previousVariant > 0 ? $"Changed '{shop.DisplayName}' upgrade (v{previousVariant} -> v{variantNumber})" : $"Permanently upgraded '{shop.DisplayName}' (v{variantNumber})";
            ExpansionCore.DebugInfo($"[YellowShopUpgrades] {verb} -> '{v.Title}'.");

            if (!poppedByEngine)
                RemoveOneSentinelFromUpgradeDiskQueue();
        }

        private static void ClearConsumedSentinelKey(bool confirmed)
        {
            var fsm = GetUpgradeDisksFsm();
            if (fsm != null)
            {
                var ku = fsm.FsmVariables.FindFsmInt("Key Used") ?? fsm.FsmVariables.FindFsmInt("key Used");
                if (ku != null && ku.Value == ShopDiskSentinelKey)
                    ku.Value = 0;
            }
        }

        // ============================================================================================
        // 5. APPLYING UPGRADED FLOORPLAN CARDS, METADATA, GEM COST, RARITY & TAG LISTS TO ENGINES
        // ============================================================================================

        private static void ApplyAllPersistedShopUpgradesToEngines()
        {
            var gm = GridManager.Instance;
            IntPtr ptr = gm != null ? gm.Pointer : IntPtr.Zero;
            if (ptr == IntPtr.Zero || ptr == _appliedEnginesGridPtr) return;

            // Never latch _appliedEnginesGridPtr before the active save slot is resolved!
            // On Frame 1 of a fresh launch, SaveSlot() can still be <= 0, leaving _upgradedShopVariants empty.
            SyncUpgradedShopsForSlot();
            if (_loadedSlot <= 0) return;

            if (_upgradedShopVariants.Count == 0)
            {
                _appliedEnginesGridPtr = ptr;
                return;
            }

            var engines = ExpansionSceneCache.GetRoomEngines();
            if (engines == null) return;

            int appliedCount = 0;
            int expectedCount = 0;
            for (int i = 0; i < AllShops.Length; i++)
            {
                var s = AllShops[i];
                if (_upgradedShopVariants.TryGetValue(s.Key, out int variant) && variant >= 1 && variant <= 3)
                {
                    expectedCount++;
                    if (ApplyShopUpgradeToEngine(s, variant))
                        appliedCount++;
                }
            }

            if (appliedCount == expectedCount)
            {
                _appliedEnginesGridPtr = ptr;
                ExpansionCore.DebugInfo($"[YellowShopUpgrades] Applied {appliedCount}/{expectedCount} persisted shop upgrade(s) to Room Engines (slot {_loadedSlot}).");
            }
        }

        private static bool ApplyShopUpgradeToEngine(ShopDef shop, int variantNumber)
        {
            if (shop == null || variantNumber < 1 || variantNumber > 3) return false;

            var engineGo = FindShopRoomEngine(shop);
            var fsm = engineGo != null ? engineGo.GetComponent<PlayMakerFSM>() : null;
            if (fsm == null) return false;

            CaptureOriginalShopTextures(shop, fsm);
            var snap = CaptureOriginalEngineSnapshot(shop, fsm);
            var variant = shop.Variants[variantNumber - 1];
            var ov = LoadOverlayTexture(shop.ResourcePrefix, variantNumber);

            string cacheKey = $"{shop.Key}_{variantNumber}";
            bool cacheComplete = _compositedCardCache.TryGetValue(cacheKey, out var cards) &&
                cards != null && cards.Length >= 4 &&
                cards[0] != null && cards[1] != null && cards[2] != null && cards[3] != null;

            if (!cacheComplete)
            {
                cards = new Texture2D[4];
                Texture fallbackNorth = GetOriginalTextless(shop, 0, fsm);
                for (int i = 0; i < 4; i++)
                {
                    Texture baseTex = GetOriginalTextless(shop, i, fsm) ?? fallbackNorth;
                    cards[i] = CompositeCardTexture(baseTex, ov, variant.DualBorderColor);
                }
                _compositedCardCache[cacheKey] = cards;
            }

            for (int i = 0; i < 4; i++)
            {
                if (cards[i] == null) continue;
                string slot = OrientationSlots[i];
                var slotTex = fsm.FsmVariables.FindFsmTexture(slot);
                if (slotTex != null) slotTex.Value = cards[i];

                // Also update *_textless so Blueprint Map tiles (Map Tile <N>) reflect the upgraded shop card!
                var textlessTex = fsm.FsmVariables.FindFsmTexture(slot + "_textless");
                if (textlessTex != null) textlessTex.Value = cards[i];
            }

            var headline = fsm.FsmVariables.FindFsmString("HEADLINE");
            if (headline != null) headline.Value = variant.HeadlineRich;

            var desc = fsm.FsmVariables.FindFsmString("DESCRIPTION");
            if (desc != null) desc.Value = variant.Description;

            var gemCost = fsm.FsmVariables.FindFsmInt("GEM COST");
            if (gemCost != null)
            {
                if (ExpansionSceneCache.IsRoomEngineAxed(shop.EngineName))
                    gemCost.Value = 0;
                else
                    gemCost.Value = variant.GemCostOverride >= 0 ? variant.GemCostOverride : snap.GemCost;
            }

            var rarityStr = fsm.FsmVariables.FindFsmString("RARITY");
            var rOv = fsm.FsmVariables.FindFsmInt("RARITY OVERRIDE");
            if (!string.IsNullOrEmpty(variant.RarityOverride))
            {
                if (rarityStr != null) rarityStr.Value = variant.RarityOverride;
                int ovIdx = RarityNameToOverrideInt(variant.RarityOverride);
                if (rOv != null && ovIdx > 0) rOv.Value = ovIdx;
            }
            else
            {
                if (rarityStr != null && !string.IsNullOrEmpty(snap.Rarity)) rarityStr.Value = snap.Rarity;
                if (rOv != null) rOv.Value = snap.RarityOverride;
            }

            var typeStr = fsm.FsmVariables.FindFsmString("TYPE");
            if (typeStr != null && !string.IsNullOrEmpty(snap.Type))
            {
                string val = snap.Type;
                if (!string.IsNullOrEmpty(variant.ExtraTypeTagRich) &&
                    val.IndexOf(StripRichTags(variant.ExtraTypeTagRich), StringComparison.OrdinalIgnoreCase) < 0)
                {
                    val += ", " + variant.ExtraTypeTagRich;
                }
                if (val.IndexOf("Upgrade", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    val += ", Upgrade";
                }
                typeStr.Value = val;
            }

            // Clean up any other variant's dual-type lists/categories first (supports switching upgrades cleanly!)
            for (int vIdx = 0; vIdx < shop.Variants.Length; vIdx++)
            {
                var other = shop.Variants[vIdx];
                if (other == null) continue;
                if (!string.IsNullOrEmpty(other.ExtraPickerList) &&
                    !string.Equals(other.ExtraPickerList, variant.ExtraPickerList, StringComparison.OrdinalIgnoreCase))
                    RemoveEngineFromPickerList(other.ExtraPickerList, engineGo);
                if (!string.IsNullOrEmpty(other.ExtraCategoryProp) &&
                    !string.Equals(other.ExtraCategoryProp, variant.ExtraCategoryProp, StringComparison.OrdinalIgnoreCase))
                    RemoveEngineFromDraftHelperCategory(other.ExtraCategoryProp, engineGo);
            }

            // Register dual-type color/category tags into PLAN PICKER & RoomDraftHelper
            if (!string.IsNullOrEmpty(variant.ExtraPickerList))
                AddEngineToPickerList(variant.ExtraPickerList, engineGo);
            if (!string.IsNullOrEmpty(variant.ExtraCategoryProp))
                AddEngineToDraftHelperCategory(variant.ExtraCategoryProp, engineGo);

            // Apply structural draft-pool upgrades (Independent Bookshop, Squire's Armory)
            ApplyStructuralDraftUpgradesToEngine(shop, variantNumber, engineGo, fsm);

            ExpansionCore.DebugInfo($"[YellowShopUpgrades] Applied '{variant.Title}' floorplan cards & metadata to Room Engine '{shop.EngineName}'.");
            return true;
        }

        private static OriginalEngineSnapshot CaptureOriginalEngineSnapshot(ShopDef shop, PlayMakerFSM fsm)
        {
            if (_originalEngineCache.TryGetValue(shop.Key, out var existing))
                return existing;

            var snap = new OriginalEngineSnapshot
            {
                Headline = fsm.FsmVariables.FindFsmString("HEADLINE")?.Value ?? "",
                Description = fsm.FsmVariables.FindFsmString("DESCRIPTION")?.Value ?? "",
                Type = (fsm.FsmVariables.FindFsmString("TYPE")?.Value ?? "").TrimEnd(),
                Rarity = fsm.FsmVariables.FindFsmString("RARITY")?.Value ?? "",
                GemCost = fsm.FsmVariables.FindFsmInt("GEM COST")?.Value ?? 0,
                RarityOverride = fsm.FsmVariables.FindFsmInt("RARITY OVERRIDE")?.Value ?? 0
            };
            for (int i = 0; i < 4; i++)
            {
                string slot = OrientationSlots[i];
                snap.Cards[i] = fsm.FsmVariables.FindFsmTexture(slot)?.Value;
                snap.TextlessCards[i] = fsm.FsmVariables.FindFsmTexture(slot + "_textless")?.Value;
            }

            _originalEngineCache[shop.Key] = snap;
            return snap;
        }

        private static void RestoreAllShopEnginesToVanilla()
        {
            for (int i = 0; i < AllShops.Length; i++)
            {
                var shop = AllShops[i];
                if (!_originalEngineCache.TryGetValue(shop.Key, out var snap)) continue;
                var engineGo = FindShopRoomEngine(shop);
                var fsm = engineGo != null ? engineGo.GetComponent<PlayMakerFSM>() : null;
                if (fsm == null) continue;

                for (int d = 0; d < 4; d++)
                {
                    string slot = OrientationSlots[d];
                    if (snap.Cards[d] != null)
                    {
                        var slotTex = fsm.FsmVariables.FindFsmTexture(slot);
                        if (slotTex != null) slotTex.Value = snap.Cards[d];
                    }
                    if (snap.TextlessCards[d] != null)
                    {
                        var textlessTex = fsm.FsmVariables.FindFsmTexture(slot + "_textless");
                        if (textlessTex != null) textlessTex.Value = snap.TextlessCards[d];
                    }
                }

                var headline = fsm.FsmVariables.FindFsmString("HEADLINE");
                if (headline != null) headline.Value = snap.Headline;
                var desc = fsm.FsmVariables.FindFsmString("DESCRIPTION");
                if (desc != null) desc.Value = snap.Description;
                var typeStr = fsm.FsmVariables.FindFsmString("TYPE");
                if (typeStr != null) typeStr.Value = snap.Type;
                var rarityStr = fsm.FsmVariables.FindFsmString("RARITY");
                if (rarityStr != null && !string.IsNullOrEmpty(snap.Rarity)) rarityStr.Value = snap.Rarity;
                var gemCost = fsm.FsmVariables.FindFsmInt("GEM COST");
                if (gemCost != null)
                    gemCost.Value = ExpansionSceneCache.IsRoomEngineAxed(shop.EngineName) ? 0 : snap.GemCost;
                var rOv = fsm.FsmVariables.FindFsmInt("RARITY OVERRIDE");
                if (rOv != null) rOv.Value = snap.RarityOverride;

                for (int vIdx = 0; vIdx < shop.Variants.Length; vIdx++)
                {
                    var varDef = shop.Variants[vIdx];
                    if (varDef == null) continue;
                    if (!string.IsNullOrEmpty(varDef.ExtraPickerList))
                        RemoveEngineFromPickerList(varDef.ExtraPickerList, engineGo);
                    if (!string.IsNullOrEmpty(varDef.ExtraCategoryProp))
                        RemoveEngineFromDraftHelperCategory(varDef.ExtraCategoryProp, engineGo);
                }

                if (shop.Key == "LOCKSMITH")
                    RemoveEngineFromPickerList("RARITY BUMP MAJOR", engineGo);
                else if (shop.Key == "BOOKSHOP")
                    BluePrinceFramework.Rooms.DraftPoolService.RemoveRoom(engineGo, IndependentBookshopLists, setPoolRemoval: false);
                else if (shop.Key == "ARMORY" && GetActiveChessPower() != 2)
                    BluePrinceFramework.Rooms.DraftPoolService.RemoveRoom(engineGo, ArmoryDraftPoolLists, setPoolRemoval: false);
            }
        }

        private static string StripRichTags(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var chars = new char[s.Length];
            int n = 0;
            bool inTag = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '<') { inTag = true; continue; }
                if (c == '>') { inTag = false; continue; }
                if (!inTag) chars[n++] = c;
            }
            return new string(chars, 0, n);
        }

        private static int RarityNameToOverrideInt(string rarity)
        {
            if (string.IsNullOrEmpty(rarity)) return 0;
            if (rarity.Equals("Commonplace", StringComparison.OrdinalIgnoreCase)) return 1;
            if (rarity.Equals("Standard", StringComparison.OrdinalIgnoreCase)) return 2;
            if (rarity.Equals("Unusual", StringComparison.OrdinalIgnoreCase)) return 3;
            if (rarity.Equals("Rare", StringComparison.OrdinalIgnoreCase)) return 4;
            return 0;
        }

        private static GameObject FindShopRoomEngine(ShopDef shop)
        {
            if (shop == null) return null;
            var engines = ExpansionSceneCache.GetRoomEngines();
            if (engines == null) return null;
            var tf = engines.transform.Find(shop.EngineName);
            return tf != null ? tf.gameObject : null;
        }

        private static void CaptureOriginalShopTextures(ShopDef shop, PlayMakerFSM fsm)
        {
            if (shop == null || fsm == null) return;
            if (_originalTextlessCache.ContainsKey(shop.Key)) return;

            var arr = new Texture[4];
            for (int i = 0; i < 4; i++)
            {
                string slot = OrientationSlots[i];
                arr[i] = fsm.FsmVariables.FindFsmTexture(slot + "_textless")?.Value
                    ?? fsm.FsmVariables.FindFsmTexture(slot)?.Value;
            }
            _originalTextlessCache[shop.Key] = arr;
        }

        private static Texture GetOriginalTextless(ShopDef shop, int orientationIndex, PlayMakerFSM fsm)
        {
            if (_originalTextlessCache.TryGetValue(shop.Key, out var arr) && arr != null && orientationIndex < arr.Length && arr[orientationIndex] != null)
                return arr[orientationIndex];

            string slot = OrientationSlots[orientationIndex];
            return fsm?.FsmVariables.FindFsmTexture(slot + "_textless")?.Value
                ?? fsm?.FsmVariables.FindFsmTexture(slot)?.Value;
        }

        private static Texture2D LoadOverlayTexture(string prefix, int variant)
        {
            string key = $"{prefix}_{variant}";
            if (_overlayCache.TryGetValue(key, out var cached) && cached != null)
                return cached;

            string resName = $"BluePrinceExpansion.ShopUpgradeCards.{key}.png";
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                byte[] bytes = BluePrinceFramework.Assets.EmbeddedAssetLoader.ReadBytes(asm, resName);
                if (bytes == null || bytes.Length == 0)
                {
                    ExpansionCore.Log.Warning($"[YellowShopUpgrades] Card overlay asset missing: '{resName}'.");
                    return null;
                }

                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false)
                {
                    hideFlags = HideFlags.DontUnloadUnusedAsset,
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };
                if (!ImageConversion.LoadImage(tex, bytes, markNonReadable: false))
                {
                    Object.Destroy(tex);
                    return null;
                }
                _overlayCache[key] = tex;
                return tex;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[YellowShopUpgrades] Failed loading overlay '{resName}': {ex.Message}");
                return null;
            }
        }

        private static Texture2D CompositeCardTexture(Texture baseTex, Texture2D overlayTex, Color? secondaryBorderColor = null)
        {
            if (baseTex == null) return overlayTex;
            if (overlayTex == null) return null;

            const int size = 512;
            var prevRt = RenderTexture.active;
            RenderTexture rt = null;
            try
            {
                rt = new RenderTexture(size, size, 0, RenderTextureFormat.ARGB32);
                rt.Create();
                Graphics.Blit(baseTex, rt);
                RenderTexture.active = rt;

                var result = new Texture2D(size, size, TextureFormat.RGBA32, false)
                {
                    hideFlags = HideFlags.DontUnloadUnusedAsset,
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };
                result.ReadPixels(new Rect(0, 0, size, size), 0, 0, false);

                if (overlayTex.width == size && overlayTex.height == size)
                {
                    var basePx = result.GetPixels32();

                    // Armory-style dual-color half-border: recolor Top + Right outer border frame
                    // (split cleanly along the 45° top-left <-> bottom-right corner miter, preserving
                    // exact doorway cutouts, black ink outlines, bevel shading, and painterly grain).
                    if (secondaryBorderColor.HasValue)
                    {
                        Color sec = secondaryBorderColor.Value;
                        float secR = sec.r * 255f;
                        float secG = sec.g * 255f;
                        float secB = sec.b * 255f;
                        const int frameWidth = 28;
                        const int maxCoord = size - 1;

                        for (int y = 0; y < size; y++)
                        {
                            int distY = y < (maxCoord - y) ? y : (maxCoord - y);
                            int rowBase = y * size;
                            for (int x = 0; x < size; x++)
                            {
                                int distX = x < (maxCoord - x) ? x : (maxCoord - x);
                                int edgeDist = distX < distY ? distX : distY;
                                if (edgeDist > frameWidth) continue;

                                // Unity GetPixels32 is bottom-up: y=511 is top, x=511 is right.
                                // x + y > 511 covers Top + Right halves; x + y == 511 is the 45° corner miter.
                                int diag = x + y - maxCoord;
                                if (diag < 0) continue;

                                int idx = rowBase + x;
                                var dst = basePx[idx];

                                // Warm Shop yellow chroma test: cleanly skips black ink lines, dark navy interior,
                                // and white/neutral doorway openings while catching anti-aliased bevel edges.
                                float sat = ((dst.r + dst.g) - 2 * dst.b) * 0.5f;
                                if (sat <= 14f) continue;

                                float t = (sat - 14f) / 36f;
                                if (t > 1f) t = 1f;
                                if (diag == 0) t *= 0.5f;

                                float lum = (dst.r * 77 + dst.g * 150 + dst.b * 29) / 256f;
                                float shade = lum / 185f;
                                if (shade < 0.25f) shade = 0.25f;
                                else if (shade > 1.25f) shade = 1.25f;

                                float tr = secR * shade;
                                float tg = secG * shade;
                                float tb = secB * shade;
                                if (tr > 255f) tr = 255f;
                                if (tg > 255f) tg = 255f;
                                if (tb > 255f) tb = 255f;

                                byte nr = (byte)(dst.r + (tr - dst.r) * t + 0.5f);
                                byte ng = (byte)(dst.g + (tg - dst.g) * t + 0.5f);
                                byte nb = (byte)(dst.b + (tb - dst.b) * t + 0.5f);
                                basePx[idx] = new Color32(nr, ng, nb, dst.a);
                            }
                        }
                    }

                    var ovPx = overlayTex.GetPixels32();
                    int len = Math.Min(basePx.Length, ovPx.Length);
                    for (int i = 0; i < len; i++)
                    {
                        var src = ovPx[i];
                        int a = src.a;
                        if (a == 0) continue;
                        if (a == 255)
                        {
                            basePx[i] = src;
                            continue;
                        }
                        var dst = basePx[i];
                        int invA = 255 - a;
                        byte r = (byte)((src.r * a + dst.r * invA + 127) / 255);
                        byte g = (byte)((src.g * a + dst.g * invA + 127) / 255);
                        byte b = (byte)((src.b * a + dst.b * invA + 127) / 255);
                        basePx[i] = new Color32(r, g, b, 255);
                    }
                    result.SetPixels32(basePx);
                }

                result.Apply(false, false);
                return result;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[YellowShopUpgrades] CompositeCardTexture failed: {ex.Message}");
                return null;
            }
            finally
            {
                RenderTexture.active = prevRt;
                if (rt != null)
                {
                    rt.Release();
                    Object.Destroy(rt);
                }
            }
        }

        // ============================================================================================
        // 6. /__SYSTEM/UPGRADE DISKS HELPERS & PER-SAVE-SLOT PERSISTENCE
        // ============================================================================================

        private static PlayMakerFSM GetUpgradeDisksFsm()
        {
            var sys = GameObject.Find("/__SYSTEM");
            var tf = sys != null ? sys.transform.Find("Upgrade Disks") : null;
            return tf != null ? tf.GetComponent<PlayMakerFSM>() : null;
        }

        private static Il2CppSystem.Collections.ArrayList GetUpgradeDiskPickupArray()
        {
            var sys = GameObject.Find("/__SYSTEM");
            var tf = sys != null ? sys.transform.Find("Upgrade Disks") : null;
            if (tf == null) return null;
            var proxies = tf.GetComponents<PlayMakerArrayListProxy>();
            for (int i = 0; i < proxies.Length; i++)
            {
                if (proxies[i] != null && string.Equals(proxies[i].referenceName, "upgrade disk pickup", StringComparison.OrdinalIgnoreCase))
                    return proxies[i].arrayList;
            }
            return proxies.Length > 0 ? proxies[0]?.arrayList : null;
        }

        private static int ReadUpgradeDisksInt(string primaryName, string altName)
        {
            var fsm = GetUpgradeDisksFsm();
            if (fsm == null) return 0;
            var v = fsm.FsmVariables.FindFsmInt(primaryName) ?? fsm.FsmVariables.FindFsmInt(altName);
            return v != null ? v.Value : 0;
        }

        private static bool TryReadArrayListInt(Il2CppSystem.Object entry, out int value)
        {
            value = 0;
            if (entry == null) return false;
            try
            {
                value = entry.Unbox<int>();
                return true;
            }
            catch
            {
                return int.TryParse(entry.ToString(), out value);
            }
        }

        private static bool IsFirstInUpgradeDiskQueue(int key)
        {
            var list = GetUpgradeDiskPickupArray();
            if (list == null || list.Count == 0) return false;
            for (int i = 0; i < list.Count; i++)
            {
                if (TryReadArrayListInt(list[i], out int val))
                    return val == key;
            }
            return false;
        }

        private static int CountSentinelInUpgradeDiskQueue()
        {
            var list = GetUpgradeDiskPickupArray();
            if (list == null) return 0;
            int n = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if (TryReadArrayListInt(list[i], out int val) && val == ShopDiskSentinelKey)
                    n++;
            }
            return n;
        }

        private static void RemoveOneSentinelFromUpgradeDiskQueue()
        {
            var list = GetUpgradeDiskPickupArray();
            if (list == null) return;
            for (int i = 0; i < list.Count; i++)
            {
                if (TryReadArrayListInt(list[i], out int val) && val == ShopDiskSentinelKey)
                {
                    list.RemoveAt(i);
                    return;
                }
            }
        }

        private static bool HasAnyUnupgradedShop()
        {
            for (int i = 0; i < AllShops.Length; i++)
                if (!_upgradedShopVariants.ContainsKey(AllShops[i].Key)) return true;
            return false;
        }

        private static ShopDef FindShopByKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return null;
            for (int i = 0; i < AllShops.Length; i++)
            {
                if (string.Equals(AllShops[i].Key, key, StringComparison.OrdinalIgnoreCase))
                    return AllShops[i];
            }
            return null;
        }

        private static ShopDef FindShopByRoomName(string roomName)
        {
            if (string.IsNullOrWhiteSpace(roomName)) return null;
            for (int i = 0; i < AllShops.Length; i++)
            {
                if (roomName.IndexOf(AllShops[i].MatchToken, StringComparison.OrdinalIgnoreCase) >= 0)
                    return AllShops[i];
            }
            return null;
        }

        internal static void ReloadPersistedStateFromStore()
        {
            _loadedSlot = -1;
            _appliedEnginesGridPtr = IntPtr.Zero;
            SyncUpgradedShopsForSlot();
            ApplyAllPersistedShopUpgradesToEngines();
        }

        private static void SyncUpgradedShopsForSlot()
        {
            int slot = GameBridge.SaveSlot();
            if (slot <= 0 || slot == _loadedSlot) return;

            _loadedSlot = slot;
            _appliedEnginesGridPtr = IntPtr.Zero;
            _upgradedShopVariants.Clear();

            var store = BluePrinceFramework.Persistence.SlotSaveStore.Instance;
            if (!store.IsSlotLoaded) store.SyncForCurrentSlot();

            var loaded = store.GetSection<ShopUpgradeSaveData>(ExpansionCore.ModId, SaveSectionKey);
            bool storeEmpty = loaded == null ||
                ((loaded.ShopVariants == null || loaded.ShopVariants.Count == 0) &&
                 (loaded.UpgradedShops == null || loaded.UpgradedShops.Count == 0) &&
                 loaded.PendingBreakfastSteps == 0 && loaded.PendingDutyFreeGold == 0 &&
                 loaded.PendingSouvenirParcelDay == 0 && !loaded.EndedInGarrisonArmory);

            // One-time migration from legacy standalone yellow_shop_upgrades.json into SlotSaveStore
            if (storeEmpty)
            {
                string legacyPath = GameBridge.SlotFile(SideFileName);
                if (!string.IsNullOrEmpty(legacyPath) && File.Exists(legacyPath))
                {
                    try
                    {
                        var legacy = JsonSerializer.Deserialize<ShopUpgradeSaveData>(File.ReadAllText(legacyPath), JsonOpts);
                        if (legacy != null)
                        {
                            loaded = legacy;
                            store.SetSection(ExpansionCore.ModId, SaveSectionKey, loaded, saveImmediately: true);
                            ExpansionCore.DebugInfo($"[YellowShopUpgrades] Migrated legacy '{SideFileName}' into SlotSaveStore section '{SaveSectionKey}' for slot {slot}.");
                        }
                    }
                    catch (Exception ex)
                    {
                        ExpansionCore.Log.Warning($"[YellowShopUpgrades] Failed migrating legacy '{legacyPath}': {ex.Message}");
                    }
                }
            }

            _saveData = loaded ?? new ShopUpgradeSaveData();
            if (_saveData.UpgradedShops == null) _saveData.UpgradedShops = new List<string>();
            if (_saveData.ShopVariants == null) _saveData.ShopVariants = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var kv in _saveData.ShopVariants)
            {
                if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                string norm = kv.Key.Trim().ToUpperInvariant();
                // Skip deprecated Laundry Room entries cleanly
                if (FindShopByKey(norm) == null) continue;
                if (kv.Value >= 1 && kv.Value <= 3)
                    _upgradedShopVariants[norm] = kv.Value;
            }
            for (int i = 0; i < _saveData.UpgradedShops.Count; i++)
            {
                string k = _saveData.UpgradedShops[i]?.Trim().ToUpperInvariant();
                if (!string.IsNullOrEmpty(k) && FindShopByKey(k) != null && !_upgradedShopVariants.ContainsKey(k))
                    _upgradedShopVariants[k] = 1;
            }
            ExpansionCore.DebugInfo($"[YellowShopUpgrades] Loaded {_upgradedShopVariants.Count} upgraded shop(s) for slot {slot} via SlotSaveStore.");
        }

        private static void SaveUpgradedShopsForSlot()
        {
            int slot = GameBridge.SaveSlot();
            if (slot <= 0) return;
            _loadedSlot = slot;

            try
            {
                if (_saveData == null) _saveData = new ShopUpgradeSaveData();
                if (_saveData.UpgradedShops == null) _saveData.UpgradedShops = new List<string>();
                if (_saveData.ShopVariants == null) _saveData.ShopVariants = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

                _saveData.UpgradedShops.Clear();
                _saveData.ShopVariants.Clear();
                foreach (var kv in _upgradedShopVariants)
                {
                    _saveData.UpgradedShops.Add(kv.Key);
                    _saveData.ShopVariants[kv.Key] = kv.Value;
                }
                BluePrinceFramework.Persistence.SlotSaveStore.Instance.SetSection(
                    ExpansionCore.ModId, SaveSectionKey, _saveData, saveImmediately: true);
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[YellowShopUpgrades] Failed staging shop upgrades into SlotSaveStore: {ex.Message}");
            }
        }
    }
}
