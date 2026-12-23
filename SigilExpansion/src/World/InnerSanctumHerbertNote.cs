using System;
using BluePrinceRooms;
using Il2Cpp;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// Pins a native 3D note from Baron Herbert S. Sinclair directly onto the first Inner Sanctum door
    /// (`Sanctum Door - Orinda Aries/Door Quads`) so Act 1 players descending into the Basement
    /// discover a warm, diegetic bridge linking the 8 Sanctum chambers to the brass crescent inlaid
    /// on the Entrance Hall marble table.
    /// Uses `NativeDocumentHelper` for full native page-turning, paper SFX,
    /// `EXITCLICK` / Esc dismissal, and `Cosimo Mag` Magnifying Glass support (including a Layer 30 postscript).
    /// </summary>
    public sealed class InnerSanctumHerbertNote : IExpansionModule
    {
        public string Name => "Inner Sanctum Herbert Note";
        public int Priority => 65;

        public const string DocName = "CotR_InnerSanctum_HerbertNote - doc";
        private const string DoorQuadsRelPath = "Inner Sanctum/_CULLABLE - inner sanctum/_GAMEPLAY/DOORS/Sanctum Door - Orinda Aries/Door Quads";

        private static readonly string[] NotePages =
        {
            "My dear Simon,\n\n" +
            "If you have descended this far beneath Mt. Holly, then you have already " +
            "proven yourself far more resourceful than our late lawyers gave you credit for.\n\n" +
            "Beyond these eight locks lie the chambers I fashioned after my eight months " +
            "abroad - one for each realm of the old maps. Within every chamber, resting " +
            "beside the postcards I once sent home, I left a small keepsake from my travels.",

            "Should you ever find the keys to open these doors, do not leave those " +
            "keepsakes gathering dust in the dark. Bring them upstairs to the Entrance Hall, " +
            "where I had a brass crescent set into the marble table to receive them.\n\n" +
            "You will find, as I did on the road, that not every souvenir of the Eight " +
            "Realms is merely for display.\n\n" +
            "    Your proud great-uncle,\n" +
            "    Herbert S. Sinclair"
        };

        private const string WaxSealResource = "BluePrinceExpansion.Props.herbert_wax_seal.obj";
        private bool _spawnedToday;
        private float _nextRetryAt;

        public void Initialize(HarmonyLib.Harmony harmony)
        {
#if DEBUG
            DebugTools.DebugInspectorRegistry.RegisterDocument(
                "Herbert's Note (Inner Sanctum)",
                DocName,
                () => BuildDocument() != null && NativeDocumentHelper.OpenVirtualDocument(DocName, closeBlueprintMenuFirst: false),
                order: 180,
                sourceFile: "InnerSanctumHerbertNote.cs",
                sourceMethod: "BuildDocument");
#endif
        }

        public void OnNewDay(int dayNumber)
        {
            _spawnedToday = false;
            _nextRetryAt = Time.unscaledTime + 1.45f;
        }

        public void OnUpdate()
        {
            if (GridManager.Instance == null || _spawnedToday) return;
            if (Time.unscaledTime < _nextRetryAt) return;

            _nextRetryAt = Time.unscaledTime + 1.75f;
            try
            {
                TrySpawnDoorNote();
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[InnerSanctumHerbertNote] Spawn note: {ex.Message}");
            }
        }


        private static GameObject BuildDocument() =>
            NativeDocumentHelper.CreateMultiPageLetter(
                DocName,
                NotePages,
                magnifiedSecrets: null,
                magFov: 10.5f,
                includeLetterheadOnPage1: true,
                envelopeCoverText: "For Simon",
                hideEnvelopeStamp: true,
                preferredFontHint: "handwritten",
                fontSizeScale: 0.96f);

        private void TrySpawnDoorNote()
        {
            var ugRoot = ExpansionSceneCache.GetUndergroundRoot();
            if (ugRoot == null) return;

            // O(depth) inactive-safe lookup so we can pin the note right at day start while Entrance Hall is active!
            Transform doorQuads = ugRoot.transform.Find(DoorQuadsRelPath);
            if (doorQuads == null) return;

            var existing = doorQuads.Find(DocName);
            if (existing != null)
            {
                _spawnedToday = true;
                return;
            }

            // Build native 3D UI Document under /UI OVERLAY CAM/UI Documents/DOCUMENTS/
            var uiDoc = BuildDocument();
            if (uiDoc == null) return;

            // Spawn native 3D folded letter prop parented directly to the swinging door leaf (`Door Quads`)
            // so it moves cleanly with the door if unlocked in Act 2!
            var propGo = NativeDocumentHelper.SpawnTableLetterProp(
                DocName,
                doorQuads,
                Vector3.zero,
                Vector3.zero,
                coverLabel: "For Simon");
            if (propGo == null) return;

            // Orient cleanly in `Door Quads` LOCAL space so the note sits flush on the rotunda-facing wooden door
            // panel whether the Sanctum door is closed (Act 1) or swung open 90 deg (Act 2)!
            // Live-verified ground truth on `Sanctum Door - Orinda Aries/Door Quads`:
            //   Rounded Doorknob at local (1.13, -0.02, 0.09); recessed center panel at local (0.62, 0.28, 0.082).
            propGo.transform.localPosition = new Vector3(0.62f, 0.28f, 0.082f);
            propGo.transform.localRotation = Quaternion.Euler(90f, 0f, 3.5f);
            propGo.transform.localScale = new Vector3(0.11f, 0.11f, 0.11f);

            // Flatten cloned vanilla PAPER child (Entrance Letter has a 5.8 deg Z-tilt and -0.048 Y offset
            // that otherwise tilts one corner into the Sanctum door panel).
            var paperTf = propGo.transform.Find("PAPER");
            if (paperTf != null)
            {
                paperTf.localPosition = Vector3.zero;
                paperTf.localRotation = Quaternion.Euler(0f, 270f, 0f);
            }

            // Disable estate light probes on the physical envelope paper so it stays warm cream-white
            // against the dark blue-slate Inner Sanctum door instead of sampling dark underground probes!
            var propRenderers = propGo.GetComponentsInChildren<MeshRenderer>(true);
            for (int i = 0; i < propRenderers.Length; i++)
            {
                var mr = propRenderers[i];
                if (mr != null)
                {
                    mr.lightProbeUsage = LightProbeUsage.Off;
                    mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                }
            }

            // Hide the Entrance Letter's postal stamp on the physical door prop (we pin it with a crimson wax seal instead)
            for (int i = 0; i < propGo.transform.childCount; i++)
            {
                var ch = propGo.transform.GetChild(i);
                if (ch != null && ch.name != null && ch.name.IndexOf("Stamp", StringComparison.OrdinalIgnoreCase) >= 0)
                    ch.gameObject.SetActive(false);
            }

            // Add a small crimson wax seal / brass tack at the top edge pinning the letter to the Sanctum door
            AttachWaxSealPin(propGo.transform);

            _spawnedToday = true;
            ExpansionCore.DebugInfo($"[InnerSanctumHerbertNote] Pinned Baron Herbert's note onto Sanctum Door - Orinda Aries at {propGo.transform.position}.");
        }

        private static void AttachWaxSealPin(Transform noteProp)
        {
            if (noteProp == null) return;
            var master = TravelMementoDisplay.FindNativeMaterial(noteProp.root, "Bequest__MasterMaterial");
            var outline = TravelMementoDisplay.FindNativeMaterial(noteProp.root, "Outline");
            if (master == null) return;

            // Spawn sculpted embossed crimson Baron Sinclair 'S' wax seal via shared Bequest prop loader.
            // Note prop local +Z points down, so z = -0.66 pins the TOP-CENTER edge of the folded letter flush to the door!
            var seal = TravelMementoDisplay.SpawnSculptedPropLocal(
                "WaxSealPin",
                WaxSealResource,
                noteProp,
                new Vector3(0f, 0.020f, -0.66f),
                Quaternion.identity,
                master,
                outline,
                outlineThickness: 0.0045f,
                colliderSize: Vector3.zero,
                colliderCenter: Vector3.zero);
            if (seal == null) return;
            seal.transform.localScale = new Vector3(1.18f, 1.18f, 1.18f);

            // Match the folded letter prop's LightProbeUsage.Off so crimson wax stays vivid against dark stone rotunda
            var renderers = seal.GetComponentsInChildren<MeshRenderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var mr = renderers[i];
                if (mr == null) continue;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.lightProbeUsage = LightProbeUsage.Off;
                mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            }
        }
    }
}
