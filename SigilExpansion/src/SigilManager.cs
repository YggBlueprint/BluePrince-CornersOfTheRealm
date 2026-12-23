using System;
using System.Collections.Generic;
using BluePrinceRooms;
using Il2Cpp;
using UnityEngine;

namespace BluePrinceExpansion
{
    /// <summary>
    /// Tracks solved Sanctum Sigils from Global Persistent Manager, physically acquired Travel Mementos
    /// collected beside Herbert's postcards in the Inner Sanctum, morning Entrance Hall table pickups
    /// (1-3 slots locked once drafting begins), discovery-day bonus activations, and Pink rooms.
    /// </summary>
    public static class SigilManager
    {
        public static readonly RealmMetadata[] AllRealms =
        {
            new RealmMetadata { Id = RealmId.OrindaAries, DisplayName = "Orinda Aries", Aspects = "Black • Metro • Fog • Train", AbilityTitle = "Minecart Pass", SigilFsmBool = "Sigil Orinda Aries", UiChildName = "ORINDA ARIES", AccentColor = new Color(0.24f, 0.25f, 0.30f) },
            new RealmMetadata { Id = RealmId.FennAries, DisplayName = "Fenn Aries", Aspects = "Red • Martial • Foggy • Road", AbilityTitle = "Evidence Folder", SigilFsmBool = "Sigil Fenn Aries", UiChildName = "FENN ARIES", AccentColor = new Color(0.76f, 0.24f, 0.24f) },
            new RealmMetadata { Id = RealmId.ArchAries, DisplayName = "Arch Aries", Aspects = "Yellow • Industrial • Stormy • Train", AbilityTitle = "Loyalty Card", SigilFsmBool = "Sigil Arch Aries", UiChildName = "ARCH ARIES", AccentColor = new Color(0.84f, 0.72f, 0.28f) },
            new RealmMetadata { Id = RealmId.Eraja, DisplayName = "Eraja", Aspects = "Violet • Poetic • Rainy • Train", AbilityTitle = "Alarm Clock", SigilFsmBool = "Sigil Eraja", UiChildName = "ERAJA", AccentColor = new Color(0.58f, 0.40f, 0.76f) },
            new RealmMetadata { Id = RealmId.Corarica, DisplayName = "Corarica", Aspects = "Orange • Academic • Snowy • Roads", AbilityTitle = "Permafrost Charter", SigilFsmBool = "Sigil Corarica", UiChildName = "CORA RICA", AccentColor = new Color(0.85f, 0.50f, 0.22f) },
            new RealmMetadata { Id = RealmId.MoraJai, DisplayName = "Mora-Jai", Aspects = "White • Agricultural • Naval", AbilityTitle = "Mora-Jai Charm", SigilFsmBool = "Sigil Mora Jai", UiChildName = "MORA JAI", AccentColor = new Color(0.88f, 0.87f, 0.82f) },
            new RealmMetadata { Id = RealmId.Verra, DisplayName = "Verra", Aspects = "Pink • Devout • Heat • Turtleback", AbilityTitle = "Turtleback Rosary", SigilFsmBool = "Sigil Verra", UiChildName = "VERRA", AccentColor = new Color(0.88f, 0.48f, 0.70f) },
            new RealmMetadata { Id = RealmId.Nuance, DisplayName = "Nuance", Aspects = "Green • Martial • Windy • Airships", AbilityTitle = "Paraglider", SigilFsmBool = "Sigil Nuance", UiChildName = "NUANCE", AccentColor = new Color(0.32f, 0.68f, 0.38f) },
        };

        private static readonly HashSet<string> _pinkRooms = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "OASIS",
            "SACRED CHAPEL"
        };

        // Pre-cached enum key strings so hot-loop IsEquipped/IsAcquired checks allocate zero strings
        private static readonly string[] RealmKeyNames =
        {
            nameof(RealmId.OrindaAries),
            nameof(RealmId.FennAries),
            nameof(RealmId.ArchAries),
            nameof(RealmId.Eraja),
            nameof(RealmId.Corarica),
            nameof(RealmId.MoraJai),
            nameof(RealmId.Verra),
            nameof(RealmId.Nuance),
        };

