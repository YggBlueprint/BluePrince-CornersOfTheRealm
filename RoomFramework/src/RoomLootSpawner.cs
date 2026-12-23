using System;
using System.Collections.Generic;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using Il2CppPathologicalGames;
using UnityEngine;

namespace BluePrinceRooms
{
    /// <summary>
    /// Native luck-driven random item spawner for custom rooms declaring <c>"loot"</c> in <c>room.json</c>.
    /// Integrates directly with Blue Prince's real systems:
    /// - Queries <c>/__SYSTEM/Luck Calculator</c> (<c>"Luck Calculator "</c> event) so Lucky Rabbit's Foot,
    ///   Veranda, Dowsing Rod, Blue Marigold, Verra Sacred Chapel, Root Cellar, and BalanceSubtraction
    ///   all apply natively.
    /// - Intersects <see cref="LootSpec.SpecialItems"/> against <c>/__SYSTEM/Inventory/Inventory (PreSpawn)</c>,
    ///   removing spawned special items from <c>PreSpawn</c> and adding them to <c>Inventory (EstateItems)</c>
    ///   so special items never duplicate across the estate.
    /// - Spawns real vanilla prefabs via <c>PoolManager.Pools["Pickup"]</c> (native pickup UX, audio,
    ///   "You Found" showcase, Blueprint inventory icons, and QuickSave persistence).
    /// - Evaluates native <c>/__SYSTEM/Metal Detection</c> odds when the player carries the Metal Detector.
    /// </summary>
    public static class RoomLootSpawner
    {
        private const int SentinelDropTarget = -999;
        private const float MaxLuckWaitSeconds = 0.65f;
        private const float MinSpotSeparationSq = 0.14f * 0.14f;

        private sealed class PendingRoomLoot
        {
            public CustomRoom Custom;
            public Transform RoomTransform;
            public GameObject PickupItemsGo;
            public PlayMakerFSM GoItemsFsm;
            public FsmInt GoItemsDropTargetVar;
            public bool HasGreenTag;
            public bool LuckRequested;
            public float QueuedAt;
            public float RequestedAt;
        }

        private readonly struct CandidateItem
        {
            public readonly LootItemSpec Spec;
            public readonly Transform PoolPrefab;
            public readonly GameObject PreSpawnObj;
            public readonly bool IsSpecial;

            public CandidateItem(LootItemSpec spec, Transform poolPrefab, GameObject preSpawnObj, bool isSpecial)
            {
                Spec = spec;
                PoolPrefab = poolPrefab;
                PreSpawnObj = preSpawnObj;
                IsSpecial = isSpecial;
            }
        }

        private static readonly List<PendingRoomLoot> _pending = new List<PendingRoomLoot>(4);
        private static readonly HashSet<int> _spawnedRoomIds = new HashSet<int>();
        private static readonly Dictionary<string, Transform> _pickupPrefabCache =
            new Dictionary<string, Transform>(StringComparer.OrdinalIgnoreCase);

        private static IntPtr _cachedGridPtr = IntPtr.Zero;
        private static PlayMakerFSM _luckFsm;
        private static FsmGameObject _luckCurrentPickupVar;
        private static FsmBool _luckIsGreenVar;
        private static FsmInt _luckBaseVar;
        private static FsmInt _luckDropTargetVar;
        private static float _luckMissingUntil;

        private static PlayMakerArrayListProxy _preSpawnProxy;
        private static PlayMakerArrayListProxy _estateItemsProxy;
        private static PlayMakerArrayListProxy _pickedUpProxy;
        private static PlayMakerArrayListProxy _coatCheckProxy;
        private static PlayMakerFSM _metalDetectionFsm;
        private static float _sysMissingUntil;

