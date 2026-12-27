using System;
using System.Collections.Generic;
using System.Reflection;
using BluePrinceRooms;
using HarmonyLib;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker.Actions;
using UnityEngine;
using UnityEngine.Rendering;

namespace BluePrinceExpansion.Quests
{
    /// <summary>
    /// Moon Shards & Moon-Silver Dagger Quest Module (Priority 85).
    /// - Tracks Purple (South Moon) & Yellow (North Moon) skies triggered by Mora-Jai 4-corner architecture.
    /// - Hooks the vanilla Observatory telescope (/UI OVERLAY CAM/Star Field), verifying actual live telescope aim
    ///   direction from Telescope Door - Star View (South ~yaw 0° / North ~yaw 180° in runtime P8 L5 skylight alignment),
    ///   renders the active South/North Moon inside the eyepiece sky, animates a falling lunar shard streak,
    ///   and drops clickable physical Moon Shards on the Fountain northern rim (South) / Belvedere Gazebo (North).
    /// - Supports cross-day Moon Shard persistence via the Gift Shop's Moon Pendant.
    /// - Integrates South Moon Shard + North Moon Shard -> Moon-Silver Dagger directly into the base game Workshop table UI.
    /// </summary>
    public sealed partial class MoonDaggerCrafting : IExpansionModule
    {
        public string Name => "Moon-Dagger Crafting";
        public int Priority => 85;

        private const string CarrySouth = "South";
        private const string CarryNorth = "North";

        public static bool SouthMoonActiveToday { get; private set; }
        public static bool NorthMoonActiveToday { get; private set; }
        public static bool HoldingSouthShard { get; private set; }
        public static bool HoldingNorthShard { get; private set; }
        public static bool HasMoonDagger => ExpansionSaveState.Current.MoonDaggerForged;

        private static MoonDaggerCrafting _instance;
        private static bool _saveSystemHookPatched;
        private static int _lastSaveCarryFrame = -1;

        private bool _initialized;
        private bool _overflowItemGrantedToday;
        private bool _southShardDroppedToday;
        private bool _northShardDroppedToday;
        private GameObject _southShardGo;
        private GameObject _northShardGo;
        private Vector3 _southShardBasePos;
        private Vector3 _northShardBasePos;

        // Vanilla Observatory telescope (/UI OVERLAY CAM/Star Field) observation state
        private IntPtr _cachedStarFieldGridPtr;
        private float _starFieldRetryAt;
        private Camera _uiOverlayCam;
        private Transform _starFieldTf;
        private Transform _starFieldBlankTf;
        private GameObject _starFieldMoonRoot;
        private WeatherAndGroundsController.VanillaRogueMoonRig _starFieldMoonRig;
        private MeshRenderer _starFieldMoonDiscMr;
        private MeshRenderer _starFieldMoonHaloMr;
        private Transform _starFieldMoonHaloTf;
        private float _starFieldMoonHaloBaseScale = 11.2f;
        private Collider _starFieldMoonCol;
        private GameObject _starFieldStreakGo;
        private MeshRenderer _starFieldStreakMr;
        private float _starFieldStreakTimer = -1f;
        private bool _starFieldStreakIsSouth;
        private bool _wasStarFieldOpen;
        private float _starFieldMoonGazeStart = -1f;
        private bool _starFieldMoonCurrentlySouth;
        private Transform _cachedObsRoomTf;
        private Transform _cachedObsDoorTf;
        private Transform _cachedObsEyeTf;

        // Cached static Star Field moon materials (created once on Mora-Jai event, never in OnUpdate!)
        private static Material _starFieldMoonDiscMat;
        private static Material _starFieldMoonHaloMat;
        private static Material _starFieldStreakMat;

        private string _pendingMorningNotice = "";
        private bool _morningNoticeShown;
        private bool _morningCarryResolved;
        private float _nextSlowSync;
        private bool _hasMoonPendantCached;

        // Verified Fountain northern stone rim top center in level2 (_Combined Mesh [WATER - cast Recieve]):
        // rim flat coping spans Z[-16.348..-15.958] at Y=-1.1674, centered at X=35.006.
        // Y=-1.09f with +-0.05f bob keeps the shard bottom (localY=+0.014) hovering 4..14 cm cleanly atop the rim.
        private static readonly Vector3 FountainNorthRimPos = new Vector3(35.01f, -1.09f, -16.15f);
        // Local anchor inside /UI OVERLAY CAM/Star Field (BG at Z=21.14, BG Stars at Z=21.07)
        private static readonly Vector3 StarFieldMoonLocalPos = new Vector3(7.4f, 5.8f, 20.5f);

        private const string SouthShardResource = "BluePrinceExpansion.Props.moon_shard_south.obj";
        private const string NorthShardResource = "BluePrinceExpansion.Props.moon_shard_north.obj";
        private const string MoonDaggerResource = "BluePrinceExpansion.Props.moon_silver_dagger.obj";

        private const string SouthShardIcon = "BluePrinceExpansion.InventoryIcons.inv_south_moon_shard.png";
        private const string NorthShardIcon = "BluePrinceExpansion.InventoryIcons.inv_north_moon_shard.png";
        private const string MoonDaggerIcon = "BluePrinceExpansion.InventoryIcons.inv_moon_silver_dagger.png";

        private const string SouthShardInspectArt = "BluePrinceExpansion.InventoryIcons.inv_south_moon_shard_inspect.png";
        private const string NorthShardInspectArt = "BluePrinceExpansion.InventoryIcons.inv_north_moon_shard_inspect.png";
        private const string MoonDaggerInspectArt = "BluePrinceExpansion.InventoryIcons.inv_moon_silver_dagger_inspect.png";

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            if (_initialized) return;
            _initialized = true;
            _instance = this;

            ExpansionRegistry.MoraJaiHouseTriggered += OnMoraJaiHouseTriggered;
            BluePrinceFramework.Persistence.QuickSaveRuntimeGate.BeforeDayCommit += () => _instance?.SyncMoonPendantCarryState();
            PatchMoonDaggerCarryOverHook(harmony);
#if DEBUG
            World.CustomInventoryIconRegistry.RegisterDebugCatalogSync(SyncCustomInventoryIcons);
            RegisterMoonDaggerDebugShowcases();
#endif
            ExpansionCore.DebugInfo("[MoonDaggerCrafting] Initialized.");
        }

        public void OnNewDay(int dayNumber)
        {
            try
            {
                _instance = this;
                DestroyShardObject(ref _southShardGo);
                DestroyShardObject(ref _northShardGo);
                if (_starFieldMoonRig != null)
                {
                    _starFieldMoonRig.DestroyAll();
                    _starFieldMoonRig = null;
                    _starFieldMoonRoot = null;
                }
                else
                {
                    DestroyShardObject(ref _starFieldMoonRoot);
                }
                DestroyShardObject(ref _starFieldStreakGo);
                ResetWorkshopUiState();
                _cachedStarFieldGridPtr = IntPtr.Zero;
                _starFieldRetryAt = 0f;
                _uiOverlayCam = null;
                _starFieldTf = null;
                _starFieldBlankTf = null;
                _starFieldMoonDiscMr = null;
                _starFieldMoonHaloMr = null;
                _starFieldMoonHaloTf = null;
                _starFieldMoonHaloBaseScale = 11.2f;
                _starFieldMoonCol = null;
                _starFieldStreakMr = null;
                _starFieldStreakTimer = -1f;
                _wasStarFieldOpen = false;
                _starFieldMoonGazeStart = -1f;
                _cachedObsRoomTf = null;
                _cachedObsDoorTf = null;
                _cachedObsEyeTf = null;
                World.BelvedereController.SetMoonShardCrystalVisible(false);

                SouthMoonActiveToday = false;
                NorthMoonActiveToday = false;
                _southShardDroppedToday = false;
                _northShardDroppedToday = false;

                HoldingSouthShard = false;
                HoldingNorthShard = false;
                _hasMoonPendantCached = false;
                _overflowItemGrantedToday = false;
                _pendingMorningNotice = "";
                _morningNoticeShown = false;
                _morningCarryResolved = false;

                TryResolveMorningCarriedShard();

                SyncCustomInventoryIcons();
                ExpansionCore.DebugInfo($"[MoonDaggerCrafting] Day {dayNumber} ready. HoldingSouth={HoldingSouthShard}, HoldingNorth={HoldingNorthShard}, Forged={HasMoonDagger}, Stored='{ExpansionSaveState.Current.MoonPendantCarriedShard}'.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[MoonDaggerCrafting] OnNewDay error: {ex}");
            }
        }

