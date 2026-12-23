using System;
using System.Collections.Generic;
using BluePrinceFramework.Scene;
using Il2Cpp;
using UnityEngine;

namespace BluePrinceFramework.Rooms
{
    /// <summary>
    /// Game-agnostic service for querying and mutating Blue Prince's active daily draft pool
    /// (<c>/__SYSTEM/The Room Engines</c>, <c>/__SYSTEM/THE DRAFT/PLAN PICKER</c>, and
    /// <see cref="RoomDraftHelper"/>).
    /// </summary>
    public static class DraftPoolService
    {
        /// <summary>
        /// Broad positional draft lists covering front, center, corners, and east/west edge-pierce slots.
        /// Note: Blue Prince's <c>PLAN MANAGEMENT</c> (<c>Remove from Plan Categories</c>) removes 1 entry
        /// per list when a room is drafted — inject 1 copy for a normal single-draft room.
        /// </summary>
        public static readonly string[] DefaultActiveDraftLists =
        {
            "FRONT - Tier 1",
            "CENTER - Tier 1",
            "CENTER - Tier 2",
            "CORNER - Tier 1",
            "EDGEPIERCE EAST",
            "EDGEPIERCE WEST"
        };

        /// <summary>Standard zero-gem front/center draft lists.</summary>
        public static readonly string[] StandardFreeDraftLists =
        {
            "FRONT - Tier 1",
            "CENTER - Tier 1",
            "CENTER - Tier 2"
        };

        /// <summary>Standard gem-cost front/center draft lists.</summary>
        public static readonly string[] StandardGemDraftLists =
        {
            "FRONT - Tier 1 G",
            "CENTER - Tier 1 G",
            "CENTER - Tier 2 G"
        };

        /// <summary>
        /// Resolves a room engine GameObject under <c>/__SYSTEM/The Room Engines</c> by exact or
        /// case-insensitive name without scanning the global scene.
        /// </summary>
        public static GameObject FindRoomEngine(string roomName)
        {
            if (string.IsNullOrWhiteSpace(roomName)) return null;
            var enginesRoot = GameSceneCache.GetRoomEngines();
            if (enginesRoot == null) return null;

            Transform rootTf = enginesRoot.transform;
            string trimmed = roomName.Trim();
            var direct = rootTf.Find(trimmed.ToUpperInvariant()) ?? rootTf.Find(trimmed);
            if (direct != null) return direct.gameObject;

            for (int i = 0; i < rootTf.childCount; i++)
            {
                var ch = rootTf.GetChild(i);
                if (ch != null && string.Equals(ch.name, trimmed, StringComparison.OrdinalIgnoreCase))
                    return ch.gameObject;
            }
            return null;
        }

        /// <summary>
        /// Looks up a child <see cref="PlayMakerArrayListProxy"/> under <c>/__SYSTEM/THE DRAFT/PLAN PICKER</c>.
        /// </summary>
        public static PlayMakerArrayListProxy GetPickerListProxy(string listName)
        {
            if (string.IsNullOrWhiteSpace(listName)) return null;
            var planPicker = GameSceneCache.GetPlanPicker();
            if (planPicker == null) return null;

            var tf = planPicker.transform.Find(listName);
            return tf != null ? tf.GetComponent<PlayMakerArrayListProxy>() : null;
        }

        /// <summary>
        /// Sets <c>POOL REMOVAL</c> on all <see cref="PlayMakerFSM"/>s of <paramref name="roomEngine"/>,
        /// and calls <see cref="RoomDraftHelper.UnignoreRoom"/> when <paramref name="removed"/> is false.
        /// </summary>
        public static void SetPoolRemoval(GameObject roomEngine, bool removed)
        {
            if (roomEngine == null) return;

            var fsms = roomEngine.GetComponents<PlayMakerFSM>();
            for (int i = 0; i < fsms.Length; i++)
            {
                var poolRem = fsms[i]?.FsmVariables?.FindFsmBool("POOL REMOVAL");
                if (poolRem != null && poolRem.Value != removed)
                    poolRem.Value = removed;
            }

            if (!removed)
            {
                var helper = GameSceneCache.GetRoomDraftHelper();
                if (helper != null)
                {
                    try { helper.UnignoreRoom(roomEngine); }
                    catch { /* non-fatal */ }
                }
            }
        }