        internal static void Reset()
        {
            _pending.Clear();
            _spawnedRoomIds.Clear();
            _pickupPrefabCache.Clear();
            _cachedGridPtr = IntPtr.Zero;
            _luckFsm = null;
            _luckCurrentPickupVar = null;
            _luckIsGreenVar = null;
            _luckBaseVar = null;
            _luckDropTargetVar = null;
            _luckMissingUntil = 0f;
            _preSpawnProxy = null;
            _estateItemsProxy = null;
            _pickedUpProxy = null;
            _coatCheckProxy = null;
            _metalDetectionFsm = null;
            _sysMissingUntil = 0f;
        }

        internal static void MarkAlreadyHandled(Transform roomTf)
        {
            if (roomTf == null) return;
            var r = roomTf.GetComponent<Il2Cpp.Room>();
            if (r != null) _spawnedRoomIds.Add(r.GetInstanceID());
        }

        internal static void Enqueue(CustomRoom custom, Transform roomTf)
        {
            if (custom == null || roomTf == null) return;
            var loot = custom.Package?.Loot;
            if (loot == null) return;

            bool hasItems = (loot.SpecialItems != null && loot.SpecialItems.Count > 0)
                         || (loot.BasicItems != null && loot.BasicItems.Count > 0);
            bool hasMetal = loot.MetalSpots != null && (loot.MetalSpots.Gold != null || loot.MetalSpots.Key != null);
            if (!hasItems && !hasMetal) return;

            // Ensure per-day/grid caches are initialized BEFORE adding to _spawnedRoomIds / _pending,
            // otherwise the very first custom room of the day triggers Reset() inside Tick() and drops itself!
            EnsureSystemCaches();

            var r = roomTf.GetComponent<Il2Cpp.Room>();
            int roomId = r != null ? r.GetInstanceID() : roomTf.GetInstanceID();
            if (!_spawnedRoomIds.Add(roomId)) return;

            var upg = (custom.Level > 0 && custom.HasUpgrades) ? custom.Package.Upgrades[custom.Level - 1] : null;
            var tags = custom.Package.AllTags(upg);
            bool isGreen = tags != null && tags.Exists(t => string.Equals(t, "Green", StringComparison.OrdinalIgnoreCase));

            var pickupTf = roomTf.Find("_GAMEPLAY/_Pickup Items");
            GameObject pickupGo = pickupTf != null ? pickupTf.gameObject : null;
            PlayMakerFSM goItemsFsm = FindFsmByName(pickupGo, "Go Items Random");
            FsmInt dropTargetVar = FindFsmIntIgnoreCase(goItemsFsm, "DropTarget");

            var entry = new PendingRoomLoot
            {
                Custom = custom,
                RoomTransform = roomTf,
                PickupItemsGo = pickupGo,
                GoItemsFsm = goItemsFsm,
                GoItemsDropTargetVar = dropTargetVar,
                HasGreenTag = isGreen,
                LuckRequested = false,
                QueuedAt = Time.unscaledTime,
                RequestedAt = 0f
            };

            _pending.Add(entry);
            // Attempt synchronous resolution on the very first frame if Luck Calculator is idle
            Tick();
        }

