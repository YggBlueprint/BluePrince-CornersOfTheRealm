using System;
using System.Collections.Generic;
using BluePrinceFramework.Scene;
using BluePrinceFramework.World;
using Il2Cpp;
using UnityEngine;
using UnityStandardAssets.Characters.FirstPerson;

namespace BluePrinceFramework.Player
{
    /// <summary>
    /// Shared Blue Prince player movement, camera/MouseLook sync, safe floor-resolved teleportation,
    /// and surface/underground world-state readiness utilities.
    /// Replaces scattered FirstPersonController/m_MouseLook hacks and removes the domain inversion
    /// where 12 unrelated features depended on OrindaMinecartPass for surface readiness.
    /// </summary>
    public static class PlayerControlService
    {
        private static readonly HashSet<string> _movementLockOwners = new HashSet<string>(StringComparer.Ordinal);
        private static bool _savedCanMove = true;
        private static bool _savedCanRotate = true;
        private static bool _hasSavedFpcState;

        public static bool HasMovementLock => _movementLockOwners.Count > 0;

        public static void ResetForNewDay()
        {
            _movementLockOwners.Clear();
            _hasSavedFpcState = false;
        }

        /// <summary>
        /// Ref-counted freeze/unfreeze of player locomotion &amp; camera look.
        /// Re-synchronizes <see cref="FirstPersonController.m_MouseLook"/> on release to prevent snapback.
        /// </summary>
        public static void SetMovementLock(string ownerKey, bool locked)
        {
            if (string.IsNullOrEmpty(ownerKey)) return;

            bool hadLocks = _movementLockOwners.Count > 0;
            if (locked) _movementLockOwners.Add(ownerKey);
            else _movementLockOwners.Remove(ownerKey);
            bool hasLocks = _movementLockOwners.Count > 0;

            if (hadLocks == hasLocks) return;

            var fpc = GameSceneCache.GetFirstPersonController();
            if (fpc == null) return;

            try
            {
                if (hasLocks)
                {
                    if (!_hasSavedFpcState)
                    {
                        _savedCanMove = fpc.m_CanMove;
                        _savedCanRotate = fpc.m_CanRotate;
                        _hasSavedFpcState = true;
                    }
                    fpc.m_CanMove = false;
                    fpc.m_CanRotate = false;
                }
                else
                {
                    var playerGo = GameSceneCache.GetPlayerObject();
                    SyncMouseLook(playerGo, fpc);
                    if (_hasSavedFpcState)
                    {
                        fpc.m_CanMove = _savedCanMove;
                        fpc.m_CanRotate = _savedCanRotate;
                        _hasSavedFpcState = false;
                    }
                    else
                    {
                        fpc.m_CanMove = true;
                        fpc.m_CanRotate = true;
                    }
                }
            }
            catch (Exception ex)
            {
                FrameworkCore.LogWarning($"[PlayerControlService] SetMovementLock('{ownerKey}', {locked}) error: {ex.Message}");
            }
        }

        /// <summary>
        /// Ensures surface Manor GridManager (<see cref="GridState.NORMAL"/> + room colliders),
        /// <c>/ROOMS</c> and <c>/TERRAIN</c> cullers, and <c>FirstPersonController.EnableYCheck</c>
        /// are active whenever any warp or recovery intentionally targets the Mount Holly surface world.
        /// </summary>
        public static void EnsureSurfaceWorldReady()
        {
            EnsureSurfaceWorldReady(GameSceneCache.GetPlayerObject());
        }

        public static void EnsureSurfaceWorldReady(GameObject player)
        {
            // Exit any active isolated zone (Reddington, Orindian Ruins, etc.) cleanly back to Mount Holly Manor first
            WorldZoneService.ReturnToBaseZone(reason: "EnsureSurfaceWorldReady", isExternalExit: true);

            try
            {
                var gm = GridManager.Instance;
                if (gm != null)
                {
                    if (gm.CurrentState != GridState.NORMAL)
                        gm.CurrentState = GridState.NORMAL;
                    try { gm.EnableRoomColliders(); } catch { }
                }

                // Wake /ROOMS master Culler if disabled while underground or outdoors
                var roomsGo = GameObject.Find("/ROOMS");
                if (roomsGo != null)
                {
                    if (!roomsGo.activeSelf)
                        roomsGo.SetActive(true);
                    var roomsCuller = roomsGo.GetComponent<Culler>();
                    if (roomsCuller != null && roomsCuller.CullingType == CullingState.Forced_off)
                    {
                        roomsCuller.CullingType = CullingState.Auto;
                        try { roomsCuller.TurnOn(); } catch { }
                    }
                }

                var terrainGo = GameSceneCache.GetTerrainRoot();
                if (terrainGo != null)
                {
                    var terrainCuller = terrainGo.GetComponent<Culler>();
                    if (terrainCuller != null && terrainCuller.CullingType == CullingState.Forced_off)
                    {
                        terrainCuller.CullingType = CullingState.Auto;
                        try
                        {
                            terrainCuller.TurnOn();
                            terrainCuller.AutoBehaviour();
                        }
                        catch { }
                    }
                }

                if (player != null)
                {
                    var fpc = player.GetComponent<FirstPersonController>();
                    if (fpc != null) fpc.EnableYCheck = true;
                }
            }
            catch (Exception ex)
            {
                FrameworkCore.LogWarning($"[PlayerControlService] EnsureSurfaceWorldReady note: {ex.Message}");
            }
        }