        private void TryResolveMorningCarriedShard()
        {
            if (_morningCarryResolved) return;
            if (!ExpansionSaveState.IsSlotLoaded || BluePrinceFramework.Persistence.QuickSaveRuntimeGate.IsQuickLoadActive)
                return;

            _morningCarryResolved = true;
            if (ExpansionSaveState.Current.MoonDaggerForged)
                return;

            string carried = ExpansionSaveState.Current.MoonPendantCarriedShard ?? "";
            if (string.Equals(carried, CarrySouth, StringComparison.OrdinalIgnoreCase))
            {
                HoldingSouthShard = true;
                ExpansionSaveState.Current.MoonPendantCarriedShard = "";
                ExpansionSaveState.Save();
                _pendingMorningNotice = "Your Moon Pendant carried the South Moon Shard safely across midnight.";
                SyncCustomInventoryIcons();
            }
            else if (string.Equals(carried, CarryNorth, StringComparison.OrdinalIgnoreCase))
            {
                HoldingNorthShard = true;
                ExpansionSaveState.Current.MoonPendantCarriedShard = "";
                ExpansionSaveState.Save();
                _pendingMorningNotice = "Your Moon Pendant carried the North Moon Shard safely across midnight.";
                SyncCustomInventoryIcons();
            }
        }

