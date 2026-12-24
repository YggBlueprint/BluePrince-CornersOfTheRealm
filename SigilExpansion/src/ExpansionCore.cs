using System;
using System.Runtime.CompilerServices;
using BluePrinceFramework.Hosting;
using MelonLoader;

[assembly: MelonInfo(typeof(BluePrinceExpansion.ExpansionCore), "YggBp-CornersOfTheRealm", "0.11", "YggBlueprint", null)]
[assembly: MelonGame("Dogubomb", "BLUE PRINCE")]
[assembly: MelonOptionalDependencies("YggBp-QuickSave")]

namespace BluePrinceExpansion
{
    /// <summary>
    /// Companion MelonLoader mod for the Sigil Blessings, Mora-Jai Puzzle House,
    /// Mary / 8th Red Letter / Moon-Dagger arc, Expanded Chess, and 3x3 Orindian Castle.
    /// Registers all modules with <see cref="ModHostController"/> (zero custom IL2CPP MonoBehaviour needed).
    /// </summary>
    public sealed class ExpansionCore : MelonMod
    {
        public const string ModId = "blueprince.expansion";

        public static ExpansionCore Instance { get; private set; }
        public static MelonLogger.Instance Log => Instance.LoggerInstance;
        public static IModLogger FrameworkLog { get; private set; }

        public static MelonPreferences_Category Prefs { get; private set; }
#if DEBUG
        public static MelonPreferences_Entry<bool> UnlockAllSigilsForTesting { get; private set; }
#endif
        public static MelonPreferences_Entry<bool> VerboseLogging { get; private set; }

        public override void OnInitializeMelon()
        {
            Instance = this;

            Prefs = MelonPreferences.CreateCategory("CornersOfTheRealm", "Blue Prince: Corners of the Realm");
            BluePrinceFramework.Assets.BequestMaterialLibrary.RegisterModPrefix("CotR_");
#if DEBUG
            UnlockAllSigilsForTesting = Prefs.CreateEntry("UnlockAllSigilsForTesting", false, "Treat all 8 Sanctum Sigils as solved (testing only)");
            VerboseLogging = Prefs.CreateEntry("VerboseLogging", true, "Verbose expansion diagnostic logging");
#else
            VerboseLogging = Prefs.CreateEntry("VerboseLogging", false, "Verbose expansion diagnostic logging");
#endif

            Func<bool> verbosePredicate = () => VerboseLogging != null && VerboseLogging.Value;
            BluePrinceFramework.FrameworkCore.AddVerbosePredicate(verbosePredicate);
            FrameworkLog = new ModLoggerAdapter(Log, verbosePredicate);

            var harmony = new HarmonyLib.Harmony("blueprince.expansion.sigils");
            ExpansionRegistry.DiscoverAndInitialize(harmony, FrameworkLog);

            Log.Msg("Corners of the Realm initialized.");
        }

        public override void OnLateInitializeMelon()
        {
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
                        QuickSave.ExpansionQuickSaveBridge.Register();
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning($"[BluePrinceExpansion] QuickSave bridge registration skipped: {ex.Message}");
            }
#endif
        }

