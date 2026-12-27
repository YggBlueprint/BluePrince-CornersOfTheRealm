using System;
using System.Collections.Generic;
using BluePrinceRooms;
using HarmonyLib;
using Il2Cpp;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.Orindia
{
    /// <summary>
    /// Act 5 Finale — Effigy Chamber Softlock-Proof Gate, Purification Ritual & Mary's Epilogue (Priority 95).
    /// - Softlock-proof gate: unsealing the Effigy Chamber altar requires EITHER holding the
    ///   Royal Scepter (`Inventory (PickedUp)` contains "Royal Scepter") OR having ascended the
    ///   Throne of the Blue Prince (`Global Manager` / `Global Persitent Manager` `The Throne` bool == true).
    /// - When unsealed inside the Effigy Chamber while holding BOTH the Cursed Effigy and the forged
    ///   Moon-Silver Dagger (`ExpansionSaveState.Current.MoonDaggerForged`), offers:
    ///     "Strike the Cursed Effigy with the Moon-Silver Dagger [E]"
    /// - Executing the ritual flashes lunar-blue light, permanently sets `EffigyPurified = true`,
    ///   clears active daily Cursed Effigy penalties, grants the permanent Act 5 capstone blessing
    ///   (+15 Starting Steps, +1 Starting Gem, +1 Starting Key every day), and opens the poignant
    ///   Purified Effigy / Mary's Epilogue document tying off MOON, MOTHER, EMPTY, and ONESELF.
    /// </summary>
    public sealed class EffigyRitual : IExpansionModule
    {
        public string Name => "Effigy Chamber Ritual & Epilogue";
        public int Priority => 95;

        private const string AltarHoverKey = "EffigyRitual.Altar";
        private const string AltarObjName = "CotR_EffigyChamberAltar";

        private const string LockedInscription =
            "Only one who bears the Scepter or has ascended the Throne of the Blue Prince may unseal the Effigy Chamber.";

        private bool _dailyBlessingGranted;
        private bool _modalOpen;
        private float _nextStateCheck;

        // Cached live gate & item states
        private bool _gateMetCached;
        private bool _hasCursedEffigyCached;

        // Altar visual prop inside Effigy Chamber
        private GameObject _altarGo;
        private Transform _altarRelicTransform;
        private MeshRenderer _altarRelicRenderer;
        private Light _altarLight;
        private Transform _lastEffigyChamberRoot;

        // Cached Materials (all HideFlags.DontUnloadUnusedAsset)
        private Material _sealedMat;
        private Material _readyMat;
        private Material _purifiedMat;

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            try
            {
#if DEBUG
                DebugTools.DebugInspectorRegistry.RegisterDocument(
                    "Effigy Epilogue",
                    EpilogueDocName,
                    TryOpenNativeEpilogue,
                    order: 110,
                    sourceFile: "EffigyRitual.cs",
                    sourceMethod: "TryOpenNativeEpilogue");
                DebugTools.DebugInspectorRegistry.RegisterDocument(
                    "Effigy Chamber: Sealed Altar Inscription",
                    SealedInscriptionDocName,
                    TryOpenSealedInscription,
                    order: 111,
                    sourceFile: "EffigyRitual.cs",
                    sourceMethod: "TryOpenSealedInscription");
#endif
                ExpansionCore.DebugInfo("[EffigyRitual] Initialized.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[EffigyRitual] Initialize failed: {ex}");
            }
        }

        public void OnNewDay(int dayNumber)
        {
            try
            {
                CloseModal();
                NativeBlueprintUi.SetWorldHoverCursor(AltarHoverKey, false);
                _dailyBlessingGranted = false;
                _nextStateCheck = Time.unscaledTime + 0.19f;
                _gateMetCached = false;
                _hasCursedEffigyCached = false;
                DestroyAltarProp();
                _lastEffigyChamberRoot = null;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[EffigyRitual] OnNewDay error: {ex}");
            }
        }

        public void OnUpdate()
        {
            try
            {
                if (GridManager.Instance == null)
                {
                    NativeBlueprintUi.SetWorldHoverCursor(AltarHoverKey, false);
                    if (_modalOpen) CloseModal();
                    return;
                }

                // 1. Apply permanent Act 5 Capstone daily start blessing once HUD is ready
                if (ExpansionSaveState.Current.EffigyPurified && !_dailyBlessingGranted)
                {
                    if (GameBridge.Count("Steps") > 0)
                    {
                        _dailyBlessingGranted = true;
                        GrantCapstoneDailyBlessing(showToast: true);
                    }
                }

                // 2. Maintain Effigy Altar visual if Effigy Chamber has been drafted today
                EnsureAltarVisualIfChamberExists();
                AnimateAltarRelic();

                // 3. Periodic gate & inventory refresh while inside Orindian Castle
                if (OrindianCastleGrid.IsPlayerInOrindianCastle && Time.unscaledTime >= _nextStateCheck)
                {
                    _nextStateCheck = Time.unscaledTime + 0.35f;
                    _gateMetCached = HasScepterOrAscendedThrone();
                    _hasCursedEffigyCached = HasPickedUpItem("Cursed Effigy");
                    UpdateAltarVisualAppearance();
                }

                if (_modalOpen && !NativeBlueprintUi.HasActiveModal)
                {
                    _modalOpen = false;
                }

                if (!OrindianCastleGrid.IsPlayerInEffigyChamber || NativeBlueprintUi.HasActiveModal ||
                    SigilUiController.IsBlueprintMenuOpen() || World.NativeDocumentHelper.IsDocumentOpen())
                {
                    NativeBlueprintUi.SetWorldHoverCursor(AltarHoverKey, false);
                    return;
                }

                // 4. Native world hover hand cursor when aiming at CotR_EffigyChamberAltar
                bool hoveringAltar = IsAimingAtAltar();
                NativeBlueprintUi.SetWorldHoverCursor(AltarHoverKey, hoveringAltar);

                // 5. Interaction inside Effigy Chamber (left-click, [E], or controller Interact while aiming at altar)
                bool triggered = hoveringAltar && (Input.GetMouseButtonDown(0) || Input.GetKeyDown(KeyCode.E) || BluePrinceFramework.Interaction.ExpansionInputService.IsWorldInteractDown());
                if (!triggered) return;

                NativeBlueprintUi.SetWorldHoverCursor(AltarHoverKey, false);

                if (ExpansionSaveState.Current.EffigyPurified)
                {
                    OpenEpilogue();
                    return;
                }

                // Refresh live right before attempting ritual
                _gateMetCached = HasScepterOrAscendedThrone();
                _hasCursedEffigyCached = HasPickedUpItem("Cursed Effigy");

                if (!_gateMetCached)
                {
                    OpenSealedInscription();
                    return;
                }

                if (_hasCursedEffigyCached && ExpansionSaveState.Current.MoonDaggerForged)
                {
                    OpenPurificationConfirmModal();
                }
                else
                {
                    World.NativeItemFoundShowcase.PlaySoftClickSound();
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[EffigyRitual] OnUpdate error: {ex}");
            }
        }


        // --------------------------------------------------------------------
        // Softlock-Proof Gate & Inventory Checks (Strictly IL2CPP-Safe)
        // --------------------------------------------------------------------
        private static bool HasScepterOrAscendedThrone()
        {
            if (HasPickedUpItem("Royal Scepter"))
                return true;

            if (HasAscendedThroneBool())
                return true;

            return false;
        }

        private static bool HasPickedUpItem(string itemNameNeedle) =>
            BluePrinceFramework.Player.PlayerInventoryService.HasItem(itemNameNeedle);

        private static bool HasAscendedThroneBool()
        {
            var pers = ExpansionSceneCache.GetPersistentFsm();
            if (pers != null)
            {
                var throne = pers.FsmVariables.FindFsmBool("The Throne");
                if (throne != null && throne.Value) return true;
                var ascended = pers.FsmVariables.FindFsmBool("Ascended Throne");
                if (ascended != null && ascended.Value) return true;
            }

            var gmGo = GameBridge.FindSceneObject("Global Manager");
            if (gmGo != null)
            {
                var fsms = gmGo.GetComponents<PlayMakerFSM>();
                for (int i = 0; i < fsms.Length; i++)
                {
                    var fsm = fsms[i];
                    if (fsm == null) continue;
                    var throne = fsm.FsmVariables.FindFsmBool("The Throne");
                    if (throne != null && throne.Value) return true;
                    var ascended = fsm.FsmVariables.FindFsmBool("Ascended Throne");
                    if (ascended != null && ascended.Value) return true;
                }
            }
            return false;
        }

        // --------------------------------------------------------------------
        // Purification Ritual Execution & Daily Capstone Blessing
        // --------------------------------------------------------------------
        private void PerformPurificationRitual()
        {
            if (ExpansionSaveState.Current.EffigyPurified) return;

            // 1. Native lunar-blue screen flash, bell-across-water purification climax audio & permanent save
            Vector3 altarPos = _altarGo != null ? _altarGo.transform.position : OrindianCastleGrid.EffigyAltarPosition;
            OrindianMusicDirector.TriggerEffigyPurificationClimax(altarPos);
            NativeBlueprintUi.TriggerScreenFlash(new Color(0.54f, 0.80f, 1.0f, 0.92f), 1.35f);
            ExpansionSaveState.Current.EffigyPurified = true;
            ExpansionSaveState.Save();

            // 2. Clear any active in-memory Cursed Effigy daily penalty
            ClearActiveDailyCursePenalties();

            // 3. Grant permanent Act 5 Capstone blessing immediately (and mark granted for today)
            if (!_dailyBlessingGranted)
            {
                _dailyBlessingGranted = true;
                GrantCapstoneDailyBlessing(showToast: false);
            }

            UpdateAltarVisualAppearance();
            ExpansionCore.DebugInfo("[EffigyRitual] Cursed Effigy purified! Act V capstone unlocked.");

            // 4. Present closing Purified Effigy / Mary's Epilogue via native document viewer
            OpenEpilogue();
        }

        private static void GrantCapstoneDailyBlessing(bool showToast)
        {
            GameBridge.Give("Steps", 15, sound: true);
            GameBridge.Give("Gems", 1, sound: true);
            GameBridge.Give("Keys", 1, sound: true);
        }

        private static void ClearActiveDailyCursePenalties()
        {
            try
            {
                // Safely neutralize in-memory daily curse flags without ever touching encrypted Easy Save 3 files
                string[] curseBoolNames = { "Cursed", "Curse Mode", "Effigy Curse", "Cursed Effigy", "CURSED" };
                var allFsms = Resources.FindObjectsOfTypeAll<PlayMakerFSM>();
                for (int i = 0; i < allFsms.Length; i++)
                {
                    var fsm = allFsms[i];
                    if (fsm == null || !fsm.gameObject.scene.IsValid()) continue;

                    string goName = fsm.gameObject.name ?? "";
                    bool isDailyHost =
                        string.Equals(goName, "CURRENT SAVE", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(goName, "Global Manager", StringComparison.OrdinalIgnoreCase) ||
                        goName.IndexOf("Effigy", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        goName.IndexOf("Curse", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!isDailyHost) continue;

                    for (int k = 0; k < curseBoolNames.Length; k++)
                    {
                        var b = fsm.FsmVariables.FindFsmBool(curseBoolNames[k]);
                        if (b != null && b.Value)
                        {
                            b.Value = false;
                            ExpansionCore.DebugInfo($"[EffigyRitual] Cleared active daily curse bool '{curseBoolNames[k]}' on '{goName}'.");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[EffigyRitual] ClearActiveDailyCursePenalties note: {ex.Message}");
            }
        }

        // --------------------------------------------------------------------
        // Effigy Chamber Altar Prop Visual
        // --------------------------------------------------------------------
        private const string AltarPedestalResource = "BluePrinceExpansion.Props.effigy_altar_pedestal.obj";
        private const string SealCrystalResource = "BluePrinceExpansion.Props.effigy_seal_crystal.obj";

        private void EnsureAltarVisualIfChamberExists()
        {
            var chamberRoot = OrindianCastleGrid.EffigyChamberRoot;
            if (chamberRoot == null)
            {
                if (_altarGo != null) DestroyAltarProp();
                _lastEffigyChamberRoot = null;
                return;
            }

            if (_altarGo != null && _lastEffigyChamberRoot == chamberRoot) return;

            DestroyAltarProp();
            _lastEffigyChamberRoot = chamberRoot;

            var master = World.TravelMementoDisplay.FindNativeMaterial(chamberRoot, "Bequest__MasterMaterial");
            var outline = World.TravelMementoDisplay.FindNativeMaterial(chamberRoot, "Outline");
            EnsureAltarMaterials(master);

            Vector3 basePos = OrindianCastleGrid.EffigyAltarPosition;
            _altarGo = new GameObject(AltarObjName);
            _altarGo.transform.SetParent(chamberRoot, false);
            _altarGo.transform.position = basePos + new Vector3(0f, 0.42f, 0f);

            // Non-blocking trigger sphere for effortless crosshair aiming + compact solid pedestal base collider
            var aimCol = _altarGo.AddComponent<SphereCollider>();
            aimCol.center = new Vector3(0f, 0.95f, 0f);
            aimCol.radius = 1.25f;
            aimCol.isTrigger = true;

            var baseCol = _altarGo.AddComponent<BoxCollider>();
            baseCol.center = new Vector3(0f, 0.55f, 0f);
            baseCol.size = new Vector3(0.76f, 1.10f, 0.76f);
            baseCol.isTrigger = false;

            // Sculpted carved obsidian & moon-silver lunar altar pedestal
            World.TravelMementoDisplay.SpawnSculptedPropLocal(
                "AltarPedestal",
                AltarPedestalResource,
                _altarGo.transform,
                Vector3.zero,
                Quaternion.identity,
                master,
                outline,
                outlineThickness: 0.0045f,
                colliderSize: Vector3.zero,
                colliderCenter: Vector3.zero);

            // Sculpted floating faceted lunar seal crystal encircled by twin moon-silver orbital rings
            var relic = World.TravelMementoDisplay.SpawnSculptedPropLocal(
                "EffigySealCrystal",
                SealCrystalResource,
                _altarGo.transform,
                new Vector3(0f, 1.38f, 0f),
                Quaternion.identity,
                master,
                outline,
                outlineThickness: 0.0030f,
                colliderSize: Vector3.zero,
                colliderCenter: Vector3.zero);

            if (relic != null)
            {
                _altarRelicTransform = relic.transform;
                var meshChild = relic.transform.Find("Mesh");
                _altarRelicRenderer = meshChild != null ? meshChild.GetComponent<MeshRenderer>() : relic.GetComponentInChildren<MeshRenderer>();
            }

            var lightGo = new GameObject("AltarLight");
            lightGo.transform.SetParent(_altarGo.transform, false);
            lightGo.transform.localPosition = new Vector3(0f, 1.48f, 0f);
            _altarLight = lightGo.AddComponent<Light>();
            _altarLight.type = LightType.Point;
            _altarLight.range = 6.5f;
            _altarLight.intensity = 1.20f;
            _altarLight.shadows = LightShadows.None;

            _gateMetCached = HasScepterOrAscendedThrone();
            _hasCursedEffigyCached = HasPickedUpItem("Cursed Effigy");
            UpdateAltarVisualAppearance();
        }

        private void UpdateAltarVisualAppearance()
        {
            if (_altarRelicRenderer == null || _altarLight == null) return;
            if (_sealedMat == null || _readyMat == null || _purifiedMat == null)
            {
                var master = World.TravelMementoDisplay.FindNativeMaterial(_altarGo != null ? _altarGo.transform.root : null, "Bequest__MasterMaterial");
                EnsureAltarMaterials(master);
            }

            Material targetGemMat;
            if (ExpansionSaveState.Current.EffigyPurified)
            {
                targetGemMat = _purifiedMat;
                _altarLight.color = new Color(0.52f, 0.80f, 1.0f, 1f);
            }
            else if (_gateMetCached)
            {
                targetGemMat = _readyMat;
                _altarLight.color = new Color(0.74f, 0.78f, 1.0f, 1f);
            }
            else
            {
                targetGemMat = _sealedMat;
                _altarLight.color = new Color(0.78f, 0.28f, 0.28f, 1f);
            }

            // Preserve the sculpted moon-silver orbital rings submesh while swapping the crystal core's state tint!
            var mats = _altarRelicRenderer.sharedMaterials;
            if (mats != null && mats.Length > 0 && targetGemMat != null)
            {
                bool changed = false;
                for (int i = 0; i < mats.Length; i++)
                {
                    if (mats[i] != null && (mats[i].name.IndexOf("gem", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            mats[i].name.StartsWith("CotR_EffigySeal", StringComparison.Ordinal)))
                    {
                        mats[i] = targetGemMat;
                        changed = true;
                    }
                }
                if (!changed) mats[0] = targetGemMat;
                _altarRelicRenderer.sharedMaterials = mats;
            }
        }

        private void AnimateAltarRelic()
        {
            if (_altarRelicTransform == null) return;
            float t = Time.unscaledTime;
            _altarRelicTransform.localPosition = new Vector3(0f, 1.38f + Mathf.Sin(t * 1.9f) * 0.075f, 0f);
            _altarRelicTransform.Rotate(0f, 26f * Time.deltaTime, 0f, Space.World);
        }

        private bool IsAimingAtAltar()
        {
            if (_altarGo == null) return false;
            var cam = ExpansionSceneCache.GetPlayerCamera();
            if (cam == null) return false;
            if ((cam.transform.position - _altarGo.transform.position).sqrMagnitude > 25f)
                return false;

            var hits = Physics.RaycastAll(cam.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f)), 4.8f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Collide);
            if (hits == null || hits.Length == 0) return false;

            float bestAltarDist = float.MaxValue;
            float closestSolidDist = float.MaxValue;
            Transform altarTf = _altarGo.transform;

            for (int i = 0; i < hits.Length; i++)
            {
                var col = hits[i].collider;
                if (col == null) continue;
                float d = hits[i].distance;

                bool isAltar = col.transform == altarTf || col.transform.IsChildOf(altarTf);
                if (isAltar)
                {
                    if (d < bestAltarDist) bestAltarDist = d;
                }
                else if (!col.isTrigger && d < closestSolidDist)
                {
                    closestSolidDist = d;
                }
            }

            return bestAltarDist < float.MaxValue && bestAltarDist <= closestSolidDist + 0.15f;
        }

        private void DestroyAltarProp()
        {
            if (_altarGo != null)
            {
                Object.Destroy(_altarGo);
                _altarGo = null;
            }
            _altarRelicTransform = null;
            _altarRelicRenderer = null;
            _altarLight = null;
        }

        // --------------------------------------------------------------------
        // Native Blueprint Document & Choice Modals (Zero IMGUI)
        // --------------------------------------------------------------------
        private const string EpilogueDocName = "CotR_Effigy_MaryEpilogue - doc";

        public static bool TryOpenNativeEpilogue()
        {
            string[] pages =
            {
                "At the stroke of lunar silver, the dark stone does not bleed - it rings once, like a bell heard " +
                "across still water, and parts along a seam older than Mt. Holly.\n\n" +
                "Within the hollow heart of the shattered Effigy lies no relic of war, no hidden ruby, no crown. " +
                "Only a folded slip of pale blue drafting paper, kept dry beneath forty-five paces of black slate, " +
                "bearing four words in a steady hand - and a final note from Mary Marion Jones:\n\n" +
                "        MOON   -   MOTHER   -   EMPTY   -   ONESELF\n\n" +
                "\"If the blade held, Simon, then the twin skies answered you. Two reflections of the MOON - " +
                "one gathered from violet rain, one from northern lightning, carried past midnight in faith - " +
                "were the only light that could reach this room.\"",

                "\"Every cipher in the Atelier spoke the same quiet truth I could never say aloud. " +
                "A MOTHER who touches a shadow carries it for the child she loves, even when she must vanish from " +
                "every hallway he walks. When I left the Estate, I feared the rooms you would inherit were only " +
                "EMPTY walls - hollow puzzles left behind by the dead.\n\n" +
                "Yet look at what you built to reach this stone: not a monument to Fenn Aries, nor a tomb for " +
                "Orinda Aries, but a house shaped by patience, memory, and your own hands. What seemed EMPTY was " +
                "never a lack - it was room left open for you to become ONESELF.\n\n" +
                "The curse is broken. Walk back into the morning light of Mt. Holly, my son. " +
                "The house is yours - and you no longer walk it beneath my shadow.\"\n\n" +
                "                         - M. M. J. (Beneath a Quiet Moon)"
            };

            var uiDoc = World.NativeDocumentHelper.CreateMultiPageLetter(
                EpilogueDocName,
                pages,
                magnifiedSecrets: null,
                magFov: 10.0f,
                includeLetterheadOnPage1: false,
                envelopeCoverText: "MOON  -  MOTHER\nEMPTY  -  ONESELF",
                hideEnvelopeStamp: true,
                preferredFontHint: "handwritten",
                fontSizeScale: 0.94f,
                paperTint: new Color(0.86f, 0.92f, 0.99f, 1f),
                envelopeTint: new Color(0.80f, 0.88f, 0.98f, 1f),
                inkColor: new Color(0.10f, 0.14f, 0.24f, 1f));

            return uiDoc != null && World.NativeDocumentHelper.OpenVirtualDocument(EpilogueDocName, closeBlueprintMenuFirst: true);
        }

        private void OpenEpilogue()
        {
            if (!TryOpenNativeEpilogue())
                ExpansionCore.Log.Warning("[EffigyRitual] Could not open native 3D Effigy Epilogue document.");
        }

        private const string SealedInscriptionDocName = "CotR_EffigySealedInscription";

        private void OpenSealedInscription()
        {
            if (!TryOpenSealedInscription())
                ExpansionCore.Log.Warning("[EffigyRitual] Could not open native 3D Sealed Inscription document.");
        }

        public static bool TryOpenSealedInscription()
        {
            string[] pages =
            {
                "ORINDIAN CASTLE - SEALED ALTAR\nTHE EFFIGY CHAMBER\n\n" +
                LockedInscription
            };

            var uiDoc = World.NativeDocumentHelper.CreateMultiPageLetter(
                SealedInscriptionDocName,
                pages,
                includeLetterheadOnPage1: false,
                envelopeCoverText: null,
                hideEnvelopeStamp: true,
                preferredFontHint: "typewriter",
                fontSizeScale: 0.96f,
                paperTint: new Color(0.84f, 0.85f, 0.88f, 1f),
                inkColor: new Color(0.11f, 0.13f, 0.17f, 1f));

            return uiDoc != null && World.NativeDocumentHelper.OpenVirtualDocument(SealedInscriptionDocName, closeBlueprintMenuFirst: true);
        }

        private void OpenPurificationConfirmModal()
        {
            // Direct action: striking the unsealed altar acts immediately without a confirmation box!
            PerformPurificationRitual();
        }

        private void CloseModal()
        {
            if (!_modalOpen) return;
            _modalOpen = false;
            NativeBlueprintUi.CloseActiveModal();
        }

        private void EnsureAltarMaterials(Material master)
        {
            if (_sealedMat != null && _readyMat != null && _purifiedMat != null) return;

            _sealedMat = BuildCrystalStateMaterial(master, "CotR_EffigySealLocked", new Color(0.68f, 0.18f, 0.22f, 1f), new Color(0.92f, 0.42f, 0.44f, 1f));
            _readyMat = BuildCrystalStateMaterial(master, "CotR_EffigySealReady", new Color(0.60f, 0.64f, 0.88f, 1f), new Color(0.88f, 0.90f, 1.0f, 1f));
            _purifiedMat = BuildCrystalStateMaterial(master, "CotR_EffigySealPurified", new Color(0.38f, 0.68f, 0.92f, 1f), new Color(0.76f, 0.92f, 1.0f, 1f));
        }

        private static Material BuildCrystalStateMaterial(Material master, string matName, Color deepCol, Color coreCol)
        {
            // Build a 32x32 faceted crystalline gradient texture so each state retains luminous depth under Bequest cel-shading
            var tex = new Texture2D(32, 32, TextureFormat.RGBA32, false)
            {
                name = matName + "_Tex",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            var px = new Color[32 * 32];
            for (int y = 0; y < 32; y++)
            {
                float v = y / 31f;
                float core = 1f - Mathf.Abs(v - 0.5f) * 1.45f;
                for (int x = 0; x < 32; x++)
                {
                    float u = x / 31f;
                    float facet = Mathf.Sin(u * 12f + v * 5f) * 0.12f;
                    float t = Mathf.Clamp01(core + facet);
                    px[y * 32 + x] = Color.Lerp(deepCol, coreCol, t);
                }
            }
            tex.SetPixels(px);
            tex.Apply();

            if (master != null)
            {
                var m = new Material(master) { name = matName, hideFlags = HideFlags.DontUnloadUnusedAsset };
                if (m.HasProperty("_ColorTex")) m.SetTexture("_ColorTex", tex);
                if (m.HasProperty("_OpacityDirt")) m.SetFloat("_OpacityDirt", 0.16f);
                if (m.HasProperty("_OpacityHashes")) m.SetFloat("_OpacityHashes", 0.24f);
                if (m.HasProperty("_SpecularOpacity")) m.SetFloat("_SpecularOpacity", 0.20f);
                return m;
            }

            var fallback = new Material(Shader.Find("Standard") ?? Shader.Find("Unlit/Color"))
            {
                name = matName,
                color = coreCol,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            return fallback;
        }
    }
}
