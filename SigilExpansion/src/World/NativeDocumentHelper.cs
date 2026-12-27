using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BluePrinceFramework.Interaction;
using BluePrinceFramework.UI;
using BluePrinceRooms;
using Il2Cpp;
using Il2CppTMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// Reusable native 3D Blue Prince document builder.
    /// Clones vanilla templates directly under `/UI OVERLAY CAM/UI Documents/DOCUMENTS/` so native
    /// `Page Turn Buttons`, `EXITCLICK` / `Document Exit`, paper SFX, FPS freeze, and `Cosimo Mag`
    /// Magnifying Glass (Layers 28 / 29 / 30 + `MAGNIFICATION` FOV) all work out of the box.
    /// </summary>
    public sealed class NativeDocumentHelper : IExpansionModule
    {
        public string Name => "Native 3D Document Helper";
        public int Priority => 64;

        private const string UiDocumentsPath = "/UI OVERLAY CAM/UI Documents";
        private const string EntranceGameplayPath = "/ROOMS/Entrance Hall/_GAMEPLAY";
        private const string VanillaLetterTemplateName = "ENTRANCE LETTER - doc";
        private const string VanillaStudyRedLetterTemplateName = "RED LETTER STUDY - doc";
        private const string VanillaTentBlueMemoTemplateName = "Tent Blue Memos - doc";
        private const string VanillaANewClueTemplateName = "A NEW CLUE - doc";
        private const string HoverCursorKey = "NativeDocument.WorldProp";

        private sealed class EmbeddedFloorplanBinding
        {
            public string DocName;
            public GameObject DocGo;
            public GameObject PageGo;
            public GameObject CardGo;
            public Collider CardCol;
            public Vector3 CardBaseScale;
            public GameObject MenuGo;
            public Transform YesBtnTf;
            public Transform NoBtnTf;
            public Collider YesCol;
            public Collider NoCol;
            public TextMeshPro YesTmp;
            public TextMeshPro NoTmp;
            public Color YesBaseColor;
            public Color NoBaseColor;
            public Vector3 YesBaseScale;
            public Vector3 NoBaseScale;
            public Collider FlipClickCol;
            public Collider ExitClickCol;
            public GameObject Page2CardPeekGo;
            public Func<bool> IsUnlocked;
            public Action OnAccept;
        }

        private static readonly List<GameObject> _registeredWorldProps = new List<GameObject>(8);
        private static readonly List<GameObject> _spawnedUiDocs = new List<GameObject>(8);
        private static readonly Dictionary<string, Action> _onOpenedCallbacks = new Dictionary<string, Action>(StringComparer.Ordinal);
        private static readonly Dictionary<string, GameObject> _virtualAnchors = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private static readonly Dictionary<string, EmbeddedFloorplanBinding> _embeddedFloorplans = new Dictionary<string, EmbeddedFloorplanBinding>(StringComparer.Ordinal);
        private static readonly Dictionary<int, Texture2D> _paperTintTextures = new Dictionary<int, Texture2D>();
        private static readonly Dictionary<string, (TMP_FontAsset Font, Material Mat)> _fontCache =
            new Dictionary<string, (TMP_FontAsset, Material)>(StringComparer.OrdinalIgnoreCase);
        private static int _fontCacheDocsRootId;

        private static EmbeddedFloorplanBinding _activeFloorplanBinding;
        private static bool _embeddedCardHovered;
        private static int _embeddedMenuHoveredBtn;
        private static int _embeddedMenuOpenedFrame = -1;
        private static int _embeddedPageEnteredFrame = -1;
        private static bool _embeddedPageWasActive;

        private static GameObject _virtualAnchorRoot;
        private static string _pendingVirtualDocName;
        private static float _pendingVirtualDocAt;

        private static PlayMakerFSM _cachedUiDocsFsm;
        private static GameObject _cachedUiDocsGo;
        private static Camera _cachedUiOverlayCam;

        public void Initialize(HarmonyLib.Harmony harmony) { }

        public void OnNewDay(int dayNumber)
        {
            try
            {
                NativeBlueprintUi.SetWorldHoverCursor(HoverCursorKey, false);
                CleanupDayObjects();
                _cachedUiDocsFsm = null;
                _cachedUiDocsGo = null;
                _cachedUiOverlayCam = null;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[NativeDocs] OnNewDay error: {ex.Message}");
            }
        }

        private static void CleanupDayObjects()
        {
            for (int i = 0; i < _registeredWorldProps.Count; i++)
            {
                if (_registeredWorldProps[i] != null)
                    Object.Destroy(_registeredWorldProps[i]);
            }
            _registeredWorldProps.Clear();

            for (int i = 0; i < _spawnedUiDocs.Count; i++)
            {
                if (_spawnedUiDocs[i] != null)
                    Object.Destroy(_spawnedUiDocs[i]);
            }
            _spawnedUiDocs.Clear();
            _onOpenedCallbacks.Clear();
            _virtualAnchors.Clear();
            _embeddedFloorplans.Clear();
            _activeFloorplanBinding = null;
            _embeddedCardHovered = false;
            _embeddedMenuHoveredBtn = 0;
            _embeddedMenuOpenedFrame = -1;
            _embeddedPageEnteredFrame = -1;
            _embeddedPageWasActive = false;
            ControllerFocusBlocker.SetBlocked("NativeDocs.EmbeddedFloorplanMenu", false);
            if (_virtualAnchorRoot != null)
            {
                Object.Destroy(_virtualAnchorRoot);
                _virtualAnchorRoot = null;
            }
            _pendingVirtualDocName = null;
            _pendingVirtualDocAt = 0f;
            _fontCache.Clear();
            _fontCacheDocsRootId = 0;
        }

        // --------------------------------------------------------------------
        // Debug inspector support: which file/method built each native document
        // --------------------------------------------------------------------
#if DEBUG
        public sealed class DocSource
        {
            public string DocName;
            public string File;
            public string Method;
        }

        private static readonly List<DocSource> _docSources = new List<DocSource>(32);

        public static bool DebugSuppressOnOpenedCallbacks;

        public static int DocSourceCount => _docSources.Count;
        public static DocSource GetDocSource(int index) => index >= 0 && index < _docSources.Count ? _docSources[index] : null;

        public static DocSource FindDocSource(string docName)
        {
            for (int i = 0; i < _docSources.Count; i++)
            {
                if (string.Equals(_docSources[i].DocName, docName, StringComparison.Ordinal))
                    return _docSources[i];
            }
            return null;
        }

        /// <summary>Asks the native UI Documents viewer to close the current document (vanilla "disable" event).</summary>
        public static void DebugCloseActiveDocument()
        {
            var fsm = GetUiDocumentsFsm();
            if (fsm != null) fsm.SendEvent("disable");
        }

        /// <summary>Activates/deactivates the vanilla Cosimo Mag rig using the cached UI Documents root.</summary>
        public static bool DebugSetMagnifier(bool on)
        {
            var docs = GetUiDocumentsGo();
            var mag = docs != null ? docs.transform.Find("MAG - ANchor/Cosimo Mag") : null;
            if (mag == null) return false;
            if (mag.gameObject.activeSelf != on) mag.gameObject.SetActive(on);
            return true;
        }
#endif

        [System.Diagnostics.Conditional("DEBUG")]
        private static void RecordDocSource(string docName, string callerFile, string callerMember)
        {
#if DEBUG
            for (int i = 0; i < _docSources.Count; i++)
            {
                if (string.Equals(_docSources[i].DocName, docName, StringComparison.Ordinal))
                    return;
            }
            string file = string.IsNullOrEmpty(callerFile) ? "?" : System.IO.Path.GetFileName(callerFile);
            _docSources.Add(new DocSource { DocName = docName, File = file, Method = callerMember ?? "?" });
#endif
        }

        public static void RegisterOnOpenedCallback(string uniqueDocName, Action onOpened)
        {
            if (string.IsNullOrEmpty(uniqueDocName)) return;
            if (onOpened == null) _onOpenedCallbacks.Remove(uniqueDocName);
            else _onOpenedCallbacks[uniqueDocName] = onOpened;
        }

        public void OnUpdate()
        {
            if (GridManager.Instance == null) return;

            try
            {
                if (!string.IsNullOrEmpty(_pendingVirtualDocName) && Time.unscaledTime >= _pendingVirtualDocAt)
                {
                    if (!NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen())
                    {
                        string nextDoc = _pendingVirtualDocName;
                        _pendingVirtualDocName = null;
                        OpenVirtualDocumentImmediate(nextDoc);
                        return;
                    }
                    if (Time.unscaledTime >= _pendingVirtualDocAt + 1.5f)
                        _pendingVirtualDocName = null;
                }

                UpdateEmbeddedFloorplanInteraction();
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[NativeDocs] OnUpdate error: {ex.Message}");
            }
        }


        // --------------------------------------------------------------------
        // Public Reusable Native 3D Document Factory API
        // --------------------------------------------------------------------

        /// <summary>
        /// Clones `/UI OVERLAY CAM/UI Documents/DOCUMENTS/ENTRANCE LETTER - doc` into an arbitrary N-page
        /// native 3D letter with optional sealed Envelope (Page 0), native handwritten/typewriter SDF font
        /// cloning, clean fanned stack sheets, native Page Turn Buttons support, and full `Cosimo Mag`
        /// Magnifying Glass support (Layer 28 normal + Layer 29/30 envelope split + optional Layer 30
        /// magnified-only ink).
        /// </summary>
        public static GameObject CreateMultiPageLetter(
            string uniqueDocName,
            string[] pageBodies,
            string[] magnifiedSecrets = null,
            float magFov = 10.5f,
            bool includeLetterheadOnPage1 = true,
            string envelopeCoverText = null,
            bool hideEnvelopeStamp = true,
            string preferredFontHint = null,
            float fontSizeScale = 1.0f,
            Color? paperTint = null,
            Color? envelopeTint = null,
            Color? inkColor = null,
            string[] pageFontHints = null,
            [CallerFilePath] string callerFile = null,
            [CallerMemberName] string callerMember = null)
        {
            if (string.IsNullOrEmpty(uniqueDocName) || pageBodies == null || pageBodies.Length == 0)
                return null;
            RecordDocSource(uniqueDocName, callerFile, callerMember);

            var uiDocsGo = GetUiDocumentsGo();
            if (uiDocsGo == null) return null;

            var docsRoot = uiDocsGo.transform.Find("DOCUMENTS");
            if (docsRoot == null) return null;

            // Avoid duplicate clones if already created this day
            var existing = docsRoot.Find(uniqueDocName);
            if (existing != null)
                return existing.gameObject;

            var template = docsRoot.Find(VanillaLetterTemplateName);
            if (template == null)
            {
                ExpansionCore.Log.Warning($"[NativeDocs] Vanilla template '{VanillaLetterTemplateName}' not found under DOCUMENTS.");
                return null;
            }

            // Optional native font/material clone from existing vanilla documents (e.g. "handwritten", "typewriter", "book", "architect")
            TMP_FontAsset customFont = null;
            Material customFontMat = null;
            if (!string.IsNullOrWhiteSpace(preferredFontHint))
                TryFindNativeDocumentFont(docsRoot, preferredFontHint, out customFont, out customFontMat);

            var docGo = Object.Instantiate(template.gameObject, docsRoot, false);
            docGo.name = uniqueDocName;
            docGo.SetActive(false);

            try
            {
            // 1. Strip Entrance-Letter-specific root FSM (Stories of All Manor ambience TrackPlayAction), keeping UIScreen!
            var rootFsms = docGo.GetComponents<PlayMakerFSM>();
            for (int i = 0; i < rootFsms.Length; i++)
                Object.DestroyImmediate(rootFsms[i]);

            // 2. Sanitize optional Envelope (Page 0) or remove it; remove vanilla Page 2 & Page 3 (we clone clean Page 1..N!)
            GameObject envelopeGo = null;
            var envTf = docGo.transform.Find("Envelope");
            if (!string.IsNullOrWhiteSpace(envelopeCoverText) && envTf != null)
            {
                envelopeGo = SanitizeEnvelopePage(envTf.gameObject, envelopeCoverText, hideEnvelopeStamp, envelopeTint ?? paperTint, inkColor, customFont, customFontMat);
            }
            else
            {
                DestroyChildImmediate(docGo.transform, "Envelope");
            }
            DestroyChildImmediate(docGo.transform, "Page 2");
            DestroyChildImmediate(docGo.transform, "Page 3");

            var page1TemplateTf = docGo.transform.Find("Page 1");
            if (page1TemplateTf == null)
            {
                ExpansionCore.Log.Warning("[NativeDocs] Cloned letter missing 'Page 1' template.");
                Object.Destroy(docGo);
                return null;
            }

            // 3. Sanitize Page 1 into a pure single-sheet master (remove Herbert's duplicated peek-sheets & Envelope!)
            DestroyChildImmediate(page1TemplateTf, "Page 2 (1)");
            DestroyChildImmediate(page1TemplateTf, "Page 3 (1)");
            DestroyChildImmediate(page1TemplateTf, "Envelope (1)");

            // Keep a reference to the clean single PAPER mesh child for subtle blank fanned stack sheets underneath
            var basePaperTf = page1TemplateTf.Find("PAPER");
            if (basePaperTf != null)
            {
                DisableDocumentProbes(basePaperTf.gameObject, isUnderSheet: false);
                if (paperTint.HasValue)
                    ApplyPaperTint(basePaperTf.gameObject, paperTint.Value);
            }

            // 4a. Pre-create all N clean page clones BEFORE mutating Page 1 with UnderSheets or L30 secrets!
            //     (Cloning Page 1 after attaching UnderSheets previously duplicated UnderSheets on Page 2..N!)
            var letterPageGos = new List<GameObject>(pageBodies.Length);
            letterPageGos.Add(page1TemplateTf.gameObject);
            for (int i = 1; i < pageBodies.Length; i++)
            {
                var cloneGo = Object.Instantiate(page1TemplateTf.gameObject, docGo.transform, false);
                cloneGo.name = $"Page {i + 1}";
                letterPageGos.Add(cloneGo);
            }

            // 4b. Populate text, optional custom native SDF font, optional L30 magnified secrets, and clean fanned stack sheets
            for (int i = 0; i < pageBodies.Length; i++)
            {
                var pageGo = letterPageGos[i];
                pageGo.SetActive(false);

                // Keep Mt Holly Letterhead strictly on Page 1 if requested
                var lh = pageGo.transform.Find("Mt Holly Letterhead");
                if (lh != null)
                    lh.gameObject.SetActive(i == 0 && includeLetterheadOnPage1);

                // Populate primary Layer 28 TextMeshPro body
                var textTf = pageGo.transform.Find("Text");
                if (textTf != null)
                {
                    var tmp = textTf.GetComponent<TextMeshPro>();
                    if (tmp != null)
                    {
                        TMP_FontAsset pageFont = customFont;
                        Material pageFontMat = customFontMat;
                        if (pageFontHints != null && i < pageFontHints.Length && !string.IsNullOrWhiteSpace(pageFontHints[i]))
                        {
                            if (TryFindNativeDocumentFont(docsRoot, pageFontHints[i], out var pf, out var pm))
                            {
                                pageFont = pf;
                                pageFontMat = pm;
                            }
                        }
                        if (pageFont != null && pageFontMat != null)
                        {
                            tmp.font = pageFont;
                            tmp.fontSharedMaterial = pageFontMat;
                        }
                        if (Math.Abs(fontSizeScale - 1.0f) > 0.01f)
                        {
                            // ENTRANCE LETTER's template TextMeshPro has enableAutoSizing=true with min=3.4 / max=3.45,
                            // which silently clamped tmp.fontSize back up to 3.4 whenever fontSizeScale < 1.0!
                            float effectiveBase = (tmp.enableAutoSizing && tmp.fontSizeMin > 0.1f) ? tmp.fontSizeMin : tmp.fontSize;
                            tmp.enableAutoSizing = false;
                            tmp.fontSize = effectiveBase * fontSizeScale;
                        }

                        // When no Mt Holly Letterhead is shown on Page 1, nudge text slightly upward to use the top margin cleanly
                        if (i == 0 && !includeLetterheadOnPage1)
                            textTf.localPosition += new Vector3(0f, 0f, -0.22f);

                        if (inkColor.HasValue)
                            tmp.color = inkColor.Value;

                        tmp.text = SanitizeGlyphsForFont(pageBodies[i] ?? "", tmp.font);
                    }

                    // Optional Layer 30 (Transparent) secret line visible ONLY through Cosimo Mag!
                    if (magnifiedSecrets != null && i < magnifiedSecrets.Length && !string.IsNullOrEmpty(magnifiedSecrets[i]))
                    {
                        var secretGo = Object.Instantiate(textTf.gameObject, pageGo.transform, false);
                        secretGo.name = "SecretMagText_L30";
                        secretGo.layer = 30; // Transparent -> culled by UI OVERLAY CAM, seen ONLY by Mag Camera!
                        secretGo.transform.localPosition = textTf.localPosition + new Vector3(0f, 0.006f, 2.22f);
                        var secTmp = secretGo.GetComponent<TextMeshPro>();
                        if (secTmp != null)
                        {
                            secTmp.fontSize = Math.Max(0.42f, secTmp.fontSize * 0.62f);
                            secTmp.text = SanitizeGlyphsForFont(magnifiedSecrets[i], secTmp.font);
                        }
                    }
                }

                // Add subtle blank fanned PAPER sheets underneath for tactile multi-page stack depth (zero text!)
                // Fan unread pages subtly to the right (-X in DOCUMENTS space) and already-read pages to the left (+X).
                if (basePaperTf != null && pageBodies.Length > 1)
                {
                    int remainingRight = Math.Min(2, pageBodies.Length - 1 - i);
                    int readLeft = Math.Min(2, i);
                    int stackDepth = 0;

                    for (int k = 1; k <= remainingRight; k++)
                    {
                        stackDepth++;
                        SpawnUnderSheet(basePaperTf.gameObject, pageGo.transform, $"UnderSheet_R{k}", -0.18f * k, -0.10f * stackDepth, 0.012f * k, 2.4f * k);
                    }
                    for (int k = 1; k <= readLeft; k++)
                    {
                        stackDepth++;
                        SpawnUnderSheet(basePaperTf.gameObject, pageGo.transform, $"UnderSheet_L{k}", 0.16f * k, -0.10f * stackDepth, 0.012f * k, -2.2f * k);
                    }
                }
            }

            // Build final ordered PAGES list: [Envelope (optional), Page 1, ..., Page N]
            var pageGos = new List<GameObject>(letterPageGos.Count + (envelopeGo != null ? 1 : 0));
            if (envelopeGo != null) pageGos.Add(envelopeGo);
            for (int i = 0; i < letterPageGos.Count; i++)
                pageGos.Add(letterPageGos[i]);

            // 4c. Center Document Light (1) cleanly over the active front sheet and enforce L0|L28|L29|L30 mask (0x70000001)
            //     so both normal pages AND Layer 30 Cosimo Mag secrets are warmly, evenly illuminated!
            var docLightTf = docGo.transform.Find("Document Light (1)");
            if (docLightTf != null)
            {
                docLightTf.localPosition = new Vector3(0.15f, 2.85f, 0f);
                docLightTf.localRotation = Quaternion.Euler(90f, 0f, 0f);
                var lightComp = docLightTf.GetComponent<Light>();
                if (lightComp != null)
                {
                    lightComp.spotAngle = 105f;
                    lightComp.range = 12f;
                    lightComp.cullingMask = (1 << 0) | (1 << 28) | (1 << 29) | (1 << 30);
                }
            }

            // 5. Rewire FLIP CLICK / rewired TURN PlayMakerArrayListProxy ("PAGES") for exact N pages!
            //    CRITICAL: Update BOTH preFillGameObjectList/preFillCount AND arrayList so Awake() on first open
            //    never overwrites our list with destroyed vanilla page references!
            var rewiredTf = docGo.transform.Find("FLIP CLICK/rewired TURN");
            if (rewiredTf != null)
            {
                var proxies = rewiredTf.GetComponents<PlayMakerArrayListProxy>();
                for (int p = 0; p < proxies.Length; p++)
                {
                    var px = proxies[p];
                    if (px == null || !string.Equals(px.referenceName, "PAGES", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (px.preFillGameObjectList != null)
                    {
                        px.preFillGameObjectList.Clear();
                        for (int i = 0; i < pageGos.Count; i++)
                            px.preFillGameObjectList.Add(pageGos[i]);
                    }
                    px.preFillCount = pageGos.Count;

                    if (px.arrayList != null)
                    {
                        px.arrayList.Clear();
                        for (int i = 0; i < pageGos.Count; i++)
                            px.arrayList.Add(pageGos[i]);
                    }
                }
            }

            // 6. Configure MAGNIFICATION FOV override for Cosimo Mag
            var magTf = docGo.transform.Find("MAGNIFICATION");
            if (magTf != null)
            {
                var magFsm = magTf.GetComponent<PlayMakerFSM>();
                var fovVar = magFsm?.FsmVariables?.GetFsmFloat("MAGNIFICATION");
                if (fovVar != null)
                    fovVar.Value = magFov;
            }

            _spawnedUiDocs.Add(docGo);
            return docGo;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[NativeDocs] CreateMultiPageLetter('{uniqueDocName}') failed: {ex}");
                if (docGo != null) Object.DestroyImmediate(docGo);
                return null;
            }
        }

        private const string VanillaRedLetterTemplateName = "RED LETTER OFFICE - doc";
        private const string VanillaRedLetterUprightNumeralDocName = "RED LETTER BOUDOIR - doc";

        /// <summary>
        /// Clones Blue Prince's authentic <c>RED LETTER OFFICE - doc</c> rig (painterly crimson 3D envelope
        /// with embossed numeral, peeking opened red envelope behind every page, aged black-bordered fanned
        /// stationery sheets, and crisp <c>LD-remington</c> typewriter typography + top-right date header).
        /// Supports arbitrary page counts and optional Layer-30 <c>Cosimo Mag</c> magnified margin notes.
        /// </summary>
        public static GameObject CreateRedLetter(
            string uniqueDocName,
            string envelopeNumeral,
            string page1DateHeader,
            string[] pageBodies,
            string[] magnifiedSecrets = null,
            [CallerFilePath] string callerFile = null,
            [CallerMemberName] string callerMember = null)
        {
            if (string.IsNullOrEmpty(uniqueDocName) || pageBodies == null || pageBodies.Length == 0)
                return null;
            RecordDocSource(uniqueDocName, callerFile, callerMember);

            var uiDocsGo = GetUiDocumentsGo();
            if (uiDocsGo == null) return null;

            var docsRoot = uiDocsGo.transform.Find("DOCUMENTS");
            if (docsRoot == null) return null;

            var existing = docsRoot.Find(uniqueDocName);
            if (existing != null)
                return existing.gameObject;

            var template = docsRoot.Find(VanillaRedLetterTemplateName);
            if (template == null)
            {
                ExpansionCore.Log.Warning($"[NativeDocs] Vanilla template '{VanillaRedLetterTemplateName}' not found under DOCUMENTS.");
                return null;
            }

            var docGo = Object.Instantiate(template.gameObject, docsRoot, false);
            docGo.name = uniqueDocName;
            docGo.SetActive(false);

            try
            {
                // Strip any vanilla root PlayMakerFSM (keeping BluePrince.UI.UIScreen!)
                var rootFsms = docGo.GetComponents<PlayMakerFSM>();
                for (int i = 0; i < rootFsms.Length; i++)
                    Object.DestroyImmediate(rootFsms[i]);

                var pageGos = new List<GameObject>(pageBodies.Length + 1);

                // 1. Page 0: Authentic dark-crimson 3D Red Letter Envelope with embossed numeral
                var envTf = docGo.transform.Find("Envelope");
                if (envTf != null)
                {
                    envTf.gameObject.SetActive(true);
                    DestroyChildImmediate(envTf, "color - point_4");

                    // Replace Office's sideways "8" (infinity) numeral with Boudoir's authentic upright Red Letter numeral
                    var boudoirTextTf = docsRoot.Find($"{VanillaRedLetterUprightNumeralDocName}/Envelope/Text");
                    Transform envTextTf = envTf.Find("Text");
                    if (boudoirTextTf != null)
                    {
                        if (envTextTf != null)
                            Object.DestroyImmediate(envTextTf.gameObject);
                        var clonedNumGo = Object.Instantiate(boudoirTextTf.gameObject, envTf, false);
                        clonedNumGo.name = "Text";
                        envTextTf = clonedNumGo.transform;
                    }
                    if (envTextTf != null)
                    {
                        var envTmp = envTextTf.GetComponent<TextMeshPro>();
                        if (envTmp != null)
                        {
                            envTmp.text = string.IsNullOrEmpty(envelopeNumeral) ? "" : envelopeNumeral;
                            envTmp.color = new Color(0.934f, 0.921f, 0.921f, 0.28f);
                        }
                    }

                    pageGos.Add(envTf.gameObject);
                }

                // 2. Pages 1..N: Reuse Office's authentic Page 1..4 (preserving peeking opened red Envelope & black-bordered PAPER stack!)
                var page1Tf = docGo.transform.Find("Page 1");
                var page2Tf = docGo.transform.Find("Page 2");
                if (page1Tf == null)
                {
                    ExpansionCore.Log.Warning("[NativeDocs] Cloned Red Letter missing 'Page 1'.");
                    Object.DestroyImmediate(docGo);
                    return null;
                }

                var letterPageGos = new List<GameObject>(pageBodies.Length);
                for (int i = 0; i < pageBodies.Length; i++)
                {
                    GameObject pageGo;
                    var existingPageTf = docGo.transform.Find($"Page {i + 1}");
                    if (existingPageTf != null)
                    {
                        pageGo = existingPageTf.gameObject;
                    }
                    else
                    {
                        var cloneSrc = (page2Tf != null ? page2Tf : page1Tf).gameObject;
                        pageGo = Object.Instantiate(cloneSrc, docGo.transform, false);
                        pageGo.name = $"Page {i + 1}";
                    }
                    letterPageGos.Add(pageGo);
                }

                // Remove unused extra vanilla pages (e.g. Page 3, Page 4 when our letter has 2 pages)
                for (int extra = pageBodies.Length + 1; extra <= 6; extra++)
                    DestroyChildImmediate(docGo.transform, $"Page {extra}");

                // Match fanned under-sheet count cleanly when the letter has <= 2 pages
                if (pageBodies.Length <= 2)
                {
                    DestroyChildImmediate(letterPageGos[0].transform, "PAPER (2)");
                    if (letterPageGos.Count >= 2)
                        DestroyChildImmediate(letterPageGos[1].transform, "PAPER (4)");
                }

                // Populate text, top-right date on Page 1, and optional Layer-30 Cosimo Mag margin notes
                for (int i = 0; i < letterPageGos.Count; i++)
                {
                    var pageGo = letterPageGos[i];
                    pageGo.SetActive(false);

                    // Top-right date header on Page 1 (Text (1))
                    var dateTf = pageGo.transform.Find("Text (1)");
                    if (dateTf != null)
                    {
                        var dateTmp = dateTf.GetComponent<TextMeshPro>();
                        if (dateTmp != null)
                        {
                            bool showDate = i == 0 && !string.IsNullOrWhiteSpace(page1DateHeader);
                            dateTf.gameObject.SetActive(showDate);
                            if (showDate)
                            {
                                if (page1DateHeader.Length > 10)
                                    dateTf.localPosition += new Vector3(0.26f, 0f, 0f); // +X shifts left cleanly inside right border
                                dateTmp.text = SanitizeGlyphsForFont(page1DateHeader, dateTmp.font);
                            }
                        }
                    }

                    // Primary typewriter body (Text)
                    var textTf = pageGo.transform.Find("Text");
                    if (textTf != null)
                    {
                        var tmp = textTf.GetComponent<TextMeshPro>();
                        if (tmp != null)
                            tmp.text = SanitizeGlyphsForFont(pageBodies[i] ?? "", tmp.font);

                        if (magnifiedSecrets != null && i < magnifiedSecrets.Length && !string.IsNullOrEmpty(magnifiedSecrets[i]))
                        {
                            var secretGo = Object.Instantiate(textTf.gameObject, pageGo.transform, false);
                            secretGo.name = "SecretMagText_L30";
                            secretGo.layer = 30; // Transparent -> visible ONLY through Cosimo Mag!
                            secretGo.transform.localPosition = textTf.localPosition + new Vector3(0f, 0.006f, 2.38f);
                            var secTmp = secretGo.GetComponent<TextMeshPro>();
                            if (secTmp != null)
                            {
                                secTmp.fontSize = Math.Max(2.2f, secTmp.fontSize * 0.62f);
                                secTmp.color = new Color(0.24f, 0.04f, 0.04f, 0.92f);
                                secTmp.text = SanitizeGlyphsForFont(magnifiedSecrets[i], secTmp.font);
                            }
                        }
                    }

                    pageGos.Add(pageGo);
                }

                // 3. Ensure Document Light (1) illuminates L0|L28|L29|L30 so Cosimo Mag secrets are warmly lit
                var docLightTf = docGo.transform.Find("Document Light (1)");
                if (docLightTf != null)
                {
                    var lightComp = docLightTf.GetComponent<Light>();
                    if (lightComp != null)
                        lightComp.cullingMask = (1 << 0) | (1 << 28) | (1 << 29) | (1 << 30);
                }

                // 4. Rewire direct child `rewired TURN` PlayMakerArrayListProxy ("PAGES") for exact N pages
                var rewiredTf = docGo.transform.Find("rewired TURN") ?? docGo.transform.Find("FLIP CLICK/rewired TURN");
                if (rewiredTf != null)
                {
                    var proxies = rewiredTf.GetComponents<PlayMakerArrayListProxy>();
                    for (int p = 0; p < proxies.Length; p++)
                    {
                        var px = proxies[p];
                        if (px == null || !string.Equals(px.referenceName, "PAGES", StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (px.preFillGameObjectList != null)
                        {
                            px.preFillGameObjectList.Clear();
                            for (int i = 0; i < pageGos.Count; i++)
                                px.preFillGameObjectList.Add(pageGos[i]);
                        }
                        px.preFillCount = pageGos.Count;

                        if (px.arrayList != null)
                        {
                            px.arrayList.Clear();
                            for (int i = 0; i < pageGos.Count; i++)
                                px.arrayList.Add(pageGos[i]);
                        }
                    }
                }

                _spawnedUiDocs.Add(docGo);
                return docGo;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[NativeDocs] CreateRedLetter('{uniqueDocName}') failed: {ex}");
                if (docGo != null) Object.DestroyImmediate(docGo);
                return null;
            }
        }

        /// <summary>
        /// Clones Blue Prince's authentic <c>RED LETTER OFFICE - doc</c> rig (3D Envelope as Page 0,
        /// peeking opened envelope behind every page, and clean fanned stationery sheets), recolors
        /// every envelope mesh to <paramref name="envelopeTint"/> (e.g. Mt. Holly Blue matching the
        /// Belvedere Blue Letter), populates custom prose + handwritten/typewriter font + optional
        /// Layer-30 <c>Cosimo Mag</c> secrets + optional per-page Layer-28 footer illustrations (e.g.
        /// Auravei's hand-inked Rogue Moon footer), and rewires <c>PAGES</c> cleanly for N pages.
        /// </summary>
        public static GameObject CreateColoredLetter(
            string uniqueDocName,
            Color envelopeTint,
            string envelopeCoverText,
            string[] pageBodies,
            string[] magnifiedSecrets = null,
            string preferredFontHint = "handwritten",
            float fontSizeScale = 1.0f,
            Color? inkColor = null,
            float magFov = 10.0f,
            Texture2D[] pageFooterIllustrations = null,
            float footerLocalZ = 0.88f,
            float footerLocalHeight = 0.62f,
            [CallerFilePath] string callerFile = null,
            [CallerMemberName] string callerMember = null)
        {
            if (string.IsNullOrEmpty(uniqueDocName) || pageBodies == null || pageBodies.Length == 0)
                return null;
            RecordDocSource(uniqueDocName, callerFile, callerMember);

            var uiDocsGo = GetUiDocumentsGo();
            if (uiDocsGo == null) return null;

            var docsRoot = uiDocsGo.transform.Find("DOCUMENTS");
            if (docsRoot == null) return null;

            var existing = docsRoot.Find(uniqueDocName);
            if (existing != null)
                return existing.gameObject;

            var template = docsRoot.Find(VanillaRedLetterTemplateName);
            if (template == null)
            {
                ExpansionCore.Log.Warning($"[NativeDocs] Vanilla template '{VanillaRedLetterTemplateName}' not found under DOCUMENTS.");
                return null;
            }

            TMP_FontAsset customFont = null;
            Material customFontMat = null;
            if (!string.IsNullOrWhiteSpace(preferredFontHint))
                TryFindNativeDocumentFont(docsRoot, preferredFontHint, out customFont, out customFontMat);

            var docGo = Object.Instantiate(template.gameObject, docsRoot, false);
            docGo.name = uniqueDocName;
            docGo.SetActive(false);

            try
            {
                // Strip any vanilla root PlayMakerFSM (keeping BluePrince.UI.UIScreen!)
                var rootFsms = docGo.GetComponents<PlayMakerFSM>();
                for (int i = 0; i < rootFsms.Length; i++)
                    Object.DestroyImmediate(rootFsms[i]);

                // Recolor EVERY 3D Envelope mesh (Page 0 + peeking Envelope (1)/(2) behind pages) cleanly!
                ApplyEnvelopeColorTint(docGo, envelopeTint, disableLightProbes: true);

                // Disable estate light probes on all PAPER sheets so pages render evenly under Document Light (1)
                var allMrs = docGo.GetComponentsInChildren<MeshRenderer>(true);
                for (int i = 0; i < allMrs.Length; i++)
                {
                    var mr = allMrs[i];
                    if (mr == null) continue;
                    string n = mr.gameObject.name ?? "";
                    if (n.IndexOf("PAPER", StringComparison.OrdinalIgnoreCase) >= 0)
                        DisableDocumentProbes(mr.gameObject, isUnderSheet: false);
                }

                var pageGos = new List<GameObject>(pageBodies.Length + 1);

                // 1. Page 0: Colored 3D Envelope cover (identical style to Belvedere Blue Letter)
                var envTf = docGo.transform.Find("Envelope");
                if (envTf != null)
                {
                    envTf.gameObject.SetActive(true);
                    DestroyChildImmediate(envTf, "color - point_4");

                    var envTextTf = envTf.Find("Text");
                    if (envTextTf != null)
                    {
                        var envTmp = envTextTf.GetComponent<TextMeshPro>();
                        if (envTmp != null)
                        {
                            if (string.IsNullOrWhiteSpace(envelopeCoverText))
                            {
                                envTextTf.gameObject.SetActive(false);
                            }
                            else
                            {
                                if (customFont != null && customFontMat != null)
                                {
                                    envTmp.font = customFont;
                                    envTmp.fontSharedMaterial = customFontMat;
                                }
                                envTmp.margin = Vector4.zero;
                                envTmp.rectTransform.pivot = new Vector2(0.5f, 0.5f);
                                envTmp.rectTransform.sizeDelta = new Vector2(10f, 3f);
                                envTmp.alignment = TextAlignmentOptions.Center;
                                envTmp.enableWordWrapping = true;
                                envTmp.fontSize = 4.8f;
                                envTmp.color = new Color(0.92f, 0.96f, 1.0f, 0.85f);
                                envTmp.text = SanitizeGlyphsForFont(envelopeCoverText, envTmp.font);
                                envTextTf.localPosition = new Vector3(0f, 0.14f, 0f);
                                envTextTf.localRotation = new Quaternion(0f, 0.7071068f, -0.7071068f, 0f);
                                envTextTf.localScale = new Vector3(0.1912f, 0.1830f, 0.1216f);
                                envTmp.ForceMeshUpdate(true, true);
                            }
                        }
                    }

                    pageGos.Add(envTf.gameObject);
                }

                // 2. Pages 1..N: Clean prose + peeking opened colored envelope + optional footer illustration
                var page1Tf = docGo.transform.Find("Page 1");
                var page2Tf = docGo.transform.Find("Page 2");
                if (page1Tf == null)
                {
                    ExpansionCore.Log.Warning("[NativeDocs] Cloned Colored Letter missing 'Page 1'.");
                    Object.DestroyImmediate(docGo);
                    return null;
                }

                var letterPageGos = new List<GameObject>(pageBodies.Length);
                for (int i = 0; i < pageBodies.Length; i++)
                {
                    GameObject pageGo;
                    var existingPageTf = docGo.transform.Find($"Page {i + 1}");
                    if (existingPageTf != null)
                    {
                        pageGo = existingPageTf.gameObject;
                    }
                    else
                    {
                        var cloneSrc = (page2Tf != null ? page2Tf : page1Tf).gameObject;
                        pageGo = Object.Instantiate(cloneSrc, docGo.transform, false);
                        pageGo.name = $"Page {i + 1}";
                    }
                    letterPageGos.Add(pageGo);
                }

                for (int extra = pageBodies.Length + 1; extra <= 6; extra++)
                    DestroyChildImmediate(docGo.transform, $"Page {extra}");

                // Match fanned under-sheet count cleanly to exact page count
                if (pageBodies.Length == 1)
                {
                    DestroyChildImmediate(letterPageGos[0].transform, "PAPER (1)");
                    DestroyChildImmediate(letterPageGos[0].transform, "PAPER (2)");
                }
                else if (pageBodies.Length == 2)
                {
                    DestroyChildImmediate(letterPageGos[0].transform, "PAPER (2)");
                    if (letterPageGos.Count >= 2)
                        DestroyChildImmediate(letterPageGos[1].transform, "PAPER (4)");
                }

                for (int i = 0; i < letterPageGos.Count; i++)
                {
                    var pageGo = letterPageGos[i];
                    pageGo.SetActive(false);

                    // Hide Office's top-right date header on personal letters
                    SetChildActiveIfPresent(pageGo.transform, "Text (1)", false);

                    var textTf = pageGo.transform.Find("Text");
                    if (textTf != null)
                    {
                        ConfigureLetterBodyTmp(
                            textTf,
                            pageBodies[i],
                            customFont,
                            customFontMat,
                            fontSizeScale,
                            inkColor);

                        if (magnifiedSecrets != null && i < magnifiedSecrets.Length && !string.IsNullOrEmpty(magnifiedSecrets[i]))
                            AttachLayer30MagSecret(pageGo.transform, textTf, magnifiedSecrets[i], inkColor);
                    }

                    // Optional Layer-28 hand-inked footer illustration (visible normally & magnified in Cosimo Mag!)
                    if (pageFooterIllustrations != null &&
                        i < pageFooterIllustrations.Length &&
                        pageFooterIllustrations[i] != null)
                    {
                        AttachPageFooterIllustration(
                            pageGo.transform,
                            textTf,
                            pageFooterIllustrations[i],
                            footerLocalZ,
                            footerLocalHeight);
                    }

                    pageGos.Add(pageGo);
                }

                // 3. Ensure Document Light (1) illuminates L0|L28|L29|L30 cleanly
                var docLightTf = docGo.transform.Find("Document Light (1)");
                if (docLightTf != null)
                {
                    var lightComp = docLightTf.GetComponent<Light>();
                    if (lightComp != null)
                        lightComp.cullingMask = (1 << 0) | (1 << 28) | (1 << 29) | (1 << 30);
                }

                // 4. Clone MAGNIFICATION from ENTRANCE LETTER - doc if missing so Cosimo Mag zooms cleanly
                var magTf = docGo.transform.Find("MAGNIFICATION");
                if (magTf == null)
                {
                    var entranceMag = docsRoot.Find($"{VanillaLetterTemplateName}/MAGNIFICATION");
                    if (entranceMag != null)
                    {
                        var magClone = Object.Instantiate(entranceMag.gameObject, docGo.transform, false);
                        magClone.name = "MAGNIFICATION";
                        magTf = magClone.transform;
                    }
                }
                if (magTf != null)
                {
                    var magFsm = magTf.GetComponent<PlayMakerFSM>();
                    var fovVar = magFsm?.FsmVariables?.GetFsmFloat("MAGNIFICATION");
                    if (fovVar != null)
                        fovVar.Value = magFov;
                }

                // 5. Rewire rewired TURN PlayMakerArrayListProxy ("PAGES") for exact [Envelope, Page 1..N]
                var rewiredTf = docGo.transform.Find("rewired TURN") ?? docGo.transform.Find("FLIP CLICK/rewired TURN");
                if (rewiredTf != null)
                {
                    var proxies = rewiredTf.GetComponents<PlayMakerArrayListProxy>();
                    for (int p = 0; p < proxies.Length; p++)
                    {
                        var px = proxies[p];
                        if (px == null || !string.Equals(px.referenceName, "PAGES", StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (px.preFillGameObjectList != null)
                        {
                            px.preFillGameObjectList.Clear();
                            for (int i = 0; i < pageGos.Count; i++)
                                px.preFillGameObjectList.Add(pageGos[i]);
                        }
                        px.preFillCount = pageGos.Count;

                        if (px.arrayList != null)
                        {
                            px.arrayList.Clear();
                            for (int i = 0; i < pageGos.Count; i++)
                                px.arrayList.Add(pageGos[i]);
                        }
                    }
                }

                _spawnedUiDocs.Add(docGo);
                return docGo;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[NativeDocs] CreateColoredLetter('{uniqueDocName}') failed: {ex}");
                if (docGo != null) Object.DestroyImmediate(docGo);
                return null;
            }
        }

        private static void AttachPageFooterIllustration(
            Transform pageTf,
            Transform textTf,
            Texture2D tex,
            float localZ,
            float localHeight)
        {
            if (pageTf == null || tex == null) return;

            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name = "CotR_PageFooterIllustration";
            quad.layer = 28; // UI documents: rendered by BOTH /UI OVERLAY CAM and Cosimo Mag lens!
            quad.transform.SetParent(pageTf, false);

            // Match Page 1/Text facing rotation: Euler(90, 180, 0) => Quad +X = camera Right,
            // Quad +Y = camera Up, Quad -Z (front normal) = toward /UI OVERLAY CAM.
            Quaternion facingRot = textTf != null
                ? textTf.localRotation
                : Quaternion.Euler(90f, 180f, 0f);

            // Compensate for /UI OVERLAY CAM/UI Documents/DOCUMENTS non-uniform scale (2.339, 1.728, 1.960)
            // so circular motifs (e.g. Rogue Moon) render with exact 1:1 undistorted geometry.
            const float docsAspectCompX = 1.960f / 2.339f;
            float texAspect = (tex.height > 0) ? ((float)tex.width / tex.height) : 2.0f;
            float localWidth = localHeight * texAspect * docsAspectCompX;

            quad.transform.localPosition = new Vector3(0f, 0.012f, localZ);
            quad.transform.localRotation = facingRot;
            quad.transform.localScale = new Vector3(localWidth, localHeight, 1f);

            var col = quad.GetComponent<Collider>();
            if (col != null) Object.DestroyImmediate(col);

            var mr = quad.GetComponent<MeshRenderer>();
            if (mr != null)
            {
                var sh = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Transparent");
                if (sh != null)
                {
                    var mat = new Material(sh)
                    {
                        name = "CotR_PageFooterIllustrationMat",
                        mainTexture = tex,
                        color = Color.white,
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                    if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", tex);
                    if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);
                    mr.sharedMaterial = mat;
                }
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
                mr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
                mr.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
            }
        }

        /// <summary>
        /// Spawns a cloned vanilla 3D Red Letter envelope (<c>Red Envelope</c> — identical 3D mesh and
        /// <c>Bequest_UW Saturated</c> brushwork shader to the Belvedere Gazebo Blue Letter),
        /// recolors it to <paramref name="envelopeTint"/>, seats its bottom face flush on the surface,
        /// adds a tight Layer-10 clickable <see cref="BoxCollider"/>, and registers it with
        /// <see cref="NativeDocumentHelper"/> so clicking lifts it off the surface into native
        /// <c>/UI OVERLAY CAM/UI Documents</c> and restores it cleanly on close.
        /// </summary>
        public static GameObject SpawnColoredEnvelopeProp(
            string uniqueDocName,
            Transform parent,
            Vector3 localPos,
            Vector3 localEuler,
            Color envelopeTint,
            float uniformScale = 0.80f,
            bool disableLightProbes = false,
            int meshLayerOverride = -1)
        {
            if (string.IsNullOrEmpty(uniqueDocName) || parent == null) return null;

            var existing = parent.Find(uniqueDocName);
            if (existing != null)
                return existing.gameObject;

            GameObject envSrc = null;
            var ug = ExpansionSceneCache.GetUndergroundRoot();
            Transform wtEnv = ug != null
                ? ug.transform.Find("WATCH TOWERS/_CULLABLE Watch Tower/_GAMEPLAY/Safe Content/RED LETTER UNDERGROUND - doc/Red Envelope")
                : null;
            if (wtEnv != null)
                envSrc = wtEnv.gameObject;

            if (envSrc == null)
            {
                var all = Resources.FindObjectsOfTypeAll<Transform>(); // perf-ok: one-shot prop spawn
                for (int i = 0; i < all.Length; i++)
                {
                    var tr = all[i];
                    if (tr != null && string.Equals(tr.name, "Red Envelope", StringComparison.Ordinal) && tr.GetComponent<MeshFilter>() != null)
                    {
                        envSrc = tr.gameObject;
                        break;
                    }
                }
            }

            if (envSrc == null)
            {
                ExpansionCore.Log.Warning($"[NativeDocs] Vanilla 'Red Envelope' mesh not found for '{uniqueDocName}'.");
                return null;
            }

            var anchor = new GameObject(uniqueDocName);
            anchor.layer = 10; // Clickable
            anchor.transform.SetParent(parent, false);
            anchor.transform.localPosition = localPos;
            anchor.transform.localRotation = Quaternion.Euler(localEuler);
            anchor.transform.localScale = Vector3.one * uniformScale;

            var cloneGo = Object.Instantiate(envSrc, anchor.transform, false);
            cloneGo.name = "ColoredEnvelope_Mesh";
            cloneGo.SetActive(true);
            cloneGo.transform.localPosition = Vector3.zero;
            cloneGo.transform.localRotation = Quaternion.identity;
            cloneGo.transform.localScale = Vector3.one;

            var fsms = cloneGo.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++)
                if (fsms[i] != null) Object.DestroyImmediate(fsms[i]);
            var cols = cloneGo.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++)
                if (cols[i] != null) Object.DestroyImmediate(cols[i]);
            var lights = cloneGo.GetComponentsInChildren<Light>(true);
            for (int i = 0; i < lights.Length; i++)
                if (lights[i] != null) Object.DestroyImmediate(lights[i]);

            int targetMeshLayer = meshLayerOverride >= 0 ? meshLayerOverride : LayerMask.NameToLayer("Light Layer 1");
            int noLightLayer = LayerMask.NameToLayer("NO LIGHT");
            var tfs = cloneGo.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < tfs.Length; i++)
            {
                var t = tfs[i];
                if (t == null) continue;
                bool isOut = t.name != null && t.name.StartsWith("OUT_", StringComparison.OrdinalIgnoreCase);
                if (isOut && noLightLayer >= 0) t.gameObject.layer = noLightLayer;
                else if (!isOut && targetMeshLayer >= 0) t.gameObject.layer = targetMeshLayer;
            }

            ApplyEnvelopeColorTint(cloneGo, envelopeTint, disableLightProbes: disableLightProbes);

            var mrs = cloneGo.GetComponentsInChildren<MeshRenderer>(true);
            for (int i = 0; i < mrs.Length; i++)
            {
                if (mrs[i] == null) continue;
                mrs[i].enabled = true;
                mrs[i].shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                mrs[i].receiveShadows = true;
            }

            // Seat bottom face cleanly flush onto the tabletop
            var mf = cloneGo.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null)
            {
                float minY = mf.sharedMesh.bounds.min.y;
                if (minY < 0f)
                    cloneGo.transform.localPosition = new Vector3(0f, -minY + 0.002f, 0f);
            }

            // Tight Layer-10 clickable collider matching the physical envelope footprint
            var box = anchor.AddComponent<BoxCollider>();
            box.isTrigger = true;
            box.center = new Vector3(0f, 0.025f, 0f);
            box.size = new Vector3(0.46f, 0.09f, 0.28f);

            RegisterWorldProp(anchor);
            return anchor;
        }

        /// <summary>
        /// Clones Blue Prince's authentic <c>RED LETTER STUDY - doc</c> rig (3D Red Letter envelope,
        /// peeking opened envelope behind every page, fanned letter sheets, and the unrolled Blueprint +
        /// clickable Found Floorplan card + embedded YES/NO prompt on the final page), recolors every
        /// envelope mesh to <paramref name="envelopeTint"/> (e.g. rich Mt. Holly Blue), strips all vanilla
        /// Closed Exhibit FSMs, populates custom prose + optional Layer-30 <c>Cosimo Mag</c> secret ink,
        /// and wires C# click handling for the embedded Found Floorplan pickup!
        /// </summary>
        public static GameObject CreateColoredLetterWithFoundFloorplan(
            string uniqueDocName,
            Color envelopeTint,
            string envelopeCoverText,
            string[] pageBodies,
            string[] magnifiedSecrets,
            string floorplanDisplayName,
            Texture2D floorplanCardTex,
            Func<bool> isFloorplanUnlocked,
            Action onFloorplanAccepted,
            string preferredFontHint = "handwritten",
            float fontSizeScale = 1.0f,
            Color? inkColor = null,
            float magFov = 10.0f,
            bool isDelvingPool = false,
            [CallerFilePath] string callerFile = null,
            [CallerMemberName] string callerMember = null)
        {
            if (string.IsNullOrEmpty(uniqueDocName) || pageBodies == null || pageBodies.Length == 0)
                return null;
            RecordDocSource(uniqueDocName, callerFile, callerMember);

            var uiDocsGo = GetUiDocumentsGo();
            if (uiDocsGo == null) return null;

            var docsRoot = uiDocsGo.transform.Find("DOCUMENTS");
            if (docsRoot == null) return null;

            var existing = docsRoot.Find(uniqueDocName);
            if (existing != null)
                return existing.gameObject;

            var template = docsRoot.Find(VanillaStudyRedLetterTemplateName);
            if (template == null)
            {
                ExpansionCore.Log.Warning($"[NativeDocs] Vanilla template '{VanillaStudyRedLetterTemplateName}' not found under DOCUMENTS.");
                return null;
            }

            TMP_FontAsset customFont = null;
            Material customFontMat = null;
            if (!string.IsNullOrWhiteSpace(preferredFontHint))
                TryFindNativeDocumentFont(docsRoot, preferredFontHint, out customFont, out customFontMat);

            var docGo = Object.Instantiate(template.gameObject, docsRoot, false);
            docGo.name = uniqueDocName;
            docGo.SetActive(false);

            try
            {
                // 1. Strip vanilla root PlayMakerFSM (which activates Closed Exhibit Find - menu), keeping UIScreen!
                var rootFsms = docGo.GetComponents<PlayMakerFSM>();
                for (int i = 0; i < rootFsms.Length; i++)
                    Object.DestroyImmediate(rootFsms[i]);

                // Strip ALL vanilla FSMs from Envelope & Page 1..3 so Closed Exhibit / PLAN PICKER never fire!
                // (Strictly preserve FLIP CLICK, EXITCLICK, and rewired TURN FSMs!)
                string[] pageChildNames = { "Envelope", "Page 1", "Page 2", "Page 3" };
                for (int c = 0; c < pageChildNames.Length; c++)
                {
                    var childTf = docGo.transform.Find(pageChildNames[c]);
                    if (childTf == null) continue;
                    var childFsms = childTf.GetComponentsInChildren<PlayMakerFSM>(true);
                    for (int f = 0; f < childFsms.Length; f++)
                    {
                        if (childFsms[f] != null)
                            Object.DestroyImmediate(childFsms[f]);
                    }
                }

                // 2. Recolor EVERY 3D Envelope mesh (Page 0 + peeking Envelope (1)/(2) on Pages 1..3) cleanly to Blue!
                ApplyEnvelopeColorTint(docGo, envelopeTint, disableLightProbes: true);

                // Disable estate light probes on all PAPER sheets so pages render cleanly under Document Light (1)
                var allMrs = docGo.GetComponentsInChildren<MeshRenderer>(true);
                for (int i = 0; i < allMrs.Length; i++)
                {
                    var mr = allMrs[i];
                    if (mr == null) continue;
                    string n = mr.gameObject.name ?? "";
                    if (n.IndexOf("PAPER", StringComparison.OrdinalIgnoreCase) >= 0)
                        DisableDocumentProbes(mr.gameObject, isUnderSheet: false);
                }

                var pageGos = new List<GameObject>(pageBodies.Length + 2);

                // 3. Page 0: Blue Envelope cover
                var envTf = docGo.transform.Find("Envelope");
                if (envTf != null)
                {
                    envTf.gameObject.SetActive(true);
                    DestroyChildImmediate(envTf, "color - point_4");

                    var envTextTf = envTf.Find("Text");
                    if (envTextTf != null)
                    {
                        var envTmp = envTextTf.GetComponent<TextMeshPro>();
                        if (envTmp != null)
                        {
                            if (string.IsNullOrWhiteSpace(envelopeCoverText))
                            {
                                envTextTf.gameObject.SetActive(false);
                            }
                            else
                            {
                                if (customFont != null && customFontMat != null)
                                {
                                    envTmp.font = customFont;
                                    envTmp.fontSharedMaterial = customFontMat;
                                }
                                envTmp.margin = Vector4.zero;
                                envTmp.rectTransform.pivot = new Vector2(0.5f, 0.5f);
                                envTmp.rectTransform.sizeDelta = new Vector2(10f, 3f);
                                envTmp.alignment = TextAlignmentOptions.Center;
                                envTmp.enableWordWrapping = true;
                                envTmp.fontSize = 4.8f;
                                envTmp.color = new Color(0.92f, 0.96f, 1.0f, 0.85f);
                                envTmp.text = SanitizeGlyphsForFont(envelopeCoverText, envTmp.font);
                                envTextTf.localPosition = new Vector3(0f, 0.14f, 0f);
                                envTmp.ForceMeshUpdate(true, true);
                            }
                        }
                    }

                    pageGos.Add(envTf.gameObject);
                }

                // 4. Pages 1..2: Clean prose + handwritten font + Layer 30 Cosimo Mag secret (zero stale Caleb text!)
                var page1Tf = docGo.transform.Find("Page 1");
                var page2Tf = docGo.transform.Find("Page 2");
                var page3Tf = docGo.transform.Find("Page 3");
                if (page1Tf == null || page2Tf == null || page3Tf == null)
                {
                    ExpansionCore.Log.Warning("[NativeDocs] Cloned Study Red Letter missing Page 1/2/3.");
                    Object.DestroyImmediate(docGo);
                    return null;
                }

                // Helper action to clear all stale TMP text under peeking sub-pages so vanilla Caleb prose never leaks
                ClearAllTmpUnder(page1Tf.Find("Page 2"));
                ClearAllTmpUnder(page1Tf.Find("Page 2 (1)"));
                ClearAllTmpUnder(page2Tf.Find("Page 1"));
                ClearAllTmpUnder(page2Tf.Find("Page 2 (1)"));
                ClearAllTmpUnder(page3Tf.Find("Page 2"));

                // Page 1 primary body TMP is Page 1/Text (1)
                var page1TextTf = page1Tf.Find("Text (1)");
                // Remember the pristine template font size so cloned pages never get fontSizeScale applied twice
                float baseBodyFontSize = 0f;
                if (page1TextTf != null)
                {
                    var baseTmp = page1TextTf.GetComponent<TextMeshPro>();
                    if (baseTmp != null) baseBodyFontSize = baseTmp.fontSize;
                }
                if (page1TextTf != null)
                {
                    ConfigureLetterBodyTmp(
                        page1TextTf,
                        pageBodies[0],
                        customFont,
                        customFontMat,
                        fontSizeScale,
                        inkColor);

                    if (magnifiedSecrets != null && magnifiedSecrets.Length > 0 && !string.IsNullOrEmpty(magnifiedSecrets[0]))
                        AttachLayer30MagSecret(page1Tf, page1TextTf, magnifiedSecrets[0], inkColor);
                }
                page1Tf.gameObject.SetActive(false);
                pageGos.Add(page1Tf.gameObject);

                // Page 2: Disable Study's multi-block Text / Text (1) / Text (1)_1 and clone Page 1's clean body TMP
                // so Page 1 and Page 2 share identical margins, alignment, font, and clean line-wrap!
                SetChildActiveIfPresent(page2Tf, "Text", false);
                SetChildActiveIfPresent(page2Tf, "Text (1)", false);
                SetChildActiveIfPresent(page2Tf, "Text (1)_1", false);

                if (pageBodies.Length >= 2)
                {
                    Transform page2BodyTf = null;
                    if (page1TextTf != null)
                    {
                        var clonedBody = Object.Instantiate(page1TextTf.gameObject, page2Tf, false);
                        clonedBody.name = "CotR_Page2Body";
                        clonedBody.transform.localPosition = page1TextTf.localPosition;
                        clonedBody.transform.localRotation = page1TextTf.localRotation;
                        clonedBody.transform.localScale = page1TextTf.localScale;
                        page2BodyTf = clonedBody.transform;

                        // Vanilla Page 2 / Page 3 sheets sit at different offsets than Page 1, so copying Page 1's
                        // local text position shifts the left margin. Re-anchor the body to Page 2's PAPER mesh using
                        // the same paper-relative offset Page 1's body has, so margins match exactly.
                        var paper1 = page1Tf.Find("PAPER");
                        var paper2 = page2Tf.Find("PAPER");
                        if (paper1 != null && paper2 != null)
                        {
                            Vector3 offInPaper = paper1.InverseTransformPoint(page1TextTf.position);
                            page2BodyTf.position = paper2.TransformPoint(offInPaper);
                            page2BodyTf.rotation = paper2.rotation * (Quaternion.Inverse(paper1.rotation) * page1TextTf.rotation);
                        }
                        else
                        {
                            ExpansionCore.Log.Warning("[NativeDocs] Page 1/2 PAPER not found; Page 2 margin not re-anchored.");
                        }
                    }
                    else
                    {
                        page2BodyTf = page2Tf.Find("Text (1)");
                        if (page2BodyTf != null) page2BodyTf.gameObject.SetActive(true);
                    }

                    if (page2BodyTf != null)
                    {
                        ConfigureLetterBodyTmp(
                            page2BodyTf,
                            pageBodies[1],
                            customFont,
                            customFontMat,
                            fontSizeScale,
                            inkColor,
                            baseBodyFontSize);

                        if (magnifiedSecrets != null && magnifiedSecrets.Length > 1 && !string.IsNullOrEmpty(magnifiedSecrets[1]))
                            AttachLayer30MagSecret(page2Tf, page2BodyTf, magnifiedSecrets[1], inkColor);
                    }

                    page2Tf.gameObject.SetActive(false);
                    pageGos.Add(page2Tf.gameObject);

                    // Pages 3..N of prose: the vanilla Study letter only has two prose sheets before the blueprint page,
                    // so clone the fully-configured Page 2 sheet for every additional body (inserted BEFORE the blueprint page).
                    for (int extra = 2; extra < pageBodies.Length; extra++)
                    {
                        var extraGo = Object.Instantiate(page2Tf.gameObject, docGo.transform, false);
                        extraGo.name = $"CotR_ProsePage{extra + 1}";
                        extraGo.SetActive(false);
                        var extraTf = extraGo.transform;

                        // Drop cloned secret ink + peek-card; re-attach per-page secret below if provided
                        var staleSecret = extraTf.Find("SecretMagText_L30");
                        if (staleSecret != null) Object.DestroyImmediate(staleSecret.gameObject);
                        SetChildActiveIfPresent(extraTf, "page 2 FLOORPLAN 1 ", false);

                        var extraBodyTf = extraTf.Find("CotR_Page2Body");
                        if (extraBodyTf != null)
                        {
                            extraBodyTf.name = $"CotR_Page{extra + 1}Body";

                            // Instantiating a RectTransform-based TMP re-resolves its anchored position and drifts the body
                            // sideways (page 3 text hugged the left border). Force the exact Page 2 body pose.
                            if (page2BodyTf != null)
                            {
                                extraBodyTf.localPosition = page2BodyTf.localPosition;
                                extraBodyTf.localRotation = page2BodyTf.localRotation;
                                extraBodyTf.localScale = page2BodyTf.localScale;
                                var srcRt = page2BodyTf.TryCast<RectTransform>();
                                var dstRt = extraBodyTf.TryCast<RectTransform>();
                                if (srcRt != null && dstRt != null)
                                {
                                    dstRt.anchorMin = srcRt.anchorMin;
                                    dstRt.anchorMax = srcRt.anchorMax;
                                    dstRt.pivot = srcRt.pivot;
                                    dstRt.sizeDelta = srcRt.sizeDelta;
                                    dstRt.anchoredPosition3D = srcRt.anchoredPosition3D;
                                }
                            }
                            ConfigureLetterBodyTmp(
                                extraBodyTf,
                                pageBodies[extra],
                                customFont,
                                customFontMat,
                                fontSizeScale,
                                inkColor,
                                baseBodyFontSize);

                            if (magnifiedSecrets != null && magnifiedSecrets.Length > extra && !string.IsNullOrEmpty(magnifiedSecrets[extra]))
                                AttachLayer30MagSecret(extraTf, extraBodyTf, magnifiedSecrets[extra], inkColor);
                        }

                        pageGos.Add(extraGo);
                    }
                }

                // Swap peeking Page 2 card texture as well (hidden until Page 3 or kept synced)
                var page2PeekCardTf = page2Tf.Find("page 2 FLOORPLAN 1 ");
                if (page2PeekCardTf != null && floorplanCardTex != null)
                    ApplyFloorplanCardTexture(page2PeekCardTf.gameObject, floorplanCardTex, "CotR_Page2PeekCardMat");

                // 5. Page 3: Unrolled Blueprint + Clickable Found Floorplan Card + Embedded YES/NO Prompt!
                page3Tf.gameObject.SetActive(false);

                var cardTf = page3Tf.Find("FLOORPLAN 1 (2)");
                var menuTf = page3Tf.Find("Closed Exhibit Find - menu");

                if (cardTf != null && floorplanCardTex != null)
                    ApplyFloorplanCardTexture(cardTf.gameObject, floorplanCardTex, "CotR_EmbeddedFoundFloorplanCardMat");

                string upperName = (floorplanDisplayName ?? "FLOORPLAN").Trim().ToUpperInvariant();
                if (menuTf != null)
                {
                    menuTf.gameObject.SetActive(false);

                    // Update embedded prompt TMP ("CLOSED EXHIBIT" -> upperName, plus dark "delving" pool styling if B2)
                    var promptTf = menuTf.Find("TEXT");
                    if (promptTf != null)
                    {
                        var promptTmp = promptTf.GetComponent<TextMeshPro>();
                        if (promptTmp != null)
                        {
                            string orig = promptTmp.text ?? "";
                            promptTmp.text = NativeFoundFloorplanMenu.FormatFoundFloorplanPrompt(
                                orig,
                                "CLOSED EXHIBIT",
                                upperName,
                                isDelvingPool,
                                darkBackdrop: false);
                            promptTmp.ForceMeshUpdate(true, true);
                        }
                    }

                    // Ensure all menu visuals (TEXT, 2 Button Spread (2), YES/NO labels & buttons) are active & enabled
                    EnsureMenuChildrenEnabled(menuTf);
                }

                pageGos.Add(page3Tf.gameObject);

                // 6. Ensure Document Light (1) illuminates L0|L28|L29|L30 so Cosimo Mag secrets AND buttons are cleanly lit
                var docLightTf = docGo.transform.Find("Document Light (1)");
                if (docLightTf != null)
                {
                    var lightComp = docLightTf.GetComponent<Light>();
                    if (lightComp != null)
                        lightComp.cullingMask = (1 << 0) | (1 << 28) | (1 << 29) | (1 << 30);
                }

                // 7. Clone MAGNIFICATION from ENTRANCE LETTER - doc if Study Red Letter lacks one so Cosimo Mag zooms cleanly
                var magTf = docGo.transform.Find("MAGNIFICATION");
                if (magTf == null)
                {
                    var entranceMag = docsRoot.Find($"{VanillaLetterTemplateName}/MAGNIFICATION");
                    if (entranceMag != null)
                    {
                        var magClone = Object.Instantiate(entranceMag.gameObject, docGo.transform, false);
                        magClone.name = "MAGNIFICATION";
                        magTf = magClone.transform;
                    }
                }
                if (magTf != null)
                {
                    var magFsm = magTf.GetComponent<PlayMakerFSM>();
                    var fovVar = magFsm?.FsmVariables?.GetFsmFloat("MAGNIFICATION");
                    if (fovVar != null)
                        fovVar.Value = magFov;
                }

                // 8. Rewire rewired TURN PlayMakerArrayListProxy ("PAGES") for exact [Envelope, Page 1, Page 2, (extra prose pages...), Blueprint page]
                var rewiredTf = docGo.transform.Find("rewired TURN") ?? docGo.transform.Find("FLIP CLICK/rewired TURN");
                if (rewiredTf != null)
                {
                    var proxies = rewiredTf.GetComponents<PlayMakerArrayListProxy>();
                    for (int p = 0; p < proxies.Length; p++)
                    {
                        var px = proxies[p];
                        if (px == null || !string.Equals(px.referenceName, "PAGES", StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (px.preFillGameObjectList != null)
                        {
                            px.preFillGameObjectList.Clear();
                            for (int i = 0; i < pageGos.Count; i++)
                                px.preFillGameObjectList.Add(pageGos[i]);
                        }
                        px.preFillCount = pageGos.Count;

                        if (px.arrayList != null)
                        {
                            px.arrayList.Clear();
                            for (int i = 0; i < pageGos.Count; i++)
                                px.arrayList.Add(pageGos[i]);
                        }
                    }
                }

                // 9. Register C# interactive binding for Page 3's Found Floorplan card + embedded YES/NO prompt
                if (cardTf != null && menuTf != null)
                {
                    var spread = menuTf.Find("2 Button Spread (2)");
                    var yesTf = spread != null ? spread.Find("YES BUTTON") : null;
                    var noTf = spread != null ? spread.Find("NO BUTTON") : null;
                    var yesLabelTf = spread != null ? spread.Find("YES") : null;
                    var noLabelTf = spread != null ? spread.Find("NO") : null;
                    var yesTmp = yesLabelTf != null ? yesLabelTf.GetComponent<TextMeshPro>() : null;
                    var noTmp = noLabelTf != null ? noLabelTf.GetComponent<TextMeshPro>() : null;
                    var flipTf = docGo.transform.Find("FLIP CLICK");
                    var exitTf = docGo.transform.Find("EXITCLICK");

                    var cardCol = cardTf.GetComponent<Collider>();
                    if (cardCol == null)
                    {
                        var box = cardTf.gameObject.AddComponent<BoxCollider>();
                        box.isTrigger = true;
                        cardCol = box;
                    }
                    EnsureRaycastableBoxCollider(cardCol);

                    var yesCol = yesTf != null ? yesTf.GetComponent<Collider>() : null;
                    var noCol = noTf != null ? noTf.GetComponent<Collider>() : null;
                    EnsureRaycastableBoxCollider(yesCol);
                    EnsureRaycastableBoxCollider(noCol);

                    _embeddedFloorplans[uniqueDocName] = new EmbeddedFloorplanBinding
                    {
                        DocName = uniqueDocName,
                        DocGo = docGo,
                        PageGo = page3Tf.gameObject,
                        CardGo = cardTf.gameObject,
                        CardCol = cardCol,
                        CardBaseScale = cardTf.localScale,
                        MenuGo = menuTf.gameObject,
                        YesBtnTf = yesTf,
                        NoBtnTf = noTf,
                        YesCol = yesCol,
                        NoCol = noCol,
                        YesTmp = yesTmp,
                        NoTmp = noTmp,
                        YesBaseColor = yesTmp != null ? yesTmp.color : Color.white,
                        NoBaseColor = noTmp != null ? noTmp.color : Color.white,
                        YesBaseScale = yesTf != null ? yesTf.localScale : Vector3.one,
                        NoBaseScale = noTf != null ? noTf.localScale : Vector3.one,
                        FlipClickCol = flipTf != null ? flipTf.GetComponent<Collider>() : null,
                        ExitClickCol = exitTf != null ? exitTf.GetComponent<Collider>() : null,
                        Page2CardPeekGo = page2PeekCardTf != null ? page2PeekCardTf.gameObject : null,
                        IsUnlocked = isFloorplanUnlocked,
                        OnAccept = onFloorplanAccepted
                    };
                }

                _spawnedUiDocs.Add(docGo);
                return docGo;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[NativeDocs] CreateColoredLetterWithFoundFloorplan('{uniqueDocName}') failed: {ex}");
                if (docGo != null) Object.DestroyImmediate(docGo);
                return null;
            }
        }

        /// <summary>
        /// Recolors any cloned vanilla Red Letter 3D envelope mesh(es) under <paramref name="root"/>
        /// using a cloned <c>Bequest_UW Saturated</c> material with a painterly linen-grain
        /// <c>_ColorTex</c> (preserving all vanilla brushstrokes, hatches, and matte paper finish).
        /// </summary>
        public static void ApplyEnvelopeColorTint(GameObject root, Color envelopeTint, bool disableLightProbes = false)
        {
            if (root == null) return;
            try
            {
                int key = ColorToRgbKey(envelopeTint);
                var tex = GetOrCreatePaperTintTexture(envelopeTint, key);
                var renderers = root.GetComponentsInChildren<MeshRenderer>(true);
                for (int i = 0; i < renderers.Length; i++)
                {
                    var mr = renderers[i];
                    if (mr == null || mr.sharedMaterial == null) continue;
                    string n = mr.gameObject.name ?? "";
                    if (n.IndexOf("Envelope", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    var mat = new Material(mr.sharedMaterial)
                    {
                        name = $"CotR_EnvelopeTint_{key:X6}",
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                    if (mat.HasProperty("_ColorTex"))
                        mat.SetTexture("_ColorTex", tex);
                    else if (mat.HasProperty("_MainTex"))
                        mat.SetTexture("_MainTex", tex);
                    if (mat.HasProperty("_Color"))
                        mat.SetColor("_Color", new Color(0.92f, 0.94f, 0.98f, 1f));
                    if (mat.HasProperty("_SpecularOpacity"))
                        mat.SetFloat("_SpecularOpacity", 0.000f);

                    mr.sharedMaterial = mat;
                    if (disableLightProbes)
                    {
                        mr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
                        mr.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[NativeDocs] ApplyEnvelopeColorTint skipped: {ex.Message}");
            }
        }

        /// <summary>
        /// Clones the Entrance Hall table letter visual prop onto any surface and registers it for
        /// C# hover-cursor + single-click opening via `/UI OVERLAY CAM/UI Documents`.
        /// </summary>
        public static GameObject SpawnTableLetterProp(
            string uniqueDocName,
            Transform parent,
            Vector3 localPos,
            Vector3 localEuler,
            string coverLabel = null)
        {
            if (string.IsNullOrEmpty(uniqueDocName) || parent == null) return null;

            var existing = parent.Find(uniqueDocName);
            if (existing != null)
                return existing.gameObject;

            var vanillaProp = GameObject.Find($"{EntranceGameplayPath}/{VanillaLetterTemplateName}");
            if (vanillaProp == null)
            {
                var ehGo = ExpansionSceneCache.GetEntranceHall();
                var fallbackTf = ehGo != null ? ehGo.transform.Find($"_GAMEPLAY/{VanillaLetterTemplateName}") : null;
                if (fallbackTf != null)
                    vanillaProp = fallbackTf.gameObject;
            }
            if (vanillaProp == null)
            {
                ExpansionCore.Log.Warning("[NativeDocs] Vanilla Entrance Hall table letter prop not found to clone.");
                return null;
            }

            var propGo = Object.Instantiate(vanillaProp, parent, false);
            propGo.name = uniqueDocName; // CRITICAL: Exact match to DOCUMENTS/<uniqueDocName>!
            propGo.layer = 10; // Clickable
            propGo.transform.localPosition = localPos;
            propGo.transform.localRotation = Quaternion.Euler(localEuler);
            propGo.SetActive(true);

            // Strip vanilla PlayMakerFSM from the world prop so our C# click handoff drives it reliably anywhere!
            var propFsms = propGo.GetComponents<PlayMakerFSM>();
            for (int i = 0; i < propFsms.Length; i++)
                Object.DestroyImmediate(propFsms[i]);

            // Clean unused inactive camera/debug children inside PAPER if present
            var paperTf = propGo.transform.Find("PAPER");
            if (paperTf != null)
            {
                DestroyChildImmediate(paperTf, "Target 1");
                DestroyChildImmediate(paperTf, "GameObject");
                DestroyChildImmediate(paperTf, "GameObject (1)");
            }

            // Update or hide the L27 cover label on the physical folded letter
            var labelTf = propGo.transform.Find("Text");
            if (labelTf != null)
            {
                if (string.IsNullOrEmpty(coverLabel))
                {
                    labelTf.gameObject.SetActive(false);
                }
                else
                {
                    var tmp = labelTf.GetComponent<TextMeshPro>();
                    if (tmp != null)
                        tmp.text = coverLabel;
                }
            }

            RegisterWorldProp(propGo);
            return propGo;
        }

        /// <summary>
        /// Clones vanilla `/UI OVERLAY CAM/UI Documents/DOCUMENTS/Tent Blue Memos - doc` into a
        /// standalone single-card Blue Tents memo document. Strips the root `TENT MEMO TEXT` FSM so
        /// vanilla's global Blue Tents string never overwrites the custom message, and formats text
        /// in uppercase matching vanilla `VersicaSerif SDF` Blue Tents cards.
        /// </summary>
        public static GameObject CreateBlueMemoCard(
            string uniqueDocName,
            string memoText,
            [CallerFilePath] string callerFile = null,
            [CallerMemberName] string callerMember = null)
        {
            if (string.IsNullOrEmpty(uniqueDocName)) return null;
            RecordDocSource(uniqueDocName, callerFile, callerMember);

            var uiDocsGo = GetUiDocumentsGo();
            var docsRoot = uiDocsGo != null ? uiDocsGo.transform.Find("DOCUMENTS") : null;
            if (docsRoot == null) return null;

            string formattedText = SanitizeBlueMemoText(memoText);

            var existing = docsRoot.Find(uniqueDocName);
            if (existing != null)
            {
                ApplyBlueMemoCardText(existing.gameObject, formattedText);
                return existing.gameObject;
            }

            var template = docsRoot.Find(VanillaTentBlueMemoTemplateName);
            if (template == null)
            {
                ExpansionCore.Log.Warning($"[NativeDocs] Template '{VanillaTentBlueMemoTemplateName}' not found under DOCUMENTS.");
                return null;
            }

            try
            {
                var docGo = Object.Instantiate(template.gameObject, docsRoot, false);
                docGo.name = uniqueDocName;
                docGo.SetActive(false);
                _spawnedUiDocs.Add(docGo);

                // Strip root PlayMakerFSM (which copies Global Manager/TENT MEMO TEXT into `text` on enable)
                // while preserving BluePrince.UI.UIScreen and EXITCLICK's child FSM.
                var rootFsms = docGo.GetComponents<PlayMakerFSM>();
                for (int i = 0; i < rootFsms.Length; i++)
                    Object.DestroyImmediate(rootFsms[i]);

                // Ensure the blue card mesh renders crisply under Document Light (2) without estate light probe darkening
                var paperTf = docGo.transform.Find("paper");
                if (paperTf != null)
                {
                    paperTf.gameObject.SetActive(true);
                    var mr = paperTf.GetComponent<MeshRenderer>();
                    if (mr != null)
                    {
                        mr.enabled = true;
                        mr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
                    }
                }

                // Ensure Document Light (2) illuminates Layer 28 (UI documents)
                var lights = docGo.GetComponentsInChildren<Light>(true);
                for (int i = 0; i < lights.Length; i++)
                {
                    if (lights[i] == null) continue;
                    lights[i].enabled = true;
                    lights[i].cullingMask |= (1 << 28);
                }

                ApplyBlueMemoCardText(docGo, formattedText);
                ExpansionCore.DebugInfo($"[NativeDocs] Created native Blue Memo card '{uniqueDocName}'.");
                return docGo;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[NativeDocs] CreateBlueMemoCard('{uniqueDocName}') failed: {ex}");
                return null;
            }
        }

        /// <summary>
        /// Clones vanilla `/UI OVERLAY CAM/UI Documents/DOCUMENTS/A NEW CLUE - doc` into a standalone
        /// copy under `DOCUMENTS/`. When <paramref name="stripLibraryCheckout"/> is true, removes
        /// Mt. Holly Library's Simon P. Jones bookplate, pocket, checkout card, `Book Reccorder`, and
        /// `Big Card` popup while preserving all 11 spreads, page turning, and Magnifying Glass clues.
        /// </summary>
        public static GameObject CreateANewClueCopy(
            string uniqueDocName,
            bool stripLibraryCheckout = true,
            [CallerFilePath] string callerFile = null,
            [CallerMemberName] string callerMember = null)
        {
            if (string.IsNullOrEmpty(uniqueDocName)) return null;
            RecordDocSource(uniqueDocName, callerFile, callerMember);

            var uiDocsGo = GetUiDocumentsGo();
            var docsRoot = uiDocsGo != null ? uiDocsGo.transform.Find("DOCUMENTS") : null;
            if (docsRoot == null) return null;

            var existing = docsRoot.Find(uniqueDocName);
            if (existing != null)
                return existing.gameObject;

            var template = docsRoot.Find(VanillaANewClueTemplateName);
            if (template == null)
            {
                ExpansionCore.Log.Warning($"[NativeDocs] Template '{VanillaANewClueTemplateName}' not found under DOCUMENTS.");
                return null;
            }

            GameObject docGo = null;
            try
            {
                docGo = Object.Instantiate(template.gameObject, docsRoot, false);
                docGo.name = uniqueDocName;
                docGo.SetActive(false);

                var pageTurnTf = docGo.transform.Find("PAGE TURN");
                if (stripLibraryCheckout)
                {
                    DestroyChildImmediate(docGo.transform, "Reset big card");
                    if (pageTurnTf != null)
                    {
                        DestroyChildImmediate(pageTurnTf, "Big Card");
                        var page1Tf = pageTurnTf.Find("1");
                        if (page1Tf != null)
                            DestroyChildImmediate(page1Tf, "Checkoutcard");
                    }
                }

                // Collect cloned pages 0..11, reset their active state, and rewire `PAGE TURN/rewired TURN`
                // ("PAGES") in both preFillGameObjectList and arrayList so page flipping always targets this clone.
                if (pageTurnTf != null)
                {
                    var pageGos = new List<GameObject>(12);
                    for (int pageIdx = 0; pageIdx <= 11; pageIdx++)
                    {
                        var pageTf = pageTurnTf.Find(pageIdx.ToString());
                        if (pageTf == null) continue;
                        pageTf.gameObject.SetActive(false);
                        pageGos.Add(pageTf.gameObject);
                    }

                    var rewiredTf = pageTurnTf.Find("rewired TURN");
                    if (rewiredTf != null && pageGos.Count > 0)
                    {
                        var proxies = rewiredTf.GetComponents<PlayMakerArrayListProxy>();
                        for (int p = 0; p < proxies.Length; p++)
                        {
                            var px = proxies[p];
                            if (px == null || !string.Equals(px.referenceName, "PAGES", StringComparison.OrdinalIgnoreCase))
                                continue;

                            if (px.preFillGameObjectList != null)
                            {
                                px.preFillGameObjectList.Clear();
                                for (int i = 0; i < pageGos.Count; i++)
                                    px.preFillGameObjectList.Add(pageGos[i]);
                            }
                            px.preFillCount = pageGos.Count;

                            if (px.arrayList != null)
                            {
                                px.arrayList.Clear();
                                for (int i = 0; i < pageGos.Count; i++)
                                    px.arrayList.Add(pageGos[i]);
                            }
                        }
                    }
                }

                _spawnedUiDocs.Add(docGo);
                ExpansionCore.DebugInfo($"[NativeDocs] Created cloned A New Clue book '{uniqueDocName}' (stripLibraryCheckout={stripLibraryCheckout}).");
                return docGo;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[NativeDocs] CreateANewClueCopy('{uniqueDocName}') failed: {ex}");
                if (docGo != null) Object.DestroyImmediate(docGo);
                return null;
            }
        }

        private static string SanitizeBlueMemoText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            return text.Trim()
                .Replace('\u2018', '\'')
                .Replace('\u2019', '\'')
                .Replace('\u201C', '"')
                .Replace('\u201D', '"')
                .Replace('\u2014', '-')
                .Replace('\u2013', '-')
                .ToUpperInvariant();
        }

        private static void ApplyBlueMemoCardText(GameObject docGo, string formattedText)
        {
            if (docGo == null) return;
            var textTf = docGo.transform.Find("text");
            var tmp = textTf != null ? textTf.GetComponent<TextMeshPro>() : docGo.GetComponentInChildren<TextMeshPro>(true);
            if (tmp == null) return;

            tmp.text = formattedText;
            tmp.enableWordWrapping = true;

            // Keep vanilla font size for short memos, gently auto-shrink only if a 2-sentence memo needs more room
            float baseSize = tmp.fontSize > 0.1f ? tmp.fontSize : 2.2f;
            if (formattedText.Length > 72)
            {
                tmp.enableAutoSizing = true;
                tmp.fontSizeMax = baseSize;
                tmp.fontSizeMin = baseSize * 0.58f;
            }
            else
            {
                tmp.enableAutoSizing = false;
            }
        }

        /// <summary>
        /// Spawns a physical single-card Blue Tents note prop matching vanilla
        /// `/Dining Room/_GAMEPLAY/MEMO CHECK/Tent Blue Memos - doc` (exact `paper` mesh, blue card
        /// material, and real-world dimensions ~25.5 x 16.8 cm) and registers it with
        /// <see cref="BluePrinceFramework.Interaction.WorldInteractionService"/>.
        /// </summary>
        public static GameObject SpawnBlueMemoProp(
            string uniqueDocName,
            Transform parent,
            Vector3 localPos,
            Vector3 localEuler)
        {
            if (string.IsNullOrEmpty(uniqueDocName) || parent == null) return null;

            var existing = parent.Find(uniqueDocName);
            if (existing != null)
                return existing.gameObject;

            var uiDocsGo = GetUiDocumentsGo();
            var docsRoot = uiDocsGo != null ? uiDocsGo.transform.Find("DOCUMENTS") : null;
            var templateDoc = docsRoot != null ? docsRoot.Find(VanillaTentBlueMemoTemplateName) : null;
            var templatePaper = templateDoc != null ? templateDoc.Find("paper") : null;
            if (templatePaper == null)
            {
                ExpansionCore.Log.Warning($"[NativeDocs] Cannot spawn Blue Memo prop: '{VanillaTentBlueMemoTemplateName}/paper' not found.");
                return null;
            }

            var propGo = new GameObject(uniqueDocName);
            propGo.layer = 10; // Clickable
            propGo.transform.SetParent(parent, false);
            propGo.transform.localPosition = localPos;
            propGo.transform.localRotation = Quaternion.Euler(localEuler);

            // Exact vanilla Tent Blue Memos - doc world scale:
            // MEMO CHECK (0.161, 0.119, 0.1349) * Tent Blue Memos - doc (0.7892, 0.6538, 0.6538)
            Vector3 targetWorldScale = new Vector3(0.1271f, 0.0778f, 0.0882f);
            Vector3 pLossy = parent.lossyScale;
            propGo.transform.localScale = new Vector3(
                Mathf.Abs(pLossy.x) > 0.0001f ? targetWorldScale.x / pLossy.x : targetWorldScale.x,
                Mathf.Abs(pLossy.y) > 0.0001f ? targetWorldScale.y / pLossy.y : targetWorldScale.y,
                Mathf.Abs(pLossy.z) > 0.0001f ? targetWorldScale.z / pLossy.z : targetWorldScale.z);

            var paperGo = Object.Instantiate(templatePaper.gameObject, propGo.transform, false);
            paperGo.name = "paper";
            paperGo.layer = 10; // Visible in world & outer rooms (matches vanilla Reservoir MEMO BLUE5 - doc/paper)
            paperGo.transform.localPosition = new Vector3(-0.1286f, -0.0037f, -0.1723f);
            paperGo.transform.localRotation = Quaternion.identity;
            paperGo.transform.localScale = new Vector3(9.0495f, 10.0003f, 6.1135f);
            paperGo.SetActive(true);

            var mr = paperGo.GetComponent<MeshRenderer>();
            if (mr != null)
            {
                mr.enabled = true;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = true;
            }

            var box = propGo.AddComponent<BoxCollider>();
            box.isTrigger = true;
            box.center = new Vector3(-0.1380f, 0.0516f, -0.1219f);
            box.size = new Vector3(2.0081f, 0.45f, 1.9064f); // ~25.5 x 3.5 x 16.8 cm crisp blue note collider

            propGo.SetActive(true);
            RegisterWorldProp(propGo);
            return propGo;
        }

        /// <summary>
        /// Registers any custom 3D world prop (whose `name` matches a document under `DOCUMENTS/` and
        /// carries a Layer 10 collider) with the shared <see cref="BluePrinceFramework.Interaction.WorldInteractionService"/>.
        /// </summary>
        public static void RegisterWorldProp(GameObject propGo)
        {
            if (propGo == null) return;
            for (int i = 0; i < _registeredWorldProps.Count; i++)
            {
                if (_registeredWorldProps[i] == propGo)
                    return;
            }
            _registeredWorldProps.Add(propGo);

            // Register every collider on this world document prop onto the unified single-raycast service
            var cols = propGo.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++)
            {
                var col = cols[i];
                if (col == null) continue;
                var targetGo = propGo;
                BluePrinceFramework.Interaction.WorldInteractionService.Instance.Register(
                    new BluePrinceFramework.Interaction.DelegateWorldInteractable(
                        col,
                        maxDistance: 3.3f,
                        onClick: () => OpenDocument(targetGo),
                        canInteract: () => targetGo != null && targetGo.activeInHierarchy && !IsDocumentOpen(),
                        hoverCursorIndex: BluePrinceFramework.UI.CursorArbitrator.CursorInspectEye,
                        allowKeyE: true,
                        priority: 2,
                        occlusionTolerance: 0.12f,
                        ignoreEnclosingSolid: true));
            }
        }

        /// <summary>
        /// Applies a subtle linen-paper tint to a cloned physical table letter prop (e.g. pale blueprint-blue
        /// for the Outer Room Blue Memo) using its Bequest `_ColorTex` channel without touching shared materials.
        /// </summary>
        public static void TintTableLetterProp(GameObject propGo, Color paperTint)
        {
            if (propGo == null) return;
            var paperTf = propGo.transform.Find("PAPER");
            if (paperTf != null)
                ApplyPaperTint(paperTf.gameObject, paperTint);
        }

        /// <summary>
        /// Opens any registered native 3D document by name using a dedicated hidden anchor GameObject
        /// (for stationary props like drawers, altars, bookshelves, or Blueprint Menu entries).
        /// Automatically closes the Blueprint Tab Menu cleanly first if open so FPS freeze & cursor never race!
        /// </summary>
        public static bool OpenVirtualDocument(string uniqueDocName, bool closeBlueprintMenuFirst = true)
        {
            if (string.IsNullOrEmpty(uniqueDocName) || IsDocumentOpen())
                return false;

            if (closeBlueprintMenuFirst && NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen())
            {
                var menuGo = GameObject.Find("/UI OVERLAY CAM/MENU");
                var menuFsm = menuGo != null ? menuGo.GetComponent<PlayMakerFSM>() : null;
                if (menuFsm != null)
                {
                    menuFsm.SendEvent("press b");
                    _pendingVirtualDocName = uniqueDocName;
                    _pendingVirtualDocAt = Time.unscaledTime + 0.16f;
                    return true;
                }
            }

            return OpenVirtualDocumentImmediate(uniqueDocName);
        }

        private static bool OpenVirtualDocumentImmediate(string uniqueDocName)
        {
            if (string.IsNullOrEmpty(uniqueDocName) || IsDocumentOpen())
                return false;

            var uiDocsGo = GetUiDocumentsGo();
            var docsRoot = uiDocsGo != null ? uiDocsGo.transform.Find("DOCUMENTS") : null;
            if (docsRoot == null || docsRoot.Find(uniqueDocName) == null)
                return false;

            if (!_virtualAnchors.TryGetValue(uniqueDocName, out var anchor) || anchor == null)
            {
                if (_virtualAnchorRoot == null)
                {
                    _virtualAnchorRoot = new GameObject("CotR_NativeDocAnchors");
                    _virtualAnchorRoot.transform.position = new Vector3(0f, -500f, 0f);
                }
                anchor = new GameObject(uniqueDocName);
                anchor.transform.SetParent(_virtualAnchorRoot.transform, false);
                anchor.SetActive(true);
                _virtualAnchors[uniqueDocName] = anchor;
            }

            return OpenDocument(anchor);
        }

        /// <summary>
        /// O(1) check whether Blue Prince's native `/UI OVERLAY CAM/UI Documents` viewer currently has a document open.
        /// </summary>
        public static bool IsDocumentOpen()
        {
            var uiDocsFsm = GetUiDocumentsFsm();
            var curDoc = uiDocsFsm?.FsmVariables?.GetFsmGameObject("Current Document")?.Value;
            return curDoc != null && curDoc.activeInHierarchy;
        }

        /// <summary>
        /// Opens any registered native 3D document using Blue Prince's exact 3-line vanilla handoff.
        /// </summary>
        public static bool OpenDocument(GameObject worldPropGo)
        {
            if (worldPropGo == null) return false;
            var uiDocsFsm = GetUiDocumentsFsm();
            if (uiDocsFsm == null) return false;

            var clickedVar = uiDocsFsm.FsmVariables.GetFsmGameObject("Clicked Document");
            if (clickedVar == null) return false;

            if (!string.IsNullOrEmpty(worldPropGo.name) &&
                _embeddedFloorplans.TryGetValue(worldPropGo.name, out var binding))
            {
                PrepareEmbeddedFloorplanForOpen(binding);
            }

            worldPropGo.SetActive(false); // Leaves table while reading; UI Documents Reset reactivates on close!
            clickedVar.Value = worldPropGo;
            uiDocsFsm.SendEvent("Ui Doc");
            ExpansionCore.DebugInfo($"[NativeDocs] Opened native 3D document '{worldPropGo.name}'.");
            bool suppressCallbacks = false;
#if DEBUG
            suppressCallbacks = DebugSuppressOnOpenedCallbacks;
#endif
            if (!suppressCallbacks && !string.IsNullOrEmpty(worldPropGo.name) && _onOpenedCallbacks.TryGetValue(worldPropGo.name, out var cb))
            {
                try { cb?.Invoke(); }
                catch (Exception ex) { ExpansionCore.Log.Warning($"[NativeDocs] onOpened callback failed: {ex.Message}"); }
            }
            return true;
        }

        private static GameObject GetUiDocumentsGo()
        {
            if (_cachedUiDocsGo == null)
                _cachedUiDocsGo = GameObject.Find(UiDocumentsPath);
            return _cachedUiDocsGo;
        }

        private static PlayMakerFSM GetUiDocumentsFsm()
        {
            if (_cachedUiDocsFsm == null)
            {
                var go = GetUiDocumentsGo();
                if (go != null)
                    _cachedUiDocsFsm = go.GetComponent<PlayMakerFSM>();
            }
            return _cachedUiDocsFsm;
        }

        private static void SpawnUnderSheet(GameObject basePaperGo, Transform pageParent, string name, float xOff, float yOff, float zOff, float yawDeg)
        {
            var underGo = Object.Instantiate(basePaperGo, pageParent, false);
            underGo.name = name;
            underGo.layer = 28;
            underGo.transform.localPosition = new Vector3(xOff, yOff, zOff);
            underGo.transform.localRotation = Quaternion.Euler(0f, yawDeg, 0f);
            DisableDocumentProbes(underGo, isUnderSheet: true);
        }

        private static void DisableDocumentProbes(GameObject paperGo, bool isUnderSheet)
        {
            if (paperGo == null) return;
            var mr = paperGo.GetComponent<MeshRenderer>();
            if (mr == null) return;
            // Estate Light Probes at Y=-1000 split across X=0 and caused the front page to tint dark gray
            // while background fanned sheets sampled a bright probe cell! Keep document paper lit cleanly
            // solely by Document Light (1).
            mr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            mr.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
            if (isUnderSheet)
            {
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
            }
        }

        private static GameObject SanitizeEnvelopePage(
            GameObject envGo,
            string coverText,
            bool hideStamp,
            Color? paperTint = null,
            Color? inkColor = null,
            TMP_FontAsset customFont = null,
            Material customFontMat = null)
        {
            if (envGo == null) return null;
            envGo.SetActive(false);

            // CRITICAL: strip Stamp Collection Check (and any vanilla FSMs) so Herbert's "B33" stamp bool is never touched!
            var fsms = envGo.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++)
            {
                if (fsms[i] != null)
                    Object.DestroyImmediate(fsms[i]);
            }
            DestroyChildImmediate(envGo.transform, "Stamp Collection Check");

            if (hideStamp)
            {
                for (int i = 0; i < envGo.transform.childCount; i++)
                {
                    var ch = envGo.transform.GetChild(i);
                    if (ch != null && ch.name != null && ch.name.IndexOf("Stamp", StringComparison.OrdinalIgnoreCase) >= 0)
                        ch.gameObject.SetActive(false);
                }
            }

            // Disable light probes on BOTH L29 PAPER and L30 PAPER (1) so the envelope renders evenly under Document Light (1)
            var renderers = envGo.GetComponentsInChildren<MeshRenderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var mr = renderers[i];
                if (mr == null) continue;
                if (mr.gameObject.name.IndexOf("PAPER", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    DisableDocumentProbes(mr.gameObject, isUnderSheet: false);
                    if (paperTint.HasValue)
                        ApplyPaperTint(mr.gameObject, paperTint.Value);
                }
            }

            // Update BOTH L29 (normal) and L30 (magnified) cover TextMeshPro inscriptions cleanly
            var tmps = envGo.GetComponentsInChildren<TextMeshPro>(true);
            for (int i = 0; i < tmps.Length; i++)
            {
                var tmp = tmps[i];
                if (tmp == null) continue;
                if (customFont != null && customFontMat != null)
                {
                    tmp.font = customFont;
                    tmp.fontSharedMaterial = customFontMat;
                }
                if (inkColor.HasValue)
                    tmp.color = inkColor.Value;
                tmp.text = SanitizeGlyphsForFont(coverText, tmp.font);
            }

            return envGo;
        }

        private static int ColorToRgbKey(Color tint)
        {
            return ((int)(Mathf.Clamp01(tint.r) * 255f) << 16) |
                   ((int)(Mathf.Clamp01(tint.g) * 255f) << 8) |
                   (int)(Mathf.Clamp01(tint.b) * 255f);
        }

        private static void ApplyPaperTint(GameObject paperGo, Color tint)
        {
            if (paperGo == null) return;
            try
            {
                var mr = paperGo.GetComponent<MeshRenderer>();
                if (mr == null || mr.sharedMaterial == null) return;

                int key = ColorToRgbKey(tint);
                var mat = new Material(mr.sharedMaterial)
                {
                    name = $"CotR_PaperTint_{key:X6}",
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                var tex = GetOrCreatePaperTintTexture(tint, key);
                if (mat.HasProperty("_ColorTex"))
                    mat.SetTexture("_ColorTex", tex);
                else if (mat.HasProperty("_MainTex"))
                    mat.SetTexture("_MainTex", tex);
                else if (mat.HasProperty("_BaseColor"))
                    mat.SetColor("_BaseColor", tint);
                else if (mat.HasProperty("_Color"))
                    mat.SetColor("_Color", tint);

                mr.sharedMaterial = mat;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[NativeDocs] ApplyPaperTint skipped: {ex.Message}");
            }
        }

        private static Texture2D GetOrCreatePaperTintTexture(Color tint, int key)
        {
            if (_paperTintTextures.TryGetValue(key, out var cached) && cached != null)
                return cached;

            // Subtle 64x64 woven stationery grain texture so tinted sheets feel tactile under Document Light (1)
            const int size = 64;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = $"CotR_PaperTex_{key:X6}",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            var pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                float wy = Mathf.Sin(y * 0.72f) * 0.012f;
                for (int x = 0; x < size; x++)
                {
                    float wx = Mathf.Sin(x * 0.65f + y * 0.23f) * 0.014f;
                    float h = (((x * 73 + y * 139 + (key & 255)) & 31) / 31f - 0.5f) * 0.028f;
                    float delta = wx + wy + h;
                    pixels[y * size + x] = new Color(
                        Mathf.Clamp01(tint.r + delta),
                        Mathf.Clamp01(tint.g + delta),
                        Mathf.Clamp01(tint.b + delta),
                        1f);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply();
            _paperTintTextures[key] = tex;
            return tex;
        }

        private static string[] ResolveFontNeedles(string hint)
        {
            string key = hint.Trim().ToLowerInvariant();
            switch (key)
            {
                // Canonical character handwriting presets (see CornersOfTheRealm/docs/character-fonts-kb.md)
                case "herbert":
                case "sinclair":
                    return new[] { "Formosa - herbert", "Formosa" };
                case "auravei":
                    return new[] { "HandGem SDF - GENERIC fancy", "HandGem" };
                case "mary":
                case "marion":
                    return new[] { "HandROTE SDF - marion", "HandROTE" };
                case "clara":
                    // Hand Script tiny is the identical Margo Script typeface (512x512 atlas) with full 96 ASCII glyphs (', ", :, ;)
                    return new[] { "Hand Script tiny", "Hand Script SDF - clara", "Hand Script" };
                case "babbage":
                case "anne":
                    return new[] { "HandSLANT SDF - babbage", "HandSLANT" };
                case "denny":
                case "revane":
                    return new[] { "HandSloppy SDF - Denny", "HandSloppy" };
                case "caleb":
                case "paul_withers":
                case "philip":
                    return new[] { "HandFLARE SDF - Caleb", "HandFLARE" };
                case "daniel":
                    return new[] { "HandAssistant SDF - DANIEL", "HandAssistant" };
                case "simon":
                case "worth_laude":
                    return new[] { "Handdraft SDF -  Simon P", "Handdraft" };
                case "nogula":
                    return new[] { "HandAVG SDF - nogula", "HandAVG" };
                case "kimberly":
                    return new[] { "Hand_Soft SDF - Kimberly", "Hand_Soft" };
                case "bridgette":
                case "lowry":
                    return new[] { "HandCURSE SDF - bridgette", "HandCURSE" };
                case "peterson":
                case "hartley":
                    return new[] { "HandSigning SDF - Mrs", "HandSigning" };
                case "margle":
                case "generic_hand":
                    return new[] { "HandCAVE SDF - GENERIC", "HandCAVE" };
                case "child_herbie":
                    return new[] { "Grandpa-child- Herbie", "Grandpa-child" };
                case "child_nonna":
                    return new[] { "Nonna-child-SDF", "Nonna-child" };

                // Medium / role presets
                case "typewriter_sinclair":
                    return new[] { "TypeMessy - sinclair", "TypeMessy" };
                case "typewriter_neat":
                    return new[] { "TypeNeat SDF", "TypeNeat", "TypeMessy - sinclair" };
                case "typewriter":
                case "typewriter_estate":
                    return new[] { "LD-remington SDF", "LD-remington", "TypeNeat SDF", "TypeMessy" };
                case "book":
                case "printed":
                case "randolph":
                    return new[] { "1820modern SDF", "1820modern", "TypeNeat SDF", "LD-remington" };
                case "architect":
                    return new[] { "DarchitechtFALLBACK", "TypeNeat SDF", "LD-remington" };
                case "handwritten":
                    // Generic fallback when no character is specified (avoid stealing Mary's signature HandROTE)
                    return new[] { "HandCAVE SDF - GENERIC", "HandAVG SDF - nogula", "Formosa - herbert", "HandROTE SDF - marion" };
                default:
                    return new[] { hint };
            }
        }

        private static bool TryFindNativeDocumentFont(Transform docsRoot, string hint, out TMP_FontAsset font, out Material mat)
        {
            font = null;
            mat = null;
            if (docsRoot == null || string.IsNullOrWhiteSpace(hint)) return false;

            int rootId = docsRoot.GetInstanceID();
            if (_fontCacheDocsRootId != rootId)
            {
                _fontCache.Clear();
                _fontCacheDocsRootId = rootId;
            }

            if (_fontCache.TryGetValue(hint, out var cached) && cached.Font != null && cached.Mat != null)
            {
                font = cached.Font;
                mat = cached.Mat;
                return true;
            }

            string[] needles = ResolveFontNeedles(hint);
            var allTmps = docsRoot.GetComponentsInChildren<TextMeshPro>(true);
            for (int n = 0; n < needles.Length; n++)
            {
                string needle = needles[n];
                // Pass 1: Match TMP_FontAsset.name first (handles mismatched material names like Hand_Soft -> HandFUN, HandAssistant -> HandGeneric)
                for (int i = 0; i < allTmps.Length; i++)
                {
                    var t = allTmps[i];
                    if (t == null || t.font == null || t.fontSharedMaterial == null) continue;
                    string fn = t.font.name ?? "";
                    if (fn.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    if (HasMixedCaseGlyphs(t.font))
                    {
                        font = t.font;
                        mat = t.fontSharedMaterial;
                        _fontCache[hint] = (font, mat);
                        ExpansionCore.DebugInfo($"[NativeDocs] Cloned native document font '{fn}' (mat='{mat.name}') for hint '{hint}'.");
                        return true;
                    }
                }
                // Pass 2: Fallback match on fontSharedMaterial.name for raw material hints
                for (int i = 0; i < allTmps.Length; i++)
                {
                    var t = allTmps[i];
                    if (t == null || t.font == null || t.fontSharedMaterial == null) continue;
                    string mn = t.fontSharedMaterial.name ?? "";
                    if (mn.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    if (HasMixedCaseGlyphs(t.font))
                    {
                        font = t.font;
                        mat = t.fontSharedMaterial;
                        _fontCache[hint] = (font, mat);
                        ExpansionCore.DebugInfo($"[NativeDocs] Cloned native document font '{t.font.name}' (mat='{mn}') for hint '{hint}'.");
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool HasMixedCaseGlyphs(TMP_FontAsset font)
        {
            if (font == null) return false;
            try
            {
                return font.HasCharacter('a', false, false) &&
                       font.HasCharacter('e', false, false) &&
                       font.HasCharacter('A', false, false) &&
                       font.HasCharacter('\'', false, false);
            }
            catch
            {
                return false;
            }
        }

        private static string SanitizeGlyphsForFont(string text, TMP_FontAsset font)
        {
            if (string.IsNullOrEmpty(text) || font == null) return text ?? "";
            try
            {
                if (text.IndexOf('\u2014') >= 0 && !font.HasCharacter('\u2014', false, false))
                    text = text.Replace("\u2014", " - ");
                if (text.IndexOf('\u2013') >= 0 && !font.HasCharacter('\u2013', false, false))
                    text = text.Replace("\u2013", "-");
                if (text.IndexOf('\u2019') >= 0 && !font.HasCharacter('\u2019', false, false))
                    text = text.Replace('\u2019', '\'');
                if (text.IndexOf('\u2018') >= 0 && !font.HasCharacter('\u2018', false, false))
                    text = text.Replace('\u2018', '\'');
                if (text.IndexOf('\u201C') >= 0 && !font.HasCharacter('\u201C', false, false))
                    text = text.Replace('\u201C', '"');
                if (text.IndexOf('\u201D') >= 0 && !font.HasCharacter('\u201D', false, false))
                    text = text.Replace('\u201D', '"');
                if (text.IndexOf('\u2022') >= 0 && !font.HasCharacter('\u2022', false, false))
                    text = text.Replace('\u2022', '-');
            }
            catch { }
            return text;
        }

        private static void DestroyChildImmediate(Transform parent, string childName)
        {
            var ch = parent.Find(childName);
            if (ch != null)
                Object.DestroyImmediate(ch.gameObject);
        }

        // --------------------------------------------------------------------
        // Embedded Page-3 Found Floorplan Helpers & Zero-Alloc C# Driver
        // --------------------------------------------------------------------

        private static void ClearAllTmpUnder(Transform root)
        {
            if (root == null) return;
            var tmps = root.GetComponentsInChildren<TextMeshPro>(true);
            for (int i = 0; i < tmps.Length; i++)
            {
                if (tmps[i] != null)
                    tmps[i].text = "";
            }
        }

        private static void SetChildActiveIfPresent(Transform parent, string childName, bool active)
        {
            var ch = parent != null ? parent.Find(childName) : null;
            if (ch != null)
                ch.gameObject.SetActive(active);
        }

        private static void ConfigureLetterBodyTmp(
            Transform textTf,
            string bodyText,
            TMP_FontAsset customFont,
            Material customFontMat,
            float fontSizeScale,
            Color? inkColor,
            float baseFontSize = 0f)
        {
            if (textTf == null) return;
            textTf.gameObject.SetActive(true);
            var tmp = textTf.GetComponent<TextMeshPro>();
            if (tmp == null) return;

            if (customFont != null && customFontMat != null)
            {
                tmp.font = customFont;
                tmp.fontSharedMaterial = customFontMat;
            }
            // baseFontSize > 0 => cloned body: restore the pristine template size first so the scale is applied exactly once
            if (baseFontSize > 0f)
                tmp.fontSize = baseFontSize;
            if (Math.Abs(fontSizeScale - 1.0f) > 0.01f)
                tmp.fontSize *= fontSizeScale;
            if (inkColor.HasValue)
                tmp.color = inkColor.Value;

            tmp.enableWordWrapping = true;
            tmp.text = SanitizeGlyphsForFont(bodyText ?? "", tmp.font);
            tmp.ForceMeshUpdate(true, true);
        }

        private static void EnsureRaycastableBoxCollider(Collider col)
        {
            var box = col != null ? col.TryCast<BoxCollider>() : null;
            if (box == null) return;
            var s = box.size;
            bool changed = false;
            if (Mathf.Abs(s.x) < 0.05f) { s.x = 0.25f; changed = true; }
            if (Mathf.Abs(s.y) < 0.05f) { s.y = 0.25f; changed = true; }
            if (Mathf.Abs(s.z) < 0.05f) { s.z = 0.25f; changed = true; }
            if (changed)
                box.size = s;
        }

        private static void AttachLayer30MagSecret(Transform pageTf, Transform bodyTextTf, string secretText, Color? inkColor)
        {
            if (pageTf == null || bodyTextTf == null || string.IsNullOrEmpty(secretText)) return;
            var secretGo = Object.Instantiate(bodyTextTf.gameObject, pageTf, false);
            secretGo.name = "SecretMagText_L30";
            secretGo.layer = 30; // Transparent -> culled by UI OVERLAY CAM, seen ONLY by Cosimo Mag!
            secretGo.transform.localPosition = bodyTextTf.localPosition + new Vector3(0f, 0.010f, 2.08f);
            var secTmp = secretGo.GetComponent<TextMeshPro>();
            if (secTmp != null)
            {
                secTmp.fontSize = Math.Max(1.65f, secTmp.fontSize * 0.56f);
                secTmp.color = inkColor.HasValue
                    ? new Color(inkColor.Value.r, inkColor.Value.g, inkColor.Value.b, 0.92f)
                    : new Color(0.10f, 0.16f, 0.34f, 0.92f);
                secTmp.text = SanitizeGlyphsForFont(secretText, secTmp.font);
                secTmp.ForceMeshUpdate(true, true);
            }
        }

        private static void ApplyFloorplanCardTexture(GameObject cardGo, Texture2D tex, string matName)
        {
            if (cardGo == null || tex == null) return;
            var mr = cardGo.GetComponent<MeshRenderer>();
            if (mr == null) return;
            var srcMat = mr.sharedMaterial;
            var mat = srcMat != null
                ? new Material(srcMat) { name = matName, hideFlags = HideFlags.DontUnloadUnusedAsset }
                : new Material(Shader.Find("Sprites/Diffuse") ?? Shader.Find("Unlit/Texture")) { name = matName, hideFlags = HideFlags.DontUnloadUnusedAsset };
            mat.mainTexture = tex;
            if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", tex);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);
            if (mat.HasProperty("_RendererColor")) mat.SetColor("_RendererColor", Color.white);
            mr.sharedMaterial = mat;
            mr.enabled = true;
            mr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            mr.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
        }

        private static void EnsureMenuChildrenEnabled(Transform root)
        {
            if (root == null) return;
            for (int i = 0; i < root.childCount; i++)
            {
                var ch = root.GetChild(i);
                if (ch == null) continue;
                ch.gameObject.SetActive(true);
                var mr = ch.GetComponent<MeshRenderer>();
                if (mr != null) mr.enabled = true;
                EnsureMenuChildrenEnabled(ch);
            }
        }

        private static string ReplaceCaseInsensitive(string src, string oldVal, string newVal)
        {
            int idx = src.IndexOf(oldVal, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return src;
            return src.Substring(0, idx) + newVal + src.Substring(idx + oldVal.Length);
        }

        private static void PrepareEmbeddedFloorplanForOpen(EmbeddedFloorplanBinding b)
        {
            if (b == null) return;
            bool unlocked = b.IsUnlocked != null && b.IsUnlocked();

            if (b.CardGo != null)
            {
                b.CardGo.SetActive(!unlocked);
                b.CardGo.transform.localScale = b.CardBaseScale;
            }
            if (b.Page2CardPeekGo != null)
                b.Page2CardPeekGo.SetActive(false);
            if (b.MenuGo != null)
                b.MenuGo.SetActive(false);
            if (b.FlipClickCol != null)
                b.FlipClickCol.enabled = true;
            if (b.ExitClickCol != null)
                b.ExitClickCol.enabled = true;

            ApplyEmbeddedMenuHoverVisuals(b, 0);
            _activeFloorplanBinding = b;
            _embeddedCardHovered = false;
            _embeddedMenuHoveredBtn = 0;
            _embeddedPageWasActive = false;
            _embeddedMenuOpenedFrame = -1;
            _embeddedPageEnteredFrame = -1;
        }

        private static Camera GetUiOverlayCamera()
        {
            if (_cachedUiOverlayCam != null) return _cachedUiOverlayCam;
            var uiDocsGo = GetUiDocumentsGo();
            if (uiDocsGo != null && uiDocsGo.transform.parent != null)
                _cachedUiOverlayCam = uiDocsGo.transform.parent.GetComponent<Camera>();
            return _cachedUiOverlayCam;
        }

        private static void UpdateEmbeddedFloorplanInteraction()
        {
            var b = _activeFloorplanBinding;
            if (b == null) return;

            if (b.DocGo == null || !b.DocGo.activeInHierarchy)
            {
                if (b.FlipClickCol != null) b.FlipClickCol.enabled = true;
                if (b.ExitClickCol != null) b.ExitClickCol.enabled = true;
                if (b.MenuGo != null) b.MenuGo.SetActive(false);
                if (b.CardGo != null) b.CardGo.transform.localScale = b.CardBaseScale;
                ApplyEmbeddedMenuHoverVisuals(b, 0);
                _activeFloorplanBinding = null;
                _embeddedCardHovered = false;
                _embeddedMenuHoveredBtn = 0;
                _embeddedPageWasActive = false;
                return;
            }

            if (b.PageGo == null || !b.PageGo.activeInHierarchy)
            {
                if (_embeddedPageWasActive)
                {
                    if (b.FlipClickCol != null) b.FlipClickCol.enabled = true;
                    if (b.ExitClickCol != null) b.ExitClickCol.enabled = true;
                    if (b.MenuGo != null) b.MenuGo.SetActive(false);
                    if (b.CardGo != null) b.CardGo.transform.localScale = b.CardBaseScale;
                    ApplyEmbeddedMenuHoverVisuals(b, 0);
                    _embeddedCardHovered = false;
                    _embeddedMenuHoveredBtn = 0;
                    _embeddedPageWasActive = false;
                }
                return;
            }

            if (!_embeddedPageWasActive)
            {
                _embeddedPageWasActive = true;
                _embeddedPageEnteredFrame = Time.frameCount;
                bool unlockedNow = b.IsUnlocked != null && b.IsUnlocked();
                if (b.CardGo != null)
                {
                    b.CardGo.SetActive(!unlockedNow);
                    b.CardGo.transform.localScale = b.CardBaseScale;
                }
                if (b.MenuGo != null) b.MenuGo.SetActive(false);
                if (b.FlipClickCol != null) b.FlipClickCol.enabled = true;
                if (b.ExitClickCol != null) b.ExitClickCol.enabled = true;
                return;
            }

            if (Time.frameCount == _embeddedPageEnteredFrame)
                return;

            var uiCam = GetUiOverlayCamera();
            if (uiCam == null) return;

            // Mode A: Embedded YES/NO Found Floorplan prompt is open on top of Page 3
            if (b.MenuGo != null && b.MenuGo.activeInHierarchy)
            {
                if (b.FlipClickCol != null && b.FlipClickCol.enabled) b.FlipClickCol.enabled = false;
                if (b.ExitClickCol != null && b.ExitClickCol.enabled) b.ExitClickCol.enabled = false;

                if (Time.frameCount == _embeddedMenuOpenedFrame)
                    return;

                if (ExpansionInputService.IsUiCancelDown())
                {
                    HandleEmbeddedFloorplanChoice(b, accept: false);
                    return;
                }

                Vector2Int nav = ExpansionInputService.GetNavigationPulse(includeKeyboardArrows: true);
                if (nav.x != 0 || nav.y != 0)
                {
                    int nextBtn = nav.x < 0 ? 1 : (nav.x > 0 ? 2 : (_embeddedMenuHoveredBtn == 1 ? 2 : 1));
                    if (nextBtn != _embeddedMenuHoveredBtn)
                    {
                        _embeddedMenuHoveredBtn = nextBtn;
                        ApplyEmbeddedMenuHoverVisuals(b, _embeddedMenuHoveredBtn);
                    }
                }
                else if (_embeddedMenuHoveredBtn == 0 && ExpansionInputService.IsControllerActive())
                {
                    _embeddedMenuHoveredBtn = 1;
                    ApplyEmbeddedMenuHoverVisuals(b, 1);
                }

                if (ExpansionInputService.IsUiConfirmOrKeyboardEnterDown())
                {
                    int chosen = _embeddedMenuHoveredBtn != 0 ? _embeddedMenuHoveredBtn : 1;
                    HandleEmbeddedFloorplanChoice(b, accept: chosen == 1);
                    return;
                }

                Ray ray = uiCam.ScreenPointToRay(Input.mousePosition);
                int hitBtn = 0;
                if (b.YesCol != null && b.YesCol.enabled && b.YesCol.Raycast(ray, out _, 30f))
                    hitBtn = 1;
                else if (b.NoCol != null && b.NoCol.enabled && b.NoCol.Raycast(ray, out _, 30f))
                    hitBtn = 2;

                if (ExpansionInputService.DidMouseMoveThisFrame() || hitBtn != 0)
                {
                    if (hitBtn != _embeddedMenuHoveredBtn && (hitBtn != 0 || !ExpansionInputService.IsControllerActive()))
                    {
                        _embeddedMenuHoveredBtn = hitBtn;
                        ApplyEmbeddedMenuHoverVisuals(b, hitBtn);
                        NativeBlueprintUi.SetGlobalCursorIndex(hitBtn != 0 ? BluePrinceFramework.UI.CursorArbitrator.CursorWorldHand : BluePrinceFramework.UI.CursorArbitrator.CursorMenuArrow);
                    }
                }

                if (hitBtn != 0 && Input.GetMouseButtonDown(0))
                    HandleEmbeddedFloorplanChoice(b, accept: hitBtn == 1);

                return;
            }

            // Mode B: Page 3 showing the unrolled Blueprint + clickable Found Floorplan card
            bool unlocked = b.IsUnlocked != null && b.IsUnlocked();
            if (unlocked || b.CardGo == null || !b.CardGo.activeInHierarchy || b.CardCol == null)
            {
                if (b.FlipClickCol != null && !b.FlipClickCol.enabled) b.FlipClickCol.enabled = true;
                return;
            }

            bool ctrlOnCard = ExpansionInputService.IsControllerActive();
            Ray cardRay = uiCam.ScreenPointToRay(Input.mousePosition);
            bool hoverCard = ctrlOnCard || b.CardCol.Raycast(cardRay, out _, 30f);

            if (hoverCard != _embeddedCardHovered)
            {
                _embeddedCardHovered = hoverCard;
                b.CardGo.transform.localScale = hoverCard ? b.CardBaseScale * 1.045f : b.CardBaseScale;
                if (b.FlipClickCol != null) b.FlipClickCol.enabled = !hoverCard;
                NativeBlueprintUi.SetGlobalCursorIndex(hoverCard ? 3 : 1);
            }

            if ((hoverCard && !ctrlOnCard && Input.GetMouseButtonDown(0)) || (ctrlOnCard && ExpansionInputService.IsUiConfirmDown()))
            {
                OpenEmbeddedFloorplanMenu(b);
            }
        }

        private static void OpenEmbeddedFloorplanMenu(EmbeddedFloorplanBinding b)
        {
            if (b == null || b.MenuGo == null) return;
            _embeddedCardHovered = false;
            _embeddedMenuHoveredBtn = ExpansionInputService.IsControllerActive() ? 1 : 0;
            _embeddedMenuOpenedFrame = Time.frameCount;
            ControllerFocusBlocker.SetBlocked("NativeDocs.EmbeddedFloorplanMenu", true);
            ExpansionInputService.ResetNavigationRepeat();
            if (b.CardGo != null) b.CardGo.transform.localScale = b.CardBaseScale;
            if (b.FlipClickCol != null) b.FlipClickCol.enabled = false;
            if (b.ExitClickCol != null) b.ExitClickCol.enabled = false;
            ApplyEmbeddedMenuHoverVisuals(b, _embeddedMenuHoveredBtn);
            b.MenuGo.SetActive(true);
            NativeBlueprintUi.SetGlobalCursorIndex(1);
            ExpansionAudioService.PlayOneShot2D("Paper (MAP) Unroll 1", 0.65f, 1.0f, MixerBus.Gameplay);
            ExpansionCore.DebugInfo($"[NativeDocs] Opened embedded Found Floorplan prompt inside '{b.DocName}'.");
        }

        private static void HandleEmbeddedFloorplanChoice(EmbeddedFloorplanBinding b, bool accept)
        {
            if (b == null) return;

            if (b.MenuGo != null) b.MenuGo.SetActive(false);
            ControllerFocusBlocker.SetBlocked("NativeDocs.EmbeddedFloorplanMenu", false);
            ApplyEmbeddedMenuHoverVisuals(b, 0);
            _embeddedCardHovered = false;
            _embeddedMenuHoveredBtn = 0;
            if (b.FlipClickCol != null) b.FlipClickCol.enabled = true;
            if (b.ExitClickCol != null) b.ExitClickCol.enabled = true;

            if (accept)
            {
                ExpansionAudioService.PlayOneShot2D("Special Event A", 0.56f, 1.02f, MixerBus.Gameplay);
                ExpansionAudioService.PlayOneShot2D("Paper (MAP) Unroll 1", 0.48f, 1.08f, MixerBus.Gameplay);
                if (b.CardGo != null) b.CardGo.SetActive(false);
                if (b.Page2CardPeekGo != null) b.Page2CardPeekGo.SetActive(false);
                try { b.OnAccept?.Invoke(); }
                catch (Exception ex) { ExpansionCore.Log.Error($"[NativeDocs] Embedded floorplan onAccept error: {ex}"); }
            }
            else
            {
                ExpansionAudioService.PlayOneShot2D("Paper (MAP) Unroll 1", 0.36f, 0.90f, MixerBus.Gameplay);
            }

            // Close document cleanly (matching vanilla Study Red Letter YES/NO sending "disable" to UI Documents)
            var uiDocsFsm = GetUiDocumentsFsm();
            if (uiDocsFsm != null)
                uiDocsFsm.SendEvent("disable");
        }

        private static void ApplyEmbeddedMenuHoverVisuals(EmbeddedFloorplanBinding b, int hovered)
        {
            if (b == null) return;
            Color hoverCol = new Color(0.56f, 0.80f, 1.0f, 1f);
            if (b.YesTmp != null) b.YesTmp.color = hovered == 1 ? hoverCol : b.YesBaseColor;
            if (b.NoTmp != null) b.NoTmp.color = hovered == 2 ? hoverCol : b.NoBaseColor;
            if (b.YesBtnTf != null) b.YesBtnTf.localScale = hovered == 1 ? b.YesBaseScale * 1.06f : b.YesBaseScale;
            if (b.NoBtnTf != null) b.NoBtnTf.localScale = hovered == 2 ? b.NoBaseScale * 1.06f : b.NoBaseScale;
        }

#if DEBUG
        public static string DebugClickActiveEmbeddedFloorplanCard()
        {
            var b = _activeFloorplanBinding;
            if (b == null || b.DocGo == null || !b.DocGo.activeInHierarchy) return "ERR: no active embedded floorplan doc";
            if (b.PageGo == null || !b.PageGo.activeInHierarchy) return "ERR: Page 3 not active";
            if (b.CardGo == null || !b.CardGo.activeInHierarchy) return "ERR: card inactive (already unlocked?)";
            OpenEmbeddedFloorplanMenu(b);
            return "OK: opened embedded Found Floorplan menu";
        }

        public static string DebugClickActiveEmbeddedFloorplanChoice(bool accept)
        {
            var b = _activeFloorplanBinding;
            if (b == null || b.MenuGo == null || !b.MenuGo.activeInHierarchy) return "ERR: embedded menu not active";
            HandleEmbeddedFloorplanChoice(b, accept);
            return accept ? "OK: accepted embedded Found Floorplan" : "OK: declined embedded Found Floorplan";
        }
#endif
    }
}
