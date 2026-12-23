using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BluePrinceFramework.Assets
{
    public enum ObjAxisConvention
    {
        /// <summary>Keep coordinates verbatim (x, y, z) with standard triangle winding (0, k, k+1).</summary>
        None,
        /// <summary>Negate X (-x, y, z) with reversed triangle winding (0, k+1, k) — classic OBJ to Unity conversion.</summary>
        NegateX,
        /// <summary>Negate Z (x, y, -z) with reversed triangle winding (0, k+1, k) — Blender forward_axis="NEGATIVE_Z" export.</summary>
        NegateZ
    }

    /// <summary>
    /// Configuration for pure-BCL Wavefront OBJ parsing via <see cref="MeshAssetService.ParseObjPureBcl"/>.
    /// Safe to construct and pass into background <see cref="System.Threading.Tasks.Task.Run"/> workers.
    /// </summary>
    public sealed class ObjParseOptions
    {
        public string Name;
        public ObjAxisConvention Axis = ObjAxisConvention.NegateX;
        public string DefaultMaterial = "default";
        public bool UseFileUvs = true;
        public float PlanarUvScale = 0.25f;
        public float PlanarUvOffset = 0.5f;
        public float DefaultUv2U = 0.415f;
        public float DefaultUv2V = 0.375f;
        public Func<string, (float u, float v)> Uv2ForMaterial;
        public float HullThickness;
        public float HullQuantScale = 1000f;
        public Func<string, bool> SkipOutlineGroup;
        public bool SkipEmptyGroups = true;
        public bool ComputeFaceNormalFallback;
    }

    /// <summary>
    /// 100% pure .NET BCL mesh payload safe to construct on background <see cref="System.Threading.Tasks.Task"/>
    /// threads without ever touching UnityEngine or Il2Cpp types (prevents Boehm GC unknown-thread crashes).
    /// </summary>
    public sealed class RawMeshPayload
    {
        public string Name;
        public float[] Verts;
        public float[] Normals;
        public float[] Uv1;
        public float[] Uv2;
        public int[][] SubTris;
        public List<string> Groups;
        public float[] HullVerts;
        public int[] HullTris;
    }

    /// <summary>
    /// Main-thread Unity <see cref="Mesh"/> bundle uploaded from a <see cref="RawMeshPayload"/>.
    /// </summary>
    public sealed class UploadedMeshData
    {
        public Mesh MainMesh;
        public Mesh HullMesh;
        public List<string> Groups;
    }

    /// <summary>
    /// Assembly-scoped embedded resource &amp; texture loader with deduplicated caching.
    /// </summary>
    public static class EmbeddedAssetLoader
    {
        private static readonly Dictionary<string, Texture2D> _texCache =
            new Dictionary<string, Texture2D>(StringComparer.Ordinal);

        public static byte[] ReadBytes(Assembly assembly, string resourceName)
        {
            if (string.IsNullOrEmpty(resourceName)) return null;

            byte[] pakBytes = PakAssetStore.ReadBytes(resourceName);
            if (pakBytes != null) return pakBytes;

            if (assembly == null) return null;
            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream == null) return null;
            using var ms = new MemoryStream((int)Math.Max(1024, stream.Length));
            stream.CopyTo(ms);
            return ms.ToArray();
        }

        public static Stream OpenStream(Assembly assembly, string resourceName)
        {
            if (string.IsNullOrEmpty(resourceName)) return null;

            var pakStream = PakAssetStore.OpenStream(resourceName);
            if (pakStream != null) return pakStream;

            return assembly?.GetManifestResourceStream(resourceName);
        }

        public static Texture2D LoadTexture(
            Assembly assembly,
            string resourceName,
            bool mipChain = true,
            FilterMode filterMode = FilterMode.Bilinear,
            TextureWrapMode wrapMode = TextureWrapMode.Clamp,
            int anisoLevel = 4)
        {
            if (string.IsNullOrEmpty(resourceName)) return null;
            string scope = assembly?.GetName().Name ?? "pak";
            string cacheKey = $"{scope}|{resourceName}|{(mipChain ? 1 : 0)}|{(int)wrapMode}";
            if (_texCache.TryGetValue(cacheKey, out var cached) && cached != null)
                return cached;

            byte[] bytes = ReadBytes(assembly, resourceName);
            if (bytes == null || bytes.Length == 0) return null;

            return DecodeTexture(cacheKey, resourceName, bytes, mipChain, filterMode, wrapMode, anisoLevel);
        }

        public static Texture2D DecodeTexture(
            string cacheKey,
            string texName,
            byte[] pngOrJpgBytes,
            bool mipChain = true,
            FilterMode filterMode = FilterMode.Bilinear,
            TextureWrapMode wrapMode = TextureWrapMode.Clamp,
            int anisoLevel = 4,
            string namePrefix = "BPF_")
        {
            if (!string.IsNullOrEmpty(cacheKey) && _texCache.TryGetValue(cacheKey, out var cached) && cached != null)
                return cached;
            if (pngOrJpgBytes == null || pngOrJpgBytes.Length == 0) return null;

            string prefix = string.IsNullOrEmpty(namePrefix) ? "BPF_" : namePrefix;
            try
            {
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain) // perf-ok: one-shot cached per resource
                {
                    name = texName ?? cacheKey ?? (prefix + "EmbeddedTex"),
                    filterMode = filterMode,
                    wrapMode = wrapMode,
                    anisoLevel = mipChain ? anisoLevel : 1,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                if (!ImageConversion.LoadImage(tex, pngOrJpgBytes, false))
                {
                    Object.Destroy(tex);
                    return null;
                }
                if (!string.IsNullOrEmpty(cacheKey))
                    _texCache[cacheKey] = tex;
                return tex;
            }
            catch (Exception ex)
            {
                FrameworkCore.LogWarning($"[EmbeddedAssetLoader] Failed decoding texture '{texName}': {ex.Message}");
                return null;
            }
        }
    }

    /// <summary>
    /// Shared pure-BCL off-thread BPC1 / OBJ mesh parsing, smooth inverted-hull generation,
    /// and main-thread Unity <see cref="Mesh"/> upload utilities.
    /// </summary>
    public static class MeshAssetService
    {
        /// <summary>
        /// 100% pure .NET BCL parser for Blue Prince binary mesh packs (<c>BPC1</c> magic).
        /// Safe to call from <see cref="System.Threading.Tasks.Task.Run"/> — touches ZERO Unity/Il2Cpp types.
        /// </summary>
        public static RawMeshPayload ParseBpc1PureBcl(byte[] rawBytes, string meshName = null)
        {
            if (rawBytes == null || rawBytes.Length < 12) return null;
            using var ms = new MemoryStream(rawBytes, writable: false);
            return ParseBpc1PureBcl(ms, meshName);
        }

        /// <summary>
        /// 100% pure .NET BCL stream parser for <c>BPC1</c> binary mesh packs.
        /// Uses bulk 40-byte vertex block reads for maximum throughput on background threads.
        /// </summary>
        public static RawMeshPayload ParseBpc1PureBcl(Stream stream, string meshName = null)
        {
            if (stream == null) return null;
            using var br = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

            byte[] magic = br.ReadBytes(4);
            if (magic.Length != 4 || magic[0] != (byte)'B' || magic[1] != (byte)'P' || magic[2] != (byte)'C' || magic[3] != (byte)'1')
                return null;

            int matCount = (int)br.ReadUInt32();
            if (matCount <= 0) return null;

            var groups = new List<string>(matCount);
            var subCounts = new int[matCount];
            var rawVertBlocks = new byte[matCount][];
            int totalVerts = 0;

            for (int m = 0; m < matCount; m++)
            {
                int nameLen = br.ReadUInt16();
                string mName = Encoding.UTF8.GetString(br.ReadBytes(nameLen));
                int vCount = (int)br.ReadUInt32();
                groups.Add(mName);
                subCounts[m] = vCount;
                rawVertBlocks[m] = br.ReadBytes(vCount * 40);
                totalVerts += vCount;
            }

            if (totalVerts == 0) return null;

            var verts = new float[totalVerts * 3];
            var norms = new float[totalVerts * 3];
            var uv1 = new float[totalVerts * 2];
            var uv2 = new float[totalVerts * 2];
            var subTris = new int[matCount][];

            int vCursor = 0;
            for (int m = 0; m < matCount; m++)
            {
                int vc = subCounts[m];
                var buf = rawVertBlocks[m];
                var tris = new int[vc];
                int off = 0;
                for (int i = 0; i < vc; i++)
                {
                    int o3 = vCursor * 3;
                    int o2 = vCursor * 2;
                    verts[o3]     = BitConverter.ToSingle(buf, off);
                    verts[o3 + 1] = BitConverter.ToSingle(buf, off + 4);
                    verts[o3 + 2] = BitConverter.ToSingle(buf, off + 8);
                    norms[o3]     = BitConverter.ToSingle(buf, off + 12);
                    norms[o3 + 1] = BitConverter.ToSingle(buf, off + 16);
                    norms[o3 + 2] = BitConverter.ToSingle(buf, off + 20);
                    uv1[o2]       = BitConverter.ToSingle(buf, off + 24);
                    uv1[o2 + 1]   = BitConverter.ToSingle(buf, off + 28);
                    uv2[o2]       = BitConverter.ToSingle(buf, off + 32);
                    uv2[o2 + 1]   = BitConverter.ToSingle(buf, off + 36);
                    tris[i] = vCursor;
                    vCursor++;
                    off += 40;
                }
                subTris[m] = tris;
            }

            return new RawMeshPayload
            {
                Name = meshName,
                Verts = verts,
                Normals = norms,
                Uv1 = uv1,
                Uv2 = uv2,
                SubTris = subTris,
                Groups = groups
            };
        }

        /// <summary>
        /// 100% pure .NET BCL smooth-normal inverted-hull builder for Blue Prince black ink outlines.
        /// Safe to call from background <see cref="System.Threading.Tasks.Task"/> threads.
        /// </summary>
        public static void BuildSmoothInvertedHullPureBcl(
            float[] mainVerts,
            float[] mainNormals,
            int[][] mainSubTris,
            List<string> groups,
            float hullThickness,
            Func<string, bool> skipGroupPredicate,
            out float[] hullVerts,
            out int[] hullTris,
            float positionQuantScale = 1000f)
        {
            hullVerts = null;
            hullTris = null;
            if (mainVerts == null || mainNormals == null || mainSubTris == null || hullThickness <= 0.00001f)
                return;

            int vCount = mainVerts.Length / 3;
            if (vCount == 0) return;

            int hullTriCount = 0;
            bool skippedAny = false;
            for (int s = 0; s < mainSubTris.Length; s++)
            {
                if (skipGroupPredicate != null && groups != null && s < groups.Count && skipGroupPredicate(groups[s]))
                {
                    skippedAny = true;
                    continue;
                }
                hullTriCount += mainSubTris[s].Length;
            }
            if (hullTriCount == 0) return;

            var smooth = new Dictionary<(int, int, int), (float x, float y, float z)>(vCount);
            for (int i = 0; i < vCount; i++)
            {
                int o = i * 3;
                var key = (
                    (int)Math.Round(mainVerts[o] * positionQuantScale),
                    (int)Math.Round(mainVerts[o + 1] * positionQuantScale),
                    (int)Math.Round(mainVerts[o + 2] * positionQuantScale));
                if (smooth.TryGetValue(key, out var acc))
                    smooth[key] = (acc.x + mainNormals[o], acc.y + mainNormals[o + 1], acc.z + mainNormals[o + 2]);
                else
                    smooth[key] = (mainNormals[o], mainNormals[o + 1], mainNormals[o + 2]);
            }

            if (skippedAny)
            {
                // Compact only vertices actually referenced by outlined submeshes (saves GPU RAM on partial outlines).
                var remap = new Dictionary<int, int>(Math.Min(vCount, hullTriCount / 2 + 16));
                var hvList = new List<float>(Math.Min(vCount * 3, hullTriCount * 2 + 48));
                hullTris = new int[hullTriCount];
                int write = 0;
                int nextHv = 0;
                for (int s = 0; s < mainSubTris.Length; s++)
                {
                    if (skipGroupPredicate != null && groups != null && s < groups.Count && skipGroupPredicate(groups[s]))
                        continue;
                    var tris = mainSubTris[s];
                    for (int i = 0; i < tris.Length; i += 3)
                    {
                        for (int m = 0; m < 3; m++)
                        {
                            int vi = m == 0 ? tris[i] : (m == 1 ? tris[i + 2] : tris[i + 1]);
                            if (!remap.TryGetValue(vi, out int hi))
                            {
                                hi = nextHv++;
                                remap[vi] = hi;
                                int o = vi * 3;
                                var key = (
                                    (int)Math.Round(mainVerts[o] * positionQuantScale),
                                    (int)Math.Round(mainVerts[o + 1] * positionQuantScale),
                                    (int)Math.Round(mainVerts[o + 2] * positionQuantScale));
                                var acc = smooth[key];
                                float lenSq = acc.x * acc.x + acc.y * acc.y + acc.z * acc.z;
                                float dx, dy, dz;
                                if (lenSq > 1e-8f)
                                {
                                    float inv = 1f / (float)Math.Sqrt(lenSq);
                                    dx = acc.x * inv; dy = acc.y * inv; dz = acc.z * inv;
                                }
                                else
                                {
                                    dx = mainNormals[o]; dy = mainNormals[o + 1]; dz = mainNormals[o + 2];
                                }
                                hvList.Add(mainVerts[o] + dx * hullThickness);
                                hvList.Add(mainVerts[o + 1] + dy * hullThickness);
                                hvList.Add(mainVerts[o + 2] + dz * hullThickness);
                            }
                            hullTris[write++] = hi;
                        }
                    }
                }
                hullVerts = hvList.ToArray();
                return;
            }

            hullVerts = new float[vCount * 3];
            for (int i = 0; i < vCount; i++)
            {
                int o = i * 3;
                var key = (
                    (int)Math.Round(mainVerts[o] * positionQuantScale),
                    (int)Math.Round(mainVerts[o + 1] * positionQuantScale),
                    (int)Math.Round(mainVerts[o + 2] * positionQuantScale));
                var acc = smooth[key];
                float lenSq = acc.x * acc.x + acc.y * acc.y + acc.z * acc.z;
                float dx, dy, dz;
                if (lenSq > 1e-8f)
                {
                    float inv = 1f / (float)Math.Sqrt(lenSq);
                    dx = acc.x * inv; dy = acc.y * inv; dz = acc.z * inv;
                }
                else
                {
                    dx = mainNormals[o]; dy = mainNormals[o + 1]; dz = mainNormals[o + 2];
                }
                hullVerts[o]     = mainVerts[o]     + dx * hullThickness;
                hullVerts[o + 1] = mainVerts[o + 1] + dy * hullThickness;
                hullVerts[o + 2] = mainVerts[o + 2] + dz * hullThickness;
            }

            hullTris = new int[hullTriCount];
            int writeAll = 0;
            for (int s = 0; s < mainSubTris.Length; s++)
            {
                var tris = mainSubTris[s];
                for (int i = 0; i < tris.Length; i += 3)
                {
                    hullTris[writeAll++] = tris[i];
                    hullTris[writeAll++] = tris[i + 2];
                    hullTris[writeAll++] = tris[i + 1];
                }
            }
        }

        /// <summary>
        /// 100% pure .NET BCL Wavefront OBJ parser (+ optional smooth-normal inverted hull).
        /// Safe to call on background <see cref="System.Threading.Tasks.Task"/> threads — touches ZERO Unity/Il2Cpp types.
        /// </summary>
        public static RawMeshPayload ParseObjPureBcl(byte[] rawBytes, ObjParseOptions options = null)
        {
            if (rawBytes == null || rawBytes.Length == 0) return null;
            using var ms = new MemoryStream(rawBytes, writable: false);
            using var sr = new StreamReader(ms);
            return ParseObjPureBcl(sr, options);
        }

        public static RawMeshPayload ParseObjPureBcl(TextReader reader, ObjParseOptions options = null)
        {
            if (reader == null) return null;
            var opt = options ?? new ObjParseOptions();
            var ic = CultureInfo.InvariantCulture;

            var srcPos = new List<float>(16384);
            var srcUv = new List<float>(8192);
            var srcNorm = new List<float>(16384);

            var outVerts = new List<float>(32768);
            var outNorms = new List<float>(32768);
            var outUv1 = new List<float>(21845);
            var outUv2 = new List<float>(21845);

            var groups = new List<string>(16);
            var subTris = new List<List<int>>(16);
            var groupMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            string curMat = string.IsNullOrEmpty(opt.DefaultMaterial) ? "default" : opt.DefaultMaterial;
            int curSub = -1;
            int vCount = 0;

            bool negX = opt.Axis == ObjAxisConvention.NegateX;
            bool negZ = opt.Axis == ObjAxisConvention.NegateZ;
            bool reverseWinding = negX || negZ;

            int EnsureGroup(string mat)
            {
                if (groupMap.TryGetValue(mat, out int idx)) return idx;
                idx = groups.Count;
                groups.Add(mat);
                subTris.Add(new List<int>(1024));
                groupMap[mat] = idx;
                return idx;
            }

            string line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.Length < 3) continue;
                char c0 = line[0];

                if (c0 == 'v')
                {
                    char c1 = line[1];
                    if (c1 == ' ')
                    {
                        var t = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                        if (t.Length >= 4)
                        {
                            float x = float.Parse(t[1], ic);
                            float y = float.Parse(t[2], ic);
                            float z = float.Parse(t[3], ic);
                            srcPos.Add(negX ? -x : x);
                            srcPos.Add(y);
                            srcPos.Add(negZ ? -z : z);
                        }
                    }
                    else if (c1 == 't' && line[2] == ' ')
                    {
                        var t = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                        if (t.Length >= 3)
                        {
                            srcUv.Add(float.Parse(t[1], ic));
                            srcUv.Add(float.Parse(t[2], ic));
                        }
                    }
                    else if (c1 == 'n' && line[2] == ' ')
                    {
                        var t = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                        if (t.Length >= 4)
                        {
                            float nx = float.Parse(t[1], ic);
                            float ny = float.Parse(t[2], ic);
                            float nz = float.Parse(t[3], ic);
                            if (negX) nx = -nx;
                            if (negZ) nz = -nz;
                            float len = (float)Math.Sqrt(nx * nx + ny * ny + nz * nz);
                            if (len > 1e-6f) { nx /= len; ny /= len; nz /= len; }
                            else { nx = 0f; ny = 1f; nz = 0f; }
                            srcNorm.Add(nx);
                            srcNorm.Add(ny);
                            srcNorm.Add(nz);
                        }
                    }
                }
                else if (c0 == 'u' && line.StartsWith("usemtl ", StringComparison.Ordinal))
                {
                    string mat = line.Substring(7).Trim();
                    if (mat.Length > 0)
                    {
                        curMat = mat;
                        curSub = EnsureGroup(curMat);
                    }
                }
                else if (c0 == 'f' && line[1] == ' ')
                {
                    var t = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                    int nVerts = t.Length - 1;
                    if (nVerts < 3) continue;
                    if (curSub < 0) curSub = EnsureGroup(curMat);

                    float u2 = opt.DefaultUv2U;
                    float v2 = opt.DefaultUv2V;
                    if (opt.Uv2ForMaterial != null)
                        (u2, v2) = opt.Uv2ForMaterial(curMat);

                    int ptsCount = srcPos.Count / 3;
                    int uvsCount = srcUv.Count / 2;
                    int nrmsCount = srcNorm.Count / 3;
                    int baseIdx = vCount;
                    bool anyMissingNormal = false;

                    for (int i = 1; i <= nVerts; i++)
                    {
                        ParseObjFaceToken(t[i], ptsCount, uvsCount, nrmsCount, out int vi, out int ti, out int ni);
                        float px = 0f, py = 0f, pz = 0f;
                        if (vi >= 0 && vi < ptsCount)
                        {
                            int o = vi * 3;
                            px = srcPos[o]; py = srcPos[o + 1]; pz = srcPos[o + 2];
                        }

                        float nx = 0f, ny = 1f, nz = 0f;
                        if (ni >= 0 && ni < nrmsCount)
                        {
                            int o = ni * 3;
                            nx = srcNorm[o]; ny = srcNorm[o + 1]; nz = srcNorm[o + 2];
                        }
                        else
                        {
                            anyMissingNormal = true;
                        }

                        float u1, v1;
                        if (opt.UseFileUvs && ti >= 0 && ti < uvsCount)
                        {
                            int o = ti * 2;
                            u1 = srcUv[o]; v1 = srcUv[o + 1];
                        }
                        else
                        {
                            u1 = px * opt.PlanarUvScale + opt.PlanarUvOffset;
                            v1 = pz * opt.PlanarUvScale + opt.PlanarUvOffset;
                        }

                        outVerts.Add(px); outVerts.Add(py); outVerts.Add(pz);
                        outNorms.Add(nx); outNorms.Add(ny); outNorms.Add(nz);
                        outUv1.Add(u1); outUv1.Add(v1);
                        outUv2.Add(u2); outUv2.Add(v2);
                        vCount++;
                    }

                    if (anyMissingNormal && opt.ComputeFaceNormalFallback && nVerts >= 3)
                    {
                        int o0 = baseIdx * 3;
                        int o1 = (baseIdx + (reverseWinding ? 2 : 1)) * 3;
                        int o2 = (baseIdx + (reverseWinding ? 1 : 2)) * 3;
                        float ex1 = outVerts[o1] - outVerts[o0], ey1 = outVerts[o1 + 1] - outVerts[o0 + 1], ez1 = outVerts[o1 + 2] - outVerts[o0 + 2];
                        float ex2 = outVerts[o2] - outVerts[o0], ey2 = outVerts[o2 + 1] - outVerts[o0 + 1], ez2 = outVerts[o2 + 2] - outVerts[o0 + 2];
                        float fnx = ey1 * ez2 - ez1 * ey2;
                        float fny = ez1 * ex2 - ex1 * ez2;
                        float fnz = ex1 * ey2 - ey1 * ex2;
                        float flen = (float)Math.Sqrt(fnx * fnx + fny * fny + fnz * fnz);
                        if (flen > 1e-6f)
                        {
                            fnx /= flen; fny /= flen; fnz /= flen;
                            for (int i = 0; i < nVerts; i++)
                            {
                                int o = (baseIdx + i) * 3;
                                outNorms[o] = fnx; outNorms[o + 1] = fny; outNorms[o + 2] = fnz;
                            }
                        }
                    }

                    var tris = subTris[curSub];
                    for (int k = 1; k < nVerts - 1; k++)
                    {
                        tris.Add(baseIdx);
                        if (reverseWinding)
                        {
                            tris.Add(baseIdx + k + 1);
                            tris.Add(baseIdx + k);
                        }
                        else
                        {
                            tris.Add(baseIdx + k);
                            tris.Add(baseIdx + k + 1);
                        }
                    }
                }
            }

            if (vCount == 0) return null;

            var finalGroups = new List<string>(groups.Count);
            var finalSubTris = new List<int[]>(subTris.Count);
            for (int s = 0; s < subTris.Count; s++)
            {
                if (opt.SkipEmptyGroups && subTris[s].Count == 0) continue;
                finalGroups.Add(groups[s]);
                finalSubTris.Add(subTris[s].ToArray());
            }

            var mainVerts = outVerts.ToArray();
            var mainNormals = outNorms.ToArray();
            var mainSubs = finalSubTris.ToArray();

            float[] hullVerts = null;
            int[] hullTris = null;
            if (opt.HullThickness > 0.00001f)
            {
                BuildSmoothInvertedHullPureBcl(
                    mainVerts, mainNormals, mainSubs, finalGroups,
                    opt.HullThickness, opt.SkipOutlineGroup,
                    out hullVerts, out hullTris, opt.HullQuantScale);
            }

            return new RawMeshPayload
            {
                Name = opt.Name,
                Verts = mainVerts,
                Normals = mainNormals,
                Uv1 = outUv1.ToArray(),
                Uv2 = outUv2.ToArray(),
                SubTris = mainSubs,
                Groups = finalGroups,
                HullVerts = hullVerts,
                HullTris = hullTris
            };
        }

        private static void ParseObjFaceToken(string tok, int ptsCount, int uvsCount, int nrmsCount, out int vi, out int ti, out int ni)
        {
            vi = -1; ti = -1; ni = -1;
            int s1 = tok.IndexOf('/');
            if (s1 < 0)
            {
                if (int.TryParse(tok, NumberStyles.Integer, CultureInfo.InvariantCulture, out int kv))
                    vi = kv > 0 ? kv - 1 : ptsCount + kv;
                return;
            }
            if (s1 > 0 && int.TryParse(tok.AsSpan(0, s1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int kv2))
                vi = kv2 > 0 ? kv2 - 1 : ptsCount + kv2;

            int s2 = tok.IndexOf('/', s1 + 1);
            if (s2 < 0)
            {
                if (s1 + 1 < tok.Length && int.TryParse(tok.AsSpan(s1 + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int kt))
                    ti = kt > 0 ? kt - 1 : uvsCount + kt;
                return;
            }
            if (s2 > s1 + 1 && int.TryParse(tok.AsSpan(s1 + 1, s2 - s1 - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int kt2))
                ti = kt2 > 0 ? kt2 - 1 : uvsCount + kt2;
            if (s2 + 1 < tok.Length && int.TryParse(tok.AsSpan(s2 + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int kn))
                ni = kn > 0 ? kn - 1 : nrmsCount + kn;
        }

        /// <summary>
        /// Main-thread Unity <see cref="Mesh"/> uploader for any <see cref="RawMeshPayload"/>
        /// (OBJ or BPC1, with optional inverted hull). Always sets <see cref="HideFlags.DontUnloadUnusedAsset"/>
        /// and automatically selects 32-bit index buffers above 65,535 vertices.
        /// </summary>
        public static UploadedMeshData UploadToUnity(string meshName, RawMeshPayload raw, string namePrefix = "BPF_")
        {
            if (raw == null || raw.Verts == null || raw.Verts.Length == 0) return null;

            int vCount = raw.Verts.Length / 3;
            var mainV = new Vector3[vCount];
            var mainN = new Vector3[vCount];
            var mainU1 = new Vector2[vCount];
            var mainU2 = new Vector2[vCount];

            bool hasNorms = raw.Normals != null && raw.Normals.Length >= vCount * 3;
            bool hasUv1 = raw.Uv1 != null && raw.Uv1.Length >= vCount * 2;
            bool hasUv2 = raw.Uv2 != null && raw.Uv2.Length >= vCount * 2;

            for (int i = 0; i < vCount; i++)
            {
                int o3 = i * 3;
                int o2 = i * 2;
                mainV[i] = new Vector3(raw.Verts[o3], raw.Verts[o3 + 1], raw.Verts[o3 + 2]);
                mainN[i] = hasNorms
                    ? new Vector3(raw.Normals[o3], raw.Normals[o3 + 1], raw.Normals[o3 + 2])
                    : Vector3.up;
                mainU1[i] = hasUv1 ? new Vector2(raw.Uv1[o2], raw.Uv1[o2 + 1]) : Vector2.zero;
                mainU2[i] = hasUv2 ? new Vector2(raw.Uv2[o2], raw.Uv2[o2 + 1]) : new Vector2(0.415f, 0.375f);
            }

            string prefix = string.IsNullOrEmpty(namePrefix) ? "BPF_" : namePrefix;
            string finalName = !string.IsNullOrEmpty(meshName) ? meshName : (raw.Name ?? (prefix + "Mesh"));
            var mesh = new Mesh { name = finalName, hideFlags = HideFlags.DontUnloadUnusedAsset };
            if (vCount > 65535) mesh.indexFormat = IndexFormat.UInt32;
            mesh.vertices = mainV;
            mesh.normals = mainN;
            mesh.uv = mainU1;
            mesh.uv2 = mainU2;
            mesh.subMeshCount = raw.SubTris.Length;
            for (int s = 0; s < raw.SubTris.Length; s++)
                mesh.SetTriangles(raw.SubTris[s], s);
            if (!hasNorms) mesh.RecalculateNormals();
            mesh.RecalculateBounds();

            Mesh hull = null;
            if (raw.HullVerts != null && raw.HullTris != null && raw.HullTris.Length > 0)
            {
                int hvCount = raw.HullVerts.Length / 3;
                var hullV = new Vector3[hvCount];
                for (int i = 0; i < hvCount; i++)
                {
                    int o3 = i * 3;
                    hullV[i] = new Vector3(raw.HullVerts[o3], raw.HullVerts[o3 + 1], raw.HullVerts[o3 + 2]);
                }
                hull = new Mesh { name = finalName + "_OUT", hideFlags = HideFlags.DontUnloadUnusedAsset };
                if (hvCount > 65535) hull.indexFormat = IndexFormat.UInt32;
                hull.vertices = hullV;
                hull.triangles = raw.HullTris;
                hull.RecalculateNormals();
                hull.RecalculateBounds();
            }

            return new UploadedMeshData
            {
                MainMesh = mesh,
                HullMesh = hull,
                Groups = raw.Groups
            };
        }
    }
}
