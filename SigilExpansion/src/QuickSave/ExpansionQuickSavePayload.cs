using System.Collections.Generic;

namespace BluePrinceExpansion.QuickSave
{
    /// <summary>
    /// Versioned per-day + staged-persistence QuickSave snapshot for Corners of the Realm.
    /// Compiled unconditionally (no YggBp-QuickSave dependency) so every controller can expose
    /// strongly-typed Capture/Restore helpers cleanly.
    /// </summary>
    internal sealed class ExpansionQuickSavePayload
    {
        public string SlotStoreEnvelopeJson { get; set; }
        public SigilsQuickSaveData Sigils { get; set; } = new SigilsQuickSaveData();
        public PowersQuickSaveData Powers { get; set; } = new PowersQuickSaveData();
        public WeatherMoraJaiQuickSaveData WeatherAndMoraJai { get; set; } = new WeatherMoraJaiQuickSaveData();
        public ChessQuickSaveData Chess { get; set; } = new ChessQuickSaveData();
        public YellowShopsQuickSaveData YellowShops { get; set; } = new YellowShopsQuickSaveData();
        public ReddingtonQuickSaveData Reddington { get; set; } = new ReddingtonQuickSaveData();
        public BelvedereQuickSaveData Belvedere { get; set; } = new BelvedereQuickSaveData();
        public MoonDaggerQuickSaveData MoonDagger { get; set; } = new MoonDaggerQuickSaveData();
        public WorldAndRoomsQuickSaveData WorldAndRooms { get; set; } = new WorldAndRoomsQuickSaveData();
    }

    internal sealed class SigilsQuickSaveData
    {
        public List<string> ActiveSigils { get; set; } = new List<string>();
        public bool MountHollyCrestCarriedToday { get; set; }
        public List<int> DiscoveredToday { get; set; } = new List<int>();
        public bool CrestForgedToday { get; set; }
        public bool SlotsLockedForToday { get; set; }
    }

    internal sealed class PowersQuickSaveData
    {
        public bool CarbonPaperHoldingToday { get; set; }
        public bool CarbonPaperDawnCopiesApplied { get; set; }

        public int BaronCommissionUsesRemaining { get; set; } = 1;
        public bool BaronThroneCommissionedToday { get; set; }

        public int CoraricaUsesRemaining { get; set; } = 1;
        public List<string> CoraricaSealedTodayCoords { get; set; } = new List<string>();
        public string CoraricaSealedTodayDisplayName { get; set; } = "";
        public string CoraricaSealedTodayCoord { get; set; } = "";
        public List<int> CoraricaPreservedTileIndices { get; set; } = new List<int>();

        public List<string> ErajaRestedBedroomCoords { get; set; } = new List<string>();

        public int FennUsesRemaining { get; set; } = 1;
        public string FennStoredEngineName { get; set; } = "";
        public string FennStoredRoomName { get; set; } = "";
        public int FennStoredGemCost { get; set; }
        public bool FennStoredIsOrindianBlackprint { get; set; }
        public string FennRetrievedRoomName { get; set; } = "";
        public int FennRetrievedCol { get; set; } = -1;
        public int FennRetrievedRank { get; set; } = -1;

        public int NuanceUsesRemaining { get; set; } = 1;
        public bool OrindaUndergroundStateApplied { get; set; }

        public int VerraTiersCompleted { get; set; }
        public bool VerraMiniShrineUnlocked { get; set; }
        public int VerraMiniShrineGoldOfferings { get; set; }
        public bool VerraBlessingOfHewam { get; set; }
        public int VerraMajorLuckBonus { get; set; }
        public List<int> VerraPendingOasisDripDraws { get; set; } = new List<int>();
        public int VerraLastScheduledDripDraw { get; set; }
    }

    internal sealed class WeatherMoraJaiQuickSaveData
    {
        public int MoraJaiActivatedColor { get; set; }
        public int[] MoraJaiManualCornerColors { get; set; } = new int[4];
        public string[] MoraJaiManualCornerRoomNames { get; set; } = { "", "", "", "" };

        public int SnowglobeSelectedColor { get; set; }

        public int ActiveWeatherColor { get; set; }
        public bool IsBlackFogActive { get; set; }
        public bool IsSouthMoonActive { get; set; }
        public bool IsNorthMoonActive { get; set; }
        public bool IsWestRiverEvaporated { get; set; }
        public bool IsOrangeSnowActive { get; set; }
        public bool IsBlueOuterMemoUnlocked { get; set; }
        public bool IsBlueCornerMemosActive { get; set; }
    }

    internal sealed class ChessQuickSaveData
    {
        public bool BlueChessActiveToday { get; set; }
        public bool RedChessActiveToday { get; set; }
        public string ActiveRedTrialToday { get; set; } = "";
        public bool RedTrialFailedToday { get; set; }
        public bool BluePowerSwitchedToday { get; set; }
        public int AdvancedEntranceBluePowerId { get; set; }
        public bool RedTrialLockedForToday { get; set; }
        public string AdvancedEntranceRedTrialId { get; set; } = "";

        public bool DraftedNewRoomToday { get; set; }
        public bool DraftedRedRoomToday { get; set; }
        public bool DraftedNonBlueManorRoomToday { get; set; }

        public List<string> RubiesPickedUpToday { get; set; } = new List<string>();
        public int RubiesWithheldFromGemsToday { get; set; }

