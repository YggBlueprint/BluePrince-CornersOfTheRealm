using System;
using System.Collections.Generic;
using BluePrinceFramework.Hosting;
using BluePrinceFramework.Scene;
using BluePrinceFramework.UI;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace BluePrinceFramework.Interaction
{
    /// <summary>
    /// Contract for any diegetic 3D world prop, lever, note, or mechanism participating in
    /// the shared single-raycast <see cref="WorldInteractionService"/>.
    /// </summary>
    public interface IWorldInteractable
    {
        Collider TargetCollider { get; }
        float MaxDistance { get; }
        int HoverCursorIndex => CursorArbitrator.CursorWorldHand;
        bool AllowKeyE => false;
        /// <summary>Tie-breaker priority when overlapping/adjacent triggers sit at nearly the same distance.</summary>
        int Priority => 0;
        /// <summary>Extra distance slack (meters) before a solid collider strictly occludes this target.</summary>
        float OcclusionTolerance => 0.14f;
        /// <summary>When true, a solid collider whose world bounds enclose the hit point (e.g., table wrapper) does not occlude this target.</summary>
        bool IgnoreEnclosingSolid => true;
        /// <summary>Optional per-target occluder exclusion (e.g., parent wall/desk/car body colliders).</summary>
        bool ShouldIgnoreOccluder(Collider occluder) => false;
        bool CanInteract();
        void OnHoverChanged(bool isHovered) { }
        void OnClick();
        void OnRightClick() { }
    }

    /// <summary>
    /// Convenience delegate-backed <see cref="IWorldInteractable"/> so controllers can register
    /// interactable colliders in a few lines without creating boilerplate nested classes.
    /// </summary>
    public sealed class DelegateWorldInteractable : IWorldInteractable
    {
        private readonly Func<bool> _canInteract;
        private readonly Action _onClick;
        private readonly Action _onRightClick;
        private readonly Action<bool> _onHoverChanged;
        private readonly Func<Collider, bool> _ignoreOccluder;
        private readonly Collider[] _ignoredColliders;
        private readonly int _hoverCursorIndex;
        private readonly Func<int> _hoverCursorIndexProvider;

        public Collider TargetCollider { get; }
        public float MaxDistance { get; }
        public int HoverCursorIndex => _hoverCursorIndexProvider != null ? _hoverCursorIndexProvider() : _hoverCursorIndex;
        public bool AllowKeyE { get; }
        public int Priority { get; }
        public float OcclusionTolerance { get; }
        public bool IgnoreEnclosingSolid { get; }

        public DelegateWorldInteractable(
            Collider targetCollider,
            float maxDistance,
            Action onClick,
            Func<bool> canInteract = null,
            Action<bool> onHoverChanged = null,
            int hoverCursorIndex = CursorArbitrator.CursorWorldHand,
            bool allowKeyE = false,
            Action onRightClick = null,
            int priority = 0,
            float occlusionTolerance = 0.14f,
            bool ignoreEnclosingSolid = true,
            Func<Collider, bool> ignoreOccluder = null,
            Collider[] ignoredColliders = null,
            Func<int> hoverCursorIndexProvider = null)
        {
            TargetCollider = targetCollider;
            MaxDistance = maxDistance;
            _onClick = onClick;
            _onRightClick = onRightClick;
            _canInteract = canInteract;
            _onHoverChanged = onHoverChanged;
            _hoverCursorIndex = hoverCursorIndex;
            _hoverCursorIndexProvider = hoverCursorIndexProvider;
            AllowKeyE = allowKeyE;
            Priority = priority;
            OcclusionTolerance = occlusionTolerance;
            IgnoreEnclosingSolid = ignoreEnclosingSolid;
            _ignoreOccluder = ignoreOccluder;
            _ignoredColliders = ignoredColliders;
        }

        public bool ShouldIgnoreOccluder(Collider occluder)
        {
            if (occluder == null) return true;
            if (_ignoredColliders != null)
            {
                for (int i = 0; i < _ignoredColliders.Length; i++)
                {
                    if (_ignoredColliders[i] == occluder)
                        return true;
                }
            }
            return _ignoreOccluder != null && _ignoreOccluder(occluder);
        }

        public bool CanInteract() => TargetCollider != null && TargetCollider.enabled && TargetCollider.gameObject.activeInHierarchy && (_canInteract == null || _canInteract());
        public void OnHoverChanged(bool isHovered) => _onHoverChanged?.Invoke(isHovered);
        public void OnClick() => _onClick?.Invoke();
        public void OnRightClick() => _onRightClick?.Invoke();
    }

    /// <summary>
    /// Single-raycast-per-frame world interaction coordinator.
    /// Replaces dozens of independent per-frame <see cref="Physics.Raycast"/> / <see cref="Physics.RaycastAll"/>
    /// + cursor-hover loops across custom rooms and zones with one zero-allocation <see cref="Physics.RaycastNonAlloc"/>
    /// sweep, O(1) collider-ID lookup, and unified <see cref="CursorArbitrator"/> hand-cursor ownership.
    /// </summary>
    public sealed class WorldInteractionService : IModModule, IDayLifecycle, ITickable
    {
        public static readonly WorldInteractionService Instance = new WorldInteractionService();

        private const string CursorOwnerKey = "BluePrinceFramework.WorldInteractionService";

        private readonly Dictionary<int, IWorldInteractable> _byColliderId = new Dictionary<int, IWorldInteractable>(64);
        private readonly List<Func<bool>> _blockPredicates = new List<Func<bool>>(8);
        private Il2CppStructArray<RaycastHit> _hitBuffer;

        private float _maxRegisteredRange = 4.0f;
        private IWorldInteractable _currentHovered;
        private int _currentHoveredId;
        private float _cooldownUntil;
        private int _suppressClicksUntilFrame;

        public string Id => "bp.framework.world_interaction";
        public ModuleStage Stage => ModuleStage.UiAndRegistries;
        public int OrderInStage => 25;

        public int RegisteredCount => _byColliderId.Count;

        private WorldInteractionService() { }

        public void Initialize(IModContext ctx) { }

        /// <summary>Registers a predicate (e.g., open modal, Blueprint menu, or 3D document) that pauses world interaction raycasts.</summary>
        public void AddInteractionBlocker(Func<bool> isBlocked)
        {
            if (isBlocked != null && !_blockPredicates.Contains(isBlocked))
                _blockPredicates.Add(isBlocked);
        }

        public void Register(IWorldInteractable interactable)
        {
            if (interactable == null || interactable.TargetCollider == null) return;
            int id = interactable.TargetCollider.GetInstanceID();
            _byColliderId[id] = interactable;
            if (interactable.MaxDistance > _maxRegisteredRange)
                _maxRegisteredRange = interactable.MaxDistance;
        }

        public void Unregister(Collider collider)
        {
            if (collider == null) return;
            int id = collider.GetInstanceID();
            if (_currentHoveredId == id)
                ClearHover();
            _byColliderId.Remove(id);
        }

        /// <summary>
        /// Suppresses world click handling for <paramref name="frames"/> frames (default 2).
        /// Call whenever closing a modal/overlay on a mouse click so the click never falls through
        /// to a world interactable behind the modal.
        /// </summary>
        public void SuppressClicksForFrames(int frames = 2)
        {
            int target = Time.frameCount + Math.Max(1, frames);
            if (target > _suppressClicksUntilFrame)
                _suppressClicksUntilFrame = target;
            _cooldownUntil = Math.Max(_cooldownUntil, Time.unscaledTime + 0.12f);
        }

        /// <summary>
        /// Returns an on-demand snapshot of all currently registered interactables (for debug interactable audits).
        /// </summary>
        public IWorldInteractable[] SnapshotInteractables()
        {
            var result = new IWorldInteractable[_byColliderId.Count];
            int idx = 0;
            foreach (var kv in _byColliderId)
                result[idx++] = kv.Value;
            return result;
        }

        public void ClearAll()
        {
            ClearHover();
            _byColliderId.Clear();
            _maxRegisteredRange = 4.0f;
            _cooldownUntil = 0f;
            _suppressClicksUntilFrame = 0;
        }

        public void OnDayStarted(int dayNumber) => ClearAll();
        public void OnSceneExited() => ClearAll();

        public void OnUpdate(float unscaledDeltaTime)
        {
            if (_byColliderId.Count == 0 || GridManager.Instance == null)
            {
                if (_currentHovered != null) ClearHover();
                return;
            }

            for (int i = 0; i < _blockPredicates.Count; i++)
            {
                if (_blockPredicates[i]())
                {
                    if (_currentHovered != null) ClearHover();
                    return;
                }
            }

            if (Cursor.lockState == CursorLockMode.None && Cursor.visible)
            {
                if (_currentHovered != null) ClearHover();
                return;
            }

            var cam = GameSceneCache.GetPlayerCamera();
            if (cam == null)
            {
                if (_currentHovered != null) ClearHover();
                return;
            }

            if (_hitBuffer == null)
                _hitBuffer = new Il2CppStructArray<RaycastHit>(32);

            var ray = new Ray(cam.transform.position, cam.transform.forward);
            int hitCount = Physics.RaycastNonAlloc(ray, _hitBuffer, _maxRegisteredRange, ~(1 << 2), QueryTriggerInteraction.Collide);

            IWorldInteractable matched = null;
            int matchedId = 0;
            float bestTargetDist = float.MaxValue;
            int bestPriority = int.MinValue;
            bool bestIsLayer10 = false;

            for (int i = 0; i < hitCount; i++)
            {
                var h = _hitBuffer[i];
                var col = h.collider;
                if (col == null) continue;
                int colId = col.GetInstanceID();

                if (!_byColliderId.TryGetValue(colId, out var candidate) || candidate == null)
                    continue;

                float d = h.distance;
                if (d > candidate.MaxDistance || !candidate.CanInteract())
                    continue;

                // Per-target solid occlusion check against all solid hits in the single RaycastNonAlloc pass
                bool occluded = false;
                float tol = candidate.OcclusionTolerance;
                bool ignoreEnclosing = candidate.IgnoreEnclosingSolid;
                Vector3 hitPoint = h.point;

                for (int j = 0; j < hitCount; j++)
                {
                    if (j == i) continue;
                    var oh = _hitBuffer[j];
                    var ocol = oh.collider;
                    if (ocol == null || ocol == col || ocol.isTrigger || ocol.gameObject.layer == 2)
                        continue;
                    if (oh.distance + tol >= d)
                        continue;
                    if (ignoreEnclosing && ocol.bounds.Contains(hitPoint))
                        continue;
                    if (candidate.ShouldIgnoreOccluder(ocol))
                        continue;

                    occluded = true;
                    break;
                }

                if (occluded) continue;

                int prio = candidate.Priority;
                bool isLayer10 = col.gameObject.layer == 10;
                bool isBetter;
                if (matched == null)
                {
                    isBetter = true;
                }
                else if (Mathf.Abs(d - bestTargetDist) <= 0.14f)
                {
                    // Overlapping/nested triggers at near-equal distance: prefer higher Priority, then Layer 10, then closer
                    isBetter = prio > bestPriority ||
                               (prio == bestPriority && isLayer10 && !bestIsLayer10) ||
                               (prio == bestPriority && isLayer10 == bestIsLayer10 && d < bestTargetDist);
                }
                else
                {
                    isBetter = d < bestTargetDist;
                }

                if (isBetter)
                {
                    bestTargetDist = d;
                    bestPriority = prio;
                    bestIsLayer10 = isLayer10;
                    matched = candidate;
                    matchedId = colId;
                }
            }

            if (!ReferenceEquals(matched, _currentHovered))
            {
                if (_currentHovered != null)
                {
                    try { _currentHovered.OnHoverChanged(false); }
                    catch (Exception ex) { FrameworkCore.LogError($"[WorldInteractionService] OnHoverChanged(false) error: {ex}"); }
                }

                _currentHovered = matched;
                _currentHoveredId = matchedId;

                if (_currentHovered != null)
                {
                    CursorArbitrator.SetWorldHoverCursor(CursorOwnerKey, true, _currentHovered.HoverCursorIndex);
                    try { _currentHovered.OnHoverChanged(true); }
                    catch (Exception ex) { FrameworkCore.LogError($"[WorldInteractionService] OnHoverChanged(true) error: {ex}"); }
                }
                else
                {
                    CursorArbitrator.SetWorldHoverCursor(CursorOwnerKey, false);
                }
            }
            else if (_currentHovered != null)
            {
                CursorArbitrator.SetWorldHoverCursor(CursorOwnerKey, true, _currentHovered.HoverCursorIndex);
            }

            if (_currentHovered != null && Time.unscaledTime >= _cooldownUntil && Time.frameCount > _suppressClicksUntilFrame)
            {
                bool leftOrE = Input.GetMouseButtonDown(0) || (_currentHovered.AllowKeyE && Input.GetKeyDown(KeyCode.E));
                bool right = !leftOrE && Input.GetMouseButtonDown(1);
                if (leftOrE || right)
                {
                    _cooldownUntil = Time.unscaledTime + 0.18f;
                    var target = _currentHovered;
                    try
                    {
                        if (leftOrE) target.OnClick();
                        else target.OnRightClick();
                    }
                    catch (Exception ex)
                    {
                        FrameworkCore.LogError($"[WorldInteractionService] Click error: {ex}");
                    }
                }
            }
        }

        private void ClearHover()
        {
            if (_currentHovered != null)
            {
                var prev = _currentHovered;
                _currentHovered = null;
                _currentHoveredId = 0;
                try { prev.OnHoverChanged(false); } catch { }
            }
            CursorArbitrator.SetWorldHoverCursor(CursorOwnerKey, false);
        }
    }
}
