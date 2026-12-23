using System;
using System.Collections.Generic;
using BluePrinceFramework.Hosting;
using BluePrinceFramework.Scene;
using Il2Cpp;
using UnityEngine;

namespace BluePrinceFramework.World
{
    /// <summary>Canonical zone IDs managed by <see cref="WorldZoneService"/>.</summary>
    public static class WorldZoneIds
    {
        public const string MountHollyManor = "mount_holly_manor";
        public const string Reddington = "reddington";
        public const string OrindianRuins = "orindian_ruins";
    }

    /// <summary>Metadata passed to <see cref="IWorldZone.OnExitZone"/> and <see cref="IWorldZone.OnEnterZone"/>.</summary>
    public readonly struct WorldZoneTransitionContext
    {
        public string FromZoneId { get; }
        public string ToZoneId { get; }
        public string Reason { get; }
        public bool EnsureChessLevelReady { get; }
        public bool IsExternalExit { get; }

        public WorldZoneTransitionContext(
            string fromZoneId,
            string toZoneId,
            string reason,
            bool ensureChessLevelReady = false,
            bool isExternalExit = false)
        {
            FromZoneId = fromZoneId ?? "";
            ToZoneId = toZoneId ?? "";
            Reason = reason ?? "";
            EnsureChessLevelReady = ensureChessLevelReady;
            IsExternalExit = isExternalExit;
        }
    }

    /// <summary>
    /// Contract for a mutually-exclusive playable world zone (e.g. base-game Mount Holly Manor,
    /// Village of Reddington, B2 Orindian Ruins) coordinated by <see cref="WorldZoneService"/>.
    /// </summary>
    public interface IWorldZone
    {
        string Id { get; }
        bool IsBaseZone { get; }

        /// <summary>
        /// When true (e.g. during an active car drive-out or elevator ascent sequence),
        /// <see cref="WorldZoneService"/> pauses spatial out-of-bounds watchdog checks.
        /// </summary>
        bool IsTransitionSuppressed { get; }

        /// <summary>Returns true if <paramref name="worldPos"/> lies within this zone's playable envelope.</summary>
        bool ContainsPosition(Vector3 worldPos);

        /// <summary>Activates this zone's scene root, atmosphere, lighting, and audio.</summary>
        void OnEnterZone(WorldZoneTransitionContext ctx);

        /// <summary>Deactivates this zone's scene root, lights, audio, and restores any global render overrides.</summary>
        void OnExitZone(WorldZoneTransitionContext ctx);

        /// <summary>Resets per-day runtime state on new day start or scene unload.</summary>
        void OnResetForNewDay();
    }

    /// <summary>
    /// Centralized world-zone lifecycle, isolation, transition, and spatial watchdog service
    /// for Blue Prince mods (Priority -100, registered in <see cref="FrameworkMod"/>).
    /// Owns transitions between the base-game <see cref="MountHollyManorZone"/> and any registered
    /// isolated expansion zones (e.g. Reddington, Orindian Ruins), guaranteeing that leaving an
    /// isolated zone via any path (car, elevator, Paraglider, Minecart Pass, Debug Menu, or teleport)
    /// cleanly deactivates its geometry, lights, audio, and render overrides.
    /// </summary>
    public sealed class WorldZoneService : IModModule, IDayLifecycle, ITickable
    {
        public static readonly WorldZoneService Instance = new WorldZoneService();

        private readonly List<IWorldZone> _zones = new List<IWorldZone>(6);
        private IWorldZone _activeZone;
        private bool _transitioning;

        public string Id => "bp.framework.world_zone_service";
        public ModuleStage Stage => ModuleStage.CoreInfrastructure;
        public int OrderInStage => 15;

        public static IWorldZone ActiveZone => Instance._activeZone;
        public static string ActiveZoneId => Instance._activeZone != null ? Instance._activeZone.Id : WorldZoneIds.MountHollyManor;
        public static bool IsInBaseZone => Instance._activeZone == null || Instance._activeZone.IsBaseZone;
        public static bool IsInIsolatedZone => !IsInBaseZone;

        public static event Action<WorldZoneTransitionContext> ZoneChanged;

        private WorldZoneService()
        {
            RegisterZoneInternal(MountHollyManorZone.Instance);
            _activeZone = MountHollyManorZone.Instance;
        }

        public void Initialize(IModContext ctx) { }

        public void OnDayStarted(int dayNumber)
        {
            ResetAllZones();
        }

        public void OnSceneExited()
        {
            ResetAllZones();
        }

