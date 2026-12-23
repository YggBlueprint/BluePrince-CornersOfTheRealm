#if DEBUG
using System;
using System.Collections.Generic;
using System.Text;
using BluePrinceExpansion.Chess;
using BluePrinceExpansion.World;
using UnityEngine;
using UnityStandardAssets.Characters.FirstPerson;

namespace BluePrinceExpansion.DebugTools
{
    /// <summary>
    /// Debug menu "Text & UI Inspector": step through every expansion document, inspect card,
    /// 3D pickup showcase, chess popup, and misc native UI screen registered via
    /// <see cref="DebugInspectorRegistry"/>, with a bottom-of-screen bar naming the owning file + method.
    /// Hotkeys while inspecting (or while the menu is open): [ = previous, ] = next, M = magnifier (docs).
    /// </summary>
    public sealed partial class ExpansionDebugMenu
    {
        private const int CategoryCount = 5;

        private bool _insHasActiveCategory;
        private DebugInspectCategory _insCategory = DebugInspectCategory.Documents;
        private DebugViewerKind _insActiveViewerKind = DebugViewerKind.Document;
        private readonly int[] _insCategoryIndex = { -1, -1, -1, -1, -1 };
        private readonly List<DebugInspectEntry>[] _insCachedLists = new List<DebugInspectEntry>[CategoryCount];
        private readonly string[] _insCatBtnLabels =
        {
            "Documents",
            "Items & Cards",
            "3D Showcases",
            "Chess Popups",
            "Misc UI"
        };

        private bool _insBarVisible;
        private bool _insFailed;
        private bool _insConfirmed;
        private float _insOpenedAt;

        private bool _insPending;
        private DebugInspectCategory _insPendingCategory;
        private int _insPendingIndex;
        private float _insPendingAt;
        private float _insPendingDeadline;

        private string _insTitle = "";
        private string _insSource = "";
        private string _insCounter = "";
        private string _insBarHeaderCache = "";
        private string _insSectionHeaderCache = "Inspector: Player-Visible Text & UI  ([ prev / ] next)";

        private bool _insMagnifier;      // debug: force the Cosimo Mag rig on for every document
        private bool _insMagApplied;

        private bool _insModalLock;
        private FirstPersonController _insFpc;
        private bool _insFpcWasEnabled;
        private CursorLockMode _insPrevLock = CursorLockMode.Locked;
        private bool _insPrevCursorVisible;

        private GUIStyle _insBarTitleStyle;
        private GUIStyle _insBarSourceStyle;
        private GUIStyle _insBarHintStyle;

        // ------------------------------------------------------------------
        // Catalog Cache (refreshed on menu open / scripted inspect — zero alloc in OnGui)
        // ------------------------------------------------------------------

        private void RefreshInspectorCatalogCache()
        {
            for (int c = 0; c < CategoryCount; c++)
            {
                var cat = (DebugInspectCategory)c;
                var entries = DebugInspectorRegistry.GetEntries(cat);
                _insCachedLists[c] = entries;
                _insCatBtnLabels[c] = $"{DebugInspectorRegistry.GetCategoryDisplayName(cat)} ({entries.Count})";
            }
            UpdateSectionHeaderCache();
        }

        private List<DebugInspectEntry> GetCachedEntries(DebugInspectCategory category, bool refresh = false)
        {
            int ci = (int)category;
            if (refresh || _insCachedLists[ci] == null)
            {
                var entries = DebugInspectorRegistry.GetEntries(category);
                _insCachedLists[ci] = entries;
                _insCatBtnLabels[ci] = $"{DebugInspectorRegistry.GetCategoryDisplayName(category)} ({entries.Count})";
            }
            return _insCachedLists[ci];
        }

        private void UpdateSectionHeaderCache()
        {
            string lastLabel = _insHasActiveCategory
                ? DebugInspectorRegistry.GetCategoryDisplayName(_insCategory)
                : "none";
            _insSectionHeaderCache = $"5b. Text & UI Inspector (last: {lastLabel})  [ / ]";
        }

        private void UpdateBarHeaderCache()
        {
            _insBarHeaderCache = string.IsNullOrEmpty(_insCounter)
                ? _insTitle
                : $"{_insCounter}   {_insTitle}";
        }

        // ------------------------------------------------------------------
        // Public Scripted / Debug Entry Points
        // ------------------------------------------------------------------

