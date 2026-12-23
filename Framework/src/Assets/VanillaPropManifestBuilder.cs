using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using UnityEngine;

namespace BluePrinceFramework.Assets
{
    public sealed class VanillaPropCatalogEntry
    {
        [JsonPropertyName("asset")]
        public string Asset { get; set; }

        [JsonPropertyName("mesh")]
        public string Mesh { get; set; }

        [JsonPropertyName("outAsset")]
        public string OutAsset { get; set; }

        [JsonPropertyName("outMesh")]
        public string OutMesh { get; set; }

        [JsonPropertyName("mats")]
        public string[] Mats { get; set; }

        [JsonPropertyName("autoOut")]
        public bool AutoOut { get; set; }

        [JsonPropertyName("cleanUv2")]
        public bool CleanUv2 { get; set; }
    }

    public sealed class VanillaPropPlacement
    {
        [JsonPropertyName("k")]
        public string Key { get; set; }

        [JsonPropertyName("p")]
        public float[] Pos { get; set; }

        [JsonPropertyName("yaw")]
        public float Yaw { get; set; }

        [JsonPropertyName("pitch")]
        public float Pitch { get; set; }

        [JsonPropertyName("roll")]
        public float Roll { get; set; }

        [JsonPropertyName("s")]
        public float[] Scale { get; set; }

        [JsonPropertyName("cxz")]
        public bool CenterXz { get; set; } = true;

        [JsonPropertyName("gy")]
        public bool GroundY { get; set; } = true;

        [JsonPropertyName("topy")]
        public bool TopY { get; set; }

        [JsonPropertyName("ysink")]
        public float YSink { get; set; }

        [JsonPropertyName("othick")]
        public float OutlineThick { get; set; }

        [JsonPropertyName("omat")]
        public string[] OverrideMats { get; set; }
    }

    public sealed class VanillaPropManifest
    {
        [JsonPropertyName("defaultOutlineThick")]
        public float DefaultOutlineThick { get; set; } = 0.011f;

        [JsonPropertyName("postRotateGroundY")]
        public bool PostRotateGroundY { get; set; } = true;

        [JsonPropertyName("catalog")]
        public Dictionary<string, VanillaPropCatalogEntry> Catalog { get; set; }

        [JsonPropertyName("placements")]
        public List<VanillaPropPlacement> Placements { get; set; }
    }

    /// <summary>
    /// Builds combined main + outline <see cref="RawMeshPayload"/> packs purely at runtime from a
    /// lightweight JSON placement manifest and live readable vanilla Blue Prince meshes resolved via
    /// <see cref="VanillaMeshProvider"/>. Zero copyrighted geometry is stored in mod files.
    /// </summary>
    public static class VanillaPropManifestBuilder
    {
        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        private sealed class Bucket
        {
            public readonly List<float> Verts = new List<float>(4096);
            public readonly List<float> Norms = new List<float>(4096);
            public readonly List<float> Uv0 = new List<float>(2730);
            public readonly List<float> Uv1 = new List<float>(2730);
            public readonly List<int> Tris = new List<int>(4096);
            public int VCount;
        }

        public static VanillaPropManifest ParseManifest(byte[] jsonBytes)
        {
            if (jsonBytes == null || jsonBytes.Length == 0) return null;
            return JsonSerializer.Deserialize<VanillaPropManifest>(jsonBytes, JsonOpts);
        }

        public static List<string> CollectRequiredAssets(VanillaPropManifest manifest)
        {
            var keys = new List<string>(16);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (manifest?.Catalog == null) return keys;

            foreach (var kv in manifest.Catalog)
            {
                var c = kv.Value;
                if (c == null) continue;
                AddKey(c.Asset, seen, keys);
                AddKey(c.OutAsset, seen, keys);
            }
            return keys;
        }

