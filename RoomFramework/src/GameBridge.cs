using System;
using System.Collections.Generic;
using System.IO;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using Il2CppPathologicalGames;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace BluePrinceRooms
{
    /// <summary>
    /// Safe IL2CPP helpers into Blue Prince's HUD, PlayMaker FSMs, PoolManager, and per-slot side files.
    /// Rule: always iterate Il2Cpp collections by index, never foreach.
    /// </summary>
    public static class GameBridge
    {
        private sealed class HudCounterEntry
        {
            public PlayMakerFSM Fsm;
            public FsmInt CountVar;
            public FsmInt AdjustVar;
        }

        private static IntPtr _cacheGridPtr = IntPtr.Zero;
        private static int _cacheSceneHandle = int.MinValue;
        private static readonly Dictionary<string, GameObject> _sceneObjCache = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private static readonly Dictionary<string, float> _sceneObjMissingUntil = new Dictionary<string, float>(StringComparer.Ordinal);
        private static readonly Dictionary<string, HudCounterEntry> _hudCache = new Dictionary<string, HudCounterEntry>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, float> _hudMissingUntil = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);

        private static void EnsureCacheCurrent()
        {
            var gm = GridManager.Instance;
            IntPtr gridPtr = gm != null ? gm.Pointer : IntPtr.Zero;
            int sceneHandle = SceneManager.GetActiveScene().handle;
            if (gridPtr == _cacheGridPtr && sceneHandle == _cacheSceneHandle) return;

            _cacheGridPtr = gridPtr;
            _cacheSceneHandle = sceneHandle;
            _sceneObjCache.Clear();
            _sceneObjMissingUntil.Clear();
            _hudCache.Clear();
            _hudMissingUntil.Clear();
        }

        public static List<T> FindAll<T>(Func<T, bool> match) where T : Component
        {
            var found = new List<T>();
            var all = Resources.FindObjectsOfTypeAll<T>();
            for (int i = 0; i < all.Length; i++)
                if (all[i] != null && all[i].gameObject.scene.IsValid() && match(all[i]))
                    found.Add(all[i]);
            return found;
        }

        public static T Find<T>(Func<T, bool> match) where T : Component
        {
            var all = Resources.FindObjectsOfTypeAll<T>();
            for (int i = 0; i < all.Length; i++)
                if (all[i] != null && all[i].gameObject.scene.IsValid() && match(all[i]))
                    return all[i];
            return null;
        }

        public static GameObject FindSceneObject(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            EnsureCacheCurrent();

            if (_sceneObjCache.TryGetValue(name, out var cached))
            {
                if (cached != null && cached.scene.IsValid())
                    return cached;
                _sceneObjCache.Remove(name);
            }

            float now = Time.unscaledTime;
            if (_sceneObjMissingUntil.TryGetValue(name, out float retryAt) && now < retryAt)
                return null;

            // Prefer fast active-object lookup before scanning all Transforms via Resources.FindObjectsOfTypeAll
            var go = GameObject.Find(name);
            if (go == null)
            {
                var t = Find<Transform>(x => x.name == name);
                go = t?.gameObject;
            }

            if (go != null)
            {
                _sceneObjCache[name] = go;
                _sceneObjMissingUntil.Remove(name);
                return go;
            }

            _sceneObjMissingUntil[name] = now + 2.0f;
            return null;
        }

        public static Transform FindDeep(Transform root, string name)
        {
            if (root == null) return null;
            var all = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
                if (all[i].name == name) return all[i];
            return null;
        }

        internal static bool Reroute(Fsm fsm, string fromState, string eventName, string toState)
        {
            var a = fsm?.GetState(fromState);
            var b = fsm?.GetState(toState);
            if (a == null || b == null) return false;
            var tr = a.Transitions;
            for (int i = 0; i < tr.Length; i++)
                if (tr[i].EventName == eventName) { tr[i].ToState = b.Name; tr[i].ToFsmState = b; }
            return true;
        }

        public static Il2CppSystem.Collections.ArrayList CategoryList(RoomDraftHelper helper, string tag)
        {
            var type = typeof(RoomDraftHelper);
            var prop = type.GetProperty(tag + "Rooms") ?? type.GetProperty(tag);
            var proxy = prop?.GetValue(helper) as PlayMakerArrayListProxy;
            return proxy?.arrayList;
        }

        private static HudCounterEntry ResolveHudCounter(string counter)
        {
            counter = EffectSpec.CounterOf(counter);
            EnsureCacheCurrent();

            if (_hudCache.TryGetValue(counter, out var cached))
            {
                if (cached != null && cached.Fsm != null)
                    return cached;
                _hudCache.Remove(counter);
            }

            float now = Time.unscaledTime;
            if (_hudMissingUntil.TryGetValue(counter, out float retryAt) && now < retryAt)
                return null;

            string varName = counter.ToUpperInvariant();
            PlayMakerFSM matchedFsm = null;
            FsmInt countVar = null;
            FsmInt adjustVar = null;

            // Fast path: direct hierarchy lookup avoids scanning all PlayMakerFSMs in Unity
            var directGo = GameObject.Find("/__SYSTEM/HUD/" + counter) ?? GameObject.Find("__SYSTEM/HUD/" + counter);
            if (directGo != null)
            {
                var fsms = directGo.GetComponents<PlayMakerFSM>();
                for (int i = 0; i < fsms.Length; i++)
                {
                    var f = fsms[i];
                    if (f == null) continue;
                    var cv = f.FsmVariables.FindFsmInt(varName);
                    FsmInt av = null;
                    var ints = f.FsmVariables.IntVariables;
                    for (int j = 0; j < ints.Length; j++)
                        if (ints[j].Name.EndsWith("Adjustment Amount")) { av = ints[j]; break; }
                    if (cv != null || av != null)
                    {
                        matchedFsm = f;
                        countVar = cv;
                        adjustVar = av;
                        break;
                    }
                }
            }

            // Fallback for inactive HUD counters
            if (matchedFsm == null)
            {
                var f = Find<PlayMakerFSM>(x =>
                    x.name == counter && x.transform.parent?.name == "HUD" &&
                    x.FsmVariables.FindFsmInt(varName) != null);
                if (f != null)
                {
                    matchedFsm = f;
                    countVar = f.FsmVariables.FindFsmInt(varName);
                    var ints = f.FsmVariables.IntVariables;
                    for (int j = 0; j < ints.Length; j++)
                        if (ints[j].Name.EndsWith("Adjustment Amount")) { adjustVar = ints[j]; break; }
                }
            }

            if (matchedFsm != null)
            {
                var entry = new HudCounterEntry { Fsm = matchedFsm, CountVar = countVar, AdjustVar = adjustVar };
                _hudCache[counter] = entry;
                _hudMissingUntil.Remove(counter);
                return entry;
            }

            _hudMissingUntil[counter] = now + 1.5f;
            return null;
        }

        /// <summary>Add or subtract a HUD counter under __SYSTEM/HUD (Keys, Steps, Gems, Gold, Bones).</summary>
        public static bool Give(string counter, int amount, bool sound = true)
        {
            var entry = ResolveHudCounter(counter);
            if (entry != null && entry.Fsm != null && entry.AdjustVar != null)
            {
                // PlayMaker silently drops SendEvent on inactive GameObjects (e.g. /__SYSTEM/HUD/Steps before DAY Mouse On).
                if (!entry.Fsm.gameObject.activeInHierarchy)
                    return false;
                entry.AdjustVar.Value = amount;
                entry.Fsm.SendEvent(sound && entry.Fsm.Fsm.HasEvent("Update with Sound") ? "Update with Sound" : "Update");
                return true;
            }
            Core.Log.Warning($"HUD counter '{EffectSpec.CounterOf(counter)}' not found.");
            return false;
        }

        /// <summary>Read current HUD resource count (Keys, Steps, Gems, Gold, Bones), or -1 if unavailable.</summary>
        public static int Count(string counter)
        {
            var entry = ResolveHudCounter(counter);
            return entry != null && entry.CountVar != null ? entry.CountVar.Value : -1;
        }

        public static bool Pay(Dictionary<string, int> costs)
        {
            foreach (var kv in costs)
                if (Count(kv.Key) < kv.Value) return false;
            foreach (var kv in costs)
                Give(kv.Key, -kv.Value);
            return true;
        }

        private static PlayMakerFSM PersistentFsm()
            => BluePrinceFramework.Scene.GameSceneCache.GetPersistentFsm();

        public static int Day()
        {
            var f = PersistentFsm();
            return f != null ? f.FsmVariables.GetFsmInt("DAY").Value : -1;
        }

        public static int SaveSlot()
        {
            var f = PersistentFsm();
            return f != null ? f.FsmVariables.GetFsmInt("SaveSlot").Value : -1;
        }

        public static bool GetFsmBool(string gameObjectName, string variableName)
        {
            var go = FindSceneObject(gameObjectName);
            if (go == null) return false;
            var fsms = go.GetComponents<PlayMakerFSM>();
            for (int i = 0; i < fsms.Length; i++)
            {
                var b = fsms[i].FsmVariables.FindFsmBool(variableName);
                if (b != null) return b.Value;
            }
            return false;
        }

        public static int SendTo(Transform room, string objectName, string fsmEvent)
        {
            var fsms = room.GetComponentsInChildren<PlayMakerFSM>(true);
            int n = 0;
            for (int i = 0; i < fsms.Length; i++)
                if (fsms[i].gameObject.name == objectName) { fsms[i].SendEvent(fsmEvent); n++; }
            return n;
        }

        public static void UnlockDoors(Transform room)
        {
            var doors = room.Find("_GAMEPLAY/_DOORS");
            if (doors == null) return;
            var fsms = doors.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++)
            {
                if (fsms[i].gameObject.name != "Door Code") continue;
                var locked = fsms[i].FsmVariables.FindFsmBool("LOCKED");
                if (locked != null && locked.Value) locked.Value = false;
            }
        }

        public static Transform SpawnPickup(string pickupName, Vector3 worldPos)
        {
            var pool = PoolManager.Pools["Pickup"];
            if (pool == null) return null;
            var list = pool._prefabPools;
            for (int i = 0; i < list.Count; i++)
            {
                var pp = list[i];
                if (pp == null || pp.prefab == null || pp.prefab.name != pickupName) continue;
                return pool.Spawn(pp.prefab, worldPos, Quaternion.identity);
            }
            Core.Log.Warning($"Pickup '{pickupName}' not found in Pickup SpawnPool.");
            return null;
        }

        public static Vector3 NearPlayer(int index = 0)
        {
            var p = FindSceneObject("FPSController - Prince");
            if (p == null) return Vector3.zero;
            return p.transform.position + p.transform.forward * 1.2f + p.transform.right * (0.45f * index) + Vector3.up * 0.3f;
        }

        /// <summary>Displays a clean Blue Prince-styled on-screen notification message for `durationSeconds`.</summary>
        public static void ShowMessage(string text, float durationSeconds = 4.0f)
        {
            RoomRuntimeController.ShowHudMessage(text, durationSeconds);
        }

        /// <summary>Per-save-slot side file path (never mutates encrypted Easy Save 3 files).</summary>
        public static string SlotFile(string fileName)
        {
            int slot = SaveSlot();
            if (slot <= 0) return null;
            string dir = Path.Combine(Core.DataFolder, "saves", $"slot{slot}");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, fileName);
        }

        private static readonly Dictionary<string, AddressablesMeshData> _meshDataCache = new Dictionary<string, AddressablesMeshData>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Material[]> _vanillaMatCache = new Dictionary<string, Material[]>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Loads a standalone vanilla Mesh (and its optional paired OUT_ outline mesh) from any vanilla room's
        /// AddressablesMeshData bundle (e.g. Room="Attic", Mesh="Toy Airplane") so custom rooms can reuse vanilla assets.
        /// </summary>
        public static (Mesh Main, Mesh Outline) LoadVanillaMesh(Transform enginesRoot, string vanillaRoomName, string meshName)
        {
            var (main, outline, _) = LoadVanillaMeshWithMaterials(enginesRoot, vanillaRoomName, meshName);
            return (main, outline);
        }

        /// <summary>
        /// Loads a standalone vanilla Mesh, its optional paired OUT_ outline mesh, and (when available on the
        /// vanilla room prefab) its original MeshRenderer sharedMaterials array so multi-submesh props such as
        /// glass carafes or mixed-material furniture render every submesh with authentic vanilla shaders.
        /// </summary>
        public static (Mesh Main, Mesh Outline, Material[] Materials) LoadVanillaMeshWithMaterials(Transform enginesRoot, string vanillaRoomName, string meshName)
        {
            if (enginesRoot == null || string.IsNullOrWhiteSpace(vanillaRoomName) || string.IsNullOrWhiteSpace(meshName))
                return (null, null, null);

            var engine = enginesRoot.Find(vanillaRoomName.Trim().ToUpperInvariant());
            var fsm = engine?.GetComponent<PlayMakerFSM>();
            var prefab = fsm?.FsmVariables.FindFsmGameObject("Room Prefab")?.Value;
            var refs = prefab?.GetComponent<AddressablesMeshReferences>();
            if (refs == null || string.IsNullOrEmpty(refs.MeshDataPath)) return (null, null, null);

            if (!_meshDataCache.TryGetValue(refs.MeshDataPath, out var data) || data == null)
            {
                try
                {
                    data = UnityEngine.AddressableAssets.Addressables
                        .LoadAssetAsync<AddressablesMeshData>((Il2CppSystem.String)refs.MeshDataPath)
                        .WaitForCompletion();
                    _meshDataCache[refs.MeshDataPath] = data;
                }
                catch (Exception ex)
                {
                    Core.Log.Warning($"Failed loading vanilla mesh bundle '{refs.MeshDataPath}': {ex.Message}");
                    return (null, null, null);
                }
            }
            if (data == null || data.Meshes == null) return (null, null, null);

            Mesh main = null, outline = null;
            string want = meshName.Trim();
            string outName = "OUT_" + want;
            for (int i = 0; i < data.Meshes.Count; i++)
            {
                var m = data.Meshes[i];
                if (m == null) continue;
                string mn = (m.name ?? "").Trim();
                if (main == null && string.Equals(mn, want, StringComparison.OrdinalIgnoreCase)) main = m;
                else if (outline == null && string.Equals(mn, outName, StringComparison.OrdinalIgnoreCase)) outline = m;
            }

            Material[] vanillaMats = null;
            if (main != null && prefab != null)
            {
                string cacheKey = refs.MeshDataPath + "|" + want;
                if (_vanillaMatCache.TryGetValue(cacheKey, out var cachedMats))
                {
                    vanillaMats = cachedMats;
                }
                else
                {
                    vanillaMats = FindPrefabMaterialsForMesh(prefab, want, main.subMeshCount);
                    _vanillaMatCache[cacheKey] = vanillaMats;
                }
            }
            return (main, outline, vanillaMats);
        }

        private static Material[] FindPrefabMaterialsForMesh(GameObject prefab, string meshName, int subMeshCount)
        {
            if (prefab == null || string.IsNullOrEmpty(meshName) || subMeshCount <= 0) return null;
            try
            {
                var renderers = prefab.GetComponentsInChildren<MeshRenderer>(true);
                if (renderers == null) return null;
                Material[] fallback = null;
                for (int i = 0; i < renderers.Length; i++)
                {
                    var mr = renderers[i];
                    if (mr == null) continue;
                    string goName = (mr.gameObject.name ?? "").Trim();
                    if (goName.StartsWith("OUT_", StringComparison.OrdinalIgnoreCase) || goName.StartsWith("OUT ", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var mf = mr.GetComponent<MeshFilter>();
                    string mfMeshName = mf != null && mf.sharedMesh != null ? (mf.sharedMesh.name ?? "").Trim() : "";

                    bool exactMatch = string.Equals(goName, meshName, StringComparison.OrdinalIgnoreCase)
                                   || string.Equals(mfMeshName, meshName, StringComparison.OrdinalIgnoreCase);
                    bool prefixMatch = !exactMatch && goName.StartsWith(meshName, StringComparison.OrdinalIgnoreCase);
                    if (!exactMatch && !prefixMatch) continue;

                    var sm = mr.sharedMaterials;
                    if (sm == null || sm.Length < subMeshCount) continue;

                    var copy = new Material[subMeshCount];
                    bool hasAny = false;
                    for (int s = 0; s < subMeshCount; s++)
                    {
                        copy[s] = sm[s];
                        if (copy[s] != null) hasAny = true;
                    }
                    if (!hasAny) continue;
                    if (exactMatch) return copy;
                    if (fallback == null) fallback = copy;
                }
                return fallback;
            }
            catch
            {
                return null;
            }
        }
    }
}
