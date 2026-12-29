using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using BluePrinceRooms;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using Il2CppHutongGames.PlayMaker.Actions;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// Implements "The Gardener's Graft" — the permanent unlock awarded by solving the
    /// East Garden Hedge Maze's first (no red flowers) path to the Stone Arbor / Man Statue B:
    ///   - Uses the canonical 6-step PermanentUnlockManager cutscene & pop-up (`gardeners_graft_art.png`).
    ///   - Piggybacks on the vanilla West Gate Path icon in the Blueprint (Tab) Menu:
    ///       * Replaces `/PERMANENT ADDITIONS/{4,5,6}/West Path Icon` artwork with `west_gate_graft_icon.png`
    ///         (preserving exact vertex bounds, hover highlights, click colliders & Layer 13 rendering).
    ///       * Appends The Gardener's Graft note onto `/TEXT/INVENTORY INSPECT/Inventory Descriptions/WEST GATE/GameObject (1)/Description (1)`.
    ///   - Adds slender Mock-C climbing rose vines (strictly ivory-cream & pale powder-blue blooms,
    ///     ZERO red flowers) into whichever Outer Room is drafted today.
    ///   - Applies 1 crisp, restrained Gardener's Graft upgrade to each of the 8 Outer Rooms:
    ///       1. Root Cellar   -> Guaranteed Shovel + modest dig luck boost
    ///       2. Toolshed      -> 3 tools instead of 2 (+1 unused Toolshed spawn anchor)
    ///       3. Hovel         -> 2 Steps per Gem (down from 3:1 on DRAFT PLAN 1/2/3)
    ///       4. Bomb Shelter  -> Shields 4 Red Rooms instead of 3 (on PLAN MANAGEMENT)
    ///       5. Schoolhouse   -> Always spawns a Hall Pass on the teacher's desk
    ///       6. Shrine        -> Blessings last +2 extra days
    ///       7. Tomb          -> Dead Ends drafted today also refund +3 Steps
    ///       8. Trading Post  -> 1 random tradeable item waiting on the counter
    /// </summary>
    public sealed class GardenersGraftController : IExpansionModule
    {
        public string Name => "The Gardener's Graft";
        public int Priority => 64;

        public const string UnlockId = "gardeners_graft";

        private const string DoorVineObjRes = "BluePrinceExpansion.Props.gardeners_graft_door_vine.obj";
        private const string TrimVineObjRes = "BluePrinceExpansion.Props.gardeners_graft_trim_vine.obj";
        private const string StatueVineObjRes = "BluePrinceExpansion.Props.gardeners_graft_statue_vine.obj";
        private const string UnlockArtRes = "gardeners_graft_art.png";
        private const string GraftedWestIconRes = "west_gate_graft_icon.png";

        // Verified live West Path /Standalone Rooms origin (-35.621, -1.381, 11.37)
        private static readonly Vector3 OuterRoomCenter = new Vector3(-35.62f, -1.38f, 11.37f);

        // Verified Man Statue B fallback world pos (exact transform copied live from /TERRAIN/.../Man Statue B)
        private static readonly Vector3 ManStatueBFallbackPos = new Vector3(72.820f, 1.326f, 46.435f);
        private const string ManStatueBRelPath = "DRIVE SECTOR/ALWAYS ON/ONLY FROM HOUSE/GROUND PANELS/GroundPanel 4c/Man Statue B";

        // Calibrated to match EastGardenHedgeMazeController's luminous ground-wildflower Bequest shader (STRICTLY NO RED!)
        private static readonly Dictionary<string, Color> VinePalette = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase)
        {
            ["VineBark"]       = new Color(0.28f, 0.21f, 0.16f, 1f),
            ["VineTwig"]       = new Color(0.22f, 0.34f, 0.21f, 1f),
            ["RoseLeafDark"]   = new Color(0.15f, 0.34f, 0.21f, 1f),
            ["RoseLeafSage"]   = new Color(0.21f, 0.44f, 0.27f, 1f),
            ["BloomIvory"]     = new Color(0.94f, 0.91f, 0.84f, 1f), // matches ground Wh warm ivory
            ["BloomIvoryCore"] = new Color(0.80f, 0.74f, 0.56f, 1f), // warm antique champagne heart
            ["BloomBlue"]      = new Color(0.32f, 0.62f, 0.96f, 1f), // luminous Mt. Holly blue matching ground Bu
            ["BloomBlueCore"]  = new Color(0.18f, 0.42f, 0.82f, 1f), // rich cobalt inner rose heart
        };

        // Canonical vanilla Dead End rooms (matching Tomb's Dead-End spread pool)
        private static readonly HashSet<string> DeadEndRoomNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ATTIC", "BUNK ROOM", "CLOCK TOWER", "CLOSET", "COAT CHECK", "DORMITORY",
            "FREEZER", "FURNACE", "GARAGE", "GREENHOUSE", "GUEST BEDROOM",
            "HER LADYSHIP'S CHAMBER", "LAUNDRY ROOM", "LAVATORY", "LOCKSMITH",
            "MAIL ROOM", "MASTER BEDROOM", "NURSERY", "PLANETARIUM", "ROOM 46",
            "ROOM 8", "SAUNA", "SECRET PASSAGE", "SERVANT'S QUARTERS", "SOLARIUM",
            "STOREROOM", "STUDY", "TERRACE", "UTILITY CLOSET", "VAULT",
            "WALK-IN CLOSET", "WINE CELLAR", "INTERROGATION ROOM"
        };

        // Canonical tradeable item prefabs in sharedassets2 (used for Trading Post + Toolshed fallback)
        private static readonly string[] TradeableItemPool =
        {
            "COMPASS", "MAGNIFYING GLASS", "METAL DETECTOR", "LOCK PICK KIT",
            "RUNNING SHOES", "SLEEPING MASK", "SALT SHAKER", "COUPON BOOK",
            "BROKEN LEVER", "BATTERY PACK", "TREASURE MAP", "WATERING CAN",
            "COIN PURSE", "SILVER SPOON", "STOPWATCH", "SLEDGE HAMMER", "SHOVEL"
        };

        // Map Toolshed "* SPWN" child names -> canonical sharedassets2 pickup prefab names
        private static readonly Dictionary<string, string> ToolshedSpwnToPrefab = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["SHOVEL SPWN"]            = "SHOVEL",
            ["COMPASS SPWN"]           = "COMPASS",
            ["MAGNIFYING GLASS SPWN"]  = "MAGNIFYING GLASS",
            ["METAL DETECTOR SPWN"]    = "METAL DETECTOR",
            ["SLEDGE HAMMER SPWN"]     = "SLEDGE HAMMER",
            ["BROKEN LEVER SPWN"]      = "BROKEN LEVER",
            ["BATTERY PACK SPWN"]      = "BATTERY PACK",
            ["LOCK PICK KIT SPWN"]     = "LOCK PICK KIT",
            ["RUNNING SHOES SPWN"]     = "RUNNING SHOES",
            ["SLEEPING MASK SPWN"]     = "SLEEPING MASK",
            ["SALT SHAKER SPWN"]       = "SALT SHAKER",
            ["COUPON BOOK SPWN"]       = "COUPON BOOK",
            ["TREASURE MAP SPWN"]      = "TREASURE MAP",
            ["WATERING CAN SPWN"]      = "WATERING CAN",
            ["COIN PURSE SPWN"]        = "COIN PURSE",
            ["LUCKY RABBIT'S FOOT SPWN"] = "LUCKY RABBIT'S FOOT",
            ["CAR KEYS SPWN"]          = "CAR KEYS",
            ["KEYCARD SPWN"]           = "KEYCARD",
            ["SILVER KEY SPWN"]        = "SILVER KEY",
            ["SECRET GARDEN KEY SPWN"] = "SECRET GARDEN KEY",
            ["GEAR WRENCH SPWN"]       = "GEAR WRENCH",
        };

        // Pure .NET BCL payload — ZERO UnityEngine/Il2Cpp calls on Task.Run!
        private sealed class RawMeshPayload
        {
            public float[] MainVerts;
            public float[] MainNormals;
            public float[] MainUv1;
            public float[] MainUv2;
            public int[][] MainSubTris;
            public List<string> Groups;
            public float[] HullVerts;
            public int[] HullTris;
        }

        private sealed class UploadedMesh
        {
            public Mesh MainMesh;
            public Mesh HullMesh;
            public List<string> Groups;
        }

        private sealed class VineParseBundle
        {
            public RawMeshPayload DoorVine;
            public RawMeshPayload TrimVine;
            public RawMeshPayload StatueVine;
        }

        private sealed class WestIconBackup
        {
            public Transform IconTf;
            public MeshFilter Filter;
            public MeshRenderer OriginalRenderer;
            public Mesh OriginalMesh;
            public GameObject GraftChildGo;
            public MeshRenderer GraftChildRenderer;
        }

        private static GardenersGraftController _instance;

        // Cross-day persistent GPU caches (parsed/uploaded once per process!)
        private static Task<VineParseBundle> _parseTask;
        private static UploadedMesh _cachedDoorVine;
        private static UploadedMesh _cachedTrimVine;
        private static UploadedMesh _cachedStatueVine;
        private static Material _cachedBequestMaster;
        private static Material _cachedOutlineMat;
        private static Material _cachedWestGraftMat;
        private static readonly Dictionary<string, Material> _matCache = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);
        private static Dictionary<string, GameObject> _prefabCache; // one-shot populated on first spawn need

        // Outer Room floorplan card compositing caches (process-wide textures + per-day original backups)
        private sealed class OuterCardDef
        {
            public string EngineName;
            public string ResourceKey;
            public string DirectoryAddendum;
        }

        private sealed class OuterEngineCardBackup
        {
            public Texture[] OrigCards = new Texture[4];
            public Texture[] OrigTextless = new Texture[4];
            public string OrigDescription;
        }

        private static readonly string[] CardOrientationSlots = { "NORTH", "EAST", "SOUTH", "WEST" };
        private static readonly OuterCardDef[] OuterRoomCardDefs =
        {
            new OuterCardDef { EngineName = "ROOT CELLAR",  ResourceKey = "root_cellar",  DirectoryAddendum = "\n\n<color=#8CC8F0>Gardener's Graft:</color> Always contains a Shovel and enriches dig spots across the estate." },
            new OuterCardDef { EngineName = "TOOLSHED",     ResourceKey = "toolshed",     DirectoryAddendum = "\n\n<color=#8CC8F0>Gardener's Graft:</color> Contains 3 special items instead of 2." },
            new OuterCardDef { EngineName = "HOVEL",        ResourceKey = "hovel",        DirectoryAddendum = "\n\n<color=#8CC8F0>Gardener's Graft:</color> Special floorplans cost 2 Steps per Gem instead of 3." },
            new OuterCardDef { EngineName = "BOMB SHELTER", ResourceKey = "bomb_shelter", DirectoryAddendum = "\n\n<color=#8CC8F0>Gardener's Graft:</color> Protects you from the negative effects of the next 4 Red Rooms drafted." },
            new OuterCardDef { EngineName = "SCHOOLHOUSE",  ResourceKey = "schoolhouse",  DirectoryAddendum = "\n\n<color=#8CC8F0>Gardener's Graft:</color> Always contains a Hall Pass on the teacher's desk." },
            new OuterCardDef { EngineName = "SHRINE",       ResourceKey = "shrine",       DirectoryAddendum = "\n\n<color=#8CC8F0>Gardener's Graft:</color> Blessings received here last +2 extra days." },
            new OuterCardDef { EngineName = "TOMB",         ResourceKey = "tomb",         DirectoryAddendum = "\n\n<color=#8CC8F0>Gardener's Graft:</color> Drafting a Dead End today also refunds +3 Steps." },
            new OuterCardDef { EngineName = "TRADING POST", ResourceKey = "trading_post", DirectoryAddendum = "\n\n<color=#8CC8F0>Gardener's Graft:</color> Always has 1 random tradeable item waiting on the counter." },
        };

        private static readonly Dictionary<string, Texture2D> _outerOverlayCache = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Texture2D[]> _outerCompositedCache = new Dictionary<string, Texture2D[]>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, OuterEngineCardBackup> _outerCardBackups = new Dictionary<string, OuterEngineCardBackup>(StringComparer.OrdinalIgnoreCase);
        private bool _outerCardsApplied;

        // Per-day state
        private bool _parseQueuedToday;
        private float _parseReadyTime;
        private float _nextSlowTick;

        // West Gate Path UI piggyback state
        private bool _westUiApplied;
        private readonly List<WestIconBackup> _westIcons = new List<WestIconBackup>(3);
        private TMP_Text _westInspectDescTmp;
        private string _westInspectOrigText;

        // Global FSM patch state (Hovel 3->2, Bomb Shelter 3->4)
        private bool _fsmPatchesApplied;
        private readonly List<IntOperator> _hovelMulActions = new List<IntOperator>(3);
        private IntCompare _shelterLimitCompare;

        // East Garden Stone Arbor cutscene bloom vine + Rustic Door shared doorway vine
        private GameObject _arborBloomGo;
        private GameObject _rusticDoorVineGo;
        private bool _arborBloomAnimating;
        private float _arborBloomAnimElapsed;

        // Active Outer Room tracking (/Standalone Rooms/* Spwn anchors + fallback Room Spawn Pools)
        private readonly List<Transform> _standaloneSpwnAnchors = new List<Transform>(8);
        private bool _standaloneAnchorsResolved;
        private int _lastStandaloneChildSig = -1;
        private int _lastPoolChildCount = -1;
        private int _activeOuterRoomId;
        private string _activeOuterRoomName = "";
        private Transform _activeOuterRoomTf;
        private GameObject _activeOuterVineRoot;
        private bool _outerRoomDecorated;
        private bool _outerRoomMechanicApplied;
        private float _outerRoomMechanicDueAt;
        private float _outerRoomMechanicStartAt;

        // Per-Outer-Room ongoing trackers
        // 1. Root Cellar dig luck
        private bool _rootCellarLuckActive;
        private FsmInt _cachedDigCountVar;
        private int _lastDigCount = -1;
        private int _lastDigGold = -1;
        private int _lastDigKeys = -1;
        private int _lastDigGems = -1;

        // 2. Shrine +2 extra days
        private bool _shrineActiveToday;
        private FsmInt _cachedBlessingDaysVar;
        private FsmString _cachedBlessingNameVar;
        private int _lastBlessingDays = -1;
        private string _lastBlessingName = "";

        // 3. Tomb +3 Steps on Dead Ends drafted today
        private bool _tombActiveToday;
        private int _lastInstRoomCount = -1;
        private readonly HashSet<int> _seenDraftedRoomIds = new HashSet<int>();

        public static bool IsUnlocked => PermanentUnlockManager.IsUnlocked(UnlockId);

        internal static void CaptureQuickSave(QuickSave.WorldAndRoomsQuickSaveData dst)
        {
            if (dst == null || _instance == null) return;
            dst.GardenersGraftOuterRoomName = _instance._activeOuterRoomName ?? "";
            dst.GardenersGraftOuterMechanicApplied = _instance._outerRoomMechanicApplied;
            dst.GardenersGraftRootCellarLuckActive = _instance._rootCellarLuckActive;
            dst.GardenersGraftShrineActive = _instance._shrineActiveToday;
            dst.GardenersGraftTombActive = _instance._tombActiveToday;
        }

        internal static void RestoreQuickSave(QuickSave.WorldAndRoomsQuickSaveData src)
        {
            if (src == null || _instance == null) return;
            _instance._activeOuterRoomName = src.GardenersGraftOuterRoomName ?? "";
            _instance._outerRoomMechanicApplied = src.GardenersGraftOuterMechanicApplied;
            _instance._rootCellarLuckActive = src.GardenersGraftRootCellarLuckActive;
            _instance._shrineActiveToday = src.GardenersGraftShrineActive;
            _instance._tombActiveToday = src.GardenersGraftTombActive;

            // Re-latch Shrine blessing baseline and Tomb seen-rooms to QuickLoaded state so
            // QuickLoad never grants duplicate +2 Shrine days or spurious +3 Steps per Dead End!
            var pers = ExpansionSceneCache.GetPersistentFsm();
            var daysVar = pers?.FsmVariables?.FindFsmInt("Blessing Days");
            var nameVar = pers?.FsmVariables?.FindFsmString("Blessing");
            _instance._cachedBlessingDaysVar = daysVar;
            _instance._cachedBlessingNameVar = nameVar;
            _instance._lastBlessingDays = daysVar != null ? daysVar.Value : -1;
            _instance._lastBlessingName = nameVar != null ? (nameVar.Value ?? "") : "";

            _instance._seenDraftedRoomIds.Clear();
            var gm = GridManager.Instance;
            var list = gm != null ? gm.InstantiatedRoomList : null;
            if (list != null)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var r = list[i];
                    if (r != null) _instance._seenDraftedRoomIds.Add(r.GetInstanceID());
                }
                _instance._lastInstRoomCount = list.Count;
            }

            // Re-bind _activeOuterRoomId to the newly restored Outer Room so RegisterActiveOuterRoom
            // does NOT re-run one-shot spawns (Shovel, +1 Luck, Toolshed, Hall Pass, Trading Post)!
            _instance._activeOuterRoomId = 0;
            _instance._activeOuterRoomTf = null;
            if (!string.IsNullOrEmpty(_instance._activeOuterRoomName))
            {
                var pool = ExpansionSceneCache.GetRoomSpawnPools();
                if (pool != null)
                {
                    for (int i = 0; i < pool.transform.childCount; i++)
                    {
                        var ch = pool.transform.GetChild(i);
                        if (ch == null || !ch.gameObject.activeInHierarchy) continue;
                        if (ch.position.x < 5.0f && ch.position.y > -10.0f)
                        {
                            _instance._activeOuterRoomId = ch.gameObject.GetInstanceID();
                            _instance._activeOuterRoomTf = ch;
                            _instance._outerRoomDecorated = false; // Allow vine visuals to re-attach cleanly without re-running mechanic!
                            break;
                        }
                    }
                }
            }
        }

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;

            PermanentUnlockManager.Register(new PermanentUnlockDefinition
            {
                Id = UnlockId,
                Eyebrow = "THE",
                Title = "Gardener's Graft",
                UnlockedLine1 = "HAS BEEN <b><size=128%>PERMANENTLY</size></b> UNLOCKED",
                UnlockedLine2 = "AND ADDED TO YOUR ESTATE.",
                BenefitDescription = "Living cuttings from the East Garden\nenrich every Outer Room.",
                ArtResourceName = UnlockArtRes,
                IconResourceName = GraftedWestIconRes,
                HideFromBlueprintStrip = true,
                UnlockAudioClipName = "Flames of Blue 3"
            });
        }

        public void OnNewDay(int dayNumber)
        {
            try
            {
                CleanupDayObjects();

                _parseQueuedToday = false;
                _parseReadyTime = Time.unscaledTime + 1.95f;
                _nextSlowTick = Time.unscaledTime + 0.43f;

                _westUiApplied = false;
                _westIcons.Clear();
                _westInspectDescTmp = null;
                _westInspectOrigText = null;

                _fsmPatchesApplied = false;
                _hovelMulActions.Clear();
                _shelterLimitCompare = null;
                _outerCardsApplied = false;
                _outerCardBackups.Clear();

                _standaloneSpwnAnchors.Clear();
                _standaloneAnchorsResolved = false;
                _lastStandaloneChildSig = -1;
                _lastPoolChildCount = -1;
                _activeOuterRoomId = 0;
                _activeOuterRoomName = "";
                _activeOuterRoomTf = null;
                _outerRoomDecorated = false;
                _outerRoomMechanicApplied = false;
                _outerRoomMechanicDueAt = 0f;
                _outerRoomMechanicStartAt = 0f;

                _rootCellarLuckActive = false;
                _cachedDigCountVar = null;
                _lastDigCount = -1;

                _shrineActiveToday = false;
                _cachedBlessingDaysVar = null;
                _cachedBlessingNameVar = null;
                _lastBlessingDays = -1;
                _lastBlessingName = "";

                _tombActiveToday = false;
                _lastInstRoomCount = -1;
                _seenDraftedRoomIds.Clear();
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[GardenersGraft] OnNewDay error: {ex.Message}");
            }
        }

        private void CleanupDayObjects()
        {
            if (_arborBloomGo != null) Object.Destroy(_arborBloomGo);
            _arborBloomGo = null;
            _arborBloomAnimating = false;
            _arborBloomAnimElapsed = 0f;

            if (_rusticDoorVineGo != null) Object.Destroy(_rusticDoorVineGo);
            _rusticDoorVineGo = null;

            if (_activeOuterVineRoot != null) Object.Destroy(_activeOuterVineRoot);
            _activeOuterVineRoot = null;
        }

        public void OnUpdate()
        {
            if (GridManager.Instance == null || BluePrinceFramework.Persistence.QuickSaveRuntimeGate.IsQuickLoadActive) return;

            float now = Time.unscaledTime;

            try
            {
                // 1. Kick off pure-managed off-thread vine OBJ parse once per process
                if (!_parseQueuedToday && now >= _parseReadyTime)
                {
                    _parseQueuedToday = true;
                    EnsureParseStarted();
                }

                // 2. Smooth upward helical climb animation around Man Statue B during unlock cutscene
                if (_arborBloomAnimating && _arborBloomGo != null)
                {
                    _arborBloomAnimElapsed += Mathf.Min(Time.unscaledDeltaTime, 0.05f);
                    float u = Mathf.Clamp01(_arborBloomAnimElapsed / 2.05f);
                    float eased = u * u * (3f - 2f * u);
                    // Anchor vertical climb smoothly from the pedestal base (localY = -0.62) upward around the statue!
                    float sy = Mathf.Lerp(0.04f, 1.0f, eased);
                    float sxz = Mathf.Lerp(0.88f, 1.0f, Mathf.Clamp01(eased * 1.4f));
                    var pivot = _arborBloomGo.transform.Find("ClimbPivot");
                    if (pivot != null)
                        pivot.localScale = new Vector3(sxz, sy, sxz);
                    else
                        _arborBloomGo.transform.localScale = new Vector3(sxz, sy, sxz);
                    if (u >= 1f) _arborBloomAnimating = false;
                }

                if (!IsUnlocked) return;

                // 3. Delayed Outer Room mechanic (waits cleanly until vanilla room spawners like Toolshed's 'Go Items Random' reach Complete!)
                if (_activeOuterRoomTf != null && !_outerRoomMechanicApplied && now >= _outerRoomMechanicDueAt)
                {
                    bool timedOut = (now - _outerRoomMechanicStartAt) >= 20.0f;
                    if (ApplyOuterRoomMechanic(_activeOuterRoomName, _activeOuterRoomTf, timedOut))
                        _outerRoomMechanicApplied = true;
                    else
                        _outerRoomMechanicDueAt = now + 0.25f;
                }

                // 4. Slow throttled tick (~3 Hz) — zero-alloc steady state!
                if (now < _nextSlowTick) return;
                _nextSlowTick = now + 0.31f;

                if (!_westUiApplied)
                    SyncWestGatePathBlueprintUi(unlocked: true);

                if (!_fsmPatchesApplied)
                    SyncGlobalFsmPatches(unlocked: true);

                if (!_outerCardsApplied)
                    SyncOuterRoomDraftCards(unlocked: true);

                // Spawn persistent Stone Arbor bloom vine + shared Outer Room Rustic Doorway vine once unlocked & parsed
                if (EnsureVinesUploaded())
                {
                    if (_arborBloomGo == null)
                        SpawnStoneArborVine(animate: false);
                    if (_rusticDoorVineGo == null)
                        SpawnRusticDoorwayVine();
                }

                // Detect drafted Outer Room whenever Room Spawn Pools child count changes
                TickOuterRoomDetection(now);

                // Decorate Outer Room with Mock-C climbing vines once uploaded
                if (_activeOuterRoomTf != null && !_outerRoomDecorated && EnsureVinesUploaded())
                {
                    _outerRoomDecorated = true;
                    DecorateOuterRoomWithVines(_activeOuterRoomName, _activeOuterRoomTf);
                }

                // Per-Outer-Room ongoing watchers (only active when that specific Outer Room was drafted today!)
                if (_rootCellarLuckActive) TickRootCellarDigLuck();
                if (_shrineActiveToday) TickShrineBlessingExtension();
                if (_tombActiveToday) TickTombDeadEndRefund();
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[GardenersGraft] OnUpdate error: {ex.Message}");
            }
        }


        // ====================================================================
        // Unlock Trigger (Called by EastGardenHedgeMazeController Solution 1)
        // ====================================================================
        public static bool TryTriggerHedgeMazeUnlock(bool replayIfUnlocked = false)
        {
            if (_instance == null) return false;
            if (PermanentUnlockManager.IsSequenceRunning) return false;
            if (!replayIfUnlocked && IsUnlocked) return false;

            // Guarantee the helical statue vine is loaded immediately so Frame 1 of the cutscene ALWAYS shows it!
            _instance.EnsureStatueVineLoadedImmediate();
            Vector3 lookCenter = _instance.SpawnStoneArborVine(animate: true);

            ExpansionAudioService.PlayOneShot2D("Parlor Wind Up Key", 0.55f, 1.0f, MixerBus.Gameplay);

            bool started = PermanentUnlockManager.TriggerUnlock(
                UnlockId,
                preFadeAnimDelay: 2.40f,
                cameraLookTarget: lookCenter,
                onCompleted: () =>
                {
                    if (_instance != null)
                    {
                        _instance._westUiApplied = false;
                        _instance._fsmPatchesApplied = false;
                        _instance._outerCardsApplied = false;
                        _instance.SyncWestGatePathBlueprintUi(unlocked: true);
                        _instance.SyncGlobalFsmPatches(unlocked: true);
                        _instance.SyncOuterRoomDraftCards(unlocked: true);
                    }
                },
                forceReplayEvenIfUnlocked: replayIfUnlocked);

            if (started)
            {
                _instance._westUiApplied = false;
                _instance._fsmPatchesApplied = false;
                ExpansionCore.DebugInfo("[GardenersGraft] Triggered Permanent Unlock sequence from East Garden Hedge Maze Solution 1!");
            }

            return started;
        }

