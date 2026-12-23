using System;
using System.Collections.Generic;
using BluePrinceRooms;
using Il2Cpp;
using UnityEngine;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    /// <summary>
    /// Declarative specification for an expansion Permanent Addition (paralleling vanilla's
    /// Apple Orchard, Gemstone Cavern, West Gate Path, Blackbridge Grotto, Satellite Dish, and Blue Tents).
    /// Register once during module Initialize() via PermanentUnlockManager.Register(...).
    /// </summary>
    public sealed class PermanentUnlockDefinition
    {
        public string Id;
#if DEBUG
        /// <summary>Debug inspector: file + method that registered this definition.</summary>
        public string DebugSourceFile;
        public string DebugSourceMethod;
#endif
        public string Eyebrow = "THE";
        public string Title;
        public string UnlockedLine1 = "HAS BEEN <b><size=128%>PERMANENTLY</size></b> UNLOCKED";
        public string UnlockedLine2 = "AND ADDED TO YOUR ESTATE.";
        public string BenefitDescription;
        public string ArtResourceName;
        public string IconResourceName;
        public string UnlockAudioClipName = "Flames of Blue 3";

        /// <summary>When true, omits this unlock from the expansion icon strip left of Sigils (e.g., when piggybacking on a vanilla Permanent Additions icon).</summary>
        public bool HideFromBlueprintStrip;

        /// <summary>Optional dynamic resolvers evaluated when presenting the unlock banner or Blueprint inspect overlay.</summary>
        public Func<string> DynamicEyebrow;
        public Func<string> DynamicTitle;
        public Func<string> DynamicUnlockedLine1;
        public Func<string> DynamicUnlockedLine2;
        public Func<string> DynamicBenefitDescription;
        public Func<string> DynamicArtResourceName;

        /// <summary>Optional fallback check for legacy save booleans (e.g. Room46BelvedereUnlocked).</summary>
        public Func<bool> IsUnlockedOverride;

        /// <summary>Optional callback invoked right when the unlock is persisted to save state.</summary>
        public Action OnUnlockedPersisted;
    }

    /// <summary>
    /// Reusable orchestrator for expansion Permanent Unlocks:
    ///   1. Registry + per-save-slot persistence (`ExpansionSaveState.Current.UnlockedPermanentAdditions`).
    ///   2. Canonical 6-step vanilla permanent unlock cutscene:
    ///      (a) Trigger condition fires -> freeze player, hide cursor, optional smooth camera pan to world animation
    ///      (b) Play world animation for `preFadeAnimDelay` seconds
    ///      (c) Smooth fade to pure black (`CotR_ScreenCurtain`)
    ///      (d) Present full-screen black overlay (left illustration + right Versica/HandScript typography) + play `Flames of Blue 3`
    ///      (e) Hold cleanly for 5.0 seconds
    ///      (f) Fade overlay out -> fade black curtain back into the live world and restore player control.
    ///   3. Blueprint (`Tab`) Menu inspect overlay when clicking any expansion permanent-unlock icon
    ///      placed to the left of the 8 Sanctum Sigil icons.
    /// </summary>
    public sealed class PermanentUnlockManager : IExpansionModule
    {
        public string Name => "PermanentUnlockManager";
        public int Priority => 18;

        public const string InspectModalOwner = "PermanentUnlockManager.Inspect";

        private enum SequencePhase
        {
            Idle = 0,
            WorldAnim = 1,
            FadeToBlack = 2,
            OverlayFadeIn = 3,
            OverlayHold = 4,
            OverlayFadeOut = 5,
            FadeBackIn = 6
        }

        private const float FadeToBlackDuration = 0.70f;
        private const float OverlayFadeInDuration = 0.55f;
        private const float OverlayHoldDuration = 5.00f;
        private const float OverlayFadeOutDuration = 0.55f;
        private const float FadeBackInDuration = 0.80f;
        private const float CameraLookEaseDuration = 0.85f;

        private static readonly List<PermanentUnlockDefinition> _definitions = new List<PermanentUnlockDefinition>(8);
        private static readonly Dictionary<string, PermanentUnlockDefinition> _byId = new Dictionary<string, PermanentUnlockDefinition>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, AudioClip> _clipCache = new Dictionary<string, AudioClip>(StringComparer.OrdinalIgnoreCase);

        // Active cutscene state
        private static SequencePhase _phase = SequencePhase.Idle;
        private static PermanentUnlockDefinition _activeDef;
        private static float _phaseElapsed;
        private static float _worldAnimDuration;
        private static Action _onCompleted;
        private static FirstPersonController _frozenFps;
        private static bool _wasFpsEnabled;
        private static bool _hasCameraLookTarget;
        private static Vector3 _cameraLookTarget;
        private static Transform _lookPlayerTf;
        private static Transform _lookCamTf;
        private static Quaternion _lookStartPlayerRot;
        private static Quaternion _lookTargetPlayerRot;
        private static Quaternion _lookStartCamLocalRot;
        private static Quaternion _lookTargetCamLocalRot;
        private static bool _playedStinger;
        private static AudioSource _uiAudioSource;

        public static bool IsSequenceRunning => _phase != SequencePhase.Idle;

        public void Initialize(HarmonyLib.Harmony harmony)
        {
#if DEBUG
            DebugTools.DebugInspectorRegistry.RegisterProvider(DebugTools.DebugInspectCategory.Cards, list =>
            {
                for (int i = 0; i < _definitions.Count; i++)
                {
                    var def = _definitions[i];
                    if (def == null) continue;
                    var captured = def;
                    list.Add(new DebugTools.DebugInspectEntry
                    {
                        Category = DebugTools.DebugInspectCategory.Cards,
                        ViewerKind = DebugTools.DebugViewerKind.BlueprintModal,
                        Label = "[Permanent Unlock] " + DebugGetTitle(captured),
                        File = captured.DebugSourceFile ?? "PermanentUnlockManager.cs",
                        Method = (captured.DebugSourceMethod ?? "Register") + "  (id: " + captured.Id + ")",
                        DedupeKey = "PermanentUnlock::" + captured.Id,
                        Open = () =>
                        {
                            NativeBlueprintUi.CloseActiveModal();
                            OpenInspectOverlay(captured, closeWhenBlueprintCloses: false);
                            return NativeBlueprintUi.HasActiveModal;
                        }
                    });
                }
            }, order: 200, providerKey: "PermanentUnlockManager");
#endif
        }

        public void OnNewDay(int dayNumber)
        {
            AbortActiveSequence(restoreControl: false);
            _uiAudioSource = null;
        }

        public void OnUpdate()
        {
            if (_phase == SequencePhase.Idle) return;

            if (GridManager.Instance == null)
            {
                AbortActiveSequence(restoreControl: false);
                return;
            }

            try
            {
                TickSequence();
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[PermanentUnlockManager] Sequence error in phase {_phase}: {ex}");
                AbortActiveSequence(restoreControl: true);
            }
        }


        // --------------------------------------------------------------------
        // Registration & Persistence API
        // --------------------------------------------------------------------
        public static void Register(
            PermanentUnlockDefinition def,
            [System.Runtime.CompilerServices.CallerFilePath] string callerFile = null,
            [System.Runtime.CompilerServices.CallerMemberName] string callerMember = null)
        {
            if (def == null || string.IsNullOrWhiteSpace(def.Id)) return;
#if DEBUG
            if (string.IsNullOrEmpty(def.DebugSourceFile) && !string.IsNullOrEmpty(callerFile))
            {
                def.DebugSourceFile = System.IO.Path.GetFileName(callerFile);
                def.DebugSourceMethod = callerMember;
            }
#endif
            if (_byId.TryGetValue(def.Id, out var existing))
            {
                int idx = _definitions.IndexOf(existing);
                if (idx >= 0) _definitions[idx] = def;
                _byId[def.Id] = def;
                return;
            }

            _definitions.Add(def);
            _byId[def.Id] = def;
        }

        public static PermanentUnlockDefinition GetDefinition(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            return _byId.TryGetValue(id, out var def) ? def : null;
        }

        private static Func<List<string>> _unlockedIdsProvider;
        private static Action _savePersistenceCallback;

        /// <summary>
        /// Plugs an external persistence store into <see cref="PermanentUnlockManager"/> so the unlock
        /// registry stays completely decoupled from any mod-specific save DTO.
        /// </summary>
        public static void ConfigurePersistence(Func<List<string>> getUnlockedIds, Action savePersistence)
        {
            _unlockedIdsProvider = getUnlockedIds;
            _savePersistenceCallback = savePersistence;
        }

        private static List<string> GetUnlockedIdsList()
        {
            if (_unlockedIdsProvider != null)
                return _unlockedIdsProvider();
            if (ExpansionSaveState.Current.UnlockedPermanentAdditions == null)
                ExpansionSaveState.Current.UnlockedPermanentAdditions = new List<string>();
            return ExpansionSaveState.Current.UnlockedPermanentAdditions;
        }

        private static void SaveUnlockedIds()
        {
            if (_savePersistenceCallback != null)
                _savePersistenceCallback();
            else
                ExpansionSaveState.Save();
        }

        public static bool IsUnlocked(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;

            var list = GetUnlockedIdsList();
            if (list != null)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (string.Equals(list[i], id, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }

            if (_byId.TryGetValue(id, out var def) && def.IsUnlockedOverride != null)
            {
                try { return def.IsUnlockedOverride(); }
                catch { /* ignore */ }
            }

            return false;
        }

        public static void GetUnlockedDefinitions(List<PermanentUnlockDefinition> buffer)
        {
            if (buffer == null) return;
            buffer.Clear();
            for (int i = 0; i < _definitions.Count; i++)
            {
                var def = _definitions[i];
                if (def != null && !def.HideFromBlueprintStrip && IsUnlocked(def.Id))
                    buffer.Add(def);
            }
        }

        public static bool PersistUnlock(string id, bool saveNow = true)
        {
            if (string.IsNullOrEmpty(id)) return false;

            var list = GetUnlockedIdsList();
            bool alreadyInList = false;
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], id, StringComparison.OrdinalIgnoreCase))
                {
                    alreadyInList = true;
                    break;
                }
            }

            bool wasAlreadyUnlocked = alreadyInList || IsUnlocked(id);
            if (!alreadyInList)
                list.Add(id);

            if (_byId.TryGetValue(id, out var def) && def.OnUnlockedPersisted != null)
            {
                try { def.OnUnlockedPersisted(); }
                catch (Exception ex) { ExpansionCore.Log.Warning($"[PermanentUnlockManager] OnUnlockedPersisted('{id}') failed: {ex.Message}"); }
            }

            if (saveNow)
                SaveUnlockedIds();

            return !wasAlreadyUnlocked;
        }

