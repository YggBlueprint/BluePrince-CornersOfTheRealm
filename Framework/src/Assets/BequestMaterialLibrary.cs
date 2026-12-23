using System;
using System.Collections.Generic;
using Il2Cpp;
using UnityEngine;

namespace BluePrinceFramework.Assets
{
    /// <summary>
    /// Cached library for Blue Prince's native <c>Bequest__MasterMaterial</c> and <c>Outline</c> shaders,
    /// solid-color helper textures, and consistent <c>_ColorTex</c> / <c>_SpecularOpacity</c> calibration.
    /// Eliminates redundant <see cref="Resources.FindObjectsOfTypeAll{T}"/> material scans across 37+ files.
    /// </summary>
    public static class BequestMaterialLibrary
    {
        private static IntPtr _cachedGridPtr = IntPtr.Zero;
        private static Material _bequestMaster;
        private static Material _outlineMaterial;
        private static float _lookupRetryAt;

        private static readonly Dictionary<int, Texture2D> _solidTexCache = new Dictionary<int, Texture2D>();
        private static readonly List<string> _modMaterialPrefixes = new List<string> { "BPF_", "BPR_", "CotR_", "BPX_" };

        /// <summary>
        /// Registers a mod-owned material name prefix (e.g. <c>"CotR_"</c>) so
        /// <see cref="ResolveNativeMaterials"/> skips mod materials when locating vanilla <c>Bequest</c> masters.
        /// </summary>
        public static void RegisterModPrefix(string prefix)
        {
            if (string.IsNullOrWhiteSpace(prefix)) return;
            for (int i = 0; i < _modMaterialPrefixes.Count; i++)
            {
                if (string.Equals(_modMaterialPrefixes[i], prefix, StringComparison.OrdinalIgnoreCase))
                    return;
            }
            _modMaterialPrefixes.Add(prefix);
        }

        private static bool IsModMaterialName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            for (int i = 0; i < _modMaterialPrefixes.Count; i++)
            {
                if (name.StartsWith(_modMaterialPrefixes[i], StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public static void Reset()
        {
            _cachedGridPtr = IntPtr.Zero;
            _bequestMaster = null;
            _outlineMaterial = null;
            _lookupRetryAt = 0f;
        }

        private static void EnsureFresh()
        {
            var gm = GridManager.Instance;
            IntPtr ptr = gm != null ? gm.Pointer : IntPtr.Zero;
            if (ptr != _cachedGridPtr)
            {
                _cachedGridPtr = ptr;
                _bequestMaster = null;
                _outlineMaterial = null;
                _lookupRetryAt = 0f;
            }
        }

        private static void ResolveNativeMaterials()
        {
            EnsureFresh();
            if (_bequestMaster != null && _outlineMaterial != null) return;

            float now = Time.unscaledTime;
            if (now < _lookupRetryAt) return;

            var all = Resources.FindObjectsOfTypeAll<Material>(); // perf-ok: cached once per scene/day with backoff
            Material shaderFallback = null;
            for (int i = 0; i < all.Length; i++)
            {
                var m = all[i];
                if (m == null) continue;
                string n = m.name ?? "";
                if (_bequestMaster == null && string.Equals(n, "Bequest__MasterMaterial", StringComparison.OrdinalIgnoreCase))
                {
                    _bequestMaster = m;
                }
                else if (shaderFallback == null &&
                         !IsModMaterialName(n) &&
                         m.shader != null &&
                         (m.shader.name ?? "").IndexOf("Bequest Standard (Detail)", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    shaderFallback = m;
                }
                else if (_outlineMaterial == null && string.Equals(n, "Outline", StringComparison.OrdinalIgnoreCase))
                {
                    _outlineMaterial = m;
                }
                if (_bequestMaster != null && _outlineMaterial != null) break;
            }
            if (_bequestMaster == null) _bequestMaster = shaderFallback;

            if (_bequestMaster == null || _outlineMaterial == null)
                _lookupRetryAt = now + 2.5f;
        }

        public static Material GetBequestMaster()
        {
            ResolveNativeMaterials();
            return _bequestMaster;
        }

        public static Material GetOutlineMaterial()
        {
            ResolveNativeMaterials();
            return _outlineMaterial;
        }

        /// <summary>
        /// Returns a cached 2x2 solid RGBA32 texture with <see cref="HideFlags.DontUnloadUnusedAsset"/>.
        /// Safe to bind to Bequest's <c>_ColorTex</c> without per-call GPU allocations.
        /// Callers may pass a <paramref name="namePrefix"/> (default <c>"BPF_"</c>) to tag newly created textures.
        /// </summary>
        public static Texture2D GetSolidTexture(Color color, string namePrefix = "BPF_")
        {
            byte r = (byte)Mathf.Clamp(Mathf.RoundToInt(color.r * 255f), 0, 255);
            byte g = (byte)Mathf.Clamp(Mathf.RoundToInt(color.g * 255f), 0, 255);
            byte b = (byte)Mathf.Clamp(Mathf.RoundToInt(color.b * 255f), 0, 255);
            byte a = (byte)Mathf.Clamp(Mathf.RoundToInt(color.a * 255f), 0, 255);
            int key = (r << 24) | (g << 16) | (b << 8) | a;

            if (_solidTexCache.TryGetValue(key, out var cached) && cached != null)
                return cached;

            string prefix = string.IsNullOrEmpty(namePrefix) ? "BPF_" : namePrefix;
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false) // perf-ok: cached by RGBA key
            {
                name = $"{prefix}Solid_{r:X2}{g:X2}{b:X2}{a:X2}",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Repeat,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            var px = new Color32(r, g, b, a);
            tex.SetPixels32(new[] { px, px, px, px });
            tex.Apply(false, true);
            _solidTexCache[key] = tex;
            return tex;
        }

        /// <summary>
        /// Creates a cloned <c>Bequest__MasterMaterial</c> bound cleanly to <c>_ColorTex</c> (never <c>_MainTex</c>
        /// on Bequest Standard Detail) with matte painterly specular defaults and <see cref="HideFlags.DontUnloadUnusedAsset"/>.
        /// Callers may pass a <paramref name="namePrefix"/> (default <c>"BPF_"</c>) to avoid naming collisions when
        /// <paramref name="matName"/> is omitted.
        /// </summary>
        public static Material CreateBequestMaterial(
            string matName,
            Color tint,
            Texture2D colorTex = null,
            float specularOpacity = 0f,
            Material explicitMaster = null,
            string namePrefix = "BPF_")
        {
            string prefix = string.IsNullOrEmpty(namePrefix) ? "BPF_" : namePrefix;
            var master = explicitMaster ?? GetBequestMaster();
            Material mat;
            if (master != null)
            {
                mat = new Material(master)
                {
                    name = matName ?? (prefix + "BequestMat"),
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
            }
            else
            {
                var shader = Shader.Find("Standard") ?? Shader.Find("Sprites/Default");
                mat = new Material(shader)
                {
                    name = matName ?? (prefix + "FallbackMat"),
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
            }

            if (mat.HasProperty("_ColorTex"))
                mat.SetTexture("_ColorTex", colorTex != null ? colorTex : GetSolidTexture(tint, prefix));
            else if (mat.HasProperty("_MainTex") && colorTex != null)
                mat.SetTexture("_MainTex", colorTex);

            if (mat.HasProperty("_Color"))
                mat.SetColor("_Color", colorTex != null ? tint : Color.white);
            if (mat.HasProperty("_SpecularOpacity"))
                mat.SetFloat("_SpecularOpacity", specularOpacity);

            return mat;
        }
    }
}
