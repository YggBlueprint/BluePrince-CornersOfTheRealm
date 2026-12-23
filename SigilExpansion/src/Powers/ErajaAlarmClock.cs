using System;
using System.Collections.Generic;
using BluePrinceRooms;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using UnityEngine;

namespace BluePrinceExpansion.Powers
{
    /// <summary>
    /// Eraja — Alarm Clock (Priority 25):
    /// Displays the live Manor clock (8:00 AM = 0 min, 1:30 PM = 330 min Sacred Hour) as analog watch hands
    /// directly on the Eraja pocket watch memento art while inspected, and lets the player nap 1 hour
    /// inside any Bedroom (+60 mins, +3 Steps once per Bedroom room instance per day).
    /// </summary>
    public sealed class ErajaAlarmClock : IExpansionModule, ISigilPower
    {
        public string Name => "ErajaAlarmClock";
        public int Priority => 25;

        public RealmId Realm => RealmId.Eraja;
        public string ShortSummary => "Shows the live Manor time on the pocket watch dial when inspected. Activate inside any Bedroom to nap 1 hour (+3 Steps once per Bedroom per day).";
        public bool HasDirectActivation => true;
        public string ActivationButtonLabel => "Nap 1 Hour";

        private const int BaseMinutesFromMidnight = 8 * 60; // 8:00 AM = 0 elapsed minutes

        private static readonly string[] BedroomKeywords =
        {
            "Bedroom",
            "Boudoir",
            "Nursery",
            "Bunk",
            "Dormitory",
            "Maid",
            "Master",
            "Guest",
            "Ladyship",
            "Servant"
        };

        private static ErajaAlarmClock _instance;

        private IntPtr _cachedGridPtr;
        private PlayMakerFSM _synkaFsm;
        private FsmFloat _baselineClock;
        private FsmFloat _rankAdd;
        private FsmFloat _baselineClock2;
        private FsmFloat _clockAdd;
        private FsmFloat _synkaClock;
        private FsmFloat _tempHour;
        private FsmFloat _synkaHour;
        private PlayMakerArrayListProxy _spreadBedroomsProxy;
        private RoomDraftHelper _draftHelper;
        private float _nextLookupTime;

        private readonly HashSet<string> _restedBedroomKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static string GetStableBedroomKey(GameObject roomObj)
        {
            if (roomObj == null) return "";
            Vector3 p = roomObj.transform.position;
            int gx = Mathf.RoundToInt(p.x / 10f);
            int gz = Mathf.RoundToInt(p.z / 10f);
            string nm = roomObj.name ?? "";
            int clone = nm.IndexOf("(Clone)", StringComparison.Ordinal);
            if (clone >= 0) nm = nm.Substring(0, clone).Trim();
            return $"{nm}@{gx},{gz}";
        }

        internal static void CaptureQuickSave(QuickSave.PowersQuickSaveData dst)
        {
            if (dst == null || _instance == null) return;
            dst.ErajaRestedBedroomCoords = new List<string>(_instance._restedBedroomKeys);
        }

        internal static void RestoreQuickSave(QuickSave.PowersQuickSaveData src)
        {
            if (src == null || _instance == null) return;
            _instance._restedBedroomKeys.Clear();
            if (src.ErajaRestedBedroomCoords != null)
            {
                for (int i = 0; i < src.ErajaRestedBedroomCoords.Count; i++)
                    if (!string.IsNullOrWhiteSpace(src.ErajaRestedBedroomCoords[i]))
                        _instance._restedBedroomKeys.Add(src.ErajaRestedBedroomCoords[i]);
            }
        }

        /// <summary>
        /// Returns live elapsed Manor minutes (0.0 = 8:00 AM, 330.0 = 1:30 PM Sacred Hour, 360.0 = 2:00 PM)
        /// from `/DAY/SYNKA PROJECT`, unconditionally even when the Eraja Sigil is unequipped.
        /// </summary>
        public static float GetLiveElapsedManorMinutes()
        {
            return _instance != null ? _instance.ReadElapsedManorMinutes() : 0f;
        }

#if DEBUG
        public static bool DebugSetElapsedManorMinutes(float targetElapsedMinutes)
        {
            if (_instance == null) return false;
            float curr = _instance.ReadElapsedManorMinutes();
            return _instance.AdvanceManorClockByMinutes(targetElapsedMinutes - curr);
        }
#endif

