using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using BluePrinceRooms;
using Il2Cpp;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// Adds understated Mt. Holly life and small environmental vignettes to the East Garden
    /// without cluttering the 74-cell Hedge Maze flower puzzle or creating red-herring interactions:
    ///   - South Lawn mossy stone birdbath (vanilla `Fountain` + shimmering water disc + cloned
    ///     `Ripple` particles).
    ///   - South-West "vanished groundskeeper" bench alcove (`Stone Bench`, `Hat Garden`, decorative
    ///     `Watering Can pickup`, `Hedge Sheer`, `Pot A`, `Stone Vase`).
    ///   - Weathered procedural slate stepping flagstones on the South Lawn & North Lawn.
    ///   - 8 perched songbirds (`Little Bird(s)_B` + native outline; 3 gently startle & flutter away
    ///     with vanilla `Bird_Fly_Away_*` / `Wing Flutter` audio when approached) + 1 solitary
    ///     watchful `Crow` overlooking the Stone Arbor.
    ///   - Mossy rock clusters, low grass tufts, climbing Manor wall ivy, North Lawn stump corner,
    ///     Stone Arbor framing urns, and ultra-restrained twilight dusk motes.
    /// </summary>
    public sealed class EastGardenAmbianceController : IExpansionModule
    {
        public string Name => "East Garden Ambiance & Wildlife";
        public int Priority => 64;

        private enum BirdState
        {
            Perched = 0,
            FlyingAway = 1,
            Gone = 2
        }

        private sealed class BirdAgent
        {
            public Transform Root;
            public Animator Animator;
            public Vector3 PerchPos;
            public float BaseYaw;
            public float Scale;
            public bool CanStartle;
            public float StartleRadiusSq;
            public bool IsSentinel;
            public string FlyClipName;

            public BirdState State;
            public float Phase;
            public float NextActionAt;
            public float StateTimer;
            public Vector3 FlightDir;
            public float FlightBankSign;
        }

        private static readonly int AnimIsFlying = Animator.StringToHash("IsFlying");
        private static readonly int AnimAction = Animator.StringToHash("Action");
        // Authentic BirdAnimator v2 idle Action codes: 0=Idle, 1=Cleaning Wing, 2=Shake Head, 3=Quick Look Down, 4=Grooming Front, 6=Hop/Hoop
        private static readonly int[] PerchedActions = { 0, 1, 2, 3, 4, 6 };

        private sealed class UploadedBpc1Mesh
        {
            public Mesh Mesh;
            public List<string> Groups;
        }

        private const string VanillaPropsManifestRes = "BluePrinceExpansion.Props.east_garden_vanilla_props.manifest.json";

        // Process-wide caches (populated once per process, NEVER scanned in OnUpdate!)
        private static bool _sharedMeshesScanned;
        private static readonly Dictionary<string, Mesh> _sharedMeshes = new Dictionary<string, Mesh>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, (Mesh Main, Mesh Outline)> _roomMeshCache = new Dictionary<string, (Mesh, Mesh)>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<int, Mesh> _generatedOutlines = new Dictionary<int, Mesh>();
        private static readonly Dictionary<string, Material> _matCache = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Material> _vanillaLiveMatCache = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);
        private static bool _vanillaLiveMatsScanned;
        private static readonly Dictionary<int, Texture2D> _solidTexCache = new Dictionary<int, Texture2D>();
        private static BluePrinceFramework.Assets.VanillaPropManifest _vanillaPropsManifest;
        private static List<string> _vanillaPropsRequiredAssets;
        private static bool _vanillaPropsManifestAttempted;
        private static UploadedBpc1Mesh _vanillaPropsMainUploaded;
        private static UploadedBpc1Mesh _vanillaPropsOutUploaded;
        private static Mesh _cachedWaterDiscMesh;
        private static Mesh _cachedSoilSlabMesh;
        private static Mesh _cachedDaisInscriptionMesh;
        private static Material _cachedDaisInscriptionMat;
        private static Mesh[] _cachedFlagstoneMeshes;
        private static Mesh[] _cachedFlagstoneOutlines;
        private static Material _cachedMasterMat;
        private static Material _cachedOutlineMat;

        // Per-day scene objects & live animation state (zero-alloc flat array!)
        private GameObject _root;
        private GameObject _vanillaBotanicalGo;
        private bool _vanillaBotanicalAttached;
        private bool _spawnedToday;
        private float _nextBuildRetryAt;
        private int _buildAttempts;
        private BirdAgent[] _birds;

        private static readonly string[] FlyAwayClips =
        {
            "Bird_Fly_Away_B",
            "Bird_Fly_Away_D",
            "Bird_Fly_Away_F",
            "Wing Flutter"
        };

        // Back-of-maze Allowance Token alcove (Cell (1, 15) — sheltered open-grass corner, zero flower conflict)
        private GameObject _allowanceTokenGo;
        private Collider _allowanceTokenCol;
        private PlayMakerFSM _cachedGlobalManagerFsm;

        public void Initialize(HarmonyLib.Harmony harmony)
        {
        }

        public void OnNewDay(int dayNumber)
        {
            try
            {
                if (_root != null) Object.Destroy(_root);
                _root = null;
                _vanillaBotanicalGo = null;
                _vanillaBotanicalAttached = false;
                _birds = null;
                _allowanceTokenGo = null;
                _allowanceTokenCol = null;
                _cachedGlobalManagerFsm = null;
                _spawnedToday = false;
                _buildAttempts = 0;
                // Staggered coprime delay past day-start GC & EastGardenHedgeMaze spawn
                _nextBuildRetryAt = Time.unscaledTime + 1.73f;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[EastGardenAmbiance] OnNewDay error: {ex.Message}");
            }
        }

        public void OnUpdate()
        {
            if (GridManager.Instance == null) return;

            if (!_spawnedToday)
            {
                if (Time.unscaledTime < _nextBuildRetryAt) return;
                _nextBuildRetryAt = Time.unscaledTime + 1.50f;
                EnsureVanillaPropsParseStarted();
                TryBuildAmbiance();
                return;
            }

            if (_root == null) return;
            if (!_vanillaBotanicalAttached && Time.unscaledTime >= _nextBuildRetryAt)
            {
                _nextBuildRetryAt = Time.unscaledTime + 0.35f;
                TryAttachVanillaBotanicalPack();
            }
            if (!_root.activeInHierarchy || ExteriorVisibilityCoordinator.IsInsideEastSecretGarden)
                return;

            // O(1) spatial gate: zero work when the player is inside the Manor or elsewhere on the estate!
            var playerTf = ExpansionSceneCache.GetPlayerTransform();
            if (playerTf == null) return;

            Vector3 p = playerTf.position;
            if (p.y < -4.0f || p.x < 54.0f || p.x > 82.0f || p.z < 14.0f || p.z > 98.0f)
                return;

            if (_birds != null && _birds.Length > 0)
                TickBirds(p, Time.deltaTime, Time.time);
        }


        private void TryBuildAmbiance()
        {
            try
            {
                _buildAttempts++;
                EnsureSharedMaterialsAndMeshes();
                if (_cachedMasterMat == null)
                {
                    if (_buildAttempts >= 12) _spawnedToday = true;
                    return;
                }

                _root = new GameObject("CotR_EastGardenAmbiance");
                _root.transform.position = Vector3.zero;
                _root.transform.rotation = Quaternion.identity;

                int lightLayer = LayerMask.NameToLayer("Light Layer 1");
                int noLightLayer = LayerMask.NameToLayer("NO LIGHT");

                // 1. South Lawn Mossy Stone Birdbath (hero focal piece visible straight out of the Pergola)
                BuildBirdbathVignette(_root.transform, lightLayer, noLightLayer);

                // 2. South-West Vanished Groundskeeper's Bench Vignette (backed against South Hedgerow)
                BuildBenchVignette(_root.transform, lightLayer, noLightLayer);

                // 3. Weathered Slate Stepping Flagstones (South Lawn + North Lawn)
                BuildSteppingFlagstones(_root.transform, lightLayer, noLightLayer);

                // 4. Mossy Rock Clusters, Grass Tufts, North Lawn Stump Corner, Arbor Urns & Manor Wall Ivy
                BuildRocksTuftsAndVines(_root.transform, lightLayer, noLightLayer);

                // 5. Perched & Startling Songbirds + Solitary Watchful Crow
                BuildWildlife(_root.transform, lightLayer, noLightLayer);

                // 6. Back-of-Maze Weathered Pedestal & One-Time Base-Game Allowance Token (Cell (1, 15))
                CacheGlobalManagerFsm();
                BuildBackOfMazeAllowanceAlcove(_root.transform, lightLayer, noLightLayer);

                // 7. Restrained Twilight Dusk Motes & Soft Distant Birdsong
                BuildDuskMotesAndBirdsong(_root.transform);

                // 8. Authentic Vanilla Secret Garden / Cloister Botanical Pack (if background BPC1 parse already finished!)
                TryAttachVanillaBotanicalPack();

                // 9. Engraved Edmund Rowan epitaph + charcoal "political persecution" scribble wrapping the Stone Arbor dais
                BuildStatueDaisInscription(_root.transform, lightLayer);

                ExteriorVisibilityCoordinator.RegisterEastGardenOverlayRoot(_root);

                _spawnedToday = true;
                ExpansionCore.DebugInfo($"[EastGardenAmbiance] Spawned East Garden ambiance ({(_birds != null ? _birds.Length : 0)} birds, birdbath, bench vignette, flagstones, mossy rocks, allowance alcove={(_allowanceTokenGo != null ? "token ready" : "claimed")}).");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[EastGardenAmbiance] Build failed: {ex.Message}");
                if (_buildAttempts >= 6) _spawnedToday = true;
            }
        }

        // =====================================================================
        // 1. South Lawn Mossy Stone Birdbath + Water Ripples
        // =====================================================================
        private void BuildBirdbathVignette(Transform parent, int lightLayer, int noLightLayer)
        {
            var group = new GameObject("SouthLawn_Birdbath");
            group.transform.SetParent(parent, false);
            Vector3 bathPos = new Vector3(65.25f, 0.00f, 23.15f);
            group.transform.position = bathPos;

            // Vanilla sculpted pedestal birdbath (`Fountain` in sharedassets2: 1.02 x 1.25 x 1.02m, bowl rim at y=1.25m)
            const float bathScale = 0.92f;
            var fountainMesh = GetSharedMesh("Fountain");
            if (fountainMesh != null)
            {
                var stoneMat = GetOrCreateBequestMat("WeatheredLimestone", new Color(0.39f, 0.43f, 0.46f, 1f), spec: 0.0f, dirt: 0.24f, hashes: 0.10f);
                var outMesh = GetOrGenerateOutlineMesh(fountainMesh, 0.009f);
                var bathGo = SpawnVanillaProp("Birdbath_Pedestal", fountainMesh, outMesh, group.transform,
                    Vector3.zero, 18f, Vector3.one * bathScale, stoneMat, lightLayer, noLightLayer, castShadows: true);

                // Solid smooth capsule collider so the player walks cleanly around the birdbath
                var col = bathGo.AddComponent<CapsuleCollider>();
                col.center = new Vector3(0f, 0.62f, 0f);
                col.radius = 0.48f;
                col.height = 1.26f;
            }

            // Shimmering circular twilight-blue water disc tucked neatly inside the flared basin (world Y ≈ 1.07m)
            var waterMesh = GetOrCreateWaterDiscMesh(0.415f * bathScale, 20);
            var waterMat = GetOrCreateBequestMat("BirdbathWater", new Color(0.16f, 0.28f, 0.38f, 1f), spec: 0.24f, dirt: 0.04f, hashes: 0.0f);
            var waterGo = new GameObject("Birdbath_WaterSurface");
            waterGo.transform.SetParent(group.transform, false);
            waterGo.transform.localPosition = new Vector3(0f, 1.155f * bathScale, 0f);
            if (lightLayer >= 0) waterGo.layer = lightLayer;
            waterGo.AddComponent<MeshFilter>().sharedMesh = waterMesh;
            var wmr = waterGo.AddComponent<MeshRenderer>();
            wmr.sharedMaterial = waterMat;
            wmr.shadowCastingMode = ShadowCastingMode.Off;
            wmr.receiveShadows = true;

            // Clone vanilla Estate Fountain Ripple + Droplets_small particle rig (stripped of all FSMs & colliders!)
            TryAttachBirdbathRipples(group.transform, new Vector3(0f, 1.168f * bathScale, 0f));

            // Base framing: 2 low mossy rocks & 2 small cobbles hugging the pedestal foot
            var mossRockMat = GetOrCreateBequestMat("MossyRock", new Color(0.28f, 0.33f, 0.34f, 1f), spec: 0.0f, dirt: 0.26f, hashes: 0.10f);
            var paleRockMat = GetOrCreateBequestMat("SlatePebble", new Color(0.34f, 0.38f, 0.42f, 1f), spec: 0.0f, dirt: 0.20f, hashes: 0.08f);

            SpawnRock(group.transform, "BathRock_SW", new Vector3(-0.34f, -0.02f, -0.26f), 42f, new Vector3(0.24f, 0.20f, 0.22f), mossRockMat, lightLayer, noLightLayer, useMidRock: true);
            SpawnRock(group.transform, "BathRock_NE", new Vector3(0.32f, -0.02f, 0.22f), 195f, new Vector3(0.19f, 0.16f, 0.18f), paleRockMat, lightLayer, noLightLayer, useMidRock: true);
            SpawnRock(group.transform, "BathPebble_1", new Vector3(-0.22f, 0.00f, 0.33f), 15f, new Vector3(1.8f, 1.3f, 1.6f), paleRockMat, lightLayer, noLightLayer, useMidRock: false);
            SpawnRock(group.transform, "BathPebble_2", new Vector3(0.38f, 0.00f, -0.14f), 112f, new Vector3(1.5f, 1.1f, 1.4f), mossRockMat, lightLayer, noLightLayer, useMidRock: false);
        }

        private static void TryAttachBirdbathRipples(Transform parent, Vector3 localPos)
        {
            try
            {
                var terrain = ExpansionSceneCache.GetTerrainRoot();
                if (terrain == null) return;
                var rippleTf = terrain.transform.Find("SOUTH SECTOR/_SOUTH GAMEPLAY/FOUNTAIN/Fountain Water - 9/Wishing Well Trigger/Ripple");
                if (rippleTf == null) return;

                var clone = Object.Instantiate(rippleTf.gameObject, parent, false);
                clone.name = "Birdbath_RippleFx";
                clone.transform.localPosition = localPos;
                clone.transform.localRotation = Quaternion.identity;
                clone.transform.localScale = Vector3.one * 0.10f;

                // Strip ALL vanilla FSMs & colliders so cloned water FX has zero gameplay side effects!
                var fsms = clone.GetComponentsInChildren<PlayMakerFSM>(true);
                for (int i = 0; i < fsms.Length; i++)
                    Object.DestroyImmediate(fsms[i]);

                var cols = clone.GetComponentsInChildren<Collider>(true);
                for (int i = 0; i < cols.Length; i++)
                    Object.DestroyImmediate(cols[i]);

                // Keep ONLY the calm surface water Ripple contained inside the 0.38m bowl;
                // disable spray droplets, big splashes, and grey mist puffs so nothing spills over the rim!
                var systems = clone.GetComponentsInChildren<ParticleSystem>(true);
                for (int i = 0; i < systems.Length; i++)
                {
                    var ps = systems[i];
                    if (ps == null) continue;
                    string n = ps.gameObject.name;
                    if (!string.Equals(n, "Ripple", StringComparison.OrdinalIgnoreCase))
                    {
                        ps.gameObject.SetActive(false);
                        continue;
                    }
                    var main = ps.main;
                    main.loop = true;
                    ps.Play(true);
                }

                clone.SetActive(true);
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[EastGardenAmbiance] Birdbath ripple clone skipped: {ex.Message}");
            }
        }

        // =====================================================================
        // 2. South-West Vanished Groundskeeper's Bench Vignette
        // =====================================================================
        private void BuildBenchVignette(Transform parent, int lightLayer, int noLightLayer)
        {
            var group = new GameObject("SouthLawn_BenchVignette");
            group.transform.SetParent(parent, false);

            var stoneMat = GetOrCreateBequestMat("BenchStone", new Color(0.41f, 0.45f, 0.49f, 1f), spec: 0.0f, dirt: 0.22f, hashes: 0.10f);
            var strawMat = GetOrCreateBequestMat("GardenHatStraw", new Color(0.56f, 0.49f, 0.35f, 1f), spec: 0.0f, dirt: 0.16f, hashes: 0.08f);
            var ironMat = GetOrCreateBequestMat("GardenIron", new Color(0.22f, 0.28f, 0.27f, 1f), spec: 0.015f, dirt: 0.22f, hashes: 0.08f);
            var shearMat = GetOrCreateBequestMat("ShearSteel", new Color(0.32f, 0.29f, 0.26f, 1f), spec: 0.04f, dirt: 0.20f, hashes: 0.08f);
            var terraMat = GetOrCreateBequestMat("MutedTerracotta", new Color(0.46f, 0.28f, 0.22f, 1f), spec: 0.0f, dirt: 0.24f, hashes: 0.10f);

            // Weathered Stone Bench backed neatly against the South Hedgerow, clearly east of the Manor stone plinth (X=61.85)
            Vector3 benchPos = new Vector3(63.15f, 0.00f, 22.15f);
            const float benchYaw = 10f;
            float seatY = 0.701f;
            var (benchMesh, benchOut) = GetRoomVanillaMesh("Secret Garden", "Stone Bench");
            if (benchMesh != null)
            {
                Bounds bb = benchMesh.bounds;
                float yOffset = -bb.min.y;
                // Backless classical stone garden bench: top slab surface sits at full mesh height (bb.size.y ≈ 0.701m)
                seatY = bb.size.y;
                var benchGo = SpawnVanillaProp("StoneBench", benchMesh, benchOut ?? GetOrGenerateOutlineMesh(benchMesh, 0.009f),
                    group.transform, benchPos + new Vector3(0f, yOffset, 0f), benchYaw, Vector3.one, stoneMat, lightLayer, noLightLayer, castShadows: true);

                var col = benchGo.AddComponent<BoxCollider>();
                col.center = bb.center;
                col.size = bb.size;
            }

            // Forgotten Gardener's Straw Hat resting flush atop the east end of the Stone Bench slab
            var (hatMesh, hatOut) = GetRoomVanillaMesh("Cloister", "Hat Garden");
            if (hatMesh != null)
            {
                const float hatScale = 1.55f;
                float hatY = seatY - hatMesh.bounds.min.y * hatScale - 0.004f;
                Vector3 hatOffset = Quaternion.Euler(0f, benchYaw, 0f) * new Vector3(0.46f, 0f, 0.02f);
                SpawnVanillaProp("ForgottenGardenHat", hatMesh, hatOut, group.transform,
                    new Vector3(benchPos.x + hatOffset.x, hatY, benchPos.z + hatOffset.z), 36f, Vector3.one * hatScale,
                    strawMat, lightLayer, noLightLayer, castShadows: true);
            }

            // Decorative vintage Watering Can sitting visibly on the open turf right beside the west end of the bench (zero pickup FSM!)
            var canMesh = GetSharedMesh("Watering Can pickup");
            if (canMesh != null)
            {
                const float canScale = 0.90f;
                float canY = -canMesh.bounds.min.y * canScale;
                SpawnVanillaProp("DecorativeWateringCan", canMesh, GetOrGenerateOutlineMesh(canMesh, 0.007f),
                    group.transform, new Vector3(62.26f, canY, 22.88f), 62f, Vector3.one * canScale,
                    ironMat, lightLayer, noLightLayer, castShadows: true);
            }

            // Forgotten Iron Hedge Shears resting in the grass beside the east end of the bench
            var (sheerMesh, sheerOut) = GetRoomVanillaMesh("Greenhouse", "Hedge Sheer");
            if (sheerMesh != null)
            {
                const float sheerScale = 1.05f;
                float sheerY = 0.012f - sheerMesh.bounds.min.y * sheerScale;
                SpawnVanillaProp("ForgottenHedgeShears", sheerMesh, sheerOut, group.transform,
                    new Vector3(64.26f, sheerY, 22.35f), -26f, Vector3.one * sheerScale,
                    shearMat, lightLayer, noLightLayer, castShadows: false);
            }

            // Terracotta Pot + Limestone Urn tucked visibly in front of the SW Manor-meets-Hedgerow corner (X >= 62.10)
            var (potMesh, potOut) = GetRoomVanillaMesh("Conservatory", "Pot A");
            if (potMesh == null) potMesh = GetSharedMesh("Pot A");
            if (potMesh != null)
            {
                float potY = -potMesh.bounds.min.y;
                var cornerPotGo = SpawnVanillaProp("CornerPot_SW", potMesh, potOut ?? GetOrGenerateOutlineMesh(potMesh, 0.007f),
                    group.transform, new Vector3(62.14f, potY, 21.56f), 18f, Vector3.one * 1.05f,
                    terraMat, lightLayer, noLightLayer, castShadows: true);
                var potCol = cornerPotGo.AddComponent<CapsuleCollider>();
                potCol.center = new Vector3(0f, 0.70f, 0f);
                potCol.radius = 0.22f;
                potCol.height = 1.40f;
            }

            var vaseMesh = GetSharedMesh("Stone Vase");
            if (vaseMesh != null)
            {
                float vaseY = -vaseMesh.bounds.min.y;
                var cornerUrnGo = SpawnVanillaProp("CornerUrn_SW", vaseMesh, GetOrGenerateOutlineMesh(vaseMesh, 0.007f),
                    group.transform, new Vector3(62.18f, vaseY, 23.58f), 45f, Vector3.one * 0.90f,
                    stoneMat, lightLayer, noLightLayer, castShadows: true);
                var urnCol = cornerUrnGo.AddComponent<CapsuleCollider>();
                urnCol.center = new Vector3(0f, 0.75f, 0f);
                urnCol.radius = 0.22f;
                urnCol.height = 1.50f;
            }
        }

        // =====================================================================
        // 3. Secret Garden-Style Irregular Crazy-Paving Slate Paths (South & North Lawns)
        // =====================================================================
        private void BuildSteppingFlagstones(Transform parent, int lightLayer, int noLightLayer)
        {
            EnsureFlagstoneMeshes();
            var group = new GameObject("Garden_SteppingFlagstones");
            group.transform.SetParent(parent, false);

            // 3 distinct painterly weathered-slate tones (Secret Garden crazy-paving tonal variation, ZERO flat swatches!)
            var slateA = GetOrCreateBequestMat("FlagstoneSlateA", new Color(0.78f, 0.83f, 0.90f, 1f), spec: 0.0f, dirt: 0.16f, hashes: 0.0f);
            var slateB = GetOrCreateBequestMat("FlagstoneSlateB", new Color(0.64f, 0.70f, 0.78f, 1f), spec: 0.0f, dirt: 0.18f, hashes: 0.0f);
            var slateC = GetOrCreateBequestMat("FlagstoneSlateC", new Color(0.54f, 0.62f, 0.68f, 1f), spec: 0.0f, dirt: 0.20f, hashes: 0.0f);
            var slateMats = new[] { slateA, slateB, slateC };

            // Closely fitted Secret Garden-style irregular crazy-paving slate slabs + angular filler wedges!
            // (x, z, yawDeg, scaleX, scaleZ, variantIdx 0..5, matIdx 0..2)
            float[,] stones =
            {
                // --- South Lawn: Pergola Exit Apron (69.2, 21.4) fanning seamlessly into S3, S2, S1 & Bench ---
                // Pergola Exit fan
                { 69.16f, 21.62f,  10f, 1.32f, 1.04f, 0, 0 },
                { 68.42f, 21.86f, -22f, 0.98f, 0.88f, 3, 1 },
                { 69.84f, 21.92f,  34f, 0.92f, 0.82f, 4, 2 },
                { 69.18f, 22.34f, -14f, 1.18f, 0.96f, 1, 1 },
                { 68.58f, 22.58f,  42f, 0.86f, 0.78f, 5, 0 },
                { 69.72f, 22.72f,  18f, 1.04f, 0.88f, 2, 0 },

                // East Spine -> Exit S3 (70.2, 26.8)
                { 69.28f, 23.16f, -26f, 1.12f, 0.92f, 0, 2 },
                { 69.86f, 23.48f,  14f, 0.94f, 0.86f, 3, 1 },
                { 69.42f, 23.94f,  32f, 1.08f, 0.90f, 1, 0 },
                { 69.98f, 24.22f, -18f, 0.96f, 0.84f, 4, 2 },
                { 69.62f, 24.74f,   8f, 1.16f, 0.94f, 2, 1 },
                { 70.18f, 25.06f, -34f, 0.84f, 0.78f, 5, 0 },
                { 69.82f, 25.54f,  22f, 1.12f, 0.92f, 0, 0 },
                { 70.28f, 25.92f, -12f, 0.92f, 0.84f, 3, 2 },
                { 70.06f, 26.44f,  16f, 1.08f, 0.88f, 1, 1 },

                // Central Curve across South Lawn -> Exit S2 (66.6, 26.8)
                { 68.42f, 23.22f,  28f, 1.06f, 0.88f, 2, 0 },
                { 68.82f, 23.62f, -35f, 0.78f, 0.72f, 5, 1 },
                { 67.84f, 23.56f, -16f, 1.14f, 0.92f, 0, 1 },
                { 67.68f, 22.92f,  48f, 0.78f, 0.74f, 5, 2 },
                { 68.26f, 23.92f,  15f, 0.82f, 0.76f, 4, 2 },
                { 67.18f, 23.96f,  12f, 1.18f, 0.94f, 1, 2 },
                { 67.62f, 24.34f, -32f, 0.88f, 0.80f, 4, 0 },
                { 66.76f, 24.58f,  24f, 1.10f, 0.92f, 3, 0 },
                { 67.24f, 24.98f, -14f, 0.90f, 0.82f, 5, 1 },
                { 66.22f, 24.94f,  38f, 0.80f, 0.74f, 5, 2 },
                { 66.58f, 25.32f,   6f, 1.22f, 0.96f, 0, 1 },
                { 66.98f, 25.88f, -26f, 0.94f, 0.84f, 2, 2 },
                { 66.18f, 25.82f,  22f, 0.82f, 0.76f, 4, 0 },
                { 66.52f, 26.36f,  18f, 1.12f, 0.90f, 1, 0 },

                // West Curve past Birdbath -> Exit S1 (63.0, 26.8)
                { 66.12f, 24.28f, -22f, 1.02f, 0.88f, 2, 1 },
                { 65.58f, 24.56f,  36f, 1.08f, 0.90f, 0, 0 },
                { 64.92f, 24.36f, -14f, 1.14f, 0.92f, 3, 2 },
                { 64.32f, 24.68f,  20f, 1.06f, 0.88f, 1, 1 },
                { 64.62f, 25.12f, -38f, 0.82f, 0.76f, 5, 0 },
                { 63.68f, 24.88f,  12f, 1.12f, 0.92f, 0, 2 },
                { 63.18f, 25.34f, -24f, 1.04f, 0.88f, 4, 0 },
                { 63.52f, 25.84f,  30f, 0.88f, 0.80f, 5, 1 },
                { 63.04f, 26.28f,  -8f, 1.16f, 0.92f, 2, 1 },

                // Bench & Birdbath Intimate Crazy-Paving Spur
                { 64.42f, 23.68f,  18f, 0.96f, 0.84f, 3, 0 },
                { 63.84f, 23.42f, -28f, 1.04f, 0.88f, 1, 2 },
                { 63.26f, 23.18f,  14f, 1.08f, 0.86f, 0, 1 },
                { 62.72f, 23.38f, -16f, 0.92f, 0.80f, 4, 0 },
                { 63.54f, 23.98f,  42f, 0.80f, 0.74f, 5, 1 },

                // --- North Lawn: Interlocked Crazy-Paving Path linking N3, N2, N1 & Belvedere Cleft ---
                { 70.06f, 87.48f, -14f, 1.08f, 0.90f, 0, 1 },
                { 69.42f, 87.84f,  26f, 1.02f, 0.86f, 2, 0 },
                { 68.78f, 88.14f, -20f, 1.10f, 0.88f, 1, 2 },
                { 68.12f, 88.02f,  16f, 0.94f, 0.84f, 3, 0 },
                { 67.44f, 88.18f, -32f, 1.06f, 0.88f, 4, 1 },
                { 66.68f, 87.64f,  10f, 1.14f, 0.92f, 0, 0 },
                { 66.76f, 88.34f, -18f, 1.04f, 0.88f, 2, 2 },
                { 66.04f, 88.24f,  28f, 0.96f, 0.84f, 5, 1 },
                { 65.36f, 88.42f, -12f, 1.12f, 0.90f, 1, 0 },
                { 64.68f, 88.26f,  22f, 1.02f, 0.86f, 3, 2 },
                { 63.98f, 88.44f, -24f, 1.08f, 0.88f, 0, 1 },
                { 63.26f, 87.74f,  14f, 1.06f, 0.88f, 2, 0 },
                { 63.24f, 88.48f, -16f, 1.12f, 0.90f, 1, 2 },
                { 62.78f, 89.08f,  24f, 1.04f, 0.86f, 4, 0 },
                { 62.46f, 89.72f, -10f, 1.08f, 0.88f, 0, 1 },
                { 62.28f, 90.42f,  18f, 0.98f, 0.86f, 3, 2 },
                { 62.18f, 91.08f, -22f, 0.94f, 0.84f, 2, 0 },
            };

            int count = stones.GetLength(0);
            for (int i = 0; i < count; i++)
            {
                int v = Mathf.Clamp((int)stones[i, 5], 0, _cachedFlagstoneMeshes.Length - 1);
                int mIdx = Mathf.Clamp((int)stones[i, 6], 0, slateMats.Length - 1);
                // Tiny deterministic Y stagger (0.001..0.005m) prevents any coplanar edge Z-fighting!
                float yOff = 0.001f + (i % 5) * 0.001f;
                SpawnVanillaProp($"Flagstone_{i:D2}", _cachedFlagstoneMeshes[v], _cachedFlagstoneOutlines[v],
                    group.transform, new Vector3(stones[i, 0], yOff, stones[i, 1]),
                    stones[i, 2], new Vector3(stones[i, 3], 1.0f, stones[i, 4]),
                    slateMats[mIdx], lightLayer, noLightLayer, castShadows: false);
            }
        }

        // =====================================================================
        // 4. Mossy Rocks, Grass Tufts, North Lawn Stump, Arbor Urns & Wall Ivy
        // =====================================================================
        private void BuildRocksTuftsAndVines(Transform parent, int lightLayer, int noLightLayer)
        {
            var group = new GameObject("Garden_RocksTuftsVines");
            group.transform.SetParent(parent, false);

            var mossRockMat = GetOrCreateBequestMat("MossyRock", new Color(0.28f, 0.33f, 0.34f, 1f), spec: 0.0f, dirt: 0.26f, hashes: 0.10f);
            var paleRockMat = GetOrCreateBequestMat("SlatePebble", new Color(0.34f, 0.38f, 0.42f, 1f), spec: 0.0f, dirt: 0.20f, hashes: 0.08f);
            var barkMat = GetOrCreateBequestMat("WeatheredStump", new Color(0.27f, 0.23f, 0.19f, 1f), spec: 0.005f, dirt: 0.26f, hashes: 0.12f);
            var stoneMat = GetOrCreateBequestMat("WeatheredLimestone", new Color(0.39f, 0.43f, 0.46f, 1f), spec: 0.0f, dirt: 0.24f, hashes: 0.10f);

            // --- A. South Lawn & Outer Maze Corner Mossy Rock Clusters (strictly outside all walkways & Manor plinth X>=61.95!) ---
            SpawnRock(group.transform, "SouthManorRock_1", new Vector3(62.04f, -0.02f, 24.45f), 28f, new Vector3(0.24f, 0.20f, 0.22f), mossRockMat, lightLayer, noLightLayer, useMidRock: true);
            SpawnRock(group.transform, "SouthManorRock_2", new Vector3(62.18f, 0.00f, 24.88f), 115f, new Vector3(1.8f, 1.3f, 1.6f), paleRockMat, lightLayer, noLightLayer, useMidRock: false);
            SpawnRock(group.transform, "SouthManorRock_3", new Vector3(62.02f, -0.02f, 25.95f), 162f, new Vector3(0.20f, 0.17f, 0.19f), paleRockMat, lightLayer, noLightLayer, useMidRock: true);

            // South Hedgerow base accents (between bench and birdbath)
            SpawnRock(group.transform, "SouthHedgeRock_1", new Vector3(64.85f, -0.02f, 21.18f), 64f, new Vector3(0.24f, 0.19f, 0.20f), mossRockMat, lightLayer, noLightLayer, useMidRock: true);
            SpawnRock(group.transform, "SouthHedgeRock_2", new Vector3(65.22f, 0.00f, 21.24f), 210f, new Vector3(1.7f, 1.3f, 1.5f), paleRockMat, lightLayer, noLightLayer, useMidRock: false);

            // SE corner near balustrade & Pergola exit right cheek
            SpawnRock(group.transform, "SouthEastRock_1", new Vector3(70.82f, -0.02f, 22.45f), 240f, new Vector3(0.25f, 0.22f, 0.22f), mossRockMat, lightLayer, noLightLayer, useMidRock: true);
            SpawnRock(group.transform, "SouthEastRock_2", new Vector3(70.92f, 0.00f, 22.92f), 32f, new Vector3(1.8f, 1.4f, 1.6f), paleRockMat, lightLayer, noLightLayer, useMidRock: false);

            // Outer South Hedge Maze Corner Touches (hugging outer corners strictly outside Z=27.2..86.7)
            SpawnRock(group.transform, "MazeCornerRock_SW", new Vector3(61.98f, 0.00f, 26.86f), 40f, new Vector3(2.0f, 1.5f, 1.9f), mossRockMat, lightLayer, noLightLayer, useMidRock: false);
            SpawnRock(group.transform, "MazeCornerRock_SE", new Vector3(70.98f, 0.00f, 26.86f), 130f, new Vector3(1.9f, 1.4f, 1.8f), paleRockMat, lightLayer, noLightLayer, useMidRock: false);

            // --- B. North Lawn Stump Vignette & Natural Rock Blending (strictly SW of NE cliff diagonal!) ---
            Vector3 stumpPos = new Vector3(64.65f, 0.00f, 89.65f);
            var stumpMesh = GetSharedMesh("Cut Tree Trunk");
            if (stumpMesh != null)
            {
                float stumpY = -stumpMesh.bounds.min.y;
                var stumpGo = SpawnVanillaProp("NorthLawn_Stump", stumpMesh, GetOrGenerateOutlineMesh(stumpMesh, 0.008f),
                    group.transform, stumpPos + new Vector3(0f, stumpY, 0f), 35f, Vector3.one,
                    barkMat, lightLayer, noLightLayer, castShadows: true);
                var col = stumpGo.AddComponent<CapsuleCollider>();
                col.center = new Vector3(0f, 0.29f, 0f);
                col.radius = 0.29f;
                col.height = 0.60f;
            }

            // Weathered Cube Pot beside the North Lawn stump (holds dark mossy soil & the one-time Allowance Token inside!)
            var (cubePotMesh, cubePotOut) = GetRoomVanillaMesh("Cloister", "Cube Pot");
            if (cubePotMesh == null) cubePotMesh = GetSharedMesh("Cube Pot");
            if (cubePotMesh != null)
            {
                const float potScale = 0.85f;
                float cy = -cubePotMesh.bounds.min.y * potScale;
                var potGo = SpawnVanillaProp("NorthLawn_CubePot", cubePotMesh, cubePotOut ?? GetOrGenerateOutlineMesh(cubePotMesh, 0.008f),
                    group.transform, new Vector3(63.82f, cy, 89.88f), 14f, Vector3.one * potScale,
                    stoneMat, lightLayer, noLightLayer, castShadows: true);

                // Solid walk-blocking collider covering the lower body (below the recessed basin floor so raycasts into the pot hit the Allowance Token!)
                var col = potGo.AddComponent<BoxCollider>();
                col.center = new Vector3(0f, 0.26f, 0f);
                col.size = new Vector3(0.64f, 0.50f, 0.64f);

                // Dark garden soil bed recessed ~7.5cm below the stone rim inside the square vase
                var soilMat = GetOrCreateBequestMat("GardenSoil", new Color(0.16f, 0.14f, 0.12f, 1f), spec: 0.0f, dirt: 0.30f, hashes: 0.14f);
                var soilGo = new GameObject("NorthLawn_CubePotSoil");
                soilGo.transform.SetParent(potGo.transform, false);
                soilGo.transform.localPosition = new Vector3(0f, 0.540f, 0f);
                soilGo.transform.localRotation = Quaternion.identity;
                soilGo.transform.localScale = Vector3.one;
                if (lightLayer >= 0) soilGo.layer = lightLayer;
                soilGo.AddComponent<MeshFilter>().sharedMesh = GetOrCreateSoilSlabMesh();
                var smr = soilGo.AddComponent<MeshRenderer>();
                smr.sharedMaterial = soilMat;
                smr.shadowCastingMode = ShadowCastingMode.Off;
                smr.receiveShadows = true;
            }

            // Natural mossy rock clusters framing the North Lawn transition into the Power-Hammer cliff & NE cove
            SpawnRock(group.transform, "NorthRock_StumpE", new Vector3(65.38f, -0.02f, 89.82f), 78f, new Vector3(0.30f, 0.23f, 0.26f), mossRockMat, lightLayer, noLightLayer, useMidRock: true);
            SpawnRock(group.transform, "NorthRock_StumpS", new Vector3(64.92f, 0.00f, 89.22f), 192f, new Vector3(2.0f, 1.4f, 1.8f), paleRockMat, lightLayer, noLightLayer, useMidRock: false);
            SpawnRock(group.transform, "NorthRock_WManor", new Vector3(61.96f, -0.02f, 88.35f), 18f, new Vector3(0.26f, 0.22f, 0.24f), mossRockMat, lightLayer, noLightLayer, useMidRock: true);
            SpawnRock(group.transform, "NorthRock_WManor2", new Vector3(62.12f, 0.00f, 88.85f), 94f, new Vector3(1.8f, 1.3f, 1.6f), paleRockMat, lightLayer, noLightLayer, useMidRock: false);
            SpawnRock(group.transform, "NorthRock_NEEdge", new Vector3(67.55f, -0.03f, 89.85f), 225f, new Vector3(0.32f, 0.24f, 0.28f), paleRockMat, lightLayer, noLightLayer, useMidRock: true);

            // --- C. Stone Arbor Sanctuary Asymmetric North Urn (Sentinel Bird perch at Y=1.275m;
            //        South flank uses organic Secret Garden Leaves E + Pot A + Vines from vanilla botanical pack!) ---
            var vaseMesh = GetSharedMesh("Stone Vase");
            if (vaseMesh != null)
            {
                var vaseOut = GetOrGenerateOutlineMesh(vaseMesh, 0.008f);
                const float urnScale = 1.02f;
                float urnY = 0.74f - vaseMesh.bounds.min.y * urnScale;
                var arborUrnGo = SpawnVanillaProp("ArborUrn_N", vaseMesh, vaseOut, group.transform,
                    new Vector3(72.32f, urnY, 48.16f), 195f, Vector3.one * urnScale, stoneMat, lightLayer, noLightLayer, castShadows: true);
                var arborUrnCol = arborUrnGo.AddComponent<CapsuleCollider>();
                arborUrnCol.center = new Vector3(0f, 0.70f, 0f);
                arborUrnCol.radius = 0.22f;
                arborUrnCol.height = 1.40f;
            }

            // --- D. Subtle Interior Maze Hedge-Base Accents (strictly open-grass clearings, zero flower conflict!) ---
            var terraMat = GetOrCreateBequestMat("MutedTerracotta", new Color(0.46f, 0.28f, 0.22f, 1f), spec: 0.0f, dirt: 0.24f, hashes: 0.10f);
            var (potMesh, potOut) = GetRoomVanillaMesh("Conservatory", "Pot A");
            if (potMesh == null) potMesh = GetSharedMesh("Pot A");

            // Cell (0, 5) open-grass clearing (W wall inner face X=62.28): tiny mossy cobble + weathered pot
            SpawnRock(group.transform, "MazeInteriorRock_0_5", new Vector3(62.46f, 0.00f, 46.96f), 58f, new Vector3(1.5f, 1.1f, 1.4f), mossRockMat, lightLayer, noLightLayer, useMidRock: false);
            if (potMesh != null)
            {
                float py = -potMesh.bounds.min.y * 0.88f;
                SpawnVanillaProp("MazeInteriorPot_0_5", potMesh, potOut ?? GetOrGenerateOutlineMesh(potMesh, 0.007f),
                    group.transform, new Vector3(62.46f, py, 46.46f), 26f, Vector3.one * 0.88f, terraMat, lightLayer, noLightLayer, castShadows: true);
            }

            // Cell (2, 8) open-grass clearing (E wall inner face X=67.32): pair of low mossy cobbles hugging hedge base
            SpawnRock(group.transform, "MazeInteriorRock_2_8a", new Vector3(67.14f, 0.00f, 57.58f), 112f, new Vector3(1.6f, 1.2f, 1.5f), mossRockMat, lightLayer, noLightLayer, useMidRock: false);
            SpawnRock(group.transform, "MazeInteriorRock_2_8b", new Vector3(67.18f, 0.00f, 57.24f), 214f, new Vector3(1.3f, 0.9f, 1.2f), paleRockMat, lightLayer, noLightLayer, useMidRock: false);

            // Cell (4, 10) open-grass sheltered NE corner (N face Z=65.52, E face X=70.92): weathered pot + cobble
            SpawnRock(group.transform, "MazeInteriorRock_4_10", new Vector3(70.42f, 0.00f, 65.34f), 34f, new Vector3(1.5f, 1.1f, 1.4f), paleRockMat, lightLayer, noLightLayer, useMidRock: false);
            if (potMesh != null)
            {
                float py = -potMesh.bounds.min.y * 0.85f;
                SpawnVanillaProp("MazeInteriorPot_4_10", potMesh, potOut ?? GetOrGenerateOutlineMesh(potMesh, 0.007f),
                    group.transform, new Vector3(70.68f, py, 65.24f), -42f, Vector3.one * 0.85f, terraMat, lightLayer, noLightLayer, castShadows: true);
            }
        }

        // =====================================================================
        // 5. Real Vanilla Animated Songbirds (Cloned from /BIRDS MANAGER -> BirdAnimator v2)
        // =====================================================================
        private static GameObject FindVanillaAnimatedBirdTemplate()
        {
            var mgr = GameBridge.FindSceneObject("/BIRDS MANAGER");
            if (mgr == null) return null;

            // O(depth) Transform.Find works even when Bird_01 / Front Drive Birds children are inactive!
            string[] candidatePaths =
            {
                "Bird_01/Bird Blue",
                "Bird_02/Bird Blue",
                "Bird_03/Bird Blue",
                "Front Drive Birds/3/Bird Blue",
                "Campsite Birds/1/Bird Blue"
            };
            for (int i = 0; i < candidatePaths.Length; i++)
            {
                var tf = mgr.transform.Find(candidatePaths[i]);
                if (tf != null) return tf.gameObject;
            }
            return null;
        }

        private void BuildWildlife(Transform parent, int lightLayer, int noLightLayer)
        {
            var group = new GameObject("Garden_Wildlife");
            group.SetActive(false);
            group.transform.SetParent(parent, false);

            var birdTemplate = FindVanillaAnimatedBirdTemplate();
            if (birdTemplate == null)
            {
                ExpansionCore.Log.Warning("[EastGardenAmbiance] Could not find /BIRDS MANAGER animated bird template; skipping wildlife.");
                _birds = Array.Empty<BirdAgent>();
                return;
            }

            var list = new List<BirdAgent>(9);

            // 9 live rigged vanilla Mt. Holly birds (BirdAnimator v2 skeletal preening, head-shakes, look-downs,
            // wing-flaps & real skeletal TAKE OFF -> FLYING LOOP animations, ZERO wooden figurine pedestals!).
            // Note: Raised +20% visual hedge tops are Y=2.66m on South/North arch facades and Y=2.58m on interior runs.
            // Birdbath rim at scale 0.92 sits at r=0.455m, Y=1.15m.
            var specs = new (string Name, Vector3 Pos, float Yaw, float Scale, bool Startle, float StartleR, bool Sentinel, string Clip)[]
            {
                // #1 Birdbath east rim (startle-enabled!)
                ("Songbird_Birdbath",   new Vector3(65.67f, 1.152f, 23.22f), -108f, 1.00f, true,  2.55f, false, FlyAwayClips[0]),
                // #2 South Maze Arch Facade near S1 (startle-enabled!)
                ("Songbird_SouthArchW", new Vector3(63.84f, 2.660f, 27.18f),  162f, 1.05f, true,  2.85f, false, FlyAwayClips[1]),
                // #3 South Maze Arch Facade near S3
                ("Songbird_SouthArchE", new Vector3(69.36f, 2.660f, 27.18f), -150f, 1.02f, false, 0f,    false, FlyAwayClips[3]),
                // #4 South Hedgerow Center Stone Pier Topiary Ball
                ("Songbird_SouthPier",  new Vector3(63.45f, 2.430f, 20.39f),   18f, 1.02f, false, 0f,    false, FlyAwayClips[3]),
                // #5 Interior Maze Hedge Crest (South-Mid, solid WallV c1|c2 r=5 at X=65.70, Z=44.70..48.20; top Y≈2.58m)
                ("Songbird_MazeMidS",   new Vector3(65.70f, 2.582f, 46.45f),   78f, 1.04f, false, 0f,    false, FlyAwayClips[3]),
                // #6 Interior Maze Hedge Crest (North-Mid, solid WallH c=3 r10|r11 at X=68.40, Z=65.70; top Y≈2.58m)
                ("Songbird_MazeMidN",   new Vector3(68.40f, 2.572f, 65.70f),  175f, 1.04f, false, 0f,    false, FlyAwayClips[3]),
                // #7 North Lawn Weathered Stump (seated flush on the cut wood top at Y=0.525m, startle-enabled!)
                ("Songbird_NorthStump", new Vector3(64.65f, 0.525f, 89.65f),  158f, 1.00f, true,  2.75f, false, FlyAwayClips[2]),
                // #8 North Maze Arch Facade near N2
                ("Songbird_NorthArch",  new Vector3(67.42f, 2.660f, 86.70f),   22f, 1.05f, false, 0f,    false, FlyAwayClips[3]),
                // #9 Watchful Stone Arbor Urn Bird facing Exit ST & Man Statue B (calm sentinel, never startles!)
                ("Songbird_ArborUrn",   new Vector3(72.18f, 1.275f, 48.02f), -128f, 1.05f, false, 0f,    true,  null),
            };

            for (int i = 0; i < specs.Length; i++)
            {
                var s = specs[i];
                var clone = Object.Instantiate(birdTemplate, group.transform, false);
                clone.name = s.Name;

                // Strip ALL vanilla PlayMakerFSMs, custom MonoBehaviours, AudioSources, Colliders,
                // and the vanilla Distance Sphere trigger so cloned birds NEVER run FrontDrive/Campsite scripts!
                var distSphere = clone.transform.Find("Distance Sphere");
                if (distSphere != null) Object.DestroyImmediate(distSphere.gameObject);

                var mbs = clone.GetComponentsInChildren<MonoBehaviour>(true);
                for (int j = 0; j < mbs.Length; j++)
                    Object.DestroyImmediate(mbs[j]);

                var cols = clone.GetComponentsInChildren<Collider>(true);
                for (int j = 0; j < cols.Length; j++)
                    Object.DestroyImmediate(cols[j]);

                var auds = clone.GetComponentsInChildren<AudioSource>(true);
                for (int j = 0; j < auds.Length; j++)
                    Object.DestroyImmediate(auds[j]);

                clone.transform.position = s.Pos;
                clone.transform.rotation = Quaternion.Euler(0f, s.Yaw, 0f);
                clone.transform.localScale = Vector3.one * s.Scale;
                clone.SetActive(true);

                var anim = clone.GetComponent<Animator>();

                list.Add(new BirdAgent
                {
                    Root = clone.transform,
                    Animator = anim,
                    PerchPos = s.Pos,
                    BaseYaw = s.Yaw,
                    Scale = s.Scale,
                    CanStartle = s.Startle,
                    StartleRadiusSq = s.StartleR * s.StartleR,
                    IsSentinel = s.Sentinel,
                    FlyClipName = s.Clip,
                    State = BirdState.Perched,
                    Phase = i * 1.37f,
                    NextActionAt = Time.time + 2.2f + i * 0.65f,
                    FlightBankSign = (i % 2 == 0) ? 1f : -1f
                });
            }

            group.SetActive(true);
            for (int i = 0; i < list.Count; i++)
            {
                var anim = list[i].Animator;
                if (anim != null)
                {
                    anim.enabled = true;
                    anim.applyRootMotion = false;
                    anim.cullingMode = AnimatorCullingMode.CullUpdateTransforms;
                    anim.speed = 0.90f + (i % 5) * 0.045f;
                    anim.SetBool(AnimIsFlying, false);
                    anim.SetInteger(AnimAction, PerchedActions[i % PerchedActions.Length]);
                    anim.Play("BIRD idle", 0, (i * 0.19f) % 1.0f);
                }
            }

            _birds = list.ToArray();
        }

        private void TickBirds(Vector3 playerPos, float dt, float now)
        {
            if (dt <= 0f || dt > 0.25f) return;

            for (int i = 0; i < _birds.Length; i++)
            {
                var b = _birds[i];
                if (b == null || b.Root == null) continue;

                if (b.State == BirdState.Perched)
                {
                    // Gentle startle check for designated lawn/rim songbirds
                    if (b.CanStartle)
                    {
                        float dx = playerPos.x - b.PerchPos.x;
                        float dy = (playerPos.y + 1.1f) - b.PerchPos.y;
                        float dz = playerPos.z - b.PerchPos.z;
                        float dSq = dx * dx + dy * dy + dz * dz;
                        if (dSq < b.StartleRadiusSq)
                        {
                            StartleBird(b, playerPos);
                            continue;
                        }
                    }

                    // Let BirdAnimator v2 drive 100% of natural skeletal preening, head-shakes, look-downs & hops!
                    // Zero synthetic root wobble/tilting!
                    if (b.Animator != null && now >= b.NextActionAt)
                    {
                        float h = Mathf.Abs(Mathf.Sin(now * 2.31f + b.Phase * 7.13f));
                        int actionIdx = (int)(h * PerchedActions.Length) % PerchedActions.Length;
                        // Keep sentinel birds slightly calmer (mostly idle/look-down/preen rather than hopping)
                        int actionCode = b.IsSentinel && PerchedActions[actionIdx] == 6 ? 3 : PerchedActions[actionIdx];
                        b.Animator.SetInteger(AnimAction, actionCode);
                        b.NextActionAt = now + (b.IsSentinel ? 4.2f : 2.8f) + Mathf.Abs(Mathf.Cos(now * 1.7f + b.Phase)) * 3.4f;
                    }
                }
                else if (b.State == BirdState.FlyingAway)
                {
                    b.StateTimer += dt;
                    float t = b.StateTimer;

                    // Brief 0.22s skeletal TAKE OFF crouch/launch before accelerating smoothly along the flight arc
                    float moveT = Mathf.Max(0f, t - 0.18f);
                    Vector3 horiz = b.FlightDir * (5.2f * moveT);
                    float climb = 2.4f * moveT + 0.55f * moveT * moveT;
                    float curve = Mathf.Sin(moveT * 0.85f) * 1.1f * b.FlightBankSign;
                    Vector3 side = new Vector3(-b.FlightDir.z, 0f, b.FlightDir.x);

                    Vector3 nextPos = b.PerchPos + horiz + side * curve + new Vector3(0f, climb, 0f);
                    Vector3 vel = nextPos - b.Root.position;
                    b.Root.position = nextPos;

                    if (vel.sqrMagnitude > 1e-6f)
                    {
                        Quaternion targetRot = Quaternion.LookRotation(vel.normalized, Vector3.up) * Quaternion.Euler(0f, 0f, b.FlightBankSign * 14f);
                        b.Root.rotation = Quaternion.Slerp(b.Root.rotation, targetRot, Mathf.Min(1f, dt * 8.0f));
                    }

                    // Shrink gracefully past 2.8s as the bird vanishes over the distant cypress treeline
                    if (t > 2.8f)
                    {
                        float fade = Mathf.Clamp01(1f - (t - 2.8f) / 0.8f);
                        b.Root.localScale = Vector3.one * (b.Scale * fade);
                    }

                    if (t >= 3.6f)
                    {
                        b.State = BirdState.Gone;
                        b.StateTimer = 0f;
                        if (b.Animator != null) b.Animator.SetBool(AnimIsFlying, false);
                        b.Root.gameObject.SetActive(false);
                    }
                }
                else // BirdState.Gone — quietly return once the player has wandered well away!
                {
                    b.StateTimer += dt;
                    if (b.StateTimer >= 24.0f)
                    {
                        float dx = playerPos.x - b.PerchPos.x;
                        float dz = playerPos.z - b.PerchPos.z;
                        if (dx * dx + dz * dz > 16.0f * 16.0f)
                        {
                            b.State = BirdState.Perched;
                            b.StateTimer = 0f;
                            b.Root.position = b.PerchPos;
                            b.Root.rotation = Quaternion.Euler(0f, b.BaseYaw, 0f);
                            b.Root.localScale = Vector3.one * b.Scale;
                            b.Root.gameObject.SetActive(true);
                            if (b.Animator != null)
                            {
                                b.Animator.SetBool(AnimIsFlying, false);
                                b.Animator.SetInteger(AnimAction, 0);
                                b.Animator.Play("BIRD idle", 0, 0f);
                            }
                        }
                    }
                }
            }
        }

        private static void StartleBird(BirdAgent b, Vector3 playerPos)
        {
            b.State = BirdState.FlyingAway;
            b.StateTimer = 0f;

            Vector3 away = new Vector3(b.PerchPos.x - playerPos.x, 0f, b.PerchPos.z - playerPos.z);
            if (away.sqrMagnitude < 0.01f) away = new Vector3(0.7f, 0f, 0.7f);
            // Bias gently eastward over the balustrade/treeline rather than straight into the Manor stone wall!
            away = (away.normalized + new Vector3(0.45f, 0f, 0.15f)).normalized;
            b.FlightDir = away;

            if (b.Animator != null)
                b.Animator.SetBool(AnimIsFlying, true);

            string clip = !string.IsNullOrEmpty(b.FlyClipName) ? b.FlyClipName : "Wing Flutter";
            ExpansionAudioService.PlayOneShot3D(clip, b.PerchPos, volume: 0.28f, pitch: 1.0f, maxDist: 16.0f, bus: MixerBus.ExteriorAmbience);
        }

        // =====================================================================
        // 6. North Lawn Square Vase One-Time Base-Game Allowance Token
        // =====================================================================
        private void CacheGlobalManagerFsm()
        {
            if (_cachedGlobalManagerFsm != null) return;
            var gmGo = GameObject.Find("/Global Manager");
            if (gmGo == null) return;
            var fsms = gmGo.GetComponents<PlayMakerFSM>();
            for (int i = 0; i < fsms.Length; i++)
            {
                if (fsms[i] != null && string.Equals(fsms[i].FsmName, "FSM", StringComparison.Ordinal))
                {
                    _cachedGlobalManagerFsm = fsms[i];
                    return;
                }
            }
            if (fsms.Length > 0) _cachedGlobalManagerFsm = fsms[0];
        }

        private void BuildBackOfMazeAllowanceAlcove(Transform parent, int lightLayer, int noLightLayer)
        {
            // One-time permanent base-game Allowance Token tucked inside NorthLawn_CubePot behind the maze —
            // once claimed on this save slot, never respawns on future days!
            ExpansionSaveState.SyncForCurrentSlot();
            if (ExpansionSaveState.Current.EastGardenAllowanceTokenClaimed)
                return;

            var eh = ExpansionSceneCache.GetEntranceHall();
            var tokenTemplateTf = eh != null ? eh.transform.Find("MJ Box_1/MORA JAI BOX/TOKEN SPAWN/ALLOWANCE TOKEN") : null;
            if (tokenTemplateTf == null)
            {
                ExpansionCore.Log.Warning("[EastGardenAmbiance] Could not locate vanilla Entrance Hall ALLOWANCE TOKEN template.");
                return;
            }

            // World soil surface inside NorthLawn_CubePot (local y=0.540 at scale 0.85 with min.y≈0.0085 -> world Y≈0.452m)
            float soilTopY = 0.452f;
            var potTf = parent.Find("Garden_RocksTuftsVines/NorthLawn_CubePot/NorthLawn_CubePotSoil");
            if (potTf != null)
                soilTopY = potTf.position.y;

            Vector3 tokenSeat = new Vector3(63.84f, soilTopY + 0.01f, 89.87f);

            var clone = Object.Instantiate(tokenTemplateTf.gameObject, parent, false);
            clone.name = "CotR_EastGarden_AllowanceToken";
            clone.transform.position = tokenSeat;
            clone.transform.rotation = Quaternion.identity;
            clone.transform.localScale = Vector3.one;

            // Strip vanilla Entrance Hall Mora Jai FSMs & colliders so our pickup handler drives the canonical
            // /Global Manager "Allowance Token Pickup" event + ExpansionSaveState persistence cleanly!
            var fsms = clone.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++)
                Object.DestroyImmediate(fsms[i]);

            var oldCols = clone.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < oldCols.Length; i++)
                Object.DestroyImmediate(oldCols[i]);

            // Ensure visual coin lies flat face-up inside the square stone vase (local -Z is engraved obverse -> Euler(+90, yaw, 0) points -Z straight up)
            var coinTf = clone.transform.Find("Allowance Token");
            if (coinTf != null)
            {
                coinTf.localPosition = Vector3.zero;
                coinTf.localRotation = Quaternion.Euler(90f, 38f, 0f);
                coinTf.localScale = Vector3.one * 0.012f;
                coinTf.gameObject.SetActive(true);
            }

            clone.SetActive(true);

            // Seat coin mathematically flush atop the recessed soil bed inside the Cube Pot using live renderer bounds
            var coinMr = coinTf != null ? coinTf.GetComponent<MeshRenderer>() : clone.GetComponentInChildren<MeshRenderer>(true);
            if (coinMr != null)
            {
                coinMr.enabled = true;
                float minY = coinMr.bounds.min.y;
                float deltaY = (soilTopY + 0.002f) - minY;
                clone.transform.position += new Vector3(0f, deltaY, 0f);
            }

            // Generous raycast hitbox filling the open upper basin of the square vase (never occluded by pot's lower BoxCollider)
            var box = clone.AddComponent<BoxCollider>();
            box.isTrigger = false;
            box.center = new Vector3(0f, 0.055f, 0f);
            box.size = new Vector3(0.34f, 0.16f, 0.34f);

            _allowanceTokenGo = clone;
            _allowanceTokenCol = box;
            BluePrinceFramework.Interaction.WorldInteractionService.Instance.Register(
                new BluePrinceFramework.Interaction.DelegateWorldInteractable(
                    box,
                    maxDistance: 3.6f,
                    onClick: ClaimAllowanceToken,
                    canInteract: () => _root != null && _root.activeInHierarchy && !ExteriorVisibilityCoordinator.IsInsideEastSecretGarden,
                    allowKeyE: true));
        }

        private void ClaimAllowanceToken()
        {
            if (_allowanceTokenGo == null || !_allowanceTokenGo.activeSelf) return;

            BluePrinceFramework.Interaction.WorldInteractionService.Instance.Unregister(_allowanceTokenCol);
            _allowanceTokenGo.SetActive(false);
            Object.Destroy(_allowanceTokenGo);
            _allowanceTokenGo = null;
            _allowanceTokenCol = null;

            // Persist per-save-slot flag so this East Garden token never spawns again on future days
            ExpansionSaveState.SyncForCurrentSlot();
            ExpansionSaveState.Current.EastGardenAllowanceTokenClaimed = true;
            ExpansionSaveState.Save();

            // Immediately pause FPS movement before /Global Manager's 0.5s delayed Freeze + You Found Allowance Token UI
            var playerGo = ExpansionSceneCache.GetPlayerObject();
            if (playerGo != null)
            {
                var pFsms = playerGo.GetComponents<PlayMakerFSM>();
                for (int i = 0; i < pFsms.Length; i++)
                {
                    if (pFsms[i] != null && pFsms[i].Fsm.HasEvent("QuickFreeze"))
                        pFsms[i].SendEvent("QuickFreeze");
                }
            }

            // Trigger vanilla /Global Manager State 9 -> permanently adds +2 allowance on /Global Persitent Manager
            // and opens the native 3D spinning /UI OVERLAY CAM/You Found Text/You Found Allowance Token showcase!
            CacheGlobalManagerFsm();
            if (_cachedGlobalManagerFsm != null)
            {
                _cachedGlobalManagerFsm.SendEvent("Allowance Token Pickup");
                ExpansionCore.DebugInfo("[EastGardenAmbiance] Claimed back-of-maze Allowance Token (+2 permanent allowance via /Global Manager).");
            }
            else
            {
                ExpansionCore.Log.Warning("[EastGardenAmbiance] /Global Manager FSM unavailable during Allowance Token claim.");
            }
        }

        // =====================================================================
        // 7. Restrained Dusk Motes & Distant Birdsong Layer
        // =====================================================================
        private static void BuildDuskMotesAndBirdsong(Transform parent)
        {
            var group = new GameObject("Garden_Atmosphere");
            group.transform.SetParent(parent, false);

            // Quiet distant exterior birdsong anchored on the South & North lawns (softens naturally inside tall hedges)
            var birdsClip = ExpansionAudioService.GetClip("Big Space Birds");
            if (birdsClip != null)
            {
                AddAmbientLoop(group.transform, "SouthLawn_Birdsong", birdsClip, new Vector3(65.8f, 2.6f, 23.8f), volume: 0.085f, minDist: 5.5f, maxDist: 24.0f, pitch: 1.00f, startOffsetSec: 0f);
                AddAmbientLoop(group.transform, "NorthLawn_Birdsong", birdsClip, new Vector3(65.8f, 2.6f, 89.2f), volume: 0.080f, minDist: 5.5f, maxDist: 22.0f, pitch: 0.96f, startOffsetSec: 11.3f);
            }
        }

        private static void AddAmbientLoop(Transform parent, string name, AudioClip clip, Vector3 worldPos, float volume, float minDist, float maxDist, float pitch, float startOffsetSec = 0f)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = worldPos;
            var src = go.AddComponent<AudioSource>();
            src.clip = clip;
            src.loop = true;
            src.playOnAwake = false;
            src.spatialBlend = 1.0f;
            ExpansionAudioService.ApplyZeroTail3DRolloff(src, minDist, maxDist);
            src.volume = volume;
            src.pitch = pitch;
            ExpansionAudioService.BindMixerGroup(src, MixerBus.ExteriorAmbience);
            ExpansionAudioService.RegisterProximity3DLoop(src, maxDist, startOffsetSec);
        }

        // =====================================================================
        // Helpers: Spawning, Rock/Tuft Factories, Materials & Outline Generation
        // =====================================================================
        private void SpawnRock(Transform parent, string name, Vector3 pos, float yaw, Vector3 scale, Material mat, int lightLayer, int noLightLayer, bool useMidRock)
        {
            var mesh = useMidRock ? GetSharedMesh("DAVI Rock C") : GetSharedMesh("Rock 1.006");
            if (mesh == null) return;
            float yAdj = -mesh.bounds.min.y * scale.y;
            float thickness = useMidRock ? 0.016f : 0.004f;
            SpawnVanillaProp(name, mesh, GetOrGenerateOutlineMesh(mesh, thickness),
                parent, new Vector3(pos.x, pos.y + yAdj, pos.z), yaw, scale, mat, lightLayer, noLightLayer, castShadows: useMidRock);
        }

        private static GameObject SpawnVanillaProp(
            string name, Mesh mainMesh, Mesh outMesh, Transform parent,
            Vector3 localPos, float yawDeg, Vector3 scale, Material mat,
            int lightLayer, int noLightLayer, bool castShadows)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = Quaternion.Euler(0f, yawDeg, 0f);
            go.transform.localScale = scale;
            if (lightLayer >= 0) go.layer = lightLayer;

            go.AddComponent<MeshFilter>().sharedMesh = mainMesh;
            var mr = go.AddComponent<MeshRenderer>();
            int subCount = Mathf.Max(1, mainMesh.subMeshCount);
            if (subCount == 1)
            {
                mr.sharedMaterial = mat;
            }
            else
            {
                var mats = new Material[subCount];
                for (int i = 0; i < subCount; i++) mats[i] = mat;
                mr.sharedMaterials = mats;
            }
            mr.shadowCastingMode = castShadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
            mr.receiveShadows = true;

            if (outMesh != null && _cachedOutlineMat != null)
            {
                var ogo = new GameObject("OUT_" + name);
                ogo.transform.SetParent(go.transform, false);
                ogo.transform.localPosition = Vector3.zero;
                ogo.transform.localRotation = Quaternion.identity;
                ogo.transform.localScale = Vector3.one;
                if (noLightLayer >= 0) ogo.layer = noLightLayer;
                ogo.AddComponent<MeshFilter>().sharedMesh = outMesh;
                var omr = ogo.AddComponent<MeshRenderer>();
                omr.sharedMaterial = _cachedOutlineMat;
                omr.shadowCastingMode = ShadowCastingMode.Off;
                omr.receiveShadows = false;
            }

            return go;
        }

        private static void EnsureSharedMaterialsAndMeshes()
        {
            if (_cachedMasterMat == null || _cachedOutlineMat == null)
            {
                var mats = Resources.FindObjectsOfTypeAll<Material>();
                for (int i = 0; i < mats.Length; i++)
                {
                    var m = mats[i];
                    if (m == null) continue;
                    if (_cachedMasterMat == null && string.Equals(m.name, "Bequest__MasterMaterial", StringComparison.Ordinal))
                        _cachedMasterMat = m;
                    else if (_cachedOutlineMat == null && string.Equals(m.name, "Outline", StringComparison.Ordinal))
                        _cachedOutlineMat = m;
                    if (_cachedMasterMat != null && _cachedOutlineMat != null) break;
                }
            }

            if (!_sharedMeshesScanned)
            {
                _sharedMeshesScanned = true;
                var all = Resources.FindObjectsOfTypeAll<Mesh>();
                for (int i = 0; i < all.Length; i++)
                {
                    var m = all[i];
                    if (m == null || string.IsNullOrEmpty(m.name)) continue;
                    // Prefer readable copies when multiple meshes share a name (e.g. Pot A)
                    if (!_sharedMeshes.TryGetValue(m.name, out var existing) || (m.isReadable && !existing.isReadable))
                        _sharedMeshes[m.name] = m;
                }
            }
        }

        private static Mesh GetSharedMesh(string meshName)
        {
            return _sharedMeshes.TryGetValue(meshName, out var m) && m != null ? m : null;
        }

        private static (Mesh Main, Mesh Outline) GetRoomVanillaMesh(string roomName, string meshName)
        {
            string key = roomName + "|" + meshName;
            if (_roomMeshCache.TryGetValue(key, out var cached) && cached.Main != null)
                return cached;

            var enginesGo = ExpansionSceneCache.GetRoomEngines();
            if (enginesGo == null) return (null, null);

            var loaded = GameBridge.LoadVanillaMesh(enginesGo.transform, roomName, meshName);
            if (loaded.Main != null)
                _roomMeshCache[key] = loaded;
            return loaded;
        }

        private static Material GetOrCreateBequestMat(string key, Color tint, float spec, float dirt, float hashes)
        {
            if (_matCache.TryGetValue(key, out var cached) && cached != null)
                return cached;

            var mat = new Material(_cachedMasterMat)
            {
                name = "CotR_EastAmbiance_" + key,
                hideFlags = HideFlags.DontUnloadUnusedAsset,
                enableInstancing = true
            };

            // Bind hand-painted 512x512 exterior textures instead of flat 4x4 swatches, and ALWAYS force
            // _OpacityHashes = 0f & _RampOffset = 0f to prevent Hatches_Atlas decal bleed or white blowout!
            var paintedTex = ResolvePaintedPropTex(key, out Color texTint);
            if (paintedTex != null)
            {
                if (mat.HasProperty("_ColorTex")) mat.SetTexture("_ColorTex", paintedTex);
                if (mat.HasProperty("_Color")) mat.SetColor("_Color", texTint);
            }
            else
            {
                var tex = GetOrCreateSolidTex(tint);
                if (mat.HasProperty("_ColorTex")) mat.SetTexture("_ColorTex", tex);
                if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);
            }

            if (mat.HasProperty("_RampOffset")) mat.SetFloat("_RampOffset", 0f);
            if (mat.HasProperty("_SpecularOpacity")) mat.SetFloat("_SpecularOpacity", Mathf.Min(spec, 0.24f));
            if (mat.HasProperty("_OpacityDirt")) mat.SetFloat("_OpacityDirt", Mathf.Min(dirt, 0.22f));
            if (mat.HasProperty("_OpacityHashes")) mat.SetFloat("_OpacityHashes", 0f);

            _matCache[key] = mat;
            return mat;
        }

        private static Texture2D ResolvePaintedPropTex(string key, out Color tint)
        {
            tint = Color.white;
            string file = null;
            if (string.Equals(key, "WeatheredLimestone", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(key, "BenchStone", StringComparison.OrdinalIgnoreCase))
            {
                file = "eg_tex_limestone_trim.png";
                tint = new Color(0.76f, 0.80f, 0.86f, 1f);
            }
            else if (string.Equals(key, "FlagstoneSlateA", StringComparison.OrdinalIgnoreCase))
            {
                file = "eg_tex_flagstone_slate.png";
                tint = new Color(0.76f, 0.81f, 0.88f, 1f);
            }
            else if (string.Equals(key, "FlagstoneSlateB", StringComparison.OrdinalIgnoreCase))
            {
                file = "eg_tex_flagstone_slate.png";
                tint = new Color(0.62f, 0.68f, 0.76f, 1f);
            }
            else if (string.Equals(key, "FlagstoneSlateC", StringComparison.OrdinalIgnoreCase))
            {
                file = "eg_tex_flagstone_slate.png";
                tint = new Color(0.52f, 0.60f, 0.66f, 1f);
            }
            else if (string.Equals(key, "MossyRock", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(key, "SlatePebble", StringComparison.OrdinalIgnoreCase))
            {
                file = "eg_tex_flagstone_slate.png";
                tint = string.Equals(key, "MossyRock", StringComparison.OrdinalIgnoreCase)
                    ? new Color(0.58f, 0.66f, 0.64f, 1f)
                    : new Color(0.70f, 0.74f, 0.80f, 1f);
            }
            else if (string.Equals(key, "WeatheredStump", StringComparison.OrdinalIgnoreCase))
            {
                file = "eg_tex_briar_bark.png";
                tint = new Color(0.84f, 0.78f, 0.70f, 1f);
            }
            else if (string.Equals(key, "MutedTerracotta", StringComparison.OrdinalIgnoreCase))
            {
                file = "eg_tex_terracotta.png";
                tint = new Color(0.86f, 0.76f, 0.68f, 1f);
            }
            else if (string.Equals(key, "GardenIron", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(key, "ShearSteel", StringComparison.OrdinalIgnoreCase))
            {
                file = "eg_tex_wrought_iron.png";
                tint = new Color(0.82f, 0.86f, 0.90f, 1f);
            }

            if (file == null) return null;
            return GetOrLoadPropTex(file);
        }

        private static Texture2D GetOrLoadPropTex(string fileName) =>
            BluePrinceFramework.Assets.EmbeddedAssetLoader.LoadTexture(
                Assembly.GetExecutingAssembly(),
                "BluePrinceExpansion.Props." + fileName,
                mipChain: true,
                filterMode: FilterMode.Bilinear,
                wrapMode: TextureWrapMode.Repeat);

        private static byte[] ReadEmbeddedResourceBytes(string resourceName) =>
            BluePrinceFramework.Assets.EmbeddedAssetLoader.ReadBytes(Assembly.GetExecutingAssembly(), resourceName);

        // =====================================================================
        // Runtime Vanilla Botanical Pack Loader (Zero Extracted Meshes!)
        // =====================================================================
        private static void EnsureVanillaPropsParseStarted()
        {
            if (_vanillaPropsMainUploaded != null || _vanillaPropsManifestAttempted) return;
            _vanillaPropsManifestAttempted = true;
            byte[] bytes = ReadEmbeddedResourceBytes(VanillaPropsManifestRes);
            if (bytes == null || bytes.Length == 0)
            {
                ExpansionCore.Log.Warning($"[EastGardenAmbiance] Missing manifest '{VanillaPropsManifestRes}'.");
                return;
            }
            _vanillaPropsManifest = BluePrinceFramework.Assets.VanillaPropManifestBuilder.ParseManifest(bytes);
            if (_vanillaPropsManifest != null)
            {
                _vanillaPropsRequiredAssets = BluePrinceFramework.Assets.VanillaPropManifestBuilder.CollectRequiredAssets(_vanillaPropsManifest);
                BluePrinceFramework.Assets.VanillaMeshProvider.Instance.RequestAssets(_vanillaPropsRequiredAssets);
            }
        }

        private void TryAttachVanillaBotanicalPack()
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
                if (!BluePrinceFramework.Assets.VanillaMeshProvider.Instance.AreAssetsReady(_vanillaPropsRequiredAssets))
                    return;

                if (BluePrinceFramework.Assets.VanillaPropManifestBuilder.BuildPack(
                    _vanillaPropsManifest,
                    "CotR_EastGarden_VanillaBotanical",
                    out var mainRaw,
                    out var outRaw))
                {
                    var upMain = BluePrinceFramework.Assets.MeshAssetService.UploadToUnity("CotR_EastGarden_VanillaBotanical_Main", mainRaw);
                    if (upMain != null)
                        _vanillaPropsMainUploaded = new UploadedBpc1Mesh { Mesh = upMain.MainMesh, Groups = upMain.Groups };
                    if (outRaw != null)
                    {
                        var upOut = BluePrinceFramework.Assets.MeshAssetService.UploadToUnity("CotR_EastGarden_VanillaBotanical_OUT", outRaw);
                        if (upOut != null)
                            _vanillaPropsOutUploaded = new UploadedBpc1Mesh { Mesh = upOut.MainMesh, Groups = upOut.Groups };
                    }
                }
            }

            if (_vanillaPropsMainUploaded == null || _vanillaPropsMainUploaded.Mesh == null)
            {
                _vanillaBotanicalAttached = true;
                return;
            }

            int lightLayer = LayerMask.NameToLayer("Light Layer 1");
            int noLightLayer = LayerMask.NameToLayer("NO LIGHT");
            BuildVanillaBotanicalObject(lightLayer, noLightLayer);
            _vanillaBotanicalAttached = true;
        }

        private void BuildVanillaBotanicalObject(int lightLayer, int noLightLayer)
        {
            EnsureVanillaLiveMaterialCache();

            _vanillaBotanicalGo = new GameObject("VanillaBotanicalAndProps");
            _vanillaBotanicalGo.transform.SetParent(_root.transform, false);

            var mainGo = new GameObject("VanillaBotanical_Main");
            if (lightLayer >= 0) mainGo.layer = lightLayer;
            mainGo.transform.SetParent(_vanillaBotanicalGo.transform, false);
            mainGo.AddComponent<MeshFilter>().sharedMesh = _vanillaPropsMainUploaded.Mesh;

            var groups = _vanillaPropsMainUploaded.Groups;
            var mats = new Material[groups.Count];
            for (int i = 0; i < groups.Count; i++)
                mats[i] = GetOrCreateVanillaBotanicalMaterial(groups[i]);
            var mr = mainGo.AddComponent<MeshRenderer>();
            mr.sharedMaterials = mats;
            mr.shadowCastingMode = ShadowCastingMode.On;
            mr.receiveShadows = true;

            if (_vanillaPropsOutUploaded != null && _vanillaPropsOutUploaded.Mesh != null && _cachedOutlineMat != null)
            {
                var outGo = new GameObject("VanillaBotanical_OUT");
                if (noLightLayer >= 0) outGo.layer = noLightLayer;
                outGo.transform.SetParent(_vanillaBotanicalGo.transform, false);
                outGo.AddComponent<MeshFilter>().sharedMesh = _vanillaPropsOutUploaded.Mesh;
                var omr = outGo.AddComponent<MeshRenderer>();
                omr.sharedMaterial = _cachedOutlineMat;
                omr.shadowCastingMode = ShadowCastingMode.Off;
                omr.receiveShadows = false;
            }

            // Solid walk-blocking colliders for rigid architectural/stone props baked into the BPC1 botanical pack
            // (matches build_east_garden_vanilla_props_bin.py world placements 1:1 so players cannot walk inside them!)
            BuildVanillaBotanicalColliders(_vanillaBotanicalGo.transform);

            ExpansionCore.DebugInfo($"[EastGardenAmbiance] Attached authentic vanilla Secret Garden / Cloister botanical pack ({groups.Count} materials).");
        }

        private static void BuildVanillaBotanicalColliders(Transform parent)
        {
            var colRoot = new GameObject("VanillaBotanical_Colliders");
            colRoot.transform.SetParent(parent, false);

            // 1. SE Wooden Garden Obelisk trellis at (70.82, 0.00, 23.68), yaw=-18, scale=0.92 (world 0.94 x 1.91 x 0.94m)
            var obeliskColGo = new GameObject("GardenObelisk_SE_Col");
            obeliskColGo.transform.SetParent(colRoot.transform, false);
            obeliskColGo.transform.localPosition = new Vector3(70.82f, 0.96f, 23.68f);
            obeliskColGo.transform.localRotation = Quaternion.Euler(0f, -18f, 0f);
            var obeliskBox = obeliskColGo.AddComponent<BoxCollider>();
            obeliskBox.size = new Vector3(0.96f, 1.96f, 0.96f);

            // 2. Pergola West exit cheek Stone Cube Pot planter at (66.92, 0.00, 21.58), yaw=24, scale=0.88 (world 0.58 x 0.55 x 0.58m + foliage)
            var cubePotColGo = new GameObject("PergolaWestCubePot_Col");
            cubePotColGo.transform.SetParent(colRoot.transform, false);
            cubePotColGo.transform.localPosition = new Vector3(66.92f, 0.58f, 21.58f);
            cubePotColGo.transform.localRotation = Quaternion.Euler(0f, 24f, 0f);
            var cubePotBox = cubePotColGo.AddComponent<BoxCollider>();
            cubePotBox.size = new Vector3(0.60f, 1.16f, 0.60f);

            // 3. Stone Arbor South flank terracotta Pot A at (72.82, 0.74, 44.18), scale=0.92 (world 0.41 x 0.39 x 0.41m)
            var arborPotColGo = new GameObject("StoneArborPot_S_Col");
            arborPotColGo.transform.SetParent(colRoot.transform, false);
            arborPotColGo.transform.localPosition = new Vector3(72.82f, 1.44f, 44.18f);
            var arborPotCap = arborPotColGo.AddComponent<CapsuleCollider>();
            arborPotCap.radius = 0.22f;
            arborPotCap.height = 1.40f;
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

        private static Material GetOrCreateVanillaBotanicalMaterial(string mn)
        {
            string cacheKey = "EG_VAN_BOT_" + mn;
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

            if (baseSource != null && _vanillaLiveMatCache.TryGetValue(baseSource, out var srcFoliage) && srcFoliage != null)
            {
                var clone = new Material(srcFoliage)
                {
                    name = "CotR_EG_" + mn,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                if (clone.HasProperty("_RampOffset")) clone.SetFloat("_RampOffset", 0f);
                // Disable Blue Prince/Bush & New Grass vertex wind completely on combined-mesh foliage
                if (clone.HasProperty("_WindStr")) clone.SetFloat("_WindStr", 0f);
                if (clone.HasProperty("_WindSpeed")) clone.SetFloat("_WindSpeed", 0f);
                if (clone.HasProperty("_WindFreq")) clone.SetFloat("_WindFreq", 0f);
                // Disable Northway/SpritesDiffuseWave (LeafySLOW) vertex shake completely:
                // LeafySLOW uses _ShakeDisplacement/_ShakeBending/_ShakeWindspeed/_ShakeTime (NOT _WindSpeed!),
                // and baking cm-scale sapling leaves at 34x into a world-space combined mesh makes per-vertex wave detach & whip wildly.
                if (clone.HasProperty("_ShakeDisplacement")) clone.SetFloat("_ShakeDisplacement", 0f);
                if (clone.HasProperty("_ShakeBending")) clone.SetFloat("_ShakeBending", 0f);
                if (clone.HasProperty("_ShakeWindspeed")) clone.SetFloat("_ShakeWindspeed", 0f);
                if (clone.HasProperty("_ShakeTime")) clone.SetFloat("_ShakeTime", 0f);
                // Keep distant garden foliage visible across the full East Garden
                if (clone.HasProperty("_FadeStart") && clone.GetFloat("_FadeStart") < 120f) clone.SetFloat("_FadeStart", 120f);
                if (clone.HasProperty("_FadeEnd") && clone.GetFloat("_FadeEnd") < 160f) clone.SetFloat("_FadeEnd", 160f);
                if (clone.HasProperty("_OpacityHashes")) clone.SetFloat("_OpacityHashes", 0f);
                if (clone.HasProperty("_SpecularOpacity")) clone.SetFloat("_SpecularOpacity", 0f);
                _matCache[cacheKey] = clone;
                return clone;
            }

            if (_vanillaLiveMatCache.TryGetValue(mn, out var liveMat) && liveMat != null)
            {
                if (mn.StartsWith("Transparent", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(mn, "Platformer Atlas", StringComparison.OrdinalIgnoreCase))
                {
                    _matCache[cacheKey] = liveMat;
                    return liveMat;
                }
            }

            Material baseBequest = _cachedMasterMat;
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
                    name = "CotR_EG_" + mn,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                Color tint = Color.white;
                if (string.Equals(mn, "Bequest_StoneProp", StringComparison.OrdinalIgnoreCase))
                    tint = new Color(0.68f, 0.72f, 0.78f, 1f);
                else if (string.Equals(mn, "Bequest_TreeBark", StringComparison.OrdinalIgnoreCase))
                    tint = new Color(0.54f, 0.44f, 0.36f, 1f);
                else if (string.Equals(mn, "Bequest_WallVine", StringComparison.OrdinalIgnoreCase))
                {
                    if (clone.HasProperty("_ColorTex")) clone.SetTexture("_ColorTex", GetOrCreateSolidTex(new Color(0.14f, 0.25f, 0.17f, 1f)));
                    tint = new Color(0.28f, 0.42f, 0.30f, 1f);
                }
                else if (string.Equals(mn, "Bequest_GardenWood", StringComparison.OrdinalIgnoreCase))
                    tint = new Color(0.66f, 0.67f, 0.64f, 1f);
                else if (string.Equals(mn, "Bequest_Terracotta", StringComparison.OrdinalIgnoreCase))
                    tint = new Color(0.76f, 0.60f, 0.50f, 1f);
                else if (string.Equals(mn, "Bequest_MossRock", StringComparison.OrdinalIgnoreCase))
                    tint = new Color(0.56f, 0.62f, 0.64f, 1f);

                if (clone.HasProperty("_Color")) clone.SetColor("_Color", tint);
                if (clone.HasProperty("_RampOffset")) clone.SetFloat("_RampOffset", 0f);
                if (clone.HasProperty("_OpacityHashes")) clone.SetFloat("_OpacityHashes", 0f);
                if (clone.HasProperty("_OpacityDirt")) clone.SetFloat("_OpacityDirt", 0.18f);
                float propSpec = (string.Equals(mn, "Bequest_GardenWood", StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(mn, "Bequest_TreeBark", StringComparison.OrdinalIgnoreCase)) ? 0.005f : 0f;
                if (clone.HasProperty("_SpecularOpacity")) clone.SetFloat("_SpecularOpacity", propSpec);
                _matCache[cacheKey] = clone;
                return clone;
            }

            return _cachedMasterMat;
        }

        // =====================================================================
        // 9. Stone Arbor Statue Dais Engraved Inscription & Charcoal Scribble
        // =====================================================================
        private static void BuildStatueDaisInscription(Transform parent, int lightLayer)
        {
            var mat = GetOrCreateDaisInscriptionMaterial();
            if (mat == null) return;

            var mesh = GetOrCreateDaisInscriptionMesh();
            if (mesh == null) return;

            var go = new GameObject("StoneArbor_DaisInscription");
            go.transform.SetParent(parent, false);
            // Exact measured world center of Stone Arbor's 18-sided circular statue dais
            go.transform.position = new Vector3(73.2112f, 0f, 46.3497f);
            go.transform.rotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;
            go.layer = lightLayer >= 0 ? lightLayer : 6;

            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = true;
        }

        private static Material GetOrCreateDaisInscriptionMaterial()
        {
            if (_cachedDaisInscriptionMat != null) return _cachedDaisInscriptionMat;

            var tex = BluePrinceFramework.Assets.EmbeddedAssetLoader.LoadTexture(
                Assembly.GetExecutingAssembly(),
                "BluePrinceExpansion.Props.east_garden_dais_inscription.png",
                mipChain: true,
                filterMode: FilterMode.Bilinear,
                wrapMode: TextureWrapMode.Clamp);
            if (tex == null)
            {
                ExpansionCore.Log.Warning("[EastGardenAmbiance] Missing embedded texture: east_garden_dais_inscription.png");
                return null;
            }
            tex.anisoLevel = 8;

            var sh = Shader.Find("Standard") ?? Shader.Find("Sprites/Default");
            if (sh == null) return null;

            var m = new Material(sh)
            {
                name = "CotR_EastGarden_DaisInscriptionMat",
                mainTexture = tex,
                color = Color.white,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            m.SetFloat("_Mode", 2f); // Fade
            m.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            m.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            m.SetInt("_ZWrite", 0);
            m.DisableKeyword("_ALPHATEST_ON");
            m.EnableKeyword("_ALPHABLEND_ON");
            m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            m.renderQueue = 3000;
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", 0.04f);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0.0f);

            _cachedDaisInscriptionMat = m;
            return m;
        }

        private static Mesh GetOrCreateDaisInscriptionMesh()
        {
            if (_cachedDaisInscriptionMesh != null) return _cachedDaisInscriptionMesh;

            // Exact conformal 18-sided ribbon matching Stone Arbor's circular marble drum:
            //   - Vanilla drum: center (73.2112, 46.3497), R = 0.9068 m, Y = 0.7547 .. 1.3410 m, vertices at 0.40 + k*20 deg
            //   - Offset +4.6 mm radially (R = 0.9114 m) so every facet lies strictly parallel to the stone with zero Z-fighting
            //   - Vertical span Y = 0.781 .. 1.135 m (0.354 m height -> 1:1 texel aspect with 4096x256, cleanly below the
            //     Rosewary hidden stone drawer at Y = 1.155 .. 1.280 m!)
            //   - UV u = 0 at East back (0.40 deg), u = 0.25 at North (left), u = 0.50 at West front (180.40 deg),
            //     u = 0.75 at South (right), u = 1.0 at East back -> reads left-to-right from outside!
            const int sides = 18;
            const float radius = 0.9114f;
            const float yBot = 0.781f;
            const float yTop = 1.135f;
            const float startDeg = 0.40f;

            var verts = new Vector3[sides * 4];
            var norms = new Vector3[sides * 4];
            var uvs = new Vector2[sides * 4];
            var tris = new int[sides * 6];

            for (int i = 0; i < sides; i++)
            {
                float a0 = (startDeg + i * 20f) * Mathf.Deg2Rad;
                float a1 = (startDeg + (i + 1) * 20f) * Mathf.Deg2Rad;
                float aMid = (startDeg + (i + 0.5f) * 20f) * Mathf.Deg2Rad;

                float x0 = Mathf.Cos(a0) * radius;
                float z0 = Mathf.Sin(a0) * radius;
                float x1 = Mathf.Cos(a1) * radius;
                float z1 = Mathf.Sin(a1) * radius;

                var n = new Vector3(Mathf.Cos(aMid), 0f, Mathf.Sin(aMid));
                float u0 = i / (float)sides;
                float u1 = (i + 1) / (float)sides;

                int vb = i * 4;
                verts[vb + 0] = new Vector3(x0, yBot, z0);
                verts[vb + 1] = new Vector3(x0, yTop, z0);
                verts[vb + 2] = new Vector3(x1, yTop, z1);
                verts[vb + 3] = new Vector3(x1, yBot, z1);

                norms[vb + 0] = n;
                norms[vb + 1] = n;
                norms[vb + 2] = n;
                norms[vb + 3] = n;

                uvs[vb + 0] = new Vector2(u0, 0f);
                uvs[vb + 1] = new Vector2(u0, 1f);
                uvs[vb + 2] = new Vector2(u1, 1f);
                uvs[vb + 3] = new Vector2(u1, 0f);

                int tb = i * 6;
                tris[tb + 0] = vb + 0;
                tris[tb + 1] = vb + 1;
                tris[tb + 2] = vb + 2;
                tris[tb + 3] = vb + 0;
                tris[tb + 4] = vb + 2;
                tris[tb + 5] = vb + 3;
            }

            var mesh = new Mesh
            {
                name = "CotR_EastGarden_DaisInscriptionRibbon",
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            mesh.vertices = verts;
            mesh.normals = norms;
            mesh.uv = uvs;
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();

            _cachedDaisInscriptionMesh = mesh;
            return mesh;
        }

        private static Texture2D GetOrCreateSolidTex(Color c) =>
            BluePrinceFramework.Assets.BequestMaterialLibrary.GetSolidTexture(c);

        private static Mesh GetOrCreateWaterDiscMesh(float radius, int segments)
        {
            if (_cachedWaterDiscMesh != null) return _cachedWaterDiscMesh;

            var mesh = new Mesh
            {
                name = "CotR_Birdbath_WaterDisc",
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };

            var verts = new Vector3[segments + 1];
            var norms = new Vector3[segments + 1];
            var uv = new Vector2[segments + 1];
            var uv2 = new Vector2[segments + 1];
            var tris = new int[segments * 3];

            verts[0] = Vector3.zero;
            norms[0] = Vector3.up;
            uv[0] = new Vector2(0.5f, 0.5f);
            uv2[0] = new Vector2(0.415f, 0.375f);

            for (int i = 0; i < segments; i++)
            {
                float ang = (i / (float)segments) * Mathf.PI * 2f;
                float cx = Mathf.Cos(ang);
                float cz = Mathf.Sin(ang);
                verts[i + 1] = new Vector3(cx * radius, 0f, cz * radius);
                norms[i + 1] = Vector3.up;
                uv[i + 1] = new Vector2(0.5f + cx * 0.5f, 0.5f + cz * 0.5f);
                uv2[i + 1] = new Vector2(0.415f, 0.375f);

                int next = (i + 1) % segments;
                // Unity LH clockwise winding looking down (+Y normal)
                tris[i * 3] = 0;
                tris[i * 3 + 1] = next + 1;
                tris[i * 3 + 2] = i + 1;
            }

            mesh.vertices = verts;
            mesh.normals = norms;
            mesh.uv = uv;
            mesh.uv2 = uv2;
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();

            _cachedWaterDiscMesh = mesh;
            return mesh;
        }

        private static Mesh GetOrCreateSoilSlabMesh()
        {
            if (_cachedSoilSlabMesh != null) return _cachedSoilSlabMesh;

            // Flat square earth bed (top at y=0, width ±0.217 fitting snugly inside Cube Pot's ±0.222 inner walls)
            const float h = 0.217f;
            var mesh = new Mesh
            {
                name = "CotR_CubePot_SoilSlab",
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            mesh.vertices = new[]
            {
                new Vector3(-h, 0f, -h),
                new Vector3(-h, 0f,  h),
                new Vector3( h, 0f,  h),
                new Vector3( h, 0f, -h)
            };
            mesh.normals = new[] { Vector3.up, Vector3.up, Vector3.up, Vector3.up };
            mesh.uv = new[]
            {
                new Vector2(0f, 0f),
                new Vector2(0f, 1f),
                new Vector2(1f, 1f),
                new Vector2(1f, 0f)
            };
            mesh.uv2 = new[]
            {
                new Vector2(0.875f, 0.375f),
                new Vector2(0.875f, 0.375f),
                new Vector2(0.875f, 0.375f),
                new Vector2(0.875f, 0.375f)
            };
            // Unity LH clockwise winding looking down (+Y normal)
            mesh.SetTriangles(new[] { 0, 1, 2, 0, 2, 3 }, 0);
            mesh.RecalculateBounds();

            _cachedSoilSlabMesh = mesh;
            return mesh;
        }

        private static void EnsureFlagstoneMeshes()
        {
            if (_cachedFlagstoneMeshes != null) return;

            // 6 angular, irregular Secret Garden-style crazy-paving slate polygon footprints
            // (trapezoids, split pentagons, elongated slabs, and angular wedge fillers — NOT round hockey pucks!)
            Vector2[][] polys =
            {
                // 0: Broad irregular cracked slate slab
                new[] { new Vector2(-0.32f, -0.22f), new Vector2(0.08f, -0.29f), new Vector2(0.36f, -0.14f), new Vector2(0.28f, 0.24f), new Vector2(-0.14f, 0.27f), new Vector2(-0.34f, 0.08f) },
                // 1: Tapered angular pentagon flagstone
                new[] { new Vector2(-0.28f, -0.26f), new Vector2(0.24f, -0.24f), new Vector2(0.35f, 0.08f), new Vector2(0.04f, 0.30f), new Vector2(-0.30f, 0.14f) },
                // 2: Elongated split-slate slab
                new[] { new Vector2(-0.38f, -0.16f), new Vector2(0.16f, -0.24f), new Vector2(0.38f, -0.06f), new Vector2(0.26f, 0.20f), new Vector2(-0.24f, 0.22f) },
                // 3: Broken keystone trapezoid
                new[] { new Vector2(-0.24f, -0.28f), new Vector2(0.28f, -0.20f), new Vector2(0.22f, 0.26f), new Vector2(-0.16f, 0.28f), new Vector2(-0.32f, 0.02f) },
                // 4: Sharp-cornered irregular quad-pentagon
                new[] { new Vector2(-0.30f, -0.22f), new Vector2(0.22f, -0.28f), new Vector2(0.32f, 0.16f), new Vector2(-0.08f, 0.26f), new Vector2(-0.28f, 0.10f) },
                // 5: Compact crazy-paving wedge filler stone
                new[] { new Vector2(-0.22f, -0.20f), new Vector2(0.24f, -0.16f), new Vector2(0.18f, 0.22f), new Vector2(-0.18f, 0.18f) }
            };

            _cachedFlagstoneMeshes = new Mesh[polys.Length];
            _cachedFlagstoneOutlines = new Mesh[polys.Length];
            Vector2 plainUv2 = new Vector2(0.415f, 0.375f);

            for (int v = 0; v < polys.Length; v++)
            {
                var pts = polys[v];
                int n = pts.Length;
                float h = 0.022f + (v % 3) * 0.004f;
                const float topShrink = 0.91f;

                var verts = new List<Vector3>(n * 5 + 1);
                var norms = new List<Vector3>(n * 5 + 1);
                var uvs = new List<Vector2>(n * 5 + 1);
                var uv2s = new List<Vector2>(n * 5 + 1);
                var tris = new List<int>(n * 9);

                var topPts = new Vector3[n];
                var botPts = new Vector3[n];
                for (int i = 0; i < n; i++)
                {
                    topPts[i] = new Vector3(pts[i].x * topShrink, h, pts[i].y * topShrink);
                    botPts[i] = new Vector3(pts[i].x, -0.010f, pts[i].y);
                }

                // Top cap (continuous world-like UV1 projection so painted slate fissures read crisply!)
                verts.Add(new Vector3(0f, h, 0f));
                norms.Add(Vector3.up);
                uvs.Add(new Vector2(0.5f, 0.5f));
                uv2s.Add(plainUv2);
                for (int i = 0; i < n; i++)
                {
                    verts.Add(topPts[i]);
                    norms.Add(Vector3.up);
                    uvs.Add(new Vector2(0.5f + topPts[i].x * 1.15f, 0.5f + topPts[i].z * 1.15f));
                    uv2s.Add(plainUv2);
                }
                for (int i = 0; i < n; i++)
                {
                    int next = (i + 1) % n;
                    // pts are CCW in XZ -> (0, next, i) faces +Y in Unity LH!
                    tris.Add(0);
                    tris.Add(1 + next);
                    tris.Add(1 + i);
                }

                // Beveled side skirts
                for (int i = 0; i < n; i++)
                {
                    int next = (i + 1) % n;
                    Vector3 t0 = topPts[i];
                    Vector3 t1 = topPts[next];
                    Vector3 b0 = botPts[i];
                    Vector3 b1 = botPts[next];
                    Vector3 fn = Vector3.Cross(t1 - t0, b0 - t0).normalized;
                    if (fn.sqrMagnitude < 1e-6f) fn = Vector3.up;

                    int baseIdx = verts.Count;
                    verts.Add(t0); verts.Add(t1); verts.Add(b1); verts.Add(b0);
                    norms.Add(fn); norms.Add(fn); norms.Add(fn); norms.Add(fn);
                    uvs.Add(new Vector2(0f, 1f)); uvs.Add(new Vector2(1f, 1f));
                    uvs.Add(new Vector2(1f, 0f)); uvs.Add(new Vector2(0f, 0f));
                    uv2s.Add(plainUv2); uv2s.Add(plainUv2);
                    uv2s.Add(plainUv2); uv2s.Add(plainUv2);

                    tris.Add(baseIdx); tris.Add(baseIdx + 1); tris.Add(baseIdx + 2);
                    tris.Add(baseIdx); tris.Add(baseIdx + 2); tris.Add(baseIdx + 3);
                }

                var m = new Mesh
                {
                    name = $"CotR_EastGarden_Flagstone_{v}",
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                m.vertices = verts.ToArray();
                m.normals = norms.ToArray();
                m.uv = uvs.ToArray();
                m.uv2 = uv2s.ToArray();
                m.SetTriangles(tris.ToArray(), 0);
                m.RecalculateBounds();

                _cachedFlagstoneMeshes[v] = m;
                _cachedFlagstoneOutlines[v] = GetOrGenerateOutlineMesh(m, 0.0065f);
            }
        }

        private static Mesh GetOrGenerateOutlineMesh(Mesh src, float thickness)
        {
            if (src == null || !src.isReadable) return null;
            int id = src.GetInstanceID();
            if (_generatedOutlines.TryGetValue(id, out var cached) && cached != null)
                return cached;

            var verts = src.vertices;
            var normals = src.normals;
            if (verts == null || verts.Length == 0 || normals == null || normals.Length != verts.Length)
                return null;

            // Smooth-average normals across split UV/hard-edge seams so inverted-hull outlines stay watertight!
            var smooth = new Dictionary<(int, int, int), Vector3>(verts.Length);
            for (int i = 0; i < verts.Length; i++)
            {
                Vector3 v = verts[i];
                var key = (Mathf.RoundToInt(v.x * 1000f), Mathf.RoundToInt(v.y * 1000f), Mathf.RoundToInt(v.z * 1000f));
                if (smooth.TryGetValue(key, out var acc))
                    smooth[key] = acc + normals[i];
                else
                    smooth[key] = normals[i];
            }

            var hullVerts = new Vector3[verts.Length];
            for (int i = 0; i < verts.Length; i++)
            {
                Vector3 v = verts[i];
                var key = (Mathf.RoundToInt(v.x * 1000f), Mathf.RoundToInt(v.y * 1000f), Mathf.RoundToInt(v.z * 1000f));
                Vector3 sn = smooth[key];
                float lenSq = sn.sqrMagnitude;
                sn = lenSq > 1e-8f ? sn / Mathf.Sqrt(lenSq) : normals[i];
                hullVerts[i] = v + sn * thickness;
            }

            var hullTris = new List<int>(src.triangles.Length);
            int subCount = src.subMeshCount;
            for (int s = 0; s < subCount; s++)
            {
                var st = src.GetTriangles(s);
                for (int i = 0; i < st.Length; i += 3)
                {
                    // Reverse winding for backface-culled inverted-hull outline
                    hullTris.Add(st[i]);
                    hullTris.Add(st[i + 2]);
                    hullTris.Add(st[i + 1]);
                }
            }

            var hull = new Mesh
            {
                name = src.name + "_CotR_OUT",
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            if (hullVerts.Length > 65000) hull.indexFormat = IndexFormat.UInt32;
            hull.vertices = hullVerts;
            hull.SetTriangles(hullTris.ToArray(), 0);
            hull.RecalculateBounds();

            _generatedOutlines[id] = hull;
            return hull;
        }
    }
}
