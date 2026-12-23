using System;
using System.Collections.Generic;
using BluePrinceFramework.Scene;
using Il2Cpp;
using UnityEngine;

namespace BluePrinceFramework.Player
{
    public enum VanillaTool
    {
        PowerHammer,
        SledgeHammer,
        AnyHammer,
        Shovel,
        DetectorShovel,
        AnyShovel,
        WateringCan,
        BurningGlass,
        LockPick,
        Keycard,
        MagnifyingGlass,
        MetalDetector,
        Compass,
        JackHammer,
        DowsingRod
    }

    /// <summary>
    /// Cached, dirty-checked reader for Blue Prince's <c>/__SYSTEM/Inventory/Inventory (PickedUp)</c> list.
    /// Re-scans the native IL2CPP ArrayList ONLY when its item count or <see cref="GridManager.Instance"/>
    /// changes — turning 17 scattered O(N) IL2CPP string-marshaling loops into O(1) managed lookups.
    /// </summary>
    public static class PlayerInventoryService
    {
        private static IntPtr _cachedGridPtr = IntPtr.Zero;
        private static IntPtr _cachedProxyPtr = IntPtr.Zero;
        private static int _cachedListCount = -1;

        private static readonly HashSet<string> _exactNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly List<string> _normalizedList = new List<string>(32);
        private static readonly Dictionary<string, GameObject> _prefabCache = new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);

        public static void Reset()
        {
            _cachedGridPtr = IntPtr.Zero;
            _cachedProxyPtr = IntPtr.Zero;
            _cachedListCount = -1;
            _exactNames.Clear();
            _normalizedList.Clear();
            _prefabCache.Clear();
        }

        private static void EnsureFresh()
        {
            var gm = GridManager.Instance;
            IntPtr gridPtr = gm != null ? gm.Pointer : IntPtr.Zero;
            if (gridPtr != _cachedGridPtr)
            {
                Reset();
                _cachedGridPtr = gridPtr;
            }
            if (gridPtr == IntPtr.Zero) return;

            var proxy = GameSceneCache.GetInventoryPickedUpProxy();
            if (proxy == null || proxy.arrayList == null)
            {
                if (_cachedListCount != 0)
                {
                    _cachedProxyPtr = IntPtr.Zero;
                    _cachedListCount = 0;
                    _exactNames.Clear();
                    _normalizedList.Clear();
                }
                return;
            }

            IntPtr proxyPtr = proxy.Pointer;
            int count = proxy.arrayList.Count;
            if (proxyPtr == _cachedProxyPtr && count == _cachedListCount)
                return;

            _cachedProxyPtr = proxyPtr;
            _cachedListCount = count;
            _exactNames.Clear();
            _normalizedList.Clear();

            var list = proxy.arrayList;
            for (int i = 0; i < count; i++)
            {
                var entry = list[i];
                if (entry == null) continue;
                var go = entry.TryCast<GameObject>();
                string raw = go != null ? go.name : entry.ToString();
                if (string.IsNullOrWhiteSpace(raw)) continue;

                string clean = NormalizeItemName(raw);
                if (clean.Length == 0) continue;

                _exactNames.Add(clean);
                _normalizedList.Add(clean);
            }
        }

