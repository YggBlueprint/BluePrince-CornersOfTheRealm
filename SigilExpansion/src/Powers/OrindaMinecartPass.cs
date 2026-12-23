using System;
using System.Collections.Generic;
using BluePrinceExpansion.Orindia;
using BluePrinceRooms;
using Il2Cpp;
using UnityEngine;
using UnityStandardAssets.Characters.FirstPerson;

namespace BluePrinceExpansion.Powers
{
    /// <summary>
    /// Orinda Aries — Minecart Pass (Priority 30):
    /// Unlimited 0-step fast travel between Entrance Hall, Inner Sanctum (activating underground
    /// cullers safely before teleport), and Orindian Station once OrindianCastleUnlocked is true.
    /// </summary>
    public sealed class OrindaMinecartPass : IExpansionModule, ISigilPower
    {
        public string Name => "OrindaMinecartPass";
        public int Priority => 30;

        public RealmId Realm => RealmId.OrindaAries;
        public string ShortSummary => "Stamped in black iron for the subterranean rails. Unlocks the hidden minecart spur in the south-east corner of the Entrance Hall and the sealed rail bulkhead in the Sanctum Tunnel.";
        public bool HasDirectActivation => false;
        public string ActivationButtonLabel => "";

        // Verified from BLUE PRINCE_Data/level2:
        //   ROOMS/Entrance Hall = (35.00, 0.00, 15.00); foyer clear of center table = (35.00, 0.00, 12.20)
        //   UNDERGROUND/Inner Sanctum root pivot is at (40.67, 0.00, 10.44) (113m away from the real hall!).
        //   The real vaulted 8-door Inner Sanctum floor is at Y = -14.08 centered near (49.65, -14.08, 113.45),
        //   with Sigil Pillar at (50.16, -14.12, 112.82). (48.20, -14.08, 114.60) is open stone floor facing SE.
        private static readonly Vector3 EntranceHallFallbackPos = new Vector3(35.0f, 0.0f, 12.2f);
        private static readonly Vector3 InnerSanctumFallbackPos = new Vector3(48.20f, -14.08f, 114.60f);
        private static readonly Vector3 Room46FallbackPos = new Vector3(35.0f, 0.0f, 102.5f);
        // Verified from level2 + live inspect_bounds_and_ui:
        //   UNDERGROUND/Candle Room sits at (35, 0, 10) rotated 180 deg Y.
        //   Chess Room/_GAMEPLAY/Exit Angle is at world (2.626, -14.280, -12.623) facing +Z (yaw 0)
        //   directly behind ChessTable at (2.752, -14.402, -11.207) toward the 6 Big Pieces alcoves.
        private static readonly Vector3 PrecipiceChessFallbackPos = new Vector3(2.63f, -15.20f, -12.62f);

        private static OrindaMinecartPass _instance;

        // Deferred warp state (holds player safely frozen while Addressables EnvironmentPart streams in)
        private bool _warpPending;
        private Vector3 _pendingAnchor;
        private string _pendingDestination;
        private EnvironmentPart _pendingEnvPart;
        private Transform _pendingCullRoot;
        private float _pendingDeadline;
        private bool _pendingHasYaw;
        private float _pendingYaw;
        private bool _pendingIsUnderground;
        private string _pendingHudRoomLabel;
        private string _pendingHudRankLabel;
        private CharacterController _frozenCc;
        private FirstPersonController _frozenFpc;
        private bool _frozenFpcWasEnabled;

        // Tracks underground culling/Y-check suppression applied when warping directly into Inner Sanctum
        // (prevents FirstPersonController.RoomVerticalCheck from snapping the player up to Antechamber/Rank 9!)
        private bool _undergroundStateApplied;
        private float _nextSurfaceCheckAt;

        // Cached O(depth) Precipice mutual-exclusion guard refs (prevents Mine Joint / Reservoir from
        // ever overlapping The Precipice / Chess Room after Minecart Pass, Cliff Elevator, or B2 return).
        private Transform _cachedPrecipiceTf;
        private Transform _cachedMineJointCullTf;
        private Transform _cachedReservoirCullTf;
        private float _nextPrecipiceRefRetryAt;
        private float _nextPrecipiceGuardAt;

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
        }

        public static bool IsWarpPending => _instance != null && _instance._warpPending;

        internal static void CaptureQuickSave(QuickSave.PowersQuickSaveData dst)
        {
            if (dst == null || _instance == null) return;
            dst.OrindaUndergroundStateApplied = _instance._undergroundStateApplied;
        }

        internal static void RestoreQuickSave(QuickSave.PowersQuickSaveData src)
        {
            if (src == null || _instance == null) return;
            _instance.CancelPendingWarp();
            _instance._undergroundStateApplied = src.OrindaUndergroundStateApplied;
        }

#if DEBUG
        public static void DebugWarpToEntranceHall() => _instance?.TravelToEntranceHallAt(null, 0f, playInstantAudio: false);
        public static void DebugWarpToInnerSanctum() => _instance?.TravelToInnerSanctum(playInstantAudio: false);
        public static void DebugWarpToRoom46() => _instance?.TravelToRoom46(playInstantAudio: false);
        public static void DebugWarpToPrecipiceChess() => _instance?.TravelToPrecipiceChess(playInstantAudio: false);
#endif
        public static void BoardExpressReturnToEntranceHall()
        {
            World.OrindaMinecartNookController.BeginCinematicReturnToEntranceHallFromB2();
        }

