using System;
using BluePrinceFramework.World;
using BluePrinceRooms;
using Il2Cpp;
using UnityEngine;

namespace BluePrinceExpansion.Orindia
{
    /// <summary>
    /// Orindian B2 / Precipice isolation facade and Chess-level Cliff Elevator alignment helpers.
    /// Core Mount Holly Estate snapshot &amp; restoration now lives in <see cref="MountHollyManorZone"/>
    /// coordinated by <see cref="WorldZoneService"/>; this class provides <see cref="IsIsolated"/>
    /// plus B2-specific atmosphere, Chess-level awake, and Cliff Elevator alignment helpers.
    /// </summary>
    internal static class B2WorldIsolator
    {
        private const string CliffToCullRelPath = "SOUTH SECTOR/_CLIFF AREA/_CLIFF TO CULL";
        private const string CliffElevatorOuterRelPath = "SOUTH SECTOR/_CLIFF AREA/_CLIFF TO CULL/_GAMEPLAY/to bake POST elevator/Cliff Elevator";
        private const string CliffElevatorActualRelPath = "SOUTH SECTOR/_CLIFF AREA/_CLIFF TO CULL/_GAMEPLAY/to bake POST elevator/Cliff Elevator/Actual Elevator (to CULL)";
        private const string CliffElevatorCabRelPath = "SOUTH SECTOR/_CLIFF AREA/_CLIFF TO CULL/_GAMEPLAY/to bake POST elevator/Cliff Elevator/Actual Elevator (to CULL)/Cliff Elevator";
        private const string CliffFakeSwapRelPath = "SOUTH SECTOR/_CLIFF AREA/_CLIFF TO CULL/_GAMEPLAY/to bake POST elevator/Cliff CLIFF (fake swap)";
        private const string CliffRealRelPath = "SOUTH SECTOR/_CLIFF AREA/_CLIFF TO CULL/_GAMEPLAY/to bake POST elevator/Cliff CLIFF (real)";
        private const string ReplacementTopRelPath = "SOUTH SECTOR/_CLIFF AREA/_CLIFF TO CULL/_GAMEPLAY/to bake POST elevator/Replacement Top";
        private const string TerrainMainColliderRelPath = "_COLLIDERS/THE Terrain Main COLLIDER";
        private const string SouthSectorRelPath = "SOUTH SECTOR";
        private const string OutdoorLightsPath = "/DAY/Outdoor Lights";

        // Exact vanilla Cliff Elevator Chess-level bottom target from level2 LEVER PlayMakerFSM (State 2 DotweenMoveTransformTo):
        // Outer Cliff Elevator canonical localPosition = (-112.7487, 36.40, 49.9117) at bottom, (-112.7487, 53.84, 49.9117) at top
        // (worldPos.y = -17.4787 -> cab Floor Collider top Y = -24.606, flush with Shaft Floor Collider flat floor quad at Y = -24.643).
        public const float CliffElevatorCanonicalLocalX = -112.7487f;
        public const float CliffElevatorCanonicalLocalZ = 49.9117f;
        public const float CliffElevatorBottomLocalY = 36.40f;
        public const float CliffElevatorTopLocalY = 53.84f;
        public const float CliffElevatorChessDoor1OpenYaw = 100.0f;

        // Exact vanilla /UNDERGROUND/Candle Room localPosition when docked to the Cliff Elevator shaft
        // (matches LEVER FSM State 2 SetPosition & /UNDERGROUND/candle room target move -> worldPos (51, -9, 0)).
        // Vanilla Doors Open Back Up 2 moves Candle Room back to Vector3.zero (worldPos (35, 0, 10)) when riding up.
        private static readonly Vector3 CandleRoomElevatorDockedLocalPos = new Vector3(-16.0f, -9.0f, 10.0f);

        private static readonly string[] CliffElevatorDisabledMenuPaths =
        {
            "MENU",
            "Escape Menu (Esc Press)",
            "R Button (R Press)"
        };