        private static void AddKey(string key, HashSet<string> seen, List<string> keys)
        {
            if (string.IsNullOrWhiteSpace(key)) return;
            string k = key.Trim();
            if (string.Equals(k, "shared2", StringComparison.OrdinalIgnoreCase)) return;
            if (seen.Add(k)) keys.Add(k);
        }

        public static bool BuildPack(
            VanillaPropManifest manifest,
            string packName,
            out RawMeshPayload mainPayload,
            out RawMeshPayload outPayload)
        {
            mainPayload = null;
            outPayload = null;
            if (manifest?.Catalog == null || manifest.Placements == null || manifest.Placements.Count == 0)
                return false;

            var provider = VanillaMeshProvider.Instance;
            var mainCache = new Dictionary<string, ManagedVanillaMesh>(manifest.Catalog.Count, StringComparer.OrdinalIgnoreCase);
            var outCache = new Dictionary<string, ManagedVanillaMesh>(manifest.Catalog.Count, StringComparer.OrdinalIgnoreCase);

            int missingCatalog = 0;
            foreach (var kv in manifest.Catalog)
            {
                var c = kv.Value;
                if (c == null || string.IsNullOrWhiteSpace(c.Mesh)) continue;
                if (provider.TryGetMesh(c.Asset, c.Mesh, out var m) && m != null)
                {
                    var mg = provider.GetManagedMesh(m);
                    if (mg != null) mainCache[kv.Key] = mg;
                }
                else
                {
                    missingCatalog++;
                }

                if (!string.IsNullOrWhiteSpace(c.OutMesh))
                {
                    string outAsset = string.IsNullOrWhiteSpace(c.OutAsset) ? c.Asset : c.OutAsset;
                    if (provider.TryGetMesh(outAsset, c.OutMesh, out var om) && om != null)
                    {
                        var omg = provider.GetManagedMesh(om);
                        if (omg != null) outCache[kv.Key] = omg;
                    }
                }
            }

            if (missingCatalog > 0)
                FrameworkCore.LogWarning($"[VanillaPropManifest] '{packName}': {missingCatalog} catalog mesh(es) unavailable.");

            var matBuckets = new Dictionary<string, Bucket>(16, StringComparer.OrdinalIgnoreCase);
            var matOrder = new List<string>(16);
            var outBucket = new Bucket();

            float defaultThick = manifest.DefaultOutlineThick > 0f ? manifest.DefaultOutlineThick : 0.011f;
            bool postRotGround = manifest.PostRotateGroundY;

            for (int pIdx = 0; pIdx < manifest.Placements.Count; pIdx++)
            {
                var pl = manifest.Placements[pIdx];
                if (pl == null || string.IsNullOrEmpty(pl.Key)) continue;
                if (!manifest.Catalog.TryGetValue(pl.Key, out var cat) || cat == null) continue;
                if (!mainCache.TryGetValue(pl.Key, out var raw) || raw == null) continue;
                outCache.TryGetValue(pl.Key, out var outRaw);

                float px = (pl.Pos != null && pl.Pos.Length >= 1) ? pl.Pos[0] : 0f;
                float py = (pl.Pos != null && pl.Pos.Length >= 2) ? pl.Pos[1] : 0f;
                float pz = (pl.Pos != null && pl.Pos.Length >= 3) ? pl.Pos[2] : 0f;

                float sx = 1f, sy = 1f, sz = 1f;
                if (pl.Scale != null && pl.Scale.Length == 1)
                {
                    sx = sy = sz = pl.Scale[0];
                }
                else if (pl.Scale != null && pl.Scale.Length >= 3)
                {
                    sx = pl.Scale[0];
                    sy = pl.Scale[1];
                    sz = pl.Scale[2];
                }

                float ry = pl.Yaw * Mathf.Deg2Rad;
                float rx = pl.Pitch * Mathf.Deg2Rad;
                float rz = pl.Roll * Mathf.Deg2Rad;
                float cy = Mathf.Cos(ry), syR = Mathf.Sin(ry);
                float cx = Mathf.Cos(rx), sxR = Mathf.Sin(rx);
                float cz = Mathf.Cos(rz), szR = Mathf.Sin(rz);

                float ox = pl.CenterXz ? 0.5f * (raw.Min.x + raw.Max.x) : 0f;
                float oz = pl.CenterXz ? 0.5f * (raw.Min.z + raw.Max.z) : 0f;
                float oy;
                if (pl.TopY)
                    oy = raw.Max.y;
                else if (pl.GroundY)
                    oy = (postRotGround && (pl.Pitch != 0f || pl.Roll != 0f))
                        ? 0.5f * (raw.Min.y + raw.Max.y)
                        : raw.Min.y;
                else
                    oy = 0f;

                int vc = raw.Verts.Length;
                var tv = new Vector3[vc];
                var tn = new Vector3[vc];
                float minRotY = float.MaxValue;

                float invSx = Math.Abs(sx) > 1e-5f ? 1f / sx : 1f;
                float invSy = Math.Abs(sy) > 1e-5f ? 1f / sy : 1f;
                float invSz = Math.Abs(sz) > 1e-5f ? 1f / sz : 1f;

                for (int i = 0; i < vc; i++)
                {
                    var v = raw.Verts[i];
                    var rv = RotVec((v.x - ox) * sx, (v.y - oy) * sy, (v.z - oz) * sz, cy, syR, cx, sxR, cz, szR, ry != 0f, rx != 0f, rz != 0f);
                    tv[i] = rv;
                    if (rv.y < minRotY) minRotY = rv.y;

                    var n = raw.Normals[i];
                    var rn = RotVec(n.x * invSx, n.y * invSy, n.z * invSz, cy, syR, cx, sxR, cz, szR, ry != 0f, rx != 0f, rz != 0f);
                    float ln = rn.magnitude;
                    tn[i] = ln > 1e-6f ? (rn / ln) : Vector3.up;
                }

                float yShift = (postRotGround && pl.GroundY && !pl.TopY) ? -minRotY : 0f;
                float ty = py - pl.YSink + yShift;
                for (int i = 0; i < vc; i++)
                    tv[i] = new Vector3(tv[i].x + px, tv[i].y + ty, tv[i].z + pz);

                bool flipWinding = (sx * sy * sz) < 0f;
                var mats = (pl.OverrideMats != null && pl.OverrideMats.Length > 0) ? pl.OverrideMats : cat.Mats;

                for (int sIdx = 0; sIdx < raw.SubTris.Length; sIdx++)
                {
                    var tris = raw.SubTris[sIdx];
                    if (tris == null || tris.Length < 3) continue;
                    string mname = (mats != null && mats.Length > 0)
                        ? mats[Math.Min(sIdx, mats.Length - 1)]
                        : "Bequest__MasterMaterial";
                    if (string.Equals(mname, "SKIP", StringComparison.OrdinalIgnoreCase)) continue;

                    if (!matBuckets.TryGetValue(mname, out var b))
                    {
                        b = new Bucket();
                        matBuckets[mname] = b;
                        matOrder.Add(mname);
                    }

                    AppendSubmesh(b, tv, tn, raw.Uv0, cat.CleanUv2 ? MakeFlatUv(raw.Verts.Length) : raw.Uv1, tris, flipWinding);
                }

                if (outRaw != null)
                {
                    int ovc = outRaw.Verts.Length;
                    var otv = new Vector3[ovc];
                    var otn = new Vector3[ovc];
                    for (int i = 0; i < ovc; i++)
                    {
                        var v = outRaw.Verts[i];
                        var rv = RotVec((v.x - ox) * sx, (v.y - oy) * sy, (v.z - oz) * sz, cy, syR, cx, sxR, cz, szR, ry != 0f, rx != 0f, rz != 0f);
                        otv[i] = new Vector3(rv.x + px, rv.y + ty, rv.z + pz);
                        var n = outRaw.Normals[i];
                        var rn = RotVec(n.x * invSx, n.y * invSy, n.z * invSz, cy, syR, cx, sxR, cz, szR, ry != 0f, rx != 0f, rz != 0f);
                        float ln = rn.magnitude;
                        otn[i] = ln > 1e-6f ? (rn / ln) : Vector3.up;
                    }
                    for (int sIdx = 0; sIdx < outRaw.SubTris.Length; sIdx++)
                    {
                        var tris = outRaw.SubTris[sIdx];
                        if (tris == null || tris.Length < 3) continue;
                        AppendSubmesh(outBucket, otv, otn, outRaw.Uv0, outRaw.Uv1, tris, flipWinding);
                    }
                }
                else if (cat.AutoOut)
                {
                    float thick = pl.OutlineThick > 0f ? pl.OutlineThick : defaultThick;
                    AppendAutoOutline(outBucket, tv, tn, raw.SubTris, mats, thick, flipWinding);
                }
            }

            mainPayload = FinalizePayload(packName + "_main", matOrder, matBuckets);
            if (outBucket.VCount > 0 && outBucket.Tris.Count >= 3)
            {
                var outDict = new Dictionary<string, Bucket>(1) { { "Outline", outBucket } };
                outPayload = FinalizePayload(packName + "_out", new List<string> { "Outline" }, outDict);
            }

            return mainPayload != null;
        }

