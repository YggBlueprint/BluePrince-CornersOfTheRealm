using System;
using System.Collections.Generic;
using System.Reflection;
using BluePrinceExpansion.World;
using BluePrinceFramework.Assets;
using BluePrinceFramework.Interaction;
using BluePrinceFramework.Rooms;
using BluePrinceFramework.Scene;
using BluePrinceFramework.UI;
using BluePrinceRooms;
using Il2Cpp;
using Il2CppBluePrince.Inputs;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppTMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.Powers
{
    /// <summary>
    /// Architect's Carbon Paper (Priority 43) — Exact vanilla "The Axe" parallel from Rainy Day Curios.
    ///
    /// - Purchasable once per day in Rainy Day Curios (30 Gold), with a quiet 3x lifetime limit per save slot.
    /// - Carried in the Blueprint Inventory (`inv_carbon_paper.png` + `giftshop_carbon_paper.png` inspect art).
    /// - While holding it, opening any eligible room inside the native Room Directory (`/UI OVERLAY CAM/ROOM INFO/Info Window`)
    ///   displays the floating Carbon Paper folder in the exact lower-right slot used by vanilla `THE AXE - hover/The Axe`
    ///   (shifting neatly left if the player holds both The Axe and Carbon Paper simultaneously) and clones vanilla
    ///   `THE AXE - hover/axe yes / no` (`FRAME TEMPLATE` + `Do you accept` + `2 Button Spread` YES/NO) verbatim on click.
    /// - Confirming `YES` permanently records the room in `ExpansionSaveState.Current.CarbonPaperCopiedRooms`,
    ///   immediately injects +1 duplicate copy into its canonical PLAN PICKER lists for today, consumes today's sheet,
    ///   and re-injects all permanently copied rooms at every future dawn.
    /// - Explicitly blocks fixed landmarks, Outer Rooms, exterior/key-gated unique rooms, single-global-state rooms,
    ///   permanent-unlock shops, and any locked/undiscovered floorplans.
    /// </summary>
    public sealed class ArchitectsCarbonPaper : IExpansionModule
    {
        public string Name => "Architect's Carbon Paper";
        public int Priority => 43;

        public const int MaxLifetimeUses = 3;
        private const string ItemId = "ArchitectsCarbonPaper";
        private const string IconResource = "BluePrinceExpansion.InventoryIcons.inv_carbon_paper.png";
        private const string ArtResource = "BluePrinceExpansion.Props.giftshop_carbon_paper.png";
        private const string HoverCursorKey = "ArchitectsCarbonPaper.DirectoryHover";

        // Canonical local poses inside `/UI OVERLAY CAM/ROOM INFO/Info Window` matching `THE AXE - hover/The Axe`
        private static readonly Vector3 HoverRestPosSolo = new Vector3(9.65f, -3.55f, 12.00f);
        private static readonly Vector3 HoverLiftPosSolo = new Vector3(8.95f, -2.85f, 11.40f);
        private static readonly Vector3 HoverRestPosWithAxe = new Vector3(6.25f, -3.55f, 12.00f);
        private static readonly Vector3 HoverLiftPosWithAxe = new Vector3(5.75f, -2.85f, 11.40f);
        private static readonly Vector3 HoverRestScale = new Vector3(3.15f, 3.15f, 1f);
        private static readonly Vector3 HoverLiftScale = new Vector3(3.80f, 3.80f, 1f);
        private static readonly Quaternion HoverRestRot = Quaternion.Euler(0f, 0f, -4f);
        private static readonly Quaternion HoverLiftRot = Quaternion.Euler(0f, 0f, 1.5f);

        // Exact canonical level2 transform of `/UI OVERLAY CAM/ROOM INFO/Info Window/THE AXE - hover/axe yes / no`
        private static readonly Vector3 YesNoCanonicalPos = new Vector3(2.9510415f, -0.3000000f, -0.5513921f);
        private static readonly Vector3 YesNoCanonicalScale = new Vector3(1.4731f, 1.4731f, 1.4731f);
        private static readonly Color ButtonHoverTint = new Color(0.56f, 0.80f, 1.0f, 1f);

        // Canonical 30 Manor positional decks under `/__SYSTEM/THE DRAFT/PLAN PICKER`
        // (excludes LIBRARY LIST*, OUTER ROOMS, and metadata lists so positional/tier constraints stay 100% authentic!)
        private static readonly string[] PositionalManorDecks =
        {
            "CENTER - Tier 1",
            "CENTER - Tier 1 G",
            "CENTER - Tier 2",
            "CENTER - Tier 2 G",
            "CENTER - Tier 3",
            "CENTER - Tier 3 G",
            "FRONT - Tier 1",
            "FRONT - Tier 1 G",
            "FRONTBACK - RARE",
            "FRONTBACK G - RARE",
            "CORNER - Tier 1",
            "CORNER - Tier 1 G",
            "CORNER - RARE",
            "CORNER - RARE G",
            "NORTH PIERCE",
            "NORTH PIERCE G",
            "SOUTH PIERCE",
            "EDGECREEP WEST",
            "EDGECREEP EAST",
            "EDGECREEP - RARE",
            "EDGECREEP - RARE G",
            "EDGE ADVANCE WESTWING - G",
            "EDGE ADVANCE EASTWING - G",
            "EDGE RETREAT WESTWING -  G",
            "EDGE RETREAT EASTTWING -  G",
            "EDGEPIERCE WEST",
            "EDGEPIERCE EAST",
            "EDGEPIERCE G",
            "EDGEPIERCE - RARE",
            "EDGEPIERCE - RARE G"
        };

        // Nonsensical, fixed, Outer, key-gated, exterior-portal, single-global-state, or permanent-unlock rooms
        private static readonly HashSet<string> ExcludedRoomNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // Fixed structural Manor landmarks
            "THE FOUNDATION", "FOUNDATION", "ENTRANCE HALL", "ANTECHAMBER", "ROOM 46",
            // All 8 Outer Rooms
            "TOOLSHED", "BOMB SHELTER", "SHELTER", "SCHOOLHOUSE", "SHRINE",
            "ROOT CELLAR", "HOVEL", "TRADING POST", "TOMB",
            // Exterior-portal, key-gated, or unique puzzle rooms
            "GARAGE", "SECRET GARDEN", "ROOM 8", "THRONE ROOM", "THRONE OF THE BLUE PRINCE",
            "CHAMBER OF MIRRORS", "CLOSED EXHIBIT", "MECHANARIUM", "INTERROGATION ROOM",
            // Single-global-state or permanent-unlock rooms
            "COAT CHECK", "PUMP ROOM", "UTILITY CLOSET", "SECURITY", "LABORATORY",
            "GIFT SHOP", "BOOKSHOP", "THE ARMORY", "ARMORY"
        };

        private static ArchitectsCarbonPaper _instance;
        private static Texture2D _cachedArtTex;
        private static Mesh _cachedQuadMesh;
        private static Material _cachedHoverMat;
        private Il2CppStructArray<RaycastHit> _rayHits;

        private bool _holdingToday;
        private bool _dawnCopiesApplied;
        private float _nextDawnRetryAt;

        // Cached native Room Info Window references (never queried via GameObject.Find every frame)
        private Camera _uiOverlayCam;
        private GameObject _roomInfoWindowGo;
        private TMP_Text _roomInfoHeadlineTmp;
        private GameObject _vanillaAxePropGo;
        private GameObject _vanillaAxeYesNoGo;
        private float _nextRoomInfoLookupAt;

        // Native 3D hover prop inside `/UI OVERLAY CAM/ROOM INFO/Info Window` (matches `THE AXE - hover/The Axe`)
        private GameObject _hoverPropGo;
        private Transform _hoverPropTf;
        private ControllerSelectable _hoverPropSelectable;
        private ControllerSelector _roomInfoSelector;
        private bool _roomInfoSelectorSearched;
        private bool _propHovered;
        private float _hoverLerp;
        private bool _yesNoUsingControllerFocus;

        // Cloned native `/UI OVERLAY CAM/ROOM INFO/Info Window/THE AXE - hover/axe yes / no` confirmation rig
        private GameObject _yesNoCloneGo;
        private TMP_Text _yesNoPromptTmp;
        private Transform _yesBtnTf;
        private Transform _noBtnTf;
        private TMP_Text _yesLabelTmp;
        private TMP_Text _noLabelTmp;
        private Color _yesBaseColor = Color.white;
        private Color _noBaseColor = Color.white;
        private Vector3 _yesBaseScale = Vector3.one;
        private Vector3 _noBaseScale = Vector3.one;
        private int _hoveredYesNoBtn; // 0 = none, 1 = YES, 2 = NO

        private GameObject _activeEligibleEngine;
        private string _activeEligibleRoomName = "";
        private string _confirmRoomName = "";
        private GameObject _confirmEngine;
        private bool _confirmOpen;
        private int _openedConfirmFrame = -1;
        private bool _cursorHoverClaimed;

        public static int LifetimeUsesSpent => ExpansionSaveState.Current.CarbonPaperCopiedRooms?.Count ?? 0;
        public static int RemainingLifetimeUses => Math.Max(0, MaxLifetimeUses - LifetimeUsesSpent);
        public static bool IsHoldingToday => _instance != null && _instance._holdingToday;

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
            WorldInteractionService.Instance.AddInteractionBlocker(() =>
                _roomInfoWindowGo != null && _roomInfoWindowGo.activeInHierarchy);
#if DEBUG
            CustomInventoryIconRegistry.RegisterDebugCatalogSync(() => _instance?.SyncInventoryIcon());
#endif
        }

        public void OnNewDay(int dayNumber)
        {
            _instance = this;
            _holdingToday = false;
            _dawnCopiesApplied = false;
            _nextDawnRetryAt = Time.unscaledTime + 0.90f;
            _uiOverlayCam = null;
            _roomInfoWindowGo = null;
            _roomInfoHeadlineTmp = null;
            _vanillaAxePropGo = null;
            _vanillaAxeYesNoGo = null;
            _nextRoomInfoLookupAt = 0f;
            _activeEligibleEngine = null;
            _activeEligibleRoomName = "";
            _confirmRoomName = "";
            _confirmEngine = null;
            _confirmOpen = false;
            _hoveredYesNoBtn = 0;
            _propHovered = false;
            _hoverLerp = 0f;
            SetHoverCursor(false);
            DestroyDirectoryUi();
            SyncInventoryIcon();
        }

        public static bool GrantForToday()
        {
            if (_instance == null) return false;
            if (RemainingLifetimeUses <= 0 || _instance._holdingToday) return false;

            _instance._holdingToday = true;
            _instance.SyncInventoryIcon();
            ExpansionCore.DebugInfo($"[ArchitectsCarbonPaper] Granted for today ({RemainingLifetimeUses}/{MaxLifetimeUses} lifetime uses remaining).");
            return true;
        }

        internal static void CaptureQuickSave(QuickSave.PowersQuickSaveData dst)
        {
            if (dst == null || _instance == null) return;
            dst.CarbonPaperHoldingToday = _instance._holdingToday;
            dst.CarbonPaperDawnCopiesApplied = _instance._dawnCopiesApplied;
        }

        internal static void RestoreQuickSave(QuickSave.PowersQuickSaveData src)
        {
            if (src == null || _instance == null) return;
            _instance._holdingToday = src.CarbonPaperHoldingToday;
            // QuickSave's SystemStateManager already restored PLAN PICKER (which includes dawn's
            // permanent Carbon Paper copies if applied prior to QuickSave) — never double-inject!
            _instance._dawnCopiesApplied = src.CarbonPaperDawnCopiesApplied;
            _instance._confirmOpen = false;
            _instance.HideAllDirectoryUi();
            _instance.SyncInventoryIcon();
        }

