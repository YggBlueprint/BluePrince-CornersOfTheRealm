using System;
using System.Collections.Generic;
using BluePrinceRooms;
using Il2Cpp;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion
{
    /// <summary>
    /// Ground-truth outdoor atmosphere & weather renderer for Mora-Jai Puzzle House outcomes.
    /// Drives Blue Prince's real outdoor rendering pipeline verified in BLUE PRINCE_Data/level2 & DAY.md:
    ///   - RenderSettings.skybox (`Blue_Prince_Skybox_gradient`: _Tint, _Exposure, _FogMult)
    ///   - FirstPersonCharacter SkyboxRenderer.GradientColor
    ///   - /TERRAIN/Clouds Normal Fog/... (`Fogless CLOUDS` materials via _Color on Sprites/UltimateBillboard_OnSkybox)
    ///   - RenderSettings.fog / fogMode / fogDensity / fogColor / ambientLight
    ///   - Outdoor Directional Lights (`Directional Light - Outdoors`, `Directional Light - Water`, `D - Spot Light (1)`)
    ///   - World-colliding 3D ParticleSystems (rain streaks, snowflakes, wind leaves/petals, heat motes, dark mist wisps)
    ///   - 3D sky lightning bolts + directional light surge during Yellow Lightning storms
    ///
    /// Horizon Seam Calibration (verified against disassembled shaders):
    ///   Distant background ridges behind Reddington (`TREES BG b1 (9)`..`(28)` at Z=460..540m) use
    ///   `FogSprite` (`Sprites/UltimateBillboard`, _UseFog=1), outputting ~94-98% pure `RenderSettings.fogColor`.
    ///   Meanwhile `Blue Prince/Skybox/6 Sided (gradient)` blends the painted mountain horizon (~0.47 tex luma)
    ///   with `HorizonGradient` by `w = 0.459 * _FogMult`. Keeping `FogColor` and `HorizonGradient` closely
    ///   matched to `C_skyMtn = (1 - w) * (0.47 * SkyTint * SkyExposure) + w * HorizonGradient` prevents distant
    ///   mountain silhouettes from glowing or popping out as flat cutouts, while tinting all `Fogless CLOUDS`
    ///   billboards via `_Color` prevents untinted rotating cloud banks from cycling horizon contrast every 15-20s.
    /// </summary>
    internal sealed class EstateWeatherVisuals
    {
        internal struct WeatherProfile
        {
            public Color SkyTint;
            public float SkyExposure;
            public float SkyFogMult;
            public Color HorizonGradient;
            public Color CloudTint;
            public bool FogEnabled;
            public FogMode FogMode;
            public float FogDensity;
            public Color FogColor;
            public Color AmbientTint;
            public float AmbientLerp;
            public Color SunColor;
            public float SunLerp;
            public float SunIntensityScale;
            public WeatherParticleMode ParticleMode;
        }

        internal enum WeatherParticleMode
        {
            None,
            Rain,
            Snow,
            StormDrizzle,
            WindPetals,
            HeatMotes,
            BlackMist,
            SubtleSparkle
        }

        private static EstateWeatherVisuals _activeInstance;

        internal static float ActiveLightningSurge01 { get; private set; }

        internal static bool HasActiveParticleSystem =>
            _activeInstance != null &&
            _activeInstance._activeColor != MoraJaiColor.None &&
            _activeInstance._particleSystem != null;

        internal static bool TryGetProfile(MoraJaiColor color, out WeatherProfile profile)
        {
            if (color == MoraJaiColor.None)
            {
                profile = default;
                return false;
            }
            profile = GetProfile(color);
            return true;
        }

        internal static Color GetTargetAmbientLight(MoraJaiColor color, Color fallbackBase)
        {
            Color baseAmb = (_activeInstance != null && _activeInstance._baselineCaptured)
                ? _activeInstance._baseAmbient
                : fallbackBase;
            if (!TryGetProfile(color, out var p))
                return baseAmb;
            return Color.Lerp(baseAmb, p.AmbientTint, p.AmbientLerp);
        }

        // Baseline snapshot (captured once per day/scene before any weather is applied)
        private bool _baselineCaptured;
        private bool _baseFog;
        private Color _baseFogColor;
        private float _baseFogDensity;
        private FogMode _baseFogMode;
        private Color _baseAmbient;
        private Material _baseSkyboxMat;
        private Material _weatherSkyboxMat;
        private Color _baseSkyTint = new Color(0.380f, 0.557f, 0.671f, 1f);
        private float _baseSkyExposure = 0.94f;
        private float _baseSkyFogMult = 0.44f;

        private SkyboxRenderer _skyboxRenderer;
        private Color _baseHorizonGradient = new Color(0.153f, 0.239f, 0.294f, 1f);

        private readonly List<Material> _cloudMaterials = new List<Material>();
        private readonly List<string> _cloudColorProps = new List<string>();
        private readonly List<Color> _baseCloudColors = new List<Color>();

        private readonly List<Light> _outdoorLights = new List<Light>();
        private readonly List<Color> _baseLightColors = new List<Color>();
        private readonly List<float> _baseLightIntensities = new List<float>();

        // Active weather state
        private MoraJaiColor _activeColor = MoraJaiColor.None;
        private WeatherProfile _activeProfile;
        private GameObject _particleHost;
        private ParticleSystem _particleSystem;
        private GameObject _indoorRoofBlockerRoot;
        private BoxCollider _manorRoofBox;
        private BoxCollider _outerRoomRoofBox;
        private float _nextMaintainTime;
        private bool _wasSuppressedIndoors;
        private bool _hasLastParticlePlayerPos;
        private Vector3 _lastParticlePlayerPos;
        private bool _isIndoorsForAudio;
        private bool _isInPorchViewRoom;
        private float _nextOverheadRoofProbeAt;
        private bool _cachedOverheadRoofHit;
        private string _cachedRawRoomName = "";
        private string _cachedCleanRoomName = "";

        // Open-sky manor rooms where outdoor precipitation should still fall inside the tile
        private static readonly HashSet<string> OpenSkyManorRooms = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "COURTYARD",
            "CLOISTER",
            "PATIO",
            "TERRACE"
        };

        // Roofed exterior-facing rooms where particles stay excluded inside the room box
        // while continuing to fall visibly just outside the open porch/windows
        private static readonly HashSet<string> PorchViewManorRooms = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "VERANDA",
            "GREENHOUSE",
            "CONSERVATORY",
            "SOLARIUM"
        };

        // Yellow lightning bolt, surge & thunder delay state
        private float _nextLightningTime;
        private float _lightningSurgeEnd;
        private float _lightningFlickerEnd;
        private float _pendingThunderTime;
        private float _pendingThunderDelay;
        private bool _pendingThunderIndoors;
        private GameObject _lightningBoltGo;
        private readonly World.LayeredSfxLayer[] _thunderLayers = new World.LayeredSfxLayer[3];

        // Indoor-occluded Exterior Ambience weather audio rig (IL2CPP-safe: uses volume & pitch attenuation, no stripped AudioLowPassFilter)
        private GameObject _weatherAudioGo;
        private AudioSource _weatherPrimarySrc;
        private AudioSource _weatherSecondarySrc;
        private float _weatherPrimaryBaseVol;
        private float _weatherSecondaryBaseVol;
        private float _weatherPrimaryBasePitch = 1f;
        private float _weatherSecondaryBasePitch = 1f;

        // Cached procedural sprites & materials (HideFlags.DontUnloadUnusedAsset)
        private static Texture2D _texRain;
        private static Texture2D _texSnow;
        private static Texture2D _texPetal;
        private static Texture2D _texMist;
        private static Material _matRain;
        private static Material _matSnow;
        private static Material _matPetal;
        private static Material _matMist;
        private static Material _matLightning;

        private static readonly string[] OutdoorLightNames =
        {
            "Directional Light - Outdoors",
            "Directional Light - Water",
            "D - Spot Light (1)"
        };

        public void OnNewDay()
        {
            _activeInstance = this;
            RestoreBaseline();
            DestroyRuntimeWeatherObjects();

            _activeColor = MoraJaiColor.None;
            _baselineCaptured = false;
            _baseSkyboxMat = null;
            _skyboxRenderer = null;
            _cloudMaterials.Clear();
            _cloudColorProps.Clear();
            _baseCloudColors.Clear();
            _outdoorLights.Clear();
            _baseLightColors.Clear();
            _baseLightIntensities.Clear();
            _lightningSurgeEnd = 0f;
            _lightningFlickerEnd = 0f;
            _hasLastParticlePlayerPos = false;
            ActiveLightningSurge01 = 0f;
        }

        internal static void NotifyReturnedToEstate()
        {
            var inst = _activeInstance;
            if (inst == null || inst._activeColor == MoraJaiColor.None) return;
            if (World.ReddingtonZoneController.IsInReddington || Orindia.B2WorldIsolator.IsIsolated) return;

            inst.CaptureBaselineIfNeeded();
            inst.ApplyAtmosphere(inst._activeProfile);
            inst._nextMaintainTime = Time.unscaledTime + 0.35f;
        }

        public void ApplyWeather(MoraJaiColor color)
        {
            _activeInstance = this;
            bool inIsolatedZone = World.ReddingtonZoneController.IsInReddington || Orindia.B2WorldIsolator.IsIsolated;
            if (!inIsolatedZone)
            {
                CaptureBaselineIfNeeded();
                RestoreBaseline();
            }
            DestroyRuntimeWeatherObjects();
            ActiveLightningSurge01 = 0f;

            _activeColor = color;
            if (color == MoraJaiColor.None)
            {
                if (World.ReddingtonZoneController.IsInReddington)
                    World.ReddingtonZoneController.NotifyWeatherChanged();
                return;
            }

            _activeProfile = GetProfile(color);
            if (!inIsolatedZone)
                ApplyAtmosphere(_activeProfile);
            SpawnParticlesForColor(color, _activeProfile.ParticleMode);
            SpawnWeatherAudioForColor(color);

            if (color == MoraJaiColor.Yellow)
            {
                // First lightning strike arrives shortly after activation so the player sees it right away
                _nextLightningTime = Time.unscaledTime + 2.5f;
            }

            if (World.ReddingtonZoneController.IsInReddington)
                World.ReddingtonZoneController.NotifyWeatherChanged();

            _nextMaintainTime = Time.unscaledTime + 0.35f;
            ExpansionCore.DebugInfo($"[EstateWeatherVisuals] Applied outdoor weather for {color} (lights={_outdoorLights.Count}, skybox={(_weatherSkyboxMat != null)}, skyRenderer={(_skyboxRenderer != null)}, cloudMats={_cloudMaterials.Count}, inReddington={World.ReddingtonZoneController.IsInReddington}).");
        }

        public void OnUpdate()
        {
            if (_activeColor == MoraJaiColor.None) return;

            // Follow player with the weather particle volume, suppressing & clearing inside roofed interiors
            // (Parlor, Entrance Hall, Room 46, Outer Room, Hartley's House, underground) while allowing
            // outdoor precipitation outside open porches and inside open-sky rooms (Courtyard, Cloister, Patio, Terrace).
            if (_particleHost != null && _particleSystem != null)
            {
                var player = ExpansionSceneCache.GetPlayerTransform();
                if (player != null)
                {
                    Vector3 p = player.position;
                    EvaluateIndoorParticleState(p, out bool suppressParticles, out bool inOpenSkyRoom, out bool indoorsForAudio, out bool inPorchViewRoom);
                    _isIndoorsForAudio = indoorsForAudio;
                    _isInPorchViewRoom = inPorchViewRoom;
                    UpdateWeatherAudioOcclusion(p, indoorsForAudio, inOpenSkyRoom);

                    if (_manorRoofBox != null)
                    {
                        bool shouldBlockManorRoof = !inOpenSkyRoom;
                        if (_manorRoofBox.enabled != shouldBlockManorRoof)
                            _manorRoofBox.enabled = shouldBlockManorRoof;
                    }

                    if (_outerRoomRoofBox != null)
                    {
#if INCLUDE_WIP_B2
                        bool shouldBlockOuterRoof = !Rooms.TheOublietteLogic.IsOuterRoomOublietteActive;
#else
                        bool shouldBlockOuterRoof = true;
#endif
                        if (_outerRoomRoofBox.enabled != shouldBlockOuterRoof)
                            _outerRoomRoofBox.enabled = shouldBlockOuterRoof;
                    }

                    var emission = _particleSystem.emission;
                    bool shouldEmit = !suppressParticles;
                    if (emission.enabled != shouldEmit)
                        emission.enabled = shouldEmit;

                    if (suppressParticles)
                    {
                        if (!_wasSuppressedIndoors)
                        {
                            _particleSystem.Clear(true);
                            _wasSuppressedIndoors = true;
                        }
                    }
                    else
                    {
                        bool largeTeleport = _hasLastParticlePlayerPos && (p - _lastParticlePlayerPos).sqrMagnitude > 2500f;
                        bool resumedFromIndoors = _wasSuppressedIndoors;
                        _wasSuppressedIndoors = false;
                        float yOffset = _activeProfile.ParticleMode == WeatherParticleMode.BlackMist ? 2.6f
                            : _activeProfile.ParticleMode == WeatherParticleMode.WindPetals ? 5.5f
                            : _activeProfile.ParticleMode == WeatherParticleMode.HeatMotes ? 2.5f
                            : 17.0f;
                        _particleHost.transform.position = new Vector3(p.x, p.y + yOffset, p.z);
                        if (largeTeleport)
                        {
                            _particleSystem.Clear(true);
                            _particleSystem.Simulate(1.8f, true, true);
                            _particleSystem.Play();
                        }
                        else if (resumedFromIndoors)
                        {
                            _particleSystem.Play();
                        }
                    }
                    _lastParticlePlayerPos = p;
                    _hasLastParticlePlayerPos = true;
                }
            }

            // Yellow lightning bolts + directional light surge
            if (_activeColor == MoraJaiColor.Yellow)
            {
                UpdateLightning();
            }
            else if (ActiveLightningSurge01 > 0f)
            {
                ActiveLightningSurge01 = 0f;
            }

            // Periodically re-assert fog/skybox/clouds in case Blue Prince's /DAY FSM or /DAY/SYNKA PROJECT tweens time-of-day
            if (Time.unscaledTime >= _nextMaintainTime)
            {
                _nextMaintainTime = Time.unscaledTime + 0.35f;
                MaintainAtmosphere();
            }
        }

        /// <summary>
        /// True when the player is in a genuine subterranean area (B2, Reservoir, Basement, Precipice,
        /// Sanctum, Drive Tunnel, Fountain spiral shaft) while preserving open-sky lower Estate Grounds
        /// (Ruined Stairs down to Y=-8.1, Cliffside Path down to Y=-9.5, Campsite down to Y=-9.1,
        /// Lower Driveway down to Y=-7.2, Apple Orchard down to Y=-4.9).
        /// </summary>
        private static bool IsUndergroundPosition(Vector3 p)
        {
            if (Orindia.B2WorldIsolator.IsIsolated)
                return true;

            // Deep underground strictly below all outdoor terrain (lowest outdoor floor is Cliffside Y=-9.46m -> player Y~-8.4m)
            if (p.y < -10.5f)
                return true;

            // Beneath 5x9 Manor footprint (Below Foundation, Basement, subterranean shafts under Manor)
            if (p.x >= 9.6f && p.x <= 60.4f && p.z >= 9.6f && p.z <= 100.4f && p.y < -2.5f)
                return true;

            // Enclosed cliffside Drive Tunnel (Step Terrain - Tunnel: X[63.5..74.6], Z[-7.7..53.6], Y[-9.5..-9.0])
            if (p.x >= 63.2f && p.x <= 74.8f && p.z >= -7.7f && p.z <= 54.0f && p.y < -6.5f)
                return true;

            // Beneath Belvedere / Inner Sanctum / Sigil Rooms (surface above is Y >= -1.0m)
            if (p.x >= 25.0f && p.x <= 95.0f && p.z >= 72.0f && p.z <= 145.0f && p.y < -5.5f)
                return true;

            // Fountain subterranean spiral stairwell beneath the drained Fountain basin at (35, -20)
            float fdx = p.x - 35.0f;
            float fdz = p.z + 20.0f;
            if (fdx * fdx + fdz * fdz <= 20.25f && p.y < -4.2f)
                return true;

            return false;
        }

        private void EvaluateIndoorParticleState(
            Vector3 p,
            out bool suppressParticles,
            out bool inOpenSkyRoom,
            out bool indoorsForAudio,
            out bool inPorchViewRoom)
        {
            inOpenSkyRoom = false;
            inPorchViewRoom = false;

            // 1. Reddington: run full 3D weather particles outdoors across the entire village (Market Square,
            //    Glider Terrace, Mainway, Crossroads, Boardwalk, Upper Alley, Hartley's Courtyard), while
            //    suppressing inside Hartley's House (Reddington's RoofBlocker_* colliders stop falling drops
            //    cleanly on Hartley's roof, porch, North Archway, and shop overhangs).
            if (World.ReddingtonZoneController.IsInReddington)
            {
                bool indoorsHartley = World.ReddingtonZoneController.IsPlayerIndoorsInReddington;
                bool underCover = World.ReddingtonZoneController.IsPlayerUnderCoverInReddington;
                bool isCollidingPrecip =
                    _activeProfile.ParticleMode == WeatherParticleMode.Rain ||
                    _activeProfile.ParticleMode == WeatherParticleMode.Snow ||
                    _activeProfile.ParticleMode == WeatherParticleMode.StormDrizzle ||
                    _activeProfile.ParticleMode == WeatherParticleMode.WindPetals;
                suppressParticles = indoorsHartley;
                indoorsForAudio = indoorsHartley || underCover;
                inPorchViewRoom = !indoorsHartley && underCover && isCollidingPrecip;
                return;
            }

            // 2. Genuine underground & subterranean stairwells/caverns (B1/B2/Reservoir/Precipice/Sanctum/Drive Tunnel)
            if (IsUndergroundPosition(p))
            {
                suppressParticles = true;
                indoorsForAudio = true;
                return;
            }

            // 3. Room 46 interior (X[30..40], Z[100..110], Y[-2..9])
            if (p.x >= 29.8f && p.x <= 40.2f && p.z >= 99.8f && p.z <= 110.2f && p.y >= -2.5f && p.y <= 9.5f)
            {
                suppressParticles = true;
                indoorsForAudio = true;
                return;
            }

            // 4. West Path Outer Room shed interior, Bomb Shelter (Y=-7.76), Tomb & drained Oasis spiral stairwell
            if (p.x >= -41.5f && p.x <= -28.5f && p.z >= 4.5f && p.z <= 17.5f && p.y <= 6.5f)
            {
#if INCLUDE_WIP_B2
                if (p.y >= -3.0f && Rooms.TheOublietteLogic.IsOuterRoomOublietteActive)
                {
                    inOpenSkyRoom = true;
                    suppressParticles = false;
                    indoorsForAudio = false;
                    return;
                }
#endif
                suppressParticles = true;
                indoorsForAudio = true;
                return;
            }

            // 4b. East Garden <-> Belvedere enclosed rock-cut tunnel (World X[60.05..63.8], Z[92.2..105.6], Y[-1..3.6])
            if (p.x >= 60.05f && p.x <= 63.8f && p.z >= 92.2f && p.z <= 105.6f && p.y >= -1.0f && p.y <= 3.6f)
            {
                suppressParticles = true;
                indoorsForAudio = true;
                return;
            }

            // 4c. Belvedere Moon-Dial Gazebo roofed dome (centered at (35, 0, 116), radius ~3.3m):
            //     keep outdoor precipitation visible around the terrace (RoofBlocker stops drops on the dome)
            //     while gently muffling audio/thunder under the canopy.
            float gdx = p.x - 35.0f;
            float gdz = p.z - 116.0f;
            if (gdx * gdx + gdz * gdz <= 10.9f && p.y >= -1.0f && p.y <= 5.5f)
            {
                suppressParticles = false;
                indoorsForAudio = true;
                inPorchViewRoom = true;
                return;
            }

            // 5. 5x9 Manor interior footprint (Col A..E: X[10..60], Rank 1..9: Z[10..100], Y[-2.5..12])
            if (p.x >= 9.6f && p.x <= 60.4f && p.z >= 9.6f && p.z <= 100.4f && p.y >= -2.5f && p.y <= 12.0f)
            {
                string rawRoom = ExpansionSceneCache.GetCurrentRoomName();
                if (!ReferenceEquals(rawRoom, _cachedRawRoomName))
                {
                    _cachedRawRoomName = rawRoom;
                    _cachedCleanRoomName = string.IsNullOrEmpty(rawRoom) ? "" : MoraJaiHouseManager.CleanRoomName(rawRoom);
                }
                string cleanRoom = _cachedCleanRoomName;

                if (!string.IsNullOrEmpty(cleanRoom))
                {
                    if (OpenSkyManorRooms.Contains(cleanRoom))
                    {
                        inOpenSkyRoom = true;
                        suppressParticles = false;
                        indoorsForAudio = false;
                        return;
                    }

                    // On open-sided roofed garden rooms (Veranda/Greenhouse/Conservatory/Solarium) sitting on the
                    // outer estate perimeter, keep falling precipitation (Rain/Snow/StormDrizzle/WindPetals) emitting
                    // outdoors while _manorRoofBox kills all drops above the Manor roof so zero drops leak inside.
                    // Audio and thunder STILL stay muffled because the player is beneath a solid roof!
                    bool onPerimeterEdge = p.x <= 20.5f || p.x >= 49.5f || p.z <= 20.5f || p.z >= 89.5f;
                    bool isCollidingPrecipitation =
                        _activeProfile.ParticleMode == WeatherParticleMode.Rain ||
                        _activeProfile.ParticleMode == WeatherParticleMode.Snow ||
                        _activeProfile.ParticleMode == WeatherParticleMode.StormDrizzle ||
                        _activeProfile.ParticleMode == WeatherParticleMode.WindPetals;
                    if (onPerimeterEdge && isCollidingPrecipitation && PorchViewManorRooms.Contains(cleanRoom))
                    {
                        suppressParticles = false;
                        indoorsForAudio = true;
                        inPorchViewRoom = true;
                        return;
                    }
                }

                // All standard roofed Manor rooms (Parlor, Entrance Hall, Observatory, Bedrooms, Hallways, etc.)
                suppressParticles = true;
                indoorsForAudio = true;
                return;
            }

            // 6. Outdoor Estate fallback: throttled 3-point upward solid-roof probe catches enclosed caves,
            //    grottoes, sheds, tunnels, and covered porches (Gemstone Cavern, Blackbridge Grotto, Orchard Shed, etc.)
            //    without false-triggering under tree canopies.
            if (Time.unscaledTime >= _nextOverheadRoofProbeAt)
            {
                _nextOverheadRoofProbeAt = Time.unscaledTime + 0.18f;
                _cachedOverheadRoofHit = IsUnderSolidEstateRoof(p);
            }
            suppressParticles = _cachedOverheadRoofHit;
            indoorsForAudio = _cachedOverheadRoofHit;
        }

        private static bool IsUnderSolidEstateRoof(Vector3 p)
        {
            Vector3 head = new Vector3(p.x, p.y + 1.35f, p.z);
            return HitSolidRoofAbove(head) &&
                   HitSolidRoofAbove(new Vector3(head.x + 0.45f, head.y, head.z)) &&
                   HitSolidRoofAbove(new Vector3(head.x, head.y, head.z + 0.45f));
        }

        private static bool HitSolidRoofAbove(Vector3 origin)
        {
            if (!Physics.Raycast(origin, Vector3.up, out RaycastHit hit, 11.5f, ~0, QueryTriggerInteraction.Ignore))
                return false;
            var col = hit.collider;
            if (col == null) return false;
            string n = col.gameObject.name;
            if (!string.IsNullOrEmpty(n))
            {
                if (n.IndexOf("Tree", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Pine", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Branch", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Foliage", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Leaf", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Bush", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Hedge", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return false;
                }
            }
            return true;
        }

        private void CaptureBaselineIfNeeded()
        {
            if (_baselineCaptured || World.ReddingtonZoneController.IsInReddington || Orindia.B2WorldIsolator.IsIsolated)
                return;

            _baseFog = RenderSettings.fog;
            _baseFogColor = RenderSettings.fogColor;
            _baseFogDensity = RenderSettings.fogDensity;
            _baseFogMode = RenderSettings.fogMode;
            _baseAmbient = RenderSettings.ambientLight;

            _baseSkyboxMat = RenderSettings.skybox;
            if (_baseSkyboxMat != null)
            {
                if (_baseSkyboxMat.HasProperty("_Tint"))
                    _baseSkyTint = _baseSkyboxMat.GetColor("_Tint");
                if (_baseSkyboxMat.HasProperty("_Exposure"))
                    _baseSkyExposure = _baseSkyboxMat.GetFloat("_Exposure");
                if (_baseSkyboxMat.HasProperty("_FogMult"))
                    _baseSkyFogMult = _baseSkyboxMat.GetFloat("_FogMult");

                if (_weatherSkyboxMat != null)
                    Object.Destroy(_weatherSkyboxMat);
                _weatherSkyboxMat = new Material(_baseSkyboxMat)
                {
                    name = "CotR_WeatherSkybox",
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
            }

            // Locate FirstPersonCharacter SkyboxRenderer
            var cam = ExpansionSceneCache.GetFirstPersonCamera();
            if (cam != null)
                _skyboxRenderer = cam.GetComponent<SkyboxRenderer>();
            if (_skyboxRenderer == null)
            {
                var found = Resources.FindObjectsOfTypeAll<SkyboxRenderer>();
                for (int i = 0; i < found.Length; i++)
                {
                    if (found[i] != null && found[i].gameObject.scene.IsValid())
                    {
                        _skyboxRenderer = found[i];
                        break;
                    }
                }
            }
            if (_skyboxRenderer != null)
                _baseHorizonGradient = _skyboxRenderer.GradientColor;

            // Locate ALL unique Fogless CLOUDS materials under /TERRAIN/Clouds Normal Fog (one-shot per day).
            // Shader `Sprites/UltimateBillboard_OnSkybox` uses `_Color` (NOT `_Tint`), and `/DAY/SYNKA PROJECT`
            // may instance individual cloud billboards, so collecting every unique sharedMaterial keeps both
            // the sky clouds and the rotating horizon CloudBake banks harmonized with the active weather.
            _cloudMaterials.Clear();
            _cloudColorProps.Clear();
            _baseCloudColors.Clear();
            var terrainRoot = ExpansionSceneCache.GetTerrainRoot();
            Transform cloudsRoot = terrainRoot != null ? terrainRoot.transform.Find("Clouds Normal Fog") : null;
            if (cloudsRoot != null)
            {
                var seenCloudMats = new HashSet<IntPtr>();
                var cloudRenderers = cloudsRoot.GetComponentsInChildren<MeshRenderer>(true);
                for (int i = 0; i < cloudRenderers.Length; i++)
                {
                    var mr = cloudRenderers[i];
                    if (mr == null) continue;
                    var mat = mr.sharedMaterial;
                    if (mat == null || !seenCloudMats.Add(mat.Pointer)) continue;

                    string prop = mat.HasProperty("_Color") ? "_Color"
                        : (mat.HasProperty("_Tint") ? "_Tint" : null);
                    if (prop == null) continue;

                    _cloudMaterials.Add(mat);
                    _cloudColorProps.Add(prop);
                    _baseCloudColors.Add(mat.GetColor(prop));
                }
            }

            // Locate outdoor directional lights (one-shot on weather trigger, cached for the day)
            _outdoorLights.Clear();
            _baseLightColors.Clear();
            _baseLightIntensities.Clear();
            var allLights = Resources.FindObjectsOfTypeAll<Light>();
            for (int i = 0; i < allLights.Length; i++)
            {
                var l = allLights[i];
                if (l == null || !l.gameObject.scene.IsValid()) continue;
                if (l.type != LightType.Directional) continue;

                string ln = l.gameObject.name;
                bool match = false;
                for (int k = 0; k < OutdoorLightNames.Length; k++)
                {
                    if (string.Equals(ln, OutdoorLightNames[k], StringComparison.OrdinalIgnoreCase))
                    {
                        match = true;
                        break;
                    }
                }
                if (!match) continue;

                _outdoorLights.Add(l);
                _baseLightColors.Add(l.color);
                _baseLightIntensities.Add(l.intensity);
            }

            _baselineCaptured = true;
        }

        private void RestoreBaseline()
        {
            if (!_baselineCaptured) return;

            RenderSettings.fog = _baseFog;
            RenderSettings.fogColor = _baseFogColor;
            RenderSettings.fogDensity = _baseFogDensity;
            RenderSettings.fogMode = _baseFogMode;
            RenderSettings.ambientLight = _baseAmbient;

            if (_baseSkyboxMat != null)
                RenderSettings.skybox = _baseSkyboxMat;

            if (_skyboxRenderer != null)
                _skyboxRenderer.GradientColor = _baseHorizonGradient;

            for (int i = 0; i < _cloudMaterials.Count; i++)
            {
                var mat = _cloudMaterials[i];
                if (mat == null) continue;
                mat.SetColor(_cloudColorProps[i], _baseCloudColors[i]);
            }

            for (int i = 0; i < _outdoorLights.Count; i++)
            {
                var l = _outdoorLights[i];
                if (l == null) continue;
                l.color = _baseLightColors[i];
                l.intensity = _baseLightIntensities[i];
            }
        }

        private void ApplyAtmosphere(WeatherProfile p)
        {
            RenderSettings.fog = p.FogEnabled;
            RenderSettings.fogMode = p.FogMode;
            RenderSettings.fogDensity = p.FogDensity;
            RenderSettings.fogColor = p.FogColor;
            RenderSettings.ambientLight = Color.Lerp(_baseAmbient, p.AmbientTint, p.AmbientLerp);

            if (_weatherSkyboxMat != null)
            {
                if (_weatherSkyboxMat.HasProperty("_Tint"))
                    _weatherSkyboxMat.SetColor("_Tint", p.SkyTint);
                if (_weatherSkyboxMat.HasProperty("_Exposure"))
                    _weatherSkyboxMat.SetFloat("_Exposure", p.SkyExposure);
                if (_weatherSkyboxMat.HasProperty("_FogMult"))
                    _weatherSkyboxMat.SetFloat("_FogMult", p.SkyFogMult);
                RenderSettings.skybox = _weatherSkyboxMat;
            }

            if (_skyboxRenderer != null)
                _skyboxRenderer.GradientColor = p.HorizonGradient;

            for (int i = 0; i < _cloudMaterials.Count; i++)
            {
                var mat = _cloudMaterials[i];
                if (mat == null) continue;
                mat.SetColor(_cloudColorProps[i], p.CloudTint);
            }

            for (int i = 0; i < _outdoorLights.Count; i++)
            {
                var l = _outdoorLights[i];
                if (l == null) continue;
                l.color = Color.Lerp(_baseLightColors[i], p.SunColor, p.SunLerp);
                l.intensity = _baseLightIntensities[i] * p.SunIntensityScale;
            }
        }

        private void MaintainAtmosphere()
        {
            // Never overwrite custom zone fog/sky while the player is inside Reddington or isolated in Orindian B2
            if (World.ReddingtonZoneController.IsInReddington || Orindia.B2WorldIsolator.IsIsolated)
                return;

            // Keep our weather applied if Blue Prince's /DAY or /DAY/SYNKA PROJECT FSM tweens time-of-day
            if (_weatherSkyboxMat != null && RenderSettings.skybox != _weatherSkyboxMat)
                RenderSettings.skybox = _weatherSkyboxMat;

            if (RenderSettings.fog != _activeProfile.FogEnabled)
                RenderSettings.fog = _activeProfile.FogEnabled;
            if (RenderSettings.fogMode != _activeProfile.FogMode)
                RenderSettings.fogMode = _activeProfile.FogMode;
            if (Mathf.Abs(RenderSettings.fogDensity - _activeProfile.FogDensity) > 0.0005f)
                RenderSettings.fogDensity = _activeProfile.FogDensity;
            if (Vector4.Distance(RenderSettings.fogColor, _activeProfile.FogColor) > 0.015f)
                RenderSettings.fogColor = _activeProfile.FogColor;

            if (_skyboxRenderer != null && Vector4.Distance(_skyboxRenderer.GradientColor, _activeProfile.HorizonGradient) > 0.015f)
                _skyboxRenderer.GradientColor = _activeProfile.HorizonGradient;

            for (int i = 0; i < _cloudMaterials.Count; i++)
            {
                var mat = _cloudMaterials[i];
                if (mat == null) continue;
                string prop = _cloudColorProps[i];
                if (Vector4.Distance(mat.GetColor(prop), _activeProfile.CloudTint) > 0.015f)
                    mat.SetColor(prop, _activeProfile.CloudTint);
            }
        }

        private void DestroyRuntimeWeatherObjects()
        {
            if (_particleHost != null)
            {
                Object.Destroy(_particleHost);
                _particleHost = null;
                _particleSystem = null;
            }
            if (_indoorRoofBlockerRoot != null)
            {
                Object.Destroy(_indoorRoofBlockerRoot);
                _indoorRoofBlockerRoot = null;
                _manorRoofBox = null;
                _outerRoomRoofBox = null;
            }
            if (_lightningBoltGo != null)
            {
                Object.Destroy(_lightningBoltGo);
                _lightningBoltGo = null;
            }
            if (_weatherAudioGo != null)
            {
                Object.Destroy(_weatherAudioGo);
                _weatherAudioGo = null;
                _weatherPrimarySrc = null;
                _weatherSecondarySrc = null;
            }
            World.ExpansionAudioService.StopLayeredCue("YellowStormThunder");
            _pendingThunderTime = 0f;
            _pendingThunderDelay = 0f;
            _wasSuppressedIndoors = false;
            _isIndoorsForAudio = false;
            _isInPorchViewRoom = false;
            _nextOverheadRoofProbeAt = 0f;
            _cachedOverheadRoofHit = false;
        }

        private void SpawnWeatherAudioForColor(MoraJaiColor color)
        {
            string primaryClip = null;
            string secondaryClip = null;
            float vol1 = 0f, vol2 = 0f, pitch1 = 1f, pitch2 = 1f;

            switch (color)
            {
                case MoraJaiColor.Purple:
                    primaryClip = "Freezer_melt_loop_II"; vol1 = 0.24f;
                    secondaryClip = "drip loop I";        vol2 = 0.14f;
                    break;
                case MoraJaiColor.Yellow:
                    primaryClip = "ext_blustery_precipice_loop"; vol1 = 0.22f; pitch1 = 0.92f;
                    secondaryClip = "sprinkler ambience";        vol2 = 0.11f; pitch2 = 0.76f;
                    break;
                case MoraJaiColor.Green:
                    primaryClip = "west_path_ext_light_wind"; vol1 = 0.22f;
                    break;
                case MoraJaiColor.Pink:
                    primaryClip = "Wind EXT 1"; vol1 = 0.16f;
                    break;
                case MoraJaiColor.Orange:
                    primaryClip = "ext_blustery_precipice_loop"; vol1 = 0.12f; pitch1 = 0.78f;
                    break;
                case MoraJaiColor.Black:
                    primaryClip = "Cave Wind"; vol1 = 0.16f;
                    break;
                default:
                    return;
            }

            var c1 = World.ExpansionAudioService.GetClip(primaryClip);
            var c2 = !string.IsNullOrEmpty(secondaryClip) ? World.ExpansionAudioService.GetClip(secondaryClip) : null;
            if (c1 == null && c2 == null) return;

            _weatherAudioGo = new GameObject("CotR_WeatherAudioBed");
            _weatherPrimaryBaseVol = vol1;
            _weatherSecondaryBaseVol = vol2;
            _weatherPrimaryBasePitch = pitch1;
            _weatherSecondaryBasePitch = pitch2;

            if (c1 != null)
            {
                var g1 = new GameObject("Primary");
                g1.transform.SetParent(_weatherAudioGo.transform, false);
                _weatherPrimarySrc = g1.AddComponent<AudioSource>();
                _weatherPrimarySrc.clip = c1;
                _weatherPrimarySrc.loop = true;
                _weatherPrimarySrc.spatialBlend = 0f;
                _weatherPrimarySrc.pitch = pitch1;
                _weatherPrimarySrc.volume = vol1;
                World.ExpansionAudioService.BindMixerGroup(_weatherPrimarySrc, World.MixerBus.ExteriorAmbience);
                _weatherPrimarySrc.Play();
            }

            if (c2 != null)
            {
                var g2 = new GameObject("Secondary");
                g2.transform.SetParent(_weatherAudioGo.transform, false);
                _weatherSecondarySrc = g2.AddComponent<AudioSource>();
                _weatherSecondarySrc.clip = c2;
                _weatherSecondarySrc.loop = true;
                _weatherSecondarySrc.spatialBlend = 0f;
                _weatherSecondarySrc.pitch = pitch2;
                _weatherSecondarySrc.volume = vol2;
                World.ExpansionAudioService.BindMixerGroup(_weatherSecondarySrc, World.MixerBus.ExteriorAmbience);
                _weatherSecondarySrc.Play();
            }
        }

        private void UpdateWeatherAudioOcclusion(Vector3 p, bool indoorsForAudio, bool inOpenSkyRoom)
        {
            if (_weatherAudioGo == null) return;

            bool silent = World.ReddingtonZoneController.IsInReddington || IsUndergroundPosition(p);
            bool muffledIndoors = !silent && indoorsForAudio && !inOpenSkyRoom;

            float mult = silent ? 0f : (muffledIndoors ? 0.22f : 1.0f);
            float targetPitch1 = muffledIndoors ? _weatherPrimaryBasePitch * 0.86f : _weatherPrimaryBasePitch;
            float targetPitch2 = muffledIndoors ? _weatherSecondaryBasePitch * 0.86f : _weatherSecondaryBasePitch;
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);

            if (_weatherPrimarySrc != null)
            {
                _weatherPrimarySrc.volume = Mathf.MoveTowards(_weatherPrimarySrc.volume, _weatherPrimaryBaseVol * mult, dt * 0.45f);
                _weatherPrimarySrc.pitch = Mathf.MoveTowards(_weatherPrimarySrc.pitch, targetPitch1, dt * 0.5f);
            }
            if (_weatherSecondarySrc != null)
            {
                _weatherSecondarySrc.volume = Mathf.MoveTowards(_weatherSecondarySrc.volume, _weatherSecondaryBaseVol * mult, dt * 0.45f);
                _weatherSecondarySrc.pitch = Mathf.MoveTowards(_weatherSecondarySrc.pitch, targetPitch2, dt * 0.5f);
            }
        }

        private void EnsureIndoorRoofBlockers()
        {
            if (_indoorRoofBlockerRoot != null)
                Object.Destroy(_indoorRoofBlockerRoot);

            // Overhead non-raycast roof slabs (2m thick, well above room ceilings & unreachable by player)
            // so World-colliding precipitation (Rain, Snow, StormDrizzle, WindPetals) dies at roof height
            // instead of falling through vanilla rooms that lack solid roof colliders!
            _indoorRoofBlockerRoot = new GameObject("CotR_WeatherRoofBlockers");
            _indoorRoofBlockerRoot.layer = 2; // Ignore Raycast

            // 1. 5x9 Manor Roof Slab (X[9.2..60.8], Y[9.5..11.5], Z[9.2..100.8])
            _manorRoofBox = AddRoofBlockerBox(
                _indoorRoofBlockerRoot.transform,
                "RoofBlocker_Manor",
                new Vector3(35.0f, 10.5f, 55.0f),
                new Vector3(51.6f, 2.0f, 91.6f));

            // 2. Room 46 Roof Slab (X[29.5..40.5], Y[9.5..11.5], Z[99.5..110.5])
            AddRoofBlockerBox(
                _indoorRoofBlockerRoot.transform,
                "RoofBlocker_Room46",
                new Vector3(35.0f, 10.5f, 105.0f),
                new Vector3(11.0f, 2.0f, 11.0f));

            // 3. West Path Outer Room Roof Slab (centered at (-33.78, 7.5, 10.12))
            _outerRoomRoofBox = AddRoofBlockerBox(
                _indoorRoofBlockerRoot.transform,
                "RoofBlocker_OuterRoom",
                new Vector3(-33.78f, 7.5f, 10.12f),
                new Vector3(11.2f, 2.0f, 11.2f));
#if INCLUDE_WIP_B2
            if (_outerRoomRoofBox != null && Rooms.TheOublietteLogic.IsOuterRoomOublietteActive)
                _outerRoomRoofBox.enabled = false;
#endif

            // 4. East Garden <-> Belvedere Rock-Cut Tunnel Roof Slab (World X[59.7..64.3], Y[3.4..4.8], Z[91.8..106.2])
            AddRoofBlockerBox(
                _indoorRoofBlockerRoot.transform,
                "RoofBlocker_EastNorthTunnel",
                new Vector3(62.0f, 4.1f, 99.0f),
                new Vector3(4.6f, 1.4f, 14.4f));

            // 5. Belvedere Moon-Dial Gazebo Roof Dome Slab (centered at (35, 5.2, 116))
            AddRoofBlockerBox(
                _indoorRoofBlockerRoot.transform,
                "RoofBlocker_BelvedereGazebo",
                new Vector3(35.0f, 5.2f, 116.0f),
                new Vector3(7.4f, 1.0f, 7.4f));
        }

        private static BoxCollider AddRoofBlockerBox(Transform parent, string name, Vector3 worldCenter, Vector3 size)
        {
            var go = new GameObject(name);
            go.layer = 2; // Ignore Raycast (never intercepts cursor hover)
            go.transform.SetParent(parent, false);
            go.transform.position = worldCenter;
            var bc = go.AddComponent<BoxCollider>();
            bc.isTrigger = false;
            bc.size = size;
            return bc;
        }

        // --------------------------------------------------------------------
        // 3D World-Colliding Weather Particle System
        // --------------------------------------------------------------------
        private void SpawnParticlesForColor(MoraJaiColor color, WeatherParticleMode mode)
        {
            if (mode == WeatherParticleMode.None) return;

            EnsureParticleAssets();

            var host = new GameObject($"CotR_Weather_{color}");
            var player = ExpansionSceneCache.GetPlayerTransform();
            Vector3 basePos = player != null ? player.position : new Vector3(35f, 0f, 12f);
            host.transform.position = basePos + new Vector3(0f, 16f, 0f);

            var ps = host.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = ps.main;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.playOnAwake = true;
            main.loop = true;

            var emission = ps.emission;
            emission.enabled = true;

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Box;

            var vel = ps.velocityOverLifetime;
            vel.enabled = true;
            vel.space = ParticleSystemSimulationSpace.World;

            var col = ps.collision;
            var psr = host.GetComponent<ParticleSystemRenderer>();
            psr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            psr.receiveShadows = false;

            switch (mode)
            {
                case WeatherParticleMode.Rain:
                    main.maxParticles = 750;
                    main.startLifetime = CurveRange(main.startLifetime, 1.1f, 1.55f);
                    main.startSpeed = CurveConst(main.startSpeed, 0f);
                    main.startSize = CurveRange(main.startSize, 0.06f, 0.10f);
                    main.startColor = GradRange(main.startColor,
                        new Color(0.82f, 0.78f, 1.0f, 0.72f),
                        new Color(0.68f, 0.76f, 0.96f, 0.50f));
                    emission.rateOverTime = CurveConst(emission.rateOverTime, 460f);
                    shape.scale = new Vector3(34f, 2f, 34f);
                    vel.x = CurveRange(vel.x, -2.2f, -1.2f);
                    vel.y = CurveRange(vel.y, -23f, -19f);
                    vel.z = CurveRange(vel.z, -1.5f, -0.6f);
                    col.enabled = true;
                    col.type = ParticleSystemCollisionType.World;
                    col.mode = ParticleSystemCollisionMode.Collision3D;
                    col.lifetimeLoss = CurveConst(col.lifetimeLoss, 1.0f);
                    col.bounce = CurveConst(col.bounce, 0f);
                    psr.renderMode = ParticleSystemRenderMode.Stretch;
                    psr.lengthScale = 6.5f;
                    psr.velocityScale = 0.045f;
                    psr.sharedMaterial = _matRain;
                    break;

                case WeatherParticleMode.StormDrizzle:
                    main.maxParticles = 450;
                    main.startLifetime = CurveRange(main.startLifetime, 1.0f, 1.45f);
                    main.startSpeed = CurveConst(main.startSpeed, 0f);
                    main.startSize = CurveRange(main.startSize, 0.05f, 0.09f);
                    main.startColor = GradRange(main.startColor,
                        new Color(0.86f, 0.90f, 0.96f, 0.55f),
                        new Color(0.72f, 0.78f, 0.88f, 0.38f));
                    emission.rateOverTime = CurveConst(emission.rateOverTime, 260f);
                    shape.scale = new Vector3(36f, 2f, 36f);
                    vel.x = CurveRange(vel.x, -4.5f, -2.5f);
                    vel.y = CurveRange(vel.y, -22f, -18f);
                    vel.z = CurveRange(vel.z, -2.0f, -0.8f);
                    col.enabled = true;
                    col.type = ParticleSystemCollisionType.World;
                    col.mode = ParticleSystemCollisionMode.Collision3D;
                    col.lifetimeLoss = CurveConst(col.lifetimeLoss, 1.0f);
                    col.bounce = CurveConst(col.bounce, 0f);
                    psr.renderMode = ParticleSystemRenderMode.Stretch;
                    psr.lengthScale = 5.5f;
                    psr.velocityScale = 0.04f;
                    psr.sharedMaterial = _matRain;
                    break;

                case WeatherParticleMode.Snow:
                    main.maxParticles = 850;
                    main.startLifetime = CurveRange(main.startLifetime, 5.5f, 8.0f);
                    main.startSpeed = CurveConst(main.startSpeed, 0f);
                    main.startSize = CurveRange(main.startSize, 0.07f, 0.16f);
                    main.startColor = GradRange(main.startColor,
                        new Color(0.80f, 0.86f, 0.92f, 0.82f),
                        new Color(0.68f, 0.76f, 0.86f, 0.62f));
                    emission.rateOverTime = CurveConst(emission.rateOverTime, 135f);
                    shape.scale = new Vector3(42f, 4f, 42f);
                    vel.x = CurveRange(vel.x, -1.4f, 1.4f);
                    vel.y = CurveRange(vel.y, -3.0f, -1.8f);
                    vel.z = CurveRange(vel.z, -1.4f, 1.4f);
                    var snowNoise = ps.noise;
                    snowNoise.enabled = true;
                    snowNoise.strength = CurveConst(snowNoise.strength, 0.85f);
                    snowNoise.frequency = 0.45f;
                    col.enabled = true;
                    col.type = ParticleSystemCollisionType.World;
                    col.mode = ParticleSystemCollisionMode.Collision3D;
                    col.lifetimeLoss = CurveConst(col.lifetimeLoss, 1.0f);
                    col.bounce = CurveConst(col.bounce, 0f);
                    psr.renderMode = ParticleSystemRenderMode.Billboard;
                    psr.sharedMaterial = _matSnow;
                    break;

                case WeatherParticleMode.WindPetals:
                    main.maxParticles = 360;
                    main.startLifetime = CurveRange(main.startLifetime, 3.8f, 6.0f);
                    main.startSpeed = CurveConst(main.startSpeed, 0f);
                    main.startSize = CurveRange(main.startSize, 0.14f, 0.26f);
                    main.startRotation = CurveRange(main.startRotation, 0f, 6.28f);
                    main.startColor = GradRange(main.startColor,
                        new Color(0.56f, 0.88f, 0.52f, 0.90f),
                        new Color(0.94f, 0.74f, 0.80f, 0.85f));
                    emission.rateOverTime = CurveConst(emission.rateOverTime, 65f);
                    shape.scale = new Vector3(36f, 10f, 36f);
                    vel.x = CurveRange(vel.x, 6.5f, 10.5f);
                    vel.y = CurveRange(vel.y, -1.2f, 0.4f);
                    vel.z = CurveRange(vel.z, -2.5f, 2.5f);
                    var rot = ps.rotationOverLifetime;
                    rot.enabled = true;
                    rot.z = CurveRange(rot.z, -3.5f, 3.5f);
                    var windNoise = ps.noise;
                    windNoise.enabled = true;
                    windNoise.strength = CurveConst(windNoise.strength, 1.4f);
                    windNoise.frequency = 0.55f;
                    col.enabled = true;
                    col.type = ParticleSystemCollisionType.World;
                    col.mode = ParticleSystemCollisionMode.Collision3D;
                    col.lifetimeLoss = CurveConst(col.lifetimeLoss, 1.0f);
                    psr.renderMode = ParticleSystemRenderMode.Billboard;
                    psr.sharedMaterial = _matPetal;
                    break;

                case WeatherParticleMode.HeatMotes:
                    main.maxParticles = 240;
                    main.startLifetime = CurveRange(main.startLifetime, 4.0f, 6.5f);
                    main.startSpeed = CurveConst(main.startSpeed, 0f);
                    main.startSize = CurveRange(main.startSize, 0.10f, 0.22f);
                    main.startColor = GradRange(main.startColor,
                        new Color(0.94f, 0.78f, 0.70f, 0.40f),
                        new Color(0.90f, 0.68f, 0.74f, 0.26f));
                    emission.rateOverTime = CurveConst(emission.rateOverTime, 42f);
                    shape.scale = new Vector3(32f, 6f, 32f);
                    vel.x = CurveRange(vel.x, -0.6f, 0.6f);
                    vel.y = CurveRange(vel.y, 0.55f, 1.35f);
                    vel.z = CurveRange(vel.z, -0.6f, 0.6f);
                    col.enabled = false;
                    psr.renderMode = ParticleSystemRenderMode.Billboard;
                    psr.sharedMaterial = _matSnow;
                    break;

                case WeatherParticleMode.BlackMist:
                    main.maxParticles = 140;
                    main.startLifetime = CurveRange(main.startLifetime, 5.5f, 8.5f);
                    main.startSpeed = CurveConst(main.startSpeed, 0f);
                    main.startSize = CurveRange(main.startSize, 4.5f, 8.5f);
                    main.startRotation = CurveRange(main.startRotation, 0f, 6.28f);
                    main.startColor = GradRange(main.startColor,
                        new Color(0.08f, 0.10f, 0.14f, 0.34f),
                        new Color(0.14f, 0.16f, 0.22f, 0.22f));
                    emission.rateOverTime = CurveConst(emission.rateOverTime, 22f);
                    shape.scale = new Vector3(36f, 5f, 36f);
                    vel.x = CurveRange(vel.x, -1.2f, 1.2f);
                    vel.y = CurveRange(vel.y, -0.15f, 0.25f);
                    vel.z = CurveRange(vel.z, -1.2f, 1.2f);
                    col.enabled = false;
                    psr.renderMode = ParticleSystemRenderMode.Billboard;
                    psr.sharedMaterial = _matMist;
                    break;

                case WeatherParticleMode.SubtleSparkle:
                    main.maxParticles = 160;
                    main.startLifetime = CurveRange(main.startLifetime, 4.0f, 6.5f);
                    main.startSpeed = CurveConst(main.startSpeed, 0f);
                    main.startSize = CurveRange(main.startSize, 0.08f, 0.16f);
                    Color cA = color == MoraJaiColor.Red
                        ? new Color(0.88f, 0.54f, 0.52f, 0.44f)
                        : new Color(0.62f, 0.80f, 0.96f, 0.44f);
                    Color cB = color == MoraJaiColor.Red
                        ? new Color(0.78f, 0.40f, 0.44f, 0.26f)
                        : new Color(0.76f, 0.88f, 0.96f, 0.26f);
                    main.startColor = GradRange(main.startColor, cA, cB);
                    emission.rateOverTime = CurveConst(emission.rateOverTime, 28f);
                    shape.scale = new Vector3(34f, 10f, 34f);
                    vel.x = CurveRange(vel.x, -0.6f, 0.6f);
                    vel.y = CurveRange(vel.y, 0.25f, 0.85f);
                    vel.z = CurveRange(vel.z, -0.6f, 0.6f);
                    col.enabled = false;
                    psr.renderMode = ParticleSystemRenderMode.Billboard;
                    psr.sharedMaterial = _matSnow;
                    break;
            }

            // Place overhead Manor/Room 46/Outer Room roof blockers so World-colliding precipitation never falls through ceilings
            EnsureIndoorRoofBlockers();

            EvaluateIndoorParticleState(basePos, out bool startSuppressed, out bool startOpenSky, out bool startIndoorsAudio, out bool startPorchView);
            _isIndoorsForAudio = startIndoorsAudio;
            _isInPorchViewRoom = startPorchView;
            if (_manorRoofBox != null)
                _manorRoofBox.enabled = !startOpenSky;
            if (_outerRoomRoofBox != null)
#if INCLUDE_WIP_B2
                _outerRoomRoofBox.enabled = !Rooms.TheOublietteLogic.IsOuterRoomOublietteActive;
#else
                _outerRoomRoofBox.enabled = true;
#endif

            if (startSuppressed)
            {
                emission.enabled = false;
                _wasSuppressedIndoors = true;
                ps.Play();
            }
            else
            {
                // Pre-warm by simulating 2 seconds immediately so weather is visibly active the instant it triggers outdoors
                _wasSuppressedIndoors = false;
                ps.Simulate(2.2f, true, true);
                ps.Play();
            }

            _particleHost = host;
            _particleSystem = ps;
        }

        private static ParticleSystem.MinMaxCurve CurveConst(ParticleSystem.MinMaxCurve c, float val)
        {
            c.mode = ParticleSystemCurveMode.Constant;
            c.constant = val;
            return c;
        }

        private static ParticleSystem.MinMaxCurve CurveRange(ParticleSystem.MinMaxCurve c, float min, float max)
        {
            c.mode = ParticleSystemCurveMode.TwoConstants;
            c.constantMin = min;
            c.constantMax = max;
            return c;
        }

        private static ParticleSystem.MinMaxGradient GradRange(ParticleSystem.MinMaxGradient g, Color min, Color max)
        {
            g.mode = ParticleSystemGradientMode.TwoColors;
            g.colorMin = min;
            g.colorMax = max;
            return g;
        }

        // --------------------------------------------------------------------
        // Yellow Lightning Storm: Sky Bolts + Directional Sun Surge + Screen Flash
        // --------------------------------------------------------------------
        private void UpdateLightning()
        {
            float now = Time.unscaledTime;

            // End active bolt/surge once finished
            if (_lightningBoltGo != null && now >= _lightningFlickerEnd)
            {
                Object.Destroy(_lightningBoltGo);
                _lightningBoltGo = null;
            }

            if (_lightningSurgeEnd > 0f && now >= _lightningSurgeEnd)
            {
                _lightningSurgeEnd = 0f;
                ActiveLightningSurge01 = 0f;
                // Restore storm sun dimming on Mount Holly Estate (Reddington reads ActiveLightningSurge01 directly)
                if (!World.ReddingtonZoneController.IsInReddington)
                {
                    for (int i = 0; i < _outdoorLights.Count; i++)
                    {
                        var l = _outdoorLights[i];
                        if (l == null) continue;
                        l.color = Color.Lerp(_baseLightColors[i], _activeProfile.SunColor, _activeProfile.SunLerp);
                        l.intensity = _baseLightIntensities[i] * _activeProfile.SunIntensityScale;
                    }
                    if (_weatherSkyboxMat != null && _weatherSkyboxMat.HasProperty("_Exposure"))
                        _weatherSkyboxMat.SetFloat("_Exposure", _activeProfile.SkyExposure);
                }
            }

            // Delayed thunder roll 0.6–1.8s after sky lightning flash
            if (_pendingThunderTime > 0f && now >= _pendingThunderTime)
            {
                _pendingThunderTime = 0f;
                var pTf = ExpansionSceneCache.GetPlayerTransform();
                bool undergroundNow = !World.ReddingtonZoneController.IsInReddington && pTf != null && IsUndergroundPosition(pTf.position);
                if (!Orindia.B2WorldIsolator.IsIsolated && !undergroundNow)
                    PlayYellowStormThunder(_pendingThunderDelay, _isIndoorsForAudio || _pendingThunderIndoors);
            }

            if (now < _nextLightningTime) return;
            _nextLightningTime = now + UnityEngine.Random.Range(5.5f, 11.5f);

            // Never flash or fire lightning while underground / isolated in B2 Castle
            if (Orindia.B2WorldIsolator.IsIsolated)
                return;

            bool inReddington = World.ReddingtonZoneController.IsInReddington;
            var player = ExpansionSceneCache.GetPlayerTransform();
            bool underground = !inReddington && player != null && IsUndergroundPosition(player.position);
            if (underground) return;

            bool indoorsNow = _isIndoorsForAudio;

            // 1. Directional sun & skybox exposure flash
            ActiveLightningSurge01 = 1f;
            if (!inReddington)
            {
                for (int i = 0; i < _outdoorLights.Count; i++)
                {
                    var l = _outdoorLights[i];
                    if (l == null) continue;
                    l.color = new Color(1.0f, 0.97f, 0.82f, 1f);
                    l.intensity = Mathf.Max(1.35f, _baseLightIntensities[i] * 3.2f);
                }
                if (_weatherSkyboxMat != null && _weatherSkyboxMat.HasProperty("_Exposure"))
                    _weatherSkyboxMat.SetFloat("_Exposure", 1.85f);
            }

            _lightningSurgeEnd = now + 0.24f;
            _lightningFlickerEnd = now + 0.28f;
            _pendingThunderDelay = UnityEngine.Random.Range(0.6f, 1.8f);
            _pendingThunderTime = now + _pendingThunderDelay;
            _pendingThunderIndoors = indoorsNow;

            // 2. Subtle atmospheric screen flash (outdoors full 0.26; porch-view rooms faint 0.06; closed interiors none)
            if (!indoorsNow)
                NativeBlueprintUi.TriggerScreenFlash(new Color(1.0f, 0.96f, 0.78f, 0.26f), 0.26f);
            else if (_isInPorchViewRoom)
                NativeBlueprintUi.TriggerScreenFlash(new Color(1.0f, 0.96f, 0.78f, 0.06f), 0.20f);

            // 3. Visible jagged 3D lightning bolt across the sky ahead of / around the player
            SpawnSkyLightningBolt(player != null ? player.position : new Vector3(35f, 0f, 12f));
        }

        /// <summary>
        /// Plays a multi-echo rolling thunderclap synthesized strictly from the clean blast shockwave
        /// slice of vanilla `Trading_Post_Dynamite_2` (starting at 5.82s to skip the fuse, and ending
        /// well before 8.3s so zero stone/debris clatter ever enters the tail).
        /// Short flash-to-thunder delays play a crisp overhead clap outdoors; indoors, thunder is
        /// strongly attenuated and softened into a cozy, distant low-pitched rumble through the stone walls.
        /// </summary>
        private void PlayYellowStormThunder(float thunderDelay, bool indoors)
        {
            const string blastClip = "Trading_Post_Dynamite_2";
            float volScale = indoors ? 0.14f : 1.0f;
            float pitchVar = UnityEngine.Random.Range(0.94f, 1.06f) * (indoors ? 0.78f : 1.0f);
            bool closeStrike = !indoors && thunderDelay < 1.15f;

            if (closeStrike)
            {
                _thunderLayers[0] = new World.LayeredSfxLayer(
                    blastClip, 0.00f, 2.40f, 5.82f, 0.54f * volScale, 0.015f, 1.35f, 0.88f * pitchVar, 0.68f * pitchVar);
                _thunderLayers[1] = new World.LayeredSfxLayer(
                    blastClip, 0.50f, 3.35f, 5.98f, 0.35f * volScale, 0.38f,  1.85f, 0.60f * pitchVar, 0.54f * pitchVar);
                _thunderLayers[2] = new World.LayeredSfxLayer(
                    blastClip, 1.40f, 4.70f, 6.20f, 0.23f * volScale, 0.70f,  2.20f, 0.49f * pitchVar, 0.44f * pitchVar);
            }
            else
            {
                float fadeIn0 = indoors ? 0.32f : 0.16f;
                _thunderLayers[0] = new World.LayeredSfxLayer(
                    blastClip, 0.00f, 2.75f, 5.92f, 0.42f * volScale, fadeIn0, 1.60f, 0.68f * pitchVar, 0.54f * pitchVar);
                _thunderLayers[1] = new World.LayeredSfxLayer(
                    blastClip, 0.70f, 3.90f, 6.08f, 0.30f * volScale, 0.50f,   2.05f, 0.54f * pitchVar, 0.48f * pitchVar);
                _thunderLayers[2] = new World.LayeredSfxLayer(
                    blastClip, 1.70f, 5.30f, 6.26f, 0.20f * volScale, 0.80f,   2.40f, 0.46f * pitchVar, 0.42f * pitchVar);
            }

            World.ExpansionAudioService.PlayLayeredCue("YellowStormThunder", _thunderLayers, World.MixerBus.ExteriorAmbience);
        }

        private void SpawnSkyLightningBolt(Vector3 playerPos)
        {
            if (_lightningBoltGo != null)
            {
                Object.Destroy(_lightningBoltGo);
                _lightningBoltGo = null;
            }

            EnsureParticleAssets();

            // Place bolt in front of the player's camera direction (or North/South horizon) 55-95m away
            var cam = ExpansionSceneCache.GetFirstPersonCamera() ?? ExpansionSceneCache.GetPlayerCamera();
            Vector3 fwd = cam != null ? cam.transform.forward : Vector3.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward;
            fwd.Normalize();
            Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);

            float dist = UnityEngine.Random.Range(52f, 92f);
            float side = UnityEngine.Random.Range(-38f, 38f);
            Vector3 baseGround = new Vector3(playerPos.x, playerPos.y, playerPos.z) + fwd * dist + right * side;

            var go = new GameObject("CotR_LightningBolt");
            var lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.positionCount = 10;
            lr.startWidth = 1.6f;
            lr.endWidth = 0.35f;
            lr.startColor = new Color(1.0f, 0.98f, 0.82f, 1f);
            lr.endColor = new Color(0.95f, 0.86f, 0.52f, 0.85f);
            lr.sharedMaterial = _matLightning;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;

            float topY = playerPos.y + 92f;
            float botY = playerPos.y + 6f;
            Vector3 cur = new Vector3(baseGround.x, topY, baseGround.z);
            for (int i = 0; i < 10; i++)
            {
                float t = i / 9f;
                float y = Mathf.Lerp(topY, botY, t);
                if (i > 0 && i < 9)
                {
                    cur.x = baseGround.x + UnityEngine.Random.Range(-6.5f, 6.5f);
                    cur.z = baseGround.z + UnityEngine.Random.Range(-6.5f, 6.5f);
                }
                else
                {
                    cur.x = baseGround.x;
                    cur.z = baseGround.z;
                }
                cur.y = y;
                lr.SetPosition(i, cur);
            }

            _lightningBoltGo = go;
        }

        // --------------------------------------------------------------------
        // Weather Profiles for All 8 Mora-Jai Colors
        // Calibrated for subtle, painterly Mount Holly twilight harmony AND
        // seamless distant-ridge blending (`FogColor` & `HorizonGradient` matched
        // to the Blue_Prince_Skybox_gradient horizon luminance `C_skyMtn` so
        // FogSprite mountain silhouettes behind Reddington never pop or glow).
        // --------------------------------------------------------------------
        private static WeatherProfile GetProfile(MoraJaiColor color)
        {
            switch (color)
            {
                case MoraJaiColor.Purple:
                    return new WeatherProfile
                    {
                        // Subtle twilight violet-indigo rain (Eraja)
                        SkyTint = new Color(0.35f, 0.35f, 0.50f, 1f),
                        SkyExposure = 0.82f,
                        SkyFogMult = 0.50f,
                        HorizonGradient = new Color(0.136f, 0.136f, 0.198f, 1f),
                        CloudTint = new Color(0.58f, 0.58f, 0.70f, 0.62f),
                        FogEnabled = true,
                        FogMode = FogMode.Exponential,
                        FogDensity = 0.0076f,
                        FogColor = new Color(0.140f, 0.140f, 0.204f, 1f),
                        AmbientTint = new Color(0.25f, 0.24f, 0.36f, 1f),
                        AmbientLerp = 0.20f,
                        SunColor = new Color(0.60f, 0.60f, 0.76f, 1f),
                        SunLerp = 0.26f,
                        SunIntensityScale = 0.72f,
                        ParticleMode = WeatherParticleMode.Rain
                    };

                case MoraJaiColor.Orange:
                    return new WeatherProfile
                    {
                        // Subtle crisp alpine winter overcast snowfall (Corarica):
                        // FogColor matched directly to skybox mountain horizon so Reddington ridges blend seamlessly
                        SkyTint = new Color(0.43f, 0.48f, 0.55f, 1f),
                        SkyExposure = 0.86f,
                        SkyFogMult = 0.48f,
                        HorizonGradient = new Color(0.172f, 0.194f, 0.224f, 1f),
                        CloudTint = new Color(0.76f, 0.79f, 0.84f, 0.58f),
                        FogEnabled = true,
                        FogMode = FogMode.Exponential,
                        FogDensity = 0.0066f,
                        FogColor = new Color(0.176f, 0.198f, 0.230f, 1f),
                        AmbientTint = new Color(0.34f, 0.38f, 0.44f, 1f),
                        AmbientLerp = 0.18f,
                        SunColor = new Color(0.74f, 0.78f, 0.84f, 1f),
                        SunLerp = 0.24f,
                        SunIntensityScale = 0.80f,
                        ParticleMode = WeatherParticleMode.Snow
                    };

                case MoraJaiColor.Yellow:
                    return new WeatherProfile
                    {
                        // Brooding storm-slate thunderhead with subtle warm amber undertone (Arch Aries)
                        SkyTint = new Color(0.29f, 0.31f, 0.36f, 1f),
                        SkyExposure = 0.78f,
                        SkyFogMult = 0.52f,
                        HorizonGradient = new Color(0.108f, 0.116f, 0.135f, 1f),
                        CloudTint = new Color(0.48f, 0.50f, 0.55f, 0.64f),
                        FogEnabled = true,
                        FogMode = FogMode.Exponential,
                        FogDensity = 0.0074f,
                        FogColor = new Color(0.112f, 0.120f, 0.140f, 1f),
                        AmbientTint = new Color(0.24f, 0.24f, 0.22f, 1f),
                        AmbientLerp = 0.18f,
                        SunColor = new Color(0.70f, 0.68f, 0.58f, 1f),
                        SunLerp = 0.24f,
                        SunIntensityScale = 0.66f,
                        ParticleMode = WeatherParticleMode.StormDrizzle
                    };

                case MoraJaiColor.Green:
                    return new WeatherProfile
                    {
                        // Subtle sage-teal twilight breeze & drifting petals (Nuance)
                        SkyTint = new Color(0.34f, 0.52f, 0.54f, 1f),
                        SkyExposure = 0.93f,
                        SkyFogMult = 0.45f,
                        HorizonGradient = new Color(0.144f, 0.224f, 0.232f, 1f),
                        CloudTint = new Color(0.78f, 0.87f, 0.85f, 0.56f),
                        FogEnabled = true,
                        FogMode = FogMode.Exponential,
                        FogDensity = 0.0062f,
                        FogColor = new Color(0.150f, 0.232f, 0.240f, 1f),
                        AmbientTint = new Color(0.28f, 0.42f, 0.36f, 1f),
                        AmbientLerp = 0.15f,
                        SunColor = new Color(0.68f, 0.80f, 0.72f, 1f),
                        SunLerp = 0.22f,
                        SunIntensityScale = 1.02f,
                        ParticleMode = WeatherParticleMode.WindPetals
                    };

                case MoraJaiColor.Pink:
                    return new WeatherProfile
                    {
                        // Soft warm rose-quartz twilight heatwave, Bloom-safe & atmospheric (Verra)
                        SkyTint = new Color(0.52f, 0.43f, 0.47f, 1f),
                        SkyExposure = 0.94f,
                        SkyFogMult = 0.46f,
                        HorizonGradient = new Color(0.224f, 0.186f, 0.202f, 1f),
                        CloudTint = new Color(0.84f, 0.74f, 0.76f, 0.56f),
                        FogEnabled = true,
                        FogMode = FogMode.Exponential,
                        FogDensity = 0.0065f,
                        FogColor = new Color(0.228f, 0.190f, 0.206f, 1f),
                        AmbientTint = new Color(0.42f, 0.33f, 0.35f, 1f),
                        AmbientLerp = 0.18f,
                        SunColor = new Color(0.86f, 0.72f, 0.68f, 1f),
                        SunLerp = 0.26f,
                        SunIntensityScale = 1.08f,
                        ParticleMode = WeatherParticleMode.HeatMotes
                    };

                case MoraJaiColor.Black:
                    return new WeatherProfile
                    {
                        // Brooding charcoal-slate dense fog awakening the 4 Orindian braziers (Orinda Aries)
                        SkyTint = new Color(0.14f, 0.16f, 0.21f, 1f),
                        SkyExposure = 0.66f,
                        SkyFogMult = 0.85f,
                        HorizonGradient = new Color(0.050f, 0.058f, 0.076f, 1f),
                        CloudTint = new Color(0.24f, 0.26f, 0.32f, 0.72f),
                        FogEnabled = true,
                        FogMode = FogMode.Exponential,
                        FogDensity = 0.032f,
                        FogColor = new Color(0.052f, 0.060f, 0.078f, 1f),
                        AmbientTint = new Color(0.12f, 0.13f, 0.16f, 1f),
                        AmbientLerp = 0.45f,
                        SunColor = new Color(0.36f, 0.40f, 0.48f, 1f),
                        SunLerp = 0.40f,
                        SunIntensityScale = 0.40f,
                        ParticleMode = WeatherParticleMode.BlackMist
                    };

                case MoraJaiColor.Red:
                    return new WeatherProfile
                    {
                        // Subtle dusky rose-crimson twilight (Fenn Aries) — dignified & painterly, never neon crimson
                        SkyTint = new Color(0.46f, 0.35f, 0.39f, 1f),
                        SkyExposure = 0.88f,
                        SkyFogMult = 0.48f,
                        HorizonGradient = new Color(0.190f, 0.145f, 0.162f, 1f),
                        CloudTint = new Color(0.72f, 0.58f, 0.60f, 0.56f),
                        FogEnabled = true,
                        FogMode = FogMode.Exponential,
                        FogDensity = 0.0065f,
                        FogColor = new Color(0.194f, 0.148f, 0.166f, 1f),
                        AmbientTint = new Color(0.32f, 0.22f, 0.24f, 1f),
                        AmbientLerp = 0.16f,
                        SunColor = new Color(0.76f, 0.58f, 0.56f, 1f),
                        SunLerp = 0.24f,
                        SunIntensityScale = 0.90f,
                        ParticleMode = WeatherParticleMode.SubtleSparkle
                    };

                case MoraJaiColor.Blue:
                default:
                    return new WeatherProfile
                    {
                        // Crisp cerulean clear twilight (Mount Holly) — gently deepened from vanilla baseline
                        SkyTint = new Color(0.33f, 0.51f, 0.70f, 1f),
                        SkyExposure = 0.94f,
                        SkyFogMult = 0.44f,
                        HorizonGradient = new Color(0.138f, 0.222f, 0.315f, 1f),
                        CloudTint = new Color(0.80f, 0.87f, 0.94f, 0.56f),
                        FogEnabled = true,
                        FogMode = FogMode.Exponential,
                        FogDensity = 0.0060f,
                        FogColor = new Color(0.148f, 0.236f, 0.334f, 1f),
                        AmbientTint = new Color(0.26f, 0.38f, 0.54f, 1f),
                        AmbientLerp = 0.14f,
                        SunColor = new Color(0.68f, 0.80f, 0.94f, 1f),
                        SunLerp = 0.22f,
                        SunIntensityScale = 1.00f,
                        ParticleMode = WeatherParticleMode.SubtleSparkle
                    };
            }
        }

        // --------------------------------------------------------------------
        // Procedural Crisp Cel-Friendly Particle Textures & Non-Pink Shaders
        // --------------------------------------------------------------------
        private static void EnsureParticleAssets()
        {
            if (_matRain != null && _matSnow != null && _matPetal != null && _matMist != null && _matLightning != null)
                return;

            // Guaranteed built-in / sharedassets2 shaders (never pink!)
            Shader alphaShader = Shader.Find("Sprites/Default")
                ?? Shader.Find("Legacy Shaders/Particles/Additive")
                ?? Shader.Find("Particles/Standard Surface")
                ?? Shader.Find("Unlit/Color");

            Shader addShader = Shader.Find("Legacy Shaders/Particles/Additive")
                ?? Shader.Find("Mobile/Particles/Additive")
                ?? alphaShader;

            if (_texRain == null) _texRain = CreateRainTexture();
            if (_texSnow == null) _texSnow = CreateCircleTexture(32, softEdge: 0.35f);
            if (_texPetal == null) _texPetal = CreatePetalTexture();
            if (_texMist == null) _texMist = CreateCircleTexture(64, softEdge: 0.88f);

            if (_matRain == null)
                _matRain = MakeParticleMat("CotR_Mat_Rain", alphaShader, _texRain, Color.white);
            if (_matSnow == null)
                _matSnow = MakeParticleMat("CotR_Mat_Snow", alphaShader, _texSnow, Color.white);
            if (_matPetal == null)
                _matPetal = MakeParticleMat("CotR_Mat_Petal", alphaShader, _texPetal, Color.white);
            if (_matMist == null)
                _matMist = MakeParticleMat("CotR_Mat_Mist", alphaShader, _texMist, Color.white);
            if (_matLightning == null)
                _matLightning = MakeParticleMat("CotR_Mat_Lightning", addShader, Texture2D.whiteTexture, new Color(1.0f, 0.97f, 0.82f, 1f));
        }

        private static Material MakeParticleMat(string name, Shader shader, Texture2D tex, Color tint)
        {
            var mat = new Material(shader)
            {
                name = name,
                mainTexture = tex,
                color = tint,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            if (mat.HasProperty("_TintColor"))
                mat.SetColor("_TintColor", tint);
            return mat;
        }

        private static Texture2D CreateRainTexture()
        {
            const int w = 16;
            const int h = 64;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            var px = new Color[w * h];
            for (int y = 0; y < h; y++)
            {
                float ny = (y + 0.5f) / h; // 0 = bottom, 1 = top tail
                float vFade = Mathf.Sin(ny * Mathf.PI);
                for (int x = 0; x < w; x++)
                {
                    float nx = Mathf.Abs(((x + 0.5f) / w) * 2f - 1f);
                    float hFade = Mathf.Clamp01(1f - nx * 1.45f);
                    float a = hFade * hFade * vFade;
                    px[y * w + x] = new Color(1f, 1f, 1f, a);
                }
            }
            tex.SetPixels(px);
            tex.Apply();
            return tex;
        }

        private static Texture2D CreateCircleTexture(int size, float softEdge)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            var px = new Color[size * size];
            float inner = Mathf.Clamp01(1f - softEdge);
            for (int y = 0; y < size; y++)
            {
                float dy = ((y + 0.5f) / size) * 2f - 1f;
                for (int x = 0; x < size; x++)
                {
                    float dx = ((x + 0.5f) / size) * 2f - 1f;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    float a = d <= inner ? 1f : Mathf.Clamp01(1f - (d - inner) / Mathf.Max(0.01f, 1f - inner));
                    a *= a;
                    px[y * size + x] = new Color(1f, 1f, 1f, a);
                }
            }
            tex.SetPixels(px);
            tex.Apply();
            return tex;
        }

        private static Texture2D CreatePetalTexture()
        {
            const int size = 32;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            var px = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                float ny = ((y + 0.5f) / size) * 2f - 1f;
                for (int x = 0; x < size; x++)
                {
                    float nx = ((x + 0.5f) / size) * 2f - 1f;
                    // Almond leaf/petal silhouette
                    float halfW = (1f - ny * ny) * 0.55f;
                    float a = (Mathf.Abs(ny) <= 0.92f && Mathf.Abs(nx) <= halfW) ? 1f : 0f;
                    px[y * size + x] = new Color(1f, 1f, 1f, a);
                }
            }
            tex.SetPixels(px);
            tex.Apply();
            return tex;
        }
    }
}
