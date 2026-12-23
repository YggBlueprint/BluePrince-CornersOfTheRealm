using System;
using System.Collections.Generic;
using BluePrinceRooms;
using Il2Cpp;
using Il2CppTMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion
{
    /// <summary>
    /// Native Blueprint Menu Sigil Integration:
    /// - ZERO Unity IMGUI (`OnGUI`), ZERO floating gameplay HUD badges, ZERO `[F6]` hotkeys.
    /// - Hooks the 8 real vanilla Sigil icons directly under
    ///   `/UI OVERLAY CAM/MENU/Blue Print /SIGILS/sigils container/` with tight `BoxCollider`s
    ///   and subtle native selection frames parented straight onto each Sigil icon.
    /// - Clicking any Sigil opens a Royal-Scepter-style dark-scrim Inspect Overlay rendered on
    ///   the topmost Canvas (`sortingOrder = 500`, strictly above Layer 13 `DEN` / `OUTER ROOM` /
    ///   `PERMANENT ADDITIONS`), with mysterious, discovery-driven Blue Prince prose and crisp
    ///   thin-white-bordered `ATTUNE` / `RELEASE` / `ACTIVATE` buttons.
    /// </summary>
    public sealed class SigilUiController : IExpansionModule
    {
        public string Name => "SigilUiController";
        public int Priority => 10;

        private const string InspectModalOwner = "SigilUiController.SigilInspect";
        private const string BlueprintHoverCursorKey = "SigilUiController.BlueprintIconHover";
        private const string MapTargetingEscapeLockKey = "SigilUiController.MapTargeting";

        // Order: [0]=TopLeft(A9), [1]=TopRight(E9), [2]=BottomLeft(A1), [3]=BottomRight(E1)
        public static MoraJaiColor[] MoraJaiCornerOverride;

        private static readonly MoraJaiColor[] EmptyMoraJaiCorners =
            { MoraJaiColor.None, MoraJaiColor.None, MoraJaiColor.None, MoraJaiColor.None };

        private sealed class TintMaterialSlot
        {
            public Material Mat;
            public Color OriginalColor = Color.white;
            public Color OriginalEmission = Color.black;
            public Texture OriginalColorTex;
            public bool HasColorTex;
            public bool HasColor;
            public bool HasBaseColor;
            public bool HasTintColor;
            public bool HasFaceColor;
            public bool HasEmission;
        }

        private struct CachedMeshBound
        {
            public Transform Tf;
            public Bounds LocalBounds;
            public int Layer;
        }

        private sealed class HookedSigilIcon
        {
            public RealmMetadata Meta;
            public Transform IconTransform;
            public readonly List<Renderer> Renderers = new List<Renderer>();
            public readonly List<CachedMeshBound> MeshBounds = new List<CachedMeshBound>();
            public readonly List<SpriteRenderer> SpriteRenderers = new List<SpriteRenderer>();
            public readonly List<Color> OriginalSpriteColors = new List<Color>();
            public readonly List<TintMaterialSlot> MaterialSlots = new List<TintMaterialSlot>();
            public int LastTintMode = -1; // 0 = original white, 1 = attuned gold, 2 = hovered vivid gold
            public Rect LastScreenRect;
            public bool HasScreenRect;
        }

        private static Texture2D _texHoverGold;
        private static Texture2D _texAttunedGold;
        private static readonly Color HoverGoldColor = new Color(1.00f, 0.88f, 0.28f, 1f);
        private static readonly Color AttunedGoldColor = new Color(0.95f, 0.82f, 0.44f, 1f);

        private static readonly List<HookedSigilIcon> _hookedSigils = new List<HookedSigilIcon>();
        private static bool _sigilsHooked;
        private static HookedSigilIcon _hoveredSigil;
        private static float _nextSyncTime;

        // Expansion Permanent Unlocks Blueprint strip (smaller icons to the left of the Sigils row)
        private static readonly List<World.PermanentUnlockDefinition> _unlockedPermBuffer = new List<World.PermanentUnlockDefinition>(8);
        private static string _hoveredPermUnlockId;

        private static GameObject _envelope8Go;
        private static MeshRenderer _envelope8Renderer;
        private static Collider _envelope8Collider;
        private static Action _envelope8OnClick;

        private static bool _mapTargetingActive;
        private static bool _mapTargetingUseCustomCursor;
        private static bool _mapTargetingCloseBlueprintOnConsume = true;
        private static int _mapTargetStartFrame = -1;
        private static Func<string, bool> _mapTargetCallback;
        private static readonly Dictionary<Collider, int> _tileHoverColliders = new Dictionary<Collider, int>();

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            try
            {
                _sigilsHooked = false;
                _hookedSigils.Clear();
                _hoveredSigil = null;
                _mapTargetingActive = false;
#if DEBUG
                RegisterSigilDebugInspector();
#endif
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[SigilUiController] Initialize failed: {ex}");
            }
        }

        public void OnNewDay(int dayNumber)
        {
            try
            {
                _sigilsHooked = false;
                _hookedSigils.Clear();
                _hoveredSigil = null;
                _hoveredPermUnlockId = null;
                _envelope8Go = null;
                _envelope8Renderer = null;
                _envelope8Collider = null;
                _tileHoverColliders.Clear();
                _mapTargetingActive = false;
                _mapTargetingUseCustomCursor = false;
                _mapTargetingCloseBlueprintOnConsume = true;
                _mapTargetStartFrame = -1;
                _mapTargetCallback = null;
                _nextSyncTime = Time.unscaledTime + 0.11f;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[SigilUiController] OnNewDay failed: {ex}");
            }
        }

        public void OnUpdate()
        {
            try
            {
                if (GridManager.Instance == null) return;

                bool bpVisible = NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen();

                if (!_sigilsHooked && NativeBlueprintUi.SigilsContainerGo != null)
                {
                    HookVanillaSigilIcons();
                }

                if (_envelope8Go == null && _envelope8OnClick != null && ExpansionSaveState.Current.EighthRedLetterRead && bpVisible)
                {
                    TrySpawnEighthRedEnvelope();
                }
                SyncEighthRedEnvelopeVisibility(bpVisible);

                if (Time.unscaledTime >= _nextSyncTime)
                {
                    _nextSyncTime = Time.unscaledTime + 0.35f;
                    if (_sigilsHooked) RefreshSigilVisualStates();
                }

                if (!bpVisible)
                {
                    if (_hoveredSigil != null) { _hoveredSigil = null; RefreshSigilVisualStates(); }
                    _hoveredPermUnlockId = null;
                    NativeBlueprintUi.SetBlueprintHoverCursor(BlueprintHoverCursorKey, false);
                    NativeBlueprintUi.HideTooltip();
                    NativeBlueprintUi.HideSigilIndicators();
                    NativeBlueprintUi.HidePermanentUnlockIcons();
                    if (_mapTargetingActive) CancelBlueprintMapTargeting();
                    return;
                }

                if (NativeBlueprintUi.HasActiveModal)
                {
                    if (_hoveredSigil != null) { _hoveredSigil = null; RefreshSigilVisualStates(); }
                    _hoveredPermUnlockId = null;
                    NativeBlueprintUi.SetBlueprintHoverCursor(BlueprintHoverCursorKey, false);
                    NativeBlueprintUi.HideTooltip();
                    NativeBlueprintUi.HideSigilIndicators();
                    NativeBlueprintUi.HidePermanentUnlockIcons();
                    return;
                }

                if (_mapTargetingActive)
                {
                    if (_hoveredSigil != null) { _hoveredSigil = null; RefreshSigilVisualStates(); }
                    _hoveredPermUnlockId = null;
                    NativeBlueprintUi.SetBlueprintHoverCursor(BlueprintHoverCursorKey, false);
                    NativeBlueprintUi.HideSigilIndicators();
                    NativeBlueprintUi.HidePermanentUnlockIcons();
                    TickBlueprintMapTargeting();
                    return;
                }

                TickBlueprintIconPointer();
                UpdateSigilStripIndicators();
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[SigilUiController] OnUpdate failed: {ex}");
            }
        }


        // --------------------------------------------------------------------
        // Public Bridge API
        // --------------------------------------------------------------------
        public static bool IsBlueprintMenuOpen() => NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen();

        internal static void SetModalOwner(string ownerKey, bool active) => NativeBlueprintUi.SetModalOwner(ownerKey, active);

        public static void RegisterEighthRedEnvelopeCallback(Action onClick)
        {
            _envelope8OnClick = onClick;
            TrySpawnEighthRedEnvelope();
        }

        public static bool BeginBlueprintMapTargeting(
            string bannerText,
            Func<string, bool> onTileClicked,
            bool useParagliderCursor = false,
            bool useCoraricaScrollCursor = false,
            bool closeBlueprintOnConsume = true)
        {
            var bpGo = NativeBlueprintUi.BlueprintMenuGo;
            if (bpGo == null) return false;

            NativeBlueprintUi.CloseActiveModal();
            _mapTargetCallback = onTileClicked;
            _mapTargetingActive = true;
            _mapTargetingUseCustomCursor = useParagliderCursor || useCoraricaScrollCursor;
            _mapTargetingCloseBlueprintOnConsume = closeBlueprintOnConsume;
            _mapTargetStartFrame = Time.frameCount;

            EnsureTileHoverColliders(bpGo);
            NativeBlueprintUi.SetVanillaMenuLock(MapTargetingEscapeLockKey, true, blockEscape: true, blockTab: false, pauseBlueprintMenu: true);
            NativeBlueprintUi.ShowTopBanner(bannerText ?? "CHOOSE A DRAFTED ROOM UPON THE BLUEPRINT");
            if (useCoraricaScrollCursor)
                NativeBlueprintUi.ShowCoraricaScrollMapCursor();
            else if (useParagliderCursor)
                NativeBlueprintUi.ShowParagliderMapCursor();
            return true;
        }

        public static void CancelBlueprintMapTargeting(bool restoreBlueprintPointer = true)
        {
            _mapTargetingActive = false;
            _mapTargetingUseCustomCursor = false;
            _mapTargetingCloseBlueprintOnConsume = true;
            _mapTargetStartFrame = -1;
            _mapTargetCallback = null;
            NativeBlueprintUi.SetVanillaMenuLock(MapTargetingEscapeLockKey, false);
            NativeBlueprintUi.HideTopBanner();
            NativeBlueprintUi.HideReddingtonGlideThumbnail();
            NativeBlueprintUi.HideParagliderMapCursor(restoreBlueprintPointer);
        }

#if DEBUG
        /// <summary>Executes the active Blueprint map-targeting callback for a grid coordinate (e.g. "D7").</summary>
        public static bool SimulateMapTileClick(string coord)
        {
            if (!_mapTargetingActive || _mapTargetCallback == null) return false;
            bool closeOnConsume = _mapTargetingCloseBlueprintOnConsume;
            bool consumed = _mapTargetCallback(coord);
            if (consumed)
            {
                CancelBlueprintMapTargeting(restoreBlueprintPointer: !closeOnConsume);
                if (closeOnConsume)
                    NativeBlueprintUi.CloseVanillaBlueprintMenu();
            }
            return consumed;
        }
#endif

        // --------------------------------------------------------------------
        // Mysterious, Discovery-Driven Royal-Scepter-Style Sigil Inspect Overlay
        // (Equipping happens physically on the Entrance Hall round table;
        //  Blueprint Menu is purely for inspecting Mementos & triggering powers!)
        // --------------------------------------------------------------------
        public static void OpenSigilInspect(RealmId realm, bool newlyDiscoveredInSanctum = false)
        {
            if (realm == RealmId.MoraJai)
                MoraJaiHouseManager.RefreshCornersNow();

            var meta = SigilManager.MetaOf(realm);
            bool acquired = SigilManager.IsAcquired(realm);
            bool equipped = SigilManager.IsEquipped(realm);
            var power = ExpansionRegistry.GetPower(realm);

            GetMysteriousRealmCopy(realm, out string eyebrow, out string title1, out string title2, out string leadLine, out string hintLine, out _);

            if (newlyDiscoveredInSanctum)
                eyebrow = $"TRAVEL MEMENTO  •  {meta.DisplayName.ToUpperInvariant()}";

            // ZERO Blueprint ATTUNE / RELEASE buttons — physical pickup happens on the Entrance Hall table!
            // Show only direct activation buttons (Board Rail, Rest, Take Flight, Invoke) while carried.
            var actions = new List<BlueprintActionButton>();
            if (!newlyDiscoveredInSanctum && acquired && equipped && power != null && power.HasDirectActivation)
            {
                bool canNow = power.CanActivateNow(out _);
                actions.Add(new BlueprintActionButton
                {
                    Label = GetMysteriousActivateLabel(realm),
                    Primary = true,
                    Enabled = canNow,
                    OnClick = () =>
                    {
                        if (!power.CanActivateNow(out _))
                            return;

                        if (realm == RealmId.MoraJai)
                        {
                            MoraJaiColor matched = MoraJaiHouseManager.MatchedCornerColor;
                            if (matched != MoraJaiColor.None &&
                                NativeBlueprintUi.BeginMoraJaiOpenSequence(matched, () =>
                                {
                                    try { power.Activate(); }
                                    catch (Exception ex) { ExpansionCore.Log.Error($"[SigilUiController] Activate({realm}) error: {ex}"); }
                                }))
                            {
                                return;
                            }
                        }

                        NativeBlueprintUi.CloseActiveModal();
                        try { power.Activate(); }
                        catch (Exception ex) { ExpansionCore.Log.Error($"[SigilUiController] Activate({realm}) error: {ex}"); }
                    }
                });
            }

            MoraJaiColor[] corners = (realm == RealmId.MoraJai && acquired) ? GetLiveMoraJaiCorners() : null;

            NativeBlueprintUi.ShowSigilInspectOverlay(
                InspectModalOwner,
                realm,
                eyebrow,
                title1,
                title2,
                leadLine,
                hintLine,
                footerLine: null,
                meta.AccentColor,
                actions,
                optionalMoraJaiCorners: corners,
                closeWhenBlueprintCloses: !newlyDiscoveredInSanctum);
        }

        private static string GetMysteriousActivateLabel(RealmId realm)
        {
            return realm switch
            {
                RealmId.OrindaAries => "BOARD RAIL",
                RealmId.Eraja => "REST",
                RealmId.Corarica => "SEAL ROOM",
                RealmId.Nuance => "TAKE FLIGHT",
                RealmId.MoraJai => "INVOKE",
                _ => "ACTIVATE"
            };
        }

        private static void GetMysteriousRealmCopy(
            RealmId realm,
            out string eyebrow, out string title1, out string title2,
            out string leadLine, out string hintLine, out string poeticStatus)
        {
            var meta = SigilManager.MetaOf(realm);
            eyebrow = $"MEMENTO OF {meta.DisplayName.ToUpperInvariant()}";
            poeticStatus = "";

            switch (realm)
            {
                case RealmId.OrindaAries:
                    bool hasB2Express = ExpansionSaveState.Current.OrindianRailExpressUnlocked ||
                                        ExpansionSaveState.Current.B2RailSwitchTokenUnlocked;
                    title1 = "Minecart";
                    title2 = "Pass";
                    leadLine = hasB2Express
                        ? "Paired with the brass <color=#E4C068>B2 Rail-Switch Token</color>."
                        : "Stamped in black iron for the <color=#9CA8D4>subterranean rails</color>.";
                    hintLine = hasB2Express
                        ? "Carries you straight from the <color=#9CA8D4>Entrance Hall</color> to the <color=#9CA8D4>Orindian Castle entrance</color>."
                        : "Where the old tracks still run beneath Mt. Holly, distances fold to nothing.";
                    break;

                case RealmId.Verra:
                    title1 = "Turtleback";
                    title2 = "Rosary";
                    leadLine = "You feel more <color=#F08CB8>pious</color> already.";
                    hintLine = "Perhaps the <color=#F08CB8>Chapel</color> remembers older vows—and humble offerings cast in pairs.";
                    break;

                case RealmId.ArchAries:
                    title1 = "Loyalty";
                    title2 = "Card";
                    leadLine = "A brass-punched ledger of the <color=#E8CA54>Arch Aries</color> rail merchants.";
                    hintLine = "Honor seven honest dealings in the house's <color=#E8CA54>Shops</color>, and the eighth is forgiven.";
                    break;

                case RealmId.Eraja:
                    title1 = "Alarm";
                    title2 = "Clock";
                    leadLine = "A quiet pocket chime kept to <color=#BA90EB>Mt. Holly's</color> hours.";
                    hintLine = "In the stillness of any <color=#BA90EB>Bedroom</color>, it may borrow an hour's rest.";
                    break;

                case RealmId.Corarica:
                    title1 = "Permafrost";
                    title2 = "Charter";
                    leadLine = "Sealed in orange wax beneath the <color=#F09B56>snows of Corarica</color>.";
                    hintLine = "Once a day, stamp a drafted room upon the <color=#F09B56>Blueprint</color> to hold it in frost until tomorrow.";
                    break;

                case RealmId.FennAries:
                    title1 = "Evidence";
                    title2 = "Folder";
                    leadLine = "A crimson dossier bound in <color=#E46666>Fenn Aries</color> twine.";
                    hintLine = "While drafting, a single floorplan may be <color=#E46666>impounded</color>—and produced again when needed most.";
                    break;

                case RealmId.Nuance:
                    title1 = "Para";
                    title2 = "glider";
                    leadLine = "Folded silk and brass stays carrying the <color=#74CE88>eastern wind</color>.";
                    hintLine = "Once a day, choose a drafted room upon the <color=#74CE88>Blueprint</color> and descend without a step.";
                    break;

                case RealmId.MoraJai:
                    title1 = "Mora-Jai";
                    title2 = "Charm";
                    leadLine = "A small white box set with <color=#F0EFE4>four quiet panes</color>.";
                    hintLine = "When the <color=#F0EFE4>four corners</color> of the house agree in color, its secret awakens.";
                    break;

                default:
                    title1 = meta.AbilityTitle;
                    title2 = "";
                    leadLine = meta.Aspects;
                    hintLine = "";
                    break;
            }
        }

        // --------------------------------------------------------------------
        // Hook the 8 Real Vanilla Sigil Icons in `/UI OVERLAY CAM/MENU/Blue Print /SIGILS/sigils container/`
        // --------------------------------------------------------------------
        private static void EnsureSwatchTextures()
        {
            if (_texHoverGold == null) _texHoverGold = BuildSolidTex(HoverGoldColor);
            if (_texAttunedGold == null) _texAttunedGold = BuildSolidTex(AttunedGoldColor);
        }

        private static Texture2D BuildSolidTex(Color c)
        {
            var tex = new Texture2D(4, 4, TextureFormat.RGBA32, false) { hideFlags = HideFlags.DontUnloadUnusedAsset };
            var px = new Color[16];
            for (int i = 0; i < 16; i++) px[i] = c;
            tex.SetPixels(px);
            tex.Apply();
            return tex;
        }

        private static void HookVanillaSigilIcons()
        {
            var container = NativeBlueprintUi.SigilsContainerGo;
            if (container == null) return;

            EnsureSwatchTextures();
            _hookedSigils.Clear();

            for (int i = 0; i < SigilManager.AllRealms.Length; i++)
            {
                var meta = SigilManager.AllRealms[i];
                Transform iconTf = container.transform.Find(meta.UiChildName);
                if (iconTf == null) iconTf = GameBridge.FindDeep(container.transform, meta.UiChildName);
                if (iconTf == null) continue;

                // Remove any legacy 3D skewed frames if present
                var oldA = iconTf.Find("CotR_AttunedFrame");
                if (oldA != null) Object.Destroy(oldA.gameObject);
                var oldH = iconTf.Find("CotR_HoverFrame");
                if (oldH != null) Object.Destroy(oldH.gameObject);

                var entry = new HookedSigilIcon
                {
                    Meta = meta,
                    IconTransform = iconTf
                };

                var renderers = iconTf.GetComponentsInChildren<Renderer>(true);
                for (int rIdx = 0; rIdx < renderers.Length; rIdx++)
                {
                    var r = renderers[rIdx];
                    if (r == null) continue;
                    if (r.TryCast<ParticleSystemRenderer>() != null) continue;

                    entry.Renderers.Add(r);

                    var mf = r.GetComponent<MeshFilter>();
                    if (mf != null && mf.sharedMesh != null)
                    {
                        var lb = mf.sharedMesh.bounds;
                        if (lb.size.sqrMagnitude > 1e-6f)
                        {
                            entry.MeshBounds.Add(new CachedMeshBound
                            {
                                Tf = r.transform,
                                LocalBounds = lb,
                                Layer = r.gameObject.layer
                            });
                        }
                    }

                    var sr = r.TryCast<SpriteRenderer>();
                    if (sr != null)
                    {
                        entry.SpriteRenderers.Add(sr);
                        entry.OriginalSpriteColors.Add(sr.color);
                        continue;
                    }

                    var srcMats = r.sharedMaterials;
                    if (srcMats == null || srcMats.Length == 0) continue;

                    var cloned = new Material[srcMats.Length];
                    for (int mIdx = 0; mIdx < srcMats.Length; mIdx++)
                    {
                        var src = srcMats[mIdx];
                        if (src == null) continue;

                        var mat = new Material(src) { hideFlags = HideFlags.DontUnloadUnusedAsset };
                        bool hasColorTex = mat.HasProperty("_ColorTex");
                        bool hasColor = mat.HasProperty("_Color");
                        bool hasBase = mat.HasProperty("_BaseColor");
                        bool hasTint = mat.HasProperty("_TintColor");
                        bool hasFace = mat.HasProperty("_FaceColor");
                        bool hasEmiss = mat.HasProperty("_EmissionColor");

                        // If the shader ignores tint colors (e.g. Unlit/Texture), switch clone cleanly so hover highlight works
                        if (!hasColorTex && !hasColor && !hasBase && !hasTint && !hasFace)
                        {
                            var fallback = mat.mainTexture != null
                                ? (Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Color"))
                                : Shader.Find("Unlit/Color");
                            if (fallback != null)
                            {
                                var keepTex = mat.mainTexture;
                                mat.shader = fallback;
                                if (keepTex != null && mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", keepTex);
                                hasColor = mat.HasProperty("_Color");
                            }
                        }

                        Color origCol = Color.white;
                        if (hasBase) origCol = mat.GetColor("_BaseColor");
                        else if (hasColor) origCol = mat.GetColor("_Color");
                        else if (hasTint) origCol = mat.GetColor("_TintColor");
                        else if (hasFace) origCol = mat.GetColor("_FaceColor");

                        Color origEmiss = hasEmiss ? mat.GetColor("_EmissionColor") : Color.black;
                        Texture origColorTex = hasColorTex ? mat.GetTexture("_ColorTex") : null;

                        cloned[mIdx] = mat;
                        entry.MaterialSlots.Add(new TintMaterialSlot
                        {
                            Mat = mat,
                            OriginalColor = origCol,
                            OriginalEmission = origEmiss,
                            OriginalColorTex = origColorTex,
                            HasColorTex = hasColorTex,
                            HasColor = hasColor,
                            HasBaseColor = hasBase,
                            HasTintColor = hasTint,
                            HasFaceColor = hasFace,
                            HasEmission = hasEmiss
                        });
                    }
                    r.materials = cloned;
                }

                if (i == 0 && entry.Renderers.Count > 0)
                {
                    var r0 = entry.Renderers[0];
                    string shName = (r0.sharedMaterial != null && r0.sharedMaterial.shader != null) ? r0.sharedMaterial.shader.name : "none";
                    ExpansionCore.DebugInfo($"[SigilUiController] Sample Sigil '{meta.UiChildName}': layer={r0.gameObject.layer}, renderers={entry.Renderers.Count}, shader='{shName}', bounds={r0.bounds}.");
                }

                _hookedSigils.Add(entry);
            }

            _sigilsHooked = _hookedSigils.Count > 0;
            if (_sigilsHooked)
            {
                RefreshSigilVisualStates();
                TrySpawnEighthRedEnvelope();
                ExpansionCore.DebugInfo($"[SigilUiController] Hooked {_hookedSigils.Count}/8 native Blueprint Sigil icons.");
            }
        }

        private static void ApplySigilTint(HookedSigilIcon h, int mode)
        {
            if (h == null || h.LastTintMode == mode) return;
            h.LastTintMode = mode;

            EnsureSwatchTextures();
            bool useOrig = (mode == 0);
            Color target = mode == 2 ? HoverGoldColor : (mode == 1 ? AttunedGoldColor : Color.white);
            Texture2D targetSwatch = mode == 2 ? _texHoverGold : _texAttunedGold;

            for (int i = 0; i < h.SpriteRenderers.Count; i++)
            {
                var sr = h.SpriteRenderers[i];
                if (sr == null) continue;
                sr.color = useOrig ? h.OriginalSpriteColors[i] : target;
            }

            for (int i = 0; i < h.MaterialSlots.Count; i++)
            {
                var slot = h.MaterialSlots[i];
                if (slot.Mat == null) continue;

                if (slot.HasColorTex)
                    slot.Mat.SetTexture("_ColorTex", useOrig ? slot.OriginalColorTex : targetSwatch);
                if (slot.HasBaseColor)
                    slot.Mat.SetColor("_BaseColor", useOrig ? slot.OriginalColor : target);
                if (slot.HasColor)
                    slot.Mat.SetColor("_Color", useOrig ? slot.OriginalColor : target);
                if (slot.HasTintColor)
                    slot.Mat.SetColor("_TintColor", useOrig ? slot.OriginalColor : target);
                if (slot.HasFaceColor)
                    slot.Mat.SetColor("_FaceColor", useOrig ? slot.OriginalColor : target);
                if (slot.HasEmission)
                    slot.Mat.SetColor("_EmissionColor", useOrig ? slot.OriginalEmission : target * 0.65f);
            }
        }

        private static void RefreshSigilVisualStates()
        {
            for (int i = 0; i < _hookedSigils.Count; i++)
            {
                var h = _hookedSigils[i];
                if (h.IconTransform == null) continue;

                bool active = SigilManager.IsEquipped(h.Meta.Id);
                bool hovered = active && (h == _hoveredSigil);
                int mode = hovered ? 2 : (active ? 1 : 0);
                ApplySigilTint(h, mode);
            }
        }

        /// <summary>
        /// Projects the exact rendered world-space Bounds (all 8 corners) of a Sigil icon through the
        /// exact UI camera rendering its Unity layer — 100% immune to offset mesh pivots or camera parallax!
        /// </summary>
        private static bool TryComputeSigilScreenRect(HookedSigilIcon h, out Rect rect)
        {
            rect = default;
            if (h == null || h.IconTransform == null || !h.IconTransform.gameObject.activeInHierarchy)
                return false;

            int layer = h.IconTransform.gameObject.layer;
            bool hasBounds = false;
            Bounds combined = default;

            for (int i = 0; i < h.Renderers.Count; i++)
            {
                var r = h.Renderers[i];
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                layer = r.gameObject.layer;
                if (!hasBounds)
                {
                    combined = r.bounds;
                    hasBounds = true;
                }
                else
                {
                    combined.Encapsulate(r.bounds);
                }
            }

            var cam = NativeBlueprintUi.GetCameraForLayer(layer);
            if (cam == null) return false;

            if (!hasBounds || combined.size.sqrMagnitude < 1e-6f)
            {
                Vector3 sp = cam.WorldToScreenPoint(h.IconTransform.position);
                if (sp.z <= 0.1f) return false;
                float half = Mathf.Max(16f, Screen.height * 0.022f);
                rect = Rect.MinMaxRect(sp.x - half, sp.y - half, sp.x + half, sp.y + half);
                return true;
            }

            Vector3 c = combined.center;
            Vector3 e = combined.extents;
            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;
            int validCorners = 0;

            for (int sx = -1; sx <= 1; sx += 2)
            {
                for (int sy = -1; sy <= 1; sy += 2)
                {
                    for (int sz = -1; sz <= 1; sz += 2)
                    {
                        Vector3 corner = new Vector3(c.x + sx * e.x, c.y + sy * e.y, c.z + sz * e.z);
                        Vector3 p = cam.WorldToScreenPoint(corner);
                        if (p.z <= 0.05f) continue;
                        if (p.x < minX) minX = p.x;
                        if (p.x > maxX) maxX = p.x;
                        if (p.y < minY) minY = p.y;
                        if (p.y > maxY) maxY = p.y;
                        validCorners++;
                    }
                }
            }

            if (validCorners == 0) return false;

            // Enforce minimum readable hit/visual dimensions while preserving exact visual center
            float w = maxX - minX;
            float hh = maxY - minY;
            float minDim = Mathf.Max(20f, Screen.height * 0.024f);
            if (w < minDim) { float cx = (minX + maxX) * 0.5f; minX = cx - minDim * 0.5f; maxX = cx + minDim * 0.5f; }
            if (hh < minDim) { float cy = (minY + maxY) * 0.5f; minY = cy - minDim * 0.5f; maxY = cy + minDim * 0.5f; }

            rect = Rect.MinMaxRect(minX, minY, maxX, maxY);
            return true;
        }

        private static void UpdateSigilStripIndicators()
        {
            for (int i = 0; i < _hookedSigils.Count; i++)
            {
                var h = _hookedSigils[i];
                bool active = SigilManager.IsEquipped(h.Meta.Id);
                bool hovered = active && (h == _hoveredSigil);

                // Match Permanent Additions hover highlight directly on the Sigil icon itself!
                ApplySigilTint(h, hovered ? 2 : (active ? 1 : 0));

                if (!h.HasScreenRect)
                {
                    NativeBlueprintUi.SetSigilIndicator(i, default, false, null);
                    continue;
                }

                NativeBlueprintUi.SetSigilIndicator(i, h.LastScreenRect, active, null);
            }
        }

        private static void TickBlueprintIconPointer()
        {
            Vector2 mouse = new Vector2(Input.mousePosition.x, Input.mousePosition.y);
            float pad = Mathf.Max(5f, Screen.height * 0.006f);

            HookedSigilIcon hitSigil = null;
            float bestDist = float.MaxValue;

            // 1. Project screen-space bounds for all visible Sigil icons (for row anchoring),
            //    but only ACTIVE (equipped today) sigils are interactive/clickable!
            for (int i = 0; i < _hookedSigils.Count; i++)
            {
                var h = _hookedSigils[i];
                h.HasScreenRect = TryComputeSigilScreenRect(h, out h.LastScreenRect);
                if (!h.HasScreenRect) continue;
                if (!SigilManager.IsEquipped(h.Meta.Id)) continue;

                Rect r = h.LastScreenRect;
                if (mouse.x >= r.xMin - pad && mouse.x <= r.xMax + pad &&
                    mouse.y >= r.yMin - pad && mouse.y <= r.yMax + pad)
                {
                    float d = Vector2.Distance(mouse, r.center);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        hitSigil = h;
                    }
                }
            }

            // 2. Render & hit-test Expansion Permanent Unlocks (smaller crisp white icons to the LEFT of the Sigil icons!)
            World.PermanentUnlockDefinition hitPerm = TickExpansionPermanentUnlockIcons(mouse, pad);

            // 2b. Render & hit-test the permanent Crest of Mount Holly relic to the RIGHT of the 8 Sigils!
            bool hitMountHollyCrest = TickMountHollyCrestIcon(mouse, pad);

            // 3. Check optional 8th Red Envelope collider if neither Sigil nor Permanent Unlock nor Crest was hovered
            bool hitEnvelope8 = false;
            if (hitSigil == null && hitPerm == null && !hitMountHollyCrest && _envelope8Collider != null && _envelope8Go != null && _envelope8Go.activeInHierarchy)
            {
                var uiCam = NativeBlueprintUi.GetCameraForLayer(_envelope8Go.layer);
                if (uiCam != null)
                {
                    Ray ray = uiCam.ScreenPointToRay(Input.mousePosition);
                    var hits = Physics.RaycastAll(ray, 150f);
                    for (int i = 0; i < hits.Length; i++)
                    {
                        if (hits[i].collider == _envelope8Collider)
                        {
                            hitEnvelope8 = true;
                            break;
                        }
                    }
                }
            }

            _hoveredSigil = hitSigil;
            _hoveredPermUnlockId = hitPerm != null ? hitPerm.Id : null;

            // Swap Blueprint arrow pointer (1-CURSOR) to native base-game hand (5-POINTER) when hovering clickable icons
            NativeBlueprintUi.SetBlueprintHoverCursor(BlueprintHoverCursorKey, hitSigil != null || hitPerm != null || hitMountHollyCrest || hitEnvelope8);

            if (hitSigil != null)
            {
                // Native Blueprint standard: subtle in-place icon highlight only — zero floating hover tooltip boxes!
                if (Input.GetMouseButtonDown(0))
                {
                    OpenSigilInspect(hitSigil.Meta.Id);
                }
            }
            else if (hitPerm != null)
            {
                if (Input.GetMouseButtonDown(0))
                {
                    World.PermanentUnlockManager.OpenInspectOverlay(hitPerm);
                }
            }
            else if (hitMountHollyCrest)
            {
                if (Input.GetMouseButtonDown(0))
                {
                    OpenMountHollyCrestInspect();
                }
            }
            else if (hitEnvelope8 && _envelope8Go != null)
            {
                if (Input.GetMouseButtonDown(0))
                {
                    try { _envelope8OnClick?.Invoke(); } catch { /* ignore */ }
                }
            }
        }

#if DEBUG
        public static void DebugPreviewOrindaB2Inspect()
        {
            if (ExpansionSaveState.Current.AcquiredMementos != null &&
                !ExpansionSaveState.Current.AcquiredMementos.Contains(RealmId.OrindaAries.ToString()))
                ExpansionSaveState.Current.AcquiredMementos.Add(RealmId.OrindaAries.ToString());
            ExpansionSaveState.Current.OrindianRailExpressUnlocked = true;
            ExpansionSaveState.Current.B2RailSwitchTokenUnlocked = true;
            OpenSigilInspect(RealmId.OrindaAries, newlyDiscoveredInSanctum: false);
        }
#endif

        private static World.PermanentUnlockDefinition TickExpansionPermanentUnlockIcons(Vector2 mouse, float pad)
        {
            World.PermanentUnlockManager.GetUnlockedDefinitions(_unlockedPermBuffer);
            int count = _unlockedPermBuffer.Count;
            if (count == 0)
            {
                NativeBlueprintUi.HidePermanentUnlockIconsFrom(0);
                return null;
            }

            if (!TryComputeSigilRowAnchor(out float minSigilX, out _, out float sigilCenterY, out float sigilHeight))
            {
                NativeBlueprintUi.HidePermanentUnlockIconsFrom(0);
                return null;
            }

            // Smaller than the Sigil icons; tighten stride gracefully for 5+ icons so the strip stays clear of OUTER ROOM!
            float sizeRatio = count >= 5 ? 0.70f : 0.76f;
            float iconSize = Mathf.Clamp(sigilHeight * sizeRatio, Screen.height * 0.028f, Screen.height * 0.039f);
            float gapFromSigils = count >= 5 ? Mathf.Max(12f, iconSize * 0.34f) : Mathf.Max(14f, iconSize * 0.48f);
            float stride = count >= 5
                ? iconSize + Mathf.Max(7f, iconSize * 0.22f)
                : iconSize + Mathf.Max(10f, iconSize * 0.30f);

            World.PermanentUnlockDefinition hoveredDef = null;
            float bestDist = float.MaxValue;

            for (int i = 0; i < count; i++)
            {
                var def = _unlockedPermBuffer[i];
                var iconTex = NativeBlueprintUi.LoadEmbeddedPermanentUnlockPng(def.IconResourceName);
                if (iconTex == null) continue;

                float cx = minSigilX - gapFromSigils - iconSize * 0.5f - i * stride;
                float cy = sigilCenterY;
                Rect r = new Rect(cx - iconSize * 0.5f, cy - iconSize * 0.5f, iconSize, iconSize);

                bool isHit = mouse.x >= r.xMin - pad && mouse.x <= r.xMax + pad &&
                             mouse.y >= r.yMin - pad && mouse.y <= r.yMax + pad;
                if (isHit)
                {
                    float d = Vector2.Distance(mouse, r.center);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        hoveredDef = def;
                    }
                }

                bool hoveredVisual = hoveredDef == def || string.Equals(_hoveredPermUnlockId, def.Id, StringComparison.OrdinalIgnoreCase);
                NativeBlueprintUi.SetPermanentUnlockIcon(i, r, iconTex, hoveredVisual);
            }

            NativeBlueprintUi.HidePermanentUnlockIconsFrom(count);

            // Second pass: ensure hover visual state matches exact single winner this frame
            if (hoveredDef != null)
            {
                for (int i = 0; i < count; i++)
                {
                    var def = _unlockedPermBuffer[i];
                    var iconTex = NativeBlueprintUi.LoadEmbeddedPermanentUnlockPng(def.IconResourceName);
                    if (iconTex == null) continue;
                    float cx = minSigilX - gapFromSigils - iconSize * 0.5f - i * stride;
                    Rect r = new Rect(cx - iconSize * 0.5f, sigilCenterY - iconSize * 0.5f, iconSize, iconSize);
                    NativeBlueprintUi.SetPermanentUnlockIcon(i, r, iconTex, def == hoveredDef);
                }
            }
            else if (_hoveredPermUnlockId != null)
            {
                for (int i = 0; i < count; i++)
                {
                    var def = _unlockedPermBuffer[i];
                    var iconTex = NativeBlueprintUi.LoadEmbeddedPermanentUnlockPng(def.IconResourceName);
                    if (iconTex == null) continue;
                    float cx = minSigilX - gapFromSigils - iconSize * 0.5f - i * stride;
                    Rect r = new Rect(cx - iconSize * 0.5f, sigilCenterY - iconSize * 0.5f, iconSize, iconSize);
                    NativeBlueprintUi.SetPermanentUnlockIcon(i, r, iconTex, false);
                }
            }

            return hoveredDef;
        }

        private static bool TickMountHollyCrestIcon(Vector2 mouse, float pad)
        {
            if (!ExpansionSaveState.Current.MountHollyCrestForged)
            {
                NativeBlueprintUi.HideMountHollyCrestIcon();
                return false;
            }

            if (!TryComputeSigilRowAnchor(out _, out float maxSigilX, out float sigilCenterY, out float sigilHeight))
            {
                NativeBlueprintUi.HideMountHollyCrestIcon();
                return false;
            }

            var iconTex = NativeBlueprintUi.LoadEmbeddedPermanentUnlockPng("mount_holly_crest_icon.png");
            if (iconTex == null)
            {
                NativeBlueprintUi.HideMountHollyCrestIcon();
                return false;
            }

            // Align the hollow Mount Holly Crest to the exact height, vertical center, and inter-icon rhythm of the
            // 8 Sanctum Sigils in the gap between Nuance (maxSigilX ~1574px) and CALL IT A DAY (~1629px @ 1920w).
            float crestSize = Mathf.Clamp(sigilHeight * 1.04f, Screen.height * 0.037f, Screen.height * 0.044f);
            float uiScaleX = Screen.width / 1920f;
            float callItADayLeft = Screen.width * 0.8484f;
            float cx = 0.5f * (maxSigilX + callItADayLeft) - 3.5f * uiScaleX;
            float minCx = maxSigilX + 2f * uiScaleX + crestSize * 0.25f;
            float maxCx = callItADayLeft - 4f * uiScaleX - crestSize * 0.36f;
            if (minCx <= maxCx)
                cx = Mathf.Clamp(cx, minCx, maxCx);
            else
                cx = maxCx;
            float cy = sigilCenterY;
            Rect r = new Rect(cx - crestSize * 0.5f, cy - crestSize * 0.5f, crestSize, crestSize);

            bool active = SigilManager.IsMountHollyCrestEquipped();
            bool hovered = active &&
                           mouse.x >= r.xMin - pad && mouse.x <= r.xMax + pad &&
                           mouse.y >= r.yMin - pad && mouse.y <= r.yMax + pad;
            NativeBlueprintUi.SetMountHollyCrestIcon(r, iconTex, active, hovered);

            // Match the exact gold underline bar + diamond pip baseline used by the 8 Sanctum Sigils!
            Rect indicatorRect = new Rect(r.x, sigilCenterY - sigilHeight * 0.5f, r.width, sigilHeight);
            NativeBlueprintUi.SetSigilIndicator(8, indicatorRect, active, null);
            return hovered;
        }

        private static void OpenMountHollyCrestInspect(bool closeWhenBlueprintCloses = true)
        {
            var artTex = NativeBlueprintUi.LoadEmbeddedPermanentUnlockPng("mount_holly_crest_art.png");
            string commissionNote = Powers.BaronCrestCommission.IsUsedToday
                ? "The Baron's Commission has already been sealed today."
                : "Once each day while drafting, stamp any eligible floorplan from the Directory onto the table.";
            NativeBlueprintUi.ShowPermanentUnlockInspectOverlay(
                ownerKey: "MountHollyCrest.Inspect",
                artTex: artTex,
                eyebrow: "THE",
                title: "Crest of Mount Holly",
                unlockedLine1: "FORGED IN FIRE, TEMPERED IN <b><size=122%>BLUE</size></b>",
                unlockedLine2: "",
                benefitDescription: commissionNote,
                closeWhenBlueprintCloses: closeWhenBlueprintCloses);
        }

#if DEBUG
        private static void RegisterSigilDebugInspector()
        {
            // 1. All 8 Realm Travel Memento inspect cards + Crest of Mount Holly
            DebugTools.DebugInspectorRegistry.RegisterProvider(DebugTools.DebugInspectCategory.Cards, list =>
            {
                for (int i = 0; i < SigilManager.AllRealms.Length; i++)
                {
                    var meta = SigilManager.AllRealms[i];
                    var realm = meta.Id;
                    list.Add(new DebugTools.DebugInspectEntry
                    {
                        Category = DebugTools.DebugInspectCategory.Cards,
                        ViewerKind = DebugTools.DebugViewerKind.BlueprintModal,
                        Label = $"[Memento] {meta.DisplayName}",
                        File = "SigilUiController.cs",
                        Method = $"GetMysteriousRealmCopy({realm})",
                        DedupeKey = $"SigilInspect::{realm}",
                        Open = () => DebugOpenRealmInspect(realm)
                    });
                }

                list.Add(new DebugTools.DebugInspectEntry
                {
                    Category = DebugTools.DebugInspectCategory.Cards,
                    ViewerKind = DebugTools.DebugViewerKind.BlueprintModal,
                    Label = "[Memento] Crest of Mount Holly",
                    File = "SigilUiController.cs",
                    Method = "OpenMountHollyCrestInspect",
                    DedupeKey = "SigilInspect::MountHollyCrest",
                    Open = () =>
                    {
                        NativeBlueprintUi.CloseActiveModal();
                        OpenMountHollyCrestInspect(closeWhenBlueprintCloses: false);
                        return NativeBlueprintUi.HasActiveModal;
                    }
                });
            }, order: 150, providerKey: "SigilUiController.Mementos");

            // 2. All 8 Realm Travel Memento 3D showcases + Crest of Mount Holly 3D showcase (read directly from MementoFoundShowcase)
            DebugTools.DebugInspectorRegistry.RegisterProvider(DebugTools.DebugInspectCategory.Showcases, list =>
            {
                for (int i = 0; i < SigilManager.AllRealms.Length; i++)
                {
                    var meta = SigilManager.AllRealms[i];
                    var realm = meta.Id;
                    list.Add(new DebugTools.DebugInspectEntry
                    {
                        Category = DebugTools.DebugInspectCategory.Showcases,
                        ViewerKind = DebugTools.DebugViewerKind.ItemShowcase,
                        Label = $"[Memento 3D] {meta.DisplayName}",
                        File = "MementoFoundShowcase.cs",
                        Method = $"ShowForPreview({realm})",
                        DedupeKey = $"Showcase::Memento::{realm}",
                        Open = () => World.MementoFoundShowcase.ShowForPreview(realm, isFirstSanctumDiscovery: true)
                    });
                }

                list.Add(new DebugTools.DebugInspectEntry
                {
                    Category = DebugTools.DebugInspectCategory.Showcases,
                    ViewerKind = DebugTools.DebugViewerKind.ItemShowcase,
                    Label = "[Memento 3D] Crest of Mount Holly",
                    File = "MementoFoundShowcase.cs",
                    Method = "ShowMountHollyCrest",
                    DedupeKey = "Showcase::MountHollyCrest",
                    Open = () => World.MementoFoundShowcase.ShowMountHollyCrest(isFirstDiscovery: true, previewHold: true)
                });
            }, order: 100, providerKey: "MementoFoundShowcase.All");
        }

        private static bool DebugOpenRealmInspect(RealmId realm)
        {
            var meta = SigilManager.MetaOf(realm);
            GetMysteriousRealmCopy(
                realm,
                out string eyebrow, out string title1, out string title2,
                out string leadLine, out string hintLine, out string poeticStatus);
            string footer = !string.IsNullOrWhiteSpace(poeticStatus) ? poeticStatus : "Carried with you through the estate today.";
            MoraJaiColor[] corners = realm == RealmId.MoraJai ? GetLiveMoraJaiCorners() : null;

            NativeBlueprintUi.CloseActiveModal();
            NativeBlueprintUi.ShowSigilInspectOverlay(
                InspectModalOwner,
                realm,
                eyebrow,
                title1,
                title2,
                leadLine,
                hintLine,
                footer,
                meta.AccentColor,
                actions: null,
                optionalMoraJaiCorners: corners,
                closeWhenBlueprintCloses: false);
            return NativeBlueprintUi.HasActiveModal;
        }
#endif

        /// <summary>
        /// Projects a Sigil slot's exact visual screen rect even when its GameObject is inactive (unsolved),
        /// transforming cached local MeshFilter.sharedMesh.bounds through Transform.TransformPoint so the
        /// result is 100% immune to bottom-left offset mesh pivots.
        /// </summary>
        private static bool TryComputeSigilSlotScreenRect(HookedSigilIcon h, out Rect rect)
        {
            rect = default;
            if (h == null || h.IconTransform == null)
                return false;

            if (h.HasScreenRect)
            {
                rect = h.LastScreenRect;
                return true;
            }

            if (h.MeshBounds.Count == 0)
                return false;

            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;
            int validCorners = 0;

            for (int i = 0; i < h.MeshBounds.Count; i++)
            {
                var mb = h.MeshBounds[i];
                if (mb.Tf == null) continue;
                var cam = NativeBlueprintUi.GetCameraForLayer(mb.Layer);
                if (cam == null) continue;

                Vector3 c = mb.LocalBounds.center;
                Vector3 e = mb.LocalBounds.extents;
                for (int sx = -1; sx <= 1; sx += 2)
                {
                    for (int sy = -1; sy <= 1; sy += 2)
                    {
                        for (int sz = -1; sz <= 1; sz += 2)
                        {
                            Vector3 worldCorner = mb.Tf.TransformPoint(new Vector3(c.x + sx * e.x, c.y + sy * e.y, c.z + sz * e.z));
                            Vector3 p = cam.WorldToScreenPoint(worldCorner);
                            if (p.z <= 0.05f) continue;
                            if (p.x < minX) minX = p.x;
                            if (p.x > maxX) maxX = p.x;
                            if (p.y < minY) minY = p.y;
                            if (p.y > maxY) maxY = p.y;
                            validCorners++;
                        }
                    }
                }
            }

            if (validCorners == 0)
                return false;

            float w = maxX - minX;
            float hh = maxY - minY;
            float minDim = Mathf.Max(20f, Screen.height * 0.024f);
            if (w < minDim) { float cx = (minX + maxX) * 0.5f; minX = cx - minDim * 0.5f; maxX = cx + minDim * 0.5f; }
            if (hh < minDim) { float cy = (minY + maxY) * 0.5f; minY = cy - minDim * 0.5f; maxY = cy + minDim * 0.5f; }

            rect = Rect.MinMaxRect(minX, minY, maxX, maxY);
            return true;
        }

        /// <summary>
        /// Computes the exact screen-space left edge, right edge, vertical center, and icon height of the full
        /// 8 Sanctum Sigils row — completely independent of which or how many Sigils are currently unlocked.
        /// Uses rendered bounds for active Sigils and cached local mesh bounds for inactive slots so bottom-left
        /// mesh pivots never shift the row downward or cause horizontal drift on fresh/partial saves.
        /// </summary>
        private static bool TryComputeSigilRowAnchor(out float minSigilX, out float maxSigilX, out float sigilCenterY, out float sigilHeight)
        {
            minSigilX = float.MaxValue;
            maxSigilX = float.MinValue;
            float sumY = 0f;
            float sumH = 0f;
            int slotCount = 0;

            for (int i = 0; i < _hookedSigils.Count; i++)
            {
                if (!TryComputeSigilSlotScreenRect(_hookedSigils[i], out Rect slotRect))
                    continue;
                if (slotRect.xMin < minSigilX) minSigilX = slotRect.xMin;
                if (slotRect.xMax > maxSigilX) maxSigilX = slotRect.xMax;
                sumY += slotRect.center.y;
                sumH += slotRect.height;
                slotCount++;
            }

            if (slotCount > 0)
            {
                sigilCenterY = sumY / slotCount;
                sigilHeight = sumH / slotCount;
                return true;
            }

            // Fallback only if _hookedSigils has not been populated yet
            var container = NativeBlueprintUi.SigilsContainerGo;
            if (container != null)
            {
                int layer = container.transform.childCount > 0 ? container.transform.GetChild(0).gameObject.layer : container.layer;
                var cam = NativeBlueprintUi.GetCameraForLayer(layer);
                if (cam != null)
                {
                    float cMinX = float.MaxValue;
                    float cMaxX = float.MinValue;
                    float sy = 0f;
                    int n = 0;
                    for (int i = 0; i < container.transform.childCount; i++)
                    {
                        var ch = container.transform.GetChild(i);
                        if (ch == null) continue;
                        Vector3 sp = cam.WorldToScreenPoint(ch.position);
                        if (sp.z <= 0.1f) continue;
                        if (sp.x < cMinX) cMinX = sp.x;
                        if (sp.x > cMaxX) cMaxX = sp.x;
                        sy += sp.y;
                        n++;
                    }
                    if (n > 0)
                    {
                        float estH = Mathf.Max(36f, Screen.height * 0.044f);
                        minSigilX = cMinX;
                        maxSigilX = cMaxX + estH;
                        sigilCenterY = (sy / n) + estH * 0.5f;
                        sigilHeight = estH;
                        return true;
                    }
                }
            }

            sigilCenterY = 0f;
            sigilHeight = 0f;
            return false;
        }

        // --------------------------------------------------------------------
        // Native Blueprint Map-Targeting (Nuance Paraglider)
        // --------------------------------------------------------------------
        private static void EnsureTileHoverColliders(GameObject bpGo)
        {
            if (_tileHoverColliders.Count > 0) return;
            var thRoot = GameBridge.FindDeep(bpGo.transform, "Tile Hovers");
            if (thRoot == null) return;

            for (int i = 0; i < thRoot.childCount; i++)
            {
                var ch = thRoot.GetChild(i);
                if (ch == null || !ch.name.StartsWith("Tile Hover (", StringComparison.OrdinalIgnoreCase)) continue;
                int open = ch.name.IndexOf('(');
                int close = ch.name.IndexOf(')');
                if (open < 0 || close <= open) continue;
                if (!int.TryParse(ch.name.Substring(open + 1, close - open - 1), out int idx)) continue;

                var col = ch.GetComponent<Collider>();
                if (col == null) col = ch.GetComponentInChildren<Collider>(true);
                if (col != null) _tileHoverColliders[col] = idx;
            }
        }

        private static void TickBlueprintMapTargeting()
        {
            if (_mapTargetingUseCustomCursor)
                NativeBlueprintUi.TickParagliderMapCursor();

            if (Input.GetKeyDown(KeyCode.Escape) || Input.GetMouseButtonDown(1))
            {
                CancelBlueprintMapTargeting(restoreBlueprintPointer: true);
                return;
            }

            // Ignore the same-frame click that activated map targeting from the inspect overlay button
            if (Time.frameCount == _mapTargetStartFrame)
                return;

            if (NativeBlueprintUi.TickReddingtonGlideThumbnail())
            {
                CancelBlueprintMapTargeting(restoreBlueprintPointer: false);
                NativeBlueprintUi.CloseVanillaBlueprintMenu();
                return;
            }

            if (!Input.GetMouseButtonDown(0)) return;
            var uiCam = NativeBlueprintUi.UiCamera;
            if (uiCam == null) return;

            Ray ray = uiCam.ScreenPointToRay(Input.mousePosition);
            var hits = Physics.RaycastAll(ray, 150f);
            for (int i = 0; i < hits.Length; i++)
            {
                var col = hits[i].collider;
                if (col == null || !_tileHoverColliders.TryGetValue(col, out int tileNumber)) continue;

                int zeroIdx = tileNumber - 1;
                int colIdx = zeroIdx % 5;
                int rowIdx = zeroIdx / 5;
                char colChar = (char)('A' + Mathf.Clamp(colIdx, 0, 4));
                string coord = $"{colChar}{rowIdx + 1}";

                bool closeOnConsume = _mapTargetingCloseBlueprintOnConsume;
                bool consumed = _mapTargetCallback != null && _mapTargetCallback(coord);
                if (consumed)
                {
                    CancelBlueprintMapTargeting(restoreBlueprintPointer: !closeOnConsume);
                    if (closeOnConsume)
                        NativeBlueprintUi.CloseVanillaBlueprintMenu();
                    return;
                }
            }
        }

        // --------------------------------------------------------------------
        // Native Blueprint Extensions: 8th Red Envelope, B2 Castle Schematic
        // --------------------------------------------------------------------
        private static void TrySpawnEighthRedEnvelope()
        {
            if (_envelope8Go != null || _envelope8OnClick == null) return;
            if (!ExpansionSaveState.Current.EighthRedLetterRead) return;

            var bpGo = NativeBlueprintUi.BlueprintMenuGo;
            if (bpGo == null) return;

            var envContainer = GameBridge.FindDeep(bpGo.transform, "RED ENVELOPES");
            if (envContainer == null) return;

            var env1 = envContainer.Find("Envelope 1");
            var env5 = envContainer.Find("Envelope 5");
            var env6 = envContainer.Find("Envelope 6");
            var env7 = envContainer.Find("Envelope 7");
            if (env1 == null) return;

            _envelope8Go = Object.Instantiate(env1.gameObject, envContainer, false);
            _envelope8Go.name = "Envelope 8";
            _envelope8Go.SetActive(true);

            var fsms = _envelope8Go.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++) Object.Destroy(fsms[i]);

            if (env5 != null && env6 != null && env7 != null)
            {
                Vector3 colStep = env6.localPosition - env5.localPosition;
                _envelope8Go.transform.localPosition = env7.localPosition + colStep;
            }
            else if (env6 != null && env5 != null)
            {
                _envelope8Go.transform.localPosition = env6.localPosition + new Vector3(0f, -0.7f, 0f);
            }

            _envelope8Collider = _envelope8Go.GetComponent<Collider>();
            if (_envelope8Collider == null)
            {
                var box = _envelope8Go.AddComponent<BoxCollider>();
                box.size = new Vector3(1.0f, 0.7f, 0.4f);
                _envelope8Collider = box;
            }

            _envelope8Renderer = _envelope8Go.GetComponent<MeshRenderer>();
            SyncEighthRedEnvelopeVisibility(NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen());
        }

        private static void SyncEighthRedEnvelopeVisibility(bool bpVisible)
        {
            if (_envelope8Go == null) return;
            bool show = bpVisible && ExpansionSaveState.Current.EighthRedLetterRead;
            if (_envelope8Renderer != null && _envelope8Renderer.enabled != show)
                _envelope8Renderer.enabled = show;
            if (_envelope8Collider != null && _envelope8Collider.enabled != show)
                _envelope8Collider.enabled = show;
        }

        public static MoraJaiColor[] GetLiveMoraJaiCorners()
        {
            if (MoraJaiCornerOverride != null && MoraJaiCornerOverride.Length == 4)
                return MoraJaiCornerOverride;

            return EmptyMoraJaiCorners;
        }
    }
}
