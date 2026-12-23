using System;
using BluePrinceExpansion.Orindia;
using BluePrinceRooms;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using Il2CppTMPro;
using UnityEngine;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// Native Blue Prince Zone Label & Step-Deduction Controller (Priority 68).
    /// Drives Blue Prince's real bottom-right HUD (`/ __SYSTEM/HUD/Room Text`, `/__SYSTEM/HUD/Rank Text`)
    /// and native step deduction (`/__SYSTEM/HUD/Steps` -> `"Update Step"`, preserving Running Shoes,
    /// StepFreeze, Wraith blessing, TotalStepsSpent, HUD slide animation, and Zero-Step Ending) when
    /// moving into, between, or out of custom expansion zones:
    ///   - East Garden          ("East Garden"        / "The Grounds")
    ///   - The Belvedere        ("The Belvedere"      / "The Grounds")
    ///   - B2 Orindian Ruins    ("Orindian Ruins"     / "Underground", or drafted chamber / "Orindian Ruins")
    ///   - Reddington Market    ("Reddington Market"  / "Reddington")
    ///   - Boardwalk            ("Boardwalk"          / "Reddington")
    ///   - Upper Alley          ("Upper Alley"        / "Reddington")
    ///   - Hartley's House      ("Hartley's House"    / "Reddington")
    /// </summary>
    public sealed class CustomZoneTransitionController : IExpansionModule
    {
        public string Name => "Custom Zone HUD Labels & Steps";
        public int Priority => 68;

        private const string RoomTextPath = "/__SYSTEM/HUD/Room Text";
        private const string RankTextPath = "/__SYSTEM/HUD/Rank Text";
        private const string StepsPath = "/__SYSTEM/HUD/Steps";

        // Hysteresis zone IDs
        private const string ZoneNone = "";
        private const string ZoneEastGarden = "EastGarden";
        private const string ZoneBelvedere = "Belvedere";
        private const string ZoneReddingtonMarket = "ReddingtonMarket";
        private const string ZoneBoardwalk = "ReddingtonBoardwalk";
        private const string ZoneUpperAlley = "ReddingtonUpperAlley";
        private const string ZoneHartleysHouse = "HartleysHouse";
        private const string ZoneWestSpringCistern = "WestSpringCistern";
        private const string ZoneB2Prefix = "B2:";

        // Cached vanilla HUD references (cleared on OnNewDay; zero per-frame GameObject.Find!)
        private TextMeshPro _roomTmp;
        private PlayMakerFSM _roomTextFsm;
        private FsmString _currentRoomVar;
        private FsmString _currentRankStrVar;
        private TextMeshPro _rankTmp;
        private PlayMakerFSM _stepsFsm;
        private float _defaultRoomFontSize = -1f;
        private float _nextHudLookupAt;

        // Zone tracking state
        private string _activeZoneKey = ZoneNone;
        private string _activeDisplayLabel = "";
        private string _activeSubLabel = "";
        private float _nextPollAt;
        private float _lastTransitionAt = -10f;
        private float _lastStepSentAt = -10f;

        private static CustomZoneTransitionController _instance;

        // Allows 0-Step fast travel powers (Orinda Rail Pass, Nuance Paraglider) to update the zone label without deducting a step
        private static float _suppressStepUntil = -10f;

        public static void SuppressNextStepDeduction(float durationSeconds = 1.6f)
        {
            float until = Time.unscaledTime + Math.Max(0.25f, durationSeconds);
            if (until > _suppressStepUntil)
                _suppressStepUntil = until;
        }

        /// <summary>
        /// Updates Blue Prince's native bottom-right HUD label when fast-traveling directly to a
        /// vanilla zone (e.g. Orinda Minecart Pass -> Inner Sanctum / Entrance Hall / Room 46)
        /// without crossing intermediate corridor triggers.
        /// </summary>
        public static void ApplyExternalVanillaHudLabel(string roomLabel, string rankSubLabel)
        {
            var inst = _instance;
            if (inst == null) return;
            inst._activeZoneKey = ZoneNone;
            inst._activeDisplayLabel = "";
            inst._activeSubLabel = "";
            inst._lastTransitionAt = Time.unscaledTime;
            inst.EnsureHudCached(Time.unscaledTime);
            inst.ApplyHudZoneLabel(roomLabel, rankSubLabel);
        }

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
            RegisterExpansionZoneRegions();
        }

        private static void RegisterExpansionZoneRegions()
        {
            // 1. Village of Reddington (isolated at (400, 50, 400))
            BluePrinceFramework.World.ZoneRegionRegistry.Register(new BluePrinceFramework.World.ZoneRegionRegistration
            {
                Id = "bp.expansion.reddington",
                Priority = 10,
                Resolver = (Vector3 p, string activeKey, out BluePrinceFramework.World.ZoneMatch match) =>
                {
                    if (!ReddingtonZoneController.IsInReddington)
                    {
                        match = default;
                        return false;
                    }
                    float lx = p.x - ReddingtonZoneController.ReddingtonOrigin.x;
                    float lz = p.z - ReddingtonZoneController.ReddingtonOrigin.z;
                    float vx = lx - ReddingtonZoneController.ValetOffsetX;

                    // 1a. Hartley's House interior (threshold at front door lz=55.8, exit hysteresis at 54.6)
                    bool inHartleys = string.Equals(activeKey, ZoneHartleysHouse, StringComparison.Ordinal)
                        ? (lz >= 54.6f && lz <= 65.0f && Mathf.Abs(vx) <= 5.65f)
                        : (lz >= 55.8f && lz <= 64.7f && Mathf.Abs(vx) <= 5.35f);
                    if (inHartleys)
                    {
                        match = new BluePrinceFramework.World.ZoneMatch(ZoneHartleysHouse, "Hartley's House", "Reddington");
                        return true;
                    }

                    // 1b. Upper Alley (west offshoot from Mainway at lx=-4.0, lz=33.5 -> north leg & Hartley's courtyard)
                    bool wasUpperAlley = string.Equals(activeKey, ZoneUpperAlley, StringComparison.Ordinal);
                    float alleyMaxX = wasUpperAlley ? -3.70f : -4.40f;
                    bool inUpperAlleyWestLeg = lz >= 31.2f && lz <= 36.2f && lx <= alleyMaxX;
                    bool inUpperAlleyNorthAndCourtyard = lz >= 35.0f && lx <= -11.0f;
                    if (inUpperAlleyWestLeg || inUpperAlleyNorthAndCourtyard)
                    {
                        match = new BluePrinceFramework.World.ZoneMatch(ZoneUpperAlley, "Upper Alley", "Reddington");
                        return true;
                    }

                    // 1c. Boardwalk (Mainway Flight 3 stairs past Upper Alley, Sightseer's Crossroads signpost landing, and Boardwalk Overlook)
                    bool wasBoardwalk = string.Equals(activeKey, ZoneBoardwalk, StringComparison.Ordinal);
                    float boardwalkMinZ = wasBoardwalk ? 35.80f : 36.50f;
                    bool inBoardwalk = lz >= boardwalkMinZ && lz <= 53.5f && lx >= -6.5f && lx <= 16.0f;
                    if (inBoardwalk)
                    {
                        match = new BluePrinceFramework.World.ZoneMatch(ZoneBoardwalk, "Boardwalk", "Reddington");
                        return true;
                    }

                    match = new BluePrinceFramework.World.ZoneMatch(ZoneReddingtonMarket, "Reddington Market", "Reddington");
                    return true;
                }
            });

            // 2. Sub-Level B2 — Orindian Ruins & 3x3 Castle Orindia
            BluePrinceFramework.World.ZoneRegionRegistry.Register(new BluePrinceFramework.World.ZoneRegionRegistration
            {
                Id = "bp.expansion.orindian_b2",
                Priority = 20,
                Resolver = (Vector3 p, string activeKey, out BluePrinceFramework.World.ZoneMatch match) =>
                {
                    if (!OrindianCastleGrid.IsPlayerInOrindianCastle)
                    {
                        match = default;
                        return false;
                    }
                    string b2Room = OrindianCastleGrid.CurrentOrindianRoomName;
                    if (string.IsNullOrWhiteSpace(b2Room) ||
                        string.Equals(b2Room, "Orindian Ruins", StringComparison.OrdinalIgnoreCase))
                    {
                        match = new BluePrinceFramework.World.ZoneMatch(ZoneB2Prefix + "Orindian Ruins", "Orindian Ruins", "Underground");
                    }
                    else
                    {
                        match = new BluePrinceFramework.World.ZoneMatch(ZoneB2Prefix + b2Room, b2Room, "Orindian Ruins");
                    }
                    return true;
                }
            });

            // 3. West Spring Cistern
            BluePrinceFramework.World.ZoneRegionRegistry.Register(new BluePrinceFramework.World.ZoneRegionRegistration
            {
                Id = "bp.expansion.west_spring_cistern",
                Priority = 30,
                Resolver = (Vector3 p, string activeKey, out BluePrinceFramework.World.ZoneMatch match) =>
                {
                    bool wasCistern = string.Equals(activeKey, ZoneWestSpringCistern, StringComparison.Ordinal);
                    if (!WestSpringCisternController.IsPlayerInCistern(p, wasCistern))
                    {
                        match = default;
                        return false;
                    }
                    match = new BluePrinceFramework.World.ZoneMatch(ZoneWestSpringCistern, "West Spring Cistern", "Underground");
                    return true;
                }
            });

            // 4. Belvedere (behind Room 46)
            BluePrinceFramework.World.ZoneRegionRegistry.Register(new BluePrinceFramework.World.ZoneRegionRegistration
            {
                Id = "bp.expansion.belvedere",
                Priority = 40,
                Resolver = (Vector3 p, string activeKey, out BluePrinceFramework.World.ZoneMatch match) =>
                {
                    bool wasNorth = string.Equals(activeKey, ZoneBelvedere, StringComparison.Ordinal);
                    float r46MaxZ = wasNorth ? 109.30f : 109.80f;
                    if (IsInsideRoom46(p, r46MaxZ))
                    {
                        match = default;
                        return false;
                    }
                    float northMaxX = wasNorth ? 60.35f : 59.65f;
                    float northMinZ = wasNorth ? 99.40f : 100.15f;
                    if (p.y > -2.5f && p.y < 9.0f &&
                        p.z >= northMinZ && p.z <= 122.5f &&
                        p.x >= 8.5f && p.x <= northMaxX)
                    {
                        match = new BluePrinceFramework.World.ZoneMatch(ZoneBelvedere, "The Belvedere", "The Grounds");
                        return true;
                    }
                    match = default;
                    return false;
                }
            });

            // 5. East Garden (excludes Secret Garden interior extrusion)
            BluePrinceFramework.World.ZoneRegionRegistry.Register(new BluePrinceFramework.World.ZoneRegionRegistration
            {
                Id = "bp.expansion.east_garden",
                Priority = 50,
                Resolver = (Vector3 p, string activeKey, out BluePrinceFramework.World.ZoneMatch match) =>
                {
                    if (ExteriorVisibilityCoordinator.IsInsideEastSecretGarden)
                    {
                        match = default;
                        return false;
                    }
                    bool wasEast = string.Equals(activeKey, ZoneEastGarden, StringComparison.Ordinal);
                    float eastMinX = wasEast ? 59.65f : 60.35f;
                    float eastMinZ = wasEast ? 3.2f : 5.5f;
                    bool inEastLawnOrPergola = p.x >= eastMinX && p.x <= 71.55f && p.y < 2.25f && p.z >= eastMinZ && p.z <= 96.2f;
                    bool inEastNorthTunnel   = p.x >= eastMinX && p.x <= 64.2f && p.y < 2.50f && p.z >= 91.2f && p.z <= 106.2f;
                    if (p.y > -3.5f && (inEastLawnOrPergola || inEastNorthTunnel))
                    {
                        match = new BluePrinceFramework.World.ZoneMatch(ZoneEastGarden, "East Garden", "The Grounds");
                        return true;
                    }
                    match = default;
                    return false;
                }
            });
        }

        public void OnNewDay(int dayNumber)
        {
            _roomTmp = null;
            _roomTextFsm = null;
            _currentRoomVar = null;
            _currentRankStrVar = null;
            _rankTmp = null;
            _stepsFsm = null;
            _defaultRoomFontSize = -1f;
            _nextHudLookupAt = 0f;

            _activeZoneKey = ZoneNone;
            _activeDisplayLabel = "";
            _activeSubLabel = "";
            _nextPollAt = Time.unscaledTime + 0.5f;
            _lastTransitionAt = -10f;
            _lastStepSentAt = -10f;
            _suppressStepUntil = -10f;
        }

        public void OnUpdate()
        {
            if (GridManager.Instance == null) return;

            float now = Time.unscaledTime;
            if (now < _nextPollAt) return;
            _nextPollAt = now + 0.16f; // ~6 Hz O(1) coordinate check, zero allocations when zone unchanged

            try
            {
                if (BluePrinceFramework.Persistence.QuickSaveRuntimeGate.IsQuickLoadActive)
                    return;

                // Warm up HUD cache early while player is in Entrance Hall so _defaultRoomFontSize captures vanilla's crisp default size
                if (_roomTmp == null && now >= _nextHudLookupAt)
                    EnsureHudCached(now);

                var player = ExpansionSceneCache.GetPlayerTransform();
                if (player == null) return;

                Vector3 p = player.position;
                ResolveZoneAtPosition(p, out string newKey, out string newLabel, out string newSub);

                if (string.Equals(newKey, _activeZoneKey, StringComparison.Ordinal))
                    return;

                // Brief anti-flicker cooldown if dancing on a doorway threshold
                if (now - _lastTransitionAt < 0.35f)
                    return;

                string prevKey = _activeZoneKey;
                string prevLabel = _activeDisplayLabel;
                _activeZoneKey = newKey;
                _activeDisplayLabel = newLabel;
                _activeSubLabel = newSub;
                _lastTransitionAt = now;

                EnsureHudCached(now);

                if (!string.IsNullOrEmpty(newKey))
                {
                    // Entered a custom zone (or moved between two custom zones, e.g., East Garden <-> Belvedere,
                    // Reddington Market <-> Hartley's House, or B2 Orindian Ruins <-> drafted B2 chamber)
                    ApplyHudZoneLabel(newLabel, newSub);
                    bool shouldDeduct = ShouldDeductStepOnEnter(prevKey, newKey, now);
                    if (shouldDeduct)
                        SendNativeStepUpdate(now);

                    ExpansionCore.DebugInfo($"[ZoneHUD] Transition '{prevKey}' -> '{newKey}' (label='{newLabel}' / '{newSub}', step={shouldDeduct}).");
                }
                else if (!string.IsNullOrEmpty(prevKey))
                {
                    // Exited a custom zone back into a vanilla zone (The Grounds, Room 46, Tunnel, Garage, or Precipice)
                    HandleExitToVanillaZone(prevKey, prevLabel, p, now);
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[ZoneHUD] OnUpdate error: {ex.Message}");
            }
        }


        internal static void SyncZoneAtCurrentPlayerPosWithoutStep()
        {
            if (_instance == null) return;
            var player = ExpansionSceneCache.GetPlayerTransform();
            if (player == null) return;

            float now = Time.unscaledTime;
            _suppressStepUntil = Mathf.Max(_suppressStepUntil, now + 2.0f);
            _instance.ResolveZoneAtPosition(player.position, out string key, out string label, out string sub);
            _instance._activeZoneKey = key;
            _instance._activeDisplayLabel = label;
            _instance._activeSubLabel = sub;
            _instance._lastTransitionAt = now;
            if (!string.IsNullOrEmpty(key))
            {
                _instance.EnsureHudCached(now);
                _instance.ApplyHudZoneLabel(label, sub);
            }
        }

        private void ResolveZoneAtPosition(Vector3 p, out string key, out string label, out string subLabel)
        {
            if (BluePrinceFramework.World.ZoneRegionRegistry.TryResolve(p, _activeZoneKey, out var match))
            {
                key = match.Key;
                label = match.DisplayName;
                subLabel = match.SubLabel;
                return;
            }

            key = ZoneNone;
            label = "";
            subLabel = "";
        }

        private static bool ShouldDeductStepOnEnter(string prevKey, string newKey, float now)
        {
            if (now < _suppressStepUntil) return false;

            // Walking into/between East Garden, Belvedere, B2 Orindian Ruins / Chambers, and Reddington Market <-> Hartley's House deducts 1 step.
            // (Landing in Reddington Market via Glider calls SuppressNextStepDeduction; Car arrival into Reddington Market also counts as a trip rather than a hallway step.)
            if (string.Equals(newKey, ZoneReddingtonMarket, StringComparison.Ordinal) && string.IsNullOrEmpty(prevKey))
                return false;

            return true;
        }

        private void HandleExitToVanillaZone(string prevKey, string prevLabel, Vector3 p, float now)
        {
            bool deduct = now >= _suppressStepUntil;

            // 1. Exiting East Garden south through the Conservatory Pergola back onto the East Driveway (The Grounds)
            if (string.Equals(prevKey, ZoneEastGarden, StringComparison.Ordinal) &&
                p.y > -4.5f && p.y < 8.5f && p.x >= 50.0f && p.x <= 84.0f && p.z < 3.5f)
            {
                ApplyHudZoneLabel("The Grounds", "");
                if (deduct) SendNativeStepUpdate(now);
                ExpansionCore.DebugInfo($"[ZoneHUD] Exited East Garden -> 'The Grounds' (step={deduct}).");
                return;
            }

            // 2. Exiting Belvedere back into Room 46 interior
            if (string.Equals(prevKey, ZoneBelvedere, StringComparison.Ordinal) && IsInsideRoom46(p))
            {
                ApplyHudZoneLabel("Room 46", "Rank 10");
                if (deduct) SendNativeStepUpdate(now);
                ExpansionCore.DebugInfo($"[ZoneHUD] Exited Belvedere -> 'Room 46' (step={deduct}).");
                return;
            }

            // 3. Exiting Belvedere south into a Rank 9 corner Tunnel (A9/E9)
            if (string.Equals(prevKey, ZoneBelvedere, StringComparison.Ordinal) &&
                p.y > -2.5f && p.y < 7.0f && p.z < 99.6f && p.z >= 88.0f)
            {
                string curHud = _roomTmp != null ? (_roomTmp.text ?? "") : "";
                if (string.Equals(curHud, "The Belvedere", StringComparison.OrdinalIgnoreCase))
                {
                    ApplyHudZoneLabel("Tunnel", "Rank 9");
                    if (deduct) SendNativeStepUpdate(now);
                    ExpansionCore.DebugInfo($"[ZoneHUD] Exited Belvedere -> 'Tunnel' / 'Rank 9' (step={deduct}).");
                }
                return;
            }

            // 4. Driving back from Reddington into the Manor Garage
            if (string.Equals(prevKey, ZoneReddingtonMarket, StringComparison.Ordinal) ||
                string.Equals(prevKey, ZoneBoardwalk, StringComparison.Ordinal) ||
                string.Equals(prevKey, ZoneUpperAlley, StringComparison.Ordinal) ||
                string.Equals(prevKey, ZoneHartleysHouse, StringComparison.Ordinal))
            {
                int rank = Mathf.Clamp(Mathf.RoundToInt((p.z - 15f) / 10f) + 1, 1, 9);
                string roomName = ExpansionSceneCache.GetCurrentRoomName();
                if (string.IsNullOrWhiteSpace(roomName) || roomName.IndexOf("Garage", StringComparison.OrdinalIgnoreCase) >= 0)
                    ApplyHudZoneLabel("Garage", $"Rank {rank}");
                else
                    ApplyHudZoneLabel(roomName, $"Rank {rank}");
                ExpansionCore.DebugInfo($"[ZoneHUD] Returned from Reddington -> Garage (Rank {rank}).");
                return;
            }

            // 5. Ascending back from West Spring Cistern into the drained Outer Room Oasis
            if (string.Equals(prevKey, ZoneWestSpringCistern, StringComparison.Ordinal))
            {
                ApplyHudZoneLabel("Oasis", "Outer Room");
                if (deduct) SendNativeStepUpdate(now);
                ExpansionCore.DebugInfo($"[ZoneHUD] Ascended from West Spring Cistern -> 'Oasis' / 'Outer Room' (step={deduct}).");
                return;
            }

            // 6. Ascending back from B2 Orindian Ruins to the Chess Chamber / Precipice
            if (prevKey.StartsWith(ZoneB2Prefix, StringComparison.Ordinal) && p.y < -4.0f)
            {
                string curHud = _roomTmp != null ? (_roomTmp.text ?? "") : "";
                if (string.Equals(curHud, prevLabel, StringComparison.OrdinalIgnoreCase) ||
                    curHud.IndexOf("Orindian", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    ApplyHudZoneLabel("The Precipice", "Underground");
                    if (deduct) SendNativeStepUpdate(now);
                    ExpansionCore.DebugInfo($"[ZoneHUD] Ascended from B2 -> 'The Precipice' / 'Underground' (step={deduct}).");
                }
            }
        }

        private static bool IsInsideRoom46(Vector3 p, float maxZ = 109.6f)
        {
            return p.y >= -1.5f && p.y <= 5.5f &&
                   p.x >= 30.2f && p.x <= 39.8f &&
                   p.z >= 99.6f && p.z <= maxZ;
        }

        private void EnsureHudCached(float now)
        {
            if (_roomTmp != null && _rankTmp != null && _stepsFsm != null) return;
            if (now < _nextHudLookupAt) return;
            _nextHudLookupAt = now + 1.25f;

            if (_roomTmp == null)
            {
                var rtGo = GameObject.Find(RoomTextPath);
                if (rtGo != null)
                {
                    _roomTmp = rtGo.GetComponent<TextMeshPro>();
                    if (_roomTmp != null && _defaultRoomFontSize <= 0f)
                        _defaultRoomFontSize = _roomTmp.fontSize;

                    var fsms = rtGo.GetComponents<PlayMakerFSM>();
                    for (int i = 0; i < fsms.Length; i++)
                    {
                        var f = fsms[i];
                        if (f == null) continue;
                        if (string.Equals(f.FsmName, "Room Text", StringComparison.OrdinalIgnoreCase) || _roomTextFsm == null)
                            _roomTextFsm = f;
                    }
                    if (_roomTextFsm != null)
                    {
                        _currentRoomVar = _roomTextFsm.FsmVariables.FindFsmString("Current Room");
                        _currentRankStrVar = _roomTextFsm.FsmVariables.FindFsmString("Current Rank String");
                    }
                }
            }

            if (_rankTmp == null)
            {
                var rkGo = GameObject.Find(RankTextPath);
                if (rkGo != null)
                    _rankTmp = rkGo.GetComponent<TextMeshPro>();
            }

            if (_stepsFsm == null)
            {
                var stGo = GameObject.Find(StepsPath);
                if (stGo != null)
                {
                    var fsms = stGo.GetComponents<PlayMakerFSM>();
                    for (int i = 0; i < fsms.Length; i++)
                    {
                        var f = fsms[i];
                        if (f == null) continue;
                        if (string.Equals(f.FsmName, "Steps Manager", StringComparison.OrdinalIgnoreCase) || _stepsFsm == null)
                            _stepsFsm = f;
                    }
                }
            }
        }

        private void ApplyHudZoneLabel(string roomLabel, string rankSubLabel)
        {
            if (_roomTmp != null)
            {
                _roomTmp.text = roomLabel ?? "";
                if (_defaultRoomFontSize > 0f)
                    _roomTmp.fontSize = _defaultRoomFontSize;
            }
            if (_rankTmp != null)
                _rankTmp.text = rankSubLabel ?? "";

            if (_currentRoomVar != null)
                _currentRoomVar.Value = roomLabel ?? "";
            if (_currentRankStrVar != null)
                _currentRankStrVar.Value = rankSubLabel ?? "";
        }

        private void SendNativeStepUpdate(float now)
        {
            if (_stepsFsm == null) return;
            if (now - _lastStepSentAt < 0.45f) return;
            _lastStepSentAt = now;

            try
            {
                // Sends Blue Prince's exact native zone-transition step event ("Update Step" -> Steps Manager)
                // preserving Running Shoes, Wraith blessing, StepFreeze, TotalStepsSpent, HUD animation, and Zero-Step Ending!
                _stepsFsm.SendEvent("Update Step");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[ZoneHUD] SendNativeStepUpdate failed: {ex.Message}");
            }
        }
    }
}
