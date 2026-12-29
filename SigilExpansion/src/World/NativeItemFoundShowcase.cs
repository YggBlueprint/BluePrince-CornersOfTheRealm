using System;
using System.Collections.Generic;
using BluePrinceFramework.Interaction;
using BluePrinceFramework.UI;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using Il2CppTMPro;
using UnityEngine;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// Reusable native 3D "You Found" Item Pickup Showcase for ANY custom Blue Prince item
    /// (standard Blueprint Inventory items, keys, tools, shop artifacts, or dedicated-slot relics/mementos).
    ///
    /// Clones `/UI OVERLAY CAM/You Found Text/You Found Compass`, strips vanilla PlayMakerFSMs,
    /// resets the Compass-specific Item Anchor transform, zeros inherited TMP margins, frames the 3D
    /// item in the left third with a key spotlight + lower-left fill light, renders native 4-tier
    /// typography on the right (`You Found` graphic + `dArchitect SDF` + `VersicaSerif SDF` + `Versica SDF`),
    /// plays vanilla pickup audio, freezes/unfreezes FPS cleanly, and keeps the live 3D room visible.
    /// </summary>
    public static class NativeItemFoundShowcase
    {
        private const string YouFoundRootPath = "/UI OVERLAY CAM/You Found Text";
        private const string TemplateName = "You Found Compass";
        private const string MenuLockOwnerKey = "NativeItemFoundShowcase";
        public const int ShowcaseLayer = 5; // UI layer (rendered by UI OVERLAY CAM, matches COMPASS & OUT_Compass)

        // Cached cloned rig & scene references (invalidated on New Day)
        private static GameObject _rigRoot;
        private static Transform _spinPivot;
        private static GameObject _activeItemGo;
        private static Light _spotlight;
        private static AudioSource _audioSource;

        private static TMP_Text _tmpKicker;
        private static TMP_Text _tmpTitle;
        private static TMP_Text _tmpDesc;
        private static Renderer _youFoundGraphicRenderer;
        private static Material _youFoundGraphicMat;
        private static Color _youFoundBaseColor = Color.white;

        private static Vector3 _rigBaseLocalPos = new Vector3(3.67f, 0f, 7.94f);
        private static Vector3 _pivotBaseLocalScale = Vector3.one;
        private static Vector3 _pivotBaseLocalPos = Vector3.zero;

        // Vanilla You Found Shovel / You Found Compass timing parity (verified in level2):
        //   State 1: Wait(0.5s) input lockout
        //   State 2: Wait indefinitely for dismiss input (no auto-dismiss)
        //   State 4: iTweenMoveTo Y = -13.82 over 1.0s (easeInBack), then UnFreeze + deactivate
        private const float VanillaMinDismissTime = 0.50f;
        private const float VanillaCloseDuration = 1.00f;
        private const float VanillaDismissDropY = -13.82f;

        // Cached vanilla AudioClips (resolved once per session on first pickup)
        private static bool _audioSearched;
        private static AudioClip _clipDiscovery;
        private static AudioClip _clipQuickPickup;
        private static AudioClip _clipSoftClick;

        // Active playback state
        private static bool _active;
        private static bool _closing;
        private static float _elapsed;
        private static float _closeElapsed;
        private static float _minDismissTime;
        private static float _baseSpinYaw;
        private static float _baseSpinPitch = -14f;
        private static bool _previewHold;

        // Player freeze state
        private static FirstPersonController _frozenFps;
        private static bool _prevCanMove;
        private static bool _prevCanRotate;
        private static bool _fpsFrozenByUs;

        public static bool IsActive => _active;

#if DEBUG
        public static void DebugForceClose()
        {
            if (_active || _fpsFrozenByUs)
                ForceFinishImmediate();
        }
#endif

        public static void Reset()
        {
            if (_active || _fpsFrozenByUs)
                ForceFinishImmediate();

            if (_activeItemGo != null)
            {
                Object.Destroy(_activeItemGo);
                _activeItemGo = null;
            }
            if (_rigRoot != null)
            {
                Object.Destroy(_rigRoot);
                _rigRoot = null;
            }
            _spinPivot = null;
            _spotlight = null;
            _audioSource = null;
            _tmpKicker = null;
            _tmpTitle = null;
            _tmpDesc = null;
            _youFoundGraphicRenderer = null;
            _youFoundGraphicMat = null;
            _active = false;
            _closing = false;
            _frozenFps = null;
            _fpsFrozenByUs = false;
        }

        /// <summary>
        /// Triggers the native 3D spinning "You Found" showcase for any embedded OBJ prop resource
        /// (with paired `*_tex.png` diffuse atlas, tiled UV2 brushwork, crystal glass, and crisp outline).
        /// </summary>
        public static bool ShowEmbeddedProp(
            string objResourceName,
            string kicker,
            string titleRich,
            string description,
            float pitchDeg = -14f,
            bool isFirstDiscovery = true,
            float targetExtent = 0.145f,
            float outlineThickness = 0.0011f,
            bool previewHold = false,
            bool playAudio = true)
        {
            Bounds localBounds = default;
            return ShowCustomVisual(
                (parent, layer) => TravelMementoDisplay.SpawnEmbeddedPropForShowcase(objResourceName, parent, layer, outlineThickness, out localBounds),
                () => localBounds,
                kicker,
                titleRich,
                description,
                pitchDeg,
                isFirstDiscovery,
                targetExtent,
                previewHold,
                playAudio);
        }

        /// <summary>
        /// Triggers the native 3D spinning "You Found" showcase using any custom visual factory
        /// (for Tier 1-4 cloned vanilla meshes via `GameBridge.LoadVanillaMesh`, composite assemblies, or custom OBJs).
        /// Visual renderers must be placed on `layer` (`ShowcaseLayer = 5`) so `/UI OVERLAY CAM` renders them.
        /// </summary>
        public static bool ShowCustomVisual(
            Func<Transform, int, GameObject> spawnVisual,
            Func<Bounds> getLocalBounds,
            string kicker,
            string titleRich,
            string description,
            float pitchDeg = -14f,
            bool isFirstDiscovery = true,
            float targetExtent = 0.145f,
            bool previewHold = false,
            bool playAudio = true)
        {
            if (spawnVisual == null) return false;

            try
            {
                if (!EnsureRigBuilt())
                    return false;

                if (_activeItemGo != null)
                {
                    Object.Destroy(_activeItemGo);
                    _activeItemGo = null;
                }

                _activeItemGo = spawnVisual(_spinPivot, ShowcaseLayer);
                if (_activeItemGo == null)
                    return false;

                Bounds bounds = getLocalBounds != null ? getLocalBounds() : ComputeLocalRendererBounds(_activeItemGo);
                float maxDim = Mathf.Max(0.05f, Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z)));
                float normScale = targetExtent / maxDim;
                _activeItemGo.transform.localScale = Vector3.one * normScale;
                // Face front (+Z in local OBJ space -> toward UI OVERLAY CAM at -Z, so rotate 180 deg around Y!)
                _activeItemGo.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
                Vector3 rotatedCenter = Quaternion.Euler(0f, 180f, 0f) * bounds.center;
                _activeItemGo.transform.localPosition = -rotatedCenter * normScale;

                // Populate native 4-tier typography and regenerate TMP meshes immediately
                if (_tmpKicker != null) { _tmpKicker.text = kicker ?? ""; _tmpKicker.ForceMeshUpdate(true, true); }
                if (_tmpTitle != null) { _tmpTitle.text = titleRich ?? ""; _tmpTitle.ForceMeshUpdate(true, true); }
                if (_tmpDesc != null) { _tmpDesc.text = description ?? ""; _tmpDesc.ForceMeshUpdate(true, true); }

                if (_spotlight != null && _spinPivot != null)
                {
                    _spotlight.enabled = true;
                    _spotlight.transform.LookAt(_spinPivot.position);
                }

                _active = true;
                _closing = false;
                _previewHold = previewHold;
                _elapsed = previewHold ? 0.80f : 0f;
                _closeElapsed = 0f;
                _minDismissTime = VanillaMinDismissTime;
                _baseSpinYaw = -20f;
                _baseSpinPitch = pitchDeg;

                _rigRoot.transform.localPosition = _rigBaseLocalPos;
                _spinPivot.localPosition = _pivotBaseLocalPos;
                _spinPivot.localScale = previewHold ? _pivotBaseLocalScale : (Vector3.one * 0.01f);
                _spinPivot.localRotation = Quaternion.Euler(_baseSpinPitch, previewHold ? -14f : (_baseSpinYaw + _elapsed * 28f), 0f);
                SetVisualAlpha(previewHold ? 1f : 0f);
                if (previewHold)
                {
                    if (_tmpKicker != null) _tmpKicker.ForceMeshUpdate(true, true);
                    if (_tmpTitle != null) _tmpTitle.ForceMeshUpdate(true, true);
                    if (_tmpDesc != null) _tmpDesc.ForceMeshUpdate(true, true);
                }

                _rigRoot.SetActive(true);
                NativeBlueprintUi.SetVanillaMenuLock(MenuLockOwnerKey, true, blockEscape: true, blockTab: true);
                ControllerFocusBlocker.SetBlocked(MenuLockOwnerKey, true);
                FreezePlayerForShowcase();
                if (playAudio)
                    PlayPickupAudio(isFirstDiscovery);
                return true;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[NativeItemFoundShowcase] Show failed: {ex.Message}");
                ForceFinishImmediate();
                return false;
            }
        }

        public static void PlaySoftClickSound()
        {
            try
            {
                EnsureAudioClipsLoaded();
                if (_clipSoftClick == null) return;
                EnsureAudioSource();
                if (_audioSource != null)
                {
                    _audioSource.PlayOneShot(_clipSoftClick, 0.55f);
                    ExpansionAudioService.RecordOneShot(_clipSoftClick, _audioSource.pitch, MixerBus.Gameplay, "UI");
                }
            }
            catch { }
        }

        public static void Tick()
        {
            if (!_active) return;

            if (_rigRoot == null || _spinPivot == null)
            {
                ForceFinishImmediate();
                return;
            }

            float dt = Mathf.Min(0.05f, Time.unscaledDeltaTime);

            if (_fpsFrozenByUs && _frozenFps != null)
            {
                _frozenFps.m_CanMove = false;
                _frozenFps.m_CanRotate = false;
            }

            if (!_closing)
            {
                _elapsed += dt;

                float inT = Mathf.Clamp01(_elapsed / 0.34f);
                float easeScale = EaseOutBack(inT);
                _spinPivot.localScale = _pivotBaseLocalScale * Mathf.Max(0.01f, easeScale);

                float bob = _previewHold ? 0f : Mathf.Sin(_elapsed * 2.1f) * 0.0040f;
                _spinPivot.localPosition = _pivotBaseLocalPos + new Vector3(0f, bob, 0f);
                float yaw = _previewHold ? -14f : (_baseSpinYaw + _elapsed * 28f);
                float pitch = _previewHold ? _baseSpinPitch : (_baseSpinPitch + Mathf.Sin(_elapsed * 1.35f) * 3.5f);
                _spinPivot.localRotation = Quaternion.Euler(pitch, yaw, 0f);

                float textAlpha = Mathf.Clamp01(_elapsed / 0.24f);
                SetVisualAlpha(textAlpha);

                if (_spotlight != null)
                    _spotlight.transform.LookAt(_spinPivot.position);

                bool userDismiss = _elapsed >= _minDismissTime && (
                    Input.GetMouseButtonDown(0) ||
                    Input.GetMouseButtonDown(1) ||
                    Input.GetKeyDown(KeyCode.Space) ||
                    Input.GetKeyDown(KeyCode.E) ||
                    Input.GetKeyDown(KeyCode.Escape) ||
                    Input.GetKeyDown(KeyCode.Return) ||
                    ExpansionInputService.IsUiConfirmDown() ||
                    ExpansionInputService.IsUiCancelDown());

                if (userDismiss)
                {
                    _closing = true;
                    _closeElapsed = 0f;
                    _spinPivot.localScale = _pivotBaseLocalScale;
                    SetVisualAlpha(1f);
                }
            }
            else
            {
                _closeElapsed += dt;
                float outT = Mathf.Clamp01(_closeElapsed / VanillaCloseDuration);
                float eased = EaseInBack(outT);

                _rigRoot.transform.localPosition = _rigBaseLocalPos + new Vector3(0f, VanillaDismissDropY * eased, 0f);
                float yaw = _previewHold ? -14f : (_baseSpinYaw + (_elapsed + _closeElapsed) * 28f);
                _spinPivot.localRotation = Quaternion.Euler(_baseSpinPitch, yaw, 0f);
                if (_spotlight != null)
                    _spotlight.transform.LookAt(_spinPivot.position);

                if (outT >= 1f)
                    ForceFinishImmediate();
            }
        }

        private static Bounds ComputeLocalRendererBounds(GameObject root)
        {
            var mfs = root.GetComponentsInChildren<MeshFilter>(true);
            bool hasAny = false;
            Bounds acc = new Bounds(Vector3.zero, Vector3.one * 0.12f);
            for (int i = 0; i < mfs.Length; i++)
            {
                var mf = mfs[i];
                if (mf == null || mf.sharedMesh == null) continue;
                var b = mf.sharedMesh.bounds;
                if (!hasAny) { acc = b; hasAny = true; }
                else acc.Encapsulate(b);
            }
            return acc;
        }

        private static void ForceFinishImmediate()
        {
            _active = false;
            _closing = false;
            if (_rigRoot != null)
            {
                _rigRoot.transform.localPosition = _rigBaseLocalPos;
                _rigRoot.SetActive(false);
            }

            NativeBlueprintUi.SetVanillaMenuLock(MenuLockOwnerKey, false);
            ControllerFocusBlocker.SetBlocked(MenuLockOwnerKey, false);

            if (_fpsFrozenByUs)
            {
                if (_frozenFps != null)
                {
                    _frozenFps.m_CanMove = _prevCanMove;
                    _frozenFps.m_CanRotate = _prevCanRotate;
                }
                _fpsFrozenByUs = false;
                _frozenFps = null;
                if (!NativeBlueprintUi.HasActiveModal && !NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen())
                {
                    // If a vanilla Shop Menu (or other unlocked UI) is currently open behind the showcase,
                    // preserve the unlocked pointer (5) instead of snapping back to the FPS reticle (2).
                    if (Cursor.lockState == CursorLockMode.None && Cursor.visible)
                        NativeBlueprintUi.SetGlobalCursorIndex(5);
                    else
                        NativeBlueprintUi.SetGlobalCursorIndex(2);
                }
            }
        }

        private static void FreezePlayerForShowcase()
        {
            var playerGo = ExpansionSceneCache.GetPlayerObject();
            var fps = playerGo != null ? playerGo.GetComponent<FirstPersonController>() : null;
            if (fps != null)
            {
                if (!_fpsFrozenByUs)
                {
                    _prevCanMove = fps.m_CanMove;
                    _prevCanRotate = fps.m_CanRotate;
                }
                _frozenFps = fps;
                fps.m_CanMove = false;
                fps.m_CanRotate = false;
                _fpsFrozenByUs = true;
            }
            NativeBlueprintUi.SetGlobalCursorIndex(0); // 0-INVIS (matches vanilla You Found Freeze!)
        }

        private static bool EnsureRigBuilt()
        {
            if (_rigRoot != null && _spinPivot != null)
                return true;

            var youFoundRootGo = GameObject.Find(YouFoundRootPath);
            if (youFoundRootGo == null)
            {
                ExpansionCore.Log.Warning("[NativeItemFoundShowcase] Could not find '/UI OVERLAY CAM/You Found Text'.");
                return false;
            }

            Transform templateTf = youFoundRootGo.transform.Find(TemplateName)
                ?? youFoundRootGo.transform.Find("You Found Wind-UpKey");
            if (templateTf == null)
            {
                ExpansionCore.Log.Warning("[NativeItemFoundShowcase] Could not find vanilla 'You Found Compass' template.");
                return false;
            }

            _rigRoot = Object.Instantiate(templateTf.gameObject, youFoundRootGo.transform, false);
            _rigRoot.name = "CotR_YouFoundItem";
            _rigBaseLocalPos = _rigRoot.transform.localPosition;
            _rigRoot.SetActive(false);

            // 1. Strip ALL vanilla PlayMakerFSMs so vanilla Compass logic/audio/timers NEVER run!
            var fsms = _rigRoot.GetComponentsInChildren<PlayMakerFSM>(true);
            for (int i = 0; i < fsms.Length; i++)
            {
                if (fsms[i] != null) Object.Destroy(fsms[i]);
            }

            var selector = _rigRoot.transform.Find("You found selector");
            if (selector != null) Object.Destroy(selector.gameObject);

            // 2. Position key Spotlight front-above left showcase item + add soft lower-left fill for recessed interiors
            var lights = _rigRoot.GetComponentsInChildren<Light>(true);
            for (int i = 0; i < lights.Length; i++)
            {
                if (lights[i] != null)
                {
                    _spotlight = lights[i];
                    _spotlight.cullingMask = ~0;
                    _spotlight.intensity = 3.8f;
                    _spotlight.range = 28f;
                    _spotlight.spotAngle = 82f;
                    _spotlight.transform.SetParent(_rigRoot.transform, false);
                    _spotlight.transform.localPosition = new Vector3(-8.2f, 3.6f, 1.5f);
                    break;
                }
            }

            var fillGo = new GameObject("CotR_ShowcaseFillLight");
            fillGo.transform.SetParent(_rigRoot.transform, false);
            fillGo.transform.localPosition = new Vector3(-12.5f, -3.5f, 4.0f);
            var fillLight = fillGo.AddComponent<Light>();
            fillLight.type = LightType.Point;
            fillLight.color = new Color(0.92f, 0.94f, 1.0f, 1f);
            fillLight.intensity = 1.45f;
            fillLight.range = 26f;
            fillLight.cullingMask = ~0;

            // 3. Reset Item Anchor's baked Compass rotation (-120, 62, -155) and frame cleanly in the left third
            Transform itemAnchor = _rigRoot.transform.Find("Item Anchor") ?? _rigRoot.transform.Find("Mag Anchor");
            if (itemAnchor == null)
            {
                ExpansionCore.Log.Warning("[NativeItemFoundShowcase] Cloned rig missing Item Anchor.");
                Object.Destroy(_rigRoot);
                _rigRoot = null;
                return false;
            }

            itemAnchor.localPosition = new Vector3(-11.4f, 0.25f, 10.812f);
            itemAnchor.localRotation = Quaternion.identity;

            Transform holder = itemAnchor.Find("GameObject") ?? itemAnchor;
            holder.localPosition = Vector3.zero;
            holder.localRotation = Quaternion.identity;
            for (int i = holder.childCount - 1; i >= 0; i--)
            {
                var ch = holder.GetChild(i);
                if (ch.GetComponent<Light>() == null)
                    Object.Destroy(ch.gameObject);
            }

            var pivotGo = new GameObject("CotR_ItemSpinPivot");
            pivotGo.layer = ShowcaseLayer;
            pivotGo.transform.SetParent(holder, false);
            pivotGo.transform.localPosition = Vector3.zero;
            pivotGo.transform.localRotation = Quaternion.identity;
            pivotGo.transform.localScale = Vector3.one;
            _spinPivot = pivotGo.transform;
            _pivotBaseLocalPos = Vector3.zero;
            _pivotBaseLocalScale = Vector3.one;

            // 4. Configure native 4-tier Text hierarchy (keep native "You Found" graphic quad,
            //    reparent TMP labels onto _rigRoot, and ZERO inherited TMP margins!)
            Transform textRoot = _rigRoot.transform.Find("Text");
            Vector3 yfAnchorLocal = new Vector3(0.65f, 3.05f, 6.44f);
            if (textRoot != null)
            {
                var yfQuad = textRoot.Find("You Found");
                if (yfQuad != null)
                {
                    yfAnchorLocal = _rigRoot.transform.InverseTransformPoint(yfQuad.position);
                    yfAnchorLocal = new Vector3(yfAnchorLocal.x, yfAnchorLocal.y - 0.55f, yfAnchorLocal.z);
                    yfQuad.position = _rigRoot.transform.TransformPoint(yfAnchorLocal);

                    _youFoundGraphicRenderer = yfQuad.GetComponent<Renderer>();
                    if (_youFoundGraphicRenderer != null && _youFoundGraphicRenderer.sharedMaterial != null)
                    {
                        _youFoundGraphicMat = new Material(_youFoundGraphicRenderer.sharedMaterial)
                        {
                            name = "CotR_YouFoundGraphicMat",
                            hideFlags = HideFlags.DontUnloadUnusedAsset
                        };
                        _youFoundGraphicRenderer.sharedMaterial = _youFoundGraphicMat;
                        if (_youFoundGraphicMat.HasProperty("_Color"))
                            _youFoundBaseColor = _youFoundGraphicMat.GetColor("_Color");
                        else if (_youFoundGraphicMat.HasProperty("_TintColor"))
                            _youFoundBaseColor = _youFoundGraphicMat.GetColor("_TintColor");
                    }
                }

                Transform textGroup = textRoot.Find("GameObject") ?? textRoot;
                var tmps = textGroup.GetComponentsInChildren<TMP_Text>(true);
                TMP_Text kicker = null;
                TMP_Text primaryTitle = null;
                TMP_Text desc = null;
                var extrasToHide = new List<GameObject>();

                for (int i = 0; i < tmps.Length; i++)
                {
                    var t = tmps[i];
                    if (t == null) continue;
                    string n = t.gameObject.name ?? "";
                    if (n.IndexOf("Prescription", StringComparison.OrdinalIgnoreCase) >= 0 && kicker == null)
                        kicker = t;
                    else if (n.IndexOf("Description", StringComparison.OrdinalIgnoreCase) >= 0 && desc == null)
                        desc = t;
                    else if (n.IndexOf("Item Name", StringComparison.OrdinalIgnoreCase) >= 0 && primaryTitle == null)
                        primaryTitle = t;
                    else
                        extrasToHide.Add(t.gameObject);
                }

                for (int i = 0; i < extrasToHide.Count; i++)
                    extrasToHide[i].SetActive(false);

                _tmpKicker = kicker;
                _tmpTitle = primaryTitle;
                _tmpDesc = desc;

                float textX = yfAnchorLocal.x;
                float textZ = yfAnchorLocal.z;

                if (_tmpKicker != null)
                {
                    var rt = _tmpKicker.rectTransform;
                    rt.SetParent(_rigRoot.transform, false);
                    rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
                    rt.localRotation = Quaternion.identity;
                    rt.localScale = Vector3.one;
                    rt.localPosition = new Vector3(textX, yfAnchorLocal.y - 1.45f, textZ);
                    rt.sizeDelta = new Vector2(11.5f, 1.4f);
                    _tmpKicker.margin = Vector4.zero;
                    _tmpKicker.alignment = TextAlignmentOptions.Center;
                    _tmpKicker.enableAutoSizing = false;
                    _tmpKicker.fontSize = 6.0f;
                    _tmpKicker.enableWordWrapping = false;
                    _tmpKicker.overflowMode = TextOverflowModes.Overflow;
                    _tmpKicker.color = Color.white;
                }
                if (_tmpTitle != null)
                {
                    var rt = _tmpTitle.rectTransform;
                    rt.SetParent(_rigRoot.transform, false);
                    rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
                    rt.localRotation = Quaternion.identity;
                    rt.localScale = Vector3.one;
                    rt.localPosition = new Vector3(textX, yfAnchorLocal.y - 2.75f, textZ);
                    rt.sizeDelta = new Vector2(11.5f, 2.8f);
                    _tmpTitle.margin = Vector4.zero;
                    _tmpTitle.alignment = TextAlignmentOptions.Center;
                    _tmpTitle.enableWordWrapping = false;
                    _tmpTitle.overflowMode = TextOverflowModes.Overflow;
                    _tmpTitle.enableAutoSizing = true;
                    _tmpTitle.fontSizeMin = 8.5f;
                    _tmpTitle.fontSizeMax = 14.5f;
                    _tmpTitle.richText = true;
                    _tmpTitle.color = Color.white;
                }
                if (_tmpDesc != null)
                {
                    var rt = _tmpDesc.rectTransform;
                    rt.SetParent(_rigRoot.transform, false);
                    rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
                    rt.localRotation = Quaternion.identity;
                    rt.localScale = Vector3.one;
                    rt.localPosition = new Vector3(textX, yfAnchorLocal.y - 4.35f, textZ);
                    rt.sizeDelta = new Vector2(10.8f, 2.6f);
                    _tmpDesc.margin = Vector4.zero;
                    _tmpDesc.alignment = TextAlignmentOptions.Center;
                    _tmpDesc.enableAutoSizing = false;
                    _tmpDesc.fontSize = 5.4f;
                    _tmpDesc.enableWordWrapping = true;
                    _tmpDesc.overflowMode = TextOverflowModes.Overflow;
                    _tmpDesc.color = Color.white;
                }
            }

            EnsureAudioSource();
            return true;
        }

        private static void EnsureAudioSource()
        {
            if (_audioSource != null) return;
            GameObject host = _rigRoot;
            if (host == null)
            {
                var yf = GameObject.Find(YouFoundRootPath);
                host = yf != null ? yf : ExpansionSceneCache.GetPlayerObject();
            }
            if (host == null) return;
            _audioSource = host.GetComponent<AudioSource>() ?? host.AddComponent<AudioSource>();
            _audioSource.spatialBlend = 0f;
            _audioSource.playOnAwake = false;
        }

        private static void EnsureAudioClipsLoaded()
        {
            if (_audioSearched) return;
            _audioSearched = true;
            try
            {
                var clips = Resources.FindObjectsOfTypeAll<AudioClip>();
                for (int i = 0; i < clips.Length; i++)
                {
                    var c = clips[i];
                    if (c == null) continue;
                    string n = c.name ?? "";
                    if (n == "Parlor Wind Up Key") _clipDiscovery = c;
                    else if (n == "Pickup&Clicks77 - BequestClick") _clipQuickPickup = c;
                    else if (n == "Pickup&Clicks45 - Soft Click") _clipSoftClick = c;
                    else if (_clipQuickPickup == null && n == "Key Up 2") _clipQuickPickup = c;
                    else if (_clipSoftClick == null && n == "pick_up_stone") _clipSoftClick = c;
                }
                if (_clipDiscovery == null) _clipDiscovery = _clipQuickPickup;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[NativeItemFoundShowcase] Audio clip lookup warning: {ex.Message}");
            }
        }

        private static void PlayPickupAudio(bool isFirstDiscovery)
        {
            try
            {
                EnsureAudioClipsLoaded();
                EnsureAudioSource();
                if (_audioSource == null) return;
                AudioClip clip = isFirstDiscovery ? _clipDiscovery : _clipQuickPickup;
                if (clip != null)
                {
                    _audioSource.PlayOneShot(clip, isFirstDiscovery ? 0.68f : 0.62f);
                    ExpansionAudioService.RecordOneShot(clip, _audioSource.pitch, MixerBus.Gameplay, "UI");
                }
            }
            catch { }
        }

        private static void SetVisualAlpha(float a)
        {
            a = Mathf.Clamp01(a);
            if (_tmpKicker != null) _tmpKicker.color = new Color(1f, 1f, 1f, a);
            if (_tmpTitle != null) _tmpTitle.color = new Color(1f, 1f, 1f, a);
            if (_tmpDesc != null) _tmpDesc.color = new Color(1f, 1f, 1f, a);

            if (_youFoundGraphicMat != null)
            {
                var c = new Color(_youFoundBaseColor.r, _youFoundBaseColor.g, _youFoundBaseColor.b, _youFoundBaseColor.a * a);
                if (_youFoundGraphicMat.HasProperty("_Color")) _youFoundGraphicMat.SetColor("_Color", c);
                if (_youFoundGraphicMat.HasProperty("_TintColor")) _youFoundGraphicMat.SetColor("_TintColor", c);
            }
        }

        private static float EaseOutBack(float t)
        {
            const float c1 = 1.45f;
            const float c3 = c1 + 1f;
            float x = t - 1f;
            return 1f + c3 * x * x * x + c1 * x * x;
        }

        private static float EaseInBack(float t)
        {
            const float s = 1.70158f;
            return t * t * ((s + 1f) * t - s);
        }
    }
}
