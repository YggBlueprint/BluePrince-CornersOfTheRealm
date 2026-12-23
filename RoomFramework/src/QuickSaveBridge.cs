#if HAS_QUICKSAVE
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using BluePrinceFramework.Hosting;
using BluePrinceFramework.Persistence;
using BluePrinceFramework.Player;
using BluePrinceFramework.World;
using YggBpQuickSave.Api;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BluePrinceRooms
{
    /// <summary>
    /// Optional YggBpQuickSave.Api bridge for BluePrinceRooms &amp; BluePrinceFramework.
    /// Never JIT-loaded unless YggBp-QuickSave.dll is present in Mods/.
    /// </summary>
    internal static class QuickSaveBridge
    {
        private sealed class RoomInstancePayload
        {
            public bool AlreadyEntered { get; set; }
            public int UpgradeLevel { get; set; }
            public List<int> OnceExecutedIndices { get; set; }
        }

        private sealed class FrameworkPayload
        {
            public Dictionary<string, int> UpgradeLevels { get; set; }
            public Dictionary<string, int> TimesPlaced { get; set; }
            public List<string> UnlockedRooms { get; set; }
            public List<string> SeededRoomsToday { get; set; }
        }

        private static bool _registered;

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Register()
        {
            if (_registered) return;
            _registered = true;

            QuickSaveRuntimeGate.RegisterExternalQuickLoadProbe(
                () => YggBpQuickSave.MainMenuManager.ShouldLoadQuicksave || YggBpQuickSave.UI.SafetyGuard.QuickLoadInProgress);

            QuickSaveApi.RegisterRoomProvider(new RoomsProvider());
            QuickSaveApi.RegisterContributor(new RoomsContributor());

            QuickSaveApi.OnBeforeQuickLoad += HandleBeforeQuickLoad;
            QuickSaveApi.OnAfterQuickLoad += HandleAfterQuickLoad;
            QuickSaveApi.OnDayCommitted += HandleDayCommitted;

            // Snapshot & restore all registered SlotSaveStore mod save envelopes (including blueprince.rooms.json & blueprince.expansion.json)
            foreach (var modId in SlotSaveStore.Instance.RegisteredModIds)
            {
                QuickSaveApi.RegisterSideFile(modId, SlotSaveStore.GetRelativeSideFileTemplate(modId));
            }

            Core.Log.Msg("[BluePrinceRooms] Registered YggBpQuickSave.Api bridge (IRoomProvider + IQuickSaveContributor + lifecycle hooks + side files).");
        }

        private static void HandleBeforeQuickLoad(QuickSaveContext ctx)
        {
            QuickSaveRuntimeGate.SetQuickLoadInProgress(true);
            WorldZoneService.PrepareForQuickLoad();
            PlayerInventoryService.Reset();
            // Reload SlotSaveStore from the restored disk side files as a clean baseline before
            // mod contributors import any mid-day staged state from the QuickSave payload.
            RoomsSaveState.ResetCache();
            SlotSaveStore.Instance.ReloadAllFromDisk();
        }

        private static void HandleAfterQuickLoad(QuickSaveContext ctx)
        {
            PlayerInventoryService.Reset();
            RoomRuntimeController.Instance.SyncAfterQuickLoad();
            ModHostController.Instance.SyncExistingRoomsWithoutNotify();
            QuickSaveRuntimeGate.SetQuickLoadInProgress(false);
        }

        private static void HandleDayCommitted(int slot, int day)
        {
            QuickSaveRuntimeGate.CommitDayNow($"QuickSaveApi.OnDayCommitted(slot={slot},day={day})");
        }

        private sealed class RoomsProvider : IRoomProvider
        {
            public string OwnerModId => "BluePrinceRooms";

            public bool CanHandleRoom(string engineName)
                => RoomRegistry.ByEngine(engineName) != null;

            public int GetCurrentUpgradeLevel(string engineName)
                => RoomRegistry.ByEngine(engineName)?.Level ?? 0;

            public GameObject SpawnRoomForQuickLoad(SavedRoomInfo info, Transform roomSpawnPoolsParent)
            {
                var custom = RoomRegistry.ByEngine(info.EngineName);
                if (custom == null || custom.Template == null) return null;

                var instance = Object.Instantiate(custom.Template, roomSpawnPoolsParent);
                instance.name = custom.TemplateName + "(Clone)";
                return instance;
            }

            public string CaptureRoomInstance(Transform roomRoot, SavedRoomInfo info)
            {
                var custom = RoomRegistry.ByEngine(info.EngineName);
                var payload = new RoomInstancePayload
                {
                    AlreadyEntered = RoomRuntimeController.Instance.WasEntered(roomRoot),
                    UpgradeLevel = custom?.Level ?? info.UpgradeLevelAtDraft,
                    OnceExecutedIndices = RoomRuntimeController.Instance.CaptureOnceExecutedIndices(custom, roomRoot)
                };
                return JsonSerializer.Serialize(payload);
            }

            public void RestoreRoomInstance(Transform roomRoot, string json, SavedRoomInfo info)
            {
                var custom = RoomRegistry.ByEngine(info.EngineName);
                if (custom == null || roomRoot == null) return;

                bool alreadyEntered = false;
                List<int> onceIndices = null;
                if (!string.IsNullOrEmpty(json))
                {
                    try
                    {
                        var payload = JsonSerializer.Deserialize<RoomInstancePayload>(json);
                        if (payload != null)
                        {
                            alreadyEntered = payload.AlreadyEntered;
                            onceIndices = payload.OnceExecutedIndices;
                            if (custom.HasUpgrades && payload.UpgradeLevel >= 0 && payload.UpgradeLevel <= 3 && payload.UpgradeLevel != custom.Level)
                            {
                                custom.Level = payload.UpgradeLevel;
                                custom.ApplyLevel();
                            }
                        }
                    }
                    catch { }
                }

                RoomRuntimeController.Instance.MarkQuickLoadedRoom(custom, roomRoot, alreadyEntered, onceIndices);
            }
        }

        private sealed class RoomsContributor : IQuickSaveContributor
        {
            public string Id => "BluePrinceRooms.Core";
            public int SchemaVersion => 2;
            public int LoadPriority => 250;

            public bool CanSave(QuickSaveContext ctx, out string blockReason)
            {
                if (UpgradeTerminalApi.HasActiveOffer)
                {
                    blockReason = "Finish Upgrade Disk selection before QuickSaving.";
                    return false;
                }
                blockReason = string.Empty;
                return true;
            }

            public string CaptureState(QuickSaveContext ctx)
            {
                var payload = new FrameworkPayload
                {
                    UpgradeLevels = UpgradeSystem.CaptureStagedLevels(),
                    TimesPlaced = UpgradeSystem.CaptureStagedPlaced(),
                    UnlockedRooms = RoomLogicApi.ExportStagedUnlocks(),
                    SeededRoomsToday = RoomRegistry.CaptureSeededToday().ToList()
                };
                return JsonSerializer.Serialize(payload);
            }

            public void RestoreState(string json, int savedSchemaVersion, QuickSaveContext ctx)
            {
                if (savedSchemaVersion >= 2 && !string.IsNullOrEmpty(json))
                {
                    try
                    {
                        var payload = JsonSerializer.Deserialize<FrameworkPayload>(json);
                        if (payload != null)
                        {
                            UpgradeSystem.RestoreStagedState(payload.UpgradeLevels, payload.TimesPlaced);
                            if (payload.UnlockedRooms != null)
                                RoomLogicApi.ImportStagedUnlocks(payload.UnlockedRooms);
                            if (payload.SeededRoomsToday != null)
                                RoomRegistry.RestoreSeededToday(payload.SeededRoomsToday);
                            RoomRegistry.RefreshDraftAvailability();
                            return;
                        }
                    }
                    catch (Exception ex)
                    {
                        Core.Log.Warning($"[BluePrinceRooms] Failed restoring v{savedSchemaVersion} QuickSave payload: {ex.Message}");
                    }
                }

                // Fallback: SideFileSnapshotter restored blueprince.rooms.json via SlotSaveStore
                RoomsSaveState.ResetCache();
                UpgradeSystem.ReadSlotState();
                RoomRegistry.RefreshDraftAvailability();
            }
        }
    }
}
#endif
