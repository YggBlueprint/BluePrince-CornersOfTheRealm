using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using BluePrinceExpansion.Orindia;
using BluePrinceExpansion.World;
using BluePrinceRooms;
using Il2Cpp;
using MelonLoader;
using MelonLoader.Utils;
using UnityEngine;

namespace BluePrinceExpansion.DebugTools
{
    /// <summary>
    /// Press [G] (or [B] fallback when viewing documents where [G] opens the Magnifying Glass)
    /// while in Mount Holly Estate to capture a geotagged visual-bug screenshot
    /// named with the player's world position and camera direction, plus a rich JSON sidecar
    /// (camera forward, crosshair raycast target object path, room/zone, weather & unlock state).
    ///
    /// Press [Z] specifically for Z-FIGHTING issues (flickering/overlapping coplanar textures
    /// at the center of the screen): tags the filename (`__zfighting`) and sidecar metadata
    /// (`IssueType: "z-fighting"`) and appends center-ray overlapping collider & renderer probes.
    ///
    /// Captures land in `<DebugCaptureRoot>\inbox\` (configurable via MelonPreferences or
    /// the `BP_DEBUG_CAPTURE_ROOT` environment variable).
    /// </summary>
    public sealed class DebugScreenshotCapture : IExpansionModule
    {
        public string Name => "DebugScreenshotCapture";
        public int Priority => 998;

        private static string ResolveDefaultCaptureRoot()
        {
            string envRoot = Environment.GetEnvironmentVariable("BP_DEBUG_CAPTURE_ROOT");
            if (!string.IsNullOrWhiteSpace(envRoot))
                return envRoot.Trim();
            return Path.Combine(MelonEnvironment.UserDataDirectory, "CornersOfTheRealm", "debug_captures");
        }

        private static readonly string DefaultCaptureRoot = ResolveDefaultCaptureRoot();

        private static MelonPreferences_Entry<string> _captureRootPref;

        private Camera _cachedMainCam;
        private float _lastCaptureTime = -10f;
        private float _pendingToastAt = -1f;
        private string _pendingToastText = "";

        public static string CaptureRootDir =>
            (_captureRootPref != null && !string.IsNullOrWhiteSpace(_captureRootPref.Value))
                ? _captureRootPref.Value.Trim()
                : DefaultCaptureRoot;

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            if (ExpansionCore.Prefs != null)
            {
                _captureRootPref = ExpansionCore.Prefs.CreateEntry(
                    "DebugCaptureRoot",
                    DefaultCaptureRoot,
                    "Root folder for [G]/[B]/[Z] debug screenshots (contains inbox/, in_progress/, processed/, unsure/)");
            }
            EnsureCaptureDirectories();
        }

        public void OnNewDay(int dayNumber)
        {
            _cachedMainCam = null;
            _pendingToastAt = -1f;
            _pendingToastText = "";
        }

