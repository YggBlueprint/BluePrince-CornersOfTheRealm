using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using BluePrinceExpansion.Orindia;
using BluePrinceExpansion.Powers;
using BluePrinceExpansion.Rooms;
using BluePrinceFramework.Assets;
using BluePrinceRooms;
using Il2Cpp;
using Il2CppBluePrince.Pathways;
using Il2CppHutongGames.PlayMaker;
using Il2CppPathologicalGames;
using UnityEngine;
using UnityEngine.Rendering;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// Prototypes Option B ("The West Spring Cistern"):
    /// - Trigger: Pink Mora-Jai Drought (IsWestRiverEvaporated) + Oasis drafted in the Outer Room.
    /// - Drained Outer Room Oasis:
    ///     1. Replaces the Outer Room Oasis's floor & mirage pool with a seamless dry octagonal
    ///        basin opening directly into a carved rose-sandstone spiral staircase.
    ///     2. Silences the Outer Room Oasis water drip loop and replaces aqua mist with warm
    ///        sunlit rose-gold drought dust motes.
    ///     3. Spawns the subterranean West Spring Cistern vaulted aquifer chamber directly beneath
    ///        the Outer Room (local Y = -5.60, world Y ~ -6.93, safely above vanilla Cull Door Blackers)
    ///        complete with smooth helical ramp + airtight perimeter colliders and Cavern Wind ambience.
    ///     4. Bypasses non-readable exterior terrain colliders strictly inside the shaft/cistern volume
    ///        via Physics.IgnoreCollision so the player walks smoothly down and back up.
    /// </summary>
    public sealed class WestSpringCisternController : IExpansionModule
    {
        public string Name => "West Spring Cistern (Drained Outer Oasis)";
        public int Priority => 71;

        private const string ResPrefix = "BluePrinceExpansion.WestSpringCistern.Models.";
        private const string TexPrefix = "BluePrinceExpansion.WestSpringCistern.Textures.";
        private const string ObjDrainedFloor = ResPrefix + "oasis_drained_floor.obj";
        private const string ObjCisternVisual = ResPrefix + "west_spring_cistern.obj";
        private const string ObjCisternCavern = ResPrefix + "west_spring_cistern_cavern.obj";
        private const string ObjCisternRiver = ResPrefix + "west_spring_cistern_river.obj";
        private const string ObjCisternCollider = ResPrefix + "west_spring_cistern_collider.obj";
        private const string TexWallScribble = TexPrefix + "cistern_wall_scribble.png";
        private const string TexAqueductCard = "BluePrinceExpansion.OrindiaCards.sunken_aqueduct-north.png";
        private const string AqueductPlanTag = "CotR_CisternAqueductPlan";

        // Local coordinates relative to the Outer Room Oasis Transform (verified in make_west_spring_cistern.py)
        private static readonly Vector3 PoolCenterLocal = new Vector3(0f, 0f, 0.20f);
        private static readonly Vector3 CisternCenterLocal = new Vector3(0f, -5.60f, 6.45f);
        private static readonly Vector3 CisternPedestalTopLocal = new Vector3(0f, -4.41f, 6.45f);
        // NW dressed ashlar wall panel (immediately left of the North apse behind the pedestal, apothem=4.21m at 135 deg)
        private static readonly Vector3 CisternNwWallScribbleLocal = new Vector3(-2.957f, -3.72f, 9.407f);
        private static readonly Quaternion CisternNwWallScribbleRot = Quaternion.Euler(0f, -45f, 0f);
        private static readonly Vector3 CisternEntryStandLocal = new Vector3(0f, -5.60f, 3.25f);
        private static readonly Vector3 OuterOasisArrivalLocal = new Vector3(0f, 0f, -2.62f);

        // Verified live ground-truth Outer Room spawn (/Standalone Rooms/Standard Room Spwn)
        private static readonly Vector3 FallbackOuterRoomPos = new Vector3(-39.16334f, -2.33800f, 13.81658f);
        private static readonly Quaternion FallbackOuterRoomRot = Quaternion.Euler(0f, 304.23f, 0f);

        // Fallback calibrated Bequest palette (when a material does not bind a hand-painted 512x512 embedded texture)
        private static readonly Dictionary<string, Color> Palette = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase)
        {
            ["sandstone_floor"]   = new Color(0.72f, 0.60f, 0.50f, 1f),
            ["inlay_terracotta"]  = new Color(0.56f, 0.32f, 0.28f, 1f),
            ["sandstone_step"]    = new Color(0.62f, 0.48f, 0.40f, 1f),
            ["sandstone_arch"]    = new Color(0.60f, 0.46f, 0.38f, 1f),
            ["sandstone_trim"]    = new Color(0.51f, 0.38f, 0.31f, 1f),
            ["karst_rock"]        = new Color(0.24f, 0.30f, 0.37f, 1f),
            ["karst_damp"]        = new Color(0.15f, 0.19f, 0.24f, 1f),
            ["ashlar_stone"]      = new Color(0.26f, 0.31f, 0.37f, 1f),
            ["flagstone_floor"]   = new Color(0.33f, 0.36f, 0.40f, 1f),
            ["dry_silt"]          = new Color(0.42f, 0.36f, 0.30f, 1f),
            ["wet_puddle"]        = new Color(0.10f, 0.15f, 0.20f, 1f),
            ["root_bark"]         = new Color(0.29f, 0.21f, 0.16f, 1f),
            ["brass_turtle"]      = new Color(0.50f, 0.40f, 0.21f, 1f),
            ["iron_grate"]        = new Color(0.15f, 0.17f, 0.20f, 1f),
            ["oculus_glow"]       = new Color(0.84f, 0.68f, 0.52f, 1f),
            ["river_water"]       = new Color(0.12f, 0.24f, 0.34f, 1f),
            ["river_ripples"]     = new Color(0.56f, 0.78f, 0.90f, 0.50f),
            ["river_foam"]        = new Color(0.68f, 0.84f, 0.94f, 0.28f),
            ["tunnel_shadow_veil"] = new Color(0.014f, 0.020f, 0.034f, 0.085f),
            ["tunnel_blackout"]    = new Color(0.012f, 0.018f, 0.030f, 1f),
        };

        // Hand-painted 512x512 embedded texture mapping per material (replaces flat 4x4 swatches!)
        // NOTE: _OpacityHashes MUST stay 0f — Blue Prince's Hatches_Atlas is a sprite sheet of hand-placed ink decals/barcodes!
        private static readonly Dictionary<string, (string TexFile, float Dirt, float Spec)> MaterialTextureSpecs =
            new Dictionary<string, (string, float, float)>(StringComparer.OrdinalIgnoreCase)
            {
                ["karst_rock"]      = ("cistern_karst_rock.png",        0.22f, 0.03f),
                ["karst_damp"]      = ("cistern_karst_rock.png",        0.24f, 0.08f),
                ["ashlar_stone"]    = ("cistern_ashlar_stone.png",      0.16f, 0.03f),
                ["sandstone_step"]  = ("cistern_sandstone_carved.png",  0.16f, 0.04f),
                ["sandstone_arch"]  = ("cistern_sandstone_carved.png",  0.16f, 0.04f),
                ["sandstone_trim"]  = ("cistern_sandstone_carved.png",  0.20f, 0.04f),
                ["flagstone_floor"] = ("cistern_flagstone_floor.png",   0.18f, 0.05f),
                ["dry_silt"]        = ("cistern_dry_silt.png",          0.20f, 0.02f),
                ["brass_turtle"]    = ("cistern_aged_bronze.png",       0.14f, 0.14f),
                ["iron_grate"]      = ("cistern_aged_bronze.png",       0.22f, 0.08f),
                ["river_water"]     = ("cistern_underground_river.png", 0.04f, 0.42f),
                ["river_ripples"]   = ("cistern_river_ripples.png",     0.00f, 0.00f),
            };

        // Safe clean painterly UV2 wash swatch inside Materials_Atlas (blank white in Hatches_Atlas — ZERO decal/barcode bleed!)
        private static readonly Rect Uv2Plain = Rect.MinMaxRect(0.36f, 0.28f, 0.47f, 0.47f);
        private static readonly Rect Uv2Wood  = Rect.MinMaxRect(0.03f, 0.53f, 0.22f, 0.72f);

        private sealed class ParsedObjMesh
        {
            public Mesh Mesh;
            public Mesh OutlineMesh;
            public Mesh InkMesh;
            public List<string> Materials;
        }

        private static readonly Dictionary<string, ParsedObjMesh> _meshCache = new Dictionary<string, ParsedObjMesh>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Material> _matCache = new Dictionary<string, Material>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Texture2D> _solidTexCache = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Texture2D> _embeddedTexCache = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Mesh> _sharedMeshCache = new Dictionary<string, Mesh>(StringComparer.OrdinalIgnoreCase);
        private static bool _sharedMeshScanned;
        private static Texture2D _scribbleTex;
        private static Material _scribbleMat;
        private static Texture2D _aqueductCardTex;
        private static Material _aqueductCardMat;
        private static Texture2D _dustMoteTex;
        private static Material _dustMoteMat;
        private static Material _godRayMat;
        private static Mesh _godRayMesh;
        private static Material _riverWaterMat;
        private static Material _riverRipplesMat;
        private static Material _riverFoamMat;

        private static WestSpringCisternController _instance;

        // Daily runtime state
        private Transform _boundOuterOasis;
        private GameObject _cisternRootGo;
        private GameObject _aqueductPlanGo;
        private GameObject _outdoorLightsGo;
        private Light _riverBounceLight;
        private Pathway _stairPathway;
        private readonly List<GameObject> _hiddenOrigObjects = new List<GameObject>(10);
        private AudioSource _hiddenOrigDrip;
        private Light _tintedPoolLight;
        private Color _origPoolLightColor;
        private float _origPoolLightIntensity;
        private bool _cisternActive;

        // Cached terrain colliders for shaft bypass (zero per-frame GameObject.Find)
        private readonly List<Collider> _terrainColliders = new List<Collider>(4);
        private bool _terrainCollidersResolved;
        private float _nextTerrainColRetryAt;
        private CharacterController _cachedPlayerCc;
        private bool _ignoringTerrainCollisions;

        private float _nextStateSyncAt;
        private float _nextShaftCheckAt;
        private bool _wasInCistern;

        public static bool IsOuterOasisDrained => _instance != null && _instance._cisternActive && _instance._boundOuterOasis != null;

        public static bool IsPlayerInCistern(Vector3 worldPos, bool wasInside)
        {
            var inst = _instance;
            if (inst == null || !inst._cisternActive || inst._boundOuterOasis == null)
                return false;

            Vector3 local = inst._boundOuterOasis.InverseTransformPoint(worldPos);
            // Threshold sits midway down the spiral stairwell (~local Y = -2.25m with +/-0.45m hysteresis)
            float thresholdY = wasInside ? -1.80f : -2.65f;
            if (local.y > thresholdY || local.y < -8.5f)
                return false;

            return local.z >= -2.5f && local.z <= 13.0f && Mathf.Abs(local.x) <= 6.5f;
        }

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
            ExpansionRegistry.MoraJaiHouseTriggered += OnMoraJaiHouseTriggered;
            ExpansionRegistry.DraftedRoomChanged += OnDraftedRoomChanged;
#if DEBUG
            DebugTools.DebugInspectorRegistry.Register(
                DebugTools.DebugInspectCategory.Misc,
                DebugTools.DebugViewerKind.FoundFloorplan,
                "[Found Floorplan] Sunken Aqueduct",
                () =>
                {
                    if (_aqueductCardTex == null)
                        _aqueductCardTex = LoadEmbeddedTexture(TexAqueductCard, "CotR_SunkenAqueductCardTex");
                    return NativeFoundFloorplanMenu.Show(
                        "Sunken Aqueduct",
                        _aqueductCardTex,
                        onAccept: () => { },
                        onDecline: null,
                        isDelvingPool: true);
                },
                dedupeKey: "Misc::FoundFloorplan::SunkenAqueduct",
                order: 120,
                sourceFile: "WestSpringCisternController.cs",
                sourceMethod: "NativeFoundFloorplanMenu.Show");
