#if HAS_QUICKSAVE
using System;
using System.Runtime.CompilerServices;
using System.Text.Json;
using BluePrinceExpansion.Chess;
using BluePrinceExpansion.Powers;
using BluePrinceExpansion.Quests;
using BluePrinceExpansion.Rooms;
using BluePrinceExpansion.World;
using BluePrinceFramework.Persistence;
using BluePrinceFramework.World;
using YggBpQuickSave.Api;

namespace BluePrinceExpansion.QuickSave
{
    /// <summary>
    /// Optional <c>YggBpQuickSave.Api</c> bridge for Corners of the Realm (<c>BluePrinceExpansion.dll</c>).
    /// Never JIT-loaded unless <c>YggBp-QuickSave.dll</c> is installed.
    ///
    /// Coordinates:
    /// - Safety vetoes (<c>CanSave</c>) during cutscenes, custom modals, and WIP Orindian B2 zone;
    /// - Full Reddington isolated-zone QuickSave &amp; QuickLoad (temporarily lifting Mount Holly isolation
    ///   around capture so Manor rooms/colliders/cullers snapshot cleanly, building Reddington colliders
    ///   in Phase 3 before PlayerManager warps, and isolating Manor cleanly in OnAfterQuickLoad);
    /// - Suspending temporary 0-Gem waivers (Red Queen &amp; Botanical Gift Shop) and Belvedere's Antechamber
    ///   hide during capture so QuickSave never bakes transient overrides permanently;
    /// - Full transactional staged <see cref="SlotSaveStore"/> envelope + per-day runtime state snapshot/restore.
    /// </summary>
    internal static class ExpansionQuickSaveBridge
    {
        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = false
        };

        private static bool _registered;
        private static bool _liftedManorIsolationForReddingtonSave;
        private static ExpansionQuickSavePayload _pendingPostLoadPayload;

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Register()
        {
            if (_registered) return;
            _registered = true;

            QuickSaveRuntimeGate.RegisterExternalQuickLoadProbe(
                () => YggBpQuickSave.MainMenuManager.ShouldLoadQuicksave || YggBpQuickSave.UI.SafetyGuard.QuickLoadInProgress);

            QuickSaveApi.RegisterContributor(new ExpansionContributor());
            QuickSaveApi.OnBeforeQuickSave += HandleBeforeQuickSave;
            QuickSaveApi.OnAfterQuickSave += HandleAfterQuickSave;
            QuickSaveApi.OnBeforeQuickLoad += HandleBeforeQuickLoad;
            QuickSaveApi.OnAfterQuickLoad += HandleAfterQuickLoad;

            ExpansionCore.Log.Msg("[BluePrinceExpansion] Registered YggBpQuickSave.Api bridge (IQuickSaveContributor + Reddington + lifecycle hooks).");
        }

        private static void HandleBeforeQuickSave(QuickSaveContext ctx)
        {
            _liftedManorIsolationForReddingtonSave = false;

            // 1. Undo temporary GEM COST = 0 waivers before QuickSave's RoomEngineStateOverride snapshots Room Engines
            RedChessRewardsController.SuspendTemporaryWaiversForQuickSave();
            YellowShopUpgrades.SuspendTemporaryWaiversForQuickSave();

            // 2. Undo Belvedere's temporary Antechamber shell hide before WorldStreamingManager captures /ROOMS/Antechamber
            BelvedereController.SuspendAntechamberHideForQuickSave();

            // 3. If standing in Reddington, temporarily restore Mount Holly Manor cullers/colliders/lights
            //    (same frame, no render between Before/After) so QuickSave snapshots the real Manor state!
            if (WorldZoneService.IsZoneActive(WorldZoneIds.Reddington))
            {
                _liftedManorIsolationForReddingtonSave = WorldZoneService.TemporaryLiftManorIsolationForQuickSave();
            }
        }