        public static string DebugSetMagnifier(bool on)
        {
            if (_instance == null) return "ERROR: debug menu not initialized";
            _instance.SetInspectMagnifier(on);
            return on ? "Magnifier ON" : "Magnifier OFF";
        }

        /// <summary>
        /// Scripted debug entry: DebugInspect("documents"|"cards"|"showcases"|"chess"|"misc", index).
        /// Also accepts legacy aliases "letter" (Documents) and "item" (Cards).
        /// </summary>
        public static string DebugInspect(string categoryName, int index)
        {
            if (_instance == null) return "ERROR: debug menu not initialized";
            var cat = ParseCategory(categoryName);
            var entries = _instance.GetCachedEntries(cat, refresh: true);
            if (entries.Count == 0) return $"ERROR: no entries registered for {cat}";
            int clamped = Mathf.Clamp(index, 0, entries.Count - 1);
            _instance.StartInspect(cat, clamped);
            return $"Inspecting {cat} {clamped + 1}/{entries.Count}: {entries[clamped].Label}";
        }

        public static string DebugCloseInspector()
        {
            if (_instance == null) return "ERROR: debug menu not initialized";
            _instance.CloseAllInspectViewers(out _);
            _instance.EndInspectSession();
            return "OK: inspector closed";
        }

        public static string DebugListEntries(string categoryName = "")
        {
            var sb = new StringBuilder(1024);
            if (string.IsNullOrWhiteSpace(categoryName) || string.Equals(categoryName, "all", StringComparison.OrdinalIgnoreCase))
            {
                for (int c = 0; c < CategoryCount; c++)
                {
                    var cat = (DebugInspectCategory)c;
                    var entries = DebugInspectorRegistry.GetEntries(cat);
                    sb.AppendLine($"=== {DebugInspectorRegistry.GetCategoryDisplayName(cat)} ({entries.Count}) ===");
                    for (int i = 0; i < entries.Count; i++)
                        sb.AppendLine($"  [{i}] {entries[i].Label}  ({entries[i].File} :: {entries[i].Method})");
                }
            }
            else
            {
                var cat = ParseCategory(categoryName);
                var entries = DebugInspectorRegistry.GetEntries(cat);
                sb.AppendLine($"=== {DebugInspectorRegistry.GetCategoryDisplayName(cat)} ({entries.Count}) ===");
                for (int i = 0; i < entries.Count; i++)
                    sb.AppendLine($"  [{i}] {entries[i].Label}  ({entries[i].File} :: {entries[i].Method})");
            }
            return sb.ToString();
        }

        private static DebugInspectCategory ParseCategory(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return DebugInspectCategory.Documents;
            string s = raw.Trim().ToLowerInvariant();
            if (s.StartsWith("doc") || s.StartsWith("let")) return DebugInspectCategory.Documents;
            if (s.StartsWith("card") || s.StartsWith("item") || s.StartsWith("shop") || s.StartsWith("unlock")) return DebugInspectCategory.Cards;
            if (s.StartsWith("show") || s.StartsWith("3d")) return DebugInspectCategory.Showcases;
            if (s.StartsWith("chess")) return DebugInspectCategory.Chess;
            if (s.StartsWith("misc") || s.StartsWith("ui")) return DebugInspectCategory.Misc;
            return DebugInspectCategory.Documents;
        }

        // ------------------------------------------------------------------
        // Navigation & Viewer Lifecycle
        // ------------------------------------------------------------------

        private void InspectCategoryFirst(DebugInspectCategory category)
        {
            var entries = GetCachedEntries(category, refresh: true);
            if (entries.Count == 0)
            {
                _statusNote = $"No {DebugInspectorRegistry.GetCategoryDisplayName(category)} registered.";
                return;
            }
            StartInspect(category, 0);
        }

        private void InspectStep(int dir)
        {
            var cat = _insHasActiveCategory ? _insCategory : DebugInspectCategory.Documents;
            var entries = GetCachedEntries(cat, refresh: !_insBarVisible);
            if (entries.Count == 0)
            {
                _statusNote = "Nothing to inspect.";
                return;
            }
            int cur = _insCategoryIndex[(int)cat];
            int idx = cur < 0 ? (dir > 0 ? 0 : entries.Count - 1) : ((cur + dir) % entries.Count + entries.Count) % entries.Count;
            StartInspect(cat, idx);
        }

