using System;
using System.Collections.Generic;
using BluePrinceFramework.Scene;
using BluePrinceFramework.UI;
using HarmonyLib;
using Il2Cpp;
using Il2CppBluePrince.Inputs;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace BluePrinceFramework.Interaction
{
    /// <summary>
    /// Bridges expansion world interactables into Blue Prince's native
    /// <see cref="ClickableRaycaster"/> + <see cref="CustomCursorRenderer"/> sticky hand-cursor system
    /// and provides shared controller aim-grace + sticky hysteresis helpers.
    ///
    /// When a controller is active and an expansion world object is hovered (and vanilla
    /// <see cref="ClickableRaycaster"/> has no active vanilla target), the native hand cursor smoothly
    /// glides onto/above our hovered 3D object and remains sticky until the player looks or moves away.
    /// </summary>
    public static class WorldHoverMagnet
    {
        public const float ControllerAcquireAngleDeg = 9.5f;
        public const float ControllerStickyReleaseAngleDeg = 14.5f;
        public const float ControllerStickyDistSlack = 0.45f;

        private static readonly Dictionary<string, TargetEntry> _stickyHelperState =
            new Dictionary<string, TargetEntry>(StringComparer.Ordinal);

        private struct TargetEntry
        {
            public Collider Collider;
            public GameObject GameObject;
            public Vector3 WorldPoint;
            public int LastUpdatedFrame;
        }

        private static string _activeOwnerKey;
        private static Collider _activeCollider;
        private static GameObject _activeGameObject;
        private static Vector3 _activeWorldPoint;
        private static bool _useExplicitWorldPoint;
        private static int _activeUpdatedFrame = -1;
        private static ClickableTarget _syntheticTarget;
        private static GameObject _anchorGo;
        private static CursorPositionOverride _anchorOverride;
        private static BoxCollider _anchorCollider;
        private static bool _injectedIntoRaycaster;
        private static bool _patched;

        public static bool IsInjectedIntoRaycaster => _injectedIntoRaycaster;

        public static bool HasActiveTarget
        {
            get
            {
                if (string.IsNullOrEmpty(_activeOwnerKey)) return false;
                if (Time.frameCount - _activeUpdatedFrame > 2)
                {
                    ClearActiveInternal();
                    return false;
                }
                if (_activeCollider != null && (!_activeCollider.enabled || !_activeCollider.gameObject.activeInHierarchy))
                {
                    ClearActiveInternal();
                    return false;
                }
                if (_activeGameObject != null && !_activeGameObject.activeInHierarchy)
                {
                    ClearActiveInternal();
                    return false;
                }
                if (ControllerFocusBlocker.IsBlocked || ControllerFocusBlocker.IsVanillaSelectorActive())
                    return false;
                return true;
            }
        }

        public static GameObject ActiveGameObject => HasActiveTarget ? _activeGameObject : null;

        public static void Initialize(HarmonyLib.Harmony harmony)
        {
            if (_patched || harmony == null) return;
            _patched = true;

            try
            {
                var rcType = typeof(ClickableRaycaster);
                var mLateUpdate = AccessTools.Method(rcType, "LateUpdate");
                var mPerformRaycast = AccessTools.Method(rcType, "PerformRaycast");
                var mHasTarget = AccessTools.Method(rcType, "HasTarget");
                var mGetScreenPt = AccessTools.Method(rcType, "GetCurrentScreenPoint");
                var mGetTarget = AccessTools.Method(rcType, "GetCurrentTarget");
                var mGetHitCol = AccessTools.Method(rcType, "GetCurrentHitCollider");

                if (mLateUpdate != null)
                {
                    harmony.Patch(mLateUpdate, postfix: new HarmonyMethod(typeof(WorldHoverMagnet), nameof(PostfixRaycasterUpdate)));
                }
                if (mPerformRaycast != null)
                {
                    harmony.Patch(mPerformRaycast, postfix: new HarmonyMethod(typeof(WorldHoverMagnet), nameof(PostfixRaycasterUpdate)));
                }
                if (mHasTarget != null)
                {
                    harmony.Patch(mHasTarget, postfix: new HarmonyMethod(typeof(WorldHoverMagnet), nameof(PostfixHasTarget)));
                }
                if (mGetScreenPt != null)
                {
                    var retType = mGetScreenPt.ReturnType;
                    if (retType == typeof(Vector2))
                        harmony.Patch(mGetScreenPt, prefix: new HarmonyMethod(typeof(WorldHoverMagnet), nameof(PrefixGetScreenPointVec2)));
                    else if (retType == typeof(Vector3))
                        harmony.Patch(mGetScreenPt, prefix: new HarmonyMethod(typeof(WorldHoverMagnet), nameof(PrefixGetScreenPointVec3)));
                    else
                        FrameworkCore.LogWarning($"[WorldHoverMagnet] Unexpected ClickableRaycaster.GetCurrentScreenPoint return type: {retType?.FullName}");
                }
                if (mGetTarget != null && mGetTarget.ReturnType == typeof(ClickableTarget))
                {
                    // Must be a PREFIX because vanilla GetCurrentTarget() indexes _targets[_currentClickable]
                    // and throws IndexOutOfRangeException when _currentClickable == -1.
                    harmony.Patch(mGetTarget, prefix: new HarmonyMethod(typeof(WorldHoverMagnet), nameof(PrefixGetCurrentTarget)));
                }
                if (mGetHitCol != null && mGetHitCol.ReturnType == typeof(Collider))
                {
                    harmony.Patch(mGetHitCol, prefix: new HarmonyMethod(typeof(WorldHoverMagnet), nameof(PrefixGetCurrentHitCollider)));
                }
            }
            catch (Exception ex)
            {
                FrameworkCore.LogWarning($"[WorldHoverMagnet] Failed to patch ClickableRaycaster: {ex.Message}");
            }
        }

        public static void Reset()
        {
            ClearActiveInternal();
            _syntheticTarget = null;
            _injectedIntoRaycaster = false;
            _stickyHelperState.Clear();
        }

        /// <summary>
        /// Declares an active hovered expansion world interactable for the current frame so
        /// <see cref="CustomCursorRenderer"/> snaps/sticks the hand cursor onto it when using a controller.
        /// </summary>
        public static void SetActiveTarget(string ownerKey, Collider collider)
        {
            if (string.IsNullOrEmpty(ownerKey)) return;
            if (collider == null)
            {
                ClearTarget(ownerKey);
                return;
            }

            Vector3 pt = ComputeCursorAnchorPoint(collider);
            SetActiveTargetInternal(ownerKey, collider.gameObject, pt, collider, useExplicitWorldPoint: false);
        }

        public static void SetActiveTarget(string ownerKey, GameObject go, Vector3 worldPoint, Collider collider = null)
        {
            SetActiveTargetInternal(ownerKey, go, worldPoint, collider, useExplicitWorldPoint: true);
        }

        private static void SetActiveTargetInternal(string ownerKey, GameObject go, Vector3 worldPoint, Collider collider, bool useExplicitWorldPoint)
        {
            if (string.IsNullOrEmpty(ownerKey)) return;
            if (go == null)
            {
                ClearTarget(ownerKey);
                return;
            }

            _activeOwnerKey = ownerKey;
            _activeCollider = collider;
            _activeGameObject = go;
            _activeWorldPoint = worldPoint;
            _useExplicitWorldPoint = useExplicitWorldPoint;
            _activeUpdatedFrame = Time.frameCount;
        }

        public static void ClearTarget(string ownerKey)
        {
            if (string.IsNullOrEmpty(ownerKey)) return;
            if (string.Equals(_activeOwnerKey, ownerKey, StringComparison.Ordinal))
                ClearActiveInternal();
        }

        private static void ClearActiveInternal()
        {
            _activeOwnerKey = null;
            _activeCollider = null;
            _activeGameObject = null;
            _activeWorldPoint = Vector3.zero;
            _useExplicitWorldPoint = false;
            _activeUpdatedFrame = -1;
        }

        /// <summary>
        /// Computes a clean world anchor point for the sticky hand cursor (slightly biased above center
        /// on low tabletop props, matching vanilla <see cref="ClickableRaycaster"/> ergonomics).
        /// </summary>
        public static Vector3 ComputeCursorAnchorPoint(Collider col)
        {
            if (col == null) return Vector3.zero;
            var b = col.bounds;
            return b.center + new Vector3(0f, Mathf.Min(0.12f, b.extents.y * 0.25f), 0f);
        }

        /// <summary>
        /// Shared forgiving aim + sticky hysteresis test for direct-raycast expansion world objects.
        /// On mouse/KB performs an exact center raycast; on controller applies vanilla-matched cone grace
        /// (<see cref="ControllerAcquireAngleDeg"/> acquire, <see cref="ControllerStickyReleaseAngleDeg"/> sticky release)
        /// with strict solid-wall occlusion check, and feeds the sticky hand position into <see cref="WorldHoverMagnet"/>.
        /// </summary>
        public static bool IsAimingAtColliderWithGrace(
            string ownerKey,
            Camera cam,
            Collider targetCol,
            float maxDist,
            Collider ignoreOccluder = null,
            bool ignoreEnclosingSolid = true)
        {
            if (cam == null || targetCol == null || !targetCol.enabled || !targetCol.gameObject.activeInHierarchy)
            {
                if (!string.IsNullOrEmpty(ownerKey))
                {
                    _stickyHelperState.Remove(ownerKey);
                    ClearTarget(ownerKey);
                }
                return false;
            }

            Vector3 camPos = cam.transform.position;
            Vector3 camFwd = cam.transform.forward;
            var ray = new Ray(camPos, camFwd);

            // 1. Exact center raycast (used by both mouse/KB and controller)
            if (targetCol.Raycast(ray, out var directHit, maxDist))
            {
                if (!IsPointOccludedBySolid(camPos, directHit.point, directHit.distance, targetCol, ignoreOccluder, ignoreEnclosingSolid))
                {
                    RecordAndPublishTarget(ownerKey, targetCol);
                    return true;
                }
            }

            // 2. Controller-only forgiving cone grace + sticky hysteresis
            if (!ExpansionInputService.IsControllerActive())
            {
                if (!string.IsNullOrEmpty(ownerKey))
                {
                    _stickyHelperState.Remove(ownerKey);
                    ClearTarget(ownerKey);
                }
                return false;
            }

            bool wasSticky = !string.IsNullOrEmpty(ownerKey)
                && _stickyHelperState.TryGetValue(ownerKey, out var prev)
                && prev.Collider == targetCol
                && (Time.frameCount - prev.LastUpdatedFrame) <= 3;

            Vector3 anchor = ComputeCursorAnchorPoint(targetCol);
            Vector3 toTarget = anchor - camPos;
            float dist = toTarget.magnitude;
            float allowedDist = wasSticky ? (maxDist + ControllerStickyDistSlack) : maxDist;
            if (dist < 0.05f || dist > allowedDist)
            {
                if (!string.IsNullOrEmpty(ownerKey))
                {
                    _stickyHelperState.Remove(ownerKey);
                    ClearTarget(ownerKey);
                }
                return false;
            }

            // Measure angle to closest point on collider bounds so wider props feel naturally forgiving
            Vector3 closest = targetCol.ClosestPoint(camPos + camFwd * dist);
            Vector3 toClosest = closest - camPos;
            float angCenter = Vector3.Angle(camFwd, toTarget);
            float angClosest = toClosest.sqrMagnitude > 0.0001f ? Vector3.Angle(camFwd, toClosest) : angCenter;
            float bestAng = Mathf.Min(angCenter, angClosest);
            float maxAng = wasSticky ? ControllerStickyReleaseAngleDeg : ControllerAcquireAngleDeg;

            if (bestAng <= maxAng &&
                !IsPointOccludedBySolid(camPos, anchor, dist, targetCol, ignoreOccluder, ignoreEnclosingSolid))
            {
                RecordAndPublishTarget(ownerKey, targetCol);
                return true;
            }

            if (!string.IsNullOrEmpty(ownerKey))
            {
                _stickyHelperState.Remove(ownerKey);
                ClearTarget(ownerKey);
            }
            return false;
        }

        private static void RecordAndPublishTarget(string ownerKey, Collider col)
        {
            Vector3 anchor = ComputeCursorAnchorPoint(col);
            if (!string.IsNullOrEmpty(ownerKey))
            {
                _stickyHelperState[ownerKey] = new TargetEntry
                {
                    Collider = col,
                    GameObject = col.gameObject,
                    WorldPoint = anchor,
                    LastUpdatedFrame = Time.frameCount
                };
                SetActiveTargetInternal(ownerKey, col.gameObject, anchor, col, useExplicitWorldPoint: false);
            }
        }

        public static bool IsPointOccludedBySolid(
            Vector3 origin,
            Vector3 targetPoint,
            float targetDist,
            Collider targetCol,
            Collider ignoreOccluder,
            bool ignoreEnclosingSolid,
            float tolerance = 0.14f)
        {
            if (targetDist <= 0.18f) return false;
            Vector3 dir = (targetPoint - origin) / targetDist;
            if (Physics.Raycast(origin, dir, out var solidHit, targetDist - tolerance, ~(1 << 2), QueryTriggerInteraction.Ignore))
            {
                var ocol = solidHit.collider;
                if (ocol == null || ocol == targetCol || ocol == ignoreOccluder)
                    return false;
                if (ignoreEnclosingSolid && ocol.bounds.Contains(targetPoint))
                    return false;
                return true;
            }
            return false;
        }

        private static Vector3 GetCurrentAnchorWorldPoint()
        {
            if (_useExplicitWorldPoint || _activeCollider == null)
                return _activeWorldPoint;
            return ComputeCursorAnchorPoint(_activeCollider);
        }

        private static CursorPositionOverride EnsureAnchorOverride(Vector3 worldPoint)
        {
            try
            {
                if (_anchorGo == null || _anchorOverride == null || _anchorCollider == null)
                {
                    if (_anchorGo == null)
                    {
                        _anchorGo = new GameObject("CotR_WorldHoverMagnetAnchor");
                        _anchorGo.layer = 2; // Ignore Raycast — never intercepts physics casts or player collisions
                        _anchorGo.hideFlags = HideFlags.HideAndDontSave;
                        UnityEngine.Object.DontDestroyOnLoad(_anchorGo);
                    }
                    if (_anchorOverride == null)
                    {
                        _anchorOverride = _anchorGo.GetComponent<CursorPositionOverride>()
                            ?? _anchorGo.AddComponent(Il2CppType.Of<CursorPositionOverride>()).Cast<CursorPositionOverride>();
                        _anchorOverride.TransformOverride = _anchorGo.transform;
                        _anchorOverride.UseRayHit = false;
                        _anchorOverride.UseHitColliderCenter = false;
                        _anchorOverride.CursorKeepCenter = false;
                    }
                    if (_anchorCollider == null)
                    {
                        _anchorCollider = _anchorGo.GetComponent<BoxCollider>()
                            ?? _anchorGo.AddComponent(Il2CppType.Of<BoxCollider>()).Cast<BoxCollider>();
                        _anchorCollider.isTrigger = true;
                        _anchorCollider.center = Vector3.zero;
                        _anchorCollider.size = new Vector3(0.01f, 0.01f, 0.01f);
                        _anchorCollider.enabled = true;
                    }
                }

                _anchorGo.transform.position = worldPoint;
                return _anchorOverride;
            }
            catch
            {
                return null;
            }
        }

        private static bool TryComputeCurrentScreenPoint(out Vector3 screenPt)
        {
            screenPt = new Vector3(Screen.width * 0.5f, Screen.height * 0.5f, 0f);
            if (!HasActiveTarget || !ExpansionInputService.IsControllerActive())
                return false;

            var cam = GameSceneCache.GetPlayerCamera();
            if (cam == null) return false;

            Vector3 worldPt = GetCurrentAnchorWorldPoint();
            Vector3 sp = cam.WorldToScreenPoint(worldPt);
            if (sp.z <= 0.05f) return false;

            // Clamp safely inside screen bounds so the hand never flies off-screen at steep angles
            float padX = Screen.width * 0.06f;
            float padY = Screen.height * 0.06f;
            sp.x = Mathf.Clamp(sp.x, padX, Screen.width - padX);
            sp.y = Mathf.Clamp(sp.y, padY, Screen.height - padY);
            screenPt = sp;
            return true;
        }

        private static bool HasVanillaNativeTarget(ClickableRaycaster instance)
        {
            if (instance == null) return false;
            try
            {
                int cur = instance._currentClickable;
                if (cur < 0) return false;
                var targets = instance._targets;
                if (_injectedIntoRaycaster && targets != null && cur == targets.Length - 1)
                    return false;
                return true;
            }
            catch { return false; }
        }

        private static void PostfixRaycasterUpdate(ClickableRaycaster __instance)
        {
            try
            {
                if (__instance == null) return;
                var targets = __instance._targets;
                if (targets == null || targets.Length == 0) return;

                int syntheticIdx = targets.Length - 1;
                int cur = __instance._currentClickable;

                // If vanilla found a genuine clickable target in any other slot, leave it untouched.
                if (cur >= 0 && cur != syntheticIdx)
                {
                    _injectedIntoRaycaster = false;
                    return;
                }

                if (HasActiveTarget && ExpansionInputService.IsControllerActive() && _activeGameObject != null)
                {
                    var posOverride = EnsureAnchorOverride(GetCurrentAnchorWorldPoint());
                    Collider hitCol = _anchorCollider != null ? (Collider)_anchorCollider : _activeCollider;
                    var t = targets[syntheticIdx];
                    if (t == null) t = new ClickableTarget();
                    t.Object = _activeGameObject;
                    t.Collider = hitCol;
                    t.PositionOverride = posOverride;
                    targets[syntheticIdx] = t;

                    __instance._currentClickable = syntheticIdx;
                    __instance._targetHit = hitCol;
                    _injectedIntoRaycaster = true;
                }
                else if (_injectedIntoRaycaster)
                {
                    var prevTarget = targets[syntheticIdx];
                    if (prevTarget != null)
                    {
                        prevTarget.PositionOverride = null;
                        targets[syntheticIdx] = prevTarget;
                    }
                    if (cur == syntheticIdx)
                    {
                        __instance._currentClickable = -1;
                        __instance._targetHit = null;
                    }
                    _injectedIntoRaycaster = false;
                }
            }
            catch { /* non-fatal */ }
        }

        private static void PostfixHasTarget(ClickableRaycaster __instance, ref bool __result)
        {
            try
            {
                if (__result) return;
                if (!ExpansionInputService.IsControllerActive()) return;
                if (HasActiveTarget && !HasVanillaNativeTarget(__instance))
                    __result = true;
            }
            catch { /* non-fatal */ }
        }

        private static bool PrefixGetScreenPointVec2(ClickableRaycaster __instance, ref Vector2 __result)
        {
            try
            {
                if (HasVanillaNativeTarget(__instance)) return true;
                if (TryComputeCurrentScreenPoint(out Vector3 sp))
                {
                    __result = new Vector2(sp.x, sp.y);
                    return false;
                }
            }
            catch { /* non-fatal */ }
            return true;
        }

        private static bool PrefixGetScreenPointVec3(ClickableRaycaster __instance, ref Vector3 __result)
        {
            try
            {
                if (HasVanillaNativeTarget(__instance)) return true;
                if (TryComputeCurrentScreenPoint(out Vector3 sp))
                {
                    __result = sp;
                    return false;
                }
            }
            catch { /* non-fatal */ }
            return true;
        }

        private static bool PrefixGetCurrentTarget(ClickableRaycaster __instance, ref ClickableTarget __result)
        {
            try
            {
                if (HasVanillaNativeTarget(__instance)) return true;
                if (!ExpansionInputService.IsControllerActive()) return true;
                if (HasActiveTarget && _activeGameObject != null)
                {
                    var posOverride = EnsureAnchorOverride(GetCurrentAnchorWorldPoint());
                    if (_syntheticTarget == null)
                        _syntheticTarget = new ClickableTarget();
                    _syntheticTarget.Object = _activeGameObject;
                    _syntheticTarget.Collider = _anchorCollider != null ? (Collider)_anchorCollider : _activeCollider;
                    _syntheticTarget.PositionOverride = posOverride;
                    __result = _syntheticTarget;
                    return false;
                }
            }
            catch { /* non-fatal */ }
            return true;
        }

        private static bool PrefixGetCurrentHitCollider(ClickableRaycaster __instance, ref Collider __result)
        {
            try
            {
                if (HasVanillaNativeTarget(__instance)) return true;
                if (!ExpansionInputService.IsControllerActive()) return true;
                if (HasActiveTarget)
                {
                    EnsureAnchorOverride(GetCurrentAnchorWorldPoint());
                    Collider hitCol = _anchorCollider != null ? (Collider)_anchorCollider : _activeCollider;
                    if (hitCol != null)
                    {
                        __result = hitCol;
                        return false;
                    }
                }
            }
            catch { /* non-fatal */ }
            return true;
        }
    }
}
