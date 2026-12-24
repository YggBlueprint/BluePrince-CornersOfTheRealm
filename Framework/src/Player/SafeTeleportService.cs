using System;
using BluePrinceFramework.Hosting;
using BluePrinceFramework.Scene;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityStandardAssets.Characters.FirstPerson;

namespace BluePrinceFramework.Player
{
    /// <summary>
    /// Request descriptor for <see cref="SafeTeleportService.TeleportWhenReady"/>.
    /// </summary>
    public sealed class SafeTeleportRequest
    {
        public string Reason { get; init; } = "SafeTeleport";
        public Vector3 TargetPosition { get; init; }
        public float YawDeg { get; init; }
        public float PitchDeg { get; init; }
        public bool SetFacingYaw { get; init; } = true;
        public bool EnsureSurfaceReady { get; init; }
        public float MaxDawnWaitSeconds { get; init; } = 8.0f;
        public float MaxFloorWaitSeconds { get; init; } = 2.0f;
        public Action PreTeleportSetup { get; init; }
        public Action<Vector3> OnCompleted { get; init; }
    }

    /// <summary>
    /// Shared dawn-safe, floor-verified teleportation service for Blue Prince mods.
    /// Prevents two recurring void-drop bugs:
    ///   1. Teleporting during the Entrance Hall dawn wake-up intro FSM (before FirstPersonController is active),
    ///      which causes the intro FSM to snap Y/Z back to the doorstep while leaving X over the void.
    ///   2. Releasing gravity before streamed Addressables / EnvironmentPart floor colliders activate.
    /// </summary>
    public sealed class SafeTeleportService : IModModule, IDayLifecycle, ITickable
    {
        public static readonly SafeTeleportService Instance = new SafeTeleportService();

        private const string LockOwnerKey = "BluePrinceFramework.SafeTeleportService";

        private enum TeleportPhase { Idle, WaitingForDawn, WaitingForFloor }

        private SafeTeleportRequest _pending;
        private TeleportPhase _phase = TeleportPhase.Idle;
        private float _phaseStartedAt;
        private float _dayStartedAt;
        private Il2CppStructArray<RaycastHit> _floorHits;

        public string Id => "bp.framework.safe_teleport";
        public ModuleStage Stage => ModuleStage.CoreInfrastructure;
        public int OrderInStage => 20;

        public static bool IsTeleportInProgress => Instance._phase != TeleportPhase.Idle;

        private SafeTeleportService() { }

        public void Initialize(IModContext ctx) { }

        public void OnDayStarted(int dayNumber)
        {
            _dayStartedAt = Time.unscaledTime;
            CancelPending();
        }

        public void OnSceneExited()
        {
            CancelPending();
        }

        /// <summary>
        /// Returns true once the Entrance Hall dawn wake-up intro has settled and the player controller is live.
        /// </summary>
        public static bool IsDawnIntroSettled()
        {
            if (GridManager.Instance == null) return false;
            var fpc = GameSceneCache.GetFirstPersonController();
            var cc = GameSceneCache.GetPlayerController();
            if (fpc == null || cc == null) return false;
            if (!fpc.enabled || !cc.enabled) return false;
            if (!fpc.m_CanMove && !PlayerControlService.HasMovementLock) return false;
            return Time.unscaledTime >= Instance._dayStartedAt + 0.85f;
        }

        /// <summary>
        /// Queues a safe teleport that waits for dawn intro settlement (if needed), invokes
        /// <see cref="SafeTeleportRequest.PreTeleportSetup"/>, moves the player while holding gravity,
        /// waits for a solid floor collider below the anchor, snaps cleanly, and re-syncs MouseLook.
        /// </summary>
        public static void TeleportWhenReady(SafeTeleportRequest request)
        {
            if (request == null) return;
            Instance.Enqueue(request);
        }

        public static void CancelPending()
        {
            if (Instance._phase != TeleportPhase.Idle)
            {
                Instance._phase = TeleportPhase.Idle;
                Instance._pending = null;
                PlayerControlService.SetMovementLock(LockOwnerKey, false);
            }
        }

        private void Enqueue(SafeTeleportRequest request)
        {
            _pending = request;
            _phaseStartedAt = Time.unscaledTime;
            if (IsDawnIntroSettled())
            {
                BeginMoveAndFloorWait();
            }
            else
            {
                _phase = TeleportPhase.WaitingForDawn;
                FrameworkCore.DebugInfo($"[SafeTeleportService] Deferring '{request.Reason}' until Entrance Hall dawn intro settles.");
            }
        }

