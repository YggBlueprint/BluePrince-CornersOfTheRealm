using System;
using System.Reflection;
using BluePrinceFramework.Interaction;
using BluePrinceFramework.UI;
using Il2Cpp;
using Il2CppBluePrince.Inputs;
using Il2CppTMPro;
using UnityEngine;

namespace BluePrinceExpansion.Quests
{
    public sealed partial class MoonDaggerCrafting
    {
        // Canonical ALL-CAPS Workshop display names (matches vanilla dArchitect SDF style)
        private const string SouthWorkshopName = "SOUTH MOON SHARD";
        private const string NorthWorkshopName = "NORTH MOON SHARD";

        // Cached per-Workshop-room hierarchy references (resolved once per room instance; zero per-frame Find)
        private Transform _wsCachedRoomTf;
        private Transform _wsTableTf;
        private Camera _wsCamera;
        private GameObject _wsIconsTextGo;
        private PlayMakerFSM _wsIconsFsm;
        private PlayMakerArrayListProxy _wsItemsProxy;
        private Transform _wsItemSlotsTf;
        private GameObject _wsWrenchGo;
        private PlayMakerFSM _wsWrenchFsm;
        private PlayMakerFSM _wsActivateFsm;
        private TMP_Text _wsItem1Tmp;
        private TMP_Text _wsItem2Tmp;
        private Il2CppHutongGames.PlayMaker.FsmGameObject _wsTargetContraptionVar;
        private Il2CppHutongGames.PlayMaker.FsmGameObject _wsWrenchContraptionVar;
        private Il2CppHutongGames.PlayMaker.FsmString _wsItem1StrVar;
        private Transform[] _wsVanillaSlots;

        // Custom Workshop UI slot tiles + 3D workbench preview shards (per Workshop room instance)
        private GameObject _wsSouthSlotGo;
        private GameObject _wsNorthSlotGo;
        private BoxCollider _wsSouthSlotCol;
        private BoxCollider _wsNorthSlotCol;
        private MeshRenderer _wsSouthSlotMr;
        private MeshRenderer _wsNorthSlotMr;
        private GameObject _wsSouthSelectorGo;
        private GameObject _wsNorthSelectorGo;
        private ControllerSelector _wsNativeSelector;
        private ControllerSelectable _wsSouthSelectable;
        private ControllerSelectable _wsNorthSelectable;
        private Vector3 _wsSouthBaseScale = new Vector3(0.8186f, 0.8186f, 0.8186f);
        private Vector3 _wsNorthBaseScale = new Vector3(0.8186f, 0.8186f, 0.8186f);

        private GameObject _wsTableSouthProp;
        private GameObject _wsTableNorthProp;

        // Shared static icon assets (DontUnloadUnusedAsset, lazily built once)
        private static Mesh _wsIconQuadMesh;
        private static Material _wsSouthSlotMat;
        private static Material _wsNorthSlotMat;

        // Live Workshop session state
        private bool _wsSessionOpen;
        private bool _wsSlotsPlaced;
        private bool _wsSouthSelected;
        private bool _wsNorthSelected;
        private int _wsHoveredSlot; // 0 = none, 1 = South, 2 = North
        private int _wsSuppressHoverSlot; // prevents immediate re-hover after clicking to deselect
        private bool _wsMoonPairArmed;
        private bool _wsAssemblyClicked;
        private bool _wsAssemblyDone;
        private bool _wsNeedAdvanceActivateState6;

        // Material tints matching vanilla Workshop visual hierarchy (Item Slot 1 default is pure white [1,1,1,1])
        private static readonly Color WsColIdle = new Color(1.0f, 1.0f, 1.0f, 1.0f);
        private static readonly Color WsColHover = new Color(1.0f, 1.0f, 1.0f, 1.0f);
        private static readonly Color WsColSelected = new Color(0.62f, 0.90f, 1.0f, 1.0f);
        private static readonly Color WsColLockedOut = new Color(0.45f, 0.45f, 0.45f, 0.58f);

        private void ResetWorkshopUiState()
        {
            DestroyWorkshopSlotGo(ref _wsSouthSlotGo);
            DestroyWorkshopSlotGo(ref _wsNorthSlotGo);
            DestroyWorkshopSlotGo(ref _wsTableSouthProp);
            DestroyWorkshopSlotGo(ref _wsTableNorthProp);

            _wsCachedRoomTf = null;
            _wsTableTf = null;
            _wsCamera = null;
            _wsIconsTextGo = null;
            _wsIconsFsm = null;
            _wsItemsProxy = null;
            _wsItemSlotsTf = null;
            _wsWrenchGo = null;
            _wsWrenchFsm = null;
            _wsActivateFsm = null;
            _wsItem1Tmp = null;
            _wsItem2Tmp = null;
            _wsTargetContraptionVar = null;
            _wsWrenchContraptionVar = null;
            _wsItem1StrVar = null;
            _wsVanillaSlots = null;
            _wsSouthSlotCol = null;
            _wsNorthSlotCol = null;
            _wsSouthSlotMr = null;
            _wsNorthSlotMr = null;
            _wsSouthSelectorGo = null;
            _wsNorthSelectorGo = null;
            _wsNeedAdvanceActivateState6 = false;

            ClearWorkshopSessionFlags();
        }

