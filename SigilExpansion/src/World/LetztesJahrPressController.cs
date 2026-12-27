using System;
using System.IO;
using System.Reflection;
using BluePrinceRooms;
using Il2Cpp;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// The Letztes Jahr Press (Priority 24):
    /// A Lorelei and the Laser Eyes–inspired 1963 Continental lever espresso press standing in the
    /// North-East corner of the Entrance Hall (mirroring the NW Grandfather Clock).
    ///
    /// Unlock Puzzle (Day 1 for returning vanilla Act 2 players; naturally discovered in Act 2 by newcomers):
    ///   - Two circular monochrome Sigil Core buttons (`ROAST` on left, `FOAM` on right) cycle through
    ///     the 8 canonical Sanctum Sigil Cores with zero color giveaways while locked.
    ///   - Setting ROAST = Orinda Aries (Black, Stepped Vertical Bar, index 0) and
    ///     FOAM = Mora-Jai (White, Arched Dome, index 5) and pulling the right-side Chrome Brew Lever
    ///     permanently unlocks the press (canonical 6-step PermanentUnlockManager sequence + Blueprint icon).
    ///   - Once unlocked, ROAST & FOAM lock on Orinda Aries & Mora-Jai, exposing
    ///     the 6-notch brass Tempo dial:
    ///       0: I   · DECAF     (1.0x)
    ///       1: II  · LUNGO     (1.2x)
    ///       2: III · AMERICANO (1.4x)
    ///       3: IV  · ESPRESSO  (1.6x)
    ///       4: V   · DOPPIO    (1.8x)
    ///       5: VI  · RED EYE   (2.0x, glowing crimson pilot jewel)
    ///   - Guarded Time.timeScale automatically clamps back to 1.0x during Pause, Main Menu,
    ///     /VIDEO CAM cutscenes, 3D Documents, and Permanent Unlock fanfare overlays.
    /// </summary>
    public sealed class LetztesJahrPressController : IExpansionModule
    {
        public string Name => "LetztesJahrPress";
        public int Priority => 24;

        public const string UnlockId = "letztes_jahr_press";

        private const string RootPropName = "CotR_LetztesJahrPress";

        private const string BodyObjRes   = "BluePrinceExpansion.Props.letztes_jahr_press_body.obj";
        private const string RoastObjRes  = "BluePrinceExpansion.Props.letztes_jahr_btn_roast.obj";
        private const string FoamObjRes   = "BluePrinceExpansion.Props.letztes_jahr_btn_foam.obj";
        private const string DialObjRes   = "BluePrinceExpansion.Props.letztes_jahr_speed_dial.obj";
        private const string LeverObjRes  = "BluePrinceExpansion.Props.letztes_jahr_brew_lever.obj";
        private const string NeedleObjRes = "BluePrinceExpansion.Props.letztes_jahr_pressure_needle.obj";
        private const string JewelObjRes  = "BluePrinceExpansion.Props.letztes_jahr_pilot_jewel.obj";

        private const string MainTexRes        = "BluePrinceExpansion.Props.letztes_jahr_press_tex.png";
        private const string SigilLockedTexRes = "BluePrinceExpansion.Props.letztes_jahr_sigil_atlas.png";

        // Canonical 8 Realm order matching letztes_jahr_sigil_atlas.png (4x2 grid)
        private const int RealmCount = 8;
        private const int OrindaAriesIdx = 0; // ROAST = Black (Stepped Vertical Bar)
        private const int MoraJaiIdx     = 5; // FOAM  = White (Arched Dome)

        // Default Day 1 starting symbols (neither pre-solved!)
        private const int DefaultRoastIdx = 1; // Fenn Aries (Pentagon)
        private const int DefaultFoamIdx  = 3; // Eraja (Hourglass)

        private const int MaxSpeedNotch = 5; // 0..5 -> 1.0x..2.0x (0.2x per notch)
        private const float SpeedStepPerNotch = 0.2f;

        // Verified Unity local anchors converted from Blender (ux = -bx, uy = bz, uz = -by)
        private static readonly Vector3 RoastBtnLocalPos  = new Vector3( 0.1576f, 1.1366f, 0.1330f);
        private static readonly Vector3 FoamBtnLocalPos   = new Vector3( 0.0124f, 1.1366f, 0.1330f);
        private static readonly Vector3 GaugeLocalPos     = new Vector3( 0.1782f, 0.9800f, 0.0740f);
        private static readonly Vector3 PilotLocalPos     = new Vector3( 0.1007f, 0.9855f, 0.0690f);
        private static readonly Vector3 DialLocalPos      = new Vector3(-0.0016f, 0.9704f, 0.0710f);
        private static readonly Vector3 LeverLocalPos     = new Vector3(-0.1130f, 1.2450f, 0.0100f);
        private static readonly Vector3 SteamTipLocalPos  = new Vector3( 0.3580f, 0.9970f, 0.0800f);

        // Entrance Hall NE bust-niche placement relative to Entrance Hall root (35, 0, 15):
        // Centered cleanly beneath the NE marble bust niche facing due South (yaw 180), completely clear of
        // both the left vertical pilaster and the East striped bench!
        private static readonly Vector3 EntranceNeWorldOffset = new Vector3(2.60f, 0.0f, 3.70f);
        private const float EntranceNeWorldYawDeg = 180.0f;

        // Vanilla Entrance Hall trunk spawn markers (`chests` PlayMakerArrayListProxy on /ROOMS/Entrance Hall)
        // that overlap expansion Entrance Hall fixtures:
        //   - TRUNK 1 SPWN 1 & 2 collide with the Letztes Jahr Press credenza at (37.60, 0, 18.70)
        //   - TRUNK 1 SPWN 4 collides with the Reddington Fruit Basket on the NE upholstered bench at (39.04, 0.56, 17.42)
        // Relocate all 3 to clean perimeter floor spots and push them to the back of `chests` so all 17 trunk
        // slots remain preserved while the 14 untouched vanilla perimeter spots always fill first.
        private readonly struct RelocatedTrunkSpawnSpec
        {
            public readonly string Name;
            public readonly Vector3 WorldOffsetFromEh;
            public readonly float WorldYawDeg;

            public RelocatedTrunkSpawnSpec(string name, Vector3 worldOffsetFromEh, float worldYawDeg)
            {
                Name = name;
                WorldOffsetFromEh = worldOffsetFromEh;
                WorldYawDeg = worldYawDeg;
            }
        }

        private static readonly RelocatedTrunkSpawnSpec[] RelocatedEntranceTrunkSpawns =
        {
            // North wall flanking North Door (Z=18.50 clears Z=18.79 pilasters; X=33.56/36.44 clears S0, N Door & Coffee Press)
            new RelocatedTrunkSpawnSpec("TRUNK 1 SPWN 1", new Vector3(-1.44f, 0.023f,  3.50f), -178.7f),
            new RelocatedTrunkSpawnSpec("TRUNK 1 SPWN 2", new Vector3( 1.44f, 0.023f,  3.50f), -178.7f),
            // SW West-wall corner south of SW pilaster/column (clear of S10, S11, S15, Vase SW & NE bench Fruit Basket)
            new RelocatedTrunkSpawnSpec("TRUNK 1 SPWN 4", new Vector3(-3.94f, 0.044f, -4.85f),   90.0f),
        };

        // Cached textures & cloned materials (DontUnloadUnusedAsset, built once per process)
        private static Texture2D _mainTex;
        private static Texture2D _sigilLockedTex;
        private static Material _mainMat;
        private static Material _sigilLockedMat;
        private static Material _pilotOffMat;
        private static Material _pilotAmberMat;
        private static Material _pilotRedMat;

        private static LetztesJahrPressController _instance;
        private static bool _appliedCustomTimeScale;

        // Per-day scene references
        private GameObject _pressRoot;
        private Vector3 _pressWorldPos;
        private bool _pressBuilt;
        private bool _pressPreloadsQueued;
        private float _nextSpawnRetryAt;
        private IntPtr _relocatedTrunkSpawnsGridPtr;

        private Transform _roastBtnTf;
        private Transform _foamBtnTf;
        private Transform _dialTf;
        private Transform _needleTf;
        private Transform _leverTf;
        private Renderer _pilotRenderer;
        private Light _pilotGlowLight;
        private ParticleSystem _steamPs;

        private Mesh _roastDynMesh;
        private Mesh _foamDynMesh;

        private int _roastIdx = DefaultRoastIdx;
        private int _foamIdx = DefaultFoamIdx;

        // Tactile spring animations (lever pull, dial ease, ROAST/FOAM button push-in, wrong-blend cooldown)
        private float _leverAnimT = -1f;
        private float _leverAnimDuration = 0.70f;
        private float _leverTargetPullDeg = 44f;
        private float _leverCooldownUntil;
        private float _roastPushT = -1f;
        private float _foamPushT = -1f;
        private float _steamBurstUntil;
        private float _currentDialDeg = -120f;
        private float _targetDialDeg = -120f;
        private bool _slotDialSynced;

        // Cached Guarded Time.timeScale probes (zero per-frame GameObject.Find!)
        private Transform _videoBackdropTf;
        private UnityEngine.Video.VideoPlayer _videoPlayer;
        private Transform _pauseUiTf;
        private Transform _uiDocsContainerTf;
        private float _nextGuardCacheRetryAt;
        private float _nextSlowGuardPollAt;
        private bool _cachedSlowGuardClamped;

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;

            PermanentUnlockManager.Register(new PermanentUnlockDefinition
            {
                Id = UnlockId,
                Eyebrow = "THE",
                Title = "Letztes Jahr Press",
                UnlockedLine1 = "HAS BEEN <b><size=128%>PERMANENTLY</size></b> UNLOCKED",
                UnlockedLine2 = "AND ADDED TO YOUR ESTATE.",
                BenefitDescription = "A 1963 Continental lever press in the Entrance Hall.\nTurn its Tempo dial from Decaf (1.0x) to Red Eye (2.0x) to adjust game speed.",
                ArtResourceName = "letztes_jahr_press_art.png",
                IconResourceName = "letztes_jahr_press_icon.png",
                UnlockAudioClipName = "Flames of Blue 3",
                IsUnlockedOverride = () => ExpansionSaveState.Current.LetztesJahrPressUnlocked,
                OnUnlockedPersisted = () =>
                {
                    ExpansionSaveState.Current.LetztesJahrPressUnlocked = true;
                }
            });

            BluePrinceFramework.Hosting.ModHostController.Instance.SceneExited += ResetTimeScaleForMenu;
            ExpansionCore.DebugInfo("[LetztesJahrPress] Initialized.");
        }

        public void OnNewDay(int dayNumber)
        {
            if (_pressRoot != null)
            {
                Object.Destroy(_pressRoot);
                _pressRoot = null;
            }
            if (_roastDynMesh != null)
            {
                Object.Destroy(_roastDynMesh);
                _roastDynMesh = null;
            }
            if (_foamDynMesh != null)
            {
                Object.Destroy(_foamDynMesh);
                _foamDynMesh = null;
            }

            _pressBuilt = false;
            _pressPreloadsQueued = false;
            _relocatedTrunkSpawnsGridPtr = IntPtr.Zero;
            _roastBtnTf = null;
            _foamBtnTf = null;
            _dialTf = null;
            _needleTf = null;
            _leverTf = null;
            _pilotRenderer = null;
            _pilotGlowLight = null;
            _steamPs = null;
            _videoBackdropTf = null;
            _videoPlayer = null;
            _pauseUiTf = null;
            _uiDocsContainerTf = null;
            _cachedSlowGuardClamped = false;
            _nextSlowGuardPollAt = 0f;
            _leverAnimT = -1f;
            _leverCooldownUntil = 0f;
            _steamBurstUntil = 0f;

            _roastIdx = DefaultRoastIdx;
            _foamIdx = DefaultFoamIdx;

            int savedNotch = ExpansionSaveState.IsSlotLoaded ? ClampNotch(ExpansionSaveState.Current.LetztesJahrPressSpeedNotch) : 0;
            float startDeg = (ExpansionSaveState.IsSlotLoaded && IsPressUnlocked()) ? NotchToDegrees(savedNotch) : NotchToDegrees(0);
            _currentDialDeg = startDeg;
            _targetDialDeg = startDeg;
            _slotDialSynced = ExpansionSaveState.IsSlotLoaded;

            // Stagger initial spawn check cleanly after Entrance Hall settles
            _nextSpawnRetryAt = Time.unscaledTime + 0.53f;
            _nextGuardCacheRetryAt = Time.unscaledTime + 0.67f;
        }

        public static void ResetTimeScaleForMenu()
        {
            if (_appliedCustomTimeScale)
            {
                if (Time.timeScale > 1.001f)
                    Time.timeScale = 1.0f;
                _appliedCustomTimeScale = false;
            }
        }

        public static bool IsPressUnlocked()
        {
            return PermanentUnlockManager.IsUnlocked(UnlockId) || ExpansionSaveState.Current.LetztesJahrPressUnlocked;
        }

        public static int CurrentSpeedNotch => IsPressUnlocked() ? ClampNotch(ExpansionSaveState.Current.LetztesJahrPressSpeedNotch) : 0;

        public static float CurrentTargetSpeed => 1.0f + SpeedStepPerNotch * CurrentSpeedNotch;

