using System;
using System.Reflection;
using BluePrinceRooms;
using Il2Cpp;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// Places a native 3D Mt. Holly Blue Letter from Lady Auravei on the executive desk inside
    /// the base game's Atelier Room 46
    /// (<c>/Standalone Rooms/Standard Room Spwn/ATELIER/Junction279/B-house/46 - Room 46 - bxxxxx</c>).
    ///
    /// Uses the identical 3D Blue Envelope world prop and opened 3D Blue Envelope document rig as
    /// the Belvedere Blue Letter, featuring Auravei's Furnace puzzle hint and a hand-inked
    /// canonical Rogue Moon drawing as the letter's footer.
    /// </summary>
    public sealed class AtelierRoom46BlueLetter : IExpansionModule
    {
        public string Name => "Atelier Room 46 Auravei Blue Letter";
        public int Priority => 66;

        public const string DocName = "CotR_Atelier46_AuraveiBlueLetter - doc";

        private const string StandaloneRootName = "Standalone Rooms";
        private const string AtelierRelPath = "Standard Room Spwn/ATELIER";
        private const string JunctionRelPath = "Standard Room Spwn/ATELIER/Junction279";
        private const string BHouseRelPath = "Standard Room Spwn/ATELIER/Junction279/B-house";
        private const string Room46RelPath = "Standard Room Spwn/ATELIER/Junction279/B-house/46 - Room 46 - bxxxxx";
        private const string Room46GameplayRelPath = Room46RelPath + "/_GAMEPLAY";

        private const string FooterTextureRes = "BluePrinceExpansion.Props.auravei_rogue_moon_footer.png";

        // Identical Mt. Holly Blue envelope color & deep navy ink to Belvedere's Blue Letter
        private static readonly Color BlueEnvelopeColor = new Color(0.14f, 0.28f, 0.56f, 1f);
        private static readonly Color AuraveiInkColor = new Color(0.10f, 0.14f, 0.26f, 0.96f);

        // Live-verified dead-center on Atelier Room 46's executive desk blotter, flush with the
        // tabletop and well clear of the Blue Mora Jai Box `46` (X=1.407), inkwell/books, and `DESK DRAWER`.
        private static readonly Vector3 DeskLocalPos = new Vector3(2.30f, -0.314f, -1.03f);
        private static readonly Vector3 DeskLocalEuler = new Vector3(0f, 174f, 0f);

        private static readonly string[] LetterPages =
        {
            "To my true inheritor\n\n" +
            "Journey before destination. Remember the path that led you to this room - " +
            "and the wrong-hued paths vying for your search.\n\n" +
            "Step into my gallery and re-arrange your paths to fit my titles.\n\n" + 
            "If you don't already have it, you'll need the key entrusted in my late gardener's care. " +
            "Remember my warnings as you traverse his maze.\n\n" +
            "<align=\"right\">- Baroness Auravei   </align>"
        };

        private static Texture2D _cachedFooterTex;

        private bool _spawnedToday;
        private float _nextRetryAt;

        public void Initialize(HarmonyLib.Harmony harmony)
        {
#if DEBUG
            DebugTools.DebugInspectorRegistry.RegisterDocument(
                "Auravei Blue Letter (Room 46 Atelier)",
                DocName,
                () => BuildDocument() != null && NativeDocumentHelper.OpenVirtualDocument(DocName, closeBlueprintMenuFirst: false),
                order: 160,
                sourceFile: "AtelierRoom46BlueLetter.cs",
                sourceMethod: "BuildDocument");
#endif
        }

        public void OnNewDay(int dayNumber)
        {
            _spawnedToday = false;
            _nextRetryAt = Time.unscaledTime + 1.83f;
        }

        public void OnUpdate()
        {
            if (GridManager.Instance == null || _spawnedToday) return;
            if (Time.unscaledTime < _nextRetryAt) return;

            _nextRetryAt = Time.unscaledTime + 2.17f;
            try
            {
                TrySpawnAtelierBlueLetter();
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[AtelierRoom46BlueLetter] Spawn note: {ex.Message}");
            }
        }

        private static GameObject FindStandaloneRoomsRoot()
        {
            var go = GameObject.Find("/" + StandaloneRootName);
            if (go != null) return go;

            // Inactive-safe O(roots) fallback (never scans scene with FindObjectsOfTypeAll)
            var scene = SceneManager.GetActiveScene();
            if (!scene.IsValid()) return null;
            var roots = scene.GetRootGameObjects();
            for (int i = 0; i < roots.Length; i++)
            {
                var r = roots[i];
                if (r != null && string.Equals(r.name, StandaloneRootName, StringComparison.Ordinal))
                    return r;
            }
            return null;
        }

        private static GameObject BuildDocument()
        {
            var footerTex = GetOrLoadRogueMoonFooterTexture();
            Texture2D[] pageFooters = footerTex != null ? new[] { footerTex } : null;

            return NativeDocumentHelper.CreateColoredLetter(
                uniqueDocName: DocName,
                envelopeTint: BlueEnvelopeColor,
                envelopeCoverText: null,
                pageBodies: LetterPages,
                magnifiedSecrets: null,
                preferredFontHint: "handwritten",
                fontSizeScale: 0.94f,
                inkColor: AuraveiInkColor,
                magFov: 10.0f,
                pageFooterIllustrations: pageFooters,
                footerLocalZ: 0.88f,
                footerLocalHeight: 0.62f);
        }

        private static Texture2D GetOrLoadRogueMoonFooterTexture()
        {
            if (_cachedFooterTex != null) return _cachedFooterTex;

            _cachedFooterTex = BluePrinceFramework.Assets.EmbeddedAssetLoader.LoadTexture(
                Assembly.GetExecutingAssembly(),
                FooterTextureRes,
                mipChain: false,
                FilterMode.Bilinear,
                TextureWrapMode.Clamp);

            if (_cachedFooterTex != null)
            {
                _cachedFooterTex.name = "CotR_AuraveiRogueMoonFooterTex";
                _cachedFooterTex.hideFlags = HideFlags.DontUnloadUnusedAsset;
            }
            else
            {
                ExpansionCore.Log.Warning($"[AtelierRoom46BlueLetter] Missing footer texture '{FooterTextureRes}'.");
            }
            return _cachedFooterTex;
        }

        private void TrySpawnAtelierBlueLetter()
        {
            var standaloneRoot = FindStandaloneRoomsRoot();
            if (standaloneRoot == null) return;

            // O(depth) inactive-safe lookup so Atelier Room 46 is populated cleanly even before
            // the player enters the Atelier or opens the Moon Door.
            Transform gameplayTf = standaloneRoot.transform.Find(Room46GameplayRelPath);
            if (gameplayTf == null) return;

            var existing = gameplayTf.Find(DocName);
            if (existing != null)
            {
                _spawnedToday = true;
                return;
            }

            var uiDoc = BuildDocument();
            if (uiDoc == null) return;

            // Spawn the exact same 3D Blue Envelope prop as the Belvedere Gazebo letter
            // (Layer 10 mesh + disabled estate light probes so it renders cleanly inside Atelier's B-house)
            var propGo = NativeDocumentHelper.SpawnColoredEnvelopeProp(
                uniqueDocName: DocName,
                parent: gameplayTf,
                localPos: DeskLocalPos,
                localEuler: DeskLocalEuler,
                envelopeTint: BlueEnvelopeColor,
                uniformScale: 0.80f,
                disableLightProbes: true,
                meshLayerOverride: 10);
            if (propGo == null) return;

            // Tight envelope-only fill light on Layer 10 (Clickable) so the Mt. Holly Blue linen
            // envelope reads richly on Atelier Room 46's blueprint desk without reaching DESK DRAWER (~1.05m away).
            var fillGo = new GameObject("CotR_BlueEnvelopeFillLight");
            fillGo.transform.SetParent(propGo.transform, false);
            fillGo.transform.localPosition = new Vector3(0f, 0.28f, 0f);
            var fillLight = fillGo.AddComponent<Light>();
            fillLight.type = LightType.Point;
            fillLight.color = new Color(0.86f, 0.92f, 1.0f, 1f);
            fillLight.intensity = 0.85f;
            fillLight.range = 0.62f;
            fillLight.shadows = LightShadows.None;
            fillLight.cullingMask = 1 << 10;

            _spawnedToday = true;
            ExpansionCore.DebugInfo($"[AtelierRoom46BlueLetter] Placed Auravei's Blue Letter on Atelier Room 46 desk at {propGo.transform.position}.");
        }

        // --------------------------------------------------------------------
        // Live QA Debug Helpers (callable via debug tooling `invoke_static`)
        // --------------------------------------------------------------------

#if DEBUG
        public static string DebugWarpToAtelierRoom46()
        {
            var standaloneRoot = FindStandaloneRoomsRoot();
            if (standaloneRoot == null) return "ERR: /Standalone Rooms not found";

            standaloneRoot.SetActive(true);
            var atelier = standaloneRoot.transform.Find(AtelierRelPath);
            if (atelier != null) atelier.gameObject.SetActive(true);
            var junction = standaloneRoot.transform.Find(JunctionRelPath);
            if (junction != null) junction.gameObject.SetActive(true);
            var bhouse = standaloneRoot.transform.Find(BHouseRelPath);
            if (bhouse != null) bhouse.gameObject.SetActive(true);
            // Trigger Atelier Addressables + swap vanilla secret wall so Atelier Room 46 stays active
            var trigAtelier = GameObject.Find("/Addressables Triggers")?.transform.Find("Trigger Atelier");
            if (trigAtelier != null) trigAtelier.gameObject.SetActive(true);
            var nonSecret = bhouse != null ? bhouse.Find("BHallways/BHallways_7/10_3_Floor_5/NON-SECRET WALL") : null;
            if (nonSecret != null) nonSecret.gameObject.SetActive(false);
            var secretWall = bhouse != null ? bhouse.Find("BHallways/BHallways_7/10_3_Floor_5/SECRET WALL") : null;
            if (secretWall != null) secretWall.gameObject.SetActive(true);

            var room46 = standaloneRoot.transform.Find(Room46RelPath);
            if (room46 == null) return "ERR: Atelier Room 46 not found";
            room46.gameObject.SetActive(true);

            // Disable 40 - furnace - B visuals/gameplay which share local (59, 0, 101) until Room 46 replaces it
            var furnaceB = bhouse != null ? bhouse.Find("40 - furnace - B") : null;
            if (furnaceB != null) furnaceB.gameObject.SetActive(false);

            Physics.SyncTransforms();

            var gameplayTf = room46.Find("_GAMEPLAY");
            var letterTf = gameplayTf != null ? gameplayTf.Find(DocName) : null;

            var player = ExpansionSceneCache.GetPlayerObject();
            if (player == null) return "ERR: Player not found";

            var fpc = player.GetComponent<FirstPersonController>();
            var cc = player.GetComponent<CharacterController>();
            if (fpc != null)
            {
                fpc.EnableYCheck = false;
                fpc.enabled = false;
            }
            if (cc != null) cc.enabled = false;

            // Stand in front of the executive desk (-Z side in _GAMEPLAY local space) looking toward the Blue Letter
            Vector3 targetWorld = letterTf != null
                ? letterTf.position
                : (gameplayTf != null ? gameplayTf.TransformPoint(DeskLocalPos) : room46.position);
            Vector3 standLocal = new Vector3(2.10f, -0.55f, -2.05f);
            Vector3 standWorld = gameplayTf != null ? gameplayTf.TransformPoint(standLocal) : (targetWorld + Vector3.back * 1.1f);

            float halfH = cc != null ? cc.height * 0.5f : 0.9f;
            float floorY = room46.position.y;
            bool hitFloor = Physics.Raycast(new Vector3(standWorld.x, floorY + 1.5f, standWorld.z), Vector3.down, out var hit, 4f);
            if (hitFloor)
                floorY = hit.point.y;
            standWorld.y = floorY + halfH + 0.05f;

            Vector3 lookDir = targetWorld - standWorld;
            lookDir.y = 0f;
            float yaw = lookDir.sqrMagnitude > 0.001f ? Quaternion.LookRotation(lookDir.normalized, Vector3.up).eulerAngles.y : 0f;

            player.transform.position = standWorld;
            player.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            Physics.SyncTransforms();

            var cam = ExpansionSceneCache.GetPlayerCamera();
            if (fpc != null && cam != null)
            {
                cam.transform.localRotation = Quaternion.Euler(22f, 0f, 0f);
                fpc.m_MouseLook?.Init(player.transform, cam.transform);
            }

            if (cc != null) cc.enabled = true;
            if (fpc != null) fpc.enabled = hitFloor;

            return $"OK warped to Atelier Room 46 at {standWorld} (hitFloor={hitFloor}, floorY={floorY:F2}, letterPresent={letterTf != null}, letterWorld={(letterTf != null ? letterTf.position.ToString() : "null")})";
        }

        public static string DebugOpenAuraveiBlueLetter()
        {
            var standaloneRoot = FindStandaloneRoomsRoot();
            var gameplayTf = standaloneRoot != null ? standaloneRoot.transform.Find(Room46GameplayRelPath) : null;
            var letterTf = gameplayTf != null ? gameplayTf.Find(DocName) : null;
            if (letterTf != null && NativeDocumentHelper.OpenDocument(letterTf.gameObject))
                return $"OK opened via world prop (docOpen={NativeDocumentHelper.IsDocumentOpen()})";

            bool ok = NativeDocumentHelper.OpenVirtualDocument(DocName, closeBlueprintMenuFirst: true);
            return ok
                ? $"OK opened virtually (docOpen={NativeDocumentHelper.IsDocumentOpen()})"
                : "ERR: could not open Auravei Blue Letter";
        }
#endif
    }
}
