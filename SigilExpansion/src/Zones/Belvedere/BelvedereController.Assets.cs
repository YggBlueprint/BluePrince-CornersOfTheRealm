using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using BluePrinceExpansion.Quests;
using BluePrinceFramework.Assets;
using BluePrinceRooms;
using Il2Cpp;
using UnityEngine;
using UnityEngine.Rendering;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    public sealed partial class BelvedereController : IExpansionModule
    {
        // --------------------------------------------------------------------
        // Pure-Managed Background OBJ + Smooth-Normal Hull Parser
        // --------------------------------------------------------------------
        private static void EnsureParseStarted(string resourceName, float hullThickness)
        {
            if (_bundleCache.ContainsKey(resourceName) || _parseTasks.ContainsKey(resourceName))
                return;

            byte[] rawBytes = ReadEmbeddedResourceBytes(resourceName);
            if (rawBytes == null || rawBytes.Length == 0)
            {
                ExpansionCore.Log.Warning($"[Belvedere] Missing embedded OBJ resource '{resourceName}'.");
                return;
            }

            _parseTasks[resourceName] = Task.Run(() => ParseObjBundleOffThread(resourceName, rawBytes, hullThickness));
        }

        private static List<UploadedChunk> TryGetUploadedBundle(string resourceName)
        {
            if (_bundleCache.TryGetValue(resourceName, out var cached) && cached != null)
                return cached;

            if (!_parseTasks.TryGetValue(resourceName, out var task) || !task.IsCompleted)
                return null;

            _parseTasks.Remove(resourceName);
            if (task.IsFaulted || task.Result == null)
            {
                ExpansionCore.Log.Warning($"[Belvedere] Background parse failed for '{resourceName}': {task.Exception?.GetBaseException()?.Message}");
                return null;
            }

            var list = new List<UploadedChunk>(task.Result.Count);
            for (int i = 0; i < task.Result.Count; i++)
            {
                var up = UploadChunk(resourceName, task.Result[i]);
                if (up != null) list.Add(up);
            }
            _bundleCache[resourceName] = list;
            return list;
        }

        private static byte[] ReadEmbeddedResourceBytes(string resourceName) =>
            EmbeddedAssetLoader.ReadBytes(Assembly.GetExecutingAssembly(), resourceName);

        private sealed class ChunkBuilder
        {
            public string Key;
            public readonly List<float> Verts = new List<float>(32768);
            public readonly List<float> Nrms = new List<float>(32768);
            public readonly List<float> Uv1s = new List<float>(21845);
            public readonly List<float> Uv2s = new List<float>(21845);
            public readonly List<string> Groups = new List<string>(16);
            public readonly List<List<int>> SubTris = new List<List<int>>(16);
            public int VCount;
        }

        /// <summary>
        /// 100% pure .NET BCL OBJ parser for Blender `forward_axis="NEGATIVE_Z", up_axis="Y"` exports.
        /// Negates ONLY Z (x, y, -z) & reverses triangle winding so Unity's left-handed coordinate frame
        /// matches Room/World coordinates 1:1 with outward normals and preserves exact Blender `vt` UVs!
        /// NEVER touches UnityEngine or Il2Cpp types on the worker thread.
        /// </summary>
        private static List<RawObjectChunk> ParseObjBundleOffThread(string resourceName, byte[] rawBytes, float hullThickness)
        {
            var pts = new List<float>(65536);
            var uvs = new List<float>(65536);
            var fileNrms = new List<float>(65536);

            var builders = new Dictionary<string, ChunkBuilder>(StringComparer.OrdinalIgnoreCase);
            ChunkBuilder curBuilder = GetOrAddBuilder(builders, "Main");
            string curMat = "Mat_Limestone";
            List<int> curTris = null;
            bool isRoom46Bundle = string.Equals(resourceName, ObjRoom46, StringComparison.Ordinal);
            bool isLegacyRank9RoofCandidate = false;

            const float plainU = 0.415f, plainV = 0.375f;
            const float roughU = 0.435f, roughV = 0.375f;

            using (var ms = new MemoryStream(rawBytes, writable: false))
            using (var reader = new StreamReader(ms))
            {
                string raw;
                while ((raw = reader.ReadLine()) != null)
                {
                    if (raw.Length < 3) continue;
                    char c0 = raw[0];

                    if (c0 == 'o' && raw[1] == ' ')
                    {
                        string objName = raw.Substring(2).Trim();
                        string key = objName.StartsWith("Room46Wing_", StringComparison.OrdinalIgnoreCase)
                            ? "Room46Wing"
                            : objName.StartsWith("Rank9Roof_", StringComparison.OrdinalIgnoreCase)
                                ? "Rank9ManorRoof"
                                : objName.StartsWith("GatehouseA9BackPlug_", StringComparison.OrdinalIgnoreCase)
                                    ? "GatehouseA9BackPlug"
                                    : objName.StartsWith("GatehouseE9BackPlug_", StringComparison.OrdinalIgnoreCase)
                                        ? "GatehouseE9BackPlug"
                                        : objName.StartsWith("GatehouseA9OpenRamp_", StringComparison.OrdinalIgnoreCase)
                                            ? "GatehouseA9OpenRamp"
                                            : objName.StartsWith("GatehouseE9OpenRamp_", StringComparison.OrdinalIgnoreCase)
                                                ? "GatehouseE9OpenRamp"
                                                : objName.StartsWith("Rank9B9Plug_", StringComparison.OrdinalIgnoreCase)
                                                    ? "Rank9B9Plug"
                                                    : objName.StartsWith("Rank9D9Plug_", StringComparison.OrdinalIgnoreCase)
                                                        ? "Rank9D9Plug"
                                                        : objName.StartsWith("Rank9B9Portal_", StringComparison.OrdinalIgnoreCase)
                                                            ? "Rank9B9Portal"
                                                            : objName.StartsWith("Rank9D9Portal_", StringComparison.OrdinalIgnoreCase)
                                                                ? "Rank9D9Portal"
                                                                : objName.StartsWith("Gazebo_MaryLetter_", StringComparison.OrdinalIgnoreCase)
                                                                    ? MaryLetterDocName
                                                                    : string.Equals(objName, "Overlook_VanillaCavern_Trimmed", StringComparison.OrdinalIgnoreCase)
                                                                        ? "OverlookVanillaCavern"
                                                                        : (SplitObjectNames.Contains(objName) ? objName : "Main");
                        curBuilder = GetOrAddBuilder(builders, key);
                        curTris = null;
                        isLegacyRank9RoofCandidate = isRoom46Bundle &&
                            (string.Equals(objName, "Rank9_Masonry", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(objName, "Rank9_Trim", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(objName, "Rank9_SlateRoof", StringComparison.OrdinalIgnoreCase));
                    }
                    else if (c0 == 'v' && raw[1] == ' ')
                    {
                        var t = raw.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                        if (t.Length >= 4)
                        {
                            pts.Add( float.Parse(t[1], CultureInfo.InvariantCulture));
                            pts.Add( float.Parse(t[2], CultureInfo.InvariantCulture));
                            pts.Add(-float.Parse(t[3], CultureInfo.InvariantCulture));
                        }
                    }
                    else if (c0 == 'v' && raw[1] == 't' && raw[2] == ' ')
                    {
                        var t = raw.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                        if (t.Length >= 3)
                        {
                            uvs.Add(float.Parse(t[1], CultureInfo.InvariantCulture));
                            uvs.Add(float.Parse(t[2], CultureInfo.InvariantCulture));
                        }
                    }
                    else if (c0 == 'v' && raw[1] == 'n' && raw[2] == ' ')
                    {
                        var t = raw.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                        if (t.Length >= 4)
                        {
                            float nx =  float.Parse(t[1], CultureInfo.InvariantCulture);
                            float ny =  float.Parse(t[2], CultureInfo.InvariantCulture);
                            float nz = -float.Parse(t[3], CultureInfo.InvariantCulture);
                            float len = (float)Math.Sqrt(nx * nx + ny * ny + nz * nz);
                            if (len > 1e-6f) { nx /= len; ny /= len; nz /= len; }
                            else { nx = 0f; ny = 1f; nz = 0f; }
                            fileNrms.Add(nx);
                            fileNrms.Add(ny);
                            fileNrms.Add(nz);
                        }
                    }
                    else if (c0 == 'u' && raw.StartsWith("usemtl ", StringComparison.Ordinal))
                    {
                        curMat = raw.Substring(7).Trim();
                        curTris = GetOrAddSubTris(curBuilder, curMat);
                    }
                    else if (c0 == 'f' && raw[1] == ' ')
                    {
                        var t = raw.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                        if (t.Length < 4) continue;
                        if (curTris == null) curTris = GetOrAddSubTris(curBuilder, curMat);

                        bool rough = MaterialSpecs.TryGetValue(curMat, out var sp) && sp.RoughSurface;
                        float u2 = rough ? roughU : plainU;
                        float v2 = rough ? roughV : plainV;

                        int nVerts = t.Length - 1;
                        int ptsCount = pts.Count / 3;
                        int uvsCount = uvs.Count / 2;
                        int nrmsCount = fileNrms.Count / 3;

                        // Route legacy pre-reexport Rank 9 central roof & upper eave faces (|X|<=16.40, Y>=4.10, Z<=0.15)
                        // into the toggleable "Rank9ManorRoof" chunk so they hide cleanly whenever standing inside Rank 9!
                        ChunkBuilder faceBuilder = curBuilder;
                        List<int> faceTris = curTris;
                        if (isLegacyRank9RoofCandidate)
                        {
                            float maxAbsX = 0f, minY = float.MaxValue, maxY = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
                            for (int i = 1; i <= nVerts; i++)
                            {
                                string tok = t[i];
                                int s1 = tok.IndexOf('/');
                                int vi = int.Parse(s1 < 0 ? tok : tok.Substring(0, s1), CultureInfo.InvariantCulture) - 1;
                                if (vi >= 0 && vi < ptsCount)
                                {
                                    int o = vi * 3;
                                    float ax = Math.Abs(pts[o]);
                                    float py = pts[o + 1];
                                    float pz = pts[o + 2];
                                    if (ax > maxAbsX) maxAbsX = ax;
                                    if (py < minY) minY = py;
                                    if (py > maxY) maxY = py;
                                    if (pz < minZ) minZ = pz;
                                    if (pz > maxZ) maxZ = pz;
                                }
                            }
                            if (maxAbsX <= 16.40f && minY >= 4.10f && maxZ <= 0.15f && (minZ < -1.0f || maxY > 4.52f))
                            {
                                faceBuilder = GetOrAddBuilder(builders, "Rank9ManorRoof");
                                faceTris = GetOrAddSubTris(faceBuilder, curMat);
                            }
                        }

                        int baseIdx = faceBuilder.VCount;

                        for (int i = 1; i <= nVerts; i++)
                        {
                            string tok = t[i];
                            int s1 = tok.IndexOf('/');
                            int vi, ti = -1, ni = -1;
                            if (s1 < 0)
                            {
                                vi = int.Parse(tok, CultureInfo.InvariantCulture) - 1;
                            }
                            else
                            {
                                vi = int.Parse(tok.Substring(0, s1), CultureInfo.InvariantCulture) - 1;
                                int s2 = tok.IndexOf('/', s1 + 1);
                                if (s2 < 0)
                                {
                                    if (s1 + 1 < tok.Length)
                                        ti = int.Parse(tok.Substring(s1 + 1), CultureInfo.InvariantCulture) - 1;
                                }
                                else
                                {
                                    if (s2 > s1 + 1)
                                        ti = int.Parse(tok.Substring(s1 + 1, s2 - s1 - 1), CultureInfo.InvariantCulture) - 1;
                                    if (s2 + 1 < tok.Length)
                                        ni = int.Parse(tok.Substring(s2 + 1), CultureInfo.InvariantCulture) - 1;
                                }
                            }

                            float px = 0f, py = 0f, pz = 0f;
                            if (vi >= 0 && vi < ptsCount)
                            {
                                int o = vi * 3;
                                px = pts[o]; py = pts[o + 1]; pz = pts[o + 2];
                            }

                            float u1 = px * 0.25f, v1 = pz * 0.25f;
                            if (ti >= 0 && ti < uvsCount)
                            {
                                int o = ti * 2;
                                u1 = uvs[o]; v1 = uvs[o + 1];
                            }

                            float nx = 0f, ny = 1f, nz = 0f;
                            if (ni >= 0 && ni < nrmsCount)
                            {
                                int o = ni * 3;
                                nx = fileNrms[o]; ny = fileNrms[o + 1]; nz = fileNrms[o + 2];
                            }

                            faceBuilder.Verts.Add(px); faceBuilder.Verts.Add(py); faceBuilder.Verts.Add(pz);
                            faceBuilder.Nrms.Add(nx);  faceBuilder.Nrms.Add(ny);  faceBuilder.Nrms.Add(nz);
                            faceBuilder.Uv1s.Add(u1);  faceBuilder.Uv1s.Add(v1);
                            faceBuilder.Uv2s.Add(u2);  faceBuilder.Uv2s.Add(v2);
                            faceBuilder.VCount++;
                        }

                        // Reverse triangle winding because Z was negated (RH OBJ -> LH Unity outward front faces)
                        for (int k = 1; k < nVerts - 1; k++)
                        {
                            faceTris.Add(baseIdx);
                            faceTris.Add(baseIdx + k + 1);
                            faceTris.Add(baseIdx + k);
                        }
                    }
                }
            }

            var results = new List<RawObjectChunk>(builders.Count);
            foreach (var kv in builders)
            {
                var cb = kv.Value;
                if (cb.VCount == 0) continue;

                var mainVerts = cb.Verts.ToArray();
                var mainNormals = cb.Nrms.ToArray();
                var mainSubTris = new int[cb.SubTris.Count][];
                for (int s = 0; s < cb.SubTris.Count; s++)
                    mainSubTris[s] = cb.SubTris[s].ToArray();

                // Pure-BCL runtime grounding & clipping fixes for pre-reexport OBJs
                // (auto-skips automatically once Blender re-exports grounded/clamped OBJs!).
                ApplyConnectorRockRuntimeFixes(resourceName, cb.Key, mainVerts, mainNormals, mainSubTris, cb.Groups);
                ApplyRank9AndGatehouseRuntimeFixes(resourceName, cb.Key, mainVerts, mainNormals, mainSubTris, cb.Groups);
                ApplyDoorAndPlinthZFightRuntimeFixes(resourceName, cb.Key, mainVerts, mainNormals, mainSubTris, cb.Groups);

                float[] hullVerts = null;
                int[] hullTris = null;

                // NEVER generate an inverted-hull OUT_Mesh on single-sided open vanilla cave shells
                // ("OverlookVanillaCavern"): reversed winding turns the entire exterior backface into a
                // solid pitch-black silhouette over East Garden and across the Overlook North stairs!
                bool skipChunkOutline = string.Equals(cb.Key, "OverlookVanillaCavern", StringComparison.OrdinalIgnoreCase);
                if (!skipChunkOutline && hullThickness > 0.0005f)
                {
                    MeshAssetService.BuildSmoothInvertedHullPureBcl(
                        mainVerts, mainNormals, mainSubTris, cb.Groups,
                        hullThickness, ShouldSkipOutline,
                        out hullVerts, out hullTris, positionQuantScale: 500f);
                }

                results.Add(new RawObjectChunk
                {
                    ObjectKey = cb.Key,
                    MainVerts = mainVerts,
                    MainNormals = mainNormals,
                    MainUv1 = cb.Uv1s.ToArray(),
                    MainUv2 = cb.Uv2s.ToArray(),
                    MainSubTris = mainSubTris,
                    Groups = cb.Groups,
                    HullVerts = hullVerts,
                    HullTris = hullTris
                });
            }

            return results;
        }

        /// <summary>
        /// 100% pure .NET BCL geometry guards for pre-reexport Option A1 connector OBJs
        /// (auto-skip cleanly once Blender re-exports updated OBJs):
        ///   1. `en_connector_overlook_cavern.obj` ("OverlookVanillaCavern"): removes the 28 stray floating
        ///      North-stair ribbon triangles (local X<46.8, Z>2.2, Y>-2.5) hovering above the descending Overlook stairs.
        ///   2. `en_connector_cove.obj` ("Main"):
        ///      - Clamps cliff-skirt crag vertices (skirt_crag 321, minY<-0.50, maxY>-0.05) poking up to Y=+0.80m through the
        ///        cobblestone tunnel floor past the SE iron gate (Z[-8.5..7.20]) cleanly below Y=-0.15m across ALL 8 adjacent
        ///        triangles (including upper crown faces f 972 976 971 at minY=-0.807 and f 971 976 975 at minY=-0.929).
        ///      - Lifts Leg 2's South end-cap outer crown (Z~1.20, Y[2.95..3.21]) up to Y=3.36m to seal the 7cm
        ///        ceiling slit behind Leg 1's Y=3.23m vault arch.
        /// </summary>
        /// <summary>
        /// 100% pure .NET BCL coplanar Z-fighting guards for pre-reexport Belvedere OBJs
        /// (auto-skip cleanly once Blender re-exports updated OBJs):
        ///   1. Gatehouse & Room 46 arched oak doors: offsets Mat_WroughtIron strap hinges at |z| in [0.065..0.0725]
        ///      outward by +8mm so they sit cleanly proud of the coplanar raised Mat_OakDoor panels (|z| = 0.071).
        ///   2. East North Alcove stone bench plinth (belvedere_props.obj): sinks bottom vertices at Y~0.000
        ///      down to Y=-0.015 so the plinth underside never z-fights with Terrace_Flagstones at Y=0.000.
        ///   3. Room 46 East/West window spandrel masonry (belvedere_room46.obj): sinks top vertices at Y=0.500
        ///      down to Y=0.440 so Mat_Limestone never z-fights with the coplanar Mat_LimestoneTrim sill at Y=0.500.
        ///   4. Concave garden bed turf & snow caps (belvedere_props.obj / belvedere_snow_overlay.obj): strips
        ///      inverted-normal exterior overhang triangles emitted by Blender's legacy BEAUTY n-gon triangulation
        ///      across concave curbs (whose reversed OUT_Mesh hull rendered as pitch-black crescents over flagstones).
        /// </summary>
        private static void ApplyDoorAndPlinthZFightRuntimeFixes(string resourceName, string objectKey, float[] verts, float[] normals, int[][] subTris, List<string> groups)
        {
            if (verts == null || subTris == null || groups == null) return;

            bool isDoorObj = string.Equals(resourceName, ObjGHDoorEast, StringComparison.Ordinal)
                || string.Equals(resourceName, ObjGHDoorWest, StringComparison.Ordinal)
                || string.Equals(resourceName, ObjR46DoorEast, StringComparison.Ordinal)
                || string.Equals(resourceName, ObjR46DoorWest, StringComparison.Ordinal);

            if (isDoorObj)
            {
                int ironSub = -1;
                for (int s = 0; s < groups.Count && s < subTris.Length; s++)
                {
                    if (string.Equals(groups[s], "Mat_WroughtIron", StringComparison.OrdinalIgnoreCase))
                    {
                        ironSub = s;
                        break;
                    }
                }
                if (ironSub < 0) return;

                var tris = subTris[ironSub];
                var moved = new HashSet<int>();
                for (int i = 0; i < tris.Length; i++)
                {
                    int vi = tris[i];
                    if (!moved.Add(vi)) continue;
                    int baseIdx = vi * 3;
                    float y = verts[baseIdx + 1];
                    float z = verts[baseIdx + 2];
                    float az = z < 0f ? -z : z;
                    // Strictly target horizontal strap hinges (Y < 1.90, |z| in [0.065..0.0725]); leave radial fanlight bars intact
                    if (y < 1.90f && az >= 0.065f && az <= 0.0725f)
                        verts[baseIdx + 2] = z + (z >= 0f ? 0.008f : -0.008f);
                }
                return;
            }

            if (string.Equals(resourceName, ObjRoom46, StringComparison.Ordinal) &&
                string.Equals(objectKey, "Room46Wing", StringComparison.OrdinalIgnoreCase))
            {
                int stoneSub = -1;
                for (int s = 0; s < groups.Count && s < subTris.Length; s++)
                {
                    if (string.Equals(groups[s], "Mat_Limestone", StringComparison.OrdinalIgnoreCase))
                    {
                        stoneSub = s;
                        break;
                    }
                }
                if (stoneSub >= 0)
                {
                    var tris = subTris[stoneSub];
                    var moved = new HashSet<int>();
                    for (int i = 0; i < tris.Length; i++)
                    {
                        int vi = tris[i];
                        if (!moved.Add(vi)) continue;
                        int baseIdx = vi * 3;
                        float ax = verts[baseIdx];
                        if (ax < 0f) ax = -ax;
                        float y = verts[baseIdx + 1];
                        float z = verts[baseIdx + 2];
                        // East & West window reveal masonry recess (60 mm behind Mat_LimestoneTrim on all 4 sides):
                        // 1. Spandrel top (Y=0.500 -> 0.440)
                        if (ax >= 4.62f && ax <= 5.02f && z >= 4.88f && z <= 5.96f && y >= 0.49f && y <= 0.51f)
                            verts[baseIdx + 1] = 0.44f;
                        // 2. Header bottom (Y=2.720 -> 2.780)
                        else if (ax >= 4.62f && ax <= 5.02f && z >= 4.88f && z <= 5.96f && y >= 2.69f && y <= 2.75f)
                            verts[baseIdx + 1] = 2.78f;
                        // 3. South pier North face (Z=4.920 -> 4.860, full wall height Y=[0..5.10] including bevel shoulder)
                        if (ax >= 4.62f && ax <= 5.02f && z >= 4.88f && z <= 4.94f && y <= 5.15f)
                            verts[baseIdx + 2] = 4.86f;
                        // 4. North pier South face (Z=5.920 -> 5.980, full wall height Y=[0..5.10] including bevel shoulder)
                        else if (ax >= 4.62f && ax <= 5.02f && z >= 5.90f && z <= 5.96f && y <= 5.15f)
                            verts[baseIdx + 2] = 5.98f;
                        // 5. North doorway header soffit (|X|<=0.88, Z=[9.31..9.67], Y=2.24 & bevel Y=2.27 -> +0.08m to 2.32/2.35)
                        //    Separates Room46Wing_Masonry cleanly above Room46Passage_Stone ceiling (Y=2.24) and
                        //    Room46Wing_Trim lintel underside (Y=2.30), eliminating coplanar ceiling Z-fighting.
                        if (ax <= 0.88f && z >= 9.31f && z <= 9.67f && y >= 2.22f && y <= 2.29f)
                            verts[baseIdx + 1] = y + 0.08f;
                    }
                }
                return;
            }

            if (string.Equals(resourceName, ObjRoom46, StringComparison.Ordinal) &&
                string.Equals(objectKey, "Main", StringComparison.OrdinalIgnoreCase))
            {
                // Gatehouse A9/E9 front inner pier (Box 4a: |x| in [18.58..19.62], z in [2.84..3.20]) previously extended
                // to Y=4.25, overlapping the upper Gatehouse ceiling masonry (Box 3: Y in [3.12..4.25]) coplanarly at Z=3.20.
                // Cap Box 4a's upper vertices down to Y=3.115 (auto-skips once Blender re-exports with height=cav_h).
                int stoneSub = -1;
                for (int s = 0; s < groups.Count && s < subTris.Length; s++)
                {
                    if (string.Equals(groups[s], "Mat_Limestone", StringComparison.OrdinalIgnoreCase))
                    {
                        stoneSub = s;
                        break;
                    }
                }
                if (stoneSub >= 0)
                {
                    var tris = subTris[stoneSub];
                    var moved = new HashSet<int>();
                    for (int i = 0; i < tris.Length; i += 3)
                    {
                        if (i + 2 >= tris.Length) break;
                        bool allInPier = true;
                        for (int k = 0; k < 3; k++)
                        {
                            int o = tris[i + k] * 3;
                            float ax = verts[o] < 0f ? -verts[o] : verts[o];
                            float pz = verts[o + 2];
                            if (ax < 18.57f || ax > 19.63f || pz < 2.83f || pz > 3.21f)
                            {
                                allInPier = false;
                                break;
                            }
                        }
                        if (!allInPier) continue;

                        for (int k = 0; k < 3; k++)
                        {
                            int vi = tris[i + k];
                            if (!moved.Add(vi)) continue;
                            int o = vi * 3;
                            float py = verts[o + 1];
                            if (py >= 4.00f)
                                verts[o + 1] = py >= 4.24f ? 3.115f : 3.095f;
                        }
                    }
                }
                return;
            }

            if (string.Equals(resourceName, ObjProps, StringComparison.Ordinal))
            {
                for (int s = 0; s < groups.Count && s < subTris.Length; s++)
                {
                    if (string.Equals(groups[s], "Mat_LimestoneTrim", StringComparison.OrdinalIgnoreCase))
                    {
                        var tris = subTris[s];
                        var moved = new HashSet<int>();
                        List<int> keptCurbTris = null;
                        for (int i = 0; i + 2 < tris.Length; i += 3)
                        {
                            int i0 = tris[i], i1 = tris[i + 1], i2 = tris[i + 2];
                            int o0 = i0 * 3, o1 = i1 * 3, o2 = i2 * 3;
                            float y0 = verts[o0 + 1], y1 = verts[o1 + 1], y2 = verts[o2 + 1];
                            float cx = (verts[o0] + verts[o1] + verts[o2]) * (1f / 3f);
                            float cz = (verts[o0 + 2] + verts[o1 + 2] + verts[o2 + 2]) * (1f / 3f);
                            float ax = cx < 0f ? -cx : cx;

                            // Compute geometric face normal (LH Unity winding)
                            float e1x = verts[o1] - verts[o0], e1y = y1 - y0, e1z = verts[o1 + 2] - verts[o0 + 2];
                            float e2x = verts[o2] - verts[o0], e2y = y2 - y0, e2z = verts[o2 + 2] - verts[o0 + 2];
                            float fny = e1z * e2x - e1x * e2z;

                            // 1. Strip degenerate/inverted reflex-corner fold-over triangles on the East/West flank
                            //    garden bed curbs (|X| in [8.3..9.5], Z in [5.0..10.2]):
                            //    - Inverted top chamfer (minY >= 0.265, fny < -1e-6)
                            //    - Inverted coping underside fold (Y ~ 0.220, fny > +1e-6 with small pinched edge)
                            bool dropTri = false;
                            if (ax >= 8.30f && ax <= 9.50f && cz >= 5.00f && cz <= 10.20f)
                            {
                                float minY = Math.Min(y0, Math.Min(y1, y2));
                                if (minY >= 0.265f && fny < -1e-6f)
                                {
                                    dropTri = true;
                                }
                                else if (Math.Abs(y0 - 0.220f) < 0.004f && Math.Abs(y1 - 0.220f) < 0.004f && Math.Abs(y2 - 0.220f) < 0.004f)
                                {
                                    // Curb wall top cap (upward-facing at Y=0.220) is coplanar with coping bottom cap (Y=0.220).
                                    // Lift the hidden curb wall top cap 8mm up inside the coping cap (Y=0.228) to eliminate Z-fighting!
                                    if (fny > 1e-6f)
                                    {
                                        // Check if this is the inverted reflex-corner sliver (area < 0.015 m^2) vs normal curb top cap
                                        if (fny < 0.015f)
                                        {
                                            dropTri = true;
                                        }
                                        else
                                        {
                                            if (moved.Add(i0)) verts[o0 + 1] = 0.228f;
                                            if (moved.Add(i1)) verts[o1 + 1] = 0.228f;
                                            if (moved.Add(i2)) verts[o2 + 1] = 0.228f;
                                        }
                                    }
                                }
                            }
                            else if (cz >= 4.00f && cz <= 19.50f &&
                                     Math.Abs(y0 - 0.220f) < 0.004f && Math.Abs(y1 - 0.220f) < 0.004f && Math.Abs(y2 - 0.220f) < 0.004f &&
                                     fny > 1e-6f)
                            {
                                // Lift all other garden bed curb wall top caps from Y=0.220 -> Y=0.228 inside the coping cap
                                if (moved.Add(i0)) verts[o0 + 1] = 0.228f;
                                if (moved.Add(i1)) verts[o1 + 1] = 0.228f;
                                if (moved.Add(i2)) verts[o2 + 1] = 0.228f;
                            }

                            if (dropTri)
                            {
                                if (keptCurbTris == null)
                                {
                                    keptCurbTris = new List<int>(tris.Length);
                                    for (int k = 0; k < i; k++) keptCurbTris.Add(tris[k]);
                                }
                            }
                            else if (keptCurbTris != null)
                            {
                                keptCurbTris.Add(i0); keptCurbTris.Add(i1); keptCurbTris.Add(i2);
                            }

                            // East North Alcove stone bench plinth (X[10.625..13.775], Z[17.800..19.100], Y=0.000 -> -0.015)
                            for (int k = 0; k < 3; k++)
                            {
                                int vi = tris[i + k];
                                int baseIdx = vi * 3;
                                float x = verts[baseIdx];
                                float y = verts[baseIdx + 1];
                                float z = verts[baseIdx + 2];
                                if (x >= 10.55f && x <= 13.85f && z >= 17.75f && z <= 19.15f && y >= -0.004f && y <= 0.004f && moved.Add(vi))
                                    verts[baseIdx + 1] = -0.015f;
                            }
                        }
                        if (keptCurbTris != null)
                            subTris[s] = keptCurbTris.ToArray();
                    }
                    else if (string.Equals(groups[s], "Mat_Turf_Normal", StringComparison.OrdinalIgnoreCase))
                    {
                        StripInvertedHorizontalCapTriangles(verts, normals, ref subTris[s], topY: 0.19f, botY: 0.02f, retriangulateFlankTop: true);
                    }
                }
                return;
            }

            if (string.Equals(resourceName, ObjSnowOverlay, StringComparison.Ordinal))
            {
                for (int s = 0; s < groups.Count && s < subTris.Length; s++)
                {
                    if (string.Equals(groups[s], "Mat_Snow", StringComparison.OrdinalIgnoreCase))
                    {
                        StripInvertedHorizontalCapTriangles(verts, normals, ref subTris[s], topY: 0.235f, botY: 0.185f, retriangulateFlankTop: false);
                    }
                }
            }
        }

        private static void StripInvertedHorizontalCapTriangles(float[] verts, float[] normals, ref int[] tris, float topY, float botY, bool retriangulateFlankTop)
        {
            if (tris == null || tris.Length == 0) return;
            List<int> kept = null;
            HashSet<int> droppedTopWest = null;
            HashSet<int> droppedTopEast = null;

            for (int i = 0; i + 2 < tris.Length; i += 3)
            {
                int i0 = tris[i], i1 = tris[i + 1], i2 = tris[i + 2];
                int o0 = i0 * 3, o1 = i1 * 3, o2 = i2 * 3;
                float y0 = verts[o0 + 1], y1 = verts[o1 + 1], y2 = verts[o2 + 1];
                bool isTop = Math.Abs(y0 - topY) < 0.008f && Math.Abs(y1 - topY) < 0.008f && Math.Abs(y2 - topY) < 0.008f;
                bool isBot = !isTop && Math.Abs(y0 - botY) < 0.008f && Math.Abs(y1 - botY) < 0.008f && Math.Abs(y2 - botY) < 0.008f;
                bool drop = false;
                if (isTop || isBot)
                {
                    float ax = verts[o1] - verts[o0], az = verts[o1 + 2] - verts[o0 + 2];
                    float bx = verts[o2] - verts[o0], bz = verts[o2 + 2] - verts[o0 + 2];
                    // LH Unity winding (i0, i1, i2): ny = az * bx - ax * bz (> 0 = facing UP, < 0 = facing DOWN)
                    float ny = az * bx - ax * bz;
                    if ((isTop && ny < -1e-6f) || (isBot && ny > 1e-6f))
                    {
                        drop = true;
                    }
                    else
                    {
                        // Also strip any front-facing overhang cap triangle spanning across the East/West flank
                        // concave curb cutout (centered at (+-4.8, 7.6), inner turf arc r=4.62m; valid bed is r>=4.62m).
                        float cx = (verts[o0] + verts[o1] + verts[o2]) * (1f / 3f);
                        float cz = (verts[o0 + 2] + verts[o1 + 2] + verts[o2 + 2]) * (1f / 3f);
                        if (cz >= 5.55f && cz <= 9.65f)
                        {
                            float dx = (cx < 0f ? -cx : cx) - 4.8f;
                            float dz = cz - 7.6f;
                            if (dx * dx + dz * dz < 4.58f * 4.58f)
                                drop = true;
                        }
                    }
                }

                if (drop)
                {
                    if (kept == null)
                    {
                        kept = new List<int>(tris.Length);
                        for (int k = 0; k < i; k++) kept.Add(tris[k]);
                    }
                    if (retriangulateFlankTop && isTop)
                    {
                        float cx = (verts[o0] + verts[o1] + verts[o2]) * (1f / 3f);
                        if (cx < 0f)
                        {
                            if (droppedTopWest == null) droppedTopWest = new HashSet<int>();
                            droppedTopWest.Add(i0); droppedTopWest.Add(i1); droppedTopWest.Add(i2);
                        }
                        else
                        {
                            if (droppedTopEast == null) droppedTopEast = new HashSet<int>();
                            droppedTopEast.Add(i0); droppedTopEast.Add(i1); droppedTopEast.Add(i2);
                        }
                    }
                }
                else if (kept != null)
                {
                    kept.Add(i0); kept.Add(i1); kept.Add(i2);
                }
            }

            if (kept != null)
            {
                if (droppedTopWest != null) AppendConcaveFlankTurfFan(verts, normals, droppedTopWest, kept);
                if (droppedTopEast != null) AppendConcaveFlankTurfFan(verts, normals, droppedTopEast, kept);
                tris = kept.ToArray();
            }
        }

        private static void AppendConcaveFlankTurfFan(float[] verts, float[] normals, HashSet<int> pool, List<int> outTris)
        {
            // Deduplicate vertex indices by (x, z) so shared-position split verts don't create degenerate slivers,
            // extract TopIn (max Z > 10.1) and BotIn (min Z < 5.1), and fan the concave arc cleanly inside the curb!
            int topIn = -1, botIn = -1;
            float maxZ = float.MinValue, minZ = float.MaxValue;
            var arc = new List<int>(16);

            foreach (int vi in pool)
            {
                float z = verts[vi * 3 + 2];
                if (z > maxZ) { maxZ = z; topIn = vi; }
                if (z < minZ) { minZ = z; botIn = vi; }
            }
            if (topIn < 0 || botIn < 0 || maxZ < 10.0f || minZ > 5.2f) return;

            foreach (int vi in pool)
            {
                if (vi == topIn || vi == botIn) continue;
                float x = verts[vi * 3], z = verts[vi * 3 + 2];
                bool dup = false;
                for (int k = 0; k < arc.Count; k++)
                {
                    int o = arc[k] * 3;
                    if (Math.Abs(verts[o] - x) < 0.005f && Math.Abs(verts[o + 2] - z) < 0.005f)
                    {
                        dup = true;
                        break;
                    }
                }
                if (!dup) arc.Add(vi);
            }
            if (arc.Count < 3) return;

            // Reset vertex normals on reused vertices (originally from dropped inverted faces with normal (0,-1,0))
            // to upward (0,+1,0) so both Bequest shading and OUT_Mesh inverted-hull extrusion stay clean and flat!
            if (normals != null)
            {
                int oTop = topIn * 3, oBot = botIn * 3;
                if (oTop + 2 < normals.Length) { normals[oTop] = 0f; normals[oTop + 1] = 1f; normals[oTop + 2] = 0f; }
                if (oBot + 2 < normals.Length) { normals[oBot] = 0f; normals[oBot + 1] = 1f; normals[oBot + 2] = 0f; }
                for (int k = 0; k < arc.Count; k++)
                {
                    int oa = arc[k] * 3;
                    if (oa + 2 < normals.Length) { normals[oa] = 0f; normals[oa + 1] = 1f; normals[oa + 2] = 0f; }
                }
            }

            arc.Sort((a, b) => verts[b * 3 + 2].CompareTo(verts[a * 3 + 2])); // North (high Z) -> South (low Z)
            int mid = arc.Count / 2;

            for (int k = 0; k < mid; k++)
                AddUpwardTri(verts, outTris, arc[k], topIn, arc[k + 1]);
            AddUpwardTri(verts, outTris, arc[mid], topIn, botIn);
            for (int k = mid; k < arc.Count - 1; k++)
                AddUpwardTri(verts, outTris, arc[k], botIn, arc[k + 1]);
        }

        private static void AddUpwardTri(float[] verts, List<int> outTris, int i0, int i1, int i2)
        {
            int o0 = i0 * 3, o1 = i1 * 3, o2 = i2 * 3;
            float ax = verts[o1] - verts[o0], az = verts[o1 + 2] - verts[o0 + 2];
            float bx = verts[o2] - verts[o0], bz = verts[o2 + 2] - verts[o0 + 2];
            float ny = az * bx - ax * bz;
            if (ny >= 0f)
            {
                outTris.Add(i0); outTris.Add(i1); outTris.Add(i2);
            }
            else
            {
                outTris.Add(i0); outTris.Add(i2); outTris.Add(i1);
            }
        }

        private static void ApplyConnectorRockRuntimeFixes(string resourceName, string objectKey, float[] verts, float[] normals, int[][] subTris, List<string> groups)
        {
            if (verts == null || subTris == null || groups == null) return;

            if (string.Equals(resourceName, ObjConnOverlookCavern, StringComparison.Ordinal) &&
                string.Equals(objectKey, "OverlookVanillaCavern", StringComparison.OrdinalIgnoreCase))
            {
                for (int s = 0; s < subTris.Length; s++)
                {
                    var tris = subTris[s];
                    if (tris == null || tris.Length == 0) continue;

                    List<int> kept = null;
                    for (int i = 0; i + 2 < tris.Length; i += 3)
                    {
                        int o0 = tris[i] * 3, o1 = tris[i + 1] * 3, o2 = tris[i + 2] * 3;
                        float cx = (verts[o0] + verts[o1] + verts[o2]) * (1f / 3f);
                        float cz = (verts[o0 + 2] + verts[o1 + 2] + verts[o2 + 2]) * (1f / 3f);
                        float maxY = Math.Max(verts[o0 + 1], Math.Max(verts[o1 + 1], verts[o2 + 1]));

                        if (cx < 46.8f && cz > 2.2f && maxY > -2.5f)
                        {
                            if (kept == null)
                            {
                                kept = new List<int>(tris.Length);
                                for (int k = 0; k < i; k++) kept.Add(tris[k]);
                            }
                            continue;
                        }

                        if (kept != null)
                        {
                            kept.Add(tris[i]);
                            kept.Add(tris[i + 1]);
                            kept.Add(tris[i + 2]);
                        }
                    }

                    if (kept != null)
                        subTris[s] = kept.ToArray();
                }
                return;
            }

            if (string.Equals(resourceName, ObjConnCove, StringComparison.Ordinal) &&
                string.Equals(objectKey, "Main", StringComparison.OrdinalIgnoreCase))
            {
                for (int s = 0; s < subTris.Length; s++)
                {
                    string mat = s < groups.Count ? groups[s] : "";
                    if (!string.Equals(mat, "Mat_CliffRock", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var tris = subTris[s];
                    if (tris == null || tris.Length == 0) continue;

                    bool subModified = false;
                    for (int i = 0; i + 2 < tris.Length; i += 3)
                    {
                        int i0 = tris[i], i1 = tris[i + 1], i2 = tris[i + 2];
                        int o0 = i0 * 3, o1 = i1 * 3, o2 = i2 * 3;
                        float minY = Math.Min(verts[o0 + 1], Math.Min(verts[o1 + 1], verts[o2 + 1]));
                        float maxY = Math.Max(verts[o0 + 1], Math.Max(verts[o1 + 1], verts[o2 + 1]));

                        // 1. Clamp deep cliff-skirt crag vertices (minY < -0.50, maxY > -0.05) poking up through the cobblestone
                        //    tunnel floor past the SE iron gate — catches BOTH deep side triangles (minY=-3.50) AND the two upper
                        //    crown triangles (f 972 976 971 at minY=-0.807, f 971 976 975 at minY=-0.929) on skirt_crag 321 whose
                        //    unshared peaks at (26.42, +0.80, +5.09) and (28.06, +0.80, +7.00) previously tore into a floating shard!
                        if (minY < -0.50f && maxY > -0.05f)
                        {
                            for (int k = 0; k < 3; k++)
                            {
                                int o = tris[i + k] * 3;
                                float px = verts[o], py = verts[o + 1], pz = verts[o + 2];
                                if (px >= 25.0f && px <= 28.6f && pz >= -8.5f && pz <= 7.20f && py > -0.12f)
                                {
                                    verts[o + 1] = -0.15f;
                                    subModified = true;
                                }
                            }
                        }

                        // 2. Lift Leg 2 South end-cap outer crown (Z ~ 1.20, Y in [2.95..3.21]) up to Y=3.36m
                        //    so it overlaps cleanly behind Leg 1's vault ceiling with zero crown slit, and
                        //    recess the exposed vertical Z=1.20 cap arch (Y > 2.55) +3cm north to Z=1.23m so
                        //    it sits cleanly behind the smoothly tapered Tunnel_VaultInterior ceiling.
                        bool isZ120CapTri = Math.Abs(verts[o0 + 2] - 1.20f) < 0.015f
                            && Math.Abs(verts[o1 + 2] - 1.20f) < 0.015f
                            && Math.Abs(verts[o2 + 2] - 1.20f) < 0.015f;
                        for (int k = 0; k < 3; k++)
                        {
                            int o = tris[i + k] * 3;
                            float px = verts[o], py = verts[o + 1], pz = verts[o + 2];
                            if (Math.Abs(pz - 1.20f) < 0.015f && px >= 25.4f && px <= 28.8f && py >= 2.95f && py <= 3.21f)
                            {
                                verts[o + 1] = 3.36f;
                                subModified = true;
                            }
                            if (isZ120CapTri && maxY > 2.55f && px >= 25.0f && px <= 28.8f)
                            {
                                verts[o + 2] = 1.23f;
                                subModified = true;
                            }
                        }

                        // 3. Lift ridge_top_boulder 304 triangles spanning across the Leg 2 North ceiling
                        //    (minZ < 5.45, maxZ > 5.46) whose vertices dip below Y=2.94m and poke through
                        //    the Y=2.84m tunnel vault right in front of the North end wall (Z=5.325).
                        float minZ = Math.Min(verts[o0 + 2], Math.Min(verts[o1 + 2], verts[o2 + 2]));
                        float maxZ = Math.Max(verts[o0 + 2], Math.Max(verts[o1 + 2], verts[o2 + 2]));
                        if (minZ < 5.45f && maxZ > 5.46f && minY < 2.94f && maxY > 2.20f)
                        {
                            for (int k = 0; k < 3; k++)
                            {
                                int o = tris[i + k] * 3;
                                float px = verts[o], py = verts[o + 1];
                                if (px >= 25.0f && px <= 28.8f && py >= 2.20f && py < 2.94f)
                                {
                                    verts[o + 1] = 2.94f;
                                    subModified = true;
                                }
                            }
                        }
                    }

                    if (subModified)
                        RecomputeSubmeshFlatNormals(verts, normals, tris);
                }
                return;
            }

            // 4. Smoothly taper Leg 1's Tunnel_VaultInterior ceiling at Z=0.20 (50%) and Z=1.22 (100%)
            //    down from Y=3.23m to meet Leg 2's Y=2.84m crown flush, eliminating the jarring flat
            //    step-down arch crescent at Z=1.20 (auto-skips once Blender re-exports en_connector_cove.obj).
            if (string.Equals(resourceName, ObjConnCove, StringComparison.Ordinal) &&
                string.Equals(objectKey, "Tunnel_VaultInterior", StringComparison.OrdinalIgnoreCase))
            {
                bool needsTaper = false;
                for (int vi = 0; vi + 2 < verts.Length; vi += 3)
                {
                    if (Math.Abs(verts[vi + 2] - 1.22f) < 0.015f && verts[vi + 1] > 3.00f)
                    {
                        needsTaper = true;
                        break;
                    }
                }
                if (needsTaper)
                {
                    const float springBase = 1.72f;
                    const float fullScale = (2.84f - springBase) / (3.23f - springBase);
                    const float halfScale = 0.5f * (1.0f + fullScale);
                    for (int vi = 0; vi + 2 < verts.Length; vi += 3)
                    {
                        float py = verts[vi + 1];
                        float pz = verts[vi + 2];
                        if (py <= springBase) continue;
                        if (Math.Abs(pz - 1.22f) < 0.015f)
                            verts[vi + 1] = springBase + (py - springBase) * fullScale;
                        else if (Math.Abs(pz - 0.20f) < 0.015f)
                            verts[vi + 1] = springBase + (py - springBase) * halfScale;
                    }
                }
            }
        }

        /// <summary>
        /// 100% pure .NET BCL runtime clamp for pre-reexport `belvedere_room46.obj`:
        ///   - Clamps A9/E9 Gatehouse masonry, eave cornice, and slate roof (`|x| >= 16.70`) so `z >= 0.00`
        ///     (`World Z >= 100.00`), preventing the 2.65m south overhang from clipping into Rank 9 tiles A9/E9
        ///     (e.g. Clock Tower spiral staircase and A9/E9 Tunnel interiors).
        ///   - Recenters the Gatehouse pitched slate roof ridge & ridge trim bar (`z: +0.40 -> +1.725`) so the
        ///     clamped gable roof over `Z=[0.00..+3.45]` stays 100% symmetrical, and recomputes flat normals.
        ///   - Thins Rank 9 lower rear wall back face (`z: -0.65 -> -0.08`, `World Z = 99.92`) so it never
        ///     pokes through thin Rank 9 room interior walls.
        /// Auto-skips cleanly once Blender re-exports `belvedere_room46.obj`.
        /// </summary>
        private static void ApplyRank9AndGatehouseRuntimeFixes(string resourceName, string objectKey, float[] verts, float[] normals, int[][] subTris, List<string> groups)
        {
            if (!string.Equals(resourceName, ObjRoom46, StringComparison.Ordinal)) return;
            if (verts == null || subTris == null || groups == null) return;

            // Room46Wing pre-reexport OBJ runtime fixes (100% pure .NET BCL, auto-skip once Blender re-exports):
            //   1. Close 4cm floating vertical air slits between stacked Room 46 corner quoin blocks.
            //   2. Anchor floating vertical wrought-iron Gothic window muntins cleanly into the bottom stone sill
            //      (Y=1.539/1.541 -> 1.490) and extend their tops up into the diagonal stone Y-tracery (Y=3.85/3.95).
            if (string.Equals(objectKey, "Room46Wing", StringComparison.OrdinalIgnoreCase))
            {
                for (int s = 0; s < subTris.Length; s++)
                {
                    string mat = s < groups.Count ? groups[s] : "";
                    var tris = subTris[s];
                    if (tris == null || tris.Length == 0) continue;

                    if (string.Equals(mat, "Mat_QuoinSlate", StringComparison.OrdinalIgnoreCase))
                    {
                        var touched = new HashSet<int>();
                        bool hasAirGap = false;
                        for (int i = 0; i < tris.Length; i++)
                        {
                            float py = verts[tris[i] * 3 + 1];
                            if (py > 1.07f && py < 1.095f) { hasAirGap = false; break; }
                            if (py >= 1.055f && py <= 1.065f) hasAirGap = true;
                        }
                        if (!hasAirGap) continue;

                        for (int i = 0; i < tris.Length; i++)
                        {
                            int vi = tris[i];
                            if (!touched.Add(vi)) continue;
                            int o = vi * 3;
                            float py = verts[o + 1];
                            if (py < 0.65f || py > 4.90f) continue;
                            float rem = (py - 0.60f) % 0.50f;
                            if (rem < 0f) rem += 0.50f;
                            if (rem >= 0.42f && rem <= 0.47f)
                                verts[o + 1] = py + 0.019f;
                            else if (rem <= 0.035f)
                                verts[o + 1] = py - 0.019f;
                        }
                    }
                    else if (string.Equals(mat, "Mat_WroughtIron", StringComparison.OrdinalIgnoreCase))
                    {
                        bool hasFloatingMuntins = false;
                        for (int i = 0; i < tris.Length; i++)
                        {
                            float py = verts[tris[i] * 3 + 1];
                            if (py >= 1.53f && py <= 1.55f)
                            {
                                hasFloatingMuntins = true;
                                break;
                            }
                        }
                        if (!hasFloatingMuntins) continue;

                        var touched = new HashSet<int>();
                        for (int i = 0; i < tris.Length; i++)
                        {
                            int vi = tris[i];
                            if (!touched.Add(vi)) continue;
                            int o = vi * 3;
                            float px = verts[o];
                            float py = verts[o + 1];
                            float pz = verts[o + 2];

                            if (py >= 1.53f && py <= 1.55f)
                            {
                                // Seat bottom of all 12 vertical window muntins cleanly into the Y=1.50 stone sill
                                verts[o + 1] = 1.49f;
                            }
                            else if (py >= 3.47f && py <= 3.49f && pz >= 9.60f)
                            {
                                // Extend North Gothic window vertical muntins up into the diagonal stone Y-tracery (Y=3.85)
                                verts[o + 1] = 3.85f;
                            }
                            else if (py >= 3.57f && py <= 3.59f && Math.Abs(px) >= 4.95f)
                            {
                                // Extend East/West Gothic window vertical muntins up into the diagonal stone Y-tracery (Y=3.95)
                                verts[o + 1] = 3.95f;
                            }
                        }
                    }
                }
                return;
            }

            if (!string.Equals(objectKey, "Main", StringComparison.OrdinalIgnoreCase)) return;

            int vCount = verts.Length / 3;
            bool needsGatehouseClamp = false;
            bool needsWallThin = false;
            bool needsPassageSeamTrim = false;
            for (int i = 0; i < vCount; i++)
            {
                int o = i * 3;
                float ax = Math.Abs(verts[o]);
                float py = verts[o + 1];
                float pz = verts[o + 2];
                // Only trigger legacy Gatehouse south-overhang clamp when masonry actually extends well south of Z=0
                // (legacy pre-reexport OBJ extended to Z=-2.65; re-exported Rank 9 rear wall back face sits cleanly at Z=-0.08,
                // so clamping at pz < -0.01f crushed X=+-17.13..17.15 back faces onto Z=0 and poked the Outline hull through the corner!).
                if (ax >= 16.60f && pz < -0.25f)
                    needsGatehouseClamp = true;
                else if (ax <= 16.40f && py <= 4.52f && pz < -0.09f && pz > -1.0f)
                    needsWallThin = true;
                else if (ax <= 1.16f && py <= 2.48f && pz > 9.585f && pz <= 9.70f)
                    needsPassageSeamTrim = true;
            }
            if (!needsGatehouseClamp && !needsWallThin && !needsPassageSeamTrim) return;

            for (int s = 0; s < subTris.Length; s++)
            {
                string mat = s < groups.Count ? groups[s] : "";
                bool isArchMat = string.Equals(mat, "Mat_Limestone", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(mat, "Mat_LimestoneTrim", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(mat, "Mat_SlateRoof", StringComparison.OrdinalIgnoreCase);
                if (!isArchMat) continue;

                var tris = subTris[s];
                if (tris == null || tris.Length == 0) continue;

                bool subModified = false;
                var touched = new HashSet<int>();
                for (int i = 0; i < tris.Length; i++)
                {
                    int vi = tris[i];
                    if (!touched.Add(vi)) continue;
                    int o = vi * 3;
                    float ax = Math.Abs(verts[o]);
                    float py = verts[o + 1];
                    float pz = verts[o + 2];

                    if (needsGatehouseClamp && ax >= 16.60f)
                    {
                        if (pz < 0.0f)
                        {
                            verts[o + 2] = 0.0f;
                            subModified = true;
                        }
                        else if (py > 5.50f && pz < 1.20f)
                        {
                            verts[o + 2] = pz + 1.325f;
                            subModified = true;
                        }
                    }
                    else if (needsWallThin && ax <= 16.40f && py <= 4.52f && pz < -0.08f && pz > -1.0f)
                    {
                        verts[o + 2] = -0.08f;
                        subModified = true;
                    }
                    else if (needsPassageSeamTrim && ax <= 1.16f && py <= 2.48f && pz > 9.58f && pz <= 9.70f)
                    {
                        // Pre-reexport Room46Passage_Stone/Trim extended to Z=9.64..9.68, overlapping Room46Wing_Trim
                        // pilasters (Z=9.59..9.87) on the exact same X=+-0.80 plane and causing vertical seam z-fighting.
                        verts[o + 2] = string.Equals(mat, "Mat_LimestoneTrim", StringComparison.OrdinalIgnoreCase) ? 9.57f : 9.58f;
                        subModified = true;
                    }
                }

                if (subModified)
                    RecomputeSubmeshFlatNormals(verts, normals, tris);
            }
        }

        private static void RecomputeSubmeshFlatNormals(float[] verts, float[] normals, int[] tris)
        {
            if (verts == null || normals == null || tris == null) return;
            for (int i = 0; i + 2 < tris.Length; i += 3)
            {
                int o0 = tris[i] * 3;
                int o1 = tris[i + 1] * 3;
                int o2 = tris[i + 2] * 3;
                float e1x = verts[o1] - verts[o0], e1y = verts[o1 + 1] - verts[o0 + 1], e1z = verts[o1 + 2] - verts[o0 + 2];
                float e2x = verts[o2] - verts[o0], e2y = verts[o2 + 1] - verts[o0 + 1], e2z = verts[o2 + 2] - verts[o0 + 2];
                // Left-handed Unity winding: cross(e1, e2) points outward
                float nx = e1y * e2z - e1z * e2y;
                float ny = e1z * e2x - e1x * e2z;
                float nz = e1x * e2y - e1y * e2x;
                float lenSq = nx * nx + ny * ny + nz * nz;
                if (lenSq > 1e-10f)
                {
                    float inv = 1f / (float)Math.Sqrt(lenSq);
                    nx *= inv; ny *= inv; nz *= inv;
                    normals[o0] = nx; normals[o0 + 1] = ny; normals[o0 + 2] = nz;
                    normals[o1] = nx; normals[o1 + 1] = ny; normals[o1 + 2] = nz;
                    normals[o2] = nx; normals[o2 + 1] = ny; normals[o2 + 2] = nz;
                }
            }
        }

        private static ChunkBuilder GetOrAddBuilder(Dictionary<string, ChunkBuilder> map, string key)
        {
            if (!map.TryGetValue(key, out var cb))
            {
                cb = new ChunkBuilder { Key = key };
                map[key] = cb;
            }
            return cb;
        }

        private static List<int> GetOrAddSubTris(ChunkBuilder cb, string matName)
        {
            int idx = cb.Groups.IndexOf(matName);
            if (idx < 0)
            {
                cb.Groups.Add(matName);
                var list = new List<int>(2048);
                cb.SubTris.Add(list);
                return list;
            }
            return cb.SubTris[idx];
        }

        private static bool ShouldSkipOutline(string matName)
        {
            return MaterialSpecs.TryGetValue(matName, out var sp) && sp.SkipOutline;
        }

        private static UploadedChunk UploadChunk(string bundleName, RawObjectChunk raw)
        {
            if (raw == null || raw.MainVerts == null || raw.MainVerts.Length == 0) return null;
            var uploaded = MeshAssetService.UploadToUnity(bundleName + "_" + raw.ObjectKey, new RawMeshPayload
            {
                Name = bundleName + "_" + raw.ObjectKey,
                Verts = raw.MainVerts,
                Normals = raw.MainNormals,
                Uv1 = raw.MainUv1,
                Uv2 = raw.MainUv2,
                SubTris = raw.MainSubTris,
                Groups = raw.Groups,
                HullVerts = raw.HullVerts,
                HullTris = raw.HullTris
            });
            if (uploaded == null) return null;
            return new UploadedChunk { ObjectKey = raw.ObjectKey, MainMesh = uploaded.MainMesh, HullMesh = uploaded.HullMesh, Groups = raw.Groups };
        }

        // --------------------------------------------------------------------
        // Native Bequest Materials + Embedded Hand-Painted Textures
        // --------------------------------------------------------------------
        private static GameObject SpawnBundleChildren(string groupName, List<UploadedChunk> chunks, Transform parent, Material master, Material outline)
        {
            var groupGo = new GameObject(groupName);
            groupGo.transform.SetParent(parent, false);

            int lightLayer = LayerMask.NameToLayer("Light Layer 1");
            int noLightLayer = LayerMask.NameToLayer("NO LIGHT");

            for (int c = 0; c < chunks.Count; c++)
            {
                var ch = chunks[c];
                var chunkGo = new GameObject(ch.ObjectKey);
                chunkGo.transform.SetParent(groupGo.transform, false);

                var meshGo = new GameObject("Mesh");
                if (lightLayer >= 0) meshGo.layer = lightLayer;
                meshGo.transform.SetParent(chunkGo.transform, false);
                meshGo.AddComponent<MeshFilter>().sharedMesh = ch.MainMesh;

                var mats = new Material[ch.Groups.Count];
                for (int i = 0; i < ch.Groups.Count; i++)
                    mats[i] = GetOrCreateMaterial(ch.Groups[i], master);
                meshGo.AddComponent<MeshRenderer>().sharedMaterials = mats;

                if (ch.HullMesh != null && outline != null)
                {
                    var hullGo = new GameObject("OUT_Mesh");
                    if (noLightLayer >= 0) hullGo.layer = noLightLayer;
                    hullGo.transform.SetParent(chunkGo.transform, false);
                    hullGo.AddComponent<MeshFilter>().sharedMesh = ch.HullMesh;
                    hullGo.AddComponent<MeshRenderer>().sharedMaterial = outline;
                }
            }

            return groupGo;
        }

        private static Material GetOrCreateMaterial(string key, Material master)
        {
            if (_matCache.TryGetValue(key, out var existing) && existing != null)
                return existing;

            MaterialSpecs.TryGetValue(key, out var sp);
            Color tint = sp != null ? sp.Tint : new Color(0.62f, 0.65f, 0.70f, 1f);
            Material m;

            if (sp != null && sp.Emissive)
            {
                var sh = Shader.Find("Unlit/Color") ?? Shader.Find("Sprites/Default") ?? Shader.Find("Standard");
                m = new Material(sh) { name = "CotR_Belvedere_" + key, color = tint, hideFlags = HideFlags.DontUnloadUnusedAsset };
            }
            else if (sp != null && (sp.TranslucentGlass || sp.Water))
            {
                var sh = Shader.Find("Standard") ?? Shader.Find("Sprites/Default");
                m = new Material(sh) { name = "CotR_Belvedere_" + key, color = tint, hideFlags = HideFlags.DontUnloadUnusedAsset };
                if (sp.TranslucentGlass)
                {
                    // Exterior Room 46 gothic windows sit flush over solid masonry walls: keep 100% opaque
                    // with warm candlelit-amber antique glass mottling so zero brick mortar ever bleeds through!
                    m.SetFloat("_Mode", 0f);
                    m.SetInt("_SrcBlend", (int)BlendMode.One);
                    m.SetInt("_DstBlend", (int)BlendMode.Zero);
                    m.SetInt("_ZWrite", 1);
                    m.DisableKeyword("_ALPHABLEND_ON");
                    m.renderQueue = 2000;
                    m.mainTexture = MakeWarmLeadedGlassTexture();
                    if (m.HasProperty("_EmissionColor"))
                    {
                        m.EnableKeyword("_EMISSION");
                        m.SetColor("_EmissionColor", new Color(0.24f, 0.16f, 0.065f, 1f));
                    }
                }
                else if (sp.Water)
                {
                    // Semi-translucent dark reflecting pond water (Fade mode, renderQueue 3010) so the stone
                    // basin floor & submerged unreadable scratch hint gleam dimly beneath the glossy surface!
                    m.SetFloat("_Mode", 2f);
                    m.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                    m.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                    m.SetInt("_ZWrite", 0);
                    m.DisableKeyword("_ALPHATEST_ON");
                    m.EnableKeyword("_ALPHABLEND_ON");
                    m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                    m.renderQueue = 3010;
                }
                if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", sp.Water ? 0.88f : 0.66f);
                if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", sp.Water ? 0.12f : 0.05f);
            }
            else if (master != null)
            {
                m = new Material(master) { name = "CotR_Belvedere_" + key, hideFlags = HideFlags.DontUnloadUnusedAsset };
                Texture2D tex = (sp != null && !string.IsNullOrEmpty(sp.TexName))
                    ? GetOrLoadTexture(sp.TexName)
                    : MakeSolidTexture(tint);
                if (tex != null && m.HasProperty("_ColorTex"))
                    m.SetTexture("_ColorTex", tex);
                if (m.HasProperty("_Color")) m.SetColor("_Color", tint);
                if (m.HasProperty("_RampOffset")) m.SetFloat("_RampOffset", 0f);
                // Vanilla Sealed Entrance (Cliff Joint) Stone_Master uses low _RampContrast (2.0) so warm lantern
                // light falls gently across faceted rock & timber without harsh spotlight cel-ring banding!
                float rampContrast = (string.Equals(key, "Mat_TunnelRock", StringComparison.OrdinalIgnoreCase) ||
                                      string.Equals(key, "Mat_TunnelOutcrop", StringComparison.OrdinalIgnoreCase)) ? 2.0f
                    : string.Equals(key, "Mat_TunnelTimber", StringComparison.OrdinalIgnoreCase) ? 3.2f
                    : 8.5f;
                if (m.HasProperty("_RampContrast")) m.SetFloat("_RampContrast", rampContrast);
                if (m.HasProperty("_OpacityHashes")) m.SetFloat("_OpacityHashes", 0f);
                float dirtVal = string.Equals(key, "Mat_DigEarth", StringComparison.OrdinalIgnoreCase) ? 0.24f
                    : (string.Equals(key, "Mat_TunnelRock", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(key, "Mat_TunnelOutcrop", StringComparison.OrdinalIgnoreCase)) ? 0.22f
                    : string.Equals(key, "Mat_FlowerEngravings", StringComparison.OrdinalIgnoreCase) ? 0.12f
                    : 0.16f;
                if (m.HasProperty("_OpacityDirt")) m.SetFloat("_OpacityDirt", dirtVal);
                float specVal = string.Equals(key, "Mat_Brass", StringComparison.OrdinalIgnoreCase) ? 0.04f
                    : string.Equals(key, "Mat_WaxRed", StringComparison.OrdinalIgnoreCase) ? 0.10f
                    : (string.Equals(key, "Mat_WroughtIron", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(key, "Mat_Verdigris", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(key, "Mat_VerdigrisRib", StringComparison.OrdinalIgnoreCase)) ? 0.015f
                    : (string.Equals(key, "Mat_Marble", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(key, "Mat_OakDoor", StringComparison.OrdinalIgnoreCase)) ? 0.005f
                    : 0.0f;
                if (m.HasProperty("_SpecularOpacity")) m.SetFloat("_SpecularOpacity", specVal);
            }
            else
            {
                var sh = Shader.Find("Standard") ?? Shader.Find("Unlit/Color");
                m = new Material(sh) { name = "CotR_Belvedere_" + key, color = tint, hideFlags = HideFlags.DontUnloadUnusedAsset };
                if (sp != null && !string.IsNullOrEmpty(sp.TexName))
                {
                    var tex = GetOrLoadTexture(sp.TexName);
                    if (tex != null) m.mainTexture = tex;
                }
            }

            _matCache[key] = m;
            return m;
        }

        private static Texture2D GetOrLoadTexture(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return null;
            if (_texCache.TryGetValue(fileName, out var cached) && cached != null)
                return cached;

            // High-res 1024x1024 analytical SDF Gazebo floor medallion: eliminates 512px stair-stepped
            // pixel aliasing and frames the outer octagonal slate inlay cleanly inside the slab apothem
            // (cos(22.5 deg) = 0.92388) so zero rings clip the 8 flat stone edges.
            if (string.Equals(fileName, "gazebo_medallion.png", StringComparison.OrdinalIgnoreCase))
            {
                var medallionTex = BuildGazeboMedallionSdfTexture();
                _texCache[fileName] = medallionTex;
                return medallionTex;
            }

            byte[] bytes = ReadEmbeddedResourceBytes(ResPrefixTex + fileName);
            if (bytes == null || bytes.Length == 0)
            {
                ExpansionCore.Log.Warning($"[Belvedere] Missing embedded texture '{fileName}'.");
                return null;
            }

            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true)
            {
                name = "CotR_Belvedere_Tex_" + fileName,
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 8,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            ImageConversion.LoadImage(tex, bytes, false);
            _texCache[fileName] = tex;
            return tex;
        }

        private static Texture2D BuildGazeboMedallionSdfTexture()
        {
            const int size = 1024;
            const float invSizeM1 = 1f / (size - 1);
            const float aa = 2.2f / size;
            const float sqrt2Inv = 0.70710678f;
            const float piOver8 = 0.39269908f; // 22.5 deg
            const float piOver4 = 0.78539816f; // 45.0 deg
            const float invPiOver4 = 1f / piOver4;
            const float starOutR = 0.060f;
            const float starInR = 0.024f;
            const float starBx = starInR * 0.92387953f; // cos(22.5 deg)
            const float starBy = starInR * 0.38268343f; // sin(22.5 deg)
            const float starEdgeDx = starBx - starOutR;
            const float starEdgeDy = starBy;
            const float starEdgeLenSq = starEdgeDx * starEdgeDx + starEdgeDy * starEdgeDy;

            const float bgR = 0.7294f, bgG = 0.7137f, bgB = 0.6745f;
            const float veinR = 0.6667f, veinG = 0.6510f, veinB = 0.6157f;
            const float inkR = 0.1569f, inkG = 0.1725f, inkB = 0.2118f;
            const float brassR = 0.7216f, brassG = 0.5804f, brassB = 0.2745f;
            const float darkBrassR = 0.5020f, darkBrassG = 0.3843f, darkBrassB = 0.1725f;
            const float slateR = 0.5255f, slateG = 0.5647f, slateB = 0.6118f;

            var px = new Color[size * size];

            for (int y = 0; y < size; y++)
            {
                float ny = y * invSizeM1 * 2f - 1f;
                float ay = MathF.Abs(ny);
                int rowOff = y * size;

                for (int x = 0; x < size; x++)
                {
                    float nx = x * invSizeM1 * 2f - 1f;
                    float ax = MathF.Abs(nx);
                    float r = MathF.Sqrt(nx * nx + ny * ny);

                    // 1. Pale marble base with subtle natural stone veining + fine deterministic grain
                    float cr = bgR, cg = bgG, cb = bgB;
                    float veinWave = MathF.Sin(nx * 9.5f + ny * 6.2f + MathF.Sin(nx * 4.1f - ny * 5.3f) * 1.4f);
                    if (veinWave > 0.80f)
                    {
                        float vt = MedallionSmoothStep(0.80f, 0.98f, veinWave) * 0.38f;
                        cr += (veinR - cr) * vt;
                        cg += (veinG - cg) * vt;
                        cb += (veinB - cb) * vt;
                    }
                    uint h = (uint)(x * 374761393 + y * 668265263);
                    h = (h ^ (h >> 13)) * 1274126177u;
                    float grain = (((h ^ (h >> 16)) & 255u) / 255f - 0.5f) * 0.016f;
                    cr += grain;
                    cg += grain;
                    cb += grain;

                    // 2. Outer octagonal slate-and-ink border parallel to all 8 slab edges (apothem 0.870 < 0.9239)
                    float octApothem = MathF.Max(MathF.Max(ax, ay), (ax + ay) * sqrt2Inv);
                    float dOctBand = MathF.Abs(octApothem - 0.870f);
                    if (dOctBand < 0.025f)
                    {
                        float octInk = 1f - MedallionSmoothStep(0.0213f - aa, 0.0213f + aa, dOctBand);
                        if (octInk > 0f)
                        {
                            cr += (inkR - cr) * octInk;
                            cg += (inkG - cg) * octInk;
                            cb += (inkB - cb) * octInk;
                        }
                        float octFill = 1f - MedallionSmoothStep(0.0145f - aa, 0.0145f + aa, dOctBand);
                        if (octFill > 0f)
                        {
                            cr += (slateR - cr) * octFill;
                            cg += (slateG - cg) * octFill;
                            cb += (slateB - cb) * octFill;
                        }
                    }

                    // 3. Connected brass compass web: 3 concentric circular rings + 8 radial spokes (seamless SDF union)
                    if (r >= 0.445f && r <= 0.830f)
                    {
                        float dRingOuter = MathF.Abs(r - 0.798f) - 0.0140f;
                        float dRingMid = MathF.Abs(r - 0.610f) - 0.0125f;
                        float dRingInner = MathF.Abs(r - 0.470f) - 0.0105f;
                        float dWeb = MathF.Min(dRingOuter, MathF.Min(dRingMid, dRingInner));

                        if (r >= 0.455f && r <= 0.815f)
                        {
                            float ang = MathF.Atan2(ny, nx) - piOver8;
                            float nearest = MathF.Round(ang * invPiOver4) * piOver4;
                            float dAng = MathF.Abs(ang - nearest);
                            float dPerp = r * MathF.Sin(dAng);
                            float dAxial = MathF.Max(0.470f - r, r - 0.798f);
                            float dSpokeDist = dAxial > 0f ? MathF.Sqrt(dPerp * dPerp + dAxial * dAxial) : dPerp;
                            float dSpoke = dSpokeDist - 0.0095f;
                            if (dSpoke < dWeb) dWeb = dSpoke;
                        }

                        if (dWeb < 0.010f)
                        {
                            float webInk = 1f - MedallionSmoothStep(0.0060f - aa, 0.0060f + aa, dWeb);
                            if (webInk > 0f)
                            {
                                cr += (inkR - cr) * webInk;
                                cg += (inkG - cg) * webInk;
                                cb += (inkB - cb) * webInk;
                            }
                            float webBrass = 1f - MedallionSmoothStep(-aa, aa, dWeb);
                            if (webBrass > 0f)
                            {
                                cr += (brassR - cr) * webBrass;
                                cg += (brassG - cg) * webBrass;
                                cb += (brassB - cb) * webBrass;
                            }
                        }
                    }

                    // 4. Four cardinal 8-point brass stars (0, 90, 180, 270 deg at r = 0.704)
                    if (r >= 0.615f && r <= 0.795f)
                    {
                        float sx = ax >= ay ? (nx >= 0f ? 0.704f : -0.704f) : 0f;
                        float sy = ax >= ay ? 0f : (ny >= 0f ? 0.704f : -0.704f);
                        float lxs = nx - sx;
                        float lys = ny - sy;
                        float dStarSq = lxs * lxs + lys * lys;
                        if (dStarSq < 0.0072f)
                        {
                            float sr = MathF.Sqrt(dStarSq);
                            float phi = MathF.Atan2(lys, lxs);
                            phi -= MathF.Round(phi * invPiOver4) * piOver4;
                            phi = MathF.Abs(phi);
                            float pxw = sr * MathF.Cos(phi);
                            float pyw = sr * MathF.Sin(phi);
                            float tSeg = ((pxw - starOutR) * starEdgeDx + pyw * starEdgeDy) / starEdgeLenSq;
                            if (tSeg < 0f) tSeg = 0f;
                            else if (tSeg > 1f) tSeg = 1f;
                            float cxSeg = starOutR + starEdgeDx * tSeg;
                            float cySeg = starEdgeDy * tSeg;
                            float distEdge = MathF.Sqrt((pxw - cxSeg) * (pxw - cxSeg) + (pyw - cySeg) * (pyw - cySeg));
                            float cross = starEdgeDx * pyw - starEdgeDy * (pxw - starOutR);
                            float sdStar = cross >= 0f ? -distEdge : distEdge;

                            float starInk = 1f - MedallionSmoothStep(0.0060f - aa, 0.0060f + aa, sdStar);
                            if (starInk > 0f)
                            {
                                cr += (inkR - cr) * starInk;
                                cg += (inkG - cg) * starInk;
                                cb += (inkB - cb) * starInk;
                            }
                            float starFill = 1f - MedallionSmoothStep(-aa, aa, sdStar);
                            if (starFill > 0f)
                            {
                                cr += (brassR - cr) * starFill;
                                cg += (brassG - cg) * starFill;
                                cb += (brassB - cb) * starFill;
                            }
                        }

                        // 5. Four ordinal geometric crescent moons (45, 135, 225, 315 deg at r = 0.704)
                        float mx = (nx >= 0f ? 0.497803f : -0.497803f);
                        float my = (ny >= 0f ? 0.497803f : -0.497803f);
                        float lxm = nx - mx;
                        float lym = ny - my;
                        float dMoonSq = lxm * lxm + lym * lym;
                        if (dMoonSq < 0.0052f)
                        {
                            float dOuter = MathF.Sqrt(dMoonSq) - 0.052f;
                            float ixm = lxm - 0.022f;
                            float iym = lym - 0.005f;
                            float dInner = MathF.Sqrt(ixm * ixm + iym * iym) - 0.043f;
                            float sdMoon = MathF.Max(dOuter, -dInner);

                            float moonInk = 1f - MedallionSmoothStep(0.0060f - aa, 0.0060f + aa, sdMoon);
                            if (moonInk > 0f)
                            {
                                cr += (inkR - cr) * moonInk;
                                cg += (inkG - cg) * moonInk;
                                cb += (inkB - cb) * moonInk;
                            }
                            float moonFill = 1f - MedallionSmoothStep(-aa, aa, sdMoon);
                            if (moonFill > 0f)
                            {
                                cr += (brassR - cr) * moonFill;
                                cg += (brassG - cg) * moonFill;
                                cb += (brassB - cb) * moonFill;
                            }
                        }
                    }

                    // 6. Inner dark-brass accent ring beneath the pedestal foot
                    float dPed = MathF.Abs(r - 0.345f) - 0.0085f;
                    if (dPed < aa)
                    {
                        float pedFill = 1f - MedallionSmoothStep(-aa, aa, dPed);
                        cr += (darkBrassR - cr) * pedFill;
                        cg += (darkBrassG - cg) * pedFill;
                        cb += (darkBrassB - cb) * pedFill;
                    }

                    px[rowOff + x] = new Color(cr, cg, cb, 1f);
                }
            }

            var tex = new Texture2D(size, size, TextureFormat.RGBA32, true)
            {
                name = "CotR_Belvedere_Tex_gazebo_medallion_sdf",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 8,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            tex.SetPixels(px);
            tex.Apply(true, true);
            return tex;
        }

        private static float MedallionSmoothStep(float edge0, float edge1, float x)
        {
            float t = (x - edge0) / (edge1 - edge0);
            if (t <= 0f) return 0f;
            if (t >= 1f) return 1f;
            return t * t * (3f - 2f * t);
        }

        private static Texture2D MakeWarmLeadedGlassTexture()
        {
            const string cacheKey = "__WarmLeadedGlass";
            if (_texCache.TryGetValue(cacheKey, out var cached) && cached != null)
                return cached;

            const int size = 64;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, true)
            {
                name = "CotR_Belvedere_Tex_WarmLeadedGlass",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            var px = new Color[size * size];
            const float twoPi = 6.2831853f;
            for (int y = 0; y < size; y++)
            {
                float v = y / (float)size;
                int row = y * size;
                for (int x = 0; x < size; x++)
                {
                    float u = x / (float)size;
                    // Seamless periodic antique-glass wave mottling (~+-5% warmth modulation, zero Bloom)
                    float w1 = MathF.Sin(twoPi * (u * 2f + v)) * MathF.Cos(twoPi * (v * 2f - u));
                    float w2 = MathF.Sin(twoPi * (u * 3f - v * 2f)) * 0.5f;
                    float mod = 0.94f + 0.06f * (w1 * 0.65f + w2 * 0.35f);
                    px[row + x] = new Color(mod, mod * 0.97f, mod * 0.92f, 1f);
                }
            }
            tex.SetPixels(px);
            tex.Apply(true, true);
            _texCache[cacheKey] = tex;
            return tex;
        }

        private static Texture2D MakeSolidTexture(Color c) => BequestMaterialLibrary.GetSolidTexture(c);

        private static Material FindNativeMaterial(string exactName)
        {
            if (exactName == "Bequest__MasterMaterial") return BequestMaterialLibrary.GetBequestMaster();
            if (exactName == "Outline") return BequestMaterialLibrary.GetOutlineMaterial();
            var all = Resources.FindObjectsOfTypeAll<Material>(); // perf-ok: fallback for non-master material names
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null && all[i].name == exactName)
                    return all[i];
            }
            return null;
        }

        private static GameObject FindDirectChild(GameObject parent, string name)
        {
            if (parent == null) return null;
            var t = parent.transform.Find(name);
            return t != null ? t.gameObject : null;
        }

        private static GameObject AddBoxCollider(string name, Transform parent, Vector3 localPos, Vector3 size)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            var box = go.AddComponent<BoxCollider>();
            box.size = size;
            box.isTrigger = false;
            return go;
        }

        private static GameObject AddVerticalCylinderCapsuleCollider(string name, Transform parent, float localX, float localZ, float bottomY, float topY, float radius)
        {
            float barrelHeight = Mathf.Max(0.01f, topY - bottomY);
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(localX, bottomY + barrelHeight * 0.5f, localZ);
            var cap = go.AddComponent<CapsuleCollider>();
            cap.direction = 1; // Y-axis
            cap.radius = radius;
            // Extend endcap hemispheres past [bottomY, topY] so the vertical wall across [bottomY, topY] is an exact cylinder
            cap.height = barrelHeight + 2.0f * radius;
            cap.isTrigger = false;
            return go;
        }

        private static void AddOctagonTierCollider(string namePrefix, Transform parent, float centerX, float yCenter, float centerZ, float circumradius, float height)
        {
            // Regular octagon with flat faces at N/S/E/W and 45-degree diagonals (matches add_octa_prism rot_y = pi/8):
            // Union of 4 boxes of size (2*apothem, height, 2*halfSide) rotated 0/45/90/135 deg is mathematically exact.
            const float cos225 = 0.92387953f;
            const float sin225 = 0.38268343f;
            float spanX = 2.0f * circumradius * cos225;
            float spanZ = 2.0f * circumradius * sin225;
            var pos = new Vector3(centerX, yCenter, centerZ);
            var size = new Vector3(spanX, height, spanZ);

            for (int i = 0; i < 4; i++)
            {
                var go = new GameObject($"{namePrefix}_{i}");
                go.transform.SetParent(parent, false);
                go.transform.localPosition = pos;
                go.transform.localRotation = Quaternion.Euler(0f, i * 45.0f, 0f);
                var box = go.AddComponent<BoxCollider>();
                box.size = size;
                box.isTrigger = false;
            }
        }

        private static GameObject AddInteractCollider(string tagName, Transform parent, Vector3 localPos, Vector3 size)
        {
            var go = new GameObject(tagName);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            var box = go.AddComponent<BoxCollider>();
            box.size = size;
            box.isTrigger = false;
            return go;
        }

        // --------------------------------------------------------------------
        // Runtime Vanilla Botanical & Prop Pack Loader (Zero Extracted Meshes!)
        // --------------------------------------------------------------------
        private static void EnsureVanillaPropsParseStarted()
        {
            if (_vanillaPropsMainUploaded != null || _vanillaPropsManifestAttempted) return;
            _vanillaPropsManifestAttempted = true;
            byte[] bytes = ReadEmbeddedResourceBytes(ManifestVanillaProps);
            if (bytes == null || bytes.Length == 0)
            {
                ExpansionCore.Log.Warning($"[Belvedere] Missing manifest '{ManifestVanillaProps}'.");
                return;
            }
            _vanillaPropsManifest = VanillaPropManifestBuilder.ParseManifest(bytes);
            if (_vanillaPropsManifest != null)
            {
                _vanillaPropsRequiredAssets = VanillaPropManifestBuilder.CollectRequiredAssets(_vanillaPropsManifest);
                VanillaMeshProvider.Instance.RequestAssets(_vanillaPropsRequiredAssets);
            }
        }

        private void TrySpawnVanillaBotanicalPack()
        {
            if (_vanillaBotanicalAttached || _root == null) return;
            EnsureVanillaPropsParseStarted();

            if (_vanillaPropsMainUploaded == null)
            {
                if (_vanillaPropsManifest == null)
                {
                    _vanillaBotanicalAttached = true;
                    return;
                }
                if (!VanillaMeshProvider.Instance.AreAssetsReady(_vanillaPropsRequiredAssets))
                    return;

                if (VanillaPropManifestBuilder.BuildPack(
                    _vanillaPropsManifest,
                    "Belvedere_VanillaProps",
                    out var mainRaw,
                    out var outRaw))
                {
                    var upMain = MeshAssetService.UploadToUnity("Belvedere_VanillaProps_Main", mainRaw);
                    if (upMain != null)
                        _vanillaPropsMainUploaded = new UploadedChunk { ObjectKey = "Belvedere_VanillaProps_Main", MainMesh = upMain.MainMesh, Groups = upMain.Groups };
                    if (outRaw != null)
                    {
                        var upOut = MeshAssetService.UploadToUnity("Belvedere_VanillaProps_OUT", outRaw);
                        if (upOut != null)
                            _vanillaPropsOutUploaded = new UploadedChunk { ObjectKey = "Belvedere_VanillaProps_OUT", MainMesh = upOut.MainMesh, Groups = upOut.Groups };
                    }
                }
            }

            if (_vanillaPropsMainUploaded == null || _vanillaPropsMainUploaded.MainMesh == null)
            {
                _vanillaBotanicalAttached = true;
                return;
            }

            EnsureVanillaLiveMaterialCache();
            var master = FindNativeMaterial("Bequest__MasterMaterial");
            var outline = FindNativeMaterial("Outline");
            int lightLayer = LayerMask.NameToLayer("Light Layer 1");
            int noLightLayer = LayerMask.NameToLayer("NO LIGHT");

            _vanillaBotanicalGo = new GameObject("VanillaBotanicalAndProps");
            _vanillaBotanicalGo.transform.SetParent(_root.transform, false);

            var mainGo = new GameObject("VanillaBotanical_Main");
            if (lightLayer >= 0) mainGo.layer = lightLayer;
            mainGo.transform.SetParent(_vanillaBotanicalGo.transform, false);
            mainGo.AddComponent<MeshFilter>().sharedMesh = _vanillaPropsMainUploaded.MainMesh;

            var groups = _vanillaPropsMainUploaded.Groups;
            var mats = new Material[groups.Count];
            for (int i = 0; i < groups.Count; i++)
                mats[i] = GetOrCreateVanillaBotanicalMaterial(groups[i], master);
            var mr = mainGo.AddComponent<MeshRenderer>();
            mr.sharedMaterials = mats;
            mr.shadowCastingMode = ShadowCastingMode.On;
            mr.receiveShadows = true;

            if (_vanillaPropsOutUploaded != null && _vanillaPropsOutUploaded.MainMesh != null && outline != null)
            {
                var outGo = new GameObject("VanillaBotanical_OUT");
                if (noLightLayer >= 0) outGo.layer = noLightLayer;
                outGo.transform.SetParent(_vanillaBotanicalGo.transform, false);
                outGo.AddComponent<MeshFilter>().sharedMesh = _vanillaPropsOutUploaded.MainMesh;
                var omr = outGo.AddComponent<MeshRenderer>();
                omr.sharedMaterial = outline;
                omr.shadowCastingMode = ShadowCastingMode.Off;
                omr.receiveShadows = false;
            }

            _vanillaBotanicalAttached = true;
            ExpansionCore.DebugInfo($"[Belvedere] Attached authentic vanilla Secret Garden / Cloister / Courtyard botanical & prop pack ({groups.Count} materials).");
        }

        private static void EnsureVanillaLiveMaterialCache()
        {
            if (_vanillaLiveMatsScanned) return;
            _vanillaLiveMatsScanned = true;

            var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "Bequest__MasterMaterial",
                "Bequest_UW Dark",
                "Bequest_Leaves",
                "Bequest_Leaves Slower",
                "Bequest_Bush Dark",
                "Bequest_Bush Really Dark",
                "Bequest_GrassDark",
                "Bequest_GrassLight No Wind",
                "Bequest__Master test4tree",
                "LeafySLOW",
                "LeafyFAST",
                "Platformer Atlas",
                "Transparent Atlas",
                "Transparent Atlas - Brighter",
                "Transparent Atlas - Bush",
                "Outline"
            };

            var all = Resources.FindObjectsOfTypeAll<Material>();
            for (int i = 0; i < all.Length; i++)
            {
                var m = all[i];
                if (m == null || string.IsNullOrEmpty(m.name)) continue;
                if (!wanted.Contains(m.name) || _vanillaLiveMatCache.ContainsKey(m.name)) continue;
                _vanillaLiveMatCache[m.name] = m;
            }
        }

        private static Material GetOrCreateVanillaBotanicalMaterial(string mn, Material masterMat)
        {
            string cacheKey = "VAN_BOT_" + mn;
            if (_matCache.TryGetValue(cacheKey, out var cached) && cached != null)
                return cached;

            string baseSource = null;
            if (string.Equals(mn, "LeafySLOW_Static", StringComparison.OrdinalIgnoreCase))
                baseSource = "LeafySLOW";
            else if (string.Equals(mn, "Bequest_Leaves_Static", StringComparison.OrdinalIgnoreCase))
                baseSource = _vanillaLiveMatCache.ContainsKey("Bequest_Leaves Slower") ? "Bequest_Leaves Slower" : "Bequest_Leaves";
            else if (string.Equals(mn, "Bequest_BushDark_Static", StringComparison.OrdinalIgnoreCase))
                baseSource = "Bequest_Bush Dark";
            else if (string.Equals(mn, "Bequest_BushReallyDark_Static", StringComparison.OrdinalIgnoreCase))
                baseSource = _vanillaLiveMatCache.ContainsKey("Bequest_Bush Really Dark") ? "Bequest_Bush Really Dark" : "Bequest_Bush Dark";
            else if (string.Equals(mn, "Bequest_GrassDark_Static", StringComparison.OrdinalIgnoreCase))
                baseSource = "Bequest_GrassDark";
            else if (string.Equals(mn, "Bequest_GrassLight_Static", StringComparison.OrdinalIgnoreCase))
                baseSource = "Bequest_GrassLight No Wind";

            // Dedicated deep Mt. Holly evergreen pine material (never relies on test4tree being loaded!)
            if (string.Equals(mn, "Bequest_Pine_Static", StringComparison.OrdinalIgnoreCase) && masterMat != null)
            {
                var pineMat = new Material(masterMat)
                {
                    name = "CotR_Belvedere_PineStatic",
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                var pineTex = GetOrLoadTexture("boxwood_snow.png") ?? MakeSolidTexture(new Color(0.14f, 0.25f, 0.20f, 1f));
                if (pineMat.HasProperty("_ColorTex")) pineMat.SetTexture("_ColorTex", pineTex);
                if (pineMat.HasProperty("_Color")) pineMat.SetColor("_Color", new Color(0.32f, 0.48f, 0.40f, 1f));
                if (pineMat.HasProperty("_RampOffset")) pineMat.SetFloat("_RampOffset", 0f);
                if (pineMat.HasProperty("_RampContrast")) pineMat.SetFloat("_RampContrast", 6.5f);
                if (pineMat.HasProperty("_OpacityDirt")) pineMat.SetFloat("_OpacityDirt", 0.24f);
                if (pineMat.HasProperty("_OpacityHashes")) pineMat.SetFloat("_OpacityHashes", 0f);
                if (pineMat.HasProperty("_SpecularOpacity")) pineMat.SetFloat("_SpecularOpacity", 0f);
                _matCache[cacheKey] = pineMat;
                return pineMat;
            }

            if (baseSource != null && _vanillaLiveMatCache.TryGetValue(baseSource, out var srcFoliage) && srcFoliage != null)
            {
                var clone = new Material(srcFoliage)
                {
                    name = "CotR_Belvedere_" + mn,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                if (clone.HasProperty("_RampOffset")) clone.SetFloat("_RampOffset", 0f);
                // Disable Blue Prince/Bush & New Grass vertex wind completely on combined-mesh foliage
                if (clone.HasProperty("_WindStr")) clone.SetFloat("_WindStr", 0f);
                if (clone.HasProperty("_WindSpeed")) clone.SetFloat("_WindSpeed", 0f);
                if (clone.HasProperty("_WindFreq")) clone.SetFloat("_WindFreq", 0f);
                // Disable Northway/SpritesDiffuseWave (LeafySLOW) vertex shake completely:
                // LeafySLOW uses _ShakeDisplacement/_ShakeBending/_ShakeWindspeed/_ShakeTime (NOT _WindSpeed!),
                // and baking cm-scale sapling leaves at 42x into a 50m combined mesh makes per-vertex phase wave wildly.
                if (clone.HasProperty("_ShakeDisplacement")) clone.SetFloat("_ShakeDisplacement", 0f);
                if (clone.HasProperty("_ShakeBending")) clone.SetFloat("_ShakeBending", 0f);
                if (clone.HasProperty("_ShakeWindspeed")) clone.SetFloat("_ShakeWindspeed", 0f);
                if (clone.HasProperty("_ShakeTime")) clone.SetFloat("_ShakeTime", 0f);
                // Keep distant garden foliage visible across the 50m garden & Clock Tower overlook
                if (clone.HasProperty("_FadeStart") && clone.GetFloat("_FadeStart") < 120f) clone.SetFloat("_FadeStart", 120f);
                if (clone.HasProperty("_FadeEnd") && clone.GetFloat("_FadeEnd") < 160f) clone.SetFloat("_FadeEnd", 160f);
                if (clone.HasProperty("_OpacityHashes")) clone.SetFloat("_OpacityHashes", 0f);
                if (clone.HasProperty("_SpecularOpacity")) clone.SetFloat("_SpecularOpacity", 0f);
                _matCache[cacheKey] = clone;
                return clone;
            }

            // Translucent foliage / flower / wall-vine atlases (PotB ferns, Flowers, Platformer Atlas vines)
            if (_vanillaLiveMatCache.TryGetValue(mn, out var liveMat) && liveMat != null)
            {
                if (mn.StartsWith("Transparent", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(mn, "Platformer Atlas", StringComparison.OrdinalIgnoreCase))
                {
                    _matCache[cacheKey] = liveMat;
                    return liveMat;
                }
            }

            // Calibrated Mt. Holly stone/wood/bark/vine/terracotta/moss-rock clones preserving native vanilla palette UV0!
            Material baseBequest = masterMat;
            if ((string.Equals(mn, "Bequest_TreeBark", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(mn, "Bequest_WallVine", StringComparison.OrdinalIgnoreCase)) &&
                _vanillaLiveMatCache.TryGetValue("Bequest_UW Dark", out var uwDark) && uwDark != null)
            {
                baseBequest = uwDark;
            }

            if (baseBequest != null)
            {
                var clone = new Material(baseBequest)
                {
                    name = "CotR_Belvedere_" + mn,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                Color tint = Color.white;
                if (string.Equals(mn, "Bequest_StoneBench", StringComparison.OrdinalIgnoreCase))
                    tint = new Color(0.60f, 0.64f, 0.69f, 1f);
                else if (string.Equals(mn, "Bequest_StoneProp", StringComparison.OrdinalIgnoreCase))
                    tint = new Color(0.70f, 0.73f, 0.77f, 1f);
                else if (string.Equals(mn, "Bequest_TreeBark", StringComparison.OrdinalIgnoreCase))
                    tint = new Color(0.56f, 0.46f, 0.38f, 1f);
                else if (string.Equals(mn, "Bequest_WallVine", StringComparison.OrdinalIgnoreCase))
                {
                    // Rich deep evergreen-brown climbing woody ivy stems on Room 46 & Rank 9 walls!
                    if (clone.HasProperty("_ColorTex")) clone.SetTexture("_ColorTex", MakeSolidTexture(new Color(0.14f, 0.24f, 0.17f, 1f)));
                    tint = new Color(0.28f, 0.42f, 0.30f, 1f);
                }
                else if (string.Equals(mn, "Bequest_GardenWood", StringComparison.OrdinalIgnoreCase))
                    tint = new Color(0.68f, 0.68f, 0.66f, 1f);
                else if (string.Equals(mn, "Bequest_Terracotta", StringComparison.OrdinalIgnoreCase))
                    tint = new Color(0.76f, 0.60f, 0.50f, 1f);
                else if (string.Equals(mn, "Bequest_MossRock", StringComparison.OrdinalIgnoreCase))
                    tint = new Color(0.50f, 0.55f, 0.56f, 1f);

                if (clone.HasProperty("_Color")) clone.SetColor("_Color", tint);
                if (clone.HasProperty("_RampOffset")) clone.SetFloat("_RampOffset", 0f);
                if (clone.HasProperty("_RampContrast")) clone.SetFloat("_RampContrast", 7.8f);
                if (clone.HasProperty("_OpacityDirt")) clone.SetFloat("_OpacityDirt", 0.22f);
                if (clone.HasProperty("_OpacityHashes")) clone.SetFloat("_OpacityHashes", 0f);
                float propSpec = (string.Equals(mn, "Bequest_GardenWood", StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(mn, "Bequest_TreeBark", StringComparison.OrdinalIgnoreCase)) ? 0.005f : 0f;
                if (clone.HasProperty("_SpecularOpacity")) clone.SetFloat("_SpecularOpacity", propSpec);
                _matCache[cacheKey] = clone;
                return clone;
            }

            return GetOrCreateMaterial("Mat_LimestoneTrim", masterMat);
        }

        private void SpawnGardenSongbirds(Transform parent)
        {
            try
            {
                var mgr = GameBridge.FindSceneObject("/BIRDS MANAGER");
                if (mgr == null) return;

                GameObject template = null;
                string[] paths = { "Bird_01/Bird Blue", "Bird_02/Bird Blue", "Front Drive Birds/3/Bird Blue", "Campsite Birds/1/Bird Blue" };
                for (int i = 0; i < paths.Length; i++)
                {
                    var tf = mgr.transform.Find(paths[i]);
                    if (tf != null) { template = tf.gameObject; break; }
                }
                if (template == null) return;

                var birdsRoot = new GameObject("Belvedere_Songbirds");
                birdsRoot.SetActive(false);
                birdsRoot.transform.SetParent(parent, false);

                var specs = new (string Name, Vector3 Pos, float Yaw, float Scale)[]
                {
                    ("Songbird_WestBirdbath",   new Vector3(-15.16f, 1.68f,  7.42f),  115f, 1.00f),
                    ("Songbird_NorthPier",      new Vector3( -9.88f, 1.41f, 19.65f), -145f, 1.04f),
                    ("Songbird_LoggiaCornice",  new Vector3(-22.52f, 4.42f, 11.78f),   82f, 1.00f),
                };

                var anims = new Animator[specs.Length];
                var nextAt = new float[specs.Length];
                float now = Time.time;

                for (int i = 0; i < specs.Length; i++)
                {
                    var sp = specs[i];
                    var clone = Object.Instantiate(template, birdsRoot.transform, false);
                    clone.name = sp.Name;

                    // Strip ALL vanilla PlayMakerFSMs, BirdAnimator/BirdPather/BirdController MonoBehaviours,
                    // AudioSources, Colliders, and Distance Sphere before activation so cloned birds never
                    // fire vanilla flight/takeoff audio or trigger scripts.
                    var distSphere = clone.transform.Find("Distance Sphere");
                    if (distSphere != null) Object.DestroyImmediate(distSphere.gameObject);

                    var mbs = clone.GetComponentsInChildren<MonoBehaviour>(true);
                    for (int k = 0; k < mbs.Length; k++) Object.DestroyImmediate(mbs[k]);

                    var cols = clone.GetComponentsInChildren<Collider>(true);
                    for (int k = 0; k < cols.Length; k++) Object.DestroyImmediate(cols[k]);

                    var auds = clone.GetComponentsInChildren<AudioSource>(true);
                    for (int k = 0; k < auds.Length; k++) Object.DestroyImmediate(auds[k]);

                    clone.transform.localPosition = sp.Pos;
                    clone.transform.localRotation = Quaternion.Euler(0f, sp.Yaw, 0f);
                    clone.transform.localScale = Vector3.one * sp.Scale;
                    clone.SetActive(true);

                    anims[i] = clone.GetComponentInChildren<Animator>(true);
                    nextAt[i] = now + 2.5f + i * 1.9f;
                }

                birdsRoot.SetActive(true);
                for (int i = 0; i < anims.Length; i++)
                {
                    var anim = anims[i];
                    if (anim != null)
                    {
                        anim.enabled = true;
                        anim.applyRootMotion = false;
                        anim.cullingMode = AnimatorCullingMode.CullUpdateTransforms;
                        anim.SetInteger(AnimBirdAction, PerchedBirdActions[i % PerchedBirdActions.Length]);
                        anim.Play("BIRD idle", 0, (i * 0.27f) % 1.0f);
                    }
                }

                _gardenBirdAnims = anims;
                _gardenBirdNextActionAt = nextAt;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[Belvedere] Songbird spawn note: {ex.Message}");
            }
        }

        private void TickGardenSongbirds()
        {
            float now = Time.time;
            for (int i = 0; i < _gardenBirdAnims.Length; i++)
            {
                var anim = _gardenBirdAnims[i];
                if (anim == null || now < _gardenBirdNextActionAt[i]) continue;
                int actIdx = ((int)(now * 7.3f) + i * 3) % PerchedBirdActions.Length;
                anim.SetInteger(AnimBirdAction, PerchedBirdActions[actIdx]);
                _gardenBirdNextActionAt[i] = now + 3.2f + ((i * 1.37f + (now % 2.4f)) % 3.1f);
            }
        }

        private static Light AddPointLight(string name, Transform parent, Vector3 localPos, Color col, float intensity, float range)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            var l = go.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = col;
            l.intensity = intensity;
            l.range = range;
            l.shadows = LightShadows.None;
            return l;
        }
    }
}