#if DEBUG
        public static void DebugSetUnlocked(bool unlocked, bool playCutscene = false)
        {
            if (_instance == null) return;
            if (unlocked && playCutscene)
            {
                PermanentUnlockManager.SetUnlockedForDebug(UnlockId, false, saveNow: false);
                TryTriggerHedgeMazeUnlock(replayIfUnlocked: true);
                return;
            }

            PermanentUnlockManager.SetUnlockedForDebug(UnlockId, unlocked, saveNow: true);
            _instance._westUiApplied = false;
            _instance._fsmPatchesApplied = false;
            _instance._outerCardsApplied = false;
            _instance.SyncWestGatePathBlueprintUi(unlocked);
            _instance.SyncGlobalFsmPatches(unlocked);
            _instance.SyncOuterRoomDraftCards(unlocked);

            if (!unlocked)
            {
                _instance.CleanupDayObjects();
                _instance._outerRoomDecorated = false;
                _instance._outerRoomMechanicApplied = false;
                _instance._rootCellarLuckActive = false;
                _instance._shrineActiveToday = false;
                _instance._tombActiveToday = false;
            }
            else if (_instance._activeOuterRoomTf != null)
            {
                _instance._outerRoomDecorated = false;
                _instance._outerRoomMechanicApplied = false;
                _instance._outerRoomMechanicDueAt = Time.unscaledTime + 0.1f;
            }

            ExpansionCore.DebugInfo($"[GardenersGraft] Debug unlocked state -> {unlocked}.");
        }

        public static string DebugGetStatus()
        {
            if (_instance == null) return "GardenersGraft: uninitialized";
            int hovelMul = _instance._hovelMulActions.Count > 0 ? _instance._hovelMulActions[0].integer2.Value : -1;
            int shelterLim = _instance._shelterLimitCompare != null ? _instance._shelterLimitCompare.integer2.Value : -1;
            return $"GardenersGraft: unlocked={IsUnlocked}, westUi={_instance._westUiApplied}({_instance._westIcons.Count} icons), " +
                   $"hovelMul={hovelMul}, shelterLimit={shelterLim}, outerRoom='{_instance._activeOuterRoomName}', " +
                   $"vines={_instance._outerRoomDecorated}, mech={_instance._outerRoomMechanicApplied}, " +
                   $"rootLuck={_instance._rootCellarLuckActive}, shrine={_instance._shrineActiveToday}, tomb={_instance._tombActiveToday}";
        }