        public void OnUpdate()
        {
            if (GridManager.Instance == null) return;

            // Show toast slightly AFTER CaptureScreenshot so the toast never covers the captured frame
            if (_pendingToastAt > 0f && Time.unscaledTime >= _pendingToastAt)
            {
                _pendingToastAt = -1f;
                if (!string.IsNullOrEmpty(_pendingToastText))
                {
                    GameBridge.ShowMessage(_pendingToastText, 2.4f);
                    _pendingToastText = "";
                }
            }

            bool pressedG = Input.GetKeyDown(KeyCode.G);
            bool pressedB = Input.GetKeyDown(KeyCode.B);
            bool pressedZ = Input.GetKeyDown(KeyCode.Z);
            if (!pressedG && !pressedB && !pressedZ) return;

            // Ignore modified chords
            if (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl) ||
                Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt))
                return;

            // 0.75s cooldown so accidental double-taps don't spam duplicate screenshots
            if (Time.unscaledTime - _lastCaptureTime < 0.75f) return;
            _lastCaptureTime = Time.unscaledTime;

            CaptureNow(pressedZ ? "Z" : (pressedG ? "G" : "B"));
        }


        public void CaptureNow(string triggerKey = "G")
        {
            try
            {
                string inboxDir = EnsureCaptureDirectories();

                var playerTf = ExpansionSceneCache.GetPlayerTransform();
                Vector3 playerPos = playerTf != null ? playerTf.position : Vector3.zero;
                var cam = ResolvePlayerCamera(playerTf, playerPos);

                Vector3 camPos = cam != null ? cam.transform.position : playerPos + new Vector3(0f, 1.6f, 0f);
                Vector3 camFwd = cam != null ? cam.transform.forward : (playerTf != null ? playerTf.forward : Vector3.forward);
                Vector3 camEuler = cam != null ? cam.transform.eulerAngles : (playerTf != null ? playerTf.eulerAngles : Vector3.zero);

                float yaw = NormalizeYaw(camEuler.y);
                float pitch = NormalizePitch(camEuler.x);
                string compass = YawToCompass(yaw);
                string roomName = ExpansionSceneCache.GetCurrentRoomName() ?? "";
                string zoneTag = DeriveZoneTag(playerPos, roomName);

                // Single one-shot raycast strictly on [G]/[B] press to identify exact GameObject + material under crosshair
                string hitPath = "";
                string hitMaterial = "";
                string hitShader = "";
                float? hitSpecular = null;
                Vector3 hitPoint = Vector3.zero;
                float hitDist = -1f;
                if (cam != null && Physics.Raycast(camPos, camFwd, out var hit, 60f))
                {
                    if (hit.collider != null)
                    {
                        hitPath = BuildHierarchyPath(hit.collider.transform);
                        hitPoint = hit.point;
                        hitDist = hit.distance;
                        try
                        {
                            var rend = hit.collider.GetComponent<Renderer>()
                                ?? hit.collider.GetComponentInParent<Renderer>();
                            var mat = rend != null ? rend.sharedMaterial : null;
                            if (mat != null)
                            {
                                hitMaterial = mat.name ?? "";
                                hitShader = mat.shader != null ? (mat.shader.name ?? "") : "";
                                if (mat.HasProperty("_SpecularOpacity"))
                                    hitSpecular = (float)Math.Round(mat.GetFloat("_SpecularOpacity"), 4);
                            }
                        }
                        catch { }
                    }
                }

                // One-shot downward floor probe strictly on [G]/[B] press (aids stair/floating/fall-through triage)
                string floorHitPath = "";
                float? floorGapMeters = null;
                try
                {
                    if (Physics.Raycast(playerPos + Vector3.up * 0.5f, Vector3.down, out var fhit, 25f, ~0, QueryTriggerInteraction.Ignore)
                        && fhit.collider != null)
                    {
                        floorHitPath = BuildHierarchyPath(fhit.collider.transform);
                        floorGapMeters = (float)Math.Round(playerPos.y - fhit.point.y, 3);
                    }
                }
                catch { }

                // One-shot nearby active lights sample (top 6 closest within 18m)
                var nearbyLights = TriggerCollectNearbyLights(playerPos, hitDist >= 0f ? hitPoint : playerPos);

                bool isZFighting = string.Equals(triggerKey, "Z", StringComparison.OrdinalIgnoreCase);
                string issueType = isZFighting ? "z-fighting" : "general";
                string agentHint = isZFighting
                    ? "Player pressed [Z] to report Z-FIGHTING (coplanar/overlapping surfaces flickering during camera/player movement) at the center of the screen. A single static frame may look clean or only subtly artifacted — inspect ZFightingColliderHits and ZFightingRayRenderers to pinpoint the overlapping meshes."
                    : null;
                var zColliderHits = (isZFighting && cam != null)
                    ? TriggerCollectZFightingColliders(camPos, camFwd)
                    : null;
                var zRayRenderers = (isZFighting && cam != null)
                    ? TriggerCollectZFightingRenderers(camPos, camFwd, hitDist, hitPoint)
                    : null;

                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
                string posStr = string.Format(
                    CultureInfo.InvariantCulture,
                    "X{0:0.0}_Y{1:0.0}_Z{2:0.0}",
                    playerPos.x, playerPos.y, playerPos.z);
                string dirStr = string.Format(
                    CultureInfo.InvariantCulture,
                    "yaw{0:000}{1}_p{2:+00;-00;00}",
                    Mathf.RoundToInt(yaw) % 360, compass, Mathf.RoundToInt(pitch));

                string suffix = isZFighting ? "__zfighting" : "";
                string stem = $"{stamp}__pos_{posStr}__dir_{dirStr}__{SanitizeToken(zoneTag)}{suffix}";
                string pngPath = Path.Combine(inboxDir, stem + ".png");
                string jsonPath = Path.Combine(inboxDir, stem + ".json");

                // Trigger Unity render-thread screenshot BEFORE scheduling any on-screen toast
                ScreenCapture.CaptureScreenshot(pngPath);

                // Write companion metadata sidecar for the automated visual-triage agent
                var meta = new CaptureMetadata
                {
                    Timestamp = DateTime.Now.ToString("o", CultureInfo.InvariantCulture),
                    ScreenshotFile = stem + ".png",
                    TriggerKey = triggerKey,
                    IssueType = issueType,
                    AgentHint = agentHint,
                    Zone = zoneTag,
                    CurrentRoom = roomName,
                    Day = GameBridge.Day(),
                    SaveSlot = GameBridge.SaveSlot(),
                    EastGardenUnlocked = EastGardenPergolaController.IsUnlocked,
                    ActiveWeather = WeatherAndGroundsController.ActiveWeatherColor.ToString(),
                    InOrindianB2 = OrindianCastleGrid.IsPlayerInOrindianCastle,
                    PlayerPos = new Vec3Dto(playerPos),
                    CameraPos = new Vec3Dto(camPos),
                    CameraForward = new Vec3Dto(camFwd),
                    CameraYawDeg = (float)Math.Round(yaw, 1),
                    CameraPitchDeg = (float)Math.Round(pitch, 1),
                    Compass = compass,
                    CrosshairHitPath = hitPath,
                    CrosshairHitPoint = hitDist >= 0f ? new Vec3Dto(hitPoint) : null,
                    CrosshairHitDistance = hitDist >= 0f ? (float)Math.Round(hitDist, 2) : -1f,
                    CrosshairHitMaterial = hitMaterial,
                    CrosshairHitShader = hitShader,
                    CrosshairHitSpecularOpacity = hitSpecular,
                    FloorHitPath = floorHitPath,
                    FloorGapMeters = floorGapMeters,
                    NearbyActiveLights = nearbyLights,
                    ZFightingColliderHits = zColliderHits,
                    ZFightingRayRenderers = zRayRenderers
                };

                var jsonOpts = new JsonSerializerOptions { WriteIndented = true };
                File.WriteAllText(jsonPath, JsonSerializer.Serialize(meta, jsonOpts));

                _pendingToastText = isZFighting
                    ? string.Format(
                        CultureInfo.InvariantCulture,
                        "[Z] Saved Z-FIGHTING snapshot: ({0:0.0}, {1:0.0}, {2:0.0}) • {3:0}° {4} p{5:+0;-0;0}",
                        playerPos.x, playerPos.y, playerPos.z, yaw, compass, pitch)
                    : string.Format(
                        CultureInfo.InvariantCulture,
                        "[{0}] Saved snapshot: ({1:0.0}, {2:0.0}, {3:0.0}) • {4:0}° {5} p{6:+0;-0;0}",
                        triggerKey, playerPos.x, playerPos.y, playerPos.z, yaw, compass, pitch);
                _pendingToastAt = Time.unscaledTime + 0.25f;

                ExpansionCore.Log.Msg($"[DebugScreenshotCapture] [{triggerKey}] Captured '{pngPath}' (issue='{issueType}', hit='{hitPath}', dist={hitDist:0.0}m).");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[DebugScreenshotCapture] Capture failed: {ex.Message}");
            }
        }

        private Camera ResolvePlayerCamera(Transform playerTf, Vector3 playerPos)
        {
            // Prefer the active FirstPersonCharacter camera attached to the player over Camera.main
            // (Camera.main in level2 can resolve to off-map MainCamera-tagged cameras at Y=-1000).
            if (_cachedMainCam != null && _cachedMainCam.isActiveAndEnabled &&
                (_cachedMainCam.transform.position - playerPos).sqrMagnitude <= 400f)
            {
                return _cachedMainCam;
            }

            _cachedMainCam = null;
            if (playerTf != null)
            {
                var fpsCam = playerTf.GetComponentInChildren<Camera>(false);
                if (fpsCam != null && fpsCam.isActiveAndEnabled)
                {
                    _cachedMainCam = fpsCam;
                    return _cachedMainCam;
                }
            }

            var main = Camera.main;
            if (main != null && main.isActiveAndEnabled &&
                (main.transform.position - playerPos).sqrMagnitude <= 400f)
            {
                _cachedMainCam = main;
                return _cachedMainCam;
            }

            return null;
        }

        private static string EnsureCaptureDirectories()
        {
            string root = CaptureRootDir;
            string inbox = Path.Combine(root, "inbox");
            Directory.CreateDirectory(inbox);
            Directory.CreateDirectory(Path.Combine(root, "in_progress"));
            Directory.CreateDirectory(Path.Combine(root, "processed"));
            Directory.CreateDirectory(Path.Combine(root, "unsure"));
            return inbox;
        }

        private static float NormalizeYaw(float eulerY)
        {
            float y = eulerY % 360f;
            if (y < 0f) y += 360f;
            return y;
        }

        private static float NormalizePitch(float eulerX)
        {
            // Unity +X pitch looks DOWN; convert to intuitive signed elevation (-90 down .. +90 up)
            float x = eulerX % 360f;
            if (x > 180f) x -= 360f;
            return -x;
        }

        private static string YawToCompass(float yaw)
        {
            string[] dirs = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };
            int idx = Mathf.RoundToInt(yaw / 45f) % 8;
            if (idx < 0) idx += 8;
            return dirs[idx];
        }

        private static string DeriveZoneTag(Vector3 pos, string roomName)
        {
            if (OrindianCastleGrid.IsPlayerInOrindianCastle) return "OrindianB2";
            if (pos.x >= 59.5f && pos.x <= 76.5f && pos.z >= 1.0f && pos.z <= 22.0f && pos.y > -4.0f) return "EastPergola";
            if (pos.x >= 59.5f && pos.x <= 76.5f && pos.z > 22.0f && pos.z <= 98.0f && pos.y > -4.0f) return "EastGarden";
            if (pos.z >= 99.0f && pos.x >= 8.0f && pos.x <= 62.0f && pos.y > -3.0f) return "Belvedere";
            if (pos.y < -4.5f) return "Underground";
            if (pos.z < 9.5f || pos.x < 9.5f || pos.x > 60.5f) return "EstateGrounds";
            if (!string.IsNullOrWhiteSpace(roomName)) return roomName;
            return "Manor";
        }

        private static string SanitizeToken(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "Zone";
            var sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length && sb.Length < 28; i++)
            {
                char ch = raw[i];
                if (char.IsLetterOrDigit(ch)) sb.Append(ch);
                else if (ch == '-' || ch == '_') sb.Append(ch);
            }
            return sb.Length > 0 ? sb.ToString() : "Zone";
        }

        private static string BuildHierarchyPath(Transform t)
        {
            if (t == null) return "";
            var stack = new System.Collections.Generic.List<string>(8);
            var cur = t;
            int guard = 0;
            while (cur != null && guard++ < 24)
            {
                stack.Add(cur.name);
                cur = cur.parent;
            }
            var sb = new StringBuilder(128);
            for (int i = stack.Count - 1; i >= 0; i--)
            {
                sb.Append('/');
                sb.Append(stack[i]);
            }
            return sb.ToString();
        }

        private sealed class Vec3Dto
        {
            public float X { get; set; }
            public float Y { get; set; }
            public float Z { get; set; }

            public Vec3Dto(Vector3 v)
            {
                X = (float)Math.Round(v.x, 2);
                Y = (float)Math.Round(v.y, 2);
                Z = (float)Math.Round(v.z, 2);
            }
        }

        private static System.Collections.Generic.List<string> TriggerCollectNearbyLights(Vector3 playerPos, Vector3 focusPos)
        {
            var results = new System.Collections.Generic.List<string>(6);
            try
            {
                var lights = UnityEngine.Object.FindObjectsOfType<Light>();
                if (lights == null || lights.Length == 0) return results;

                var scored = new System.Collections.Generic.List<(float distSq, Light l)>(16);
                for (int i = 0; i < lights.Length; i++)
                {
                    var l = lights[i];
                    if (l == null || !l.enabled || !l.gameObject.activeInHierarchy || l.intensity <= 0.001f)
                        continue;
                    if (l.type == LightType.Directional)
                    {
                        scored.Add((0f, l));
                        continue;
                    }
                    float dSq = Math.Min((l.transform.position - playerPos).sqrMagnitude, (l.transform.position - focusPos).sqrMagnitude);
                    float maxR = Math.Max(18f, l.range + 4f);
                    if (dSq <= maxR * maxR)
                        scored.Add((dSq, l));
                }

                scored.Sort((a, b) => a.distSq.CompareTo(b.distSq));
                int take = Math.Min(6, scored.Count);
                for (int i = 0; i < take; i++)
                {
                    var (dSq, l) = scored[i];
                    float d = Mathf.Sqrt(dSq);
                    results.Add(string.Format(
                        CultureInfo.InvariantCulture,
                        "{0} ({1}, int={2:0.2}, range={3:0.1}m, dist={4:0.1}m, shadows={5})",
                        l.gameObject.name, l.type, l.intensity, l.range, d, l.shadows));
                }
            }
            catch { }
            return results;
        }

        private static System.Collections.Generic.List<string> TriggerCollectZFightingColliders(Vector3 camPos, Vector3 camFwd)
        {
            var results = new System.Collections.Generic.List<string>(10);
            try
            {
                var hits = Physics.RaycastAll(camPos, camFwd, 60f, ~0, QueryTriggerInteraction.Ignore);
                if (hits == null || hits.Length == 0) return results;

                var sorted = new System.Collections.Generic.List<(float dist, RaycastHit hit)>(hits.Length);
                for (int i = 0; i < hits.Length; i++)
                {
                    var h = hits[i];
                    if (h.collider != null)
                        sorted.Add((h.distance, h));
                }

                sorted.Sort((a, b) => a.dist.CompareTo(b.dist));
                int take = Math.Min(10, sorted.Count);
                for (int i = 0; i < take; i++)
                {
                    var h = sorted[i].hit;
                    string path = BuildHierarchyPath(h.collider.transform);
                    string matName = "";
                    string shaderName = "";
                    try
                    {
                        var rend = h.collider.GetComponent<Renderer>()
                            ?? h.collider.GetComponentInParent<Renderer>();
                        var mat = rend != null ? rend.sharedMaterial : null;
                        if (mat != null)
                        {
                            matName = mat.name ?? "";
                            shaderName = mat.shader != null ? (mat.shader.name ?? "") : "";
                        }
                    }
                    catch { }

                    results.Add(string.Format(
                        CultureInfo.InvariantCulture,
                        "dist={0:0.000}m | path={1} | mat={2} | shader={3} | normal=({4:0.00},{5:0.00},{6:0.00})",
                        h.distance, path, matName, shaderName, h.normal.x, h.normal.y, h.normal.z));
                }
            }
            catch { }
            return results;
        }

        private static System.Collections.Generic.List<string> TriggerCollectZFightingRenderers(
            Vector3 camPos, Vector3 camFwd, float hitDist, Vector3 hitPoint)
        {
            var results = new System.Collections.Generic.List<string>(12);
            try
            {
                var renderers = UnityEngine.Object.FindObjectsOfType<Renderer>();
                if (renderers == null || renderers.Length == 0) return results;

                var ray = new Ray(camPos, camFwd);
                var scored = new System.Collections.Generic.List<(float focusDist, float enterDist, Renderer r)>(16);
                for (int i = 0; i < renderers.Length; i++)
                {
                    var r = renderers[i];
                    if (r == null || !r.enabled || !r.gameObject.activeInHierarchy)
                        continue;

                    Bounds b = r.bounds;
                    if (!b.IntersectRay(ray, out float enterDist))
                        continue;
                    if (enterDist > 60f || enterDist < -0.5f)
                        continue;

                    float focusDist = hitDist >= 0f
                        ? Mathf.Sqrt(SqrDistanceToBounds(b, hitPoint))
                        : enterDist;

                    if (hitDist >= 0f && focusDist > 1.5f && Math.Abs(enterDist - hitDist) > 2.0f)
                        continue;

                    scored.Add((focusDist, enterDist, r));
                }

                scored.Sort((a, b) =>
                {
                    int cmp = a.focusDist.CompareTo(b.focusDist);
                    return cmp != 0 ? cmp : a.enterDist.CompareTo(b.enterDist);
                });

                int take = Math.Min(12, scored.Count);
                for (int i = 0; i < take; i++)
                {
                    var (focusDist, enterDist, r) = scored[i];
                    string path = BuildHierarchyPath(r.transform);
                    string matName = "";
                    string shaderName = "";
                    int queue = -1;
                    try
                    {
                        var mat = r.sharedMaterial;
                        if (mat != null)
                        {
                            matName = mat.name ?? "";
                            shaderName = mat.shader != null ? (mat.shader.name ?? "") : "";
                            queue = mat.renderQueue;
                        }
                    }
                    catch { }

                    results.Add(string.Format(
                        CultureInfo.InvariantCulture,
                        "distToHit={0:0.000}m | rayEnter={1:0.000}m | path={2} | mat={3} | shader={4} | queue={5} | layer={6}",
                        focusDist, enterDist, path, matName, shaderName, queue, r.gameObject.layer));
                }
            }
            catch { }
            return results;
        }

        private static float SqrDistanceToBounds(Bounds b, Vector3 p)
        {
            Vector3 min = b.min;
            Vector3 max = b.max;
            float dx = p.x < min.x ? (min.x - p.x) : (p.x > max.x ? (p.x - max.x) : 0f);
            float dy = p.y < min.y ? (min.y - p.y) : (p.y > max.y ? (p.y - max.y) : 0f);
            float dz = p.z < min.z ? (min.z - p.z) : (p.z > max.z ? (p.z - max.z) : 0f);
            return dx * dx + dy * dy + dz * dz;
        }

        private sealed class CaptureMetadata
        {
            public string Timestamp { get; set; }
            public string ScreenshotFile { get; set; }
            public string TriggerKey { get; set; }
            public string IssueType { get; set; }
            public string AgentHint { get; set; }
            public string Zone { get; set; }
            public string CurrentRoom { get; set; }
            public int Day { get; set; }
            public int SaveSlot { get; set; }
            public bool EastGardenUnlocked { get; set; }
            public string ActiveWeather { get; set; }
            public bool InOrindianB2 { get; set; }
            public Vec3Dto PlayerPos { get; set; }
            public Vec3Dto CameraPos { get; set; }
            public Vec3Dto CameraForward { get; set; }
            public float CameraYawDeg { get; set; }
            public float CameraPitchDeg { get; set; }
            public string Compass { get; set; }
            public string CrosshairHitPath { get; set; }
            public Vec3Dto CrosshairHitPoint { get; set; }
            public float CrosshairHitDistance { get; set; }
            public string CrosshairHitMaterial { get; set; }
            public string CrosshairHitShader { get; set; }
            public float? CrosshairHitSpecularOpacity { get; set; }
            public string FloorHitPath { get; set; }
            public float? FloorGapMeters { get; set; }
            public System.Collections.Generic.List<string> NearbyActiveLights { get; set; }
            public System.Collections.Generic.List<string> ZFightingColliderHits { get; set; }
            public System.Collections.Generic.List<string> ZFightingRayRenderers { get; set; }
        }
    }
}