        public static void ExecuteWarpToEntranceHallNook(Vector3 exitAnchor, float exitYawDeg)
        {
            _instance?.TravelToEntranceHallAt(exitAnchor, exitYawDeg, playInstantAudio: false);
        }

        public static void ExecuteWarpToSanctumTunnelNook(Vector3 exitAnchor, float exitYawDeg)
        {
            _instance?.TravelToSanctumTunnelNookAt(exitAnchor, exitYawDeg);
        }

        public void OnNewDay(int dayNumber)
        {
            CancelPendingWarp();
            _undergroundStateApplied = false;
            _nextSurfaceCheckAt = 0f;
            _cachedPrecipiceTf = null;
            _cachedMineJointCullTf = null;
            _cachedReservoirCullTf = null;
            _nextPrecipiceRefRetryAt = 0f;
            _nextPrecipiceGuardAt = Time.unscaledTime + 0.43f;
        }

        public void OnUpdate()
        {
            if (GridManager.Instance == null) return;

            if (_warpPending)
            {
                try
                {
                    TickPendingWarp();
                }
                catch (Exception ex)
                {
                    ExpansionCore.Log.Error($"[OrindaMinecartPass] Pending warp failed: {ex}");
                    CancelPendingWarp();
                }
                return;
            }

            float now = Time.unscaledTime;

            // Lightweight Precipice overlap guard: while the player is inside The Precipice / Chess Room
            // and cullabe - PRECiPICE is active, Mine Joint and Reservoir MUST stay inactive (vanilla
            // mutual exclusion enforced by ON Box - under candles, which Cliff Elevator / warps bypass).
            if (now >= _nextPrecipiceGuardAt)
            {
                _nextPrecipiceGuardAt = now + 0.47f;
                TickPrecipiceOverlapGuard(now);
            }

            // If player entered Underground via Minecart Pass and later walked back up to the surface on foot
            // (e.g. Foundation Elevator / Curved Drive Tunnel / Well / Tomb), restore surface state cleanly.
            // While still underground, keep EnableYCheck disabled in case any trigger/OnEnable tried to flip it back.
            if (_undergroundStateApplied && now >= _nextSurfaceCheckAt)
            {
                _nextSurfaceCheckAt = now + 0.5f;
                if (!OrindianCastleGrid.IsPlayerInOrindianCastle && !World.ReddingtonZoneController.IsInReddington)
                {
                    var player = FindPlayer();
                    if (player != null)
                    {
                        if (player.transform.position.y >= -4.0f)
                        {
                            RestoreSurfaceWorldState(player);
                            ExpansionCore.DebugInfo("[OrindaMinecartPass] Player returned to surface on foot — restored surface GridManager, /TERRAIN culler, and EnableYCheck.");
                        }
                        else
                        {
                            var fpc = player.GetComponent<FirstPersonController>();
                            if (fpc != null && fpc.EnableYCheck)
                                fpc.EnableYCheck = false;
                        }
                    }
                }
            }
        }

        private void TickPrecipiceOverlapGuard(float now)
        {
            if (OrindianCastleGrid.IsPlayerInOrindianCastle || World.ReddingtonZoneController.IsInReddington)
                return;

            var playerTf = ExpansionSceneCache.GetPlayerTransform();
            if (playerTf == null) return;

            Vector3 pos = playerTf.position;
            // Strictly inside The Precipice / Chess Chamber / Gas Joint approach (clear of Candle Room stairs at X<-15.5, Z>0)
            if (pos.y > -8.0f || pos.z >= -2.0f || pos.x <= -15.0f)
                return;

            if (_cachedPrecipiceTf == null || _cachedMineJointCullTf == null || _cachedReservoirCullTf == null)
            {
                if (now < _nextPrecipiceRefRetryAt) return;
                var ug = ExpansionSceneCache.GetUndergroundRoot();
                if (ug == null)
                {
                    _nextPrecipiceRefRetryAt = now + 3.0f;
                    return;
                }
                Transform ugTf = ug.transform;
                if (_cachedPrecipiceTf == null)
                    _cachedPrecipiceTf = ugTf.Find("Candle Room/_CULLABLE - candle room/_STATIC/cullabe - PRECiPICE");
                if (_cachedMineJointCullTf == null)
                    _cachedMineJointCullTf = ugTf.Find("Mine Joint/_CULLBLE - mine joint");
                if (_cachedReservoirCullTf == null)
                    _cachedReservoirCullTf = ugTf.Find("Reservoir/_CULLABLE - reservoir");

                if (_cachedPrecipiceTf == null || _cachedMineJointCullTf == null || _cachedReservoirCullTf == null)
                    _nextPrecipiceRefRetryAt = now + 3.0f;
            }

            if (_cachedPrecipiceTf == null || !_cachedPrecipiceTf.gameObject.activeInHierarchy)
                return;

            if (_cachedMineJointCullTf != null && _cachedMineJointCullTf.gameObject.activeSelf)
            {
                _cachedMineJointCullTf.gameObject.SetActive(false);
                ExpansionCore.DebugInfo("[OrindaMinecartPass] Precipice overlap guard deactivated lingering Mine Joint/_CULLBLE - mine joint.");
            }
            if (_cachedReservoirCullTf != null && _cachedReservoirCullTf.gameObject.activeSelf)
            {
                _cachedReservoirCullTf.gameObject.SetActive(false);
                ExpansionCore.DebugInfo("[OrindaMinecartPass] Precipice overlap guard deactivated lingering Reservoir/_CULLABLE - reservoir.");
            }
        }


