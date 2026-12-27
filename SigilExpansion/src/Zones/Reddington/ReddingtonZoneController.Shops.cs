using System;
using System.Collections.Generic;
using System.Reflection;
using BluePrinceExpansion.Chess;
using BluePrinceExpansion.Powers;
using BluePrinceFramework.Assets;
using BluePrinceFramework.Interaction;
using BluePrinceFramework.Player;
using BluePrinceRooms;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using Il2CppHutongGames.PlayMaker.Actions;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    public sealed partial class ReddingtonZoneController : IExpansionModule
    {
        // ====================================================================
        // Reddington Market Square Interactive Shops (Native Base-Game UI)
        //   1. Produce Stall    (East Stall,  +5.05, Z=+8.80) -> Permanent Daily Fruit Basket (Allowance: 5/10/15)
        //   2. Locksmith        (West Shop,   -6.10, Z=+11.72) -> Permanent Daily Envelope Keys (Allowance: 10/20/30)
        //   3. Rainy Day Curios (East Giftshop, +6.50, Z=+0.95..+3.40) -> Secret Rain-Only Store (Gold)
        //
        // Uses a clean cloned `/UI OVERLAY CAM/Commissary Menu` + `Giftshop Menu` + `Locksmith Menu`
        // wooden-plank & hover-card rig with native Allowance Token iconography & balance readout
        // (zero IMGUI, zero FSM collision with Manor shops).
        // ====================================================================

        private enum ReddingtonShopId
        {
            None = 0,
            FoodStall = 1,
            CommissaryStall = 2,
            SecretRainyShop = 3
        }

        private enum ReddingtonCurrencyKind
        {
            Gold = 0,
            Allowance = 1
        }

        private enum ReddingtonOfferKind
        {
            FoodSteps = 0,
            Resource = 1,
            VanillaItem = 2,
            RainySnowglobePermanent = 3,
            RainyCrownRuby = 4,
            RainyTattooKit = 5,
            RainyCarbonPaper = 6,
            VanillaPrismKey = 7,
            EnvelopeFirstKey = 8,
            EnvelopeSecondKey = 9,
            EnvelopeRandomMajorKey = 10,
            BasketApple = 11,
            BasketBanana = 12,
            BasketOrange = 13
        }

        private sealed class ReddingtonShopOffer
        {
            public string DisplayName;
            public string Subtitle;
            public string Description;
            public int BasePriceGold;           // Gold or Allowance cost depending on Currency
            public ReddingtonCurrencyKind Currency = ReddingtonCurrencyKind.Gold;
            public ReddingtonOfferKind Kind;
            public int Amount;                  // Steps or Resource count
            public string ResourceName;         // "Keys", "Gems", "Dice"
            public string PickedUpPrefabName;   // Canonical sharedassets2 prefab
            public string IconPrefabName;       // Canonical sharedassets2 Blueprint icon prefab
            public string ArtResourceName;      // Optional embedded PNG for hover card
            public Color TitleTint = new Color(0.95f, 0.86f, 0.56f, 1f);
            public bool PurchasedToday;
        }

        private sealed class ClonedShopRowUi
        {
            public GameObject BoardGo;
            public GameObject CoinGo;
            public GameObject AllowanceIconGo;
            public GameObject NameGo;
            public GameObject PriceGo;
            public GameObject StampGo;
            public GameObject SelectorGo;
            public TMP_Text NameTmp;
            public TMP_Text PriceTmp;
            public TMP_Text StampTmp;
            public GameObject ColliderGo;
            public BoxCollider Collider;
            public Color BaseNameColor = Color.white;
            public Color BasePriceColor = Color.white;
            public float BaseNameFontSize = 14f;
            public bool Hovered;
        }

        private const string ShopHoverCursorKey = "Reddington.ShopHover";
        private const string ShopModalOwnerKey = "Reddington.ShopMenu";
        internal const string ShopModalOwnerKeyPublic = ShopModalOwnerKey;
        internal static bool IsShopMenuOpen =>
            _instance != null &&
            _instance._openShopId != ReddingtonShopId.None &&
            _instance._clonedShopMenuGo != null &&
            _instance._clonedShopMenuGo.activeInHierarchy;
        internal static bool IsGoldShopMenuOpen =>
            IsShopMenuOpen &&
            _instance._openShopId == ReddingtonShopId.SecretRainyShop;
        private const string TagFoodStall = "CotR_Reddington_Shop_Food";
        private const string TagCommissaryStall = "CotR_Reddington_Shop_Commissary";
        private const string TagCommissaryWindow = "CotR_Reddington_Shop_CommissaryWindow";
        private const string TagSecretShopDoor = "CotR_Reddington_Shop_SecretDoor";
        private const string TagSecretShopWindow = "CotR_Reddington_Shop_SecretWindow";
        private const string ClonedMenuName = "CotR_ReddingtonShopMenu";

        private const string ArtSnowglobeResource = "BluePrinceExpansion.Props.reddington_snowglobe_art.png";
        private const string ArtTattooKitResource = "BluePrinceExpansion.Props.giftshop_tattoo_kit.png";
        private const string ArtCarbonPaperResource = "BluePrinceExpansion.Props.giftshop_carbon_paper.png";
        private const string ArtCuriosEmblemResource = "BluePrinceExpansion.Props.reddington_curios_emblem.png";

        private static readonly Color ShopRowHoverColor = new Color(1.00f, 0.87f, 0.16f, 1.0f);
        private static readonly Color ShopRowSoldColor = new Color(0.36f, 0.53f, 0.96f, 1.0f);
        private static readonly Color ShopRowLockedColor = new Color(0.68f, 0.66f, 0.62f, 0.78f);
        private static readonly Color ShopPriceUnaffordableColor = new Color(0.88f, 0.48f, 0.46f, 0.92f);
        private static readonly Color AllowanceGoldTint = new Color(0.96f, 0.86f, 0.52f, 1.0f);

        private static readonly string[] ShoppingCoinClips =
        {
            "Shopping_Coins_1",
            "Shopping_Coins_2",
            "Shopping_Coins_3",
            "Shopping_Coins_4",
            "Shopping_Coins_5"
        };

        // Active shop UI state (Allowance shops + Rainy Day Curios)
        private readonly Dictionary<ReddingtonShopId, List<ReddingtonShopOffer>> _dailyShopOffers =
            new Dictionary<ReddingtonShopId, List<ReddingtonShopOffer>>(3);
        private bool _dailyShopStockGenerated;

        // World shop triggers (child of _zoneRoot)
        private GameObject _shopTriggersRoot;
        private GameObject _secretShopTriggerRoot;
        private BoxCollider _foodStallTriggerCol;
        private BoxCollider _commissaryStallTriggerCol;
        private BoxCollider _commissaryWindowTriggerCol;
        private BoxCollider _secretDoorTriggerCol;
        private BoxCollider _secretWindowTriggerCol;

        // Live 3D inventory shelf displays inside the Locksmith's open doorway & bay display window
        private GameObject _provisionerDisplayRoot;
        private readonly List<GameObject> _provisionerOfferDisplayGos = new List<GameObject>(4);
        private readonly List<string> _provisionerDisplayLabels = new List<string>(4);

        // Active shop UI state
        private ReddingtonShopId _openShopId = ReddingtonShopId.None;
        private int _shopOpenedFrame = -1;
        private int _hoveredShopRowIdx = -1;
#if DEBUG
        private int _debugPinnedHoverRow = -1;
        private Vector3 _debugPinnedMousePos;
#endif
        private bool _hoveredExitSign;
        private bool _shopUsingControllerFocus;
        private int _shopFocusIdx; // 0..offers.Count-1 = item rows, offers.Count = Exit Sign

        // Cloned native /UI OVERLAY CAM shop menu rig (rebuilt cleanly per day / scene)
        private Camera _shopUiCam;
        private GameObject _clonedShopMenuGo;
        private TMP_Text _shopTitleTmp;
        private TMP_Text _shopTitleShadowTmp;
        private TMP_Text _shopKickerTmp;
        private TMP_Text _shopKickerShadowTmp;
        private TMP_Text _shopSubtitleTmp;
        private GameObject _shopBasketGo;
        private GameObject _shopLockIconGo;
        private GameObject _shopCuriosEmblemGo;
        private Material _shopCuriosEmblemMat;
        private GameObject _shopAllowanceHudGo;
        private TMP_Text _shopAllowanceValueTmp;
        private TMP_Text _shopAllowanceDeltaTmp;
        private TMP_Text _shopAllowanceLabelTmp;
        private Material _shopAllowanceIconMat;
        private readonly ClonedShopRowUi[] _shopRows = new ClonedShopRowUi[5];
        private GameObject _shopExitSignGo;
        private GameObject _shopExitSelectorGo;
        private BoxCollider _shopExitCollider;
        private Vector3 _shopExitBaseScale = Vector3.one;

        // Native Kitchen bare floating food tag (cloned from Kitchen Menu/dish descriptions/Item 1 Tags/Banana Tag — ZERO box!)
        private GameObject _foodHoverTagGo;
        private TMP_Text _foodHoverTitleTmp;
        private TMP_Text _foodHoverStepsTmp;
        private Transform _foodHoverStepIconTf;
        private Vector3 _foodHoverStepIconBasePos;

        // Native Gift Shop lit showcase card (ONLY for Rainy Day Curios, with canonical Pop Up Light + 3D item / PNG art!)
        private GameObject _shopPopupGo;
        private Light _shopPopupLight;
        private Light _shopPopup3DKeyLight;
        private TMP_Text _shopPopupTitleTmp;
        private TMP_Text _shopPopupSubTmp;
        private TMP_Text _shopPopupBodyTmp;
        private float _shopPopupBodyBaseFontSize = 6.0f;
        private GameObject _shopPopupOwnedGo;
        private TMP_Text _shopPopupOwnedTmp;
        private MeshRenderer _shopPopupArtRenderer;
        private Material _shopPopupArtMat;
        private Transform _shopPopup3DHolder;
        private Transform _activeShop3DPreviewPivot;
        private readonly Dictionary<string, Transform> _shop3DPreviewCache = new Dictionary<string, Transform>(StringComparer.OrdinalIgnoreCase);
        private static Texture2D _redShopSnowglobeTex;
        private static Texture2D _redShopTattooKitTex;
        private static Texture2D _redShopCarbonPaperTex;
        private static Texture2D _redShopCuriosEmblemTex;
        private static GameObject _cachedPrismKeyIconPrefab;

        // ====================================================================
        // Lifecycle & Cleanup Hooks (Called from Core & SceneBuilder)
        // ====================================================================

        private void ResetReddingtonShopsForNewDay()
        {
            CloseReddingtonShopMenu(silent: true);
            NativeBlueprintUi.SetWorldHoverCursor(ShopHoverCursorKey, false);

            _dailyShopOffers.Clear();
            _dailyShopStockGenerated = false;
            _shopTriggersRoot = null;
            _secretShopTriggerRoot = null;
            _foodStallTriggerCol = null;
            _commissaryStallTriggerCol = null;
            _commissaryWindowTriggerCol = null;
            _secretDoorTriggerCol = null;
            _secretWindowTriggerCol = null;
            _provisionerDisplayRoot = null;
            _provisionerOfferDisplayGos.Clear();
            _provisionerDisplayLabels.Clear();

            DestroyClonedShopMenu();
        }

        private void OnLeavingReddingtonShopsCleanup()
        {
            CloseReddingtonShopMenu(silent: true);
            NativeBlueprintUi.SetWorldHoverCursor(ShopHoverCursorKey, false);
        }

        private void DestroyClonedShopMenu()
        {
            if (_clonedShopMenuGo != null)
            {
                Object.Destroy(_clonedShopMenuGo);
                _clonedShopMenuGo = null;
            }
            _shopUiCam = null;
            _shopTitleTmp = null;
            _shopTitleShadowTmp = null;
            _shopKickerTmp = null;
            _shopKickerShadowTmp = null;
            _shopSubtitleTmp = null;
            _shopBasketGo = null;
            _shopLockIconGo = null;
            _shopCuriosEmblemGo = null;
            _shopAllowanceHudGo = null;
            _shopAllowanceValueTmp = null;
            _shopAllowanceDeltaTmp = null;
            _shopAllowanceLabelTmp = null;
            _shopExitSignGo = null;
            _shopExitSelectorGo = null;
            _shopExitCollider = null;
            _foodHoverTagGo = null;
            _foodHoverTitleTmp = null;
            _foodHoverStepsTmp = null;
            _foodHoverStepIconTf = null;
            _shopPopupGo = null;
            _shopPopupLight = null;
            _shopPopup3DKeyLight = null;
            _shopPopupTitleTmp = null;
            _shopPopupSubTmp = null;
            _shopPopupBodyTmp = null;
            _shopPopupOwnedGo = null;
            _shopPopupOwnedTmp = null;
            _shopPopupArtRenderer = null;
            _shopPopup3DHolder = null;
            _activeShop3DPreviewPivot = null;
            _shop3DPreviewCache.Clear();
            for (int i = 0; i < _shopRows.Length; i++)
                _shopRows[i] = null;
        }

        // ====================================================================
        // 1. World Stall Trigger Colliders (Layer 10, Zero-Alloc Raycast)
        // ====================================================================

        private void BuildReddingtonShopTriggers(Transform zoneRoot)
        {
            if (zoneRoot == null) return;

            _shopTriggersRoot = new GameObject("Reddington_ShopTriggers");
            _shopTriggersRoot.transform.SetParent(zoneRoot, false);

            // 1. East Produce & Bakery Stall (wooden counter with apples, oranges, baguettes & hanging balance scale)
            _foodStallTriggerCol = CreateShopTriggerCollider(
                _shopTriggersRoot.transform,
                TagFoodStall,
                new Vector3(+5.05f, 1.15f, +8.80f),
                new Vector3(1.85f, 2.25f, 3.40f));
            RegisterShopTrigger(_foodStallTriggerCol, ReddingtonShopId.FoodStall);

            // 2. West Provisioner / General Store (open paneled doorway + projecting multi-pane bay display window!)
            _commissaryStallTriggerCol = CreateShopTriggerCollider(
                _shopTriggersRoot.transform,
                TagCommissaryStall,
                new Vector3(-6.60f, 1.35f, +10.75f),
                new Vector3(1.40f, 2.50f, 1.45f));
            RegisterShopTrigger(_commissaryStallTriggerCol, ReddingtonShopId.CommissaryStall);

            _commissaryWindowTriggerCol = CreateShopTriggerCollider(
                _shopTriggersRoot.transform,
                TagCommissaryWindow,
                new Vector3(-6.28f, 1.45f, +12.55f),
                new Vector3(1.25f, 2.25f, 2.05f));
            RegisterShopTrigger(_commissaryWindowTriggerCol, ReddingtonShopId.CommissaryStall);

            // 3. East Secret Rainy Store (Reddington Gift Shop under wrought-iron umbrella & 3 golden raindrops sign)
            //    Strictly active ONLY when raining (_isRainCached == true)!
            _secretShopTriggerRoot = new GameObject("Reddington_SecretShopTriggers");
            _secretShopTriggerRoot.transform.SetParent(_shopTriggersRoot.transform, false);

            _secretDoorTriggerCol = CreateShopTriggerCollider(
                _secretShopTriggerRoot.transform,
                TagSecretShopDoor,
                new Vector3(+6.55f, 1.35f, +0.95f),
                new Vector3(1.55f, 2.50f, 1.95f));
            RegisterShopTrigger(_secretDoorTriggerCol, ReddingtonShopId.SecretRainyShop, requireRain: true);

            _secretWindowTriggerCol = CreateShopTriggerCollider(
                _secretShopTriggerRoot.transform,
                TagSecretShopWindow,
                new Vector3(+6.25f, 1.45f, +3.40f),
                new Vector3(1.30f, 2.25f, 2.55f));
            RegisterShopTrigger(_secretWindowTriggerCol, ReddingtonShopId.SecretRainyShop, requireRain: true);

            _secretShopTriggerRoot.SetActive(_isRainCached);
        }

        private void RegisterShopTrigger(Collider col, ReddingtonShopId shopId, bool requireRain = false)
        {
            if (col == null) return;
            BluePrinceFramework.Interaction.WorldInteractionService.Instance.Register(
                new BluePrinceFramework.Interaction.DelegateWorldInteractable(
                    col,
                    maxDistance: 4.4f,
                    onClick: () => OpenReddingtonShopMenu(shopId),
                    canInteract: () => _shopTriggersRoot != null && _shopTriggersRoot.activeInHierarchy && (!requireRain || _isRainCached),
                    allowKeyE: true,
                    priority: 1,
                    occlusionTolerance: 0.12f,
                    ignoreEnclosingSolid: true));
        }

        private static BoxCollider CreateShopTriggerCollider(Transform parent, string name, Vector3 localPos, Vector3 size)
        {
            var go = new GameObject(name);
            go.layer = 10; // Clickable interaction layer
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            var bc = go.AddComponent<BoxCollider>();
            bc.size = size;
            bc.isTrigger = true;
            return bc;
        }

        private void SyncSecretShopTriggerWeather(bool isRain)
        {
            if (_secretShopTriggerRoot != null && _secretShopTriggerRoot.activeSelf != isRain)
                _secretShopTriggerRoot.SetActive(isRain);

            if (!isRain && _openShopId == ReddingtonShopId.SecretRainyShop)
                CloseReddingtonShopMenu(silent: true);
        }

        private void UpdateReddingtonShopTriggers()
        {
            // World hover & click/E interactions for Market Square shops and Bench Newspaper are handled
            // by the shared zero-alloc WorldInteractionService pass.
        }

        // ====================================================================
        // 2. Daily Deterministic Stock Generation
        // ====================================================================

        private void EnsureDailyShopStockGenerated()
        {
            if (_dailyShopStockGenerated && _dailyShopOffers.Count >= 3)
                return;

            _dailyShopStockGenerated = true;
            _dailyShopOffers.Clear();

            int day = Math.Max(1, GameBridge.Day());
            int slot = Math.Max(1, GameBridge.SaveSlot());
            int seed = unchecked(day * 7919 + slot * 104729 + 31337);
            var rng = new System.Random(seed);

            // 1. Produce Stall (Permanent Daily Entrance Hall Fruit Basket Deliveries — Paid in Allowance!)
            //    Ordered by step value: Apple (+2 Steps) = 5, Banana (+3 Steps) = 10, Orange (+5 Steps) = 15 Allowance.
            var foodList = new List<ReddingtonShopOffer>(3)
            {
                new ReddingtonShopOffer
                {
                    DisplayName = "APPLE",
                    BasePriceGold = 5,
                    Currency = ReddingtonCurrencyKind.Allowance,
                    Kind = ReddingtonOfferKind.BasketApple,
                    Amount = 2,
                    PickedUpPrefabName = "APPLE",
                    Subtitle = "A permanent addition\nto THE ENTRANCE HALL",
                    Description = "Trade <color=#F7DC76>5 Allowance</color> for a fresh\nApple delivered each morning.\n<color=#8FD4A4>(+2 Steps)</color>",
                    TitleTint = new Color(0.96f, 0.48f, 0.44f, 1f)
                },
                new ReddingtonShopOffer
                {
                    DisplayName = "BANANA",
                    BasePriceGold = 10,
                    Currency = ReddingtonCurrencyKind.Allowance,
                    Kind = ReddingtonOfferKind.BasketBanana,
                    Amount = 3,
                    PickedUpPrefabName = "BANANA",
                    Subtitle = "A permanent addition\nto THE ENTRANCE HALL",
                    Description = "Trade <color=#F7DC76>10 Allowance</color> for a ripe\nBanana delivered each morning.\n<color=#8FD4A4>(+3 Steps)</color>",
                    TitleTint = new Color(0.98f, 0.88f, 0.44f, 1f)
                },
                new ReddingtonShopOffer
                {
                    DisplayName = "ORANGE",
                    BasePriceGold = 15,
                    Currency = ReddingtonCurrencyKind.Allowance,
                    Kind = ReddingtonOfferKind.BasketOrange,
                    Amount = 5,
                    PickedUpPrefabName = "ORANGE",
                    Subtitle = "A permanent addition\nto THE ENTRANCE HALL",
                    Description = "Trade <color=#F7DC76>15 Allowance</color> for a sweet\nOrange delivered each morning.\n<color=#8FD4A4>(+5 Steps)</color>",
                    TitleTint = new Color(0.98f, 0.68f, 0.34f, 1f)
                }
            };
            _dailyShopOffers[ReddingtonShopId.FoodStall] = foodList;

            // 2. Locksmith / Key Shop (Permanent Daily Entrance Hall Allowance Envelope Keys — Paid in Allowance!)
            //    10 Allowance = First Key, 20 Allowance = Second Key, 30 Allowance = Random Major Key.
            var commList = new List<ReddingtonShopOffer>(3)
            {
                new ReddingtonShopOffer
                {
                    DisplayName = "FIRST KEY",
                    BasePriceGold = 10,
                    Currency = ReddingtonCurrencyKind.Allowance,
                    Kind = ReddingtonOfferKind.EnvelopeFirstKey,
                    Amount = 1,
                    PickedUpPrefabName = "KEY A",
                    Subtitle = "A permanent addition\nto THE ENTRANCE HALL",
                    Description = "Trade <color=#F7DC76>10 Allowance</color> to have a\n<color=#F7DC76>Brass Key</color> sealed inside your\ndaily Entrance Hall envelope.",
                    TitleTint = new Color(0.96f, 0.84f, 0.48f, 1f)
                },
                new ReddingtonShopOffer
                {
                    DisplayName = "SECOND KEY",
                    BasePriceGold = 20,
                    Currency = ReddingtonCurrencyKind.Allowance,
                    Kind = ReddingtonOfferKind.EnvelopeSecondKey,
                    Amount = 1,
                    PickedUpPrefabName = "KEY B",
                    Subtitle = "A permanent addition\nto THE ENTRANCE HALL",
                    Description = "Trade <color=#F7DC76>20 Allowance</color> to have a\n<color=#F7DC76>Second Key</color> sealed inside your\ndaily Entrance Hall envelope.",
                    TitleTint = new Color(0.96f, 0.84f, 0.48f, 1f)
                },
                new ReddingtonShopOffer
                {
                    DisplayName = "RANDOM MAJOR KEY",
                    BasePriceGold = 30,
                    Currency = ReddingtonCurrencyKind.Allowance,
                    Kind = ReddingtonOfferKind.EnvelopeRandomMajorKey,
                    Amount = 1,
                    PickedUpPrefabName = "PRISM KEY",
                    Subtitle = "A permanent addition\nto THE ENTRANCE HALL",
                    Description = "Trade <color=#F7DC76>30 Allowance</color> for a random\n<color=#9ED4FF>Major Key</color> delivered to the\nEntrance Hall each morning.",
                    TitleTint = new Color(0.82f, 0.92f, 1.00f, 1f)
                }
            };
            _dailyShopOffers[ReddingtonShopId.CommissaryStall] = commList;

            // 3. Secret Rainy Store (Rainy Day Curios — 4 Bespoke Reddington Curios + Dynamic Slot 5!)
            var secretList = new List<ReddingtonShopOffer>(RainyBespokeOffers.Length + 1);
            for (int i = 0; i < RainyBespokeOffers.Length; i++)
                secretList.Add(CloneOffer(RainyBespokeOffers[i]));
            secretList.Add(BuildRainySlot5Offer(day, slot));
            _dailyShopOffers[ReddingtonShopId.SecretRainyShop] = secretList;
        }

        // Canonical bespoke Rainy Day Curios offers (single source of truth for shop stock & debug inspector)
        private static readonly ReddingtonShopOffer[] RainyBespokeOffers =
        {
            new ReddingtonShopOffer
            {
                DisplayName = "REDDINGTON SNOWGLOBE",
                BasePriceGold = 45,
                Kind = ReddingtonOfferKind.RainySnowglobePermanent,
                Subtitle = "A permanent addition\nto THE ENTRANCE HALL",
                Description = "A crystal globe holding Reddington\nunder fresh snow. Shake it in the\nEntrance Hall to <color=#8FD8FF>change the weather</color>.",
                ArtResourceName = ArtSnowglobeResource,
                TitleTint = new Color(0.56f, 0.84f, 1.00f, 1f)
            },
            new ReddingtonShopOffer
            {
                DisplayName = "RESPLENDENT RED RUBY",
                BasePriceGold = 20,
                Kind = ReddingtonOfferKind.RainyCrownRuby,
                PickedUpPrefabName = "GEM CROWN RUBY",
                Subtitle = "A forgotten keepsake\nleft on consignment",
                Description = "A deep crimson stone, far too finely\nfaceted for a village curio.\n<size=4.8>(Left by a former estate groundskeeper.)</size>",
                TitleTint = new Color(0.95f, 0.36f, 0.36f, 1f)
            },
            new ReddingtonShopOffer
            {
                DisplayName = "TEMPORARY TATTOO KIT",
                BasePriceGold = 15,
                Kind = ReddingtonOfferKind.RainyTattooKit,
                Subtitle = "A one-day souvenir\nfor tomorrow's journey",
                Description = "A sheet of temporary ink bearing\nthe sigils of the Eight Realms.\nIncreases tomorrow's <color=#F7DC76>Memento limit</color>.",
                ArtResourceName = ArtTattooKitResource,
                TitleTint = new Color(0.96f, 0.84f, 0.56f, 1f)
            },
            new ReddingtonShopOffer
            {
                DisplayName = "ARCHITECT'S CARBON PAPER",
                BasePriceGold = 30,
                Kind = ReddingtonOfferKind.RainyCarbonPaper,
                Subtitle = "A rare stationer's sheet\nfor THE ROOM DIRECTORY",
                Description = "Open the <color=#8FD8FF>Room Directory</color> to\npermanently add a duplicate copy\nof one floorplan to your draft pool.",
                ArtResourceName = ArtCarbonPaperResource,
                TitleTint = new Color(0.54f, 0.78f, 1.00f, 1f)
            }
        };

        private static readonly ReddingtonShopOffer[] RainyLuxuryFallbackOffers =
        {
            new ReddingtonShopOffer { DisplayName = "CHRONOGRAPH",      BasePriceGold = 28, Kind = ReddingtonOfferKind.VanillaItem, PickedUpPrefabName = "CHRONOGRAPH",      IconPrefabName = "Chronograph Icon",      Subtitle = "A rare estate heirloom\nfrom the locked vitrine", Description = "An ornate brass timepiece.\nAllows you to <color=#F7DC76>turn back time</color>\nduring a floorplan draft.", TitleTint = new Color(0.95f, 0.84f, 0.48f, 1f) },
            new ReddingtonShopOffer { DisplayName = "MOON PENDANT",     BasePriceGold = 25, Kind = ReddingtonOfferKind.VanillaItem, PickedUpPrefabName = "MOON PENDANT",     IconPrefabName = "Moon Pendant Icon",     Subtitle = "A rare estate heirloom\nfrom the locked vitrine", Description = "A silver crescent talisman.\nPreserves <color=#9ED4FF>two random items</color>\nwhen you call it a day.", TitleTint = new Color(0.76f, 0.88f, 1.00f, 1f) },
            new ReddingtonShopOffer { DisplayName = "EMERALD BRACELET", BasePriceGold = 32, Kind = ReddingtonOfferKind.VanillaItem, PickedUpPrefabName = "EMERALD BRACELET", IconPrefabName = "Emerald Bracelet Icon", Subtitle = "A rare estate heirloom\nfrom the locked vitrine", Description = "A jeweled cuff gleaming in rainlight.\nRooms drafted today\n<color=#8FD4A4>cost no Gems</color>.", TitleTint = new Color(0.56f, 0.92f, 0.68f, 1f) },
            new ReddingtonShopOffer { DisplayName = "ORNATE COMPASS",   BasePriceGold = 24, Kind = ReddingtonOfferKind.VanillaItem, PickedUpPrefabName = "ORNATE COMPASS",   IconPrefabName = "Ornate Compass Icon",   Subtitle = "A rare estate heirloom\nfrom the locked vitrine", Description = "An engraved gilt compass.\nAllows you to <color=#F7DC76>rotate floorplans</color>\nwhile drafting.", TitleTint = new Color(0.95f, 0.84f, 0.48f, 1f) },
            new ReddingtonShopOffer { DisplayName = "MASTER KEY",       BasePriceGold = 30, Kind = ReddingtonOfferKind.VanillaItem, PickedUpPrefabName = "MASTER KEY",       IconPrefabName = "Master Key Icon",       Subtitle = "A rare estate heirloom\nfrom the locked vitrine", Description = "A gilded skeleton key on velvet.\nUnlocks any <color=#F7DC76>standard locked door</color>\nin the manor.", TitleTint = new Color(0.95f, 0.84f, 0.48f, 1f) }
        };

        private static ReddingtonShopOffer CreatePrismKeyOffer()
        {
            return new ReddingtonShopOffer
            {
                DisplayName = "PRISM KEY",
                BasePriceGold = 16,
                Kind = ReddingtonOfferKind.VanillaPrismKey,
                PickedUpPrefabName = "PRISM KEY",
                Subtitle = "A refractive skeleton key\nfor locked Estate doors",
                Description = "A faceted crystal skeleton key.\nUnlocks a door and drafts rooms\nmatching the <color=#9ED4FF>current room's color</color>.",
                TitleTint = new Color(0.84f, 0.92f, 1.00f, 1f)
            };
        }

        private static ReddingtonShopOffer CreateTelescopeOffer()
        {
            return new ReddingtonShopOffer
            {
                DisplayName = "TELESCOPE",
                BasePriceGold = 18,
                Kind = ReddingtonOfferKind.VanillaItem,
                PickedUpPrefabName = "TELESCOPE",
                IconPrefabName = "Telescope Icon",
                Subtitle = "A brass spyglass\nfrom the curio window",
                Description = "A collapsible brass spyglass.\nPeer through it in the <color=#F7DC76>Observatory</color>\nor <color=#F7DC76>Planetarium</color> to inspect the stars.",
                TitleTint = new Color(0.95f, 0.84f, 0.48f, 1f)
            };
        }

        /// <summary>
        /// Slot 5 of Rainy Day Curios: Prism Key or Telescope (preferring whichever is not already in the
        /// player's inventory; if BOTH are already owned, falls back to a deterministic random luxury item).
        /// </summary>
        private static ReddingtonShopOffer BuildRainySlot5Offer(int day, int slot)
        {
            bool hasPrism = PlayerInventoryService.HasItem("PRISM KEY");
            bool hasTelescope = PlayerInventoryService.HasItem("TELESCOPE");
            var rng = new System.Random(unchecked(day * 13159 + slot * 65537 + 90210));

            if (!hasPrism && !hasTelescope)
                return rng.Next(2) == 0 ? CreatePrismKeyOffer() : CreateTelescopeOffer();
            if (!hasPrism)
                return CreatePrismKeyOffer();
            if (!hasTelescope)
                return CreateTelescopeOffer();

            // Both Prism Key and Telescope already owned -> pick a deterministic unowned luxury item
            var unowned = new List<ReddingtonShopOffer>(RainyLuxuryFallbackOffers.Length);
            for (int i = 0; i < RainyLuxuryFallbackOffers.Length; i++)
            {
                if (!PlayerInventoryService.HasItem(RainyLuxuryFallbackOffers[i].PickedUpPrefabName))
                    unowned.Add(RainyLuxuryFallbackOffers[i]);
            }
            var pool = unowned.Count > 0 ? unowned : new List<ReddingtonShopOffer>(RainyLuxuryFallbackOffers);
            return CloneOffer(pool[rng.Next(pool.Count)]);
        }

        private void RefreshRainySlot5IfUnpurchased()
        {
            if (!_dailyShopOffers.TryGetValue(ReddingtonShopId.SecretRainyShop, out var offers) || offers == null || offers.Count < 5)
                return;
            if (offers[4].PurchasedToday) return;

            // If the player picked up Prism Key or Telescope since stock was generated, swap Slot 5 seamlessly
            bool curOwned = IsOfferAlreadyOwned(offers[4]);
            if (curOwned)
            {
                offers[4] = BuildRainySlot5Offer(Math.Max(1, GameBridge.Day()), Math.Max(1, GameBridge.SaveSlot()));
            }
        }

        private static ReddingtonShopOffer CloneOffer(ReddingtonShopOffer src)
        {
            return new ReddingtonShopOffer
            {
                DisplayName = src.DisplayName,
                Subtitle = src.Subtitle,
                Description = src.Description,
                BasePriceGold = src.BasePriceGold,
                Currency = src.Currency,
                Kind = src.Kind,
                Amount = src.Amount,
                ResourceName = src.ResourceName,
                PickedUpPrefabName = src.PickedUpPrefabName,
                IconPrefabName = src.IconPrefabName,
                ArtResourceName = src.ArtResourceName,
                TitleTint = src.TitleTint,
                PurchasedToday = false
            };
        }

#if DEBUG
        private void RegisterReddingtonShopDebugEntries()
        {
            // Reads directly from RainyBespokeOffers, CreatePrismKeyOffer, CreateTelescopeOffer, and RainyLuxuryFallbackOffers
            // (zero duplicated text — guaranteed in sync with Rainy Day Curios!).
            DebugTools.DebugInspectorRegistry.RegisterProvider(DebugTools.DebugInspectCategory.Cards, list =>
            {
                var allOffers = new List<ReddingtonShopOffer>(RainyBespokeOffers.Length + RainyLuxuryFallbackOffers.Length + 2);
                for (int i = 0; i < RainyBespokeOffers.Length; i++)
                    allOffers.Add(RainyBespokeOffers[i]);
                allOffers.Add(CreatePrismKeyOffer());
                allOffers.Add(CreateTelescopeOffer());
                for (int i = 0; i < RainyLuxuryFallbackOffers.Length; i++)
                    allOffers.Add(RainyLuxuryFallbackOffers[i]);

                for (int i = 0; i < allOffers.Count; i++)
                {
                    var offer = allOffers[i];
                    if (offer == null) continue;
                    var captured = offer;
                    list.Add(new DebugTools.DebugInspectEntry
                    {
                        Category = DebugTools.DebugInspectCategory.Cards,
                        ViewerKind = DebugTools.DebugViewerKind.BlueprintModal,
                        Label = "[Shop] " + captured.DisplayName,
                        File = "ReddingtonZoneController.Shops.cs",
                        Method = i < RainyBespokeOffers.Length ? "RainyBespokeOffers" : (i < RainyBespokeOffers.Length + 2 ? "BuildRainySlot5Offer" : "RainyLuxuryFallbackOffers"),
                        DedupeKey = "ReddingtonShop::" + captured.DisplayName,
                        Open = () => DebugTools.DebugInspectorRegistry.ShowCardOverlay(
                            artResourceName: captured.ArtResourceName,
                            eyebrow: captured.Subtitle ?? "RAINY DAY CURIOS",
                            title: captured.DisplayName,
                            line1: $"RAINY DAY CURIOS  •  {captured.BasePriceGold} GOLD",
                            line2: "",
                            body: captured.Description ?? "")
                    });
                }
            }, order: 300, providerKey: "ReddingtonZoneController.Shops");
        }
#endif

        // ====================================================================
        // 3. Native Cloned Commissary / Giftshop UI Builder (`/UI OVERLAY CAM`)
        // ====================================================================

        private bool EnsureClonedShopMenuBuilt()
        {
            if (_clonedShopMenuGo != null && _shopUiCam != null)
                return true;

            var uiOverlayGo = GameObject.Find("/UI OVERLAY CAM");
            if (uiOverlayGo == null) return false;
            _shopUiCam = uiOverlayGo.GetComponent<Camera>();
            if (_shopUiCam == null) return false;

            var old = uiOverlayGo.transform.Find(ClonedMenuName);
            if (old != null) Object.Destroy(old.gameObject);

            Transform commissaryTf = uiOverlayGo.transform.Find("Commissary Menu");
            Transform giftshopTf = uiOverlayGo.transform.Find("Giftshop Menu");
            if (commissaryTf == null || giftshopTf == null)
            {
                ExpansionCore.Log.Warning("[Reddington.Shops] Missing vanilla Commissary Menu or Giftshop Menu under /UI OVERLAY CAM.");
                return false;
            }

            try
            {
                var root = Object.Instantiate(commissaryTf.gameObject, uiOverlayGo.transform, false);
                root.name = ClonedMenuName;
                // Canonical level2 transform of Commissary Menu (never inherit mutated state!)
                root.transform.localPosition = new Vector3(-8.6168f, -0.7555f, 10.1022f);
                root.transform.localRotation = Quaternion.identity;
                root.transform.localScale = Vector3.one;
                root.SetActive(false);

                // Strip ALL vanilla PlayMakerFSMs and helper MonoBehaviours (preserving TMP_Text!)
                StripShopCloneBehaviours(root);

                // Remove Commissary-only clutter we don't want (Price Tags, Exit code, Outer Arrow, POP UPS, old OWNED tags, YellowShopUpgrades injected rows)
                DestroyChildIfPresent(root.transform, "Price Tags");
                DestroyChildIfPresent(root.transform, "Exit code");
                DestroyChildIfPresent(root.transform, "Outer Arrow");
                DestroyChildIfPresent(root.transform, "POP UPS");
                DestroyChildIfPresent(root.transform, "OWNED tags");
                DestroyChildIfPresent(root.transform, "CotR_YellowShop_MenuRow");
                DestroyChildIfPresent(root.transform, "CotR_YellowShop_SpecialRow");

                // Clean Static UI header: replace Commissary's tilted title + crooked yellow "On Sale Today"
                // with Mount Holly Gift Shop's straight 2-tier serif lockup (Kicker + Title, both with drop shadows)
                // and position each shop's emblem cleanly ABOVE the kicker with zero text collision!
                Transform staticUi = root.transform.Find("Static UI");
                if (staticUi != null)
                {
                    SetChildActive(staticUi, "SAIL SIGN", false);
                    SetChildActive(staticUi, "50% off today", false);
                    SetChildActive(staticUi, "On Sale Today", false);
                    SetChildActive(staticUi, "Commissary Title", false);
                    SetChildActive(staticUi, "Commissary Shadow", false);

                    var subTf = staticUi.Find("On Sale Today");
                    _shopSubtitleTmp = subTf != null ? subTf.GetComponent<TMP_Text>() : null;

                    // Clone Mount Holly Gift Shop's crisp straight 2-tier VersicaSerif SDF Title + Kicker + Shadows
                    Transform gsTitleSrc = giftshopTf.Find("Static UI/Title");
                    Transform gsTitleShadSrc = giftshopTf.Find("Static UI/Title Shadow");
                    Transform gsKickerSrc = giftshopTf.Find("Static UI/Title (1)");
                    Transform gsKickerShadSrc = giftshopTf.Find("Static UI/Title Shadow (1)");

                    if (gsTitleSrc != null)
                    {
                        var tClone = Object.Instantiate(gsTitleSrc.gameObject, staticUi, false);
                        tClone.name = "CotR_ReddingtonTitle";
                        StripShopCloneBehaviours(tClone);
                        tClone.SetActive(true);
                        _shopTitleTmp = tClone.GetComponent<TMP_Text>();
                        ConfigureCenteredHeaderTmp(_shopTitleTmp, new Vector3(0.73f, 3.68f, 1.38f), new Vector3(0.4141f, 0.4886f, 0.6891f), Color.white, 16.5f);
                    }
                    if (gsTitleShadSrc != null)
                    {
                        var tsClone = Object.Instantiate(gsTitleShadSrc.gameObject, staticUi, false);
                        tsClone.name = "CotR_ReddingtonTitleShadow";
                        StripShopCloneBehaviours(tsClone);
                        tsClone.SetActive(true);
                        _shopTitleShadowTmp = tsClone.GetComponent<TMP_Text>();
                        ConfigureCenteredHeaderTmp(_shopTitleShadowTmp, new Vector3(0.79f, 3.62f, 1.40f), new Vector3(0.4141f, 0.4886f, 0.6891f), new Color(0.05f, 0.05f, 0.05f, 0.90f), 16.5f);
                    }
                    if (gsKickerSrc != null)
                    {
                        var kClone = Object.Instantiate(gsKickerSrc.gameObject, staticUi, false);
                        kClone.name = "CotR_ReddingtonKicker";
                        StripShopCloneBehaviours(kClone);
                        kClone.SetActive(true);
                        _shopKickerTmp = kClone.GetComponent<TMP_Text>();
                        ConfigureCenteredHeaderTmp(_shopKickerTmp, new Vector3(0.73f, 4.46f, 1.38f), new Vector3(0.4141f, 0.4014f, 0.6891f), AllowanceGoldTint, 8.2f);
                    }
                    if (gsKickerShadSrc != null)
                    {
                        var ksClone = Object.Instantiate(gsKickerShadSrc.gameObject, staticUi, false);
                        ksClone.name = "CotR_ReddingtonKickerShadow";
                        StripShopCloneBehaviours(ksClone);
                        ksClone.SetActive(true);
                        _shopKickerShadowTmp = ksClone.GetComponent<TMP_Text>();
                        ConfigureCenteredHeaderTmp(_shopKickerShadowTmp, new Vector3(0.77f, 4.42f, 1.40f), new Vector3(0.4141f, 0.4014f, 0.6891f), new Color(0.05f, 0.05f, 0.05f, 0.90f), 8.2f);
                    }

                    // Lift Produce Stall Basket cleanly ABOVE the 2-tier header (zero overlap!)
                    var basketTf = staticUi.Find("Basket");
                    if (basketTf != null)
                    {
                        basketTf.localPosition = new Vector3(-1.47f, 7.12f, 4.5771f);
                        basketTf.localScale = new Vector3(0.84f, 1.26f, 0.98f);
                        ForceEnableRenderersOpaque(basketTf.gameObject);
                        basketTf.gameObject.SetActive(false);
                        _shopBasketGo = basketTf.gameObject;
                    }

                    // Remove Commissary's 4 unindexed Coins so we place 5 clean indexed Coins + Allowance icons + 5 uniform Boards!
                    for (int i = staticUi.childCount - 1; i >= 0; i--)
                    {
                        var ch = staticUi.GetChild(i);
                        if (ch != null && ch.name.StartsWith("Coin", StringComparison.OrdinalIgnoreCase))
                            Object.Destroy(ch.gameObject);
                    }

                    // Clone vanilla Locksmith Menu's Lock Icon and seat cleanly ABOVE the 2-tier header (zero overlap!)
                    Transform lockSrc = uiOverlayGo.transform.Find("Locksmith Menu/Static UI/Lock Icon");
                    if (lockSrc != null)
                    {
                        var lockClone = Object.Instantiate(lockSrc.gameObject, staticUi, false);
                        lockClone.name = "CotR_ReddingtonLockIcon";
                        StripShopCloneBehaviours(lockClone);
                        lockClone.transform.localPosition = new Vector3(-1.47f, 7.15f, 4.5771f);
                        lockClone.transform.localRotation = lockSrc.localRotation;
                        lockClone.transform.localScale = lockSrc.localScale * 0.62f;
                        ForceEnableRenderersOpaque(lockClone);
                        lockClone.SetActive(false);
                        _shopLockIconGo = lockClone;
                    }

                    // Build hand-inked Umbrella & Raindrops header emblem for Rainy Day Curios (matches Basket/Lock height)
                    BuildCuriosHeaderEmblem(staticUi);
                }

                // Resolve vanilla Blueprint `alloance icon` template for Allowance shop row icons & balance readout
                Transform allowanceIconTemplate = uiOverlayGo.transform.Find("MENU/Blue Print /Standard Items/Just Allowance/alloance icon");
                if (allowanceIconTemplate != null && _shopAllowanceIconMat == null)
                {
                    var srcMr = allowanceIconTemplate.GetComponent<MeshRenderer>();
                    if (srcMr != null && srcMr.sharedMaterial != null)
                    {
                        _shopAllowanceIconMat = new Material(srcMr.sharedMaterial)
                        {
                            name = "CotR_ReddingtonAllowanceIconMat",
                            hideFlags = HideFlags.DontUnloadUnusedAsset,
                            color = AllowanceGoldTint
                        };
                    }
                }

                // Collect canonical 5 wooden planks, 5 coins, 5 names, 5 prices, 5 stamps, 5 colliders
                Transform pricesRoot = root.transform.Find("Prices and Item Names");
                Transform collidersRoot = root.transform.Find("Colliders");

                // Exact uniform Board Y positions & Giftshop-verified Coin positions (flush right edge across all 5 planks!)
                float[] boardRowY = { 3.1922f, 2.00f, 0.81f, -0.39f, -1.58f };
                Vector3[] coinPositions =
                {
                    new Vector3(-4.4752f,  3.1267f, 5.4143f),
                    new Vector3(-4.4664f,  1.9587f, 5.4199f),
                    new Vector3(-4.4501f,  0.7708f, 5.3949f),
                    new Vector3(-4.4400f, -0.3800f, 5.4400f),
                    new Vector3(-4.4130f, -1.5500f, 5.3949f)
                };
                string[] ownedTagSrcNames =
                {
                    "OWNED tags/OWNED SLOT 1",
                    "OWNED tags/OWNED SLOT 2",
                    "OWNED tags/OWNED SLOT 3",
                    "OWNED tags/OWNED SLOT 4",
                    "OWNED tags/OWNED SLOT 6"
                };
                Transform coinTemplate = giftshopTf.Find("Static UI/Coin");
                Transform uniformBoardTemplate = giftshopTf.Find("Static UI/Board 1");

                var boardsContainer = new GameObject("Reddington_Boards");
                boardsContainer.transform.SetParent(root.transform, false);
                var stampsContainer = new GameObject("Reddington_Stamps");
                stampsContainer.transform.SetParent(root.transform, false);

                Transform item4NameSrc = pricesRoot != null ? pricesRoot.Find("Item 4 Name") : null;
                Transform item4PriceSrc = pricesRoot != null ? pricesRoot.Find("Item 4 Price") : null;
                Transform col4Src = collidersRoot != null ? collidersRoot.Find("Collider 4") : null;

                for (int i = 0; i < 5; i++)
                {
                    var row = new ClonedShopRowUi();

                    // 1. Uniform Wooden Plank Board (identical width across all 5 rows — never juts out on Row 4!)
                    if (uniformBoardTemplate != null)
                    {
                        var bClone = Object.Instantiate(uniformBoardTemplate.gameObject, boardsContainer.transform, false);
                        bClone.name = $"Board_{i + 1}";
                        bClone.SetActive(true);
                        StripShopCloneBehaviours(bClone);
                        bClone.transform.localPosition = new Vector3(-2.55f, boardRowY[i], 5.72f);
                        bClone.transform.localRotation = uniformBoardTemplate.localRotation;
                        bClone.transform.localScale = new Vector3(1.6216f, 3.9706f, 3.55f);
                        ForceEnableRenderersOpaque(bClone);
                        row.BoardGo = bClone;
                    }

                    // 2. Native Gold Coin (for Gold shops) + Native Allowance Token Icon (for Allowance shops)
                    if (coinTemplate != null)
                    {
                        var cClone = Object.Instantiate(coinTemplate.gameObject, boardsContainer.transform, false);
                        cClone.name = $"Coin_{i + 1}";
                        cClone.SetActive(true);
                        StripShopCloneBehaviours(cClone);
                        cClone.transform.localPosition = coinPositions[i];
                        cClone.transform.localRotation = coinTemplate.localRotation;
                        cClone.transform.localScale = coinTemplate.localScale;
                        ForceEnableRenderersOpaque(cClone);
                        row.CoinGo = cClone;
                    }
                    if (allowanceIconTemplate != null)
                    {
                        var aClone = Object.Instantiate(allowanceIconTemplate.gameObject, boardsContainer.transform, false);
                        aClone.name = $"AllowanceIcon_{i + 1}";
                        StripShopCloneBehaviours(aClone);
                        aClone.layer = 0;
                        // Align cleanly on the wooden plank at the exact Coin column, scaled to ~0.64m to match Coin height
                        aClone.transform.localPosition = coinPositions[i] + new Vector3(0.02f, 0.02f, -0.08f);
                        aClone.transform.localRotation = Quaternion.Euler(90f, 180f, 0f);
                        aClone.transform.localScale = new Vector3(0.185f, 0.240f, 0.185f);
                        var aMr = aClone.GetComponent<MeshRenderer>();
                        if (aMr != null && _shopAllowanceIconMat != null)
                            aMr.sharedMaterial = _shopAllowanceIconMat;
                        ForceEnableRenderersOpaque(aClone);
                        aClone.SetActive(false);
                        row.AllowanceIconGo = aClone;
                    }

                    // 3. Item Name & Price TMP (rows 1..4 native from Commissary, calibrated to Giftshop Board 1 (3)/(4) plank centers!)
                    Transform nameTf = i < 4 ? pricesRoot?.Find($"Item {i + 1} Name") : null;
                    Transform priceTf = i < 4 ? pricesRoot?.Find($"Item {i + 1} Price") : null;

                    if (i == 3)
                    {
                        // Align Row 4 text cleanly to Giftshop Menu/Static UI/Board 1 (3) (matches Giftshop Item 4 Name/Price)
                        var n4Rt = nameTf != null ? nameTf.GetComponent<RectTransform>() : null;
                        if (n4Rt != null) n4Rt.anchoredPosition = new Vector2(-4.70f, -0.07f);
                        var p4Rt = priceTf != null ? priceTf.GetComponent<RectTransform>() : null;
                        if (p4Rt != null) p4Rt.anchoredPosition = new Vector2(-16.39f, 0.46f);
                    }
                    if (i == 4 && pricesRoot != null && item4NameSrc != null && item4PriceSrc != null)
                    {
                        // Align Row 5 text cleanly to Giftshop Menu/Static UI/Board 1 (4) (matches Giftshop Item 6 Name/Price)
                        var n5 = Object.Instantiate(item4NameSrc.gameObject, pricesRoot, false);
                        n5.name = "Item 5 Name";
                        var n5Rt = n5.GetComponent<RectTransform>();
                        if (n5Rt != null) n5Rt.anchoredPosition = new Vector2(-4.70f, -0.96f);
                        n5.transform.localPosition = new Vector3(n5.transform.localPosition.x, n5.transform.localPosition.y, item4NameSrc.localPosition.z);
                        nameTf = n5.transform;

                        var p5 = Object.Instantiate(item4PriceSrc.gameObject, pricesRoot, false);
                        p5.name = "Item 5 Price";
                        var p5Rt = p5.GetComponent<RectTransform>();
                        if (p5Rt != null) p5Rt.anchoredPosition = new Vector2(-16.39f, -0.38f);
                        p5.transform.localPosition = new Vector3(p5.transform.localPosition.x, p5.transform.localPosition.y, item4PriceSrc.localPosition.z);
                        priceTf = p5.transform;
                    }

                    if (nameTf != null)
                    {
                        nameTf.gameObject.SetActive(true);
                        row.NameGo = nameTf.gameObject;
                        row.NameTmp = nameTf.GetComponent<TMP_Text>();
                        if (row.NameTmp != null)
                        {
                            ForceVisibleTmp(row.NameTmp);
                            // Match Mount Holly Gift Shop's exact non-cramped VersicaSerif 8.0pt layout (disable Commissary's tight auto-sizing box!)
                            row.NameTmp.enableAutoSizing = false;
                            row.NameTmp.enableWordWrapping = false;
                            row.NameTmp.overflowMode = TextOverflowModes.Overflow;
                            row.NameTmp.margin = new Vector4(28.368f, 0.978f, -16.83f, -3.526f);
                            row.BaseNameFontSize = 8.0f;
                            row.NameTmp.fontSize = 8.0f;
                            row.BaseNameColor = Color.white;
                            row.NameTmp.color = Color.white;
                        }
                    }

                    if (priceTf != null)
                    {
                        priceTf.gameObject.SetActive(true);
                        row.PriceGo = priceTf.gameObject;
                        row.PriceTmp = priceTf.GetComponent<TMP_Text>();
                        if (row.PriceTmp != null)
                        {
                            ForceVisibleTmp(row.PriceTmp);
                            row.BasePriceColor = Color.white;
                            row.PriceTmp.color = Color.white;
                        }
                    }

                    // 4. Native Sold Out / OWNED Stamp Tag
                    Transform stSrc = giftshopTf.Find(ownedTagSrcNames[i]);
                    if (stSrc != null)
                    {
                        var stClone = Object.Instantiate(stSrc.gameObject, stampsContainer.transform, false);
                        stClone.name = $"Stamp_{i + 1}";
                        StripShopCloneBehaviours(stClone);
                        stClone.transform.localPosition = i == 4 ? new Vector3(-0.25f, -1.55f, 0f) : stSrc.localPosition;
                        stClone.transform.localRotation = stSrc.localRotation;
                        stClone.transform.localScale = stSrc.localScale;
                        row.StampTmp = stClone.GetComponentInChildren<TMP_Text>(true);
                        if (row.StampTmp != null) ForceVisibleTmp(row.StampTmp);
                        ForceEnableRenderersOpaque(stClone);
                        stClone.SetActive(false);
                        row.StampGo = stClone;
                    }

                    // 5. Layer-10 Click Collider + Native Default_selector/sketch arrow (NEVER strip sketch arrow!)
                    Transform colTf = i < 4 ? collidersRoot?.Find($"Collider {i + 1}") : null;
                    if (i == 3 && colTf != null)
                    {
                        // Align Row 4 collider with Giftshop Board 1 (3) perspective center (matching Giftshop Menu/Collider 4 at y=-0.13)
                        colTf.localPosition = new Vector3(colTf.localPosition.x, -0.12f, colTf.localPosition.z);
                    }
                    if (i == 4 && collidersRoot != null && col4Src != null)
                    {
                        var c5 = Object.Instantiate(col4Src.gameObject, collidersRoot, false);
                        c5.name = "Collider 5";
                        // Perspective-matched to Giftshop Board 1 (4) at (y=-1.58, z=5.72) -> collider z=1.79 => y=-1.02
                        c5.transform.localPosition = new Vector3(0.2621f, -1.02f, 1.790f);
                        c5.transform.localRotation = col4Src.localRotation;
                        c5.transform.localScale = col4Src.localScale;
                        StripShopCloneBehaviours(c5);
                        colTf = c5.transform;
                    }
                    if (colTf != null)
                    {
                        colTf.gameObject.layer = 10;
                        colTf.gameObject.SetActive(true);
                        Transform selTf = colTf.Find("Default_selector");
                        if (selTf != null)
                        {
                            float selY = i == 4 ? 1.00f : selTf.localPosition.y;
                            // Nudge arrow slightly left so it never touches the Purchased/Owned ticket edge
                            selTf.localPosition = new Vector3(selTf.localPosition.x - 0.14f, selY, selTf.localPosition.z);
                            var selTmps = selTf.GetComponentsInChildren<TMP_Text>(true);
                            for (int s = 0; s < selTmps.Length; s++)
                                ForceVisibleTmp(selTmps[s]);
                            selTf.gameObject.SetActive(false);
                            row.SelectorGo = selTf.gameObject;
                        }
                        row.ColliderGo = colTf.gameObject;
                        row.Collider = colTf.GetComponent<BoxCollider>();
                        if (row.Collider != null)
                        {
                            row.Collider.enabled = true;
                            row.Collider.isTrigger = true;
                        }
                    }

                    _shopRows[i] = row;
                }

                // 6. Native Exit Sign (preserve Default_selector/sketch arrow)
                Transform exitTf = collidersRoot != null ? collidersRoot.Find("Exit Sign") : null;
                if (exitTf != null)
                {
                    exitTf.gameObject.layer = 10;
                    exitTf.gameObject.SetActive(true);
                    Transform exitSelTf = exitTf.Find("Default_selector");
                    if (exitSelTf != null)
                    {
                        var selTmps = exitSelTf.GetComponentsInChildren<TMP_Text>(true);
                        for (int s = 0; s < selTmps.Length; s++)
                            ForceVisibleTmp(selTmps[s]);
                        exitSelTf.gameObject.SetActive(false);
                        _shopExitSelectorGo = exitSelTf.gameObject;
                    }
                    ForceEnableRenderersOpaque(exitTf.gameObject);
                    _shopExitSignGo = exitTf.gameObject;
                    _shopExitBaseScale = exitTf.localScale;
                    _shopExitCollider = exitTf.GetComponent<BoxCollider>();
                    if (_shopExitCollider != null)
                    {
                        _shopExitCollider.enabled = true;
                        _shopExitCollider.isTrigger = true;
                    }
                }

                // 7. Produce Stall bare floating food hover tag (cloned from Kitchen Menu/dish descriptions/Item 1 Tags/Banana Tag — ZERO box!)
                Transform kitchenTf = uiOverlayGo.transform.Find("Kitchen Menu");
                BuildClonedFoodHoverTag(root.transform, kitchenTf);

                // 8. Lit Gift Shop showcase card (used by Rainy Day Curios AND both Allowance delivery shops!)
                BuildClonedShopHoverPopup(root.transform, giftshopTf);

                // 9. Native Left-Column Allowance Balance Bar (shown ONLY in Allowance shops, right beneath Row 3!)
                BuildClonedAllowanceBalanceHud(root.transform, uiOverlayGo.transform, giftshopTf, allowanceIconTemplate);

                _clonedShopMenuGo = root;
                ExpansionCore.DebugInfo("[Reddington.Shops] Built native cloned Commissary/Locksmith/Giftshop UI menu rig with Allowance currency support.");
                return true;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[Reddington.Shops] Failed building cloned shop menu: {ex}");
                return false;
            }
        }

        private void BuildClonedFoodHoverTag(Transform menuRoot, Transform kitchenTf)
        {
            if (menuRoot == null || kitchenTf == null) return;
            Transform bananaTagTf = kitchenTf.Find("dish descriptions/Item 1 Tags/Banana Tag");
            if (bananaTagTf == null) return;

            var clone = Object.Instantiate(bananaTagTf.gameObject, menuRoot, false);
            clone.name = "CotR_ReddingtonFoodHoverTag";
            clone.transform.localPosition = new Vector3(-0.19f, 0f, 0f);
            clone.transform.localRotation = Quaternion.identity;
            clone.transform.localScale = Vector3.one;
            StripShopCloneBehaviours(clone);

            Transform inner = clone.transform.Find("GameObject");
            if (inner != null)
            {
                inner.gameObject.SetActive(true);
                var titleTf = inner.Find("Title");
                var descTf = inner.Find("Description");
                var stepIconTf = inner.Find("Step Icon");

                _foodHoverTitleTmp = titleTf != null ? titleTf.GetComponent<TMP_Text>() : null;
                _foodHoverStepsTmp = descTf != null ? descTf.GetComponent<TMP_Text>() : null;
                _foodHoverStepIconTf = stepIconTf;

                if (_foodHoverTitleTmp != null)
                {
                    titleTf.gameObject.SetActive(true);
                    ForceVisibleTmp(_foodHoverTitleTmp);
                }
                if (_foodHoverStepsTmp != null)
                {
                    descTf.gameObject.SetActive(true);
                    ForceVisibleTmp(_foodHoverStepsTmp);
                }
                if (_foodHoverStepIconTf != null)
                {
                    _foodHoverStepIconTf.gameObject.SetActive(true);
                    _foodHoverStepIconBasePos = _foodHoverStepIconTf.localPosition;
                    ForceEnableRenderersOpaque(_foodHoverStepIconTf.gameObject);
                }
            }

            clone.SetActive(false);
            _foodHoverTagGo = clone;
        }

        private void BuildClonedShopHoverPopup(Transform menuRoot, Transform giftshopTf)
        {
            Transform templateTf = giftshopTf.Find("POP UPS/SWIM TRUNKS");
            if (templateTf == null) return;

            var clone = Object.Instantiate(templateTf.gameObject, menuRoot, false);
            clone.name = "CotR_ReddingtonShopPopup";
            clone.transform.localPosition = Vector3.zero;
            clone.transform.localRotation = Quaternion.identity;
            clone.transform.localScale = Vector3.one;
            StripShopCloneBehaviours(clone);

            DestroyChildIfPresent(clone.transform, "Swim Trunks");
            DestroyChildIfPresent(clone.transform, "Plane (2)");

            // Clone canonical vanilla Giftshop Menu/Pop Up Light (Spot, Layer 28) so Board 1 & 3D items are warmly lit
            // charcoal-slate wood — NEVER an unlit pitch-black rectangle!
            Transform lightSrc = giftshopTf.Find("Pop Up Light");
            if (lightSrc != null)
            {
                var lightClone = Object.Instantiate(lightSrc.gameObject, clone.transform, false);
                lightClone.name = "Pop Up Light";
                lightClone.transform.localPosition = new Vector3(4.98f, 1.85f, -8.22f);
                lightClone.transform.localEulerAngles = new Vector3(0f, -3.06f, 0f);
                lightClone.transform.localScale = Vector3.one;
                lightClone.SetActive(true);
                var l = lightClone.GetComponent<Light>();
                if (l != null)
                {
                    l.enabled = true;
                    l.type = LightType.Spot;
                    l.color = new Color(0.509f, 0.509f, 0.509f, 1f);
                    l.intensity = 7.0f;
                    l.range = 36.0f;
                    l.spotAngle = 111.7f;
                    l.cullingMask = 1 << 28;
                    _shopPopupLight = l;
                }
            }
            else
            {
                var lightGo = new GameObject("Pop Up Light");
                lightGo.transform.SetParent(clone.transform, false);
                lightGo.transform.localPosition = new Vector3(4.98f, 1.85f, -8.22f);
                lightGo.transform.localEulerAngles = new Vector3(0f, -3.06f, 0f);
                var l = lightGo.AddComponent<Light>();
                l.type = LightType.Spot;
                l.color = new Color(0.509f, 0.509f, 0.509f, 1f);
                l.intensity = 7.0f;
                l.range = 36.0f;
                l.spotAngle = 111.7f;
                l.cullingMask = 1 << 28;
                _shopPopupLight = l;
            }

            var boardTf = clone.transform.Find("Board 1");
            var srcBoardTf = templateTf.Find("Board 1");
            if (boardTf != null)
            {
                boardTf.gameObject.SetActive(true);
                boardTf.gameObject.layer = 28;
                boardTf.localPosition = new Vector3(12.2111f, 1.7278f, 5.72f);
                // Preserve exact canonical Quaternion from vanilla Giftshop Board 1 (Euler(0, 270, 90) — never gimbal-lock!)
                boardTf.localRotation = srcBoardTf != null ? srcBoardTf.localRotation : Quaternion.Euler(0f, 270f, 90f);
                boardTf.localScale = new Vector3(19.549f, 3.9706f, 8.2541f);
                ForceEnableRenderersOpaque(boardTf.gameObject);
            }

            var titleTf = clone.transform.Find("Item 1 Name");
            var subTf = clone.transform.Find("Item 1 Name (1)");
            var bodyTf = clone.transform.Find("Item 1 Name (2)");
            var ownedTf = clone.transform.Find("trunks OWNED");

            _shopPopupTitleTmp = titleTf != null ? titleTf.GetComponent<TMP_Text>() : null;
            _shopPopupSubTmp = subTf != null ? subTf.GetComponent<TMP_Text>() : null;
            _shopPopupBodyTmp = bodyTf != null ? bodyTf.GetComponent<TMP_Text>() : null;
            _shopPopupOwnedGo = ownedTf != null ? ownedTf.gameObject : null;
            _shopPopupOwnedTmp = ownedTf != null ? ownedTf.GetComponentInChildren<TMP_Text>(true) : null;

            if (_shopPopupTitleTmp != null)
            {
                ForceVisibleTmp(_shopPopupTitleTmp);
                var trt = _shopPopupTitleTmp.rectTransform;
                if (trt != null)
                {
                    trt.pivot = new Vector2(0.5f, 0.5f);
                    trt.localPosition = new Vector3(14.85f, 4.42f, 1.37f);
                    trt.localRotation = Quaternion.identity;
                    trt.sizeDelta = new Vector2(20.0f, 4.5f);
                }
                _shopPopupTitleTmp.margin = Vector4.zero;
                _shopPopupTitleTmp.alignment = TextAlignmentOptions.Center;
                _shopPopupTitleTmp.enableAutoSizing = false;
                _shopPopupTitleTmp.enableWordWrapping = false;
                _shopPopupTitleTmp.overflowMode = TextOverflowModes.Overflow;
            }
            if (_shopPopupSubTmp != null)
            {
                ForceVisibleTmp(_shopPopupSubTmp);
                var srt = _shopPopupSubTmp.rectTransform;
                if (srt != null)
                {
                    srt.pivot = new Vector2(0.5f, 0.5f);
                    srt.localPosition = new Vector3(14.85f, 3.08f, 1.37f);
                    srt.localRotation = Quaternion.identity;
                    srt.sizeDelta = new Vector2(20.0f, 3.8f);
                }
                _shopPopupSubTmp.margin = Vector4.zero;
                _shopPopupSubTmp.alignment = TextAlignmentOptions.Center;
                _shopPopupSubTmp.enableAutoSizing = false;
                _shopPopupSubTmp.fontSize = 7.0f;
                _shopPopupSubTmp.color = new Color(0.58f, 0.62f, 0.67f, 1.0f);
            }
            if (_shopPopupBodyTmp != null)
            {
                ForceVisibleTmp(_shopPopupBodyTmp);
                var brt = _shopPopupBodyTmp.rectTransform;
                if (brt != null)
                {
                    brt.pivot = new Vector2(0.5f, 0.5f);
                    brt.localPosition = new Vector3(14.85f, 0.68f, 1.37f);
                    brt.localRotation = Quaternion.identity;
                    brt.sizeDelta = new Vector2(20.5f, 6.5f);
                }
                _shopPopupBodyTmp.margin = Vector4.zero;
                _shopPopupBodyTmp.alignment = TextAlignmentOptions.Center;
                _shopPopupBodyTmp.enableAutoSizing = false;
                _shopPopupBodyBaseFontSize = 6.0f;
                _shopPopupBodyTmp.fontSize = _shopPopupBodyBaseFontSize;
                _shopPopupBodyTmp.color = new Color(0.84f, 0.86f, 0.89f, 1.0f);
            }

            // Left-half Layer-28 illustration quad (bold vanilla Gift Shop scale matching Swim Trunks / Mt. Holly Tee!)
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name = "CotR_ReddingtonPopupArt";
            var qCol = quad.GetComponent<Collider>();
            if (qCol != null) Object.Destroy(qCol);
            quad.layer = 28;
            quad.transform.SetParent(clone.transform, false);
            quad.transform.localPosition = new Vector3(9.10f, 1.62f, 2.44f);
            quad.transform.localRotation = Quaternion.identity;
            quad.transform.localScale = new Vector3(7.15f, 7.15f, 1f);

            var mr = quad.GetComponent<MeshRenderer>();
            if (mr != null)
            {
                if (_shopPopupArtMat == null)
                {
                    var sh = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Transparent");
                    _shopPopupArtMat = new Material(sh)
                    {
                        name = "CotR_ReddingtonShopPopupArtMat",
                        hideFlags = HideFlags.DontUnloadUnusedAsset,
                        color = Color.white
                    };
                }
                mr.sharedMaterial = _shopPopupArtMat;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;
                mr.enabled = false;
                _shopPopupArtRenderer = mr;
            }

            // Left-half Layer-28 3D preview holder (commanding vanilla Gift Shop hero scale + tight rim/key light!)
            var holder = new GameObject("CotR_ReddingtonPopup3DHolder");
            holder.layer = 28;
            holder.transform.SetParent(clone.transform, false);
            holder.transform.localPosition = new Vector3(9.05f, 1.60f, 2.35f);
            holder.transform.localRotation = Quaternion.identity;
            holder.transform.localScale = Vector3.one;
            _shopPopup3DHolder = holder.transform;

            // Dedicated tight-range Layer-28 Hero Key Spot Light illuminating 3D props (Apple, Keys, Telescope, Heirlooms)
            // without brightening Board 1 behind them (falls off completely before z = 5.72!).
            var keyLightGo = new GameObject("CotR_Reddington3DKeyLight");
            keyLightGo.layer = 28;
            keyLightGo.transform.SetParent(holder.transform, false);
            keyLightGo.transform.localPosition = new Vector3(0.95f, 1.90f, -3.05f);
            keyLightGo.transform.localRotation = Quaternion.LookRotation(new Vector3(-0.95f, -1.75f, 3.05f), Vector3.up);
            var keyLight = keyLightGo.AddComponent<Light>();
            keyLight.type = LightType.Spot;
            keyLight.color = new Color(1.00f, 0.97f, 0.92f, 1f);
            keyLight.intensity = 8.5f;
            keyLight.range = 5.2f;
            keyLight.spotAngle = 68.0f;
            keyLight.shadows = LightShadows.None;
            keyLight.cullingMask = 1 << 28;
            keyLight.enabled = false;
            _shopPopup3DKeyLight = keyLight;

            clone.SetActive(false);
            _shopPopupGo = clone;
        }

        /// <summary>
        /// Builds a clean, native Blue Prince Allowance balance plaque directly on `/UI OVERLAY CAM`,
        /// seated cleanly in the open left column directly beneath Row 3 (completely clear of the
        /// right-side showcase chalkboard, top HUD counters, and bottom-left Exit Sign!).
        /// Clones vanilla's wooden plank `Board 1`, `alloance icon`, `inventory numbers SDF` (`allowance#`),
        /// and `dArchitect SDF` (`Hover Popup/TEXT`) so it reads crisply over any Reddington backdrop.
        /// </summary>
        private void BuildClonedAllowanceBalanceHud(Transform menuRoot, Transform uiOverlayTf, Transform giftshopTf, Transform allowanceIconTemplate)
        {
            if (menuRoot == null || uiOverlayTf == null) return;

            var hudRoot = new GameObject("CotR_ReddingtonAllowanceHud");
            hudRoot.layer = 0;
            hudRoot.transform.SetParent(menuRoot, false);
            // Aligned cleanly with the left column wooden planks (Row 3 is at y=+0.77, Row 4 at y=-0.55, Row 5 at y=-1.66)
            hudRoot.transform.localPosition = new Vector3(-4.45f, -1.62f, 5.40f);
            hudRoot.transform.localRotation = Quaternion.identity;
            hudRoot.transform.localScale = Vector3.one;

            // 0. Subtle dark wooden backing plank (aligned flush with Rows 1-3 so Allowance icon sits comfortably inside!)
            Transform boardSrc = giftshopTf != null ? (giftshopTf.Find("Static UI/Board 1") ?? giftshopTf.Find("Static UI/Board 1 (4)")) : null;
            if (boardSrc != null)
            {
                var bClone = Object.Instantiate(boardSrc.gameObject, hudRoot.transform, false);
                bClone.name = "AllowanceHudBoard";
                StripShopCloneBehaviours(bClone);
                bClone.layer = 0;
                // Place directly behind the icon & numbers in local space (Board 1 has Euler(0,270,90) so local Z = screen width!)
                bClone.transform.localPosition = new Vector3(1.62f, -0.04f, 0.30f);
                bClone.transform.localRotation = boardSrc.localRotation;
                bClone.transform.localScale = new Vector3(boardSrc.localScale.x * 1.18f, boardSrc.localScale.y, 2.92f);
                ForceEnableRenderersOpaque(bClone);
                bClone.SetActive(true);
            }

            // 1. Cloned Allowance Token Icon (comfortably inside the left margin of AllowanceHudBoard!)
            if (allowanceIconTemplate != null)
            {
                var iconGo = Object.Instantiate(allowanceIconTemplate.gameObject, hudRoot.transform, false);
                iconGo.name = "AllowanceHudIcon";
                StripShopCloneBehaviours(iconGo);
                iconGo.layer = 0;
                iconGo.transform.localPosition = new Vector3(0.08f, -0.02f, -0.08f);
                iconGo.transform.localRotation = Quaternion.Euler(90f, 180f, 0f);
                iconGo.transform.localScale = new Vector3(0.22f, 0.285f, 0.22f);
                var mr = iconGo.GetComponent<MeshRenderer>();
                if (mr != null && _shopAllowanceIconMat != null)
                    mr.sharedMaterial = _shopAllowanceIconMat;
                ForceEnableRenderersOpaque(iconGo);
                iconGo.SetActive(true);
            }

            // 2. Tracked uppercase "ALLOWANCE" caption (`dArchitect SDF`, crisp & legible at 1080p!)
            Transform lblSrc = uiOverlayTf.Find("MENU/Blue Print /Standard Items/Just Allowance/Hover Popup/TEXT");
            if (lblSrc != null)
            {
                var lblGo = Object.Instantiate(lblSrc.gameObject, hudRoot.transform, false);
                lblGo.name = "AllowanceHudCaption";
                StripShopCloneBehaviours(lblGo);
                lblGo.layer = 0;
                lblGo.SetActive(true);

                var lTmp = lblGo.GetComponent<TMP_Text>();
                if (lTmp != null)
                {
                    var lrt = lTmp.rectTransform;
                    if (lrt != null)
                    {
                        lrt.pivot = new Vector2(0f, 0.5f);
                        lrt.localPosition = new Vector3(0.72f, 0.35f, -0.10f);
                        lrt.localRotation = Quaternion.identity;
                        lrt.localScale = Vector3.one * 0.35f;
                        lrt.sizeDelta = new Vector2(18.0f, 2.4f);
                    }
                    lTmp.margin = Vector4.zero;
                    lTmp.alignment = TextAlignmentOptions.MidlineLeft;
                    lTmp.enableAutoSizing = false;
                    lTmp.enableWordWrapping = false;
                    lTmp.overflowMode = TextOverflowModes.Overflow;
                    lTmp.fontSize = 11.2f;
                    lTmp.characterSpacing = 5.5f;
                    lTmp.color = AllowanceGoldTint;
                    lTmp.text = "ALLOWANCE";
                    ForceVisibleTmp(lTmp);
                    _shopAllowanceLabelTmp = lTmp;
                }
            }

            // 3. Live Allowance number (`inventory numbers SDF`, cloned from Blueprint `allowance#`)
            Transform numSrc = uiOverlayTf.Find("MENU/Blue Print /Standard Items/Just Allowance/allowance#");
            if (numSrc != null)
            {
                var numGo = Object.Instantiate(numSrc.gameObject, hudRoot.transform, false);
                numGo.name = "AllowanceHudValue";
                StripShopCloneBehaviours(numGo);
                numGo.layer = 0;
                numGo.SetActive(true);

                var tmp = numGo.GetComponent<TMP_Text>();
                if (tmp != null)
                {
                    var rt = tmp.rectTransform;
                    if (rt != null)
                    {
                        rt.pivot = new Vector2(0f, 0.5f);
                        rt.localPosition = new Vector3(0.72f, -0.20f, -0.10f);
                        rt.localRotation = Quaternion.identity;
                        rt.localScale = Vector3.one * 0.38f;
                        rt.sizeDelta = new Vector2(10.0f, 2.8f);
                    }
                    tmp.margin = Vector4.zero;
                    tmp.alignment = TextAlignmentOptions.MidlineLeft;
                    tmp.enableAutoSizing = false;
                    tmp.enableWordWrapping = false;
                    tmp.overflowMode = TextOverflowModes.Overflow;
                    tmp.fontSize = 17.5f;
                    tmp.color = Color.white;
                    tmp.text = "0";
                    ForceVisibleTmp(tmp);
                    _shopAllowanceValueTmp = tmp;
                }

                // 4. Hover deduction preview neatly beside current Allowance (e.g. "-10  (66)")
                var deltaGo = Object.Instantiate(numSrc.gameObject, hudRoot.transform, false);
                deltaGo.name = "AllowanceHudDelta";
                StripShopCloneBehaviours(deltaGo);
                deltaGo.layer = 0;
                deltaGo.SetActive(true);

                var dTmp = deltaGo.GetComponent<TMP_Text>();
                if (dTmp != null)
                {
                    var drt = dTmp.rectTransform;
                    if (drt != null)
                    {
                        drt.pivot = new Vector2(0f, 0.5f);
                        drt.localPosition = new Vector3(2.14f, -0.20f, -0.10f);
                        drt.localRotation = Quaternion.identity;
                        drt.localScale = Vector3.one * 0.31f;
                        drt.sizeDelta = new Vector2(18.0f, 2.4f);
                    }
                    dTmp.margin = Vector4.zero;
                    dTmp.alignment = TextAlignmentOptions.MidlineLeft;
                    dTmp.enableAutoSizing = false;
                    dTmp.enableWordWrapping = false;
                    dTmp.overflowMode = TextOverflowModes.Overflow;
                    dTmp.fontSize = 14.0f;
                    dTmp.color = AllowanceGoldTint;
                    dTmp.text = "";
                    ForceVisibleTmp(dTmp);
                    _shopAllowanceDeltaTmp = dTmp;
                }
            }

            hudRoot.SetActive(false);
            _shopAllowanceHudGo = hudRoot;
        }

        // ====================================================================
        // 4. Open, Populate, Hover, Purchase & Close Shop Menu
        // ====================================================================

        private void OpenReddingtonShopMenu(ReddingtonShopId shopId)
        {
            if (shopId == ReddingtonShopId.None) return;
            if (shopId == ReddingtonShopId.SecretRainyShop && !_isRainCached) return;

            EnsureDailyShopStockGenerated();
            if (!EnsureClonedShopMenuBuilt()) return;

            _openShopId = shopId;
            _shopOpenedFrame = Time.frameCount;
            _hoveredShopRowIdx = -1;
#if DEBUG
            _debugPinnedHoverRow = -1;
#endif
            _hoveredExitSign = false;
            _shopUsingControllerFocus = ExpansionInputService.IsControllerActive();
            _shopFocusIdx = 0;

            // Configure straight 2-tier Mount Holly Gift Shop style header (Kicker + Title, zero emblem overlap!)
            string kicker;
            string title;
            float titleFontSize;
            float kickerFontSize;
            Color kickerColor;
            switch (shopId)
            {
                case ReddingtonShopId.FoodStall:
                    kicker = "REDDINGTON";
                    title = "PRODUCE STALL";
                    titleFontSize = 16.5f;
                    kickerFontSize = 8.4f;
                    kickerColor = new Color(0.92f, 0.94f, 0.98f, 1.0f);
                    break;
                case ReddingtonShopId.CommissaryStall:
                    kicker = "REDDINGTON";
                    title = "LOCKSMITH";
                    titleFontSize = 19.8f;
                    kickerFontSize = 8.4f;
                    kickerColor = new Color(0.92f, 0.94f, 0.98f, 1.0f);
                    break;
                default:
                    kicker = "OPEN ONLY WHEN IT RAINS";
                    title = "RAINY DAY CURIOS";
                    titleFontSize = 14.6f;
                    kickerFontSize = 7.0f;
                    kickerColor = AllowanceGoldTint;
                    break;
            }

            if (_shopTitleTmp != null)
            {
                _shopTitleTmp.text = title;
                _shopTitleTmp.fontSize = titleFontSize;
                _shopTitleTmp.ForceMeshUpdate(true, true);
            }
            if (_shopTitleShadowTmp != null)
            {
                _shopTitleShadowTmp.text = title;
                _shopTitleShadowTmp.fontSize = titleFontSize;
                _shopTitleShadowTmp.ForceMeshUpdate(true, true);
            }
            if (_shopKickerTmp != null)
            {
                _shopKickerTmp.text = kicker;
                _shopKickerTmp.fontSize = kickerFontSize;
                _shopKickerTmp.color = kickerColor;
                _shopKickerTmp.ForceMeshUpdate(true, true);
            }
            if (_shopKickerShadowTmp != null)
            {
                _shopKickerShadowTmp.text = kicker;
                _shopKickerShadowTmp.fontSize = kickerFontSize;
                _shopKickerShadowTmp.ForceMeshUpdate(true, true);
            }
            if (_shopBasketGo != null)
                _shopBasketGo.SetActive(shopId == ReddingtonShopId.FoodStall);
            if (_shopLockIconGo != null)
                _shopLockIconGo.SetActive(shopId == ReddingtonShopId.CommissaryStall);
            if (_shopCuriosEmblemGo != null)
                _shopCuriosEmblemGo.SetActive(shopId == ReddingtonShopId.SecretRainyShop);
            if (_shopAllowanceHudGo != null)
                _shopAllowanceHudGo.SetActive(IsAllowanceShop(shopId));

            if (_foodHoverTagGo != null)
                _foodHoverTagGo.SetActive(false);
            if (_shopPopupGo != null)
                _shopPopupGo.SetActive(false);
            if (_shopExitSelectorGo != null)
                _shopExitSelectorGo.SetActive(false);
            for (int i = 0; i < _shopRows.Length; i++)
            {
                if (_shopRows[i] != null)
                {
                    _shopRows[i].Hovered = false;
                    if (_shopRows[i].SelectorGo != null)
                        _shopRows[i].SelectorGo.SetActive(false);
                }
            }
            _activeShop3DPreviewPivot = null;

            if (shopId == ReddingtonShopId.SecretRainyShop)
                RefreshRainySlot5IfUnpurchased();

            RefreshOpenShopMenuVisuals();

            _clonedShopMenuGo.SetActive(true);
            NativeBlueprintUi.SetModalOwner(ShopModalOwnerKey, true, blockTabMenu: true);
            ExpansionAudioService.PlayOneShot2D("Menu Open - Organic Paper Book Open 01 A", 0.55f, 1.05f, MixerBus.Gameplay);
            ExpansionCore.DebugInfo($"[Reddington.Shops] Opened '{title}' ({shopId}).");
        }

        private void CloseReddingtonShopMenu(bool silent = false)
        {
            bool wasOpen = _openShopId != ReddingtonShopId.None;
            _openShopId = ReddingtonShopId.None;
            _hoveredShopRowIdx = -1;
#if DEBUG
            _debugPinnedHoverRow = -1;
#endif
            _hoveredExitSign = false;
            _shopUsingControllerFocus = false;
            _shopFocusIdx = 0;
            _activeShop3DPreviewPivot = null;

            if (_foodHoverTagGo != null && _foodHoverTagGo.activeSelf)
                _foodHoverTagGo.SetActive(false);
            if (_shopPopupGo != null && _shopPopupGo.activeSelf)
                _shopPopupGo.SetActive(false);
            if (_shopAllowanceHudGo != null && _shopAllowanceHudGo.activeSelf)
                _shopAllowanceHudGo.SetActive(false);
            if (_shopExitSelectorGo != null && _shopExitSelectorGo.activeSelf)
                _shopExitSelectorGo.SetActive(false);
            for (int i = 0; i < _shopRows.Length; i++)
            {
                if (_shopRows[i] != null)
                {
                    _shopRows[i].Hovered = false;
                    if (_shopRows[i].SelectorGo != null && _shopRows[i].SelectorGo.activeSelf)
                        _shopRows[i].SelectorGo.SetActive(false);
                }
            }
            if (_shopExitSignGo != null)
                _shopExitSignGo.transform.localScale = _shopExitBaseScale;
            if (_clonedShopMenuGo != null && _clonedShopMenuGo.activeSelf)
                _clonedShopMenuGo.SetActive(false);

            NativeBlueprintUi.SetModalOwner(ShopModalOwnerKey, false);

            if (wasOpen && !silent)
                NativeItemFoundShowcase.PlaySoftClickSound();
        }

        private static bool IsAllowanceShop(ReddingtonShopId shopId)
            => shopId == ReddingtonShopId.FoodStall || shopId == ReddingtonShopId.CommissaryStall;

        private int GetEffectiveOfferPrice(ReddingtonShopOffer offer)
        {
            if (offer == null) return 0;
            int price = offer.BasePriceGold;
            if (offer.Currency == ReddingtonCurrencyKind.Gold && price >= 2 && PlayerInventoryService.HasItem("COUPON BOOK"))
                price -= 1;
            return Math.Max(1, price);
        }

        private static bool IsOfferLockedByPrerequisite(ReddingtonShopOffer offer)
        {
            if (offer == null) return false;
            return offer.Kind == ReddingtonOfferKind.EnvelopeSecondKey &&
                   ExpansionSaveState.Current.ReddingtonEnvelopeKeyTier < 1;
        }

        private static bool IsOfferAlreadyOwned(ReddingtonShopOffer offer)
        {
            if (offer == null) return false;
            switch (offer.Kind)
            {
                case ReddingtonOfferKind.VanillaItem:
                case ReddingtonOfferKind.VanillaPrismKey:
                    return !string.IsNullOrEmpty(offer.PickedUpPrefabName) &&
                           PlayerInventoryService.HasItem(offer.PickedUpPrefabName);
                case ReddingtonOfferKind.RainySnowglobePermanent:
                    return ExpansionSaveState.Current.ReddingtonSnowglobeUnlocked;
                case ReddingtonOfferKind.RainyTattooKit:
                    return ExpansionSaveState.Current.PendingTattooBonusSlot;
                case ReddingtonOfferKind.RainyCarbonPaper:
                    return ArchitectsCarbonPaper.IsHoldingToday || ArchitectsCarbonPaper.RemainingLifetimeUses <= 0;
                case ReddingtonOfferKind.EnvelopeFirstKey:
                    return ExpansionSaveState.Current.ReddingtonEnvelopeKeyTier >= 1;
                case ReddingtonOfferKind.EnvelopeSecondKey:
                    return ExpansionSaveState.Current.ReddingtonEnvelopeKeyTier >= 2;
                case ReddingtonOfferKind.EnvelopeRandomMajorKey:
                    return ExpansionSaveState.Current.ReddingtonEnvelopeMajorKeyUnlocked;
                case ReddingtonOfferKind.BasketApple:
                    return ExpansionSaveState.Current.ReddingtonBasketAppleUnlocked;
                case ReddingtonOfferKind.BasketBanana:
                    return ExpansionSaveState.Current.ReddingtonBasketBananaUnlocked;
                case ReddingtonOfferKind.BasketOrange:
                    return ExpansionSaveState.Current.ReddingtonBasketOrangeUnlocked;
                default:
                    return false;
            }
        }

        private void RefreshOpenShopMenuVisuals()
        {
            if (_openShopId == ReddingtonShopId.None) return;
            if (!_dailyShopOffers.TryGetValue(_openShopId, out var offers) || offers == null) return;

            bool isAllowanceShop = IsAllowanceShop(_openShopId);
            bool loyaltyFree = !isAllowanceShop && ArchAriesLoyaltyCard.IsFreePurchaseReady;
            int currentAllowance = isAllowanceShop ? ReddingtonDeliveriesController.GetCurrentAllowance() : 0;

            RefreshAllowanceHudVisuals(isAllowanceShop, currentAllowance, offers);

            for (int i = 0; i < _shopRows.Length; i++)
            {
                var row = _shopRows[i];
                if (row == null) continue;

                bool active = i < offers.Count;
                if (row.BoardGo != null) row.BoardGo.SetActive(active);
                if (row.NameGo != null) row.NameGo.SetActive(active);
                if (row.PriceGo != null) row.PriceGo.SetActive(active);
                if (row.ColliderGo != null) row.ColliderGo.SetActive(active);

                if (!active)
                {
                    if (row.CoinGo != null) row.CoinGo.SetActive(false);
                    if (row.AllowanceIconGo != null) row.AllowanceIconGo.SetActive(false);
                    if (row.StampGo != null) row.StampGo.SetActive(false);
                    continue;
                }

                var offer = offers[i];
                bool isAllowOffer = offer.Currency == ReddingtonCurrencyKind.Allowance;

                bool owned = IsOfferAlreadyOwned(offer);
                bool prereqLocked = !owned && IsOfferLockedByPrerequisite(offer);
                bool unavailable = offer.PurchasedToday || owned;
                int price = GetEffectiveOfferPrice(offer);
                bool unaffordable = !unavailable && !prereqLocked && isAllowOffer && currentAllowance < price;

                // Hide currency icon & price text behind Purchased/Owned ticket so no coin rim peeks out!
                if (row.CoinGo != null) row.CoinGo.SetActive(!unavailable && !isAllowOffer);
                if (row.AllowanceIconGo != null) row.AllowanceIconGo.SetActive(!unavailable && isAllowOffer);
                if (row.PriceGo != null) row.PriceGo.SetActive(!unavailable);

                if (row.NameTmp != null)
                {
                    row.NameTmp.text = offer.DisplayName;
                    FitShopRowFontSize(row);
                    row.NameTmp.color = unavailable
                        ? ShopRowSoldColor
                        : (prereqLocked
                            ? ShopRowLockedColor
                            : (row.Hovered ? ShopRowHoverColor : row.BaseNameColor));
                }
                if (row.PriceTmp != null && !unavailable)
                {
                    if (loyaltyFree)
                    {
                        row.PriceTmp.enableWordWrapping = false;
                        row.PriceTmp.overflowMode = TextOverflowModes.Overflow;
                        // Compact gold FREE label (matches Gift Shop compact price tags so it never clips off the left screen edge)
                        row.PriceTmp.text = "<size=66%><color=#F7DC76>FREE</color></size>";
                    }
                    else
                    {
                        row.PriceTmp.text = price.ToString();
                    }
                    row.PriceTmp.ForceMeshUpdate(true, true);
                    row.PriceTmp.color = prereqLocked
                        ? ShopRowLockedColor
                        : (unaffordable
                            ? ShopPriceUnaffordableColor
                            : (row.Hovered ? ShopRowHoverColor : (isAllowOffer ? AllowanceGoldTint : row.BasePriceColor)));
                }
                if (row.StampGo != null)
                {
                    row.StampGo.SetActive(unavailable);
                    if (unavailable && row.StampTmp != null)
                    {
                        bool isGiftshop = _openShopId == ReddingtonShopId.SecretRainyShop;
                        bool carbonExhausted = offer.Kind == ReddingtonOfferKind.RainyCarbonPaper &&
                                               ArchitectsCarbonPaper.RemainingLifetimeUses <= 0 &&
                                               !offer.PurchasedToday;
                        // Keep Title Case for cursive Versica SDF (matches vanilla "Purchased" — ALL-CAPS overflows the ticket!)
                        row.StampTmp.text = carbonExhausted
                            ? "Sold Out"
                            : (owned && !offer.PurchasedToday
                                ? "Owned"
                                : ((isGiftshop || isAllowOffer) ? "Purchased" : "Sold Out"));
                        row.StampTmp.ForceMeshUpdate(true, true);
                    }
                }
                if (row.SelectorGo != null && row.SelectorGo.activeSelf != row.Hovered)
                    row.SelectorGo.SetActive(row.Hovered);
                if (row.Collider != null)
                    row.Collider.enabled = true;
            }
        }

        private void RefreshAllowanceHudVisuals(bool isAllowanceShop, int currentAllowance, List<ReddingtonShopOffer> offers)
        {
            if (_shopAllowanceHudGo == null) return;
            if (_shopAllowanceHudGo.activeSelf != isAllowanceShop)
                _shopAllowanceHudGo.SetActive(isAllowanceShop);
            if (!isAllowanceShop) return;

            if (_shopAllowanceValueTmp != null)
            {
                _shopAllowanceValueTmp.text = currentAllowance.ToString();
                _shopAllowanceValueTmp.ForceMeshUpdate(true, true);
            }

            if (_shopAllowanceDeltaTmp != null)
            {
                string deltaText = "";
                Color deltaColor = AllowanceGoldTint;
                if (offers != null && _hoveredShopRowIdx >= 0 && _hoveredShopRowIdx < offers.Count)
                {
                    var hov = offers[_hoveredShopRowIdx];
                    if (hov != null && hov.Currency == ReddingtonCurrencyKind.Allowance &&
                        !hov.PurchasedToday && !IsOfferAlreadyOwned(hov) && !IsOfferLockedByPrerequisite(hov))
                    {
                        int cost = GetEffectiveOfferPrice(hov);
                        if (currentAllowance >= cost)
                        {
                            deltaText = $"-{cost}  ({currentAllowance - cost})";
                            deltaColor = AllowanceGoldTint;
                        }
                        else
                        {
                            deltaText = $"-{cost}  (NEED {cost})";
                            deltaColor = ShopPriceUnaffordableColor;
                        }
                    }
                }
                _shopAllowanceDeltaTmp.text = deltaText;
                _shopAllowanceDeltaTmp.color = deltaColor;
                _shopAllowanceDeltaTmp.ForceMeshUpdate(true, true);
            }
        }

        private void TickOpenReddingtonShopMenu()
        {
            if (_openShopId == ReddingtonShopId.None) return;

            if (_clonedShopMenuGo == null || !_clonedShopMenuGo.activeInHierarchy || _shopUiCam == null)
            {
                CloseReddingtonShopMenu(silent: true);
                return;
            }

            // Dismiss cleanly on Escape, Right-Click, or Controller B/Circle (ignoring opening frame)
            if (Time.frameCount > _shopOpenedFrame && ExpansionInputService.IsUiCancelDown())
            {
                CloseReddingtonShopMenu();
                return;
            }

            // Keep Blueprint Menu closed while shopping
            if (NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen())
            {
                CloseReddingtonShopMenu(silent: true);
                return;
            }

            if (!_dailyShopOffers.TryGetValue(_openShopId, out var offers) || offers == null)
                return;

            int totalFocusSlots = offers.Count + 1; // 0..offers.Count-1 = rows, offers.Count = Exit Sign
            if (_shopFocusIdx >= totalFocusSlots) _shopFocusIdx = 0;

            if (ExpansionInputService.DidMouseMoveThisFrame())
                _shopUsingControllerFocus = false;

            Vector2Int nav = ExpansionInputService.GetNavigationPulse(includeKeyboardArrows: true);
            if (nav.y != 0 || nav.x != 0)
            {
                _shopUsingControllerFocus = true;
                int delta = nav.y != 0 ? -nav.y : nav.x; // Down(-1) -> +1 next row; Up(+1) -> -1 prev row
                _shopFocusIdx = (_shopFocusIdx + delta + totalFocusSlots) % totalFocusSlots;
            }

            var ray = _shopUiCam.ScreenPointToRay(Input.mousePosition);
            bool mouseClicked = Time.frameCount > _shopOpenedFrame && Input.GetMouseButtonDown(0);
            bool ctrlConfirm = Time.frameCount > _shopOpenedFrame && ExpansionInputService.IsUiConfirmOrKeyboardEnterDown();

            // 1. Exit Sign hit-test (mouse or controller focus)
            bool exitHit = _shopUsingControllerFocus
                ? (_shopFocusIdx == offers.Count)
                : (_shopExitCollider != null && _shopExitCollider.enabled && _shopExitCollider.Raycast(ray, out _, 60f));
            if (exitHit != _hoveredExitSign)
            {
                _hoveredExitSign = exitHit;
                if (_shopExitSignGo != null)
                    _shopExitSignGo.transform.localScale = exitHit ? _shopExitBaseScale * 1.06f : _shopExitBaseScale;
                if (_shopExitSelectorGo != null)
                    _shopExitSelectorGo.SetActive(exitHit);
                if (exitHit)
                    NativeItemFoundShowcase.PlaySoftClickSound();
            }
            if (exitHit && (mouseClicked || (_shopUsingControllerFocus && ctrlConfirm)))
            {
                CloseReddingtonShopMenu();
                return;
            }

            // 2. Item Row 0..N-1 hit-test (respect optional debug pinned hover until mouse moves)
            int newHoverIdx = -1;
            if (!exitHit)
            {
                if (_shopUsingControllerFocus)
                {
                    if (_shopFocusIdx >= 0 && _shopFocusIdx < offers.Count)
                        newHoverIdx = _shopFocusIdx;
                }
                else
                {
                    for (int i = 0; i < offers.Count && i < _shopRows.Length; i++)
                    {
                        var row = _shopRows[i];
                        if (row?.Collider == null || !row.Collider.enabled) continue;
                        if (row.Collider.Raycast(ray, out _, 60f))
                        {
                            newHoverIdx = i;
                            break;
                        }
                    }
                }
            }

#if DEBUG
            if (_debugPinnedHoverRow >= 0)
            {
                if ((Input.mousePosition - _debugPinnedMousePos).sqrMagnitude > 2500f || newHoverIdx >= 0 || exitHit)
                    _debugPinnedHoverRow = -1;
                else
                    newHoverIdx = _debugPinnedHoverRow;
            }
#endif

            if (newHoverIdx != _hoveredShopRowIdx)
            {
                if (_hoveredShopRowIdx >= 0 && _hoveredShopRowIdx < _shopRows.Length && _shopRows[_hoveredShopRowIdx] != null)
                    _shopRows[_hoveredShopRowIdx].Hovered = false;

                _hoveredShopRowIdx = newHoverIdx;

                if (_hoveredShopRowIdx >= 0 && _hoveredShopRowIdx < _shopRows.Length && _shopRows[_hoveredShopRowIdx] != null)
                {
                    _shopRows[_hoveredShopRowIdx].Hovered = true;
                    NativeItemFoundShowcase.PlaySoftClickSound();
                }

                RefreshOpenShopMenuVisuals();
                UpdateShopHoverPopup(offers, _hoveredShopRowIdx);
            }

            // Gently rotate active 3D Gift Shop showcase preview on Layer 28 (zero allocations)
            if (_activeShop3DPreviewPivot != null && _shopPopupGo != null && _shopPopupGo.activeInHierarchy)
            {
                _activeShop3DPreviewPivot.Rotate(0f, 24f * Mathf.Min(0.05f, Time.unscaledDeltaTime), 0f, Space.Self);
            }

            if ((mouseClicked || (_shopUsingControllerFocus && ctrlConfirm)) && _hoveredShopRowIdx >= 0 && _hoveredShopRowIdx < offers.Count)
            {
                TryPurchaseShopOffer(_hoveredShopRowIdx);
            }
        }

        private void UpdateShopHoverPopup(List<ReddingtonShopOffer> offers, int rowIdx)
        {
            bool valid = rowIdx >= 0 && offers != null && rowIdx < offers.Count;

            if (!valid)
            {
                if (_foodHoverTagGo != null && _foodHoverTagGo.activeSelf) _foodHoverTagGo.SetActive(false);
                if (_shopPopupGo != null && _shopPopupGo.activeSelf) _shopPopupGo.SetActive(false);
                _activeShop3DPreviewPivot = null;
                return;
            }

            var offer = offers[rowIdx];

            // All 3 Reddington shops now use the warm lit Gift Shop showcase chalkboard + live 3D / PNG hero visual
            // so Allowance delivery terms (and Rainy Day Curios details) are unmistakably clear before purchasing!
            if (_foodHoverTagGo != null && _foodHoverTagGo.activeSelf) _foodHoverTagGo.SetActive(false);
            if (_shopPopupGo == null) return;

            bool owned = IsOfferAlreadyOwned(offer);
            bool prereqLocked = !owned && IsOfferLockedByPrerequisite(offer);
            bool unavailable = offer.PurchasedToday || owned;

            // Compute live fruit step count for Produce Stall offers (honoring live /Global Manager step values + Salt Shaker)
            string subtitleText = offer.Subtitle ?? "";
            string bodyText = offer.Description ?? "";
            if (offer.Kind == ReddingtonOfferKind.BasketApple ||
                offer.Kind == ReddingtonOfferKind.BasketBanana ||
                offer.Kind == ReddingtonOfferKind.BasketOrange)
            {
                int fruitIdx = offer.Kind == ReddingtonOfferKind.BasketApple ? 0 : (offer.Kind == ReddingtonOfferKind.BasketBanana ? 1 : 2);
                int liveSteps = ReddingtonDeliveriesController.GetVanillaFruitSteps(fruitIdx);
                subtitleText = "A permanent addition\nto THE ENTRANCE HALL";
                string fruitLabel = fruitIdx == 0 ? "fresh\nApple" : (fruitIdx == 1 ? "ripe\nBanana" : "sweet\nOrange");
                bodyText = $"Trade <color=#F7DC76>{offer.BasePriceGold} Allowance</color> for a {fruitLabel} delivered each morning.\n<color=#8FD4A4>(+{liveSteps} Steps)</color>";
            }
            else if (prereqLocked)
            {
                bodyText += "\n<size=4.8><color=#B8B8C0>(Requires First Key delivery first.)</color></size>";
            }

            if (_shopPopupTitleTmp != null)
            {
                _shopPopupTitleTmp.text = offer.DisplayName;
                _shopPopupTitleTmp.color = offer.TitleTint;
                int nameLen = offer.DisplayName != null ? offer.DisplayName.Length : 0;
                _shopPopupTitleTmp.fontSize = nameLen > 20 ? 11.8f : (nameLen > 16 ? 13.2f : (nameLen > 12 ? 15.0f : 17.5f));
                _shopPopupTitleTmp.ForceMeshUpdate(true, true);
            }
            if (_shopPopupSubTmp != null)
            {
                _shopPopupSubTmp.text = subtitleText;
                _shopPopupSubTmp.ForceMeshUpdate(true, true);
            }
            if (_shopPopupBodyTmp != null)
            {
                _shopPopupBodyTmp.fontSize = _shopPopupBodyBaseFontSize;
                _shopPopupBodyTmp.text = bodyText;
                _shopPopupBodyTmp.ForceMeshUpdate(true, true);
            }
            if (_shopPopupOwnedGo != null)
            {
                bool showBadge = unavailable || prereqLocked;
                _shopPopupOwnedGo.SetActive(showBadge);
                if (showBadge && _shopPopupOwnedTmp != null)
                {
                    bool carbonExhausted = offer.Kind == ReddingtonOfferKind.RainyCarbonPaper &&
                                           ArchitectsCarbonPaper.RemainingLifetimeUses <= 0 &&
                                           !offer.PurchasedToday;
                    _shopPopupOwnedTmp.text = prereqLocked
                        ? "LOCKED"
                        : (carbonExhausted
                            ? "SOLD OUT"
                            : (owned && !offer.PurchasedToday ? "OWNED" : "PURCHASED"));
                    _shopPopupOwnedTmp.ForceMeshUpdate(true, true);
                }
            }

            // Hero visual on left half of the lit Gift Shop board: PNG illustration OR live 3D vanilla item model!
            Texture2D artTex = ResolveShopOfferArtTexture(offer.ArtResourceName);
            bool hasArt = artTex != null;

            if (_shopPopupArtMat != null && hasArt)
            {
                _shopPopupArtMat.mainTexture = artTex;
                _shopPopupArtMat.color = Color.white;
            }
            if (_shopPopupArtRenderer != null)
                _shopPopupArtRenderer.enabled = hasArt;

            // Toggle cached 3D vanilla item preview on Layer 28 for non-PNG Rainy Day Curios items
            _activeShop3DPreviewPivot = null;
            foreach (var kv in _shop3DPreviewCache)
            {
                if (kv.Value != null && kv.Value.gameObject.activeSelf)
                    kv.Value.gameObject.SetActive(false);
            }

            bool showing3D = false;
            string previewPrefabName = offer.Kind == ReddingtonOfferKind.EnvelopeFirstKey ? "KEY B" : offer.PickedUpPrefabName;
            if (!hasArt && !string.IsNullOrEmpty(previewPrefabName))
            {
                Transform previewRoot = GetOrBuild3DShopItemPreview(previewPrefabName);
                if (previewRoot != null)
                {
                    previewRoot.gameObject.SetActive(true);
                    Transform spinTarget = previewRoot.Find("SpinPivot") ?? previewRoot;
                    GetPopup3DPreviewFraming(previewPrefabName, out _, out Quaternion initRot);
                    spinTarget.localRotation = initRot;
                    _activeShop3DPreviewPivot = spinTarget;
                    showing3D = true;
                }
            }

            if (_shopPopup3DKeyLight != null)
                _shopPopup3DKeyLight.enabled = showing3D && offer.Kind != ReddingtonOfferKind.RainyCrownRuby;
            if (_shopPopupLight != null)
                _shopPopupLight.enabled = true;
            _shopPopupGo.SetActive(true);
        }

        private Transform GetOrBuild3DShopItemPreview(string prefabName)
        {
            if (string.IsNullOrEmpty(prefabName) || _shopPopup3DHolder == null) return null;

            if (_shop3DPreviewCache.TryGetValue(prefabName, out var cached))
                return cached;

            // Resplendent Red Ruby uses the exact vanilla Safe assembly (upright Crown Ruby seated inside
            // its 4-legged golden Crown Gem Casing with its close white facet Spot Light — matching Boudoir,
            // Office, Study, Drawing Room, Bomb Shelter & Watch Tower safes 1:1).
            if (string.Equals(prefabName, "GEM CROWN RUBY", StringComparison.OrdinalIgnoreCase))
            {
                Transform safeRubyRoot = BuildSafeCrownRubyPreview();
                if (safeRubyRoot != null)
                {
                    _shop3DPreviewCache[prefabName] = safeRubyRoot;
                    return safeRubyRoot;
                }
            }

            // Showroom heirlooms (Ornate Compass, Moon Pendant, Emerald Bracelet) have empty Inventory (PickedUp) logic roots;
            // their canonical 3D hero models live right under /UI OVERLAY CAM/You Found Text/You Bought <Name>/Mag Anchor!
            GameObject sourceGo = ResolveVanilla3DPreviewSource(prefabName);
            if (sourceGo == null)
            {
                _shop3DPreviewCache[prefabName] = null;
                return null;
            }

            var pivotGo = new GameObject("Preview_" + prefabName);
            pivotGo.layer = 28;
            pivotGo.transform.SetParent(_shopPopup3DHolder, false);
            pivotGo.transform.localPosition = Vector3.zero;
            pivotGo.transform.localRotation = Quaternion.identity;
            pivotGo.transform.localScale = Vector3.one;

            var itemGo = Object.Instantiate(sourceGo);
            itemGo.name = prefabName + "_Model";
            itemGo.SetActive(true);
            itemGo.transform.position = Vector3.zero;
            itemGo.transform.rotation = Quaternion.identity;
            itemGo.transform.localScale = Vector3.one;

            // Strip all gameplay/physics/audio/UI components and colorblind tags so preview is 100% passive 3D geometry
            var fsms = itemGo.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++) if (fsms[i] != null) Object.Destroy(fsms[i]);
            var cols = itemGo.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++) if (cols[i] != null) Object.Destroy(cols[i]);
            var rbs = itemGo.GetComponentsInChildren<Rigidbody>(true);
            for (int i = 0; i < rbs.Length; i++) if (rbs[i] != null) Object.Destroy(rbs[i]);
            var auds = itemGo.GetComponentsInChildren<AudioSource>(true);
            for (int i = 0; i < auds.Length; i++) if (auds[i] != null) Object.Destroy(auds[i]);
            var lights = itemGo.GetComponentsInChildren<Light>(true);
            for (int i = 0; i < lights.Length; i++) if (lights[i] != null) Object.Destroy(lights[i]);
            var pss = itemGo.GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < pss.Length; i++) if (pss[i] != null) Object.Destroy(pss[i]);
            var mbs = itemGo.GetComponentsInChildren<MonoBehaviour>(true);
            for (int i = 0; i < mbs.Length; i++) if (mbs[i] != null) Object.Destroy(mbs[i]);

            StripColorblindChildren(itemGo.transform);
            SetLayerRecursive(itemGo.transform, 28);

            // Support BOTH MeshRenderer and SkinnedMeshRenderer (e.g. Treasure Map)
            var renderers = itemGo.GetComponentsInChildren<Renderer>(true);
            bool anyEnabled = false;
            for (int i = 0; i < renderers.Length; i++)
            {
                if (renderers[i] != null && renderers[i].gameObject.activeInHierarchy && renderers[i].enabled)
                {
                    anyEnabled = true;
                    break;
                }
            }
            if (!anyEnabled)
            {
                for (int i = 0; i < renderers.Length; i++)
                {
                    if (renderers[i] != null)
                    {
                        Transform t = renderers[i].transform;
                        while (t != null && t != itemGo.transform)
                        {
                            t.gameObject.SetActive(true);
                            t = t.parent;
                        }
                        renderers[i].enabled = true;
                    }
                }
            }

            Bounds acc = default;
            bool hasBounds = false;
            Matrix4x4 rootWorldToLocal = itemGo.transform.worldToLocalMatrix;
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                r.shadowCastingMode = ShadowCastingMode.Off;
                r.receiveShadows = false;

                // Compute deterministic mesh bounds directly (avoids Unity returning zero Renderer.bounds on
                // same-frame clones of inactive scene templates like You Bought Moon Pendant / Ornate Compass!)
                Mesh mesh = null;
                var mf = r.GetComponent<MeshFilter>();
                if (mf != null) mesh = mf.sharedMesh;
                else
                {
                    var smr = r.TryCast<SkinnedMeshRenderer>();
                    if (smr != null) mesh = smr.sharedMesh;
                }

                if (mesh != null && mesh.bounds.size.sqrMagnitude > 1e-8f)
                {
                    Matrix4x4 m = rootWorldToLocal * r.transform.localToWorldMatrix;
                    Bounds mb = mesh.bounds;
                    Vector3 c = mb.center;
                    Vector3 e = mb.extents;
                    for (int sx = -1; sx <= 1; sx += 2)
                        for (int sy = -1; sy <= 1; sy += 2)
                            for (int sz = -1; sz <= 1; sz += 2)
                            {
                                Vector3 pt = m.MultiplyPoint3x4(new Vector3(c.x + sx * e.x, c.y + sy * e.y, c.z + sz * e.z));
                                if (!hasBounds) { acc = new Bounds(pt, Vector3.zero); hasBounds = true; }
                                else acc.Encapsulate(pt);
                            }
                }
                else if (r.bounds.size.sqrMagnitude > 1e-6f)
                {
                    if (!hasBounds) { acc = r.bounds; hasBounds = true; }
                    else acc.Encapsulate(r.bounds);
                }
            }

            if (!hasBounds)
            {
                Object.Destroy(itemGo);
                Object.Destroy(pivotGo);
                _shop3DPreviewCache[prefabName] = null;
                return null;
            }

            float maxExtent = Mathf.Max(0.001f, Mathf.Max(acc.size.x, Mathf.Max(acc.size.y, acc.size.z)));
            GetPopup3DPreviewFraming(prefabName, out float targetSize, out _);
            float normScale = targetSize / maxExtent;

            itemGo.transform.SetParent(pivotGo.transform, false);
            itemGo.transform.localScale = Vector3.one * normScale;
            itemGo.transform.localRotation = Quaternion.identity;
            itemGo.transform.localPosition = -acc.center * normScale;

            pivotGo.SetActive(false);
            _shop3DPreviewCache[prefabName] = pivotGo.transform;
            return pivotGo.transform;
        }

        private Transform BuildSafeCrownRubyPreview()
        {
            GameObject casingSrc = null;
            GameObject rubyMeshSrc = null;

            var ug = ExpansionSceneCache.GetUndergroundRoot();
            Transform wtSafe = ug != null
                ? ug.transform.Find("WATCH TOWERS/_CULLABLE Watch Tower/_GAMEPLAY/Safe Content")
                : null;
            if (wtSafe != null)
            {
                Transform cTf = wtSafe.Find("Casing");
                if (cTf != null) casingSrc = cTf.gameObject;

                Transform rTf = wtSafe.Find("CROWN RUBY SPWN/GEM RUBY Standin/GEM CROWN RUBY/MESH");
                if (rTf != null) rubyMeshSrc = rTf.gameObject;
            }

            if (rubyMeshSrc == null)
            {
                var crownPrefab = PlayerInventoryService.FindVanillaPrefabByName("GEM CROWN RUBY");
                if (crownPrefab != null)
                {
                    Transform mTf = crownPrefab.transform.Find("MESH");
                    rubyMeshSrc = mTf != null ? mTf.gameObject : crownPrefab;
                }
            }

            if (casingSrc == null)
            {
                var terrain = GameObject.Find("/TERRAIN");
                Transform orchardCasing = terrain != null
                    ? terrain.transform.Find("EAST SECTOR/_APPLE ORCHARD/Back Orchard (cull)/Shed Props/GemCasing")
                    : null;
                if (orchardCasing != null) casingSrc = orchardCasing.gameObject;
            }

            if (rubyMeshSrc == null)
                return null;

            var previewRoot = new GameObject("Preview_GEM CROWN RUBY");
            previewRoot.layer = 28;
            previewRoot.transform.SetParent(_shopPopup3DHolder, false);
            previewRoot.transform.localPosition = Vector3.zero;
            previewRoot.transform.localRotation = Quaternion.identity;
            previewRoot.transform.localScale = Vector3.one;

            var spinPivot = new GameObject("SpinPivot");
            spinPivot.layer = 28;
            spinPivot.transform.SetParent(previewRoot.transform, false);
            spinPivot.transform.localPosition = Vector3.zero;
            spinPivot.transform.localRotation = Quaternion.identity;
            spinPivot.transform.localScale = Vector3.one;

            var assemblyGo = new GameObject("SafeCrownRuby_Assembly");
            assemblyGo.layer = 28;
            assemblyGo.transform.position = Vector3.zero;
            assemblyGo.transform.rotation = Quaternion.identity;
            assemblyGo.transform.localScale = Vector3.one;

            // 1. Golden 4-legged safe display stand (`Crown Gem Casing.001` + `OUT_Casing`) standing upright (+Z -> +Y)
            if (casingSrc != null)
            {
                var casingGo = Object.Instantiate(casingSrc);
                casingGo.name = "SafeCasing";
                casingGo.SetActive(true);
                StripPreviewComponents(casingGo);
                casingGo.transform.SetParent(assemblyGo.transform, false);
                casingGo.transform.localPosition = Vector3.zero;
                casingGo.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f);
                casingGo.transform.localScale = new Vector3(1.0526f, 1.0432f, 1.2909f);
            }

            // 2. Vanilla Crown Ruby (`Crown Ruby` mesh + `Bequest_Gem`) seated upright inside the golden ring.
            //    Strip any `OUT_Ruby` opaque black hull child (Watch Tower's safe ruby omits it so transparent
            //    `Bequest_Gem` renders luminous crystalline red rather than dark black-backed maroon).
            var rubyGo = Object.Instantiate(rubyMeshSrc);
            rubyGo.name = "CrownRuby_Mesh";
            rubyGo.SetActive(true);
            StripPreviewComponents(rubyGo);
            for (int i = rubyGo.transform.childCount - 1; i >= 0; i--)
            {
                var ch = rubyGo.transform.GetChild(i);
                if (ch != null && ch.name.IndexOf("OUT_", StringComparison.OrdinalIgnoreCase) >= 0)
                    Object.Destroy(ch.gameObject);
            }
            rubyGo.transform.SetParent(assemblyGo.transform, false);
            rubyGo.transform.localPosition = new Vector3(-0.0006f, -0.0065f, +0.0021f);
            rubyGo.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f);
            rubyGo.transform.localScale = new Vector3(1.1676f, 1.1898f, 1.1892f);

            SetLayerRecursive(assemblyGo.transform, 28);

            // Compute exact deterministic bounds across Casing + Crown Ruby (ignoring OUT_Casing minor bloat is fine)
            var renderers = assemblyGo.GetComponentsInChildren<Renderer>(true);
            Bounds acc = default;
            bool hasBounds = false;
            Matrix4x4 rootWorldToLocal = assemblyGo.transform.worldToLocalMatrix;
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null) continue;
                r.gameObject.SetActive(true);
                r.enabled = true;
                r.shadowCastingMode = ShadowCastingMode.Off;
                r.receiveShadows = false;

                var mf = r.GetComponent<MeshFilter>();
                Mesh mesh = mf != null ? mf.sharedMesh : null;
                if (mesh != null && mesh.bounds.size.sqrMagnitude > 1e-8f)
                {
                    Matrix4x4 m = rootWorldToLocal * r.transform.localToWorldMatrix;
                    Bounds mb = mesh.bounds;
                    Vector3 c = mb.center;
                    Vector3 e = mb.extents;
                    for (int sx = -1; sx <= 1; sx += 2)
                        for (int sy = -1; sy <= 1; sy += 2)
                            for (int sz = -1; sz <= 1; sz += 2)
                            {
                                Vector3 pt = m.MultiplyPoint3x4(new Vector3(c.x + sx * e.x, c.y + sy * e.y, c.z + sz * e.z));
                                if (!hasBounds) { acc = new Bounds(pt, Vector3.zero); hasBounds = true; }
                                else acc.Encapsulate(pt);
                            }
                }
            }

            if (!hasBounds)
            {
                Object.Destroy(assemblyGo);
                Object.Destroy(previewRoot);
                return null;
            }

            float maxExtent = Mathf.Max(0.001f, Mathf.Max(acc.size.x, Mathf.Max(acc.size.y, acc.size.z)));
            float normScale = 5.65f / maxExtent;

            assemblyGo.transform.SetParent(spinPivot.transform, false);
            assemblyGo.transform.localScale = Vector3.one * normScale;
            assemblyGo.transform.localRotation = Quaternion.identity;
            assemblyGo.transform.localPosition = -acc.center * normScale;

            // 3. Dedicated stationary Layer-28 facet Spot Light (mirrors vanilla GEM CROWN RUBY/MESH/Spot Light:
            //    white, intensity 22, spotAngle 53, tight range 5.3 so it illuminates the ruby facets & golden stand
            //    at distance ~3.7 while falling off completely before Board 1 at distance > 6.3!).
            var spotGo = new GameObject("RubyFacetSpotLight");
            spotGo.layer = 28;
            spotGo.transform.SetParent(previewRoot.transform, false);
            spotGo.transform.localPosition = new Vector3(0.85f, 2.25f, -2.95f);
            spotGo.transform.localRotation = Quaternion.LookRotation(new Vector3(-0.85f, -1.90f, 2.95f), Vector3.up);
            var spot = spotGo.AddComponent<Light>();
            spot.type = LightType.Spot;
            spot.color = Color.white;
            spot.intensity = 22.0f;
            spot.range = 5.3f;
            spot.spotAngle = 53.0f;
            spot.shadows = LightShadows.None;
            spot.cullingMask = 1 << 28;

            previewRoot.SetActive(false);
            return previewRoot.transform;
        }

        private static void StripPreviewComponents(GameObject itemGo)
        {
            if (itemGo == null) return;
            var fsms = itemGo.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++) if (fsms[i] != null) Object.Destroy(fsms[i]);
            var cols = itemGo.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++) if (cols[i] != null) Object.Destroy(cols[i]);
            var rbs = itemGo.GetComponentsInChildren<Rigidbody>(true);
            for (int i = 0; i < rbs.Length; i++) if (rbs[i] != null) Object.Destroy(rbs[i]);
            var auds = itemGo.GetComponentsInChildren<AudioSource>(true);
            for (int i = 0; i < auds.Length; i++) if (auds[i] != null) Object.Destroy(auds[i]);
            var lights = itemGo.GetComponentsInChildren<Light>(true);
            for (int i = 0; i < lights.Length; i++) if (lights[i] != null) Object.Destroy(lights[i]);
            var pss = itemGo.GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < pss.Length; i++) if (pss[i] != null) Object.Destroy(pss[i]);
            var mbs = itemGo.GetComponentsInChildren<MonoBehaviour>(true);
            for (int i = 0; i < mbs.Length; i++) if (mbs[i] != null) Object.Destroy(mbs[i]);
            StripColorblindChildren(itemGo.transform);
        }

        private GameObject ResolveVanilla3DPreviewSource(string prefabName)
        {
            if (_shopUiCam != null)
            {
                string uiSubPath = null;
                if (string.Equals(prefabName, "ORNATE COMPASS", StringComparison.OrdinalIgnoreCase))
                    uiSubPath = "You Found Text/You Bought Ornate Compass/Mag Anchor/Ornate Drafting Compass";
                else if (string.Equals(prefabName, "MOON PENDANT", StringComparison.OrdinalIgnoreCase))
                    uiSubPath = "You Found Text/You Bought Moon Pendant/Mag Anchor/Moon Pendant";
                else if (string.Equals(prefabName, "EMERALD BRACELET", StringComparison.OrdinalIgnoreCase))
                    uiSubPath = "You Found Text/You Bought Emerald Bracelet/Mag Anchor/Emerald Bracelet";
                else if (string.Equals(prefabName, "PRISM KEY", StringComparison.OrdinalIgnoreCase))
                    uiSubPath = "Locked Door/Fly In Folders/Key Fly In/PRISM KEY/PRISM KEY/Prism Key";

                if (uiSubPath != null)
                {
                    Transform tf = _shopUiCam.transform.Find(uiSubPath);
                    if (tf != null)
                        return tf.gameObject;
                }
            }

            if (string.Equals(prefabName, "GEM CROWN RUBY", StringComparison.OrdinalIgnoreCase))
            {
                var crownRuby = PlayerInventoryService.FindVanillaPrefabByName("GEM CROWN RUBY")
                             ?? PlayerInventoryService.FindVanillaPrefabByName("Crown Ruby")
                             ?? PlayerInventoryService.FindVanillaPrefabByName("GEM RUBY");
                if (crownRuby != null) return crownRuby;
            }

            return PlayerInventoryService.FindVanillaPrefabByName(prefabName);
        }

        private static void StripColorblindChildren(Transform root)
        {
            if (root == null) return;
            for (int i = root.childCount - 1; i >= 0; i--)
            {
                var ch = root.GetChild(i);
                if (ch == null) continue;
                if (ch.name.IndexOf("colorblind", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    ch.gameObject.SetActive(false);
                    Object.Destroy(ch.gameObject);
                }
                else
                    StripColorblindChildren(ch);
            }
        }

        private static void SetLayerRecursive(Transform t, int layer)
        {
            if (t == null) return;
            t.gameObject.layer = layer;
            for (int i = 0; i < t.childCount; i++)
                SetLayerRecursive(t.GetChild(i), layer);
        }

        private static Texture2D ResolveShopOfferArtTexture(string resourceName)
        {
            if (string.IsNullOrEmpty(resourceName)) return null;
            if (string.Equals(resourceName, ArtSnowglobeResource, StringComparison.Ordinal))
            {
                if (_redShopSnowglobeTex == null)
                    _redShopSnowglobeTex = EmbeddedAssetLoader.LoadTexture(Assembly.GetExecutingAssembly(), resourceName, mipChain: false, FilterMode.Bilinear, TextureWrapMode.Clamp);
                return _redShopSnowglobeTex;
            }
            if (string.Equals(resourceName, ArtTattooKitResource, StringComparison.Ordinal))
            {
                if (_redShopTattooKitTex == null)
                    _redShopTattooKitTex = EmbeddedAssetLoader.LoadTexture(Assembly.GetExecutingAssembly(), resourceName, mipChain: false, FilterMode.Bilinear, TextureWrapMode.Clamp);
                return _redShopTattooKitTex;
            }
            if (string.Equals(resourceName, ArtCarbonPaperResource, StringComparison.Ordinal))
            {
                if (_redShopCarbonPaperTex == null)
                    _redShopCarbonPaperTex = EmbeddedAssetLoader.LoadTexture(Assembly.GetExecutingAssembly(), resourceName, mipChain: false, FilterMode.Bilinear, TextureWrapMode.Clamp);
                return _redShopCarbonPaperTex;
            }
            if (string.Equals(resourceName, ArtCuriosEmblemResource, StringComparison.Ordinal))
            {
                if (_redShopCuriosEmblemTex == null)
                    _redShopCuriosEmblemTex = EmbeddedAssetLoader.LoadTexture(Assembly.GetExecutingAssembly(), resourceName, mipChain: false, FilterMode.Bilinear, TextureWrapMode.Clamp);
                return _redShopCuriosEmblemTex;
            }
            return null;
        }

        private static void ConfigureCenteredHeaderTmp(TMP_Text tmp, Vector3 localPos, Vector3 localScale, Color color, float fontSize)
        {
            if (tmp == null) return;
            ForceVisibleTmp(tmp);
            var rt = tmp.rectTransform;
            if (rt != null)
            {
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.localPosition = localPos;
                rt.localRotation = Quaternion.identity;
                rt.localScale = localScale;
                rt.sizeDelta = new Vector2(24.0f, 3.2f);
            }
            tmp.margin = Vector4.zero;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.enableAutoSizing = false;
            tmp.enableWordWrapping = false;
            tmp.overflowMode = TextOverflowModes.Overflow;
            tmp.color = color;
            tmp.fontSize = fontSize;
        }

        private void BuildCuriosHeaderEmblem(Transform staticUi)
        {
            if (staticUi == null) return;
            Texture2D tex = ResolveShopOfferArtTexture(ArtCuriosEmblemResource);
            if (tex == null) return;

            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name = "CotR_ReddingtonCuriosEmblem";
            var col = quad.GetComponent<Collider>();
            if (col != null) Object.Destroy(col);
            quad.layer = 0;
            quad.transform.SetParent(staticUi, false);
            quad.transform.localPosition = new Vector3(-1.47f, 7.18f, 4.5771f);
            quad.transform.localRotation = Quaternion.identity;
            quad.transform.localScale = new Vector3(2.85f, 2.85f, 1.0f);

            var mr = quad.GetComponent<MeshRenderer>();
            if (mr != null)
            {
                if (_shopCuriosEmblemMat == null)
                {
                    var sh = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Transparent");
                    _shopCuriosEmblemMat = new Material(sh)
                    {
                        name = "CotR_ReddingtonCuriosEmblemMat",
                        hideFlags = HideFlags.DontUnloadUnusedAsset,
                        color = Color.white
                    };
                }
                _shopCuriosEmblemMat.mainTexture = tex;
                mr.sharedMaterial = _shopCuriosEmblemMat;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;
                mr.enabled = true;
            }
            quad.SetActive(false);
            _shopCuriosEmblemGo = quad;
        }

        private static void GetPopup3DPreviewFraming(string prefabName, out float targetSize, out Quaternion initialRot)
        {
            string k = (prefabName ?? "").ToUpperInvariant();
            switch (k)
            {
                case "GEM CROWN RUBY":
                    targetSize = 5.65f;
                    initialRot = Quaternion.Euler(-10f, -18f, 0f);
                    return;
                case "TELESCOPE":
                    targetSize = 7.20f;
                    initialRot = Quaternion.Euler(10f, -26f, 26f);
                    return;
                case "KEY A":
                    // KEY A's flat broadside is rotated ~90 deg around Y relative to KEY B; show it broadside & angled!
                    targetSize = 6.35f;
                    initialRot = Quaternion.Euler(8f, 68f, -18f);
                    return;
                case "KEY B":
                    targetSize = 6.35f;
                    initialRot = Quaternion.Euler(8f, -22f, -18f);
                    return;
                case "PRISM KEY":
                    targetSize = 6.45f;
                    initialRot = Quaternion.Euler(10f, -24f, -18f);
                    return;
                case "APPLE":
                case "ORANGE":
                    targetSize = 5.80f;
                    initialRot = Quaternion.Euler(14f, -24f, 0f);
                    return;
                case "BANANA":
                    targetSize = 6.60f;
                    initialRot = Quaternion.Euler(14f, -24f, -14f);
                    return;
                default:
                    targetSize = 5.60f;
                    initialRot = Quaternion.Euler(14f, -24f, 0f);
                    return;
            }
        }

        private bool TryPurchaseShopOffer(int rowIdx)
        {
            if (_openShopId == ReddingtonShopId.None) return false;
            if (!_dailyShopOffers.TryGetValue(_openShopId, out var offers) || offers == null) return false;
            if (rowIdx < 0 || rowIdx >= offers.Count) return false;

            var offer = offers[rowIdx];
            if (offer.PurchasedToday || IsOfferAlreadyOwned(offer) || IsOfferLockedByPrerequisite(offer))
            {
                NativeItemFoundShowcase.PlaySoftClickSound();
                return false;
            }

            // Permanent Allowance trades: never apply Coupon Book or Gold Loyalty Card; purchase directly on click.
            if (offer.Currency == ReddingtonCurrencyKind.Allowance)
            {
                int allowanceCost = GetEffectiveOfferPrice(offer);
                int currentAllowance = ReddingtonDeliveriesController.GetCurrentAllowance();
                if (currentAllowance < allowanceCost)
                {
                    NativeItemFoundShowcase.PlaySoftClickSound();
                    return false;
                }

                return CompleteAllowanceShopPurchase(offer);
            }

            int listedCost = GetEffectiveOfferPrice(offer);
            bool useLoyaltyFree = ArchAriesLoyaltyCard.IsFreePurchaseReady;
            int chargeCost = useLoyaltyFree ? 0 : listedCost;

            if (chargeCost > 0)
            {
                int gold = GameBridge.Count("Gold");
                if (gold < chargeCost)
                {
                    // Vanilla behavior: quiet soft click, zero toast spam!
                    NativeItemFoundShowcase.PlaySoftClickSound();
                    return false;
                }

                if (!GameBridge.Give("Gold", -chargeCost, sound: true))
                    return false;
            }

            bool granted = ExecuteOfferReward(offer);
            if (!granted)
            {
                if (chargeCost > 0)
                    GameBridge.Give("Gold", chargeCost, sound: false);
                ExpansionCore.Log.Warning($"[Reddington.Shops] Failed granting '{offer.DisplayName}'; refunded {chargeCost} Gold.");
                return false;
            }

            offer.PurchasedToday = true;
            if (_openShopId == ReddingtonShopId.CommissaryStall)
                UpdateProvisionerShelfVisibility();

            if (!useLoyaltyFree)
            {
                string coinClip = ShoppingCoinClips[UnityEngine.Random.Range(0, ShoppingCoinClips.Length)];
                ExpansionAudioService.PlayOneShot2D(coinClip, 0.72f, 1.0f, MixerBus.Gameplay);
            }

            ArchAriesLoyaltyCard.RecordExternalShopPurchase(listedCost, useLoyaltyFree);

            RefreshOpenShopMenuVisuals();
            UpdateShopHoverPopup(offers, _hoveredShopRowIdx);
            ExpansionCore.DebugInfo(useLoyaltyFree
                ? $"[Reddington.Shops] Purchased '{offer.DisplayName}' from {_openShopId} for 0 Gold (FREE via Arch Aries Loyalty Card; listed {listedCost} Gold)."
                : $"[Reddington.Shops] Purchased '{offer.DisplayName}' from {_openShopId} for {chargeCost} Gold.");
            return true;
        }

        private bool CompleteAllowanceShopPurchase(ReddingtonShopOffer offer)
        {
            if (offer == null || offer.PurchasedToday || IsOfferAlreadyOwned(offer) || IsOfferLockedByPrerequisite(offer))
                return false;

            int allowanceCost = GetEffectiveOfferPrice(offer);
            if (!ReddingtonDeliveriesController.TrySpendAllowance(allowanceCost))
            {
                NativeItemFoundShowcase.PlaySoftClickSound();
                return false;
            }

            if (!ExecuteOfferReward(offer))
            {
                ExpansionCore.Log.Warning($"[Reddington.Shops] Allowance reward execution failed for '{offer.DisplayName}'.");
                return false;
            }

            offer.PurchasedToday = true;
            if (_openShopId == ReddingtonShopId.CommissaryStall)
                UpdateProvisionerShelfVisibility();

            ExpansionAudioService.PlayOneShot2D("CoinDown", 0.72f, 0.96f, MixerBus.Gameplay);
            RefreshOpenShopMenuVisuals();
            if (_dailyShopOffers.TryGetValue(_openShopId, out var offers) && offers != null)
                UpdateShopHoverPopup(offers, _hoveredShopRowIdx);

            ExpansionCore.DebugInfo($"[Reddington.Shops] Permanently traded {allowanceCost} Allowance for '{offer.DisplayName}' (remaining Allowance={ReddingtonDeliveriesController.GetCurrentAllowance()}).");
            return true;
        }

        private static bool ExecuteOfferReward(ReddingtonShopOffer offer)
        {
            switch (offer.Kind)
            {
                case ReddingtonOfferKind.FoodSteps:
                    {
                        int bonusSalt = PlayerInventoryService.HasItem("SALT SHAKER") ? 1 : 0;
                        int totalSteps = offer.Amount + bonusSalt;
                        return GameBridge.Give("Steps", totalSteps, sound: true);
                    }

                case ReddingtonOfferKind.Resource:
                    return GiveHudResourceSafe(offer.ResourceName, offer.Amount, sound: true);

                case ReddingtonOfferKind.VanillaItem:
                    {
                        var itemPrefab = PlayerInventoryService.FindVanillaPrefabByName(offer.PickedUpPrefabName);
                        var iconPrefab = !string.IsNullOrEmpty(offer.IconPrefabName)
                            ? PlayerInventoryService.FindVanillaPrefabByName(offer.IconPrefabName)
                            : null;
                        if (itemPrefab == null)
                        {
                            ExpansionCore.Log.Warning($"[Reddington.Shops] Canonical vanilla prefab '{offer.PickedUpPrefabName}' not found.");
                            return false;
                        }
                        return PlayerInventoryService.GrantVanillaItemPrefabs(itemPrefab, iconPrefab);
                    }

                case ReddingtonOfferKind.VanillaPrismKey:
                    {
                        var keyPrefab = PlayerInventoryService.FindVanillaPrefabByName("PRISM KEY");
                        if (keyPrefab == null)
                        {
                            ExpansionCore.Log.Warning("[Reddington.Shops] Canonical vanilla prefab 'PRISM KEY' not found.");
                            return false;
                        }
                        var iconPrefab = ResolveCanonicalPrismKeyIconPrefab();
                        return PlayerInventoryService.GrantVanillaItemPrefabs(keyPrefab, iconPrefab);
                    }

                case ReddingtonOfferKind.RainySnowglobePermanent:
                    {
                        ExpansionSaveState.Current.ReddingtonSnowglobeUnlocked = true;
                        ExpansionSaveState.Save();
                        ReddingtonSnowglobeController.RefreshPropPresence();
                        ExpansionAudioService.PlayOneShot2D("Parlor Wind Up Key", 0.45f, 1.10f, MixerBus.Gameplay);
                        ExpansionCore.DebugInfo("[Reddington.Shops] Permanently unlocked Reddington Snowglobe -> Entrance Hall.");
                        return true;
                    }

                case ReddingtonOfferKind.RainyCrownRuby:
                    {
                        bool redKingActive = ExpandedChessManager.IsRedKingChallengeActiveToday;
                        bool added = ExpandedChessManager.NotifyRedRubyPickedUpToday(
                            ExpandedChessManager.RubyIdReddington,
                            withheldGem: redKingActive);
                        if (redKingActive && added)
                        {
                            ExpansionAudioService.PlayOneShot2D("Gem Up", 0.72f, 1.0f, MixerBus.Gameplay);
                            ExpansionCore.DebugInfo("[Reddington.Shops] Purchased Resplendent Red Ruby during Red King challenge (Crown Ruby #7 registered; spendable Gems unchanged).");
                        }
                        else
                        {
                            GiveHudResourceSafe("Gems", 1, sound: true);
                            ExpansionCore.DebugInfo("[Reddington.Shops] Purchased Resplendent Red Ruby (Crown Ruby #7 registered + 1 Gem).");
                        }
                        return true;
                    }

                case ReddingtonOfferKind.RainyTattooKit:
                    {
                        ExpansionSaveState.Current.PendingTattooBonusSlot = true;
                        ExpansionSaveState.Save();
                        ExpansionAudioService.PlayOneShot2D("Organic Paper Book Open 01 C", 0.68f, 1.05f, MixerBus.Gameplay);
                        ExpansionCore.DebugInfo("[Reddington.Shops] Purchased Temporary Tattoo Kit (+1 Travel Memento slot armed for tomorrow).");
                        return true;
                    }

                case ReddingtonOfferKind.RainyCarbonPaper:
                    {
                        if (!ArchitectsCarbonPaper.GrantForToday())
                            return false;
                        ExpansionAudioService.PlayOneShot2D("Organic Paper Book Open 01 C", 0.68f, 1.02f, MixerBus.Gameplay);
                        return true;
                    }

                case ReddingtonOfferKind.EnvelopeFirstKey:
                    {
                        ExpansionSaveState.Current.ReddingtonEnvelopeKeyTier = Math.Max(1, ExpansionSaveState.Current.ReddingtonEnvelopeKeyTier);
                        ExpansionSaveState.Save();
                        ReddingtonDeliveriesController.RefreshDeliveries();
                        ExpansionAudioService.PlayOneShot2D("Key Up 5", 0.70f, 1.0f, MixerBus.Gameplay);
                        return true;
                    }

                case ReddingtonOfferKind.EnvelopeSecondKey:
                    {
                        ExpansionSaveState.Current.ReddingtonEnvelopeKeyTier = 2;
                        ExpansionSaveState.Save();
                        ReddingtonDeliveriesController.RefreshDeliveries();
                        ExpansionAudioService.PlayOneShot2D("Keys Up 2", 0.72f, 1.0f, MixerBus.Gameplay);
                        return true;
                    }

                case ReddingtonOfferKind.EnvelopeRandomMajorKey:
                    {
                        ExpansionSaveState.Current.ReddingtonEnvelopeMajorKeyUnlocked = true;
                        ExpansionSaveState.Save();
                        ReddingtonDeliveriesController.RefreshDeliveries();
                        ExpansionAudioService.PlayOneShot2D("Parlor Wind Up Key", 0.45f, 1.08f, MixerBus.Gameplay);
                        return true;
                    }

                case ReddingtonOfferKind.BasketApple:
                    {
                        ExpansionSaveState.Current.ReddingtonBasketAppleUnlocked = true;
                        ExpansionSaveState.Save();
                        ReddingtonDeliveriesController.RefreshDeliveries();
                        ExpansionAudioService.PlayOneShot2D("Fruit UP 1", 0.70f, 1.0f, MixerBus.Gameplay);
                        return true;
                    }

                case ReddingtonOfferKind.BasketBanana:
                    {
                        ExpansionSaveState.Current.ReddingtonBasketBananaUnlocked = true;
                        ExpansionSaveState.Save();
                        ReddingtonDeliveriesController.RefreshDeliveries();
                        ExpansionAudioService.PlayOneShot2D("Fruit UP 1", 0.70f, 1.04f, MixerBus.Gameplay);
                        return true;
                    }

                case ReddingtonOfferKind.BasketOrange:
                    {
                        ExpansionSaveState.Current.ReddingtonBasketOrangeUnlocked = true;
                        ExpansionSaveState.Save();
                        ReddingtonDeliveriesController.RefreshDeliveries();
                        ExpansionAudioService.PlayOneShot2D("Fruit UP 1", 0.70f, 1.08f, MixerBus.Gameplay);
                        return true;
                    }

                default:
                    return false;
            }
        }

        /// <summary>
        /// Reads the exact canonical Prism Key Inventory Icon GameObject directly from `/Global Manager`'s
        /// `Prism Key Pickup` PlayMakerFSM state (`ArrayListAdd` -> `Inventory Icons`) so we grant PRISM KEY
        /// silently inside the shop without triggering the blocking "You Found Prism Key" popup.
        /// </summary>
        private static GameObject ResolveCanonicalPrismKeyIconPrefab()
        {
            if (_cachedPrismKeyIconPrefab != null) return _cachedPrismKeyIconPrefab;

            try
            {
                var gmGo = GameObject.Find("/Global Manager");
                if (gmGo != null)
                {
                    var fsms = gmGo.GetComponents<PlayMakerFSM>();
                    for (int f = 0; f < fsms.Length; f++)
                    {
                        var fsm = fsms[f]?.Fsm;
                        if (fsm == null || fsm.States == null) continue;
                        for (int s = 0; s < fsm.States.Length; s++)
                        {
                            var st = fsm.States[s];
                            if (st == null || !string.Equals(st.Name, "Prism Key Pickup", StringComparison.OrdinalIgnoreCase))
                                continue;
                            st.LoadActions();
                            var actions = st.Actions;
                            if (actions == null) continue;
                            for (int a = 0; a < actions.Length; a++)
                            {
                                var add = actions[a]?.TryCast<ArrayListAdd>();
                                if (add == null) continue;
                                if (!string.Equals(add.reference?.Value, "Inventory Icons", StringComparison.OrdinalIgnoreCase))
                                    continue;
                                var go = add.variable?.gameObjectValue;
                                if (go != null)
                                {
                                    _cachedPrismKeyIconPrefab = go;
                                    return go;
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[Reddington.Shops] Prism Key Icon FSM lookup note: {ex.Message}");
            }

            return PlayerInventoryService.FindVanillaPrefabByName("key icon");
        }

        private static bool GiveHudResourceSafe(string counterName, int amount, bool sound)
        {
            if (GameBridge.Give(counterName, amount, sound))
                return true;

            // Inactive HUD counters (e.g. Bones/Ivory Dice or Keys when count == 0) must be activated before SendEvent!
            var sys = GameObject.Find("/__SYSTEM");
            var hud = sys != null ? sys.transform.Find("HUD") : null;
            var counterTf = hud != null ? hud.Find(counterName) : null;
            if (counterTf != null && !counterTf.gameObject.activeSelf)
                counterTf.gameObject.SetActive(true);
            return GameBridge.Give(counterName, amount, sound);
        }

        // ====================================================================
        // 5. Cloned UI Sanitation & Typography Helpers
        // ====================================================================

        private static void StripShopCloneBehaviours(GameObject root)
        {
            if (root == null) return;
            var fsms = root.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++)
                if (fsms[i] != null) Object.Destroy(fsms[i]);

            var mbs = root.GetComponentsInChildren<MonoBehaviour>(true);
            for (int i = 0; i < mbs.Length; i++)
            {
                var mb = mbs[i];
                if (mb == null) continue;
                if (mb.TryCast<TMP_Text>() != null) continue;
                string tn = mb.GetIl2CppType()?.Name ?? "";
                if (tn.IndexOf("TextMeshPro", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    tn.IndexOf("TMP_", StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;
                Object.Destroy(mb);
            }
        }

        private static void DestroyChildIfPresent(Transform parent, string childName)
        {
            if (parent == null) return;
            var ch = parent.Find(childName);
            if (ch != null) Object.Destroy(ch.gameObject);
        }

        private static void SetChildActive(Transform parent, string childName, bool active)
        {
            if (parent == null) return;
            var ch = parent.Find(childName);
            if (ch != null) ch.gameObject.SetActive(active);
        }

        private static void ForceVisibleTmp(TMP_Text tmp)
        {
            if (tmp == null) return;
            tmp.enabled = true;
            var mr = tmp.GetComponent<MeshRenderer>();
            if (mr != null) mr.enabled = true;
            Color c = tmp.color;
            if (c.a < 0.9f) tmp.color = new Color(c.r, c.g, c.b, 1f);
        }

        private static void ForceEnableRenderersOpaque(GameObject root)
        {
            if (root == null) return;
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null) continue;
                r.enabled = true;
            }
        }

        private static void FitShopRowFontSize(ClonedShopRowUi row)
        {
            if (row == null || row.NameTmp == null || row.BaseNameFontSize <= 0f) return;
            var tmp = row.NameTmp;
            tmp.fontSize = row.BaseNameFontSize;
            tmp.ForceMeshUpdate(true, true);

            // Calibrated to our uniform 3.55f wooden plank width so standard names stay at crisp 8.0pt
            // and 20-24 char names stay comfortably inside the right plank border with clean margin.
            const string refSample = "SWIM BIRD PLUSHIE";
            float padW = tmp.GetPreferredValues("").x;
            float pureRef = tmp.GetPreferredValues(refSample).x - padW;
            float pureCur = tmp.GetPreferredValues(tmp.text ?? "").x - padW;
            float maxW = pureRef * 0.90f;
            if (pureRef > 0.01f && pureCur > maxW)
            {
                tmp.fontSize = Mathf.Max(5.6f, row.BaseNameFontSize * (maxW / pureCur));
                tmp.ForceMeshUpdate(true, true);
            }
        }

        // ====================================================================
        // 6. Debug Verification Helpers (Debug / Testing)
        // ====================================================================

#if DEBUG
        public static bool DebugOpenShop(string shopKey)
        {
            if (_instance == null || !IsInReddington) return false;
            ReddingtonShopId id = ReddingtonShopId.None;
            if (string.Equals(shopKey, "food", StringComparison.OrdinalIgnoreCase))
                id = ReddingtonShopId.FoodStall;
            else if (string.Equals(shopKey, "commissary", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(shopKey, "provisioner", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(shopKey, "locksmith", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(shopKey, "keys", StringComparison.OrdinalIgnoreCase))
                id = ReddingtonShopId.CommissaryStall;
            else if (string.Equals(shopKey, "secret", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(shopKey, "rainy", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(shopKey, "giftshop", StringComparison.OrdinalIgnoreCase))
                id = ReddingtonShopId.SecretRainyShop;

            if (id == ReddingtonShopId.None) return false;
            if (id == ReddingtonShopId.SecretRainyShop && !_instance._isRainCached) return false;
            _instance.OpenReddingtonShopMenu(id);
            return _instance._openShopId == id;
        }

        public static void DebugCloseShop()
        {
            _instance?.CloseReddingtonShopMenu();
        }

        public static bool DebugHoverShopRow(int rowIndex)
        {
            if (_instance == null || _instance._openShopId == ReddingtonShopId.None) return false;
            if (!_instance._dailyShopOffers.TryGetValue(_instance._openShopId, out var offers) || offers == null) return false;
            if (rowIndex < 0 || rowIndex >= offers.Count) return false;

            for (int i = 0; i < _instance._shopRows.Length; i++)
                if (_instance._shopRows[i] != null) _instance._shopRows[i].Hovered = (i == rowIndex);
            _instance._hoveredShopRowIdx = rowIndex;
            _instance._debugPinnedHoverRow = rowIndex;
            _instance._debugPinnedMousePos = Input.mousePosition;
            _instance.RefreshOpenShopMenuVisuals();
            _instance.UpdateShopHoverPopup(offers, rowIndex);
            return true;
        }

        public static bool DebugBuyShopRow(int rowIndex)
        {
            if (_instance == null || _instance._openShopId == ReddingtonShopId.None) return false;
            return _instance.TryPurchaseShopOffer(rowIndex);
        }

        public static string DebugGetShopStatus()
        {
            if (_instance == null) return "not_initialized";
            bool secretActive = _instance._secretShopTriggerRoot != null && _instance._secretShopTriggerRoot.activeSelf;
            int gold = GameBridge.Count("Gold");
            int allowance = ReddingtonDeliveriesController.GetCurrentAllowance();
            int steps = GameBridge.Count("Steps");
            int keys = GameBridge.Count("Keys");
            int gems = GameBridge.Count("Gems");
            int dice = GameBridge.Count("Bones");
            string stockSummary = "";
            if (_instance._openShopId != ReddingtonShopId.None &&
                _instance._dailyShopOffers.TryGetValue(_instance._openShopId, out var offers) && offers != null)
            {
                var parts = new List<string>(offers.Count);
                for (int i = 0; i < offers.Count; i++)
                {
                    var o = offers[i];
                    string unit = o.Currency == ReddingtonCurrencyKind.Allowance ? "a" : "g";
                    parts.Add($"{i}:{o.DisplayName}({_instance.GetEffectiveOfferPrice(o)}{unit},bought={o.PurchasedToday},owned={IsOfferAlreadyOwned(o)},locked={IsOfferLockedByPrerequisite(o)})");
                }
                stockSummary = string.Join(" | ", parts);
            }
            return $"inReddington={IsInReddington} rain={_instance._isRainCached} secretTriggerActive={secretActive} " +
                   $"openShop={_instance._openShopId} gold={gold} allowance={allowance} steps={steps} keys={keys} gems={gems} dice={dice} stock=[{stockSummary}]";
        }
#endif

        // ====================================================================
        // 7. Live 3D Inventory Shelf Displays for the Provisioner Storefront
        //    Spawns the real vanilla 3D models for today's 4 CommissaryStall
        //    offers across the multi-pane bay window & open doorway shelves,
        //    and hides each item off the shelf the moment it is purchased!
        // ====================================================================

        private enum ProvisionerShelfSlot
        {
            WindowUpperSouth = 0, // Consumable Supply (2 KEYS / 1 GEM / IVORY DICE) on velvet pad (-7.23, 1.684, +11.95)
            WindowUpperNorth = 1, // Compact/medium tool on velvet pad (-7.23, 1.684, +13.15)
            WindowLowerCenter = 2,// Medium or long tool on wide oak lower deck (-6.70, 0.940, +12.55)
            DoorwayMiddleShelf = 3,// Compact/medium tool on open doorway cabinet velvet pad (-7.85, 1.464, +10.75)
            DoorwayUprightCorner = 4, // Long tool leaning tall inside open doorway (-7.22, 0.180, +11.12)
            WindowLowerSouth = 5  // Overflow long tool on lower front window deck (-6.64, 0.940, +12.00)
        }

        private void SyncProvisionerShelfDisplays()
        {
            if (_zoneRoot == null) return;
            EnsureDailyShopStockGenerated();

            if (!_dailyShopOffers.TryGetValue(ReddingtonShopId.CommissaryStall, out var offers) || offers == null || offers.Count == 0)
                return;

            // If already built for this zone instance & same offer count, just refresh purchased visibility
            if (_provisionerDisplayRoot != null && _provisionerOfferDisplayGos.Count == offers.Count)
            {
                UpdateProvisionerShelfVisibility();
                return;
            }

            if (_provisionerDisplayRoot != null)
            {
                Object.Destroy(_provisionerDisplayRoot);
                _provisionerDisplayRoot = null;
            }
            _provisionerOfferDisplayGos.Clear();
            _provisionerDisplayLabels.Clear();

            _provisionerDisplayRoot = new GameObject("Reddington_ProvisionerDisplays");
            _provisionerDisplayRoot.transform.SetParent(_zoneRoot.transform, false);

            // Showcase the Locksmith's 3 permanent key deliveries across the bay window & doorway pads:
            //   Offer 0 (First Key)        -> Upper South velvet pad (`KEY A`)
            //   Offer 1 (Second Key)       -> Upper North velvet pad (`KEY B`)
            //   Offer 2 (Random Major Key) -> Lower Oak showcase deck (`SILVER KEY`, `SECRET GARDEN KEY`, `PRISM KEY`)
            ProvisionerShelfSlot[] assignedSlots =
            {
                ProvisionerShelfSlot.WindowUpperSouth,
                ProvisionerShelfSlot.WindowUpperNorth,
                ProvisionerShelfSlot.WindowLowerCenter
            };

            int spawnedCount = 0;
            for (int i = 0; i < offers.Count; i++)
            {
                var offer = offers[i];
                var slot = i < assignedSlots.Length ? assignedSlots[i] : ProvisionerShelfSlot.DoorwayMiddleShelf;
                GameObject displayGo = BuildProvisionerOfferDisplay(_provisionerDisplayRoot.transform, offer, slot, i);
                _provisionerOfferDisplayGos.Add(displayGo);
                _provisionerDisplayLabels.Add($"{offer.DisplayName}@{slot}");
                if (displayGo != null)
                {
                    displayGo.SetActive(!offer.PurchasedToday && !IsOfferAlreadyOwned(offer));
                    spawnedCount++;
                }
            }

            ExpansionCore.DebugInfo($"[Reddington.Shops] Populated Locksmith storefront shelves with {spawnedCount}/{offers.Count} live key delivery displays ({string.Join(", ", _provisionerDisplayLabels)}).");
        }

        private void UpdateProvisionerShelfVisibility()
        {
            if (!_dailyShopOffers.TryGetValue(ReddingtonShopId.CommissaryStall, out var offers) || offers == null)
                return;

            int count = Mathf.Min(offers.Count, _provisionerOfferDisplayGos.Count);
            for (int i = 0; i < count; i++)
            {
                var go = _provisionerOfferDisplayGos[i];
                if (go == null) continue;
                bool shouldShow = !offers[i].PurchasedToday && !IsOfferAlreadyOwned(offers[i]);
                if (go.activeSelf != shouldShow)
                    go.SetActive(shouldShow);
            }
        }

        private static bool IsLongProvisionerTool(string prefabName)
        {
            if (string.IsNullOrEmpty(prefabName)) return false;
            return string.Equals(prefabName, "SHOVEL", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(prefabName, "METAL DETECTOR", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(prefabName, "SLEDGE HAMMER", StringComparison.OrdinalIgnoreCase);
        }

        private static Vector3 GetProvisionerSlotAnchor(ProvisionerShelfSlot slot)
        {
            // Exact top-surface coordinates matching reddington_market.obj (Z_CURB = 0.10):
            //   WindowUpper velvet mats:   Z_CURB + 1.572 + 0.012 = 1.684m
            //   WindowLower oak deck:      Z_CURB + 0.840         = 0.940m
            //   DoorwayMiddle velvet mat:  Z_CURB + 1.352 + 0.012 = 1.464m (X center = -7.85m)
            //   DoorwayUpright wood floor: Z_CURB + 0.080         = 0.180m
            return slot switch
            {
                ProvisionerShelfSlot.WindowUpperSouth => new Vector3(-7.23f, 1.684f, +11.95f),
                ProvisionerShelfSlot.WindowUpperNorth => new Vector3(-7.23f, 1.684f, +13.15f),
                ProvisionerShelfSlot.WindowLowerCenter => new Vector3(-6.70f, 0.940f, +12.55f),
                ProvisionerShelfSlot.DoorwayMiddleShelf => new Vector3(-7.85f, 1.464f, +10.75f),
                ProvisionerShelfSlot.DoorwayUprightCorner => new Vector3(-7.22f, 0.180f, +11.12f),
                ProvisionerShelfSlot.WindowLowerSouth => new Vector3(-6.64f, 0.940f, +12.00f),
                _ => new Vector3(-6.70f, 0.940f, +12.55f)
            };
        }

        private static Quaternion TiltFaceTowardEast(float flatSpinYawDeg, float tiltTowardEastDeg)
        {
            // Spin the flat item around its own +Y first, THEN tilt its +Y top face toward +X East (facing the street!)
            return Quaternion.Euler(0f, 0f, -tiltTowardEastDeg) * Quaternion.Euler(0f, flatSpinYawDeg, 0f);
        }

        private static void GetProvisionerItemPose(string itemKey, ProvisionerShelfSlot slot, out Quaternion rot, out float scale, out bool needsEasel)
        {
            bool inDoorwayCorner = (slot == ProvisionerShelfSlot.DoorwayUprightCorner);
            bool onUpperShelf = (slot == ProvisionerShelfSlot.WindowUpperSouth || slot == ProvisionerShelfSlot.WindowUpperNorth || slot == ProvisionerShelfSlot.DoorwayMiddleShelf);
            needsEasel = false;

            string k = (itemKey ?? "").ToUpperInvariant();
            switch (k)
            {
                case "SHOVEL":
                    rot = inDoorwayCorner ? Quaternion.Euler(-78f, 114f, 0f) : Quaternion.Euler(-72f, 96f, 0f);
                    scale = inDoorwayCorner ? 0.80f : 0.72f;
                    return;
                case "METAL DETECTOR":
                    rot = inDoorwayCorner ? Quaternion.Euler(-74f, 108f, 0f) : Quaternion.Euler(-68f, 94f, 0f);
                    scale = inDoorwayCorner ? 0.74f : 0.68f;
                    return;
                case "SLEDGE HAMMER":
                    rot = inDoorwayCorner ? Quaternion.Euler(0f, 82f, -78f) : TiltFaceTowardEast(82f, 16f);
                    scale = inDoorwayCorner ? 0.92f : 0.86f;
                    return;
                case "WATERING CAN":
                    rot = Quaternion.Euler(0f, 34f, 0f);
                    scale = onUpperShelf ? 0.64f : 0.80f;
                    return;
                case "RUNNING SHOES":
                    rot = Quaternion.Euler(0f, 48f, 0f);
                    scale = onUpperShelf ? 0.88f : 1.05f;
                    return;
                case "BATTERY PACK":
                    rot = Quaternion.Euler(0f, 64f, 0f);
                    scale = onUpperShelf ? 1.08f : 1.22f;
                    return;
                case "MAGNIFYING GLASS":
                    rot = TiltFaceTowardEast(18f, 46f);
                    scale = onUpperShelf ? 1.24f : 1.38f;
                    needsEasel = true;
                    return;
                case "SLEEPING MASK":
                    rot = TiltFaceTowardEast(90f, 48f);
                    scale = onUpperShelf ? 1.34f : 1.48f;
                    needsEasel = true;
                    return;
                case "COMPASS":
                    // Gentle 20-deg cradle tilt keeps both open brass lid & blue compass face legible at eye level without hovering
                    rot = TiltFaceTowardEast(76f, 20f);
                    scale = onUpperShelf ? 1.56f : 1.68f;
                    needsEasel = true;
                    return;
                case "LOCK PICK KIT":
                    rot = TiltFaceTowardEast(14f, 44f);
                    scale = onUpperShelf ? 1.56f : 1.68f;
                    needsEasel = true;
                    return;
                case "COUPON BOOK":
                    rot = TiltFaceTowardEast(90f, 52f);
                    scale = onUpperShelf ? 1.72f : 1.85f;
                    needsEasel = true;
                    return;
                case "COIN PURSE":
                    rot = TiltFaceTowardEast(72f, 30f);
                    scale = onUpperShelf ? 1.68f : 1.82f;
                    needsEasel = true;
                    return;
                case "SALT SHAKER":
                    rot = Quaternion.Euler(0f, 32f, 0f);
                    scale = onUpperShelf ? 2.15f : 2.35f;
                    return;
                case "KEYCARD":
                    rot = TiltFaceTowardEast(90f, 56f);
                    scale = onUpperShelf ? 2.40f : 2.60f;
                    needsEasel = true;
                    return;
                case "KEY A":
                    rot = Quaternion.Euler(0f, 0f, -18f) * Quaternion.Euler(0f, 84f, 0f);
                    scale = 1.70f;
                    return;
                case "KEY B":
                    rot = Quaternion.Euler(0f, 0f, -22f) * Quaternion.Euler(0f, 98f, 0f);
                    scale = 1.95f;
                    return;
                case "SILVER KEY":
                    rot = TiltFaceTowardEast(74f, 24f);
                    scale = 1.55f;
                    needsEasel = true;
                    return;
                case "SECRET GARDEN KEY":
                    rot = TiltFaceTowardEast(88f, 24f);
                    scale = 1.45f;
                    needsEasel = true;
                    return;
                case "PRISM KEY":
                    rot = TiltFaceTowardEast(62f, 24f);
                    scale = 1.45f;
                    needsEasel = true;
                    return;
                case "GEM EMERALD":
                    rot = TiltFaceTowardEast(90f, 52f);
                    scale = 2.65f;
                    needsEasel = true;
                    return;
                case "IVORY DICE":
                    rot = Quaternion.Euler(0f, 28f, 0f);
                    scale = 2.65f;
                    return;
                default:
                    rot = Quaternion.Euler(0f, 65f, 0f);
                    scale = 1.25f;
                    return;
            }
        }

        private GameObject BuildProvisionerOfferDisplay(Transform parent, ReddingtonShopOffer offer, ProvisionerShelfSlot slot, int offerIdx)
        {
            var holder = new GameObject($"ProvisionerStock_{offerIdx}_{offer.DisplayName}");
            holder.transform.SetParent(parent, false);
            holder.transform.localPosition = GetProvisionerSlotAnchor(slot);
            holder.transform.localRotation = Quaternion.identity;
            holder.transform.localScale = Vector3.one;

            bool anySpawned = false;
            if (offer.Kind == ReddingtonOfferKind.EnvelopeRandomMajorKey)
            {
                anySpawned |= SpawnProvisionerWorldProp(holder.transform, "SILVER KEY", slot, new Vector3(0.02f, 0f, -0.22f));
                anySpawned |= SpawnProvisionerWorldProp(holder.transform, "SECRET GARDEN KEY", slot, new Vector3(-0.02f, 0f, 0.00f));
                anySpawned |= SpawnProvisionerWorldProp(holder.transform, "PRISM KEY", slot, new Vector3(0.02f, 0f, +0.22f));
            }
            else if (offer.Kind == ReddingtonOfferKind.Resource)
            {
                if (string.Equals(offer.ResourceName, "Keys", StringComparison.OrdinalIgnoreCase))
                {
                    anySpawned |= SpawnProvisionerWorldProp(holder.transform, "KEY A", slot, new Vector3(0.02f, 0f, -0.09f));
                    anySpawned |= SpawnProvisionerWorldProp(holder.transform, "KEY B", slot, new Vector3(-0.02f, 0f, +0.09f));
                }
                else if (string.Equals(offer.ResourceName, "Gems", StringComparison.OrdinalIgnoreCase))
                {
                    anySpawned |= SpawnProvisionerWorldProp(holder.transform, "GEM EMERALD", slot, Vector3.zero);
                }
                else if (string.Equals(offer.ResourceName, "Bones", StringComparison.OrdinalIgnoreCase))
                {
                    anySpawned |= SpawnProvisionerWorldProp(holder.transform, "IVORY DICE", slot, Vector3.zero);
                }
            }
            else if (!string.IsNullOrEmpty(offer.PickedUpPrefabName))
            {
                anySpawned |= SpawnProvisionerWorldProp(holder.transform, offer.PickedUpPrefabName, slot, Vector3.zero);
            }

            if (!anySpawned)
            {
                Object.Destroy(holder);
                return null;
            }
            return holder;
        }

        private static bool SpawnProvisionerWorldProp(Transform holder, string prefabName, ProvisionerShelfSlot slot, Vector3 offset)
        {
            GameObject sourceGo = null;
            if (string.Equals(prefabName, "PRISM KEY", StringComparison.OrdinalIgnoreCase))
            {
                // PRISM KEY root prefab in sharedassets2 carries a huge (~4m) sub-pivot; use the clean canonical UI Fly-In Prism Key mesh instead!
                var uiCamGo = GameBridge.FindSceneObject("/UI OVERLAY CAM");
                var flyTf = uiCamGo != null ? uiCamGo.transform.Find("Locked Door/Fly In Folders/Key Fly In/PRISM KEY/PRISM KEY/Prism Key") : null;
                if (flyTf != null) sourceGo = flyTf.gameObject;
            }
            if (sourceGo == null)
                sourceGo = PlayerInventoryService.FindVanillaPrefabByName(prefabName);
            if (sourceGo == null)
            {
                ExpansionCore.Log.Warning($"[Reddington.Shops] Provisioner shelf prefab '{prefabName}' not found in sharedassets2.");
                return false;
            }

            var itemPivot = new GameObject("Prop_" + prefabName);
            itemPivot.transform.SetParent(holder, false);
            itemPivot.transform.localPosition = offset;
            itemPivot.transform.localRotation = Quaternion.identity;
            itemPivot.transform.localScale = Vector3.one;

            var clone = Object.Instantiate(sourceGo);
            clone.name = prefabName + "_ShelfMesh";
            clone.SetActive(true);
            clone.transform.SetParent(itemPivot.transform, false);

            GetProvisionerItemPose(prefabName, slot, out Quaternion poseRot, out float poseScale, out bool needsEasel);
            clone.transform.localPosition = Vector3.zero;
            clone.transform.localRotation = poseRot;
            clone.transform.localScale = Vector3.one * poseScale;

            // Strip all gameplay/physics/audio/UI components so shelf item is 100% passive visual geometry
            var fsms = clone.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++) if (fsms[i] != null) Object.Destroy(fsms[i]);
            var cols = clone.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++) if (cols[i] != null) Object.Destroy(cols[i]);
            var rbs = clone.GetComponentsInChildren<Rigidbody>(true);
            for (int i = 0; i < rbs.Length; i++) if (rbs[i] != null) Object.Destroy(rbs[i]);
            var auds = clone.GetComponentsInChildren<AudioSource>(true);
            for (int i = 0; i < auds.Length; i++) if (auds[i] != null) Object.Destroy(auds[i]);
            var lights = clone.GetComponentsInChildren<Light>(true);
            for (int i = 0; i < lights.Length; i++) if (lights[i] != null) Object.Destroy(lights[i]);
            var pss = clone.GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < pss.Length; i++) if (pss[i] != null) Object.Destroy(pss[i]);
            var mbs = clone.GetComponentsInChildren<MonoBehaviour>(true);
            for (int i = 0; i < mbs.Length; i++) if (mbs[i] != null) Object.Destroy(mbs[i]);
            StripColorblindChildren(clone.transform);

            int noLightLayer = LayerMask.NameToLayer("NO LIGHT");
            var renderers = clone.GetComponentsInChildren<Renderer>(true);
            bool anyEnabled = false;
            for (int i = 0; i < renderers.Length; i++)
            {
                if (renderers[i] != null && renderers[i].gameObject.activeInHierarchy && renderers[i].enabled)
                {
                    anyEnabled = true;
                    break;
                }
            }
            if (!anyEnabled)
            {
                for (int i = 0; i < renderers.Length; i++)
                {
                    if (renderers[i] == null) continue;
                    Transform t = renderers[i].transform;
                    while (t != null && t != clone.transform)
                    {
                        t.gameObject.SetActive(true);
                        t = t.parent;
                    }
                    renderers[i].enabled = true;
                }
            }

            // Measure deterministic mesh bounds in itemPivot local space (after pose rotation + scale)
            // using true mesh vertices whenever readable (prevents empty rotated AABB corners from lifting
            // tilted/open-lidded items like Compass or Lock Pick Kit several centimeters into mid-air!).
            Bounds acc = default;
            bool hasBounds = false;
#if DEBUG
            bool usedReadableVerts = false;
#endif
            Matrix4x4 pivotWorldToLocal = itemPivot.transform.worldToLocalMatrix;
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;

                string rn = r.gameObject.name ?? "";
                bool isOutline = rn.StartsWith("OUT_", StringComparison.OrdinalIgnoreCase) ||
                                 rn.IndexOf("Outline", StringComparison.OrdinalIgnoreCase) >= 0;
                r.gameObject.layer = (isOutline && noLightLayer >= 0) ? noLightLayer : 0;
                r.shadowCastingMode = isOutline ? ShadowCastingMode.Off : ShadowCastingMode.On;
                r.receiveShadows = !isOutline;

                Mesh mesh = null;
                var mf = r.GetComponent<MeshFilter>();
                if (mf != null) mesh = mf.sharedMesh;
                else
                {
                    var smr = r.TryCast<SkinnedMeshRenderer>();
                    if (smr != null) mesh = smr.sharedMesh;
                }

                if (!isOutline && mesh != null && mesh.bounds.size.sqrMagnitude > 1e-8f)
                {
                    Matrix4x4 m = pivotWorldToLocal * r.transform.localToWorldMatrix;
                    if (mesh.isReadable)
                    {
                        var verts = mesh.vertices;
                        if (verts != null && verts.Length > 0)
                        {
#if DEBUG
                            usedReadableVerts = true;
#endif
                            for (int v = 0; v < verts.Length; v++)
                            {
                                Vector3 pt = m.MultiplyPoint3x4(verts[v]);
                                if (!hasBounds) { acc = new Bounds(pt, Vector3.zero); hasBounds = true; }
                                else acc.Encapsulate(pt);
                            }
                            continue;
                        }
                    }

                    Bounds mb = mesh.bounds;
                    Vector3 c = mb.center;
                    Vector3 e = mb.extents;
                    for (int sx = -1; sx <= 1; sx += 2)
                        for (int sy = -1; sy <= 1; sy += 2)
                            for (int sz = -1; sz <= 1; sz += 2)
                            {
                                Vector3 pt = m.MultiplyPoint3x4(new Vector3(c.x + sx * e.x, c.y + sy * e.y, c.z + sz * e.z));
                                if (!hasBounds) { acc = new Bounds(pt, Vector3.zero); hasBounds = true; }
                                else acc.Encapsulate(pt);
                            }
                }
            }

            if (!hasBounds)
            {
                Object.Destroy(itemPivot);
                return false;
            }

            // Guard against oversized non-long vanilla key/curio prefabs (e.g. Prism Key) so window displays stay in harmonious real-world scale
            float maxAxis = Mathf.Max(acc.size.x, Mathf.Max(acc.size.y, acc.size.z));
            if (!IsLongProvisionerTool(prefabName) && maxAxis > 0.34f)
            {
                float clampFactor = 0.22f / maxAxis;
                clone.transform.localScale *= clampFactor;
                acc = new Bounds(acc.center * clampFactor, acc.size * clampFactor);
            }

            // Grounded mini walnut-and-brass shop display easel under tilted flat items (Keycard, Lock Pick Kit,
            // Compass, etc.) so angled displays rest physically in a cradle flush on the velvet mat / oak deck.
            float seatY = 0.001f;
            if (needsEasel)
            {
                seatY = 0.007f;
                AttachProvisionerDisplayEasel(itemPivot.transform, acc.size);
            }

            // Seat bottom flush on surface (or easel base) and center X/Z on pedestal
            clone.transform.localPosition = new Vector3(-acc.center.x, -acc.min.y + seatY, -acc.center.z);
#if DEBUG
            ExpansionCore.DebugInfo($"[Reddington.Shops] Provisioner prop '{prefabName}'@{slot}: poseScale={poseScale:F2}, actualScale={clone.transform.localScale.x:F2}, readableVerts={usedReadableVerts}, easel={needsEasel}, size=({acc.size.x:F3},{acc.size.y:F3},{acc.size.z:F3}), anchorY={holder.localPosition.y:F3}");
#endif
            return true;
        }

        private static void AttachProvisionerDisplayEasel(Transform itemPivot, Vector3 itemSize)
        {
            Material master = FindBequestMasterMaterial();
            EnsureOutlineMaterial();

            float easelWidth = Mathf.Clamp(itemSize.z * 0.62f, 0.068f, 0.150f);
            float frontHalfX = Mathf.Clamp(itemSize.x * 0.42f, 0.024f, 0.060f);
            float backHalfX = Mathf.Clamp(itemSize.x * 0.50f + 0.024f, 0.044f, 0.088f);
            float baseDepthX = frontHalfX + backHalfX;
            float backH = Mathf.Clamp(itemSize.y * 0.52f, 0.036f, 0.084f);

            var easelGo = TravelMementoDisplay.SpawnSculptedPropLocal(
                "ProvisionerDisplayEasel",
                "BluePrinceExpansion.Props.provisioner_easel.obj",
                itemPivot,
                Vector3.zero,
                Quaternion.identity,
                master,
                _outlineMat,
                outlineThickness: 0.0006f,
                colliderSize: Vector3.zero,
                colliderCenter: Vector3.zero);
            if (easelGo != null)
            {
                easelGo.transform.localScale = new Vector3(
                    Mathf.Clamp(baseDepthX / 0.114f, 0.72f, 1.35f),
                    Mathf.Clamp(backH / 0.062f, 0.72f, 1.35f),
                    Mathf.Clamp(easelWidth / 0.114f, 0.65f, 1.35f));
            }
        }

#if DEBUG
        public static string DebugGetProvisionerDisplayStatus()
        {
            if (_instance == null) return "not_initialized";
            int count = _instance._provisionerOfferDisplayGos.Count;
            var parts = new List<string>(count);
            for (int i = 0; i < count; i++)
            {
                var go = _instance._provisionerOfferDisplayGos[i];
                string lbl = i < _instance._provisionerDisplayLabels.Count ? _instance._provisionerDisplayLabels[i] : "?";
                bool active = go != null && go.activeInHierarchy;
                parts.Add($"{lbl}(active={active})");
            }
            return $"displays={count} [{string.Join(" | ", parts)}]";
        }
#endif
    }
}