        private float ReadElapsedManorMinutes()
        {
            if (!EnsureSynkaClockResolved(throttled: true))
                return 0f;

            if (_synkaClock != null) return Mathf.Max(0f, _synkaClock.Value / 60f);
            if (_tempHour != null) return Mathf.Max(0f, _tempHour.Value * 60f);
            if (_synkaHour != null) return Mathf.Max(0f, (_synkaHour.Value - 8f) * 60f);
            return 0f;
        }

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            try
            {
                _instance = this;
                _restedBedroomKeys.Clear();
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[ErajaAlarmClock] Initialize failed: {ex}");
            }
        }

        public void OnNewDay(int dayNumber)
        {
            try
            {
                ClearCachedReferences();
                _restedBedroomKeys.Clear();
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[ErajaAlarmClock] OnNewDay failed: {ex}");
            }
        }

        private void ClearCachedReferences()
        {
            _cachedGridPtr = IntPtr.Zero;
            _synkaFsm = null;
            _baselineClock = null;
            _rankAdd = null;
            _baselineClock2 = null;
            _clockAdd = null;
            _synkaClock = null;
            _tempHour = null;
            _synkaHour = null;
            _spreadBedroomsProxy = null;
            _draftHelper = null;
            _nextLookupTime = 0f;
        }

        public void OnUpdate()
        {
            try
            {
                if (GridManager.Instance == null) return;
                if (!SigilManager.IsEquipped(RealmId.Eraja)) return;

                EnsureSynkaClockResolved(throttled: true);
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[ErajaAlarmClock] OnUpdate failed: {ex}");
            }
        }


        public string GetStatusLine()
        {
            string timeText = GetFormattedManorTime();
            bool inBed = IsInBedroom(out var roomObj);
            if (!inBed)
                return $"Manor Time: {timeText} — Enter any Bedroom to nap 1 hour.";

            bool bonusAvailable = roomObj != null && !_restedBedroomKeys.Contains(GetStableBedroomKey(roomObj));
            return bonusAvailable
                ? $"Manor Time: {timeText} — In Bedroom (Nap +1h & +3 Steps ready)"
                : $"Manor Time: {timeText} — In Bedroom (Nap +1h ready; +3 Steps already claimed here)";
        }

        public bool CanActivateNow(out string reasonIfNot)
        {
            if (!SigilManager.IsEquipped(RealmId.Eraja))
            {
                reasonIfNot = "Eraja Sigil must be equipped to use the Alarm Clock.";
                return false;
            }

            if (!EnsureSynkaClockResolved(throttled: false) || _baselineClock == null)
            {
                reasonIfNot = "Manor clock state is currently unavailable.";
                return false;
            }

            if (!IsInBedroom(out _))
            {
                reasonIfNot = "Stand inside any Bedroom to nap for 1 hour.";
                return false;
            }

            reasonIfNot = null;
            return true;
        }