        private void CloseAllInspectViewers(out bool waitForDocClose)
        {
            waitForDocClose = false;
            if (NativeDocumentHelper.IsDocumentOpen())
            {
                NativeDocumentHelper.DebugCloseActiveDocument();
                waitForDocClose = true;
            }
            if (NativeBlueprintUi.HasActiveModal)
                NativeBlueprintUi.CloseActiveModal();
            if (NativeItemFoundShowcase.IsActive)
                NativeItemFoundShowcase.DebugForceClose();
            if (NativeChessPopup.IsActive)
                NativeChessPopup.Close(invokeDecline: false);
            if (NativeFoundFloorplanMenu.IsOpen)
                NativeFoundFloorplanMenu.DebugForceClose();
        }

        private static bool IsViewerActive(DebugViewerKind kind) => kind switch
        {
            DebugViewerKind.Document => NativeDocumentHelper.IsDocumentOpen(),
            DebugViewerKind.BlueprintModal => NativeBlueprintUi.HasActiveModal,
            DebugViewerKind.ItemShowcase => NativeItemFoundShowcase.IsActive,
            DebugViewerKind.ChessPopup => NativeChessPopup.IsActive,
            DebugViewerKind.FoundFloorplan => NativeFoundFloorplanMenu.IsOpen,
            _ => false
        };

        private void StartInspect(DebugInspectCategory category, int index)
        {
            if (_open) CloseMenu();

            _insHasActiveCategory = true;
            _insCategory = category;
            _insCategoryIndex[(int)category] = index;
            UpdateSectionHeaderCache();

            CloseAllInspectViewers(out bool waitForDocClose);
            EndModalLock();

            float now = Time.unscaledTime;
            _insPending = true;
            _insPendingCategory = category;
            _insPendingIndex = index;
            _insPendingAt = now + (waitForDocClose ? 0.40f : 0f);
            _insPendingDeadline = _insPendingAt + 2.5f;
            _insBarVisible = true;
            _insFailed = false;
            _insConfirmed = false;
            _insMagApplied = false;
            _insTitle = "Opening...";
            _insSource = "";
            _insCounter = DebugInspectorRegistry.GetCategoryCounterPrefix(category);
            UpdateBarHeaderCache();

            if (!waitForDocClose) RunPendingInspect();
        }

        private void RunPendingInspect()
        {
            if (!_insPending) return;
            float now = Time.unscaledTime;
            if (now < _insPendingAt) return;

            if (NativeDocumentHelper.IsDocumentOpen())
            {
                if (now > _insPendingDeadline)
                {
                    _insPending = false;
                    _insFailed = true;
                    _insTitle = "Could not close the previous document.";
                    UpdateBarHeaderCache();
                }
                return;
            }

            _insPending = false;
            _insOpenedAt = now;

            try
            {
                var list = GetCachedEntries(_insPendingCategory, refresh: false);
                if (list.Count == 0)
                {
                    _insFailed = true;
                    _insTitle = "No entries registered.";
                    UpdateBarHeaderCache();
                    return;
                }

                int idx = Mathf.Clamp(_insPendingIndex, 0, list.Count - 1);
                _insCategoryIndex[(int)_insPendingCategory] = idx;
                var e = list[idx];
                _insActiveViewerKind = e.ViewerKind;
                _insCounter = $"{DebugInspectorRegistry.GetCategoryCounterPrefix(_insPendingCategory)} {idx + 1}/{list.Count}";
                _insTitle = e.Label;
                _insSource = e.File + " :: " + e.Method;

                bool ok = false;
                if (e.ViewerKind == DebugViewerKind.Document)
                {
                    bool prevSuppress = NativeDocumentHelper.DebugSuppressOnOpenedCallbacks;
                    NativeDocumentHelper.DebugSuppressOnOpenedCallbacks = true;
                    try { ok = e.Open(); }
                    finally { NativeDocumentHelper.DebugSuppressOnOpenedCallbacks = prevSuppress; }
                }
                else
                {
                    ok = e.Open();
                }

                _insFailed = !ok;
                if (_insFailed)
                {
                    _insTitle = e.Label + "  (could not open)";
                }
                else if (e.ViewerKind == DebugViewerKind.BlueprintModal)
                {
                    BeginModalLock();
                }
                UpdateBarHeaderCache();
            }
            catch (Exception ex)
            {
                _insFailed = true;
                _insTitle = "Error: " + ex.Message;
                UpdateBarHeaderCache();
                MelonLoader.MelonLogger.Warning($"[ExpansionDebugMenu] Inspector open failed: {ex}");
            }
        }

        // ------------------------------------------------------------------
        // Per-frame Update
        // ------------------------------------------------------------------

