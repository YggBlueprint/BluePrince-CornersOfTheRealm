using System;
using BluePrinceRooms;
using Il2Cpp;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// Subtle Act 1 atmospheric foreshadowing of Simon's Reddington/Curse arc (Priority 62):
    /// The first time the player enters the Kitchen each day, a freshly poured, gently steaming
    /// porcelain teacup & saucer sits on the Kitchen counter — reused directly from vanilla Blue Prince
    /// meshes (`Coffe Cup` + `Plate`) with native Bequest cel-shading and outlines.
    /// Once the player leaves the Kitchen and moves a few rooms away (~3 rooms), the teacup
    /// silently disappears with zero sound, toast, or HUD message — leaving the counter eerily bare
    /// if the player returns later that day.
    /// </summary>
    public sealed class KitchenTeacupAnomaly : IExpansionModule
    {
        public string Name => "Kitchen Steaming Teacup Anomaly";
        public int Priority => 62;

        private const string TeacupObjectName = "CotR_KitchenSteamingTeacup";

        // Cached once per process (cached once per process)
        private static Mesh _cachedCupMesh;
        private static Mesh _cachedCupOutline;
        private static Mesh _cachedPlateMesh;
        private static Mesh _cachedPlateOutline;
        private static Material _porcelainMat;
        private static Material _teaSurfaceMat;
        private static Material _steamParticleMat;
        private static Texture2D _steamWispTex;
        private static bool _vanillaMeshesAttempted;

        // Per-day state
        private static KitchenTeacupAnomaly _instance;
        private GameObject _teacupGo;
        private Vector3 _kitchenCenter;
        private bool _teacupSpawnedToday;
        private bool _teacupVanishedToday;
        private bool _pendingSpawnInKitchen;
        private int _roomsMovedSinceKitchen;
        private float _nextSpawnRetryAt;

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
            ExpansionRegistry.DraftedRoomChanged += OnDraftedRoomChanged;
        }

#if DEBUG
        public static bool DebugSpawnInKitchenTransform(Transform kitchenRoot)
        {
            if (_instance == null || kitchenRoot == null) return false;
            return _instance.SpawnTeacupAtKitchenRoot(kitchenRoot);
        }
