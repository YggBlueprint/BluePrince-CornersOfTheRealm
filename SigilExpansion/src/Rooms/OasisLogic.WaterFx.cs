using System;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.Rooms
{
    public sealed partial class OasisLogic
    {
        private readonly struct TurtleSpoutSpec
        {
            public readonly float AngleDeg;
            public readonly float Radius;
            public readonly float Scale;
            public readonly float HeadTurnDeg;
            public readonly float ArcReach;
            public readonly float ScrollSpeed;
            public readonly float Phase;

            public TurtleSpoutSpec(float angleDeg, float radius, float scale, float headTurnDeg, float arcReach, float scrollSpeed, float phase)
            {
                AngleDeg = angleDeg;
                Radius = radius;
                Scale = scale;
                HeadTurnDeg = headTurnDeg;
                ArcReach = arcReach;
                ScrollSpeed = scrollSpeed;
                Phase = phase;
            }
        }

        private sealed class AnimatedRippleRing
        {
            public Transform Transform;
            public Material Material;
            public float Period;
            public float PhaseOffset;
            public float MinScale;
            public float MaxScale;
            public float MaxAlpha;
            public float BaseY;
        }

        private sealed class AnimatedFoamCollar
        {
            public Transform Transform;
            public Material Material;
            public float BaseScale;
            public float PhaseOffset;
        }

        // Matches the 4 paired fountain turtles in Expansion/rooms/Oasis/source/make_oasis_blender.py (back half of pool):
        //   NE pair: (35.0, 1.355, 0.96, +2.0), (55.0, 1.355, 1.02, -3.0)
        //   NW pair: (125.0, 1.355, 1.00, +3.0), (145.0, 1.355, 0.94, -2.0)
        private static readonly TurtleSpoutSpec[] TurtleSpouts =
        {
            new TurtleSpoutSpec(35.0f,  1.355f, 0.96f, +2.0f, 0.28f, 2.35f, 0.00f),
            new TurtleSpoutSpec(55.0f,  1.355f, 1.02f, -3.0f, 0.30f, 2.10f, 0.27f),
            new TurtleSpoutSpec(125.0f, 1.355f, 1.00f, +3.0f, 0.30f, 2.25f, 0.53f),
            new TurtleSpoutSpec(145.0f, 1.355f, 0.94f, -2.0f, 0.27f, 2.48f, 0.79f),
        };

        private const float BasinRimY = 0.45f;
        private const float WaterSurfaceY = 0.355f;
        private const float StreamGravity = 3.85f;
        private const float StreamInitVy = 0.24f;
        private const int RipplesPerSpout = 3;

        // Explicit Transparent renderQueue ladder so Unity NEVER flips draw order between
        // StylizedWaterOld pool water (3000) and turtle splashes/ripples based on camera angle/distance.
        private const int PoolWaterRenderQueue = 3000;
        private const int RippleRenderQueue = 3010;
        private const int FoamCollarRenderQueue = 3015;
        private const int StreamRenderQueue = 3020;
        private const int SplashParticleRenderQueue = 3025;

        // Cached shared water assets (resolved once per process with DontUnloadUnusedAsset; zero per-frame lookups!)
        private static bool _vanillaWaterChecked;
        private static float _nextVanillaWaterRetryAt;
        private static Material _oasisPoolWaterMat;
        private static Material _vanillaDropletMat;
        private static Material _vanillaFoamMat;
        private static Material _oasisDropletMat;
        private static Material _oasisFoamParticleMat;

        private static Texture2D _streamTex;
        private static Texture2D _rippleRingTex;
        private static Texture2D _foamCollarTex;
        private static Texture2D _dropletFallbackTex;
        private static Material _dropletMat;
        private static Material _foamParticleMat;
        private static Mesh _unitHorizontalQuad;
        private static readonly Material[] _streamMats = new Material[TurtleSpouts.Length];
        private static readonly Mesh[] _streamMeshes = new Mesh[TurtleSpouts.Length];

        private static void TryResolveVanillaWaterAssets()
        {
            if (_vanillaWaterChecked && _oasisPoolWaterMat != null)
                return;

            float now = Time.unscaledTime;
            if (_vanillaWaterChecked && now < _nextVanillaWaterRetryAt)
                return;

            _vanillaWaterChecked = true;
            _nextVanillaWaterRetryAt = now + 3.0f;

            try
            {
                var terrain = ExpansionSceneCache.GetTerrainRoot();
                if (terrain == null) return;

                Transform fountainTf = terrain.transform.Find("SOUTH SECTOR/_SOUTH GAMEPLAY/FOUNTAIN/Fountain Water - 9");
                if (fountainTf == null) return;

                var mr = fountainTf.GetComponent<MeshRenderer>();
                if (mr != null && mr.sharedMaterial != null && _oasisPoolWaterMat == null)
                {
                    var mat = new Material(mr.sharedMaterial)
                    {
                        name = "CotR_OasisStylizedPoolWater",
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                    ConfigureOasisPoolWaterMaterial(mat);
                    _oasisPoolWaterMat = mat;
                    ExpansionCore.DebugInfo($"[OasisLogic] Cloned vanilla StylizedWaterOld shader '{mat.shader?.name}' for Oasis pool.");
                }

                Transform rippleRoot = fountainTf.Find("Wishing Well Trigger/Ripple");
                if (rippleRoot != null)
                {
                    if (_vanillaDropletMat == null)
                    {
                        Transform dropTf = rippleRoot.Find("Droplets_big") ?? rippleRoot.Find("Droplets_small");
                        var psr = dropTf != null ? dropTf.GetComponent<ParticleSystemRenderer>() : null;
                        if (psr != null && psr.sharedMaterial != null)
                            _vanillaDropletMat = psr.sharedMaterial;
                    }

                    if (_vanillaFoamMat == null)
                    {
                        Transform foamTf = rippleRoot.Find("Foam");
                        var psr = foamTf != null ? foamTf.GetComponent<ParticleSystemRenderer>() : null;
                        if (psr != null && psr.sharedMaterial != null)
                            _vanillaFoamMat = psr.sharedMaterial;
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[OasisLogic] TryResolveVanillaWaterAssets note: {ex.Message}");
            }
        }

        private static void ConfigureOasisPoolWaterMaterial(Material mat)
        {
            if (mat == null) return;

            // Verra turquoise oasis depth & fresnel palette (luminous shallow aqua over submerged mosaic floor)
            SetColorIfProp(mat, "_DepthGradient1", new Color(0.28f, 0.80f, 0.82f, 1.0f));
            SetColorIfProp(mat, "_DepthGradient2", new Color(0.18f, 0.64f, 0.72f, 1.0f));
            SetColorIfProp(mat, "_DepthGradient3", new Color(0.62f, 0.96f, 0.94f, 1.0f));
            SetColorIfProp(mat, "_FresnelColor",   new Color(0.50f, 0.90f, 0.92f, 1.0f));
            SetColorIfProp(mat, "_FoamColor",      new Color(0.92f, 1.00f, 0.99f, 1.0f));
            SetColorIfProp(mat, "_ShadowColor",    new Color(0.10f, 0.32f, 0.40f, 1.0f));

            // Disable planar reflection camera lookup (Oasis has no ReflectionCamera) while keeping crisp specular & fresnel
            SetFloatIfProp(mat, "_RealTimeReflection", 0.0f);
            SetFloatIfProp(mat, "_ReflectionsIntensity", 0.30f);
            SetFloatIfProp(mat, "_FresnelExp", 2.1f);
            SetFloatIfProp(mat, "_LightColorIntensity", 0.85f);
            SetFloatIfProp(mat, "_SpecularIntensity", 0.42f);
            SetFloatIfProp(mat, "_Roughness", 0.09f);
            SetFloatIfProp(mat, "_ShadowIntensity", 0.28f);
            SetFloatIfProp(mat, "_ShadowsIntensity", 0.28f);

            // Translucent depth + gentle underwater mosaic refraction
            SetFloatIfProp(mat, "_Opacity", 0.50f);
            SetFloatIfProp(mat, "_OpacityDepth", 2.20f);
            SetFloatIfProp(mat, "_GradientPosition1", 1.8f);
            SetFloatIfProp(mat, "_GradientPosition2", 6.0f);
            SetFloatIfProp(mat, "_RefractionIntensity", 0.65f);

            // Gentle, organic living water motion (subtle vertex wave bobbing + distortion ripples + crisp shoreline foam)
            SetFloatIfProp(mat, "_VertexOffset", 1.0f);
            SetFloatIfProp(mat, "_WavesAmplitude", 1.05f);
            SetFloatIfProp(mat, "_WavesDirection", 127.0f);
            SetFloatIfProp(mat, "_WavesIntensity", 0.0055f);
            SetFloatIfProp(mat, "_WavesSpeed", 1.15f);
            SetFloatIfProp(mat, "_WaveDistortionIntensity", 1.38f);
            SetFloatIfProp(mat, "_TurbulenceDistortionIntesity", 0.48f);
            SetFloatIfProp(mat, "_TurbulenceScale", 1.40f);

            mat.renderQueue = PoolWaterRenderQueue;

            SetFloatIfProp(mat, "_MainFoamIntensity", 1.85f);
            SetFloatIfProp(mat, "_MainFoamOpacity", 0.30f);
            SetFloatIfProp(mat, "_MainFoamScale", 4.2f);
            SetFloatIfProp(mat, "_MainFoamSpeed", 0.22f);
            SetFloatIfProp(mat, "_SecondaryFoamAlwaysVisible", 0.0f);
            SetFloatIfProp(mat, "_SecondaryFoamIntensity", 1.25f);
            SetFloatIfProp(mat, "_SecondaryFoamOpacity", 0.16f);
            SetFloatIfProp(mat, "_SecondaryFoamScale", 3.2f);

            if (mat.HasProperty("_DistortionTexture"))
                mat.SetTextureScale("_DistortionTexture", new Vector2(2.4f, 2.4f));
            if (mat.HasProperty("_FoamTexture"))
                mat.SetTextureScale("_FoamTexture", new Vector2(1.6f, 1.6f));
        }

        private static bool TryUpgradePoolWaterMaterial(MeshRenderer poolMr, OasisVisualRig rig)
        {
            if (poolMr == null || rig == null) return false;
            TryResolveVanillaWaterAssets();
            if (_oasisPoolWaterMat == null) return false;

            var mats = poolMr.sharedMaterials;
            if (mats == null || mats.Length == 0) return false;

            bool swapped = false;
            for (int i = 0; i < mats.Length; i++)
            {
                var m = mats[i];
                if (m == null) continue;
                if (m == _oasisPoolWaterMat)
                {
                    rig.WaterMaterial = _oasisPoolWaterMat;
                    rig.UsingStylizedPoolShader = true;
                    return true;
                }
                if (!string.IsNullOrEmpty(m.name) &&
                    m.name.IndexOf("mirage_water", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    mats[i] = _oasisPoolWaterMat;
                    swapped = true;
                }
            }

            if (swapped)
            {
                poolMr.sharedMaterials = mats;
                rig.WaterMaterial = _oasisPoolWaterMat;
                rig.UsingStylizedPoolShader = true;
            }
            return swapped;
        }

        private static GameObject EnsureTurtleWaterFx(Transform cullable, OasisVisualRig rig)
        {
            if (cullable == null) return null;

            Transform existing = cullable.Find("CotR_OasisWaterFx");
            if (existing != null)
            {
                // Rebuild cleanly if a partial hierarchy existed
                Object.Destroy(existing.gameObject);
            }

            TryResolveVanillaWaterAssets();

            var root = new GameObject("CotR_OasisWaterFx");
            root.transform.SetParent(cullable, false);
            root.transform.localPosition = Vector3.zero;
            root.transform.localRotation = Quaternion.identity;
            root.transform.localScale = Vector3.one;

            int fxLayer = LayerMask.NameToLayer("Light Layer 1");
            if (fxLayer < 0) fxLayer = 0;

            Mesh quadMesh = EnsureUnitHorizontalQuad();
            // Prefer Sprites/Default (zero soft-particle depth fade, clean vertex-color + _Color alpha blending)
            // over Legacy Particles/Alpha Blended (whose SOFTPARTICLES_ON depth fade varies with camera angle/distance!).
            Shader alphaSh = Shader.Find("Sprites/Default")
                             ?? Shader.Find("Unlit/Transparent")
                             ?? Shader.Find("Legacy Shaders/Particles/Alpha Blended");
            Texture2D rippleTex = EnsureRippleRingTexture();
            Texture2D foamCollarTex = EnsureFoamCollarTexture();

            var ripples = new AnimatedRippleRing[TurtleSpouts.Length * RipplesPerSpout];
            var collars = new AnimatedFoamCollar[TurtleSpouts.Length];
            int rippleCursor = 0;

            for (int i = 0; i < TurtleSpouts.Length; i++)
            {
                var spec = TurtleSpouts[i];
                ComputeSpoutKinematics(
                    spec,
                    out Vector3 mouthLocal,
                    out Vector3 splashLocal,
                    out Vector3 initVel,
                    out float flightTime);

                // 1. Translucent animated flowing water stream ribbon/tube (no opaque outline!)
                var streamGo = new GameObject($"CotR_TurtleStream_{i}");
                streamGo.layer = fxLayer;
                streamGo.transform.SetParent(root.transform, false);
                streamGo.transform.localPosition = Vector3.zero;
                streamGo.transform.localRotation = Quaternion.identity;
                streamGo.transform.localScale = Vector3.one;

                var mf = streamGo.AddComponent<MeshFilter>();
                mf.sharedMesh = EnsureStreamMesh(i, mouthLocal, initVel, flightTime, spec.Scale);

                var mr = streamGo.AddComponent<MeshRenderer>();
                mr.sharedMaterial = EnsureStreamMaterial(i);
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;

                // 2. Ballistic water droplets streaming directly down the exact parabolic arc
                CreateArcDropletEmitter(root.transform, i, mouthLocal, initVel, flightTime, spec.Scale, fxLayer);

                // 3. Soft micro-splash droplets popping gently up at the entry point
                CreateSplashDropletEmitter(root.transform, i, splashLocal, spec.Scale, fxLayer);

                // 4. Soft aerated splash mist puffs right where the stream meets the pool
                CreateSplashFoamParticleEmitter(root.transform, i, splashLocal, spec.Scale, fxLayer);

                // 5. Gently pulsing horizontal aerated froth collar right at the splash impact spot
                var collarGo = new GameObject($"CotR_TurtleFoamCollar_{i}");
                collarGo.layer = fxLayer;
                collarGo.transform.SetParent(root.transform, false);
                collarGo.transform.localPosition = new Vector3(splashLocal.x, splashLocal.y + 0.018f, splashLocal.z);
                collarGo.transform.localRotation = Quaternion.identity;
                float collarBase = 0.145f * spec.Scale;
                collarGo.transform.localScale = new Vector3(collarBase, 1f, collarBase);

                collarGo.AddComponent<MeshFilter>().sharedMesh = quadMesh;
                var collarMat = new Material(alphaSh)
                {
                    name = $"CotR_OasisFoamCollarMat_{i}",
                    mainTexture = foamCollarTex,
                    renderQueue = FoamCollarRenderQueue,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                SetAlphaMatTint(collarMat, new Color(0.90f, 1.00f, 0.99f, 0.56f));
                var cmr = collarGo.AddComponent<MeshRenderer>();
                cmr.sharedMaterial = collarMat;
                cmr.shadowCastingMode = ShadowCastingMode.Off;
                cmr.receiveShadows = false;

                collars[i] = new AnimatedFoamCollar
                {
                    Transform = collarGo.transform,
                    Material = collarMat,
                    BaseScale = collarBase,
                    PhaseOffset = spec.Phase * 6.283f
                };

                // 6. 3 staggered expanding concentric ripple rings gliding smoothly outward across the pool!
                //    (Animated directly in TickVisualRigs -> 100% IL2CPP-safe without stripped SizeOverLifetimeModule)
                float period = 1.62f + i * 0.14f;
                for (int r = 0; r < RipplesPerSpout; r++)
                {
                    var rGo = new GameObject($"CotR_TurtleRipple_{i}_{r}");
                    rGo.layer = fxLayer;
                    rGo.transform.SetParent(root.transform, false);
                    float yPos = splashLocal.y + 0.014f + (i * RipplesPerSpout + r) * 0.0005f;
                    rGo.transform.localPosition = new Vector3(splashLocal.x, yPos, splashLocal.z);
                    rGo.transform.localRotation = Quaternion.Euler(0f, (i * 47f + r * 119f) % 360f, 0f);
                    rGo.transform.localScale = new Vector3(0.08f, 1f, 0.08f);

                    rGo.AddComponent<MeshFilter>().sharedMesh = quadMesh;
                    var rMat = new Material(alphaSh)
                    {
                        name = $"CotR_OasisRippleMat_{i}_{r}",
                        mainTexture = rippleTex,
                        renderQueue = RippleRenderQueue,
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                    SetAlphaMatTint(rMat, new Color(0.84f, 1.00f, 0.99f, 0.0f));
                    var rmr = rGo.AddComponent<MeshRenderer>();
                    rmr.sharedMaterial = rMat;
                    rmr.shadowCastingMode = ShadowCastingMode.Off;
                    rmr.receiveShadows = false;

                    ripples[rippleCursor++] = new AnimatedRippleRing
                    {
                        Transform = rGo.transform,
                        Material = rMat,
                        Period = period,
                        PhaseOffset = (spec.Phase + r / (float)RipplesPerSpout) % 1f,
                        MinScale = 0.07f * spec.Scale,
                        MaxScale = 0.62f * spec.Scale,
                        MaxAlpha = 0.56f,
                        BaseY = yPos
                    };
                }
            }

            if (rig != null)
            {
                rig.RippleRings = ripples;
                rig.FoamCollars = collars;
            }

            return root;
        }

        private static void ComputeSpoutKinematics(
            TurtleSpoutSpec spec,
            out Vector3 mouthLocal,
            out Vector3 splashLocal,
            out Vector3 initVel,
            out float flightTime)
        {
            float ang = spec.AngleDeg * Mathf.Deg2Rad;
            float tx = PoolCenterLocal.x + Mathf.Cos(ang) * spec.Radius;
            float tz = PoolCenterLocal.z + Mathf.Sin(ang) * spec.Radius;

            float yaw = ang + Mathf.PI;
            float turn = spec.HeadTurnDeg * Mathf.Deg2Rad;

            // Exact turtle head beak tip in make_oasis_blender.py local frame:
            // head sphere center = (0.195, 0, 0.082), semi-axis forward = 0.054 -> tuck 10mm inside beak tip (0.044)
            float lx = 0.195f + 0.044f * Mathf.Cos(turn);
            float ly = 0.044f * Mathf.Sin(turn);
            float lz = 0.072f;

            float cy = Mathf.Cos(yaw);
            float sy = Mathf.Sin(yaw);
            float mx = tx + spec.Scale * (lx * cy - ly * sy);
            float mz = tz + spec.Scale * (lx * sy + ly * cy);
            float my = BasinRimY + spec.Scale * lz;
            mouthLocal = new Vector3(mx, my, mz);

            float flowAng = yaw + turn;
            float dirX = Mathf.Cos(flowAng);
            float dirZ = Mathf.Sin(flowAng);

            float dropH = Mathf.Max(0.05f, my - WaterSurfaceY);
            float vy0 = StreamInitVy;
            flightTime = (vy0 + Mathf.Sqrt(vy0 * vy0 + 2f * StreamGravity * dropH)) / StreamGravity;
            float vHoriz = spec.ArcReach / Mathf.Max(0.08f, flightTime);

            initVel = new Vector3(dirX * vHoriz, vy0, dirZ * vHoriz);
            splashLocal = new Vector3(mx + dirX * spec.ArcReach, WaterSurfaceY, mz + dirZ * spec.ArcReach);
        }

        private static Mesh EnsureStreamMesh(int index, Vector3 mouthLocal, Vector3 initVel, float flightTime, float scale)
        {
            if (_streamMeshes[index] != null)
                return _streamMeshes[index];

            const int lenSegs = 16;
            const int radSegs = 10;

            int ringVerts = radSegs + 1; // seam vertex for clean wrapped UVs
            int vertCount = (lenSegs + 1) * ringVerts;
            var verts = new Vector3[vertCount];
            var norms = new Vector3[vertCount];
            var uvs = new Vector2[vertCount];
            var colors = new Color[vertCount];

            // Extend slightly past surface (u up to 1.05) so stream meets water seamlessly even on gentle wave trough
            float totalT = flightTime * 1.05f;

            for (int si = 0; si <= lenSegs; si++)
            {
                float u = si / (float)lenSegs;
                float t = u * totalT;

                Vector3 center = new Vector3(
                    mouthLocal.x + initVel.x * t,
                    mouthLocal.y + initVel.y * t - 0.5f * StreamGravity * t * t,
                    mouthLocal.z + initVel.z * t);

                Vector3 tang = new Vector3(
                    initVel.x,
                    initVel.y - StreamGravity * t,
                    initVel.z).normalized;

                Vector3 side = Vector3.Cross(Vector3.up, tang);
                if (side.sqrMagnitude < 1e-5f) side = Vector3.right;
                else side.Normalize();
                Vector3 upPerp = Vector3.Cross(tang, side).normalized;

                // Slender natural liquid taper: ~8.5mm at beak, slightly pinched mid-air, gently feathered at splash
                float rad = scale * (0.0084f * (1f - 0.22f * u) + 0.0052f * u * u);

                // Smooth vertex alpha fade so neither end looks like a hard-cut cylinder cap
                float alpha;
                if (u < 0.09f)
                    alpha = Mathf.SmoothStep(0.0f, 0.90f, u / 0.09f);
                else if (u > 0.84f)
                    alpha = Mathf.SmoothStep(0.90f, 0.16f, (u - 0.84f) / 0.16f);
                else
                    alpha = 0.90f;

                Color vCol = new Color(1f, 1f, 1f, alpha);
                float vCoord = u * 1.75f;

                for (int ri = 0; ri <= radSegs; ri++)
                {
                    float frac = ri / (float)radSegs;
                    float theta = frac * Mathf.PI * 2f;
                    float ct = Mathf.Cos(theta);
                    float st = Mathf.Sin(theta);

                    Vector3 normal = (side * ct + upPerp * st).normalized;
                    int idx = si * ringVerts + ri;
                    verts[idx] = center + normal * rad;
                    norms[idx] = normal;
                    uvs[idx] = new Vector2(frac, vCoord);
                    colors[idx] = vCol;
                }
            }

            var tris = new int[lenSegs * radSegs * 6];
            int ti = 0;
            for (int si = 0; si < lenSegs; si++)
            {
                int r0 = si * ringVerts;
                int r1 = (si + 1) * ringVerts;
                for (int ri = 0; ri < radSegs; ri++)
                {
                    int a = r0 + ri;
                    int b = r0 + ri + 1;
                    int c = r1 + ri + 1;
                    int d = r1 + ri;

                    tris[ti++] = a;
                    tris[ti++] = c;
                    tris[ti++] = b;

                    tris[ti++] = a;
                    tris[ti++] = d;
                    tris[ti++] = c;
                }
            }

            var mesh = new Mesh
            {
                name = $"CotR_OasisTurtleStreamMesh_{index}",
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            mesh.vertices = verts;
            mesh.normals = norms;
            mesh.uv = uvs;
            mesh.colors = colors;
            mesh.triangles = tris;
            mesh.RecalculateBounds();

            _streamMeshes[index] = mesh;
            return mesh;
        }

        private static Mesh EnsureUnitHorizontalQuad()
        {
            if (_unitHorizontalQuad != null) return _unitHorizontalQuad;

            var mesh = new Mesh
            {
                name = "CotR_OasisHorizontalQuad",
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            mesh.vertices = new[]
            {
                new Vector3(-0.5f, 0f, -0.5f),
                new Vector3( 0.5f, 0f, -0.5f),
                new Vector3( 0.5f, 0f,  0.5f),
                new Vector3(-0.5f, 0f,  0.5f),
            };
            mesh.normals = new[] { Vector3.up, Vector3.up, Vector3.up, Vector3.up };
            mesh.uv = new[]
            {
                new Vector2(0f, 0f),
                new Vector2(1f, 0f),
                new Vector2(1f, 1f),
                new Vector2(0f, 1f),
            };
            mesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            mesh.RecalculateBounds();
            _unitHorizontalQuad = mesh;
            return mesh;
        }

        private static void CreateArcDropletEmitter(Transform parent, int index, Vector3 mouthLocal, Vector3 initVel, float flightTime, float scale, int fxLayer)
        {
            var go = new GameObject($"CotR_TurtleArcDrops_{index}");
            go.layer = fxLayer;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = mouthLocal;
            go.transform.localRotation = Quaternion.LookRotation(initVel.normalized, Vector3.up);

            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            float speed = initVel.magnitude;
            var main = ps.main;
            main.loop = true;
            main.playOnAwake = true;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.startLifetime = CurveRange(main.startLifetime, flightTime * 0.90f, flightTime * 1.04f);
            main.startSpeed = CurveRange(main.startSpeed, speed * 0.92f, speed * 1.07f);
            main.startSize = CurveRange(main.startSize, 0.013f * scale, 0.026f * scale);
            main.gravityModifier = CurveConst(main.gravityModifier, StreamGravity / 9.81f);
            main.startColor = GradRange(
                main.startColor,
                new Color(0.76f, 0.98f, 0.96f, 0.80f),
                new Color(0.94f, 1.00f, 1.00f, 0.66f));
            main.maxParticles = 30;

            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = CurveConst(emission.rateOverTime, 30f);

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 6.0f;
            shape.radius = 0.006f * scale;

            var colOverLife = ps.colorOverLifetime;
            colOverLife.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[]
                {
                    new GradientColorKey(new Color(0.80f, 0.99f, 0.97f), 0f),
                    new GradientColorKey(new Color(0.96f, 1.00f, 1.00f), 1f)
                },
                new[]
                {
                    new GradientAlphaKey(0.18f, 0f),
                    new GradientAlphaKey(0.86f, 0.16f),
                    new GradientAlphaKey(0.78f, 0.85f),
                    new GradientAlphaKey(0.0f, 1f)
                });
            colOverLife.color = new ParticleSystem.MinMaxGradient(grad);

            var rend = go.GetComponent<ParticleSystemRenderer>();
            if (rend != null)
            {
                rend.sharedMaterial = EnsureDropletMaterial();
                rend.renderMode = ParticleSystemRenderMode.Stretch;
                rend.velocityScale = 0.048f;
                rend.lengthScale = 1.40f;
                rend.sortingOrder = 6;
                rend.shadowCastingMode = ShadowCastingMode.Off;
                rend.receiveShadows = false;
            }

            ps.Play();
        }

        private static void CreateSplashDropletEmitter(Transform parent, int index, Vector3 splashLocal, float scale, int fxLayer)
        {
            var go = new GameObject($"CotR_TurtleSplashDrops_{index}");
            go.layer = fxLayer;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(splashLocal.x, splashLocal.y + 0.018f, splashLocal.z);
            go.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f); // Emit gently upward (+Y)

            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = ps.main;
            main.loop = true;
            main.playOnAwake = true;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.startLifetime = CurveRange(main.startLifetime, 0.26f, 0.46f);
            main.startSpeed = CurveRange(main.startSpeed, 0.30f, 0.62f);
            main.startSize = CurveRange(main.startSize, 0.013f * scale, 0.026f * scale);
            main.gravityModifier = CurveConst(main.gravityModifier, 0.36f);
            main.startColor = GradRange(
                main.startColor,
                new Color(0.82f, 0.99f, 0.98f, 0.86f),
                new Color(0.96f, 1.00f, 1.00f, 0.72f));
            main.maxParticles = 28;

            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = CurveConst(emission.rateOverTime, 22f);

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 48f;
            shape.radius = 0.024f * scale;

            var colOverLife = ps.colorOverLifetime;
            colOverLife.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[]
                {
                    new GradientColorKey(new Color(0.92f, 1.00f, 0.99f), 0f),
                    new GradientColorKey(new Color(0.74f, 0.97f, 0.97f), 1f)
                },
                new[]
                {
                    new GradientAlphaKey(0.88f, 0f),
                    new GradientAlphaKey(0.68f, 0.55f),
                    new GradientAlphaKey(0.0f, 1f)
                });
            colOverLife.color = new ParticleSystem.MinMaxGradient(grad);

            var rend = go.GetComponent<ParticleSystemRenderer>();
            if (rend != null)
            {
                rend.sharedMaterial = EnsureDropletMaterial();
                rend.sortingOrder = 6;
                rend.shadowCastingMode = ShadowCastingMode.Off;
                rend.receiveShadows = false;
            }

            ps.Play();
        }

        private static void CreateSplashFoamParticleEmitter(Transform parent, int index, Vector3 splashLocal, float scale, int fxLayer)
        {
            var go = new GameObject($"CotR_TurtleSplashMist_{index}");
            go.layer = fxLayer;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(splashLocal.x, splashLocal.y + 0.024f, splashLocal.z);
            go.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f);

            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = ps.main;
            main.loop = true;
            main.playOnAwake = true;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.startLifetime = CurveRange(main.startLifetime, 0.42f, 0.72f);
            main.startSpeed = CurveRange(main.startSpeed, 0.04f, 0.14f);
            main.startSize = CurveRange(main.startSize, 0.048f * scale, 0.090f * scale);
            main.startColor = GradRange(
                main.startColor,
                new Color(0.84f, 0.99f, 0.98f, 0.42f),
                new Color(0.96f, 1.00f, 1.00f, 0.34f));
            main.maxParticles = 14;

            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = CurveConst(emission.rateOverTime, 9.0f);

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Circle;
            shape.radius = 0.032f * scale;

            var colOverLife = ps.colorOverLifetime;
            colOverLife.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[]
                {
                    new GradientColorKey(new Color(0.94f, 1.00f, 0.99f), 0f),
                    new GradientColorKey(new Color(0.76f, 0.97f, 0.97f), 1f)
                },
                new[]
                {
                    new GradientAlphaKey(0.0f, 0f),
                    new GradientAlphaKey(0.46f, 0.22f),
                    new GradientAlphaKey(0.24f, 0.65f),
                    new GradientAlphaKey(0.0f, 1f)
                });
            colOverLife.color = new ParticleSystem.MinMaxGradient(grad);

            var rend = go.GetComponent<ParticleSystemRenderer>();
            if (rend != null)
            {
                rend.sharedMaterial = EnsureFoamParticleMaterial();
                rend.sortingOrder = 5;
                rend.shadowCastingMode = ShadowCastingMode.Off;
                rend.receiveShadows = false;
            }

            ps.Play();
        }

        private static void TickTurtleStreamMaterials(float now)
        {
            for (int i = 0; i < _streamMats.Length; i++)
            {
                var mat = _streamMats[i];
                if (mat == null) continue;
                var spec = TurtleSpouts[i];
                float vOff = -(now * spec.ScrollSpeed + spec.Phase) % 1f;
                float uOff = Mathf.Sin(now * 1.4f + spec.Phase * 6.283f) * 0.06f;
                mat.mainTextureOffset = new Vector2(uOff, vOff);
            }
        }

        private static void TickRigRipplesAndFoam(OasisVisualRig rig, float now)
        {
            if (rig == null) return;

            var ripples = rig.RippleRings;
            if (ripples != null)
            {
                for (int i = 0; i < ripples.Length; i++)
                {
                    var ring = ripples[i];
                    if (ring == null || ring.Transform == null || ring.Material == null) continue;

                    float phase = (now / ring.Period + ring.PhaseOffset) % 1f;
                    // Smooth ease-out expansion (fast right after splash impact, decelerating as wave spreads)
                    float ease = 1f - (1f - phase) * (1f - phase);
                    float scl = Mathf.Lerp(ring.MinScale, ring.MaxScale, ease);
                    ring.Transform.localScale = new Vector3(scl, 1f, scl);

                    float alpha;
                    if (phase < 0.12f)
                        alpha = (phase / 0.12f) * ring.MaxAlpha;
                    else
                        alpha = Mathf.Pow(Mathf.Max(0f, 1f - (phase - 0.12f) / 0.88f), 1.35f) * ring.MaxAlpha;

                    SetAlphaMatTint(ring.Material, new Color(0.84f, 1.00f, 0.99f, alpha));
                }
            }

            var collars = rig.FoamCollars;
            if (collars != null)
            {
                for (int i = 0; i < collars.Length; i++)
                {
                    var collar = collars[i];
                    if (collar == null || collar.Transform == null || collar.Material == null) continue;

                    float t = now * 3.8f + collar.PhaseOffset;
                    float pulse = 1f + 0.14f * Mathf.Sin(t) + 0.06f * Mathf.Sin(t * 2.3f + 0.8f);
                    float scl = collar.BaseScale * pulse;
                    collar.Transform.localScale = new Vector3(scl, 1f, scl);
                    collar.Transform.localRotation = Quaternion.Euler(0f, (now * 26f + i * 110f) % 360f, 0f);

                    float a = 0.50f + 0.10f * Mathf.Sin(t * 1.4f);
                    SetAlphaMatTint(collar.Material, new Color(0.92f, 1.00f, 0.99f, a));
                }
            }
        }

        private static Material EnsureStreamMaterial(int index)
        {
            if (_streamMats[index] != null) return _streamMats[index];

            Shader sh = Shader.Find("Sprites/Default")
                        ?? Shader.Find("Unlit/Transparent")
                        ?? Shader.Find("Legacy Shaders/Particles/Alpha Blended");
            var mat = new Material(sh)
            {
                name = $"CotR_OasisTurtleStreamMat_{index}",
                mainTexture = EnsureStreamTexture(),
                renderQueue = StreamRenderQueue,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            SetAlphaMatTint(mat, new Color(0.82f, 0.99f, 0.98f, 0.64f));
            if (mat.HasProperty("_Cull")) mat.SetFloat("_Cull", 0f);

            _streamMats[index] = mat;
            return mat;
        }

        private static Texture2D EnsureStreamTexture()
        {
            if (_streamTex != null) return _streamTex;

            const int w = 64;
            const int h = 128;
            _streamTex = new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                name = "CotR_OasisWaterStreamTex",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };

            var px = new Color[w * h];
            for (int y = 0; y < h; y++)
            {
                float v = y / (float)h;
                float angV1 = v * Mathf.PI * 2f;
                float angV2 = v * Mathf.PI * 4f;
                float angV3 = v * Mathf.PI * 6f;

                for (int x = 0; x < w; x++)
                {
                    float u = x / (float)w;
                    float angU1 = u * Mathf.PI * 2f;
                    float angU2 = u * Mathf.PI * 4f;
                    float angU3 = u * Mathf.PI * 6f;

                    // Seamless periodic water-filament streaks & micro-bubble shimmer along the flowing arc
                    float s1 = 0.5f + 0.5f * Mathf.Sin(angU2 + Mathf.Sin(angV1 + angU1) * 0.85f);
                    float s2 = 0.5f + 0.5f * Mathf.Sin(angU3 - angV2 + 1.3f);
                    float pulse = 0.5f + 0.5f * Mathf.Sin(angV3 + angU1 * 2f);
                    float foamBead = Mathf.Pow(Mathf.Max(0f, s1 * s2 * (0.45f + 0.55f * pulse)), 1.55f);

                    float alpha = Mathf.Clamp01(0.28f + 0.34f * s1 * (0.65f + 0.35f * pulse) + 0.42f * foamBead);
                    float r = Mathf.Lerp(0.60f, 0.98f, foamBead);
                    float g = Mathf.Lerp(0.94f, 1.00f, foamBead);
                    float b = Mathf.Lerp(0.94f, 1.00f, foamBead);

                    px[y * w + x] = new Color(r, g, b, alpha);
                }
            }

            _streamTex.SetPixels(px);
            _streamTex.Apply();
            return _streamTex;
        }

        private static Texture2D EnsureRippleRingTexture()
        {
            if (_rippleRingTex != null) return _rippleRingTex;

            const int sz = 64;
            _rippleRingTex = new Texture2D(sz, sz, TextureFormat.RGBA32, false)
            {
                name = "CotR_OasisRippleRingTex",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };

            var px = new Color[sz * sz];
            float half = (sz - 1) * 0.5f;
            for (int y = 0; y < sz; y++)
            {
                for (int x = 0; x < sz; x++)
                {
                    float dx = (x - half) / half;
                    float dy = (y - half) / half;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float ang = Mathf.Atan2(dy, dx);

                    // Subtle organic painterly modulation around the ring circumference (not a sterile CAD circle!)
                    float wobble = 0.022f * Mathf.Sin(ang * 3f + 0.5f) + 0.014f * Mathf.Cos(ang * 5f - 1.1f);
                    float rr = r + wobble;

                    float outerRing = Mathf.Exp(-Mathf.Pow((rr - 0.80f) / 0.072f, 2f));
                    float innerRing = 0.52f * Mathf.Exp(-Mathf.Pow((rr - 0.55f) / 0.068f, 2f));
                    float edgeMask = Mathf.Clamp01((0.96f - r) / 0.08f);
                    float a = Mathf.Clamp01((outerRing + innerRing) * edgeMask);

                    px[y * sz + x] = new Color(1f, 1f, 1f, a);
                }
            }

            _rippleRingTex.SetPixels(px);
            _rippleRingTex.Apply();
            return _rippleRingTex;
        }

        private static Texture2D EnsureFoamCollarTexture()
        {
            if (_foamCollarTex != null) return _foamCollarTex;

            const int sz = 64;
            _foamCollarTex = new Texture2D(sz, sz, TextureFormat.RGBA32, false)
            {
                name = "CotR_OasisFoamCollarTex",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };

            var px = new Color[sz * sz];
            float half = (sz - 1) * 0.5f;
            for (int y = 0; y < sz; y++)
            {
                for (int x = 0; x < sz; x++)
                {
                    float dx = (x - half) / half;
                    float dy = (y - half) / half;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float ang = Mathf.Atan2(dy, dx);

                    // Soft aerated bubbly foam crown around the stream entry point
                    float lobes = 0.80f + 0.20f * Mathf.Sin(ang * 7f) * Mathf.Cos(ang * 4f + 0.7f);
                    float core = Mathf.Exp(-Mathf.Pow(r / (0.44f * lobes), 2.2f));
                    float ring = 0.72f * Mathf.Exp(-Mathf.Pow((r - 0.52f * lobes) / 0.14f, 2f));
                    float edgeMask = Mathf.Clamp01((0.94f - r) / 0.16f);
                    float a = Mathf.Clamp01((core * 0.85f + ring) * edgeMask);

                    px[y * sz + x] = new Color(1f, 1f, 1f, a);
                }
            }

            _foamCollarTex.SetPixels(px);
            _foamCollarTex.Apply();
            return _foamCollarTex;
        }

        private static Material EnsureDropletMaterial()
        {
            if (_oasisDropletMat != null) return _oasisDropletMat;
            if (_vanillaDropletMat != null)
            {
                _oasisDropletMat = new Material(_vanillaDropletMat)
                {
                    name = "CotR_OasisDropletMat",
                    renderQueue = SplashParticleRenderQueue,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                SetFloatIfProp(_oasisDropletMat, "_SoftParticlesEnabled", 0f);
                SetFloatIfProp(_oasisDropletMat, "_CameraFadingEnabled", 0f);
                return _oasisDropletMat;
            }
            if (_dropletMat != null) return _dropletMat;

            Shader sh = Shader.Find("Sprites/Default")
                        ?? Shader.Find("Unlit/Transparent")
                        ?? Shader.Find("Legacy Shaders/Particles/Alpha Blended");
            _dropletMat = new Material(sh)
            {
                name = "CotR_OasisDropletFallbackMat",
                mainTexture = EnsureDropletFallbackTexture(),
                renderQueue = SplashParticleRenderQueue,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            SetAlphaMatTint(_dropletMat, new Color(0.88f, 1.00f, 0.99f, 0.82f));
            return _dropletMat;
        }

        private static Material EnsureFoamParticleMaterial()
        {
            if (_oasisFoamParticleMat != null) return _oasisFoamParticleMat;
            if (_vanillaFoamMat != null)
            {
                _oasisFoamParticleMat = new Material(_vanillaFoamMat)
                {
                    name = "CotR_OasisFoamParticleMat",
                    renderQueue = SplashParticleRenderQueue,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                SetFloatIfProp(_oasisFoamParticleMat, "_SoftParticlesEnabled", 0f);
                SetFloatIfProp(_oasisFoamParticleMat, "_CameraFadingEnabled", 0f);
                return _oasisFoamParticleMat;
            }
            if (_foamParticleMat != null) return _foamParticleMat;

            Shader sh = Shader.Find("Sprites/Default")
                        ?? Shader.Find("Unlit/Transparent")
                        ?? Shader.Find("Legacy Shaders/Particles/Alpha Blended");
            _foamParticleMat = new Material(sh)
            {
                name = "CotR_OasisFoamFallbackMat",
                mainTexture = EnsureDropletFallbackTexture(),
                renderQueue = SplashParticleRenderQueue,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            SetAlphaMatTint(_foamParticleMat, new Color(0.90f, 1.00f, 0.99f, 0.52f));
            return _foamParticleMat;
        }

        private static Texture2D EnsureDropletFallbackTexture()
        {
            if (_dropletFallbackTex != null) return _dropletFallbackTex;

            const int sz = 32;
            _dropletFallbackTex = new Texture2D(sz, sz, TextureFormat.RGBA32, false)
            {
                name = "CotR_OasisDropletTex",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };

            var px = new Color[sz * sz];
            float half = (sz - 1) * 0.5f;
            for (int y = 0; y < sz; y++)
            {
                for (int x = 0; x < sz; x++)
                {
                    float dx = (x - half) / half;
                    float dy = (y - half) / half;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    float a = Mathf.Clamp01(1f - d);
                    a = a * a * (3f - 2f * a);
                    px[y * sz + x] = new Color(1f, 1f, 1f, a);
                }
            }

            _dropletFallbackTex.SetPixels(px);
            _dropletFallbackTex.Apply();
            return _dropletFallbackTex;
        }

        private static void SetAlphaMatTint(Material mat, Color col)
        {
            if (mat == null) return;
            if (mat.HasProperty("_TintColor")) mat.SetColor("_TintColor", col);
            else if (mat.HasProperty("_Color")) mat.SetColor("_Color", col);
            else mat.color = col;
        }

        private static void SetFloatIfProp(Material m, string prop, float val)
        {
            if (m != null && m.HasProperty(prop)) m.SetFloat(prop, val);
        }

        private static void SetColorIfProp(Material m, string prop, Color val)
        {
            if (m != null && m.HasProperty(prop)) m.SetColor(prop, val);
        }
    }
}
