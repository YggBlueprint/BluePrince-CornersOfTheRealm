using System;
using System.Reflection;
using BluePrinceFramework.Assets;
using BluePrinceFramework.Interaction;
using BluePrinceRooms;
using Il2Cpp;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// Permanent Entrance Hall Reddington Snowglobe fixture (Priority 62).
    /// Unlocked permanently by purchasing the Reddington Snowglobe from Rainy Day Curios (45 Gold).
    ///
    /// Sits cleanly on the Entrance Hall small side table (illuminated by vanilla `C - Small Table Light`).
    /// Clicking opens the native Royal-Scepter-style 8-color weather picker, triggering that color's
    /// full physical weather effects and visuals for the rest of the day without triggering Mora-Jai
    /// Puzzle House non-weather outcomes.
    /// </summary>
    public sealed class ReddingtonSnowglobeController : IExpansionModule
    {
        public string Name => "Reddington Snowglobe";
        public int Priority => 62;

        private const string SnowglobeObjResource = "BluePrinceExpansion.Props.reddington_snowglobe.obj";
        private const string SnowglobeArtResource = "BluePrinceExpansion.Props.reddington_snowglobe_art.png";
        private const string SnowglobeModalKey = "ReddingtonSnowglobe.Picker";
        private const string SnowglobePropName = "CotR_EntranceHall_ReddingtonSnowglobe";

        // Matches build_reddington_snowglobe.py glass UV sphere (center Y=0.1055m, radius=0.0625m in OBJ local space)
        private static readonly Vector3 GlobeLocalCenter = new Vector3(0f, 0.1055f, 0f);
        private const float GlobeLocalRadius = 0.0625f;
        private const float PropUniformScale = 1.18f;

        // Entrance Hall local coordinates of the small round side table beneath `_Lights/C - Small Table Light`
        // (verified live against `ENTRANCE TIP - doc` at local (3.616, 0.945, 1.576) — perched neatly on the
        // back-left rim at Y=0.942m, flush on the tabletop and completely clear of the note).
        private static readonly Vector3 SmallTableSnowglobeLocalPos = new Vector3(3.76f, 0.942f, 1.76f);
        private const string HoverCursorKey = "ReddingtonSnowglobe.Hover";

        private static ReddingtonSnowglobeController _instance;
        private static Texture2D _cachedSnowglobeArt;
        private static Texture2D _cachedGlassRimTex;
        private static Texture2D _cachedSnowflakeTex;
        private static Material _cachedGlassSphereMat;
        private static Material _cachedFlakeMat;

        private GameObject _propGo;
        private Collider _propCollider;
        private Light _innerGlowLight;
        private Transform _glassRimTf;
        private Material _glassRimMat;
        private ParticleSystem _snowFlurryPs;
        private float _swirlBurstRemaining;
        private Camera _cachedMainCam;
        private bool _spawned;
        private bool _preloadQueued;
        private float _nextRetryAt;
        private MoraJaiColor _selectedColorToday = MoraJaiColor.None;

        internal static void CaptureQuickSave(QuickSave.WeatherMoraJaiQuickSaveData dst)
        {
            if (dst == null || _instance == null) return;
            dst.SnowglobeSelectedColor = (int)_instance._selectedColorToday;
        }

        internal static void RestoreQuickSave(QuickSave.WeatherMoraJaiQuickSaveData src)
        {
            if (src == null || _instance == null) return;
            _instance._selectedColorToday = (MoraJaiColor)src.SnowglobeSelectedColor;
            if (!ExpansionSaveState.Current.ReddingtonSnowglobeUnlocked && _instance._propGo != null)
            {
                Object.Destroy(_instance._propGo);
                _instance._propGo = null;
                _instance._propCollider = null;
                _instance._spawned = false;
            }
            _instance._nextRetryAt = 0f;
        }

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
#if DEBUG
            DebugTools.DebugInspectorRegistry.Register(
                DebugTools.DebugInspectCategory.Misc,
                DebugTools.DebugViewerKind.BlueprintModal,
                "[Picker] Reddington Snowglobe (Unlocked)",
                () =>
                {
                    NativeBlueprintUi.CloseActiveModal();
                    NativeBlueprintUi.ShowSnowglobeColorPicker(
                        SnowglobeModalKey,
                        GetSnowglobeArt(),
                        MoraJaiColor.None,
                        lockedToday: false,
                        onSelectColor: _ => { });
                    return NativeBlueprintUi.HasActiveModal;
                },
                dedupeKey: "Misc::SnowglobePickerUnlocked",
                order: 100,
                sourceFile: "ReddingtonSnowglobeController.cs",
                sourceMethod: "ShowSnowglobeColorPicker");

            DebugTools.DebugInspectorRegistry.Register(
                DebugTools.DebugInspectCategory.Misc,
                DebugTools.DebugViewerKind.BlueprintModal,
                "[Picker] Reddington Snowglobe (Locked Today)",
                () =>
                {
                    NativeBlueprintUi.CloseActiveModal();
                    NativeBlueprintUi.ShowSnowglobeColorPicker(
                        SnowglobeModalKey,
                        GetSnowglobeArt(),
                        MoraJaiColor.Purple,
                        lockedToday: true,
                        onSelectColor: _ => { });
                    return NativeBlueprintUi.HasActiveModal;
                },
                dedupeKey: "Misc::SnowglobePickerLocked",
                order: 101,
                sourceFile: "ReddingtonSnowglobeController.cs",
                sourceMethod: "ShowSnowglobeColorPicker");
#endif
        }

        public static void RefreshPropPresence()
        {
            if (_instance == null) return;
            _instance._nextRetryAt = 0f;
            if (ExpansionSaveState.Current.ReddingtonSnowglobeUnlocked && !_instance._spawned)
                _instance.TrySpawnInEntranceHall();
        }

        public void OnNewDay(int dayNumber)
        {
            _instance = this;
            CleanupProp();
            NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
            _selectedColorToday = MoraJaiColor.None;
            _cachedMainCam = null;
            _spawned = false;
            _preloadQueued = false;
            _nextRetryAt = Time.unscaledTime + 0.65f;
        }

        public void OnUpdate()
        {
            if (GridManager.Instance == null) return;
            if (!ExpansionSaveState.Current.ReddingtonSnowglobeUnlocked) return;

            if (!_spawned)
            {
                if (Time.unscaledTime < _nextRetryAt) return;

                if (!_preloadQueued)
                {
                    _preloadQueued = true;
                    TravelMementoDisplay.PreloadSculptedPropAsync(SnowglobeObjResource, 0.0010f);
                }

                if (!TravelMementoDisplay.IsSculptedPropReady(SnowglobeObjResource, 0.0010f))
                {
                    _nextRetryAt = Time.unscaledTime + 0.12f;
                    return;
                }

                _nextRetryAt = Time.unscaledTime + 0.75f;
                TrySpawnInEntranceHall();
                return;
            }

            UpdateGlassRimBillboard();
            TickLayer10HoverAndClick();
        }

        private void UpdateGlassRimBillboard()
        {
            if (_glassRimTf == null || _propGo == null || !_propGo.activeInHierarchy) return;

            if (_cachedMainCam == null || !_cachedMainCam.isActiveAndEnabled)
                _cachedMainCam = ExpansionSceneCache.GetFirstPersonCamera();
            var cam = _cachedMainCam;
            if (cam == null) return;

            Vector3 sphereWorld = _propGo.transform.TransformPoint(GlobeLocalCenter);
            Vector3 toCam = cam.transform.position - sphereWorld;
            float distSq = toCam.sqrMagnitude;
            if (distSq > 144f || distSq < 0.006f) return;

            float d = Mathf.Sqrt(distSq);
            float worldR = GlobeLocalRadius * PropUniformScale;
            if (d <= worldR * 1.15f) return;

            // Exact perspective tangent horizon circle for a sphere of radius worldR at distance d:
            // shifts toward camera by R^2 / d and shrinks to R * sqrt(1 - (R/d)^2) so the crisp
            // cel-shaded glass contour and Fresnel rim hug the 3D sphere edge at every angle and distance.
            Vector3 dir = toCam / d;
            float shift = (worldR * worldR) / d;
            float ratio = worldR / d;
            float apparentR = worldR * Mathf.Sqrt(Mathf.Max(0.01f, 1f - ratio * ratio));
            float quadDiam = apparentR * 2.04f; // slight 2% margin for crisp outer ink contour stroke

            _glassRimTf.position = sphereWorld + dir * shift;
            _glassRimTf.rotation = Quaternion.LookRotation(-dir, Vector3.up);
            _glassRimTf.localScale = new Vector3(quadDiam / PropUniformScale, quadDiam / PropUniformScale, 1f);

            if (_swirlBurstRemaining > 0f)
            {
                float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
                _swirlBurstRemaining = Mathf.Max(0f, _swirlBurstRemaining - dt);
                UpdateSnowFlurrySwirl(_swirlBurstRemaining / 2.6f, dt);
            }
        }

        /// <summary>
        /// Uses a Layer-10-only raycast (matching vanilla `ENTRANCE TIP - doc` on the exact same small table)
        /// gated by an O(1) squared-distance check so vanilla's oversized `Cylinder (1)` CapsuleCollider on Layer 0
        /// never blocks aiming at the Reddington Snowglobe.
        /// </summary>
        private void TickLayer10HoverAndClick()
        {
            if (_propGo == null || !_propGo.activeInHierarchy || _propCollider == null)
            {
                NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                return;
            }

            if (NativeBlueprintUi.HasActiveModal ||
                NativeBlueprintUi.WasModalClosedRecently ||
                NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen() ||
                NativeDocumentHelper.IsDocumentOpen() ||
                NativeItemFoundShowcase.IsActive ||
                NativeFoundFloorplanMenu.IsOpen ||
                PermanentUnlockManager.IsSequenceRunning)
            {
                NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                return;
            }

            if (_cachedMainCam == null || !_cachedMainCam.isActiveAndEnabled)
                _cachedMainCam = ExpansionSceneCache.GetFirstPersonCamera();
            var cam = _cachedMainCam;
            if (cam == null) return;

            if ((cam.transform.position - _propGo.transform.position).sqrMagnitude > 22.5f)
            {
                NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                BluePrinceFramework.Interaction.WorldHoverMagnet.ClearTarget(HoverCursorKey);
                return;
            }

            bool hitGlobe = BluePrinceFramework.Interaction.WorldHoverMagnet.IsAimingAtColliderWithGrace(
                HoverCursorKey, cam, _propCollider, 4.2f);

            NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, hitGlobe, cursorIndex: 3);

            if (hitGlobe && (Input.GetMouseButtonDown(0) || Input.GetKeyDown(KeyCode.E) || BluePrinceFramework.Interaction.ExpansionInputService.IsWorldInteractDown()))
            {
                NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                BluePrinceFramework.Interaction.WorldHoverMagnet.ClearTarget(HoverCursorKey);
                OpenColorPickerModal();
            }
        }

        private void CleanupProp()
        {
            _propCollider = null;
            if (_propGo != null)
            {
                Object.Destroy(_propGo);
                _propGo = null;
            }
            _innerGlowLight = null;
            _glassRimTf = null;
            _snowFlurryPs = null;
            _swirlBurstRemaining = 0f;
            if (_glassRimMat != null)
            {
                Object.Destroy(_glassRimMat);
                _glassRimMat = null;
            }
        }

        private void TrySpawnInEntranceHall()
        {
            if (_spawned || !ExpansionSaveState.Current.ReddingtonSnowglobeUnlocked) return;

            var entranceTf = FindEntranceHallTransform();
            if (entranceTf == null) return;

            var master = BequestMaterialLibrary.GetBequestMaster();
            var outline = BequestMaterialLibrary.GetOutlineMaterial();
            if (master == null) return;

            Vector3 worldPos = entranceTf.TransformPoint(SmallTableSnowglobeLocalPos);

            // Face cleanly toward the center of Entrance Hall so the miniature Mt. Holly facade greets the player
            Vector3 toCenter = entranceTf.position - worldPos;
            toCenter.y = 0f;
            Quaternion rot = toCenter.sqrMagnitude > 0.01f
                ? Quaternion.LookRotation(toCenter.normalized, Vector3.up)
                : Quaternion.identity;

            var go = TravelMementoDisplay.SpawnSculptedProp(
                SnowglobePropName,
                SnowglobeObjResource,
                entranceTf,
                worldPos,
                rot,
                master,
                outline,
                outlineThickness: 0.0010f,
                colliderSize: new Vector3(0.20f, 0.24f, 0.20f),
                colliderCenter: new Vector3(0f, 0.11f, 0f));

            if (go == null) return;

            // Put trigger collider root on Layer 10 (Clickable) just like `ENTRANCE TIP - doc` on this table
            go.layer = 10;
            go.transform.localScale = Vector3.one * PropUniformScale;

            // 1. Enhance the crystal_glass submesh so the 3D glass sphere reads clearly under Entrance Hall lighting
            EnhanceGlassSphereMaterial(go);

            // 2. Attach perspective-accurate cel-shaded glass contour + icy Fresnel rim + curved specular highlight
            AttachGlassRimBillboard(go.transform);

            // 3. Attach subtle drifting miniature snow flurries confined cleanly inside the glass sphere
            _snowFlurryPs = AttachMiniatureSnowFlurry(go.transform);

            // Subtle inner point light inside the glass sphere (off until a weather color is chosen for the day)
            var lightGo = new GameObject("SnowglobeInnerGlow");
            lightGo.transform.SetParent(go.transform, false);
            lightGo.transform.localPosition = GlobeLocalCenter;
            var lt = lightGo.AddComponent<Light>();
            lt.type = LightType.Point;
            lt.range = 0.55f;
            lt.intensity = 0f;
            lt.shadows = LightShadows.None;
            lt.enabled = false;
            _innerGlowLight = lt;

            _propCollider = go.GetComponent<Collider>();
            _propGo = go;
            _spawned = true;
            UpdateInnerGlowVisual();

            ExpansionCore.DebugInfo($"[ReddingtonSnowglobe] Spawned Entrance Hall snowglobe at ({worldPos.x:F2}, {worldPos.y:F2}, {worldPos.z:F2}).");
        }

        private static Transform FindEntranceHallTransform()
        {
            var go = GameObject.Find("/ROOMS/Entrance Hall");
            if (go != null) return go.transform;

            var pool = ExpansionSceneCache.GetRoomSpawnPools();
            if (pool != null)
            {
                var ch = pool.transform.Find("Entrance Hall");
                if (ch != null) return ch;
            }
            return null;
        }

        private static Texture2D GetSnowglobeArt()
        {
            if (_cachedSnowglobeArt == null)
            {
                _cachedSnowglobeArt = EmbeddedAssetLoader.LoadTexture(
                    Assembly.GetExecutingAssembly(),
                    SnowglobeArtResource,
                    mipChain: false,
                    FilterMode.Bilinear,
                    TextureWrapMode.Clamp);
            }
            return _cachedSnowglobeArt;
        }

        private void OpenColorPickerModal()
        {
            bool lockedToday = _selectedColorToday != MoraJaiColor.None;
            NativeItemFoundShowcase.PlaySoftClickSound();

            NativeBlueprintUi.ShowSnowglobeColorPicker(
                SnowglobeModalKey,
                GetSnowglobeArt(),
                _selectedColorToday,
                lockedToday,
                onSelectColor: ApplySelectedColor);
        }

        private void ApplySelectedColor(MoraJaiColor color)
        {
            if (color == MoraJaiColor.None || _selectedColorToday != MoraJaiColor.None) return;

            _selectedColorToday = color;
            WeatherAndGroundsController.ActivateSnowglobeWeather(color);
            UpdateInnerGlowVisual();

            // Gentle crystal glass chime + atmospheric snow swirl burst inside the dome
            Vector3 globePos = _propGo != null ? _propGo.transform.position : Vector3.zero;
            ExpansionAudioService.PlayOneShot3D("Shrine_Coin_Mix_Reverb_1", globePos, 0.34f, 1.18f, maxDist: 14f, bus: MixerBus.Gameplay);
            ExpansionAudioService.PlayOneShot3D("Glassysoft 1", globePos, 0.42f, 1.12f, maxDist: 12f, bus: MixerBus.Gameplay);
            TriggerSnowSwirlBurst(color);
            ExpansionCore.DebugInfo($"[ReddingtonSnowglobe] Player selected {color} sky for the rest of the day.");
        }

        private void TriggerSnowSwirlBurst(MoraJaiColor color)
        {
            if (_snowFlurryPs == null) return;
            _swirlBurstRemaining = 2.6f;

            Color tint = NativeBlueprintUi.MoraJaiColorToUnity(color);
            if (color == MoraJaiColor.Black)
                tint = new Color(0.55f, 0.62f, 0.78f, 1f);
            Color flakeTint = Color.Lerp(Color.white, tint, 0.32f);

            var main = _snowFlurryPs.main;
            var sc = main.startColor;
            sc.mode = ParticleSystemGradientMode.TwoColors;
            sc.colorMin = new Color(flakeTint.r, flakeTint.g, flakeTint.b, 0.72f);
            sc.colorMax = new Color(1.0f, 1.0f, 1.0f, 0.94f);
            main.startColor = sc;

            UpdateSnowFlurrySwirl(1.0f, 0f);
            _snowFlurryPs.Emit(36);
        }

        private void UpdateSnowFlurrySwirl(float intensity01, float dt)
        {
            if (_snowFlurryPs == null) return;
            float u = Mathf.Clamp01(intensity01);
            if (dt > 0f && u > 0.01f)
            {
                _snowFlurryPs.transform.Rotate(0f, Mathf.Lerp(24f, 340f, u * u) * dt, 0f, Space.Self);
            }
            var vel = _snowFlurryPs.velocityOverLifetime;
            vel.enabled = u > 0.01f;
            if (vel.enabled)
            {
                var lift = vel.y;
                lift.mode = ParticleSystemCurveMode.Constant;
                lift.constant = Mathf.Lerp(-0.004f, 0.018f, u);
                vel.y = lift;
            }
        }

        private void UpdateInnerGlowVisual()
        {
            if (_innerGlowLight == null) return;
            if (_selectedColorToday == MoraJaiColor.None)
            {
                _innerGlowLight.enabled = false;
                _innerGlowLight.intensity = 0f;
                return;
            }

            Color c = NativeBlueprintUi.MoraJaiColorToUnity(_selectedColorToday);
            if (_selectedColorToday == MoraJaiColor.Black)
                c = new Color(0.32f, 0.36f, 0.48f, 1f);
            _innerGlowLight.color = c;
            _innerGlowLight.intensity = 0.65f;
            _innerGlowLight.enabled = true;

            if (_glassRimMat != null)
                _glassRimMat.color = Color.Lerp(Color.white, c, 0.28f);
        }

        private static void EnhanceGlassSphereMaterial(GameObject root)
        {
            if (root == null) return;
            var mrs = root.GetComponentsInChildren<MeshRenderer>(true);
            for (int r = 0; r < mrs.Length; r++)
            {
                var mr = mrs[r];
                if (mr == null) continue;
                var mats = mr.sharedMaterials;
                if (mats == null || mats.Length == 0) continue;

                bool changed = false;
                var copy = new Material[mats.Length];
                for (int i = 0; i < mats.Length; i++)
                {
                    var m = mats[i];
                    copy[i] = m;
                    if (m != null && m.name != null && m.name.IndexOf("glass", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (_cachedGlassSphereMat == null)
                        {
                            var gm = new Material(m)
                            {
                                name = "CotR_ReddingtonSnowglobe_Glass",
                                hideFlags = HideFlags.DontUnloadUnusedAsset
                            };
                            // Boost crystal-ice presence & specular catch while keeping miniature Reddington crisp inside
                            if (gm.HasProperty("_Color")) gm.SetColor("_Color", new Color(0.76f, 0.89f, 0.99f, 0.28f));
                            if (gm.HasProperty("_OpacityDirt")) gm.SetFloat("_OpacityDirt", 0.04f);
                            if (gm.HasProperty("_OpacityHashes")) gm.SetFloat("_OpacityHashes", 0f);
                            if (gm.HasProperty("_SpecularOpacity")) gm.SetFloat("_SpecularOpacity", 0.36f);
                            _cachedGlassSphereMat = gm;
                        }
                        copy[i] = _cachedGlassSphereMat;
                        changed = true;
                    }
                }
                if (changed)
                    mr.sharedMaterials = copy;
            }
        }

        private void AttachGlassRimBillboard(Transform parent)
        {
            EnsureGlassTextures();
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name = "SnowglobeGlassRim";
            quad.layer = 10;
            quad.transform.SetParent(parent, false);
            quad.transform.localPosition = GlobeLocalCenter;
            float diam = GlobeLocalRadius * 2.04f;
            quad.transform.localScale = new Vector3(diam, diam, 1f);

            var col = quad.GetComponent<Collider>();
            if (col != null) Object.Destroy(col);

            var sh = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Transparent");
            var mat = new Material(sh)
            {
                name = "CotR_SnowglobeGlassRimMat",
                mainTexture = _cachedGlassRimTex,
                color = Color.white,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            mat.renderQueue = 3050; // cleanly over transparent glass sphere
            _glassRimMat = mat;

            var mr = quad.GetComponent<MeshRenderer>();
            if (mr != null)
            {
                mr.sharedMaterial = mat;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
            }

            _glassRimTf = quad.transform;
        }

        private static ParticleSystem AttachMiniatureSnowFlurry(Transform parent)
        {
            EnsureGlassTextures();
            var psGo = new GameObject("SnowglobeFlurry");
            psGo.layer = 10;
            psGo.transform.SetParent(parent, false);
            psGo.transform.localPosition = GlobeLocalCenter + new Vector3(0f, 0.012f, 0f);

            var ps = psGo.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.loop = true;
            main.playOnAwake = true;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;

            var life = main.startLifetime;
            life.mode = ParticleSystemCurveMode.TwoConstants;
            life.constantMin = 2.4f;
            life.constantMax = 3.8f;
            main.startLifetime = life;

            var spd = main.startSpeed;
            spd.mode = ParticleSystemCurveMode.TwoConstants;
            spd.constantMin = 0.003f;
            spd.constantMax = 0.008f;
            main.startSpeed = spd;

            var sz = main.startSize;
            sz.mode = ParticleSystemCurveMode.TwoConstants;
            sz.constantMin = 0.0022f;
            sz.constantMax = 0.0038f;
            main.startSize = sz;

            var sc = main.startColor;
            sc.mode = ParticleSystemGradientMode.TwoColors;
            sc.colorMin = new Color(0.92f, 0.96f, 1.0f, 0.65f);
            sc.colorMax = new Color(1.0f, 1.0f, 1.0f, 0.88f);
            main.startColor = sc;

            var grav = main.gravityModifier;
            grav.mode = ParticleSystemCurveMode.Constant;
            grav.constant = 0.0012f;
            main.gravityModifier = grav;

            main.maxParticles = 64;

            var emission = ps.emission;
            emission.enabled = true;
            var rate = emission.rateOverTime;
            rate.mode = ParticleSystemCurveMode.Constant;
            rate.constant = 4.5f;
            emission.rateOverTime = rate;

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = 0.036f;

            var colLife = ps.colorOverLifetime;
            colLife.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[]
                {
                    new GradientAlphaKey(0f, 0f),
                    new GradientAlphaKey(0.85f, 0.18f),
                    new GradientAlphaKey(0.75f, 0.72f),
                    new GradientAlphaKey(0f, 1f)
                });
            colLife.color = new ParticleSystem.MinMaxGradient(grad);

            var pr = psGo.GetComponent<ParticleSystemRenderer>();
            if (pr != null)
            {
                if (_cachedFlakeMat == null)
                {
                    var sh = Shader.Find("Sprites/Default") ?? Shader.Find("Particles/Standard Unlit");
                    _cachedFlakeMat = new Material(sh)
                    {
                        name = "CotR_SnowglobeFlakeMat",
                        mainTexture = _cachedSnowflakeTex,
                        color = Color.white,
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                }
                pr.sharedMaterial = _cachedFlakeMat;
                pr.renderMode = ParticleSystemRenderMode.Billboard;
                pr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                pr.receiveShadows = false;
            }

            ps.Play(true);
            return ps;
        }

        private static void EnsureGlassTextures()
        {
            if (_cachedGlassRimTex == null)
            {
                const int S = 256;
                var tex = new Texture2D(S, S, TextureFormat.RGBA32, false)
                {
                    name = "CotR_SnowglobeGlassRimTex",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                var px = new Color[S * S];
                float inv = 1f / (S - 1);
                const float rOuter = 0.985f;
                const float rInkInner = 0.948f;
                const float aa = 2.5f / S;

                for (int y = 0; y < S; y++)
                {
                    float ny = y * inv * 2f - 1f; // -1 bottom .. +1 top
                    int row = y * S;
                    // Tuck smoothly into the brass collar at the bottom of the glass sphere (ny < -0.78)
                    float collarMask = Mathf.Clamp01((ny + 0.84f) / 0.14f);
                    collarMask = collarMask * collarMask * (3f - 2f * collarMask);

                    for (int x = 0; x < S; x++)
                    {
                        float nx = x * inv * 2f - 1f;
                        float r = Mathf.Sqrt(nx * nx + ny * ny);
                        if (r > 1.0f || collarMask <= 0.001f)
                        {
                            px[row + x] = Color.clear;
                            continue;
                        }

                        // 1. Crisp dark hand-inked outer glass contour matching Blue Prince cel outlines
                        float inkOuter = Mathf.Clamp01((rOuter - r) / aa);
                        float inkInner = Mathf.Clamp01((r - rInkInner) / aa);
                        float inkAlpha = inkOuter * inkInner * 0.90f;

                        // 2. Smooth icy pale-blue Fresnel edge rim (clear in center so village stays razor-sharp!)
                        float inside = Mathf.Clamp01((rInkInner + aa - r) / aa);
                        float fres = Mathf.Clamp01((r - 0.62f) / 0.34f);
                        fres = fres * fres * fres;
                        float rimAlpha = inside * (0.04f + 0.44f * fres);

                        // 3. Classic comic curved specular reflection arc + oval glint dot on upper-left glass curve
                        float angDeg = Mathf.Atan2(ny, nx) * Mathf.Rad2Deg; // +90 top, +180 left
                        float specAlpha = 0f;
                        if (angDeg >= 122f && angDeg <= 162f)
                        {
                            float dRad = Mathf.Abs(r - 0.815f);
                            float radBand = Mathf.Clamp01((0.044f - dRad) / 0.016f);
                            float endFade = Mathf.Clamp01((angDeg - 122f) / 6f) * Mathf.Clamp01((162f - angDeg) / 6f);
                            specAlpha = Mathf.Max(specAlpha, radBand * endFade * 0.72f);
                        }
                        // Small oval glossy highlight dot just above the curved arc
                        float dxDot = (nx - (-0.28f)) / 0.060f;
                        float dyDot = (ny - 0.78f) / 0.042f;
                        float dDot = Mathf.Sqrt(dxDot * dxDot + dyDot * dyDot);
                        if (dDot < 1.0f)
                        {
                            float dotA = Mathf.Clamp01((1.0f - dDot) / 0.25f) * 0.78f;
                            specAlpha = Mathf.Max(specAlpha, dotA);
                        }

                        // Composite: icy Fresnel base -> white specular reflection -> crisp black ink rim on top
                        float cr = 0.76f, cg = 0.90f, cb = 0.99f, ca = rimAlpha;
                        if (specAlpha > 0.001f)
                        {
                            float outA = specAlpha + ca * (1f - specAlpha);
                            cr = (1.0f * specAlpha + cr * ca * (1f - specAlpha)) / Mathf.Max(0.0001f, outA);
                            cg = (1.0f * specAlpha + cg * ca * (1f - specAlpha)) / Mathf.Max(0.0001f, outA);
                            cb = (1.0f * specAlpha + cb * ca * (1f - specAlpha)) / Mathf.Max(0.0001f, outA);
                            ca = outA;
                        }
                        if (inkAlpha > 0.001f)
                        {
                            float outA = inkAlpha + ca * (1f - inkAlpha);
                            cr = (0.08f * inkAlpha + cr * ca * (1f - inkAlpha)) / Mathf.Max(0.0001f, outA);
                            cg = (0.10f * inkAlpha + cg * ca * (1f - inkAlpha)) / Mathf.Max(0.0001f, outA);
                            cb = (0.14f * inkAlpha + cb * ca * (1f - inkAlpha)) / Mathf.Max(0.0001f, outA);
                            ca = outA;
                        }

                        px[row + x] = new Color(cr, cg, cb, ca * collarMask);
                    }
                }
                tex.SetPixels(px);
                tex.Apply(false, false);
                _cachedGlassRimTex = tex;
            }

            if (_cachedSnowflakeTex == null)
            {
                const int F = 32;
                var tex = new Texture2D(F, F, TextureFormat.RGBA32, false)
                {
                    name = "CotR_SnowglobeFlakeTex",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                var px = new Color[F * F];
                float inv = 1f / (F - 1);
                for (int y = 0; y < F; y++)
                {
                    float ny = y * inv * 2f - 1f;
                    int row = y * F;
                    for (int x = 0; x < F; x++)
                    {
                        float nx = x * inv * 2f - 1f;
                        float r = Mathf.Sqrt(nx * nx + ny * ny);
                        float a = Mathf.Clamp01((0.90f - r) / 0.35f);
                        px[row + x] = new Color(1f, 1f, 1f, a * a);
                    }
                }
                tex.SetPixels(px);
                tex.Apply(false, false);
                _cachedSnowflakeTex = tex;
            }
        }

        // --------------------------------------------------------------------
        // Debug / Live Verification Helpers
        // --------------------------------------------------------------------
#if DEBUG
        public static bool DebugOpenPicker()
        {
            if (_instance == null) return false;
            _instance.OpenColorPickerModal();
            return true;
        }

        public static bool DebugSelectColor(string colorName)
        {
            if (_instance == null || !Enum.TryParse(colorName, true, out MoraJaiColor c) || c == MoraJaiColor.None)
                return false;
            _instance.ApplySelectedColor(c);
            return _instance._selectedColorToday == c;
        }

        public static string DebugGetStatus()
        {
            if (_instance == null) return "not_initialized";
            string pos = _instance._propGo != null
                ? $"({_instance._propGo.transform.position.x:F2},{_instance._propGo.transform.position.y:F2},{_instance._propGo.transform.position.z:F2})"
                : "none";
            return $"unlocked={ExpansionSaveState.Current.ReddingtonSnowglobeUnlocked} spawned={_instance._spawned} pos={pos} selectedToday={_instance._selectedColorToday} activeWeather={WeatherAndGroundsController.ActiveWeatherColor}";
        }
#endif
    }
}