#endif

        public void OnNewDay(int dayNumber)
        {
            CleanupTeacup();
            _kitchenCenter = Vector3.zero;
            _teacupSpawnedToday = false;
            _teacupVanishedToday = false;
            _pendingSpawnInKitchen = false;
            _roomsMovedSinceKitchen = 0;
            _nextSpawnRetryAt = 0f;
        }

        private void CleanupTeacup()
        {
            if (_teacupGo != null)
            {
                Object.Destroy(_teacupGo);
                _teacupGo = null;
            }
        }

        private void OnDraftedRoomChanged(string roomName)
        {
            try
            {
                if (_teacupVanishedToday) return;
                if (string.IsNullOrEmpty(roomName)) return;

                bool isKitchen = roomName.IndexOf("Kitchen", StringComparison.OrdinalIgnoreCase) >= 0;

                if (isKitchen)
                {
                    if (!_teacupSpawnedToday)
                    {
                        _pendingSpawnInKitchen = true;
                        _nextSpawnRetryAt = Time.unscaledTime + 0.18f;
                    }
                    else
                    {
                        // Player stepped back into Kitchen before wandering far enough away
                        _roomsMovedSinceKitchen = 0;
                    }
                    return;
                }

                // Player moved to a non-Kitchen room
                _pendingSpawnInKitchen = false;
                if (!_teacupSpawnedToday || _teacupGo == null) return;

                _roomsMovedSinceKitchen++;
                CheckAndVanishIfFarEnough();
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[KitchenTeacupAnomaly] Room change note: {ex.Message}");
            }
        }

        public void OnUpdate()
        {
            if (GridManager.Instance == null || _teacupVanishedToday) return;

            try
            {
                float now = Time.unscaledTime;
                if (!_teacupSpawnedToday && now >= _nextSpawnRetryAt)
                {
                    _nextSpawnRetryAt = now + (_pendingSpawnInKitchen ? 0.35f : 0.60f);
                    var lr = GridManager.Instance.LastRoom;
                    if (lr != null && lr.name != null &&
                        lr.name.IndexOf("Kitchen", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        _pendingSpawnInKitchen = true;
                        TrySpawnTeacupInCurrentKitchen();
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[KitchenTeacupAnomaly] OnUpdate note: {ex.Message}");
            }
        }


        private void CheckAndVanishIfFarEnough()
        {
            if (!_teacupSpawnedToday || _teacupVanishedToday || _teacupGo == null) return;

            var player = ExpansionSceneCache.GetPlayerTransform();
            float horizDist = 0f;
            if (player != null)
            {
                Vector3 dp = player.position - _kitchenCenter;
                dp.y = 0f;
                horizDist = dp.magnitude;
            }

            // Vanish silently once the player has walked ~3 rooms away (either 3 room transitions
            // with >= 16m separation, or >= 26m straight-line distance — ~2.6+ manor tiles away).
            if ((_roomsMovedSinceKitchen >= 3 && horizDist >= 16.0f) || horizDist >= 26.0f)
            {
                CleanupTeacup();
                _teacupVanishedToday = true;
                ExpansionCore.DebugInfo(
                    $"[KitchenTeacupAnomaly] Teacup silently vanished after player moved {_roomsMovedSinceKitchen} room(s) ({horizDist:F1}m) from Kitchen.");
            }
        }

        private void TrySpawnTeacupInCurrentKitchen()
        {
            var gm = GridManager.Instance;
            if (gm == null || gm.LastRoom == null) return;

            string rName = ExpansionSceneCache.GetCurrentRoomName();
            if (rName.IndexOf("Kitchen", StringComparison.OrdinalIgnoreCase) < 0)
            {
                _pendingSpawnInKitchen = false;
                return;
            }

            Transform kitchenRoot = gm.LastRoom.transform;
            if (kitchenRoot == null) return;
            SpawnTeacupAtKitchenRoot(kitchenRoot);
        }

        private bool SpawnTeacupAtKitchenRoot(Transform kitchenRoot)
        {
            if (kitchenRoot == null) return false;

            // Avoid duplicate if somehow already attached
            Transform cullRoot = kitchenRoot.Find("_CULLABLE") ?? kitchenRoot;
            var existing = cullRoot.Find(TeacupObjectName) ?? kitchenRoot.Find(TeacupObjectName);
            if (existing != null)
            {
                _teacupGo = existing.gameObject;
                _kitchenCenter = kitchenRoot.position;
                _teacupSpawnedToday = true;
                _pendingSpawnInKitchen = false;
                return true;
            }

            if (!ResolveKitchenCounterSpot(kitchenRoot, out Vector3 worldSpot, out bool usingEastTeapotCounter))
                return false;

            EnsureVanillaMeshesAndMaterials(kitchenRoot);
            if (_cachedCupMesh == null)
                return false;

            var root = new GameObject(TeacupObjectName);
            root.transform.SetParent(cullRoot, false);
            root.transform.position = worldSpot;
            root.transform.rotation = kitchenRoot.rotation * Quaternion.Euler(0f, 38f, 0f);

            // Match the East counter / Kitchen tile's active runtime Light Group layer so room lights illuminate the teacup!
            int lightLayer = ResolveRoomLightLayer(kitchenRoot, usingEastTeapotCounter);
            int noLightLayer = LayerMask.NameToLayer("NO LIGHT");
            var outlineMat = TravelMementoDisplay.FindNativeMaterial(kitchenRoot, "Outline");

            // 1. Vanilla porcelain saucer (`Plate` scaled neatly beneath the teacup)
            float cupBaseY = 0f;
            if (_cachedPlateMesh != null)
            {
                var saucer = new GameObject("Saucer");
                if (lightLayer >= 0) saucer.layer = lightLayer;
                saucer.transform.SetParent(root.transform, false);
                Vector3 plateSize = _cachedPlateMesh.bounds.size;
                float plateScale = plateSize.x > 0.05f ? (0.205f / plateSize.x) : 0.78f;
                saucer.transform.localScale = new Vector3(plateScale, plateScale * 1.15f, plateScale);
                float minPlateY = _cachedPlateMesh.bounds.min.y * saucer.transform.localScale.y;
                saucer.transform.localPosition = new Vector3(0f, -minPlateY + 0.001f, 0f);
                saucer.AddComponent<MeshFilter>().sharedMesh = _cachedPlateMesh;
                saucer.AddComponent<MeshRenderer>().sharedMaterial = _porcelainMat;

                if (_cachedPlateOutline != null && outlineMat != null)
                {
                    var outGo = new GameObject("OUT_Saucer");
                    if (noLightLayer >= 0) outGo.layer = noLightLayer;
                    outGo.transform.SetParent(saucer.transform, false);
                    outGo.AddComponent<MeshFilter>().sharedMesh = _cachedPlateOutline;
                    outGo.AddComponent<MeshRenderer>().sharedMaterial = outlineMat;
                }
                cupBaseY = Mathf.Max(0.009f, (_cachedPlateMesh.bounds.max.y - _cachedPlateMesh.bounds.min.y) * saucer.transform.localScale.y * 0.72f);
            }

            // 2. Vanilla porcelain teacup (`Coffe Cup` scaled cleanly to a readable afternoon teacup)
            var cup = new GameObject("Teacup");
            if (lightLayer >= 0) cup.layer = lightLayer;
            cup.transform.SetParent(root.transform, false);
            Vector3 cupSize = _cachedCupMesh.bounds.size;
            float cupScale = cupSize.y > 0.05f ? (0.120f / cupSize.y) : 0.58f;
            cup.transform.localScale = Vector3.one * cupScale;
            float minCupY = _cachedCupMesh.bounds.min.y * cupScale;
            cup.transform.localPosition = new Vector3(0f, cupBaseY - minCupY, 0f);
            cup.AddComponent<MeshFilter>().sharedMesh = _cachedCupMesh;
            cup.AddComponent<MeshRenderer>().sharedMaterial = _porcelainMat;

            if (_cachedCupOutline != null && outlineMat != null)
            {
                var outCup = new GameObject("OUT_Teacup");
                if (noLightLayer >= 0) outCup.layer = noLightLayer;
                outCup.transform.SetParent(cup.transform, false);
                outCup.AddComponent<MeshFilter>().sharedMesh = _cachedCupOutline;
                outCup.AddComponent<MeshRenderer>().sharedMaterial = outlineMat;
            }

            // 3. Subtle dark amber hot tea surface disc tucked just below the cup rim
            float cupTopY = cupBaseY + cupSize.y * cupScale;
            float teaRadius = Mathf.Clamp(Mathf.Min(cupSize.x, cupSize.z) * cupScale * 0.34f, 0.028f, 0.046f);
            var teaDisc = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            teaDisc.name = "TeaLiquid";
            if (lightLayer >= 0) teaDisc.layer = lightLayer;
            teaDisc.transform.SetParent(root.transform, false);
            teaDisc.transform.localPosition = new Vector3(0f, cupTopY - 0.018f, 0f);
            teaDisc.transform.localScale = new Vector3(teaRadius * 2f, 0.003f, teaRadius * 2f);
            var tdCol = teaDisc.GetComponent<Collider>();
            if (tdCol != null) Object.Destroy(tdCol);
            var tdMr = teaDisc.GetComponent<MeshRenderer>();
            if (tdMr != null)
            {
                tdMr.sharedMaterial = _teaSurfaceMat;
                tdMr.shadowCastingMode = ShadowCastingMode.Off;
            }

            // 4. Delicate curling wisps of fresh rising steam + quiet porcelain arrival chime (no noisy drip loop)
            AttachGentleSteam(root.transform, new Vector3(0f, cupTopY - 0.005f, 0f));
            ExpansionAudioService.PlayOneShot3D("Glassy 1", worldSpot, 0.14f, 1.12f, maxDist: 6.0f, MixerBus.BackgroundFx);

            _teacupGo = root;
            _kitchenCenter = kitchenRoot.position;
            _teacupSpawnedToday = true;
            _pendingSpawnInKitchen = false;
            _roomsMovedSinceKitchen = 0;

            ExpansionCore.DebugInfo($"[KitchenTeacupAnomaly] Placed fresh steaming teacup in Kitchen at {worldSpot}.");
            return true;
        }

        /// <summary>
        /// Verified ground-truth tabletop coordinates from Blue Prince's `Kitchen` SMC meshes:
        /// 1. Primary (`E Wall NO Winwdows/Baked - Layer 2/_Combined Mesh [Layer 2 NWEW - Cast Recieve]`):
        ///    East countertop spans X=[2.802, 3.538], Z=[-3.042, -0.904], exact top surface Y = 1.051m.
        ///    The vanilla Kitchen teapot sits on this counter at X=[3.183, 3.412], Z=[-1.634, -1.161]
        ///    (body centered ~3.30, -1.43, spout pointing +Z to -1.161), with zero other props or pickup spawns.
        ///    Spot (3.10, 1.051, -1.78) places the teacup neatly right beside the teapot (~0.40m center-to-center,
        ///    ~0.16m saucer-to-teapot gap) and unobstructed from both Kitchen entryways.
        /// 2. Fallback (only if Kitchen is drafted on the East Wing edge so `E Wall Winwdows` replaces the East counter):
        ///    Permanent NW counter (`Layer 2 - Cast Recieve`, X=[-3.27, -2.06], Z=[+1.47, +2.69], Y = 1.071m).
        /// </summary>
        private static readonly Vector3 VerifiedEastTeapotCounterLocalSpot = new Vector3(3.10f, 1.051f, -1.78f);
        private static readonly Vector3 VerifiedNwFallbackCounterLocalSpot = new Vector3(-2.60f, 1.071f, 2.10f);

        private static bool ResolveKitchenCounterSpot(Transform kitchenRoot, out Vector3 worldSpot, out bool usingEastTeapotCounter)
        {
            if (kitchenRoot == null)
            {
                worldSpot = Vector3.zero;
                usingEastTeapotCounter = false;
                return false;
            }

            // If Kitchen's East wall was swapped to exterior windows (YWEW active, NWEW inactive),
            // the East counter & teapot are not present in this draft — fall back to the permanent NW counter.
            Transform nwew = kitchenRoot.Find("_CULLABLE/_Non Static/Window Swap/E Wall NO Winwdows");
            Transform ywew = kitchenRoot.Find("_CULLABLE/_Non Static/Window Swap/E Wall Winwdows");
            bool eastWindowReplacesCounter =
                ywew != null && ywew.gameObject.activeInHierarchy &&
                (nwew == null || !nwew.gameObject.activeInHierarchy);

            usingEastTeapotCounter = !eastWindowReplacesCounter;
            Vector3 localSpot = usingEastTeapotCounter
                ? VerifiedEastTeapotCounterLocalSpot
                : VerifiedNwFallbackCounterLocalSpot;

            // Transform verified Kitchen counter local coordinates into world space
            // (handles all 4 Kitchen rotations automatically via TransformPoint!).
            worldSpot = kitchenRoot.TransformPoint(localSpot);
            return true;
        }

        private static int ResolveRoomLightLayer(Transform kitchenRoot, bool preferEastCounterLayer)
        {
            if (kitchenRoot != null)
            {
                // Prefer the exact Light Layer used by the East counter & teapot (`Baked - Layer 2`) so shading matches seamlessly
                if (preferEastCounterLayer)
                {
                    var eastLayer = kitchenRoot.Find("_CULLABLE/_Non Static/Window Swap/E Wall NO Winwdows/Baked - Layer 2");
                    if (eastLayer != null)
                    {
                        var eastRenderers = eastLayer.GetComponentsInChildren<MeshRenderer>(true);
                        for (int i = 0; i < eastRenderers.Length; i++)
                        {
                            var r = eastRenderers[i];
                            if (r == null) continue;
                            string ln = LayerMask.LayerToName(r.gameObject.layer) ?? "";
                            if (ln.StartsWith("Light Layer", StringComparison.OrdinalIgnoreCase))
                                return r.gameObject.layer;
                        }
                    }
                }

                var staticRoot = kitchenRoot.Find("_CULLABLE/Static/Baked/Layer 2")
                    ?? kitchenRoot.Find("_CULLABLE/Static")
                    ?? kitchenRoot.Find("_CULLABLE")
                    ?? kitchenRoot;
                var renderers = staticRoot.GetComponentsInChildren<MeshRenderer>(true);
                for (int i = 0; i < renderers.Length; i++)
                {
                    var r = renderers[i];
                    if (r == null) continue;
                    string ln = LayerMask.LayerToName(r.gameObject.layer) ?? "";
                    if (ln.StartsWith("Light Layer", StringComparison.OrdinalIgnoreCase))
                        return r.gameObject.layer;
                }
            }
            return LayerMask.NameToLayer("Light Layer 1");
        }

        private static void EnsureVanillaMeshesAndMaterials(Transform hintRoot)
        {
            if (!_vanillaMeshesAttempted)
            {
                _vanillaMeshesAttempted = true;
                var enginesGo = ExpansionSceneCache.GetRoomEngines();
                Transform engines = enginesGo != null ? enginesGo.transform : null;
                if (engines != null)
                {
                    (_cachedCupMesh, _cachedCupOutline) = GameBridge.LoadVanillaMesh(engines, "Billiard Room", "Coffe Cup");
                    (_cachedPlateMesh, _cachedPlateOutline) = GameBridge.LoadVanillaMesh(engines, "Dining Room", "Plate");
                }
            }

            if (_porcelainMat == null)
            {
                var master = TravelMementoDisplay.FindNativeMaterial(hintRoot, "Bequest__MasterMaterial");
                if (master != null)
                {
                    _porcelainMat = new Material(master)
                    {
                        name = "CotR_KitchenTeacupPorcelain",
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                    var tex = CreateSolidTexture(new Color(0.95f, 0.93f, 0.87f, 1f), "CotR_PorcelainTex");
                    if (_porcelainMat.HasProperty("_ColorTex")) _porcelainMat.SetTexture("_ColorTex", tex);
                    if (_porcelainMat.HasProperty("_OpacityHashes")) _porcelainMat.SetFloat("_OpacityHashes", 0f);
                    if (_porcelainMat.HasProperty("_OpacityDirt")) _porcelainMat.SetFloat("_OpacityDirt", 0.04f);
                }
                else
                {
                    _porcelainMat = new Material(Shader.Find("Standard") ?? Shader.Find("Unlit/Color"))
                    {
                        name = "CotR_KitchenTeacupPorcelain",
                        color = new Color(0.95f, 0.93f, 0.87f, 1f),
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                }
            }

            if (_teaSurfaceMat == null)
            {
                var master = TravelMementoDisplay.FindNativeMaterial(hintRoot, "Bequest__MasterMaterial");
                if (master != null)
                {
                    _teaSurfaceMat = new Material(master)
                    {
                        name = "CotR_KitchenHotTeaSurface",
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                    var tex = CreateSolidTexture(new Color(0.30f, 0.16f, 0.07f, 1f), "CotR_TeaLiquidTex");
                    if (_teaSurfaceMat.HasProperty("_ColorTex")) _teaSurfaceMat.SetTexture("_ColorTex", tex);
                    if (_teaSurfaceMat.HasProperty("_OpacityHashes")) _teaSurfaceMat.SetFloat("_OpacityHashes", 0f);
                    if (_teaSurfaceMat.HasProperty("_OpacityDirt")) _teaSurfaceMat.SetFloat("_OpacityDirt", 0f);
                }
                else
                {
                    _teaSurfaceMat = new Material(Shader.Find("Standard") ?? Shader.Find("Unlit/Color"))
                    {
                        name = "CotR_KitchenHotTeaSurface",
                        color = new Color(0.30f, 0.16f, 0.07f, 1f),
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                }
            }
        }

        private static Texture2D CreateSolidTexture(Color c, string name) =>
            BluePrinceFramework.Assets.BequestMaterialLibrary.GetSolidTexture(c);

        private static void AttachGentleSteam(Transform teacupRoot, Vector3 localOrigin)
        {
            if (_steamWispTex == null)
            {
                const int sz = 64;
                _steamWispTex = new Texture2D(sz, sz, TextureFormat.RGBA32, false)
                {
                    name = "CotR_TeacupSteamWispTex",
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
                        float r2 = dx * dx + dy * dy;
                        float a = Mathf.Clamp01(Mathf.Exp(-r2 * 4.2f) * (1f - Mathf.Sqrt(r2)));
                        px[y * sz + x] = new Color(0.96f, 0.97f, 1.0f, a);
                    }
                }
                _steamWispTex.SetPixels(px);
                _steamWispTex.Apply();
            }

            if (_steamParticleMat == null)
            {
                // Guaranteed alpha-blended vertex-colored shader in Blue Prince (matches EstateWeatherVisuals)
                var sh = Shader.Find("Sprites/Default")
                    ?? Shader.Find("Legacy Shaders/Particles/Additive")
                    ?? Shader.Find("Particles/Standard Surface");
                if (sh != null)
                {
                    _steamParticleMat = new Material(sh)
                    {
                        name = "CotR_TeacupSteamMat",
                        mainTexture = _steamWispTex,
                        color = Color.white,
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                }
            }

            var steamGo = new GameObject("CotR_TeacupSteam");
            steamGo.layer = 0; // Default layer (unlit alpha sprite, visible in any room Light Group)
            steamGo.transform.SetParent(teacupRoot, false);
            steamGo.transform.localPosition = localOrigin;

            var ps = steamGo.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.loop = true;
            main.playOnAwake = true;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startLifetime = CurveRange(main.startLifetime, 1.6f, 2.3f);
            main.startSpeed = CurveConst(main.startSpeed, 0f);
            main.startSize = CurveRange(main.startSize, 0.042f, 0.075f);
            main.startRotation = CurveRange(main.startRotation, 0f, Mathf.PI * 2f);
            main.startColor = GradRange(main.startColor,
                new Color(0.96f, 0.97f, 1.0f, 0.22f),
                new Color(0.92f, 0.95f, 1.0f, 0.12f));
            main.maxParticles = 24;

            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = CurveConst(emission.rateOverTime, 5.5f);

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = 0.014f;

            var vel = ps.velocityOverLifetime;
            vel.enabled = true;
            vel.space = ParticleSystemSimulationSpace.World;
            vel.x = CurveRange(vel.x, -0.005f, 0.005f);
            vel.y = CurveRange(vel.y, 0.09f, 0.14f);
            vel.z = CurveRange(vel.z, -0.005f, 0.005f);

            var noise = ps.noise;
            noise.enabled = true;
            noise.strength = CurveConst(noise.strength, 0.014f);
            noise.frequency = 0.65f;
            noise.scrollSpeed = CurveConst(noise.scrollSpeed, 0.14f);

            var psr = steamGo.GetComponent<ParticleSystemRenderer>();
            if (psr != null && _steamParticleMat != null)
            {
                psr.renderMode = ParticleSystemRenderMode.Billboard;
                psr.sharedMaterial = _steamParticleMat;
                psr.shadowCastingMode = ShadowCastingMode.Off;
                psr.receiveShadows = false;
            }

            // Pre-warm immediately so curling steam is already rising the moment the player walks into the Kitchen!
            ps.Simulate(2.0f, true, true);
            ps.Play();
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
    }
}