        private static void HandleAfterQuickSave(QuickSaveContext ctx)
        {
            // Restore Reddington isolation & atmosphere if lifted during capture (e.g. non-quit QuickSave)
            if (_liftedManorIsolationForReddingtonSave)
            {
                _liftedManorIsolationForReddingtonSave = false;
                WorldZoneService.RestoreManorIsolationAfterQuickSave();
                ReddingtonZoneController.ReapplyAtmosphereAfterQuickSave();
            }

            BelvedereController.ResumeAntechamberHideAfterQuickSave();
            YellowShopUpgrades.ResumeTemporaryWaiversAfterQuickSave();
            RedChessRewardsController.ResumeTemporaryWaiversAfterQuickSave();
        }

        private static void HandleBeforeQuickLoad(QuickSaveContext ctx)
        {
            _pendingPostLoadPayload = null;
            NativeBlueprintUi.ResetForNewDay();
            CustomZoneTransitionController.SuppressNextStepDeduction(4.5f);
            RedChessRewardsController.SuspendTemporaryWaiversForQuickSave();
            YellowShopUpgrades.SuspendTemporaryWaiversForQuickSave();
        }

        private static void HandleAfterQuickLoad(QuickSaveContext ctx)
        {
            var payload = _pendingPostLoadPayload;
            _pendingPostLoadPayload = null;

            try
            {
                // 1. If the QuickSave was taken inside Reddington, transition cleanly via WorldZoneService NOW
                //    (after Phase 4 finished settling Mount Holly Manor & placed player grounded in Reddington,
                //    while still behind LoadScreenMask's black curtain!).
                if (payload?.Reddington != null && payload.Reddington.IsInReddington)
                {
                    ReddingtonZoneController.FinalizeInReddingtonAfterQuickLoad(payload.Reddington);
                }

                // 2. Sync custom zone HUD without deducting a spurious step for the QuickLoad warp
                CustomZoneTransitionController.SyncZoneAtCurrentPlayerPosWithoutStep();

                // 3. Re-sync custom Blueprint inventory icons (Furnace Key, Moon Shards, Moon-Silver Dagger, Carbon Paper)
                CustomInventoryIconRegistry.ForceResyncAll();

                // 4. Refresh live UI, board visuals, Chapel Hewam, Kitchen counters, waivers, and exterior caches
                TravelMementoDisplay.RefreshAfterQuickLoad();
                ExpandedChessManager.RefreshAfterQuickLoad();
                YellowShopUpgrades.RefreshAfterQuickLoad();
                RedChessRewardsController.ResumeTemporaryWaiversAfterQuickSave();
                VerraSacredChapel.RefreshAfterQuickLoad();
                BelvedereController.RefreshAfterQuickLoad();
                ExteriorVisibilityCoordinator.ResetRoomCachesAfterQuickLoad();
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[ExpansionQuickSaveBridge] HandleAfterQuickLoad error: {ex}");
            }
        }

        private sealed class ExpansionContributor : IQuickSaveContributor
        {
            public string Id => "BluePrinceExpansion.Core";
            public int SchemaVersion => 1;
            public int LoadPriority => 300;

            public bool CanSave(QuickSaveContext ctx, out string blockReason)
            {
                if (WorldZoneService.IsZoneActive(WorldZoneIds.OrindianRuins))
                {
                    blockReason = "Return to the Manor before QuickSaving.";
                    return false;
                }
                if (NativeBlueprintUi.HasActiveModal)
                {
                    blockReason = "Close the current menu before QuickSaving.";
                    return false;
                }
                if (PermanentUnlockManager.IsSequenceRunning ||
                    FurnaceBaronCrestController.IsActiveSequence ||
                    OrindaMinecartNookController.IsRideActive ||
                    NuanceParaglider.IsAirDropActive ||
                    EpilogueDraftController.IsSequenceActive ||
                    ReddingtonZoneController.IsDriveSequenceActive ||
                    EastGardenMaryRewardController.IsSequenceActive ||
                    InterrogationRoomLogic.IsPadlockOpen)
                {
                    blockReason = "Finish the current sequence before QuickSaving.";
                    return false;
                }

                blockReason = string.Empty;
                return true;
            }

