using System;
using BluePrinceRooms;
using Il2Cpp;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// Valet Clasp World Pickups Controller (Priority 16):
    /// Replaces arbitrary sigil-count capacity thresholds with tactile, diegetic world discoveries:
    ///   1. Safehouse -> Royal Museum Travel Patch (+1 Memento slot) resting visibly on the
    ///      wooden table beside the Royal Museum heist map; pickable directly via native hand cursor +
    ///      3D "You Found" showcase.
    ///   2. Room 46 (8 Realms Map Solved) -> Eight Realms Travel Patch (+1 Memento slot)
    ///      inside the hidden wall safe alcove revealed behind `worldmapframe` beside Herbert's Will
    ///      and The Deed (works seamlessly for both freshly-solved and already-solved saves!).
    /// </summary>
    public sealed class ValetClaspController : IExpansionModule
    {
        public string Name => "Valet Clasp Controller";
        public int Priority => 16;

        private const string HoverCursorKey = "ValetClaspController.Pickup";

        public const string SafehouseClaspName = "CotR_Safehouse_ValetClasp";
        public const string Room46ClaspName = "CotR_Room46_ValetClasp";

        public const string BrassClaspResource = "BluePrinceExpansion.Props.travel_patch_coatcheck.obj";
        public const string CartographerClaspResource = "BluePrinceExpansion.Props.travel_patch_room46.obj";
        public const string SilverClaspResource = "BluePrinceExpansion.Props.travel_patch_reddington.obj";

        private static ValetClaspController _instance;

        private GameObject _safehouseClaspGo;
        private GameObject _room46ClaspGo;
        private Transform _cachedSafehouseGameplay;
        private Transform _cachedRoom46Gameplay;
        private Camera _cachedMainCam;

        private float _nextSafehouseScan;
        private float _nextRoom46Scan;

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
            ExpansionRegistry.DraftedRoomChanged += HandleDraftedRoomChanged;
#if DEBUG
            DebugTools.DebugInspectorRegistry.Register(
                DebugTools.DebugInspectCategory.Showcases,
                DebugTools.DebugViewerKind.ItemShowcase,
                "[Showcase] Royal Museum Travel Patch (Safehouse)",
                () => ShowBrassPatchShowcase(previewHold: true),
                dedupeKey: "Showcase::BrassTravelPatch",
                order: 260,
                sourceFile: "ValetClaspController.cs",
                sourceMethod: "ShowBrassPatchShowcase");
            DebugTools.DebugInspectorRegistry.Register(
                DebugTools.DebugInspectCategory.Showcases,
                DebugTools.DebugViewerKind.ItemShowcase,
                "[Showcase] Eight Realms Travel Patch (Room 46)",
                () => ShowCartographerPatchShowcase(previewHold: true),
                dedupeKey: "Showcase::CartographerTravelPatch",
                order: 261,
                sourceFile: "ValetClaspController.cs",
                sourceMethod: "ShowCartographerPatchShowcase");
#endif
        }

        public void OnNewDay(int dayNumber)
        {
            DestroySafe(ref _safehouseClaspGo);
            DestroySafe(ref _room46ClaspGo);
            _cachedSafehouseGameplay = null;
            _cachedRoom46Gameplay = null;
            _cachedMainCam = null;

            float now = Time.unscaledTime;
            _nextSafehouseScan = now + 1.6f;
            _nextRoom46Scan = now + 1.6f;

            NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
        }

        private void HandleDraftedRoomChanged(string roomName)
        {
            if (string.IsNullOrEmpty(roomName)) return;
            if (roomName.IndexOf("Room 46", StringComparison.OrdinalIgnoreCase) >= 0)
                _nextRoom46Scan = 0f;
        }

        public void OnUpdate()
        {
            if (GridManager.Instance == null) return;

            try
            {
                float now = Time.unscaledTime;
                var player = ExpansionSceneCache.GetPlayerTransform();
                if (player == null) return;
                Vector3 pPos = player.position;

                // 1. Safehouse Royal Museum Travel Patch (only when near the Underground Safehouse and not yet claimed)
                if (_safehouseClaspGo == null &&
                    !ExpansionSaveState.Current.ValetClaspCoatCheckUnlocked &&
                    pPos.y < -5.0f && pPos.x < -80.0f && pPos.z > -10.0f && pPos.z < 50.0f &&
                    now >= _nextSafehouseScan)
                {
                    _nextSafehouseScan = now + 0.65f;
                    TrySpawnSafehouseClasp();
                }

                // 2. Room 46 Eight Realms Travel Patch (only when near Room 46 and not yet collected)
                if (_room46ClaspGo == null &&
                    !ExpansionSaveState.Current.ValetClaspRoom46Unlocked &&
                    pPos.y > -3.0f && pPos.z > 80.0f &&
                    now >= _nextRoom46Scan)
                {
                    _nextRoom46Scan = now + 0.85f;
                    TrySpawnRoom46Clasp();
                }

                // 4. Zero-alloc world hover & click interaction
                if (NativeItemFoundShowcase.IsActive ||
                    MementoFoundShowcase.IsActive ||
                    NativeBlueprintUi.HasActiveModal ||
                    NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen() ||
                    NativeDocumentHelper.IsDocumentOpen())
                {
                    NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                    return;
                }

                TickPointer();
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[ValetClaspController] OnUpdate: {ex.Message}");
            }
        }


        // --------------------------------------------------------------------
        // Spot 1: Safehouse — Royal Museum of Fenn Travel Patch (table next to heist map)
        // --------------------------------------------------------------------
        private void TrySpawnSafehouseClasp()
        {
            if (_cachedSafehouseGameplay == null)
            {
                var ug = ExpansionSceneCache.GetUndergroundRoot();
                if (ug != null)
                    _cachedSafehouseGameplay = ug.transform.Find("Safe House/_CULLABLE - Safehouse/_ GAMEPLAY");
            }
            if (_cachedSafehouseGameplay == null || !_cachedSafehouseGameplay.gameObject.activeInHierarchy) return;

            var existing = _cachedSafehouseGameplay.Find(SafehouseClaspName);
            if (existing != null)
            {
                _safehouseClaspGo = existing.gameObject;
                return;
            }

            if (!TravelMementoDisplay.IsSculptedPropReady(BrassClaspResource, 0.0010f))
                return;

            Transform safehouseCull = _cachedSafehouseGameplay.parent;
            var master = TravelMementoDisplay.FindNativeMaterial(safehouseCull, "Bequest__MasterMaterial");
            var outline = TravelMementoDisplay.FindNativeMaterial(safehouseCull, "Outline");
            if (master == null) return;

            // Live-verified Safehouse heist-map table (`Rough Table` under `_LAYER 2`):
            //   Table bounds: X=[-120.86, -119.45], Z=[12.25, 15.10], top surface Y=-18.3517 (no tabletop collider!).
            //   MUSEUM MAP - DOC collider: X=[-120.64, -119.54], Z=[13.17, 14.43].
            //   Duct Tape Roll bounds: X=[-120.46, -120.26], Z=[12.61, 12.86], base Y=-18.3523.
            // Place lying flat on the open front-left (South-East) wood planks beside the heist map,
            // with generous clearance from both the map click collider and the duct tape roll, on Layer 12
            // (`Light Layer 2`, matching `Rough Table` & `Duct Tape Roll`) for natural tabletop lighting.
            Vector3 worldPos = new Vector3(-119.86f, -18.348f, 12.82f);
            Quaternion worldRot = Quaternion.Euler(0f, 102f, 0f);

            var claspGo = TravelMementoDisplay.SpawnSculptedProp(
                SafehouseClaspName,
                BrassClaspResource,
                _cachedSafehouseGameplay,
                worldPos,
                worldRot,
                master,
                outline,
                outlineThickness: 0.0010f,
                colliderSize: new Vector3(0.20f, 0.12f, 0.22f),
                colliderCenter: new Vector3(0f, 0.04f, 0f),
                overrideLayer: 12);

            if (claspGo != null)
            {
                claspGo.transform.localScale = Vector3.one * 1.12f;
                _safehouseClaspGo = claspGo;
                ExpansionCore.DebugInfo($"[ValetClaspController] Placed Safehouse Royal Museum Travel Patch on heist-map table at ({worldPos.x:F2}, {worldPos.y:F3}, {worldPos.z:F2}).");
            }
        }

        // --------------------------------------------------------------------
        // Spot 3: Room 46 — Cartographer's Valet Clasp (behind 8 Realms Map!)
        // --------------------------------------------------------------------
        private void TrySpawnRoom46Clasp()
        {
            if (_cachedRoom46Gameplay == null)
            {
                var r46 = GameObject.Find("/ROOMS/Antechamber/Room 46/_GAMEPLAY");
                if (r46 != null) _cachedRoom46Gameplay = r46.transform;
            }
            if (_cachedRoom46Gameplay == null || !_cachedRoom46Gameplay.gameObject.activeInHierarchy) return;

            var existing = _cachedRoom46Gameplay.Find(Room46ClaspName);
            if (existing != null)
            {
                _room46ClaspGo = existing.gameObject;
                return;
            }

            // Vanilla Room 46's `worldmapframe/PIVOT ANCHOR` FSM activates `THE WILL - DOC` & `THE DEED - DOC`
            // the exact moment the 8 Realms Travel Map is solved (and keeps them active on already-solved saves!).
            Transform willDoc = _cachedRoom46Gameplay.Find("THE WILL - DOC");
            Transform deedDoc = _cachedRoom46Gameplay.Find("THE DEED - DOC");
            bool mapSolved =
                (willDoc != null && willDoc.gameObject.activeInHierarchy) ||
                (deedDoc != null && deedDoc.gameObject.activeInHierarchy);

            if (!mapSolved) return;

            if (!TravelMementoDisplay.IsSculptedPropReady(CartographerClaspResource, 0.0010f))
                return;

            var master = TravelMementoDisplay.FindNativeMaterial(_cachedRoom46Gameplay.parent, "Bequest__MasterMaterial");
            var outline = TravelMementoDisplay.FindNativeMaterial(_cachedRoom46Gameplay.parent, "Outline");
            if (master == null) return;

            // Ground-truth Room 46 hidden alcove behind worldmapframe:
            //   THE WILL - DOC: lp=(1.684, -0.061, -3.863)  world=(36.278, 1.384, 100.840) shelf Y=1.353
            //   THE DEED - DOC: lp=(2.036, -0.069, -3.870)  world=(36.630, 1.377, 100.833) shelf Y=1.354
            // Place the Eight Realms Travel Patch lying flat on the open front shelf ledge between
            // The Deed and The Will with generous clearance from both document click colliders and the front lip!
            Vector3 localPos = new Vector3(1.905f, -0.089f, -3.685f);
            Vector3 worldPos = _cachedRoom46Gameplay.TransformPoint(localPos);
            worldPos.y = SnapSurfaceY(worldPos, worldPos.y, 0.25f);

            // Lie flat (0° pitch so the circular patch never clips into the horizontal shelf) and
            // oriented upright when viewed facing South (-Z) into the alcove ("EIGHT REALMS" top, "ROOM 46" bottom).
            Quaternion worldRot = _cachedRoom46Gameplay.rotation;

            var go = TravelMementoDisplay.SpawnSculptedProp(
                Room46ClaspName,
                CartographerClaspResource,
                _cachedRoom46Gameplay,
                worldPos,
                worldRot,
                master,
                outline,
                outlineThickness: 0.0010f,
                colliderSize: new Vector3(0.20f, 0.14f, 0.24f),
                colliderCenter: new Vector3(0f, 0.045f, 0f));

            if (go != null)
            {
                go.transform.localScale = Vector3.one * 1.14f;
                _room46ClaspGo = go;
                ExpansionCore.DebugInfo($"[ValetClaspController] Placed Room 46 Cartographer's Valet Clasp in 8-Realms alcove at ({worldPos.x:F2}, {worldPos.y:F3}, {worldPos.z:F2}).");
            }
        }

        // --------------------------------------------------------------------
        // Zero-Alloc Center-Aim Hover & Click Interaction
        // --------------------------------------------------------------------
        private bool IsNearAnyActiveTarget(Vector3 camPos)
        {
            if (_safehouseClaspGo != null && _safehouseClaspGo.activeInHierarchy &&
                (camPos - _safehouseClaspGo.transform.position).sqrMagnitude <= 25.0f)
                return true;

            if (_room46ClaspGo != null && _room46ClaspGo.activeInHierarchy &&
                (camPos - _room46ClaspGo.transform.position).sqrMagnitude <= 25.0f)
                return true;

            return false;
        }

        private void TickPointer()
        {
            if (_safehouseClaspGo == null && _room46ClaspGo == null)
            {
                NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                return;
            }

            if (_cachedMainCam == null)
                _cachedMainCam = ExpansionSceneCache.GetFirstPersonCamera();
            var cam = _cachedMainCam;
            if (cam == null || !cam.isActiveAndEnabled)
            {
                NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                return;
            }

            Vector3 camPos = cam.transform.position;
            if (!IsNearAnyActiveTarget(camPos))
            {
                NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                return;
            }

            Ray ray = cam.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
            var hits = Physics.RaycastAll(ray, 3.8f, ~0, QueryTriggerInteraction.Collide);
            if (hits == null || hits.Length == 0)
            {
                NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                return;
            }

            string hitName = null;
            float bestTargetDist = float.MaxValue;
            float closestSolidDist = float.MaxValue;

            for (int i = 0; i < hits.Length; i++)
            {
                var col = hits[i].collider;
                if (col == null) continue;
                float d = hits[i].distance;

                string matched = null;
                for (var t = col.transform; t != null; t = t.parent)
                {
                    string n = t.name ?? "";
                    if (string.Equals(n, SafehouseClaspName, StringComparison.Ordinal) ||
                        string.Equals(n, Room46ClaspName, StringComparison.Ordinal))
                    {
                        matched = n;
                        break;
                    }
                }

                if (matched != null)
                {
                    if (d < bestTargetDist)
                    {
                        bestTargetDist = d;
                        hitName = matched;
                    }
                }
                else if (!col.isTrigger && d < closestSolidDist)
                {
                    // Ignore Safehouse's invisible 3.86m-tall table walk-blocker (`Collider (35)`) that wraps
                    // `Rough Table` above tabletop height, so the patch can be aimed at and picked up cleanly.
                    bool isSafehouseTableBlocker =
                        _cachedSafehouseGameplay != null &&
                        _cachedSafehouseGameplay.parent != null &&
                        string.Equals(col.gameObject.name, "Collider (35)", StringComparison.Ordinal) &&
                        col.transform.IsChildOf(_cachedSafehouseGameplay.parent);

                    if (!isSafehouseTableBlocker)
                        closestSolidDist = d;
                }
            }

            if (hitName == null || closestSolidDist + 0.14f < bestTargetDist)
            {
                NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                return;
            }

            NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, true);

            if (!Input.GetMouseButtonDown(0) && !Input.GetKeyDown(KeyCode.E) && !BluePrinceFramework.Interaction.ExpansionInputService.IsWorldInteractDown())
                return;

            NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);

            if (string.Equals(hitName, SafehouseClaspName, StringComparison.Ordinal))
            {
                CollectSafehouseClasp();
            }
            else if (string.Equals(hitName, Room46ClaspName, StringComparison.Ordinal))
            {
                CollectRoom46Clasp();
            }
        }

        private void CollectSafehouseClasp()
        {
            DestroySafe(ref _safehouseClaspGo);
            ExpansionSaveState.Current.ValetClaspCoatCheckUnlocked = true;
            ExpansionSaveState.Save();
            TravelMementoDisplay.RefreshValetClaspDisplay();
            ExpansionCore.DebugInfo("[ValetClaspController] Claimed Royal Museum Travel Patch in Safehouse (+1 Travel Memento slot!).");

            ShowBrassPatchShowcase(previewHold: false);
        }

        private static bool ShowBrassPatchShowcase(bool previewHold = false) =>
            NativeItemFoundShowcase.ShowEmbeddedProp(
                objResourceName: BrassClaspResource,
                kicker: "THE ROYAL MUSEUM",
                titleRich: "<size=122%>T</size>RAVEL <size=122%>P</size>ATCH",
                description: "Crimson twill from the Royal Museum shop in the City of Fenn, stitched with its gold portico. Sewn onto your pack, it makes room for one additional travel memento each morning.",
                pitchDeg: -68f,
                isFirstDiscovery: true,
                previewHold: previewHold);

        private static bool ShowCartographerPatchShowcase(bool previewHold = false) =>
            NativeItemFoundShowcase.ShowEmbeddedProp(
                objResourceName: CartographerClaspResource,
                kicker: "THE EIGHT REALMS",
                titleRich: "<size=122%>T</size>RAVEL <size=122%>P</size>ATCH",
                description: "Cobalt grand-tour twill stitched with an eight-point compass rose. Sewn onto your pack, it makes room for one additional travel memento each morning.",
                pitchDeg: -68f,
                isFirstDiscovery: true,
                previewHold: previewHold);

        private void CollectRoom46Clasp()
        {
            DestroySafe(ref _room46ClaspGo);
            ExpansionSaveState.Current.ValetClaspRoom46Unlocked = true;
            ExpansionSaveState.Save();
            TravelMementoDisplay.RefreshValetClaspDisplay();
            ExpansionCore.DebugInfo("[ValetClaspController] Collected Eight Realms Travel Patch in Room 46 (+1 Travel Memento slot!).");

            ShowCartographerPatchShowcase(previewHold: false);
        }

        // --------------------------------------------------------------------
        // Helpers & Debug Triggers (for ExpansionDebugMenu QA)
        // --------------------------------------------------------------------