        public void Activate()
        {
            try
            {
                if (!CanActivateNow(out _))
                    return;

                if (!IsInBedroom(out var roomObj) || roomObj == null)
                    return;

                // Advance `/DAY/SYNKA PROJECT` master estate clock by +1 hour (+3600 in-game seconds).
                // State 1 recomputes every frame:
                //   BASELINE CLOCK 2 = BASELINE CLOCK + RANK ADD
                //   SYNKA CLOCK      = BASELINE CLOCK 2 + (REALTIME CLOCK * TIME MULTIPLIER)
                //   TEMP HOUR        = SYNKA CLOCK / 3600   (drives all estate Clock Hands)
                //   SYNKA HOUR       = TEMP HOUR + 8        (drives Shelter Time Lock safe)
                AdvanceManorClockByMinutes(60f);

                World.ExpansionAudioService.PlayOneShot2D("Tickling Clock B", 0.42f, 1.0f, World.MixerBus.BackgroundFx);
                World.ExpansionAudioService.PlayOneShot2D("Winding_Dial_3", 0.55f, 1.0f, World.MixerBus.Gameplay);
                World.ExpansionAudioService.PlayOneShot2D("Pickup&Clicks41 - GoodNight", 0.62f, 1.0f, World.MixerBus.Gameplay);

                string formattedTime = GetFormattedManorTime();

                // Grant +3 Steps once per Bedroom room coordinate per day (stable across QuickSave/QuickLoad)
                bool grantedSteps = false;
                string roomKey = GetStableBedroomKey(roomObj);
                if (!string.IsNullOrEmpty(roomKey) && _restedBedroomKeys.Add(roomKey))
                {
                    GameBridge.Give("Steps", 3, sound: true);
                    grantedSteps = true;
                }

                ExpansionCore.DebugInfo(
                    $"[ErajaAlarmClock] Napped +1h in '{roomObj.name}' (key={roomKey}); time={formattedTime}; baseline={_baselineClock.Value:0.0}s; synka={(_synkaClock != null ? _synkaClock.Value : 0f):0.0}s; stepsBonus={grantedSteps}.");

                // Close the Blueprint Menu cleanly so the time change appears over the quiet Bedroom, not overlapping the map!
                NativeBlueprintUi.CloseVanillaBlueprintMenu();
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[ErajaAlarmClock] Activate failed: {ex}");
            }
        }

        /// <summary>
        /// Advances `/DAY/SYNKA PROJECT` persistently by <paramref name="deltaMinutes"/> in-game minutes
        /// and immediately propagates derived clock floats so same-frame readers stay consistent.
        /// </summary>
        public bool AdvanceManorClockByMinutes(float deltaMinutes)
        {
            if (!EnsureSynkaClockResolved(throttled: false) || _baselineClock == null)
                return false;

            float deltaSeconds = deltaMinutes * 60f;
            _baselineClock.Value += deltaSeconds;

            float rankAdd = _rankAdd != null ? _rankAdd.Value : 0f;
            float baseline2 = _baselineClock.Value + rankAdd;
            if (_baselineClock2 != null) _baselineClock2.Value = baseline2;

            float clockAdd = _clockAdd != null ? _clockAdd.Value : 0f;
            float synkaSec = baseline2 + clockAdd;
            if (_synkaClock != null) _synkaClock.Value = synkaSec;

            float tempHour = synkaSec / 3600f;
            if (_tempHour != null) _tempHour.Value = tempHour;
            if (_synkaHour != null) _synkaHour.Value = tempHour + 8f;
            return true;
        }

        public string GetFormattedManorTime()
        {
            return FormatElapsedMinutes(ReadElapsedManorMinutes());
        }

        public static string FormatElapsedMinutes(float elapsedMinutes)
        {
            int added = Mathf.Max(0, Mathf.FloorToInt(elapsedMinutes));
            int totalMins = (BaseMinutesFromMidnight + added) % (24 * 60);
            int hour24 = totalMins / 60;
            int minute = totalMins % 60;
            string ampm = hour24 >= 12 ? "PM" : "AM";
            int hour12 = hour24 % 12;
            if (hour12 == 0) hour12 = 12;
            return $"{hour12:00}:{minute:00} {ampm}";
        }

        private bool EnsureSynkaClockResolved(bool throttled)
        {
            var gm = GridManager.Instance;
            if (gm == null) return false;

            IntPtr gridPtr = gm.Pointer;
            if (gridPtr != _cachedGridPtr)
            {
                ClearCachedReferences();
                _cachedGridPtr = gridPtr;
            }

            if (_synkaFsm != null && (_synkaClock != null || _tempHour != null))
                return true;

            if (throttled && Time.unscaledTime < _nextLookupTime)
                return false;

            _nextLookupTime = Time.unscaledTime + 2.0f;
            ResolveTimeFsm();
            return _synkaFsm != null && (_synkaClock != null || _tempHour != null);
        }