        internal static void Tick()
        {
            if (_pending.Count == 0) return;

            EnsureSystemCaches();
            if (_pending.Count == 0) return;
            float now = Time.unscaledTime;

            // Process one room at a time so two simultaneous rooms never clobber Luck Calculator's Current Pickup
            var entry = _pending[0];
            if (entry == null || entry.RoomTransform == null || !entry.RoomTransform.gameObject)
            {
                _pending.RemoveAt(0);
                return;
            }

            if (!entry.LuckRequested)
            {
                if (_luckFsm != null && _luckFsm.gameObject != null && _luckFsm.gameObject.activeInHierarchy
                    && entry.PickupItemsGo != null && entry.GoItemsDropTargetVar != null)
                {
                    string state = _luckFsm.ActiveStateName ?? "";
                    if (string.Equals(state, "Item Spawn", StringComparison.OrdinalIgnoreCase))
                    {
                        entry.GoItemsDropTargetVar.Value = SentinelDropTarget;
                        if (_luckCurrentPickupVar != null) _luckCurrentPickupVar.Value = entry.PickupItemsGo;
                        if (_luckIsGreenVar != null) _luckIsGreenVar.Value = entry.HasGreenTag;

                        entry.LuckRequested = true;
                        entry.RequestedAt = now;
                        try
                        {
                            _luckFsm.SendEvent("Luck Calculator ");
                        }
                        catch (Exception ex)
                        {
                            Core.Log.Warning($"[RoomLootSpawner] Luck Calculator SendEvent failed: {ex.Message}");
                        }

                        // Check immediately if PlayMaker resolved synchronously in the same call
                        if (entry.GoItemsDropTargetVar.Value != SentinelDropTarget)
                        {
                            int dt = entry.GoItemsDropTargetVar.Value;
                            _pending.RemoveAt(0);
                            ExecuteSpawnForRoom(entry.Custom, entry.RoomTransform, dt, usedNativeLuck: true);
                        }
                        return;
                    }

                    // Luck Calculator is briefly in Loop Back; wait up to MaxLuckWaitSeconds
                    if (now - entry.QueuedAt < MaxLuckWaitSeconds)
                        return;
                }
                else if (now - entry.QueuedAt < 0.25f)
                {
                    return;
                }

                // Fallback if Luck Calculator is unavailable or busy past timeout
                int fallbackTarget = ComputeFallbackDropTarget();
                _pending.RemoveAt(0);
                ExecuteSpawnForRoom(entry.Custom, entry.RoomTransform, fallbackTarget, usedNativeLuck: false);
                return;
            }

            // Already requested from Luck Calculator: check if DropTarget was written back
            if (entry.GoItemsDropTargetVar != null && entry.GoItemsDropTargetVar.Value != SentinelDropTarget)
            {
                int dt = entry.GoItemsDropTargetVar.Value;
                _pending.RemoveAt(0);
                ExecuteSpawnForRoom(entry.Custom, entry.RoomTransform, dt, usedNativeLuck: true);
                return;
            }

            // Timeout fallback
            if (now - entry.RequestedAt >= MaxLuckWaitSeconds)
            {
                int dt = (_luckDropTargetVar != null && _luckDropTargetVar.Value >= 0 && _luckDropTargetVar.Value <= 4)
                    ? _luckDropTargetVar.Value
                    : ComputeFallbackDropTarget();
                _pending.RemoveAt(0);
                ExecuteSpawnForRoom(entry.Custom, entry.RoomTransform, dt, usedNativeLuck: false);
            }
        }

#if DEBUG
        /// <summary>
        /// Debug/verification entry point: spawns loot immediately for a placed custom room with an optional
        /// explicit drop count (or -1 to run a fresh fallback/luck roll).
        /// </summary>
        public static int ForceSpawnNow(Transform roomTf, int forcedDropCount = -1)
        {
            if (roomTf == null) return 0;
            var custom = RoomRegistry.Of(roomTf);
            if (custom == null || custom.Package?.Loot == null) return 0;
            EnsureSystemCaches();
            int dropTarget = forcedDropCount >= 0 ? forcedDropCount : ComputeFallbackDropTarget();
            return ExecuteSpawnForRoom(custom, roomTf, dropTarget, usedNativeLuck: false, ignoreDropModifier: forcedDropCount >= 0);
        }
#endif