        private void ClearWorkshopSessionFlags()
        {
            _wsSessionOpen = false;
            _wsSlotsPlaced = false;
            _wsSouthSelected = false;
            _wsNorthSelected = false;
            _wsHoveredSlot = 0;
            _wsSuppressHoverSlot = 0;
            _wsMoonPairArmed = false;
            _wsAssemblyClicked = false;
            _wsAssemblyDone = false;

            if (_wsSouthSlotGo != null && _wsSouthSlotGo.activeSelf) _wsSouthSlotGo.SetActive(false);
            if (_wsNorthSlotGo != null && _wsNorthSlotGo.activeSelf) _wsNorthSlotGo.SetActive(false);
            if (_wsTableSouthProp != null && _wsTableSouthProp.activeSelf) _wsTableSouthProp.SetActive(false);
            if (_wsTableNorthProp != null && _wsTableNorthProp.activeSelf) _wsTableNorthProp.SetActive(false);
        }

        private void UpdateWorkshopTableUi(GridManager gm)
        {
            // Ensure WorkShop Activate advances cleanly past State 6 -> State 7 -> State 2 after assembly close
            if (_wsNeedAdvanceActivateState6)
            {
                if (_wsActivateFsm == null)
                {
                    _wsNeedAdvanceActivateState6 = false;
                }
                else
                {
                    string actState = _wsActivateFsm.ActiveStateName ?? "";
                    if (string.Equals(actState, "State 6", StringComparison.Ordinal))
                    {
                        _wsActivateFsm.SendEvent("NEXT FRAME");
                    }
                    else if (string.Equals(actState, "State 2", StringComparison.Ordinal) ||
                             string.Equals(actState, "State 1", StringComparison.Ordinal))
                    {
                        _wsNeedAdvanceActivateState6 = false;
                    }
                }
            }

            // O(1) early-out whenever the player isn't holding a Moon Shard (unless finishing an active session)
            bool hasAnyShard = !HasMoonDagger && (HoldingSouthShard || HoldingNorthShard);
            if (!hasAnyShard && !_wsSessionOpen) return;

            if (!IsPlayerInRoom("Workshop"))
            {
                if (_wsSessionOpen) ClearWorkshopSessionFlags();
                return;
            }

            Transform roomTf = gm?.LastRoom != null ? gm.LastRoom.transform : null;
            if (roomTf == null) return;

            if (!EnsureWorkshopTableCached(roomTf)) return;

            bool isOpen = _wsIconsTextGo != null && _wsIconsTextGo.activeInHierarchy;

            // 3. Handle native Wrench ("ASSEMBLE") click completion BEFORE !isOpen check so assembly
            // can never be silently dropped if ICONS TEXT deactivates before this tick runs.
            if (_wsAssemblyClicked && !_wsAssemblyDone)
            {
                string wrenchState = _wsWrenchFsm != null ? (_wsWrenchFsm.ActiveStateName ?? "") : "";
                if (!isOpen || !string.Equals(wrenchState, "Click", StringComparison.Ordinal))
                {
                    CompleteMoonDaggerWorkshopAssembly();
                }
                else
                {
                    SyncWorkshopCustomVisuals(lockedOut: true);
                }
                return;
            }

            if (!isOpen)
            {
                if (_wsSessionOpen) ClearWorkshopSessionFlags();
                return;
            }

            if (!_wsSessionOpen)
            {
                ClearWorkshopSessionFlags();
                _wsSessionOpen = true;
            }

            string fsmState = _wsIconsFsm != null ? (_wsIconsFsm.ActiveStateName ?? "") : "";

            // 1. Wait for vanilla ICONS TEXT scan (Shovel Check .. Moon Pendant Check) to settle into Item 1
            if (!_wsSlotsPlaced)
            {
                if (!IsWorkshopScanComplete(fsmState)) return;
                PlaceMoonShardWorkshopSlots();
                _wsSlotsPlaced = true;
            }

            var al = _wsItemsProxy != null ? _wsItemsProxy.arrayList : null;

            // 2. Keep selection flags synchronized if vanilla Escape listener / Reset cleared Workshop Items
            if (al != null)
            {
                if (_wsSouthSelected && !WorkshopListContains(al, SouthWorkshopName))
                    _wsSouthSelected = false;
                if (_wsNorthSelected && !WorkshopListContains(al, NorthWorkshopName))
                    _wsNorthSelected = false;
            }

            // 4. Promote exact South + North Moon Shard pair to native Pre-Assemble & arm Wrench safely
            bool pairInList = IsExactMoonShardPair(al);
            if (pairInList)
            {
                ClearContraptionTargets();
                if (string.Equals(fsmState, "No Combombs", StringComparison.Ordinal))
                {
                    _wsIconsFsm.Fsm.SetState("Pre-Assemble");
                    fsmState = "Pre-Assemble";
                }
                if (string.Equals(fsmState, "State 4", StringComparison.Ordinal))
                {
                    _wsMoonPairArmed = true;
                }
            }
            else
            {
                _wsMoonPairArmed = false;
            }

            // Detect native Wrench click while Moon Shard pair is armed
            if (_wsMoonPairArmed && _wsWrenchFsm != null &&
                string.Equals(_wsWrenchFsm.ActiveStateName, "Click", StringComparison.Ordinal))
            {
                ClearContraptionTargets();
                _wsAssemblyClicked = true;
                ExpansionCore.DebugInfo("[MoonDaggerCrafting] Native Workshop Wrench clicked for Moon-Silver Dagger assembly.");
                SyncWorkshopCustomVisuals(lockedOut: true);
                return;
            }

            bool lockedOut = string.Equals(fsmState, "State 4", StringComparison.Ordinal) ||
                             string.Equals(fsmState, "State 5", StringComparison.Ordinal) ||
                             string.Equals(fsmState, "No Combomb Selected", StringComparison.Ordinal) ||
                             string.Equals(fsmState, "No Combomb Selected 2", StringComparison.Ordinal);

            // Lazily register custom Moon Shard Workshop slots into the active Workshop ControllerSelector
            if (_wsNativeSelector == null && _wsTableTf != null)
                _wsNativeSelector = _wsTableTf.GetComponentInChildren<ControllerSelector>(true);
            if (_wsNativeSelector == null && ControllerSelector.HasActive())
            {
                var activeSel = ControllerSelector.CurrentActive;
                if (activeSel != null && activeSel.gameObject != null &&
                    !string.Equals(activeSel.gameObject.name, ControllerFocusBlocker.BlockerObjectName, StringComparison.Ordinal))
                    _wsNativeSelector = activeSel;
            }
            if (_wsNativeSelector != null)
            {
                if (_wsSouthSelectable == null && _wsSouthSlotGo != null)
                    _wsSouthSelectable = BlueprintSelectorBridge.EnsureRegisteredOnSelector(_wsNativeSelector, _wsSouthSlotGo, new Vector3(3.50f, 0.20f, 1.971f));
                if (_wsNorthSelectable == null && _wsNorthSlotGo != null)
                    _wsNorthSelectable = BlueprintSelectorBridge.EnsureRegisteredOnSelector(_wsNativeSelector, _wsNorthSlotGo, new Vector3(3.50f, 0.20f, 1.971f));
                BlueprintSelectorBridge.SetSelectableEnabled(_wsSouthSelectable, _wsSouthSlotGo != null && _wsSouthSlotGo.activeSelf);
                BlueprintSelectorBridge.SetSelectableEnabled(_wsNorthSelectable, _wsNorthSlotGo != null && _wsNorthSlotGo.activeSelf);
            }

            // 5. Direct raycast against our 2 custom slot colliders using Workshop Camera + controller selection check
            int mouseHit = HitTestCustomWorkshopSlots();
            int ctrlHit = 0;
            if (_wsNativeSelector != null)
            {
                if (_wsSouthSlotGo != null && _wsSouthSlotGo.activeSelf && BlueprintSelectorBridge.IsSelectedOn(_wsNativeSelector, _wsSouthSelectable))
                    ctrlHit = 1;
                else if (_wsNorthSlotGo != null && _wsNorthSlotGo.activeSelf && BlueprintSelectorBridge.IsSelectedOn(_wsNativeSelector, _wsNorthSelectable))
                    ctrlHit = 2;
            }
            int rawHit = ctrlHit != 0 ? ctrlHit : mouseHit;
            if (_wsSuppressHoverSlot != 0 && rawHit != _wsSuppressHoverSlot)
                _wsSuppressHoverSlot = 0;

            int effectiveHover = rawHit;
            if (effectiveHover == 1 && (!_wsSouthSelected && lockedOut)) effectiveHover = 0;
            if (effectiveHover == 2 && (!_wsNorthSelected && lockedOut)) effectiveHover = 0;
            if (effectiveHover == _wsSuppressHoverSlot) effectiveHover = 0;

            if (effectiveHover != _wsHoveredSlot)
            {
                // Unhover previous slot (only remove from Workshop Items if it was a preview, not locked)
                if (_wsHoveredSlot == 1 && !_wsSouthSelected)
                    RemoveFromWorkshopPreview(al, SouthWorkshopName);
                else if (_wsHoveredSlot == 2 && !_wsNorthSelected)
                    RemoveFromWorkshopPreview(al, NorthWorkshopName);

                _wsHoveredSlot = effectiveHover;

                // Hover new slot (only add to Workshop Items if not already locked)
                if (_wsHoveredSlot == 1 && !_wsSouthSelected)
                    AddToWorkshopPreview(al, SouthWorkshopName);
                else if (_wsHoveredSlot == 2 && !_wsNorthSelected)
                    AddToWorkshopPreview(al, NorthWorkshopName);
            }

            // 6. Click or controller confirm on hovered custom slot -> lock in or deselect via native NEXT FRAME / PREVIOUS FRAME
            int clickSlot = (Input.GetMouseButtonDown(0) && mouseHit != 0)
                ? mouseHit
                : (ctrlHit != 0 && ExpansionInputService.IsUiConfirmDown() ? ctrlHit : 0);
            if (clickSlot != 0)
            {
                bool isSouth = (clickSlot == 1);
                bool currentlySelected = isSouth ? _wsSouthSelected : _wsNorthSelected;
                if (currentlySelected)
                {
                    DeselectCustomWorkshopSlot(al, isSouth);
                }
                else if (!lockedOut)
                {
                    SelectCustomWorkshopSlot(al, isSouth);
                }
            }

            // 7. Re-check pair promotion immediately after any hover/click mutation this frame
            if (IsExactMoonShardPair(al) && _wsIconsFsm != null)
            {
                string postState = _wsIconsFsm.ActiveStateName ?? "";
                ClearContraptionTargets();
                if (string.Equals(postState, "No Combombs", StringComparison.Ordinal))
                    _wsIconsFsm.Fsm.SetState("Pre-Assemble");
                else if (string.Equals(postState, "State 4", StringComparison.Ordinal))
                    _wsMoonPairArmed = true;
            }

            SyncWorkshopCustomVisuals(lockedOut);
        }

