using System;
using System.Collections.Generic;
using BluePrinceRooms;
using Il2Cpp;
using UnityEngine;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.Powers
{
    /// <summary>
    /// Nuance — Paraglider (Priority 35):
    /// Once per day while Nuance is equipped, primes native Blueprint Map targeting (with the compact
    /// 2D Paraglider cursor centered on the brass medallion circle) so the player can click any drafted
    /// room on today's Manor grid to launch an animated first-person air-drop:
    ///   1. Close Blueprint Menu &amp; lock player camera/position
    ///   2. Stereo two-wing leathery unfold SFX + Option B shoulder-swept wings unfolding onto screen
    ///   3. Soft crouch dip -&gt; sharp upward jump impulse with fade-to-black starting 25 ms into the jump
    ///   4. 1.0 s dark flight hold -&gt; spawn a few feet above destination room floor and fade in while descending
    /// </summary>
    public sealed partial class NuanceParaglider : IExpansionModule, ISigilPower
    {
        public string Name => "NuanceParaglider";
        public int Priority => 35;

        public RealmId Realm => RealmId.Nuance;
        public string ShortSummary => "Once per day, air-drop directly to any drafted room on today's Manor grid for 0 Steps.";
        public bool HasDirectActivation => true;
        public string ActivationButtonLabel => "Paraglider Air-Drop";

        private static readonly Vector3 OuterRoomPos = new Vector3(-33.7815f, -1.328f, 10.1183f);

        // Air-drop choreography timing constants (seconds) — tuned ~50% slower for weighty cinematic feel
        private const float CloseMenuDuration = 0.12f;
        private const float UnfoldWingSpan = 0.68f;
        private const float UnfoldRightLag = 0.17f;
        private const float UnfoldDuration = 1.20f;
        private const float CrouchDuration = 0.68f;
        private const float JumpFadeDelay = 0.045f;     // Brief beat into the jump before fade-to-black begins
        private const float JumpFadeRamp = 0.35f;       // Reaches solid black smoothly by 0.395 s
        private const float JumpPhaseDuration = 0.42f;
        private const float BlackHoldDuration = 1.50f;  // 1.5 s dark flight pause before arrival drop
        private const float DropFadeInDuration = 1.12f;
        private const float DropDescentDuration = 1.36f;
        private const float DropWingsFoldStart = 0.96f;
        private const float DropPhaseDuration = 1.64f;

        private const float CrouchDipMeters = 0.38f;
        private const float DefaultDropHeightMeters = 2.80f; // 2x higher (~9.2 ft above standing height, ceiling-clamped)

        private enum AirDropPhase
        {
            None = 0,
            ClosingMenu = 1,
            UnfoldingWings = 2,
            Crouching = 3,
            JumpingAndFadeOut = 4,
            BlackHold = 5,
            DescendingAndFadeIn = 6
        }

        private sealed class DraftedRoomEntry
        {
            public string DisplayName;
            public string Coord;
            public int OrderIndex;
            public Transform RoomTransform;
        }

        private static NuanceParaglider _instance;

        private int _usesRemainingToday = 1;

        public static int UsesRemainingToday => _instance != null ? Math.Max(0, _instance._usesRemainingToday) : 0;

        public static void GrantMandateBonusUseToday()
        {
            if (_instance == null) return;
            _instance._usesRemainingToday++;
            ExpansionCore.DebugInfo($"[NuanceParaglider] Mandate of the Realms -> +1 air-drop use ({_instance._usesRemainingToday} remaining today).");
        }

        internal static void CaptureQuickSave(QuickSave.PowersQuickSaveData dst)
        {
            if (dst == null || _instance == null) return;
            dst.NuanceUsesRemaining = _instance._usesRemainingToday;
        }

        internal static void RestoreQuickSave(QuickSave.PowersQuickSaveData src)
        {
            if (src == null || _instance == null) return;
            _instance._usesRemainingToday = Math.Max(0, src.NuanceUsesRemaining);
            _instance.AbortAirDrop(restoreControls: false);
            _instance.ResetReddingtonVistaForNewDay();
        }
        private readonly List<DraftedRoomEntry> _rooms = new List<DraftedRoomEntry>();

        // Active air-drop animation state (zero allocations during OnUpdate)
        private AirDropPhase _phase = AirDropPhase.None;
        private float _phaseElapsed;
        private DraftedRoomEntry _targetEntry;
        private GameObject _lockedPlayer;
        private CharacterController _lockedCc;
        private FirstPersonController _lockedFpc;
        private Camera _lockedCam;
        private Vector3 _startPlayerPos;
        private Quaternion _lockedPlayerRot;
        private float _baseCamPitchDeg;
        private float _crouchStartY;
        private bool _destPrepared;
        private bool _playedLandingSfx;
        private bool _airDropToReddington;
        private Vector3 _destLandPos;
        private float _destDropHeight = DefaultDropHeightMeters;

        // Lazily synthesized stereo SFX clips (DontUnloadUnusedAsset)
        private static AudioSource _sfxSource;
        private static AudioClip _clipWingsUnfold;
        private static AudioClip _clipJumpLift;
        private static AudioClip _clipSoftLand;

        public static bool IsAirDropActive { get; private set; }

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            try
            {
                _instance = this;
                _usesRemainingToday = 1;
                _rooms.Clear();
                AbortAirDrop(restoreControls: false);
                ResetReddingtonVistaForNewDay();
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[NuanceParaglider] Initialize failed: {ex}");
            }
        }

        public void OnNewDay(int dayNumber)
        {
            try
            {
                _usesRemainingToday = 1;
                _rooms.Clear();
                AbortAirDrop(restoreControls: false);
                ResetReddingtonVistaForNewDay();
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[NuanceParaglider] OnNewDay failed: {ex}");
            }
        }

        public void OnUpdate()
        {
            if (_phase == AirDropPhase.None)
            {
                TickReddingtonVistaInteraction();
                return;
            }

            try
            {
                if (GridManager.Instance == null || _lockedPlayer == null)
                {
                    AbortAirDrop(restoreControls: true);
                    return;
                }

                TickAirDrop(Mathf.Min(Time.unscaledDeltaTime, 0.05f));
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[NuanceParaglider] TickAirDrop failed: {ex}");
                AbortAirDrop(restoreControls: true);
            }
        }


        public string GetStatusLine()
        {
            if (_usesRemainingToday <= 0)
                return "Paraglider: Used today (recharges tomorrow morning)";
            return _usesRemainingToday == 1
                ? "Paraglider: Ready (1 air-drop remaining today, 0 Steps)"
                : $"Paraglider: Ready ({_usesRemainingToday} air-drops remaining today, 0 Steps)";
        }

        public bool CanActivateNow(out string reasonIfNot)
        {
            if (_phase != AirDropPhase.None)
            {
                reasonIfNot = "Paraglider air-drop is already in progress.";
                return false;
            }

            if (!SigilManager.IsEquipped(RealmId.Nuance))
            {
                reasonIfNot = "Nuance Sigil must be equipped to use the Paraglider.";
                return false;
            }

            if (_usesRemainingToday <= 0)
            {
                reasonIfNot = "Paraglider has already been used today (recharges tomorrow).";
                return false;
            }

            if (FindPlayer() == null)
            {
                reasonIfNot = "Player controller not found.";
                return false;
            }

            RefreshDraftedRooms();
            if (_rooms.Count == 0 && !IsGreenMoraJaiWindActive())
            {
                reasonIfNot = "No active drafted Manor rooms available to glide to yet.";
                return false;
            }

            reasonIfNot = null;
            return true;
        }

        private static bool IsGreenMoraJaiWindActive()
        {
            return MoraJaiHouseManager.ActivatedColorToday == MoraJaiColor.Green ||
                   WeatherAndGroundsController.ActiveWeatherColor == MoraJaiColor.Green;
        }

        public void Activate()
        {
            try
            {
                if (!CanActivateNow(out _))
                    return;

                RefreshDraftedRooms();

                if (SigilUiController.IsBlueprintMenuOpen() &&
                    SigilUiController.BeginBlueprintMapTargeting(
                        "NUANCE PARAGLIDER — CLICK A DRAFTED ROOM (ESC TO CANCEL)",
                        coord => TryWarpToCoord(coord),
                        useParagliderCursor: true))
                {
                    if (IsGreenMoraJaiWindActive())
                    {
                        NativeBlueprintUi.ShowReddingtonGlideThumbnail(GlideToReddington);
                    }
                    return;
                }

                // never open a vertical room-list modal; Paraglider targets tiles directly on the Blueprint Map.
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[NuanceParaglider] Activate failed: {ex}");
            }
        }

        private void GlideToReddington()
        {
            if (_usesRemainingToday <= 0 || !SigilManager.IsEquipped(RealmId.Nuance) || _phase != AirDropPhase.None) return;

            var player = FindPlayer();
            if (player == null)
            {
                _usesRemainingToday = Math.Max(0, _usesRemainingToday - 1);
                World.ExpansionAudioService.PlayOneShot2D("Wing Flutter", 0.68f, 0.95f, World.MixerBus.Gameplay);
                World.CustomZoneTransitionController.SuppressNextStepDeduction(10.0f);
                World.ReddingtonZoneController.EnterReddingtonByGlider();
                return;
            }

            _usesRemainingToday = Math.Max(0, _usesRemainingToday - 1);
            _targetEntry = null;
            _airDropToReddington = true;
            _lockedPlayer = player;
            _lockedCc = player.GetComponent<CharacterController>();
            _lockedFpc = player.GetComponent<FirstPersonController>();
            _lockedCam = BluePrinceFramework.Scene.GameSceneCache.GetPlayerCamera() ?? Camera.main;

            _startPlayerPos = player.transform.position;
            _lockedPlayerRot = player.transform.rotation;
            _baseCamPitchDeg = _lockedCam != null ? NormalizeSignedAngle(_lockedCam.transform.localEulerAngles.x) : 0f;
            _crouchStartY = _startPlayerPos.y;
            _destPrepared = false;
            _playedLandingSfx = false;

            _phase = AirDropPhase.ClosingMenu;
            _phaseElapsed = 0f;
            IsAirDropActive = true;

            EnforceCameraAndPositionLock(_startPlayerPos, _baseCamPitchDeg);
            NativeBlueprintUi.HideParagliderWings();
            NativeBlueprintUi.SetScreenCurtain(0f);
            ExpansionCore.DebugInfo("[NuanceParaglider] Starting Blueprint-triggered wing takeoff toward Reddington!");
        }

        internal static void PlaySoftLandingAudio()
        {
            PlaySfx(EnsureSoftLandClip(), 0.55f);
        }

        private bool TryWarpToCoord(string coord)
        {
            if (string.IsNullOrWhiteSpace(coord)) return false;
            if (_usesRemainingToday <= 0 || !SigilManager.IsEquipped(RealmId.Nuance) || _phase != AirDropPhase.None) return true;

            RefreshDraftedRooms();

            for (int i = 0; i < _rooms.Count; i++)
            {
                if (string.Equals(_rooms[i].Coord, coord, StringComparison.OrdinalIgnoreCase))
                {
                    return BeginAirDrop(_rooms[i]);
                }
            }

            // Allow landing at Entrance Hall (C1) if clicked directly on the Blueprint map
            if (string.Equals(coord, "C1", StringComparison.OrdinalIgnoreCase))
            {
                var eh = ExpansionSceneCache.GetEntranceHall() ?? GameBridge.FindSceneObject("Entrance Hall");
                if (eh != null)
                {
                    return BeginAirDrop(new DraftedRoomEntry
                    {
                        DisplayName = "Entrance Hall",
                        Coord = "C1",
                        RoomTransform = eh.transform
                    });
                }
            }

            return false;
        }

        private void RefreshDraftedRooms()
        {
            _rooms.Clear();
            var seenIds = new HashSet<int>();
            var nameCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            // Anchor 10m Manor grid to Entrance Hall (C1 = col 2, rank 1 -> A1 origin = (15, 15))
            GetManorGridOrigin(out float originX, out float originZ);

            var pool = ExpansionSceneCache.GetRoomSpawnPools();
            if (pool != null)
            {
                Transform poolT = pool.transform;
                for (int i = 0; i < poolT.childCount; i++)
                {
                    var ch = poolT.GetChild(i);
                    TryAddCandidateRoom(ch, originX, originZ, seenIds, nameCounts);
                }
            }

            // Belt-and-suspenders: include any active instantiated Manor rooms tracked by GridManager
            var gm = GridManager.Instance;
            var instList = gm?.InstantiatedRoomList;
            if (instList != null)
            {
                for (int i = 0; i < instList.Count; i++)
                {
                    var r = instList[i];
                    if (r != null) TryAddCandidateRoom(r.transform, originX, originZ, seenIds, nameCounts);
                }
            }

            // Disambiguate duplicate rooms (e.g., Chamber of Mirrors copies)
            var seenNameIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < _rooms.Count; i++)
            {
                string baseName = _rooms[i].DisplayName;
                if (nameCounts.TryGetValue(baseName, out int total) && total > 1)
                {
                    int idx = seenNameIndex.TryGetValue(baseName, out int cur) ? cur + 1 : 1;
                    seenNameIndex[baseName] = idx;
                    _rooms[i].DisplayName = $"{baseName} (#{idx})";
                }
            }

            _rooms.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
        }

        private static void GetManorGridOrigin(out float originX, out float originZ)
        {
            // Verified against level2 /ROOMS/Entrance Hall = (35, 0, 15) and /__SYSTEM/THE GRID/Tile 1..45:
            // A1 = (15, 0, 15), C1 = (35, 0, 15), E9 = (55, 0, 95) with 10m tile pitch.
            originX = 15f;
            originZ = 15f;
            var entrance = ExpansionSceneCache.GetEntranceHall();
            if (entrance != null)
            {
                originX = entrance.transform.position.x - 20f;
                originZ = entrance.transform.position.z;
            }
        }

        private void TryAddCandidateRoom(Transform ch, float originX, float originZ, HashSet<int> seenIds, Dictionary<string, int> nameCounts)
        {
            if (ch == null || !ch.gameObject.activeInHierarchy) return;
            int id = ch.gameObject.GetInstanceID();
            if (!seenIds.Add(id)) return;

            // Exclude Outer Room and deep underground / parked pooled rooms outside the Manor grid
            if (Vector3.Distance(ch.position, OuterRoomPos) < 2.5f) return;
            if (ch.position.y < -4.0f) return;

            string coord = WorldPosToCoord(ch.position, originX, originZ);
            if (string.IsNullOrEmpty(coord)) return;

            string display = FormatRoomName(ch.name);
            if (string.IsNullOrEmpty(display)) return;

            nameCounts[display] = nameCounts.TryGetValue(display, out int c) ? c + 1 : 1;
            _rooms.Add(new DraftedRoomEntry
            {
                DisplayName = display,
                Coord = coord,
                OrderIndex = _rooms.Count,
                RoomTransform = ch
            });
        }

        private static string WorldPosToCoord(Vector3 worldPos, float originX, float originZ)
        {
            float gx = (worldPos.x - originX) / 10f;
            float gz = (worldPos.z - originZ) / 10f;
            int colIdx = Mathf.RoundToInt(gx);
            int rankIdx = Mathf.RoundToInt(gz);
            if (Mathf.Abs(gx - colIdx) > 0.35f || Mathf.Abs(gz - rankIdx) > 0.35f)
                return "";

            if (colIdx >= 0 && colIdx <= 4 && rankIdx >= 0 && rankIdx <= 8)
            {
                char colChar = (char)('A' + colIdx);
                return $"{colChar}{rankIdx + 1}";
            }
            return "";
        }

        // --------------------------------------------------------------------
        // Animated First-Person Air-Drop Choreography
        // --------------------------------------------------------------------
        private bool BeginAirDrop(DraftedRoomEntry entry)
        {
            if (entry == null || entry.RoomTransform == null || !entry.RoomTransform.gameObject.activeInHierarchy)
                return false;

            var player = FindPlayer();
            if (player == null)
                return false;

            _usesRemainingToday = Math.Max(0, _usesRemainingToday - 1);
            _targetEntry = entry;
            _lockedPlayer = player;
            _lockedCc = player.GetComponent<CharacterController>();
            _lockedFpc = player.GetComponent<FirstPersonController>();
            _lockedCam = BluePrinceFramework.Scene.GameSceneCache.GetPlayerCamera() ?? Camera.main;

            _startPlayerPos = player.transform.position;
            _lockedPlayerRot = player.transform.rotation;
            _baseCamPitchDeg = _lockedCam != null ? NormalizeSignedAngle(_lockedCam.transform.localEulerAngles.x) : 0f;
            _crouchStartY = _startPlayerPos.y;
            _destPrepared = false;
            _playedLandingSfx = false;
            _airDropToReddington = false;
            _destLandPos = entry.RoomTransform.position + new Vector3(0f, 1.08f, 0f);
            _destDropHeight = DefaultDropHeightMeters;

            _phase = AirDropPhase.ClosingMenu;
            _phaseElapsed = 0f;
            IsAirDropActive = true;

            EnforceCameraAndPositionLock(_startPlayerPos, _baseCamPitchDeg);
            NativeBlueprintUi.HideParagliderWings();
            NativeBlueprintUi.SetScreenCurtain(0f);

            ExpansionCore.DebugInfo($"[NuanceParaglider] Starting animated air-drop to '{entry.DisplayName}' ({entry.Coord}).");
            return true;
        }

        private void TickAirDrop(float dt)
        {
            _phaseElapsed += dt;

            // Keep Blueprint Menu closed if still open after initial trigger
            if (NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen())
                NativeBlueprintUi.CloseVanillaBlueprintMenu();

            switch (_phase)
            {
                case AirDropPhase.ClosingMenu:
                {
                    EnforceCameraAndPositionLock(_startPlayerPos, _baseCamPitchDeg);
                    if (_phaseElapsed >= CloseMenuDuration)
                    {
                        _phase = AirDropPhase.UnfoldingWings;
                        _phaseElapsed = 0f;
                        PlaySfx(EnsureWingsUnfoldClip(), 0.72f);
                        World.ExpansionAudioService.PlayOneShot2D("Wing Flutter", 0.65f, 1.0f, World.MixerBus.Gameplay);
                    }
                    break;
                }

                case AirDropPhase.UnfoldingWings:
                {
                    EnforceCameraAndPositionLock(_startPlayerPos, _baseCamPitchDeg);

                    // Two physical wings unfolding in stereo sequence (left 0.00->0.68s, right 0.17->0.85s)
                    float leftU = Mathf.Clamp01(_phaseElapsed / UnfoldWingSpan);
                    float rightU = Mathf.Clamp01((_phaseElapsed - UnfoldRightLag) / UnfoldWingSpan);
                    float leftOpen = EaseOutBack(leftU, 1.35f);
                    float rightOpen = EaseOutBack(rightU, 1.35f);
                    float settleSway = Mathf.Sin(_phaseElapsed * 6.0f) * Mathf.Exp(-_phaseElapsed * 2.2f) * 1.6f;

                    NativeBlueprintUi.SetParagliderWingsPose(leftOpen, rightOpen, verticalOffsetPx: 0f, extraSpreadDeg: 0f, swayDeg: settleSway, alpha: 1f);

                    if (_phaseElapsed >= UnfoldDuration)
                    {
                        _phase = AirDropPhase.Crouching;
                        _phaseElapsed = 0f;
                        _crouchStartY = _startPlayerPos.y;
                    }
                    break;
                }

                case AirDropPhase.Crouching:
                {
                    float u = Mathf.Clamp01(_phaseElapsed / CrouchDuration);
                    float ease = u * u * (3f - 2f * u); // Smooth ease-in-out soft crouch anticipation
                    float y = _crouchStartY - CrouchDipMeters * ease;
                    float pitch = _baseCamPitchDeg + 2.8f * ease;

                    Vector3 pos = new Vector3(_startPlayerPos.x, y, _startPlayerPos.z);
                    EnforceCameraAndPositionLock(pos, pitch);

                    // Wings softly dip and tuck slightly as player bends knees
                    NativeBlueprintUi.SetParagliderWingsPose(
                        1f,
                        1f,
                        verticalOffsetPx: -54f * ease,
                        extraSpreadDeg: 5.5f * ease,
                        swayDeg: 0f,
                        alpha: 1f);

                    if (_phaseElapsed >= CrouchDuration)
                    {
                        _phase = AirDropPhase.JumpingAndFadeOut;
                        _phaseElapsed = 0f;
                        PlaySfx(EnsureJumpLiftClip(), 0.65f);
                        World.ExpansionAudioService.PlayOneShot2D("Wing Flutter", 0.50f, 0.85f, World.MixerBus.BackgroundFx);
                    }
                    break;
                }

                case AirDropPhase.JumpingAndFadeOut:
                {
                    float t = _phaseElapsed;
                    float u = Mathf.Clamp01(t / JumpPhaseDuration);

                    // Sharp upward jump launch impulse from crouched height (scaled cleanly to JumpPhaseDuration)
                    float jumpBaseY = _crouchStartY - CrouchDipMeters;
                    float rise = 5.4f * t - 2.2f * t * t;
                    float pitch = Mathf.Lerp(_baseCamPitchDeg + 2.8f, _baseCamPitchDeg - 5.5f, Mathf.Clamp01(u * 1.35f));

                    Vector3 pos = new Vector3(_startPlayerPos.x, jumpBaseY + rise, _startPlayerPos.z);
                    EnforceCameraAndPositionLock(pos, pitch);

                    // Wings flare sharply upward & wide with the leap
                    float flare = 1f - (1f - u) * (1f - u);
                    NativeBlueprintUi.SetParagliderWingsPose(
                        1f + 0.05f * flare,
                        1f + 0.05f * flare,
                        verticalOffsetPx: Mathf.Lerp(-54f, 62f, flare),
                        extraSpreadDeg: Mathf.Lerp(5.5f, -8.5f, flare),
                        swayDeg: 0f,
                        alpha: 1f);

                    // Fade to black beginning strictly 25 ms into the jump!
                    if (t >= JumpFadeDelay)
                    {
                        float fadeU = Mathf.Clamp01((t - JumpFadeDelay) / JumpFadeRamp);
                        NativeBlueprintUi.SetScreenCurtain(fadeU * fadeU * (3f - 2f * fadeU));
                    }

                    if (t >= JumpPhaseDuration)
                    {
                        NativeBlueprintUi.SetScreenCurtain(1f);
                        if (_airDropToReddington)
                        {
                            HandoffAirDropToReddington();
                            return;
                        }
                        _phase = AirDropPhase.BlackHold;
                        _phaseElapsed = 0f;
                    }
                    break;
                }

                case AirDropPhase.BlackHold:
                {
                    NativeBlueprintUi.SetScreenCurtain(1f);

                    if (!_destPrepared && _phaseElapsed >= 0.30f)
                    {
                        _destPrepared = true;
                        PrepareDestinationAndPositionPlayerHigh();
                    }

                    Vector3 holdPos = _destPrepared
                        ? new Vector3(_destLandPos.x, _destLandPos.y + _destDropHeight, _destLandPos.z)
                        : _lockedPlayer.transform.position;
                    EnforceCameraAndPositionLock(holdPos, _destPrepared ? 5.5f : _baseCamPitchDeg);

                    if (_phaseElapsed >= BlackHoldDuration)
                    {
                        if (!_destPrepared)
                        {
                            _destPrepared = true;
                            PrepareDestinationAndPositionPlayerHigh();
                        }
                        _phase = AirDropPhase.DescendingAndFadeIn;
                        _phaseElapsed = 0f;
                    }
                    break;
                }

                case AirDropPhase.DescendingAndFadeIn:
                {
                    float t = _phaseElapsed;

                    // Fade in smoothly while descending from a few feet above the destination floor
                    float fadeOutCurtain = 1f - Mathf.Clamp01(t / DropFadeInDuration);
                    NativeBlueprintUi.SetScreenCurtain(fadeOutCurtain * fadeOutCurtain);

                    // Buoyant paraglider descent curve (smooth fast drop into soft cushioned touchdown)
                    float dropU = Mathf.Clamp01(t / DropDescentDuration);
                    float easedDrop = 1f - Mathf.Pow(Mathf.Max(0f, 1f - dropU), 2.3f);
                    float curY = Mathf.Lerp(_destLandPos.y + _destDropHeight, _destLandPos.y, easedDrop);

                    // Subtle cushioned landing nod right at touchdown
                    float pitch = Mathf.Lerp(5.5f, 0f, dropU);
                    if (t > DropDescentDuration - 0.08f)
                    {
                        float landU = Mathf.Clamp01((t - (DropDescentDuration - 0.08f)) / 0.28f);
                        pitch += Mathf.Sin(Mathf.PI * landU) * 2.0f;
                    }

                    if (!_playedLandingSfx && t >= DropDescentDuration - 0.06f)
                    {
                        _playedLandingSfx = true;
                        PlaySfx(EnsureSoftLandClip(), 0.55f);
                        World.ExpansionAudioService.PlayOneShot2D("Stone 1", 0.45f, 0.95f, World.MixerBus.Player);
                    }

                    Vector3 pos = new Vector3(_destLandPos.x, curY, _destLandPos.z);
                    EnforceCameraAndPositionLock(pos, pitch);

                    // Keep wings visible catching the air during descent, then smoothly fold back off-screen on touchdown
                    float foldU = Mathf.Clamp01((t - DropWingsFoldStart) / (DropPhaseDuration - DropWingsFoldStart));
                    float wingOpen = 1f - foldU * foldU * (3f - 2f * foldU);
                    float glideSway = Mathf.Sin(t * 4.5f) * 2.0f * (1f - foldU);
                    float wingVert = Mathf.Lerp(38f, -12f, dropU);
                    NativeBlueprintUi.SetParagliderWingsPose(wingOpen, wingOpen, wingVert, extraSpreadDeg: -3.5f * (1f - dropU), swayDeg: glideSway, alpha: 1f);

                    if (t >= DropPhaseDuration)
                    {
                        FinishAirDrop();
                    }
                    break;
                }
            }
        }

        private struct DoorwayCandidate
        {
            public bool Valid;
            public Vector3 DoorWorldPos;
            public Vector3 InwardDir;
            public int SourcePriority;
            public string Label;
        }

        // World cardinal directions matching Manor grid: 0=+Z (North), 1=+X (East), 2=-Z (South), 3=-X (West)
        private static readonly Vector3[] WorldCardinals =
        {
            Vector3.forward,
            Vector3.right,
            Vector3.back,
            Vector3.left
        };
        private static readonly int[] WorldDeltaCol = { 0, 1, 0, -1 };
        private static readonly int[] WorldDeltaRank = { 1, 0, -1, 0 };
        private static readonly string[] WorldSideNames = { "N", "E", "S", "W" };

        // Physical local axes matching FennAriesWindowTape: 0=-Z, 1=-X, 2=+Z, 3=+X
        private static readonly Vector3[] PhysLocalDirs =
        {
            Vector3.back,
            Vector3.left,
            Vector3.forward,
            Vector3.right
        };

        // Preferred distances (meters) ahead of a doorway into the room: primary 1.20m clears door frames/swings
        // while staying on the flat threshold landing (Foundation ramps/mounds rise around ~1.5m), perimeter walkways
        // (Cloister, Pool), and shallow rooms (Lavatory, Closet).
        private static readonly float[] InwardLandingOffsets = { 1.20f, 1.45f, 1.00f, 1.75f, 0.85f };
        private static readonly int[] InwardOffsetBonuses = { 6, 5, 3, 2, 1 };

        private void PrepareDestinationAndPositionPlayerHigh()
        {
            if (_targetEntry == null || _targetEntry.RoomTransform == null) return;

            // Ensure Manor grid, room colliders, /TERRAIN, and surface EnableYCheck are restored when gliding up from Underground!
            BluePrinceFramework.Player.PlayerControlService.EnsureSurfaceWorldReady();

            // Wake destination room's cullable geometry, colliders, and Addressables meshes
            Transform roomTf = _targetEntry.RoomTransform;
            var cullable = roomTf.Find("_CULLABLE");
            if (cullable != null && !cullable.gameObject.activeSelf)
                cullable.gameObject.SetActive(true);
            var colliders = roomTf.Find("_COLLIDERS");
            if (colliders != null && !colliders.gameObject.activeSelf)
                colliders.gameObject.SetActive(true);
            try
            {
                var roomComp = roomTf.GetComponent<Room>();
                if (roomComp != null) AddressablesManager.Instance?.SetRoomMeshes(roomComp);
            }
            catch { /* non-fatal */ }

            Physics.SyncTransforms();

            Vector3 roomCenter = roomTf.position;
            float standOffset = ComputePlayerStandingOffset(_lockedCc);
            Vector3 landXZ = roomCenter;
            float floorY;
            Vector3 inwardDir = Vector3.zero;
            string chosenLabel = "center";

#if INCLUDE_WIP_B2
            // Path A Extradition Air-Drop for The Cells (Arch III): when Manor Boiler steam has blown open
            // EastCell's Y=3.78m ceiling ventilation grate, drop straight down the 1.10m x 1.10m chimney shaft
            // into EastCell's floor, bypassing normal doorway landing & ceiling clamping!
            if (Rooms.TheCellsLogic.TryGetParagliderHatchLanding(roomTf, standOffset, out Vector3 hatchLandPos, out float hatchDropH, out Quaternion hatchRot))
            {
                _destLandPos = hatchLandPos;
                _lockedPlayerRot = hatchRot;
                _destDropHeight = hatchDropH;
                chosenLabel = "cells-vent-hatch";
            }
            else
#endif
            {
                // Drop slightly ahead of one of the room's doors so we never land inside central pillars
                // (Foundation), gardens (Cloister), pools, or shallow back walls (Lavatory).
                ResolveDoorLandingSpot(roomTf, _lockedCc, out landXZ, out floorY, out inwardDir, out chosenLabel);

                _destLandPos = new Vector3(landXZ.x, floorY + standOffset, landXZ.z);
                if (inwardDir.sqrMagnitude > 0.01f)
                {
                    _lockedPlayerRot = Quaternion.LookRotation(inwardDir, Vector3.up);
                }

                // Place ~2.8 m (~9.2 ft, 2x higher) above intended standing location, safely clamped under the room ceiling
                float ceilingY = ProbeDestinationCeilingY(new Vector3(_destLandPos.x, floorY + 0.5f, _destLandPos.z));
                float maxSafeDrop = (ceilingY - floorY) - (standOffset + 0.68f);
                _destDropHeight = Mathf.Clamp(DefaultDropHeightMeters, 0.90f, Mathf.Max(0.95f, maxSafeDrop));
            }

            Vector3 spawnPos = new Vector3(_destLandPos.x, _destLandPos.y + _destDropHeight, _destLandPos.z);
            EnforceCameraAndPositionLock(spawnPos, 5.5f);
            Physics.SyncTransforms();

            ExpansionCore.DebugInfo(
                $"[NuanceParaglider] Resolved landing in '{_targetEntry.DisplayName}' ({_targetEntry.Coord}) via {chosenLabel}: " +
                $"landPos={_destLandPos}, dropH={_destDropHeight:F2}m.");
        }

        private static void ResolveDoorLandingSpot(
            Transform roomTf,
            CharacterController cc,
            out Vector3 landXZ,
            out float floorY,
            out Vector3 inwardDir,
            out string chosenLabel)
        {
            Vector3 roomCenter = roomTf.position;

            var candidates = new DoorwayCandidate[4];
            CollectRoomDoorways(roomTf, candidates);

            // Grid coordinates of this room for connected-neighbor doorway preference
            GetManorGridOrigin(out float originX, out float originZ);
            int roomCol = Mathf.RoundToInt((roomCenter.x - originX) / 10f);
            int roomRank = Mathf.RoundToInt((roomCenter.z - originZ) / 10f);
            bool validGridPos = roomCol >= 0 && roomCol <= 4 && roomRank >= 0 && roomRank <= 8;
            var gm = GridManager.Instance;

            // Blue Prince FPSController has radius ~0.15m; use at least 0.30m clearance margin so player isn't pressed against walls
            float capRadius = cc != null ? Mathf.Clamp(cc.radius + 0.14f, 0.28f, 0.42f) : 0.32f;
            float capHeight = cc != null ? Mathf.Clamp(cc.height, 1.60f, 2.10f) : 1.90f;

            bool foundClear = false;
            int bestClearScore = int.MinValue;
            Vector3 bestClearXZ = roomCenter;
            float bestClearFloorY = roomCenter.y;
            Vector3 bestClearInward = Vector3.zero;
            string bestClearLabel = "center";

            bool foundFallbackDoor = false;
            int bestFallbackScore = int.MinValue;
            Vector3 bestFallbackXZ = roomCenter;
            float bestFallbackFloorY = roomCenter.y;
            Vector3 bestFallbackInward = Vector3.zero;
            string bestFallbackLabel = "center";

            for (int side = 0; side < 4; side++)
            {
                if (!candidates[side].Valid) continue;
                var cand = candidates[side];

                int doorBonus = cand.SourcePriority * 2;

                // Prefer doors connecting to an already-drafted neighboring tile on the Manor grid
                if (validGridPos && gm != null)
                {
                    int nCol = roomCol + WorldDeltaCol[side];
                    int nRank = roomRank + WorldDeltaRank[side];
                    if (nCol >= 0 && nCol <= 4 && nRank >= 0 && nRank <= 8)
                    {
                        bool hasNeighbor = false;
                        try
                        {
                            hasNeighbor = gm.GetRoom(nCol, nRank) != null || (nCol == 2 && nRank == 0);
                        }
                        catch { /* non-fatal */ }
                        if (hasNeighbor) doorBonus += 15;
                    }
                }

                // Prefer doors whose threshold leaf is already open (unobstructed across doorway plane)
                Vector3 doorCheckStart = cand.DoorWorldPos - cand.InwardDir * 0.45f + new Vector3(0f, 1.15f, 0f);
                if (!HasSolidObstructionAlongRay(doorCheckStart, cand.InwardDir, 0.90f))
                {
                    doorBonus += 12;
                }

                for (int oi = 0; oi < InwardLandingOffsets.Length; oi++)
                {
                    float offset = InwardLandingOffsets[oi];
                    Vector3 candXZ = cand.DoorWorldPos + cand.InwardDir * offset;

                    if (!TryProbeDestinationFloorY(candXZ, roomCenter.y, out float candFloorY))
                        continue;

                    int score = doorBonus + InwardOffsetBonuses[oi];

                    // Penalize if a wall or closed rotating inner drum (Rotunda) sits between the doorway and landing spot
                    float entryRayDist = offset - 0.50f;
                    if (entryRayDist > 0.12f)
                    {
                        Vector3 entryOrigin = cand.DoorWorldPos + cand.InwardDir * 0.50f + new Vector3(0f, (candFloorY - roomCenter.y) + 1.15f, 0f);
                        if (HasSolidObstructionAlongRay(entryOrigin, cand.InwardDir, entryRayDist))
                            score -= 40;
                    }

                    // Reward open interior sightline ahead of the landing spot (prefers Great Hall central corridor
                    // over locked side alcoves, and open Rotunda doorways over closed drum walls)
                    Vector3 forwardOrigin = new Vector3(candXZ.x, candFloorY + 1.15f, candXZ.z);
                    if (!HasSolidObstructionAlongRay(forwardOrigin, cand.InwardDir, 1.65f))
                        score += 25;

                    if (!foundFallbackDoor || score > bestFallbackScore)
                    {
                        foundFallbackDoor = true;
                        bestFallbackScore = score;
                        bestFallbackXZ = candXZ;
                        bestFallbackFloorY = candFloorY;
                        bestFallbackInward = cand.InwardDir;
                        bestFallbackLabel = $"{cand.Label}@{offset:F2}m(fallback)";
                    }

                    Vector3 capBottom = new Vector3(candXZ.x, candFloorY + capRadius + 0.18f, candXZ.z);
                    Vector3 capTop = new Vector3(candXZ.x, candFloorY + Mathf.Max(capRadius + 0.22f, capHeight - capRadius), candXZ.z);
                    if (!IsPlayerSpaceClear(capBottom, capTop, capRadius, candFloorY))
                        continue;

                    if (!foundClear || score > bestClearScore)
                    {
                        foundClear = true;
                        bestClearScore = score;
                        bestClearXZ = candXZ;
                        bestClearFloorY = candFloorY;
                        bestClearInward = cand.InwardDir;
                        bestClearLabel = $"{cand.Label}@{offset:F2}m(score={score})";
                    }
                }
            }

            if (foundClear)
            {
                landXZ = bestClearXZ;
                floorY = bestClearFloorY;
                inwardDir = bestClearInward;
                chosenLabel = bestClearLabel;
                return;
            }

            if (foundFallbackDoor)
            {
                landXZ = bestFallbackXZ;
                floorY = bestFallbackFloorY;
                inwardDir = bestFallbackInward;
                chosenLabel = bestFallbackLabel;
                return;
            }

            landXZ = roomCenter;
            floorY = ProbeDestinationFloorY(roomCenter, roomCenter.y);
            inwardDir = Vector3.zero;
            chosenLabel = "center(no-doors-found)";
        }

        private static void CollectRoomDoorways(Transform roomTf, DoorwayCandidate[] candidates)
        {
            Vector3 roomCenter = roomTf.position;

            // Step 0: Collect active DeadEnd wall markers FIRST so metadata-only walls that aren't true interior
            // doorways (e.g., The Foundation's back-of-elevator wall has WallNorth=Door for exterior culling
            // alongside an active N DeadEnd marker!) are strictly excluded from synthetic doorway sources.
            bool[] deadSides = new bool[4];
            int deadCount = 0;
            Transform deadEndsTf = FennAriesWindowTape.FindGameplayChild(roomTf, "DeadEnds");
            if (deadEndsTf != null)
            {
                int cc = deadEndsTf.childCount;
                for (int i = 0; i < cc; i++)
                {
                    var de = deadEndsTf.GetChild(i);
                    if (de == null || !de.gameObject.activeInHierarchy) continue;
                    Vector3 delta = de.position - roomCenter;
                    delta.y = 0f;
                    float major = Mathf.Max(Mathf.Abs(delta.x), Mathf.Abs(delta.z));
                    float minor = Mathf.Min(Mathf.Abs(delta.x), Mathf.Abs(delta.z));
                    if (major < 3.2f || major > 5.6f || minor > 1.2f) continue;
                    int side = WorldSideFromHorizontalDelta(delta);
                    if (!deadSides[side])
                    {
                        deadSides[side] = true;
                        deadCount++;
                    }
                }
            }

            // Source 1 (Priority 3): Active cardinal door transforms under _GAMEPLAY/_DOORS (tolerates Aquarium's
            // "_GAMEPLAY " trailing space and Bookshop's nested WindowSwap/_GAMEPLAY/_DOORS).
            Transform doorsTf = FennAriesWindowTape.FindGameplayChild(roomTf, "_DOORS")
                ?? roomTf.Find("_CULLABLE/_NON STATIC/WindowSwap/_GAMEPLAY/_DOORS");
            if (doorsTf != null)
            {
                int cc = doorsTf.childCount;
                for (int i = 0; i < cc; i++)
                {
                    var d = doorsTf.GetChild(i);
                    if (d == null || !d.gameObject.activeInHierarchy) continue;
                    string dn = d.name ?? "";
                    if (dn.IndexOf("Door", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (dn.IndexOf("Blocker", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        dn.IndexOf("DeadEnd", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        dn.IndexOf("Garage", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        dn.IndexOf("Facade", StringComparison.OrdinalIgnoreCase) >= 0)
                        continue;

                    Vector3 delta = d.position - roomCenter;
                    delta.y = 0f;
                    float major = Mathf.Max(Mathf.Abs(delta.x), Mathf.Abs(delta.z));
                    float minor = Mathf.Min(Mathf.Abs(delta.x), Mathf.Abs(delta.z));
                    // Real perimeter cardinal doors sit at ~3.98m..4.94m with negligible lateral offset (excludes diagonal
                    // Mechanarium inner doors and origin-centered helper containers).
                    if (major < 3.2f || major > 5.6f || minor > 1.2f) continue;

                    int side = WorldSideFromHorizontalDelta(delta);
                    Vector3 doorPos = new Vector3(d.position.x, roomCenter.y, d.position.z);
                    Vector3 inward = (-delta).normalized;
                    if (!candidates[side].Valid || candidates[side].SourcePriority < 3)
                    {
                        candidates[side] = new DoorwayCandidate
                        {
                            Valid = true,
                            DoorWorldPos = doorPos,
                            InwardDir = inward,
                            SourcePriority = 3,
                            Label = $"{dn.Trim()}({WorldSideNames[side]})"
                        };
                    }
                }
            }

            // Source 2 (Priority 2): Room component WallNorth/East/South/West == WallType.Door, excluding DeadEnd sides
            // (covers 1-door dead-end rooms, deactivated incoming entry doors, Mechanarium, and impounded Outer Rooms).
            var roomComp = roomTf.GetComponent<Room>() ?? roomTf.GetComponentInChildren<Room>(true);
            if (roomComp != null)
            {
                int metaOffset = FennAriesWindowTape.DetectRoomMetaLocalOffset(roomTf);
                WallType[] wt = { roomComp.WallNorth, roomComp.WallEast, roomComp.WallSouth, roomComp.WallWest };
                for (int i = 0; i < 4; i++)
                {
                    if (wt[i] != WallType.Door) continue;
                    int phys = (i + metaOffset) & 3;
                    Vector3 worldDir = roomTf.TransformDirection(PhysLocalDirs[phys]);
                    worldDir.y = 0f;
                    if (worldDir.sqrMagnitude < 0.01f) continue;
                    worldDir.Normalize();

                    int side = WorldSideFromHorizontalDelta(worldDir);
                    if (deadSides[side] || candidates[side].Valid) continue;

                    candidates[side] = new DoorwayCandidate
                    {
                        Valid = true,
                        DoorWorldPos = roomCenter + worldDir * 4.35f,
                        InwardDir = -worldDir,
                        SourcePriority = 2,
                        Label = $"RoomWall({WorldSideNames[side]})"
                    };
                }
            }

            // Source 3a (Priority 1): DeadEnds 3-of-4 complement (every standard dead-end room like Closet, Lavatory,
            // Attic, Vault, Master Bedroom marks its 3 solid sides in _GAMEPLAY/DeadEnds, leaving the entry doorway unmarked).
            if (deadCount == 3)
            {
                for (int side = 0; side < 4; side++)
                {
                    if (!deadSides[side] && !candidates[side].Valid)
                    {
                        Vector3 worldDir = WorldCardinals[side];
                        candidates[side] = new DoorwayCandidate
                        {
                            Valid = true,
                            DoorWorldPos = roomCenter + worldDir * 4.35f,
                            InwardDir = -worldDir,
                            SourcePriority = 1,
                            Label = $"EntryDoor({WorldSideNames[side]})"
                        };
                    }
                }
            }

            // Source 3b (Priority 1): Adjacent-room doorway collider probe at each still-unknown non-DeadEnd perimeter threshold.
            Vector3 probeHalfExtents = new Vector3(0.95f, 1.15f, 0.95f);
            for (int side = 0; side < 4; side++)
            {
                if (deadSides[side] || candidates[side].Valid) continue;
                Vector3 worldDir = WorldCardinals[side];
                Vector3 probeCenter = roomCenter + worldDir * 4.75f + new Vector3(0f, 1.35f, 0f);
                var hits = Physics.OverlapBox(probeCenter, probeHalfExtents, Quaternion.identity, ~0, QueryTriggerInteraction.Collide);
                if (hits == null) continue;
                for (int i = 0; i < hits.Length; i++)
                {
                    var col = hits[i];
                    if (col == null) continue;
                    if (HasDoorAncestorName(col.transform))
                    {
                        candidates[side] = new DoorwayCandidate
                        {
                            Valid = true,
                            DoorWorldPos = roomCenter + worldDir * 4.35f,
                            InwardDir = -worldDir,
                            SourcePriority = 1,
                            Label = $"AdjDoor({WorldSideNames[side]})"
                        };
                        break;
                    }
                }
            }
        }

        private static int WorldSideFromHorizontalDelta(Vector3 delta)
        {
            if (Mathf.Abs(delta.z) >= Mathf.Abs(delta.x))
                return delta.z >= 0f ? 0 : 2; // +Z = North (0), -Z = South (2)
            return delta.x >= 0f ? 1 : 3;     // +X = East (1),  -X = West (3)
        }

        private static bool HasDoorAncestorName(Transform t)
        {
            for (int depth = 0; depth < 4 && t != null; depth++, t = t.parent)
            {
                string n = t.name;
                if (string.IsNullOrEmpty(n)) continue;
                if (n.IndexOf("DeadEnd", StringComparison.OrdinalIgnoreCase) >= 0) return false;
                if (n.IndexOf("Blocker", StringComparison.OrdinalIgnoreCase) >= 0) return false;
                if (n.IndexOf("Garage", StringComparison.OrdinalIgnoreCase) >= 0) return false;
                if (n.IndexOf("Window", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (n.IndexOf("Door", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private static bool ShouldIgnoreSolidColliderForPlayer(Collider col)
        {
            if (col == null || !col.enabled || col.isTrigger) return true;
            // Note: Do NOT call Physics.GetIgnoreLayerCollision(0, 0) — in Blue Prince's IL2CPP layer matrix
            // it returns true even for walkable Layer 0 (Default) & Layer 8 (Lair Layer) floors!
            int colLayer = col.gameObject.layer;
            if (colLayer == 2 || colLayer == 10 || colLayer == 13 || colLayer >= 28) return true;
            string n = col.name ?? "";
            if (n.IndexOf("Player", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (n.IndexOf("Audio", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (n.IndexOf("Blocker", StringComparison.OrdinalIgnoreCase) >= 0 &&
                (n.IndexOf("Click", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 n.IndexOf("Clicl", StringComparison.OrdinalIgnoreCase) >= 0))
                return true;
            return false;
        }

        private static bool IsPlayerSpaceClear(Vector3 capBottom, Vector3 capTop, float radius, float floorY)
        {
            var hits = Physics.OverlapCapsule(capBottom, capTop, radius, ~0, QueryTriggerInteraction.Ignore);
            if (hits == null || hits.Length == 0) return true;
            for (int i = 0; i < hits.Length; i++)
            {
                var col = hits[i];
                if (ShouldIgnoreSolidColliderForPlayer(col)) continue;
                // Ignore the floor plane itself if its bounds touch the bottom of the capsule
                if (col.bounds.max.y <= floorY + 0.16f) continue;
                return false;
            }
            return true;
        }

        private static bool HasSolidObstructionAlongRay(Vector3 origin, Vector3 dir, float distance)
        {
            var hits = Physics.RaycastAll(origin, dir, distance, ~0, QueryTriggerInteraction.Ignore);
            if (hits == null || hits.Length == 0) return false;
            for (int i = 0; i < hits.Length; i++)
            {
                if (!ShouldIgnoreSolidColliderForPlayer(hits[i].collider))
                    return true;
            }
            return false;
        }

        private static bool TryProbeDestinationFloorY(Vector3 xzPos, float refY, out float floorY)
        {
            // Cast down from refY + 1.55m (below door lintels & chandeliers, above threshold ramps) and pick
            // the HIGHEST solid hit — prevents landing on tall mounds/tables (> +0.75m) while also ensuring we
            // NEVER tunnel beneath a raised Terrain Collider (e.g., Foundation) onto a sub-floor collider!
            Vector3 probeOrigin = new Vector3(xzPos.x, refY + 1.55f, xzPos.z);
            var hits = Physics.RaycastAll(probeOrigin, Vector3.down, 4.5f, ~0, QueryTriggerInteraction.Ignore);
            if (hits != null && hits.Length > 0)
            {
                bool foundHighest = false;
                float highestY = float.MinValue;
                float highestNormalY = 0f;
                for (int i = 0; i < hits.Length; i++)
                {
                    var col = hits[i].collider;
                    if (ShouldIgnoreSolidColliderForPlayer(col)) continue;
                    float y = hits[i].point.y;
                    if (y < refY - 2.2f || y > refY + 1.50f) continue;
                    if (!foundHighest || y > highestY)
                    {
                        highestY = y;
                        highestNormalY = hits[i].normal.y;
                        foundHighest = true;
                    }
                }
                if (foundHighest && highestY <= refY + 0.75f && highestNormalY >= 0.65f)
                {
                    floorY = highestY;
                    return true;
                }
            }
            floorY = refY;
            return false;
        }

        private static float ProbeDestinationFloorY(Vector3 xzPos, float refY)
        {
            return TryProbeDestinationFloorY(xzPos, refY, out float y) ? y : refY;
        }

        private static float ProbeDestinationCeilingY(Vector3 origin)
        {
            var hits = Physics.RaycastAll(origin, Vector3.up, 10.0f, ~0, QueryTriggerInteraction.Ignore);
            float lowestCeiling = origin.y + 6.0f;
            if (hits != null)
            {
                for (int i = 0; i < hits.Length; i++)
                {
                    var col = hits[i].collider;
                    if (ShouldIgnoreSolidColliderForPlayer(col)) continue;
                    float y = hits[i].point.y;
                    if (y > origin.y + 1.8f && y < lowestCeiling)
                        lowestCeiling = y;
                }
            }
            return lowestCeiling;
        }

#if DEBUG
        /// <summary>
        /// Debug/verification helper: triggers the real Paraglider air-drop onto any drafted room coordinate
        /// (e.g., "C2", "C1") regardless of daily charge or equipped sigil so live QA can verify landing spots.
        /// </summary>
        public static string DebugTriggerAirDrop(string coord)
        {
            if (_instance == null) return "ERR: NuanceParaglider not initialized";
            if (string.IsNullOrWhiteSpace(coord)) return "ERR: empty coord";
            if (_instance._usesRemainingToday <= 0) _instance._usesRemainingToday = 1;
            _instance.RefreshDraftedRooms();
            for (int i = 0; i < _instance._rooms.Count; i++)
            {
                if (string.Equals(_instance._rooms[i].Coord, coord, StringComparison.OrdinalIgnoreCase))
                {
                    bool ok = _instance.BeginAirDrop(_instance._rooms[i]);
                    return ok ? $"OK: air-drop started to {_instance._rooms[i].DisplayName} ({coord})" : $"ERR: BeginAirDrop returned false for {coord}";
                }
            }
            if (string.Equals(coord, "C1", StringComparison.OrdinalIgnoreCase))
            {
                var eh = ExpansionSceneCache.GetEntranceHall() ?? GameBridge.FindSceneObject("Entrance Hall");
                if (eh != null)
                {
                    bool ok = _instance.BeginAirDrop(new DraftedRoomEntry
                    {
                        DisplayName = "Entrance Hall",
                        Coord = "C1",
                        RoomTransform = eh.transform
                    });
                    return ok ? "OK: air-drop started to Entrance Hall (C1)" : "ERR: BeginAirDrop failed for C1";
                }
            }
            return $"ERR: no drafted room found at {coord} (count={_instance._rooms.Count})";
        }

        /// <summary>
        /// Debug/verification helper: evaluates ResolveDoorLandingSpot on a drafted room coordinate without
        /// consuming a charge or starting an animation, returning the chosen door, landing coordinates, and clearance.
        /// </summary>
        public static string DebugProbeLandingSpot(string coord)
        {
            if (_instance == null) return "ERR: NuanceParaglider not initialized";
            _instance.RefreshDraftedRooms();
            Transform roomTf = null;
            string roomName = coord;
            for (int i = 0; i < _instance._rooms.Count; i++)
            {
                if (string.Equals(_instance._rooms[i].Coord, coord, StringComparison.OrdinalIgnoreCase))
                {
                    roomTf = _instance._rooms[i].RoomTransform;
                    roomName = _instance._rooms[i].DisplayName;
                    break;
                }
            }
            if (roomTf == null && string.Equals(coord, "C1", StringComparison.OrdinalIgnoreCase))
            {
                var eh = ExpansionSceneCache.GetEntranceHall() ?? GameBridge.FindSceneObject("Entrance Hall");
                if (eh != null) { roomTf = eh.transform; roomName = "Entrance Hall"; }
            }
            if (roomTf == null) return $"ERR: no room at {coord}";

            var player = FindPlayer();
            var cc = player != null ? player.GetComponent<CharacterController>() : null;
            var colliders = roomTf.Find("_COLLIDERS");
            if (colliders != null && !colliders.gameObject.activeSelf) colliders.gameObject.SetActive(true);
            Physics.SyncTransforms();

            ResolveDoorLandingSpot(roomTf, cc, out Vector3 landXZ, out float floorY, out Vector3 inwardDir, out string label);
            float standOff = ComputePlayerStandingOffset(cc);
            Vector3 center = roomTf.position;
            float distFromCenter = Vector2.Distance(new Vector2(landXZ.x, landXZ.z), new Vector2(center.x, center.z));
            return $"room='{roomName}'({coord}) via={label} land=({landXZ.x:F2},{floorY + standOff:F2},{landXZ.z:F2}) floorY={floorY:F2} distFromCenter={distFromCenter:F2}m inward=({inwardDir.x:F2},{inwardDir.z:F2})";
        }
#endif

        private static float ComputePlayerStandingOffset(CharacterController cc)
        {
            if (cc != null)
                return Mathf.Max(0.95f, (cc.height * 0.5f) - cc.center.y + cc.skinWidth + 0.02f);
            return 1.08f;
        }

        private void EnforceCameraAndPositionLock(Vector3 worldPos, float pitchDeg)
        {
            if (_lockedFpc != null)
            {
                _lockedFpc.m_MoveDir = Vector3.zero;
                if (_lockedFpc.enabled) _lockedFpc.enabled = false;
            }
            if (_lockedCc != null && _lockedCc.enabled)
                _lockedCc.enabled = false;

            if (_lockedPlayer != null)
            {
                _lockedPlayer.transform.position = worldPos;
                _lockedPlayer.transform.rotation = _lockedPlayerRot;
            }
            if (_lockedCam != null)
            {
                _lockedCam.transform.localRotation = Quaternion.Euler(pitchDeg, 0f, 0f);
            }

            if (Cursor.lockState != CursorLockMode.Locked)
                Cursor.lockState = CursorLockMode.Locked;
            if (Cursor.visible)
                Cursor.visible = false;
            NativeBlueprintUi.SetGlobalCursorIndex(0);
        }

        private void FinishAirDrop()
        {
            NativeBlueprintUi.HideParagliderWings();
            NativeBlueprintUi.SetScreenCurtain(0f);

            if (_lockedPlayer != null)
            {
                _lockedPlayer.transform.position = _destLandPos;
                _lockedPlayer.transform.rotation = _lockedPlayerRot;
                Physics.SyncTransforms();
            }
            if (_lockedCam != null)
            {
                _lockedCam.transform.localRotation = Quaternion.identity;
            }

            if (_lockedCc != null) _lockedCc.enabled = true;
            if (_lockedFpc != null)
            {
                _lockedFpc.m_MoveDir = Vector3.zero;
                _lockedFpc.enabled = true;
                try
                {
                    if (_lockedFpc.m_MouseLook != null && _lockedPlayer != null && _lockedCam != null)
                        _lockedFpc.m_MouseLook.Init(_lockedPlayer.transform, _lockedCam.transform);
                }
                catch { /* non-fatal */ }
            }

            NativeBlueprintUi.SetGlobalCursorIndex(2);
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;

            string destName = _targetEntry != null ? _targetEntry.DisplayName : "destination";
            ExpansionCore.DebugInfo($"[NuanceParaglider] Completed air-drop landing in '{destName}' at {_destLandPos}.");

            _phase = AirDropPhase.None;
            _phaseElapsed = 0f;
            _airDropToReddington = false;
            _targetEntry = null;
            _lockedPlayer = null;
            _lockedCc = null;
            _lockedFpc = null;
            _lockedCam = null;
            IsAirDropActive = false;
        }

        private void AbortAirDrop(bool restoreControls)
        {
            NativeBlueprintUi.HideParagliderWings();
            NativeBlueprintUi.SetScreenCurtain(0f);

            if (restoreControls)
            {
                if (_lockedCc != null) _lockedCc.enabled = true;
                if (_lockedFpc != null)
                {
                    _lockedFpc.m_MoveDir = Vector3.zero;
                    _lockedFpc.enabled = true;
                    try
                    {
                        if (_lockedFpc.m_MouseLook != null && _lockedPlayer != null && _lockedCam != null)
                            _lockedFpc.m_MouseLook.Init(_lockedPlayer.transform, _lockedCam.transform);
                    }
                    catch { /* non-fatal */ }
                }
                NativeBlueprintUi.SetGlobalCursorIndex(2);
            }

            _phase = AirDropPhase.None;
            _phaseElapsed = 0f;
            _airDropToReddington = false;
            _targetEntry = null;
            _lockedPlayer = null;
            _lockedCc = null;
            _lockedFpc = null;
            _lockedCam = null;
            IsAirDropActive = false;
        }

        private static float EaseOutBack(float u, float overshoot)
        {
            float t = Mathf.Clamp01(u) - 1f;
            return 1f + (overshoot + 1f) * t * t * t + overshoot * t * t;
        }

        private static float NormalizeSignedAngle(float deg)
        {
            float a = deg % 360f;
            if (a > 180f) a -= 360f;
            if (a < -180f) a += 360f;
            return a;
        }

        // --------------------------------------------------------------------
        // Synthesized Stereo Paraglider Audio (Two Leathery Wings Unfolding, Lift, Touchdown)
        // --------------------------------------------------------------------
        private static void PlaySfx(AudioClip clip, float volume)
        {
            if (clip == null) return;
            try
            {
                if (_sfxSource == null)
                {
                    var go = new GameObject("CotR_ParagliderAudio");
                    Object.DontDestroyOnLoad(go);
                    _sfxSource = go.AddComponent<AudioSource>();
                    _sfxSource.playOnAwake = false;
                    _sfxSource.spatialBlend = 0f; // True 2D stereo so left/right wings pan cleanly
                }
                World.ExpansionAudioService.BindMixerGroup(_sfxSource, World.MixerBus.Gameplay);
                _sfxSource.PlayOneShot(clip, volume);
                World.ExpansionAudioService.RecordOneShot(clip, _sfxSource.pitch, World.MixerBus.Gameplay, "2D");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[NuanceParaglider] PlaySfx error: {ex.Message}");
            }
        }

        /// <summary>
        /// Synthesizes a rich stereo two-wing leathery unfolding sound:
        /// Left wing (0.00s, panned left) followed 95ms later by Right wing (0.095s, panned right),
        /// each combining a brass strut-latch click, low-mid textured leather creak/stretch, and a taut
        /// canvas-leather billow &amp; snap as the membrane pulls tight.
        /// </summary>
        private static AudioClip EnsureWingsUnfoldClip()
        {
            if (_clipWingsUnfold != null) return _clipWingsUnfold;

            const int sr = 22050;
            const float dur = 1.15f;
            int frames = (int)(sr * dur);
            var stereo = new float[frames * 2];

            MixSingleLeatheryWing(stereo, frames, sr, startSec: 0.00f, leftGain: 0.96f, rightGain: 0.36f, pitchMul: 0.94f, seed: 0x31A7B5u);
            MixSingleLeatheryWing(stereo, frames, sr, startSec: UnfoldRightLag, leftGain: 0.36f, rightGain: 0.96f, pitchMul: 1.03f, seed: 0x8C42E9u);

            for (int i = 0; i < stereo.Length; i++)
                stereo[i] = Mathf.Clamp(stereo[i], -0.94f, 0.94f);

            var clip = AudioClip.Create("CotR_ParagliderWingsUnfold", frames, 2, sr, false);
            clip.SetData(stereo, 0);
            clip.hideFlags = HideFlags.DontUnloadUnusedAsset;
            _clipWingsUnfold = clip;
            return _clipWingsUnfold;
        }

        private static void MixSingleLeatheryWing(
            float[] stereo,
            int totalFrames,
            int sr,
            float startSec,
            float leftGain,
            float rightGain,
            float pitchMul,
            uint seed)
        {
            int startIdx = Mathf.Max(0, (int)(startSec * sr));
            int wingLen = (int)(0.86f * sr);
            uint rng = seed;

            // Band-pass & low-pass filter state for warm organic leather texture (no harsh static)
            float lpLow = 0f;
            float lpMid = 0f;
            float lpHigh = 0f;

            for (int k = 0; k < wingLen; k++)
            {
                int idx = startIdx + k;
                if (idx >= totalFrames) break;

                float t = k / (float)sr;

                rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5;
                float wn = ((rng & 0xFFFFu) / 32767.5f) - 1f;

                // 1. Brass hinge-latch click at wing release (0..36ms)
                float latch = 0f;
                if (t < 0.038f)
                {
                    float lEnv = Mathf.Exp(-t * 115f) * Mathf.Clamp01(t * 480f);
                    latch = (Mathf.Sin(2f * Mathf.PI * 1920f * pitchMul * t) * 0.45f
                           + Mathf.Sin(2f * Mathf.PI * 3210f * pitchMul * t) * 0.28f
                           + wn * 0.25f) * lEnv * 0.34f;
                }

                // 2. Warm leathery fold-unroll & canvas sweep (0.01..0.56s):
                //    sweeps filtered leather noise upward from ~150Hz -> ~580Hz as membrane stretches
                float sweepU = Mathf.Clamp01(t / 0.52f);
                float alphaMid = Mathf.Lerp(0.048f, 0.19f, sweepU);
                float alphaLow = Mathf.Lerp(0.018f, 0.058f, sweepU);
                lpMid += (wn - lpMid) * alphaMid;
                lpLow += (wn - lpLow) * alphaLow;
                float leatherBand = lpMid - lpLow;

                // Organic leather-creak modulation (rubbing folds ~26-44Hz)
                float creakMod = 0.70f + 0.30f * Mathf.Sin(2f * Mathf.PI * (26f + 18f * sweepU) * pitchMul * t);
                float sweepEnv = Mathf.Clamp01(t / 0.06f) * Mathf.Exp(-Mathf.Max(0f, t - 0.26f) * 4.6f);
                float leatherSweep = leatherBand * creakMod * sweepEnv * 1.65f;

                // 3. Taut leather-membrane billow & snap when struts lock open (~0.36..0.72s)
                float snap = 0f;
                float ts = t - 0.36f;
                if (ts >= 0f && ts < 0.36f)
                {
                    // Deep hollow hide-drum thump (118Hz -> 52Hz) + crisp taut air-snap
                    float thumpEnv = Mathf.Exp(-ts * 15f) * Mathf.Clamp01(ts * 170f);
                    float freq = Mathf.Lerp(118f, 52f, Mathf.Clamp01(ts * 6.5f)) * pitchMul;
                    float thump = Mathf.Sin(2f * Mathf.PI * freq * ts) * thumpEnv * 0.62f;

                    lpHigh += (wn - lpHigh) * 0.28f;
                    float snapEnv = Mathf.Exp(-ts * 22f) * Mathf.Clamp01(ts * 220f);
                    float tautAir = (lpHigh - lpLow) * snapEnv * 1.12f;
                    snap = thump + tautAir;
                }

                float sample = (latch + leatherSweep + snap) * 0.85f;
                stereo[idx * 2] += sample * leftGain;
                stereo[idx * 2 + 1] += sample * rightGain;
            }
        }

        private static AudioClip EnsureJumpLiftClip()
        {
            if (_clipJumpLift != null) return _clipJumpLift;

            const int sr = 22050;
            int n = (int)(sr * 0.66f);
            var data = new float[n];
            uint rng = 0x4E82C1u;
            float lp1 = 0f, lp2 = 0f;

            for (int i = 0; i < n; i++)
            {
                float t = i / (float)sr;
                float u = i / (float)n;
                rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5;
                float wn = ((rng & 0xFFFFu) / 32767.5f) - 1f;

                float a1 = Mathf.Lerp(0.055f, 0.26f, u);
                float a2 = Mathf.Lerp(0.016f, 0.07f, u);
                lp1 += (wn - lp1) * a1;
                lp2 += (wn - lp2) * a2;
                float whoosh = (lp1 - lp2) * 1.85f;

                float env = Mathf.Clamp01(u * 8f) * Mathf.Exp(-Mathf.Max(0f, u - 0.28f) * 3.4f);
                float push = Mathf.Sin(2f * Mathf.PI * Mathf.Lerp(88f, 160f, u) * t) * 0.22f * Mathf.Exp(-t * 9.5f);
                data[i] = Mathf.Clamp((whoosh * env + push) * 0.72f, -0.92f, 0.92f);
            }

            var clip = AudioClip.Create("CotR_ParagliderJumpLift", n, 1, sr, false);
            clip.SetData(data, 0);
            clip.hideFlags = HideFlags.DontUnloadUnusedAsset;
            _clipJumpLift = clip;
            return _clipJumpLift;
        }

        private static AudioClip EnsureSoftLandClip()
        {
            if (_clipSoftLand != null) return _clipSoftLand;

            const int sr = 22050;
            int n = (int)(sr * 0.50f);
            var data = new float[n];
            uint rng = 0x7A29F3u;
            float lp = 0f;

            for (int i = 0; i < n; i++)
            {
                float t = i / (float)sr;
                rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5;
                float wn = ((rng & 0xFFFFu) / 32767.5f) - 1f;

                lp += (wn - lp) * 0.095f;
                // Soft cushioned boot touchdown thud + slower leather wing-fold rustle
                float thudEnv = Mathf.Exp(-t * 20f) * Mathf.Clamp01(t * 180f);
                float thud = Mathf.Sin(2f * Mathf.PI * Mathf.Lerp(98f, 44f, Mathf.Clamp01(t * 9f)) * t) * thudEnv * 0.52f;
                float foldEnv = Mathf.Clamp01((t - 0.04f) * 12f) * Mathf.Exp(-Mathf.Max(0f, t - 0.10f) * 6.5f);
                float rustle = lp * foldEnv * 0.78f;
                data[i] = Mathf.Clamp((thud + rustle) * 0.78f, -0.92f, 0.92f);
            }

            var clip = AudioClip.Create("CotR_ParagliderSoftLand", n, 1, sr, false);
            clip.SetData(data, 0);
            clip.hideFlags = HideFlags.DontUnloadUnusedAsset;
            _clipSoftLand = clip;
            return _clipSoftLand;
        }

        private static GameObject FindPlayer() => ExpansionSceneCache.GetPlayerObject();

        private static string FormatRoomName(string raw) => BluePrinceRooms.CustomRoom.StripTemplatePrefix(raw);
    }
}
