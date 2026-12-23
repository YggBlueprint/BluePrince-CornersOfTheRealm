using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using BluePrinceRooms;

namespace BluePrinceExpansion
{
    /// <summary>
    /// Per-save-slot persistent state saved safely to `UserData/CornersOfTheRealm/saves/slot<N>/blueprince.expansion.json`.
    /// Never mutates Blue Prince's encrypted Easy Save 3 save files.
    /// </summary>
    public sealed class ExpansionSaveData
    {
        public int Format { get; set; } = 1;

        // Active 1..3 Realm Sigil slots carried today (chosen physically from Entrance Hall table each morning)
        public List<string> ActiveSigils { get; set; } = new List<string>();

        // Permanently collected Travel Mementos physically picked up beside Herbert's postcards in the Inner Sanctum
        public List<string> AcquiredMementos { get; set; } = new List<string>();

        // Valet Clasp carry-capacity unlocks (1 default + Safehouse + Room 46 8 Realms Map + Reddington Valet + Baron Crest = up to 5)
        // Note: ValetClaspCoatCheckUnlocked retains its legacy JSON key for save compatibility (now placed in Safehouse).
        public bool ValetClaspCoatCheckUnlocked { get; set; }
        public bool ValetClaspRoom46Unlocked { get; set; }

        // Arch Aries persistent 8-punch Loyalty Card (0..7)
        public int ArchAriesPunches { get; set; }

        // Corarica Permafrost Charter — 1-day frozen room preserved overnight (like a temporary 1-day Foundation).
        // Mandate of the Realms (+1 use) allows freezing a second room overnight via CoraricaExtraFrozenRooms.
        public string CoraricaFrozenRoomName { get; set; } = "";
        public string CoraricaFrozenEngineName { get; set; } = "";
        public int CoraricaFrozenCol { get; set; } = -1;
        public int CoraricaFrozenRank { get; set; } = -1;
        public int CoraricaFrozenYaw { get; set; }
        public int CoraricaFrozenOnDay { get; set; }
        public int CoraricaPreservedForDay { get; set; }
        public List<CoraricaFrozenSlot> CoraricaExtraFrozenRooms { get; set; } = new List<CoraricaFrozenSlot>();

        // West Path dry riverbed Verra Turtleback Tablet
        public bool WestRiverbedTabletRead { get; set; }

        // Mora-Jai discovered rule colors & world unlocks
        public List<string> MoraJaiDiscoveredRules { get; set; } = new List<string>();
        public bool EastGardenUnlocked { get; set; }
        public bool EastGardenRosewaryCompleted { get; set; }
        public bool MountHollyCrestForged { get; set; }
        public bool MountHollyCrestCarriedToday { get; set; }
        public bool EastGardenMaryPathCompleted { get; set; }
        public bool EastGardenMaryLetterRead { get; set; }
        public bool EastGardenAllowanceTokenClaimed { get; set; }
        public bool Room46BelvedereUnlocked { get; set; }
        public bool BelvedereMaryLetterRead { get; set; }
        public bool BelvedereDigClaimed { get; set; }
        public bool BelvedereAllowanceTokenClaimed { get; set; }
        public bool EastNorthRockSmashed { get; set; }
        public bool NorthEastGateUnlocked { get; set; }

        // Expansion Permanent Additions (e.g. "belvedere", "entrance_hall_cat", "letztes_jahr_press") shown left of Sigils on Blueprint Menu
        public List<string> UnlockedPermanentAdditions { get; set; } = new List<string>();
        public bool EntranceHallCatUnlocked { get; set; }
        public bool LetztesJahrPressUnlocked { get; set; }
        // Persisted speed dial notch (0 = 1.0x Decaf .. 5 = 1.5x Red Eye)
        public int LetztesJahrPressSpeedNotch { get; set; }

