using System;
using System.Reflection;
using BluePrinceRooms;
using HarmonyLib;
using Il2Cpp;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// Purple Mora-Jai Estate Cat ("Mantis") Quest & Permanent Unlock Controller (Priority 58).
    ///
    /// End-to-End Flow:
    ///   1. Activating Purple Mora-Jai displays native bottom-of-screen text:
    ///      "Something furry has appeared in the Bedroom" and arms the unused base-game Bedroom cat
    ///      (`Bedroom/_CULLABLE/_NON STATIC/shot_1_a_v01`).
    ///   2. In the Bedroom, the cat waits completely still (`animator.speed = 0`) until the player
    ///      enters and looks at it, then plays its unused base-game jump animation (`cat_sh01_A_ FBX_v30`)
    ///      onto the top of the tall wardrobe/cabinet.
    ///   3. Once perched atop the wardrobe, a 3D crumpled sheet of paper tumbles from the top edge
    ///      down to the Bedroom floor. Clicking it opens a native 3D letter from Anne Babbage to Simon
    ///      explaining the cat misses Uncle Herbert and that Herbert left care instructions in the
    ///      computer under the cat's name (`M___C`), though Anne cannot remember the rest.
    ///   4. Typing `MantC` (from Mantis) into any computer terminal (`BLACKBRIDGE ADMIN KEY` or
    ///      `Terminal Password`, keyboard or controller) displays a native green CRT ASCII art cat
    ///      face and unlocks the Permanent Addition (`entrance_hall_cat`):
    ///      - Canonical 6-step Permanent Unlock sequence (`Mantis`, hand-inked art, Blueprint Menu icon).
    ///      - Every morning thereafter, activates the unused Entrance Hall cat animation (`Crow_2`)
    ///        and leaves 2 physical vanilla Ivory Dice on the Entrance Hall marble table.
    /// </summary>
    public sealed class EstateCatQuestController : IExpansionModule
    {
        public string Name => "Estate Cat Quest (Mantis)";
        public int Priority => 58;

        public const string EntranceHallCatUnlockId = "entrance_hall_cat";
        public const string AnneCatLetterDocName = "CotR_AnneCatLetter - doc";

        private const string CrumpledPaperObjResource = "BluePrinceExpansion.Props.crumpled_anne_letter.obj";
        private const string CatTerminalScreenName = "CotR_CatTerminalScreen";
        private const string EntranceDiceInstanceName = "CotR_MantisMorningDice";

        private enum BedroomCatPhase
        {
            Inactive = 0,
            WaitingForBedroom = 1,
            WaitingToBeSeen = 2,
            JumpingToWardrobe = 3,
            PaperFalling = 4,
            PaperSettled = 5
        }

        private static readonly string[] AnneCatLetterPages =
        {
            "Dear Simon,\n\n" +
            "I do hope this letter finds you in one piece — the cat has so far intercepted and hidden " +
            "every attempt I have made to notify you of her presence.\n\n" +
            "She has not been taking your Uncle Herbert's passing well at all. Since the morning he " +
            "left us, she has kept out of sight whenever anyone passes through the manor, darting up " +
            "onto high furniture at the slightest footstep — though whenever she thinks no one is " +
            "watching, she keeps scratching and trying to dig at the Bedroom floor.",

            "Before he fell ill, Herbert told me he had left her care instructions in the Blackbridge " +
            "terminal under an admin key using her name (M___C). With everything involved in closing " +
            "up the estate this week, I simply cannot remember the rest of the letters.\n\n" +
            "If you can pull up her file on the Blackbridge computer, perhaps you will have better " +
            "luck coaxing her back down to the Entrance Hall.\n\n" +
            "    With every good wish,\n" +
            "    Anne Babbage"
        };

        private static readonly string[] AsciiCatLines =
        {
            "===========================================",
            "             USER: CROW MANTIS             ",
            "===========================================",
            "",
            "               /\\       /\\                 ",
            "              /  \\_____/  \\                ",
            "             /             \\               ",
            "            |   (o)   (o)   |              ",
            "           =|       v       |=             ",
            "            |     \\___/     |              ",
            "             \\             /               ",
            "              \\___________/                ",
            "",
            "  CARE LOG - BARON H. S. SINCLAIR          ",
            "  Two saucers of warm milk by the stove.   ",
            "  Do not disturb the ivory dice she sets   ",
            "  on the Entrance Hall table until she     ",
            "  has finished looking proud of herself.   ",
            "",
            "         [ PRESS ENTER OR ESC ]            "
        };

        private static readonly LayeredSfxLayer[] CatStartleScurryLayers =
        {
            new LayeredSfxLayer("Dogu_Step_I",            0.00f, 0.34f, 0.02f, 0.54f, 0.01f, 0.10f, 1.42f, 1.48f),
            new LayeredSfxLayer("Dogu_Step_II",           0.14f, 0.48f, 0.02f, 0.58f, 0.01f, 0.10f, 1.48f, 1.54f),
            new LayeredSfxLayer("Dogu_Step_III",          0.28f, 0.64f, 0.02f, 0.52f, 0.01f, 0.12f, 1.38f, 1.42f),
            new LayeredSfxLayer("Fnu_Wood_Light_Creak_1", 0.52f, 0.98f, 0.00f, 0.44f, 0.02f, 0.18f, 1.16f, 1.12f),
        };

        // Vanilla fur-rubbing clips from `dog_rub` in sharedassets2 (softened/pitched slightly higher for a cat)
        private static readonly string[] CatPetRubClips =
        {
            "Dog_Scratch_I_A",
            "Dog_Scratch_II_A",
            "Dog_Scratch_III_A"
        };
        private static int _catPetClipIndex;
        private static bool _petHarmonyPatched;

        // Cached canonical vanilla IVORY DICE prefab (resolved once per process, never in hot loops)
        private static GameObject _cachedIvoryDicePrefab;
        private static float _nextIvoryDiceRetryAt;

        // Singleton instance for static debug/event helpers
        private static EstateCatQuestController _instance;

        // Daily Bedroom Cat state
        private BedroomCatPhase _bedroomPhase = BedroomCatPhase.Inactive;
        private Transform _bedroomRootTf;
        private GameObject _bedroomCatGo;
        private Animator _bedroomCatAnim;
        private Transform _bedroomCatRootBone;
        private bool _bedroomCatPoseInitialized;
        private float _nextBedroomScanAt;
        private float _seenAccumSeconds;
        private float _jumpActiveSeconds;
        private bool _needsPostQuickLoadSettledRestore;

        // Crumpled paper falling animation state
        private GameObject _crumpledPaperGo;
        private Vector3 _paperStartPos;
        private Vector3 _paperEndPos;
        private Vector3 _paperLateralDir;
        private Quaternion _paperEndRot;
        private float _paperFallElapsed;
        private const float PaperFallDuration = 1.35f;

        // Blackbridge Admin Key `MantC` interception state (Blackbridge terminal only)
        private GameObject _computerSystemGo;
        private PlayMakerFSM _computerSystemFsm;
        private GameObject _adminKeyScreenGo;
        private GameObject _adminKeyRejectedGo;
        private PlayMakerFSM _adminKeyKbFsm;
        private PlayMakerFSM _adminKeyCtrlFsm;
        private Il2CppBluePrince.Inputs.PasswordComposer _adminKeyCtrlComposer;
        private TextMeshPro _adminKeyKbTmp;
        private TextMeshPro _adminKeyCtrlTmp;
        private float _nextComputerRefRetryAt;

        private GameObject _catTerminalScreenGo;
        private bool _catTerminalActive;
        private float _catTerminalOpenedAt;
        private GameObject _returnPromptGo;
        private bool _pendingUnlockAfterTerminalExit;
        private float _pendingUnlockTriggerAt;
        private bool _pendingFurryMessage;

        private string _lastTypedCredential = "";
        private float _lastMantCTypedAt = -10f;
        private GameObject _lastActivePromptGo;

        // Daily Entrance Hall Permanent Unlock state
        private bool _entranceCatActivatedToday;
        private bool _morningDiceSpawnedToday;
        private float _nextEntranceRetryAt;

        public static bool IsBedroomCatArmedToday => _instance != null && _instance._bedroomPhase != BedroomCatPhase.Inactive;
        public static string CurrentBedroomPhaseLabel => _instance != null ? _instance._bedroomPhase.ToString() : "None";

        internal static void CaptureQuickSave(QuickSave.WorldAndRoomsQuickSaveData dst)
        {
            if (dst == null || _instance == null) return;
            dst.EstateCatBedroomPhase = (int)_instance._bedroomPhase;
            dst.EstateCatEntranceActivated = _instance._entranceCatActivatedToday;
            dst.EstateCatMorningDiceSpawned = _instance._morningDiceSpawnedToday;
        }

        internal static void RestoreQuickSave(QuickSave.WorldAndRoomsQuickSaveData src)
        {
            if (src == null || _instance == null) return;

            // Clear any stale scene refs before re-binding against the restored scene
            _instance._bedroomRootTf = null;
            _instance._bedroomCatGo = null;
            _instance._bedroomCatAnim = null;
            _instance._bedroomCatRootBone = null;
            _instance._bedroomCatPoseInitialized = false;
            _instance._seenAccumSeconds = 0f;
            _instance._jumpActiveSeconds = 0f;
            _instance._needsPostQuickLoadSettledRestore = false;
            if (_instance._crumpledPaperGo != null)
            {
                Object.Destroy(_instance._crumpledPaperGo);
                _instance._crumpledPaperGo = null;
            }

            var restoredPhase = (BedroomCatPhase)src.EstateCatBedroomPhase;
            if (restoredPhase == BedroomCatPhase.WaitingToBeSeen ||
                restoredPhase == BedroomCatPhase.JumpingToWardrobe)
            {
                // Re-bind the cat cleanly on the bed so it can jump and drop Anne's letter
                _instance._bedroomPhase = BedroomCatPhase.WaitingForBedroom;
                _instance._nextBedroomScanAt = Time.unscaledTime + 0.15f;
            }
            else if (restoredPhase == BedroomCatPhase.PaperFalling ||
                     restoredPhase == BedroomCatPhase.PaperSettled)
            {
                // Restore the perched cat and settled letter once the Bedroom is present and unculled
                _instance._bedroomPhase = BedroomCatPhase.PaperSettled;
                _instance._needsPostQuickLoadSettledRestore = true;
                _instance._nextBedroomScanAt = Time.unscaledTime + 0.25f;
            }
            else
            {
                _instance._bedroomPhase = restoredPhase;
            }

            if (_instance._bedroomPhase != BedroomCatPhase.Inactive)
                TravelMementoDisplay.PreloadSculptedPropAsync(CrumpledPaperObjResource, 0.0016f);

            _instance._entranceCatActivatedToday = src.EstateCatEntranceActivated;
            _instance._morningDiceSpawnedToday = src.EstateCatMorningDiceSpawned;
            if (_instance._computerSystemGo == null)
                _instance.CacheComputerSystemRefs();
            // Re-activate Entrance Hall cat visuals if unlocked, without spawning duplicate morning Ivory Dice!
            if (PermanentUnlockManager.IsUnlocked(EntranceHallCatUnlockId))
                _instance.ActivateEntranceHallCatAndDice(allowImmediateDiceSpawn: !_instance._morningDiceSpawnedToday);
        }

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;

            PermanentUnlockManager.Register(new PermanentUnlockDefinition
            {
                Id = EntranceHallCatUnlockId,
                Eyebrow = "A NEW COMPANION",
                Title = "Crow Mantis",
                UnlockedLine1 = "HAS BEEN <b><size=128%>PERMANENTLY</size></b> UNLOCKED",
                UnlockedLine2 = "AND ADDED TO YOUR ESTATE.",
                BenefitDescription = "Welcomes you in the Entrance Hall\nand leaves 2 Ivory Dice on the table each morning.\n\nShe just thinks they're Mice.",
                ArtResourceName = "entrance_hall_cat_art.png",
                IconResourceName = "entrance_hall_cat_icon.png",
                UnlockAudioClipName = "Flames of Blue 3",
                IsUnlockedOverride = () => ExpansionSaveState.Current.EntranceHallCatUnlocked,
                OnUnlockedPersisted = () => { ExpansionSaveState.Current.EntranceHallCatUnlocked = true; }
            });
#if DEBUG
            DebugTools.DebugInspectorRegistry.RegisterDocument(
                "Anne's Cat Letter (Bedroom)",
                AnneCatLetterDocName,
                () => BuildAnneCatLetterDocument() != null && NativeDocumentHelper.OpenVirtualDocument(AnneCatLetterDocName, closeBlueprintMenuFirst: false),
                order: 190,
                sourceFile: "EstateCatQuestController.cs",
                sourceMethod: "BuildAnneCatLetterDocument");
#endif

            ExpansionRegistry.MoraJaiHouseTriggered += OnMoraJaiHouseTriggered;
            ExpansionRegistry.DraftedRoomChanged += OnDraftedRoomChanged;
            ExpansionRegistry.RoomPlaced += OnRoomPlaced;

            TryPatchCatPetAudio(harmony);
        }

        private void OnRoomPlaced(Transform roomRoot, string roomName)
        {
            if (roomRoot == null || string.IsNullOrEmpty(roomName)) return;
            if (_bedroomPhase != BedroomCatPhase.Inactive &&
                roomName.IndexOf("Bedroom", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                TravelMementoDisplay.PreloadSculptedPropAsync(CrumpledPaperObjResource, 0.0016f);
            }
        }

        private static void TryPatchCatPetAudio(HarmonyLib.Harmony harmony)
        {
            if (_petHarmonyPatched || harmony == null) return;
            _petHarmonyPatched = true;
            try
            {
                var target = typeof(PetController).GetMethod(
                    "PetTrigger",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                var postfix = typeof(EstateCatQuestController).GetMethod(
                    nameof(OnPetTriggeredPostfix),
                    BindingFlags.Static | BindingFlags.NonPublic);
                if (target != null && postfix != null)
                {
                    harmony.Patch(target, postfix: new HarmonyMethod(postfix));
                    ExpansionCore.DebugInfo("[EstateCatQuest] Patched PetController.PetTrigger for cat fur-rub petting audio.");
                }
                else
                {
                    ExpansionCore.Log.Warning("[EstateCatQuest] Could not locate PetController.PetTrigger for cat petting audio.");
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[EstateCatQuest] Failed patching PetController.PetTrigger: {ex.Message}");
            }
        }

        private static void OnPetTriggeredPostfix(PetController __instance)
        {
            try
            {
                if (__instance == null) return;
                var catCtrl = __instance.TryCast<CatController>();
                if (catCtrl == null) return; // Keep Kennel dogs untouched (they already use dog_rub)

                string clip = CatPetRubClips[_catPetClipIndex % CatPetRubClips.Length];
                _catPetClipIndex = (_catPetClipIndex + 1 + UnityEngine.Random.Range(0, 2)) % CatPetRubClips.Length;

                Vector3 pos = catCtrl.TargetHead != null
                    ? catCtrl.TargetHead.transform.position
                    : catCtrl.transform.position;
                float pitch = UnityEngine.Random.Range(1.08f, 1.18f);
                ExpansionAudioService.PlayOneShot3D(clip, pos, volume: 0.68f, pitch: pitch, maxDist: 10f, bus: MixerBus.Gameplay);
                ExpansionCore.DebugInfo($"[EstateCatQuest] Petted Crow Mantis — played '{clip}' at pitch {pitch:F2}.");
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[EstateCatQuest] PetTrigger audio postfix error: {ex.Message}");
            }
        }

        public void OnNewDay(int dayNumber)
        {
            _bedroomPhase = BedroomCatPhase.Inactive;
            _bedroomRootTf = null;
            _bedroomCatGo = null;
            _bedroomCatAnim = null;
            _bedroomCatRootBone = null;
            _bedroomCatPoseInitialized = false;
            _seenAccumSeconds = 0f;
            _jumpActiveSeconds = 0f;
            _needsPostQuickLoadSettledRestore = false;

            if (_crumpledPaperGo != null)
            {
                Object.Destroy(_crumpledPaperGo);
                _crumpledPaperGo = null;
            }

            _computerSystemGo = null;
            _computerSystemFsm = null;
            _adminKeyScreenGo = null;
            _adminKeyRejectedGo = null;
            _adminKeyKbFsm = null;
            _adminKeyCtrlFsm = null;
            _adminKeyCtrlComposer = null;
            _adminKeyKbTmp = null;
            _adminKeyCtrlTmp = null;
            _nextComputerRefRetryAt = 0f;

            if (_catTerminalScreenGo != null)
            {
                Object.Destroy(_catTerminalScreenGo);
                _catTerminalScreenGo = null;
            }
            _catTerminalActive = false;
            _returnPromptGo = null;
            _pendingUnlockAfterTerminalExit = false;
            _pendingFurryMessage = false;
            _lastTypedCredential = "";
            _lastMantCTypedAt = -10f;
            _lastActivePromptGo = null;

            _entranceCatActivatedToday = false;
            _morningDiceSpawnedToday = false;

            float now = Time.unscaledTime;
            _nextBedroomScanAt = now + 0.71f;
            _nextEntranceRetryAt = now + 0.43f;

            // Pre-resolve canonical IVORY DICE prefab & Computer System hierarchy once on day load (never in OnUpdate)
            ResolveIvoryDicePrefab();
            CacheComputerSystemRefs();
        }

        public void OnUpdate()
        {
            if (GridManager.Instance == null || BluePrinceFramework.Persistence.QuickSaveRuntimeGate.IsQuickLoadActive) return;

            try
            {
                float now = Time.unscaledTime;

                // 0. Show deferred bottom-of-screen Purple Mora-Jai message once Blueprint Menu closes
                if (_pendingFurryMessage && !NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen())
                {
                    _pendingFurryMessage = false;
                    GameBridge.ShowMessage(MoraJaiHouseManager.GetOutcomeMessage(MoraJaiColor.Purple), MoraJaiHouseManager.OutcomeMessageDuration);
                }

                // 1. Permanent Unlock morning benefit: Entrance Hall cat + 2 Ivory Dice
                if ((!_entranceCatActivatedToday || !_morningDiceSpawnedToday) &&
                    now >= _nextEntranceRetryAt &&
                    ExpansionSaveState.IsSlotLoaded &&
                    PermanentUnlockManager.IsUnlocked(EntranceHallCatUnlockId))
                {
                    _nextEntranceRetryAt = now + 1.15f;
                    ActivateEntranceHallCatAndDice(allowImmediateDiceSpawn: true);
                }

                // 2. Pending Permanent Unlock cutscene right after exiting the terminal
                if (_pendingUnlockAfterTerminalExit && now >= _pendingUnlockTriggerAt)
                {
                    if (_computerSystemGo == null || !_computerSystemGo.activeInHierarchy)
                    {
                        _pendingUnlockAfterTerminalExit = false;
                        FireEntranceHallCatPermanentUnlock();
                    }
                    else if (now >= _pendingUnlockTriggerAt + 1.2f)
                    {
                        // Safety fallback if Computer System lingered active
                        _computerSystemGo.SetActive(false);
                        _pendingUnlockAfterTerminalExit = false;
                        FireEntranceHallCatPermanentUnlock();
                    }
                }

                // 3. Bedroom Cat progression (only active after Purple Mora-Jai triggers today)
                if (_needsPostQuickLoadSettledRestore)
                {
                    if (now >= _nextBedroomScanAt)
                    {
                        _nextBedroomScanAt = now + 0.75f;
                        TryRestoreSettledBedroomCatAndLetter();
                    }
                }
                else if (_bedroomPhase != BedroomCatPhase.Inactive && _bedroomPhase != BedroomCatPhase.PaperSettled)
                {
                    TickBedroomCat(now);
                }

                // 4. Computer Terminal `MantC` interception (zero-cost when Computer System is closed!)
                TickComputerTerminal(now);
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[EstateCatQuest] OnUpdate error: {ex.Message}");
            }
        }


        // ====================================================================
        // 1. Purple Mora-Jai Trigger
        // ====================================================================
        private void OnMoraJaiHouseTriggered(MoraJaiColor color)
        {
            if (color != MoraJaiColor.Purple) return;
            // Bottom-of-screen message is shown centrally by MoraJaiHouseManager.TriggerColorOutcome
            ArmBedroomCatFromPurpleMoraJai(showBottomMessage: false);
        }

        private void OnDraftedRoomChanged(string roomName)
        {
            if (_bedroomPhase == BedroomCatPhase.WaitingForBedroom || _needsPostQuickLoadSettledRestore)
                _nextBedroomScanAt = Time.unscaledTime + 0.15f;
        }

        public static void ArmBedroomCatFromPurpleMoraJai(bool showBottomMessage)
        {
            if (_instance == null) return;

            if (showBottomMessage)
            {
                if (NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen())
                    _instance._pendingFurryMessage = true;
                else
                    GameBridge.ShowMessage(MoraJaiHouseManager.GetOutcomeMessage(MoraJaiColor.Purple), MoraJaiHouseManager.OutcomeMessageDuration);
            }

            if (_instance._bedroomPhase == BedroomCatPhase.Inactive)
            {
                _instance._bedroomPhase = BedroomCatPhase.WaitingForBedroom;
                _instance._nextBedroomScanAt = Time.unscaledTime + 0.10f;
                TravelMementoDisplay.PreloadSculptedPropAsync(CrumpledPaperObjResource, 0.0016f);
                ExpansionCore.DebugInfo("[EstateCatQuest] Purple Mora-Jai armed Bedroom cat encounter.");
                _instance.TryBindBedroomCat();
            }
        }

        // ====================================================================
        // 2. Bedroom Cat Encounter (Unused Base-Game `shot_1_a_v01`)
        // ====================================================================
        private void TickBedroomCat(float now)
        {
            switch (_bedroomPhase)
            {
                case BedroomCatPhase.WaitingForBedroom:
                    if (now >= _nextBedroomScanAt)
                    {
                        _nextBedroomScanAt = now + 1.1f;
                        TryBindBedroomCat();
                    }
                    break;

                case BedroomCatPhase.WaitingToBeSeen:
                    if (_bedroomCatGo == null || _bedroomCatAnim == null || _bedroomCatRootBone == null)
                    {
                        _bedroomPhase = BedroomCatPhase.WaitingForBedroom;
                        _bedroomCatPoseInitialized = false;
                        return;
                    }
                    // Wait while Bedroom/_CULLABLE is disabled so Animator init & look-detection only run when visible
                    if (!_bedroomCatGo.activeInHierarchy)
                    {
                        _seenAccumSeconds = 0f;
                        return;
                    }
                    if (!_bedroomCatPoseInitialized)
                    {
                        FreezeBedroomCatAtStartPose(_bedroomCatAnim);
                        _bedroomCatPoseInitialized = true;
                    }
                    else if (_bedroomCatAnim.speed != 0f)
                    {
                        _bedroomCatAnim.speed = 0f;
                    }

                    if (IsPlayerLookingAtBedroomCat())
                    {
                        _seenAccumSeconds += Time.unscaledDeltaTime;
                        if (_seenAccumSeconds >= 0.15f)
                        {
                            _bedroomPhase = BedroomCatPhase.JumpingToWardrobe;
                            _bedroomCatAnim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                            _bedroomCatAnim.keepAnimatorStateOnDisable = true;
                            _bedroomCatAnim.speed = 1f;
                            _jumpActiveSeconds = 0f;
                            ExpansionAudioService.PlayLayeredCue3D(
                                "EstateCat.StartleScurry",
                                CatStartleScurryLayers,
                                _bedroomCatRootBone.position,
                                maxDist: 14f,
                                bus: MixerBus.Gameplay);
                            ExpansionCore.DebugInfo("[EstateCatQuest] Player spotted the Bedroom cat — starting wardrobe jump animation.");
                        }
                    }
                    else
                    {
                        _seenAccumSeconds = Mathf.Max(0f, _seenAccumSeconds - Time.unscaledDeltaTime * 0.5f);
                    }
                    break;

                case BedroomCatPhase.JumpingToWardrobe:
                    if (_bedroomCatGo == null || _bedroomCatAnim == null || _bedroomCatRootBone == null || _bedroomRootTf == null)
                    {
                        _bedroomPhase = BedroomCatPhase.WaitingForBedroom;
                        _bedroomCatPoseInitialized = false;
                        return;
                    }

                    // Pause progress while Bedroom/_CULLABLE is culled (keepAnimatorStateOnDisable preserves clip time)
                    if (!_bedroomCatGo.activeInHierarchy)
                        return;

                    if (_bedroomCatAnim.speed != 1f)
                        _bedroomCatAnim.speed = 1f;
                    _jumpActiveSeconds += Time.deltaTime;

                    float relY = _bedroomCatRootBone.position.y - _bedroomRootTf.position.y;
                    float normTime = _bedroomCatAnim.GetCurrentAnimatorStateInfo(0).normalizedTime;
                    if (relY >= 2.25f || normTime >= 0.92f || _jumpActiveSeconds >= 36f)
                    {
                        SpawnFallingCrumpledLetter();
                    }
                    break;

                case BedroomCatPhase.PaperFalling:
                    TickFallingPaper();
                    break;
            }
        }

        private static void FreezeBedroomCatAtStartPose(Animator anim)
        {
            anim.enabled = true;
            anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            anim.keepAnimatorStateOnDisable = true;
            anim.speed = 1f;
            anim.Rebind();
            anim.Update(0.02f);
            anim.speed = 0f;
        }

        private bool TryFindBedroomCatRefs(
            out Transform bedroomTf,
            out Transform catTf,
            out Animator anim,
            out Transform rootBone)
        {
            bedroomTf = null;
            catTf = null;
            anim = null;
            rootBone = null;

            var pool = ExpansionSceneCache.GetRoomSpawnPools();
            if (pool == null) return false;

            for (int i = 0; i < pool.transform.childCount; i++)
            {
                var ch = pool.transform.GetChild(i);
                if (ch == null || !ch.gameObject.activeInHierarchy) continue;
                if (ch.position.y < -50f) continue;

                if (IsExactBedroomCloneName(ch.name))
                {
                    bedroomTf = ch;
                    break;
                }
            }
            if (bedroomTf == null) return false;

            Transform nonStatic = bedroomTf.Find("_CULLABLE/_NON STATIC");
            if (nonStatic == null) return false;

            catTf = nonStatic.Find("shot_1_a_v01");
            if (catTf == null) return false;

            anim = catTf.GetComponent<Animator>();
            rootBone = catTf.Find("cat_rig_v29:Group/cat_rig_v29:DeformationSystem/cat_rig_v29:Root_M");
            return anim != null && rootBone != null;
        }

        private void TryBindBedroomCat()
        {
            if (!TryFindBedroomCatRefs(out var bedroomTf, out var catTf, out var anim, out var rootBone))
                return;

            // Ensure the dedicated vanilla Cat Light is active so the cat is crisply lit
            Transform catLight = bedroomTf.Find("_CULLABLE/_Lights/light cull/LL - Cat Light");
            if (catLight != null && !catLight.gameObject.activeSelf)
                catLight.gameObject.SetActive(true);

            // Activate and freeze at the initial frame (defer Rebind/Update until unculled if _CULLABLE is off)
            catTf.gameObject.SetActive(true);
            anim.enabled = true;
            anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            anim.keepAnimatorStateOnDisable = true;

            if (catTf.gameObject.activeInHierarchy)
            {
                FreezeBedroomCatAtStartPose(anim);
                _bedroomCatPoseInitialized = true;
            }
            else
            {
                anim.speed = 0f;
                _bedroomCatPoseInitialized = false;
            }

            _bedroomRootTf = bedroomTf;
            _bedroomCatGo = catTf.gameObject;
            _bedroomCatAnim = anim;
            _bedroomCatRootBone = rootBone;
            _seenAccumSeconds = 0f;
            _jumpActiveSeconds = 0f;
            _bedroomPhase = BedroomCatPhase.WaitingToBeSeen;

            ExpansionCore.DebugInfo($"[EstateCatQuest] Activated & froze Bedroom cat '{catTf.name}' (activeInHierarchy={catTf.gameObject.activeInHierarchy}) at {rootBone.position} in '{bedroomTf.name}'.");
        }

        private void TryRestoreSettledBedroomCatAndLetter()
        {
            if (!TryFindBedroomCatRefs(out var bedroomTf, out var catTf, out var anim, out var rootBone))
                return;

            Transform catLight = bedroomTf.Find("_CULLABLE/_Lights/light cull/LL - Cat Light");
            if (catLight != null && !catLight.gameObject.activeSelf)
                catLight.gameObject.SetActive(true);

            catTf.gameObject.SetActive(true);
            anim.enabled = true;
            anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            anim.keepAnimatorStateOnDisable = true;

            // Wait until Bedroom/_CULLABLE is active so seeking to the perched end pose evaluates Root_M accurately
            if (!catTf.gameObject.activeInHierarchy)
                return;

            anim.speed = 1f;
            var st = anim.GetCurrentAnimatorStateInfo(0);
            anim.Play(st.fullPathHash, 0, 0.98f);
            anim.Update(0.05f);
            anim.speed = 0f;

            _bedroomRootTf = bedroomTf;
            _bedroomCatGo = catTf.gameObject;
            _bedroomCatAnim = anim;
            _bedroomCatRootBone = rootBone;
            _bedroomCatPoseInitialized = true;
            _needsPostQuickLoadSettledRestore = false;

            SpawnFallingCrumpledLetter(settledImmediately: true);
            ExpansionCore.DebugInfo($"[EstateCatQuest] Post-QuickLoad restored perched Bedroom cat & settled Anne's letter in '{bedroomTf.name}'.");
        }

        private static bool IsExactBedroomCloneName(string rawName)
        {
            if (string.IsNullOrEmpty(rawName)) return false;
            string s = rawName;
            int idx = s.IndexOf("(Clone)", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0) s = s.Substring(0, idx);
            return string.Equals(s.Trim(), "Bedroom", StringComparison.OrdinalIgnoreCase);
        }

        private bool IsPlayerLookingAtBedroomCat()
        {
            if (_bedroomCatGo == null || !_bedroomCatGo.activeInHierarchy)
                return false;

            if (NativeBlueprintUi.HasActiveModal ||
                NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen() ||
                NativeDocumentHelper.IsDocumentOpen())
                return false;

            var cam = ExpansionSceneCache.GetFirstPersonCamera();
            if (cam == null || !cam.isActiveAndEnabled || _bedroomCatRootBone == null || _bedroomRootTf == null)
                return false;

            // Quick proximity check: player must be in or right at the Bedroom threshold
            Vector3 camPos = cam.transform.position;
            Vector3 roomDelta = camPos - _bedroomRootTf.position;
            if (Mathf.Abs(roomDelta.x) > 5.6f || Mathf.Abs(roomDelta.z) > 5.6f || Mathf.Abs(roomDelta.y) > 4.0f)
                return false;

            Vector3 catPos = _bedroomCatRootBone.position + Vector3.up * 0.22f;
            float sqrDist = (catPos - camPos).sqrMagnitude;
            if (sqrDist > 81f) return false; // > 9m

            Vector3 vp = cam.WorldToViewportPoint(catPos);
            if (vp.z <= 0.35f || vp.z >= 9.5f) return false;
            if (vp.x < 0.10f || vp.x > 0.90f || vp.y < 0.08f || vp.y > 0.92f) return false;

            // Ensure player is not looking through a solid bedroom wall from an adjacent room
            int wallMask = ~((1 << 2) | (1 << 8) | (1 << 10)); // ignore IgnoreRaycast, Cat layer 8, Clickable layer 10
            if (Physics.Linecast(camPos, catPos + Vector3.up * 0.25f, out var hit, wallMask, QueryTriggerInteraction.Ignore))
            {
                // Allow minor furniture edges near the cat (within 1.1m of cat), block actual closed doors/walls
                if ((hit.point - catPos).sqrMagnitude > 1.25f)
                {
                    string hName = hit.collider != null ? hit.collider.name : "";
                    if (hName.IndexOf("wall", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        hName.IndexOf("door", StringComparison.OrdinalIgnoreCase) >= 0)
                        return false;
                }
            }

            return true;
        }

        // ====================================================================
        // 3. Crumpled Paper Drop & Anne's Native 3D Letter
        // ====================================================================
        private static GameObject BuildAnneCatLetterDocument() =>
            NativeDocumentHelper.CreateMultiPageLetter(
                AnneCatLetterDocName,
                AnneCatLetterPages,
                magnifiedSecrets: null,
                magFov: 10.5f,
                includeLetterheadOnPage1: false,
                envelopeCoverText: null,
                hideEnvelopeStamp: true,
                preferredFontHint: "babbage",
                fontSizeScale: 0.96f,
                paperTint: new Color(0.96f, 0.93f, 0.85f, 1f),
                inkColor: new Color(0.14f, 0.12f, 0.10f, 1f));

        private void SpawnFallingCrumpledLetter(bool settledImmediately = false)
        {
            if (_bedroomRootTf == null || _bedroomCatRootBone == null)
            {
                _bedroomPhase = BedroomCatPhase.PaperSettled;
                return;
            }

            // Build native 3D document under /UI OVERLAY CAM/UI Documents/DOCUMENTS/
            BuildAnneCatLetterDocument();

            Vector3 catWorld = _bedroomCatRootBone.position;
            Vector3 roomCenter = new Vector3(_bedroomRootTf.position.x, catWorld.y, _bedroomRootTf.position.z);
            Vector3 toCenter = roomCenter - catWorld;
            toCenter.y = 0f;
            if (toCenter.sqrMagnitude < 0.01f)
                toCenter = _bedroomRootTf.forward;
            else
                toCenter.Normalize();

            _paperStartPos = catWorld + toCenter * 0.44f + Vector3.down * 0.10f;
            Vector3 landingXZ = catWorld + toCenter * 0.96f;

            // Find real Bedroom floor Y via downward Physics.Raycast
            float floorY = _bedroomRootTf.position.y + 0.012f;
            Vector3 rayOrigin = new Vector3(landingXZ.x, _bedroomRootTf.position.y + 1.8f, landingXZ.z);
            if (Physics.Raycast(rayOrigin, Vector3.down, out var floorHit, 3.0f, ~((1 << 2) | (1 << 8) | (1 << 10)), QueryTriggerInteraction.Ignore))
                floorY = floorHit.point.y + 0.006f;

            _paperEndPos = new Vector3(landingXZ.x, floorY, landingXZ.z);
            _paperLateralDir = Vector3.Cross(Vector3.up, toCenter).normalized;
            _paperEndRot = Quaternion.Euler(0f, UnityEngine.Random.Range(15f, 345f), 0f);
            _paperFallElapsed = 0f;

            var master = TravelMementoDisplay.FindNativeMaterial(_bedroomRootTf, "Bequest__MasterMaterial");
            var outline = TravelMementoDisplay.FindNativeMaterial(_bedroomRootTf, "Outline");

            if (_crumpledPaperGo != null)
                Object.Destroy(_crumpledPaperGo);

            _crumpledPaperGo = TravelMementoDisplay.SpawnSculptedProp(
                AnneCatLetterDocName,
                CrumpledPaperObjResource,
                _bedroomRootTf,
                settledImmediately ? _paperEndPos : _paperStartPos,
                settledImmediately ? _paperEndRot : Quaternion.Euler(35f, 20f, -25f),
                master,
                outline,
                outlineThickness: 0.0016f,
                colliderSize: new Vector3(0.28f, 0.22f, 0.28f),
                colliderCenter: new Vector3(0f, 0.06f, 0f));

            if (_crumpledPaperGo != null)
            {
                _crumpledPaperGo.layer = 10; // Clickable
                var renderers = _crumpledPaperGo.GetComponentsInChildren<MeshRenderer>(true);
                for (int i = 0; i < renderers.Length; i++)
                {
                    if (renderers[i] != null)
                    {
                        renderers[i].lightProbeUsage = LightProbeUsage.Off;
                        renderers[i].reflectionProbeUsage = ReflectionProbeUsage.Off;
                    }
                }
                var cols = _crumpledPaperGo.GetComponentsInChildren<Collider>(true);
                for (int i = 0; i < cols.Length; i++)
                {
                    if (cols[i] != null)
                        cols[i].gameObject.layer = 10;
                }
            }

            if (settledImmediately)
            {
                if (_crumpledPaperGo != null)
                    NativeDocumentHelper.RegisterWorldProp(_crumpledPaperGo);
                _bedroomPhase = BedroomCatPhase.PaperSettled;
                ExpansionCore.DebugInfo($"[EstateCatQuest] Spawned settled crumpled letter directly at {_paperEndPos}.");
                return;
            }

            ExpansionAudioService.PlayOneShot3D("Page Up 5", _paperStartPos, volume: 0.52f, pitch: 1.15f);
            _bedroomPhase = BedroomCatPhase.PaperFalling;
            ExpansionCore.DebugInfo($"[EstateCatQuest] Cat perched atop wardrobe — dropping crumpled letter from {_paperStartPos} -> {_paperEndPos}.");
        }

        private void TickFallingPaper()
        {
            if (_crumpledPaperGo == null)
            {
                _bedroomPhase = BedroomCatPhase.PaperSettled;
                return;
            }

            _paperFallElapsed += Time.deltaTime;
            float t = Mathf.Clamp01(_paperFallElapsed / PaperFallDuration);

            // Fluttering paper fall: gentle horizontal drift + damped sine flutter + gravity curve
            float horizT = 1f - (1f - t) * (1f - t);
            float vertT = t * t * (0.78f + 0.22f * t);
            float flutter = Mathf.Sin(t * Mathf.PI * 3.0f) * 0.11f * (1f - t);

            Vector3 pos = new Vector3(
                Mathf.Lerp(_paperStartPos.x, _paperEndPos.x, horizT) + _paperLateralDir.x * flutter,
                Mathf.Lerp(_paperStartPos.y, _paperEndPos.y, vertT),
                Mathf.Lerp(_paperStartPos.z, _paperEndPos.z, horizT) + _paperLateralDir.z * flutter);

            _crumpledPaperGo.transform.position = pos;

            if (t < 1f)
            {
                float spinX = Mathf.Lerp(320f, 0f, t * t);
                float spinZ = Mathf.Sin(t * Mathf.PI * 3.0f) * 42f * (1f - t);
                _crumpledPaperGo.transform.rotation = _paperEndRot * Quaternion.Euler(spinX, t * 180f, spinZ);
            }
            else
            {
                _crumpledPaperGo.transform.position = _paperEndPos;
                _crumpledPaperGo.transform.rotation = _paperEndRot;
                NativeDocumentHelper.RegisterWorldProp(_crumpledPaperGo);
                ExpansionAudioService.PlayOneShot3D("Paper (MAP) UP 1", _paperEndPos, volume: 0.36f, pitch: 1.24f);
                _bedroomPhase = BedroomCatPhase.PaperSettled;
                ExpansionCore.DebugInfo($"[EstateCatQuest] Crumpled letter settled at {_paperEndPos} and registered for reading.");
            }
        }

        // ====================================================================
        // 4. Computer Terminal `MantC` Input + Native CRT ASCII Cat Screen
        // ====================================================================
        private void TickComputerTerminal(float now)
        {
            if (_computerSystemGo == null)
            {
                if (now < _nextComputerRefRetryAt) return;
                _nextComputerRefRetryAt = now + 1.5f;
                CacheComputerSystemRefs();
                if (_computerSystemGo == null) return;
            }

            if (!_computerSystemGo.activeInHierarchy)
            {
                if (_catTerminalActive)
                {
                    _catTerminalActive = false;
                    if (_catTerminalScreenGo != null)
                        _catTerminalScreenGo.SetActive(false);
                }
                _lastTypedCredential = "";
                _lastActivePromptGo = null;
                return;
            }

            // A. If our ASCII cat CRT screen is currently displayed, handle clean dismissal
            if (_catTerminalActive)
            {
                // Keep vanilla Blackbridge admin prompt & rejection screens suppressed while showing our ASCII cat screen
                if (_adminKeyScreenGo != null && _adminKeyScreenGo.activeSelf) _adminKeyScreenGo.SetActive(false);
                if (_adminKeyRejectedGo != null && _adminKeyRejectedGo.activeSelf) _adminKeyRejectedGo.SetActive(false);

                if (now - _catTerminalOpenedAt >= 0.45f)
                {
                    if (Input.GetKeyDown(KeyCode.Return) ||
                        Input.GetKeyDown(KeyCode.KeypadEnter) ||
                        Input.GetKeyDown(KeyCode.Escape) ||
                        Input.GetKeyDown(KeyCode.Space) ||
                        Input.GetMouseButtonDown(0) ||
                        Input.GetMouseButtonDown(1) ||
                        BluePrinceFramework.Interaction.ExpansionInputService.IsUiConfirmDown() ||
                        BluePrinceFramework.Interaction.ExpansionInputService.IsUiCancelDown())
                    {
                        DismissCatTerminalScreen();
                    }
                }
                return;
            }

            // B. Monitor ONLY BLACKBRIDGE ADMIN KEY input (keyboard + controller)
            bool adminActive = _adminKeyScreenGo != null && _adminKeyScreenGo.activeInHierarchy;

            if (adminActive)
            {
                _lastActivePromptGo = _adminKeyScreenGo;
                string typed = ReadActiveCredential(_adminKeyKbFsm, _adminKeyKbTmp, _adminKeyCtrlFsm, _adminKeyCtrlTmp, _adminKeyCtrlComposer);
                UpdateTypedCredential(typed, now);

                if (IsMantC(_lastTypedCredential) && (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)))
                {
                    ShowCatTerminalScreen(_adminKeyScreenGo);
                    return;
                }
            }

            // C. Catch post-submit PlayMaker rejection frame (covers controller confirm & PlayMaker-first execution order)
            bool recentlyTypedMantC = (now - _lastMantCTypedAt) <= 0.65f;
            if (recentlyTypedMantC)
            {
                bool adminRejected = _adminKeyRejectedGo != null && _adminKeyRejectedGo.activeInHierarchy;
                if (adminRejected)
                {
                    ShowCatTerminalScreen(_lastActivePromptGo);
                }
            }
        }

        private void CacheComputerSystemRefs()
        {
            Transform uiRoot = NativeBlueprintUi.UiCamera != null ? NativeBlueprintUi.UiCamera.transform : null;
            if (uiRoot == null)
            {
                var uiCamGo = GameObject.Find("/UI OVERLAY CAM"); // perf-ok: gated by 1.5s retry until cached
                if (uiCamGo != null) uiRoot = uiCamGo.transform;
            }
            if (uiRoot == null) return;

            Transform csTf = uiRoot.Find("Computer System");
            if (csTf == null) return;

            _computerSystemGo = csTf.gameObject;
            _computerSystemFsm = csTf.GetComponent<PlayMakerFSM>();

            Transform adminTf = csTf.Find("BLACKBRIDGE ADMIN KEY");
            if (adminTf != null)
            {
                _adminKeyScreenGo = adminTf.gameObject;
                Transform kb = adminTf.Find("Input selector/Keyboard Version/input - admin key");
                if (kb != null)
                {
                    _adminKeyKbFsm = kb.GetComponent<PlayMakerFSM>();
                    _adminKeyKbTmp = kb.GetComponent<TextMeshPro>();
                }
                Transform ctrl = adminTf.Find("Input selector/Controller Version/controller - admin key");
                if (ctrl != null)
                {
                    _adminKeyCtrlFsm = ctrl.GetComponent<PlayMakerFSM>();
                    _adminKeyCtrlTmp = ctrl.GetComponent<TextMeshPro>();
                }
                Transform pwdSelector = adminTf.Find("Input selector/Controller Version/Password Selector");
                if (pwdSelector != null)
                {
                    _adminKeyCtrlComposer = pwdSelector.GetComponent<Il2CppBluePrince.Inputs.PasswordComposer>();
                }
            }

            Transform adminRejTf = csTf.Find("ADMIN  KEY REJECTED");
            if (adminRejTf != null) _adminKeyRejectedGo = adminRejTf.gameObject;
        }

        private static string ReadActiveCredential(
            PlayMakerFSM kbFsm,
            TextMeshPro kbTmp,
            PlayMakerFSM ctrlFsm,
            TextMeshPro ctrlTmp,
            Il2CppBluePrince.Inputs.PasswordComposer ctrlComposer)
        {
            if (kbFsm != null && kbFsm.gameObject.activeInHierarchy)
            {
                string v = kbFsm.FsmVariables?.FindFsmString("Password")?.Value;
                if (!string.IsNullOrEmpty(v)) return v;
                if (kbTmp != null && !string.IsNullOrEmpty(kbTmp.text)) return kbTmp.text;
            }
            if (ctrlComposer != null && ctrlComposer.gameObject.activeInHierarchy)
            {
                string v = ctrlComposer.DebugPassword;
                if (!string.IsNullOrEmpty(v)) return v;
            }
            if (ctrlFsm != null && ctrlFsm.gameObject.activeInHierarchy)
            {
                string v = ctrlFsm.FsmVariables?.FindFsmString("Password")?.Value;
                if (!string.IsNullOrEmpty(v)) return v;
                if (ctrlTmp != null && !string.IsNullOrEmpty(ctrlTmp.text)) return ctrlTmp.text;
            }
            return "";
        }

        private void UpdateTypedCredential(string raw, float now)
        {
            string cleaned = CleanCredential(raw);
            if (!string.IsNullOrEmpty(cleaned))
                _lastTypedCredential = cleaned;
            else if (string.IsNullOrEmpty(raw))
                _lastTypedCredential = "";

            if (IsMantC(_lastTypedCredential))
                _lastMantCTypedAt = now;
        }

        private static string CleanCredential(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            // Strip any TMP rich tags or trailing cursor characters (_, |)
            string s = raw.Trim();
            while (s.Length > 0 && (s[s.Length - 1] == '_' || s[s.Length - 1] == '|' || s[s.Length - 1] == ' '))
                s = s.Substring(0, s.Length - 1);
            return s.Trim();
        }

        private static bool IsMantC(string cleaned)
        {
            return string.Equals(cleaned, "MantC", StringComparison.OrdinalIgnoreCase);
        }

        private void ShowCatTerminalScreen(GameObject promptToReturnTo)
        {
            if (_computerSystemGo == null)
            {
                CacheComputerSystemRefs();
                if (_computerSystemGo == null) return;
            }

            if (_catTerminalScreenGo == null)
                _catTerminalScreenGo = BuildCatTerminalScreen(_computerSystemGo.transform);
            if (_catTerminalScreenGo == null) return;

            // Hide vanilla Blackbridge admin prompt & rejection flashes
            if (_adminKeyScreenGo != null) _adminKeyScreenGo.SetActive(false);
            if (_adminKeyRejectedGo != null) _adminKeyRejectedGo.SetActive(false);

            // Reset typed password variables so returning later starts clean
            ClearFsmPassword(_adminKeyKbFsm);
            ClearFsmPassword(_adminKeyCtrlFsm);
            _lastTypedCredential = "";
            _lastMantCTypedAt = -10f;

            _returnPromptGo = promptToReturnTo;
            _catTerminalScreenGo.SetActive(true);
            _catTerminalActive = true;
            _catTerminalOpenedAt = Time.unscaledTime;

            ExpansionAudioService.PlayOneShot2D("Button Light 1", volume: 0.58f, pitch: 1.15f);
#if DEBUG
            ExpansionCore.DebugInfo("[EstateCatQuest] MantC accepted! Displaying native CRT ASCII cat screen.");
#endif
        }

        private static void ClearFsmPassword(PlayMakerFSM fsm)
        {
            if (fsm == null) return;
            var strVar = fsm.FsmVariables?.FindFsmString("Password");
            if (strVar != null) strVar.Value = "";
            var lenVar = fsm.FsmVariables?.FindFsmInt("password length");
            if (lenVar != null) lenVar.Value = 0;
        }

        private GameObject BuildCatTerminalScreen(Transform computerSystemTf)
        {
            Transform existing = computerSystemTf.Find(CatTerminalScreenName);
            if (existing != null) return existing.gameObject;

            Transform template = computerSystemTf.Find("ADMIN  KEY ACCEPTED") ?? computerSystemTf.Find("PASSWORD ACCEPTED");
            if (template == null)
            {
                ExpansionCore.Log.Warning("[EstateCatQuest] Could not find Computer System text template to clone.");
                return null;
            }

            var screenGo = Object.Instantiate(template.gameObject, computerSystemTf, false);
            screenGo.name = CatTerminalScreenName;
            screenGo.SetActive(false);

            // Remove vanilla PlayMakerFSM so it stays open until the player dismisses it
            var fsms = screenGo.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++)
                Object.DestroyImmediate(fsms[i]);

            // Locate the cloned TextMeshPro component (e.g. `CORRECT KEY`)
            var tmps = screenGo.GetComponentsInChildren<TextMeshPro>(true);
            if (tmps == null || tmps.Length == 0)
            {
                Object.DestroyImmediate(screenGo);
                return null;
            }

            var tmp = tmps[0];
            for (int i = 1; i < tmps.Length; i++)
                if (tmps[i] != null) tmps[i].gameObject.SetActive(false);

            tmp.gameObject.SetActive(true);
            tmp.margin = Vector4.zero;
            var rt = tmp.GetComponent<RectTransform>();
            if (rt != null)
            {
                // Live-verified center of Blue Prince's CRT monitor bezel in Computer System local space:
                // X = -0.86 (monitor is left of right-hand floppy/dial bezel), Y = +0.15, Z = 9.0974.
                rt.localScale = Vector3.one;
                rt.localPosition = new Vector3(-0.86f, 0.15f, 9.0974f);
                rt.sizeDelta = new Vector2(8.4f, 6.4f);
            }

            tmp.alignment = TextAlignmentOptions.Center;
            tmp.enableWordWrapping = false;
            tmp.overflowMode = TextOverflowModes.Overflow;
            tmp.fontSize = 1.92f;
            tmp.lineSpacing = -6f;

            // Verify glyph coverage in rasteroids SDF and substitute cleanly if any ASCII art glyph is absent
            string body = BuildVerifiedAsciiCatText(tmp.font);
            tmp.text = $"<mspace=0.56em>{body}</mspace>";

            return screenGo;
        }

        private static string BuildVerifiedAsciiCatText(TMP_FontAsset font)
        {
            bool hasBackslash = font == null || font.HasCharacter('\\');
            bool hasSlash = font == null || font.HasCharacter('/');
            bool hasPipe = font == null || font.HasCharacter('|');
            bool hasUnderscore = font == null || font.HasCharacter('_');
            bool hasEquals = font == null || font.HasCharacter('=');

            var sb = new System.Text.StringBuilder(700);
            for (int i = 0; i < AsciiCatLines.Length; i++)
            {
                string line = AsciiCatLines[i];
                for (int j = 0; j < line.Length; j++)
                {
                    char ch = line[j];
                    if (ch == '\\' && !hasBackslash) ch = hasSlash ? '/' : '-';
                    else if (ch == '/' && !hasSlash) ch = '-';
                    else if (ch == '|' && !hasPipe) ch = 'I';
                    else if (ch == '_' && !hasUnderscore) ch = '-';
                    else if (ch == '=' && !hasEquals) ch = '-';
                    else if (ch != ' ' && font != null && !font.HasCharacter(ch)) ch = '-';
                    sb.Append(ch);
                }
                if (i < AsciiCatLines.Length - 1)
                    sb.Append('\n');
            }
            return sb.ToString();
        }

        private void DismissCatTerminalScreen()
        {
            _catTerminalActive = false;
            if (_catTerminalScreenGo != null)
                _catTerminalScreenGo.SetActive(false);

            bool newlyUnlocked = !PermanentUnlockManager.IsUnlocked(EntranceHallCatUnlockId);
            if (newlyUnlocked)
            {
                // Persist immediately so progress is never lost mid-transition
                PermanentUnlockManager.PersistUnlock(EntranceHallCatUnlockId, saveNow: true);

                // Exit Computer System cleanly so player unfreezes from terminal before the Permanent Unlock overlay
                if (_computerSystemFsm != null)
                    _computerSystemFsm.SendEvent("deactivate");

                _pendingUnlockAfterTerminalExit = true;
                _pendingUnlockTriggerAt = Time.unscaledTime + 0.30f;
                ExpansionCore.DebugInfo("[EstateCatQuest] Mantis permanently unlocked! Exiting terminal to play Permanent Unlock sequence.");
            }
            else
            {
                // Already unlocked on a prior run — return cleanly to the Blackbridge prompt or close terminal
                if (_returnPromptGo != null && _computerSystemGo != null && _computerSystemGo.activeInHierarchy)
                {
                    _returnPromptGo.SetActive(true);
                    if (_returnPromptGo == _adminKeyScreenGo)
                    {
                        _adminKeyKbFsm?.SendEvent("activate");
                    }
                }
                else if (_computerSystemFsm != null)
                {
                    _computerSystemFsm.SendEvent("deactivate");
                }
            }
        }

        private void FireEntranceHallCatPermanentUnlock()
        {
            PermanentUnlockManager.TriggerUnlock(
                EntranceHallCatUnlockId,
                preFadeAnimDelay: 0.35f,
                cameraLookTarget: null,
                onCompleted: () =>
                {
                    ActivateEntranceHallCatAndDice(allowImmediateDiceSpawn: true);
                },
                forceReplayEvenIfUnlocked: true);
        }

        // ====================================================================
        // 5. Permanent Unlock Benefit: Entrance Hall Cat (`Crow_2`) + 2 Ivory Dice
        // ====================================================================
        private void ActivateEntranceHallCatAndDice(bool allowImmediateDiceSpawn)
        {
            var ehGo = ExpansionSceneCache.GetEntranceHall();
            if (ehGo == null) return;

            Transform ehRoot = ehGo.transform;

            // 1. Activate the unused vanilla Entrance Hall cat (`ROOMS/Entrance Hall/_GAMEPLAY/Cat Spawn/Crow_2`)
            if (!_entranceCatActivatedToday)
            {
                Transform crow2Tf = ehRoot.Find("_GAMEPLAY/Cat Spawn/Crow_2");
                if (crow2Tf != null)
                {
                    var catCtrl = crow2Tf.GetComponent<CatController>() ?? crow2Tf.GetComponentInChildren<CatController>(true);
                    if (catCtrl != null)
                        catCtrl.DisablePetOnStart = false;

                    crow2Tf.gameObject.SetActive(true);

                    if (catCtrl != null)
                    {
                        try { catCtrl.EnablePetTrigger(); }
                        catch { /* ignore if pet trigger not wired */ }
                    }
                    Transform petTriggerTf = crow2Tf.Find("Arm_Cat/root_bone/Spine_base/spine_02/spine_03/spine_04/spine_05/neck/head/Pet trigger");
                    if (petTriggerTf != null && !petTriggerTf.gameObject.activeSelf)
                        petTriggerTf.gameObject.SetActive(true);

                    _entranceCatActivatedToday = true;
                    ExpansionCore.DebugInfo("[EstateCatQuest] Activated Entrance Hall cat (Crow_2) for today.");
                }
            }

            // 2. Spawn 2 physical vanilla Ivory Dice on the Entrance Hall round marble table
            if (allowImmediateDiceSpawn && !_morningDiceSpawnedToday)
            {
                Transform gameplayTf = ehRoot.Find("_GAMEPLAY") ?? ehRoot;
                if (gameplayTf.Find(EntranceDiceInstanceName) != null)
                {
                    _morningDiceSpawnedToday = true;
                    return;
                }

                GameObject dicePrefab = _cachedIvoryDicePrefab ?? ResolveIvoryDicePrefab();
                if (dicePrefab == null) return;

                // Live-verified Entrance Hall round marble tabletop visual surface sits at Y = 1.087m.
                // North (+Z) semicircle holds Travel Mementos; South-West (-X, -Z) holds Entrance Letter / Allowance / Anne's Reddington letter.
                // Place Mantis's 2 Ivory Dice in the open South-East (+X, -Z) clearing right beside where Mantis perches on the table!
                Vector3 tableCenter = ResolveEntranceTableWorldCenter(ehRoot);
                Vector3 spawnWorldPos = new Vector3(tableCenter.x + 0.36f, ehRoot.position.y + 1.092f, tableCenter.z - 0.34f);

                var diceGo = Object.Instantiate(dicePrefab, spawnWorldPos, Quaternion.Euler(0f, 34f, 0f), gameplayTf);
                diceGo.name = EntranceDiceInstanceName;
                diceGo.SetActive(true);

                _morningDiceSpawnedToday = true;
                ExpansionCore.DebugInfo($"[EstateCatQuest] Mantis placed 2 Ivory Dice on the Entrance Hall table at {spawnWorldPos}.");
            }
        }

        private static Vector3 ResolveEntranceTableWorldCenter(Transform ehRoot)
        {
            // Match TravelMementoDisplay's live-verified Entrance Hall table center anchor
            Transform vase = ehRoot.Find("_GAMEPLAY/VASES") ?? ehRoot.Find("_GAMEPLAY/ENTRANCE LETTER - doc");
            if (vase != null)
            {
                // Center table in Entrance Hall is at room origin (35, 0, 15) in world space
                // Note: Entrance Hall root sits at (30, 0, 10) or (35, 0, 15); verify via center Table Light!
                Transform tableLight = ehRoot.Find("_Lights/C - Table Light");
                if (tableLight != null)
                    return new Vector3(tableLight.position.x, ehRoot.position.y, tableLight.position.z);
            }
            return new Vector3(ehRoot.position.x, ehRoot.position.y, ehRoot.position.z);
        }

        private static GameObject ResolveIvoryDicePrefab()
        {
            if (_cachedIvoryDicePrefab != null) return _cachedIvoryDicePrefab;
            float now = Time.unscaledTime;
            if (now < _nextIvoryDiceRetryAt) return null;
            _nextIvoryDiceRetryAt = now + 5.0f;

            try
            {
                var allGos = Resources.FindObjectsOfTypeAll<GameObject>(); // perf-ok: one-shot process cache with 5s retry backoff until found
                for (int i = 0; i < allGos.Length; i++)
                {
                    var go = allGos[i];
                    if (go == null) continue;
                    if (!string.Equals(go.name, "IVORY DICE", StringComparison.Ordinal)) continue;
                    // Prefer the canonical sharedassets2 pickup prefab (non-scene asset carrying PlayMakerFSM + BoxCollider)
                    if (go.scene.IsValid()) continue;
                    if (go.GetComponent<PlayMakerFSM>() != null && go.GetComponent<BoxCollider>() != null)
                    {
                        _cachedIvoryDicePrefab = go;
                        ExpansionCore.DebugInfo("[EstateCatQuest] Resolved canonical vanilla 'IVORY DICE' pickup prefab.");
                        return _cachedIvoryDicePrefab;
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[EstateCatQuest] Failed resolving IVORY DICE prefab: {ex.Message}");
            }
            return null;
        }

        // ====================================================================
        // Debug / Testing Coordinator Helpers
        // ====================================================================
#if DEBUG
        public static void DebugArmBedroomCatNow()
        {
            ArmBedroomCatFromPurpleMoraJai(showBottomMessage: true);
        }

        public static void DebugDropBedroomLetterNow()
        {
            if (_instance == null) return;
            if (_instance._bedroomRootTf == null)
                _instance.TryBindBedroomCat();
            if (_instance._bedroomRootTf == null || _instance._bedroomCatRootBone == null)
            {
                GameBridge.ShowMessage("[Debug] Draft Bedroom first to drop Anne's cat letter.", 3.0f);
                return;
            }
            if (_instance._bedroomCatAnim != null)
            {
                _instance._bedroomCatAnim.speed = 1f;
                var st = _instance._bedroomCatAnim.GetCurrentAnimatorStateInfo(0);
                _instance._bedroomCatAnim.Play(st.fullPathHash, 0, 0.98f);
                _instance._bedroomCatAnim.Update(0.05f);
            }
            _instance.SpawnFallingCrumpledLetter();
        }

        public static void DebugShowMantCTerminalScreen()
        {
            if (_instance == null) return;
            _instance.CacheComputerSystemRefs();
            if (_instance._computerSystemGo == null) return;
            if (!_instance._computerSystemGo.activeSelf)
                _instance._computerSystemGo.SetActive(true);
            _instance.ShowCatTerminalScreen(null);
        }

        public static void DebugDismissMantCTerminalScreen()
        {
            if (_instance == null || !_instance._catTerminalActive) return;
            _instance.DismissCatTerminalScreen();
        }

        public static void DebugResetUnlockStateForPlaytest()
        {
            PermanentUnlockManager.SetUnlockedForDebug(EntranceHallCatUnlockId, false, saveNow: true);
            ExpansionSaveState.Current.EntranceHallCatUnlocked = false;
            ExpansionSaveState.Save();
        }

        public static void DebugToggleEntranceHallCatUnlock()
        {
            bool cur = PermanentUnlockManager.IsUnlocked(EntranceHallCatUnlockId);
            PermanentUnlockManager.SetUnlockedForDebug(EntranceHallCatUnlockId, !cur, saveNow: true);
            ExpansionSaveState.Current.EntranceHallCatUnlocked = !cur;
            ExpansionSaveState.Save();
            if (!cur && _instance != null)
            {
                _instance._entranceCatActivatedToday = false;
                _instance._morningDiceSpawnedToday = false;
                _instance.ActivateEntranceHallCatAndDice(allowImmediateDiceSpawn: true);
            }
            GameBridge.ShowMessage($"[Debug] Entrance Hall Cat (Mantis) unlock: {(!cur ? "UNLOCKED" : "LOCKED")}.", 3.0f);
        }
#endif
    }
}
