using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using BluePrinceExpansion.Chess;
using BluePrinceExpansion.Orindia;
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
        // Exact Vanilla Garage Car Cloner + Daily Non-Persisted Scratches
        // ====================================================================

        private void IncrementCarScratches()
        {
            if (CarScratchesToday < 2)
                CarScratchesToday++;

            if (_reddingtonCarRoot != null)
                RebuildScratchDecals(ref _reddingtonCarScratchRoot, _reddingtonCarRoot.transform, isGarageLocal: false);

            if (_lastGarageRoom == null)
                _lastGarageRoom = FindActiveGarageRoom();
            if (_lastGarageRoom != null)
                ApplyScratchesToGarageCar(_lastGarageRoom);
        }

        private void ApplyScratchesToGarageCar(Transform garageRoom)
        {
            if (garageRoom == null) return;
            var carColTf = garageRoom.Find("_COLLIDERS/Car Collider");
            if (carColTf == null) return;
            RebuildScratchDecals(ref _garageScratchRoot, carColTf, isGarageLocal: true);
        }

        private void EnsureReddingtonCarSpawned()
        {
            if (_zoneRoot == null) return;

            if (_reddingtonCarRoot == null)
            {
                _reddingtonCarRoot = new GameObject("Reddington_VanillaGarageCar");
                _reddingtonCarRoot.transform.SetParent(_zoneRoot.transform, false);
                _reddingtonCarRoot.transform.localPosition = LocalCarParkPos;
                _reddingtonCarRoot.transform.localRotation = Quaternion.Euler(0f, CarParkYawDeg, 0f);

                SpawnExactVanillaGarageCarMesh(_reddingtonCarRoot.transform);

                // Dedicated Layer 10 clickable collider covering the car for driving back to Garage
                var clickGo = new GameObject(TagReddingtonCar);
                clickGo.layer = 10;
                clickGo.transform.SetParent(_reddingtonCarRoot.transform, false);
                clickGo.transform.localPosition = new Vector3(0f, 1.05f, 0f);
                var bc = clickGo.AddComponent<BoxCollider>();
                bc.size = new Vector3(2.25f, 2.15f, 4.55f);
                bc.isTrigger = false;
            }

            _reddingtonCarRoot.SetActive(true);
            RebuildScratchDecals(ref _reddingtonCarScratchRoot, _reddingtonCarRoot.transform, isGarageLocal: false);
        }

        private static RawPartMesh BuildVanillaGarageCarFromLiveAssets()
        {
            try
            {
                // Locate vanilla Garage Room Prefab (via Room Engines) or an active placed Garage
                Transform garageTf = null;
                var engines = GameObject.Find("/__SYSTEM/The Room Engines");
                var garEngine = engines != null ? engines.transform.Find("GARAGE") : null;
                var fsm = garEngine != null ? garEngine.GetComponent<PlayMakerFSM>() : null;
                var prefabGo = fsm?.FsmVariables?.FindFsmGameObject("Room Prefab")?.Value;
                if (prefabGo != null)
                    garageTf = prefabGo.transform;
                if (garageTf == null)
                    garageTf = FindActiveGarageRoom();
                if (garageTf == null)
                {
                    ExpansionCore.Log.Warning("[Reddington] Could not locate vanilla Garage prefab for runtime car clone.");
                    return null;
                }

                var carColTf = garageTf.Find("_COLLIDERS/Car Collider");
                if (carColTf == null)
                {
                    ExpansionCore.Log.Warning("[Reddington] Garage prefab missing '_COLLIDERS/Car Collider'.");
                    return null;
                }

                Matrix4x4 garToCol = carColTf.worldToLocalMatrix;
                Vector3 colScale = carColTf.localScale;
                float sx = colScale.x, sy = colScale.y, sz = colScale.z;

                var provider = BluePrinceFramework.Assets.VanillaMeshProvider.Instance;
                var buckets = new Dictionary<string, List<float>>(8, StringComparer.OrdinalIgnoreCase);
                var matOrder = new List<string>(8);

                void AddMeshPart(Mesh mesh, Transform partTf, string[] mats, bool clipToCarAabb)
                {
                    if (mesh == null || partTf == null) return;
                    var mg = provider.GetManagedMesh(mesh, includeUv34: true);
                    if (mg == null || mg.Verts == null || mg.Verts.Length == 0) return;

                    Matrix4x4 toCol = garToCol * partTf.localToWorldMatrix;
                    int vc = mg.Verts.Length;
                    var pts = new Vector3[vc];
                    var nrms = new Vector3[vc];
                    for (int i = 0; i < vc; i++)
                    {
                        pts[i] = toCol.MultiplyPoint3x4(mg.Verts[i]);
                        var rn = toCol.MultiplyVector(mg.Normals[i]);
                        float ln = rn.magnitude;
                        nrms[i] = ln > 1e-6f ? (rn / ln) : Vector3.up;
                    }

                    const float minX = -0.94f, maxX = 0.90f;
                    const float minY = 0.018f, maxY = 2.15f;
                    const float minZ = -2.35f, maxZ = 2.05f;

                    for (int sIdx = 0; sIdx < mg.SubTris.Length; sIdx++)
                    {
                        var tris = mg.SubTris[sIdx];
                        if (tris == null || tris.Length < 3) continue;
                        string mname = (mats != null && sIdx < mats.Length && !string.IsNullOrEmpty(mats[sIdx]))
                            ? mats[sIdx]
                            : "Bequest__MasterMaterial";
                        if (!buckets.TryGetValue(mname, out var buf))
                        {
                            buf = new List<float>(4096);
                            buckets[mname] = buf;
                            matOrder.Add(mname);
                        }

                        for (int t = 0; t + 2 < tris.Length; t += 3)
                        {
                            int i0 = tris[t], i1 = tris[t + 1], i2 = tris[t + 2];
                            var p0 = pts[i0]; var p1 = pts[i1]; var p2 = pts[i2];
                            if (clipToCarAabb)
                            {
                                float cxT = (p0.x + p1.x + p2.x) / 3f;
                                float cyT = (p0.y + p1.y + p2.y) / 3f;
                                float czT = (p0.z + p1.z + p2.z) / 3f;
                                if (cxT < minX || cxT > maxX || cyT < minY || cyT > maxY || czT < minZ || czT > maxZ)
                                    continue;
                            }

                            EmitCarCorner(buf, p0, nrms[i0], mg.Uv0[i0], mg.Uv1[i0], mg.Uv2[i0], mg.Uv3[i0], sx, sy, sz);
                            EmitCarCorner(buf, p1, nrms[i1], mg.Uv0[i1], mg.Uv1[i1], mg.Uv2[i1], mg.Uv3[i1], sx, sy, sz);
                            EmitCarCorner(buf, p2, nrms[i2], mg.Uv0[i2], mg.Uv1[i2], mg.Uv2[i2], mg.Uv3[i2], sx, sy, sz);
                        }
                    }
                }

                string[] ReadMatNames(Transform tf)
                {
                    if (tf == null) return Array.Empty<string>();
                    var r = tf.GetComponent<Renderer>();
                    if (r == null) return Array.Empty<string>();
                    var sm = r.sharedMaterials;
                    if (sm == null || sm.Length == 0) return Array.Empty<string>();
                    var names = new string[sm.Length];
                    for (int i = 0; i < sm.Length; i++)
                    {
                        string n = sm[i] != null ? (sm[i].name ?? "") : "Bequest__MasterMaterial";
                        int instIdx = n.IndexOf(" (Instance)", StringComparison.Ordinal);
                        if (instIdx > 0) n = n.Substring(0, instIdx);
                        names[i] = n;
                    }
                    return names;
                }

                // 1. Slice the 3 Garage combined meshes inside Car Collider AABB
                var combinedSpecs = new (string RelPath, string MeshName)[]
                {
                    ("_CULLABLE/Baked/Layer 1/_Combined Mesh [Layer 1 - Cast Recieve]", "Layer 1 - Cast Recieve [SMC Asset]"),
                    ("_CULLABLE/Baked/Layer 1/_Combined Mesh [Layer 1 - No Shadows]",   "Layer 1 - No Shadows [SMC Asset]"),
                    ("_CULLABLE/Baked/NO LIGHTS/_Combined Mesh [NO LIGHT A]",           "NO LIGHT A [SMC Asset]"),
                };
                for (int i = 0; i < combinedSpecs.Length; i++)
                {
                    var tf = garageTf.Find(combinedSpecs[i].RelPath);
                    if (tf == null) continue;
                    Mesh m = null;
                    if (!provider.TryGetMesh(GarageAddressablesKey, combinedSpecs[i].MeshName, out m) || m == null)
                        m = tf.GetComponent<MeshFilter>()?.sharedMesh;
                    AddMeshPart(m, tf, ReadMatNames(tf), clipToCarAabb: true);
                }

                // 2. Add the 4 SkinnedMeshRenderer car parts in rest pose
                var skinnedSpecs = new (string RelPath, string MeshName)[]
                {
                    ("_GAMEPLAY/Left Door/Left Door",       "Left Door"),
                    ("_GAMEPLAY/Left Door/Left Door Glass", "Left Door Glass"),
                    ("_GAMEPLAY/Car Trunk/Car Trunk",       "Car Trunk"),
                    ("_GAMEPLAY/Car Trunk/OUT_Car Trunk",   "OUT_Car Trunk"),
                };
                for (int i = 0; i < skinnedSpecs.Length; i++)
                {
                    var tf = garageTf.Find(skinnedSpecs[i].RelPath);
                    if (tf == null) continue;
                    var smr = tf.GetComponent<SkinnedMeshRenderer>();
                    Mesh m = smr != null ? smr.sharedMesh : null;
                    if (m == null || !m.isReadable)
                        provider.TryGetMesh("shared2", skinnedSpecs[i].MeshName, out m);
                    AddMeshPart(m, tf, ReadMatNames(tf), clipToCarAabb: false);
                }

                // Compute body bounds (excluding outlines) to center X/Z and rest wheels flush at Y = 0
                float bMinX = float.MaxValue, bMaxX = float.MinValue;
                float bMinY = float.MaxValue;
                float bMinZ = float.MaxValue, bMaxZ = float.MinValue;
                int totalVerts = 0;
                var nonEmptyMats = new List<string>(matOrder.Count);
                for (int i = 0; i < matOrder.Count; i++)
                {
                    string mn = matOrder[i];
                    var buf = buckets[mn];
                    int vc = buf.Count / 14;
                    if (vc < 3) continue;
                    nonEmptyMats.Add(mn);
                    totalVerts += vc;

                    bool isOut = string.Equals(mn, "Outline", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(mn, "OUTLINER", StringComparison.OrdinalIgnoreCase);
                    if (!isOut)
                    {
                        for (int k = 0; k < buf.Count; k += 14)
                        {
                            float x = buf[k], y = buf[k + 1], z = buf[k + 2];
                            if (x < bMinX) bMinX = x;
                            if (x > bMaxX) bMaxX = x;
                            if (y < bMinY) bMinY = y;
                            if (z < bMinZ) bMinZ = z;
                            if (z > bMaxZ) bMaxZ = z;
                        }
                    }
                }
                if (totalVerts == 0 || bMinX > bMaxX) return null;

                float offX = 0.5f * (bMinX + bMaxX);
                float offY = bMinY;
                float offZ = 0.5f * (bMinZ + bMaxZ);

                var verts = new float[totalVerts * 3];
                var norms = new float[totalVerts * 3];
                var uv1 = new float[totalVerts * 2];
                var uv2 = new float[totalVerts * 2];
                var uv3 = new float[totalVerts * 2];
                var uv4 = new float[totalVerts * 2];
                var subTris = new int[nonEmptyMats.Count][];

                int vCursor = 0;
                for (int g = 0; g < nonEmptyMats.Count; g++)
                {
                    var buf = buckets[nonEmptyMats[g]];
                    int vc = buf.Count / 14;
                    var tris = new int[vc];
                    for (int k = 0; k < vc; k++)
                    {
                        int b = k * 14;
                        int vi = vCursor + k;
                        int o3 = vi * 3;
                        int o2 = vi * 2;
                        verts[o3]     = buf[b]     - offX;
                        verts[o3 + 1] = buf[b + 1] - offY;
                        verts[o3 + 2] = buf[b + 2] - offZ;
                        norms[o3]     = buf[b + 3];
                        norms[o3 + 1] = buf[b + 4];
                        norms[o3 + 2] = buf[b + 5];
                        uv1[o2]       = buf[b + 6];
                        uv1[o2 + 1]   = buf[b + 7];
                        uv2[o2]       = buf[b + 8];
                        uv2[o2 + 1]   = buf[b + 9];
                        uv3[o2]       = buf[b + 10];
                        uv3[o2 + 1]   = buf[b + 11];
                        uv4[o2]       = buf[b + 12];
                        uv4[o2 + 1]   = buf[b + 13];
                        tris[k] = vi;
                    }
                    subTris[g] = tris;
                    vCursor += vc;
                }

                ExpansionCore.DebugInfo($"[Reddington] Cloned live vanilla Garage car at runtime ({totalVerts / 3} tris, {nonEmptyMats.Count} mats).");
                return new RawPartMesh
                {
                    PartName = "reddington_vanilla_car",
                    Verts = verts,
                    Normals = norms,
                    Uv1 = uv1,
                    Uv2 = uv2,
                    Uv3 = uv3,
                    Uv4 = uv4,
                    MatNames = nonEmptyMats,
                    SubTris = subTris
                };
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[Reddington] Runtime Garage car clone failed: {ex.Message}");
                return null;
            }
        }

        private static void EmitCarCorner(
            List<float> buf, Vector3 p, Vector3 n,
            Vector2 u0, Vector2 u1, Vector2 u2, Vector2 u3,
            float sx, float sy, float sz)
        {
            buf.Add(p.x * sx); buf.Add(p.y * sy); buf.Add(p.z * sz);
            buf.Add(n.x); buf.Add(n.y); buf.Add(n.z);
            buf.Add(u0.x); buf.Add(u0.y);
            buf.Add(u1.x); buf.Add(u1.y);
            buf.Add(u2.x); buf.Add(u2.y);
            buf.Add(u3.x); buf.Add(u3.y);
        }

        private static void EnsureVanillaCarUploadedSplit()
        {
            if (_uploadedVanillaCar != null) return;
            EnsureReddingtonVanillaPacksBuilt();
            if (_parsedVanillaCar == null) return;

            var bodyGroups = new List<string>();
            var bodyTris = new List<int[]>();
            var outGroups = new List<string>();
            var outTris = new List<int[]>();

            for (int i = 0; i < _parsedVanillaCar.MatNames.Count; i++)
            {
                string mn = _parsedVanillaCar.MatNames[i];
                bool isOutline = string.Equals(mn, "Outline", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(mn, "OUTLINER", StringComparison.OrdinalIgnoreCase);
                if (isOutline)
                {
                    outGroups.Add(mn);
                    outTris.Add(_parsedVanillaCar.SubTris[i]);
                }
                else
                {
                    bodyGroups.Add(mn);
                    bodyTris.Add(_parsedVanillaCar.SubTris[i]);
                }
            }

            _uploadedVanillaCar = UploadPartMesh(new RawPartMesh
            {
                PartName = "reddington_vanilla_car_body",
                Verts = _parsedVanillaCar.Verts,
                Normals = _parsedVanillaCar.Normals,
                Uv1 = _parsedVanillaCar.Uv1,
                Uv2 = _parsedVanillaCar.Uv2,
                Uv3 = _parsedVanillaCar.Uv3,
                Uv4 = _parsedVanillaCar.Uv4,
                MatNames = bodyGroups,
                SubTris = bodyTris.ToArray()
            });

            if (outGroups.Count > 0)
            {
                _uploadedVanillaCarOutlines = UploadPartMesh(new RawPartMesh
                {
                    PartName = "reddington_vanilla_car_outlines",
                    Verts = _parsedVanillaCar.Verts,
                    Normals = _parsedVanillaCar.Normals,
                    Uv1 = _parsedVanillaCar.Uv1,
                    Uv2 = _parsedVanillaCar.Uv2,
                    Uv3 = _parsedVanillaCar.Uv3,
                    Uv4 = _parsedVanillaCar.Uv4,
                    MatNames = outGroups,
                    SubTris = outTris.ToArray()
                });
            }
        }

        private static Material ResolveCarVanillaMaterial(string mn, Material masterMat, Material liveGlassOverride)
        {
            if (string.Equals(mn, "Glass", StringComparison.OrdinalIgnoreCase) && liveGlassOverride != null)
                return liveGlassOverride;
            if (string.Equals(mn, "Bequest__MasterMaterial", StringComparison.OrdinalIgnoreCase))
            {
                return (_vanillaMatCache.TryGetValue(mn, out var liveMaster) && liveMaster != null)
                    ? liveMaster
                    : (masterMat ?? GetOrCreateReddingtonMaterial("plaster_cool", masterMat));
            }
            if (_vanillaMatCache.TryGetValue(mn, out var liveMat) && liveMat != null)
                return liveMat;
            if (string.Equals(mn, "OUTLINER", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(mn, "Outline", StringComparison.OrdinalIgnoreCase))
                return _outlineMat;
            if (string.Equals(mn, "Bequest_NoRamp", StringComparison.OrdinalIgnoreCase) && masterMat != null)
                return masterMat;
            return masterMat ?? GetOrCreateReddingtonMaterial("plaster_cool", masterMat);
        }

        /// <summary>
        /// Spawns the exact vanilla Blue Prince Garage car mesh (pre-extracted from Garage.asset +
        /// sharedassets2 Left Door & Car Trunk with intact UV0..UV3) split cleanly into a shadow-casting
        /// Body renderer (`Bequest__MasterMaterial`, `Glass`, `Bequest_NoRamp`) and a `NO LIGHT` non-shadowing
        /// Outlines renderer (`Outline`, `OUTLINER`), matching vanilla Garage 1:1!
        /// </summary>
        private static void SpawnExactVanillaGarageCarMesh(Transform carTargetRoot, Material liveGlassOverride = null)
        {
            EnsureVanillaCarUploadedSplit();

            if (_uploadedVanillaCar == null || _uploadedVanillaCar.MainMesh == null)
            {
                ExpansionCore.Log.Warning("[Reddington] Embedded vanilla Garage car mesh unavailable.");
                return;
            }

            EnsureVanillaMaterialCache();
            var masterMat = FindBequestMasterMaterial();
            EnsureOutlineMaterial();

            var meshGo = new GameObject("VanillaGarageCar_Mesh");
            meshGo.transform.SetParent(carTargetRoot, false);
            meshGo.AddComponent<MeshFilter>().sharedMesh = _uploadedVanillaCar.MainMesh;

            var bodyMats = new Material[_uploadedVanillaCar.MatNames.Count];
            for (int i = 0; i < _uploadedVanillaCar.MatNames.Count; i++)
                bodyMats[i] = ResolveCarVanillaMaterial(_uploadedVanillaCar.MatNames[i], masterMat, liveGlassOverride);
            var mr = meshGo.AddComponent<MeshRenderer>();
            mr.sharedMaterials = bodyMats;
            mr.shadowCastingMode = ShadowCastingMode.On;
            mr.receiveShadows = true;

            if (_uploadedVanillaCarOutlines != null && _uploadedVanillaCarOutlines.MainMesh != null)
            {
                var outGo = new GameObject("VanillaGarageCar_Outlines");
                int noLightLayer = LayerMask.NameToLayer("NO LIGHT");
                if (noLightLayer >= 0) outGo.layer = noLightLayer;
                outGo.transform.SetParent(carTargetRoot, false);
                outGo.AddComponent<MeshFilter>().sharedMesh = _uploadedVanillaCarOutlines.MainMesh;

                var outMats = new Material[_uploadedVanillaCarOutlines.MatNames.Count];
                for (int i = 0; i < _uploadedVanillaCarOutlines.MatNames.Count; i++)
                    outMats[i] = ResolveCarVanillaMaterial(_uploadedVanillaCarOutlines.MatNames[i], masterMat, liveGlassOverride);
                var omr = outGo.AddComponent<MeshRenderer>();
                omr.sharedMaterials = outMats;
                omr.shadowCastingMode = ShadowCastingMode.Off;
                omr.receiveShadows = false;
            }

            ExpansionCore.DebugInfo($"[Reddington] Spawned exact vanilla Garage car ({_uploadedVanillaCar.MatNames.Count} body + {_uploadedVanillaCarOutlines?.MatNames.Count ?? 0} NO LIGHT outline materials, UV0..UV3 intact).");
        }

        private static void EnsureVanillaMaterialCache()
        {
            if (_vanillaMatCache.Count > 0)
            {
                bool allLive = true;
                foreach (var kv in _vanillaMatCache)
                {
                    if (kv.Value == null) { allLive = false; break; }
                }
                if (allLive) return;
                _vanillaMatCache.Clear();
            }

            // 1. Primary source: read Garage's EXACT opaque sharedMaterials straight from the GARAGE Room Prefab!
            //    (Zero Instantiate, zero Addressables — MeshRenderer.sharedMaterials are already serialized on the prefab!)
            try
            {
                var engines = ExpansionSceneCache.GetRoomEngines();
                var eng = engines != null ? engines.transform.Find("GARAGE") : null;
                var fsm = eng != null ? eng.GetComponent<PlayMakerFSM>() : null;
                var prefab = fsm != null ? fsm.FsmVariables.FindFsmGameObject("Room Prefab")?.Value : null;
                if (prefab != null)
                {
                    var renderers = prefab.GetComponentsInChildren<Renderer>(true);
                    for (int i = 0; i < renderers.Length; i++)
                    {
                        var r = renderers[i];
                        if (r == null) continue;
                        var sms = r.sharedMaterials;
                        if (sms == null) continue;
                        for (int j = 0; j < sms.Length; j++)
                        {
                            var m = sms[j];
                            if (m == null || string.IsNullOrEmpty(m.name)) continue;
                            if (IsCarVanillaMatName(m.name) && IsSafeOpaqueVanillaMat(m) && !_vanillaMatCache.ContainsKey(m.name))
                                _vanillaMatCache[m.name] = m;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[Reddington] Garage prefab material lookup note: {ex.Message}");
            }

            // 2. Fallback: only accept genuine opaque Bequest/Standard materials (NEVER cyan draft hologram shaders!)
            if (_vanillaMatCache.Count < 5 || !_vanillaMatCache.ContainsKey("Glass"))
            {
                var all = Resources.FindObjectsOfTypeAll<Material>();
                for (int i = 0; i < all.Length; i++)
                {
                    var m = all[i];
                    if (m == null || string.IsNullOrEmpty(m.name)) continue;
                    if (IsCarVanillaMatName(m.name) && IsSafeOpaqueVanillaMat(m) && !_vanillaMatCache.ContainsKey(m.name))
                        _vanillaMatCache[m.name] = m;
                }
            }

            ExpansionCore.DebugInfo($"[Reddington] Cached {_vanillaMatCache.Count} opaque Garage car materials.");
        }

        private static bool IsCarVanillaMatName(string name)
        {
            return string.Equals(name, "Bequest__MasterMaterial", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "Bequest_NoRamp", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "Glass", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "Outline", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "OUTLINER", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsSafeOpaqueVanillaMat(Material m)
        {
            if (m == null || m.shader == null) return false;
            if (string.Equals(m.name, "Glass", StringComparison.OrdinalIgnoreCase)) return true;
            string sn = m.shader.name ?? "";
            if (sn.IndexOf("Holo", StringComparison.OrdinalIgnoreCase) >= 0 ||
                sn.IndexOf("Glow", StringComparison.OrdinalIgnoreCase) >= 0 ||
                sn.IndexOf("Additive", StringComparison.OrdinalIgnoreCase) >= 0 ||
                sn.IndexOf("Blueprint", StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
            return m.renderQueue < 2900;
        }

        /// <summary>
        /// Builds 0, 1, or 2 crisp jagged metallic-silver/primer paint scrape streaks slightly proud of the
        /// car's left-front fender/door (Scratch #1) and rear quarter panel (Scratch #2).
        /// Applied identically to BOTH Reddington's parked car and Mt. Holly's Garage car!
        /// </summary>
        private static void RebuildScratchDecals(ref GameObject scratchRoot, Transform parent, bool isGarageLocal)
        {
            if (scratchRoot != null)
            {
                Object.Destroy(scratchRoot);
                scratchRoot = null;
            }
            if (CarScratchesToday <= 0 || parent == null) return;

            EnsureScratchMaterials();

            scratchRoot = new GameObject("CotR_CarScratches");
            scratchRoot.transform.SetParent(parent, false);
            if (isGarageLocal)
            {
                // Car Collider has local center (-0.02, 0, -0.15) and non-unit scale ~(1.1, 1.05, 1.05)
                Vector3 ls = parent.localScale;
                float invX = Mathf.Abs(ls.x) > 0.01f ? 1f / ls.x : 1f;
                float invY = Mathf.Abs(ls.y) > 0.01f ? 1f / ls.y : 1f;
                float invZ = Mathf.Abs(ls.z) > 0.01f ? 1f / ls.z : 1f;
                scratchRoot.transform.localPosition = new Vector3(-0.02f, 0f, -0.15f);
                scratchRoot.transform.localScale = new Vector3(invX, invY, invZ);
            }

            // Scratch #1: Driver-side (-X) door & hood side scrape (hugging Baron Herbert's actual vintage sedan panel!)
            AddScratchCluster(scratchRoot.transform,
                pos: new Vector3(-0.79f, 0.94f, -0.15f),
                euler: new Vector3(4f, -90f, 0f),
                length: 0.88f,
                name: "Scratch_1_LeftDoor");

            // Scratch #2: Front-left hood panel + passenger-side door scrape (max 2 scratches/day, reset on OnNewDay!)
            if (CarScratchesToday >= 2)
            {
                AddScratchCluster(scratchRoot.transform,
                    pos: new Vector3(-0.62f, 1.05f, 1.08f),
                    euler: new Vector3(-6f, -90f, 0f),
                    length: 0.76f,
                    name: "Scratch_2_LeftHood");
                AddScratchCluster(scratchRoot.transform,
                    pos: new Vector3(0.79f, 0.92f, -0.10f),
                    euler: new Vector3(5f, 90f, 0f),
                    length: 0.80f,
                    name: "Scratch_2_RightDoor");
            }
        }

        private static void AddScratchCluster(Transform parent, Vector3 pos, Vector3 euler, float length, string name)
        {
            var cluster = new GameObject(name);
            cluster.transform.SetParent(parent, false);
            cluster.transform.localPosition = pos;
            cluster.transform.localRotation = Quaternion.Euler(euler);

            // 3 offset parallel streaks (dark primer groove + bright scraped bare-metal highlight)
            float[] yOff = { -0.055f, 0.0f, 0.048f };
            float[] zTilt = { -5f, -3f, -7f };
            float[] lenMul = { 0.82f, 1.0f, 0.68f };

            for (int i = 0; i < 3; i++)
            {
                // Dark primer under-streak
                CreateScratchStrip(cluster.transform, $"Primer_{i}",
                    new Vector3(0f, yOff[i], -0.002f), zTilt[i], length * lenMul[i], 0.017f, _scratchPrimerMat);
                // Bright scraped metal top-streak
                CreateScratchStrip(cluster.transform, $"Metal_{i}",
                    new Vector3(0.015f, yOff[i] + 0.004f, -0.005f), zTilt[i], length * lenMul[i] * 0.92f, 0.009f, _scratchMetalMat);
            }
        }

        private static void CreateScratchStrip(Transform parent, string name, Vector3 localPos, float rollDeg, float w, float h, Material mat)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = Quaternion.Euler(0f, 0f, rollDeg);

            var mesh = new Mesh { name = name, hideFlags = HideFlags.DontUnloadUnusedAsset };
            float hw = w * 0.5f;
            float hh = h * 0.5f;
            // Tapered jagged 4-segment scratch ribbon (pointed tips!)
            mesh.vertices = new[]
            {
                new Vector3(-hw, 0f, 0f),
                new Vector3(-hw * 0.45f, hh, 0f),
                new Vector3(-hw * 0.45f, -hh * 0.8f, 0f),
                new Vector3(0.05f * hw, hh * 1.15f, 0f),
                new Vector3(0.05f * hw, -hh * 0.95f, 0f),
                new Vector3(hw * 0.55f, hh * 0.7f, 0f),
                new Vector3(hw * 0.55f, -hh * 0.6f, 0f),
                new Vector3(hw, 0.004f, 0f)
            };
            mesh.triangles = new[]
            {
                0, 1, 2,
                1, 3, 2, 2, 3, 4,
                3, 5, 4, 4, 5, 6,
                5, 7, 6
            };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();

            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
        }

        private static void EnsureScratchMaterials()
        {
            if (_scratchMetalMat == null)
            {
                var sh = Shader.Find("Unlit/Color") ?? Shader.Find("Standard");
                _scratchMetalMat = new Material(sh) { name = "CotR_ScratchMetal", hideFlags = HideFlags.DontUnloadUnusedAsset };
                _scratchMetalMat.color = new Color(0.76f, 0.79f, 0.84f, 1f);
            }
            if (_scratchPrimerMat == null)
            {
                var sh = Shader.Find("Unlit/Color") ?? Shader.Find("Standard");
                _scratchPrimerMat = new Material(sh) { name = "CotR_ScratchPrimer", hideFlags = HideFlags.DontUnloadUnusedAsset };
                _scratchPrimerMat.color = new Color(0.16f, 0.17f, 0.20f, 1f);
            }
        }

        // ====================================================================
        // Garage Driving Hook (Active ONLY When Driver's License Unlocked + In Garage)
        // ====================================================================

        private void UpdateGarageDriveHook()
        {
            string curRoom = ExpansionSceneCache.GetCurrentRoomName();
            if (string.IsNullOrEmpty(curRoom) || curRoom.IndexOf("Garage", StringComparison.OrdinalIgnoreCase) < 0)
            {
                NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                return;
            }

            if (_lastGarageRoom == null && Time.unscaledTime >= _nextGarageCheckAt)
            {
                _nextGarageCheckAt = Time.unscaledTime + 0.5f;
                _lastGarageRoom = FindActiveGarageRoom();
            }
            if (_lastGarageRoom == null || !_lastGarageRoom.gameObject.activeInHierarchy)
            {
                NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                return;
            }

            // Refresh daily scratch decals on the Garage car if any trips happened today
            if (CarScratchesToday > 0 && _garageScratchRoot == null)
                ApplyScratchesToGarageCar(_lastGarageRoom);

            // BOTH the Garage Door AND the Car Door (unlocked with Car Keys) MUST be open to drive out to Reddington!
            if (!IsGarageDoorOpen(_lastGarageRoom) || !IsGarageCarDoorOpen(_lastGarageRoom))
            {
                if (_garageDriveColliderGo != null && _garageDriveColliderGo.activeSelf)
                    _garageDriveColliderGo.SetActive(false);
                NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                return;
            }

            EnsureGarageDriveCollider(_lastGarageRoom);
            if (_garageDriveColliderGo == null) return;
            if (!_garageDriveColliderGo.activeSelf) _garageDriveColliderGo.SetActive(true);
        }

        private void EnsureGarageDriveCollider(Transform garageRoom)
        {
            if (_garageDriveColliderGo != null) return;
            var carColTf = garageRoom.Find("_COLLIDERS/Car Collider");
            if (carColTf == null) return;

            _garageDriveColliderGo = new GameObject(TagGarageCarDrive);
            _garageDriveColliderGo.layer = 10;
            _garageDriveColliderGo.transform.SetParent(carColTf, false);
            // Centered cleanly over the steering wheel & open driver's seat entry (clear of Car Trunk and car note - doc!)
            _garageDriveColliderGo.transform.localPosition = new Vector3(-0.48f, 1.36f, -0.22f);
            var bc = _garageDriveColliderGo.AddComponent<BoxCollider>();
            bc.size = new Vector3(0.62f, 0.92f, 0.88f);
            bc.isTrigger = true;

            var capturedRoom = garageRoom;
            BluePrinceFramework.Interaction.WorldInteractionService.Instance.Register(
                new BluePrinceFramework.Interaction.DelegateWorldInteractable(
                    bc,
                    maxDistance: 3.8f,
                    onClick: () => BeginGarageCarDriveSequence(capturedRoom),
                    canInteract: () => _garageDriveColliderGo != null && _garageDriveColliderGo.activeInHierarchy &&
                                       _lastGarageRoom != null && IsGarageDoorOpen(_lastGarageRoom) && IsGarageCarDoorOpen(_lastGarageRoom),
                    hoverCursorIndex: CarKeysCursorIndex,
                    allowKeyE: true,
                    priority: 2,
                    occlusionTolerance: 0.12f,
                    ignoreEnclosingSolid: true));
        }

        /// <summary>
        /// Ground-truth check for whether the base-game Garage car door (`_GAMEPLAY/Left Door`, requiring
        /// Car Keys) has been unlocked and swung open. Cached per Garage instance for zero per-frame allocs.
        /// </summary>
        private bool IsGarageCarDoorOpen(Transform garageRoom)
        {
            if (garageRoom == null) return false;

            if (_cachedDoorGarageRoom != garageRoom)
            {
                _cachedDoorGarageRoom = garageRoom;
                _cachedLeftDoorTf = garageRoom.Find("_GAMEPLAY/Left Door");
                _cachedLeftDoorCollider = _cachedLeftDoorTf != null ? _cachedLeftDoorTf.GetComponent<BoxCollider>() : null;
                _cachedLeftDoorFsm = _cachedLeftDoorTf != null ? _cachedLeftDoorTf.GetComponent<PlayMakerFSM>() : null;
                _cachedLeftDoorBone = _cachedLeftDoorTf != null ? _cachedLeftDoorTf.Find("Car_rig/root/carDoor.L") : null;
                _cachedLeftDoorOrgBone = _cachedLeftDoorTf != null ? _cachedLeftDoorTf.Find("Car_rig/root/ORG-carDoor.L") : null;
                _cachedCarNoteTf = garageRoom.Find("_GAMEPLAY/car note - doc");
            }

            if (_cachedLeftDoorTf == null) return false;

            // While the vanilla Left Door lock BoxCollider is still enabled, the door is still locked/closed!
            if (_cachedLeftDoorCollider != null && _cachedLeftDoorCollider.enabled)
                return false;

            // Post-open final PlayMakerFSM state ("State 5") confirms unlock + door-open animation finished
            if (_cachedLeftDoorFsm != null &&
                string.Equals(_cachedLeftDoorFsm.ActiveStateName, "State 5", StringComparison.OrdinalIgnoreCase))
                return true;

            // Physical bone swing confirmation (>35 deg from closed rest pose)
            if (_cachedLeftDoorBone != null &&
                Quaternion.Angle(_cachedLeftDoorBone.localRotation, Quaternion.identity) > 35f)
                return true;

            if (_cachedLeftDoorOrgBone != null &&
                Quaternion.Angle(_cachedLeftDoorOrgBone.localRotation, Quaternion.identity) > 35f)
                return true;

            return false;
        }

        // ====================================================================
        // Cinematic Garage <-> Reddington Car Drive-Out Sequence
        // (Fade -> Seat In Car Facing Forward -> Engine Start -> Drive Forward -> Fade -> Destination)
        // ====================================================================

        private void BeginGarageCarDriveSequence(Transform garageRoom)
        {
            if (_carDrivePhase != CarDrivePhase.Idle || garageRoom == null) return;

            var carColTf = garageRoom.Find("_COLLIDERS/Car Collider");
            if (carColTf == null)
            {
                BeginEntry(byCar: true);
                return;
            }

            _lastGarageRoom = garageRoom;

            // Snapshot clean standing return pose beside the car BEFORE seating the player inside!
            var player = ExpansionSceneCache.GetPlayerObject();
            if (player != null)
            {
                _garageReturnPlayerPos = player.transform.position;
                _garageReturnPlayerYaw = player.transform.eulerAngles.y;
            }
            else
            {
                _garageReturnPlayerPos = garageRoom.TransformPoint(new Vector3(-1.4f, 0.12f, -0.2f));
                _garageReturnPlayerYaw = garageRoom.eulerAngles.y + 90f;
            }

            EnsureBackgroundParseStarted();
            FreezePlayerForCarDrive();

            _carDriveDir = CarDriveDirection.GarageToReddington;
            _carDriveElapsed = 0f;
            _carDriveEngineStarted = false;
            _carDriveStaticSwapped = false;
            _activeDriveCarTf = null;
            _carDrivePhase = CarDrivePhase.EnterFadeToBlack;
            ExpansionCore.DebugInfo("[Reddington] Starting cinematic Garage -> Reddington car drive-out sequence.");
        }

        private void BeginReddingtonCarReturnSequence()
        {
            if (_carDrivePhase != CarDrivePhase.Idle || !IsInReddington) return;

            if (_reddingtonCarRoot == null || !_reddingtonCarRoot.activeInHierarchy)
            {
                DriveBackToGarage();
                return;
            }

            NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
            FreezePlayerForCarDrive();

            _carDriveDir = CarDriveDirection.ReddingtonToGarage;
            _carDriveElapsed = 0f;
            _carDriveEngineStarted = false;
            _carDriveStaticSwapped = false;
            _activeDriveCarTf = null;
            _carDrivePhase = CarDrivePhase.EnterFadeToBlack;
            ExpansionCore.DebugInfo("[Reddington] Starting cinematic Reddington -> Garage car drive-out sequence.");
        }

        private void TickGarageCarDriveSequence()
        {
            // Keep player movement and cursor strictly locked throughout the drive sequence
            if (_carDriveFpc != null && _carDriveFpc.enabled)
            {
                _carDriveFpc.m_MoveDir = Vector3.zero;
                _carDriveFpc.enabled = false;
            }
            if (_carDrivePhase != CarDrivePhase.ArrivalFadeIn && _carDriveCc != null && _carDriveCc.enabled)
                _carDriveCc.enabled = false;

            NativeBlueprintUi.SetGlobalCursorIndex(0);
            if (Cursor.lockState != CursorLockMode.Locked) Cursor.lockState = CursorLockMode.Locked;
            if (Cursor.visible) Cursor.visible = false;

            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            _carDriveElapsed += dt;

            switch (_carDrivePhase)
            {
                case CarDrivePhase.EnterFadeToBlack:
                {
                    float u = Mathf.Clamp01(_carDriveElapsed / CarEnterFadeOutDur);
                    NativeBlueprintUi.SetScreenCurtain(u * u * (3f - 2f * u));
                    bool parseReady = (_carDriveDir == CarDriveDirection.ReddingtonToGarage || _parseTask == null || _parseTask.IsCompleted)
                        && AreReddingtonVanillaAssetsReady();
                    if (u >= 1f && parseReady)
                    {
                        NativeBlueprintUi.SetScreenCurtain(1f);
                        bool seated = _carDriveDir == CarDriveDirection.GarageToReddington
                            ? SwapGarageStaticCarToMoving(_lastGarageRoom)
                            : PrepareReddingtonCarForReturnDrive();

                        if (seated)
                        {
                            // Play crisp vintage car-door shut right as Simon settles behind the wheel
                            if (_carDoorShutClip == null) _carDoorShutClip = CreateCarDoorShutClip();
                            ExpansionAudioService.PlayClip2D(_carDoorShutClip, 0.78f, 1.0f, MixerBus.Gameplay);

                            _carDriveElapsed = 0f;
                            _carDrivePhase = CarDrivePhase.SeatedFadeIn;
                        }
                        else
                        {
                            // Graceful fallback if moving-car prep couldn't initialize
                            if (_carDriveDir == CarDriveDirection.GarageToReddington)
                            {
                                RestoreGarageStaticCar();
                                CompleteEntryToReddington(byCar: true, snapshotReturnPose: false);
                            }
                            else
                            {
                                RestoreReddingtonCarAfterDrive();
                                CompleteReturnToGarageUnderBlack();
                            }
                            NativeBlueprintUi.SetScreenCurtain(1f);
                            _carDriveElapsed = 0f;
                            _carDrivePhase = CarDrivePhase.ArrivalFadeIn;
                        }
                    }
                    break;
                }

                case CarDrivePhase.SeatedFadeIn:
                {
                    float u = Mathf.Clamp01(_carDriveElapsed / CarSeatedFadeInDur);
                    float a = 1f - (u * u * (3f - 2f * u));
                    NativeBlueprintUi.SetScreenCurtain(a);
                    ApplyDriverSeatPose(_carDriveStartPos, _carDriveStartRot, pitchOffsetDeg: 3.0f, rollOffsetDeg: 0f);
                    if (u >= 1f)
                    {
                        NativeBlueprintUi.SetScreenCurtain(0f);
                        _carDriveElapsed = 0f;
                        _carDriveEngineStarted = false;
                        _carDrivePhase = CarDrivePhase.EngineStart;
                    }
                    break;
                }

                case CarDrivePhase.EngineStart:
                {
                    if (!_carDriveEngineStarted)
                    {
                        _carDriveEngineStarted = true;
                        StartCarEngineAudio();
                    }

                    float t = _carDriveElapsed;
                    // Subtle realistic chassis/camera vibration: rhythmic starter crank shudder -> ignition catch kick -> warm idle purr
                    Vector3 shakeLocal = Vector3.zero;
                    float rollKick = 0f;
                    if (t >= 0.14f && t < 1.08f)
                    {
                        float crankEnv = Mathf.Sin(Mathf.Clamp01((t - 0.14f) / 0.94f) * Mathf.PI);
                        float pulse = Mathf.Sin((t - 0.14f) * 26.0f);
                        shakeLocal = new Vector3(pulse * 0.0035f, Mathf.Abs(pulse) * 0.0042f, 0f) * (0.45f + 0.55f * crankEnv);
                        rollKick = pulse * 0.28f;
                    }
                    else if (t >= 1.08f && t < 1.32f)
                    {
                        float ku = (t - 1.08f) / 0.24f;
                        float kick = Mathf.Sin(ku * Mathf.PI) * (1f - ku * 0.5f);
                        shakeLocal = new Vector3(0.0025f * kick, 0.0050f * kick, -0.004f * kick);
                        rollKick = 0.42f * kick;
                    }
                    else if (t >= 1.32f)
                    {
                        float idleVib = Mathf.Sin(t * 74.0f) * 0.0012f;
                        shakeLocal = new Vector3(idleVib * 0.6f, idleVib, 0f);
                    }

                    Quaternion carRot = _carDriveStartRot * Quaternion.Euler(0f, 0f, rollKick);
                    Vector3 carPos = _carDriveStartPos + _carDriveStartRot * shakeLocal;
                    if (_activeDriveCarTf != null)
                    {
                        _activeDriveCarTf.position = carPos;
                        _activeDriveCarTf.rotation = carRot;
                    }
                    ApplyDriverSeatPose(carPos, carRot, pitchOffsetDeg: 3.0f, rollOffsetDeg: 0f);

                    if (t >= CarEngineStartDur)
                    {
                        _carDriveElapsed = 0f;
                        _carDrivePhase = CarDrivePhase.DriveForwardAndFadeOut;
                    }
                    break;
                }

                case CarDrivePhase.DriveForwardAndFadeOut:
                {
                    float t = _carDriveElapsed;
                    float u = Mathf.Clamp01(t / CarDriveForwardDur);
                    // Smooth progressive acceleration forward out of the Garage doorway or Reddington Parking Alley
                    float dist = CarDriveForwardMeters * Mathf.Pow(Mathf.Max(0f, u), 1.55f);
                    float accelNoseLift = -0.65f * Mathf.Sin(Mathf.Clamp01(u * 1.4f) * Mathf.PI);
                    float roadVib = Mathf.Sin(t * 46.0f) * 0.0018f * Mathf.Clamp01(u * 2.5f);

                    Quaternion carRot = _carDriveStartRot * Quaternion.Euler(accelNoseLift, 0f, 0f);
                    Vector3 carPos = _carDriveStartPos + _carDriveForward * dist + Vector3.up * roadVib;
                    if (_activeDriveCarTf != null)
                    {
                        _activeDriveCarTf.position = carPos;
                        _activeDriveCarTf.rotation = carRot;
                    }
                    ApplyDriverSeatPose(carPos, carRot, pitchOffsetDeg: 3.0f, rollOffsetDeg: 0f);

                    // Fade smoothly to black over the second half of the drive-out
                    if (t >= CarDriveFadeStart)
                    {
                        float fu = Mathf.Clamp01((t - CarDriveFadeStart) / (CarDriveFadeEnd - CarDriveFadeStart));
                        NativeBlueprintUi.SetScreenCurtain(fu * fu * (3f - 2f * fu));
                    }

                    // Smoothly taper engine audio into the black curtain
                    if (_carDriveAudioSource != null && _carDriveAudioSource.isPlaying && t >= CarDriveFadeStart + 0.35f)
                    {
                        float au = Mathf.Clamp01((t - (CarDriveFadeStart + 0.35f)) / (CarDriveForwardDur - (CarDriveFadeStart + 0.35f)));
                        _carDriveAudioSource.volume = Mathf.Lerp(0.84f, 0f, au);
                    }

                    if (t >= CarDriveForwardDur)
                    {
                        NativeBlueprintUi.SetScreenCurtain(1f);
                        if (_carDriveAudioSource != null && _carDriveAudioSource.isPlaying)
                            _carDriveAudioSource.Stop();

                        if (_carDriveDir == CarDriveDirection.GarageToReddington)
                        {
                            RestoreGarageStaticCar();
                            try
                            {
                                CompleteEntryToReddington(byCar: true, snapshotReturnPose: false);
                            }
                            catch (Exception ex)
                            {
                                ExpansionCore.Log.Error($"[Reddington] CompleteEntryToReddington after drive-out failed: {ex}");
                            }
                        }
                        else
                        {
                            RestoreReddingtonCarAfterDrive();
                            try
                            {
                                CompleteReturnToGarageUnderBlack();
                            }
                            catch (Exception ex)
                            {
                                ExpansionCore.Log.Error($"[Reddington] CompleteReturnToGarageUnderBlack after drive-out failed: {ex}");
                            }
                        }

                        _carDriveElapsed = 0f;
                        _carDrivePhase = CarDrivePhase.ArrivalFadeIn;
                    }
                    break;
                }

                case CarDrivePhase.ArrivalFadeIn:
                {
                    float u = Mathf.Clamp01(_carDriveElapsed / CarArrivalFadeInDur);
                    float a = 1f - (u * u * (3f - 2f * u));
                    NativeBlueprintUi.SetScreenCurtain(a);
                    if (u >= 1f)
                    {
                        NativeBlueprintUi.SetScreenCurtain(0f);
                        ReleasePlayerAfterCarDrive();
                        _carDrivePhase = CarDrivePhase.Idle;
                    }
                    break;
                }
            }
        }

        private const string CarDriveMenuLockOwner = "Reddington.CarDrive";
        private Camera _carDriveHudCam;
        private bool _carDriveSavedHudCamEnabled;
        private bool _carDriveHudHidden;

        private void FreezePlayerForCarDrive()
        {
            NativeBlueprintUi.SetVanillaMenuLock(CarDriveMenuLockOwner, true, blockEscape: true, blockTab: true);
            var player = ExpansionSceneCache.GetPlayerObject();
            if (player != null)
            {
                _carDriveFpc = player.GetComponent<FirstPersonController>();
                _carDriveCc = player.GetComponent<CharacterController>();
                _carDriveFpcWasEnabled = _carDriveFpc != null && _carDriveFpc.enabled;
                _carDriveCcWasEnabled = _carDriveCc != null && _carDriveCc.enabled;

                if (_carDriveFpc != null)
                {
                    _carDriveFpc.m_MoveDir = Vector3.zero;
                    _carDriveFpc.enabled = false;
                }
                if (_carDriveCc != null)
                    _carDriveCc.enabled = false;

                var cam = ExpansionSceneCache.GetFirstPersonCamera();
                _carDriveCamLocalPos = (cam != null && cam.transform.IsChildOf(player.transform))
                    ? cam.transform.localPosition
                    : new Vector3(0f, 0.8f, 0f);
            }

            if (_carDriveHudCam == null)
            {
                var hudGo = GameObject.Find("/__SYSTEM/HUD/UI OVERLAY CAM - on top Layer 13");
                if (hudGo != null)
                    _carDriveHudCam = hudGo.GetComponent<Camera>();
            }
            if (_carDriveHudCam != null && !_carDriveHudHidden)
            {
                _carDriveSavedHudCamEnabled = _carDriveHudCam.enabled;
                _carDriveHudCam.enabled = false;
                _carDriveHudHidden = true;
            }

            NativeBlueprintUi.SetGlobalCursorIndex(0);
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }

        private void ReleasePlayerAfterCarDrive()
        {
            NativeBlueprintUi.SetVanillaMenuLock(CarDriveMenuLockOwner, false);
            if (_carDriveHudHidden && _carDriveHudCam != null)
            {
                try { _carDriveHudCam.enabled = _carDriveSavedHudCamEnabled; } catch { }
            }
            _carDriveHudHidden = false;

            var player = ExpansionSceneCache.GetPlayerObject();
            var cc = _carDriveCc != null ? _carDriveCc : (player != null ? player.GetComponent<CharacterController>() : null);
            var fpc = _carDriveFpc != null ? _carDriveFpc : (player != null ? player.GetComponent<FirstPersonController>() : null);

            if (cc != null)
                cc.enabled = true;

            if (player != null && fpc != null)
            {
                var cam = ExpansionSceneCache.GetFirstPersonCamera();
                if (cam != null && cam.transform.IsChildOf(player.transform) && fpc.m_MouseLook != null)
                    fpc.m_MouseLook.Init(player.transform, cam.transform);

                fpc.m_MoveDir = Vector3.zero;
                fpc.enabled = true;
            }

            _carDriveFpc = null;
            _carDriveCc = null;
            _carDriveFpcWasEnabled = false;
            _carDriveCcWasEnabled = false;

            NativeBlueprintUi.SetGlobalCursorIndex(2);
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }

        private void CancelGarageCarDriveSequence()
        {
            if (_carDriveAudioSource != null && _carDriveAudioSource.isPlaying)
                _carDriveAudioSource.Stop();

            if (_carDriveStaticSwapped)
                RestoreGarageStaticCar();

            RestoreReddingtonCarAfterDrive();

            if (_carDrivePhase != CarDrivePhase.Idle)
            {
                NativeBlueprintUi.SetScreenCurtain(0f);
                ReleasePlayerAfterCarDrive();
            }

            _carDrivePhase = CarDrivePhase.Idle;
            _carDriveEngineStarted = false;
            _carDriveElapsed = 0f;
            _activeDriveCarTf = null;
        }

        private bool PrepareReddingtonCarForReturnDrive()
        {
            if (_reddingtonCarRoot == null) return false;

            _activeDriveCarTf = _reddingtonCarRoot.transform;
            _carDriveStartPos = _activeDriveCarTf.position;
            _carDriveStartRot = _activeDriveCarTf.rotation;
            _carDriveForward = _activeDriveCarTf.forward.normalized;

            var clickTf = _activeDriveCarTf.Find(TagReddingtonCar);
            _reddingtonReturnCollider = clickTf != null ? clickTf.GetComponent<Collider>() : null;
            if (_reddingtonReturnCollider != null)
                _reddingtonReturnCollider.enabled = false;

            ApplyDriverSeatPose(_carDriveStartPos, _carDriveStartRot, pitchOffsetDeg: 3.0f, rollOffsetDeg: 0f);
            Physics.SyncTransforms();
            return true;
        }

        private void RestoreReddingtonCarAfterDrive()
        {
            if (_reddingtonCarRoot != null)
            {
                _reddingtonCarRoot.transform.localPosition = LocalCarParkPos;
                _reddingtonCarRoot.transform.localRotation = Quaternion.Euler(0f, CarParkYawDeg, 0f);
            }
            if (_reddingtonReturnCollider != null)
            {
                _reddingtonReturnCollider.enabled = true;
                _reddingtonReturnCollider = null;
            }
            if (_activeDriveCarTf != null && _reddingtonCarRoot != null && _activeDriveCarTf == _reddingtonCarRoot.transform)
                _activeDriveCarTf = null;
        }

        private bool SwapGarageStaticCarToMoving(Transform garageRoom)
        {
            if (garageRoom == null) return false;
            var carColTf = garageRoom.Find("_COLLIDERS/Car Collider");
            if (carColTf == null) return false;

            // 1. Build/reuse car-free baked meshes for Garage (strips static car triangles so only our moving car is visible!)
            EnsureGarageCarCutMeshes(garageRoom, carColTf);
            for (int i = 0; i < _garageCarCutRecords.Count; i++)
            {
                var rec = _garageCarCutRecords[i];
                if (rec.Filter != null && rec.CarFreeMesh != null)
                    rec.Filter.sharedMesh = rec.CarFreeMesh;
            }

            // 2. Hide moving vanilla car sub-parts via Renderer.enabled ONLY (never SetActive(false) on PlayMakerFSM/Animator!)
            _hiddenGarageCarRenderers.Clear();
            HideRenderersUnder(garageRoom.Find("_GAMEPLAY/Left Door"));
            HideRenderersUnder(garageRoom.Find("_GAMEPLAY/Car Trunk"));
            HideRenderersUnder(garageRoom.Find("_GAMEPLAY/Car Keys Door"));
            HideRenderersUnder(garageRoom.Find("_GAMEPLAY/car note - doc"));
            if (_garageScratchRoot != null)
                HideRenderersUnder(_garageScratchRoot.transform);

            if (_garageDriveColliderGo != null)
                _garageDriveColliderGo.SetActive(false);

            _carDriveDisabledCarCol = carColTf.GetComponent<Collider>();
            if (_carDriveDisabledCarCol != null)
            {
                _carDriveCarColWasEnabled = _carDriveDisabledCarCol.enabled;
                _carDriveDisabledCarCol.enabled = false;
            }

            // 3. Spawn dynamic movable exact vanilla car aligned to the sub-millimeter with the Garage car!
            if (_garageDriveCarGo != null)
            {
                Object.Destroy(_garageDriveCarGo);
                _garageDriveCarGo = null;
                _garageDriveCarScratchRoot = null;
            }

            _carDriveStartPos = carColTf.TransformPoint(GarageCarMeshOffsetLocal);
            _carDriveStartRot = carColTf.rotation;
            _carDriveForward = carColTf.forward.normalized;

            _garageDriveCarGo = new GameObject("CotR_GarageDriveCar");
            _garageDriveCarGo.transform.position = _carDriveStartPos;
            _garageDriveCarGo.transform.rotation = _carDriveStartRot;
            _garageDriveCarGo.transform.localScale = Vector3.one;

            var liveGlassTf = garageRoom.Find("_GAMEPLAY/Left Door/Left Door Glass");
            var liveGlassMat = liveGlassTf != null ? liveGlassTf.GetComponent<Renderer>()?.sharedMaterial : null;
            if (liveGlassMat != null)
                _vanillaMatCache["Glass"] = liveGlassMat;

            SpawnExactVanillaGarageCarMesh(_garageDriveCarGo.transform, liveGlassMat);
            if (CarScratchesToday > 0)
                RebuildScratchDecals(ref _garageDriveCarScratchRoot, _garageDriveCarGo.transform, isGarageLocal: false);

            _activeDriveCarTf = _garageDriveCarGo.transform;
            _carDriveStaticSwapped = true;

            // 4. Seat player inside the driver's seat facing straight forward through the windshield!
            ApplyDriverSeatPose(_carDriveStartPos, _carDriveStartRot, pitchOffsetDeg: 3.0f, rollOffsetDeg: 0f);
            Physics.SyncTransforms();
            return true;
        }

        private void RestoreGarageStaticCar()
        {
            if (_garageDriveCarGo != null)
            {
                if (_activeDriveCarTf == _garageDriveCarGo.transform)
                    _activeDriveCarTf = null;
                Object.Destroy(_garageDriveCarGo);
                _garageDriveCarGo = null;
                _garageDriveCarScratchRoot = null;
            }

            for (int i = 0; i < _garageCarCutRecords.Count; i++)
            {
                var rec = _garageCarCutRecords[i];
                if (rec.Filter != null && rec.OriginalMesh != null)
                    rec.Filter.sharedMesh = rec.OriginalMesh;
            }

            for (int i = 0; i < _hiddenGarageCarRenderers.Count; i++)
            {
                var h = _hiddenGarageCarRenderers[i];
                if (h.Renderer != null)
                    h.Renderer.enabled = h.WasEnabled;
            }
            _hiddenGarageCarRenderers.Clear();

            if (_carDriveDisabledCarCol != null)
            {
                _carDriveDisabledCarCol.enabled = _carDriveCarColWasEnabled;
                _carDriveDisabledCarCol = null;
            }

            _carDriveStaticSwapped = false;
        }

        private void HideRenderersUnder(Transform root)
        {
            if (root == null) return;
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null) continue;
                _hiddenGarageCarRenderers.Add(new HiddenRendererState { Renderer = r, WasEnabled = r.enabled });
                r.enabled = false;
            }
        }

        private void EnsureGarageCarCutMeshes(Transform garageRoom, Transform carColTf)
        {
            if (_garageCarCutRoom == garageRoom && _garageCarCutRecords.Count > 0)
                return;

            for (int i = 0; i < _garageCarCutRecords.Count; i++)
            {
                if (_garageCarCutRecords[i].CarFreeMesh != null)
                    Object.Destroy(_garageCarCutRecords[i].CarFreeMesh);
            }
            _garageCarCutRecords.Clear();
            _garageCarCutRoom = garageRoom;

            string[] bakedPaths =
            {
                "_CULLABLE/Baked/Layer 1/_Combined Mesh [Layer 1 - Cast Recieve]",
                "_CULLABLE/Baked/Layer 1/_Combined Mesh [Layer 1 - No Shadows]",
                "_CULLABLE/Baked/NO LIGHTS/_Combined Mesh [NO LIGHT A]"
            };

            for (int i = 0; i < bakedPaths.Length; i++)
            {
                var tf = garageRoom.Find(bakedPaths[i]);
                if (tf == null) continue;
                var mf = tf.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null || !mf.sharedMesh.isReadable) continue;

                var orig = mf.sharedMesh;
                var cut = BuildCarFreeBakedMesh(orig, tf, carColTf);
                if (cut != null)
                {
                    _garageCarCutRecords.Add(new CutBakedCarRecord
                    {
                        Filter = mf,
                        OriginalMesh = orig,
                        CarFreeMesh = cut
                    });
                }
            }
        }

        private static Mesh BuildCarFreeBakedMesh(Mesh orig, Transform meshTf, Transform carColTf)
        {
            var verts = orig.vertices;
            if (verts == null || verts.Length == 0) return null;

            // Pre-transform vertices into Car Collider local space once (matches extract_garage_car.py AABB exactly!)
            var pts = new Vector3[verts.Length];
            for (int i = 0; i < verts.Length; i++)
                pts[i] = carColTf.InverseTransformPoint(meshTf.TransformPoint(verts[i]));

            int subCount = orig.subMeshCount;
            var keptSubs = new List<int>[subCount];
            int removedTris = 0;

            for (int s = 0; s < subCount; s++)
            {
                var tris = orig.GetTriangles(s);
                var kept = new List<int>(tris.Length);
                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    int i0 = tris[t], i1 = tris[t + 1], i2 = tris[t + 2];
                    Vector3 p0 = pts[i0], p1 = pts[i1], p2 = pts[i2];
                    float cx = (p0.x + p1.x + p2.x) * (1f / 3f);
                    float cy = (p0.y + p1.y + p2.y) * (1f / 3f);
                    float cz = (p0.z + p1.z + p2.z) * (1f / 3f);

                    if (cx >= -0.94f && cx <= 0.90f &&
                        cy >= 0.018f && cy <= 2.15f &&
                        cz >= -2.35f && cz <= 2.05f)
                    {
                        removedTris++;
                        continue;
                    }
                    kept.Add(i0);
                    kept.Add(i1);
                    kept.Add(i2);
                }
                keptSubs[s] = kept;
            }

            if (removedTris == 0) return null;

            var cut = new Mesh
            {
                name = orig.name + "_CotR_NoCar",
                indexFormat = orig.indexFormat,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            cut.vertices = verts;
            var norms = orig.normals;
            if (norms != null && norms.Length == verts.Length) cut.normals = norms;
            var uv1 = orig.uv;
            if (uv1 != null && uv1.Length == verts.Length) cut.uv = uv1;
            var uv2 = orig.uv2;
            if (uv2 != null && uv2.Length == verts.Length) cut.uv2 = uv2;
            var cols = orig.colors;
            if (cols != null && cols.Length == verts.Length) cut.colors = cols;
            cut.subMeshCount = subCount;
            for (int s = 0; s < subCount; s++)
                cut.SetTriangles(keptSubs[s].ToArray(), s);
            cut.RecalculateBounds();
            return cut;
        }

        private void ApplyDriverSeatPose(Vector3 carPos, Quaternion carRot, float pitchOffsetDeg, float rollOffsetDeg)
        {
            var player = ExpansionSceneCache.GetPlayerObject();
            if (player == null) return;

            var cam = (_cachedMainCam != null && _cachedMainCam.isActiveAndEnabled)
                ? _cachedMainCam
                : ExpansionSceneCache.GetFirstPersonCamera();
            Vector3 eyeWorld = carPos + carRot * DriverEyeCarLocal;

            // Keep player body upright along car yaw while pitch/roll live cleanly on the camera
            Vector3 carFwdFlat = carRot * Vector3.forward;
            carFwdFlat.y = 0f;
            Quaternion yawRot = carFwdFlat.sqrMagnitude > 0.0001f
                ? Quaternion.LookRotation(carFwdFlat.normalized, Vector3.up)
                : carRot;

            player.transform.rotation = yawRot;
            player.transform.position = eyeWorld - (yawRot * _carDriveCamLocalPos);

            if (cam != null && cam.transform.IsChildOf(player.transform))
            {
                Quaternion relCarRot = Quaternion.Inverse(yawRot) * carRot;
                cam.transform.localRotation = relCarRot * Quaternion.Euler(pitchOffsetDeg, 0f, rollOffsetDeg);
            }
        }

        private void StartCarEngineAudio()
        {
            // Subtle metallic ignition key click layered with our procedural vintage motorcar engine startup & pull-out!
            ExpansionAudioService.PlayOneShot2D("Slide into Place - Generic Click Metal Small 07 A", 0.26f, 1.18f, MixerBus.Gameplay);

            if (_carEngineStartDriveClip == null)
                _carEngineStartDriveClip = CreateCarEngineStartAndDriveClip();

            if (_carDriveAudioSource == null)
            {
                var go = new GameObject("CotR_GarageCarEngineAudio");
                _carDriveAudioSource = go.AddComponent<AudioSource>();
                _carDriveAudioSource.spatialBlend = 0f;
                _carDriveAudioSource.playOnAwake = false;
                _carDriveAudioSource.loop = false;
                ExpansionAudioService.BindMixerGroup(_carDriveAudioSource, MixerBus.Gameplay);
            }

            _carDriveAudioSource.Stop();
            _carDriveAudioSource.clip = _carEngineStartDriveClip;
            _carDriveAudioSource.volume = 0.84f;
            _carDriveAudioSource.pitch = 1.0f;
            _carDriveAudioSource.Play();
        }

        /// <summary>
        /// Synthesizes a weighty 0.45s vintage sedan door-shut thunk &amp; mechanical latch click.
        /// </summary>
        private static AudioClip CreateCarDoorShutClip()
        {
            const int sampleRate = 22050;
            int total = (int)(sampleRate * 0.45f);
            var data = new float[total];
            var rng = new System.Random(4219);
            float lpLow = 0f;
            float lpMid = 0f;
            float twoPi = (float)(Math.PI * 2.0);

            for (int i = 0; i < total; i++)
            {
                float t = (float)i / sampleRate;
                float white = (float)(rng.NextDouble() * 2.0 - 1.0);

                // Heavy hollow steel door body thump at t=0.02s
                float thump = 0f;
                if (t >= 0.015f)
                {
                    float dt = t - 0.015f;
                    float env = Mathf.Exp(-dt * 24f);
                    float pitchDrop = 92f * Mathf.Exp(-dt * 18f) + 46f;
                    lpLow += (white - lpLow) * 0.045f;
                    thump = (Mathf.Sin(twoPi * pitchDrop * dt) * 0.65f +
                             Mathf.Sin(twoPi * 155f * dt) * 0.25f * Mathf.Exp(-dt * 42f) +
                             lpLow * 0.70f) * env;
                }

                // Crisp two-stage door latch clack at t=0.02s and t=0.055s
                float latch = 0f;
                lpMid += (white - lpMid) * 0.28f;
                if (t >= 0.018f && t < 0.09f)
                    latch += lpMid * Mathf.Exp(-(t - 0.018f) * 95f) * 0.55f;
                if (t >= 0.052f && t < 0.14f)
                    latch += (Mathf.Sin(twoPi * 680f * (t - 0.052f)) * 0.25f + lpMid * 0.45f) * Mathf.Exp(-(t - 0.052f) * 75f);

                float s = (thump * 0.85f + latch * 0.55f);
                if (i < 120) s *= i / 120f;
                else if (i > total - 600) s *= (total - i) / 600f;
                data[i] = Mathf.Clamp(s, -0.88f, 0.88f);
            }

            var clip = AudioClip.Create("CotR_VintageCarDoorShut", total, 1, sampleRate, false);
            clip.hideFlags = HideFlags.DontUnloadUnusedAsset;
            clip.SetData(data, 0);
            return clip;
        }

        /// <summary>
        /// Synthesizes a 4.50s vintage 1930s-1940s motorcar ignition &amp; pull-out cue:
        /// ignition switch click (0.00-0.14s) -> rhythmic 4-stroke starter cranking (0.14-1.08s) ->
        /// combustion catch &amp; warm low-RPM idle purr (1.08-1.55s) -> gear engagement clunk (1.55-1.72s) ->
        /// smooth acceleration rev &amp; rolling tires out of the Garage (1.72-4.30s).
        /// </summary>
        private static AudioClip CreateCarEngineStartAndDriveClip()
        {
            const int sampleRate = 22050;
            const float seconds = 4.50f;
            int total = (int)(sampleRate * seconds);
            var data = new float[total];
            var rng = new System.Random(8843);

            double crankPhase = 0.0;
            double starterPhase = 0.0;
            double engPhase = 0.0;
            float lpExhaust = 0f;
            float lpTire = 0f;
            float lpMech = 0f;
            double twoPi = Math.PI * 2.0;

            for (int i = 0; i < total; i++)
            {
                float t = (float)i / sampleRate;
                float white = (float)(rng.NextDouble() * 2.0 - 1.0);
                float sample = 0f;

                // 1. Ignition switch click (0.00 - 0.14s)
                if (t < 0.14f)
                {
                    lpMech += (white - lpMech) * 0.35f;
                    float clickEnv = Mathf.Exp(-t * 65f);
                    sample += (Mathf.Sin((float)(twoPi * 920.0 * t)) * 0.18f + lpMech * 0.42f) * clickEnv;
                }

                // 2. Starter motor rhythmic cranking (0.14 - 1.12s)
                if (t >= 0.14f && t < 1.14f)
                {
                    float u = (t - 0.14f) / 1.00f;
                    float fadeIn = Mathf.Clamp01((t - 0.14f) / 0.06f);
                    float fadeOut = t > 1.04f ? Mathf.Clamp01((1.14f - t) / 0.10f) : 1f;

                    double crankHz = 3.7 + 0.85 * u; // slightly speeds up into catch
                    crankPhase += twoPi * crankHz / sampleRate;
                    double compRaw = 0.5 - 0.5 * Math.Cos(crankPhase);
                    float compPulse = (float)Math.Pow(Math.Max(0.0, compRaw), 1.45);

                    // 6V/12V electric starter whine dips in pitch under each cylinder compression peak
                    double whineHz = 205.0 - 38.0 * compPulse + 18.0 * u;
                    starterPhase += twoPi * whineHz / sampleRate;
                    float whine = (float)(Math.Sin(starterPhase) * 0.55 + Math.Sin(starterPhase * 2.0) * 0.28 + Math.Sin(starterPhase * 3.0) * 0.12);

                    lpExhaust += (white - lpExhaust) * 0.065f;
                    float chug = (float)(Math.Sin(crankPhase * 12.0) * 0.22 + lpExhaust * 0.95) * (0.28f + 0.72f * compPulse);

                    sample += (whine * 0.24f * (0.55f + 0.45f * (1f - compPulse)) + chug * 0.58f) * fadeIn * fadeOut;
                }

                // 3. Engine combustion catch -> warm vintage idle -> smooth acceleration out of Garage (1.06 - 4.40s)
                if (t >= 1.06f)
                {
                    float et = t - 1.06f;
                    float catchEnv = Mathf.Clamp01(et / 0.09f);
                    float tailFade = t > 3.45f ? Mathf.Clamp01((4.40f - t) / 0.95f) : 1f;

                    // Firing frequency curve (4-cyl vintage inline engine):
                    // catch flare ~39 Hz -> settles to warm loping idle ~24 Hz -> smooth pull-out rev up to ~48 Hz!
                    double fireHz;
                    float throttle;
                    if (et < 0.52f)
                    {
                        float k = et / 0.52f;
                        fireHz = 24.5 + 16.5 * Math.Exp(-k * 4.2);
                        throttle = 0.55f + 0.45f * (float)Math.Exp(-k * 3.8);
                    }
                    else
                    {
                        float du = Mathf.Clamp01((t - 1.62f) / 2.25f);
                        float revCurve = du * du * (3f - 2f * du);
                        fireHz = 24.5 + 24.0 * revCurve;
                        throttle = 0.52f + 0.48f * revCurve;
                    }

                    // Gentle vintage carburetor lope at idle
                    double lope = 1.0 + 0.035 * Math.Sin(twoPi * 2.8 * et);
                    engPhase += twoPi * (fireHz * lope) / sampleRate;

                    // Warm multi-harmonic internal combustion exhaust waveform (soft-clipped for throaty warmth)
                    double rawEng =
                        Math.Sin(engPhase) * 0.52 +
                        Math.Sin(engPhase * 2.0 + 0.35) * 0.36 +
                        Math.Sin(engPhase * 3.0 + 0.80) * 0.22 +
                        Math.Sin(engPhase * 4.0 + 1.20) * 0.14 +
                        Math.Sin(engPhase * 6.0 + 0.40) * 0.07;
                    float engineTone = (float)Math.Tanh(rawEng * (1.25 + 0.55 * throttle));

                    // Warm exhaust breath + low mechanical rattle
                    lpExhaust += (white - lpExhaust) * (0.045f + 0.035f * throttle);
                    float pulseMod = 0.65f + 0.35f * (float)Math.Sin(engPhase);
                    float exhaustRumble = lpExhaust * pulseMod * (0.45f + 0.35f * throttle);

                    // Catch combustion cough burst right at ignition (1.06 - 1.24s)
                    float catchBurst = et < 0.20f ? Mathf.Exp(-et * 18f) * 0.38f * lpExhaust : 0f;

                    sample += (engineTone * (0.34f + 0.18f * throttle) + exhaustRumble * 0.52f + catchBurst) * catchEnv * tailFade;
                }

                // 4. Solid mechanical gear-engagement clunk right before rolling forward (1.54 - 1.74s)
                if (t >= 1.54f && t < 1.76f)
                {
                    float gt = t - 1.54f;
                    float genv = Mathf.Exp(-gt * 28f);
                    sample += (Mathf.Sin((float)(twoPi * 72.0 * gt)) * 0.32f +
                               Mathf.Sin((float)(twoPi * 195.0 * gt)) * 0.18f * Mathf.Exp(-gt * 45f)) * genv;
                }

                // 5. Subtle rubber-on-concrete rolling rumble once moving (1.62 - 4.30s)
                if (t >= 1.62f && t < 4.35f)
                {
                    float mu = Mathf.Clamp01((t - 1.62f) / 1.40f);
                    float mfOut = t > 3.50f ? Mathf.Clamp01((4.35f - t) / 0.85f) : 1f;
                    lpTire += (white - lpTire) * 0.028f;
                    sample += lpTire * 0.42f * mu * mfOut;
                }

                if (i < 160) sample *= i / 160f;
                else if (i > total - 1200) sample *= (total - i) / 1200f;
                data[i] = Mathf.Clamp(sample * 0.92f, -0.88f, 0.88f);
            }

            var clip = AudioClip.Create("CotR_VintageCarEngineStartDrive", total, 1, sampleRate, false);
            clip.hideFlags = HideFlags.DontUnloadUnusedAsset;
            clip.SetData(data, 0);
            return clip;
        }

        private static bool IsGarageDoorOpen(Transform garageRoom)
        {
            if (garageRoom == null) return false;

            // Check 1: Vanilla Garage Collider is disabled or lifted once the door rolls up!
            var garCol = garageRoom.Find("_GAMEPLAY/Garage Door L1/Garage Collider");
            if (garCol != null)
            {
                if (!garCol.gameObject.activeInHierarchy) return true;
                var c = garCol.GetComponent<Collider>();
                if (c != null && !c.enabled) return true;
                if (garCol.localPosition.y > 2.4f) return true;
            }

            // Check 2: Animated door bone rises when open
            var doorBone = garageRoom.Find("_GAMEPLAY/Garage Door L1/Garage door_rig/Door");
            if (doorBone != null && doorBone.localPosition.y > 0.015f)
                return true;

            // Check 3: Vanilla Garage Door L1 Animator state or Garage Facade REAL active
            var facadeReal = garageRoom.Find("_GAMEPLAY/Garage Facade/Garage Facade REAL");
            if (facadeReal != null && facadeReal.gameObject.activeInHierarchy)
            {
                var facadeFake = garageRoom.Find("_GAMEPLAY/Garage Facade/Garage Facade FAKE");
                if (facadeFake == null || !facadeFake.gameObject.activeInHierarchy)
                    return true;
            }

            return false;
        }

        private void UpdateReddingtonCarReturnInteraction()
        {
            if (!ArrivedByCarToday || _reddingtonCarRoot == null || !_reddingtonCarRoot.activeInHierarchy)
            {
                NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                return;
            }

            if (NativeBlueprintUi.HasActiveModal ||
                NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen() ||
                NativeDocumentHelper.IsDocumentOpen())
            {
                NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                return;
            }

            if (_cachedMainCam == null || !_cachedMainCam.isActiveAndEnabled)
                _cachedMainCam = ExpansionSceneCache.GetFirstPersonCamera();
            var cam = _cachedMainCam;
            if (cam == null) return;

            if ((cam.transform.position - _reddingtonCarRoot.transform.position).sqrMagnitude > 25.0f)
            {
                NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                return;
            }

            bool hitCar = false;
            var carRay = cam.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
            bool carRayHit = Physics.Raycast(carRay, out var hit, 4.2f, 1 << 10, QueryTriggerInteraction.Collide);
            if (!carRayHit && BluePrinceFramework.Interaction.ExpansionInputService.IsControllerActive())
                carRayHit = Physics.SphereCast(carRay, 0.24f, out hit, 4.2f, 1 << 10, QueryTriggerInteraction.Collide);
            if (carRayHit && hit.transform != null && hit.transform.name == TagReddingtonCar)
                hitCar = true;

            NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, hitCar, CarKeysCursorIndex);
            if (hitCar)
                BluePrinceFramework.Interaction.WorldHoverMagnet.SetActiveTarget(HoverCursorKey, hit.collider);
            else
                BluePrinceFramework.Interaction.WorldHoverMagnet.ClearTarget(HoverCursorKey);

            if (hitCar && (Input.GetMouseButtonDown(0) || Input.GetKeyDown(KeyCode.E) || BluePrinceFramework.Interaction.ExpansionInputService.IsWorldInteractDown()))
            {
                NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                BluePrinceFramework.Interaction.WorldHoverMagnet.ClearTarget(HoverCursorKey);
                BeginReddingtonCarReturnSequence();
            }
        }

        private static Transform FindActiveGarageRoom()
        {
            var pool = ExpansionSceneCache.GetRoomSpawnPools();
            if (pool != null)
            {
                Transform pt = pool.transform;
                for (int i = 0; i < pt.childCount; i++)
                {
                    var ch = pt.GetChild(i);
                    if (ch != null && ch.gameObject.activeInHierarchy &&
                        ch.name.IndexOf("Garage", StringComparison.OrdinalIgnoreCase) >= 0)
                        return ch;
                }
            }

            var gm = GridManager.Instance;
            var list = gm?.InstantiatedRoomList;
            if (list != null)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var r = list[i];
                    if (r != null && r.gameObject.activeInHierarchy &&
                        r.name.IndexOf("Garage", StringComparison.OrdinalIgnoreCase) >= 0)
                        return r.transform;
                }
            }
            return null;
        }

        // ====================================================================
        // Anne Babbage's Native 3D Morning Letters & Driver's License Unlock
        // ====================================================================

        private enum AnneMorningLetterKind
        {
            None = 0,
            WaitForDayRollover = 1,
            RescueNoLicense = 2,      // Variant 1: day after calling it a day in Reddington (Red Rook NOT shattered)
            RescueWithLicense = 3,    // Variant 2: day after calling it a day in Reddington (Red Rook shattered)
            FollowUpWithLicense = 4   // Variant 3: day after shattering Red Rook (having visited Reddington in the past)
        }

        private void EnsureEndOfDayRefsCached()
        {
            if (_cachedEndOfDayChecksGo == null || _cachedEndOfDayHistoryGo == null)
            {
                var uiCam = GameBridge.FindSceneObject("UI OVERLAY CAM");
                if (uiCam != null)
                {
                    if (_cachedEndOfDayChecksGo == null)
                        _cachedEndOfDayChecksGo = uiCam.transform.Find("END OF DAYS CHECKS")?.gameObject;
                    if (_cachedEndOfDayHistoryGo == null)
                        _cachedEndOfDayHistoryGo = uiCam.transform.Find("END OF DAY | HISTORY")?.gameObject;
                }
            }

            if (_cachedDayFsm == null)
            {
                var dayGo = GameBridge.FindSceneObject("DAY");
                if (dayGo != null)
                    _cachedDayFsm = dayGo.GetComponent<PlayMakerFSM>();
            }
        }

        private bool IsEndOfDayTriggered()
        {
            if (_cachedEndOfDayChecksGo != null && _cachedEndOfDayChecksGo.activeInHierarchy)
                return true;
            if (_cachedEndOfDayHistoryGo != null && _cachedEndOfDayHistoryGo.activeInHierarchy)
                return true;

            if (_cachedDayFsm != null)
            {
                string st = _cachedDayFsm.ActiveStateName ?? "";
                if (string.Equals(st, "Reset Day", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(st, "Fade In Diary", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(st, "Save to Data Array", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private void CheckEndOfDayWhileInReddington()
        {
            if (!IsInReddington || _rescueEndedDayRecordedToday) return;
            var save = ExpansionSaveState.Current;
            if (save == null || save.DriversLicenseUnlocked) return;

            EnsureEndOfDayRefsCached();
            if (!IsEndOfDayTriggered()) return;

            _rescueEndedDayRecordedToday = true;
            save.HasVisitedReddington = true;

            bool redRookBroken = ExpandedChessManager.IsRedPieceShattered(ExpandedChessManager.TrialRedRook);
            if (!save.AnneReddingtonLetterRead || redRookBroken)
            {
                int curDay = Math.Max(1, GameBridge.Day());
                save.ReddingtonRescueEndedDay = curDay;
                save.AnneReddingtonLetterPending = true;
                ExpansionSaveState.Save();
                ExpansionCore.DebugInfo(
                    $"[Reddington] Day {curDay} ended while in Reddington -> armed Anne Babbage morning rescue letter for Day {curDay + 1} (redRookBroken={redRookBroken}).");
            }
            else
            {
                ExpansionSaveState.Save();
            }
        }

        private static bool HasVisitedReddingtonInPast(ExpansionSaveData save)
        {
            if (save == null) return false;
            return save.HasVisitedReddington ||
                   save.AnneReddingtonLetterRead ||
                   save.AnneReddingtonLetterPending ||
                   save.ReddingtonRescueEndedDay > 0 ||
                   save.ReddingtonValetMementoSlotUnlocked;
        }

        private static AnneMorningLetterKind EvaluateAnneMorningLetterDecision(
            ExpansionSaveData save,
            bool redRookBroken,
            int liveDay,
            bool canWaitForDayRollover,
            bool debugForce,
            out bool expiredStalePending)
        {
            expiredStalePending = false;
            if (save == null) return AnneMorningLetterKind.None;

            if (debugForce)
                return redRookBroken ? AnneMorningLetterKind.RescueWithLicense : AnneMorningLetterKind.RescueNoLicense;

            // Never spawn any of Anne's Reddington/License letters once the Driver's License is already owned.
            if (save.DriversLicenseUnlocked)
            {
                if (save.AnneReddingtonLetterPending || save.ReddingtonRescueEndedDay != 0)
                    expiredStalePending = true;
                return AnneMorningLetterKind.None;
            }

            bool hasVisited = HasVisitedReddingtonInPast(save);

            if (liveDay <= 0)
                return canWaitForDayRollover ? AnneMorningLetterKind.WaitForDayRollover : AnneMorningLetterKind.None;

            // Wait briefly right after dawn if Global Persistent Manager DAY hasn't incremented from N -> N+1 yet.
            bool waitingForRescueNextDay = save.ReddingtonRescueEndedDay > 0 && liveDay <= save.ReddingtonRescueEndedDay;
            bool waitingForRookNextDay = redRookBroken && hasVisited && save.RedRookShatteredDay > 0 && liveDay <= save.RedRookShatteredDay;
            if ((waitingForRescueNextDay || waitingForRookNextDay) && canWaitForDayRollover)
                return AnneMorningLetterKind.WaitForDayRollover;

            // Variants 1 & 2: strictly the day immediately after calling it a day in Reddington.
            if (save.ReddingtonRescueEndedDay > 0)
            {
                if (liveDay == save.ReddingtonRescueEndedDay + 1)
                    return redRookBroken ? AnneMorningLetterKind.RescueWithLicense : AnneMorningLetterKind.RescueNoLicense;

                if (liveDay > save.ReddingtonRescueEndedDay + 1)
                {
                    // Previous morning's rescue window passed unread -> expire rescue flag and allow Variant 3 below.
                    expiredStalePending = true;
                }
            }
            else if (save.AnneReddingtonLetterPending)
            {
                // Backward-compatible migration for saves created before ReddingtonRescueEndedDay existed.
                return redRookBroken ? AnneMorningLetterKind.RescueWithLicense : AnneMorningLetterKind.RescueNoLicense;
            }

            // Variant 3: day after defeating the Red Rook, if Simon has visited Reddington at least once in the past.
            if (redRookBroken && hasVisited && (save.RedRookShatteredDay <= 0 || liveDay > save.RedRookShatteredDay))
                return AnneMorningLetterKind.FollowUpWithLicense;

            return AnneMorningLetterKind.None;
        }

        private void TrySpawnAnneMorningLetter()
        {
            if (!ExpansionSaveState.IsSlotLoaded && !_debugForceSpawnAnneLetter)
                return;

            var save = ExpansionSaveState.Current;
            bool redRookBroken = ExpandedChessManager.IsRedPieceShattered(ExpandedChessManager.TrialRedRook);
            int liveDay = GameBridge.Day();
            bool canWait = Time.unscaledTime < _letterDayPollUntil;

            var decision = EvaluateAnneMorningLetterDecision(
                save,
                redRookBroken,
                liveDay,
                canWait,
                _debugForceSpawnAnneLetter,
                out bool expiredStalePending);

            if (expiredStalePending)
            {
                save.AnneReddingtonLetterPending = false;
                save.ReddingtonRescueEndedDay = 0;
                ExpansionSaveState.Save();
            }

            if (decision == AnneMorningLetterKind.WaitForDayRollover)
            {
                _nextLetterSpawnAttempt = Time.unscaledTime + 0.35f;
                return;
            }

            if (decision == AnneMorningLetterKind.None)
            {
                _debugForceSpawnAnneLetter = false;
                _anneLetterSpawnedToday = true;
                return;
            }

            var entranceHall = ExpansionSceneCache.GetEntranceHall();
            var gameplay = entranceHall != null ? entranceHall.transform.Find("_GAMEPLAY") : null;
            if (gameplay == null) return;

            if (decision == AnneMorningLetterKind.RescueNoLicense || decision == AnneMorningLetterKind.RescueWithLicense)
            {
                bool letterIncludesLicense = (decision == AnneMorningLetterKind.RescueWithLicense);
                var doc = BuildAnneRescueLetterDocument(letterIncludesLicense);
                if (doc == null) return;

                var prop = NativeDocumentHelper.SpawnTableLetterProp(
                    AnneRescueDocName,
                    gameplay,
                    AnneLetterLocalPos,
                    AnneLetterLocalEuler,
                    coverLabel: "Anne Babbage");
                if (prop == null) return;

                bool capturedIncludesLicense = letterIncludesLicense;
                NativeDocumentHelper.RegisterOnOpenedCallback(AnneRescueDocName, () =>
                {
                    ExpansionSaveState.Current.AnneReddingtonLetterPending = false;
                    ExpansionSaveState.Current.ReddingtonRescueEndedDay = 0;
                    ExpansionSaveState.Current.AnneReddingtonLetterRead = true;
                    if (capturedIncludesLicense && !ExpansionSaveState.Current.DriversLicenseUnlocked)
                    {
                        PermanentUnlockManager.PersistUnlock(DriversLicenseUnlockId, saveNow: false);
                        _pendingDriversLicenseShowcase = true;
                        _pendingDriversLicensePermBanner = true;
                    }
                    ExpansionSaveState.Save();
                });

                _debugForceSpawnAnneLetter = false;
                _anneLetterSpawnedToday = true;
                ExpansionCore.DebugInfo(
                    $"[Reddington] Spawned Anne Babbage rescue letter on Entrance Hall table (day={liveDay}, includesLicense={letterIncludesLicense}).");
            }
            else if (decision == AnneMorningLetterKind.FollowUpWithLicense)
            {
                var doc = BuildAnneLicenseFollowUpDocument();
                if (doc == null) return;

                var prop = NativeDocumentHelper.SpawnTableLetterProp(
                    AnneLicenseFollowUpDocName,
                    gameplay,
                    AnneLetterLocalPos,
                    AnneLetterLocalEuler,
                    coverLabel: "Driver's License");
                if (prop == null) return;

                NativeDocumentHelper.RegisterOnOpenedCallback(AnneLicenseFollowUpDocName, () =>
                {
                    ExpansionSaveState.Current.AnneReddingtonLetterPending = false;
                    ExpansionSaveState.Current.ReddingtonRescueEndedDay = 0;
                    ExpansionSaveState.Current.AnneReddingtonLetterRead = true;
                    if (!ExpansionSaveState.Current.DriversLicenseUnlocked)
                    {
                        PermanentUnlockManager.PersistUnlock(DriversLicenseUnlockId, saveNow: false);
                        _pendingDriversLicenseShowcase = true;
                        _pendingDriversLicensePermBanner = true;
                    }
                    ExpansionSaveState.Save();
                });

                _debugForceSpawnAnneLetter = false;
                _anneLetterSpawnedToday = true;
                ExpansionCore.DebugInfo($"[Reddington] Spawned Anne Babbage Driver's License follow-up letter on Entrance Hall table (day={liveDay}).");
            }
        }

        private static GameObject BuildAnneRescueLetterDocument(bool redRookBroken, string docNameOverride = null)
        {
            string[] pages = redRookBroken
                ? new[]
                {
                    "Master Simon,\n\n" +
                    "I nearly stopped breathing when the town constable telephoned the estate last evening to say you had been found fast asleep in the market square of Reddington.\n\n" +
                    "I drove down at once and carried you back to your tent before dawn so you would not catch your death in the mountain wind.",

                    "I cannot imagine how you made your way down into the village without a carriage, nor why you did not simply knock at any door along the square for shelter.\n\n" +
                    "Since the Fenn police patrols have curiously vanished from the Reddington roads as of last night, I took the liberty of enclosing a provisional Driver's License in this envelope.\n\n" +
                    "Should you ever open the Garage, please take the estate car rather than wandering down the ridge again.\n\n— Anne Babbage"
                }
                : new[]
                {
                    "Master Simon,\n\n" +
                    "I nearly stopped breathing when the town constable telephoned the estate last evening to say you had been found fast asleep in the market square of Reddington.\n\n" +
                    "I drove down at once and carried you back to your tent before dawn so you would not catch your death in the mountain wind.",

                    "I cannot imagine how you made your way down into the village without a carriage, nor why you did not simply ask someone on the square for a ride home.\n\n" +
                    "I would gladly arrange a Driver's License for you so you might use the estate car whenever the Garage is open — if only the Fenn police weren't so watchful along the mountain roads.\n\n" +
                    "Please stay within the grounds until things grow quieter.\n\n— Anne Babbage"
                };

            return NativeDocumentHelper.CreateMultiPageLetter(
                docNameOverride ?? AnneRescueDocName,
                pages,
                magnifiedSecrets: null,
                magFov: 11.0f,
                includeLetterheadOnPage1: true,
                preferredFontHint: "babbage");
        }

        private static GameObject BuildAnneLicenseFollowUpDocument()
        {
            string[] pages =
            {
                "Master Simon,\n\n" +
                "Good news from the valley road — the Fenn police checkpoints outside Mount Holly were withdrawn overnight, and the roads toward Reddington are quiet at last.\n\n" +
                "As promised, I have enclosed your Driver's License with this note. Whenever the Garage is open, you may take the estate car down to Reddington and drive yourself safely back before nightfall.\n\n" +
                "Do try to keep the fenders off the stone walls.\n\n— Anne Babbage"
            };

            return NativeDocumentHelper.CreateMultiPageLetter(
                AnneLicenseFollowUpDocName,
                pages,
                magnifiedSecrets: null,
                magFov: 11.0f,
                includeLetterheadOnPage1: true,
                preferredFontHint: "babbage");
        }

#if DEBUG
        private void RegisterReddingtonGarageDebugEntries()
        {
            const string rescueRookDoc = AnneRescueDocName + " (RedRook)";
            DebugTools.DebugInspectorRegistry.RegisterDocument(
                "Anne's Reddington Rescue Letter (Roads Patrolled)",
                AnneRescueDocName,
                () => BuildAnneRescueLetterDocument(redRookBroken: false) != null &&
                      NativeDocumentHelper.OpenVirtualDocument(AnneRescueDocName, closeBlueprintMenuFirst: false),
                order: 240,
                sourceFile: "ReddingtonZoneController.GarageCar.cs",
                sourceMethod: "BuildAnneRescueLetterDocument(false)");

            DebugTools.DebugInspectorRegistry.RegisterDocument(
                "Anne's Reddington Rescue Letter (With License)",
                rescueRookDoc,
                () => BuildAnneRescueLetterDocument(redRookBroken: true, docNameOverride: rescueRookDoc) != null &&
                      NativeDocumentHelper.OpenVirtualDocument(rescueRookDoc, closeBlueprintMenuFirst: false),
                order: 241,
                sourceFile: "ReddingtonZoneController.GarageCar.cs",
                sourceMethod: "BuildAnneRescueLetterDocument(true)");

            DebugTools.DebugInspectorRegistry.RegisterDocument(
                "Anne's Driver's License Follow-Up Letter",
                AnneLicenseFollowUpDocName,
                () => BuildAnneLicenseFollowUpDocument() != null &&
                      NativeDocumentHelper.OpenVirtualDocument(AnneLicenseFollowUpDocName, closeBlueprintMenuFirst: false),
                order: 242,
                sourceFile: "ReddingtonZoneController.GarageCar.cs",
                sourceMethod: "BuildAnneLicenseFollowUpDocument");
        }

        /// <summary>
        /// Pure in-memory verification of all 3 Anne Babbage morning letter variants and edge cases
        /// (never mutates save state on disk).
        /// </summary>
        public static string DebugAuditAnneLetterStateMachine()
        {
            var failures = new List<string>();
            void Check(string label, AnneMorningLetterKind expected, bool expectedExpired, ExpansionSaveData data, bool rookBroken, int liveDay, bool canWait = false, bool debugForce = false)
            {
                var actual = EvaluateAnneMorningLetterDecision(data, rookBroken, liveDay, canWait, debugForce, out bool expired);
                if (actual != expected || expired != expectedExpired)
                    failures.Add($"{label}: got ({actual}, expired={expired}), expected ({expected}, expired={expectedExpired})");
            }

            // 1. Variant 1: day after ending day in Reddington, Red Rook NOT broken
            Check("V1_NextDay_NoRook", AnneMorningLetterKind.RescueNoLicense, false,
                new ExpansionSaveData { HasVisitedReddington = true, AnneReddingtonLetterPending = true, ReddingtonRescueEndedDay = 10 },
                rookBroken: false, liveDay: 11);

            // 2. Variant 2: day after ending day in Reddington, Red Rook ALREADY broken
            Check("V2_NextDay_WithRook", AnneMorningLetterKind.RescueWithLicense, false,
                new ExpansionSaveData { HasVisitedReddington = true, AnneReddingtonLetterPending = true, ReddingtonRescueEndedDay = 10, RedRookShatteredDay = 8 },
                rookBroken: true, liveDay: 11);

            // 3. Variant 2 priority when Red Rook broken on SAME day as ending day in Reddington
            Check("V2_SameDayRookAndRescue", AnneMorningLetterKind.RescueWithLicense, false,
                new ExpansionSaveData { HasVisitedReddington = true, AnneReddingtonLetterPending = true, ReddingtonRescueEndedDay = 10, RedRookShatteredDay = 10 },
                rookBroken: true, liveDay: 11);

            // 4. Variant 3: day after defeating Red Rook, visited Reddington in past & read V1
            Check("V3_DayAfterRook_ReadV1", AnneMorningLetterKind.FollowUpWithLicense, false,
                new ExpansionSaveData { HasVisitedReddington = true, AnneReddingtonLetterRead = true, RedRookShatteredDay = 12 },
                rookBroken: true, liveDay: 13);

            // 5. Variant 3: day after defeating Red Rook, visited Reddington in past & IGNORED V1 on Day 11 (expires stale rescue!)
            Check("V3_DayAfterRook_IgnoredV1", AnneMorningLetterKind.FollowUpWithLicense, true,
                new ExpansionSaveData { HasVisitedReddington = true, AnneReddingtonLetterPending = true, ReddingtonRescueEndedDay = 10, RedRookShatteredDay = 12 },
                rookBroken: true, liveDay: 13);

            // 6. Variant 3: visited Reddington (did NOT call it a day there, e.g. Mandate 2nd glider back) + beat Red Rook earlier
            Check("V3_VisitedNoSleepInTown", AnneMorningLetterKind.FollowUpWithLicense, false,
                new ExpansionSaveData { HasVisitedReddington = true, RedRookShatteredDay = 8 },
                rookBroken: true, liveDay: 11);

            // 7. No letter if Red Rook defeated but NEVER visited Reddington
            Check("None_RookOnlyNeverVisited", AnneMorningLetterKind.None, false,
                new ExpansionSaveData { HasVisitedReddington = false, RedRookShatteredDay = 8 },
                rookBroken: true, liveDay: 9);

            // 8. No letter if Driver's License ALREADY owned (even with stale pending flag!)
            Check("None_LicenseOwned", AnneMorningLetterKind.None, true,
                new ExpansionSaveData { HasVisitedReddington = true, AnneReddingtonLetterPending = true, ReddingtonRescueEndedDay = 10, DriversLicenseUnlocked = true },
                rookBroken: true, liveDay: 11);

            // 9. WaitForDayRollover while dawn FSM hasn't incremented DAY from 10 -> 11 yet
            Check("Wait_DawnRollover", AnneMorningLetterKind.WaitForDayRollover, false,
                new ExpansionSaveData { HasVisitedReddington = true, AnneReddingtonLetterPending = true, ReddingtonRescueEndedDay = 10 },
                rookBroken: false, liveDay: 10, canWait: true);

            // 10. Reloaded same day after dawn wait expires -> None (do NOT spawn tomorrow's letter today)
            Check("None_SameDayReload", AnneMorningLetterKind.None, false,
                new ExpansionSaveData { HasVisitedReddington = true, AnneReddingtonLetterPending = true, ReddingtonRescueEndedDay = 10 },
                rookBroken: false, liveDay: 10, canWait: false);

            // 11. Legacy save compatibility (AnneReddingtonLetterPending=true, ReddingtonRescueEndedDay=0)
            Check("Legacy_PendingNoDay", AnneMorningLetterKind.RescueNoLicense, false,
                new ExpansionSaveData { AnneReddingtonLetterPending = true, ReddingtonRescueEndedDay = 0 },
                rookBroken: false, liveDay: 15);

            // 12. Never spawn Variant 3 on the SAME day Red Rook was shattered
            Check("None_SameDayRookShattered", AnneMorningLetterKind.None, false,
                new ExpansionSaveData { HasVisitedReddington = true, AnneReddingtonLetterRead = true, RedRookShatteredDay = 12 },
                rookBroken: true, liveDay: 12, canWait: false);

            // 13. Live End-Of-Day refs sanity (confirm /UI OVERLAY CAM/END OF DAYS CHECKS, END OF DAY | HISTORY, /DAY all resolve!)
            bool eodRefsOk = false;
            if (_instance != null)
            {
                _instance.EnsureEndOfDayRefsCached();
                eodRefsOk = _instance._cachedEndOfDayChecksGo != null &&
                            _instance._cachedEndOfDayHistoryGo != null &&
                            _instance._cachedDayFsm != null;
                if (!eodRefsOk)
                    failures.Add($"EodRefsMissing(checks={_instance._cachedEndOfDayChecksGo != null}, history={_instance._cachedEndOfDayHistoryGo != null}, dayFsm={_instance._cachedDayFsm != null})");
            }

            return failures.Count == 0
                ? $"PASS (12/12 state cases + EOD refs={eodRefsOk})"
                : $"FAIL ({failures.Count}): " + string.Join(" | ", failures);
        }
#endif

    }
}
