using System;
using System.Collections.Generic;
using BluePrinceFramework.Hosting;
using BluePrinceFramework.Scene;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace BluePrinceFramework.Player
{
    /// <summary>
    /// Registered custom-zone safety boundary watched by <see cref="VoidSafetyNet"/>.
    /// </summary>
    public sealed class VoidSafetyZone
    {
        public string Id { get; init; }
        /// <summary>Minimum valid player Y inside this zone; falling below triggers automatic safe-spot recovery.</summary>
        public float MinValidY { get; init; }
        /// <summary>Returns true when the player is currently inside (or falling beneath) this custom zone.</summary>
        public Func<Vector3, bool> IsPlayerInZone { get; init; }
        /// <summary>Optional fallback recovery point if no grounded safe position was recorded yet.</summary>
        public Vector3 FallbackSpawn { get; init; }
        /// <summary>
        /// When true (recommended for surface AABB zones stacked over vanilla underground spaces),
        /// only triggers a zone breach if the player's last grounded safe position was above
        /// <see cref="MinValidY"/> + 0.5m, preventing underground players from ever being pulled up
        /// to this zone's <see cref="FallbackSpawn"/>.
        /// </summary>
        public bool RequireSafeAnchorAboveMinY { get; init; }
        /// <summary>
        /// When true, recovering back into this zone (to its safe anchor or <see cref="FallbackSpawn"/>)
        /// intentionally targets the Mount Holly surface world and passes <c>ensureSurfaceReady: true</c>
        /// to <see cref="PlayerControlService.TeleportImmediate"/>. Keep false for isolated or underground zones.
        /// </summary>
        public bool EnsureSurfaceReadyOnRecovery { get; init; }
    }

    /// <summary>
    /// Lightweight runtime anti-void safety net for Blue Prince custom zones and global abyss falls.
    /// Tracks the player's last verified grounded position (using zero-alloc RaycastNonAlloc every 0.25s)
    /// and seamlessly recovers the player instead of softlocking their run if they slip through a collider crack,
    /// while logging the exact breach coordinate for immediate debugging.
    /// </summary>
    public sealed class VoidSafetyNet : IModModule, IDayLifecycle, ISlowTickable
    {
        public static readonly VoidSafetyNet Instance = new VoidSafetyNet();

        private const float GlobalAbyssMinY = -90.0f;

        private readonly List<VoidSafetyZone> _zones = new List<VoidSafetyZone>(8);
        private Il2CppStructArray<RaycastHit> _floorHits;

        private bool _hasSafePos;
        private Vector3 _lastSafePos;
        private string _lastSafeZoneId = "Manor";
        private bool _lastSafeEnsureSurfaceReady;
        private int _recoveryCount;
        private float _lastRecoveryTime = -10f;
        private string _lastRecoveryLog = "";

        public string Id => "bp.framework.void_safety_net";
        public ModuleStage Stage => ModuleStage.CoreInfrastructure;
        public int OrderInStage => 25;
        public float IntervalSeconds => 0.25f;

        public static bool Enabled { get; set; } = true;
        public static int RecoveryCount => Instance._recoveryCount;
        public static int RegisteredZoneCount => Instance._zones.Count;

        private VoidSafetyNet() { }

        public void Initialize(IModContext ctx) { }

        public void OnDayStarted(int dayNumber)
        {
            _hasSafePos = false;
            _lastSafeZoneId = "Manor";
            _lastSafeEnsureSurfaceReady = false;
            _lastRecoveryTime = -10f;
        }

        public void OnSceneExited()
        {
            _hasSafePos = false;
            _lastSafeEnsureSurfaceReady = false;
        }

        public static void RegisterZone(VoidSafetyZone zone)
        {
            if (zone == null || string.IsNullOrWhiteSpace(zone.Id) || zone.IsPlayerInZone == null)
                return;

            var list = Instance._zones;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (string.Equals(list[i].Id, zone.Id, StringComparison.OrdinalIgnoreCase))
                    list.RemoveAt(i);
            }
            list.Add(zone);
        }

        public static void RecordSafePosition(Vector3 worldPos, string zoneId = null, bool ensureSurfaceReady = false)
        {
            Instance._lastSafePos = worldPos;
            Instance._hasSafePos = true;
            Instance._lastSafeEnsureSurfaceReady = ensureSurfaceReady;
            if (!string.IsNullOrEmpty(zoneId))
                Instance._lastSafeZoneId = zoneId;
        }

#if DEBUG
        public static string DebugGetStatus()
        {
            var inst = Instance;
            return $"enabled={Enabled};zones={inst._zones.Count};hasSafe={inst._hasSafePos};" +
                   $"lastSafe=({inst._lastSafePos.x:F2},{inst._lastSafePos.y:F2},{inst._lastSafePos.z:F2});" +
                   $"safeZone={inst._lastSafeZoneId};recoveries={inst._recoveryCount};lastRecovery={inst._lastRecoveryLog}";
        }
#endif

        public void OnSlowTick()
        {
            if (!Enabled || GridManager.Instance == null) return;
            if (SafeTeleportService.IsTeleportInProgress || PlayerControlService.HasMovementLock) return;

            var playerTf = GameSceneCache.GetPlayerTransform();
            var cc = GameSceneCache.GetPlayerController();
            var fpc = GameSceneCache.GetFirstPersonController();
            if (playerTf == null || cc == null || !cc.enabled || (fpc != null && !fpc.enabled))
                return;

            Vector3 pos = playerTf.position;

            // Identify active custom zone (if any)
            VoidSafetyZone activeZone = null;
            for (int i = 0; i < _zones.Count; i++)
            {
                try
                {
                    if (_zones[i].IsPlayerInZone(pos))
                    {
                        activeZone = _zones[i];
                        break;
                    }
                }
                catch { }
            }

            // Check for void breach inside an active custom zone or global abyss
            bool zoneBreach = activeZone != null && pos.y < activeZone.MinValidY;
            bool abyssBreach = pos.y < GlobalAbyssMinY;
            if (zoneBreach && activeZone.RequireSafeAnchorAboveMinY &&
                (!_hasSafePos || _lastSafePos.y < activeZone.MinValidY + 0.5f))
            {
                // Player came from below this surface zone (e.g. vanilla underground), not by falling out of it.
                zoneBreach = false;
            }
            if (zoneBreach && (cc.isGrounded || HasSolidFloorBeneath(pos, playerTf)))
            {
                // Player is standing on a real walkable surface (e.g. a vanilla underground tunnel
                // passing beneath a surface custom zone), not falling into the void.
                zoneBreach = false;
            }
            if ((zoneBreach || abyssBreach) && Time.unscaledTime - _lastRecoveryTime >= 1.5f)
            {
                _lastRecoveryTime = Time.unscaledTime;
                _recoveryCount++;

                string breachZone = activeZone != null ? activeZone.Id : "GlobalAbyss";
                Vector3 recoverPos;
                bool ensureSurfaceReady;
                if (_hasSafePos && (activeZone == null || _lastSafePos.y >= activeZone.MinValidY + 0.5f))
                {
                    recoverPos = _lastSafePos + Vector3.up * 0.25f;
                    ensureSurfaceReady = activeZone != null
                        ? activeZone.EnsureSurfaceReadyOnRecovery
                        : _lastSafeEnsureSurfaceReady;
                }
                else if (activeZone != null && activeZone.FallbackSpawn != Vector3.zero)
                {
                    recoverPos = activeZone.FallbackSpawn;
                    ensureSurfaceReady = activeZone.EnsureSurfaceReadyOnRecovery;
                }
                else
                {
                    recoverPos = new Vector3(35.0f, 1.2f, 15.0f); // Entrance Hall safe fallback
                    ensureSurfaceReady = true;
                }

                _lastRecoveryLog = $"{breachZone}@({pos.x:F1},{pos.y:F1},{pos.z:F1})->({recoverPos.x:F1},{recoverPos.y:F1},{recoverPos.z:F1})";
                FrameworkCore.LogError(
                    $"[VoidSafetyNet] Caught fall-through in '{breachZone}' at ({pos.x:F2}, {pos.y:F2}, {pos.z:F2})! " +
                    $"Recovering player to safe anchor ({recoverPos.x:F2}, {recoverPos.y:F2}, {recoverPos.z:F2}) (ensureSurfaceReady={ensureSurfaceReady}).");

                PlayerControlService.TeleportImmediate(
                    recoverPos,
                    ensureSurfaceReady: ensureSurfaceReady,
                    setFacingYaw: false,
                    resolveSolidFloor: true,
                    toggleFpc: false,
                    zeroMoveDir: true);
                return;
            }

            // Sample safe grounded footing
            if (cc.isGrounded && HasSolidFloorBeneath(pos, playerTf))
            {
                if (activeZone == null || pos.y >= activeZone.MinValidY + 0.5f)
                {
                    _lastSafePos = pos;
                    _hasSafePos = true;
                    _lastSafeZoneId = activeZone != null ? activeZone.Id : "Manor";
                    _lastSafeEnsureSurfaceReady = activeZone != null && activeZone.EnsureSurfaceReadyOnRecovery;
                }
            }
        }

        private bool HasSolidFloorBeneath(Vector3 pos, Transform playerTf)
        {
            if (_floorHits == null)
                _floorHits = new Il2CppStructArray<RaycastHit>(8);

            var ray = new Ray(pos + Vector3.up * 0.3f, Vector3.down);
            int count = Physics.RaycastNonAlloc(ray, _floorHits, 2.4f, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                var col = _floorHits[i].collider;
                if (col == null || col.isTrigger) continue;
                if (col.transform == playerTf || col.transform.IsChildOf(playerTf)) continue;
                return true;
            }
            return false;
        }
    }
}
