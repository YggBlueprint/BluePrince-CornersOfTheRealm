using System;
using System.Reflection;
using BluePrinceExpansion.World;
using BluePrinceFramework.Interaction;
using BluePrinceFramework.Persistence;
using BluePrinceFramework.Scene;
using BluePrinceFramework.UI;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppTMPro;
using UnityEngine;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.Powers
{
    /// <summary>
    /// World vista interaction for Nuance Paraglider:
    /// When the player has Nuance equipped with air-drop uses remaining during Green windy weather,
    /// stands in The Belvedere or the Orindian Ruins Overlook past Blackbridge Grotto, and gazes
    /// directly at an unobstructed distant Reddington for ~1.35s:
    ///   1. Switches the center reticle to the Nuance Glider icon (registered natively into
    ///      `/Global Manager`'s `Cursors` array via <see cref="CursorArbitrator"/>).
    ///   2. Slides up a native 3D Nuance Glider prop + cloned vanilla `[E] Glide` / `[Y] Glide` prompt
    ///      in the lower-left corner (matching vanilla `/UI OVERLAY CAM/The Lower Left` Upgrade Disk UX,
    ///      whose Rewired `TestButton` tracks `"use item"`).
    ///   3. Pressing `"use item"` (`E` on KB / `Y`/`Triangle` on controller) — or primary interact
    ///      (Left-Click / `A`/`Cross`) — launches the first-person wing-unfold &amp; leap sequence
    ///      off the overlook directly into Reddington's Glider Terrace (0 Steps, 1 Glider use).
    /// </summary>
    public sealed partial class NuanceParaglider
    {
        private const string VistaCursorOwnerKey = "NuanceParaglider.ReddingtonVista";
        private const string NuancePropResource = "BluePrinceExpansion.Props.memento_nuance.obj";
        private const string NuanceCursorPngResource = "BluePrinceExpansion.Mementos.nuance.png";

        // Timing & ergonomics constants
        private const float GazeActivationDuration = 1.35f;   // 1-2s deliberate gaze required before activating
        private const float GazeDecayRate = 2.6f;             // Smooth decay if player looks away before activation
        private const float ActiveLookAwayGrace = 0.22f;      // Small grace window once active so micro-jitter won't flicker
        private const float LowerLeftSlideInDuration = 0.28f; // Smooth pop-up matching vanilla The Lower Left
        private const float LowerLeftSlideOutDuration = 0.20f;

        // Verified fallback world bounds of /TERRAIN/EAST SECTOR/_COURT CLIFF/ORINDIAN RUINS/Alternate Views/BAKES/_Combined Mesh [LAYER 2 - no shadows]
        private static readonly Vector3 FallbackReddingtonCenter = new Vector3(-6.758f, 5.931f, 442.646f);
        private static readonly Vector3 FallbackReddingtonSize = new Vector3(61.605f, 25.412f, 30.303f);

        // Verified vanilla /UI OVERLAY CAM/The Lower Left/left items Position 1 (retracted) -> Position 2 (shown)
        private static readonly Vector3 LowerLeftPosHidden = new Vector3(-0.054f, -0.17f, -0.04f);
        private static readonly Vector3 LowerLeftPosShown = Vector3.zero;

        // Solid world obstacle mask: exclude IgnoreRaycast(2), Water(4), UI(5), Layer13(13), Draft(20), UI docs(28-30)
        private const int LosObstacleLayerMask =
            ~((1 << 2) | (1 << 4) | (1 << 5) | (1 << 13) | (1 << 20) | (1 << 28) | (1 << 29) | (1 << 30));

        // Cross-day persistent custom cursor texture (DontUnloadUnusedAsset)
        private static Texture2D _nuanceWorldCursorTex;

        // Per-day / per-scene cached references (invalidated on GridManager.Instance.Pointer)
        private IntPtr _vistaCachedGridPtr = IntPtr.Zero;
        private GameObject _reddingtonVistaGo;
        private MeshRenderer _reddingtonVistaMr;
        private int _orindianRuinsColId;
        private float _nextVistaLookupAt;
        private FirstPersonController _vistaCachedFpc;
        private float _nextFpcLookupAt;
        private int _gliderCursorIndex = -1;
        private float _nextCursorRegisterAt;

        // Native Lower-Left 3D Nuance Glider + cloned "[E] Glide" rig (siblings under /UI OVERLAY CAM/The Lower Left)
        private GameObject _vanillaLowerLeftTextPopGo;
        private GameObject _lowerLeftGliderPivotGo;
        private GameObject _lowerLeftGliderModelGo;
        private GameObject _lowerLeftGlideTextGo;
        private float _nextLowerLeftBuildAt;
        private bool _lowerLeftBuildAttempted;

        // Zero-alloc raycast buffer
        private Il2CppStructArray<RaycastHit> _losHitBuffer;

        // Live gaze & prompt animation state
        private float _gazeSeconds;
        private float _activeOffTargetTimer;
        private bool _vistaPromptActive;
        private bool _gliderCursorClaimed;
        private float _lowerLeftSlideT;
        private float _lowerLeftIdlePhase;
        private float _lastTriggerCooldownAt;

#if DEBUG
        // Lightweight diagnostic snapshot fields (updated only while in Belvedere/Overlook & eligible)
        private bool _dbgEligible;
        private bool _dbgInZone;
        private bool _dbgAimHit;
        private bool _dbgUnobstructed;
        private float _dbgRayDist;
        private string _dbgBlockerName = "";
#endif

        private void ResetReddingtonVistaForNewDay()
        {
            ReleaseVistaCursor();
            DestroyLowerLeftPromptRig();

            _vistaCachedGridPtr = IntPtr.Zero;
            _reddingtonVistaGo = null;
            _reddingtonVistaMr = null;
            _orindianRuinsColId = 0;
            _nextVistaLookupAt = 0f;
            _vistaCachedFpc = null;
            _nextFpcLookupAt = 0f;
            _gliderCursorIndex = -1;
            _nextCursorRegisterAt = 0f;
            _vanillaLowerLeftTextPopGo = null;
            _nextLowerLeftBuildAt = 0f;
            _lowerLeftBuildAttempted = false;

            _gazeSeconds = 0f;
            _activeOffTargetTimer = 0f;
            _vistaPromptActive = false;
            _gliderCursorClaimed = false;
            _lowerLeftSlideT = 0f;
            _lowerLeftIdlePhase = 0f;
            _lastTriggerCooldownAt = 0f;
        }

        private void DestroyLowerLeftPromptRig()
        {
            if (_lowerLeftGliderPivotGo != null)
            {
                Object.Destroy(_lowerLeftGliderPivotGo);
                _lowerLeftGliderPivotGo = null;
                _lowerLeftGliderModelGo = null;
            }
            if (_lowerLeftGlideTextGo != null)
            {
                Object.Destroy(_lowerLeftGlideTextGo);
                _lowerLeftGlideTextGo = null;
            }
        }

        private void TickReddingtonVistaInteraction()
        {
            var gm = GridManager.Instance;
            if (gm == null)
            {
                if (_vistaPromptActive || _gliderCursorClaimed || _lowerLeftSlideT > 0f)
                    DeactivateVistaImmediate();
                return;
            }

            IntPtr ptr = gm.Pointer;
            if (ptr != _vistaCachedGridPtr)
            {
                ResetReddingtonVistaForNewDay();
                _vistaCachedGridPtr = ptr;
            }

            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);

            // Fast O(1) eligibility gate — zero scene queries or raycasts anywhere else in the game
            bool eligible =
                _usesRemainingToday > 0 &&
                SigilManager.IsEquipped(RealmId.Nuance) &&
                IsGreenMoraJaiWindActive() &&
                !ReddingtonZoneController.IsInReddington &&
                !ReddingtonZoneController.IsDriveSequenceActive &&
                !IsAirDropActive &&
                !QuickSaveRuntimeGate.IsQuickLoadActive &&
                !NativeBlueprintUi.HasActiveModal &&
                !NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen() &&
                !NativeDocumentHelper.IsDocumentOpen() &&
                !NativeItemFoundShowcase.IsActive &&
                !PermanentUnlockManager.IsSequenceRunning &&
                Time.timeScale > 0.01f &&
                IsGameplayReticleLocked();

#if DEBUG
            _dbgEligible = eligible;
#endif

            if (!eligible)
            {
                _gazeSeconds = 0f;
                _activeOffTargetTimer = 0f;
                if (_vistaPromptActive || _gliderCursorClaimed)
                    DeactivateVistaPrompt();
                TickLowerLeftSlideAnimation(show: false, dt);
                return;
            }

            var playerTf = ExpansionSceneCache.GetPlayerTransform();
            if (playerTf == null)
            {
                TickLowerLeftSlideAnimation(show: false, dt);
                return;
            }

            Vector3 playerPos = playerTf.position;
            bool inZone = IsPlayerInBelvedereOrOverlook(playerPos);
#if DEBUG
            _dbgInZone = inZone;
#endif
            if (!inZone)
            {
                _gazeSeconds = 0f;
                _activeOffTargetTimer = 0f;
                if (_vistaPromptActive || _gliderCursorClaimed)
                    DeactivateVistaPrompt();
                TickLowerLeftSlideAnimation(show: false, dt);
                return;
            }

            // Ensure FPS controller is enabled (skip during dawn intro, pause, or cutscenes)
            var fpc = GetCachedVistaFpc(playerTf);
            if (fpc != null && !fpc.enabled)
            {
                _gazeSeconds = 0f;
                _activeOffTargetTimer = 0f;
                if (_vistaPromptActive || _gliderCursorClaimed)
                    DeactivateVistaPrompt();
                TickLowerLeftSlideAnimation(show: false, dt);
                return;
            }

            // Yield to any closer world interactable or vanilla Lower Left prompt
            bool otherWorldHover = CursorArbitrator.WorldHoverOwnerCount > (_gliderCursorClaimed ? 1 : 0);
            bool vanillaLowerLeftBusy = _vanillaLowerLeftTextPopGo != null && _vanillaLowerLeftTextPopGo.activeInHierarchy;
            if (!otherWorldHover && !_gliderCursorClaimed)
            {
                var nc = CursorArbitrator.GetCachedNewCursorVar();
                if (nc != null && nc.Value != CursorArbitrator.CursorExplorationReticle &&
                    nc.Value != CursorArbitrator.CursorMenuArrow &&
                    nc.Value != CursorArbitrator.CursorInvisible &&
                    nc.Value != _gliderCursorIndex)
                {
                    otherWorldHover = true;
                }
            }

            bool gazingAtUnobstructedReddington = !otherWorldHover && !vanillaLowerLeftBusy &&
                                                  IsLookingDirectlyAtUnobstructedReddington(playerTf, _vistaPromptActive);

            if (gazingAtUnobstructedReddington)
            {
                _activeOffTargetTimer = 0f;
                if (!_vistaPromptActive)
                {
                    _gazeSeconds += dt;
                    if (_gazeSeconds >= GazeActivationDuration)
                    {
                        ActivateVistaPrompt();
                    }
                }
            }
            else
            {
                if (_vistaPromptActive)
                {
                    _activeOffTargetTimer += dt;
                    if (otherWorldHover || vanillaLowerLeftBusy || _activeOffTargetTimer >= ActiveLookAwayGrace)
                    {
                        _gazeSeconds = 0f;
                        _activeOffTargetTimer = 0f;
                        DeactivateVistaPrompt();
                    }
                }
                else if (_gazeSeconds > 0f)
                {
                    _gazeSeconds = Mathf.Max(0f, _gazeSeconds - dt * GazeDecayRate);
                }
            }

            // Maintain cursor & lower-left animation while active
            if (_vistaPromptActive)
            {
                EnsureGliderCursorClaimed();
                TickLowerLeftSlideAnimation(show: true, dt);

                bool useItemDown =
                    ExpansionInputService.GetButtonDown(ExpansionInputService.ActionUseItem) ||
                    (ExpansionInputService.IsControllerActive() &&
                     ExpansionInputService.GetButtonDown(ExpansionInputService.ActionTopButton));

                if (Time.unscaledTime >= _lastTriggerCooldownAt &&
                    (useItemDown ||
                     Input.GetKeyDown(KeyCode.E) ||
                     Input.GetMouseButtonDown(0) ||
                     ExpansionInputService.IsWorldInteractDown()))
                {
                    _lastTriggerCooldownAt = Time.unscaledTime + 0.5f;
                    WorldInteractionService.Instance.SuppressClicksForFrames(2);
                    DeactivateVistaImmediate();
                    BeginWorldGlideToReddington();
                }
            }
            else
            {
                TickLowerLeftSlideAnimation(show: false, dt);
            }
        }

        private static bool IsPlayerInBelvedereOrOverlook(Vector3 p)
        {
            // 1. The Belvedere behind Room 46 (excluding Room 46 interior X[30.2..39.8], Z[99.6..109.6])
            bool inBelvedere =
                p.y > -2.0f &&
                p.z >= 99.6f && p.z <= 121.5f &&
                p.x >= 9.0f && p.x <= 61.0f &&
                !(p.x >= 30.2f && p.x <= 39.8f && p.z >= 99.6f && p.z <= 109.6f);
            if (inBelvedere) return true;

            // 2. Orindian Ruins Overlook past Blackbridge Grotto (cliff terrace X[62.5..98.5], Z[57..109],
            //    excluding the lower East Garden floor at X < 73.5, Y < 1.35)
            bool inOverlook =
                p.z >= 57.0f && p.z <= 109.0f &&
                ((p.x >= 73.5f && p.x <= 98.5f && p.y >= -4.5f) ||
                 (p.x >= 62.5f && p.x < 73.5f && p.y >= 1.35f));
            return inOverlook;
        }

        private FirstPersonController GetCachedVistaFpc(Transform playerTf)
        {
            if (_vistaCachedFpc != null) return _vistaCachedFpc;
            if (Time.unscaledTime < _nextFpcLookupAt) return null;
            _nextFpcLookupAt = Time.unscaledTime + 2.0f;
            _vistaCachedFpc = playerTf.GetComponent<FirstPersonController>();
            return _vistaCachedFpc;
        }

        private bool IsLookingDirectlyAtUnobstructedReddington(Transform playerTf, bool useHysteresis)
        {
            var cam = GameSceneCache.GetPlayerCamera();
            if (cam == null) return false;

            if (!EnsureReddingtonVistaMeshCached())
                return false;

            if (_reddingtonVistaGo == null || !_reddingtonVistaGo.activeInHierarchy)
                return false;

            Bounds targetBounds = (_reddingtonVistaMr != null && _reddingtonVistaMr.enabled && _reddingtonVistaMr.bounds.size.sqrMagnitude > 1f)
                ? _reddingtonVistaMr.bounds
                : new Bounds(FallbackReddingtonCenter, FallbackReddingtonSize);

            // Pad slightly so aiming anywhere across Reddington's visible town buildings, archway, and banners
            // registers cleanly (~2 deg horizontal / ~1.3 deg vertical grace), with extra hysteresis while active
            Vector3 pad = useHysteresis
                ? new Vector3(18f, 12f, 14f)
                : new Vector3(12f, 8f, 10f);
            targetBounds.Expand(pad * 2f);

            var ray = new Ray(cam.transform.position, cam.transform.forward);
            bool aimHit = targetBounds.IntersectRay(ray, out float hitDist) && hitDist > 150f && hitDist < 650f;
#if DEBUG
            _dbgAimHit = aimHit;
            _dbgRayDist = hitDist;
#endif
            if (!aimHit)
            {
#if DEBUG
                _dbgUnobstructed = false;
                _dbgBlockerName = "";
#endif
                return false;
            }

            if (_losHitBuffer == null)
                _losHitBuffer = new Il2CppStructArray<RaycastHit>(16);

            float losMaxDist = Mathf.Min(hitDist - 2.0f, 260.0f);
            int count = Physics.RaycastNonAlloc(ray, _losHitBuffer, losMaxDist, LosObstacleLayerMask, QueryTriggerInteraction.Ignore);

            for (int i = 0; i < count; i++)
            {
                var h = _losHitBuffer[i];
                var col = h.collider;
                if (col == null) continue;
                if (h.distance < 0.15f) continue;

                // Ignore player's own CharacterController / body colliders
                Transform ct = col.transform;
                if (ct == playerTf || ct.IsChildOf(playerTf))
                    continue;

                // Ignore Belvedere's invisible fall-prevention air above the waist-high stone balustrades
                int colId = col.GetInstanceID();
                if (BelvedereController.IsBalustradeSafetyAirHit(colId, h.point.y))
                    continue;

                // Ignore the Overlook's invisible outer cliff-rim safety fence above open air
                // while keeping all 4 stone columns, entrance walls, and stone parapet strictly solid
                if (IsOverlookSafetyFenceAirHit(colId, h.point, h.normal))
                    continue;

#if DEBUG
                _dbgUnobstructed = false;
                _dbgBlockerName = col.name ?? "collider";
#endif
                return false;
            }

#if DEBUG
            _dbgUnobstructed = true;
            _dbgBlockerName = "";
#endif
            return true;
        }

        private static bool IsGameplayReticleLocked()
        {
            try
            {
                return CustomCursorRenderer.LockCursor;
            }
            catch
            {
                return !(Cursor.lockState == CursorLockMode.None && Cursor.visible);
            }
        }

        private bool IsOverlookSafetyFenceAirHit(int colId, Vector3 hitPt, Vector3 hitNormal)
        {
            if (colId == 0 || colId != _orindianRuinsColId) return false;
            if (hitPt.y < 1.95f || hitPt.z < 96.8f || hitNormal.z >= -0.55f) return false;

            // Keep both real Orindian Ruins column pairs solid visual obstructions!
            // West column pair: X[68.8..72.6], Z[94.3..99.1]
            if (hitPt.x >= 68.8f && hitPt.x <= 72.6f && hitPt.z >= 94.3f && hitPt.z <= 99.1f)
                return false;
            // North-East column pair: X[76.5..81.1], Z[100.1..103.9]
            if (hitPt.x >= 76.5f && hitPt.x <= 81.1f && hitPt.z >= 100.1f && hitPt.z <= 103.9f)
                return false;

            return true;
        }

        private bool EnsureReddingtonVistaMeshCached()
        {
            if (_reddingtonVistaGo != null && _orindianRuinsColId != 0) return true;
            if (Time.unscaledTime < _nextVistaLookupAt) return _reddingtonVistaGo != null;
            _nextVistaLookupAt = Time.unscaledTime + 2.5f;

            var terrain = ExpansionSceneCache.GetTerrainRoot();
            if (terrain == null) return _reddingtonVistaGo != null;

            if (_reddingtonVistaGo == null)
            {
                var tf = terrain.transform.Find("EAST SECTOR/_COURT CLIFF/ORINDIAN RUINS/Alternate Views/BAKES/_Combined Mesh [LAYER 2 - no shadows]");
                if (tf != null)
                {
                    _reddingtonVistaGo = tf.gameObject;
                    _reddingtonVistaMr = tf.GetComponent<MeshRenderer>();
                }
            }

            if (_orindianRuinsColId == 0)
            {
                var colTf = terrain.transform.Find("EAST SECTOR/_COURT CLIFF/ORINDIAN RUINS/COLLIDER");
                if (colTf != null)
                {
                    var col = colTf.GetComponent<Collider>();
                    if (col != null) _orindianRuinsColId = col.GetInstanceID();
                }
            }

            return _reddingtonVistaGo != null;
        }

        private void ActivateVistaPrompt()
        {
            _vistaPromptActive = true;
            EnsureLowerLeftPromptRigBuilt();
            EnsureGliderCursorClaimed();
        }

        private void DeactivateVistaPrompt()
        {
            _vistaPromptActive = false;
            ReleaseVistaCursor();
        }

        private void DeactivateVistaImmediate()
        {
            _vistaPromptActive = false;
            _gazeSeconds = 0f;
            _activeOffTargetTimer = 0f;
            _lowerLeftSlideT = 0f;
            ReleaseVistaCursor();

            if (_lowerLeftGliderPivotGo != null)
            {
                _lowerLeftGliderPivotGo.transform.localPosition = LowerLeftPosHidden;
                if (_lowerLeftGliderPivotGo.activeSelf)
                    _lowerLeftGliderPivotGo.SetActive(false);
            }
            if (_lowerLeftGlideTextGo != null && _lowerLeftGlideTextGo.activeSelf)
                _lowerLeftGlideTextGo.SetActive(false);
        }

        // --------------------------------------------------------------------
        // Native Center Cursor Registration (/Global Manager Cursors ArrayList)
        // --------------------------------------------------------------------
        private void EnsureGliderCursorClaimed()
        {
            if (_gliderCursorIndex < 0)
                TryRegisterNuanceWorldCursor();

            int targetCursor = _gliderCursorIndex >= 0 ? _gliderCursorIndex : CursorArbitrator.CursorWorldHand;
            CursorArbitrator.SetWorldHoverCursor(VistaCursorOwnerKey, true, targetCursor);
            _gliderCursorClaimed = true;
        }

        private void ReleaseVistaCursor()
        {
            if (!_gliderCursorClaimed) return;
            _gliderCursorClaimed = false;
            CursorArbitrator.SetWorldHoverCursor(VistaCursorOwnerKey, false);
        }

        private void TryRegisterNuanceWorldCursor()
        {
            if (_gliderCursorIndex >= 0) return;
            if (Time.unscaledTime < _nextCursorRegisterAt) return;
            _nextCursorRegisterAt = Time.unscaledTime + 2.5f;

            try
            {
                var gmFsm = GameSceneCache.GetGlobalManagerFsm();
                if (gmFsm == null) return;

                var proxies = gmFsm.gameObject.GetComponents<PlayMakerArrayListProxy>();
                if (proxies == null) return;

                PlayMakerArrayListProxy cursorsProxy = null;
                for (int i = 0; i < proxies.Length; i++)
                {
                    if (proxies[i] != null && string.Equals(proxies[i].referenceName, "Cursors", StringComparison.OrdinalIgnoreCase))
                    {
                        cursorsProxy = proxies[i];
                        break;
                    }
                }
                if (cursorsProxy == null || cursorsProxy.arrayList == null) return;

                var list = cursorsProxy.arrayList;

                // Match vanilla item cursor dimensions (e.g. Cursors[12] = "12-shovel")
                int targetPx = 96;
                if (list.Count > 12)
                {
                    var refObj = list[12];
                    var refTex = refObj != null ? refObj.TryCast<Texture2D>() : null;
                    if (refTex != null && refTex.width >= 32 && refTex.width <= 256)
                        targetPx = refTex.width;
                }

                var gliderTex = EnsureNuanceWorldCursorTexture(targetPx);
                if (gliderTex == null) return;

                // Reuse existing slot if already registered earlier in this session
                for (int i = 0; i < list.Count; i++)
                {
                    var item = list[i];
                    var existing = item != null ? item.TryCast<Texture2D>() : null;
                    if (existing != null && existing.Pointer == gliderTex.Pointer)
                    {
                        _gliderCursorIndex = i;
                        return;
                    }
                }

                // Append cleanly at the end (avoid disturbing any hardcoded vanilla slot indices)
                int newIdx = list.Add(gliderTex);
                if (newIdx >= 0)
                {
                    _gliderCursorIndex = newIdx;
                    ExpansionCore.DebugInfo($"[NuanceParaglider] Registered native Nuance Glider world cursor at /Global Manager Cursors[{newIdx}] ({gliderTex.width}x{gliderTex.height}).");
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[NuanceParaglider] Failed registering Nuance world cursor: {ex.Message}");
            }
        }

        private static Texture2D EnsureNuanceWorldCursorTexture(int targetSize)
        {
            if (_nuanceWorldCursorTex != null) return _nuanceWorldCursorTex;

            try
            {
                byte[] bytes = BluePrinceFramework.Assets.EmbeddedAssetLoader.ReadBytes(
                    Assembly.GetExecutingAssembly(), NuanceCursorPngResource);
                if (bytes == null || bytes.Length == 0) return null;

                var src = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!ImageConversion.LoadImage(src, bytes, markNonReadable: false))
                {
                    Object.Destroy(src);
                    return null;
                }

                int size = Mathf.Clamp(targetSize, 64, 192);
                int sw = src.width;
                int sh = src.height;
                var srcPx = src.GetPixels32();
                Object.Destroy(src);

                // CPU bilinear resample centering the brass medallion (284/512, (512-279)/512) cleanly on cursor center
                var dstPx = new Color32[size * size];
                const float pivotU = 284f / 512f;
                const float pivotV = (512f - 279f) / 512f;
                const float zoom = 1.06f; // Slight zoom so glider wings fill the cursor frame crisply

                for (int y = 0; y < size; y++)
                {
                    float ny = ((y + 0.5f) / size) - 0.5f;
                    float sv = pivotV + ny / zoom;
                    for (int x = 0; x < size; x++)
                    {
                        float nx = ((x + 0.5f) / size) - 0.5f;
                        float su = pivotU + nx / zoom;

                        if (su < 0f || su >= 1f || sv < 0f || sv >= 1f)
                        {
                            dstPx[y * size + x] = new Color32(0, 0, 0, 0);
                            continue;
                        }

                        float fx = su * (sw - 1);
                        float fy = sv * (sh - 1);
                        int x0 = (int)fx;
                        int y0 = (int)fy;
                        int x1 = Math.Min(x0 + 1, sw - 1);
                        int y1 = Math.Min(y0 + 1, sh - 1);
                        float tx = fx - x0;
                        float ty = fy - y0;

                        Color32 c00 = srcPx[y0 * sw + x0];
                        Color32 c10 = srcPx[y0 * sw + x1];
                        Color32 c01 = srcPx[y1 * sw + x0];
                        Color32 c11 = srcPx[y1 * sw + x1];

                        float w00 = (1f - tx) * (1f - ty);
                        float w10 = tx * (1f - ty);
                        float w01 = (1f - tx) * ty;
                        float w11 = tx * ty;

                        // Premultiplied-alpha bilinear blend to avoid dark fringes along wing outlines
                        float a00 = c00.a * w00;
                        float a10 = c10.a * w10;
                        float a01 = c01.a * w01;
                        float a11 = c11.a * w11;
                        float aSum = a00 + a10 + a01 + a11;

                        if (aSum <= 0.5f)
                        {
                            dstPx[y * size + x] = new Color32(0, 0, 0, 0);
                        }
                        else
                        {
                            float invA = 1f / aSum;
                            byte r = (byte)Mathf.Clamp(Mathf.RoundToInt((c00.r * a00 + c10.r * a10 + c01.r * a01 + c11.r * a11) * invA), 0, 255);
                            byte g = (byte)Mathf.Clamp(Mathf.RoundToInt((c00.g * a00 + c10.g * a10 + c01.g * a01 + c11.g * a11) * invA), 0, 255);
                            byte b = (byte)Mathf.Clamp(Mathf.RoundToInt((c00.b * a00 + c10.b * a10 + c01.b * a01 + c11.b * a11) * invA), 0, 255);
                            byte a = (byte)Mathf.Clamp(Mathf.RoundToInt(aSum), 0, 255);
                            dstPx[y * size + x] = new Color32(r, g, b, a);
                        }
                    }
                }

                var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
                {
                    name = "CotR_NuanceGliderCursor",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                tex.SetPixels32(dstPx);
                tex.Apply(false, false);
                _nuanceWorldCursorTex = tex;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[NuanceParaglider] Failed building Nuance world cursor texture: {ex.Message}");
            }

            return _nuanceWorldCursorTex;
        }

        // --------------------------------------------------------------------
        // Native Lower-Left 3D Nuance Glider + Cloned Vanilla "[E] Glide" Rig
        // --------------------------------------------------------------------
        private void EnsureLowerLeftPromptRigBuilt()
        {
            if (_lowerLeftGliderPivotGo != null && _lowerLeftGlideTextGo != null) return;
            if (_lowerLeftBuildAttempted && Time.unscaledTime < _nextLowerLeftBuildAt) return;
            _lowerLeftBuildAttempted = true;
            _nextLowerLeftBuildAt = Time.unscaledTime + 2.5f;

            try
            {
                var uiCam = NativeBlueprintUi.UiCamera;
                if (uiCam == null) return;

                var lowerLeftTf = uiCam.transform.Find("The Lower Left");
                if (lowerLeftTf == null) return;

                var leftItemsTf = lowerLeftTf.Find("left items");
                var textPopTf = lowerLeftTf.Find("TEXT POP");
                if (leftItemsTf == null || textPopTf == null) return;

                _vanillaLowerLeftTextPopGo = textPopTf.gameObject;

                // 1. Build FSM-free 3D Nuance Glider sliding pivot under `The Lower Left/left items`
                //    Note: `left items` has non-uniform negative-Z scale (8.0832, 11.9145, -9.333) & rotated frame,
                //    so we mount a neutral world-aligned holder right at the exact world pose of `UPGRADE DISK/Floppy Disk`
                //    when slid to Position 2, and translate the pivot cleanly between Position 1 -> Position 2!
                if (_lowerLeftGliderPivotGo == null)
                {
                    _lowerLeftGliderPivotGo = new GameObject("CotR_LowerLeft_GliderPivot");
                    _lowerLeftGliderPivotGo.layer = 11;
                    _lowerLeftGliderPivotGo.transform.SetParent(leftItemsTf, false);
                    _lowerLeftGliderPivotGo.transform.localPosition = LowerLeftPosHidden;
                    _lowerLeftGliderPivotGo.transform.localRotation = Quaternion.identity;
                    _lowerLeftGliderPivotGo.transform.localScale = Vector3.one;

                    // Compute the exact world-space center matching vanilla UPGRADE DISK / Lock Pick Kit at Position 2:
                    // In live level2 (UI OVERLAY CAM at (0,-1000,0)), Floppy Disk boundsCenter = (-4.92, -1002.06, 5.92).
                    Vector3 targetWorldPos = uiCam.transform.TransformPoint(new Vector3(-4.95f, -2.20f, 5.90f));
                    Vector3 targetLocalInLeftItems = leftItemsTf.InverseTransformPoint(targetWorldPos);

                    // Undo parent's non-uniform scale & negative-Z reflection cleanly so 3D mesh proportions stay 100% undistorted
                    Vector3 ls = leftItemsTf.lossyScale;
                    float invX = Mathf.Abs(ls.x) > 0.001f ? 1f / ls.x : 1f;
                    float invY = Mathf.Abs(ls.y) > 0.001f ? 1f / ls.y : 1f;
                    float invZ = Mathf.Abs(ls.z) > 0.001f ? 1f / ls.z : 1f;

                    var unskewParent = new GameObject("GliderUnskew");
                    unskewParent.layer = 11;
                    unskewParent.transform.SetParent(_lowerLeftGliderPivotGo.transform, false);
                    unskewParent.transform.localPosition = targetLocalInLeftItems;
                    unskewParent.transform.localRotation = Quaternion.identity;
                    unskewParent.transform.localScale = new Vector3(invX, invY, invZ);

                    var modelHolder = new GameObject("GliderModelHolder");
                    modelHolder.layer = 11;
                    modelHolder.transform.SetParent(unskewParent.transform, false);
                    modelHolder.transform.localPosition = Vector3.zero;
                    // Tilt +58 deg toward UI camera so both the emerald-green wings AND central brass diamond medallion face the player cleanly!
                    modelHolder.transform.rotation = uiCam.transform.rotation * Quaternion.Euler(58f, 168f, -14f);

                    // Spawn our real sculpted cel-shaded 3D Nuance Glider on Layer 11 (Light Layer 1)
                    var gliderGo = TravelMementoDisplay.SpawnEmbeddedPropForShowcase(
                        NuancePropResource,
                        modelHolder.transform,
                        layer: 11,
                        outlineThickness: 0.0012f,
                        out Bounds localBounds);

                    if (gliderGo != null)
                    {
                        float maxDim = Mathf.Max(localBounds.size.x, Mathf.Max(localBounds.size.y, localBounds.size.z));
                        float desiredWorldSpan = 2.25f; // Crisp showcase presence matching UPGRADE DISK in UI OVERLAY CAM space!
                        float uniformScale = maxDim > 0.001f ? (desiredWorldSpan / maxDim) : 1.0f;

                        modelHolder.transform.localScale = Vector3.one * uniformScale;

                        gliderGo.transform.localPosition = -localBounds.center;
                        gliderGo.transform.localRotation = Quaternion.identity;
                        gliderGo.transform.localScale = Vector3.one;

                        // Add a subtle dedicated key Spotlight matching UPGRADE DISK/Spotlight (1) so green wings & brass gleam
                        var spotGo = new GameObject("GliderKeyLight");
                        spotGo.layer = 11;
                        spotGo.transform.SetParent(unskewParent.transform, false);
                        spotGo.transform.position = targetWorldPos + uiCam.transform.rotation * new Vector3(0.6f, 1.2f, -3.5f);
                        spotGo.transform.LookAt(targetWorldPos);
                        var light = spotGo.AddComponent<Light>();
                        light.type = LightType.Spot;
                        light.color = new Color(0.98f, 1.00f, 0.96f, 1f);
                        light.intensity = 2.1f;
                        light.range = 12f;
                        light.spotAngle = 52f;
                        light.cullingMask = 1 << 11;
                        light.shadows = LightShadows.None;

                        _lowerLeftGliderModelGo = modelHolder;
                    }

                    _lowerLeftGliderPivotGo.SetActive(false);
                }

                // 2. Clone vanilla `/UI OVERLAY CAM/The Lower Left/TEXT POP` verbatim so `[E] Glide` has
                //    100% identical position, `1820modern SDF` typography, and Rewired `TestButton` `[E]` badge!
                if (_lowerLeftGlideTextGo == null)
                {
                    var clone = Object.Instantiate(textPopTf.gameObject, lowerLeftTf, false);
                    clone.name = "CotR_LowerLeft_GlideText";
                    clone.transform.localPosition = textPopTf.localPosition;
                    clone.transform.localRotation = textPopTf.localRotation;
                    clone.transform.localScale = textPopTf.localScale;

                    // Strip any PlayMakerFSMs so vanilla FSMs never interfere (indexed for, never foreach!)
                    var fsms = clone.GetComponentsInChildren<PlayMakerFSM>(true);
                    if (fsms != null)
                    {
                        for (int i = 0; i < fsms.Length; i++)
                        {
                            if (fsms[i] != null) Object.Destroy(fsms[i]);
                        }
                    }

                    var waterTf = clone.transform.Find("Water");
                    if (waterTf != null)
                        waterTf.gameObject.SetActive(false);

                    var itemNameTf = clone.transform.Find("Item Name");
                    if (itemNameTf != null)
                    {
                        var tmp = itemNameTf.GetComponent<TMP_Text>();
                        if (tmp != null) tmp.text = "Glide";
                    }

                    clone.SetActive(false);
                    _lowerLeftGlideTextGo = clone;
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[NuanceParaglider] Failed building Lower Left Glide prompt: {ex.Message}");
            }
        }

        private void TickLowerLeftSlideAnimation(bool show, float dt)
        {
            if (_lowerLeftGliderPivotGo == null && _lowerLeftGlideTextGo == null)
                return;

            float target = show ? 1f : 0f;
            float speed = show ? (1f / LowerLeftSlideInDuration) : (1f / LowerLeftSlideOutDuration);
            _lowerLeftSlideT = Mathf.MoveTowards(_lowerLeftSlideT, target, dt * speed);

            bool visible = _lowerLeftSlideT > 0.002f;
            if (_lowerLeftGliderPivotGo != null)
            {
                if (_lowerLeftGliderPivotGo.activeSelf != visible)
                    _lowerLeftGliderPivotGo.SetActive(visible);

                if (visible)
                {
                    // Smooth ease-out cubic pop-up from Position 1 -> Position 2
                    float inv = 1f - _lowerLeftSlideT;
                    float eased = 1f - inv * inv * inv;
                    _lowerLeftGliderPivotGo.transform.localPosition = Vector3.LerpUnclamped(LowerLeftPosHidden, LowerLeftPosShown, eased);

                    if (_lowerLeftGliderModelGo != null)
                    {
                        _lowerLeftIdlePhase += dt;
                        float sway = Mathf.Sin(_lowerLeftIdlePhase * 2.1f) * 3.0f;
                        float bob = Mathf.Sin(_lowerLeftIdlePhase * 1.6f) * 0.04f;
                        var uiCam = NativeBlueprintUi.UiCamera;
                        if (uiCam != null)
                        {
                            _lowerLeftGliderModelGo.transform.rotation = uiCam.transform.rotation * Quaternion.Euler(58f + bob * 30f, 168f + sway, -14f + sway * 0.4f);
                            _lowerLeftGliderModelGo.transform.localPosition = new Vector3(0f, bob, 0f);
                        }
                    }
                }
            }

            if (_lowerLeftGlideTextGo != null)
            {
                bool showText = show && _lowerLeftSlideT >= 0.35f;
                if (_lowerLeftGlideTextGo.activeSelf != showText)
                    _lowerLeftGlideTextGo.SetActive(showText);
            }
        }

        // --------------------------------------------------------------------
        // Dramatic World Launch -> Reddington Glider Terrace
        // --------------------------------------------------------------------
        private void BeginWorldGlideToReddington()
        {
            if (_usesRemainingToday <= 0 || !SigilManager.IsEquipped(RealmId.Nuance) || _phase != AirDropPhase.None)
                return;

            var player = FindPlayer();
            if (player == null)
            {
                GlideToReddington();
                return;
            }

            _usesRemainingToday = Math.Max(0, _usesRemainingToday - 1);
            _targetEntry = null;
            _airDropToReddington = true;
            _lockedPlayer = player;
            _lockedCc = player.GetComponent<CharacterController>();
            _lockedFpc = player.GetComponent<FirstPersonController>();
            _lockedCam = GameSceneCache.GetPlayerCamera() ?? Camera.main;

            _startPlayerPos = player.transform.position;
            _lockedPlayerRot = player.transform.rotation;
            _baseCamPitchDeg = _lockedCam != null ? NormalizeSignedAngle(_lockedCam.transform.localEulerAngles.x) : 0f;
            _crouchStartY = _startPlayerPos.y;
            _destPrepared = false;
            _playedLandingSfx = false;

            // Start immediately unfolding wings right over the live Belvedere/Overlook Reddington vista!
            _phase = AirDropPhase.UnfoldingWings;
            _phaseElapsed = 0f;
            IsAirDropActive = true;

            EnforceCameraAndPositionLock(_startPlayerPos, _baseCamPitchDeg);
            NativeBlueprintUi.HideParagliderWings();
            NativeBlueprintUi.SetScreenCurtain(0f);

            PlaySfx(EnsureWingsUnfoldClip(), 0.72f);
            ExpansionAudioService.PlayOneShot2D("Wing Flutter", 0.65f, 1.0f, MixerBus.Gameplay);
            ExpansionCore.DebugInfo("[NuanceParaglider] Launching world glide from Belvedere/Overlook directly to Reddington!");
        }

        private void HandoffAirDropToReddington()
        {
            NativeBlueprintUi.HideParagliderWings();
            NativeBlueprintUi.SetScreenCurtain(1f);

            // Restore controller enabled flags cleanly before handing off to ReddingtonZoneController under black curtain
            if (_lockedCc != null) _lockedCc.enabled = true;
            if (_lockedFpc != null)
            {
                _lockedFpc.m_MoveDir = Vector3.zero;
                _lockedFpc.enabled = true;
            }

            _phase = AirDropPhase.None;
            _phaseElapsed = 0f;
            _airDropToReddington = false;
            _targetEntry = null;
            _lockedPlayer = null;
            _lockedCc = null;
            _lockedFpc = null;
            _lockedCam = null;
            IsAirDropActive = false;

            CustomZoneTransitionController.SuppressNextStepDeduction();
            ReddingtonZoneController.EnterReddingtonByGlider();
        }

#if DEBUG
        public static string GetReddingtonVistaDebugStatus()
        {
            if (_instance == null) return "NuanceParaglider not initialized";
            return $"eligible={_instance._dbgEligible} inZone={_instance._dbgInZone} aimHit={_instance._dbgAimHit} " +
                   $"unobstructed={_instance._dbgUnobstructed} dist={_instance._dbgRayDist:F1} blocker='{_instance._dbgBlockerName}' " +
                   $"gaze={_instance._gazeSeconds:F2}/{GazeActivationDuration:F2} active={_instance._vistaPromptActive} " +
                   $"slideT={_instance._lowerLeftSlideT:F2} cursorIdx={_instance._gliderCursorIndex} uses={_instance._usesRemainingToday}";
        }
#endif
    }
}