#if DEBUG
        public static void SetUnlockedForDebug(string id, bool unlocked, bool saveNow = true)
        {
            if (string.IsNullOrEmpty(id)) return;
            var list = GetUnlockedIdsList();

            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (string.Equals(list[i], id, StringComparison.OrdinalIgnoreCase))
                    list.RemoveAt(i);
            }

            if (unlocked)
                list.Add(id);

            if (saveNow)
                SaveUnlockedIds();
        }
#endif

        // --------------------------------------------------------------------
        // Canonical 6-Step Vanilla Permanent Unlock Cutscene
        // --------------------------------------------------------------------
        public static bool TriggerUnlock(
            string id,
            float preFadeAnimDelay = 0f,
            Vector3? cameraLookTarget = null,
            Action onCompleted = null,
            bool forceReplayEvenIfUnlocked = false)
        {
            var def = GetDefinition(id);
            if (def == null)
            {
                ExpansionCore.Log.Warning($"[PermanentUnlockManager] Unknown permanent unlock id '{id}'.");
                return false;
            }

            bool newlyUnlocked = PersistUnlock(id, saveNow: true);
            if (!newlyUnlocked && !forceReplayEvenIfUnlocked)
                return false;

            if (_phase != SequencePhase.Idle)
                AbortActiveSequence(restoreControl: true);

            // Cleanly dismiss any open Blueprint Menu or overlay before starting the cinematic
            NativeBlueprintUi.CloseActiveModal();
            if (NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen())
                NativeBlueprintUi.CloseVanillaBlueprintMenu();

            _activeDef = def;
            _onCompleted = onCompleted;
            _worldAnimDuration = Mathf.Max(0f, preFadeAnimDelay);
            _phaseElapsed = 0f;
            _playedStinger = false;
            _hasCameraLookTarget = false;
            _lookPlayerTf = null;
            _lookCamTf = null;

            FreezePlayerForCutscene();

            if (cameraLookTarget.HasValue && _worldAnimDuration > 0.05f)
                SetupCameraLookEase(cameraLookTarget.Value);

            _phase = _worldAnimDuration > 0.01f ? SequencePhase.WorldAnim : SequencePhase.FadeToBlack;
            ExpansionCore.DebugInfo($"[PermanentUnlockManager] Starting permanent unlock sequence for '{ResolveText(def.DynamicTitle, def.Title)}' (preFadeDelay={_worldAnimDuration:F2}s).");
            return true;
        }

        private static string ResolveText(Func<string> dynamicFn, string fallback)
        {
            if (dynamicFn != null)
            {
                try
                {
                    string v = dynamicFn();
                    if (v != null) return v;
                }
                catch (Exception ex)
                {
                    ExpansionCore.Log.Warning($"[PermanentUnlockManager] Dynamic resolver failed: {ex.Message}");
                }
            }
            return fallback;
        }

