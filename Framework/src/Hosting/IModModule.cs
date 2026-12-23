using System;
using UnityEngine;

namespace BluePrinceFramework.Hosting
{
    /// <summary>
    /// Coarse lifecycle ordering stages for registered <see cref="IModModule"/>s.
    /// Replaces ad-hoc magic priority numbers across independent mods.
    /// </summary>
    public enum ModuleStage
    {
        CoreInfrastructure = 0,
        UiAndRegistries = 100,
        GameplaySystems = 200,
        WorldZonesAndRooms = 300,
        Diagnostics = 900
    }

    /// <summary>
    /// Framework-agnostic logger abstraction so reusable services never depend on a specific mod's static Log.
    /// </summary>
    public interface IModLogger
    {
        void Info(string message);
        void Warning(string message);
        void Error(string message);
        void Debug(string message);
    }

    /// <summary>
    /// Shared cross-mod lifecycle event bus driven by <see cref="ModHostController"/>.
    /// </summary>
    public interface IModEventBus
    {
        event Action<int> DayStarted;
        event Action SceneExited;
        event Action<Transform, string> RoomPlaced;
        event Action<string> CurrentRoomChanged;
    }

    /// <summary>
    /// Context passed into <see cref="IModModule.Initialize"/> during startup.
    /// </summary>
    public interface IModContext
    {
        string ModId { get; }
        HarmonyLib.Harmony Harmony { get; }
        IModLogger Log { get; }
        IModEventBus Events { get; }
    }

    /// <summary>
    /// Base contract for any auto-discovered or explicitly registered Blue Prince mod module.
    /// Implement only the opt-in capability interfaces (<see cref="IDayLifecycle"/>, <see cref="ITickable"/>,
    /// <see cref="ISlowTickable"/>, <see cref="IRoomLifecycle"/>, <see cref="IMainMenuTick"/>,
    /// <see cref="IGuiOverlay"/>) that this module actually needs.
    /// </summary>
    public interface IModModule
    {
        string Id { get; }
        string DisplayName => Id;
        ModuleStage Stage => ModuleStage.GameplaySystems;
        int OrderInStage => 0;
        void Initialize(IModContext ctx);
    }

    /// <summary>Opt-in hook for Mount Holly Estate day start and return-to-menu cleanup.</summary>
    public interface IDayLifecycle
    {
        void OnDayStarted(int dayNumber);
        void OnSceneExited();
    }

    /// <summary>Opt-in per-frame update while inside Mount Holly Estate (GridManager active).</summary>
    public interface ITickable
    {
        void OnUpdate(float unscaledDeltaTime);
    }

    /// <summary>
    /// Opt-in throttled update while inside Mount Holly Estate.
    /// <see cref="ModHostController"/> automatically staggers initial offsets across modules
    /// with coprime jitter so periodic sweeps never fire in lockstep.
    /// </summary>
    public interface ISlowTickable
    {
        float IntervalSeconds { get; }
        void OnSlowTick();
    }

    /// <summary>Opt-in per-frame update while on the Main Menu (GridManager inactive).</summary>
    public interface IMainMenuTick
    {
        void OnMainMenuUpdate();
    }

    /// <summary>Opt-in notifications when rooms are placed on the grid or when the player's current room changes.</summary>
    public interface IRoomLifecycle
    {
        void OnRoomPlaced(Transform roomRoot, string roomName);
        void OnCurrentRoomChanged(string roomName);
    }

    /// <summary>
    /// Opt-in IMGUI overlay hook (intended for developer diagnostics only).
    /// Modules that do not implement this interface incur ZERO OnGUI dispatch overhead.
    /// </summary>
    public interface IGuiOverlay
    {
        void OnGui();
    }
}