#endif
        }

        public void OnNewDay(int dayNumber)
        {
            ResetTerrainCollisionBypass();
            TeardownCistern(restoreOrigOasis: false);

            _boundOuterOasis = null;
            _stairPathway = null;
            _terrainColliders.Clear();
            _terrainCollidersResolved = false;
            _nextTerrainColRetryAt = 0f;
            _cachedPlayerCc = null;
            _ignoringTerrainCollisions = false;
            _wasInCistern = false;
            _nextStateSyncAt = Time.unscaledTime + 0.65f;
            _nextShaftCheckAt = 0f;
        }

        private void OnMoraJaiHouseTriggered(MoraJaiColor color)
        {
            _nextStateSyncAt = 0f;
            SyncDrainedState();
        }

        private void OnDraftedRoomChanged(string roomName)
        {
            if (WeatherAndGroundsController.IsWestRiverEvaporated || _cisternActive)
            {
                _nextStateSyncAt = 0f;
                SyncDrainedState();
            }
        }

        public void OnUpdate()
        {
            if (GridManager.Instance == null) return;

            float now = Time.unscaledTime;

            // 1. Throttled state check (only does real work if Pink Drought is active or cistern is already built)
            if (now >= _nextStateSyncAt)
            {
                _nextStateSyncAt = now + (WeatherAndGroundsController.IsWestRiverEvaporated || _cisternActive ? 0.55f : 1.75f);
                SyncDrainedState();
            }

            // 2. Fast O(1) shaft/cistern terrain-collider bypass while Outer Room Oasis is drained
            if (_cisternActive && _boundOuterOasis != null && now >= _nextShaftCheckAt)
            {
                _nextShaftCheckAt = now + 0.05f; // 20 Hz, zero allocations
                UpdateShaftColliderBypass(now);
            }

            // 3. Underground river UV animation (stair steering runs natively via Blue Prince's Pathway / PathwayFollower!)
            if (_cisternActive && _boundOuterOasis != null)
            {
                UpdateUndergroundRiverAnimation(now);
            }
        }

        private void UpdateUndergroundRiverAnimation(float now)
        {
            // Zero-alloc brisk UV scroll matching the West Path river's lively current (upstream-right -> downstream-left!)
            if (_riverRipplesMat != null)
            {
                float vOff = -(now * 0.78f) % 1f;
                _riverRipplesMat.mainTextureOffset = new Vector2(0f, vOff);
            }
            if (_riverWaterMat != null)
            {
                float vBase = -(now * 0.50f) % 1f;
                _riverWaterMat.mainTextureOffset = new Vector2(0f, vBase);
            }
            if (_riverFoamMat != null)
            {
                float a = 0.28f + 0.07f * Mathf.Sin(now * 2.4f);
                var c = new Color(0.68f, 0.84f, 0.94f, a);
                if (_riverFoamMat.HasProperty("_TintColor"))
                    _riverFoamMat.SetColor("_TintColor", c);
                else
                    _riverFoamMat.color = c;
            }
            if (_riverBounceLight != null)
            {
                // Subtle cool water-caustic shimmer without distracting light pulsing
                _riverBounceLight.intensity = 0.62f + 0.025f * Mathf.Sin(now * 2.1f);
            }
        }


        // --------------------------------------------------------------------
        // Drained Outer Room Oasis Activation & Teardown
        // --------------------------------------------------------------------

        internal static void SyncDrainedStateNow()
        {
            _instance?.SyncDrainedState();
        }

        private void SyncDrainedState()
        {
            bool droughtActive = WeatherAndGroundsController.IsWestRiverEvaporated;
            Transform outerOasis = droughtActive ? OasisLogic.GetOuterRoomOasisTransform() : null;

            bool wantActive = droughtActive && outerOasis != null && outerOasis.gameObject.activeInHierarchy;

            if (!wantActive)
            {
                if (_cisternActive)
                {
                    ResetTerrainCollisionBypass();
                    TeardownCistern(restoreOrigOasis: true);
                }
                return;
            }

            if (_cisternActive && _boundOuterOasis == outerOasis && _cisternRootGo != null)
            {
                // Keep original floor/pool visuals, inverted-hull outlines, and colliders suppressed
                for (int i = 0; i < _hiddenOrigObjects.Count; i++)
                {
                    var go = _hiddenOrigObjects[i];
                    if (go != null && go.activeSelf) go.SetActive(false);
                }
                if (_hiddenOrigDrip != null && _hiddenOrigDrip.isPlaying) _hiddenOrigDrip.Stop();
                return;
            }

            // Build fresh drained basin + spiral staircase + West Spring Cistern under this Outer Room Oasis
            if (_cisternActive)
            {
                ResetTerrainCollisionBypass();
                TeardownCistern(restoreOrigOasis: true);
            }

            ActivateDrainedOuterOasis(outerOasis);
        }

        private void ActivateDrainedOuterOasis(Transform outerOasis)
        {
            try
            {
                _boundOuterOasis = outerOasis;
                Transform cullable = outerOasis.Find("_CULLABLE") ?? outerOasis;

                // 1. Capture native material references BEFORE hiding original Oasis floor/pool
                Material nativeMaster = TravelMementoDisplay.FindNativeMaterial(cullable, "Bequest__MasterMaterial")
                                        ?? TravelMementoDisplay.FindNativeMaterial(null, "Bequest__MasterMaterial");

                Material origSandstoneFloorMat = null;
                Material origTerracottaMat = null;

                _hiddenOrigObjects.Clear();

                void SuppressOrig(Transform t)
                {
                    if (t == null) return;
                    var go = t.gameObject;
                    _hiddenOrigObjects.Add(go);
                    go.SetActive(false);
                }

                Transform origFloorTf = cullable.Find("Custom floor");
                if (origFloorTf != null)
                {
                    var mr = origFloorTf.GetComponent<MeshRenderer>();
                    if (mr != null)
                    {
                        var mats = mr.sharedMaterials;
                        for (int i = 0; i < mats.Length; i++)
                        {
                            var m = mats[i];
                            if (m == null || string.IsNullOrEmpty(m.name)) continue;
                            if (origSandstoneFloorMat == null && m.name.IndexOf("sandstone_floor", StringComparison.OrdinalIgnoreCase) >= 0)
                                origSandstoneFloorMat = m;
                            else if (origTerracottaMat == null && m.name.IndexOf("inlay_terracotta", StringComparison.OrdinalIgnoreCase) >= 0)
                                origTerracottaMat = m;
                        }
                    }
                    SuppressOrig(origFloorTf);
                }

                // Hide the uncut floor's inverted-hull outline and the full mirage_pool (mesh, inverted-hull black
                // outline, ink lines, and motes) so no jet-black pool/turtle silhouettes remain over the stairwell.
                SuppressOrig(cullable.Find("OUT_Custom floor"));
                SuppressOrig(cullable.Find("Custom mirage_pool"));
                SuppressOrig(cullable.Find("OUT_Custom mirage_pool"));
                SuppressOrig(cullable.Find("INK_Custom mirage_pool"));
                SuppressOrig(cullable.Find("CotR_OasisMirageMotes"));
                SuppressOrig(cullable.Find("CotR_OasisWaterFx"));

                // Also disable the original solid floor & pool colliders under _COLLIDERS so the stairwell opening is passable.
                Transform origColliders = outerOasis.Find("_COLLIDERS");
                if (origColliders != null)
                {
                    SuppressOrig(origColliders.Find("Custom floor Collider"));
                    SuppressOrig(origColliders.Find("Custom mirage_pool Collider"));
                }

                // Silence the Oasis water drip loop on this dry Outer Room instance
                Transform dripTf = outerOasis.Find("CotR_OasisWaterDrip") ?? cullable.Find("CotR_OasisWaterDrip");
                if (dripTf != null)
                {
                    var src = dripTf.GetComponent<AudioSource>();
                    if (src != null)
                    {
                        _hiddenOrigDrip = src;
                        src.Stop();
                        src.mute = true;
                    }
                }

                // Shift Oasis's turquoise caustic pool light to warm rose-amber drought glow
                var lights = cullable.GetComponentsInChildren<Light>(true);
                for (int i = 0; i < lights.Length; i++)
                {
                    var l = lights[i];
                    if (l == null || l.type != LightType.Point) continue;
                    if (l.color.b > l.color.r + 0.08f && l.color.g > l.color.r + 0.08f)
                    {
                        _tintedPoolLight = l;
                        _origPoolLightColor = l.color;
                        _origPoolLightIntensity = l.intensity;
                        l.color = new Color(0.95f, 0.72f, 0.56f, 1f);
                        l.intensity = Mathf.Max(0.18f, l.intensity * 0.85f);
                        break;
                    }
                }

                // 2. Spawn root container directly under outerOasis (so it matches Outer Room rotation automatically!)
                var root = new GameObject("CotR_WestSpringCisternRoot");
                root.transform.SetParent(outerOasis, false);
                root.transform.localPosition = Vector3.zero;
                root.transform.localRotation = Quaternion.identity;
                root.transform.localScale = Vector3.one;
                _cisternRootGo = root;

                int lightLayer = LayerMask.NameToLayer("Light Layer 1");
                if (lightLayer < 0) lightLayer = 0;
                int noLightLayer = LayerMask.NameToLayer("NO LIGHT");
                if (noLightLayer < 0) noLightLayer = lightLayer;
                Material outlineMat = TravelMementoDisplay.FindNativeMaterial(cullable, "Outline")
                                      ?? TravelMementoDisplay.FindNativeMaterial(null, "Outline");

                // 3. Build Drained Oasis Floor (with clean octagonal cutout for the spiral stairwell) + MeshCollider
                var floorParsed = GetOrLoadObj(ObjDrainedFloor, buildOutline: false, buildInk: false);
                if (floorParsed != null && floorParsed.Mesh != null)
                {
                    var floorGo = new GameObject("CotR_OasisDrainedFloor");
                    floorGo.transform.SetParent(root.transform, false);
                    floorGo.layer = lightLayer;
                    var mf = floorGo.AddComponent<MeshFilter>();
                    mf.sharedMesh = floorParsed.Mesh;
                    var mr = floorGo.AddComponent<MeshRenderer>();
                    mr.sharedMaterials = BuildMaterialArray(floorParsed.Materials, nativeMaster, origSandstoneFloorMat, origTerracottaMat);
                    var mc = floorGo.AddComponent<MeshCollider>();
                    mc.sharedMesh = floorParsed.Mesh;
                }

                // 4a. Build Architectural Masonry (Spiral Stairs, Carved Arches, Columns, Dais, Pedestal, Sluice) + OUT_* + INK_*!
                var cisternParsed = GetOrLoadObj(ObjCisternVisual, buildOutline: true, buildInk: true, outlineWidth: 0.012f, inkAngleDeg: 38f, inkWidth: 0.0042f);
                if (cisternParsed != null && cisternParsed.Mesh != null)
                {
                    var visGo = new GameObject("CotR_WestSpringCisternMesh");
                    visGo.transform.SetParent(root.transform, false);
                    visGo.layer = lightLayer;
                    visGo.AddComponent<MeshFilter>().sharedMesh = cisternParsed.Mesh;
                    visGo.AddComponent<MeshRenderer>().sharedMaterials = BuildMaterialArray(cisternParsed.Materials, nativeMaster, origSandstoneFloorMat, origTerracottaMat);
                    AttachOutlineAndInk(visGo.transform, cisternParsed, outlineMat, noLightLayer);
                }

                // 4b. Build Organic Karst Grotto Shell, Stalactites, Stalagmites, Boulders, Oasis Roots & Dry Silt + OUT_*!
                var cavernParsed = GetOrLoadObj(ObjCisternCavern, buildOutline: true, buildInk: false, outlineWidth: 0.015f);
                if (cavernParsed != null && cavernParsed.Mesh != null)
                {
                    var cavGo = new GameObject("CotR_WestSpringCisternCavern");
                    cavGo.transform.SetParent(root.transform, false);
                    cavGo.layer = lightLayer;
                    cavGo.AddComponent<MeshFilter>().sharedMesh = cavernParsed.Mesh;
                    cavGo.AddComponent<MeshRenderer>().sharedMaterials = BuildMaterialArray(cavernParsed.Materials, nativeMaster, origSandstoneFloorMat, origTerracottaMat);
                    AttachOutlineAndInk(cavGo.transform, cavernParsed, outlineMat, noLightLayer);
                }

                // 4c. Build Curving Subterranean Underground River Ribbon (Base Water + Scrolling Stylized Ripples + Pier/Rock Foam!)
                var riverParsed = GetOrLoadObj(ObjCisternRiver, buildOutline: false, buildInk: false);
                if (riverParsed != null && riverParsed.Mesh != null)
                {
                    var rivGo = new GameObject("CotR_WestSpringCisternRiver");
                    rivGo.transform.SetParent(root.transform, false);
                    rivGo.layer = lightLayer;
                    rivGo.AddComponent<MeshFilter>().sharedMesh = riverParsed.Mesh;
                    var rivMr = rivGo.AddComponent<MeshRenderer>();
                    rivMr.sharedMaterials = BuildMaterialArray(riverParsed.Materials, nativeMaster, origSandstoneFloorMat, origTerracottaMat);
                    rivMr.shadowCastingMode = ShadowCastingMode.Off;
                    rivMr.receiveShadows = false;
                }

                // 5. Build Dedicated Smooth Helical Ramp & Perimeter Collision Shell
                var colParsed = GetOrLoadObj(ObjCisternCollider, buildOutline: false, buildInk: false);
                if (colParsed != null && colParsed.Mesh != null)
                {
                    var colGo = new GameObject("CotR_WestSpringCisternCollider");
                    colGo.transform.SetParent(root.transform, false);
                    colGo.layer = 0; // Default walkable collision layer
                    var mc = colGo.AddComponent<MeshCollider>();
                    mc.sharedMesh = colParsed.Mesh;
                }

                // 6. Attach Shrine-inspired Chiaroscuro lighting rig, volumetric oculus sunbeam, dust motes,
                //    vanilla Blue Prince storytelling props + live candle flames, Cavern Wind ambience,
                //    chalk wall scribbling, and the Sunken Aqueduct Found Floorplan on the central pedestal!
                BuildCisternLights(root.transform);
                BuildOculusGodRay(root.transform);
                BuildDroughtDustMotes(root.transform);
                BuildVanillaCisternProps(root.transform, nativeMaster, outlineMat, lightLayer, noLightLayer);
                BuildCisternAmbience(root.transform);
                BuildCisternWallScribbling(root.transform);
                BuildAqueductFloorplanProp(root.transform, nativeMaster, outlineMat);
                BuildNativeSpiralPathway(root.transform);
                _outdoorLightsGo = GameObject.Find("/DAY/Outdoor Lights");

                _cisternActive = true;
                Physics.SyncTransforms();
                ExpansionCore.DebugInfo($"[WestSpringCistern] Activated Drained Outer Oasis & West Spring Cistern under '{outerOasis.name}' at {outerOasis.position}.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[WestSpringCistern] Failed activating drained Outer Oasis: {ex}");
            }
        }

        private void TeardownCistern(bool restoreOrigOasis)
        {
            if (_aqueductPlanGo != null)
            {
                var planCol = _aqueductPlanGo.GetComponent<Collider>();
                if (planCol != null)
                    BluePrinceFramework.Interaction.WorldInteractionService.Instance.Unregister(planCol);
            }
            _aqueductPlanGo = null;
            _riverBounceLight = null;

            if (_stairPathway != null)
            {
                try
                {
                    var mgr = PathwayManager.Instance;
                    if (mgr != null && mgr.Pathways != null)
                        mgr.Pathways.Remove(_stairPathway);
                    if (_stairPathway.gameObject != null)
                        _stairPathway.gameObject.SetActive(false);
                }
                catch { }
                _stairPathway = null;
            }

            if (_cisternRootGo != null)
            {
                Object.Destroy(_cisternRootGo);
                _cisternRootGo = null;
            }
            try { PathwayManager.CleanPathways(); } catch { }

            if (restoreOrigOasis)
            {
                for (int i = 0; i < _hiddenOrigObjects.Count; i++)
                {
                    var go = _hiddenOrigObjects[i];
                    if (go != null) go.SetActive(true);
                }
                if (_hiddenOrigDrip != null)
                {
                    _hiddenOrigDrip.mute = false;
                    if (!_hiddenOrigDrip.isPlaying) _hiddenOrigDrip.Play();
                }
                if (_tintedPoolLight != null)
                {
                    _tintedPoolLight.color = _origPoolLightColor;
                    _tintedPoolLight.intensity = _origPoolLightIntensity;
                }
            }

            _hiddenOrigObjects.Clear();
            _hiddenOrigDrip = null;
            _tintedPoolLight = null;
            _boundOuterOasis = null;
            _cisternActive = false;
            _wasInCistern = false;
        }

        private void BuildCisternLights(Transform root)
        {
            // Light 0a: Soft warm lip light right inside the upper octagonal opening so top spiral steps read clearly
            AddPointLight(root, "CotR_CisternShaftLipLight", new Vector3(0f, -0.32f, 0.20f),
                new Color(0.98f, 0.84f, 0.70f, 1f), intensity: 0.56f, range: 4.5f);

            // Light 0b: Warm upper stairwell glow right below the drained basin rim so the spiral steps invite descent!
            AddPointLight(root, "CotR_CisternShaftTopLight", new Vector3(0f, -1.15f, 0.20f),
                new Color(0.96f, 0.80f, 0.66f, 1f), intensity: 0.46f, range: 5.5f);

            // Light 1: Warm sandstone shaft light halfway down the spiral stairwell
            AddPointLight(root, "CotR_CisternShaftLight", new Vector3(0f, -2.95f, 0.20f),
                new Color(0.95f, 0.78f, 0.62f, 1f), intensity: 0.52f, range: 7.0f);

            // Light 2: Warm amber lantern pool at the arched entrance portal (sitting on entry_lantern_plinth)
            AddPointLight(root, "CotR_CisternEntryLanternLight", new Vector3(-0.72f, -4.65f, 2.50f),
                new Color(1.0f, 0.72f, 0.38f, 1f), intensity: 0.52f, range: 5.0f);

            // Light 3: Hero focused Pink-Drought Sunbeam SpotLight pouring down from the recessed karst oculus onto the central Blackprint pedestal!
            var spotGo = new GameObject("CotR_CisternOculusSpot");
            spotGo.transform.SetParent(root, false);
            spotGo.transform.localPosition = new Vector3(0.12f, -1.48f, 6.63f);
            spotGo.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            var spot = spotGo.AddComponent<Light>();
            spot.type = LightType.Spot;
            spot.spotAngle = 64f;
            spot.color = new Color(0.98f, 0.82f, 0.68f, 1f);
            spot.intensity = 1.65f;
            spot.range = 9.5f;
            spot.shadows = LightShadows.None;

            // Light 4: Shrine-inspired cool cerulean-slate subterranean cavern fill (creates rich warm-vs-cool chiaroscuro!)
            AddPointLight(root, "CotR_CisternCavernCoolFill", new Vector3(0.35f, -2.65f, 6.10f),
                new Color(0.36f, 0.58f, 0.80f, 1f), intensity: 0.55f, range: 11.0f);

            // Light 5: Subtle cool cavern ceiling bounce so stalactites & ruined sandstone vault ribs silhouette clearly
            AddPointLight(root, "CotR_CisternDomeBounce", new Vector3(0f, -4.10f, 6.45f),
                new Color(0.42f, 0.58f, 0.78f, 1f), intensity: 0.30f, range: 9.0f);

            // Light 6: Warm amber explorer's lamp & candle glow on the NW offering ledge (softly grazing "Count your Blessings"!)
            AddPointLight(root, "CotR_CisternNwLanternLight", new Vector3(-2.50f, -4.35f, 9.18f),
                new Color(1.0f, 0.70f, 0.36f, 1f), intensity: 0.48f, range: 4.8f);

            // Light 7: Subtle warm accent light picking out the East iron aqueduct sluice & explorer's supply corner
            AddPointLight(root, "CotR_CisternEastSluiceLight", new Vector3(2.80f, -4.60f, 6.75f),
                new Color(0.98f, 0.68f, 0.36f, 1f), intensity: 0.36f, range: 4.5f);

            // Light 8: Cool slate-blue subterranean river bounce hovering over the curving water (tighter range so deep tunnel falls into shadow)
            _riverBounceLight = AddPointLight(root, "CotR_CisternRiverBounceLight", new Vector3(7.30f, -5.65f, 6.45f),
                new Color(0.26f, 0.54f, 0.78f, 1f), intensity: 0.62f, range: 7.4f);

            // Light 9: Subtle cool rim light at the receding culvert arch (reveals tunnel continuing past arch before dropping into pitch shadow)
            AddPointLight(root, "CotR_CisternRiverDepthLight", new Vector3(9.10f, -5.15f, 9.25f),
                new Color(0.18f, 0.38f, 0.62f, 1f), intensity: 0.28f, range: 6.2f);
        }

        private static void BuildOculusGodRay(Transform root)
        {
            // Subtle volumetric sunlight shaft cone slanting down from the karst oculus onto the central Blackprint pedestal (inspired by Shrine's Fake Vol 1!)
            try
            {
                if (_godRayMesh == null)
                {
                    const int segs = 18;
                    const float rTop = 0.56f;
                    const float rBot = 1.38f;
                    const float h = 3.55f;
                    var verts = new Vector3[(segs + 1) * 2];
                    var colors = new Color[(segs + 1) * 2];
                    var tris = new int[segs * 12];
                    for (int i = 0; i <= segs; i++)
                    {
                        float a = (i / (float)segs) * Mathf.PI * 2f;
                        float ca = Mathf.Cos(a);
                        float sa = Mathf.Sin(a);
                        verts[i * 2] = new Vector3(ca * rTop, 0f, sa * rTop);
                        verts[i * 2 + 1] = new Vector3(ca * rBot, -h, sa * rBot);
                        // Soft ethereal dusty sunlight shaft fading cleanly to 0 at floor
                        colors[i * 2] = new Color(0.98f, 0.84f, 0.70f, 0.042f);
                        colors[i * 2 + 1] = new Color(0.98f, 0.84f, 0.70f, 0.0f);
                    }
                    int ti = 0;
                    for (int i = 0; i < segs; i++)
                    {
                        int a0 = i * 2, a1 = i * 2 + 1, b0 = (i + 1) * 2, b1 = (i + 1) * 2 + 1;
                        // Double-sided tapered cone
                        tris[ti++] = a0; tris[ti++] = b0; tris[ti++] = b1;
                        tris[ti++] = a0; tris[ti++] = b1; tris[ti++] = a1;
                        tris[ti++] = a0; tris[ti++] = b1; tris[ti++] = b0;
                        tris[ti++] = a0; tris[ti++] = a1; tris[ti++] = b1;
                    }
                    _godRayMesh = new Mesh { name = "CotR_CisternGodRayCone", hideFlags = HideFlags.DontUnloadUnusedAsset };
                    _godRayMesh.vertices = verts;
                    _godRayMesh.colors = colors;
                    _godRayMesh.triangles = tris;
                    _godRayMesh.RecalculateBounds();
                }

                if (_godRayMat == null)
                {
                    var sh = Shader.Find("Legacy Shaders/Particles/Additive") ?? Shader.Find("Sprites/Default");
                    if (sh == null) return;
                    _godRayMat = new Material(sh) { name = "CotR_CisternGodRayMat", hideFlags = HideFlags.DontUnloadUnusedAsset };
                    if (_godRayMat.HasProperty("_TintColor"))
                        _godRayMat.SetColor("_TintColor", new Color(0.45f, 0.39f, 0.34f, 0.30f));
                }

                var go = new GameObject("CotR_CisternGodRay");
                go.transform.SetParent(root, false);
                go.transform.localPosition = new Vector3(0.12f, -1.28f, 6.63f);
                go.transform.localRotation = Quaternion.Euler(3.5f, 0f, -2.5f);
                go.AddComponent<MeshFilter>().sharedMesh = _godRayMesh;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = _godRayMat;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[WestSpringCistern] God-ray note: {ex.Message}");
            }
        }

        // --------------------------------------------------------------------
        // Authentic Vanilla Blue Prince Storytelling Props & Live Candle Flames
        // --------------------------------------------------------------------

        private static void EnsureSharedMeshesCached()
        {
            if (_sharedMeshScanned) return;
            _sharedMeshScanned = true;
            try
            {
                var all = Resources.FindObjectsOfTypeAll<Mesh>();
                for (int i = 0; i < all.Length; i++)
                {
                    var m = all[i];
                    if (m != null && !string.IsNullOrEmpty(m.name) && !_sharedMeshCache.ContainsKey(m.name))
                        _sharedMeshCache[m.name] = m;
                }
            }
            catch { }
        }

        private static (Mesh Main, Mesh Out) ResolveVanillaPropMesh(Transform engines, string meshName, string roomFallback = null)
        {
            EnsureSharedMeshesCached();
            if (_sharedMeshCache.TryGetValue(meshName, out var mainM) && mainM != null)
            {
                _sharedMeshCache.TryGetValue("OUT_" + meshName, out var outM);
                return (mainM, outM);
            }
            if (engines != null && !string.IsNullOrEmpty(roomFallback))
            {
                try
                {
                    return GameBridge.LoadVanillaMesh(engines, roomFallback, meshName);
                }
                catch { }
            }
            return (null, null);
        }

        private static void BuildVanillaCisternProps(
            Transform root,
            Material master,
            Material outlineMat,
            int lightLayer,
            int noLightLayer)
        {
            try
            {
                var propsRoot = new GameObject("CotR_CisternVanillaProps");
                propsRoot.transform.SetParent(root, false);

                var enginesGo = ExpansionSceneCache.GetRoomEngines();
                Transform engines = enginesGo != null ? enginesGo.transform : null;

                // Resolve one-shot vanilla live flame template for explorer's lanterns & candles (zero per-frame lookup)
                GameObject candleFlameTemplate =
                    GameObject.Find("/TERRAIN/SOUTH SECTOR/_CLIFF AREA/_CLIFF TO CULL/DRIVE TUNNEL/BAKE LAYERS/L16  cast recieve/DRIVE TUNNEL 3/ROOM 5/Ornate Standing Candle_1/Candle Trigger/Candle Flame (1)")
                    ?? GameObject.Find("/UNDERGROUND/Candle Room/_CULLABLE - candle room/_GAMEPLAY/STEPS/Candle Step (2)/Ornate Standing Candle 1/Candle Trigger/Candle Flame (1)");

                void SpawnProp(
                    string label,
                    string meshName,
                    string roomFallback,
                    Vector3 surfacePos,
                    float yawDeg,
                    float scale,
                    Color tint,
                    float pitchDeg = 0f,
                    float rollDeg = 0f,
                    bool addCollider = false,
                    bool addFlameAtTop = false)
                {
                    var (m, om) = ResolveVanillaPropMesh(engines, meshName, roomFallback);
                    if (m == null) return;

                    var go = new GameObject("CotR_Prop_" + label);
                    go.layer = lightLayer;
                    go.transform.SetParent(propsRoot.transform, false);
                    Quaternion rot = Quaternion.Euler(pitchDeg, yawDeg, rollDeg);
                    go.transform.localRotation = rot;
                    go.transform.localScale = Vector3.one * scale;
                    // Mathematically ground every prop flush on surfacePos using real mesh bounds (accounting for tilt when pitched/rolled!)
                    var b = m.bounds;
                    if (Mathf.Abs(pitchDeg) > 0.01f || Mathf.Abs(rollDeg) > 0.01f)
                    {
                        ComputeRotatedBounds(b, rot, out float minRotY, out Vector3 rotCenter);
                        go.transform.localPosition = new Vector3(
                            surfacePos.x - rotCenter.x * scale,
                            surfacePos.y - minRotY * scale,
                            surfacePos.z - rotCenter.z * scale);
                    }
                    else
                    {
                        float yOff = -b.min.y * scale;
                        go.transform.localPosition = new Vector3(surfacePos.x, surfacePos.y + yOff, surfacePos.z);
                    }

                    go.AddComponent<MeshFilter>().sharedMesh = m;
                    var mr = go.AddComponent<MeshRenderer>();
                    mr.sharedMaterial = GetOrCreatePropMaterial(master, label + "_" + meshName, tint);

                    if (om != null && outlineMat != null)
                    {
                        var ogo = new GameObject("OUT_" + label);
                        ogo.layer = noLightLayer;
                        ogo.transform.SetParent(go.transform, false);
                        ogo.AddComponent<MeshFilter>().sharedMesh = om;
                        ogo.AddComponent<MeshRenderer>().sharedMaterial = outlineMat;
                    }

                    if (addCollider)
                    {
                        var bc = go.AddComponent<BoxCollider>();
                        bc.center = b.center;
                        bc.size = b.size;
                    }

                    if (addFlameAtTop && candleFlameTemplate != null)
                    {
                        var fgo = Object.Instantiate(candleFlameTemplate, go.transform, false);
                        fgo.name = "CotR_CandleFlame";
                        fgo.transform.localPosition = new Vector3(b.center.x, b.max.y + 0.02f, b.center.z);
                        fgo.transform.localRotation = Quaternion.identity;
                        fgo.transform.localScale = Vector3.one * (0.65f / Mathf.Max(0.25f, scale));
                        StripVanillaScriptsAndColliders(fgo);
                        // Strip extra PointLights on cloned flames so we keep our calibrated light budget clean!
                        var lts = fgo.GetComponentsInChildren<Light>(true);
                        for (int li = 0; li < lts.Length; li++) Object.DestroyImmediate(lts[li]);
                        var pss = fgo.GetComponentsInChildren<ParticleSystem>(true);
                        for (int pi = 0; pi < pss.Length; pi++) pss[pi]?.Play(true);
                        fgo.SetActive(true);
                    }
                }

                Color cBrassDark = new Color(0.38f, 0.30f, 0.16f, 1f);
                Color cTerracotta = new Color(0.42f, 0.26f, 0.22f, 1f);
                Color cClayPale = new Color(0.30f, 0.29f, 0.27f, 1f);
                Color cWoodDamp = new Color(0.28f, 0.21f, 0.15f, 1f);
                Color cWaxCream = new Color(0.62f, 0.56f, 0.46f, 1f);

                // 1. Entry Portal Left Plinth: vintage Miners Lamp greeting player out of the spiral stairs
                SpawnProp("EntryLamp", "Miners Lamp", null, new Vector3(-0.72f, -5.16f, 2.48f), 28f, 1.15f, cBrassDark, addFlameAtTop: false);

                // 2. NW Carved Offering Ledge (directly beneath "Count your Blessings"): Miners Lamp + asymmetric candle vigil!
                //    Ledge cap top (Y=-4.85) spans apothem 3.59m (SE lip) to 4.21m (NW ashlar wall); center props at apothem ~3.83..3.94m.
                SpawnProp("NwLamp", "Miners Lamp", null, new Vector3(-2.56f, -4.85f, 9.43f), 148f, 1.12f, cBrassDark);
                SpawnProp("NwCandleA", "Candle A", "Chapel", new Vector3(-2.94f, -4.85f, 9.08f), 15f, 0.95f, cWaxCream, addFlameAtTop: true);
                SpawnProp("NwCandleB", "Candle B", "Throne Room", new Vector3(-2.98f, -4.85f, 8.89f), 62f, 1.05f, cWaxCream, addFlameAtTop: true);
                SpawnProp("NwCandleC", "Candle C", "Throne Room", new Vector3(-2.76f, -4.85f, 9.14f), -40f, 0.90f, cWaxCream, addFlameAtTop: true);

                // 3. West Flat-Topped Rock Shelf: small melted candle pair seated flush on boulder_0 top (Y = -5.11)
                SpawnProp("WestCandle1", "Candle B", "Throne Room", new Vector3(-3.36f, -5.11f, 6.72f), 20f, 0.95f, cWaxCream, addFlameAtTop: true);
                SpawnProp("WestCandle2", "Candle C", "Throne Room", new Vector3(-3.52f, -5.11f, 6.86f), 85f, 0.90f, cWaxCream, addFlameAtTop: true);

                // 4. SW Ruined Column Vignette: shattered ancient Verra terracotta amphora & scattered shards + stone rubble
                //    (strictly clear of fallen_column_drum, boulder_1/2, puddle_west, and root System 1!)
                SpawnProp("BrokenVase", "Vase A BROKEN", null, new Vector3(-2.02f, -5.60f, 4.66f), 36f, 1.05f, cTerracotta, addCollider: true);
                SpawnProp("Shard03", "Vase A BROKEN BITS.03", null, new Vector3(-1.60f, -5.60f, 4.46f), 74f, 1.05f, cTerracotta);
                SpawnProp("Shard04", "Vase A BROKEN BITS.04", null, new Vector3(-2.06f, -5.60f, 4.18f), -22f, 1.05f, cTerracotta);
                SpawnProp("Shard05", "Vase A BROKEN BITS.05", null, new Vector3(-1.56f, -5.60f, 4.88f), 118f, 1.05f, cTerracotta);
                SpawnProp("SwDebris5", "Debris 5", null, new Vector3(-1.96f, -5.60f, 5.26f), 42f, 1.0f, cClayPale);
                SpawnProp("SwDebris2", "Debris 2", null, new Vector3(-3.26f, -5.60f, 5.44f), 110f, 1.1f, cClayPale);

                // 5. East Aqueduct Sluice & Explorer's Supply Alcove: angled wooden crate, leaning plank, clay pot & washed-up driftwood!
                //    All positions verified clear of boulder_3 (4.06, 5.73), stalagmite_5 (3.92, 3.97), col_7 & puddle_east (2.10, 5.50).
                SpawnProp("EastCrate", "Crates_B", null, new Vector3(3.08f, -5.60f, 4.92f), -26f, 0.95f, cWoodDamp, addCollider: true);
                SpawnProp("EastCrateLamp", "Miners Lamp", null, new Vector3(3.04f, -5.024f, 4.95f), -65f, 1.05f, cBrassDark);
                SpawnProp("EastPot", "Pot A", null, new Vector3(2.92f, -5.60f, 5.60f), 45f, 1.05f, cTerracotta, addCollider: true);
                SpawnProp("EastPlank", "Wood Plank C", null, new Vector3(2.641f, -5.60f, 4.506f), 64f, 0.85f, cWoodDamp, pitchDeg: 50f);
                SpawnProp("EastDriftA", "Debris WoodA", null, new Vector3(3.16f, -5.584f, 6.46f), 32f, 1.15f, cWoodDamp);
                SpawnProp("EastDriftB", "Debris WoodB", null, new Vector3(2.68f, -5.584f, 6.02f), -48f, 1.10f, cWoodDamp);

                // 6. NE Recessed Shadow Alcove: tall intact ancient Verra amphora tucked cleanly clear of stalagmites 8/9 & root System 3!
                SpawnProp("NeVaseA", "Vase A", null, new Vector3(2.22f, -5.60f, 9.08f), -35f, 1.02f, cTerracotta, addCollider: true);
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[WestSpringCistern] Vanilla props note: {ex.Message}");
            }
        }

        private static void ComputeRotatedBounds(Bounds b, Quaternion rot, out float minY, out Vector3 rotCenter)
        {
            Vector3 c = b.center;
            Vector3 e = b.extents;
            rotCenter = rot * c;
            minY = float.MaxValue;
            for (int ix = -1; ix <= 1; ix += 2)
            {
                for (int iy = -1; iy <= 1; iy += 2)
                {
                    for (int iz = -1; iz <= 1; iz += 2)
                    {
                        Vector3 corner = new Vector3(c.x + ix * e.x, c.y + iy * e.y, c.z + iz * e.z);
                        float y = (rot * corner).y;
                        if (y < minY) minY = y;
                    }
                }
            }
        }

        private static void StripVanillaScriptsAndColliders(GameObject go)
        {
            var fsms = go.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++) Object.DestroyImmediate(fsms[i]);
            var cols = go.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++) Object.DestroyImmediate(cols[i]);
        }

        private static Material GetOrCreatePropMaterial(Material master, string key, Color tint)
        {
            string cacheKey = "PROP_" + key;
            if (_matCache.TryGetValue(cacheKey, out var cached) && cached != null)
                return cached;

            Material mat;
            if (master != null)
            {
                mat = new Material(master) { name = "CotR_CisternProp_" + key, hideFlags = HideFlags.DontUnloadUnusedAsset };
                var solid = GetOrCreateSolidTexture(cacheKey, tint);
                if (mat.HasProperty("_ColorTex")) mat.SetTexture("_ColorTex", solid);
                if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", solid);
                if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);
                if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.white);
                if (mat.HasProperty("_SpecularOpacity")) mat.SetFloat("_SpecularOpacity", 0.04f);
                if (mat.HasProperty("_OpacityDirt")) mat.SetFloat("_OpacityDirt", 0.20f);
                // Keep _OpacityHashes = 0f (Hatches_Atlas is a decal sprite sheet, never uniform crosshatching!)
                if (mat.HasProperty("_OpacityHashes")) mat.SetFloat("_OpacityHashes", 0f);
                // CRITICAL: reset _RampOffset to 0f (vanilla Bequest_Dirty has _RampOffset=1100 which blows props out to solid white!)
                if (mat.HasProperty("_RampContrast")) mat.SetFloat("_RampContrast", 9f);
                if (mat.HasProperty("_RampOffset")) mat.SetFloat("_RampOffset", 0f);
                if (mat.HasProperty("_RampColor1")) mat.SetColor("_RampColor1", new Color(0.22f, 0.27f, 0.38f, 1f));
                if (mat.HasProperty("_RampColor2")) mat.SetColor("_RampColor2", Color.white);
            }
            else
            {
                mat = new Material(Shader.Find("Standard")) { name = "CotR_CisternProp_" + key, color = tint, hideFlags = HideFlags.DontUnloadUnusedAsset };
            }
            _matCache[cacheKey] = mat;
            return mat;
        }

        private static void AttachOutlineAndInk(Transform host, ParsedObjMesh parsed, Material outlineMat, int noLightLayer)
        {
            if (outlineMat == null || parsed == null) return;
            if (parsed.OutlineMesh != null)
            {
                var outGo = new GameObject("OUT_" + host.name);
                outGo.layer = noLightLayer;
                outGo.transform.SetParent(host, false);
                outGo.AddComponent<MeshFilter>().sharedMesh = parsed.OutlineMesh;
                var mr = outGo.AddComponent<MeshRenderer>();
                mr.sharedMaterial = outlineMat;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;
            }
            if (parsed.InkMesh != null)
            {
                var inkGo = new GameObject("INK_" + host.name);
                inkGo.layer = noLightLayer;
                inkGo.transform.SetParent(host, false);
                inkGo.AddComponent<MeshFilter>().sharedMesh = parsed.InkMesh;
                var mr = inkGo.AddComponent<MeshRenderer>();
                mr.sharedMaterial = outlineMat;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;
            }
        }

        // --------------------------------------------------------------------
        // Reward 1 & 2: Chalk Wall Scribbling & Sunken Aqueduct Found Floorplan
        // --------------------------------------------------------------------

        private static void BuildCisternWallScribbling(Transform root)
        {
            try
            {
                if (_scribbleTex == null)
                    _scribbleTex = LoadEmbeddedTexture(TexWallScribble, "CotR_CisternWallScribbleTex");
                if (_scribbleTex == null) return;

                if (_scribbleMat == null)
                {
                    var sh = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Transparent");
                    if (sh == null) return;
                    _scribbleMat = new Material(sh)
                    {
                        name = "CotR_CisternWallScribbleMat",
                        mainTexture = _scribbleTex,
                        color = new Color(0.92f, 0.88f, 0.82f, 0.88f),
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                }

                var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
                quad.name = "CotR_CisternWallScribble";
                quad.transform.SetParent(root, false);
                // Flush 2.2 cm in front of the NW dark-limestone wall panel (left of the pedestal), facing SE toward chamber center
                quad.transform.localPosition = CisternNwWallScribbleLocal;
                quad.transform.localRotation = CisternNwWallScribbleRot;
                quad.transform.localScale = new Vector3(2.36f, 1.18f, 1f);

                var col = quad.GetComponent<Collider>();
                if (col != null) Object.Destroy(col);

                var mr = quad.GetComponent<MeshRenderer>();
                if (mr != null)
                {
                    mr.sharedMaterial = _scribbleMat;
                    mr.shadowCastingMode = ShadowCastingMode.Off;
                    mr.receiveShadows = false;
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[WestSpringCistern] Wall scribbling note: {ex.Message}");
            }
        }

        private void BuildAqueductFloorplanProp(Transform root, Material master, Material outlineMat)
        {
            if (OrindianCastleGrid.IsOrindianRoomUnlocked("sunken_aqueduct"))
            {
                _aqueductPlanGo = null;
                return;
            }

            try
            {
                var host = new GameObject(AqueductPlanTag);
                host.transform.SetParent(root, false);
                host.transform.localPosition = CisternPedestalTopLocal;
                host.transform.localRotation = Quaternion.Euler(0f, 8f, 0f);
                host.transform.localScale = Vector3.one;

                int lightLayer = LayerMask.NameToLayer("Light Layer 1");
                if (lightLayer < 0) lightLayer = 0;
                int noLightLayer = LayerMask.NameToLayer("NO LIGHT");
                if (noLightLayer < 0) noLightLayer = lightLayer;

                if (_aqueductCardTex == null)
                    _aqueductCardTex = LoadEmbeddedTexture(TexAqueductCard, "CotR_SunkenAqueductCardTex");

                // 1. Clone vanilla unrolled blue architectural blueprint scroll (preserving both
                //    Bequest__MasterMaterial + Bequest__SketchInvert materials and OUT_Blueprint Unrolled A!)
                Transform vanillaScrollTpl = FindVanillaFoundFloorplanBlueprintTemplate();
                float flatSheetTopY = 0.016f;
                if (vanillaScrollTpl != null)
                {
                    var scrollGo = Object.Instantiate(vanillaScrollTpl.gameObject, host.transform, false);
                    scrollGo.name = "BlueprintScrollVisual";
                    StripVanillaRuntimeComponents(scrollGo);
                    ActivateHierarchyAndFixLayers(scrollGo.transform, lightLayer, noLightLayer);

                    // Match vanilla Court Cliff Plan proportions (~0.36m deep x 0.10m tall x 0.64m wide),
                    // sized cleanly inside the 0.85m inset bronze pedestal plate with rolled edge at +Z.
                    var scrollScale = new Vector3(0.28f, 0.44f, 0.58f);
                    scrollGo.transform.localRotation = Quaternion.Euler(0f, -90f, 0f);
                    scrollGo.transform.localScale = scrollScale;

                    var smf = scrollGo.GetComponent<MeshFilter>();
                    if (smf != null && smf.sharedMesh != null)
                    {
                        var b = smf.sharedMesh.bounds;
                        // Under Y = -90 deg: local +X -> host +Z, local +Z -> host -X.
                        Vector3 localCenter = new Vector3(b.center.x * scrollScale.x, b.min.y * scrollScale.y, b.center.z * scrollScale.z);
                        Vector3 rotatedOffset = scrollGo.transform.localRotation * localCenter;
                        scrollGo.transform.localPosition = new Vector3(-rotatedOffset.x, -rotatedOffset.y + 0.002f, -rotatedOffset.z);
                    }
                    else
                    {
                        scrollGo.transform.localPosition = new Vector3(0f, 0.002f, 0f);
                    }
                }
                else
                {
                    ExpansionCore.Log.Warning("[WestSpringCistern] Could not find vanilla 'Blueprint Unrolled A' template; spawning floorplan card directly.");
                    flatSheetTopY = 0.008f;
                }

                // 2. Spawn the Sunken Aqueduct Found Floorplan card resting on top of the unrolled blueprint
                //    (matching vanilla Court Cliff Plan's FOUND FLOORPLAN Plane + Sprites/Diffuse material).
                Transform vanillaCardTpl = FindVanillaFoundFloorplanCardTemplate();
                GameObject cardGo;
                MeshRenderer cardMr;
                if (vanillaCardTpl != null)
                {
                    cardGo = Object.Instantiate(vanillaCardTpl.gameObject, host.transform, false);
                    cardGo.name = "AqueductFloorplanCard";
                    StripVanillaRuntimeComponents(cardGo);
                    cardGo.SetActive(true);
                    cardGo.layer = lightLayer;
                    cardMr = cardGo.GetComponent<MeshRenderer>();
                }
                else
                {
                    cardGo = GameObject.CreatePrimitive(PrimitiveType.Plane);
                    cardGo.name = "AqueductFloorplanCard";
                    cardGo.transform.SetParent(host.transform, false);
                    cardGo.layer = lightLayer;
                    var planeCol = cardGo.GetComponent<Collider>();
                    if (planeCol != null) Object.Destroy(planeCol);
                    cardMr = cardGo.GetComponent<MeshRenderer>();
                }

                if (cardMr != null)
                {
                    if (_aqueductCardMat == null)
                    {
                        var srcMat = cardMr.sharedMaterial;
                        if (srcMat != null)
                        {
                            _aqueductCardMat = new Material(srcMat)
                            {
                                name = "CotR_AqueductFloorplanCardMat",
                                hideFlags = HideFlags.DontUnloadUnusedAsset
                            };
                        }
                        else
                        {
                            var spriteShader = Shader.Find("Sprites/Diffuse") ?? Shader.Find("Unlit/Texture") ?? Shader.Find("Standard");
                            _aqueductCardMat = new Material(spriteShader)
                            {
                                name = "CotR_AqueductFloorplanCardMat",
                                hideFlags = HideFlags.DontUnloadUnusedAsset
                            };
                        }
                    }

                    if (_aqueductCardTex != null)
                    {
                        _aqueductCardMat.mainTexture = _aqueductCardTex;
                        if (_aqueductCardMat.HasProperty("_MainTex")) _aqueductCardMat.SetTexture("_MainTex", _aqueductCardTex);
                        if (_aqueductCardMat.HasProperty("_ColorTex")) _aqueductCardMat.SetTexture("_ColorTex", _aqueductCardTex);
                    }
                    if (_aqueductCardMat.HasProperty("_Color")) _aqueductCardMat.SetColor("_Color", Color.white);
                    if (_aqueductCardMat.HasProperty("_RendererColor")) _aqueductCardMat.SetColor("_RendererColor", Color.white);

                    cardMr.sharedMaterial = _aqueductCardMat;
                    cardMr.shadowCastingMode = ShadowCastingMode.Off;
                    cardMr.receiveShadows = false;
                    cardMr.enabled = true;
                }

                // Plane is 10x10m; 0.026 scale = 0.26m x 0.26m square card centered on the flat unrolled sheet
                // slightly forward (-Z) of the rolled cylinder at the back edge, facing the approaching player.
                cardGo.transform.localPosition = new Vector3(0f, flatSheetTopY, -0.030f);
                cardGo.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
                cardGo.transform.localScale = new Vector3(0.026f, 0.026f, 0.026f);

                // Generous clickable BoxCollider covering the entire blueprint + floorplan card
                var box = host.AddComponent<BoxCollider>();
                box.isTrigger = false;
                box.center = new Vector3(0f, 0.08f, 0f);
                box.size = new Vector3(0.70f, 0.22f, 0.46f);

                _aqueductPlanGo = host;
                BluePrinceFramework.Interaction.WorldInteractionService.Instance.Register(
                    new BluePrinceFramework.Interaction.DelegateWorldInteractable(
                        box,
                        maxDistance: 3.8f,
                        onClick: ClaimSunkenAqueductFloorplan,
                        canInteract: () => _cisternActive,
                        allowKeyE: true));
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[WestSpringCistern] Failed spawning Sunken Aqueduct floorplan prop: {ex.Message}");
            }
        }

        private static Transform FindVanillaFoundFloorplanBlueprintTemplate()
        {
            var terrain = ExpansionSceneCache.GetTerrainRoot();
            if (terrain != null)
            {
                var found = terrain.transform.Find("_GAMEPLAY (terrain)/Court Cliff Plan/Blueprint Unrolled A 2 (1)");
                if (found != null) return found;
            }

            var uiCam = GameObject.Find("/UI OVERLAY CAM");
            if (uiCam != null)
            {
                var found = uiCam.transform.Find("UI Documents/MINI MENUS/Throne Room Find - menu/Blueprint Unrolled A 2");
                if (found != null) return found;
            }

            return null;
        }

        private static Transform FindVanillaFoundFloorplanCardTemplate()
        {
            var terrain = ExpansionSceneCache.GetTerrainRoot();
            if (terrain != null)
            {
                var found = terrain.transform.Find("_GAMEPLAY (terrain)/Court Cliff Plan/Throne Room Find - menu/FOUND FLOORPLAN");
                if (found != null) return found;
            }
            return null;
        }

        private static void StripVanillaRuntimeComponents(GameObject go)
        {
            if (go == null) return;
            var fsms = go.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++)
            {
                if (fsms[i] != null) Object.Destroy(fsms[i]);
            }
            var cols = go.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++)
            {
                if (cols[i] != null) Object.Destroy(cols[i]);
            }
        }

        private static void ActivateHierarchyAndFixLayers(Transform root, int lightLayer, int noLightLayer)
        {
            if (root == null) return;
            root.gameObject.SetActive(true);
            bool isOutline = root.name.StartsWith("OUT_", StringComparison.OrdinalIgnoreCase);
            root.gameObject.layer = isOutline ? noLightLayer : lightLayer;
            var mr = root.GetComponent<MeshRenderer>();
            if (mr != null) mr.enabled = true;

            for (int i = 0; i < root.childCount; i++)
                ActivateHierarchyAndFixLayers(root.GetChild(i), lightLayer, noLightLayer);
        }

        private void ClaimSunkenAqueductFloorplan()
        {
            if (_aqueductCardTex == null)
                _aqueductCardTex = LoadEmbeddedTexture(TexAqueductCard, "CotR_SunkenAqueductCardTex");

            // Open Blue Prince's exact native Found Floorplan pickup menu (cloned from Throne Room Find - menu):
            // shows the unrolled 3D Blueprint + Sunken Aqueduct card + "Would you like to permanently add SUNKEN AQUEDUCT to your delving pool?" YES / NO!
            bool opened = NativeFoundFloorplanMenu.Show(
                "Sunken Aqueduct",
                _aqueductCardTex,
                onAccept: FinalizeSunkenAqueductUnlock,
                onDecline: null,
                isDelvingPool: true);

            if (!opened)
            {
                // Safe fallback if template wasn't found
                FinalizeSunkenAqueductUnlock();
            }
        }

        private void FinalizeSunkenAqueductUnlock()
        {
            bool newly = OrindianCastleGrid.UnlockOrindianRoom("sunken_aqueduct");

            if (_aqueductPlanGo != null)
            {
                var planCol = _aqueductPlanGo.GetComponent<Collider>();
                if (planCol != null)
                    BluePrinceFramework.Interaction.WorldInteractionService.Instance.Unregister(planCol);
                _aqueductPlanGo.SetActive(false);
            }

            // Refresh B2 bulkheads immediately so Sunken Aqueduct can be drafted right away on this same day!
            OrindianCastleGrid.RefreshDoorBulkheadsForTile(1, 0);

            ExpansionCore.DebugInfo($"[WestSpringCistern] Permanently added Found Floorplan 'sunken_aqueduct' to Orindian Ruins B2 draft pool (newlyUnlocked={newly}).");
        }