        private static string KeyOf(RealmId realm)
        {
            int idx = (int)realm;
            return (uint)idx < (uint)RealmKeyNames.Length ? RealmKeyNames[idx] : realm.ToString();
        }

        // Mementos first discovered beside Herbert's postcard today stay active all day as a discovery-day bonus!
        private static readonly HashSet<RealmId> _discoveredToday = new HashSet<RealmId>();
        // Crest of Mount Holly stays active all day on the day it is first forged in the Furnace!
        private static bool _crestForgedToday;
#if DEBUG
        // Debug-only per-day equips (never persisted to ExpansionSaveState)
        private static readonly HashSet<RealmId> _debugForceEquippedToday = new HashSet<RealmId>();
#endif

        private static PlayMakerFSM _persistentFsm;
        public static bool SlotsLockedForToday { get; private set; }

#if DEBUG
        /// <summary>Debug-only override: treats all 8 Sigils as acquired and simultaneously active (>3 cap).</summary>
        public static bool DebugForceAllSigils { get; set; }

        /// <summary>Debug-only override: equips a single Realm Memento for today without mutating save state.</summary>
        public static void DebugForceEquipToday(RealmId realm)
        {
            _debugForceEquippedToday.Add(realm);
        }
#endif

        public static RealmMetadata MetaOf(RealmId id)
        {
            for (int i = 0; i < AllRealms.Length; i++)
                if (AllRealms[i].Id == id) return AllRealms[i];
            return AllRealms[0];
        }

        public static void RegisterPinkRoom(string roomName)
        {
            if (!string.IsNullOrWhiteSpace(roomName))
                _pinkRooms.Add(roomName.Trim().ToUpperInvariant());
        }

        public static bool IsPinkRoom(string roomName)
        {
            if (string.IsNullOrWhiteSpace(roomName)) return false;
            string norm = roomName.Trim().ToUpperInvariant();
            if (_pinkRooms.Contains(norm)) return true;
            if (norm == "CHAPEL" && IsEquipped(RealmId.Verra)) return true;
            return false;
        }

        /// <summary>
        /// Resets daily slot lock, clears discovery-day bonuses, and returns previously picked Mementos
        /// to the Entrance Hall table so each new morning starts fresh for physical table selection.
        /// </summary>
        internal static void ResetDailyLock(bool clearMorningLoadout = false)
        {
            SlotsLockedForToday = false;
            _persistentFsm = null;
            _discoveredToday.Clear();
            _crestForgedToday = false;
#if DEBUG
            _debugForceEquippedToday.Clear();
#endif

            if (clearMorningLoadout)
            {
                if (ExpansionSaveState.Current.ActiveSigils != null && ExpansionSaveState.Current.ActiveSigils.Count > 0)
                    ExpansionSaveState.Current.ActiveSigils.Clear();
                ExpansionSaveState.Current.MountHollyCrestCarriedToday = false;
            }
        }

        private static readonly Vector3 OuterRoomPos = new Vector3(-33.7815f, -1.328f, 10.1183f);

        private static bool IsIgnoredForDraftLock(Transform ch)
        {
            Vector3 pos = ch.position;
            // Ignore Outer Room (approx -33.78, -1.33, 10.12) and any room outside the 5x9 manor floor plane
            // (e.g. Outer Room west of x=5 or underground chambers below y=-4).
            if (pos.x < 5.0f || pos.y < -4.0f || (pos - OuterRoomPos).sqrMagnitude < 36.0f)
                return true;

            string raw = ch.name;
            if (string.IsNullOrEmpty(raw)) return false;

            // Ignore Corarica's overnight preserved room so morning table selection stays unlocked before drafting!
            if (Powers.CoraricaPermafrost.IsPreservedRoomTransform(ch))
                return true;

            // Ignore permanent / pre-placed manor anchors such as The Foundation(Clone)001
            return raw.StartsWith("The Foundation", StringComparison.OrdinalIgnoreCase) ||
                   raw.StartsWith("Foundation", StringComparison.OrdinalIgnoreCase) ||
                   raw.StartsWith("Entrance Hall", StringComparison.OrdinalIgnoreCase) ||
                   raw.StartsWith("Antechamber", StringComparison.OrdinalIgnoreCase) ||
                   raw.StartsWith("Room 46", StringComparison.OrdinalIgnoreCase);
        }