#if DEBUG
        /// <summary>Debug inspector: makes sure the item exists in the custom inventory registry (ownership unchanged).</summary>
        public static void DebugEnsureInventoryRegistered() => _instance?.SyncInventoryIcon();
#endif

        private void SyncInventoryIcon()
        {
            int rem = RemainingLifetimeUses;
            CustomInventoryIconRegistry.SetItemOwned(
                ItemId,
                _holdingToday && rem > 0,
                "Architect's Carbon Paper",
                "DRAFTING TRANSFER SHEET",
                "Blueprint transfer sheets from Reddington's old stationer. Used in the Room Directory to permanently add a copy of one floorplan to your draft pool.",
                IconResource,
                new Color(0.24f, 0.56f, 0.92f, 1f),
                footer: "",
                inspectArtResourceName: ArtResource);
        }

        public void OnUpdate()
        {
            if (GridManager.Instance == null) return;
            if (BluePrinceFramework.Persistence.QuickSaveRuntimeGate.IsQuickLoadActive) return;

            // 1. One-shot dawn injection of all previously permanently copied rooms
            if (!_dawnCopiesApplied && Time.unscaledTime >= _nextDawnRetryAt)
            {
                _nextDawnRetryAt = Time.unscaledTime + 0.85f;
                TryApplyDawnPermanentCopies();
            }

            // 2. Fast O(1) gate: zero Room Info work unless player is actively holding Carbon Paper today!
            if (!_holdingToday || RemainingLifetimeUses <= 0)
            {
                HideAllDirectoryUi();
                return;
            }

            TickRoomDirectoryUi();
        }

        private void TryApplyDawnPermanentCopies()
        {
            var saved = ExpansionSaveState.Current.CarbonPaperCopiedRooms;
            if (saved == null || saved.Count == 0)
            {
                _dawnCopiesApplied = true;
                return;
            }

            var planPicker = GameSceneCache.GetPlanPicker();
            var enginesRoot = GameSceneCache.GetRoomEngines();
            if (planPicker == null || enginesRoot == null) return;

            // Verify PLAN PICKER has populated its primary list before duplicating
            var checkProxy = DraftPoolService.GetPickerListProxy("CENTER - Tier 1");
            if (checkProxy == null || checkProxy.arrayList == null || checkProxy.arrayList.Count == 0)
                return;

            int totalInjected = 0;
            for (int i = 0; i < saved.Count && i < MaxLifetimeUses; i++)
            {
                string roomName = saved[i];
                if (string.IsNullOrWhiteSpace(roomName)) continue;
                var engine = DraftPoolService.FindRoomEngine(roomName);
                if (engine == null) continue;

                int listsAdded = InjectOnePermanentCopyIntoCanonicalLists(engine);
                if (listsAdded > 0)
                    totalInjected++;
            }

            _dawnCopiesApplied = true;
            ExpansionCore.DebugInfo($"[ArchitectsCarbonPaper] Applied {totalInjected}/{saved.Count} permanent Carbon Paper floorplan copy(ies) at dawn.");
        }

        /// <summary>
        /// Duplicates <paramref name="engine"/> once inside every canonical Manor positional deck where it
        /// already resides (preserving edge/corner/tier/gem-cost constraints). If the room was already
        /// drafted earlier today (so 0 copies remain in positional decks), falls back to adding 1 copy
        /// to standard free/gem lists for the remainder of today (tomorrow's dawn will use its canonical decks).
        /// </summary>
        private static int InjectOnePermanentCopyIntoCanonicalLists(GameObject engine)
        {
            if (engine == null) return 0;
            DraftPoolService.EnsureRoomEligibleForDraft(engine);

            var planPicker = GameSceneCache.GetPlanPicker();
            if (planPicker == null) return 0;

            Transform pickerTf = planPicker.transform;
            int updatedLists = 0;

            for (int i = 0; i < PositionalManorDecks.Length; i++)
            {
                var listTf = pickerTf.Find(PositionalManorDecks[i]);
                var px = listTf != null ? listTf.GetComponent<PlayMakerArrayListProxy>() : null;
                var al = px != null ? px.arrayList : null;
                if (al == null) continue;

                bool found = false;
                for (int k = 0; k < al.Count; k++)
                {
                    var item = al[k];
                    if (item == null) continue;
                    var go = item.TryCast<GameObject>();
                    if (go != null && go == engine)
                    {
                        found = true;
                        break;
                    }
                }

                if (found)
                {
                    al.Add(engine);
                    updatedLists++;
                }
            }

            if (updatedLists > 0)
                return updatedLists;

            // Mid-day fallback if the player already drafted this room's sole copy earlier today:
            int gemCost = ReadEngineGemCost(engine);
            var fallbackLists = gemCost > 0 ? DraftPoolService.StandardGemDraftLists : DraftPoolService.StandardFreeDraftLists;
            return DraftPoolService.AddRoomCopies(engine, copies: 1, targetLists: fallbackLists, allowDuplicates: true);
        }

        private static int ReadEngineGemCost(GameObject engine)
        {
            if (engine == null) return 0;
            var fsms = engine.GetComponents<PlayMakerFSM>();
            for (int i = 0; i < fsms.Length; i++)
            {
                var v = fsms[i]?.FsmVariables?.FindFsmInt("Cost")
                     ?? fsms[i]?.FsmVariables?.FindFsmInt("Gem Cost");
                if (v != null) return Math.Max(0, v.Value);
            }
            return 0;
        }

        /// <summary>
        /// Checks whether a room inspected in the Room Directory is eligible for Architect's Carbon Paper.
        /// Rejects fixed landmarks, Outer Rooms, Garage, Secret Garden, unique/global-state rooms, and
        /// any floorplan not yet unlocked in this save slot.
        /// </summary>
        public static bool IsRoomEligibleForCarbonPaper(string rawRoomName, out GameObject resolvedEngine, out string canonicalName)
        {
            resolvedEngine = null;
            canonicalName = "";
            if (string.IsNullOrWhiteSpace(rawRoomName)) return false;

            string clean = NormalizeHeadlineRoomName(rawRoomName);
            if (clean.Length == 0) return false;
            if (ExcludedRoomNames.Contains(clean)) return false;

            var engine = DraftPoolService.FindRoomEngine(clean);
            if (engine == null) return false;

            string engName = engine.name?.Trim() ?? clean;
            if (ExcludedRoomNames.Contains(engName)) return false;

            // Verify this room is actually unlocked / in the Manor draft pool (or already drafted today)
            if (!IsRoomUnlockedInManor(engine, engName))
                return false;

            resolvedEngine = engine;
            canonicalName = engName;
            return true;
        }

        private static string NormalizeHeadlineRoomName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            // Strip any TMP rich tags if present
            string s = raw.Trim();
            while (true)
            {
                int lt = s.IndexOf('<');
                if (lt < 0) break;
                int gt = s.IndexOf('>', lt);
                if (gt < 0) break;
                s = s.Remove(lt, gt - lt + 1);
            }
            s = s.Replace("\n", " ").Replace("\r", " ").Trim();
            while (s.Contains("  ")) s = s.Replace("  ", " ");
            return s.ToUpperInvariant();
        }

        private static bool IsRoomUnlockedInManor(GameObject engine, string engName)
        {
            // 1. Present in any of the 30 canonical Manor positional decks?
            var planPicker = GameSceneCache.GetPlanPicker();
            if (planPicker != null)
            {
                Transform pickerTf = planPicker.transform;
                for (int i = 0; i < PositionalManorDecks.Length; i++)
                {
                    var listTf = pickerTf.Find(PositionalManorDecks[i]);
                    var px = listTf != null ? listTf.GetComponent<PlayMakerArrayListProxy>() : null;
                    var al = px != null ? px.arrayList : null;
                    if (al == null) continue;
                    for (int k = 0; k < al.Count; k++)
                    {
                        var go = al[k]?.TryCast<GameObject>();
                        if (go != null && go == engine) return true;
                    }
                }
            }

            // 2. Or already drafted inside `/__SYSTEM/Room Spawn Pools` today?
            var pool = ExpansionSceneCache.GetRoomSpawnPools();
            if (pool != null)
            {
                Transform ptf = pool.transform;
                for (int i = 0; i < ptf.childCount; i++)
                {
                    var ch = ptf.GetChild(i);
                    if (ch == null) continue;
                    string n = ch.name ?? "";
                    if (n.StartsWith(engName, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }

            return false;
        }

        // --------------------------------------------------------------------
        // Native Room Directory (`ROOM INFO / Info Window`) Integration
        // Matches vanilla `THE AXE - hover/The Axe` + cloned `THE AXE - hover/axe yes / no`
        // --------------------------------------------------------------------

        private void TickRoomDirectoryUi()
        {
            if (_roomInfoWindowGo == null || _uiOverlayCam == null)
            {
                if (Time.unscaledTime < _nextRoomInfoLookupAt) return;
                _nextRoomInfoLookupAt = Time.unscaledTime + 1.5f;

                var uiCamGo = GameObject.Find("/UI OVERLAY CAM");
                if (uiCamGo != null)
                    _uiOverlayCam = uiCamGo.GetComponent<Camera>();

                var infoGo = GameObject.Find("/UI OVERLAY CAM/ROOM INFO/Info Window");
                if (infoGo == null) return;
                _roomInfoWindowGo = infoGo;

                var hlTf = infoGo.transform.Find("HEADLINE");
                _roomInfoHeadlineTmp = hlTf != null ? hlTf.GetComponent<TMP_Text>() : null;

                var axeHoverTf = infoGo.transform.Find("THE AXE - hover");
                if (axeHoverTf != null)
                {
                    var axePropTf = FindDirectChildByName(axeHoverTf, "The Axe");
                    var axeYnTf = FindDirectChildByName(axeHoverTf, "axe yes / no");
                    _vanillaAxePropGo = axePropTf != null ? axePropTf.gameObject : null;
                    _vanillaAxeYesNoGo = axeYnTf != null ? axeYnTf.gameObject : null;
                }
            }

            bool infoVisible = _roomInfoWindowGo != null && _roomInfoWindowGo.activeInHierarchy;
            if (!infoVisible || NativeBlueprintUi.HasActiveModal)
            {
                HideAllDirectoryUi();
                return;
            }

            // Never collide with vanilla `THE AXE - hover/axe yes / no` if the player opened The Axe confirmation
            if (_vanillaAxeYesNoGo != null && _vanillaAxeYesNoGo.activeInHierarchy)
            {
                HideAllDirectoryUi();
                return;
            }

            string headline = _roomInfoHeadlineTmp != null ? _roomInfoHeadlineTmp.text : "";
            bool eligible = IsRoomEligibleForCarbonPaper(headline, out var engine, out var canonicalName);
            if (!eligible)
            {
                HideAllDirectoryUi();
                return;
            }

            // If player switched to a different room while our YES/NO frame was open, dismiss cleanly
            if (_confirmOpen && !string.Equals(_confirmRoomName, canonicalName, StringComparison.OrdinalIgnoreCase))
            {
                CloseConfirmDialog();
            }

            _activeEligibleEngine = engine;
            _activeEligibleRoomName = canonicalName;

            if (_confirmOpen)
            {
                TickNativeYesNoDialog();
            }
            else
            {
                TickNativeHoverProp(engine, canonicalName);
            }
        }

        private void TickNativeHoverProp(GameObject engine, string canonicalName)
        {
            if (_yesNoCloneGo != null && _yesNoCloneGo.activeSelf)
                _yesNoCloneGo.SetActive(false);

            EnsureHoverPropBuilt();
            if (_hoverPropGo == null || _hoverPropTf == null) return;

            if (!_hoverPropGo.activeSelf)
            {
                _hoverPropGo.SetActive(true);
                _propHovered = false;
                _hoverLerp = 0f;
                ApplyHoverPropPose(0f);
            }

            if (!_roomInfoSelectorSearched && _roomInfoWindowGo != null)
            {
                _roomInfoSelectorSearched = true;
                _roomInfoSelector = _roomInfoWindowGo.GetComponentInParent<ControllerSelector>()
                                 ?? _roomInfoWindowGo.GetComponentInChildren<ControllerSelector>(true);
                if (_roomInfoSelector == null && ControllerSelector.HasActive())
                {
                    var activeSel = ControllerSelector.CurrentActive;
                    if (activeSel != null && activeSel.gameObject != null &&
                        !string.Equals(activeSel.gameObject.name, ControllerFocusBlocker.BlockerObjectName, StringComparison.Ordinal))
                        _roomInfoSelector = activeSel;
                }
            }
            if (_hoverPropSelectable == null && _roomInfoSelector != null)
                _hoverPropSelectable = BlueprintSelectorBridge.EnsureRegisteredOnSelector(_roomInfoSelector, _hoverPropGo, new Vector3(1.2f, 1.2f, 0.25f));
            BlueprintSelectorBridge.SetSelectableEnabled(_hoverPropSelectable, true);

            bool selFocused = BlueprintSelectorBridge.IsSelectedOnActiveSelector(_hoverPropSelectable);
            bool hitProp = RaycastHoverProp() || selFocused;
            if (hitProp != _propHovered)
            {
                _propHovered = hitProp;
                SetHoverCursor(hitProp);
            }

            float targetLerp = _propHovered ? 1f : 0f;
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            _hoverLerp = Mathf.MoveTowards(_hoverLerp, targetLerp, dt * 7.5f);
            ApplyHoverPropPose(_hoverLerp);

            bool clickedProp = (hitProp && Input.GetMouseButtonDown(0))
                || (selFocused && ExpansionInputService.IsUiConfirmDown())
                || (ExpansionInputService.IsControllerActive() && ExpansionInputService.IsUseItemDown());
            if (clickedProp && Time.frameCount != _openedConfirmFrame)
            {
                OpenNativeYesNoDialog(engine, canonicalName);
            }
        }

        private void ApplyHoverPropPose(float t)
        {
            if (_hoverPropTf == null) return;
            bool axeVisible = _vanillaAxePropGo != null && _vanillaAxePropGo.activeInHierarchy;
            Vector3 restPos = axeVisible ? HoverRestPosWithAxe : HoverRestPosSolo;
            Vector3 liftPos = axeVisible ? HoverLiftPosWithAxe : HoverLiftPosSolo;
            float smooth = t * t * (3f - 2f * t);
            _hoverPropTf.localPosition = Vector3.Lerp(restPos, liftPos, smooth);
            _hoverPropTf.localScale = Vector3.Lerp(HoverRestScale, HoverLiftScale, smooth);
            _hoverPropTf.localRotation = Quaternion.Slerp(HoverRestRot, HoverLiftRot, smooth);
            if (_cachedHoverMat != null && _cachedHoverMat.HasProperty("_Color"))
            {
                _cachedHoverMat.SetColor("_Color", Color.Lerp(new Color(0.84f, 0.87f, 0.92f, 1f), Color.white, smooth));
            }
        }

        private void TickNativeYesNoDialog()
        {
            if (_yesNoCloneGo == null || !_yesNoCloneGo.activeInHierarchy)
            {
                CloseConfirmDialog();
                return;
            }

            if (_hoverPropGo != null && _hoverPropGo.activeSelf)
                _hoverPropGo.SetActive(false);

            // Ignore input on the exact frame the dialog opened so the opening click never leaks into YES/NO
            if (Time.frameCount == _openedConfirmFrame)
                return;

            // Escape, Right-Click, or Controller B/Circle cleanly cancels back to the Room Info view (same as clicking NO)
            if (ExpansionInputService.IsUiCancelDown())
            {
                NativeItemFoundShowcase.PlaySoftClickSound();
                CloseConfirmDialog();
                return;
            }

            if (ExpansionInputService.DidMouseMoveThisFrame())
                _yesNoUsingControllerFocus = false;

            Vector2Int nav = ExpansionInputService.GetNavigationPulse(includeKeyboardArrows: true);
            if (nav.x != 0 || nav.y != 0)
            {
                _yesNoUsingControllerFocus = true;
                int nextBtn = _hoveredYesNoBtn == 1 ? 2 : 1;
                if (nav.x < 0) nextBtn = 1;
                else if (nav.x > 0) nextBtn = 2;
                if (nextBtn != _hoveredYesNoBtn)
                {
                    _hoveredYesNoBtn = nextBtn;
                    ApplyYesNoButtonVisuals(nextBtn);
                    NativeItemFoundShowcase.PlaySoftClickSound();
                }
            }

            int hitBtn = _yesNoUsingControllerFocus ? _hoveredYesNoBtn : RaycastYesNoButtons();
            if (!_yesNoUsingControllerFocus && hitBtn != _hoveredYesNoBtn)
            {
                _hoveredYesNoBtn = hitBtn;
                ApplyYesNoButtonVisuals(hitBtn);
                SetHoverCursor(hitBtn != 0);
            }

            bool confirmed = (hitBtn != 0 && Input.GetMouseButtonDown(0))
                || (_hoveredYesNoBtn != 0 && ExpansionInputService.IsUiConfirmOrKeyboardEnterDown());
            if (confirmed)
            {
                int chosen = _hoveredYesNoBtn != 0 ? _hoveredYesNoBtn : hitBtn;
                if (chosen == 1)
                {
                    var targetEngine = _confirmEngine;
                    string targetName = _confirmRoomName;
                    CloseConfirmDialog();
                    ExecuteCarbonCopy(targetEngine, targetName);
                }
                else
                {
                    NativeItemFoundShowcase.PlaySoftClickSound();
                    CloseConfirmDialog();
                }
            }
        }

        private bool RaycastHoverProp()
        {
            if (_uiOverlayCam == null || _hoverPropTf == null) return false;
            if (_rayHits == null)
                _rayHits = new Il2CppStructArray<RaycastHit>(16);
            Ray ray = _uiOverlayCam.ScreenPointToRay(Input.mousePosition);
            int count = Physics.RaycastNonAlloc(ray, _rayHits, 40f, ~0, QueryTriggerInteraction.Collide);
            for (int i = 0; i < count; i++)
            {
                var t = _rayHits[i].transform;
                if (t != null && (t == _hoverPropTf || t.IsChildOf(_hoverPropTf)))
                    return true;
            }
            return false;
        }

        private int RaycastYesNoButtons()
        {
            if (_uiOverlayCam == null) return 0;
            if (_rayHits == null)
                _rayHits = new Il2CppStructArray<RaycastHit>(16);
            Ray ray = _uiOverlayCam.ScreenPointToRay(Input.mousePosition);
            int count = Physics.RaycastNonAlloc(ray, _rayHits, 40f, ~0, QueryTriggerInteraction.Collide);
            for (int i = 0; i < count; i++)
            {
                var t = _rayHits[i].transform;
                if (t == null) continue;
                if (_yesBtnTf != null && (t == _yesBtnTf || t.IsChildOf(_yesBtnTf)))
                    return 1;
                if (_noBtnTf != null && (t == _noBtnTf || t.IsChildOf(_noBtnTf)))
                    return 2;
            }
            return 0;
        }

        private void EnsureHoverPropBuilt()
        {
            if (_hoverPropGo != null || _roomInfoWindowGo == null) return;

            var artTex = GetCarbonPaperArt();
            if (artTex == null) return;

            if (_cachedQuadMesh == null)
            {
                _cachedQuadMesh = new Mesh { name = "CotR_CarbonPaperHoverQuad" };
                _cachedQuadMesh.hideFlags = HideFlags.DontUnloadUnusedAsset;
                _cachedQuadMesh.vertices = new[]
                {
                    new Vector3(-0.5f, -0.5f, 0f),
                    new Vector3( 0.5f, -0.5f, 0f),
                    new Vector3( 0.5f,  0.5f, 0f),
                    new Vector3(-0.5f,  0.5f, 0f)
                };
                _cachedQuadMesh.uv = new[]
                {
                    new Vector2(0f, 0f),
                    new Vector2(1f, 0f),
                    new Vector2(1f, 1f),
                    new Vector2(0f, 1f)
                };
                _cachedQuadMesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
                _cachedQuadMesh.RecalculateNormals();
                _cachedQuadMesh.RecalculateBounds();
            }

            if (_cachedHoverMat == null)
            {
                Shader sh = Shader.Find("Sprites/Default")
                         ?? Shader.Find("Unlit/Transparent")
                         ?? Shader.Find("UI/Default");
                if (sh == null) return;
                _cachedHoverMat = new Material(sh)
                {
                    name = "CotR_CarbonPaperHoverMat",
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                _cachedHoverMat.mainTexture = artTex;
                if (_cachedHoverMat.HasProperty("_MainTex")) _cachedHoverMat.SetTexture("_MainTex", artTex);
                if (_cachedHoverMat.HasProperty("_Color")) _cachedHoverMat.SetColor("_Color", Color.white);
            }

            var go = new GameObject("CotR_CarbonPaperHover");
            go.layer = 10;
            go.transform.SetParent(_roomInfoWindowGo.transform, false);
            go.transform.localPosition = HoverRestPosSolo;
            go.transform.localRotation = HoverRestRot;
            go.transform.localScale = HoverRestScale;

            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = _cachedQuadMesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = _cachedHoverMat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;

            var col = go.AddComponent<BoxCollider>();
            col.center = Vector3.zero;
            col.size = new Vector3(0.86f, 0.86f, 0.10f);

            go.SetActive(false);
            _hoverPropGo = go;
            _hoverPropTf = go.transform;
        }

        private bool EnsureYesNoCloneBuilt()
        {
            if (_yesNoCloneGo != null) return true;
            if (_roomInfoWindowGo == null) return false;

            Transform templateTf = _vanillaAxeYesNoGo != null ? _vanillaAxeYesNoGo.transform : null;
            if (templateTf == null)
            {
                var axeHoverTf = _roomInfoWindowGo.transform.Find("THE AXE - hover");
                templateTf = FindDirectChildByName(axeHoverTf, "axe yes / no");
            }
            if (templateTf == null)
            {
                ExpansionCore.Log.Warning("[ArchitectsCarbonPaper] Could not locate vanilla 'THE AXE - hover/axe yes / no' template.");
                return false;
            }

            var clone = Object.Instantiate(templateTf.gameObject, _roomInfoWindowGo.transform, false);
            clone.name = "CotR_CarbonPaperYesNo";
            clone.SetActive(false);

            // Force exact canonical level2 transform from vanilla `axe yes / no`
            clone.transform.localPosition = YesNoCanonicalPos;
            clone.transform.localRotation = Quaternion.identity;
            clone.transform.localScale = YesNoCanonicalScale;

            // Strip ALL vanilla PlayMakerFSMs so vanilla Axe actions (`The Axe Uses`, `COST Slash`, etc.) can NEVER fire!
            var fsms = clone.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++)
            {
                if (fsms[i] != null)
                    Object.Destroy(fsms[i]);
            }

            // Strip any vanilla ControllerSelectable or Input helper components that might route clicks to vanilla Axe
            var mbs = clone.GetComponentsInChildren<MonoBehaviour>(true);
            for (int i = 0; i < mbs.Length; i++)
            {
                var mb = mbs[i];
                if (mb == null) continue;
                if (mb.TryCast<TMP_Text>() != null || mb.TryCast<TMP_SubMesh>() != null) continue;
                string typeName = mb.GetIl2CppType()?.Name ?? "";
                if (typeName.IndexOf("TMP", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                mb.enabled = false;
            }

            var promptTf = clone.transform.Find("Do you accept");
            if (promptTf != null)
            {
                _yesNoPromptTmp = promptTf.GetComponent<TMP_Text>();
                if (_yesNoPromptTmp != null)
                {
                    _yesNoPromptTmp.text = "Would you like to permanently <color=#9ED2FF>COPY</color> this\nfloorplan to your draft pool?";
                    _yesNoPromptTmp.ForceMeshUpdate(true, true);
                }
            }

            var spreadTf = clone.transform.Find("2 Button Spread");
            if (spreadTf != null)
            {
                _yesBtnTf = spreadTf.Find("USE BUTTON");
                _noBtnTf = spreadTf.Find("NO BUTTON");
                if (_yesBtnTf != null) _yesBaseScale = _yesBtnTf.localScale;
                if (_noBtnTf != null) _noBaseScale = _noBtnTf.localScale;

                var yesLbl = spreadTf.Find("yeS");
                var noLbl = spreadTf.Find("NO");
                if (yesLbl != null)
                {
                    _yesLabelTmp = yesLbl.GetComponent<TMP_Text>();
                    if (_yesLabelTmp != null) _yesBaseColor = _yesLabelTmp.color;
                }
                if (noLbl != null)
                {
                    _noLabelTmp = noLbl.GetComponent<TMP_Text>();
                    if (_noLabelTmp != null) _noBaseColor = _noLabelTmp.color;
                }
            }

            EnsureChildrenVisible(clone.transform);
            _yesNoCloneGo = clone;
            return true;
        }

        private static Transform FindDirectChildByName(Transform parent, string exactName)
        {
            if (parent == null || string.IsNullOrEmpty(exactName)) return null;
            int n = parent.childCount;
            for (int i = 0; i < n; i++)
            {
                var ch = parent.GetChild(i);
                if (ch != null && string.Equals(ch.name, exactName, StringComparison.OrdinalIgnoreCase))
                    return ch;
            }
            return null;
        }

        private static void EnsureChildrenVisible(Transform root)
        {
            if (root == null) return;
            for (int i = 0; i < root.childCount; i++)
            {
                var ch = root.GetChild(i);
                if (ch == null) continue;
                ch.gameObject.SetActive(true);
                var mr = ch.GetComponent<MeshRenderer>();
                if (mr != null && ch.GetComponent<TMP_SubMesh>() == null)
                    mr.enabled = true;
                EnsureChildrenVisible(ch);
            }
        }

        private void OpenNativeYesNoDialog(GameObject engine, string canonicalName)
        {
            if (engine == null || string.IsNullOrWhiteSpace(canonicalName)) return;
            if (!EnsureYesNoCloneBuilt() || _yesNoCloneGo == null) return;

            _confirmEngine = engine;
            _confirmRoomName = canonicalName;
            _confirmOpen = true;
            _openedConfirmFrame = Time.frameCount;
            _yesNoUsingControllerFocus = ExpansionInputService.IsControllerActive();
            _hoveredYesNoBtn = _yesNoUsingControllerFocus ? 1 : 0;
            _propHovered = false;
            SetHoverCursor(false);
            ControllerFocusBlocker.SetBlocked("ArchitectsCarbonPaper.Confirm", true);
            ExpansionInputService.ResetNavigationRepeat();
            BlueprintSelectorBridge.SetSelectableEnabled(_hoverPropSelectable, false);

            if (_hoverPropGo != null && _hoverPropGo.activeSelf)
                _hoverPropGo.SetActive(false);

            if (_yesNoPromptTmp != null)
            {
                _yesNoPromptTmp.text = "Would you like to permanently <color=#9ED2FF>COPY</color> this\nfloorplan to your draft pool?";
                _yesNoPromptTmp.ForceMeshUpdate(true, true);
            }

            ApplyYesNoButtonVisuals(_hoveredYesNoBtn);
            _yesNoCloneGo.SetActive(true);
            NativeItemFoundShowcase.PlaySoftClickSound();
        }

        private void CloseConfirmDialog()
        {
            _confirmOpen = false;
            _confirmEngine = null;
            _confirmRoomName = "";
            _hoveredYesNoBtn = 0;
            _yesNoUsingControllerFocus = false;
            ControllerFocusBlocker.SetBlocked("ArchitectsCarbonPaper.Confirm", false);
            ApplyYesNoButtonVisuals(0);
            SetHoverCursor(false);
            if (_yesNoCloneGo != null && _yesNoCloneGo.activeSelf)
                _yesNoCloneGo.SetActive(false);
        }

        private void HideAllDirectoryUi()
        {
            if (_confirmOpen)
                CloseConfirmDialog();
            else if (_yesNoCloneGo != null && _yesNoCloneGo.activeSelf)
                _yesNoCloneGo.SetActive(false);

            if (_hoverPropGo != null && _hoverPropGo.activeSelf)
                _hoverPropGo.SetActive(false);
            BlueprintSelectorBridge.SetSelectableEnabled(_hoverPropSelectable, false);

            _activeEligibleEngine = null;
            _activeEligibleRoomName = "";
            _propHovered = false;
            _hoverLerp = 0f;
            SetHoverCursor(false);
        }

        private void ApplyYesNoButtonVisuals(int hovered)
        {
            if (_yesLabelTmp != null)
                _yesLabelTmp.color = hovered == 1 ? ButtonHoverTint : _yesBaseColor;
            if (_noLabelTmp != null)
                _noLabelTmp.color = hovered == 2 ? ButtonHoverTint : _noBaseColor;

            if (_yesBtnTf != null)
                _yesBtnTf.localScale = hovered == 1 ? _yesBaseScale * 1.05f : _yesBaseScale;
            if (_noBtnTf != null)
                _noBtnTf.localScale = hovered == 2 ? _noBaseScale * 1.05f : _noBaseScale;
        }

        private void SetHoverCursor(bool hovering)
        {
            if (_cursorHoverClaimed == hovering) return;
            _cursorHoverClaimed = hovering;
            NativeBlueprintUi.SetBlueprintHoverCursor(HoverCursorKey, hovering);
        }

        private void DestroyDirectoryUi()
        {
            if (_hoverPropGo != null)
            {
                Object.Destroy(_hoverPropGo);
                _hoverPropGo = null;
            }
            if (_yesNoCloneGo != null)
            {
                Object.Destroy(_yesNoCloneGo);
                _yesNoCloneGo = null;
            }
            _hoverPropTf = null;
            _yesNoPromptTmp = null;
            _yesBtnTf = null;
            _noBtnTf = null;
            _yesLabelTmp = null;
            _noLabelTmp = null;
            _propHovered = false;
            _hoveredYesNoBtn = 0;
        }

        private bool ExecuteCarbonCopy(GameObject engine, string canonicalName)
        {
            if (!_holdingToday || RemainingLifetimeUses <= 0 || engine == null) return false;

            var list = ExpansionSaveState.Current.CarbonPaperCopiedRooms;
            if (list == null)
            {
                list = new List<string>();
                ExpansionSaveState.Current.CarbonPaperCopiedRooms = list;
            }
            if (list.Count >= MaxLifetimeUses) return false;

            list.Add(canonicalName);
            ExpansionSaveState.Save();

            int listsUpdated = InjectOnePermanentCopyIntoCanonicalLists(engine);

            _holdingToday = false;
            SyncInventoryIcon();
            HideAllDirectoryUi();

            ExpansionAudioService.PlayOneShot2D("Organic Paper Book Open 01 C", 0.72f, 1.0f, MixerBus.Gameplay);
            ExpansionAudioService.PlayOneShot2D("Realm_Dais_Solve_2", 0.45f, 1.06f, MixerBus.Gameplay);

            NativeBlueprintUi.ShowDraftPoolBanner(
                "YOU HAVE SUCCESSFULLY COPIED",
                canonicalName,
                "PERMANENTLY",
                "TO YOUR DRAFT POOL",
                holdSeconds: 2.8f);

            ExpansionCore.DebugInfo($"[ArchitectsCarbonPaper] Permanently copied '{canonicalName}' ({list.Count}/{MaxLifetimeUses} lifetime uses, injected across {listsUpdated} list(s)).");
            return true;
        }

        private static Texture2D GetCarbonPaperArt()
        {
            if (_cachedArtTex == null)
            {
                _cachedArtTex = EmbeddedAssetLoader.LoadTexture(
                    Assembly.GetExecutingAssembly(),
                    ArtResource,
                    mipChain: false,
                    FilterMode.Bilinear,
                    TextureWrapMode.Clamp);
            }
            return _cachedArtTex;
        }

        // --------------------------------------------------------------------
        // Debug / Live Verification Helpers
        // --------------------------------------------------------------------
#if DEBUG
        public static bool DebugOpenConfirmForCurrentRoom()
        {
            if (_instance == null || !_instance._holdingToday) return false;
            if (_instance._activeEligibleEngine == null || string.IsNullOrEmpty(_instance._activeEligibleRoomName)) return false;
            _instance.OpenNativeYesNoDialog(_instance._activeEligibleEngine, _instance._activeEligibleRoomName);
            return _instance._confirmOpen;
        }

        public static bool DebugCopyRoom(string roomName)
        {
            if (_instance == null || !_instance._holdingToday) return false;
            if (!IsRoomEligibleForCarbonPaper(roomName, out var engine, out var canonicalName)) return false;
            return _instance.ExecuteCarbonCopy(engine, canonicalName);
        }

        public static string DebugGetStatus()
        {
            var list = ExpansionSaveState.Current.CarbonPaperCopiedRooms;
            string copied = list != null && list.Count > 0 ? string.Join(",", list) : "none";
            return $"holdingToday={IsHoldingToday} uses={LifetimeUsesSpent}/{MaxLifetimeUses} copied=[{copied}] activeEligible='{(_instance != null ? _instance._activeEligibleRoomName : "")}' confirmOpen={(_instance != null && _instance._confirmOpen)}";
        }
#endif
    }
}