        private static int ExecuteSpawnForRoom(
            CustomRoom custom,
            Transform roomTf,
            int rawDropTarget,
            bool usedNativeLuck,
            bool ignoreDropModifier = false)
        {
            var loot = custom?.Package?.Loot;
            if (loot == null || roomTf == null) return 0;

            try
            {
                EnsureSystemCaches();
                var pool = PoolManager.Pools.ContainsKey("Pickup") ? PoolManager.Pools["Pickup"] : null;
                if (pool == null)
                {
                    Core.Log.Warning($"[RoomLootSpawner] Pickup SpawnPool missing when spawning loot for '{custom.Package.Name}'.");
                    return 0;
                }
                EnsurePickupPrefabCache(pool);

                int minDrops = Math.Max(0, loot.MinDrops);
                int maxDrops = Math.Max(minDrops, loot.MaxDrops > 0 ? loot.MaxDrops : 4);
                int desiredCount = ignoreDropModifier
                    ? Math.Clamp(rawDropTarget, 0, Math.Max(maxDrops, rawDropTarget))
                    : Math.Clamp(rawDropTarget + loot.DropModifier, minDrops, maxDrops);

                var candidates = new List<CandidateItem>(16);

                // 1. Intersect SpecialItems with /__SYSTEM/Inventory/Inventory (PreSpawn)
                if (loot.SpecialItems != null && loot.SpecialItems.Count > 0 && _preSpawnProxy != null && _preSpawnProxy.arrayList != null)
                {
                    var preList = _preSpawnProxy.arrayList;
                    for (int i = 0; i < loot.SpecialItems.Count; i++)
                    {
                        var spec = loot.SpecialItems[i];
                        if (spec == null || string.IsNullOrWhiteSpace(spec.Item)) continue;

                        GameObject preObj = FindGameObjectInArrayList(preList, spec.Item);
                        if (preObj == null) continue;

                        // Defensive dedupe: never spawn if already in PickedUp or CoatCheck
                        if (_pickedUpProxy != null && _pickedUpProxy.arrayList != null && FindGameObjectInArrayList(_pickedUpProxy.arrayList, spec.Item) != null)
                            continue;
                        if (_coatCheckProxy != null && _coatCheckProxy.arrayList != null && FindGameObjectInArrayList(_coatCheckProxy.arrayList, spec.Item) != null)
                            continue;

                        if (_pickupPrefabCache.TryGetValue(spec.Item.Trim(), out var poolPrefab) && poolPrefab != null)
                            candidates.Add(new CandidateItem(spec, poolPrefab, preObj, isSpecial: true));
                    }
                }

                // 2. Add repeatable BasicItems
                if (loot.BasicItems != null && loot.BasicItems.Count > 0)
                {
                    for (int i = 0; i < loot.BasicItems.Count; i++)
                    {
                        var spec = loot.BasicItems[i];
                        if (spec == null || string.IsNullOrWhiteSpace(spec.Item)) continue;
                        if (_pickupPrefabCache.TryGetValue(spec.Item.Trim(), out var poolPrefab) && poolPrefab != null)
                            candidates.Add(new CandidateItem(spec, poolPrefab, null, isSpecial: false));
                        else
                            Core.Log.Warning($"[RoomLootSpawner] Basic pickup '{spec.Item}' for '{custom.Package.Name}' not found in Pickup SpawnPool.");
                    }
                }

                // 3. Draw up to desiredCount distinct non-overlapping items uniformly at random
                var usedSpots = new List<Vector3>(8);
                var spawnedNames = new List<string>(8);
                int spawnedCount = 0;

                while (spawnedCount < desiredCount && candidates.Count > 0)
                {
                    int idx = UnityEngine.Random.Range(0, candidates.Count);
                    var chosen = candidates[idx];
                    candidates.RemoveAt(idx);

                    Vector3 localPos = ToVec3(chosen.Spec.Position);
                    if (IsTooCloseToUsedSpot(localPos, usedSpots))
                        continue;

                    if (SpawnSingleLootItem(pool, roomTf, chosen.PoolPrefab, chosen.Spec))
                    {
                        usedSpots.Add(localPos);
                        spawnedNames.Add(chosen.Spec.Item);
                        spawnedCount++;

                        if (chosen.IsSpecial && chosen.PreSpawnObj != null)
                            MarkSpecialItemSpawned(chosen.PreSpawnObj);
                    }
                }

                // 4. Native Metal Detector bonus check (matches Go Items Random -> Metal Check)
                string metalDropped = TrySpawnMetalDrop(pool, roomTf, loot.MetalSpots);

                if (Core.IsVerboseEnabled)
                {
                    string summary = spawnedNames.Count > 0 ? string.Join(", ", spawnedNames) : "(none)";
                    string metalNote = !string.IsNullOrEmpty(metalDropped) ? $", metalDrop={metalDropped}" : "";
                    int baseLuck = _luckBaseVar != null ? _luckBaseVar.Value : -1;
                    Core.DebugInfo(
                        $"[RoomLootSpawner] '{custom.Package.Name}': luck={baseLuck}, rawDropTarget={rawDropTarget} (native={usedNativeLuck}), " +
                        $"desired={desiredCount}, spawned={spawnedCount} [{summary}]{metalNote}.");
                }

                return spawnedCount;
            }
            catch (Exception ex)
            {
                Core.Log.Warning($"[RoomLootSpawner] Failed spawning loot for '{custom?.Package?.Name}': {ex.Message}");
                return 0;
            }
        }

