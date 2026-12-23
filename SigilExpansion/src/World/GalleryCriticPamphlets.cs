using System;
using System.Collections.Generic;
#if DEBUG
using BluePrinceFramework.Debug;
#endif
using BluePrinceFramework.Hosting;
using BluePrinceRooms;
using Il2Cpp;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// Places progressive native 3D "Art Critic Pamphlets" (Exhibition Notes I-IV from
    /// The Reddington Herald) onto the benches of the vanilla Gallery room.
    ///
    /// One additional pamphlet appears each time the Gallery has been drafted on the current
    /// save slot (1..4, read directly from vanilla `/Global Persitent Manager` `RoomRecords["GALLERY"]`
    /// with a persisted `ExpansionSaveState.Current.GalleryDraftCount` fallback):
    ///   - Draft 1+: Pamphlet I   (teaches the Rebus genre & phonetic wordplay + 5-letter primer)
    ///   - Draft 2+: Pamphlet II  (reveals the 4-synonym theme + monochrome hidden-color/mirror trick for 6-letter)
    ///   - Draft 3+: Pamphlet III (breaks down the 4 convergent synonyms + watchers for 7-letter)
    ///   - Draft 4+: Pamphlet IV  (breaks down the room + repeating '-in' chime + numeral 8 for 8-letter,
    ///                             plus a 4-part cadence recap and Layer 30 Magnifying Glass initials)
    ///
    /// Uses `NativeDocumentHelper` so native page turning, paper SFX, FPS freeze,
    /// `EXITCLICK`/Esc dismissal, and `Cosimo Mag` Layer 30 magnifying-glass marginalia all work natively.
    /// Zero per-frame `OnUpdate` overhead: runs via `IRoomLifecycle` + `ISlowTickable` only while pending.
    /// </summary>
#if DEBUG
    public sealed class GalleryCriticPamphlets : IModModule, IDayLifecycle, IRoomLifecycle, ISlowTickable, IDebugCommandProvider
#else
    public sealed class GalleryCriticPamphlets : IModModule, IDayLifecycle, IRoomLifecycle, ISlowTickable