#if DEBUG
        public static string DebugOpenAqueductPickupMenu()
        {
            var inst = _instance;
            if (inst == null) return "ERR: not initialized";
            inst.ClaimSunkenAqueductFloorplan();
            return $"OK: menuOpen={NativeFoundFloorplanMenu.IsOpen}";
        }
#endif

        // --------------------------------------------------------------------
        // Native Vanilla Pathway System (Identical to Tomb & Fountain Stairwells)
        // --------------------------------------------------------------------

        private void BuildNativeSpiralPathway(Transform root)
        {
            try
            {
                var pathGo = new GameObject("CotR_CisternStairPathway");
                pathGo.SetActive(false); // Configure points & Tomb/Fountain settings BEFORE OnEnable() initializes segments!
                pathGo.transform.SetParent(root, false);
                pathGo.transform.localPosition = Vector3.zero;
                pathGo.transform.localRotation = Quaternion.identity;
                pathGo.transform.localScale = Vector3.one;

                var pathway = pathGo.AddComponent<Pathway>();
                var ptsList = pathway.Points ?? new Il2CppSystem.Collections.Generic.List<PathwayPoint>();
                ptsList.Clear();

                // Player CharacterController center sits +1.07m above the floor/step surface (matches Tomb & Library PathwayPoints)
                const float EyeCenterH = 1.07f;
                const float PathR = 0.89f;
                const float StartAngDeg = -112.5f;
                const float EndAngDeg = -630.0f; // 517.5 deg clockwise sweep down to North exit
                const float TopY = 0.22f;
                const float BotY = -5.60f;

                var localPts = new List<Vector3>(18)
                {
                    // Top South entry runway (basin curb threshold -> top landing -> start of spiral;
                    // kept tight to the stairs so camera guiding does not trigger feet away on the Oasis floor)
                    new Vector3( 0.00f,  0.20f + EyeCenterH, -1.18f),
                    new Vector3(-0.08f,  0.22f + EyeCenterH, -0.88f),
                    new Vector3(-0.34f,  0.22f + EyeCenterH, -0.62f),
                };

                // 11 evenly-spaced spiral helix points (~43 deg per segment, matching Tomb's ~45 deg spline cadence)
                for (int k = 1; k <= 11; k++)
                {
                    float u = k / 12.0f;
                    float angRad = (StartAngDeg + u * (EndAngDeg - StartAngDeg)) * Mathf.Deg2Rad;
                    float px = PoolCenterLocal.x + Mathf.Cos(angRad) * PathR;
                    float pz = PoolCenterLocal.z + Mathf.Sin(angRad) * PathR;
                    float py = Mathf.Lerp(TopY, BotY, u) + EyeCenterH;
                    localPts.Add(new Vector3(px, py, pz));
                }

                // Final lower step curving smoothly into the arched North vestibule (stops inside the archway
                // so camera guiding does not pull the player while walking around the open Cistern cavern)
                {
                    float uLast = 11.6f / 12.0f;
                    float angRad = (StartAngDeg + uLast * (EndAngDeg - StartAngDeg)) * Mathf.Deg2Rad;
                    localPts.Add(new Vector3(
                        PoolCenterLocal.x + Mathf.Cos(angRad) * PathR,
                        Mathf.Lerp(TopY, BotY, uLast) + EyeCenterH,
                        PoolCenterLocal.z + Mathf.Sin(angRad) * PathR));
                }
                localPts.Add(new Vector3(-0.08f, BotY + EyeCenterH, 1.38f));
                localPts.Add(new Vector3( 0.00f, BotY + EyeCenterH, 1.72f));
                localPts.Add(new Vector3( 0.00f, BotY + EyeCenterH, 2.00f));

                for (int i = 0; i < localPts.Count; i++)
                {
                    var ptGo = new GameObject($"Point {i}");
                    ptGo.transform.SetParent(pathGo.transform, false);
                    ptGo.transform.localPosition = localPts[i];
                    var pp = ptGo.AddComponent<PathwayPoint>();
                    ptsList.Add(pp);
                }
                pathway.Points = ptsList;

                // Apply verified Tomb & Fountain ("Staircase fountain save decent") PathwaySettings with tighter
                // PrehookRange/HookRange so guiding only engages right as the player approaches the stair landing:
                //   - Gentle RotationalLerpFactor = 2.0, RotationExtrapolation = 1.03, PositionExtrapolation = 0.09
                //   - Smooth 7-key AngleByCompletionPercent curve that eases gently into/out of top and bottom landings!
                //   - AngleOffset = +25.0f (mirror of Tomb/Fountain's -25.0f because our spiral descends clockwise instead of CCW)
                var data = pathway.PathData ?? new PathwayData();
                var settings = data.Settings ?? new PathwaySettings();
                settings.PrehookRange = 1.15f;
                settings.HookRange = 0.55f;
                settings.HookDirectionThreshold = 0.80f;
                settings.PositionExtrapolation = 0.09f;
                settings.RotationExtrapolation = 1.03f;
                settings.RotationalLerpFactor = 2.00f;
                settings.SpeedMultiplier = 0.80f;
                settings.UpDirectionMultiplier = -0.19f;
                settings.DownDirectionMultiplier = -0.92f;
                settings.AngleOffset = 25.0f;

                var curve = new AnimationCurve();
                curve.AddKey(new Keyframe(0.0517f, -0.5078f,  0.4066f,  0.4066f));
                curve.AddKey(new Keyframe(0.1271f, -0.0125f,  4.4560f,  4.4560f));
                curve.AddKey(new Keyframe(0.2152f,  0.9566f,  1.6893f,  1.6893f));
                curve.AddKey(new Keyframe(0.3340f,  1.0346f,  0.0200f,  0.0200f));
                curve.AddKey(new Keyframe(0.8112f,  0.9913f,  0.0381f,  0.0381f));
                curve.AddKey(new Keyframe(0.9073f, -0.0122f, -6.2707f, -6.2707f));
                curve.AddKey(new Keyframe(0.9998f, -1.0077f, -2.2205f, -2.2205f));
                settings.AngleByCompletionPercent = curve;

                data.Settings = settings;
                pathway.PathData = data;

                pathGo.SetActive(true);
                if (pathway.PathData == null || pathway.PathData.Segments == null || pathway.PathData.Segments.Count == 0)
                    pathway.Initialize();

                var mgr = PathwayManager.Instance;
                if (mgr != null && (mgr.Pathways == null || !mgr.Pathways.Contains(pathway)))
                    PathwayManager.RegisterPathway(pathway);

                _stairPathway = pathway;
                int segCount = pathway.PathData?.Segments?.Count ?? 0;
                float totalDist = pathway.PathData?.TotalDistance ?? 0f;
                ExpansionCore.DebugInfo($"[WestSpringCistern] Registered native Blue Prince Pathway (points={localPts.Count}, segments={segCount}, totalDist={totalDist:F2}m, angleOffset={settings.AngleOffset:F1}).");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[WestSpringCistern] Native Pathway setup warning: {ex.Message}");
            }
        }