        private static string NormalizeItemName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string s = raw.Trim();
            int cloneIdx = s.IndexOf("(Clone)", StringComparison.OrdinalIgnoreCase);
            if (cloneIdx >= 0) s = s.Substring(0, cloneIdx).Trim();
            return s;
        }

        /// <summary>
        /// Returns true if the player currently carries an item matching <paramref name="canonicalName"/>
        /// (exact normalized match first, then case-insensitive substring fallback to preserve vanilla naming quirks).
        /// </summary>
        public static bool HasItem(string canonicalName)
        {
            if (string.IsNullOrWhiteSpace(canonicalName)) return false;
            EnsureFresh();
            if (_normalizedList.Count == 0) return false;

            if (_exactNames.Contains(canonicalName))
                return true;

            for (int i = 0; i < _normalizedList.Count; i++)
            {
                if (_normalizedList[i].IndexOf(canonicalName, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        public static bool HasAnyItem(params string[] canonicalNames)
        {
            if (canonicalNames == null || canonicalNames.Length == 0) return false;
            EnsureFresh();
            if (_normalizedList.Count == 0) return false;

            for (int i = 0; i < canonicalNames.Length; i++)
            {
                if (HasItem(canonicalNames[i]))
                    return true;
            }
            return false;
        }

        public static bool HasTool(VanillaTool tool)
        {
            return tool switch
            {
                VanillaTool.PowerHammer => HasItem("POWER HAMMER") || HasItem("POWERHAMMER"),
                VanillaTool.SledgeHammer => HasItem("SLEDGE HAMMER") || HasItem("SLEDGEHAMMER"),
                VanillaTool.AnyHammer => HasTool(VanillaTool.PowerHammer) || HasTool(VanillaTool.SledgeHammer),
                VanillaTool.Shovel => HasItem("SHOVEL"),
                VanillaTool.DetectorShovel => HasItem("DETECTOR SHOVEL"),
                VanillaTool.AnyShovel => HasItem("SHOVEL") || HasTool(VanillaTool.JackHammer),
                VanillaTool.WateringCan => HasItem("WATERING CAN"),
                VanillaTool.BurningGlass => HasItem("BURNING GLASS"),
                VanillaTool.LockPick => HasItem("LOCK PICK"),
                VanillaTool.Keycard => HasItem("KEYCARD"),
                VanillaTool.MagnifyingGlass => HasItem("MAGNIFYING GLASS"),
                VanillaTool.MetalDetector => HasItem("METAL DETECTOR"),
                VanillaTool.Compass => HasItem("COMPASS"),
                VanillaTool.JackHammer => HasItem("JACK HAMMER") || HasItem("JACKHAMMER"),
                VanillaTool.DowsingRod => HasItem("DOWSING ROD"),
                _ => false
            };
        }

        public static int PickedUpCount
        {
            get
            {
                EnsureFresh();
                return _normalizedList.Count;
            }
        }

        /// <summary>
        /// Cached lookup for a canonical vanilla prefab by exact name (preferring non-scene prefabs).
        /// </summary>
        public static GameObject FindVanillaPrefabByName(string exactName)
        {
            if (string.IsNullOrEmpty(exactName)) return null;
            if (_prefabCache.TryGetValue(exactName, out var cached) && cached != null)
                return cached;

            var all = Resources.FindObjectsOfTypeAll<GameObject>(); // perf-ok: one-shot cached per prefab name
            GameObject fallback = null;
            for (int i = 0; i < all.Length; i++)
            {
                var go = all[i];
                if (go == null) continue;
                if (!string.Equals(go.name, exactName, StringComparison.OrdinalIgnoreCase)) continue;
                if (!go.scene.IsValid() && go.transform.parent == null)
                {
                    _prefabCache[exactName] = go;
                    return go;
                }
                if (fallback == null) fallback = go;
            }
            if (fallback != null)
                _prefabCache[exactName] = fallback;
            return fallback;
        }

        /// <summary>
        /// Grants a canonical vanilla item prefab into <c>Inventory (PickedUp)</c> and optionally adds its
        /// Blueprint HUD icon prefab into <c>Inventory Icons</c> and fires <c>UpdateIcons</c>.
        /// </summary>
        public static bool GrantVanillaItemPrefabs(GameObject pickedUpPrefab, GameObject iconPrefab = null)
        {
            if (pickedUpPrefab == null) return false;

            var pickedUpProxy = GameSceneCache.GetInventoryPickedUpProxy();
            var pickedUp = pickedUpProxy != null ? pickedUpProxy.arrayList : null;
            if (pickedUp == null)
            {
                var sys = GameObject.Find("/__SYSTEM");
                var pTf = sys != null ? sys.transform.Find("Inventory/Inventory (PickedUp)") : null;
                if (pTf != null)
                {
                    var proxies = pTf.GetComponents<PlayMakerArrayListProxy>();
                    for (int i = 0; i < proxies.Length; i++)
                    {
                        if (proxies[i] != null && string.Equals(proxies[i].referenceName, "PickedUp", StringComparison.OrdinalIgnoreCase))
                        {
                            pickedUp = proxies[i].arrayList;
                            break;
                        }
                    }
                    if (pickedUp == null && proxies.Length > 0)
                        pickedUp = proxies[0]?.arrayList;
                }
            }
            if (pickedUp == null) return false;

            pickedUp.Add(pickedUpPrefab);
            _cachedListCount = -1; // Force immediate refresh on next HasItem query

            if (iconPrefab != null)
            {
                var uiCam = GameObject.Find("/UI OVERLAY CAM");
                var invUiTf = uiCam != null ? uiCam.transform.Find("MENU/Blue Print /Inventory") : null;
                if (invUiTf != null)
                {
                    var proxies = invUiTf.GetComponents<PlayMakerArrayListProxy>();
                    for (int i = 0; i < proxies.Length; i++)
                    {
                        var px = proxies[i];
                        if (px == null || px.arrayList == null) continue;
                        if (!string.Equals(px.referenceName, "Inventory Icons", StringComparison.OrdinalIgnoreCase)) continue;
                        px.arrayList.Add(iconPrefab);
                        break;
                    }

                    var fsms = invUiTf.GetComponents<PlayMakerFSM>();
                    for (int i = 0; i < fsms.Length; i++)
                    {
                        if (fsms[i] != null && fsms[i].Fsm.HasEvent("UpdateIcons"))
                            fsms[i].SendEvent("UpdateIcons");
                    }
                }
            }

            return true;
        }
    }
}