        public List<int> RookVisitedTileKeys { get; set; } = new List<int>();
        public List<string> RookVisitedRoomKeys { get; set; } = new List<string>();
        public int RookCurrentTileCol { get; set; } = -1;
        public int RookCurrentTileRank { get; set; } = -1;
        public int RookDistinctRoomsEntered { get; set; }
        public bool RookHasActiveDoor { get; set; }
        public bool RookClearedSouthThreshold { get; set; }
        public float[] RookDoorEntryPos { get; set; }
        public float[] RookEntryForwardXZ { get; set; }
        public bool RookShadowCatchTriggered { get; set; }

        public bool MandateTriggeredToday { get; set; }
    }

    internal sealed class YellowShopsQuickSaveData
    {
        public bool YellowActiveToday { get; set; }
        public bool PurchasedDiskToday { get; set; }
        public string PurchasedInMenuName { get; set; } = "";
        public List<string> EnteredShopCoordsToday { get; set; } = new List<string>();

        public bool BlackMarketToolBoughtToday { get; set; }
        public bool JoyaMealBoughtToday { get; set; }
        public bool TinkerContraptionBoughtToday { get; set; }
        public bool CelestialAlmanacBoughtToday { get; set; }
        public bool ForbiddenTomeTakenToday { get; set; }
        public bool SouvenirParcelTakenToday { get; set; }
        public bool SnowglobeBoughtToday { get; set; }
        public bool SouvenirParcelOpenedToday { get; set; }

        public bool ShowroomHeistLockedToday { get; set; }
        public int ShowroomGoldSpentToday { get; set; }
        public bool ForbiddenRareDraftPending { get; set; }
        public bool DawnDeliveriesChecked { get; set; }
    }

    internal sealed class ReddingtonQuickSaveData
    {
        public bool IsInReddington { get; set; }
        public bool ArrivedByCarToday { get; set; }
        public int CarScratchesToday { get; set; }
        public float[] GarageReturnPos { get; set; }
        public float GarageReturnYaw { get; set; }

        public bool EnteredValetCourtyardToday { get; set; }
        public bool ReddingtonMusicPlayedToday { get; set; }
        public bool AnneLetterSpawnedToday { get; set; }
        public bool RescueEndedDayRecordedToday { get; set; }

        public List<string> PurchasedOfferKeys { get; set; } = new List<string>();
        public string LockedTodayEditionKey { get; set; } = "";
        public int LockedTodayEditionDay { get; set; }
        public bool LockedTodayArrivedByCar { get; set; }

        public int[] ValetDigits { get; set; } = new int[4];
        public bool ValetDrawerUnlocked { get; set; }
    }

    internal sealed class BelvedereQuickSaveData
    {
        public bool WasInBelvedere { get; set; }
        public int CurrentWeather { get; set; }
        public bool MoonShardVisible { get; set; }
        public bool FireplaceTargetOpen { get; set; }
        public float FireplaceProgress { get; set; }
        public bool AntechamberDoorsUnlockedToday { get; set; }
        public bool BelvedereMusicTriggeredToday { get; set; }
        public bool StarsUnseenTriggeredToday { get; set; }
    }

    internal sealed class MoonDaggerQuickSaveData
    {
        public bool SouthMoonActiveToday { get; set; }
        public bool NorthMoonActiveToday { get; set; }
        public bool HoldingSouthShard { get; set; }
        public bool HoldingNorthShard { get; set; }
        public bool SouthShardDroppedToday { get; set; }
        public bool NorthShardDroppedToday { get; set; }
        public bool OverflowItemGrantedToday { get; set; }
    }

    internal sealed class WorldAndRoomsQuickSaveData
    {
        public bool[] ReddingtonDeliveriesFruitEaten { get; set; } = new bool[3];
        public bool ReddingtonDeliveriesEnvelopeClaimed { get; set; }

        public bool BlueMarigoldLuckAppliedToday { get; set; }

        public string GardenersGraftOuterRoomName { get; set; } = "";
        public bool GardenersGraftOuterMechanicApplied { get; set; }
        public bool GardenersGraftRootCellarLuckActive { get; set; }
        public bool GardenersGraftShrineActive { get; set; }
        public bool GardenersGraftTombActive { get; set; }
        public List<string> GardenersGraftSeenDeadEndCoords { get; set; } = new List<string>();

        public int EstateCatBedroomPhase { get; set; }
        public bool EstateCatEntranceActivated { get; set; }
        public bool EstateCatMorningDiceSpawned { get; set; }

        public bool FurnacePanelUnlocked { get; set; }
        public int[] FurnaceDialIndices { get; set; } = new int[5];
        public int FurnaceButtonColorIndex { get; set; }
        public bool FurnaceDrawerOpen { get; set; }
        public bool FurnaceCrestReadyForPickup { get; set; }

        public bool GalleryCountedToday { get; set; }
        public int GalleryTodayTierCount { get; set; }

        public bool EastGardenFurnaceKeyOwned { get; set; }
        public bool EastGardenKeyPickedUp { get; set; }
        public bool EastGardenKeyInserted { get; set; }

        public bool EastGardenSol1Armed { get; set; }
        public bool EastGardenSol1Valid { get; set; }
        public int EastGardenSol1UniqueCount { get; set; }
        public bool[] EastGardenSol1Visited { get; set; }
        public bool EastGardenSol2Armed { get; set; }
        public bool EastGardenSol2Valid { get; set; }
        public int EastGardenSol2UniqueCount { get; set; }
        public bool[] EastGardenSol2Visited { get; set; }
        public bool EastGardenMaryArmed { get; set; }
        public int EastGardenMaryProgress { get; set; }

        public bool InterrogationRubyPickedUpToday { get; set; }
        public bool InterrogationEnteredToday { get; set; }

        public List<string> OasisCycleCoords { get; set; } = new List<string>();

        public int LetztesJahrRoastIdx { get; set; }
        public int LetztesJahrFoamIdx { get; set; }
    }
}