#if DEBUG
        public static void DebugSetUnlockedAndNotch(bool unlocked, int notch)
        {
            ExpansionSaveState.Current.LetztesJahrPressUnlocked = unlocked;
            var list = ExpansionSaveState.Current.UnlockedPermanentAdditions;
            if (unlocked)
            {
                if (list != null && !list.Contains(UnlockId))
                    list.Add(UnlockId);
            }
            else
            {
                if (list != null)
                {
                    for (int i = list.Count - 1; i >= 0; i--)
                    {
                        if (string.Equals(list[i], UnlockId, StringComparison.OrdinalIgnoreCase))
                            list.RemoveAt(i);
                    }
                }
                if (_instance != null)
                {
                    _instance._roastIdx = DefaultRoastIdx;
                    _instance._foamIdx = DefaultFoamIdx;
                }
                ResetTimeScaleForMenu();
            }
            ExpansionSaveState.Current.LetztesJahrPressSpeedNotch = ClampNotch(notch);
            ExpansionSaveState.Save();
            _instance?.RefreshVisualState(immediate: true);
        }

        public static void DebugResetUnlock()
        {
            DebugSetUnlockedAndNotch(unlocked: false, notch: 0);
            ExpansionCore.DebugInfo("[LetztesJahrPress] Debug reset unlock -> locked (1.0x Decaf, default Sigils restored).");
        }

        public static void DebugTriggerLiveUnlockSequence()
        {
            if (_instance == null) return;
            _instance._roastIdx = OrindaAriesIdx;
            _instance._foamIdx = MoraJaiIdx;
            _instance.RefreshSigilButtonUvs();
            _instance.OnBrewLeverPulled();
        }
