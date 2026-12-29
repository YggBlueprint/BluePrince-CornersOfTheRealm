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

        private static readonly string[] ExteriorSectorRelPaths =
        {
            "SOUTH SECTOR",
            "EAST SECTOR",
            "WEST SECTOR",
            "_NORTH EAST SECTOR",
            "DRIVE SECTOR"
        };

        /// <summary>
        /// Ensures surface Manor GridManager (<see cref="GridState.NORMAL"/> + room colliders),
        /// <c>/ROOMS</c>, <c>/THE MANSION</c>, <c>/TERRAIN</c> (plus all 5 exterior sector cullers,
        /// <c>GRASS EDGE</c>, and <c>_CAMPSITE</c> that one-way Blackbridge Grotto / Overlook triggers
        /// disable), <c>/DAY/FOG FADER</c>, and <c>FirstPersonController.EnableYCheck</c> are restored
        /// whenever any warp, flight, or recovery intentionally targets the Mount Holly surface world.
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
                var roomsGo = GameSceneCache.GetRoomsRoot();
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

                // Restore /THE MANSION (disabled by Cull - Grotto/ON Box when entering Blackbridge Grotto /
                // Orindian Ruins Overlook — bypassed whenever the player flies or teleports away instead of
                // walking back through Cull - Grotto/OFF Box, otherwise leaving the Manor shell half-culled!)
                var mansionGo = GameSceneCache.GetMansionRoot();
                if (mansionGo != null)
                {
                    if (!mansionGo.activeSelf)
                        mansionGo.SetActive(true);
                    var staticMansion = mansionGo.transform.Find("_STATIC - mansion");
                    if (staticMansion != null && !staticMansion.gameObject.activeSelf)
                        staticMansion.gameObject.SetActive(true);
                }

                var terrainGo = GameSceneCache.GetTerrainRoot();
                if (terrainGo != null)
                {
                    if (!terrainGo.activeSelf)
                        terrainGo.SetActive(true);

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

                    // Restore exterior sector ExternalObjects / Cullers stuck in Forced_off after bypassing
                    // one-way triggers (e.g. Cull - For Court Access/OFF Box in Blackbridge Grotto tunnel
                    // forces DRIVE SECTOR, WEST SECTOR, and _NORTH EAST SECTOR to Forced_off).
                    Transform terrainTf = terrainGo.transform;
                    for (int i = 0; i < ExteriorSectorRelPaths.Length; i++)
                    {
                        var secTf = terrainTf.Find(ExteriorSectorRelPaths[i]);
                        if (secTf == null) continue;
                        var secGo = secTf.gameObject;
                        Culler secCuller = secGo.GetComponent<ExternalObjects>() ?? secGo.GetComponent<Culler>();
                        if (secCuller != null && secCuller.CullingType == CullingState.Forced_off)
                        {
                            secCuller.CullingType = CullingState.Auto;
                            if (secGo.activeInHierarchy)
                            {
                                try { secCuller.AutoBehaviour(); } catch { }
                            }
                        }
                    }

                    // Restore /TERRAIN/GRASS EDGE (disabled by Cull - For Court Access/OFF Box)
                    // and /TERRAIN/EAST SECTOR/_CAMPSITE (disabled by Cull - Court Cliff/OFF Box (1))
                    var grassEdge = terrainTf.Find("GRASS EDGE");
                    if (grassEdge != null && !grassEdge.gameObject.activeSelf)
                        grassEdge.gameObject.SetActive(true);

                    var campsite = terrainTf.Find("EAST SECTOR/_CAMPSITE");
                    if (campsite != null && !campsite.gameObject.activeSelf)
                        campsite.gameObject.SetActive(true);
                }

                // Reset /DAY/FOG FADER if stuck in Reddington View ("State 5") after flying out of the Overlook
                // while CharacterController was disabled (bypassing Fog Swap Collider - Reddington OnTriggerExit).
                var dayGo = GameSceneCache.FindTopLevelSceneObject("DAY");
                var fogFaderTf = dayGo != null ? dayGo.transform.Find("FOG FADER") : null;
                if (fogFaderTf != null && fogFaderTf.gameObject.activeInHierarchy)
                {
                    var fogFsm = fogFaderTf.GetComponent<PlayMakerFSM>();
                    if (fogFsm != null && string.Equals(fogFsm.ActiveStateName, "State 5", StringComparison.Ordinal))
                    {
                        try { fogFsm.SendEvent("Return to Previous"); } catch { }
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