        /// <summary>
        /// Ensures a room engine is eligible for drafting today (clears <c>POOL REMOVAL</c> and unignores it
        /// in <see cref="RoomDraftHelper"/>).
        /// </summary>
        public static void EnsureRoomEligibleForDraft(GameObject roomEngine)
        {
            SetPoolRemoval(roomEngine, removed: false);
        }

        /// <summary>
        /// Injects <paramref name="copies"/> copy(ies) of the named room engine into the active
        /// <c>PLAN PICKER</c> lists (defaults to <see cref="DefaultActiveDraftLists"/>).
        /// Clears <c>POOL REMOVAL</c> and unignores the room before adding.
        /// Returns the number of lists that received at least one entry.
        /// </summary>
        public static int AddRoomCopies(
            string roomName,
            int copies = 1,
            IReadOnlyList<string> targetLists = null,
            bool allowDuplicates = true)
        {
            if (string.IsNullOrWhiteSpace(roomName) || copies <= 0) return 0;

            var roomEngine = FindRoomEngine(roomName);
            if (roomEngine == null)
            {
                FrameworkCore.Log.Warning($"[DraftPoolService] Could not find room engine '{roomName}' to inject.");
                return 0;
            }

            return AddRoomCopies(roomEngine, copies, targetLists, allowDuplicates);
        }

        /// <summary>
        /// Injects <paramref name="copies"/> copy(ies) of <paramref name="roomEngine"/> into the specified
        /// <c>PLAN PICKER</c> lists (defaults to <see cref="DefaultActiveDraftLists"/>).
        /// Clears <c>POOL REMOVAL</c> and unignores the room before adding.
        /// Returns the number of lists that received at least one entry.
        /// </summary>
        public static int AddRoomCopies(
            GameObject roomEngine,
            int copies = 1,
            IReadOnlyList<string> targetLists = null,
            bool allowDuplicates = true)
        {
            if (roomEngine == null || copies <= 0) return 0;

            EnsureRoomEligibleForDraft(roomEngine);

            var planPicker = GameSceneCache.GetPlanPicker();
            if (planPicker == null)
            {
                FrameworkCore.Log.Warning($"[DraftPoolService] '/__SYSTEM/THE DRAFT/PLAN PICKER' not found; cannot inject '{roomEngine.name}'.");
                return 0;
            }

            IReadOnlyList<string> lists = targetLists ?? DefaultActiveDraftLists;
            int updatedLists = 0;
            Transform pickerTf = planPicker.transform;

            for (int i = 0; i < lists.Count; i++)
            {
                string listName = lists[i];
                if (string.IsNullOrEmpty(listName)) continue;

                var listTf = pickerTf.Find(listName);
                var px = listTf != null ? listTf.GetComponent<PlayMakerArrayListProxy>() : null;
                var al = px != null ? px.arrayList : null;
                if (al == null) continue;

                if (!allowDuplicates && ContainsEngine(al, roomEngine))
                    continue;

                for (int c = 0; c < copies; c++)
                    al.Add(roomEngine);
                updatedLists++;
            }

            return updatedLists;
        }

        /// <summary>
        /// Adds <paramref name="roomEngine"/> to a single <c>PLAN PICKER</c> list (such as a positional deck
        /// or <c>RARITY BUMP MAJOR</c>). Does not mutate <c>POOL REMOVAL</c>.
        /// Returns true if an entry was added.
        /// </summary>
        public static bool AddEngineToPickerList(string listName, GameObject roomEngine, bool allowDuplicate = false)
        {
            if (string.IsNullOrWhiteSpace(listName) || roomEngine == null) return false;
            var px = GetPickerListProxy(listName);
            var al = px != null ? px.arrayList : null;
            if (al == null) return false;

            if (!allowDuplicate && ContainsEngine(al, roomEngine))
                return false;

            al.Add(roomEngine);
            return true;
        }

        /// <summary>
        /// Removes all occurrences of <paramref name="roomEngine"/> from a single <c>PLAN PICKER</c> list.
        /// Returns true if at least one entry was removed.
        /// </summary>
        public static bool RemoveEngineFromPickerList(string listName, GameObject roomEngine)
        {
            if (string.IsNullOrWhiteSpace(listName) || roomEngine == null) return false;
            var px = GetPickerListProxy(listName);
            var al = px != null ? px.arrayList : null;
            if (al == null) return false;

            return RemoveAllEntries(al, roomEngine) > 0;
        }