        private bool EnsureWorkshopTableCached(Transform roomTf)
        {
            if (_wsCachedRoomTf == roomTf && _wsIconsTextGo != null && _wsIconsFsm != null)
                return true;

            ResetWorkshopUiState();
            _wsCachedRoomTf = roomTf;

            _wsTableTf = roomTf.Find("_GAMEPLAY/WorkShop Table");
            if (_wsTableTf == null) return false;

            var camTf = _wsTableTf.Find("Workshop Camera");
            _wsCamera = camTf != null ? camTf.GetComponent<Camera>() : null;

            var iconsTf = _wsTableTf.Find("ICONS TEXT");
            if (iconsTf == null) return false;
            _wsIconsTextGo = iconsTf.gameObject;
            _wsIconsFsm = _wsIconsTextGo.GetComponent<PlayMakerFSM>();

            var proxies = _wsIconsTextGo.GetComponents<PlayMakerArrayListProxy>();
            for (int i = 0; i < proxies.Length; i++)
            {
                var p = proxies[i];
                if (p != null && string.Equals(p.referenceName, "Workshop Items", StringComparison.OrdinalIgnoreCase))
                {
                    _wsItemsProxy = p;
                    break;
                }
            }

            _wsItemSlotsTf = iconsTf.Find("Item Slots");
            var wrenchTf = iconsTf.Find("Wrench");
            _wsWrenchGo = wrenchTf != null ? wrenchTf.gameObject : null;
            _wsWrenchFsm = _wsWrenchGo != null ? _wsWrenchGo.GetComponent<PlayMakerFSM>() : null;

            _wsTargetContraptionVar = _wsIconsFsm != null ? _wsIconsFsm.FsmVariables.FindFsmGameObject("Target Contraption") : null;
            _wsWrenchContraptionVar = _wsWrenchFsm != null ? _wsWrenchFsm.FsmVariables.FindFsmGameObject("Contraption Target") : null;
            _wsItem1StrVar = _wsIconsFsm != null ? _wsIconsFsm.FsmVariables.FindFsmString("Item 1") : null;

            var activateTf = _wsTableTf.Find("WorkShop Activate");
            _wsActivateFsm = activateTf != null ? activateTf.GetComponent<PlayMakerFSM>() : null;

            var itemTextTf = iconsTf.Find("Item Text");
            if (itemTextTf != null)
            {
                var t1 = itemTextTf.Find("Item 1 Text");
                var t2 = itemTextTf.Find("Item 2 Text");
                _wsItem1Tmp = t1 != null ? t1.GetComponent<TMP_Text>() : null;
                _wsItem2Tmp = t2 != null ? t2.GetComponent<TMP_Text>() : null;
            }

            if (_wsItemSlotsTf != null)
            {
                _wsVanillaSlots = new Transform[22];
                for (int i = 0; i < 22; i++)
                {
                    int slotNum = i + 1;
                    // Vanilla slot 10 is lowercase "Item slot 10" in level2/Workshop prefab
                    Transform st = _wsItemSlotsTf.Find("Item Slot " + slotNum)
                                ?? _wsItemSlotsTf.Find("Item slot " + slotNum);
                    _wsVanillaSlots[i] = st;
                }
            }

            return _wsIconsFsm != null && _wsItemsProxy != null && _wsItemSlotsTf != null;
        }

