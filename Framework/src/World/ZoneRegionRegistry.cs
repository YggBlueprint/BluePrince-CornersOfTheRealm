using System;
using System.Collections.Generic;
using UnityEngine;

namespace BluePrinceFramework.World
{
    /// <summary>Resolved zone HUD label and step-deduction metadata for a custom world region.</summary>
    public readonly struct ZoneMatch
    {
        public string Key { get; }
        public string DisplayName { get; }
        public string SubLabel { get; }
        public bool DeductStepOnEnter { get; }

        public ZoneMatch(string key, string displayName, string subLabel, bool deductStepOnEnter = true)
        {
            Key = key ?? "";
            DisplayName = displayName ?? "";
            SubLabel = subLabel ?? "";
            DeductStepOnEnter = deductStepOnEnter;
        }
    }

    public delegate bool ZoneResolveDelegate(Vector3 playerPos, string activeZoneKey, out ZoneMatch match);

    /// <summary>Registration descriptor for a custom outdoor or underground zone region.</summary>
    public sealed class ZoneRegionRegistration
    {
        public string Id { get; init; }
        public int Priority { get; init; }
        public ZoneResolveDelegate Resolver { get; init; }
    }

    /// <summary>
    /// Data-driven registry allowing any mod or custom zone to plug its world bounds,
    /// hysteresis rules, and HUD labels into the native Zone HUD &amp; step-deduction pipeline
    /// without hardcoding zone names inside the framework.
    /// </summary>
    public static class ZoneRegionRegistry
    {
        private static readonly List<ZoneRegionRegistration> _regions = new List<ZoneRegionRegistration>(16);

        public static int Count => _regions.Count;

        public static void Register(ZoneRegionRegistration reg)
        {
            if (reg == null || string.IsNullOrEmpty(reg.Id) || reg.Resolver == null) return;
            for (int i = _regions.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_regions[i].Id, reg.Id, StringComparison.OrdinalIgnoreCase))
                    _regions.RemoveAt(i);
            }
            _regions.Add(reg);
            _regions.Sort((a, b) => a.Priority.CompareTo(b.Priority));
        }

        public static void Unregister(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            for (int i = _regions.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_regions[i].Id, id, StringComparison.OrdinalIgnoreCase))
                    _regions.RemoveAt(i);
            }
        }

        public static bool TryResolve(Vector3 playerPos, string activeZoneKey, out ZoneMatch match)
        {
            for (int i = 0; i < _regions.Count; i++)
            {
                if (_regions[i].Resolver(playerPos, activeZoneKey, out match))
                    return true;
            }
            match = default;
            return false;
        }
    }
}
