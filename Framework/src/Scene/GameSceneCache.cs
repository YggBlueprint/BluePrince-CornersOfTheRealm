using System;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityStandardAssets.Characters.FirstPerson;

namespace BluePrinceFramework.Scene
{
    /// <summary>
    /// Unified per-scene/per-day Unity object &amp; FSM cache shared across BluePrinceFramework,
    /// BluePrinceRooms, BluePrinceExpansion, and future third-party mods.
    /// Automatically invalidates whenever <see cref="GridManager.Instance"/> changes (scene load / new day)
    /// and applies negative-cache retry backoffs so missing objects never trigger per-frame scans.
    /// </summary>
    public static class GameSceneCache
    {
        private static IntPtr _gridPtr = IntPtr.Zero;

        private static GameObject _playerGo;
        private static FirstPersonController _playerFpc;
        private static CharacterController _playerCc;
        private static Camera _playerCam;
        private static float _playerRetryAt;

        private static GameObject _roomSpawnPools;
        private static float _poolsRetryAt;

        private static GameObject _candleRoom;
        private static float _candleRetryAt;

        private static GameObject _terrainRoot;
        private static float _terrainRetryAt;

        private static GameObject _mansionRoot;
        private static float _mansionRetryAt;

        private static GameObject _roomsRoot;
        private static float _roomsRetryAt;

        private static GameObject _undergroundRoot;
        private static float _undergroundRetryAt;

        private static GameObject _entranceHall;
        private static float _entranceRetryAt;

        private static GameObject _roomEngines;
        private static float _enginesRetryAt;

        private static GameObject _planPicker;
        private static float _planPickerRetryAt;

        private static RoomDraftHelper _roomDraftHelper;
        private static float _draftHelperRetryAt;

        private static PlayMakerArrayListProxy _inventoryPickedUp;
        private static float _inventoryRetryAt;

        private static FsmInt _currentRankVar;
        private static PlayMakerFSM _currentRankFsm;
        private static float _rankRetryAt;

        private static PlayMakerFSM _persistentFsm;
        private static float _persistentRetryAt;

        private static PlayMakerFSM _globalManagerFsm;
        private static float _globalManagerRetryAt;

        private static IntPtr _lastRoomPtr = IntPtr.Zero;
        private static string _lastRoomName = "";

        private static TMP_FontAsset _handScriptFont;
        private static float _handScriptFontRetryAt;

        public static void Reset()
        {
            _gridPtr = IntPtr.Zero;
            _playerGo = null; _playerFpc = null; _playerCc = null; _playerCam = null; _playerRetryAt = 0f;
            _roomSpawnPools = null; _poolsRetryAt = 0f;
            _candleRoom = null; _candleRetryAt = 0f;
            _terrainRoot = null; _terrainRetryAt = 0f;
            _mansionRoot = null; _mansionRetryAt = 0f;
            _roomsRoot = null; _roomsRetryAt = 0f;
            _undergroundRoot = null; _undergroundRetryAt = 0f;
            _entranceHall = null; _entranceRetryAt = 0f;
            _roomEngines = null; _enginesRetryAt = 0f;
            _planPicker = null; _planPickerRetryAt = 0f;
            _roomDraftHelper = null; _draftHelperRetryAt = 0f;
            _inventoryPickedUp = null; _inventoryRetryAt = 0f;
            _currentRankVar = null; _currentRankFsm = null; _rankRetryAt = 0f;
            _persistentFsm = null; _persistentRetryAt = 0f;
            _globalManagerFsm = null; _globalManagerRetryAt = 0f;
            _lastRoomPtr = IntPtr.Zero; _lastRoomName = "";
            _handScriptFontRetryAt = 0f;
        }

        private static void EnsureFresh()
        {
            var gm = GridManager.Instance;
            IntPtr ptr = gm != null ? gm.Pointer : IntPtr.Zero;
            if (ptr != _gridPtr)
            {
                Reset();
                _gridPtr = ptr;
            }
        }