#endif
    {
        public string Id => "bp.expansion.gallery_critic_pamphlets";
        public string DisplayName => "Gallery Art Critic Pamphlets";
        public ModuleStage Stage => ModuleStage.GameplaySystems;
        public int OrderInStage => 68;
        public float IntervalSeconds => 0.45f;

#if DEBUG
        public string SectionName => "Gallery Pamphlets";
        public int SortOrder => 82;
#endif

        private const string DocPrefix = "CotR_Gallery_CriticPamphlet_";
        private static readonly Color PamphletPaperTint = new Color(0.95f, 0.92f, 0.85f, 1f);
        private static readonly Color PamphletInkColor = new Color(0.14f, 0.12f, 0.10f, 1f);

        private sealed class PamphletSpec
        {
            public int Number;
            public string DocName;
            public string CoverLabel;
            public Vector3 GalleryLocalPos;
            public Vector3 GalleryLocalEuler;
            public string[] Pages;
        }

        // Bench surface coordinates verified against sharedassets2 `/Gallery` prefab:
        //   Bench A (SW, facing Frame 6): X in [-3.26, -1.90], Z in [-2.39, -2.01], seat Y ~ 0.576
        //     (vanilla pickups occupy east end X = -2.29..-2.07; west half X = -3.15..-2.58 is clear!)
        //   Bench B (NW, facing Frame 7): X in [-2.48, -2.10], Z in [2.05, 3.41], seat Y ~ 0.576
        //     (vanilla pickups occupy south end Z = 2.20..2.31; north half Z = 2.62..3.32 is clear!)
        private static readonly PamphletSpec[] Specs =
        {
            new PamphletSpec
            {
                Number = 1,
                DocName = $"{DocPrefix}1 - doc",
                CoverLabel = "GALLERY NOTES\nI",
                GalleryLocalPos = new Vector3(-3.04f, 0.584f, -2.20f),
                GalleryLocalEuler = new Vector3(0f, 174f, 0f),
                Pages = new[]
                {
                    "THE REDDINGTON HERALD\n" +
                    "Exhibition Notes I: Manson's Quartet\n\n" +
                    "Visitors entering Baron Sinclair's private Gallery often mistake Christopher " +
                    "Manson's four monochrome canvases for solemn surrealism. They are nothing of " +
                    "the sort.\n\n" +
                    "Each untitled painting is a visual rebus: a playful picture-riddle whose true " +
                    "title is a single English word fitting the brass letter-slots beneath its frame.",

                    "To read Manson, abandon allegory and listen with your ears. Ask what the canvas " +
                    "literally shows, then say the pieces aloud. Words painted in ink may matter less " +
                    "for their spelling than for how a letter is drawn.\n\n" +
                    "Begin with the five-letter primer. Ignore the shackles and the pool at first; " +
                    "notice four letters painted impossibly thick, and a fifth drawn slender as a wire " +
                    "beside them. Name that lonely final letter plainly, and you have learned Manson's " +
                    "language."
                }
            },
            new PamphletSpec
            {
                Number = 2,
                DocName = $"{DocPrefix}2 - doc",
                CoverLabel = "GALLERY NOTES\nII",
                GalleryLocalPos = new Vector3(-2.68f, 0.584f, -2.20f),
                GalleryLocalEuler = new Vector3(0f, 187f, 0f),
                Pages = new[]
                {
                    "THE REDDINGTON HERALD\n" +
                    "Exhibition Notes II: A Hidden Hue\n\n" +
                    "Those who crack Manson's five-letter opener soon discover his second secret: " +
                    "all four titles belong to the same quiet family. They are four verbs for turning " +
                    "a matter over in the mind, climbing from five letters to eight.\n\n" +
                    "Knowing that kinship turns the six-letter study from a riddle into a prank.",

                    "Painted strictly in charcoal and ash, the six-letter canvas fills twin floating " +
                    "wagons with objects every child knows by one vivid color: an apple, a rose, a " +
                    "street hydrant, an octagonal roadside sign.\n\n" +
                    "Look closely at the lettering on the right-hand sign. Manson has flipped that " +
                    "second wagon as though seen in a looking-glass - reversing the very name of its " +
                    "shared color beneath the heavy iron letter resting on top of it."
                }
            },
            new PamphletSpec
            {
                Number = 3,
                DocName = $"{DocPrefix}3 - doc",
                CoverLabel = "GALLERY NOTES\nIII",
                GalleryLocalPos = new Vector3(-2.29f, 0.584f, 2.74f),
                GalleryLocalEuler = new Vector3(0f, 264f, 0f),
                Pages = new[]
                {
                    "THE REDDINGTON HERALD\n" +
                    "Exhibition Notes III: Four Witnesses\n\n" +
                    "In his seven-letter canvas, Manson trades mirrored tricks for a chorus of " +
                    "synonyms. Four clues crowded around the center all insist upon the exact same " +
                    "plain, four-letter word.\n\n" +
                    "First, read the twin words painted across the bold billboard behind: " +
                    "\"Actual\" and \"Objective.\"",

                    "Then inspect the two visual puns set in front of it: a bottle of wine bearing " +
                    "only the half-label \"GENU,\" and a curious white table whose three block " +
                    "letters spell \"VER\" across its top.\n\n" +
                    "Gather the single everyday four-letter word those four synonyms share - then " +
                    "look down at the sea of silent watchers covering the dark floor around the " +
                    "table, and speak both halves aloud together."
                }
            },
            new PamphletSpec
            {
                Number = 4,
                DocName = $"{DocPrefix}4 - doc",
                CoverLabel = "GALLERY NOTES\nIV",
                GalleryLocalPos = new Vector3(-2.29f, 0.584f, 3.10f),
                GalleryLocalEuler = new Vector3(0f, 276f, 0f),
                Pages = new[]
                {
                    "THE REDDINGTON HERALD\n" +
                    "Exhibition Notes IV: The Chamber of Eight\n\n" +
                    "Manson's eight-letter finale is both a glimpse of a hidden room in Mt. Holly " +
                    "and his sharpest phonetic pun. Step back and name the setting first: a " +
                    "checkered room, centered on a colossal figure atop twin pillars - sideways, " +
                    "infinity; upright, a single numeral.\n\n" +
                    "Now listen to everything crammed between its brick walls.",

                    "Bins for the deadly sins, pins bristling from the crest, a shark's fin on the " +
                    "wall, a pale skin upon the tiles - every detail shares the same small two-letter " +
                    "chime. Bind the room, that chime, and the upright numeral in one breath.\n\n" +
                    "Four synonyms, heard before spelled: (5) a thin final letter; (6) an initial on " +
                    "a mirrored hue; (7) truth among watchers; (8) a room, a chime, and a number."
                }
            }
        };

        private static GalleryCriticPamphlets _instance;

        private readonly List<Transform> _pendingGalleries = new List<Transform>(2);
        private readonly List<Transform> _knownGalleries = new List<Transform>(2);
        private readonly HashSet<IntPtr> _populatedGalleries = new HashSet<IntPtr>();
        private PlayMakerHashTableProxy _roomRecordsProxy;
        private bool _countedGalleryThisDay;
        private int _todayTierCount;
        private float _earliestSpawnAt;
#if DEBUG
        private int _debugOverrideCount; // 0 = auto, 1..4 = forced count for testing
#endif

        public void Initialize(IModContext ctx)
        {
            _instance = this;
#if DEBUG
            DebugTools.DebugInspectorRegistry.RegisterProvider(DebugTools.DebugInspectCategory.Documents, list =>
            {
                for (int i = 0; i < Specs.Length; i++)
                {
                    var spec = Specs[i];
                    var captured = spec;
                    list.Add(new DebugTools.DebugInspectEntry
                    {
                        Category = DebugTools.DebugInspectCategory.Documents,
                        ViewerKind = DebugTools.DebugViewerKind.Document,
                        Label = $"Gallery Critic Pamphlet {captured.Number}",
                        File = "GalleryCriticPamphlets.cs",
                        Method = $"Specs[{captured.Number - 1}]",
                        DedupeKey = captured.DocName,
                        Open = () => BuildPamphletDocument(captured) != null &&
                                     NativeDocumentHelper.OpenVirtualDocument(captured.DocName, closeBlueprintMenuFirst: false)
                    });
                }
            }, order: 200, providerKey: "GalleryCriticPamphlets");
#endif
        }

        public void OnDayStarted(int dayNumber)
        {
            ResetDayState();
        }

        public void OnSceneExited()
        {
            ResetDayState();
        }

        private void ResetDayState()
        {
            _pendingGalleries.Clear();
            _knownGalleries.Clear();
            _populatedGalleries.Clear();
            _roomRecordsProxy = null;
            _countedGalleryThisDay = false;
            _todayTierCount = 0;
            _earliestSpawnAt = 0f;
#if DEBUG
            _debugOverrideCount = 0;
#endif
        }

        public void OnRoomPlaced(Transform roomRoot, string roomName)
        {
            try
            {
                if (roomRoot == null || !IsVanillaGalleryName(roomName))
                    return;

                QueueGalleryForPopulation(roomRoot);
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[GalleryPamphlets] OnRoomPlaced error: {ex.Message}");
            }
        }

        public void OnCurrentRoomChanged(string roomName)
        {
            try
            {
                if (!IsVanillaGalleryName(roomName))
                    return;

                var gm = GridManager.Instance;
                var lr = gm != null ? gm.LastRoom : null;
                if (lr != null && IsVanillaGalleryName(lr.name))
                    QueueGalleryForPopulation(lr.transform);
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[GalleryPamphlets] OnCurrentRoomChanged error: {ex.Message}");
            }
        }

        public void OnSlowTick()
        {
            if (GridManager.Instance == null) return;
            if (_pendingGalleries.Count == 0) return;
            if (Time.unscaledTime < _earliestSpawnAt) return;

            try
            {
                for (int i = _pendingGalleries.Count - 1; i >= 0; i--)
                {
                    var root = _pendingGalleries[i];
                    if (root == null)
                    {
                        _pendingGalleries.RemoveAt(i);
                        continue;
                    }

                    if (TryPopulateGallery(root, forceRespawn: false))
                        _pendingGalleries.RemoveAt(i);
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[GalleryPamphlets] OnSlowTick error: {ex.Message}");
            }
        }

        private void QueueGalleryForPopulation(Transform galleryRoot)
        {
            if (galleryRoot == null) return;

            bool alreadyKnown = false;
            for (int i = 0; i < _knownGalleries.Count; i++)
            {
                if (_knownGalleries[i] == galleryRoot) { alreadyKnown = true; break; }
            }
            if (!alreadyKnown)
                _knownGalleries.Add(galleryRoot);

            if (_populatedGalleries.Contains(galleryRoot.Pointer)) return;

            for (int i = 0; i < _pendingGalleries.Count; i++)
            {
                if (_pendingGalleries[i] == galleryRoot)
                    return;
            }

            _pendingGalleries.Add(galleryRoot);
            // Brief delay so PLAN MANAGEMENT's HashTableSet("RoomRecords", "GALLERY") finishes incrementing
            // before we read the lifetime draft tally.
            _earliestSpawnAt = Time.unscaledTime + 0.40f;
        }

        private static GameObject BuildPamphletDocument(PamphletSpec spec) =>
            NativeDocumentHelper.CreateMultiPageLetter(
                spec.DocName,
                spec.Pages,
                magnifiedSecrets: null,
                magFov: 10.5f,
                includeLetterheadOnPage1: false,
                envelopeCoverText: null,
                hideEnvelopeStamp: true,
                preferredFontHint: "book",
                fontSizeScale: 0.90f,
                paperTint: PamphletPaperTint,
                inkColor: PamphletInkColor);

        private bool TryPopulateGallery(Transform galleryRoot, bool forceRespawn)
        {
            if (galleryRoot == null) return false;

            int pamphletCount = ResolvePamphletCountForToday();
            if (pamphletCount <= 0) pamphletCount = 1;
            if (pamphletCount > Specs.Length) pamphletCount = Specs.Length;

            Transform propParent = galleryRoot.Find("_CULLABLE") ?? galleryRoot;

            if (forceRespawn)
            {
                for (int i = 0; i < Specs.Length; i++)
                {
                    var old = propParent.Find(Specs[i].DocName);
                    if (old != null)
                    {
                        old.SetParent(null, false);
                        Object.Destroy(old.gameObject);
                    }
                }
            }

            int spawned = 0;
            for (int i = 0; i < pamphletCount; i++)
            {
                var spec = Specs[i];

                var uiDoc = BuildPamphletDocument(spec);

                if (uiDoc == null)
                    return false; // UI Documents not ready yet; retry on next slow tick

                var existingProp = propParent.Find(spec.DocName);
                if (existingProp != null)
                {
                    spawned++;
                    continue;
                }

                // Compute exact bench surface Y by raycasting downward from just above the bench seat
                // in world space (fallback to verified 0.578m bench seat height in Gallery local space).
                Vector3 localPos = ResolveBenchSurfaceLocalPos(galleryRoot, spec.GalleryLocalPos);

                var propGo = NativeDocumentHelper.SpawnTableLetterProp(
                    spec.DocName,
                    propParent,
                    localPos,
                    spec.GalleryLocalEuler,
                    coverLabel: spec.CoverLabel);

                if (propGo == null)
                    return false;

                ConfigurePamphletProp(propGo);
                spawned++;
            }

            _populatedGalleries.Add(galleryRoot.Pointer);
#if DEBUG
            ExpansionCore.DebugInfo(
                $"[GalleryPamphlets] Placed {spawned}/{Specs.Length} Art Critic Pamphlet(s) in Gallery '{galleryRoot.name}' " +
                $"(draftCount={ReadVanillaGalleryDraftCount()}, savedCount={ExpansionSaveState.Current.GalleryDraftCount}, override={_debugOverrideCount}).");
#else
            ExpansionCore.DebugInfo(
                $"[GalleryPamphlets] Placed {spawned}/{Specs.Length} Art Critic Pamphlet(s) in Gallery '{galleryRoot.name}' " +
                $"(draftCount={ReadVanillaGalleryDraftCount()}, savedCount={ExpansionSaveState.Current.GalleryDraftCount}).");
#endif
            return true;
        }

        private static readonly RaycastHit[] _surfaceProbeHits = new RaycastHit[16];

        private static Vector3 ResolveBenchSurfaceLocalPos(Transform galleryRoot, Vector3 fallbackLocalPos)
        {
            try
            {
                // Cast downward from y = 0.90m through the bench top (excluding triggers) so the pamphlet
                // rests flush on the wooden seat regardless of tiny room-tile Y offsets.
                Vector3 probeStartWorld = galleryRoot.TransformPoint(new Vector3(fallbackLocalPos.x, 0.90f, fallbackLocalPos.z));
                int hitCount = Physics.RaycastNonAlloc(probeStartWorld, Vector3.down, _surfaceProbeHits, 0.60f, ~0, QueryTriggerInteraction.Ignore);
                float bestY = float.MinValue;
                bool found = false;
                for (int i = 0; i < hitCount; i++)
                {
                    var h = _surfaceProbeHits[i];
                    if (h.collider == null) continue;
                    string cname = h.collider.gameObject != null ? h.collider.gameObject.name : "";
                    // Bench colliders in Gallery are tall 1.85m player-blocking cubes (top at Y~1.86);
                    // ignore those tall blockers and only accept actual seat-height surfaces (Y in [0.45, 0.68]).
                    Vector3 localHit = galleryRoot.InverseTransformPoint(h.point);
                    if (localHit.y >= 0.45f && localHit.y <= 0.68f &&
                        cname.IndexOf("Bench", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        if (localHit.y > bestY)
                        {
                            bestY = localHit.y;
                            found = true;
                        }
                    }
                }
                if (found)
                    return new Vector3(fallbackLocalPos.x, bestY + 0.004f, fallbackLocalPos.z);
            }
            catch { }

            return fallbackLocalPos;
        }

        private static void ConfigurePamphletProp(GameObject propGo)
        {
            if (propGo == null) return;

            // Match museum-programme footprint (~0.27m x 0.16m) so adjacent pamphlets sit cleanly side by side.
            propGo.transform.localScale = new Vector3(0.115f, 0.115f, 0.115f);

            // CRITICAL: Flatten cloned PAPER child (vanilla Entrance Letter has a 5.8 deg Z tilt and -0.048 Y offset
            // that causes half the sheet to sink into flat gallery benches!).
            var paperTf = propGo.transform.Find("PAPER");
            if (paperTf != null)
            {
                paperTf.localPosition = Vector3.zero;
                paperTf.localRotation = Quaternion.Euler(0f, 270f, 0f);
            }

            // Tint physical folded paper to warm gallery-ivory linen so it visually matches the opened pages.
            NativeDocumentHelper.TintTableLetterProp(propGo, PamphletPaperTint);

            // Hide postal stamp child cloned from Entrance Hall letter
            for (int i = 0; i < propGo.transform.childCount; i++)
            {
                var ch = propGo.transform.GetChild(i);
                if (ch != null && ch.name != null && ch.name.IndexOf("Stamp", StringComparison.OrdinalIgnoreCase) >= 0)
                    ch.gameObject.SetActive(false);
            }

            // Disable estate light probes so ivory paper renders cleanly under Gallery's overhead spots
            var renderers = propGo.GetComponentsInChildren<MeshRenderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var mr = renderers[i];
                if (mr != null)
                {
                    mr.lightProbeUsage = LightProbeUsage.Off;
                    mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                }
            }

            // Tighten BoxCollider to exact flat pamphlet footprint (~0.25m x 0.06m x 0.16m world)
            // so adjacent pamphlets on the same bench never steal hover focus from one another!
            var col = propGo.GetComponent<BoxCollider>();
            if (col == null)
                col = propGo.AddComponent<BoxCollider>();
            col.isTrigger = true;
            col.center = new Vector3(0f, 0.06f, 0f);
            col.size = new Vector3(2.25f, 0.55f, 1.45f);

            // Re-center cover label cleanly on top of the flattened PAPER surface (clearing vanilla
            // Entrance Letter's asymmetrical margins and (-1.834) Z offset that pushed text off-sheet!).
            var labelTf = propGo.transform.Find("Text");
            if (labelTf != null)
            {
                labelTf.localPosition = new Vector3(0f, 0.065f, 0f);
                labelTf.localRotation = Quaternion.Euler(90f, 0f, 0f);
                labelTf.localScale = Vector3.one;

                var rt = labelTf.GetComponent<RectTransform>();
                if (rt != null)
                {
                    rt.pivot = new Vector2(0.5f, 0.5f);
                    rt.sizeDelta = new Vector2(2.15f, 1.35f);
                }

                var tmp = labelTf.GetComponent<Il2CppTMPro.TextMeshPro>();
                if (tmp != null)
                {
                    tmp.margin = Vector4.zero;
                    tmp.alignment = Il2CppTMPro.TextAlignmentOptions.Center;
                    tmp.enableWordWrapping = true;
                    tmp.color = PamphletInkColor;
                    tmp.fontSize = 2.5f;
                }
            }
        }

        internal static void CaptureQuickSave(QuickSave.WorldAndRoomsQuickSaveData dst)
        {
            if (dst == null || _instance == null) return;
            dst.GalleryCountedToday = _instance._countedGalleryThisDay;
            dst.GalleryTodayTierCount = _instance._todayTierCount;
        }

        internal static void RestoreQuickSave(QuickSave.WorldAndRoomsQuickSaveData src)
        {
            if (src == null || _instance == null) return;
            _instance._countedGalleryThisDay = src.GalleryCountedToday;
            _instance._todayTierCount = src.GalleryTodayTierCount;
            _instance._pendingGalleries.Clear();
            _instance._knownGalleries.Clear();
            _instance._populatedGalleries.Clear();
        }

        private int ResolvePamphletCountForToday()
        {
#if DEBUG
            if (_debugOverrideCount > 0)
                return Mathf.Clamp(_debugOverrideCount, 1, Specs.Length);
#endif

            if (_countedGalleryThisDay && _todayTierCount > 0)
                return _todayTierCount;

            int vanillaCount = ReadVanillaGalleryDraftCount();
            int savedCount = ExpansionSaveState.Current.GalleryDraftCount;

            int effective;
            if (vanillaCount > savedCount)
            {
                // Vanilla RoomRecords already reflects this draft (and any prior drafts before installing the mod)
                effective = vanillaCount;
            }
            else
            {
                // Fallback if RoomRecords wasn't incremented (e.g. force-draft or non-standard placement)
                effective = savedCount + 1;
            }

            if (effective < 1) effective = 1;

            if (effective != savedCount)
            {
                ExpansionSaveState.Current.GalleryDraftCount = effective;
                ExpansionSaveState.Save();
            }

            _countedGalleryThisDay = true;
            _todayTierCount = Mathf.Clamp(effective, 1, Specs.Length);
            return _todayTierCount;
        }

        private int ReadVanillaGalleryDraftCount()
        {
            try
            {
                if (_roomRecordsProxy == null)
                {
                    var gpm = GameObject.Find("/Global Persitent Manager") ?? GameObject.Find("Global Persitent Manager");
                    if (gpm != null)
                    {
                        var proxies = gpm.GetComponents<PlayMakerHashTableProxy>();
                        for (int i = 0; i < proxies.Length; i++)
                        {
                            var p = proxies[i];
                            if (p != null && string.Equals(p.referenceName, "RoomRecords", StringComparison.OrdinalIgnoreCase))
                            {
                                _roomRecordsProxy = p;
                                break;
                            }
                        }
                    }
                }

                var ht = _roomRecordsProxy?.hashTable;
                if (ht == null) return 0;

                if (ht.ContainsKey("GALLERY"))
                {
                    var val = ht["GALLERY"];
                    if (val != null)
                    {
                        try { return val.Unbox<int>(); }
                        catch
                        {
                            if (int.TryParse(val.ToString(), out int parsed))
                                return parsed;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[GalleryPamphlets] ReadVanillaGalleryDraftCount note: {ex.Message}");
            }

            return 0;
        }

        private static bool IsVanillaGalleryName(string rawName)
        {
            if (string.IsNullOrWhiteSpace(rawName)) return false;
            string s = rawName.Trim();
            int cloneIdx = s.IndexOf("(Clone)", StringComparison.OrdinalIgnoreCase);
            if (cloneIdx >= 0) s = s.Substring(0, cloneIdx).Trim();
            // Strictly match vanilla "Gallery" — never "Torch Gallery"!
            return string.Equals(s, "Gallery", StringComparison.OrdinalIgnoreCase);
        }

#if DEBUG
        // --------------------------------------------------------------------
        // Developer Debug Commands & Static Debug Verification Helpers
        // --------------------------------------------------------------------

        public void RegisterCommands(IDebugCommandBuilder builder)
        {
            if (builder == null) return;
            builder.AddAction(
                "gallery_pamphlets_tier",
                "Set Gallery Pamphlets Tier (1..4)",
                arg => DebugSetPamphletTier(arg));
        }

        public static string DebugSetPamphletTier(string tierArg)
        {
            if (_instance == null) return "GalleryCriticPamphlets not initialized.";

            int tier = 4;
            if (!string.IsNullOrWhiteSpace(tierArg) && int.TryParse(tierArg.Trim(), out int parsed))
                tier = Mathf.Clamp(parsed, 1, Specs.Length);

            _instance._debugOverrideCount = tier;
            _instance._todayTierCount = tier;

            Transform galleryRoot = FindLiveGalleryRoot();
            if (galleryRoot == null)
                return $"Override set to {tier} pamphlet(s), but no drafted Gallery found in /ROOMS yet.";

            _instance._populatedGalleries.Remove(galleryRoot.Pointer);
            bool ok = _instance.TryPopulateGallery(galleryRoot, forceRespawn: true);
            return ok
                ? $"Spawned {tier} Art Critic Pamphlet(s) in '{galleryRoot.name}' at {galleryRoot.position}."
                : $"Failed spawning pamphlets in '{galleryRoot.name}'.";
        }

        public static string DebugOpenPamphlet(int number)
        {
            int idx = Mathf.Clamp(number, 1, Specs.Length) - 1;
            var spec = Specs[idx];
            Transform galleryRoot = FindLiveGalleryRoot();
            if (galleryRoot != null)
            {
                Transform propParent = galleryRoot.Find("_CULLABLE") ?? galleryRoot;
                var propTf = propParent.Find(spec.DocName);
                if (propTf != null && propTf.gameObject.activeInHierarchy)
                {
                    bool opened = NativeDocumentHelper.OpenDocument(propTf.gameObject);
                    return opened ? $"Opened world prop '{spec.DocName}'." : $"Failed opening '{spec.DocName}'.";
                }
            }
            bool vOpened = NativeDocumentHelper.OpenVirtualDocument(spec.DocName, closeBlueprintMenuFirst: false);
            return vOpened ? $"Opened virtual doc '{spec.DocName}'." : $"Document '{spec.DocName}' not found.";
        }
#endif

        private static Transform FindLiveGalleryRoot()
        {
            if (_instance != null)
            {
                for (int i = _instance._knownGalleries.Count - 1; i >= 0; i--)
                {
                    var k = _instance._knownGalleries[i];
                    if (k != null && k.gameObject.activeInHierarchy)
                        return k;
                }
            }

            var gm = GridManager.Instance;
            if (gm != null && gm.LastRoom != null && IsVanillaGalleryName(gm.LastRoom.name))
                return gm.LastRoom.transform;

            // Drafted vanilla rooms are instantiated under /__SYSTEM/Room Spawn Pools/
            var poolsRoot = GameObject.Find("/__SYSTEM/Room Spawn Pools");
            if (poolsRoot != null)
            {
                var pt = poolsRoot.transform;
                for (int i = 0; i < pt.childCount; i++)
                {
                    var ch = pt.GetChild(i);
                    if (ch != null && ch.gameObject.activeInHierarchy && IsVanillaGalleryName(ch.name))
                        return ch;
                }
            }

            var roomsRoot = GameObject.Find("/ROOMS");
            if (roomsRoot != null)
            {
                var t = roomsRoot.transform;
                for (int i = 0; i < t.childCount; i++)
                {
                    var ch = t.GetChild(i);
                    if (ch != null && IsVanillaGalleryName(ch.name))
                        return ch;
                }
            }

            return null;
        }
    }
}