            public string CaptureState(QuickSaveContext ctx)
            {
                var payload = new ExpansionQuickSavePayload
                {
                    SlotStoreEnvelopeJson = SlotSaveStore.Instance.ExportModEnvelopeJson(ExpansionCore.ModId)
                };

                // 1. Sigils & Powers
                SigilManager.CaptureQuickSave(payload.Sigils);
                ArchitectsCarbonPaper.CaptureQuickSave(payload.Powers);
                BaronCrestCommission.CaptureQuickSave(payload.Powers);
                CoraricaPermafrost.CaptureQuickSave(payload.Powers);
                ErajaAlarmClock.CaptureQuickSave(payload.Powers);
                FennAriesEvidenceFolder.CaptureQuickSave(payload.Powers);
                NuanceParaglider.CaptureQuickSave(payload.Powers);
                OrindaMinecartPass.CaptureQuickSave(payload.Powers);
                VerraSacredChapel.CaptureQuickSave(payload.Powers);

                // 2. Weather, Mora-Jai & Snowglobe
                MoraJaiHouseManager.CaptureQuickSave(payload.WeatherAndMoraJai);
                ReddingtonSnowglobeController.CaptureQuickSave(payload.WeatherAndMoraJai);
                WeatherAndGroundsController.CaptureQuickSave(payload.WeatherAndMoraJai);

                // 3. Expanded Chess & Red Chess Trials
                ExpandedChessManager.CaptureQuickSave(payload.Chess);
                RedChessRewardsController.CaptureQuickSave(payload.Chess);

                // 4. Yellow Shop Upgrades & Effects
                YellowShopUpgrades.CaptureQuickSave(payload.YellowShops);

                // 5. Reddington, Belvedere & Moon Dagger
                ReddingtonZoneController.CaptureQuickSave(payload.Reddington);
                BelvedereController.CaptureQuickSave(payload.Belvedere);
                MoonDaggerCrafting.CaptureQuickSave(payload.MoonDagger);

                // 6. World Controllers & Non-B2 Custom Rooms
                ReddingtonDeliveriesController.CaptureQuickSave(payload.WorldAndRooms);
                BlueMarigoldController.CaptureQuickSave(payload.WorldAndRooms);
                GardenersGraftController.CaptureQuickSave(payload.WorldAndRooms);
                EstateCatQuestController.CaptureQuickSave(payload.WorldAndRooms);
                FurnaceBaronCrestController.CaptureQuickSave(payload.WorldAndRooms);
                GalleryCriticPamphlets.CaptureQuickSave(payload.WorldAndRooms);
                EastGardenRosewaryRewardController.CaptureQuickSave(payload.WorldAndRooms);
                EastGardenHedgeMazeController.CaptureQuickSave(payload.WorldAndRooms);
                InterrogationRoomLogic.CaptureQuickSave(payload.WorldAndRooms);
                OasisLogic.CaptureQuickSave(payload.WorldAndRooms);
                LetztesJahrPressController.CaptureQuickSave(payload.WorldAndRooms);

                return JsonSerializer.Serialize(payload, JsonOpts);
            }