#if DEBUG
        public static void DebugTriggerForceRescan()
        {
            if (_instance == null) return;
            _instance._nextSafehouseScan = 0f;
            _instance._nextRoom46Scan = 0f;
            _instance.TrySpawnSafehouseClasp();
            _instance.TrySpawnRoom46Clasp();
        }

        public static void DebugTriggerCollectSafehouseClasp()
        {
            _instance?.CollectSafehouseClasp();
        }

        public static void DebugTriggerCollectRoom46Clasp()
        {
            _instance?.CollectRoom46Clasp();
        }

        public static void DebugResetValetClasps()
        {
            ExpansionSaveState.Current.ValetClaspCoatCheckUnlocked = false;
            ExpansionSaveState.Current.ValetClaspRoom46Unlocked = false;
            ExpansionSaveState.Save();
            TravelMementoDisplay.RefreshValetClaspDisplay();
        }
#endif

        private static float SnapSurfaceY(Vector3 worldPos, float fallbackY, float maxDelta)
        {
            Vector3 origin = new Vector3(worldPos.x, fallbackY + 0.35f, worldPos.z);
            if (Physics.Raycast(origin, Vector3.down, out var hit, 0.85f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                if (Mathf.Abs(hit.point.y - fallbackY) <= maxDelta)
                    return hit.point.y + 0.002f;
            }
            return fallbackY + 0.002f;
        }

        private static void DestroySafe(ref GameObject go)
        {
            if (go != null)
            {
                Object.Destroy(go);
                go = null;
            }
        }
    }
}