        // Mary / 8th Red Letter / Moon-Shard Cursed Effigy arc
        public bool InterrogationCabinetUnlocked { get; set; }
        public bool EighthRedLetterRead { get; set; }
        public bool SouthMoonShardClaimed { get; set; }
        public bool NorthMoonShardClaimed { get; set; }
        public bool MoonDaggerForged { get; set; }
        public bool EffigyPurified { get; set; }
        public string MoonPendantCarriedShard { get; set; } = "";
        public int MoonDaggerOverflowItemIndex { get; set; } = -1;

        // Expanded Chess persistence
        public bool EntranceHallChessBoardUnlocked { get; set; }
        public bool RedChessBoardUnlocked { get; set; }
        public string ArmedRedChessTrial { get; set; } = "";
        public List<string> ShatteredRedChessPieces { get; set; } = new List<string>();
        public List<string> ClaimedExpansionRedRubies { get; set; } = new List<string>();
        public List<string> BonusAxedRooms { get; set; } = new List<string>();
        public bool RedChessCapstoneUnlocked { get; set; }

        // 4 Black Flames (Orindian Ruins, Aries Court, Treasure Trove, Throne Room)
        public bool[] BlackenedFlames { get; set; } = new bool[4];
        public bool OrindianCastleUnlocked { get; set; }

        // Orindian Ruins 3x3 Progression & Vestibule / Cells / Oubliette State
        public bool OrindianVestibuleUnsealed { get; set; }
        public bool OrindianRailExpressUnlocked { get; set; }
        public bool B2RailSwitchTokenUnlocked { get; set; }
        public bool CellsWestUnlocked { get; set; }
        public bool CellsGrateReleased { get; set; }
        public bool CellsEastUnlocked { get; set; }
        public bool OublietteSluiceUnseized { get; set; }
        public bool OublietteCulvertExcavated { get; set; }
        public bool OublietteSolved { get; set; }
        public string OublietteSolveMethod { get; set; } = "";
        public bool OublietteCourierDispatchRead { get; set; }
        public int OublietteMonkOuterTomorrowDay { get; set; }
        public bool TorchGalleryPrismSeated { get; set; }
        public bool TorchGallerySolved { get; set; }
        public string TorchGallerySolveMethod { get; set; } = "";
        public bool TorchGalleryCodicilRead { get; set; }
        public bool RoyalCryptStageIUnlatched { get; set; }
        public int RoyalCryptMortarWettedDay { get; set; }
        public bool RoyalCryptMortarWettedInManor { get; set; }
        public bool RoyalCryptSolved { get; set; }
        public string RoyalCryptSolveMethod { get; set; } = "";
        public bool RoyalCryptPedigreeRead { get; set; }
        public List<string> UnlockedOrindianRooms { get; set; } = new List<string>();

        // Village of Reddington Progression (note: daily car scratches are intentionally NOT persisted!)
        public bool HasVisitedReddington { get; set; }
        public bool AnneReddingtonLetterPending { get; set; }
        public int ReddingtonRescueEndedDay { get; set; }
        public bool AnneReddingtonLetterRead { get; set; }
        public bool DriversLicenseUnlocked { get; set; }
        public int RedRookShatteredDay { get; set; }
        public bool ReddingtonValetMementoSlotUnlocked { get; set; }
        public List<string> SeenHeraldEditions { get; set; } = new List<string>();

        // Rainy Day Curios (Reddington secret rain-only shop) persistent rewards
        public bool ReddingtonSnowglobeUnlocked { get; set; }
        public bool PendingTattooBonusSlot { get; set; }
        public bool ActiveTattooBonusSlotToday { get; set; }
        public int TattooBonusLastPromotedDay { get; set; }
        public List<string> CarbonPaperCopiedRooms { get; set; } = new List<string>();

