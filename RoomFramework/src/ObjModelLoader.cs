using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace BluePrinceRooms
{
    /// <summary>
    /// Loads Wavefront OBJ meshes at runtime and dresses them in Blue Prince's native visual style:
    ///   - Bequest__MasterMaterial copy with flat color or tiled texture in _ColorTex
    ///   - UV2 mapped to one of the game's 6 hand-drawn surface presets (plain/wood/knotty/planks/dark/rough)
    ///   - Inverted-hull black Outline mesh on NO LIGHT layer
    ///   - Crisp hexagonal black InkLines along sharp normal creases (> angle) and open borders
    ///   - MeshCollider placed under _COLLIDERS
    /// </summary>
    internal static class ObjModelLoader
    {
        public const string CustomPrefix = "Custom ";
        public const float DefaultOutlineWidth = 0.012f;

        public static readonly Dictionary<string, Rect> Surfaces = new Dictionary<string, Rect>
        {
            { "plain",  Rect.MinMaxRect(0.35f, 0.27f, 0.48f, 0.48f) },
            { "wood",   Rect.MinMaxRect(0.02f, 0.52f, 0.23f, 0.73f) },
            { "knotty", Rect.MinMaxRect(0.35f, 0.52f, 0.48f, 0.73f) },
            { "planks", Rect.MinMaxRect(0.77f, 0.52f, 0.98f, 0.73f) },
            { "dark",   Rect.MinMaxRect(0.02f, 0.27f, 0.23f, 0.48f) },
            { "rough",  Rect.MinMaxRect(0.77f, 0.27f, 0.98f, 0.48f) },
        };

        public static string Attach(
            Transform room,
            RoomPackage pkg,
            string objRelativePath,
            Vector3 pos,
            float yaw,
            Dictionary<string, Color> colors,
            Dictionary<string, string> surfaces,
            Dictionary<string, (Texture2D Image, float Metres)> textures,
            LineSpec lines,
            bool ceiling,
            ICollection<string> glow,
            Dictionary<string, string> shaderOverrides)
        {
            string objText = pkg?.ReadAssetText(objRelativePath);
            if (string.IsNullOrEmpty(objText))
            {
                Core.Log.Warning($"Missing OBJ model: {pkg?.DescribeAsset(objRelativePath) ?? objRelativePath}");
                return null;
            }

            return AttachText(
                room,
                Path.GetFileName(objRelativePath),
                objText,
                pos,
                yaw,
                colors,
                surfaces,
                textures,
                lines,
                ceiling,
                glow,
                shaderOverrides);
        }

        public static string Attach(
            Transform room,
            string objFile,
            Vector3 pos,
            float yaw,
            Dictionary<string, Color> colors,
            Dictionary<string, string> surfaces,
            Dictionary<string, (Texture2D Image, float Metres)> textures,
            LineSpec lines,
            bool ceiling,
            ICollection<string> glow,
            Dictionary<string, string> shaderOverrides)
        {
            if (!File.Exists(objFile))
            {
                Core.Log.Warning($"Missing OBJ model: {objFile}");
                return null;
            }

            return AttachText(
                room,
                Path.GetFileName(objFile),
                File.ReadAllText(objFile),
                pos,
                yaw,
                colors,
                surfaces,
                textures,
                lines,
                ceiling,
                glow,
                shaderOverrides);
        }

        private static string AttachText(
            Transform room,
            string objFileName,
            string objText,
            Vector3 pos,
            float yaw,
            Dictionary<string, Color> colors,
            Dictionary<string, string> surfaces,
            Dictionary<string, (Texture2D Image, float Metres)> textures,
            LineSpec lines,
            bool ceiling,
            ICollection<string> glow,
            Dictionary<string, string> shaderOverrides)
        {
            var master = FindMaterial(room, "Bequest__MasterMaterial");
            var outline = FindMaterial(room, "Outline");
            if (master == null || outline == null)
            {
                Core.Log.Warning("Game materials Bequest__MasterMaterial / Outline not found on template.");
                return null;
            }

            List<string> groups;
            Mesh mesh;
            try { mesh = LoadMeshFromText(objFileName, objText, surfaces, textures, out groups); }
            catch (Exception ex)
            {
                Core.Log.Error($"Failed loading OBJ '{objFileName}': {ex.Message}");
                return null;
            }

            var mats = new Material[groups.Count];
            for (int i = 0; i < groups.Count; i++)
            {
                var gname = groups[i];
                var tint = colors != null && colors.TryGetValue(gname, out var c) ? c : Color.white;
                var img = textures != null && textures.TryGetValue(gname, out var tx) ? tx.Image : null;
                mats[i] = glow != null && glow.Contains(gname)
                    ? CreateGlowMaterial(outline, gname, tint, img)
                    : ApplyShaderOverrides(CreateTintedMaterial(master, gname, tint, img), shaderOverrides);
            }

            var name = CustomPrefix + Path.GetFileNameWithoutExtension(objFileName);
            var cullable = room.Find("_CULLABLE");
            var modelGo = CreatePart(room, name, pos, yaw, ceiling ? "Light Layer 2" : "Light Layer 1", cullable);
            modelGo.AddComponent<MeshFilter>().sharedMesh = mesh;
            modelGo.AddComponent<MeshRenderer>().sharedMaterials = mats;

            var hullGo = CreatePart(room, "OUT_" + name, pos, yaw, "NO LIGHT", cullable);
            hullGo.AddComponent<MeshFilter>().sharedMesh = BuildInvertedHull(mesh, lines?.Outline ?? DefaultOutlineWidth);
            hullGo.AddComponent<MeshRenderer>().sharedMaterial = outline;

            var ink = lines != null ? BuildInkLines(mesh, lines.Angle, lines.Width) : null;
            if (ink != null)
            {
                var inkGo = CreatePart(room, "INK_" + name, pos, yaw, "NO LIGHT", cullable);
                inkGo.AddComponent<MeshFilter>().sharedMesh = ink;
                inkGo.AddComponent<MeshRenderer>().sharedMaterial = outline;
            }

            var colGo = CreatePart(room, name + " Collider", pos, yaw, "Default", room.Find("_COLLIDERS"));
            colGo.AddComponent<MeshCollider>().sharedMesh = mesh;

            Core.DebugInfo($"Attached '{objFileName}': {mesh.vertexCount} verts, {groups.Count} mat(s).");
            return name;
        }

        private static GameObject CreatePart(Transform room, string name, Vector3 pos, float yaw, string layer, Transform parent)
        {
            var go = new GameObject(name);
            int l = LayerMask.NameToLayer(layer);
            if (l >= 0) go.layer = l;
            go.transform.SetParent(room, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = Quaternion.Euler(0f, yaw, 0f);
            go.transform.SetParent(parent != null ? parent : room, true);
            return go;
        }

        private static Mesh LoadMeshFromText(
            string objFileName,
            string objText,
            Dictionary<string, string> surfaces,
            Dictionary<string, (Texture2D Image, float Metres)> textures,
            out List<string> groups)
        {
            var pts = new List<Vector3>();
            var fileUvs = new List<Vector2>();
            var fileNormals = new List<Vector3>();
            var verts = new List<Vector3>();
            var cornerUv = new List<int>();
            var cornerNormal = new List<int>();
            var tris = new List<List<int>>();
            var groupOf = new List<int>();
            groups = new List<string>();
            List<int> cur = null;
            int curGroup = -1;

            using var reader = new StringReader(objText);
            string raw;
            while ((raw = reader.ReadLine()) != null)
            {
                var t = raw.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (t.Length == 0) continue;
                if (t[0] == "v" && t.Length >= 4)
                    pts.Add(new Vector3(F(t[1]), F(t[2]), -F(t[3])));
                else if (t[0] == "vt" && t.Length >= 3)
                    fileUvs.Add(new Vector2(F(t[1]), F(t[2])));
                else if (t[0] == "vn" && t.Length >= 4)
                    fileNormals.Add(new Vector3(F(t[1]), F(t[2]), -F(t[3])).normalized);
                else if (t[0] == "usemtl" && t.Length >= 2)
                {
                    int g = groups.IndexOf(t[1]);
                    if (g < 0) { groups.Add(t[1]); tris.Add(new List<int>()); g = groups.Count - 1; }
                    cur = tris[g];
                    curGroup = g;
                }
                else if (t[0] == "f" && t.Length >= 4)
                {
                    if (cur == null) { groups.Add("default"); tris.Add(cur = new List<int>()); curGroup = 0; }
                    var idx = new int[t.Length - 1];
                    var uvi = new int[t.Length - 1];
                    var nrm = new int[t.Length - 1];
                    for (int i = 1; i < t.Length; i++)
                    {
                        var refs = t[i].Split('/');
                        int k = int.Parse(refs[0], CultureInfo.InvariantCulture);
                        idx[i - 1] = k > 0 ? k - 1 : pts.Count + k;
                        uvi[i - 1] = -1;
                        if (refs.Length >= 2 && refs[1].Length > 0)
                        {
                            int kt = int.Parse(refs[1], CultureInfo.InvariantCulture);
                            uvi[i - 1] = kt > 0 ? kt - 1 : fileUvs.Count + kt;
                        }
                        nrm[i - 1] = -1;
                        if (refs.Length >= 3 && refs[2].Length > 0)
                        {
                            int kn = int.Parse(refs[2], CultureInfo.InvariantCulture);
                            nrm[i - 1] = kn > 0 ? kn - 1 : fileNormals.Count + kn;
                        }
                    }
                    // Mirror Z reverses winding -> emit (0, i+1, i)
                    for (int i = 1; i + 1 < idx.Length; i++)
                    {
                        int[] order = { 0, i + 1, i };
                        for (int k = 0; k < 3; k++)
                        {
                            int c = order[k];
                            cur.Add(verts.Count);
                            verts.Add(pts[idx[c]]);
                            groupOf.Add(curGroup);
                            cornerUv.Add(uvi[c]);
                            cornerNormal.Add(nrm[c]);
                        }
                    }
                }
            }

            var mesh = new Mesh { name = Path.GetFileNameWithoutExtension(objFileName) };
            if (verts.Count > 65535) mesh.indexFormat = IndexFormat.UInt32;
            mesh.vertices = verts.ToArray();
            mesh.subMeshCount = tris.Count;
            for (int i = 0; i < tris.Count; i++) mesh.SetTriangles(tris[i].ToArray(), i);

            var faceN = ComputeFaceNormals(verts);
            var finalN = new Vector3[verts.Count];
            for (int i = 0; i < verts.Count; i++)
                finalN[i] = cornerNormal[i] >= 0 && cornerNormal[i] < fileNormals.Count ? fileNormals[cornerNormal[i]] : faceN[i];
            mesh.normals = finalN;
            mesh.RecalculateBounds();

            var regions = new Rect[groups.Count];
            var repeat = new float[groups.Count];
            for (int i = 0; i < groups.Count; i++)
            {
                string surf = surfaces != null && surfaces.TryGetValue(groups[i], out var s) && Surfaces.ContainsKey(s) ? s : "plain";
                regions[i] = Surfaces[surf];
                repeat[i] = textures != null && textures.TryGetValue(groups[i], out var tx) ? Mathf.Max(0.05f, tx.Metres) : 1f;
            }
            ApplyBoxUv(mesh, faceN, groupOf.ToArray(), regions, repeat, fileUvs, cornerUv);
            mesh.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return mesh;
        }

        private static Vector3[] ComputeFaceNormals(List<Vector3> v)
        {
            var n = new Vector3[v.Count];
            for (int i = 0; i + 2 < v.Count; i += 3)
            {
                var f = Vector3.Cross(v[i + 1] - v[i], v[i + 2] - v[i]).normalized;
                n[i] = n[i + 1] = n[i + 2] = f;
            }
            return n;
        }

        private static void ApplyBoxUv(
            Mesh mesh,
            Vector3[] faceN,
            int[] groupOf,
            Rect[] regions,
            float[] repeat,
            List<Vector2> fileUvs,
            List<int> cornerUv)
        {
            var v = mesh.vertices;
            var uv = new Vector2[v.Length];
            var uv2 = new Vector2[v.Length];
            for (int i = 0; i < v.Length; i++)
            {
                float ax = Mathf.Abs(faceN[i].x), ay = Mathf.Abs(faceN[i].y), az = Mathf.Abs(faceN[i].z);
                Vector2 box = ay >= ax && ay >= az ? new Vector2(v[i].x, v[i].z)
                            : ax >= az ? new Vector2(v[i].z, v[i].y)
                            : new Vector2(v[i].x, v[i].y);
                var r = regions[groupOf[i]];
                uv2[i] = r.center + box * (Mathf.Min(r.width, r.height) * 0.5f / 5.5f);
                if (cornerUv != null && i < cornerUv.Count && cornerUv[i] >= 0 && cornerUv[i] < fileUvs.Count)
                    uv[i] = fileUvs[cornerUv[i]];
                else
                    uv[i] = box / repeat[groupOf[i]];
            }
            mesh.uv = uv;
            mesh.uv2 = uv2;
        }

        private static Mesh BuildInvertedHull(Mesh src, float width)
        {
            var v = src.vertices;
            var n = src.normals;
            var sum = new Dictionary<Vector3Int, Vector3>();
            for (int i = 0; i < v.Length; i++)
            {
                var q = Q(v[i]);
                sum[q] = (sum.TryGetValue(q, out var s) ? s : Vector3.zero) + n[i];
            }
            var outV = new Vector3[v.Length];
            for (int i = 0; i < v.Length; i++)
                outV[i] = v[i] + sum[Q(v[i])].normalized * width;

            var all = src.triangles;
            var outT = new int[all.Length];
            for (int i = 0; i < all.Length; i += 3) { outT[i] = all[i]; outT[i + 1] = all[i + 2]; outT[i + 2] = all[i + 1]; }
            return BuildSimpleMesh(src.name + " outline", outV, outT);
        }

        private static Mesh BuildInkLines(Mesh src, float angleDeg, float width)
        {
            var v = src.vertices;
            var n = src.normals;
            var edges = new Dictionary<(Vector3Int, Vector3Int), List<(Vector3 NA, Vector3 NB, Vector3 Face)>>();
            var ends = new Dictionary<(Vector3Int, Vector3Int), (Vector3 A, Vector3 B)>();

            for (int s = 0; s < src.subMeshCount; s++)
            {
                var t = src.GetTriangles(s);
                for (int i = 0; i < t.Length; i += 3)
                {
                    var face = Vector3.Cross(v[t[i + 1]] - v[t[i]], v[t[i + 2]] - v[t[i]]);
                    if (face.sqrMagnitude < 1e-12f) continue;
                    face.Normalize();
                    for (int e = 0; e < 3; e++)
                    {
                        int a = t[i + e], b = t[i + (e + 1) % 3];
                        var qa = Q(v[a]); var qb = Q(v[b]);
                        if (qa == qb) continue;
                        bool flip = Less(qb, qa);
                        var key = flip ? (qb, qa) : (qa, qb);
                        if (!edges.TryGetValue(key, out var list))
                        {
                            edges[key] = list = new List<(Vector3, Vector3, Vector3)>();
                            ends[key] = flip ? (v[b], v[a]) : (v[a], v[b]);
                        }
                        list.Add(flip ? (n[b], n[a], face) : (n[a], n[b], face));
                    }
                }
            }

            float cos = Mathf.Cos(angleDeg * Mathf.Deg2Rad);
            var outV = new List<Vector3>();
            var outT = new List<int>();
            foreach (var kv in edges)
            {
                var list = kv.Value;
                bool ink = list.Count == 1;
                var side = list[0].Face;
                for (int i = 0; i < list.Count && !ink; i++)
                    for (int j = i + 1; j < list.Count && !ink; j++)
                        if (Vector3.Dot(list[i].NA, list[j].NA) < cos || Vector3.Dot(list[i].NB, list[j].NB) < cos)
                        { ink = true; side = list[i].Face + list[j].Face; }
                if (ink) AppendTube(ends[kv.Key].A, ends[kv.Key].B, side, width, outV, outT);
            }
            return outT.Count == 0 ? null : BuildSimpleMesh(src.name + " ink", outV.ToArray(), outT.ToArray());
        }

        private static void AppendTube(Vector3 a, Vector3 b, Vector3 up, float r, List<Vector3> v, List<int> t)
        {
            var d = (b - a).normalized;
            var u = Vector3.ProjectOnPlane(up, d);
            if (u.sqrMagnitude < 1e-8f) u = Vector3.ProjectOnPlane(Mathf.Abs(d.y) < 0.9f ? Vector3.up : Vector3.right, d);
            u.Normalize();
            var w = Vector3.Cross(d, u);
            a -= d * r; b += d * r;
            int b0 = v.Count;
            for (int k = 0; k < 6; k++)
            {
                float ang = k * Mathf.PI / 3f;
                var o = (u * Mathf.Cos(ang) + w * Mathf.Sin(ang)) * r;
                v.Add(a + o); v.Add(b + o);
            }
            for (int k = 0; k < 6; k++)
            {
                int k2 = (k + 1) % 6;
                int a0 = b0 + 2 * k, a1 = b0 + 2 * k + 1, c0 = b0 + 2 * k2, c1 = b0 + 2 * k2 + 1;
                // Two-sided faces so ink renders regardless of camera angle
                t.Add(a0); t.Add(c1); t.Add(a1);
                t.Add(a0); t.Add(c0); t.Add(c1);
                t.Add(a0); t.Add(a1); t.Add(c1);
                t.Add(a0); t.Add(c1); t.Add(c0);
            }
        }

        private static Mesh BuildSimpleMesh(string name, Vector3[] vertices, int[] triangles)
        {
            var m = new Mesh { name = name };
            if (vertices.Length > 65535) m.indexFormat = IndexFormat.UInt32;
            m.vertices = vertices;
            m.triangles = triangles;
            m.RecalculateNormals();
            m.RecalculateBounds();
            m.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return m;
        }

        private static Material CreateTintedMaterial(Material master, string name, Color c, Texture2D image)
        {
            var m = new Material(master) { name = "Custom " + name };
            bool hasCustomTexture = image != null;
            if (!hasCustomTexture)
            {
                image = new Texture2D(4, 4, TextureFormat.RGBA32, false) { hideFlags = HideFlags.DontUnloadUnusedAsset };
                var px = new Color[16];
                for (int i = 0; i < 16; i++) px[i] = c;
                image.SetPixels(px);
                image.Apply();
            }
            m.SetTexture("_ColorTex", image);
            m.SetTextureScale("_ColorTex", Vector2.one);
            m.SetTextureOffset("_ColorTex", Vector2.zero);
            m.SetFloat("_OpacityHashes", 0f);
            if (hasCustomTexture)
            {
                // Keep painted wall art & crisp floor textures clean without gritty dirt overlay or harsh specular glare
                if (m.HasProperty("_OpacityDirt")) m.SetFloat("_OpacityDirt", 0f);
                if (m.HasProperty("_SpecularOpacity")) m.SetFloat("_SpecularOpacity", 0f);
            }
            else
            {
                // Keep untextured solid metals/plaster at vanilla Bequest__MasterMaterial's matte default (0.005; overridable via model.shader)
                if (m.HasProperty("_SpecularOpacity")) m.SetFloat("_SpecularOpacity", 0.005f);
            }
            m.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return m;
        }

        private static Material ApplyShaderOverrides(Material m, Dictionary<string, string> overrides)
        {
            if (overrides == null) return m;
            foreach (var kv in overrides)
            {
                if (!m.HasProperty(kv.Key)) continue;
                if (kv.Value.StartsWith("#") && ColorUtil.TryParseHex(kv.Value, out var col)) m.SetColor(kv.Key, col);
                else if (float.TryParse(kv.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var f)) m.SetFloat(kv.Key, f);
            }
            return m;
        }

        private static Material CreateGlowMaterial(Material standard, string name, Color c, Texture2D image)
        {
            var m = new Material(standard) { name = "Custom glow " + name };
            m.SetColor("_Color", (image != null ? Color.white : c) * 0.3f);
            if (image != null) { m.SetTexture("_MainTex", image); m.SetTexture("_EmissionMap", image); }
            m.EnableKeyword("_EMISSION");
            m.SetColor("_EmissionColor", image != null ? Color.white * 0.7f : c * 0.8f);
            m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
            m.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return m;
        }

        private static Material FindMaterial(Transform root, string name)
        {
            var rs = root.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < rs.Length; i++)
            {
                var ms = rs[i].sharedMaterials;
                for (int j = 0; j < ms.Length; j++)
                    if (ms[j] != null && ms[j].name == name) return ms[j];
            }
            return null;
        }

        private static Vector3Int Q(Vector3 p) => new Vector3Int(Mathf.RoundToInt(p.x * 10000f), Mathf.RoundToInt(p.y * 10000f), Mathf.RoundToInt(p.z * 10000f));
        private static bool Less(Vector3Int a, Vector3Int b) => a.x != b.x ? a.x < b.x : a.y != b.y ? a.y < b.y : a.z < b.z;
        private static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);
    }
}
