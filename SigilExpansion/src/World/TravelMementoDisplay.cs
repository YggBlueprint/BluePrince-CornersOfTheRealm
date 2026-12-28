using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using BluePrinceRooms;
using HarmonyLib;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// Physical Diegetic Travel Memento System (Priority 15):
    /// 1. Inner Sanctum Alcoves: Places each unacquired Realm's sculpted cel-shaded 3D Travel Memento
    ///    directly on the white marble display table (`Foyer Wall Table` inside `ALCOVE REVEAL (cull)`)
    ///    right next to Herbert's postcard. Picking it up permanently acquires it and activates it
    ///    immediately for the rest of today as a discovery-day bonus.
    /// 2. Entrance Hall Round Table: Every morning, arranges all previously acquired Travel Mementos
    ///    in a neat crescent arc around the unused North semicircle of the Entrance Hall center marble
    ///    table. Players physically click to pick up 1/2/3 Mementos for today's run, and may click a
    ///    subtle brass coaster to set one back down before drafting their first room.
    /// </summary>
    public sealed class TravelMementoDisplay : IExpansionModule
    {
        public string Name => "Travel Memento Display";
        public int Priority => 15;

        private const string HoverCursorKey = "TravelMementoDisplay.Pickup";
        private const string SanctumPrefix = "CotR_SanctumMemento_";
        private const string EntranceMementoPrefix = "CotR_EntranceMemento_";
        private const string EntranceCoasterPrefix = "CotR_EntranceCoaster_";
        private const string EntranceCrestName = "CotR_EntranceCrest_MountHolly";
        private const string EntranceCrestSeatName = "CotR_EntranceCrestSeat_MountHolly";
        private const string EntranceCrestCoasterName = "CotR_EntranceCoaster_MountHolly";
        private const string EntranceInlayName = "CotR_EntranceTableInlay";
        private const string EntranceBackpackName = "CotR_SimonBackpack";
        private const string CoasterResource = "BluePrinceExpansion.Props.memento_coaster.obj";
        private const string TableInlayResource = "BluePrinceExpansion.Props.memento_table_inlay.obj";
        private const string CrestResource = "BluePrinceExpansion.Props.mount_holly_crest.obj";
        private const string PatchCoatCheckResource = "BluePrinceExpansion.Props.travel_patch_coatcheck.obj";
        private const string PatchRoom46Resource = "BluePrinceExpansion.Props.travel_patch_room46.obj";
        private const string PatchReddingtonResource = "BluePrinceExpansion.Props.travel_patch_reddington.obj";

        private static readonly Dictionary<RealmId, string> SanctumRoomNames = new Dictionary<RealmId, string>
        {
            { RealmId.OrindaAries, "SIGIL ROOM - orinda aries" },
            { RealmId.FennAries,   "SIGIL ROOM - fenn aries" },
            { RealmId.ArchAries,   "SIGIL ROOM - arch aries" },
            { RealmId.Eraja,       "SIGIL ROOM - eraja" },
            { RealmId.Corarica,    "SIGIL ROOM - corarica" },
            { RealmId.MoraJai,     "SIGIL ROOM - mora jai" },
            { RealmId.Verra,       "SIGIL ROOM - verra" },
            { RealmId.Nuance,      "SIGIL ROOM - nuance" },
        };

        private static readonly Dictionary<RealmId, string> MementoResources = new Dictionary<RealmId, string>
        {
            { RealmId.OrindaAries, "BluePrinceExpansion.Props.memento_orinda_aries.obj" },
            { RealmId.FennAries,   "BluePrinceExpansion.Props.memento_fenn_aries.obj" },
            { RealmId.ArchAries,   "BluePrinceExpansion.Props.memento_arch_aries.obj" },
            { RealmId.Eraja,       "BluePrinceExpansion.Props.memento_eraja.obj" },
            { RealmId.Corarica,    "BluePrinceExpansion.Props.memento_corarica.obj" },
            { RealmId.MoraJai,     "BluePrinceExpansion.Props.memento_mora_jai.obj" },
            { RealmId.Verra,       "BluePrinceExpansion.Props.memento_verra.obj" },
            { RealmId.Nuance,      "BluePrinceExpansion.Props.memento_nuance.obj" },
        };

        // Shared cel-shaded palette matching Expansion/tools/build_memento_eraja.py / build_remaining_mementos.py / build_batch_c_props.py
        private static readonly Dictionary<string, Color> MaterialPalette = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase)
        {
            { "iron_dark",      new Color(0.18f, 0.19f, 0.24f, 1f) },
            { "slate_mid",      new Color(0.34f, 0.37f, 0.44f, 1f) },
            { "brass_gold",     new Color(0.86f, 0.70f, 0.36f, 1f) },
            { "brass_dark",     new Color(0.52f, 0.40f, 0.22f, 1f) },
            { "crimson_red",    new Color(0.70f, 0.18f, 0.20f, 1f) },
            { "crimson_dark",   new Color(0.42f, 0.09f, 0.11f, 1f) },
            { "twine_tan",      new Color(0.84f, 0.74f, 0.56f, 1f) },
            { "blueprint_blue", new Color(0.24f, 0.50f, 0.80f, 1f) },
            { "cream_paper",    new Color(0.93f, 0.89f, 0.78f, 1f) },
            { "ochre_yellow",   new Color(0.89f, 0.73f, 0.26f, 1f) },
            { "violet_velvet",  new Color(0.44f, 0.22f, 0.50f, 1f) },
            { "violet_deep",    new Color(0.26f, 0.12f, 0.32f, 1f) },
            { "orange_silk",    new Color(0.84f, 0.44f, 0.18f, 1f) },
            { "wood_dark",      new Color(0.36f, 0.23f, 0.15f, 1f) },
            { "wood_trim",      new Color(0.46f, 0.30f, 0.19f, 1f) },
            { "ivory_white",    new Color(0.93f, 0.91f, 0.85f, 1f) },
            { "mora_slate",     new Color(0.22f, 0.24f, 0.30f, 1f) },
            { "rose_quartz",    new Color(0.85f, 0.46f, 0.60f, 1f) },
            { "rose_pale",      new Color(0.93f, 0.70f, 0.78f, 1f) },
            { "emerald_silk",   new Color(0.22f, 0.58f, 0.36f, 1f) },
            { "emerald_dark",   new Color(0.13f, 0.38f, 0.23f, 1f) },
            { "ink_black",      new Color(0.08f, 0.08f, 0.10f, 1f) },
        };

        private sealed class CachedMeshData
        {
            public Mesh MainMesh;
            public Mesh HullMesh;
            public List<string> Groups;
            public bool HasTexturedGroup;
        }

        // Pure .NET BCL payload — ZERO UnityEngine / Il2Cpp types touched on background Task.Run threads!
        private sealed class RawSculptedPayload
        {
            public float[] MainVerts;    // vCount * 3
            public float[] MainNormals;  // vCount * 3
            public float[] MainUv1;      // vCount * 2
            public float[] MainUv2;      // vCount * 2
            public int[][] MainSubTris;
            public List<string> Groups;
            public bool HasTexturedGroup;
            public float[] HullVerts;    // vCount * 3 (null if no hull)
            public int[] HullTris;       // null if no hull
        }

        private sealed class PendingParseEntry
        {
            public string CacheKey;
            public string ResourceName;
            public Task<RawSculptedPayload> Task;
        }

        private sealed class PendingTexDecode
        {
            public string TexResourceName;
            public byte[] RawPngBytes;
            public bool MipChain;
        }

        private sealed class EntranceSlotEntry
        {
            public RealmId Realm;
            public GameObject MementoGo;
            public GameObject CoasterGo;
        }

        private static readonly Dictionary<string, CachedMeshData> _meshCache = new Dictionary<string, CachedMeshData>(StringComparer.Ordinal);
        private static readonly Dictionary<string, PendingParseEntry> _asyncParseTasks = new Dictionary<string, PendingParseEntry>(StringComparer.Ordinal);
        private static readonly List<string> _pendingUploadKeys = new List<string>(32);
        private static readonly Queue<PendingTexDecode> _pendingTexDecodes = new Queue<PendingTexDecode>(16);
        private static readonly HashSet<string> _queuedTexKeys = new HashSet<string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Material> _matCache = new Dictionary<string, Material>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Material> _nativeMatCache = new Dictionary<string, Material>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Texture2D> _texCache = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
        private static Material _cachedGlassTemplate;

        private readonly Dictionary<RealmId, GameObject> _sanctumPickups = new Dictionary<RealmId, GameObject>();
        private readonly List<EntranceSlotEntry> _entranceSlots = new List<EntranceSlotEntry>();
        private readonly List<RealmId> _tableRealmsScratch = new List<RealmId>(8);

        private static TravelMementoDisplay _instance;

        private bool _entranceInlayBuilt;
        private GameObject _entranceTableInlayGo;
        private bool _entranceBackpackBuilt;
        private GameObject _entranceBackpackGo;
        private readonly GameObject[] _backpackPatchGos = new GameObject[3];
        private static Mesh _cachedSimonBackpackMesh;
        private static Material[] _cachedSimonBackpackMats;
        private static string[] _cachedSimonBackpackBoneNames;
        private bool _entranceCrestBuilt;
        private GameObject _entranceCrestSeatGo;
        private GameObject _entranceCrestGo;
        private GameObject _entranceCrestCoasterGo;
        private bool _entranceTableBuilt;
        private bool _entrancePreloadsQueued;
        private readonly HashSet<RealmId> _placedEntranceRealms = new HashSet<RealmId>();
        private Vector3 _entranceTableCenter;
        private bool _lastLockedState;
        private bool _lastMementosDisabledState;
        private float _nextEntranceRetryTime;
        private float _nextSanctumScanTime;
        private Transform _cachedSigilRoomsRoot;
        private bool _allSanctumPickupsPlaced;
        private Camera _cachedMainCam;
        private static int _clickableLayer = -2;
        private Transform _stickyTargetTf;
        private Collider _stickyTargetCol;
        private string _stickyHitName;
        private int _stickyLastFrame = -1;
        private Il2CppStructArray<RaycastHit> _hitBuffer;

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
        }

        public static void RefreshMountHollyCrestDisplay()
        {
            if (_instance == null) return;
            _instance._nextEntranceRetryTime = 0f;
            if (_instance._entranceCrestBuilt)
                _instance.SyncEntranceTableSlotVisuals();
        }

        public static void RefreshValetClaspDisplay()
        {
            if (_instance == null) return;
            _instance._nextEntranceRetryTime = 0f;
            if (_instance._entranceBackpackBuilt)
                _instance.SyncEntranceTableSlotVisuals();
        }

        public static void RefreshAllTableDisplays()
        {
            if (_instance == null) return;
            _instance._lastLockedState = SigilManager.SlotsLockedForToday;
            _instance._lastMementosDisabledState = SigilManager.AreMementosDisabledToday;
            if (_instance._entranceTableBuilt || _instance._entranceCrestBuilt || _instance._entranceBackpackBuilt)
                _instance.SyncEntranceTableSlotVisuals();
        }

        public void OnNewDay(int dayNumber)
        {
            ClearSpawnedObjects();
            _entranceInlayBuilt = false;
            _entranceTableInlayGo = null;
            _entranceBackpackBuilt = false;
            _entranceBackpackGo = null;
            for (int i = 0; i < _backpackPatchGos.Length; i++) _backpackPatchGos[i] = null;
            _entranceCrestBuilt = false;
            _entranceCrestSeatGo = null;
            _entranceCrestGo = null;
            _entranceCrestCoasterGo = null;
            _entranceTableBuilt = false;
            _entrancePreloadsQueued = false;
            _placedEntranceRealms.Clear();
            _entranceTableCenter = Vector3.zero;
            _lastLockedState = false;
            _lastMementosDisabledState = false;
            _cachedSigilRoomsRoot = null;
            _allSanctumPickupsPlaced = false;
            _cachedMainCam = null;
            _stickyTargetTf = null;
            _stickyTargetCol = null;
            _stickyHitName = null;
            _stickyLastFrame = -1;
            float now = Time.unscaledTime;
            _nextEntranceRetryTime = now + 0.35f;
            _nextSanctumScanTime = now + 1.35f;
            NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
        }

        public void OnUpdate()
        {
            try
            {
                if (GridManager.Instance == null) return;

                // Drain at most 1 completed background OBJ mesh upload + 1 PNG decode per frame across all modules
                TickAsyncPropUploads(maxMeshUploads: 1, maxTexDecodes: 1);

                float now = Time.unscaledTime;

                // 1. Build the permanent Entrance Hall brass crescent inlay (from Day 1!), Simon's
                //    expedition backpack (once >= 1 memento is acquired), acquired Mementos, and the Crest seat.
                bool needsCrest = !_entranceCrestBuilt && ExpansionSaveState.Current.MountHollyCrestForged;
                bool needsBackpack = !_entranceBackpackBuilt && _entranceInlayBuilt && SigilManager.AcquiredCount() > 0;
                if ((!_entranceInlayBuilt || needsBackpack || !_entranceTableBuilt || needsCrest) && now >= _nextEntranceRetryTime)
                {
                    bool fastProgressive = _entrancePreloadsQueued &&
                        (!_entranceInlayBuilt || needsBackpack || needsCrest || (ExpansionSaveState.IsSlotLoaded && SigilManager.AcquiredCount() > 0));
                    _nextEntranceRetryTime = now + (fastProgressive ? 0.08f :
                        (_entranceInlayBuilt && !needsBackpack && !needsCrest && ExpansionSaveState.IsSlotLoaded && SigilManager.AcquiredCount() == 0 ? 2.0f : 0.45f));
                    TryBuildEntranceHallCrescent();
                }

                // 2. Refresh put-back coaster & backpack visibility whenever the daily draft lock or Red Pawn memento ban changes
                bool disabledNow = SigilManager.AreMementosDisabledToday;
                if ((_entranceTableBuilt || _entranceCrestBuilt || _entranceBackpackBuilt) &&
                    (_lastLockedState != SigilManager.SlotsLockedForToday || _lastMementosDisabledState != disabledNow))
                {
                    _lastLockedState = SigilManager.SlotsLockedForToday;
                    _lastMementosDisabledState = disabledNow;
                    SyncEntranceTableSlotVisuals();
                }

                // 3. Lazily place unacquired Mementos beside Herbert's postcards when underground near Inner Sanctum
                if (!_allSanctumPickupsPlaced && now >= _nextSanctumScanTime)
                {
                    _nextSanctumScanTime = now + 1.85f;
                    var player = ExpansionSceneCache.GetPlayerTransform();
                    if (player != null && player.position.y < -5.0f)
                        TryPopulateSanctumAlcoves();
                }

                // 4. World center-aim hover & click interaction (zero IMGUI, native hand cursor)
                if (MementoFoundShowcase.IsActive || NativeBlueprintUi.HasActiveModal || NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen() || NativeDocumentHelper.IsDocumentOpen() ||
                    (Cursor.lockState == CursorLockMode.None && Cursor.visible) ||
                    BluePrinceFramework.UI.ControllerFocusBlocker.IsBlocked ||
                    BluePrinceFramework.UI.ControllerFocusBlocker.IsVanillaSelectorActive())
                {
                    _stickyTargetTf = null;
                    _stickyTargetCol = null;
                    _stickyHitName = null;
                    NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                    BluePrinceFramework.Interaction.WorldHoverMagnet.ClearTarget(HoverCursorKey);
                    return;
                }

                TickMementoPointer();
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[TravelMementoDisplay] OnUpdate error: {ex.Message}");
            }
        }


        // --------------------------------------------------------------------
        // Part 1: Entrance Hall Round Marble Table Crescent Display
        // --------------------------------------------------------------------
        private void TryBuildEntranceHallCrescent()
        {
            var ehGo = ExpansionSceneCache.GetEntranceHall();
            if (ehGo == null) return;

            // Wait briefly until Entrance Hall's center vase/table colliders and native materials are active
            Transform ehRoot = ehGo.transform;
            Vector3 tableCenter = ResolveEntranceTableCenter(ehRoot, out float tableSurfaceY, out bool surfaceReady);
            if (!surfaceReady) return;

            var master = FindNativeMaterial(ehRoot, "Bequest__MasterMaterial");
            var outline = FindNativeMaterial(ehRoot, "Outline");
            if (master == null) return; // wait a moment for materials to stream

            Transform parent = ehRoot.Find("_CULLABLE") ?? ehRoot;

            // Live-verified Entrance Hall round marble tabletop visual surface sits at Y ≈ 1.087m
            // (the simplified table physics collider sits ~2.5cm lower at ~1.06m, which would bury thin inlays!).
            float visualTopY = Mathf.Max(tableSurfaceY, ehRoot.position.y + 1.087f);

            // Entrance Hall's round marble tabletop (`_Combined Mesh [Clickable - Just Recieve ]`) and every
            // vanilla tabletop letter/trophy/item use Layer 10 ("Clickable"), lit cleanly from overhead by
            // `C - Table Light`. Putting tabletop props on Layer 11 ("Light Layer 1") exposes them to
            // `L1 - Flower Lights`, which casts harsh streaky shadows from `Daisies` that stop dead at the
            // inlay's rim while the marble table beneath stays bright.
            int tableLayer = LayerMask.NameToLayer("Clickable");

            // 1. Always mount the permanent brass & slate crescent inlay on the North (+Z) semicircle from Day 1!
            //    Gives returning players an unmistakable subtle sign on Day 1 while framing the 8 future Memento seats.
            if (!_entranceInlayBuilt)
            {
                _entrancePreloadsQueued = true;
                if (!IsSculptedPropReady(TableInlayResource, 0.0006f))
                    return;

                _entranceTableInlayGo = SpawnSculptedProp(
                    EntranceInlayName,
                    TableInlayResource,
                    parent,
                    new Vector3(tableCenter.x, visualTopY, tableCenter.z),
                    Quaternion.identity,
                    master,
                    outline,
                    outlineThickness: 0.0006f,
                    colliderSize: Vector3.zero,
                    colliderCenter: Vector3.zero,
                    overrideLayer: tableLayer,
                    castShadows: false);

                _entranceTableCenter = new Vector3(tableCenter.x, visualTopY, tableCenter.z);
                _entranceInlayBuilt = _entranceTableInlayGo != null;
                if (_entranceInlayBuilt)
                    ExpansionCore.DebugInfo($"[TravelMementoDisplay] Mounted Entrance Hall brass crescent inlay at ({tableCenter.x:F2}, {visualTopY:F3}, {tableCenter.z:F2}).");
            }

            // 1a. Once Simon has acquired at least one Travel Memento, lean his vanilla expedition backpack
            //     against the North (back) side of the Entrance Hall table with any unlocked Travel Patches stitched on!
            if (!_entranceBackpackBuilt && _entranceInlayBuilt && SigilManager.AcquiredCount() > 0)
            {
                _entrancePreloadsQueued = true;
                PreloadSculptedPropAsync(PatchCoatCheckResource, 0.0004f);
                PreloadSculptedPropAsync(PatchRoom46Resource, 0.0004f);
                PreloadSculptedPropAsync(PatchReddingtonResource, 0.0004f);
                if (IsSculptedPropReady(PatchCoatCheckResource, 0.0004f) &&
                    IsSculptedPropReady(PatchRoom46Resource, 0.0004f) &&
                    IsSculptedPropReady(PatchReddingtonResource, 0.0004f))
                {
                    TryBuildEntranceSimonBackpack(parent, ehRoot, tableCenter, master, outline);
                }
            }

            // 1b. Once the Crest of Mount Holly has been forged, mount its dedicated brass-and-velvet seat
            //     and resting 3D Crest right on the inside of the North crescent (r = 0.280m, clear of both
            //     the central Stone Vase base at r <= 0.10m and the inner crescent rail at r = 0.433m!).
            if (!_entranceCrestBuilt && ExpansionSaveState.Current.MountHollyCrestForged)
            {
                _entrancePreloadsQueued = true;
                PreloadSculptedPropAsync(CoasterResource, 0.0009f);
                PreloadSculptedPropAsync(CrestResource, 0.0010f);
                if (IsSculptedPropReady(CoasterResource, 0.0009f) &&
                    IsSculptedPropReady(CrestResource, 0.0010f))
                {
                    TryBuildEntranceCrestSpot(parent, tableCenter, visualTopY, master, outline);
                }
            }

            if (_entranceTableBuilt) return;

            _tableRealmsScratch.Clear();
            for (int i = 0; i < SigilManager.AllRealms.Length; i++)
            {
                var r = SigilManager.AllRealms[i].Id;
                if (SigilManager.IsAcquired(r) && !SigilManager.IsDiscoveredToday(r))
                    _tableRealmsScratch.Add(r);
            }
            var tableRealms = _tableRealmsScratch;

            if (tableRealms.Count == 0)
            {
                // Do NOT lock _entranceTableBuilt = true here: ExpansionSaveState loads slot data a few frames after
                // Day 0 init (and UnlockAllSigilsForTesting may be enabled), so keep checking cleanly!
                return;
            }

            _entrancePreloadsQueued = true;
            PreloadSculptedPropAsync(CoasterResource, 0.0011f);
            for (int i = 0; i < tableRealms.Count; i++)
            {
                if (!_placedEntranceRealms.Contains(tableRealms[i]))
                    PreloadSculptedPropAsync(MementoResources[tableRealms[i]], 0.0011f);
            }

            if (!IsSculptedPropReady(CoasterResource, 0.0011f))
                return;

            // Arrange each acquired Memento onto its dedicated brass seat ring along the 8-slot North (+Z) crescent!
            // (Matches the 8 brass rings of memento_table_inlay.obj at -83..+83 deg, arcRadius = 0.515m.)
            const float arcRadius = 0.515f;
            const float startDeg = -83.0f;
            const float stepDeg = 166.0f / 7.0f;

            bool allPlaced = true;
            for (int i = 0; i < tableRealms.Count; i++)
            {
                RealmId realm = tableRealms[i];
                if (_placedEntranceRealms.Contains(realm)) continue;

                string resName = MementoResources[realm];
                if (!IsSculptedPropReady(resName, 0.0011f))
                {
                    allPlaced = false;
                    continue;
                }

                int slotIdx = 0;
                for (int rIdx = 0; rIdx < SigilManager.AllRealms.Length; rIdx++)
                {
                    if (SigilManager.AllRealms[rIdx].Id == realm) { slotIdx = rIdx; break; }
                }

                float deg = startDeg + slotIdx * stepDeg;
                float rad = deg * Mathf.Deg2Rad;

                // North (+Z) is 0 deg; curves symmetrically from West (-X) across North (+Z) to East (+X)
                Vector3 radial = new Vector3(Mathf.Sin(rad), 0f, Mathf.Cos(rad));
                // Seat each Memento & brass coaster flush atop the recessed slate inlay bed (visualTopY + 3.8mm)
                Vector3 slotPos = new Vector3(tableCenter.x + radial.x * arcRadius, visualTopY + 0.0038f, tableCenter.z + radial.z * arcRadius);

                // Face radially outward away from the central vase toward the player standing around the table
                Quaternion slotRot = Quaternion.LookRotation(radial, Vector3.up);

                var mementoGo = SpawnSculptedProp(
                    EntranceMementoPrefix + realm,
                    resName,
                    parent,
                    slotPos,
                    slotRot,
                    master,
                    outline,
                    outlineThickness: 0.0011f,
                    colliderSize: new Vector3(0.21f, 0.18f, 0.21f),
                    colliderCenter: new Vector3(0f, 0.075f, 0f),
                    overrideLayer: tableLayer);

                var coasterGo = SpawnSculptedProp(
                    EntranceCoasterPrefix + realm,
                    CoasterResource,
                    parent,
                    slotPos,
                    slotRot,
                    master,
                    outline,
                    outlineThickness: 0.0011f,
                    colliderSize: new Vector3(0.18f, 0.12f, 0.18f),
                    colliderCenter: new Vector3(0f, 0.045f, 0f),
                    overrideLayer: tableLayer,
                    castShadows: false);

                _entranceSlots.Add(new EntranceSlotEntry
                {
                    Realm = realm,
                    MementoGo = mementoGo,
                    CoasterGo = coasterGo
                });
                _placedEntranceRealms.Add(realm);
            }

            _entranceTableCenter = new Vector3(tableCenter.x, visualTopY, tableCenter.z);
            _lastLockedState = SigilManager.SlotsLockedForToday;
            SyncEntranceTableSlotVisuals();
            if (allPlaced)
            {
                _entranceTableBuilt = true;
                ExpansionCore.DebugInfo($"[TravelMementoDisplay] Arranged {tableRealms.Count} Travel Memento(s) onto Entrance Hall crescent rings.");
            }
        }

        private void TryBuildEntranceCrestSpot(Transform parent, Vector3 tableCenter, float visualTopY, Material master, Material outline)
        {
            const float crestRadius = 0.258f;
            Vector3 seatPos = new Vector3(tableCenter.x, visualTopY + 0.0005f, tableCenter.z + crestRadius);
            Vector3 crestPos = new Vector3(tableCenter.x, visualTopY + 0.0040f, tableCenter.z + crestRadius);
            int tableLayer = LayerMask.NameToLayer("Clickable");

            // Dedicated beveled antique-brass & indigo-velvet medallion seat framing the Crest inside the crescent
            _entranceCrestSeatGo = SpawnSculptedProp(
                EntranceCrestSeatName,
                CoasterResource,
                parent,
                seatPos,
                Quaternion.identity,
                master,
                outline,
                outlineThickness: 0.0009f,
                colliderSize: Vector3.zero,
                colliderCenter: Vector3.zero,
                overrideLayer: tableLayer,
                castShadows: false);
            if (_entranceCrestSeatGo != null)
                _entranceCrestSeatGo.transform.localScale = new Vector3(1.50f, 1.0f, 1.50f);

            // Gleaming forged cobalt-steel 3D Crest of Mount Holly resting face-up on its medallion seat
            // (spire points -Z toward vase so it reads right-side up when viewing the crescent from the North edge)
            _entranceCrestGo = SpawnSculptedProp(
                EntranceCrestName,
                CrestResource,
                parent,
                crestPos,
                Quaternion.identity,
                master,
                outline,
                outlineThickness: 0.0010f,
                colliderSize: new Vector3(0.24f, 0.16f, 0.28f),
                colliderCenter: new Vector3(0f, 0.05f, 0f),
                overrideLayer: tableLayer);
            if (_entranceCrestGo != null)
                _entranceCrestGo.transform.localScale = Vector3.one * 0.68f;

            // Put-back trigger collider on the empty medallion seat (active while Crest is carried and drafting hasn't locked)
            var coasterColGo = new GameObject(EntranceCrestCoasterName);
            coasterColGo.transform.SetParent(parent, false);
            coasterColGo.transform.position = seatPos;
            coasterColGo.transform.rotation = Quaternion.identity;
            var bc = coasterColGo.AddComponent<BoxCollider>();
            bc.size = new Vector3(0.18f, 0.12f, 0.18f);
            bc.center = new Vector3(0f, 0.045f, 0f);
            bc.isTrigger = true;
            _entranceCrestCoasterGo = coasterColGo;

            _entranceTableCenter = new Vector3(tableCenter.x, visualTopY, tableCenter.z);
            _entranceCrestBuilt = _entranceCrestGo != null;
            _lastLockedState = SigilManager.SlotsLockedForToday;
            SyncEntranceTableSlotVisuals();
            if (_entranceCrestBuilt)
                ExpansionCore.DebugInfo($"[TravelMementoDisplay] Placed Crest of Mount Holly on Entrance Hall inner-crescent seat at ({crestPos.x:F2}, {crestPos.y:F3}, {crestPos.z:F2}).");
        }

        private static bool TryResolveSimonBackpackAssets(out Mesh mesh, out Material[] mats, out string[] boneNames)
        {
            if (_cachedSimonBackpackMesh != null && _cachedSimonBackpackMats != null && _cachedSimonBackpackMats.Length > 0 && _cachedSimonBackpackMats[0] != null)
            {
                mesh = _cachedSimonBackpackMesh;
                mats = _cachedSimonBackpackMats;
                boneNames = _cachedSimonBackpackBoneNames;
                return true;
            }

            mesh = null;
            mats = null;
            boneNames = null;

            string[] paths =
            {
                "/DAY/Cam Intro 1/Simon Back View New/Simon Carrying luggage_Shot_01_Simon_v02/Simon backpack",
                "/DAY/Cam Intro 1/Simon Back Long Form/Simon Carrying luggage_Shot_01_Simon_v02/Simon backpack",
                "/DAY/Cam Intro 1/Simon Back View New/Simon Back View New_1/Simon Carrying luggage_Shot_01_Simon_v02/Simon backpack",
                "/DAY/Cam Intro 1/Simon Back Long Form/Simon Back View New_1/Simon Carrying luggage_Shot_01_Simon_v02/Simon backpack",
            };

            Transform found = null;
            var dayGo = GameObject.Find("DAY");
            if (dayGo != null)
            {
                Transform dayTf = dayGo.transform;
                for (int i = 0; i < paths.Length; i++)
                {
                    string rel = paths[i].Substring("/DAY/".Length);
                    found = dayTf.Find(rel);
                    if (found != null) break;
                }
            }

            if (found != null)
            {
                var smr = found.GetComponent<SkinnedMeshRenderer>();
                if (smr != null && smr.sharedMesh != null)
                {
                    var srcMats = smr.sharedMaterials;
                    if (srcMats != null && srcMats.Length > 0)
                    {
                        var cloned = new Material[srcMats.Length];
                        for (int i = 0; i < srcMats.Length; i++)
                        {
                            if (srcMats[i] != null)
                            {
                                var m = new Material(srcMats[i]);
                                m.hideFlags = HideFlags.DontUnloadUnusedAsset;
                                cloned[i] = m;
                            }
                        }

                        var srcBones = smr.bones;
                        string[] names = null;
                        if (srcBones != null && srcBones.Length > 0)
                        {
                            names = new string[srcBones.Length];
                            for (int i = 0; i < srcBones.Length; i++)
                                names[i] = srcBones[i] != null ? srcBones[i].name : string.Empty;
                        }

                        _cachedSimonBackpackMesh = smr.sharedMesh;
                        _cachedSimonBackpackMats = cloned;
                        _cachedSimonBackpackBoneNames = names;
                        mesh = _cachedSimonBackpackMesh;
                        mats = _cachedSimonBackpackMats;
                        boneNames = _cachedSimonBackpackBoneNames;
                        return mats[0] != null;
                    }
                }
            }

            return false;
        }

        private static bool ShouldCollapseBackpackBone(int index, string[] boneNames)
        {
            if (boneNames != null && index < boneNames.Length && !string.IsNullOrEmpty(boneNames[index]))
            {
                string n = boneNames[index];
                if (n.StartsWith("DEF-hat", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (n.StartsWith("DEF-bag_strap", StringComparison.OrdinalIgnoreCase))
                    return true;
                return false;
            }
            return index <= 2 || (index >= 4 && index <= 19);
        }

        private static bool IsActiveBackpackBodyBone(int index, string[] boneNames)
        {
            if (boneNames != null && index < boneNames.Length && !string.IsNullOrEmpty(boneNames[index]))
            {
                string n = boneNames[index];
                return n.StartsWith("DEF-bag", StringComparison.OrdinalIgnoreCase) &&
                       !n.StartsWith("DEF-bag_strap", StringComparison.OrdinalIgnoreCase);
            }
            return index == 3 || (index >= 20 && index <= 66);
        }

        private void TryBuildEntranceSimonBackpack(Transform parent, Transform ehRoot, Vector3 tableCenter, Material master, Material outline)
        {
            if (!TryResolveSimonBackpackAssets(out var bpMesh, out var bpMats, out var bpBoneNames))
                return;

            // Lean Simon's live vanilla expedition backpack cleanly against the North (+Z) side of the Entrance Hall
            // marble table pedestal, resting flush on the marble floor with front canvas & leather flap facing +Z.
            var rootGo = new GameObject(EntranceBackpackName);
            rootGo.transform.SetParent(parent, false);
            float floorY = ehRoot.position.y;
            rootGo.transform.position = new Vector3(tableCenter.x, floorY + 0.004f, tableCenter.z + 0.77f);
            // Tilt slightly back (-11 deg around X) so the shoulder straps lean naturally against the table pedestal
            rootGo.transform.rotation = Quaternion.Euler(-11f, 0f, 0f);
            rootGo.transform.localScale = Vector3.one * 2.15f;

            // Clone live vanilla `Simon backpack` SkinnedMeshRenderer + sharedMaterials (body + native outline submesh, zero extracted assets!).
            // Collapse the strapped pith helmet (`DEF-hat_main*`) and dangling waist cords (`DEF-bag_strap_*`) via a zero-scale interior bone
            // while holding all bag body/pocket/handle bones (`DEF-bag_main`, `DEF-bag_pocket_*`, `DEF-bag_handle*`) at exact rest pose (`inv(bindpose)`).
            // Kept body bounds at 100x scale (Z-up): X[-0.167..0.167], Y[-0.095..0.236] (cy=0.0706), Z[0.8850..1.2927] (minZ=0.8850, H=0.408m).
            // Rotation (-90, 180, 0) maps (x, y, z) -> (-x, z, y), so localPosition (0, -0.8850, -0.0706) centers X/Z and grounds bottom flush at Y=0.
            int lightLayer = LayerMask.NameToLayer("Light Layer 1");
            var meshGo = new GameObject("SimonBackpackMesh");
            meshGo.layer = lightLayer >= 0 ? lightLayer : 9;
            meshGo.transform.SetParent(rootGo.transform, false);
            meshGo.transform.localPosition = new Vector3(0f, -0.8850f, -0.0706f);
            meshGo.transform.localRotation = Quaternion.Euler(-90f, 180f, 0f);
            meshGo.transform.localScale = Vector3.one * 100f;

            var bindposes = bpMesh.bindposes;
            int boneCount = bindposes != null ? bindposes.Length : 0;
            if (boneCount > 0)
            {
                var collapsedGo = new GameObject("CollapsedBone");
                collapsedGo.transform.SetParent(meshGo.transform, false);
                collapsedGo.transform.localPosition = new Vector3(0f, 0.0010f, 0.0108f);
                collapsedGo.transform.localRotation = Quaternion.identity;
                collapsedGo.transform.localScale = Vector3.zero;

                var unusedGo = new GameObject("UnusedBone");
                unusedGo.transform.SetParent(meshGo.transform, false);
                unusedGo.transform.localPosition = Vector3.zero;
                unusedGo.transform.localRotation = Quaternion.identity;
                unusedGo.transform.localScale = Vector3.one;

                var rigBones = new Transform[boneCount];
                for (int i = 0; i < boneCount; i++)
                {
                    if (ShouldCollapseBackpackBone(i, bpBoneNames))
                    {
                        rigBones[i] = collapsedGo.transform;
                    }
                    else if (IsActiveBackpackBodyBone(i, bpBoneNames))
                    {
                        Matrix4x4 inv = bindposes[i].inverse;
                        var bGo = new GameObject($"BpBone_{i}");
                        bGo.transform.SetParent(meshGo.transform, false);
                        bGo.transform.localPosition = new Vector3(inv.m03, inv.m13, inv.m23);
                        Vector3 fwd = new Vector3(inv.m02, inv.m12, inv.m22);
                        Vector3 up = new Vector3(inv.m01, inv.m11, inv.m21);
                        bGo.transform.localRotation = (fwd.sqrMagnitude > 1e-8f && up.sqrMagnitude > 1e-8f)
                            ? Quaternion.LookRotation(fwd, up)
                            : Quaternion.identity;
                        bGo.transform.localScale = Vector3.one;
                        rigBones[i] = bGo.transform;
                    }
                    else
                    {
                        rigBones[i] = unusedGo.transform;
                    }
                }

                var smr = meshGo.AddComponent<SkinnedMeshRenderer>();
                smr.sharedMesh = bpMesh;
                smr.sharedMaterials = bpMats;
                smr.rootBone = meshGo.transform;
                smr.bones = rigBones;
                smr.localBounds = new Bounds(new Vector3(0f, 0.0007f, 0.0109f), new Vector3(0.0050f, 0.0050f, 0.0060f));
                smr.updateWhenOffscreen = false;
                smr.shadowCastingMode = ShadowCastingMode.On;
                smr.receiveShadows = true;
            }
            else
            {
                meshGo.AddComponent<MeshFilter>().sharedMesh = bpMesh;
                var mr = meshGo.AddComponent<MeshRenderer>();
                mr.sharedMaterials = bpMats;
                mr.shadowCastingMode = ShadowCastingMode.On;
                mr.receiveShadows = true;
            }

            // Generous trigger collider wrapping the hatless backpack for hand-cursor hover & capacity inspection
            var bc = rootGo.AddComponent<BoxCollider>();
            bc.isTrigger = true;
            bc.center = new Vector3(0f, 0.21f, 0.01f);
            bc.size = new Vector3(0.36f, 0.42f, 0.34f);

            // Embroidered Travel Patches stitched onto the hatless backpack's front canvas & brown leather top flap:
            //   0 = Safehouse Royal Museum Shield Patch (center upper green canvas between the twin straps)
            //   1 = Room 46 Eight Realms Circle Patch (upper-left of the brown leather top flap)
            //   2 = Reddington Alpine Badge Patch (upper-right of the brown leather top flap)
            string[] patchRes = { PatchCoatCheckResource, PatchRoom46Resource, PatchReddingtonResource };
            Vector3[] patchPos =
            {
                new Vector3( 0.000f, 0.214f, 0.098f),
                new Vector3(-0.042f, 0.312f, 0.056f),
                new Vector3( 0.042f, 0.312f, 0.056f),
            };
            Vector3[] patchEuler =
            {
                new Vector3(72f,  0f,  0f),
                new Vector3(64f, -6f, -2f),
                new Vector3(64f,  6f,  2f),
            };
            float[] patchScales = { 0.48f, 0.44f, 0.44f };

            for (int i = 0; i < 3; i++)
            {
                var pGo = SpawnSculptedPropLocal(
                    $"CotR_BackpackPatch_{i}",
                    patchRes[i],
                    rootGo.transform,
                    patchPos[i],
                    Quaternion.Euler(patchEuler[i]),
                    master,
                    outline,
                    outlineThickness: 0.0004f,
                    colliderSize: Vector3.zero,
                    colliderCenter: Vector3.zero);
                if (pGo != null)
                {
                    pGo.transform.localScale = Vector3.one * patchScales[i];
                    _backpackPatchGos[i] = pGo;
                }
            }

            _entranceBackpackGo = rootGo;
            _entranceBackpackBuilt = true;
            SyncEntranceTableSlotVisuals();
            ExpansionCore.DebugInfo($"[TravelMementoDisplay] Leaned hatless Simon backpack (2.15x) against Entrance Hall table at ({rootGo.transform.position.x:F2}, {rootGo.transform.position.y:F3}, {rootGo.transform.position.z:F2}).");
        }

        private static string FormatBackpackCapacityMessage()
        {
            int maxSlots = SigilManager.MaxActiveSlots();
            int carried = SigilManager.MorningCarriedCount();
            return carried >= maxSlots
                ? "Looks like it's full."
                : "Looks like it could hold another keepsake.";
        }

        internal static void RefreshAfterQuickLoad()
        {
            if (_instance == null) return;
            _instance.SyncEntranceTableSlotVisuals();
            _instance._allSanctumPickupsPlaced = false;
            _instance._nextEntranceRetryTime = 0f;
        }

        private void SyncEntranceTableSlotVisuals()
        {
            bool locked = SigilManager.SlotsLockedForToday || SigilManager.AreMementosDisabledToday;
            for (int i = 0; i < _entranceSlots.Count; i++)
            {
                var slot = _entranceSlots[i];
                bool carried = SigilManager.IsEquipped(slot.Realm);
                if (slot.MementoGo != null) slot.MementoGo.SetActive(!carried);
                if (slot.CoasterGo != null) slot.CoasterGo.SetActive(carried && !locked);
            }

            if (_entranceBackpackBuilt && _entranceBackpackGo != null)
            {
                // Show Simon's backpack once a first memento is acquired; hide once drafting begins (on Simon's back!)
                bool showBag = SigilManager.AcquiredCount() > 0 && !locked;
                _entranceBackpackGo.SetActive(showBag);
                if (showBag)
                {
                    if (_backpackPatchGos[0] != null)
                        _backpackPatchGos[0].SetActive(ExpansionSaveState.Current.ValetClaspCoatCheckUnlocked);
                    if (_backpackPatchGos[1] != null)
                        _backpackPatchGos[1].SetActive(ExpansionSaveState.Current.ValetClaspRoom46Unlocked);
                    if (_backpackPatchGos[2] != null)
                        _backpackPatchGos[2].SetActive(ExpansionSaveState.Current.ReddingtonValetMementoSlotUnlocked);
                }
            }

            if (_entranceCrestBuilt)
            {
                bool forged = ExpansionSaveState.Current.MountHollyCrestForged;
                bool carried = SigilManager.IsMountHollyCrestEquipped();
                bool canReturn = forged && carried && !locked && !SigilManager.IsMountHollyCrestForgedToday();
                if (_entranceCrestSeatGo != null) _entranceCrestSeatGo.SetActive(forged);
                if (_entranceCrestGo != null) _entranceCrestGo.SetActive(forged && !carried);
                if (_entranceCrestCoasterGo != null) _entranceCrestCoasterGo.SetActive(canReturn);
            }
        }

        private static Vector3 ResolveEntranceTableCenter(Transform ehRoot, out float surfaceY, out bool ready)
        {
            // Verified ground truth from level2: Entrance Hall center table is centered at (35.00, 1.07, 15.00)
            Vector3 center = ehRoot.position;
            surfaceY = ehRoot.position.y + 1.075f;
            ready = false;

            // Refine center & exact tabletop height from the real central Stone Vase / Daisies if loaded
            var renderers = ehRoot.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                string n = r.gameObject.name ?? "";
                if (n.IndexOf("Stone Vase", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (r.bounds.size.sqrMagnitude > 0.01f)
                    {
                        center = new Vector3(r.bounds.center.x, ehRoot.position.y, r.bounds.center.z);
                        surfaceY = r.bounds.min.y;
                        ready = true;
                        break;
                    }
                }
            }

            // Confirm via downward physics raycast onto the round tabletop (Z = center.z + 0.50m)
            if (TrySnapDownToTable(new Vector3(center.x, surfaceY, center.z + 0.50f), surfaceY, out float hitY))
            {
                surfaceY = hitY;
                ready = true;
            }
            else if (renderers.Length > 10)
            {
                ready = true;
            }

            return center;
        }

        private static bool TrySnapDownToTable(Vector3 pos, float expectedY, out float snappedY)
        {
            snappedY = expectedY;
            Vector3 origin = new Vector3(pos.x, expectedY + 0.30f, pos.z);
            if (Physics.Raycast(origin, Vector3.down, out var hit, 0.65f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                if (Mathf.Abs(hit.point.y - expectedY) <= 0.14f)
                {
                    snappedY = hit.point.y + 0.002f;
                    return true;
                }
            }
            return false;
        }

        // --------------------------------------------------------------------
        // Part 2: Inner Sanctum Alcove Pickups (Next to Herbert's Postcards!)
        // --------------------------------------------------------------------
        private void TryPopulateSanctumAlcoves()
        {
            if (_cachedSigilRoomsRoot == null)
            {
                // Direct O(depth) lookup under /UNDERGROUND — avoids 50,000-Transform Resources.FindObjectsOfTypeAll scans!
                var ug = ExpansionSceneCache.GetUndergroundRoot();
                if (ug != null)
                {
                    _cachedSigilRoomsRoot = ug.transform.Find("INNER SANCTUM/SIGIL ROOMS")
                        ?? ug.transform.Find("SIGIL ROOMS")
                        ?? GameBridge.FindDeep(ug.transform, "SIGIL ROOMS");
                }
                if (_cachedSigilRoomsRoot == null)
                {
                    var direct = GameObject.Find("SIGIL ROOMS");
                    if (direct != null) _cachedSigilRoomsRoot = direct.transform;
                }
            }
            var sigilRoomsRoot = _cachedSigilRoomsRoot;
            if (sigilRoomsRoot == null) return;

            Material master = null;
            Material outline = null;
            bool anyUnplaced = false;

            for (int i = 0; i < SigilManager.AllRealms.Length; i++)
            {
                RealmId realm = SigilManager.AllRealms[i].Id;

                // Remove any already-acquired memento from its Sanctum alcove
                if (SigilManager.IsAcquired(realm))
                {
                    if (_sanctumPickups.TryGetValue(realm, out var oldGo))
                    {
                        if (oldGo != null) Object.Destroy(oldGo);
                        _sanctumPickups.Remove(realm);
                    }
                    continue;
                }

                if (_sanctumPickups.TryGetValue(realm, out var existing) && existing != null)
                    continue;

                anyUnplaced = true;

                if (!SanctumRoomNames.TryGetValue(realm, out string roomObjName)) continue;
                Transform roomTf = sigilRoomsRoot.Find(roomObjName);
                if (roomTf == null) continue;

                Transform alcove = GameBridge.FindDeep(roomTf, "ALCOVE REVEAL (cull)");
                if (alcove == null) continue;

                if (master == null) master = FindNativeMaterial(alcove, "Bequest__MasterMaterial");
                if (outline == null) outline = FindNativeMaterial(alcove, "Outline");
                if (master == null) continue;

                // Verified identical across all 8 Sanctum rooms in level2:
                //   Foyer Wall Table = lp(8.78, 0.06, -7.53), tabletop Y = 0.71, POSTCARD = lp(8.58..8.65, 0.71, -7.49..-7.64)
                // Place the Travel Memento cleanly to the LEFT of Herbert's postcard on the open white marble space,
                // rotated -90 deg around Y so its front (+Z) faces -X straight toward the player!
                Vector3 localPos = new Vector3(8.56f, 0.712f, -7.28f);
                Quaternion localRot = Quaternion.Euler(0f, -90f, 0f);

                string resName = MementoResources[realm];
                if (!IsSculptedPropReady(resName, 0.0011f))
                    continue;

                var pickupGo = SpawnSculptedPropLocal(
                    SanctumPrefix + realm,
                    resName,
                    alcove,
                    localPos,
                    localRot,
                    master,
                    outline,
                    outlineThickness: 0.0011f,
                    colliderSize: new Vector3(0.24f, 0.16f, 0.24f),
                    colliderCenter: new Vector3(0f, 0.06f, 0f));

                if (pickupGo != null)
                {
                    _sanctumPickups[realm] = pickupGo;
                    ExpansionCore.DebugInfo($"[TravelMementoDisplay] Placed {realm} Travel Memento beside postcard in '{roomObjName}'.");
                }
            }

            // Once every unacquired Sanctum alcove has its pickup placed, stop polling for the rest of the day
            if (!anyUnplaced)
            {
                _allSanctumPickupsPlaced = true;
            }
            else
            {
                bool allReady = true;
                for (int i = 0; i < SigilManager.AllRealms.Length; i++)
                {
                    RealmId realm = SigilManager.AllRealms[i].Id;
                    if (!SigilManager.IsAcquired(realm) && (!_sanctumPickups.TryGetValue(realm, out var g) || g == null))
                    {
                        allReady = false;
                        break;
                    }
                }
                if (allReady) _allSanctumPickupsPlaced = true;
            }
        }

        // --------------------------------------------------------------------
        // World Center-Aim Pointer Interaction (Native Hand Cursor + Direct Click)
        // --------------------------------------------------------------------
        private bool IsNearAnyMementoTarget(Vector3 camPos)
        {
            // Fast O(1) distance gate: avoid Physics.RaycastAll & string marshaling everywhere else in the manor!
            if ((_entranceTableBuilt && _entranceSlots.Count > 0) || _entranceCrestBuilt || _entranceBackpackBuilt)
            {
                float dx = camPos.x - _entranceTableCenter.x;
                float dy = camPos.y - _entranceTableCenter.y;
                float dz = camPos.z - _entranceTableCenter.z;
                if (dx * dx + dy * dy + dz * dz <= 30.25f) // <= 5.5m from Entrance Hall center table
                    return true;
            }

            if (_sanctumPickups.Count > 0 && camPos.y < -5.0f)
            {
                foreach (var kv in _sanctumPickups)
                {
                    var go = kv.Value;
                    if (go == null || !go.activeInHierarchy) continue;
                    if ((camPos - go.transform.position).sqrMagnitude <= 30.25f)
                        return true;
                }
            }

            return false;
        }

        private void TickMementoPointer()
        {
            if (!_entranceTableBuilt && !_entranceCrestBuilt && !_entranceBackpackBuilt && _sanctumPickups.Count == 0)
            {
                NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                return;
            }

            if (_cachedMainCam == null)
                _cachedMainCam = ExpansionSceneCache.GetFirstPersonCamera();
            var cam = _cachedMainCam;
            if (cam == null || !cam.isActiveAndEnabled)
            {
                _stickyTargetTf = null;
                _stickyTargetCol = null;
                _stickyHitName = null;
                NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                BluePrinceFramework.Interaction.WorldHoverMagnet.ClearTarget(HoverCursorKey);
                return;
            }

            Vector3 camPos = cam.transform.position;
            if (!IsNearAnyMementoTarget(camPos))
            {
                NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                BluePrinceFramework.Interaction.WorldHoverMagnet.ClearTarget(HoverCursorKey);
                return;
            }

            // Use RaycastNonAlloc so invisible Entrance Hall / Sanctum room triggers (`Starting Trigger`,
            // `Audio External Collider`, `Audio Reverb Zone`, `Trophy Check`) NEVER block aiming at Mementos!
            Ray ray = cam.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
            if (_clickableLayer == -2)
                _clickableLayer = LayerMask.NameToLayer("Clickable");

            Transform target = null;
            Collider targetCol = null;
            string hitName = null;
            Vector3 bestHitPoint = Vector3.zero;
            float bestMementoDist = float.MaxValue;
            float closestOtherClickableDist = float.MaxValue;

            if (_hitBuffer == null)
                _hitBuffer = new Il2CppStructArray<RaycastHit>(32);

            int hitCount = Physics.RaycastNonAlloc(ray, _hitBuffer, 4.2f, ~0, QueryTriggerInteraction.Collide);
            bool usedSpherePass = false;
            for (int pass = 0; pass < 2; pass++)
            {
                if (pass == 1)
                {
                    if (target != null || !BluePrinceFramework.Interaction.ExpansionInputService.IsControllerActive())
                        break;
                    hitCount = Physics.SphereCastNonAlloc(ray, 0.24f, _hitBuffer, 4.2f, ~0, QueryTriggerInteraction.Collide);
                    closestOtherClickableDist = float.MaxValue;
                    usedSpherePass = true;
                }
                if (hitCount <= 0) continue;

                for (int i = 0; i < hitCount; i++)
                {
                    var col = _hitBuffer[i].collider;
                    if (col == null) continue;
                    float d = _hitBuffer[i].distance;

                    Transform matchedTf = null;
                    string matchedName = null;
                    for (var t = col.transform; t != null; t = t.parent)
                    {
                        string n = t.name ?? "";
                        if (n.StartsWith(SanctumPrefix, StringComparison.Ordinal) ||
                            n.StartsWith(EntranceMementoPrefix, StringComparison.Ordinal) ||
                            n.StartsWith(EntranceCoasterPrefix, StringComparison.Ordinal) ||
                            string.Equals(n, EntranceCrestName, StringComparison.Ordinal) ||
                            string.Equals(n, EntranceCrestCoasterName, StringComparison.Ordinal) ||
                            string.Equals(n, EntranceBackpackName, StringComparison.Ordinal))
                        {
                            matchedTf = t;
                            matchedName = n;
                            break;
                        }
                    }

                    if (matchedTf != null)
                    {
                        if (d < bestMementoDist)
                        {
                            bestMementoDist = d;
                            bestHitPoint = _hitBuffer[i].point;
                            target = matchedTf;
                            targetCol = col;
                            hitName = matchedName;
                        }
                    }
                    else
                    {
                        if (!usedSpherePass && _clickableLayer >= 0 && col.gameObject.layer == _clickableLayer && d < closestOtherClickableDist)
                            closestOtherClickableDist = d;
                    }
                }
            }

            // Controller sticky hysteresis: keep the last hovered memento/backpack locked until
            // the player looks or walks far enough away (matching vanilla ClickableRaycaster).
            bool usedStickyFallback = false;
            if (target == null &&
                BluePrinceFramework.Interaction.ExpansionInputService.IsControllerActive() &&
                _stickyTargetTf != null && _stickyTargetCol != null &&
                (Time.frameCount - _stickyLastFrame) <= 3 &&
                _stickyTargetCol.enabled && _stickyTargetCol.gameObject.activeInHierarchy)
            {
                Vector3 anchor = BluePrinceFramework.Interaction.WorldHoverMagnet.ComputeCursorAnchorPoint(_stickyTargetCol);
                Vector3 toAnchor = anchor - camPos;
                float dist = toAnchor.magnitude;
                float ang = dist > 0.001f ? Vector3.Angle(cam.transform.forward, toAnchor) : 180f;
                if (dist >= 0.05f && dist <= 3.95f && ang <= BluePrinceFramework.Interaction.WorldHoverMagnet.ControllerStickyReleaseAngleDeg)
                {
                    target = _stickyTargetTf;
                    targetCol = _stickyTargetCol;
                    hitName = _stickyHitName;
                    bestMementoDist = dist;
                    bestHitPoint = anchor;
                    closestOtherClickableDist = float.MaxValue;
                    usedSpherePass = true;
                    usedStickyFallback = true;
                }
            }

            if (target == null)
            {
                _stickyTargetTf = null;
                _stickyTargetCol = null;
                _stickyHitName = null;
                NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                BluePrinceFramework.Interaction.WorldHoverMagnet.ClearTarget(HoverCursorKey);
                return;
            }

            bool isBackpack = string.Equals(hitName, EntranceBackpackName, StringComparison.Ordinal);
            bool isEntranceTarget =
                isBackpack ||
                hitName.StartsWith(EntranceMementoPrefix, StringComparison.Ordinal) ||
                hitName.StartsWith(EntranceCoasterPrefix, StringComparison.Ordinal) ||
                string.Equals(hitName, EntranceCrestName, StringComparison.Ordinal) ||
                string.Equals(hitName, EntranceCrestCoasterName, StringComparison.Ordinal);

            if (isEntranceTarget)
            {
                if (SigilManager.AreMementosDisabledToday)
                {
                    _stickyTargetTf = null;
                    _stickyTargetCol = null;
                    NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                    BluePrinceFramework.Interaction.WorldHoverMagnet.ClearTarget(HoverCursorKey);
                    return;
                }

                // Never let clicks on closer vanilla tabletop objects (Allowance Envelope, letters, trophies)
                // fall through and trigger a memento or the backpack behind them.
                if (closestOtherClickableDist < bestMementoDist)
                {
                    _stickyTargetTf = null;
                    _stickyTargetCol = null;
                    NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                    BluePrinceFramework.Interaction.WorldHoverMagnet.ClearTarget(HoverCursorKey);
                    return;
                }

                // Block rays that pass through the solid marble tabletop or central pedestal before reaching
                // Simon's backpack leaning on the North side of the table.
                if (isBackpack && IsRayBlockedByEntranceTable(ray, bestMementoDist))
                {
                    _stickyTargetTf = null;
                    _stickyTargetCol = null;
                    NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                    BluePrinceFramework.Interaction.WorldHoverMagnet.ClearTarget(HoverCursorKey);
                    return;
                }

                // Entrance Hall's center table is enclosed by a tall invisible solid Cylinder collider
                // (`_COLLIDERS/Cylinder`, r=0.84m, top Y=2.39m) that wraps all mementos at r=0.515m.
                // Require the player camera to be inside the Entrance Hall and within arm's reach
                // rather than rejecting on that invisible table-blocker cylinder.
                bool insideEntranceHall =
                    Mathf.Abs(camPos.x - _entranceTableCenter.x) <= 4.85f &&
                    Mathf.Abs(camPos.z - _entranceTableCenter.z) <= 4.85f &&
                    Mathf.Abs(camPos.y - _entranceTableCenter.y) <= 2.5f;

                float maxEntranceDist = usedSpherePass ? 3.95f : 3.6f;
                if (!insideEntranceHall || bestMementoDist > maxEntranceDist)
                {
                    _stickyTargetTf = null;
                    _stickyTargetCol = null;
                    NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                    BluePrinceFramework.Interaction.WorldHoverMagnet.ClearTarget(HoverCursorKey);
                    return;
                }
            }
            else if (!usedStickyFallback && hitCount > 0)
            {
                // Still respect solid closed walls/doors (like sealed Sanctum walls/doors) while ignoring
                // enclosing tabletop BoxColliders such as `ALCOVE REVEAL (cull)/alcoveCOLLIDERS` (2.24m solid box
                // wrapping the white marble display table and the Sanctum memento).
                Vector3 targetCenter = targetCol != null ? targetCol.bounds.center : target.position;
                for (int i = 0; i < hitCount; i++)
                {
                    var ocol = _hitBuffer[i].collider;
                    if (ocol == null || ocol == targetCol || ocol.isTrigger || ocol.gameObject.layer == 2)
                        continue;
                    if (_hitBuffer[i].distance + 0.14f >= bestMementoDist)
                        continue;
                    if (ocol.TryCast<BoxCollider>() != null &&
                        (ocol.bounds.Contains(bestHitPoint) || ocol.bounds.Contains(targetCenter)))
                        continue;

                    _stickyTargetTf = null;
                    _stickyTargetCol = null;
                    NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                    BluePrinceFramework.Interaction.WorldHoverMagnet.ClearTarget(HoverCursorKey);
                    return;
                }
            }

            _stickyTargetTf = target;
            _stickyTargetCol = targetCol;
            _stickyHitName = hitName;
            _stickyLastFrame = Time.frameCount;

            NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, true);
            if (targetCol != null)
                BluePrinceFramework.Interaction.WorldHoverMagnet.SetActiveTarget(HoverCursorKey, targetCol);
            else
                BluePrinceFramework.Interaction.WorldHoverMagnet.SetActiveTarget(HoverCursorKey, target.gameObject, target.position);

            if (!Input.GetMouseButtonDown(0) && !Input.GetKeyDown(KeyCode.E) && !BluePrinceFramework.Interaction.ExpansionInputService.IsWorldInteractDown())
                return;

            // 1. Inner Sanctum first-time discovery pickup -> Native 3D "You Found" spinning showcase!
            if (hitName.StartsWith(SanctumPrefix, StringComparison.Ordinal))
            {
                string realmStr = hitName.Substring(SanctumPrefix.Length);
                if (Enum.TryParse(realmStr, true, out RealmId realm))
                {
                    NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                    SigilManager.TryAcquireFromSanctum(realm);

                    if (_sanctumPickups.TryGetValue(realm, out var go))
                    {
                        if (go != null) Object.Destroy(go);
                        _sanctumPickups.Remove(realm);
                    }

                    // Present the authentic 3D spinning "You Found" showcase right over the live world!
                    if (!MementoFoundShowcase.Show(realm, isFirstSanctumDiscovery: true))
                        SigilUiController.OpenSigilInspect(realm, newlyDiscoveredInSanctum: true);
                }
                return;
            }

            // 2. Entrance Hall crescent table pickup -> Crisp Wind-Up-Key-style 3D spinning pickup showcase!
            if (hitName.StartsWith(EntranceMementoPrefix, StringComparison.Ordinal))
            {
                string realmStr = hitName.Substring(EntranceMementoPrefix.Length);
                if (Enum.TryParse(realmStr, true, out RealmId realm))
                {
                    if (SigilManager.TryPickFromEntranceTable(realm, out _))
                    {
                        NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                        SyncEntranceTableSlotVisuals();
                        MementoFoundShowcase.Show(realm, isFirstSanctumDiscovery: false);
                    }
                    else
                    {
                        NativeItemFoundShowcase.PlaySoftClickSound();
                    }
                }
                return;
            }

            // 2b. Entrance Hall Crest of Mount Holly pickup -> Native 3D spinning pickup showcase!
            if (string.Equals(hitName, EntranceCrestName, StringComparison.Ordinal))
            {
                if (SigilManager.TryPickMountHollyCrestFromEntranceTable(out _))
                {
                    NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                    SyncEntranceTableSlotVisuals();
                    MementoFoundShowcase.ShowMountHollyCrest(isFirstDiscovery: false);
                }
                else
                {
                    NativeItemFoundShowcase.PlaySoftClickSound();
                }
                return;
            }

            // 2c. Entrance Hall Simon's Backpack inspection -> native bottom-screen remaining capacity note!
            if (string.Equals(hitName, EntranceBackpackName, StringComparison.Ordinal))
            {
                MementoFoundShowcase.PlayPutBackSound();
                GameBridge.ShowMessage(FormatBackpackCapacityMessage(), 3.6f);
                return;
            }

            // 3b. Entrance Hall Crest of Mount Holly put-back (before drafting begins)
            if (string.Equals(hitName, EntranceCrestCoasterName, StringComparison.Ordinal))
            {
                if (SigilManager.TryReturnMountHollyCrestToEntranceTable(out _))
                {
                    SyncEntranceTableSlotVisuals();
                    MementoFoundShowcase.PlayPutBackSound();
                }
                else
                {
                    NativeItemFoundShowcase.PlaySoftClickSound();
                }
                return;
            }

            // 3. Entrance Hall brass coaster put-back (before drafting begins) -> quiet tactile click, no HUD noise
            if (hitName.StartsWith(EntranceCoasterPrefix, StringComparison.Ordinal))
            {
                string realmStr = hitName.Substring(EntranceCoasterPrefix.Length);
                if (Enum.TryParse(realmStr, true, out RealmId realm))
                {
                    if (SigilManager.TryReturnToEntranceTable(realm, out _))
                    {
                        SyncEntranceTableSlotVisuals();
                        MementoFoundShowcase.PlayPutBackSound();
                    }
                    else
                    {
                        NativeItemFoundShowcase.PlaySoftClickSound();
                    }
                }
            }
        }

        private bool IsRayBlockedByEntranceTable(Ray ray, float targetDist)
        {
            const float tabletopRadiusSq = 0.86f * 0.86f; // matches _COLLIDERS/Cylinder r=0.84m + 2cm rim margin
            const float pedestalRadiusSq = 0.52f * 0.52f; // central marble pedestal column below tabletop
            float tableTopY = _entranceTableCenter.y;

            // 1. Horizontal tabletop disk intersection
            if (Mathf.Abs(ray.direction.y) > 0.0001f)
            {
                float tPlane = (tableTopY - ray.origin.y) / ray.direction.y;
                if (tPlane > 0f && tPlane < targetDist)
                {
                    float px = ray.origin.x + ray.direction.x * tPlane - _entranceTableCenter.x;
                    float pz = ray.origin.z + ray.direction.z * tPlane - _entranceTableCenter.z;
                    if (px * px + pz * pz <= tabletopRadiusSq)
                        return true;
                }
            }

            // 2. Vertical central pedestal cylinder intersection (y <= tableTopY)
            float ox = ray.origin.x - _entranceTableCenter.x;
            float oz = ray.origin.z - _entranceTableCenter.z;
            float dx = ray.direction.x;
            float dz = ray.direction.z;
            float a = dx * dx + dz * dz;
            if (a > 0.00001f)
            {
                float b = 2f * (ox * dx + oz * dz);
                float c = ox * ox + oz * oz - pedestalRadiusSq;
                float disc = b * b - 4f * a * c;
                if (disc >= 0f)
                {
                    float sqrtDisc = Mathf.Sqrt(disc);
                    float tNear = (-b - sqrtDisc) / (2f * a);
                    float tFar = (-b + sqrtDisc) / (2f * a);
                    float tHit = tNear > 0f ? tNear : (tFar > 0f ? tFar : -1f);
                    if (tHit > 0f && tHit < targetDist)
                    {
                        float hitY = ray.origin.y + ray.direction.y * tHit;
                        if (hitY <= tableTopY)
                            return true;
                    }
                }
            }

            return false;
        }

        private void ClearSpawnedObjects()
        {
            if (_entranceTableInlayGo != null)
            {
                Object.Destroy(_entranceTableInlayGo);
                _entranceTableInlayGo = null;
            }
            if (_entranceBackpackGo != null)
            {
                Object.Destroy(_entranceBackpackGo);
                _entranceBackpackGo = null;
            }
            for (int i = 0; i < _backpackPatchGos.Length; i++)
                _backpackPatchGos[i] = null;
            if (_entranceCrestSeatGo != null)
            {
                Object.Destroy(_entranceCrestSeatGo);
                _entranceCrestSeatGo = null;
            }
            if (_entranceCrestGo != null)
            {
                Object.Destroy(_entranceCrestGo);
                _entranceCrestGo = null;
            }
            if (_entranceCrestCoasterGo != null)
            {
                Object.Destroy(_entranceCrestCoasterGo);
                _entranceCrestCoasterGo = null;
            }

            foreach (var kv in _sanctumPickups)
                if (kv.Value != null) Object.Destroy(kv.Value);
            _sanctumPickups.Clear();

            for (int i = 0; i < _entranceSlots.Count; i++)
            {
                if (_entranceSlots[i].MementoGo != null) Object.Destroy(_entranceSlots[i].MementoGo);
                if (_entranceSlots[i].CoasterGo != null) Object.Destroy(_entranceSlots[i].CoasterGo);
            }
            _entranceSlots.Clear();
        }

        // --------------------------------------------------------------------
        // Embedded Wavefront OBJ Spawner + Native Bequest Cel & Outline Dressing
        // --------------------------------------------------------------------
        internal static bool TryGetMementoResource(RealmId realm, out string resourceName) =>
            MementoResources.TryGetValue(realm, out resourceName);

        internal static GameObject SpawnEmbeddedPropForShowcase(
            string objResourceName,
            Transform parent,
            int layer,
            float outlineThickness,
            out Bounds localBounds)
        {
            localBounds = new Bounds(Vector3.zero, Vector3.one * 0.12f);
            if (string.IsNullOrEmpty(objResourceName))
                return null;

            var master = FindNativeMaterial(null, "Bequest__MasterMaterial");
            var outline = FindNativeMaterial(null, "Outline");
            var data = LoadCachedMesh(objResourceName, outlineThickness);
            if (data == null || data.MainMesh == null)
                return null;

            localBounds = data.MainMesh.bounds;
            var root = new GameObject("CotR_ShowcaseProp_" + Path.GetFileNameWithoutExtension(objResourceName));
            root.layer = layer;
            root.transform.SetParent(parent, false);
            root.transform.localPosition = Vector3.zero;
            root.transform.localRotation = Quaternion.identity;
            root.transform.localScale = Vector3.one;

            AttachVisualAndCollider(root, objResourceName, data, master, outline, Vector3.zero, Vector3.zero, overrideLayer: layer);
            return root;
        }

        internal static GameObject SpawnSculptedProp(
            string goName,
            string resourceName,
            Transform parent,
            Vector3 worldPos,
            Quaternion worldRot,
            Material master,
            Material outline,
            float outlineThickness,
            Vector3 colliderSize,
            Vector3 colliderCenter,
            float skipFacesAboveY = float.PositiveInfinity,
            string skipMaterial = null,
            int overrideLayer = -1,
            bool castShadows = true)
        {
            var data = LoadCachedMesh(resourceName, outlineThickness, skipFacesAboveY, skipMaterial);
            if (data == null || data.MainMesh == null) return null;

            var root = new GameObject(goName);
            root.transform.SetParent(parent, false);
            root.transform.position = worldPos;
            root.transform.rotation = worldRot;
            AttachVisualAndCollider(root, resourceName, data, master, outline, colliderSize, colliderCenter, overrideLayer, castShadows);
            return root;
        }

        internal static GameObject SpawnSculptedPropLocal(
            string goName,
            string resourceName,
            Transform parent,
            Vector3 localPos,
            Quaternion localRot,
            Material master,
            Material outline,
            float outlineThickness,
            Vector3 colliderSize,
            Vector3 colliderCenter,
            int overrideLayer = -1,
            bool castShadows = true,
            string skipObjects = null)
        {
            var data = LoadCachedMesh(resourceName, outlineThickness, skipObjects: skipObjects);
            if (data == null || data.MainMesh == null) return null;

            var root = new GameObject(goName);
            root.transform.SetParent(parent, false);
            root.transform.localPosition = localPos;
            root.transform.localRotation = localRot;
            AttachVisualAndCollider(root, resourceName, data, master, outline, colliderSize, colliderCenter, overrideLayer, castShadows);
            return root;
        }

        private static void AttachVisualAndCollider(
            GameObject root,
            string resourceName,
            CachedMeshData data,
            Material master,
            Material outline,
            Vector3 colliderSize,
            Vector3 colliderCenter,
            int overrideLayer = -1,
            bool castShadows = true)
        {
            int lightLayer = overrideLayer >= 0 ? overrideLayer : LayerMask.NameToLayer("Light Layer 1");
            // Keep world-space outline hulls on NO LIGHT (Layer 27); only override outline layer for UI/Document cameras.
            int noLightLayer = (overrideLayer >= 28 || overrideLayer == 5) ? overrideLayer : LayerMask.NameToLayer("NO LIGHT");

            var meshGo = new GameObject("Mesh");
            if (lightLayer >= 0) meshGo.layer = lightLayer;
            meshGo.transform.SetParent(root.transform, false);
            meshGo.AddComponent<MeshFilter>().sharedMesh = data.MainMesh;
            var meshMr = meshGo.AddComponent<MeshRenderer>();
            meshMr.sharedMaterials = BuildMaterials(resourceName, data.Groups, master);
            if (!castShadows)
                meshMr.shadowCastingMode = ShadowCastingMode.Off;

            if (data.HullMesh != null && outline != null)
            {
                var hullGo = new GameObject("OUT_Mesh");
                if (noLightLayer >= 0) hullGo.layer = noLightLayer;
                hullGo.transform.SetParent(root.transform, false);
                hullGo.AddComponent<MeshFilter>().sharedMesh = data.HullMesh;
                var hullMr = hullGo.AddComponent<MeshRenderer>();
                hullMr.sharedMaterial = outline;
                hullMr.shadowCastingMode = ShadowCastingMode.Off;
                hullMr.receiveShadows = false;
            }

            if (colliderSize.sqrMagnitude > 0.0001f)
            {
                var col = root.AddComponent<BoxCollider>();
                col.center = colliderCenter;
                col.size = colliderSize;
                col.isTrigger = true;
            }
        }

        private static string BuildMeshCacheKey(
            string resourceName,
            float hullThickness,
            float skipFacesAboveY = float.PositiveInfinity,
            string skipMaterial = null,
            string skipObjects = null)
        {
            bool hasFilter = !float.IsPositiveInfinity(skipFacesAboveY) ||
                             !string.IsNullOrEmpty(skipMaterial) ||
                             !string.IsNullOrEmpty(skipObjects);
            return hasFilter
                ? $"{resourceName}|h={hullThickness:0.####}|y={skipFacesAboveY:0.####}|skip={skipMaterial ?? ""}|skipObj={skipObjects ?? ""}"
                : $"{resourceName}|h={hullThickness:0.####}";
        }

        private static string GetPropTextureResourceName(string objResourceName)
        {
            if (string.IsNullOrEmpty(objResourceName)) return null;
            return objResourceName.EndsWith(".obj", StringComparison.OrdinalIgnoreCase)
                ? objResourceName.Substring(0, objResourceName.Length - 4) + "_tex.png"
                : objResourceName + "_tex.png";
        }

        /// <summary>
        /// Queues off-thread pure-.NET-BCL OBJ parsing, UV2 projection, and smooth inverted-hull generation.
        /// Safe to call repeatedly; no-ops if already cached or queued.
        /// </summary>
        internal static void PreloadSculptedPropAsync(
            string resourceName,
            float hullThickness,
            float skipFacesAboveY = float.PositiveInfinity,
            string skipMaterial = null,
            string skipObjects = null)
        {
            if (string.IsNullOrEmpty(resourceName)) return;
            string cacheKey = BuildMeshCacheKey(resourceName, hullThickness, skipFacesAboveY, skipMaterial, skipObjects);
            if (_meshCache.ContainsKey(cacheKey) || _asyncParseTasks.ContainsKey(cacheKey))
                return;

            byte[] rawBytes = ReadEmbeddedResourceBytes(resourceName);
            if (rawBytes == null || rawBytes.Length == 0)
            {
                ExpansionCore.Log.Warning($"[TravelMementoDisplay] Missing embedded OBJ resource '{resourceName}'.");
                return;
            }

            var entry = new PendingParseEntry
            {
                CacheKey = cacheKey,
                ResourceName = resourceName,
                Task = Task.Run(() => ParseObjAndHullRawOffThread(rawBytes, hullThickness, skipFacesAboveY, skipMaterial, skipObjects))
            };
            _asyncParseTasks[cacheKey] = entry;
            _pendingUploadKeys.Add(cacheKey);
        }

        /// <summary>
        /// Queues an embedded PNG for time-sliced main-thread decoding (1 PNG per frame via TickAsyncPropUploads).
        /// </summary>
        internal static void QueueEmbeddedTextureDecode(string texResourceName, bool mipChain = false)
        {
            if (string.IsNullOrEmpty(texResourceName)) return;
            if (_texCache.ContainsKey(texResourceName) || !_queuedTexKeys.Add(texResourceName))
                return;

            byte[] bytes = ReadEmbeddedResourceBytes(texResourceName);
            if (bytes == null || bytes.Length == 0)
            {
                _texCache[texResourceName] = null;
                return;
            }

            _pendingTexDecodes.Enqueue(new PendingTexDecode
            {
                TexResourceName = texResourceName,
                RawPngBytes = bytes,
                MipChain = mipChain
            });
        }

        internal static bool TryGetCachedEmbeddedTexture(string texResourceName, out Texture2D tex)
        {
            tex = null;
            if (string.IsNullOrEmpty(texResourceName)) return false;
            return _texCache.TryGetValue(texResourceName, out tex);
        }

        /// <summary>
        /// Returns true once both the mesh (and its companion *_tex.png if any tex_* material group exists)
        /// are uploaded & ready for near-zero-cost spawning. Starts off-thread preload automatically if needed.
        /// </summary>
        internal static bool IsSculptedPropReady(
            string resourceName,
            float hullThickness,
            float skipFacesAboveY = float.PositiveInfinity,
            string skipMaterial = null,
            string skipObjects = null)
        {
            if (string.IsNullOrEmpty(resourceName)) return false;
            string cacheKey = BuildMeshCacheKey(resourceName, hullThickness, skipFacesAboveY, skipMaterial, skipObjects);
            if (_meshCache.TryGetValue(cacheKey, out var cached) && cached != null && cached.MainMesh != null)
            {
                if (cached.HasTexturedGroup)
                {
                    string texRes = GetPropTextureResourceName(resourceName);
                    if (!string.IsNullOrEmpty(texRes) && !_texCache.ContainsKey(texRes))
                    {
                        QueueEmbeddedTextureDecode(texRes, mipChain: true);
                        return false;
                    }
                }
                return true;
            }

            PreloadSculptedPropAsync(resourceName, hullThickness, skipFacesAboveY, skipMaterial, skipObjects);
            return false;
        }

        /// <summary>
        /// Drains at most maxMeshUploads completed background OBJ parses and maxTexDecodes PNG decodes per frame.
        /// Keeps per-frame GPU/CPU upload spikes under ~1 ms even when many props are preloaded together.
        /// </summary>
        internal static void TickAsyncPropUploads(int maxMeshUploads = 1, int maxTexDecodes = 1)
        {
            int uploadedMeshes = 0;
            for (int i = 0; i < _pendingUploadKeys.Count && uploadedMeshes < maxMeshUploads; )
            {
                string key = _pendingUploadKeys[i];
                if (!_asyncParseTasks.TryGetValue(key, out var entry))
                {
                    _pendingUploadKeys.RemoveAt(i);
                    continue;
                }
                if (!entry.Task.IsCompleted)
                {
                    i++;
                    continue;
                }

                _asyncParseTasks.Remove(key);
                _pendingUploadKeys.RemoveAt(i);

                if (entry.Task.IsFaulted || entry.Task.Result == null)
                {
                    ExpansionCore.Log.Warning($"[TravelMementoDisplay] Async OBJ parse failed for '{entry.ResourceName}': {entry.Task.Exception?.GetBaseException()?.Message}");
                    continue;
                }

                var data = UploadRawPayload(entry.ResourceName, entry.Task.Result);
                if (data != null)
                {
                    _meshCache[key] = data;
                    if (data.HasTexturedGroup)
                    {
                        string texRes = GetPropTextureResourceName(entry.ResourceName);
                        if (!string.IsNullOrEmpty(texRes) && !_texCache.ContainsKey(texRes))
                            QueueEmbeddedTextureDecode(texRes, mipChain: true);
                    }
                }
                uploadedMeshes++;
            }

            int decodedTex = 0;
            while (decodedTex < maxTexDecodes && _pendingTexDecodes.Count > 0)
            {
                var item = _pendingTexDecodes.Dequeue();
                _queuedTexKeys.Remove(item.TexResourceName);
                if (_texCache.ContainsKey(item.TexResourceName))
                    continue;
                DecodeEmbeddedTextureNow(item.TexResourceName, item.RawPngBytes, item.MipChain);
                decodedTex++;
            }
        }

        private static byte[] ReadEmbeddedResourceBytes(string resourceName) =>
            BluePrinceFramework.Assets.EmbeddedAssetLoader.ReadBytes(Assembly.GetExecutingAssembly(), resourceName);

        private static CachedMeshData LoadCachedMesh(
            string resourceName,
            float hullThickness,
            float skipFacesAboveY = float.PositiveInfinity,
            string skipMaterial = null,
            string skipObjects = null)
        {
            string cacheKey = BuildMeshCacheKey(resourceName, hullThickness, skipFacesAboveY, skipMaterial, skipObjects);

            if (_meshCache.TryGetValue(cacheKey, out var cached))
                return cached;

            try
            {
                RawSculptedPayload raw = null;
                if (_asyncParseTasks.TryGetValue(cacheKey, out var pending))
                {
                    _asyncParseTasks.Remove(cacheKey);
                    _pendingUploadKeys.Remove(cacheKey);
                    raw = pending.Task.GetAwaiter().GetResult();
                }
                else
                {
                    byte[] rawBytes = ReadEmbeddedResourceBytes(resourceName);
                    if (rawBytes == null || rawBytes.Length == 0)
                    {
                        ExpansionCore.Log.Warning($"[TravelMementoDisplay] Missing embedded OBJ resource '{resourceName}'.");
                        return null;
                    }
                    raw = ParseObjAndHullRawOffThread(rawBytes, hullThickness, skipFacesAboveY, skipMaterial, skipObjects);
                }

                if (raw == null) return null;
                var data = UploadRawPayload(resourceName, raw);
                if (data != null)
                    _meshCache[cacheKey] = data;
                return data;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[TravelMementoDisplay] Failed loading '{resourceName}': {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// 100% pure .NET BCL OBJ + box-UV2 + smooth inverted-hull parser (ZERO UnityEngine/Il2Cpp calls!).
        /// Uses zero-split span scanning to eliminate per-line string[] GC churn.
        /// </summary>
        private static RawSculptedPayload ParseObjAndHullRawOffThread(
            byte[] rawBytes,
            float hullThickness,
            float skipFacesAboveY,
            string skipMaterial,
            string skipObjects = null)
        {
            var pts = new List<float>(4096);
            var fileUvs = new List<float>(4096);
            var fileNrms = new List<float>(4096);
            var verts = new List<float>(8192);
            var nrms = new List<float>(8192);
            var uv1s = new List<float>(6144);
            var vertMatIds = new List<int>(4096);
            var groups = new List<string>(16);
            var subTris = new List<List<int>>(16);
            List<int> curTris = null;
            string curMat = "brass_gold";
            int curGroupIdx = -1;
            int vCount = 0;

            bool hasSkipMat = !string.IsNullOrEmpty(skipMaterial);
            bool hasSkipY = !float.IsPositiveInfinity(skipFacesAboveY);
            bool skipCurMat = false;
            bool skipCurObj = false;
            HashSet<string> skipObjectSet = null;
            if (!string.IsNullOrEmpty(skipObjects))
            {
                skipObjectSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var parts = skipObjects.Split(',');
                for (int i = 0; i < parts.Length; i++)
                {
                    string p = parts[i].Trim();
                    if (p.Length > 0) skipObjectSet.Add(p);
                }
            }

            float minX = float.PositiveInfinity, minY = float.PositiveInfinity, minZ = float.PositiveInfinity;
            float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity, maxZ = float.NegativeInfinity;

            // Reusable scratch buffers for face corners (avoids per-face heap allocations)
            int[] fVi = new int[16];
            int[] fTi = new int[16];
            int[] fNi = new int[16];

            using (var ms = new MemoryStream(rawBytes, writable: false))
            using (var reader = new StreamReader(ms))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    int len = line.Length;
                    int pos = 0;
                    while (pos < len && (line[pos] == ' ' || line[pos] == '\t')) pos++;
                    if (pos + 2 >= len) continue;

                    char c0 = line[pos];
                    if (c0 == 'v')
                    {
                        char c1 = line[pos + 1];
                        if (c1 == ' ' || c1 == '\t')
                        {
                            pos += 2;
                            if (TryReadFloat(line, ref pos, out float x) &&
                                TryReadFloat(line, ref pos, out float y) &&
                                TryReadFloat(line, ref pos, out float z))
                            {
                                // Mirror X (-x, y, z) to convert right-handed OBJ -> left-handed Unity (+Z forward)
                                pts.Add(-x);
                                pts.Add(y);
                                pts.Add(z);
                            }
                        }
                        else if (c1 == 't' && (line[pos + 2] == ' ' || line[pos + 2] == '\t'))
                        {
                            pos += 3;
                            if (TryReadFloat(line, ref pos, out float u) &&
                                TryReadFloat(line, ref pos, out float v))
                            {
                                fileUvs.Add(u);
                                fileUvs.Add(v);
                            }
                        }
                        else if (c1 == 'n' && (line[pos + 2] == ' ' || line[pos + 2] == '\t'))
                        {
                            pos += 3;
                            if (TryReadFloat(line, ref pos, out float nx) &&
                                TryReadFloat(line, ref pos, out float ny) &&
                                TryReadFloat(line, ref pos, out float nz))
                            {
                                nx = -nx;
                                float nLen = (float)Math.Sqrt(nx * nx + ny * ny + nz * nz);
                                if (nLen > 1e-6f) { nx /= nLen; ny /= nLen; nz /= nLen; }
                                else { nx = 0f; ny = 1f; nz = 0f; }
                                fileNrms.Add(nx);
                                fileNrms.Add(ny);
                                fileNrms.Add(nz);
                            }
                        }
                    }
                    else if ((c0 == 'o' || c0 == 'g') && (line[pos + 1] == ' ' || line[pos + 1] == '\t'))
                    {
                        if (skipObjectSet != null)
                        {
                            string objName = line.Substring(pos + 2).Trim();
                            skipCurObj = skipObjectSet.Contains(objName);
                            if (skipCurObj)
                            {
                                curTris = null;
                                curGroupIdx = -1;
                            }
                            else if (!skipCurMat && !string.IsNullOrEmpty(curMat))
                            {
                                int g = groups.IndexOf(curMat);
                                if (g >= 0) { curTris = subTris[g]; curGroupIdx = g; }
                            }
                        }
                    }
                    else if (c0 == 'u' && len - pos >= 7 &&
                             line[pos + 1] == 's' && line[pos + 2] == 'e' &&
                             line[pos + 3] == 'm' && line[pos + 4] == 't' && line[pos + 5] == 'l' &&
                             (line[pos + 6] == ' ' || line[pos + 6] == '\t'))
                    {
                        curMat = line.Substring(pos + 7).Trim();
                        skipCurMat = hasSkipMat && string.Equals(curMat, skipMaterial, StringComparison.OrdinalIgnoreCase);
                        if (skipCurMat || skipCurObj)
                        {
                            curTris = null;
                            curGroupIdx = -1;
                            continue;
                        }
                        int g = groups.IndexOf(curMat);
                        if (g < 0)
                        {
                            groups.Add(curMat);
                            subTris.Add(new List<int>(256));
                            g = groups.Count - 1;
                        }
                        curTris = subTris[g];
                        curGroupIdx = g;
                    }
                    else if (c0 == 'f' && (line[pos + 1] == ' ' || line[pos + 1] == '\t'))
                    {
                        if (skipCurMat || skipCurObj) continue;
                        pos += 2;

                        int ptsCount = pts.Count / 3;
                        int uvsCount = fileUvs.Count / 2;
                        int nrmsCount = fileNrms.Count / 3;
                        int nVerts = 0;

                        while (pos < len)
                        {
                            while (pos < len && (line[pos] == ' ' || line[pos] == '\t')) pos++;
                            if (pos >= len) break;
                            int tokStart = pos;
                            while (pos < len && line[pos] != ' ' && line[pos] != '\t') pos++;
                            int tokEnd = pos;

                            if (nVerts >= fVi.Length)
                            {
                                int nextLen = fVi.Length * 2;
                                Array.Resize(ref fVi, nextLen);
                                Array.Resize(ref fTi, nextLen);
                                Array.Resize(ref fNi, nextLen);
                            }

                            ParseFaceCornerToken(line, tokStart, tokEnd, ptsCount, uvsCount, nrmsCount,
                                out fVi[nVerts], out fTi[nVerts], out fNi[nVerts]);
                            nVerts++;
                        }

                        if (nVerts < 3) continue;

                        if (hasSkipY)
                        {
                            float fMaxY = float.NegativeInfinity;
                            float fMinY = float.PositiveInfinity;
                            float sumNy = 0f;
                            for (int i = 0; i < nVerts; i++)
                            {
                                float py = (fVi[i] >= 0 && fVi[i] < ptsCount) ? pts[fVi[i] * 3 + 1] : 0f;
                                float ny = (fNi[i] >= 0 && fNi[i] < nrmsCount) ? fileNrms[fNi[i] * 3 + 1] : 1f;
                                if (py > fMaxY) fMaxY = py;
                                if (py < fMinY) fMinY = py;
                                sumNy += ny;
                            }
                            if (fMaxY > skipFacesAboveY || (fMinY > skipFacesAboveY - 0.001f && sumNy < -0.5f * nVerts))
                                continue;
                        }

                        if (curTris == null)
                        {
                            groups.Add(curMat);
                            subTris.Add(curTris = new List<int>(256));
                            curGroupIdx = groups.Count - 1;
                        }

                        int baseIdx = vCount;
                        for (int i = 0; i < nVerts; i++)
                        {
                            float px = 0f, py = 0f, pz = 0f;
                            if (fVi[i] >= 0 && fVi[i] < ptsCount)
                            {
                                int o = fVi[i] * 3;
                                px = pts[o]; py = pts[o + 1]; pz = pts[o + 2];
                            }

                            float nx = 0f, ny = 1f, nz = 0f;
                            if (fNi[i] >= 0 && fNi[i] < nrmsCount)
                            {
                                int o = fNi[i] * 3;
                                nx = fileNrms[o]; ny = fileNrms[o + 1]; nz = fileNrms[o + 2];
                            }

                            float u1, v1;
                            if (fTi[i] >= 0 && fTi[i] < uvsCount)
                            {
                                int o = fTi[i] * 2;
                                u1 = fileUvs[o]; v1 = fileUvs[o + 1];
                            }
                            else
                            {
                                u1 = px + 0.5f; v1 = pz + 0.5f;
                            }

                            verts.Add(px); verts.Add(py); verts.Add(pz);
                            nrms.Add(nx);  nrms.Add(ny);  nrms.Add(nz);
                            uv1s.Add(u1);  uv1s.Add(v1);
                            vertMatIds.Add(curGroupIdx);
                            vCount++;

                            if (px < minX) minX = px; if (px > maxX) maxX = px;
                            if (py < minY) minY = py; if (py > maxY) maxY = py;
                            if (pz < minZ) minZ = pz; if (pz > maxZ) maxZ = pz;
                        }

                        // Reverse winding (0, k+1, k) to match X-mirror so face normals stay outward
                        for (int k = 1; k < nVerts - 1; k++)
                        {
                            curTris.Add(baseIdx);
                            curTris.Add(baseIdx + k + 1);
                            curTris.Add(baseIdx + k);
                        }
                    }
                }
            }

            if (vCount == 0) return null;

            var mainVerts = verts.ToArray();
            var mainNormals = nrms.ToArray();
            var mainSubTris = new int[subTris.Count][];
            bool hasTexturedGroup = false;
            var groupUv2Kind = new byte[groups.Count]; // 0 = plain, 1 = wood, 2 = rough

            for (int s = 0; s < subTris.Count; s++)
            {
                mainSubTris[s] = subTris[s].ToArray();
                string mat = groups[s];
                bool isHeroTextured = mat.StartsWith("tex_", StringComparison.OrdinalIgnoreCase);
                if (isHeroTextured)
                {
                    hasTexturedGroup = true;
                    groupUv2Kind[s] = 0;
                }
                else if (mat.IndexOf("brass", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         mat.IndexOf("iron", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         mat.IndexOf("slate", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         mat.IndexOf("stone", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         mat.IndexOf("marble", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         mat.IndexOf("quartz", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         mat.IndexOf("gold", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    groupUv2Kind[s] = 2;
                }
                else if (mat.IndexOf("wood", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         mat.IndexOf("case", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         mat.IndexOf("leather", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    groupUv2Kind[s] = 1;
                }
            }

            // Box-project UV2 across Blue Prince's native 4096^2 Materials_Atlas / Hatches_Atlas tiles (pure float!)
            float sizeX = maxX - minX, sizeY = maxY - minY, sizeZ = maxZ - minZ;
            float span = Math.Max(0.10f, Math.Max(sizeX, Math.Max(sizeY, sizeZ)));
            float cx = (minX + maxX) * 0.5f;
            float cy = (minY + maxY) * 0.5f;
            float cz = (minZ + maxZ) * 0.5f;

            var mainUv2 = new float[vCount * 2];
            for (int i = 0; i < vCount; i++)
            {
                byte kind = groupUv2Kind[vertMatIds[i]];
                float xMin, yMin, xMax, yMax;
                if (kind == 2)      { xMin = 0.77f; yMin = 0.27f; xMax = 0.98f; yMax = 0.48f; } // roughUv2
                else if (kind == 1) { xMin = 0.52f; yMin = 0.27f; xMax = 0.73f; yMax = 0.48f; } // woodUv2
                else                { xMin = 0.35f; yMin = 0.27f; xMax = 0.48f; yMax = 0.48f; } // plainUv2

                int o3 = i * 3;
                float rx = (mainVerts[o3]     - cx) / span;
                float ry = (mainVerts[o3 + 1] - cy) / span;
                float rz = (mainVerts[o3 + 2] - cz) / span;

                float ax = Math.Abs(mainNormals[o3]);
                float ay = Math.Abs(mainNormals[o3 + 1]);
                float az = Math.Abs(mainNormals[o3 + 2]);
                float bx, by;
                if (ay >= ax && ay >= az) { bx = rx; by = rz; }
                else if (ax >= az)        { bx = rz; by = ry; }
                else                      { bx = rx; by = ry; }

                float rCenterX = (xMin + xMax) * 0.5f;
                float rCenterY = (yMin + yMax) * 0.5f;
                float halfW = (xMax - xMin) * 0.36f;
                float halfH = (yMax - yMin) * 0.36f;

                float u2 = rCenterX + bx * halfW * 1.4f;
                float v2 = rCenterY + by * halfH * 1.4f;
                if (u2 < xMin + 0.012f) u2 = xMin + 0.012f;
                else if (u2 > xMax - 0.012f) u2 = xMax - 0.012f;
                if (v2 < yMin + 0.012f) v2 = yMin + 0.012f;
                else if (v2 > yMax - 0.012f) v2 = yMax - 0.012f;

                int o2 = i * 2;
                mainUv2[o2] = u2;
                mainUv2[o2 + 1] = v2;
            }

            // Pure BCL smooth-normal inverted hull via shared MeshAssetService
            BluePrinceFramework.Assets.MeshAssetService.BuildSmoothInvertedHullPureBcl(
                mainVerts, mainNormals, mainSubTris, groups, hullThickness,
                gName => gName.IndexOf("glass", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         string.Equals(gName, "ink_black", StringComparison.OrdinalIgnoreCase),
                out var hullVerts, out var hullTris, positionQuantScale: 10000f);

            return new RawSculptedPayload
            {
                MainVerts = mainVerts,
                MainNormals = mainNormals,
                MainUv1 = uv1s.ToArray(),
                MainUv2 = mainUv2,
                MainSubTris = mainSubTris,
                Groups = groups,
                HasTexturedGroup = hasTexturedGroup,
                HullVerts = hullVerts,
                HullTris = hullTris
            };
        }

        private static bool TryReadFloat(string s, ref int pos, out float result)
        {
            int len = s.Length;
            while (pos < len && (s[pos] == ' ' || s[pos] == '\t')) pos++;
            int start = pos;
            while (pos < len && s[pos] != ' ' && s[pos] != '\t') pos++;
            if (pos <= start) { result = 0f; return false; }
            return float.TryParse(s.AsSpan(start, pos - start), NumberStyles.Float, CultureInfo.InvariantCulture, out result);
        }

        private static void ParseFaceCornerToken(
            string line,
            int start,
            int end,
            int ptsCount,
            int uvsCount,
            int nrmsCount,
            out int vi,
            out int ti,
            out int ni)
        {
            vi = -1; ti = -1; ni = -1;
            int s1 = -1, s2 = -1;
            for (int i = start; i < end; i++)
            {
                if (line[i] == '/')
                {
                    if (s1 < 0) s1 = i;
                    else { s2 = i; break; }
                }
            }

            int vEnd = s1 >= 0 ? s1 : end;
            if (vEnd > start && int.TryParse(line.AsSpan(start, vEnd - start), NumberStyles.Integer, CultureInfo.InvariantCulture, out int kv))
                vi = kv > 0 ? kv - 1 : ptsCount + kv;

            if (s1 >= 0)
            {
                int tStart = s1 + 1;
                int tEnd = s2 >= 0 ? s2 : end;
                if (tEnd > tStart && int.TryParse(line.AsSpan(tStart, tEnd - tStart), NumberStyles.Integer, CultureInfo.InvariantCulture, out int kt))
                    ti = kt > 0 ? kt - 1 : uvsCount + kt;

                if (s2 >= 0)
                {
                    int nStart = s2 + 1;
                    if (end > nStart && int.TryParse(line.AsSpan(nStart, end - nStart), NumberStyles.Integer, CultureInfo.InvariantCulture, out int kn))
                        ni = kn > 0 ? kn - 1 : nrmsCount + kn;
                }
            }
        }

        private static CachedMeshData UploadRawPayload(string resourceName, RawSculptedPayload raw)
        {
            if (raw == null || raw.MainVerts == null || raw.MainVerts.Length == 0) return null;
            var uploaded = BluePrinceFramework.Assets.MeshAssetService.UploadToUnity(resourceName, new BluePrinceFramework.Assets.RawMeshPayload
            {
                Name = resourceName,
                Verts = raw.MainVerts,
                Normals = raw.MainNormals,
                Uv1 = raw.MainUv1,
                Uv2 = raw.MainUv2,
                SubTris = raw.MainSubTris,
                Groups = raw.Groups,
                HullVerts = raw.HullVerts,
                HullTris = raw.HullTris
            });
            return uploaded != null
                ? new CachedMeshData { MainMesh = uploaded.MainMesh, HullMesh = uploaded.HullMesh, Groups = uploaded.Groups, HasTexturedGroup = raw.HasTexturedGroup }
                : null;
        }

        private static Texture2D DecodeEmbeddedTextureNow(string texResource, byte[] bytes, bool mipChain)
        {
            if (_texCache.TryGetValue(texResource, out var existing))
                return existing;
            var tex = BluePrinceFramework.Assets.EmbeddedAssetLoader.DecodeTexture(
                texResource, texResource, bytes, mipChain, FilterMode.Bilinear, TextureWrapMode.Clamp, mipChain ? 4 : 1);
            _texCache[texResource] = tex;
            return tex;
        }

        private static Texture2D LoadPropTexture(string objResourceName)
        {
            string texResource = GetPropTextureResourceName(objResourceName);
            if (string.IsNullOrEmpty(texResource)) return null;

            if (_texCache.TryGetValue(texResource, out var cached))
                return cached;

            byte[] bytes = ReadEmbeddedResourceBytes(texResource);
            return DecodeEmbeddedTextureNow(texResource, bytes, mipChain: true);
        }

        private static Material[] BuildMaterials(string resourceName, List<string> groups, Material master)
        {
            var mats = new Material[groups.Count];
            for (int i = 0; i < groups.Count; i++)
            {
                string key = groups[i];
                bool isTextured = key.StartsWith("tex_", StringComparison.OrdinalIgnoreCase);
                bool isGlass = key.IndexOf("glass", StringComparison.OrdinalIgnoreCase) >= 0;
                string cacheKey = (isTextured || isGlass) ? $"{resourceName}|{key}" : key;

                if (_matCache.TryGetValue(cacheKey, out var existing) && existing != null)
                {
                    mats[i] = existing;
                    continue;
                }

                Material m = null;

                // 1. Transparent crystal watch glass -> clone vanilla Bequest dusty glass shader!
                if (isGlass)
                {
                    if (_cachedGlassTemplate == null)
                        _cachedGlassTemplate = FindNativeMaterial(null, "Glass - Frames") ?? FindNativeMaterial(null, "Windows");

                    if (_cachedGlassTemplate != null)
                    {
                        m = new Material(_cachedGlassTemplate)
                        {
                            name = "CotR_Memento_" + key,
                            hideFlags = HideFlags.DontUnloadUnusedAsset
                        };
                        if (m.HasProperty("_Color")) m.SetColor("_Color", new Color(0.86f, 0.91f, 0.96f, 0.14f));
                        if (m.HasProperty("_OpacityDirt")) m.SetFloat("_OpacityDirt", 0.08f);
                        if (m.HasProperty("_OpacityHashes")) m.SetFloat("_OpacityHashes", 0.10f);
                        if (m.HasProperty("_SpecularOpacity")) m.SetFloat("_SpecularOpacity", 0.14f);
                    }
                    else
                    {
                        m = new Material(Shader.Find("Standard"))
                        {
                            name = "CotR_Memento_" + key,
                            color = new Color(0.88f, 0.92f, 0.96f, 0.15f),
                            hideFlags = HideFlags.DontUnloadUnusedAsset
                        };
                    }
                }
                // 2. Hero UV-mapped painted diffuse texture (`tex_dial`, `tex_brass`, `tex_case`, `tex_velvet`, ...)
                else if (isTextured && master != null)
                {
                    var propTex = LoadPropTexture(resourceName);
                    m = new Material(master) { name = "CotR_Memento_" + key, hideFlags = HideFlags.DontUnloadUnusedAsset };
                    if (propTex != null && m.HasProperty("_ColorTex"))
                        m.SetTexture("_ColorTex", propTex);

                    // Box-projected UV2 never targets hand-unwrapped Hatches_Atlas decals (which contain
                    // black barcodes, sketched frames, circles, and holly leaves outside `plainUv2`).
                    // Match RoomFramework/ObjModelLoader.cs by disabling `_OpacityHashes` cleanly!
                    float dirt = 0.24f;
                    float hashes = 0f;
                    float spec = 0.03f;
                    if (key.IndexOf("dial", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        // Keep fine Roman numerals, engravings, blueprints & wax seals razor-sharp while unifying with Bequest brushwork
                        dirt = 0.14f;
                        spec = 0.02f;
                    }
                    else if (key.IndexOf("gem", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             key.IndexOf("quartz", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        // Luminous pearlescent glass panes & rose-quartz beads with gentle sheen
                        dirt = 0.16f;
                        spec = 0.14f;
                    }
                    else if (key.IndexOf("iron", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        dirt = 0.30f;
                        spec = 0.06f;
                    }
                    else if (key.IndexOf("brass", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             key.IndexOf("gold", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             key.IndexOf("metal", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        dirt = 0.26f;
                        spec = 0.07f;
                    }
                    else if (key.IndexOf("velvet", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        dirt = 0.22f;
                        spec = 0.01f;
                    }
                    else if (key.IndexOf("silk", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             key.IndexOf("paper", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             key.IndexOf("rope", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        dirt = 0.20f;
                        spec = 0.02f;
                    }
                    else if (key.IndexOf("wood", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             key.IndexOf("ivory", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        dirt = 0.24f;
                        spec = 0.04f;
                    }
                    else if (key.IndexOf("stone", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             key.IndexOf("slate", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             key.IndexOf("marble", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        dirt = 0.24f;
                        spec = 0.04f;
                    }
                    else if (key.IndexOf("wax", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        dirt = 0.16f;
                        spec = 0.12f;
                    }
                    else if (key.IndexOf("case", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             key.IndexOf("leather", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        dirt = 0.26f;
                        spec = 0.03f;
                    }

                    if (m.HasProperty("_OpacityDirt")) m.SetFloat("_OpacityDirt", dirt);
                    if (m.HasProperty("_OpacityHashes")) m.SetFloat("_OpacityHashes", hashes);
                    if (m.HasProperty("_SpecularOpacity")) m.SetFloat("_SpecularOpacity", spec);
                }
                // 3. Solid-palette materials (legacy OBJs, inlay, coaster, ink clock hands)
                else
                {
                    Color c = MaterialPalette.TryGetValue(key, out var palCol) ? palCol : new Color(0.80f, 0.72f, 0.56f, 1f);
                    if (master != null)
                    {
                        bool isInk = string.Equals(key, "ink_black", StringComparison.OrdinalIgnoreCase);
                        bool isMetal = key.IndexOf("brass", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                       key.IndexOf("iron", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                       key.IndexOf("gold", StringComparison.OrdinalIgnoreCase) >= 0;
                        m = BluePrinceFramework.Assets.BequestMaterialLibrary.CreateBequestMaterial(
                            "CotR_Memento_" + key, c, colorTex: null, specularOpacity: isMetal ? 0.07f : 0.03f, explicitMaster: master);
                        if (m.HasProperty("_OpacityHashes")) m.SetFloat("_OpacityHashes", 0f);
                        if (m.HasProperty("_OpacityDirt")) m.SetFloat("_OpacityDirt", isInk ? 0.08f : 0.38f);
                    }
                    else
                    {
                        m = new Material(Shader.Find("Standard") ?? Shader.Find("Unlit/Color"))
                        {
                            name = "CotR_Memento_" + key,
                            color = c,
                            hideFlags = HideFlags.DontUnloadUnusedAsset
                        };
                    }
                }

                _matCache[cacheKey] = m;
                mats[i] = m;
            }
            return mats;
        }

        internal static Material FindNativeMaterial(Transform hintRoot, string exactName)
        {
            if (string.IsNullOrEmpty(exactName)) return null;
            if (exactName == "Bequest__MasterMaterial")
            {
                var master = BluePrinceFramework.Assets.BequestMaterialLibrary.GetBequestMaster();
                if (master != null) return master;
            }
            else if (exactName == "Outline")
            {
                var outline = BluePrinceFramework.Assets.BequestMaterialLibrary.GetOutlineMaterial();
                if (outline != null) return outline;
            }

            if (_nativeMatCache.TryGetValue(exactName, out var cached) && cached != null)
                return cached;

            if (hintRoot != null)
            {
                var rs = hintRoot.GetComponentsInChildren<Renderer>(true);
                for (int i = 0; i < rs.Length; i++)
                {
                    var ms = rs[i]?.sharedMaterials;
                    if (ms == null) continue;
                    for (int j = 0; j < ms.Length; j++)
                    {
                        if (ms[j] != null && ms[j].name == exactName)
                        {
                            _nativeMatCache[exactName] = ms[j];
                            return ms[j];
                        }
                    }
                }
            }

            var all = Resources.FindObjectsOfTypeAll<Material>(); // perf-ok: cached once in _nativeMatCache
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null && all[i].name == exactName)
                {
                    _nativeMatCache[exactName] = all[i];
                    return all[i];
                }
            }
            return null;
        }
    }
}
