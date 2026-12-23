using System;
using System.Collections.Generic;
using System.Reflection;
using BluePrinceRooms;
using HarmonyLib;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using Il2CppHutongGames.PlayMaker.Actions;
using Il2CppTMPro;
using UnityEngine;

namespace BluePrinceExpansion.Powers
{
    /// <summary>
    /// Arch Aries — Loyalty Card (Priority 20):
    /// Persistent 8-punch train-ticket card tracking shop purchases across days
    /// (including Gift Shop / Giftshop Menu). Every 8th purchase is FREE:
    /// - While any eligible store menu is open, displays the dynamically punched
    ///   Arch Aries Memento at horizontal-center, vertical-bottom so players can see
    ///   exactly how many purchases remain before their free one.
    /// - When 7 notches are punched (next purchase is FREE), clearly marks every active
    ///   shop price with a struck-through original cost + gold "FREE" label, and intercepts
    ///   the shop's PlayMaker `IntCompare(Gold, charge amount)` check so the 8th purchase
    ///   succeeds for 0 Gold even if the player holds less Gold than the listed price.
    /// </summary>
    public sealed class ArchAriesLoyaltyCard : IExpansionModule, ISigilPower
    {
        public string Name => "ArchAriesLoyaltyCard";
        public int Priority => 20;

        public RealmId Realm => RealmId.ArchAries;
        public string ShortSummary => "Persistent 8-punch shop ticket across days. Every 8th shop purchase is free.";
        public bool HasDirectActivation => false;
        public string ActivationButtonLabel => "Loyalty Card";

        private static readonly string[] EligibleShopMenuNames =
        {
            "Commissary Menu",
            "Kitchen Menu",
            "Showroom Menu",
            "Bookshop Menu",
            "Armory Menu",
            "Locksmith Menu",
            "Laundry Menu",
            "Giftshop Menu"
        };

        private static readonly string[] EligibleShopRoomKeywords =
        {
            "Commissary",
            "Kitchen",
            "Showroom",
            "Bookshop",
            "Armory",
            "Locksmith",
            "Laundry",
            "Giftshop",
            "Gift Shop"
        };

        private sealed class PriceSlot
        {
            public TMP_Text Tmp;
            public bool IsCompactTag;
            public bool Overridden;
            public string OriginalText;
            public string LastAppliedFreeText;
            public bool SavedWrapState;
            public bool OriginalWordWrap;
            public TextOverflowModes OriginalOverflow;
        }

        private sealed class ShopMenuCacheEntry
        {
            public GameObject MenuGo;
            public readonly List<PriceSlot> PriceSlots = new List<PriceSlot>();
            public readonly HashSet<IntPtr> FsmOwnerPtrs = new HashSet<IntPtr>();
            public bool HasAnyOverridden;
        }

        // Static Harmony bridge (fast-path single bool gate -> ~1ns when not armed!)
        private static ArchAriesLoyaltyCard _instance;
        private static volatile bool _freeShopInterceptArmed;
        private static HashSet<IntPtr> _armedOwnerPtrs;
        private static bool _harmonyPatched;

        private PlayMakerFSM _goldFsm;
        private FsmInt _goldVar;
        private readonly List<GameObject> _eligibleMenus = new List<GameObject>(8);
        private readonly Dictionary<IntPtr, ShopMenuCacheEntry> _menuCache = new Dictionary<IntPtr, ShopMenuCacheEntry>();

        private ShopMenuCacheEntry _activeEligibleEntry;
        private bool _hudShowing;
        private bool _menusResolved;
        private int _lastGold = -1;
        private float _nextMenuResolveTime;
        private float _nextGoldLookupTime;
        private float _eligibleShopGraceUntil;
        private float _suppressNextGoldDecreaseUntil;

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            try
            {
                _instance = this;
                PatchIntCompareIfNeeded(harmony);
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[ArchAriesLoyaltyCard] Initialize failed: {ex}");
            }
        }