        // Reddington Market permanent Allowance deliveries (Entrance Hall Allowance Envelope & Fruit Basket)
        public int ReddingtonEnvelopeKeyTier { get; set; }
        public bool ReddingtonEnvelopeMajorKeyUnlocked { get; set; }
        public bool ReddingtonBasketAppleUnlocked { get; set; }
        public bool ReddingtonBasketBananaUnlocked { get; set; }
        public bool ReddingtonBasketOrangeUnlocked { get; set; }

        // Gallery progressive Art Critic Pamphlets fallback counter (synced with vanilla RoomRecords["GALLERY"])
        public int GalleryDraftCount { get; set; }

        // Expansion rooms drafted at least once (Manor or Orindian B2), gating Baron's Commission eligibility
        public List<string> DraftedExpansionRooms { get; set; } = new List<string>();
    }

    public sealed class CoraricaFrozenSlot
    {
        public string RoomName { get; set; } = "";
        public string EngineName { get; set; } = "";
        public int Col { get; set; } = -1;
        public int Rank { get; set; } = -1;
        public int Yaw { get; set; }
        public int FrozenOnDay { get; set; }
    }

    public static class ExpansionSaveState
    {
        private const string MainSectionKey = "state";
        private static int _loadedSlot = -1;

        public static bool IsSlotLoaded => BluePrinceFramework.Persistence.SlotSaveStore.Instance.IsSlotLoaded && _loadedSlot > 0;
        public static ExpansionSaveData Current { get; private set; } = new ExpansionSaveData();

        /// <summary>
        /// Retrieves a feature-specific strongly-typed save section inside <c>blueprince.expansion.json</c>.
        /// </summary>
        public static T GetFeatureSection<T>(string sectionKey) where T : class, new()
            => BluePrinceFramework.Persistence.SlotSaveStore.Instance.GetSection<T>(ExpansionCore.ModId, sectionKey);

        public static void SyncForCurrentSlot()
        {
            if (_loadedSlot > 0) return;

            var store = BluePrinceFramework.Persistence.SlotSaveStore.Instance;
            store.RegisterMod(ExpansionCore.ModId);
            if (!store.SyncForCurrentSlot()) return;

            _loadedSlot = store.CurrentSlot;
            Current = store.GetSection<ExpansionSaveData>(ExpansionCore.ModId, MainSectionKey) ?? new ExpansionSaveData();
            EnsureNonNullCollections(Current);
            ExpansionCore.Log.Msg($"[ExpansionSaveState] Loaded slot {_loadedSlot} via SlotSaveStore ({ExpansionCore.ModId}.json).");
        }

        /// <summary>
        /// Rebinds <see cref="Current"/> from <see cref="BluePrinceFramework.Persistence.SlotSaveStore"/>
        /// after a QuickLoad import or disk reload so in-memory state matches the restored snapshot.
        /// </summary>
        public static void RebindFromStore()
        {
            var store = BluePrinceFramework.Persistence.SlotSaveStore.Instance;
            store.RegisterMod(ExpansionCore.ModId);
            if (!store.IsSlotLoaded && !store.SyncForCurrentSlot()) return;

            _loadedSlot = store.CurrentSlot;
            Current = store.GetSection<ExpansionSaveData>(ExpansionCore.ModId, MainSectionKey) ?? new ExpansionSaveData();
            EnsureNonNullCollections(Current);
        }

        public static void Save()
        {
            var store = BluePrinceFramework.Persistence.SlotSaveStore.Instance;
            if (!store.IsSlotLoaded && !store.SyncForCurrentSlot()) return;
            _loadedSlot = store.CurrentSlot;
            store.SetSection(ExpansionCore.ModId, MainSectionKey, Current, saveImmediately: true);
        }

        public static void SaveImmediateToDisk()
        {
            var store = BluePrinceFramework.Persistence.SlotSaveStore.Instance;
            if (!store.IsSlotLoaded && !store.SyncForCurrentSlot()) return;
            _loadedSlot = store.CurrentSlot;
            store.SetSectionImmediate(ExpansionCore.ModId, MainSectionKey, Current);
        }