        private static bool SpawnSingleLootItem(SpawnPool pool, Transform roomTf, Transform prefabTf, LootItemSpec spec)
        {
            if (pool == null || roomTf == null || prefabTf == null || spec == null) return false;
            try
            {
                Vector3 localPos = ToVec3(spec.Position);
                Vector3 worldPos = roomTf.TransformPoint(localPos);
                Quaternion worldRot = roomTf.rotation * Quaternion.Euler(spec.Pitch, spec.Yaw, spec.Roll);

                Transform spawned = pool.Spawn(prefabTf, worldPos, worldRot);
                if (spawned == null) return false;

                if (spec.AutoSeat)
                    AutoSeatOnSurface(spawned, worldPos.y, spec.SurfaceOffset);

                Physics.SyncTransforms();
                return true;
            }
            catch (Exception ex)
            {
                Core.Log.Warning($"[RoomLootSpawner] Failed to spawn '{spec.Item}': {ex.Message}");
                return false;
            }
        }

        private static void AutoSeatOnSurface(Transform spawned, float targetSurfaceWorldY, float surfaceOffset)
        {
            if (spawned == null) return;
            try
            {
                var renderers = spawned.GetComponentsInChildren<MeshRenderer>(false);
                if (renderers == null || renderers.Length == 0) return;

                float minY = float.MaxValue;
                for (int i = 0; i < renderers.Length; i++)
                {
                    var mr = renderers[i];
                    if (mr == null || !mr.enabled) continue;
                    string n = mr.gameObject.name ?? "";
                    if (n.StartsWith("OUT_", StringComparison.OrdinalIgnoreCase) || n.StartsWith("OUT ", StringComparison.OrdinalIgnoreCase))
                        continue;
                    Bounds b = mr.bounds;
                    if (b.size.sqrMagnitude < 1e-8f) continue;
                    if (b.min.y < minY) minY = b.min.y;
                }

                if (minY < float.MaxValue)
                {
                    float deltaY = (targetSurfaceWorldY + surfaceOffset) - minY;
                    if (deltaY > -0.35f && deltaY < 0.35f)
                        spawned.position += new Vector3(0f, deltaY, 0f);
                }
            }
            catch { /* non-fatal */ }
        }

        private static void MarkSpecialItemSpawned(GameObject preSpawnObj)
        {
            if (preSpawnObj == null) return;
            try
            {
                if (_preSpawnProxy != null && _preSpawnProxy.arrayList != null)
                {
                    var pre = _preSpawnProxy.arrayList;
                    for (int i = pre.Count - 1; i >= 0; i--)
                    {
                        var item = pre[i];
                        if (item == null) continue;
                        var go = item.TryCast<GameObject>();
                        if (go != null && (go.Pointer == preSpawnObj.Pointer || string.Equals(go.name, preSpawnObj.name, StringComparison.OrdinalIgnoreCase)))
                        {
                            pre.RemoveAt(i);
                            break;
                        }
                    }
                }

                if (_estateItemsProxy != null && _estateItemsProxy.arrayList != null)
                {
                    var est = _estateItemsProxy.arrayList;
                    bool exists = false;
                    for (int i = 0; i < est.Count; i++)
                    {
                        var go = est[i]?.TryCast<GameObject>();
                        if (go != null && go.Pointer == preSpawnObj.Pointer) { exists = true; break; }
                    }
                    if (!exists)
                        est.Add(preSpawnObj);
                }
            }
            catch (Exception ex)
            {
                Core.Log.Warning($"[RoomLootSpawner] Failed updating PreSpawn/EstateItems for '{preSpawnObj.name}': {ex.Message}");
            }
        }

