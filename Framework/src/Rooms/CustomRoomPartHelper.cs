using System;
using System.Collections.Generic;
using BluePrinceFramework.Assets;
using Il2Cpp;
using UnityEngine;

namespace BluePrinceFramework.Rooms
{
    /// <summary>
    /// Reusable helpers for custom Blue Prince room controllers: fast O(depth) custom OBJ part &amp;
    /// collider lookups under <c>_CULLABLE</c> / <c>_COLLIDERS</c>, toon outline/ink adoption,
    /// and cached native material lookup.
    /// </summary>
    public static class CustomRoomPartHelper
    {
        private static IntPtr _matCacheGridPtr = IntPtr.Zero;
        private static readonly Dictionary<string, Material> _nativeMatCache =
            new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Locates <c>Custom &lt;baseName&gt;</c> under <paramref name="cullRoot"/> and automatically
        /// reparents sibling <c>OUT_Custom *</c> / <c>INK_Custom *</c> toon outline meshes onto it
        /// so animated, rotating, or hidden room parts never leave ghost silhouettes behind.
        /// </summary>
        public static Transform FindCustomPartAndAdoptOutlines(Transform cullRoot, string baseName)
        {
            if (cullRoot == null || string.IsNullOrEmpty(baseName)) return null;
            var vis = cullRoot.Find("Custom " + baseName);
            if (vis != null)
            {
                var outSib = cullRoot.Find("OUT_Custom " + baseName);
                if (outSib != null && outSib.parent != vis)
                    outSib.SetParent(vis, worldPositionStays: true);
                var inkSib = cullRoot.Find("INK_Custom " + baseName);
                if (inkSib != null && inkSib.parent != vis)
                    inkSib.SetParent(vis, worldPositionStays: true);
            }
            return vis;
        }

        public static Transform FindCustomColliderTransform(Transform collidersRoot, string baseName)
        {
            if (collidersRoot == null || string.IsNullOrEmpty(baseName)) return null;
            return collidersRoot.Find("Custom " + baseName + " Collider");
        }

        public static void DisableCustomCollider(Transform collidersRoot, string baseName)
        {
            var col = FindCustomColliderTransform(collidersRoot, baseName);
            if (col != null) col.gameObject.SetActive(false);
        }

        public static void SetActiveSafe(Transform tf, bool active)
        {
            if (tf != null && tf.gameObject.activeSelf != active)
                tf.gameObject.SetActive(active);
        }

        public static Renderer GetFirstRenderer(Transform tf)
        {
            if (tf == null) return null;
            return tf.GetComponent<Renderer>() ?? tf.GetComponentInChildren<Renderer>();
        }

        public static Transform FindCustomPart(Transform roomRoot, string partSlug)
        {
            if (roomRoot == null || string.IsNullOrEmpty(partSlug)) return null;
            string prefixed = "Custom " + partSlug;

            var cull = roomRoot.Find("_CULLABLE");
            if (cull != null)
            {
                var t = cull.Find(prefixed) ?? cull.Find(partSlug);
                if (t != null) return t;
            }

            var direct = roomRoot.Find(prefixed) ?? roomRoot.Find(partSlug);
            if (direct != null) return direct;

            var all = roomRoot.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
            {
                var tr = all[i];
                if (tr == null) continue;
                string n = tr.name ?? "";
                if (string.Equals(n, prefixed, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(n, partSlug, StringComparison.OrdinalIgnoreCase))
                    return tr;
            }
            return null;
        }

        public static Collider FindCustomCollider(Transform roomRoot, string partSlug)
        {
            if (roomRoot == null || string.IsNullOrEmpty(partSlug)) return null;
            string prefixed = "Custom " + partSlug;

            var colRoot = roomRoot.Find("_COLLIDERS");
            if (colRoot != null)
            {
                var t = colRoot.Find(prefixed) ?? colRoot.Find(partSlug);
                if (t != null)
                {
                    var c = t.GetComponent<Collider>();
                    if (c != null) return c;
                }
            }

            var part = FindCustomPart(roomRoot, partSlug);
            return part != null ? part.GetComponentInChildren<Collider>(true) : null;
        }

        public static Material FindNativeMaterial(string materialName)
        {
            if (string.IsNullOrEmpty(materialName)) return null;
            if (string.Equals(materialName, "Bequest__MasterMaterial", StringComparison.OrdinalIgnoreCase))
                return BequestMaterialLibrary.GetBequestMaster();
            if (string.Equals(materialName, "Outline", StringComparison.OrdinalIgnoreCase))
                return BequestMaterialLibrary.GetOutlineMaterial();

            var gm = GridManager.Instance;
            IntPtr ptr = gm != null ? gm.Pointer : IntPtr.Zero;
            if (ptr != _matCacheGridPtr)
            {
                _matCacheGridPtr = ptr;
                _nativeMatCache.Clear();
            }

            if (_nativeMatCache.TryGetValue(materialName, out var cached) && cached != null)
                return cached;

            var all = Resources.FindObjectsOfTypeAll<Material>(); // perf-ok: cached per scene/day by name
            for (int i = 0; i < all.Length; i++)
            {
                var m = all[i];
                if (m != null && string.Equals(m.name, materialName, StringComparison.OrdinalIgnoreCase))
                {
                    _nativeMatCache[materialName] = m;
                    return m;
                }
            }

            return null;
        }
    }
}