        /// <summary>
        /// Re-initializes <see cref="FirstPersonController.m_MouseLook"/> target quaternions from
        /// the current player &amp; camera transforms so the camera never snaps back after a warp or cutscene.
        /// </summary>
        public static void SyncMouseLook(
            GameObject player = null,
            FirstPersonController fpc = null,
            float pitchDeg = 0f,
            bool forceTargetRotation = false)
        {
            player ??= GameSceneCache.GetPlayerObject();
            fpc ??= player != null ? player.GetComponent<FirstPersonController>() : GameSceneCache.GetFirstPersonController();
            if (player == null || fpc == null || fpc.m_MouseLook == null) return;

            var cam = GameSceneCache.GetPlayerCamera();
            if (cam == null) return;

            cam.transform.localRotation = Mathf.Abs(pitchDeg) > 0.001f
                ? Quaternion.Euler(pitchDeg, 0f, 0f)
                : Quaternion.identity;
            try
            {
                fpc.m_MouseLook.Init(player.transform, cam.transform);
                if (forceTargetRotation)
                    fpc.m_MouseLook.ForceTargetRotation(player.transform, cam.transform);
            }
            catch (Exception ex)
            {
                FrameworkCore.LogWarning($"[PlayerControlService] SyncMouseLook note: {ex.Message}");
            }
        }

        /// <summary>
        /// Safely probes downward around <paramref name="anchorPos"/> (ignoring overhead roofs and triggers)
        /// to find the nearest solid floor collider surface and compute a safe capsule landing position.
        /// </summary>
        public static bool TryResolveSolidFloor(Vector3 anchorPos, out Vector3 safeLanding)
        {
            Vector3 probeOrigin = anchorPos + Vector3.up * 2.2f;
            var hits = Physics.RaycastAll(probeOrigin, Vector3.down, 6.0f, ~0, QueryTriggerInteraction.Ignore);
            if (hits != null && hits.Length > 0)
            {
                bool found = false;
                float bestDist = float.MaxValue;
                Vector3 bestPoint = Vector3.zero;

                for (int i = 0; i < hits.Length; i++)
                {
                    var h = hits[i];
                    if (h.collider == null || h.collider.isTrigger) continue;
                    float dy = h.point.y - anchorPos.y;
                    if (dy > 0.85f || dy < -2.2f) continue;
                    float absDy = Mathf.Abs(dy);
                    if (absDy < bestDist)
                    {
                        bestDist = absDy;
                        bestPoint = h.point;
                        found = true;
                    }
                }

                if (found)
                {
                    safeLanding = bestPoint + Vector3.up * 1.15f;
                    return true;
                }
            }

            safeLanding = anchorPos + Vector3.up * 1.35f;
            return false;
        }

        /// <summary>
        /// Safely teleports the player by toggling <see cref="CharacterController"/> (and optionally
        /// <see cref="FirstPersonController"/>), applying position/yaw/pitch, syncing physics transforms,
        /// and re-synchronizing <see cref="FirstPersonController.m_MouseLook"/>.
        /// </summary>
        public static bool TeleportImmediate(
            Vector3 worldPos,
            float yawDeg = 0f,
            float pitchDeg = 0f,
            bool ensureSurfaceReady = false,
            bool resolveSolidFloor = false,
            bool setFacingYaw = true,
            bool toggleFpc = true,
            bool keepFrozen = false,
            bool zeroMoveDir = true,
            bool syncTransforms = true,
            bool forceTargetRotation = false)
        {
            var player = GameSceneCache.GetPlayerObject();
            if (player == null) return false;

            if (ensureSurfaceReady)
                EnsureSurfaceWorldReady(player);

            Vector3 landing = worldPos;
            if (resolveSolidFloor)
                TryResolveSolidFloor(worldPos, out landing);

            var cc = player.GetComponent<CharacterController>();
            var fpc = player.GetComponent<FirstPersonController>();
            bool ccWasEnabled = cc != null && cc.enabled;
            bool fpcWasEnabled = fpc != null && fpc.enabled;

            try
            {
                if (toggleFpc && fpc != null && fpcWasEnabled) fpc.enabled = false;
                if (cc != null) cc.enabled = false;

                player.transform.position = landing;
                if (setFacingYaw)
                {
                    player.transform.rotation = Quaternion.Euler(0f, yawDeg, 0f);
                    SyncMouseLook(player, fpc, pitchDeg, forceTargetRotation);
                }
                if (zeroMoveDir && fpc != null)
                    fpc.m_MoveDir = Vector3.zero;
                if (syncTransforms)
                    Physics.SyncTransforms();
            }
            finally
            {
                if (!keepFrozen)
                {
                    if (cc != null && ccWasEnabled) cc.enabled = true;
                    if (toggleFpc && fpc != null && fpcWasEnabled) fpc.enabled = true;
                }
            }

            return true;
        }
    }
}
