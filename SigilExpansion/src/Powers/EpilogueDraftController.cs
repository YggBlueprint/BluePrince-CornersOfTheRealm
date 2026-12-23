using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BluePrinceExpansion.World;
using BluePrinceFramework.Assets;
using BluePrinceRooms;
using HarmonyLib;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using Il2CppHutongGames.PlayMaker.Actions;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.Powers
{
    /// <summary>
    /// Handles the virtual "The Epilogue" floorplan card in The Baron's Commission ("CORNERS OF THE REALM"):
    /// - Selects 1 of 3 progress-dependent tile cards & ending cinematics:
    ///     Tier 1 (Baron's Commission only):                       epilogue_base.png      -> ending_base.mp4
    ///     Tier 2 (+ Cursed Effigy purified):                      epilogue_effigy.png    -> ending_effigy.mp4
    ///     Tier 3 (+ Cursed Effigy purified + Blue Marigold tent): epilogue_marigold.png  -> ending_marigold_noir.mp4
    /// - Intercepts clicking the stamped Draft Plan card cleanly (no real room spawned, zero Room Engines
    ///   save-order mutation), closes DRAFT UI, and plays an in-engine dead-end doorway reveal:
    ///     Door opens -> shallow dead end with the Spiral of Stars etched into the facing stone wall ->
    ///     brief eerie reveal hold -> door swings shut -> plays ending cinematic on /VIDEO CAM ->
    ///     plays vanilla Room 46 end credits (THE-TRUE-ENDING sought past the cutscene) ->
    ///     silently runs vanilla End-of-Day bookkeeping & ES3 save behind the black curtain -> Main Menu.
    /// </summary>
    public sealed class EpilogueDraftController : IExpansionModule
    {
        public string Name => "The Epilogue Draft & Ending Sequence";
        public int Priority => 42;

        private const string EpilogueAssetPrefix = "BluePrinceExpansion.EpilogueCards.";
        private const string EpiloguePropsPrefix = "BluePrinceExpansion.Props.";
        private const string CardBaseFile = "epilogue_base.png";
        private const string CardEffigyFile = "epilogue_effigy.png";
        private const string CardMarigoldFile = "epilogue_marigold.png";
        private const string SpiralWallFile = "epilogue_spiral_wall.png";
        private const string SpiralGlowFile = "epilogue_spiral_glow.png";
        private const string StoneWallFile = "epilogue_stone_wall.png";
        private const string StoneFloorFile = "epilogue_stone_floor.png";
        private const string StoneTrimFile = "epilogue_stone_trim.png";
        private const string ChamberMeshFile = "epilogue_chamber.obj";

        private const string VideoBase = "ending_base.mp4";
        private const string VideoEffigy = "ending_effigy.mp4";
        private const string VideoMarigold = "ending_marigold_noir.mp4";

        // Vanilla Room 46 credits baked into the tail of THE-TRUE-ENDING (8473 frames @ 24fps):
        //   t=186.75s: pitch-black frame right before the 187.0s musical downbeat & "BLUE PRINCE" title card
        //   t=338.00s: 18s past the DOGUBOMB logo as the orchestral tail fades below -50 dBFS
        private const string VanillaRoom46CreditsClip = "THE-TRUE-ENDING";
        private const double Room46CreditsStartSeconds = 186.75;
        private const double Room46CreditsEndSeconds = 338.0;

        private enum SequencePhase
        {
            Idle = 0,
            ClosingDraftUi = 1,
            OpeningDoor = 2,
            HoldingReveal = 3,
            ClosingDoor = 4,
            PostCloseBeat = 5,
            LockingKeyInsert = 6,
            LockingKeyTurn = 7,
            LockingKeyWithdraw = 8,
            PostLockBeat = 9,
            PlayingEndingVideo = 10,
            PlayingCreditsVideo = 11,
            SavingWaitForDayBookkeeping = 12,
            SavingWaitForDataArray = 13,
            SavingWaitForSceneUnload = 14
        }

        // Phase timings (seconds)
        private const float CloseDraftDuration = 0.28f;
        private const float DoorOpenMinSeconds = 0.65f;
        private const float DoorOpenSettleSeconds = 0.15f;
        private const float DoorOpenMaxSeconds = 3.50f;
        private const float RevealHoldDuration = 2.50f;
        private const float DoorCloseDuration = 1.15f;
        private const float PostCloseBeatDuration = 1.00f;   // 1 second pause after closing before locking
        private const float KeyInsertDuration = 0.90f;
        private const float KeyTurnDuration = 1.05f;
        private const float KeyWithdrawDuration = 0.65f;
        private const float PostLockBeatDuration = 0.55f;
        private const float SaveBookkeepingMaxWait = 1.50f;
        private const float SaveDataArrayMaxWait = 0.50f;
        private const float SaveSceneUnloadTimeout = 12.0f;

        // World-space keyhole-relative constants for the vanilla-inspired 3D door-locking key animation
        // Verified from sharedassets2 'Standard Key_A': shaft lies along local Y from tip=-0.1606m to bow=+0.0942m, bit along -X
        private const int KeyWorldLightLayer = 22;          // Layer 22 is included in FirstPersonCharacter cullingMask (0x0FFFFF57) and unused by room doors -> bright Bequest brass key with ZERO light spill onto the door!
        private const float KeyWorldScale = 1.55f;          // Stylized heroic Blue Prince key scale (~39cm) clearly legible from 0.9m..2.6m standing distances
        private const float KeyTipLocalY = -0.1606f;
        private const float KeyStageOutMeters = 0.22f;      // Straight-line alignment point right outside keyhole
        private const float KeySeatedInMeters = 0.115f;     // Entire bit + 3cm of shaft slide inside keyhole (occluded cleanly by door face!)
        private const float HandleToKeyholeDropMeters = 0.088f; // Exact vertical drop from Handle pivot to the upper circular bore of the keyhole escutcheon

        // Exact local coordinates of the 6 vanilla candles baked into epilogue_chamber.obj (Unity space: X right, Y up, Z depth)
        private static readonly (Vector3 Pos, float Scale)[] ChamberCandleFlames =
        {
            (new Vector3(-1.14f, 1.895f, 2.22f), 0.78f),
            (new Vector3( 1.16f, 2.005f, 2.28f), 0.82f),
            (new Vector3(-0.82f, 0.465f, 2.58f), 0.60f),
            (new Vector3(-0.68f, 0.358f, 2.66f), 0.48f),
            (new Vector3( 0.86f, 0.437f, 2.62f), 0.58f),
            (new Vector3( 0.72f, 0.337f, 2.55f), 0.46f),
        };

        // Exact 14 bedroom names checked by vanilla /UI OVERLAY CAM/PAUSE/CALL IT A DAY TEXT State 12
        private static readonly string[] VanillaBedroomNames =
        {
            "Bedroom", "Boudoir", "Guest Bedroom", "Nursery", "Servant's Quarters",
            "Master Bedroom", "Her Ladyship's Chamber", "Hovel", "Bunk Room",
            "Spare Bedroom", "Dormitory", "Aquarium", "Maid's Chamber", "Bomb Shelter"
        };

        private static EpilogueDraftController _instance;

        // Harmony interception target (O(1) pointer check on every Fsm.ProcessEvent)
        internal static IntPtr ArmedDraftPlanFsmPtr = IntPtr.Zero;
        private static bool _pickInterceptedPending;

        // Persistent GPU textures & uploaded 3D chamber mesh (created lazily once, HideFlags.DontUnloadUnusedAsset)
        private static Texture2D _texCardBase;
        private static Texture2D _texCardEffigy;
        private static Texture2D _texCardMarigold;
        private static Texture2D _texSpiralWall;
        private static Texture2D _texSpiralGlow;
        private static Texture2D _texStoneWall;
        private static Texture2D _texStoneFloor;
        private static Texture2D _texStoneTrim;
        private static Texture2D _texSoftGlowDot;
        private static UploadedMeshData _chamberMeshData;

        // Per-day private virtual engine (kept strictly OUTSIDE /__SYSTEM/The Room Engines!)
        private GameObject _virtualHolder;
        private GameObject _virtualEngine;

        // Armed draft slot metadata
        private int _armedSlot = -1;
        private int _armedTargetCol = -1;
        private int _armedTargetRank = -1;
        private int _armedCardinalSteps;
        private PlayMakerFSM _armedDraftUiFsm;
        private Camera _armedDraftCam;

        // Active cutscene runtime state
        private SequencePhase _phase = SequencePhase.Idle;
        private float _phaseElapsed;
        private float _alcoveAnimClock;
#if DEBUG
        private SequencePhase _debugHoldAtPhase = SequencePhase.Idle;
        private float _debugHoldAtElapsed = -1f;
#endif
        private int _activeTier = 1;
        private bool _skipEndOfDayForDebug;
        private bool _videoFinishedFlag;
        private bool _creditsFinishedFlag;
        private bool _playedCloseLatchSfx;
        private bool _playedKeyTurningSfx;
        private bool _playedDeadboltLockSfx;

        // Player & camera lock/restore state (ZERO camera movement/rotation/FOV shift!)
        private GameObject _playerGo;
        private FirstPersonController _fpc;
        private Camera _playerCam;
        private Camera _hudOverlayCam;
        private bool _hudOverlayWasEnabled;
        private Camera _hudLayer13Cam;
        private bool _hudLayer13WasEnabled;

        // Active door & temporary 3D Epilogue Sanctuary chamber
        private Transform _doorCodeTf;
        private Transform _doorLeafTf;
        private Transform _doorHandleTf;
        private Vector3 _keyholeWorldPos;
        private Vector3 _doorForwardIntoChamber = Vector3.forward;
        private bool _hasKeyholeWorldPos;
        private PlayMakerFSM _doorCodeFsm;
        private bool _doorCodeFsmWasEnabled;
        private PlayMakerFSM _doorLeafFsm;
        private bool _doorLeafFsmWasEnabled;
        private string _doorLeafInitialStateName;
        private Quaternion _doorLeafClosedLocalRot;
        private Quaternion _doorLeafOpenLocalRot;
        private Quaternion _doorHandleClosedLocalRot;
        private bool _hasDoorHandleClosedRot;
        private float _doorPrevOpenAngle;
        private float _doorSettledElapsed;
        private GameObject _alcoveRoot;
        private Material _spiralGlowMat;
        private Light _celestialKeyLight;
        private Light _spiralGlowLight;
        private Light _candleLightLeft;
        private Light _candleLightRight;
        private Light _candleLightDais;
        private readonly List<Transform> _flameBillboardTfs = new List<Transform>(8);

        // World-space keyhole-relative 3D key-locking rig (anchored to real door keyhole)
        private GameObject _keyRigRoot;
        private Transform _keySpinnerTf;
        private Light _keyLocalLight;
        private Vector3 _keyHandLocalPos;

        // Cached vanilla FSMs for silent End-of-Day save & direct Main Menu return (zero per-frame Find)
        private PlayMakerFSM _dayFsm;
        private PlayMakerFSM _eodDataFsm;
        private PlayMakerFSM _saveSystemFsm;
        private PlayMakerFSM _gpmFsm;
        private int _saveFramesInPhase;
        private bool _loggedQuitToMenu;

        // Cached reflection bindings to standalone BluePrinceCinematics.dll
        private static bool _cinematicsReflected;
        private static Type _videoPlayerType;
        private static Type _videoOptionsType;
        private static MethodInfo _playFileMethod;
        private static MethodInfo _playVanillaClipMethod;
        private static Type _curtainType;
        private static MethodInfo _curtainClearMethod;

        public static bool IsSequenceActive => _instance != null && _instance._phase != SequencePhase.Idle;

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
            try
            {
                // Patch ALL overloads of Fsm.ProcessEvent (IL2CPP uses 2-arg ProcessEvent(FsmEvent, FsmEventData))
                var methods = typeof(Fsm).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                var prefix = new HarmonyMethod(typeof(EpilogueDraftController), nameof(FsmProcessEventPrefix));
                int patchedCount = 0;
                for (int i = 0; i < methods.Length; i++)
                {
                    var m = methods[i];
                    if (!string.Equals(m.Name, nameof(Fsm.ProcessEvent), StringComparison.Ordinal)) continue;
                    var ps = m.GetParameters();
                    if (ps.Length >= 1 && ps[0].ParameterType == typeof(FsmEvent))
                    {
                        harmony.Patch(m, prefix: prefix);
                        patchedCount++;
                    }
                }
                ExpansionCore.DebugInfo($"[EpilogueDraftController] Patched {patchedCount} Fsm.ProcessEvent overload(s) for virtual Epilogue draft interception.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[EpilogueDraftController] Harmony patch failed: {ex}");
            }
        }

        public void OnNewDay(int dayNumber)
        {
            AbortAndCleanup(restorePlayer: false);
            DisarmPendingEpilogue();
            DestroyVirtualEngine();
        }

        public void OnUpdate()
        {
            if (GridManager.Instance == null)
            {
                if (_phase != SequencePhase.Idle)
                    AbortAndCleanup(restorePlayer: false);
                return;
            }

            if (_pickInterceptedPending)
            {
                _pickInterceptedPending = false;
                BeginEpilogueSequence(overrideTier: 0, skipEndOfDay: false);
                return;
            }

            if (_phase == SequencePhase.Idle)
                return;

            float dt = Time.unscaledDeltaTime;
            if (dt > 0.1f) dt = 0.1f;
#if DEBUG
            if (_debugHoldAtPhase != SequencePhase.Idle && _phase == _debugHoldAtPhase && _phaseElapsed >= _debugHoldAtElapsed)
            {
                // Hold cleanly at requested debug inspection frame (still tick ambient flame/mote flicker if in alcove)
                if (_phase == SequencePhase.HoldingReveal)
                    UpdateChamberLightingAndFlames(1.0f, dt);
                return;
            }
#endif
            _phaseElapsed += dt;

            try
            {
                switch (_phase)
                {
                    case SequencePhase.ClosingDraftUi:
                        TickClosingDraftUi();
                        break;
                    case SequencePhase.OpeningDoor:
                        TickOpeningDoor();
                        break;
                    case SequencePhase.HoldingReveal:
                        TickHoldingReveal();
                        break;
                    case SequencePhase.ClosingDoor:
                        TickClosingDoor();
                        break;
                    case SequencePhase.PostCloseBeat:
                        TickPostCloseBeat();
                        break;
                    case SequencePhase.LockingKeyInsert:
                        TickLockingKeyInsert();
                        break;
                    case SequencePhase.LockingKeyTurn:
                        TickLockingKeyTurn();
                        break;
                    case SequencePhase.LockingKeyWithdraw:
                        TickLockingKeyWithdraw();
                        break;
                    case SequencePhase.PostLockBeat:
                        TickPostLockBeat();
                        break;
                    case SequencePhase.PlayingEndingVideo:
                        TickPlayingEndingVideo();
                        break;
                    case SequencePhase.PlayingCreditsVideo:
                        TickPlayingCreditsVideo();
                        break;
                    case SequencePhase.SavingWaitForDayBookkeeping:
                        TickSavingWaitForDayBookkeeping();
                        break;
                    case SequencePhase.SavingWaitForDataArray:
                        TickSavingWaitForDataArray();
                        break;
                    case SequencePhase.SavingWaitForSceneUnload:
                        TickSavingWaitForSceneUnload();
                        break;
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[EpilogueDraftController] Sequence tick error in {_phase}: {ex}");
                AbortAndCleanup(restorePlayer: true);
            }
        }

        // ====================================================================
        // Progress Tier & Card Texture Resolution
        // ====================================================================

        /// <summary>
        /// Returns 1 (Baron's Commission only), 2 (+ Cursed Effigy purified),
        /// or 3 (+ Cursed Effigy purified + Blue Marigold Blue Tent unlocked).
        /// </summary>
        public static int GetCurrentEpilogueTier()
        {
#if RELEASE
            // ALPHA RELEASE EXCLUSION: Epilogues 2 & 3 (ending_effigy.mp4, ending_marigold_noir.mp4)
            // require purifying the Cursed Effigy in Orindian Ruins B2 and are excluded from the
            // Alpha Release package. Re-enable once Orindian Ruins B2 is ready.
            return 1;
#else
            bool effigyDestroyed = ExpansionSaveState.Current != null && ExpansionSaveState.Current.EffigyPurified;
            bool marigoldUnlocked = BlueMarigoldController.IsUnlocked;
            if (effigyDestroyed && marigoldUnlocked) return 3;
            if (effigyDestroyed) return 2;
            return 1;
#endif
        }

        public static string GetVideoFileForTier(int tier)
        {
            return tier switch
            {
                3 => VideoMarigold,
                2 => VideoEffigy,
                _ => VideoBase
            };
        }

        public static Texture2D GetCardTextureForTier(int tier)
        {
            switch (tier)
            {
                case 3:
                    if (_texCardMarigold == null)
                        _texCardMarigold = LoadEpilogueTex(CardMarigoldFile);
                    return _texCardMarigold ?? GetCardTextureForTier(2);
                case 2:
                    if (_texCardEffigy == null)
                        _texCardEffigy = LoadEpilogueTex(CardEffigyFile);
                    return _texCardEffigy ?? GetCardTextureForTier(1);
                default:
                    if (_texCardBase == null)
                        _texCardBase = LoadEpilogueTex(CardBaseFile);
                    return _texCardBase;
            }
        }

        public static Texture2D GetCurrentCardTexture() => GetCardTextureForTier(GetCurrentEpilogueTier());

        private static Texture2D GetSpiralWallTexture()
        {
            if (_texSpiralWall == null)
                _texSpiralWall = LoadEpilogueTex(SpiralWallFile, mipChain: true, wrapMode: TextureWrapMode.Clamp);
            return _texSpiralWall;
        }

        private static Texture2D GetSpiralGlowTexture()
        {
            if (_texSpiralGlow == null)
                _texSpiralGlow = LoadEpilogueTex(SpiralGlowFile, mipChain: false, wrapMode: TextureWrapMode.Clamp);
            return _texSpiralGlow;
        }

        private static Texture2D GetStoneWallTexture()
        {
            if (_texStoneWall == null)
                _texStoneWall = LoadEpilogueTex(StoneWallFile, mipChain: true, wrapMode: TextureWrapMode.Repeat);
            return _texStoneWall;
        }

        private static Texture2D GetStoneFloorTexture()
        {
            if (_texStoneFloor == null)
                _texStoneFloor = LoadEpilogueTex(StoneFloorFile, mipChain: true, wrapMode: TextureWrapMode.Clamp);
            return _texStoneFloor;
        }

        private static Texture2D GetStoneTrimTexture()
        {
            if (_texStoneTrim == null)
                _texStoneTrim = LoadEpilogueTex(StoneTrimFile, mipChain: true, wrapMode: TextureWrapMode.Repeat);
            return _texStoneTrim;
        }

        private static Texture2D GetSoftGlowDotTexture()
        {
            if (_texSoftGlowDot != null) return _texSoftGlowDot;
            const int dim = 64;
            var tex = new Texture2D(dim, dim, TextureFormat.RGBA32, false) // perf-ok: created once and cached statically
            {
                name = "CotR_EpilogueSoftGlowDot",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            var px = new Color32[dim * dim];
            float half = (dim - 1) * 0.5f;
            for (int y = 0; y < dim; y++)
            {
                float dy = (y - half) / half;
                for (int x = 0; x < dim; x++)
                {
                    float dx = (x - half) / half;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float a = Mathf.Clamp01(1f - r);
                    a = a * a * a;
                    px[y * dim + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            _texSoftGlowDot = tex;
            return _texSoftGlowDot;
        }

        private static UploadedMeshData GetChamberMeshData()
        {
            if (_chamberMeshData != null && _chamberMeshData.MainMesh != null)
                return _chamberMeshData;

            try
            {
                byte[] bytes = EmbeddedAssetLoader.ReadBytes(
                    typeof(EpilogueDraftController).Assembly,
                    EpiloguePropsPrefix + ChamberMeshFile);
                if (bytes == null || bytes.Length == 0)
                {
                    ExpansionCore.Log.Warning($"[EpilogueDraftController] Could not read '{ChamberMeshFile}' from pak/assets.");
                    return null;
                }

                var opt = new ObjParseOptions
                {
                    Name = "CotR_EpilogueChamber",
                    Axis = ObjAxisConvention.NegateZ,
                    UseFileUvs = true,
                    HullThickness = 0.0065f,
                    SkipOutlineGroup = static grp =>
                        string.Equals(grp, "stone_floor", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(grp, "stone_walls", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(grp, "spiral_plaque", StringComparison.OrdinalIgnoreCase)
                };

                var raw = MeshAssetService.ParseObjPureBcl(bytes, opt);
                if (raw == null) return null;

                _chamberMeshData = MeshAssetService.UploadToUnity("CotR_EpilogueChamber", raw, "CotR_");
                return _chamberMeshData;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[EpilogueDraftController] Chamber mesh load error: {ex.Message}");
                return null;
            }
        }

        private static Texture2D LoadEpilogueTex(
            string fileName,
            bool mipChain = false,
            TextureWrapMode wrapMode = TextureWrapMode.Clamp)
        {
            var tex = EmbeddedAssetLoader.LoadTexture(
                typeof(EpilogueDraftController).Assembly,
                EpilogueAssetPrefix + fileName,
                mipChain: mipChain,
                FilterMode.Bilinear,
                wrapMode: wrapMode);
            if (tex != null)
            {
                tex.hideFlags = HideFlags.DontUnloadUnusedAsset;
            }
            else
            {
                ExpansionCore.Log.Warning($"[EpilogueDraftController] Could not load epilogue texture '{fileName}' from pak/assets.");
            }
            return tex;
        }

        // ====================================================================
        // Door Eligibility (Keyhole Required; Security & Keyhole-Less Doors Excluded)
        // ====================================================================

        /// <summary>
        /// Returns true iff the door currently being drafted is a normal swinging door
        /// with a physical keyhole escutcheon (rejects Security Doors and keyhole-less
        /// doors such as Entrance Hall's East Door, Industrial Door, PumpRoom/Mecha Door,
        /// Door Fancy, Door Oval, and Antechamber Door Simple).
        /// </summary>
        public static bool IsCurrentDoorEligibleForEpilogue(int cardinalSteps = -1)
        {
            return TryEvaluateCurrentDoorEligibility(cardinalSteps, out _, out _, out _);
        }

        internal static bool TryEvaluateCurrentDoorEligibility(
            int cardinalSteps,
            out Transform doorCodeTf,
            out Transform doorLeafTf,
            out string rejectReason)
        {
            doorCodeTf = null;
            doorLeafTf = null;
            rejectReason = null;

            try
            {
                // 1. Check vanilla Global Manager flag set by Door Code State 51 ("Security - Send Freeze 2")
                var gmGo = GameBridge.FindSceneObject("Global Manager");
                var gmFsm = gmGo != null ? gmGo.GetComponent<PlayMakerFSM>() : null;
                if (gmFsm != null && gmFsm.FsmVariables != null)
                {
                    // Note vanilla typo "SecruityDraftingNow" in Door Code State 3 / State 51
                    var secNow = gmFsm.FsmVariables.FindFsmBool("SecruityDraftingNow")
                              ?? gmFsm.FsmVariables.FindFsmBool("SecurityDraftingNow");
                    if (secNow != null && secNow.Value)
                    {
                        rejectReason = "SecruityDraftingNow=true";
                        return false;
                    }
                }

                // 2. Resolve exact active Door Code (PLAN MANAGEMENT.CURRENT DOOR first, spatial fallback second)
                doorCodeTf = ResolveCurrentDraftDoorCode(cardinalSteps);
                if (doorCodeTf == null)
                {
                    rejectReason = "no active Door Code found";
                    return false;
                }

                // 3. Reject Security Doors on Door Code FSM state, bool, or active Security child
                var dcFsm = doorCodeTf.GetComponent<PlayMakerFSM>();
                if (dcFsm != null)
                {
                    var secBool = dcFsm.FsmVariables?.FindFsmBool("Security");
                    if (secBool != null && secBool.Value)
                    {
                        rejectReason = "Door Code Security=true";
                        return false;
                    }
                    string st = dcFsm.ActiveStateName ?? "";
                    if (st.IndexOf("Security", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        rejectReason = $"Door Code state='{st}'";
                        return false;
                    }
                }

                for (int i = 0; i < doorCodeTf.childCount; i++)
                {
                    var ch = doorCodeTf.GetChild(i);
                    if (ch == null || !ch.gameObject.activeInHierarchy) continue;
                    string cn = ch.name ?? "";
                    if (cn.IndexOf("Security", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        rejectReason = $"active security child '{cn}'";
                        return false;
                    }
                }

                // 4. Locate active swinging door leaf child with MeshFilter + Handle
                doorLeafTf = FindActiveDoorLeafChild(doorCodeTf);
                if (doorLeafTf == null)
                {
                    rejectReason = "no active swinging door leaf";
                    return false;
                }

                var mf = doorLeafTf.GetComponent<MeshFilter>();
                var mesh = mf != null ? mf.sharedMesh : null;
                if (mesh == null)
                {
                    rejectReason = $"leaf '{doorLeafTf.name}' has no sharedMesh";
                    return false;
                }

                if (!MeshHasPhysicalKeyhole(mesh))
                {
                    rejectReason = $"leaf mesh '{mesh.name}' (verts={mesh.vertexCount}) has no keyhole";
                    return false;
                }

                var handleTf = FindDoorHandleChild(doorLeafTf);
                if (handleTf == null)
                {
                    rejectReason = $"leaf '{doorLeafTf.name}' has no Handle child";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                rejectReason = $"exception: {ex.Message}";
                return false;
            }
        }

        private static bool MeshHasPhysicalKeyhole(Mesh mesh)
        {
            if (mesh == null) return false;
            string raw = mesh.name ?? "";
            int instIdx = raw.IndexOf(" Instance", StringComparison.OrdinalIgnoreCase);
            if (instIdx >= 0) raw = raw.Substring(0, instIdx);
            int cloneIdx = raw.IndexOf("(Clone)", StringComparison.OrdinalIgnoreCase);
            if (cloneIdx >= 0) raw = raw.Substring(0, cloneIdx);
            string nm = raw.Trim();
            if (nm.Length == 0) return false;

            // Verified against every door mesh in level2 & rooms_assets_all_*.bundle:
            // - Door Basic* (1212..1228v): rectangular escutcheon with keyhole
            // - Basic Door C (1598..1599v): oval keyhole below handle rose
            //   (NOTE: Entrance Hall E Door is ALSO named "Basic Door C" but has only 781 verts and NO keyhole!)
            // - Door Quads (693..709v): arched escutcheon with keyhole
            // - Door Y A (709v): round rose + sculpted keyhole
            // - Door Industrial* (314v): rectangular plate with keyhole
            //   (NOTE: distinct from "Industrial Door" 184v which has NO keyhole!)
            // Explicitly NOT in whitelist (verified zero keyhole):
            //   Basic Door C (781v), Industrial Door (184v), PumpRoom Door (1073v),
            //   Mecha Door (1079v), Door Fancy (3510v), Door Oval* (605/617v),
            //   Door Simple (485v), Security Door (2668v).
            if (nm.StartsWith("Door Basic", StringComparison.OrdinalIgnoreCase))
                return true;
            if (nm.Equals("Basic Door C", StringComparison.OrdinalIgnoreCase))
                return mesh.vertexCount >= 1000;
            if (nm.StartsWith("Door Quads", StringComparison.OrdinalIgnoreCase))
                return true;
            if (nm.StartsWith("Door Y A", StringComparison.OrdinalIgnoreCase))
                return true;
            if (nm.StartsWith("Door Industrial", StringComparison.OrdinalIgnoreCase))
                return true;

            return false;
        }

        private static Transform ResolveCurrentDraftDoorCode(int cardinalSteps)
        {
            // 1. Primary exact source: PLAN MANAGEMENT's CURRENT DOOR GameObject set when clicking any Manor door
            try
            {
                var sys = GameBridge.FindSceneObject("__SYSTEM");
                var pmTf = sys != null ? sys.transform.Find("THE DRAFT/PLAN MANAGEMENT") : null;
                var pmFsm = pmTf != null ? pmTf.GetComponent<PlayMakerFSM>() : null;
                var curDoorGo = pmFsm?.FsmVariables?.FindFsmGameObject("CURRENT DOOR")?.Value;
                if (curDoorGo != null && curDoorGo.activeInHierarchy)
                    return curDoorGo.transform;
            }
            catch { }

            // 2. Spatial fallback inside GridManager.LastRoom (used by debug previews or if CURRENT DOOR is unset)
            var playerGo = ExpansionSceneCache.GetPlayerObject();
            var playerCam = ExpansionSceneCache.GetPlayerCamera();
            Vector3 playerPos = playerGo != null ? playerGo.transform.position
                : (playerCam != null ? playerCam.transform.position : Vector3.zero);
            Vector3 forwardDir = cardinalSteps >= 0 ? CardinalToWorldDir(cardinalSteps) : Vector3.forward;
            if (cardinalSteps < 0 && playerCam != null)
            {
                Vector3 flatFwd = playerCam.transform.forward;
                flatFwd.y = 0f;
                if (flatFwd.sqrMagnitude > 0.001f)
                {
                    flatFwd.Normalize();
                    if (Mathf.Abs(flatFwd.z) >= Mathf.Abs(flatFwd.x))
                        forwardDir = flatFwd.z >= 0f ? Vector3.forward : Vector3.back;
                    else
                        forwardDir = flatFwd.x >= 0f ? Vector3.right : Vector3.left;
                }
            }

            var gm = GridManager.Instance;
            Transform curRoomTf = gm != null && gm.LastRoom != null ? gm.LastRoom.transform : null;
            if (curRoomTf == null) return null;

            Transform doorsRoot = FindDoorsRoot(curRoomTf);
            if (doorsRoot == null) return null;

            Transform bestDc = null;
            float bestScore = float.MaxValue;
            for (int i = 0; i < doorsRoot.childCount; i++)
            {
                var doorTf = doorsRoot.GetChild(i);
                if (doorTf == null || !doorTf.gameObject.activeInHierarchy) continue;
                var dcTf = doorTf.Find("Door Code");
                if (dcTf == null || !dcTf.gameObject.activeInHierarchy) continue;

                Vector3 toDoor = doorTf.position - playerPos;
                toDoor.y = 0f;
                float dist = toDoor.magnitude;
                if (dist > 6.5f) continue;

                float align = dist > 0.05f ? Vector3.Dot(toDoor / dist, forwardDir) : 1f;
                if (align < 0.25f) continue;

                float score = dist - align * 2.0f;
                if (score < bestScore)
                {
                    bestScore = score;
                    bestDc = dcTf;
                }
            }
            return bestDc;
        }

        private static Transform FindActiveDoorLeafChild(Transform doorCodeTf)
        {
            if (doorCodeTf == null) return null;
            Transform firstRendererChild = null;
            for (int i = 0; i < doorCodeTf.childCount; i++)
            {
                var ch = doorCodeTf.GetChild(i);
                if (ch == null || !ch.gameObject.activeInHierarchy) continue;
                string cn = ch.name ?? "";
                if (cn.IndexOf("OUT_", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (cn.IndexOf("Security", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (string.Equals(cn, "Dare Code", StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(cn, "DEAD END", StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(cn, "DeadEndFinder", StringComparison.OrdinalIgnoreCase)) continue;

                var mr = ch.GetComponent<MeshRenderer>();
                var mf = ch.GetComponent<MeshFilter>();
                if (mr == null || !mr.enabled || mf == null) continue;

                if (ch.GetComponent<PlayMakerFSM>() != null)
                    return ch;
                if (firstRendererChild == null)
                    firstRendererChild = ch;
            }
            return firstRendererChild;
        }

        // ====================================================================
        // Virtual Engine Creation & Baron's Commission Stamping
        // ====================================================================

        internal static bool TryStampEpilogue(
            int targetCol,
            int targetRank,
            int cardinalSteps,
            out int assignedSlot,
            out GameObject virtualEngine)
        {
            assignedSlot = 3;
            virtualEngine = null;
            if (_instance == null) return false;
            return _instance.TryStampEpilogueInternal(targetCol, targetRank, cardinalSteps, out assignedSlot, out virtualEngine);
        }

        internal static void DisarmPendingEpilogue()
        {
            ArmedDraftPlanFsmPtr = IntPtr.Zero;
            _pickInterceptedPending = false;
            if (_instance != null)
            {
                _instance._armedSlot = -1;
                _instance._armedDraftUiFsm = null;
                _instance._armedDraftCam = null;
            }
        }

        private bool TryStampEpilogueInternal(
            int targetCol,
            int targetRank,
            int cardinalSteps,
            out int assignedSlot,
            out GameObject virtualEngine)
        {
            assignedSlot = 3;
            virtualEngine = null;

            if (!TryEvaluateCurrentDoorEligibility(cardinalSteps, out _, out _, out string rejectReason))
            {
                ExpansionCore.DebugInfo($"[EpilogueDraftController] Rejecting 'THE EPILOGUE' stamp on ineligible door ({rejectReason}).");
                return false;
            }

            int tier = GetCurrentEpilogueTier();
            Texture2D cardTex = GetCardTextureForTier(tier);
            if (cardTex == null)
            {
                ExpansionCore.Log.Warning("[EpilogueDraftController] Card texture missing; cannot stamp The Epilogue.");
                return false;
            }

            if (!EnsureVirtualEngine(cardTex))
                return false;

            if (!FennAriesEvidenceFolder.TryStampEpilogueIntoDraftSlot(
                _virtualEngine,
                cardTex,
                out assignedSlot,
                out PlayMakerFSM planFsm,
                out PlayMakerFSM draftUiFsm,
                out Camera draftCam))
            {
                return false;
            }

            _armedSlot = assignedSlot;
            _armedTargetCol = targetCol;
            _armedTargetRank = targetRank;
            _armedCardinalSteps = cardinalSteps;
            _armedDraftUiFsm = draftUiFsm;
            _armedDraftCam = draftCam;
            _activeTier = tier;
            ArmedDraftPlanFsmPtr = planFsm != null && planFsm.Fsm != null ? planFsm.Fsm.Pointer : IntPtr.Zero;
            _pickInterceptedPending = false;
            virtualEngine = _virtualEngine;

            ExpansionCore.DebugInfo($"[EpilogueDraftController] Armed 'THE EPILOGUE' (tier={tier}) on Draft Slot {assignedSlot} at tile=({targetCol},{targetRank}) dir={cardinalSteps}.");
            return true;
        }

        private bool EnsureVirtualEngine(Texture2D cardTex)
        {
            if (_virtualEngine == null)
            {
                var engines = ExpansionSceneCache.GetRoomEngines();
                Transform corridor = engines != null ? engines.transform.Find("CORRIDOR") : null;
                if (corridor == null)
                {
                    ExpansionCore.Log.Warning("[EpilogueDraftController] Could not locate CORRIDOR engine template.");
                    return false;
                }

                // Keep strictly OUTSIDE /__SYSTEM/The Room Engines so Easy Save indices never shift!
                _virtualHolder = new GameObject("CotR_EpilogueVirtualHolder");
                _virtualHolder.SetActive(false);

                _virtualEngine = Object.Instantiate(corridor.gameObject, _virtualHolder.transform);
                _virtualEngine.name = "THE EPILOGUE";
            }

            var fsm = _virtualEngine.GetComponent<PlayMakerFSM>();
            if (fsm != null)
            {
                var v = fsm.FsmVariables;
                SetFsmString(v, "ROOM NAME", "THE EPILOGUE");
                SetFsmString(v, "HEADLINE", "Escape the Spiral of Stars");
                SetFsmString(v, "DESCRIPTION", "Escape the Spiral of Stars");
                SetFsmString(v, "TYPE", "Blueprint");
                SetFsmInt(v, "GEM COST", 0);
                SetFsmBool(v, "POOL REMOVAL", false);
                SetFsmTexture(v, "NORTH", cardTex);
                SetFsmTexture(v, "EAST", cardTex);
                SetFsmTexture(v, "SOUTH", cardTex);
                SetFsmTexture(v, "WEST", cardTex);
                SetFsmTexture(v, "NORTH_textless", cardTex);
                SetFsmTexture(v, "EAST_textless", cardTex);
                SetFsmTexture(v, "SOUTH_textless", cardTex);
                SetFsmTexture(v, "WEST_textless", cardTex);
            }
            return true;
        }

        private void DestroyVirtualEngine()
        {
            if (_virtualHolder != null)
            {
                Object.Destroy(_virtualHolder);
                _virtualHolder = null;
            }
            _virtualEngine = null;
        }

        // ====================================================================
        // Harmony Prefix: Intercepts Clicking "THE EPILOGUE" on DRAFT PLAN S
        // ====================================================================

        private static bool FsmProcessEventPrefix(Fsm __instance, FsmEvent fsmEvent)
        {
            // Fast O(1) guard — zero overhead during normal gameplay
            if (ArmedDraftPlanFsmPtr == IntPtr.Zero || __instance == null || __instance.Pointer != ArmedDraftPlanFsmPtr)
                return true;

            try
            {
                if (fsmEvent == null) return true;
                string evName = fsmEvent.Name;
                if (string.Equals(evName, "click", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(evName, "Gem Check", StringComparison.OrdinalIgnoreCase))
                {
                    ArmedDraftPlanFsmPtr = IntPtr.Zero;
                    _pickInterceptedPending = true;
                    ExpansionCore.DebugInfo($"[EpilogueDraftController] Intercepted '{evName}' on virtual THE EPILOGUE draft slot.");
                    return false;
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[EpilogueDraftController] FsmProcessEventPrefix note: {ex.Message}");
            }
            return true;
        }

        // ====================================================================
        // In-Engine Sequence: Close Draft -> Open Door -> Spiral Reveal -> Close Door -> Video -> End Day
        // ====================================================================

        private void BeginEpilogueSequence(int overrideTier, bool skipEndOfDay)
        {
            if (_phase != SequencePhase.Idle) return;

            _activeTier = overrideTier > 0 ? Math.Clamp(overrideTier, 1, 3) : GetCurrentEpilogueTier();
            _skipEndOfDayForDebug = skipEndOfDay;
            _videoFinishedFlag = false;
            _creditsFinishedFlag = false;
            _playedCloseLatchSfx = false;
            _playedKeyTurningSfx = false;
            _playedDeadboltLockSfx = false;
            _alcoveAnimClock = 0f;

            BaronCrestCommission.NotifyEpilogueDrafted();
            NativeBlueprintUi.HideAllDraftIcons();
            FennAriesEvidenceFolder.SetDraftPlanCollidersEnabled(true);

            // Dismiss DRAFT UI cleanly without spawning any room
            DismissDraftUiCleanly();

            // Resolve active player, camera, and HUD overlay (keep player camera position/rotation/FOV completely untouched!)
            _playerGo = ExpansionSceneCache.GetPlayerObject();
            _fpc = _playerGo != null ? _playerGo.GetComponent<FirstPersonController>() : null;
            _playerCam = ExpansionSceneCache.GetPlayerCamera();

            var uiCamGo = GameBridge.FindSceneObject("UI OVERLAY CAM");
            _hudOverlayCam = uiCamGo != null ? uiCamGo.GetComponent<Camera>() : null;
            if (_hudOverlayCam != null)
            {
                _hudOverlayWasEnabled = _hudOverlayCam.enabled;
                _hudOverlayCam.enabled = false;
            }

            var sysGo = GameBridge.FindSceneObject("__SYSTEM");
            var l13Tf = sysGo != null ? sysGo.transform.Find("HUD/UI OVERLAY CAM - on top Layer 13") : null;
            _hudLayer13Cam = l13Tf != null ? l13Tf.GetComponent<Camera>() : null;
            if (_hudLayer13Cam != null)
            {
                _hudLayer13WasEnabled = _hudLayer13Cam.enabled;
                _hudLayer13Cam.enabled = false;
            }

            if (_fpc != null) _fpc.enabled = false;
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
            SetGlobalNewCursor(0);

            if (_playerCam != null)
                _playerCam.enabled = true;

            // Locate the doorway right in front of the player & construct the 3D Epilogue Sanctuary behind it
            PrepareDoorAndSpiralAlcove();

            EnterPhase(SequencePhase.ClosingDraftUi);
            ExpansionCore.DebugInfo($"[EpilogueDraftController] Starting Epilogue sequence (tier={_activeTier}, video='{GetVideoFileForTier(_activeTier)}', door='{(_doorCodeTf != null ? _doorCodeTf.parent?.name : "none")}', leaf='{(_doorLeafTf != null ? _doorLeafTf.name : "none")}').");
        }

        private void DismissDraftUiCleanly()
        {
            try
            {
                // Send vanilla DRAFT UI's exact global close event ("loop back" -> Experiment Check 2 ->
                // State 3 -> Animate Out -> State 4 -> State 2 -> Listener) while keeping DRAFT UI active
                // so ActionPromptClearAction (clearing "[tab] Blueprint Map") & UIScreen.RegisterClosed run natively!
                PlayMakerFSM uiFsm = _armedDraftUiFsm;
                if (uiFsm == null)
                {
                    var sys = GameBridge.FindSceneObject("__SYSTEM");
                    var uiT = sys != null ? sys.transform.Find("THE DRAFT/anchor/DRAFT UI") : null;
                    uiFsm = uiT != null ? uiT.GetComponent<PlayMakerFSM>() : null;
                }
                uiFsm?.SendEvent("loop back");

                if (_armedDraftCam != null)
                    _armedDraftCam.enabled = false;

                var sysRoot = GameBridge.FindSceneObject("__SYSTEM");
                if (sysRoot != null)
                {
                    var draftT = sysRoot.transform.Find("THE DRAFT");
                    if (draftT != null)
                    {
                        var soundT = draftT.Find("anchor/DRAFT UI/DRAFTIN SOUND LOOP");
                        var audio = soundT != null ? soundT.GetComponent<AudioSource>() : null;
                        if (audio != null && audio.isPlaying) audio.Stop();

                        // Disable BOTH drafting cameras immediately so no cards or REDRAW labels linger
                        var camT = draftT.Find("DRAFT CAM") ?? draftT.Find("anchor/DRAFT CAM");
                        var cam = camT != null ? camT.GetComponent<Camera>() : null;
                        if (cam != null) cam.enabled = false;

                        var abilCamT = draftT.Find("DRAFT CAM_just abilities");
                        var abilCam = abilCamT != null ? abilCamT.GetComponent<Camera>() : null;
                        if (abilCam != null) abilCam.enabled = false;
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[EpilogueDraftController] DismissDraftUiCleanly note: {ex.Message}");
            }
        }

        private void PrepareDoorAndSpiralAlcove()
        {
            _doorCodeTf = null;
            _doorLeafTf = null;
            _doorHandleTf = null;
            _doorCodeFsm = null;
            _doorCodeFsmWasEnabled = false;
            _doorLeafFsm = null;
            _doorLeafFsmWasEnabled = false;
            _doorLeafInitialStateName = null;
            _hasDoorHandleClosedRot = false;
            _hasKeyholeWorldPos = false;
            _doorPrevOpenAngle = 0f;
            _doorSettledElapsed = 0f;

            Vector3 forwardDir = CardinalToWorldDir(_armedCardinalSteps);
            Vector3 playerPos = _playerGo != null ? _playerGo.transform.position : (_playerCam != null ? _playerCam.transform.position : Vector3.zero);
            if (_playerCam != null && _armedSlot < 0)
            {
                // Debug trigger without an armed draft: use player's facing cardinal direction
                Vector3 flatFwd = _playerCam.transform.forward;
                flatFwd.y = 0f;
                if (flatFwd.sqrMagnitude > 0.001f)
                {
                    flatFwd.Normalize();
                    if (Mathf.Abs(flatFwd.z) >= Mathf.Abs(flatFwd.x))
                        forwardDir = flatFwd.z >= 0f ? Vector3.forward : Vector3.back;
                    else
                        forwardDir = flatFwd.x >= 0f ? Vector3.right : Vector3.left;
                }
            }

            // Resolve the exact active Door Code (PLAN MANAGEMENT.CURRENT DOOR when drafted; spatial fallback for debug preview)
            Transform bestDoorCode = null;
            if (_armedSlot >= 0)
            {
                bestDoorCode = ResolveCurrentDraftDoorCode(_armedCardinalSteps);
            }
            else
            {
                // Debug preview without an armed draft: pick the closest door along the player's facing direction
                var gmDbg = GridManager.Instance;
                Transform curRoomDbg = gmDbg != null && gmDbg.LastRoom != null ? gmDbg.LastRoom.transform : null;
                Transform doorsDbg = FindDoorsRoot(curRoomDbg);
                if (doorsDbg != null)
                {
                    float bestScore = float.MaxValue;
                    for (int i = 0; i < doorsDbg.childCount; i++)
                    {
                        var doorTf = doorsDbg.GetChild(i);
                        if (doorTf == null || !doorTf.gameObject.activeInHierarchy) continue;
                        var dcTf = doorTf.Find("Door Code");
                        if (dcTf == null || !dcTf.gameObject.activeInHierarchy) continue;
                        Vector3 toDoor = doorTf.position - playerPos;
                        toDoor.y = 0f;
                        float dist = toDoor.magnitude;
                        if (dist > 6.5f) continue;
                        float align = dist > 0.05f ? Vector3.Dot(toDoor / dist, forwardDir) : 1f;
                        if (align < 0.25f) continue;
                        float score = dist - align * 2.0f;
                        if (score < bestScore)
                        {
                            bestScore = score;
                            bestDoorCode = dcTf;
                        }
                    }
                }
            }

            var gm = GridManager.Instance;
            Transform curRoomTf = gm != null && gm.LastRoom != null ? gm.LastRoom.transform : null;
            float floorY = curRoomTf != null ? curRoomTf.position.y : (playerPos.y - 0.9f);
            Vector3 thresholdPos;

            if (bestDoorCode != null)
            {
                _doorCodeTf = bestDoorCode;
                _doorCodeFsm = _doorCodeTf.GetComponent<PlayMakerFSM>();
                if (_doorCodeFsm != null)
                {
                    // Freeze Door Code so it never runs Unfreeze / DRAFT UI transitions during our sequence;
                    // the base game's opening animation runs directly on the child door leaf's PlayMakerFSM!
                    _doorCodeFsmWasEnabled = _doorCodeFsm.enabled;
                    _doorCodeFsm.enabled = false;
                }

                _doorLeafTf = FindActiveDoorLeafChild(_doorCodeTf);
                if (_doorLeafTf != null)
                {
                    _doorLeafClosedLocalRot = _doorLeafTf.localRotation;
                    _doorLeafOpenLocalRot = _doorLeafClosedLocalRot;
                    _doorLeafFsm = _doorLeafTf.GetComponent<PlayMakerFSM>();
                    if (_doorLeafFsm != null)
                    {
                        _doorLeafFsmWasEnabled = _doorLeafFsm.enabled;
                        _doorLeafInitialStateName = _doorLeafFsm.ActiveStateName;
                    }
                    _doorHandleTf = FindDoorHandleChild(_doorLeafTf);
                    if (_doorHandleTf != null)
                    {
                        _doorHandleClosedLocalRot = _doorHandleTf.localRotation;
                        _hasDoorHandleClosedRot = true;
                    }
                }

                // Compute exact doorway plane center from the door leaf's MeshRenderer bounds (accurate even when
                // the parent frame or Door Code pivot is offset from the door opening, such as Entrance Hall W Door!)
                Renderer leafMr = _doorLeafTf != null ? _doorLeafTf.GetComponent<MeshRenderer>() : null;
                if (leafMr != null)
                {
                    Vector3 bc = leafMr.bounds.center;
                    thresholdPos = new Vector3(bc.x, floorY, bc.z);
                }
                else
                {
                    Transform frameTf = _doorCodeTf.parent ?? _doorCodeTf;
                    thresholdPos = new Vector3(frameTf.position.x, floorY, frameTf.position.z);
                }

                // Re-refine forwardDir strictly perpendicular to the doorway plane (outward from current room center!)
                if (curRoomTf != null)
                {
                    Vector3 fromCenter = thresholdPos - new Vector3(curRoomTf.position.x, floorY, curRoomTf.position.z);
                    if (Mathf.Abs(fromCenter.z) >= Mathf.Abs(fromCenter.x))
                        forwardDir = fromCenter.z >= 0f ? Vector3.forward : Vector3.back;
                    else
                        forwardDir = fromCenter.x >= 0f ? Vector3.right : Vector3.left;
                }

                // Resolve the EXACT 3D world position of the door's physical keyhole escutcheon on the player-facing side
                _keyholeWorldPos = ResolveExactDoorKeyholeWorldPos(_doorLeafTf ?? _doorCodeTf, thresholdPos, floorY, forwardDir);
                _hasKeyholeWorldPos = true;
            }
            else
            {
                thresholdPos = new Vector3(playerPos.x, floorY, playerPos.z) + forwardDir * 2.2f;
                _keyholeWorldPos = thresholdPos + Vector3.up * 1.06f;
                _hasKeyholeWorldPos = true;
            }

            _doorForwardIntoChamber = forwardDir;

            // Build the 3D vaulted dark-stone Epilogue Sanctuary flush behind the closed door leaf (+0.14m past door midplane)
            BuildDeadEndSpiralAlcove(thresholdPos + forwardDir * 0.14f, forwardDir);
        }

        private static Vector3 ResolveExactDoorKeyholeWorldPos(
            Transform doorPivotTf,
            Vector3 thresholdPos,
            float floorY,
            Vector3 forwardIntoChamber)
        {
            Vector3 outwardToPlayer = -forwardIntoChamber;

            // Locate the door leaf's main MeshRenderer (for door midplane & thickness reference)
            Renderer leafMr = doorPivotTf != null ? doorPivotTf.GetComponent<MeshRenderer>() : null;
            Transform handleTf = FindDoorHandleChild(doorPivotTf);
            if (leafMr == null && doorPivotTf != null)
            {
                for (int i = 0; i < doorPivotTf.childCount; i++)
                {
                    var ch = doorPivotTf.GetChild(i);
                    if (ch == null || !ch.gameObject.activeInHierarchy) continue;
                    var mr = ch.GetComponent<MeshRenderer>();
                    if (mr != null && (ch.name ?? "").IndexOf("OUT_", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        leafMr = mr;
                        break;
                    }
                }
            }
            if (leafMr == null && doorPivotTf != null)
                leafMr = doorPivotTf.GetComponentInChildren<MeshRenderer>(true);

            Vector3 leafCenter = leafMr != null ? leafMr.bounds.center : (thresholdPos + Vector3.up * 1.25f);

            if (handleTf != null)
            {
                // Exact vanilla geometry: keyhole escutcheon sits 0.112m directly below Handle pivot on the player-facing door face
                float yScale = Mathf.Clamp(Mathf.Abs(handleTf.lossyScale.y), 0.7f, 1.3f);
                Vector3 keyholePos = handleTf.position - Vector3.up * (HandleToKeyholeDropMeters * yScale);

                // Ensure keyhole sits on the player-facing side of the door leaf (mirror across door midplane if handle pivot is on far side)
                float sideDist = Vector3.Dot(keyholePos - leafCenter, outwardToPlayer);
                if (sideDist < 0f)
                    keyholePos += outwardToPlayer * (-2f * sideDist);

                ExpansionCore.DebugInfo($"[EpilogueDraftController] Anchored keyhole from '{handleTf.name}' -> world=({keyholePos.x:0.000}, {keyholePos.y:0.000}, {keyholePos.z:0.000}).");
                return keyholePos;
            }

            // Fallback for any custom/non-standard door without a Handle child
            Vector3 hingeFlat = new Vector3(doorPivotTf.position.x, floorY, doorPivotTf.position.z);
            Vector3 centerFlat = new Vector3(leafCenter.x, floorY, leafCenter.z);
            Vector3 toLatch = centerFlat - hingeFlat;
            float halfThick = leafMr != null
                ? Mathf.Abs(Vector3.Dot(leafMr.bounds.extents, outwardToPlayer))
                : 0.05f;
            if (toLatch.sqrMagnitude > 0.01f)
                return hingeFlat + toLatch * 1.72f + Vector3.up * 1.06f + outwardToPlayer * Mathf.Clamp(halfThick, 0.03f, 0.09f);

            return thresholdPos + Vector3.up * 1.06f + outwardToPlayer * 0.05f;
        }

        private static Transform FindDoorHandleChild(Transform doorPivotTf)
        {
            if (doorPivotTf == null) return null;
            for (int i = 0; i < doorPivotTf.childCount; i++)
            {
                var c1 = doorPivotTf.GetChild(i);
                if (c1 == null) continue;
                string n1 = c1.name ?? "";
                if (n1.IndexOf("Handle", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    n1.IndexOf("OUT_", StringComparison.OrdinalIgnoreCase) < 0)
                    return c1;

                for (int j = 0; j < c1.childCount; j++)
                {
                    var c2 = c1.GetChild(j);
                    if (c2 == null) continue;
                    string n2 = c2.name ?? "";
                    if (n2.IndexOf("Handle", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        n2.IndexOf("OUT_", StringComparison.OrdinalIgnoreCase) < 0)
                        return c2;
                }
            }
            return null;
        }

        private static Transform FindDoorsRoot(Transform roomTf)
        {
            if (roomTf == null) return null;
            Transform exact = roomTf.Find("_GAMEPLAY/_DOORS") ?? roomTf.Find("_GAMEPLAY /_DOORS");
            if (exact != null) return exact;
            int cc = roomTf.childCount;
            for (int i = 0; i < cc; i++)
            {
                var ch = roomTf.GetChild(i);
                if (ch == null) continue;
                string nm = ch.name ?? "";
                if (nm.IndexOf("_DOORS", StringComparison.OrdinalIgnoreCase) >= 0) return ch;
                if (nm.IndexOf("GAMEPLAY", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    var d = ch.Find("_DOORS") ?? ch.Find("DOORS");
                    if (d != null) return d;
                }
            }
            return null;
        }

        private void BuildDeadEndSpiralAlcove(Vector3 entryFloorCenter, Vector3 forwardDir)
        {
            DestroyAlcove();

            _alcoveRoot = new GameObject("CotR_EpilogueDeadEndAlcove");
            _alcoveRoot.transform.position = entryFloorCenter;
            _alcoveRoot.transform.rotation = Quaternion.LookRotation(forwardDir, Vector3.up);

            int lightLayer = LayerMask.NameToLayer("Light Layer 1");
            if (lightLayer < 0) lightLayer = 0;
            int noLightLayer = LayerMask.NameToLayer("NO LIGHT");
            if (noLightLayer < 0) noLightLayer = lightLayer;
            int chamberLightMask = (1 << lightLayer) | 1;

            // 1. Mount the bespoke 3D Epilogue Sanctuary chamber (stone shell, pilasters, coffered ribs,
            //    stepped dais, recessed Spiral shrine, and vanilla Ornate Standing Candles + dais candles)
            var meshData = GetChamberMeshData();
            if (meshData != null && meshData.MainMesh != null)
            {
                var shellGo = new GameObject("CotR_EpilogueChamberMesh");
                shellGo.layer = lightLayer;
                shellGo.transform.SetParent(_alcoveRoot.transform, false);

                var mf = shellGo.AddComponent<MeshFilter>();
                mf.sharedMesh = meshData.MainMesh;

                var mr = shellGo.AddComponent<MeshRenderer>();
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = true;

                int subCount = meshData.Groups != null ? meshData.Groups.Count : 1;
                var mats = new Material[subCount];
                for (int i = 0; i < subCount; i++)
                {
                    string grp = meshData.Groups != null && i < meshData.Groups.Count ? meshData.Groups[i] : "";
                    mats[i] = CreateChamberMaterialForGroup(grp);
                }
                mr.sharedMaterials = mats;

                // Paired smooth inverted-hull black ink outlines on carved stone trim, ironwork & candles
                if (meshData.HullMesh != null)
                {
                    var outlineMat = BequestMaterialLibrary.GetOutlineMaterial();
                    if (outlineMat != null)
                    {
                        var outGo = new GameObject("CotR_EpilogueChamber_OUT");
                        outGo.layer = noLightLayer;
                        outGo.transform.SetParent(_alcoveRoot.transform, false);
                        var omf = outGo.AddComponent<MeshFilter>();
                        omf.sharedMesh = meshData.HullMesh;
                        var omr = outGo.AddComponent<MeshRenderer>();
                        omr.sharedMaterial = outlineMat;
                        omr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                        omr.receiveShadows = false;
                    }
                }
            }
            else
            {
                // Safe fallback if OBJ asset is somehow unavailable
                BuildFallbackSpiralBox(lightLayer);
            }

            // 2. Wafer-thin luminous Spiral of Stars gleam overlay (aligned pixel-for-pixel with spiral_plaque at Z=2.995m,
            //    offset 8mm forward to Z=2.987m so the stone receives Bequest cel-lighting while the etched stars glow softly!)
            _spiralGlowMat = CreateSpiralGlowOverlayMaterial();
            if (_spiralGlowMat != null)
            {
                var glowQuad = GameObject.CreatePrimitive(PrimitiveType.Quad);
                glowQuad.name = "CotR_SpiralStarlightOverlay";
                glowQuad.layer = noLightLayer;
                glowQuad.transform.SetParent(_alcoveRoot.transform, false);
                glowQuad.transform.localPosition = new Vector3(0f, 1.55f, 2.987f);
                glowQuad.transform.localRotation = Quaternion.identity; // Faces -Z toward doorway
                glowQuad.transform.localScale = new Vector3(2.36f, 2.36f, 1f);
                StripColliderAndAssignMat(glowQuad, _spiralGlowMat);
            }

            // 3. Living flickering flames on all 6 vanilla candle wicks (cloned vanilla Candle Flame PS + soft glowing core)
            BuildChamberCandleFlames(noLightLayer);

            // 4. Subtle slow-drifting celestial starlight dust motes floating inside the chamber
            BuildChamberDustMotes(noLightLayer);

            // 5. Calibrated Blue Prince multi-point lighting (soft celestial twilight overhead + rich warm candles, zero hotspots)
            var keyGo = new GameObject("CotR_EpilogueCelestialKeyLight");
            keyGo.transform.SetParent(_alcoveRoot.transform, false);
            keyGo.transform.localPosition = new Vector3(0f, 2.74f, 1.45f);
            keyGo.transform.localRotation = Quaternion.LookRotation(new Vector3(0f, 1.24f, 2.99f) - keyGo.transform.localPosition, Vector3.up);
            _celestialKeyLight = keyGo.AddComponent<Light>();
            _celestialKeyLight.type = LightType.Spot;
            _celestialKeyLight.color = new Color(0.46f, 0.66f, 0.94f, 1.0f);
            _celestialKeyLight.spotAngle = 104f;
            _celestialKeyLight.range = 6.8f;
            _celestialKeyLight.intensity = 0.0f;
            _celestialKeyLight.cullingMask = chamberLightMask;
            _celestialKeyLight.shadows = LightShadows.None;

            var spiralLightGo = new GameObject("CotR_EpilogueSpiralStarlight");
            spiralLightGo.transform.SetParent(_alcoveRoot.transform, false);
            spiralLightGo.transform.localPosition = new Vector3(0f, 1.55f, 1.85f);
            _spiralGlowLight = spiralLightGo.AddComponent<Light>();
            _spiralGlowLight.type = LightType.Point;
            _spiralGlowLight.color = new Color(0.56f, 0.76f, 0.98f, 1.0f);
            _spiralGlowLight.range = 5.5f;
            _spiralGlowLight.intensity = 0.0f;
            _spiralGlowLight.cullingMask = chamberLightMask;
            _spiralGlowLight.shadows = LightShadows.None;

            _candleLightLeft = CreateChamberPointLight("CotR_CandleLightL", new Vector3(-1.10f, 1.98f, 2.16f), new Color(1.0f, 0.78f, 0.46f, 1.0f), 3.8f, chamberLightMask);
            _candleLightRight = CreateChamberPointLight("CotR_CandleLightR", new Vector3(1.12f, 2.08f, 2.22f), new Color(1.0f, 0.78f, 0.46f, 1.0f), 3.8f, chamberLightMask);
            _candleLightDais = CreateChamberPointLight("CotR_CandleLightDais", new Vector3(0f, 0.54f, 2.46f), new Color(1.0f, 0.75f, 0.44f, 1.0f), 3.6f, chamberLightMask);
        }

        private Light CreateChamberPointLight(string name, Vector3 localPos, Color col, float range, int cullingMask)
        {
            var go = new GameObject(name);
            go.transform.SetParent(_alcoveRoot.transform, false);
            go.transform.localPosition = localPos;
            var l = go.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = col;
            l.range = range;
            l.intensity = 0.0f;
            l.cullingMask = cullingMask;
            l.shadows = LightShadows.None;
            return l;
        }

        private static Material CreateChamberMaterialForGroup(string groupName)
        {
            string key = (groupName ?? "").ToLowerInvariant();
            Texture2D tex = null;
            Color tint = new Color(0.86f, 0.88f, 0.92f, 1.0f);
            float spec = 0.0f;

            if (key.Contains("spiral"))
            {
                tex = GetSpiralWallTexture();
                tint = new Color(0.92f, 0.94f, 0.98f, 1.0f);
                spec = 0.0f;
            }
            else if (key.Contains("floor"))
            {
                tex = GetStoneFloorTexture();
                tint = new Color(0.84f, 0.86f, 0.90f, 1.0f);
                spec = 0.0f;
            }
            else if (key.Contains("trim"))
            {
                tex = GetStoneTrimTexture();
                tint = new Color(0.88f, 0.90f, 0.94f, 1.0f);
                spec = 0.004f;
            }
            else if (key.Contains("iron"))
            {
                tint = new Color(0.16f, 0.17f, 0.19f, 1.0f);
                spec = 0.025f;
            }
            else if (key.Contains("wax") || key.Contains("candle"))
            {
                tint = new Color(0.82f, 0.78f, 0.69f, 1.0f);
                spec = 0.005f;
            }
            else
            {
                tex = GetStoneWallTexture();
                tint = new Color(0.82f, 0.84f, 0.88f, 1.0f);
                spec = 0.0f;
            }

            var mat = BequestMaterialLibrary.CreateBequestMaterial(
                $"CotR_Epilogue_{groupName}",
                tint,
                tex,
                specularOpacity: spec,
                namePrefix: "CotR_");

            // Enforce ground-truth Blue Prince dark-stone matte calibration (zero Hatches_Atlas bleed, neutral charcoal ramp)
            if (mat.HasProperty("_OpacityHashes")) mat.SetFloat("_OpacityHashes", 0.0f);
            if (mat.HasProperty("_RampOffset")) mat.SetFloat("_RampOffset", 0.0f);
            if (mat.HasProperty("_RampColor1")) mat.SetColor("_RampColor1", new Color(0.11f, 0.12f, 0.14f, 1.0f));
            if (mat.HasProperty("_OpacityDirt")) mat.SetFloat("_OpacityDirt", 0.0f);
            return mat;
        }

        private static Material CreateSpiralGlowOverlayMaterial()
        {
            var tex = GetSpiralGlowTexture();
            if (tex == null) return null;
            var shader = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Transparent");
            if (shader == null) return null;
            var mat = new Material(shader)
            {
                name = "CotR_EpilogueSpiralGlowMat",
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            mat.mainTexture = tex;
            if (mat.HasProperty("_Color"))
                mat.SetColor("_Color", new Color(0.85f, 0.93f, 1.0f, 0.0f));
            return mat;
        }

        private void BuildChamberCandleFlames(int layer)
        {
            _flameBillboardTfs.Clear();

            // Locate vanilla Candle Flame ParticleSystem template in O(depth) under /UNDERGROUND or /TERRAIN (zero global scan!)
            GameObject vanillaFlameTpl = null;
            try
            {
                var ug = ExpansionSceneCache.GetUndergroundRoot();
                Transform fTf = ug != null
                    ? ug.transform.Find("Candle Room/_CULLABLE - candle room/_GAMEPLAY/STEPS/Candle Step (2)/Ornate Standing Candle 1/Candle Trigger/Candle Flame (1)")
                    : null;
                if (fTf == null)
                {
                    var ter = ExpansionSceneCache.GetTerrainRoot();
                    fTf = ter != null
                        ? ter.transform.Find("SOUTH SECTOR/_CLIFF AREA/_CLIFF TO CULL/DRIVE TUNNEL/BAKE LAYERS/L16  cast recieve/DRIVE TUNNEL 3/ROOM 5/Ornate Standing Candle_1/Candle Trigger/Candle Flame (1)")
                        : null;
                }
                if (fTf != null)
                {
                    var psr = fTf.GetComponent<ParticleSystemRenderer>();
                    if (psr != null && psr.sharedMaterial != null)
                        vanillaFlameTpl = fTf.gameObject;
                }
            }
            catch { }

            var glowDot = GetSoftGlowDotTexture();
            var flameShader = Shader.Find("Sprites/Default");
            Material coreMat = null;
            Material haloMat = null;
            if (flameShader != null && glowDot != null)
            {
                coreMat = new Material(flameShader) { name = "CotR_EpilogueFlameCore", hideFlags = HideFlags.DontUnloadUnusedAsset };
                coreMat.mainTexture = glowDot;
                if (coreMat.HasProperty("_Color")) coreMat.SetColor("_Color", new Color(1.0f, 0.95f, 0.72f, 0.95f));

                haloMat = new Material(flameShader) { name = "CotR_EpilogueFlameHalo", hideFlags = HideFlags.DontUnloadUnusedAsset };
                haloMat.mainTexture = glowDot;
                if (haloMat.HasProperty("_Color")) haloMat.SetColor("_Color", new Color(1.0f, 0.66f, 0.24f, 0.48f));
            }

            for (int i = 0; i < ChamberCandleFlames.Length; i++)
            {
                var (pos, scale) = ChamberCandleFlames[i];
                var flameRoot = new GameObject($"CotR_EpilogueFlame_{i}");
                flameRoot.transform.SetParent(_alcoveRoot.transform, false);
                flameRoot.transform.localPosition = pos;
                _flameBillboardTfs.Add(flameRoot.transform);

                if (vanillaFlameTpl != null)
                {
                    try
                    {
                        var clone = Object.Instantiate(vanillaFlameTpl, flameRoot.transform, false);
                        clone.name = "VanillaCandleFlame";
                        clone.transform.localPosition = Vector3.zero;
                        clone.transform.localRotation = Quaternion.identity;
                        clone.transform.localScale = Vector3.one * (scale * 0.85f);
                        StripScriptsAndColliders(clone);
                        clone.SetActive(true);
                        var ps = clone.GetComponent<ParticleSystem>();
                        if (ps != null) ps.Play(true);
                    }
                    catch { }
                }

                // Always add a soft warm teardrop glow core facing the doorway so flames read warmly from any angle
                if (coreMat != null && haloMat != null)
                {
                    var halo = GameObject.CreatePrimitive(PrimitiveType.Quad);
                    halo.name = "FlameHalo";
                    halo.layer = layer;
                    halo.transform.SetParent(flameRoot.transform, false);
                    halo.transform.localPosition = new Vector3(0f, 0.028f * scale, -0.004f);
                    halo.transform.localRotation = Quaternion.identity;
                    halo.transform.localScale = new Vector3(0.16f * scale, 0.24f * scale, 1f);
                    StripColliderAndAssignMat(halo, haloMat);

                    var core = GameObject.CreatePrimitive(PrimitiveType.Quad);
                    core.name = "FlameCore";
                    core.layer = layer;
                    core.transform.SetParent(flameRoot.transform, false);
                    core.transform.localPosition = new Vector3(0f, 0.022f * scale, -0.006f);
                    core.transform.localRotation = Quaternion.identity;
                    core.transform.localScale = new Vector3(0.055f * scale, 0.115f * scale, 1f);
                    StripColliderAndAssignMat(core, coreMat);
                }
            }
        }

        private void BuildChamberDustMotes(int layer)
        {
            try
            {
                var moteGo = new GameObject("CotR_EpilogueStarlightMotes");
                moteGo.layer = layer;
                moteGo.transform.SetParent(_alcoveRoot.transform, false);
                moteGo.transform.localPosition = new Vector3(0f, 1.55f, 1.90f);

                var ps = moteGo.AddComponent<ParticleSystem>();
                var main = ps.main;
                main.loop = true;
                main.playOnAwake = false;
                main.startLifetime = CurveRange(main.startLifetime, 3.5f, 6.0f);
                main.startSpeed = CurveRange(main.startSpeed, 0.03f, 0.09f);
                main.startSize = CurveRange(main.startSize, 0.016f, 0.034f);
                main.startColor = GradRange(
                    main.startColor,
                    new Color(0.76f, 0.88f, 1.0f, 0.55f),
                    new Color(1.0f, 0.94f, 0.80f, 0.45f));
                main.maxParticles = 36;
                main.simulationSpace = ParticleSystemSimulationSpace.Local;
                main.gravityModifier = CurveConst(main.gravityModifier, -0.008f);

                var emission = ps.emission;
                emission.rateOverTime = CurveConst(emission.rateOverTime, 7.5f);

                var shape = ps.shape;
                shape.enabled = true;
                shape.shapeType = ParticleSystemShapeType.Box;
                shape.scale = new Vector3(2.3f, 2.2f, 1.9f);

                var colOverLife = ps.colorOverLifetime;
                colOverLife.enabled = true;
                var grad = new Gradient();
                grad.SetKeys(
                    new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                    new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(0.85f, 0.25f), new GradientAlphaKey(0.85f, 0.75f), new GradientAlphaKey(0f, 1f) });
                colOverLife.color = new ParticleSystem.MinMaxGradient(grad);

                var psr = moteGo.GetComponent<ParticleSystemRenderer>();
                if (psr != null)
                {
                    var shader = Shader.Find("Sprites/Default");
                    if (shader != null)
                    {
                        var mat = new Material(shader) { name = "CotR_EpilogueMoteMat", hideFlags = HideFlags.DontUnloadUnusedAsset };
                        mat.mainTexture = GetSoftGlowDotTexture();
                        psr.sharedMaterial = mat;
                    }
                    psr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    psr.receiveShadows = false;
                }

                // Pre-warm so starlight dust motes are already drifting gently the instant the door swings open
                ps.Simulate(3.0f, true, true);
                ps.Play(true);
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[EpilogueDraftController] Dust motes init note: {ex.Message}");
            }
        }

        private static ParticleSystem.MinMaxCurve CurveConst(ParticleSystem.MinMaxCurve c, float val)
        {
            c.mode = ParticleSystemCurveMode.Constant;
            c.constant = val;
            return c;
        }

        private static ParticleSystem.MinMaxCurve CurveRange(ParticleSystem.MinMaxCurve c, float min, float max)
        {
            c.mode = ParticleSystemCurveMode.TwoConstants;
            c.constantMin = min;
            c.constantMax = max;
            return c;
        }

        private static ParticleSystem.MinMaxGradient GradRange(ParticleSystem.MinMaxGradient g, Color min, Color max)
        {
            g.mode = ParticleSystemGradientMode.TwoColors;
            g.colorMin = min;
            g.colorMax = max;
            return g;
        }

        private void BuildFallbackSpiralBox(int layer)
        {
            var wallMat = CreateChamberMaterialForGroup("stone_walls");
            var spiralMat = CreateChamberMaterialForGroup("spiral_plaque");
            var backWall = GameObject.CreatePrimitive(PrimitiveType.Quad);
            backWall.name = "CotR_SpiralBackWallFallback";
            backWall.layer = layer;
            backWall.transform.SetParent(_alcoveRoot.transform, false);
            backWall.transform.localPosition = new Vector3(0f, 1.55f, 3.00f);
            backWall.transform.localScale = new Vector3(2.40f, 2.40f, 1f);
            StripColliderAndAssignMat(backWall, spiralMat);

            var seal = GameObject.CreatePrimitive(PrimitiveType.Quad);
            seal.name = "CotR_SpiralSealFallback";
            seal.layer = layer;
            seal.transform.SetParent(_alcoveRoot.transform, false);
            seal.transform.localPosition = new Vector3(0f, 1.65f, 3.05f);
            seal.transform.localScale = new Vector3(4.2f, 4.2f, 1f);
            StripColliderAndAssignMat(seal, wallMat);
        }

        private void UpdateChamberLightingAndFlames(float revealFactor, float dt)
        {
            _alcoveAnimClock += dt;
            float t = _alcoveAnimClock;
            float breath = 0.90f + 0.10f * Mathf.Sin(t * 2.6f);
            float flickerL = 0.90f + 0.06f * Mathf.Sin(t * 7.3f) + 0.04f * Mathf.Sin(t * 14.9f);
            float flickerR = 0.90f + 0.06f * Mathf.Sin(t * 6.7f + 1.4f) + 0.04f * Mathf.Sin(t * 13.7f + 0.6f);
            float flickerD = 0.92f + 0.05f * Mathf.Sin(t * 8.1f + 2.2f) + 0.03f * Mathf.Sin(t * 16.3f);

            if (_celestialKeyLight != null)
                _celestialKeyLight.intensity = revealFactor * 1.35f;
            if (_spiralGlowLight != null)
                _spiralGlowLight.intensity = revealFactor * (0.58f * breath);
            if (_candleLightLeft != null)
                _candleLightLeft.intensity = revealFactor * (1.25f * flickerL);
            if (_candleLightRight != null)
                _candleLightRight.intensity = revealFactor * (1.25f * flickerR);
            if (_candleLightDais != null)
                _candleLightDais.intensity = revealFactor * (0.95f * flickerD);

            if (_spiralGlowMat != null && _spiralGlowMat.HasProperty("_Color"))
            {
                float alpha = Mathf.Clamp01(revealFactor * (0.74f + 0.12f * Mathf.Sin(t * 2.6f)));
                _spiralGlowMat.SetColor("_Color", new Color(0.84f, 0.93f, 1.0f, alpha));
            }

            // Organic gentle flame flicker on the 6 candle wick glows
            for (int i = 0; i < _flameBillboardTfs.Count; i++)
            {
                var ft = _flameBillboardTfs[i];
                if (ft == null) continue;
                float phase = i * 1.37f;
                float sy = 0.90f + 0.12f * Mathf.Sin(t * 9.5f + phase) + 0.06f * Mathf.Sin(t * 17.3f + phase);
                float sx = 0.94f + 0.07f * Mathf.Sin(t * 11.2f + phase * 0.7f);
                ft.localScale = new Vector3(sx, sy, 1f);
            }
        }

        private static void StripScriptsAndColliders(GameObject root)
        {
            if (root == null) return;
            var fsms = root.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++)
            {
                if (fsms[i] != null)
                {
                    fsms[i].enabled = false;
                    Object.Destroy(fsms[i]);
                }
            }
            var cols = root.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++)
            {
                if (cols[i] != null) Object.Destroy(cols[i]);
            }
        }

        private static void StripColliderAndAssignMat(GameObject go, Material mat)
        {
            if (go == null) return;
            var col = go.GetComponent<Collider>();
            if (col != null) Object.Destroy(col);
            var mr = go.GetComponent<MeshRenderer>();
            if (mr != null && mat != null)
            {
                mr.sharedMaterial = mat;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
            }
        }

        // ====================================================================
        // World-Space Keyhole-Relative 3D Key-Locking Rig (Inspired by Locked Door)
        // ====================================================================

        private bool BuildKeyLockRig()
        {
            DestroyKeyLockRig();
            if (!_hasKeyholeWorldPos) return false;

            try
            {
                var uiCamGo = GameBridge.FindSceneObject("UI OVERLAY CAM");
                if (uiCamGo == null) return false;

                Transform srcStdKey = uiCamGo.transform.Find("Locked Door/Fly In Folders/Key Fly In/Standard Key");
                if (srcStdKey == null)
                {
                    ExpansionCore.Log.Warning("[EpilogueDraftController] Could not find /UI OVERLAY CAM/Locked Door/Fly In Folders/Key Fly In/Standard Key.");
                    return false;
                }

                int noLightLayer = LayerMask.NameToLayer("NO LIGHT");
                if (noLightLayer < 0) noLightLayer = KeyWorldLightLayer;

                // Anchor directly on the door's physical 3D keyhole (+Z points straight INTO the keyhole)
                _keyRigRoot = new GameObject("CotR_EpilogueKeyWorldAnchor");
                _keyRigRoot.transform.position = _keyholeWorldPos;
                _keyRigRoot.transform.rotation = Quaternion.LookRotation(_doorForwardIntoChamber, Vector3.up);
                _keyRigRoot.transform.localScale = Vector3.one;

                // Spinner pivot moves along keyhole axis (+Z) and rolls concentrically around Z
                var spinnerGo = new GameObject("KeySpinner");
                spinnerGo.transform.SetParent(_keyRigRoot.transform, false);
                _keySpinnerTf = spinnerGo.transform;

                // Clone vanilla Standard Key (preserving Bequest__MasterMaterial + OUT_Standard Key_A black ink outline)
                var keyClone = Object.Instantiate(srcStdKey.gameObject, _keySpinnerTf, false);
                keyClone.name = "Standard Key";
                StripScriptsAndColliders(keyClone);
                var mbs = keyClone.GetComponentsInChildren<MonoBehaviour>(true);
                for (int i = 0; i < mbs.Length; i++)
                {
                    if (mbs[i] != null) mbs[i].enabled = false;
                }

                // Orient key so local -Y (blade tip) points along +Z (into keyhole) and local -X (bit teeth) points -Y (straight down into slot)
                // Offset Z by KeyTipLocalY*scale so the exact tip (Y=-0.1606m) sits at KeySpinner local (0,0,0)!
                keyClone.transform.localScale = Vector3.one * KeyWorldScale;
                keyClone.transform.localRotation = Quaternion.LookRotation(Vector3.left, Vector3.back);
                keyClone.transform.localPosition = new Vector3(0f, 0f, KeyTipLocalY * KeyWorldScale);
                keyClone.SetActive(true);

                // Put key mesh on Layer 5 (rendered by _playerCam with full 3D depth) and outline on NO LIGHT
                // so our warm key light illuminates ONLY the key with ZERO circular hotspot disc on the wooden door!
                var renderers = keyClone.GetComponentsInChildren<MeshRenderer>(true);
                for (int i = 0; i < renderers.Length; i++)
                {
                    var r = renderers[i];
                    if (r == null) continue;
                    bool isOut = (r.gameObject.name ?? "").IndexOf("OUT_", StringComparison.OrdinalIgnoreCase) >= 0;
                    r.gameObject.layer = isOut ? noLightLayer : KeyWorldLightLayer;
                    r.gameObject.SetActive(true);
                    r.enabled = true;
                    r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    r.receiveShadows = false;
                }

                // Dedicated Layer-5-only Directional key light -> executes in Bequest FORWARDBASE so the brass key
                // renders bright, warm golden-brass from any angle/room with ZERO light spill onto the door or walls!
                var lightGo = new GameObject("CotR_KeyDirLight");
                lightGo.transform.SetParent(_keyRigRoot.transform, false);
                lightGo.transform.localPosition = Vector3.zero;
                lightGo.transform.localRotation = Quaternion.LookRotation(new Vector3(-0.45f, -0.35f, 0.82f).normalized, Vector3.up);
                _keyLocalLight = lightGo.AddComponent<Light>();
                _keyLocalLight.type = LightType.Directional;
                _keyLocalLight.color = new Color(1.0f, 0.93f, 0.82f, 1.0f);
                _keyLocalLight.intensity = 1.45f;
                _keyLocalLight.cullingMask = 1 << KeyWorldLightLayer;
                _keyLocalLight.shadows = LightShadows.None;

                // Subtle cool opposing rim fill (Layer 5 ONLY) so both faces of the bow read crisply through the -105 deg turn
                var rimGo = new GameObject("CotR_KeyRimLight");
                rimGo.transform.SetParent(_keyRigRoot.transform, false);
                rimGo.transform.localPosition = new Vector3(-0.35f, -0.15f, -0.45f);
                var rim = rimGo.AddComponent<Light>();
                rim.type = LightType.Point;
                rim.color = new Color(0.82f, 0.90f, 1.0f, 1.0f);
                rim.range = 6.0f;
                rim.intensity = 0.90f;
                rim.cullingMask = 1 << KeyWorldLightLayer;
                rim.shadows = LightShadows.None;

                // Compute smooth lower-foreground hand-approach start position relative to the player camera (below bottom screen edge)
                if (_playerCam != null)
                {
                    Vector3 handWorld = _playerCam.transform.position
                        - _playerCam.transform.up * 0.44f
                        + _playerCam.transform.forward * 0.42f;
                    _keyHandLocalPos = _keyRigRoot.transform.InverseTransformPoint(handWorld);
                    if (_keyHandLocalPos.z > -KeyStageOutMeters - 0.14f)
                        _keyHandLocalPos.z = -KeyStageOutMeters - 0.14f;
                }
                else
                {
                    _keyHandLocalPos = new Vector3(0f, -0.34f, -0.36f);
                }

                _keySpinnerTf.localPosition = _keyHandLocalPos;
                _keySpinnerTf.localRotation = Quaternion.Euler(16f, 0f, 0f);
                return true;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[EpilogueDraftController] BuildKeyLockRig error: {ex.Message}");
                DestroyKeyLockRig();
                return false;
            }
        }

        private void DestroyKeyLockRig()
        {
            if (_keyRigRoot != null)
            {
                Object.Destroy(_keyRigRoot);
                _keyRigRoot = null;
            }
            _keySpinnerTf = null;
            _keyLocalLight = null;
        }

        // ====================================================================
        // Phase Ticks (ZERO Camera Movement / Rotation / FOV Shift!)
        // ====================================================================

        private void TickClosingDraftUi()
        {
            if (_phaseElapsed >= CloseDraftDuration)
            {
                _doorPrevOpenAngle = 0f;
                _doorSettledElapsed = 0f;

                // Trigger the base game's native door opening animation on the door leaf's PlayMakerFSM
                // (handle turns, door swings around its true hinge via iTweenRotateTo, PlayRandomSound plays SFX, handle returns).
                if (_doorLeafFsm != null)
                {
                    _doorLeafFsm.enabled = true;
                    _doorLeafFsm.SendEvent("Open Sesame");
                }
                else
                {
                    Vector3 sfxPos = _doorCodeTf != null ? _doorCodeTf.position : (_playerCam != null ? _playerCam.transform.position : Vector3.zero);
                    ExpansionAudioService.PlayOneShot3D("GenericOpen5", sfxPos, 0.78f, 0.90f, maxDist: 14f, bus: MixerBus.Gameplay);
                }
                EnterPhase(SequencePhase.OpeningDoor);
            }
        }

        private void TickOpeningDoor()
        {
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);

            if (_doorLeafTf != null && _doorLeafFsm != null)
            {
                // Track actual angular progress driven by the base game's native iTweenRotateTo animation
                float curAngle = Quaternion.Angle(_doorLeafClosedLocalRot, _doorLeafTf.localRotation);
                float revealFactor = Mathf.Clamp01(curAngle / 78f);
                UpdateChamberLightingAndFlames(revealFactor, dt);

                bool inTerminalState = string.Equals(_doorLeafFsm.ActiveStateName, "Handle Back", StringComparison.OrdinalIgnoreCase)
                                    || _phaseElapsed >= 2.20f;
                if (_phaseElapsed >= DoorOpenMinSeconds && inTerminalState && curAngle >= 45f && Mathf.Abs(curAngle - _doorPrevOpenAngle) < 0.08f)
                {
                    _doorSettledElapsed += dt;
                }
                else
                {
                    _doorSettledElapsed = 0f;
                }
                _doorPrevOpenAngle = curAngle;

                if (_doorSettledElapsed >= DoorOpenSettleSeconds || _phaseElapsed >= DoorOpenMaxSeconds)
                {
                    _doorLeafOpenLocalRot = _doorLeafTf.localRotation;
                    EnterPhase(SequencePhase.HoldingReveal);
                }
            }
            else
            {
                float t = Mathf.Clamp01(_phaseElapsed / 1.40f);
                float inv = 1f - t;
                UpdateChamberLightingAndFlames(1f - inv * inv * inv, dt);
                if (_phaseElapsed >= 1.40f)
                    EnterPhase(SequencePhase.HoldingReveal);
            }
        }

        private void TickHoldingReveal()
        {
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
            UpdateChamberLightingAndFlames(1.0f, dt);

            if (_phaseElapsed >= RevealHoldDuration)
            {
                _playedCloseLatchSfx = false;
                // Disable leaf FSM & stop any lingering iTween while reversing the door leaf cleanly back around its true hinge pivot
                if (_doorLeafFsm != null)
                    _doorLeafFsm.enabled = false;
                StopAnyITween(_doorLeafTf != null ? _doorLeafTf.gameObject : null);
                StopAnyITween(_doorHandleTf != null ? _doorHandleTf.gameObject : null);
                if (_doorLeafTf != null)
                    _doorLeafOpenLocalRot = _doorLeafTf.localRotation;
                EnterPhase(SequencePhase.ClosingDoor);
            }
        }

        private void TickClosingDoor()
        {
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
            float t = Mathf.Clamp01(_phaseElapsed / DoorCloseDuration);
            float ease = SmoothStep01(t);

            if (_doorLeafTf != null)
                _doorLeafTf.localRotation = Quaternion.Slerp(_doorLeafOpenLocalRot, _doorLeafClosedLocalRot, ease);

            UpdateChamberLightingAndFlames(1.0f - ease, dt);

            if (!_playedCloseLatchSfx && t >= 0.84f)
            {
                _playedCloseLatchSfx = true;
                Vector3 sfxPos = _doorLeafTf != null ? _doorLeafTf.position
                    : (_doorCodeTf != null ? _doorCodeTf.position : (_playerCam != null ? _playerCam.transform.position : Vector3.zero));
                ExpansionAudioService.PlayOneShot3D("parlor box close I", sfxPos, 0.76f, 0.82f, maxDist: 14f, bus: MixerBus.Gameplay);
            }

            if (_phaseElapsed >= DoorCloseDuration)
            {
                if (_doorLeafTf != null)
                    _doorLeafTf.localRotation = _doorLeafClosedLocalRot;
                // Remove temporary chamber cleanly once the door is sealed shut
                DestroyAlcove();
                EnterPhase(SequencePhase.PostCloseBeat);
            }
        }

        private void TickPostCloseBeat()
        {
            // Hold 1 full second staring at the closed door before beginning the key-locking animation
            if (_phaseElapsed < PostCloseBeatDuration)
                return;

            _playedKeyTurningSfx = false;
            _playedDeadboltLockSfx = false;

            if (BuildKeyLockRig())
            {
                EnterPhase(SequencePhase.LockingKeyInsert);
            }
            else
            {
                // Graceful fallback if vanilla Locked Door key template could not be cloned
                Vector3 sfxPos = _doorLeafTf != null ? _doorLeafTf.position
                    : (_doorCodeTf != null ? _doorCodeTf.position : (_playerCam != null ? _playerCam.transform.position : Vector3.zero));
                ExpansionAudioService.PlayOneShot3D("DOOR-LOCK_GEN-HDF-09763", sfxPos, 0.75f, 0.92f, maxDist: 14f, bus: MixerBus.Gameplay);
                EnterPhase(SequencePhase.PostLockBeat);
            }
        }

        private void TickLockingKeyInsert()
        {
            float t = Mathf.Clamp01(_phaseElapsed / KeyInsertDuration);
            Vector3 stagePos = new Vector3(0f, 0f, -KeyStageOutMeters);
            Vector3 seatedPos = new Vector3(0f, 0f, KeySeatedInMeters);

            if (_keySpinnerTf != null)
            {
                if (t < 0.56f)
                {
                    // Segment A: Raise smoothly from lower-foreground hand position to coaxial alignment right outside keyhole
                    float u = Mathf.Clamp01(t / 0.56f);
                    float inv = 1f - u;
                    float ease = 1f - inv * inv * inv;
                    _keySpinnerTf.localPosition = Vector3.Lerp(_keyHandLocalPos, stagePos, ease);
                    _keySpinnerTf.localRotation = Quaternion.Euler(16f * (1f - ease), 0f, 0f);
                }
                else
                {
                    // Segment B: Slide 100% laser-straight along keyhole normal (+Z) directly into the physical keyhole slot
                    float v = Mathf.Clamp01((t - 0.56f) / 0.44f);
                    float ease = SmoothStep01(v);
                    _keySpinnerTf.localPosition = Vector3.Lerp(stagePos, seatedPos, ease);
                    _keySpinnerTf.localRotation = Quaternion.identity;
                }
            }

            if (_keyLocalLight != null)
                _keyLocalLight.intensity = 1.45f;

            // Start vanilla TEMPsfx-KeyTurning ~0.40s before Turn begins so its 0.6s-1.2s metallic
            // engagement and tumbler grind land directly on our key-seating and locking rotation!
            if (!_playedKeyTurningSfx && _phaseElapsed >= 0.50f)
            {
                _playedKeyTurningSfx = true;
                ExpansionAudioService.PlayOneShot2D("TEMPsfx-KeyTurning", 0.66f, 0.95f, MixerBus.Gameplay);
            }

            if (_phaseElapsed >= KeyInsertDuration)
            {
                if (_keySpinnerTf != null)
                {
                    _keySpinnerTf.localPosition = seatedPos;
                    _keySpinnerTf.localRotation = Quaternion.identity;
                }
                EnterPhase(SequencePhase.LockingKeyTurn);
            }
        }

        private void TickLockingKeyTurn()
        {
            // Tactile 0.16s pause seated inside the keyhole, then weighted -108 deg clockwise turn around the keyhole axis (+Z)
            // followed by a subtle mechanical settle (-108 -> -102 deg) right as the deadbolt clunks home!
            float angleDeg;
            if (_phaseElapsed < 0.16f)
            {
                angleDeg = 0f;
            }
            else if (_phaseElapsed < 0.90f)
            {
                float u = Mathf.Clamp01((_phaseElapsed - 0.16f) / 0.74f);
                float ease = u * u * (3f - 2f * u);
                ease = Mathf.Lerp(ease, u * u * u, 0.28f);
                angleDeg = -108f * ease;
            }
            else
            {
                float r = Mathf.Clamp01((_phaseElapsed - 0.90f) / 0.15f);
                angleDeg = Mathf.Lerp(-108f, -102f, SmoothStep01(r));
            }

            if (_keySpinnerTf != null)
            {
                _keySpinnerTf.localPosition = new Vector3(0f, 0f, KeySeatedInMeters);
                _keySpinnerTf.localRotation = Quaternion.Euler(0f, 0f, angleDeg);
            }

            // Layer vanilla DOOR-LOCK deadbolt clunk (its 0.70s heavy bolt peak lands right at t=0.96s!)
            if (!_playedDeadboltLockSfx && _phaseElapsed >= 0.26f)
            {
                _playedDeadboltLockSfx = true;
                ExpansionAudioService.PlayOneShot2D("DOOR-LOCK_GEN-HDF-09763", 0.72f, 0.92f, MixerBus.Gameplay);
            }

            if (_phaseElapsed >= KeyTurnDuration)
            {
                EnterPhase(SequencePhase.LockingKeyWithdraw);
            }
        }

        private void TickLockingKeyWithdraw()
        {
            Vector3 stagePos = new Vector3(0f, 0f, -KeyStageOutMeters);
            Vector3 seatedPos = new Vector3(0f, 0f, KeySeatedInMeters);

            // Brief 0.10s hold in the locked position, then pull straight out of the keyhole before lowering out of view
            if (_phaseElapsed >= 0.10f && _keySpinnerTf != null)
            {
                float u = Mathf.Clamp01((_phaseElapsed - 0.10f) / (KeyWithdrawDuration - 0.10f));
                if (u < 0.48f)
                {
                    float v = SmoothStep01(u / 0.48f);
                    _keySpinnerTf.localPosition = Vector3.Lerp(seatedPos, stagePos, v);
                    _keySpinnerTf.localRotation = Quaternion.Euler(0f, 0f, -102f);
                }
                else
                {
                    float w = (u - 0.48f) / 0.52f;
                    float easeIn = w * w;
                    _keySpinnerTf.localPosition = Vector3.Lerp(stagePos, _keyHandLocalPos, easeIn);
                    _keySpinnerTf.localRotation = Quaternion.Euler(14f * easeIn, 0f, -102f);
                    if (_keyLocalLight != null)
                        _keyLocalLight.intensity = Mathf.Lerp(1.45f, 0.6f, easeIn);
                }
            }

            if (_phaseElapsed >= KeyWithdrawDuration)
            {
                DestroyKeyLockRig();
                EnterPhase(SequencePhase.PostLockBeat);
            }
        }

        private void TickPostLockBeat()
        {
            if (_phaseElapsed < PostLockBeatDuration)
                return;

            // Launch the progress-matched ending cinematic on /VIDEO CAM via BluePrinceCinematics
            string videoName = GetVideoFileForTier(_activeTier);
            bool started = TryPlayEndingVideoViaCinematics(videoName);
            if (started)
            {
                EnterPhase(SequencePhase.PlayingEndingVideo);
            }
            else
            {
                ExpansionCore.Log.Warning($"[EpilogueDraftController] Could not launch ending video '{videoName}' via BluePrinceCinematics; proceeding directly to post-epilogue handoff.");
                FinishPostVideo();
            }
        }

        private void TickPlayingEndingVideo()
        {
            if (!_videoFinishedFlag) return;
            _videoFinishedFlag = false;
            _creditsFinishedFlag = false;

            // Chain directly into the base game's Room 46 end credits behind the black curtain
            if (TryPlayRoom46CreditsViaCinematics())
            {
                EnterPhase(SequencePhase.PlayingCreditsVideo);
            }
            else
            {
                ExpansionCore.Log.Warning("[EpilogueDraftController] Could not launch vanilla Room 46 credits; proceeding directly to post-epilogue handoff.");
                FinishPostVideo();
            }
        }

        private void TickPlayingCreditsVideo()
        {
            if (!_creditsFinishedFlag) return;
            _creditsFinishedFlag = false;
            FinishPostVideo();
        }

        private void FinishPostVideo()
        {
            if (_skipEndOfDayForDebug)
            {
                ClearCinematicsCurtain();
                AbortAndCleanup(restorePlayer: true);
#if DEBUG
                ExpansionCore.DebugInfo("[EpilogueDraftController] Debug Epilogue preview completed (skipped End of Day).");
#endif
                return;
            }

            // Keep CutsceneCurtain solid black (alpha=1, sortingOrder=510) straight through the silent
            // End-of-Day bookkeeping + ES3 save + Main Menu load (zero world flash, zero 3.1s Reset Day pause,
            // zero Manor Map End-of-Day screen). CinematicsMod.OnSceneWasLoaded("Main Menu") clears the curtain!
            BeginSilentSaveAndReturnToMainMenu();
        }

        /// <summary>
        /// Runs 100% of vanilla's real End-of-Day bookkeeping (/UI OVERLAY CAM/END OF DAYS CHECKS,
        /// /DAY despawn chain, StatsLogger/End of Day Data, StatsLogger.SaveToIntArray -> DATA,
        /// and /DAY/SAVE SYSTEM -> SAVE DATA QUIT -> Easy Save 3 SaveAll -> Main Menu) silently
        /// behind the black curtain so all vanilla + expansion unlocks persist without ever showing
        /// the Manor Map End-of-Day screen or Save & Continue prompt.
        /// </summary>
        private void BeginSilentSaveAndReturnToMainMenu()
        {
            try
            {
                // 1. Flush expansion per-slot JSON immediately (Baron's Commission, Effigy, Marigold, Sigils, etc.)
                ExpansionSaveState.Save();
                BluePrinceFramework.Persistence.QuickSaveRuntimeGate.CommitDayNow("EpilogueDraft");

                SetGlobalNewCursor(0);

                // Cache vanilla persistence FSMs once (zero per-frame Find during subsequent tick phases)
                var gpmGo = GameBridge.FindSceneObject("Global Persitent Manager");
                _gpmFsm = gpmGo != null ? gpmGo.GetComponent<PlayMakerFSM>() : null;

                var dayGo = GameBridge.FindSceneObject("DAY");
                _dayFsm = dayGo != null ? dayGo.GetComponent<PlayMakerFSM>() : null;

                Transform saveSysTf = dayGo != null ? dayGo.transform.Find("SAVE SYSTEM") : null;
                _saveSystemFsm = saveSysTf != null ? saveSysTf.GetComponent<PlayMakerFSM>() : null;

                Transform eodDataTf = saveSysTf != null ? saveSysTf.Find("StatsLogger/End of Day Data") : null;
                _eodDataFsm = eodDataTf != null ? eodDataTf.GetComponent<PlayMakerFSM>() : null;

                // 2. Replicate vanilla CALL IT A DAY TEXT pre-despawn checks (Dreamer bedroom + Planetarium stars)
                RunPreDespawnVanillaChecks();

                // 3. Keep Pause / Call It A Day / End of Day UI hidden & run non-visual END OF DAYS CHECKS
                var uiCam = GameBridge.FindSceneObject("UI OVERLAY CAM");
                if (uiCam != null)
                {
                    var eodChecks = uiCam.transform.Find("END OF DAYS CHECKS");
                    if (eodChecks != null) eodChecks.gameObject.SetActive(true);
                }

                // 4. Prepare /DAY FSM so Reset Day never triggers PlayMakerGUI CameraFadeOut (which could
                //    linger into Main Menu) and State 1 never opens SAVE & CONTINUE after Save to Data Array.
                if (_dayFsm != null)
                {
                    DisableActionsOfType(_dayFsm, "Reset Day", typeof(CameraFadeOut));
                    DisableActionsOfType(_dayFsm, "State 1", typeof(ActivateGameObject));
                    DisableActionsOfType(_dayFsm, "State 1", typeof(CameraFadeIn));
                    _dayFsm.SendEvent("despawn");
                    ExpansionCore.DebugInfo($"[EpilogueDraftController] Silent End-of-Day bookkeeping started (/DAY -> despawn, state='{_dayFsm.ActiveStateName}').");
                }
                else
                {
                    ExpansionCore.Log.Warning("[EpilogueDraftController] /DAY FSM not found; proceeding straight to SAVE DATA QUIT.");
                }

                _saveFramesInPhase = 0;
                _loggedQuitToMenu = false;
                EnterPhase(SequencePhase.SavingWaitForDayBookkeeping);
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[EpilogueDraftController] BeginSilentSaveAndReturnToMainMenu error: {ex}");
                TriggerSaveDataQuitFallback();
            }
        }

        private void RunPreDespawnVanillaChecks()
        {
            if (_gpmFsm == null) return;

            string currentRoom = string.Empty;
            var sysGo = GameBridge.FindSceneObject("__SYSTEM");
            var roomTextTf = sysGo != null ? sysGo.transform.Find("HUD/Room Text") : null;
            if (roomTextTf != null)
            {
                var rtFsms = roomTextTf.GetComponents<PlayMakerFSM>();
                for (int i = 0; i < rtFsms.Length; i++)
                {
                    var f = rtFsms[i];
                    if (f == null) continue;
                    var cr = f.FsmVariables?.FindFsmString("Current Room");
                    if (cr != null && !string.IsNullOrEmpty(cr.Value))
                    {
                        currentRoom = cr.Value;
                        break;
                    }
                }
            }

            // Mirror CALL IT A DAY TEXT State 8 & 12: Dreamer blessing + sleeping in a bedroom
            SetFsmBool(_gpmFsm.FsmVariables, "Slept in Bedroom", false);
            var blessingVar = _gpmFsm.FsmVariables?.FindFsmString("Blessing");
            if (blessingVar != null && string.Equals(blessingVar.Value, "Dreamer", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(currentRoom))
            {
                for (int i = 0; i < VanillaBedroomNames.Length; i++)
                {
                    if (string.Equals(currentRoom, VanillaBedroomNames[i], StringComparison.OrdinalIgnoreCase))
                    {
                        SetFsmBool(_gpmFsm.FsmVariables, "Slept in Bedroom", true);
                        break;
                    }
                }
            }

            // Mirror CALL IT A DAY TEXT State 14: ending the day inside Planetarium grants +2 TotalStars
            if (string.Equals(currentRoom, "Planetarium", StringComparison.OrdinalIgnoreCase))
            {
                var starsVar = _gpmFsm.FsmVariables?.FindFsmInt("TotalStars");
                if (starsVar != null)
                {
                    starsVar.Value += 2;
                    ExpansionCore.DebugInfo($"[EpilogueDraftController] Applied Planetarium end-of-day bonus (+2 TotalStars -> {starsVar.Value}).");
                }
            }
        }

        private void TickSavingWaitForDayBookkeeping()
        {
            _saveFramesInPhase++;

            bool dayReachedReset = _dayFsm == null
                || string.Equals(_dayFsm.ActiveStateName, "Reset Day", StringComparison.Ordinal)
                || _phaseElapsed >= SaveBookkeepingMaxWait;

            bool eodDataDone = _eodDataFsm == null
                || string.Equals(_eodDataFsm.ActiveStateName, "BLESSING", StringComparison.Ordinal)
                || _phaseElapsed >= 0.25f;

            if (_saveFramesInPhase < 2 || !dayReachedReset || !eodDataDone)
                return;

            // Belt-and-suspenders: ensure day two bool is set on Global Persitent Manager
            if (_gpmFsm != null)
                SetFsmBool(_gpmFsm.FsmVariables, "day two bool", true);

            // Jump /DAY directly to native State 102 ("Save to Data Array") so StatsLogger.SaveToIntArray()
            // serializes today's StatsLogger data into Global Persitent Manager.DATA without ever activating
            // END OF DAY | HISTORY (the Manor Map screen).
            if (_dayFsm != null)
            {
                try
                {
                    _dayFsm.Fsm.SetState("Save to Data Array");
                    ExpansionCore.DebugInfo($"[EpilogueDraftController] Triggered /DAY -> Save to Data Array (state='{_dayFsm.ActiveStateName}').");
                }
                catch (Exception ex)
                {
                    ExpansionCore.Log.Warning($"[EpilogueDraftController] Could not enter /DAY Save to Data Array: {ex.Message}");
                }
            }

            _saveFramesInPhase = 0;
            EnterPhase(SequencePhase.SavingWaitForDataArray);
        }

        private void TickSavingWaitForDataArray()
        {
            _saveFramesInPhase++;

            bool dataSaved = _dayFsm == null
                || string.Equals(_dayFsm.ActiveStateName, "State 1", StringComparison.Ordinal)
                || _phaseElapsed >= SaveDataArrayMaxWait;

            if (!dataSaved)
                return;

            // Freeze /DAY permanently for this scene so Reset Day / Fade In Diary / SAVE & CONTINUE can never activate
            if (_dayFsm != null)
                _dayFsm.enabled = false;

            // Unlock cursor for Main Menu (keep OS cursor hidden; Main Menu renders Blue Prince's native cursor)
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = false;

            if (_saveSystemFsm != null)
            {
                _saveSystemFsm.SendEvent("SAVE DATA QUIT");
                ExpansionCore.DebugInfo($"[EpilogueDraftController] Dispatched /DAY/SAVE SYSTEM -> SAVE DATA QUIT (state='{_saveSystemFsm.ActiveStateName}').");
                EnterPhase(SequencePhase.SavingWaitForSceneUnload);
            }
            else
            {
                TriggerSaveDataQuitFallback();
            }
        }

        private void TickSavingWaitForSceneUnload()
        {
            if (!_loggedQuitToMenu && _saveSystemFsm != null &&
                string.Equals(_saveSystemFsm.ActiveStateName, "Quit to main menu", StringComparison.Ordinal))
            {
                _loggedQuitToMenu = true;
                ExpansionCore.DebugInfo("[EpilogueDraftController] Vanilla ES3 save committed; loading Main Menu...");
            }

            if (_phaseElapsed >= SaveSceneUnloadTimeout)
            {
                ExpansionCore.Log.Warning($"[EpilogueDraftController] Save-to-Main-Menu timed out (saveSys='{_saveSystemFsm?.ActiveStateName ?? "null"}'); forcing Main Menu load.");
                ClearCinematicsCurtain();
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = false;
                _phase = SequencePhase.Idle;
                try { SceneManager.LoadScene("Main Menu"); } catch { }
            }
        }

        private void TriggerSaveDataQuitFallback()
        {
            try
            {
                if (_dayFsm != null) _dayFsm.enabled = false;
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = false;

                if (_saveSystemFsm != null)
                {
                    _saveSystemFsm.SendEvent("SAVE DATA QUIT");
                    EnterPhase(SequencePhase.SavingWaitForSceneUnload);
                    return;
                }

                ExpansionCore.Log.Warning("[EpilogueDraftController] /DAY/SAVE SYSTEM unavailable; loading Main Menu directly.");
                ClearCinematicsCurtain();
                _phase = SequencePhase.Idle;
                SceneManager.LoadScene("Main Menu");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[EpilogueDraftController] TriggerSaveDataQuitFallback error: {ex}");
                ClearCinematicsCurtain();
                _phase = SequencePhase.Idle;
            }
        }

        private static void DisableActionsOfType(PlayMakerFSM fsm, string stateName, Type actionType)
        {
            if (fsm == null || fsm.Fsm == null || actionType == null) return;
            try
            {
                var st = fsm.Fsm.GetState(stateName);
                if (st == null || st.Actions == null) return;
                for (int i = 0; i < st.Actions.Length; i++)
                {
                    var act = st.Actions[i];
                    if (act == null) continue;
                    if (actionType == typeof(CameraFadeOut) && act.TryCast<CameraFadeOut>() != null)
                        act.Enabled = false;
                    else if (actionType == typeof(CameraFadeIn) && act.TryCast<CameraFadeIn>() != null)
                        act.Enabled = false;
                    else if (actionType == typeof(ActivateGameObject) && act.TryCast<ActivateGameObject>() != null)
                        act.Enabled = false;
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[EpilogueDraftController] DisableActionsOfType({stateName}, {actionType.Name}) warning: {ex.Message}");
            }
        }

        // ====================================================================
        // BluePrinceCinematics Reflection Bridge (Standalone DLL — Zero Hard Ref)
        // ====================================================================

        private static void EnsureCinematicsReflection()
        {
            if (_cinematicsReflected) return;
            _cinematicsReflected = true;

            try
            {
                var assemblies = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < assemblies.Length; i++)
                {
                    var asm = assemblies[i];
                    if (asm == null) continue;
                    var t = asm.GetType("BluePrinceCinematics.VideoCamCinematicPlayer", throwOnError: false);
                    if (t != null)
                    {
                        _videoPlayerType = t;
                        _videoOptionsType = asm.GetType("BluePrinceCinematics.VideoPlaybackOptions", throwOnError: false);
                        _playFileMethod = t.GetMethod("PlayFile", BindingFlags.Public | BindingFlags.Static);
                        _playVanillaClipMethod = t.GetMethod("PlayVanillaClip", BindingFlags.Public | BindingFlags.Static);
                        _curtainType = asm.GetType("BluePrinceCinematics.CutsceneCurtain", throwOnError: false);
                        _curtainClearMethod = _curtainType?.GetMethod("ClearImmediate", BindingFlags.Public | BindingFlags.Static);
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[EpilogueDraftController] Cinematics reflection init warning: {ex.Message}");
            }
        }

        private bool TryPlayEndingVideoViaCinematics(string videoFileName)
        {
            EnsureCinematicsReflection();
            if (_playFileMethod == null || _videoOptionsType == null)
            {
                ExpansionCore.Log.Warning("[EpilogueDraftController] BluePrinceCinematics runtime (YggBp-Framework.dll) is not loaded; cannot play ending cinematic.");
                return false;
            }

            try
            {
                // Resolve video path cleanly: Mods/BluePrinceCinematics/Videos/<file> first, then dev fallback
                string resolvedArg = ResolveEndingVideoPath(videoFileName);

                object opts = Activator.CreateInstance(_videoOptionsType);
                SetFieldIfPresent(_videoOptionsType, opts, "FadeInBlackSeconds", 0.60f);
                SetFieldIfPresent(_videoOptionsType, opts, "RevealSeconds", 0.50f);
                SetFieldIfPresent(_videoOptionsType, opts, "EndFadeOutSeconds", 0.25f);
                // Always hold black & keep music stopped across the handoff into the Room 46 credits
                SetFieldIfPresent(_videoOptionsType, opts, "HoldBlackOnEnd", true);
                SetFieldIfPresent(_videoOptionsType, opts, "KeepMusicStopped", true);
                SetFieldIfPresent(_videoOptionsType, opts, "AllowSkip", true);
                SetFieldIfPresent(_videoOptionsType, opts, "SkipUnlockDelay", 1.5f);
                Action<bool> onDone = OnEndingVideoCompleted;
                SetFieldIfPresent(_videoOptionsType, opts, "OnCompleted", onDone);

                object res = _playFileMethod.Invoke(null, new object[] { resolvedArg, opts });
                bool ok = res is bool b && b;
                if (ok)
                    ExpansionCore.DebugInfo($"[EpilogueDraftController] Playing ending cinematic '{resolvedArg}' (tier={_activeTier}).");
                else
                    ExpansionCore.Log.Warning($"[EpilogueDraftController] VideoCamCinematicPlayer.PlayFile returned false for '{resolvedArg}'.");
                return ok;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[EpilogueDraftController] Failed invoking BluePrinceCinematics.PlayFile: {ex}");
                return false;
            }
        }

        private bool TryPlayRoom46CreditsViaCinematics()
        {
            EnsureCinematicsReflection();
            if (_playVanillaClipMethod == null || _videoOptionsType == null)
            {
                ExpansionCore.Log.Warning("[EpilogueDraftController] BluePrinceCinematics.PlayVanillaClip unavailable; skipping Room 46 credits.");
                return false;
            }

            try
            {
                object opts = Activator.CreateInstance(_videoOptionsType);
                SetFieldIfPresent(_videoOptionsType, opts, "FadeInBlackSeconds", 0.0f);
                SetFieldIfPresent(_videoOptionsType, opts, "RevealSeconds", 0.55f);
                SetFieldIfPresent(_videoOptionsType, opts, "EndFadeOutSeconds", 0.85f);
                SetFieldIfPresent(_videoOptionsType, opts, "StartTimeSeconds", Room46CreditsStartSeconds);
                SetFieldIfPresent(_videoOptionsType, opts, "EndTimeSeconds", Room46CreditsEndSeconds);
                SetFieldIfPresent(_videoOptionsType, opts, "HoldBlackOnEnd", !_skipEndOfDayForDebug);
                SetFieldIfPresent(_videoOptionsType, opts, "KeepMusicStopped", !_skipEndOfDayForDebug);
                SetFieldIfPresent(_videoOptionsType, opts, "AllowSkip", true);
                SetFieldIfPresent(_videoOptionsType, opts, "SkipUnlockDelay", 1.5f);
                Action<bool> onDone = OnCreditsVideoCompleted;
                SetFieldIfPresent(_videoOptionsType, opts, "OnCompleted", onDone);

                object res = _playVanillaClipMethod.Invoke(null, new object[] { VanillaRoom46CreditsClip, opts });
                bool ok = res is bool b && b;
                if (ok)
                    ExpansionCore.DebugInfo($"[EpilogueDraftController] Playing vanilla Room 46 credits ('{VanillaRoom46CreditsClip}' {Room46CreditsStartSeconds:0.00}s..{Room46CreditsEndSeconds:0.00}s).");
                else
                    ExpansionCore.Log.Warning($"[EpilogueDraftController] VideoCamCinematicPlayer.PlayVanillaClip returned false for '{VanillaRoom46CreditsClip}'.");
                return ok;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[EpilogueDraftController] Failed invoking BluePrinceCinematics.PlayVanillaClip: {ex}");
                return false;
            }
        }

        private static string ResolveEndingVideoPath(string videoFileName)
        {
            string modsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods");
            string standardPath = Path.Combine(modsDir, "CornersOfTheRealm", "Videos", videoFileName);
            if (File.Exists(standardPath))
                return standardPath;

            // Legacy fallback if videos are still in Mods/BluePrinceCinematics/Videos
            string legacyPath = Path.Combine(modsDir, "BluePrinceCinematics", "Videos", videoFileName);
            if (File.Exists(legacyPath))
                return legacyPath;

            return videoFileName;
        }

        private void OnEndingVideoCompleted(bool skipped)
        {
            ExpansionCore.DebugInfo($"[EpilogueDraftController] Ending cinematic finished (skipped={skipped}).");
            _videoFinishedFlag = true;
        }

        private void OnCreditsVideoCompleted(bool skipped)
        {
            ExpansionCore.DebugInfo($"[EpilogueDraftController] Vanilla Room 46 credits finished (skipped={skipped}).");
            _creditsFinishedFlag = true;
        }

        private static void ClearCinematicsCurtain()
        {
            try
            {
                EnsureCinematicsReflection();
                _curtainClearMethod?.Invoke(null, null);
            }
            catch { }
        }

        // ====================================================================
        // Cleanup & Utility Helpers
        // ====================================================================

        private void AbortAndCleanup(bool restorePlayer)
        {
            DestroyAlcove();
            DestroyKeyLockRig();

            StopAnyITween(_doorLeafTf != null ? _doorLeafTf.gameObject : null);
            StopAnyITween(_doorHandleTf != null ? _doorHandleTf.gameObject : null);
            if (_doorLeafTf != null)
                _doorLeafTf.localRotation = _doorLeafClosedLocalRot;
            if (_doorHandleTf != null && _hasDoorHandleClosedRot)
                _doorHandleTf.localRotation = _doorHandleClosedLocalRot;
            if (_doorLeafFsm != null)
            {
                try
                {
                    if (!string.IsNullOrEmpty(_doorLeafInitialStateName) && _doorLeafFsm.Fsm != null)
                        _doorLeafFsm.Fsm.SetState(_doorLeafInitialStateName);
                }
                catch { }
                _doorLeafFsm.enabled = _doorLeafFsmWasEnabled;
            }
            if (_doorCodeFsm != null)
                _doorCodeFsm.enabled = _doorCodeFsmWasEnabled;

            if (restorePlayer)
            {
                if (_hudOverlayCam != null)
                    _hudOverlayCam.enabled = _hudOverlayWasEnabled;
                if (_hudLayer13Cam != null)
                    _hudLayer13Cam.enabled = _hudLayer13WasEnabled;
                if (_playerCam != null)
                    _playerCam.enabled = true;
                if (_fpc != null)
                {
                    try
                    {
                        if (_playerGo != null && _playerCam != null)
                            _fpc.m_MouseLook?.Init(_playerGo.transform, _playerCam.transform);
                    }
                    catch { }
                    _fpc.enabled = true;
                }
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
                SetGlobalNewCursor(2);
            }

            _phase = SequencePhase.Idle;
            _phaseElapsed = 0f;
            _alcoveAnimClock = 0f;
            _videoFinishedFlag = false;
            _creditsFinishedFlag = false;
            _playedCloseLatchSfx = false;
            _playedKeyTurningSfx = false;
            _playedDeadboltLockSfx = false;
            _doorCodeTf = null;
            _doorLeafTf = null;
            _doorHandleTf = null;
            _hasDoorHandleClosedRot = false;
            _hasKeyholeWorldPos = false;
            _doorCodeFsm = null;
            _doorLeafFsm = null;
            _doorLeafInitialStateName = null;
            _doorPrevOpenAngle = 0f;
            _doorSettledElapsed = 0f;
            _playerGo = null;
            _fpc = null;
            _playerCam = null;
            _hudOverlayCam = null;
            _hudLayer13Cam = null;
            _dayFsm = null;
            _eodDataFsm = null;
            _saveSystemFsm = null;
            _gpmFsm = null;
            _saveFramesInPhase = 0;
            _loggedQuitToMenu = false;
        }

        private void DestroyAlcove()
        {
            if (_alcoveRoot != null)
            {
                Object.Destroy(_alcoveRoot);
                _alcoveRoot = null;
            }
            _spiralGlowMat = null;
            _celestialKeyLight = null;
            _spiralGlowLight = null;
            _candleLightLeft = null;
            _candleLightRight = null;
            _candleLightDais = null;
            _flameBillboardTfs.Clear();
        }

        private void EnterPhase(SequencePhase next)
        {
            _phase = next;
            _phaseElapsed = 0f;
            if (next != SequencePhase.Idle)
                SetGlobalNewCursor(0);
        }

        private static float SmoothStep01(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * (3f - 2f * t);
        }

        private static Vector3 CardinalToWorldDir(int cardinalSteps)
        {
            return (((cardinalSteps % 4) + 4) % 4) switch
            {
                0 => Vector3.forward, // North (+Z)
                1 => Vector3.right,   // East (+X)
                2 => Vector3.back,    // South (-Z)
                _ => Vector3.left     // West (-X)
            };
        }

        private static void StopAnyITween(GameObject go)
        {
            if (go == null) return;
            try
            {
                var mbs = go.GetComponents<MonoBehaviour>();
                if (mbs == null) return;
                for (int i = 0; i < mbs.Length; i++)
                {
                    var mb = mbs[i];
                    if (mb == null) continue;
                    string tn = mb.GetIl2CppType()?.Name ?? "";
                    if (string.Equals(tn, "iTween", StringComparison.OrdinalIgnoreCase))
                    {
                        mb.enabled = false;
                        Object.Destroy(mb);
                    }
                }
            }
            catch { }
        }

        private static void SetGlobalNewCursor(int idx)
        {
            try
            {
                var gmGo = GameBridge.FindSceneObject("Global Manager");
                var fsm = gmGo != null ? gmGo.GetComponent<PlayMakerFSM>() : null;
                var v = fsm?.FsmVariables.FindFsmInt("NewCursor");
                if (v != null) v.Value = idx;
            }
            catch { }
        }

        private static void SetFsmString(FsmVariables v, string name, string val)
        {
            var s = v?.FindFsmString(name);
            if (s != null) s.Value = val;
        }

        private static void SetFsmInt(FsmVariables v, string name, int val)
        {
            var iv = v?.FindFsmInt(name);
            if (iv != null) iv.Value = val;
        }

        private static void SetFsmBool(FsmVariables v, string name, bool val)
        {
            var bv = v?.FindFsmBool(name);
            if (bv != null) bv.Value = val;
        }

        private static void SetFsmTexture(FsmVariables v, string name, Texture val)
        {
            var tv = v?.FindFsmTexture(name);
            if (tv != null) tv.Value = val;
        }

        private static void SetFieldIfPresent(Type type, object obj, string fieldName, object val)
        {
            var f = type.GetField(fieldName, BindingFlags.Public | BindingFlags.Instance);
            if (f != null) f.SetValue(obj, val);
        }

        // ====================================================================
        // Static Debug Verification / QA Entry Points
        // ====================================================================

#if DEBUG
        public static string DebugGetStatus()
        {
            if (_instance == null) return "EpilogueDraftController not initialized.";
            int tier = GetCurrentEpilogueTier();
            string leafNm = _instance._doorLeafTf != null ? _instance._doorLeafTf.name : "none";
            string leafSt = _instance._doorLeafFsm != null ? (_instance._doorLeafFsm.ActiveStateName ?? "") : "none";
            float openAng = _instance._doorLeafTf != null ? Quaternion.Angle(_instance._doorLeafClosedLocalRot, _instance._doorLeafTf.localRotation) : 0f;
            return $"phase={_instance._phase} elapsed={_instance._phaseElapsed:0.00}s tier={tier} video={GetVideoFileForTier(tier)} " +
                   $"leaf={leafNm} leafState='{leafSt}' angle={openAng:0.0}deg " +
                   $"effigy={ExpansionSaveState.Current?.EffigyPurified} marigold={BlueMarigoldController.IsUnlocked} " +
                   $"armedSlot={_instance._armedSlot} armedPtr={(ArmedDraftPlanFsmPtr != IntPtr.Zero)}";
        }

        public static string DebugEvaluateCurrentDoor(int cardinalSteps = -1)
        {
            bool ok = TryEvaluateCurrentDoorEligibility(cardinalSteps, out var dcTf, out var leafTf, out string reason);
            string dcPath = dcTf != null && dcTf.parent != null ? $"{dcTf.parent.name}/{dcTf.name}" : (dcTf != null ? dcTf.name : "null");
            string leafInfo = "null";
            if (leafTf != null)
            {
                var mf = leafTf.GetComponent<MeshFilter>();
                var m = mf != null ? mf.sharedMesh : null;
                leafInfo = m != null ? $"{leafTf.name} (mesh='{m.name}', verts={m.vertexCount})" : $"{leafTf.name} (no mesh)";
            }
            return $"eligible={ok} door='{dcPath}' leaf='{leafInfo}' reject='{reason ?? ""}'";
        }

        public static string DebugTriggerEpiloguePreview(int overrideTier = 0, bool skipEndOfDay = true)
        {
            if (_instance == null) return "ERR: EpilogueDraftController not initialized.";
            if (_instance._phase != SequencePhase.Idle) return $"ERR: Sequence already active ({_instance._phase}).";
            _instance._armedSlot = -1;
            _instance.BeginEpilogueSequence(overrideTier, skipEndOfDay);
            return $"OK: Started Epilogue sequence (tier={_instance._activeTier}, video='{GetVideoFileForTier(_instance._activeTier)}', skipEndOfDay={skipEndOfDay}).";
        }

        public static string DebugSetHoldPhase(string phaseName, float holdAtSeconds = 0.5f)
        {
            if (_instance == null) return "ERR: EpilogueDraftController not initialized.";
            if (string.IsNullOrWhiteSpace(phaseName) || string.Equals(phaseName, "None", StringComparison.OrdinalIgnoreCase))
            {
                _instance._debugHoldAtPhase = SequencePhase.Idle;
                _instance._debugHoldAtElapsed = -1f;
                return "OK: Cleared debug hold phase.";
            }
            if (!Enum.TryParse<SequencePhase>(phaseName, true, out var parsed))
                return $"ERR: Unknown phase '{phaseName}'.";
            _instance._debugHoldAtPhase = parsed;
            _instance._debugHoldAtElapsed = holdAtSeconds;
            return $"OK: Will hold at phase={parsed} elapsed={holdAtSeconds:0.00}s (cur={_instance._phase}@{_instance._phaseElapsed:0.00}s).";
        }

        public static string DebugAbortPreview()
        {
            if (_instance == null) return "ERR: EpilogueDraftController not initialized.";
            _instance._debugHoldAtPhase = SequencePhase.Idle;
            _instance._debugHoldAtElapsed = -1f;
            ClearCinematicsCurtain();
            _instance.AbortAndCleanup(restorePlayer: true);
            return "OK: Aborted Epilogue preview and restored player.";
        }
#endif
    }
}
