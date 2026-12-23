using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using Il2CppTMPro;
using UnityEngine;

namespace BluePrinceRooms
{
    /// <summary>
    /// Describes a 3-choice room upgrade offer presented through Blue Prince's native
    /// Estate Computer Upgrade Disk terminal (UPGRADE PROGRAM -> INTRO -> SELECTION -> THE PICK -> CONFIRM).
    /// </summary>
    public sealed class UpgradeOffer
    {
        /// <summary>Room name displayed on the terminal screen (e.g. "COMMISSARY").</summary>
        public string DisplayName { get; set; }

        /// <summary>Vanilla or custom Room Engine GameObject under /__SYSTEM/The Room Engines.</summary>
        public GameObject RoomEngine { get; set; }

        /// <summary>Base room floorplan card texture shown on HOVER TILE and TOP TILE.</summary>
        public Texture BaseCard { get; set; }

        /// <summary>Three upgrade variant card textures shown on TILE 1, TILE 2, and TILE 3.</summary>
        public Texture[] VariantCards { get; set; }

        /// <summary>Invoked when the player confirms YES on option 1, 2, or 3.</summary>
        public Action<int> OnConfirmed { get; set; }

        /// <summary>Optional callback invoked when the upgrade terminal closes (confirmed = true/false).</summary>
        public Action<bool> OnClosed { get; set; }
    }

    /// <summary>
    /// Public extension point allowing expansion modules (such as Yellow Mora-Jai Shop Upgrade Disks)
    /// to plug directly into Blue Prince's native Upgrade Disk computer terminal without duplicating Harmony patches.
    /// </summary>
    public static class UpgradeTerminalApi
    {
        private sealed class ProviderEntry
        {
            public string Id;
            public int Priority;
            public Func<UpgradeOffer> Provider;
        }

        private static readonly List<ProviderEntry> Providers = new List<ProviderEntry>();

        public static bool HasActiveOffer => UpgradeOfferPatch.Offered != null;

        public static void RegisterOfferProvider(string id, int priority, Func<UpgradeOffer> provider)
        {
            if (string.IsNullOrWhiteSpace(id) || provider == null) return;
            UnregisterOfferProvider(id);
            Providers.Add(new ProviderEntry { Id = id, Priority = priority, Provider = provider });
            Providers.Sort((a, b) => b.Priority.CompareTo(a.Priority));
        }

        public static void UnregisterOfferProvider(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return;
            for (int i = Providers.Count - 1; i >= 0; i--)
            {
                if (string.Equals(Providers[i].Id, id, StringComparison.OrdinalIgnoreCase))
                    Providers.RemoveAt(i);
            }
        }

        internal static UpgradeOffer TryPickExternalOffer()
        {
            for (int i = 0; i < Providers.Count; i++)
            {
                try
                {
                    var offer = Providers[i].Provider?.Invoke();
                    if (offer != null && offer.VariantCards != null && offer.VariantCards.Length >= 3)
                        return offer;
                }
                catch (Exception ex)
                {
                    Core.Log.Error($"[UpgradeTerminalApi] Provider '{Providers[i].Id}' threw: {ex}");
                }
            }
            return null;
        }
    }

    /// <summary>
    /// Integrates custom rooms (3 upgrade variants each) and external upgrade providers
    /// into Blue Prince's native Upgrade Disk computer terminal.
    /// Stores custom room upgrade levels &amp; placement counts via <see cref="RoomsSaveState"/>
    /// (<c>UserData/CornersOfTheRealm/saves/slot&lt;N&gt;/blueprince.rooms.json</c>).
    /// </summary>
    internal static class UpgradeSystem
    {
        internal static void ResetDirtyFlags()
        {
            RoomsSaveState.ResetCache();
        }

        internal static Dictionary<string, int> CaptureStagedLevels()
        {
            var dict = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in RoomRegistry.Rooms)
                if (r.Level > 0) dict[r.Package.EngineName] = r.Level;
            return dict;
        }