        internal static void CheckDraftLock()
        {
            if (SlotsLockedForToday || BluePrinceFramework.Persistence.QuickSaveRuntimeGate.IsQuickLoadActive) return;
            var pool = ExpansionSceneCache.GetRoomSpawnPools();
            if (pool == null) return;

            int childCount = pool.transform.childCount;
            for (int i = 0; i < childCount; i++)
            {
                var ch = pool.transform.GetChild(i);
                if (ch == null || !ch.gameObject.activeInHierarchy) continue;
                if (IsIgnoredForDraftLock(ch)) continue;

                SlotsLockedForToday = true;
                return;
            }
        }

        /// <summary>
        /// True while Red Pawn (Burden of the Pawn) is active today, disabling all Travel Mementos
        /// and the Crest of Mount Holly for the duration of the challenge.
        /// </summary>
        public static bool AreMementosDisabledToday =>
            string.Equals(Chess.ExpandedChessManager.ActiveRedTrialToday, Chess.ExpandedChessManager.TrialRedPawn, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Clears any Travel Mementos or Crest of Mount Holly picked up earlier this morning and refreshes
        /// the Entrance Hall table when Red Pawn (Burden of the Pawn) begins.
        /// </summary>
        public static void ClearCarriedMementosForRedPawn()
        {
            bool changed = false;
            var list = ExpansionSaveState.Current.ActiveSigils;
            if (list != null && list.Count > 0)
            {
                list.Clear();
                changed = true;
            }
            if (ExpansionSaveState.Current.MountHollyCrestCarriedToday)
            {
                ExpansionSaveState.Current.MountHollyCrestCarriedToday = false;
                changed = true;
            }
            if (_discoveredToday.Count > 0)
            {
                _discoveredToday.Clear();
                changed = true;
            }
            if (_crestForgedToday)
            {
                _crestForgedToday = false;
                changed = true;
            }
            if (changed)
                ExpansionSaveState.Save();

            World.TravelMementoDisplay.RefreshAllTableDisplays();
            ExpansionCore.DebugInfo("[SigilManager] Burden of the Pawn active -> disabled and returned all Travel Mementos & Crest of Mount Holly for today.");
        }

        /// <summary>True if the vanilla Sanctum Sigil puzzle has been solved in the Inner Sanctum.</summary>
        public static bool IsSolved(RealmId realm)
        {
#if DEBUG
            if (DebugForceAllSigils) return true;
            if (ExpansionCore.UnlockAllSigilsForTesting != null && ExpansionCore.UnlockAllSigilsForTesting.Value)
                return true;
#endif
            var fsm = GetPersistentFsm();
            if (fsm == null) return false;
            var b = fsm.FsmVariables.FindFsmBool(MetaOf(realm).SigilFsmBool);
            return b != null && b.Value;
        }

        /// <summary>True if the player has physically picked up this Realm's Travel Memento from its Sanctum table.</summary>
        public static bool IsAcquired(RealmId realm)
        {
#if DEBUG
            if (DebugForceAllSigils) return true;
            if (ExpansionCore.UnlockAllSigilsForTesting != null && ExpansionCore.UnlockAllSigilsForTesting.Value)
                return true;
#endif
            var list = ExpansionSaveState.Current.AcquiredMementos;
            if (list == null) return false;
            string key = KeyOf(realm);
            for (int i = 0; i < list.Count; i++)
                if (string.Equals(list[i], key, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        /// <summary>True if this Memento was first picked up from its Sanctum alcove earlier today.</summary>
        public static bool IsDiscoveredToday(RealmId realm) => _discoveredToday.Contains(realm);

        public static int AcquiredCount()
        {
            int count = 0;
            for (int i = 0; i < AllRealms.Length; i++)
                if (IsAcquired(AllRealms[i].Id)) count++;
            return count;
        }

        public static int MorningCarriedCount()
        {
            var list = ExpansionSaveState.Current.ActiveSigils;
            if (list == null) return 0;
            int count = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if (Enum.TryParse(list[i], true, out RealmId r) && IsAcquired(r))
                    count++;
            }
            return count;
        }

        /// <summary>
        /// Promotes a Temporary Tattoo Kit purchased yesterday into today's +1 Travel Memento carry slot
        /// (idempotent per dayNumber so reloading the same day never double-promotes or clears today's bonus).
        /// </summary>
        internal static void PromoteTomorrowTattooBonusForDay(int dayNumber)
        {
            if (dayNumber <= 0) return;
            var save = ExpansionSaveState.Current;
            if (save.TattooBonusLastPromotedDay == dayNumber) return;

            bool hadPending = save.PendingTattooBonusSlot;
            bool hadActive = save.ActiveTattooBonusSlotToday;
            save.ActiveTattooBonusSlotToday = hadPending;
            save.PendingTattooBonusSlot = false;
            save.TattooBonusLastPromotedDay = dayNumber;

            if (hadPending || hadActive)
            {
                ExpansionSaveState.Save();
                ExpansionCore.DebugInfo($"[SigilManager] Day {dayNumber} Temporary Tattoo Kit promotion: ActiveTattooBonusSlotToday={save.ActiveTattooBonusSlotToday}.");
            }
        }

        /// <summary>
        /// Base daily Realm Memento capacity without the Crest of Mount Holly's +1 bonus:
        /// 1 by default (once any Memento is acquired), +1 Royal Museum Travel Patch (Safehouse),
        /// +1 Cartographer's Valet Clasp (Room 46 8 Realms Map), +1 Valet's Silver Clasp (Reddington Valet Estate),
        /// plus +1 today when yesterday's Temporary Tattoo Kit is active.
        /// </summary>
        public static int MaxActiveSlotsWithoutCrest()
        {
#if DEBUG
            if (DebugForceAllSigils) return AllRealms.Length;
#endif
            if (AcquiredCount() <= 0) return 0;
            int baseCap = 1;
            if (ExpansionSaveState.Current.ValetClaspCoatCheckUnlocked) baseCap++;
            if (ExpansionSaveState.Current.ValetClaspRoom46Unlocked) baseCap++;
            if (ExpansionSaveState.Current.ReddingtonValetMementoSlotUnlocked) baseCap++;
            if (ExpansionSaveState.Current.ActiveTattooBonusSlotToday) baseCap++;
            return Math.Min(AllRealms.Length, baseCap);
        }

        /// <summary>Total daily Travel Memento carry limit (1 default + unlocked Valet Clasps + 1 while carrying Crest of Mount Holly).</summary>
        public static int MaxActiveSlots()
        {
            int cap = MaxActiveSlotsWithoutCrest();
            if (cap <= 0) return 0;
            if (IsMountHollyCrestEquipped())
                cap = Math.Min(AllRealms.Length, cap + 1);
            return cap;
        }

        /// <summary>True if the Crest of Mount Holly was first forged and picked up from the Furnace earlier today.</summary>
        public static bool IsMountHollyCrestForgedToday() => _crestForgedToday;

        internal static void CaptureQuickSave(QuickSave.SigilsQuickSaveData dst)
        {
            if (dst == null) return;
            dst.ActiveSigils = ExpansionSaveState.Current.ActiveSigils != null
                ? new List<string>(ExpansionSaveState.Current.ActiveSigils)
                : new List<string>();
            dst.MountHollyCrestCarriedToday = ExpansionSaveState.Current.MountHollyCrestCarriedToday;
            dst.DiscoveredToday = new List<int>(_discoveredToday.Count);
            foreach (var r in _discoveredToday)
                dst.DiscoveredToday.Add((int)r);
            dst.CrestForgedToday = _crestForgedToday;
            dst.SlotsLockedForToday = SlotsLockedForToday;
        }

        internal static void RestoreQuickSave(QuickSave.SigilsQuickSaveData src)
        {
            if (src == null) return;
            _persistentFsm = null;
            _discoveredToday.Clear();
            if (src.DiscoveredToday != null)
            {
                for (int i = 0; i < src.DiscoveredToday.Count; i++)
                    _discoveredToday.Add((RealmId)src.DiscoveredToday[i]);
            }
            _crestForgedToday = src.CrestForgedToday;
            SlotsLockedForToday = src.SlotsLockedForToday;

            if (ExpansionSaveState.Current.ActiveSigils == null)
                ExpansionSaveState.Current.ActiveSigils = new List<string>();
            ExpansionSaveState.Current.ActiveSigils.Clear();
            if (src.ActiveSigils != null)
            {
                for (int i = 0; i < src.ActiveSigils.Count; i++)
                    if (!string.IsNullOrWhiteSpace(src.ActiveSigils[i]))
                        ExpansionSaveState.Current.ActiveSigils.Add(src.ActiveSigils[i]);
            }
            ExpansionSaveState.Current.MountHollyCrestCarriedToday = src.MountHollyCrestCarriedToday;
        }

        /// <summary>True if the Crest of Mount Holly is actively carried today (either forged today in the Furnace OR picked up from the Entrance Hall table).</summary>
        public static bool IsMountHollyCrestEquipped()
        {
            if (AreMementosDisabledToday) return false;
            if (!ExpansionSaveState.Current.MountHollyCrestForged) return false;
#if DEBUG
            if (DebugForceAllSigils) return true;
#endif
            if (_crestForgedToday) return true;
            return ExpansionSaveState.Current.MountHollyCrestCarriedToday;
        }

        /// <summary>Records first-time forging in the Furnace — keeps the Crest carried immediately for the rest of today.</summary>
        public static void NotifyMountHollyCrestForgedToday()
        {
            ExpansionSaveState.Current.MountHollyCrestForged = true;
            ExpansionSaveState.Current.MountHollyCrestCarriedToday = true;
            _crestForgedToday = true;
            ExpansionSaveState.Save();
        }

        /// <summary>Picks up the Crest of Mount Holly from its dedicated spot on the Entrance Hall round table for today's run.</summary>
        public static bool TryPickMountHollyCrestFromEntranceTable(out string feedback)
        {
            if (AreMementosDisabledToday)
            {
                feedback = "Travel mementos are disabled under the Burden of the Pawn.";
                return false;
            }
            if (!ExpansionSaveState.Current.MountHollyCrestForged || IsMountHollyCrestEquipped())
            {
                feedback = "";
                return false;
            }
            if (SlotsLockedForToday)
            {
                feedback = "Today's travel mementos are already set.";
                return false;
            }

            ExpansionSaveState.Current.MountHollyCrestCarriedToday = true;
            ExpansionSaveState.Save();
            feedback = "You take up the Crest of Mount Holly.";
            ExpansionCore.DebugInfo("[SigilManager] Picked up Crest of Mount Holly from Entrance Hall table for today.");
            return true;
        }

        /// <summary>Returns the Crest of Mount Holly to its dedicated spot on the Entrance Hall table before drafting begins.</summary>
        public static bool TryReturnMountHollyCrestToEntranceTable(out string feedback)
        {
            if (SlotsLockedForToday || !ExpansionSaveState.Current.MountHollyCrestCarriedToday || _crestForgedToday)
            {
                feedback = "";
                return false;
            }

            // Do not allow setting the Crest down while its +1 bonus slot is actively occupied by an extra Realm Memento.
            if (MorningCarriedCount() > MaxActiveSlotsWithoutCrest())
            {
                feedback = "Set a travel memento back down before returning the Crest.";
                return false;
            }

            ExpansionSaveState.Current.MountHollyCrestCarriedToday = false;
            ExpansionSaveState.Save();
            feedback = "You return the Crest of Mount Holly to the Entrance Hall table.";
            ExpansionCore.DebugInfo("[SigilManager] Returned Crest of Mount Holly to Entrance Hall table.");
            return true;
        }

#if DEBUG
        /// <summary>Debug helper to directly set whether the forged Crest is carried today.</summary>
        public static void DebugSetMountHollyCrestCarried(bool carried)
        {
            if (carried && !ExpansionSaveState.Current.MountHollyCrestForged)
                ExpansionSaveState.Current.MountHollyCrestForged = true;
            _crestForgedToday = false;
            ExpansionSaveState.Current.MountHollyCrestCarriedToday = carried;
            ExpansionSaveState.Save();
        }
#endif

        /// <summary>True if the Memento is actively carried today (either chosen from Entrance Hall table OR discovered today in the Sanctum).</summary>
        public static bool IsEquipped(RealmId realm)
        {
            if (AreMementosDisabledToday) return false;
#if DEBUG
            if (DebugForceAllSigils || _debugForceEquippedToday.Contains(realm)) return true;
#endif
            if (_discoveredToday.Contains(realm)) return true;
            if (!IsAcquired(realm)) return false;

            var list = ExpansionSaveState.Current.ActiveSigils;
            if (list == null) return false;
            string key = KeyOf(realm);
            for (int i = 0; i < list.Count; i++)
                if (string.Equals(list[i], key, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        /// <summary>
        /// Permanently acquires a Travel Memento when picked up next to Herbert's postcard in its Sanctum alcove,
        /// activating it immediately for the rest of today (even if slots are full) and placing it on the
        /// Entrance Hall table starting tomorrow morning.
        /// </summary>
        public static bool TryAcquireFromSanctum(RealmId realm)
        {
            var list = ExpansionSaveState.Current.AcquiredMementos;
            if (list == null)
            {
                ExpansionSaveState.Current.AcquiredMementos = list = new List<string>();
            }

            string key = realm.ToString();
            bool already = false;
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], key, StringComparison.OrdinalIgnoreCase))
                {
                    already = true;
                    break;
                }
            }

            if (!already)
            {
                list.Add(key);
                ExpansionSaveState.Save();
            }

            _discoveredToday.Add(realm);
            ExpansionCore.DebugInfo($"[SigilManager] Physically acquired Travel Memento '{MetaOf(realm).DisplayName}' ({MetaOf(realm).AbilityTitle}) from Inner Sanctum — active immediately today!");
            return !already;
        }

        /// <summary>Picks up a Memento from the Entrance Hall round marble table for today's run.</summary>
        public static bool TryPickFromEntranceTable(RealmId realm, out string feedback)
        {
            if (AreMementosDisabledToday)
            {
                feedback = "Travel mementos are disabled under the Burden of the Pawn.";
                return false;
            }
            if (!IsAcquired(realm))
            {
                feedback = "";
                return false;
            }
            if (IsEquipped(realm))
            {
                feedback = "";
                return false;
            }
            if (SlotsLockedForToday)
            {
                feedback = "Today's travel mementos are already set.";
                return false;
            }

            int cap = MaxActiveSlots();
            var list = ExpansionSaveState.Current.ActiveSigils;
            if (MorningCarriedCount() >= cap)
            {
                feedback = cap == 1
                    ? "You may carry only 1 travel memento today. Set it back on the table to swap."
                    : $"You may carry up to {cap} travel mementos today. Set one back on the table to swap.";
                return false;
            }

            list.Add(realm.ToString());
            ExpansionSaveState.Save();
            feedback = $"You slip the {MetaOf(realm).AbilityTitle} into your pocket.";
            return true;
        }

        /// <summary>Sets a carried Memento back down onto its brass coaster on the Entrance Hall table before drafting begins.</summary>
        public static bool TryReturnToEntranceTable(RealmId realm, out string feedback)
        {
            if (SlotsLockedForToday)
            {
                feedback = "Today's travel mementos are already set.";
                return false;
            }

            var list = ExpansionSaveState.Current.ActiveSigils;
            string key = realm.ToString();
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], key, StringComparison.OrdinalIgnoreCase))
                {
                    list.RemoveAt(i);
                    ExpansionSaveState.Save();
                    feedback = $"You return the {MetaOf(realm).AbilityTitle} to the Entrance Hall table.";
                    return true;
                }
            }

            feedback = "";
            return false;
        }

        private static PlayMakerFSM GetPersistentFsm()
        {
            if (_persistentFsm == null)
                _persistentFsm = ExpansionSceneCache.GetPersistentFsm();
            return _persistentFsm;
        }
    }
}
