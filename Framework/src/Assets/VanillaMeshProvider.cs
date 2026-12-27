using System;
using System.Collections.Generic;
using BluePrinceFramework.Hosting;
using Il2Cpp;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using Object = UnityEngine.Object;

namespace BluePrinceFramework.Assets
{
    /// <summary>
    /// Managed CPU snapshot of a readable vanilla Unity <see cref="Mesh"/> so repeated placements
    /// transform vertices purely in managed C# with zero per-placement IL2CPP marshaling.
    /// </summary>
    public sealed class ManagedVanillaMesh
    {
        public string Name;
        public Vector3[] Verts;
        public Vector3[] Normals;
        public Vector2[] Uv0;
        public Vector2[] Uv1;
        public Vector2[] Uv2;
        public Vector2[] Uv3;
        public int[][] SubTris;
        public Vector3 Min;
        public Vector3 Max;
    }

    /// <summary>
    /// Non-blocking async vanilla asset loader for Blue Prince (Unity 6 / IL2CPP safe).
    /// Polls <see cref="Addressables.LoadAssetAsync{T}"/> handles in <see cref="OnUpdate"/>
    /// instead of calling <c>.WaitForCompletion()</c> (which deadlocks Unity 6 mid-game),
    /// and caches resident <c>sharedassets2</c> / loaded-scene meshes once per scene.
    /// </summary>
    public sealed class VanillaMeshProvider : IModModule
    {
        public static VanillaMeshProvider Instance { get; } = new VanillaMeshProvider();

        public string Id => "framework.vanilla_mesh_provider";
        public string Name => "VanillaMeshProvider";
        public int Priority => -60;

        private const float PendingLoadTimeoutSeconds = 15.0f;

        private sealed class PendingHandle
        {
            public string Key;
            public AsyncOperationHandle<AddressablesMeshData> Handle;
            public float StartedAt;
        }

        private readonly List<PendingHandle> _pending = new List<PendingHandle>(16);
        private readonly HashSet<string> _pendingKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _requestedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, AddressablesMeshData> _loadedData =
            new Dictionary<string, AddressablesMeshData>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Dictionary<string, Mesh>> _assetMeshIndex =
            new Dictionary<string, Dictionary<string, Mesh>>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _failedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _staleKeysScratch = new List<string>(16);

        private readonly Dictionary<int, ManagedVanillaMesh> _managedCache =
            new Dictionary<int, ManagedVanillaMesh>(128);
        private readonly Dictionary<int, ManagedVanillaMesh> _managedUv4Cache =
            new Dictionary<int, ManagedVanillaMesh>(16);

        private IntPtr _sharedScanGridPtr;
        private Dictionary<string, List<Mesh>> _sharedMeshIndex;

        private VanillaMeshProvider() { }

        public void Initialize(IModContext context) { }

        public void OnNewDay(int dayNumber)
        {
            _sharedMeshIndex = null;
            _sharedScanGridPtr = IntPtr.Zero;
            _failedKeys.Clear();

            // Scene reloads and vanilla terrain streaming can unload AddressablesMeshData objects
            // (e.g. WEST SECTOR.asset / DRIVE SECTOR.asset). Prune dead Unity wrappers up front so
            // subsequent RequestAsset / IsAssetReady calls cleanly re-request them.
            if (_loadedData.Count > 0)
            {
                _staleKeysScratch.Clear();
                foreach (var kv in _loadedData)
                {
                    if (kv.Value == null)
                        _staleKeysScratch.Add(kv.Key);
                }
                for (int i = 0; i < _staleKeysScratch.Count; i++)
                {
                    string staleKey = _staleKeysScratch[i];
                    _loadedData.Remove(staleKey);
                    _assetMeshIndex.Remove(staleKey);
                }
                _staleKeysScratch.Clear();
            }
        }

        public void OnUpdate()
        {
            PollPending();
        }