        private static Vector2[] MakeFlatUv(int count)
        {
            var arr = new Vector2[count];
            var uv = new Vector2(0.415f, 0.375f);
            for (int i = 0; i < count; i++) arr[i] = uv;
            return arr;
        }

        private static Vector3 RotVec(
            float x, float y, float z,
            float cy, float syR, float cx, float sxR, float cz, float szR,
            bool hasY, bool hasX, bool hasZ)
        {
            if (hasZ)
            {
                float nx = x * cz - y * szR;
                float ny = x * szR + y * cz;
                x = nx; y = ny;
            }
            if (hasX)
            {
                float ny = y * cx - z * sxR;
                float nz = y * sxR + z * cx;
                y = ny; z = nz;
            }
            if (hasY)
            {
                float nx = x * cy + z * syR;
                float nz = -x * syR + z * cy;
                x = nx; z = nz;
            }
            return new Vector3(x, y, z);
        }

        private static void AppendSubmesh(
            Bucket b,
            Vector3[] tv,
            Vector3[] tn,
            Vector2[] uv0,
            Vector2[] uv1,
            int[] tris,
            bool flipWinding)
        {
            var remap = new Dictionary<int, int>(tris.Length / 2);
            for (int i = 0; i + 2 < tris.Length; i += 3)
            {
                int i0 = tris[i];
                int i1 = flipWinding ? tris[i + 2] : tris[i + 1];
                int i2 = flipWinding ? tris[i + 1] : tris[i + 2];

                int m0 = GetOrEmit(b, remap, i0, tv, tn, uv0, uv1);
                int m1 = GetOrEmit(b, remap, i1, tv, tn, uv0, uv1);
                int m2 = GetOrEmit(b, remap, i2, tv, tn, uv0, uv1);
                b.Tris.Add(m0);
                b.Tris.Add(m1);
                b.Tris.Add(m2);
            }
        }

