using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BluePrinceFramework.Assets;
using Il2Cpp;
using UnityEngine;

namespace BluePrinceRooms
{
    /// <summary>
    /// Loads room packages, enforces deterministic registration order for save compatibility,
    /// injects Room Engines into Blue Prince, and applies Initial Availability + Drafting Availability rules.
    /// </summary>
    internal static class RoomRegistry
    {
        private static readonly List<RoomPackage> Packages = new List<RoomPackage>();
        private static readonly List<CustomRoom> _rooms = new List<CustomRoom>();
        private static readonly Dictionary<string, CustomRoom> ByTemplate = new Dictionary<string, CustomRoom>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _seededRoomsToday = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static int PackageCount => Packages.Count;
        public static int PakPackageCount => Packages.Count(p => p.IsFromPak);
        public static int LoosePackageCount => Packages.Count(p => !p.IsFromPak);
        public static IReadOnlyList<CustomRoom> Rooms => _rooms;

        internal static HashSet<string> CaptureSeededToday() => new HashSet<string>(_seededRoomsToday, StringComparer.OrdinalIgnoreCase);

        internal static void RestoreSeededToday(List<string> seeded)
        {
            _seededRoomsToday.Clear();
            if (seeded == null) return;
            for (int i = 0; i < seeded.Count; i++)
                if (!string.IsNullOrWhiteSpace(seeded[i])) _seededRoomsToday.Add(seeded[i]);
        }

        internal static void ResetDailySeeding()
        {
            _seededRoomsToday.Clear();
        }