        private void ResetAllZones()
        {
            _transitioning = false;
            for (int i = 0; i < _zones.Count; i++)
            {
                try { _zones[i].OnResetForNewDay(); }
                catch (Exception ex)
                {
                    FrameworkCore.LogWarning($"[WorldZoneService] OnResetForNewDay('{_zones[i].Id}') error: {ex.Message}");
                }
            }
            _activeZone = FindZone(WorldZoneIds.MountHollyManor) ?? MountHollyManorZone.Instance;
        }

        /// <summary>Registers (or replaces by ID) a playable world zone.</summary>
        public static void RegisterZone(IWorldZone zone)
        {
            Instance.RegisterZoneInternal(zone);
        }

        private void RegisterZoneInternal(IWorldZone zone)
        {
            if (zone == null || string.IsNullOrWhiteSpace(zone.Id)) return;
            for (int i = _zones.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_zones[i].Id, zone.Id, StringComparison.OrdinalIgnoreCase))
                    _zones.RemoveAt(i);
            }
            _zones.Add(zone);
        }

        public static bool IsZoneActive(string zoneId)
        {
            if (string.IsNullOrEmpty(zoneId)) return false;
            return string.Equals(ActiveZoneId, zoneId, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Transitions cleanly from the currently active zone to <paramref name="targetZoneId"/>.
        /// Supports all zone pairs: Base ↔ Isolated and Isolated A ↔ Isolated B (keeping the base
        /// world isolated without flashing vanilla terrain/rooms during direct Isolated ↔ Isolated jumps).
        /// </summary>
        public static bool TransitionTo(
            string targetZoneId,
            string reason = null,
            bool ensureChessLevelReady = false,
            bool isExternalExit = false)
        {
            return Instance.TransitionToInternal(targetZoneId, reason, ensureChessLevelReady, isExternalExit);
        }

        /// <summary>
        /// Transitions from any active isolated zone back to <see cref="WorldZoneIds.MountHollyManor"/>.
        /// No-op if already in the base zone (still verifies the base zone is not stuck isolated).
        /// </summary>
        public static bool ReturnToBaseZone(
            string reason = null,
            bool ensureChessLevelReady = false,
            bool isExternalExit = false)
        {
            if (IsInBaseZone)
            {
                if (MountHollyManorZone.Instance.IsIsolated)
                {
                    var recoverCtx = new WorldZoneTransitionContext(
                        WorldZoneIds.MountHollyManor,
                        WorldZoneIds.MountHollyManor,
                        reason ?? "RecoverBaseIsolation",
                        ensureChessLevelReady,
                        isExternalExit);
                    MountHollyManorZone.Instance.OnEnterZone(recoverCtx);
                }
                return false;
            }
            return Instance.TransitionToInternal(WorldZoneIds.MountHollyManor, reason, ensureChessLevelReady, isExternalExit);
        }

        private bool TransitionToInternal(
            string targetZoneId,
            string reason,
            bool ensureChessLevelReady,
            bool isExternalExit)
        {
            if (_transitioning || string.IsNullOrWhiteSpace(targetZoneId))
                return false;

            var toZone = FindZone(targetZoneId);
            if (toZone == null)
            {
                FrameworkCore.LogWarning($"[WorldZoneService] Unknown target zone '{targetZoneId}' (reason={reason}).");
                return false;
            }

            var fromZone = _activeZone ?? MountHollyManorZone.Instance;
            if (string.Equals(fromZone.Id, toZone.Id, StringComparison.OrdinalIgnoreCase))
                return false;

            var ctx = new WorldZoneTransitionContext(
                fromZone.Id,
                toZone.Id,
                reason ?? "Transition",
                ensureChessLevelReady,
                isExternalExit);

            _transitioning = true;
            try
            {
                // 1. Exit the outgoing zone (for Base -> Isolated, this snapshots & isolates Mt. Holly;
                //    for Isolated -> Base or Isolated A -> Isolated B, this deactivates the outgoing zone).
                try
                {
                    fromZone.OnExitZone(ctx);
                }
                catch (Exception ex)
                {
                    FrameworkCore.LogError($"[WorldZoneService] OnExitZone('{fromZone.Id}') failed: {ex}");
                }

                // 2. If entering an isolated zone when the base zone was somehow not yet isolated, enforce it.
                if (!toZone.IsBaseZone && !MountHollyManorZone.Instance.IsIsolated)
                {
                    try { MountHollyManorZone.Instance.OnExitZone(ctx); }
                    catch (Exception ex)
                    {
                        FrameworkCore.LogError($"[WorldZoneService] MountHollyManorZone isolation guard failed: {ex}");
                    }
                }

                _activeZone = toZone;

                // 3. Enter the destination zone (for Isolated -> Base, this restores the vanilla Mt. Holly snapshot;
                //    for * -> Isolated, this activates the target zone's root, atmosphere, lighting & audio).
                try
                {
                    toZone.OnEnterZone(ctx);
                }
                catch (Exception ex)
                {
                    FrameworkCore.LogError($"[WorldZoneService] OnEnterZone('{toZone.Id}') failed: {ex}");
                }

                FrameworkCore.DebugInfo(
                    $"[WorldZoneService] Transition '{ctx.FromZoneId}' -> '{ctx.ToZoneId}' " +
                    $"(reason={ctx.Reason}, external={ctx.IsExternalExit}, chessReady={ctx.EnsureChessLevelReady}).");

                try { ZoneChanged?.Invoke(ctx); }
                catch (Exception ex)
                {
                    FrameworkCore.LogWarning($"[WorldZoneService] ZoneChanged subscriber error: {ex.Message}");
                }

                return true;
            }
            finally
            {
                _transitioning = false;
            }
        }

        /// <summary>
        /// Cleanly exits any active isolated zone right before an in-place QuickLoad so the spatial watchdog
        /// never clobbers QuickLoad's restored Mount Holly Manor state.
        /// </summary>
        public static void PrepareForQuickLoad()
        {
            if (IsInIsolatedZone || MountHollyManorZone.Instance.IsIsolated)
                ReturnToBaseZone(reason: "BeforeQuickLoad", ensureChessLevelReady: false, isExternalExit: true);
        }

        /// <summary>
        /// Temporarily lifts Mount Holly Manor isolation (without deactivating the active isolated zone or
        /// moving the player) right before QuickSave captures WorldStreaming/HierarchyDiffs/Layout, so the
        /// QuickSave records the true Manor cullers, lights, GridState, and room colliders instead of ALL_OFF.
        /// Pair with <see cref="RestoreManorIsolationAfterQuickSave"/> in OnAfterQuickSave.
        /// </summary>
        public static bool TemporaryLiftManorIsolationForQuickSave()
        {
            if (!IsInIsolatedZone || !MountHollyManorZone.Instance.IsIsolated)
                return false;

            MountHollyManorZone.Instance.ExitIsolation(skipPrecipiceConflictingZones: false);
            return true;
        }

        /// <summary>
        /// Re-applies Mount Holly Manor isolation right after QuickSave finishes (same frame) and lets
        /// the active isolated zone re-assert its atmosphere/camera overrides.
        /// </summary>
        public static void RestoreManorIsolationAfterQuickSave()
        {
            if (!IsInIsolatedZone) return;
            if (!MountHollyManorZone.Instance.IsIsolated)
                MountHollyManorZone.Instance.EnterIsolation();
        }

        public void OnUpdate(float unscaledDeltaTime)
        {
            // Zero overhead while in the base Mount Holly Manor zone or during QuickLoad!
            if (_transitioning || IsInBaseZone || GridManager.Instance == null || Persistence.QuickSaveRuntimeGate.IsQuickLoadActive)
                return;

            var active = _activeZone;
            if (active == null || active.IsTransitionSuppressed)
                return;

            var playerTf = GameSceneCache.GetPlayerTransform();
            if (playerTf == null) return;

            Vector3 pos = playerTf.position;
            if (active.ContainsPosition(pos))
                return;

            // Player left the active isolated zone externally (e.g. teleport, safety net, MCP):
            // check if they landed directly inside another registered isolated zone, otherwise return to base zone.
            string targetId = WorldZoneIds.MountHollyManor;
            for (int i = 0; i < _zones.Count; i++)
            {
                var z = _zones[i];
                if (z == null || z.IsBaseZone || z == active) continue;
                try
                {
                    if (z.ContainsPosition(pos))
                    {
                        targetId = z.Id;
                        break;
                    }
                }
                catch { }
            }

            FrameworkCore.DebugInfo(
                $"[WorldZoneService] Spatial watchdog: player left '{active.Id}' (pos={pos}) -> transitioning to '{targetId}'.");
            TransitionToInternal(targetId, reason: "SpatialWatchdog", ensureChessLevelReady: false, isExternalExit: true);
        }

        private IWorldZone FindZone(string zoneId)
        {
            for (int i = 0; i < _zones.Count; i++)
            {
                if (string.Equals(_zones[i].Id, zoneId, StringComparison.OrdinalIgnoreCase))
                    return _zones[i];
            }
            return null;
        }
    }
}