        private static bool IsWorkshopScanComplete(string stateName)
        {
            if (string.IsNullOrEmpty(stateName)) return false;
            return string.Equals(stateName, "Item 1", StringComparison.Ordinal) ||
                   string.Equals(stateName, "Item 2", StringComparison.Ordinal) ||
                   string.Equals(stateName, "Item 3", StringComparison.Ordinal) ||
                   string.Equals(stateName, "Update Item1", StringComparison.Ordinal) ||
                   string.Equals(stateName, "Update Item 1 Blank", StringComparison.Ordinal);
        }

        private void PlaceMoonShardWorkshopSlots()
        {
            if (_wsVanillaSlots == null || _wsItemSlotsTf == null) return;

            EnsureCustomWorkshopSlotObjects();
            EnsureWorkshopTablePreviewProps();

            int nextFreeIdx = 0;
            bool showSouth = HoldingSouthShard && !HasMoonDagger;
            bool showNorth = HoldingNorthShard && !HasMoonDagger;

            if (showSouth && _wsSouthSlotGo != null)
            {
                Transform targetSlot = FindNextFreeVanillaSlot(ref nextFreeIdx);
                if (targetSlot != null)
                {
                    _wsSouthSlotGo.transform.localPosition = targetSlot.localPosition;
                    _wsSouthSlotGo.transform.localRotation = targetSlot.localRotation;
                    _wsSouthBaseScale = targetSlot.localScale;
                    _wsSouthSlotGo.transform.localScale = _wsSouthBaseScale;
                    _wsSouthSlotGo.SetActive(true);
                }
            }
            else if (_wsSouthSlotGo != null)
            {
                _wsSouthSlotGo.SetActive(false);
            }

            if (showNorth && _wsNorthSlotGo != null)
            {
                Transform targetSlot = FindNextFreeVanillaSlot(ref nextFreeIdx);
                if (targetSlot != null)
                {
                    _wsNorthSlotGo.transform.localPosition = targetSlot.localPosition;
                    _wsNorthSlotGo.transform.localRotation = targetSlot.localRotation;
                    _wsNorthBaseScale = targetSlot.localScale;
                    _wsNorthSlotGo.transform.localScale = _wsNorthBaseScale;
                    _wsNorthSlotGo.SetActive(true);
                }
            }
            else if (_wsNorthSlotGo != null)
            {
                _wsNorthSlotGo.SetActive(false);
            }
        }

