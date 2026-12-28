using System;
using BluePrinceExpansion.Powers;
using BluePrinceRooms;
using Il2Cpp;
using UnityEngine;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.World
{
    public sealed partial class ReddingtonZoneController : IExpansionModule
    {
        // ====================================================================
        // Cinematic First-Person Paraglider Approach into Reddington Market
        // (Fade in high over South Valley -> Curved Banking Glide -> Parapet
        //  Flare -> Soft Touchdown on Glider Terrace -> Fold Wings & Release)
        // ====================================================================

        private enum GlideArrivalPhase
        {
            Idle = 0,
            GlidingApproach = 1,
            TouchdownSettle = 2
        }

        private const string GlideArrivalMenuLockOwner = "Reddington.GlideArrival";

        // Choreography timings (seconds) — brisk, scenic ~5.25s post-black glide into Market Square
        private const float GlideFlightDur = 4.65f;
        private const float GlideFadeInDur = 0.85f;
        private const float GlideTouchdownSettleDur = 0.58f;

        // Flight geometry in Reddington-local space (relative to ReddingtonOrigin = (400, 50, 400))
        // Starts over South Valley meadows (-9.5, 16.5, -62.0), banks smoothly inward to X=0,
        // clears the Glider Terrace South parapet (Z=-8.15, top=1.12m) with >0.5m foot clearance,
        // and flares gently onto LocalGliderSpawn (0.0, 0.08, -5.2) facing due North at the Bell Tower.
        private const float GlideStartLocalX = -9.5f;
        private const float GlideStartLocalY = 16.5f;
        private const float GlideStartLocalZ = -62.0f;
        private const float GlideStartYawDeg = 9.0f;
        private const float GlideFovBoostDeg = 4.0f;

        private GlideArrivalPhase _glidePhase = GlideArrivalPhase.Idle;
        private float _glideElapsed;
        private Vector3 _glideLandPos;
        private float _glideLandLocalY;
        private bool _glidePlayedFlareSfx;
        private bool _glidePlayedTouchdownSfx;

        private GameObject _glidePlayer;
        private CharacterController _glideCc;
        private FirstPersonController _glideFpc;
        private Camera _glideCam;
        private float _glideSavedCamFov = 60f;
        private bool _glideHasSavedFov;

        private Camera _glideHudCam;
        private bool _glideSavedHudCamEnabled;
        private bool _glideHudHidden;
        private bool _glidePlayerFrozen;

        private AudioSource _glideWindAudio;

        public static bool IsGlideArrivalActive =>
            _instance != null && _instance._glidePhase != GlideArrivalPhase.Idle;

        private void FreezePlayerForGlideArrival()
        {
            if (_glidePlayerFrozen) return;
            _glidePlayerFrozen = true;

            NativeBlueprintUi.SetVanillaMenuLock(GlideArrivalMenuLockOwner, true, blockEscape: true, blockTab: true);

            _glidePlayer = ExpansionSceneCache.GetPlayerObject();
            if (_glidePlayer != null)
            {
                _glideFpc = _glidePlayer.GetComponent<FirstPersonController>();
                _glideCc = _glidePlayer.GetComponent<CharacterController>();

                if (_glideFpc != null)
                {
                    _glideFpc.m_MoveDir = Vector3.zero;
                    _glideFpc.enabled = false;
                }
                if (_glideCc != null)
                    _glideCc.enabled = false;
            }

            _glideCam = ExpansionSceneCache.GetFirstPersonCamera();
            if (_glideCam != null && !_glideHasSavedFov)
            {
                _glideSavedCamFov = _glideCam.fieldOfView;
                _glideHasSavedFov = true;
            }

            if (_glideHudCam == null)
            {
                var sysGo = GameBridge.FindSceneObject("__SYSTEM");
                var hudTf = sysGo != null ? sysGo.transform.Find("HUD/UI OVERLAY CAM - on top Layer 13") : null;
                if (hudTf != null)
                    _glideHudCam = hudTf.GetComponent<Camera>();
            }
            if (_glideHudCam != null && !_glideHudHidden)
            {
                _glideSavedHudCamEnabled = _glideHudCam.enabled;
                _glideHudCam.enabled = false;
                _glideHudHidden = true;
            }

            NativeBlueprintUi.SetGlobalCursorIndex(0);
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }

        private bool BeginGlideArrivalSequence()
        {
            FreezePlayerForGlideArrival();

            if (_glidePlayer == null)
                _glidePlayer = ExpansionSceneCache.GetPlayerObject();
            if (_glidePlayer == null)
            {
                ReleasePlayerAfterGlideArrival();
                return false;
            }

            if (_glideCc == null) _glideCc = _glidePlayer.GetComponent<CharacterController>();
            if (_glideFpc == null) _glideFpc = _glidePlayer.GetComponent<FirstPersonController>();
            if (_glideCam == null) _glideCam = ExpansionSceneCache.GetFirstPersonCamera();
            if (_glideCam != null && !_glideHasSavedFov)
            {
                _glideSavedCamFov = _glideCam.fieldOfView;
                _glideHasSavedFov = true;
            }

            float standOffset = _glideCc != null
                ? Mathf.Max(0.95f, (_glideCc.height * 0.5f) - _glideCc.center.y + _glideCc.skinWidth + 0.02f)
                : 1.05f;
            _glideLandLocalY = LocalGliderSpawn.y + standOffset;
            _glideLandPos = ReddingtonOrigin + new Vector3(LocalGliderSpawn.x, _glideLandLocalY, LocalGliderSpawn.z);

            _glidePhase = GlideArrivalPhase.GlidingApproach;
            _glideElapsed = 0f;
            _glidePlayedFlareSfx = false;
            _glidePlayedTouchdownSfx = false;

            CustomZoneTransitionController.SuppressNextStepDeduction(GlideFlightDur + GlideTouchdownSettleDur + 3.0f);

            // Position Simon mid-flight behind the solid black curtain with wings already catching the mountain wind
            ApplyGlidePose(
                ReddingtonOrigin + new Vector3(GlideStartLocalX, GlideStartLocalY, GlideStartLocalZ),
                GlideStartYawDeg,
                pitchDeg: 9.5f,
                rollDeg: 3.2f,
                fovBoostDeg: GlideFovBoostDeg);
            NativeBlueprintUi.SetParagliderWingsPose(
                1f,
                1f,
                verticalOffsetPx: -24f,
                extraSpreadDeg: -4.2f,
                swayDeg: 0f,
                alpha: 1f,
                bankDeg: 3.2f);
            NativeBlueprintUi.SetScreenCurtain(1f);

            StartGlideWindAudio();
            Physics.SyncTransforms();

            ExpansionCore.DebugInfo(
                $"[Reddington] Starting first-person glide arrival into Reddington Market (landPos={_glideLandPos}).");
            return true;
        }

        private void TickGlideArrivalSequence()
        {
            if (GridManager.Instance == null || _glidePlayer == null)
            {
                CancelGlideArrivalSequence();
                return;
            }

            if (NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen())
                NativeBlueprintUi.CloseVanillaBlueprintMenu();

            // Keep player controller & cursor strictly locked throughout the glide
            if (_glideFpc != null && _glideFpc.enabled)
            {
                _glideFpc.m_MoveDir = Vector3.zero;
                _glideFpc.enabled = false;
            }
            if (_glideCc != null && _glideCc.enabled)
                _glideCc.enabled = false;

            NativeBlueprintUi.SetGlobalCursorIndex(0);
            if (Cursor.lockState != CursorLockMode.Locked) Cursor.lockState = CursorLockMode.Locked;
            if (Cursor.visible) Cursor.visible = false;

            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            _glideElapsed += dt;

            switch (_glidePhase)
            {
                case GlideArrivalPhase.GlidingApproach:
                {
                    float t = _glideElapsed;
                    float u = Mathf.Clamp01(t / GlideFlightDur);
                    float inv = 1f - u;

                    // Fade smoothly out of black curtain into the misty alpine valley
                    if (t < GlideFadeInDur)
                    {
                        float fu = 1f - Mathf.Clamp01(t / GlideFadeInDur);
                        NativeBlueprintUi.SetScreenCurtain(fu * fu);
                    }
                    else
                    {
                        NativeBlueprintUi.SetScreenCurtain(0f);
                    }

                    // Continuous C2-smooth decelerating glide trajectory into Glider Terrace
                    float forwardS = 1f - Mathf.Pow(Mathf.Max(0f, inv), 1.65f);
                    float altRem = Mathf.Pow(Mathf.Max(0f, inv), 1.35f);
                    float latRem = Mathf.Pow(Mathf.Max(0f, inv), 2.15f);

                    float lx = GlideStartLocalX * latRem;
                    float lz = Mathf.Lerp(GlideStartLocalZ, LocalGliderSpawn.z, forwardS);
                    float thermalBob = Mathf.Sin(t * 1.9f) * 0.20f * inv * inv;
                    float ly = _glideLandLocalY + (GlideStartLocalY - _glideLandLocalY) * altRem + thermalBob;

                    // Yaw smoothly aligns from +9.0 deg (looking toward Bell Tower from SW valley) to due North (0 deg)
                    float yawNorm = Mathf.Clamp01(1f - u / 0.88f);
                    float yawDeg = GlideStartYawDeg * Mathf.Pow(Mathf.Max(0f, yawNorm), 1.75f);

                    // Pitch looks across village rooftops -> pulls gently nose-up for braking flare over terrace -> 0 deg at touchdown
                    float approachPitch = Mathf.Lerp(9.5f, 3.5f, SmoothStep(0f, 0.72f, u));
                    float flarePhase = SmoothStep(0.68f, 1.00f, u);
                    float flareAmt = Mathf.Sin(Mathf.PI * flarePhase);
                    float flarePitchLift = flareAmt * -5.8f;
                    float pitchDeg = approachPitch * (1f - SmoothStep(0.86f, 1.00f, u)) + flarePitchLift;

                    // Gentle left bank matching the curved inward turn, leveling cleanly to 0 deg before parapet crossing
                    float turnBank = 3.2f * (1f - SmoothStep(0.20f, 0.84f, u));
                    float windRoll = Mathf.Sin(t * 2.1f) * 0.75f * inv * inv;
                    float rollDeg = turnBank + windRoll;

                    // Subtle airspeed FOV boost tapering smoothly back to baseline during the flare
                    float fovBoost = GlideFovBoostDeg * (1f - SmoothStep(0.60f, 1.00f, u));

                    ApplyGlidePose(ReddingtonOrigin + new Vector3(lx, ly, lz), yawDeg, pitchDeg, rollDeg, fovBoost);

                    // Keep emerald wings anchored cleanly off the bottom frame, lifting smoothly on flare, and beginning fold at touchdown
                    float preFold = SmoothStep(0.94f, 1.00f, u);
                    float wingOpen = Mathf.Lerp(1.0f, 0.86f, preFold);
                    float wingVert = -24f + 18f * flareAmt + Mathf.Sin(t * 2.6f) * 3.0f * inv - 14f * SmoothStep(0.90f, 1.00f, u);
                    float extraSpread = (-4.2f - 3.6f * flareAmt) * (1f - SmoothStep(0.92f, 1.00f, u));
                    float glideSway = (Mathf.Sin(t * 4.0f) * 1.3f + Mathf.Sin(t * 7.3f) * 0.40f) * (0.35f + 0.65f * inv);
                    NativeBlueprintUi.SetParagliderWingsPose(
                        wingOpen,
                        wingOpen,
                        verticalOffsetPx: wingVert,
                        extraSpreadDeg: extraSpread,
                        swayDeg: glideSway,
                        alpha: 1f,
                        bankDeg: rollDeg);

                    // Wind rush volume & pitch follow airspeed smoothly into Reddington's ambient wind bed
                    UpdateGlideWindAudio(t, u);

                    // Wing-flare flutter as Simon brakes over the Glider Terrace parapet
                    if (!_glidePlayedFlareSfx && u >= 0.74f)
                    {
                        _glidePlayedFlareSfx = true;
                        ExpansionAudioService.PlayOneShot2D("Wing Flutter", 0.42f, 0.92f, MixerBus.Gameplay);
                    }

                    // Soft leather tuck + cobblestone boot tap right as boots meet Glider Terrace
                    if (!_glidePlayedTouchdownSfx && u >= 0.97f)
                    {
                        _glidePlayedTouchdownSfx = true;
                        NuanceParaglider.PlaySoftLandingAudio();
                        ExpansionAudioService.PlayOneShot2D("Stone 1", 0.48f, 0.95f, MixerBus.Player);
                    }

                    if (t >= GlideFlightDur)
                    {
                        StopGlideWindAudio();
                        _glidePhase = GlideArrivalPhase.TouchdownSettle;
                        _glideElapsed = 0f;
                    }
                    break;
                }

                case GlideArrivalPhase.TouchdownSettle:
                {
                    float t = _glideElapsed;
                    float nodU = Mathf.Clamp01(t / 0.34f);
                    float pitchNod = Mathf.Sin(Mathf.PI * nodU) * 1.9f;

                    ApplyGlidePose(_glideLandPos, yawDeg: 0f, pitchDeg: pitchNod, rollDeg: 0f, fovBoostDeg: 0f);

                    // Finish folding paraglider wings cleanly off-screen as Simon steadies on the cobbles
                    float foldU = Mathf.Clamp01(t / 0.48f);
                    float foldEase = foldU * foldU * (3f - 2f * foldU);
                    float wingOpen = 0.86f * (1f - foldEase);
                    if (wingOpen > 0.002f)
                    {
                        NativeBlueprintUi.SetParagliderWingsPose(
                            wingOpen,
                            wingOpen,
                            verticalOffsetPx: Mathf.Lerp(-38f, -56f, foldEase),
                            extraSpreadDeg: 0f,
                            swayDeg: 0f,
                            alpha: 1f,
                            bankDeg: 0f);
                    }
                    else
                    {
                        NativeBlueprintUi.HideParagliderWings();
                    }

                    if (t >= GlideTouchdownSettleDur)
                    {
                        FinishGlideArrivalSequence();
                    }
                    break;
                }
            }
        }

        private void ApplyGlidePose(Vector3 worldPos, float yawDeg, float pitchDeg, float rollDeg, float fovBoostDeg)
        {
            if (_glidePlayer != null)
            {
                _glidePlayer.transform.position = worldPos;
                _glidePlayer.transform.rotation = Quaternion.Euler(0f, yawDeg, 0f);
            }
            if (_glideCam != null)
            {
                _glideCam.transform.localRotation = Quaternion.Euler(pitchDeg, 0f, rollDeg);
                if (_glideHasSavedFov)
                    _glideCam.fieldOfView = _glideSavedCamFov + fovBoostDeg;
            }
        }

        private void FinishGlideArrivalSequence()
        {
            StopGlideWindAudio();
            NativeBlueprintUi.HideParagliderWings();
            NativeBlueprintUi.SetScreenCurtain(0f);

            if (_glidePlayer != null)
            {
                _glidePlayer.transform.position = _glideLandPos;
                _glidePlayer.transform.rotation = Quaternion.Euler(0f, 0f, 0f);
                Physics.SyncTransforms();
            }
            if (_glideCam != null)
            {
                _glideCam.transform.localRotation = Quaternion.identity;
                if (_glideHasSavedFov)
                    _glideCam.fieldOfView = _glideSavedCamFov;
            }

            _glidePhase = GlideArrivalPhase.Idle;
            _glideElapsed = 0f;

            ReleasePlayerAfterGlideArrival();
            CustomZoneTransitionController.SyncZoneAtCurrentPlayerPosWithoutStep();

            ExpansionCore.DebugInfo($"[Reddington] Completed glide arrival landing in Reddington Market at {_glideLandPos}.");
        }

        private void ReleasePlayerAfterGlideArrival()
        {
            NativeBlueprintUi.SetVanillaMenuLock(GlideArrivalMenuLockOwner, false);

            if (_glideHudHidden && _glideHudCam != null)
            {
                try { _glideHudCam.enabled = _glideSavedHudCamEnabled; } catch { }
            }
            _glideHudHidden = false;

            if (_glideCam != null && _glideHasSavedFov)
            {
                try { _glideCam.fieldOfView = _glideSavedCamFov; } catch { }
            }
            _glideHasSavedFov = false;

            var player = _glidePlayer != null ? _glidePlayer : ExpansionSceneCache.GetPlayerObject();
            var cc = _glideCc != null ? _glideCc : (player != null ? player.GetComponent<CharacterController>() : null);
            var fpc = _glideFpc != null ? _glideFpc : (player != null ? player.GetComponent<FirstPersonController>() : null);

            if (cc != null)
                cc.enabled = true;

            if (player != null && fpc != null)
            {
                var cam = _glideCam != null ? _glideCam : ExpansionSceneCache.GetFirstPersonCamera();
                if (cam != null && cam.transform.IsChildOf(player.transform) && fpc.m_MouseLook != null)
                    fpc.m_MouseLook.Init(player.transform, cam.transform);

                fpc.m_MoveDir = Vector3.zero;
                fpc.enabled = true;
            }

            _glidePlayer = null;
            _glideCc = null;
            _glideFpc = null;
            _glideCam = null;
            _glidePlayerFrozen = false;

            NativeBlueprintUi.SetGlobalCursorIndex(2);
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }

        private void CancelGlideArrivalSequence()
        {
            StopGlideWindAudio();

            bool wasActive = _glidePhase != GlideArrivalPhase.Idle || _glidePlayerFrozen;
            _glidePhase = GlideArrivalPhase.Idle;
            _glideElapsed = 0f;

            if (wasActive)
            {
                NativeBlueprintUi.HideParagliderWings();
                NativeBlueprintUi.SetScreenCurtain(0f);
                ReleasePlayerAfterGlideArrival();
            }
        }

        private void StartGlideWindAudio()
        {
            try
            {
                var clip = ExpansionAudioService.GetClip("Wind EXT 1")
                        ?? ExpansionAudioService.GetClip("Windy Shaft")
                        ?? ExpansionAudioService.GetClip("Front_Drive_Medium_Wind_Loop");
                if (clip == null) return;

                if (_glideWindAudio == null)
                {
                    var go = new GameObject("CotR_Reddington_GlideWindAudio");
                    if (_zoneRoot != null)
                        go.transform.SetParent(_zoneRoot.transform, false);
                    _glideWindAudio = go.AddComponent<AudioSource>();
                    _glideWindAudio.playOnAwake = false;
                    _glideWindAudio.loop = true;
                    _glideWindAudio.spatialBlend = 0f;
                    ExpansionAudioService.BindMixerGroup(_glideWindAudio, MixerBus.ExteriorAmbience);
                }

                _glideWindAudio.clip = clip;
                _glideWindAudio.volume = 0f;
                _glideWindAudio.pitch = 1.18f;
                _glideWindAudio.Play();
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[Reddington] StartGlideWindAudio note: {ex.Message}");
            }
        }

        private void UpdateGlideWindAudio(float t, float u)
        {
            if (_glideWindAudio == null || !_glideWindAudio.isPlaying) return;

            float fadeIn = Mathf.Clamp01(t / 0.70f);
            float fadeOut = 1f - SmoothStep(0.72f, 1.00f, u);
            _glideWindAudio.volume = 0.40f * fadeIn * fadeOut;
            _glideWindAudio.pitch = Mathf.Lerp(1.18f, 0.96f, SmoothStep(0.35f, 1.00f, u));
        }

        private void StopGlideWindAudio()
        {
            if (_glideWindAudio != null && _glideWindAudio.isPlaying)
                _glideWindAudio.Stop();
        }
    }
}
