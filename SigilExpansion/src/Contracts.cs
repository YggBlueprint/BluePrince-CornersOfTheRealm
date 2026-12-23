using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BluePrinceFramework.Hosting;
using HarmonyLib;
using UnityEngine;

namespace BluePrinceExpansion
{
    public enum RealmId
    {
        OrindaAries,
        FennAries,
        ArchAries,
        Eraja,
        Corarica,
        MoraJai,
        Verra,
        Nuance
    }

    public enum MoraJaiColor
    {
        None,
        Blue,
        Red,
        Purple,
        Yellow,
        Green,
        Pink,
        Orange,
        Black
    }

    public sealed class RealmMetadata
    {
        public RealmId Id;
        public string DisplayName;
        public string Aspects;
        public string AbilityTitle;
        public string SigilFsmBool;
        public string UiChildName;
        public Color AccentColor;
    }

    /// <summary>
    /// Legacy auto-discovered expansion module interface. Kept source-compatible during the
    /// incremental migration to <see cref="IModModule"/> opt-in interfaces.
    /// Note: <see cref="OnGui"/> is now an empty default method and is only dispatched by
    /// <see cref="ModHostController"/> if the type also implements <see cref="IGuiOverlay"/>.
    /// </summary>
    public interface IExpansionModule
    {
        string Name { get; }
        int Priority { get; }
        void Initialize(HarmonyLib.Harmony harmony);
        void OnNewDay(int dayNumber);
        void OnUpdate();
        void OnGui() { }
    }

    /// <summary>
    /// Auto-discovered Realm Sigil power handler. Connected automatically to the Sigil UI and slot manager.
    /// </summary>
    public interface ISigilPower
    {
        RealmId Realm { get; }
        string ShortSummary { get; }
        bool HasDirectActivation { get; }
        string ActivationButtonLabel { get; }
        string GetStatusLine();
        bool CanActivateNow(out string reasonIfNot);
        void Activate();
    }

    /// <summary>
    /// Auto-discovered handler for one of the 8 Mora-Jai Puzzle House corner colors.
    /// </summary>
    public interface IMoraJaiColorHandler
    {
        MoraJaiColor Color { get; }
        string DifficultyLabel { get; }
        void OnFourCornersActivated();
    }

    /// <summary>
    /// Shared cross-module event bus and auto-discovery registry backed by
    /// <see cref="ModHostController"/> so existing expansion modules and new
    /// <see cref="IModModule"/>s coexist cleanly during the strangler refactor.
    /// </summary>
    public static class ExpansionRegistry
    {
        private class LegacyModuleAdapter : IModModule, IDayLifecycle, ITickable
        {
            private readonly IExpansionModule _inner;

            public LegacyModuleAdapter(IExpansionModule inner)
            {
                _inner = inner;
            }

            public string Id => string.IsNullOrEmpty(_inner.Name) ? _inner.GetType().Name : _inner.Name;
            public string DisplayName => _inner.Name;
            public ModuleStage Stage => ModuleStage.GameplaySystems;
            public int OrderInStage => _inner.Priority;

            public void Initialize(IModContext ctx)
            {
                _inner.Initialize(ctx.Harmony);
                ctx.Log.Debug($"[ExpansionRegistry] Initialized module '{_inner.Name}'.");
            }

            public void OnDayStarted(int dayNumber) => _inner.OnNewDay(dayNumber);
            public void OnSceneExited() { }
            public void OnUpdate(float unscaledDeltaTime) => _inner.OnUpdate();
        }

        private sealed class LegacyGuiModuleAdapter : LegacyModuleAdapter, IGuiOverlay
        {
            private readonly IGuiOverlay _gui;

            public LegacyGuiModuleAdapter(IExpansionModule inner, IGuiOverlay gui) : base(inner)
            {
                _gui = gui;
            }

            public void OnGui() => _gui.OnGui();
        }

        private static readonly List<IExpansionModule> _modules = new List<IExpansionModule>();
        private static readonly Dictionary<RealmId, ISigilPower> _powers = new Dictionary<RealmId, ISigilPower>();
        private static readonly Dictionary<MoraJaiColor, IMoraJaiColorHandler> _moraJaiHandlers = new Dictionary<MoraJaiColor, IMoraJaiColorHandler>();
        private static bool _hostEventsBridged;

        public static IReadOnlyList<IExpansionModule> Modules => _modules;