        private static int GetOrEmit(
            Bucket b,
            Dictionary<int, int> remap,
            int srcIdx,
            Vector3[] tv,
            Vector3[] tn,
            Vector2[] uv0,
            Vector2[] uv1)
        {
            if (remap.TryGetValue(srcIdx, out int existing))
                return existing;

            int dst = b.VCount++;
            remap[srcIdx] = dst;
            var v = tv[srcIdx];
            var n = tn[srcIdx];
            var u0 = uv0[srcIdx];
            var u1 = uv1[srcIdx];
            b.Verts.Add(v.x); b.Verts.Add(v.y); b.Verts.Add(v.z);
            b.Norms.Add(n.x); b.Norms.Add(n.y); b.Norms.Add(n.z);
            b.Uv0.Add(u0.x); b.Uv0.Add(u0.y);
            b.Uv1.Add(u1.x); b.Uv1.Add(u1.y);
            return dst;
        }

        private static void AppendAutoOutline(
            Bucket outBucket,
            Vector3[] tv,
            Vector3[] tn,
            int[][] subTris,
            string[] mats,
            float thick,
            bool flipWinding)
        {
            var acc = new Dictionary<(int, int, int), Vector3>(tv.Length);
            for (int i = 0; i < tv.Length; i++)
            {
                var v = tv[i];
                var key = ((int)Math.Round(v.x * 400f), (int)Math.Round(v.y * 400f), (int)Math.Round(v.z * 400f));
                if (acc.TryGetValue(key, out var cur))
                    acc[key] = cur + tn[i];
                else
                    acc[key] = tn[i];
            }

            var hv = new Vector3[tv.Length];
            var hn = new Vector3[tv.Length];
            for (int i = 0; i < tv.Length; i++)
            {
                var v = tv[i];
                var key = ((int)Math.Round(v.x * 400f), (int)Math.Round(v.y * 400f), (int)Math.Round(v.z * 400f));
                Vector3 a = acc[key];
                float ln = a.magnitude;
                Vector3 dir = ln > 1e-6f ? (a / ln) : tn[i];
                hv[i] = v + dir * thick;
                hn[i] = -tn[i];
            }

            var zeroUv = new Vector2[tv.Length];
            for (int sIdx = 0; sIdx < subTris.Length; sIdx++)
            {
                var tris = subTris[sIdx];
                if (tris == null || tris.Length < 3) continue;
                string mname = (mats != null && mats.Length > 0)
                    ? mats[Math.Min(sIdx, mats.Length - 1)]
                    : "";
                if (mname.IndexOf("LIGHT", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    mname.IndexOf("Transparent", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    mname.IndexOf("Glass", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    string.Equals(mname, "SKIP", StringComparison.OrdinalIgnoreCase))
                    continue;

                // Inverted hull reverses winding relative to main mesh
                AppendSubmesh(outBucket, hv, hn, zeroUv, zeroUv, tris, !flipWinding);
            }
        }

        private static RawMeshPayload FinalizePayload(
            string name,
            List<string> matOrder,
            Dictionary<string, Bucket> buckets)
        {
            int totalVerts = 0;
            var groups = new List<string>(matOrder.Count);
            for (int i = 0; i < matOrder.Count; i++)
            {
                var b = buckets[matOrder[i]];
                if (b.VCount > 0 && b.Tris.Count >= 3)
                {
                    groups.Add(matOrder[i]);
                    totalVerts += b.VCount;
                }
            }
            if (totalVerts == 0 || groups.Count == 0) return null;

            var verts = new float[totalVerts * 3];
            var norms = new float[totalVerts * 3];
            var uv1 = new float[totalVerts * 2];
            var uv2 = new float[totalVerts * 2];
            var subTris = new int[groups.Count][];

            int vOff = 0;
            for (int g = 0; g < groups.Count; g++)
            {
                var b = buckets[groups[g]];
                b.Verts.CopyTo(verts, vOff * 3);
                b.Norms.CopyTo(norms, vOff * 3);
                b.Uv0.CopyTo(uv1, vOff * 2);
                b.Uv1.CopyTo(uv2, vOff * 2);

                var tArr = new int[b.Tris.Count];
                for (int k = 0; k < b.Tris.Count; k++)
                    tArr[k] = b.Tris[k] + vOff;
                subTris[g] = tArr;
                vOff += b.VCount;
            }

            return new RawMeshPayload
            {
                Name = name,
                Verts = verts,
                Normals = norms,
                Uv1 = uv1,
                Uv2 = uv2,
                SubTris = subTris,
                Groups = groups
            };
        }
    }
}