        private void UpdateInspector()
        {
            if (_insBarVisible || _open)
            {
                if (Input.GetKeyDown(KeyCode.LeftBracket)) InspectStep(-1);
                else if (Input.GetKeyDown(KeyCode.RightBracket)) InspectStep(+1);
                else if (_insBarVisible && _insActiveViewerKind == DebugViewerKind.Document && Input.GetKeyDown(KeyCode.M))
                    SetInspectMagnifier(!_insMagnifier);
            }

            if (!_insBarVisible) return;

            RunPendingInspect();
            if (_insPending) return;

            float now = Time.unscaledTime;
            if (_insFailed)
            {
                if (Input.GetKeyDown(KeyCode.Escape)) EndInspectSession();
                return;
            }

            bool active = IsViewerActive(_insActiveViewerKind);
            if (active)
            {
                _insConfirmed = true;
                if (_insActiveViewerKind == DebugViewerKind.Document)
                {
                    if (_insMagnifier && !_insMagApplied && NativeDocumentHelper.DebugSetMagnifier(true))
                        _insMagApplied = true;
                }
                else if (_insActiveViewerKind == DebugViewerKind.BlueprintModal)
                {
                    KeepModalCursorFree();
                }
            }
            else if (_insConfirmed)
            {
                float grace = _insActiveViewerKind == DebugViewerKind.Document ? 0f : 0.25f;
                if (now - _insOpenedAt > grace)
                    EndInspectSession();
            }
            else if (now - _insOpenedAt > 1.5f)
            {
                _insFailed = true;
                _insTitle += "  (no view appeared)";
                UpdateBarHeaderCache();
            }
        }

        private void SetInspectMagnifier(bool on)
        {
            _insMagnifier = on;
            if (NativeDocumentHelper.IsDocumentOpen())
                _insMagApplied = NativeDocumentHelper.DebugSetMagnifier(on) && on;
            else
                _insMagApplied = false;
            _statusNote = on ? "Debug magnifier ON (works on every document, even without the Magnifying Glass)." : "Debug magnifier OFF.";
        }

        private void EndInspectSession()
        {
            _insMagApplied = false;
            _insBarVisible = false;
            _insPending = false;
            _insFailed = false;
            _insConfirmed = false;
            EndModalLock();
        }

        private void BeginModalLock()
        {
            if (_insModalLock) return;
            _insModalLock = true;
            _insPrevLock = Cursor.lockState;
            _insPrevCursorVisible = Cursor.visible;
            var player = ExpansionSceneCache.GetPlayerObject();
            _insFpc = player != null ? player.GetComponent<FirstPersonController>() : null;
            _insFpcWasEnabled = _insFpc != null && _insFpc.enabled;
            if (_insFpc != null && _insFpcWasEnabled) _insFpc.enabled = false;
            KeepModalCursorFree();
        }

        private void KeepModalCursorFree()
        {
            if (!_insModalLock) return;
            NativeBlueprintUi.SetCustomCursorLock(false);
            if (Cursor.lockState != CursorLockMode.None) Cursor.lockState = CursorLockMode.None;
            if (!Cursor.visible) Cursor.visible = true;
        }

        private void EndModalLock()
        {
            if (!_insModalLock) return;
            _insModalLock = false;
            if (_insFpc != null && _insFpcWasEnabled) _insFpc.enabled = true;
            _insFpc = null;
            _insFpcWasEnabled = false;
            NativeBlueprintUi.SetCustomCursorLock(_insPrevLock == CursorLockMode.Locked);
            Cursor.lockState = _insPrevLock;
            Cursor.visible = _insPrevCursorVisible;
        }

        // ------------------------------------------------------------------
        // Debug Menu Section & Bottom Source Bar (Zero Per-Frame Alloc in OnGui)
        // ------------------------------------------------------------------