#endif

        // ====================================================================
        // 1. West Gate Path Blueprint (Tab) Menu Piggyback (Icon + Inspect Text)
        // ====================================================================
        private void SyncWestGatePathBlueprintUi(bool unlocked)
        {
            try
            {
                var uiCam = GameObject.Find("/UI OVERLAY CAM");
                if (uiCam == null) return;

                var bpRoot = uiCam.transform.Find("MENU/Blue Print ");
                if (bpRoot == null) return;

                // A. Upgrade West Path Icon across all 3 vanilla Permanent Additions layouts (4, 5, 6)
                //    Use a dedicated child MeshRenderer (`CotR_WestPathGraftVisual`) while hiding the parent
                //    MeshRenderer so vanilla hover/click FSM material swaps NEVER corrupt our custom UV01 visual!
                if (_westIcons.Count == 0)
                {
                    var permRoot = bpRoot.Find("PERMANENT ADDITIONS");
                    if (permRoot != null)
                    {
                        string[] layouts = { "4", "5", "6" };
                        for (int i = 0; i < layouts.Length; i++)
                        {
                            var iconTf = permRoot.Find($"{layouts[i]}/West Path Icon");
                            if (iconTf == null) continue;
                            var mf = iconTf.GetComponent<MeshFilter>();
                            var mr = iconTf.GetComponent<MeshRenderer>();
                            if (mf == null || mr == null || mf.sharedMesh == null) continue;

                            _westIcons.Add(new WestIconBackup
                            {
                                IconTf = iconTf,
                                Filter = mf,
                                OriginalRenderer = mr,
                                OriginalMesh = mf.sharedMesh
                            });
                        }
                    }
                }

                Texture2D graftedTex = unlocked ? NativeBlueprintUi.LoadEmbeddedPermanentUnlockPng(GraftedWestIconRes) : null;
                if (unlocked && graftedTex != null)
                {
                    graftedTex.wrapMode = TextureWrapMode.Clamp;
                    graftedTex.filterMode = FilterMode.Bilinear;
                }

                for (int i = 0; i < _westIcons.Count; i++)
                {
                    var slot = _westIcons[i];
                    if (slot.IconTf == null || slot.OriginalRenderer == null) continue;

                    if (unlocked && graftedTex != null)
                    {
                        if (slot.GraftChildGo == null)
                        {
                            var existing = slot.IconTf.Find("CotR_WestPathGraftVisual");
                            if (existing != null)
                            {
                                slot.GraftChildGo = existing.gameObject;
                                slot.GraftChildRenderer = existing.GetComponent<MeshRenderer>();
                            }
                            else
                            {
                                var childGo = new GameObject("CotR_WestPathGraftVisual");
                                childGo.transform.SetParent(slot.IconTf, false);
                                childGo.transform.localPosition = Vector3.zero;
                                childGo.transform.localRotation = Quaternion.identity;
                                childGo.transform.localScale = Vector3.one;
                                childGo.layer = slot.IconTf.gameObject.layer;

                                var cmf = childGo.AddComponent<MeshFilter>();
                                cmf.sharedMesh = CloneMeshWithFullUv01(slot.OriginalMesh);
                                var cmr = childGo.AddComponent<MeshRenderer>();
                                cmr.sharedMaterial = GetOrCreateWestGraftMaterial(slot.OriginalRenderer.sharedMaterial, graftedTex);
                                cmr.shadowCastingMode = ShadowCastingMode.Off;
                                cmr.receiveShadows = false;

                                slot.GraftChildGo = childGo;
                                slot.GraftChildRenderer = cmr;
                            }
                        }

                        if (slot.GraftChildGo != null) slot.GraftChildGo.SetActive(true);
                        slot.OriginalRenderer.enabled = false;
                    }
                    else
                    {
                        if (slot.GraftChildGo != null) slot.GraftChildGo.SetActive(false);
                        slot.OriginalRenderer.enabled = true;
                    }
                }

                // B. Update vanilla WEST GATE inspect card body prose (`Prescription (2)`, 1820modern SDF!)
                //    NEVER append to `Description (1)` which is the large calligraphic "West Gate" title!
                if (_westInspectDescTmp == null)
                {
                    var descTf = bpRoot.Find("TEXT/INVENTORY INSPECT/Inventory Descriptions/WEST GATE/GameObject (1)/Prescription (2)");
                    if (descTf != null)
                    {
                        _westInspectDescTmp = descTf.GetComponent<TMP_Text>();
                        if (_westInspectDescTmp != null)
                            _westInspectOrigText = _westInspectDescTmp.text ?? "";
                    }
                }

                if (_westInspectDescTmp != null && _westInspectOrigText != null)
                {
                    if (unlocked)
                    {
                        if (_westInspectDescTmp.text == null || !_westInspectDescTmp.text.Contains("Living cuttings"))
                        {
                            const string marker = "<i>(Permanent changes";
                            const string graftBlock =
                                "Living cuttings from the <b>EAST GARDEN</b>\n" +
                                "enrich every <b>OUTER ROOM</b>.\n\n";

                            int idx = _westInspectOrigText.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                            string updated;
                            if (idx >= 0)
                            {
                                string before = _westInspectOrigText.Substring(0, idx).TrimEnd();
                                string after = _westInspectOrigText.Substring(idx);
                                updated = before + "\n\n" + graftBlock + after;
                            }
                            else
                            {
                                updated = _westInspectOrigText.TrimEnd() + "\n\n" + graftBlock.TrimEnd();
                            }

                            _westInspectDescTmp.text = updated;
                            _westInspectDescTmp.ForceMeshUpdate(true, true);
                        }
                    }
                    else
                    {
                        _westInspectDescTmp.text = _westInspectOrigText;
                        _westInspectDescTmp.ForceMeshUpdate(true, true);
                    }
                }

                if (_westIcons.Count > 0)
                {
                    _westUiApplied = true;
                    ExpansionCore.DebugInfo($"[GardenersGraft] Synced West Gate Path Blueprint UI (unlocked={unlocked}, icons={_westIcons.Count}, inspectDesc={_westInspectDescTmp != null}).");
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[GardenersGraft] SyncWestGatePathBlueprintUi error: {ex.Message}");
            }
        }

        private static Material GetOrCreateWestGraftMaterial(Material baseMat, Texture2D graftedTex)
        {
            if (_cachedWestGraftMat != null) return _cachedWestGraftMat;
            var mat = new Material(baseMat) // perf-ok: one-shot process cache with DontUnloadUnusedAsset
            {
                name = "CotR_WestPathGraftIconMat",
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            if (mat.HasProperty("_MainTex"))
                mat.SetTexture("_MainTex", graftedTex);
            else
                mat.mainTexture = graftedTex;
            _cachedWestGraftMat = mat;
            return _cachedWestGraftMat;
        }

        private static Mesh CloneMeshWithFullUv01(Mesh src)
        {
            if (src == null) return null;
            try
            {
                var verts = src.vertices;
                var norms = src.normals;
                var tris = src.triangles;
                var oldUv = src.uv;
                if (verts == null || verts.Length == 0 || oldUv == null || oldUv.Length != verts.Length)
                    return null;

                float uMin = float.MaxValue, uMax = float.MinValue;
                float vMin = float.MaxValue, vMax = float.MinValue;
                for (int i = 0; i < oldUv.Length; i++)
                {
                    Vector2 uv = oldUv[i];
                    if (uv.x < uMin) uMin = uv.x;
                    if (uv.x > uMax) uMax = uv.x;
                    if (uv.y < vMin) vMin = uv.y;
                    if (uv.y > vMax) vMax = uv.y;
                }

                float du = Mathf.Max(1e-5f, uMax - uMin);
                float dv = Mathf.Max(1e-5f, vMax - vMin);
                var newUv = new Vector2[oldUv.Length];
                for (int i = 0; i < oldUv.Length; i++)
                {
                    newUv[i] = new Vector2(
                        Mathf.Clamp01((oldUv[i].x - uMin) / du),
                        Mathf.Clamp01((oldUv[i].y - vMin) / dv));
                }

                var m = new Mesh
                {
                    name = "CotR_WestPathGraftQuad",
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                m.vertices = verts;
                if (norms != null && norms.Length == verts.Length) m.normals = norms;
                m.uv = newUv;
                m.triangles = tris;
                m.RecalculateBounds();
                return m;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[GardenersGraft] CloneMeshWithFullUv01 failed: {ex.Message}");
                return null;
            }
        }

        // ====================================================================
        // 2. Global FSM Patches: Hovel (3->2 Steps/Gem) & Bomb Shelter (3->4 Shields)
        // ====================================================================
        private void SyncGlobalFsmPatches(bool unlocked)
        {
            try
            {
                // A. Hovel 2-to-1 Steps-per-Gem on DRAFT PLAN 1, 2, 3 ("STEP Multiplication" state)
                if (_hovelMulActions.Count == 0)
                {
                    var draftUi = GameObject.Find("/__SYSTEM/THE DRAFT/anchor/DRAFT UI");
                    if (draftUi != null)
                    {
                        for (int slot = 1; slot <= 3; slot++)
                        {
                            var planTf = draftUi.transform.Find($"DRAFT PLAN {slot}");
                            if (planTf == null) continue;
                            var fsms = planTf.GetComponents<PlayMakerFSM>();
                            for (int f = 0; f < fsms.Length; f++)
                            {
                                var fsm = fsms[f];
                                if (fsm == null || fsm.Fsm == null) continue;
                                var states = fsm.Fsm.States;
                                if (states == null) continue;
                                for (int s = 0; s < states.Length; s++)
                                {
                                    var st = states[s];
                                    if (st == null || !string.Equals(st.Name, "STEP Multiplication", StringComparison.OrdinalIgnoreCase))
                                        continue;
                                    st.LoadActions();
                                    var actions = st.Actions;
                                    if (actions == null) continue;
                                    for (int a = 0; a < actions.Length; a++)
                                    {
                                        var op = actions[a]?.TryCast<IntOperator>();
                                        if (op != null && op.operation == IntOperator.Operation.Multiply &&
                                            op.integer2 != null && (op.integer2.Value == 3 || op.integer2.Value == 2))
                                        {
                                            _hovelMulActions.Add(op);
                                            break;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }

                int targetHovelMul = unlocked ? 2 : 3;
                for (int i = 0; i < _hovelMulActions.Count; i++)
                {
                    var op = _hovelMulActions[i];
                    if (op != null && op.integer2 != null)
                        op.integer2.Value = targetHovelMul;
                }

                // B. Bomb Shelter 4 Red Rooms (up from 3) on PLAN MANAGEMENT
                if (_shelterLimitCompare == null)
                {
                    var pmGo = GameObject.Find("/__SYSTEM/THE DRAFT/PLAN MANAGEMENT");
                    var pmFsm = pmGo != null ? pmGo.GetComponent<PlayMakerFSM>() : null;
                    if (pmFsm != null && pmFsm.Fsm != null && pmFsm.Fsm.States != null)
                    {
                        var states = pmFsm.Fsm.States;
                        for (int s = 0; s < states.Length; s++)
                        {
                            var st = states[s];
                            if (st == null) continue;
                            st.LoadActions();
                            var actions = st.Actions;
                            if (actions == null || actions.Length < 5) continue;

                            bool readsBombShelter = false;
                            IntCompare candidate = null;
                            for (int a = 0; a < actions.Length; a++)
                            {
                                var gfb = actions[a]?.TryCast<GetFsmBool>();
                                if (gfb != null && gfb.variableName != null &&
                                    string.Equals(gfb.variableName.Value, "Bomb  Shelter", StringComparison.OrdinalIgnoreCase))
                                {
                                    readsBombShelter = true;
                                }
                                var cmp = actions[a]?.TryCast<IntCompare>();
                                if (cmp != null && cmp.integer2 != null && (cmp.integer2.Value == 3 || cmp.integer2.Value == 4))
                                {
                                    candidate = cmp;
                                }
                            }

                            if (readsBombShelter && candidate != null)
                            {
                                _shelterLimitCompare = candidate;
                                break;
                            }
                        }
                    }
                }

                if (_shelterLimitCompare != null && _shelterLimitCompare.integer2 != null)
                    _shelterLimitCompare.integer2.Value = unlocked ? 4 : 3;

                if (_hovelMulActions.Count > 0 || _shelterLimitCompare != null)
                {
                    _fsmPatchesApplied = true;
                    ExpansionCore.DebugInfo($"[GardenersGraft] Synced FSM patches: Hovel={targetHovelMul} Steps/Gem ({_hovelMulActions.Count} slots), BombShelter={(_shelterLimitCompare != null ? _shelterLimitCompare.integer2.Value : -1)} Red Rooms.");
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[GardenersGraft] SyncGlobalFsmPatches error: {ex.Message}");
            }
        }

        // ====================================================================
        // 2B. Outer Room Draft Card & Directory Overrides (All 8 Outer Rooms)
        //     Composites transparent Gardener's Graft overlays onto each Room Engine's
        //     live *_textless textures (same zero-copyright pattern as YellowShopUpgrades).
        // ====================================================================
        private void SyncOuterRoomDraftCards(bool unlocked)
        {
            try
            {
                var engines = ExpansionSceneCache.GetRoomEngines();
                if (engines == null) return;

                int updated = 0;
                for (int r = 0; r < OuterRoomCardDefs.Length; r++)
                {
                    var def = OuterRoomCardDefs[r];
                    var engineTf = engines.transform.Find(def.EngineName);
                    var fsm = engineTf != null ? engineTf.GetComponent<PlayMakerFSM>() : null;
                    if (fsm == null || fsm.FsmVariables == null) continue;

                    // Snapshot vanilla textures & description once per day before mutating
                    if (!_outerCardBackups.TryGetValue(def.EngineName, out var backup))
                    {
                        backup = new OuterEngineCardBackup();
                        for (int i = 0; i < 4; i++)
                        {
                            string slot = CardOrientationSlots[i];
                            backup.OrigCards[i] = fsm.FsmVariables.FindFsmTexture(slot)?.Value;
                            backup.OrigTextless[i] = fsm.FsmVariables.FindFsmTexture(slot + "_textless")?.Value;
                        }
                        var descVar0 = fsm.FsmVariables.FindFsmString("DESCRIPTION")
                                    ?? fsm.FsmVariables.FindFsmString("description");
                        backup.OrigDescription = descVar0 != null ? (descVar0.Value ?? "") : "";
                        _outerCardBackups[def.EngineName] = backup;
                    }

                    var descVar = fsm.FsmVariables.FindFsmString("DESCRIPTION")
                               ?? fsm.FsmVariables.FindFsmString("description");

                    if (!unlocked)
                    {
                        for (int i = 0; i < 4; i++)
                        {
                            if (backup.OrigCards[i] == null) continue;
                            var slotVar = fsm.FsmVariables.FindFsmTexture(CardOrientationSlots[i]);
                            if (slotVar != null) slotVar.Value = backup.OrigCards[i];
                        }
                        if (descVar != null) descVar.Value = backup.OrigDescription;
                        updated++;
                        continue;
                    }

                    if (!_outerCompositedCache.TryGetValue(def.EngineName, out var cards) || cards == null || cards.Length < 4 || cards[0] == null)
                    {
                        var ov = LoadOuterCardOverlay(def.ResourceKey);
                        if (ov == null) continue;

                        cards = new Texture2D[4];
                        Texture fallbackNorthTextless = backup.OrigTextless[0] ?? backup.OrigCards[0];
                        for (int i = 0; i < 4; i++)
                        {
                            Texture baseTex = backup.OrigTextless[i] ?? backup.OrigCards[i] ?? fallbackNorthTextless;
                            if (baseTex == null) continue;
                            // Reuse identical base texture composite if e.g. EAST/SOUTH/WEST share NORTH_textless
                            Texture2D reused = null;
                            for (int prev = 0; prev < i; prev++)
                            {
                                Texture prevBase = backup.OrigTextless[prev] ?? backup.OrigCards[prev] ?? fallbackNorthTextless;
                                if (prevBase != null && prevBase.Pointer == baseTex.Pointer && cards[prev] != null)
                                {
                                    reused = cards[prev];
                                    break;
                                }
                            }
                            cards[i] = reused ?? CompositeOuterCardTexture(baseTex, ov, $"CotR_GraftCard_{def.ResourceKey}_{CardOrientationSlots[i]}");
                        }
                        _outerCompositedCache[def.EngineName] = cards;
                    }

                    for (int i = 0; i < 4; i++)
                    {
                        if (cards[i] == null) continue;
                        var slotVar = fsm.FsmVariables.FindFsmTexture(CardOrientationSlots[i]);
                        if (slotVar != null && slotVar.Value != null)
                            slotVar.Value = cards[i];
                    }

                    if (descVar != null && !string.IsNullOrEmpty(def.DirectoryAddendum))
                    {
                        string baseDesc = backup.OrigDescription ?? "";
                        descVar.Value = baseDesc.IndexOf("Gardener's Graft", StringComparison.OrdinalIgnoreCase) >= 0
                            ? baseDesc
                            : (baseDesc + def.DirectoryAddendum);
                    }

                    updated++;
                }

                if (updated > 0)
                {
                    _outerCardsApplied = true;
                    ExpansionCore.DebugInfo($"[GardenersGraft] Synced Outer Room draft cards & directory notes (unlocked={unlocked}, rooms={updated}/{OuterRoomCardDefs.Length}).");
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[GardenersGraft] SyncOuterRoomDraftCards error: {ex.Message}");
            }
        }

        private static Texture2D LoadOuterCardOverlay(string resourceKey)
        {
            if (_outerOverlayCache.TryGetValue(resourceKey, out var cached) && cached != null)
                return cached;

            string resName = $"BluePrinceExpansion.GraftOuterCards.{resourceKey}.png";
            try
            {
                byte[] bytes = ReadEmbeddedBytes(resName);
                if (bytes == null || bytes.Length == 0)
                {
                    ExpansionCore.Log.Warning($"[GardenersGraft] Embedded Outer Room card overlay missing: '{resName}'.");
                    return null;
                }

                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false) // perf-ok: one-shot process-cached overlay texture
                {
                    name = $"CotR_GraftOverlay_{resourceKey}",
                    hideFlags = HideFlags.DontUnloadUnusedAsset,
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };
                if (!ImageConversion.LoadImage(tex, bytes, markNonReadable: false))
                {
                    Object.Destroy(tex);
                    return null;
                }
                _outerOverlayCache[resourceKey] = tex;
                return tex;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[GardenersGraft] Failed loading overlay '{resName}': {ex.Message}");
                return null;
            }
        }

        private static Texture2D CompositeOuterCardTexture(Texture baseTex, Texture2D overlayTex, string texName)
        {
            if (baseTex == null) return overlayTex;
            if (overlayTex == null) return null;

            const int size = 512;
            var prevRt = RenderTexture.active;
            RenderTexture rt = null;
            try
            {
                rt = new RenderTexture(size, size, 0, RenderTextureFormat.ARGB32);
                rt.Create();
                Graphics.Blit(baseTex, rt);
                RenderTexture.active = rt;

                var result = new Texture2D(size, size, TextureFormat.RGBA32, false) // perf-ok: one-shot process-cached composited card texture
                {
                    name = texName,
                    hideFlags = HideFlags.DontUnloadUnusedAsset,
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };
                result.ReadPixels(new Rect(0, 0, size, size), 0, 0, false);

                if (overlayTex.width == size && overlayTex.height == size)
                {
                    var basePx = result.GetPixels32();
                    var ovPx = overlayTex.GetPixels32();
                    int len = Math.Min(basePx.Length, ovPx.Length);
                    for (int i = 0; i < len; i++)
                    {
                        var src = ovPx[i];
                        int a = src.a;
                        if (a == 0) continue;
                        if (a == 255)
                        {
                            basePx[i] = src;
                            continue;
                        }
                        var dst = basePx[i];
                        int invA = 255 - a;
                        byte r = (byte)((src.r * a + dst.r * invA + 127) / 255);
                        byte g = (byte)((src.g * a + dst.g * invA + 127) / 255);
                        byte b = (byte)((src.b * a + dst.b * invA + 127) / 255);
                        basePx[i] = new Color32(r, g, b, 255);
                    }
                    result.SetPixels32(basePx);
                }

                result.Apply(false, false);
                return result;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[GardenersGraft] CompositeOuterCardTexture('{texName}') failed: {ex.Message}");
                return null;
            }
            finally
            {
                RenderTexture.active = prevRt;
                if (rt != null)
                {
                    rt.Release();
                    Object.Destroy(rt);
                }
            }
        }

        // ====================================================================
        // 3. Outer Room Detection (Change-Driven via /Standalone Rooms/* Spwn + Room Spawn Pools)
        // ====================================================================
        private static readonly string[] StandaloneSpawnAnchorNames =
        {
            "Tomb Spwn", "Bomb Shelter Spwn", "Trading Post Spwn",
            "Shrine Spwn", "Schoolhouse Spwn", "Root Hovel Shed Spawn"
        };

        private static readonly HashSet<string> CanonicalOuterRoomNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Root Cellar", "Toolshed", "Hovel", "Bomb Shelter",
            "Schoolhouse", "Shrine", "Tomb", "Trading Post"
        };

        private void EnsureStandaloneSpawnAnchors()
        {
            if (_standaloneAnchorsResolved) return;
            var root = GameObject.Find("/Standalone Rooms");
            if (root == null) return;
            _standaloneAnchorsResolved = true;
            _standaloneSpwnAnchors.Clear();
            for (int i = 0; i < StandaloneSpawnAnchorNames.Length; i++)
            {
                var t = root.transform.Find(StandaloneSpawnAnchorNames[i]);
                if (t != null) _standaloneSpwnAnchors.Add(t);
            }
        }

        private void TickOuterRoomDetection(float now)
        {
            EnsureStandaloneSpawnAnchors();

            // 1. Primary path: check the 6 vanilla /Standalone Rooms/* Spwn containers (O(6) integer sum!)
            int sig = 0;
            for (int i = 0; i < _standaloneSpwnAnchors.Count; i++)
            {
                var a = _standaloneSpwnAnchors[i];
                if (a != null) sig = sig * 17 + a.childCount;
            }

            if (sig != _lastStandaloneChildSig)
            {
                _lastStandaloneChildSig = sig;
                for (int i = 0; i < _standaloneSpwnAnchors.Count; i++)
                {
                    var a = _standaloneSpwnAnchors[i];
                    if (a == null) continue;
                    for (int c = 0; c < a.childCount; c++)
                    {
                        var ch = a.GetChild(c);
                        if (ch == null || !ch.gameObject.activeInHierarchy) continue;
                        string norm = NormalizeOuterRoomName(ch.name);
                        if (!CanonicalOuterRoomNames.Contains(norm)) continue;
                        RegisterActiveOuterRoom(ch, norm, now);
                        return;
                    }
                }
            }

            // 2. Fallback path: check /__SYSTEM/Room Spawn Pools in case a room spawned there near Standalone Rooms
            var pool = ExpansionSceneCache.GetRoomSpawnPools();
            if (pool == null) return;

            int count = pool.transform.childCount;
            if (count == _lastPoolChildCount && _activeOuterRoomTf != null)
                return;
            _lastPoolChildCount = count;

            for (int i = 0; i < count; i++)
            {
                var ch = pool.transform.GetChild(i);
                if (ch == null || !ch.gameObject.activeInHierarchy) continue;
                Vector3 pos = ch.position;
                if (pos.y < -50f) continue;

                string norm = NormalizeOuterRoomName(ch.name);
                if (!CanonicalOuterRoomNames.Contains(norm)) continue;

                float dx = pos.x - OuterRoomCenter.x;
                float dz = pos.z - OuterRoomCenter.z;
                if (dx * dx + dz * dz > 900.0f) continue;

                RegisterActiveOuterRoom(ch, norm, now);
                return;
            }
        }

        private void RegisterActiveOuterRoom(Transform roomTf, string normName, float now)
        {
            int id = roomTf.gameObject.GetInstanceID();
            if (id == _activeOuterRoomId) return;

            _activeOuterRoomId = id;
            _activeOuterRoomTf = roomTf;
            _activeOuterRoomName = normName;
            _outerRoomDecorated = false;
            _outerRoomMechanicApplied = false;
            _outerRoomMechanicStartAt = now;
            // Wait 0.65s initially; Toolshed also waits for vanilla 'Go Items Random' FSM to reach Complete!
            _outerRoomMechanicDueAt = now + 0.65f;

            ExpansionCore.DebugInfo($"[GardenersGraft] Detected drafted Outer Room '{_activeOuterRoomName}' (raw='{roomTf.name}', pos={roomTf.position}).");
        }

        private static string NormalizeOuterRoomName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string s = raw;
            int idx = s.IndexOf("(Clone)", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0) s = s.Substring(0, idx);
            return s.Trim();
        }

        // ====================================================================
        // 4. Per-Outer-Room Mechanics (All 8 Rooms)
        // ====================================================================
        private bool ApplyOuterRoomMechanic(string roomName, Transform roomTf, bool timedOut)
        {
            if (roomTf == null || string.IsNullOrEmpty(roomName)) return true;

            if (string.Equals(roomName, "Root Cellar", StringComparison.OrdinalIgnoreCase))
            {
                ApplyRootCellarUpgrade(roomTf);
            }
            else if (string.Equals(roomName, "Toolshed", StringComparison.OrdinalIgnoreCase))
            {
                return ApplyToolshedUpgrade(roomTf, timedOut);
            }
            else if (string.Equals(roomName, "Schoolhouse", StringComparison.OrdinalIgnoreCase))
            {
                ApplySchoolhouseUpgrade(roomTf);
            }
            else if (string.Equals(roomName, "Trading Post", StringComparison.OrdinalIgnoreCase))
            {
                ApplyTradingPostUpgrade(roomTf);
            }
            else if (string.Equals(roomName, "Shrine", StringComparison.OrdinalIgnoreCase))
            {
                ActivateShrineUpgrade();
            }
            else if (string.Equals(roomName, "Tomb", StringComparison.OrdinalIgnoreCase))
            {
                ActivateTombUpgrade();
            }
            else if (string.Equals(roomName, "Hovel", StringComparison.OrdinalIgnoreCase))
            {
                SyncGlobalFsmPatches(unlocked: true);
                ExpansionCore.DebugInfo("[GardenersGraft] Hovel active -> 2 Steps per Gem exchange rate active.");
            }
            else if (string.Equals(roomName, "Bomb Shelter", StringComparison.OrdinalIgnoreCase))
            {
                SyncGlobalFsmPatches(unlocked: true);
                ExpansionCore.DebugInfo("[GardenersGraft] Bomb Shelter active -> protects 4 Red Rooms.");
            }

            return true;
        }

        // 4.1 Root Cellar: Guaranteed Shovel + modest dig luck boost
        private void ApplyRootCellarUpgrade(Transform roomTf)
        {
            _rootCellarLuckActive = true;
            TryInitRootCellarDigWatcher();

            // Modest native luck bump (+1 on Luck Calculator if it exposes an integer luck offset)
            TryBoostLuckCalculatorOnce();

            // Guaranteed Shovel (skip if player already owns Shovel or room already spawned one)
            if (!PlayerHasOrRoomContainsItem("SHOVEL", roomTf))
            {
                // NOTE: Root Cellar's `_GAMEPLAY/_Pickup Items` has localRotation (0, 90, 0) relative to roomTf!
                // Verified against _Pickup Items children: DIRT (1.83, -1.62, 1.37) & SLEDGE HAMMER SPWN (2.97, -1.57, -1.16).
                Transform anchorSpace = roomTf.Find("_GAMEPLAY/_Pickup Items") ?? roomTf;
                Vector3 localAnchor = new Vector3(2.25f, -1.58f, -0.75f);
                Vector3 worldPos = anchorSpace.TransformPoint(localAnchor);
                worldPos = GroundSnapPoint(worldPos, maxUp: 1.2f, maxDown: 2.0f, yOffset: 0.04f);
                Quaternion worldRot = anchorSpace.rotation * Quaternion.Euler(0f, 35f, 0f);
                if (SpawnVanillaPickupPrefab("SHOVEL", worldPos, worldRot, roomTf, "CotR_Graft_RootCellar_Shovel") != null)
                    ExpansionCore.DebugInfo($"[GardenersGraft] Root Cellar -> spawned guaranteed Shovel at {worldPos} + activated dig luck boost.");
            }
            else
            {
                ExpansionCore.DebugInfo("[GardenersGraft] Root Cellar -> Shovel already owned/present; dig luck boost active.");
            }
        }

        private void TryInitRootCellarDigWatcher()
        {
            var gmGo = GameObject.Find("/Global Manager");
            var gmFsm = gmGo != null ? gmGo.GetComponent<PlayMakerFSM>() : null;
            if (gmFsm != null && gmFsm.FsmVariables != null)
                _cachedDigCountVar = gmFsm.FsmVariables.FindFsmInt("Dig count");

            _lastDigCount = _cachedDigCountVar != null ? _cachedDigCountVar.Value : -1;
            _lastDigGold = GameBridge.Count("Gold");
            _lastDigKeys = GameBridge.Count("Keys");
            _lastDigGems = GameBridge.Count("Gems");
        }

        private static void TryBoostLuckCalculatorOnce()
        {
            try
            {
                var luckGo = GameObject.Find("/__SYSTEM/Luck Calculator");
                var fsm = luckGo != null ? luckGo.GetComponent<PlayMakerFSM>() : null;
                if (fsm == null || fsm.FsmVariables == null) return;
                var ints = fsm.FsmVariables.IntVariables;
                if (ints == null) return;
                for (int i = 0; i < ints.Length; i++)
                {
                    var v = ints[i];
                    if (v == null || string.IsNullOrEmpty(v.Name)) continue;
                    if (v.Name.IndexOf("luck", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        v.Value += 1;
                        ExpansionCore.DebugInfo($"[GardenersGraft] Root Cellar -> bumped Luck Calculator '{v.Name}' by +1 (now {v.Value}).");
                        return;
                    }
                }
            }
            catch { }
        }

        private void TickRootCellarDigLuck()
        {
            if (_cachedDigCountVar == null) return;
            int curDigs = _cachedDigCountVar.Value;
            if (curDigs <= _lastDigCount)
            {
                _lastDigGold = GameBridge.Count("Gold");
                _lastDigKeys = GameBridge.Count("Keys");
                _lastDigGems = GameBridge.Count("Gems");
                return;
            }

            _lastDigCount = curDigs;
            int curGold = GameBridge.Count("Gold");
            int curKeys = GameBridge.Count("Keys");
            int curGems = GameBridge.Count("Gems");

            // Small dig luck boost: if a dig came up dry (no coins/keys/gems delta), ~30% chance to unearth a bonus coin or key!
            bool gainedResource = (curGold > _lastDigGold) || (curKeys > _lastDigKeys) || (curGems > _lastDigGems);
            if (!gainedResource)
            {
                int roll = (curDigs * 37 + GameBridge.Day() * 13) % 10;
                if (roll < 3)
                {
                    if (roll == 0)
                    {
                        GameBridge.Give("Gems", 1);
                        ExpansionCore.DebugInfo("[GardenersGraft] Root Cellar rich soil -> +1 Gem from dig!");
                    }
                    else
                    {
                        GameBridge.Give("Gold", 2);
                        ExpansionCore.DebugInfo("[GardenersGraft] Root Cellar rich soil -> +2 Gold from dig!");
                    }
                }
            }

            _lastDigGold = GameBridge.Count("Gold");
            _lastDigKeys = GameBridge.Count("Keys");
            _lastDigGems = GameBridge.Count("Gems");
        }

        // 4.2 Toolshed: 3 tools instead of 2 (uses one unused vanilla "* SPWN" anchor inside _Tool Shed Pickup Items!)
        //     NOTE: Vanilla reparents Toolshed's `_CULLABLE` into `/Standalone Rooms/Standalone Culling/_CULLABLE`
        //           and runs `Go Items Random` asynchronously until ActiveStateName == "Complete!".
        private bool ApplyToolshedUpgrade(Transform roomTf, bool timedOut)
        {
            Transform container = roomTf.Find("_CULLABLE/_GAMEPLAY/_Tool Shed Pickup Items")
                               ?? roomTf.Find("_GAMEPLAY/_Tool Shed Pickup Items");
            if (container == null)
            {
                var standaloneRoot = GameObject.Find("/Standalone Rooms");
                if (standaloneRoot != null)
                    container = standaloneRoot.transform.Find("Standalone Culling/_CULLABLE/_GAMEPLAY/_Tool Shed Pickup Items");
            }

            if (container == null)
            {
                if (!timedOut) return false;
                ExpansionCore.Log.Warning("[GardenersGraft] Toolshed: '_Tool Shed Pickup Items' not found under room or Standalone Culling.");
                return true;
            }

            var goRandomFsm = container.GetComponent<PlayMakerFSM>();
            var alreadyDropped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool hasDrop1 = false, hasDrop2 = false;
            if (goRandomFsm != null && goRandomFsm.FsmVariables != null)
            {
                string[] dropSlots = { "drop 1", "drop 2", "drop 3", "drop 4" };
                for (int d = 0; d < dropSlots.Length; d++)
                {
                    var goVar = goRandomFsm.FsmVariables.FindFsmGameObject(dropSlots[d]);
                    if (goVar != null && goVar.Value != null)
                    {
                        if (d == 0) hasDrop1 = true;
                        if (d == 1) hasDrop2 = true;
                        string nm = NormalizeOuterRoomName(goVar.Value.name);
                        if (!string.IsNullOrEmpty(nm)) alreadyDropped.Add(nm);
                    }
                }
            }

            if (goRandomFsm != null && !timedOut)
            {
                string state = goRandomFsm.ActiveStateName ?? "";
                bool vanillaDone =
                    (hasDrop1 && hasDrop2) ||
                    string.Equals(state, "Complete!", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(state, "Sledge Hammer", StringComparison.OrdinalIgnoreCase);
                if (!vanillaDone)
                    return false; // Wait until vanilla finishes spawning drop 1 & drop 2!
            }

            var candidates = new List<(Transform anchor, string prefabName)>(16);
            for (int i = 0; i < container.childCount; i++)
            {
                var spwn = container.GetChild(i);
                if (spwn == null) continue;
                if (!ToolshedSpwnToPrefab.TryGetValue(spwn.name, out string prefabName))
                    continue;

                if (spwn.childCount > 0) continue;
                if (alreadyDropped.Contains(prefabName)) continue;
                if (PlayerHasOrRoomContainsItem(prefabName, roomTf)) continue;

                candidates.Add((spwn, prefabName));
            }

            if (candidates.Count == 0)
            {
                ExpansionCore.DebugInfo("[GardenersGraft] Toolshed -> no unused tool anchors available.");
                return true;
            }

            int seed = Math.Abs(GameBridge.Day() * 97 + GameBridge.SaveSlot() * 31 + 17);
            var pick = candidates[seed % candidates.Count];
            Transform spawnParent = container.parent != null ? container.parent : roomTf;
            var spawned = SpawnVanillaPickupPrefab(
                pick.prefabName,
                pick.anchor.position,
                pick.anchor.rotation,
                spawnParent,
                $"CotR_Graft_Toolshed_{pick.prefabName}");

            if (spawned != null)
            {
                // Record in drop 3 so Go Items Random reflects all 3 Toolshed items
                if (goRandomFsm != null && goRandomFsm.FsmVariables != null)
                {
                    var drop3 = goRandomFsm.FsmVariables.FindFsmGameObject("drop 3");
                    if (drop3 != null && drop3.Value == null)
                        drop3.Value = spawned;
                }
                ExpansionCore.DebugInfo($"[GardenersGraft] Toolshed -> spawned 3rd tool '{pick.prefabName}' at anchor '{pick.anchor.name}' ({pick.anchor.position}, skipped vanilla drops=[{string.Join(", ", alreadyDropped)}]).");
            }

            return true;
        }

        // 4.3 Schoolhouse: Always spawns a Hall Pass on the teacher's desk
        private void ApplySchoolhouseUpgrade(Transform roomTf)
        {
            if (PlayerHasOrRoomContainsItem("HALL PASS", roomTf))
            {
                ExpansionCore.DebugInfo("[GardenersGraft] Schoolhouse -> Hall Pass already owned/present.");
                return;
            }

            // NOTE: Schoolhouse's `_GAMEPLAY/_Pickup Items` has localRotation (0, 90, 0) relative to roomTf!
            // Verified against _Pickup Items children: 1 COIN SPWN (0.04, 0.93, 1.27), KEY A SPWN (0.12, 0.94, 1.37), BROKEN LEVER SPWN (0.16, 0.94, 1.63).
            Transform anchorSpace = roomTf.Find("_GAMEPLAY/_Pickup Items") ?? roomTf;
            Vector3 localDesk = new Vector3(-0.08f, 0.94f, 1.48f);
            Vector3 worldPos = anchorSpace.TransformPoint(localDesk);
            worldPos = GroundSnapPoint(worldPos, maxUp: 0.35f, maxDown: 0.40f, yOffset: 0.015f);
            Quaternion worldRot = anchorSpace.rotation * Quaternion.Euler(0f, -18f, 0f);

            if (SpawnVanillaPickupPrefab("HALL PASS", worldPos, worldRot, roomTf, "CotR_Graft_Schoolhouse_HallPass") != null)
                ExpansionCore.DebugInfo($"[GardenersGraft] Schoolhouse -> spawned guaranteed Hall Pass on teacher's desk at {worldPos}.");
        }

        // 4.4 Trading Post: 1 random tradeable item waiting on the counter/crate (away from Click Trading Post Collider!)
        private void ApplyTradingPostUpgrade(Transform roomTf)
        {
            var available = new List<string>(TradeableItemPool.Length);
            for (int i = 0; i < TradeableItemPool.Length; i++)
            {
                string cand = TradeableItemPool[i];
                if (!PlayerHasOrRoomContainsItem(cand, roomTf))
                    available.Add(cand);
            }

            if (available.Count == 0) return;

            int seed = Math.Abs(GameBridge.Day() * 53 + GameBridge.SaveSlot() * 19 + 7);
            string chosen = available[seed % available.Count];

            // Verified Trading Post geometry (Trophies has identity rotation):
            // Click Trading Post Collider sits at (0.98, 0, -1.88);
            // ROOM TROPHY SPWN (-0.19, 1.32, 2.35) sits directly under L1 3 4 Counter Lantern Light (-0.06, 1.68, 1.72).
            Vector3 localSpot = new Vector3(-0.28f, 1.34f, 2.10f);
            Vector3 worldPos = roomTf.TransformPoint(localSpot);
            worldPos = GroundSnapPoint(worldPos, maxUp: 0.35f, maxDown: 0.70f, yOffset: 0.02f);
            Quaternion worldRot = roomTf.rotation * Quaternion.Euler(0f, 24f, 0f);

            if (SpawnVanillaPickupPrefab(chosen, worldPos, worldRot, roomTf, $"CotR_Graft_TradingPost_{chosen}") != null)
                ExpansionCore.DebugInfo($"[GardenersGraft] Trading Post -> spawned random tradeable item '{chosen}' at {worldPos}.");
        }

        // 4.5 Shrine: Blessings last +2 extra days
        private void ActivateShrineUpgrade()
        {
            _shrineActiveToday = true;
            var pers = ExpansionSceneCache.GetPersistentFsm();
            if (pers != null && pers.FsmVariables != null)
            {
                _cachedBlessingDaysVar = pers.FsmVariables.FindFsmInt("Blessing Days");
                _cachedBlessingNameVar = pers.FsmVariables.FindFsmString("Blessing");
                _lastBlessingDays = _cachedBlessingDaysVar != null ? _cachedBlessingDaysVar.Value : 0;
                _lastBlessingName = _cachedBlessingNameVar != null ? (_cachedBlessingNameVar.Value ?? "") : "";
            }
            ExpansionCore.DebugInfo($"[GardenersGraft] Shrine active -> watching offerings for +2 extra Blessing Days (current='{_lastBlessingName}', days={_lastBlessingDays}).");
        }

        private void TickShrineBlessingExtension()
        {
            if (_cachedBlessingDaysVar == null)
            {
                var pers = ExpansionSceneCache.GetPersistentFsm();
                if (pers != null && pers.FsmVariables != null)
                {
                    _cachedBlessingDaysVar = pers.FsmVariables.FindFsmInt("Blessing Days");
                    _cachedBlessingNameVar = pers.FsmVariables.FindFsmString("Blessing");
                    _lastBlessingDays = _cachedBlessingDaysVar != null ? _cachedBlessingDaysVar.Value : 0;
                    _lastBlessingName = _cachedBlessingNameVar != null ? (_cachedBlessingNameVar.Value ?? "") : "";
                }
                return;
            }

            int curDays = _cachedBlessingDaysVar.Value;
            string curName = _cachedBlessingNameVar != null ? (_cachedBlessingNameVar.Value ?? "") : "";

            bool newBlessingGranted =
                curDays > 0 &&
                (curDays > _lastBlessingDays ||
                 (!string.IsNullOrEmpty(curName) && !string.Equals(curName, _lastBlessingName, StringComparison.OrdinalIgnoreCase)));

            if (newBlessingGranted)
            {
                int boosted = curDays + 2;
                _cachedBlessingDaysVar.Value = boosted;
                _lastBlessingDays = boosted;
                _lastBlessingName = curName;
                ExpansionCore.DebugInfo($"[GardenersGraft] Shrine offering detected ('{curName}') -> extended Blessing Days {curDays} -> {boosted} (+2 days)!");
            }
            else
            {
                _lastBlessingDays = curDays;
                _lastBlessingName = curName;
            }
        }

        // 4.6 Tomb: Dead Ends drafted today also refund +3 Steps
        private void ActivateTombUpgrade()
        {
            _tombActiveToday = true;
            _seenDraftedRoomIds.Clear();

            // Snapshot already-drafted rooms so only Dead Ends drafted AFTER Tomb (or on this Tomb run) trigger cleanly
            var gm = GridManager.Instance;
            var list = gm != null ? gm.InstantiatedRoomList : null;
            if (list != null)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var r = list[i];
                    if (r != null) _seenDraftedRoomIds.Add(r.GetInstanceID());
                }
                _lastInstRoomCount = list.Count;
            }

            ExpansionCore.DebugInfo($"[GardenersGraft] Tomb active -> newly drafted Dead Ends will refund +3 Steps (baseline rooms={_lastInstRoomCount}).");
        }

        private void TickTombDeadEndRefund()
        {
            var gm = GridManager.Instance;
            var list = gm != null ? gm.InstantiatedRoomList : null;
            if (list == null) return;

            int count = list.Count;
            if (count == _lastInstRoomCount) return;
            _lastInstRoomCount = count;

            for (int i = 0; i < count; i++)
            {
                var room = list[i];
                if (room == null) continue;
                int id = room.GetInstanceID();
                if (!_seenDraftedRoomIds.Add(id)) continue;

                string clean = NormalizeOuterRoomName(room.gameObject != null ? room.gameObject.name : room.name);
                if (IsDeadEndRoom(room, clean))
                {
                    GameBridge.Give("Steps", 3);
                    ExpansionCore.DebugInfo($"[GardenersGraft] Tomb -> Dead End '{clean}' drafted -> +3 Steps!");
                }
            }
        }

        private static bool IsDeadEndRoom(Room room, string cleanName)
        {
            if (string.IsNullOrEmpty(cleanName)) return false;
            if (DeadEndRoomNames.Contains(cleanName)) return true;

            // Check custom/modded rooms registered in RoomFramework (DeadEnd shape)
            try
            {
                if (room != null && room.gameObject != null)
                {
                    var engine = GameObject.Find($"/__SYSTEM/The Room Engines/{cleanName.ToUpperInvariant()}");
                    if (engine != null)
                    {
                        var fsm = engine.GetComponent<PlayMakerFSM>();
                        var rt = fsm?.FsmVariables?.FindFsmString("Room Type")?.Value;
                        if (!string.IsNullOrEmpty(rt) && rt.IndexOf("Dead End", StringComparison.OrdinalIgnoreCase) >= 0)
                            return true;
                    }
                }
            }
            catch { }

            return false;
        }

        // ====================================================================
        // 5. Mock C 3D Climbing Vine Decoration (Doorway + Trim Accent)
        // ====================================================================
        private void SpawnRusticDoorwayVine()
        {
            if (_rusticDoorVineGo != null) Object.Destroy(_rusticDoorVineGo);
            if (_cachedDoorVine == null) return;

            var standaloneRoot = GameObject.Find("/Standalone Rooms");
            var rusticDoor = standaloneRoot != null ? standaloneRoot.transform.Find("Rustic Door") : null;
            if (rusticDoor == null) return;

            _rusticDoorVineGo = new GameObject("CotR_GardenersGraft_RusticDoorVine");
            _rusticDoorVineGo.transform.SetParent(rusticDoor, false);
            _rusticDoorVineGo.transform.localPosition = Vector3.zero;
            _rusticDoorVineGo.transform.localRotation = Quaternion.identity;

            // Exterior face of the shared Outer Room Rustic Doorway (faces West Path approach at +Z local -> world SE!)
            SpawnUploadedVineChild(
                _rusticDoorVineGo.transform,
                "ExteriorDoorClimber",
                _cachedDoorVine,
                new Vector3(0.0f, 0.0f, 0.14f),
                Quaternion.identity,
                Vector3.one);

            // Interior face of the shared Outer Room doorway (visible looking back inside any Outer Room!)
            SpawnUploadedVineChild(
                _rusticDoorVineGo.transform,
                "InteriorDoorClimber",
                _cachedDoorVine,
                new Vector3(0.0f, 0.0f, -0.18f),
                Quaternion.Euler(0f, 180f, 0f),
                Vector3.one);

            ExpansionCore.DebugInfo("[GardenersGraft] Spawned shared Mock-C climbing vines on /Standalone Rooms/Rustic Door.");
        }

        private Vector3 SpawnStoneArborVine(bool animate)
        {
            if (_arborBloomGo != null) Object.Destroy(_arborBloomGo);

            Vector3 statuePos = ManStatueBFallbackPos;
            Quaternion statueRot = Quaternion.Euler(0f, -95.49f, 0f);
            try
            {
                var terrain = ExpansionSceneCache.GetTerrainRoot();
                var statueTf = terrain != null ? terrain.transform.Find(ManStatueBRelPath) : null;
                if (statueTf != null)
                {
                    statuePos = statueTf.position;
                    statueRot = statueTf.rotation;
                }
            }
            catch { }

            Vector3 lookTarget = statuePos + new Vector3(0f, 1.05f, 0f);
            var meshToUse = _cachedStatueVine ?? _cachedTrimVine;
            if (meshToUse == null) return lookTarget;

            _arborBloomGo = new GameObject("CotR_GardenersGraft_StatueVine");
            _arborBloomGo.transform.position = statuePos;
            _arborBloomGo.transform.rotation = statueRot;
            ExteriorVisibilityCoordinator.RegisterEastGardenRankOverlayRoot(_arborBloomGo, rank: 4);

            // Place ClimbPivot at pedestal base (localY = -0.62m) so vertical climb animation grows cleanly upward!
            var pivot = new GameObject("ClimbPivot");
            pivot.transform.SetParent(_arborBloomGo.transform, false);
            pivot.transform.localPosition = new Vector3(0f, -0.62f, 0f);
            pivot.transform.localRotation = Quaternion.identity;

            SpawnUploadedVineChild(
                pivot.transform,
                "StatueHelixClimber",
                meshToUse,
                new Vector3(0f, 0.62f, 0f),
                Quaternion.identity,
                Vector3.one);

            if (animate)
            {
                pivot.transform.localScale = new Vector3(0.88f, 0.04f, 0.88f);
                _arborBloomAnimating = true;
                _arborBloomAnimElapsed = 0f;
            }

            ExpansionCore.DebugInfo($"[GardenersGraft] Spawned permanent helical vine wrapped around Man Statue B at {statuePos} (animate={animate}).");
            return lookTarget;
        }

        private void DecorateOuterRoomWithVines(string roomName, Transform roomTf)
        {
            if (_activeOuterVineRoot != null) Object.Destroy(_activeOuterVineRoot);
            if (_cachedTrimVine == null || roomTf == null) return;

            _activeOuterVineRoot = new GameObject("CotR_GardenersGraft_Vines");
            _activeOuterVineRoot.transform.SetParent(roomTf, false);
            _activeOuterVineRoot.transform.localPosition = Vector3.zero;
            _activeOuterVineRoot.transform.localRotation = Quaternion.identity;

            // Bespoke interior Mock-C accent vine placement calibrated per Outer Room
            // (Shared Rustic Doorway already carries the full Exterior + Interior Doorway Climber!)
            Vector3 trimPos = new Vector3(-2.6f, 0.0f, -1.8f);
            float trimYaw = 90f;
            bool includeTrim = true;

            if (string.Equals(roomName, "Schoolhouse", StringComparison.OrdinalIgnoreCase))
            {
                trimPos = new Vector3(-0.78f, 0.0f, 1.35f);
                trimYaw = 180f;
            }
            else if (string.Equals(roomName, "Root Cellar", StringComparison.OrdinalIgnoreCase))
            {
                trimPos = new Vector3(2.95f, -1.62f, -1.35f);
                trimYaw = -90f;
            }
            else if (string.Equals(roomName, "Toolshed", StringComparison.OrdinalIgnoreCase))
            {
                trimPos = new Vector3(-3.35f, 0.0f, -0.95f);
                trimYaw = 90f;
            }
            else if (string.Equals(roomName, "Hovel", StringComparison.OrdinalIgnoreCase))
            {
                trimPos = new Vector3(-1.85f, 0.0f, -1.10f);
                trimYaw = 90f;
            }
            else if (string.Equals(roomName, "Bomb Shelter", StringComparison.OrdinalIgnoreCase))
            {
                trimPos = new Vector3(-2.25f, -8.55f, -5.85f);
                trimYaw = 90f;
            }
            else if (string.Equals(roomName, "Shrine", StringComparison.OrdinalIgnoreCase))
            {
                // Shrine is an open sunken cavern around the central hooded statue with no flat interior wall;
                // the shared Rustic Doorway already frames the entrance with Exterior + Interior climbing vines.
                includeTrim = false;
            }
            else if (string.Equals(roomName, "Tomb", StringComparison.OrdinalIgnoreCase))
            {
                includeTrim = false;
            }
            else if (string.Equals(roomName, "Trading Post", StringComparison.OrdinalIgnoreCase))
            {
                trimPos = new Vector3(-1.25f, 0.0f, 2.20f);
                trimYaw = 180f;
            }

            if (includeTrim)
            {
                SpawnUploadedVineChild(
                    _activeOuterVineRoot.transform,
                    "AccentTrimVine",
                    _cachedTrimVine,
                    trimPos,
                    Quaternion.Euler(0f, trimYaw, 0f),
                    Vector3.one);
            }

            ExpansionCore.DebugInfo($"[GardenersGraft] Decorated Outer Room '{roomName}' with interior Mock-C accent vine.");
        }

        // ====================================================================
        // 6. Vanilla Pickup Prefab Helpers (One-Shot Cached, Zero OnUpdate Scan)
        // ====================================================================
        private static bool PlayerHasOrRoomContainsItem(string prefabName, Transform roomTf)
        {
            // Check Inventory (PickedUp) via shared dirty-checked PlayerInventoryService
            if (BluePrinceFramework.Player.PlayerInventoryService.HasItem(prefabName))
                return true;

            // Check Inventory (EstateItems) — items already spawned in the Estate today (NOTE: PreSpawn is the UNSPAWNED pool!)
            try
            {
                var sys = GameObject.Find("/__SYSTEM");
                var estTf = sys != null ? sys.transform.Find("Inventory/Inventory (EstateItems)") : null;
                var estProxy = estTf != null ? estTf.GetComponent<PlayMakerArrayListProxy>() : null;
                var estList = estProxy?.arrayList;
                if (estList != null)
                {
                    for (int i = 0; i < estList.Count; i++)
                    {
                        var entry = estList[i];
                        if (entry == null) continue;
                        var go = entry.TryCast<GameObject>();
                        string s = go != null ? go.name : entry.ToString();
                        if (!string.IsNullOrEmpty(s) && s.IndexOf(prefabName, StringComparison.OrdinalIgnoreCase) >= 0)
                            return true;
                    }
                }
            }
            catch { }

            // Check active instances in /__SYSTEM/Pickup Spawn Pools too (vanilla spawns Toolshed items from here!)
            try
            {
                var sys = GameObject.Find("/__SYSTEM");
                var pools = sys != null ? sys.transform.Find("Pickup Spawn Pools") : null;
                if (pools != null)
                {
                    int n = pools.childCount;
                    for (int i = 0; i < n; i++)
                    {
                        var ch = pools.GetChild(i);
                        if (ch == null || !ch.gameObject.activeInHierarchy) continue;
                        string nm = NormalizeOuterRoomName(ch.name);
                        if (string.Equals(nm, prefabName, StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                }
            }
            catch { }

            // Check active room children (one-shot on Outer Room spawn only!)
            if (roomTf != null)
            {
                var tfs = roomTf.GetComponentsInChildren<Transform>(false);
                for (int i = 0; i < tfs.Length; i++)
                {
                    var t = tfs[i];
                    if (t == null) continue;
                    string n = t.name ?? "";
                    if (n.IndexOf("SPWN", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    if (n.IndexOf(prefabName, StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
            }

            return false;
        }

        private static GameObject SpawnVanillaPickupPrefab(string prefabName, Vector3 worldPos, Quaternion worldRot, Transform parent, string instanceName)
        {
            EnsurePickupPrefabCache();
            if (_prefabCache == null || !_prefabCache.TryGetValue(prefabName, out var prefab) || prefab == null)
            {
                ExpansionCore.Log.Warning($"[GardenersGraft] Canonical prefab '{prefabName}' not found in sharedassets2 cache.");
                return null;
            }

            var inst = Object.Instantiate(prefab, worldPos, worldRot, parent);
            if (inst == null) return null;
            inst.name = instanceName;
            inst.SetActive(true);
            RegisterInEstateInventory(prefab);
            return inst;
        }

        private static void RegisterInEstateInventory(GameObject canonicalPrefab)
        {
            if (canonicalPrefab == null) return;
            try
            {
                var sys = GameObject.Find("/__SYSTEM");
                if (sys == null) return;
                string targetName = canonicalPrefab.name ?? "";

                // 1. Add to Inventory (EstateItems) so vanilla knows this unique item is now spawned in the Estate
                var estTf = sys.transform.Find("Inventory/Inventory (EstateItems)");
                var estProxy = estTf != null ? estTf.GetComponent<PlayMakerArrayListProxy>() : null;
                var estList = estProxy?.arrayList;
                if (estList != null)
                {
                    bool alreadyInEstate = false;
                    for (int i = 0; i < estList.Count; i++)
                    {
                        var entry = estList[i];
                        if (entry == null) continue;
                        var go = entry.TryCast<GameObject>();
                        if (go != null && string.Equals(go.name, targetName, StringComparison.OrdinalIgnoreCase))
                        {
                            alreadyInEstate = true;
                            break;
                        }
                    }
                    if (!alreadyInEstate) estList.Add(canonicalPrefab);
                }

                // 2. Remove from Inventory (PreSpawn) unspawned pool so later Manor rooms won't double-spawn it today
                var preTf = sys.transform.Find("Inventory/Inventory (PreSpawn)");
                var preProxy = preTf != null ? preTf.GetComponent<PlayMakerArrayListProxy>() : null;
                var preList = preProxy?.arrayList;
                if (preList != null)
                {
                    for (int i = preList.Count - 1; i >= 0; i--)
                    {
                        var entry = preList[i];
                        if (entry == null) continue;
                        var go = entry.TryCast<GameObject>();
                        if (go != null && string.Equals(go.name, targetName, StringComparison.OrdinalIgnoreCase))
                            preList.RemoveAt(i);
                    }
                }
            }
            catch { }
        }

        private static void EnsurePickupPrefabCache()
        {
            if (_prefabCache != null) return;
            _prefabCache = new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);

            var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "SHOVEL", "HALL PASS", "KEYCARD", "SILVER KEY", "SECRET GARDEN KEY", "GEAR WRENCH",
                "LUCKY RABBIT'S FOOT", "CAR KEYS"
            };
            for (int i = 0; i < TradeableItemPool.Length; i++) wanted.Add(TradeableItemPool[i]);

            var all = Resources.FindObjectsOfTypeAll<GameObject>(); // perf-ok: one-shot process cache on Outer Room spawn only
            for (int i = 0; i < all.Length; i++)
            {
                var go = all[i];
                if (go == null) continue;
                string nm = go.name;
                if (string.IsNullOrEmpty(nm) || !wanted.Contains(nm)) continue;

                bool isAssetRoot = !go.scene.IsValid() && go.transform.parent == null;
                if (isAssetRoot || !_prefabCache.ContainsKey(nm))
                    _prefabCache[nm] = go;
            }

            ExpansionCore.DebugInfo($"[GardenersGraft] Cached {_prefabCache.Count} canonical vanilla pickup prefabs.");
        }

        private static Vector3 GroundSnapPoint(Vector3 pos, float maxUp, float maxDown, float yOffset)
        {
            if (Physics.Raycast(pos + Vector3.up * maxUp, Vector3.down, out RaycastHit hit, maxUp + maxDown, ~0, QueryTriggerInteraction.Ignore))
                return new Vector3(pos.x, hit.point.y + yOffset, pos.z);
            return pos;
        }

        // ====================================================================
        // 7. Pure-Managed Off-Thread OBJ Parsing & Bequest Material Binding
        // ====================================================================
        private void EnsureParseStarted()
        {
            if (_cachedDoorVine != null && _cachedTrimVine != null && _cachedStatueVine != null) return;
            if (_parseTask != null) return;

            byte[] doorBytes = ReadEmbeddedBytes(DoorVineObjRes);
            byte[] trimBytes = ReadEmbeddedBytes(TrimVineObjRes);
            byte[] statueBytes = ReadEmbeddedBytes(StatueVineObjRes);
            if (doorBytes == null || trimBytes == null)
            {
                ExpansionCore.Log.Warning("[GardenersGraft] Missing embedded vine OBJ resources.");
                return;
            }

            _parseTask = Task.Run(() => new VineParseBundle
            {
                DoorVine = ParseObjOffThread(doorBytes, hullThickness: 0.0022f),
                TrimVine = ParseObjOffThread(trimBytes, hullThickness: 0.0020f),
                StatueVine = statueBytes != null ? ParseObjOffThread(statueBytes, hullThickness: 0.0024f) : null
            });
        }

        private void EnsureStatueVineLoadedImmediate()
        {
            if (_cachedStatueVine != null) return;
            if (EnsureVinesUploaded() && _cachedStatueVine != null) return;

            byte[] statueBytes = ReadEmbeddedBytes(StatueVineObjRes);
            if (statueBytes == null) return;
            var raw = ParseObjOffThread(statueBytes, hullThickness: 0.0024f);
            _cachedStatueVine = UploadRawMesh("CotR_Graft_StatueVine", raw);
        }

        private bool EnsureVinesUploaded()
        {
            if (_cachedDoorVine != null && _cachedTrimVine != null && _cachedStatueVine != null) return true;
            if (_parseTask == null || !_parseTask.IsCompleted) return false;
            if (_parseTask.IsFaulted)
            {
                ExpansionCore.Log.Warning($"[GardenersGraft] Off-thread vine parse failed: {_parseTask.Exception?.GetBaseException()?.Message}");
                _parseTask = null;
                return false;
            }

            var bundle = _parseTask.Result;
            if (bundle == null || bundle.DoorVine == null || bundle.TrimVine == null) return false;

            if (_cachedDoorVine == null) _cachedDoorVine = UploadRawMesh("CotR_Graft_DoorVine", bundle.DoorVine);
            if (_cachedTrimVine == null) _cachedTrimVine = UploadRawMesh("CotR_Graft_TrimVine", bundle.TrimVine);
            if (_cachedStatueVine == null && bundle.StatueVine != null)
                _cachedStatueVine = UploadRawMesh("CotR_Graft_StatueVine", bundle.StatueVine);
            return _cachedDoorVine != null && _cachedTrimVine != null;
        }

        private static byte[] ReadEmbeddedBytes(string resName)
        {
            return BluePrinceFramework.Assets.EmbeddedAssetLoader.ReadBytes(Assembly.GetExecutingAssembly(), resName);
        }

        private static RawMeshPayload ParseObjOffThread(byte[] rawBytes, float hullThickness)
        {
            var raw = BluePrinceFramework.Assets.MeshAssetService.ParseObjPureBcl(rawBytes, new BluePrinceFramework.Assets.ObjParseOptions
            {
                Axis = BluePrinceFramework.Assets.ObjAxisConvention.NegateX,
                DefaultMaterial = "VineBark",
                UseFileUvs = false,
                PlanarUvScale = 0.5f,
                PlanarUvOffset = 0f,
                DefaultUv2U = 0.14f,
                DefaultUv2V = 0.14f,
                HullThickness = hullThickness,
                SkipOutlineGroup = g =>
                    !g.StartsWith("Bloom", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(g, "VineBark", StringComparison.OrdinalIgnoreCase),
                SkipEmptyGroups = true,
                ComputeFaceNormalFallback = true
            });
            if (raw == null) return null;
            return new RawMeshPayload
            {
                MainVerts = raw.Verts,
                MainNormals = raw.Normals,
                MainUv1 = raw.Uv1,
                MainUv2 = raw.Uv2,
                MainSubTris = raw.SubTris,
                Groups = raw.Groups,
                HullVerts = raw.HullVerts,
                HullTris = raw.HullTris
            };
        }

        private static UploadedMesh UploadRawMesh(string name, RawMeshPayload raw)
        {
            if (raw == null || raw.MainVerts == null || raw.MainVerts.Length == 0) return null;
            var up = BluePrinceFramework.Assets.MeshAssetService.UploadToUnity(name, new BluePrinceFramework.Assets.RawMeshPayload
            {
                Name = name,
                Verts = raw.MainVerts,
                Normals = raw.MainNormals,
                Uv1 = raw.MainUv1,
                Uv2 = raw.MainUv2,
                SubTris = raw.MainSubTris,
                Groups = raw.Groups,
                HullVerts = raw.HullVerts,
                HullTris = raw.HullTris
            });
            return up != null ? new UploadedMesh { MainMesh = up.MainMesh, HullMesh = up.HullMesh, Groups = up.Groups } : null;
        }

        private static void EnsureMaterialsCached()
        {
            if (_cachedBequestMaster == null)
                _cachedBequestMaster = BluePrinceFramework.Assets.BequestMaterialLibrary.GetBequestMaster();
            if (_cachedOutlineMat == null)
                _cachedOutlineMat = BluePrinceFramework.Assets.BequestMaterialLibrary.GetOutlineMaterial();
            if (_cachedOutlineMat == null)
            {
                var unlit = Shader.Find("Unlit/Color") ?? Shader.Find("Standard");
                _cachedOutlineMat = new Material(unlit)
                {
                    name = "CotR_GraftOutlineFallback",
                    color = new Color(0.05f, 0.06f, 0.08f, 1f),
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
            }
        }

        private static Material GetVineMaterial(string groupName)
        {
            if (_matCache.TryGetValue(groupName, out var existing) && existing != null)
                return existing;

            EnsureMaterialsCached();
            if (!VinePalette.TryGetValue(groupName, out Color tint))
                tint = new Color(0.24f, 0.34f, 0.24f, 1f);

            bool isBloom = groupName.StartsWith("Bloom", StringComparison.OrdinalIgnoreCase);
            var mat = BluePrinceFramework.Assets.BequestMaterialLibrary.CreateBequestMaterial(
                $"CotR_GraftMat_{groupName}", tint, specularOpacity: isBloom ? 0.008f : 0.0f, explicitMaster: _cachedBequestMaster);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", tint);
            if (mat.HasProperty("_RampColor1")) mat.SetColor("_RampColor1", isBloom ? new Color(0.70f, 0.74f, 0.80f, 1f) : new Color(0.54f, 0.60f, 0.66f, 1f));
            if (mat.HasProperty("_RampColor2")) mat.SetColor("_RampColor2", Color.white);
            if (mat.HasProperty("_OpacityDirt")) mat.SetFloat("_OpacityDirt", isBloom ? 0.02f : 0.05f);
            if (mat.HasProperty("_OpacityHashes")) mat.SetFloat("_OpacityHashes", 0.0f);

            _matCache[groupName] = mat;
            return mat;
        }

        private static void SpawnUploadedVineChild(Transform parent, string childName, UploadedMesh data, Vector3 localPos, Quaternion localRot, Vector3 localScale)
        {
            if (parent == null || data == null || data.MainMesh == null) return;
            EnsureMaterialsCached();

            var go = new GameObject(childName);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = localRot;
            go.transform.localScale = localScale;
            int lightLayer1 = LayerMask.NameToLayer("Light Layer 1");
            if (lightLayer1 >= 0) go.layer = lightLayer1;

            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = data.MainMesh;
            var mr = go.AddComponent<MeshRenderer>();
            var mats = new Material[data.Groups.Count];
            for (int i = 0; i < data.Groups.Count; i++)
                mats[i] = GetVineMaterial(data.Groups[i]);
            mr.sharedMaterials = mats;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = true;

            if (data.HullMesh != null && _cachedOutlineMat != null)
            {
                var outGo = new GameObject("OUT_" + childName);
                outGo.transform.SetParent(go.transform, false);
                int noLight = LayerMask.NameToLayer("NO LIGHT");
                if (noLight >= 0) outGo.layer = noLight;
                var omf = outGo.AddComponent<MeshFilter>();
                omf.sharedMesh = data.HullMesh;
                var omr = outGo.AddComponent<MeshRenderer>();
                omr.sharedMaterial = _cachedOutlineMat;
                omr.shadowCastingMode = ShadowCastingMode.Off;
                omr.receiveShadows = false;
            }
        }
    }
}
