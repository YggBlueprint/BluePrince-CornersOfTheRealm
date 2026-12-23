using System;
using BluePrinceRooms;
using Il2Cpp;
using UnityEngine;
using UnityEngine.Rendering;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// Places a native 3D letter from Baron Herbert S. Sinclair inside the otherwise-empty
    /// Black Parlor Box ("THERE IS NO END TO THIS JOURNEY") at the end of Act 4's Secret Tunnel
    /// (`DRIVE TUNNEL 3/ROOM 8/blue GAME/ParlorBox Black/Parlor Box/black prize`).
    ///
    /// Parented directly under vanilla's inactive `black prize` container so it remains hidden
    /// while the box is locked, appears automatically when the vanilla Keyhole FSM unlocks the
    /// black box, and bridges Act 4 cleanly toward Act 5's Rank-8 Blue Memos (Wine Cellar,
    /// Mechanarium, Vault, and Throne of the Blue Prince), the Family Core, and the Family Vault.
    /// </summary>
    public sealed class TunnelBlackBoxLetter : IExpansionModule
    {
        public string Name => "Tunnel Black Box Herbert Letter";
        public int Priority => 66;

        public const string DocName = "CotR_TunnelBlackBox_HerbertLetter - doc";

        private const string DriveTunnelRelPath =
            "SOUTH SECTOR/_CLIFF AREA/_CLIFF TO CULL/DRIVE TUNNEL";
        private const string DriveTunnel3RelPath =
            "SOUTH SECTOR/_CLIFF AREA/_CLIFF TO CULL/DRIVE TUNNEL/BAKE LAYERS/L16  cast recieve/DRIVE TUNNEL 3";
        private const string BlackBoxRelPath =
            "SOUTH SECTOR/_CLIFF AREA/_CLIFF TO CULL/DRIVE TUNNEL/BAKE LAYERS/L16  cast recieve/DRIVE TUNNEL 3/ROOM 8/blue GAME/ParlorBox Black";
        private const string BlackPrizeRelPath =
            "SOUTH SECTOR/_CLIFF AREA/_CLIFF TO CULL/DRIVE TUNNEL/BAKE LAYERS/L16  cast recieve/DRIVE TUNNEL 3/ROOM 8/blue GAME/ParlorBox Black/Parlor Box/black prize";

        private const string WaxSealResource = "BluePrinceExpansion.Props.herbert_wax_seal.obj";

        private static readonly string[] LetterPages =
        {
            "My dear Simon,\n\n" +
            "You chose the black box, and with it the spiral etched above your head. " +
            "I had hoped the blue box would offer you a quiet ending - yet I suppose you " +
            "share more of your grandfather's stubbornness than I care to admit.\n\n" +
            "If you truly refuse to stop here, then I owe you a candid warning about the " +
            "one secret of Mt. Holly I could never bear to leave in plain sight.",

            "Years ago, our mother - Baroness Auravei - fashioned a hidden puzzle and " +
            "bequeathed it to my younger brother, Simon. Unlike my little parlor games, " +
            "her design was merciless. Month after month, he combed through her blueprints " +
            "and letters chasing an unbroken cipher, until the obsession hollowed him out " +
            "and nearly drove him mad.\n\n" +
            "After he died, I took up his burden for nearly thirty years, and at last " +
            "locked what remained away inside the Family Vault.",

            "Should you still insist on following where my brother fell, the trail survives " +
            "only in the Blue Memos set upon the eighth rank - within the Wine Cellar, the " +
            "Mechanarium, the Vault itself, and the Throne of the Blue Prince. Together they " +
            "speak of the Family Core and how the Family Vault may be opened.\n\n" +
            "Think carefully before you stir that dust, my boy. Not every door asks to be " +
            "opened, and some secrets are far better left unstirred.\n\n" +
            "    Your very proud great-uncle,\n" +
            "    Herbert S. Sinclair"
        };

        private bool _spawnedToday;
        private float _nextRetryAt;

        public void Initialize(HarmonyLib.Harmony harmony)
        {
#if DEBUG
            DebugTools.DebugInspectorRegistry.RegisterDocument(
                "Herbert's Black Box Letter (Drive Tunnel)",
                DocName,
                () => BuildDocument() != null && NativeDocumentHelper.OpenVirtualDocument(DocName, closeBlueprintMenuFirst: false),
                order: 185,
                sourceFile: "TunnelBlackBoxLetter.cs",
                sourceMethod: "BuildDocument");
#endif
        }

        public void OnNewDay(int dayNumber)
        {
            _spawnedToday = false;
            _nextRetryAt = Time.unscaledTime + 1.67f;
        }

        public void OnUpdate()
        {
            if (GridManager.Instance == null || _spawnedToday) return;
            if (Time.unscaledTime < _nextRetryAt) return;

            _nextRetryAt = Time.unscaledTime + 1.93f;
            try
            {
                TrySpawnTunnelLetter();
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[TunnelBlackBoxLetter] Spawn note: {ex.Message}");
            }
        }


        private static GameObject BuildDocument() =>
            NativeDocumentHelper.CreateMultiPageLetter(
                DocName,
                LetterPages,
                magnifiedSecrets: null,
                magFov: 10.5f,
                includeLetterheadOnPage1: true,
                envelopeCoverText: "For Simon",
                hideEnvelopeStamp: true,
                preferredFontHint: "handwritten",
                fontSizeScale: 0.94f);

        private void TrySpawnTunnelLetter()
        {
            var terrainRoot = ExpansionSceneCache.GetTerrainRoot();
            if (terrainRoot == null) return;

            // O(depth) inactive-safe lookup so we populate `black prize` once at day start
            // before the player ever descends into DRIVE TUNNEL 3.
            Transform blackPrize = terrainRoot.transform.Find(BlackPrizeRelPath);
            if (blackPrize == null) return;

            var existing = blackPrize.Find(DocName);
            if (existing != null)
            {
                _spawnedToday = true;
                return;
            }

            // Build native 3D UI Document under /UI OVERLAY CAM/UI Documents/DOCUMENTS/
            var uiDoc = BuildDocument();
            if (uiDoc == null) return;

            // Spawn folded letter prop directly under `black prize` (which starts inactive and is
            // activated by ParlorBox Black/Parlor Box/Keyhole FSM State 7 when unlocked).
            var propGo = NativeDocumentHelper.SpawnTableLetterProp(
                DocName,
                blackPrize,
                Vector3.zero,
                Vector3.zero,
                coverLabel: "For Simon");
            if (propGo == null) return;

            // Sit flat and centered inside the black parlor box cavity (live-verified against
            // Parlor Box mesh bounds Y in [-8.791, -8.632], interior wooden floor at localY ~ 0.072).
            // PAPER inside ENTRANCE LETTER already has localEuler Y=270, so localRotation (0, 4, 0)
            // aligns the long axis along the wider box width with "For Simon" right-side-up.
            propGo.transform.localPosition = new Vector3(0.0f, 0.076f, 0.008f);
            propGo.transform.localRotation = Quaternion.Euler(0f, 4f, 0f);
            propGo.transform.localScale = new Vector3(0.092f, 0.092f, 0.086f);

            // Flatten cloned vanilla PAPER child (Entrance Letter has a 5.8 deg Z-tilt and -0.048 Y offset
            // that otherwise tilts one edge into the ParlorBox interior floor).
            var paperTf = propGo.transform.Find("PAPER");
            if (paperTf != null)
            {
                paperTf.localPosition = Vector3.zero;
                paperTf.localRotation = Quaternion.Euler(0f, 270f, 0f);
            }

            // Ensure the clickable BoxCollider fits snugly inside the open box cavity without
            // poking through the closed lid or front keyhole.
            var col = propGo.GetComponent<BoxCollider>();
            if (col == null)
                col = propGo.AddComponent<BoxCollider>();
            col.isTrigger = true;
            col.center = new Vector3(0f, 0.02f, 0f);
            col.size = new Vector3(1.25f, 0.45f, 2.25f);

            // Disable estate light probes so the cream stationery contrasts crisply inside the
            // dark black box under ROOM 8's moody overhead lights.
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

            // Hide the Entrance Letter's postal stamp (personal unmailed letter sealed with wax instead)
            for (int i = 0; i < propGo.transform.childCount; i++)
            {
                var ch = propGo.transform.GetChild(i);
                if (ch != null && ch.name != null && ch.name.IndexOf("Stamp", StringComparison.OrdinalIgnoreCase) >= 0)
                    ch.gameObject.SetActive(false);
            }

            AttachWaxSeal(propGo.transform);

            _spawnedToday = true;
            ExpansionCore.DebugInfo($"[TunnelBlackBoxLetter] Placed Baron Herbert's letter inside Tunnel ParlorBox Black (`black prize`) at {propGo.transform.position}.");
        }

        private static void AttachWaxSeal(Transform noteProp)
        {
            if (noteProp == null) return;
            var master = TravelMementoDisplay.FindNativeMaterial(noteProp.root, "Bequest__MasterMaterial");
            var outline = TravelMementoDisplay.FindNativeMaterial(noteProp.root, "Outline");
            if (master == null) return;

            var seal = TravelMementoDisplay.SpawnSculptedPropLocal(
                "WaxSeal",
                WaxSealResource,
                noteProp,
                new Vector3(0f, 0.018f, -0.58f),
                Quaternion.identity,
                master,
                outline,
                outlineThickness: 0.0045f,
                colliderSize: Vector3.zero,
                colliderCenter: Vector3.zero);
            if (seal == null) return;
            seal.transform.localScale = new Vector3(1.12f, 1.12f, 1.12f);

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

        // --------------------------------------------------------------------
        // Live QA Debug Helpers (callable via debug tooling `invoke_static`)
        // --------------------------------------------------------------------

#if DEBUG
        /// <summary>
        /// Activates `DRIVE TUNNEL` + `DRIVE TUNNEL 3` and safely teleports the player into
        /// `ROOM 8` facing the three end-of-tunnel Parlor boxes for live visual verification.
        /// </summary>
        public static string DebugWarpToTunnelBlueGame()
        {
            var terrain = ExpansionSceneCache.GetTerrainRoot();
            if (terrain == null) return "ERR: /TERRAIN not found";

            terrain.SetActive(true);
            var south = terrain.transform.Find("SOUTH SECTOR");
            if (south != null) south.gameObject.SetActive(true);
            var cliff = terrain.transform.Find("SOUTH SECTOR/_CLIFF AREA");
            if (cliff != null) cliff.gameObject.SetActive(true);
            var cliffCull = terrain.transform.Find("SOUTH SECTOR/_CLIFF AREA/_CLIFF TO CULL");
            if (cliffCull != null) cliffCull.gameObject.SetActive(true);
            var driveTunnel = terrain.transform.Find(DriveTunnelRelPath);
            if (driveTunnel != null) driveTunnel.gameObject.SetActive(true);
            var driveTunnel3 = terrain.transform.Find(DriveTunnel3RelPath);
            if (driveTunnel3 != null) driveTunnel3.gameObject.SetActive(true);

            var blackBox = terrain.transform.Find(BlackBoxRelPath);
            if (blackBox == null) return "ERR: ParlorBox Black not found";

            var player = ExpansionSceneCache.GetPlayerObject();
            if (player == null) return "ERR: Player not found";

            var gm = GridManager.Instance;
            if (gm != null)
                gm.CurrentState = GridState.ALL_OFF;

            var fpc = player.GetComponent<FirstPersonController>();
            var cc = player.GetComponent<CharacterController>();
            if (fpc != null)
            {
                fpc.EnableYCheck = false;
                fpc.enabled = false;
            }
            if (cc != null) cc.enabled = false;

            // Stand ~0.85m west of ParlorBox Black on `DRIVE TUNNEL end piece` floor (verified floorY ~ -9.72).
            Vector3 boxPos = blackBox.position;
            float halfH = cc != null ? cc.height * 0.5f : 0.9f;
            Vector3 standPos = new Vector3(boxPos.x - 0.85f, -9.72f + halfH + 0.05f, boxPos.z);
            bool hitFloor = Physics.Raycast(new Vector3(standPos.x, boxPos.y + 0.5f, standPos.z), Vector3.down, out var hit, 4f);
            if (hitFloor)
                standPos.y = hit.point.y + halfH + 0.05f;

            player.transform.position = standPos;
            player.transform.rotation = Quaternion.Euler(0f, 90f, 0f);

            if (cc != null) cc.enabled = true;
            if (fpc != null) fpc.enabled = hitFloor;

            var prizeTf = terrain.transform.Find(BlackPrizeRelPath);
            bool hasLetter = prizeTf != null && prizeTf.Find(DocName) != null;
            return $"OK warped to {standPos} facing ParlorBox Black at {boxPos} (letterPresent={hasLetter}, blackPrizeActive={prizeTf != null && prizeTf.gameObject.activeSelf})";
        }

        /// <summary>
        /// Triggers the vanilla `ParlorBox Black` open sequence (activates `black prize` and
        /// swings `Parlor Box Black Lid` open via its native FSM) for live E2E verification.
        /// </summary>
        public static string DebugOpenBlackBox()
        {
            var terrain = ExpansionSceneCache.GetTerrainRoot();
            if (terrain == null) return "ERR: /TERRAIN not found";

            var prizeTf = terrain.transform.Find(BlackPrizeRelPath);
            if (prizeTf == null) return "ERR: black prize not found";

            prizeTf.gameObject.SetActive(true);

            var lidBlockerTf = terrain.transform.Find(
                BlackBoxRelPath + "/Parlor Box Black Lid/Lid Collider - Click blocker (2)");
            var lidFsm = lidBlockerTf != null ? lidBlockerTf.GetComponent<PlayMakerFSM>() : null;
            if (lidFsm != null)
                lidFsm.SendEvent("activate");

            var letterTf = prizeTf.Find(DocName);
            return $"OK blackPrizeActive={prizeTf.gameObject.activeInHierarchy}, lidFsm={(lidFsm != null)}, letterActive={(letterTf != null && letterTf.gameObject.activeInHierarchy)}, letterPos={(letterTf != null ? letterTf.position.ToString() : "null")}";
        }
#endif
    }
}