#endif


        public void OnUpdate()
        {
            if (GridManager.Instance == null)
            {
                ResetTimeScaleForMenu();
                return;
            }

            float now = Time.unscaledTime;
            float dt = Mathf.Min(0.05f, Time.unscaledDeltaTime);

            // 0. Re-sync saved dial notch once active profile slot loads (OnNewDay(0) can run before SlotSaveStore resolves)
            if (!_slotDialSynced &&
                ExpansionSaveState.IsSlotLoaded &&
                !BluePrinceFramework.Persistence.QuickSaveRuntimeGate.IsQuickLoadActive)
            {
                _slotDialSynced = true;
                float savedDeg = NotchToDegrees(CurrentSpeedNotch);
                _currentDialDeg = savedDeg;
                _targetDialDeg = savedDeg;
                if (_pressBuilt && _pressRoot != null)
                    RefreshVisualState(immediate: true);
            }

            // 1. Pre-parse all 7 press OBJs off-thread & decode 3 PNGs (1/frame) before assembling Entrance Hall press
            if (!_pressBuilt && now >= _nextSpawnRetryAt)
            {
                if (!_pressPreloadsQueued)
                {
                    _pressPreloadsQueued = true;
                    QueuePressAssetPreloads();
                    _nextSpawnRetryAt = now + 0.12f;
                }
                else if (ArePressAssetsReady())
                {
                    _nextSpawnRetryAt = now + 0.73f;
                    TrySpawnInEntranceHall();
                }
                else
                {
                    _nextSpawnRetryAt = now + 0.08f;
                }
            }

            // 2. Drive Guarded Time.timeScale (zero allocations!)
            TickGuardedTimeScale(now);

            if (!_pressBuilt || _pressRoot == null)
                return;

            // 3. Smooth mechanical lever pull, dial easing, and steam burst
            TickMechanicalAnimations(now, dt);
        }

        internal static void CaptureQuickSave(QuickSave.WorldAndRoomsQuickSaveData dst)
        {
            if (dst == null || _instance == null) return;
            dst.LetztesJahrRoastIdx = _instance._roastIdx;
            dst.LetztesJahrFoamIdx = _instance._foamIdx;
        }

        internal static void RestoreQuickSave(QuickSave.WorldAndRoomsQuickSaveData src)
        {
            if (src == null || _instance == null) return;
            _instance._roastIdx = src.LetztesJahrRoastIdx;
            _instance._foamIdx = src.LetztesJahrFoamIdx;
            _instance._slotDialSynced = true;
            float savedDeg = NotchToDegrees(CurrentSpeedNotch);
            _instance._currentDialDeg = savedDeg;
            _instance._targetDialDeg = savedDeg;
            if (_instance._pressBuilt && _instance._pressRoot != null)
                _instance.RefreshVisualState(immediate: true);

            _instance._relocatedTrunkSpawnsGridPtr = IntPtr.Zero;
            var eh = ExpansionSceneCache.GetEntranceHall();
            if (eh != null)
                _instance.EnsureEntranceTrunkSpawnsRelocated(eh.transform);
        }

        private void TickGuardedTimeScale(float now)
        {
            bool unlocked = IsPressUnlocked();
            int notch = unlocked ? ClampNotch(ExpansionSaveState.Current.LetztesJahrPressSpeedNotch) : 0;
            float desired = unlocked ? (1.0f + SpeedStepPerNotch * notch) : 1.0f;

            // Never fight a game pause (Time.timeScale == 0)
            float curScale = Time.timeScale;
            if (curScale <= 0.01f)
                return;

            if (desired <= 1.001f)
            {
                if (_appliedCustomTimeScale)
                {
                    if (curScale > 1.001f)
                        Time.timeScale = 1.0f;
                    _appliedCustomTimeScale = false;
                }
                return;
            }

            if (ShouldClampToNormalSpeed(now))
            {
                if (curScale > 1.001f)
                    Time.timeScale = 1.0f;
                return;
            }

            if (Mathf.Abs(curScale - desired) > 0.005f)
            {
                Time.timeScale = desired;
            }
            _appliedCustomTimeScale = true;
        }

        private bool ShouldClampToNormalSpeed(float now)
        {
            // Never accelerate QuickLoad settle timers or expansion cutscenes/overlays
            if (BluePrinceFramework.Persistence.QuickSaveRuntimeGate.IsQuickLoadActive) return true;
            if (PermanentUnlockManager.IsSequenceRunning) return true;
            if (NativeBlueprintUi.HasActiveModal) return true;

            // Lazily resolve vanilla UI / Video roots with 3.0s negative-cache backoff
            if ((_videoBackdropTf == null || _pauseUiTf == null || _uiDocsContainerTf == null) && now >= _nextGuardCacheRetryAt)
            {
                _nextGuardCacheRetryAt = now + 3.0f;
                if (_videoBackdropTf == null)
                {
                    var vb = GameObject.Find("/VIDEO CAM/Cinematic Player/backdrop (cull)");
                    if (vb != null) _videoBackdropTf = vb.transform;
                }
                if (_videoPlayer == null)
                {
                    var cp = GameObject.Find("/VIDEO CAM/Cinematic Player");
                    if (cp != null) _videoPlayer = cp.GetComponent<UnityEngine.Video.VideoPlayer>();
                }
                if (_pauseUiTf == null)
                {
                    var p = GameObject.Find("/UI OVERLAY CAM/PAUSE");
                    if (p != null) _pauseUiTf = p.transform;
                }
                if (_uiDocsContainerTf == null)
                {
                    var d = GameObject.Find("/UI OVERLAY CAM/UI Documents/DOCUMENTS");
                    if (d != null) _uiDocsContainerTf = d.transform;
                }
            }

            // Cutscene / Alzara / Room 46 / Intro video actively playing
            if (_videoBackdropTf != null && _videoBackdropTf.gameObject.activeInHierarchy)
                return true;
            if (_videoPlayer != null && _videoPlayer.isPlaying)
                return true;

            // Throttle child-list scan for vanilla Pause submenus (24 kids) & 3D Documents (387 kids) to ~7 Hz
            if (now >= _nextSlowGuardPollAt)
            {
                _nextSlowGuardPollAt = now + 0.14f;
                bool clamped = false;

                // Vanilla /UI OVERLAY CAM/PAUSE stays active; only its submenu children toggle activeSelf when paused
                if (_pauseUiTf != null)
                {
                    int pc = _pauseUiTf.childCount;
                    for (int i = 0; i < pc; i++)
                    {
                        var ch = _pauseUiTf.GetChild(i);
                        if (ch != null && ch.gameObject.activeSelf)
                        {
                            clamped = true;
                            break;
                        }
                    }
                }

                // Any 3D Document currently open under /UI OVERLAY CAM/UI Documents/DOCUMENTS
                if (!clamped && _uiDocsContainerTf != null && _uiDocsContainerTf.gameObject.activeInHierarchy)
                {
                    int dc = _uiDocsContainerTf.childCount;
                    for (int j = 0; j < dc; j++)
                    {
                        var doc = _uiDocsContainerTf.GetChild(j);
                        if (doc != null && doc.gameObject.activeSelf)
                        {
                            clamped = true;
                            break;
                        }
                    }
                }

                _cachedSlowGuardClamped = clamped;
            }

            return _cachedSlowGuardClamped;
        }

        private void TrySpawnInEntranceHall()
        {
            var eh = ExpansionSceneCache.GetEntranceHall();
            if (eh == null) return;

            Transform ehRoot = eh.transform;
            EnsureEntranceTrunkSpawnsRelocated(ehRoot);
            var master = TravelMementoDisplay.FindNativeMaterial(ehRoot, "Bequest__MasterMaterial");
            var outline = TravelMementoDisplay.FindNativeMaterial(ehRoot, "Outline");
            if (master == null) return;

            EnsureAssetsAndMaterials(master);
            if (_mainMat == null) return;

            Transform parent = ehRoot.Find("_CULLABLE") ?? ehRoot;
            Vector3 worldPos = new Vector3(
                ehRoot.position.x + EntranceNeWorldOffset.x,
                ehRoot.position.y,
                ehRoot.position.z + EntranceNeWorldOffset.z);

            // Snap cleanly to the real Entrance Hall checkered floor via downward raycast
            if (Physics.Raycast(worldPos + Vector3.up * 1.2f, Vector3.down, out var hit, 2.4f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                worldPos.y = hit.point.y;

            // Face due South cleanly beneath the NE bust niche (clear of both the pilaster and East striped bench)
            Quaternion rot = Quaternion.Euler(0f, EntranceNeWorldYawDeg, 0f);

            var root = new GameObject(RootPropName);
            root.transform.SetParent(parent, true);
            root.transform.position = worldPos;
            root.transform.rotation = rot;
            root.transform.localScale = Vector3.one;

            // Solid credenza collider so the player cannot walk through the console table
            var tableCol = root.AddComponent<BoxCollider>();
            tableCol.center = new Vector3(0.0f, 0.42f, 0.0f);
            tableCol.size = new Vector3(0.76f, 0.84f, 0.46f);
            tableCol.isTrigger = false;

            // 1. Main body (Walnut & marble credenza + Espresso housing + Boiler/Finial + Cups + ROAST NO. 63 Tin)
            var bodyGo = TravelMementoDisplay.SpawnSculptedPropLocal(
                "CotR_LJP_Body",
                BodyObjRes,
                root.transform,
                Vector3.zero,
                Quaternion.identity,
                master,
                outline,
                outlineThickness: 0.0022f,
                colliderSize: Vector3.zero,
                colliderCenter: Vector3.zero);
            ApplyMaterialToSubMesh(bodyGo, _mainMat);

            // 2. Interactive ROAST Sigil Button (Left)
            var roastGo = TravelMementoDisplay.SpawnSculptedPropLocal(
                "CotR_LJP_BtnRoast",
                RoastObjRes,
                root.transform,
                RoastBtnLocalPos,
                Quaternion.identity,
                master,
                outline,
                outlineThickness: 0.0012f,
                colliderSize: new Vector3(0.095f, 0.095f, 0.050f),
                colliderCenter: new Vector3(0f, 0f, 0.004f));
            if (roastGo != null)
            {
                _roastBtnTf = roastGo.transform;
                _roastDynMesh = CloneEditableMesh(roastGo);
                MakeTriggers(roastGo);
                RegisterPressControl(roastGo, canInteract: () => !IsPressUnlocked(), onClick: () => StepRoast(1), onRightClick: () => StepRoast(-1));
            }

            // 3. Interactive FOAM Sigil Button (Right)
            var foamGo = TravelMementoDisplay.SpawnSculptedPropLocal(
                "CotR_LJP_BtnFoam",
                FoamObjRes,
                root.transform,
                FoamBtnLocalPos,
                Quaternion.identity,
                master,
                outline,
                outlineThickness: 0.0012f,
                colliderSize: new Vector3(0.095f, 0.095f, 0.050f),
                colliderCenter: new Vector3(0f, 0f, 0.004f));
            if (foamGo != null)
            {
                _foamBtnTf = foamGo.transform;
                _foamDynMesh = CloneEditableMesh(foamGo);
                MakeTriggers(foamGo);
                RegisterPressControl(foamGo, canInteract: () => !IsPressUnlocked(), onClick: () => StepFoam(1), onRightClick: () => StepFoam(-1));
            }

            // 4. Interactive 6-Notch Speed Dial (Lower Right)
            var dialGo = TravelMementoDisplay.SpawnSculptedPropLocal(
                "CotR_LJP_SpeedDial",
                DialObjRes,
                root.transform,
                DialLocalPos,
                Quaternion.identity,
                master,
                outline,
                outlineThickness: 0.0011f,
                colliderSize: new Vector3(0.115f, 0.115f, 0.060f),
                colliderCenter: new Vector3(0f, 0f, 0.008f));
            if (dialGo != null)
            {
                ApplyMaterialToSubMesh(dialGo, _mainMat);
                _dialTf = dialGo.transform;
                MakeTriggers(dialGo);
                RegisterPressControl(dialGo, canInteract: null, onClick: () => StepSpeedDial(1), onRightClick: () => StepSpeedDial(-1));
            }

            // 5. Animated Crimson Pressure Gauge Needle (Lower Left)
            var needleGo = TravelMementoDisplay.SpawnSculptedPropLocal(
                "CotR_LJP_PressureNeedle",
                NeedleObjRes,
                root.transform,
                GaugeLocalPos,
                Quaternion.identity,
                master,
                outline: null,
                outlineThickness: 0.0f,
                colliderSize: Vector3.zero,
                colliderCenter: Vector3.zero);
            if (needleGo != null)
            {
                ApplyMaterialToSubMesh(needleGo, _mainMat);
                _needleTf = needleGo.transform;
            }

            // 6. Recessed Pilot Lamp Jewel (Center Lower Panel)
            var jewelGo = TravelMementoDisplay.SpawnSculptedPropLocal(
                "CotR_LJP_PilotJewel",
                JewelObjRes,
                root.transform,
                PilotLocalPos,
                Quaternion.identity,
                master,
                outline: null,
                outlineThickness: 0.0f,
                colliderSize: Vector3.zero,
                colliderCenter: Vector3.zero);
            if (jewelGo != null)
            {
                _pilotRenderer = FindMainMeshRenderer(jewelGo);
                var glowGo = new GameObject("PilotGlowLight");
                glowGo.transform.SetParent(jewelGo.transform, false);
                glowGo.transform.localPosition = new Vector3(0f, 0f, 0.025f);
                _pilotGlowLight = glowGo.AddComponent<Light>();
                _pilotGlowLight.type = LightType.Point;
                _pilotGlowLight.range = 0.14f;
                _pilotGlowLight.intensity = 0f;
                _pilotGlowLight.shadows = LightShadows.None;
            }

            // 7. Interactive Chrome Brew Lever (Right Flank)
            var leverGo = TravelMementoDisplay.SpawnSculptedPropLocal(
                "CotR_LJP_BrewLever",
                LeverObjRes,
                root.transform,
                LeverLocalPos,
                Quaternion.identity,
                master,
                outline,
                outlineThickness: 0.0016f,
                colliderSize: new Vector3(0.22f, 0.34f, 0.14f),
                colliderCenter: new Vector3(-0.08f, -0.10f, 0.0f));
            if (leverGo != null)
            {
                ApplyMaterialToSubMesh(leverGo, _mainMat);
                _leverTf = leverGo.transform;
                MakeTriggers(leverGo);
                RegisterPressControl(leverGo, canInteract: null, onClick: () => { if (Time.unscaledTime >= _leverCooldownUntil) OnBrewLeverPulled(); }, onRightClick: null);
            }

            // 8. Soft local tungsten reading light illuminating the faceplate cleanly in the NE corner
            var lightGo = new GameObject("CotR_LJP_FaceplateLight");
            lightGo.transform.SetParent(root.transform, false);
            lightGo.transform.localPosition = new Vector3(0.06f, 1.32f, 0.62f);
            var faceLight = lightGo.AddComponent<Light>();
            faceLight.type = LightType.Point;
            faceLight.color = new Color(1.0f, 0.91f, 0.76f, 1f);
            faceLight.intensity = 0.42f;
            faceLight.range = 1.75f;
            faceLight.shadows = LightShadows.None;

            // 9. Cloned vanilla subtle Steam ParticleSystem anchored at the left steam wand tip
            AttachSteamEffect(root.transform);

            _pressRoot = root;
            _pressWorldPos = worldPos;
            _pressBuilt = true;

            RefreshVisualState(immediate: true);
            ExpansionCore.DebugInfo($"[LetztesJahrPress] Spawned in Entrance Hall NE corner at {worldPos} (unlocked={IsPressUnlocked()}, notch={CurrentSpeedNotch}).");
        }

        /// <summary>
        /// Moves vanilla `TRUNK 1 SPWN 1`, `TRUNK 1 SPWN 2` (overlapping Letztes Jahr Press) and
        /// `TRUNK 1 SPWN 4` (overlapping Reddington Fruit Basket on the NE bench) to clear perimeter
        /// floor spots and moves any still-unconsumed entries to the back of `/ROOMS/Entrance Hall`'s
        /// `chests` PlayMakerArrayListProxy so all 17 trunk slots remain available without visual overlap.
        /// </summary>
        private void EnsureEntranceTrunkSpawnsRelocated(Transform ehRoot)
        {
            if (ehRoot == null) return;
            var gm = GridManager.Instance;
            IntPtr gridPtr = gm != null ? gm.Pointer : IntPtr.Zero;
            if (gridPtr == IntPtr.Zero || _relocatedTrunkSpawnsGridPtr == gridPtr)
                return;

            try
            {
                Transform pickupItems = ehRoot.Find("_GAMEPLAY/_Pickup Items");
                if (pickupItems == null) return;

                var movedTargets = new GameObject[RelocatedEntranceTrunkSpawns.Length];
                int movedCount = 0;
                for (int i = 0; i < RelocatedEntranceTrunkSpawns.Length; i++)
                {
                    var spec = RelocatedEntranceTrunkSpawns[i];
                    Transform spwnTf = pickupItems.Find(spec.Name);
                    if (spwnTf == null) continue;

                    spwnTf.position = new Vector3(
                        ehRoot.position.x + spec.WorldOffsetFromEh.x,
                        ehRoot.position.y + spec.WorldOffsetFromEh.y,
                        ehRoot.position.z + spec.WorldOffsetFromEh.z);
                    spwnTf.rotation = Quaternion.Euler(0f, spec.WorldYawDeg, 0f);
                    movedTargets[i] = spwnTf.gameObject;
                    movedCount++;
                }

                int reorderedCount = 0;
                var proxies = ehRoot.gameObject.GetComponents<PlayMakerArrayListProxy>();
                if (proxies != null)
                {
                    for (int p = 0; p < proxies.Length; p++)
                    {
                        var px = proxies[p];
                        if (px == null || !string.Equals(px.referenceName, "chests", StringComparison.OrdinalIgnoreCase))
                            continue;

                        var al = px.arrayList;
                        if (al != null && al.Count > 0)
                        {
                            for (int m = 0; m < movedTargets.Length; m++)
                            {
                                var targetGo = movedTargets[m];
                                if (targetGo == null) continue;

                                int foundIdx = -1;
                                for (int idx = 0; idx < al.Count; idx++)
                                {
                                    var entry = al[idx];
                                    if (entry == null) continue;
                                    var entryGo = entry.TryCast<GameObject>();
                                    if (entryGo != null && entryGo == targetGo)
                                    {
                                        foundIdx = idx;
                                        break;
                                    }
                                }

                                if (foundIdx >= 0)
                                {
                                    al.RemoveAt(foundIdx);
                                    al.Add(targetGo);
                                    reorderedCount++;
                                }
                            }
                        }

                        var preFill = px.preFillGameObjectList;
                        if (preFill != null && preFill.Count > 0)
                        {
                            for (int m = 0; m < movedTargets.Length; m++)
                            {
                                var targetGo = movedTargets[m];
                                if (targetGo == null) continue;

                                int foundIdx = -1;
                                for (int idx = 0; idx < preFill.Count; idx++)
                                {
                                    if (preFill[idx] == targetGo)
                                    {
                                        foundIdx = idx;
                                        break;
                                    }
                                }

                                if (foundIdx >= 0)
                                {
                                    preFill.RemoveAt(foundIdx);
                                    preFill.Add(targetGo);
                                }
                            }
                        }
                        break;
                    }
                }

                _relocatedTrunkSpawnsGridPtr = gridPtr;
                ExpansionCore.DebugInfo($"[LetztesJahrPress] Relocated {movedCount} Entrance Hall trunk spawn markers (1, 2, 4) and moved {reorderedCount} to the back of `chests`.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[LetztesJahrPress] Failed to relocate Entrance Hall trunk spawns: {ex.Message}");
            }
        }

        private void AttachSteamEffect(Transform rootTf)
        {
            try
            {
                var srcSteam = GameObject.Find("/UNDERGROUND/Sanctum Tunnel/_CULLABLE - sanctum tunnel/_STATIC/LAYER 5/Steam")
                            ?? GameObject.Find("/TERRAIN/SOUTH SECTOR/_CLIFF AREA/_CLIFF TO CULL/DRIVE TUNNEL/BAKE LAYERS/L16  cast recieve/DRIVE TUNNEL 3/ROOM 4/red panel/Steam");
                if (srcSteam == null) return;

                var clone = Object.Instantiate(srcSteam, rootTf, false);
                clone.name = "CotR_LJP_SteamWandFx";
                clone.transform.localPosition = SteamTipLocalPos;
                clone.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f);
                clone.transform.localScale = Vector3.one * 0.14f;

                // Strip any vanilla PlayMakerFSMs
                var fsms = clone.GetComponentsInChildren<PlayMakerFSM>(true);
                for (int i = 0; i < fsms.Length; i++)
                {
                    if (fsms[i] != null) Object.Destroy(fsms[i]);
                }

                clone.SetActive(true);
                _steamPs = clone.GetComponent<ParticleSystem>() ?? clone.GetComponentInChildren<ParticleSystem>(true);
                if (_steamPs != null)
                {
                    var main = _steamPs.main;
                    main.scalingMode = ParticleSystemScalingMode.Hierarchy;
                    main.startSpeedMultiplier = 0.45f;
                    main.startLifetimeMultiplier = 0.85f;
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[LetztesJahrPress] Optional steam FX skipped: {ex.Message}");
            }
        }

        private static void RegisterPressControl(GameObject go, Func<bool> canInteract, Action onClick, Action onRightClick)
        {
            var col = go != null ? go.GetComponentInChildren<Collider>(true) : null;
            if (col == null) return;
            BluePrinceFramework.Interaction.WorldInteractionService.Instance.Register(
                new BluePrinceFramework.Interaction.DelegateWorldInteractable(
                    col, maxDistance: 3.8f, onClick: onClick, canInteract: canInteract, allowKeyE: true, onRightClick: onRightClick));
        }

        private void StepRoast(int dir)
        {
            _roastIdx = (_roastIdx + dir + RealmCount) % RealmCount;
            _roastPushT = 0f;
            RefreshSigilButtonUvs();
            ExpansionAudioService.PlayOneShot3D("Pickup&Clicks51 - ButtonPress", _roastBtnTf.position, volume: 0.72f, pitch: 0.96f, maxDist: 10f, bus: MixerBus.Gameplay);
        }

        private void StepFoam(int dir)
        {
            _foamIdx = (_foamIdx + dir + RealmCount) % RealmCount;
            _foamPushT = 0f;
            RefreshSigilButtonUvs();
            ExpansionAudioService.PlayOneShot3D("Pickup&Clicks51 - ButtonPress", _foamBtnTf.position, volume: 0.72f, pitch: 1.06f, maxDist: 10f, bus: MixerBus.Gameplay);
        }

        private void StepSpeedDial(int dir)
        {
            if (!IsPressUnlocked())
            {
                ExpansionAudioService.PlayOneShot3D("Pickup&Clicks45 - Soft Click", _dialTf.position, volume: 0.45f, pitch: 0.72f, maxDist: 8f, bus: MixerBus.Gameplay);
                return;
            }
            int nextNotch = (CurrentSpeedNotch + dir + (MaxSpeedNotch + 1)) % (MaxSpeedNotch + 1);
            SetSpeedNotch(nextNotch);
        }

        private void OnBrewLeverPulled()
        {
            float now = Time.unscaledTime;
            _leverAnimT = 0f;
            Vector3 sfxPos = _leverTf != null ? _leverTf.position : _pressWorldPos + Vector3.up * 1.15f;

            if (IsPressUnlocked())
            {
                // Playful espresso pull & steam burst when already unlocked
                _leverAnimDuration = 0.65f;
                _leverTargetPullDeg = 42f;
                _leverCooldownUntil = now + 0.75f;
                _steamBurstUntil = now + 1.4f;
                ExpansionAudioService.PlayOneShot3D("Boiler Room Blue Lever 1", sfxPos, volume: 0.55f, pitch: 1.25f, maxDist: 10f, bus: MixerBus.Gameplay);
                PlayShortSteamHiss(sfxPos, volume: 0.42f);
                return;
            }

            // Check the canonical Act 2 sigil solution: ROAST = Orinda Aries (Black), FOAM = Mora-Jai (White)
            bool solved = (_roastIdx == OrindaAriesIdx && _foamIdx == MoraJaiIdx);
            if (!solved)
            {
                // Dry metallic sputter/clunk — stays silent with zero text hints
                _leverAnimDuration = 0.75f;
                _leverTargetPullDeg = 22f;
                _leverCooldownUntil = now + 0.85f;
                ExpansionAudioService.PlayOneShot3D("broken_lever_I", sfxPos, volume: 0.58f, pitch: 1.12f, maxDist: 10f, bus: MixerBus.Gameplay);
                return;
            }

            // SOLVED! Let PermanentUnlockManager.TriggerUnlock persist LetztesJahrPressUnlocked via OnUnlockedPersisted
            // BEFORE RefreshVisualState so TriggerUnlock sees it as newly unlocked and plays the full 6-step fanfare!
            _leverAnimDuration = 1.15f;
            _leverTargetPullDeg = 48f;
            _leverCooldownUntil = now + 2.5f;
            _steamBurstUntil = now + 2.6f;

            if (ExpansionSaveState.Current.LetztesJahrPressSpeedNotch <= 0)
                ExpansionSaveState.Current.LetztesJahrPressSpeedNotch = 2; // 1.4x Americano immediate feel

            PermanentUnlockManager.TriggerUnlock(
                UnlockId,
                preFadeAnimDelay: 1.65f,
                cameraLookTarget: _pressWorldPos + Vector3.up * 1.08f);

            RefreshVisualState(immediate: false);
            ExpansionAudioService.PlayOneShot3D("Boiler Room Blue Lever 1", sfxPos, volume: 0.72f, pitch: 1.18f, maxDist: 12f, bus: MixerBus.Gameplay);
            PlayShortSteamHiss(sfxPos, volume: 0.58f);
        }

        private void SetSpeedNotch(int notch)
        {
            notch = ClampNotch(notch);
            ExpansionSaveState.Current.LetztesJahrPressSpeedNotch = notch;
            ExpansionSaveState.Save();

            _targetDialDeg = NotchToDegrees(notch);
            RefreshPilotVisual();
            RefreshSteamState(Time.unscaledTime);

            Vector3 pos = _dialTf != null ? _dialTf.position : _pressWorldPos + Vector3.up * 1.0f;
            float pitch = 0.88f + notch * 0.085f;
            ExpansionAudioService.PlayOneShot3D("Pickup&Clicks08 - Big Click", pos, volume: 0.65f, pitch: pitch, maxDist: 10f, bus: MixerBus.Gameplay);
            if (notch > 0)
            {
                _steamBurstUntil = Time.unscaledTime + 0.70f;
                PlayShortSteamHiss(pos, volume: 0.24f + notch * 0.04f);
            }

            ExpansionCore.DebugInfo($"[LetztesJahrPress] Speed notch set to {notch} ({1.0f + SpeedStepPerNotch * notch:F1}x).");
        }

        private static void PlayShortSteamHiss(Vector3 pos, float volume)
        {
            // Short 0.72s spatialized 3D hiss using vanilla Gas Hiss so it emanates from the press wand
            var layers = new[]
            {
                new LayeredSfxLayer("Gas Hiss", 0.0f, 0.72f, 0.15f, volume, 0.04f, 0.28f, 1.18f, 1.02f)
            };
            ExpansionAudioService.PlayLayeredCue3D("LetztesJahrPress.Steam", layers, pos, maxDist: 10f, bus: MixerBus.Gameplay);
        }

        private void TickMechanicalAnimations(float now, float dt)
        {
            // 1. Smooth brass dial & crimson pressure needle easing
            if (Mathf.Abs(_currentDialDeg - _targetDialDeg) > 0.15f)
            {
                _currentDialDeg = Mathf.MoveTowards(_currentDialDeg, _targetDialDeg, 420f * dt);
                ApplyDialAndNeedleAngles(_currentDialDeg);
            }

            // 2. Spring-loaded chrome brew lever pull & return
            if (_leverAnimT >= 0f && _leverTf != null)
            {
                _leverAnimT += dt / Mathf.Max(0.1f, _leverAnimDuration);
                if (_leverAnimT >= 1f)
                {
                    _leverAnimT = -1f;
                    _leverTf.localRotation = Quaternion.identity;
                }
                else
                {
                    // Quick firm pull down (0..0.38), smooth spring return (0.38..1.0)
                    float phase = _leverAnimT < 0.38f
                        ? Mathf.Sin((_leverAnimT / 0.38f) * Mathf.PI * 0.5f)
                        : Mathf.Cos(((_leverAnimT - 0.38f) / 0.62f) * Mathf.PI * 0.5f);
                    _leverTf.localRotation = Quaternion.Euler(phase * _leverTargetPullDeg, 0f, 0f);
                }
            }

            // 2b. Tactile ROAST & FOAM square sigil button push-in & springback (0.16s)
            TickButtonPush(ref _roastPushT, _roastBtnTf, RoastBtnLocalPos, dt);
            TickButtonPush(ref _foamPushT, _foamBtnTf, FoamBtnLocalPos, dt);

            // 3. Steam wisp visibility
            RefreshSteamState(now);
        }

        private static void TickButtonPush(ref float animT, Transform btnTf, Vector3 restLocalPos, float dt)
        {
            if (animT < 0f || btnTf == null) return;
            animT += dt / 0.16f;
            if (animT >= 1f)
            {
                animT = -1f;
                btnTf.localPosition = restLocalPos;
                return;
            }
            float depth = Mathf.Sin(animT * Mathf.PI) * 0.014f;
            btnTf.localPosition = restLocalPos + new Vector3(0f, 0f, -depth);
        }

        private void RefreshVisualState(bool immediate)
        {
            int notch = CurrentSpeedNotch;
            _targetDialDeg = NotchToDegrees(notch);
            if (immediate)
            {
                _currentDialDeg = _targetDialDeg;
                ApplyDialAndNeedleAngles(_currentDialDeg);
            }
            RefreshSigilButtonUvs();
            RefreshPilotVisual();
            RefreshSteamState(Time.unscaledTime);
        }

        private void ApplyDialAndNeedleAngles(float deg)
        {
            var rot = Quaternion.Euler(0f, 0f, deg);
            if (_dialTf != null) _dialTf.localRotation = rot;
            if (_needleTf != null) _needleTf.localRotation = rot;
        }

        private void RefreshSigilButtonUvs()
        {
            // Keep both ROAST & FOAM buttons in the same white-on-black medallion style before and after unlock
            bool unlocked = IsPressUnlocked();
            int roast = unlocked ? OrindaAriesIdx : _roastIdx;
            int foam = unlocked ? MoraJaiIdx : _foamIdx;
            GetLockedAtlasRect(roast, out float ru0, out float rv0, out float ru1, out float rv1);
            GetLockedAtlasRect(foam, out float fu0, out float fv0, out float fu1, out float fv1);
            ApplyButtonVisual(_roastBtnTf, _roastDynMesh, _sigilLockedMat, ru0, rv0, ru1, rv1);
            ApplyButtonVisual(_foamBtnTf, _foamDynMesh, _sigilLockedMat, fu0, fv0, fu1, fv1);
        }

        private static void GetLockedAtlasRect(int idx, out float u0, out float v0, out float u1, out float v1)
        {
            idx = ((idx % RealmCount) + RealmCount) % RealmCount;
            int col = idx % 4;
            int row = idx / 4;
            u0 = col * 0.25f;
            u1 = u0 + 0.25f;
            v1 = 1.0f - row * 0.5f;
            v0 = v1 - 0.5f;
        }

        private static void ApplyButtonVisual(Transform btnTf, Mesh dynMesh, Material mat, float u0, float v0, float u1, float v1)
        {
            if (btnTf == null || dynMesh == null || mat == null) return;

            var mr = FindMainMeshRenderer(btnTf.gameObject);
            if (mr != null)
            {
                var mats = new Material[mr.sharedMaterials.Length];
                for (int i = 0; i < mats.Length; i++) mats[i] = mat;
                mr.sharedMaterials = mats;
            }

            // Remap front-facing (+Z) button medallion disc UVs cleanly into [u0..u1, v0..v1]
            var verts = dynMesh.vertices;
            var nrms = dynMesh.normals;
            var uvs = dynMesh.uv;
            if (uvs == null || uvs.Length != verts.Length)
                uvs = new Vector2[verts.Length];

            const float r = 0.036f;
            for (int i = 0; i < verts.Length; i++)
            {
                if (nrms[i].z > 0.5f)
                {
                    // Remember X was mirrored (-bx) when loaded into Unity, so +X is left (u0) and -X is right (u1)!
                    float tx = Mathf.Clamp01((-verts[i].x + r) / (2.0f * r));
                    float ty = Mathf.Clamp01((verts[i].y + r) / (2.0f * r));
                    uvs[i] = new Vector2(Mathf.Lerp(u0, u1, tx), Mathf.Lerp(v0, v1, ty));
                }
                else
                {
                    // Rim sits in neutral brass edge region of medallion border
                    uvs[i] = new Vector2(Mathf.Lerp(u0, u1, 0.05f), Mathf.Lerp(v0, v1, 0.5f));
                }
            }
            dynMesh.uv = uvs;
        }

        private void RefreshPilotVisual()
        {
            if (_pilotRenderer == null) return;
            bool unlocked = IsPressUnlocked();
            int notch = CurrentSpeedNotch;

            if (!unlocked || notch == 0)
            {
                _pilotRenderer.sharedMaterial = _pilotOffMat;
                if (_pilotGlowLight != null) _pilotGlowLight.intensity = 0f;
            }
            else if (notch >= MaxSpeedNotch)
            {
                // Notch VI · RED EYE — crisp unlit Lorelei crimson jewel with whisper-tight collar glint (zero toon hotspot on saucer)
                _pilotRenderer.sharedMaterial = _pilotRedMat;
                if (_pilotGlowLight != null)
                {
                    _pilotGlowLight.color = new Color(1.0f, 0.14f, 0.16f, 1f);
                    _pilotGlowLight.intensity = 0.14f;
                }
            }
            else
            {
                // Notches II..V — subtle warm amber jewel
                _pilotRenderer.sharedMaterial = _pilotAmberMat;
                if (_pilotGlowLight != null)
                {
                    _pilotGlowLight.color = new Color(1.0f, 0.68f, 0.22f, 1f);
                    _pilotGlowLight.intensity = 0.08f;
                }
            }
        }

        private void RefreshSteamState(float now)
        {
            if (_steamPs == null) return;
            bool shouldEmit = (IsPressUnlocked() && CurrentSpeedNotch > 0) || now < _steamBurstUntil;
            var emission = _steamPs.emission;
            if (!shouldEmit)
            {
                if (_steamPs.isPlaying) _steamPs.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                return;
            }

            float targetRate = now < _steamBurstUntil ? 18f : (3.5f + CurrentSpeedNotch * 1.4f);
            emission.rateOverTimeMultiplier = targetRate;
            if (!_steamPs.isPlaying) _steamPs.Play(true);
        }

        private static float NotchToDegrees(int notch)
        {
            // Notch 0 (I DECAF) = -120 deg (8 o'clock) -> Notch 5 (VI RED EYE) = +120 deg (4 o'clock), 48 deg per step
            return -120f + ClampNotch(notch) * 48f;
        }

        private static int ClampNotch(int notch)
        {
            if (notch < 0) return 0;
            if (notch > MaxSpeedNotch) return MaxSpeedNotch;
            return notch;
        }

        private static void MakeTriggers(GameObject go)
        {
            var cols = go.GetComponentsInChildren<BoxCollider>(true);
            for (int i = 0; i < cols.Length; i++)
            {
                if (cols[i] != null) cols[i].isTrigger = true;
            }
        }

        private static MeshRenderer FindMainMeshRenderer(GameObject go)
        {
            if (go == null) return null;
            var direct = go.GetComponent<MeshRenderer>();
            if (direct != null && direct.gameObject.name.IndexOf("_OUT", StringComparison.OrdinalIgnoreCase) < 0)
                return direct;
            var mrs = go.GetComponentsInChildren<MeshRenderer>(true);
            for (int i = 0; i < mrs.Length; i++)
            {
                var mr = mrs[i];
                if (mr != null && mr.gameObject.name.IndexOf("_OUT", StringComparison.OrdinalIgnoreCase) < 0)
                    return mr;
            }
            return null;
        }

        private static Mesh CloneEditableMesh(GameObject go)
        {
            var mr = FindMainMeshRenderer(go);
            if (mr == null) return null;
            var mf = mr.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) return null;
            var clone = Object.Instantiate(mf.sharedMesh);
            clone.hideFlags = HideFlags.DontUnloadUnusedAsset;
            mf.sharedMesh = clone;
            return clone;
        }

        private static void ApplyMaterialToSubMesh(GameObject go, Material mat)
        {
            if (go == null || mat == null) return;
            var mr = FindMainMeshRenderer(go);
            if (mr == null) return;
            var arr = new Material[mr.sharedMaterials.Length];
            for (int i = 0; i < arr.Length; i++) arr[i] = mat;
            mr.sharedMaterials = arr;
        }

        private static void QueuePressAssetPreloads()
        {
            TravelMementoDisplay.PreloadSculptedPropAsync(BodyObjRes, 0.0022f);
            TravelMementoDisplay.PreloadSculptedPropAsync(RoastObjRes, 0.0012f);
            TravelMementoDisplay.PreloadSculptedPropAsync(FoamObjRes, 0.0012f);
            TravelMementoDisplay.PreloadSculptedPropAsync(DialObjRes, 0.0011f);
            TravelMementoDisplay.PreloadSculptedPropAsync(NeedleObjRes, 0.0f);
            TravelMementoDisplay.PreloadSculptedPropAsync(JewelObjRes, 0.0f);
            TravelMementoDisplay.PreloadSculptedPropAsync(LeverObjRes, 0.0016f);

            if (_mainTex == null) TravelMementoDisplay.QueueEmbeddedTextureDecode(MainTexRes, mipChain: true);
            if (_sigilLockedTex == null) TravelMementoDisplay.QueueEmbeddedTextureDecode(SigilLockedTexRes, mipChain: true);
        }

        private static bool ArePressAssetsReady()
        {
            if (!TravelMementoDisplay.IsSculptedPropReady(BodyObjRes, 0.0022f)) return false;
            if (!TravelMementoDisplay.IsSculptedPropReady(RoastObjRes, 0.0012f)) return false;
            if (!TravelMementoDisplay.IsSculptedPropReady(FoamObjRes, 0.0012f)) return false;
            if (!TravelMementoDisplay.IsSculptedPropReady(DialObjRes, 0.0011f)) return false;
            if (!TravelMementoDisplay.IsSculptedPropReady(NeedleObjRes, 0.0f)) return false;
            if (!TravelMementoDisplay.IsSculptedPropReady(JewelObjRes, 0.0f)) return false;
            if (!TravelMementoDisplay.IsSculptedPropReady(LeverObjRes, 0.0016f)) return false;

            if (_mainTex == null && !TravelMementoDisplay.TryGetCachedEmbeddedTexture(MainTexRes, out _mainTex)) return false;
            if (_sigilLockedTex == null && !TravelMementoDisplay.TryGetCachedEmbeddedTexture(SigilLockedTexRes, out _sigilLockedTex)) return false;
            return true;
        }

        private static void EnsureAssetsAndMaterials(Material master)
        {
            if (_mainTex == null && !TravelMementoDisplay.TryGetCachedEmbeddedTexture(MainTexRes, out _mainTex))
                _mainTex = LoadEmbeddedPng(MainTexRes);
            if (_sigilLockedTex == null && !TravelMementoDisplay.TryGetCachedEmbeddedTexture(SigilLockedTexRes, out _sigilLockedTex))
                _sigilLockedTex = LoadEmbeddedPng(SigilLockedTexRes);

            if (_mainMat == null && _mainTex != null)
                _mainMat = CreateBequestMat(master, "CotR_LJP_MainMat", _mainTex, specOpacity: 0.025f, dirtOpacity: 0.12f, hashOpacity: 0.10f);
            if (_sigilLockedMat == null && _sigilLockedTex != null)
                _sigilLockedMat = CreateBequestMat(master, "CotR_LJP_SigilLockedMat", _sigilLockedTex, specOpacity: 0.05f, dirtOpacity: 0.10f, hashOpacity: 0.08f);

            if (_pilotOffMat == null)
                _pilotOffMat = CreateSolidUnlitOrBequestMat(master, "CotR_LJP_PilotOff", new Color(0.14f, 0.15f, 0.17f, 1f), unlit: false);
            if (_pilotAmberMat == null)
                _pilotAmberMat = CreateSolidUnlitOrBequestMat(master, "CotR_LJP_PilotAmber", new Color(0.95f, 0.64f, 0.16f, 1f), unlit: true);
            if (_pilotRedMat == null)
                _pilotRedMat = CreateSolidUnlitOrBequestMat(master, "CotR_LJP_PilotRed", new Color(0.96f, 0.12f, 0.15f, 1f), unlit: true);
        }

        private static Material CreateBequestMat(Material master, string name, Texture2D tex, float specOpacity, float dirtOpacity, float hashOpacity)
        {
            var m = new Material(master)
            {
                name = name,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            if (m.HasProperty("_ColorTex")) m.SetTexture("_ColorTex", tex);
            if (m.HasProperty("_MainTex")) m.SetTexture("_MainTex", tex);
            if (m.HasProperty("_Color")) m.SetColor("_Color", Color.white);
            if (m.HasProperty("_SpecularOpacity")) m.SetFloat("_SpecularOpacity", specOpacity);
            if (m.HasProperty("_OpacityDirt")) m.SetFloat("_OpacityDirt", dirtOpacity);
            if (m.HasProperty("_OpacityHashes")) m.SetFloat("_OpacityHashes", hashOpacity);
            return m;
        }

        private static Material CreateSolidUnlitOrBequestMat(Material master, string name, Color color, bool unlit)
        {
            if (unlit)
            {
                var sh = Shader.Find("Unlit/Color") ?? Shader.Find("Sprites/Default");
                if (sh != null)
                {
                    var um = new Material(sh) { name = name, hideFlags = HideFlags.DontUnloadUnusedAsset };
                    if (um.HasProperty("_Color")) um.SetColor("_Color", color);
                    return um;
                }
            }

            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false) { hideFlags = HideFlags.DontUnloadUnusedAsset };
            var px = new Color[] { color, color, color, color };
            tex.SetPixels(px);
            tex.Apply(false, false);
            return CreateBequestMat(master, name, tex, specOpacity: 0.24f, dirtOpacity: 0.04f, hashOpacity: 0.04f);
        }

        private static Texture2D LoadEmbeddedPng(string resourceName) =>
            BluePrinceFramework.Assets.EmbeddedAssetLoader.LoadTexture(
                Assembly.GetExecutingAssembly(), resourceName, mipChain: true, FilterMode.Bilinear, TextureWrapMode.Clamp, anisoLevel: 4);
    }
}