        public void OnUpdate(float unscaledDeltaTime)
        {
            if (_phase == TeleportPhase.Idle || _pending == null)
                return;

            if (GridManager.Instance == null)
            {
                CancelPending();
                return;
            }

            float elapsed = Time.unscaledTime - _phaseStartedAt;

            if (_phase == TeleportPhase.WaitingForDawn)
            {
                if (IsDawnIntroSettled() || elapsed >= _pending.MaxDawnWaitSeconds)
                {
                    if (elapsed >= _pending.MaxDawnWaitSeconds)
                        FrameworkCore.LogWarning($"[SafeTeleportService] Dawn wait timed out ({elapsed:0.1}s) for '{_pending.Reason}'; proceeding safely.");
                    BeginMoveAndFloorWait();
                }
                return;
            }

            if (_phase == TeleportPhase.WaitingForFloor)
            {
                if (TryFindSolidFloorNonAlloc(_pending.TargetPosition, out Vector3 floorPt))
                {
                    Vector3 landing = floorPt + Vector3.up * 1.15f;
                    FinishTeleport(landing, foundFloor: true);
                    return;
                }

                // Keep player pinned above target while Addressables / EnvironmentPart streams in
                var player = GameSceneCache.GetPlayerObject();
                if (player != null)
                {
                    player.transform.position = _pending.TargetPosition + Vector3.up * 0.15f;
                }

                if (elapsed >= _pending.MaxFloorWaitSeconds)
                {
                    FrameworkCore.LogWarning($"[SafeTeleportService] Floor wait timed out ({elapsed:0.1}s) for '{_pending.Reason}' at {_pending.TargetPosition}; releasing at anchor.");
                    FinishTeleport(_pending.TargetPosition, foundFloor: false);
                }
            }
        }

        private void BeginMoveAndFloorWait()
        {
            var req = _pending;
            if (req == null)
            {
                CancelPending();
                return;
            }

            try
            {
                if (req.EnsureSurfaceReady)
                    PlayerControlService.EnsureSurfaceWorldReady();
                req.PreTeleportSetup?.Invoke();
            }
            catch (Exception ex)
            {
                FrameworkCore.LogWarning($"[SafeTeleportService] PreTeleportSetup error for '{req.Reason}': {ex.Message}");
            }

            // If floor is already solid right now, finish cleanly in one shot
            if (TryFindSolidFloorNonAlloc(req.TargetPosition, out Vector3 floorPt))
            {
                FinishTeleport(floorPt + Vector3.up * 1.15f, foundFloor: true);
                return;
            }

            // Otherwise freeze player at anchor while waiting up to MaxFloorWaitSeconds for floor colliders
            PlayerControlService.SetMovementLock(LockOwnerKey, true);
            PlayerControlService.TeleportImmediate(
                req.TargetPosition,
                yawDeg: req.YawDeg,
                pitchDeg: req.PitchDeg,
                ensureSurfaceReady: false,
                resolveSolidFloor: false,
                setFacingYaw: req.SetFacingYaw,
                keepFrozen: true,
                forceTargetRotation: true);

            _phase = TeleportPhase.WaitingForFloor;
            _phaseStartedAt = Time.unscaledTime;
        }

        private void FinishTeleport(Vector3 landing, bool foundFloor)
        {
            var req = _pending;
            _pending = null;
            _phase = TeleportPhase.Idle;

            var player = GameSceneCache.GetPlayerObject();
            if (player != null)
            {
                var cc = player.GetComponent<CharacterController>();
                var fpc = player.GetComponent<FirstPersonController>();
                if (cc != null) cc.enabled = false;
                player.transform.position = landing;
                if (req != null && req.SetFacingYaw)
                {
                    player.transform.rotation = Quaternion.Euler(0f, req.YawDeg, 0f);
                    PlayerControlService.SyncMouseLook(player, fpc, req.PitchDeg, forceTargetRotation: true);
                }
                if (fpc != null) fpc.m_MoveDir = Vector3.zero;
                Physics.SyncTransforms();
                if (cc != null) cc.enabled = true;
                if (fpc != null) fpc.enabled = true;
            }

            PlayerControlService.SetMovementLock(LockOwnerKey, false);

            if (req != null)
            {
                if (foundFloor)
                    VoidSafetyNet.RecordSafePosition(landing, ensureSurfaceReady: req.EnsureSurfaceReady);
                try { req.OnCompleted?.Invoke(landing); }
                catch (Exception ex) { FrameworkCore.LogWarning($"[SafeTeleportService] OnCompleted error: {ex.Message}"); }
            }
        }

        private bool TryFindSolidFloorNonAlloc(Vector3 anchorPos, out Vector3 hitPoint)
        {
            hitPoint = Vector3.zero;
            if (_floorHits == null)
                _floorHits = new Il2CppStructArray<RaycastHit>(16);

            var ray = new Ray(anchorPos + Vector3.up * 2.2f, Vector3.down);
            int count = Physics.RaycastNonAlloc(ray, _floorHits, 7.0f, ~0, QueryTriggerInteraction.Ignore);
            var playerTf = GameSceneCache.GetPlayerTransform();

            bool found = false;
            float bestAbsDy = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                var h = _floorHits[i];
                var col = h.collider;
                if (col == null || col.isTrigger) continue;
                if (playerTf != null && (col.transform == playerTf || col.transform.IsChildOf(playerTf))) continue;

                float dy = h.point.y - anchorPos.y;
                if (dy > 1.1f || dy < -3.5f) continue;
                float absDy = Mathf.Abs(dy);
                if (absDy < bestAbsDy)
                {
                    bestAbsDy = absDy;
                    hitPoint = h.point;
                    found = true;
                }
            }
            return found;
        }
    }
}