#if DEBUG
        public static string DebugInspectStairPathway(float simFwd = 1f)
        {
            var inst = _instance;
            if (inst == null || !inst._cisternActive || inst._stairPathway == null)
                return "ERR: Cistern/Pathway not active";
            var playerGo = ExpansionSceneCache.GetPlayerObject();
            if (playerGo == null) return "ERR: no player";
            var fpc = playerGo.GetComponent<FirstPersonController>();
            var pather = fpc != null ? fpc.Pather : null;
            var pd = inst._stairPathway.PathData;
            int mgrCount = PathwayManager.Instance?.Pathways?.Count ?? -1;
            int segCount = pd?.Segments?.Count ?? -1;
            float totalDist = pd?.TotalDistance ?? -1f;
            float angleOff = pd?.Settings?.AngleOffset ?? 0f;

            string patherInfo = "pather=null";
            if (pather != null)
            {
                try
                {
                    fpc.FindPathway();
                    Vector3 move = playerGo.transform.forward * (simFwd * 3.0f);
                    pather.UpdateState(playerGo.transform, move);
                    Vector3 outMove, outDir;
                    pather.CorrectPath(playerGo.transform, move, out outMove, out outDir);
                    float curYaw = playerGo.transform.eulerAngles.y;
                    float outYaw = Mathf.Atan2(outDir.x, outDir.z) * Mathf.Rad2Deg;
                    float yawDiff = Mathf.DeltaAngle(curYaw, outYaw);
                    float outPitch = -Mathf.Asin(Mathf.Clamp(outDir.y, -1f, 1f)) * Mathf.Rad2Deg;
                    patherInfo = $"state={pather.State}, dist={pather.CurrentDistance:F2}/{totalDist:F2}, prefDir={pather.PreferredDirection:F1}, curYaw={curYaw:F1}, outYaw={outYaw:F1} (dYaw={yawDiff:+0.0;-0.0}), outPitch={outPitch:+0.0;-0.0}, outMove=({outMove.x:F2},{outMove.y:F2},{outMove.z:F2})";
                }
                catch (Exception ex)
                {
                    patherInfo = $"patherErr={ex.Message}";
                }
            }
            return $"OK: mgrPaths={mgrCount}, segs={segCount}, totalDist={totalDist:F2}, angleOff={angleOff:F1} | {patherInfo}";
        }
