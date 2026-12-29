using System;
using System.Collections.Generic;
using System.Reflection;
using BluePrinceFramework.Assets;
using BluePrinceFramework.Interaction;
using BluePrinceFramework.Rooms;
using BluePrinceFramework.UI;
using BluePrinceRooms;
using HarmonyLib;
using Il2Cpp;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion
{
    /// <summary>
    /// Mora-Jai 8-Color World, Sky, Grounds & Weather Controller (Priority 60).
    /// Subscribes to ExpansionRegistry.MoraJaiHouseTriggered and manifests the estate-wide shift
    /// for all 8 colors (Blue Outer Memo, Red Interrogation Room, Purple Rain + South Moon,
    /// Yellow Lightning + North Moon, Green East Garden, Pink Heatwave + Dry West Riverbed +
    /// Verra Turtleback Tablet, Orange Snow + Belvedere Tunnel + Room 46 Lever, Black Dense Fog).
    /// </summary>
    public sealed class WeatherAndGroundsController : IExpansionModule
    {
        public string Name => "Mora-Jai Weather & Grounds Controller";
        public int Priority => 60;

        // Public cross-module world flags for Wave 1 (Agent D: Moon Shards, Chess) & Wave 2 (Agent E: 4 Black Flames)
        public static MoraJaiColor ActiveWeatherColor { get; private set; } = MoraJaiColor.None;
        public static bool IsBlackFogActive { get; private set; }
        public static bool IsSouthMoonActive { get; private set; }
        public static bool IsNorthMoonActive { get; private set; }
        public static bool IsWestRiverEvaporated { get; private set; }
        public static bool IsOrangeSnowActive { get; private set; }
        public static bool IsBlueOuterMemoUnlocked { get; private set; }
        public static bool IsBlueCornerMemosActive { get; private set; }

        private static readonly Vector3 OuterRoomCenter = new Vector3(-33.7815f, -1.328f, 10.1183f);
        private static readonly Vector3 FallbackWestRiverbedPos = new Vector3(-14.18f, -3.62f, 8.35f);

        private const string BlueMemoDocName = "CotR_OuterRoom_BlueMemo - doc";
        private const string TagVerraTablet = "CotR_VerraTurtlebackTablet";
        private const string VerraTabletDocName = "CotR_WestRiverbed_VerraTablet - doc";
        private const float VerraTabletInteractRange = 7.5f;
        private const string VerraTabletResource = "BluePrinceExpansion.Props.verra_turtleback_tablet.obj";
        private const string VerraTabletCloseupResource = "BluePrinceExpansion.Props.verra_turtleback_tablet_closeup.png";

        private sealed class OuterRoomBlueMemoSpec
        {
            public string RoomName;
            public string MemoText;
            public Vector3 LocalPos;
            public float LocalYaw;
        }

        private static readonly string[] StandaloneSpawnAnchorNames =
        {
            "Tomb Spwn", "Bomb Shelter Spwn", "Trading Post Spwn",
            "Shrine Spwn", "Schoolhouse Spwn", "Root Hovel Shed Spawn"
        };

        private static readonly Dictionary<string, OuterRoomBlueMemoSpec> OuterRoomBlueMemos =
            new Dictionary<string, OuterRoomBlueMemoSpec>(StringComparer.OrdinalIgnoreCase)
            {
                ["Toolshed"] = new OuterRoomBlueMemoSpec
                {
                    RoomName = "Toolshed",
                    MemoText = "THE PRISM IS KEY TO UNLOCKING EXOTIC COLORS IN THE CORNERS.",
                    LocalPos = new Vector3(-0.12f, 1.358f, 3.04f),
                    LocalYaw = 14f
                },
                ["Shrine"] = new OuterRoomBlueMemoSpec
                {
                    RoomName = "Shrine",
                    MemoText = "IN VERRAN TRADITION, A LARGE HOUSE IS BLESSED BY FORTY-SIX OFFERINGS.",
                    // Rest flat on the raised stone tile platform (Floor Collider Y=-0.9691) in front of the
                    // statue base (statch collider Z=[-4.04..-2.71]), clear of the statue lap and offering bowl.
                    LocalPos = new Vector3(-0.62f, -0.958f, -2.35f),
                    LocalYaw = 22f
                },
                ["Schoolhouse"] = new OuterRoomBlueMemoSpec
                {
                    RoomName = "Schoolhouse",
                    MemoText = "ON CLOUDY NIGHTS, MOONS CAN BE OBSERVED THROUGH AN OBSERVATORY FACING THEIR SKY.",
                    LocalPos = new Vector3(1.26f, 0.942f, -0.24f),
                    LocalYaw = -14f
                },
                ["Hovel"] = new OuterRoomBlueMemoSpec
                {
                    RoomName = "Hovel",
                    MemoText = "THE WESTERN WINDS ALLOW BIRDS TO FLY TO FARAWAY LANDS.",
                    LocalPos = new Vector3(-0.75f, 1.038f, 0.42f),
                    LocalYaw = 18f
                },
                ["Trading Post"] = new OuterRoomBlueMemoSpec
                {
                    RoomName = "Trading Post",
                    MemoText = "THE FINEST CUP OF COFFEE PAIRS BLACK BEANS WITH WHITE FOAM.",
                    LocalPos = new Vector3(-0.18f, 1.335f, 1.82f),
                    LocalYaw = 12f
                },
                ["Root Cellar"] = new OuterRoomBlueMemoSpec
                {
                    RoomName = "Root Cellar",
                    MemoText = "EDMUND ROWAN WAS PUBLICLY EXECUTED BY THE FENN AUTHORITIES FOR TRAMPLING THE FLOWERS OF THE CRIMSON GARDEN.",
                    LocalPos = new Vector3(-1.62f, -0.710f, 0.88f),
                    LocalYaw = 15f
                },
                ["Bomb Shelter"] = new OuterRoomBlueMemoSpec
                {
                    RoomName = "Bomb Shelter",
                    MemoText = "BENEATH A CRIMSON SKY, THE BLACK SOLDIERS OF THE HOUSE CHANGE THEIR ALLEGIANCE.\nA FULL SET IS NEEDED TO CHALLENGE THE ADVERSARY.",
                    LocalPos = new Vector3(1.68f, -7.760f, -4.82f),
                    LocalYaw = -20f
                },
                ["Tomb"] = new OuterRoomBlueMemoSpec
                {
                    RoomName = "Tomb",
                    MemoText = "ROOMS ADDED TO A DELVE POOL CANNOT BE NATURALLY DRAFTED ABOVE GROUND.",
                    LocalPos = new Vector3(-19.05f, -2.890f, 1.25f),
                    LocalYaw = 14f
                }
            };

        // Real outdoor weather visuals engine (skybox, SkyboxRenderer, clouds, fog, directional sun, 3D particles & lightning)
        private readonly EstateWeatherVisuals _weatherVisuals = new EstateWeatherVisuals();

        private sealed class SkyMoonInstance
        {
            public GameObject Root;
            public VanillaRogueMoonRig Rig;
            public Vector3 SkyDirection;
            public float Distance;
            public readonly List<Material> RuntimeMaterials = new List<Material>(4);
        }

        internal sealed class VanillaRogueMoonRig
        {
            public GameObject Root;
            public MeshRenderer DiscRenderer;
            public MeshRenderer OccluderRenderer;
            public MeshRenderer RogueOrbRenderer;
            public MeshRenderer HaloRenderer;
            public Transform HaloTransform;
            public float HaloBaseLocalScale;
            public readonly List<Material> RuntimeMaterials = new List<Material>(4);

            public void ApplyColors(Color discColor, Color rogueOrbColor, Color haloColor)
            {
                if (DiscRenderer != null && DiscRenderer.sharedMaterial != null)
                    DiscRenderer.sharedMaterial.color = discColor;
                if (RogueOrbRenderer != null && RogueOrbRenderer.sharedMaterial != null)
                    RogueOrbRenderer.sharedMaterial.color = rogueOrbColor;
                if (HaloRenderer != null && HaloRenderer.sharedMaterial != null)
                {
                    HaloRenderer.sharedMaterial.color = haloColor;
                    if (HaloRenderer.sharedMaterial.HasProperty("_TintColor"))
                        HaloRenderer.sharedMaterial.SetColor("_TintColor", haloColor);
                }
            }

            public void DestroyAll()
            {
                if (Root != null)
                {
                    Object.Destroy(Root);
                    Root = null;
                }
                for (int i = 0; i < RuntimeMaterials.Count; i++)
                {
                    if (RuntimeMaterials[i] != null)
                        Object.Destroy(RuntimeMaterials[i]);
                }
                RuntimeMaterials.Clear();
                DiscRenderer = null;
                OccluderRenderer = null;
                RogueOrbRenderer = null;
                HaloRenderer = null;
                HaloTransform = null;
            }
        }

        // Canonical Purple (South) & Yellow (North) Rogue Moon palettes shared by Estate Sky and Observatory Telescope
        internal static readonly Color SouthRogueMoonDiscColor = new Color(0.84f, 0.74f, 0.98f, 0.97f);
        internal static readonly Color SouthRogueMoonOrbColor = new Color(0.18f, 0.14f, 0.28f, 1.0f);
        internal static readonly Color SouthRogueMoonHaloColor = new Color(0.56f, 0.40f, 0.96f, 0.22f);

        internal static readonly Color NorthRogueMoonDiscColor = new Color(0.98f, 0.89f, 0.62f, 0.97f);
        internal static readonly Color NorthRogueMoonOrbColor = new Color(0.22f, 0.20f, 0.16f, 1.0f);
        internal static readonly Color NorthRogueMoonHaloColor = new Color(0.98f, 0.84f, 0.44f, 0.24f);

        private readonly List<GameObject> _spawnedDailyProps = new List<GameObject>();
        private readonly List<SkyMoonInstance> _spawnedWeatherMoons = new List<SkyMoonInstance>();
        private readonly List<GameObject> _evaporatedWaterObjects = new List<GameObject>(4);
        private readonly List<bool> _evaporatedWaterPrevActive = new List<bool>(4);
        private readonly HashSet<int> _evaporatedWaterObjectIds = new HashSet<int>();
        private readonly List<Renderer> _disabledRiverRenderers = new List<Renderer>(8);
        private readonly HashSet<int> _disabledRiverRendererIds = new HashSet<int>();
        private readonly List<Collider> _disabledRiverColliders = new List<Collider>(4);
        private readonly HashSet<int> _disabledRiverColliderIds = new HashSet<int>();
        private readonly List<Collider> _disabledEastColliders = new List<Collider>();
        private readonly HashSet<int> _activatedCornerMemoRoomIds = new HashSet<int>();
        private readonly Transform[] _cornerTransformsScratch = new Transform[4];
        private bool _westRiverScanned;
        private static WeatherAndGroundsController _instance;

        private readonly List<Transform> _standaloneSpwnAnchors = new List<Transform>(8);
        private bool _standaloneAnchorsResolved;
        private int _outerBlueMemoSpawnedRoomId;
        private string _outerBlueMemoActiveRoomName = "";
        private float _nextOuterMemoSyncAt;
        private GameObject _blueMemoPropGo;

        // Always-present Day-1 submerged Verra Turtleback Tablet in West Path River + subtle water-surface glint
        private GameObject _verraTabletGo;
        private Collider _verraTabletCollider;
        private bool _verraTabletInteractRegistered;
        private GameObject _verraGlintGo;
        private Material _verraGlintMat;
        private static Texture2D _glintStarTex;
        private static Texture2D _moonDiscTex;
        private static Texture2D _moonHaloTex;
        private static Texture2D _verraTabletCloseupTex;
        private static Material _verraTabletCloseupMat;
        private static Texture2D _verraTabletBlurHintTex;
        private static Material _verraTabletBlurHintMat;
        private static Material _verraTabletFontMat;
        private static Mesh _cachedRiverbedFloorMesh;
        private static Mesh _cachedRiverbedBackupMesh;
        private static int _cachedRiverbedTerrainMeshId;
        private static int _cachedRiverbedRiverMeshId;
        private GameObject _dryRiverbedRoot;
        private bool _verraRiverTabletSpawned;
        private bool _verraTabletSeatedOnDryBed;
        private float _nextVerraTabletSpawnRetry;

        // Streaming-safe Pink river evaporation retry timer (only ticks if Pink active & river wasn't loaded yet)
        private float _nextRiverRetryTime;
        private Camera _cachedMainCam;

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
            ExpansionRegistry.MoraJaiHouseTriggered += OnMoraJaiHouseTriggered;
            ExpansionRegistry.DraftedRoomChanged += OnDraftedRoomChanged;
#if DEBUG
            DebugTools.DebugInspectorRegistry.RegisterDocument(
                "Verra Tablet (West Riverbed)",
                VerraTabletDocName,
                DebugOpenVerraTablet,
                order: 150,
                sourceFile: "WeatherAndGroundsController.cs",
                sourceMethod: "EnsureVerraTabletDocument");

            DebugTools.DebugInspectorRegistry.RegisterProvider(DebugTools.DebugInspectCategory.Documents, list =>
            {
                int idx = 0;
                foreach (var kv in OuterRoomBlueMemos)
                {
                    string room = kv.Key;
                    list.Add(new DebugTools.DebugInspectEntry
                    {
                        Category = DebugTools.DebugInspectCategory.Documents,
                        ViewerKind = DebugTools.DebugViewerKind.Document,
                        Label = "Blue Memo: " + room,
                        File = "WeatherAndGroundsController.cs",
                        Method = $"OuterRoomBlueMemos[\"{room}\"]",
                        DedupeKey = idx == 0 ? BlueMemoDocName : $"BlueMemo::{room}",
                        Open = () => DebugOpenOuterBlueMemo(room)
                    });
                    idx++;
                }
            }, order: 350, providerKey: "WeatherAndGroundsController.OuterBlueMemos");
#endif
        }

        public void OnNewDay(int dayNumber)
        {
            try
            {
                _instance = this;
                _weatherVisuals.OnNewDay();
                CleanupDailySpawnsAndDisabledObjects();
                _activatedCornerMemoRoomIds.Clear();

                ActiveWeatherColor = MoraJaiColor.None;
                IsBlackFogActive = false;
                IsSouthMoonActive = false;
                IsNorthMoonActive = false;
                IsWestRiverEvaporated = false;
                IsOrangeSnowActive = false;
                IsBlueOuterMemoUnlocked = false;
                IsBlueCornerMemosActive = false;
                _standaloneSpwnAnchors.Clear();
                _standaloneAnchorsResolved = false;
                _outerBlueMemoSpawnedRoomId = 0;
                _outerBlueMemoActiveRoomName = "";
                _nextOuterMemoSyncAt = Time.unscaledTime + 1.15f;
                _blueMemoPropGo = null;
                _nextRiverRetryTime = 0f;
                _dryRiverbedRoot = null;
                _verraTabletGo = null;
                _verraTabletCollider = null;
                _verraTabletInteractRegistered = false;
                _verraGlintGo = null;
                _verraRiverTabletSpawned = false;
                _verraTabletSeatedOnDryBed = false;
                _nextVerraTabletSpawnRetry = Time.unscaledTime + 1.05f;
                _cachedMainCam = null;

                // Attempt immediate Day-1 placement of the Verra Turtleback Tablet in the West Path River
                // (retries lazily if West Sector streams in later).
                TrySpawnSubmergedVerraTablet();

                // Re-apply permanent Estate grounds unlocks across days (EastGardenPergolaController also re-syncs once IsSlotLoaded)
                if (ExpansionSaveState.IsSlotLoaded && ExpansionSaveState.Current.EastGardenUnlocked)
                {
                    UnlockEastGardenGrounds(showToast: false);
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[WeatherAndGroundsController] OnNewDay error: {ex.Message}");
            }
        }

        private void CleanupDailySpawnsAndDisabledObjects()
        {
            UnregisterVerraTabletInteraction();

            for (int i = 0; i < _spawnedDailyProps.Count; i++)
                if (_spawnedDailyProps[i] != null) Object.Destroy(_spawnedDailyProps[i]);
            _spawnedDailyProps.Clear();

            DestroyWeatherMoons();
            RestoreEvaporatedRiverObjects();

            _disabledEastColliders.Clear();
        }

        private void DestroyWeatherMoons()
        {
            for (int i = 0; i < _spawnedWeatherMoons.Count; i++)
            {
                var inst = _spawnedWeatherMoons[i];
                if (inst == null) continue;
                if (inst.Rig != null)
                {
                    inst.Rig.DestroyAll();
                    inst.Rig = null;
                    inst.Root = null;
                }
                else if (inst.Root != null)
                {
                    Object.Destroy(inst.Root);
                    inst.Root = null;
                }
                for (int m = 0; m < inst.RuntimeMaterials.Count; m++)
                {
                    if (inst.RuntimeMaterials[m] != null)
                        Object.Destroy(inst.RuntimeMaterials[m]);
                }
                inst.RuntimeMaterials.Clear();
            }
            _spawnedWeatherMoons.Clear();
        }

        private void RestoreWestRiverIfEvaporated()
        {
            if (!IsWestRiverEvaporated) return;
            IsWestRiverEvaporated = false;

            RestoreEvaporatedRiverObjects();

            if (_dryRiverbedRoot != null)
                _dryRiverbedRoot.SetActive(false);
            UnregisterVerraTabletInteraction();
            if (_verraTabletCollider != null)
                _verraTabletCollider.enabled = false;
            if (_verraGlintGo != null)
                _verraGlintGo.SetActive(true);
        }

        private void RestoreEvaporatedRiverObjects()
        {
            var terrain = ExpansionSceneCache.GetTerrainRoot();
            var terrainCuller = terrain != null ? terrain.GetComponent<Culler>() : null;
            bool terrainForcedOff = terrainCuller != null && terrainCuller.CullingType == CullingState.Forced_off;

            for (int i = 0; i < _evaporatedWaterObjects.Count; i++)
            {
                var go = _evaporatedWaterObjects[i];
                if (go != null)
                    go.SetActive(i < _evaporatedWaterPrevActive.Count ? _evaporatedWaterPrevActive[i] : true);
            }
            _evaporatedWaterObjects.Clear();
            _evaporatedWaterPrevActive.Clear();
            _evaporatedWaterObjectIds.Clear();

            for (int i = 0; i < _disabledRiverRenderers.Count; i++)
            {
                var rend = _disabledRiverRenderers[i];
                if (rend != null && !terrainForcedOff)
                    rend.enabled = true;
            }
            _disabledRiverRenderers.Clear();
            _disabledRiverRendererIds.Clear();

            for (int i = 0; i < _disabledRiverColliders.Count; i++)
            {
                var col = _disabledRiverColliders[i];
                if (col != null) col.enabled = true;
            }
            _disabledRiverColliders.Clear();
            _disabledRiverColliderIds.Clear();
            _westRiverScanned = false;

            if (!terrainForcedOff && terrain != null)
            {
                var westSector = terrain.transform.Find("WEST SECTOR");
                var westCuller = westSector != null ? westSector.GetComponent<ExternalObjects>() : null;
                if (westCuller != null && westCuller.CullingType == CullingState.Auto)
                {
                    try { westCuller.AutoBehaviour(); } catch { }
                }
            }
        }

        /// <summary>
        /// Triggered exclusively by the Entrance Hall Reddington Snowglobe:
        /// applies the full outdoor weather visuals, audio, and physical weather world states for any of
        /// the 8 colors (Purple Rain, Green Wind, Pink Heatwave/Drought, Orange Snow, Black Dense Fog,
        /// Yellow Lightning, Blue/Red sky tints) WITHOUT firing MoraJaiHouseTriggered (no Blue/Red Chess,
        /// no Blue Memos, no Interrogation Room, no Moon Shards, no Yellow Shop Upgrades, no East Garden
        /// unlock, and no 4 Black Flame Braziers).
        /// </summary>
        public static void ActivateSnowglobeWeather(MoraJaiColor color)
        {
            if (_instance == null || color == MoraJaiColor.None) return;
            _instance.ApplySnowglobeWeatherInternal(color);
        }

        internal static void CaptureQuickSave(QuickSave.WeatherMoraJaiQuickSaveData dst)
        {
            if (dst == null) return;
            dst.ActiveWeatherColor = (int)ActiveWeatherColor;
            dst.IsBlackFogActive = IsBlackFogActive;
            dst.IsSouthMoonActive = IsSouthMoonActive;
            dst.IsNorthMoonActive = IsNorthMoonActive;
            dst.IsWestRiverEvaporated = IsWestRiverEvaporated;
            dst.IsOrangeSnowActive = IsOrangeSnowActive;
            dst.IsBlueOuterMemoUnlocked = IsBlueOuterMemoUnlocked;
            dst.IsBlueCornerMemosActive = IsBlueCornerMemosActive;
        }

        internal static void RestoreQuickSave(QuickSave.WeatherMoraJaiQuickSaveData src)
        {
            if (src == null || _instance == null) return;
            _instance.RestoreWeatherStateForQuickLoad(src);
        }

        private void RestoreWeatherStateForQuickLoad(QuickSave.WeatherMoraJaiQuickSaveData src)
        {
            try
            {
                // Sync East Garden pergola unlock against restored ExpansionSaveState
                World.EastGardenPergolaController.SetUnlockedState(ExpansionSaveState.Current.EastGardenUnlocked, persistSave: false);

                DestroyWeatherMoons();
                if (!src.IsWestRiverEvaporated)
                    RestoreWestRiverIfEvaporated();

                var targetColor = (MoraJaiColor)src.ActiveWeatherColor;
                ActiveWeatherColor = targetColor;
                IsBlackFogActive = src.IsBlackFogActive;
                IsSouthMoonActive = src.IsSouthMoonActive;
                IsNorthMoonActive = src.IsNorthMoonActive;
                IsOrangeSnowActive = src.IsOrangeSnowActive;
                IsBlueOuterMemoUnlocked = src.IsBlueOuterMemoUnlocked;
                IsBlueCornerMemosActive = src.IsBlueCornerMemosActive;

                if (targetColor != MoraJaiColor.None)
                {
                    _weatherVisuals.ApplyWeather(targetColor);
                    World.ExpansionAudioService.SetPinkDroughtRiverMuted(src.IsWestRiverEvaporated);
                }
                else
                {
                    _weatherVisuals.OnNewDay();
                    World.ExpansionAudioService.SetPinkDroughtRiverMuted(false);
                }

                // Rebuild physical dry-riverbed colliders & Verra Tablet access BEFORE Phase 4 places player!
                if (src.IsWestRiverEvaporated)
                    ActivatePinkOutcome();

                // Re-spawn South/North Sky Moons if active (Observatory telescope shard observation)
                if (src.IsSouthMoonActive)
                    ActivatePurpleOutcome();
                if (src.IsNorthMoonActive)
                    ActivateYellowOutcome();

                // Re-enable corner/outer Blue Memos if active
                if (src.IsBlueCornerMemosActive)
                    TryActivateCornerBlueMemos();
                if (src.IsBlueOuterMemoUnlocked)
                    TrySyncOuterRoomBlueMemo();

                ExpansionCore.DebugInfo(
                    $"[WeatherAndGroundsController] Restored QuickLoad weather: color={targetColor}, drought={src.IsWestRiverEvaporated}, orangeSnow={src.IsOrangeSnowActive}, blackFog={src.IsBlackFogActive}.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[WeatherAndGroundsController] RestoreWeatherStateForQuickLoad error: {ex.Message}");
            }
        }

        private void ApplySnowglobeWeatherInternal(MoraJaiColor color)
        {
            try
            {
                // Cleanly swap physical weather states without disturbing any Mora-Jai House outcomes
                if (color != MoraJaiColor.Pink)
                    RestoreWestRiverIfEvaporated();
                IsOrangeSnowActive = false;
                IsBlackFogActive = false;

                ActiveWeatherColor = color;
                _weatherVisuals.ApplyWeather(color);
                World.ExpansionAudioService.SetPinkDroughtRiverMuted(color == MoraJaiColor.Pink);

                switch (color)
                {
                    case MoraJaiColor.Pink:
                        ActivatePinkOutcome();
                        break;
                    case MoraJaiColor.Orange:
                        IsOrangeSnowActive = true;
                        break;
                    case MoraJaiColor.Black:
                        IsBlackFogActive = true;
                        break;
                        // Purple (Rain), Green (Wind), Yellow (Lightning), Blue (Gleam), Red (Crimson Dusk)
                        // are driven directly by ActiveWeatherColor + EstateWeatherVisuals with zero non-weather house triggers!
                }

                ExpansionCore.DebugInfo($"[WeatherAndGroundsController] Reddington Snowglobe applied physical weather -> {color}.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[WeatherAndGroundsController] Snowglobe weather failed for {color}: {ex}");
            }
        }

        private void OnMoraJaiHouseTriggered(MoraJaiColor color)
        {
            try
            {
                // Cleanly swap outdoor atmosphere, prior snowglobe physical states & previous sky moons
                DestroyWeatherMoons();
                if (color != MoraJaiColor.Pink)
                    RestoreWestRiverIfEvaporated();
                IsOrangeSnowActive = false;
                IsBlackFogActive = false;

                ActiveWeatherColor = color;
                _weatherVisuals.ApplyWeather(color);
                World.ExpansionAudioService.SetPinkDroughtRiverMuted(color == MoraJaiColor.Pink);
                World.ExpansionAudioService.PlayOneShot2D("Realm_Dais_Solve_2", 0.42f, 1.0f, World.MixerBus.Gameplay);

                switch (color)
                {
                    case MoraJaiColor.Blue:
                        ActivateBlueOutcome();
                        break;
                    case MoraJaiColor.Red:
                        ActivateRedOutcome();
                        break;
                    case MoraJaiColor.Purple:
                        ActivatePurpleOutcome();
                        break;
                    case MoraJaiColor.Yellow:
                        ActivateYellowOutcome();
                        break;
                    case MoraJaiColor.Green:
                        ActivateGreenOutcome();
                        break;
                    case MoraJaiColor.Pink:
                        ActivatePinkOutcome();
                        break;
                    case MoraJaiColor.Orange:
                        ActivateOrangeOutcome();
                        break;
                    case MoraJaiColor.Black:
                        ActivateBlackOutcome();
                        break;
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[WeatherAndGroundsController] Failed applying {color}: {ex}");
            }
        }

        // ── 1. BLUE: Base-Game Corner Blue Memos + Outer Room Blue Memo + Blue Chess signal ────────
        private void ActivateBlueOutcome()
        {
            IsBlueOuterMemoUnlocked = true;
            IsBlueCornerMemosActive = true;

            // Activate the base game's Blue Tents memos in all 4 Manor corner rooms (A1, E1, A9, E9),
            // bypassing vanilla's Rank 8 & Blue Tents purchase gate.
            TryActivateCornerBlueMemos();

            // Spawn the native single-card Blue Tents memo inside whichever vanilla Outer Room is drafted.
            TrySyncOuterRoomBlueMemo();
        }

        private static bool ShouldSpawnOuterRoomBlueMemo()
        {
            return IsBlueOuterMemoUnlocked || World.GardenersGraftController.IsUnlocked;
        }

        private void OnDraftedRoomChanged(string roomName)
        {
            if (IsBlueCornerMemosActive)
            {
                try
                {
                    TryActivateCornerBlueMemos();
                }
                catch (Exception ex)
                {
                    ExpansionCore.Log.Warning($"[WeatherAndGroundsController] OnDraftedRoomChanged corner Blue Memo retry failed: {ex.Message}");
                }
            }

            if (ShouldSpawnOuterRoomBlueMemo())
            {
                try
                {
                    TrySyncOuterRoomBlueMemo();
                }
                catch (Exception ex)
                {
                    ExpansionCore.Log.Warning($"[WeatherAndGroundsController] OnDraftedRoomChanged Outer Blue Memo sync failed: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Activates vanilla Blue Tents memos (MEMO CHECK / TENT MEMO CHECK) inside each of the 4 Manor
        /// corner rooms (A1, E1, A9, E9). Works for all 6 vanilla MEMO CHECK FSM patterns (Standard 1-doc,
        /// Billiard/Garage/Locker doc2, Drafting Studio, Chamber of Mirrors 4-doc, Classroom active grade,
        /// and Parlor Solution-selected winning box) even when corners are on Rank 1 or Rank 9.
        /// </summary>
        private int TryActivateCornerBlueMemos()
        {
            MoraJaiHouseManager.FindLiveCornerRoomTransforms(_cornerTransformsScratch);

            int activatedRooms = 0;
            string[] cornerLabels = { "A1", "E1", "A9", "E9" };
            for (int c = 0; c < 4; c++)
            {
                var roomTf = _cornerTransformsScratch[c];
                if (roomTf == null) continue;

                int roomId = roomTf.gameObject.GetInstanceID();
                if (_activatedCornerMemoRoomIds.Contains(roomId)) continue;

                var allTransforms = roomTf.GetComponentsInChildren<Transform>(true);
                int totalChecksFound = 0;
                int activeChecksFound = 0;
                int activatedChecks = 0;
                bool needsRetry = false;

                for (int i = 0; i < allTransforms.Length; i++)
                {
                    var tf = allTransforms[i];
                    if (tf == null) continue;
                    string n = tf.name;
                    if (string.IsNullOrEmpty(n) ||
                        n.IndexOf("MEMO CHECK", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    totalChecksFound++;
                    var checkGo = tf.gameObject;
                    // Respect room-controlled activeSelf (Classroom activates only its current grade's MEMO CHECK;
                    // Spare Room activates MEMO CHECK only when un-upgraded Blue; Parlor activates once boxes init).
                    if (!checkGo.activeSelf) continue;

                    activeChecksFound++;
                    if (TryActivateVanillaMemoCheck(tf, out bool retryLater))
                        activatedChecks++;
                    else if (retryLater)
                        needsRetry = true;
                }

                if (activatedChecks > 0 && !needsRetry)
                {
                    _activatedCornerMemoRoomIds.Add(roomId);
                    activatedRooms++;
                    ExpansionCore.DebugInfo(
                        $"[WeatherAndGroundsController] Activated vanilla Blue Memo in corner {cornerLabels[c]} " +
                        $"('{roomTf.name}', checks={activatedChecks}/{activeChecksFound}).");
                }
                else if (totalChecksFound == 0)
                {
                    // Non-Blue room (or custom room without vanilla MEMO CHECK) — no need to rescan this instance.
                    _activatedCornerMemoRoomIds.Add(roomId);
                }
            }

            return activatedRooms;
        }

        private static bool TryActivateVanillaMemoCheck(Transform memoCheckTf, out bool retryLater)
        {
            retryLater = false;
            if (memoCheckTf == null) return false;

            // Already active? Ensure any doc2 nested child is also active.
            if (EnsureActiveMemoChildrenHealthy(memoCheckTf))
                return true;

            var checkGo = memoCheckTf.gameObject;
            var fsm = checkGo.GetComponent<PlayMakerFSM>();
            bool isParlorSolutionFsm =
                fsm?.FsmVariables?.FindFsmInt("solution") != null ||
                fsm?.FsmVariables?.FindFsmInt("Solution") != null;

            if (checkGo.activeInHierarchy && fsm != null && fsm.Fsm != null)
            {
                string spawnState = ResolveMemoSpawnState(fsm);
                if (!string.IsNullOrEmpty(spawnState))
                {
                    try
                    {
                        fsm.enabled = true;
                        fsm.Fsm.SetState(spawnState);
                    }
                    catch (Exception ex)
                    {
                        ExpansionCore.Log.Warning(
                            $"[WeatherAndGroundsController] MEMO CHECK SetState('{spawnState}') on '{memoCheckTf.name}' failed: {ex.Message}");
                    }

                    if (EnsureActiveMemoChildrenHealthy(memoCheckTf))
                        return true;
                }
            }

            // If Parlor's MEMO CHECK is temporarily culled (or Solution hasn't resolved yet), retry when active
            // rather than lighting up all 3 Parlor boxes!
            if (isParlorSolutionFsm)
            {
                retryLater = true;
                return false;
            }

            // Direct activation fallback for all non-branched MEMO CHECK rooms (e.g. distance-culled Throne Room
            // _STATIC B/MEMO CHECK, or uninitialized FSM on freshly spawned room): activate every Tent Memo child.
            bool activatedAny = false;
            for (int i = 0; i < memoCheckTf.childCount; i++)
            {
                var ch = memoCheckTf.GetChild(i);
                if (ch == null) continue;
                if (!IsTentMemoChildName(ch.name)) continue;

                ActivateMemoSubtree(ch);
                activatedAny = true;
            }

            return activatedAny;
        }

        private static string ResolveMemoSpawnState(PlayMakerFSM fsm)
        {
            if (fsm == null || fsm.Fsm == null) return null;

            // All 59 vanilla MEMO CHECK FSMs follow:
            //   TargetRank check -> Outerdraft -> blue-tents BoolTest (State 8 / State 7) -> spawn state (State 4 / State 2 / State 3).
            var outerdraft = fsm.Fsm.GetState("Outerdraft");
            if (outerdraft?.Transitions != null)
            {
                for (int i = 0; i < outerdraft.Transitions.Length; i++)
                {
                    string blueCheckName = outerdraft.Transitions[i]?.ToState;
                    if (string.IsNullOrEmpty(blueCheckName)) continue;

                    var blueState = fsm.Fsm.GetState(blueCheckName);
                    if (blueState?.Transitions == null) continue;

                    for (int j = 0; j < blueState.Transitions.Length; j++)
                    {
                        string spawnStateName = blueState.Transitions[j]?.ToState;
                        if (!string.IsNullOrEmpty(spawnStateName) &&
                            !string.Equals(spawnStateName, blueCheckName, StringComparison.Ordinal) &&
                            !string.Equals(spawnStateName, "Outerdraft", StringComparison.Ordinal))
                        {
                            return spawnStateName;
                        }
                    }
                }
            }

            string[] fallbackBlueStates = { "State 8", "State 7" };
            for (int k = 0; k < fallbackBlueStates.Length; k++)
            {
                var st = fsm.Fsm.GetState(fallbackBlueStates[k]);
                if (st?.Transitions == null) continue;
                for (int j = 0; j < st.Transitions.Length; j++)
                {
                    string to = st.Transitions[j]?.ToState;
                    if (!string.IsNullOrEmpty(to)) return to;
                }
            }

            return null;
        }

        private static bool IsTentMemoChildName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.IndexOf("Tent", StringComparison.OrdinalIgnoreCase) >= 0 &&
                   name.IndexOf("Memo", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool EnsureActiveMemoChildrenHealthy(Transform memoCheckTf)
        {
            bool anyActive = false;
            for (int i = 0; i < memoCheckTf.childCount; i++)
            {
                var ch = memoCheckTf.GetChild(i);
                if (ch == null || !IsTentMemoChildName(ch.name)) continue;
                if (!ch.gameObject.activeSelf) continue;

                anyActive = true;
                // Billiard Room / Garage / Locker Room wrap `Tent Blue Memos - doc` inside `Tent Blue Memos - doc2`
                // with both inactive by default; make sure the inner doc is active too.
                for (int j = 0; j < ch.childCount; j++)
                {
                    var grand = ch.GetChild(j);
                    if (grand != null && IsTentMemoChildName(grand.name) && !grand.gameObject.activeSelf)
                        grand.gameObject.SetActive(true);
                }
            }
            return anyActive;
        }

        private static void ActivateMemoSubtree(Transform memoTf)
        {
            if (memoTf == null) return;
            memoTf.gameObject.SetActive(true);
            for (int i = 0; i < memoTf.childCount; i++)
            {
                var ch = memoTf.GetChild(i);
                if (ch != null && IsTentMemoChildName(ch.name) && !ch.gameObject.activeSelf)
                    ch.gameObject.SetActive(true);
            }
        }

#if DEBUG
        /// <summary>Debug helper for live verification of corner room Blue Memos.</summary>
        public static string DebugInspectCornerBlueMemos()
        {
            var corners = new Transform[4];
            MoraJaiHouseManager.FindLiveCornerRoomTransforms(corners);
            string[] labels = { "A1", "E1", "A9", "E9" };
            var sb = new System.Text.StringBuilder();
            sb.Append($"active={IsBlueCornerMemosActive}");
            for (int c = 0; c < 4; c++)
            {
                sb.Append($" | {labels[c]}=");
                var roomTf = corners[c];
                if (roomTf == null)
                {
                    sb.Append("<empty>");
                    continue;
                }
                sb.Append(roomTf.name);
                var all = roomTf.GetComponentsInChildren<Transform>(true);
                int mcCount = 0;
                int activeDocs = 0;
                for (int i = 0; i < all.Length; i++)
                {
                    var t = all[i];
                    if (t == null) continue;
                    if (t.name.IndexOf("MEMO CHECK", StringComparison.OrdinalIgnoreCase) >= 0 && t.gameObject.activeSelf)
                    {
                        mcCount++;
                        for (int j = 0; j < t.childCount; j++)
                        {
                            var ch = t.GetChild(j);
                            if (ch != null && IsTentMemoChildName(ch.name) && ch.gameObject.activeSelf)
                                activeDocs++;
                        }
                    }
                }
                sb.Append($"(mc={mcCount},docsOn={activeDocs})");
            }
            return sb.ToString();
        }
#endif

        private void EnsureStandaloneSpawnAnchors()
        {
            if (_standaloneAnchorsResolved) return;
            var root = GameObject.Find("/Standalone Rooms");
            if (root == null) return;
            _standaloneAnchorsResolved = true;
            _standaloneSpwnAnchors.Clear();
            for (int i = 0; i < StandaloneSpawnAnchorNames.Length; i++)
            {
                var t = root.transform.Find(StandaloneSpawnAnchorNames[i]);
                if (t != null) _standaloneSpwnAnchors.Add(t);
            }
        }

        private static string NormalizeOuterRoomName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string s = raw;
            int idx = s.IndexOf("(Clone)", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0) s = s.Substring(0, idx);
            return s.Trim();
        }

        private bool TryFindActiveOuterRoom(out Transform roomTf, out OuterRoomBlueMemoSpec spec)
        {
            roomTf = null;
            spec = null;
            EnsureStandaloneSpawnAnchors();

            for (int i = 0; i < _standaloneSpwnAnchors.Count; i++)
            {
                var a = _standaloneSpwnAnchors[i];
                if (a == null) continue;
                for (int c = 0; c < a.childCount; c++)
                {
                    var ch = a.GetChild(c);
                    if (ch == null || !ch.gameObject.activeInHierarchy) continue;
                    string norm = NormalizeOuterRoomName(ch.name);
                    if (OuterRoomBlueMemos.TryGetValue(norm, out spec))
                    {
                        roomTf = ch;
                        return true;
                    }
                }
            }

            var pool = ExpansionSceneCache.GetRoomSpawnPools();
            if (pool != null)
            {
                int count = pool.transform.childCount;
                for (int i = 0; i < count; i++)
                {
                    var ch = pool.transform.GetChild(i);
                    if (ch == null || !ch.gameObject.activeInHierarchy) continue;
                    Vector3 pos = ch.position;
                    if (pos.y < -50f) continue;
                    float dx = pos.x - OuterRoomCenter.x;
                    float dz = pos.z - OuterRoomCenter.z;
                    if (dx * dx + dz * dz > 900.0f) continue;

                    string norm = NormalizeOuterRoomName(ch.name);
                    if (OuterRoomBlueMemos.TryGetValue(norm, out spec))
                    {
                        roomTf = ch;
                        return true;
                    }
                }
            }

            return false;
        }

        private bool TrySyncOuterRoomBlueMemo()
        {
            if (!ShouldSpawnOuterRoomBlueMemo()) return false;
            if (!TryFindActiveOuterRoom(out var roomTf, out var spec)) return false;

            int roomId = roomTf.gameObject.GetInstanceID();
            if (roomId == _outerBlueMemoSpawnedRoomId && _blueMemoPropGo != null)
                return true;

            if (_blueMemoPropGo != null)
            {
                Object.Destroy(_blueMemoPropGo);
                _blueMemoPropGo = null;
            }

            var uiDoc = World.NativeDocumentHelper.CreateBlueMemoCard(BlueMemoDocName, spec.MemoText);
            if (uiDoc == null) return false;

            // Use exact calibrated room-local tabletop/surface coordinates (vanilla Outer Room furniture
            // colliders are full-height blocker boxes, so never raycast down onto them).
            _blueMemoPropGo = World.NativeDocumentHelper.SpawnBlueMemoProp(
                BlueMemoDocName,
                roomTf,
                spec.LocalPos,
                new Vector3(0f, spec.LocalYaw, 0f));

            if (_blueMemoPropGo != null)
            {
                _outerBlueMemoSpawnedRoomId = roomId;
                _outerBlueMemoActiveRoomName = spec.RoomName;
                ExpansionCore.DebugInfo(
                    $"[WeatherAndGroundsController] Spawned native Blue Memo card in Outer Room '{spec.RoomName}' at {_blueMemoPropGo.transform.position}.");
                return true;
            }

            return false;
        }

        private static GameObject EnsureBlueOuterMemoDocument(string roomNameOverride = null)
        {
            OuterRoomBlueMemoSpec spec = null;
            if (!string.IsNullOrEmpty(roomNameOverride))
                OuterRoomBlueMemos.TryGetValue(roomNameOverride.Trim(), out spec);
            if (spec == null && _instance != null && !string.IsNullOrEmpty(_instance._outerBlueMemoActiveRoomName))
                OuterRoomBlueMemos.TryGetValue(_instance._outerBlueMemoActiveRoomName, out spec);
            if (spec == null && _instance != null && _instance.TryFindActiveOuterRoom(out _, out var liveSpec))
                spec = liveSpec;
            if (spec == null)
                spec = OuterRoomBlueMemos["Toolshed"];

            return World.NativeDocumentHelper.CreateBlueMemoCard(BlueMemoDocName, spec.MemoText);
        }

#if DEBUG
        public static string DebugInspectOuterBlueMemo(string previewRoomName = null, bool openCard = false)
        {
            if (_instance == null) return "ERR: WeatherAndGroundsController not initialized.";
            if (!string.IsNullOrEmpty(previewRoomName))
            {
                var doc = EnsureBlueOuterMemoDocument(previewRoomName);
                bool opened = openCard && doc != null && World.NativeDocumentHelper.OpenVirtualDocument(BlueMemoDocName, closeBlueprintMenuFirst: true);
                return $"previewRoom={previewRoomName} doc={(doc != null)} opened={opened}";
            }

            bool synced = _instance.TrySyncOuterRoomBlueMemo();
            string posStr = _instance._blueMemoPropGo != null ? _instance._blueMemoPropGo.transform.position.ToString("F3") : "null";
            bool openedLive = openCard && _instance._blueMemoPropGo != null && World.NativeDocumentHelper.OpenDocument(_instance._blueMemoPropGo);
            return $"shouldSpawn={ShouldSpawnOuterRoomBlueMemo()} (blue={IsBlueOuterMemoUnlocked}, graft={World.GardenersGraftController.IsUnlocked}) " +
                   $"synced={synced} room='{_instance._outerBlueMemoActiveRoomName}' propPos={posStr} opened={openedLive}";
        }
#endif

        // ── 2. RED: Inject INTERROGATION ROOM + Red Chess signal ────────────────────────────────────
        private void ActivateRedOutcome()
        {
            int lists = DraftPoolService.AddRoomCopies("INTERROGATION ROOM", copies: 1, allowDuplicates: false);
            ExpansionCore.DebugInfo(
                $"[WeatherAndGroundsController] Red Mora-Jai injected 1x INTERROGATION ROOM across {lists} PLAN PICKER list(s).");
        }

        // ── 3. PURPLE: Rain + South Sky Rogue Moon ──────────────────────────────────────────────────
        private void ActivatePurpleOutcome()
        {
            IsSouthMoonActive = true;

            SpawnSkyMoon(
                "CotR_SouthSkyMoon",
                azimuthDegFromNorth: 180f,
                elevationDeg: 42f,
                distanceMeters: 740f,
                angularDiameterDeg: 3.4f,
                discColor: SouthRogueMoonDiscColor,
                rogueOrbColor: SouthRogueMoonOrbColor,
                haloColor: SouthRogueMoonHaloColor);
        }

        // ── 4. YELLOW: Lightning + North Sky Rogue Moon (+ YellowShopUpgrades) ──────────────────────
        private void ActivateYellowOutcome()
        {
            IsNorthMoonActive = true;

            SpawnSkyMoon(
                "CotR_NorthSkyMoon",
                azimuthDegFromNorth: 0f,
                elevationDeg: 42f,
                distanceMeters: 740f,
                angularDiameterDeg: 3.4f,
                discColor: NorthRogueMoonDiscColor,
                rogueOrbColor: NorthRogueMoonOrbColor,
                haloColor: NorthRogueMoonHaloColor);
        }

        // ── 5. GREEN: East Garden Open ──────────────────────────────────────────────────────────────
        private void ActivateGreenOutcome()
        {
            ExpansionSaveState.Current.EastGardenUnlocked = true;
            ExpansionSaveState.Save();
            UnlockEastGardenGrounds(showToast: false);
        }

        private void UnlockEastGardenGrounds(bool showToast)
        {
            // Bloom open the Option C Verdigris Conservatory Pergola bridging Driveway -> East Garden!
            World.EastGardenPergolaController.SetUnlockedState(unlocked: true, persistSave: false);
        }

        // ── 6. PINK: Verra Heatwave + Dry West Riverbed + Turtleback Tablet ─────────────────────────
        private void ActivatePinkOutcome()
        {
            IsWestRiverEvaporated = true;
            _nextRiverRetryTime = Time.unscaledTime + 0.75f;
            EnsureDryRiverbedWalkable();
            TryEvaporateWestRiver();

            // Ensure the carved Verra Turtleback Tablet is present and seated cleanly on the dry riverbed floor
            if (!_verraRiverTabletSpawned || _verraTabletGo == null)
                TrySpawnSubmergedVerraTablet(forceFallback: true);

            SeatVerraTabletOnDryRiverbed();

            if (_verraTabletCollider != null)
                _verraTabletCollider.enabled = true;
            if (_verraGlintGo != null)
                _verraGlintGo.SetActive(false);
            SyncVerraTabletInteractionRegistration();
        }

        /// <summary>
        /// Places the sculpted cel-shaded Verra Turtleback Sandstone Tablet centered on the West Path South River
        /// trough floor right from Day 1, with a delicate intermittent sunlight glint shimmering on the water surface
        /// above it while submerged. Remains non-interactive while submerged; becomes clickable once Pink Mora-Jai
        /// evaporates the river and exposes the walkable dry riverbed.
        /// </summary>
        private void TrySpawnSubmergedVerraTablet(bool forceFallback = false)
        {
            try
            {
                if (_verraRiverTabletSpawned && _verraTabletGo != null)
                    return;

                var terrain = ExpansionSceneCache.GetTerrainRoot();
                Transform riverTf = terrain != null
                    ? terrain.transform.Find("WEST SECTOR/_SOUTH RIVER/BRIDGE PATH/_NONSTATIC/River")
                    : null;

                // Wait until the West Sector river is actually streamed & active (never fall back to its empty origin pivot at X=31!)
                Renderer riverRend = riverTf != null ? riverTf.GetComponentInChildren<Renderer>(true) : null;
                bool riverActive = riverRend != null && riverRend.gameObject.activeInHierarchy && riverRend.bounds.size.sqrMagnitude > 1.0f;
                if (!riverActive && !forceFallback && !IsWestRiverEvaporated)
                    return;

                // Verified live West Path River trough centerline (X=[-15.10..-13.49], floor Y=-3.62..-3.70 at Z=8.35)
                Vector3 pos = FallbackWestRiverbedPos;
                bool resolvedFromScene = riverActive;

                if (IsWestRiverEvaporated &&
                    Physics.Raycast(new Vector3(pos.x, -1.0f, pos.z), Vector3.down, out var dryHit, 5.0f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) &&
                    dryHit.point.y >= -4.5f && dryHit.point.y <= -2.8f)
                {
                    pos.y = dryHit.point.y - 0.02f;
                    _verraTabletSeatedOnDryBed = true;
                }

                var ehGo = ExpansionSceneCache.GetEntranceHall();
                var master = World.TravelMementoDisplay.FindNativeMaterial(ehGo != null ? ehGo.transform : null, "Bequest__MasterMaterial");
                var outline = World.TravelMementoDisplay.FindNativeMaterial(ehGo != null ? ehGo.transform : null, "Outline");
                if (master == null && !forceFallback) return;

                Transform parent = terrain != null ? terrain.transform : null;
                Quaternion rot = Quaternion.Euler(6f, 32f, -4f);

                GameObject root = World.TravelMementoDisplay.SpawnSculptedProp(
                    TagVerraTablet,
                    VerraTabletResource,
                    parent,
                    pos,
                    rot,
                    master,
                    outline,
                    outlineThickness: 0.004f,
                    colliderSize: new Vector3(1.05f, 0.55f, 1.18f),
                    colliderCenter: new Vector3(0f, 0.22f, 0f));

                if (root == null) return;

                // Ensure solid (non-trigger) collider so center-aim Physics.Raycast hits TagVerraTablet cleanly once dry,
                // while keeping it disabled whenever the river is still flowing!
                var col = root.GetComponent<Collider>();
                if (col != null)
                {
                    col.isTrigger = false;
                    col.enabled = IsWestRiverEvaporated;
                }

                _verraTabletGo = root;
                _verraTabletCollider = col;
                _verraTabletInteractRegistered = false;
                _verraRiverTabletSpawned = true;
                _spawnedDailyProps.Add(root);

                SyncVerraTabletInteractionRegistration();
                AttachRiverGlint(root.transform);

                ExpansionCore.DebugInfo(
                    $"[WeatherAndGroundsController] Placed Verra Turtleback Tablet in West Riverbed at {pos} (fromScene={resolvedFromScene}, dry={IsWestRiverEvaporated}).");
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[WeatherAndGroundsController] Verra river tablet spawn note: {ex.Message}");
            }
        }

        private void SeatVerraTabletOnDryRiverbed()
        {
            if (_verraTabletGo == null || _verraTabletSeatedOnDryBed) return;
            if (!IsWestRiverEvaporated || _dryRiverbedRoot == null) return;

            bool prevColEnabled = _verraTabletCollider != null && _verraTabletCollider.enabled;
            if (_verraTabletCollider != null) _verraTabletCollider.enabled = false;
            try
            {
                Vector3 pos = FallbackWestRiverbedPos;
                if (Physics.Raycast(new Vector3(pos.x, -1.0f, pos.z), Vector3.down, out var hit, 5.0f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) &&
                    hit.point.y >= -4.5f && hit.point.y <= -2.8f)
                {
                    pos.y = hit.point.y - 0.02f;
                }
                _verraTabletGo.transform.position = pos;
                _verraTabletSeatedOnDryBed = true;
            }
            finally
            {
                if (_verraTabletCollider != null) _verraTabletCollider.enabled = prevColEnabled || IsWestRiverEvaporated;
            }
        }

        private void AttachRiverGlint(Transform tabletRoot)
        {
            if (_glintStarTex == null)
            {
                const int sz = 64;
                _glintStarTex = new Texture2D(sz, sz, TextureFormat.RGBA32, false)
                {
                    name = "CotR_VerraGlintStarTex",
                    wrapMode = TextureWrapMode.Clamp,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                float half = (sz - 1) * 0.5f;
                var px = new Color[sz * sz];
                for (int y = 0; y < sz; y++)
                {
                    for (int x = 0; x < sz; x++)
                    {
                        float dx = (x - half) / half;
                        float dy = (y - half) / half;
                        float r = Mathf.Sqrt(dx * dx + dy * dy);
                        float core = Mathf.Exp(-r * r * 14f);
                        float crossH = Mathf.Exp(-Mathf.Abs(dy) * 14f) * Mathf.Exp(-Mathf.Abs(dx) * 3.2f);
                        float crossV = Mathf.Exp(-Mathf.Abs(dx) * 14f) * Mathf.Exp(-Mathf.Abs(dy) * 3.2f);
                        float a = Mathf.Clamp01(core * 0.95f + (crossH + crossV) * 0.65f) * Mathf.Clamp01(1f - r);
                        px[y * sz + x] = new Color(1.0f, 0.92f, 0.72f, a);
                    }
                }
                _glintStarTex.SetPixels(px);
                _glintStarTex.Apply();
            }

            if (_verraGlintMat == null)
            {
                var sh = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Transparent") ?? Shader.Find("Unlit/Color");
                if (sh != null)
                {
                    _verraGlintMat = new Material(sh)
                    {
                        name = "CotR_VerraRiverGlintMat",
                        mainTexture = _glintStarTex,
                        color = new Color(1.0f, 0.90f, 0.68f, 0.0f),
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                }
            }

            if (_verraGlintMat == null) return;

            var glint = GameObject.CreatePrimitive(PrimitiveType.Quad);
            glint.name = "CotR_VerraRiverGlint";
            glint.transform.SetParent(tabletRoot, false);
            // Position the subtle glint at the normal river water surface (Y ~ -2.44) directly above the submerged tablet
            glint.transform.localPosition = new Vector3(0.0f, 1.18f, 0.0f);
            glint.transform.localScale = Vector3.one * 0.24f;
            var gc = glint.GetComponent<Collider>();
            if (gc != null) Object.Destroy(gc);
            var mr = glint.GetComponent<MeshRenderer>();
            if (mr != null)
            {
                mr.sharedMaterial = _verraGlintMat;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
            }
            glint.SetActive(!IsWestRiverEvaporated);
            _verraGlintGo = glint;
        }

        private void UpdateVerraRiverGlint()
        {
            if (_verraGlintGo == null || _verraGlintMat == null) return;
            if (IsWestRiverEvaporated)
            {
                if (_verraGlintGo.activeSelf) _verraGlintGo.SetActive(false);
                return;
            }

            if (_cachedMainCam == null)
                _cachedMainCam = ExpansionSceneCache.GetFirstPersonCamera();
            var cam = _cachedMainCam;
            if (cam == null || !cam.isActiveAndEnabled) return;

            Vector3 toCam = cam.transform.position - _verraGlintGo.transform.position;
            if (toCam.sqrMagnitude > 1444f) // > 38m away: skip billboard/pulse math
                return;

            // Billboard toward player camera and pulse with a gentle, poetic sunlight-on-wet-bronze shimmer
            _verraGlintGo.transform.rotation = Quaternion.LookRotation(-toCam.normalized, Vector3.up);
            float t = Time.unscaledTime;
            float wave = Mathf.Max(0f, Mathf.Sin(t * 1.45f));
            float spark = wave * wave * wave * wave; // sharp, delicate occasional glint
            float alpha = 0.06f + 0.62f * spark;
            float sc = 0.16f + 0.16f * spark;
            _verraGlintGo.transform.localScale = new Vector3(sc, sc, sc);
            _verraGlintMat.color = new Color(1.0f, 0.90f, 0.72f, alpha);
        }

        private void SyncVerraTabletInteractionRegistration()
        {
            if (!IsWestRiverEvaporated || _verraTabletCollider == null)
            {
                UnregisterVerraTabletInteraction();
                return;
            }

            if (_verraTabletInteractRegistered)
                return;

            WorldInteractionService.Instance.Register(new DelegateWorldInteractable(
                targetCollider: _verraTabletCollider,
                maxDistance: VerraTabletInteractRange,
                onClick: InteractVerraTablet,
                canInteract: () => IsWestRiverEvaporated && _verraTabletGo != null && _verraTabletGo.activeInHierarchy,
                hoverCursorIndex: CursorArbitrator.CursorWorldHand,
                allowKeyE: true,
                ignoreOccluder: ShouldIgnoreVerraTabletOccluder));
            _verraTabletInteractRegistered = true;
        }

        private void UnregisterVerraTabletInteraction()
        {
            if (_verraTabletCollider != null)
                WorldInteractionService.Instance.Unregister(_verraTabletCollider);
            _verraTabletInteractRegistered = false;
        }

        /// <summary>
        /// Allows aiming down at the exposed riverbed tablet from the grassy West Path banks without being
        /// blocked by vanilla's invisible Layer-27 riverbank barrier (`THE Terrain Main COLLIDER` /
        /// `Step terrain grass (2)`) or the dry riverbed trough collider lip.
        /// </summary>
        private bool ShouldIgnoreVerraTabletOccluder(Collider occluder)
        {
            if (occluder == null) return true;
            if (occluder.gameObject.layer == 27) return true;
            if (_dryRiverbedRoot != null && occluder.transform.IsChildOf(_dryRiverbedRoot.transform)) return true;

            var player = ExpansionSceneCache.GetPlayerTransform();
            if (player != null && (occluder.transform == player || occluder.transform.IsChildOf(player)))
                return true;

            return false;
        }

        private Transform TryEvaporateWestRiver()
        {
            Transform riverAnchor = null;
            var terrain = ExpansionSceneCache.GetTerrainRoot();
            Transform westSector = terrain != null ? terrain.transform.Find("WEST SECTOR") : null;
            if (westSector == null) return null;

            // 1. Suppress the exact verified water GameObjects via SetActive(false) + Renderer.enabled = false.
            //    Using SetActive(false) is critical because vanilla /TERRAIN (Culler) and /TERRAIN/WEST SECTOR
            //    (ExternalObjects : Culler) disable Renderer.enabled while the player is indoors and unconditionally
            //    re-enable Renderer.enabled on all cached _childRenderers when the player walks back outside!
            //    NEVER match GameObject.name substrings like "Water" or "River" (which hits bridges/rocks/grass).
            Transform exactRiver = westSector.Find("_SOUTH RIVER/BRIDGE PATH/_NONSTATIC/River");
            if (exactRiver != null)
            {
                riverAnchor = exactRiver;
                TrackAndSuppressWaterObject(exactRiver);
                DisableWaterSubtree(exactRiver);
            }

            Transform exactWaterfall = westSector.Find("_SOUTH RIVER/FAR WEST/Waterfall - Far");
            if (exactWaterfall != null)
            {
                if (riverAnchor == null) riverAnchor = exactWaterfall;
                // Suppress leaf water mesh & particle root directly (leaving sibling LL - West Cliff Spotliht intact)
                TrackAndSuppressWaterObject(exactWaterfall.Find("Waterfall - Mesh"));
                TrackAndSuppressWaterObject(exactWaterfall.Find("Waterfall Particles"));
                DisableWaterSubtree(exactWaterfall);
            }

            // 2. Catch any additional genuine water/waterfall shader renderers under _SOUTH RIVER / _NORTH RIVER
            //    strictly by material/shader name (FX_Waterfall / FX/Waterfall), tracking them unconditionally
            //    even when currently culled off indoors (rend.enabled == false), while leaving bridges/rocks/grass untouched!
            Transform[] riverRoots =
            {
                westSector.Find("_SOUTH RIVER"),
                westSector.Find("_NORTH RIVER")
            };

            for (int i = 0; i < riverRoots.Length; i++)
            {
                var t = riverRoots[i];
                if (t == null) continue;
                if (riverAnchor == null) riverAnchor = t;

                var renderers = t.GetComponentsInChildren<Renderer>(true);
                for (int r = 0; r < renderers.Length; r++)
                {
                    var rend = renderers[r];
                    if (rend == null) continue;
                    if (!IsWaterMaterialRenderer(rend)) continue;
                    TrackAndDisableRenderer(rend);
                }
            }

            _westRiverScanned = exactRiver != null;
            return riverAnchor;
        }

        private void TrackAndSuppressWaterObject(Transform tf)
        {
            if (tf == null) return;
            var go = tf.gameObject;
            if (go == null) return;

            int id = go.GetInstanceID();
            if (_evaporatedWaterObjectIds.Add(id))
            {
                _evaporatedWaterObjects.Add(go);
                _evaporatedWaterPrevActive.Add(go.activeSelf);
            }

            if (go.activeSelf)
                go.SetActive(false);
        }

        private void TrackAndDisableRenderer(Renderer rend)
        {
            if (rend == null) return;
            int id = rend.GetInstanceID();
            if (_disabledRiverRendererIds.Add(id))
                _disabledRiverRenderers.Add(rend);
            if (rend.enabled)
                rend.enabled = false;
        }

        private void TrackAndDisableCollider(Collider col)
        {
            if (col == null) return;
            int id = col.GetInstanceID();
            if (_disabledRiverColliderIds.Add(id))
                _disabledRiverColliders.Add(col);
            if (col.enabled)
                col.enabled = false;
        }

        private void EnforceWestRiverEvaporated()
        {
            for (int i = 0; i < _evaporatedWaterObjects.Count; i++)
            {
                var go = _evaporatedWaterObjects[i];
                if (go != null && go.activeSelf)
                    go.SetActive(false);
            }
            for (int i = 0; i < _disabledRiverRenderers.Count; i++)
            {
                var rend = _disabledRiverRenderers[i];
                if (rend != null && rend.enabled)
                    rend.enabled = false;
            }
            for (int i = 0; i < _disabledRiverColliders.Count; i++)
            {
                var col = _disabledRiverColliders[i];
                if (col != null && col.enabled)
                    col.enabled = false;
            }
        }

        private static bool IsWaterMaterialRenderer(Renderer rend)
        {
            var mats = rend.sharedMaterials;
            if (mats == null || mats.Length == 0) return false;
            for (int i = 0; i < mats.Length; i++)
            {
                var m = mats[i];
                if (m == null) continue;
                string mName = m.name ?? "";
                string sName = m.shader != null ? (m.shader.name ?? "") : "";
                if (mName.IndexOf("Waterfall", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    sName.IndexOf("Waterfall", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    mName.IndexOf("FX_Water", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    sName.IndexOf("FX/Water", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private void DisableWaterSubtree(Transform root)
        {
            var rs = root.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < rs.Length; i++)
                TrackAndDisableRenderer(rs[i]);

            var cs = root.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cs.Length; i++)
                TrackAndDisableCollider(cs[i]);
        }

        /// <summary>
        /// Builds airtight walkable dry-riverbed footing for Pink Mora-Jai Drought:
        ///   1. Exact riverbed trough MeshCollider extracted from readable `/TERRAIN/WEST SECTOR/Terrain - West `
        ///      (because vanilla `THE Terrain Main COLLIDER` has a void hole along the river channel!).
        ///   2. Backup safety floor MeshCollider cloned from readable `River` shifted beneath the trough so
        ///      falling through the world is impossible anywhere along the dry river.
        ///   3. Two gentle (~26 deg) visible cel-shaded earthen bank ramps (South-East & North-East of the
        ///      Verra Turtleback Tablet) so the player can walk cleanly down into the dry bed and back out
        ///      onto the grass without ever getting trapped by the steep 1.6m canyon banks.
        ///   4. Subtle invisible end-of-channel containment walls at the far South waterfall cliff and East Manor grate.
        /// </summary>
        private void EnsureDryRiverbedWalkable()
        {
            if (_dryRiverbedRoot != null)
            {
                if (!_dryRiverbedRoot.activeSelf)
                    _dryRiverbedRoot.SetActive(true);
                return;
            }
            var terrain = ExpansionSceneCache.GetTerrainRoot();
            if (terrain == null) return;

            Transform westSector = terrain.transform.Find("WEST SECTOR");
            if (westSector == null) return;

            Transform terrainWestTf = westSector.Find("Terrain - West ");
            var terrainMf = terrainWestTf != null ? terrainWestTf.GetComponent<MeshFilter>() : null;
            var terrainSrcMesh = terrainMf != null ? terrainMf.sharedMesh : null;
            if (terrainSrcMesh == null || !terrainSrcMesh.isReadable)
                return; // West sector not yet streamed in — OnUpdate retry will build it as player approaches!

            var root = new GameObject("CotR_DryRiverbedColliders");
            root.transform.position = Vector3.zero;
            root.transform.rotation = Quaternion.identity;
            _dryRiverbedRoot = root;
            _spawnedDailyProps.Add(root);

            // 1. Exact riverbed trough MeshCollider cloned in world space from `Terrain - West Standalone`
            int terrainId = terrainSrcMesh.GetInstanceID();
            if (_cachedRiverbedFloorMesh == null || _cachedRiverbedTerrainMeshId != terrainId)
            {
                _cachedRiverbedFloorMesh = BuildWorldSpaceSubsetMesh(
                    terrainSrcMesh,
                    terrainWestTf,
                    "CotR_DryRiverbedTroughMesh",
                    minX: -24.5f, maxX: 9.5f,
                    minY: -5.6f, maxY: -0.2f,
                    minZ: -20.5f, maxZ: 20.5f,
                    yOffset: 0f);
                _cachedRiverbedTerrainMeshId = terrainId;
            }
            if (_cachedRiverbedFloorMesh != null)
            {
                var troughGo = new GameObject("CotR_DryRiverbedTroughCol");
                troughGo.transform.SetParent(root.transform, false);
                var mc = troughGo.AddComponent<MeshCollider>();
                mc.sharedMesh = _cachedRiverbedFloorMesh;
            }

            // 2. Belt-and-suspenders safety floor MeshCollider from `River` shifted -1.65m strictly beneath the trough
            //    so players always stand directly on the visible `Terrain - West Standalone` riverbed floor while
            //    making void fall-through mathematically impossible anywhere along the dry river.
            Transform riverTf = westSector.Find("_SOUTH RIVER/BRIDGE PATH/_NONSTATIC/River");
            var riverMf = riverTf != null ? riverTf.GetComponent<MeshFilter>() : null;
            var riverSrcMesh = riverMf != null ? riverMf.sharedMesh : null;
            if (riverSrcMesh != null && riverSrcMesh.isReadable)
            {
                int riverId = riverSrcMesh.GetInstanceID();
                if (_cachedRiverbedBackupMesh == null || _cachedRiverbedRiverMeshId != riverId)
                {
                    _cachedRiverbedBackupMesh = BuildWorldSpaceSubsetMesh(
                        riverSrcMesh,
                        riverTf,
                        "CotR_DryRiverbedBackupFloorMesh",
                        minX: -36.0f, maxX: 11.0f,
                        minY: -4.4f, maxY: 0.5f,
                        minZ: -28.0f, maxZ: 21.0f,
                        yOffset: -1.65f);
                    _cachedRiverbedRiverMeshId = riverId;
                }
                if (_cachedRiverbedBackupMesh != null)
                {
                    var backupGo = new GameObject("CotR_DryRiverbedBackupCol");
                    backupGo.transform.SetParent(root.transform, false);
                    var mc = backupGo.AddComponent<MeshCollider>();
                    mc.sharedMesh = _cachedRiverbedBackupMesh;
                }
            }

            // 3. Smooth (~26 deg) invisible walkable bank slope colliders hugging the East canyon bank on both
            //    sides of the Verra Turtleback Tablet so the organic vanilla riverbed stays visually untouched
            //    while players can effortlessly walk down into the dry bed and back up onto the grass!
            BuildBankRampCollider(
                "CotR_DryRiverbedRamp_SouthEast",
                root.transform,
                bottomCenter: new Vector3(-13.85f, -3.96f, 2.55f),
                topCenter: new Vector3(-13.02f, -2.20f, 6.25f),
                halfWidth: 0.65f,
                apronExtend: new Vector3(0.55f, 0.0f, 0.45f));
            BuildBankRampCollider(
                "CotR_DryRiverbedRamp_NorthEast",
                root.transform,
                bottomCenter: new Vector3(-13.38f, -3.38f, 10.25f),
                topCenter: new Vector3(-11.05f, -1.44f, 13.45f),
                halfWidth: 0.72f,
                apronExtend: new Vector3(0.55f, 0.0f, 0.50f));

            // 4. Subtle end-of-channel containment walls (prevent walking off the South waterfall cliff or under the Manor grate)
            AddContainmentBox(root.transform, "CotR_DryRiverbedLimit_SouthCliff", new Vector3(-17.8f, -2.5f, -15.8f), new Vector3(7.0f, 4.8f, 0.8f));
            AddContainmentBox(root.transform, "CotR_DryRiverbedLimit_EastGrate", new Vector3(4.2f, -1.6f, 16.5f), new Vector3(0.8f, 4.8f, 8.5f));

            ExpansionCore.DebugInfo("[WeatherAndGroundsController] Built walkable dry West Riverbed colliders & bank ramps.");
        }

        private static Mesh BuildWorldSpaceSubsetMesh(
            Mesh src,
            Transform srcTransform,
            string meshName,
            float minX, float maxX,
            float minY, float maxY,
            float minZ, float maxZ,
            float yOffset)
        {
            var srcVerts = src.vertices;
            if (srcVerts == null || srcVerts.Length == 0) return null;

            var worldVerts = new Vector3[srcVerts.Length];
            var inBounds = new bool[srcVerts.Length];
            for (int i = 0; i < srcVerts.Length; i++)
            {
                Vector3 wp = srcTransform.TransformPoint(srcVerts[i]);
                wp.y += yOffset;
                worldVerts[i] = wp;
                inBounds[i] = wp.x >= minX && wp.x <= maxX &&
                              wp.y >= minY && wp.y <= maxY &&
                              wp.z >= minZ && wp.z <= maxZ;
            }

            var outVerts = new List<Vector3>(1024);
            var outTris = new List<int>(3072);
            var remap = new Dictionary<int, int>(1024);

            int subCount = src.subMeshCount;
            for (int s = 0; s < subCount; s++)
            {
                var tris = src.GetTriangles(s);
                for (int i = 0; i + 2 < tris.Length; i += 3)
                {
                    int i0 = tris[i], i1 = tris[i + 1], i2 = tris[i + 2];
                    if (!inBounds[i0] && !inBounds[i1] && !inBounds[i2])
                        continue;

                    outTris.Add(RemapVert(i0, worldVerts, remap, outVerts));
                    outTris.Add(RemapVert(i1, worldVerts, remap, outVerts));
                    outTris.Add(RemapVert(i2, worldVerts, remap, outVerts));
                }
            }

            if (outTris.Count == 0) return null;

            var mesh = new Mesh
            {
                name = meshName,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            mesh.SetVertices(outVerts.ToArray());
            mesh.SetTriangles(outTris.ToArray(), 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static int RemapVert(int srcIdx, Vector3[] worldVerts, Dictionary<int, int> remap, List<Vector3> outVerts)
        {
            if (remap.TryGetValue(srcIdx, out int idx)) return idx;
            idx = outVerts.Count;
            outVerts.Add(worldVerts[srcIdx]);
            remap[srcIdx] = idx;
            return idx;
        }

        private static void BuildBankRampCollider(
            string name,
            Transform parent,
            Vector3 bottomCenter,
            Vector3 topCenter,
            float halfWidth,
            Vector3 apronExtend)
        {
            Vector3 run = topCenter - bottomCenter;
            Vector3 horiz = new Vector3(run.x, 0f, run.z);
            if (horiz.sqrMagnitude < 0.01f) return;
            Vector3 fwd = horiz.normalized;
            Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized * halfWidth;

            Vector3 bL = bottomCenter - right;
            Vector3 bR = bottomCenter + right;
            Vector3 tL = topCenter - right;
            Vector3 tR = topCenter + right;
            Vector3 aL = tL + apronExtend;
            Vector3 aR = tR + apronExtend;

            var verts = new Vector3[] { bL, bR, tL, tR, aL, aR };
            var tris = new int[]
            {
                // Walkable sloped ramp surface + flat top lip apron (normals pointing +Y)
                0, 2, 3,
                0, 3, 1,
                2, 4, 5,
                2, 5, 3
            };

            var mesh = new Mesh
            {
                name = name + "_ColMesh",
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();

            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var mc = go.AddComponent<MeshCollider>();
            mc.sharedMesh = mesh;
        }

        private static void AddContainmentBox(Transform parent, string name, Vector3 center, Vector3 size)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = center;
            var box = go.AddComponent<BoxCollider>();
            box.size = size;
            box.isTrigger = false;
        }

        // ── 7. ORANGE: Snow + North-Edge Tunnel Exit (3D Belvedere owned by BelvedereController) ──
        private void ActivateOrangeOutcome()
        {
            IsOrangeSnowActive = true;
        }

        // ── 8. BLACK: Dense Slate Fog (Awakens Wave 2's 4 Orindian Braziers) ────────────────────────
        private void ActivateBlackOutcome()
        {
            IsBlackFogActive = true;
        }

        public void OnUpdate()
        {
            try
            {
                _weatherVisuals.OnUpdate();
                UpdateWeatherMoons();

                // Lazy sync for Outer Room Blue Memo (triggers under Blue Four Corners OR Gardener's Graft)
                if (ShouldSpawnOuterRoomBlueMemo() && _blueMemoPropGo == null && Time.unscaledTime >= _nextOuterMemoSyncAt)
                {
                    _nextOuterMemoSyncAt = Time.unscaledTime + 1.55f;
                    TrySyncOuterRoomBlueMemo();
                }

                // Lazy streaming-safe spawn for the Day-1 peeking Verra Turtleback Tablet in the West Path River
                if (!_verraRiverTabletSpawned && Time.unscaledTime >= _nextVerraTabletSpawnRetry)
                {
                    _nextVerraTabletSpawnRetry = Time.unscaledTime + 1.85f;
                    var p = ExpansionSceneCache.GetPlayerTransform();
                    if (p != null && p.position.x < 22f)
                        TrySpawnSubmergedVerraTablet();
                }

                UpdateVerraRiverGlint();

                // Streaming-safe Pink river evaporation & walkable riverbed build:
                // Continuously enforce suppression against vanilla Culler / ExternalObjects / CULL GRID re-activation
                // (zero-alloc O(k) check over cached water targets) and build walkable riverbed once West Sector streams in.
                if (IsWestRiverEvaporated && Time.unscaledTime >= _nextRiverRetryTime)
                {
                    _nextRiverRetryTime = Time.unscaledTime + 0.75f;
                    if (!_westRiverScanned)
                        TryEvaporateWestRiver();
                    else
                        EnforceWestRiverEvaporated();

                    if (_dryRiverbedRoot == null || !_dryRiverbedRoot.activeSelf)
                    {
                        var p = ExpansionSceneCache.GetPlayerTransform();
                        if (p != null && p.position.x < 18f)
                        {
                            EnsureDryRiverbedWalkable();
                            if (_dryRiverbedRoot != null && !_verraTabletSeatedOnDryBed)
                                SeatVerraTabletOnDryRiverbed();
                        }
                    }
                    else if (!_verraTabletSeatedOnDryBed)
                    {
                        SeatVerraTabletOnDryRiverbed();
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[WeatherAndGroundsController] OnUpdate error: {ex.Message}");
            }
        }


#if DEBUG
        /// <summary>Debug inspector: room names that each carry their own Outer Room Blue Memo.</summary>
        public static string[] DebugOuterBlueMemoRooms()
        {
            var keys = new List<string>(OuterRoomBlueMemos.Keys);
            return keys.ToArray();
        }

        /// <summary>Debug inspector: builds + opens the Blue Memo card for a specific Outer Room.</summary>
        public static bool DebugOpenOuterBlueMemo(string roomName)
        {
            var doc = EnsureBlueOuterMemoDocument(roomName);
            return doc != null && World.NativeDocumentHelper.OpenVirtualDocument(BlueMemoDocName, closeBlueprintMenuFirst: false);
        }
#endif

        private void InteractVerraTablet()
        {
            if (!ExpansionSaveState.Current.WestRiverbedTabletRead)
            {
                ExpansionSaveState.Current.WestRiverbedTabletRead = true;
                ExpansionSaveState.Save();
            }

            OpenVerraTabletNativeDocument();
        }

#if DEBUG
        public static bool DebugOpenVerraTablet()
        {
            var uiDoc = EnsureVerraTabletDocument();
            return uiDoc != null && World.NativeDocumentHelper.OpenVirtualDocument(VerraTabletDocName, closeBlueprintMenuFirst: true);
        }
#endif

        private static void OpenVerraTabletNativeDocument()
        {
            var uiDoc = EnsureVerraTabletDocument();
            if (uiDoc == null || !World.NativeDocumentHelper.OpenVirtualDocument(VerraTabletDocName, closeBlueprintMenuFirst: false))
                ExpansionCore.Log.Warning("[WeatherAndGroundsController] Could not open native 3D Verra Tablet document.");
        }

        private static Material EnsureVerraTabletCloseupMaterial()
        {
            if (_verraTabletCloseupMat != null) return _verraTabletCloseupMat;

            if (_verraTabletCloseupTex == null)
            {
                byte[] bytes = EmbeddedAssetLoader.ReadBytes(Assembly.GetExecutingAssembly(), VerraTabletCloseupResource);
                _verraTabletCloseupTex = EmbeddedAssetLoader.DecodeTexture(
                    cacheKey: null,
                    texName: "CotR_VerraTabletCloseupTex",
                    pngOrJpgBytes: bytes,
                    mipChain: true,
                    filterMode: FilterMode.Bilinear,
                    wrapMode: TextureWrapMode.Clamp,
                    anisoLevel: 4);
            }

            if (_verraTabletCloseupTex == null) return null;

            var sh = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Transparent");
            if (sh == null) return null;

            _verraTabletCloseupMat = new Material(sh)
            {
                name = "CotR_VerraTabletCloseupMat",
                mainTexture = _verraTabletCloseupTex,
                color = new Color(0.95f, 0.93f, 0.92f, 1f),
                renderQueue = 2900, // Strictly behind TMP Transparent queue (3000) so off-center L30 text is never occluded
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            return _verraTabletCloseupMat;
        }

        private static GameObject EnsureVerraTabletDocument()
        {
            string[] pages =
            {
                "When the clouds part\nfor a clear blue sky,\na Blue Memo appears\nin the Outer Room."
            };

            string[] magSecrets =
            {
                "Gardener-blessed Outer Rooms\nalways have a Blue Memo."
            };

            var docGo = World.NativeDocumentHelper.CreateMultiPageLetter(
                VerraTabletDocName,
                pages,
                magnifiedSecrets: magSecrets,
                magFov: 9.5f,
                includeLetterheadOnPage1: false,
                envelopeCoverText: null,
                hideEnvelopeStamp: true,
                preferredFontHint: "book",
                fontSizeScale: 1.0f,
                paperTint: null,
                inkColor: new Color(0.93f, 0.86f, 0.72f, 1f));

            if (docGo == null) return null;

            var page1 = docGo.transform.Find("Page 1");
            if (page1 == null || page1.Find("TurtlebackTabletPlate") != null)
                return docGo;

            // Single carved stone tablet (matches vanilla Cloister Note - doc): strip FLIP CLICK / rewired TURN
            // so Page Turn Buttons never shows "Next page", and keep Page 1 active whenever the document opens.
            var flipTf = docGo.transform.Find("FLIP CLICK");
            if (flipTf != null)
                Object.DestroyImmediate(flipTf.gameObject);

            page1.gameObject.SetActive(true);

            // Center the turtleback tablet cleanly in /UI OVERLAY CAM
            page1.localPosition = Vector3.zero;

            var textTf = page1.Find("Text");
            var secretTf = page1.Find("SecretMagText_L30");
            Quaternion facingRot = textTf != null ? textTf.localRotation : new Quaternion(0f, 0.7071068f, -0.7071068f, 0f);

            // Compensate for DOCUMENTS non-uniform scale (2.339, 1.728, 1.960) so both the turtle art & glyphs stay 1:1 unstretched
            const float aspectCompX = 1.960f / 2.339f;
            const float plateHeight = 2.86f;
            const float plateWidth = plateHeight * aspectCompX;

            var plateMat = EnsureVerraTabletCloseupMaterial();
            if (plateMat != null)
            {
                var paperTf = page1.Find("PAPER");
                if (paperTf != null) paperTf.gameObject.SetActive(false);

                var plateGo = GameObject.CreatePrimitive(PrimitiveType.Quad);
                plateGo.name = "TurtlebackTabletPlate";
                plateGo.layer = 28; // UI documents (visible in both /UI OVERLAY CAM and Cosimo Mag)
                plateGo.transform.SetParent(page1, false);
                plateGo.transform.localPosition = Vector3.zero;
                plateGo.transform.localRotation = facingRot;
                plateGo.transform.localScale = new Vector3(plateWidth, plateHeight, 1f);

                var plateCol = plateGo.GetComponent<Collider>();
                if (plateCol != null) Object.Destroy(plateCol);

                var plateMr = plateGo.GetComponent<MeshRenderer>();
                if (plateMr != null)
                {
                    plateMr.sharedMaterial = plateMat;
                    plateMr.lightProbeUsage = LightProbeUsage.Off;
                    plateMr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                    plateMr.shadowCastingMode = ShadowCastingMode.Off;
                    plateMr.receiveShadows = false;
                }
            }

            // Position primary engraved inscription (Layer 28) centered on the dark slate plaque above the bronze divider rule
            if (textTf != null)
            {
                textTf.gameObject.layer = 28;
                textTf.localPosition = new Vector3(0f, 0.015f, -0.055f);
                textTf.localScale = new Vector3(0.15f * aspectCompX, 0.15f, 0.15f);

                var rt = textTf.GetComponent<RectTransform>();
                if (rt != null)
                {
                    rt.anchorMin = new Vector2(0.5f, 0.5f);
                    rt.anchorMax = new Vector2(0.5f, 0.5f);
                    rt.pivot = new Vector2(0.5f, 0.5f);
                    rt.sizeDelta = new Vector2(5.20f, 5.20f);
                }

                var tmp = textTf.GetComponent<TextMeshPro>();
                if (tmp != null)
                {
                    var tabletFontMat = EnsureVerraTabletFontMaterial(tmp.font, tmp.fontSharedMaterial);
                    if (tabletFontMat != null)
                        tmp.fontSharedMaterial = tabletFontMat;
                    tmp.margin = Vector4.zero;
                    tmp.enableAutoSizing = false;
                    tmp.alignment = TextAlignmentOptions.Center;
                    tmp.enableWordWrapping = true;
                    tmp.fontSize = 3.95f;
                    tmp.lineSpacing = 18f;
                    tmp.color = new Color(0.93f, 0.86f, 0.72f, 1f);
                }
            }

            // Position Magnifying-Glass-ONLY micro-engraving (Layer 30) cleanly below the bronze divider rule,
            // paired with a Layer 29 (unmagnified-only) blurred micro-carving hint so players can visibly tell
            // tiny unreadable script sits beneath the divider rule until inspected through Cosimo Mag!
            if (secretTf != null)
            {
                secretTf.gameObject.layer = 30;
                secretTf.localPosition = new Vector3(0f, 0.018f, 0.568f);
                secretTf.localScale = new Vector3(0.15f * aspectCompX, 0.15f, 0.15f);

                var srt = secretTf.GetComponent<RectTransform>();
                if (srt != null)
                {
                    srt.anchorMin = new Vector2(0.5f, 0.5f);
                    srt.anchorMax = new Vector2(0.5f, 0.5f);
                    srt.pivot = new Vector2(0.5f, 0.5f);
                    srt.sizeDelta = new Vector2(4.45f, 1.15f);
                }

                var secTmp = secretTf.GetComponent<TextMeshPro>();
                if (secTmp != null)
                {
                    var tabletFontMat = EnsureVerraTabletFontMaterial(secTmp.font, secTmp.fontSharedMaterial);
                    if (tabletFontMat != null)
                        secTmp.fontSharedMaterial = tabletFontMat;
                    secTmp.margin = Vector4.zero;
                    secTmp.enableAutoSizing = false;
                    secTmp.alignment = TextAlignmentOptions.Center;
                    secTmp.enableWordWrapping = true;
                    secTmp.fontSize = 1.95f;
                    secTmp.lineSpacing = 10f;
                    secTmp.color = new Color(0.95f, 0.88f, 0.74f, 1f);
                }

                var blurHintMat = EnsureVerraTabletBlurHintMaterial();
                if (blurHintMat != null)
                {
                    var blurGo = GameObject.CreatePrimitive(PrimitiveType.Quad);
                    blurGo.name = "SecretMagBlurHint_L29";
                    blurGo.layer = 29; // UI doc hidden: visible normally, culled inside Cosimo Mag lens!
                    blurGo.transform.SetParent(page1, false);
                    blurGo.transform.localPosition = new Vector3(0f, 0.018f, 0.568f);
                    blurGo.transform.localRotation = facingRot;
                    blurGo.transform.localScale = new Vector3(0.58f * aspectCompX, 0.138f, 1f);

                    var blurCol = blurGo.GetComponent<Collider>();
                    if (blurCol != null) Object.Destroy(blurCol);

                    var blurMr = blurGo.GetComponent<MeshRenderer>();
                    if (blurMr != null)
                    {
                        blurMr.sharedMaterial = blurHintMat;
                        blurMr.lightProbeUsage = LightProbeUsage.Off;
                        blurMr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                        blurMr.shadowCastingMode = ShadowCastingMode.Off;
                        blurMr.receiveShadows = false;
                    }
                }
            }

            return docGo;
        }

        /// <summary>
        /// Clones the native book TMP font material with a pure white <c>_FaceColor</c> so light engraved
        /// ivory/gold <c>tmp.color</c> values render crisply atop the dark Verra slate plaque instead of
        /// multiplying against the vanilla book material's dark ink <c>_FaceColor</c>.
        /// </summary>
        private static Material EnsureVerraTabletFontMaterial(TMP_FontAsset font, Material sourceMat)
        {
            if (_verraTabletFontMat != null) return _verraTabletFontMat;

            var baseMat = sourceMat ?? (font != null ? font.material : null);
            if (baseMat == null) return null;

            _verraTabletFontMat = new Material(baseMat)
            {
                name = "CotR_VerraTabletFontMat",
                renderQueue = 3000, // Strictly above TurtlebackTabletPlate (2900)
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            if (_verraTabletFontMat.HasProperty("_FaceColor"))
                _verraTabletFontMat.SetColor("_FaceColor", Color.white);
            if (_verraTabletFontMat.HasProperty("_FaceDilate"))
                _verraTabletFontMat.SetFloat("_FaceDilate", 0f);
            return _verraTabletFontMat;
        }

        /// <summary>
        /// Generates a soft-blurred two-line micro-carving texture rendered on Layer 29 (UI doc hidden)
        /// beneath the turtle tablet's bronze divider rule. Without the Magnifying Glass it reads as
        /// delicate unreadable micro-writing; inside Cosimo Mag (Layer 30) it vanishes and snaps into crisp text.
        /// </summary>
        private static Material EnsureVerraTabletBlurHintMaterial()
        {
            if (_verraTabletBlurHintMat != null) return _verraTabletBlurHintMat;

            if (_verraTabletBlurHintTex == null)
            {
                const int w = 256;
                const int h = 64;
                var bufA = new float[w * h];
                var bufB = new float[w * h];

                // Synthesize two centered lines of fine pseudo-glyph strokes matching:
                //   Line 1: "Gardener-blessed Outer Rooms" (wider, upper band)
                //   Line 2: "always have a Blue Memo."     (slightly narrower, lower band)
                int[] lineCentersY = { 41, 21 };
                int[] lineStartsX  = { 16, 30 };
                int[] lineEndsX    = { 240, 226 };
                int[][] wordGapsX  =
                {
                    new[] { 126, 178 },
                    new[] { 78, 118, 134, 174 }
                };

                for (int li = 0; li < 2; li++)
                {
                    int cy = lineCentersY[li];
                    int x0 = lineStartsX[li];
                    int x1 = lineEndsX[li];
                    int[] gaps = wordGapsX[li];

                    for (int x = x0; x < x1; x++)
                    {
                        bool inGap = false;
                        for (int g = 0; g < gaps.Length; g++)
                        {
                            if (Mathf.Abs(x - gaps[g]) <= 4) { inGap = true; break; }
                        }
                        if (inGap) continue;

                        // Deterministic micro-letter rhythm (stems + ascenders + slight letter spacing)
                        int cell = (x - x0) % 6;
                        if (cell == 5) continue;
                        uint hash = (uint)((x * 2654435761u) ^ (uint)(li * 97531));
                        hash ^= hash >> 13;
                        float stem = ((hash & 7u) < 5u) ? 1.0f : 0.45f;
                        int topExt = ((hash >> 3) & 7u) == 0u ? 5 : 3;
                        int botExt = ((hash >> 6) & 7u) == 0u ? 4 : 3;

                        for (int dy = -botExt; dy <= topExt; dy++)
                        {
                            int y = cy + dy;
                            if (y < 2 || y >= h - 2) continue;
                            float vShape = 1f - Mathf.Abs(dy) / (float)(Mathf.Max(topExt, botExt) + 1.5f);
                            float ink = stem * vShape * (cell == 0 || cell == 2 ? 0.92f : 0.65f);
                            bufA[y * w + x] = Mathf.Max(bufA[y * w + x], ink);
                        }
                    }
                }

                // Three separable box-blur passes produce authentic out-of-focus unreadable micro-engraving
                for (int pass = 0; pass < 3; pass++)
                {
                    // Horizontal blur (radius 2)
                    for (int y = 0; y < h; y++)
                    {
                        int row = y * w;
                        for (int x = 0; x < w; x++)
                        {
                            float sum = 0f;
                            for (int dx = -2; dx <= 2; dx++)
                                sum += bufA[row + Mathf.Clamp(x + dx, 0, w - 1)];
                            bufB[row + x] = sum * 0.2f;
                        }
                    }
                    // Vertical blur (radius 2)
                    for (int y = 0; y < h; y++)
                    {
                        for (int x = 0; x < w; x++)
                        {
                            float sum = 0f;
                            for (int dy = -2; dy <= 2; dy++)
                                sum += bufB[Mathf.Clamp(y + dy, 0, h - 1) * w + x];
                            bufA[y * w + x] = sum * 0.2f;
                        }
                    }
                }

                var px = new Color[w * h];
                for (int i = 0; i < px.Length; i++)
                {
                    float a = Mathf.Clamp01(bufA[i] * 1.45f) * 0.68f;
                    px[i] = new Color(0.95f, 0.88f, 0.74f, a);
                }

                var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
                {
                    name = "CotR_VerraTabletBlurHintTex",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                tex.SetPixels(px);
                tex.Apply(false, true);
                _verraTabletBlurHintTex = tex;
            }

            var sh = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Transparent");
            if (sh == null) return null;

            _verraTabletBlurHintMat = new Material(sh)
            {
                name = "CotR_VerraTabletBlurHintMat",
                mainTexture = _verraTabletBlurHintTex,
                color = Color.white,
                renderQueue = 3000, // Above TurtlebackTabletPlate (2900) so blurred micro-carving renders cleanly atop the slate
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            return _verraTabletBlurHintMat;
        }

        private void UpdateWeatherMoons()
        {
            if (_spawnedWeatherMoons.Count == 0) return;

            bool hideInIsolatedZone = Orindia.B2WorldIsolator.IsIsolated;
            var cam = ExpansionSceneCache.GetFirstPersonCamera() ?? ExpansionSceneCache.GetPlayerCamera();

            for (int i = 0; i < _spawnedWeatherMoons.Count; i++)
            {
                var inst = _spawnedWeatherMoons[i];
                if (inst == null || inst.Root == null) continue;

                bool shouldShow = !hideInIsolatedZone;
                if (inst.Root.activeSelf != shouldShow)
                    inst.Root.SetActive(shouldShow);
                if (!shouldShow || cam == null) continue;

                // Anchor the distant moon to the camera along its fixed celestial direction vector
                // so lateral movement across the estate produces zero parallax while foreground
                // manor roofs, trees, and distant hills (<540m) naturally occlude the 740m moon.
                inst.Root.transform.position = cam.transform.position + inst.SkyDirection * inst.Distance;
            }
        }

        internal static Texture2D GetOrCreateMoonDiscTexture()
        {
            if (_moonDiscTex != null) return _moonDiscTex;

            const int sz = 256;
            _moonDiscTex = new Texture2D(sz, sz, TextureFormat.RGBA32, true)
            {
                name = "CotR_SkyMoonDiscTex",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };

            float half = (sz - 1) * 0.5f;
            var px = new Color[sz * sz];
            for (int y = 0; y < sz; y++)
            {
                float ny = (y - half) / half;
                for (int x = 0; x < sz; x++)
                {
                    float nx = (x - half) / half;
                    float r = Mathf.Sqrt(nx * nx + ny * ny);
                    if (r >= 0.985f)
                    {
                        px[y * sz + x] = new Color(1f, 1f, 1f, 0f);
                        continue;
                    }

                    // Crisp painterly edge feathering
                    float edgeAlpha = r <= 0.945f ? 1f : Mathf.Clamp01((0.985f - r) / 0.04f);

                    // Subtle directional limb shading + hand-painted lunar maria washes
                    float limb = 0.86f + 0.14f * Mathf.Clamp01(1f - r * r * 0.85f);
                    float directional = 0.92f + 0.08f * Mathf.Clamp01((-nx * 0.45f + ny * 0.55f) * 0.5f + 0.5f);

                    // Layered soft crater / sea blobs (deterministic, zero external texture needed)
                    float m1 = Mathf.Exp(-((nx + 0.24f) * (nx + 0.24f) + (ny - 0.18f) * (ny - 0.18f)) * 7.5f);
                    float m2 = Mathf.Exp(-((nx - 0.28f) * (nx - 0.28f) + (ny + 0.12f) * (ny + 0.12f)) * 9.5f);
                    float m3 = Mathf.Exp(-((nx + 0.06f) * (nx + 0.06f) + (ny + 0.34f) * (ny + 0.34f)) * 12.0f);
                    float m4 = Mathf.Exp(-((nx - 0.12f) * (nx - 0.12f) + (ny - 0.36f) * (ny - 0.36f)) * 15.0f);
                    float maria = Mathf.Clamp01(m1 * 0.20f + m2 * 0.18f + m3 * 0.14f + m4 * 0.12f);

                    // Subtle crater rim highlights
                    float c1d = Mathf.Sqrt((nx - 0.32f) * (nx - 0.32f) + (ny - 0.28f) * (ny - 0.28f));
                    float crater1 = Mathf.Exp(-Mathf.Pow((c1d - 0.12f) * 14f, 2f)) * 0.06f;

                    float luma = Mathf.Clamp01(limb * directional - maria + crater1);
                    px[y * sz + x] = new Color(luma, luma, luma, edgeAlpha);
                }
            }
            _moonDiscTex.SetPixels(px);
            _moonDiscTex.Apply(true, false);
            return _moonDiscTex;
        }

        internal static Texture2D GetOrCreateMoonHaloTexture()
        {
            if (_moonHaloTex != null) return _moonHaloTex;

            const int sz = 128;
            _moonHaloTex = new Texture2D(sz, sz, TextureFormat.RGBA32, false)
            {
                name = "CotR_SkyMoonHaloTex",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };

            float half = (sz - 1) * 0.5f;
            var px = new Color[sz * sz];
            for (int y = 0; y < sz; y++)
            {
                float ny = (y - half) / half;
                for (int x = 0; x < sz; x++)
                {
                    float nx = (x - half) / half;
                    float r = Mathf.Sqrt(nx * nx + ny * ny);
                    float falloff = Mathf.Clamp01(1f - r);
                    float glow = Mathf.Exp(-r * r * 4.4f) * falloff * falloff;
                    px[y * sz + x] = new Color(1f, 1f, 1f, glow);
                }
            }
            _moonHaloTex.SetPixels(px);
            _moonHaloTex.Apply();
            return _moonHaloTex;
        }

        private const int SkyMoonLayer = 27; // Vanilla NO LIGHT layer (same as /TERRAIN/MOONS & Fogless CLOUDS)
        internal const float VanillaBillboardMoonLocalDiameter = 2.32f;

        /// <summary>
        /// Clones the base-game Rogue Moon rig (/TERRAIN/MOONS/day 46 Eclipse/BILBOARD MOON: hand-painted
        /// billboardatlas watercolor disc + circle BluePrince/OccluderShader crescent cutout + dark ROGUE MOON orb
        /// nestled in the left spine + optional soft atmospheric halo).
        /// Shared by both the Estate Sky moons (WeatherAndGroundsController) and the Observatory Telescope
        /// eyepiece moon (MoonDaggerCrafting) so both views share identical canonical Rogue Moon iconography.
        ///
        /// Local orientation convention on the returned root:
        ///   local +Y = mesh front normal (facing camera)
        ///   local +Z = screen left (crescent thick spine + ROGUE MOON orb at ~9 o'clock)
        ///   local +X = screen up (12 o'clock), so the crescent opens cleanly RIGHT (~3 o'clock).
        /// </summary>
        internal static VanillaRogueMoonRig TryInstantiateVanillaRogueMoonRig(
            string objName,
            Transform parent,
            Vector3 localOrWorldPos,
            Quaternion localOrWorldRot,
            float desiredDiameter,
            int layer,
            Color discColor,
            Color rogueOrbColor,
            Color haloColor,
            int baseRenderQueue = 2900,
            float circleLocalY = 0.12f,
            float rogueOrbLocalY = 0.20f,
            float haloLocalY = -0.15f,
            float haloScaleMultiplier = 2.15f)
        {
            var terrainRoot = ExpansionSceneCache.GetTerrainRoot();
            Transform vanillaMoonTf = terrainRoot != null
                ? terrainRoot.transform.Find("MOONS/day 46 Eclipse/BILBOARD MOON")
                : null;

            var spriteShader = Shader.Find("Sprites/Default")
                ?? Shader.Find("Unlit/Transparent")
                ?? Shader.Find("Unlit/Color");
            if (vanillaMoonTf == null || spriteShader == null)
                return null;

            var haloShader = Shader.Find("Legacy Shaders/Particles/Additive")
                ?? Shader.Find("Mobile/Particles/Additive")
                ?? spriteShader;

            float rigUniformScale = desiredDiameter / VanillaBillboardMoonLocalDiameter;
            var rig = new VanillaRogueMoonRig();

            var root = Object.Instantiate(vanillaMoonTf.gameObject);
            root.name = objName;
            root.layer = layer;
            root.transform.SetParent(parent, false);
            if (parent != null)
            {
                root.transform.localPosition = localOrWorldPos;
                root.transform.localRotation = localOrWorldRot;
            }
            else
            {
                root.transform.position = localOrWorldPos;
                root.transform.rotation = localOrWorldRot;
            }
            root.transform.localScale = Vector3.one * rigUniformScale;
            root.SetActive(true);
            rig.Root = root;

            // Strip the unused vanilla 4157m Spot Light (intensity=15) so it never blasts the scene!
            Transform spotTf = root.transform.Find("Spot Light");
            if (spotTf != null)
                Object.Destroy(spotTf.gameObject);

            // Extract vanilla hand-painted lunar billboardatlas texture before swapping shader
            var mainMr = root.GetComponent<MeshRenderer>();
            Texture mainTex = (mainMr != null && mainMr.sharedMaterial != null)
                ? mainMr.sharedMaterial.mainTexture
                : null;

            // 1. Main crescent disc (unlit fogless Sprites/Default, rq = base+2: after background/halo & occluder)
            if (mainMr != null)
            {
                var mainMat = new Material(spriteShader)
                {
                    name = objName + "_DiscMat",
                    mainTexture = mainTex,
                    color = discColor,
                    renderQueue = baseRenderQueue + 2,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                rig.RuntimeMaterials.Add(mainMat);
                mainMr.sharedMaterial = mainMat;
                mainMr.enabled = true;
                mainMr.shadowCastingMode = ShadowCastingMode.Off;
                mainMr.receiveShadows = false;
                mainMr.lightProbeUsage = LightProbeUsage.Off;
                mainMr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                rig.DiscRenderer = mainMr;
            }

            // 2. Vanilla crescent occluder (`circle` using BluePrince/OccluderShader: Blend Zero One + ZWrite On).
            //    Runs at rq = base+1 (AFTER background & halo, BEFORE disc at base+2) so it leaves sky/stars/halo
            //    untouched while punching the crisp canonical Rogue Moon crescent cutout out of the disc.
            Transform circleTf = root.transform.Find("circle");
            if (circleTf != null)
            {
                circleTf.gameObject.layer = layer;
                circleTf.gameObject.SetActive(true);
                circleTf.localPosition = new Vector3(-0.26f, circleLocalY, -0.343f);
                circleTf.localRotation = Quaternion.identity;
                circleTf.localScale = new Vector3(0.9141f, 0.9141f, 0.9707f);

                var circleMr = circleTf.GetComponent<MeshRenderer>();
                if (circleMr != null && circleMr.sharedMaterial != null)
                {
                    var occMat = new Material(circleMr.sharedMaterial)
                    {
                        name = objName + "_OccluderMat",
                        renderQueue = baseRenderQueue + 1,
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                    rig.RuntimeMaterials.Add(occMat);
                    circleMr.sharedMaterial = occMat;
                    circleMr.enabled = true;
                    circleMr.shadowCastingMode = ShadowCastingMode.Off;
                    circleMr.receiveShadows = false;
                    circleMr.lightProbeUsage = LightProbeUsage.Off;
                    circleMr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                    rig.OccluderRenderer = circleMr;
                }
            }

            // 3. Vanilla dark ROGUE MOON orb nestled inside the crescent's left belly (rq = base+3)
            Transform rogueTf = root.transform.Find("ROGUE MOON");
            if (rogueTf != null)
            {
                rogueTf.gameObject.layer = layer;
                rogueTf.gameObject.SetActive(true);
                rogueTf.localPosition = new Vector3(-0.02f, rogueOrbLocalY, 0.75f);
                rogueTf.localRotation = Quaternion.identity;
                rogueTf.localScale = new Vector3(0.1931f, 0.1931f, 0.1931f);

                var rogueMr = rogueTf.GetComponent<MeshRenderer>();
                if (rogueMr != null)
                {
                    Texture rogueTex = (rogueMr.sharedMaterial != null && rogueMr.sharedMaterial.mainTexture != null)
                        ? rogueMr.sharedMaterial.mainTexture
                        : mainTex;
                    var rogueMat = new Material(spriteShader)
                    {
                        name = objName + "_RogueOrbMat",
                        mainTexture = rogueTex,
                        color = rogueOrbColor,
                        renderQueue = baseRenderQueue + 3,
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                    rig.RuntimeMaterials.Add(rogueMat);
                    rogueMr.sharedMaterial = rogueMat;
                    rogueMr.enabled = true;
                    rogueMr.shadowCastingMode = ShadowCastingMode.Off;
                    rogueMr.receiveShadows = false;
                    rogueMr.lightProbeUsage = LightProbeUsage.Off;
                    rogueMr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                    rig.RogueOrbRenderer = rogueMr;
                }
            }

            // 4. Subtle atmospheric lunar haze behind the crescent (rq = base, before circle occluder so no harsh bite)
            if (haloShader != null)
            {
                float haloLocalScale = VanillaBillboardMoonLocalDiameter * haloScaleMultiplier;
                var haloGo = GameObject.CreatePrimitive(PrimitiveType.Quad);
                haloGo.name = "MoonHalo";
                haloGo.layer = layer;
                haloGo.transform.SetParent(root.transform, false);
                haloGo.transform.localPosition = new Vector3(0f, haloLocalY, 0.22f);
                haloGo.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
                haloGo.transform.localScale = Vector3.one * haloLocalScale;
                var hc = haloGo.GetComponent<Collider>();
                if (hc != null) Object.Destroy(hc);

                var hMat = new Material(haloShader)
                {
                    name = objName + "_HaloMat",
                    mainTexture = GetOrCreateMoonHaloTexture(),
                    color = haloColor,
                    renderQueue = baseRenderQueue,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                if (hMat.HasProperty("_TintColor"))
                    hMat.SetColor("_TintColor", haloColor);
                rig.RuntimeMaterials.Add(hMat);

                var hmr = haloGo.GetComponent<MeshRenderer>();
                if (hmr != null)
                {
                    hmr.sharedMaterial = hMat;
                    hmr.shadowCastingMode = ShadowCastingMode.Off;
                    hmr.receiveShadows = false;
                    hmr.lightProbeUsage = LightProbeUsage.Off;
                    hmr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                    rig.HaloRenderer = hmr;
                }
                rig.HaloTransform = haloGo.transform;
                rig.HaloBaseLocalScale = haloLocalScale;
            }

            return rig;
        }

        private void SpawnSkyMoon(
            string objName,
            float azimuthDegFromNorth,
            float elevationDeg,
            float distanceMeters,
            float angularDiameterDeg,
            Color discColor,
            Color rogueOrbColor,
            Color haloColor)
        {
            var existing = GameObject.Find(objName);
            if (existing != null) Object.Destroy(existing);

            // Celestial unit vector in world space: azimuth 0° = +Z (North), 180° = -Z (South)
            float azRad = azimuthDegFromNorth * Mathf.Deg2Rad;
            float elRad = elevationDeg * Mathf.Deg2Rad;
            float cosEl = Mathf.Cos(elRad);
            Vector3 skyDir = new Vector3(Mathf.Sin(azRad) * cosEl, Mathf.Sin(elRad), Mathf.Cos(azRad) * cosEl).normalized;

            var cam = ExpansionSceneCache.GetFirstPersonCamera() ?? ExpansionSceneCache.GetPlayerCamera();
            Vector3 anchorOrigin = cam != null ? cam.transform.position : new Vector3(35f, 2f, 10f);
            Vector3 worldPos = anchorOrigin + skyDir * distanceMeters;

            // Compute world diameter for the requested angular diameter at distanceMeters
            float worldDiameter = 2f * distanceMeters * Mathf.Tan(angularDiameterDeg * 0.5f * Mathf.Deg2Rad);
            float rigUniformScale = worldDiameter / VanillaBillboardMoonLocalDiameter;

            // Orient cloned vanilla BILBOARD MOON so its canonical Rogue Moon crescent opens RIGHT (~3 o'clock)
            // with the dark ROGUE MOON orb nestled in the left spine (~9 o'clock):
            //   local +Y (mesh front normal) = toCam (-skyDir)
            //   local +Z (thick spine + ROGUE MOON) = screenLeft = Cross(skyDir, Vector3.up).normalized
            //   local +X (12 o'clock) = Cross(toCam, screenLeft) = screenUp
            Vector3 toCam = -skyDir;
            Vector3 screenLeft = Vector3.Cross(skyDir, Vector3.up);
            if (screenLeft.sqrMagnitude < 0.0001f)
                screenLeft = Vector3.left;
            else
                screenLeft.Normalize();
            Quaternion moonRot = Quaternion.LookRotation(screenLeft, toCam);

            var inst = new SkyMoonInstance
            {
                SkyDirection = skyDir,
                Distance = distanceMeters
            };

            var rig = TryInstantiateVanillaRogueMoonRig(
                objName,
                parent: null,
                localOrWorldPos: worldPos,
                localOrWorldRot: moonRot,
                desiredDiameter: worldDiameter,
                layer: SkyMoonLayer,
                discColor: discColor,
                rogueOrbColor: rogueOrbColor,
                haloColor: haloColor,
                baseRenderQueue: 2900,
                circleLocalY: 0.12f,
                rogueOrbLocalY: 0.20f,
                haloLocalY: -0.15f,
                haloScaleMultiplier: 2.15f);

            if (rig != null)
            {
                inst.Rig = rig;
                inst.Root = rig.Root;
                _spawnedWeatherMoons.Add(inst);
                ExpansionCore.DebugInfo(
                    $"[WeatherAndGroundsController] Spawned vanilla Rogue Moon '{objName}' (az={azimuthDegFromNorth:F0}°, el={elevationDeg:F0}°, dist={distanceMeters:F0}m, ang={angularDiameterDeg:F1}°, scale={rigUniformScale:F1}).");
                return;
            }

            // Fallback (only if /TERRAIN/MOONS/day 46 Eclipse/BILBOARD MOON is absent)
            var spriteShader = Shader.Find("Sprites/Default")
                ?? Shader.Find("Unlit/Transparent")
                ?? Shader.Find("Unlit/Color");
            ExpansionCore.Log.Warning($"[WeatherAndGroundsController] Vanilla /TERRAIN/MOONS/day 46 Eclipse/BILBOARD MOON not found; falling back to procedural quad for '{objName}'.");
            var fallbackRoot = new GameObject(objName);
            fallbackRoot.layer = SkyMoonLayer;
            fallbackRoot.transform.position = worldPos;
            fallbackRoot.transform.rotation = Quaternion.LookRotation(skyDir, Vector3.up);

            if (spriteShader != null)
            {
                var discGo = GameObject.CreatePrimitive(PrimitiveType.Quad);
                discGo.name = "MoonDisc";
                discGo.layer = SkyMoonLayer;
                discGo.transform.SetParent(fallbackRoot.transform, false);
                discGo.transform.localPosition = Vector3.zero;
                discGo.transform.localScale = Vector3.one * worldDiameter;
                var dc = discGo.GetComponent<Collider>();
                if (dc != null) Object.Destroy(dc);

                var dMat = new Material(spriteShader)
                {
                    name = objName + "_DiscMat",
                    mainTexture = GetOrCreateMoonDiscTexture(),
                    color = discColor,
                    renderQueue = 2902,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                inst.RuntimeMaterials.Add(dMat);

                var dmr = discGo.GetComponent<MeshRenderer>();
                if (dmr != null)
                {
                    dmr.sharedMaterial = dMat;
                    dmr.shadowCastingMode = ShadowCastingMode.Off;
                    dmr.receiveShadows = false;
                    dmr.lightProbeUsage = LightProbeUsage.Off;
                    dmr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                }
            }

            inst.Root = fallbackRoot;
            _spawnedWeatherMoons.Add(inst);
        }
    }
}