        public string GetStatusLine()
        {
            return ((ExpansionSaveState.Current.OrindianRailExpressUnlocked || ExpansionSaveState.Current.B2RailSwitchTokenUnlocked) &&
                    ExpansionSaveState.Current.OrindianCastleUnlocked)
                ? "Carries you straight from the Entrance Hall to the Orindian Castle entrance."
                : "A hidden rail nook waits in the south-east corner of the Entrance Hall.";
        }

        public bool CanActivateNow(out string reasonIfNot)
        {
            if (!SigilManager.IsEquipped(RealmId.OrindaAries))
            {
                reasonIfNot = "Orinda Aries Sigil must be equipped to use the Minecart Pass.";
                return false;
            }

            var player = FindPlayer();
            if (player == null)
            {
                reasonIfNot = "Player controller not found.";
                return false;
            }

            Vector3 pPos = player.transform.position;
            bool inEh = IsInEntranceHall(pPos);
            bool inSanctum = IsInInnerSanctum(pPos);
            bool inB2Express = ExpansionSaveState.Current.OrindianRailExpressUnlocked && IsInB2OrindianExpressZone(pPos);
            if (!inEh && !inSanctum && !inB2Express)
            {
                reasonIfNot = ExpansionSaveState.Current.OrindianRailExpressUnlocked
                    ? "Board Rail is available from the Entrance Hall, Inner Sanctum, or Orindian Station."
                    : "Board Rail is only available in the Entrance Hall or Inner Sanctum.";
                return false;
            }

            reasonIfNot = null;
            return true;
        }

