using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using BluePrinceFramework.Assets;
using BluePrinceFramework.Interaction;
using BluePrinceFramework.Player;
using BluePrinceRooms;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// Manages the two permanent daily Entrance Hall deliveries purchased with Allowance at
    /// Reddington Market (Priority 63):
    ///   1. Locksmith Envelope Keys (10 / 20 / 30 Allowance):
    ///      - Tier 1 (+1 Key), Tier 2 (+2 Keys), and Random Major Key added directly to the
    ///        base game's Entrance Hall `Allowance Envelope` (still delivered even if Allowance == 0!).
    ///   2. Produce Stall Fruit Basket (5 / 10 / 15 Allowance):
    ///      - Spawns a woven vanilla `Farm Basket` on the Entrance Hall North-East striped bench
    ///        holding the unlocked real vanilla 3D fruits (Apple +2, Banana +3, Orange +5 Steps;
    ///        honors live `/Global Manager` step values and Salt Shaker!).
    ///
    /// Also provides the shared zero-alloc Allowance Bridge (`GetCurrentAllowance` / `TrySpendAllowance`)
    /// reading & mutating `/Global Persitent Manager`'s canonical `allowance` FsmInt and syncing the
    /// Blueprint Menu display immediately.
    /// </summary>
    public sealed class ReddingtonDeliveriesController : IExpansionModule
    {
        public string Name => "Reddington Estate Deliveries";
        public int Priority => 63;

        private const string BasketAddressablesKey = "Assets/Fury Studios/Modified Terrains/Meshes/_APPLE ORCHARD.asset";
        private const string BasketRootName = "CotR_EntranceHall_FruitBasket";
        private const string EnvelopeAdornmentName = "CotR_EnvelopeKeyAdornment";

        // North-East Entrance Hall upholstered bench (just North of the East door, beside the Letztes Jahr Press).
        // Entrance Hall root sits at (35, 0, 15) rotated Y=180 deg, so world (39.04, y, 17.42) = local (-4.04, y, -2.42).
        private static readonly Vector3 BasketWorldXZ = new Vector3(39.04f, 0f, 17.42f);
        private const float BasketFallbackSeatY = 0.56f;
        private static readonly Vector3 BasketScaleVec = new Vector3(0.58f, 0.36f, 0.58f); // ~0.42m wide x ~0.17m shallow woven fruit basket
        private const float BasketInnerFloorY = 0.010f; // Verified inner floor of entrance_fruit_basket_main.bin at BasketScaleVec (~0.007m)
        private const float BasketSafeInnerRadius = 0.152f; // Fits comfortably inside tapered basket walls (r=0.137m base -> 0.198m rim)

        private enum BasketFruitKind
        {
            Apple = 0,
            Banana = 1,
            Orange = 2
        }

        private readonly struct MajorKeySpec
        {
            public readonly string PrefabName;
            public readonly string GlobalPickupEvent;
            public readonly string DisplayName;

            public MajorKeySpec(string prefabName, string pickupEvent, string displayName)
            {
                PrefabName = prefabName;
                GlobalPickupEvent = pickupEvent;
                DisplayName = displayName;
            }
        }

        // Canonical Blue Prince Music Room Major Key pool (verified against sharedassets2 & /Global Manager)
        private static readonly MajorKeySpec[] MajorKeyPool =
        {
            new MajorKeySpec("SECRET GARDEN KEY", "Secret Garden Key Pickup", "Secret Garden Key"),
            new MajorKeySpec("PRISM KEY",         "Prism Key Pickup",         "Prism Key"),
            new MajorKeySpec("KEYCARD",           "Keycard Pickup",           "Keycard"),
            new MajorKeySpec("SILVER KEY",        "Silver Key Pickup",        "Silver Key"),
            new MajorKeySpec("CAR KEYS",          "Car Keys Pickup",          "Car Keys")
        };

        private sealed class FruitEatAnim
        {
            public GameObject Go;
            public Vector3 StartScale;
            public Vector3 StartPos;
            public float Elapsed;
        }

        // Cross-day static caches (cloned once per process from live vanilla Farm Basket!)
        private static bool _basketAssetRequested;
        private static Mesh _basketMainMesh;
        private static Mesh _basketOutMesh;

        private static ReddingtonDeliveriesController _instance;

        // Cached per-grid FSM references (invalidated on GridManager.Instance.Pointer change)
        private static IntPtr _cachedGridPtr;
        private static PlayMakerFSM _cachedPersistentFsm;
        private static FsmInt _cachedAllowanceVar;
        private static float _persistentRetryAt;
        private static PlayMakerFSM _cachedGlobalMgrFsm;
        private static float _globalMgrRetryAt;

        // Daily Allowance Envelope tracking state
        private GameObject _envelopeGo;
        private PlayMakerFSM _envelopeFsm;
        private GameObject _envelopeAdornmentGo;
        private bool _envelopeHookedVanilla;
        private bool _envelopeZeroAllowanceOverride;
        private bool _envelopeClaimedToday;
        private bool _envelopeVanillaSawIdle;
        private float _nextEnvelopeCheckAt;
        private string _pendingMajorKeyEvent;
        private string _pendingMajorKeyDisplay;
        private float _pendingMajorKeyFireAt;

        // Daily Entrance Hall Fruit Basket state
        private GameObject _basketRootGo;
        private readonly GameObject[] _fruitGos = new GameObject[3];
        private readonly Collider[] _fruitCols = new Collider[3];
        private readonly bool[] _fruitEatenToday = new bool[3];
        private readonly List<FruitEatAnim> _activeFruitAnims = new List<FruitEatAnim>(3);
        private bool _basketBuilt;
        private float _nextBasketCheckAt;

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
        }

        public static bool HasAnyEnvelopeKeyDeliveryUnlocked()
        {
            var s = ExpansionSaveState.Current;
            return s.ReddingtonEnvelopeKeyTier > 0 || s.ReddingtonEnvelopeMajorKeyUnlocked;
        }

        public static bool HasAnyFruitDeliveryUnlocked()
        {
            var s = ExpansionSaveState.Current;
            return s.ReddingtonBasketAppleUnlocked || s.ReddingtonBasketBananaUnlocked || s.ReddingtonBasketOrangeUnlocked;
        }

        public static bool HasAnyDeliveryUnlocked() =>
            HasAnyEnvelopeKeyDeliveryUnlocked() || HasAnyFruitDeliveryUnlocked();

        /// <summary>
        /// Immediately refreshes Entrance Hall delivery props after a Reddington purchase
        /// (so driving back to Mt. Holly on the same day shows newly unlocked deliveries right away).
        /// </summary>
        public static void RefreshDeliveries()
        {
            if (_instance == null) return;
            _instance._nextEnvelopeCheckAt = 0f;
            _instance._nextBasketCheckAt = 0f;
            if (HasAnyFruitDeliveryUnlocked())
            {
                EnsureBasketParseStarted();
                _instance.SyncFruitBasketVisuals();
            }
            if (HasAnyEnvelopeKeyDeliveryUnlocked() && !_instance._envelopeClaimedToday)
            {
                _instance.SyncAllowanceEnvelopeVisuals();
            }
        }

        internal static void CaptureQuickSave(QuickSave.WorldAndRoomsQuickSaveData dst)
        {
            if (dst == null || _instance == null) return;
            dst.ReddingtonDeliveriesFruitEaten = new[]
            {
                _instance._fruitEatenToday[0],
                _instance._fruitEatenToday[1],
                _instance._fruitEatenToday[2]
            };
            dst.ReddingtonDeliveriesEnvelopeClaimed = _instance._envelopeClaimedToday;
        }

        internal static void RestoreQuickSave(QuickSave.WorldAndRoomsQuickSaveData src)
        {
            if (src == null || _instance == null) return;
            for (int i = 0; i < 3; i++)
            {
                bool eaten = src.ReddingtonDeliveriesFruitEaten != null && i < src.ReddingtonDeliveriesFruitEaten.Length && src.ReddingtonDeliveriesFruitEaten[i];
                _instance._fruitEatenToday[i] = eaten;
                if (_instance._fruitGos[i] != null)
                    _instance._fruitGos[i].SetActive(!eaten && i switch
                    {
                        0 => ExpansionSaveState.Current.ReddingtonBasketAppleUnlocked,
                        1 => ExpansionSaveState.Current.ReddingtonBasketBananaUnlocked,
                        _ => ExpansionSaveState.Current.ReddingtonBasketOrangeUnlocked
                    });
                if (_instance._fruitCols[i] != null)
                    _instance._fruitCols[i].enabled = !eaten;
            }
            _instance._envelopeClaimedToday = src.ReddingtonDeliveriesEnvelopeClaimed;
            _instance._envelopeVanillaSawIdle = false;
            _instance._nextEnvelopeCheckAt = 0f;
            _instance._nextBasketCheckAt = 0f;
            RefreshDeliveries();
        }

        // ====================================================================
        // Shared Allowance Bridge (Global Persitent Manager + Blueprint Sync)
        // ====================================================================

        private static void EnsureGridCacheValid()
        {
            var gm = GridManager.Instance;
            IntPtr ptr = gm != null ? gm.Pointer : IntPtr.Zero;
            if (ptr != _cachedGridPtr)
            {
                _cachedGridPtr = ptr;
                _cachedPersistentFsm = null;
                _cachedAllowanceVar = null;
                _persistentRetryAt = 0f;
                _cachedGlobalMgrFsm = null;
                _globalMgrRetryAt = 0f;
            }
        }

        private static FsmInt GetAllowanceVar()
        {
            EnsureGridCacheValid();
            if (_cachedAllowanceVar != null && _cachedPersistentFsm != null)
                return _cachedAllowanceVar;

            if (Time.unscaledTime < _persistentRetryAt)
                return null;

            var persistentFsm = ExpansionSceneCache.GetPersistentFsm();
            if (persistentFsm == null)
            {
                var go = GameBridge.FindSceneObject("/Global Persitent Manager");
                if (go != null) persistentFsm = go.GetComponent<PlayMakerFSM>();
            }

            if (persistentFsm != null)
            {
                var v = persistentFsm.FsmVariables?.FindFsmInt("allowance");
                if (v != null)
                {
                    _cachedPersistentFsm = persistentFsm;
                    _cachedAllowanceVar = v;
                    return v;
                }
            }

            _persistentRetryAt = Time.unscaledTime + 2.0f;
            return null;
        }

        private static PlayMakerFSM GetGlobalManagerFsm()
        {
            EnsureGridCacheValid();
            if (_cachedGlobalMgrFsm != null)
                return _cachedGlobalMgrFsm;

            if (Time.unscaledTime < _globalMgrRetryAt)
                return null;

            var go = GameBridge.FindSceneObject("/Global Manager");
            if (go != null)
            {
                _cachedGlobalMgrFsm = go.GetComponent<PlayMakerFSM>();
                if (_cachedGlobalMgrFsm != null)
                    return _cachedGlobalMgrFsm;
            }

            _globalMgrRetryAt = Time.unscaledTime + 2.0f;
            return null;
        }

        public static int GetCurrentAllowance()
        {
            var v = GetAllowanceVar();
            return v != null ? Math.Max(0, v.Value) : 0;
        }

        public static bool TrySpendAllowance(int cost)
        {
            if (cost <= 0) return true;
            var v = GetAllowanceVar();
            if (v == null) return false;
            if (v.Value < cost) return false;

            int before = v.Value;
            int after = Math.Max(0, before - cost);
            v.Value = after;
            SyncBlueprintAllowanceDisplay(after);

            ExpansionCore.DebugInfo($"[ReddingtonDeliveries] Spent {cost} permanent Allowance ({before} -> {after}).");
            return true;
        }

        public static void SyncBlueprintAllowanceDisplay(int allowanceValue)
        {
            try
            {
                var uiCam = GameBridge.FindSceneObject("/UI OVERLAY CAM");
                if (uiCam == null) return;

                var stdTf = uiCam.transform.Find("MENU/Blue Print /Standard Items");
                if (stdTf == null) return;

                var fsm = stdTf.GetComponent<PlayMakerFSM>();
                if (fsm != null)
                {
                    var stdVar = fsm.FsmVariables?.FindFsmInt("allowance");
                    if (stdVar != null) stdVar.Value = allowanceValue;
                    if (stdTf.gameObject.activeInHierarchy)
                        fsm.SendEvent("Update");
                }

                var numTf = stdTf.Find("Just Allowance/allowance#");
                var tmp = numTf != null ? numTf.GetComponent<TMP_Text>() : null;
                if (tmp != null)
                {
                    tmp.text = allowanceValue.ToString();
                    tmp.ForceMeshUpdate(true, true);
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[ReddingtonDeliveries] SyncBlueprintAllowanceDisplay note: {ex.Message}");
            }
        }

        // ====================================================================
        // Lifecycle
        // ====================================================================

        public void OnNewDay(int dayNumber)
        {
            _instance = this;
            CleanupDayObjects();

            _envelopeHookedVanilla = false;
            _envelopeZeroAllowanceOverride = false;
            _envelopeClaimedToday = false;
            _envelopeVanillaSawIdle = false;
            _pendingMajorKeyEvent = null;
            _pendingMajorKeyDisplay = null;
            _pendingMajorKeyFireAt = 0f;

            _basketBuilt = false;
            for (int i = 0; i < 3; i++)
            {
                _fruitEatenToday[i] = false;
                _fruitGos[i] = null;
                _fruitCols[i] = null;
            }
            _activeFruitAnims.Clear();

            float now = Time.unscaledTime;
            _nextEnvelopeCheckAt = now + 0.89f;
            _nextBasketCheckAt = now + 1.07f;

            if (HasAnyFruitDeliveryUnlocked())
                EnsureBasketParseStarted();
        }

        private void CleanupDayObjects()
        {
            for (int i = 0; i < 3; i++)
            {
                if (_fruitCols[i] != null)
                {
                    WorldInteractionService.Instance.Unregister(_fruitCols[i]);
                    _fruitCols[i] = null;
                }
                _fruitGos[i] = null;
            }

            if (_envelopeGo != null)
            {
                var envCol = _envelopeGo.GetComponent<Collider>();
                if (envCol != null)
                    WorldInteractionService.Instance.Unregister(envCol);
            }
            if (_envelopeAdornmentGo != null)
            {
                Object.Destroy(_envelopeAdornmentGo);
                _envelopeAdornmentGo = null;
            }
            _envelopeGo = null;
            _envelopeFsm = null;

            if (_basketRootGo != null)
            {
                Object.Destroy(_basketRootGo);
                _basketRootGo = null;
            }
        }

        public void OnUpdate()
        {
            if (GridManager.Instance == null) return;

            // Fast-path early exit when player has neither unlocked any delivery nor has pending effects
            if (!HasAnyDeliveryUnlocked() && string.IsNullOrEmpty(_pendingMajorKeyEvent) && _activeFruitAnims.Count == 0)
                return;

            try
            {
                float now = Time.unscaledTime;

                // 1. Fire deferred Major Key pickup showcase right after the Allowance Envelope shrink completes
                if (!string.IsNullOrEmpty(_pendingMajorKeyEvent) && now >= _pendingMajorKeyFireAt)
                {
                    if (!NativeBlueprintUi.HasActiveModal && !NativeDocumentHelper.IsDocumentOpen())
                    {
                        string evt = _pendingMajorKeyEvent;
                        string disp = _pendingMajorKeyDisplay;
                        _pendingMajorKeyEvent = null;
                        _pendingMajorKeyDisplay = null;
                        FireMajorKeyPickup(evt, disp);
                    }
                }

                // 2. Tick crisp pop-out animations on freshly eaten fruits
                if (_activeFruitAnims.Count > 0)
                    TickFruitEatAnimations();

                // 3. Upgraded Entrance Hall Allowance Envelope
                if (HasAnyEnvelopeKeyDeliveryUnlocked() && !_envelopeClaimedToday)
                {
                    TickAllowanceEnvelopeHook(now);
                }

                // 4. Entrance Hall Fruit Basket spawn & fruit sync
                if (HasAnyFruitDeliveryUnlocked() && !_basketBuilt && now >= _nextBasketCheckAt)
                {
                    _nextBasketCheckAt = now + 0.55f;
                    SyncFruitBasketVisuals();
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[ReddingtonDeliveries] OnUpdate error: {ex.Message}");
            }
        }

        // ====================================================================
        // Part 1: Entrance Hall Upgraded Allowance Envelope (Keys + Major Key)
        // ====================================================================

        private void TickAllowanceEnvelopeHook(float now)
        {
            if (!_envelopeHookedVanilla && !_envelopeZeroAllowanceOverride)
            {
                if (now < _nextEnvelopeCheckAt) return;
                _nextEnvelopeCheckAt = now + 0.45f;
                SyncAllowanceEnvelopeVisuals();
                return;
            }

            if (_envelopeZeroAllowanceOverride)
            {
                // Handled directly via WorldInteractionService click callback; nothing to poll.
                return;
            }

            // Vanilla Allowance Envelope active -> watch for claim transition or destruction (O(1), zero allocs)
            if (_envelopeGo == null)
            {
                if (_envelopeVanillaSawIdle)
                {
                    _envelopeClaimedToday = true;
                    GrantEnvelopeKeyDeliveryRewards();
                }
                else
                {
                    _envelopeHookedVanilla = false;
                }
                return;
            }

            if (_envelopeFsm != null)
            {
                string st = _envelopeFsm.ActiveStateName;
                if (string.Equals(st, "Prestate", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(st, "State 3", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(st, "State 4", StringComparison.OrdinalIgnoreCase))
                {
                    _envelopeVanillaSawIdle = true;
                }
                else if (string.Equals(st, "State 1", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(st, "State 2", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(st, "State 5", StringComparison.OrdinalIgnoreCase))
                {
                    _envelopeClaimedToday = true;
                    GrantEnvelopeKeyDeliveryRewards();
                }
            }
        }

        private void SyncAllowanceEnvelopeVisuals()
        {
            if (_envelopeClaimedToday || !HasAnyEnvelopeKeyDeliveryUnlocked()) return;

            var eh = ExpansionSceneCache.GetEntranceHall();
            if (eh == null) return;

            var envTf = eh.transform.Find("_GAMEPLAY/Allowance Envelope");
            if (envTf == null)
            {
                // Already destroyed by vanilla today before we hooked it (e.g. player claimed envelope before visiting Reddington)
                _envelopeClaimedToday = true;
                return;
            }

            _envelopeGo = envTf.gameObject;
            _envelopeFsm = _envelopeGo.GetComponent<PlayMakerFSM>();

            if (_envelopeGo.activeSelf)
            {
                // Vanilla activated the envelope (Allowance > 0) -> adorn it with miniature key prop(s) and monitor claim!
                _envelopeHookedVanilla = true;
                _envelopeZeroAllowanceOverride = false;
                if (_envelopeFsm != null)
                {
                    string st = _envelopeFsm.ActiveStateName;
                    if (string.Equals(st, "Prestate", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(st, "State 3", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(st, "State 4", StringComparison.OrdinalIgnoreCase))
                    {
                        _envelopeVanillaSawIdle = true;
                    }
                }
                AttachOrRefreshEnvelopeKeyAdornment(envTf);
                return;
            }

            // Allowance Envelope is inactive -> check if Allowance == 0 AND morning HUD has woken up!
            // If so, activate the envelope ourselves so players with 0 remaining Gold Allowance STILL get their daily Keys!
            if (GetCurrentAllowance() > 0) return;

            var sysRoot = GameBridge.FindSceneObject("/__SYSTEM");
            var hudSteps = sysRoot != null ? sysRoot.transform.Find("HUD/Steps") : null;
            if (hudSteps == null || !hudSteps.gameObject.activeInHierarchy)
                return; // Wait until dawn wake-up intro finishes

            _envelopeGo.SetActive(true);
            if (_envelopeFsm != null)
                _envelopeFsm.enabled = false; // Prevent vanilla 0-gold FSM from firing

            // Ensure envelope mesh & label renderers are visible
            var renderers = _envelopeGo.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                if (renderers[i] != null) renderers[i].enabled = true;
            }

            var col = _envelopeGo.GetComponent<Collider>();
            if (col != null)
            {
                col.enabled = true;
                WorldInteractionService.Instance.Register(new DelegateWorldInteractable(
                    col,
                    maxDistance: 4.0f,
                    onClick: ClaimZeroAllowanceEnvelope,
                    canInteract: () => !_envelopeClaimedToday && _envelopeGo != null && _envelopeGo.activeInHierarchy,
                    allowKeyE: true,
                    priority: 2,
                    occlusionTolerance: 0.12f,
                    ignoreEnclosingSolid: true));
            }

            AttachOrRefreshEnvelopeKeyAdornment(envTf);
            _envelopeZeroAllowanceOverride = true;
            _envelopeHookedVanilla = false;
            ExpansionCore.DebugInfo("[ReddingtonDeliveries] Activated Allowance Envelope for 0-Gold key delivery in Entrance Hall.");
        }

        private void ClaimZeroAllowanceEnvelope()
        {
            if (_envelopeClaimedToday) return;
            _envelopeClaimedToday = true;

            if (_envelopeGo != null)
            {
                var col = _envelopeGo.GetComponent<Collider>();
                if (col != null) WorldInteractionService.Instance.Unregister(col);
                _envelopeGo.SetActive(false);
            }

            ExpansionAudioService.PlayOneShot2D("Menu Open - Organic Paper Book Open 01 A", 0.60f, 1.04f, MixerBus.Gameplay);
            GrantEnvelopeKeyDeliveryRewards();
        }

        private void AttachOrRefreshEnvelopeKeyAdornment(Transform envelopeTf)
        {
            if (envelopeTf == null) return;

            // Rebuild adornment cleanly whenever tier/major unlocks change
            var existing = envelopeTf.Find(EnvelopeAdornmentName);
            if (existing != null) Object.Destroy(existing.gameObject);

            var root = new GameObject(EnvelopeAdornmentName);
            root.transform.SetParent(envelopeTf, false);
            // Allowance Envelope has localEuler ~(179.2, 38.3, 0.4) and non-uniform scale (0.745, 1.247, 0.664).
            // Place keys neatly peeking out along its side rim in envelope local space (Y=-0.025 sits atop the paper!).
            root.transform.localPosition = Vector3.zero;
            root.transform.localRotation = Quaternion.identity;
            root.transform.localScale = new Vector3(1f / 0.745f, 1f / 1.247f, 1f / 0.6644f);

            int keyTier = Math.Clamp(ExpansionSaveState.Current.ReddingtonEnvelopeKeyTier, 0, 2);
            bool hasMajor = ExpansionSaveState.Current.ReddingtonEnvelopeMajorKeyUnlocked;

            if (keyTier >= 1)
                SpawnEnvelopeDecorativeKey(root.transform, "KEY A", new Vector3(-0.11f, -0.020f, 0.05f), Quaternion.Euler(90f, 24f, 0f), 0.72f);
            if (keyTier >= 2)
                SpawnEnvelopeDecorativeKey(root.transform, "KEY B", new Vector3(-0.13f, -0.020f, -0.05f), Quaternion.Euler(90f, -18f, 0f), 0.74f);
            if (hasMajor)
                SpawnEnvelopeDecorativeKey(root.transform, "SILVER KEY", new Vector3(0.11f, -0.020f, 0.03f), Quaternion.Euler(90f, 38f, 0f), 0.68f);

            _envelopeAdornmentGo = root;
        }

        private static void SpawnEnvelopeDecorativeKey(Transform parent, string prefabName, Vector3 localPos, Quaternion localRot, float scale)
        {
            var src = PlayerInventoryService.FindVanillaPrefabByName(prefabName);
            if (src == null) return;

            var clone = Object.Instantiate(src, parent, false);
            clone.name = "EnvKey_" + prefabName;
            clone.SetActive(true);
            StripPropComponents(clone);
            clone.transform.localPosition = localPos;
            clone.transform.localRotation = localRot;
            clone.transform.localScale = Vector3.one * scale;
            EnableAllVisualRenderers(clone, castShadows: true);
        }

        private void GrantEnvelopeKeyDeliveryRewards()
        {
            int keyCount = Math.Clamp(ExpansionSaveState.Current.ReddingtonEnvelopeKeyTier, 0, 2);
            bool hasMajor = ExpansionSaveState.Current.ReddingtonEnvelopeMajorKeyUnlocked;

            if (keyCount > 0)
            {
                GiveHudResourceSafe("Keys", keyCount, sound: true);
                ExpansionAudioService.PlayOneShot2D(keyCount >= 2 ? "Keys Up 2" : "Key Up 5", 0.72f, 1.0f, MixerBus.Gameplay);
                ExpansionCore.DebugInfo($"[ReddingtonDeliveries] Allowance Envelope granted +{keyCount} daily Key(s).");
            }

            if (hasMajor)
            {
                var chosen = PickDeterministicUnownedMajorKey();
                if (chosen.HasValue)
                {
                    _pendingMajorKeyEvent = chosen.Value.GlobalPickupEvent;
                    _pendingMajorKeyDisplay = chosen.Value.DisplayName;
                    _pendingMajorKeyFireAt = Time.unscaledTime + 0.42f;
                    ExpansionCore.DebugInfo($"[ReddingtonDeliveries] Allowance Envelope armed daily Major Key: {chosen.Value.DisplayName}.");
                }
                else
                {
                    // Fallback if player somehow already carries all 5 Major Keys at morning start
                    GiveHudResourceSafe("Keys", 2, sound: true);
                    ExpansionAudioService.PlayOneShot2D("Keys Up 2", 0.72f, 1.04f, MixerBus.Gameplay);
                    ExpansionCore.DebugInfo("[ReddingtonDeliveries] Player already holds all 5 Major Keys; Allowance Envelope granted +2 fallback Keys.");
                }
            }
        }

        private static MajorKeySpec? PickDeterministicUnownedMajorKey()
        {
            var eligible = new List<MajorKeySpec>(MajorKeyPool.Length);
            for (int i = 0; i < MajorKeyPool.Length; i++)
            {
                if (!PlayerInventoryService.HasItem(MajorKeyPool[i].PrefabName))
                    eligible.Add(MajorKeyPool[i]);
            }
            if (eligible.Count == 0) return null;

            int day = Math.Max(1, GameBridge.Day());
            int slot = Math.Max(1, GameBridge.SaveSlot());
            int seed = unchecked(day * 15485863 + slot * 32452843 + 7717);
            var rng = new System.Random(seed);
            return eligible[rng.Next(eligible.Count)];
        }

        private static void FireMajorKeyPickup(string pickupEvent, string displayName)
        {
            var gmFsm = GetGlobalManagerFsm();
            if (gmFsm != null)
            {
                gmFsm.SendEvent(pickupEvent);
                ExpansionCore.DebugInfo($"[ReddingtonDeliveries] Triggered native '/Global Manager' event '{pickupEvent}' ({displayName}).");
                return;
            }

            ExpansionCore.Log.Warning($"[ReddingtonDeliveries] Could not find /Global Manager FSM to fire '{pickupEvent}'.");
        }

        // ====================================================================
        // Part 2: Entrance Hall Fruit Basket (Apple +2 / Banana +3 / Orange +5)
        // ====================================================================

        private static void EnsureBasketParseStarted()
        {
            if (_basketMainMesh != null || _basketAssetRequested) return;
            _basketAssetRequested = true;
            VanillaMeshProvider.Instance.RequestAsset(BasketAddressablesKey);
        }

        private static bool EnsureBasketMeshesUploaded()
        {
            if (_basketMainMesh != null) return true;
            EnsureBasketParseStarted();
            if (!VanillaMeshProvider.Instance.IsAssetReady(BasketAddressablesKey)) return false;

            if (!VanillaMeshProvider.Instance.TryGetMesh(BasketAddressablesKey, "Farm Basket", out var srcMain) || srcMain == null)
            {
                ExpansionCore.Log.Warning("[ReddingtonDeliveries] Could not resolve vanilla 'Farm Basket' mesh at runtime.");
                return false;
            }

            var mgMain = VanillaMeshProvider.Instance.GetManagedMesh(srcMain);
            if (mgMain == null || mgMain.Verts == null || mgMain.Verts.Length == 0) return false;

            // Center XZ and ground bottom (minY -> 0) to match the verified bench seat placement & inner floor height
            Vector3 pivotOffset = new Vector3(
                -0.5f * (mgMain.Min.x + mgMain.Max.x),
                -mgMain.Min.y,
                -0.5f * (mgMain.Min.z + mgMain.Max.z));

            _basketMainMesh = CloneReadableMeshWithUv3(mgMain, "CotR_EntranceFruitBasket", pivotOffset);
            if (_basketMainMesh == null) return false;

            if (VanillaMeshProvider.Instance.TryGetMesh(BasketAddressablesKey, "OUT_Farm Basket", out var srcOut) && srcOut != null)
            {
                var mgOut = VanillaMeshProvider.Instance.GetManagedMesh(srcOut);
                if (mgOut != null && mgOut.Verts != null && mgOut.Verts.Length > 0)
                    _basketOutMesh = CloneReadableMeshWithUv3(mgOut, "CotR_EntranceFruitBasket_OUT", pivotOffset);
            }

            return true;
        }

        private static Mesh CloneReadableMeshWithUv3(ManagedVanillaMesh mg, string name, Vector3 vertexOffset)
        {
            if (mg == null || mg.Verts == null || mg.Verts.Length == 0) return null;

            int vc = mg.Verts.Length;
            var shiftedVerts = new Vector3[vc];
            for (int i = 0; i < vc; i++)
                shiftedVerts[i] = mg.Verts[i] + vertexOffset;

            var mesh = new Mesh
            {
                name = name,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            mesh.SetVertices(shiftedVerts);
            mesh.SetNormals(mg.Normals);
            mesh.SetUVs(0, mg.Uv0);
            mesh.SetUVs(1, mg.Uv1);
            // Mirror uv2 into uv3 for Bequest_v20 hatch sampling
            mesh.SetUVs(2, mg.Uv1);
            mesh.subMeshCount = mg.SubTris.Length;
            for (int s = 0; s < mg.SubTris.Length; s++)
                mesh.SetTriangles(mg.SubTris[s], s);
            mesh.RecalculateBounds();
            return mesh;
        }

        private void SyncFruitBasketVisuals()
        {
            if (!HasAnyFruitDeliveryUnlocked()) return;
            if (!EnsureBasketMeshesUploaded()) return;

            var eh = ExpansionSceneCache.GetEntranceHall();
            if (eh == null) return;

            if (_basketRootGo == null)
            {
                var existing = eh.transform.Find(BasketRootName);
                if (existing != null) Object.Destroy(existing.gameObject);

                var master = BequestMaterialLibrary.GetBequestMaster();
                var outline = BequestMaterialLibrary.GetOutlineMaterial();
                if (master == null) return;

                // Resolve exact bench seat surface height on the Entrance Hall North-East striped bench
                float seatY = ResolveEntranceBenchSurfaceY(eh.transform.position.y);
                Vector3 worldPos = new Vector3(BasketWorldXZ.x, seatY, BasketWorldXZ.z);

                var root = new GameObject(BasketRootName);
                root.transform.SetParent(eh.transform, false);
                root.transform.position = worldPos;
                root.transform.rotation = Quaternion.Euler(0f, -96f, 0f); // Face West toward center of Entrance Hall
                root.transform.localScale = Vector3.one;

                // 1. Woven vanilla Farm Basket mesh + native OUT_Farm Basket outline (shallower wide fruit basket proportions!)
                var basketMeshGo = new GameObject("FarmBasket_Mesh");
                basketMeshGo.layer = 0;
                basketMeshGo.transform.SetParent(root.transform, false);
                basketMeshGo.transform.localPosition = Vector3.zero;
                basketMeshGo.transform.localRotation = Quaternion.identity;
                basketMeshGo.transform.localScale = BasketScaleVec;
                basketMeshGo.AddComponent<MeshFilter>().sharedMesh = _basketMainMesh;
                var bmr = basketMeshGo.AddComponent<MeshRenderer>();
                int mainSubs = Math.Max(1, _basketMainMesh.subMeshCount);
                if (mainSubs == 1)
                {
                    bmr.sharedMaterial = master;
                }
                else
                {
                    var mats = new Material[mainSubs];
                    for (int s = 0; s < mainSubs; s++) mats[s] = master;
                    bmr.sharedMaterials = mats;
                }
                bmr.shadowCastingMode = ShadowCastingMode.On;
                bmr.receiveShadows = true;

                // Subtle warm tabletop fill light right above the basket so the red Apple, yellow Banana,
                // and bright Orange read warmly against the shaded Entrance Hall stone wall
                var lightGo = new GameObject("FruitBasketFillLight");
                lightGo.transform.SetParent(root.transform, false);
                lightGo.transform.localPosition = new Vector3(0.0f, 0.62f, 0.22f);
                var lt = lightGo.AddComponent<Light>();
                lt.type = LightType.Point;
                lt.color = new Color(1.00f, 0.93f, 0.80f, 1f);
                lt.intensity = 0.62f;
                lt.range = 1.85f;
                lt.shadows = LightShadows.None;

                if (_basketOutMesh != null && outline != null)
                {
                    int noLightLayer = LayerMask.NameToLayer("NO LIGHT");
                    var outGo = new GameObject("OUT_FarmBasket");
                    outGo.layer = noLightLayer >= 0 ? noLightLayer : 0;
                    outGo.transform.SetParent(basketMeshGo.transform, false);
                    outGo.transform.localPosition = Vector3.zero;
                    outGo.transform.localRotation = Quaternion.identity;
                    outGo.transform.localScale = Vector3.one;
                    outGo.AddComponent<MeshFilter>().sharedMesh = _basketOutMesh;
                    var omr = outGo.AddComponent<MeshRenderer>();
                    omr.sharedMaterial = outline;
                    omr.shadowCastingMode = ShadowCastingMode.Off;
                    omr.receiveShadows = false;
                }

                _basketRootGo = root;
                ExpansionCore.DebugInfo($"[ReddingtonDeliveries] Spawned Entrance Hall Fruit Basket at ({worldPos.x:F2}, {worldPos.y:F2}, {worldPos.z:F2}).");
            }

            // 2. Populate or refresh each unlocked, uneaten fruit inside the basket
            EnsureBasketFruitSlot(BasketFruitKind.Apple,  ExpansionSaveState.Current.ReddingtonBasketAppleUnlocked);
            EnsureBasketFruitSlot(BasketFruitKind.Banana, ExpansionSaveState.Current.ReddingtonBasketBananaUnlocked);
            EnsureBasketFruitSlot(BasketFruitKind.Orange, ExpansionSaveState.Current.ReddingtonBasketOrangeUnlocked);
            _basketBuilt = true;
        }

        private static float ResolveEntranceBenchSurfaceY(float roomFloorY)
        {
            // Probe downward onto the Entrance Hall North-East striped bench mesh/collider;
            // fall back cleanly to verified upholstered bench seat height (0.56m above roomFloorY).
            Vector3 probeStart = new Vector3(BasketWorldXZ.x, roomFloorY + 1.45f, BasketWorldXZ.z);
            if (Physics.Raycast(probeStart, Vector3.down, out var hit, 1.40f, ~0, QueryTriggerInteraction.Ignore))
            {
                float relY = hit.point.y - roomFloorY;
                if (relY >= 0.38f && relY <= 0.92f)
                    return hit.point.y + 0.002f;
            }
            return roomFloorY + BasketFallbackSeatY;
        }

        private void EnsureBasketFruitSlot(BasketFruitKind kind, bool unlocked)
        {
            int idx = (int)kind;
            if (!unlocked || _fruitEatenToday[idx] || _basketRootGo == null)
            {
                if (_fruitGos[idx] != null && _fruitGos[idx].activeSelf)
                    _fruitGos[idx].SetActive(false);
                return;
            }

            if (_fruitGos[idx] != null)
            {
                if (!_fruitGos[idx].activeSelf)
                    _fruitGos[idx].SetActive(true);
                return;
            }

            string prefabName = kind switch
            {
                BasketFruitKind.Apple  => "APPLE",
                BasketFruitKind.Banana => "BANANA",
                _                      => "ORANGE"
            };

            var src = PlayerInventoryService.FindVanillaPrefabByName(prefabName);
            if (src == null)
            {
                ExpansionCore.Log.Warning($"[ReddingtonDeliveries] Vanilla fruit prefab '{prefabName}' not found.");
                return;
            }

            // Arranged cleanly on the inner floor of the ~0.42m wide x 0.17m shallow fruit basket so all 3 fruits
            // rest naturally inside the bowl with zero floating and zero rim clipping.
            Vector3 localPos;
            Quaternion localRot;
            float scale;
            Vector3 colSize;
            switch (kind)
            {
                case BasketFruitKind.Apple:
                    localPos = new Vector3(-0.068f, BasketInnerFloorY, +0.048f);
                    localRot = Quaternion.Euler(8f, 32f, -12f);
                    scale = 1.15f;
                    colSize = new Vector3(0.16f, 0.16f, 0.16f);
                    break;
                case BasketFruitKind.Banana:
                    // Lay curved banana flat/gently tilted inside the back half of the bowl rather than perched on the rim
                    localPos = new Vector3(0.00f, BasketInnerFloorY, -0.038f);
                    localRot = Quaternion.Euler(0f, 14f, 6f);
                    scale = 0.96f;
                    colSize = new Vector3(0.24f, 0.14f, 0.18f);
                    break;
                default: // Orange
                    localPos = new Vector3(+0.072f, BasketInnerFloorY, +0.044f);
                    localRot = Quaternion.Euler(-6f, -40f, 9f);
                    scale = 1.15f;
                    colSize = new Vector3(0.16f, 0.16f, 0.16f);
                    break;
            }

            var fruitHolder = new GameObject("BasketFruit_" + prefabName);
            fruitHolder.layer = 10; // Clickable interaction layer
            fruitHolder.transform.SetParent(_basketRootGo.transform, false);
            fruitHolder.transform.localPosition = localPos;
            fruitHolder.transform.localRotation = Quaternion.identity;
            fruitHolder.transform.localScale = Vector3.one;

            var clone = Object.Instantiate(src, fruitHolder.transform, false);
            clone.name = prefabName + "_Visual";
            clone.SetActive(true);
            StripPropComponents(clone);
            clone.transform.localPosition = Vector3.zero;
            clone.transform.localRotation = localRot;
            clone.transform.localScale = Vector3.one * scale;
            EnableAllVisualRenderers(clone, castShadows: true);

            Vector3 colliderCenter = SeatFruitInsideBasket(fruitHolder, clone, BasketInnerFloorY, BasketSafeInnerRadius);

            var box = fruitHolder.AddComponent<BoxCollider>();
            box.isTrigger = true;
            box.center = colliderCenter;
            box.size = colSize;

            var capturedKind = kind;
            WorldInteractionService.Instance.Register(new DelegateWorldInteractable(
                box,
                maxDistance: 4.0f,
                onClick: () => EatBasketFruit(capturedKind),
                canInteract: () => !_fruitEatenToday[(int)capturedKind] &&
                                   _fruitGos[(int)capturedKind] != null &&
                                   _fruitGos[(int)capturedKind].activeInHierarchy,
                allowKeyE: true,
                priority: 3,
                occlusionTolerance: 0.15f,
                ignoreEnclosingSolid: true));

            _fruitGos[idx] = fruitHolder;
            _fruitCols[idx] = box;
        }

        /// <summary>
        /// Computes the exact non-outline mesh bounds of a spawned vanilla fruit inside <c>_basketRootGo</c>
        /// local space, shifts <paramref name="fruitHolder"/> vertically so the lowest mesh point rests
        /// directly on <paramref name="targetFloorY"/> (preventing floating fruits), nudges horizontally
        /// inward if any corner protrudes past <paramref name="maxInnerRadius"/> (preventing rim clipping),
        /// and returns the resulting mesh center in <paramref name="fruitHolder"/>-local space for its collider.
        /// </summary>
        private Vector3 SeatFruitInsideBasket(GameObject fruitHolder, GameObject visualClone, float targetFloorY, float maxInnerRadius)
        {
            if (fruitHolder == null || visualClone == null || _basketRootGo == null)
                return new Vector3(0f, 0.04f, 0f);

            var basketTf = _basketRootGo.transform;
            var mfs = visualClone.GetComponentsInChildren<MeshFilter>(true);
            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;
            float minZ = float.MaxValue, maxZ = float.MinValue;
            bool foundAny = false;

            for (int i = 0; i < mfs.Length; i++)
            {
                var mf = mfs[i];
                if (mf == null || mf.sharedMesh == null) continue;
                string mn = mf.gameObject.name ?? "";
                if (mn.StartsWith("OUT_", StringComparison.OrdinalIgnoreCase) ||
                    mn.IndexOf("Outline", StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;

                Bounds b = mf.sharedMesh.bounds;
                Vector3 c = b.center;
                Vector3 e = b.extents;
                var tf = mf.transform;

                for (int sx = -1; sx <= 1; sx += 2)
                for (int sy = -1; sy <= 1; sy += 2)
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Vector3 localCorner = new Vector3(c.x + sx * e.x, c.y + sy * e.y, c.z + sz * e.z);
                    Vector3 worldCorner = tf.TransformPoint(localCorner);
                    Vector3 basketLocal = basketTf.InverseTransformPoint(worldCorner);
                    if (basketLocal.x < minX) minX = basketLocal.x;
                    if (basketLocal.x > maxX) maxX = basketLocal.x;
                    if (basketLocal.y < minY) minY = basketLocal.y;
                    if (basketLocal.y > maxY) maxY = basketLocal.y;
                    if (basketLocal.z < minZ) minZ = basketLocal.z;
                    if (basketLocal.z > maxZ) maxZ = basketLocal.z;
                    foundAny = true;
                }
            }

            if (!foundAny)
                return new Vector3(0f, 0.04f, 0f);

            // 1. Seat bottom directly on basket inner floor
            float deltaY = targetFloorY - minY;

            // 2. If any horizontal corner extends beyond maxInnerRadius, nudge radially inward toward basket center
            float maxCornerR = 0f;
            float worstX = 0f, worstZ = 0f;
            float[] xs = { minX, maxX };
            float[] zs = { minZ, maxZ };
            for (int ix = 0; ix < 2; ix++)
            for (int iz = 0; iz < 2; iz++)
            {
                float r = Mathf.Sqrt(xs[ix] * xs[ix] + zs[iz] * zs[iz]);
                if (r > maxCornerR)
                {
                    maxCornerR = r;
                    worstX = xs[ix];
                    worstZ = zs[iz];
                }
            }

            float deltaX = 0f, deltaZ = 0f;
            if (maxCornerR > maxInnerRadius && maxCornerR > 0.001f)
            {
                float pull = maxCornerR - maxInnerRadius;
                deltaX = -(worstX / maxCornerR) * pull;
                deltaZ = -(worstZ / maxCornerR) * pull;
            }

            Vector3 holderPos = fruitHolder.transform.localPosition;
            holderPos.x += deltaX;
            holderPos.y += deltaY;
            holderPos.z += deltaZ;
            fruitHolder.transform.localPosition = holderPos;

            // Compute collider center in fruitHolder-local space
            Vector3 finalBasketCenter = new Vector3(
                0.5f * (minX + maxX) + deltaX,
                0.5f * (minY + maxY) + deltaY,
                0.5f * (minZ + maxZ) + deltaZ);
            return finalBasketCenter - holderPos;
        }

        private void EatBasketFruit(BasketFruitKind kind)
        {
            int idx = (int)kind;
            if (_fruitEatenToday[idx]) return;
            _fruitEatenToday[idx] = true;

            if (_fruitCols[idx] != null)
            {
                WorldInteractionService.Instance.Unregister(_fruitCols[idx]);
                _fruitCols[idx].enabled = false;
            }

            int baseSteps = GetVanillaFruitSteps(kind);
            int saltBonus = PlayerInventoryService.HasItem("SALT SHAKER") ? 1 : 0;
            int totalSteps = baseSteps + saltBonus;

            GameBridge.Give("Steps", totalSteps, sound: true);
            Vector3 sfxPos = _fruitGos[idx] != null ? _fruitGos[idx].transform.position : Vector3.zero;
            ExpansionAudioService.PlayOneShot3D("Fruit UP 1", sfxPos, 0.78f, 1.0f, maxDist: 14f, bus: MixerBus.Gameplay);

            if (_fruitGos[idx] != null)
            {
                _activeFruitAnims.Add(new FruitEatAnim
                {
                    Go = _fruitGos[idx],
                    StartScale = _fruitGos[idx].transform.localScale,
                    StartPos = _fruitGos[idx].transform.localPosition,
                    Elapsed = 0f
                });
            }

            ExpansionCore.DebugInfo($"[ReddingtonDeliveries] Ate Entrance Hall basket {kind} (+{totalSteps} Steps; base={baseSteps}, salt={saltBonus}).");
        }

        private void TickFruitEatAnimations()
        {
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            for (int i = _activeFruitAnims.Count - 1; i >= 0; i--)
            {
                var anim = _activeFruitAnims[i];
                if (anim.Go == null)
                {
                    _activeFruitAnims.RemoveAt(i);
                    continue;
                }

                anim.Elapsed += dt;
                float u = Mathf.Clamp01(anim.Elapsed / 0.22f);
                float ease = 1f - (1f - u) * (1f - u);
                anim.Go.transform.localPosition = anim.StartPos + new Vector3(0f, 0.14f * ease, 0f);
                anim.Go.transform.localScale = anim.StartScale * Mathf.Max(0.001f, 1f - u * u);

                if (u >= 1f)
                {
                    anim.Go.SetActive(false);
                    anim.Go.transform.localPosition = anim.StartPos;
                    anim.Go.transform.localScale = anim.StartScale;
                    _activeFruitAnims.RemoveAt(i);
                }
            }
        }

        public static int GetVanillaFruitSteps(int fruitIndex)
            => GetVanillaFruitSteps((BasketFruitKind)Math.Clamp(fruitIndex, 0, 2));

        private static int GetVanillaFruitSteps(BasketFruitKind kind)
        {
            string varName;
            int fallback;
            switch (kind)
            {
                case BasketFruitKind.Apple:
                    varName = "Apple Steps";
                    fallback = 2;
                    break;
                case BasketFruitKind.Banana:
                    varName = "Banana Steps";
                    fallback = 3;
                    break;
                default:
                    varName = "Orange Steps";
                    fallback = 5;
                    break;
            }

            var gmFsm = GetGlobalManagerFsm();
            var v = gmFsm?.FsmVariables?.FindFsmInt(varName);
            return (v != null && v.Value > 0) ? v.Value : fallback;
        }

        // ====================================================================
        // Shared Prop Cleanup & HUD Resource Helpers
        // ====================================================================

        private static void StripPropComponents(GameObject go)
        {
            if (go == null) return;
            var fsms = go.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++) if (fsms[i] != null) Object.Destroy(fsms[i]);
            var cols = go.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++) if (cols[i] != null) Object.Destroy(cols[i]);
            var rbs = go.GetComponentsInChildren<Rigidbody>(true);
            for (int i = 0; i < rbs.Length; i++) if (rbs[i] != null) Object.Destroy(rbs[i]);
            var auds = go.GetComponentsInChildren<AudioSource>(true);
            for (int i = 0; i < auds.Length; i++) if (auds[i] != null) Object.Destroy(auds[i]);
            var mbs = go.GetComponentsInChildren<MonoBehaviour>(true);
            for (int i = 0; i < mbs.Length; i++) if (mbs[i] != null) Object.Destroy(mbs[i]);
            StripColorblindRecursive(go.transform);
        }

        private static void StripColorblindRecursive(Transform t)
        {
            if (t == null) return;
            for (int i = t.childCount - 1; i >= 0; i--)
            {
                var ch = t.GetChild(i);
                if (ch == null) continue;
                if (ch.name.IndexOf("colorblind", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    ch.gameObject.SetActive(false);
                    Object.Destroy(ch.gameObject);
                }
                else
                {
                    StripColorblindRecursive(ch);
                }
            }
        }

        private static void EnableAllVisualRenderers(GameObject root, bool castShadows)
        {
            if (root == null) return;
            int noLightLayer = LayerMask.NameToLayer("NO LIGHT");
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null) continue;
                Transform t = r.transform;
                while (t != null && t != root.transform)
                {
                    t.gameObject.SetActive(true);
                    t = t.parent;
                }
                r.enabled = true;
                string rn = r.gameObject.name ?? "";
                bool isOutline = rn.StartsWith("OUT_", StringComparison.OrdinalIgnoreCase) ||
                                 rn.IndexOf("Outline", StringComparison.OrdinalIgnoreCase) >= 0;
                r.gameObject.layer = (isOutline && noLightLayer >= 0) ? noLightLayer : 0;
                r.shadowCastingMode = (!isOutline && castShadows) ? ShadowCastingMode.On : ShadowCastingMode.Off;
                r.receiveShadows = !isOutline;
            }
        }

        private static bool GiveHudResourceSafe(string counterName, int amount, bool sound)
        {
            if (GameBridge.Give(counterName, amount, sound))
                return true;

            var sys = GameBridge.FindSceneObject("/__SYSTEM");
            var hud = sys != null ? sys.transform.Find("HUD") : null;
            var counterTf = hud != null ? hud.Find(counterName) : null;
            if (counterTf != null && !counterTf.gameObject.activeSelf)
                counterTf.gameObject.SetActive(true);
            return GameBridge.Give(counterName, amount, sound);
        }

        // ====================================================================
        // Debug / Live Verification Helpers
        // ====================================================================
#if DEBUG
        public static string DebugGetStatus()
        {
            var s = ExpansionSaveState.Current;
            int allow = GetCurrentAllowance();
            string basketPos = _instance?._basketRootGo != null
                ? $"({_instance._basketRootGo.transform.position.x:F2},{_instance._basketRootGo.transform.position.y:F2},{_instance._basketRootGo.transform.position.z:F2})"
                : "none";
            bool aVis = _instance != null && _instance._fruitGos[0] != null && _instance._fruitGos[0].activeInHierarchy;
            bool bVis = _instance != null && _instance._fruitGos[1] != null && _instance._fruitGos[1].activeInHierarchy;
            bool oVis = _instance != null && _instance._fruitGos[2] != null && _instance._fruitGos[2].activeInHierarchy;
            return $"allowance={allow} keyTier={s.ReddingtonEnvelopeKeyTier} majorKey={s.ReddingtonEnvelopeMajorKeyUnlocked} " +
                   $"envelopeClaimed={_instance?._envelopeClaimedToday} envelopeHooked={_instance?._envelopeHookedVanilla} zeroOverride={_instance?._envelopeZeroAllowanceOverride} " +
                   $"fruits(A={s.ReddingtonBasketAppleUnlocked}/{aVis}, B={s.ReddingtonBasketBananaUnlocked}/{bVis}, O={s.ReddingtonBasketOrangeUnlocked}/{oVis}) basket={basketPos}";
        }

        public static bool DebugEatFruit(int fruitIndex)
        {
            if (_instance == null || fruitIndex < 0 || fruitIndex > 2) return false;
            if (_instance._fruitEatenToday[fruitIndex]) return false;
            _instance.EatBasketFruit((BasketFruitKind)fruitIndex);
            return true;
        }

        public static bool DebugTriggerEnvelopeClaim()
        {
            if (_instance == null || _instance._envelopeClaimedToday) return false;
            _instance._envelopeClaimedToday = true;
            _instance.GrantEnvelopeKeyDeliveryRewards();
            return true;
        }

        public static bool DebugSetAllowance(int value)
        {
            var v = GetAllowanceVar();
            if (v == null) return false;
            v.Value = Math.Max(0, value);
            SyncBlueprintAllowanceDisplay(v.Value);
            return true;
        }

        public static void DebugResetDeliveryUnlocks()
        {
            var s = ExpansionSaveState.Current;
            s.ReddingtonEnvelopeKeyTier = 0;
            s.ReddingtonEnvelopeMajorKeyUnlocked = false;
            s.ReddingtonBasketAppleUnlocked = false;
            s.ReddingtonBasketBananaUnlocked = false;
            s.ReddingtonBasketOrangeUnlocked = false;
            ExpansionSaveState.Save();
        }
#endif
    }
}
