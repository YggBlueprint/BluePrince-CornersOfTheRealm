using System;
using System.Collections.Generic;
using BluePrinceExpansion.World;
using BluePrinceRooms;
using HarmonyLib;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using Il2CppTMPro;
using UnityEngine;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.Chess
{
    public sealed partial class ExpandedChessManager : IExpansionModule
    {
        // --------------------------------------------------------------------
        // Inventory, Weapons & 8 Crown Rubies Queries (Zero Global Scans)
        // --------------------------------------------------------------------
        private static bool HasInventoryItemMatching(string keyword) =>
            BluePrinceFramework.Player.PlayerInventoryService.HasItem(keyword);

        private static bool HasAllRedKnightWeapons()
        {
            bool morningStar = HasInventoryItemMatching("MORNING STAR");
            bool shield = HasInventoryItemMatching("KNIGHTS SHIELD") || HasInventoryItemMatching("KNIGHT'S SHIELD");
            bool torch = HasInventoryItemMatching("TORCH");
            bool forgedOrExtra = HasInventoryItemMatching("POWER HAMMER") ||
                                 HasInventoryItemMatching("BURNING GLASS") ||
                                 HasInventoryItemMatching("SLEDGE HAMMER") ||
                                 HasInventoryItemMatching("THE AXE") ||
                                 ExpansionSaveState.Current.MoonDaggerForged;
            return morningStar && shield && torch && forgedOrExtra;
        }

        /// <summary>
        /// Public hook for all 8 distinct Fenn/Crown Ruby pickups to report a same-day pickup
        /// for the Red King trial. Resets every morning in OnNewDay.
        /// Returns true if this distinct ruby was newly added today; false if it was already
        /// collected (e.g., from a duplicated room copy).
        /// </summary>
        public static bool NotifyRedRubyPickedUpToday(string rubyId, bool withheldGem = false)
        {
            if (string.IsNullOrWhiteSpace(rubyId)) return false;
            string normalized = rubyId.Trim();
            string canonical = CanonicalizeSafeRoomKey(normalized);
            if (!string.IsNullOrEmpty(canonical))
                normalized = canonical;

            if (_rubiesPickedUpToday.Add(normalized))
            {
                if (withheldGem)
                    _rubiesWithheldFromGemsToday++;
                _instance?.NotifyRedKingHudCounterChanged(pulse: true);
                ExpansionCore.DebugInfo(
                    $"[ExpandedChess] Distinct Fenn Ruby picked up today: '{normalized}' ({_rubiesPickedUpToday.Count}/{KingRubiesRequired}, withheldGem={withheldGem}).");
                return true;
            }

            ExpansionCore.DebugInfo(
                $"[ExpandedChess] Duplicate Fenn Ruby pickup ignored for Red King count: '{normalized}' (already collected; {_rubiesPickedUpToday.Count}/{KingRubiesRequired}).");
            return false;
        }

        public static int CountRubiesPickedUpToday() => _rubiesPickedUpToday.Count;

        private void RegisterSafeRubyIfApplicable(Transform roomRoot, string cleanName)
        {
            if (roomRoot == null || string.IsNullOrEmpty(cleanName)) return;
            if (!VanillaSafeRubyRooms.Contains(cleanName) &&
                cleanName.IndexOf("Interrogation", StringComparison.OrdinalIgnoreCase) < 0)
                return;

            RegisterSafeRubyAnchor(roomRoot, cleanName);
        }

        private void CheckTrackedSafeRubiesPickedUpToday()
        {
            EnsureWatchTowerRubyAnchorCached();
            EnsureBombShelterRubyAnchorCached();
        }

        // --------------------------------------------------------------------
        // Room Color Cache & Full 45-Tile Manor Grid Tracking (O(depth), Zero Global Scans)
        // --------------------------------------------------------------------
        private void TryBuildRoomColorCache(float now, bool forceRebuild = false)
        {
            if (_cachedPlanPickerGo == null)
            {
                _cachedPlanPickerGo = GameObject.Find("/__SYSTEM/THE DRAFT/PLAN PICKER");
                _cachedPlanPickerFsm = _cachedPlanPickerGo != null ? _cachedPlanPickerGo.GetComponent<PlayMakerFSM>() : null;
            }
            if (_cachedPlanPickerGo == null)
            {
                _colorCacheRetryAt = now + 2.0f;
                return;
            }

            // PLAN PICKER State 1 waits ~5s at dawn before running room upgrades (Empty Closet,
            // Funeral Parlor, Pool Hall, Spare Room upgrades) and Throne ascension (Blue Add).
            // Populate immediately for early checks, then rebuild once upgrades have settled.
            string pickerState = _cachedPlanPickerFsm != null ? (_cachedPlanPickerFsm.ActiveStateName ?? "") : "";
            bool pickerFinishedUpgrades =
                !string.Equals(pickerState, "State 1", StringComparison.OrdinalIgnoreCase) &&
                !pickerState.StartsWith("Get Upgrade", StringComparison.OrdinalIgnoreCase) &&
                !pickerState.StartsWith("Spareroom", StringComparison.OrdinalIgnoreCase) &&
                !pickerState.StartsWith("Closet", StringComparison.OrdinalIgnoreCase) &&
                !pickerState.StartsWith("Parlor", StringComparison.OrdinalIgnoreCase) &&
                !pickerState.StartsWith("Billiard", StringComparison.OrdinalIgnoreCase) &&
                !pickerState.StartsWith("Nursery", StringComparison.OrdinalIgnoreCase) &&
                !pickerState.StartsWith("Cloister", StringComparison.OrdinalIgnoreCase) &&
                !pickerState.StartsWith("Courtyard", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(pickerState, "Blue Add", StringComparison.OrdinalIgnoreCase);

            if (!forceRebuild && _colorCacheBuilt && (_colorCachePostUpgrades || !pickerFinishedUpgrades))
            {
                if (!_colorCachePostUpgrades)
                    _colorCacheRetryAt = now + 1.5f;
                return;
            }

            _roomColorsCache.Clear();
            var proxies = _cachedPlanPickerGo.GetComponentsInChildren<PlayMakerArrayListProxy>(true);
            for (int i = 0; i < proxies.Length; i++)
            {
                var px = proxies[i];
                if (px == null || px.arrayList == null) continue;
                string color = px.gameObject.name switch
                {
                    "BLUEPRINTS" => "Blue",
                    "RED ROOMS LIST" => "Red",
                    "BLACKPRINTS" => "Black",
                    "GREEN ROOMS LIST" => "Green",
                    "BEDROOMS LIST" => "Purple",
                    "SHOPS LIST" => "Yellow",
                    "HALLWAYS LIST" => "Orange",
                    _ => null
                };
                if (color == null) continue;

                var al = px.arrayList;
                for (int j = 0; j < al.Count; j++)
                {
                    var entry = al[j];
                    if (entry == null) continue;
                    var go = entry.TryCast<GameObject>();
                    string nm = go != null ? CleanRoomName(go.name) : CleanRoomName(entry.ToString());
                    AddRoomColorCacheEntry(nm, color);

                    if (go != null)
                    {
                        var roomFsm = go.GetComponent<PlayMakerFSM>();
                        string displayName = roomFsm?.FsmVariables?.FindFsmString("ROOM NAME")?.Value;
                        if (!string.IsNullOrWhiteSpace(displayName))
                            AddRoomColorCacheEntry(CleanRoomName(displayName), color);
                    }
                }
            }

            bool justFinishedUpgrades = !_colorCachePostUpgrades && pickerFinishedUpgrades;
            _colorCacheBuilt = true;
            if (pickerFinishedUpgrades)
                _colorCachePostUpgrades = true;
            else
                _colorCacheRetryAt = now + 1.5f;

            if (justFinishedUpgrades && _seenDraftedRoomIds.Count > 0)
                ReevaluateDraftedRoomColorFlags();
        }

        private void AddRoomColorCacheEntry(string cleanName, string color)
        {
            if (string.IsNullOrEmpty(cleanName) || string.IsNullOrEmpty(color)) return;
            if (!_roomColorsCache.TryGetValue(cleanName, out var set))
            {
                set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                _roomColorsCache[cleanName] = set;
            }
            set.Add(color);
        }

        private void ReevaluateDraftedRoomColorFlags()
        {
            var pool = ExpansionSceneCache.GetRoomSpawnPools();
            if (pool == null) return;

            bool hasRed = false;
            bool hasNonBlue = false;
            for (int i = 0; i < pool.transform.childCount; i++)
            {
                var ch = pool.transform.GetChild(i);
                if (ch == null || !ch.gameObject.activeInHierarchy) continue;
                if (IsOuterRoomPosition(ch.position)) continue;

                string cleanName = CleanRoomName(ch.name);
                if (IsRoomColor(cleanName, "Red"))
                    hasRed = true;
                if (!IsRoomValidForBlueCourt(cleanName))
                    hasNonBlue = true;
            }

            _draftedRedRoomToday = hasRed;
            _draftedNonBlueManorRoomToday = hasNonBlue;
        }

        private void ScanNewlyDraftedRooms(bool force)
        {
            var pool = ExpansionSceneCache.GetRoomSpawnPools();
            if (pool == null) return;

            int poolCount = pool.transform.childCount;
            var gm = GridManager.Instance;
            int instCount = gm != null && gm.InstantiatedRoomList != null ? gm.InstantiatedRoomList.Count : -1;
            if (!force && poolCount == _lastScannedPoolChildCount && instCount == _lastScannedInstantiatedCount)
                return;

            _lastScannedPoolChildCount = poolCount;
            _lastScannedInstantiatedCount = instCount;

            if (!_colorCacheBuilt || !_colorCachePostUpgrades)
                TryBuildRoomColorCache(Time.unscaledTime);

            for (int i = 0; i < poolCount; i++)
            {
                var ch = pool.transform.GetChild(i);
                if (ch == null || !ch.gameObject.activeInHierarchy) continue;

                string cleanName = CleanRoomName(ch.name);
                // Check safe rubies BEFORE skipping Outer Room so Bomb Shelter's safe ruby is tracked!
                RegisterSafeRubyIfApplicable(ch, cleanName);

                // Track whether ANY new room (Manor or Outer Room) has been drafted today,
                // excluding permanent pre-placed anchors (Entrance Hall, Antechamber, Foundation, Room 46)
                // and Corarica Permafrost rooms preserved overnight from yesterday.
                if (!_draftedNewRoomToday
                    && ch.position.y >= -4.0f
                    && !IsPermanentPreplacedRoom(cleanName)
                    && !Powers.CoraricaPermafrost.IsPreservedRoomTransform(ch))
                    _draftedNewRoomToday = true;

                if (IsOuterRoomPosition(ch.position)) continue;

                int cellKey = WorldToManorCellKey(ch.position);
                if (cellKey >= 0) _manorGridCells.Add(cellKey);

                int id = ch.gameObject.GetInstanceID();
                if (!_seenDraftedRoomIds.Add(id)) continue;

                if (BlueChessActiveToday || RedChessActiveToday)
                {
                    _nextTintSweep = Time.unscaledTime + 0.20f;
                    _nextBakeRetryAt = Time.unscaledTime + 0.55f;
                }

                if (IsRoomColor(cleanName, "Red"))
                    _draftedRedRoomToday = true;

                if (!IsRoomValidForBlueCourt(cleanName))
                    _draftedNonBlueManorRoomToday = true;
            }
        }

        private int CountFullManorTiles()
        {
            // Entrance Hall sits at (col=2, rank=0) and Antechamber at (col=2, rank=8);
            // add those two fixed manor anchors if not already inside Room Spawn Pools.
            _manorGridCells.Add(0 * 5 + 2); // C1 Entrance Hall
            _manorGridCells.Add(8 * 5 + 2); // C9 Antechamber
            return _manorGridCells.Count;
        }

        private static int WorldToManorCellKey(Vector3 pos)
        {
            int col = Mathf.RoundToInt((pos.x - 15f) / 10f);
            int rank = Mathf.RoundToInt((pos.z - 15f) / 10f);
            if (col < 0 || col > 4 || rank < 0 || rank > 8) return -1;
            return rank * 5 + col;
        }

        private bool IsRoomColor(string roomName, string color)
        {
            if (string.IsNullOrWhiteSpace(roomName)) return false;
            string clean = CleanRoomName(roomName);
            if (string.Equals(color, "Pink", StringComparison.OrdinalIgnoreCase) && SigilManager.IsPinkRoom(clean))
                return true;

            if (_roomColorsCache.TryGetValue(clean, out var set))
                return set.Contains(color);

            if (string.Equals(color, "Red", StringComparison.OrdinalIgnoreCase) && FallbackRedRooms.Contains(clean))
                return true;
            if (string.Equals(color, "Blue", StringComparison.OrdinalIgnoreCase) && FallbackBlueRooms.Contains(clean))
                return true;

            return false;
        }

        private bool IsRoomValidForBlueCourt(string cleanName)
        {
            if (string.IsNullOrWhiteSpace(cleanName)) return true;
            if (cleanName.Equals("Entrance Hall", StringComparison.OrdinalIgnoreCase) ||
                cleanName.Equals("Antechamber", StringComparison.OrdinalIgnoreCase) ||
                cleanName.Equals("The Foundation", StringComparison.OrdinalIgnoreCase) ||
                cleanName.Equals("Foundation", StringComparison.OrdinalIgnoreCase) ||
                cleanName.Equals("Room 46", StringComparison.OrdinalIgnoreCase))
                return true;

            // Aquarium (and its Goldfish / Starfish / Electric Eel upgrades) counts as all colors
            // including Blue — partially blue rooms do not fail the Red Queen challenge.
            if (cleanName.IndexOf("Aquarium", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            // Ascended Throne of the Blue Prince counts as Blue!
            if (cleanName.IndexOf("Throne", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                if (BlueMarigoldController.HasAscendedThrone())
                    return true;
                return IsRoomColor(cleanName, "Blue");
            }

            // Any room that counts as Blue (including partially blue / multi-color rooms
            // such as Aquarium or upgraded Spare Room variants that remain in BLUEPRINTS)
            // is valid for the Red Queen's Blue Court.
            return IsRoomColor(cleanName, "Blue");
        }

        public static bool IsRoomColorCachePostUpgrades =>
            _instance != null && _instance._colorCachePostUpgrades;

        /// <summary>
        /// Returns true if <paramref name="roomName"/> counts as a Red Room, including
        /// Aquarium (all colors), partially-Red rooms, and Red-upgraded rooms in
        /// <c>PLAN PICKER/RED ROOMS LIST</c>.
        /// </summary>
        public static bool IsRedRoomName(string roomName)
        {
            if (string.IsNullOrWhiteSpace(roomName)) return false;
            string clean = CleanRoomName(roomName);
            if (clean.IndexOf("Aquarium", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            if (_instance != null)
            {
                if (!_instance._colorCacheBuilt)
                    _instance.TryBuildRoomColorCache(Time.unscaledTime);
                if (_instance.IsRoomColor(clean, "Red"))
                    return true;
            }
            return FallbackRedRooms.Contains(clean);
        }

        /// <summary>
        /// Returns true if <paramref name="roomName"/> counts as a Blue Room, including
        /// Aquarium (all colors), partially-Blue rooms, and Blue-upgraded rooms in
        /// <c>PLAN PICKER/BLUEPRINTS</c>.
        /// </summary>
        public static bool IsBlueRoomName(string roomName)
        {
            if (string.IsNullOrWhiteSpace(roomName)) return false;
            string clean = CleanRoomName(roomName);
            if (clean.IndexOf("Aquarium", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            if (_instance != null)
            {
                if (!_instance._colorCacheBuilt)
                    _instance.TryBuildRoomColorCache(Time.unscaledTime);
                if (_instance.IsRoomColor(clean, "Blue"))
                    return true;
            }
            return FallbackBlueRooms.Contains(clean);
        }

#if DEBUG
        public static string DebugEvaluateBlueCourt(string roomName)
        {
            if (_instance == null) return "no-instance";
            _instance.TryBuildRoomColorCache(Time.unscaledTime, forceRebuild: false);
            string clean = CleanRoomName(roomName);
            bool valid = _instance.IsRoomValidForBlueCourt(clean);
            bool isBlue = _instance.IsRoomColor(clean, "Blue");
            bool isRed = _instance.IsRoomColor(clean, "Red");
            string colors = _instance._roomColorsCache.TryGetValue(clean, out var set)
                ? string.Join(",", set)
                : "(fallback)";
            return $"room='{clean}' validBlueCourt={valid} isBlue={isBlue} isRed={isRed} cachePostUpgrades={_instance._colorCachePostUpgrades} colors=[{colors}]";
        }

        public static string DebugGetRedQueenStatus()
        {
            if (_instance == null) return "no-instance";
            return $"active={ActiveRedTrialToday} failed={RedTrialFailedToday} nonBlueDrafted={_instance._draftedNonBlueManorRoomToday} " +
                   $"redDrafted={_instance._draftedRedRoomToday} tiles={_instance.CountFullManorTiles()}/{QueenFullManorTiles} " +
                   $"cacheBuilt={_instance._colorCacheBuilt} postUpgrades={_instance._colorCachePostUpgrades} cacheEntries={_instance._roomColorsCache.Count}";
        }
#endif

        private static bool IsPermanentPreplacedRoom(string cleanName)
        {
            if (string.IsNullOrWhiteSpace(cleanName)) return true;
            return cleanName.Equals("Entrance Hall", StringComparison.OrdinalIgnoreCase) ||
                   cleanName.Equals("Antechamber", StringComparison.OrdinalIgnoreCase) ||
                   cleanName.Equals("The Foundation", StringComparison.OrdinalIgnoreCase) ||
                   cleanName.Equals("Foundation", StringComparison.OrdinalIgnoreCase) ||
                   cleanName.Equals("Room 46", StringComparison.OrdinalIgnoreCase);
        }

        // --------------------------------------------------------------------
        // Chess Piece Tinting (All 32 Baked + Standalone Rooms) & Precipice Lit Tile Coloring
        // --------------------------------------------------------------------
        private void TintChessPieces(bool isBlueMode, bool forceDiscover = false)
        {
            var tintedSet = isBlueMode ? _tintedBlueRenderers : _tintedRedRenderers;
            Color tintColor = isBlueMode ? RoyalBlueTint : CrimsonRedTint;

            var pool = ExpansionSceneCache.GetRoomSpawnPools();
            if (pool == null) return;

            // 1. Discover any newly spawned chess rooms under Room Spawn Pools (change-gated)
            DiscoverTrackedChessRooms(pool.transform, isBlueMode, tintColor, tintedSet, forceDiscover);

            // 2. Sync all tracked baked chess rooms (waits cleanly while distant rooms have IsRoomSet == false,
            //    paints the instant Addressables finishes loading, and re-binds split meshes / materials on reload)
            SyncTrackedBakedChessRooms(isBlueMode, tintColor);
        }

        private void DiscoverTrackedChessRooms(
            Transform poolRoot,
            bool isBlueMode,
            Color tintColor,
            HashSet<int> tintedSet,
            bool forceDiscover)
        {
            int childCount = poolRoot.childCount;
            int prevCount = isBlueMode ? _lastBlueChessPoolCount : _lastRedChessPoolCount;
            if (!forceDiscover && childCount == prevCount)
                return;

            if (isBlueMode) _lastBlueChessPoolCount = childCount;
            else _lastRedChessPoolCount = childCount;

            for (int i = 0; i < childCount; i++)
            {
                var roomTf = poolRoot.GetChild(i);
                if (roomTf == null || !roomTf.gameObject.activeInHierarchy) continue;

                Vector3 pos = roomTf.position;
                if (pos.y < -50f) continue; // Ignore parked/recycled rooms at (-1000, -1000, -1000)

                int roomId = roomTf.gameObject.GetInstanceID();
                int modeKey = roomId * 2 + (isBlueMode ? 1 : 0);

                string cleanName = CleanRoomName(roomTf.name);
                if (BakedChessSpecsByRoom.TryGetValue(cleanName, out var specs) && specs != null && specs.Count > 0)
                {
                    bool hasMatchingColor = false;
                    for (int s = 0; s < specs.Count; s++)
                    {
                        if (specs[s].IsWhite == isBlueMode) { hasMatchingColor = true; break; }
                    }

                    if (hasMatchingColor && _trackedBakedRoomKeys.Add(modeKey))
                    {
                        _trackedBakedChessRooms.Add(new TrackedBakedChessRoom
                        {
                            Key = modeKey,
                            RoomTf = roomTf,
                            RoomComp = roomTf.GetComponent<Room>(),
                            CleanName = cleanName,
                            IsBlueMode = isBlueMode,
                            IsOuterRoom = IsOuterRoomPosition(pos),
                            Specs = specs,
                            Records = new List<OriginalBakedMeshRecord>(specs.Count),
                            WasLoaded = false,
                            LoadedScanAttempts = 0
                        });
                    }
                    continue;
                }

                // Fallback standalone renderer scan for any custom/modded rooms (once per loaded room instance)
                if (!_scannedStandaloneRoomIds.Contains(modeKey))
                {
                    var roomComp = roomTf.GetComponent<Room>();
                    if (roomComp != null && !roomComp.IsRoomSet)
                        continue;

                    TintRenderersUnder(roomTf, isBlueMode, tintColor, tintedSet, inChessChamber: false);
                    _scannedStandaloneRoomIds.Add(modeKey);
                }
            }
        }

        private Transform GetStandaloneCullingTransform()
        {
            if (_cachedStandaloneCullingTf != null)
                return _cachedStandaloneCullingTf;
            float now = Time.unscaledTime;
            if (now < _standaloneCullingRetryAt)
                return null;
            _standaloneCullingRetryAt = now + 2.0f;
            var standalone = GameBridge.FindSceneObject("Standalone Rooms");
            if (standalone != null)
                _cachedStandaloneCullingTf = standalone.transform.Find("Standalone Culling");
            return _cachedStandaloneCullingTf;
        }

        private void SyncTrackedBakedChessRooms(bool isBlueMode, Color tintColor)
        {
            for (int i = 0; i < _trackedBakedChessRooms.Count; i++)
            {
                var entry = _trackedBakedChessRooms[i];
                if (entry == null || entry.IsBlueMode != isBlueMode) continue;
                if (entry.RoomTf == null || !entry.RoomTf.gameObject.activeInHierarchy)
                {
                    entry.WasLoaded = false;
                    continue;
                }

                // Distant Manor rooms have Addressables meshes cleared (Room.IsRoomSet == false, sharedMesh == null).
                // Wait patiently with zero work until GridManager streams this room back in — NEVER give up permanently!
                bool isLoaded = entry.IsOuterRoom || entry.RoomComp == null || entry.RoomComp.IsRoomSet;
                if (!isLoaded)
                {
                    entry.WasLoaded = false;
                    continue;
                }

                bool justLoaded = !entry.WasLoaded;
                if (justLoaded)
                    entry.LoadedScanAttempts = 0;

                // 1. Fast O(1) re-bind for already-resolved chess piece meshes after Addressables unload -> reload
                if (entry.Records.Count > 0)
                    ReapplyCachedBakedRecords(entry, justLoaded);

                // 2. One-shot scan when room first loads (or multi-variant rooms like Freezer/Study/Throne)
                bool needsScan =
                    (entry.Records.Count == 0 && entry.LoadedScanAttempts < 6) ||
                    (entry.Specs.Count > 1 && entry.LoadedScanAttempts < 4);

                if (needsScan)
                    ScanAndPaintBakedChessRoom(entry, tintColor);

                entry.WasLoaded = true;
            }
        }

        private static void ReapplyCachedBakedRecords(TrackedBakedChessRoom entry, bool justLoaded)
        {
            for (int r = 0; r < entry.Records.Count; r++)
            {
                var rec = entry.Records[r];
                if (rec == null || rec.Filter == null || rec.Renderer == null) continue;

                var curMesh = rec.Filter.sharedMesh;
                if (curMesh == null) continue;

                if (rec.ClonedMesh != null)
                {
                    // Path B (split mesh): AddressablesManager.SetRoomMeshes overwrites sharedMesh with the original
                    // mesh whenever the player leaves and returns — immediately re-bind our cached split mesh!
                    if (curMesh.Pointer != rec.ClonedMesh.Pointer)
                    {
                        rec.OriginalMesh = curMesh;
                        rec.Filter.sharedMesh = rec.ClonedMesh;
                        if (rec.PaintedMaterials != null)
                            rec.Renderer.sharedMaterials = rec.PaintedMaterials;
                    }
                }
                else if (rec.PaintedMaterial != null && rec.PaintedMaterials != null)
                {
                    // Path A (submesh material swap): zero-alloc check for slot 0; check multi-slot on reload transitions
                    if (rec.PaintedMaterialIndex == 0)
                    {
                        var curMat0 = rec.Renderer.sharedMaterial;
                        if (curMat0 == null || curMat0.Pointer != rec.PaintedMaterial.Pointer)
                            rec.Renderer.sharedMaterials = rec.PaintedMaterials;
                    }
                    else if (justLoaded)
                    {
                        var mats = rec.Renderer.sharedMaterials;
                        if (mats == null || rec.PaintedMaterialIndex >= mats.Length ||
                            mats[rec.PaintedMaterialIndex] == null ||
                            mats[rec.PaintedMaterialIndex].Pointer != rec.PaintedMaterial.Pointer)
                        {
                            rec.Renderer.sharedMaterials = rec.PaintedMaterials;
                        }
                    }
                }
            }
        }

        private void ScanAndPaintBakedChessRoom(TrackedBakedChessRoom entry, Color tintColor)
        {
            int matchedAny = 0;
            bool anyLoadedMesh = false;

            matchedAny += ScanTransformForBakedChessSpecs(entry.RoomTf, entry, tintColor, ref anyLoadedMesh);

            // Outer Rooms (e.g. Blessing of the Monk) reparent _CULLABLE into /Standalone Rooms/Standalone Culling
            if (entry.IsOuterRoom && matchedAny == 0)
            {
                var standaloneCulling = GetStandaloneCullingTransform();
                if (standaloneCulling != null)
                    matchedAny += ScanTransformForBakedChessSpecs(standaloneCulling, entry, tintColor, ref anyLoadedMesh);
            }

            if (matchedAny > 0)
            {
                ExpansionCore.DebugInfo(
                    $"[ExpandedChess] Painted {matchedAny} {(entry.IsBlueMode ? "Blue (White)" : "Red (Black)")} chess piece mesh(es) in '{entry.CleanName}'.");
            }

            // Only advance loaded scan attempts once at least one MeshFilter actually has a streamed Mesh
            // (never burn attempts while meshes are still null / streaming).
            if (anyLoadedMesh)
                entry.LoadedScanAttempts++;
        }

        private int ScanTransformForBakedChessSpecs(
            Transform searchRoot,
            TrackedBakedChessRoom entry,
            Color tintColor,
            ref bool anyLoadedMesh)
        {
            var filters = searchRoot.GetComponentsInChildren<MeshFilter>(true);
            int matched = 0;

            for (int f = 0; f < filters.Length; f++)
            {
                var mf = filters[f];
                if (mf == null) continue;

                var mesh = mf.sharedMesh;
                if (mesh == null) continue;
                anyLoadedMesh = true;

                int mfId = mf.GetInstanceID();
                if (_paintedBakedFilterIds.Contains(mfId))
                    continue;

                int vCount = mesh.vertexCount;
                int subCount = mesh.subMeshCount;

                for (int s = 0; s < entry.Specs.Count; s++)
                {
                    var spec = entry.Specs[s];
                    if (spec.IsWhite != entry.IsBlueMode) continue;
                    if (vCount != spec.VertexCount || subCount != spec.SubMeshCount) continue;
                    if (spec.SubMeshIndex < 0 || spec.SubMeshIndex >= subCount) continue;

                    uint subIdxCount = mesh.GetIndexCount(spec.SubMeshIndex);
                    if ((int)subIdxCount != spec.SubMeshIndexCount) continue;

                    var mr = mf.GetComponent<MeshRenderer>();
                    if (mr == null) continue;

                    var rec = ApplyBakedChessSpec(mf, mr, mesh, spec, entry.IsBlueMode, tintColor);
                    if (rec != null)
                    {
                        _paintedBakedFilterIds.Add(mfId);
                        entry.Records.Add(rec);
                        matched++;
                        break;
                    }
                }
            }

            return matched;
        }

        private OriginalBakedMeshRecord ApplyBakedChessSpec(MeshFilter mf, MeshRenderer mr, Mesh origMesh, BakedChessSpec spec, bool isBlue, Color tintColor)
        {
            var origMats = mr.sharedMaterials;
            if (origMats == null || origMats.Length == 0) return null;

            int matIdx = spec.SubMeshIndex < origMats.Length ? spec.SubMeshIndex : 0;
            var srcMat = origMats[matIdx];
            if (srcMat == null) return null;

            var paintedMat = GetOrCreateTintedChessMaterial(srcMat, isBlue, tintColor);

            // Fast path A: The entire submesh (or entire standalone mesh) IS the chess piece — just swap that submesh's material!
            if (spec.IndexStart == 0 && spec.IndexCount == spec.SubMeshIndexCount)
            {
                var origCopy = new Material[origMats.Length];
                for (int k = 0; k < origMats.Length; k++) origCopy[k] = origMats[k];

                var updated = new Material[origMats.Length];
                for (int k = 0; k < origMats.Length; k++) updated[k] = origMats[k];
                updated[matIdx] = paintedMat;
                mr.sharedMaterials = updated;

                var recA = new OriginalBakedMeshRecord
                {
                    Filter = mf,
                    Renderer = mr,
                    OriginalMesh = origMesh,
                    ClonedMesh = null,
                    OriginalMaterials = origCopy,
                    PaintedMaterials = updated,
                    PaintedMaterial = paintedMat,
                    PaintedMaterialIndex = matIdx
                };
                _originalBakedMeshes.Add(recA);
                return recA;
            }

            // Path B: Chess piece is baked inside a larger readable SMC submesh -> clone mesh & split those exact triangles into a new submesh!
            if (!origMesh.isReadable)
            {
                ExpansionCore.Log.Warning($"[ExpandedChess] Baked chess mesh in '{spec.RoomName}' is not readable; skipping partial split.");
                return null;
            }

            var subTris = origMesh.GetTriangles(spec.SubMeshIndex);
            if (subTris == null || spec.IndexStart < 0 || spec.IndexStart + spec.IndexCount > subTris.Length)
                return null;

            int origLen = subTris.Length;
            int pieceLen = spec.IndexCount;
            int keepLen = origLen - pieceLen;

            var keepTris = new int[keepLen];
            var pieceTris = new int[pieceLen];

            int before = spec.IndexStart;
            int afterStart = spec.IndexStart + pieceLen;
            int afterLen = origLen - afterStart;

            for (int i = 0; i < before; i++) keepTris[i] = subTris[i];
            for (int i = 0; i < pieceLen; i++) pieceTris[i] = subTris[before + i];
            for (int i = 0; i < afterLen; i++) keepTris[before + i] = subTris[afterStart + i];

            var cloned = Object.Instantiate(origMesh);
            cloned.name = (isBlue ? "CotR_BlueBaked_" : "CotR_RedBaked_") + (origMesh.name ?? spec.RoomName);
            cloned.hideFlags = HideFlags.DontUnloadUnusedAsset;

            int origSubCount = cloned.subMeshCount;
            cloned.subMeshCount = origSubCount + 1;
            cloned.SetTriangles(keepTris, spec.SubMeshIndex);
            cloned.SetTriangles(pieceTris, origSubCount);

            var origCopyB = new Material[origMats.Length];
            for (int k = 0; k < origMats.Length; k++) origCopyB[k] = origMats[k];

            int newMatLen = Math.Max(origMats.Length, origSubCount) + 1;
            var updatedMats = new Material[newMatLen];
            for (int k = 0; k < origMats.Length; k++) updatedMats[k] = origMats[k];
            for (int k = origMats.Length; k < origSubCount; k++) updatedMats[k] = srcMat;
            updatedMats[origSubCount] = paintedMat;

            mf.sharedMesh = cloned;
            mr.sharedMaterials = updatedMats;

            var recB = new OriginalBakedMeshRecord
            {
                Filter = mf,
                Renderer = mr,
                OriginalMesh = origMesh,
                ClonedMesh = cloned,
                OriginalMaterials = origCopyB,
                PaintedMaterials = updatedMats,
                PaintedMaterial = paintedMat,
                PaintedMaterialIndex = origSubCount
            };
            _originalBakedMeshes.Add(recB);
            return recB;
        }

        private Material GetOrCreateTintedChessMaterial(Material src, bool isBlue, Color tint)
        {
            var cache = isBlue ? _blueMatCache : _redMatCache;
            var solidTex = isBlue ? GetSolidTex(ref _blueSolidTex, RoyalBlueTint) : GetSolidTex(ref _redSolidTex, CrimsonRedTint);
            int key = src.GetInstanceID();
            if (!cache.TryGetValue(key, out var mat) || mat == null)
            {
                mat = new Material(src)
                {
                    name = (isBlue ? "CotR_BlueChess_" : "CotR_RedChess_") + src.name,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                if (mat.HasProperty("_ColorTex")) mat.SetTexture("_ColorTex", solidTex);
                if (mat.HasProperty("_SpecularOpacity")) mat.SetFloat("_SpecularOpacity", 0.005f);
                if (mat.HasProperty("_Color")) mat.SetColor("_Color", tint);
                if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", tint);
                cache[key] = mat;
            }
            return mat;
        }

        private void DestroyClonedBakedMeshesOnNewDay()
        {
            for (int i = 0; i < _originalBakedMeshes.Count; i++)
            {
                var rec = _originalBakedMeshes[i];
                if (rec != null && rec.ClonedMesh != null)
                {
                    try { Object.Destroy(rec.ClonedMesh); } catch { }
                }
            }
            _originalBakedMeshes.Clear();
        }

        // --------------------------------------------------------------------
        // Precipice Chessboard Activated Tile Coloring (Bright Blue / Bright Red)
        // --------------------------------------------------------------------
        private static readonly string[] ChessSlotOnNames = { "Pawn On", "Knight On", "Bishop On", "King On", "Rook On", "Queen On" };
        private static readonly string[] ChessSlotSquareNames = { "Pawn Square", "Knight Square", "Bishop Square", "King Square", "Rook Square", "Queen Square" };
        private static readonly string[] ChessSlotFoundNames = { "Found Pawn", "Found Knight", "Found Bishop", "Found King", "Found Rook", "Found Queen" };

        private bool EnsureChessFsmCached(float now)
        {
            if (_cachedChessFsm != null && _cachedInitialClickFsm != null) return true;
            if (now < _chessFsmRetryAt) return _cachedChessFsm != null;

            var candle = ExpansionSceneCache.GetCandleRoom();
            if (candle == null)
            {
                _chessFsmRetryAt = now + 2.0f;
                return false;
            }

            if (_cachedInitialClickFsm == null)
            {
                Transform icTf = candle.transform.Find("_CULLABLE - candle room/_STATIC/cullabe - PRECiPICE/Chess Room/_GAMEPLAY/initial click");
                if (icTf != null)
                    _cachedInitialClickFsm = icTf.GetComponent<PlayMakerFSM>();
            }

            if (_cachedChessFsm != null)
                return true;

            Transform fsmTf = candle.transform.Find("_CULLABLE - candle room/_STATIC/cullabe - PRECiPICE/Chess Room/_GAMEPLAY/ChessGameManager/CHESS FSM");
            var fsm = fsmTf != null ? fsmTf.GetComponent<PlayMakerFSM>() : null;
            if (fsm == null || fsm.FsmVariables == null)
            {
                _chessFsmRetryAt = now + 2.0f;
                return false;
            }

            _cachedChessFsm = fsm;
            for (int i = 0; i < 6; i++)
            {
                _chessSlotOn[i] = fsm.FsmVariables.FindFsmBool(ChessSlotOnNames[i]);
                _chessSlotSquare[i] = fsm.FsmVariables.FindFsmGameObject(ChessSlotSquareNames[i]);
                _chessSlotFound[i] = fsm.FsmVariables.FindFsmGameObject(ChessSlotFoundNames[i]);
            }

            // Capture canonical unlit board material once from an unlit ChessTable tile
            Transform tableTf = candle.transform.Find("_CULLABLE - candle room/_STATIC/cullabe - PRECiPICE/Chess Room/_GAMEPLAY/ChessTable");
            if (tableTf != null)
            {
                for (int t = 1; t <= 45; t++)
                {
                    var sq = tableTf.Find(t.ToString());
                    var mr = sq != null ? sq.GetComponent<MeshRenderer>() : null;
                    var sm = mr != null ? mr.sharedMaterial : null;
                    if (sm != null && (sm.name ?? "").IndexOf("Bequest", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        _unlitBoardMat = sm;
                        break;
                    }
                }
            }
            return true;
        }

        /// <summary>
        /// True when all 6 Precipice chess puzzle slots (Pawn, Knight, Bishop, King, Rook, Queen) are
        /// placed on matching house tiles AND every matched house piece matches <paramref name="wantWhite"/>
        /// (true = all 6 White/Blue glowing tiles; false = all 6 Black/Red glowing tiles).
        /// </summary>
        private bool AreAllSixSlotsMatchingColor(bool wantWhite)
        {
            for (int k = 0; k < 6; k++)
            {
                var onVar = _chessSlotOn[k];
                if (onVar == null || !onVar.Value) return false;

                var foundGo = _chessSlotFound[k]?.Value;
                if (foundGo == null) return false;

                bool? pieceIsWhite = ResolveFoundPieceRoomIsWhite(foundGo);
                if (pieceIsWhite == null)
                {
                    var rend = foundGo.GetComponentInChildren<Renderer>(true);
                    if (rend != null) pieceIsWhite = ClassifyPieceIsWhite(rend);
                }

                if (!pieceIsWhite.HasValue || pieceIsWhite.Value != wantWhite)
                    return false;
            }
            return true;
        }

        private void TickPrecipiceChessSolveDetection(float now)
        {
            if (_handledCurrentChessSolve || _pendingPermanentUnlockColor != PendingChessUnlockColor.None)
                return;
            if (!EnsureChessFsmCached(now) || _cachedChessFsm == null)
                return;

            string stateName = _cachedChessFsm.ActiveStateName ?? "";
            if (!string.Equals(stateName, "Win - Open the Pieces Animation", StringComparison.OrdinalIgnoreCase))
                return;

            _handledCurrentChessSolve = true;

            bool all6Blue = BlueChessActiveToday && AreAllSixSlotsMatchingColor(wantWhite: true);
            bool all6Red = RedChessActiveToday && AreAllSixSlotsMatchingColor(wantWhite: false);

            if (all6Blue)
            {
                if (!ExpansionSaveState.Current.EntranceHallChessBoardUnlocked)
                {
                    _pendingPermanentUnlockColor = PendingChessUnlockColor.Blue;
                    _pendingUnlockWaitStartedAt = now;
                    _solveAnimState4EnteredAt = 0f;
                    ExpansionCore.DebugInfo("[ExpandedChess] All 6 Blue chess pieces solved! Waiting for regular solve animation to finish before Permanent Unlock flow.");
                }
                else
                {
                    ExpansionCore.DebugInfo("[ExpandedChess] All 6 Blue chess pieces solved (Entrance Hall Blue pieces already permanently unlocked).");
                }
            }
            else if (all6Red)
            {
                if (!ExpansionSaveState.Current.RedChessBoardUnlocked)
                {
                    _pendingPermanentUnlockColor = PendingChessUnlockColor.Red;
                    _pendingUnlockWaitStartedAt = now;
                    _solveAnimState4EnteredAt = 0f;
                    ExpansionCore.DebugInfo("[ExpandedChess] All 6 Red chess pieces solved! Waiting for regular solve animation to finish before Permanent Unlock flow.");
                }
                else
                {
                    ExpansionCore.DebugInfo("[ExpandedChess] All 6 Red chess pieces solved (Entrance Hall Red pieces already permanently unlocked).");
                }
            }
        }

        private void TickPendingChessPermanentUnlock(float now)
        {
            if (_pendingPermanentUnlockColor == PendingChessUnlockColor.None)
                return;
            if (PermanentUnlockManager.IsSequenceRunning)
                return;

            if (_cachedInitialClickFsm == null)
                EnsureChessFsmCached(now);

            var player = ExpansionSceneCache.GetPlayerObject();
            var fpc = player != null ? player.GetComponent<FirstPersonController>() : null;
            bool playerUnfrozen = fpc != null && fpc.enabled;

            string icState = _cachedInitialClickFsm != null ? (_cachedInitialClickFsm.ActiveStateName ?? "") : "";
            bool inFinalState = string.Equals(icState, "State 4", StringComparison.OrdinalIgnoreCase);

            bool ready = false;
            if (inFinalState)
            {
                if (_solveAnimState4EnteredAt <= 0f)
                    _solveAnimState4EnteredAt = now;

                // Wait until vanilla's `State 4` QuickUnfreeze has re-enabled FirstPersonController so
                // PermanentUnlockManager captures `_wasFpsEnabled = true` and restores control cleanly afterward.
                ready = playerUnfrozen || (now - _solveAnimState4EnteredAt >= 0.85f);
            }
            else if (now - _pendingUnlockWaitStartedAt >= 25.0f && playerUnfrozen)
            {
                ready = true;
            }

            if (!ready) return;

            var color = _pendingPermanentUnlockColor;
            _pendingPermanentUnlockColor = PendingChessUnlockColor.None;
            _solveAnimState4EnteredAt = 0f;

            string unlockId = color == PendingChessUnlockColor.Blue
                ? EntranceChessBlueUnlockId
                : EntranceChessRedUnlockId;

            PermanentUnlockManager.TriggerUnlock(
                unlockId,
                preFadeAnimDelay: 0.55f,
                cameraLookTarget: null);
        }

        private void SyncPrecipiceLitTileColors(float now)
        {
            if (!EnsureChessFsmCached(now)) return;

            IntPtr unlitPtr = _unlitBoardMat != null ? _unlitBoardMat.Pointer : IntPtr.Zero;

            for (int k = 0; k < 6; k++)
            {
                var onVar = _chessSlotOn[k];
                if (onVar == null || !onVar.Value) continue;

                var sqGo = _chessSlotSquare[k]?.Value;
                var foundGo = _chessSlotFound[k]?.Value;
                if (sqGo == null || foundGo == null) continue;

                bool? pieceIsWhite = ResolveFoundPieceRoomIsWhite(foundGo);
                if (pieceIsWhite == null) continue;

                bool wantBlue = BlueChessActiveToday && pieceIsWhite.Value;
                bool wantRed = RedChessActiveToday && !pieceIsWhite.Value;
                if (!wantBlue && !wantRed) continue;

                var mr = GetCachedTileRenderer(sqGo);
                if (mr == null) continue;

                var curMat = mr.sharedMaterial;
                if (curMat == null) continue;

                // Wait until vanilla State 2 has swapped the tile off Bequest__MasterMaterial onto its bright white lit material
                if (unlitPtr != IntPtr.Zero && curMat.Pointer == unlitPtr) continue;

                if (_vanillaLitTileMat == null && curMat != _blueLitTileMat && curMat != _redLitTileMat)
                {
                    if ((curMat.name ?? "").IndexOf("Bequest", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        _unlitBoardMat = curMat;
                        unlitPtr = curMat.Pointer;
                        continue;
                    }
                    _vanillaLitTileMat = curMat;
                }

                Material targetMat = wantBlue ? _blueLitTileMat : _redLitTileMat;

                if (targetMat != null && curMat.Pointer != targetMat.Pointer)
                {
                    mr.sharedMaterial = targetMat;
                }
            }
        }

        private MeshRenderer GetCachedTileRenderer(GameObject sqGo)
        {
            int id = sqGo.GetInstanceID();
            if (_tileRendererCache.TryGetValue(id, out var cached) && cached != null)
                return cached;
            var mr = sqGo.GetComponent<MeshRenderer>();
            if (mr != null) _tileRendererCache[id] = mr;
            return mr;
        }

        private static bool? ResolveFoundPieceRoomIsWhite(GameObject foundGo)
        {
            if (foundGo == null) return null;
            for (Transform cur = foundGo.transform; cur != null; cur = cur.parent)
            {
                string clean = CleanRoomName(cur.name);
                if (RoomChessPieceIsWhite.TryGetValue(clean, out bool isWhite))
                    return isWhite;
            }
            return null;
        }

        private void EnsureLitTileMaterial(bool isBlue)
        {
            ref Material slot = ref (isBlue ? ref _blueLitTileMat : ref _redLitTileMat);
            if (slot != null) return;

            Shader sh = Shader.Find("Standard") ?? Shader.Find("Unlit/Color");
            if (sh == null) return;

            // Deep saturated albedo + low-crosstalk HDR emission so Unity ACES Filmic tonemapping + Bloom
            // renders an unmistakable vivid bright royal blue / bright crimson red glow (without washing out to cyan-white or salmon).
            Color baseCol = isBlue
                ? new Color(0.02f, 0.10f, 0.85f, 1.0f)
                : new Color(0.85f, 0.02f, 0.02f, 1.0f);
            Color emissiveCol = isBlue
                ? new Color(0.03f, 0.22f, 2.15f, 1.0f)
                : new Color(2.20f, 0.04f, 0.03f, 1.0f);

            var mat = new Material(sh)
            {
                name = isBlue ? "CotR_ChessLitTile_Blue" : "CotR_ChessLitTile_Red",
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };

            if (mat.HasProperty("_Color")) mat.SetColor("_Color", baseCol);
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", baseCol);
            if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0.0f);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0.0f);
            if (mat.HasProperty("_EmissionColor"))
            {
                mat.EnableKeyword("_EMISSION");
                mat.SetColor("_EmissionColor", emissiveCol);
                mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
            }

            slot = mat;
        }

        private void TintRenderersUnder(Transform root, bool tintWhitePieces, Color tintColor, HashSet<int> tintedSet, bool inChessChamber)
        {
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null) continue;
                int id = r.GetInstanceID();
                if (tintedSet.Contains(id)) continue;

                if (!LooksLikeChessPiece(r.transform, inChessChamber)) continue;

                bool? isWhite = ClassifyPieceIsWhite(r);
                if (isWhite == null || isWhite.Value != tintWhitePieces) continue;

                ApplyTintToRenderer(r, tintWhitePieces, tintColor);
                tintedSet.Add(id);
            }
        }

        private static bool LooksLikeChessPiece(Transform t, bool inChessChamber)
        {
            if (t == null) return false;
            string selfLower = (t.name ?? "").ToLowerInvariant();
            if (selfLower.StartsWith("cotr_", StringComparison.Ordinal)) return false;
            for (int k = 0; k < ExcludedRendererKeywords.Length; k++)
                if (selfLower.Contains(ExcludedRendererKeywords[k])) return false;

            Transform cur = t;
            for (int depth = 0; depth < 4 && cur != null; depth++, cur = cur.parent)
            {
                string n = (cur.name ?? "").ToLowerInvariant();
                if (n.StartsWith("cotr_", StringComparison.Ordinal) ||
                    n.Contains("tapewall") || n.Contains("shield") || n.Contains("bust") ||
                    n.Contains("panel") || n.Contains("icon") || n.Contains("shadow"))
                    return false;

                for (int k = 0; k < ChessPieceKeywords.Length; k++)
                {
                    if (ContainsWholeWord(n, ChessPieceKeywords[k]))
                    {
                        if (n.Contains("chamber") || n.Contains("room") || n.Contains("board") || n.Contains("tile"))
                            continue;
                        return true;
                    }
                }
            }
            return inChessChamber && (ContainsWholeWord(selfLower, "piece") || ContainsWholeWord(selfLower, "statue"));
        }

        private static bool ContainsWholeWord(string text, string word)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(word)) return false;
            int idx = 0;
            while ((idx = text.IndexOf(word, idx, StringComparison.Ordinal)) >= 0)
            {
                bool leftOk = idx == 0 || !IsAsciiLetter(text[idx - 1]);
                int end = idx + word.Length;
                bool rightOk = end >= text.Length || !IsAsciiLetter(text[end]);
                if (leftOk && rightOk) return true;
                idx++;
            }
            return false;
        }

        private static bool IsAsciiLetter(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');
        }

        private static bool? ClassifyPieceIsWhite(Renderer r)
        {
            Transform cur = r.transform;
            for (int depth = 0; depth < 4 && cur != null; depth++, cur = cur.parent)
            {
                string n = (cur.name ?? "").ToLowerInvariant();
                if (n.Contains("white") || n.Contains("ivory") || n.Contains("light")) return true;
                if (n.Contains("black") || n.Contains("obsidian") || n.Contains("dark")) return false;
            }

            var sm = r.sharedMaterial;
            if (sm != null)
            {
                string mn = (sm.name ?? "").ToLowerInvariant();
                if (mn.Contains("white") || mn.Contains("ivory") || mn.Contains("light")) return true;
                if (mn.Contains("black") || mn.Contains("obsidian") || mn.Contains("dark")) return false;
                if (sm.HasProperty("_Color"))
                    return sm.GetColor("_Color").grayscale >= 0.45f;
                if (sm.HasProperty("_BaseColor"))
                    return sm.GetColor("_BaseColor").grayscale >= 0.45f;
            }
            return null;
        }

        private void ApplyTintToRenderer(Renderer r, bool isBlue, Color tint)
        {
            var mats = r.sharedMaterials;
            if (mats == null || mats.Length == 0) return;

            int rId = r.GetInstanceID();
            if (!_originalMaterialsByRendererId.ContainsKey(rId))
            {
                var origCopy = new Material[mats.Length];
                for (int k = 0; k < mats.Length; k++) origCopy[k] = mats[k];
                _originalMaterialsByRendererId[rId] = (r, origCopy);
            }

            var cache = isBlue ? _blueMatCache : _redMatCache;
            var solidTex = isBlue ? GetSolidTex(ref _blueSolidTex, RoyalBlueTint) : GetSolidTex(ref _redSolidTex, CrimsonRedTint);
            var updated = new Material[mats.Length];

            for (int i = 0; i < mats.Length; i++)
            {
                var src = mats[i];
                if (src == null) continue;
                int key = src.GetInstanceID();
                if (!cache.TryGetValue(key, out var mat) || mat == null)
                {
                    mat = new Material(src)
                    {
                        name = (isBlue ? "CotR_BlueChess_" : "CotR_RedChess_") + src.name,
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                    if (mat.HasProperty("_ColorTex")) mat.SetTexture("_ColorTex", solidTex);
                    if (mat.HasProperty("_SpecularOpacity")) mat.SetFloat("_SpecularOpacity", 0.005f);
                    if (mat.HasProperty("_Color")) mat.SetColor("_Color", tint);
                    if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", tint);
                    cache[key] = mat;
                }
                updated[i] = mat;
            }
            r.sharedMaterials = updated;
        }

        private static Texture2D GetSolidTex(ref Texture2D slot, Color c)
        {
            if (slot != null) return slot;
            slot = new Texture2D(4, 4, TextureFormat.RGBA32, false) { hideFlags = HideFlags.DontUnloadUnusedAsset };
            var px = new Color[16];
            for (int i = 0; i < px.Length; i++) px[i] = c;
            slot.SetPixels(px);
            slot.Apply();
            return slot;
        }

        private void HideAlreadyShatteredRedPiecesOnBoard()
        {
            EnsureSaveListsValid();
            var list = ExpansionSaveState.Current.ShatteredRedChessPieces;
            for (int i = 0; i < list.Count; i++)
                HideShatteredPieceOnBoard(list[i]);
        }

        private static void HideShatteredPieceOnBoard(string pieceId)
        {
            var candleRoom = ExpansionSceneCache.GetCandleRoom();
            if (candleRoom == null) return;

            string kw = FriendlyPieceName(pieceId).ToLowerInvariant();
            var renderers = candleRoom.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null) continue;
                string n = (r.name ?? "").ToLowerInvariant();
                string pn = r.transform.parent != null ? (r.transform.parent.name ?? "").ToLowerInvariant() : "";
                if (!n.Contains(kw) && !pn.Contains(kw)) continue;
                if (ClassifyPieceIsWhite(r) == false)
                    r.enabled = false;
            }
        }


        // --------------------------------------------------------------------
        // Helpers & Text Tables
        // --------------------------------------------------------------------
        private static bool IsPlayerInChessChamber()
        {
            string roomName = ExpansionSceneCache.GetCurrentRoomName();
            if (roomName.IndexOf("chess", StringComparison.OrdinalIgnoreCase) >= 0 ||
                roomName.IndexOf("Candle Room", StringComparison.OrdinalIgnoreCase) >= 0 ||
                roomName.IndexOf("Precipice", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            var player = ExpansionSceneCache.GetPlayerTransform();
            if (player == null || player.position.y > -4.0f) return false;

            // Verified Precipice Chess Room center (ChessTable sits at (2.752, -14.402, -11.207);
            // NEVER use UNDERGROUND/Candle Room's empty root pivot at (35, 0, 10)!)
            Vector3 chessCenter = new Vector3(2.75f, -14.40f, -11.21f);
            return (chessCenter - player.position).sqrMagnitude <= 22f * 22f;
        }

        private static bool IsPlayerInRoom46()
        {
            string rn = ExpansionSceneCache.GetCurrentRoomName();
            if (IsRoom46Name(rn)) return true;

            var player = ExpansionSceneCache.GetPlayerTransform();
            if (player == null) return false;
            // Verified Room 46 bounds: X = 30..40, Y ≈ 0, Z = 100..110
            return player.position.y > -2.0f && player.position.y < 5.0f &&
                   player.position.x >= 30.2f && player.position.x <= 39.8f &&
                   player.position.z >= 100.5f && player.position.z <= 109.5f;
        }

        private static bool IsRoom46Name(string name)
        {
            return !string.IsNullOrEmpty(name) && name.IndexOf("Room 46", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsManorRoomPosition()
        {
            var player = ExpansionSceneCache.GetPlayerTransform();
            if (player == null) return false;
            return player.position.y > -2.0f && player.position.y < 5.0f &&
                   player.position.x >= 9.5f && player.position.x <= 60.5f &&
                   player.position.z >= 9.5f && player.position.z <= 100.5f;
        }

        private static bool IsOuterRoomPosition(Vector3 pos)
        {
            return (pos - new Vector3(-33.7815f, -1.328f, 10.1183f)).sqrMagnitude < 6.25f;
        }

        private static string CleanRoomName(string raw) => BluePrinceRooms.CustomRoom.StripTemplatePrefix(raw);

        private static string NormalizeRoomKey(string raw) => CleanRoomName(raw).ToUpperInvariant();

        private static void EnsureSaveListsValid()
        {
            if (ExpansionSaveState.Current.ShatteredRedChessPieces == null)
                ExpansionSaveState.Current.ShatteredRedChessPieces = new List<string>();
            if (ExpansionSaveState.Current.ClaimedExpansionRedRubies == null)
                ExpansionSaveState.Current.ClaimedExpansionRedRubies = new List<string>();
        }

        public static bool IsRedPieceShattered(string pieceId)
        {
            EnsureSaveListsValid();
            var list = ExpansionSaveState.Current.ShatteredRedChessPieces;
            for (int i = 0; i < list.Count; i++)
                if (string.Equals(list[i], pieceId, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        public static int CountMinorRedPiecesShattered()
        {
            int count = 0;
            for (int i = 0; i < MinorRedTrials.Length; i++)
                if (IsRedPieceShattered(MinorRedTrials[i]))
                    count++;
            return count;
        }

        public static bool AreAllFiveMinorRedPiecesShattered() =>
            CountMinorRedPiecesShattered() >= MinorRedTrials.Length;

        public static string RedTrialRewardPopupTitle(string id) => id switch
        {
            TrialRedPawn   => "BURDEN\nOF THE PAWN",
            TrialRedKnight => "ARSENAL\nOF THE KNIGHT",
            TrialRedBishop => "TITHE\nOF THE BISHOP",
            TrialRedRook   => "SHADOW\nOF THE ROOK",
            TrialRedQueen  => "FAVOR\nOF THE QUEEN",
            TrialRedKing   => "MANDATE\nOF THE REALMS",
            _ => id
        };

        public static string RedTrialRewardDescription(string id) => id switch
        {
            TrialRedPawn   => "Maid's Chamber no longer reduces the likelihood of finding items across the Estate.",
            TrialRedKnight => "The Axe gains +2 additional permanent uses in The Armory.",
            TrialRedBishop => "The Chapel no longer removes Gold each time it is entered.",
            TrialRedRook   => "The Archives no longer hides floorplans when drafting.",
            TrialRedQueen  => "Drafting a Blue Room from a Red Room costs no Gems.",
            TrialRedKing   => "Drafting the Throne Room grants an extra use to some travel keepsakes.",
            _ => ""
        };

        private static string FriendlyPieceName(string id) => id switch
        {
            TrialRedPawn => "Pawn",
            TrialRedKnight => "Knight",
            TrialRedBishop => "Bishop",
            TrialRedRook => "Rook",
            TrialRedQueen => "Queen",
            TrialRedKing => "King",
            _ => id
        };

        private static string RedTrialPopupTitle(string id) => id switch
        {
            TrialRedPawn => "BURDEN\nOF THE PAWN",
            TrialRedKnight => "ARSENAL\nOF THE KNIGHT",
            TrialRedBishop => "TITHE\nOF THE BISHOP",
            TrialRedRook => "SHADOW\nOF THE ROOK",
            TrialRedQueen => "COURT\nOF THE QUEEN",
            TrialRedKing => "CROWN\nOF THE KING",
            _ => id
        };

        private static string RedTrialConciseDescription(string id, bool armsForTomorrow)
        {
            string desc = id switch
            {
                TrialRedPawn => "Reach Room 46 under Curse Mode with all Travel Mementos disabled and without drafting any Red Rooms.",
                TrialRedKnight => "Reach Room 46 carrying the Morning Star, Knight's Shield, Torch, and a forged weapon.",
                TrialRedBishop => "Reach Room 46 carrying at least 500 Gold.",
                TrialRedRook => "Reach Room 46 without revisiting a room or looking back, or end your day.",
                TrialRedQueen => "Fill all 45 rooms of your house with Blue Rooms and reach Room 46.",
                TrialRedKing => "Collect all 8 Fenn Rubies and bring the Power Hammer to Room 46.",
                _ => ""
            };
            return armsForTomorrow ? desc + "\n(Begins tomorrow morning.)" : desc;
        }

        private static string BasePowerPieceName(int id) => id switch
        {
            BasePowerPawn => "Pawn",
            BasePowerKnight => "Knight",
            BasePowerBishop => "Bishop",
            BasePowerRook => "Rook",
            BasePowerQueen => "Queen",
            BasePowerKing => "King",
            _ => "None"
        };

        private static string BasePowerTitle(int id) => id switch
        {
            BasePowerPawn => "Ambition of the Pawn",
            BasePowerKnight => "Mantle of the Knight",
            BasePowerBishop => "Piety of the Bishop",
            BasePowerRook => "Resilience of the Rook",
            BasePowerQueen => "Gambit of the Queen",
            BasePowerKing => "Banner of the King",
            _ => "None"
        };

    }
}
