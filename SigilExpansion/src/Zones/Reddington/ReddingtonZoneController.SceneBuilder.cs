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
        // Zone Builder: Meshes, Colliders, Lighting, Weather & Ambient Audio
        // ====================================================================

        private void EnsureZoneBuilt()
        {
            if (_zoneRoot != null) return;

            if (_uploadedParts == null)
            {
                if (_parsedParts == null)
                {
                    if (_parseTask == null) EnsureBackgroundParseStarted();
                    _parseTask.Wait();
                }

                _uploadedParts = new Dictionary<string, UploadedPartMesh>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in _parsedParts)
                {
                    var up = UploadPartMesh(kv.Value);
                    if (up != null) _uploadedParts[kv.Key] = up;
                }
            }

            EnsureReddingtonVanillaPacksBuilt();

            var masterMat = FindBequestMasterMaterial();
            EnsureOutlineMaterial();

            _zoneRoot = new GameObject("CotR_ReddingtonZone");
            _zoneRoot.transform.position = ReddingtonOrigin;
            _zoneRoot.SetActive(false);

            // Relocated Valet Estate pivot (tucked off Mainway up the quiet West Upper Alley offshoot!)
            var valetRoot = new GameObject("CotR_Reddington_ValetEstate");
            valetRoot.transform.SetParent(_zoneRoot.transform, false);
            valetRoot.transform.localPosition = new Vector3(ValetOffsetX, 0f, 0f);

            for (int i = 0; i < ObjParts.Length; i++)
            {
                string part = ObjParts[i];
                if (!_uploadedParts.TryGetValue(part, out var up)) continue;
                bool isValetPart = part == "reddington_valet_exterior" || part == "reddington_valet_interior";
                var go = SpawnPartGameObject(up, isValetPart ? valetRoot.transform : _zoneRoot.transform, masterMat);
                if (part == "reddington_giftshop_closed") _giftShopClosedGo = go;
                else if (part == "reddington_giftshop_open") _giftShopOpenGo = go;
            }

            SpawnValetVanillaProps(valetRoot.transform, masterMat);
            SpawnOutdoorVanillaProps(_zoneRoot.transform, masterMat);
            if (_giftShopOpenGo != null)
                SpawnGiftShopVanillaProps(_giftShopOpenGo.transform, masterMat);
            BuildVanillaBackdropCutouts(_zoneRoot.transform);
            BuildMainwayBazaarShadowVeils(_zoneRoot.transform);
            if (_valetInteriorNeedsSouthJamb)
                BuildValetDoorwaySouthJambPatch(valetRoot.transform, masterMat);
            BuildValetHearthFireFx(valetRoot.transform);
            BuildWalkableAndPerimeterColliders(_zoneRoot.transform, valetRoot.transform);
            BuildReddingtonShopTriggers(_zoneRoot.transform);
            BuildReddingtonNewspaperTrigger(_zoneRoot.transform);
            BuildZoneLighting(_zoneRoot.transform, valetRoot.transform);
            BuildValetPuzzleObjects(_zoneRoot.transform, valetRoot.transform, masterMat);
            BuildWeatherParticles(_zoneRoot.transform);
            BuildAmbienceAudio(_zoneRoot.transform, valetRoot.transform);
        }

        /// <summary>
        /// Spawns Hartley's House curated vanilla Blue Prince furniture &amp; decor pack (pre-extracted from
        /// Bedroom, Spare room, Room 46, Nook, Drawing Room, Throne Room, underground_bundle &amp; sharedassets2
        /// with intact UV1 Color_Atlas, UV2 Bequest crosshatching, and paired OUT_* outline hulls) bound
        /// directly to Blue Prince's live native shared materials. Zero Addressables stalls, 100% crash-proof!
        /// </summary>
        private static void SpawnValetVanillaProps(Transform zoneRoot, Material masterMat)
        {
            if (_uploadedValetPropsMain == null && _parsedValetPropsMain != null)
                _uploadedValetPropsMain = UploadPartMesh(_parsedValetPropsMain);
            if (_uploadedValetPropsOut == null && _parsedValetPropsOut != null)
                _uploadedValetPropsOut = UploadPartMesh(_parsedValetPropsOut);

            if (_uploadedValetPropsMain == null || _uploadedValetPropsMain.MainMesh == null)
            {
                ExpansionCore.Log.Warning("[Reddington] Embedded valet vanilla props mesh unavailable.");
                return;
            }

            EnsureValetVanillaMaterialCache();
            EnsureOutlineMaterial();

            var propsRoot = new GameObject("Reddington_ValetVanillaProps");
            propsRoot.transform.SetParent(zoneRoot, false);

            var mainGo = new GameObject("ValetProps_Main");
            mainGo.transform.SetParent(propsRoot.transform, false);
            mainGo.AddComponent<MeshFilter>().sharedMesh = _uploadedValetPropsMain.MainMesh;

            var mats = new Material[_uploadedValetPropsMain.MatNames.Count];
            for (int i = 0; i < _uploadedValetPropsMain.MatNames.Count; i++)
            {
                string mn = _uploadedValetPropsMain.MatNames[i];
                if (_vanillaMatCache.TryGetValue(mn, out var liveMat) && liveMat != null)
                {
                    mats[i] = liveMat;
                }
                else if (mn.IndexOf("LIGHT", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    mats[i] = GetOrCreateReddingtonMaterial("glow_amber", masterMat);
                }
                else if (masterMat != null)
                {
                    mats[i] = masterMat;
                }
                else
                {
                    mats[i] = GetOrCreateReddingtonMaterial("plaster_cream", masterMat);
                }
            }
            var mr = mainGo.AddComponent<MeshRenderer>();
            mr.sharedMaterials = mats;
            mr.shadowCastingMode = ShadowCastingMode.On;
            mr.receiveShadows = true;

            if (_uploadedValetPropsOut != null && _uploadedValetPropsOut.MainMesh != null)
            {
                var outGo = new GameObject("ValetProps_OUT");
                int noLightLayer = LayerMask.NameToLayer("NO LIGHT");
                if (noLightLayer >= 0) outGo.layer = noLightLayer;
                outGo.transform.SetParent(propsRoot.transform, false);
                outGo.AddComponent<MeshFilter>().sharedMesh = _uploadedValetPropsOut.MainMesh;
                var omr = outGo.AddComponent<MeshRenderer>();
                omr.sharedMaterial = _outlineMat;
                omr.shadowCastingMode = ShadowCastingMode.Off;
                omr.receiveShadows = false;
            }

            ExpansionCore.DebugInfo($"[Reddington] Spawned Hartley's House vanilla Bedroom-tier prop pack ({_uploadedValetPropsMain.MatNames.Count} native Bequest materials).");
        }

        /// <summary>
        /// Spawns Reddington's curated outdoor vanilla Blue Prince prop &amp; Secret Garden / Trading Post foliage pack
        /// (pre-extracted barrels, stacked flour sacks, crates, farm baskets, wooden buckets, broom, carved stone benches,
        /// patio chairs, Mt. Holly streetlamps, Cloister cypresses, oak trees, pine trees, climbing vines, potted shrubs,
        /// wildflowers &amp; grass tufts) bound to native &amp; static-calibrated Bequest materials.
        /// </summary>
        private static void SpawnOutdoorVanillaProps(Transform zoneRoot, Material masterMat)
        {
            if (_uploadedOutdoorPropsMain == null && _parsedOutdoorPropsMain != null)
                _uploadedOutdoorPropsMain = UploadPartMesh(_parsedOutdoorPropsMain);
            if (_uploadedOutdoorPropsOut == null && _parsedOutdoorPropsOut != null)
                _uploadedOutdoorPropsOut = UploadPartMesh(_parsedOutdoorPropsOut);

            if (_uploadedOutdoorPropsMain == null || _uploadedOutdoorPropsMain.MainMesh == null)
            {
                ExpansionCore.Log.Warning("[Reddington] Embedded outdoor vanilla props mesh unavailable.");
                return;
            }

            EnsureValetVanillaMaterialCache();
            EnsureOutlineMaterial();

            var propsRoot = new GameObject("Reddington_OutdoorVanillaProps");
            propsRoot.transform.SetParent(zoneRoot, false);

            var mainGo = new GameObject("OutdoorProps_Main");
            mainGo.transform.SetParent(propsRoot.transform, false);
            mainGo.AddComponent<MeshFilter>().sharedMesh = _uploadedOutdoorPropsMain.MainMesh;

            var mats = new Material[_uploadedOutdoorPropsMain.MatNames.Count];
            for (int i = 0; i < _uploadedOutdoorPropsMain.MatNames.Count; i++)
            {
                string mn = _uploadedOutdoorPropsMain.MatNames[i];
                mats[i] = ResolveOutdoorVanillaMaterial(mn, masterMat);
            }
            var mr = mainGo.AddComponent<MeshRenderer>();
            mr.sharedMaterials = mats;
            mr.shadowCastingMode = ShadowCastingMode.On;
            mr.receiveShadows = true;

            if (_uploadedOutdoorPropsOut != null && _uploadedOutdoorPropsOut.MainMesh != null)
            {
                var outGo = new GameObject("OutdoorProps_OUT");
                int noLightLayer = LayerMask.NameToLayer("NO LIGHT");
                if (noLightLayer >= 0) outGo.layer = noLightLayer;
                outGo.transform.SetParent(propsRoot.transform, false);
                outGo.AddComponent<MeshFilter>().sharedMesh = _uploadedOutdoorPropsOut.MainMesh;
                var omr = outGo.AddComponent<MeshRenderer>();
                omr.sharedMaterial = _outlineMat;
                omr.shadowCastingMode = ShadowCastingMode.Off;
                omr.receiveShadows = false;
            }

            ExpansionCore.DebugInfo($"[Reddington] Spawned Outdoor vanilla Secret Garden / Trading Post prop pack ({_uploadedOutdoorPropsMain.MatNames.Count} materials).");
        }

        private static void SpawnGiftShopVanillaProps(Transform giftShopOpenRoot, Material masterMat)
        {
            if (_uploadedGiftShopPropsMain == null && _parsedGiftShopPropsMain != null)
                _uploadedGiftShopPropsMain = UploadPartMesh(_parsedGiftShopPropsMain);
            if (_uploadedGiftShopPropsOut == null && _parsedGiftShopPropsOut != null)
                _uploadedGiftShopPropsOut = UploadPartMesh(_parsedGiftShopPropsOut);

            if (_uploadedGiftShopPropsMain == null || _uploadedGiftShopPropsMain.MainMesh == null)
            {
                ExpansionCore.Log.Warning("[Reddington] Embedded gift shop vanilla curio pack unavailable.");
                return;
            }

            EnsureValetVanillaMaterialCache();
            EnsureOutlineMaterial();

            var propsRoot = new GameObject("Reddington_GiftShopVanillaProps");
            propsRoot.transform.SetParent(giftShopOpenRoot, false);

            var mainGo = new GameObject("GiftShopProps_Main");
            mainGo.transform.SetParent(propsRoot.transform, false);
            mainGo.AddComponent<MeshFilter>().sharedMesh = _uploadedGiftShopPropsMain.MainMesh;

            var mats = new Material[_uploadedGiftShopPropsMain.MatNames.Count];
            for (int i = 0; i < _uploadedGiftShopPropsMain.MatNames.Count; i++)
                mats[i] = ResolveOutdoorVanillaMaterial(_uploadedGiftShopPropsMain.MatNames[i], masterMat);

            var mr = mainGo.AddComponent<MeshRenderer>();
            mr.sharedMaterials = mats;
            mr.shadowCastingMode = ShadowCastingMode.On;
            mr.receiveShadows = true;

            if (_uploadedGiftShopPropsOut != null && _uploadedGiftShopPropsOut.MainMesh != null)
            {
                var outGo = new GameObject("GiftShopProps_OUT");
                int noLightLayer = LayerMask.NameToLayer("NO LIGHT");
                if (noLightLayer >= 0) outGo.layer = noLightLayer;
                outGo.transform.SetParent(propsRoot.transform, false);
                outGo.AddComponent<MeshFilter>().sharedMesh = _uploadedGiftShopPropsOut.MainMesh;
                var omr = outGo.AddComponent<MeshRenderer>();
                omr.sharedMaterial = _outlineMat;
                omr.shadowCastingMode = ShadowCastingMode.Off;
                omr.receiveShadows = false;
            }

            ExpansionCore.DebugInfo($"[Reddington] Spawned Gift Shop vanilla curio pack ({_uploadedGiftShopPropsMain.MatNames.Count} materials).");
        }

        private static Material ResolveOutdoorVanillaMaterial(string mn, Material masterMat)
        {
            if (_matCache.TryGetValue("VAN_OUT_" + mn, out var cached) && cached != null)
                return cached;

            // Static-calibrated foliage clones (zero root-sliding & zero _RampOffset white blowout!)
            string baseSource = null;
            if (string.Equals(mn, "Bequest_Leaves_Static", StringComparison.OrdinalIgnoreCase))
                baseSource = "Bequest_Leaves";
            else if (string.Equals(mn, "Bequest_BushDark_Static", StringComparison.OrdinalIgnoreCase))
                baseSource = "Bequest_Bush Dark";
            else if (string.Equals(mn, "Bequest_GrassDark_Static", StringComparison.OrdinalIgnoreCase))
                baseSource = "Bequest_GrassDark";
            else if (string.Equals(mn, "Bequest_GrassLight_Static", StringComparison.OrdinalIgnoreCase))
                baseSource = "Bequest_GrassLight No Wind";

            if (string.Equals(mn, "Bequest_GardenSoil", StringComparison.OrdinalIgnoreCase) && masterMat != null)
            {
                var soilMat = GetOrCreateReddingtonMaterial("garden_soil", masterMat);
                if (soilMat != null)
                {
                    _matCache["VAN_OUT_" + mn] = soilMat;
                    return soilMat;
                }
            }

            if (string.Equals(mn, "Bequest_BazaarCrimson", StringComparison.OrdinalIgnoreCase) && masterMat != null)
            {
                var crimsonMat = GetOrCreateReddingtonMaterial("bazaar_crimson", masterMat);
                if (crimsonMat != null)
                {
                    _matCache["VAN_OUT_" + mn] = crimsonMat;
                    return crimsonMat;
                }
            }

            if (string.Equals(mn, "Bequest_Pine_Static", StringComparison.OrdinalIgnoreCase) && masterMat != null)
            {
                // Use clean Bequest__MasterMaterial (avoids Bequest__Master test4tree's _InverseLightmap=1 pale-white blowout!)
                var clone = new Material(masterMat)
                {
                    name = "CotR_Red_Bequest_Pine_Static",
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                if (clone.HasProperty("_ColorTex")) clone.SetTexture("_ColorTex", MakeSolidTexture(new Color(0.11f, 0.21f, 0.16f, 1f)));
                if (clone.HasProperty("_Color")) clone.SetColor("_Color", new Color(0.76f, 0.86f, 0.80f, 1f));
                if (clone.HasProperty("_RampOffset")) clone.SetFloat("_RampOffset", 0f);
                if (clone.HasProperty("_RampContrast")) clone.SetFloat("_RampContrast", 6.2f);
                if (clone.HasProperty("_OpacityDirt")) clone.SetFloat("_OpacityDirt", 0.22f);
                if (clone.HasProperty("_OpacityHashes")) clone.SetFloat("_OpacityHashes", 0f);
                RegisterWeatherSpecular(clone, drySpec: 0.0f, rainSpec: 0.008f);
                _matCache["VAN_OUT_" + mn] = clone;
                return clone;
            }

            if (string.Equals(mn, "Bequest_StoneBench", StringComparison.OrdinalIgnoreCase))
            {
                Material stoneBase = masterMat;
                if (stoneBase != null)
                {
                    var clone = new Material(stoneBase)
                    {
                        name = "CotR_Red_StoneBench",
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                    if (clone.HasProperty("_Color")) clone.SetColor("_Color", new Color(0.54f, 0.57f, 0.62f, 1f));
                    if (clone.HasProperty("_RampOffset")) clone.SetFloat("_RampOffset", 0f);
                    if (clone.HasProperty("_RampContrast")) clone.SetFloat("_RampContrast", 7.5f);
                    if (clone.HasProperty("_OpacityDirt")) clone.SetFloat("_OpacityDirt", 0.24f);
                    if (clone.HasProperty("_OpacityHashes")) clone.SetFloat("_OpacityHashes", 0f);
                    RegisterWeatherSpecular(clone, drySpec: 0.0f, rainSpec: 0.055f);
                    _matCache["VAN_OUT_" + mn] = clone;
                    return clone;
                }
            }

            if (baseSource != null && _vanillaMatCache.TryGetValue(baseSource, out var srcMat) && srcMat != null)
            {
                var clone = new Material(srcMat)
                {
                    name = "CotR_Red_" + mn,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                if (clone.HasProperty("_RampOffset")) clone.SetFloat("_RampOffset", 0f);
                if (clone.HasProperty("_WindStr")) clone.SetFloat("_WindStr", 0f);
                if (clone.HasProperty("_WindSpeed")) clone.SetFloat("_WindSpeed", 0f);
                if (clone.HasProperty("_WindFreq")) clone.SetFloat("_WindFreq", 0f);
                if (clone.HasProperty("_ShakeDisplacement")) clone.SetFloat("_ShakeDisplacement", 0f);
                if (clone.HasProperty("_ShakeBending")) clone.SetFloat("_ShakeBending", 0f);
                if (clone.HasProperty("_ShakeWindspeed")) clone.SetFloat("_ShakeWindspeed", 0f);
                if (clone.HasProperty("_ShakeTime")) clone.SetFloat("_ShakeTime", 0f);
                if (clone.HasProperty("_OpacityHashes")) clone.SetFloat("_OpacityHashes", 0f);
                RegisterWeatherSpecular(clone, drySpec: 0.0f, rainSpec: 0.008f);
                _matCache["VAN_OUT_" + mn] = clone;
                return clone;
            }

            if (_vanillaMatCache.TryGetValue(mn, out var liveMat) && liveMat != null)
            {
                // Clone Bequest__MasterMaterial / Bequest_NoRamp / Bequest_UW Dark with safe _OpacityHashes & _RampOffset
                if (mn.StartsWith("Bequest", StringComparison.OrdinalIgnoreCase))
                {
                    var clone = new Material(liveMat)
                    {
                        name = "CotR_Red_Prop_" + mn,
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                    if (clone.HasProperty("_RampOffset")) clone.SetFloat("_RampOffset", 0f);
                    if (clone.HasProperty("_OpacityHashes")) clone.SetFloat("_OpacityHashes", 0f);
                    RegisterWeatherSpecular(clone, drySpec: 0.005f, rainSpec: 0.032f);
                    _matCache["VAN_OUT_" + mn] = clone;
                    return clone;
                }
                return liveMat;
            }

            if (mn.IndexOf("LIGHT", StringComparison.OrdinalIgnoreCase) >= 0)
                return GetOrCreateReddingtonMaterial("glow_amber", masterMat);

            return masterMat != null ? masterMat : GetOrCreateReddingtonMaterial("stone_ashlar", masterMat);
        }

        private static void EnsureValetVanillaMaterialCache()
        {
            if (_valetVanillaMatsCached)
            {
                bool allLive = _vanillaMatCache.Count > 0;
                if (allLive)
                {
                    foreach (var kv in _vanillaMatCache)
                    {
                        if (kv.Value == null) { allLive = false; break; }
                    }
                }
                if (allLive) return;

                _vanillaMatCache.Clear();
            }
            _valetVanillaMatsCached = true;

            EnsureVanillaMaterialCache();

            var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "Bequest__MasterMaterial",
                "Bequest__MasterMaterial  2001 (outdoors)",
                "Bequest_NoRamp",
                "Bequest_LightHatches",
                "Bequest_Dirty",
                "Bequest_Desat",
                "Bequest_Invert",
                "Bequest_Invert NoRamp",
                "Bequest_UW Dark",
                "Bequest_Leaves",
                "Bequest_Leaves Slower",
                "Bequest_Bush Dark",
                "Bequest_GrassDark",
                "Bequest_GrassLight No Wind",
                "Bequest__Master test4tree",
                "Transparent Atlas",
                "Transparent Atlas - Brighter",
                "Transparent Atlas - Bush",
                "Stone_Master",
                "Stone_Master 2001 (outdoors)",
                "Glass - Subtle",
                "Glass - Frames",
                "LIGHT - WHITE",
                "LIGHT - YELLOW",
                "Outline"
            };

            var all = Resources.FindObjectsOfTypeAll<Material>();
            for (int i = 0; i < all.Length; i++)
            {
                var m = all[i];
                if (m == null || string.IsNullOrEmpty(m.name)) continue;
                if (!wanted.Contains(m.name) || _vanillaMatCache.ContainsKey(m.name)) continue;

                // Allow translucent foliage/glass & unlit light/outline materials by exact name, guard opaque Bequest materials
                bool isSpecial = m.name.StartsWith("Glass", StringComparison.OrdinalIgnoreCase) ||
                                 m.name.StartsWith("LIGHT", StringComparison.OrdinalIgnoreCase) ||
                                 m.name.StartsWith("Transparent", StringComparison.OrdinalIgnoreCase) ||
                                 m.name.IndexOf("Leaves", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 m.name.IndexOf("Bush", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 m.name.IndexOf("Grass", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 m.name.IndexOf("test4tree", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 string.Equals(m.name, "Outline", StringComparison.OrdinalIgnoreCase);
                if (isSpecial || IsSafeOpaqueVanillaMat(m))
                    _vanillaMatCache[m.name] = m;
            }

            ExpansionCore.DebugInfo($"[Reddington] Cached {_vanillaMatCache.Count} live vanilla Bequest & foliage materials.");
        }

        /// <summary>
        /// Clones Blue Prince's live level2 `Calm Fire` ParticleSystem directly into Hartley's Ground Floor
        /// stone fireplace hearth + subtle mantel candle flames (stripping all PlayMakerFSMs and Colliders!).
        /// Runs during EnsureZoneBuilt() BEFORE B2WorldIsolator deactivates /TERRAIN.
        /// </summary>
        private static void BuildValetHearthFireFx(Transform zoneRoot)
        {
            try
            {
                var fireTemplate = GameObject.Find("/TERRAIN/_GAMEPLAY (terrain)/GAS FLAMES/Calm Fire Right (1)")
                                ?? GameObject.Find("/UNDERGROUND/Catacomb/_CULLABLE - catacomb/Catacombs - Prefab/_Lights/Torch Particle/Calm Fire (1)");
                if (fireTemplate == null) return;

                var fxRoot = new GameObject("Reddington_ValetFireFx");
                fxRoot.transform.SetParent(zoneRoot, false);

                // 1. Cozy crackling golden-orange hearth fire nestled on the stacked firewood logs inside West fireplace!
                SpawnSanitizedFireClone(fireTemplate, fxRoot.transform, "HearthFire_Main",
                    new Vector3(-4.84f, 5.88f, 60.30f), 0.42f);
                SpawnSanitizedFireClone(fireTemplate, fxRoot.transform, "HearthFire_Left",
                    new Vector3(-4.86f, 5.85f, 60.15f), 0.28f);
                SpawnSanitizedFireClone(fireTemplate, fxRoot.transform, "HearthFire_Right",
                    new Vector3(-4.86f, 5.85f, 60.45f), 0.28f);

                // 2. Delicate warm golden candle flames perched right on the 3 mantel candlestick wicks!
                SpawnSanitizedFireClone(fireTemplate, fxRoot.transform, "MantelCandle_Center",
                    new Vector3(-4.80f, 7.66f, 60.95f), 0.14f, sizeMultiplier: 0.14f);
                SpawnSanitizedFireClone(fireTemplate, fxRoot.transform, "MantelCandle_North",
                    new Vector3(-4.80f, 7.60f, 61.07f), 0.12f, sizeMultiplier: 0.12f);
                SpawnSanitizedFireClone(fireTemplate, fxRoot.transform, "MantelCandle_South",
                    new Vector3(-4.80f, 7.60f, 60.83f), 0.12f, sizeMultiplier: 0.12f);

                ExpansionCore.DebugInfo("[Reddington] Cloned live vanilla warm fire FX into Hartley's hearth & candelabra.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[Reddington] Hearth fire FX note: {ex.Message}");
            }
        }

        private static Material _warmFireMat;

        private static void SpawnSanitizedFireClone(GameObject template, Transform parent, string name, Vector3 localPos, float scale, float sizeMultiplier = 1.0f)
        {
            var clone = Object.Instantiate(template, parent, false);
            clone.name = name;
            clone.transform.localPosition = localPos;
            clone.transform.localRotation = Quaternion.identity;
            clone.transform.localScale = Vector3.one * scale;

            // Strip any vanilla PlayMakerFSMs or puzzle triggers (strip vanilla FSMs/triggers)
            var fsms = clone.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++)
                Object.DestroyImmediate(fsms[i]);

            var cols = clone.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++)
                Object.DestroyImmediate(cols[i]);

            var lights = clone.GetComponentsInChildren<Light>(true);
            for (int i = 0; i < lights.Length; i++)
                Object.DestroyImmediate(lights[i]);

            // Force warm golden-orange wood hearth flame (never inherit Black Flame purple/black override from GAS FLAMES!)
            var renderers = clone.GetComponentsInChildren<ParticleSystemRenderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var pr = renderers[i];
                if (pr == null) continue;
                if (_warmFireMat == null && pr.sharedMaterial != null)
                {
                    var addSh = Shader.Find("Legacy Shaders/Particles/Additive")
                             ?? Shader.Find("Mobile/Particles/Additive")
                             ?? pr.sharedMaterial.shader;
                    _warmFireMat = new Material(addSh)
                    {
                        name = "CotR_Reddington_WarmHearthFlame",
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                    if (pr.sharedMaterial.mainTexture != null)
                        _warmFireMat.mainTexture = pr.sharedMaterial.mainTexture;
                    if (_warmFireMat.HasProperty("_TintColor"))
                        _warmFireMat.SetColor("_TintColor", new Color(0.95f, 0.52f, 0.14f, 0.88f));
                    else if (_warmFireMat.HasProperty("_Color"))
                        _warmFireMat.SetColor("_Color", new Color(1.0f, 0.62f, 0.20f, 0.92f));
                }
                if (_warmFireMat != null)
                    pr.sharedMaterial = _warmFireMat;
            }

            var systems = clone.GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < systems.Length; i++)
            {
                var ps = systems[i];
                if (ps == null) continue;
                var main = ps.main;
                main.startColor = GradConst(main.startColor, new Color(1.00f, 0.62f, 0.16f, 0.94f));
                if (sizeMultiplier < 0.99f)
                {
                    main.scalingMode = ParticleSystemScalingMode.Hierarchy;
                    main.startSizeMultiplier *= sizeMultiplier;
                    main.startSpeedMultiplier *= 0.25f;
                    main.startLifetimeMultiplier *= 0.45f;
                }
                var colLife = ps.colorOverLifetime;
                colLife.enabled = false;
                ps.Play(true);
            }

            clone.SetActive(true);
        }

        private static MoraJaiColor GetActiveWeatherColor()
        {
            var active = WeatherAndGroundsController.ActiveWeatherColor;
            if (active != MoraJaiColor.None) return active;
            return MoraJaiHouseManager.ActivatedColorToday;
        }

        private static void ResolveReddingtonWeatherAudioSpec(
            MoraJaiColor weather,
            out string vanClipName,
            out float vanVol,
            out float vanPitch,
            out float ambienceVol,
            out bool useRainyWhisper)
        {
            switch (weather)
            {
                case MoraJaiColor.Purple:
                    vanClipName = "Freezer_melt_loop_II";
                    vanVol = 0.24f;
                    vanPitch = 1.0f;
                    ambienceVol = 0.14f;
                    useRainyWhisper = true;
                    break;
                case MoraJaiColor.Yellow:
                    vanClipName = "ext_blustery_precipice_loop";
                    vanVol = 0.22f;
                    vanPitch = 0.92f;
                    ambienceVol = 0.10f;
                    useRainyWhisper = true;
                    break;
                case MoraJaiColor.Orange:
                    vanClipName = "ext_blustery_precipice_loop";
                    vanVol = 0.16f;
                    vanPitch = 0.78f;
                    ambienceVol = 0.07f;
                    useRainyWhisper = false;
                    break;
                case MoraJaiColor.Green:
                    vanClipName = "west_path_ext_light_wind";
                    vanVol = 0.22f;
                    vanPitch = 1.0f;
                    ambienceVol = 0.08f;
                    useRainyWhisper = false;
                    break;
                case MoraJaiColor.Pink:
                    vanClipName = "Wind EXT 1";
                    vanVol = 0.16f;
                    vanPitch = 1.0f;
                    ambienceVol = 0.07f;
                    useRainyWhisper = false;
                    break;
                case MoraJaiColor.Black:
                    vanClipName = "Cave Wind";
                    vanVol = 0.18f;
                    vanPitch = 1.0f;
                    ambienceVol = 0.06f;
                    useRainyWhisper = false;
                    break;
                default:
                    vanClipName = "Front_Drive_Medium_Wind_Loop";
                    vanVol = 0.20f;
                    vanPitch = 1.0f;
                    ambienceVol = 0.07f;
                    useRainyWhisper = false;
                    break;
            }
        }

        private void ApplyReddingtonWeatherState()
        {
            if (!IsInReddington) return;

            MoraJaiColor activeWeather = GetActiveWeatherColor();
            bool isRain = activeWeather == MoraJaiColor.Purple;
            bool isWetStreet = isRain || activeWeather == MoraJaiColor.Yellow;
            _activeWeatherColor = activeWeather;
            _isRainCached = isRain;
            SyncReddingtonWeatherSpecular(isWetStreet);

            if (_giftShopClosedGo != null) _giftShopClosedGo.SetActive(!isRain);
            if (_giftShopOpenGo != null) _giftShopOpenGo.SetActive(isRain);
            if (_giftShopAlcoveLight != null) _giftShopAlcoveLight.enabled = isRain;
            if (_giftShopWindowLight != null) _giftShopWindowLight.enabled = isRain;
            SyncSecretShopTriggerWeather(isRain);

            // Resolve atmosphere for None (dry alpine baseline), Purple (calibrated Reddington downpour),
            // and all other 7 Mora-Jai weather colors (Orange Snow, Yellow Storm, Green Wind, Pink Heatwave,
            // Black Dense Fog, Red Crimson Dusk, Blue Cerulean Clear) from shared EstateWeatherVisuals profiles.
            Color camBg;
            Color fogCol;
            float fogDensity;
            Color skyTint;
            float skyExposure;
            float skyFogMult;
            Color horizonGrad;
            Color valleyMistCol;
            Color highCloudCol;
            float landmarkLightMult;

            if (activeWeather == MoraJaiColor.None)
            {
                camBg = new Color(0.42f, 0.51f, 0.62f, 1f);
                fogCol = new Color(0.156f, 0.254f, 0.336f, 1f);
                fogDensity = 0.0068f;
                skyTint = new Color(0.38f, 0.55f, 0.67f, 1f);
                skyExposure = 0.94f;
                skyFogMult = 0.48f;
                horizonGrad = fogCol;
                valleyMistCol = new Color(0.68f, 0.78f, 0.86f, 0.22f);
                highCloudCol = new Color(0.84f, 0.90f, 0.94f, 0.36f);
                _activeExtSunColor = SunExtDryColor;
                _activeExtSunIntensity = SunExtDryIntensity;
                landmarkLightMult = 1.0f;
            }
            else if (activeWeather == MoraJaiColor.Purple)
            {
                camBg = new Color(0.18f, 0.23f, 0.34f, 1f);
                fogCol = new Color(0.072f, 0.104f, 0.168f, 1f);
                fogDensity = 0.0080f;
                skyTint = new Color(0.24f, 0.31f, 0.44f, 1f);
                skyExposure = 0.72f;
                skyFogMult = 0.58f;
                horizonGrad = fogCol;
                valleyMistCol = new Color(0.48f, 0.54f, 0.68f, 0.26f);
                highCloudCol = new Color(0.54f, 0.58f, 0.70f, 0.44f);
                _activeExtSunColor = SunExtRainColor;
                _activeExtSunIntensity = SunExtRainIntensity;
                landmarkLightMult = 1.10f;
            }
            else if (EstateWeatherVisuals.TryGetProfile(activeWeather, out var prof))
            {
                fogCol = prof.FogColor;
                fogDensity = activeWeather == MoraJaiColor.Black
                    ? prof.FogDensity
                    : Mathf.Max(0.0068f, prof.FogDensity);
                camBg = new Color(
                    Mathf.Clamp01(fogCol.r * 1.45f),
                    Mathf.Clamp01(fogCol.g * 1.45f),
                    Mathf.Clamp01(fogCol.b * 1.45f),
                    1f);
                skyTint = prof.SkyTint;
                skyExposure = prof.SkyExposure;
                skyFogMult = prof.SkyFogMult;
                horizonGrad = prof.HorizonGradient;
                valleyMistCol = new Color(
                    prof.CloudTint.r, prof.CloudTint.g, prof.CloudTint.b,
                    activeWeather == MoraJaiColor.Black ? 0.34f : 0.24f);
                highCloudCol = new Color(
                    prof.CloudTint.r, prof.CloudTint.g, prof.CloudTint.b,
                    activeWeather == MoraJaiColor.Black ? 0.50f : 0.38f);
                _activeExtSunColor = Color.Lerp(SunExtDryColor, prof.SunColor, Mathf.Max(prof.SunLerp, 0.42f));
                _activeExtSunIntensity = SunExtDryIntensity * prof.SunIntensityScale;
                landmarkLightMult = activeWeather == MoraJaiColor.Black ? 0.16f : (isWetStreet ? 1.10f : 1.0f);
            }
            else
            {
                camBg = new Color(0.42f, 0.51f, 0.62f, 1f);
                fogCol = new Color(0.156f, 0.254f, 0.336f, 1f);
                fogDensity = 0.0068f;
                skyTint = new Color(0.38f, 0.55f, 0.67f, 1f);
                skyExposure = 0.94f;
                skyFogMult = 0.48f;
                horizonGrad = fogCol;
                valleyMistCol = new Color(0.68f, 0.78f, 0.86f, 0.22f);
                highCloudCol = new Color(0.84f, 0.90f, 0.94f, 0.36f);
                _activeExtSunColor = SunExtDryColor;
                _activeExtSunIntensity = SunExtDryIntensity;
                landmarkLightMult = 1.0f;
            }

            _activeSkyBaseExposure = skyExposure;

            var mainCam = ExpansionSceneCache.GetFirstPersonCamera();
            if (mainCam != null)
            {
                mainCam.clearFlags = CameraClearFlags.Skybox;
                mainCam.backgroundColor = camBg;
            }

            // CRITICAL: Blue Prince strips FOG_LINEAR and FOG_EXP2 from all Bequest & UltimateBillboard shaders
            // at build time — ONLY FogMode.Exponential (FOG_EXP) is compiled! Matches vanilla level2 (0.0060).
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Exponential;
            RenderSettings.fogColor = fogCol;
            // Belvedere-calibrated exponential mist: Market Square (0-45m) stays crisp while distant 3D
            // landmarks (~225-295m) & foothill ridges melt into 78-90% watercolor alpine haze (or 0.032 dense Black fog).
            RenderSettings.fogDensity = fogDensity;

            // Clone vanilla Blue_Prince_Skybox_gradient so Reddington can tune weather tint/exposure/fog
            // while keeping all 6 crisp 2048x2048 vanilla faces — including Mount Holly's South silhouette (_RightTex)!
            ApplyReddingtonSkybox(skyTint, skyExposure, skyFogMult, horizonGrad, mainCam);

            // Harmonize drifting valley mist & high sky clouds with active weather palette
            if (_reddingtonValleyMistMat != null && _reddingtonValleyMistMat.HasProperty("_Color"))
                _reddingtonValleyMistMat.SetColor("_Color", valleyMistCol);
            if (_reddingtonHighCloudMat != null && _reddingtonHighCloudMat.HasProperty("_Color"))
                _reddingtonHighCloudMat.SetColor("_Color", highCloudCol);

            // Calibrate distant Layer-11 3D landmark lights (luminous through rain, dimmed in dense Black fog!)
            SyncDistantLandmarkLighting(landmarkLightMult);

            // Smoothly sync Hartley's House doorway/interior sun & ambient lighting (prevents porch-view white blowout & threshold snap!)
            UpdateHartleyInteriorLighting(snap: !_hasSavedAmbientLight);

            if (_weatherParticlesGo != null)
            {
                // EstateWeatherVisuals now runs full player-following 3D weather particles for ALL 8 colors across
                // all of Reddington (respecting RoofBlocker_* & Hartley's House interior). Keep legacy static
                // RainParticles/WindLeafParticles strictly as a fallback when EstateWeatherVisuals has no particle system.
                bool useLegacyParticles = !EstateWeatherVisuals.HasActiveParticleSystem;
                bool isWindy = activeWeather == MoraJaiColor.Green;
                var rainObj = _weatherParticlesGo.transform.Find("RainParticles");
                var leafObj = _weatherParticlesGo.transform.Find("WindLeafParticles");
                var steamObj = _weatherParticlesGo.transform.Find("BistroTeacupSteam");
                if (rainObj != null) rainObj.gameObject.SetActive(useLegacyParticles && isRain);
                if (leafObj != null) leafObj.gameObject.SetActive(useLegacyParticles && !isRain && isWindy);
                if (steamObj != null) steamObj.gameObject.SetActive(!isWetStreet);
            }

            ResolveReddingtonWeatherAudioSpec(
                activeWeather,
                out string vanClipName,
                out float vanVol,
                out float vanPitch,
                out float ambienceVol,
                out bool useRainyWhisper);
            _activeExtBedBaseVol = vanVol;
            _activeExtBedBasePitch = vanPitch;
            _activeAmbienceBaseVol = ambienceVol;

            if (_ambienceAudio != null)
            {
                var targetClip = useRainyWhisper ? _ambienceRainyClip : _ambienceWindyClip;
                if (targetClip != null && _ambienceAudio.clip != targetClip)
                {
                    _ambienceAudio.clip = targetClip;
                    _ambienceAudio.Play();
                }
            }

            if (_vanExtBedAudio != null)
            {
                var vanClip = ExpansionAudioService.GetClip(vanClipName);
                if (vanClip != null && _vanExtBedAudio.clip != vanClip)
                {
                    _vanExtBedAudio.clip = vanClip;
                    _vanExtBedAudio.Play();
                }
            }
        }

        private void SyncReddingtonWeatherSpecular(bool isWet)
        {
            int desired = isWet ? 1 : 0;
            if (_appliedRainSpecularState == desired) return;
            _appliedRainSpecularState = desired;

            for (int i = 0; i < _weatherSpecMaterials.Count; i++)
            {
                var entry = _weatherSpecMaterials[i];
                if (entry.Mat == null) continue;
                entry.Mat.SetFloat("_SpecularOpacity", isWet ? entry.RainSpec : entry.DrySpec);
            }
        }

        private void ApplyReddingtonSkybox(Color skyTint, float skyExposure, float skyFogMult, Color horizonGrad, Camera mainCam)
        {
            if (!_hasSavedVanillaSkybox && RenderSettings.skybox != null && RenderSettings.skybox != _reddingtonSkyboxMat)
            {
                _savedVanillaSkybox = RenderSettings.skybox;
                _hasSavedVanillaSkybox = true;
            }

            if (_reddingtonSkyboxMat == null)
            {
                var src = _savedVanillaSkybox != null ? _savedVanillaSkybox : RenderSettings.skybox;
                if (src != null)
                {
                    _reddingtonSkyboxMat = new Material(src)
                    {
                        name = "CotR_ReddingtonSkybox",
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                    // Preserve all 6 native 2048x2048 vanilla skybox faces (including Mount Holly's iconic silhouette
                    // on South _RightTex and North alpine peaks on _LeftTex) for seamless 360-degree horizon parity!
                    ExpansionCore.DebugInfo("[Reddington] Cloned native vanilla skybox (preserving Mount Holly South silhouette & 360° peaks).");
                }
            }

            if (_reddingtonSkyboxMat != null)
            {
                float lightningSurge = EstateWeatherVisuals.ActiveLightningSurge01;
                if (_reddingtonSkyboxMat.HasProperty("_Tint"))
                    _reddingtonSkyboxMat.SetColor("_Tint", skyTint);
                if (_reddingtonSkyboxMat.HasProperty("_Exposure"))
                    _reddingtonSkyboxMat.SetFloat("_Exposure", Mathf.Lerp(skyExposure, 1.85f, lightningSurge));
                if (_reddingtonSkyboxMat.HasProperty("_FogMult"))
                    _reddingtonSkyboxMat.SetFloat("_FogMult", skyFogMult);
                if (RenderSettings.skybox != _reddingtonSkyboxMat)
                    RenderSettings.skybox = _reddingtonSkyboxMat;
            }

            if (_cachedSkyboxRenderer == null && mainCam != null)
                _cachedSkyboxRenderer = mainCam.GetComponent<SkyboxRenderer>();
            if (_cachedSkyboxRenderer != null)
            {
                if (!_hasSavedSkyGradient)
                {
                    _savedSkyGradient = _cachedSkyboxRenderer.GradientColor;
                    _hasSavedSkyGradient = true;
                }
                _cachedSkyboxRenderer.GradientColor = horizonGrad;
            }
        }

        private void RestoreReddingtonSkybox()
        {
            if (_hasSavedVanillaSkybox && _savedVanillaSkybox != null)
            {
                if (RenderSettings.skybox == _reddingtonSkyboxMat)
                    RenderSettings.skybox = _savedVanillaSkybox;
                _savedVanillaSkybox = null;
                _hasSavedVanillaSkybox = false;
            }
            if (_hasSavedSkyGradient && _cachedSkyboxRenderer != null)
            {
                _cachedSkyboxRenderer.GradientColor = _savedSkyGradient;
                _hasSavedSkyGradient = false;
            }
        }

        private static readonly Color SunExtRainColor = new Color(0.48f, 0.57f, 0.75f, 1f);
        private static readonly Color SunExtDryColor  = new Color(0.57f, 0.66f, 0.815f, 1f);
        private const float SunExtRainIntensity = 0.38f;
        private const float SunExtDryIntensity  = 0.46f;

        /// <summary>
        /// Zero-allocation per-frame lighting blend as the player approaches Hartley's porch (Z = 51.0..54.6)
        /// and enters the house. Pre-dims unshadowed outdoor sun &amp; ambient before the open doorway so the
        /// foyer ceiling/north wall never blow out to pure white from the porch or snap across the threshold.
        /// </summary>
        private void UpdateHartleyInteriorLighting(bool snap)
        {
            if (!_hasSavedAmbientLight)
            {
                _savedAmbientLight = RenderSettings.ambientLight;
                _hasSavedAmbientLight = true;
            }

            float targetBlend = 0f;
            bool underCover = false;
            var playerTf = ExpansionSceneCache.GetPlayerTransform();
            if (playerTf != null)
            {
                Vector3 lp = playerTf.position - ReddingtonOrigin;
                float vx = lp.x - ValetOffsetX;
                // Full Hartley's House interior footprint (relocated by ValetOffsetX=-24.0; ground floor Y=5.56 & upstairs Y=8.86)
                if (lp.y >= 4.80f && lp.z >= 55.45f && lp.z <= 64.95f && Mathf.Abs(vx) <= 5.65f)
                {
                    targetBlend = 1f;
                    underCover = true;
                }
                // Covered front porch steps/landing only (Z in [53.85..55.45], local X in [-1.85..+1.85])
                else if (lp.y >= 4.80f && lp.z > 53.85f && lp.z < 55.45f && Mathf.Abs(vx) <= 1.85f)
                {
                    targetBlend = Mathf.SmoothStep(0f, 1f, (lp.z - 53.85f) / 1.60f);
                    underCover = lp.z >= 54.45f;
                }
                else
                {
                    // Check secondary covered shelters in Reddington (North Archway passage, shop doorway alcoves)
                    // plus a throttled upward solid-roof raycast for any other overhang.
                    bool inNorthArch = lp.z >= 16.35f && lp.z <= 21.35f && Mathf.Abs(lp.x) <= 2.15f && lp.y <= 4.65f;
                    bool inGiftAlcove = lp.x >= 5.95f && lp.z >= 0.05f && lp.z <= 2.15f && lp.y <= 3.20f;
                    bool inProvAlcove = lp.x <= -6.10f && lp.z >= 9.65f && lp.z <= 11.95f && lp.y <= 3.20f;
                    if (inNorthArch || inGiftAlcove || inProvAlcove)
                    {
                        underCover = true;
                    }
                    else if (Time.unscaledTime >= _nextReddingtonCoverProbeAt)
                    {
                        _nextReddingtonCoverProbeAt = Time.unscaledTime + 0.18f;
                        Vector3 head = playerTf.position + new Vector3(0f, 1.35f, 0f);
                        _underReddingtonCover =
                            Physics.Raycast(head, Vector3.up, 10.0f, ~0, QueryTriggerInteraction.Ignore) &&
                            Physics.Raycast(head + new Vector3(0.4f, 0f, 0f), Vector3.up, 10.0f, ~0, QueryTriggerInteraction.Ignore) &&
                            Physics.Raycast(head + new Vector3(-0.4f, 0f, 0f), Vector3.up, 10.0f, ~0, QueryTriggerInteraction.Ignore);
                    }
                    if (!underCover)
                        underCover = _underReddingtonCover;
                }
            }
            _underReddingtonCover = underCover;

            _hartleyInteriorBlend = snap
                ? targetBlend
                : Mathf.MoveTowards(_hartleyInteriorBlend, targetBlend, Time.unscaledDeltaTime * 2.4f);
            _wasInsideHartleys = _hartleyInteriorBlend > 0.001f;

            // Gentle acoustic muffling under outdoor archways/alcoves (0.45) and full muffling inside Hartley's House (1.0)
            float audioCoverBlend = Mathf.Max(_hartleyInteriorBlend, underCover ? 0.45f : 0f);

            Color extAmb = EstateWeatherVisuals.GetTargetAmbientLight(_activeWeatherColor, _savedAmbientLight);
            Color interiorAmb = new Color(0.28f, 0.26f, 0.24f, 1f);
            RenderSettings.ambientLight = Color.Lerp(extAmb, interiorAmb, _hartleyInteriorBlend);

            float lightningSurge = EstateWeatherVisuals.ActiveLightningSurge01;
            if (_reddingtonSkyboxMat != null && _reddingtonSkyboxMat.HasProperty("_Exposure"))
            {
                float targetExp = Mathf.Lerp(_activeSkyBaseExposure, 1.85f, lightningSurge);
                if (Mathf.Abs(_reddingtonSkyboxMat.GetFloat("_Exposure") - targetExp) > 0.005f)
                    _reddingtonSkyboxMat.SetFloat("_Exposure", targetExp);
            }

            if (_sunLight != null)
            {
                Color extColor = Color.Lerp(_activeExtSunColor, new Color(1.0f, 0.97f, 0.82f, 1f), lightningSurge);
                float extIntensity = Mathf.Lerp(_activeExtSunIntensity, 1.25f, lightningSurge);
                Color intColor = new Color(0.55f, 0.62f, 0.74f, 1f);
                _sunLight.color = Color.Lerp(extColor, intColor, _hartleyInteriorBlend);
                _sunLight.intensity = Mathf.Lerp(extIntensity, 0.09f, _hartleyInteriorBlend);
            }

            // Indoor audio occlusion & Hartley's House room tone blend (zero allocations, IL2CPP-safe)
            float indoorPitch = Mathf.Lerp(1.0f, 0.85f, audioCoverBlend);
            if (_ambienceAudio != null)
            {
                _ambienceAudio.volume = Mathf.Lerp(_activeAmbienceBaseVol, 0.020f, audioCoverBlend);
                _ambienceAudio.pitch = indoorPitch;
            }
            if (_vanExtBedAudio != null)
            {
                _vanExtBedAudio.volume = Mathf.Lerp(_activeExtBedBaseVol, 0.040f, audioCoverBlend);
                _vanExtBedAudio.pitch = _activeExtBedBasePitch * indoorPitch;
            }
            if (_valetIndoorAudio != null)
                _valetIndoorAudio.volume = Mathf.Lerp(0f, 0.16f, _hartleyInteriorBlend);

            // Valet's Estate music cue upon stepping into Hartley's relocated Courtyard / House (once per day)
            if (playerTf != null && !_enteredValetCourtyardToday)
            {
                Vector3 lp2 = playerTf.position - ReddingtonOrigin;
                if (lp2.z >= 44.5f && Mathf.Abs(lp2.x - ValetOffsetX) <= 13.0f)
                {
                    _enteredValetCourtyardToday = true;
                    if (ExpansionAudioService.PlayVanillaGroup("Sinclair's Theme - Conservatory", fadeIn: 10.0f, oncePerDay: true))
                        _activeReddingtonMusicGroup = "Sinclair's Theme - Conservatory";
                }
            }

            // Distant Reddington Bell Tower toll (90-120s interval) & unseen-town phantom cobblestone footsteps (18-35s)
            float now = Time.unscaledTime;
            if (now >= _nextBellTowerTime && _nextBellTowerTime > 0f)
            {
                _nextBellTowerTime = now + UnityEngine.Random.Range(90f, 120f);
                ExpansionAudioService.PlayReverbOneShot(
                    "Dinner Bell",
                    ReddingtonOrigin + new Vector3(0f, 14f, 18f),
                    0.34f,
                    0.42f,
                    AudioReverbPreset.Concerthall,
                    spatialBlend: 0.55f,
                    maxDist: 95f,
                    bus: MixerBus.BackgroundFx);
            }

            if (_hartleyInteriorBlend < 0.45f && now >= _nextPhantomStepTime && _nextPhantomStepTime > 0f)
            {
                _nextPhantomStepTime = now + UnityEngine.Random.Range(18f, 35f);
                string stepClip = (_phantomStepIndex % 6) switch
                {
                    0 => "Stone 1",
                    1 => "Stone 2",
                    2 => "Gravel 1",
                    3 => "Stone 3",
                    4 => "Gravel 3",
                    _ => "Stone 4"
                };
                float sideX = ((_phantomStepIndex & 1) == 0) ? -3.4f : 3.4f;
                float stepZ = 5.5f + ((_phantomStepIndex * 2.7f) % 10.5f);
                _phantomStepIndex++;
                ExpansionAudioService.PlayOneShot3D(
                    stepClip,
                    ReddingtonOrigin + new Vector3(sideX, 0.15f, stepZ),
                    0.22f,
                    0.96f,
                    maxDist: 20f,
                    bus: MixerBus.BackgroundFx);
            }
        }

        private void BuildWalkableAndPerimeterColliders(Transform root, Transform valetRoot)
        {
            var colRoot = new GameObject("Reddington_Colliders");
            colRoot.transform.SetParent(root, false);
            var valetColRoot = new GameObject("Reddington_ValetColliders");
            valetColRoot.transform.SetParent(valetRoot, false);

            // 1a. Glider Terrace floor strictly inset inside the stone parapets (X in [-5.50, +5.50], Z in [-8.25, -1.85])
            //     so the player can never walk past the terrace parapet walls onto empty air over the cliff void!
            AddBoxCollider(colRoot.transform, "Floor_GliderTerrace", new Vector3(0.0f, -0.25f, -5.05f), new Vector3(11.0f, 0.5f, 6.4f));
            // 1b. Main Market Square floor (Y = 0.0, X in [-6.75, +6.75], Z in [-2.05, +19.75])
            AddBoxCollider(colRoot.transform, "Floor_MarketSquare", new Vector3(0.0f, -0.25f, 8.85f), new Vector3(13.5f, 0.5f, 21.8f));

            // 2. West Side Parking Alley floor (Y = 0.0, X in [-15.4, -5.0], Z in [-0.4, +4.4])
            AddBoxCollider(colRoot.transform, "Floor_ParkingAlley", new Vector3(-10.2f, -0.25f, 2.0f), new Vector3(10.8f, 0.5f, 5.2f));
            // Parking alley side & far-west guard walls (aligned flush with archway piers at X=-6.20, zero sidewalk protrusion!)
            AddBoxCollider(colRoot.transform, "Wall_ParkingSouth", new Vector3(-10.90f, 1.8f, -0.45f), new Vector3(9.40f, 3.6f, 0.5f));
            AddBoxCollider(colRoot.transform, "Wall_ParkingNorth", new Vector3(-10.90f, 1.8f, 4.45f), new Vector3(9.40f, 3.6f, 0.5f));
            AddBoxCollider(colRoot.transform, "Wall_ParkingWestEnd", new Vector3(-15.2f, 1.8f, 2.0f), new Vector3(0.6f, 3.6f, 5.4f));

            // 3. Glider Terrace & Market Square perimeter walls & parapets (flush with visual stone parapets at X=+-5.45, Z=-8.15
            //    and return walls at Z=-1.90, leaving West parking alley Z=[-0.2..4.2] & North alley arch X=[-1.8..+1.8] open!)
            AddBoxCollider(colRoot.transform, "Wall_SouthParapet", new Vector3(0.0f, 1.4f, -8.35f), new Vector3(12.2f, 3.2f, 0.7f));
            AddBoxCollider(colRoot.transform, "Wall_TerraceWestParapet", new Vector3(-5.78f, 1.8f, -5.15f), new Vector3(0.70f, 3.6f, 7.1f));
            AddBoxCollider(colRoot.transform, "Wall_TerraceEastParapet", new Vector3(5.78f, 1.8f, -5.15f), new Vector3(0.70f, 3.6f, 7.1f));
            AddBoxCollider(colRoot.transform, "Wall_TerraceReturnWest", new Vector3(-6.25f, 1.8f, -1.85f), new Vector3(1.60f, 3.6f, 0.70f));
            AddBoxCollider(colRoot.transform, "Wall_TerraceReturnEast", new Vector3(6.25f, 1.8f, -1.85f), new Vector3(1.60f, 3.6f, 0.70f));
            AddBoxCollider(colRoot.transform, "Wall_EastShops", new Vector3(6.85f, 2.5f, 8.85f), new Vector3(0.8f, 5.0f, 21.8f));
            AddBoxCollider(colRoot.transform, "Wall_WestSouthStub", new Vector3(-6.85f, 2.5f, -1.10f), new Vector3(0.8f, 5.0f, 1.8f));
            AddBoxCollider(colRoot.transform, "Wall_WestNorthShops", new Vector3(-6.85f, 2.5f, 12.1f), new Vector3(0.8f, 5.0f, 15.6f));
            // Flanking North curtain walls (Z in [18.50..20.50]) + projecting Bell Tower Gatehouse piers (Z in [16.45..21.25])
            AddBoxCollider(colRoot.transform, "Wall_NorthMarketLeft", new Vector3(-4.97f, 2.68f, 19.50f), new Vector3(4.42f, 5.36f, 2.10f));
            AddBoxCollider(colRoot.transform, "Wall_NorthMarketRight", new Vector3(+4.97f, 2.68f, 19.50f), new Vector3(4.42f, 5.36f, 2.10f));
            AddBoxCollider(colRoot.transform, "Wall_NorthGatehouseLeft", new Vector3(-2.37f, 2.80f, 18.85f), new Vector3(0.94f, 5.60f, 4.90f));
            AddBoxCollider(colRoot.transform, "Wall_NorthGatehouseRight", new Vector3(+2.37f, 2.80f, 18.85f), new Vector3(0.94f, 5.60f, 4.90f));
            // Stepped stone buttresses on the South face of the North Curtain Walls ((-3.85, 18.30) & (+4.50, 18.32))
            AddBoxCollider(colRoot.transform, "Wall_NorthArchButtressLeft", new Vector3(-3.85f, 2.5f, 18.26f), new Vector3(0.92f, 5.0f, 0.58f));
            AddBoxCollider(colRoot.transform, "Wall_NorthArchButtressRight", new Vector3(+4.50f, 2.5f, 18.29f), new Vector3(0.86f, 5.0f, 0.52f));

            // 3b. Market Square Foreground Prop Colliders (prevent walking inside bistro table, chairs, bench, bakery sacks/barrels, produce stall, or handcart!)
            AddBoxCollider(colRoot.transform, "Prop_BistroTable",        new Vector3(-2.45f, 0.44f, -1.65f), new Vector3(1.18f, 0.88f, 1.18f));
            AddBoxCollider(colRoot.transform, "Prop_CafeChairWest",      new Vector3(-3.28f, 0.48f, -1.78f), new Vector3(0.66f, 0.96f, 0.66f), new Vector3(0f, +64f, 0f));
            AddBoxCollider(colRoot.transform, "Prop_CafeChairEast",      new Vector3(-1.58f, 0.48f, -1.52f), new Vector3(0.66f, 0.96f, 0.66f), new Vector3(0f, -116f, 0f));
            AddBoxCollider(colRoot.transform, "Prop_MarketBench",        new Vector3(+2.65f, 0.45f, -0.95f), new Vector3(1.82f, 0.90f, 0.56f), new Vector3(0f, 142f, 0f));
            AddBoxCollider(colRoot.transform, "Prop_BakeryBarrelSouth",  new Vector3(-5.88f, 0.70f, +4.95f), new Vector3(0.72f, 1.20f, 0.72f));
            AddBoxCollider(colRoot.transform, "Prop_BakerySacks",        new Vector3(-5.78f, 0.60f, +6.05f), new Vector3(0.78f, 1.00f, 1.24f));
            AddBoxCollider(colRoot.transform, "Prop_BakeryBarrelNorth",  new Vector3(-5.92f, 0.68f, +9.20f), new Vector3(0.62f, 1.15f, 0.62f));
            AddBoxCollider(colRoot.transform, "Prop_FineWaresCrate",     new Vector3(-5.85f, 0.42f, +16.35f), new Vector3(0.90f, 0.84f, 0.90f));
            AddBoxCollider(colRoot.transform, "Prop_ProduceStall",       new Vector3(+5.10f, 0.65f, +8.80f), new Vector3(1.30f, 1.30f, 3.08f));
            AddBoxCollider(colRoot.transform, "Prop_ProduceCrateSouth",  new Vector3(+4.18f, 0.25f, +8.05f), new Vector3(0.66f, 0.50f, 0.78f), new Vector3(0f, 14.3f, 0f));
            AddBoxCollider(colRoot.transform, "Prop_ProduceCrateNorth",  new Vector3(+4.14f, 0.25f, +9.20f), new Vector3(0.66f, 0.50f, 0.78f), new Vector3(0f, -9.2f, 0f));
            AddBoxCollider(colRoot.transform, "Prop_ProduceSideCrate",   new Vector3(+5.78f, 0.42f, +10.65f), new Vector3(0.76f, 0.84f, 0.76f));
            AddBoxCollider(colRoot.transform, "Prop_NEBarrelSouth",      new Vector3(+5.85f, 0.72f, +15.65f), new Vector3(0.66f, 1.36f, 0.66f));
            AddBoxCollider(colRoot.transform, "Prop_NEBarrelMid",        new Vector3(+5.78f, 0.66f, +16.35f), new Vector3(0.64f, 1.24f, 0.64f));
            AddBoxCollider(colRoot.transform, "Prop_NESacks",            new Vector3(+5.75f, 0.56f, +16.95f), new Vector3(0.76f, 1.00f, 1.22f));
            AddBoxCollider(colRoot.transform, "Prop_MarketHandcart",     new Vector3(+1.75f, 0.40f, +13.60f), new Vector3(1.76f, 0.80f, 0.72f), new Vector3(0f, 62f, 0f));
            // Market Square & Glider Terrace street lamp posts
            AddBoxCollider(colRoot.transform, "Prop_Lamp_SWMarket",      new Vector3(-5.58f, 1.94f, -1.02f),  new Vector3(0.42f, 3.60f, 0.42f));
            AddBoxCollider(colRoot.transform, "Prop_Lamp_WestMid",       new Vector3(-4.88f, 1.80f, +14.12f), new Vector3(0.42f, 3.60f, 0.42f));
            AddBoxCollider(colRoot.transform, "Prop_Lamp_WestNorth",     new Vector3(-4.92f, 1.80f, +17.18f), new Vector3(0.42f, 3.60f, 0.42f));
            AddBoxCollider(colRoot.transform, "Prop_Lamp_PressLane",     new Vector3(+4.82f, 1.80f, -1.35f),  new Vector3(0.42f, 3.60f, 0.42f));
            AddBoxCollider(colRoot.transform, "Prop_Lamp_EastHighSt",    new Vector3(+4.82f, 1.80f, +11.92f), new Vector3(0.42f, 3.60f, 0.42f));
            AddBoxCollider(colRoot.transform, "Prop_Lamp_GliderSE",      new Vector3(+4.98f, 1.80f, -7.45f),  new Vector3(0.42f, 3.60f, 0.42f));
            // Provisioner projecting bay display window & swung-open wooden door leaf (keeps doorway threshold cleanly approachable)
            AddBoxCollider(colRoot.transform, "Prop_ProvisionerBayWindow", new Vector3(-6.54f, 1.40f, +12.55f), new Vector3(0.56f, 2.80f, 1.94f));
            AddBoxCollider(colRoot.transform, "Prop_ProvisionerOpenDoor",  new Vector3(-6.24f, 1.35f, +9.90f),  new Vector3(0.14f, 2.45f, 1.04f), new Vector3(0f, 118f, 0f));
            // East Gift Shop (Rainy Day Curios) projecting bay display window & swung-open storm shutter door
            // Parented to _giftShopOpenGo so they toggle automatically with rain (zero invisible walls on dry days, doorway Z=+0.20..+1.70 stays open!)
            if (_giftShopOpenGo != null)
            {
                AddBoxCollider(_giftShopOpenGo.transform, "Prop_GiftShopBayWindow", new Vector3(+6.34f, 1.50f, +3.40f), new Vector3(0.82f, 2.90f, 2.46f));
                AddBoxCollider(_giftShopOpenGo.transform, "Prop_GiftShopOpenDoor",  new Vector3(+6.06f, 1.36f, -0.16f), new Vector3(0.16f, 2.50f, 1.26f), new Vector3(0f, -126f, 0f));
            }

            // 4. MAIN THOROUGHFARE ("Mainway", Z=19.5..40.8, Y=0.0->3.60), SIGHTSEER'S CROSSROADS (Z=40.8..52.6),
            //    REDDINGTON BOARDWALK OVERLOOK (X=+5.4..+14.8, Z=41.4..50.8), and QUIET WEST OFFSHOOT ("Upper Alley")!
            AddBoxCollider(colRoot.transform, "Floor_Mainway0", new Vector3(0.0f, -0.25f, 20.50f), new Vector3(7.60f, 0.50f, 2.30f));
            AddStairRamp(colRoot.transform, "Ramp_MainwayFlight1", 0.0f, 7.60f, 21.225f, 0.00f, 24.525f, 1.20f, 0.45f);
            AddBoxCollider(colRoot.transform, "Floor_Mainway1", new Vector3(0.0f, 1.20f - 0.25f, 27.00f), new Vector3(7.60f, 0.50f, 4.70f));
            AddStairRamp(colRoot.transform, "Ramp_MainwayFlight2", 0.0f, 7.60f, 28.925f, 1.20f, 31.125f, 2.00f, 0.45f);
            AddBoxCollider(colRoot.transform, "Floor_Mainway2", new Vector3(0.0f, 2.00f - 0.25f, 33.90f), new Vector3(7.60f, 0.50f, 5.30f));
            AddStairRamp(colRoot.transform, "Ramp_MainwayFlight3", 0.0f, 7.60f, 36.125f, 2.00f, 40.525f, 3.60f, 0.45f);

            // Mainway flanking townhouse facade walls (West split cleanly at Z=31.95..35.05 for Upper Alley; East recessed for Wall Fountain!)
            AddBoxCollider(colRoot.transform, "Wall_MainwayWestSouth", new Vector3(-3.98f, 4.5f, 25.725f), new Vector3(0.60f, 9.5f, 12.45f));
            AddBoxCollider(colRoot.transform, "Wall_MainwayWestNorth", new Vector3(-3.98f, 6.0f, 37.95f),  new Vector3(0.60f, 9.5f, 5.80f));
            AddBoxCollider(colRoot.transform, "Wall_MainwayEastSouth", new Vector3(+3.98f, 4.5f, 25.75f),  new Vector3(0.60f, 9.5f, 12.50f));
            AddBoxCollider(colRoot.transform, "Wall_MainwayEastFountain", new Vector3(+4.22f, 4.5f, 33.50f), new Vector3(0.60f, 9.5f, 3.20f));
            AddBoxCollider(colRoot.transform, "Wall_MainwayEastNorth", new Vector3(+3.98f, 6.0f, 37.90f),  new Vector3(0.60f, 9.5f, 5.80f));
            // Mainway & Crossroads sidewalk props & street lamp posts
            AddBoxCollider(colRoot.transform, "Prop_MainwayBarrelWest",  new Vector3(-3.25f, 1.94f, +28.80f), new Vector3(0.64f, 1.32f, 0.64f));
            AddBoxCollider(colRoot.transform, "Prop_MainwayCrateEast",   new Vector3(+3.22f, 1.56f, +25.40f), new Vector3(0.58f, 0.52f, 0.96f));
            AddBoxCollider(colRoot.transform, "Prop_Lamp_MainwayW1",     new Vector3(-3.20f, 3.10f, +25.40f), new Vector3(0.42f, 3.60f, 0.42f));
            AddBoxCollider(colRoot.transform, "Prop_Lamp_MainwayE1",     new Vector3(+3.20f, 3.10f, +28.40f), new Vector3(0.42f, 3.60f, 0.42f));
            AddBoxCollider(colRoot.transform, "Prop_Lamp_MainwayW2",     new Vector3(-3.20f, 3.90f, +35.80f), new Vector3(0.42f, 3.60f, 0.42f));
            AddBoxCollider(colRoot.transform, "Prop_Lamp_CrossroadsW1",  new Vector3(-4.55f, 5.40f, +42.40f), new Vector3(0.42f, 3.60f, 0.42f));
            AddBoxCollider(colRoot.transform, "Prop_Lamp_CrossroadsW2",  new Vector3(-4.55f, 5.40f, +49.80f), new Vector3(0.42f, 3.60f, 0.42f));
            AddBoxCollider(colRoot.transform, "Prop_Lamp_CrossroadsE1",  new Vector3(+4.75f, 5.40f, +50.00f), new Vector3(0.42f, 3.60f, 0.42f));

            // 4b. Sightseer's Crossroads Plaza (X in [-5.4..+5.4], Z in [40.8..52.6], Y = 3.60)
            AddBoxCollider(colRoot.transform, "Floor_Crossroads", new Vector3(0.0f, 3.60f - 0.25f, 46.65f), new Vector3(11.10f, 0.50f, 12.10f));
            // Pentagonal Crossroads planter collider (3 overlapping rotated boxes matching R_cope_out=1.68m pentagon!)
            AddBoxCollider(colRoot.transform, "Prop_FingerpostPlanter_A", new Vector3(0.0f, 3.60f + 0.55f, 46.28f), new Vector3(2.62f, 1.10f, 2.38f));
            AddBoxCollider(colRoot.transform, "Prop_FingerpostPlanter_B", new Vector3(0.0f, 3.60f + 0.55f, 46.52f), new Vector3(2.15f, 1.10f, 2.68f), new Vector3(0f, 36f, 0f));
            AddBoxCollider(colRoot.transform, "Prop_FingerpostPlanter_C", new Vector3(0.0f, 3.60f + 0.55f, 46.52f), new Vector3(2.15f, 1.10f, 2.68f), new Vector3(0f, -36f, 0f));
            AddBoxCollider(colRoot.transform, "Wall_CrossroadsWest",    new Vector3(-5.68f, 6.8f, 46.70f), new Vector3(0.60f, 7.5f, 12.40f));
            AddBoxCollider(colRoot.transform, "Wall_CrossroadsSWJog",   new Vector3(-4.60f, 6.8f, 40.65f), new Vector3(2.20f, 7.5f, 0.70f));
            AddBoxCollider(colRoot.transform, "Wall_CrossroadsSEJog",   new Vector3(+4.60f, 6.8f, 41.05f), new Vector3(2.20f, 7.5f, 0.70f));
            AddBoxCollider(colRoot.transform, "Wall_CrossroadsNEStub",  new Vector3(+5.62f, 6.8f, 51.85f), new Vector3(0.70f, 7.5f, 2.30f));
            AddBoxCollider(colRoot.transform, "Wall_NorthTownGate",     new Vector3(0.0f,   6.8f, 52.60f), new Vector3(12.00f, 7.5f, 0.90f));

            // 4c. Reddington Boardwalk Overlook (X in [+5.4..+14.8], Z in [41.4..50.8], Y = 3.60)
            AddBoxCollider(colRoot.transform, "Floor_Boardwalk",       new Vector3(+10.05f, 3.60f - 0.25f, 46.10f), new Vector3(9.60f, 0.50f, 9.40f));
            AddBoxCollider(colRoot.transform, "Wall_BoardwalkNorth",   new Vector3(+10.10f, 5.4f, 50.85f), new Vector3(9.80f, 3.8f, 0.50f));
            AddBoxCollider(colRoot.transform, "Wall_BoardwalkSouth",   new Vector3(+10.10f, 5.4f, 41.35f), new Vector3(9.80f, 3.8f, 0.50f));
            AddBoxCollider(colRoot.transform, "Wall_BoardwalkEast",    new Vector3(+14.80f, 5.4f, 46.10f), new Vector3(0.55f, 3.8f, 10.00f));
            AddBoxCollider(colRoot.transform, "Prop_BoardwalkBenchS",  new Vector3(+9.60f,  3.60f + 0.45f, 42.35f), new Vector3(1.82f, 0.90f, 0.62f), new Vector3(0f, 168f, 0f));
            AddBoxCollider(colRoot.transform, "Prop_BoardwalkBenchN",  new Vector3(+12.25f, 3.60f + 0.45f, 44.85f), new Vector3(0.62f, 0.90f, 1.82f), new Vector3(0f, +12f, 0f));
            AddBoxCollider(colRoot.transform, "Prop_BoardwalkScope",   new Vector3(+13.75f, 3.60f + 0.78f, 43.45f), new Vector3(0.62f, 1.56f, 0.62f));

            // 4d. Quiet West Offshoot ("Upper Alley", branching West from Mainway at Z=33.5 -> turning North along X=-24.0 to Hartley's Gate!)
            AddBoxCollider(colRoot.transform, "Floor_Offshoot0", new Vector3(-5.10f, 2.00f - 0.25f, 33.50f), new Vector3(3.10f, 0.50f, 3.40f));
            AddStairRampX(colRoot.transform,  "Ramp_OffshootWest1", 33.50f, 3.40f, -6.225f, 2.00f, -10.625f, 3.60f, 0.45f);
            AddBoxCollider(colRoot.transform, "Floor_Offshoot1", new Vector3(-12.80f, 3.60f - 0.25f, 33.50f), new Vector3(4.10f, 0.50f, 3.40f));
            AddStairRampX(colRoot.transform,  "Ramp_OffshootWest2", 33.50f, 3.40f, -14.425f, 3.60f, -18.825f, 5.20f, 0.45f);
            AddBoxCollider(colRoot.transform, "Floor_OffshootCorner", new Vector3(-22.40f, 5.20f - 0.25f, 33.50f), new Vector3(6.90f, 0.50f, 3.40f));
            AddBoxCollider(colRoot.transform, "Floor_OffshootNorth",  new Vector3(ValetOffsetX, 5.20f - 0.25f, 39.65f), new Vector3(3.60f, 0.50f, 9.40f));
            // Airtight flanking stone garden walls along West & North legs of Upper Alley
            AddBoxCollider(colRoot.transform, "Wall_OffshootWestSouth", new Vector3(-14.70f, 5.8f, 31.68f), new Vector3(22.60f, 7.6f, 0.60f));
            AddBoxCollider(colRoot.transform, "Wall_OffshootWestNorth", new Vector3(-12.95f, 5.8f, 35.32f), new Vector3(18.70f, 7.6f, 0.60f));
            AddBoxCollider(colRoot.transform, "Wall_OffshootCornerWest", new Vector3(-25.95f, 7.2f, 38.00f), new Vector3(0.60f, 7.6f, 13.00f));
            AddBoxCollider(colRoot.transform, "Wall_OffshootNorthEast",  new Vector3(-22.05f, 7.2f, 39.65f), new Vector3(0.60f, 7.6f, 9.20f));

            // 5. Valet Estate Courtyard plateau & perimeter walls (parented under valetColRoot at X = ValetOffsetX = -24.0!)
            AddBoxCollider(valetColRoot.transform, "Floor_ValetCourtyard", new Vector3(0.0f, 5.20f - 0.25f, 56.70f), new Vector3(23.20f, 0.50f, 25.40f));
            AddBoxCollider(valetColRoot.transform, "Wall_CourtyardSouthLeft", new Vector3(-6.75f, 7.0f, 44.20f), new Vector3(10.10f, 4.0f, 0.70f));
            AddBoxCollider(valetColRoot.transform, "Wall_CourtyardSouthRight", new Vector3(+6.75f, 7.0f, 44.20f), new Vector3(10.10f, 4.0f, 0.70f));
            AddBoxCollider(valetColRoot.transform, "Wall_CourtyardWest", new Vector3(-11.40f, 7.0f, 56.70f), new Vector3(0.70f, 4.0f, 25.80f));
            AddBoxCollider(valetColRoot.transform, "Wall_CourtyardEast", new Vector3(+11.40f, 7.0f, 56.70f), new Vector3(0.70f, 4.0f, 25.80f));
            AddBoxCollider(valetColRoot.transform, "Wall_CourtyardNorth", new Vector3(0.0f, 7.0f, 69.20f), new Vector3(23.60f, 4.0f, 0.70f));

            // 6. Valet's House Front Porch Steps & Ground Floor (parented under valetColRoot!)
            AddStairRamp(valetColRoot.transform, "Ramp_ValetPorchStep", 0.0f, 3.50f, 53.72f, 5.20f, 54.46f, 5.56f, 0.36f);
            AddBoxCollider(valetColRoot.transform, "Floor_ValetPorchLanding", new Vector3(0.0f, 5.56f - 0.25f, 55.145f), new Vector3(3.50f, 0.50f, 1.41f));
            AddBoxCollider(valetColRoot.transform, "Floor_ValetGround", new Vector3(0.0f, 5.56f - 0.25f, 60.20f), new Vector3(10.8f, 0.5f, 9.1f));
            AddBoxCollider(valetColRoot.transform, "Wall_ValetFrontLeft", new Vector3(-3.325f, 8.8f, 55.95f), new Vector3(4.80f, 7.0f, 0.55f));
            AddBoxCollider(valetColRoot.transform, "Wall_ValetFrontRight", new Vector3(+3.325f, 8.8f, 55.95f), new Vector3(4.80f, 7.0f, 0.55f));
            // Upper transom & 2nd-floor South arched window blocker (seals the gap above the ground-floor front doorway!)
            AddBoxCollider(valetColRoot.transform, "Wall_ValetFrontUpper", new Vector3(0.0f, 10.35f, 55.95f), new Vector3(2.20f, 4.30f, 0.55f));
            AddBoxCollider(valetColRoot.transform, "Wall_ValetBackNorth", new Vector3(0.0f, 8.8f, 64.62f), new Vector3(11.45f, 7.0f, 0.56f));
            AddBoxCollider(valetColRoot.transform, "Wall_ValetWest", new Vector3(-5.45f, 8.8f, 60.28f), new Vector3(0.55f, 7.0f, 9.25f));
            AddBoxCollider(valetColRoot.transform, "Wall_ValetEast", new Vector3(+5.45f, 8.8f, 60.28f), new Vector3(0.55f, 7.0f, 9.25f));

            // 7. Valet House Interior Staircase smooth ramp + airtight under-stair/balustrade colliders
            AddStairRamp(valetColRoot.transform, "Ramp_ValetStairs", 4.40f, 1.72f, 62.75f, 5.56f, 57.95f, 8.86f, 0.36f);
            // West balustrade & under-stair wainscot wall (prevents clipping sideways through handrail or into under-stair cavity)
            AddBoxCollider(valetColRoot.transform, "Guard_ValetStairWestSide", new Vector3(3.56f, 7.21f, 60.225f), new Vector3(0.14f, 3.30f, 4.85f));
            // Solid under-stair cavity blocker strictly below Ramp_ValetStairs (prevents walking North from SE alcove into stair void)
            AddBoxCollider(valetColRoot.transform, "Wall_ValetUnderStairsSouth", new Vector3(4.38f, 6.505f, 58.80f), new Vector3(1.64f, 1.89f, 2.00f));

            // 8. Valet House Upstairs Bedroom floor & stairwell guards
            AddBoxCollider(valetColRoot.transform, "Floor_ValetBedroomMain", new Vector3(-0.775f, 8.86f - 0.18f, 60.20f), new Vector3(8.65f, 0.36f, 8.80f));
            AddBoxCollider(valetColRoot.transform, "Floor_ValetUpperLanding", new Vector3(4.365f, 8.86f - 0.18f, 56.885f), new Vector3(1.77f, 0.36f, 2.17f));
            AddBoxCollider(valetColRoot.transform, "Guard_StairwellRail", new Vector3(3.55f, 10.16f, 61.15f), new Vector3(0.20f, 2.60f, 6.90f));
            AddBoxCollider(valetColRoot.transform, "Wall_ValetBedroomWestKnee", new Vector3(-3.55f, 10.16f, 60.30f), new Vector3(0.22f, 2.60f, 8.50f));

            // 9. Hartley's House Solid Furniture Colliders
            AddBoxCollider(valetColRoot.transform, "Furn_FireplaceHearth",  new Vector3(-4.72f, 6.60f, 60.30f), new Vector3(1.10f, 2.20f, 2.48f));
            AddBoxCollider(valetColRoot.transform, "Furn_FoyerConsole",     new Vector3(-0.15f, 6.08f, 63.88f), new Vector3(1.80f, 1.05f, 0.70f));
            AddBoxCollider(valetColRoot.transform, "Furn_GrandfatherClock", new Vector3(-4.66f, 6.65f, 63.95f), new Vector3(0.84f, 2.20f, 0.65f));
            AddBoxCollider(valetColRoot.transform, "Furn_ParlorSettee",     new Vector3(-2.38f, 6.08f, 62.18f), new Vector3(1.58f, 1.05f, 0.88f), new Vector3(0f, 142f, 0f));
            AddBoxCollider(valetColRoot.transform, "Furn_ParlorArmchair",   new Vector3(-2.42f, 6.18f, 58.38f), new Vector3(0.86f, 1.25f, 0.86f), new Vector3(0f, -142f, 0f));
            AddBoxCollider(valetColRoot.transform, "Furn_FoyerBookshelf",   new Vector3(+1.92f, 6.72f, 56.52f), new Vector3(1.42f, 2.30f, 0.56f));
            AddBoxCollider(valetColRoot.transform, "Furn_BedroomBed",       new Vector3(-2.26f, 9.46f, 62.88f), new Vector3(1.82f, 1.20f, 2.74f));
            AddBoxCollider(valetColRoot.transform, "Furn_BedroomBedBench",  new Vector3(-2.26f, 9.18f, 61.18f), new Vector3(1.52f, 0.62f, 0.62f));
            AddBoxCollider(valetColRoot.transform, "Furn_BedroomNightstand",new Vector3(-1.08f, 9.32f, 64.02f), new Vector3(0.58f, 0.90f, 0.50f));
            AddBoxCollider(valetColRoot.transform, "Furn_BedroomDresser",   new Vector3(+2.58f, 9.42f, 64.02f), new Vector3(1.42f, 1.12f, 0.54f));
            AddBoxCollider(valetColRoot.transform, "Furn_BedroomWardrobe",  new Vector3(-3.10f, 9.96f, 59.35f), new Vector3(0.68f, 2.20f, 1.56f));
            AddBoxCollider(valetColRoot.transform, "Furn_BedroomDesk",      new Vector3(+2.88f, 9.36f, 61.10f), new Vector3(0.86f, 1.00f, 2.24f));
            AddBoxCollider(valetColRoot.transform, "Furn_BedroomBookshelf", new Vector3(-1.68f, 9.90f, 56.60f), new Vector3(1.18f, 2.08f, 0.50f));
            AddBoxCollider(valetColRoot.transform, "Furn_BedroomTrunk",     new Vector3(+1.72f, 9.13f, 56.66f), new Vector3(1.04f, 0.54f, 0.70f));
            AddBoxCollider(valetColRoot.transform, "Furn_BedroomWindowSeat", new Vector3(0.0f, 9.25f, 56.34f), new Vector3(2.16f, 0.78f, 0.42f));
            AddBoxCollider(valetColRoot.transform, "Furn_BedroomValetStand",new Vector3(+1.22f, 9.66f, 63.78f), new Vector3(0.62f, 1.60f, 0.48f));

            // 10. Overhead non-raycast rain/weather roof blockers (Layer 2: Ignore Raycast)
            AddRoofBlockerCollider(valetColRoot.transform, "RoofBlocker_HartleyHouse",  new Vector3(0.0f, 12.60f, 60.25f), new Vector3(12.20f, 1.40f, 10.60f));
            AddRoofBlockerCollider(valetColRoot.transform, "RoofBlocker_HartleyPorch",  new Vector3(0.0f, 8.70f, 54.70f),  new Vector3(4.20f, 0.90f, 2.20f));
            AddRoofBlockerCollider(colRoot.transform, "RoofBlocker_NorthArchway",  new Vector3(0.0f, 5.20f, 18.85f),  new Vector3(5.84f, 1.20f, 5.04f));
            AddRoofBlockerCollider(colRoot.transform, "RoofBlocker_NorthArchwayWings", new Vector3(0.0f, 4.95f, 19.50f), new Vector3(10.80f, 1.20f, 2.30f));
            AddRoofBlockerCollider(colRoot.transform, "RoofBlocker_EastShopRoofs", new Vector3(8.50f, 4.60f, 8.85f),  new Vector3(4.20f, 1.00f, 22.00f));
            AddRoofBlockerCollider(colRoot.transform, "RoofBlocker_WestShopRoofs", new Vector3(-8.50f, 4.60f, 12.10f), new Vector3(4.20f, 1.00f, 16.00f));
        }

        private static void BuildMainwayBazaarShadowVeils(Transform zoneRoot)
        {
            var sh = Shader.Find("Sprites/Default");
            if (sh == null) return;

            // Build one shared elliptical arch-profile veil mesh strictly inset inside the underground
            // Mainway Station Bazaar vault (rx=2.24, rz=1.47, floor=0.34, spring=2.08 -> crown=3.55 < grass 3.88!)
            const int segs = 18;
            const float rx = 2.24f;
            const float rz = 1.47f;
            const float yFloor = 0.33f;
            const float ySpring = 2.08f;

            var verts = new Vector3[segs + 4];
            var uvs = new Vector2[segs + 4];
            var norms = new Vector3[segs + 4];
            verts[0] = new Vector3(0f, 1.80f, 0f); // Center fan hub
            uvs[0] = new Vector2(0.5f, 0.5f);
            norms[0] = Vector3.back;

            // Perimeter clockwise viewed from -Z (South): bottom-left -> arch left-to-right -> bottom-right
            verts[1] = new Vector3(-rx, yFloor, 0f);
            uvs[1] = new Vector2(0f, 0f);
            norms[1] = Vector3.back;
            for (int i = 0; i <= segs; i++)
            {
                float a = Mathf.PI * i / segs;
                float vx = -Mathf.Cos(a) * rx;
                float vy = ySpring + Mathf.Sin(a) * rz;
                verts[2 + i] = new Vector3(vx, vy, 0f);
                uvs[2 + i] = new Vector2(0.5f + vx / (2f * rx), (vy - yFloor) / (ySpring + rz - yFloor));
                norms[2 + i] = Vector3.back;
            }
            verts[segs + 3] = new Vector3(+rx, yFloor, 0f);
            uvs[segs + 3] = new Vector2(1f, 0f);
            norms[segs + 3] = Vector3.back;

            int perimCount = segs + 3;
            var tris = new int[perimCount * 3];
            for (int i = 0; i < perimCount; i++)
            {
                int aIdx = 1 + i;
                int bIdx = 1 + ((i + 1) % perimCount);
                tris[i * 3 + 0] = 0;
                tris[i * 3 + 1] = aIdx;
                tris[i * 3 + 2] = bIdx;
            }

            var veilMesh = new Mesh
            {
                name = "CotR_Red_BazaarShadowVeilMesh",
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            veilMesh.vertices = verts;
            veilMesh.normals = norms;
            veilMesh.uv = uvs;
            veilMesh.triangles = tris;
            veilMesh.RecalculateBounds();

            var veilsRoot = new GameObject("Reddington_BazaarShadowVeils");
            veilsRoot.transform.SetParent(zoneRoot, false);

            // 4 fog-immune layered shadow veils progressively obscuring Bay 2 -> Bay 3 into total darkness
            // (remaining visibility behind each veil: 76% -> 46% -> 18% -> 3% -> 0% void cap at Z=69.75!)
            var specs = new (float z, float alpha, int queue, Color rgb)[]
            {
                (61.32f, 0.24f, 3001, new Color(0.014f, 0.013f, 0.020f, 1f)),
                (63.25f, 0.40f, 3002, new Color(0.012f, 0.011f, 0.018f, 1f)),
                (65.15f, 0.60f, 3003, new Color(0.010f, 0.009f, 0.015f, 1f)),
                (67.35f, 0.84f, 3004, new Color(0.008f, 0.008f, 0.012f, 1f)),
            };

            for (int i = 0; i < specs.Length; i++)
            {
                var sp = specs[i];
                var go = new GameObject($"BazaarShadowVeil_{i + 1}");
                go.layer = 2; // Ignore Raycast
                go.transform.SetParent(veilsRoot.transform, false);
                go.transform.localPosition = new Vector3(8.50f, 0f, sp.z);
                go.AddComponent<MeshFilter>().sharedMesh = veilMesh;
                var mat = new Material(sh)
                {
                    name = $"CotR_Red_BazaarShadowVeilMat_{i + 1}",
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                mat.color = new Color(sp.rgb.r, sp.rgb.g, sp.rgb.b, sp.alpha);
                mat.renderQueue = sp.queue;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = mat;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;
            }
        }

        private static void AddRoofBlockerCollider(Transform parent, string name, Vector3 localPos, Vector3 size)
        {
            var go = new GameObject(name);
            go.layer = 2; // Ignore Raycast (never intercepts cursor hover or interactables)
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            var bc = go.AddComponent<BoxCollider>();
            bc.isTrigger = false;
            bc.size = size;
        }

        /// <summary>
        /// Auto-skipped runtime trim patch: frames the South side of Hartley's upstairs bedroom doorway
        /// (X=+3.55, Z=56.15..56.29) with a matching walnut jamb so the cream plaster wall never terminates
        /// raw in mid-air beside the SE stair-landing window. Automatically skipped once interior OBJ is re-exported.
        /// </summary>
        private static void BuildValetDoorwaySouthJambPatch(Transform zoneRoot, Material masterMat)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = "ValetDoorway_SouthJamb";
            var col = go.GetComponent<Collider>();
            if (col != null) Object.Destroy(col);
            go.transform.SetParent(zoneRoot, false);
            go.transform.localPosition = new Vector3(+3.55f, 10.07f, 56.22f);
            go.transform.localScale = new Vector3(0.24f, 2.42f, 0.14f);
            var mr = go.GetComponent<MeshRenderer>();
            if (mr != null)
            {
                mr.sharedMaterial = GetOrCreateReddingtonMaterial("valet_walnut_grain", masterMat);
                mr.shadowCastingMode = ShadowCastingMode.On;
                mr.receiveShadows = true;
            }
        }

        private static void AddBoxCollider(Transform parent, string name, Vector3 localPos, Vector3 size, Vector3? euler = null)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            if (euler.HasValue)
                go.transform.localRotation = Quaternion.Euler(euler.Value);
            var bc = go.AddComponent<BoxCollider>();
            bc.size = size;
        }

        private static float AlleyCenterX(float z)
        {
            float t = Mathf.Clamp01((z - 19.5f) / 24.0f);
            return 1.25f * Mathf.Sin(t * Mathf.PI) * (1.0f - 0.35f * t);
        }

        private static float AlleyApproxElevation(float z)
        {
            if (z <= 20.5f) return 0.0f;
            if (z >= 41.5f) return 5.20f;
            return ((z - 20.5f) / 21.0f) * 5.20f;
        }

        private static void AddStairRamp(
            Transform parent,
            string name,
            float centerX,
            float width,
            float zBottom,
            float yBottom,
            float zTop,
            float yTop,
            float thickness = 0.45f)
        {
            float dz = zTop - zBottom;
            float dy = yTop - yBottom;
            float horiz = Mathf.Abs(dz);
            float length = Mathf.Sqrt(horiz * horiz + dy * dy);
            float slopeRad = Mathf.Atan2(dy, horiz);
            float slopeDeg = slopeRad * Mathf.Rad2Deg;
            float midY = 0.5f * (yBottom + yTop);
            float midZ = 0.5f * (zBottom + zTop);
            float halfT = 0.5f * thickness;

            // Offset box center by -thickness/2 along the top face normal so the TOP surface
            // passes cleanly through (zBottom, yBottom) and (zTop, yTop) with zero vertical bias.
            float eulerX = dz >= 0f ? -slopeDeg : slopeDeg;
            float centerY = midY - halfT * Mathf.Cos(slopeRad);
            float centerZ = dz >= 0f
                ? midZ + halfT * Mathf.Sin(slopeRad)
                : midZ - halfT * Mathf.Sin(slopeRad);

            AddBoxCollider(
                parent,
                name,
                new Vector3(centerX, centerY, centerZ),
                new Vector3(width, thickness, length),
                new Vector3(eulerX, 0f, 0f));
        }

        private static void AddStairRampX(
            Transform parent,
            string name,
            float centerZ,
            float widthZ,
            float xBottom,
            float yBottom,
            float xTop,
            float yTop,
            float thickness = 0.45f)
        {
            float dx = xTop - xBottom;
            float dy = yTop - yBottom;
            float horiz = Mathf.Abs(dx);
            float length = Mathf.Sqrt(horiz * horiz + dy * dy);
            float slopeRad = Mathf.Atan2(dy, horiz);
            float slopeDeg = slopeRad * Mathf.Rad2Deg;
            float midY = 0.5f * (yBottom + yTop);
            float midX = 0.5f * (xBottom + xTop);
            float halfT = 0.5f * thickness;

            // Unity +Z rotation tilts +X up (+slopeDeg when dx > 0, -slopeDeg when dx < 0)
            float eulerZ = dx >= 0f ? slopeDeg : -slopeDeg;
            float centerY = midY - halfT * Mathf.Cos(slopeRad);
            float centerX = dx >= 0f
                ? midX + halfT * Mathf.Sin(slopeRad)
                : midX - halfT * Mathf.Sin(slopeRad);

            AddBoxCollider(
                parent,
                name,
                new Vector3(centerX, centerY, centerZ),
                new Vector3(length, thickness, widthZ),
                new Vector3(0f, 0f, eulerZ));
        }

        private void BuildZoneLighting(Transform root, Transform valetRoot)
        {
            var lightRoot = new GameObject("Reddington_Lights");
            lightRoot.transform.SetParent(root, false);
            var valetLightRoot = new GameObject("Reddington_ValetLights");
            valetLightRoot.transform.SetParent(valetRoot, false);

            // Crisp raking alpine twilight directional key light with real soft shadows (Secret Garden / Trading Post depth!)
            var sunGo = new GameObject("Reddington_Sun");
            sunGo.transform.SetParent(lightRoot.transform, false);
            sunGo.transform.localRotation = Quaternion.Euler(36f, -48f, 0f);
            _sunLight = sunGo.AddComponent<Light>();
            _sunLight.type = LightType.Directional;
            _sunLight.color = SunExtDryColor;
            _sunLight.intensity = SunExtDryIntensity;
            _sunLight.shadows = LightShadows.Soft;
            _sunLight.shadowStrength = 0.68f;
            _sunLight.shadowBias = 0.05f;
            _sunLight.shadowNormalBias = 0.35f;

            // Calibrated Mt. Holly exterior warm tungsten amber point lights (cozy chiaroscuro pools, zero harsh white wall rings!)
            Color warmAmber = new Color(1.00f, 0.66f, 0.28f, 1f);
            AddLocalPointLight(lightRoot.transform, "Lamp_MarketSW", new Vector3(-4.6f, 3.2f, -1.2f), warmAmber, 0.55f, 8.8f);
            AddLocalPointLight(lightRoot.transform, "Lamp_ParkingAlley", new Vector3(-8.5f, 3.1f, 2.2f), warmAmber, 0.55f, 8.2f);
            // Downward/streetward-aimed warm curb spotlight outside Gift Shop (washes wet cobbles & threshold without a plaster bullseye!)
            AddLocalSpotLight(lightRoot.transform, "Lamp_GiftShop", new Vector3(4.8f, 3.1f, 1.2f), new Vector3(74f, -90f, 0f), warmAmber, 0.62f, 8.5f, 115f);
            // Cozy warm interior showcase spotlights inside the open Gift Shop doorway alcove & bay window (rain-only!)
            Color shopInteriorWarm = new Color(1.00f, 0.76f, 0.42f, 1f);
            _giftShopAlcoveLight = AddLocalSpotLight(lightRoot.transform, "Lamp_GiftShopAlcove", new Vector3(6.98f, 2.46f, 0.95f), new Vector3(42f, 90f, 0f), shopInteriorWarm, 0.80f, 3.8f, 132f);
            _giftShopWindowLight = AddLocalSpotLight(lightRoot.transform, "Lamp_GiftShopWindow", new Vector3(6.28f, 2.52f, 3.40f), new Vector3(58f, 90f, 0f), shopInteriorWarm, 0.88f, 4.0f, 136f);
            _giftShopAlcoveLight.enabled = _isRainCached;
            _giftShopWindowLight.enabled = _isRainCached;
            // Warm interior showcase spotlights inside the always-open Provisioner doorway alcove & multi-pane bay display window!
            AddLocalSpotLight(lightRoot.transform, "Lamp_ProvisionerAlcove", new Vector3(-7.15f, 2.44f, +10.75f), new Vector3(44f, -90f, 0f), shopInteriorWarm, 0.88f, 4.0f, 134f);
            AddLocalSpotLight(lightRoot.transform, "Lamp_ProvisionerWindow", new Vector3(-6.44f, 2.48f, +12.55f), new Vector3(54f, -90f, 0f), shopInteriorWarm, 0.96f, 4.2f, 138f);
            AddLocalSpotLight(lightRoot.transform, "Lamp_ProvisionerSign",   new Vector3(-5.15f, 3.68f, +11.72f), new Vector3(10f, -90f, 0f), warmAmber,        0.38f, 4.4f, 112f);
            AddLocalPointLight(lightRoot.transform, "Lamp_MarketMid", new Vector3(0.0f, 4.2f, 11.5f), warmAmber, 0.42f, 11.0f);
            AddLocalPointLight(lightRoot.transform, "Lamp_NorthArchVault", new Vector3(0.0f, 3.85f, 18.85f), warmAmber, 0.34f, 6.0f);
            AddLocalPointLight(lightRoot.transform, "Lamp_MainwayLower", new Vector3(0.0f, 4.2f, 26.5f), warmAmber, 0.52f, 10.5f);
            AddLocalPointLight(lightRoot.transform, "Lamp_MainwayMid",   new Vector3(0.0f, 5.2f, 34.5f), warmAmber, 0.52f, 10.5f);
            AddLocalPointLight(lightRoot.transform, "Lamp_Crossroads",   new Vector3(0.0f, 7.2f, 46.8f), warmAmber, 0.58f, 13.5f);
            AddLocalPointLight(lightRoot.transform, "Lamp_Boardwalk",    new Vector3(+12.6f, 6.6f, 46.2f), warmAmber, 0.52f, 11.5f);
            AddLocalPointLight(lightRoot.transform, "Lamp_MainwaySubwayArch", new Vector3(+8.50f, 6.85f, 49.75f), warmAmber, 0.50f, 7.8f);
            AddLocalPointLight(lightRoot.transform, "Lamp_MainwayBazaar",    new Vector3(+8.50f, 1.88f, 59.30f), new Color(1.00f, 0.56f, 0.18f, 1f), 0.96f, 6.5f);
            AddLocalPointLight(lightRoot.transform, "Lamp_MainwayBazaarMid", new Vector3(+8.50f, 1.85f, 62.60f), new Color(0.95f, 0.42f, 0.12f, 1f), 0.28f, 3.8f);
            AddLocalPointLight(lightRoot.transform, "Lamp_UpperAlleyMid",new Vector3(-13.0f, 6.2f, 33.5f), warmAmber, 0.48f, 10.0f);
            AddLocalPointLight(lightRoot.transform, "Lamp_UpperAlleyBend",new Vector3(-24.0f, 7.8f, 38.5f), warmAmber, 0.48f, 10.0f);
            AddLocalPointLight(valetLightRoot.transform, "Lamp_ValetGate", new Vector3(0.0f, 7.9f, 44.5f), warmAmber, 0.62f, 9.0f);
            AddLocalPointLight(valetLightRoot.transform, "Lamp_ValetPorch", new Vector3(0.0f, 7.55f, 54.65f), warmAmber, 0.30f, 4.4f);
            // Warm distant streetlamp & courtyard pools down West High Road, Press Lane & East High Street
            // (Kept clear of the West-facing Bequest brick/concrete walls at X=+25.2/+34.5 so PointLights never cast hard toon-ramp circles!)
            AddLocalPointLight(lightRoot.transform, "Lamp_WestHighRoad", new Vector3(-16.5f, 2.8f, 2.0f), warmAmber, 0.50f, 11.5f);
            AddLocalPointLight(lightRoot.transform, "Lamp_PressLane", new Vector3(+14.8f, 1.2f, -3.85f), warmAmber, 0.48f, 9.2f);
            AddLocalPointLight(lightRoot.transform, "Lamp_RuffingtonSign", new Vector3(+19.8f, 0.5f, -2.1f), warmAmber, 0.34f, 5.8f);
            AddLocalPointLight(lightRoot.transform, "Lamp_EastHighStreet", new Vector3(+19.5f, 2.4f, 13.3f), warmAmber, 0.50f, 10.5f);
            AddLocalPointLight(lightRoot.transform, "Lamp_SynkaSign", new Vector3(+29.8f, 1.4f, 13.8f), new Color(0.72f, 0.88f, 0.96f, 1f), 0.36f, 5.6f);

            // Bedroom-calibrated layered warm + cool twilight interior lighting inside Hartley's House (parented under valetLightRoot!)
            Color hearthGlow = new Color(1.00f, 0.56f, 0.18f, 1f);
            Color warmLamp   = new Color(0.96f, 0.76f, 0.44f, 1f);
            Color warmFill   = new Color(0.92f, 0.84f, 0.70f, 1f);
            Color coolWindow = new Color(0.52f, 0.66f, 0.84f, 1f);
            AddLocalSpotLight(valetLightRoot.transform,  "Lamp_ValetHearth",        new Vector3(-4.72f, 6.32f, 60.30f), new Vector3(8f, 90f, 0f),   hearthGlow, 0.88f, 7.4f, 135f);
            AddLocalSpotLight(valetLightRoot.transform,  "Lamp_ValetConsoleLamp",   new Vector3(-0.62f, 7.02f, 63.65f), new Vector3(32f, 180f, 0f), warmLamp,   0.54f, 5.2f, 128f);
            AddLocalPointLight(valetLightRoot.transform, "Lamp_ValetFoyerCeiling",  new Vector3(-0.15f, 7.65f, 60.15f), warmFill,   0.46f, 5.3f);
            AddLocalSpotLight(valetLightRoot.transform,  "Lamp_ValetStairs",        new Vector3(+4.45f, 9.30f, 60.10f), new Vector3(42f, -90f, 0f), warmLamp,   0.44f, 5.6f, 128f);
            AddLocalSpotLight(valetLightRoot.transform,  "Lamp_ValetBedside",       new Vector3(-1.12f, 10.18f, 63.70f), new Vector3(38f, 180f, 0f), warmLamp,   0.56f, 5.0f, 132f);
            AddLocalPointLight(valetLightRoot.transform, "Lamp_ValetBanker",        new Vector3(+2.55f, 10.18f, 61.15f), warmAmber,  0.58f, 5.0f);
            AddLocalPointLight(valetLightRoot.transform, "Lamp_ValetBedroomCeiling",new Vector3(+0.00f, 10.85f, 60.50f), warmFill,   0.44f, 5.2f);
            AddLocalSpotLight(valetLightRoot.transform,  "Lamp_ValetWindowMoon",    new Vector3(+0.00f, 10.95f, 64.05f), new Vector3(28f, 180f, 0f), coolWindow, 0.40f, 5.5f, 130f);

            // Dedicated Layer-11 (`Light Layer 1`) gentle unshadowed Point Lights for the 3 distant 3D landmark dioramas
            // (exact vanilla `ORINDIAN RUINS/Alternate Views/Point Light` technique: Bequest FORWARDADD has no FOG_EXP,
            // so a very subtle intensity lets architectural silhouettes softly emerge from 80%+ exponential mist!)
            _distantLandmarkLights.Clear();
            AddDistantLandmarkLight(lightRoot.transform, "Light_DistantManor",      new Vector3(+8.0f,  +32.0f, -203.0f), new Color(0.74f, 0.82f, 0.92f, 1f), 0.12f, 58f);
            AddDistantLandmarkLight(lightRoot.transform, "Light_DistantBotanical",  new Vector3(+204.0f, +28.0f,  -62.0f), new Color(0.72f, 0.86f, 0.94f, 1f), 0.16f, 95f);
            AddDistantLandmarkLight(lightRoot.transform, "Light_DistantFeatherfall",new Vector3(-22.0f,  +58.0f, +264.0f), new Color(0.84f, 0.86f, 0.90f, 1f), 0.18f, 105f);
        }

        private readonly List<(Light Light, float DryIntensity)> _distantLandmarkLights = new List<(Light, float)>(4);

        private void AddDistantLandmarkLight(Transform parent, string name, Vector3 localPos, Color color, float dryIntensity, float range)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            var l = go.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = color;
            l.intensity = _isRainCached ? dryIntensity * 1.10f : dryIntensity;
            l.range = range;
            l.shadows = LightShadows.None;
            l.cullingMask = 1 << 11; // Light Layer 1 ONLY (reddington_landmarks)
            _distantLandmarkLights.Add((l, dryIntensity));
        }

        private void SyncDistantLandmarkLighting(float mult)
        {
            for (int i = 0; i < _distantLandmarkLights.Count; i++)
            {
                var entry = _distantLandmarkLights[i];
                if (entry.Light != null)
                    entry.Light.intensity = entry.DryIntensity * mult;
            }
        }

        private Light AddLocalPointLight(Transform parent, string name, Vector3 localPos, Color color, float intensity, float range)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            var l = go.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = color;
            l.intensity = intensity;
            l.range = range;
            l.shadows = LightShadows.None;
            _localLights.Add(l);
            return l;
        }

        private Light AddLocalSpotLight(Transform parent, string name, Vector3 localPos, Vector3 localEuler, Color color, float intensity, float range, float spotAngle)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = Quaternion.Euler(localEuler);
            var l = go.AddComponent<Light>();
            l.type = LightType.Spot;
            l.color = color;
            l.intensity = intensity;
            l.range = range;
            l.spotAngle = spotAngle;
            l.shadows = LightShadows.None;
            _localLights.Add(l);
            return l;
        }

        private static Material _rainParticleMat;
        private static Material _leafParticleMat;
        private static Material _steamParticleMat;

        private void BuildWeatherParticles(Transform root)
        {
            _weatherParticlesGo = new GameObject("Reddington_WeatherParticles");
            _weatherParticlesGo.transform.SetParent(root, false);

            EnsureParticleMaterials();

            // World-colliding 3D rain streaks for Purple Mora-Jai Rain visits covering Market Square,
            // Stepped Alley, and Hartley's Courtyard (Z in [-12..+70]), while RoofBlocker colliders kill
            // drops cleanly at roof height over Hartley's House, porch, North Archway, and shop alcoves!
            var rainGo = new GameObject("RainParticles");
            rainGo.transform.SetParent(_weatherParticlesGo.transform, false);
            rainGo.transform.localPosition = new Vector3(-9f, 22f, 30f);
            var rainPs = rainGo.AddComponent<ParticleSystem>();
            var rMain = rainPs.main;
            rMain.loop = true;
            rMain.simulationSpace = ParticleSystemSimulationSpace.World;
            rMain.startLifetime = CurveConst(rMain.startLifetime, 1.65f);
            rMain.startSpeed = CurveConst(rMain.startSpeed, 19f);
            rMain.startSize = CurveConst(rMain.startSize, 0.13f);
            rMain.maxParticles = 900;
            rMain.startColor = GradConst(rMain.startColor, new Color(0.68f, 0.78f, 0.92f, 0.45f));
            var rEmit = rainPs.emission;
            rEmit.rateOverTime = CurveConst(rEmit.rateOverTime, 480f);
            var rShape = rainPs.shape;
            rShape.shapeType = ParticleSystemShapeType.Box;
            // rainGo is rotated 90° around X (local +Z points down, local +Y points North),
            // so (X=58m E-W, Y=86m N-S, Z=1m thick) forms a horizontal rain sheet at Y=22m!
            rShape.scale = new Vector3(58f, 86f, 1f);
            var rCol = rainPs.collision;
            rCol.enabled = true;
            rCol.type = ParticleSystemCollisionType.World;
            rCol.mode = ParticleSystemCollisionMode.Collision3D;
            rCol.lifetimeLoss = CurveConst(rCol.lifetimeLoss, 1.0f);
            rCol.bounce = CurveConst(rCol.bounce, 0f);
            var rainRenderer = rainGo.GetComponent<ParticleSystemRenderer>();
            if (rainRenderer != null && _rainParticleMat != null)
            {
                rainRenderer.sharedMaterial = _rainParticleMat;
                rainRenderer.renderMode = ParticleSystemRenderMode.Stretch;
                rainRenderer.lengthScale = 5.5f;
                rainRenderer.velocityScale = 0.04f;
            }
            rainGo.transform.localRotation = Quaternion.Euler(90f, 0f, 6f);
            rainGo.SetActive(false);

            // Gentle drifting muted sage-pine wind leaves strictly for Green Mora-Jai Windy visits
            var leafGo = new GameObject("WindLeafParticles");
            leafGo.transform.SetParent(_weatherParticlesGo.transform, false);
            leafGo.transform.localPosition = new Vector3(-12f, 6.5f, 12f);
            var leafPs = leafGo.AddComponent<ParticleSystem>();
            var lMain = leafPs.main;
            lMain.loop = true;
            lMain.startLifetime = CurveConst(lMain.startLifetime, 6.5f);
            lMain.startSpeed = CurveConst(lMain.startSpeed, 3.0f);
            lMain.startSize = CurveConst(lMain.startSize, 0.11f);
            var startRot = lMain.startRotation;
            startRot.mode = ParticleSystemCurveMode.TwoConstants;
            startRot.constantMin = 0f;
            startRot.constantMax = Mathf.PI * 2f;
            lMain.startRotation = startRot;
            lMain.maxParticles = 96;
            lMain.startColor = GradConst(lMain.startColor, new Color(0.08f, 0.16f, 0.09f, 0.76f));
            var lRot = leafPs.rotationOverLifetime;
            lRot.enabled = true;
            var rotZ = lRot.z;
            rotZ.mode = ParticleSystemCurveMode.TwoConstants;
            rotZ.constantMin = -1.6f;
            rotZ.constantMax = 1.6f;
            lRot.z = rotZ;
            var lEmit = leafPs.emission;
            lEmit.rateOverTime = CurveConst(lEmit.rateOverTime, 12f);
            var lShape = leafPs.shape;
            lShape.shapeType = ParticleSystemShapeType.Box;
            lShape.scale = new Vector3(12f, 8f, 44f);
            var leafRenderer = leafGo.GetComponent<ParticleSystemRenderer>();
            if (leafRenderer != null && _leafParticleMat != null)
            {
                leafRenderer.sharedMaterial = _leafParticleMat;
                leafRenderer.renderMode = ParticleSystemRenderMode.Billboard;
            }
            leafGo.transform.localRotation = Quaternion.Euler(12f, 76f, 0f);
            leafGo.SetActive(false);

            // Soft rising steam plumes from the 2 outdoor café bistro teacups (replaces frozen static 3D steam spheres!)
            var steamRoot = new GameObject("BistroTeacupSteam");
            steamRoot.transform.SetParent(_weatherParticlesGo.transform, false);
            AddTeacupSteamEmitter(steamRoot.transform, "TeacupSteam_West", new Vector3(-2.67f, 0.93f, -1.59f));
            AddTeacupSteamEmitter(steamRoot.transform, "TeacupSteam_East", new Vector3(-2.23f, 0.93f, -1.70f));
        }

        private static void AddTeacupSteamEmitter(Transform parent, string name, Vector3 localPos)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f); // Emit gently straight upward (+Y)
            var ps = go.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.loop = true;
            main.startLifetime = CurveConst(main.startLifetime, 1.55f);
            main.startSpeed = CurveConst(main.startSpeed, 0.22f);
            main.startSize = CurveConst(main.startSize, 0.085f);
            main.maxParticles = 18;
            main.startColor = GradConst(main.startColor, new Color(0.86f, 0.90f, 0.95f, 0.22f));
            var emit = ps.emission;
            emit.rateOverTime = CurveConst(emit.rateOverTime, 5.5f);
            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 12f;
            shape.radius = 0.022f;
            var pr = go.GetComponent<ParticleSystemRenderer>();
            if (pr != null && _steamParticleMat != null)
            {
                pr.sharedMaterial = _steamParticleMat;
                pr.renderMode = ParticleSystemRenderMode.Billboard;
            }
        }

        private static void EnsureParticleMaterials()
        {
            var sh = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Transparent") ?? Shader.Find("Standard");
            if (_rainParticleMat == null && sh != null)
            {
                var tex = new Texture2D(8, 32, TextureFormat.RGBA32, false) { hideFlags = HideFlags.DontUnloadUnusedAsset };
                var px = new Color[8 * 32];
                for (int y = 0; y < 32; y++)
                {
                    float vy = 1f - Mathf.Abs((y - 15.5f) / 15.5f);
                    for (int x = 0; x < 8; x++)
                    {
                        float vx = 1f - Mathf.Abs((x - 3.5f) / 3.5f);
                        float a = Mathf.Clamp01(vx * vx * vy);
                        px[y * 8 + x] = new Color(1f, 1f, 1f, a);
                    }
                }
                tex.SetPixels(px);
                tex.Apply();
                _rainParticleMat = new Material(sh) { name = "CotR_RedRainMat", mainTexture = tex, hideFlags = HideFlags.DontUnloadUnusedAsset };
            }
            if (_leafParticleMat == null && sh != null)
            {
                var tex = new Texture2D(16, 16, TextureFormat.RGBA32, false) { hideFlags = HideFlags.DontUnloadUnusedAsset };
                var px = new Color[16 * 16];
                for (int y = 0; y < 16; y++)
                {
                    float ny = (y - 7.5f) / 7.5f;
                    for (int x = 0; x < 16; x++)
                    {
                        float nx = (x - 7.5f) / 7.5f;
                        // Pointed botanical leaf silhouette with subtle central midrib shading
                        float width = (1f - nx * nx) * 0.52f * (1f - 0.18f * nx);
                        bool inside = Mathf.Abs(nx) <= 0.90f && Mathf.Abs(ny) <= width;
                        float edge = inside ? Mathf.Clamp01((width - Mathf.Abs(ny)) * 4.5f) : 0f;
                        float shade = (Mathf.Abs(ny) < 0.08f) ? 0.65f : (0.82f + 0.18f * edge);
                        px[y * 16 + x] = new Color(shade, shade, shade, inside ? Mathf.Clamp01(edge + 0.35f) : 0f);
                    }
                }
                tex.SetPixels(px);
                tex.Apply();
                _leafParticleMat = new Material(sh) { name = "CotR_RedLeafMat", mainTexture = tex, hideFlags = HideFlags.DontUnloadUnusedAsset };
            }
            if (_steamParticleMat == null && sh != null)
            {
                var tex = new Texture2D(32, 32, TextureFormat.RGBA32, false) { hideFlags = HideFlags.DontUnloadUnusedAsset };
                var px = new Color[32 * 32];
                for (int y = 0; y < 32; y++)
                {
                    float ny = (y - 15.5f) / 15.5f;
                    for (int x = 0; x < 32; x++)
                    {
                        float nx = (x - 15.5f) / 15.5f;
                        float r2 = nx * nx + ny * ny;
                        float falloff = Mathf.Clamp01(1f - r2);
                        float a = falloff * falloff * falloff;
                        px[y * 32 + x] = new Color(1f, 1f, 1f, a);
                    }
                }
                tex.SetPixels(px);
                tex.Apply();
                _steamParticleMat = new Material(sh) { name = "CotR_RedSteamMat", mainTexture = tex, hideFlags = HideFlags.DontUnloadUnusedAsset };
            }
        }

        private static ParticleSystem.MinMaxCurve CurveConst(ParticleSystem.MinMaxCurve c, float val)
        {
            c.mode = ParticleSystemCurveMode.Constant;
            c.constant = val;
            return c;
        }

        private static ParticleSystem.MinMaxGradient GradConst(ParticleSystem.MinMaxGradient g, Color col)
        {
            g.mode = ParticleSystemGradientMode.Color;
            g.color = col;
            return g;
        }

        private void BuildAmbienceAudio(Transform root, Transform valetRoot)
        {
            if (_ambienceWindyClip == null)
                _ambienceWindyClip = CreateProceduralAmbienceClip("Reddington_WindyWhispers", rainy: false);
            if (_ambienceRainyClip == null)
                _ambienceRainyClip = CreateProceduralAmbienceClip("Reddington_RainyWhispers", rainy: true);

            var audioRoot = new GameObject("Reddington_AudioRig");
            audioRoot.transform.SetParent(root, false);
            var valetAudioRoot = new GameObject("Reddington_ValetAudioRig");
            valetAudioRoot.transform.SetParent(valetRoot, false);

            // 1. Subtle procedural rain/whisper bed routed to Exterior Ambience + indoor occlusion LPF
            var audioGo = new GameObject("Reddington_UnseenTownAudio");
            audioGo.transform.SetParent(audioRoot.transform, false);
            audioGo.transform.localPosition = new Vector3(0f, 2f, 8f);
            _ambienceAudio = audioGo.AddComponent<AudioSource>();
            _ambienceAudio.loop = true;
            _ambienceAudio.spatialBlend = 0f;
            _ambienceAudio.volume = 0.08f;
            _ambienceAudio.playOnAwake = false;
            ExpansionAudioService.BindMixerGroup(_ambienceAudio, MixerBus.ExteriorAmbience);

            // 2. Vanilla exterior bed (Front_Drive_Medium_Wind_Loop dry / Freezer_melt_loop_II rainy)
            var vanGo = new GameObject("CotR_Reddington_ExtBed");
            vanGo.transform.SetParent(audioRoot.transform, false);
            _vanExtBedAudio = vanGo.AddComponent<AudioSource>();
            _vanExtBedAudio.loop = true;
            _vanExtBedAudio.spatialBlend = 0f;
            _vanExtBedAudio.volume = 0.20f;
            _vanExtBedAudio.playOnAwake = false;
            ExpansionAudioService.BindMixerGroup(_vanExtBedAudio, MixerBus.ExteriorAmbience);

            // 3. Hartley's House indoor room tone (blends in with _hartleyInteriorBlend)
            var valetGo = new GameObject("CotR_Reddington_ValetRoomTone");
            valetGo.transform.SetParent(audioRoot.transform, false);
            _valetIndoorAudio = valetGo.AddComponent<AudioSource>();
            _valetIndoorAudio.clip = ExpansionAudioService.GetClip("draftyV");
            _valetIndoorAudio.loop = true;
            _valetIndoorAudio.spatialBlend = 0f;
            _valetIndoorAudio.volume = 0f;
            _valetIndoorAudio.playOnAwake = false;
            ExpansionAudioService.BindMixerGroup(_valetIndoorAudio, MixerBus.RoomAmbience);

            // 4. 3D localized unseen-townsfolk whisper emitters at Market Square stalls (Bakery, Provisioner, Fine Wares)
            Vector3[] stallPositions =
            {
                new Vector3(-5.5f, 1.6f, 5.5f),
                new Vector3( 5.5f, 1.6f, 8.8f),
                new Vector3(-5.2f, 1.6f, 13.5f)
            };
            for (int i = 0; i < stallPositions.Length; i++)
            {
                var stGo = new GameObject($"CotR_Reddington_StallChatter_{i}");
                stGo.transform.SetParent(audioRoot.transform, false);
                stGo.transform.localPosition = stallPositions[i];
                var stSrc = stGo.AddComponent<AudioSource>();
                stSrc.clip = _ambienceWindyClip;
                stSrc.loop = true;
                stSrc.playOnAwake = false;
                stSrc.spatialBlend = 1.0f;
                ExpansionAudioService.ApplyZeroTail3DRolloff(stSrc, 1.8f, 11.0f);
                stSrc.volume = 0.14f;
                stSrc.pitch = 0.94f + i * 0.05f;
                ExpansionAudioService.BindMixerGroup(stSrc, MixerBus.BackgroundFx);
                stSrc.Play();
                if (_ambienceWindyClip != null && _ambienceWindyClip.length > 1f && i > 0)
                    stSrc.time = (i * 5.7f) % _ambienceWindyClip.length;
            }

            // 5. 3D Grandfather Clock & Fireplace Hearth inside Hartley's House (parented under valetAudioRoot!)
            var clkClip = ExpansionAudioService.GetClip("Wall Clock B MONO");
            if (clkClip != null)
            {
                var clkGo = new GameObject("CotR_Reddington_GrandfatherClock");
                clkGo.transform.SetParent(valetAudioRoot.transform, false);
                clkGo.transform.localPosition = new Vector3(-4.66f, 7.20f, 63.95f);
                _valetClockAudio = clkGo.AddComponent<AudioSource>();
                _valetClockAudio.clip = clkClip;
                _valetClockAudio.loop = true;
                _valetClockAudio.playOnAwake = false;
                _valetClockAudio.spatialBlend = 1.0f;
                ExpansionAudioService.ApplyZeroTail3DRolloff(_valetClockAudio, 1.2f, 8.5f);
                _valetClockAudio.volume = 0.18f;
                ExpansionAudioService.BindMixerGroup(_valetClockAudio, MixerBus.BackgroundFx);
                _valetClockAudio.Play();
            }

            var fireClip = ExpansionAudioService.GetClip("Fireplace MONO");
            if (fireClip != null)
            {
                var fireGo = new GameObject("CotR_Reddington_ValetHearth");
                fireGo.transform.SetParent(valetAudioRoot.transform, false);
                fireGo.transform.localPosition = new Vector3(-4.35f, 6.28f, 60.30f);
                _valetHearthAudio = fireGo.AddComponent<AudioSource>();
                _valetHearthAudio.clip = fireClip;
                _valetHearthAudio.loop = true;
                _valetHearthAudio.playOnAwake = false;
                _valetHearthAudio.spatialBlend = 1.0f;
                ExpansionAudioService.ApplyZeroTail3DRolloff(_valetHearthAudio, 1.5f, 9.5f);
                _valetHearthAudio.volume = 0.22f;
                ExpansionAudioService.BindMixerGroup(_valetHearthAudio, MixerBus.BackgroundFx);
                _valetHearthAudio.Play();
            }

            // 6. Spatial AudioReverbZones (Market Square City, Mainway/Upper Alley StoneCorridor, Valet's Estate Room)
            AddReddingtonReverbZone(audioRoot.transform, "CotR_Reverb_MarketSquare", new Vector3(0f, 1.5f, 9.0f), AudioReverbPreset.City, 8f, 24f);
            AddReddingtonReverbZone(audioRoot.transform, "CotR_Reverb_Mainway",      new Vector3(0f, 3.0f, 31.0f), AudioReverbPreset.City, 6f, 18f);
            AddReddingtonReverbZone(audioRoot.transform, "CotR_Reverb_UpperAlley",   new Vector3(-14f, 4.0f, 33.5f), AudioReverbPreset.StoneCorridor, 3f, 12f);
            AddReddingtonReverbZone(valetAudioRoot.transform, "CotR_Reverb_ValetHouse", new Vector3(0f, 7.2f, 60.2f), AudioReverbPreset.Room, 4f, 10f);
        }

        private static void AddReddingtonReverbZone(Transform parent, string name, Vector3 localPos, AudioReverbPreset preset, float minDist, float maxDist)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            var rz = go.AddComponent<AudioReverbZone>();
            rz.reverbPreset = preset;
            rz.minDistance = minDist;
            rz.maxDistance = maxDist;
        }

        private void StartAmbienceAudio()
        {
            MoraJaiColor activeWeather = GetActiveWeatherColor();
            bool isRain = activeWeather == MoraJaiColor.Purple;
            ResolveReddingtonWeatherAudioSpec(
                activeWeather,
                out string vanClipName,
                out float vanVol,
                out float vanPitch,
                out float ambienceVol,
                out bool useRainyWhisper);
            _activeExtBedBaseVol = vanVol;
            _activeExtBedBasePitch = vanPitch;
            _activeAmbienceBaseVol = ambienceVol;

            if (_ambienceAudio != null)
            {
                _ambienceAudio.clip = useRainyWhisper ? _ambienceRainyClip : _ambienceWindyClip;
                if (!_ambienceAudio.isPlaying) _ambienceAudio.Play();
            }

            if (_vanExtBedAudio != null)
            {
                var vanClip = ExpansionAudioService.GetClip(vanClipName);
                if (vanClip != null) _vanExtBedAudio.clip = vanClip;
                if (_vanExtBedAudio.clip != null && !_vanExtBedAudio.isPlaying) _vanExtBedAudio.Play();
            }

            if (_valetIndoorAudio != null && _valetIndoorAudio.clip != null && !_valetIndoorAudio.isPlaying)
                _valetIndoorAudio.Play();

            float now = Time.unscaledTime;
            _nextBellTowerTime = now + UnityEngine.Random.Range(40f, 70f);
            _nextPhantomStepTime = now + UnityEngine.Random.Range(14f, 26f);

            if (!_reddingtonMusicPlayedToday)
            {
                _reddingtonMusicPlayedToday = true;
                if (isRain)
                {
                    if (ExpansionAudioService.PlayVanillaGroup("In Fog We Are Lost", fadeIn: 8.0f, oncePerDay: true))
                    {
                        _activeReddingtonMusicGroup = "In Fog We Are Lost";
                        ExpansionAudioService.StartParallelStem("In Fog We Are Lost", "In Fog We Are Lost C", true);
                    }
                }
                else
                {
                    if (ExpansionAudioService.PlayVanillaGroup("Ovorr Yait", fadeIn: 8.0f, oncePerDay: true))
                        _activeReddingtonMusicGroup = "Ovorr Yait";
                }
            }
        }

        /// <summary>
        /// Synthesizes a subtle 6-second seamless atmospheric audio bed: soft mountain wind (or rain patter)
        /// layered with distant low-passed vocal-formant swells ("unseen townsfolk murmuring nearby").
        /// </summary>
        private static AudioClip CreateProceduralAmbienceClip(string name, bool rainy)
        {
            const int sampleRate = 22050;
            const int seconds = 6;
            int total = sampleRate * seconds;
            var data = new float[total];
            var rng = new System.Random(rainy ? 7741 : 3319);

            float lpWind = 0f;
            float lpWhisper = 0f;
            float lpVoice = 0f;
            float twoPi = (float)(Math.PI * 2.0);

            for (int i = 0; i < total; i++)
            {
                float t = (float)i / sampleRate;
                float white = (float)(rng.NextDouble() * 2.0 - 1.0);

                // Smooth wind or rain texture
                float windAlpha = rainy ? 0.18f : 0.035f;
                lpWind += (white - lpWind) * windAlpha;
                float gust = 0.65f + 0.35f * Mathf.Sin(twoPi * t / seconds);

                // Distant muffled crowd/whisper cadence (gentle speech-rhythm amplitude envelope)
                float cadence =
                    0.5f + 0.25f * Mathf.Sin(twoPi * t * 1.5f) +
                    0.15f * Mathf.Sin(twoPi * t * 3.8f + 1.1f) +
                    0.10f * Mathf.Sin(twoPi * t * 7.2f + 2.3f);
                float formant =
                    Mathf.Sin(twoPi * 240f * t) * 0.45f +
                    Mathf.Sin(twoPi * 520f * t + 0.7f) * 0.30f +
                    Mathf.Sin(twoPi * 1180f * t + 1.4f) * 0.15f;
                lpWhisper += (white * formant - lpWhisper) * 0.08f;
                lpVoice += (lpWhisper * cadence - lpVoice) * 0.15f;

                float sample = lpWind * gust * (rainy ? 0.38f : 0.45f) + lpVoice * 0.55f;

                // Seamless loop crossfade over last 0.15s
                if (i < 1600) sample *= i / 1600f;
                else if (i > total - 1600) sample *= (total - i) / 1600f;

                data[i] = Mathf.Clamp(sample, -0.6f, 0.6f);
            }

            var clip = AudioClip.Create(name, total, 1, sampleRate, false);
            clip.hideFlags = HideFlags.DontUnloadUnusedAsset;
            clip.SetData(data, 0);
            return clip;
        }

    }
}