        private static string TrySpawnMetalDrop(SpawnPool pool, Transform roomTf, MetalSpotsSpec metal)
        {
            if (pool == null || roomTf == null || metal == null) return null;
            if (metal.Gold == null && metal.Key == null) return null;
            if (_pickedUpProxy == null || _pickedUpProxy.arrayList == null) return null;
            if (FindGameObjectInArrayList(_pickedUpProxy.arrayList, "METAL DETECTOR") == null) return null;

            try
            {
                float noRate = 0.70f;
                float coinRate = 0.20f;
                float keyRate = 0.10f;
                if (_metalDetectionFsm != null)
                {
                    var vNo = FindFsmFloatIgnoreCase(_metalDetectionFsm, "No Drop Rate");
                    var vCoin = FindFsmFloatIgnoreCase(_metalDetectionFsm, "Coin Rate");
                    var vKey = FindFsmFloatIgnoreCase(_metalDetectionFsm, "Key Rate");
                    if (vNo != null) noRate = Math.Max(0f, vNo.Value);
                    if (vCoin != null) coinRate = Math.Max(0f, vCoin.Value);
                    if (vKey != null) keyRate = Math.Max(0f, vKey.Value);
                }

                float total = noRate + coinRate + keyRate;
                if (total <= 0.0001f) return null;
                float roll = UnityEngine.Random.Range(0f, total);
                if (roll < noRate) return null;

                if (roll < noRate + coinRate && metal.Gold != null)
                {
                    if (_pickupPrefabCache.TryGetValue("1 COIN", out var coinPrefab) && coinPrefab != null)
                    {
                        var tmp = new LootItemSpec { Item = "1 COIN", Position = metal.Gold.Position, Yaw = metal.Gold.Yaw, Pitch = metal.Gold.Pitch, Roll = metal.Gold.Roll, AutoSeat = true, SurfaceOffset = 0.002f };
                        if (SpawnSingleLootItem(pool, roomTf, coinPrefab, tmp))
                        {
                            try { _metalDetectionFsm?.SendEvent("Event 1"); } catch { }
                            return "1 COIN";
                        }
                    }
                }
                else if (metal.Key != null)
                {
                    if (_pickupPrefabCache.TryGetValue("KEY E", out var keyPrefab) && keyPrefab != null)
                    {
                        float pitch = Math.Abs(metal.Key.Pitch) > 0.01f ? metal.Key.Pitch : 90f;
                        var tmp = new LootItemSpec { Item = "KEY E", Position = metal.Key.Position, Yaw = metal.Key.Yaw, Pitch = pitch, Roll = metal.Key.Roll, AutoSeat = true, SurfaceOffset = 0.002f };
                        if (SpawnSingleLootItem(pool, roomTf, keyPrefab, tmp))
                        {
                            try { _metalDetectionFsm?.SendEvent("Event 2"); } catch { }
                            return "KEY E";
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Core.Log.Warning($"[RoomLootSpawner] Metal drop check failed: {ex.Message}");
            }
            return null;
        }

        private static int ComputeFallbackDropTarget()
        {
            int luck = _luckBaseVar != null ? _luckBaseVar.Value : 10;
            if (_pickedUpProxy != null && _pickedUpProxy.arrayList != null
                && FindGameObjectInArrayList(_pickedUpProxy.arrayList, "LUCKY RABBIT'S FOOT") != null)
                luck += 3;

            float r = UnityEngine.Random.value;
            if (luck <= 5) return r < 0.20f ? 1 : 0;
            if (luck <= 10) return r < 0.25f ? 0 : (r < 0.85f ? 1 : 2);
            if (luck <= 13) return r < 0.10f ? 0 : (r < 0.65f ? 1 : 2);
            if (luck <= 16) return r < 0.45f ? 1 : (r < 0.85f ? 2 : 3);
            return r < 0.50f ? 2 : 3;
        }

        private static bool IsTooCloseToUsedSpot(Vector3 localPos, List<Vector3> usedSpots)
        {
            for (int i = 0; i < usedSpots.Count; i++)
            {
                Vector3 d = localPos - usedSpots[i];
                if (d.sqrMagnitude < MinSpotSeparationSq)
                    return true;
            }
            return false;
        }

        private static void EnsureSystemCaches()
        {
            var gm = GridManager.Instance;
            IntPtr ptr = gm != null ? gm.Pointer : IntPtr.Zero;
            if (ptr != _cachedGridPtr)
            {
                Reset();
                _cachedGridPtr = ptr;
            }

            float now = Time.unscaledTime;

            if (_luckFsm == null && now >= _luckMissingUntil)
            {
                var luckGo = GameObject.Find("/__SYSTEM/Luck Calculator"); // perf-ok: gated by GridManager pointer + 2s backoff
                if (luckGo != null)
                {
                    _luckFsm = FindFsmByName(luckGo, "Luck Calculator") ?? luckGo.GetComponent<PlayMakerFSM>();
                    if (_luckFsm != null)
                    {
                        _luckCurrentPickupVar = FindFsmGameObjectIgnoreCase(_luckFsm, "Current Pickup");
                        _luckIsGreenVar = FindFsmBoolIgnoreCase(_luckFsm, "Is Green?");
                        _luckBaseVar = FindFsmIntIgnoreCase(_luckFsm, "LUCK");
                        _luckDropTargetVar = FindFsmIntIgnoreCase(_luckFsm, "DropTarget");
                    }
                }
                if (_luckFsm == null)
                    _luckMissingUntil = now + 2.0f;
            }

            if ((_preSpawnProxy == null || _estateItemsProxy == null || _pickedUpProxy == null) && now >= _sysMissingUntil)
            {
                var sysGo = GameObject.Find("/__SYSTEM"); // perf-ok: one-shot per day + 2s backoff
                if (sysGo != null)
                {
                    var inv = sysGo.transform.Find("Inventory");
                    if (inv != null)
                    {
                        _preSpawnProxy ??= inv.Find("Inventory (PreSpawn)")?.GetComponent<PlayMakerArrayListProxy>();
                        _estateItemsProxy ??= inv.Find("Inventory (EstateItems)")?.GetComponent<PlayMakerArrayListProxy>();
                        _pickedUpProxy ??= inv.Find("Inventory (PickedUp)")?.GetComponent<PlayMakerArrayListProxy>();
                        _coatCheckProxy ??= inv.Find("Inventory (CoatCheck)")?.GetComponent<PlayMakerArrayListProxy>();
                    }
                    if (_metalDetectionFsm == null)
                    {
                        var md = sysGo.transform.Find("Metal Detection");
                        if (md != null) _metalDetectionFsm = md.GetComponent<PlayMakerFSM>();
                    }
                }
                if (_preSpawnProxy == null || _estateItemsProxy == null || _pickedUpProxy == null)
                    _sysMissingUntil = now + 2.0f;
            }
        }

        private static void EnsurePickupPrefabCache(SpawnPool pool)
        {
            if (_pickupPrefabCache.Count > 0 || pool == null) return;
            var list = pool._prefabPools;
            if (list == null) return;
            for (int i = 0; i < list.Count; i++)
            {
                var pp = list[i];
                if (pp == null || pp.prefab == null || string.IsNullOrEmpty(pp.prefab.name)) continue;
                string key = pp.prefab.name.Trim();
                if (!_pickupPrefabCache.ContainsKey(key))
                    _pickupPrefabCache[key] = pp.prefab;
            }
        }

        private static GameObject FindGameObjectInArrayList(Il2CppSystem.Collections.ArrayList list, string targetName)
        {
            if (list == null || string.IsNullOrWhiteSpace(targetName)) return null;
            string want = targetName.Trim();
            for (int i = 0; i < list.Count; i++)
            {
                var entry = list[i];
                if (entry == null) continue;
                var go = entry.TryCast<GameObject>();
                if (go != null && string.Equals(go.name?.Trim(), want, StringComparison.OrdinalIgnoreCase))
                    return go;
            }
            return null;
        }

        private static PlayMakerFSM FindFsmByName(GameObject go, string fsmName)
        {
            if (go == null) return null;
            var fsms = go.GetComponents<PlayMakerFSM>();
            if (fsms == null) return null;
            for (int i = 0; i < fsms.Length; i++)
            {
                var f = fsms[i];
                if (f != null && string.Equals(f.FsmName, fsmName, StringComparison.OrdinalIgnoreCase))
                    return f;
            }
            return fsms.Length > 0 ? fsms[0] : null;
        }

        private static FsmInt FindFsmIntIgnoreCase(PlayMakerFSM fsm, string name)
        {
            if (fsm == null || fsm.FsmVariables == null || string.IsNullOrEmpty(name)) return null;
            var exact = fsm.FsmVariables.FindFsmInt(name);
            if (exact != null) return exact;
            var arr = fsm.FsmVariables.IntVariables;
            if (arr == null) return null;
            for (int i = 0; i < arr.Length; i++)
                if (arr[i] != null && string.Equals(arr[i].Name, name, StringComparison.OrdinalIgnoreCase))
                    return arr[i];
            return null;
        }

        private static FsmBool FindFsmBoolIgnoreCase(PlayMakerFSM fsm, string name)
        {
            if (fsm == null || fsm.FsmVariables == null || string.IsNullOrEmpty(name)) return null;
            var exact = fsm.FsmVariables.FindFsmBool(name);
            if (exact != null) return exact;
            var arr = fsm.FsmVariables.BoolVariables;
            if (arr == null) return null;
            for (int i = 0; i < arr.Length; i++)
                if (arr[i] != null && string.Equals(arr[i].Name, name, StringComparison.OrdinalIgnoreCase))
                    return arr[i];
            return null;
        }

        private static FsmFloat FindFsmFloatIgnoreCase(PlayMakerFSM fsm, string name)
        {
            if (fsm == null || fsm.FsmVariables == null || string.IsNullOrEmpty(name)) return null;
            var exact = fsm.FsmVariables.FindFsmFloat(name);
            if (exact != null) return exact;
            var arr = fsm.FsmVariables.FloatVariables;
            if (arr == null) return null;
            for (int i = 0; i < arr.Length; i++)
                if (arr[i] != null && string.Equals(arr[i].Name, name, StringComparison.OrdinalIgnoreCase))
                    return arr[i];
            return null;
        }

        private static FsmGameObject FindFsmGameObjectIgnoreCase(PlayMakerFSM fsm, string name)
        {
            if (fsm == null || fsm.FsmVariables == null || string.IsNullOrEmpty(name)) return null;
            var exact = fsm.FsmVariables.FindFsmGameObject(name);
            if (exact != null) return exact;
            var arr = fsm.FsmVariables.GameObjectVariables;
            if (arr == null) return null;
            for (int i = 0; i < arr.Length; i++)
                if (arr[i] != null && string.Equals(arr[i].Name, name, StringComparison.OrdinalIgnoreCase))
                    return arr[i];
            return null;
        }

        private static Vector3 ToVec3(float[] a) => (a != null && a.Length >= 3) ? new Vector3(a[0], a[1], a[2]) : Vector3.zero;
    }
}
