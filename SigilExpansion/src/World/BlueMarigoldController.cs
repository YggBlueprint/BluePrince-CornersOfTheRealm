using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using BluePrinceRooms;
using Il2Cpp;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Rendering;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// Implements "The Blue Marigold" — a quiet late-game Campsite secret & Blue Tents piggyback Permanent Unlock.
    ///
    /// Trigger Prerequisites (all 4 required; appears quietly with zero banner/toast):
    ///   1. Purchased the Blue Tents (`Global Persitent Manager` bool `"blue tents" == true`)
    ///   2. Ascended the Throne Room (`Global Persitent Manager` int `"ascend" >= 100`)
    ///   3. Defeated the Red Rook (`ExpandedChessManager.IsRedPieceShattered("RedRook")`)
    ///   4. Read Mary's East Garden hedge maze letter (`ExpansionSaveState.Current.EastGardenMaryLetterRead`)
    ///
    /// When met, a single living Blue Marigold (lifted whole with its roots) rests quietly on the pillow
    /// (`Standard Pillow Grey`) inside `Blue Tent 2` (the left/empty second Blue Tent).
    /// Interacting with it triggers the canonical 6-step Permanent Unlock sequence, upgrades the vanilla
    /// `Blue Tents` Blueprint Menu icon & inspect description (matching Gardener's Graft on West Gate Path),
    /// and permanently adds +3 base Luck (`/__SYSTEM/Luck Calculator` `luck` int — exact match to holding the
    /// Lucky Rabbit's Foot, stacking cleanly if you also carry the Rabbit's Foot).
    /// </summary>
    public sealed class BlueMarigoldController : IExpansionModule
    {
        public string Name => "The Blue Marigold";
        public int Priority => 65;

        public const string UnlockId = "blue_marigold";
        public const int PermanentLuckBonus = 3; // Verified exact Lucky Rabbit's Foot `+3` IntAdd in /__SYSTEM/Luck Calculator

        private const string MarigoldObjRes = "BluePrinceExpansion.Props.blue_tent_marigold.obj";
        private const string UnlockArtRes = "blue_marigold_art.png";
        private const string UpgradedBlueTentsIconRes = "blue_tents_marigold_icon.png";

        private const string BlueTentsRelPath = "EAST SECTOR/_CAMPSITE/CAMPSITE SOUTH CULL/_GAMEPLAY/TENT SWAP/Blue Tents";
        private const string BlueTent2RelPath = BlueTentsRelPath + "/Blue Tent 2";
        private const string BlueTent2PillowRelPath = BlueTent2RelPath + "/Standard Pillow Grey";

        // Verified live fallback bounds for Blue Tent 2 / Standard Pillow Grey (top Y = -7.561)
        private static readonly Vector3 PillowTopFallbackPos = new Vector3(142.615f, -7.568f, -13.421f);

        private sealed class RawMeshPayload
        {
            public float[] Verts;
            public float[] Normals;
            public float[] Uv1;
            public int[][] SubTris;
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

        private sealed class BlueTentsIconBackup
        {
            public Transform IconTf;
            public MeshRenderer OriginalRenderer;
            public Mesh OriginalMesh;
            public GameObject UpgradedChildGo;
        }

        private static BlueMarigoldController _instance;

        // Cross-day persistent GPU caches (once per process)
        private static Task<RawMeshPayload> _parseTask;
        private static UploadedMesh _cachedMarigold;
        private static Material _cachedBequestMaster;
        private static Material _cachedOutlineMat;
        private static Material _cachedIconMat;
        private static readonly Dictionary<string, Material> _matCache = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);

        // Per-day scene objects & caches
        private GameObject _marigoldGo;
        private BoxCollider _marigoldCollider;
        private Transform _blueTent2Tf;
        private Transform _pillowTf;
        private PlayMakerFSM _cachedLuckFsm;
        private readonly List<BlueTentsIconBackup> _blueTentsIcons = new List<BlueTentsIconBackup>(3);
        private TMP_Text _blueTentsDescTmp;
        private string _blueTentsDescOrig;

        private bool _parseQueuedToday;
        private float _parseReadyTime;
        private float _nextSlowSyncAt;
        private bool _uiSyncedForState;
        private bool _lastUiSyncedUnlocked;
        private bool _luckAppliedToday;
#if DEBUG
        private bool _debugForceShow;
#endif
        private float _preFadePulseElapsed = -1f;
        private Light _preFadeBloomLight;
        private Vector3 _marigoldBaseScale = Vector3.one;

        public static bool IsUnlocked => PermanentUnlockManager.IsUnlocked(UnlockId);

        internal static void CaptureQuickSave(QuickSave.WorldAndRoomsQuickSaveData dst)
        {
            if (dst == null || _instance == null) return;
            dst.BlueMarigoldLuckAppliedToday = _instance._luckAppliedToday;
        }

        internal static void RestoreQuickSave(QuickSave.WorldAndRoomsQuickSaveData src)
        {
            if (src == null || _instance == null) return;
            // QuickSave's SystemStateManager already restored /__SYSTEM/Luck Calculator.
            // Preserving _luckAppliedToday prevents adding another +3 Luck on every QuickLoad!
            _instance._luckAppliedToday = src.BlueMarigoldLuckAppliedToday;
            _instance._uiSyncedForState = false;
            _instance._nextSlowSyncAt = 0f;
        }

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;

            PermanentUnlockManager.Register(new PermanentUnlockDefinition
            {
                Id = UnlockId,
                Eyebrow = "THE",
                Title = "Blue Marigold",
                UnlockedLine1 = "HAS BEEN <b><size=128%>PERMANENTLY</size></b> UNLOCKED",
                UnlockedLine2 = "AND ADDED TO YOUR CAMPSITE.",
                BenefitDescription = "A blue marigold, lifted whole with its roots,\n rests upon the pillow of the second tent,\n permanently increasing your Luck.",
                ArtResourceName = UnlockArtRes,
                IconResourceName = UpgradedBlueTentsIconRes,
                UnlockAudioClipName = "Flames of Blue 3",
                HideFromBlueprintStrip = true,
                OnUnlockedPersisted = () =>
                {
                    if (_instance != null)
                    {
                        _instance._uiSyncedForState = false;
                        _instance.EnsurePermanentLuckApplied(shouldHaveBonus: true);
                    }
                }
            });
        }

        public void OnNewDay(int dayNumber)
        {
            try
            {
                if (_marigoldGo != null) Object.Destroy(_marigoldGo);
                _marigoldGo = null;
                _marigoldCollider = null;
                _blueTent2Tf = null;
                _pillowTf = null;
                _cachedLuckFsm = null;
                _blueTentsIcons.Clear();
                _blueTentsDescTmp = null;
                _blueTentsDescOrig = null;

                _parseQueuedToday = false;
                _parseReadyTime = Time.unscaledTime + 2.25f;
                _nextSlowSyncAt = Time.unscaledTime + 2.40f;
                _uiSyncedForState = false;
                _lastUiSyncedUnlocked = false;
                _luckAppliedToday = false;
#if DEBUG
                _debugForceShow = false;
#endif
                _preFadePulseElapsed = -1f;
                _preFadeBloomLight = null;

                EnsureNativeMaterialsCached();
                CacheLuckCalculatorFsm();
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[BlueMarigold] OnNewDay error: {ex.Message}");
            }
        }

        public void OnUpdate()
        {
            if (GridManager.Instance == null || BluePrinceFramework.Persistence.QuickSaveRuntimeGate.IsQuickLoadActive) return;

            float now = Time.unscaledTime;

            try
            {
                if (_preFadePulseElapsed >= 0f)
                    TickPreFadeBloomPulse(Mathf.Min(Time.unscaledDeltaTime, 0.05f));

                bool unlocked = IsUnlocked;

                // 1. Slow ~0.4 Hz sync: prerequisites, campsite spawn, Blueprint Menu piggyback & daily +3 Luck
                if (now >= _nextSlowSyncAt)
                {
                    _nextSlowSyncAt = now + 2.25f;

                    if (unlocked && !_luckAppliedToday)
                        EnsurePermanentLuckApplied(shouldHaveBonus: true);

                    if (!_uiSyncedForState || _lastUiSyncedUnlocked != unlocked)
                    {
                        if (unlocked || _blueTentsIcons.Count > 0)
                            SyncBlueTentsBlueprintUi(unlocked);
                    }

#if DEBUG
                    bool shouldAppear = unlocked || _debugForceShow || AreAllPrerequisitesMet();
#else
                    bool shouldAppear = unlocked || AreAllPrerequisitesMet();
#endif
                    if (shouldAppear)
                    {
                        if (!_parseQueuedToday && now >= _parseReadyTime)
                        {
                            _parseQueuedToday = true;
                            EnsureParseStarted();
                        }
                        TryEnsureCampsiteMarigoldSynced(shouldAppear);
                    }
                    else if (_marigoldGo != null && _marigoldGo.activeSelf)
                    {
                        _marigoldGo.SetActive(false);
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[BlueMarigold] OnUpdate error: {ex.Message}");
            }
        }


        // ====================================================================
        // Prerequisites (All 4 Verified Ground-Truth Conditions)
        // ====================================================================
        public static bool HasPurchasedBlueTents()
        {
            var fsm = ExpansionSceneCache.GetPersistentFsm();
            var b = fsm?.FsmVariables?.FindFsmBool("blue tents");
            return b != null && b.Value;
        }

        public static bool HasAscendedThrone()
        {
            var fsm = ExpansionSceneCache.GetPersistentFsm();
            var v = fsm?.FsmVariables?.FindFsmInt("ascend");
            return v != null && v.Value >= 100;
        }

        public static bool HasDefeatedRedRook()
        {
            return Chess.ExpandedChessManager.IsRedPieceShattered(Chess.ExpandedChessManager.TrialRedRook);
        }

        public static bool HasReadMaryHedgeMazeLetter()
        {
            return ExpansionSaveState.Current != null && ExpansionSaveState.Current.EastGardenMaryLetterRead;
        }

        public static bool AreAllPrerequisitesMet()
        {
            return HasPurchasedBlueTents()
                && HasAscendedThrone()
                && HasDefeatedRedRook()
                && HasReadMaryHedgeMazeLetter();
        }

        // ====================================================================
        // Debug & Verification Helpers
        // ====================================================================
#if DEBUG
        public static void DebugWarpToBlueTent2(bool forceVisible = true)
        {
            var inst = _instance;
            if (inst == null) return;

            BluePrinceFramework.Player.PlayerControlService.EnsureSurfaceWorldReady();

            // Make sure Blue Tents campsite sector is active for inspection even on saves without Blue Tents purchased
            var terrain = ExpansionSceneCache.GetTerrainRoot() ?? GameBridge.FindSceneObject("/TERRAIN");
            if (terrain != null)
            {
                var eastSec = terrain.transform.Find("EAST SECTOR");
                if (eastSec != null && !eastSec.gameObject.activeSelf) eastSec.gameObject.SetActive(true);
                var camp = terrain.transform.Find("EAST SECTOR/_CAMPSITE");
                if (camp != null && !camp.gameObject.activeSelf) camp.gameObject.SetActive(true);
                var southCull = terrain.transform.Find("EAST SECTOR/_CAMPSITE/CAMPSITE SOUTH CULL");
                if (southCull != null && !southCull.gameObject.activeSelf) southCull.gameObject.SetActive(true);
                var blueTents = terrain.transform.Find(BlueTentsRelPath);
                if (blueTents != null && !blueTents.gameObject.activeSelf) blueTents.gameObject.SetActive(true);
                var orangeTent = terrain.transform.Find("EAST SECTOR/_CAMPSITE/CAMPSITE SOUTH CULL/_GAMEPLAY/TENT SWAP/Orange Tent");
                if (orangeTent != null && orangeTent.gameObject.activeSelf) orangeTent.gameObject.SetActive(false);
            }

            if (forceVisible)
            {
                inst._debugForceShow = true;
                EnsureParseStarted();
                inst._nextSlowSyncAt = 0f;
                inst.TryEnsureCampsiteMarigoldSynced(true);
            }

            // Warp player cleanly centered in front of Blue Tent 2's open doorway facing the pillow!
            Vector3 pillowPos = inst.GetPillowWorldTopPos();
            Vector3 standPos = new Vector3(141.85f, -6.90f, -11.45f);
            Vector3 toPillow = pillowPos - (standPos + new Vector3(0f, 0.65f, 0f));
            float yaw = Mathf.Atan2(toPillow.x, toPillow.z) * Mathf.Rad2Deg;
            float pitch = Mathf.Clamp(-Mathf.Atan2(toPillow.y, new Vector2(toPillow.x, toPillow.z).magnitude) * Mathf.Rad2Deg, -35f, 45f);

            var player = ExpansionSceneCache.GetPlayerObject();
            if (player != null)
            {
                var fpc = player.GetComponent<FirstPersonController>();
                var cc = player.GetComponent<CharacterController>();
                if (fpc != null) fpc.enabled = false;
                if (cc != null) cc.enabled = false;

                player.transform.position = standPos;
                player.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
                var cam = Camera.main;
                if (cam != null)
                {
                    cam.transform.localRotation = Quaternion.Euler(pitch, 0f, 0f);
                    if (fpc != null)
                    {
                        try { fpc.m_MouseLook?.Init(player.transform, cam.transform); }
                        catch { /* ignore */ }
                    }
                }

                if (cc != null) cc.enabled = true;
                if (fpc != null) fpc.enabled = true;
            }
        }

        public static void DebugSetUnlocked(bool unlocked, bool playCutscene = false)
        {
            var inst = _instance;
            if (inst == null) return;

            if (unlocked && playCutscene)
            {
                PermanentUnlockManager.SetUnlockedForDebug(UnlockId, false, saveNow: false);
                inst._debugForceShow = true;
                EnsureParseStarted();
                inst.TryEnsureCampsiteMarigoldSynced(true);
                inst.TriggerMarigoldUnlock();
                return;
            }

            PermanentUnlockManager.SetUnlockedForDebug(UnlockId, unlocked, saveNow: true);
            inst._uiSyncedForState = false;
            inst.SyncBlueTentsBlueprintUi(unlocked);
            inst.EnsurePermanentLuckApplied(shouldHaveBonus: unlocked);
            inst._nextSlowSyncAt = 0f;
            if (!unlocked)
            {
                inst._debugForceShow = false;
                if (inst._marigoldGo != null && !AreAllPrerequisitesMet())
                    inst._marigoldGo.SetActive(false);
            }
            ExpansionCore.DebugInfo($"[BlueMarigold] Debug unlocked state -> {unlocked}.");
        }

        public static string DebugGetStatus()
        {
            var inst = _instance;
            if (inst == null) return "BlueMarigold: no instance";
            int curLuck = ReadLuckCalculatorBaseLuck();
            return $"unlocked={IsUnlocked} prereqs(blueTents={HasPurchasedBlueTents()},throne={HasAscendedThrone()},redRook={HasDefeatedRedRook()},maryLetter={HasReadMaryHedgeMazeLetter()}) " +
                   $"marigoldActive={inst._marigoldGo != null && inst._marigoldGo.activeInHierarchy} " +
                   $"uiSynced={inst._uiSyncedForState}({inst._blueTentsIcons.Count} icons,desc={inst._blueTentsDescTmp != null}) " +
                   $"luckApplied={inst._luckAppliedToday} baseLuck={curLuck}";
        }
#endif

        // ====================================================================
        // Campsite Blue Tent 2 Pillow Prop & Interaction
        // ====================================================================
        private void TryEnsureCampsiteMarigoldSynced(bool shouldAppear)
        {
            if (_blueTent2Tf == null || _pillowTf == null)
            {
                var terrain = ExpansionSceneCache.GetTerrainRoot();
                if (terrain != null)
                {
                    if (_blueTent2Tf == null)
                        _blueTent2Tf = terrain.transform.Find(BlueTent2RelPath);
                    if (_pillowTf == null)
                        _pillowTf = terrain.transform.Find(BlueTent2PillowRelPath);
                }
            }

            bool tentActive = _blueTent2Tf != null && _blueTent2Tf.gameObject.activeInHierarchy;
            if (!shouldAppear || !tentActive)
            {
                if (_marigoldGo != null && _marigoldGo.activeSelf)
                    _marigoldGo.SetActive(false);
                return;
            }

            if (_marigoldGo == null)
            {
                if (!TryEnsureMeshReady()) return;
                BuildMarigoldProp();
            }

            if (_marigoldGo != null)
            {
                // Keep synced to the pillow's true world top surface (never parented under Blue Tent 2's negative X scale!)
                _marigoldGo.transform.position = GetPillowWorldTopPos();
                if (!_marigoldGo.activeSelf)
                    _marigoldGo.SetActive(true);
                if (_marigoldCollider != null)
                    _marigoldCollider.enabled = !IsUnlocked;
            }
        }

        private Vector3 GetPillowWorldTopPos()
        {
            if (_pillowTf != null)
            {
                var mr = _pillowTf.GetComponent<MeshRenderer>();
                if (mr != null && mr.bounds.size.sqrMagnitude > 0.01f)
                {
                    var b = mr.bounds;
                    // Rest flush into the visible doorway-facing crown of the pillow (shifted slightly SW away from the right tent flap!)
                    return new Vector3(b.center.x + 0.08f, b.max.y - 0.010f, b.center.z + 0.06f);
                }
                return _pillowTf.position + new Vector3(0.08f, 0.13f, 0.06f);
            }
            return PillowTopFallbackPos + new Vector3(0.08f, 0f, 0.06f);
        }

        private void BuildMarigoldProp()
        {
            if (_cachedMarigold == null || _cachedBequestMaster == null) return;

            int lightLayer = LayerMask.NameToLayer("Light Layer 3"); // matches Standard Pillow Grey inside Blue Tent 2!
            if (lightLayer < 0) lightLayer = LayerMask.NameToLayer("Light Layer 1");
            if (lightLayer < 0) lightLayer = 0;
            int noLightLayer = LayerMask.NameToLayer("NO LIGHT");
            if (noLightLayer < 0) noLightLayer = 0;

            var go = new GameObject("CotR_BlueTent2_BlueMarigold");
            go.transform.position = GetPillowWorldTopPos();
            // Angled gracefully across the pillow so the cobalt bloom, leaves, and roots all read cleanly from the doorway
            go.transform.rotation = Quaternion.Euler(2f, -62f, 0f);
            go.transform.localScale = new Vector3(1.12f, 1.12f, 1.12f);
            go.layer = 10; // Clickable layer for interaction raycast

            // Visual mesh child on Light Layer 3 so tent lantern illuminates it cleanly!
            var visGo = new GameObject("MarigoldMesh");
            visGo.transform.SetParent(go.transform, false);
            visGo.layer = lightLayer;

            var mf = visGo.AddComponent<MeshFilter>();
            mf.sharedMesh = _cachedMarigold.MainMesh;

            var mr = visGo.AddComponent<MeshRenderer>();
            var mats = new Material[_cachedMarigold.Groups.Count];
            for (int i = 0; i < _cachedMarigold.Groups.Count; i++)
                mats[i] = GetOrCreateMaterial(_cachedMarigold.Groups[i]);
            mr.sharedMaterials = mats;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = true;

            if (_cachedMarigold.HullMesh != null && _cachedOutlineMat != null)
            {
                var hullGo = new GameObject("OUT_BlueMarigold");
                hullGo.transform.SetParent(visGo.transform, false);
                hullGo.layer = noLightLayer;
                var hmf = hullGo.AddComponent<MeshFilter>();
                hmf.sharedMesh = _cachedMarigold.HullMesh;
                var hmr = hullGo.AddComponent<MeshRenderer>();
                hmr.sharedMaterial = _cachedOutlineMat;
                hmr.shadowCastingMode = ShadowCastingMode.Off;
                hmr.receiveShadows = false;
            }

            _marigoldCollider = go.AddComponent<BoxCollider>();
            _marigoldCollider.center = new Vector3(0f, 0.08f, 0f);
            _marigoldCollider.size = new Vector3(0.28f, 0.18f, 0.46f);
            _marigoldCollider.isTrigger = true;
            _marigoldCollider.enabled = !IsUnlocked;

            BluePrinceFramework.Interaction.WorldInteractionService.Instance.Register(
                new BluePrinceFramework.Interaction.DelegateWorldInteractable(
                    _marigoldCollider,
                    maxDistance: 3.8f,
                    onClick: TriggerMarigoldUnlock,
                    canInteract: () => !IsUnlocked,
                    allowKeyE: true));

            _marigoldGo = go;
            _marigoldBaseScale = go.transform.localScale;
            ExpansionCore.DebugInfo($"[BlueMarigold] Spawned rooted Blue Marigold on Blue Tent 2 pillow at {go.transform.position}.");
        }

        private void TriggerMarigoldUnlock()
        {
            Vector3 lookTarget = _marigoldGo != null ? _marigoldGo.transform.position + new Vector3(0f, 0.06f, 0f) : PillowTopFallbackPos;
            bool started = PermanentUnlockManager.TriggerUnlock(
                UnlockId,
                preFadeAnimDelay: 0.70f,
                cameraLookTarget: lookTarget,
                onCompleted: () =>
                {
                    if (_marigoldCollider != null) _marigoldCollider.enabled = false;
                    SyncBlueTentsBlueprintUi(true);
                },
                forceReplayEvenIfUnlocked: false);

            if (started)
            {
                StartPreFadeBloomPulse(lookTarget);
                _uiSyncedForState = false;
                EnsurePermanentLuckApplied(shouldHaveBonus: true);
                SyncBlueTentsBlueprintUi(true);
                ExpansionCore.DebugInfo("[BlueMarigold] Triggered Permanent Unlock sequence from Blue Tent 2 pillow!");
            }
        }

        private void StartPreFadeBloomPulse(Vector3 worldPos)
        {
            _preFadePulseElapsed = 0f;
            ExpansionAudioService.PlayOneShot3D("Shrine_Coin_Mix_Reverb_1", worldPos, 0.38f, 1.12f, maxDist: 12f, bus: MixerBus.Gameplay);
            ExpansionAudioService.PlayOneShot3D("Glassysoft 1", worldPos, 0.34f, 1.22f, maxDist: 10f, bus: MixerBus.Gameplay);

            if (_marigoldGo != null && _preFadeBloomLight == null)
            {
                var lGo = new GameObject("CotR_MarigoldBloomLight");
                lGo.transform.SetParent(_marigoldGo.transform, false);
                lGo.transform.localPosition = new Vector3(0f, 0.14f, 0f);
                _preFadeBloomLight = lGo.AddComponent<Light>();
                _preFadeBloomLight.type = LightType.Point;
                _preFadeBloomLight.color = new Color(0.28f, 0.64f, 1.00f, 1f);
                _preFadeBloomLight.range = 1.65f;
                _preFadeBloomLight.intensity = 0f;
                _preFadeBloomLight.shadows = LightShadows.None;
            }
        }

        private void TickPreFadeBloomPulse(float dt)
        {
            _preFadePulseElapsed += dt;
            const float totalDur = 0.85f;
            float u = Mathf.Clamp01(_preFadePulseElapsed / totalDur);
            float bell = Mathf.Sin(u * Mathf.PI);

            if (_preFadeBloomLight != null)
                _preFadeBloomLight.intensity = 1.55f * bell;

            if (_marigoldGo != null)
                _marigoldGo.transform.localScale = _marigoldBaseScale * (1.0f + 0.14f * bell);

            if (u >= 1f)
            {
                _preFadePulseElapsed = -1f;
                if (_marigoldGo != null)
                    _marigoldGo.transform.localScale = _marigoldBaseScale;
                if (_preFadeBloomLight != null)
                {
                    Object.Destroy(_preFadeBloomLight.gameObject);
                    _preFadeBloomLight = null;
                }
            }
        }

        // ====================================================================
        // Permanent +3 Base Luck (`/__SYSTEM/Luck Calculator` — Exact Rabbit's Foot Bonus)
        // ====================================================================
        private void CacheLuckCalculatorFsm()
        {
            if (_cachedLuckFsm != null) return;
            var luckGo = GameObject.Find("/__SYSTEM/Luck Calculator");
            if (luckGo != null)
                _cachedLuckFsm = luckGo.GetComponent<PlayMakerFSM>();
        }

        private PlayMakerFSM GetLuckCalculatorFsm()
        {
            if (_cachedLuckFsm == null)
            {
                var luckGo = GameObject.Find("/__SYSTEM/Luck Calculator"); // perf-ok: gated by 2.25s slow tick and cached once per day
                if (luckGo != null)
                    _cachedLuckFsm = luckGo.GetComponent<PlayMakerFSM>();
            }
            return _cachedLuckFsm;
        }

        private void EnsurePermanentLuckApplied(bool shouldHaveBonus)
        {
            try
            {
                var fsm = GetLuckCalculatorFsm();
                if (fsm == null || fsm.FsmVariables == null) return;
                var luckVar = fsm.FsmVariables.FindFsmInt("luck");
                if (luckVar == null)
                {
                    var ints = fsm.FsmVariables.IntVariables;
                    if (ints != null)
                    {
                        for (int i = 0; i < ints.Length; i++)
                        {
                            if (ints[i] != null && string.Equals(ints[i].Name, "luck", StringComparison.OrdinalIgnoreCase))
                            {
                                luckVar = ints[i];
                                break;
                            }
                        }
                    }
                }
                if (luckVar == null) return;

                if (shouldHaveBonus && !_luckAppliedToday)
                {
                    luckVar.Value += PermanentLuckBonus;
                    _luckAppliedToday = true;
                    ExpansionCore.DebugInfo($"[BlueMarigold] Applied permanent +{PermanentLuckBonus} base Luck -> Luck Calculator 'luck' = {luckVar.Value}.");
                }
                else if (!shouldHaveBonus && _luckAppliedToday)
                {
                    luckVar.Value = Math.Max(0, luckVar.Value - PermanentLuckBonus);
                    _luckAppliedToday = false;
#if DEBUG
                    ExpansionCore.DebugInfo($"[BlueMarigold] Reverted debug +{PermanentLuckBonus} base Luck -> Luck Calculator 'luck' = {luckVar.Value}.");
#endif
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[BlueMarigold] EnsurePermanentLuckApplied error: {ex.Message}");
            }
        }

        private static int ReadLuckCalculatorBaseLuck()
        {
            var fsm = _instance != null ? _instance.GetLuckCalculatorFsm() : null;
            var luckVar = fsm?.FsmVariables?.FindFsmInt("luck");
            return luckVar != null ? luckVar.Value : -1;
        }

        // ====================================================================
        // Blueprint (Tab) Menu Piggyback on Vanilla `Blue Tents` (Icon + Inspect Text)
        // ====================================================================
        private void SyncBlueTentsBlueprintUi(bool unlocked)
        {
            try
            {
                var uiCam = GameBridge.FindSceneObject("UI OVERLAY CAM");
                if (uiCam == null) return;

                var bpRoot = uiCam.transform.Find("MENU/Blue Print ");
                if (bpRoot == null) return;

                // A. Upgrade Blue Tents Icon across all 3 vanilla Permanent Additions layouts (4, 5, 6)
                if (_blueTentsIcons.Count == 0)
                {
                    var permRoot = bpRoot.Find("PERMANENT ADDITIONS");
                    if (permRoot != null)
                    {
                        string[] layouts = { "4", "5", "6" };
                        for (int i = 0; i < layouts.Length; i++)
                        {
                            var iconTf = permRoot.Find($"{layouts[i]}/Blue Tents Icon");
                            if (iconTf == null) continue;
                            var mf = iconTf.GetComponent<MeshFilter>();
                            var mr = iconTf.GetComponent<MeshRenderer>();
                            if (mf == null || mr == null || mf.sharedMesh == null) continue;

                            _blueTentsIcons.Add(new BlueTentsIconBackup
                            {
                                IconTf = iconTf,
                                OriginalRenderer = mr,
                                OriginalMesh = mf.sharedMesh
                            });
                        }
                    }
                }

                Texture2D upgradedTex = unlocked ? NativeBlueprintUi.LoadEmbeddedPermanentUnlockPng(UpgradedBlueTentsIconRes) : null;
                if (unlocked && upgradedTex != null)
                {
                    upgradedTex.wrapMode = TextureWrapMode.Clamp;
                    upgradedTex.filterMode = FilterMode.Bilinear;
                }

                for (int i = 0; i < _blueTentsIcons.Count; i++)
                {
                    var slot = _blueTentsIcons[i];
                    if (slot.IconTf == null || slot.OriginalRenderer == null) continue;

                    if (unlocked && upgradedTex != null)
                    {
                        if (slot.UpgradedChildGo == null)
                        {
                            var existing = slot.IconTf.Find("CotR_BlueTentsMarigoldVisual");
                            if (existing != null)
                            {
                                slot.UpgradedChildGo = existing.gameObject;
                            }
                            else
                            {
                                var childGo = new GameObject("CotR_BlueTentsMarigoldVisual");
                                childGo.transform.SetParent(slot.IconTf, false);
                                childGo.transform.localPosition = Vector3.zero;
                                childGo.transform.localRotation = Quaternion.identity;
                                childGo.transform.localScale = Vector3.one;
                                childGo.layer = slot.IconTf.gameObject.layer;

                                var cmf = childGo.AddComponent<MeshFilter>();
                                cmf.sharedMesh = CloneMeshWithFullUv01(slot.OriginalMesh);
                                var cmr = childGo.AddComponent<MeshRenderer>();
                                cmr.sharedMaterial = GetOrCreateBlueTentsIconMaterial(slot.OriginalRenderer.sharedMaterial, upgradedTex);
                                cmr.shadowCastingMode = ShadowCastingMode.Off;
                                cmr.receiveShadows = false;

                                slot.UpgradedChildGo = childGo;
                            }
                        }

                        if (slot.UpgradedChildGo != null) slot.UpgradedChildGo.SetActive(true);
                        slot.OriginalRenderer.enabled = false;
                    }
                    else
                    {
                        if (slot.UpgradedChildGo != null) slot.UpgradedChildGo.SetActive(false);
                        slot.OriginalRenderer.enabled = true;
                    }
                }

                // B. Append The Blue Marigold body prose onto vanilla BLUE TENTS inspect card (`Prescription (2)`)
                if (_blueTentsDescTmp == null)
                {
                    var descTf = bpRoot.Find("TEXT/INVENTORY INSPECT/Inventory Descriptions/BLUE TENTS/GameObject (1)/Prescription (2)");
                    if (descTf != null)
                    {
                        _blueTentsDescTmp = descTf.GetComponent<TMP_Text>();
                        if (_blueTentsDescTmp != null)
                            _blueTentsDescOrig = _blueTentsDescTmp.text ?? "";
                    }
                }

                if (_blueTentsDescTmp != null && _blueTentsDescOrig != null)
                {
                    if (unlocked)
                    {
                        if (_blueTentsDescTmp.text == null || !_blueTentsDescTmp.text.Contains("BLUE MARIGOLD"))
                        {
                            const string marker = "<i>(Permanent changes";
                            const string marigoldBlock =
                                "A <color=#62BFFF><b>BLUE MARIGOLD</b></color>, lifted whole with its roots,\n" +
                                "rests upon the pillow of the second tent,\n" +
                                "permanently increasing your <b>LUCK</b>.\n\n";

                            int idx = _blueTentsDescOrig.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                            string updated;
                            if (idx >= 0)
                            {
                                string before = _blueTentsDescOrig.Substring(0, idx).TrimEnd();
                                string after = _blueTentsDescOrig.Substring(idx);
                                updated = before + "\n\n" + marigoldBlock + after;
                            }
                            else
                            {
                                updated = _blueTentsDescOrig.TrimEnd() + "\n\n" + marigoldBlock.TrimEnd();
                            }

                            _blueTentsDescTmp.text = updated;
                            _blueTentsDescTmp.ForceMeshUpdate(true, true);
                        }
                    }
                    else
                    {
                        _blueTentsDescTmp.text = _blueTentsDescOrig;
                        _blueTentsDescTmp.ForceMeshUpdate(true, true);
                    }
                }

                if (_blueTentsIcons.Count > 0)
                {
                    _uiSyncedForState = true;
                    _lastUiSyncedUnlocked = unlocked;
                    ExpansionCore.DebugInfo($"[BlueMarigold] Synced Blue Tents Blueprint UI (unlocked={unlocked}, icons={_blueTentsIcons.Count}, inspectDesc={_blueTentsDescTmp != null}).");
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[BlueMarigold] SyncBlueTentsBlueprintUi error: {ex.Message}");
            }
        }

        private static Material GetOrCreateBlueTentsIconMaterial(Material baseMat, Texture2D upgradedTex)
        {
            if (_cachedIconMat != null) return _cachedIconMat;
            var mat = new Material(baseMat) // perf-ok: one-shot process cache with DontUnloadUnusedAsset
            {
                name = "CotR_BlueTentsMarigoldIconMat",
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            if (mat.HasProperty("_MainTex"))
                mat.SetTexture("_MainTex", upgradedTex);
            else
                mat.mainTexture = upgradedTex;
            _cachedIconMat = mat;
            return _cachedIconMat;
        }

        private static Mesh _cachedQuadMesh;

        private static Mesh CloneMeshWithFullUv01(Mesh src)
        {
            // Vanilla `blueprince-addition` (Blue Tents Icon) has `isReadable == false` in sharedassets2!
            // Build an exact Unity-space 4-vertex quad matching its verified local vertices & UV orientation:
            //   +X = bottom (V=0), -X = top (V=1), -Z = left (U=0), +Z = right (U=1), normal = +Y.
            if (_cachedQuadMesh != null) return _cachedQuadMesh;

            var m = new Mesh
            {
                name = "CotR_BlueTentsMarigoldQuad",
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            m.vertices = new[]
            {
                new Vector3( 1.75f, 0f,  1.6490922f),
                new Vector3( 1.75f, 0f, -1.7719299f),
                new Vector3(-1.75f, 0f, -1.7719299f),
                new Vector3(-1.75f, 0f,  1.6490922f),
            };
            m.normals = new[]
            {
                Vector3.up, Vector3.up, Vector3.up, Vector3.up
            };
            m.uv = new[]
            {
                new Vector2(1f, 0f),
                new Vector2(0f, 0f),
                new Vector2(0f, 1f),
                new Vector2(1f, 1f),
            };
            m.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            m.RecalculateBounds();
            _cachedQuadMesh = m;
            return _cachedQuadMesh;
        }

        // ====================================================================
        // Pure-Managed Off-Thread OBJ Parsing & GPU Mesh/Material Caching
        // ====================================================================
        private static void EnsureParseStarted()
        {
            if (_cachedMarigold != null || _parseTask != null) return;
            var asm = Assembly.GetExecutingAssembly();
            using var stream = BluePrinceFramework.Assets.EmbeddedAssetLoader.OpenStream(asm, MarigoldObjRes);
            if (stream == null)
            {
                ExpansionCore.Log.Warning($"[BlueMarigold] Missing asset '{MarigoldObjRes}'.");
                return;
            }
            string txt;
            using (var r = new StreamReader(stream)) txt = r.ReadToEnd();
            _parseTask = Task.Run(() => ParseObjToRaw(txt, outlineOffset: 0.0038f));
        }

        private bool TryEnsureMeshReady()
        {
            if (_cachedMarigold == null)
            {
                if (_parseTask == null || !_parseTask.IsCompleted) return false;
                if (_parseTask.IsFaulted || _parseTask.Result == null)
                {
                    ExpansionCore.Log.Warning($"[BlueMarigold] OBJ parse failed: {_parseTask.Exception?.GetBaseException()?.Message}");
                    return false;
                }
                _cachedMarigold = UploadRawMesh("CotR_BlueTent_MarigoldMesh", _parseTask.Result);
            }
            if (_cachedBequestMaster == null || _cachedOutlineMat == null)
                EnsureNativeMaterialsCached();
            return _cachedMarigold != null && _cachedBequestMaster != null;
        }

        private static void EnsureNativeMaterialsCached()
        {
            if (_cachedBequestMaster == null)
                _cachedBequestMaster = BluePrinceFramework.Assets.BequestMaterialLibrary.GetBequestMaster();
            if (_cachedOutlineMat == null)
                _cachedOutlineMat = BluePrinceFramework.Assets.BequestMaterialLibrary.GetOutlineMaterial();
        }

        private static Material GetOrCreateMaterial(string matName)
        {
            if (_matCache.TryGetValue(matName, out var existing) && existing != null)
                return existing;

            Color col;
            switch (matName)
            {
                case "Mat_MarigoldBlue": col = new Color(0.22f, 0.52f, 0.96f, 1f); break;
                case "Mat_MarigoldBlueDeep": col = new Color(0.12f, 0.32f, 0.78f, 1f); break;
                case "Mat_MarigoldCore": col = new Color(0.58f, 0.80f, 1.00f, 1f); break;
                case "Mat_MarigoldStem": col = new Color(0.18f, 0.38f, 0.21f, 1f); break;
                case "Mat_MarigoldLeafLight": col = new Color(0.27f, 0.50f, 0.30f, 1f); break;
                case "Mat_MarigoldRoot": col = new Color(0.38f, 0.27f, 0.18f, 1f); break;
                case "Mat_MarigoldSoil": col = new Color(0.19f, 0.14f, 0.10f, 1f); break;
                default: col = new Color(0.22f, 0.52f, 0.96f, 1f); break;
            }

            var mat = BluePrinceFramework.Assets.BequestMaterialLibrary.CreateBequestMaterial(
                "CotR_BlueMarigold_" + matName, col, specularOpacity: 0.0f, explicitMaster: _cachedBequestMaster);
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.white);
            if (mat.HasProperty("_OpacityDirt")) mat.SetFloat("_OpacityDirt", 0f);
            if (mat.HasProperty("_OpacityHashes")) mat.SetFloat("_OpacityHashes", 0f);

            _matCache[matName] = mat;
            return mat;
        }

        private static RawMeshPayload ParseObjToRaw(string objText, float outlineOffset)
        {
            using var sr = new StringReader(objText);
            var raw = BluePrinceFramework.Assets.MeshAssetService.ParseObjPureBcl(sr, new BluePrinceFramework.Assets.ObjParseOptions
            {
                Axis = BluePrinceFramework.Assets.ObjAxisConvention.None,
                DefaultMaterial = "Mat_MarigoldBlue",
                UseFileUvs = true,
                PlanarUvScale = 0f,
                PlanarUvOffset = 0f,
                HullThickness = outlineOffset,
                SkipEmptyGroups = true
            });
            if (raw == null) return null;
            return new RawMeshPayload
            {
                Verts = raw.Verts,
                Normals = raw.Normals,
                Uv1 = raw.Uv1,
                SubTris = raw.SubTris,
                Groups = raw.Groups,
                HullVerts = raw.HullVerts,
                HullTris = raw.HullTris,
            };
        }

        private static UploadedMesh UploadRawMesh(string name, RawMeshPayload raw)
        {
            var up = BluePrinceFramework.Assets.MeshAssetService.UploadToUnity(name, new BluePrinceFramework.Assets.RawMeshPayload
            {
                Name = name,
                Verts = raw.Verts,
                Normals = raw.Normals,
                Uv1 = raw.Uv1,
                Uv2 = raw.Uv1,
                SubTris = raw.SubTris,
                Groups = raw.Groups,
                HullVerts = raw.HullVerts,
                HullTris = raw.HullTris
            });
            return up != null ? new UploadedMesh { MainMesh = up.MainMesh, HullMesh = up.HullMesh, Groups = up.Groups } : null;
        }
    }
}
