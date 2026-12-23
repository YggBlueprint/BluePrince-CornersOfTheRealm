using System;
using System.IO;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Il2Cpp;
using Il2CppInterop.Runtime.Injection;
using MelonLoader;
using MelonLoader.Utils;
using UnityEngine;
using Object = UnityEngine.Object;

[assembly: MelonInfo(typeof(BluePrinceRooms.Core), "YggBp-Rooms", "0.1.0", "YggBlueprint", null)]
[assembly: MelonGame("Dogubomb", "BLUE PRINCE")]
[assembly: MelonOptionalDependencies("YggBp-QuickSave")]

namespace BluePrinceRooms
{
    /// <summary>
    /// MelonLoader (.NET 6 IL2CPP) custom room framework for Blue Prince expansion mods.
    /// Loads room packages from `Mods/BluePrinceRooms/rooms/<RoomName>/room.json`.
    /// </summary>
    public sealed class Core : MelonMod
    {
        public static Core Instance { get; private set; }
        public static MelonLogger.Instance Log => Instance.LoggerInstance;

        public static MelonPreferences_Category Prefs { get; private set; }
        public static MelonPreferences_Entry<bool> DevMode { get; private set; }
        public static MelonPreferences_Entry<float> UpgradeOfferChance { get; private set; }
        public static MelonPreferences_Entry<int> MinTimesPlaced { get; private set; }
#if DEBUG
        public static MelonPreferences_Entry<bool> AlwaysOfferUpgrades { get; private set; }
#endif

        public static string RoomsFolder => Path.Combine(MelonEnvironment.ModsDirectory, "BluePrinceRooms", "rooms");
        public static string DataFolder => Path.Combine(MelonEnvironment.UserDataDirectory, "CornersOfTheRealm");

        public static bool IsVerboseEnabled => DevMode != null && DevMode.Value;

        [InterpolatedStringHandler]
        public ref struct DebugLogHandler
        {
            private DefaultInterpolatedStringHandler _inner;
            public bool IsEnabled { get; }

            public DebugLogHandler(int literalLength, int formattedCount, out bool shouldAppend)
            {
                IsEnabled = IsVerboseEnabled;
                shouldAppend = IsEnabled;
                _inner = IsEnabled ? new DefaultInterpolatedStringHandler(literalLength, formattedCount) : default;
            }

            public void AppendLiteral(string s) => _inner.AppendLiteral(s);
            public void AppendFormatted<T>(T value) => _inner.AppendFormatted(value);
            public void AppendFormatted<T>(T value, string format) => _inner.AppendFormatted(value, format);
            public void AppendFormatted<T>(T value, int alignment) => _inner.AppendFormatted(value, alignment);
            public void AppendFormatted<T>(T value, int alignment, string format) => _inner.AppendFormatted(value, alignment, format);
            public void AppendFormatted(string value) => _inner.AppendFormatted(value);
            public void AppendFormatted(string value, int alignment = 0, string format = null) => _inner.AppendFormatted(value, alignment, format);
            public void AppendFormatted(object value, int alignment = 0, string format = null) => _inner.AppendFormatted(value, alignment, format);
            public void AppendFormatted(ReadOnlySpan<char> value) => _inner.AppendFormatted(value);

            internal string ToStringAndClear() => _inner.ToStringAndClear();
        }

        public static void DebugInfo(string msg)
        {
            if (IsVerboseEnabled)
                Log.Msg(msg);
        }

        public static void DebugInfo(ref DebugLogHandler handler)
        {
            if (handler.IsEnabled)
                Log.Msg(handler.ToStringAndClear());
        }

        private HarmonyLib.Harmony _harmony;
        private bool _universeLibGuarded;

