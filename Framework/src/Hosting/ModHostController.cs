using System;
using System.Collections.Generic;
using System.Reflection;
using Il2Cpp;
using Il2CppInterop.Runtime.Injection;
using MelonLoader;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BluePrinceFramework.Hosting
{
    /// <summary>
    /// Lightweight MelonLoader logger adapter implementing <see cref="IModLogger"/>.
    /// </summary>
    public sealed class ModLoggerAdapter : IModLogger
    {
        private readonly MelonLogger.Instance _inner;
        private readonly Func<bool> _verbosePredicate;

        public ModLoggerAdapter(MelonLogger.Instance inner, Func<bool> verbosePredicate = null)
        {
            _inner = inner;
            _verbosePredicate = verbosePredicate;
        }

        public void Info(string message) => _inner?.Msg(message);
        public void Warning(string message) => _inner?.Warning(message);
        public void Error(string message) => _inner?.Error(message);

        public void Debug(string message)
        {
            bool verbose = _verbosePredicate != null
                ? _verbosePredicate()
                : FrameworkCore.IsVerboseEnabled;
            if (verbose)
                _inner?.Msg(message);
        }
    }

    /// <summary>
    /// Shared plain-C# lifecycle host driving registered <see cref="IModModule"/>s across
    /// one or more mod assemblies. Builds tight pre-filtered arrays by opt-in capability so
    /// unused hooks (such as OnGUI on non-debug modules) incur zero per-frame dispatch cost.
    /// </summary>
    public sealed class ModHostController : IModEventBus
    {
        public static readonly ModHostController Instance = new ModHostController();

        private sealed class ModContextImpl : IModContext
        {
            public string ModId { get; init; }
            public HarmonyLib.Harmony Harmony { get; init; }
            public IModLogger Log { get; init; }
            public IModEventBus Events { get; init; }
        }

        private sealed class ModuleRecord
        {
            public IModModule Module;
            public IModContext Context;
            public string Id;
            public int SortStage;
            public int SortOrder;
            public int RegistrationSeq;
            public bool Initialized;
        }

        private struct SlowTickSlot
        {
            public ISlowTickable Target;
            public string ModuleId;
            public float Interval;
            public float NextRunAt;
            public float StaggerOffset;
        }

        private static readonly float[] StaggerPrimes =
        {
            0.07f, 0.11f, 0.13f, 0.17f, 0.19f, 0.23f, 0.29f, 0.31f,
            0.37f, 0.41f, 0.43f, 0.47f, 0.53f, 0.59f, 0.61f, 0.67f
        };

        private readonly List<ModuleRecord> _records = new List<ModuleRecord>(64);
        private readonly HashSet<int> _notifiedPlacedRoomIds = new HashSet<int>();

        // Pre-filtered zero-alloc dispatch tables
        private IDayLifecycle[] _dayListeners = Array.Empty<IDayLifecycle>();
        private string[] _dayListenerIds = Array.Empty<string>();

        private ITickable[] _tickables = Array.Empty<ITickable>();
        private string[] _tickableIds = Array.Empty<string>();

        private SlowTickSlot[] _slowTickables = Array.Empty<SlowTickSlot>();

        private IMainMenuTick[] _mainMenuTickables = Array.Empty<IMainMenuTick>();
        private string[] _mainMenuIds = Array.Empty<string>();

        private IRoomLifecycle[] _roomListeners = Array.Empty<IRoomLifecycle>();
        private string[] _roomListenerIds = Array.Empty<string>();

        private IGuiOverlay[] _guiOverlays = Array.Empty<IGuiOverlay>();
        private string[] _guiOverlayIds = Array.Empty<string>();

        private bool _tablesDirty;
        private bool _trampolineRegistered;
        private int _nextSeq;

        private IntPtr _lastGridPtr = IntPtr.Zero;
        private IntPtr _lastRoomPtr = IntPtr.Zero;
        private string _lastRoomName = "";
        private string _lastNotifiedRoomName = "";
        private int _lastInstantiatedCount;
        private float _nextRoomCheckAt;

        public event Action<int> DayStarted;
        public event Action SceneExited;
        public event Action<Transform, string> RoomPlaced;
        public event Action<string> CurrentRoomChanged;

        public int RegisteredModuleCount => _records.Count;
        public int GuiOverlayCount => _guiOverlays.Length;
        public int TickableCount => _tickables.Length;
        public int SlowTickableCount => _slowTickables.Length;

        private ModHostController() { }

        /// <summary>
        /// Ensures the single bare <see cref="ModHostTrampoline"/> GameObject is registered in IL2CPP and alive.
        /// Safe to call multiple times from different mods.
        /// </summary>
        public void EnsureHostAlive()
        {
            if (_trampolineRegistered) return;
            _trampolineRegistered = true;

            ClassInjector.RegisterTypeInIl2Cpp<ModHostTrampoline>();
            var host = new GameObject("BluePrinceFrameworkHost");
            Object.DontDestroyOnLoad(host);
            host.AddComponent<ModHostTrampoline>();
        }

        /// <summary>
        /// Registers a single module instance and marks dispatch tables for rebuild.
        /// Call <see cref="InitializePendingModules"/> after batch registration.
        /// </summary>
        public void RegisterModule(IModModule module, string modId, HarmonyLib.Harmony harmony, IModLogger logger)
        {
            if (module == null) return;
            EnsureHostAlive();

            string id = string.IsNullOrEmpty(module.Id) ? module.GetType().Name : module.Id;
            for (int i = 0; i < _records.Count; i++)
            {
                if (string.Equals(_records[i].Id, id, StringComparison.OrdinalIgnoreCase))
                    return;
            }

            var ctx = new ModContextImpl
            {
                ModId = modId ?? "unknown",
                Harmony = harmony,
                Log = logger ?? new ModLoggerAdapter(FrameworkCore.Log),
                Events = this
            };

            _records.Add(new ModuleRecord
            {
                Module = module,
                Context = ctx,
                Id = id,
                SortStage = (int)module.Stage,
                SortOrder = module.OrderInStage,
                RegistrationSeq = _nextSeq++,
                Initialized = false
            });
            _tablesDirty = true;
        }

        /// <summary>
        /// Discovers all concrete parameterless <see cref="IModModule"/> implementations in <paramref name="assembly"/>
        /// (excluding types matching <paramref name="skipPredicate"/>), registers them, and initializes all pending modules in stage order.
        /// </summary>
        public List<IModModule> RegisterAssembly(
            Assembly assembly,
            string modId,
            HarmonyLib.Harmony harmony,
            IModLogger logger,
            Func<Type, bool> skipPredicate = null)
        {
            EnsureHostAlive();
            var created = new List<IModModule>();
            if (assembly == null) return created;

            Type[] types;
            try { types = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException ex)
            {
                var list = new List<Type>();
                if (ex.Types != null)
                {
                    for (int i = 0; i < ex.Types.Length; i++)
                        if (ex.Types[i] != null) list.Add(ex.Types[i]);
                }
                types = list.ToArray();
            }

            for (int i = 0; i < types.Length; i++)
            {
                var t = types[i];
                if (t == null || t.IsAbstract || t.IsInterface) continue;
                if (!typeof(IModModule).IsAssignableFrom(t)) continue;
                if (skipPredicate != null && skipPredicate(t)) continue;

                try
                {
                    if (Activator.CreateInstance(t) is IModModule mod)
                    {
                        RegisterModule(mod, modId, harmony, logger);
                        created.Add(mod);
                    }
                }
                catch (Exception ex)
                {
                    (logger ?? new ModLoggerAdapter(FrameworkCore.Log)).Error($"[ModHost] Failed creating module '{t.FullName}': {ex}");
                }
            }

            InitializePendingModules();
            return created;
        }

        /// <summary>
        /// Sorts all registered modules by (Stage, OrderInStage, RegistrationSeq),
        /// initializes any newly registered ones, and rebuilds pre-filtered dispatch arrays.
        /// </summary>
        public void InitializePendingModules()
        {
            _records.Sort(CompareRecords);

            for (int i = 0; i < _records.Count; i++)
            {
                var rec = _records[i];
                if (rec.Initialized) continue;
                rec.Initialized = true;
                try
                {
                    rec.Module.Initialize(rec.Context);
                }
                catch (Exception ex)
                {
                    rec.Context.Log.Error($"[ModHost] Module '{rec.Id}' failed Initialize: {ex}");
                }
            }

            RebuildDispatchTables();
        }

        private static int CompareRecords(ModuleRecord a, ModuleRecord b)
        {
            int c = a.SortStage.CompareTo(b.SortStage);
            if (c != 0) return c;
            c = a.SortOrder.CompareTo(b.SortOrder);
            if (c != 0) return c;
            return a.RegistrationSeq.CompareTo(b.RegistrationSeq);
        }

        private void RebuildDispatchTables()
        {
            _tablesDirty = false;

            var days = new List<IDayLifecycle>();
            var dayIds = new List<string>();
            var ticks = new List<ITickable>();
            var tickIds = new List<string>();
            var slows = new List<SlowTickSlot>();
            var menus = new List<IMainMenuTick>();
            var menuIds = new List<string>();
            var rooms = new List<IRoomLifecycle>();
            var roomIds = new List<string>();
            var guis = new List<IGuiOverlay>();
            var guiIds = new List<string>();

            float now = Time.unscaledTime;
            for (int i = 0; i < _records.Count; i++)
            {
                var rec = _records[i];
                var m = rec.Module;
                if (m is IDayLifecycle d) { days.Add(d); dayIds.Add(rec.Id); }
                if (m is ITickable t) { ticks.Add(t); tickIds.Add(rec.Id); }
                if (m is ISlowTickable s)
                {
                    float stagger = StaggerPrimes[slows.Count % StaggerPrimes.Length];
                    float interval = Mathf.Max(0.05f, s.IntervalSeconds);
                    slows.Add(new SlowTickSlot
                    {
                        Target = s,
                        ModuleId = rec.Id,
                        Interval = interval,
                        StaggerOffset = stagger,
                        NextRunAt = now + stagger
                    });
                }
                if (m is IMainMenuTick mm) { menus.Add(mm); menuIds.Add(rec.Id); }
                if (m is IRoomLifecycle rl) { rooms.Add(rl); roomIds.Add(rec.Id); }
                if (m is IGuiOverlay g) { guis.Add(g); guiIds.Add(rec.Id); }
            }

            _dayListeners = days.ToArray();
            _dayListenerIds = dayIds.ToArray();
            _tickables = ticks.ToArray();
            _tickableIds = tickIds.ToArray();
            _slowTickables = slows.ToArray();
            _mainMenuTickables = menus.ToArray();
            _mainMenuIds = menuIds.ToArray();
            _roomListeners = rooms.ToArray();
            _roomListenerIds = roomIds.ToArray();
            _guiOverlays = guis.ToArray();
            _guiOverlayIds = guiIds.ToArray();
        }

        internal void Update()
        {
            if (_tablesDirty) RebuildDispatchTables();

            var gm = GridManager.Instance;
            if (gm == null)
            {
                if (_lastGridPtr != IntPtr.Zero)
                {
                    _lastGridPtr = IntPtr.Zero;
                    _lastRoomPtr = IntPtr.Zero;
                    _lastRoomName = "";
                    _lastNotifiedRoomName = "";
                    _lastInstantiatedCount = 0;
                    _notifiedPlacedRoomIds.Clear();

                    for (int i = 0; i < _dayListeners.Length; i++)
                    {
                        try { _dayListeners[i].OnSceneExited(); }
                        catch (Exception ex) { FrameworkCore.LogError($"[ModHost.OnSceneExited] '{_dayListenerIds[i]}': {ex}"); }
                    }
                    try { SceneExited?.Invoke(); }
                    catch (Exception ex) { FrameworkCore.LogError($"[ModHost.SceneExited]: {ex}"); }
                }

                for (int i = 0; i < _mainMenuTickables.Length; i++)
                {
                    try { _mainMenuTickables[i].OnMainMenuUpdate(); }
                    catch (Exception ex) { FrameworkCore.LogError($"[ModHost.OnMainMenuUpdate] '{_mainMenuIds[i]}': {ex}"); }
                }
                return;
            }

            float now = Time.unscaledTime;

            if (gm.Pointer != _lastGridPtr)
            {
                _lastGridPtr = gm.Pointer;
                _lastRoomPtr = IntPtr.Zero;
                _lastRoomName = "";
                _lastNotifiedRoomName = "";
                _lastInstantiatedCount = 0;
                _notifiedPlacedRoomIds.Clear();
                _nextRoomCheckAt = now + 0.17f;

                for (int i = 0; i < _slowTickables.Length; i++)
                    _slowTickables[i].NextRunAt = now + _slowTickables[i].StaggerOffset;

                int day = FrameworkCore.Day();
                for (int i = 0; i < _dayListeners.Length; i++)
                {
                    try { _dayListeners[i].OnDayStarted(day); }
                    catch (Exception ex) { FrameworkCore.LogError($"[ModHost.OnDayStarted] '{_dayListenerIds[i]}': {ex}"); }
                }
                try { DayStarted?.Invoke(day); }
                catch (Exception ex) { FrameworkCore.LogError($"[ModHost.DayStarted]: {ex}"); }
            }

            // Suppress room-placement and current-room broadcasts while QuickLoad is actively restoring
            // rooms/player so modules never double-fire OnRoomPlaced/OnCurrentRoomChanged on restored rooms.
            bool quickLoadActive = Persistence.QuickSaveRuntimeGate.IsQuickLoadActive;

            // O(1) per-frame room-placement check (fires the instant a drafted room joins InstantiatedRoomList)
            if (!quickLoadActive)
            {
                var instRooms = gm.InstantiatedRoomList;
                int instCount = instRooms != null ? instRooms.Count : 0;
                if (instCount != _lastInstantiatedCount)
                {
                    _lastInstantiatedCount = instCount;
                    for (int i = 0; i < instCount; i++)
                    {
                        var room = instRooms[i];
                        if (room == null) continue;
                        int roomId = room.GetInstanceID();
                        if (_notifiedPlacedRoomIds.Add(roomId))
                        {
                            string rName = room.name ?? "";
                            var tf = room.transform;
                            for (int r = 0; r < _roomListeners.Length; r++)
                            {
                                try { _roomListeners[r].OnRoomPlaced(tf, rName); }
                                catch (Exception ex) { FrameworkCore.LogError($"[ModHost.OnRoomPlaced] '{_roomListenerIds[r]}': {ex}"); }
                            }
                            try { RoomPlaced?.Invoke(tf, rName); }
                            catch (Exception ex) { FrameworkCore.LogError($"[ModHost.RoomPlaced] '{rName}': {ex}"); }
                        }
                    }
                }

                // Throttled pointer-cached current room change broadcast (~3 Hz)
                if (now >= _nextRoomCheckAt)
                {
                    _nextRoomCheckAt = now + 0.35f;
                    string curRoom = ResolveCurrentRoomName(gm);
                    if (!string.Equals(curRoom, _lastNotifiedRoomName, StringComparison.Ordinal))
                    {
                        _lastNotifiedRoomName = curRoom;
                        for (int r = 0; r < _roomListeners.Length; r++)
                        {
                            try { _roomListeners[r].OnCurrentRoomChanged(curRoom); }
                            catch (Exception ex) { FrameworkCore.LogError($"[ModHost.OnCurrentRoomChanged] '{_roomListenerIds[r]}': {ex}"); }
                        }
                        try { CurrentRoomChanged?.Invoke(curRoom); }
                        catch (Exception ex) { FrameworkCore.LogError($"[ModHost.CurrentRoomChanged] '{curRoom}': {ex}"); }
                    }
                }
            }

            // Staggered slow tickables
            for (int i = 0; i < _slowTickables.Length; i++)
            {
                if (now >= _slowTickables[i].NextRunAt)
                {
                    _slowTickables[i].NextRunAt = now + _slowTickables[i].Interval;
                    try { _slowTickables[i].Target.OnSlowTick(); }
                    catch (Exception ex) { FrameworkCore.LogError($"[ModHost.OnSlowTick] '{_slowTickables[i].ModuleId}': {ex}"); }
                }
            }

            // Per-frame tickables
            float dt = Time.unscaledDeltaTime;
            for (int i = 0; i < _tickables.Length; i++)
            {
                try { _tickables[i].OnUpdate(dt); }
                catch (Exception ex) { FrameworkCore.LogError($"[ModHost.OnUpdate] '{_tickableIds[i]}': {ex}"); }
            }
        }

        internal void LateUpdate()
        {
            // Reserved for post-camera / post-animation hooks in later phases.
        }

        internal void OnGUI()
        {
            if (_guiOverlays.Length == 0) return;

            for (int i = 0; i < _guiOverlays.Length; i++)
            {
                try { _guiOverlays[i].OnGui(); }
                catch (Exception ex) { FrameworkCore.LogError($"[ModHost.OnGui] '{_guiOverlayIds[i]}': {ex}"); }
            }
        }

        /// <summary>
        /// Marks all currently instantiated rooms as already-notified and latches the player's current room
        /// without emitting <see cref="RoomPlaced"/> or <see cref="CurrentRoomChanged"/>.
        /// Called at the end of QuickLoad so restored rooms do not re-trigger first-draft handlers.
        /// </summary>
        public void SyncExistingRoomsWithoutNotify()
        {
            var gm = GridManager.Instance;
            if (gm == null) return;

            var instRooms = gm.InstantiatedRoomList;
            int instCount = instRooms != null ? instRooms.Count : 0;
            _notifiedPlacedRoomIds.Clear();
            _lastInstantiatedCount = instCount;
            for (int i = 0; i < instCount; i++)
            {
                var room = instRooms[i];
                if (room != null)
                    _notifiedPlacedRoomIds.Add(room.GetInstanceID());
            }

            _lastRoomPtr = IntPtr.Zero;
            _lastRoomName = "";
            _lastNotifiedRoomName = ResolveCurrentRoomName(gm);
            _nextRoomCheckAt = Time.unscaledTime + 0.35f;
        }

        private string ResolveCurrentRoomName(GridManager gm)
        {
            var lr = gm != null ? gm.LastRoom : null;
            if (lr == null)
            {
                _lastRoomPtr = IntPtr.Zero;
                _lastRoomName = "";
                return "";
            }

            IntPtr ptr = lr.Pointer;
            if (ptr != _lastRoomPtr)
            {
                _lastRoomPtr = ptr;
                _lastRoomName = lr.name ?? "";
            }
            return _lastRoomName;
        }
    }
}