#endif

        private static Texture2D LoadEmbeddedTexture(string resourceName, string texName)
        {
            byte[] bytes = EmbeddedAssetLoader.ReadBytes(Assembly.GetExecutingAssembly(), resourceName);
            return EmbeddedAssetLoader.DecodeTexture(
                cacheKey: null,
                texName: texName,
                pngOrJpgBytes: bytes,
                mipChain: true,
                filterMode: FilterMode.Bilinear,
                wrapMode: TextureWrapMode.Clamp,
                anisoLevel: 4);
        }

        private static Light AddPointLight(Transform parent, string name, Vector3 localPos, Color color, float intensity, float range)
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
            return l;
        }

        private static void BuildDroughtDustMotes(Transform root)
        {
            try
            {
                var go = new GameObject("CotR_CisternSunlitDustMotes");
                go.transform.SetParent(root, false);
                go.transform.localPosition = new Vector3(0f, -2.35f, 6.45f);
                go.transform.localRotation = Quaternion.Euler(90f, 0f, 0f); // Drift gently downward from overhead fissures

                var ps = go.AddComponent<ParticleSystem>();
                ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

                var main = ps.main;
                main.loop = true;
                main.playOnAwake = true;
                main.simulationSpace = ParticleSystemSimulationSpace.Local;
                main.startLifetime = MakeRange(main.startLifetime, 4.5f, 7.5f);
                main.startSpeed = MakeRange(main.startSpeed, 0.08f, 0.22f);
                main.startSize = MakeRange(main.startSize, 0.025f, 0.065f);
                main.startColor = MakeColorRange(
                    main.startColor,
                    new Color(0.98f, 0.84f, 0.66f, 0.42f),
                    new Color(0.94f, 0.72f, 0.68f, 0.32f));
                main.maxParticles = 36;

                var emission = ps.emission;
                emission.enabled = true;
                emission.rateOverTime = MakeConst(emission.rateOverTime, 5.5f);

                var shape = ps.shape;
                shape.enabled = true;
                shape.shapeType = ParticleSystemShapeType.Circle;
                shape.radius = 2.15f;

                var rend = go.GetComponent<ParticleSystemRenderer>();
                if (rend != null)
                {
                    rend.sharedMaterial = EnsureDustMoteMaterial();
                    rend.shadowCastingMode = ShadowCastingMode.Off;
                    rend.receiveShadows = false;
                }

                ps.Play();
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[WestSpringCistern] Dust motes note: {ex.Message}");
            }
        }

        private static void BuildCisternAmbience(Transform root)
        {
            try
            {
                var clip = ExpansionAudioService.GetClip("Cave Wind")
                           ?? ExpansionAudioService.GetClip("cliffside_wind_tunnel_whistle");
                if (clip != null)
                {
                    var go = new GameObject("CotR_CisternCaveWind");
                    go.transform.SetParent(root, false);
                    go.transform.localPosition = new Vector3(0f, -4.10f, 6.45f);

                    var src = go.AddComponent<AudioSource>();
                    src.clip = clip;
                    src.loop = true;
                    src.playOnAwake = false;
                    src.spatialBlend = 1f;
                    src.rolloffMode = AudioRolloffMode.Linear;
                    src.minDistance = 2.5f;
                    src.maxDistance = 11.5f;
                    src.volume = 0.11f;
                    ExpansionAudioService.BindMixerGroup(src, MixerBus.BackgroundFx);
                    src.Play();
                }

                // Soft spatialized 3D underground river flow loop just beyond the East iron sluice bars (vanilla Water Creek)
                var riverClip = ExpansionAudioService.GetClip("Water Creek")
                                ?? ExpansionAudioService.GetClip("drip loop I");
                if (riverClip != null)
                {
                    var rgo = new GameObject("CotR_CisternUndergroundRiverAudio");
                    rgo.transform.SetParent(root, false);
                    rgo.transform.localPosition = new Vector3(6.25f, -6.15f, 6.55f);

                    var rsrc = rgo.AddComponent<AudioSource>();
                    rsrc.clip = riverClip;
                    rsrc.loop = true;
                    rsrc.playOnAwake = false;
                    rsrc.spatialBlend = 1f;
                    rsrc.rolloffMode = AudioRolloffMode.Linear;
                    rsrc.minDistance = 1.6f;
                    rsrc.maxDistance = 9.0f;
                    rsrc.volume = 0.14f;
                    rsrc.pitch = 0.90f; // Gently deeper subterranean acoustics
                    ExpansionAudioService.BindMixerGroup(rsrc, MixerBus.BackgroundFx);
                    rsrc.Play();
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[WestSpringCistern] Ambience note: {ex.Message}");
            }
        }

        // --------------------------------------------------------------------
        // Non-Readable Terrain Collider Bypass Inside Stairwell & Cistern
        // --------------------------------------------------------------------

        private void UpdateShaftColliderBypass(float now)
        {
            if (_cachedPlayerCc == null)
            {
                var playerGo = ExpansionSceneCache.GetPlayerObject();
                if (playerGo != null)
                    _cachedPlayerCc = playerGo.GetComponent<CharacterController>();
            }
            if (_cachedPlayerCc == null || _boundOuterOasis == null) return;

            if (!_terrainCollidersResolved && now >= _nextTerrainColRetryAt)
            {
                _nextTerrainColRetryAt = now + 2.5f;
                ResolveTerrainColliders();
            }

            Vector3 local = _boundOuterOasis.InverseTransformPoint(_cachedPlayerCc.transform.position);
            float dx = local.x - PoolCenterLocal.x;
            float dz = local.z - PoolCenterLocal.z;
            float horizSq = dx * dx + dz * dz;

            bool inShaftOrCistern =
                (horizSq <= 2.95f && local.y <= 0.65f) ||
                (local.y <= -0.45f && local.z >= -2.5f && local.z <= 13.0f && Mathf.Abs(local.x) <= 6.5f);

            if (inShaftOrCistern != _ignoringTerrainCollisions)
            {
                _ignoringTerrainCollisions = inShaftOrCistern;
                for (int i = 0; i < _terrainColliders.Count; i++)
                {
                    var col = _terrainColliders[i];
                    if (col != null)
                        Physics.IgnoreCollision(_cachedPlayerCc, col, inShaftOrCistern);
                }
            }

            bool inDeep = local.y <= -2.4f;
            if (_wasInCistern && !inDeep && local.y > -1.0f)
            {
                // Safety: if player teleported directly out of the Cistern without crossing ON Box (1), ensure Outdoor Lights are ON
                var outdoorLights = GameObject.Find("/DAY/Outdoor Lights");
                if (outdoorLights != null && !outdoorLights.activeSelf)
                    outdoorLights.SetActive(true);
            }
            _wasInCistern = inDeep;
        }

        private void ResolveTerrainColliders()
        {
            _terrainColliders.Clear();
            string[] paths =
            {
                "/TERRAIN/_COLLIDERS/THE Terrain Main COLLIDER",
                "/TERRAIN/_COLLIDERS/THE Terrain Main COLLIDER/Step terrain grass (2)",
                "/TERRAIN/WEST SECTOR/Terrain - Cavern Floor/Terrain - Cavern Floor (1)"
            };
            for (int i = 0; i < paths.Length; i++)
            {
                var go = GameObject.Find(paths[i]);
                if (go == null) continue;
                var cols = go.GetComponents<Collider>();
                for (int c = 0; c < cols.Length; c++)
                {
                    if (cols[c] != null)
                        _terrainColliders.Add(cols[c]);
                }
            }
            _terrainCollidersResolved = _terrainColliders.Count > 0;
        }

        private void ResetTerrainCollisionBypass()
        {
            if (_ignoringTerrainCollisions && _cachedPlayerCc != null)
            {
                for (int i = 0; i < _terrainColliders.Count; i++)
                {
                    var col = _terrainColliders[i];
                    if (col != null)
                    {
                        try { Physics.IgnoreCollision(_cachedPlayerCc, col, false); } catch { }
                    }
                }
            }
            _ignoringTerrainCollisions = false;
        }

        // --------------------------------------------------------------------
        // Pure-BCL Embedded Multi-Material OBJ Loader & Material Builder
        // --------------------------------------------------------------------

        private static ParsedObjMesh GetOrLoadObj(
            string resourceName,
            bool buildOutline = false,
            bool buildInk = false,
            float outlineWidth = 0.012f,
            float inkAngleDeg = 38f,
            float inkWidth = 0.0042f)
        {
            if (_meshCache.TryGetValue(resourceName, out var cached) && cached != null && cached.Mesh != null)
                return cached;

            try
            {
                byte[] rawBytes = EmbeddedAssetLoader.ReadBytes(Assembly.GetExecutingAssembly(), resourceName);
                if (rawBytes == null || rawBytes.Length == 0)
                {
                    ExpansionCore.Log.Warning($"[WestSpringCistern] Missing embedded OBJ resource '{resourceName}'.");
                    return null;
                }

                var raw = MeshAssetService.ParseObjPureBcl(rawBytes, new ObjParseOptions
                {
                    Name = resourceName,
                    Axis = ObjAxisConvention.NegateZ,
                    DefaultMaterial = "sandstone_arch",
                    UseFileUvs = true,
                    PlanarUvScale = 0f,
                    PlanarUvOffset = 0f,
                    HullThickness = buildOutline ? outlineWidth : 0f,
                    HullQuantScale = 5000f,
                    SkipEmptyGroups = false
                });
                var uploaded = MeshAssetService.UploadToUnity(resourceName, raw);
                if (uploaded == null || uploaded.MainMesh == null) return null;

                // Continuous clamped UV2 inside safe sub-rect (NEVER Mathf.Repeat across triangle edges)
                var verts = uploaded.MainMesh.vertices;
                var norms = uploaded.MainMesh.normals;
                var outUv2 = new Vector2[verts.Length];
                for (int s = 0; s < raw.SubTris.Length; s++)
                {
                    string matName = raw.Groups[s];
                    Rect uv2Rect = (!string.IsNullOrEmpty(matName) &&
                                    matName.IndexOf("root", StringComparison.OrdinalIgnoreCase) >= 0)
                        ? Uv2Wood
                        : Uv2Plain;
                    float halfW = uv2Rect.width * 0.45f;
                    float halfH = uv2Rect.height * 0.45f;
                    var tris = raw.SubTris[s];
                    for (int t = 0; t < tris.Length; t++)
                    {
                        int vi = tris[t];
                        Vector3 pos = verts[vi];
                        Vector3 nrm = norms[vi];
                        float ax = Mathf.Abs(nrm.x), ay = Mathf.Abs(nrm.y), az = Mathf.Abs(nrm.z);
                        Vector2 box = ay >= ax && ay >= az ? new Vector2(pos.x, pos.z)
                                    : ax >= az ? new Vector2(pos.z, pos.y)
                                    : new Vector2(pos.x, pos.y);
                        outUv2[vi] = new Vector2(
                            uv2Rect.center.x + Mathf.Sin(box.x * 0.65f) * halfW,
                            uv2Rect.center.y + Mathf.Sin(box.y * 0.65f) * halfH);
                    }
                }
                uploaded.MainMesh.uv2 = outUv2;

                // Smoothly fade unlit scrolling river_ripples vertex alpha into darkness down the receding tunnel bends
                if (string.Equals(resourceName, ObjCisternRiver, StringComparison.Ordinal))
                {
                    var vColors = new Color[verts.Length];
                    for (int vi = 0; vi < vColors.Length; vi++) vColors[vi] = Color.white;
                    for (int s = 0; s < raw.SubTris.Length; s++)
                    {
                        if (!string.Equals(raw.Groups[s], "river_ripples", StringComparison.OrdinalIgnoreCase))
                            continue;
                        var tris = raw.SubTris[s];
                        for (int t = 0; t < tris.Length; t++)
                        {
                            int vi = tris[t];
                            Vector3 pos = verts[vi];
                            // Downstream fade begins ~1m past the culvert arch and reaches 0 smoothly within ~5.5m
                            float dDown = Mathf.Clamp01(((pos.z - 9.8f) * 0.60f + (pos.x - 9.8f) * 0.80f) / 5.5f);
                            // Upstream fade behind the right karst headland
                            float dUp = Mathf.Clamp01((4.2f - pos.z) / 2.6f);
                            float fade = 1f - Mathf.Max(dDown, dUp);
                            fade = fade * fade * (3f - 2f * fade);
                            vColors[vi] = new Color(1f, 1f, 1f, fade);
                        }
                    }
                    uploaded.MainMesh.colors = vColors;
                }

                var result = new ParsedObjMesh
                {
                    Mesh = uploaded.MainMesh,
                    OutlineMesh = uploaded.HullMesh,
                    InkMesh = buildInk ? BuildInkLinesMesh(uploaded.MainMesh, inkAngleDeg, inkWidth) : null,
                    Materials = uploaded.Groups
                };
                _meshCache[resourceName] = result;
                return result;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[WestSpringCistern] OBJ load error for '{resourceName}': {ex}");
                return null;
            }
        }

        private static Vector3Int QuantizeVert(Vector3 p) =>
            new Vector3Int(Mathf.RoundToInt(p.x * 5000f), Mathf.RoundToInt(p.y * 5000f), Mathf.RoundToInt(p.z * 5000f));

        private static bool LessVert(Vector3Int a, Vector3Int b) =>
            a.x != b.x ? a.x < b.x : a.y != b.y ? a.y < b.y : a.z < b.z;

        private static Mesh BuildInkLinesMesh(Mesh src, float angleDeg, float width)
        {
            var v = src.vertices;
            var n = src.normals;
            var edges = new Dictionary<(Vector3Int, Vector3Int), List<(Vector3 NA, Vector3 NB, Vector3 Face)>>(v.Length);
            var ends = new Dictionary<(Vector3Int, Vector3Int), (Vector3 A, Vector3 B)>(v.Length);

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
                        var qa = QuantizeVert(v[a]);
                        var qb = QuantizeVert(v[b]);
                        if (qa == qb) continue;
                        bool flip = LessVert(qb, qa);
                        var key = flip ? (qb, qa) : (qa, qb);
                        if (!edges.TryGetValue(key, out var list))
                        {
                            edges[key] = list = new List<(Vector3, Vector3, Vector3)>(2);
                            ends[key] = flip ? (v[b], v[a]) : (v[a], v[b]);
                        }
                        list.Add(flip ? (n[b], n[a], face) : (n[a], n[b], face));
                    }
                }
            }

            float cos = Mathf.Cos(angleDeg * Mathf.Deg2Rad);
            var outV = new List<Vector3>(8192);
            var outT = new List<int>(24576);
            foreach (var kv in edges)
            {
                var list = kv.Value;
                bool ink = list.Count == 1;
                var side = list[0].Face;
                for (int i = 0; i < list.Count && !ink; i++)
                {
                    for (int j = i + 1; j < list.Count && !ink; j++)
                    {
                        if (Vector3.Dot(list[i].NA, list[j].NA) < cos || Vector3.Dot(list[i].NB, list[j].NB) < cos)
                        {
                            ink = true;
                            side = list[i].Face + list[j].Face;
                        }
                    }
                }
                if (ink)
                {
                    var (a, b) = ends[kv.Key];
                    AppendInkTube(a, b, side, width, outV, outT);
                }
            }

            if (outT.Count == 0) return null;
            var m = new Mesh { name = src.name + "_INK", hideFlags = HideFlags.DontUnloadUnusedAsset };
            if (outV.Count > 65535) m.indexFormat = IndexFormat.UInt32;
            m.vertices = outV.ToArray();
            m.triangles = outT.ToArray();
            m.RecalculateNormals();
            m.RecalculateBounds();
            return m;
        }

        private static void AppendInkTube(Vector3 a, Vector3 b, Vector3 up, float r, List<Vector3> v, List<int> t)
        {
            var d = (b - a).normalized;
            var u = Vector3.ProjectOnPlane(up, d);
            if (u.sqrMagnitude < 1e-8f) u = Vector3.ProjectOnPlane(Mathf.Abs(d.y) < 0.9f ? Vector3.up : Vector3.right, d);
            u.Normalize();
            var w = Vector3.Cross(d, u);
            a -= d * r;
            b += d * r;
            int b0 = v.Count;
            for (int k = 0; k < 4; k++)
            {
                float ang = k * Mathf.PI * 0.5f;
                var o = (u * Mathf.Cos(ang) + w * Mathf.Sin(ang)) * r;
                v.Add(a + o);
                v.Add(b + o);
            }
            for (int k = 0; k < 4; k++)
            {
                int k2 = (k + 1) % 4;
                int a0 = b0 + 2 * k, a1 = b0 + 2 * k + 1, c0 = b0 + 2 * k2, c1 = b0 + 2 * k2 + 1;
                t.Add(a0); t.Add(c1); t.Add(a1);
                t.Add(a0); t.Add(c0); t.Add(c1);
                t.Add(a0); t.Add(a1); t.Add(c1);
                t.Add(a0); t.Add(c1); t.Add(c0);
            }
        }

        private static Texture2D GetOrLoadCisternTexture(string texFileName, Color tint, string tintKey)
        {
            if (string.IsNullOrEmpty(texFileName)) return null;
            string fullKey = texFileName + "|" + tintKey;
            if (_embeddedTexCache.TryGetValue(fullKey, out var cached) && cached != null)
                return cached;

            var tex = LoadEmbeddedTexture(TexPrefix + texFileName, "CotR_CisternTex_" + fullKey);
            if (tex != null)
            {
                tex.wrapMode = TextureWrapMode.Repeat;
                tex.filterMode = FilterMode.Bilinear;
                tex.anisoLevel = 4;
                if (tint.r < 0.99f || tint.g < 0.99f || tint.b < 0.99f)
                {
                    try
                    {
                        var px = tex.GetPixels32();
                        for (int i = 0; i < px.Length; i++)
                        {
                            var c = px[i];
                            px[i] = new Color32(
                                (byte)Mathf.Clamp(Mathf.RoundToInt(c.r * tint.r), 0, 255),
                                (byte)Mathf.Clamp(Mathf.RoundToInt(c.g * tint.g), 0, 255),
                                (byte)Mathf.Clamp(Mathf.RoundToInt(c.b * tint.b), 0, 255),
                                c.a);
                        }
                        tex.SetPixels32(px);
                        tex.Apply(true, false);
                    }
                    catch { }
                }
                _embeddedTexCache[fullKey] = tex;
            }
            return tex;
        }

        private static Material[] BuildMaterialArray(
            List<string> matNames,
            Material master,
            Material origSandstoneFloorMat,
            Material origTerracottaMat)
        {
            var arr = new Material[matNames.Count];
            for (int i = 0; i < matNames.Count; i++)
            {
                string key = matNames[i] ?? "sandstone_arch";

                if (origSandstoneFloorMat != null && string.Equals(key, "sandstone_floor", StringComparison.OrdinalIgnoreCase))
                {
                    arr[i] = origSandstoneFloorMat;
                    continue;
                }
                if (origTerracottaMat != null && string.Equals(key, "inlay_terracotta", StringComparison.OrdinalIgnoreCase))
                {
                    arr[i] = origTerracottaMat;
                    continue;
                }

                if (_matCache.TryGetValue(key, out var cached) && cached != null)
                {
                    arr[i] = cached;
                    continue;
                }

                Color col = Palette.TryGetValue(key, out var c) ? c : new Color(0.55f, 0.45f, 0.38f, 1f);
                Material mat;
                if (string.Equals(key, "oculus_glow", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(key, "fissure_glow", StringComparison.OrdinalIgnoreCase))
                {
                    var sh = Shader.Find("Unlit/Color") ?? Shader.Find("Sprites/Default");
                    mat = new Material(sh) { name = "CotR_Cistern_" + key, color = col, hideFlags = HideFlags.DontUnloadUnusedAsset };
                }
                else if (string.Equals(key, "river_water", StringComparison.OrdinalIgnoreCase))
                {
                    // Use Unity Standard shader (natively honors mainTextureOffset for brisk curved UV scrolling + natural light falloff into darkness!)
                    var sh = Shader.Find("Standard") ?? Shader.Find("Legacy Shaders/Diffuse");
                    mat = new Material(sh) { name = "CotR_Cistern_river_water", hideFlags = HideFlags.DontUnloadUnusedAsset };
                    var rivTex = GetOrLoadCisternTexture("cistern_underground_river.png", Color.white, "river_water");
                    if (rivTex != null) mat.mainTexture = rivTex;
                    mat.color = new Color(0.95f, 0.98f, 1.0f, 1f);
                    if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0.44f);
                    if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0.06f);
                    _riverWaterMat = mat;
                }
                else if (string.Equals(key, "river_ripples", StringComparison.OrdinalIgnoreCase))
                {
                    var sh = Shader.Find("Legacy Shaders/Particles/Alpha Blended") ?? Shader.Find("Sprites/Default");
                    mat = new Material(sh) { name = "CotR_Cistern_river_ripples", hideFlags = HideFlags.DontUnloadUnusedAsset };
                    var ripTex = GetOrLoadCisternTexture("cistern_river_ripples.png", Color.white, "river_ripples");
                    if (ripTex != null) mat.mainTexture = ripTex;
                    var tint = new Color(0.80f, 0.92f, 1.0f, 0.66f);
                    if (mat.HasProperty("_TintColor")) mat.SetColor("_TintColor", tint);
                    else mat.color = tint;
                    _riverRipplesMat = mat;
                }
                else if (string.Equals(key, "river_foam", StringComparison.OrdinalIgnoreCase))
                {
                    var sh = Shader.Find("Legacy Shaders/Particles/Alpha Blended") ?? Shader.Find("Sprites/Default");
                    mat = new Material(sh) { name = "CotR_Cistern_river_foam", hideFlags = HideFlags.DontUnloadUnusedAsset };
                    var tint = new Color(0.68f, 0.84f, 0.94f, 0.28f);
                    if (mat.HasProperty("_TintColor")) mat.SetColor("_TintColor", tint);
                    else mat.color = tint;
                    _riverFoamMat = mat;
                }
                else if (string.Equals(key, "tunnel_shadow_veil", StringComparison.OrdinalIgnoreCase))
                {
                    // Stacked soft shadow-depth veils rendered strictly AFTER river_ripples (3000) so both walls & water darken smoothly!
                    // Note: Legacy Particles/Alpha Blended multiplies _TintColor by 2.0, so alpha 0.060 -> ~0.12 effective opacity per veil.
                    var sh = Shader.Find("Legacy Shaders/Particles/Alpha Blended") ?? Shader.Find("Sprites/Default");
                    mat = new Material(sh) { name = "CotR_Cistern_tunnel_shadow_veil", hideFlags = HideFlags.DontUnloadUnusedAsset };
                    var tint = new Color(0.014f, 0.020f, 0.034f, 0.060f);
                    if (mat.HasProperty("_TintColor")) mat.SetColor("_TintColor", tint);
                    else mat.color = tint;
                    mat.renderQueue = 3050;
                }
                else if (string.Equals(key, "tunnel_blackout", StringComparison.OrdinalIgnoreCase))
                {
                    var sh = Shader.Find("Unlit/Color") ?? Shader.Find("Sprites/Default");
                    mat = new Material(sh)
                    {
                        name = "CotR_Cistern_tunnel_blackout",
                        color = new Color(0.012f, 0.018f, 0.030f, 1f),
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                }
                else if (master != null)
                {
                    mat = new Material(master) { name = "CotR_Cistern_" + key, hideFlags = HideFlags.DontUnloadUnusedAsset };
                    Color multCol = string.Equals(key, "karst_damp", StringComparison.OrdinalIgnoreCase)
                        ? new Color(0.56f, 0.60f, 0.68f, 1f)
                        : string.Equals(key, "iron_grate", StringComparison.OrdinalIgnoreCase)
                            ? new Color(0.38f, 0.42f, 0.48f, 1f)
                            : string.Equals(key, "sandstone_trim", StringComparison.OrdinalIgnoreCase)
                                ? new Color(0.84f, 0.80f, 0.78f, 1f)
                                : Color.white;

                    Texture2D tex = null;
                    float dirt = 0.18f;
                    float spec = 0.04f;
                    if (MaterialTextureSpecs.TryGetValue(key, out var specInfo))
                    {
                        tex = GetOrLoadCisternTexture(specInfo.TexFile, multCol, key);
                        dirt = specInfo.Dirt;
                        spec = specInfo.Spec;
                    }
                    if (tex == null)
                        tex = GetOrCreateSolidTexture(key, col);
                    if (string.Equals(key, "wet_puddle", StringComparison.OrdinalIgnoreCase))
                    {
                        spec = 0.32f;
                        dirt = 0.08f;
                    }
                    else if (string.Equals(key, "root_bark", StringComparison.OrdinalIgnoreCase))
                    {
                        dirt = 0.24f;
                    }

                    if (mat.HasProperty("_ColorTex")) mat.SetTexture("_ColorTex", tex);
                    if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", tex);
                    if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);
                    if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.white);
                    if (mat.HasProperty("_SpecularOpacity")) mat.SetFloat("_SpecularOpacity", spec);
                    if (mat.HasProperty("_OpacityDirt")) mat.SetFloat("_OpacityDirt", dirt);
                    // CRITICAL: keep _OpacityHashes = 0f (matching ObjModelLoader.cs:382) so Hatches_Atlas ink decals never bleed!
                    if (mat.HasProperty("_OpacityHashes")) mat.SetFloat("_OpacityHashes", 0f);
                    // Shrine-inspired crisp stepped toon shadow tint (cool deep indigo-slate shadow!)
                    if (mat.HasProperty("_RampContrast")) mat.SetFloat("_RampContrast", 9f);
                    if (mat.HasProperty("_RampOffset")) mat.SetFloat("_RampOffset", 0f);
                    if (mat.HasProperty("_RampColor1")) mat.SetColor("_RampColor1", new Color(0.22f, 0.27f, 0.38f, 1f));
                }
                else
                {
                    mat = new Material(Shader.Find("Standard")) { name = "CotR_Cistern_" + key, color = col, hideFlags = HideFlags.DontUnloadUnusedAsset };
                }

                _matCache[key] = mat;
                arr[i] = mat;
            }
            return arr;
        }

        private static Texture2D GetOrCreateSolidTexture(string key, Color color) =>
            BequestMaterialLibrary.GetSolidTexture(color);

        private static Material EnsureDustMoteMaterial()
        {
            if (_dustMoteMat != null) return _dustMoteMat;
            if (_dustMoteTex == null)
            {
                const int sz = 32;
                _dustMoteTex = new Texture2D(sz, sz, TextureFormat.RGBA32, false) { hideFlags = HideFlags.DontUnloadUnusedAsset };
                var px = new Color[sz * sz];
                float half = (sz - 1) * 0.5f;
                for (int y = 0; y < sz; y++)
                {
                    for (int x = 0; x < sz; x++)
                    {
                        float dx = (x - half) / half;
                        float dy = (y - half) / half;
                        float a = Mathf.Clamp01(1f - Mathf.Sqrt(dx * dx + dy * dy));
                        a = a * a * (3f - 2f * a);
                        px[y * sz + x] = new Color(1f, 1f, 1f, a);
                    }
                }
                _dustMoteTex.SetPixels(px);
                _dustMoteTex.Apply();
            }
            var sh = Shader.Find("Legacy Shaders/Particles/Additive") ?? Shader.Find("Sprites/Default");
            _dustMoteMat = new Material(sh) { name = "CotR_CisternDustMoteMat", mainTexture = _dustMoteTex, hideFlags = HideFlags.DontUnloadUnusedAsset };
            return _dustMoteMat;
        }

        private static ParticleSystem.MinMaxCurve MakeConst(ParticleSystem.MinMaxCurve c, float v)
        {
            c.mode = ParticleSystemCurveMode.Constant;
            c.constant = v;
            return c;
        }

        private static ParticleSystem.MinMaxCurve MakeRange(ParticleSystem.MinMaxCurve c, float min, float max)
        {
            c.mode = ParticleSystemCurveMode.TwoConstants;
            c.constantMin = min;
            c.constantMax = max;
            return c;
        }

        private static ParticleSystem.MinMaxGradient MakeColorRange(ParticleSystem.MinMaxGradient g, Color a, Color b)
        {
            g.mode = ParticleSystemGradientMode.TwoColors;
            g.colorMin = a;
            g.colorMax = b;
            return g;
        }

        // --------------------------------------------------------------------