            public void RestoreState(string json, int savedSchemaVersion, QuickSaveContext ctx)
            {
                if (string.IsNullOrWhiteSpace(json)) return;

                ExpansionQuickSavePayload payload;
                try
                {
                    payload = JsonSerializer.Deserialize<ExpansionQuickSavePayload>(json, JsonOpts);
                }
                catch (Exception ex)
                {
                    ExpansionCore.Log.Error($"[ExpansionQuickSaveBridge] Failed deserializing v{savedSchemaVersion} payload: {ex}");
                    return;
                }
                if (payload == null) return;

                _pendingPostLoadPayload = payload;

                // 0. Import staged persistent state (ExpansionSaveData + YellowShopUpgrades) FIRST so every
                //    downstream subsystem restores against the exact QuickSave-time persistent state!
                if (!string.IsNullOrWhiteSpace(payload.SlotStoreEnvelopeJson))
                {
                    SlotSaveStore.Instance.ImportModEnvelopeJson(ExpansionCore.ModId, payload.SlotStoreEnvelopeJson, markDirty: true);
                }
                ExpansionSaveState.RebindFromStore();
                YellowShopUpgrades.ReloadPersistedStateFromStore();

                // 1. Sigils & Powers
                SigilManager.RestoreQuickSave(payload.Sigils);
                ArchitectsCarbonPaper.RestoreQuickSave(payload.Powers);
                BaronCrestCommission.RestoreQuickSave(payload.Powers);
                CoraricaPermafrost.RestoreQuickSave(payload.Powers);
                ErajaAlarmClock.RestoreQuickSave(payload.Powers);
                FennAriesEvidenceFolder.RestoreQuickSave(payload.Powers);
                NuanceParaglider.RestoreQuickSave(payload.Powers);
                OrindaMinecartPass.RestoreQuickSave(payload.Powers);
                VerraSacredChapel.RestoreQuickSave(payload.Powers);

                // 2. Weather, Mora-Jai, Snowglobe & West Spring Cistern (builds Pink Drought riverbed & Cistern colliders BEFORE Phase 4!)
                MoraJaiHouseManager.RestoreQuickSave(payload.WeatherAndMoraJai);
                ReddingtonSnowglobeController.RestoreQuickSave(payload.WeatherAndMoraJai);
                WeatherAndGroundsController.RestoreQuickSave(payload.WeatherAndMoraJai);
                WestSpringCisternController.SyncDrainedStateNow();

                // 3. Expanded Chess & Red Chess Trials
                ExpandedChessManager.RestoreQuickSave(payload.Chess);
                RedChessRewardsController.RestoreQuickSave(payload.Chess);

                // 4. Yellow Shop Upgrades & Effects
                YellowShopUpgrades.RestoreQuickSave(payload.YellowShops);

                // 5. Reddington (builds zone colliders BEFORE Phase 4 if IsInReddington), Belvedere & Moon Dagger
                ReddingtonZoneController.RestoreQuickSave(payload.Reddington);
                BelvedereController.RestoreQuickSave(payload.Belvedere);
                MoonDaggerCrafting.RestoreQuickSave(payload.MoonDagger);

                // 6. World Controllers & Non-B2 Custom Rooms
                ReddingtonDeliveriesController.RestoreQuickSave(payload.WorldAndRooms);
                BlueMarigoldController.RestoreQuickSave(payload.WorldAndRooms);
                GardenersGraftController.RestoreQuickSave(payload.WorldAndRooms);
                EstateCatQuestController.RestoreQuickSave(payload.WorldAndRooms);
                FurnaceBaronCrestController.RestoreQuickSave(payload.WorldAndRooms);
                GalleryCriticPamphlets.RestoreQuickSave(payload.WorldAndRooms);
                EastGardenRosewaryRewardController.RestoreQuickSave(payload.WorldAndRooms);
                EastGardenHedgeMazeController.RestoreQuickSave(payload.WorldAndRooms);
                InterrogationRoomLogic.RestoreQuickSave(payload.WorldAndRooms);
                OasisLogic.RestoreQuickSave(payload.WorldAndRooms);
                LetztesJahrPressController.RestoreQuickSave(payload.WorldAndRooms);

                ExpansionCore.DebugInfo(
                    $"[ExpansionQuickSaveBridge] Restored Corners of the Realm state (sigils={payload.Sigils?.ActiveSigils?.Count ?? 0}, " +
                    $"weather={(MoraJaiColor)(payload.WeatherAndMoraJai?.ActiveWeatherColor ?? 0)}, " +
                    $"redTrial='{payload.Chess?.ActiveRedTrialToday}', inReddington={payload.Reddington?.IsInReddington ?? false}).");
            }
        }
    }
}
#endif
