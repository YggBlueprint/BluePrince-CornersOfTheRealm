using System;
using BluePrinceFramework.Hosting;
using Il2Cpp;
using Il2CppTMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// Subtle, native-feeling Title Screen confirmation badge so returning players immediately
    /// know the expansion is active before starting or continuing a save.
    /// Clones `/MAIN MENU/VERSION LINE/Settings Text` (native VersicaSerif SDF, exact title-screen
    /// layer & scale) as a quiet muted line tucked directly below the version string.
    /// Zero per-frame searches once placed; automatically resets when returning to the Main Menu.
    /// </summary>
    internal sealed class TitleScreenConfirmation : IModModule, IMainMenuTick, IDayLifecycle
    {
        public string Id => "bp.expansion.title_screen_badge";
        public ModuleStage Stage => ModuleStage.UiAndRegistries;
        public int OrderInStage => 10;

        public void Initialize(IModContext ctx) { }
        public void OnDayStarted(int dayNumber) => Reset();
        public void OnSceneExited() => Reset();
        public void OnMainMenuUpdate() => TickMainMenu();
        private const string VersionLinePath = "/MAIN MENU/VERSION LINE";
        private const string MainMenuLayoutPath = "/MAIN MENU/MAINMENU LAYOUT";
        private const string BadgeObjectName = "CotR_TitleExpansionBadge";
        private const string BadgeCopy = "CORNERS OF THE REALM";
        // Live-verified world position (with zeroed TMP margins & Center alignment) centered beneath the bottom rule under QUIT GAME
        private static readonly Vector3 BadgeWorldPos = new Vector3(-0.299f, 0.77f, -9.22f);

        private static GameObject _badgeGo;
        private static float _nextCheckAt;

        public static void Reset()
        {
            _badgeGo = null;
            _nextCheckAt = 0f;
        }

        public static void TickMainMenu()
        {
            try
            {
                if (_badgeGo != null) return;

                float now = Time.unscaledTime;
                if (now < _nextCheckAt) return;
                _nextCheckAt = now + 0.85f;

                var versionLine = GameObject.Find(VersionLinePath);
                var menuLayout = GameObject.Find(MainMenuLayoutPath);
                if (versionLine == null || menuLayout == null) return;

                var existing = menuLayout.transform.Find(BadgeObjectName);
                if (existing != null)
                {
                    _badgeGo = existing.gameObject;
                    return;
                }

                // Prefer cloning Settings Text (native VersicaSerif SDF, ALL-CAPS safe)
                Transform templateTf = versionLine.transform.Find("Settings Text");
                if (templateTf == null)
                {
                    for (int i = 0; i < versionLine.transform.childCount; i++)
                    {
                        var ch = versionLine.transform.GetChild(i);
                        if (ch != null && ch.GetComponent<TMP_Text>() != null)
                        {
                            templateTf = ch;
                            break;
                        }
                    }
                }
                if (templateTf == null) return;

                // Clone under versionLine first so it inherits exact VersicaSerif SDF world scale (~0.0776),
                // then reparent to MAINMENU LAYOUT (worldPositionStays = true) so it hides cleanly in Settings/Profiles!
                var clone = Object.Instantiate(templateTf.gameObject, versionLine.transform, false);
                clone.name = BadgeObjectName;
                clone.SetActive(true);
                clone.transform.SetParent(menuLayout.transform, true);

                // Strip any PlayMakerFSMs from the cloned template so it never overwrites our text
                var fsms = clone.GetComponents<PlayMakerFSM>();
                for (int i = 0; i < fsms.Length; i++)
                    Object.Destroy(fsms[i]);

                // Remove any fallback submeshes left over from the original text
                for (int i = clone.transform.childCount - 1; i >= 0; i--)
                    Object.Destroy(clone.transform.GetChild(i).gameObject);

                var tmp = clone.GetComponent<TMP_Text>();
                if (tmp != null)
                {
                    tmp.text = BadgeCopy;
                    tmp.fontSize = Mathf.Max(1.8f, tmp.fontSize * 0.78f);
                    tmp.characterSpacing = Mathf.Max(tmp.characterSpacing, 6f);
                    tmp.alignment = TextAlignmentOptions.Center;
                    tmp.enableWordWrapping = false;
                    tmp.margin = Vector4.zero;
                    // Quiet translucent ivory-blueprint tint that blends effortlessly into the title screen
                    tmp.color = new Color(0.76f, 0.85f, 0.96f, 0.62f);
                    tmp.ForceMeshUpdate();
                }

                float targetCenterX = ResolveMenuCenterX(menuLayout.transform);
                clone.transform.position = new Vector3(targetCenterX, BadgeWorldPos.y, BadgeWorldPos.z);

                // Align the actual rendered glyph mesh center to targetCenterX so RectTransform
                // pivot offsets or characterSpacing never skew the subtitle off-center.
                if (tmp != null)
                    tmp.ForceMeshUpdate();
                var badgeRenderer = clone.GetComponent<Renderer>();
                if (badgeRenderer != null && badgeRenderer.bounds.size.x > 0.001f)
                {
                    float deltaX = targetCenterX - badgeRenderer.bounds.center.x;
                    clone.transform.position = new Vector3(
                        clone.transform.position.x + deltaX,
                        BadgeWorldPos.y,
                        BadgeWorldPos.z);
                }

                _badgeGo = clone;
                ExpansionCore.DebugInfo($"[TitleScreenConfirmation] Mounted subtle expansion line on Main Menu (centerX={targetCenterX:F3}, finalX={clone.transform.position.x:F3}).");
            }
            catch (Exception ex)
            {
                ExpansionCore.DebugInfo($"[TitleScreenConfirmation] Note: {ex.Message}");
                _nextCheckAt = Time.unscaledTime + 2.5f;
            }
        }

        private static float ResolveMenuCenterX(Transform menuLayout)
        {
            // Derive the exact world center X of the Main Menu button column from its TMP text box
            // (buttons use a 0-sized RectTransform with asymmetric TMP margins), falling back to BadgeWorldPos.x.
            string[] anchorPaths =
            {
                "Quit Click/QUIT TEXT",
                "Settings Click/SETTINGS TEXT",
                "Continue Click/CONTINUE TEXT"
            };

            for (int i = 0; i < anchorPaths.Length; i++)
            {
                var anchor = menuLayout.Find(anchorPaths[i]);
                if (anchor == null || !anchor.gameObject.activeInHierarchy) continue;

                var anchorTmp = anchor.GetComponent<TMP_Text>();
                if (anchorTmp != null)
                {
                    Vector4 m = anchorTmp.margin;
                    float localCenterX = (m.x - m.z) * 0.5f;
                    return anchor.TransformPoint(new Vector3(localCenterX, 0f, 0f)).x;
                }
            }

            return BadgeWorldPos.x;
        }
    }
}