        // Cross-track lightweight signals (e.g. Mora-Jai Blue/Red -> Chess; Black Fog -> Black Flames; Pink -> West River)
        public static event Action<MoraJaiColor> MoraJaiHouseTriggered;
        public static event Action<string> DraftedRoomChanged;
        public static event Action<Transform, string> RoomPlaced;
        public static event Action<int> DayStarted;

        public static void RaiseMoraJaiHouseTriggered(MoraJaiColor color) => MoraJaiHouseTriggered?.Invoke(color);
        public static void RaiseDraftedRoomChanged(string roomName) => DraftedRoomChanged?.Invoke(roomName);
        public static void RaiseRoomPlaced(Transform roomRoot, string roomName) => RoomPlaced?.Invoke(roomRoot, roomName);
        public static void RaiseDayStarted(int day) => DayStarted?.Invoke(day);

        internal static void DiscoverAndInitialize(HarmonyLib.Harmony harmony, IModLogger logger)
        {
            _modules.Clear();
            _powers.Clear();
            _moraJaiHandlers.Clear();

            var host = ModHostController.Instance;
            if (!_hostEventsBridged)
            {
                _hostEventsBridged = true;
                host.DayStarted += RaiseDayStarted;
                host.RoomPlaced += RaiseRoomPlaced;
                host.CurrentRoomChanged += RaiseDraftedRoomChanged;
            }

            var asm = Assembly.GetExecutingAssembly();
            Type[] types;
            try { types = asm.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }

            var discovered = new List<object>();
            for (int i = 0; i < types.Length; i++)
            {
                var t = types[i];
                if (t == null || t.IsAbstract || t.IsInterface) continue;
                if (t == typeof(LegacyModuleAdapter) || t == typeof(LegacyGuiModuleAdapter)) continue;

                bool isLegacyMod = typeof(IExpansionModule).IsAssignableFrom(t);
                bool isFrameworkMod = typeof(IModModule).IsAssignableFrom(t);
                bool isPow = typeof(ISigilPower).IsAssignableFrom(t);
                bool isMj = typeof(IMoraJaiColorHandler).IsAssignableFrom(t);
#if DEBUG
                bool isDbg = typeof(BluePrinceFramework.Debug.IDebugCommandProvider).IsAssignableFrom(t);
                if (!isLegacyMod && !isFrameworkMod && !isPow && !isMj && !isDbg) continue;
#else
                if (!isLegacyMod && !isFrameworkMod && !isPow && !isMj) continue;
#endif

                try
                {
                    var inst = Activator.CreateInstance(t);
                    if (inst != null) discovered.Add(inst);
                }
                catch (Exception ex)
                {
                    ExpansionCore.Log.Error($"[ExpansionRegistry] Failed creating '{t.FullName}': {ex}");
                }
            }

            for (int i = 0; i < discovered.Count; i++)
            {
                var inst = discovered[i];
                if (inst is IExpansionModule legacyMod)
                {
                    _modules.Add(legacyMod);
                    IModModule adapted = inst is IGuiOverlay gui
                        ? new LegacyGuiModuleAdapter(legacyMod, gui)
                        : new LegacyModuleAdapter(legacyMod);
                    host.RegisterModule(adapted, ExpansionCore.ModId, harmony, logger);
                }
                else if (inst is IModModule frameworkMod)
                {
                    host.RegisterModule(frameworkMod, ExpansionCore.ModId, harmony, logger);
                }

                if (inst is ISigilPower pow) _powers[pow.Realm] = pow;
                if (inst is IMoraJaiColorHandler mj) _moraJaiHandlers[mj.Color] = mj;
#if DEBUG
                if (inst is BluePrinceFramework.Debug.IDebugCommandProvider dbg)
                    BluePrinceFramework.Debug.DebugCommandRegistry.RegisterProvider(dbg);
#endif
            }

            _modules.Sort((a, b) => a.Priority.CompareTo(b.Priority));
            host.InitializePendingModules();

            ExpansionCore.Log.Msg(
                $"[ExpansionRegistry] Ready: {_modules.Count} legacy module(s), {host.RegisteredModuleCount} total host module(s), " +
                $"{host.GuiOverlayCount} GUI overlay(s), {_powers.Count} sigil power(s), {_moraJaiHandlers.Count} Mora-Jai handler(s).");
        }

        public static ISigilPower GetPower(RealmId realm) => _powers.TryGetValue(realm, out var p) ? p : null;
        public static IMoraJaiColorHandler GetMoraJaiHandler(MoraJaiColor color) => _moraJaiHandlers.TryGetValue(color, out var h) ? h : null;
    }
}
