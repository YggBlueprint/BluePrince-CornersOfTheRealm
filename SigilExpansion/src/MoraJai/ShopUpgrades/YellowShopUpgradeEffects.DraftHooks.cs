using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using BluePrinceExpansion.World;
using BluePrinceFramework.Rooms;
using BluePrinceRooms;
using HarmonyLib;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using Il2CppHutongGames.PlayMaker.Actions;
using Il2CppPathologicalGames;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion
{
    public sealed partial class YellowShopUpgrades
    {
        // ============================================================================================
        // 8. DRAFT POOL, RARITY, FORBIDDEN TOME & BOTANICAL GIFT SHOP HOOKS
        // ============================================================================================

        private static void ApplyStructuralDraftUpgradesToEngine(ShopDef shop, int variant, GameObject engineGo, PlayMakerFSM fsm)
        {
            if (shop == null || engineGo == null || fsm == null) return;

            if (shop.Key == "BOOKSHOP" && variant == 1)
            {
                DraftPoolService.AddRoomCopies(engineGo, copies: 1, targetLists: IndependentBookshopLists, allowDuplicates: false);
            }
            else if (shop.Key == "ARMORY" && variant == 1)
            {
                bool hasKnight = GetActiveChessPower() == 2;
                var rStr = fsm.FsmVariables.FindFsmString("RARITY");
                var rOv = fsm.FsmVariables.FindFsmInt("RARITY OVERRIDE");
                if (!hasKnight)
                {
                    if (rStr != null) rStr.Value = "3"; // Unusual
                    if (rOv != null) rOv.Value = 3;
                }
                else
                {
                    if (rStr != null) rStr.Value = "2"; // Standard
                    if (rOv != null) rOv.Value = 0;
                }

                DraftPoolService.AddRoomCopies(engineGo, copies: 1, targetLists: ArmoryDraftPoolLists, allowDuplicates: false);
            }
        }

        private void ApplyDailyDraftPoolUpgrades()
        {
            if (GetShopUpgradeVariant("BOOKSHOP") == 1)
            {
                var s = FindShopByKey("BOOKSHOP");
                var go = FindShopRoomEngine(s);
                var fsm = go != null ? go.GetComponent<PlayMakerFSM>() : null;
                if (go != null && fsm != null)
                    ApplyStructuralDraftUpgradesToEngine(s, 1, go, fsm);
            }
            if (GetShopUpgradeVariant("ARMORY") == 1)
            {
                var s = FindShopByKey("ARMORY");
                var go = FindShopRoomEngine(s);
                var fsm = go != null ? go.GetComponent<PlayMakerFSM>() : null;
                if (go != null && fsm != null)
                    ApplyStructuralDraftUpgradesToEngine(s, 1, go, fsm);
            }
        }

        private void SyncEmergencyKeysmithRarity(int keysHeld)
        {
            int tier = keysHeld <= 0 ? 0 : (keysHeld <= 2 ? 1 : 2);
            if (tier == _lastEmergencyKeyTier) return;
            _lastEmergencyKeyTier = tier;

            var shop = FindShopByKey("LOCKSMITH");
            var engineGo = FindShopRoomEngine(shop);
            var fsm = engineGo != null ? engineGo.GetComponent<PlayMakerFSM>() : null;
            if (engineGo == null || fsm == null) return;

            var rStr = fsm.FsmVariables.FindFsmString("RARITY");
            var rOv = fsm.FsmVariables.FindFsmInt("RARITY OVERRIDE");

            if (tier == 0) // 0 Keys -> Commonplace ("1") + Rarity Bump Major
            {
                if (rStr != null) rStr.Value = "1";
                if (rOv != null) rOv.Value = 1;
                AddEngineToPickerList("RARITY BUMP MAJOR", engineGo);
            }
            else if (tier == 1) // 1..2 Keys -> Standard Unusual ("3")
            {
                if (rStr != null) rStr.Value = "3";
                if (rOv != null) rOv.Value = 0;
                RemoveEngineFromPickerList("RARITY BUMP MAJOR", engineGo);
            }
            else // 3+ Keys -> Rare ("4")
            {
                if (rStr != null) rStr.Value = "4";
                if (rOv != null) rOv.Value = 4;
                RemoveEngineFromPickerList("RARITY BUMP MAJOR", engineGo);
            }

            ExpansionCore.DebugInfo($"[YellowShopUpgrades] Emergency Keysmith rarity updated for {keysHeld} Keys -> tier {tier} ({rStr?.Value}).");
        }

        private static void ForbiddenTome_PerformValidation_Postfix(RoomDraftHelper __instance)
        {
            try
            {
                if (_instance == null || !_instance._forbiddenRareDraftPending || __instance == null) return;
                _instance.OnPerformValidationForForbiddenTome(__instance);
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[YellowShopUpgrades] Forbidden Tome PerformValidation postfix error: {ex.Message}");
            }
        }

        private void OnPerformValidationForForbiddenTome(RoomDraftHelper helper)
        {
            var masterPicker = helper.MasterPicker;
            if (masterPicker == null) return;

            // Preserve the Free Rare guarantee for an indoor Manor draft (Outer Room has its own separate 8-room deck)
            var standVar = masterPicker.FsmVariables.FindFsmBool("Standalone");
            if (standVar != null && standVar.Value) return;

            var slot1Go = masterPicker.FsmVariables.FindFsmGameObject("RoomEngine1")?.Value;
            var slot2Go = masterPicker.FsmVariables.FindFsmGameObject("RoomEngine2")?.Value;
            var slot3Var = masterPicker.FsmVariables.FindFsmGameObject("RoomEngine");
            if (slot3Var == null) return;

            var rareEngine = PickPositionallyValidRareEngine(helper, slot1Go, slot2Go);
            if (rareEngine == null) return;

            var rareFsm = rareEngine.GetComponent<PlayMakerFSM>();
            if (rareFsm == null) return;

            int origGemCost = rareFsm.FsmVariables.FindFsmInt("GEM COST")?.Value ?? 0;
            int effRarity = GetEffectiveRoomRarity(rareFsm);
            WaiveEngineGemCostTemporarily(rareFsm, rareEngine.name);

            // MASTER PICKER - OVERRIDE State 81 copies MasterPicker.RoomEngine -> PLAN MANAGEMENT.CurrentRoomEngine
            // right before Trigger Room Engine 3 reads ROOM NAME, GEM COST (now 0), rotations, and textures!
            slot3Var.Value = rareEngine;
            var mpPlan3 = masterPicker.FsmVariables.FindFsmGameObject("PLAN3 - ENGINE");
            if (mpPlan3 != null) mpPlan3.Value = rareEngine;

            _forbiddenRareDraftPending = false;
            _forbiddenWaiverActive = true;
            _forbiddenWaiverArmedAt = Time.unscaledTime;

            string roomLabel = rareFsm.FsmVariables.FindFsmString("ROOM NAME")?.Value ?? rareEngine.name;
            ExpansionCore.DebugInfo($"[YellowShopUpgrades] Forbidden Tome injected Rare room '{roomLabel}' (tier={effRarity}, gems {origGemCost}->0) into Slot 3 before Trigger Room Engine 3.");
        }

        private static void BotanicalGiftShop_StartDraft_Prefix()
        {
            try
            {
                if (_instance == null || GetShopUpgradeVariant("GIFTSHOP") != 2) return;
                _instance.OnStartDraftForBotanicalGiftShop();
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[YellowShopUpgrades] Botanical Gift Shop draft prefix error: {ex.Message}");
            }
        }

        private void OnStartDraftForBotanicalGiftShop()
        {
            bool insideGiftShop = _currentShop != null && _currentShop.Key == "GIFTSHOP";
            bool adjacentToGiftShop = insideGiftShop || IsCurrentDraftTargetAdjacentToGiftShop();
            if (!adjacentToGiftShop) return;

            WaiveAllGreenRoomGemCosts();
            if (!insideGiftShop)
            {
                _botanicalAdjacentWaiverActive = true;
                _botanicalAdjacentWaiverArmedAt = Time.unscaledTime;
            }
            ExpansionCore.DebugInfo($"[YellowShopUpgrades] Botanical Gift Shop waived Green Room gem costs for adjacent draft (inside={insideGiftShop}, waived={_tempWaivedGemCosts.Count}).");
        }

        private void SyncBotanicalGiftShopStandingWaiver(ShopDef currentShop)
        {
            bool shouldWaive = GetShopUpgradeVariant("GIFTSHOP") == 2 && currentShop != null && currentShop.Key == "GIFTSHOP";
            if (shouldWaive)
            {
                if (!_botanicalStandingWaiverActive)
                {
                    _botanicalStandingWaiverActive = true;
                    WaiveAllGreenRoomGemCosts();
                    ExpansionCore.DebugInfo($"[YellowShopUpgrades] Entered Botanical Gift Shop — waived {_tempWaivedGemCosts.Count} Green Room engine gem costs.");
                }
            }
            else if (_botanicalStandingWaiverActive)
            {
                _botanicalStandingWaiverActive = false;
                if (!_wasDraftUiActive && !_botanicalAdjacentWaiverActive)
                    RestoreTemporaryWaivedGemCosts();
            }
        }

        private void ResolveDraftFsms()
        {
            var sys = GameObject.Find("/__SYSTEM");
            if (sys == null) return;
            Transform sysTf = sys.transform;

            if (_draftUiGo == null)
            {
                var tf = sysTf.Find("THE DRAFT/anchor/DRAFT UI");
                if (tf != null) _draftUiGo = tf.gameObject;
            }
            if (_draftUiGo != null && _draftUiFsm == null)
            {
                _draftUiFsm = _draftUiGo.GetComponent<PlayMakerFSM>();
                _draftUiAreDraftingVar = _draftUiFsm?.FsmVariables?.FindFsmBool("are drafting");
            }
            if (_planManagementFsm == null)
            {
                var pmTf = sysTf.Find("THE DRAFT/PLAN MANAGEMENT");
                if (pmTf != null) _planManagementFsm = pmTf.GetComponent<PlayMakerFSM>();
            }
            if (_gridDataFsm == null)
            {
                var gridTf = sysTf.Find("THE GRID");
                if (gridTf != null)
                {
                    var fsms = gridTf.GetComponents<PlayMakerFSM>();
                    for (int i = 0; i < fsms.Length; i++)
                    {
                        if (fsms[i] != null && string.Equals(fsms[i].FsmName, "GRID DATA", StringComparison.OrdinalIgnoreCase))
                        {
                            _gridDataFsm = fsms[i];
                            break;
                        }
                    }
                    if (_gridDataFsm == null && fsms.Length > 0)
                        _gridDataFsm = fsms[0];
                }
            }
        }

        private bool IsCurrentDraftTargetAdjacentToGiftShop()
        {
            if (_planManagementFsm == null || _gridDataFsm == null)
                ResolveDraftFsms();

            // Outer room drafts are standalone and not adjacent to indoor Manor tiles
            if (_planManagementFsm != null)
            {
                var standVar = _planManagementFsm.FsmVariables.FindFsmBool("Standalone");
                if (standVar != null && standVar.Value) return false;
            }

            if (_gridDataFsm == null) return false;
            var targetTileVar = _gridDataFsm.FsmVariables.FindFsmInt("Target Tile");
            int targetTile = targetTileVar != null ? targetTileVar.Value : 0;
            if (targetTile < 1 || targetTile > 45) return false;

            int targetCol = (targetTile - 1) % 5;
            int targetRank = (targetTile - 1) / 5;

            var gm = GridManager.Instance;
            var inst = gm != null ? gm.InstantiatedRoomList : null;
            if (inst == null || inst.Count == 0) return false;

            // Anchor 10m Manor grid to Entrance Hall (C1 = col 2, rank 0)
            float originX = 15f;
            float originZ = 15f;
            var entrance = ExpansionSceneCache.GetEntranceHall();
            if (entrance != null)
            {
                originX = entrance.transform.position.x - 20f;
                originZ = entrance.transform.position.z;
            }

            for (int i = 0; i < inst.Count; i++)
            {
                var r = inst[i];
                if (r == null) continue;
                if (r.name.IndexOf("Gift", StringComparison.OrdinalIgnoreCase) < 0) continue;
                Vector3 pos = r.transform.position;
                if (pos.y < -50f) continue;

                float gx = (pos.x - originX) / 10f;
                float gz = (pos.z - originZ) / 10f;
                int col = Mathf.RoundToInt(gx);
                int rank = Mathf.RoundToInt(gz);
                if (Mathf.Abs(gx - col) > 0.35f || Mathf.Abs(gz - rank) > 0.35f) continue;
                if (col < 0 || col > 4 || rank < 0 || rank > 8) continue;

                if (Math.Abs(targetCol - col) + Math.Abs(targetRank - rank) == 1)
                    return true;
            }
            return false;
        }

        private static bool IsGreenRoomEngine(GameObject engineGo, PlayMakerFSM engineFsm)
        {
            if (engineGo == null || engineFsm == null) return false;
            string typeStr = engineFsm.FsmVariables.FindFsmString("TYPE")?.Value ?? "";
            return typeStr.IndexOf("Green", StringComparison.OrdinalIgnoreCase) >= 0
                || KnownGreenRoomNames.Contains(engineGo.name);
        }

        private void WaiveAllGreenRoomGemCosts()
        {
            var engines = ExpansionSceneCache.GetRoomEngines();
            if (engines == null) return;
            Transform root = engines.transform;
            for (int i = 0; i < root.childCount; i++)
            {
                var ch = root.GetChild(i);
                if (ch == null) continue;
                var fsm = ch.GetComponent<PlayMakerFSM>();
                if (fsm == null) continue;
                if (IsGreenRoomEngine(ch.gameObject, fsm))
                    WaiveEngineGemCostTemporarily(fsm, ch.name, isGreenRoom: true);
            }
        }

        private static bool IsTerraceDraftedToday()
        {
            var gm = GridManager.Instance;
            var inst = gm != null ? gm.InstantiatedRoomList : null;
            if (inst == null) return false;
            for (int i = 0; i < inst.Count; i++)
            {
                var r = inst[i];
                if (r != null && r.name.IndexOf("Terrace", StringComparison.OrdinalIgnoreCase) >= 0 && r.transform.position.y > -50f)
                    return true;
            }
            return false;
        }

        private void TickDraftUiHooks(float now)
        {
            if (_draftUiGo == null || _draftUiFsm == null || _planManagementFsm == null || _gridDataFsm == null)
            {
                if (now >= _nextDraftUiLookup)
                {
                    _nextDraftUiLookup = now + 2.0f;
                    ResolveDraftFsms();
                }
                if (_draftUiFsm == null) return;
            }

            // NOTE: /__SYSTEM/THE DRAFT/anchor/DRAFT UI remains activeInHierarchy == true even when idle!
            // Ground truth for an open draft session is DRAFT UI FSM's "are drafting" bool (false in "Listener").
            bool active = _draftUiAreDraftingVar != null
                ? _draftUiAreDraftingVar.Value
                : !string.Equals(_draftUiFsm.ActiveStateName, "Listener", StringComparison.OrdinalIgnoreCase);

            if (active && !_wasDraftUiActive)
            {
                _wasDraftUiActive = true;
                _forbiddenWaiverActive = false;
                OnDraftUiOpened();
            }
            else if (!active && _wasDraftUiActive)
            {
                _wasDraftUiActive = false;
                _botanicalAdjacentWaiverActive = false;
                _forbiddenWaiverActive = false;
                if (!_botanicalStandingWaiverActive)
                    RestoreTemporaryWaivedGemCosts();
            }
            else if (!active && ((_botanicalAdjacentWaiverActive && now > _botanicalAdjacentWaiverArmedAt + 2.5f) ||
                                 (_forbiddenWaiverActive && now > _forbiddenWaiverArmedAt + 3.5f)))
            {
                // Safety net if StartDraft / PerformValidation fired but DRAFT UI never opened
                _botanicalAdjacentWaiverActive = false;
                _forbiddenWaiverActive = false;
                if (!_botanicalStandingWaiverActive)
                    RestoreTemporaryWaivedGemCosts();
            }
        }

        private void OnDraftUiOpened()
        {
            if (_planManagementFsm == null)
                ResolveDraftFsms();
            if (_planManagementFsm == null) return;

            // Botanical Gift Shop (v2): belt-and-suspenders check on PLAN MANAGEMENT's active 3 draft slots
            // (canonical waiver already ran before PLAN MANAGEMENT copied GEM COST, either on room entry or StartDraft).
            if (GetShopUpgradeVariant("GIFTSHOP") == 2 &&
                (_botanicalStandingWaiverActive || _botanicalAdjacentWaiverActive || IsCurrentDraftTargetAdjacentToGiftShop()))
            {
                WaiveAllGreenRoomGemCosts();
                ZeroGreenRoomPlanManagementCost(_planManagementFsm, "PLAN1 - ENGINE", "PLAN1 - GEM COST");
                ZeroGreenRoomPlanManagementCost(_planManagementFsm, "PLAN2 - ENGINE", "PLAN2 - GEM COST");
                ZeroGreenRoomPlanManagementCost(_planManagementFsm, "PLAN3 - ENGINE", "PLAN3 - GEMCOST");
            }
        }

        private static void ZeroGreenRoomPlanManagementCost(PlayMakerFSM pmFsm, string engineVarName, string costVarName)
        {
            if (pmFsm == null) return;
            var engVar = pmFsm.FsmVariables.FindFsmGameObject(engineVarName);
            var eng = engVar != null ? engVar.Value : null;
            if (eng == null) return;
            var efsm = eng.GetComponent<PlayMakerFSM>();
            if (efsm == null || !IsGreenRoomEngine(eng, efsm)) return;
            var costVar = pmFsm.FsmVariables.FindFsmInt(costVarName);
            if (costVar != null && costVar.Value > 0)
                costVar.Value = 0;
        }

        private void WaiveEngineGemCostTemporarily(PlayMakerFSM engineFsm, string engineName, bool isGreenRoom = false)
        {
            if (engineFsm == null) return;
            if (ExpansionSceneCache.IsRoomEngineAxed(engineName)) return;
            var gemVar = engineFsm.FsmVariables.FindFsmInt("GEM COST");
            if (gemVar == null || gemVar.Value <= 0) return;

            for (int i = 0; i < _tempWaivedGemCosts.Count; i++)
                if (_tempWaivedGemCosts[i].GemVar == gemVar) return;

            _tempWaivedGemCosts.Add((engineName, gemVar, gemVar.Value, isGreenRoom));
            gemVar.Value = 0;
        }

        private void RestoreTemporaryWaivedGemCosts()
        {
            if (_tempWaivedGemCosts.Count == 0) return;

            // If Terrace was drafted during this session, Terrace keeps all Green Rooms at 0 Gems for the day —
            // do not overwrite Terrace's 0-gem bonus on Green Rooms (or any permanently Axed room!) back to non-zero!
            bool terraceActive = IsTerraceDraftedToday();
            for (int i = 0; i < _tempWaivedGemCosts.Count; i++)
            {
                var (engineName, gemVar, orig, isGreen) = _tempWaivedGemCosts[i];
                if (gemVar != null && !(terraceActive && isGreen) && !ExpansionSceneCache.IsRoomEngineAxed(engineName))
                    gemVar.Value = orig;
            }
            _tempWaivedGemCosts.Clear();
        }

        private static int GetEffectiveRoomRarity(PlayMakerFSM engineFsm)
        {
            if (engineFsm == null) return 0;
            bool ignoreOverride = engineFsm.FsmVariables.FindFsmBool("RARITY OVERRIDE IGNORE")?.Value ?? false;
            int ov = engineFsm.FsmVariables.FindFsmInt("RARITY OVERRIDE")?.Value ?? 0;
            if (!ignoreOverride && ov >= 1 && ov <= 4)
                return ov;

            string raw = (engineFsm.FsmVariables.FindFsmString("RARITY")?.Value ?? "").Trim();
            if (raw == "4" || raw.Equals("Rare", StringComparison.OrdinalIgnoreCase)) return 4;
            if (raw == "3" || raw.Equals("Unusual", StringComparison.OrdinalIgnoreCase)) return 3;
            if (raw == "2" || raw.Equals("Standard", StringComparison.OrdinalIgnoreCase)) return 2;
            if (raw == "1" || raw.Equals("Commonplace", StringComparison.OrdinalIgnoreCase) || raw.Equals("Common", StringComparison.OrdinalIgnoreCase)) return 1;
            return 0;
        }

        private static GameObject PickPositionallyValidRareEngine(RoomDraftHelper helper, GameObject slot1Go, GameObject slot2Go)
        {
            if (helper == null) return null;

            var excludedPtrs = new HashSet<IntPtr>();
            if (slot1Go != null) excludedPtrs.Add(slot1Go.Pointer);
            if (slot2Go != null) excludedPtrs.Add(slot2Go.Pointer);

            var ignored = helper._actualIgnoredRooms;
            if (ignored != null)
            {
                for (int i = 0; i < ignored.Count; i++)
                {
                    var go = ignored[i];
                    if (go != null) excludedPtrs.Add(go.Pointer);
                }
            }
            var ignoredBase = helper._ignoredRooms;
            if (ignoredBase != null)
            {
                for (int i = 0; i < ignoredBase.Count; i++)
                {
                    var go = ignoredBase[i];
                    if (go != null) excludedPtrs.Add(go.Pointer);
                }
            }

            var draftedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var gm = GridManager.Instance;
            var inst = gm != null ? gm.InstantiatedRoomList : null;
            if (inst != null)
            {
                for (int i = 0; i < inst.Count; i++)
                {
                    if (inst[i] != null && inst[i].transform.position.y > -50f)
                        draftedNames.Add(MoraJaiHouseManager.CleanRoomName(inst[i].name));
                }
            }

            var seenPtrs = new HashSet<IntPtr>();
            var strictRare = new List<GameObject>(16);
            var fallbackRareDeck = new List<GameObject>(16);

            // Scan the tile's live positionally-filtered decks prepared by PLAN PICKER for this exact doorway:
            // every engine in these 4 lists is already guaranteed positionally legal & rotatable for this tile!
            CollectPositionalRareCandidates(helper.Rare, isRareDeck: true, excludedPtrs, draftedNames, seenPtrs, strictRare, fallbackRareDeck);
            CollectPositionalRareCandidates(helper.RareGems, isRareDeck: true, excludedPtrs, draftedNames, seenPtrs, strictRare, fallbackRareDeck);
            CollectPositionalRareCandidates(helper.Common, isRareDeck: false, excludedPtrs, draftedNames, seenPtrs, strictRare, fallbackRareDeck);
            CollectPositionalRareCandidates(helper.CommonGems, isRareDeck: false, excludedPtrs, draftedNames, seenPtrs, strictRare, fallbackRareDeck);

            if (strictRare.Count > 0)
                return strictRare[UnityEngine.Random.Range(0, strictRare.Count)];
            if (fallbackRareDeck.Count > 0)
                return fallbackRareDeck[UnityEngine.Random.Range(0, fallbackRareDeck.Count)];
            return null;
        }

        private static void CollectPositionalRareCandidates(
            PlayMakerArrayListProxy proxy,
            bool isRareDeck,
            HashSet<IntPtr> excludedPtrs,
            HashSet<string> draftedNames,
            HashSet<IntPtr> seenPtrs,
            List<GameObject> strictRare,
            List<GameObject> fallbackRareDeck)
        {
            var list = proxy != null ? proxy.arrayList : null;
            if (list == null) return;

            for (int i = 0; i < list.Count; i++)
            {
                var go = list[i] != null ? list[i].TryCast<GameObject>() : null;
                if (go == null) continue;
                IntPtr ptr = go.Pointer;
                if (excludedPtrs.Contains(ptr) || !seenPtrs.Add(ptr)) continue;

                var fsm = go.GetComponent<PlayMakerFSM>();
                if (fsm == null) continue;
                var pr = fsm.FsmVariables.FindFsmBool("POOL REMOVAL");
                if (pr != null && pr.Value) continue;

                string roomName = fsm.FsmVariables.FindFsmString("ROOM NAME")?.Value ?? go.name;
                if (draftedNames.Contains(MoraJaiHouseManager.CleanRoomName(roomName)) ||
                    draftedNames.Contains(MoraJaiHouseManager.CleanRoomName(go.name)))
                    continue;

                if (GetEffectiveRoomRarity(fsm) == 4)
                    strictRare.Add(go);
                else if (isRareDeck)
                    fallbackRareDeck.Add(go);
            }
        }

    }
}
