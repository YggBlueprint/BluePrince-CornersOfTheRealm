using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace BluePrinceExpansion.World
{
    public sealed partial class ReddingtonZoneController
    {
        // ====================================================================
        // Native sharedassets2 360° Cutout & Parallax Depth Layer (billboardatlas)
        // Reuses Blue Prince's exact FogSprite / FogBillboardCylindrical /
        // Fogless CLOUDS assets across South, North, East, and West vistas:
        //   - Mount Holly Manor cutout (`bilboard house`)
        //   - Multi-row dark-base pine forest strips (`bilboard tree E/E2`, `a1/a2`)
        //   - Hand-inked cylindrical pines (`TREE UI A2/b2/c2/d1`)
        //   - 2-triangle boulder clusters (`bilboard rocks a2..d2`)
        //   - Slow-drifting atmospheric valley mist & sky clouds (`Fogless CLOUDS`)
        // ====================================================================

        private static bool _vanillaSceneryAssetsCached;
        private static readonly Dictionary<string, Mesh> _vanillaSceneryMeshes = new Dictionary<string, Mesh>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Material> _vanillaSceneryMats = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);
        private static Material _reddingtonValleyMistMat;
        private static Material _reddingtonHighCloudMat;

        private Transform _cloudRotatorTf;
        private Transform _valleyMistTf;
        private float _sceneryDriftAngle;

        private static readonly string[] WantedSceneryMeshes =
        {
            "bilboard house",
            "bilboard cyprus",
            "bilboard trees a1",
            "bilboard trees a2",
            "bilboard tree E",
            "bilboard tree E2",
            "TREE UI A2",
            "TREE UI b2",
            "TREE UI c2",
            "TREE UI d1",
            "bilboard rocks a2",
            "bilboard rocks b2",
            "bilboard rocks c1",
            "bilboard rocks d2",
            "bilboard fogcloud",
            "bilboard fogcloud 2",
            "bilboard fogcloud 3"
        };

        private static readonly string[] WantedSceneryMats =
        {
            "FogSprite Opaque",
            "FogSprite",
            "FogBillboardCylindrical",
            "Fogless CLOUDS"
        };

        private static void EnsureVanillaSceneryAssetsCached()
        {
            if (_vanillaSceneryAssetsCached)
            {
                // Verify cached scene-bound Unity meshes/materials survived any Main Menu -> Estate reload.
                bool allLive = _vanillaSceneryMeshes.Count > 0 && _vanillaSceneryMats.Count > 0;
                if (allLive)
                {
                    foreach (var kv in _vanillaSceneryMeshes)
                    {
                        if (kv.Value == null) { allLive = false; break; }
                    }
                }
                if (allLive)
                {
                    foreach (var kv in _vanillaSceneryMats)
                    {
                        if (kv.Value == null) { allLive = false; break; }
                    }
                }
                if (allLive) return;

                _vanillaSceneryMeshes.Clear();
                _vanillaSceneryMats.Clear();
            }
            _vanillaSceneryAssetsCached = true;

            var meshWant = new HashSet<string>(WantedSceneryMeshes, StringComparer.OrdinalIgnoreCase);
            var allMeshes = Resources.FindObjectsOfTypeAll<Mesh>();
            for (int i = 0; i < allMeshes.Length; i++)
            {
                var m = allMeshes[i];
                if (m == null || string.IsNullOrEmpty(m.name)) continue;
                if (!meshWant.Contains(m.name) || _vanillaSceneryMeshes.ContainsKey(m.name)) continue;
                _vanillaSceneryMeshes[m.name] = m;
            }

            var matWant = new HashSet<string>(WantedSceneryMats, StringComparer.OrdinalIgnoreCase);
            var allMats = Resources.FindObjectsOfTypeAll<Material>();
            for (int i = 0; i < allMats.Length; i++)
            {
                var mat = allMats[i];
                if (mat == null || string.IsNullOrEmpty(mat.name)) continue;
                if (!matWant.Contains(mat.name) || _vanillaSceneryMats.ContainsKey(mat.name)) continue;
                _vanillaSceneryMats[mat.name] = mat;
            }

            if (_vanillaSceneryMats.TryGetValue("Fogless CLOUDS", out var baseCloud) && baseCloud != null)
            {
                if (_reddingtonValleyMistMat == null)
                {
                    _reddingtonValleyMistMat = new Material(baseCloud)
                    {
                        name = "CotR_Red_ValleyMist",
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                    if (_reddingtonValleyMistMat.HasProperty("_Color"))
                        _reddingtonValleyMistMat.SetColor("_Color", new Color(0.68f, 0.78f, 0.86f, 0.22f));
                }
                if (_reddingtonHighCloudMat == null)
                {
                    _reddingtonHighCloudMat = new Material(baseCloud)
                    {
                        name = "CotR_Red_HighClouds",
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                    if (_reddingtonHighCloudMat.HasProperty("_Color"))
                        _reddingtonHighCloudMat.SetColor("_Color", new Color(0.84f, 0.90f, 0.94f, 0.36f));
                }
            }

            ExpansionCore.DebugInfo(
                $"[Reddington] Cached {_vanillaSceneryMeshes.Count}/{WantedSceneryMeshes.Length} vanilla billboard meshes & " +
                $"{_vanillaSceneryMats.Count}/{WantedSceneryMats.Length} fog-cutout materials.");
        }

        private void BuildVanillaBackdropCutouts(Transform zoneRoot)
        {
            EnsureVanillaSceneryAssetsCached();

            _vanillaSceneryMats.TryGetValue("FogSprite Opaque", out var matSpriteOpaque);
            _vanillaSceneryMats.TryGetValue("FogSprite", out var matSprite);
            _vanillaSceneryMats.TryGetValue("FogBillboardCylindrical", out var matCyl);
            if (matSpriteOpaque == null && matSprite == null && matCyl == null)
            {
                ExpansionCore.Log.Warning("[Reddington] Vanilla FogSprite/Billboard materials unavailable; skipping cutout layer.");
                return;
            }
            if (matSpriteOpaque == null) matSpriteOpaque = matSprite;
            if (matSprite == null) matSprite = matSpriteOpaque;

            int noLightLayer = LayerMask.NameToLayer("NO LIGHT");
            var sceneryRoot = new GameObject("Reddington_VanillaScenery");
            sceneryRoot.transform.SetParent(zoneRoot, false);

            int placed = 0;

            void SpawnCard(
                Transform parent,
                string name,
                string meshName,
                Material mat,
                Vector3 localPos,
                float yawDeg,
                Vector3 scale,
                float pitchDeg = 0f,
                float rollDeg = 0f)
            {
                if (mat == null || !_vanillaSceneryMeshes.TryGetValue(meshName, out var mesh) || mesh == null)
                    return;
                var go = new GameObject(name);
                if (noLightLayer >= 0) go.layer = noLightLayer;
                go.transform.SetParent(parent, false);
                go.transform.localPosition = localPos;
                go.transform.localRotation = Quaternion.Euler(pitchDeg, yawDeg, rollDeg);
                go.transform.localScale = scale;
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = mat;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;
                placed++;
            }

            static float FacePointYaw(float x, float z, float targetX, float targetZ)
            {
                // Vanilla FogSprite cards have avgN = (0, 0, -1), so local -Z faces viewer at yaw = atan2(-dx, -dz).
                float dx = targetX - x;
                float dz = targetZ - z;
                return Mathf.Atan2(-dx, -dz) * Mathf.Rad2Deg;
            }

            static float SampleStripGroundY(float x, float z, float yawDeg, float halfSpan)
            {
                float rad = yawDeg * Mathf.Deg2Rad;
                float rx = Mathf.Cos(rad) * halfSpan;
                float rz = -Mathf.Sin(rad) * halfSpan;
                float yc = SampleWorldGroundY(x, z);
                float yl = SampleWorldGroundY(x - rx, z - rz);
                float yr = SampleWorldGroundY(x + rx, z + rz);
                return Mathf.Min(yc, Mathf.Min(yl, yr));
            }

            // Strictly dark-base forest strips only (excludes b1/b2/c/d which carry a pale cliff-ledge bar at the bottom!)
            string[] forestStrips = { "bilboard tree E", "bilboard tree E2", "bilboard trees a1", "bilboard trees a2" };

            static bool IsDryFootprint(float x, float z, float pad, float minAboveWater)
            {
                float thr = ValleyWaterY + minAboveWater;
                return SampleWorldGroundY(x, z) >= thr
                    && SampleWorldGroundY(x - pad, z) >= thr
                    && SampleWorldGroundY(x + pad, z) >= thr
                    && SampleWorldGroundY(x, z - pad) >= thr
                    && SampleWorldGroundY(x, z + pad) >= thr;
            }

            static bool IsInsideVillageOrRoadExclusion(float x, float z)
            {
                // Core Market Square, Mainway Thoroughfare, Crossroads & immediate skirt cottages
                if (x >= -26f && x <= +26f && z >= -14f && z <= +72f) return true;
                // Relocated Valet Estate (X=-24) & Upper Alley West Offshoot
                if (x >= -44f && x <= -10f && z >= +26f && z <= +78f) return true;
                // West High Road + West cottages + West Wynd
                if (x >= -40f && x <= -12f && z >= -18f && z <= +20f) return true;
                // Press Lane + Ruffington Press loading court & hall
                if (x >= +6f && x <= +43f && z >= -14f && z <= +6f) return true;
                // East High Street + Synka Co. Works + Boardwalk approach
                if (x >= +6f && x <= +56f && z >= +2f && z <= +46f) return true;
                // North High Road & northern valley road corridor up to 3D Featherfall Keep bridge (-23.5, +276)
                if (z >= +50f && z <= +282f && Mathf.Abs(x - SampleNorthRoadCenterX(z)) < 11.5f) return true;
                // Keep direct sightline clearing right in front of 3D Featherfall Keep spur (-28, +292)
                if (x >= -56f && x <= +4f && z >= +264f && z <= +304f) return true;
                // Trinsdale Lake NE road fork
                if (x >= -4f && x <= +34f && z >= +64f && z <= +96f) return true;
                // ESE Botanical Gardens road corridor (+28, -8 -> +216, -73)
                if (z <= -8f && z >= -104f && x >= +16f && x <= +230f)
                {
                    if (DistanceToSeRoad(x, z) < 11.0f) return true;
                }
                // Keep direct footprint & front approach clear around 3D Botanical Gardens (+232, -76)
                if (x >= +202f && x <= +258f && z >= -102f && z <= -52f) return true;
                // Keep Boardwalk (+14, +45) -> Botanical Gardens (+232, -76) & Glider Terrace (+4, -7) -> Botanical Gardens sightline slots open!
                if (x >= +20f && x <= +220f && DistanceToSegment(x, z, +14f, +45f, +232f, -76f) < 15.5f) return true;
                if (x >= +14f && x <= +220f && DistanceToSegment(x, z, +4f, -7f, +232f, -76f) < 14.0f) return true;
                return false;
            }

            // =================================================================
            // 1. HERO DISTANT LANDMARKS ARE NOW TRUE 3D BEQUEST DIORAMAS
            //    (`reddington_landmarks.obj` on Layer 11 Light Layer 1 with
            //     dedicated layer-masked Point Lights — exact Belvedere parity!):
            //      1a. Mount Holly Manor   (+8, -221) — South cliff plateau crown
            //      1b. Botanical Gardens (+232,  -76) — ESE wooded knoll
            //      1c. Featherfall Keep   (-28, +292) — North Mt. Porma craggy spur
            // =================================================================

            // =================================================================
            // 2. 360° MULTI-ROW PARALLAX FOREST STRIPS (`tree E/E2`, `trees a1/a2`)
            //    Covers South plateau, Far East shore, NE Synka hillside,
            //    West midground & Far West ridge, and North alpine treeline!
            // =================================================================

            // 2a. South Mount Holly Plateau Treelines (organic height/Z variation breaking up the old picket-fence comb,
            //     framing BOTH flanks of 3D Mount Holly Manor (+8, -221) while leaving its terraced cliff crown proud!)
            var southPlateauFront = new (float x, float z, float sx, float sy, string m)[]
            {
                (-124f, -228f,  1.65f, 1.85f, "bilboard tree E"),
                (-100f, -236f, -2.05f, 1.50f, "bilboard trees a1"),
                ( -76f, -225f,  1.45f, 2.05f, "bilboard tree E2"),
                ( -52f, -238f, -2.25f, 1.60f, "bilboard trees a2"),
                ( -32f, -228f,  1.50f, 1.90f, "bilboard tree E"),
                ( -19f, -236f, -1.85f, 1.38f, "bilboard trees a1"),
                ( +34f, -234f,  1.90f, 1.45f, "bilboard trees a2"),
                ( +52f, -226f, -1.60f, 1.95f, "bilboard tree E2"),
                ( +74f, -239f,  2.15f, 1.55f, "bilboard trees a1"),
                ( +96f, -227f, -1.55f, 2.10f, "bilboard tree E"),
                (+118f, -236f,  2.20f, 1.65f, "bilboard trees a2"),
                (+138f, -229f, -1.70f, 1.80f, "bilboard tree E2"),
            };
            for (int i = 0; i < southPlateauFront.Length; i++)
            {
                var sp = southPlateauFront[i];
                if (Mathf.Abs(sp.x - SampleRoadCenterX(sp.z)) < 11.0f) continue;
                float y = SampleWorldGroundY(sp.x, sp.z) - 1.15f;
                SpawnCard(sceneryRoot.transform, $"SouthPlateauFront_{i}", sp.m, matSpriteOpaque,
                    new Vector3(sp.x, y, sp.z), FacePointYaw(sp.x, sp.z, 0f, -8f), new Vector3(sp.sx, sp.sy, 1f));
            }

            float[] plateauBackXs = { -138f, -106f, -74f, -44f, -18f, +8f, +36f, +68f, +102f, +136f };
            for (int i = 0; i < plateauBackXs.Length; i++)
            {
                float x = plateauBackXs[i];
                float z = -254f - (i % 3) * 7.5f;
                float y = SampleWorldGroundY(x, z) - 1.4f;
                string m = forestStrips[(i + 2) % forestStrips.Length];
                float sx = (m.IndexOf("tree E", StringComparison.OrdinalIgnoreCase) >= 0) ? 1.95f : 2.65f;
                float sy = 1.90f + (i % 3) * 0.28f;
                if ((i & 1) == 0) sx = -sx;
                SpawnCard(sceneryRoot.transform, $"SouthPlateauBack_{i}", m, matSpriteOpaque,
                    new Vector3(x, y, z), FacePointYaw(x, z, 0f, -8f), new Vector3(sx, sy, 1f));
            }

            // Close-in flanking pines hugging 3D Mount Holly Manor's left (East) & right (West) plateau wings (+8, -215.5),
            // scaled to the compact 50% manor silhouette and keeping the West estate road pass (~X=-18..-19) 100% open!
            if (matCyl != null)
            {
                var mhFlankPines = new (float x, float z, float sx, float sy, string mesh)[]
                {
                    ( -7.5f, -215f,  1.12f, 1.18f, "TREE UI A2"),
                    ( -9.5f, -224f, -1.24f, 1.30f, "TREE UI b2"),
                    (-29.5f, -214f,  1.28f, 1.36f, "TREE UI c2"),
                    (-33.5f, -223f, -1.35f, 1.42f, "TREE UI d1"),
                    (+22.5f, -213f, -1.16f, 1.22f, "TREE UI d1"),
                    (+27.5f, -219f,  1.28f, 1.36f, "TREE UI A2"),
                    (+23.0f, -227f, -1.24f, 1.30f, "TREE UI b2"),
                };
                for (int i = 0; i < mhFlankPines.Length; i++)
                {
                    var fp = mhFlankPines[i];
                    float py = SampleWorldGroundY(fp.x, fp.z) - 0.8f;
                    SpawnCard(sceneryRoot.transform, $"ManorFlankPine_{i}", fp.mesh, matCyl,
                        new Vector3(fp.x, py, fp.z), 0f, new Vector3(fp.sx, fp.sy, 1f));
                }
            }

            // 2b. EAST & SOUTH-EAST VISTA — Far Eastern Forest Horizon & 3D Botanical Gardens Woodland Frame (+232, -76)
            Vector3[] eastFarShoreStrips =
            {
                new Vector3(+132f, 0f, -216f),
                new Vector3(+174f, 0f, -210f),
                new Vector3(+216f, 0f, -192f),
                new Vector3(+246f, 0f, -158f),
                new Vector3(+262f, 0f, -118f),
                new Vector3(+258f, 0f,  +10f),
                new Vector3(+262f, 0f,  +72f),
                new Vector3(+262f, 0f, +138f),
                new Vector3(+256f, 0f, +200f),
            };
            for (int i = 0; i < eastFarShoreStrips.Length; i++)
            {
                float x = eastFarShoreStrips[i].x;
                float z = eastFarShoreStrips[i].z;
                if (!IsDryFootprint(x, z, 8f, 0.9f)) continue;
                float y = SampleWorldGroundY(x, z) - 2.4f;
                string m = forestStrips[i % forestStrips.Length];
                float sx = (m.IndexOf("tree E", StringComparison.OrdinalIgnoreCase) >= 0) ? 2.15f : 2.85f;
                float sy = 2.15f + (i % 3) * 0.25f;
                if ((i & 1) == 1) sx = -sx;
                SpawnCard(sceneryRoot.transform, $"EastFarForest_{i}", m, matSpriteOpaque,
                    new Vector3(x, y, z), FacePointYaw(x, z, 0f, +6f), new Vector3(sx, sy, 1f));
            }

            // 2b-2. 3D BOTANICAL GARDENS WOODLAND ENCLAVE (+232, -76): Lush multi-row pine & cypress grove
            //       framing BEHIND the conservatory, wrapping densely down the NW riverbank shoulder (left of mausoleum),
            //       and softly framing the arriving ESE road gate piers!
            Vector3[] bgForestStrips =
            {
                // Directly behind the 3D conservatory & south-east hillside backdrop (solid strip skirts buried cleanly behind the knoll!)
                new Vector3(+266f, 0f,  -78f),
                new Vector3(+260f, 0f, -100f),
                new Vector3(+242f, 0f, -116f),
                // South & South-West woodland wings opening cleanly toward BOTH Boardwalk & Glider Terrace!
                new Vector3(+218f, 0f, -112f),
                new Vector3(+192f, 0f, -108f),
                new Vector3(+168f, 0f, -120f),
            };
            for (int i = 0; i < bgForestStrips.Length; i++)
            {
                float x = bgForestStrips[i].x;
                float z = bgForestStrips[i].z;
                if (!IsDryFootprint(x, z, 5f, 0.5f)) continue;
                string m = forestStrips[(i + 1) % forestStrips.Length];
                bool isTreeE = m.IndexOf("tree E", StringComparison.OrdinalIgnoreCase) >= 0;
                float sx = isTreeE ? 1.55f : 2.15f;
                float sy = 1.65f + (i % 3) * 0.22f;
                float yaw = FacePointYaw(x, z, +8f, +14f);
                float halfSpan = Mathf.Abs(sx) * (isTreeE ? 9.4f : 6.0f);
                float y = SampleStripGroundY(x, z, yaw, halfSpan) - 2.45f;
                if ((i & 1) == 0) sx = -sx;
                SpawnCard(sceneryRoot.transform, $"BotanicalForest_{i}", m, matSpriteOpaque,
                    new Vector3(x, y, z), yaw, new Vector3(sx, sy, 1f));
            }

            // Dense flanking cypresses & pines wrapping BOTH sides of 3D Botanical Gardens (+232, -76),
            // specifically clothing the bare NW knoll shoulder & framing the arriving ESE road bend!
            var bgFlankTrees = new (float x, float z, float sx, float sy, string mesh, bool useCyl)[]
            {
                // North-West riverbank shoulder (left of domed mausoleum — individual trunks only, ZERO solid-base forest strips!)
                (+260f, -54f,  2.10f, 2.15f, "TREE UI A2",        true),
                (+256f, -45f, -1.95f, 2.05f, "TREE UI b2",        true),
                (+248f, -44f,  2.05f, 2.10f, "TREE UI c2",        true),
                (+242f, -49f, -1.85f, 1.90f, "TREE UI d1",        true),
                (+236f, -46f,  1.95f, 2.00f, "TREE UI A2",        true),
                (+231f, -52f, -1.75f, 1.80f, "TREE UI b2",        true),
                (+226f, -45f,  1.85f, 1.90f, "TREE UI c2",        true),
                (+226f, -51f,  1.55f, 1.50f, "bilboard cyprus",   false),
                (+221f, -55f, -1.40f, 1.35f, "bilboard cyprus",   false),
                (+214f, -48f,  1.75f, 1.70f, "TREE UI A2",        true),
                (+206f, -52f, -1.65f, 1.60f, "TREE UI b2",        true),
                (+198f, -55f,  1.60f, 1.55f, "TREE UI c2",        true),
                (+192f, -49f, -1.55f, 1.50f, "TREE UI d1",        true),
                (+202f, -45f,  1.50f, 1.45f, "TREE UI A2",        true),
                (+212f, -57f, -1.35f, 1.30f, "bilboard cyprus",   false),
                // South-East shoulder (right of conservatory — frames right wing seamlessly!)
                (+224f, -103f, -1.70f, 1.65f, "bilboard trees a2", false),
                (+222f,  -97f,  1.55f, 1.50f, "bilboard cyprus",   false),
                (+219f,  -93f, -1.40f, 1.35f, "bilboard cyprus",   false),
                (+213f,  -96f,  1.65f, 1.60f, "TREE UI c2",        true),
                (+206f, -101f, -1.60f, 1.55f, "TREE UI d1",        true),
                // Foreground roadside bend grove tucking the ESE road approach cleanly into the stone gate piers!
                (+202f,  -84f,  1.45f, 1.40f, "TREE UI b2",        true),
                (+196f,  -88f, -1.55f, 1.50f, "TREE UI A2",        true),
            };
            for (int i = 0; i < bgFlankTrees.Length; i++)
            {
                var tr = bgFlankTrees[i];
                float gy = SampleWorldGroundY(tr.x, tr.z);
                if (gy < ValleyWaterY + 0.30f) continue;
                Material mUse = tr.useCyl ? (matCyl ?? matSprite) : matSpriteOpaque;
                if (tr.mesh.IndexOf("cyprus", StringComparison.OrdinalIgnoreCase) >= 0) mUse = matSprite;
                float yaw = tr.useCyl ? 0f : FacePointYaw(tr.x, tr.z, +8f, +14f);
                bool isStrip = tr.mesh.IndexOf("trees", StringComparison.OrdinalIgnoreCase) >= 0;
                float yPlaced = isStrip
                    ? SampleStripGroundY(tr.x, tr.z, yaw, Mathf.Abs(tr.sx) * 6.0f) - 1.65f
                    : gy - 1.45f;
                SpawnCard(
                    sceneryRoot.transform,
                    $"BotanicalFlankTree_{i}",
                    tr.mesh,
                    mUse,
                    new Vector3(tr.x, yPlaced, tr.z),
                    yaw,
                    new Vector3(tr.sx, tr.sy, 1f));
            }

            // Low foreground talus boulders grounding the NW knoll slope & flanking the Botanical Gardens entrance
            var bgRocks = new (float x, float z, float sx, float sy, string mesh)[]
            {
                (+220.0f, -55.0f,  1.85f, 1.45f, "bilboard rocks a2"),
                (+208.0f, -54.0f, -1.65f, 1.25f, "bilboard rocks c1"),
                (+198.0f, -58.0f,  1.75f, 1.30f, "bilboard rocks b2"),
                (+218.0f, -92.0f,  1.85f, 1.40f, "bilboard rocks b2"),
                (+210.0f, -96.0f, -1.65f, 1.25f, "bilboard rocks d2"),
                (+204.0f, -82.0f,  1.50f, 1.15f, "bilboard rocks a2"),
            };
            for (int i = 0; i < bgRocks.Length; i++)
            {
                var rk = bgRocks[i];
                float ry = SampleWorldGroundY(rk.x, rk.z);
                if (ry < ValleyWaterY + 0.30f) continue;
                SpawnCard(
                    sceneryRoot.transform,
                    $"BotanicalRock_{i}",
                    rk.mesh,
                    matSprite,
                    new Vector3(rk.x, ry - 0.65f, rk.z),
                    FacePointYaw(rk.x, rk.z, +8f, +14f),
                    new Vector3(rk.sx, rk.sy, 1f));
            }

            // 2c. EAST VISTA — Midground Wooded Hills East of Boardwalk & West Shore of Aries River / Trinsdale Lake
            Vector3[] eastMidStrips =
            {
                new Vector3(+56f,  0f, +46f),
                new Vector3(+80f,  0f, +42f),
                new Vector3(+96f,  0f, +66f),
                new Vector3(+92f,  0f, +104f),
                new Vector3(+90f,  0f, +148f),
                new Vector3(+86f,  0f, +194f),
                new Vector3(+62f,  0f, +72f),
                new Vector3(+82f,  0f, -54f),
            };
            for (int i = 0; i < eastMidStrips.Length; i++)
            {
                float x = eastMidStrips[i].x;
                float z = eastMidStrips[i].z;
                if (!IsDryFootprint(x, z, 7f, 1.2f)) continue;
                string m = forestStrips[(i + 1) % forestStrips.Length];
                bool isTreeE = m.IndexOf("tree E", StringComparison.OrdinalIgnoreCase) >= 0;
                float sx = isTreeE ? 1.65f : 2.25f;
                float sy = 1.75f + (i % 2) * 0.28f;
                float yaw = FacePointYaw(x, z, +10f, +12f);
                float halfSpan = Mathf.Abs(sx) * (isTreeE ? 9.4f : 6.0f);
                float y = SampleStripGroundY(x, z, yaw, halfSpan) - 1.85f;
                if ((i & 1) == 0) sx = -sx;
                SpawnCard(sceneryRoot.transform, $"EastMidForest_{i}", m, matSpriteOpaque,
                    new Vector3(x, y, z), yaw, new Vector3(sx, sy, 1f));
            }

            // 2d. WEST VISTA — Distant Wooded Hillside Arc (pushed back to X <= -124m so 2D strips read as fog-softened distant ridge, never close cutouts!)
            Vector3[] westMidStrips =
            {
                new Vector3(-118f, 0f, -152f),
                new Vector3(-126f, 0f, -116f),
                new Vector3(-128f, 0f,  -82f),
                new Vector3(-128f, 0f,  -46f),
                new Vector3(-126f, 0f,  -12f),
                new Vector3(-128f, 0f,  +20f),
                new Vector3(-130f, 0f,  +52f),
                new Vector3(-132f, 0f,  +82f),
                new Vector3(-148f, 0f,  -66f),
                new Vector3(-146f, 0f,  -28f),
                new Vector3(-146f, 0f,  +10f),
                new Vector3(-148f, 0f,  +48f),
                new Vector3(-152f, 0f,  +82f),
            };
            for (int i = 0; i < westMidStrips.Length; i++)
            {
                float x = westMidStrips[i].x;
                float z = westMidStrips[i].z;
                string m = forestStrips[i % forestStrips.Length];
                bool isTreeE = m.IndexOf("tree E", StringComparison.OrdinalIgnoreCase) >= 0;
                float sx = isTreeE ? 1.60f : 2.20f;
                float sy = 1.70f + (i % 3) * 0.22f;
                float yaw = FacePointYaw(x, z, -10f, +4f);
                float halfSpan = Mathf.Abs(sx) * (isTreeE ? 9.4f : 6.0f);
                float y = SampleStripGroundY(x, z, yaw, halfSpan) - 1.85f;
                if ((i & 1) == 1) sx = -sx;
                SpawnCard(sceneryRoot.transform, $"WestMidForest_{i}", m, matSpriteOpaque,
                    new Vector3(x, y, z), yaw, new Vector3(sx, sy, 1f));
            }

            // 2e. WEST VISTA — Deep Far-West Parallax Ridge Horizon (2nd fog-faded treeline melting into West skybox peaks!)
            Vector3[] westFarStrips =
            {
                new Vector3(-148f, 0f, -162f),
                new Vector3(-164f, 0f, -122f),
                new Vector3(-174f, 0f,  -82f),
                new Vector3(-178f, 0f,  -40f),
                new Vector3(-176f, 0f,   +2f),
                new Vector3(-174f, 0f,  +42f),
                new Vector3(-168f, 0f,  +80f),
                new Vector3(-148f, 0f, +108f),
                new Vector3(-214f, 0f,  -55f),
                new Vector3(-214f, 0f,   +8f),
                new Vector3(-208f, 0f,  +66f),
            };
            for (int i = 0; i < westFarStrips.Length; i++)
            {
                float x = westFarStrips[i].x;
                float z = westFarStrips[i].z;
                string m = forestStrips[(i + 2) % forestStrips.Length];
                bool isTreeE = m.IndexOf("tree E", StringComparison.OrdinalIgnoreCase) >= 0;
                float sx = isTreeE ? 2.10f : 2.80f;
                float sy = 2.15f + (i % 2) * 0.30f;
                float yaw = FacePointYaw(x, z, -10f, +4f);
                float halfSpan = Mathf.Abs(sx) * (isTreeE ? 9.4f : 6.0f);
                float y = SampleStripGroundY(x, z, yaw, halfSpan) - 2.00f;
                if ((i & 1) == 0) sx = -sx;
                SpawnCard(sceneryRoot.transform, $"WestFarForest_{i}", m, matSpriteOpaque,
                    new Vector3(x, y, z), yaw, new Vector3(sx, sy, 1f));
            }

            // 2f. NORTH VISTA — Open Northern Valley Flank Treelines & Distant Mt. Porma Ridge Framing 3D Featherfall Keep (-28, +292)!
            //     Parts cleanly across the central valley (keeping North High Road & Featherfall Keep 100% unobstructed from North Town Gate!)
            Vector3[] northFlankStrips =
            {
                // Mid-valley West & East flanking woods (breaks up the bare green North lawn on both flanks!)
                new Vector3(-114f, 0f, +112f),
                new Vector3(-84f,  0f, +124f),
                new Vector3(-62f,  0f, +158f),
                new Vector3(-78f,  0f, +206f),
                new Vector3(-68f,  0f, +246f),
                new Vector3(+52f,  0f, +116f),
                new Vector3(+56f,  0f, +162f),
                new Vector3(+48f,  0f, +210f),
                new Vector3(+34f,  0f, +252f),
                // Far North Mt. Porma ridge front row hugging 3D Featherfall Keep left & right shoulders (Z ~ 282..298)
                new Vector3(-126f, 0f, +278f),
                new Vector3(-92f,  0f, +284f),
                new Vector3(-62f,  0f, +288f),
                new Vector3( +6f,  0f, +288f),
                new Vector3(+44f,  0f, +284f),
                new Vector3(+78f,  0f, +278f),
                // Far North back parallax ridge behind 3D Featherfall Keep (Z ~ 312..324)
                new Vector3(-108f, 0f, +314f),
                new Vector3(-68f,  0f, +318f),
                new Vector3(-28f,  0f, +320f),
                new Vector3(+16f,  0f, +318f),
                new Vector3(+60f,  0f, +312f),
            };
            for (int i = 0; i < northFlankStrips.Length; i++)
            {
                float x = northFlankStrips[i].x;
                float z = northFlankStrips[i].z;
                if (!IsDryFootprint(x, z, 7f, 1.0f)) continue;
                string m = forestStrips[i % forestStrips.Length];
                bool isFar = z >= 260f;
                bool isTreeE = m.IndexOf("tree E", StringComparison.OrdinalIgnoreCase) >= 0;
                float sx = isTreeE ? (isFar ? 1.85f : 1.60f) : (isFar ? 2.45f : 2.15f);
                float sy = (isFar ? 1.95f : 1.65f) + (i % 3) * 0.22f;
                float yaw = FacePointYaw(x, z, 0f, +50f);
                float halfSpan = Mathf.Abs(sx) * (isTreeE ? 9.4f : 6.0f);
                float y = SampleStripGroundY(x, z, yaw, halfSpan) - 1.85f;
                if ((i & 1) == 1) sx = -sx;
                SpawnCard(sceneryRoot.transform, $"NorthRidgeForest_{i}", m, matSpriteOpaque,
                    new Vector3(x, y, z), yaw, new Vector3(sx, sy, 1f));
            }

            // 2g. DISTANT 3D FEATHERFALL KEEP ROCKY SPUR & FOREGROUND WOODLAND SKIRT (-28, +292)
            var fkRocks = new (float x, float z, float yOff, float sx, float sy, string mesh)[]
            {
                (-52.0f, +280.0f, -0.7f,  2.4f, 1.9f, "bilboard rocks a2"),
                (-42.0f, +278.0f, -0.8f, -2.0f, 1.5f, "bilboard rocks b2"),
                (-10.0f, +279.0f, -0.8f,  2.0f, 1.5f, "bilboard rocks c1"),
                ( -2.0f, +282.0f, -0.7f, -2.3f, 1.8f, "bilboard rocks d2"),
                // Midground North valley roadside boulders (breaks up bare green North meadow!)
                (-22.0f, +126.0f, -0.5f,  1.5f, 1.1f, "bilboard rocks a2"),
                ( +8.0f, +148.0f, -0.5f, -1.6f, 1.2f, "bilboard rocks c1"),
                (-30.0f, +188.0f, -0.5f,  1.7f, 1.3f, "bilboard rocks b2"),
                ( -4.0f, +218.0f, -0.5f, -1.8f, 1.3f, "bilboard rocks d2"),
            };
            for (int i = 0; i < fkRocks.Length; i++)
            {
                var rk = fkRocks[i];
                float ry = SampleWorldGroundY(rk.x, rk.z) + rk.yOff;
                SpawnCard(
                    sceneryRoot.transform,
                    $"FeatherfallRock_{i}",
                    rk.mesh,
                    matSprite,
                    new Vector3(rk.x, ry, rk.z),
                    FacePointYaw(rk.x, rk.z, 0f, +50f),
                    new Vector3(rk.sx, rk.sy, 1f));
            }

            // Close-in foreground pines tucking 3D Featherfall Keep's craggy spur shoulders into Mt. Porma's forest
            if (matCyl != null)
            {
                var fkFlankPines = new (float x, float z, float sx, float sy, string mesh)[]
                {
                    (-54.0f, +284.0f,  1.95f, 1.95f, "TREE UI A2"),
                    (-48.0f, +279.0f, -1.65f, 1.60f, "TREE UI b2"),
                    (-41.0f, +275.0f,  1.45f, 1.40f, "TREE UI c2"),
                    ( -8.0f, +277.0f,  1.50f, 1.45f, "TREE UI c2"),
                    ( -1.0f, +283.0f, -1.85f, 1.85f, "TREE UI d1"),
                    ( +5.0f, +287.0f,  1.75f, 1.75f, "TREE UI A2"),
                };
                for (int i = 0; i < fkFlankPines.Length; i++)
                {
                    var fp = fkFlankPines[i];
                    float py = SampleWorldGroundY(fp.x, fp.z) - 0.65f;
                    SpawnCard(
                        sceneryRoot.transform,
                        $"FeatherfallFlankPine_{i}",
                        fp.mesh,
                        matCyl,
                        new Vector3(fp.x, py, fp.z),
                        yawDeg: 0f,
                        scale: new Vector3(fp.sx, fp.sy, 1f));
                }
            }

            // =================================================================
            // 3. 360° HAND-INKED CYLINDRICAL PINE BILLBOARDS (`TREE UI A2..d1`)
            //    South valley, West hillsides/road flanks, East hills & North!
            // =================================================================
            string[] pineVariants = { "TREE UI A2", "TREE UI b2", "TREE UI c2", "TREE UI d1" };
            if (matCyl != null)
            {
                Vector4[] pineClusters =
                {
                    // South valley midground groves (depth stepping toward Mt. Holly Manor, road pass clear!)
                    new Vector4( -8f,  -62f, 4, 11f),
                    new Vector4(+16f,  -92f, 4, 12f),
                    new Vector4(-18f, -124f, 4, 12f),
                    new Vector4(+26f,  -56f, 4, 10f),
                    new Vector4(+54f,  -96f, 5, 12f),
                    new Vector4(+88f, -126f, 5, 13f),
                    new Vector4(+126f, -92f, 5, 14f),
                    new Vector4(+152f, -110f, 5, 12f),
                    new Vector4(+118f, -162f, 6, 13f),
                    new Vector4(+192f, -158f, 6, 14f),
                    new Vector4(+34f, -126f, 5, 12f),
                    new Vector4(+24f, -164f, 4, 10f),
                    new Vector4(-44f,  -38f, 6, 13f),
                    new Vector4(-64f,  -74f, 6, 16f),
                    new Vector4(-46f, -118f, 5, 15f),
                    new Vector4(-26f, -156f, 4, 11f),
                    new Vector4(-58f, -166f, 5, 15f),
                    new Vector4(-10f, -228f, 3,  6f),
                    new Vector4(+26f, -228f, 4,  8f),
                    // WEST hillside distant groves (kept >= 105m West of West High Road so close meadow uses real 3D vanilla pines!)
                    new Vector4(-122f, -24f, 6, 15f),
                    new Vector4(-124f, +14f, 6, 15f),
                    new Vector4(-126f, +50f, 6, 15f),
                    new Vector4(-122f, +82f, 5, 14f),
                    new Vector4(-152f, -18f, 6, 16f),
                    new Vector4(-154f, +26f, 6, 16f),
                    // EAST wooded hills (kept >= 65m East of Boardwalk; closer slope uses real 3D vanilla pines!)
                    new Vector4(+72f,  +50f, 6, 13f),
                    new Vector4(+88f,  +46f, 6, 15f),
                    new Vector4(+70f,  +78f, 5, 14f),
                    new Vector4(+88f,  +96f, 5, 15f),
                    new Vector4(+66f,  -46f, 4,  9f),
                    new Vector4(+74f,  +24f, 5, 12f),
                    new Vector4(+72f,  -24f, 5, 11f),
                    new Vector4(+104f, -38f, 5, 12f),
                    // North valley flanks & closer midground copses (breaks up the bare green North lawn while keeping Featherfall sightline clear!)
                    new Vector4(-32f, +118f, 5, 12f),
                    new Vector4(+22f, +124f, 5, 12f),
                    new Vector4(-40f, +166f, 5, 13f),
                    new Vector4(+18f, +174f, 5, 13f),
                    new Vector4(-48f, +105f, 5, 13f),
                    new Vector4(-56f, +155f, 5, 15f),
                    new Vector4(-68f, +210f, 5, 16f),
                    new Vector4(+38f, +108f, 5, 13f),
                    new Vector4(+44f, +158f, 5, 15f),
                    new Vector4(+32f, +215f, 5, 15f),
                    new Vector4(-58f, +264f, 5, 11f),
                    new Vector4(+10f, +264f, 5, 11f),
                };

                var rng = new System.Random(2046);
                int pineIdx = 0;
                for (int c = 0; c < pineClusters.Length; c++)
                {
                    var cl = pineClusters[c];
                    int cnt = (int)cl.z;
                    for (int k = 0; k < cnt; k++)
                    {
                        float px = cl.x + (float)(rng.NextDouble() * 2.0 - 1.0) * cl.w;
                        float pz = cl.y + (float)(rng.NextDouble() * 2.0 - 1.0) * (cl.w * 0.72f);

                        if (IsInsideVillageOrRoadExclusion(px, pz)) continue;
                        if (pz < -10f)
                        {
                            if (Mathf.Abs(px - SampleRoadCenterX(pz)) < 8.8f) continue;
                            float cy = SampleCliffFrontY(px);
                            if (pz >= cy - 11f && pz <= cy + 14f) continue;
                        }
                        if (!IsDryFootprint(px, pz, 5.0f, 1.55f)) continue;

                        float py = SampleWorldGroundY(px, pz) - 0.55f;
                        float hScale = (pz < -175f || Mathf.Abs(px) > 85f)
                            ? (1.85f + (float)rng.NextDouble() * 0.65f)
                            : (1.55f + (float)rng.NextDouble() * 0.65f);
                        float wScale = hScale * (0.95f + (float)rng.NextDouble() * 0.28f);
                        if ((pineIdx & 1) == 1) wScale = -wScale;

                        SpawnCard(
                            sceneryRoot.transform,
                            $"VanillaPine_{pineIdx}",
                            pineVariants[pineIdx % pineVariants.Length],
                            matCyl,
                            new Vector3(px, py, pz),
                            yawDeg: 0f,
                            scale: new Vector3(wScale, hScale, 1f));
                        pineIdx++;
                    }
                }
            }

            // =================================================================
            // 4. 2-TRIANGLE HAND-INKED BOULDER CUTOUTS (`bilboard rocks a2..d2`)
            //    South cliff foot, road pass, dry lakeshore, West & East banks!
            // =================================================================
            string[] rockVariants = { "bilboard rocks a2", "bilboard rocks b2", "bilboard rocks c1", "bilboard rocks d2" };
            var rockRng = new System.Random(7719);
            int rockIdx = 0;

            // 4a. South Cliff-foot talus boulders
            for (float rx = -108f; rx <= +96f; rx += 11.5f)
            {
                float rz = SampleCliffFrontY(rx) + 12.5f + (float)(rockRng.NextDouble() * 6.0 - 2.0);
                if (Mathf.Abs(rx - SampleRoadCenterX(rz)) < 7.5f) continue;
                float sc = 1.45f + (float)rockRng.NextDouble() * 0.95f;
                if (!IsDryFootprint(rx, rz, 4.5f * sc, 1.35f)) continue;
                float ry = SampleWorldGroundY(rx, rz);
                SpawnCard(
                    sceneryRoot.transform,
                    $"CliffFootRock_{rockIdx}",
                    rockVariants[rockIdx % rockVariants.Length],
                    matSprite,
                    new Vector3(rx, ry - 0.55f, rz),
                    FacePointYaw(rx, rz, 0f, -8f),
                    new Vector3(((rockIdx & 1) == 0 ? sc : -sc), sc * 1.05f, 1f));
                rockIdx++;
            }

            // 4b. Dry East bank & Aries River west-shore boulder clusters (clear of SE Botanical Gardens road!)
            for (float lz = -46f; lz >= -172f; lz -= 16.5f)
            {
                float shoreX = SampleLakeShoreX(lz) - 13.0f + (float)(rockRng.NextDouble() * 3.0 - 1.5);
                if (Mathf.Abs(shoreX - SampleRoadCenterX(lz)) < 9.5f) continue;
                if (DistanceToSeRoad(shoreX, lz) < 13.5f) continue;
                if (IsInsideVillageOrRoadExclusion(shoreX, lz)) continue;
                float sc = 0.78f + (float)rockRng.NextDouble() * 0.50f;
                if (!IsDryFootprint(shoreX, lz, 5.0f * sc, 1.65f)) continue;
                float ly = SampleWorldGroundY(shoreX, lz);
                SpawnCard(
                    sceneryRoot.transform,
                    $"LakeShoreRock_{rockIdx}",
                    rockVariants[rockIdx % rockVariants.Length],
                    matSprite,
                    new Vector3(shoreX, ly - 0.42f, lz),
                    FacePointYaw(shoreX, lz, 0f, -8f),
                    new Vector3(((rockIdx & 1) == 0 ? sc : -sc), sc * 0.90f, 1f));
                rockIdx++;
            }

            // 4c. Road-pass rocky flanking outcrops
            for (int i = 0; i < 6; i++)
            {
                float rz = -164f - i * 10.5f;
                float side = (i % 2 == 0) ? -1f : +1f;
                float rx = SampleRoadCenterX(rz) + side * (6.2f + (i % 3) * 0.8f);
                float ry = SampleWorldGroundY(rx, rz);
                float sc = 1.15f + (i % 2) * 0.45f;
                SpawnCard(
                    sceneryRoot.transform,
                    $"RoadPassRock_{rockIdx}",
                    rockVariants[rockIdx % rockVariants.Length],
                    matSprite,
                    new Vector3(rx, ry - 0.45f, rz),
                    FacePointYaw(rx, rz, 0f, -8f),
                    new Vector3(side * sc, sc, 1f));
                rockIdx++;
            }

            // 4d. WEST & EAST distant hillside boulder clusters (kept out of close foreground so 2-tri rock cards read naturally!)
            Vector3[] sideRocks =
            {
                // Distant West hillside ridge boulders
                new Vector3(-118f, 0f, -26f),
                new Vector3(-124f, 0f,  +4f),
                new Vector3(-120f, 0f, +32f),
                new Vector3(-112f, 0f, -54f),
                // Distant East hillside dry banks (strictly clear of Boardwalk -> Botanical Gardens sightline!)
                new Vector3(+74f, 0f, +26f),
                new Vector3(+86f, 0f, +36f),
                new Vector3(+112f, 0f, +38f),
                new Vector3(+76f, 0f, +58f),
                new Vector3(+104f, 0f, +62f),
            };
            for (int i = 0; i < sideRocks.Length; i++)
            {
                float rx = sideRocks[i].x;
                float rz = sideRocks[i].z;
                if (IsInsideVillageOrRoadExclusion(rx, rz)) continue;
                float sc = 1.05f + (i % 3) * 0.35f;
                if (!IsDryFootprint(rx, rz, 4.5f * sc, 1.55f)) continue;
                float ry = SampleWorldGroundY(rx, rz);
                SpawnCard(
                    sceneryRoot.transform,
                    $"SideHillRock_{rockIdx}",
                    rockVariants[rockIdx % rockVariants.Length],
                    matSprite,
                    new Vector3(rx, ry - 0.45f, rz),
                    FacePointYaw(rx, rz, 0f, +4f),
                    new Vector3(((rockIdx & 1) == 0 ? sc : -sc), sc * 0.95f, 1f));
                rockIdx++;
            }

            // =================================================================
            // 5. 360° SLOW-DRIFTING VALLEY MIST & HIGH SKY CLOUDS (`Fogless CLOUDS`)
            //    Subtle mist ribbons separating cliff base, far East shore & West ridge!
            // =================================================================
            string[] cloudVariants = { "bilboard fogcloud", "bilboard fogcloud 2", "bilboard fogcloud 3" };

            if (_reddingtonValleyMistMat != null)
            {
                var mistGo = new GameObject("Reddington_ValleyMistPivot");
                mistGo.transform.SetParent(sceneryRoot.transform, false);
                _valleyMistTf = mistGo.transform;

                Vector4[] mistSpecs =
                {
                    // South Mount Holly cliff base
                    new Vector4(+42f,  -5.5f, -182f, 12.0f),
                    new Vector4(+12f,  -4.8f, -186f, 11.0f),
                    new Vector4(-46f,  -5.2f, -184f, 12.5f),
                    new Vector4(-92f,  -4.8f, -178f, 13.5f),
                    // West valley mist separating midground & far-West wooded ridges
                    new Vector4(-144f, +1.5f,  -48f, 15.0f),
                    new Vector4(-148f, +4.5f,  +12f, 15.5f),
                    new Vector4(-142f, +7.0f,  +64f, 14.5f),
                    // Far East mist hovering softly above Aries River trough right in front of 3D Botanical Gardens knoll!
                    new Vector4(+162f, -4.5f,  -42f, 15.5f),
                    new Vector4(+186f, -3.5f,  -56f, 15.0f),
                    new Vector4(+208f, +4.5f,  -18f, 16.0f),
                    new Vector4(+176f, +7.5f,  +56f, 15.0f),
                    // North valley trough mist ribbons separating foreground meadow from 3D Featherfall Keep's rocky spur!
                    new Vector4( -48f, +12.5f, +226f, 16.5f),
                    new Vector4( -16f, +11.8f, +218f, 16.0f),
                    new Vector4( +18f, +12.0f, +224f, 15.5f),
                };
                for (int i = 0; i < mistSpecs.Length; i++)
                {
                    var ms = mistSpecs[i];
                    SpawnCard(
                        _valleyMistTf,
                        $"ValleyMist_{i}",
                        cloudVariants[i % cloudVariants.Length],
                        _reddingtonValleyMistMat,
                        new Vector3(ms.x, ms.y, ms.z),
                        FacePointYaw(ms.x, ms.z, 0f, 0f),
                        new Vector3(((i & 1) == 0 ? ms.w : -ms.w), ms.w * 0.24f, 1f));
                }
            }

            if (_reddingtonHighCloudMat != null)
            {
                var cloudGo = new GameObject("Reddington_HighCloudPivot");
                cloudGo.transform.SetParent(sceneryRoot.transform, false);
                cloudGo.transform.localPosition = Vector3.zero;
                _cloudRotatorTf = cloudGo.transform;

                Vector4[] skyClouds =
                {
                    new Vector4(-135f, +72f, -245f, 26f),
                    new Vector4(-32f,  +86f, -268f, 30f),
                    new Vector4(+68f,  +78f, -258f, 28f),
                    new Vector4(+158f, +68f, -220f, 25f),
                    new Vector4(+210f, +62f,  -85f, 26f),
                    new Vector4(+218f, +66f,  +22f, 26f),
                    new Vector4(-205f, +64f,  -95f, 26f),
                    new Vector4(-212f, +68f,  +18f, 26f),
                    new Vector4(-85f,  +74f, +195f, 26f),
                    new Vector4(+95f,  +78f, +205f, 28f),
                };
                for (int i = 0; i < skyClouds.Length; i++)
                {
                    var sc = skyClouds[i];
                    SpawnCard(
                        _cloudRotatorTf,
                        $"SkyCloud_{i}",
                        cloudVariants[i % cloudVariants.Length],
                        _reddingtonHighCloudMat,
                        new Vector3(sc.x, sc.y, sc.z),
                        FacePointYaw(sc.x, sc.z, 0f, 0f),
                        new Vector3(((i & 1) == 0 ? sc.w : -sc.w), sc.w * 0.42f, 1f));
                }
            }

            ExpansionCore.DebugInfo($"[Reddington] Spawned {placed} native Blue Prince 360° cutout/billboard scenery cards (Manor, N/S/E/W forests, pines, rocks, mist).");
        }

        private void UpdateReddingtonSceneryMotion()
        {
            if (_cloudRotatorTf != null)
            {
                _sceneryDriftAngle = (_sceneryDriftAngle + Time.deltaTime * 0.22f) % 360f;
                _cloudRotatorTf.localRotation = Quaternion.Euler(0f, _sceneryDriftAngle, 0f);
            }
            if (_valleyMistTf != null)
            {
                float t = Time.time * 0.14f;
                _valleyMistTf.localPosition = new Vector3(Mathf.Sin(t) * 3.2f, Mathf.Cos(t * 0.7f) * 0.35f, 0f);
            }
        }

        // ====================================================================
        // Exact 360° Analytical Terrain Height Parity (mirrors build_reddington.py)
        // ====================================================================

        private const float ValleyWaterY = -11.4f;

        private static float SmoothStep(float a, float b, float v)
        {
            float d = b - a;
            if (Mathf.Abs(d) < 1e-5f) return 0f;
            float t = Mathf.Clamp01((v - a) / d);
            return t * t * (3f - 2f * t);
        }

        private static float SampleRoadCenterX(float z)
        {
            float t = Mathf.Clamp01((-13.5f - z) / 220.5f);
            float baseX = -16.8f - 17.4f * Mathf.Exp(-t * 4.8f);
            float rampIn = SmoothStep(0f, 0.14f, t);
            float sBend = rampIn * (
                12.0f * Mathf.Sin(t * Mathf.PI * 1.45f - 0.12f) * (1f - 0.85f * SmoothStep(0.55f, 0.92f, t))
                - 2.8f * Mathf.Exp(-Mathf.Pow((t - 0.72f) / 0.16f, 2f)));
            float westTuck = -1.6f * SmoothStep(0.86f, 1f, t);
            return baseX + sBend + westTuck;
        }

        private static float SampleNorthRoadCenterX(float z)
        {
            float t = Mathf.Clamp01((z - 52.6f) / 223.4f);
            float baseX = -23.5f * Mathf.Pow(t, 1.22f);
            float sBend = SmoothStep(0.05f, 0.22f, t) * (1f - SmoothStep(0.76f, 1.0f, t)) * (
                14.0f * Mathf.Sin(t * Mathf.PI * 2.0f - 0.35f));
            return baseX + sBend;
        }

        private static float DistanceToSegment(float x, float z, float ax, float az, float bx, float bz)
        {
            float dx = bx - ax;
            float dz = bz - az;
            float lenSq = dx * dx + dz * dz;
            if (lenSq < 1e-6f) return Mathf.Sqrt((x - ax) * (x - ax) + (z - az) * (z - az));
            float t = Mathf.Clamp01(((x - ax) * dx + (z - az) * dz) / lenSq);
            float px = ax + dx * t;
            float pz = az + dz * t;
            return Mathf.Sqrt((x - px) * (x - px) + (z - pz) * (z - pz));
        }

        private static float DistanceToSeRoad(float x, float z)
        {
            // Approximate closest parameter t along (+28.2, -7.8) -> (+216, -73) curved ESE road
            float dx = 216.0f - 28.2f;
            float dz = -73.0f - (-7.8f);
            float t = Mathf.Clamp01(((x - 28.2f) * dx + (z - (-7.8f)) * dz) / (dx * dx + dz * dz));
            float bx = 28.2f + dx * t;
            float bz = -7.8f + dz * t - 22.0f * Mathf.Sin(t * Mathf.PI);
            float env = SmoothStep(0.05f, 0.22f, t) * (1f - SmoothStep(0.78f, 1.0f, t));
            float perp = env * (6.5f * Mathf.Sin(t * Mathf.PI * 2.0f + 0.30f));
            float rx = bx + perp * 0.26f;
            float rz = bz + perp * 0.965f;
            return Mathf.Sqrt((x - rx) * (x - rx) + (z - rz) * (z - rz));
        }

        private static float SampleCliffFrontY(float x)
        {
            return -196.0f + 6.5f * Mathf.Sin(x * 0.025f + 0.4f) + 3.0f * Mathf.Cos(x * 0.058f - 0.5f);
        }

        private static float SampleLakeShoreX(float z)
        {
            return 112.0f + 10.0f * Mathf.Sin(z * 0.032f);
        }

        private static float SampleLakeBasinDepth(float x, float z)
        {
            if (x < 62.0f || z > 250.0f || z < -80.0f) return 0f;
            // 1. Trinsdale Lake basin in the far North-East
            float tlX = SmoothStep(104f, 134f, x) * (1f - SmoothStep(222f, 254f, x));
            float tlZ = SmoothStep(44f, 76f, z) * (1f - SmoothStep(204f, 244f, z));
            float trinsdale = tlX * tlZ;

            // 2. Aries River stem flowing South from Trinsdale Lake
            float rivCx = 132f + 10f * Mathf.Sin(z * 0.032f);
            float rivW = 1f - SmoothStep(12f, 26f, Mathf.Abs(x - rivCx));
            float rivZ = SmoothStep(-14f, +6f, z) * (1f - SmoothStep(64f, 86f, z));
            float ariesStem = rivW * rivZ;

            // 3. West cove branch reaching gently toward East Reddington
            float coveCz = -2f + 5f * Mathf.Sin(x * 0.05f);
            float coveW = 1f - SmoothStep(9f, 21f, Mathf.Abs(z - coveCz));
            float coveX = SmoothStep(74f, 96f, x) * (1f - SmoothStep(126f, 148f, x));
            float westCove = coveW * coveX;

            // 4. East-Southeast river branch staying strictly NORTH of 3D Botanical Gardens (+232, -76)
            float ebrCz = -2f - 0.26f * Mathf.Max(0f, x - 125f) + 6f * Mathf.Sin(x * 0.035f);
            float ebrW = 1f - SmoothStep(10f, 24f, Mathf.Abs(z - ebrCz));
            float ebrX = SmoothStep(118f, 136f, x) * (1f - SmoothStep(245f, 272f, x));
            float eastBranch = ebrW * ebrX;

            return Mathf.Max(Mathf.Max(trinsdale, ariesStem), Mathf.Max(westCove, eastBranch));
        }

        private static float SampleWestHillY(float x, float z)
        {
            float southRelax = SmoothStep(-10f, +6f, z);
            float inner =
                Mathf.Max(-8f, ((z + 8f) / 80f) * 7f - 1.4f)
                + Mathf.Max(0f, Mathf.Min(11f, -14f - x) * (0.06f + 0.16f * southRelax))
                + 1.3f * Mathf.Sin(x * 0.11f) * Mathf.Cos(z * 0.08f);
            float outerBlend = SmoothStep(-22f, -52f, x);
            float northRise = SmoothStep(-12f, 72f, z);
            float outerZ =
                -9.2f + 14.8f * northRise
                + 2.6f * Mathf.Sin(x * 0.032f + 0.5f) * Mathf.Cos(z * 0.028f)
                + 1.4f * Mathf.Sin(x * 0.068f - z * 0.045f);
            return inner * (1f - outerBlend) + outerZ * outerBlend;
        }

        private static float SampleEastHillY(float x, float z)
        {
            float southRelax = SmoothStep(-10f, +6f, z);
            float inner =
                Mathf.Max(-8f, ((z + 8f) / 80f) * 7f - 1.4f)
                + Mathf.Max(0f, Mathf.Min(10f, x - 14f) * (0.05f + 0.17f * southRelax))
                + 1.4f * Mathf.Sin(x * 0.11f) * Mathf.Cos(z * 0.07f);
            float outerBlend = SmoothStep(22f, 50f, x);
            float northRise = SmoothStep(-8f, 76f, z);
            float outerZ =
                -10.2f + 15.8f * northRise
                + 2.2f * Mathf.Sin(x * 0.030f - 0.7f) * Mathf.Cos(z * 0.026f)
                + 1.2f * Mathf.Cos(x * 0.058f + z * 0.041f);
            float baseY = inner * (1f - outerBlend) + outerZ * outerBlend;
            float basin = SampleLakeBasinDepth(x, z);
            if (basin > 0f)
                baseY = baseY * (1f - basin) + (ValleyWaterY - 4.2f) * basin;
            return baseY;
        }

        private static float SampleNorthHillY(float x, float z)
        {
            float distN = Mathf.Max(0f, z - 68.5f);
            float edgeTaper = 1f - 0.28f * SmoothStep(105f, 230f, Mathf.Abs(x));
            float undul = 1.1f * Mathf.Sin(x * 0.055f + z * 0.042f) + 0.7f * Mathf.Cos(x * 0.028f - z * 0.031f);
            float nearSlope = Mathf.Min(3.8f, (distN / 95f) * 3.8f) * edgeTaper;
            float eastTaper = 1f - 0.65f * SmoothStep(55f, 155f, x);
            float foothillRise = SmoothStep(162f, 268f, z) * (12.5f * eastTaper + 2.6f * Mathf.Cos((x + 26f) * 0.022f));
            float farRidge = SmoothStep(268f, 315f, z) * (8.5f * eastTaper);
            float sideSwell = Mathf.Min(6.2f, Mathf.Abs(x) * 0.042f) * (1f - 0.5f * SmoothStep(160f, 260f, z));
            float y = 4.3f + nearSlope + foothillRise + farRidge + sideSwell + undul;
            if (z >= 68.5f && z <= 266.0f)
            {
                float rx = SampleNorthRoadCenterX(z);
                float dxNr = Mathf.Abs(x - rx);
                if (dxNr < 11.5f)
                {
                    float wNr = (1f - SmoothStep(4.0f, 11.5f, dxNr)) * SmoothStep(68.5f, 84.0f, z);
                    float et = 1f - 0.65f * SmoothStep(55f, 155f, rx);
                    float rdY = 4.3f + Mathf.Min(3.8f, (distN / 95f) * 3.8f) + SmoothStep(162f, 268f, z) * (12.5f * et + 2.6f);
                    y = y * (1f - wNr) + rdY * wNr;
                }
            }
            float basin = SampleLakeBasinDepth(x, z);
            if (basin > 0f)
                y = y * (1f - basin) + (ValleyWaterY - 4.2f) * basin;
            return y;
        }

        private static float SampleSouthEdgeY(float x)
        {
            if (x <= -12.2f) return SampleWestHillY(x, -8.5f);
            if (x >= +12.2f) return SampleEastHillY(x, -8.5f);
            if (x < -5.6f)
            {
                float s = SmoothStep(-5.6f, -12.2f, x);
                return -1.25f * (1f - s) + SampleWestHillY(-12.2f, -8.5f) * s;
            }
            if (x > +5.6f)
            {
                float s = SmoothStep(+5.6f, +12.2f, x);
                return -1.15f * (1f - s) + SampleEastHillY(+12.2f, -8.5f) * s;
            }
            float u = (x + 5.6f) / 11.2f;
            return -1.25f * (1f - u) + (-1.15f) * u;
        }

        private static float SampleSouthValleyY(float x, float z)
        {
            float zEdge = SampleSouthEdgeY(x);
            float dropT = SmoothStep(-8.5f, -54.0f, z);
            float undul =
                1.55f * Mathf.Sin(x * 0.024f + 0.6f) * Mathf.Cos(z * 0.022f - 0.3f)
                + 0.95f * Mathf.Sin(x * 0.051f - z * 0.037f)
                + 0.48f * Mathf.Cos(x * 0.088f + z * 0.064f);
            float rawFloor = -7.8f + undul;
            float minDry = ValleyWaterY + 1.85f;
            float dd = rawFloor - minDry;
            float dryFloor = minDry + 0.5f * (dd + Mathf.Sqrt(dd * dd + 1.44f));

            float cy = SampleCliffFrontY(x);
            float cliffSteep = SmoothStep(cy + 13f, cy - 10f, z);
            float gentleHill = SmoothStep(cy + 36f, cy - 34f, z);
            float cliffSpan = (1f - SmoothStep(86f, 146f, x)) * SmoothStep(-154f, -94f, x);
            float roadRamp = SmoothStep(-144f, -224f, z);
            float dxRd = Mathf.Abs(x - SampleRoadCenterX(z));
            float passW = 1f - SmoothStep(6f, 17.5f, dxRd);
            float cliffBlend = cliffSteep * cliffSpan + gentleHill * (1f - cliffSpan);
            float riseT = cliffBlend * (1f - passW) + roadRamp * passW;
            float plateauH = 20.5f + 2.8f * Mathf.Cos((x - 8f) * 0.017f) + 1.6f * Mathf.Sin(x * 0.044f + 0.5f);
            float farRidge = riseT * plateauH;

            float farWest = SmoothStep(-125f, -250f, x) * 6.5f;
            float farEast = SmoothStep(205f, 285f, x) * 11.5f;
            float d2Bg = Mathf.Pow((x - 232f) / 56f, 2f) + Mathf.Pow((z - (-76f)) / 48f, 2f);
            float bgKnoll = 9.2f * Mathf.Exp(-d2Bg);

            float valleyY = dryFloor + farRidge + farWest + farEast + bgKnoll;
            float y = zEdge * (1f - dropT) + valleyY * dropT;

            float basin = SampleLakeBasinDepth(x, z);
            if (basin > 0f)
            {
                basin *= SmoothStep(12f, 24f, dxRd);
                y = y * (1f - basin) + (ValleyWaterY - 4.5f) * basin;
            }
            return y;
        }

        private static float SampleWorldGroundY(float x, float z)
        {
            if (z < -8.5f)
                return SampleSouthValleyY(x, z);
            if (z >= 68.5f)
                return SampleNorthHillY(x, z);
            if (x < -64f)
            {
                float t = SmoothStep(56f, 84f, z);
                return SampleWestHillY(x, z) * (1f - t) + SampleNorthHillY(x, z) * t;
            }
            if (x > +64f)
            {
                float t = SmoothStep(56f, 84f, z);
                return SampleEastHillY(x, z) * (1f - t) + SampleNorthHillY(x, z) * t;
            }
            return (x < 0f) ? SampleWestHillY(x, z) : SampleEastHillY(x, z);
        }
    }
}