        public static void ResetLoadedSlot()
        {
            _loadedSlot = -1;
            BluePrinceFramework.Persistence.SlotSaveStore.Instance.ResetLoadedSlot();
        }

        private static void EnsureNonNullCollections(ExpansionSaveData data)
        {
            if (data.ActiveSigils == null) data.ActiveSigils = new List<string>();
            if (data.AcquiredMementos == null) data.AcquiredMementos = new List<string>();
            if (data.MoraJaiDiscoveredRules == null) data.MoraJaiDiscoveredRules = new List<string>();
            if (data.UnlockedOrindianRooms == null) data.UnlockedOrindianRooms = new List<string>();
            if (data.ShatteredRedChessPieces == null) data.ShatteredRedChessPieces = new List<string>();
            if (data.ClaimedExpansionRedRubies == null) data.ClaimedExpansionRedRubies = new List<string>();
            if (data.BonusAxedRooms == null) data.BonusAxedRooms = new List<string>();
            if (data.CoraricaExtraFrozenRooms == null) data.CoraricaExtraFrozenRooms = new List<CoraricaFrozenSlot>();
            if (data.UnlockedPermanentAdditions == null) data.UnlockedPermanentAdditions = new List<string>();
            if (data.CarbonPaperCopiedRooms == null) data.CarbonPaperCopiedRooms = new List<string>();
            if (data.SeenHeraldEditions == null) data.SeenHeraldEditions = new List<string>();
            if (data.DraftedExpansionRooms == null) data.DraftedExpansionRooms = new List<string>();
            if (data.ArmedRedChessTrial == null) data.ArmedRedChessTrial = "";
            if (data.BlackenedFlames == null || data.BlackenedFlames.Length != 4)
                data.BlackenedFlames = new bool[4];
        }

        public static string CanonicalizeExpansionRoomKey(string roomName)
        {
            if (string.IsNullOrWhiteSpace(roomName)) return "";
            string key = roomName.Trim().ToUpperInvariant();
            if (key == "KINGS CHAMBER" || key == "KINGSCHAMBER") return "KING'S CHAMBER";
            if (key == "ORINDIANVESTIBULE") return "ORINDIAN VESTIBULE";
            if (key == "THECELLS" || key == "CELLS") return "THE CELLS";
            if (key == "THEOUBLIETTE" || key == "OUBLIETTE") return "THE OUBLIETTE";
            if (key == "TORCHGALLERY") return "TORCH GALLERY";
            if (key == "ROYALCRYPT") return "ROYAL CRYPT";
            if (key == "SUNKENAQUEDUCT") return "SUNKEN AQUEDUCT";
            if (key == "SOLITARYCONFINEMENT") return "SOLITARY CONFINEMENT";
            if (key == "EFFIGYCHAMBER") return "EFFIGY CHAMBER";
            if (key == "INTERROGATIONROOM") return "INTERROGATION ROOM";
            return key;
        }

        public static bool HasRecordedDraftedExpansionRoom(string roomName)
        {
            string key = CanonicalizeExpansionRoomKey(roomName);
            if (string.IsNullOrEmpty(key)) return false;
            var list = Current?.DraftedExpansionRooms;
            if (list == null) return false;
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(CanonicalizeExpansionRoomKey(list[i]), key, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public static void RecordDraftedExpansionRoom(string roomName)
        {
            string key = CanonicalizeExpansionRoomKey(roomName);
            if (string.IsNullOrEmpty(key)) return;
            SyncForCurrentSlot();
            if (Current.DraftedExpansionRooms == null)
                Current.DraftedExpansionRooms = new List<string>();
            if (HasRecordedDraftedExpansionRoom(key)) return;
            Current.DraftedExpansionRooms.Add(key);
            Save();
            ExpansionCore.DebugInfo($"[ExpansionSaveState] Recorded first draft of expansion room '{key}'.");
        }
    }
}
