using System;
using BluePrinceRooms;
using Il2Cpp;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// East Garden Hedge Maze — Solution 2 (Rosewary: No Roses -> Statue) reward & hidden dais drawer.
    ///
    /// - Before Rosewary is solved, a flush V-faceted alabaster stone drawer sits seamlessly hidden
    ///   inside the base/dais of `Man Statue B` (no protruding box, no outline telegraph).
    /// - When the player reaches the Stone Arbor statue after completing the Rosewary path,
    ///   the hidden stone drawer slides smoothly westward out of the statue's base/dais,
    ///   revealing the Furnace Key resting inside its velvet-and-brass tray.
    /// - The drawer stays permanently open on all future days (`EastGardenRosewaryCompleted`), allowing
    ///   the player to walk right up to the dais and pick up a fresh Furnace Key on any day until
    ///   the Crest of Mount Holly is forged.
    /// - Picking up the Furnace Key triggers the live 3D spinning `NativeItemFoundShowcase` and registers
    ///   the key in the native Blueprint `Tab` Inventory via `CustomInventoryIconRegistry`.
    /// </summary>
    public sealed class EastGardenRosewaryRewardController : IExpansionModule
    {
        public string Name => "East Garden Rosewary Reward";
        public int Priority => 65;

        public const string FurnaceKeyItemId = "furnace_key";
        private const string DrawerObjRes = "BluePrinceExpansion.Props.statue_dais_drawer.obj";
        private const string PocketObjRes = "BluePrinceExpansion.Props.statue_dais_pocket.obj";
        private const string KeyObjRes = "BluePrinceExpansion.Props.furnace_key.obj";
        private const string KeyIconRes = "BluePrinceExpansion.InventoryIcons.furnace_key_icon.png";
        private const string KeyInspectArtRes = "BluePrinceExpansion.InventoryIcons.furnace_key_inspect.png";

        // Exact flat west-facing front facet of Stone Arbor's circular statue dais
        // (center (73.2112, 46.3497), R=0.9068m, drum Y=0.755..1.341m, flat west facet X~72.330).
        // Drawer occupies Y=1.155..1.280m — cleanly above Gardener's Graft vine (Y<=1.08) and below dais top rim (1.341).
        private static readonly Vector3 DaisDrawerWorldPos = new Vector3(72.330f, 1.155f, 46.3434f);
        private static readonly Quaternion DaisDrawerWorldRot = Quaternion.Euler(0f, 90f, 0f); // local -Z faces -X (West toward player!)

        private static EastGardenRosewaryRewardController _instance;

        private GameObject _root;
        private GameObject _pocketGo;
        private GameObject _drawerGo;
        private BoxCollider _drawerSolidCollider;
        private GameObject _drawerOutlineGo;
        private GameObject _keyGo;
        private bool _spawnedToday;
        private float _nextSpawnTryAt;

        // Opening animation state
        private bool _animatingOpen;
        private float _openAnimElapsed;
        private const float OpenAnimDuration = 1.65f;
        private Vector3 _drawerClosedLocalPos;
        private Vector3 _drawerOpenLocalPos;

        // Daily item state (resets every morning)
        private bool _hasFurnaceKeyToday;
        private bool _keyPickedUpFromStatueToday;
        private bool _keyInsertedInFurnaceToday;

        public static bool HasFurnaceKeyToday => _instance != null && _instance._hasFurnaceKeyToday;

        internal static void CaptureQuickSave(QuickSave.WorldAndRoomsQuickSaveData dst)
        {
            if (dst == null || _instance == null) return;
            dst.EastGardenFurnaceKeyOwned = _instance._hasFurnaceKeyToday;
            dst.EastGardenKeyPickedUp = _instance._keyPickedUpFromStatueToday;
            dst.EastGardenKeyInserted = _instance._keyInsertedInFurnaceToday;
        }

        internal static void RestoreQuickSave(QuickSave.WorldAndRoomsQuickSaveData src)
        {
            if (src == null || _instance == null) return;
            _instance._hasFurnaceKeyToday = src.EastGardenFurnaceKeyOwned;
            _instance._keyPickedUpFromStatueToday = src.EastGardenKeyPickedUp;
            _instance._keyInsertedInFurnaceToday = src.EastGardenKeyInserted;
            _instance.RegisterFurnaceKeyEntry(_instance._hasFurnaceKeyToday);
            _instance.SyncKeyAvailability();
        }

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
#if DEBUG
            CustomInventoryIconRegistry.RegisterDebugCatalogSync(DebugEnsureInventoryRegistered);
            DebugTools.DebugInspectorRegistry.Register(
                DebugTools.DebugInspectCategory.Showcases,
                DebugTools.DebugViewerKind.ItemShowcase,
                "[Showcase] Furnace Key",
                () => ShowFurnaceKeyShowcase(isFirstDiscovery: true, previewHold: true),
                dedupeKey: "Showcase::FurnaceKey",
                order: 310,
                sourceFile: "EastGardenRosewaryRewardController.cs",
                sourceMethod: "ShowFurnaceKeyShowcase");
#endif
        }

        public void OnNewDay(int dayNumber)
        {
            try
            {
                if (_root != null) Object.Destroy(_root);
                _root = null;
                _pocketGo = null;
                _drawerGo = null;
                _drawerSolidCollider = null;
                _drawerOutlineGo = null;
                _keyGo = null;
                _spawnedToday = false;
                _animatingOpen = false;
                _openAnimElapsed = 0f;
                _hasFurnaceKeyToday = false;
                _keyPickedUpFromStatueToday = false;
                _keyInsertedInFurnaceToday = false;
                _nextSpawnTryAt = Time.unscaledTime + 2.45f;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[EastGardenRosewary] OnNewDay error: {ex.Message}");
            }
        }

        public void OnUpdate()
        {
            if (GridManager.Instance == null) return;

            float now = Time.unscaledTime;

            try
            {
                // 1. Lazily spawn the hidden dais drawer once East Garden is unlocked (or Rosewary already solved)
                if (!_spawnedToday && now >= _nextSpawnTryAt)
                {
                    _nextSpawnTryAt = now + 0.35f;
                    if (ExpansionSaveState.Current.EastGardenUnlocked || ExpansionSaveState.Current.EastGardenRosewaryCompleted)
                        TrySpawnStatueDrawer(allowSyncFallback: false);
                }

                // 2. Smooth westward slide-out reveal animation when Rosewary is first solved
                if (_animatingOpen && _drawerGo != null)
                {
                    _openAnimElapsed += Time.unscaledDeltaTime;
                    float t = Mathf.Clamp01(_openAnimElapsed / OpenAnimDuration);
                    float smooth = t * t * (3f - 2f * t);
                    _drawerGo.transform.localPosition = Vector3.Lerp(_drawerClosedLocalPos, _drawerOpenLocalPos, smooth);

                    if (t >= 1f)
                    {
                        _animatingOpen = false;
                        _drawerGo.transform.localPosition = _drawerOpenLocalPos;
                        SyncKeyAvailability();
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[EastGardenRosewary] OnUpdate error: {ex.Message}");
            }
        }


        // ====================================================================
        // Public Triggers & Integration Hooks
        // ====================================================================

        /// <summary>
        /// Called by EastGardenHedgeMazeController when Solution 2 (Rosewary: No Roses -> Statue) completes.
        /// Slides the hidden stone drawer out of Man Statue B's base/dais permanently and reveals the Furnace Key.
        /// </summary>
        public static void TriggerRosewaryStatueReveal()
        {
            if (_instance == null) return;
            _instance.TriggerRevealInternal(forceReplayAnim: false);
        }

#if DEBUG
        public static void DebugTriggerStatueReveal()
        {
            if (_instance == null) return;
            _instance.TriggerRevealInternal(forceReplayAnim: true);
        }

        public static void DebugPreviewClosedDrawer()
        {
            if (_instance == null) return;
            if (!_instance._spawnedToday) _instance.TrySpawnStatueDrawer();
            _instance._animatingOpen = false;
            _instance.ApplyDrawerVisualState(isOpen: false);
        }

        public static void DebugPreviewOpenDrawer()
        {
            if (_instance == null) return;
            if (!_instance._spawnedToday) _instance.TrySpawnStatueDrawer();
            _instance._animatingOpen = false;
            _instance._keyPickedUpFromStatueToday = false;
            _instance._hasFurnaceKeyToday = false;
            _instance._keyInsertedInFurnaceToday = false;
            _instance.ApplyDrawerVisualState(isOpen: true);
            if (_instance._keyGo != null) _instance._keyGo.SetActive(true);
        }

        public static void DebugGrantFurnaceKey()
        {
            if (_instance == null) return;
            _instance.GrantFurnaceKeyOwnership(showShowcase: false);
        }
#endif

        public static void MarkKeyInsertedIntoFurnace()
        {
            if (_instance == null) return;
            _instance._keyInsertedInFurnaceToday = true;
            _instance._hasFurnaceKeyToday = false;
            CustomInventoryIconRegistry.ClearItem(FurnaceKeyItemId);
        }

        public static void NotifyCrestForged()
        {
            if (_instance == null) return;
            _instance._hasFurnaceKeyToday = false;
            _instance._keyInsertedInFurnaceToday = false;
            CustomInventoryIconRegistry.ClearItem(FurnaceKeyItemId);
            _instance.SyncKeyAvailability();
        }

        private void TriggerRevealInternal(bool forceReplayAnim)
        {
            bool wasAlreadyOpen = ExpansionSaveState.Current.EastGardenRosewaryCompleted;
            if (!wasAlreadyOpen)
            {
                ExpansionSaveState.Current.EastGardenRosewaryCompleted = true;
                ExpansionSaveState.Save();
            }

            if (!_spawnedToday)
                TrySpawnStatueDrawer();

            if (_root == null || _drawerGo == null) return;

            if (!wasAlreadyOpen || forceReplayAnim)
            {
                // Play tactile stone-drawer slide-out reveal animation from flush inside the dais!
                _drawerGo.SetActive(true);
                _drawerGo.transform.localPosition = _drawerClosedLocalPos;
                if (_drawerOutlineGo != null) _drawerOutlineGo.SetActive(true);
                if (_pocketGo != null) _pocketGo.SetActive(true);
                if (_keyGo != null && !ExpansionSaveState.Current.MountHollyCrestForged && !_keyPickedUpFromStatueToday)
                    _keyGo.SetActive(true);

                _animatingOpen = true;
                _openAnimElapsed = 0f;

                Vector3 daisPos = _drawerGo != null ? _drawerGo.transform.position : _root.transform.position;
                ExpansionAudioService.PlayOneShot3D("Altar Rising", daisPos, 0.52f, 1.15f, maxDist: 18f, bus: MixerBus.BackgroundFx);
                ExpansionAudioService.PlayOneShot3D("Key Up 2", daisPos, 0.45f, 0.85f, maxDist: 14f, bus: MixerBus.Gameplay);
                ExpansionCore.DebugInfo("[EastGardenRosewary] Sliding open hidden stone drawer in Man Statue B's dais revealing the Furnace Key.");
            }
            else
            {
                ApplyDrawerVisualState(isOpen: true);
                SyncKeyAvailability();
            }
        }

        // ====================================================================
        // Hidden Statue Dais Drawer & Key Spawning
        // ====================================================================
        private void TrySpawnStatueDrawer(bool allowSyncFallback = true)
        {
            if (!allowSyncFallback)
            {
                bool ready = TravelMementoDisplay.IsSculptedPropReady(PocketObjRes, 0f)
                           & TravelMementoDisplay.IsSculptedPropReady(DrawerObjRes, 0.0014f)
                           & TravelMementoDisplay.IsSculptedPropReady(KeyObjRes, 0.0011f);
                if (!ready) return;
            }

            var master = TravelMementoDisplay.FindNativeMaterial(null, "Bequest__MasterMaterial");
            var outline = TravelMementoDisplay.FindNativeMaterial(null, "Outline");
            if (master == null) return;

            _root = new GameObject("CotR_RosewaryStatueCavity");
            _root.transform.position = DaisDrawerWorldPos;
            _root.transform.rotation = DaisDrawerWorldRot;
            ExteriorVisibilityCoordinator.RegisterEastGardenRankOverlayRoot(_root, rank: 4);

            // 1. Thin recessed dark stone shadow pocket (strictly inactive while drawer is closed!)
            _pocketGo = TravelMementoDisplay.SpawnSculptedPropLocal(
                "DaisPocket",
                PocketObjRes,
                _root.transform,
                Vector3.zero,
                Quaternion.identity,
                master,
                outline: null,
                outlineThickness: 0f,
                colliderSize: Vector3.zero,
                colliderCenter: Vector3.zero);

            // 2. Hidden V-faceted alabaster stone drawer (flush inside dais when closed; slides 32.5cm West when open!)
            _drawerClosedLocalPos = new Vector3(0f, 0f, -0.0020f);
            _drawerOpenLocalPos = new Vector3(0f, 0f, -0.325f);
            _drawerGo = TravelMementoDisplay.SpawnSculptedPropLocal(
                "DaisDrawer",
                DrawerObjRes,
                _root.transform,
                _drawerClosedLocalPos,
                Quaternion.identity,
                master,
                outline,
                outlineThickness: 0.0014f,
                colliderSize: Vector3.zero,
                colliderCenter: Vector3.zero);

            if (_drawerGo != null)
            {
                var outTf = _drawerGo.transform.Find("OUT_Mesh");
                if (outTf != null) _drawerOutlineGo = outTf.gameObject;
                // Physical solid collider on the open alabaster stone drawer so player cannot walk through it
                var solidCol = _drawerGo.AddComponent<BoxCollider>();
                solidCol.center = new Vector3(0f, 0.062f, 0.175f);
                solidCol.size = new Vector3(0.355f, 0.128f, 0.355f);
                solidCol.isTrigger = false;
                _drawerSolidCollider = solidCol;
            }

            // 3. Sculpted 3D Furnace Key resting cleanly on the drawer's dark velvet tray (Y = 0.080m, slides out with drawer!)
            Transform drawerParent = _drawerGo != null ? _drawerGo.transform : _root.transform;
            _keyGo = TravelMementoDisplay.SpawnSculptedPropLocal(
                "CotR_FurnaceKey_WorldProp",
                KeyObjRes,
                drawerParent,
                new Vector3(0f, 0.080f, 0.155f),
                Quaternion.Euler(0f, 58f, 0f),
                master,
                outline,
                outlineThickness: 0.0011f,
                colliderSize: new Vector3(0.36f, 0.24f, 0.34f),
                colliderCenter: new Vector3(0f, 0.06f, 0f));
            if (_keyGo != null)
            {
                _keyGo.transform.localScale = Vector3.one * 1.25f;
                var keyCol = _keyGo.GetComponentInChildren<Collider>(true);
                if (keyCol != null)
                {
                    BluePrinceFramework.Interaction.WorldInteractionService.Instance.Register(
                        new BluePrinceFramework.Interaction.DelegateWorldInteractable(
                            keyCol,
                            maxDistance: 4.2f,
                            onClick: PickupFurnaceKey,
                            canInteract: () => _spawnedToday && !_animatingOpen,
                            allowKeyE: true));
                }
            }

            bool isOpen = ExpansionSaveState.Current.EastGardenRosewaryCompleted;
            ApplyDrawerVisualState(isOpen);

            _spawnedToday = true;
            SyncKeyAvailability();
        }

        private void ApplyDrawerVisualState(bool isOpen)
        {
            if (_drawerGo != null)
            {
                // When closed, hide the drawer's ink outline and retract it flush into the dais so nothing telegraphs a secret box;
                // when open, slide it 32.5cm out westward with crisp ink outline & dark carved mortise pocket!
                _drawerGo.SetActive(isOpen);
                _drawerGo.transform.localPosition = isOpen ? _drawerOpenLocalPos : _drawerClosedLocalPos;
            }
            if (_drawerSolidCollider != null)
                _drawerSolidCollider.enabled = isOpen;
            if (_drawerOutlineGo != null)
                _drawerOutlineGo.SetActive(isOpen);
            if (_pocketGo != null)
                _pocketGo.SetActive(isOpen);
            if (!isOpen && _keyGo != null)
                _keyGo.SetActive(false);
        }

        private void SyncKeyAvailability()
        {
            if (_keyGo == null) return;
            bool shouldShowKey = ExpansionSaveState.Current.EastGardenRosewaryCompleted
                              && !ExpansionSaveState.Current.MountHollyCrestForged
                              && !_keyPickedUpFromStatueToday
                              && !_hasFurnaceKeyToday
                              && !_keyInsertedInFurnaceToday;
            _keyGo.SetActive(shouldShowKey);
        }

        private void PickupFurnaceKey()
        {
            _keyPickedUpFromStatueToday = true;
            if (_keyGo != null) _keyGo.SetActive(false);

            bool firstTime = !_hasFurnaceKeyToday;
            GrantFurnaceKeyOwnership(showShowcase: true, isFirstDiscovery: firstTime);
            SyncKeyAvailability();
        }

#if DEBUG
        /// <summary>Debug inspector: makes sure the key exists in the custom inventory registry (ownership unchanged).</summary>
        public static void DebugEnsureInventoryRegistered()
        {
            if (_instance != null) _instance.RegisterFurnaceKeyEntry(_instance._hasFurnaceKeyToday);
        }
#endif

        private static bool ShowFurnaceKeyShowcase(bool isFirstDiscovery, bool previewHold = false)
        {
            return NativeItemFoundShowcase.ShowEmbeddedProp(
                objResourceName: KeyObjRes,
                kicker: "A SOOT-STAINED",
                titleRich: "<size=122%>F</size>URNACE <size=122%>K</size>EY",
                description: "Warm to the touch, though no hearth burns nearby.",
                pitchDeg: -42f,
                isFirstDiscovery: isFirstDiscovery,
                previewHold: previewHold);
        }

        private void RegisterFurnaceKeyEntry(bool owned)
        {
            CustomInventoryIconRegistry.SetItemOwned(
                FurnaceKeyItemId,
                owned: owned,
                title: "Furnace Key",
                kicker: "A SOOT-STAINED",
                description: "Warm to the touch, though no hearth burns nearby.",
                iconResourceName: KeyIconRes,
                accentColor: new Color(0.88f, 0.58f, 0.26f, 1f),
                footer: "",
                inspectArtResourceName: KeyInspectArtRes);
        }

        private void GrantFurnaceKeyOwnership(bool showShowcase, bool isFirstDiscovery = true)
        {
            _hasFurnaceKeyToday = true;
            RegisterFurnaceKeyEntry(true);

            if (showShowcase)
            {
                ShowFurnaceKeyShowcase(isFirstDiscovery: isFirstDiscovery);
            }

            ExpansionCore.DebugInfo("[EastGardenRosewary] Player acquired the Furnace Key.");
        }
    }
}
