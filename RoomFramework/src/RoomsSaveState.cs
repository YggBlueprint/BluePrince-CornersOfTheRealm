using System;
using System.Collections.Generic;
using BluePrinceFramework.Persistence;

namespace BluePrinceRooms
{
    /// <summary>
    /// Per-save-slot persistent state for <c>YggBp-Rooms</c>, stored via <see cref="SlotSaveStore"/> at
    /// <c>UserData/CornersOfTheRealm/saves/slot&lt;N&gt;/blueprince.rooms.json</c>
    /// (indented JSON in Debug builds, encrypted BPSS binary envelope in Release builds).
    /// Consolidates room unlocks, upgrade levels, and placement counts.
    /// </summary>
    internal sealed class RoomsSaveData
    {
        public List<string> UnlockedRooms { get; set; } = new List<string>();
        public Dictionary<string, int> UpgradeLevels { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> TimesPlaced { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    }

    internal static class RoomsSaveState
    {
        internal const string ModId = "blueprince.rooms";
        private const string SectionKey = "rooms";

        private static RoomsSaveData _cached;
        private static HashSet<string> _unlockedCache;
        private static int _cachedSlot = -1;
        private static bool _hooked;

        internal static void Register()
        {
            SlotSaveStore.Instance.RegisterMod(ModId);
            if (!_hooked)
            {
                _hooked = true;
                SlotSaveStore.Instance.SlotLoaded += _ => ResetCache();
            }
        }

        internal static void ResetCache()
        {
            _cached = null;
            _unlockedCache = null;
            _cachedSlot = -1;
        }

        internal static RoomsSaveData GetCurrent()
        {
            int slot = GameBridge.SaveSlot();
            if (slot <= 0) return null;

            var store = SlotSaveStore.Instance;
            if (!store.IsSlotLoaded || store.CurrentSlot != slot)
                store.SyncForCurrentSlot();

            if (_cached != null && _cachedSlot == slot)
                return _cached;

            var data = store.GetSection<RoomsSaveData>(ModId, SectionKey) ?? new RoomsSaveData();
            NormalizeInPlace(data);
            _cached = data;
            _cachedSlot = slot;
            RebuildUnlockedSet(data);
            return data;
        }

        internal static HashSet<string> GetUnlockedSet()
        {
            var data = GetCurrent();
            if (data == null) return null;
            if (_unlockedCache == null)
                RebuildUnlockedSet(data);
            return _unlockedCache;
        }

        internal static bool AddUnlockedRoom(string key)
        {
            var data = GetCurrent();
            if (data == null || string.IsNullOrWhiteSpace(key)) return false;

            string norm = key.Trim().ToUpperInvariant();
            if (_unlockedCache == null) RebuildUnlockedSet(data);
            if (!_unlockedCache.Add(norm)) return false;

            data.UnlockedRooms.Add(norm);
            data.UnlockedRooms.Sort(StringComparer.OrdinalIgnoreCase);
            Stage(data);
            return true;
        }

        internal static void ReplaceUnlockedRooms(List<string> unlocked)
        {
            var data = GetCurrent();
            if (data == null) return;

            data.UnlockedRooms.Clear();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (unlocked != null)
            {
                for (int i = 0; i < unlocked.Count; i++)
                {
                    if (string.IsNullOrWhiteSpace(unlocked[i])) continue;
                    string norm = unlocked[i].Trim().ToUpperInvariant();
                    if (seen.Add(norm)) data.UnlockedRooms.Add(norm);
                }
            }
            data.UnlockedRooms.Sort(StringComparer.OrdinalIgnoreCase);
            _unlockedCache = seen;
            Stage(data);
        }

        internal static void SetUpgradeLevel(string engineName, int level)
        {
            var data = GetCurrent();
            if (data == null || string.IsNullOrWhiteSpace(engineName)) return;

            string key = engineName.Trim();
            if (level > 0) data.UpgradeLevels[key] = level;
            else data.UpgradeLevels.Remove(key);
            Stage(data);
        }

        internal static void SetTimesPlaced(string engineName, int count)
        {
            var data = GetCurrent();
            if (data == null || string.IsNullOrWhiteSpace(engineName)) return;

            string key = engineName.Trim();
            if (count > 0) data.TimesPlaced[key] = count;
            else data.TimesPlaced.Remove(key);
            Stage(data);
        }

        internal static void ReplaceLevelsAndPlaced(Dictionary<string, int> levels, Dictionary<string, int> placed)
        {
            var data = GetCurrent();
            if (data == null) return;

            data.UpgradeLevels = CopyNormalized(levels);
            data.TimesPlaced = CopyNormalized(placed);
            Stage(data);
        }

        private static void Stage(RoomsSaveData data)
        {
            var store = SlotSaveStore.Instance;
            if (!store.IsSlotLoaded && !store.SyncForCurrentSlot()) return;
            _cached = data;
            _cachedSlot = store.CurrentSlot;
            store.SetSection(ModId, SectionKey, data, saveImmediately: true);
        }

        private static void NormalizeInPlace(RoomsSaveData data)
        {
            data.UpgradeLevels = CopyNormalized(data.UpgradeLevels);
            data.TimesPlaced = CopyNormalized(data.TimesPlaced);

            var cleanUnlocks = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (data.UnlockedRooms != null)
            {
                for (int i = 0; i < data.UnlockedRooms.Count; i++)
                {
                    if (string.IsNullOrWhiteSpace(data.UnlockedRooms[i])) continue;
                    string norm = data.UnlockedRooms[i].Trim().ToUpperInvariant();
                    if (seen.Add(norm)) cleanUnlocks.Add(norm);
                }
            }
            cleanUnlocks.Sort(StringComparer.OrdinalIgnoreCase);
            data.UnlockedRooms = cleanUnlocks;
        }

        private static void RebuildUnlockedSet(RoomsSaveData data)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (data.UnlockedRooms != null)
            {
                for (int i = 0; i < data.UnlockedRooms.Count; i++)
                    if (!string.IsNullOrWhiteSpace(data.UnlockedRooms[i]))
                        set.Add(data.UnlockedRooms[i].Trim().ToUpperInvariant());
            }
            _unlockedCache = set;
        }

        private static Dictionary<string, int> CopyNormalized(Dictionary<string, int> src)
        {
            var dict = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (src == null) return dict;
            foreach (var kv in src)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value > 0)
                    dict[kv.Key.Trim()] = kv.Value;
            }
            return dict;
        }
    }
}