        /// <summary>
        /// Drains any completed async Addressables handles. O(1) instant return when no loads are pending.
        /// Called every frame from <see cref="FrameworkMod.OnUpdate"/> as well as on-demand from query methods.
        /// </summary>
        public void PollPending()
        {
            if (_pending.Count == 0) return;

            float now = Time.unscaledTime;
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                var entry = _pending[i];
                bool isDone;
                try
                {
                    isDone = !entry.Handle.IsValid() || entry.Handle.IsDone;
                }
                catch
                {
                    isDone = true;
                }

                if (!isDone)
                {
                    if (now - entry.StartedAt >= PendingLoadTimeoutSeconds)
                    {
                        _pending.RemoveAt(i);
                        _pendingKeys.Remove(entry.Key);
                        _failedKeys.Add(entry.Key);
                        FrameworkCore.LogWarning($"[VanillaMeshProvider] Timed out waiting for async Addressables load '{entry.Key}' after {PendingLoadTimeoutSeconds:F0}s.");
                    }
                    continue;
                }

                _pending.RemoveAt(i);
                _pendingKeys.Remove(entry.Key);

                try
                {
                    if (entry.Handle.IsValid() &&
                        entry.Handle.Status == AsyncOperationStatus.Succeeded &&
                        entry.Handle.Result != null)
                    {
                        var data = entry.Handle.Result;
                        _loadedData[entry.Key] = data;
                        _assetMeshIndex[entry.Key] = BuildMeshIndex(data);
                    }
                    else
                    {
                        _failedKeys.Add(entry.Key);
                        FrameworkCore.LogWarning($"[VanillaMeshProvider] Async Addressables load failed for '{entry.Key}'.");
                    }
                }
                catch (Exception ex)
                {
                    _failedKeys.Add(entry.Key);
                    FrameworkCore.LogWarning($"[VanillaMeshProvider] Exception finishing load for '{entry.Key}': {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Queues an asynchronous load of a Blue Prince <see cref="AddressablesMeshData"/> asset.
        /// Safe to call mid-game (never calls WaitForCompletion).
        /// </summary>
        public void RequestAsset(string addressKey)
        {
            if (IsResidentKey(addressKey)) return;
            string key = addressKey.Trim();
            _requestedKeys.Add(key);

            if (_loadedData.TryGetValue(key, out var existing))
            {
                if (existing != null) return;
                _loadedData.Remove(key);
                _assetMeshIndex.Remove(key);
            }

            if (_pendingKeys.Contains(key) || _failedKeys.Contains(key)) return;

            try
            {
                var handle = Addressables.LoadAssetAsync<AddressablesMeshData>((Il2CppSystem.String)key);
                if (!handle.IsValid())
                {
                    _failedKeys.Add(key);
                    return;
                }

                if (handle.IsDone)
                {
                    if (handle.Status == AsyncOperationStatus.Succeeded && handle.Result != null)
                    {
                        _loadedData[key] = handle.Result;
                        _assetMeshIndex[key] = BuildMeshIndex(handle.Result);
                    }
                    else
                    {
                        _failedKeys.Add(key);
                    }
                    return;
                }

                _pendingKeys.Add(key);
                _pending.Add(new PendingHandle { Key = key, Handle = handle, StartedAt = Time.unscaledTime });
            }
            catch (Exception ex)
            {
                _failedKeys.Add(key);
                FrameworkCore.LogWarning($"[VanillaMeshProvider] RequestAsset failed for '{key}': {ex.Message}");
            }
        }

        public void RequestAssets(IReadOnlyList<string> addressKeys)
        {
            if (addressKeys == null) return;
            for (int i = 0; i < addressKeys.Count; i++)
                RequestAsset(addressKeys[i]);
        }

        public bool IsAssetReady(string addressKey)
        {
            PollPending();
            return IsAssetReadyCore(addressKey);
        }

        public bool AreAssetsReady(IReadOnlyList<string> addressKeys)
        {
            PollPending();
            if (addressKeys == null || addressKeys.Count == 0) return true;
            bool allReady = true;
            for (int i = 0; i < addressKeys.Count; i++)
            {
                if (!IsAssetReadyCore(addressKeys[i]))
                    allReady = false;
            }
            return allReady;
        }

        private bool IsAssetReadyCore(string addressKey)
        {
            if (IsResidentKey(addressKey)) return true;
            string key = addressKey.Trim();
            if (_loadedData.TryGetValue(key, out var d))
            {
                if (d != null) return true;

                // Native AddressablesMeshData was unloaded (scene reload or terrain streaming).
                // Evict the dead wrapper and re-request immediately so waiting callers never deadlock.
                _loadedData.Remove(key);
                _assetMeshIndex.Remove(key);
                RequestAsset(key);
                if (_loadedData.TryGetValue(key, out var reloaded) && reloaded != null) return true;
                return _failedKeys.Contains(key);
            }

            if (_failedKeys.Contains(key)) return true;
            if (_pendingKeys.Contains(key)) return false;

            if (_requestedKeys.Contains(key))
            {
                // Previously requested key was pruned after becoming stale — re-request automatically.
                RequestAsset(key);
                if (_loadedData.TryGetValue(key, out var reloaded) && reloaded != null) return true;
                return _failedKeys.Contains(key);
            }

            return false;
        }

        public bool TryGetAddressablesData(string addressKey, out AddressablesMeshData data)
        {
            PollPending();
            data = null;
            if (IsResidentKey(addressKey)) return false;
            string key = addressKey.Trim();
            if (_loadedData.TryGetValue(key, out var d))
            {
                if (d != null)
                {
                    data = d;
                    return true;
                }
                _loadedData.Remove(key);
                _assetMeshIndex.Remove(key);
            }
            return false;
        }

        public bool TryGetMesh(string addressKey, string meshName, out Mesh mesh)
        {
            PollPending();
            mesh = null;
            if (string.IsNullOrWhiteSpace(meshName)) return false;
            string want = meshName.Trim();

            if (!IsResidentKey(addressKey))
            {
                string key = addressKey.Trim();
                if (_loadedData.TryGetValue(key, out var loadedData) && loadedData == null)
                {
                    _loadedData.Remove(key);
                    _assetMeshIndex.Remove(key);
                }
                else if (_assetMeshIndex.TryGetValue(key, out var idx) &&
                    idx.TryGetValue(want, out var found) &&
                    found != null)
                {
                    mesh = found;
                    return true;
                }
            }

            // Resident sharedassets2 / live level2 fallback
            EnsureSharedMeshesIndexed();
            if (_sharedMeshIndex != null && _sharedMeshIndex.TryGetValue(want, out var list))
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i] != null && list[i].isReadable)
                    {
                        mesh = list[i];
                        return true;
                    }
                }
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i] != null)
                    {
                        mesh = list[i];
                        return true;
                    }
                }
            }

            return false;
        }

        public ManagedVanillaMesh GetManagedMesh(Mesh mesh, bool includeUv34 = false)
        {
            if (mesh == null || !mesh.isReadable) return null;

            int id = mesh.GetInstanceID();
            var cache = includeUv34 ? _managedUv4Cache : _managedCache;
            if (cache.TryGetValue(id, out var cached))
                return cached;

            var rawVerts = mesh.vertices;
            if (rawVerts == null || rawVerts.Length == 0) return null;
            int vc = rawVerts.Length;

            var verts = new Vector3[vc];
            float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
            for (int i = 0; i < vc; i++)
            {
                var v = rawVerts[i];
                verts[i] = v;
                if (v.x < minX) minX = v.x;
                if (v.y < minY) minY = v.y;
                if (v.z < minZ) minZ = v.z;
                if (v.x > maxX) maxX = v.x;
                if (v.y > maxY) maxY = v.y;
                if (v.z > maxZ) maxZ = v.z;
            }

            var rawNrms = mesh.normals;
            var norms = new Vector3[vc];
            if (rawNrms != null && rawNrms.Length == vc)
            {
                for (int i = 0; i < vc; i++) norms[i] = rawNrms[i];
            }
            else
            {
                for (int i = 0; i < vc; i++) norms[i] = Vector3.up;
            }

            var uv0 = CopyUvChannel(mesh.uv, vc);
            var uv1 = CopyUvChannel(mesh.uv2, vc);
            Vector2[] uv2 = null;
            Vector2[] uv3 = null;
            if (includeUv34)
            {
                uv2 = CopyUvChannel(mesh.uv3, vc);
                uv3 = CopyUvChannel(mesh.uv4, vc);
            }

            int subCount = Math.Max(1, mesh.subMeshCount);
            var subTris = new int[subCount][];
            for (int s = 0; s < subCount; s++)
            {
                var rawT = mesh.GetTriangles(s);
                if (rawT == null || rawT.Length == 0)
                {
                    subTris[s] = Array.Empty<int>();
                }
                else
                {
                    var t = new int[rawT.Length];
                    for (int k = 0; k < rawT.Length; k++) t[k] = rawT[k];
                    subTris[s] = t;
                }
            }

            var result = new ManagedVanillaMesh
            {
                Name = mesh.name ?? "",
                Verts = verts,
                Normals = norms,
                Uv0 = uv0,
                Uv1 = uv1,
                Uv2 = uv2,
                Uv3 = uv3,
                SubTris = subTris,
                Min = new Vector3(minX, minY, minZ),
                Max = new Vector3(maxX, maxY, maxZ)
            };
            cache[id] = result;
            return result;
        }

        private static Vector2[] CopyUvChannel(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector2> src, int vc)
        {
            var dst = new Vector2[vc];
            if (src != null && src.Length == vc)
            {
                for (int i = 0; i < vc; i++) dst[i] = src[i];
            }
            return dst;
        }

        private static bool IsResidentKey(string addressKey) =>
            string.IsNullOrWhiteSpace(addressKey) ||
            string.Equals(addressKey.Trim(), "shared2", StringComparison.OrdinalIgnoreCase);

        private static Dictionary<string, Mesh> BuildMeshIndex(AddressablesMeshData data)
        {
            var dict = new Dictionary<string, Mesh>(StringComparer.OrdinalIgnoreCase);
            if (data == null || data.Meshes == null) return dict;
            for (int i = 0; i < data.Meshes.Count; i++)
            {
                var m = data.Meshes[i];
                if (m == null) continue;
                string mn = (m.name ?? "").Trim();
                if (mn.Length == 0) continue;
                if (!dict.TryGetValue(mn, out var existing) || (existing != null && !existing.isReadable && m.isReadable))
                    dict[mn] = m;
            }
            return dict;
        }

        private void EnsureSharedMeshesIndexed()
        {
            IntPtr curPtr = GridManager.Instance != null ? GridManager.Instance.Pointer : IntPtr.Zero;
            if (_sharedMeshIndex != null && _sharedScanGridPtr == curPtr) return;

            _sharedScanGridPtr = curPtr;
            var idx = new Dictionary<string, List<Mesh>>(512, StringComparer.OrdinalIgnoreCase);
            var all = Resources.FindObjectsOfTypeAll<Mesh>(); // perf-ok: one-shot cached per GridManager
            if (all != null)
            {
                for (int i = 0; i < all.Length; i++)
                {
                    var m = all[i];
                    if (m == null) continue;
                    string mn = (m.name ?? "").Trim();
                    if (mn.Length == 0) continue;
                    if (!idx.TryGetValue(mn, out var list))
                    {
                        list = new List<Mesh>(2);
                        idx[mn] = list;
                    }
                    list.Add(m);
                }
            }
            _sharedMeshIndex = idx;
        }
    }
}
