using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using BluePrinceExpansion.Quests;
using BluePrinceRooms;
using Il2Cpp;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Rendering;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    public sealed partial class BelvedereController : IExpansionModule
    {
        private void RegisterBelvedereInteractable(GameObject go)
        {
            if (go == null) return;
            if (!_interactables.Contains(go))
                _interactables.Add(go);
            var col = go.GetComponent<Collider>();
            if (col == null) return;
            string tag = go.name ?? "";
            Func<int> cursorProvider = tag == TagDigBed ? (Func<int>)GetShovelCursorIndex : null;
            int hoverCursor = (tag == TagMaryLetter || tag == TagBuriedSketch)
                ? BluePrinceFramework.UI.CursorArbitrator.CursorInspectEye
                : BluePrinceFramework.UI.CursorArbitrator.CursorWorldHand;
            BluePrinceFramework.Interaction.WorldInteractionService.Instance.Register(
                new BluePrinceFramework.Interaction.DelegateWorldInteractable(
                    col,
                    maxDistance: 4.4f,
                    onClick: () => HandleInteractableClick(tag),
                    canInteract: () => CanInteractTag(tag),
                    hoverCursorIndex: hoverCursor,
                    allowKeyE: true,
                    hoverCursorIndexProvider: cursorProvider));
        }

        private bool CanInteractTag(string tag)
        {
            if (_root == null) return false;
            if (tag == TagDigBed)
                return _currentWeather != BelvedereWeather.Snow &&
                       !ExpansionSaveState.Current.BelvedereDigClaimed &&
                       _digPhase == DigSequencePhase.Idle &&
                       HasAnyShovel();
            if (tag == TagBuriedSketch)
                return _currentWeather != BelvedereWeather.Snow &&
                       ExpansionSaveState.Current.BelvedereDigClaimed &&
                       _digPhase == DigSequencePhase.Idle &&
                       _buriedSketchDocAnchor != null &&
                       _buriedSketchDocAnchor.activeInHierarchy;
            if (tag == TagEastFissuredRock)
                return HasPowerHammer();
            if (tag == TagSEGateBar)
            {
                var cam = BluePrinceFramework.Scene.GameSceneCache.GetPlayerCamera();
                return cam != null && cam.transform.position.x < 59.95f;
            }
            if (tag == TagLever || tag == TagNorthDoorOut || tag == TagFireplaceDoor)
                return !(IsBelvedereUnlocked || _fireplaceTargetOpen || _fireplaceAnimActive || PermanentUnlockManager.IsSequenceRunning);
            return true;
        }

        private void HandleInteractableClick(string tag)
        {
            switch (tag)
            {
                case TagLever:
                    PullRoom46HearthLever();
                    break;

                case TagNorthDoorOut:
                    if (!IsBelvedereUnlocked && !_fireplaceTargetOpen)
                    {
                        Vector3 doorPos = _r46NorthDoorInteractGo != null
                            ? _r46NorthDoorInteractGo.transform.position
                            : (_r46DoorAudioSource != null ? _r46DoorAudioSource.transform.position : Vector3.zero);
                        ExpansionAudioService.PlayOneShot3D("DOOR-LOCK_GEN-HDF-09763", doorPos, 0.62f, 0.96f, maxDist: 14f, bus: MixerBus.Gameplay);
                        ExpansionAudioService.PlayOneShot3D("Wood_Door_Hit_I", doorPos, 0.42f, 0.92f, maxDist: 14f, bus: MixerBus.Gameplay);
                    }
                    break;

                case TagFireplaceDoor:
                    if (!IsBelvedereUnlocked && !_fireplaceTargetOpen)
                    {
                        Vector3 hearthPos = _r46DoorAudioSource != null
                            ? _r46DoorAudioSource.transform.position
                            : (_r46NorthDoorInteractGo != null ? _r46NorthDoorInteractGo.transform.position : Vector3.zero);
                        ExpansionAudioService.PlayOneShot3D("put_down_stone_I", hearthPos, 0.68f, 0.72f, maxDist: 14f, bus: MixerBus.Gameplay);
                    }
                    break;

                case TagMaryLetter:
                    OpenMaryWinterLetter();
                    break;

                case TagDigBed:
                    StartEastGardenDigSequence();
                    break;

                case TagBuriedSketch:
                    OpenBuriedSectionSketch();
                    break;

                case TagEastFissuredRock:
                    if (!ExpansionSaveState.Current.EastNorthRockSmashed && HasPowerHammer())
                    {
                        Vector3 rockPos = _eastRockBlockerColGo != null
                            ? _eastRockBlockerColGo.transform.position
                            : (_root != null ? _root.transform.position : Vector3.zero);
                        ExpansionAudioService.PlayOneShot3D("Wall Brick Longer II", rockPos, 0.78f, 0.92f, maxDist: 22f, bus: MixerBus.Gameplay);
                        ExpansionAudioService.PlayOneShot3D("stone slide I", rockPos, 0.65f, 1.0f, maxDist: 22f, bus: MixerBus.BackgroundFx);
                        SetEastNorthRockSmashed(true, persistSave: true);
                    }
                    break;

                case TagSEGateBar:
                    if (!ExpansionSaveState.Current.NorthEastGateUnlocked)
                    {
                        SetNorthEastGateUnlocked(true, persistSave: true);
                    }
                    break;
            }
        }

        private void PullRoom46HearthLever()
        {
            if (PermanentUnlockManager.IsSequenceRunning || IsBelvedereUnlocked || _fireplaceTargetOpen || _fireplaceAnimActive)
                return;

            // Immediately disable lever & secret door click targets so neither can be interacted with again!
            if (_r46LeverInteractGo != null)
                _r46LeverInteractGo.SetActive(false);
            if (_r46NorthDoorInteractGo != null)
                _r46NorthDoorInteractGo.SetActive(false);

            // Pull the cloned vanilla Antechamber Wall Lever cleanly into its permanent DOWN position
            SyncVanillaLeverPose(down: true, animate: true);

            if (_foyerCoachLight != null)
                _foyerCoachLight.intensity = 0.68f;

            // Immediately swing open both exterior oak doors AND rotate Room 46's fireplace open,
            // then run the canonical Blue Prince Permanent Unlock sequence (world anim -> fade to black ->
            // 5s THE Belvedere overlay + Flames of Blue 3 -> fade back in).
            // NOTE: PermanentUnlockManager.TriggerUnlock persists Room46BelvedereUnlocked via OnUnlockedPersisted
            // AFTER verifying this is a brand-new unlock — do NOT set it beforehand!
            SetFireplacePassageState(true, animate: true);

            PermanentUnlockManager.TriggerUnlock(
                BelvedereUnlockId,
                preFadeAnimDelay: FireplaceAnimDur + 0.30f,
                cameraLookTarget: new Vector3(35.0f, 1.35f, 108.9f));

            ExpansionCore.DebugInfo("[Belvedere] Room 46 rotating fireplace passage permanently unlatched — triggered THE Belvedere permanent unlock.");
        }

#if DEBUG
        /// <summary>
        /// Developer testing helper: replays the Belvedere permanent unlock sequence
        /// (including fireplace animation if currently closed) or resets its unlock state.
        /// </summary>
        public static void DebugTriggerBelvederePermanentUnlock(bool replayIfUnlocked = true)
        {
            if (_instance == null) return;
            if (replayIfUnlocked)
            {
                ExpansionSaveState.Current.Room46BelvedereUnlocked = false;
                PermanentUnlockManager.SetUnlockedForDebug(BelvedereUnlockId, false, saveNow: false);
                _instance.SetFireplacePassageState(false, animate: false);
                _instance.SyncVanillaLeverPose(down: false, animate: false);
                if (_instance._r46LeverInteractGo != null) _instance._r46LeverInteractGo.SetActive(true);
                if (_instance._r46NorthDoorInteractGo != null) _instance._r46NorthDoorInteractGo.SetActive(true);
            }
            _instance.PullRoom46HearthLever();
        }

        public static void DebugResetBelvederePermanentUnlock()
        {
            ExpansionSaveState.Current.Room46BelvedereUnlocked = false;
            PermanentUnlockManager.SetUnlockedForDebug(BelvedereUnlockId, false, saveNow: true);
            if (_instance != null)
            {
                _instance._antechamberDoorsUnlockedToday = false;
                _instance.SetFireplacePassageState(false, animate: false);
                _instance.SyncVanillaLeverPose(down: false, animate: false);
                if (_instance._r46LeverInteractGo != null) _instance._r46LeverInteractGo.SetActive(true);
                if (_instance._r46NorthDoorInteractGo != null) _instance._r46NorthDoorInteractGo.SetActive(true);
            }
            ExpansionCore.DebugInfo("[Belvedere] Reset Belvedere permanent unlock state.");
        }
#endif

        private void UnlockAllAntechamberDoorsOnRoom46Reached()
        {
            _antechamberDoorsUnlockedToday = true;

            try
            {
                EnsureRoom46ReferencesCached();
                if (_antechamberDoorsTf == null && _cachedRoomsRoot != null)
                    _antechamberDoorsTf = _cachedRoomsRoot.transform.Find("Antechamber/NON STATIC/Antechamber Sliding Doors");

                if (_antechamberDoorsTf == null)
                {
                    ExpansionCore.Log.Warning("[Belvedere] Could not locate /ROOMS/Antechamber/NON STATIC/Antechamber Sliding Doors.");
                    return;
                }

                // Ensure Antechamber root is active & rendered while its doors slide open
                EnsureRoom46LoadedAndForcedOn(forceActivateRoom46: true);

                var masterFsm = _antechamberDoorsTf.GetComponent<PlayMakerFSM>();
                string[] sliderNames = { "N_Wall_Slider", "E_Wall_Slider", "S_Wall_Slider", "O_Wall_Slider" };
                string[] boolNames = { "NORTH DOOR", "EAST DOOR", "SOUTH DOOR", "WEST DOOR" };

                int closedCount = 0;
                for (int i = 0; i < sliderNames.Length; i++)
                {
                    bool alreadyOpen = false;
                    var sliderTf = _antechamberDoorsTf.Find(sliderNames[i]);
                    var sliderFsm = sliderTf != null ? sliderTf.GetComponent<PlayMakerFSM>() : null;
                    if (sliderFsm != null)
                    {
                        string st = sliderFsm.ActiveStateName ?? "";
                        if (!st.StartsWith("Start", StringComparison.OrdinalIgnoreCase) &&
                            st.IndexOf("Shut", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            alreadyOpen = true;
                        }
                    }
                    else if (masterFsm != null && masterFsm.FsmVariables != null)
                    {
                        var bv = masterFsm.FsmVariables.FindFsmBool(boolNames[i]);
                        if (bv != null && bv.Value)
                            alreadyOpen = true;
                    }

                    if (!alreadyOpen)
                        closedCount++;
                }

                if (closedCount > 0 && masterFsm != null)
                {
                    // Ensure Antechamber's own shell & lights are active and hide Rank 9 / Room 46 exterior roofs
                    // immediately before the overhead camera cut (Y=8.4)
                    SetAntechamberUpperHiddenForBelvedere(false);
                    if (_rank9RoofGo != null && _rank9RoofGo.activeSelf)
                        _rank9RoofGo.SetActive(false);
                    if (_room46WingGo != null && _room46WingGo.activeSelf)
                        _room46WingGo.SetActive(false);

                    // Fire the native vanilla "activate" global transition on Antechamber Sliding Doors (`ALL 4 DOORS`),
                    // which plays the authentic lever-pull cutscene (Ante Chamber Camera + smooth DoTween slide-up + sound)
                    // for every closed Antechamber door (already-open sliders safely ignore "enable") and updates all flags!
                    masterFsm.SendEvent("activate");
                    ExpansionCore.DebugInfo($"[Belvedere] Room 46 reached with Belvedere permanent unlock — triggered vanilla ALL 4 DOORS opening animation ({closedCount} closed door(s)).");
                }
                else
                {
                    ExpansionCore.DebugInfo("[Belvedere] Room 46 reached with Belvedere permanent unlock — all 4 Antechamber doors are already open.");
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[Belvedere] UnlockAllAntechamberDoorsOnRoom46Reached error: {ex}");
            }
        }

        private static void EnableChildPath(Transform root, string relPath)
        {
            var t = root.Find(relPath);
            if (t != null && !t.gameObject.activeSelf)
                t.gameObject.SetActive(true);
        }

        private static Texture2D GetOrLoadEffigyChamberCardTexture()
        {
            if (_effigyChamberCardTex != null) return _effigyChamberCardTex;
            byte[] bytes = ReadEmbeddedResourceBytes(TexEffigyChamberCard);
            if (bytes == null || bytes.Length == 0)
            {
                ExpansionCore.Log.Warning($"[Belvedere] Missing embedded card texture '{TexEffigyChamberCard}'.");
                return null;
            }
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false)
            {
                name = "CotR_EffigyChamberCardTex",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            ImageConversion.LoadImage(tex, bytes, false);
            _effigyChamberCardTex = tex;
            return _effigyChamberCardTex;
        }

        private void OpenMaryWinterLetter()
        {
            if (!ExpansionSaveState.Current.BelvedereMaryLetterRead)
            {
                ExpansionSaveState.Current.BelvedereMaryLetterRead = true;
                ExpansionSaveState.Save();
            }

            // Cloned native RED LETTER STUDY - doc recolored Mt. Holly Blue:
            //  - Page 0: Blue 3D Red-Letter Envelope ("For Simon")
            //  - Page 1, 2 and 3: Mary's handwritten confession & regrets (deep navy ink)
            //  - Page 4: Unrolled Blueprint + clickable Effigy Chamber Found Floorplan card + embedded YES/NO prompt
            //  - World Prop Handoff: Lifts the physical Blue Envelope off the Gazebo table on open and restores it on close!
            if (_maryLetterDocAnchor != null)
            {
                var uiDoc = BuildMaryWinterLetterDocument();
                if (uiDoc != null && NativeDocumentHelper.OpenDocument(_maryLetterDocAnchor))
                    return;
            }
            ExpansionCore.Log.Warning("[Belvedere] Could not open native 3D Mary Blue Letter document.");
        }

        private static GameObject BuildMaryWinterLetterDocument()
        {
            string[] pages =
            {
                "There are a thousand things I wish I could have said to you. " +
                "I could curse you - and your reckless quest - for leaving me all alone. For venturing too deep into Grandmother's maze " +
                "and stumbling into Grandfather's instead. For finding that damned effigy and cutting our time together short.\n\n" +
                "I could curse you for making me who I am: a fool who tried to follow in her father's footsteps, and sadly succeeded.\n\n" +

                "Were it not for my gravest mistake, I'd like to think you would be proud of who I've become. I continued your journey, stole " +
                "Fenn Aries' crown, and sowed the seeds of their downfall. I walked through Grandmother's rough drafts, delved into Grandfather's " +
                "archaeological blunder, and found this Belvedere, untouched since Grandmother's passing.",

                "We both paid a heavy price for our obsession, yet we paid it willingly. I didn't think - didn't know - " +
                "that it would also doom the life growing within me. I named him after you. He shares your deep love for puzzles, yet " +
                "lacks your warmth and kindness.\n\nThe curse behaved differently on him than it did on us; it was obvious from early childhood that " +
                "it left his body and mind strong, but took its toll on his <i>soul</i>.\n\n" +

                "I tried. I <i>really</i> tried to atone and be a good mother nonetheless. I wrote books and nursery rhymes to teach him to talk; " +
                "I invented puzzles to teach him to read and count. I did all I could, until I couldn't bear it any longer - and then I left like a coward. I tell " +
                "myself it was to build something lasting for him and Daniel, but some days I worry I'm only doing it for myself.",

                "I spent years searching for a way to break the curse and save my son. " +
                "Every scholar and craftsman told me the same grim truth: the effigy cannot be destroyed by anything from this world. " +
                "Uncle Herbert even poured Synka's quiet fortunes into reaching beyond our skies, yet every last rocket has fallen in flames " +
                "before clearing the clouds.\n\nIf by some miracle someone finds this letter before the manor falls off the cliff, I've left behind " +
                "the plans to the cradle where the effigy was forged - and where it must be destroyed. I only hope they have better luck than I did in figuring out how.\n\n" +

                "As I write to you here, on the last day before my journey to rainy foreign lands, I hope you can find it in your heart " +
                "to forgive your daughter, as I have forgiven you.\n\nRest well, Father,\n" +
                "<align=\"right\">Your Marigold   </align>"
            };

            var cardTex = GetOrLoadEffigyChamberCardTexture();

            return NativeDocumentHelper.CreateColoredLetterWithFoundFloorplan(
                uniqueDocName: MaryLetterDocName,
                envelopeTint: MaryBlueEnvelopeColor,
                envelopeCoverText: "For Simon",
                pageBodies: pages,
                magnifiedSecrets: null,
                floorplanDisplayName: "Effigy Chamber",
                floorplanCardTex: cardTex,
                isFloorplanUnlocked: () => Orindia.OrindianCastleGrid.IsOrindianRoomUnlocked("effigy_chamber"),
                onFloorplanAccepted: () =>
                {
                    bool newly = Orindia.OrindianCastleGrid.UnlockOrindianRoom("effigy_chamber");
                    ExpansionCore.DebugInfo($"[Belvedere] Permanently added Found Floorplan 'effigy_chamber' to Orindian Castle Rank 3 pool (newlyUnlocked={newly}).");
                },
                preferredFontHint: "mary",
                fontSizeScale: 0.90f,
                inkColor: new Color(0.10f, 0.14f, 0.26f, 0.96f),
                magFov: 10.0f,
                isDelvingPool: true);
        }

#if DEBUG
        private static void RegisterBelvedereDebugDocuments()
        {
            DebugTools.DebugInspectorRegistry.RegisterDocument(
                "Mary's Blue Letter (Belvedere + Effigy Chamber Plan)",
                MaryLetterDocName,
                () => BuildMaryWinterLetterDocument() != null && NativeDocumentHelper.OpenVirtualDocument(MaryLetterDocName, closeBlueprintMenuFirst: false),
                order: 175,
                sourceFile: "BelvedereController.Interactions.cs",
                sourceMethod: "BuildMaryWinterLetterDocument");

            DebugTools.DebugInspectorRegistry.RegisterDocument(
                "Buried Section Sketch (Belvedere)",
                BuriedSketchDocName,
                TryOpenNativeBuriedSectionSketch,
                order: 176,
                sourceFile: "BelvedereController.Interactions.cs",
                sourceMethod: "TryOpenNativeBuriedSectionSketch");
        }
#endif

#if DEBUG
        public static string DebugOpenMaryLetter()
        {
            if (_instance == null) return "ERR: BelvedereController not initialized";
            _instance.OpenMaryWinterLetter();
            return $"OK: docOpen={NativeDocumentHelper.IsDocumentOpen()} effigyUnlocked={Orindia.OrindianCastleGrid.IsOrindianRoomUnlocked("effigy_chamber")}";
        }

        public static string DebugSetEffigyChamberUnlocked(bool unlocked)
        {
            var save = ExpansionSaveState.Current;
            if (save.UnlockedOrindianRooms == null)
                save.UnlockedOrindianRooms = new List<string>();
            if (unlocked)
            {
                Orindia.OrindianCastleGrid.UnlockOrindianRoom("effigy_chamber");
            }
            else
            {
                save.UnlockedOrindianRooms.Remove("effigy_chamber");
                ExpansionSaveState.Save();
            }
            return $"OK: effigyUnlocked={Orindia.OrindianCastleGrid.IsOrindianRoomUnlocked("effigy_chamber")}";
        }
#endif

        private static TMP_FontAsset _cachedScratchedFont;
        private static Texture2D _cachedSubmergedBlurTex;
        private static Material _cachedSubmergedBlurMat;

        private void BuildPondWaterTableInscription(Transform parent)
        {
            if (parent == null || _pondWaterTableInscriptionGo != null) return;

            var font = FindScratchedStoneFont();
            var root = new GameObject("CotR_Belvedere_PondStoneInscription");
            root.transform.SetParent(parent, false);
            // Slightly off-center & askew atop Reflecting_Basins_DryBed (Y=0.090) so it feels hastily
            // scratched into the stones by hand rather than laid out with a ruler.
            root.transform.localPosition = new Vector3(
                LocalPondInscriptionPos.x + 0.02f,
                LocalPondInscriptionPos.y,
                LocalPondInscriptionPos.z + 0.14f);
            root.transform.localRotation = Quaternion.Euler(90f, 266.5f, 0f);

            string[] rawLines =
            {
                "The West Spring is fed by",
                "the river flowing from",
                "the Manor's water table."
            };
            Vector3[] lineOffsets =
            {
                new Vector3(-0.08f,  0.23f, 0f),
                new Vector3( 0.05f, -0.01f, 0f),
                new Vector3(-0.03f, -0.25f, 0f)
            };
            float[] lineAngles = { -2.4f, 1.8f, -1.2f };

            for (int i = 0; i < rawLines.Length; i++)
            {
                var lineGo = new GameObject($"ScratchedLine_{i}");
                lineGo.transform.SetParent(root.transform, false);
                lineGo.transform.localPosition = lineOffsets[i];
                lineGo.transform.localRotation = Quaternion.Euler(0f, 0f, lineAngles[i]);

                string scratchedRichText = FormatHandScratchedText(rawLines[i], seed: 419 + i * 73);

                // Layer 1: Chalky scratched-limestone edge dust strictly behind the score (renderQueue 2999)
                CreateScratchedTextLayer(
                    lineGo.transform,
                    "ChalkDustEdge",
                    new Vector3(0.0045f, -0.0038f, 0.001f),
                    scratchedRichText,
                    font,
                    new Color(0.75f, 0.78f, 0.82f, 0.36f),
                    renderQueue: 2999,
                    faceDilate: -0.05f);

                // Layer 2: Thin rough dark score gouged into the stone (renderQueue 3000)
                CreateScratchedTextLayer(
                    lineGo.transform,
                    "ScratchedScore",
                    Vector3.zero,
                    scratchedRichText,
                    font,
                    new Color(0.05f, 0.07f, 0.09f, 0.86f),
                    renderQueue: 3000,
                    faceDilate: -0.09f);
            }

            root.SetActive(_currentWeather == BelvedereWeather.Drought);
            _pondWaterTableInscriptionGo = root;

            // Submerged non-drought hint: genuinely blurred, water-refracted smudge texture of the 3-line
            // scratch silhouette (with real word gaps & ascender cadence, but 100% unreadable through the water)
            // placed strictly beneath semi-translucent Mat_Water (renderQueue 2998 < 3010).
            var submergedQuad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            submergedQuad.name = "CotR_Belvedere_PondStoneSubmergedHint";
            submergedQuad.transform.SetParent(parent, false);
            submergedQuad.transform.localPosition = new Vector3(
                root.transform.localPosition.x,
                root.transform.localPosition.y - 0.001f,
                root.transform.localPosition.z - 0.14f);
            submergedQuad.transform.localRotation = root.transform.localRotation;
            submergedQuad.transform.localScale = new Vector3(1.92f, 0.82f, 1f);
            var subCol = submergedQuad.GetComponent<Collider>();
            if (subCol != null) Object.Destroy(subCol);

            var subMr = submergedQuad.GetComponent<MeshRenderer>();
            if (subMr != null)
            {
                subMr.sharedMaterial = GetOrBuildSubmergedScratchMaterial(rawLines);
                subMr.shadowCastingMode = ShadowCastingMode.Off;
                subMr.receiveShadows = false;
            }

            submergedQuad.SetActive(_currentWeather != BelvedereWeather.Drought);
            _pondWaterTableSubmergedHintGo = submergedQuad;

            ExpansionCore.DebugInfo("[Belvedere] Scratched water-table inscription + blurred submerged hint placed on West Reflecting Basin bed.");
        }

        private static Material GetOrBuildSubmergedScratchMaterial(string[] rawLines)
        {
            if (_cachedSubmergedBlurMat != null) return _cachedSubmergedBlurMat;

            if (_cachedSubmergedBlurTex == null)
                _cachedSubmergedBlurTex = BuildBlurredWaterScratchTexture(rawLines);

            var sh = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Transparent");
            if (sh == null) return null;

            _cachedSubmergedBlurMat = new Material(sh)
            {
                name = "CotR_PondStoneSubmergedBlurMat",
                mainTexture = _cachedSubmergedBlurTex,
                color = new Color(0.80f, 0.88f, 0.95f, 0.62f),
                renderQueue = 2998,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            return _cachedSubmergedBlurMat;
        }

        private static Texture2D BuildBlurredWaterScratchTexture(string[] rawLines)
        {
            const int w = 256;
            const int h = 96;
            var buf = new float[w * h];
            var tmp = new float[w * h];
            var rng = new System.Random(1918);

            // Paint rough scratch strokes matching the exact 3-line cadence, word gaps, ascenders & descenders
            float[] lineYs = { 71f, 47f, 23f };
            float[] lineStarts = { 16f, 24f, 19f };
            float[] lineTilts = { -0.042f, 0.030f, -0.020f };
            const float charStep = 8.4f;

            void Stamp(float fx, float fy, float val)
            {
                int ix = Mathf.RoundToInt(fx);
                int iy = Mathf.RoundToInt(fy);
                if (ix < 4 || ix >= w - 4 || iy < 4 || iy >= h - 4) return;
                int idx = iy * w + ix;
                if (val > buf[idx]) buf[idx] = val;
            }

            for (int li = 0; li < rawLines.Length && li < 3; li++)
            {
                string line = rawLines[li];
                float baseX = lineStarts[li];
                float baseY = lineYs[li];
                float tilt = lineTilts[li];

                for (int ci = 0; ci < line.Length; ci++)
                {
                    char ch = line[ci];
                    if (ch == ' ') continue;

                    float cx = baseX + ci * charStep + (float)(rng.NextDouble() * 1.4 - 0.7);
                    float cy = baseY + (cx - w * 0.5f) * tilt + (float)(rng.NextDouble() * 1.8 - 0.9);

                    bool isUpper = char.IsUpper(ch);
                    bool isAsc = isUpper || ch == 'b' || ch == 'd' || ch == 'f' || ch == 'h' || ch == 'k' || ch == 'l' || ch == 't';
                    bool isDesc = ch == 'g' || ch == 'p' || ch == 'q' || ch == 'y';
                    bool isPunct = ch == '.' || ch == '\'';

                    if (isPunct)
                    {
                        Stamp(cx, ch == '\'' ? cy + 5f : cy - 3f, 0.7f);
                        continue;
                    }

                    float top = isAsc ? 7.5f : 3.2f;
                    float bot = isDesc ? -6.5f : -2.6f;
                    float slant = 0.25f + (float)(rng.NextDouble() * 0.22);

                    // 2-3 organic hand-scratched strokes per letterform (never crisp readable glyphs)
                    for (float sy = bot; sy <= top; sy += 0.9f)
                    {
                        float sx = cx + sy * slant + (float)(rng.NextDouble() * 1.2 - 0.6);
                        Stamp(sx, cy + sy, 0.92f);
                        Stamp(sx + 1f, cy + sy, 0.68f);
                    }
                    float midOff = (float)(rng.NextDouble() * 2.2 - 1.1);
                    for (float sx = -2.4f; sx <= 2.4f; sx += 0.9f)
                    {
                        Stamp(cx + sx, cy + midOff + (float)(rng.NextDouble() * 1.2 - 0.6), 0.78f);
                    }
                }
            }

            // 4 passes of 5-tap separable Gaussian blur -> genuinely out-of-focus & illegible beneath murky water!
            float[] k = { 0.12f, 0.22f, 0.32f, 0.22f, 0.12f };
            for (int pass = 0; pass < 4; pass++)
            {
                for (int y = 0; y < h; y++)
                {
                    int row = y * w;
                    for (int x = 2; x < w - 2; x++)
                    {
                        tmp[row + x] =
                            buf[row + x - 2] * k[0] +
                            buf[row + x - 1] * k[1] +
                            buf[row + x] * k[2] +
                            buf[row + x + 1] * k[3] +
                            buf[row + x + 2] * k[4];
                    }
                }
                for (int y = 2; y < h - 2; y++)
                {
                    for (int x = 0; x < w; x++)
                    {
                        buf[y * w + x] =
                            tmp[(y - 2) * w + x] * k[0] +
                            tmp[(y - 1) * w + x] * k[1] +
                            tmp[y * w + x] * k[2] +
                            tmp[(y + 1) * w + x] * k[3] +
                            tmp[(y + 2) * w + x] * k[4];
                    }
                }
            }

            // Apply subtle water-refraction ripple distortion + soft edge fade
            var pixels = new Color[w * h];
            for (int y = 0; y < h; y++)
            {
                float rippleX = Mathf.Sin(y * 0.42f) * 2.3f + Mathf.Cos(y * 0.19f) * 1.1f;
                float edgeY = Mathf.Clamp01(Mathf.Min(y, h - 1 - y) / 10f);
                for (int x = 0; x < w; x++)
                {
                    float edgeX = Mathf.Clamp01(Mathf.Min(x, w - 1 - x) / 14f);
                    int sx = Mathf.Clamp(Mathf.RoundToInt(x + rippleX), 0, w - 1);
                    float a = Mathf.Clamp01(buf[y * w + sx] * 2.15f) * edgeX * edgeY;
                    pixels[y * w + x] = new Color(1f, 1f, 1f, a);
                }
            }

            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                name = "CotR_PondStoneSubmergedBlurTex",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            tex.SetPixels(pixels);
            tex.Apply();
            return tex;
        }

        private static string FormatHandScratchedText(string line, int seed)
        {
            var rng = new System.Random(seed);
            var sb = new System.Text.StringBuilder(line.Length * 36);
            for (int i = 0; i < line.Length; i++)
            {
                char ch = line[i];
                if (ch == ' ')
                {
                    sb.Append(' ');
                    continue;
                }
                int rot = rng.Next(-6, 7);
                int pct = rng.Next(91, 110);
                double voff = (rng.NextDouble() * 0.11) - 0.055;
                sb.Append("<size=").Append(pct).Append("%><voffset=")
                  .Append(voff.ToString("0.###", CultureInfo.InvariantCulture))
                  .Append("em><rotate=").Append(rot).Append('>')
                  .Append(ch)
                  .Append("</rotate></voffset></size>");
            }
            return sb.ToString();
        }

        private static void CreateScratchedTextLayer(
            Transform parent,
            string name,
            Vector3 localOffset,
            string richText,
            TMP_FontAsset font,
            Color color,
            int renderQueue,
            float faceDilate,
            float faceSoftness = 0.08f)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localOffset;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;

            var tmp = go.AddComponent<TextMeshPro>();
            if (font != null)
            {
                tmp.font = font;
                if (font.material != null)
                {
                    var mat = new Material(font.material)
                    {
                        name = "CotR_PondStoneScratch_" + name,
                        renderQueue = renderQueue,
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                    if (mat.HasProperty("_FaceDilate"))
                        mat.SetFloat("_FaceDilate", faceDilate);
                    if (mat.HasProperty("_FaceSoftness"))
                        mat.SetFloat("_FaceSoftness", faceSoftness);
                    tmp.fontSharedMaterial = mat;
                }
            }

            tmp.rectTransform.sizeDelta = new Vector2(1.75f, 0.42f);
            tmp.alignment = TextAlignmentOptions.Left;
            tmp.enableWordWrapping = false;
            tmp.overflowMode = TextOverflowModes.Overflow;
            tmp.richText = true;
            tmp.fontSize = 1.72f;
            tmp.characterSpacing = 1.4f;
            tmp.color = color;
            tmp.text = richText;
        }

        private static TMP_FontAsset FindScratchedStoneFont()
        {
            if (_cachedScratchedFont != null) return _cachedScratchedFont;

            string[] preferred = { "HandROTE", "Handdraft", "Grandpa-child", "Hand Script", "Formosa" };
            var all = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
            for (int p = 0; p < preferred.Length; p++)
            {
                for (int i = 0; i < all.Length; i++)
                {
                    var f = all[i];
                    if (f == null || string.IsNullOrEmpty(f.name)) continue;
                    if (f.name.IndexOf(preferred[p], StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        _cachedScratchedFont = f;
                        return f;
                    }
                }
            }
            return null;
        }

        private static bool HasAnyShovel()
            => BluePrinceFramework.Player.PlayerInventoryService.HasTool(BluePrinceFramework.Player.VanillaTool.AnyShovel);

        private static int GetShovelCursorIndex()
        {
            if (BluePrinceFramework.Player.PlayerInventoryService.HasTool(BluePrinceFramework.Player.VanillaTool.JackHammer))
                return BluePrinceFramework.UI.CursorArbitrator.CursorJackHammer;
            if (BluePrinceFramework.Player.PlayerInventoryService.HasTool(BluePrinceFramework.Player.VanillaTool.DetectorShovel))
                return BluePrinceFramework.UI.CursorArbitrator.CursorDetectorShovel;
            return BluePrinceFramework.UI.CursorArbitrator.CursorShovel;
        }

        private void StartEastGardenDigSequence()
        {
            if (_currentWeather == BelvedereWeather.Snow ||
                ExpansionSaveState.Current.BelvedereDigClaimed ||
                _digPhase != DigSequencePhase.Idle ||
                !HasAnyShovel())
                return;

            // Freeze player & hide cursor, matching vanilla DIRT PILE / New Clue Dig FSM
            // (QuickFreeze + NewCursor=0 + PlaySound Quick-Dig/Quick-JackHammer + CameraFadeOut 0.5s + Wait 0.7s + swap + FadeIn)
            NativeBlueprintUi.SetVanillaMenuLock("Belvedere.Dig", true, blockEscape: true, blockTab: true);
            var player = ExpansionSceneCache.GetPlayerObject();
            _digFrozenFps = player != null ? player.GetComponent<FirstPersonController>() : null;
            _digWasFpsEnabled = _digFrozenFps != null && _digFrozenFps.enabled;
            if (_digFrozenFps != null)
            {
                _digFrozenFps.m_MoveDir = Vector3.zero;
                _digFrozenFps.enabled = false;
            }
            NativeBlueprintUi.SetGlobalCursorIndex(BluePrinceFramework.UI.CursorArbitrator.CursorInvisible);
            Cursor.lockState = CursorLockMode.Locked;

            bool useJackHammer = BluePrinceFramework.Player.PlayerInventoryService.HasTool(BluePrinceFramework.Player.VanillaTool.JackHammer);
            string digClip = useJackHammer ? "Quick-JackHammer" : "Quick-Dig";
            ExpansionAudioService.PlayOneShot2D(digClip, 0.95f, 1.0f, bus: MixerBus.Gameplay);

            _digPhase = DigSequencePhase.FadeOut;
            _digPhaseElapsed = 0f;
            _digWorldSwapped = false;
            ExpansionCore.DebugInfo($"[Belvedere] Starting vanilla-style E11 shovel dig sequence (clip='{digClip}').");
        }

        private void UpdateDigSequence()
        {
            if (_digPhase == DigSequencePhase.Idle) return;

            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            _digPhaseElapsed += dt;

            switch (_digPhase)
            {
                case DigSequencePhase.FadeOut:
                {
                    float a = Mathf.Clamp01(_digPhaseElapsed / DigFadeOutDur);
                    NativeBlueprintUi.SetScreenCurtain(a);
                    if (a >= 1f)
                    {
                        NativeBlueprintUi.SetScreenCurtain(1f);
                        _digPhase = DigSequencePhase.HoldBlack;
                        _digPhaseElapsed = 0f;
                    }
                    break;
                }

                case DigSequencePhase.HoldBlack:
                {
                    NativeBlueprintUi.SetScreenCurtain(1f);
                    if (!_digWorldSwapped)
                    {
                        _digWorldSwapped = true;
                        ExpansionSaveState.SyncForCurrentSlot();
                        ExpansionSaveState.Current.BelvedereDigClaimed = true;
                        ExpansionSaveState.Save();
                        SyncDigBedVisualState(_currentWeather == BelvedereWeather.Snow);
                        ExpansionCore.DebugInfo("[Belvedere] E11 Shovel Dig Bed unearthed — weathered 1918 S&R letter now rests in dug pit.");
                    }

                    if (_digPhaseElapsed >= DigHoldBlackDur)
                    {
                        Vector3 digPos = _root != null
                            ? _root.transform.TransformPoint(new Vector3(LocalDigBedPos.x, 0.25f, LocalDigBedPos.z))
                            : Vector3.zero;
                        SpawnRockDustBurst(digPos + Vector3.up * 0.12f, isSoilDig: true);
                        _digPhase = DigSequencePhase.FadeIn;
                        _digPhaseElapsed = 0f;
                    }
                    break;
                }

                case DigSequencePhase.FadeIn:
                {
                    float a = Mathf.Clamp01(_digPhaseElapsed / DigFadeInDur);
                    NativeBlueprintUi.SetScreenCurtain(1f - a);
                    if (a >= 1f)
                    {
                        NativeBlueprintUi.SetScreenCurtain(0f);
                        RestorePlayerAfterDig();
                        _digPhase = DigSequencePhase.Idle;
                        _digPhaseElapsed = 0f;
                        _digWorldSwapped = false;
                    }
                    break;
                }
            }
        }

        private void RestorePlayerAfterDig()
        {
            NativeBlueprintUi.SetVanillaMenuLock("Belvedere.Dig", false);
            if (_digFrozenFps != null)
            {
                if (_digWasFpsEnabled)
                    _digFrozenFps.enabled = true;
                _digFrozenFps = null;
            }
            _digWasFpsEnabled = false;
            NativeBlueprintUi.SetGlobalCursorIndex(BluePrinceFramework.UI.CursorArbitrator.CursorExplorationReticle);
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }

        private void AbortDigSequence(bool restoreControl)
        {
            if (_digPhase == DigSequencePhase.Idle && _digFrozenFps == null) return;
            _digPhase = DigSequencePhase.Idle;
            _digPhaseElapsed = 0f;
            _digWorldSwapped = false;
            NativeBlueprintUi.SetScreenCurtain(0f);
            if (restoreControl)
            {
                RestorePlayerAfterDig();
            }
            else
            {
                NativeBlueprintUi.SetVanillaMenuLock("Belvedere.Dig", false);
                _digFrozenFps = null;
                _digWasFpsEnabled = false;
            }
        }

        private const string BuriedSketchDocName = "CotR_Belvedere_1918Sketch - doc";

        private static GameObject BuildBuriedSectionSketchDocument()
        {
            string[] pages =
            {
                "THOMAS SINCLAIR - PRIVATE SECTION NOTE\n" +
                "Scripps & Redford Mining Co.  (June 19, 1918)\n\n" +
                "We bolted the lower brake and the cliff elevator now stops at the Precipice. " +
                "Forty-two meters beneath it stand the black arches of Castle Orindia.\n\n" +
                "We sealed the shaft before construction of the north wing began. Do not enter the survey " +
                "into the Sinclair ledgers.\n\n" +
                "Should dense black fog ever settle across all four corners of the manor, four hidden seals " +
                "will be revealed where Orinda's influence is strongest. " +
                "When four flames burn black, the seal will be broken."
            };

            return NativeDocumentHelper.CreateMultiPageLetter(
                BuriedSketchDocName,
                pages,
                magnifiedSecrets: null,
                magFov: 10.0f,
                includeLetterheadOnPage1: false,
                envelopeCoverText: "S&R Mining Co.\nPrivate - June 19, 1918",
                hideEnvelopeStamp: true,
                preferredFontHint: "typewriter_sinclair",
                fontSizeScale: 0.84f,
                paperTint: new Color(0.93f, 0.89f, 0.80f, 1f),
                envelopeTint: new Color(0.88f, 0.83f, 0.72f, 1f),
                inkColor: new Color(0.15f, 0.12f, 0.08f, 1f));
        }

        public static bool TryOpenNativeBuriedSectionSketch()
        {
            var uiDoc = BuildBuriedSectionSketchDocument();
            return uiDoc != null && NativeDocumentHelper.OpenVirtualDocument(BuriedSketchDocName, closeBlueprintMenuFirst: true);
        }

        private void OpenBuriedSectionSketch()
        {
            var uiDoc = BuildBuriedSectionSketchDocument();
            if (uiDoc != null && _buriedSketchDocAnchor != null && NativeDocumentHelper.OpenDocument(_buriedSketchDocAnchor))
                return;
            if (uiDoc != null && NativeDocumentHelper.OpenVirtualDocument(BuriedSketchDocName, closeBlueprintMenuFirst: true))
                return;
            ExpansionCore.Log.Warning("[Belvedere] Could not open native 3D Buried Section Sketch document.");
        }

        // --------------------------------------------------------------------
        // West Curved Exedra Bench One-Time Base-Game Allowance Token
        // --------------------------------------------------------------------
        private void CacheGlobalManagerFsm()
        {
            if (_cachedGlobalManagerFsm != null) return;
            var gmGo = GameObject.Find("/Global Manager");
            if (gmGo == null) return;
            var fsms = gmGo.GetComponents<PlayMakerFSM>();
            for (int i = 0; i < fsms.Length; i++)
            {
                if (fsms[i] != null && string.Equals(fsms[i].FsmName, "FSM", StringComparison.Ordinal))
                {
                    _cachedGlobalManagerFsm = fsms[i];
                    return;
                }
            }
            if (fsms.Length > 0) _cachedGlobalManagerFsm = fsms[0];
        }

        private void BuildWestBenchAllowanceToken(Transform parent)
        {
            if (parent == null || _allowanceTokenGo != null) return;

            ExpansionSaveState.SyncForCurrentSlot();
            if (ExpansionSaveState.Current.BelvedereAllowanceTokenClaimed)
                return;

            var eh = ExpansionSceneCache.GetEntranceHall();
            var tokenTemplateTf = eh != null ? eh.transform.Find("MJ Box_1/MORA JAI BOX/TOKEN SPAWN/ALLOWANCE TOKEN") : null;
            if (tokenTemplateTf == null)
            {
                ExpansionCore.Log.Warning("[Belvedere] Could not locate vanilla Entrance Hall ALLOWANCE TOKEN template.");
                return;
            }

            // West Curved Exedra Bench limestone seat (arc center (-12.20, 17.25), open seat band r=[1.50..2.00], top Y=0.580m).
            // Placed slightly off-center at 76 deg (r=1.72 -> local (-11.784, 0.580, 18.919), world (23.216, 0.580, 118.919)).
            const float seatTopY = 0.580f;
            Vector3 tokenWorldPos = BelvedereOrigin + new Vector3(-11.784f, seatTopY + 0.01f, 18.919f);

            var clone = Object.Instantiate(tokenTemplateTf.gameObject, parent, false);
            clone.name = "CotR_Belvedere_AllowanceToken";
            clone.transform.position = tokenWorldPos;
            clone.transform.rotation = Quaternion.identity;
            clone.transform.localScale = Vector3.one;

            // Strip vanilla Entrance Hall Mora Jai FSMs & colliders so our pickup handler drives
            // the canonical /Global Manager "Allowance Token Pickup" event + ExpansionSaveState cleanly.
            var fsms = clone.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++)
                Object.DestroyImmediate(fsms[i]);

            var oldCols = clone.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < oldCols.Length; i++)
                Object.DestroyImmediate(oldCols[i]);

            // Lie flat face-up atop the limestone bench seat (local -Z is engraved obverse -> Euler(+90, yaw, 0) points -Z straight up)
            var coinTf = clone.transform.Find("Allowance Token");
            if (coinTf != null)
            {
                coinTf.localPosition = Vector3.zero;
                coinTf.localRotation = Quaternion.Euler(90f, -24f, 0f);
                coinTf.localScale = Vector3.one * 0.012f;
                coinTf.gameObject.SetActive(true);
            }

            clone.SetActive(true);

            // Seat coin mathematically flush atop the curved bench seat using live renderer bounds
            var coinMr = coinTf != null ? coinTf.GetComponent<MeshRenderer>() : clone.GetComponentInChildren<MeshRenderer>(true);
            if (coinMr != null)
            {
                coinMr.enabled = true;
                float minY = coinMr.bounds.min.y;
                float deltaY = (seatTopY + 0.002f) - minY;
                clone.transform.position += new Vector3(0f, deltaY, 0f);
            }

            var box = clone.AddComponent<BoxCollider>();
            box.isTrigger = false;
            box.center = new Vector3(0f, 0.05f, 0f);
            box.size = new Vector3(0.32f, 0.14f, 0.32f);

            _allowanceTokenGo = clone;
            _allowanceTokenCol = box;
            BluePrinceFramework.Interaction.WorldInteractionService.Instance.Register(
                new BluePrinceFramework.Interaction.DelegateWorldInteractable(
                    box,
                    maxDistance: 3.8f,
                    onClick: ClaimBelvedereAllowanceToken,
                    canInteract: () => _root != null && _root.activeInHierarchy && _allowanceTokenGo != null && _allowanceTokenGo.activeSelf,
                    allowKeyE: true));

            ExpansionCore.DebugInfo($"[Belvedere] Placed one-time Allowance Token on West Exedra Bench at {clone.transform.position}.");
        }

        private void ClaimBelvedereAllowanceToken()
        {
            if (_allowanceTokenGo == null || !_allowanceTokenGo.activeSelf) return;

            BluePrinceFramework.Interaction.WorldInteractionService.Instance.Unregister(_allowanceTokenCol);
            _allowanceTokenGo.SetActive(false);
            Object.Destroy(_allowanceTokenGo);
            _allowanceTokenGo = null;
            _allowanceTokenCol = null;

            ExpansionSaveState.SyncForCurrentSlot();
            ExpansionSaveState.Current.BelvedereAllowanceTokenClaimed = true;
            ExpansionSaveState.Save();

            var playerGo = ExpansionSceneCache.GetPlayerObject();
            if (playerGo != null)
            {
                var pFsms = playerGo.GetComponents<PlayMakerFSM>();
                for (int i = 0; i < pFsms.Length; i++)
                {
                    if (pFsms[i] != null && pFsms[i].Fsm.HasEvent("QuickFreeze"))
                        pFsms[i].SendEvent("QuickFreeze");
                }
            }

            CacheGlobalManagerFsm();
            if (_cachedGlobalManagerFsm != null)
            {
                _cachedGlobalManagerFsm.SendEvent("Allowance Token Pickup");
                ExpansionCore.DebugInfo("[Belvedere] Claimed West Exedra Bench Allowance Token (+2 permanent allowance via /Global Manager).");
            }
            else
            {
                ExpansionCore.Log.Warning("[Belvedere] /Global Manager FSM unavailable during Allowance Token claim.");
            }
        }

#if DEBUG
        public static void DebugResetBelvedereAllowanceToken()
        {
            ExpansionSaveState.SyncForCurrentSlot();
            ExpansionSaveState.Current.BelvedereAllowanceTokenClaimed = false;
            ExpansionSaveState.Save();
            if (_instance != null && _instance._root != null && _instance._allowanceTokenGo == null)
                _instance.BuildWestBenchAllowanceToken(_instance._root.transform);
            ExpansionCore.DebugInfo("[Belvedere] Reset Belvedere Allowance Token claimed flag.");
        }
#endif

        private static bool HasPowerHammer()
        {
            return HasPickedUpItem("Power Hammer") || HasPickedUpItem("PowerHammer");
        }

        private static bool HasPickedUpItem(string itemNeedle)
            => BluePrinceFramework.Player.PlayerInventoryService.HasItem(itemNeedle);

        private void WarpPlayerTo(Vector3 targetPos, float yawDeg, bool ensureTerrainOn)
        {
            if (ensureTerrainOn)
            {
                var terrain = GameObject.Find("/TERRAIN");
                if (terrain != null && !terrain.activeSelf) terrain.SetActive(true);
            }
            BluePrinceFramework.Player.PlayerControlService.TeleportImmediate(
                targetPos + new Vector3(0f, 1.02f, 0f),
                yawDeg,
                ensureSurfaceReady: true);
        }

    }
}