        public override void OnInitializeMelon()
        {
            Instance = this;

            Prefs = MelonPreferences.CreateCategory("BluePrinceRooms", "Blue Prince Rooms Framework");
#if DEBUG
            DevMode = Prefs.CreateEntry("DevMode", true, "Verbose logging for room authors");
#else
            DevMode = Prefs.CreateEntry("DevMode", false, "Verbose logging for room authors");
#endif
            UpgradeOfferChance = Prefs.CreateEntry("UpgradeOfferChance", 0.5f, "Chance an upgrade disk offers a custom room");
            MinTimesPlaced = Prefs.CreateEntry("MinTimesPlaced", 1, "Times a custom room must be placed before upgrade offers");
#if DEBUG
            AlwaysOfferUpgrades = Prefs.CreateEntry("AlwaysOfferUpgrades", false, "Always offer custom rooms on upgrade disks (testing)");
#endif

            Directory.CreateDirectory(RoomsFolder);
            Directory.CreateDirectory(DataFolder);

            BluePrinceFramework.FrameworkCore.Initialize(
                BluePrinceFramework.FrameworkCore.Log ?? Log,
                DataFolder,
                () => DevMode != null && DevMode.Value);
            RoomsSaveState.Register();

            RoomRegistry.LoadPackages(RoomsFolder);

            // Register IL2CPP runtime MonoBehaviour
            BluePrinceFramework.Hosting.ModHostController.Instance.EnsureHostAlive();

            ClassInjector.RegisterTypeInIl2Cpp<RoomRuntime>();
            var host = new GameObject("BluePrinceRoomsRuntime");
            Object.DontDestroyOnLoad(host);
            host.AddComponent<RoomRuntime>();

            // Harmony patches for RoomDatabase registration, Draft list injection, and Upgrade Disk interception
            _harmony = new HarmonyLib.Harmony("blueprince.expansion.rooms");
            _harmony.PatchAll(typeof(PopulateDatabasePatch));
            _harmony.PatchAll(typeof(InitializeDraftPatch));
            _harmony.PatchAll(typeof(UpgradeOfferPatch));
            GuardUniverseLibAssetBundle();

            Log.Msg(RoomRegistry.LoosePackageCount > 0
                ? $"BluePrinceRooms initialized. Loaded {RoomRegistry.PackageCount} room package(s) ({RoomRegistry.PakPackageCount} from .pak, {RoomRegistry.LoosePackageCount} loose from {RoomsFolder})."
                : $"BluePrinceRooms initialized. Loaded {RoomRegistry.PackageCount} room package(s) ({RoomRegistry.PakPackageCount} from .pak).");
        }

        public override void OnLateInitializeMelon()
        {
            GuardUniverseLibAssetBundle();
            TryRegisterQuickSaveBridge();
        }

        private static void TryRegisterQuickSaveBridge()
        {
#if HAS_QUICKSAVE
            try
            {
                var melons = MelonBase.RegisteredMelons;
                for (int i = 0; i < melons.Count; i++)
                {
                    if (melons[i]?.Info != null && string.Equals(melons[i].Info.Name, "YggBp-QuickSave", StringComparison.OrdinalIgnoreCase))
                    {
                        QuickSaveBridge.Register();
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning($"[BluePrinceRooms] QuickSave bridge registration skipped: {ex.Message}");
            }
#endif
        }

        /// <summary>
        /// Workaround for UniverseLib 1.6.1 + Il2CppInterop 1.5.1 startup crash:
        /// UniverseLib.AssetBundle.LoadFromMemory invokes a mismatched LoadFromMemory_Internal icall
        /// that always fails on Blue Prince (throwing either ObjectCollectedException or a fatal
        /// AccessViolationException depending on memory layout). Returning null cleanly lets
        /// UniverseLib fall back to its built-in UI without crashing the process.
        /// </summary>
        private void GuardUniverseLibAssetBundle()
        {
            if (_universeLibGuarded || _harmony == null) return;
            var asms = AppDomain.CurrentDomain.GetAssemblies();
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
            var prefix = typeof(Core).GetMethod(nameof(SkipBrokenUniverseLibLoadFromMemory), flags);

            for (int i = 0; i < asms.Length; i++)
            {
                try
                {
                    var name = asms[i].GetName().Name ?? "";
                    // Skip stale Unhollower UniverseLib DLLs in UserLibs that fail to resolve UnhollowerBaseLib
                    if (name.IndexOf("Unhollower", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    var abType = asms[i].GetType("UniverseLib.AssetBundle", throwOnError: false);
                    if (abType == null) continue;
                    var loadFromMem = abType.GetMethod("LoadFromMemory", flags, null, new[] { typeof(byte[]), typeof(uint) }, null);
                    if (loadFromMem == null) continue;
                    _harmony.Patch(loadFromMem, prefix: new HarmonyMethod(prefix));
                    _universeLibGuarded = true;
                    Log.Msg($"[Compat] Guarded {name} UniverseLib.AssetBundle.LoadFromMemory against Il2CppInterop GCHandle crash.");
                    return;
                }
                catch
                {
                    // Continue scanning remaining assemblies (e.g. if an older UniverseLib.IL2CPP assembly was loaded)
                }
            }
        }

        private static bool SkipBrokenUniverseLibLoadFromMemory() => false;
    }

    // Never allow exceptions to escape Harmony prefixes on PopulateDatabase or InitializeDraft (would hang game load).

    [HarmonyPatch(typeof(RoomDraftHelper), nameof(RoomDraftHelper.PopulateDatabase))]
    internal static class PopulateDatabasePatch
    {
        private static void Prefix(RoomDraftHelper __instance)
        {
            try { RoomRegistry.Register(__instance); }
            catch (Exception ex) { Core.Log.Error($"[PopulateDatabase] Room registration failed: {ex}"); }
        }
    }

    [HarmonyPatch(typeof(RoomDraftHelper), nameof(RoomDraftHelper.InitializeDraft))]
    internal static class InitializeDraftPatch
    {
        private static void Prefix(RoomDraftHelper __instance)
        {
            try { RoomRegistry.JoinDraft(__instance); }
            catch (Exception ex) { Core.Log.Error($"[InitializeDraft] Draft injection failed: {ex}"); }
        }
    }
}