#if DEBUG
        public static int DebugDefinitionCount => _definitions.Count;
        public static PermanentUnlockDefinition DebugGetDefinition(int index) =>
            index >= 0 && index < _definitions.Count ? _definitions[index] : null;
        public static string DebugGetTitle(PermanentUnlockDefinition def) =>
            def == null ? "" : ResolveText(def.DynamicTitle, def.Title) ?? def.Id;
#endif

        public static void OpenInspectOverlay(PermanentUnlockDefinition def, bool closeWhenBlueprintCloses = true)
        {
            if (def == null) return;
            string artRes = ResolveText(def.DynamicArtResourceName, def.ArtResourceName);
            Texture2D artTex = NativeBlueprintUi.LoadEmbeddedPermanentUnlockPng(artRes);
            NativeBlueprintUi.ShowPermanentUnlockInspectOverlay(
                InspectModalOwner,
                artTex,
                ResolveText(def.DynamicEyebrow, def.Eyebrow),
                ResolveText(def.DynamicTitle, def.Title),
                ResolveText(def.DynamicUnlockedLine1, def.UnlockedLine1),
                ResolveText(def.DynamicUnlockedLine2, def.UnlockedLine2),
                ResolveText(def.DynamicBenefitDescription, def.BenefitDescription),
                closeWhenBlueprintCloses: closeWhenBlueprintCloses);
        }

        private static void TickSequence()
        {
            // Keep player frozen and cursor hidden throughout the cinematic
            if (_frozenFps != null && _frozenFps.enabled)
            {
                _frozenFps.m_MoveDir = Vector3.zero;
                _frozenFps.enabled = false;
            }
            NativeBlueprintUi.SetGlobalCursorIndex(0);
            if (Cursor.lockState != CursorLockMode.Locked)
                Cursor.lockState = CursorLockMode.Locked;
            if (Cursor.visible)
                Cursor.visible = false;

            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            _phaseElapsed += dt;

            switch (_phase)
            {
                case SequencePhase.WorldAnim:
                    if (_hasCameraLookTarget)
                    {
                        float u = Mathf.Clamp01(_phaseElapsed / Mathf.Min(CameraLookEaseDuration, Mathf.Max(0.25f, _worldAnimDuration)));
                        float eased = u * u * (3f - 2f * u);
                        if (_lookPlayerTf != null)
                            _lookPlayerTf.rotation = Quaternion.Slerp(_lookStartPlayerRot, _lookTargetPlayerRot, eased);
                        if (_lookCamTf != null)
                            _lookCamTf.localRotation = Quaternion.Slerp(_lookStartCamLocalRot, _lookTargetCamLocalRot, eased);
                    }

                    if (_phaseElapsed >= _worldAnimDuration)
                    {
                        _phase = SequencePhase.FadeToBlack;
                        _phaseElapsed = 0f;
                    }
                    break;

                case SequencePhase.FadeToBlack:
                {
                    float a = Mathf.Clamp01(_phaseElapsed / FadeToBlackDuration);
                    NativeBlueprintUi.SetScreenCurtain(a);
                    if (a >= 1f)
                    {
                        BeginOverlayPresentation();
                        _phase = SequencePhase.OverlayFadeIn;
                        _phaseElapsed = 0f;
                    }
                    break;
                }

                case SequencePhase.OverlayFadeIn:
                {
                    NativeBlueprintUi.SetScreenCurtain(1f);
                    float a = Mathf.Clamp01(_phaseElapsed / OverlayFadeInDuration);
                    NativeBlueprintUi.SetPermanentUnlockBannerAlpha(a * a * (3f - 2f * a));
                    if (a >= 1f)
                    {
                        NativeBlueprintUi.SetPermanentUnlockBannerAlpha(1f);
                        _phase = SequencePhase.OverlayHold;
                        _phaseElapsed = 0f;
                    }
                    break;
                }

                case SequencePhase.OverlayHold:
                    NativeBlueprintUi.SetScreenCurtain(1f);
                    NativeBlueprintUi.SetPermanentUnlockBannerAlpha(1f);
                    if (_phaseElapsed >= OverlayHoldDuration)
                    {
                        _phase = SequencePhase.OverlayFadeOut;
                        _phaseElapsed = 0f;
                    }
                    break;

                case SequencePhase.OverlayFadeOut:
                {
                    NativeBlueprintUi.SetScreenCurtain(1f);
                    float u = Mathf.Clamp01(_phaseElapsed / OverlayFadeOutDuration);
                    float a = 1f - (u * u * (3f - 2f * u));
                    NativeBlueprintUi.SetPermanentUnlockBannerAlpha(a);
                    if (u >= 1f)
                    {
                        NativeBlueprintUi.HidePermanentUnlockBanner();
                        _phase = SequencePhase.FadeBackIn;
                        _phaseElapsed = 0f;
                    }
                    break;
                }

                case SequencePhase.FadeBackIn:
                {
                    float u = Mathf.Clamp01(_phaseElapsed / FadeBackInDuration);
                    NativeBlueprintUi.SetScreenCurtain(1f - u);
                    if (u >= 1f)
                    {
                        NativeBlueprintUi.SetScreenCurtain(0f);
                        FinishSequenceCleanly();
                    }
                    break;
                }
            }
        }

        private static void BeginOverlayPresentation()
        {
            if (_activeDef == null) return;

            string artRes = ResolveText(_activeDef.DynamicArtResourceName, _activeDef.ArtResourceName);
            Texture2D artTex = NativeBlueprintUi.LoadEmbeddedPermanentUnlockPng(artRes);
            NativeBlueprintUi.ShowPermanentUnlockBanner(
                artTex,
                ResolveText(_activeDef.DynamicEyebrow, _activeDef.Eyebrow),
                ResolveText(_activeDef.DynamicTitle, _activeDef.Title),
                ResolveText(_activeDef.DynamicUnlockedLine1, _activeDef.UnlockedLine1),
                ResolveText(_activeDef.DynamicUnlockedLine2, _activeDef.UnlockedLine2),
                ResolveText(_activeDef.DynamicBenefitDescription, _activeDef.BenefitDescription));
            NativeBlueprintUi.SetPermanentUnlockBannerAlpha(0f);

            if (!_playedStinger)
            {
                _playedStinger = true;
                PlayUnlockStinger(_activeDef.UnlockAudioClipName);
            }
        }

        private static void FinishSequenceCleanly()
        {
            var cb = _onCompleted;
            _phase = SequencePhase.Idle;
            _activeDef = null;
            _onCompleted = null;
            _phaseElapsed = 0f;

            RestorePlayerAfterCutscene();

            try { cb?.Invoke(); }
            catch (Exception ex) { ExpansionCore.Log.Warning($"[PermanentUnlockManager] Completion callback error: {ex.Message}"); }
        }

        private static void AbortActiveSequence(bool restoreControl)
        {
            if (_phase == SequencePhase.Idle && _frozenFps == null) return;

            _phase = SequencePhase.Idle;
            _activeDef = null;
            _onCompleted = null;
            _phaseElapsed = 0f;
            _hasCameraLookTarget = false;

            NativeBlueprintUi.HidePermanentUnlockBanner();
            NativeBlueprintUi.SetScreenCurtain(0f);

            if (restoreControl)
                RestorePlayerAfterCutscene();
            else
            {
                NativeBlueprintUi.SetVanillaMenuLock("PermanentUnlockManager.Cinematic", false);
                _frozenFps = null;
                _wasFpsEnabled = false;
            }
        }

        private static void FreezePlayerForCutscene()
        {
            NativeBlueprintUi.SetVanillaMenuLock("PermanentUnlockManager.Cinematic", true, blockEscape: true, blockTab: true);
            var player = ExpansionSceneCache.GetPlayerObject();
            _frozenFps = player != null ? player.GetComponent<FirstPersonController>() : null;
            _wasFpsEnabled = _frozenFps != null && _frozenFps.enabled;
            if (_frozenFps != null)
            {
                _frozenFps.m_MoveDir = Vector3.zero;
                _frozenFps.enabled = false;
            }
            NativeBlueprintUi.SetGlobalCursorIndex(0);
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }

        private static void RestorePlayerAfterCutscene()
        {
            NativeBlueprintUi.SetVanillaMenuLock("PermanentUnlockManager.Cinematic", false);
            if (_frozenFps != null)
            {
                // Re-sync m_MouseLook internal quaternions so camera never snaps backward on unfreeze!
                if (_hasCameraLookTarget && _lookPlayerTf != null && _lookCamTf != null)
                {
                    try { _frozenFps.m_MouseLook?.Init(_lookPlayerTf, _lookCamTf); }
                    catch { /* ignore */ }
                }

                if (_wasFpsEnabled)
                    _frozenFps.enabled = true;
            }

            _frozenFps = null;
            _wasFpsEnabled = false;
            _hasCameraLookTarget = false;
            _lookPlayerTf = null;
            _lookCamTf = null;

            if (!NativeBlueprintUi.HasActiveModal && !NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen())
            {
                NativeBlueprintUi.SetGlobalCursorIndex(2);
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
            }
        }

        private static void SetupCameraLookEase(Vector3 worldTarget)
        {
            var player = ExpansionSceneCache.GetPlayerTransform();
            var cam = Camera.main;
            if (player == null || cam == null) return;

            Vector3 eyePos = cam.transform.position;
            Vector3 toTarget = worldTarget - eyePos;
            if (toTarget.sqrMagnitude < 0.04f) return;

            Vector3 flat = new Vector3(toTarget.x, 0f, toTarget.z);
            if (flat.sqrMagnitude < 0.01f) return;

            float targetYaw = Mathf.Atan2(flat.x, flat.z) * Mathf.Rad2Deg;
            float horizDist = flat.magnitude;
            float targetPitch = Mathf.Clamp(-Mathf.Atan2(toTarget.y, horizDist) * Mathf.Rad2Deg, -40f, 35f);

            _lookPlayerTf = player;
            _lookCamTf = cam.transform;
            _lookStartPlayerRot = player.rotation;
            _lookTargetPlayerRot = Quaternion.Euler(0f, targetYaw, 0f);
            _lookStartCamLocalRot = cam.transform.localRotation;
            _lookTargetCamLocalRot = Quaternion.Euler(targetPitch, 0f, 0f);
            _cameraLookTarget = worldTarget;
            _hasCameraLookTarget = true;
        }

        private static void PlayUnlockStinger(string clipName)
        {
            if (string.IsNullOrWhiteSpace(clipName))
                clipName = "Flames of Blue 3";

            try
            {
                var clip = ExpansionAudioService.GetClip(clipName) ?? FindOrCacheAudioClip(clipName);
                if (clip == null && !string.Equals(clipName, "Flames of Blue 3", StringComparison.OrdinalIgnoreCase))
                    clip = ExpansionAudioService.GetClip("Flames of Blue 3") ?? FindOrCacheAudioClip("Flames of Blue 3");
                if (clip == null) return;

                if (_uiAudioSource == null)
                {
                    var go = new GameObject("CotR_PermanentUnlockAudio");
                    Object.DontDestroyOnLoad(go);
                    _uiAudioSource = go.AddComponent<AudioSource>();
                    _uiAudioSource.playOnAwake = false;
                    _uiAudioSource.spatialBlend = 0f; // pure 2D UI fanfare
                }
                ExpansionAudioService.BindMixerGroup(_uiAudioSource, MixerBus.Gameplay);

                _uiAudioSource.PlayOneShot(clip, 0.85f);
                ExpansionAudioService.RecordOneShot(clip, _uiAudioSource.pitch, MixerBus.Gameplay, "UI");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[PermanentUnlockManager] Audio play failed: {ex.Message}");
            }
        }

        private static AudioClip FindOrCacheAudioClip(string clipName)
        {
            if (_clipCache.TryGetValue(clipName, out var cached) && cached != null)
                return cached;

            // One-shot discovery (never called per-frame — only when triggering an unlock!)
            var all = Resources.FindObjectsOfTypeAll<AudioClip>();
            for (int i = 0; i < all.Length; i++)
            {
                var c = all[i];
                if (c == null) continue;
                if (string.Equals(c.name, clipName, StringComparison.OrdinalIgnoreCase))
                {
                    _clipCache[clipName] = c;
                    return c;
                }
            }
            return null;
        }
    }
}
