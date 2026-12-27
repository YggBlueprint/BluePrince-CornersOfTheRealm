using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BluePrinceFramework.Interaction;
using BluePrinceFramework.UI;
using BluePrinceRooms;
using Il2Cpp;
using Il2CppBluePrince.Inputs;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// Reusable registry for standard (non-memento) custom items in Blue Prince's native
    /// Blueprint Menu `Inventory` grid (`/UI OVERLAY CAM/MENU/Blue Print /Inventory`, `Inventory Icons` + `UpdateIcons`).
    ///
    /// Custom Blueprint inventory icon registration:
    /// - Lazily clones vanilla `Compass Icon` (`sharedassets2`), strips its PlayMakerFSMs so it never opens Compass inspect,
    ///   replaces its mesh with an exact `3.50 x 1.97` XZ `+Y`-facing quad (`HideFlags.DontUnloadUnusedAsset`), and swaps
    ///   `_MainTex` to the custom item's embedded 512x288 white-line-art PNG.
    /// - Appends/removes the hidden template in `"Inventory Icons"` and triggers `UpdateIcons` so Blue Prince's native
    ///   layout FSM slots the custom icon right alongside Compass, Shovel, and Lockpick Kit.
    /// - On mouse click while the Blueprint Menu is visible, raycasts through `/UI OVERLAY CAM` and opens a clean
    ///   `NativeBlueprintUi.ShowBlueprintInspectCard` for the clicked custom item (zero raycasts when Blueprint is closed).
    /// </summary>
    public sealed class CustomInventoryIconRegistry : IExpansionModule
    {
        public string Name => "Custom Blueprint Inventory Icon Registry";
        public int Priority => 5;

        private const string IconPrefix = "CotR_InvIcon_";
        private const string InspectModalKey = "CotR_CustomInventoryInspect";
        private const string HoverCursorKey = "CustomInventoryIconRegistry.Hover";

        private sealed class ItemEntry
        {
            public string Id;
            public string Title;
            public string Kicker;
            public string Description;
            public string Footer;
            public string IconResource;
            public string InspectArtResource;
            public Texture2D CachedInspectTex;
            public Color AccentColor;
            public bool Owned;
            public bool InProxy;
#if DEBUG
            public string SourceFile;
            public string SourceMethod;
#endif
            public GameObject TemplateGo;
        }

        private sealed class SpawnedIconHandle
        {
            public ItemEntry Entry;
            public Transform Root;
            public MeshRenderer Renderer;
            public GameObject HighlightGo;
            public ControllerSelectable Selectable;
        }

        private static readonly Dictionary<string, ItemEntry> Entries = new Dictionary<string, ItemEntry>(StringComparer.OrdinalIgnoreCase);
        private static readonly List<ItemEntry> EntryList = new List<ItemEntry>();
        private static readonly List<SpawnedIconHandle> _spawnedHandles = new List<SpawnedIconHandle>();

        private static GameObject _cachedCompassIconTemplate;
        private static GameObject _hiddenTemplatePool;
        private static Mesh _cachedIconQuadMesh;
        private static bool _dirty;
        private static float _nextSyncAt;
        private static float _nextHandleRefreshAt;
        private static Camera _cachedUiCam;
        private static Transform _cachedInventoryTf;
        private static GameObject _hoveredHighlightGo;

        public static void SetItemOwned(
            string itemId,
            bool owned,
            string title,
            string kicker,
            string description,
            string iconResourceName,
            Color accentColor,
            string footer = "Expansion Relic • Blueprint Inventory",
            string inspectArtResourceName = null,
            [System.Runtime.CompilerServices.CallerFilePath] string callerFile = null,
            [System.Runtime.CompilerServices.CallerMemberName] string callerMember = null)
        {
            if (string.IsNullOrEmpty(itemId)) return;

            if (!Entries.TryGetValue(itemId, out var entry))
            {
                entry = new ItemEntry { Id = itemId };
                Entries[itemId] = entry;
                EntryList.Add(entry);
            }

            bool changed = entry.Owned != owned;
            entry.Owned = owned;
            entry.Title = title ?? itemId;
            entry.Kicker = kicker ?? "EXPANSION ITEM";
            entry.Description = description ?? "";
            entry.Footer = footer ?? "";
            entry.IconResource = iconResourceName;
            if (!string.Equals(entry.InspectArtResource, inspectArtResourceName, StringComparison.Ordinal))
            {
                entry.InspectArtResource = inspectArtResourceName;
                entry.CachedInspectTex = null;
            }
            entry.AccentColor = accentColor;
#if DEBUG
            if (!string.IsNullOrEmpty(callerFile))
            {
                entry.SourceFile = System.IO.Path.GetFileName(callerFile);
                entry.SourceMethod = callerMember;
            }
#endif

            if (changed || (owned && !entry.InProxy))
            {
                _dirty = true;
                _nextSyncAt = 0f;
            }
        }

        public static void ClearItem(string itemId)
        {
            if (string.IsNullOrEmpty(itemId)) return;
            if (!Entries.TryGetValue(itemId, out var entry)) return;
            if (entry.Owned || entry.InProxy)
            {
                entry.Owned = false;
                _dirty = true;
                _nextSyncAt = 0f;
            }
        }

        /// <summary>
        /// Forces every currently owned custom Blueprint inventory icon to re-sync into
        /// <c>Inventory Icons</c> after QuickLoad's <c>InventoryManager.Restore</c> resets the proxy.
        /// </summary>
        public static void ForceResyncAll()
        {
            _cachedUiCam = null;
            _cachedInventoryTf = null;
            _spawnedHandles.Clear();
            _nextHandleRefreshAt = 0f;
            SetHoveredHighlight(null);
            NativeBlueprintUi.SetBlueprintHoverCursor(HoverCursorKey, false);
            for (int i = 0; i < EntryList.Count; i++)
                EntryList[i].InProxy = false;
            _dirty = true;
            _nextSyncAt = 0f;
            if (TrySyncWithBlueprintInventory())
                _dirty = false;
        }

        public void Initialize(HarmonyLib.Harmony harmony)
        {
#if DEBUG
            DebugTools.DebugInspectorRegistry.RegisterProvider(DebugTools.DebugInspectCategory.Cards, list =>
            {
                DebugEnsureCatalogRegistered();
                for (int i = 0; i < EntryList.Count; i++)
                {
                    int idx = i;
                    var e = EntryList[idx];
                    list.Add(new DebugTools.DebugInspectEntry
                    {
                        Category = DebugTools.DebugInspectCategory.Cards,
                        ViewerKind = DebugTools.DebugViewerKind.BlueprintModal,
                        Label = "[Item] " + (e.Title ?? e.Id),
                        File = e.SourceFile ?? "CustomInventoryIconRegistry.cs",
                        Method = e.SourceMethod ?? "SetItemOwned",
                        DedupeKey = "InvItem::" + e.Id,
                        Open = () => DebugOpenInspect(idx)
                    });
                }
            }, order: 100, providerKey: "CustomInventoryIconRegistry");
#endif
        }

        public void OnNewDay(int dayNumber)
        {
            // Scene reloads on new day -> proxy references reset cleanly; owning modules re-assert persistent items!
            _cachedUiCam = null;
            _cachedInventoryTf = null;
            _spawnedHandles.Clear();
            _nextHandleRefreshAt = 0f;
            SetHoveredHighlight(null);
            NativeBlueprintUi.SetBlueprintHoverCursor(HoverCursorKey, false);
            for (int i = 0; i < EntryList.Count; i++)
            {
                EntryList[i].InProxy = false;
                EntryList[i].Owned = false;
            }
            _dirty = true;
            _nextSyncAt = Time.unscaledTime + 0.85f;
        }

        public void OnUpdate()
        {
            try
            {
                if (GridManager.Instance == null) return;

                if (_dirty && Time.unscaledTime >= _nextSyncAt)
                {
                    if (TrySyncWithBlueprintInventory())
                        _dirty = false;
                    else
                        _nextSyncAt = Time.unscaledTime + 0.75f;
                }

                // Hover + click-to-inspect ONLY when Blueprint Menu is actively open and >= 1 custom item is owned
                if (EntryList.Count == 0 || !HasAnyOwnedItem() ||
                    NativeBlueprintUi.HasActiveModal || NativeItemFoundShowcase.IsActive ||
                    !NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen())
                {
                    SetHoveredHighlight(null);
                    NativeBlueprintUi.SetBlueprintHoverCursor(HoverCursorKey, false);
                    return;
                }

                ItemEntry mouseHovered = HitTestHoveredCustomItem(
                    new Vector2(Input.mousePosition.x, Input.mousePosition.y),
                    out GameObject mouseHighlight,
                    out ItemEntry ctrlHovered,
                    out GameObject ctrlHighlight);

                ItemEntry hovered = mouseHovered ?? ctrlHovered;
                GameObject hoveredHighlight = mouseHovered != null ? mouseHighlight : ctrlHighlight;
                SetHoveredHighlight(hoveredHighlight);
                NativeBlueprintUi.SetBlueprintHoverCursor(HoverCursorKey, hovered != null);

                ItemEntry toOpen = null;
                if (mouseHovered != null && Input.GetMouseButtonDown(0))
                    toOpen = mouseHovered;
                else if (ctrlHovered != null && ExpansionInputService.IsUiConfirmDown())
                    toOpen = ctrlHovered;

                if (toOpen != null)
                {
                    SetHoveredHighlight(null);
                    NativeItemFoundShowcase.PlaySoftClickSound();
                    OpenItemInspectModal(toOpen);
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[CustomInventoryIconRegistry] OnUpdate note: {ex.Message}");
            }
        }


        private static bool TrySyncWithBlueprintInventory()
        {
            var uiCamGo = GameObject.Find("/UI OVERLAY CAM");
            var invUiTf = uiCamGo != null ? uiCamGo.transform.Find("MENU/Blue Print /Inventory") : null;
            if (invUiTf == null) return false;
            _cachedInventoryTf = invUiTf;

            PlayMakerArrayListProxy iconsProxy = null;
            var proxies = invUiTf.GetComponents<PlayMakerArrayListProxy>();
            for (int i = 0; i < proxies.Length; i++)
            {
                var px = proxies[i];
                if (px != null && px.arrayList != null &&
                    string.Equals(px.referenceName, "Inventory Icons", StringComparison.OrdinalIgnoreCase))
                {
                    iconsProxy = px;
                    break;
                }
            }
            if (iconsProxy == null) return false;

            bool anyModified = false;
            var al = iconsProxy.arrayList;

            for (int i = 0; i < EntryList.Count; i++)
            {
                var entry = EntryList[i];
                if (entry.Owned)
                {
                    var tpl = EnsureItemTemplate(entry);
                    if (tpl == null) return false; // retry next tick if Compass Icon not resolved yet

                    if (!ArrayListContainsGameObject(al, tpl))
                    {
                        al.Add(tpl);
                        anyModified = true;
                    }
                    entry.InProxy = true;
                }
                else if (entry.InProxy || entry.TemplateGo != null)
                {
                    if (entry.TemplateGo != null && RemoveFromArrayList(al, entry.TemplateGo))
                        anyModified = true;

                    // Also destroy any already-instantiated clone under Inventory so it disappears immediately!
                    if (DestroySpawnedClones(invUiTf, IconPrefix + entry.Id))
                        anyModified = true;

                    entry.InProxy = false;
                }
            }

            if (anyModified)
            {
                var fsms = invUiTf.GetComponents<PlayMakerFSM>();
                for (int i = 0; i < fsms.Length; i++)
                {
                    if (fsms[i] != null && fsms[i].Fsm.HasEvent("UpdateIcons"))
                        fsms[i].SendEvent("UpdateIcons");
                }
                _nextHandleRefreshAt = 0f;
                ExpansionCore.DebugInfo("[CustomInventoryIconRegistry] Synced custom items into Blueprint Inventory Icons.");
            }
            return true;
        }

        private static bool ArrayListContainsGameObject(Il2CppSystem.Collections.ArrayList al, GameObject target)
        {
            if (al == null || target == null) return false;
            string wantName = target.name;
            for (int i = 0; i < al.Count; i++)
            {
                var obj = al[i];
                if (obj == null) continue;
                var go = obj.TryCast<GameObject>();
                if (go != null && (go.Pointer == target.Pointer || string.Equals(go.name, wantName, StringComparison.Ordinal)))
                    return true;
            }
            return false;
        }

        private static bool RemoveFromArrayList(Il2CppSystem.Collections.ArrayList al, GameObject target)
        {
            if (al == null || target == null) return false;
            string wantName = target.name;
            bool removed = false;
            for (int i = al.Count - 1; i >= 0; i--)
            {
                var obj = al[i];
                if (obj == null) continue;
                var go = obj.TryCast<GameObject>();
                if (go != null && (go.Pointer == target.Pointer || string.Equals(go.name, wantName, StringComparison.Ordinal)))
                {
                    al.RemoveAt(i);
                    removed = true;
                }
            }
            return removed;
        }

        private static bool DestroySpawnedClones(Transform invUiTf, string baseName)
        {
            bool destroyed = false;
            var all = invUiTf.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
            {
                var t = all[i];
                if (t == null || t == invUiTf) continue;
                if (t.name != null && t.name.StartsWith(baseName, StringComparison.Ordinal))
                {
                    Object.Destroy(t.gameObject);
                    destroyed = true;
                }
            }
            return destroyed;
        }

        private static GameObject EnsureItemTemplate(ItemEntry entry)
        {
            if (entry.TemplateGo != null) return entry.TemplateGo;

            if (_cachedCompassIconTemplate == null)
                _cachedCompassIconTemplate = FindVanillaCompassIconPrefab();
            if (_cachedCompassIconTemplate == null) return null;

            var iconTex = LoadEmbeddedIconTexture(entry.IconResource);
            if (iconTex == null) return null;

            EnsureIconQuadMesh();

            if (_hiddenTemplatePool == null)
            {
                _hiddenTemplatePool = new GameObject("CotR_CustomInvIconPool");
                _hiddenTemplatePool.SetActive(false);
                Object.DontDestroyOnLoad(_hiddenTemplatePool);
                _hiddenTemplatePool.hideFlags = HideFlags.DontUnloadUnusedAsset;
            }

            // Keep template activeSelf == true (matching vanilla Compass Icon prefab) inside an inactive pool parent
            // so Inventory's UpdateIcons Instantiate(tpl, slotParent) spawns immediately visible clones!
            var tpl = Object.Instantiate(_cachedCompassIconTemplate, _hiddenTemplatePool.transform, false);
            tpl.name = IconPrefix + entry.Id;
            tpl.SetActive(true);
            tpl.hideFlags = HideFlags.DontUnloadUnusedAsset;

            // Strip vanilla PlayMakerFSMs so clicking our custom icon never triggers Compass inspect!
            var fsms = tpl.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++)
            {
                if (fsms[i] != null) Object.DestroyImmediate(fsms[i]);
            }

            // Replace shared atlas mesh with a clean full-UV [0..1] quad matching vanilla 3.50 x 1.97 XZ dimensions
            var mf = tpl.GetComponent<MeshFilter>() ?? tpl.GetComponentInChildren<MeshFilter>(true);
            if (mf != null)
                mf.sharedMesh = _cachedIconQuadMesh;

            var mr = tpl.GetComponent<MeshRenderer>() ?? tpl.GetComponentInChildren<MeshRenderer>(true);
            if (mr != null && mr.sharedMaterial != null)
            {
                var mat = new Material(mr.sharedMaterial)
                {
                    name = "CotR_InvIconMat_" + entry.Id,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", iconTex);
                if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);
                mr.sharedMaterial = mat;
            }

            // Guarantee trigger BoxCollider exists for Blueprint sheet click-to-inspect
            var bc = tpl.GetComponent<BoxCollider>();
            if (bc == null)
            {
                bc = tpl.AddComponent<BoxCollider>();
                bc.size = new Vector3(3.73f, 0.18f, 2.18f);
            }
            bc.isTrigger = true;

            entry.TemplateGo = tpl;
            return tpl;
        }

        private static GameObject FindVanillaCompassIconPrefab()
        {
            var allGos = Resources.FindObjectsOfTypeAll<GameObject>();
            GameObject fallback = null;
            for (int i = 0; i < allGos.Length; i++)
            {
                var go = allGos[i];
                if (go == null) continue;
                string n = go.name ?? "";
                if (string.Equals(n, "Compass Icon", StringComparison.OrdinalIgnoreCase))
                {
                    if (go.scene.handle == 0 || !go.scene.IsValid())
                        return go; // Prefer canonical sharedassets2 asset prefab!
                    fallback = go;
                }
            }
            return fallback;
        }

        private static void EnsureIconQuadMesh()
        {
            if (_cachedIconQuadMesh != null) return;

            // Ground-truth vanilla Inventory Icon dimensions (verified in sharedassets2: X in [-1.75..+1.75], Z in [-0.985..+0.985], normal +Y)
            var mesh = new Mesh
            {
                name = "CotR_InventoryIconQuad",
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            mesh.vertices = new Vector3[]
            {
                new Vector3(-1.75f, 0f, -0.985f),
                new Vector3( 1.75f, 0f, -0.985f),
                new Vector3( 1.75f, 0f,  0.985f),
                new Vector3(-1.75f, 0f,  0.985f)
            };
            mesh.normals = new Vector3[]
            {
                Vector3.up, Vector3.up, Vector3.up, Vector3.up
            };
            // Vanilla Blueprint Inventory camera looks along -Y with screen-right = -X and screen-up = -Z
            // (180° rotated relative to local +X/+Z), so UVs map (1,1)->(0,1)->(0,0)->(1,0) for upright icons!
            mesh.uv = new Vector2[]
            {
                new Vector2(1f, 1f),
                new Vector2(0f, 1f),
                new Vector2(0f, 0f),
                new Vector2(1f, 0f)
            };
            mesh.triangles = new int[] { 0, 3, 2, 0, 2, 1 };
            mesh.RecalculateBounds();
            _cachedIconQuadMesh = mesh;
        }

        private static Texture2D LoadEmbeddedIconTexture(string resourceName) =>
            BluePrinceFramework.Assets.EmbeddedAssetLoader.LoadTexture(
                Assembly.GetExecutingAssembly(), resourceName, mipChain: true, FilterMode.Bilinear, TextureWrapMode.Clamp);

        private static bool HasAnyOwnedItem()
        {
            for (int i = 0; i < EntryList.Count; i++)
            {
                if (EntryList[i].Owned) return true;
            }
            return false;
        }

        private static void SetHoveredHighlight(GameObject highlightGo)
        {
            if (_hoveredHighlightGo == highlightGo) return;
            if (_hoveredHighlightGo != null)
                _hoveredHighlightGo.SetActive(false);
            _hoveredHighlightGo = highlightGo;
            if (_hoveredHighlightGo != null)
                _hoveredHighlightGo.SetActive(true);
        }

        private static void RefreshSpawnedHandlesIfNeeded(bool force = false)
        {
            float now = Time.unscaledTime;
            if (!force && now < _nextHandleRefreshAt) return;
            _nextHandleRefreshAt = now + 0.45f;

            _spawnedHandles.Clear();
            if (_cachedInventoryTf == null) return;

            int cc = _cachedInventoryTf.childCount;
            for (int i = 0; i < cc; i++)
            {
                var ch = _cachedInventoryTf.GetChild(i);
                if (ch == null) continue;
                string n = ch.name ?? "";
                if (!n.StartsWith(IconPrefix, StringComparison.Ordinal)) continue;

                string rest = n.Substring(IconPrefix.Length);
                int cloneIdx = rest.IndexOf("(Clone)", StringComparison.Ordinal);
                string id = cloneIdx >= 0 ? rest.Substring(0, cloneIdx) : rest;

                if (!Entries.TryGetValue(id, out var entry) || !entry.Owned) continue;

                var mr = ch.GetComponent<MeshRenderer>();
                var hl = ch.Find("Highlight_selector_room");
                var sel = BlueprintSelectorBridge.EnsureRegistered(ch.gameObject, new Vector3(0.7f, 0.7f, 0.3f));
                _spawnedHandles.Add(new SpawnedIconHandle
                {
                    Entry = entry,
                    Root = ch,
                    Renderer = mr,
                    HighlightGo = hl != null ? hl.gameObject : null,
                    Selectable = sel
                });
            }
        }

        private static bool TryComputeIconScreenRect(SpawnedIconHandle h, Camera cam, out Rect rect)
        {
            rect = default;
            if (h == null || h.Root == null || !h.Root.gameObject.activeInHierarchy || cam == null)
                return false;

            if (h.Renderer == null || !h.Renderer.enabled)
            {
                Vector3 sp = cam.WorldToScreenPoint(h.Root.position);
                if (sp.z <= 0.05f) return false;
                float hw = Mathf.Max(42f, Screen.width * 0.036f);
                float hh = Mathf.Max(26f, Screen.height * 0.034f);
                rect = Rect.MinMaxRect(sp.x - hw, sp.y - hh, sp.x + hw, sp.y + hh);
                return true;
            }

            Bounds b = h.Renderer.bounds;
            Vector3 c = b.center;
            Vector3 e = b.extents;
            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;
            int valid = 0;
            for (int sx = -1; sx <= 1; sx += 2)
            {
                for (int sy = -1; sy <= 1; sy += 2)
                {
                    for (int sz = -1; sz <= 1; sz += 2)
                    {
                        Vector3 p = cam.WorldToScreenPoint(new Vector3(c.x + sx * e.x, c.y + sy * e.y, c.z + sz * e.z));
                        if (p.z <= 0.05f) continue;
                        if (p.x < minX) minX = p.x;
                        if (p.x > maxX) maxX = p.x;
                        if (p.y < minY) minY = p.y;
                        if (p.y > maxY) maxY = p.y;
                        valid++;
                    }
                }
            }
            if (valid == 0) return false;
            float pad = Mathf.Max(6f, Screen.height * 0.008f);
            rect = Rect.MinMaxRect(minX - pad, minY - pad, maxX + pad, maxY + pad);
            return true;
        }

        private static ItemEntry HitTestHoveredCustomItem(
            Vector2 mouseScreenPx,
            out GameObject mouseHighlightGo,
            out ItemEntry ctrlEntry,
            out GameObject ctrlHighlightGo)
        {
            mouseHighlightGo = null;
            ctrlEntry = null;
            ctrlHighlightGo = null;
            bool needRefresh = _spawnedHandles.Count == 0;
            if (!needRefresh)
            {
                for (int i = 0; i < _spawnedHandles.Count; i++)
                {
                    if (_spawnedHandles[i].Root == null) { needRefresh = true; break; }
                }
            }
            RefreshSpawnedHandlesIfNeeded(force: needRefresh);
            if (_spawnedHandles.Count == 0) return null;

            for (int i = 0; i < _spawnedHandles.Count; i++)
            {
                var h = _spawnedHandles[i];
                if (h.Entry == null || !h.Entry.Owned || h.Selectable == null) continue;
                if (BlueprintSelectorBridge.IsSelected(h.Selectable))
                {
                    ctrlEntry = h.Entry;
                    ctrlHighlightGo = h.HighlightGo;
                    break;
                }
            }

            if (_cachedUiCam == null)
                _cachedUiCam = NativeBlueprintUi.GetCameraForLayer(10) ?? NativeBlueprintUi.UiCamera;
            if (_cachedUiCam == null) return null;

            ItemEntry bestEntry = null;
            float bestDistSq = float.MaxValue;
            for (int i = 0; i < _spawnedHandles.Count; i++)
            {
                var h = _spawnedHandles[i];
                if (h.Entry == null || !h.Entry.Owned) continue;
                if (!TryComputeIconScreenRect(h, _cachedUiCam, out Rect r)) continue;
                if (!r.Contains(mouseScreenPx)) continue;

                float dSq = (r.center - mouseScreenPx).sqrMagnitude;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestEntry = h.Entry;
                    mouseHighlightGo = h.HighlightGo;
                }
            }
            return bestEntry;
        }

#if DEBUG
        public static string DebugInspectItemScreenRect(string itemId)
        {
            RefreshSpawnedHandlesIfNeeded(force: true);
            if (_cachedUiCam == null)
                _cachedUiCam = NativeBlueprintUi.GetCameraForLayer(10) ?? NativeBlueprintUi.UiCamera;
            for (int i = 0; i < _spawnedHandles.Count; i++)
            {
                var h = _spawnedHandles[i];
                if (h.Entry != null && string.Equals(h.Entry.Id, itemId, StringComparison.OrdinalIgnoreCase))
                {
                    if (TryComputeIconScreenRect(h, _cachedUiCam, out Rect r))
                        return $"OK rect=({r.xMin:F1},{r.yMin:F1})-({r.xMax:F1},{r.yMax:F1}) center=({r.center.x:F1},{r.center.y:F1}) hl={(h.HighlightGo != null)}";
                    return "HANDLE_FOUND_NO_RECT";
                }
            }
            return $"NOT_FOUND handles={_spawnedHandles.Count} invTf={(_cachedInventoryTf != null)}";
        }

        public static bool DebugSimulateClickItem(string itemId)
        {
            RefreshSpawnedHandlesIfNeeded(force: true);
            if (_cachedUiCam == null)
                _cachedUiCam = NativeBlueprintUi.GetCameraForLayer(10) ?? NativeBlueprintUi.UiCamera;
            for (int i = 0; i < _spawnedHandles.Count; i++)
            {
                var h = _spawnedHandles[i];
                if (h.Entry != null && string.Equals(h.Entry.Id, itemId, StringComparison.OrdinalIgnoreCase) &&
                    TryComputeIconScreenRect(h, _cachedUiCam, out Rect r))
                {
                    ItemEntry hit = HitTestHoveredCustomItem(r.center, out GameObject hl, out _, out _);
                    if (hit == null) return false;
                    SetHoveredHighlight(hl);
                    OpenItemInspectModal(hit);
                    return true;
                }
            }
            return false;
        }
#endif

#if DEBUG
        // ------------------------------------------------------------------
        // Debug inspector support (Expansion Debug Menu — decoupled via RegisterCatalogSync)
        // ------------------------------------------------------------------

        private static readonly List<Action> _debugCatalogSyncCallbacks = new List<Action>(8);

        /// <summary>
        /// Owning item controllers register a callback in Initialize() so the Debug Inspector can
        /// populate all custom inventory items without this registry hardcoding controller types.
        /// </summary>
        public static void RegisterDebugCatalogSync(Action syncCallback)
        {
            if (syncCallback != null && !_debugCatalogSyncCallbacks.Contains(syncCallback))
                _debugCatalogSyncCallbacks.Add(syncCallback);
        }

        public static void DebugEnsureCatalogRegistered()
        {
            for (int i = 0; i < _debugCatalogSyncCallbacks.Count; i++)
            {
                try { _debugCatalogSyncCallbacks[i]?.Invoke(); } catch { }
            }
        }

        public static int DebugEntryCount => EntryList.Count;

        public static bool DebugIsInspectOpen => NativeBlueprintUi.HasActiveModal;

        /// <summary>Opens the same INVENTORY INSPECT modal as clicking the icon in the Blueprint menu.</summary>
        public static bool DebugOpenInspect(int index)
        {
            if (index < 0 || index >= EntryList.Count) return false;
            NativeBlueprintUi.CloseActiveModal();
            OpenItemInspectModal(EntryList[index], closeWhenBlueprintCloses: false);
            return NativeBlueprintUi.HasActiveModal;
        }

        public static void DebugCloseInspect()
        {
            if (NativeBlueprintUi.HasActiveModal) NativeBlueprintUi.CloseActiveModal();
        }
#endif

        private static void OpenItemInspectModal(ItemEntry entry, bool closeWhenBlueprintCloses = true)
        {
            if (entry.CachedInspectTex == null)
            {
                string artRes = !string.IsNullOrEmpty(entry.InspectArtResource) ? entry.InspectArtResource : entry.IconResource;
                entry.CachedInspectTex = LoadEmbeddedIconTexture(artRes);
            }

            NativeBlueprintUi.ShowPermanentUnlockInspectOverlay(
                ownerKey: InspectModalKey,
                artTex: entry.CachedInspectTex,
                eyebrow: entry.Kicker,
                title: entry.Title,
                unlockedLine1: entry.Footer.ToUpperInvariant(),
                unlockedLine2: "",
                benefitDescription: entry.Description,
                closeWhenBlueprintCloses: closeWhenBlueprintCloses);
        }
    }
}