        /// <summary>Menu section. Returns true if the menu was closed (an inspect started).</summary>
        private bool DrawInspectorSection(float cx, ref float cy, float cw)
        {
            const float colGap = 6f;
            float halfW = (cw - colGap) * 0.5f;
            float thirdW = (cw - colGap * 2f) / 3f;

            GUI.Label(new Rect(cx, cy, cw, 20f), _insSectionHeaderCache, _sectionStyle);
            cy += 22f;

            // Row 1: Documents | Items & Cards
            if (GUI.Button(new Rect(cx, cy, halfW, 28f), _insCatBtnLabels[0],
                    _insHasActiveCategory && _insCategory == DebugInspectCategory.Documents ? _btnActiveStyle : _btnStyle))
            {
                InspectCategoryFirst(DebugInspectCategory.Documents);
                return true;
            }
            if (GUI.Button(new Rect(cx + halfW + colGap, cy, halfW, 28f), _insCatBtnLabels[1],
                    _insHasActiveCategory && _insCategory == DebugInspectCategory.Cards ? _btnActiveStyle : _btnStyle))
            {
                InspectCategoryFirst(DebugInspectCategory.Cards);
                return true;
            }
            cy += 32f;

            // Row 2: 3D Showcases | Chess Popups | Misc UI
            if (GUI.Button(new Rect(cx, cy, thirdW, 28f), _insCatBtnLabels[2],
                    _insHasActiveCategory && _insCategory == DebugInspectCategory.Showcases ? _btnActiveStyle : _btnStyle))
            {
                InspectCategoryFirst(DebugInspectCategory.Showcases);
                return true;
            }
            if (GUI.Button(new Rect(cx + thirdW + colGap, cy, thirdW, 28f), _insCatBtnLabels[3],
                    _insHasActiveCategory && _insCategory == DebugInspectCategory.Chess ? _btnActiveStyle : _btnStyle))
            {
                InspectCategoryFirst(DebugInspectCategory.Chess);
                return true;
            }
            if (GUI.Button(new Rect(cx + (thirdW + colGap) * 2f, cy, thirdW, 28f), _insCatBtnLabels[4],
                    _insHasActiveCategory && _insCategory == DebugInspectCategory.Misc ? _btnActiveStyle : _btnStyle))
            {
                InspectCategoryFirst(DebugInspectCategory.Misc);
                return true;
            }
            cy += 32f;

            // Row 3: < Previous | Next >
            if (GUI.Button(new Rect(cx, cy, halfW, 28f), "< Previous", _btnStyle))
            {
                InspectStep(-1);
                return true;
            }
            if (GUI.Button(new Rect(cx + halfW + colGap, cy, halfW, 28f), "Next >", _btnStyle))
            {
                InspectStep(+1);
                return true;
            }
            cy += 32f;

            // Row 4: Magnifying Glass toggle
            if (GUI.Button(new Rect(cx, cy, cw, 28f),
                    _insMagnifier ? "Magnifying Glass: ON (documents)" : "Magnifying Glass: OFF (documents)",
                    _insMagnifier ? _btnActiveStyle : _btnStyle))
            {
                SetInspectMagnifier(!_insMagnifier);
            }
            cy += 36f;
            return false;
        }

        private void DrawInspectorBar()
        {
            if (!_insBarVisible) return;
            EnsureStyles();
            if (_insBarTitleStyle == null)
            {
                _insBarTitleStyle = new GUIStyle(GUI.skin.label) { fontSize = 14, fontStyle = FontStyle.Bold, clipping = TextClipping.Clip };
                _insBarTitleStyle.normal.textColor = new Color(0.95f, 0.92f, 0.78f, 1f);
                _insBarSourceStyle = new GUIStyle(GUI.skin.label) { fontSize = 12, clipping = TextClipping.Clip };
                _insBarSourceStyle.normal.textColor = new Color(0.62f, 0.90f, 0.98f, 1f);
                _insBarHintStyle = new GUIStyle(GUI.skin.label) { fontSize = 11, alignment = TextAnchor.UpperRight };
                _insBarHintStyle.normal.textColor = new Color(0.75f, 0.84f, 0.95f, 0.9f);
            }

            float w = Math.Min(1180f, Screen.width - 40f);
            float h = 52f;
            var r = new Rect((Screen.width - w) * 0.5f, Screen.height - h - 12f, w, h);
            GUI.Box(r, GUIContent.none, _panelStyle);

            const float hintW = 310f;
            GUI.Label(new Rect(r.x + 12f, r.y + 4f, r.width - hintW - 24f, 22f), _insBarHeaderCache, _insBarTitleStyle);
            GUI.Label(new Rect(r.x + 12f, r.y + 26f, r.width - hintW - 24f, 20f), _insSource, _insBarSourceStyle);
            string hint = _insActiveViewerKind == DebugViewerKind.Document
                ? "[ prev  ] next  [M] magnifier  [F] menu"
                : "[ prev  ] next  [F] menu";
            GUI.Label(new Rect(r.xMax - hintW - 12f, r.y + 6f, hintW, 20f), hint, _insBarHintStyle);
        }
    }
}
#endif