        private Transform FindNextFreeVanillaSlot(ref int startIdx)
        {
            if (_wsVanillaSlots == null) return null;
            for (int i = startIdx; i < _wsVanillaSlots.Length; i++)
            {
                var st = _wsVanillaSlots[i];
                if (st != null && !st.gameObject.activeSelf)
                {
                    startIdx = i + 1;
                    return st;
                }
            }
            return null;
        }

        private void EnsureCustomWorkshopSlotObjects()
        {
            if (_wsItemSlotsTf == null) return;
            EnsureWorkshopIconQuadMesh();

            Transform slot1Tf = _wsVanillaSlots != null && _wsVanillaSlots.Length > 0 ? _wsVanillaSlots[0] : null;
            Material baseSlotMat = null;
            GameObject selectorTemplate = null;
            if (slot1Tf != null)
            {
                var mr1 = slot1Tf.GetComponent<MeshRenderer>();
                if (mr1 != null) baseSlotMat = mr1.sharedMaterial;
                var selTf = slot1Tf.Find("Default_selector");
                if (selTf != null) selectorTemplate = selTf.gameObject;
            }

            if (_wsSouthSlotGo == null)
            {
                _wsSouthSlotMat = EnsureWorkshopSlotMaterial(_wsSouthSlotMat, baseSlotMat, SouthShardIcon, "CotR_WorkshopSlotMat_South");
                _wsSouthSlotGo = BuildCustomWorkshopSlot(
                    "CotR_WorkshopSlot_South", _wsItemSlotsTf, _wsSouthSlotMat, selectorTemplate,
                    out _wsSouthSlotCol, out _wsSouthSlotMr, out _wsSouthSelectorGo);
            }

            if (_wsNorthSlotGo == null)
            {
                _wsNorthSlotMat = EnsureWorkshopSlotMaterial(_wsNorthSlotMat, baseSlotMat, NorthShardIcon, "CotR_WorkshopSlotMat_North");
                _wsNorthSlotGo = BuildCustomWorkshopSlot(
                    "CotR_WorkshopSlot_North", _wsItemSlotsTf, _wsNorthSlotMat, selectorTemplate,
                    out _wsNorthSlotCol, out _wsNorthSlotMr, out _wsNorthSelectorGo);
            }
        }

        private static GameObject BuildCustomWorkshopSlot(
            string goName,
            Transform parent,
            Material mat,
            GameObject selectorTemplate,
            out BoxCollider col,
            out MeshRenderer mr,
            out GameObject selectorGo)
        {
            var go = new GameObject(goName);
            go.layer = 10; // Clickable (matches vanilla Item Slot 1..22)
            go.transform.SetParent(parent, false);
            go.SetActive(false);

            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = _wsIconQuadMesh;

            mr = go.AddComponent<MeshRenderer>();
            if (mat != null) mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;

            col = go.AddComponent<BoxCollider>();
            col.center = new Vector3(0f, 0f, -0.0145f);
            col.size = new Vector3(3.50f, 0.20f, 1.971f);
            col.isTrigger = true;

            selectorGo = null;
            if (selectorTemplate != null)
            {
                selectorGo = UnityEngine.Object.Instantiate(selectorTemplate, go.transform, false);
                selectorGo.name = "Default_selector";
                selectorGo.SetActive(false);
            }

            return go;
        }