        public static void LoadPackages(string root)
        {
            Packages.Clear();

            // 1. Loose room folders on disk take precedence (dev override workflow)
            if (Directory.Exists(root))
            {
                foreach (var dir in Directory.GetDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    if (!File.Exists(Path.Combine(dir, "room.json"))) continue;
                    var errors = new List<string>();
                    var pkg = RoomPackage.Load(dir, errors);
                    if (pkg != null && Packages.Any(p => p.EngineName == pkg.EngineName))
                        errors.Add($"Duplicate room name '{pkg.Name}'.");
                    if (errors.Count > 0)
                    {
                        Core.Log.Error($"Skipped room '{Path.GetFileName(dir)}': {string.Join("; ", errors)}");
                        continue;
                    }
                    Packages.Add(pkg);
                    Core.DebugInfo($"Loaded loose room package '{pkg.Name}' ({pkg.Shape}, initialAvailability={pkg.InitialAvailability}).");
                }
            }

            // 2. Packed rooms from mounted `.pak` archives (e.g. `rooms/<Slug>/room.json`)
            var pakRoomManifests = PakAssetStore.ListEntries("rooms/", "/room.json");
            for (int i = 0; i < pakRoomManifests.Count; i++)
            {
                string manifestPath = pakRoomManifests[i];
                if (!manifestPath.EndsWith("/room.json", StringComparison.OrdinalIgnoreCase)) continue;
                string pakRoot = manifestPath.Substring(0, manifestPath.Length - "room.json".Length);
                string trimmed = pakRoot.TrimEnd('/');
                int slash = trimmed.LastIndexOf('/');
                string slug = slash >= 0 ? trimmed.Substring(slash + 1) : trimmed;

                var errors = new List<string>();
                var pkg = RoomPackage.LoadFromPak(pakRoot, errors);
                if (pkg != null && Packages.Any(p => p.EngineName == pkg.EngineName))
                {
                    Core.DebugInfo($"Loose room override active for '{pkg.Name}'; skipping pak copy '{pakRoot}'.");
                    continue;
                }
                if (errors.Count > 0)
                {
                    Core.Log.Error($"Skipped pak room '{slug}': {string.Join("; ", errors)}");
                    continue;
                }
                Packages.Add(pkg);
                Core.DebugInfo($"Loaded pak room package '{pkg.Name}' ({pkg.Shape}, initialAvailability={pkg.InitialAvailability}).");
            }

            Packages.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.EngineName, b.EngineName));
        }

        internal static void Register(RoomDraftHelper helper)
        {
            ResetDailySeeding();
            var engines = helper?.RoomSources != null ? helper.RoomSources.transform : null;
            if (engines == null) return;
            var corridor = engines.Find("CORRIDOR");
            if (corridor == null) { Core.Log.Error("CORRIDOR engine not found; skipping custom room registration."); return; }

            var levels = UpgradeSystem.LoadLevels();
            var placed = UpgradeSystem.LoadPlaced();
            GameObject holder = null;

            foreach (var pkg in Packages)
            {
                if (pkg.IsVanillaTarget) continue;
                if (engines.Find(pkg.EngineName) != null) continue;
                try
                {
                    if (holder == null) { holder = new GameObject("BluePrinceRooms Templates"); holder.SetActive(false); }
                    var room = new CustomRoom(pkg);
                    room.Level = room.HasUpgrades && levels.TryGetValue(pkg.EngineName, out var lvl) && lvl >= 0 && lvl <= 3 ? lvl : 0;
                    room.TimesPlaced = placed.TryGetValue(pkg.EngineName, out var cnt) ? cnt : 0;
                    room.Build(engines, corridor, holder.transform);

                    _rooms.RemoveAll(r => r.Package == pkg);
                    _rooms.Add(room);
                    ByTemplate[room.TemplateName] = room;
                    Core.DebugInfo($"Registered custom room '{pkg.Name}' ({pkg.Shape}, level {room.Level}).");
                }
                catch (Exception ex)
                {
                    Core.Log.Error($"Failed building room '{pkg.Name}': {ex}");
                }
            }
        }

        private static readonly Dictionary<string, string> TagToPickerList = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Blue", "BLUEPRINTS" },
            { "Green", "GREEN ROOMS LIST" },
            { "Red", "RED ROOMS LIST" },
            { "Black", "BLACKPRINTS" },
            { "Bedroom", "BEDROOMS LIST" },
            { "Hallway", "HALLWAYS LIST" },
            { "Shop", "SHOPS LIST" },
            { "DeadEnds", "DEADEND LIST" },
            { "FourWays", "4WAY LIST" },
            { "Gear", "GEAR ROOMS" },
            { "Time", "TIME ROOMS" },
            { "Duct", "DUCT ROOMS" },
        };

        internal static void JoinDraft(RoomDraftHelper helper)
        {
            if (_rooms.Count == 0) return;
            var planPicker = GameObject.Find("/__SYSTEM/THE DRAFT/PLAN PICKER");
            Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppArrayBase<PlayMakerArrayListProxy> fallbackProxies = null;

            Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppArrayBase<PlayMakerArrayListProxy> FindFallbackProxies()
            {
                if (fallbackProxies == null)
                    fallbackProxies = Resources.FindObjectsOfTypeAll<PlayMakerArrayListProxy>();
                return fallbackProxies;
            }

            foreach (var room in _rooms)
            {
                if (room.Definition == null) continue;
                var activeUpgrade = (room.Level > 0 && room.HasUpgrades) ? room.Package.Upgrades[room.Level - 1] : null;
                var allTags = room.Package.AllTags(activeUpgrade);
                foreach (var tag in allTags)
                {
                    var cat = GameBridge.CategoryList(helper, tag);
                    if (cat != null && CountEntries(cat, room.Definition) == 0)
                        cat.Add(room.Definition);

                    // Belt-and-suspenders: ensure PLAN PICKER color/category lists (e.g. BEDROOMS LIST for King/Scepter/Prism/Nursery) include this room
                    if (TagToPickerList.TryGetValue(tag, out var pickerListName))
                    {
                        var px = FindPickerProxy(planPicker, pickerListName, FindFallbackProxies);
                        if (px != null && px.arrayList != null && CountEntries(px.arrayList, room.Definition) == 0)
                            px.arrayList.Add(room.Definition);
                    }
                }

                // Seed base placement copies once per day (never clobber mid-day injections or normal pool depletion)
                TrySeedRoomOnceForToday(room, planPicker, FindFallbackProxies);
            }
        }

        internal static void RefreshDraftAvailability()
        {
            if (_rooms.Count == 0) return;
            var planPicker = GameObject.Find("/__SYSTEM/THE DRAFT/PLAN PICKER");
            Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppArrayBase<PlayMakerArrayListProxy> fallbackProxies = null;

            Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppArrayBase<PlayMakerArrayListProxy> FindFallbackProxies()
            {
                if (fallbackProxies == null)
                    fallbackProxies = Resources.FindObjectsOfTypeAll<PlayMakerArrayListProxy>();
                return fallbackProxies;
            }

            foreach (var room in _rooms)
            {
                TrySeedRoomOnceForToday(room, planPicker, FindFallbackProxies);
            }
        }

        /// <summary>
        /// Seeds a custom room's base placement copies at most ONCE per day when it becomes available.
        /// Matches vanilla PLAN PICKER semantics: locked rooms simply receive 0 morning copies (without
        /// ever stripping temporary same-day injections such as Sacred Chapel's Oasis or Red Mora-Jai Interrogation Room copies),
        /// and already-seeded rooms are never re-clamped or refilled mid-day after being drafted.
        /// </summary>
        private static void TrySeedRoomOnceForToday(
            CustomRoom room,
            GameObject planPicker,
            Func<Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppArrayBase<PlayMakerArrayListProxy>> getFallbackProxies)
        {
            if (room == null || room.Definition == null || room.Package.Placement == null) return;
            string key = room.Package.EngineName;
            if (string.IsNullOrEmpty(key) || _seededRoomsToday.Contains(key)) return;

            int copies = ComputeActiveCopies(room);
            if (copies <= 0) return;

            AddPlacementCopies(room, copies, planPicker, getFallbackProxies);
            _seededRoomsToday.Add(key);
        }

        /// <summary>
        /// Evaluates Initial Availability (default vs locked + unlockCondition) AND optional C# draft rule.
        /// Locked rooms remain registered in The Room Engines (for save stability) with 0 draft copies until unlocked.
        /// </summary>
        private static int ComputeActiveCopies(CustomRoom room)
        {
            var pkg = room.Package;
            if (pkg.Placement == null || pkg.Placement.Lists == null || pkg.Placement.Lists.Count == 0) return 0;

            if (!IsAvailableInDraft(room))
            {
                Core.DebugInfo($"'{pkg.Name}' is currently locked (0 draft copies).");
                return 0;
            }

            if (!string.IsNullOrEmpty(pkg.Placement.Rule))
                return RoomLogicApi.EvaluateDraftRule(pkg.Placement.Rule, new DraftContext
                {
                    Room = room,
                    Copies = pkg.Placement.Copies,
                    Day = GameBridge.Day(),
                    Args = pkg.Placement.Args
                });

            return Math.Max(0, pkg.Placement.Copies);
        }

        public static bool IsAvailableInDraft(CustomRoom room)
        {
            var pkg = room.Package;
            if (!string.Equals(pkg.InitialAvailability, "locked", StringComparison.OrdinalIgnoreCase))
                return true;

            // Check explicit unlock side file first (e.g. Found Floorplan unlocked via RoomLogicApi.UnlockRoom)
            if (RoomLogicApi.IsRoomUnlocked(pkg.EngineName))
                return true;

            var cond = pkg.UnlockCondition;
            if (cond == null) return false;

            switch ((cond.Type ?? "").ToLowerInvariant())
            {
                case "day":
                    return GameBridge.Day() >= cond.MinDay;
                case "foundfloorplan":
                    return RoomLogicApi.IsRoomUnlocked(cond.Id ?? pkg.EngineName);
                case "fsmbool":
                    return !string.IsNullOrEmpty(cond.Object) && !string.IsNullOrEmpty(cond.Variable)
                           && GameBridge.GetFsmBool(cond.Object, cond.Variable);
                case "custom":
                    return !string.IsNullOrEmpty(cond.Rule)
                           && RoomLogicApi.EvaluateUnlockCondition(cond.Rule, new RoomContext { Room = room });
                default:
                    return false;
            }
        }

        private static PlayMakerArrayListProxy FindPickerProxy(
            GameObject planPicker,
            string listName,
            Func<Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppArrayBase<PlayMakerArrayListProxy>> getFallbackProxies)
        {
            if (planPicker != null)
            {
                var child = planPicker.transform.Find(listName);
                if (child != null)
                {
                    var px = child.GetComponent<PlayMakerArrayListProxy>();
                    if (px != null && px.arrayList != null) return px;
                }
            }

            var proxies = getFallbackProxies();
            if (proxies == null) return null;
            for (int i = 0; i < proxies.Length; i++)
            {
                var px = proxies[i];
                if (px != null && px.arrayList != null &&
                    string.Equals(px.gameObject.name, listName, StringComparison.OrdinalIgnoreCase))
                    return px;
            }
            return null;
        }

        private static void AddPlacementCopies(
            CustomRoom room,
            int copiesToAdd,
            GameObject planPicker,
            Func<Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppArrayBase<PlayMakerArrayListProxy>> getFallbackProxies)
        {
            var lists = room.Package.Placement?.Lists;
            if (lists == null || lists.Count == 0 || copiesToAdd <= 0) return;

            for (int i = 0; i < lists.Count; i++)
            {
                var px = FindPickerProxy(planPicker, lists[i], getFallbackProxies);
                if (px == null || px.arrayList == null) continue;
                var list = px.arrayList;
                for (int c = 0; c < copiesToAdd; c++)
                    list.Add(room.Definition);
            }
        }

        private static int CountEntries(Il2CppSystem.Collections.ArrayList list, GameObject go)
        {
            int n = 0;
            for (int i = 0; i < list.Count; i++)
                if (list[i] != null && list[i].Pointer == go.Pointer) n++;
            return n;
        }

        public static CustomRoom Of(Transform t)
        {
            for (; t != null; t = t.parent)
            {
                string name = t.name;
                int clone = name.IndexOf("(Clone)", StringComparison.Ordinal);
                if (clone >= 0) name = name.Substring(0, clone);
                if (ByTemplate.TryGetValue(name, out var r)) return r;
            }
            return null;
        }

        public static CustomRoom ByEngine(string engineName) =>
            _rooms.FirstOrDefault(r => string.Equals(r.Package.EngineName, engineName, StringComparison.OrdinalIgnoreCase));
    }
}