        internal static Dictionary<string, int> CaptureStagedPlaced()
        {
            var dict = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in RoomRegistry.Rooms)
                if (r.TimesPlaced > 0) dict[r.Package.EngineName] = r.TimesPlaced;
            return dict;
        }

        internal static void RestoreStagedState(Dictionary<string, int> levels, Dictionary<string, int> placed)
        {
            foreach (var room in RoomRegistry.Rooms)
            {
                room.TimesPlaced = (placed != null && placed.TryGetValue(room.Package.EngineName, out var cnt)) ? cnt : 0;
                int lvl = (room.HasUpgrades && levels != null && levels.TryGetValue(room.Package.EngineName, out var l) && l >= 0 && l <= 3) ? l : 0;
                if (lvl != room.Level) { room.Level = lvl; room.ApplyLevel(); }
            }
            RoomsSaveState.ReplaceLevelsAndPlaced(levels, placed);
        }

        internal static Dictionary<string, int> LoadLevels()
            => RoomsSaveState.GetCurrent()?.UpgradeLevels ?? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        internal static Dictionary<string, int> LoadPlaced()
            => RoomsSaveState.GetCurrent()?.TimesPlaced ?? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        internal static void ReadSlotState()
        {
            var data = RoomsSaveState.GetCurrent();
            var levels = data?.UpgradeLevels;
            var placed = data?.TimesPlaced;
            foreach (var room in RoomRegistry.Rooms)
            {
                room.TimesPlaced = (placed != null && placed.TryGetValue(room.Package.EngineName, out var cnt)) ? cnt : 0;
                int lvl = (room.HasUpgrades && levels != null && levels.TryGetValue(room.Package.EngineName, out var l) && l >= 0 && l <= 3) ? l : 0;
                if (lvl != room.Level) { room.Level = lvl; room.ApplyLevel(); }
            }
        }

        internal static void IncrementPlaced(CustomRoom room)
        {
            room.TimesPlaced++;
            RoomsSaveState.SetTimesPlaced(room.Package.EngineName, room.TimesPlaced);
        }

        internal static void ApplyChoice(CustomRoom room, int level)
        {
            room.Level = level;
            RoomsSaveState.SetUpgradeLevel(room.Package.EngineName, level);
            room.ApplyLevel();
            Core.DebugInfo($"Upgrade Disk: '{room.Package.Name}' upgraded to variant {level}.");
        }

        internal static UpgradeOffer PickOffer()
        {
            // 1. External providers (e.g. Yellow Mora-Jai Shop Upgrade Disks) run first in priority order
            var external = UpgradeTerminalApi.TryPickExternalOffer();
            if (external != null) return external;

            // 2. Otherwise fall back to custom rooms registered in RoomRegistry
#if DEBUG
            bool always = Core.AlwaysOfferUpgrades.Value;
#else
            const bool always = false;
#endif
            var eligible = RoomRegistry.Rooms
                .Where(r => r.HasUpgrades && r.Level == 0 && (always || r.TimesPlaced >= Core.MinTimesPlaced.Value))
                .ToList();
            if (eligible.Count == 0) return null;
            if (!always && UnityEngine.Random.value >= Core.UpgradeOfferChance.Value) return null;
            var picked = eligible[UnityEngine.Random.Range(0, eligible.Count)];
            return new UpgradeOffer
            {
                DisplayName = picked.Package.EngineName,
                RoomEngine = picked.Definition,
                BaseCard = picked.Card(0),
                VariantCards = new[] { picked.Card(1), picked.Card(2), picked.Card(3) },
                OnConfirmed = level => ApplyChoice(picked, level)
            };
        }
    }

    [HarmonyPatch(typeof(Fsm), nameof(Fsm.ProcessEvent))]
    internal static class UpgradeOfferPatch
    {
        internal static IntPtr DiskFsmPtr;
        internal static UpgradeOffer Offered;
        internal static bool Decided;
        internal static bool TilesDue;
        internal static bool Confirmed;
        private static int _picked;

        private static bool Prefix(Fsm __instance, FsmEvent fsmEvent)
        {
            if (DiskFsmPtr == IntPtr.Zero || __instance.Pointer != DiskFsmPtr || fsmEvent == null) return true;
            try { return HandleEvent(fsmEvent.Name); }
            catch (Exception ex) { Core.Log.Error($"Upgrade offer error: {ex}"); Offered = null; return true; }
        }

        private static bool HandleEvent(string ev)
        {
            int n = ev.StartsWith("Event ") && int.TryParse(ev.Substring(6), out var k) ? k : 0;
            if (Offered == null)
            {
                if (n < 4 || Decided) return true;
                Decided = true;
                Offered = UpgradeSystem.PickOffer();
                if (Offered == null) return true;
                TilesDue = true;
                Confirmed = false;
                _picked = 0;
                Core.DebugInfo($"[UpgradeTerminal] Intercepted terminal offer -> '{Offered.DisplayName}'.");
                return false;
            }
            if (n >= 1 && n <= 3)
            {
                _picked = n;
            }
            else if (ev == "deactivate")
            {
                // Player chose NO on UPGRADE - CONFIRM and returned to UPGRADE - THE PICK
                _picked = 0;
            }
            else if (ev == "activate" && _picked > 0 && !Confirmed)
            {
                Confirmed = true;
                Offered.OnConfirmed?.Invoke(_picked);
            }
            return false;
        }
    }

    internal static class UpgradeTerminal
    {
        private static readonly string[] Panels =
            { "UPGRADE PROGRAM", "UPGRADE - INTRO", "UPGRADE - SELECTION", "UPGRADE - THE PICK", "UPGRADE - CONFIRM" };

        private static IntPtr _cachedGridPtr = IntPtr.Zero;
        private static Transform _computerSystemRoot;
        private static Transform[] _panelTransforms;
        private static Transform _selectionTransform;
        private static TMP_Text _selectionHeadlineTmp;
        private static PlayMakerFSM _selectionFsm;
        private static PlayMakerFSM _selectionHoverFsm;
        private static Renderer _selectionHoverRenderer;
        private static Renderer _topTileRenderer;
        private static Renderer[] _choiceTileRenderers;
        private static float _nextDiskSearchAt;
        private static int _lastRoomCount = -1;

        public static void ResetForNewScene()
        {
            _cachedGridPtr = IntPtr.Zero;
            _computerSystemRoot = null;
            _panelTransforms = null;
            _selectionTransform = null;
            _selectionHeadlineTmp = null;
            _selectionFsm = null;
            _selectionHoverFsm = null;
            _selectionHoverRenderer = null;
            _topTileRenderer = null;
            _choiceTileRenderers = null;
            _nextDiskSearchAt = 0f;
            _lastRoomCount = -1;
            UpgradeOfferPatch.DiskFsmPtr = IntPtr.Zero;
            UpgradeOfferPatch.Offered = null;
            UpgradeOfferPatch.Decided = false;
            UpgradeOfferPatch.TilesDue = false;
            UpgradeOfferPatch.Confirmed = false;
        }

        public static void FindDiskSystem(int currentRoomCount = -1)
        {
            var gm = GridManager.Instance;
            IntPtr ptr = gm != null ? gm.Pointer : IntPtr.Zero;
            if (ptr != _cachedGridPtr)
            {
                ResetForNewScene();
                _cachedGridPtr = ptr;
            }

            if (UpgradeOfferPatch.DiskFsmPtr != IntPtr.Zero) return;

            float now = Time.unscaledTime;
            bool roomCountChanged = currentRoomCount >= 0 && currentRoomCount != _lastRoomCount;
            if (!roomCountChanged && now < _nextDiskSearchAt) return;

            _lastRoomCount = currentRoomCount;
            _nextDiskSearchAt = now + 5.0f;

            var t = FindInComputer("UPGRADE DISK SYSTEM", allowGlobalFallback: false);
            var fsm = t?.GetComponent<PlayMakerFSM>();
            if (fsm != null)
            {
                UpgradeOfferPatch.DiskFsmPtr = fsm.Fsm.Pointer;
                Core.DebugInfo("[UpgradeTerminal] Bound UPGRADE DISK SYSTEM FSM under Computer System.");
            }
        }

        public static void Tick()
        {
            if (!UpgradeOfferPatch.Decided) return;
            var offer = UpgradeOfferPatch.Offered;

            if (offer != null && UpgradeOfferPatch.TilesDue)
            {
                UpgradeOfferPatch.TilesDue = false;
                ApplyOfferToTerminal(offer);
                return;
            }

            // While UPGRADE - SELECTION is visible for an active offer, keep headline text synced in case
            // HOVER TILE's typewriter already grabbed the vanilla room name before LateUpdate ran.
            if (offer != null && _selectionTransform != null && _selectionTransform.gameObject.activeInHierarchy)
            {
                SyncSelectionHeadline(offer);
            }

            EnsurePanelCache();
            if (_panelTransforms != null)
            {
                for (int i = 0; i < _panelTransforms.Length; i++)
                {
                    var pt = _panelTransforms[i];
                    if (pt != null && pt.gameObject.activeInHierarchy) return;
                }
            }

            // All 5 upgrade terminal panels are now inactive -> session finished
            var closedOffer = UpgradeOfferPatch.Offered;
            bool wasConfirmed = UpgradeOfferPatch.Confirmed;
            UpgradeOfferPatch.Decided = false;
            UpgradeOfferPatch.Offered = null;
            UpgradeOfferPatch.Confirmed = false;

            if (_selectionFsm != null)
                _selectionFsm.enabled = true;

            if (closedOffer != null)
            {
                try { closedOffer.OnClosed?.Invoke(wasConfirmed); }
                catch (Exception ex) { Core.Log.Warning($"[UpgradeTerminal] OnClosed callback error: {ex.Message}"); }
            }
        }

        private static void ApplyOfferToTerminal(UpgradeOffer offer)
        {
            EnsureTileCaches();

            if (offer.BaseCard != null)
            {
                if (_topTileRenderer != null && _topTileRenderer.sharedMaterial != null)
                    _topTileRenderer.sharedMaterial.mainTexture = offer.BaseCard;
                if (_selectionHoverRenderer != null && _selectionHoverRenderer.sharedMaterial != null)
                    _selectionHoverRenderer.sharedMaterial.mainTexture = offer.BaseCard;
            }

            if (offer.VariantCards != null && _choiceTileRenderers != null)
            {
                for (int i = 0; i < 3 && i < offer.VariantCards.Length && i < _choiceTileRenderers.Length; i++)
                {
                    var tex = offer.VariantCards[i];
                    var r = _choiceTileRenderers[i];
                    if (tex != null && r != null)
                    {
                        var mat = r.material;
                        if (mat != null)
                        {
                            mat.mainTexture = tex;
                            if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);
                            if (mat.HasProperty("_RendererColor")) mat.SetColor("_RendererColor", Color.white);
                        }
                    }
                }
            }

            string displayName = string.IsNullOrWhiteSpace(offer.DisplayName)
                ? "FLOORPLAN"
                : offer.DisplayName.Trim().ToUpperInvariant();

            if (_selectionFsm != null)
            {
                var roomStr = _selectionFsm.FsmVariables.FindFsmString("SELECTED ROOM")
                    ?? _selectionFsm.FsmVariables.FindFsmString("selected ROOM");
                if (roomStr != null) roomStr.Value = displayName;

                var engineGo = _selectionFsm.FsmVariables.FindFsmGameObject("ROOM ENGINE")
                    ?? _selectionFsm.FsmVariables.FindFsmGameObject("room ENGINE");
                if (engineGo != null && offer.RoomEngine != null) engineGo.Value = offer.RoomEngine;

                _selectionFsm.enabled = false;
            }

            if (_selectionHoverFsm != null)
            {
                var hoverRoom = _selectionHoverFsm.FsmVariables.FindFsmString("Selected room")
                    ?? _selectionHoverFsm.FsmVariables.FindFsmString("selected room")
                    ?? _selectionHoverFsm.FsmVariables.FindFsmString("SELECTED ROOM");
                if (hoverRoom != null) hoverRoom.Value = displayName;
            }

            SyncSelectionHeadline(offer);
        }

        private static void SyncSelectionHeadline(UpgradeOffer offer)
        {
            if (_selectionHeadlineTmp == null || offer == null) return;
            string displayName = string.IsNullOrWhiteSpace(offer.DisplayName)
                ? "FLOORPLAN"
                : offer.DisplayName.Trim().ToUpperInvariant();
            string expected = $"{displayName} data has been";

            // Update HOVER TILE's "Selected room" string so its native typewriter builds the right headline.
            // NEVER overwrite "typing_text4" — HOVER TILE reuses typing_text4 for Line 2 ("found on this UPGRADE DISK..."),
            // and mutating typing_text4 would corrupt Line 2 and prevent State 4 from firing FINISHED!
            if (_selectionHoverFsm != null)
            {
                var hoverRoom = _selectionHoverFsm.FsmVariables.FindFsmString("Selected room")
                    ?? _selectionHoverFsm.FsmVariables.FindFsmString("selected room");
                if (hoverRoom != null && hoverRoom.Value != displayName)
                    hoverRoom.Value = displayName;
            }

            // Only patch description (on) (1) if it visibly holds a wrong room name
            string cur = _selectionHeadlineTmp.text ?? "";
            if (!string.IsNullOrEmpty(cur) && !expected.StartsWith(cur, StringComparison.Ordinal))
            {
                int len = Math.Min(cur.Length, expected.Length);
                _selectionHeadlineTmp.text = expected.Substring(0, len);
            }
        }

        private static void EnsurePanelCache()
        {
            if (_panelTransforms != null) return;
            var root = ResolveComputerSystemRoot(allowGlobalFallback: false);
            if (root == null) return;

            _panelTransforms = new Transform[Panels.Length];
            for (int i = 0; i < Panels.Length; i++)
                _panelTransforms[i] = root.Find(Panels[i]);
        }

        private static void EnsureTileCaches()
        {
            var root = ResolveComputerSystemRoot(allowGlobalFallback: true);
            if (root == null) return;

            if (_selectionTransform == null)
                _selectionTransform = root.Find("UPGRADE - SELECTION") ?? GameBridge.FindDeep(root, "UPGRADE - SELECTION");
            if (_selectionTransform != null)
            {
                if (_selectionFsm == null)
                    _selectionFsm = _selectionTransform.GetComponent<PlayMakerFSM>();
                var hoverTf = _selectionTransform.Find("HOVER TILE");
                if (hoverTf != null)
                {
                    if (_selectionHoverFsm == null) _selectionHoverFsm = hoverTf.GetComponent<PlayMakerFSM>();
                    if (_selectionHoverRenderer == null) _selectionHoverRenderer = hoverTf.GetComponent<Renderer>();
                }
                if (_selectionHeadlineTmp == null)
                {
                    var desc1 = _selectionTransform.Find("description (on) (1)");
                    if (desc1 != null) _selectionHeadlineTmp = desc1.GetComponent<TMP_Text>();
                }
            }

            var pickTf = root.Find("UPGRADE - THE PICK") ?? GameBridge.FindDeep(root, "UPGRADE - THE PICK");
            if (pickTf != null)
            {
                if (_topTileRenderer == null)
                    _topTileRenderer = pickTf.Find("TOP TILE")?.GetComponent<Renderer>();
                if (_choiceTileRenderers == null)
                {
                    _choiceTileRenderers = new Renderer[3];
                    for (int i = 0; i < 3; i++)
                        _choiceTileRenderers[i] = pickTf.Find($"TILE {i + 1}")?.GetComponent<Renderer>();
                }
            }
        }

        private static Transform ResolveComputerSystemRoot(bool allowGlobalFallback)
        {
            if (_computerSystemRoot != null && _computerSystemRoot.gameObject.scene.IsValid())
                return _computerSystemRoot;

            _computerSystemRoot = null;

            // Canonical Blue Prince level2 path: /UI OVERLAY CAM/Computer System (inactive until a terminal opens).
            // Finding /UI OVERLAY CAM (always active) + Transform.Find("Computer System") is O(1) and finds inactive children!
            var uiCam = GameObject.Find("/UI OVERLAY CAM");
            if (uiCam != null)
            {
                var underUi = uiCam.transform.Find("Computer System");
                if (underUi != null)
                {
                    _computerSystemRoot = underUi;
                    return _computerSystemRoot;
                }
            }

            var direct = GameObject.Find("/__SYSTEM/Computer System")
                ?? GameObject.Find("Computer System");
            if (direct != null)
            {
                _computerSystemRoot = direct.transform;
                return _computerSystemRoot;
            }

            var sys = GameObject.Find("/__SYSTEM");
            if (sys != null)
            {
                var found = sys.transform.Find("Computer System");
                if (found != null)
                {
                    _computerSystemRoot = found;
                    return _computerSystemRoot;
                }
            }

            if (allowGlobalFallback)
            {
                var fallback = GameBridge.Find<Transform>(x => x.name == "Computer System"); // perf-ok: one-shot TilesDue fallback only
                if (fallback != null)
                    _computerSystemRoot = fallback;
            }

            return _computerSystemRoot;
        }

        private static Transform FindInComputer(string name, bool allowGlobalFallback)
        {
            var root = ResolveComputerSystemRoot(allowGlobalFallback);
            if (root != null)
                return root.Find(name) ?? GameBridge.FindDeep(root, name);

            if (!allowGlobalFallback) return null;

            return GameBridge.Find<Transform>(x => // perf-ok: one-shot TilesDue fallback only
            {
                if (x.name != name) return false;
                for (var p = x.parent; p != null; p = p.parent)
                    if (p.name == "Computer System") return true;
                return false;
            });
        }
    }
}