        private static void PatchIntCompareIfNeeded(HarmonyLib.Harmony harmony)
        {
            if (_harmonyPatched || harmony == null) return;
            try
            {
                var target = typeof(IntCompare).GetMethod("OnEnter", BindingFlags.Public | BindingFlags.Instance);
                var prefix = typeof(ArchAriesLoyaltyCard).GetMethod(nameof(IntCompare_OnEnter_Prefix), BindingFlags.NonPublic | BindingFlags.Static);
                if (target != null && prefix != null)
                {
                    harmony.Patch(target, prefix: new HarmonyMethod(prefix));
                    _harmonyPatched = true;
                    ExpansionCore.DebugInfo("[ArchAriesLoyaltyCard] Patched PlayMaker IntCompare.OnEnter for 0-gold free purchases.");
                }
                else
                {
                    ExpansionCore.Log.Warning("[ArchAriesLoyaltyCard] Could not locate IntCompare.OnEnter; falling back to post-purchase refund.");
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[ArchAriesLoyaltyCard] IntCompare patch skipped (fallback active): {ex.Message}");
            }
        }

        private static void IntCompare_OnEnter_Prefix(IntCompare __instance)
        {
            // Fast-path: 1ns exit whenever player is not in an eligible shop with 7/7 punches ready
            if (!_freeShopInterceptArmed) return;

            try
            {
                if (__instance == null) return;
                var owner = __instance.Owner;
                if (owner == null) return;

                var ptrs = _armedOwnerPtrs;
                if (ptrs == null || !ptrs.Contains(owner.Pointer)) return;

                var int1 = __instance.integer1;
                var int2 = __instance.integer2;
                if (int1 == null || int2 == null) return;

                if (!string.Equals(int1.Name, "Gold", StringComparison.OrdinalIgnoreCase)) return;
                if (!string.Equals(int2.Name, "charge amount", StringComparison.OrdinalIgnoreCase)) return;
                if (int2.Value <= 0) return;

                int savedCost = int2.Value;
                int2.Value = 0;

                _freeShopInterceptArmed = false;
                _armedOwnerPtrs = null;
                _instance?.ConsumeFreePurchaseFromIntercept(savedCost);
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[ArchAriesLoyaltyCard] IntCompare prefix error: {ex.Message}");
            }
        }

        public void OnNewDay(int dayNumber)
        {
            try
            {
                RestoreAllMenuPrices();
                HideShopOverlayAndDisarm();

                _goldFsm = null;
                _goldVar = null;
                _eligibleMenus.Clear();
                _menuCache.Clear();
                _activeEligibleEntry = null;
                _menusResolved = false;
                _lastGold = -1;
                float now = Time.unscaledTime;
                _nextMenuResolveTime = now + 0.23f;
                _nextGoldLookupTime = now + 0.17f;
                _eligibleShopGraceUntil = 0f;
                _suppressNextGoldDecreaseUntil = 0f;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[ArchAriesLoyaltyCard] OnNewDay failed: {ex}");
            }
        }

        public void OnUpdate()
        {
            try
            {
                if (GridManager.Instance == null)
                {
                    if (_hudShowing || _freeShopInterceptArmed)
                        HideShopOverlayAndDisarm();
                    return;
                }

                float now = Time.unscaledTime;

                if (_goldVar == null && now >= _nextGoldLookupTime)
                {
                    _nextGoldLookupTime = now + 2.0f;
                    ResolveGoldCounter();
                }

                if (_goldVar == null) return;

                int currentGold = _goldVar.Value;
                if (_lastGold < 0)
                {
                    _lastGold = currentGold;
                    return;
                }

                if (!SigilManager.IsEquipped(RealmId.ArchAries))
                {
                    _lastGold = currentGold;
                    if (_hudShowing || _freeShopInterceptArmed || _activeEligibleEntry != null)
                    {
                        RestoreAllMenuPrices();
                        HideShopOverlayAndDisarm();
                        _activeEligibleEntry = null;
                    }
                    return;
                }

                if (!_menusResolved && now >= _nextMenuResolveTime)
                {
                    _nextMenuResolveTime = now + 1.5f;
                    ResolveShopMenusDirect();
                }

                GameObject openEligibleMenu = DetectOpenEligibleShopMenu(now);
                SyncActiveShopPresentation(openEligibleMenu);

                int delta = currentGold - _lastGold;
                if (delta == 0) return;

                _lastGold = currentGold;

                // Only trigger on Gold decreases while Arch Aries is equipped
                if (delta >= 0) return;
                if (now <= _suppressNextGoldDecreaseUntil) return;

                int spent = -delta;
                if (!IsEligibleShopPurchaseNow()) return;

                HandleShopPurchase(spent);
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[ArchAriesLoyaltyCard] OnUpdate failed: {ex}");
            }
        }


        public static bool IsEquipped => SigilManager.IsEquipped(RealmId.ArchAries);

        public static bool IsFreePurchaseReady =>
            SigilManager.IsEquipped(RealmId.ArchAries) &&
            ExpansionSaveState.Current.ArchAriesPunches >= 7;

        /// <summary>
        /// Records a purchase made in a custom C#-driven shop (e.g., Reddington Market stalls and
        /// Rainy Day Curios) when Arch Aries is equipped. Suppresses the passive Gold-delta watcher
        /// so the same purchase is never double-punched.
        /// </summary>
        public static bool RecordExternalShopPurchase(int originalCostGold, bool wasFreePurchase)
        {
            if (!SigilManager.IsEquipped(RealmId.ArchAries))
                return false;

            var inst = _instance;
            if (inst != null)
            {
                inst._suppressNextGoldDecreaseUntil = Time.unscaledTime + 0.35f;
                if (inst._goldVar != null)
                    inst._lastGold = inst._goldVar.Value;
            }

            if (wasFreePurchase)
            {
                ExpansionSaveState.Current.ArchAriesPunches = 0;
                ExpansionSaveState.Save();

                if (inst != null && inst._hudShowing)
                    NativeBlueprintUi.ShowArchAriesShopCard(0, triggerBounce: true);

                World.ExpansionAudioService.PlayOneShot2D("cash_register_cha_ching", 0.68f, 1.0f, World.MixerBus.Gameplay);
                ExpansionCore.DebugInfo($"[ArchAriesLoyaltyCard] 8th purchase FREE in external shop! Saved {originalCostGold} Gold.");
                return true;
            }

            int current = Mathf.Clamp(ExpansionSaveState.Current.ArchAriesPunches, 0, 7);
            int nextPunch = current + 1;
            if (nextPunch >= 8)
            {
                ExpansionSaveState.Current.ArchAriesPunches = 0;
                ExpansionSaveState.Save();

                if (originalCostGold > 0)
                    GameBridge.Give("Gold", originalCostGold, sound: true);
                if (inst != null && inst._goldVar != null)
                    inst._lastGold = inst._goldVar.Value;
                if (inst != null && inst._hudShowing)
                    NativeBlueprintUi.ShowArchAriesShopCard(0, triggerBounce: true);

                World.ExpansionAudioService.PlayOneShot2D("cash_register_cha_ching", 0.68f, 1.0f, World.MixerBus.Gameplay);
                ExpansionCore.DebugInfo($"[ArchAriesLoyaltyCard] 8th purchase FREE in external shop! Refunded {originalCostGold} Gold.");
                return true;
            }

            ExpansionSaveState.Current.ArchAriesPunches = nextPunch;
            ExpansionSaveState.Save();

            if (inst != null && inst._hudShowing)
                NativeBlueprintUi.ShowArchAriesShopCard(nextPunch, triggerBounce: true);

            World.ExpansionAudioService.PlayOneShot2D("Pickup&Clicks51 - ButtonPress", 0.52f, 1.05f, World.MixerBus.Gameplay);
            ExpansionCore.DebugInfo($"[ArchAriesLoyaltyCard] Punched {nextPunch}/8 in external shop (spent {originalCostGold} Gold).");
            return true;
        }

        public string GetStatusLine()
        {
            int punches = Mathf.Clamp(ExpansionSaveState.Current.ArchAriesPunches, 0, 7);
            return $"Loyalty Card: {punches}/8 punches (next free at 8)";
        }

        public bool CanActivateNow(out string reasonIfNot)
        {
            reasonIfNot = "Passive blessing — automatically punches on eligible shop purchases.";
            return false;
        }

        public void Activate() { }

        private void ResolveGoldCounter()
        {
            var goldGo = GameBridge.FindSceneObject("/__SYSTEM/HUD/Gold");
            if (goldGo == null) return;

            var fsms = goldGo.GetComponents<PlayMakerFSM>();
            for (int i = 0; i < fsms.Length; i++)
            {
                var v = fsms[i]?.FsmVariables?.FindFsmInt("GOLD");
                if (v != null)
                {
                    _goldFsm = fsms[i];
                    _goldVar = v;
                    return;
                }
            }
        }

        /// <summary>
        /// O(depth) direct lookup of all 8 eligible shop menus (including Giftshop Menu) under `/UI OVERLAY CAM`
        /// (finds inactive children with zero global scene scan).
        /// </summary>
        private void ResolveShopMenusDirect()
        {
            var uiCam = NativeBlueprintUi.UiCamera;
            if (uiCam == null) return;

            Transform uiRoot = uiCam.transform;
            _eligibleMenus.Clear();
            for (int i = 0; i < EligibleShopMenuNames.Length; i++)
            {
                Transform child = uiRoot.Find(EligibleShopMenuNames[i]);
                if (child != null)
                    _eligibleMenus.Add(child.gameObject);
            }

            if (_eligibleMenus.Count > 0)
                _menusResolved = true;
        }

        private GameObject DetectOpenEligibleShopMenu(float now)
        {
            for (int i = 0; i < _eligibleMenus.Count; i++)
            {
                var go = _eligibleMenus[i];
                if (go != null && go.activeInHierarchy)
                {
                    _eligibleShopGraceUntil = now + 1.25f;
                    return go;
                }
            }

            return null;
        }

        private void SyncActiveShopPresentation(GameObject openEligibleMenu)
        {
            if (openEligibleMenu == null)
            {
                if (_activeEligibleEntry != null)
                {
                    RestoreMenuPrices(_activeEligibleEntry);
                    _activeEligibleEntry = null;
                }

                // Custom C#-driven Reddington Gold shop (Rainy Day Curios) handles its own 0-gold
                // pricing & FREE labels; never show the Gold Loyalty Card in Reddington's Allowance shops.
                if (World.ReddingtonZoneController.IsGoldShopMenuOpen)
                {
                    _freeShopInterceptArmed = false;
                    _armedOwnerPtrs = null;

                    int redPunches = Mathf.Clamp(ExpansionSaveState.Current.ArchAriesPunches, 0, 7);
                    bool redObstructed = NativeBlueprintUi.HasActiveModalOtherThan(World.ReddingtonZoneController.ShopModalOwnerKeyPublic) ||
                                         NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen() ||
                                         World.NativeDocumentHelper.IsDocumentOpen();
                    if (redObstructed)
                    {
                        if (_hudShowing)
                        {
                            NativeBlueprintUi.HideArchAriesShopCard();
                            _hudShowing = false;
                        }
                    }
                    else
                    {
                        NativeBlueprintUi.ShowArchAriesShopCard(redPunches, triggerBounce: false);
                        _hudShowing = true;
                    }
                    return;
                }

                if (_hudShowing || _freeShopInterceptArmed)
                    HideShopOverlayAndDisarm();
                return;
            }

            var entry = GetOrBuildMenuCacheEntry(openEligibleMenu);
            if (_activeEligibleEntry != null && _activeEligibleEntry != entry)
                RestoreMenuPrices(_activeEligibleEntry);
            _activeEligibleEntry = entry;

            int punches = Mathf.Clamp(ExpansionSaveState.Current.ArchAriesPunches, 0, 7);
            bool freeReady = punches >= 7;

            // Arm/disarm the 0-gold PlayMaker IntCompare intercept
            _freeShopInterceptArmed = freeReady && entry != null && entry.FsmOwnerPtrs.Count > 0;
            _armedOwnerPtrs = _freeShopInterceptArmed ? entry.FsmOwnerPtrs : null;

            // Keep shop prices cleanly styled as FREE when ready, or restored immediately otherwise
            if (entry != null)
            {
                if (freeReady)
                    ApplyFreePricesToMenu(entry);
                else if (entry.HasAnyOverridden)
                    RestoreMenuPrices(entry);
            }

            // Show bottom-center Arch Aries Memento unless Blueprint / modal / document covers the shop
            bool obstructed = NativeBlueprintUi.HasActiveModal ||
                              NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen() ||
                              World.NativeDocumentHelper.IsDocumentOpen();
            if (obstructed)
            {
                if (_hudShowing)
                {
                    NativeBlueprintUi.HideArchAriesShopCard();
                    _hudShowing = false;
                }
            }
            else
            {
                NativeBlueprintUi.ShowArchAriesShopCard(punches, triggerBounce: false);
                _hudShowing = true;
            }
        }

        private void HideShopOverlayAndDisarm()
        {
            _freeShopInterceptArmed = false;
            _armedOwnerPtrs = null;
            if (_hudShowing)
            {
                NativeBlueprintUi.HideArchAriesShopCard();
                _hudShowing = false;
            }
        }

        private ShopMenuCacheEntry GetOrBuildMenuCacheEntry(GameObject menuGo)
        {
            if (menuGo == null) return null;
            IntPtr ptr = menuGo.Pointer;
            if (_menuCache.TryGetValue(ptr, out var existing))
                return existing;

            var entry = new ShopMenuCacheEntry { MenuGo = menuGo };
            entry.FsmOwnerPtrs.Add(ptr);

            // One-shot discovery on the first frame this specific shop menu is ever opened today
            var fsms = menuGo.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++)
            {
                var f = fsms[i];
                if (f != null && f.gameObject != null)
                    entry.FsmOwnerPtrs.Add(f.gameObject.Pointer);
            }

            bool isArmory = string.Equals(menuGo.name, "Armory Menu", StringComparison.OrdinalIgnoreCase);
            bool isGiftshop = string.Equals(menuGo.name, "Giftshop Menu", StringComparison.OrdinalIgnoreCase);
            var tmps = menuGo.GetComponentsInChildren<TMP_Text>(true);
            for (int i = 0; i < tmps.Length; i++)
            {
                var tmp = tmps[i];
                if (tmp == null || tmp.gameObject == null) continue;
                string n = tmp.gameObject.name ?? "";

                bool isPriceByName = n.IndexOf("Price", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isArmoryPrice = isArmory &&
                    (string.Equals(n, "8", StringComparison.Ordinal) ||
                     (tmp.transform.parent != null &&
                      string.Equals(tmp.transform.parent.name, "Default", StringComparison.OrdinalIgnoreCase) &&
                      TryExtractNumericPrice(tmp.text, out _)));

                if (!isPriceByName && !isArmoryPrice) continue;

                bool isCompactTag = isGiftshop || HasAncestorNamed(tmp.transform, menuGo.transform, "Price Tags");
                entry.PriceSlots.Add(new PriceSlot
                {
                    Tmp = tmp,
                    IsCompactTag = isCompactTag
                });
            }

            _menuCache[ptr] = entry;
            return entry;
        }

        private static bool HasAncestorNamed(Transform t, Transform stopAt, string targetName)
        {
            for (var p = t != null ? t.parent : null; p != null && p != stopAt; p = p.parent)
            {
                if (string.Equals(p.name, targetName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static void ApplyFreePricesToMenu(ShopMenuCacheEntry entry)
        {
            if (entry == null) return;
            for (int i = 0; i < entry.PriceSlots.Count; i++)
            {
                var slot = entry.PriceSlots[i];
                var tmp = slot.Tmp;
                if (tmp == null || tmp.gameObject == null || !tmp.gameObject.activeInHierarchy)
                    continue;

                string cur = tmp.text ?? "";
                if (slot.Overridden && string.Equals(cur, slot.LastAppliedFreeText, StringComparison.Ordinal))
                    continue;

                if (!TryExtractNumericPrice(cur, out string numericPart))
                    continue;

                slot.OriginalText = cur;
                if (!slot.SavedWrapState)
                {
                    slot.OriginalWordWrap = tmp.enableWordWrapping;
                    slot.OriginalOverflow = tmp.overflowMode;
                    slot.SavedWrapState = true;
                }

                bool darkInk = IsDarkInkText(tmp);
                string formatted;
                if (slot.IsCompactTag)
                {
                    formatted = darkInk
                        ? "<color=#9B6506>FREE</color>"
                        : "<color=#F7DC76>FREE</color>";
                }
                else
                {
                    formatted = darkInk
                        ? $"<color=#7A7468><s>{numericPart}</s></color>  <color=#9B6506>FREE</color>"
                        : $"<color=#9AA3B0><s>{numericPart}</s></color>  <color=#F7DC76>FREE</color>";
                }

                tmp.enableWordWrapping = false;
                tmp.overflowMode = TextOverflowModes.Overflow;
                tmp.text = formatted;
                slot.LastAppliedFreeText = formatted;
                slot.Overridden = true;
                entry.HasAnyOverridden = true;
            }
        }

        private static void RestoreMenuPrices(ShopMenuCacheEntry entry)
        {
            if (entry == null || !entry.HasAnyOverridden) return;
            for (int i = 0; i < entry.PriceSlots.Count; i++)
            {
                var slot = entry.PriceSlots[i];
                if (!slot.Overridden) continue;

                var tmp = slot.Tmp;
                if (tmp != null)
                {
                    if (string.Equals(tmp.text, slot.LastAppliedFreeText, StringComparison.Ordinal))
                        tmp.text = slot.OriginalText ?? "";
                    if (slot.SavedWrapState)
                    {
                        tmp.enableWordWrapping = slot.OriginalWordWrap;
                        tmp.overflowMode = slot.OriginalOverflow;
                    }
                }

                slot.Overridden = false;
                slot.LastAppliedFreeText = null;
            }
            entry.HasAnyOverridden = false;
        }

        private void RestoreAllMenuPrices()
        {
            foreach (var kv in _menuCache)
                RestoreMenuPrices(kv.Value);
        }

        private static bool IsDarkInkText(TMP_Text tmp)
        {
            if (tmp == null) return false;
            Color c = tmp.color;
            try
            {
                var mat = tmp.fontSharedMaterial;
                if (mat != null && mat.HasProperty("_FaceColor"))
                {
                    Color fc = mat.GetColor("_FaceColor");
                    c = new Color(c.r * fc.r, c.g * fc.g, c.b * fc.b, c.a * fc.a);
                }
            }
            catch { /* non-fatal */ }

            float luma = 0.299f * c.r + 0.587f * c.g + 0.114f * c.b;
            return luma < 0.45f;
        }

        private static bool TryExtractNumericPrice(string raw, out string numericPart)
        {
            numericPart = null;
            if (string.IsNullOrEmpty(raw)) return false;

            // Strip any TMP <...> tags and inspect trimmed visible characters (only bare positive integers)
            int start = -1;
            int end = -1;
            int value = 0;
            int digitCount = 0;
            bool inTag = false;
            bool hasTag = false;

            for (int i = 0; i < raw.Length; i++)
            {
                char ch = raw[i];
                if (ch == '<') { inTag = true; hasTag = true; continue; }
                if (ch == '>') { inTag = false; continue; }
                if (inTag) continue;
                if (char.IsWhiteSpace(ch)) continue;

                if (ch < '0' || ch > '9') return false;
                if (start < 0) start = i;
                end = i;
                value = value * 10 + (ch - '0');
                digitCount++;
                if (digitCount > 4) return false;
            }

            if (digitCount == 0 || value <= 0) return false;

            if (!hasTag && start == 0 && end == raw.Length - 1)
                numericPart = raw;
            else
                numericPart = value.ToString();
            return true;
        }

        private bool IsEligibleShopPurchaseNow()
        {
            float now = Time.unscaledTime;

            // Either an eligible shop menu is open (or just closed within grace window)
            if (now <= _eligibleShopGraceUntil) return true;

            // Or the player is standing inside one of the eligible shop rooms
            string roomName = ExpansionSceneCache.GetCurrentRoomName();
            if (!string.IsNullOrEmpty(roomName) && MatchesAnyKeyword(roomName, EligibleShopRoomKeywords))
                return true;

            return false;
        }

        private void ConsumeFreePurchaseFromIntercept(int savedCost)
        {
            ExpansionSaveState.Current.ArchAriesPunches = 0;
            ExpansionSaveState.Save();

            _suppressNextGoldDecreaseUntil = Time.unscaledTime + 0.35f;
            if (_goldVar != null) _lastGold = _goldVar.Value;

            if (_activeEligibleEntry != null)
                RestoreMenuPrices(_activeEligibleEntry);

            if (_hudShowing)
                NativeBlueprintUi.ShowArchAriesShopCard(0, triggerBounce: true);

            World.ExpansionAudioService.PlayOneShot2D("cash_register_cha_ching", 0.68f, 1.0f, World.MixerBus.Gameplay);
            ExpansionCore.DebugInfo($"[ArchAriesLoyaltyCard] 8th purchase FREE! Saved {savedCost} Gold (0-gold capable).");
        }

        private void HandleShopPurchase(int spent)
        {
            int current = Mathf.Clamp(ExpansionSaveState.Current.ArchAriesPunches, 0, 7);
            int nextPunch = current + 1;

            if (nextPunch >= 8)
            {
                ExpansionSaveState.Current.ArchAriesPunches = 0;
                ExpansionSaveState.Save();

                GameBridge.Give("Gold", spent, sound: true);
                if (_goldVar != null) _lastGold = _goldVar.Value;

                if (_activeEligibleEntry != null)
                    RestoreMenuPrices(_activeEligibleEntry);
                if (_hudShowing)
                    NativeBlueprintUi.ShowArchAriesShopCard(0, triggerBounce: true);

                World.ExpansionAudioService.PlayOneShot2D("cash_register_cha_ching", 0.68f, 1.0f, World.MixerBus.Gameplay);
                ExpansionCore.DebugInfo($"[ArchAriesLoyaltyCard] 8th purchase FREE! Refunded {spent} Gold.");
            }
            else
            {
                ExpansionSaveState.Current.ArchAriesPunches = nextPunch;
                ExpansionSaveState.Save();

                if (_activeEligibleEntry != null && nextPunch >= 7)
                    ApplyFreePricesToMenu(_activeEligibleEntry);
                if (_hudShowing)
                    NativeBlueprintUi.ShowArchAriesShopCard(nextPunch, triggerBounce: true);

                World.ExpansionAudioService.PlayOneShot2D("Pickup&Clicks51 - ButtonPress", 0.52f, 1.05f, World.MixerBus.Gameplay);
                ExpansionCore.DebugInfo($"[ArchAriesLoyaltyCard] Punched {nextPunch}/8 (spent {spent} Gold).");
            }
        }

        private static bool MatchesAnyKeyword(string text, string[] keywords)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < keywords.Length; i++)
            {
                if (text.IndexOf(keywords[i], StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }
    }
}
