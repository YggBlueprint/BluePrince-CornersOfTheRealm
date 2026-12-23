using BluePrinceFramework.Scene;
using Il2Cpp;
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
        public static void Reset() => GameSceneCache.Reset();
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
        public static PlayMakerArrayListProxy GetInventoryPickedUpProxy() => GameSceneCache.GetInventoryPickedUpProxy();
        public static int GetCurrentRank() => GameSceneCache.GetCurrentRank();
        public static PlayMakerFSM GetPersistentFsm() => GameSceneCache.GetPersistentFsm();
    }
}
