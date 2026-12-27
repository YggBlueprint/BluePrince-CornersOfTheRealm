using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using BluePrinceExpansion.Chess;
using BluePrinceExpansion.Orindia;
using BluePrinceFramework.Assets;
using BluePrinceRooms;
using Il2Cpp;
using UnityEngine;
using UnityEngine.Rendering;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    public sealed partial class ReddingtonZoneController : IExpansionModule
    {
        // ====================================================================
        // Pure-BCL Off-Thread OBJ & MTL Loader + Bequest Material Calibration
        // ====================================================================

        private const string GarageAddressablesKey = "Assets/Fury Studios/Modified Rooms/Meshes/Garage.asset";

        private static void EnsureBackgroundParseStarted()
        {
            EnsureVanillaAssetsRequested();
            lock (ParseLock)
            {
                if (_parseTask != null) return;
                _parseTask = Task.Run(() => ParseAllEmbeddedReddingtonAssets());
            }
        }

        private static void EnsureVanillaAssetsRequested()
        {
            if (_vanillaAssetsRequested)
            {
                // Re-request any assets whose native AddressablesMeshData was unloaded on a subsequent day/reload
                if (!_vanillaPacksBuilt && _vanillaRequiredAssets != null)
                    VanillaMeshProvider.Instance.RequestAssets(_vanillaRequiredAssets);
                return;
            }
            _vanillaAssetsRequested = true;

            var asm = Assembly.GetExecutingAssembly();
            _valetManifest = VanillaPropManifestBuilder.ParseManifest(
                EmbeddedAssetLoader.ReadBytes(asm, ResPrefixModels + "reddington_valet_props.manifest.json"));
            _outdoorManifest = VanillaPropManifestBuilder.ParseManifest(
                EmbeddedAssetLoader.ReadBytes(asm, ResPrefixModels + "reddington_outdoor_props.manifest.json"));
            _giftShopManifest = VanillaPropManifestBuilder.ParseManifest(
                EmbeddedAssetLoader.ReadBytes(asm, ResPrefixModels + "reddington_giftshop_props.manifest.json"));

            var keys = new List<string>(32);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddAll(List<string> src)
            {
                if (src == null) return;
                for (int i = 0; i < src.Count; i++)
                    if (seen.Add(src[i])) keys.Add(src[i]);
            }

            if (seen.Add(GarageAddressablesKey)) keys.Add(GarageAddressablesKey);
            AddAll(VanillaPropManifestBuilder.CollectRequiredAssets(_valetManifest));
            AddAll(VanillaPropManifestBuilder.CollectRequiredAssets(_outdoorManifest));
            AddAll(VanillaPropManifestBuilder.CollectRequiredAssets(_giftShopManifest));

            _vanillaRequiredAssets = keys;
            VanillaMeshProvider.Instance.RequestAssets(keys);
        }

        private static bool AreReddingtonVanillaAssetsReady()
        {
            if (_vanillaPacksBuilt) return true;
            EnsureVanillaAssetsRequested();
            return VanillaMeshProvider.Instance.AreAssetsReady(_vanillaRequiredAssets);
        }

        private static void EnsureReddingtonVanillaPacksBuilt()
        {
            if (_vanillaPacksBuilt) return;
            if (!AreReddingtonVanillaAssetsReady()) return;
            _vanillaPacksBuilt = true;

            if (_parsedValetPropsMain == null && _valetManifest != null &&
                VanillaPropManifestBuilder.BuildPack(_valetManifest, "reddington_valet_props", out var vMain, out var vOut))
            {
                _parsedValetPropsMain = ConvertRawMeshPayload(vMain, "reddington_valet_props_main");
                if (vOut != null) _parsedValetPropsOut = ConvertRawMeshPayload(vOut, "reddington_valet_props_out");
            }

            if (_parsedOutdoorPropsMain == null && _outdoorManifest != null &&
                VanillaPropManifestBuilder.BuildPack(_outdoorManifest, "reddington_outdoor_props", out var oMain, out var oOut))
            {
                _parsedOutdoorPropsMain = ConvertRawMeshPayload(oMain, "reddington_outdoor_props_main");
                if (oOut != null) _parsedOutdoorPropsOut = ConvertRawMeshPayload(oOut, "reddington_outdoor_props_out");
            }

            if (_parsedGiftShopPropsMain == null && _giftShopManifest != null &&
                VanillaPropManifestBuilder.BuildPack(_giftShopManifest, "reddington_giftshop_props", out var gMain, out var gOut))
            {
                _parsedGiftShopPropsMain = ConvertRawMeshPayload(gMain, "reddington_giftshop_props_main");
                if (gOut != null) _parsedGiftShopPropsOut = ConvertRawMeshPayload(gOut, "reddington_giftshop_props_out");
            }

            if (_parsedVanillaCar == null)
                _parsedVanillaCar = BuildVanillaGarageCarFromLiveAssets();
        }

        private static Dictionary<string, RawPartMesh> ParseAllEmbeddedReddingtonAssets()
        {
            var asm = Assembly.GetExecutingAssembly();
            var mtls = new Dictionary<string, MtlDef>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < ObjParts.Length; i++)
            {
                string mtlRes = ResPrefixModels + ObjParts[i] + ".mtl";
                using var s = EmbeddedAssetLoader.OpenStream(asm, mtlRes);
                if (s == null) continue;
                using var sr = new StreamReader(s);
                ParseMtlInto(sr, mtls);
            }
            _parsedMtls = mtls;

            var parts = new Dictionary<string, RawPartMesh>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < ObjParts.Length; i++)
            {
                string name = ObjParts[i];
                string objRes = ResPrefixModels + name + ".obj";
                using var s = EmbeddedAssetLoader.OpenStream(asm, objRes);
                if (s == null) continue;
                using var sr = new StreamReader(s);
                float hullThick = (name == "reddington_backdrop" || name == "reddington_landmarks") ? 0f : 0.011f;
                parts[name] = ParseObjPureBcl(name, sr, hullThick);
            }

            _parsedParts = parts;
            PakAssetStore.ClosePakHandle("zone_reddington.pak");
            return parts;
        }

        private static RawPartMesh ConvertRawMeshPayload(RawMeshPayload raw, string partName)
        {
            if (raw == null) return null;

            var verts = raw.Verts;
            var norms = raw.Normals;
            var uv1 = raw.Uv1;
            var uv2 = raw.Uv2;
            var matNames = raw.Groups;
            var subTris = raw.SubTris;

            // Auto-skipped pure-BCL runtime guards for Hartley's upstairs vanilla props (Captures 1 & 3):
            // 1) Normalize chaotic _HashesTex UV2 on Bed Bench & Upstairs Office Rug -> clean (0.125, 0.125)
            // 2) Recenter & resize oversized upstairs Office Rug so it clears Bed Bench & Bed Footboard
            // 3) Raise South arched window curtains cleanly above the built-in walnut window seat (Y=9.64)
            if (string.Equals(partName, "reddington_valet_props_main", StringComparison.OrdinalIgnoreCase))
            {
                for (int m = 0; m < matNames.Count; m++)
                {
                    string mn = matNames[m];
                    int[] tris = subTris[m];
                    if (tris == null || tris.Length == 0) continue;

                    if (string.Equals(mn, "Bequest__MasterMaterial", StringComparison.OrdinalIgnoreCase))
                    {
                        // Check if South bedroom curtains still dip below the walnut window seat top (Y=9.64)
                        float southCurtainMinY = 999f;
                        for (int i = 0; i < tris.Length; i++)
                        {
                            int vi = tris[i];
                            int o3 = vi * 3;
                            float vx = verts[o3], vy = verts[o3 + 1], vz = verts[o3 + 2];
                            float ax = Math.Abs(vx);
                            if (ax >= 0.55f && ax <= 1.12f && vy >= 9.20f && vy <= 11.88f && vz >= 56.20f && vz <= 56.58f)
                            {
                                if (vy < southCurtainMinY) southCurtainMinY = vy;
                            }
                        }
                        bool fixSouthCurtains = southCurtainMinY < 9.60f;

                        for (int i = 0; i < tris.Length; i++)
                        {
                            int vi = tris[i];
                            int o3 = vi * 3;
                            int o2 = vi * 2;
                            float vx = verts[o3], vy = verts[o3 + 1], vz = verts[o3 + 2];

                            // Guard 1: Bed Bench UV2 cleanup (removes black scribbles & triangle stencil from _HashesTex)
                            if (vx >= -3.05f && vx <= -1.48f && vy >= 8.84f && vy <= 9.42f && vz >= 60.85f && vz <= 61.52f)
                            {
                                if (uv2[o2] > 0.25f || uv2[o2 + 1] > 0.25f)
                                {
                                    uv2[o2] = 0.125f;
                                    uv2[o2 + 1] = 0.125f;
                                }
                            }

                            // Guard 2: South arched window curtains (lift bottom hem from 9.268 -> 9.660 cleanly above window seat!)
                            if (fixSouthCurtains)
                            {
                                float ax = Math.Abs(vx);
                                if (ax >= 0.55f && ax <= 1.12f && vy >= 9.20f && vy <= 11.88f && vz >= 56.20f && vz <= 56.58f)
                                {
                                    float t = (vy - 9.268f) / (11.859f - 9.268f);
                                    if (t < 0f) t = 0f; else if (t > 1f) t = 1f;
                                    verts[o3 + 1] = 9.660f + t * (11.850f - 9.660f);
                                }
                            }
                        }
                    }
                    else if (string.Equals(mn, "Bequest_NoRamp", StringComparison.OrdinalIgnoreCase))
                    {
                        float rugMinX = 999f;
                        for (int i = 0; i < tris.Length; i++)
                        {
                            int vi = tris[i];
                            int o3 = vi * 3;
                            if (verts[o3 + 1] > 8.0f && verts[o3] < rugMinX)
                                rugMinX = verts[o3];
                        }
                        bool fixUpstairsRug = rugMinX < -1.35f;

                        for (int i = 0; i < tris.Length; i++)
                        {
                            int vi = tris[i];
                            int o3 = vi * 3;
                            int o2 = vi * 2;
                            if (verts[o3 + 1] <= 8.0f) continue;

                            // Guard 3a: Clean rug border UV2 (removes chaotic black border scribbles)
                            if (uv2[o2] > 0.25f || uv2[o2 + 1] > 0.25f)
                            {
                                uv2[o2] = 0.125f;
                                uv2[o2 + 1] = 0.125f;
                            }
                            // Guard 3b: Recenter & scale oversized rug cleanly inside open center bedroom floor
                            if (fixUpstairsRug)
                            {
                                verts[o3]     = 0.12f + (verts[o3]     + 0.05f) * 0.70f;
                                verts[o3 + 1] = 8.864f + (verts[o3 + 1] - 8.868f) * 0.50f;
                                verts[o3 + 2] = 59.95f + (verts[o3 + 2] - 60.55f) * 0.70f;
                            }
                        }
                    }
                }
            }

            return new RawPartMesh
            {
                PartName = partName,
                Verts = verts,
                Normals = norms,
                Uv1 = uv1,
                Uv2 = uv2,
                SubTris = subTris,
                MatNames = matNames,
                HullVerts = null, // Exact vanilla OUTLINER/hTILE 15 submeshes are already baked in!
                HullTris = null
            };
        }

        private static void ParseMtlInto(StreamReader sr, Dictionary<string, MtlDef> mtls)
        {
            MtlDef cur = null;
            string line;
            while ((line = sr.ReadLine()) != null)
            {
                line = line.Trim();
                if (line.Length == 0 || line[0] == '#') continue;

                if (line.StartsWith("newmtl ", StringComparison.Ordinal))
                {
                    string n = line.Substring(7).Trim();
                    if (!mtls.TryGetValue(n, out cur))
                    {
                        cur = new MtlDef();
                        mtls[n] = cur;
                    }
                }
                else if (cur != null && line.StartsWith("Kd ", StringComparison.Ordinal))
                {
                    var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (p.Length >= 4)
                    {
                        cur.R = ParseF(p[1]);
                        cur.G = ParseF(p[2]);
                        cur.B = ParseF(p[3]);
                    }
                }
                else if (cur != null && line.StartsWith("Ke ", StringComparison.Ordinal))
                {
                    var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (p.Length >= 4)
                    {
                        cur.EmR = ParseF(p[1]);
                        cur.EmG = ParseF(p[2]);
                        cur.EmB = ParseF(p[3]);
                        if (cur.EmR > 0.08f || cur.EmG > 0.08f || cur.EmB > 0.08f)
                            cur.Emissive = true;
                    }
                }
                else if (cur != null && line.StartsWith("d ", StringComparison.Ordinal))
                {
                    var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (p.Length >= 2) cur.Alpha = ParseF(p[1]);
                }
                else if (cur != null && line.StartsWith("map_Kd ", StringComparison.Ordinal))
                {
                    string raw = line.Substring(7).Trim();
                    cur.TexFile = Path.GetFileName(raw);
                }
            }
        }

        private static RawPartMesh ParseObjPureBcl(string partName, StreamReader sr, float hullThickness)
        {
            var rawV = new List<float>(16384);
            var rawN = new List<float>(16384);
            var rawVt = new List<float>(8192);

            var outV = new List<float>(24576);
            var outN = new List<float>(24576);
            var outU1 = new List<float>(16384);
            var outU2 = new List<float>(16384);
            var matNames = new List<string>(32);
            var subTris = new List<List<int>>(32);
            var matIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            List<int> curTris = null;
            string curMatName = "default";
            bool isValetExterior = string.Equals(partName, "reddington_valet_exterior", StringComparison.OrdinalIgnoreCase);
            bool isValetInterior = string.Equals(partName, "reddington_valet_interior", StringComparison.OrdinalIgnoreCase);
            bool isBackdrop = string.Equals(partName, "reddington_backdrop", StringComparison.OrdinalIgnoreCase);
            bool isAlley = string.Equals(partName, "reddington_alley", StringComparison.OrdinalIgnoreCase);
            bool isMarket = string.Equals(partName, "reddington_market", StringComparison.OrdinalIgnoreCase);
            bool isLandmarks = string.Equals(partName, "reddington_landmarks", StringComparison.OrdinalIgnoreCase);
            float landmarkUvScale = 1f;
            int vCount = 0;

            string line;
            while ((line = sr.ReadLine()) != null)
            {
                if (line.Length < 2) continue;
                char c0 = line[0];
                if (c0 == '#') continue;

                if (c0 == 'v')
                {
                    char c1 = line[1];
                    if (c1 == ' ')
                    {
                        var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (p.Length >= 4)
                        {
                            // Match ObjModelLoader.cs exact coordinate handoff: negate OBJ Z -> unmirrored Unity +Z North!
                            rawV.Add(ParseF(p[1]));
                            rawV.Add(ParseF(p[2]));
                            rawV.Add(-ParseF(p[3]));
                        }
                    }
                    else if (c1 == 'n' && line.Length > 2 && line[2] == ' ')
                    {
                        var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (p.Length >= 4)
                        {
                            rawN.Add(ParseF(p[1]));
                            rawN.Add(ParseF(p[2]));
                            rawN.Add(-ParseF(p[3]));
                        }
                    }
                    else if (c1 == 't' && line.Length > 2 && line[2] == ' ')
                    {
                        var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (p.Length >= 3)
                        {
                            rawVt.Add(ParseF(p[1]));
                            rawVt.Add(ParseF(p[2]));
                        }
                    }
                }
                else if (c0 == 'u' && line.StartsWith("usemtl ", StringComparison.Ordinal))
                {
                    string m = line.Substring(7).Trim();
                    curMatName = m;
                    landmarkUvScale = isLandmarks ? GetDistantLandmarkUvScale(m) : 1f;
                    if (!matIndex.TryGetValue(m, out int idx))
                    {
                        idx = matNames.Count;
                        matNames.Add(m);
                        matIndex[m] = idx;
                        subTris.Add(new List<int>(1024));
                    }
                    curTris = subTris[idx];
                }
                else if (c0 == 'f' && line[1] == ' ')
                {
                    if (curTris == null)
                    {
                        matNames.Add("default");
                        matIndex["default"] = 0;
                        curMatName = "default";
                        curTris = new List<int>(1024);
                        subTris.Add(curTris);
                    }

                    var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    int nVerts = p.Length - 1;
                    if (nVerts < 3) continue;

                    int baseIdx = vCount;
                    int rawVCount = rawV.Count / 3;
                    int rawNCount = rawN.Count / 3;
                    int rawVtCount = rawVt.Count / 2;

                    // Auto-skipped runtime guard: skip opaque glow_valet_win blockers on all 4 enterable South windows
                    // (GF SW/SE, 2F center arched, AND 2F SE stair-landing window at X=+3.60) — keeping glow ONLY on the
                    // single sealed West attic window (X=-3.60, Y>=8.8) behind the closed bedroom West knee wall!
                    if (isValetExterior && string.Equals(curMatName, "glow_valet_win", StringComparison.OrdinalIgnoreCase))
                    {
                        float sumX = 0f, sumY = 0f;
                        for (int k = 0; k < nVerts; k++)
                        {
                            ParseFaceCorner(p[k + 1], out int fvi, out _, out _);
                            if (fvi < 0) fvi = rawVCount + fvi + 1;
                            int fvOff = (fvi - 1) * 3;
                            if (fvOff >= 0 && fvOff + 2 < rawV.Count)
                            {
                                sumX += rawV[fvOff];
                                sumY += rawV[fvOff + 1];
                            }
                        }
                        float cx = sumX / nVerts;
                        float cy = sumY / nVerts;
                        if (cy < 8.8f || cx > -1.5f)
                            continue;
                    }

                    // Auto-skipped runtime guard: remove redundant NW Boardwalk newel post & brass finial at (+5.60, +50.68)
                    // which clipped halfway into the NE Crossroads retaining wall (X=+5.10..+5.76, Z=+50.70..+53.20) in older
                    // reddington_alley.obj exports (no-op once re-exported from build_reddington.py).
                    if (isAlley && (
                        string.Equals(curMatName, "brass_gold", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(curMatName, "iron_dark", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(curMatName, "stone_ashlar", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(curMatName, "stone_dark", StringComparison.OrdinalIgnoreCase)))
                    {
                        float fMinX = float.MaxValue, fMaxX = float.MinValue;
                        float fMinY = float.MaxValue, fMaxY = float.MinValue;
                        float fMinZ = float.MaxValue, fMaxZ = float.MinValue;
                        for (int k = 0; k < nVerts; k++)
                        {
                            ParseFaceCorner(p[k + 1], out int fvi, out _, out _);
                            if (fvi < 0) fvi = rawVCount + fvi + 1;
                            int fvOff = (fvi - 1) * 3;
                            if (fvOff >= 0 && fvOff + 2 < rawV.Count)
                            {
                                float fx = rawV[fvOff], fy = rawV[fvOff + 1], fz = rawV[fvOff + 2];
                                if (fx < fMinX) fMinX = fx; if (fx > fMaxX) fMaxX = fx;
                                if (fy < fMinY) fMinY = fy; if (fy > fMaxY) fMaxY = fy;
                                if (fz < fMinZ) fMinZ = fz; if (fz > fMaxZ) fMaxZ = fz;
                            }
                        }
                        bool skipNwNewel = false;
                        if (string.Equals(curMatName, "brass_gold", StringComparison.OrdinalIgnoreCase))
                            skipNwNewel = fMinX >= 5.49f && fMaxX <= 5.71f && fMinY >= 4.88f && fMaxY <= 5.21f && fMinZ >= 50.57f && fMaxZ <= 50.79f;
                        else if (string.Equals(curMatName, "iron_dark", StringComparison.OrdinalIgnoreCase))
                            skipNwNewel = fMinX >= 5.47f && fMaxX <= 5.73f && fMinY >= 4.82f && fMaxY <= 4.90f && fMinZ >= 50.55f && fMaxZ <= 50.81f;
                        else if (string.Equals(curMatName, "stone_ashlar", StringComparison.OrdinalIgnoreCase))
                            skipNwNewel = fMinX >= 5.38f && fMaxX <= 5.82f && fMinY >= 3.68f && fMaxY <= 4.72f && fMinZ >= 50.46f && fMaxZ <= 50.90f;
                        else if (string.Equals(curMatName, "stone_dark", StringComparison.OrdinalIgnoreCase))
                            skipNwNewel = fMinX >= 5.34f && fMaxX <= 5.86f && fMinY >= 3.59f && fMaxY <= 4.85f && fMinZ >= 50.42f && fMaxZ <= 50.94f;
                        if (skipNwNewel)
                            continue;
                    }

                    // Auto-skipped runtime guard (Gift Shop front wall Z-fighting): skip redundant full-height (Y=0.10..6.05)
                    // south/north side-wall west end caps at X=6.600 that overlapped the front plaster_cream facade in older
                    // reddington_market.obj exports (no-op once re-exported from build_reddington.py).
                    if (isMarket && string.Equals(curMatName, "plaster_cream", StringComparison.OrdinalIgnoreCase))
                    {
                        float fMinX = float.MaxValue, fMaxX = float.MinValue;
                        float fMinY = float.MaxValue, fMaxY = float.MinValue;
                        float fMinZ = float.MaxValue, fMaxZ = float.MinValue;
                        for (int k = 0; k < nVerts; k++)
                        {
                            ParseFaceCorner(p[k + 1], out int fvi, out _, out _);
                            if (fvi < 0) fvi = rawVCount + fvi + 1;
                            int fvOff = (fvi - 1) * 3;
                            if (fvOff >= 0 && fvOff + 2 < rawV.Count)
                            {
                                float fx = rawV[fvOff], fy = rawV[fvOff + 1], fz = rawV[fvOff + 2];
                                if (fx < fMinX) fMinX = fx; if (fx > fMaxX) fMaxX = fx;
                                if (fy < fMinY) fMinY = fy; if (fy > fMaxY) fMaxY = fy;
                                if (fz < fMinZ) fMinZ = fz; if (fz > fMaxZ) fMaxZ = fz;
                            }
                        }
                        if (fMinX >= 6.595f && fMaxX <= 6.605f && fMinY <= 0.11f && fMaxY >= 6.00f &&
                            ((fMinZ >= -1.41f && fMaxZ <= -1.04f) || (fMinZ >= 5.04f && fMaxZ <= 5.41f)))
                        {
                            continue;
                        }
                    }

                    bool checkPorticoClamp = isValetExterior && (
                        string.Equals(curMatName, "roof_slate", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(curMatName, "roof_slate_dk", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(curMatName, "wood_timber", StringComparison.OrdinalIgnoreCase));
                    bool checkNorthTrunks = isBackdrop && string.Equals(curMatName, "wood_timber", StringComparison.OrdinalIgnoreCase);
                    bool checkSkirtRotate = isBackdrop && string.Equals(curMatName, "stone_dark", StringComparison.OrdinalIgnoreCase);
                    int pressLaneFixKind = 0;
                    if (isBackdrop)
                    {
                        if (string.Equals(curMatName, "stone_cobble_lt", StringComparison.OrdinalIgnoreCase)) pressLaneFixKind = 1;
                        else if (string.Equals(curMatName, "stone_cobble", StringComparison.OrdinalIgnoreCase)) pressLaneFixKind = 2;
                        else if (string.Equals(curMatName, "stone_ashlar", StringComparison.OrdinalIgnoreCase)
                              || string.Equals(curMatName, "stone_dark", StringComparison.OrdinalIgnoreCase)) pressLaneFixKind = 3;
                    }
                    int subwayStairFixKind = 0;
                    if (isAlley)
                    {
                        if (string.Equals(curMatName, "stone_cobble_lt", StringComparison.OrdinalIgnoreCase)) subwayStairFixKind = 1;
                        else if (string.Equals(curMatName, "stone_cobble", StringComparison.OrdinalIgnoreCase)) subwayStairFixKind = 2;
                    }
                    bool checkGiftShopFloorInset = isMarket && string.Equals(curMatName, "wood_floor", StringComparison.OrdinalIgnoreCase);

                    for (int k = 0; k < nVerts; k++)
                    {
                        ParseFaceCorner(p[k + 1], out int vi, out int ti, out int ni);
                        if (vi < 0) vi = rawVCount + vi + 1;
                        if (ti < 0) ti = rawVtCount + ti + 1;
                        if (ni < 0) ni = rawNCount + ni + 1;

                        int vOff = (vi - 1) * 3;
                        float vx = (vOff >= 0 && vOff + 2 < rawV.Count) ? rawV[vOff] : 0f;
                        float vy = (vOff >= 0 && vOff + 2 < rawV.Count) ? rawV[vOff + 1] : 0f;
                        float vz = (vOff >= 0 && vOff + 2 < rawV.Count) ? rawV[vOff + 2] : 0f;

                        int nOff = (ni - 1) * 3;
                        float nx = (nOff >= 0 && nOff + 2 < rawN.Count) ? rawN[nOff] : 0f;
                        float ny = (nOff >= 0 && nOff + 2 < rawN.Count) ? rawN[nOff + 1] : 1f;
                        float nz = (nOff >= 0 && nOff + 2 < rawN.Count) ? rawN[nOff + 2] : 0f;

                        // Auto-skipped runtime guard (Capture 5): prevent front portico roof/bargeboard overhang from punching past interior wall face (Z=56.15)
                        if (checkPorticoClamp && Math.Abs(vx) <= 2.15f && vy >= 8.14f && vy <= 9.85f && vz > 56.04f && vz < 56.40f)
                            vz = 56.04f;

                        // Auto-skipped runtime guard (Capture 4): root outer-NE floating pine trunk bases into the restored North alpine hillside
                        if (checkNorthTrunks && vz > 68.0f && Math.Abs(vx) > 38.0f)
                        {
                            float hillY = 4.8f + ((vz - 68.5f) / 70.0f) * 20.0f + Math.Abs(vx) * 0.08f + 1.5f * (float)Math.Sin(vx * 0.09 + vz * 0.06);
                            if (vy > hillY - 0.35f && vy < hillY + 2.5f)
                                vy = hillY - 1.25f;
                        }

                        // Auto-skipped runtime guard (Boardwalk skirt houses): rotate unrotated axis-aligned stone_dark
                        // foundation boxes to match each hillside townhouse's yaw (skipped automatically once re-exported)
                        if (checkSkirtRotate)
                            TryRotateBackdropSkirtVertex(ref vx, vy, ref vz, ref nx, ref nz);

                        // Auto-skipped runtime guard (Press Lane Z-fighting): trim coplanar step/landing/court/parapet
                        // overshoots in older reddington_backdrop.obj exports (no-op once re-exported from build_reddington.py)
                        if (pressLaneFixKind != 0)
                            TryFixPressLaneZFightingVertex(pressLaneFixKind, ref vx, ref vy, vz);

                        // Auto-skipped runtime guard (Subway Stairwell Z-fighting): flush-join Step 14 (stone_cobble_lt, Z<=56.72)
                        // and subterranean landing apron (stone_cobble, Z>=56.60) at Z=56.70 on the Y=0.66 plane (no-op once re-exported)
                        if (subwayStairFixKind == 1)
                        {
                            if (vx >= 6.80f && vx <= 10.20f && vy >= -1.00f && vy <= 0.70f && vz > 56.705f && vz <= 56.74f)
                                vz = 56.70f;
                        }
                        else if (subwayStairFixKind == 2)
                        {
                            if (vx >= 6.50f && vx <= 10.50f && vy >= -0.90f && vy <= 0.70f && vz >= 56.58f && vz < 56.695f)
                                vz = 56.70f;
                        }

                        // Auto-skipped runtime guard (Gift Shop front wall Z-fighting): inset interior wood_floor west edge from
                        // X=6.600 -> 6.680 so it sits cleanly behind the X=6.600 exterior plaster_cream wall (no-op once re-exported)
                        if (checkGiftShopFloorInset && vx >= 6.595f && vx <= 6.605f && vy >= 0.095f && vy <= 0.185f && vz >= -1.11f && vz <= 5.11f)
                            vx = 6.68f;

                        outV.Add(vx); outV.Add(vy); outV.Add(vz);
                        outN.Add(nx); outN.Add(ny); outN.Add(nz);

                        int tOff = (ti - 1) * 2;
                        float u = (tOff >= 0 && tOff + 1 < rawVt.Count) ? rawVt[tOff] : 0f;
                        float v = (tOff >= 0 && tOff + 1 < rawVt.Count) ? rawVt[tOff + 1] : 0f;
                        if (isLandmarks && landmarkUvScale != 1f)
                        {
                            u *= landmarkUvScale;
                            v *= landmarkUvScale;
                        }
                        outU1.Add(u); outU1.Add(v);
                        // Plain Bequest UV2 tile cell (clean hand-painted plaster grain — avoids SYNKA Co. stencil cells!)
                        outU2.Add(0.125f); outU2.Add(0.125f);
                        vCount++;
                    }

                    // Flip winding because we negated Z (matching ObjModelLoader.cs!)
                    for (int k = 1; k < nVerts - 1; k++)
                    {
                        curTris.Add(baseIdx);
                        curTris.Add(baseIdx + k + 1);
                        curTris.Add(baseIdx + k);
                    }
                }
            }

            // Auto-skipped runtime guard (Capture 4): flip any upside-down open-sheet grass_moss hillside triangles
            // (recalc_face_normals in older OBJ exports inverted 100% of the North hillside, backface-culling it invisible!)
            if (isBackdrop && matIndex.TryGetValue("grass_moss", out int gmIdx))
            {
                var gmTris = subTris[gmIdx];
                for (int i = 0; i + 2 < gmTris.Count; i += 3)
                {
                    int i0 = gmTris[i];
                    int i1 = gmTris[i + 1];
                    int i2 = gmTris[i + 2];
                    float avgNy = outN[i0 * 3 + 1] + outN[i1 * 3 + 1] + outN[i2 * 3 + 1];
                    if (avgNy < 0f)
                    {
                        gmTris[i + 1] = i2;
                        gmTris[i + 2] = i1;
                        outN[i0 * 3] = -outN[i0 * 3]; outN[i0 * 3 + 1] = -outN[i0 * 3 + 1]; outN[i0 * 3 + 2] = -outN[i0 * 3 + 2];
                        outN[i1 * 3] = -outN[i1 * 3]; outN[i1 * 3 + 1] = -outN[i1 * 3 + 1]; outN[i1 * 3 + 2] = -outN[i1 * 3 + 2];
                        outN[i2 * 3] = -outN[i2 * 3]; outN[i2 * 3 + 1] = -outN[i2 * 3 + 1]; outN[i2 * 3 + 2] = -outN[i2 * 3 + 2];
                    }
                }
            }

            // Auto-skipped runtime guards for Hartley's upstairs interior (Captures 1 & 2):
            // 1) Detect whether the bedroom South doorway walnut jamb is baked into the OBJ
            // 2) Tuck protruding wooden valet hanger & brass finial cleanly inside the coat shoulders / beneath Top Hat
            // 3) Tailor the bloated circular navy tailcoat torso cylinder (Z depth 0.44m -> 0.21m) so white shirt & lapels sit cleanly proud!
            if (isValetInterior)
            {
                bool foundSouthJamb = false;
                if (matIndex.TryGetValue("valet_walnut_grain", out int walIdx))
                {
                    var wTris = subTris[walIdx];
                    float hangerMaxY = 0f;
                    var wVisited = new HashSet<int>();
                    for (int i = 0; i < wTris.Count; i++)
                    {
                        int vi = wTris[i];
                        if (!wVisited.Add(vi)) continue;
                        int o = vi * 3;
                        float vx = outV[o], vy = outV[o + 1], vz = outV[o + 2];
                        // South doorway jamb box has corners at X={3.43,3.67}, Y={8.86,11.175..11.28}, Z={56.15,56.29};
                        // previous check (X in [3.46,3.64], Y in [10.0,11.1]) missed all 8 corners and spawned a coplanar duplicate cube!
                        if (!foundSouthJamb && vx >= 3.40f && vx <= 3.70f && vy >= 11.14f && vy <= 11.34f && vz >= 56.14f && vz <= 56.32f)
                            foundSouthJamb = true;
                        if (vx >= 0.88f && vx <= 1.56f && vy > 10.15f && vy <= 10.50f && vz >= 63.65f && vz <= 63.92f)
                        {
                            if (vy > hangerMaxY) hangerMaxY = vy;
                        }
                    }
                    if (hangerMaxY > 10.26f)
                    {
                        foreach (int vi in wVisited)
                        {
                            int o = vi * 3;
                            float vx = outV[o], vy = outV[o + 1], vz = outV[o + 2];
                            if (vx >= 0.88f && vx <= 1.56f && vy > 10.16f && vy <= 10.50f && vz >= 63.65f && vz <= 63.92f)
                                outV[o + 1] = 10.16f + (vy - 10.16f) * 0.42f;
                        }
                    }
                }
                _valetInteriorNeedsSouthJamb = !foundSouthJamb;

                if (matIndex.TryGetValue("brass_gold", out int brsIdx))
                {
                    var bTris = subTris[brsIdx];
                    var bVisited = new HashSet<int>();
                    float finialMaxY = 0f;
                    for (int i = 0; i < bTris.Count; i++)
                    {
                        int vi = bTris[i];
                        if (!bVisited.Add(vi)) continue;
                        int o = vi * 3;
                        float vx = outV[o], vy = outV[o + 1], vz = outV[o + 2];
                        if (vx >= 1.14f && vx <= 1.30f && vy > 10.20f && vy <= 10.50f && vz >= 63.70f && vz <= 63.86f)
                        {
                            if (vy > finialMaxY) finialMaxY = vy;
                        }
                    }
                    if (finialMaxY > 10.365f)
                    {
                        foreach (int vi in bVisited)
                        {
                            int o = vi * 3;
                            float vx = outV[o], vy = outV[o + 1], vz = outV[o + 2];
                            if (vx >= 1.14f && vx <= 1.30f && vy > 10.20f && vy <= 10.50f && vz >= 63.70f && vz <= 63.86f)
                                outV[o + 1] = vy - 0.048f;
                        }
                    }
                }

                if (matIndex.TryGetValue("valet_coat_navy", out int coatIdx))
                {
                    var cTris = subTris[coatIdx];
                    var cVisited = new HashSet<int>();
                    float coatMaxAbsDz = 0f;
                    for (int i = 0; i < cTris.Count; i++)
                    {
                        int vi = cTris[i];
                        if (!cVisited.Add(vi)) continue;
                        int o = vi * 3;
                        float vx = outV[o], vy = outV[o + 1], vz = outV[o + 2];
                        if (vx >= 0.88f && vx <= 1.56f && vy >= 9.75f && vy <= 10.36f && vz >= 63.50f && vz <= 64.06f)
                        {
                            float adz = Math.Abs(vz - 63.78f);
                            if (adz > coatMaxAbsDz) coatMaxAbsDz = adz;
                        }
                    }
                    if (coatMaxAbsDz > 0.145f)
                    {
                        foreach (int vi in cVisited)
                        {
                            int o = vi * 3;
                            float vx = outV[o], vy = outV[o + 1], vz = outV[o + 2];
                            if (vx >= 0.88f && vx <= 1.56f && vy >= 9.75f && vy <= 10.36f && vz >= 63.50f && vz <= 64.06f)
                                outV[o + 2] = 63.78f + (vz - 63.78f) * 0.48f;
                        }
                        if (matIndex.TryGetValue("glove_white", out int glvIdx))
                        {
                            var gTris = subTris[glvIdx];
                            var gVisited = new HashSet<int>();
                            for (int i = 0; i < gTris.Count; i++)
                            {
                                int vi = gTris[i];
                                if (!gVisited.Add(vi)) continue;
                                int o = vi * 3;
                                float vx = outV[o], vy = outV[o + 1], vz = outV[o + 2];
                                if (vx >= 1.05f && vx <= 1.42f && vy >= 9.40f && vy <= 10.35f && vz >= 63.55f && vz <= 63.85f)
                                    outV[o + 2] = vz - (vy > 9.90f ? 0.025f : 0.035f);
                            }
                        }
                    }
                }
            }

            // Auto-skipped runtime guard (Market Square Bench Newspaper): older reddington_market.obj exports placed
            // the open broadsheet & cream under-sheets at Y=0.706 with -2 deg pitch, causing the top spine valley
            // (Y=0.7042) to submerge into the Y=0.7153 Stone Bench slab. Level the pitch to 0 deg and lift +10mm
            // to Y=0.716 (skipped automatically once re-exported from build_reddington.py).
            if (isMarket && matIndex.TryGetValue("art_newspaper", out int npIdx))
            {
                var npTris = subTris[npIdx];
                float npMinY = float.MaxValue;
                var npVisited = new HashSet<int>();
                for (int i = 0; i < npTris.Count; i++)
                {
                    int vi = npTris[i];
                    if (!npVisited.Add(vi)) continue;
                    float vy = outV[vi * 3 + 1];
                    if (vy < npMinY) npMinY = vy;
                }
                if (npMinY < 0.716f)
                {
                    const double px = 2.56775;
                    const double py = 0.706;
                    const double pz = -1.03964;
                    double yaw = -150.0 * Math.PI / 180.0;
                    double ca = Math.Cos(yaw), sa = Math.Sin(yaw);
                    double ang = 2.0 * Math.PI / 180.0;
                    double c2 = Math.Cos(ang), s2 = Math.Sin(ang);

                    void UnpitchAndLift(int vi)
                    {
                        int o = vi * 3;
                        double dx = outV[o] - px;
                        double dy = outV[o + 1] - py;
                        double dz = outV[o + 2] - pz;
                        double lx = ca * dx + sa * dz;
                        double ly = -sa * dx + ca * dz;
                        double lyU = ly * c2 - dy * s2;
                        double lzU = ly * s2 + dy * c2;
                        outV[o]     = (float)(px + ca * lx - sa * lyU);
                        outV[o + 1] = (float)(py + 0.010 + lzU);
                        outV[o + 2] = (float)(pz + sa * lx + ca * lyU);

                        double ndx = outN[o], ndy = outN[o + 1], ndz = outN[o + 2];
                        double nlx = ca * ndx + sa * ndz;
                        double nly = -sa * ndx + ca * ndz;
                        double nlyU = nly * c2 - ndy * s2;
                        double nlzU = nly * s2 + ndy * c2;
                        outN[o]     = (float)(ca * nlx - sa * nlyU);
                        outN[o + 1] = (float)nlzU;
                        outN[o + 2] = (float)(sa * nlx + ca * nlyU);
                    }

                    foreach (int vi in npVisited)
                        UnpitchAndLift(vi);

                    if (matIndex.TryGetValue("fabric_cream", out int fcIdx))
                    {
                        var fcTris = subTris[fcIdx];
                        var fcVisited = new HashSet<int>();
                        for (int i = 0; i < fcTris.Count; i++)
                        {
                            int vi = fcTris[i];
                            if (!fcVisited.Add(vi)) continue;
                            int o = vi * 3;
                            float vx = outV[o], vy = outV[o + 1], vz = outV[o + 2];
                            if (vx >= 2.0f && vx <= 3.2f && vy >= 0.65f && vy <= 0.80f && vz >= -1.6f && vz <= -0.4f)
                                UnpitchAndLift(vi);
                        }
                    }
                }
            }

            var mainVerts = outV.ToArray();
            var mainNormals = outN.ToArray();
            var mainSubTris = new int[subTris.Count][];
            for (int s = 0; s < subTris.Count; s++)
                mainSubTris[s] = subTris[s].ToArray();

            float[] hullVerts = null;
            int[] hullTris = null;

            if (hullThickness > 0.0005f && vCount > 0)
            {
                MeshAssetService.BuildSmoothInvertedHullPureBcl(
                    mainVerts, mainNormals, mainSubTris, matNames,
                    hullThickness, m => SkipOutlineMaterials.Contains(m),
                    out hullVerts, out hullTris, positionQuantScale: 400f);
            }

            return new RawPartMesh
            {
                PartName = partName,
                Verts = mainVerts,
                Normals = mainNormals,
                Uv1 = outU1.ToArray(),
                Uv2 = outU2.ToArray(),
                SubTris = mainSubTris,
                MatNames = matNames,
                HullVerts = hullVerts,
                HullTris = hullTris
            };
        }

        private readonly struct BackdropSkirtSpec
        {
            public readonly float Hx, Hz, HalfW, HalfD, YLo, YHi, CosY, SinY;
            public BackdropSkirtSpec(float hx, float hz, float halfW, float halfD, float yLo, float yHi, float yawRad)
            {
                Hx = hx; Hz = hz; HalfW = halfW; HalfD = halfD; YLo = yLo; YHi = yHi;
                CosY = (float)Math.Cos(yawRad);
                SinY = (float)Math.Sin(yawRad);
            }
        }

        private static readonly BackdropSkirtSpec[] BackdropSkirtFixes =
        {
            new BackdropSkirtSpec(-22.20f,  +7.20f, 2.90f, 2.70f, -8.50f, -0.30f,  8.0f * (float)Math.PI / 180.0f),
            new BackdropSkirtSpec(-15.85f, +10.35f, 2.10f, 2.20f, -8.75f, +0.25f, -0.06f),
            new BackdropSkirtSpec(-19.60f, +19.20f, 3.00f, 2.70f, -8.40f, +0.60f, +0.08f),
            new BackdropSkirtSpec(-39.50f, +46.00f, 3.20f, 2.70f, -5.00f, +4.00f, -0.14f),
            new BackdropSkirtSpec(-40.20f, +56.00f, 3.10f, 2.70f, -4.20f, +4.80f, +0.10f),
            new BackdropSkirtSpec(+16.40f,  +1.80f, 3.00f, 2.60f, -9.90f, -0.90f, +0.04f),
            new BackdropSkirtSpec(+16.80f, +25.50f, 3.00f, 2.60f, -7.50f, +1.50f, +0.14f),
            new BackdropSkirtSpec(+13.80f, +34.80f, 2.80f, 2.50f, -6.90f, +2.10f, -0.10f),
            new BackdropSkirtSpec(+14.80f, +57.40f, 3.00f, 2.60f, -5.40f, +3.60f, +0.10f),
            new BackdropSkirtSpec(+11.20f, +65.20f, 3.00f, 2.60f, -4.20f, +4.80f, -0.08f),
        };

        private static void TryRotateBackdropSkirtVertex(ref float vx, float vy, ref float vz, ref float nx, ref float nz)
        {
            for (int i = 0; i < BackdropSkirtFixes.Length; i++)
            {
                var s = BackdropSkirtFixes[i];
                float dx = vx - s.Hx;
                float dz = vz - s.Hz;
                if (Math.Abs(Math.Abs(dx) - s.HalfW) < 0.02f &&
                    Math.Abs(Math.Abs(dz) - s.HalfD) < 0.02f &&
                    (Math.Abs(vy - s.YLo) < 0.05f || Math.Abs(vy - s.YHi) < 0.05f))
                {
                    vx = s.Hx + (dx * s.CosY - dz * s.SinY);
                    vz = s.Hz + (dx * s.SinY + dz * s.CosY);
                    float rnx = nx * s.CosY - nz * s.SinY;
                    float rnz = nx * s.SinY + nz * s.CosY;
                    nx = rnx;
                    nz = rnz;
                    return;
                }
            }
        }

        private static readonly float[] PressLaneStepBounds =
        {
            7.85f, 8.41f, 8.97f, 9.53f, 10.09f, 10.65f, 11.21f,
            13.31f, 13.87f, 14.43f, 14.99f, 15.55f, 16.11f, 16.67f,
            18.87f, 19.43f, 19.99f, 20.55f, 21.11f, 21.67f, 22.23f,
        };

        private static void TryFixPressLaneZFightingVertex(int kind, ref float vx, ref float vy, float vz)
        {
            if (kind == 1)
            {
                // Press Lane steps (stone_cobble_lt): trim +0.03m east overshoot on step 6 of each flight
                if (vz < -5.62f || vz > -2.08f) return;
                if (vx > 11.21f && vx < 11.26f) vx = 11.21f;
                else if (vx > 16.67f && vx < 16.72f) vx = 16.67f;
                else if (vx > 22.23f && vx < 22.28f) vx = 22.23f;
                return;
            }
            if (kind == 2)
            {
                // Press Lane landings & Ruffington Press loading court (stone_cobble)
                if (vz >= -5.62f && vz <= -2.08f)
                {
                    if (vx > 11.14f && vx < 11.21f) vx = 11.21f;
                    else if (vx > 16.60f && vx < 16.67f) vx = 16.67f;
                    else if (vx >= 22.16f && vx <= 26.50f && vy > -3.605f && vy < -3.595f) vy = -3.615f;
                }
                if (vx > 21.48f && vx < 21.52f && vz >= -10.85f && vz <= 2.85f && vy >= -8.55f && vy <= -3.55f)
                    vx = 22.23f;
                return;
            }
            // Press Lane stepped parapets & coping (stone_ashlar / stone_dark): snap +/-0.02m X overshoots flush to step bounds
            if (vx < 7.80f || vx > 22.28f) return;
            if (!((vz >= -6.05f && vz <= -5.49f) || (vz >= -2.21f && vz <= -1.65f))) return;
            for (int i = 0; i < PressLaneStepBounds.Length; i++)
            {
                float b = PressLaneStepBounds[i];
                float adx = Math.Abs(vx - b);
                if (adx > 0.016f && adx < 0.024f)
                {
                    vx = b;
                    return;
                }
            }
        }

        private static void ParseFaceCorner(string tok, out int vi, out int ti, out int ni)
        {
            vi = 0; ti = 0; ni = 0;
            int s1 = tok.IndexOf('/');
            if (s1 < 0)
            {
                int.TryParse(tok, NumberStyles.Integer, CultureInfo.InvariantCulture, out vi);
                return;
            }
            int.TryParse(tok.Substring(0, s1), NumberStyles.Integer, CultureInfo.InvariantCulture, out vi);
            int s2 = tok.IndexOf('/', s1 + 1);
            if (s2 < 0)
            {
                int.TryParse(tok.Substring(s1 + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out ti);
                return;
            }
            if (s2 > s1 + 1)
                int.TryParse(tok.Substring(s1 + 1, s2 - s1 - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out ti);
            if (s2 + 1 < tok.Length)
                int.TryParse(tok.Substring(s2 + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out ni);
        }

        private static float GetDistantLandmarkUvScale(string matName)
        {
            if (string.IsNullOrEmpty(matName)) return 1f;
            if (string.Equals(matName, "botanical_glass_far", StringComparison.OrdinalIgnoreCase)) return 0.24f;
            if (string.Equals(matName, "castle_roof_slate", StringComparison.OrdinalIgnoreCase)) return 0.34f;
            if (string.Equals(matName, "castle_stone", StringComparison.OrdinalIgnoreCase)) return 0.36f;
            if (string.Equals(matName, "castle_tower_stone", StringComparison.OrdinalIgnoreCase)) return 0.36f;
            if (string.Equals(matName, "distant_manor_wall", StringComparison.OrdinalIgnoreCase)) return 0.38f;
            if (string.Equals(matName, "stone_ashlar", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "stone_dark", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "stone_moss", StringComparison.OrdinalIgnoreCase)) return 0.42f;
            if (string.Equals(matName, "cliff_rock", StringComparison.OrdinalIgnoreCase)) return 0.55f;
            return 1f;
        }

        private static float ParseF(string s)
        {
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : 0f;
        }

        private static RawPartMesh ParseBpc2BodyPureBcl(Stream stream, string partName)
        {
            using (var br = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                uint matCount = br.ReadUInt32();
                if (matCount == 0 || matCount > 64) return null;

                var groups = new List<string>((int)matCount);
                var rawBufs = new byte[matCount][];
                var vertCounts = new int[matCount];
                int totalVerts = 0;

                for (int m = 0; m < matCount; m++)
                {
                    ushort nameLen = br.ReadUInt16();
                    string mn = System.Text.Encoding.UTF8.GetString(br.ReadBytes(nameLen));
                    uint vc = br.ReadUInt32();
                    byte[] data = br.ReadBytes((int)vc * 56);
                    groups.Add(mn);
                    vertCounts[m] = (int)vc;
                    rawBufs[m] = data;
                    totalVerts += (int)vc;
                }

                var verts = new float[totalVerts * 3];
                var norms = new float[totalVerts * 3];
                var uv1 = new float[totalVerts * 2];
                var uv2 = new float[totalVerts * 2];
                var uv3 = new float[totalVerts * 2];
                var uv4 = new float[totalVerts * 2];
                var subTris = new int[matCount][];

                int vCursor = 0;
                for (int m = 0; m < matCount; m++)
                {
                    int vc = vertCounts[m];
                    byte[] buf = rawBufs[m];
                    var tris = new int[vc];
                    for (int i = 0; i < vc; i++)
                    {
                        int off = i * 56;
                        int vi = vCursor + i;
                        int o3 = vi * 3;
                        int o2 = vi * 2;
                        verts[o3]     = BitConverter.ToSingle(buf, off + 0);
                        verts[o3 + 1] = BitConverter.ToSingle(buf, off + 4);
                        verts[o3 + 2] = BitConverter.ToSingle(buf, off + 8);
                        norms[o3]     = BitConverter.ToSingle(buf, off + 12);
                        norms[o3 + 1] = BitConverter.ToSingle(buf, off + 16);
                        norms[o3 + 2] = BitConverter.ToSingle(buf, off + 20);
                        uv1[o2]       = BitConverter.ToSingle(buf, off + 24);
                        uv1[o2 + 1]   = BitConverter.ToSingle(buf, off + 28);
                        uv2[o2]       = BitConverter.ToSingle(buf, off + 32);
                        uv2[o2 + 1]   = BitConverter.ToSingle(buf, off + 36);
                        uv3[o2]       = BitConverter.ToSingle(buf, off + 40);
                        uv3[o2 + 1]   = BitConverter.ToSingle(buf, off + 44);
                        uv4[o2]       = BitConverter.ToSingle(buf, off + 48);
                        uv4[o2 + 1]   = BitConverter.ToSingle(buf, off + 52);
                        tris[i] = vi;
                    }
                    subTris[m] = tris;
                    vCursor += vc;
                }

                return new RawPartMesh
                {
                    PartName = partName,
                    Verts = verts,
                    Normals = norms,
                    Uv1 = uv1,
                    Uv2 = uv2,
                    Uv3 = uv3,
                    Uv4 = uv4,
                    MatNames = groups,
                    SubTris = subTris
                };
            }
        }

        private static UploadedPartMesh UploadPartMesh(RawPartMesh raw)
        {
            if (raw == null || raw.Verts == null || raw.Verts.Length == 0) return null;
            var uploaded = MeshAssetService.UploadToUnity(raw.PartName, new RawMeshPayload
            {
                Name = raw.PartName,
                Verts = raw.Verts,
                Normals = raw.Normals,
                Uv1 = raw.Uv1,
                Uv2 = raw.Uv2,
                SubTris = raw.SubTris,
                Groups = raw.MatNames,
                HullVerts = raw.HullVerts,
                HullTris = raw.HullTris
            });
            if (uploaded == null) return null;

            if (uploaded.MainMesh != null)
            {
                int vCount = raw.Verts.Length / 3;
                if (raw.Uv3 != null && raw.Uv3.Length >= vCount * 2)
                {
                    var u3 = new Vector2[vCount];
                    for (int i = 0; i < vCount; i++)
                        u3[i] = new Vector2(raw.Uv3[i * 2], raw.Uv3[i * 2 + 1]);
                    uploaded.MainMesh.uv3 = u3;
                }
                if (raw.Uv4 != null && raw.Uv4.Length >= vCount * 2)
                {
                    var u4 = new Vector2[vCount];
                    for (int i = 0; i < vCount; i++)
                        u4[i] = new Vector2(raw.Uv4[i * 2], raw.Uv4[i * 2 + 1]);
                    uploaded.MainMesh.uv4 = u4;
                }
            }

            return new UploadedPartMesh { PartName = raw.PartName, MainMesh = uploaded.MainMesh, HullMesh = uploaded.HullMesh, MatNames = raw.MatNames };
        }

        private static GameObject SpawnPartGameObject(UploadedPartMesh up, Transform parent, Material masterMat)
        {
            var go = new GameObject(up.PartName);
            go.transform.SetParent(parent, false);

            var meshGo = new GameObject("Mesh");
            meshGo.transform.SetParent(go.transform, false);
            meshGo.AddComponent<MeshFilter>().sharedMesh = up.MainMesh;

            var mats = new Material[up.MatNames.Count];
            for (int i = 0; i < up.MatNames.Count; i++)
                mats[i] = GetOrCreateReddingtonMaterial(up.MatNames[i], masterMat);
            var mainMr = meshGo.AddComponent<MeshRenderer>();
            mainMr.sharedMaterials = mats;

            // Route distant 3D landmarks onto vanilla Light Layer 1 (Layer 11, no shadows) — exact Belvedere Reddington recipe!
            if (string.Equals(up.PartName, "reddington_landmarks", StringComparison.OrdinalIgnoreCase))
            {
                const int distantLightLayer = 11;
                go.layer = distantLightLayer;
                meshGo.layer = distantLightLayer;
                mainMr.shadowCastingMode = ShadowCastingMode.Off;
                mainMr.receiveShadows = false;
            }

            if (up.HullMesh != null && _outlineMat != null)
            {
                var outGo = new GameObject("OUT");
                outGo.transform.SetParent(go.transform, false);
                outGo.AddComponent<MeshFilter>().sharedMesh = up.HullMesh;
                var mr = outGo.AddComponent<MeshRenderer>();
                mr.sharedMaterial = _outlineMat;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;
            }

            return go;
        }

        private static Material GetOrCreateReddingtonMaterial(string matName, Material master)
        {
            if (_matCache.TryGetValue(matName, out var cached) && cached != null)
                return cached;

            MtlDef def = (_parsedMtls != null && _parsedMtls.TryGetValue(matName, out var found)) ? found : new MtlDef();

            Material mat;
            // 1. Crystal snowglobe glass FIRST (native translucent vanilla Glass - Subtle so miniature pines show cleanly with zero white blowout!)
            if (string.Equals(matName, "snowglobe_glass", StringComparison.OrdinalIgnoreCase))
            {
                EnsureValetVanillaMaterialCache();
                Material glassTpl = null;
                if (!_vanillaMatCache.TryGetValue("Glass - Subtle", out glassTpl) || glassTpl == null)
                    _vanillaMatCache.TryGetValue("Glass - Frames", out glassTpl);
                if (glassTpl != null)
                {
                    mat = new Material(glassTpl) { name = "CotR_Red_" + matName, hideFlags = HideFlags.DontUnloadUnusedAsset };
                    if (mat.HasProperty("_Color")) mat.SetColor("_Color", new Color(0.76f, 0.86f, 0.94f, 0.22f));
                    if (mat.HasProperty("_OpacityDirt")) mat.SetFloat("_OpacityDirt", 0.05f);
                    if (mat.HasProperty("_OpacityHashes")) mat.SetFloat("_OpacityHashes", 0f);
                    if (mat.HasProperty("_SpecularOpacity")) mat.SetFloat("_SpecularOpacity", 0.16f);
                }
                else
                {
                    var sh = Shader.Find("Sprites/Default") ?? Shader.Find("Standard");
                    mat = new Material(sh) { name = "CotR_Red_" + matName, hideFlags = HideFlags.DontUnloadUnusedAsset };
                    mat.color = new Color(0.72f, 0.84f, 0.92f, 0.24f);
                }
            }
            // 1a. Gleaming warm Bequest gold (Gift Shop chalices, necklaces, spyglass, clocks, sign raindrops & balance scale — NEVER flat neon Unlit!)
            else if (string.Equals(matName, "brass_raindrop", StringComparison.OrdinalIgnoreCase) && master != null)
            {
                mat = new Material(master) { name = "CotR_Red_" + matName, hideFlags = HideFlags.DontUnloadUnusedAsset };
                if (mat.HasProperty("_ColorTex")) mat.SetTexture("_ColorTex", MakeSolidTexture(new Color(0.78f, 0.58f, 0.22f, 1f)));
                if (mat.HasProperty("_RampOffset")) mat.SetFloat("_RampOffset", 0f);
                if (mat.HasProperty("_RampContrast")) mat.SetFloat("_RampContrast", 5.4f);
                if (mat.HasProperty("_OpacityHashes")) mat.SetFloat("_OpacityHashes", 0f);
                if (mat.HasProperty("_OpacityDirt")) mat.SetFloat("_OpacityDirt", 0.08f);
                RegisterWeatherSpecular(mat, drySpec: 0.045f, rainSpec: 0.072f);
            }
            // 1b. Pitch-black fog-immune subterranean void cap (Mainway Station Bazaar far end — zero grey fog washout!)
            else if (string.Equals(matName, "bazaar_void_black", StringComparison.OrdinalIgnoreCase))
            {
                var sh = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Color") ?? Shader.Find("Standard");
                mat = new Material(sh) { name = "CotR_Red_" + matName, hideFlags = HideFlags.DontUnloadUnusedAsset };
                mat.color = new Color(0.008f, 0.008f, 0.012f, 1.0f);
                mat.renderQueue = 2000;
            }
            // 1c. Translucent steam wisps (before emissive check!)
            else if (def.Alpha < 0.95f || string.Equals(matName, "steam_wisp", StringComparison.OrdinalIgnoreCase))
            {
                var sh = Shader.Find("Sprites/Default") ?? Shader.Find("Standard");
                mat = new Material(sh) { name = "CotR_Red_" + matName, hideFlags = HideFlags.DontUnloadUnusedAsset };
                mat.color = new Color(0.50f, 0.54f, 0.60f, 0.16f);
            }
            // 1c. Laboratory-inspired Synka Co. cyan-teal frosted industrial clerestory glass (before solid Emissive!)
            else if (string.Equals(matName, "lab_glass", StringComparison.OrdinalIgnoreCase))
            {
                var labTex = LoadEmbeddedReddingtonTexture("tex_red_lab_glass.png", repeat: true);
                var sh = Shader.Find("Unlit/Texture") ?? Shader.Find("Unlit/Color") ?? Shader.Find("Standard");
                mat = new Material(sh) { name = "CotR_Red_" + matName, hideFlags = HideFlags.DontUnloadUnusedAsset };
                if (labTex != null) mat.mainTexture = labTex;
                else mat.color = new Color(0.32f, 0.56f, 0.62f, 1f);
            }
            // 1d. Distant 3D landmark candlelit windows (fogged Unlit/Color — subtle warm cozy pinpricks, zero bloom!)
            else if (string.Equals(matName, "distant_window_glow", StringComparison.OrdinalIgnoreCase))
            {
                var sh = Shader.Find("Unlit/Color") ?? Shader.Find("Standard");
                mat = new Material(sh) { name = "CotR_Red_" + matName, hideFlags = HideFlags.DontUnloadUnusedAsset };
                mat.color = new Color(0.56f, 0.40f, 0.20f, 1f);
            }
            // 1e. Distant 3D Botanical Gardens Victorian glass vaults (textured alpine-conservatory glass + iron mullions, zero neon bloom!)
            else if (string.Equals(matName, "botanical_glass_far", StringComparison.OrdinalIgnoreCase) && master != null)
            {
                var bgGlassTex = LoadEmbeddedReddingtonTexture("tex_red_botanical_glass_far.png", repeat: true);
                if (bgGlassTex != null)
                {
                    bgGlassTex.anisoLevel = 8;
                    bgGlassTex.mipMapBias = -1.25f;
                }
                mat = new Material(master) { name = "CotR_Red_" + matName, hideFlags = HideFlags.DontUnloadUnusedAsset };
                if (mat.HasProperty("_ColorTex")) mat.SetTexture("_ColorTex", bgGlassTex != null ? bgGlassTex : MakeSolidTexture(new Color(0.28f, 0.44f, 0.54f, 1f)));
                if (mat.HasProperty("_Color")) mat.SetColor("_Color", new Color(0.86f, 0.92f, 0.96f, 1f));
                if (mat.HasProperty("_RampOffset")) mat.SetFloat("_RampOffset", 0f);
                if (mat.HasProperty("_RampContrast")) mat.SetFloat("_RampContrast", 3.0f);
                if (mat.HasProperty("_OpacityHashes")) mat.SetFloat("_OpacityHashes", 0f);
                if (mat.HasProperty("_OpacityDirt")) mat.SetFloat("_OpacityDirt", 0.06f);
                RegisterWeatherSpecular(mat, drySpec: 0.0f, rainSpec: 0.012f);
            }
            // 1f. Distant 3D foothill ridges (calm matte hazy sage-teal matching vanilla Belvedere `mountains` — slightly deeper than skybox peaks!)
            else if (string.Equals(matName, "mountain_foothill", StringComparison.OrdinalIgnoreCase) && master != null)
            {
                mat = new Material(master) { name = "CotR_Red_" + matName, hideFlags = HideFlags.DontUnloadUnusedAsset };
                if (mat.HasProperty("_ColorTex")) mat.SetTexture("_ColorTex", MakeSolidTexture(new Color(0.12f, 0.19f, 0.20f, 1f)));
                if (mat.HasProperty("_Color")) mat.SetColor("_Color", new Color(0.55f, 0.65f, 0.68f, 1f));
                if (mat.HasProperty("_RampOffset")) mat.SetFloat("_RampOffset", 0f);
                if (mat.HasProperty("_RampContrast")) mat.SetFloat("_RampContrast", 1.2f);
                if (mat.HasProperty("_OpacityHashes")) mat.SetFloat("_OpacityHashes", 0f);
                if (mat.HasProperty("_OpacityDirt")) mat.SetFloat("_OpacityDirt", 0.02f);
                RegisterWeatherSpecular(mat, drySpec: 0.0f, rainSpec: 0.0f);
            }
            // 2. Bloom-safe warm tungsten amber lanterns/bulbs (calibrated warm tungsten amber)
            else if (def.Emissive)
            {
                var sh = Shader.Find("Unlit/Color") ?? Shader.Find("Standard");
                mat = new Material(sh) { name = "CotR_Red_" + matName, hideFlags = HideFlags.DontUnloadUnusedAsset };
                mat.color = new Color(0.74f, 0.50f, 0.22f, 1f);
            }
            // 2b. Cozy painted cottage windows (warm lamp glow + draped curtains, zero neon yellow!)
            else if (string.Equals(matName, "glow_window", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(matName, "glow_valet_win", StringComparison.OrdinalIgnoreCase))
            {
                var winTex = LoadEmbeddedReddingtonTexture("tex_red_window_warm.png", repeat: false);
                var sh = Shader.Find("Unlit/Texture") ?? Shader.Find("Unlit/Color") ?? Shader.Find("Standard");
                mat = new Material(sh) { name = "CotR_Red_" + matName, hideFlags = HideFlags.DontUnloadUnusedAsset };
                if (winTex != null) mat.mainTexture = winTex;
                else mat.color = new Color(0.72f, 0.48f, 0.22f, 1f);
            }
            // 3. Textured artwork (Mt. Holly blueprint, Reddington painting, Broadsheet) & tiled Valet / Outdoor architectural surfaces!
            else if (!string.IsNullOrEmpty(def.TexFile))
            {
                bool isSign = matName.StartsWith("sign_", StringComparison.OrdinalIgnoreCase);
                bool isTiledArch = !isSign && (def.TexFile.StartsWith("tex_valet_", StringComparison.OrdinalIgnoreCase) ||
                                               def.TexFile.StartsWith("tex_red_", StringComparison.OrdinalIgnoreCase));
                bool preferNoRamp = isSign ||
                                    string.Equals(matName, "conservatory_glass", StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(matName, "valet_plaster_cream", StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(matName, "art_foyer_painting", StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(matName, "art_mtholly_blueprint", StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(matName, "art_newspaper", StringComparison.OrdinalIgnoreCase);
                var tex = LoadEmbeddedReddingtonTexture(def.TexFile, repeat: isTiledArch);
                EnsureValetVanillaMaterialCache();
                Material baseMat = (preferNoRamp && _vanillaMatCache.TryGetValue("Bequest_NoRamp", out var nr) && nr != null)
                    ? nr
                    : master;
                if (baseMat != null && tex != null)
                {
                    mat = new Material(baseMat) { name = "CotR_Red_" + matName, hideFlags = HideFlags.DontUnloadUnusedAsset };
                    if (mat.HasProperty("_ColorTex")) mat.SetTexture("_ColorTex", tex);
                    if (mat.HasProperty("_RampOffset")) mat.SetFloat("_RampOffset", 0f);
                    if (mat.HasProperty("_OpacityHashes")) mat.SetFloat("_OpacityHashes", 0f);
                    if (string.Equals(matName, "mountain_slate", StringComparison.OrdinalIgnoreCase))
                    {
                        // Soft misty pale blue-slate far alpine range behind Reddington (matches Belvedere vista!)
                        if (mat.HasProperty("_Color")) mat.SetColor("_Color", new Color(1.06f, 1.14f, 1.24f, 1f));
                        if (mat.HasProperty("_RampContrast")) mat.SetFloat("_RampContrast", 3.8f);
                        if (mat.HasProperty("_OpacityDirt")) mat.SetFloat("_OpacityDirt", 0.05f);
                    }
                    else if (string.Equals(matName, "mountain_foothill", StringComparison.OrdinalIgnoreCase))
                    {
                        // Deep muted pine-slate 3D foothill ridges behind all 3 distant landmarks (vanilla Belvedere `mountains` parity!)
                        if (mat.HasProperty("_Color")) mat.SetColor("_Color", new Color(0.36f, 0.46f, 0.48f, 1f));
                        if (mat.HasProperty("_RampContrast")) mat.SetFloat("_RampContrast", 2.6f);
                        if (mat.HasProperty("_OpacityDirt")) mat.SetFloat("_OpacityDirt", 0.04f);
                    }
                    else if (string.Equals(matName, "cliff_rock", StringComparison.OrdinalIgnoreCase))
                    {
                        // Weathered columnar alpine slate cliff escarpment beneath Mount Holly Manor (faceted, never pure black!)
                        if (mat.HasProperty("_Color")) mat.SetColor("_Color", new Color(1.22f, 1.26f, 1.32f, 1f));
                        if (mat.HasProperty("_RampContrast")) mat.SetFloat("_RampContrast", 3.2f);
                        if (mat.HasProperty("_OpacityDirt")) mat.SetFloat("_OpacityDirt", 0.05f);
                    }
                    else if (string.Equals(matName, "distant_manor_wall", StringComparison.OrdinalIgnoreCase))
                    {
                        // Calm weathered pale limestone Manor facade (Belvedere value parity — zero bright blowout!)
                        tex.anisoLevel = 8;
                        tex.mipMapBias = -0.85f;
                        if (mat.HasProperty("_Color")) mat.SetColor("_Color", new Color(0.76f, 0.80f, 0.84f, 1f));
                        if (mat.HasProperty("_RampContrast")) mat.SetFloat("_RampContrast", 3.6f);
                        if (mat.HasProperty("_OpacityDirt")) mat.SetFloat("_OpacityDirt", 0.06f);
                    }
                    else if (string.Equals(matName, "valley_meadow_far", StringComparison.OrdinalIgnoreCase))
                    {
                        // Subtle cool aerial-perspective tint across the expansive Southern green valley floor
                        if (mat.HasProperty("_Color")) mat.SetColor("_Color", new Color(0.86f, 0.94f, 0.98f, 1f));
                        if (mat.HasProperty("_RampContrast")) mat.SetFloat("_RampContrast", 5.2f);
                        if (mat.HasProperty("_OpacityDirt")) mat.SetFloat("_OpacityDirt", 0.06f);
                    }
                    else if (string.Equals(matName, "art_newspaper", StringComparison.OrdinalIgnoreCase))
                    {
                        // Soften direct-sun glare on open newsprint so fine serif headlines & Mount Holly engraving read crisply
                        if (mat.HasProperty("_Color")) mat.SetColor("_Color", new Color(0.76f, 0.74f, 0.70f, 1f));
                        if (mat.HasProperty("_OpacityDirt")) mat.SetFloat("_OpacityDirt", 0.02f);
                    }
                    else if (string.Equals(matName, "conservatory_glass", StringComparison.OrdinalIgnoreCase))
                    {
                        // Matte Solarium-inspired warm red & orange painterly conservatory panes (ZERO shine / ZERO unlit bloom!)
                        if (mat.HasProperty("_Color")) mat.SetColor("_Color", new Color(0.96f, 0.94f, 0.92f, 1f));
                        if (mat.HasProperty("_OpacityDirt")) mat.SetFloat("_OpacityDirt", 0.10f);
                    }
                    else if (string.Equals(matName, "castle_tower_stone", StringComparison.OrdinalIgnoreCase))
                    {
                        // Calm aged pale limestone on Featherfall Keep's Donjon & spire (Belvedere atmospheric parity, zero bloom!)
                        tex.anisoLevel = 8;
                        tex.mipMapBias = -1.25f;
                        if (mat.HasProperty("_Color")) mat.SetColor("_Color", new Color(0.72f, 0.74f, 0.76f, 1f));
                        if (mat.HasProperty("_RampContrast")) mat.SetFloat("_RampContrast", 3.8f);
                        if (mat.HasProperty("_OpacityDirt")) mat.SetFloat("_OpacityDirt", 0.06f);
                    }
                    else if (string.Equals(matName, "castle_stone", StringComparison.OrdinalIgnoreCase))
                    {
                        // Hand-inked cool slate-blue fortress masonry on Featherfall Keep & Botanical Mausoleum
                        tex.anisoLevel = 8;
                        tex.mipMapBias = -1.25f;
                        if (mat.HasProperty("_Color")) mat.SetColor("_Color", new Color(0.64f, 0.70f, 0.76f, 1f));
                        if (mat.HasProperty("_RampContrast")) mat.SetFloat("_RampContrast", 3.8f);
                        if (mat.HasProperty("_OpacityDirt")) mat.SetFloat("_OpacityDirt", 0.06f);
                    }
                    else if (string.Equals(matName, "castle_roof_slate", StringComparison.OrdinalIgnoreCase))
                    {
                        // Muted dusty slate-blue conical spires & manor Mansard roofs
                        tex.anisoLevel = 8;
                        tex.mipMapBias = -1.25f;
                        if (mat.HasProperty("_Color")) mat.SetColor("_Color", new Color(0.68f, 0.72f, 0.78f, 1f));
                        if (mat.HasProperty("_RampContrast")) mat.SetFloat("_RampContrast", 4.0f);
                        if (mat.HasProperty("_OpacityDirt")) mat.SetFloat("_OpacityDirt", 0.05f);
                    }
                    else if (string.Equals(matName, "bazaar_stone_mid", StringComparison.OrdinalIgnoreCase))
                    {
                        // Deepening subterranean masonry for Mainway Bazaar Bay 2 (matte cool-charcoal shadow ramp)
                        if (mat.HasProperty("_Color")) mat.SetColor("_Color", new Color(0.42f, 0.40f, 0.43f, 1f));
                        if (mat.HasProperty("_RampColor1")) mat.SetColor("_RampColor1", new Color(0.06f, 0.06f, 0.08f, 1f));
                        if (mat.HasProperty("_OpacityDirt")) mat.SetFloat("_OpacityDirt", 0.16f);
                    }
                    else if (string.Equals(matName, "bazaar_stone_deep", StringComparison.OrdinalIgnoreCase))
                    {
                        // Deep subterranean shadow stonework for Mainway Bazaar Bay 3 & distant counter silhouette
                        if (mat.HasProperty("_Color")) mat.SetColor("_Color", new Color(0.16f, 0.16f, 0.19f, 1f));
                        if (mat.HasProperty("_RampColor1")) mat.SetColor("_RampColor1", new Color(0.02f, 0.02f, 0.03f, 1f));
                        if (mat.HasProperty("_OpacityDirt")) mat.SetFloat("_OpacityDirt", 0.14f);
                    }
                    else if (isSign)
                    {
                        // Gentle twilight readability lift on West-facing landmark signboards without wall-hugging PointLight discs!
                        if (mat.HasProperty("_Color")) mat.SetColor("_Color", new Color(1.36f, 1.30f, 1.22f, 1f));
                        if (mat.HasProperty("_OpacityDirt")) mat.SetFloat("_OpacityDirt", 0.03f);
                    }
                    else
                    {
                        if (mat.HasProperty("_OpacityDirt")) mat.SetFloat("_OpacityDirt", isTiledArch ? 0.14f : 0.03f);
                    }
                    GetReddingtonSpecularProfile(matName, out float drySpec, out float rainSpec);
                    RegisterWeatherSpecular(mat, drySpec, rainSpec);
                }
                else
                {
                    var sh = Shader.Find("Unlit/Texture") ?? Shader.Find("Standard");
                    mat = new Material(sh) { name = "CotR_Red_" + matName, hideFlags = HideFlags.DontUnloadUnusedAsset };
                    if (tex != null) mat.mainTexture = tex;
                }
            }
            // 4. Native Bequest__MasterMaterial using _ColorTex solid swatch (calibrated from Blender linear Kd -> muted Mt. Holly sRGB!)
            else if (master != null)
            {
                mat = new Material(master) { name = "CotR_Red_" + matName, hideFlags = HideFlags.DontUnloadUnusedAsset };
                // Convert Blender linear Kd to perceptual sRGB, then desaturate & darken ~22% for Blue Prince Beautify grading
                Color srgb = new Color(
                    Mathf.LinearToGammaSpace(Mathf.Clamp01(def.R)),
                    Mathf.LinearToGammaSpace(Mathf.Clamp01(def.G)),
                    Mathf.LinearToGammaSpace(Mathf.Clamp01(def.B)),
                    1f);
                Color slate = new Color(0.24f, 0.28f, 0.34f, 1f);
                Color cal = Color.Lerp(srgb, slate, 0.16f) * 0.78f;
                if (string.Equals(matName, "valley_water", StringComparison.OrdinalIgnoreCase))
                    cal = new Color(0.20f, 0.30f, 0.38f, 1f);
                else if (string.Equals(matName, "valley_road", StringComparison.OrdinalIgnoreCase))
                    cal = new Color(0.42f, 0.40f, 0.35f, 1f);
                else if (string.Equals(matName, "distant_manor", StringComparison.OrdinalIgnoreCase))
                    cal = new Color(0.38f, 0.44f, 0.50f, 1f);
                else if (string.Equals(matName, "bazaar_crimson", StringComparison.OrdinalIgnoreCase))
                    cal = new Color(0.68f, 0.15f, 0.12f, 1f);
                else if (string.Equals(matName, "bazaar_crimson_mid", StringComparison.OrdinalIgnoreCase))
                    cal = new Color(0.36f, 0.07f, 0.06f, 1f);
                else if (string.Equals(matName, "bazaar_crimson_deep", StringComparison.OrdinalIgnoreCase))
                    cal = new Color(0.14f, 0.025f, 0.025f, 1f);
                else if (string.Equals(matName, "bazaar_spice_ochre", StringComparison.OrdinalIgnoreCase))
                    cal = new Color(0.76f, 0.42f, 0.14f, 1f);
                else if (string.Equals(matName, "bazaar_spice_terracotta", StringComparison.OrdinalIgnoreCase))
                    cal = new Color(0.66f, 0.24f, 0.14f, 1f);
                cal.a = 1f;
                var swatch = MakeSolidTexture(cal);
                if (mat.HasProperty("_ColorTex")) mat.SetTexture("_ColorTex", swatch);
                if (mat.HasProperty("_RampOffset")) mat.SetFloat("_RampOffset", 0f);
                if (mat.HasProperty("_OpacityHashes")) mat.SetFloat("_OpacityHashes", 0f);
                if (string.Equals(matName, "bazaar_crimson", StringComparison.OrdinalIgnoreCase) && mat.HasProperty("_RampColor1"))
                    mat.SetColor("_RampColor1", new Color(0.14f, 0.04f, 0.05f, 1f));
                else if (string.Equals(matName, "bazaar_crimson_mid", StringComparison.OrdinalIgnoreCase) && mat.HasProperty("_RampColor1"))
                    mat.SetColor("_RampColor1", new Color(0.06f, 0.02f, 0.03f, 1f));
                else if (string.Equals(matName, "bazaar_crimson_deep", StringComparison.OrdinalIgnoreCase) && mat.HasProperty("_RampColor1"))
                    mat.SetColor("_RampColor1", new Color(0.02f, 0.01f, 0.015f, 1f));
                if (mat.HasProperty("_OpacityDirt"))
                {
                    bool lowDirt = string.Equals(matName, "valley_water", StringComparison.OrdinalIgnoreCase) ||
                                   string.Equals(matName, "distant_manor", StringComparison.OrdinalIgnoreCase);
                    mat.SetFloat("_OpacityDirt", lowDirt ? 0.02f : 0.14f);
                }
                GetReddingtonSpecularProfile(matName, out float drySpec, out float rainSpec);
                RegisterWeatherSpecular(mat, drySpec, rainSpec);
            }
            else
            {
                var sh = Shader.Find("Standard");
                mat = new Material(sh) { name = "CotR_Red_" + matName, hideFlags = HideFlags.DontUnloadUnusedAsset };
                mat.color = new Color(def.R * 0.85f, def.G * 0.85f, def.B * 0.85f, 1f);
            }

            _matCache[matName] = mat;
            return mat;
        }

        /// <summary>
        /// Calibrates Bequest _SpecularOpacity per Reddington surface for dry/windy visits (matching vanilla
        /// Mt. Holly outdoor matte levels: 0.000 on stone/foliage/plaster, 0.005 on painted wood/trim) vs.
        /// Purple Mora-Jai rainy visits (glistening wet cobblestones, flagstones, slate roofs &amp; damp masonry,
        /// while Hartley's House interiors and distant mountain backdrops remain dry and matte).
        /// </summary>
        private static void GetReddingtonSpecularProfile(string matName, out float drySpec, out float rainSpec)
        {
            if (string.IsNullOrEmpty(matName))
            {
                drySpec = 0.005f;
                rainSpec = 0.028f;
                return;
            }

            // 1. Always-matte distant backdrops & shadows
            if (string.Equals(matName, "mountain_slate", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "mountain_foothill", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "cliff_rock", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "valley_meadow_far", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "valley_road", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "distant_manor", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "distant_manor_wall", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "botanical_glass_far", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "belfry_shadow", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "bazaar_crimson", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "bazaar_crimson_mid", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "bazaar_crimson_deep", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "bazaar_stone_mid", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "bazaar_stone_deep", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "bazaar_spice_ochre", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "bazaar_spice_terracotta", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "bazaar_void_black", StringComparison.OrdinalIgnoreCase))
            {
                drySpec = 0.0f;
                rainSpec = 0.0f;
                return;
            }

            // 2. Hartley's House interior surfaces (stay dry indoors regardless of outdoor rain)
            if (matName.StartsWith("valet_", StringComparison.OrdinalIgnoreCase))
            {
                bool polishedIndoorWood =
                    string.Equals(matName, "valet_wood_floor", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(matName, "valet_walnut_grain", StringComparison.OrdinalIgnoreCase);
                drySpec = polishedIndoorWood ? 0.005f : 0.0f;
                rainSpec = drySpec;
                return;
            }
            if (string.Equals(matName, "art_foyer_painting", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "art_mtholly_blueprint", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "firebox_soot", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "glove_white", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "wax_seal_red", StringComparison.OrdinalIgnoreCase))
            {
                drySpec = 0.0f;
                rainSpec = 0.0f;
                return;
            }

            // 3. Always-glossy water, glass, chrome, copper & car finish (except matte Solarium conservatory_glass!)
            if (string.Equals(matName, "conservatory_glass", StringComparison.OrdinalIgnoreCase))
            {
                drySpec = 0.0f;
                rainSpec = 0.014f;
                return;
            }
            if (string.Equals(matName, "valley_water", StringComparison.OrdinalIgnoreCase))
            {
                drySpec = 0.14f;
                rainSpec = 0.14f;
                return;
            }
            if (matName.IndexOf("car_", StringComparison.OrdinalIgnoreCase) >= 0 ||
                matName.IndexOf("chrome", StringComparison.OrdinalIgnoreCase) >= 0 ||
                matName.IndexOf("glass", StringComparison.OrdinalIgnoreCase) >= 0 ||
                string.Equals(matName, "copper_pipe", StringComparison.OrdinalIgnoreCase))
            {
                drySpec = 0.18f;
                rainSpec = 0.22f;
                return;
            }
            if (string.Equals(matName, "brass_gold", StringComparison.OrdinalIgnoreCase))
            {
                drySpec = 0.030f;
                rainSpec = 0.055f;
                return;
            }
            if (string.Equals(matName, "iron_dark", StringComparison.OrdinalIgnoreCase))
            {
                drySpec = 0.012f;
                rainSpec = 0.048f;
                return;
            }

            // 4. Primary rain-glisten horizontal & sloped stone/slate surfaces (dry matte -> rain-slicked)
            if (matName.StartsWith("stone_cobble", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "flagstone", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "roof_slate", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "roof_slate_dk", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "castle_roof_slate", StringComparison.OrdinalIgnoreCase))
            {
                drySpec = 0.0f;
                rainSpec = 0.055f;
                return;
            }
            if (string.Equals(matName, "stone_mortar", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "roof_ochre", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "roof_ochre_dk", StringComparison.OrdinalIgnoreCase))
            {
                drySpec = 0.0f;
                rainSpec = 0.038f;
                return;
            }

            // 5. Outdoor stone walls, parapets, brick, concrete & terracotta
            if (string.Equals(matName, "stone_ashlar", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "stone_dark", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "stone_moss", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "castle_stone", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "castle_tower_stone", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "terracotta", StringComparison.OrdinalIgnoreCase))
            {
                drySpec = 0.0f;
                rainSpec = 0.032f;
                return;
            }
            if (string.Equals(matName, "brick_press", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "synka_concrete", StringComparison.OrdinalIgnoreCase))
            {
                drySpec = 0.0f;
                rainSpec = 0.024f;
                return;
            }

            // 6. Outdoor European stucco plaster (strictly matte when dry, subtly damp in rain)
            if (matName.StartsWith("plaster_", StringComparison.OrdinalIgnoreCase))
            {
                drySpec = 0.0f;
                rainSpec = 0.016f;
                return;
            }

            // 7. Outdoor grass, garden soil & evergreen foliage (never glossy plastic grass or dirt!)
            if (string.Equals(matName, "garden_soil", StringComparison.OrdinalIgnoreCase))
            {
                drySpec = 0.0f;
                rainSpec = 0.020f;
                return;
            }
            if (string.Equals(matName, "grass_moss", StringComparison.OrdinalIgnoreCase) ||
                matName.StartsWith("pine_", StringComparison.OrdinalIgnoreCase))
            {
                drySpec = 0.0f;
                rainSpec = 0.008f;
                return;
            }

            // 8. Fabrics, awnings, paper, bread & wicker
            if (matName.StartsWith("awning_", StringComparison.OrdinalIgnoreCase))
            {
                drySpec = 0.0f;
                rainSpec = 0.014f;
                return;
            }
            if (matName.StartsWith("fabric_", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "velvet_burgundy", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "art_newspaper", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "bread_crust", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "wood_wicker", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "blueprint_blue", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(matName, "leather_brown", StringComparison.OrdinalIgnoreCase))
            {
                drySpec = 0.0f;
                rainSpec = 0.0f;
                return;
            }

            // 9. Exterior wood, painted shutters, signs & market props (vanilla outdoor 0.005 dry -> damp in rain)
            drySpec = 0.005f;
            rainSpec = 0.028f;
        }

        private static void RegisterWeatherSpecular(Material mat, float drySpec, float rainSpec)
        {
            if (mat == null || !mat.HasProperty("_SpecularOpacity")) return;
            bool isRain = _instance != null && _instance._isRainCached;
            mat.SetFloat("_SpecularOpacity", isRain ? rainSpec : drySpec);
            if (Mathf.Abs(rainSpec - drySpec) > 0.0005f)
                _weatherSpecMaterials.Add(new WeatherSpecularEntry(mat, drySpec, rainSpec));
        }

        private static Texture2D MakeSolidTexture(Color c) => BequestMaterialLibrary.GetSolidTexture(c);

        private static Texture2D LoadEmbeddedReddingtonTexture(string fileName, bool repeat = false, bool mipChain = true) =>
            EmbeddedAssetLoader.LoadTexture(
                Assembly.GetExecutingAssembly(),
                ResPrefixTex + fileName,
                mipChain: mipChain,
                filterMode: FilterMode.Bilinear,
                wrapMode: repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp);

        private static Material FindBequestMasterMaterial() => BequestMaterialLibrary.GetBequestMaster();

        private static void EnsureOutlineMaterial()
        {
            if (_outlineMat != null) return;
            var sh = Shader.Find("Unlit/Color") ?? Shader.Find("Standard");
            _outlineMat = new Material(sh) { name = "CotR_ReddingtonOutline", hideFlags = HideFlags.DontUnloadUnusedAsset };
            _outlineMat.color = new Color(0.055f, 0.065f, 0.085f, 1f);
        }
    }
}