        public void Activate()
        {
            try
            {
                if (!CanActivateNow(out _))
                    return;

                var player = FindPlayer();
                if (player == null) return;

                Vector3 pPos = player.transform.position;
                bool express = ExpansionSaveState.Current.OrindianRailExpressUnlocked && ExpansionSaveState.Current.OrindianCastleUnlocked;
                bool inEh = IsInEntranceHall(pPos);
                bool inSanctum = IsInInnerSanctum(pPos);
                bool inB2 = express && IsInB2OrindianExpressZone(pPos);

                if (inB2 || inSanctum)
                {
                    TravelToEntranceHall();
                    return;
                }

                if (inEh)
                {
                    if (express) TravelToOrindianStation();
                    else TravelToInnerSanctum();
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[OrindaMinecartPass] Activate failed: {ex}");
            }
        }

        private static bool IsInB2OrindianExpressZone(Vector3 playerPos)
        {
            if (!OrindianCastleGrid.IsPlayerInOrindianCastle) return false;
            // Available inside Orindian Vestibule (1,0) OR at the Main Gate threshold (Z >= 148) OR at the South Elevator landing
            Vector3 vestCenter = OrindianCastleGrid.TileWorldCenter(1, 0);
            if (Mathf.Abs(playerPos.x - vestCenter.x) <= 7.0f &&
                playerPos.z >= vestCenter.z - 10.0f &&
                playerPos.z <= vestCenter.z + 6.0f)
                return true;
            return Vector3.Distance(playerPos, OrindianCastleGrid.OrindianStationPosition) <= 8.0f;
        }

        private static bool IsInEntranceHall(Vector3 playerPos)
        {
            var ehGo = ExpansionSceneCache.GetEntranceHall();
            Vector3 ehCenter = ehGo != null ? ehGo.transform.position : new Vector3(35.0f, 0.0f, 15.0f);
            return Mathf.Abs(playerPos.x - ehCenter.x) <= 5.5f
                && Mathf.Abs(playerPos.z - ehCenter.z) <= 5.5f
                && playerPos.y >= ehCenter.y - 2.0f
                && playerPos.y <= ehCenter.y + 6.0f;
        }

        private static bool IsInInnerSanctum(Vector3 playerPos)
        {
            // Vaulted Inner Sanctum hall sits at Y ≈ -14.08 around (49.65, -14.08, 113.45)
            // (including the 8 Sigil Room doors within ~22m radius).
            if (playerPos.y < -22.0f || playerPos.y > -7.0f)
                return false;
            float dx = playerPos.x - 49.65f;
            float dz = playerPos.z - 113.45f;
            return (dx * dx + dz * dz) <= 22.0f * 22.0f;
        }

        private void TravelToEntranceHall()
        {
            TravelToEntranceHallAt(null, 0f, playInstantAudio: true);
        }

        private void TravelToEntranceHallAt(Vector3? customAnchor, float yawDeg, bool playInstantAudio)
        {
            World.CustomZoneTransitionController.SuppressNextStepDeduction();
            // Deactivate any underground cullable zones warmed during subterranean travel so Mine Joint /
            // Reservoir never remain active on the surface or leak into The Precipice via Cliff Elevator!
            DeactivateAllUndergroundCullables();
            B2WorldIsolator.SetPrecipiceOverlappingCullTriggersActive(true);
            // Ensure Entrance Hall cullable geometry & Addressables meshes are awake when returning from Underground
            var ehGo = ExpansionSceneCache.GetEntranceHall();
            Transform eh = ehGo != null ? ehGo.transform : FindSceneTransform("Entrance Hall");
            EnvironmentPart envPart = null;
            Transform cullRoot = null;
            Vector3 anchor = customAnchor ?? EntranceHallFallbackPos;

            if (eh != null)
            {
                ActivateWithParents(eh);
                cullRoot = eh.Find("_CULLABLE");
                if (cullRoot != null)
                {
                    ActivateWithParents(cullRoot);
                    envPart = TriggerEnvironmentPartLoad(cullRoot);
                }
                if (!customAnchor.HasValue)
                    anchor = eh.position + new Vector3(0f, 0f, -2.8f);
            }

            try
            {
                var mgr = AddressablesManager.Instance;
                if (mgr != null && envPart == null)
                    mgr.StartCoroutine(mgr.LoadEntranceHall());
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[OrindaMinecartPass] LoadEntranceHall note: {ex.Message}");
            }

            BeginSafeWarp(anchor, "Entrance Hall", envPart, cullRoot, hasYaw: true, yawDeg: yawDeg,
                isUndergroundDestination: false, hudRoomLabel: "Entrance Hall", hudRankLabel: "Rank 1",
                playInstantAudio: playInstantAudio);
        }

        private void TravelToSanctumTunnelNookAt(Vector3 exitAnchor, float exitYawDeg)
        {
            World.CustomZoneTransitionController.SuppressNextStepDeduction();
            B2WorldIsolator.SetPrecipiceOverlappingCullTriggersActive(true);

            var ug = ExpansionSceneCache.GetUndergroundRoot();
            Transform ugTf = ug != null ? ug.transform : null;

            Transform tunnelCull = ActivateUndergroundZone(ugTf, "Sanctum Tunnel/_CULLABLE - sanctum tunnel", "_CULLABLE - sanctum tunnel", out EnvironmentPart tunnelEnv);

            // Warm every Gear Room, Reservoir, and Basement-linked zone whose vanilla northern ON/OFF
            // hysteresis triggers sit north of this nook (Gear Room ON Box (5) at Z=126..132 activates
            // Gear Room + Rail Joint + Reservoir; Reservoir ON Box (7) at Z=98..106 activates Tomb Joint)
            // OR whose open doorways are directly visible looking south into the Gear Room (Mine Joint,
            // Foreman's Room, Ramp Joint, Basement). Remaining deeper zones (Catacombs, Well Joint,
            // Below Foundation, Candle Room, Sanctum Cavern, White Sands, Safe House) stream natively
            // via their armed Addressables CollisionTriggers and CULL GRID ON boxes as you approach.
            ActivateUndergroundZone(ugTf, "Gear Room/_CULLABLE - gear room", "_CULLABLE - gear room", out _);
            ActivateUndergroundZone(ugTf, "Reservoir/_CULLABLE - reservoir", "_CULLABLE - reservoir", out _);
            ActivateUndergroundZone(ugTf, "Rail Joint/_CULLABLE - railjoint", "_CULLABLE - railjoint", out _);
            ActivateUndergroundZone(ugTf, "Mine Joint/_CULLBLE - mine joint", "_CULLBLE - mine joint", out _);
            ActivateUndergroundZone(ugTf, "Foremans Room/CULLABLE - Foremans Room", "CULLABLE - Foremans Room", out _);
            ActivateUndergroundZone(ugTf, "Ramp Joint (Cullable)", "Ramp Joint (Cullable)", out _);
            ActivateUndergroundZone(ugTf, "Basement/_CULLABLE - basement", "_CULLABLE - basement", out _);
            ActivateUndergroundZone(ugTf, "Catacomb/_CULLABLE tomb Joint ", "_CULLABLE tomb Joint ", out _);

            // Also warm Inner Sanctum ahead so walking north past the Red Door Side Tunnel is seamless
            Transform innerCull = ActivateUndergroundZone(ugTf, "Inner Sanctum/_CULLABLE - inner sanctum", "_CULLABLE - inner sanctum", out EnvironmentPart innerEnv);

            BeginSafeWarp(exitAnchor, "Sanctum Tunnel", tunnelEnv ?? innerEnv, tunnelCull ?? innerCull,
                hasYaw: true, yawDeg: exitYawDeg,
                isUndergroundDestination: true, hudRoomLabel: "Underground", hudRankLabel: "",
                playInstantAudio: false);
        }

        private static void DeactivateAllUndergroundCullables()
        {
            try
            {
                var ug = ExpansionSceneCache.GetUndergroundRoot();
                if (ug == null) return;
                Transform uRoot = ug.transform;
                for (int i = 0; i < uRoot.childCount; i++)
                {
                    Transform zone = uRoot.GetChild(i);
                    if (zone == null) continue;
                    string zn = zone.name ?? "";
                    if (zn.IndexOf("cull", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (zone.gameObject.activeSelf)
                            zone.gameObject.SetActive(false);
                        continue;
                    }

                    for (int j = 0; j < zone.childCount; j++)
                    {
                        Transform sub = zone.GetChild(j);
                        if (sub == null) continue;
                        string sn = sub.name ?? "";
                        if (sn.IndexOf("cull", StringComparison.OrdinalIgnoreCase) >= 0 && sub.gameObject.activeSelf)
                            sub.gameObject.SetActive(false);
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[OrindaMinecartPass] DeactivateAllUndergroundCullables note: {ex.Message}");
            }
        }

        private static Transform ActivateUndergroundZone(Transform ugRoot, string relativePath, string fallbackName, out EnvironmentPart envPart)
        {
            envPart = null;
            Transform tf = ugRoot != null ? ugRoot.Find(relativePath) : null;
            if (tf == null)
                tf = FindSceneTransform(fallbackName);
            if (tf != null)
            {
                ActivateWithParents(tf);
                envPart = TriggerEnvironmentPartLoad(tf);
            }
            return tf;
        }

        private void TravelToInnerSanctum(bool playInstantAudio = true)
        {
            World.CustomZoneTransitionController.SuppressNextStepDeduction();
            B2WorldIsolator.SetPrecipiceOverlappingCullTriggersActive(true);
            // 1. Locate UNDERGROUND / Inner Sanctum / _CULLABLE - inner sanctum
            //    (NOTE: UNDERGROUND/Inner Sanctum root pivot is at (40.67, 0, 10.44), 113m away from the actual hall!)
            var sanctum = FindByHierarchy("UNDERGROUND", "Inner Sanctum")
                       ?? FindSceneTransform("Inner Sanctum");

            Transform innerCull = null;
            if (sanctum != null)
            {
                ActivateWithParents(sanctum);
                innerCull = sanctum.Find("_CULLABLE - inner sanctum")
                         ?? GameBridge.FindDeep(sanctum, "_CULLABLE - inner sanctum");
            }
            if (innerCull == null)
                innerCull = FindSceneTransform("_CULLABLE - inner sanctum");

            if (innerCull == null)
                return;

            // 2. Activate _CULLABLE - inner sanctum (which houses _COLLIDERS/Sanctum Collider) and adjacent tunnel
            ActivateWithParents(innerCull);
            var tunnelCull = FindSceneTransform("_CULLABLE - sanctum tunnel");
            if (tunnelCull != null)
            {
                ActivateWithParents(tunnelCull);
                TriggerEnvironmentPartLoad(tunnelCull);
            }

            // 3. Force-load Inner Sanctum's lazy-loaded Addressables meshes via its EnvironmentPart
            EnvironmentPart innerEnv = TriggerEnvironmentPartLoad(innerCull);

            // 4. Resolve the real stone floor landing anchor inside the vaulted 8-door hall (clear of Sigil Pillar)
            Vector3 anchor = ResolveInnerSanctumAnchor(innerCull);

            BeginSafeWarp(anchor, "Inner Sanctum", innerEnv, innerCull, hasYaw: true, yawDeg: 135f,
                isUndergroundDestination: true, hudRoomLabel: "Inner Sanctum", hudRankLabel: "Underground",
                playInstantAudio: playInstantAudio);
        }

        private void TravelToRoom46(bool playInstantAudio = true)
        {
            DeactivateAllUndergroundCullables();
            B2WorldIsolator.SetPrecipiceOverlappingCullTriggersActive(true);
            // Verified from level2: ROOMS/Antechamber/Room 46 starts inactive at (35.0, 0.0, 105.0),
            // accompanied by ROOMS/Room 46 Terrain [off]. Activate both and load any Addressables meshes.
            var room46Terrain = FindByHierarchy("ROOMS", "Room 46 Terrain") ?? FindSceneTransform("Room 46 Terrain");
            if (room46Terrain != null)
            {
                ActivateWithParents(room46Terrain);
                TriggerEnvironmentPartLoad(room46Terrain);
            }

            var room46 = FindByHierarchy("Antechamber", "Room 46")
                      ?? FindByHierarchy("ROOMS", "Room 46")
                      ?? FindSceneTransform("Room 46");

            EnvironmentPart envPart = null;
            Transform cullRoot = room46;
            Vector3 anchor = Room46FallbackPos;

            if (room46 != null)
            {
                ActivateWithParents(room46);
                var cull = room46.Find("_CULLABLE");
                if (cull != null)
                {
                    ActivateWithParents(cull);
                    cullRoot = cull;
                }
                var cols = room46.Find("_COLLIDERS");
                if (cols != null) ActivateWithParents(cols);

                envPart = TriggerEnvironmentPartLoad(room46);

                // If Room 46 has an Il2Cpp.Room component, also ensure Addressables room meshes are loaded
                try
                {
                    var roomComp = room46.GetComponent<Room>();
                    if (roomComp != null) AddressablesManager.Instance?.SetRoomMeshes(roomComp);
                }
                catch (Exception ex)
                {
                    ExpansionCore.Log.Warning($"[OrindaMinecartPass] Room 46 SetRoomMeshes note: {ex.Message}");
                }

                // 2.5m South of Room 46 center (35, 0, 105) -> open floor just inside entrance facing North
                anchor = room46.position + new Vector3(0f, 0f, -2.5f);
            }

            BeginSafeWarp(anchor, "Room 46", envPart, cullRoot, hasYaw: true, yawDeg: 0f,
                isUndergroundDestination: false, hudRoomLabel: "Room 46", hudRankLabel: "Rank 10",
                playInstantAudio: playInstantAudio);
        }

        private void TravelToPrecipiceChess(bool playInstantAudio = true)
        {
            World.CustomZoneTransitionController.SuppressNextStepDeduction();

            // Deactivate any previously-warmed underground zones (especially Mine Joint & Reservoir,
            // which physically overlap The Precipice / Chess Room) and suppress overlapping CULL GRID triggers
            // (matching vanilla ON Box - coming from elevator) before waking Candle Room & PRECiPICE.
            DeactivateAllUndergroundCullables();
            B2WorldIsolator.SetPrecipiceOverlappingCullTriggersActive(false);

            // Wake Candle Room, _CULLABLE - candle room, _STATIC/cullabe - PRECiPICE, _CULLABLE - gas joint,
            // their EnvironmentPart Addressables meshes, and align the Cliff Elevator cab at Chess level.
            B2WorldIsolator.EnsureChessLevelAwake();

            var ug = ExpansionSceneCache.GetUndergroundRoot();
            Transform candleRoom = ug != null ? ug.transform.Find("Candle Room") : null;
            Transform candleCull = candleRoom != null ? candleRoom.Find("_CULLABLE - candle room") : null;
            Transform precipice = candleCull != null ? candleCull.Find("_STATIC/cullabe - PRECiPICE") : null;

            EnvironmentPart candleEnv = null;
            EnvironmentPart precipiceEnv = null;
            if (candleCull != null)
            {
                ActivateWithParents(candleCull);
                candleEnv = TriggerEnvironmentPartLoad(candleCull);
            }
            if (precipice != null)
            {
                ActivateWithParents(precipice);
                precipiceEnv = TriggerEnvironmentPartLoad(precipice);
            }

            // Ensure Chess Room water culler is visible if present
            Transform waterTf = candleRoom != null ? candleRoom.Find("WATER") : null;
            if (waterTf != null)
            {
                ActivateWithParents(waterTf);
                var waterCuller = waterTf.GetComponent<Culler>();
                if (waterCuller != null)
                {
                    try { waterCuller.TurnOn(); } catch { }
                }
            }

            Vector3 anchor = PrecipiceChessFallbackPos;
            Transform exitAngle = precipice != null ? precipice.Find("Chess Room/_GAMEPLAY/Exit Angle") : null;
            if (exitAngle != null)
            {
                // Exit Angle is at camera/player center Y (~-14.28); shift down ~0.9m toward floor for raycast band
                anchor = new Vector3(exitAngle.position.x, exitAngle.position.y - 0.90f, exitAngle.position.z);
            }

            BeginSafeWarp(anchor, "Precipice Chess Puzzle", precipiceEnv ?? candleEnv, precipice ?? candleCull,
                hasYaw: true, yawDeg: 0f,
                isUndergroundDestination: true, hudRoomLabel: "The Precipice", hudRankLabel: "Underground",
                playInstantAudio: playInstantAudio);
        }

        private static Vector3 ResolveInnerSanctumAnchor(Transform innerCull)
        {
            if (innerCull != null)
            {
                // Compute open hall center from the 8 Sanctum Doors (all sit on floor Y = -14.08 at radius ~5m)
                var doors = innerCull.Find("_GAMEPLAY/DOORS");
                if (doors != null && doors.childCount > 0)
                {
                    Vector3 sum = Vector3.zero;
                    int count = 0;
                    for (int i = 0; i < doors.childCount; i++)
                    {
                        var d = doors.GetChild(i);
                        if (d == null) continue;
                        sum += d.position;
                        count++;
                    }
                    if (count >= 4)
                    {
                        // Doors form a SE semicircle around (49.65, -14.08, 113.45); shift slightly NW into open floor
                        // clear of Sigil Pillar at (50.16, -14.12, 112.82).
                        Vector3 avg = sum / count;
                        return new Vector3(avg.x - 3.3f, avg.y, avg.z + 2.7f);
                    }
                }

                var roomMesh = innerCull.Find("_STATIC/Room");
                if (roomMesh != null)
                    return new Vector3(roomMesh.position.x - 1.4f, roomMesh.position.y + 1.0f, roomMesh.position.z + 1.0f);
            }
            return InnerSanctumFallbackPos;
        }

        private static EnvironmentPart TriggerEnvironmentPartLoad(Transform root)
        {
            if (root == null) return null;
            try
            {
                var envPart = root.GetComponent<EnvironmentPart>() ?? root.GetComponentInChildren<EnvironmentPart>(true);
                if (envPart == null) return null;

                if (!envPart.IsSet && !envPart.IsLoading)
                {
                    var mgr = AddressablesManager.Instance;
                    if (mgr != null) mgr.SetEnvironmentMeshes(envPart);
                    else envPart.SetEnvironmentMeshes();
                    ExpansionCore.DebugInfo($"[OrindaMinecartPass] Triggered Addressables EnvironmentPart load on '{root.name}'.");
                }
                return envPart;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[OrindaMinecartPass] EnvironmentPart load on '{root.name}' threw: {ex.Message}");
                return null;
            }
        }

        private void TravelToOrindianStation()
        {
            World.CustomZoneTransitionController.SuppressNextStepDeduction();
            if (!ExpansionSaveState.Current.OrindianCastleUnlocked)
                return;

            var player = FindPlayer();
            Vector3 returnPos = player != null ? player.transform.position : EntranceHallFallbackPos;
            World.ExpansionAudioService.PlayOneShot2D("Basement Puller A", 0.62f, 1.0f, World.MixerBus.Gameplay);
            World.ExpansionAudioService.PlayOneShot2D("UnderGear 2", 0.55f, 1.0f, World.MixerBus.BackgroundFx);
            OrindianCastleGrid.RequestTravelToB2(returnPos);
        }

        /// <summary>
        /// Safely freezes player gravity while waiting (if needed) for Addressables meshes & floor colliders
        /// to become ready, then snaps the player onto verified solid ground before re-enabling movement.
        /// </summary>
        private void BeginSafeWarp(
            Vector3 anchorPos,
            string destinationName,
            EnvironmentPart envPart,
            Transform cullRoot,
            bool hasYaw,
            float yawDeg,
            bool isUndergroundDestination = false,
            string hudRoomLabel = null,
            string hudRankLabel = null,
            bool playInstantAudio = true)
        {
            CancelPendingWarp();
            NativeBlueprintUi.CloseVanillaBlueprintMenu();
            if (playInstantAudio)
            {
                World.ExpansionAudioService.PlayOneShot2D("Basement Puller A", 0.58f, 1.0f, World.MixerBus.Gameplay);
                World.ExpansionAudioService.PlayOneShot2D("UnderGear 2", 0.50f, 1.0f, World.MixerBus.BackgroundFx);
            }

            // If teleporting out of any isolated zone (Reddington, Orindian Ruins, etc.),
            // transition cleanly back to Mount Holly Manor via WorldZoneService BEFORE resolving target floor!
            if (BluePrinceFramework.World.WorldZoneService.IsInIsolatedZone)
            {
                BluePrinceFramework.World.WorldZoneService.ReturnToBaseZone(
                    reason: $"MinecartPass:{destinationName}",
                    isExternalExit: true);
            }

            var player = FindPlayer();
            if (player == null)
                return;

            // Mirror vanilla underground choke-point state when warping directly into Inner Sanctum
            // (GridState.ALL_OFF + DisableRoomColliders + /TERRAIN Culler off + FirstPersonController.EnableYCheck = false)
            // so FirstPersonController.RoomVerticalCheck() cannot snap the player up to Antechamber/Rank 9
            // when walking underneath C9/D9/E9 inside the Sanctum Sigil Chambers!
            if (isUndergroundDestination)
                ApplyUndergroundWorldState(player);
            else
                RestoreSurfaceWorldState(player);

            if (cullRoot != null) ActivateWithParents(cullRoot);
            Physics.SyncTransforms();

            bool meshesReady = envPart == null || envPart.IsSet;
            bool floorReady = TryResolveSolidFloor(anchorPos, out Vector3 safeLanding);

            if (meshesReady && floorReady)
            {
                WarpPlayerImmediately(player, safeLanding, destinationName, hasYaw, yawDeg);
                if (isUndergroundDestination)
                    ApplyUndergroundWorldState(player);
                ApplyHudLabelIfSet(hudRoomLabel, hudRankLabel);
                return;
            }

            // Hold player safely suspended until Addressables finishes streaming & floor collider responds
            _frozenCc = player.GetComponent<CharacterController>();
            _frozenFpc = player.GetComponent<FirstPersonController>();
            _frozenFpcWasEnabled = _frozenFpc != null && _frozenFpc.enabled;
            if (_frozenFpc != null && _frozenFpcWasEnabled) _frozenFpc.enabled = false;
            if (_frozenCc != null) _frozenCc.enabled = false;

            // Move player near anchor immediately (with gravity disabled) so proximity triggers also engage
            player.transform.position = anchorPos + Vector3.up * 1.4f;
            if (hasYaw) player.transform.rotation = Quaternion.Euler(0f, yawDeg, 0f);
            Physics.SyncTransforms();

            _pendingAnchor = anchorPos;
            _pendingDestination = destinationName;
            _pendingEnvPart = envPart;
            _pendingCullRoot = cullRoot;
            _pendingHasYaw = hasYaw;
            _pendingYaw = yawDeg;
            _pendingIsUnderground = isUndergroundDestination;
            _pendingHudRoomLabel = hudRoomLabel;
            _pendingHudRankLabel = hudRankLabel;
            _pendingDeadline = Time.unscaledTime + 3.0f;
            _warpPending = true;
            ExpansionCore.DebugInfo($"[OrindaMinecartPass] Waiting for '{destinationName}' Addressables/colliders before releasing player...");
        }

        private void TickPendingWarp()
        {
            var player = FindPlayer();
            if (player == null)
            {
                CancelPendingWarp();
                return;
            }

            if (_pendingCullRoot != null && !_pendingCullRoot.gameObject.activeInHierarchy)
                ActivateWithParents(_pendingCullRoot);

            Physics.SyncTransforms();

            bool meshesReady = _pendingEnvPart == null || _pendingEnvPart.IsSet || !_pendingEnvPart.IsLoading;
            bool floorReady = TryResolveSolidFloor(_pendingAnchor, out Vector3 safeLanding);
            bool timedOut = Time.unscaledTime >= _pendingDeadline;

            if (!((meshesReady && floorReady) || timedOut))
                return;

            Vector3 finalPos = floorReady ? safeLanding : (_pendingAnchor + Vector3.up * 1.35f);
            string dest = _pendingDestination;
            bool hasYaw = _pendingHasYaw;
            float yaw = _pendingYaw;
            bool isUnderground = _pendingIsUnderground;
            string hudRoom = _pendingHudRoomLabel;
            string hudRank = _pendingHudRankLabel;

            if (isUnderground)
                ApplyUndergroundWorldState(player);

            player.transform.position = finalPos;
            if (hasYaw)
            {
                player.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
                SyncMouseLook(player, _frozenFpc);
            }
            Physics.SyncTransforms();

            ReleaseFrozenPlayer();
            if (isUnderground)
                ApplyUndergroundWorldState(player);
            _warpPending = false;
            _pendingEnvPart = null;
            _pendingCullRoot = null;
            _pendingHudRoomLabel = null;
            _pendingHudRankLabel = null;

            ApplyHudLabelIfSet(hudRoom, hudRank);
            ExpansionCore.DebugInfo($"[OrindaMinecartPass] Completed deferred warp to '{dest}' at {finalPos} (floorHit={floorReady}, timedOut={timedOut}).");
        }

        private void CancelPendingWarp()
        {
            if (_warpPending) ReleaseFrozenPlayer();
            _warpPending = false;
            _pendingEnvPart = null;
            _pendingCullRoot = null;
            _pendingHudRoomLabel = null;
            _pendingHudRankLabel = null;
        }

        private void ReleaseFrozenPlayer()
        {
            if (_frozenCc != null) _frozenCc.enabled = true;
            if (_frozenFpc != null && _frozenFpcWasEnabled) _frozenFpc.enabled = true;
            _frozenCc = null;
            _frozenFpc = null;
            _frozenFpcWasEnabled = false;
        }

        private static void WarpPlayerImmediately(GameObject player, Vector3 targetPos, string destinationName, bool hasYaw, float yawDeg)
        {
            var cc = player.GetComponent<CharacterController>();
            var fpc = player.GetComponent<FirstPersonController>();
            bool fpcWasEnabled = fpc != null && fpc.enabled;

            try
            {
                if (fpc != null && fpcWasEnabled) fpc.enabled = false;
                if (cc != null) cc.enabled = false;

                player.transform.position = targetPos;
                if (hasYaw)
                {
                    player.transform.rotation = Quaternion.Euler(0f, yawDeg, 0f);
                    SyncMouseLook(player, fpc);
                }
                Physics.SyncTransforms();
            }
            finally
            {
                if (cc != null) cc.enabled = true;
                if (fpc != null && fpcWasEnabled) fpc.enabled = true;
            }

            ExpansionCore.DebugInfo($"[OrindaMinecartPass] Warped player to '{destinationName}' at {targetPos}.");
        }

        private void ApplyUndergroundWorldState(GameObject player)
        {
            try
            {
                var gm = GridManager.Instance;
                if (gm != null)
                {
                    // Mark player as outside the Manor grid BEFORE switching to GridState.ALL_OFF.
                    // Otherwise GridManager stops ticking while IsPlayerOutside is still false, so
                    // every underground Addressables CollisionTrigger (_onlyForOutside = true:
                    // Trigger Basement, Trigger Inner Sanctum, Trigger Gear Room, Trigger Sanctum Cavern, etc.)
                    // refuses to fire and leaves Basement / Inner Sanctum / Gear Room unstreamed!
                    gm.IsPlayerOutside = true;
                    gm._wasPlayerOutside = true;
                    gm.CurrentState = GridState.ALL_OFF;
                    try { gm.DisableRoomColliders(); } catch { }
                }

                try
                {
                    // Notify all CollisionTriggers that isPlayerInside = false (player is outside the Manor)
                    CollisionTrigger.EnvironmentChangeAction?.Invoke(false);
                }
                catch (Exception ex)
                {
                    ExpansionCore.Log.Warning($"[OrindaMinecartPass] CollisionTrigger.EnvironmentChangeAction(false) note: {ex.Message}");
                }

                var terrainGo = ExpansionSceneCache.GetTerrainRoot();
                if (terrainGo != null)
                {
                    var terrainCuller = terrainGo.GetComponent<Culler>();
                    if (terrainCuller != null)
                    {
                        terrainCuller.CullingType = CullingState.Forced_off;
                        try { terrainCuller.TurnOff(); } catch { }
                    }
                }

                if (player != null)
                {
                    var fpc = player.GetComponent<FirstPersonController>();
                    if (fpc != null) fpc.EnableYCheck = false;
                }

                _undergroundStateApplied = true;
                _nextSurfaceCheckAt = Time.unscaledTime + 1.0f;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[OrindaMinecartPass] ApplyUndergroundWorldState note: {ex.Message}");
            }
        }

        private void RestoreSurfaceWorldState(GameObject player)
        {
            RestoreSurfaceWorldStateStatic(player);
            _undergroundStateApplied = false;
        }

        private static void RestoreSurfaceWorldStateStatic(GameObject player)
            => BluePrinceFramework.Player.PlayerControlService.EnsureSurfaceWorldReady(player);

        private static void SyncMouseLook(GameObject player, FirstPersonController fpc)
            => BluePrinceFramework.Player.PlayerControlService.SyncMouseLook(player, fpc);

        private static void ApplyHudLabelIfSet(string roomLabel, string rankLabel)
        {
            if (!string.IsNullOrEmpty(roomLabel))
                World.CustomZoneTransitionController.ApplyExternalVanillaHudLabel(roomLabel, rankLabel ?? "");
        }

        private static bool TryResolveSolidFloor(Vector3 anchorPos, out Vector3 safeLanding)
            => BluePrinceFramework.Player.PlayerControlService.TryResolveSolidFloor(anchorPos, out safeLanding);

        private static GameObject FindPlayer() => ExpansionSceneCache.GetPlayerObject();

        private static Transform FindSceneTransform(string exactName)
        {
            return GameBridge.Find<Transform>(t => string.Equals(t.name, exactName, StringComparison.OrdinalIgnoreCase));
        }

        private static Transform FindByHierarchy(string parentName, string childName)
        {
            var parent = FindSceneTransform(parentName);
            if (parent == null) return null;
            return GameBridge.FindDeep(parent, childName);
        }

        private static void ActivateWithParents(Transform t)
        {
            if (t == null) return;
            for (var p = t; p != null; p = p.parent)
            {
                if (!p.gameObject.activeSelf)
                    p.gameObject.SetActive(true);
            }
        }
    }
}
