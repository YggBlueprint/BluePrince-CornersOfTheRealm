using System;
using BluePrinceFramework.Scene;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using Il2CppTMPro;
using UnityEngine;

namespace BluePrinceExpansion
{
    /// <summary>
    /// Compatibility facade delegating to <see cref="GameSceneCache"/> in BluePrinceFramework.
    /// Keeps all existing expansion callers source-compatible while sharing one unified scene cache
    /// across BluePrinceRooms, BluePrinceExpansion, and future mods.
    /// </summary>
    public static class ExpansionSceneCache
    {
        private static IntPtr _planPickerGridPtr;
        private static PlayMakerFSM _cachedPlanPickerFsm;
        private static IntPtr _planPickerDawnDoneGridPtr;

        public static void Reset()
        {
            GameSceneCache.Reset();
            _planPickerGridPtr = IntPtr.Zero;
            _cachedPlanPickerFsm = null;
            _planPickerDawnDoneGridPtr = IntPtr.Zero;
        }
        public static TMP_FontAsset GetHandScriptFont() => GameSceneCache.GetHandScriptFont();
        public static string GetCurrentRoomName() => GameSceneCache.GetCurrentRoomName();
        public static GameObject GetPlayerObject() => GameSceneCache.GetPlayerObject();
        public static Transform GetPlayerTransform() => GameSceneCache.GetPlayerTransform();
        public static Camera GetPlayerCamera() => GameSceneCache.GetPlayerCamera();

        /// <summary>
        /// Returns strictly the player's <c>FirstPersonCharacter</c> camera (never falling back to
        /// <see cref="Camera.main"/>, which Blue Prince temporarily switches to <c>UI OVERLAY CAM</c>
        /// while the Blueprint/Inventory menu is open). Use before mutating camera <c>clearFlags</c>,
        /// <c>backgroundColor</c>, or <c>SkyboxRenderer</c>.
        /// </summary>
        public static Camera GetFirstPersonCamera()
        {
            var player = GameSceneCache.GetPlayerObject();
            if (player == null) return null;
            var cam = GameSceneCache.GetPlayerCamera();
            return (cam != null && cam.transform.IsChildOf(player.transform)) ? cam : null;
        }
        public static GameObject GetRoomSpawnPools() => GameSceneCache.GetRoomSpawnPools();
        public static GameObject GetTerrainRoot() => GameSceneCache.GetTerrainRoot();
        public static GameObject GetUndergroundRoot() => GameSceneCache.GetUndergroundRoot();
        public static GameObject GetCandleRoom() => GameSceneCache.GetCandleRoom();
        public static GameObject GetEntranceHall() => GameSceneCache.GetEntranceHall();
        public static GameObject GetRoomEngines() => GameSceneCache.GetRoomEngines();
        public static GameObject GetPlanPicker() => GameSceneCache.GetPlanPicker();
        public static PlayMakerArrayListProxy GetInventoryPickedUpProxy() => GameSceneCache.GetInventoryPickedUpProxy();
        public static int GetCurrentRank() => GameSceneCache.GetCurrentRank();
        public static PlayMakerFSM GetPersistentFsm() => GameSceneCache.GetPersistentFsm();

        /// <summary>
        /// Returns the cached main PlayMakerFSM on <c>/__SYSTEM/THE DRAFT/PLAN PICKER</c>,
        /// automatically invalidated whenever <see cref="GridManager.Instance"/> changes.
        /// </summary>
        public static PlayMakerFSM GetPlanPickerFsm()
        {
            var gm = GridManager.Instance;
            IntPtr ptr = gm != null ? gm.Pointer : IntPtr.Zero;
            if (ptr != _planPickerGridPtr)
            {
                _planPickerGridPtr = ptr;
                _cachedPlanPickerFsm = null;
                _planPickerDawnDoneGridPtr = IntPtr.Zero;
            }
            if (_cachedPlanPickerFsm != null)
                return _cachedPlanPickerFsm;

            var go = GameSceneCache.GetPlanPicker();
            if (go != null)
                _cachedPlanPickerFsm = go.GetComponent<PlayMakerFSM>();
            return _cachedPlanPickerFsm;
        }

        /// <summary>
        /// Returns <c>true</c> once vanilla <c>/__SYSTEM/THE DRAFT/PLAN PICKER</c> has completed its
        /// entire dawn initialization chain (5s <c>State 1</c> wait -&gt; upgrades/additions -&gt;
        /// 2s <c>Axed Room 1</c> wait -&gt; <c>Axed Room 1..3</c> -&gt; <c>Repellent 1..3</c> -&gt;
        /// terminal <c>Repelled Room Total</c> or <c>State 3</c>).
        /// Latched per day so mid-day global transitions (The Pool, Greenhouse, etc.) never revert it.
        /// </summary>
        public static bool IsPlanPickerDawnSetupComplete()
        {
            var gm = GridManager.Instance;
            IntPtr ptr = gm != null ? gm.Pointer : IntPtr.Zero;
            if (ptr == IntPtr.Zero)
                return false;

            if (_planPickerDawnDoneGridPtr == ptr)
                return true;

            var fsm = GetPlanPickerFsm();
            if (fsm == null)
                return false;

            string st = fsm.ActiveStateName ?? "";
            if (string.Equals(st, "Repelled Room Total", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(st, "State 3", StringComparison.OrdinalIgnoreCase))
            {
                _planPickerDawnDoneGridPtr = ptr;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Marks <c>PLAN PICKER</c> dawn setup complete for the current <see cref="GridManager"/>
        /// instance (used after mid-day QuickLoad where <c>PLAN PICKER</c> may already sit in a
        /// post-dawn global-transition state such as <c>Pump Room Standard</c>).
        /// </summary>
        public static void MarkPlanPickerDawnSetupComplete()
        {
            var gm = GridManager.Instance;
            if (gm != null)
                _planPickerDawnDoneGridPtr = gm.Pointer;
        }

        /// <summary>
        /// Returns <c>true</c> if <paramref name="engineName"/> has had its Gem Cost permanently
        /// removed by either vanilla The Axe (<c>Axed Room 1..3</c> on <c>/Global Persitent Manager</c>)
        /// or Red Knight's bonus Axe uses (<see cref="ExpansionSaveData.BonusAxedRooms"/>).
        /// </summary>
        public static bool IsRoomEngineAxed(string engineName)
        {
            if (string.IsNullOrWhiteSpace(engineName))
                return false;

            string target = engineName.Trim();

            var persFsm = GetPersistentFsm();
            var vars = persFsm?.FsmVariables;
            if (vars != null)
            {
                string a1 = vars.FindFsmString("Axed Room 1")?.Value;
                if (!string.IsNullOrWhiteSpace(a1) && string.Equals(a1.Trim(), target, StringComparison.OrdinalIgnoreCase))
                    return true;
                string a2 = vars.FindFsmString("Axed Room 2")?.Value;
                if (!string.IsNullOrWhiteSpace(a2) && string.Equals(a2.Trim(), target, StringComparison.OrdinalIgnoreCase))
                    return true;
                string a3 = vars.FindFsmString("Axed Room 3")?.Value;
                if (!string.IsNullOrWhiteSpace(a3) && string.Equals(a3.Trim(), target, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            var bonus = ExpansionSaveState.Current?.BonusAxedRooms;
            if (bonus != null)
            {
                for (int i = 0; i < bonus.Count; i++)
                {
                    string b = bonus[i];
                    if (!string.IsNullOrWhiteSpace(b) && string.Equals(b.Trim(), target, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }

            return false;
        }
    }
}