#if DEBUG
        // Debug / Live Verification Helpers
        // --------------------------------------------------------------------

        public static string DebugSetupOuterOasisAndDrought(bool warpInsideCistern = false)
        {
            var inst = _instance;
            if (inst == null) return "ERR: WestSpringCisternController not initialized.";

            try
            {
                // 0. Wake surface terrain & West Sector BEFORE teleporting so exterior ground & Outer Room colliders are solid!
                EnsureWestGroundsActive();

                // 1. Trigger Pink Mora-Jai Drought if not already active
                if (!WeatherAndGroundsController.IsWestRiverEvaporated)
                    ExpansionRegistry.RaiseMoraJaiHouseTriggered(MoraJaiColor.Pink);

                // 2. Ensure an Oasis instance exists at the Outer Room
                Transform outerOasis = OasisLogic.GetOuterRoomOasisTransform();
                if (outerOasis == null)
                    outerOasis = SpawnDebugOuterRoomOasis();

                if (outerOasis == null)
                    return "ERR: Could not locate or spawn Outer Room Oasis.";

                // 3. Activate the drained basin + spiral staircase + West Spring Cistern
                inst.SyncDrainedState();

                // 4. Teleport player cleanly to either the Outer Room Oasis arrival pad (facing the drained stairwell!)
                //    or straight inside the West Spring Cistern facing the central pedestal!
                var player = ExpansionSceneCache.GetPlayerObject();
                if (player != null)
                {
                    Vector3 targetLocal = warpInsideCistern ? CisternEntryStandLocal : OuterOasisArrivalLocal;
                    Vector3 targetWorld = outerOasis.TransformPoint(targetLocal);
                    Vector3 lookTarget = outerOasis.TransformPoint(warpInsideCistern ? CisternCenterLocal : PoolCenterLocal);
                    Vector3 lookDir = lookTarget - targetWorld;
                    lookDir.y = 0f;
                    Quaternion faceRot = lookDir.sqrMagnitude > 0.001f
                        ? Quaternion.LookRotation(lookDir.normalized, Vector3.up)
                        : outerOasis.rotation;

                    var cc = player.GetComponent<CharacterController>();
                    var fpc = player.GetComponent<FirstPersonController>();
                    float standOffset = cc != null ? Mathf.Max(0.95f, cc.height * 0.5f - cc.center.y + 0.08f) : 1.05f;
                    Vector3 finalPos = new Vector3(targetWorld.x, targetWorld.y + standOffset, targetWorld.z);

                    CustomZoneTransitionController.SuppressNextStepDeduction(1.5f);
                    if (fpc != null) { fpc.m_MoveDir = Vector3.zero; fpc.enabled = false; }
                    if (cc != null) cc.enabled = false;
                    player.transform.position = finalPos;
                    player.transform.rotation = faceRot;
                    var cam = Camera.main;
                    if (cam != null) cam.transform.localRotation = Quaternion.Euler(warpInsideCistern ? 4f : 12f, 0f, 0f);
                    Physics.SyncTransforms();

                    // Update terrain collision bypass immediately at the new player position!
                    inst.UpdateShaftColliderBypass(Time.unscaledTime);

                    if (cc != null) cc.enabled = true;
                    if (fpc != null)
                    {
                        fpc.m_MoveDir = Vector3.zero;
                        fpc.enabled = true;
                        try { fpc.m_MouseLook?.Init(player.transform, cam != null ? cam.transform : player.transform); } catch { }
                    }
                }

                return $"OK: drained={inst._cisternActive}, outerOasis={outerOasis.position}, warpCistern={warpInsideCistern}";
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[WestSpringCistern] DebugSetupOuterOasisAndDrought error: {ex}");
                return "ERR: " + ex.Message;
            }
        }

        private static void EnsureWestGroundsActive()
        {
            try
            {
                BluePrinceFramework.Player.PlayerControlService.EnsureSurfaceWorldReady();
                var terrain = ExpansionSceneCache.GetTerrainRoot();
                if (terrain != null)
                {
                    if (!terrain.activeSelf) terrain.SetActive(true);
                    var culler = terrain.GetComponent<Culler>();
                    if (culler != null) culler.TurnOn();
                    var cols = terrain.transform.Find("_COLLIDERS");
                    if (cols != null && !cols.gameObject.activeSelf) cols.gameObject.SetActive(true);
                    var west = terrain.transform.Find("WEST SECTOR");
                    if (west != null && !west.gameObject.activeSelf) west.gameObject.SetActive(true);
                }
                var outdoorLights = GameObject.Find("/DAY/Outdoor Lights");
                if (outdoorLights != null && !outdoorLights.activeSelf) outdoorLights.SetActive(true);
                Physics.SyncTransforms();
            }
            catch { }
        }

        private static Transform SpawnDebugOuterRoomOasis()
        {
            var engines = GameObject.Find("/__SYSTEM/The Room Engines");
            Transform oasisEngine = engines != null ? engines.transform.Find("OASIS") : null;
            var engineFsm = oasisEngine != null ? oasisEngine.GetComponent<PlayMakerFSM>() : null;
            GameObject template = engineFsm?.FsmVariables.FindFsmGameObject("Room Prefab")?.Value;
            if (template == null) return null;

            Vector3 spawnPos = FallbackOuterRoomPos;
            Quaternion spawnRot = FallbackOuterRoomRot;

            // Match exact vanilla Outer Room anchor transform when available!
            var stdSpwn = GameObject.Find("/Standalone Rooms/Standard Room Spwn");
            if (stdSpwn != null)
            {
                spawnPos = stdSpwn.transform.position;
                spawnRot = stdSpwn.transform.rotation;
            }
            else
            {
                // Otherwise orient Oasis South doorway (-Z) directly toward the West Path Rustic Door (-29.65, -1.33, 7.35)
                Vector3 toDoor = new Vector3(-29.65f, 0f, 7.35f) - new Vector3(spawnPos.x, 0f, spawnPos.z);
                if (toDoor.sqrMagnitude > 0.01f)
                    spawnRot = Quaternion.LookRotation(-toDoor.normalized, Vector3.up);
            }

            GameObject roomPools = ExpansionSceneCache.GetRoomSpawnPools();
            GameObject go = null;
            if (roomPools != null)
            {
                var pool = roomPools.GetComponent<SpawnPool>();
                if (pool != null)
                {
                    try
                    {
                        var t = pool.Spawn(template.transform, spawnPos, spawnRot);
                        if (t != null) go = t.gameObject;
                    }
                    catch { }
                }
            }
            if (go == null)
            {
                go = Object.Instantiate(template, spawnPos, spawnRot, roomPools != null ? roomPools.transform : null);
                go.name = template.name + "(Clone)";
            }

            go.transform.position = spawnPos;
            go.transform.rotation = spawnRot;
            go.SetActive(true);

            var cull = go.transform.Find("_CULLABLE");
            if (cull != null) cull.gameObject.SetActive(true);
            var cols = go.transform.Find("_COLLIDERS");
            if (cols != null) cols.gameObject.SetActive(true);

            var roomComp = go.GetComponent<Room>();
            if (roomComp != null)
            {
                try
                {
                    AddressablesManager.Instance?.SetRoomMeshes(roomComp);
                    roomComp.TurnOn();
                }
                catch { }
            }

            var rootFsms = go.GetComponents<PlayMakerFSM>();
            for (int i = 0; i < rootFsms.Length; i++)
            {
                try { rootFsms[i]?.SendEvent("Begin"); } catch { }
            }

            // Refresh OasisLogic's active Oasis map so GetOuterRoomOasisTransform() sees it immediately!
            OasisLogic.DebugSyncCycle();
            return go.transform;
        }
#endif
    }
}
