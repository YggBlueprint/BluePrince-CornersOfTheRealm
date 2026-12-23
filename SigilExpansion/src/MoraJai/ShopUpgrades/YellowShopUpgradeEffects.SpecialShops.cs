using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using BluePrinceExpansion.World;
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
    public sealed partial class YellowShopUpgrades
    {
        // ============================================================================================
        // 2B. ENTRANCE HALL SOUVENIR GIFT-WRAPPED PARCEL (SOUVENIR GIFT SHOP V1)
        // ============================================================================================

        private void TrySpawnOrFallbackEntranceSouvenirParcel(float now)
        {
            if (TrySpawnEntranceSouvenirParcel())
                return;

            _souvenirParcelSpawnRetries++;
            if (_souvenirParcelSpawnRetries < 6)
            {
                _nextSouvenirParcelSpawnRetry = now + 1.0f;
                return;
            }

            // Fallback only if Entrance Hall package template was somehow unavailable after 6 retries
            bool giveKeys = UnityEngine.Random.Range(0, 2) == 1;
            if (giveKeys) GameBridge.Give("Keys", 2, sound: true);
            else GameBridge.Give("Gems", 1, sound: true);
            string rewardText = giveKeys ? "+2 Keys" : "+1 Gem";
            _souvenirParcelOpenedToday = true;
            _saveData.PendingSouvenirParcelDay = 0;
            SaveUpgradedShopsForSlot();
            ExpansionCore.Log.Warning($"[YellowShopUpgrades] Entrance Hall Souvenir Parcel fallback delivery: {rewardText}.");
        }

        private bool TrySpawnEntranceSouvenirParcel()
        {
            if (_souvenirParcelRoot != null) return true;

            var eh = ExpansionSceneCache.GetEntranceHall();
            if (eh == null) return false;

            Transform gameplay = eh.transform.Find("_GAMEPLAY") ?? eh.transform;
            var existing = gameplay.Find(SouvenirParcelObjectName);
            if (existing != null) Object.Destroy(existing.gameObject);

            Transform deliveryPkg = gameplay.Find("No Contact Delivery/Delivery L4/HERO PACKAGE clickable");
            Transform closedSrc = deliveryPkg != null ? deliveryPkg.Find("L4 - HERO PACKAGE MESH") : null;
            Transform openSrc = deliveryPkg != null ? deliveryPkg.Find("L4 - OPEN PACKAGE") : null;
            if (closedSrc == null)
                return false;

            try
            {
                var root = new GameObject(SouvenirParcelObjectName);
                root.layer = 10; // Clickable
                root.transform.SetParent(gameplay, false);

                // Place on the 2nd chair on the right just past the Entrance Hall front doors (Cube (4): X=[36.26..36.81], Z=[8.20..8.64]),
                // directly adjacent to Mail Room's No Contact Delivery chair (Cube (5): Z=[6.70..7.14], seat Y=0.569).
                // Forward-centered at X=36.32 so the opened box's back flap clears the wooden chair backrest slats cleanly.
                Vector3 worldPos = new Vector3(36.32f, 0.569f, 8.39f);

                root.transform.position = worldPos;
                root.transform.rotation = Quaternion.Euler(0f, -84f, 0f);
                root.transform.localScale = Vector3.one;

                // 1. Clone canonical closed parcel mesh (remove Mail Room Synka packing slip; force renderers enabled!)
                var closedClone = Object.Instantiate(closedSrc.gameObject, root.transform, false);
                closedClone.name = "SouvenirParcel_Closed";
                closedClone.SetActive(true);
                StripComponentsForWorldProp(closedClone);

                var slip = closedClone.transform.Find("PACKING SLIP (1)");
                if (slip != null) Object.Destroy(slip.gameObject);

                closedClone.transform.localPosition = Vector3.zero;
                closedClone.transform.localRotation = Quaternion.identity;
                // Sized to sit naturally on the vestibule chair upholstery (~0.34m x 0.20m x 0.34m)
                closedClone.transform.localScale = new Vector3(0.46f, 0.62f, 0.52f);
                ForceEnableAllRenderers(closedClone, litLayer: 12);
                SnapPropBottomToWorldY(closedClone, worldPos.y);

                // 2. Clone canonical open parcel mesh (with packing peanuts inside), hidden until clicked
                GameObject openClone = null;
                if (openSrc != null)
                {
                    openClone = Object.Instantiate(openSrc.gameObject, root.transform, false);
                    openClone.name = "SouvenirParcel_Open";
                    openClone.SetActive(true);
                    StripComponentsForWorldProp(openClone);
                    openClone.transform.localPosition = Vector3.zero;
                    openClone.transform.localRotation = Quaternion.Euler(0f, 40f, 0f);
                    openClone.transform.localScale = new Vector3(0.41f, 0.58f, 0.39f);
                    ForceEnableAllRenderers(openClone, litLayer: 12);
                    SnapPropBottomToWorldY(openClone, worldPos.y);
                    openClone.SetActive(false);
                }

                // 3. Clickable collider sized cleanly around the closed parcel on the chair
                var bc = root.AddComponent<BoxCollider>();
                bc.center = new Vector3(0f, 0.12f, 0f);
                bc.size = new Vector3(0.38f, 0.26f, 0.38f);
                bc.isTrigger = true;
                bc.enabled = true;

                _souvenirParcelRoot = root;
                _souvenirParcelClosedGo = closedClone;
                _souvenirParcelOpenGo = openClone;
                _souvenirParcelCollider = bc;
                _souvenirParcelHovered = false;

                ExpansionCore.DebugInfo($"[YellowShopUpgrades] Spawned Souvenir Gift-Wrapped Parcel on Entrance Hall vestibule chair at {worldPos}.");
                return true;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[YellowShopUpgrades] Failed spawning Entrance Hall Souvenir Parcel: {ex.Message}");
                return false;
            }
        }

        private static void StripComponentsForWorldProp(GameObject go)
        {
            if (go == null) return;
            var fsms = go.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++)
                if (fsms[i] != null) Object.Destroy(fsms[i]);
            var cols = go.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++)
                if (cols[i] != null) Object.Destroy(cols[i]);
        }

        private static void ForceEnableAllRenderers(GameObject go, int litLayer = -1)
        {
            if (go == null) return;
            var renderers = go.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null) continue;
                r.gameObject.SetActive(true);
                r.enabled = true;
                if (litLayer >= 0)
                {
                    string n = r.gameObject.name ?? "";
                    if (n.IndexOf("OUT_", StringComparison.OrdinalIgnoreCase) < 0)
                        r.gameObject.layer = litLayer;
                }
            }
        }

        private static void SnapPropBottomToWorldY(GameObject go, float targetFloorY)
        {
            if (go == null) return;
            var renderers = go.GetComponentsInChildren<Renderer>(true);
            float minY = float.MaxValue;
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null || !r.enabled) continue;
                var b = r.bounds;
                if (b.size.sqrMagnitude < 1e-6f) continue;
                if (b.min.y < minY) minY = b.min.y;
            }
            if (minY < float.MaxValue)
            {
                float dy = targetFloorY - minY;
                go.transform.position += new Vector3(0f, dy, 0f);
            }
        }

        private void SetSouvenirParcelHover(bool hovering)
        {
            if (_souvenirParcelHovered == hovering) return;
            _souvenirParcelHovered = hovering;
            NativeBlueprintUi.SetWorldHoverCursor(SouvenirParcelHoverKey, hovering);
        }

        private void TickEntranceSouvenirParcelInteraction()
        {
            if (_souvenirParcelRoot == null || _souvenirParcelCollider == null || _souvenirParcelOpenedToday)
            {
                SetSouvenirParcelHover(false);
                return;
            }

            if (NativeItemFoundShowcase.IsActive || NativeBlueprintUi.HasActiveModal ||
                NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen() || NativeDocumentHelper.IsDocumentOpen())
            {
                SetSouvenirParcelHover(false);
                return;
            }

            if (_cachedMainCam == null)
                _cachedMainCam = Camera.main;
            if (_cachedMainCam == null)
            {
                SetSouvenirParcelHover(false);
                return;
            }

            // O(1) squared-distance gate before single-collider raycast (zero allocation!)
            Vector3 camPos = _cachedMainCam.transform.position;
            Vector3 parcelPos = _souvenirParcelRoot.transform.position;
            if ((camPos - parcelPos).sqrMagnitude > 16f)
            {
                SetSouvenirParcelHover(false);
                return;
            }

            var ray = new Ray(camPos, _cachedMainCam.transform.forward);
            bool hit = _souvenirParcelCollider.Raycast(ray, out var parcelHit, 3.6f);
            if (hit && parcelHit.distance > 0.16f &&
                Physics.Raycast(ray, out var solidHit, parcelHit.distance - 0.10f, ~(1 << 2 | 1 << 10), QueryTriggerInteraction.Ignore))
            {
                if (solidHit.collider != null && !solidHit.collider.bounds.Contains(parcelHit.point))
                    hit = false;
            }
            SetSouvenirParcelHover(hit);

            if (hit && Time.unscaledTime >= _ignoreClicksUntil && (Input.GetMouseButtonDown(0) || Input.GetKeyDown(KeyCode.E)))
            {
                OpenEntranceSouvenirParcel();
            }
        }

        private void OpenEntranceSouvenirParcel(int forcedRoll = -1)
        {
            if (_souvenirParcelOpenedToday) return;
            _souvenirParcelOpenedToday = true;
            SetSouvenirParcelHover(false);

            if (_souvenirParcelCollider != null)
                _souvenirParcelCollider.enabled = false;
            if (_souvenirParcelClosedGo != null)
                _souvenirParcelClosedGo.SetActive(false);
            if (_souvenirParcelOpenGo != null)
            {
                _souvenirParcelOpenGo.SetActive(true);
                ForceEnableAllRenderers(_souvenirParcelOpenGo, litLayer: 12);
                if (_souvenirParcelRoot != null)
                    SnapPropBottomToWorldY(_souvenirParcelOpenGo, _souvenirParcelRoot.transform.position.y);
            }

            ExpansionAudioService.PlayOneShot2D("Organic Paper Book Open 01 C", 0.72f, 1.0f, MixerBus.Gameplay);
            string rewardText = SpawnSouvenirParcelPickups(forcedRoll);

            _saveData.PendingSouvenirParcelDay = 0;
            SaveUpgradedShopsForSlot();
            ExpansionCore.DebugInfo($"[YellowShopUpgrades] Opened Entrance Hall Souvenir Gift-Wrapped Parcel: spawned {rewardText}.");
        }

        private static readonly string[] GemPickupPrefabs = { "GEM DIAMOND", "GEM EMERALD", "GEM RUBY", "GEM SAPHIRE", "GEM SAPPHIRE" };
        private static readonly string[] KeyPickupPrefabsA = { "KEY A", "KEY B", "KEY C", "KEY D", "KEY E" };
        private static readonly string[] KeyPickupPrefabsB = { "KEY B", "KEY C", "KEY D", "KEY E", "KEY A" };

        private string SpawnSouvenirParcelPickups(int forcedRoll)
        {
            Vector3 boxBase = _souvenirParcelRoot != null ? _souvenirParcelRoot.transform.position : new Vector3(36.32f, 0.569f, 8.39f);
            int roll = (forcedRoll == 0 || forcedRoll == 1) ? forcedRoll : UnityEngine.Random.Range(0, 2);

            if (roll == 0)
            {
                // 1 physical Gem resting atop the packing peanuts inside the opened parcel
                Vector3 gemPos = boxBase + new Vector3(-0.01f, 0.165f, 0.0f);
                Quaternion gemRot = Quaternion.Euler(24f, 152f, -12f);
                Transform gem = TrySpawnFromPickupPool(GemPickupPrefabs, gemPos, gemRot);
                if (gem != null)
                    return $"1 physical Gem ('{gem.name}')";

                GameBridge.Give("Gems", 1, sound: true);
                return "+1 Gem (fallback)";
            }

            // 2 physical regular Keys resting side-by-side atop the packing peanuts inside the opened parcel
            int spawnedKeys = 0;
            Vector3 k1Pos = boxBase + new Vector3(-0.045f, 0.155f, -0.055f);
            Quaternion k1Rot = Quaternion.Euler(90f, 24f, 0f);
            if (TrySpawnFromPickupPool(KeyPickupPrefabsA, k1Pos, k1Rot) != null)
                spawnedKeys++;

            Vector3 k2Pos = boxBase + new Vector3(0.045f, 0.160f, 0.055f);
            Quaternion k2Rot = Quaternion.Euler(90f, -42f, 0f);
            if (TrySpawnFromPickupPool(KeyPickupPrefabsB, k2Pos, k2Rot) != null)
                spawnedKeys++;

            if (spawnedKeys < 2)
                GameBridge.Give("Keys", 2 - spawnedKeys, sound: true);

            return $"{spawnedKeys} physical regular Keys";
        }

        private static Transform TrySpawnFromPickupPool(string[] preferredNames, Vector3 worldPos, Quaternion worldRot)
        {
            try
            {
                var pool = PoolManager.Pools["Pickup"];
                if (pool == null || pool._prefabPools == null) return null;
                var list = pool._prefabPools;
                for (int p = 0; p < preferredNames.Length; p++)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        var pp = list[i];
                        if (pp == null || pp.prefab == null) continue;
                        if (string.Equals(pp.prefab.name, preferredNames[p], StringComparison.OrdinalIgnoreCase))
                            return pool.Spawn(pp.prefab, worldPos, worldRot);
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[YellowShopUpgrades] TrySpawnFromPickupPool failed: {ex.Message}");
            }
            return null;
        }

        private void DestroyEntranceSouvenirParcel()
        {
            if (_souvenirParcelRoot != null)
                Object.Destroy(_souvenirParcelRoot);
            _souvenirParcelRoot = null;
            _souvenirParcelClosedGo = null;
            _souvenirParcelOpenGo = null;
            _souvenirParcelCollider = null;
            SetSouvenirParcelHover(false);
        }


        // ============================================================================================
        // 7. SPECIAL UPGRADE MENU ROWS (BLACK-MARKET, JOYA'S, TINKER'S, SCHOLAR'S, FORBIDDEN, GIFT SHOP)
        // ============================================================================================

        private bool TryGetSpecialMenuRowSpec(
            string shopKey,
            out string label,
            out string priceText,
            out bool soldOut,
            out bool isForbiddenStyle)
        {
            label = null;
            priceText = null;
            soldOut = false;
            isForbiddenStyle = false;

            int variant = GetShopUpgradeVariant(shopKey);
            if (variant <= 0) return false;

            if (shopKey == "COMMISSARY" && variant == 3 && _dailyBlackMarketTool != null)
            {
                label = _dailyBlackMarketTool.DisplayName;
                priceText = _dailyBlackMarketTool.PriceGold.ToString();
                soldOut = _blackMarketToolBoughtToday;
                return true;
            }
            if (shopKey == "KITCHEN" && variant == 3 && _dailyJoyaMeal != null)
            {
                label = _dailyJoyaMeal.MenuName;
                priceText = _dailyJoyaMeal.PriceGold.ToString();
                soldOut = _joyaMealBoughtToday;
                return true;
            }
            if (shopKey == "LOCKSMITH" && variant == 3 && _dailyTinkerContraption != null)
            {
                label = _dailyTinkerContraption.DisplayName;
                priceText = "20";
                soldOut = _tinkerContraptionBoughtToday;
                return true;
            }
            if (shopKey == "BOOKSHOP" && variant == 2)
            {
                label = "CELESTIAL ALMANAC";
                priceText = "10";
                soldOut = _celestialAlmanacBoughtToday;
                return true;
            }
            if (shopKey == "GIFTSHOP" && variant == 1)
            {
                label = "GIFT-WRAPPED PARCEL";
                priceText = "0";
                soldOut = _souvenirParcelTakenToday;
                return true;
            }
            if (shopKey == "GIFTSHOP" && variant == 3 && _cachedGiftSouvenirCount >= 3)
            {
                int pct = Math.Min(50, _cachedTrophyCount * 10);
                int price = Math.Max(1, (int)Math.Round(15 * (100 - pct) / 100.0));
                label = "MT. HOLLY SNOWGLOBE";
                priceText = price.ToString();
                soldOut = _snowglobeBoughtToday;
                return true;
            }

            return false;
        }

        private void TryPurchaseSpecialMenuRow(ShopMenuState state)
        {
            if (state == null) return;
            string key = state.Shop.Key;
            int variant = GetShopUpgradeVariant(key);

            // 1. Black-Market Commissary: 5th rare tool slot
            if (key == "COMMISSARY" && variant == 3 && !_blackMarketToolBoughtToday && _dailyBlackMarketTool != null)
            {
                int cost = _dailyBlackMarketTool.PriceGold;
                if (GameBridge.Count("Gold") < cost) { NativeItemFoundShowcase.PlaySoftClickSound(); return; }
                if (!GameBridge.Give("Gold", -cost, sound: true)) return;
                if (!GrantCatalogItemToInventory(_dailyBlackMarketTool))
                {
                    GameBridge.Give("Gold", cost, sound: false);
                    return;
                }
                _blackMarketToolBoughtToday = true;
                UpdateMenuVisualState(state);
                return;
            }

            // 2. Joya's Kitchen: Authentic Blessing of the Chef Special Meal (native graphics, description & effect!)
            if (key == "KITCHEN" && variant == 3 && !_joyaMealBoughtToday && _dailyJoyaMeal != null)
            {
                int mealCost = _dailyJoyaMeal.PriceGold;
                if (GameBridge.Count("Gold") < mealCost) { NativeItemFoundShowcase.PlaySoftClickSound(); return; }
                if (!GameBridge.Give("Gold", -mealCost, sound: true)) return;

                ApplyBlessingOfTheChefMealReward(_dailyJoyaMeal);
                _joyaMealBoughtToday = true;
                HideJoyaFeastHoverVisuals();
                UpdateMenuVisualState(state);
                return;
            }

            // 3. Tinker's Locksmith: Random Workshop Combined Contraption (20 Gold)
            if (key == "LOCKSMITH" && variant == 3 && !_tinkerContraptionBoughtToday && _dailyTinkerContraption != null)
            {
                const int contraptionCost = 20;
                if (GameBridge.Count("Gold") < contraptionCost) { NativeItemFoundShowcase.PlaySoftClickSound(); return; }
                if (!GameBridge.Give("Gold", -contraptionCost, sound: true)) return;
                if (!GrantCatalogItemToInventory(_dailyTinkerContraption))
                {
                    GameBridge.Give("Gold", contraptionCost, sound: false);
                    return;
                }
                _tinkerContraptionBoughtToday = true;
                UpdateMenuVisualState(state);
                return;
            }

            // 4. Scholar's Bookshop: Celestial Almanac (10 Gold -> +1 Star)
            if (key == "BOOKSHOP" && variant == 2 && !_celestialAlmanacBoughtToday)
            {
                const int almanacCost = 10;
                if (GameBridge.Count("Gold") < almanacCost) { NativeItemFoundShowcase.PlaySoftClickSound(); return; }
                if (!GameBridge.Give("Gold", -almanacCost, sound: true)) return;

                EnsureHudStarsActive();
                GameBridge.Give("Stars", 1, sound: true);
                _celestialAlmanacBoughtToday = true;
                UpdateMenuVisualState(state);
                return;
            }

            // 5. Souvenir Gift Shop: Free Gift-Wrapped Parcel (delivered to Entrance Hall tomorrow)
            if (key == "GIFTSHOP" && variant == 1 && !_souvenirParcelTakenToday)
            {
                int liveDay = GameBridge.Day();
                if (liveDay > 0) _currentDayNum = liveDay;
                _souvenirParcelTakenToday = true;
                _saveData.PendingSouvenirParcelDay = _currentDayNum;
                SaveUpgradedShopsForSlot();
                ExpansionAudioService.PlayOneShot2D("Organic Paper Book Open 01 C", 0.65f, 1.05f, MixerBus.Gameplay);
                UpdateMenuVisualState(state);
                ExpansionCore.DebugInfo($"[YellowShopUpgrades] Souvenir Gift Shop parcel claimed on Day {_currentDayNum} — will be delivered to Entrance Hall tomorrow.");
                return;
            }

            // 7. Patron's Gift Shop: Mt. Holly Snowglobe (15 Gold discounted by Trophies -> +1 Luck today)
            if (key == "GIFTSHOP" && variant == 3 && !_snowglobeBoughtToday && _cachedGiftSouvenirCount >= 3)
            {
                int pct = Math.Min(50, _cachedTrophyCount * 10);
                int price = Math.Max(1, (int)Math.Round(15 * (100 - pct) / 100.0));
                if (GameBridge.Count("Gold") < price) { NativeItemFoundShowcase.PlaySoftClickSound(); return; }
                if (!GameBridge.Give("Gold", -price, sound: true)) return;

                ApplySmallLuckBoost();
                _snowglobeBoughtToday = true;
                UpdateMenuVisualState(state);
            }
        }

        // ============================================================================================
        // 7b. JOYA'S KITCHEN — NATIVE BLESSING OF THE CHEF HOVER CARD, 3D DISH & MEAL EFFECTS
        // ============================================================================================

        private readonly List<GameObject> _hiddenVanillaKitchenDishes = new List<GameObject>(4);

        private void OnSpecialRowHoverChanged(ShopMenuState state, bool hovering)
        {
            if (state == null || state.Shop == null) return;

            if (state.Shop.Key == "GIFTSHOP")
            {
                int variant = GetShopUpgradeVariant("GIFTSHOP");
                if (hovering && (variant == 1 || (variant == 3 && _cachedGiftSouvenirCount >= 3)))
                {
                    bool purchased = variant == 1 ? _souvenirParcelTakenToday : _snowglobeBoughtToday;
                    ShowGiftshopHoverPopup(state.MenuGo, variant, purchased);
                }
                else
                {
                    HideGiftshopHoverPopup();
                }
                return;
            }

            if (state.Shop.Key != "KITCHEN" || GetShopUpgradeVariant("KITCHEN") != 3 || _dailyJoyaMeal == null)
            {
                if (!hovering) HideJoyaFeastHoverVisuals();
                return;
            }

            if (hovering && !_joyaMealBoughtToday)
            {
                EnsureJoyaFeastHoverCard(state.MenuGo, _dailyJoyaMeal);
                if (_joyaFeastFrameGo != null) _joyaFeastFrameGo.SetActive(true);
                if (_joyaFeastTextGo != null) _joyaFeastTextGo.SetActive(true);

                ShowJoyaFeastDish3D(_dailyJoyaMeal);
            }
            else
            {
                HideJoyaFeastHoverVisuals();
            }
        }

        private void HideJoyaFeastHoverVisuals()
        {
            if (_joyaFeastFrameGo != null && _joyaFeastFrameGo.activeSelf)
                _joyaFeastFrameGo.SetActive(false);
            if (_joyaFeastTextGo != null && _joyaFeastTextGo.activeSelf)
                _joyaFeastTextGo.SetActive(false);
            if (_joyaFeastDish3DGo != null && _joyaFeastDish3DGo.activeSelf)
                _joyaFeastDish3DGo.SetActive(false);

            for (int i = 0; i < _hiddenVanillaKitchenDishes.Count; i++)
            {
                var go = _hiddenVanillaKitchenDishes[i];
                if (go != null) go.SetActive(true);
            }
            _hiddenVanillaKitchenDishes.Clear();
        }

        private void DestroyJoyaFeastUiClones()
        {
            HideJoyaFeastHoverVisuals();
            if (_joyaFeastFrameGo != null) { Object.Destroy(_joyaFeastFrameGo); _joyaFeastFrameGo = null; }
            if (_joyaFeastTextGo != null) { Object.Destroy(_joyaFeastTextGo); _joyaFeastTextGo = null; }
            _joyaFeastTextBuiltFor = null;
        }

        private void EnsureJoyaFeastHoverCard(GameObject kitchenMenuGo, ChefFeastMealDef meal)
        {
            if (kitchenMenuGo == null || meal == null) return;

            Transform item4Tags = kitchenMenuGo.transform.Find("dish descriptions/Item 4 Tags");
            if (item4Tags == null) return;

            // 1. Clone native ornate Kitchen Menu card frame (FRAME TEMPLATE (1)) once
            if (_joyaFeastFrameGo == null)
            {
                var existing = item4Tags.Find("CotR_JoyaFeastFrame");
                if (existing != null)
                {
                    _joyaFeastFrameGo = existing.gameObject;
                }
                else
                {
                    Transform srcFrame = item4Tags.Find("FRAME TEMPLATE (1)");
                    if (srcFrame != null)
                    {
                        var clone = Object.Instantiate(srcFrame.gameObject, item4Tags, false);
                        clone.name = "CotR_JoyaFeastFrame";
                        clone.transform.localPosition = srcFrame.localPosition;
                        clone.transform.localRotation = srcFrame.localRotation;
                        clone.transform.localScale = srcFrame.localScale;
                        StripAllFsmsAndColliders(clone);

                        // Retitle "Today's Main Course" -> "Joya's Special Feast" and hide stray apostrophe
                        var headerTf = clone.transform.Find("Today's Main Course (1)");
                        var headerTmp = headerTf != null ? headerTf.GetComponent<TMP_Text>() : null;
                        if (headerTmp != null) headerTmp.text = "Joya's Special Feast";
                        var aposTf = clone.transform.Find("apostrophe (1)");
                        if (aposTf != null) aposTf.gameObject.SetActive(false);

                        clone.SetActive(false);
                        _joyaFeastFrameGo = clone;
                    }
                }
            }

            // 2. Clone native Blessing of the Chef dish text card from /UI OVERLAY CAM/FEAST Menu/Dinner TEXT/<FeastTextName>
            if (_joyaFeastTextGo != null && _joyaFeastTextBuiltFor == meal.FeastTextName)
                return;

            if (_joyaFeastTextGo != null)
            {
                Object.Destroy(_joyaFeastTextGo);
                _joyaFeastTextGo = null;
            }

            var uiCam = GameObject.Find("/UI OVERLAY CAM");
            Transform srcText = uiCam != null
                ? uiCam.transform.Find("FEAST Menu/Dinner TEXT/" + meal.FeastTextName)
                : null;
            if (srcText == null)
            {
                ExpansionCore.Log.Warning($"[YellowShopUpgrades] Native FEAST Menu text '{meal.FeastTextName}' not found.");
                return;
            }

            // Position & scale match Kitchen Menu's own SALMON TEXT (1) / QUAIL TEXT (1) cards exactly!
            // (FEAST Menu/Dinner TEXT had parent scale 1.4731; Kitchen Menu puts that 1.4731 scale on each dish text root!)
            Transform refText = item4Tags.Find("SALMON TEXT (1)");
            Vector3 targetLocalPos = refText != null ? refText.localPosition : new Vector3(3.2826f, 0.6655f, -10.1822f);
            Vector3 targetLocalScale = refText != null ? refText.localScale : new Vector3(1.4731f, 1.4731f, 1.4731f);

            var textClone = Object.Instantiate(srcText.gameObject, item4Tags, false);
            textClone.name = "CotR_JoyaFeastText";
            textClone.transform.localPosition = targetLocalPos;
            textClone.transform.localRotation = Quaternion.identity;
            textClone.transform.localScale = targetLocalScale;
            StripAllFsmsAndColliders(textClone);

            // Canonical reset: ensure all nested renderers and TMP elements are active & enabled
            var renderers = textClone.GetComponentsInChildren<MeshRenderer>(true);
            for (int i = 0; i < renderers.Length; i++)
                if (renderers[i] != null) renderers[i].enabled = true;

            textClone.SetActive(false);
            _joyaFeastTextGo = textClone;
            _joyaFeastTextBuiltFor = meal.FeastTextName;
        }

        private static Material _cachedOutlineMat;

        private static Material GetVanillaOutlineMaterial()
        {
            if (_cachedOutlineMat != null) return _cachedOutlineMat;
            var all = Resources.FindObjectsOfTypeAll<Material>(); // perf-ok: one-shot on first Joya dish hover
            for (int i = 0; i < all.Length; i++)
            {
                var m = all[i];
                if (m != null && string.Equals(m.name, "Outline", StringComparison.OrdinalIgnoreCase))
                {
                    _cachedOutlineMat = m;
                    return m;
                }
            }
            return null;
        }

        private void ShowJoyaFeastDish3D(ChefFeastMealDef meal)
        {
            if (meal == null) return;
            var roomGo = ResolveLiveKitchenRoom();
            if (roomGo == null) return;

            Transform dishesRoot = roomGo.transform.Find("_GAMEPLAY/FOOD FOR SALE/DISHES");
            if (dishesRoot == null) return;

            if (_joyaFeastDish3DGo == null || _joyaFeastDishBuiltForRoom != roomGo || _joyaFeastDishBuiltForMeal != meal.MenuName)
            {
                if (_joyaFeastDish3DGo != null)
                {
                    Object.Destroy(_joyaFeastDish3DGo);
                    _joyaFeastDish3DGo = null;
                }

                var engines = ExpansionSceneCache.GetRoomEngines();
                var mainMat = GetFakeGuardMaterial();
                if (engines == null || mainMat == null) return;

                var (dishMesh, autoOut) = GameBridge.LoadVanillaMesh(engines.transform, "DINING ROOM", meal.DishMeshName);
                Mesh dishOutMesh = autoOut;
                if (dishOutMesh == null && !string.IsNullOrEmpty(meal.DishOutlineMeshName))
                    dishOutMesh = GameBridge.LoadVanillaMesh(engines.transform, "DINING ROOM", meal.DishOutlineMeshName).Main;

                var (trayMesh, trayOutMesh) = GameBridge.LoadVanillaMesh(engines.transform, "DINING ROOM", "Tray B");
                if (dishMesh == null && trayMesh == null) return;

                var outMat = GetVanillaOutlineMaterial();

                var root = new GameObject("CotR_JoyaFeastDish3D");
                root.transform.SetParent(dishesRoot, false);
                // Open marble Kitchen countertop centered in the right third of Kitchen Camera's view (100% unoccluded next to Joya's Special Feast card!)
                root.transform.localPosition = new Vector3(-1.26f, 1.045f, 1.15f);
                root.transform.localRotation = Quaternion.Euler(0f, 165f, 0f);
                root.transform.localScale = Vector3.one;

                // 1. Pedestal silver platter (Tray B is 0.637m wide x 0.263m tall -> scale 0.68 = 0.43m platter, top at Y=0.18m)
                const float trayScale = 0.68f;
                float trayTopY = 0f;
                if (trayMesh != null)
                {
                    var tb = trayMesh.bounds;
                    Vector3 trayPos = new Vector3(0f, -tb.min.y * trayScale, 0f);
                    trayTopY = (tb.max.y - tb.min.y) * trayScale;
                    CreateDishMeshChild(root.transform, "Tray", trayMesh, mainMat, 9, trayPos, Quaternion.identity, trayScale);
                    if (trayOutMesh != null && outMat != null)
                        CreateDishMeshChild(root.transform, "OUT_Tray", trayOutMesh, outMat, 27, trayPos, Quaternion.identity, trayScale);
                }

                // 2. Dish mesh auto-normalized to TargetWidthMeters (handles cm FBX meshes like Sloppy Jim 77x77x23 safely!)
                if (dishMesh != null)
                {
                    // Optional bowl under Golden Soup (already Y-up meters, matching soup coordinate frame!)
                    if (!string.IsNullOrEmpty(meal.ExtraBaseMeshName))
                    {
                        var (bowlMesh, bowlAutoOut) = GameBridge.LoadVanillaMesh(engines.transform, "DINING ROOM", meal.ExtraBaseMeshName);
                        Mesh bowlOut = bowlAutoOut;
                        if (bowlOut == null && !string.IsNullOrEmpty(meal.ExtraBaseOutName))
                            bowlOut = GameBridge.LoadVanillaMesh(engines.transform, "DINING ROOM", meal.ExtraBaseOutName).Main;

                        float s = 0.85f;
                        Vector3 pos = new Vector3(0f, trayTopY, 0f);
                        if (bowlMesh != null)
                        {
                            pos.y = trayTopY - bowlMesh.bounds.min.y * s;
                            CreateDishMeshChild(root.transform, "Bowl", bowlMesh, mainMat, 9, pos, Quaternion.identity, s);
                            if (bowlOut != null && outMat != null)
                                CreateDishMeshChild(root.transform, "OUT_Bowl", bowlOut, outMat, 27, pos, Quaternion.identity, s);
                        }
                        CreateDishMeshChild(root.transform, "Dish", dishMesh, mainMat, 9, pos, Quaternion.identity, s);
                        if (dishOutMesh != null && outMat != null)
                            CreateDishMeshChild(root.transform, "OUT_Dish", dishOutMesh, outMat, 27, pos, Quaternion.identity, s);
                    }
                    else
                    {
                        var b = dishMesh.bounds;
                        // Dining Room FBX meshes have negative Z upward (e.g. Sloppy Jim Z=[-23.17,-0.09], Fruit Cocktail Z=[-22.49,-6.52]);
                        // +90° around X maps y' = -z so they stand right-side up in Unity Y-up space!
                        Quaternion rot = meal.IsZUpFbx ? Quaternion.Euler(90f, 0f, 0f) : Quaternion.identity;
                        float horiz = meal.IsZUpFbx ? Math.Max(b.size.x, b.size.y) : Math.Max(b.size.x, b.size.z);
                        float scale = horiz > 0.001f ? (meal.TargetWidthMeters / horiz) : 1f;
                        // Clamp scale defensively so no corrupted bounds can ever blow up the mesh
                        if (scale > 2.0f) scale = 2.0f;
                        if (scale < 0.001f) scale = 0.001f;

                        Vector3 rotatedCenter = rot * b.center;
                        float minYAfterRot = Math.Min((rot * b.min).y, (rot * b.max).y) * scale;
                        Vector3 pos = new Vector3(-rotatedCenter.x * scale, trayTopY - minYAfterRot - 0.01f, -rotatedCenter.z * scale);
                        CreateDishMeshChild(root.transform, "Dish", dishMesh, mainMat, 9, pos, rot, scale);
                        // Only attach outline if its bounds match the dish's scale class (never mix meter & cm outlines!)
                        if (dishOutMesh != null && outMat != null)
                        {
                            var ob = dishOutMesh.bounds;
                            float oHoriz = meal.IsZUpFbx ? Math.Max(ob.size.x, ob.size.y) : Math.Max(ob.size.x, ob.size.z);
                            if (horiz > 0.001f && oHoriz > 0.5f * horiz && oHoriz < 1.5f * horiz)
                                CreateDishMeshChild(root.transform, "OUT_Dish", dishOutMesh, outMat, 27, pos, rot, scale);
                        }
                    }
                }

                _joyaFeastDish3DGo = root;
                _joyaFeastDishBuiltForRoom = roomGo;
                _joyaFeastDishBuiltForMeal = meal.MenuName;
            }

            if (_joyaFeastDish3DGo != null)
                _joyaFeastDish3DGo.SetActive(true);
        }

        private static void CreateDishMeshChild(Transform parent, string name, Mesh mesh, Material mat, int layer, Vector3 localPos, Quaternion localRot, float uniformScale)
        {
            var go = new GameObject(name);
            go.layer = layer;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = localRot;
            go.transform.localScale = new Vector3(uniformScale, uniformScale, uniformScale);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = layer == 27 ? ShadowCastingMode.Off : ShadowCastingMode.On;
            mr.receiveShadows = layer != 27;
        }

        private GameObject ResolveLiveKitchenRoom()
        {
            if (_lastKitchenRoomGo != null && _lastKitchenRoomGo.activeInHierarchy)
                return _lastKitchenRoomGo;
            var gm = GridManager.Instance;
            if (gm != null && gm.LastRoom != null &&
                gm.LastRoom.name.IndexOf("Kitchen", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                _lastKitchenRoomGo = gm.LastRoom.gameObject;
                return _lastKitchenRoomGo;
            }
            var inst = gm != null ? gm.InstantiatedRoomList : null;
            if (inst != null)
            {
                for (int i = 0; i < inst.Count; i++)
                {
                    var r = inst[i];
                    if (r != null && r.name.IndexOf("Kitchen", StringComparison.OrdinalIgnoreCase) >= 0 && r.transform.position.y > -50f)
                    {
                        _lastKitchenRoomGo = r.gameObject;
                        return _lastKitchenRoomGo;
                    }
                }
            }
            return null;
        }

        private static void StripAllFsmsAndColliders(GameObject root)
        {
            if (root == null) return;
            var fsms = root.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++)
                if (fsms[i] != null) Object.Destroy(fsms[i]);
            var cols = root.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++)
                if (cols[i] != null) Object.Destroy(cols[i]);
        }

        private void ApplyBlessingOfTheChefMealReward(ChefFeastMealDef meal)
        {
            if (meal == null) return;

            bool hasBonus = HasDraftedRoom(meal.BonusRoomToken);
            int totalAmount = meal.BaseAmount + (hasBonus ? meal.BonusAmount : 0);

            // Base +5 Steps on every Blessing of the Chef dish
            GameBridge.Give("Steps", meal.BaseSteps, sound: true);

            switch (meal.RewardKind)
            {
                case ChefMealReward.Keys:
                    GameBridge.Give("Keys", totalAmount, sound: true);
                    break;
                case ChefMealReward.Gems:
                    GameBridge.Give("Gems", totalAmount, sound: true);
                    break;
                case ChefMealReward.Gold:
                    GameBridge.Give("Gold", totalAmount, sound: true);
                    break;
                case ChefMealReward.Fruit:
                    SpawnChefFruitsInKitchen(totalAmount);
                    break;
                case ChefMealReward.DirtPile:
                    SpawnChefDirtPilesInKitchen(totalAmount);
                    break;
            }

            ExpansionCore.DebugInfo($"[YellowShopUpgrades] Joya's Kitchen served '{meal.MenuName}' (+{meal.BaseSteps} Steps, +{totalAmount} {meal.RewardKind}, bonusRoom '{meal.BonusRoomToken}'={hasBonus}).");
        }

        private void SpawnChefFruitsInKitchen(int count)
        {
            var roomGo = ResolveLiveKitchenRoom();
            if (roomGo == null)
            {
                // Fallback if Kitchen room reference is unavailable
                GameBridge.Give("Steps", count * 3, sound: false);
                return;
            }

            Vector3[] spots =
            {
                new Vector3(-0.35f, 1.07f,  0.85f),
                new Vector3(-0.12f, 1.07f,  0.98f),
                new Vector3( 0.14f, 1.07f,  0.86f),
                new Vector3( 0.36f, 1.07f,  0.99f),
            };

            int spawned = 0;
            for (int i = 0; i < count && i < spots.Length; i++)
            {
                string prefabName = ChefFruitPrefabNames[i % ChefFruitPrefabNames.Length];
                var prefab = FindVanillaPrefabByName(prefabName);
                if (prefab == null) continue;

                var inst = Object.Instantiate(prefab, roomGo.transform, false);
                inst.name = $"CotR_JoyaFruit_{i + 1}_{prefabName}";
                inst.transform.localPosition = spots[i];
                inst.transform.localRotation = Quaternion.Euler(0f, i * 67f, 0f);
                inst.SetActive(true);
                spawned++;
            }

            if (spawned == 0)
                GameBridge.Give("Steps", count * 3, sound: false);
        }

        private void SpawnChefDirtPilesInKitchen(int count)
        {
            var roomGo = ResolveLiveKitchenRoom();
            var diningPrefab = FindVanillaPrefabByName("Dining Room");
            Transform srcDirt = diningPrefab != null
                ? diningPrefab.transform.Find("_GAMEPLAY/FEAST BLESSING/Dirt Spread/DIRTPILE SPWN1")
                : null;
            if (roomGo == null || srcDirt == null) return;

            Vector3[] floorSpots =
            {
                new Vector3(-0.35f, 0.02f, 2.25f),
                new Vector3( 0.45f, 0.02f, 2.25f),
            };

            for (int i = 0; i < count && i < floorSpots.Length; i++)
            {
                var pile = Object.Instantiate(srcDirt.gameObject, roomGo.transform, false);
                pile.name = $"CotR_JoyaMudslideDirt_{i + 1}";
                pile.transform.localPosition = floorSpots[i];
                pile.transform.localRotation = Quaternion.Euler(0f, i * 110f, 0f);
                pile.transform.localScale = new Vector3(0.62f, 0.62f, 0.62f);
                pile.SetActive(true);
            }
        }

        private static bool HasDraftedRoom(string roomToken)
        {
            if (string.IsNullOrEmpty(roomToken)) return false;
            var gm = GridManager.Instance;
            var inst = gm != null ? gm.InstantiatedRoomList : null;
            if (inst == null) return false;
            for (int i = 0; i < inst.Count; i++)
            {
                var r = inst[i];
                if (r != null && r.transform.position.y > -50f &&
                    r.name.IndexOf(roomToken, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

#if DEBUG
        /// <summary>Debug helper for live-verifying Joya's Kitchen native Blessing of the Chef hover card &amp; 3D dish.</summary>
        public static bool PreviewJoyaFeastHoverDebug(bool hovering)
        {
            if (_instance == null) return false;
            for (int i = 0; i < _instance._menuStates.Count; i++)
            {
                var st = _instance._menuStates[i];
                if (st.Shop.Key == "KITCHEN")
                {
                    _instance.OnSpecialRowHoverChanged(st, hovering);
                    return true;
                }
            }
            return false;
        }
#endif

        // ============================================================================================
        // 7d. GIFT SHOP (v1 & v3) — NATIVE POP UP HOVER GRAPHICS & DESCRIPTIONS
        // ============================================================================================

        private const string GiftshopPopupObjectName = "CotR_GiftshopHoverPopup";
        private const string GiftshopSnowglobeResource = "BluePrinceExpansion.Props.giftshop_snowglobe.png";
        private const string GiftshopParcelResource = "BluePrinceExpansion.Props.giftshop_parcel.png";

        private GameObject _giftshopPopupGo;
        private TMP_Text _giftshopPopupTitleTmp;
        private TMP_Text _giftshopPopupSubtitleTmp;
        private TMP_Text _giftshopPopupBodyTmp;
        private GameObject _giftshopPopupPurchasedGo;
        private MeshRenderer _giftshopPopupArtRenderer;
        private Material _giftshopPopupArtMat;
        private float _giftshopPopupBaseTitleFontSize = 19f;

        private static Texture2D _giftshopSnowglobeTex;
        private static Texture2D _giftshopParcelTex;

        private void EnsureGiftshopHoverPopup(GameObject menuGo)
        {
            if (_giftshopPopupGo != null || menuGo == null) return;

            Transform popUpsTf = menuGo.transform.Find("POP UPS");
            if (popUpsTf == null) return;

            var existing = popUpsTf.Find(GiftshopPopupObjectName);
            if (existing != null)
                Object.Destroy(existing.gameObject);

            Transform templateTf = popUpsTf.Find("SWIM TRUNKS");
            if (templateTf == null) return;

            var clone = Object.Instantiate(templateTf.gameObject, popUpsTf, false);
            clone.name = GiftshopPopupObjectName;
            clone.transform.localPosition = Vector3.zero;
            clone.transform.localRotation = Quaternion.identity;
            clone.transform.localScale = Vector3.one;
            StripComponentsForMenuClone(clone);

            // Strip Swim Trunks 3D prop and Swim Bird decal plane — replace with our bespoke Layer-28 illustration quad
            var trunksMesh = clone.transform.Find("Swim Trunks");
            if (trunksMesh != null) Object.Destroy(trunksMesh.gameObject);
            var birdPlane = clone.transform.Find("Plane (2)");
            if (birdPlane != null) Object.Destroy(birdPlane.gameObject);

            var boardTf = clone.transform.Find("Board 1");
            if (boardTf != null)
            {
                boardTf.gameObject.SetActive(true);
                boardTf.gameObject.layer = 28;
            }

            var titleTf = clone.transform.Find("Item 1 Name");
            var subTf = clone.transform.Find("Item 1 Name (1)");
            var bodyTf = clone.transform.Find("Item 1 Name (2)");
            var ownedTf = clone.transform.Find("trunks OWNED");

            _giftshopPopupTitleTmp = titleTf != null ? titleTf.GetComponent<TMP_Text>() : null;
            _giftshopPopupSubtitleTmp = subTf != null ? subTf.GetComponent<TMP_Text>() : null;
            _giftshopPopupBodyTmp = bodyTf != null ? bodyTf.GetComponent<TMP_Text>() : null;
            _giftshopPopupPurchasedGo = ownedTf != null ? ownedTf.gameObject : null;

            if (_giftshopPopupTitleTmp != null)
            {
                _giftshopPopupBaseTitleFontSize = _giftshopPopupTitleTmp.fontSize > 0f ? _giftshopPopupTitleTmp.fontSize : 19f;
                // Nudge slightly left (8.76 -> 8.35) so longer 19-char titles center cleanly above the subtitle inside Board 1
                var lp = _giftshopPopupTitleTmp.transform.localPosition;
                _giftshopPopupTitleTmp.transform.localPosition = new Vector3(8.35f, lp.y, lp.z);
            }

            // Create clean Layer-28 illustration quad centered over the exact left-half Swim Trunks showcase area
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name = "CotR_GiftshopPopupArt";
            var quadCol = quad.GetComponent<Collider>();
            if (quadCol != null) Object.Destroy(quadCol);
            quad.layer = 28;
            quad.transform.SetParent(clone.transform, false);
            quad.transform.localPosition = new Vector3(9.40f, 1.66f, 2.44f);
            quad.transform.localRotation = Quaternion.identity;
            quad.transform.localScale = new Vector3(6.50f, 6.50f, 1f);

            var mr = quad.GetComponent<MeshRenderer>();
            if (mr != null)
            {
                if (_giftshopPopupArtMat == null)
                {
                    var sh = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Transparent");
                    _giftshopPopupArtMat = new Material(sh)
                    {
                        name = "CotR_GiftshopPopupArtMat",
                        hideFlags = HideFlags.DontUnloadUnusedAsset,
                        color = Color.white
                    };
                }
                mr.sharedMaterial = _giftshopPopupArtMat;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;
                _giftshopPopupArtRenderer = mr;
            }

            clone.SetActive(false);
            _giftshopPopupGo = clone;
        }

        private readonly struct GiftshopSpecialCardInfo
        {
            public readonly string Title;
            public readonly Color TitleColor;
            public readonly string Subtitle;
            public readonly string Body;
            public readonly string ArtResource;

            public GiftshopSpecialCardInfo(string title, Color titleColor, string subtitle, string body, string artResource)
            {
                Title = title;
                TitleColor = titleColor;
                Subtitle = subtitle;
                Body = body;
                ArtResource = artResource;
            }
        }

        private static GiftshopSpecialCardInfo GetGiftshopSpecialCardInfo(int variant)
        {
            if (variant == 1)
            {
                return new GiftshopSpecialCardInfo(
                    title: "GIFT-WRAPPED PARCEL",
                    titleColor: new Color(0.88f, 0.77f, 0.42f, 1f),
                    subtitle: "A complimentary delivery\nto THE ENTRANCE HALL",
                    body: "Compliments of the Gift Shop!\nDelivered to the Entrance Hall tomorrow.\n<size=4.5>\n(Look beside the front doors.)",
                    artResource: GiftshopParcelResource);
            }

            return new GiftshopSpecialCardInfo(
                title: "MT. HOLLY SNOWGLOBE",
                titleColor: new Color(0.486f, 0.808f, 1.0f, 1f),
                subtitle: "A collector's keepsake",
                body: "A miniature Mount Holly\nunder freshly fallen snow.\n<size=4.5>\nGrants a modest boost to Luck for the day.",
                artResource: GiftshopSnowglobeResource);
        }

        private void ShowGiftshopHoverPopup(GameObject menuGo, int variant, bool purchased)
        {
            EnsureGiftshopHoverPopup(menuGo);
            if (_giftshopPopupGo == null) return;

            // Ensure no stale vanilla POP UPS sibling overlaps our custom card
            Transform popUpsTf = menuGo != null ? menuGo.transform.Find("POP UPS") : null;
            if (popUpsTf != null)
            {
                for (int i = 0; i < popUpsTf.childCount; i++)
                {
                    var child = popUpsTf.GetChild(i).gameObject;
                    if (child != _giftshopPopupGo && child.activeSelf)
                        child.SetActive(false);
                }
            }

            var card = GetGiftshopSpecialCardInfo(variant);
            Texture2D tex = variant == 1
                ? LoadEmbeddedPopupTexture(ref _giftshopParcelTex, card.ArtResource, "CotR_GiftshopParcelTex")
                : LoadEmbeddedPopupTexture(ref _giftshopSnowglobeTex, card.ArtResource, "CotR_GiftshopSnowglobeTex");

            if (_giftshopPopupArtMat != null && tex != null)
            {
                _giftshopPopupArtMat.mainTexture = tex;
                _giftshopPopupArtMat.color = Color.white;
            }
            if (_giftshopPopupArtRenderer != null)
                _giftshopPopupArtRenderer.enabled = tex != null;

            if (_giftshopPopupTitleTmp != null)
            {
                _giftshopPopupTitleTmp.text = card.Title;
                _giftshopPopupTitleTmp.color = card.TitleColor;
                // Verified live against Board 1 right edge (x = 9.95 at z = 11.47) and vanilla SWIM TRUNKS (max.x = 9.125)
                _giftshopPopupTitleTmp.fontSize = variant == 1 ? 12.8f : 12.6f;
                _giftshopPopupTitleTmp.ForceMeshUpdate(true, true);
            }

            if (_giftshopPopupSubtitleTmp != null)
            {
                _giftshopPopupSubtitleTmp.text = card.Subtitle;
                _giftshopPopupSubtitleTmp.ForceMeshUpdate(true, true);
            }

            if (_giftshopPopupBodyTmp != null)
            {
                _giftshopPopupBodyTmp.text = card.Body;
                _giftshopPopupBodyTmp.ForceMeshUpdate(true, true);
            }

            if (_giftshopPopupPurchasedGo != null)
                _giftshopPopupPurchasedGo.SetActive(purchased);

            _giftshopPopupGo.SetActive(true);
        }

        private void HideGiftshopHoverPopup()
        {
            if (_giftshopPopupGo != null && _giftshopPopupGo.activeSelf)
                _giftshopPopupGo.SetActive(false);
        }

        private void DestroyGiftshopPopupClone()
        {
            HideGiftshopHoverPopup();
            if (_giftshopPopupGo != null)
            {
                Object.Destroy(_giftshopPopupGo);
                _giftshopPopupGo = null;
            }
            _giftshopPopupTitleTmp = null;
            _giftshopPopupSubtitleTmp = null;
            _giftshopPopupBodyTmp = null;
            _giftshopPopupPurchasedGo = null;
            _giftshopPopupArtRenderer = null;
        }

        private static Texture2D LoadEmbeddedPopupTexture(ref Texture2D cache, string resourceName, string texName)
        {
            if (cache != null) return cache;
            cache = BluePrinceFramework.Assets.EmbeddedAssetLoader.LoadTexture(
                Assembly.GetExecutingAssembly(), resourceName, mipChain: false, FilterMode.Bilinear, TextureWrapMode.Clamp);
            return cache;
        }

#if DEBUG
        /// <summary>Debug helper for live-verifying Gift Shop native hover popups (Snowglobe / Parcel).</summary>
        public static bool PreviewGiftshopSpecialHoverDebug(bool hovering, int overrideVariant = 0)
        {
            if (_instance == null) return false;
            for (int i = 0; i < _instance._menuStates.Count; i++)
            {
                var st = _instance._menuStates[i];
                if (st.Shop.Key == "GIFTSHOP")
                {
                    if (hovering && overrideVariant > 0)
                        _instance.ShowGiftshopHoverPopup(st.MenuGo, overrideVariant, false);
                    else
                        _instance.OnSpecialRowHoverChanged(st, hovering);
                    return true;
                }
            }
            return false;
        }
#endif

        // ============================================================================================
        // 7c. FORBIDDEN BOOKSHOP (v3) — INTERACTIBLE SPOOKY BLACK LEATHER TOME ON DISPLAY TABLE
        // ============================================================================================

        private static Material GetOrCreateTintedBequestMat(ref Material cache, string matName, Color tint, float specOpacity)
        {
            if (cache != null) return cache;
            var baseMat = GetFakeGuardMaterial();
            if (baseMat == null) return null;

            // Bequest Standard reads albedo directly from _ColorTex (ignoring _Color), so bake a 4x4 solid Color32 texture!
            var swatch = new Texture2D(4, 4, TextureFormat.RGBA32, false)
            {
                name = matName + "_Swatch",
                hideFlags = HideFlags.DontUnloadUnusedAsset,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Repeat
            };
            Color32 c32 = tint;
            var px = new Color32[16];
            for (int i = 0; i < 16; i++) px[i] = c32;
            swatch.SetPixels32(px);
            swatch.Apply(false, false);

            var mat = new Material(baseMat)
            {
                name = matName,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", tint);
            if (mat.HasProperty("_ColorTint")) mat.SetColor("_ColorTint", tint);
            if (mat.HasProperty("_SpecularOpacity")) mat.SetFloat("_SpecularOpacity", specOpacity);
            if (mat.HasProperty("_ColorTex")) mat.SetTexture("_ColorTex", swatch);
            if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", swatch);
            cache = mat;
            return mat;
        }

        private void SpawnForbiddenTomeInBookshop(Transform roomRoot)
        {
            if (roomRoot == null) return;
            var existing = roomRoot.Find(ForbiddenTomeObjectName);
            if (existing != null)
            {
                _forbiddenTomeRoot = existing.gameObject;
                _forbiddenTomeCollider = existing.GetComponent<BoxCollider>();
                _forbiddenTomeLight = existing.GetComponentInChildren<Light>(true);
                if (_forbiddenTomeTakenToday)
                {
                    if (_forbiddenTomeCollider != null) _forbiddenTomeCollider.enabled = false;
                    if (_forbiddenTomeLight != null) _forbiddenTomeLight.enabled = false;
                }
                return;
            }

            var engines = ExpansionSceneCache.GetRoomEngines();
            var blackLeather = GetOrCreateTintedBequestMat(ref _cachedBlackLeatherMat, "CotR_ForbiddenTomeLeather", new Color(0.08f, 0.07f, 0.09f, 1f), 0.06f);
            var crimsonRibbon = GetOrCreateTintedBequestMat(ref _cachedCrimsonRibbonMat, "CotR_ForbiddenTomeCrimson", new Color(0.54f, 0.06f, 0.08f, 1f), 0.05f);
            var brassMat = GetOrCreateTintedBequestMat(ref _cachedTarnishedBrassMat, "CotR_ForbiddenTomeBrass", new Color(0.64f, 0.49f, 0.20f, 1f), 0.14f);
            var outMat = GetVanillaOutlineMaterial();
            if (blackLeather == null) return;

            Mesh bookMesh = null;
            Mesh bookOutMesh = null;
            if (engines != null)
                (bookMesh, bookOutMesh) = GameBridge.LoadVanillaMesh(engines.transform, "LIBRARY", "Hero Book Low Poly");

            int layer1 = LayerMask.NameToLayer("Light Layer 1");
            if (layer1 < 0) layer1 = 11;

            var root = new GameObject(ForbiddenTomeObjectName);
            root.layer = layer1;
            root.transform.SetParent(roomRoot, false);
            // Verified in Bookshop.asset & sharedassets2: front-west corner edge book stack (Lantern_3, closest to both doors & counter)
            root.transform.localPosition = new Vector3(1.022f, 1.160f, 0.848f);
            root.transform.localRotation = Quaternion.Euler(0f, -28f, 0f);
            root.transform.localScale = Vector3.one;

            float bookW = 0.30f;
            float bookH = 0.075f;
            float bookD = 0.40f;

            if (bookMesh != null)
            {
                var b = bookMesh.bounds;
                float horiz = Math.Max(b.size.x, b.size.z);
                float xzScale = horiz > 0.001f ? (0.40f / horiz) : 1f;
                float yScale = xzScale * 1.45f;
                bookW = b.size.x * xzScale;
                bookH = b.size.y * yScale;
                bookD = b.size.z * xzScale;

                Vector3 meshPos = new Vector3(-b.center.x * xzScale, -b.min.y * yScale, -b.center.z * xzScale);
                Vector3 meshScale = new Vector3(xzScale, yScale, xzScale);

                var body = new GameObject("BlackLeatherTome");
                body.layer = layer1;
                body.transform.SetParent(root.transform, false);
                body.transform.localPosition = meshPos;
                body.transform.localRotation = Quaternion.identity;
                body.transform.localScale = meshScale;
                body.AddComponent<MeshFilter>().sharedMesh = bookMesh;
                var mr = body.AddComponent<MeshRenderer>();
                mr.sharedMaterial = blackLeather;
                mr.shadowCastingMode = ShadowCastingMode.On;
                mr.receiveShadows = true;

                if (bookOutMesh != null && outMat != null)
                {
                    var outline = new GameObject("OUT_BlackLeatherTome");
                    outline.layer = 27;
                    outline.transform.SetParent(root.transform, false);
                    outline.transform.localPosition = meshPos;
                    outline.transform.localRotation = Quaternion.identity;
                    outline.transform.localScale = meshScale;
                    outline.AddComponent<MeshFilter>().sharedMesh = bookOutMesh;
                    var omr = outline.AddComponent<MeshRenderer>();
                    omr.sharedMaterial = outMat;
                    omr.shadowCastingMode = ShadowCastingMode.Off;
                    omr.receiveShadows = false;
                }
            }
            else
            {
                // Fallback thick leather hardcover if Library mesh unavailable
                var fb = GameObject.CreatePrimitive(PrimitiveType.Cube);
                Object.Destroy(fb.GetComponent<Collider>());
                fb.name = "BlackLeatherTome";
                fb.layer = layer1;
                fb.transform.SetParent(root.transform, false);
                fb.transform.localPosition = new Vector3(0f, bookH * 0.5f, 0f);
                fb.transform.localScale = new Vector3(bookW, bookH, bookD);
                fb.GetComponent<MeshRenderer>().sharedMaterial = blackLeather;
            }

            // Sculpted Bequest brass filigree corner clasps, embossed diamond crimson sigil & draped silk bookmark ribbon
            var masterMat = World.TravelMementoDisplay.FindNativeMaterial(null, "Bequest__MasterMaterial");
            var tomeOrnaments = World.TravelMementoDisplay.SpawnSculptedPropLocal(
                "ForbiddenTomeOrnaments",
                "BluePrinceExpansion.Props.forbidden_tome_ornaments.obj",
                root.transform,
                new Vector3(0f, bookH, 0f),
                Quaternion.identity,
                masterMat,
                outMat,
                outlineThickness: 0.0008f,
                colliderSize: Vector3.zero,
                colliderCenter: Vector3.zero);
            if (tomeOrnaments != null)
            {
                tomeOrnaments.transform.localScale = new Vector3(
                    Mathf.Clamp(bookW / 0.30f, 0.72f, 1.35f),
                    1f,
                    Mathf.Clamp(bookD / 0.40f, 0.72f, 1.35f));
            }

            // Whisper-subtle eerie crimson glint above the unread tome (kept gentle so black leather never washes pink!)
            var lightGo = new GameObject("ForbiddenAuraLight");
            lightGo.layer = layer1;
            lightGo.transform.SetParent(root.transform, false);
            lightGo.transform.localPosition = new Vector3(0f, bookH + 0.22f, 0f);
            var lt = lightGo.AddComponent<Light>();
            lt.type = LightType.Point;
            lt.color = new Color(0.72f, 0.08f, 0.10f, 1f);
            lt.range = 0.75f;
            lt.intensity = _forbiddenTomeTakenToday ? 0f : 0.22f;
            lt.shadows = LightShadows.None;
            lt.enabled = !_forbiddenTomeTakenToday;

            // Dedicated interact collider on the book (queried directly via Collider.Raycast so Table Collider never blocks it!)
            var col = root.AddComponent<BoxCollider>();
            col.center = new Vector3(0f, bookH * 0.55f, 0f);
            col.size = new Vector3(Math.Max(0.36f, bookW + 0.08f), Math.Max(0.14f, bookH + 0.08f), Math.Max(0.44f, bookD + 0.08f));
            col.enabled = !_forbiddenTomeTakenToday;

            _forbiddenTomeRoot = root;
            _forbiddenTomeCollider = col;
            _forbiddenTomeLight = lt;
            ExpansionCore.DebugInfo("[YellowShopUpgrades] Placed spooky black leather Forbidden Tome atop the Bookshop display table.");
        }

        private void TickForbiddenTomeInteraction(float now)
        {
            if (_forbiddenTomeRoot == null || _forbiddenTomeCollider == null || !_forbiddenTomeCollider.enabled)
            {
                SetForbiddenTomeHover(false);
                return;
            }

            // Gentle eerie crimson pulse while unread
            if (_forbiddenTomeLight != null && _forbiddenTomeLight.enabled)
                _forbiddenTomeLight.intensity = 0.20f + 0.07f * Mathf.Sin(now * 2.0f);

            // Do not intercept hover/click when a shop menu or UI modal is open (cursor unlocked)
            if (Cursor.lockState != CursorLockMode.Locked || _wasDraftUiActive ||
                NativeBlueprintUi.HasActiveModal || NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen() ||
                NativeDocumentHelper.IsDocumentOpen())
            {
                SetForbiddenTomeHover(false);
                return;
            }

            var cam = ExpansionSceneCache.GetPlayerCamera();
            if (cam == null)
            {
                SetForbiddenTomeHover(false);
                return;
            }

            Vector3 delta = _forbiddenTomeRoot.transform.position - cam.transform.position;
            if (delta.sqrMagnitude > 4.6f * 4.6f)
            {
                SetForbiddenTomeHover(false);
                return;
            }

            Ray centerRay = new Ray(cam.transform.position, cam.transform.forward);
            bool hit = _forbiddenTomeCollider.Raycast(centerRay, out var tomeHit, 4.5f);
            if (hit && tomeHit.distance > 0.16f &&
                Physics.Raycast(centerRay, out var solidHit, tomeHit.distance - 0.10f, ~(1 << 2), QueryTriggerInteraction.Ignore))
            {
                if (solidHit.collider != null && solidHit.collider != _forbiddenTomeCollider &&
                    !solidHit.collider.bounds.Contains(tomeHit.point))
                    hit = false;
            }
            SetForbiddenTomeHover(hit);

            if (hit && Input.GetMouseButtonDown(0))
                InteractForbiddenTome();
        }

        private void SetForbiddenTomeHover(bool hovering)
        {
            if (_forbiddenTomeHovered == hovering) return;
            _forbiddenTomeHovered = hovering;
            NativeBlueprintUi.SetWorldHoverCursor(ForbiddenTomeHoverKey, hovering);
        }

        private bool InteractForbiddenTome()
        {
            if (_forbiddenTomeTakenToday) return false;
            if (GameBridge.Count("Steps") <= 10)
            {
                NativeItemFoundShowcase.PlaySoftClickSound();
                return false;
            }

            GameBridge.Give("Steps", -10, sound: true);
            _forbiddenTomeTakenToday = true;
            _forbiddenRareDraftPending = true;

            SetForbiddenTomeHover(false);
            if (_forbiddenTomeCollider != null) _forbiddenTomeCollider.enabled = false;
            if (_forbiddenTomeLight != null) _forbiddenTomeLight.enabled = false;
            if (_forbiddenTomeRoot != null)
                _forbiddenTomeRoot.transform.localRotation = Quaternion.Euler(0f, -12f, 0f);

            ExpansionAudioService.PlayOneShot2D("Organic Paper Book Open 01 C", 0.72f, 0.82f, MixerBus.Gameplay);
            NativeBlueprintUi.ShowCostTradeoffBanner(
                "FORBIDDEN", "TOME", "-10 STEPS     NEXT DRAFT: FREE RARE",
                holdSeconds: 2.8f,
                titleTint: new Color(0.96f, 0.48f, 0.48f, 1f));
            ExpansionCore.DebugInfo("[YellowShopUpgrades] Player read the Forbidden Tome on the Bookshop table (-10 Steps -> next draft guarantees Free Rare).");
            return true;
        }

#if DEBUG
        /// <summary>Debug helper for live-verifying the Forbidden Tome table interaction via debug tooling.</summary>
        public static bool InteractForbiddenTomeDebug()
        {
            return _instance != null && _instance.InteractForbiddenTome();
        }
#endif

    }
}