        /// <summary>
        /// Removes all occurrences of the named room from the specified <c>PLAN PICKER</c> lists
        /// (defaults to <see cref="DefaultActiveDraftLists"/>), optionally setting <c>POOL REMOVAL = true</c>.
        /// Returns the number of lists modified.
        /// </summary>
        public static int RemoveRoom(
            string roomName,
            IReadOnlyList<string> targetLists = null,
            bool setPoolRemoval = false)
        {
            var roomEngine = FindRoomEngine(roomName);
            if (roomEngine == null) return 0;
            return RemoveRoom(roomEngine, targetLists, setPoolRemoval);
        }

        /// <summary>
        /// Removes all occurrences of <paramref name="roomEngine"/> from the specified <c>PLAN PICKER</c> lists
        /// (defaults to <see cref="DefaultActiveDraftLists"/>), optionally setting <c>POOL REMOVAL = true</c>.
        /// Returns the number of lists modified.
        /// </summary>
        public static int RemoveRoom(
            GameObject roomEngine,
            IReadOnlyList<string> targetLists = null,
            bool setPoolRemoval = false)
        {
            if (roomEngine == null) return 0;

            if (setPoolRemoval)
                SetPoolRemoval(roomEngine, removed: true);

            var planPicker = GameSceneCache.GetPlanPicker();
            if (planPicker == null) return 0;

            IReadOnlyList<string> lists = targetLists ?? DefaultActiveDraftLists;
            int modifiedLists = 0;
            Transform pickerTf = planPicker.transform;

            for (int i = 0; i < lists.Count; i++)
            {
                string listName = lists[i];
                if (string.IsNullOrEmpty(listName)) continue;

                var listTf = pickerTf.Find(listName);
                var px = listTf != null ? listTf.GetComponent<PlayMakerArrayListProxy>() : null;
                var al = px != null ? px.arrayList : null;
                if (al == null) continue;

                if (RemoveAllEntries(al, roomEngine) > 0)
                    modifiedLists++;
            }

            return modifiedLists;
        }

        /// <summary>Counts how many copies of <paramref name="roomName"/> currently exist in <paramref name="listName"/>.</summary>
        public static int CountRoomCopies(string roomName, string listName)
        {
            var roomEngine = FindRoomEngine(roomName);
            return roomEngine != null ? CountRoomCopies(roomEngine, listName) : 0;
        }

        /// <summary>Counts how many copies of <paramref name="roomEngine"/> currently exist in <paramref name="listName"/>.</summary>
        public static int CountRoomCopies(GameObject roomEngine, string listName)
        {
            if (roomEngine == null || string.IsNullOrWhiteSpace(listName)) return 0;
            var px = GetPickerListProxy(listName);
            var al = px != null ? px.arrayList : null;
            if (al == null) return 0;

            IntPtr targetPtr = roomEngine.Pointer;
            int count = 0;
            for (int i = 0; i < al.Count; i++)
            {
                var item = al[i];
                if (item != null && item.Pointer == targetPtr)
                    count++;
            }
            return count;
        }

        /// <summary>Counts total copies of <paramref name="roomName"/> across all specified lists (defaults to <see cref="DefaultActiveDraftLists"/>).</summary>
        public static int CountRoomCopiesAcross(string roomName, IReadOnlyList<string> targetLists = null)
        {
            var roomEngine = FindRoomEngine(roomName);
            if (roomEngine == null) return 0;

            IReadOnlyList<string> lists = targetLists ?? DefaultActiveDraftLists;
            int total = 0;
            for (int i = 0; i < lists.Count; i++)
                total += CountRoomCopies(roomEngine, lists[i]);
            return total;
        }

        private static bool ContainsEngine(Il2CppSystem.Collections.ArrayList al, GameObject roomEngine)
        {
            IntPtr targetPtr = roomEngine.Pointer;
            for (int i = 0; i < al.Count; i++)
            {
                var item = al[i];
                if (item != null && item.Pointer == targetPtr)
                    return true;
            }
            return false;
        }

        private static int RemoveAllEntries(Il2CppSystem.Collections.ArrayList al, GameObject roomEngine)
        {
            IntPtr targetPtr = roomEngine.Pointer;
            int removed = 0;
            for (int i = al.Count - 1; i >= 0; i--)
            {
                var item = al[i];
                if (item != null && item.Pointer == targetPtr)
                {
                    al.RemoveAt(i);
                    removed++;
                }
            }
            return removed;
        }
    }
}