        public void OnUpdate()
        {
            try
            {
                var gm = GridManager.Instance;
                if (gm == null) return;

                if (!_morningCarryResolved && ExpansionSaveState.IsSlotLoaded &&
                    !BluePrinceFramework.Persistence.QuickSaveRuntimeGate.IsQuickLoadActive)
                {
                    TryResolveMorningCarriedShard();
                }

                if (!_morningNoticeShown && !string.IsNullOrEmpty(_pendingMorningNotice) && GameBridge.Count("Steps") > 0)
                {
                    _morningNoticeShown = true;
                }

                // Grant overflow Moon-Silver Dagger carried item if vanilla Moon Pendant already filled both native slots
                if (!_overflowItemGrantedToday && HasMoonDagger &&
                    !BluePrinceFramework.Persistence.QuickSaveRuntimeGate.IsQuickLoadActive &&
                    ExpansionSaveState.Current.MoonDaggerOverflowItemIndex >= 0 &&
                    GameBridge.Count("Steps") > 0)
                {
                    if (TryGrantMoonDaggerOverflowItem())
                        _overflowItemGrantedToday = true;
                }

                // Animate dropped physical shards
                AnimateShard(_southShardGo, _southShardBasePos, 0f, 0.05f);
                AnimateShard(_northShardGo, _northShardBasePos, 1.7f, 0.09f);

                // Monitor vanilla Observatory telescope eyepiece (/UI OVERLAY CAM/Star Field) when a moon is active
                if (SouthMoonActiveToday || NorthMoonActiveToday || _wasStarFieldOpen || _starFieldStreakTimer >= 0f)
                    UpdateObservatoryTelescopeObservation(gm);

                // Native base-game Workshop table UI integration (South Moon Shard + North Moon Shard -> Moon-Silver Dagger)
                UpdateWorkshopTableUi(gm);

                float now = Time.unscaledTime;
                // Periodic Moon Pendant carry-over sync (0.6s)
                if (now >= _nextSlowSync)
                {
                    _nextSlowSync = now + 0.6f;
                    SyncMoonPendantCarryState();
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[MoonDaggerCrafting] OnUpdate error: {ex}");
            }
        }

        private void OnMoraJaiHouseTriggered(MoraJaiColor color)
        {
            try
            {
                if (color == MoraJaiColor.Purple)
                {
                    SouthMoonActiveToday = true;
                    EnsureStarFieldMoonMaterials();
                    ExpansionCore.DebugInfo("[MoonDaggerCrafting] Purple corners triggered — South Moon placed in sky.");
                }
                else if (color == MoraJaiColor.Yellow)
                {
                    NorthMoonActiveToday = true;
                    EnsureStarFieldMoonMaterials();
                    ExpansionCore.DebugInfo("[MoonDaggerCrafting] Yellow corners triggered — North Moon placed in sky.");
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[MoonDaggerCrafting] OnMoraJaiHouseTriggered error: {ex}");
            }
        }

        // --------------------------------------------------------------------
        // Observatory Telescope Observation (/UI OVERLAY CAM/Star Field)
        // --------------------------------------------------------------------
        private void EnsureStarFieldCached(GridManager gm)
        {
            IntPtr ptr = gm != null ? gm.Pointer : IntPtr.Zero;
            if (ptr != _cachedStarFieldGridPtr)
            {
                _cachedStarFieldGridPtr = ptr;
                _uiOverlayCam = null;
                _starFieldTf = null;
                _starFieldBlankTf = null;
                _starFieldRetryAt = 0f;
            }
            if (_starFieldTf != null) return;
            if (Time.unscaledTime < _starFieldRetryAt) return;

            var uiRoot = GameObject.Find("/UI OVERLAY CAM");
            if (uiRoot != null)
            {
                _uiOverlayCam = uiRoot.GetComponent<Camera>();
                _starFieldTf = uiRoot.transform.Find("Star Field");
                if (_starFieldTf != null)
                    _starFieldBlankTf = _starFieldTf.Find("blank screen");
            }
            if (_starFieldTf == null)
                _starFieldRetryAt = Time.unscaledTime + 2.0f;
        }

        /// <summary>
        /// Computes the horizontal world direction the Observatory telescope points toward the sky.
        /// Live-verified in Mount Holly Estate: in the working skylight state (TELESCOPE FSM state P8 L5 2),
        /// L4 Tele Rotation sits at localYaw +90° inside _GAMEPLAY (+180°), so Telescope Door - Star View points:
        ///   yaw 0° = South (-Z), yaw 90° = West (-X), yaw 180° = North (+Z), yaw 270° = East (+X).
        /// Measuring Telescope Door - Star View directly handles any telescope rotation cleanly.
        /// </summary>
        private Vector3 GetObservatoryTelescopeAimHoriz(Transform obsTransform)
        {
            if (obsTransform == null) return Vector3.zero;

            if (_cachedObsRoomTf != obsTransform)
            {
                _cachedObsRoomTf = obsTransform;
                _cachedObsDoorTf = obsTransform.Find("_GAMEPLAY/TELESCOPE/L4 Tele Rotation/Telescope/Telescope Door");
                _cachedObsEyeTf = obsTransform.Find("_GAMEPLAY/TELESCOPE/L4 Tele Rotation/Telescope/Star View");
            }

            if (_cachedObsDoorTf != null && _cachedObsEyeTf != null)
            {
                Vector3 d = _cachedObsDoorTf.position - _cachedObsEyeTf.position;
                d.y = 0f;
                if (d.sqrMagnitude > 0.04f)
                    return d.normalized;
            }

            Vector3 back = -obsTransform.forward;
            back.y = 0f;
            return back.sqrMagnitude > 0.001f ? back.normalized : Vector3.back;
        }

        private void UpdateObservatoryTelescopeObservation(GridManager gm)
        {
            EnsureStarFieldCached(gm);

            bool starFieldOpen = _starFieldTf != null &&
                                 _starFieldTf.gameObject.activeInHierarchy &&
                                 (_starFieldBlankTf == null || !_starFieldBlankTf.gameObject.activeInHierarchy);

            if (!starFieldOpen)
            {
                if (_wasStarFieldOpen)
                {
                    _wasStarFieldOpen = false;
                    _starFieldMoonGazeStart = -1f;
                    HideStarFieldMoonVisuals();
                }
                if (_starFieldStreakTimer >= 0f)
                {
                    _starFieldStreakTimer = -1f;
                    if (_starFieldStreakGo != null && _starFieldStreakGo.activeSelf)
                        _starFieldStreakGo.SetActive(false);
                }
                return;
            }

            Transform obsTransform = gm?.LastRoom != null ? gm.LastRoom.transform : null;
            if (obsTransform == null || !IsPlayerInRoom("Observatory"))
            {
                HideStarFieldMoonVisuals();
                return;
            }

            Vector3 teleAim = GetObservatoryTelescopeAimHoriz(obsTransform);
            bool facingSouth = Vector3.Dot(teleAim, Vector3.back) >= 0.707f;    // -Z (yaw ~90°)
            bool facingNorth = Vector3.Dot(teleAim, Vector3.forward) >= 0.707f; // +Z (yaw ~270°)

            bool showSouth = SouthMoonActiveToday && facingSouth;
            bool showNorth = NorthMoonActiveToday && facingNorth;

            if (!showSouth && !showNorth)
            {
                _wasStarFieldOpen = true;
                _starFieldMoonGazeStart = -1f;
                HideStarFieldMoonVisuals();
                return;
            }

            bool isSouth = showSouth;
            ShowStarFieldMoonVisual(isSouth);

            bool canDropThisMoon = !HasMoonDagger && (isSouth
                ? (!_southShardDroppedToday && !HoldingSouthShard)
                : (!_northShardDroppedToday && !HoldingNorthShard));

            if (!_wasStarFieldOpen)
            {
                _wasStarFieldOpen = true;
                _starFieldMoonGazeStart = canDropThisMoon ? Time.unscaledTime : -1f;
            }
            else if (canDropThisMoon && _starFieldMoonGazeStart < 0f)
            {
                _starFieldMoonGazeStart = Time.unscaledTime;
            }

            // Gentle living lunar glow pulse inside the telescope eyepiece
            if (_starFieldMoonHaloTf != null)
            {
                float pulse = 1.0f + 0.06f * Mathf.Sin(Time.unscaledTime * 2.2f);
                _starFieldMoonHaloTf.localScale = Vector3.one * (_starFieldMoonHaloBaseScale * pulse);
            }

            // Animate falling lunar shard streak if active
            UpdateStarFieldShardStreak();

            if (!canDropThisMoon) return;

            bool clickedMoon = BluePrinceFramework.Interaction.ExpansionInputService.IsUiConfirmDown();
            if (!clickedMoon && Input.GetMouseButtonDown(0) && _uiOverlayCam != null && _starFieldMoonCol != null)
            {
                Ray uiRay = _uiOverlayCam.ScreenPointToRay(Input.mousePosition);
                if (_starFieldMoonCol.Raycast(uiRay, out _, 100f))
                    clickedMoon = true;
            }

            // Trigger immediately on clicking the Moon in the eyepiece, OR automatically after 0.85s of observing it
            if (clickedMoon || (_starFieldMoonGazeStart >= 0f && Time.unscaledTime - _starFieldMoonGazeStart >= 0.85f))
            {
                _starFieldMoonGazeStart = -1f;
                TriggerTelescopeMoonObservation(isSouth, obsTransform, teleAim);
            }
        }

        private void TriggerTelescopeMoonObservation(bool isSouth, Transform obsTransform, Vector3 teleAim)
        {
            if (isSouth)
            {
                SpawnSouthMoonShard();
                _southShardDroppedToday = true;
            }
            else
            {
                SpawnNorthMoonShard();
                _northShardDroppedToday = true;
            }

            World.ExpansionAudioService.PlayOneShot2D("Special Event A", 0.58f, 1.06f, World.MixerBus.Gameplay);
            World.ExpansionAudioService.PlayOneShot2D("Gem Up", 0.42f, 1.12f, World.MixerBus.Gameplay);

            Color flashCol = isSouth
                ? new Color(0.68f, 0.48f, 1.0f, 0.24f)
                : new Color(1.0f, 0.88f, 0.46f, 0.24f);
            NativeBlueprintUi.TriggerScreenFlash(flashCol, 0.55f);

            StartStarFieldShardStreak(isSouth);

            float yaw = obsTransform != null ? Mathf.Repeat(obsTransform.eulerAngles.y, 360f) : -1f;
            ExpansionCore.DebugInfo(
                $"[MoonDaggerCrafting] Observed {(isSouth ? "South" : "North")} Moon through Observatory telescope " +
                $"(aim={DescribeAimVector(teleAim)}, roomYaw={yaw:F0}°) — dropped physical shard.");
        }

        private static void EnsureStarFieldMoonMaterials()
        {
            if (_starFieldMoonHaloMat == null)
            {
                var haloShader = Shader.Find("Legacy Shaders/Particles/Additive")
                    ?? Shader.Find("Mobile/Particles/Additive")
                    ?? Shader.Find("Sprites/Default");
                if (haloShader != null)
                {
                    _starFieldMoonHaloMat = new Material(haloShader)
                    {
                        name = "CotR_StarFieldMoonHaloMat",
                        mainTexture = WeatherAndGroundsController.GetOrCreateMoonHaloTexture(),
                        renderQueue = 3001,
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                }
            }

            if (_starFieldMoonDiscMat == null)
            {
                var discShader = Shader.Find("Sprites/Default")
                    ?? Shader.Find("Unlit/Transparent")
                    ?? Shader.Find("Unlit/Color");
                if (discShader != null)
                {
                    _starFieldMoonDiscMat = new Material(discShader)
                    {
                        name = "CotR_StarFieldMoonDiscMat",
                        mainTexture = WeatherAndGroundsController.GetOrCreateMoonDiscTexture(),
                        renderQueue = 3002,
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                }
            }

            if (_starFieldStreakMat == null)
            {
                var streakShader = Shader.Find("Legacy Shaders/Particles/Additive")
                    ?? Shader.Find("Mobile/Particles/Additive")
                    ?? Shader.Find("Sprites/Default");
                if (streakShader != null)
                {
                    _starFieldStreakMat = new Material(streakShader)
                    {
                        name = "CotR_StarFieldShardStreakMat",
                        mainTexture = WeatherAndGroundsController.GetOrCreateMoonHaloTexture(),
                        renderQueue = 3005,
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                }
            }
        }

        private static void GetStarFieldMoonPalette(bool isSouth, out Color discCol, out Color orbCol, out Color haloCol)
        {
            if (isSouth)
            {
                discCol = WeatherAndGroundsController.SouthRogueMoonDiscColor;
                orbCol = WeatherAndGroundsController.SouthRogueMoonOrbColor;
                var h = WeatherAndGroundsController.SouthRogueMoonHaloColor;
                haloCol = new Color(h.r, h.g, h.b, 0.36f);
            }
            else
            {
                discCol = WeatherAndGroundsController.NorthRogueMoonDiscColor;
                orbCol = WeatherAndGroundsController.NorthRogueMoonOrbColor;
                var h = WeatherAndGroundsController.NorthRogueMoonHaloColor;
                haloCol = new Color(h.r, h.g, h.b, 0.38f);
            }
        }

        private void ShowStarFieldMoonVisual(bool isSouth)
        {
            if (_starFieldTf == null) return;

            GetStarFieldMoonPalette(isSouth, out Color discCol, out Color orbCol, out Color haloCol);

            if (_starFieldMoonRoot == null)
            {
                // Reuse the exact same vanilla Rogue Moon rig (/TERRAIN/MOONS/day 46 Eclipse/BILBOARD MOON)
                // used by WeatherAndGroundsController for the estate sky so Observatory observation preserves
                // canonical Rogue Moon iconography (crescent opening right + dark orb in left spine).
                // In /UI OVERLAY CAM/Star Field local space: camera looks +Z, screen up = +Y, screen left = -X.
                // Quaternion.LookRotation(Vector3.left, Vector3.back) maps:
                //   local +Y (mesh front) -> -Z (toward UI OVERLAY CAM)
                //   local +Z (crescent left spine + ROGUE MOON) -> -X (screen left, ~9 o'clock)
                //   local +X (12 o'clock) -> +Y (screen up), so crescent opens cleanly right (~3 o'clock).
                // Render queues 3001..3004 run AFTER Star Field BG (2000) and BG Stars (3000) so the
                // BluePrince/OccluderShader crescent bite leaves stars & halo intact while cutting the disc,
                // and strictly BEFORE StarFieldShardStreak (3005).
                var rig = WeatherAndGroundsController.TryInstantiateVanillaRogueMoonRig(
                    "CotR_StarFieldMoon",
                    parent: _starFieldTf,
                    localOrWorldPos: StarFieldMoonLocalPos,
                    localOrWorldRot: Quaternion.LookRotation(Vector3.left, Vector3.back),
                    desiredDiameter: 4.6f,
                    layer: 0,
                    discColor: discCol,
                    rogueOrbColor: orbCol,
                    haloColor: haloCol,
                    baseRenderQueue: 3001,
                    circleLocalY: 0.03f,
                    rogueOrbLocalY: 0.06f,
                    haloLocalY: -0.06f,
                    haloScaleMultiplier: 2.25f);

                if (rig != null && rig.Root != null)
                {
                    _starFieldMoonRig = rig;
                    _starFieldMoonRoot = rig.Root;
                    _starFieldMoonDiscMr = rig.DiscRenderer;
                    _starFieldMoonHaloMr = rig.HaloRenderer;
                    _starFieldMoonHaloTf = rig.HaloTransform;
                    _starFieldMoonHaloBaseScale = rig.HaloBaseLocalScale > 0f
                        ? rig.HaloBaseLocalScale
                        : WeatherAndGroundsController.VanillaBillboardMoonLocalDiameter * 2.25f;

                    // Clickable trigger sphere in local rig units so /UI OVERLAY CAM raycast detects eyepiece clicks
                    var sphereCol = rig.Root.AddComponent<SphereCollider>();
                    sphereCol.center = Vector3.zero;
                    sphereCol.radius = WeatherAndGroundsController.VanillaBillboardMoonLocalDiameter * 0.55f;
                    sphereCol.isTrigger = true;
                    _starFieldMoonCol = sphereCol;

                    _starFieldMoonCurrentlySouth = isSouth;
                    ExpansionCore.DebugInfo($"[MoonDaggerCrafting] Spawned vanilla Rogue Moon rig inside Observatory Star Field ({(isSouth ? "South" : "North")}).");
                }
                else
                {
                    ExpansionCore.Log.Warning("[MoonDaggerCrafting] Vanilla BILBOARD MOON rig unavailable; falling back to Star Field quad.");
                    _starFieldMoonRoot = new GameObject("CotR_StarFieldMoon");
                    _starFieldMoonRoot.layer = 0;
                    _starFieldMoonRoot.transform.SetParent(_starFieldTf, false);
                    _starFieldMoonRoot.transform.localPosition = StarFieldMoonLocalPos;
                    _starFieldMoonRoot.transform.localRotation = Quaternion.identity;
                    _starFieldMoonHaloBaseScale = 11.2f;

                    // Soft additive halo
                    if (_starFieldMoonHaloMat != null)
                    {
                        var haloGo = GameObject.CreatePrimitive(PrimitiveType.Quad);
                        haloGo.name = "MoonHalo";
                        haloGo.layer = 0;
                        haloGo.transform.SetParent(_starFieldMoonRoot.transform, false);
                        haloGo.transform.localPosition = new Vector3(0f, 0f, 0.08f);
                        haloGo.transform.localScale = Vector3.one * _starFieldMoonHaloBaseScale;
                        var hc = haloGo.GetComponent<Collider>();
                        if (hc != null) UnityEngine.Object.Destroy(hc);

                        var hmr = haloGo.GetComponent<MeshRenderer>();
                        if (hmr != null)
                        {
                            hmr.sharedMaterial = _starFieldMoonHaloMat;
                            hmr.shadowCastingMode = ShadowCastingMode.Off;
                            hmr.receiveShadows = false;
                            hmr.lightProbeUsage = LightProbeUsage.Off;
                            hmr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                            _starFieldMoonHaloMr = hmr;
                        }
                        _starFieldMoonHaloTf = haloGo.transform;
                    }

                    // Fallback lunar disc (clickable via /UI OVERLAY CAM raycast)
                    if (_starFieldMoonDiscMat != null)
                    {
                        var discGo = GameObject.CreatePrimitive(PrimitiveType.Quad);
                        discGo.name = "MoonDisc";
                        discGo.layer = 0;
                        discGo.transform.SetParent(_starFieldMoonRoot.transform, false);
                        discGo.transform.localPosition = Vector3.zero;
                        discGo.transform.localScale = Vector3.one * 4.4f;
                        _starFieldMoonCol = discGo.GetComponent<Collider>();

                        var dmr = discGo.GetComponent<MeshRenderer>();
                        if (dmr != null)
                        {
                            dmr.sharedMaterial = _starFieldMoonDiscMat;
                            dmr.shadowCastingMode = ShadowCastingMode.Off;
                            dmr.receiveShadows = false;
                            dmr.lightProbeUsage = LightProbeUsage.Off;
                            dmr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                            _starFieldMoonDiscMr = dmr;
                        }
                    }

                    _starFieldMoonCurrentlySouth = !isSouth; // force tint application below
                }
            }

            if (!_starFieldMoonRoot.activeSelf)
                _starFieldMoonRoot.SetActive(true);

            if (_starFieldMoonCurrentlySouth != isSouth)
            {
                _starFieldMoonCurrentlySouth = isSouth;
                if (_starFieldMoonRig != null)
                {
                    _starFieldMoonRig.ApplyColors(discCol, orbCol, haloCol);
                }
                else
                {
                    if (_starFieldMoonDiscMr != null && _starFieldMoonDiscMr.sharedMaterial != null)
                        _starFieldMoonDiscMr.sharedMaterial.color = discCol;
                    if (_starFieldMoonHaloMr != null && _starFieldMoonHaloMr.sharedMaterial != null)
                    {
                        _starFieldMoonHaloMr.sharedMaterial.color = haloCol;
                        if (_starFieldMoonHaloMr.sharedMaterial.HasProperty("_TintColor"))
                            _starFieldMoonHaloMr.sharedMaterial.SetColor("_TintColor", haloCol);
                    }
                }
            }
        }

        private void HideStarFieldMoonVisuals()
        {
            if (_starFieldMoonRoot != null && _starFieldMoonRoot.activeSelf)
                _starFieldMoonRoot.SetActive(false);
        }

        private void StartStarFieldShardStreak(bool isSouth)
        {
            if (_starFieldTf == null || _starFieldStreakMat == null) return;

            if (_starFieldStreakGo == null)
            {
                _starFieldStreakGo = GameObject.CreatePrimitive(PrimitiveType.Quad);
                _starFieldStreakGo.name = "CotR_StarFieldShardStreak";
                _starFieldStreakGo.layer = 0;
                _starFieldStreakGo.transform.SetParent(_starFieldTf, false);
                var sc = _starFieldStreakGo.GetComponent<Collider>();
                if (sc != null) UnityEngine.Object.Destroy(sc);

                _starFieldStreakMr = _starFieldStreakGo.GetComponent<MeshRenderer>();
                if (_starFieldStreakMr != null)
                {
                    _starFieldStreakMr.sharedMaterial = _starFieldStreakMat;
                    _starFieldStreakMr.shadowCastingMode = ShadowCastingMode.Off;
                    _starFieldStreakMr.receiveShadows = false;
                    _starFieldStreakMr.lightProbeUsage = LightProbeUsage.Off;
                    _starFieldStreakMr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                }
            }

            _starFieldStreakIsSouth = isSouth;
            _starFieldStreakTimer = 0f;
            _starFieldStreakGo.SetActive(true);
            UpdateStarFieldShardStreak();
        }

        private void UpdateStarFieldShardStreak()
        {
            if (_starFieldStreakTimer < 0f || _starFieldStreakGo == null) return;

            const float duration = 1.15f;
            _starFieldStreakTimer += Time.unscaledDeltaTime;
            float u = Mathf.Clamp01(_starFieldStreakTimer / duration);
            if (u >= 1f)
            {
                _starFieldStreakTimer = -1f;
                _starFieldStreakGo.SetActive(false);
                return;
            }

            // Graceful falling lunar fragment arc detaching from the moon downward across the eyepiece sky
            float ease = u * u * (3f - 2f * u);
            Vector3 start = StarFieldMoonLocalPos + new Vector3(-0.35f, -0.45f, -0.15f);
            Vector3 end = new Vector3(3.2f, -11.5f, StarFieldMoonLocalPos.z - 0.15f);
            Vector3 pos = Vector3.Lerp(start, end, ease);
            pos.x += Mathf.Sin(u * Mathf.PI) * -0.95f;
            _starFieldStreakGo.transform.localPosition = pos;
            _starFieldStreakGo.transform.localRotation = Quaternion.Euler(0f, 0f, -18f);

            float fade = Mathf.Sin(u * Mathf.PI);
            float streakLen = 1.8f + 4.4f * fade;
            float streakWidth = 0.45f + 0.55f * fade;
            _starFieldStreakGo.transform.localScale = new Vector3(streakWidth, streakLen, 1f);

            if (_starFieldStreakMr != null && _starFieldStreakMr.sharedMaterial != null)
            {
                Color c = _starFieldStreakIsSouth
                    ? new Color(0.86f, 0.68f, 1.0f, 0.95f * fade)
                    : new Color(1.0f, 0.94f, 0.62f, 0.95f * fade);
                _starFieldStreakMr.sharedMaterial.color = c;
                if (_starFieldStreakMr.sharedMaterial.HasProperty("_TintColor"))
                    _starFieldStreakMr.sharedMaterial.SetColor("_TintColor", c);
            }
        }

        private void SpawnSouthMoonShard()
        {
            DestroyShardObject(ref _southShardGo);

            // Place atop the Fountain's northern stone rim (verified level2 coping top Y=-1.1674, Z=-16.153, X=35.006).
            Vector3 dropPos = FountainNorthRimPos;

            _southShardBasePos = dropPos;
            _southShardGo = CreateShardVisual("CotR_SouthMoonShard", SouthShardResource, dropPos,
                new Color(0.72f, 0.52f, 1.0f, 1f), isSouth: true);

            ExpansionCore.DebugInfo($"[MoonDaggerCrafting] Spawned sculpted South Moon Shard on Fountain northern rim at {dropPos}.");
        }

        private void SpawnNorthMoonShard()
        {
            DestroyShardObject(ref _northShardGo);

            // Place squarely inside the Belvedere Moon-Dial Gazebo's brass armillary cradle!
            Vector3 dropPos = World.BelvedereController.MoonShardCradleWorldPos;
            _northShardBasePos = dropPos;

            // Hide legacy flat unlit gazebo stub and spawn our sculpted UV-mapped hero North Moon Shard!
            World.BelvedereController.SetMoonShardCrystalVisible(false);
            _northShardGo = CreateShardVisual("CotR_NorthMoonShard", NorthShardResource, dropPos,
                new Color(1.0f, 0.88f, 0.52f, 1f), isSouth: false);

            ExpansionCore.DebugInfo($"[MoonDaggerCrafting] Spawned sculpted North Moon Shard inside Gazebo Lunar Cradle at {dropPos}.");
        }

        private GameObject CreateShardVisual(string name, string objResource, Vector3 worldPos, Color glowColor, bool isSouth)
        {
            var master = World.TravelMementoDisplay.FindNativeMaterial(null, "Bequest__MasterMaterial");
            var outline = World.TravelMementoDisplay.FindNativeMaterial(null, "Outline");

            var go = World.TravelMementoDisplay.SpawnSculptedProp(
                name,
                objResource,
                null,
                worldPos,
                Quaternion.identity,
                master,
                outline,
                outlineThickness: 0.0014f,
                colliderSize: Vector3.zero,
                colliderCenter: Vector3.zero);
            if (go == null) return null;

            // Layer 10 (vanilla interactable layer) so hovering/clicking the shard takes precedence over Wishing Well Trigger behind it.
            go.layer = 10;

            var sphere = go.AddComponent<SphereCollider>();
            sphere.center = new Vector3(0f, 0.20f, 0f);
            sphere.radius = isSouth ? 0.42f : 0.70f;
            sphere.isTrigger = true;

            BluePrinceFramework.Interaction.WorldInteractionService.Instance.Register(
                new BluePrinceFramework.Interaction.DelegateWorldInteractable(
                    sphere,
                    maxDistance: 4.8f,
                    onClick: () => PickupShard(isSouth),
                    canInteract: () => (isSouth ? _southShardGo : _northShardGo) != null,
                    allowKeyE: true,
                    priority: 8,
                    occlusionTolerance: 0.14f,
                    ignoreEnclosingSolid: true,
                    ignoreOccluder: isSouth ? IsFountainRimOccluder : (Func<Collider, bool>)null));

            var lightGo = new GameObject(name + "_Light");
            lightGo.transform.SetParent(go.transform, false);
            lightGo.transform.localPosition = new Vector3(0f, 0.20f, 0f);
            var pt = lightGo.AddComponent<Light>();
            pt.type = LightType.Point;
            pt.color = glowColor;
            pt.range = 5.0f;
            pt.intensity = 1.45f;
            pt.shadows = LightShadows.None;

            return go;
        }

        private static bool IsFountainRimOccluder(Collider occluder)
        {
            if (occluder == null) return false;
            string n = occluder.gameObject.name;
            return !string.IsNullOrEmpty(n) && n.IndexOf("Fountain", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void AnimateShard(GameObject shardGo, Vector3 basePos, float phase, float bobAmp)
        {
            if (shardGo == null) return;
            float t = Time.unscaledTime;
            shardGo.transform.position = basePos + new Vector3(0f, Mathf.Sin(t * 2.1f + phase) * bobAmp, 0f);
            shardGo.transform.Rotate(0f, 36f * Time.deltaTime, 0f, Space.World);
        }

        private void PickupShard(bool isSouth)
        {
            if (isSouth)
            {
                if (_southShardGo == null) return;
                DestroyShardObject(ref _southShardGo);
            }
            else
            {
                if (_northShardGo == null) return;
                DestroyShardObject(ref _northShardGo);
            }

            World.ExpansionAudioService.PlayOneShot2D("Gem Up", 0.68f, 1.0f, World.MixerBus.Gameplay);
            World.ExpansionAudioService.PlayOneShot2D("Special Event A", 0.62f, 1.04f, World.MixerBus.Gameplay);
            if (isSouth)
            {
                bool firstTime = !ExpansionSaveState.Current.SouthMoonShardClaimed;
                HoldingSouthShard = true;
                ExpansionSaveState.Current.SouthMoonShardClaimed = true;
                ExpansionSaveState.Save();
                SyncMoonPendantCarryState();
                SyncCustomInventoryIcons();
                ShowSouthShardShowcase(isFirstDiscovery: firstTime);
                ExpansionCore.DebugInfo("[MoonDaggerCrafting] Player picked up South Moon Shard.");
            }
            else
            {
                bool firstTime = !ExpansionSaveState.Current.NorthMoonShardClaimed;
                World.BelvedereController.SetMoonShardCrystalVisible(false);
                HoldingNorthShard = true;
                ExpansionSaveState.Current.NorthMoonShardClaimed = true;
                ExpansionSaveState.Save();
                SyncMoonPendantCarryState();
                SyncCustomInventoryIcons();
                ShowNorthShardShowcase(isFirstDiscovery: firstTime);
                ExpansionCore.DebugInfo("[MoonDaggerCrafting] Player picked up North Moon Shard.");
            }
        }

        // --------------------------------------------------------------------
        // Moon Pendant Cross-Day Carry-Over
        // --------------------------------------------------------------------
        private void SyncMoonPendantCarryState()
        {
            if (HasMoonDagger) return;

            _hasMoonPendantCached = HasPickedUpItem("Moon Pendant");
            string currentStored = ExpansionSaveState.Current.MoonPendantCarriedShard ?? "";

            string desired = "";
            if (_hasMoonPendantCached)
            {
                if (HoldingSouthShard && !HoldingNorthShard) desired = CarrySouth;
                else if (HoldingNorthShard && !HoldingSouthShard) desired = CarryNorth;
                else if (HoldingSouthShard && HoldingNorthShard) desired = CarrySouth;
            }

            if (!string.Equals(currentStored, desired, StringComparison.Ordinal))
            {
                ExpansionSaveState.Current.MoonPendantCarriedShard = desired;
                ExpansionSaveState.Save();
                if (!string.IsNullOrEmpty(desired))
                    ExpansionCore.DebugInfo($"[MoonDaggerCrafting] Moon Pendant locked '{desired}' Moon Shard for cross-day carry-over.");
            }
        }

        // --------------------------------------------------------------------
        // Workshop Crafting
        // --------------------------------------------------------------------
        private void ForgeMoonSilverDagger()
        {
            if (HasMoonDagger || !HoldingSouthShard || !HoldingNorthShard) return;

            HoldingSouthShard = false;
            HoldingNorthShard = false;
            ExpansionSaveState.Current.MoonPendantCarriedShard = "";
            ExpansionSaveState.Current.MoonDaggerForged = true;
            ExpansionSaveState.Save();
            SyncCustomInventoryIcons();

            // Audio parity with base-game Workshop crafting: the native Workshop Wrench FSM
            // already plays 1 random 7.08s crafting montage clip during its Click fade-out,
            // and vanilla "You assembled ..." showcases play no additional audio.
            NativeBlueprintUi.TriggerScreenFlash(new Color(0.65f, 0.85f, 1f, 0.45f), 0.7f);
            ShowMoonDaggerShowcase(isFirstDiscovery: true);
            ExpansionCore.DebugInfo("[MoonDaggerCrafting] Forged Moon-Silver Dagger at Workshop!");
        }

        private static bool ShowSouthShardShowcase(bool isFirstDiscovery, bool previewHold = false) =>
            World.NativeItemFoundShowcase.ShowEmbeddedProp(
                SouthShardResource,
                "A LUNAR FRAGMENT",
                "<size=122%>S</size>OUTH <size=122%>M</size>OON <size=122%>S</size>HARD",
                "Broken from the pale violet sky.",
                pitchDeg: -10f,
                isFirstDiscovery: isFirstDiscovery,
                previewHold: previewHold);

        private static bool ShowNorthShardShowcase(bool isFirstDiscovery, bool previewHold = false) =>
            World.NativeItemFoundShowcase.ShowEmbeddedProp(
                NorthShardResource,
                "A LUNAR FRAGMENT",
                "<size=122%>N</size>ORTH <size=122%>M</size>OON <size=122%>S</size>HARD",
                "Broken from the stormy northern skies.",
                pitchDeg: -10f,
                isFirstDiscovery: isFirstDiscovery,
                previewHold: previewHold);

        private static bool ShowMoonDaggerShowcase(bool isFirstDiscovery, bool previewHold = false) =>
            World.NativeItemFoundShowcase.ShowEmbeddedProp(
                MoonDaggerResource,
                "YOU ASSEMBLED",
                "<size=122%>M</size>OON-<size=122%>S</size>ILVER <size=122%>D</size>AGGER",
                "Tempered from lunar fragments.",
                pitchDeg: -12f,
                isFirstDiscovery: isFirstDiscovery,
                previewHold: previewHold,
                playAudio: false);

#if DEBUG
        private static void RegisterMoonDaggerDebugShowcases()
        {
            DebugTools.DebugInspectorRegistry.Register(
                DebugTools.DebugInspectCategory.Showcases,
                DebugTools.DebugViewerKind.ItemShowcase,
                "[Showcase] South Moon Shard",
                () => ShowSouthShardShowcase(isFirstDiscovery: true, previewHold: true),
                dedupeKey: "Showcase::SouthMoonShard",
                order: 320,
                sourceFile: "MoonDaggerCrafting.cs",
                sourceMethod: "ShowSouthShardShowcase");
            DebugTools.DebugInspectorRegistry.Register(
                DebugTools.DebugInspectCategory.Showcases,
                DebugTools.DebugViewerKind.ItemShowcase,
                "[Showcase] North Moon Shard",
                () => ShowNorthShardShowcase(isFirstDiscovery: true, previewHold: true),
                dedupeKey: "Showcase::NorthMoonShard",
                order: 321,
                sourceFile: "MoonDaggerCrafting.cs",
                sourceMethod: "ShowNorthShardShowcase");
            DebugTools.DebugInspectorRegistry.Register(
                DebugTools.DebugInspectCategory.Showcases,
                DebugTools.DebugViewerKind.ItemShowcase,
                "[Showcase] Moon-Silver Dagger",
                () => ShowMoonDaggerShowcase(isFirstDiscovery: true, previewHold: true),
                dedupeKey: "Showcase::MoonSilverDagger",
                order: 322,
                sourceFile: "MoonDaggerCrafting.cs",
                sourceMethod: "ShowMoonDaggerShowcase");
        }

        /// <summary>Debug inspector: makes sure the lunar items exist in the custom inventory registry (ownership unchanged).</summary>
        public static void DebugEnsureInventoryRegistered() => SyncCustomInventoryIcons();
#endif

        private static void SyncCustomInventoryIcons()
        {
            World.CustomInventoryIconRegistry.SetItemOwned(
                "SouthMoonShard",
                HoldingSouthShard && !HasMoonDagger,
                "Moon Shard",
                "",
                "A fragment of moonlight broken from the southern sky.",
                SouthShardIcon,
                new Color(0.76f, 0.56f, 0.96f, 1f),
                "",
                inspectArtResourceName: SouthShardInspectArt);

            World.CustomInventoryIconRegistry.SetItemOwned(
                "NorthMoonShard",
                HoldingNorthShard && !HasMoonDagger,
                "Moon Shard",
                "",
                "A fragment of moonlight drawn to the Belvedere.",
                NorthShardIcon,
                new Color(0.95f, 0.84f, 0.48f, 1f),
                "",
                inspectArtResourceName: NorthShardInspectArt);

            World.CustomInventoryIconRegistry.SetItemOwned(
                "MoonSilverDagger",
                HasMoonDagger,
                "Moon-Silver Dagger",
                "An otherworldly",
                "If you call it a day while carrying the Moon-Silver Dagger, tomorrow you will start with it and another random item from your inventory.",
                MoonDaggerIcon,
                new Color(0.76f, 0.86f, 0.98f, 1f),
                "",
                inspectArtResourceName: MoonDaggerInspectArt);
        }

        // --------------------------------------------------------------------
        // Moon-Silver Dagger Overnight Carry-Over (Keeps Itself + 1 Random Item)
        // Hooks `/DAY/SAVE SYSTEM` right after `Moon Pendant Save` / `Moon Pendant Save 2`
        // (entering `Rarity Shifts` / `Rarity Shifts 2` before ES3 save).
        // Writes into vanilla `MoonPendantIndexNumber` / `MoonPendantIndexNumber2` when free
        // so `DAY` State 52 (`Moon Pendant Item Removal`) restores the item with 100% vanilla
        // fidelity (PreSpawn removal, Blueprint icon, special item FSMs), and falls back to
        // `MoonDaggerOverflowItemIndex` if a vanilla Moon Pendant already claimed both slots.
        // --------------------------------------------------------------------
        private static void PatchMoonDaggerCarryOverHook(HarmonyLib.Harmony harmony)
        {
            if (_saveSystemHookPatched || harmony == null) return;
            try
            {
                var target = typeof(ArrayListClear).GetMethod("OnEnter", BindingFlags.Public | BindingFlags.Instance);
                var prefix = typeof(MoonDaggerCrafting).GetMethod(
                    nameof(SaveSystem_ArrayListClear_OnEnter_Prefix), BindingFlags.NonPublic | BindingFlags.Static);
                if (target != null && prefix != null)
                {
                    harmony.Patch(target, prefix: new HarmonyMethod(prefix));
                    _saveSystemHookPatched = true;
                    ExpansionCore.DebugInfo("[MoonDaggerCrafting] Patched SAVE SYSTEM ArrayListClear hook for Moon-Silver Dagger overnight carry-over.");
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[MoonDaggerCrafting] Failed patching Moon-Silver Dagger carry-over hook: {ex}");
            }
        }

        private static void SaveSystem_ArrayListClear_OnEnter_Prefix(ArrayListClear __instance)
        {
            try
            {
                if (!HasMoonDagger || __instance == null) return;
                if (Time.frameCount == _lastSaveCarryFrame) return;

                var owner = __instance.Owner;
                if (owner == null || !string.Equals(owner.name, "SAVE SYSTEM", StringComparison.Ordinal))
                    return;

                var state = __instance.State;
                if (state == null) return;
                string stateName = state.Name;
                if (!string.Equals(stateName, "Rarity Shifts", StringComparison.Ordinal) &&
                    !string.Equals(stateName, "Rarity Shifts 2", StringComparison.Ordinal))
                    return;

                string refName = __instance.reference != null ? __instance.reference.Value : null;
                if (!string.Equals(refName, "HashKeys", StringComparison.Ordinal))
                    return;

                _lastSaveCarryFrame = Time.frameCount;
                PreserveRandomItemForMoonSilverDagger();
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[MoonDaggerCrafting] Moon-Silver Dagger carry-over hook error: {ex.Message}");
            }
        }

        internal static int PreserveRandomItemForMoonSilverDagger()
        {
            var pickedUpProxy = BluePrinceFramework.Scene.GameSceneCache.GetInventoryPickedUpProxy();
            var pickedUpList = pickedUpProxy != null ? pickedUpProxy.arrayList : null;
            if (pickedUpList == null || pickedUpList.Count == 0)
            {
                if (ExpansionSaveState.Current.MoonDaggerOverflowItemIndex != -1)
                {
                    ExpansionSaveState.Current.MoonDaggerOverflowItemIndex = -1;
                    ExpansionSaveState.Save();
                }
                return -1;
            }

            var invGameObjects = GetInventoryGameObjectsArrayList();
            if (invGameObjects == null || invGameObjects.Count == 0)
                return -1;

            var gpm = BluePrinceFramework.Scene.GameSceneCache.GetPersistentFsm();
            var mp1Var = gpm?.FsmVariables?.FindFsmInt("MoonPendantIndexNumber");
            var mp2Var = gpm?.FsmVariables?.FindFsmInt("MoonPendantIndexNumber2");
            int mp1 = mp1Var != null ? mp1Var.Value : 100;
            int mp2 = mp2Var != null ? mp2Var.Value : 100;

            var candidates = new List<int>(pickedUpList.Count);
            var seen = new HashSet<int>();
            for (int i = 0; i < pickedUpList.Count; i++)
            {
                var entry = pickedUpList[i];
                if (entry == null) continue;
                int idx = FindIndexInArrayList(invGameObjects, entry);
                if (idx < 0 || idx >= 100) continue;
                if (idx == mp1 || idx == mp2) continue;
                if (seen.Add(idx))
                    candidates.Add(idx);
            }

            if (candidates.Count == 0)
            {
                if (ExpansionSaveState.Current.MoonDaggerOverflowItemIndex != -1)
                {
                    ExpansionSaveState.Current.MoonDaggerOverflowItemIndex = -1;
                    ExpansionSaveState.Save();
                }
                ExpansionCore.DebugInfo("[MoonDaggerCrafting] Moon-Silver Dagger carry-over: no extra eligible inventory items to preserve.");
                return -1;
            }

            int chosenIdx = candidates[UnityEngine.Random.Range(0, candidates.Count)];
            string chosenName = DescribeArrayListObject(invGameObjects[chosenIdx]);

            if (mp1Var != null && mp1 == 100)
            {
                mp1Var.Value = chosenIdx;
                ExpansionSaveState.Current.MoonDaggerOverflowItemIndex = -1;
                ExpansionSaveState.Save();
                ExpansionCore.DebugInfo($"[MoonDaggerCrafting] Moon-Silver Dagger preserved '{chosenName}' (index {chosenIdx}) via native MoonPendantIndexNumber.");
            }
            else if (mp2Var != null && mp2 == 100)
            {
                mp2Var.Value = chosenIdx;
                ExpansionSaveState.Current.MoonDaggerOverflowItemIndex = -1;
                ExpansionSaveState.Save();
                ExpansionCore.DebugInfo($"[MoonDaggerCrafting] Moon-Silver Dagger preserved '{chosenName}' (index {chosenIdx}) via native MoonPendantIndexNumber2.");
            }
            else
            {
                ExpansionSaveState.Current.MoonDaggerOverflowItemIndex = chosenIdx;
                ExpansionSaveState.Save();
                ExpansionCore.DebugInfo($"[MoonDaggerCrafting] Moon-Silver Dagger preserved overflow item '{chosenName}' (index {chosenIdx}) alongside vanilla Moon Pendant.");
            }
            return chosenIdx;
        }

        internal static void CaptureQuickSave(QuickSave.MoonDaggerQuickSaveData dst)
        {
            if (dst == null || _instance == null) return;
            dst.SouthMoonActiveToday = SouthMoonActiveToday;
            dst.NorthMoonActiveToday = NorthMoonActiveToday;
            dst.HoldingSouthShard = HoldingSouthShard;
            dst.HoldingNorthShard = HoldingNorthShard;
            dst.SouthShardDroppedToday = _instance._southShardDroppedToday;
            dst.NorthShardDroppedToday = _instance._northShardDroppedToday;
            dst.OverflowItemGrantedToday = _instance._overflowItemGrantedToday;
        }

        internal static void RestoreQuickSave(QuickSave.MoonDaggerQuickSaveData src)
        {
            if (src == null || _instance == null) return;
            DestroyShardObject(ref _instance._southShardGo);
            DestroyShardObject(ref _instance._northShardGo);

            SouthMoonActiveToday = src.SouthMoonActiveToday;
            NorthMoonActiveToday = src.NorthMoonActiveToday;
            HoldingSouthShard = src.HoldingSouthShard;
            HoldingNorthShard = src.HoldingNorthShard;
            _instance._southShardDroppedToday = src.SouthShardDroppedToday;
            _instance._northShardDroppedToday = src.NorthShardDroppedToday;
            _instance._overflowItemGrantedToday = src.OverflowItemGrantedToday;
            _instance._morningCarryResolved = true;

            if (_instance._southShardDroppedToday && !HoldingSouthShard && !HasMoonDagger)
                _instance.SpawnSouthMoonShard();
            if (_instance._northShardDroppedToday && !HoldingNorthShard && !HasMoonDagger)
                _instance.SpawnNorthMoonShard();

            SyncCustomInventoryIcons();
        }

        private static bool TryGrantMoonDaggerOverflowItem()
        {
            int idx = ExpansionSaveState.Current.MoonDaggerOverflowItemIndex;
            if (idx < 0) return true;

            var invGameObjects = GetInventoryGameObjectsArrayList();
            if (invGameObjects == null || idx >= invGameObjects.Count) return false;

            var itemGo = invGameObjects[idx]?.TryCast<GameObject>();
            if (itemGo == null) return false;

            // Skip if already granted by another system
            if (BluePrinceFramework.Player.PlayerInventoryService.HasItem(itemGo.name))
            {
                ExpansionSaveState.Current.MoonDaggerOverflowItemIndex = -1;
                ExpansionSaveState.Save();
                return true;
            }

            // Remove from Inventory (PreSpawn) so it does not double-spawn in the manor
            var sys = GameObject.Find("/__SYSTEM");
            var preSpawnTf = sys != null ? sys.transform.Find("Inventory/Inventory (PreSpawn)") : null;
            if (preSpawnTf != null)
            {
                var preProxies = preSpawnTf.GetComponents<PlayMakerArrayListProxy>();
                for (int p = 0; p < preProxies.Length; p++)
                {
                    var al = preProxies[p]?.arrayList;
                    if (al == null) continue;
                    int preIdx = FindIndexInArrayList(al, itemGo);
                    if (preIdx >= 0)
                    {
                        al.RemoveAt(preIdx);
                        break;
                    }
                }
            }

            GameObject iconGo = null;
            var iconMeshes = GetInventoryIconMeshesArrayList();
            if (iconMeshes != null && idx < iconMeshes.Count)
                iconGo = iconMeshes[idx]?.TryCast<GameObject>();

            if (BluePrinceFramework.Player.PlayerInventoryService.GrantVanillaItemPrefabs(itemGo, iconGo))
            {
                ExpansionSaveState.Current.MoonDaggerOverflowItemIndex = -1;
                ExpansionSaveState.Save();
                ExpansionCore.DebugInfo($"[MoonDaggerCrafting] Restored Moon-Silver Dagger overflow item '{itemGo.name}' (index {idx}) on new day.");
                return true;
            }
            return false;
        }

        private static Il2CppSystem.Collections.ArrayList GetInventoryGameObjectsArrayList()
        {
            var uiCam = GameObject.Find("/UI OVERLAY CAM");
            var tf = uiCam != null ? uiCam.transform.Find("MENU/Blue Print /Inventory/InventoryGameobjects") : null;
            if (tf == null) return null;
            var proxies = tf.GetComponents<PlayMakerArrayListProxy>();
            for (int i = 0; i < proxies.Length; i++)
            {
                if (proxies[i]?.arrayList != null && proxies[i].arrayList.Count > 0)
                    return proxies[i].arrayList;
            }
            return proxies.Length > 0 ? proxies[0]?.arrayList : null;
        }

        private static Il2CppSystem.Collections.ArrayList GetInventoryIconMeshesArrayList()
        {
            var uiCam = GameObject.Find("/UI OVERLAY CAM");
            var tf = uiCam != null ? uiCam.transform.Find("MENU/Blue Print /Inventory/InventoryIconMeshes") : null;
            if (tf == null) return null;
            var proxies = tf.GetComponents<PlayMakerArrayListProxy>();
            for (int i = 0; i < proxies.Length; i++)
            {
                if (proxies[i]?.arrayList != null && proxies[i].arrayList.Count > 0)
                    return proxies[i].arrayList;
            }
            return proxies.Length > 0 ? proxies[0]?.arrayList : null;
        }

        private static int FindIndexInArrayList(Il2CppSystem.Collections.ArrayList list, Il2CppSystem.Object target)
        {
            if (list == null || target == null) return -1;
            var targetGo = target.TryCast<GameObject>();
            string targetName = targetGo != null ? targetGo.name : target.ToString();
            for (int i = 0; i < list.Count; i++)
            {
                var cur = list[i];
                if (cur == null) continue;
                if (cur.Pointer == target.Pointer) return i;
                var curGo = cur.TryCast<GameObject>();
                if (targetGo != null && curGo != null && curGo.Pointer == targetGo.Pointer)
                    return i;
                if (!string.IsNullOrEmpty(targetName))
                {
                    string curName = curGo != null ? curGo.name : cur.ToString();
                    if (string.Equals(curName, targetName, StringComparison.OrdinalIgnoreCase))
                        return i;
                }
            }
            return -1;
        }

        private static string DescribeArrayListObject(Il2CppSystem.Object obj)
        {
            if (obj == null) return "<null>";
            var go = obj.TryCast<GameObject>();
            return go != null ? go.name : (obj.ToString() ?? "<obj>");
        }

#if DEBUG
        public static void DebugShowAllLunarItemsInInventoryForQa()
        {
            World.CustomInventoryIconRegistry.SetItemOwned(
                "SouthMoonShard", true, "Moon Shard", "",
                "A fragment of moonlight broken from the southern sky.",
                SouthShardIcon, new Color(0.76f, 0.56f, 0.96f, 1f), "",
                inspectArtResourceName: SouthShardInspectArt);
            World.CustomInventoryIconRegistry.SetItemOwned(
                "NorthMoonShard", true, "Moon Shard", "",
                "A fragment of moonlight drawn to the Belvedere.",
                NorthShardIcon, new Color(0.95f, 0.84f, 0.48f, 1f), "",
                inspectArtResourceName: NorthShardInspectArt);
            World.CustomInventoryIconRegistry.SetItemOwned(
                "MoonSilverDagger", true, "Moon-Silver Dagger", "An otherworldly",
                "If you call it a day while carrying the Moon-Silver Dagger, tomorrow you will start with it and another random item from your inventory.",
                MoonDaggerIcon, new Color(0.76f, 0.86f, 0.98f, 1f), "",
                inspectArtResourceName: MoonDaggerInspectArt);
        }

        public static void DebugPreviewLunarShowcase(string which)
        {
            string res = string.Equals(which, "south", StringComparison.OrdinalIgnoreCase)
                ? SouthShardResource
                : (string.Equals(which, "north", StringComparison.OrdinalIgnoreCase) ? NorthShardResource : MoonDaggerResource);
            string kicker = string.Equals(which, "dagger", StringComparison.OrdinalIgnoreCase) ? "A FORGED RELIC" : "A LUNAR FRAGMENT";
            string title = string.Equals(which, "south", StringComparison.OrdinalIgnoreCase)
                ? "<size=122%>S</size>OUTH <size=122%>M</size>OON <size=122%>S</size>HARD"
                : (string.Equals(which, "north", StringComparison.OrdinalIgnoreCase)
                    ? "<size=122%>N</size>ORTH <size=122%>M</size>OON <size=122%>S</size>HARD"
                    : "<size=122%>M</size>OON-<size=122%>S</size>ILVER <size=122%>D</size>AGGER");
            World.NativeItemFoundShowcase.ShowEmbeddedProp(res, kicker, title, "Previewing upgraded 3D prop model.", pitchDeg: -12f, isFirstDiscovery: true, previewHold: true);
        }
        public static string DebugTriggerSkyMoon(string which)
        {
            bool isSouth = string.Equals(which, "south", StringComparison.OrdinalIgnoreCase)
                || string.Equals(which, "purple", StringComparison.OrdinalIgnoreCase);
            var color = isSouth ? MoraJaiColor.Purple : MoraJaiColor.Yellow;
            ExpansionRegistry.RaiseMoraJaiHouseTriggered(color);
            return $"Triggered {color} ({(isSouth ? "South" : "North")} Moon)";
        }

        public static string DebugSpawnSouthShard()
        {
            var inst = _instance;
            if (inst == null) return "ERR: MoonDaggerCrafting not initialized";
            inst.SpawnSouthMoonShard();
            inst._southShardDroppedToday = true;
            return $"Spawned South Moon Shard at {inst._southShardBasePos:F2}";
        }

        public static string DebugGetMoonDaggerStatus()
        {
            var inst = _instance;
            if (inst == null) return "ERR: MoonDaggerCrafting not initialized";
            var gm = GridManager.Instance;
            Transform roomTf = gm?.LastRoom != null ? gm.LastRoom.transform : null;
            string roomName = ExpansionSceneCache.GetCurrentRoomName() ?? "<none>";
            float yaw = roomTf != null ? Mathf.Repeat(roomTf.eulerAngles.y, 360f) : -1f;
            string aim = (roomTf != null && IsPlayerInRoom("Observatory"))
                ? DescribeAimVector(inst.GetObservatoryTelescopeAimHoriz(roomTf))
                : "n/a";
            bool sfOpen = inst._starFieldTf != null && inst._starFieldTf.gameObject.activeInHierarchy;
            bool sfMoonVis = inst._starFieldMoonRoot != null && inst._starFieldMoonRoot.activeInHierarchy;
            string sPos = inst._southShardGo != null ? inst._southShardGo.transform.position.ToString("F2") : "null";
            string nPos = inst._northShardGo != null ? inst._northShardGo.transform.position.ToString("F2") : "null";
            return $"southActive={SouthMoonActiveToday} northActive={NorthMoonActiveToday} " +
                   $"southDropped={inst._southShardDroppedToday} northDropped={inst._northShardDroppedToday} " +
                   $"holdingS={HoldingSouthShard} holdingN={HoldingNorthShard} forged={HasMoonDagger} " +
                   $"room='{roomName}' yaw={yaw:F0} obsAim={aim} sfOpen={sfOpen} sfMoonVis={sfMoonVis} " +
                   $"southShard={sPos} northShard={nPos}";
        }
#endif

        // --------------------------------------------------------------------
        // IL2CPP-Safe Inventory, Location & UI Helpers
        // --------------------------------------------------------------------
        private static bool HasPickedUpItem(string itemNameNeedle) =>
            BluePrinceFramework.Player.PlayerInventoryService.HasItem(itemNameNeedle);

        private static bool IsPlayerInRoom(string roomNameNeedle)
        {
            string n = ExpansionSceneCache.GetCurrentRoomName();
            if (string.IsNullOrEmpty(n)) return false;
            return n.IndexOf(roomNameNeedle, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void DestroyShardObject(ref GameObject go)
        {
            if (go != null)
            {
                var col = go.GetComponent<Collider>();
                if (col != null)
                    BluePrinceFramework.Interaction.WorldInteractionService.Instance.Unregister(col);
                UnityEngine.Object.Destroy(go);
                go = null;
            }
        }

        private static string DescribeAimVector(Vector3 horizAim)
        {
            if (Vector3.Dot(horizAim, Vector3.forward) >= 0.707f) return "North";
            if (Vector3.Dot(horizAim, Vector3.right) >= 0.707f) return "East";
            if (Vector3.Dot(horizAim, Vector3.back) >= 0.707f) return "South";
            if (Vector3.Dot(horizAim, Vector3.left) >= 0.707f) return "West";
            return $"({horizAim.x:F2},{horizAim.z:F2})";
        }
    }
}