        private void ResolveTimeFsm()
        {
            // 1. O(depth) direct hierarchy lookup under /DAY (finds SYNKA PROJECT even if inactive during early day init)
            GameObject synkaGo = null;
            var dayGo = GameObject.Find("/DAY");
            if (dayGo != null)
            {
                var synkaT = dayGo.transform.Find("SYNKA PROJECT");
                if (synkaT != null) synkaGo = synkaT.gameObject;
            }

            // 2. O(depth) fallback via /Global Manager's SYNKA PROJECT FsmGameObject reference
            if (synkaGo == null)
            {
                var globalMgr = GameObject.Find("/Global Manager");
                if (globalMgr != null)
                {
                    var gmFsms = globalMgr.GetComponents<PlayMakerFSM>();
                    for (int i = 0; i < gmFsms.Length; i++)
                    {
                        var f = gmFsms[i];
                        var refGo = f?.FsmVariables?.FindFsmGameObject("SYNKA PROJECT")?.Value;
                        if (refGo != null)
                        {
                            synkaGo = refGo;
                            break;
                        }
                    }
                }
            }

            if (synkaGo == null) return;

            var fsms = synkaGo.GetComponents<PlayMakerFSM>();
            for (int i = 0; i < fsms.Length; i++)
            {
                var f = fsms[i];
                if (f == null || f.FsmVariables == null) continue;
                var vars = f.FsmVariables;
                var sc = vars.FindFsmFloat("SYNKA CLOCK");
                var th = vars.FindFsmFloat("TEMP HOUR");
                var bc = vars.FindFsmFloat("BASELINE CLOCK");
                if (sc != null || th != null)
                {
                    _synkaFsm = f;
                    _baselineClock = bc;
                    _rankAdd = vars.FindFsmFloat("RANK ADD");
                    _baselineClock2 = vars.FindFsmFloat("BASELINE CLOCK 2");
                    _clockAdd = vars.FindFsmFloat("CLOCK ADD");
                    _synkaClock = sc;
                    _tempHour = th;
                    _synkaHour = vars.FindFsmFloat("SYNKA HOUR");
                    return;
                }
            }
        }

        private bool IsInBedroom(out GameObject roomObj)
        {
            roomObj = null;
            var gm = GridManager.Instance;
            if (gm == null) return false;
            var last = gm.LastRoom;
            if (last == null || last.transform == null) return false;

            roomObj = last.transform.gameObject;
            string rawName = roomObj.name ?? "";
            string cleanName = CleanRoomName(rawName);

            // 1. Direct keyword match against known Bedrooms (vanilla + expansion)
            for (int i = 0; i < BedroomKeywords.Length; i++)
            {
                if (cleanName.IndexOf(BedroomKeywords[i], StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }

            // 2. Check Spread Engine's live BedRooms instance list (includes custom Bedroom rooms)
            if (_spreadBedroomsProxy == null)
            {
                var spreadBedGo = GameObject.Find("/__SYSTEM/Spread Engine/BedRooms");
                _spreadBedroomsProxy = spreadBedGo?.GetComponent<PlayMakerArrayListProxy>();
            }
            var spreadList = _spreadBedroomsProxy?.arrayList;
            if (spreadList != null)
            {
                for (int i = 0; i < spreadList.Count; i++)
                {
                    var entry = spreadList[i];
                    if (entry == null) continue;
                    var go = entry.TryCast<GameObject>();
                    if (go != null && go.Pointer == roomObj.Pointer)
                        return true;
                }
            }

            // 3. Check RoomDraftHelper's BedroomRooms category list
            if (_draftHelper == null)
                _draftHelper = GameBridge.Find<RoomDraftHelper>(_ => true);

            if (_draftHelper != null)
            {
                var bedList = GameBridge.CategoryList(_draftHelper, "Bedroom");
                if (bedList != null)
                {
                    for (int i = 0; i < bedList.Count; i++)
                    {
                        var entry = bedList[i];
                        if (entry == null) continue;
                        var go = entry.TryCast<GameObject>();
                        string entryName = CleanRoomName(go != null ? go.name : entry.ToString());
                        if (!string.IsNullOrEmpty(entryName) &&
                            string.Equals(entryName, cleanName, StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                }
            }

            return false;
        }

        private static string CleanRoomName(string raw) => BluePrinceRooms.CustomRoom.StripTemplatePrefix(raw);
    }
}