        public static bool IsIsolated => MountHollyManorZone.Instance.IsIsolated;

        public static void ResetForNewDay()
        {
            MountHollyManorZone.Instance.OnResetForNewDay();
        }

        /// <summary>
        /// Applies B2 Orindian Ruins' pitch-dark subterranean camera clear color and abyssal fog
        /// so daytime skybox can never leak through distant cavern horizons or far-clip planes.
        /// </summary>
        public static void ApplyB2AbyssalAtmosphere()
        {
            var mainCam = ExpansionSceneCache.GetFirstPersonCamera();
            if (mainCam != null)
            {
                mainCam.clearFlags = CameraClearFlags.SolidColor;
                mainCam.backgroundColor = new Color(0.008f, 0.012f, 0.022f, 1f);
            }

            RenderSettings.fog = true;
            RenderSettings.fogColor = new Color(0.010f, 0.016f, 0.030f, 1f);
            RenderSettings.fogMode = FogMode.Exponential;
            RenderSettings.fogDensity = 0.0042f;
        }

        /// <summary>
        /// Ensures FPS Home (player parent) is reparented back to /__SYSTEM if vanilla Cliff Elevator's
        /// State 2 SetParent attached it to Cliff Elevator during descent.
        /// </summary>
        public static void RestoreFpsHomeParent()
        {
            try
            {
                var player = ExpansionSceneCache.GetPlayerObject();
                var systemGo = GameObject.Find("/__SYSTEM");
                if (player == null || systemGo == null) return;
                Transform fpsHome = player.transform.parent;
                if (fpsHome != null && fpsHome.name == "FPS Home" && fpsHome.parent != systemGo.transform)
                {
                    fpsHome.SetParent(systemGo.transform, true);
                    ExpansionCore.DebugInfo("[B2WorldIsolator] Reparented FPS Home back to /__SYSTEM.");
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[B2WorldIsolator] RestoreFpsHomeParent note: {ex.Message}");
            }
        }

        /// <summary>
        /// Re-enables the three vanilla menu PlayMakerFSMs (<c>MENU</c>, <c>Escape Menu (Esc Press)</c>,
        /// and <c>R Button (R Press)</c>) that Cliff Elevator's <c>Lever Turn - Gas ON</c> disables during
        /// descent and normally restores in <c>Doors Open Back Up</c> (which our B2 drop bypasses).
        /// </summary>
        public static void RestoreCliffElevatorDisabledMenus()
        {
            try
            {
                var uiCamGo = GameBridge.FindSceneObject("UI OVERLAY CAM") ?? GameObject.Find("/UI OVERLAY CAM");
                if (uiCamGo == null) return;
                Transform uiCamTf = uiCamGo.transform;

                bool modalActive = NativeBlueprintUi.HasActiveModal;
                int restored = 0;
                for (int i = 0; i < CliffElevatorDisabledMenuPaths.Length; i++)
                {
                    if (modalActive && i < 2) continue;
                    Transform tf = uiCamTf.Find(CliffElevatorDisabledMenuPaths[i]);
                    if (tf == null) continue;
                    var fsms = tf.GetComponents<PlayMakerFSM>();
                    for (int f = 0; f < fsms.Length; f++)
                    {
                        var fsm = fsms[f];
                        if (fsm != null && !fsm.enabled)
                        {
                            fsm.enabled = true;
                            restored++;
                        }
                    }
                }
                if (restored > 0)
                    ExpansionCore.DebugInfo($"[B2WorldIsolator] Re-enabled {restored} vanilla menu FSM(s) disabled by Cliff Elevator descent.");
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[B2WorldIsolator] RestoreCliffElevatorDisabledMenus note: {ex.Message}");
            }
        }

        /// <summary>
        /// Aligns the vanilla Cliff Elevator cab flush with its exact Chess puzzle level resting position
        /// (outer localPosition.y = 36.40, inner localPosition = zero), ensures the hollow shaft landing
        /// (Cliff CLIFF fake swap) is active, opens Door1 (+100 deg) for stepping out onto the Chess landing,
        /// and settles the LEVER PlayMakerFSM into bottom-idle Prestate 2 so pulling the lever rides back up.
        /// </summary>
        public static void AlignCliffElevatorAtChessLevel(bool openDoorForChessLevel = true, bool syncLeverFsmToBottom = true)
        {
            try
            {
                RestoreFpsHomeParent();

                var terrainGo = ExpansionSceneCache.GetTerrainRoot() ?? GameObject.Find("/TERRAIN");
                if (terrainGo == null) return;

                var cliffCull = terrainGo.transform.Find(CliffToCullRelPath);
                if (cliffCull != null) ActivateWithParents(cliffCull);

                // Match vanilla bottom-of-shaft terrain swap (hollow shaft active, solid cliff cap inactive)
                var fakeSwap = terrainGo.transform.Find(CliffFakeSwapRelPath);
                if (fakeSwap != null && !fakeSwap.gameObject.activeSelf)
                    fakeSwap.gameObject.SetActive(true);
                var realCliff = terrainGo.transform.Find(CliffRealRelPath);
                if (realCliff != null && realCliff.gameObject.activeSelf)
                    realCliff.gameObject.SetActive(false);
                var replTop = terrainGo.transform.Find(ReplacementTopRelPath);
                if (replTop != null && !replTop.gameObject.activeSelf)
                    replTop.gameObject.SetActive(true);

                var outerElev = terrainGo.transform.Find(CliffElevatorOuterRelPath);
                var actualElev = terrainGo.transform.Find(CliffElevatorActualRelPath);
                var cab = terrainGo.transform.Find(CliffElevatorCabRelPath);

                if (outerElev != null) ActivateWithParents(outerElev);
                if (actualElev != null) ActivateWithParents(actualElev);
                if (cab != null) ActivateWithParents(cab);

                Transform door1 = cab != null ? GameBridge.FindDeep(cab, "Door1") : null;
                Transform door2 = cab != null ? GameBridge.FindDeep(cab, "Door2") : null;
                Transform lever = cab != null ? GameBridge.FindDeep(cab, "LEVER") : null;

                // Stop any residual vanilla DOTween on outer/inner cab or doors before snapping
                try
                {
                    if (outerElev != null) Il2CppDG.Tweening.DOTween.Kill(outerElev, false);
                    if (actualElev != null) Il2CppDG.Tweening.DOTween.Kill(actualElev, false);
                    if (cab != null) Il2CppDG.Tweening.DOTween.Kill(cab, false);
                    if (door1 != null) Il2CppDG.Tweening.DOTween.Kill(door1, false);
                    if (door2 != null) Il2CppDG.Tweening.DOTween.Kill(door2, false);
                    if (lever != null) Il2CppDG.Tweening.DOTween.Kill(lever, false);
                }
                catch { }

                // Zero out any residual local offset on child containers, then snap outer cab to exact canonical Chess pose
                // (restoring canonical X/Z eliminates any ±4cm lateral drift from sudden-drop cabShudder).
                if (actualElev != null) actualElev.localPosition = Vector3.zero;
                if (cab != null) cab.localPosition = Vector3.zero;
                if (outerElev != null)
                {
                    outerElev.localPosition = new Vector3(
                        CliffElevatorCanonicalLocalX,
                        CliffElevatorBottomLocalY,
                        CliffElevatorCanonicalLocalZ);
                }

                // Match vanilla Doors Open Back Up at the Chess puzzle level (Door1 swung open +100 deg, Door2 closed 0 deg)
                if (openDoorForChessLevel)
                {
                    if (door1 != null) door1.localRotation = Quaternion.Euler(0f, CliffElevatorChessDoor1OpenYaw, 0f);
                    if (door2 != null) door2.localRotation = Quaternion.identity;
                }

                // Settle LEVER FSM into bottom-idle Prestate 2 so it never re-fires State 3 / Doors Open Back Up
                // and is immediately ready to pull for riding back up to the Cliff Overlook.
                if (syncLeverFsmToBottom && lever != null)
                {
                    var leverFsm = lever.GetComponent<PlayMakerFSM>();
                    if (leverFsm != null)
                    {
                        if (!leverFsm.enabled) leverFsm.enabled = true;
                        string st = leverFsm.ActiveStateName ?? "";
                        bool alreadyBottomIdle =
                            string.Equals(st, "Prestate 2", StringComparison.Ordinal) ||
                            string.Equals(st, "State 5", StringComparison.Ordinal) ||
                            string.Equals(st, "State 6", StringComparison.Ordinal);
                        if (!alreadyBottomIdle && leverFsm.Fsm != null)
                        {
                            try
                            {
                                leverFsm.Fsm.SetState("Prestate 2");
                                ExpansionCore.DebugInfo($"[B2WorldIsolator] Transitioned Cliff Elevator LEVER FSM '{st}' -> 'Prestate 2'.");
                            }
                            catch (Exception fsmEx)
                            {
                                ExpansionCore.DebugInfo($"[B2WorldIsolator] LEVER SetState note: {fsmEx.Message}");
                            }
                        }
                    }

                    // Mirror vanilla Doors Open Back Up's 3 SetProperty actions (re-enable Tab/Esc/R menu FSMs
                    // that Lever Turn - Gas ON disabled on descent, since Prestate 2 bypasses Doors Open Back Up).
                    RestoreCliffElevatorDisabledMenus();
                }

                Physics.SyncTransforms();
                if (outerElev != null)
                {
                    ExpansionCore.DebugInfo(
                        $"[B2WorldIsolator] Aligned Cliff Elevator at Chess level " +
                        $"(outerLocalY={outerElev.localPosition.y:F2}, outerWorldY={outerElev.position.y:F2}).");
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[B2WorldIsolator] AlignCliffElevatorAtChessLevel failed: {ex}");
            }
        }

        /// <summary>
        /// Prepares the exact vanilla Cliff Elevator bottom-landing state when ascending from B2 Orindian Ruins
        /// into the Chess-level Cliff Elevator cab:
        /// - Docks <c>/UNDERGROUND/Candle Room</c> at <c>(-16, -9, 10)</c> so <c>_CULLABLE - gas joint</c> connects
        ///   flush to the open elevator door (even if the player entered B2 via Minecart Pass without riding down).
        /// - Keeps <c>_CULLABLE - candle room</c> and <c>_STATIC/cullabe - PRECiPICE</c> INACTIVE (exact vanilla
        ///   bottom-of-elevator state!). Walking into Gas Joint crosses <c>ON Box - coming from elevator</c> to
        ///   activate The Precipice normally, while pulling the Cliff Elevator lever straight back up lets vanilla
        ///   <c>Doors Open Back Up 2</c> move <c>Candle Room</c> back to <c>(0, 0, 0)</c> without dragging
        ///   Precipice cliff meshes, waterfalls, or <c>D - Spot Light (1)</c> +9m upwards into the surface world!
        /// </summary>
        public static void EnsureChessElevatorLandingReady()
        {
            var terrainGo = ExpansionSceneCache.GetTerrainRoot() ?? GameObject.Find("/TERRAIN");
            if (terrainGo != null)
            {
                // Ensure /TERRAIN and SOUTH SECTOR cullers are not stuck Forced_off (e.g. entered B2 from Inner Sanctum)
                var terrainCuller = terrainGo.GetComponent<Culler>();
                if (terrainCuller != null && terrainCuller.CullingType == CullingState.Forced_off)
                {
                    terrainCuller.CullingType = CullingState.Auto;
                    try { terrainCuller.TurnOn(); terrainCuller.AutoBehaviour(); } catch { }
                }
                var southSec = terrainGo.transform.Find(SouthSectorRelPath);
                if (southSec != null)
                {
                    Culler secCuller = southSec.GetComponent<ExternalObjects>() ?? southSec.GetComponent<Culler>();
                    if (secCuller != null && secCuller.CullingType == CullingState.Forced_off)
                    {
                        secCuller.CullingType = CullingState.Auto;
                        try { secCuller.TurnOn(); secCuller.AutoBehaviour(); } catch { }
                    }
                }

                // Match vanilla Lever Turn - Gas ON (disabled while elevator is at bottom; re-enabled by Doors Open Back Up 2)
                var mainCol = terrainGo.transform.Find(TerrainMainColliderRelPath);
                if (mainCol != null && mainCol.gameObject.activeSelf)
                    mainCol.gameObject.SetActive(false);
            }

            // Ensure Outdoor Lights are active at the elevator cab (vanilla OFF Box - leaving to elevator restores them
            // before riding up; walking forward into Precipice crosses ON Box - coming from elevator to dim them).
            var outdoorLights = GameObject.Find(OutdoorLightsPath);
            if (outdoorLights != null && !outdoorLights.activeSelf)
                outdoorLights.SetActive(true);

            var undergroundGo = ExpansionSceneCache.GetUndergroundRoot() ?? GameObject.Find("/UNDERGROUND");
            if (undergroundGo != null)
            {
                if (!undergroundGo.activeSelf) undergroundGo.SetActive(true);
                var candleRoom = undergroundGo.transform.Find("Candle Room");
                if (candleRoom != null)
                {
                    ActivateWithParents(candleRoom);
                    candleRoom.localPosition = CandleRoomElevatorDockedLocalPos;

                    // CRITICAL: Keep _CULLABLE - candle room & cullabe - PRECiPICE INACTIVE while inside the Cliff Elevator!
                    // Otherwise pulling the lever to ride straight up moves Candle Room +9m upward to (0,0,0) with
                    // Precipice's duplicate cliff meshes & D - Spot Light (1) directional light still active on the surface!
                    var candleCull = candleRoom.Find("_CULLABLE - candle room");
                    if (candleCull != null)
                    {
                        var precipice = candleCull.Find("_STATIC/cullabe - PRECiPICE");
                        if (precipice != null && precipice.gameObject.activeSelf)
                            precipice.gameObject.SetActive(false);
                        if (candleCull.gameObject.activeSelf)
                            candleCull.gameObject.SetActive(false);
                    }

                    var gasJoint = candleRoom.Find("_CULLABLE - gas joint");
                    if (gasJoint != null) ActivateWithParents(gasJoint);
                }

                DeactivatePrecipiceConflictingZones(undergroundGo.transform);
            }

            AlignCliffElevatorAtChessLevel(openDoorForChessLevel: true, syncLeverFsmToBottom: true);
        }

        /// <summary>
        /// Ensures Candle Room (Chess puzzle level at canonical underground localPosition zero),
        /// <c>_CULLABLE - candle room</c>, <c>_STATIC/cullabe - PRECiPICE</c>, Gas Joint, and the
        /// Cliff Elevator cab hierarchy are active (used when warping directly into the Chess Room
        /// via Orinda Minecart Pass, NOT when landing inside the Cliff Elevator cab).
        /// </summary>
        public static void EnsureChessLevelAwake()
        {
            var undergroundGo = ExpansionSceneCache.GetUndergroundRoot() ?? GameObject.Find("/UNDERGROUND");
            if (undergroundGo != null)
            {
                if (!undergroundGo.activeSelf) undergroundGo.SetActive(true);
                var candleRoom = undergroundGo.transform.Find("Candle Room");
                if (candleRoom != null)
                {
                    ActivateWithParents(candleRoom);
                    // Reset to canonical underground coordinates (35, 0, 10) in case an earlier Cliff Elevator
                    // ride left Candle Room docked at (-16, -9, 10).
                    candleRoom.localPosition = Vector3.zero;

                    var candleCull = candleRoom.Find("_CULLABLE - candle room");
                    if (candleCull != null)
                    {
                        ActivateWithParents(candleCull);
                        EnsureEnvironmentPartLoaded(candleCull);
                        // Also activate _STATIC/cullabe - PRECiPICE (Precipice walkway, cliff rock & Chess Room)
                        // which starts inactive in level2 if the player entered B2 without riding down from the cliff.
                        var precipice = candleCull.Find("_STATIC/cullabe - PRECiPICE");
                        if (precipice != null)
                        {
                            ActivateWithParents(precipice);
                            EnsureEnvironmentPartLoaded(precipice);
                        }
                    }
                    var gasJoint = candleRoom.Find("_CULLABLE - gas joint");
                    if (gasJoint != null) ActivateWithParents(gasJoint);
                }

                // Vanilla ON Box - under candles enforces mutual exclusion between cullabe - PRECiPICE
                // and Mine Joint / Reservoir (Mine Joint's tunnel & torch sit directly overhead of the Chess Room
                // at Y=-11.15, and Reservoir rocks/docks clip the east side of The Precipice).
                DeactivatePrecipiceConflictingZones(undergroundGo.transform);
            }

            AlignCliffElevatorAtChessLevel(openDoorForChessLevel: true, syncLeverFsmToBottom: true);
        }

        /// <summary>
        /// Deactivates underground zones that physically overlap The Precipice / Chess Room 3D volume
        /// (Mine Joint hangs directly above the Chess Table at Y=-11.15; Reservoir overlaps East Precipice).
        /// Mirrors vanilla's `ON Box - under candles` PlayMakerFSM.
        /// </summary>
        public static void DeactivatePrecipiceConflictingZones(Transform undergroundRoot = null)
        {
            try
            {
                if (undergroundRoot == null)
                {
                    var ug = ExpansionSceneCache.GetUndergroundRoot() ?? GameObject.Find("/UNDERGROUND");
                    undergroundRoot = ug != null ? ug.transform : null;
                }
                if (undergroundRoot == null) return;

                var mineJointCull = undergroundRoot.Find("Mine Joint/_CULLBLE - mine joint");
                if (mineJointCull != null && mineJointCull.gameObject.activeSelf)
                {
                    mineJointCull.gameObject.SetActive(false);
                    ExpansionCore.DebugInfo("[B2WorldIsolator] Deactivated overlapping Mine Joint/_CULLBLE - mine joint for The Precipice.");
                }

                var reservoirCull = undergroundRoot.Find("Reservoir/_CULLABLE - reservoir");
                if (reservoirCull != null && reservoirCull.gameObject.activeSelf)
                {
                    reservoirCull.gameObject.SetActive(false);
                    ExpansionCore.DebugInfo("[B2WorldIsolator] Deactivated overlapping Reservoir/_CULLABLE - reservoir for The Precipice.");
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[B2WorldIsolator] DeactivatePrecipiceConflictingZones note: {ex.Message}");
            }
        }

        private static readonly string[] PrecipiceOverlappingCullTriggerNames =
        {
            "Cull - reservoir",
            "Cull - gear room",
            "Cull - catacomb",
            "Cull - Secret Beach"
        };

        /// <summary>
        /// Mirrors vanilla `ON Box - coming from elevator` / `OFF Box - leaving to elevator`:
        /// suppresses (active=false) or restores (active=true) the overlapping underground cull trigger groups
        /// whose BoxColliders intersect the Chess Room (e.g. `Cull - reservoir/ON Box (8)` and `Cull - gear room/ON Box (4)`).
        /// Uses `Terain Trigger Colliders`'s parent because the root GameObject name literally contains '/'.
        /// </summary>
        public static void SetPrecipiceOverlappingCullTriggersActive(bool active)
        {
            try
            {
                var anchor = GameObject.Find("/CULL GRID - GROUNDS/UNDERGROUND/Terain Trigger Colliders");
                Transform cullGridRoot = anchor != null ? anchor.transform.parent : null;
                if (cullGridRoot == null) return;

                for (int i = 0; i < PrecipiceOverlappingCullTriggerNames.Length; i++)
                {
                    var child = cullGridRoot.Find(PrecipiceOverlappingCullTriggerNames[i]);
                    if (child != null && child.gameObject.activeSelf != active)
                        child.gameObject.SetActive(active);
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[B2WorldIsolator] SetPrecipiceOverlappingCullTriggersActive({active}) note: {ex.Message}");
            }
        }

        /// <summary>
        /// Resolves a safe standing position inside the vanilla Cliff Elevator cab at the Chess puzzle level,
        /// preferring a saved underground elevator return position if present.
        /// </summary>
        public static bool TryResolveChessElevatorLanding(bool hasSavedPos, Vector3 savedPos, out Vector3 landingPos)
        {
            // Prefer the live flush vanilla Cliff Elevator cab position at the Chess puzzle level first
            // (guaranteed aligned at outer localY=36.40 / floor Y=-24.61!) before falling back to savedPos.
            var terrainGo = ExpansionSceneCache.GetTerrainRoot() ?? GameObject.Find("/TERRAIN");
            if (terrainGo != null)
            {
                var cab = terrainGo.transform.Find(CliffElevatorCabRelPath);
                if (cab != null)
                {
                    var ptLight = GameBridge.FindDeep(cab, "Point Light");
                    if (ptLight != null && ptLight.position.y < -15f)
                    {
                        // Point Light sits at worldY ~ -22.53 when cab is flush at Chess level (floor top Y = -24.61);
                        // -0.90m places targetPos at ~ -23.43 (vertical center of cab) for WarpPlayerSafely raycast.
                        landingPos = ptLight.position + Vector3.down * 0.90f;
                        return true;
                    }
                    var lever = GameBridge.FindDeep(cab, "LEVER");
                    if (lever != null && lever.position.y < -15f)
                    {
                        landingPos = lever.position + new Vector3(0f, -0.20f, 0.95f);
                        return true;
                    }
                }
            }

            if (hasSavedPos && savedPos.y < -15f && savedPos.y > -40f)
            {
                landingPos = savedPos;
                return true;
            }

            // Fallback: Chess-level elevator landing corridor inside _CULLABLE - gas joint
            // (NEVER use UNDERGROUND/Candle Room's empty root pivot at (35, 0, 10)!)
            var undergroundGo = GameObject.Find("/UNDERGROUND");
            if (undergroundGo != null)
            {
                var gasLanding = undergroundGo.transform.Find("Candle Room/_CULLABLE - gas joint/OFF Box - leaving to elevator")
                    ?? undergroundGo.transform.Find("Candle Room/_CULLABLE - gas joint/ON Box - coming from elevator");
                if (gasLanding != null)
                {
                    landingPos = gasLanding.position;
                    return true;
                }
            }

            landingPos = hasSavedPos ? savedPos : new Vector3(35.0f, 1.15f, 12.2f);
            return false;
        }

        private static void EnsureEnvironmentPartLoaded(Transform root)
        {
            if (root == null) return;
            try
            {
                var envPart = root.GetComponent<EnvironmentPart>() ?? root.GetComponentInChildren<EnvironmentPart>(true);
                if (envPart == null || envPart.IsSet || envPart.IsLoading) return;

                var mgr = AddressablesManager.Instance;
                if (mgr != null) mgr.SetEnvironmentMeshes(envPart);
                else envPart.SetEnvironmentMeshes();
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[B2WorldIsolator] EnsureEnvironmentPartLoaded note: {ex.Message}");
            }
        }

        private static void ActivateWithParents(Transform t)
        {
            for (var p = t; p != null; p = p.parent)
            {
                if (!p.gameObject.activeSelf)
                    p.gameObject.SetActive(true);
            }
        }
    }
}