        public static bool IsVerboseEnabled => VerboseLogging != null && VerboseLogging.Value;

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
    }

    /// <summary>
    /// Core infrastructure lifecycle module (runs first in <see cref="ModuleStage.CoreInfrastructure"/>)
    /// to keep per-slot save state, scene caches, and daily Sigil locks synchronized without
    /// hardcoding feature logic inside the shared framework host.
    /// </summary>
    internal sealed class ExpansionCoreServicesModule : IModModule, IDayLifecycle, ITickable, ISlowTickable
    {
        public string Id => "bp.expansion.core_services";
        public ModuleStage Stage => ModuleStage.CoreInfrastructure;
        public int OrderInStage => -100;
        public float IntervalSeconds => 0.35f;

        private bool _tattooPromotedForScene;

        public void Initialize(IModContext ctx)
        {
            BluePrinceFramework.Persistence.SlotSaveStore.Instance.RegisterMod(ExpansionCore.ModId);
            World.PermanentUnlockManager.ConfigurePersistence(
                getUnlockedIds: () =>
                {
                    if (ExpansionSaveState.Current.UnlockedPermanentAdditions == null)
                        ExpansionSaveState.Current.UnlockedPermanentAdditions = new System.Collections.Generic.List<string>();
                    return ExpansionSaveState.Current.UnlockedPermanentAdditions;
                },
                savePersistence: ExpansionSaveState.Save);

            RegisterCustomVoidSafetyZones();
        }

        private static void RegisterCustomVoidSafetyZones()
        {
            BluePrinceFramework.Player.VoidSafetyNet.RegisterZone(new BluePrinceFramework.Player.VoidSafetyZone
            {
                Id = "Reddington",
                MinValidY = 44.0f,
                IsPlayerInZone = pos => World.ReddingtonZoneController.IsInReddington,
                FallbackSpawn = World.ReddingtonZoneController.ReddingtonOrigin + new UnityEngine.Vector3(0f, 1.5f, 4.0f),
                EnsureSurfaceReadyOnRecovery = false
            });
            BluePrinceFramework.Player.VoidSafetyNet.RegisterZone(new BluePrinceFramework.Player.VoidSafetyZone
            {
                Id = "OrindianB2",
                MinValidY = -38.0f,
                IsPlayerInZone = pos => Orindia.OrindianCastleGrid.IsPlayerInOrindianCastle,
                FallbackSpawn = new UnityEngine.Vector3(170.0f, -24.5f, 15.0f),
                EnsureSurfaceReadyOnRecovery = false
            });
            BluePrinceFramework.Player.VoidSafetyNet.RegisterZone(new BluePrinceFramework.Player.VoidSafetyZone
            {
                Id = "Belvedere",
                MinValidY = -6.0f,
                IsPlayerInZone = pos => pos.z >= 99.0f && pos.z <= 135.0f && pos.x >= 6.0f && pos.x <= 64.0f && pos.y > -12.0f,
                FallbackSpawn = new UnityEngine.Vector3(35.0f, 1.2f, 108.0f),
                RequireSafeAnchorAboveMinY = true,
                EnsureSurfaceReadyOnRecovery = true
            });
            // Note: East Garden is intentionally NOT registered as a surface AABB VoidSafetyZone because
            // the vanilla Basement (Powerbox, Bookslide, Elevator Call Button, Pullers/Lifters at
            // X=[62..75], Z=[20..55], Y=[-11..-7]) and Grounds Tunnel sit directly beneath it.
            // East Garden relies on its solid colliders plus VoidSafetyNet's GlobalAbyssMinY (-90m)
            // fallback back to the player's last grounded safe position.
        }

        public void OnDayStarted(int dayNumber)
        {
            _tattooPromotedForScene = false;
            ExpansionSceneCache.Reset();
            BluePrinceFramework.Player.PlayerControlService.ResetForNewDay();
            BluePrinceFramework.Player.PlayerInventoryService.Reset();
            BluePrinceFramework.Assets.BequestMaterialLibrary.Reset();
            ExpansionSaveState.SyncForCurrentSlot();
            if (!BluePrinceFramework.Persistence.QuickSaveRuntimeGate.IsQuickLoadActive)
            {
                if (ExpansionSaveState.IsSlotLoaded && dayNumber > 0)
                {
                    SigilManager.PromoteTomorrowTattooBonusForDay(dayNumber);
                    _tattooPromotedForScene = true;
                }
                SigilManager.ResetDailyLock(clearMorningLoadout: true);
            }
            else
            {
                SigilManager.ResetDailyLock(clearMorningLoadout: false);
            }
        }

        public void OnSceneExited()
        {
            _tattooPromotedForScene = false;
            ExpansionSaveState.ResetLoadedSlot();
            ExpansionSceneCache.Reset();
            BluePrinceFramework.Player.PlayerControlService.ResetForNewDay();
            BluePrinceFramework.Player.PlayerInventoryService.Reset();
            BluePrinceFramework.Assets.BequestMaterialLibrary.Reset();
            SigilManager.ResetDailyLock();
        }

        public void OnUpdate(float unscaledDeltaTime)
        {
            // O(1) immediate return once _loadedSlot > 0; catches rare frame-1 slot load delays.
            ExpansionSaveState.SyncForCurrentSlot();
        }

        public void OnSlowTick()
        {
            if (!_tattooPromotedForScene &&
                ExpansionSaveState.IsSlotLoaded &&
                !BluePrinceFramework.Persistence.QuickSaveRuntimeGate.IsQuickLoadActive)
            {
                int liveDay = BluePrinceRooms.GameBridge.Day();
                if (liveDay > 0)
                {
                    SigilManager.PromoteTomorrowTattooBonusForDay(liveDay);
                    _tattooPromotedForScene = true;
                }
            }

            SigilManager.CheckDraftLock();
        }
    }

    /// <summary>
    /// Deterministic UI host module (runs in <see cref="ModuleStage.UiAndRegistries"/> before
    /// all gameplay modules) so <see cref="NativeBlueprintUi"/> and <see cref="World.NativeItemFoundShowcase"/>
    /// no longer piggyback on unrelated feature controllers.
    /// </summary>
    internal sealed class NativeUiHostModule : IModModule, IDayLifecycle, ITickable
    {
        public string Id => "bp.expansion.native_ui_host";
        public ModuleStage Stage => ModuleStage.UiAndRegistries;
        public int OrderInStage => -50;

        public void Initialize(IModContext ctx)
        {
            BluePrinceFramework.UI.CursorArbitrator.IsModalActiveProvider = () => NativeBlueprintUi.HasActiveModal;
            BluePrinceFramework.UI.CursorArbitrator.IsBlueprintVisibleProvider = () => NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen();

            var interactions = BluePrinceFramework.Interaction.WorldInteractionService.Instance;
            interactions.AddInteractionBlocker(() => NativeBlueprintUi.HasActiveModal);
            interactions.AddInteractionBlocker(() => NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen());
            interactions.AddInteractionBlocker(() => World.NativeDocumentHelper.IsDocumentOpen());
            interactions.AddInteractionBlocker(() => World.NativeItemFoundShowcase.IsActive);
            interactions.AddInteractionBlocker(() => World.MementoFoundShowcase.IsActive);
            interactions.AddInteractionBlocker(() => World.NativeFoundFloorplanMenu.IsOpen);
            interactions.AddInteractionBlocker(() => World.PermanentUnlockManager.IsSequenceRunning);
            interactions.AddInteractionBlocker(() => World.FurnaceBaronCrestController.IsActiveSequence);
            interactions.AddInteractionBlocker(() => World.OrindaMinecartNookController.IsRideActive);
            interactions.AddInteractionBlocker(() => Powers.EpilogueDraftController.IsSequenceActive);
        }

        public void OnDayStarted(int dayNumber)
        {
            NativeBlueprintUi.ResetForNewDay();
            World.NativeItemFoundShowcase.Reset();
        }

        public void OnSceneExited()
        {
            NativeBlueprintUi.ResetForNewDay();
            World.NativeItemFoundShowcase.Reset();
        }

        public void OnUpdate(float unscaledDeltaTime)
        {
            NativeBlueprintUi.Tick();
            World.NativeItemFoundShowcase.Tick();
        }
    }
}
