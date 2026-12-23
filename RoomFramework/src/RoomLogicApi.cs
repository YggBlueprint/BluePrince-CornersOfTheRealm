using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace BluePrinceRooms
{
    public class RoomContext
    {
        public CustomRoom Room { get; internal set; }
        public Transform Instance { get; internal set; }
        public IReadOnlyDictionary<string, string> Args { get; internal set; } = new Dictionary<string, string>();
    }

    public sealed class PartContext : RoomContext
    {
        public Transform Part { get; internal set; }
        public Transform Collider { get; internal set; }
        public PartSpec Spec { get; internal set; }
    }

    public sealed class DraftContext : RoomContext
    {
        public int Copies { get; internal set; }
        public int Day { get; internal set; }
    }

    /// <summary>
    /// Public C# API for expansion mods and agent-written room logic handlers.
    /// Register effects, conditions, part behaviors, draft rules, and unlock conditions during OnInitializeMelon().
    /// </summary>
    public static class RoomLogicApi
    {
        private static readonly Dictionary<string, Action<RoomContext>> Effects = new Dictionary<string, Action<RoomContext>>();
        private static readonly Dictionary<string, Func<RoomContext, bool>> Conditions = new Dictionary<string, Func<RoomContext, bool>>();
        private static readonly Dictionary<string, Action<PartContext>> Behaviors = new Dictionary<string, Action<PartContext>>();
        private static readonly Dictionary<string, Func<DraftContext, int>> DraftRules = new Dictionary<string, Func<DraftContext, int>>();
        private static readonly Dictionary<string, Func<RoomContext, bool>> UnlockRules = new Dictionary<string, Func<RoomContext, bool>>();

        public static event Action<RoomContext> RoomPlaced;
        public static event Action<RoomContext, bool> RoomEntered;
        public static event Action<RoomContext> RoomLeft;
        public static event Action Update;

        public static void RegisterEffect(string id, Action<RoomContext> handler) => Effects[id] = handler;
        public static void RegisterCondition(string id, Func<RoomContext, bool> predicate) => Conditions[id] = predicate;
        public static void RegisterPartBehavior(string id, Action<PartContext> attach) => Behaviors[id] = attach;
        public static void RegisterDraftRule(string id, Func<DraftContext, int> copiesFn) => DraftRules[id] = copiesFn;
        public static void RegisterUnlockCondition(string id, Func<RoomContext, bool> isUnlockedFn) => UnlockRules[id] = isUnlockedFn;

        internal static void ResetStagedUnlocks()
        {
            RoomsSaveState.ResetCache();
        }

        internal static List<string> ExportStagedUnlocks()
        {
            var set = RoomsSaveState.GetUnlockedSet();
            return set != null ? set.OrderBy(x => x).ToList() : new List<string>();
        }

        internal static void ImportStagedUnlocks(List<string> unlocked)
        {
            RoomsSaveState.ReplaceUnlockedRooms(unlocked);
        }

        /// <summary>Permanently unlocks a locked room (e.g., Found Floorplan) for the current save slot and refreshes draft lists.</summary>
        public static void UnlockRoom(string engineOrUnlockId)
        {
            if (string.IsNullOrWhiteSpace(engineOrUnlockId)) return;
            var key = engineOrUnlockId.Trim().ToUpperInvariant();
            if (RoomsSaveState.AddUnlockedRoom(key))
            {
                Core.DebugInfo($"[RoomLogicApi] Permanently unlocked room/floorplan '{key}' for this save slot (staged).");
                RoomRegistry.RefreshDraftAvailability();
            }
        }

        public static bool IsRoomUnlocked(string engineOrUnlockId)
        {
            if (string.IsNullOrWhiteSpace(engineOrUnlockId)) return false;
            var set = RoomsSaveState.GetUnlockedSet();
            return set != null && set.Contains(engineOrUnlockId.Trim().ToUpperInvariant());
        }

        public static CustomRoom GetRoomByEngine(string engineName) => RoomRegistry.ByEngine(engineName);
        public static IReadOnlyList<CustomRoom> GetAllRooms() => RoomRegistry.Rooms;

        internal static void RunEffect(string id, RoomContext ctx)
        {
            if (!Effects.TryGetValue(id, out var fn)) { Core.Log.Warning($"No C# effect registered for '{id}'."); return; }
            Safe(() => fn(ctx), $"effect '{id}'");
        }

        internal static bool EvaluateConditions(List<string> names, RoomContext ctx)
        {
            foreach (var raw in names)
            {
                bool negate = raw.StartsWith("!");
                var key = negate ? raw.Substring(1) : raw;
                if (!Conditions.TryGetValue(key, out var fn)) return false;
                bool result = false;
                Safe(() => result = fn(ctx), $"condition '{key}'");
                if (result == negate) return false;
            }
            return true;
        }

        internal static void AttachBehavior(string id, PartContext ctx)
        {
            if (!Behaviors.TryGetValue(id, out var fn)) { Core.Log.Warning($"No C# part behavior registered for '{id}'."); return; }
            Safe(() => fn(ctx), $"part behavior '{id}'");
        }

        internal static int EvaluateDraftRule(string id, DraftContext ctx)
        {
            if (!DraftRules.TryGetValue(id, out var fn)) return ctx.Copies;
            int copies = ctx.Copies;
            Safe(() => copies = Mathf.Clamp(fn(ctx), 0, 50), $"draft rule '{id}'");
            return copies;
        }

        internal static bool EvaluateUnlockCondition(string id, RoomContext ctx)
        {
            if (!UnlockRules.TryGetValue(id, out var fn)) return false;
            bool unlocked = false;
            Safe(() => unlocked = fn(ctx), $"unlock condition '{id}'");
            return unlocked;
        }

        internal static void RaisePlaced(RoomContext ctx) => Safe(() => RoomPlaced?.Invoke(ctx), "RoomPlaced");
        internal static void RaiseEntered(RoomContext ctx, bool first) => Safe(() => RoomEntered?.Invoke(ctx, first), "RoomEntered");
        internal static void RaiseLeft(RoomContext ctx) => Safe(() => RoomLeft?.Invoke(ctx), "RoomLeft");
        internal static void RaiseUpdate() => Safe(() => Update?.Invoke(), "Update");

        private static void Safe(Action a, string label)
        {
            try { a(); } catch (Exception ex) { Core.Log.Error($"[RoomLogicApi] {label} threw: {ex}"); }
        }
    }
}