        /// <summary>
        /// Cached native handwritten script font (Hand Script / HandROTE / 1820modern).
        /// Resolved at most once per process with negative-cache backoff.
        /// </summary>
        public static TMP_FontAsset GetHandScriptFont()
        {
            if (_handScriptFont != null) return _handScriptFont;
            float now = Time.unscaledTime;
            if (now < _handScriptFontRetryAt) return null;

            var allFonts = Resources.FindObjectsOfTypeAll<TMP_FontAsset>(); // perf-ok: one-shot cached per process
            for (int i = 0; i < allFonts.Length; i++)
            {
                var f = allFonts[i];
                if (f == null) continue;
                string n = f.name ?? "";
                if (n.IndexOf("Hand Script", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("HandROTE", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    _handScriptFont = f;
                    return _handScriptFont;
                }
            }
            for (int i = 0; i < allFonts.Length; i++)
            {
                var f = allFonts[i];
                if (f != null && (f.name ?? "").IndexOf("1820modern", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    _handScriptFont = f;
                    return _handScriptFont;
                }
            }

            _handScriptFontRetryAt = now + 4.0f;
            return null;
        }

        /// <summary>
        /// Zero-allocation cached name of <see cref="GridManager.LastRoom"/>.
        /// Marshals the native Unity name string only when LastRoom's pointer changes.
        /// </summary>
        public static string GetCurrentRoomName()
        {
            var gm = GridManager.Instance;
            if (gm == null)
            {
                _lastRoomPtr = IntPtr.Zero;
                _lastRoomName = "";
                return "";
            }
            var lr = gm.LastRoom;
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

        public static GameObject GetPlayerObject()
        {
            EnsureFresh();
            if (_playerGo != null) return _playerGo;
            float now = Time.unscaledTime;
            if (now < _playerRetryAt) return null;

            _playerGo = GameObject.Find("FPSController - Prince") ?? FrameworkCore.FindSceneObject("FPSController - Prince");
            if (_playerGo != null)
            {
                _playerFpc = _playerGo.GetComponent<FirstPersonController>();
                _playerCc = _playerGo.GetComponent<CharacterController>();
                var camTf = _playerGo.transform.Find("FirstPersonCharacter");
                if (camTf != null) _playerCam = camTf.GetComponent<Camera>();
            }
            else
            {
                _playerRetryAt = now + 2.0f;
            }
            return _playerGo;
        }

        public static Transform GetPlayerTransform()
        {
            var go = GetPlayerObject();
            return go != null ? go.transform : null;
        }

        public static FirstPersonController GetFirstPersonController()
        {
            EnsureFresh();
            if (_playerFpc != null) return _playerFpc;
            var go = GetPlayerObject();
            if (go != null && _playerFpc == null)
                _playerFpc = go.GetComponent<FirstPersonController>();
            return _playerFpc;
        }

        public static CharacterController GetPlayerController()
        {
            EnsureFresh();
            if (_playerCc != null) return _playerCc;
            var go = GetPlayerObject();
            if (go != null && _playerCc == null)
                _playerCc = go.GetComponent<CharacterController>();
            return _playerCc;
        }

        public static Camera GetPlayerCamera()
        {
            EnsureFresh();
            if (_playerCam != null) return _playerCam;
            var go = GetPlayerObject();
            if (go != null && _playerCam == null)
            {
                var camTf = go.transform.Find("FirstPersonCharacter");
                if (camTf != null) _playerCam = camTf.GetComponent<Camera>();
            }
            return _playerCam ?? Camera.main;
        }

        public static GameObject GetRoomSpawnPools()
        {
            EnsureFresh();
            if (_roomSpawnPools != null) return _roomSpawnPools;
            float now = Time.unscaledTime;
            if (now < _poolsRetryAt) return null;

            _roomSpawnPools = GameObject.Find("__SYSTEM/Room Spawn Pools/") ?? GameObject.Find("__SYSTEM/Room Spawn Pools");
            if (_roomSpawnPools == null) _poolsRetryAt = now + 2.0f;
            return _roomSpawnPools;
        }

        /// <summary>
        /// Inactive-safe O(roots) lookup for a top-level root GameObject in the active scene
        /// (avoids global <c>Resources.FindObjectsOfTypeAll</c> scans while still finding roots
        /// temporarily deactivated by vanilla cull triggers such as <c>Cull - Grotto/ON Box</c>).
        /// </summary>
        public static GameObject FindTopLevelSceneObject(string rootName)
        {
            if (string.IsNullOrEmpty(rootName)) return null;
            var direct = GameObject.Find("/" + rootName);
            if (direct != null) return direct;

            var scene = SceneManager.GetActiveScene();
            if (!scene.IsValid()) return null;
            var roots = scene.GetRootGameObjects();
            if (roots == null) return null;
            for (int i = 0; i < roots.Length; i++)
            {
                var r = roots[i];
                if (r != null && string.Equals(r.name, rootName, StringComparison.Ordinal))
                    return r;
            }
            return null;
        }

        public static GameObject GetTerrainRoot()
        {
            EnsureFresh();
            if (_terrainRoot != null) return _terrainRoot;
            float now = Time.unscaledTime;
            if (now < _terrainRetryAt) return null;

            _terrainRoot = FindTopLevelSceneObject("TERRAIN");
            if (_terrainRoot == null) _terrainRetryAt = now + 3.0f;
            return _terrainRoot;
        }

        public static GameObject GetMansionRoot()
        {
            EnsureFresh();
            if (_mansionRoot != null) return _mansionRoot;
            float now = Time.unscaledTime;
            if (now < _mansionRetryAt) return null;

            _mansionRoot = FindTopLevelSceneObject("THE MANSION");
            if (_mansionRoot == null) _mansionRetryAt = now + 3.0f;
            return _mansionRoot;
        }

        public static GameObject GetRoomsRoot()
        {
            EnsureFresh();
            if (_roomsRoot != null) return _roomsRoot;
            float now = Time.unscaledTime;
            if (now < _roomsRetryAt) return null;

            _roomsRoot = FindTopLevelSceneObject("ROOMS");
            if (_roomsRoot == null) _roomsRetryAt = now + 3.0f;
            return _roomsRoot;
        }

        public static GameObject GetUndergroundRoot()
        {
            EnsureFresh();
            if (_undergroundRoot != null) return _undergroundRoot;
            float now = Time.unscaledTime;
            if (now < _undergroundRetryAt) return null;

            _undergroundRoot = FindTopLevelSceneObject("UNDERGROUND");
            if (_undergroundRoot == null) _undergroundRetryAt = now + 3.0f;
            return _undergroundRoot;
        }

        public static GameObject GetCandleRoom()
        {
            EnsureFresh();
            if (_candleRoom != null) return _candleRoom;
            float now = Time.unscaledTime;
            if (now < _candleRetryAt) return null;

            _candleRoom = GameObject.Find("/UNDERGROUND/Candle Room");
            if (_candleRoom == null)
            {
                var ug = GetUndergroundRoot();
                if (ug != null)
                {
                    var t = ug.transform.Find("Candle Room");
                    if (t != null) _candleRoom = t.gameObject;
                }
            }
            if (_candleRoom == null) _candleRetryAt = now + 5.0f;
            return _candleRoom;
        }

        public static GameObject GetEntranceHall()
        {
            EnsureFresh();
            if (_entranceHall != null) return _entranceHall;
            float now = Time.unscaledTime;
            if (now < _entranceRetryAt) return null;

            _entranceHall = GameObject.Find("ROOMS/Entrance Hall")
                ?? GameObject.Find("__SYSTEM/Room Spawn Pools/Entrance Hall")
                ?? GameObject.Find("Entrance Hall");
            if (_entranceHall == null) _entranceRetryAt = now + 2.0f;
            return _entranceHall;
        }

        public static GameObject GetRoomEngines()
        {
            EnsureFresh();
            if (_roomEngines != null) return _roomEngines;
            float now = Time.unscaledTime;
            if (now < _enginesRetryAt) return null;

            _roomEngines = GameObject.Find("/__SYSTEM/The Room Engines") ?? GameObject.Find("__SYSTEM/The Room Engines");
            if (_roomEngines == null) _enginesRetryAt = now + 2.0f;
            return _roomEngines;
        }

        public static GameObject GetPlanPicker()
        {
            EnsureFresh();
            if (_planPicker != null) return _planPicker;
            float now = Time.unscaledTime;
            if (now < _planPickerRetryAt) return null;

            _planPicker = GameObject.Find("/__SYSTEM/THE DRAFT/PLAN PICKER")
                ?? GameObject.Find("__SYSTEM/THE DRAFT/PLAN PICKER");
            if (_planPicker == null) _planPickerRetryAt = now + 2.0f;
            return _planPicker;
        }

        public static RoomDraftHelper GetRoomDraftHelper()
        {
            EnsureFresh();
            if (_roomDraftHelper != null) return _roomDraftHelper;
            float now = Time.unscaledTime;
            if (now < _draftHelperRetryAt) return null;

            var draftCode = GameObject.Find("/__SYSTEM/THE DRAFT/Draft Code")
                ?? GameObject.Find("__SYSTEM/THE DRAFT/Draft Code");
            if (draftCode != null)
                _roomDraftHelper = draftCode.GetComponent<RoomDraftHelper>();
            if (_roomDraftHelper == null) _draftHelperRetryAt = now + 2.0f;
            return _roomDraftHelper;
        }

        public static PlayMakerArrayListProxy GetInventoryPickedUpProxy()
        {
            EnsureFresh();
            if (_inventoryPickedUp != null) return _inventoryPickedUp;
            float now = Time.unscaledTime;
            if (now < _inventoryRetryAt) return null;

            var go = GameObject.Find("/__SYSTEM/Inventory/Inventory (PickedUp)")
                ?? FrameworkCore.FindSceneObject("Inventory (PickedUp)");
            if (go != null)
            {
                var proxies = go.GetComponents<PlayMakerArrayListProxy>();
                for (int i = 0; i < proxies.Length; i++)
                {
                    if (proxies[i] != null && proxies[i].referenceName == "PickedUp")
                    {
                        _inventoryPickedUp = proxies[i];
                        break;
                    }
                }
                if (_inventoryPickedUp == null && proxies.Length > 0)
                    _inventoryPickedUp = proxies[0];
            }
            if (_inventoryPickedUp == null) _inventoryRetryAt = now + 2.0f;
            return _inventoryPickedUp;
        }

        public static int GetCurrentRank()
        {
            EnsureFresh();
            int rank = 0;

            if (_currentRankFsm == null && Time.unscaledTime >= _rankRetryAt)
            {
                var gridGo = GameObject.Find("/__SYSTEM/THE GRID");
                if (gridGo != null)
                {
                    var fsms = gridGo.GetComponents<PlayMakerFSM>();
                    for (int i = 0; i < fsms.Length; i++)
                    {
                        var rVar = fsms[i].FsmVariables.FindFsmInt("Current Rank");
                        if (rVar != null)
                        {
                            _currentRankFsm = fsms[i];
                            _currentRankVar = rVar;
                            break;
                        }
                    }
                }
                if (_currentRankFsm == null) _rankRetryAt = Time.unscaledTime + 3.0f;
            }

            if (_currentRankFsm != null && _currentRankVar != null)
                rank = Math.Max(rank, _currentRankVar.Value);

            var gm = GridManager.Instance;
            if (gm != null && gm.LastRoom != null)
            {
                float z = gm.LastRoom.transform.position.z;
                if (z >= 10f && z <= 110f)
                {
                    int zRank = Mathf.RoundToInt((z - 15f) / 10f) + 1;
                    if (zRank >= 1 && zRank <= 9)
                        rank = Math.Max(rank, zRank);
                }
            }
            return rank;
        }

        public static PlayMakerFSM GetPersistentFsm()
        {
            EnsureFresh();
            if (_persistentFsm != null) return _persistentFsm;
            float now = Time.unscaledTime;
            if (now < _persistentRetryAt) return null;

            var direct = GameObject.Find("/Global Persitent Manager") ?? GameObject.Find("Global Persitent Manager");
            if (direct != null)
            {
                var fsms = direct.GetComponents<PlayMakerFSM>();
                for (int i = 0; i < fsms.Length; i++)
                    if (fsms[i] != null && fsms[i].FsmVariables.FindFsmInt("DAY") != null)
                    { _persistentFsm = fsms[i]; return _persistentFsm; }
            }

            _persistentFsm = FrameworkCore.Find<PlayMakerFSM>(f =>
                f.gameObject.name.StartsWith("Global Pers", StringComparison.OrdinalIgnoreCase) &&
                f.FsmVariables.FindFsmInt("DAY") != null);
            if (_persistentFsm == null) _persistentRetryAt = now + 3.0f;
            return _persistentFsm;
        }

        public static PlayMakerFSM GetGlobalManagerFsm()
        {
            EnsureFresh();
            if (_globalManagerFsm != null) return _globalManagerFsm;
            float now = Time.unscaledTime;
            if (now < _globalManagerRetryAt) return null;

            var go = GameObject.Find("/Global Manager") ?? FrameworkCore.FindSceneObject("Global Manager");
            if (go != null)
                _globalManagerFsm = go.GetComponent<PlayMakerFSM>();
            if (_globalManagerFsm == null)
                _globalManagerRetryAt = now + 2.0f;
            return _globalManagerFsm;
        }
    }
}
