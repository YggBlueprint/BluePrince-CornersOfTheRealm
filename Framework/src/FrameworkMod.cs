using BluePrinceFramework.Assets;
using BluePrinceFramework.Hosting;
using BluePrinceFramework.Interaction;
using BluePrinceFramework.Player;
using BluePrinceFramework.UI;
using BluePrinceFramework.World;
using MelonLoader;

[assembly: MelonInfo(typeof(BluePrinceFramework.FrameworkMod), "YggBp-Framework", "0.13", "YggBlueprint", null)]
[assembly: MelonGame("Dogubomb", "BLUE PRINCE")]
[assembly: MelonPriority(-100)]

namespace BluePrinceFramework
{
    /// <summary>
    /// Standalone MelonLoader core framework mod for Blue Prince expansions.
    /// Initializes early (Priority -100) to host the shared bare IL2CPP lifecycle trampoline,
    /// unified scene cache, cursor arbitrator, world interaction raycaster, per-mod save store,
    /// and embedded /VIDEO CAM + CutsceneDirector cinematics runtime.
    /// </summary>
    public sealed class FrameworkMod : MelonMod
    {
        public static FrameworkMod Instance { get; private set; }

        private HarmonyLib.Harmony _harmony;

        public override void OnInitializeMelon()
        {
            Instance = this;
            FrameworkCore.Initialize(LoggerInstance);
            PakAssetStore.EnsureDefaultRootsMounted();
            BluePrinceCinematics.CinematicsMod.Initialize(LoggerInstance);

            _harmony = new HarmonyLib.Harmony("blueprince.framework.core");
            WorldHoverMagnet.Initialize(_harmony);

            var host = ModHostController.Instance;
            host.EnsureHostAlive();
            var frameworkLog = new ModLoggerAdapter(LoggerInstance);
            host.RegisterModule(Persistence.DayCommitMonitor.Instance, "blueprince.framework", _harmony, frameworkLog);
            host.RegisterModule(VanillaMeshProvider.Instance, "blueprince.framework", _harmony, frameworkLog);
            host.RegisterModule(WorldZoneService.Instance, "blueprince.framework", _harmony, frameworkLog);
            host.RegisterModule(SafeTeleportService.Instance, "blueprince.framework", _harmony, frameworkLog);
            host.RegisterModule(VoidSafetyNet.Instance, "blueprince.framework", _harmony, frameworkLog);
            host.RegisterModule(WorldInteractionService.Instance, "blueprince.framework", _harmony, frameworkLog);
            host.InitializePendingModules();

            LoggerInstance.Msg("YggBp-Framework initialized.");
        }

        public override void OnSceneWasLoaded(int buildIndex, string sceneName)
        {
            ExpansionInputService.Reset();
            ControllerFocusBlocker.Reset();
            BlueprintSelectorBridge.Reset();
            WorldHoverMagnet.Reset();
            BluePrinceCinematics.CinematicsMod.ResetAllState();
        }

        public override void OnSceneWasUnloaded(int buildIndex, string sceneName)
        {
            ExpansionInputService.Reset();
            ControllerFocusBlocker.Reset();
            BlueprintSelectorBridge.Reset();
            WorldHoverMagnet.Reset();
            BluePrinceCinematics.CinematicsMod.ResetAllState();
        }

        public override void OnUpdate()
        {
            ControllerFocusBlocker.Tick();
            VanillaMeshProvider.Instance.PollPending();
            BluePrinceCinematics.CinematicsMod.Tick();
        }
    }
}