        private static Material EnsureWorkshopSlotMaterial(Material existing, Material templateMat, string iconResource, string matName)
        {
            if (existing != null) return existing;

            var tex = BluePrinceFramework.Assets.EmbeddedAssetLoader.LoadTexture(
                Assembly.GetExecutingAssembly(), iconResource, mipChain: true, FilterMode.Bilinear, TextureWrapMode.Clamp);

            Material mat = templateMat != null
                ? new Material(templateMat)
                : new Material(Shader.Find("Particles/Standard Unlit") ?? Shader.Find("Sprites/Default"));
            mat.name = matName;
            mat.hideFlags = HideFlags.DontUnloadUnusedAsset;
            if (tex != null && mat.HasProperty("_MainTex"))
                mat.SetTexture("_MainTex", tex);
            if (mat.HasProperty("_Color"))
                mat.SetColor("_Color", WsColIdle);
            return mat;
        }

        private static void EnsureWorkshopIconQuadMesh()
        {
            if (_wsIconQuadMesh != null) return;

            // Ground-truth vanilla Item Slot 1..22 dimensions (X in [-1.75..+1.75], Z in [-0.985..+0.985], normal +Y).
            // Under Item Slot's localRotation Euler(90, 180, 0), +Y faces Workshop Camera (-Z), +X is screen-left, +Z is screen-down,
            // matching Blueprint Inventory's 180-degree UV mapping for upright icons.
            var mesh = new Mesh
            {
                name = "CotR_WorkshopIconQuad",
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            mesh.vertices = new Vector3[]
            {
                new Vector3(-1.75f, 0f, -0.985f),
                new Vector3( 1.75f, 0f, -0.985f),
                new Vector3( 1.75f, 0f,  0.985f),
                new Vector3(-1.75f, 0f,  0.985f)
            };
            mesh.normals = new Vector3[]
            {
                Vector3.up, Vector3.up, Vector3.up, Vector3.up
            };
            mesh.uv = new Vector2[]
            {
                new Vector2(1f, 1f),
                new Vector2(0f, 1f),
                new Vector2(0f, 0f),
                new Vector2(1f, 0f)
            };
            mesh.triangles = new int[] { 0, 3, 2, 0, 2, 1 };
            mesh.RecalculateBounds();
            _wsIconQuadMesh = mesh;
        }

        private void EnsureWorkshopTablePreviewProps()
        {
            if (_wsTableTf == null) return;
            if (_wsTableSouthProp != null && _wsTableNorthProp != null) return;

            var master = World.TravelMementoDisplay.FindNativeMaterial(null, "Bequest__MasterMaterial");
            var outline = World.TravelMementoDisplay.FindNativeMaterial(null, "Outline");

            // Verified workbench surface in WorkShop Table local space (matches Moon Pendant / Compass / Broken Lever heights: localY ~ 0.21)
            // Seated upright on their crescent bases so both crystal silhouettes read clearly from Workshop Camera.
            if (_wsTableSouthProp == null)
            {
                _wsTableSouthProp = World.TravelMementoDisplay.SpawnSculptedPropLocal(
                    "CotR_WorkshopTableProp_South",
                    SouthShardResource,
                    _wsTableTf,
                    new Vector3(0.78f, 0.205f, -0.06f),
                    Quaternion.Euler(0f, 24f, 0f),
                    master,
                    outline,
                    outlineThickness: 0.0009f,
                    colliderSize: Vector3.zero,
                    colliderCenter: Vector3.zero);
                if (_wsTableSouthProp != null)
                {
                    _wsTableSouthProp.transform.localScale = Vector3.one * 0.45f;
                    SetLayerRecursive(_wsTableSouthProp, 5); // Layer 5 (UI), matching vanilla Workshop Objects
                    _wsTableSouthProp.SetActive(false);
                }
            }

            if (_wsTableNorthProp == null)
            {
                _wsTableNorthProp = World.TravelMementoDisplay.SpawnSculptedPropLocal(
                    "CotR_WorkshopTableProp_North",
                    NorthShardResource,
                    _wsTableTf,
                    new Vector3(0.75f, 0.205f, -0.44f),
                    Quaternion.Euler(0f, -26f, 0f),
                    master,
                    outline,
                    outlineThickness: 0.0009f,
                    colliderSize: Vector3.zero,
                    colliderCenter: Vector3.zero);
                if (_wsTableNorthProp != null)
                {
                    _wsTableNorthProp.transform.localScale = Vector3.one * 0.45f;
                    SetLayerRecursive(_wsTableNorthProp, 5); // Layer 5 (UI), matching vanilla Workshop Objects
                    _wsTableNorthProp.SetActive(false);
                }
            }
        }

        private int HitTestCustomWorkshopSlots()
        {
            if (_wsCamera == null || !_wsCamera.enabled) return 0;

            Ray ray = _wsCamera.ScreenPointToRay(Input.mousePosition);
            if (_wsSouthSlotGo != null && _wsSouthSlotGo.activeInHierarchy && _wsSouthSlotCol != null)
            {
                if (_wsSouthSlotCol.Raycast(ray, out _, 20f))
                    return 1;
            }
            if (_wsNorthSlotGo != null && _wsNorthSlotGo.activeInHierarchy && _wsNorthSlotCol != null)
            {
                if (_wsNorthSlotCol.Raycast(ray, out _, 20f))
                    return 2;
            }
            return 0;
        }

        private void AddToWorkshopPreview(Il2CppSystem.Collections.ArrayList al, string itemName)
        {
            if (al == null || _wsIconsFsm == null) return;
            if (!WorkshopListContains(al, itemName))
                al.Add(itemName);
            _wsIconsFsm.SendEvent("Update");
        }

        private void RemoveFromWorkshopPreview(Il2CppSystem.Collections.ArrayList al, string itemName)
        {
            if (al == null || _wsIconsFsm == null) return;
            if (WorkshopListRemove(al, itemName))
                _wsIconsFsm.SendEvent("Update");
        }

        private void SelectCustomWorkshopSlot(Il2CppSystem.Collections.ArrayList al, bool isSouth)
        {
            if (al == null || _wsIconsFsm == null) return;

            string itemName = isSouth ? SouthWorkshopName : NorthWorkshopName;
            if (isSouth) _wsSouthSelected = true;
            else _wsNorthSelected = true;

            if (!WorkshopListContains(al, itemName))
            {
                al.Add(itemName);
                _wsIconsFsm.SendEvent("Update");
            }

            World.NativeItemFoundShowcase.PlaySoftClickSound();

            if (IsExactMoonShardPair(al))
            {
                ClearContraptionTargets();
                if (!string.Equals(_wsIconsFsm.ActiveStateName, "Pre-Assemble", StringComparison.Ordinal))
                    _wsIconsFsm.Fsm.SetState("Pre-Assemble");
            }

            _wsIconsFsm.SendEvent("NEXT FRAME");
        }

        private void DeselectCustomWorkshopSlot(Il2CppSystem.Collections.ArrayList al, bool isSouth)
        {
            if (al == null || _wsIconsFsm == null) return;

            string itemName = isSouth ? SouthWorkshopName : NorthWorkshopName;
            if (isSouth) _wsSouthSelected = false;
            else _wsNorthSelected = false;

            _wsSuppressHoverSlot = isSouth ? 1 : 2;
            if (_wsHoveredSlot == _wsSuppressHoverSlot) _wsHoveredSlot = 0;

            WorkshopListRemove(al, itemName);
            World.NativeItemFoundShowcase.PlaySoftClickSound();

            _wsIconsFsm.SendEvent("PREVIOUS FRAME");

            // If item 0 was deselected while another item remains at index 0, sync Item 1 Text immediately
            if (al.Count == 1)
            {
                string remaining = al[0]?.ToString() ?? " ";
                if (_wsItem1Tmp != null) _wsItem1Tmp.text = remaining;
                var fsmStr = _wsItem1StrVar ?? _wsIconsFsm.FsmVariables.FindFsmString("Item 1");
                if (fsmStr != null) fsmStr.Value = remaining;
                if (_wsItem2Tmp != null) _wsItem2Tmp.text = " ";
            }
        }

        private void CompleteMoonDaggerWorkshopAssembly()
        {
            _wsAssemblyDone = true;

            if (_wsItemsProxy != null && _wsItemsProxy.arrayList != null)
                _wsItemsProxy.arrayList.Clear();

            ClearContraptionTargets();

            // Close Workshop Table via the exact native events EXIT sends (restores FPS camera, HUD & WorkShop Activate)
            if (_wsIconsFsm != null && _wsIconsTextGo != null && _wsIconsTextGo.activeInHierarchy)
                _wsIconsFsm.SendEvent("deactivate");
            if (_wsActivateFsm != null)
            {
                _wsActivateFsm.SendEvent("Begin");
                _wsNeedAdvanceActivateState6 = true;
            }

            ClearWorkshopSessionFlags();
            BluePrinceFramework.Interaction.WorldInteractionService.Instance.SuppressClicksForFrames(3);

            ForgeMoonSilverDagger();
        }

        private void ClearContraptionTargets()
        {
            if (_wsIconsFsm != null)
            {
                var v = _wsTargetContraptionVar ?? (_wsTargetContraptionVar = _wsIconsFsm.FsmVariables.FindFsmGameObject("Target Contraption"));
                if (v != null && v.Value != null)
                {
                    DisarmContraptionHomeIfArmed(v.Value);
                    v.Value = null;
                }
            }
            if (_wsWrenchFsm != null)
            {
                var v = _wsWrenchContraptionVar ?? (_wsWrenchContraptionVar = _wsWrenchFsm.FsmVariables.FindFsmGameObject("Contraption Target"));
                if (v != null && v.Value != null)
                {
                    DisarmContraptionHomeIfArmed(v.Value);
                    v.Value = null;
                }
            }
        }

        private static void DisarmContraptionHomeIfArmed(GameObject contraptionHome)
        {
            if (contraptionHome == null) return;
            var fsm = contraptionHome.GetComponent<PlayMakerFSM>();
            if (fsm != null && string.Equals(fsm.ActiveStateName, "Icon", StringComparison.Ordinal))
                fsm.SendEvent("PREVIOUS FRAME");
        }

        private void SyncWorkshopCustomVisuals(bool lockedOut)
        {
            ApplyWorkshopSlotVisual(_wsSouthSlotGo, _wsSouthSlotMr, _wsSouthSelectorGo, _wsSouthBaseScale,
                selected: _wsSouthSelected, hovered: _wsHoveredSlot == 1, lockedOut: lockedOut);
            ApplyWorkshopSlotVisual(_wsNorthSlotGo, _wsNorthSlotMr, _wsNorthSelectorGo, _wsNorthBaseScale,
                selected: _wsNorthSelected, hovered: _wsHoveredSlot == 2, lockedOut: lockedOut);

            bool showSouthProp = !_wsAssemblyDone && (_wsSouthSelected || _wsHoveredSlot == 1) && HoldingSouthShard && !HasMoonDagger;
            bool showNorthProp = !_wsAssemblyDone && (_wsNorthSelected || _wsHoveredSlot == 2) && HoldingNorthShard && !HasMoonDagger;

            if (_wsTableSouthProp != null && _wsTableSouthProp.activeSelf != showSouthProp)
                _wsTableSouthProp.SetActive(showSouthProp);
            if (_wsTableNorthProp != null && _wsTableNorthProp.activeSelf != showNorthProp)
                _wsTableNorthProp.SetActive(showNorthProp);
        }

        private static void ApplyWorkshopSlotVisual(
            GameObject slotGo,
            MeshRenderer mr,
            GameObject selectorGo,
            Vector3 baseScale,
            bool selected,
            bool hovered,
            bool lockedOut)
        {
            if (slotGo == null || !slotGo.activeSelf) return;

            Color col = selected
                ? WsColSelected
                : (lockedOut ? WsColLockedOut : (hovered ? WsColHover : WsColIdle));

            if (mr != null && mr.sharedMaterial != null && mr.sharedMaterial.HasProperty("_Color"))
                mr.sharedMaterial.SetColor("_Color", col);

            float scaleMul = (hovered && (!lockedOut || selected)) ? 1.05f : 1.0f;
            slotGo.transform.localScale = baseScale * scaleMul;

            if (selectorGo != null)
            {
                bool showSel = selected || (hovered && !lockedOut);
                if (selectorGo.activeSelf != showSel)
                    selectorGo.SetActive(showSel);
            }
        }

        private static bool WorkshopListContains(Il2CppSystem.Collections.ArrayList al, string needle)
        {
            if (al == null || string.IsNullOrEmpty(needle)) return false;
            for (int i = 0; i < al.Count; i++)
            {
                var o = al[i];
                if (o != null && string.Equals(o.ToString(), needle, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static bool WorkshopListRemove(Il2CppSystem.Collections.ArrayList al, string needle)
        {
            if (al == null || string.IsNullOrEmpty(needle)) return false;
            bool removed = false;
            for (int i = al.Count - 1; i >= 0; i--)
            {
                var o = al[i];
                if (o != null && string.Equals(o.ToString(), needle, StringComparison.OrdinalIgnoreCase))
                {
                    al.RemoveAt(i);
                    removed = true;
                }
            }
            return removed;
        }

        private static bool IsExactMoonShardPair(Il2CppSystem.Collections.ArrayList al)
        {
            if (al == null || al.Count != 2) return false;
            return WorkshopListContains(al, SouthWorkshopName) && WorkshopListContains(al, NorthWorkshopName);
        }

        private static void SetLayerRecursive(GameObject go, int layer)
        {
            if (go == null) return;
            go.layer = layer;
            Transform tf = go.transform;
            int cc = tf.childCount;
            for (int i = 0; i < cc; i++)
            {
                var ch = tf.GetChild(i);
                if (ch != null) SetLayerRecursive(ch.gameObject, layer);
            }
        }

        private static void DestroyWorkshopSlotGo(ref GameObject go)
        {
            if (go != null)
            {
                UnityEngine.Object.Destroy(go);
                go = null;
            }
        }

#if DEBUG
        public static string DebugGiveBothMoonShardsForWorkshopQa()
        {
            ExpansionSaveState.Current.MoonDaggerForged = false;
            HoldingSouthShard = true;
            HoldingNorthShard = true;
            SyncCustomInventoryIcons();
            return $"OK: HoldingSouth={HoldingSouthShard}, HoldingNorth={HoldingNorthShard}, Forged={HasMoonDagger}";
        }

        public static string DebugGetWorkshopSlotScreenPos(string which)
        {
            var inst = _instance;
            if (inst == null || inst._wsCamera == null)
                return "ERR: workshop camera unavailable";

            GameObject go = string.Equals(which, "south", StringComparison.OrdinalIgnoreCase)
                ? inst._wsSouthSlotGo
                : (string.Equals(which, "north", StringComparison.OrdinalIgnoreCase)
                    ? inst._wsNorthSlotGo
                    : inst._wsWrenchGo);
            if (go == null || !go.activeInHierarchy)
                return $"ERR: target '{which}' null or inactive";

            Vector3 sp = inst._wsCamera.WorldToScreenPoint(go.transform.position);
            string state = inst._wsIconsFsm != null ? (inst._wsIconsFsm.ActiveStateName ?? "") : "";
            int alCount = inst._wsItemsProxy != null && inst._wsItemsProxy.arrayList != null ? inst._wsItemsProxy.arrayList.Count : -1;
            return $"OK screen=({sp.x:F1},{sp.y:F1},z={sp.z:F2}) state='{state}' items={alCount} southSel={inst._wsSouthSelected} northSel={inst._wsNorthSelected} armed={inst._wsMoonPairArmed}";
        }
#endif
    }
}
