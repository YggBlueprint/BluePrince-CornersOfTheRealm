using System;
using System.Collections.Generic;
using BluePrinceExpansion.World;
using BluePrinceRooms;
using HarmonyLib;
using Il2Cpp;
using Il2CppFuryStudios.VideoDatabase;
using Il2CppHutongGames.PlayMaker;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Video;
using UnityStandardAssets.Characters.FirstPerson;
using Object = UnityEngine.Object;

namespace BluePrinceExpansion.Chess
{
    public sealed partial class ExpandedChessManager : IExpansionModule
    {
        // --------------------------------------------------------------------
        // Part 3: Red Rook — Alzara's Stalking Shadow Pursuit Controller
        // --------------------------------------------------------------------
        private const float RookLookBackCatchSeconds = 2.35f;
        private const float RookCatchBlackoutSeconds = 1.85f;
        private const float RookEndScreenFadeInSeconds = 0.45f;
        private const float RookEndScreenContinueDelay = 0.85f;
        private const float RookEndScreenFadeOutSeconds = 0.35f;

        private readonly struct RookSwarmStep
        {
            public readonly float DelaySec;
            public readonly string ClipName;
            public readonly float BackDist;
            public readonly float SideOffset;
            public readonly float Volume;
            public readonly float Pitch;

            public RookSwarmStep(float delaySec, string clipName, float backDist, float sideOffset, float volume, float pitch)
            {
                DelaySec = delaySec;
                ClipName = clipName;
                BackDist = backDist;
                SideOffset = sideOffset;
                Volume = volume;
                Pitch = pitch;
            }
        }

        // 4 tentative, deliberate approaching footsteps triggered progressively during the 2.35s pre-end
        // shadow warning ramp (DelaySec here stores the normalized progress threshold 0..1).
        private static readonly RookSwarmStep[] RookPreEndTentativeSteps =
        {
            new RookSwarmStep(0.14f, "Rock Footstep Reverb 1", 4.4f,  0.0f, 0.58f, 0.86f),
            new RookSwarmStep(0.42f, "Parquet 2",              3.4f, -0.7f, 0.68f, 0.88f),
            new RookSwarmStep(0.68f, "Rock Footstep Reverb 3", 2.5f,  0.6f, 0.78f, 0.82f),
            new RookSwarmStep(0.88f, "Rock Footstep 2",        1.8f, -0.4f, 0.88f, 0.80f)
        };

        // 8 loud, clearly-spaced overlapping 3D footsteps (two flanking Red Guard agents closing in
        // and halting beside Simon right before "CALL IT A NIGHT" fades in).
        private static readonly RookSwarmStep[] RookCatchFootstepSwarm =
        {
            new RookSwarmStep(0.00f, "Rock Footstep Reverb 1", 3.0f,  0.4f, 0.76f, 0.86f),
            new RookSwarmStep(0.18f, "Parquet 2",              2.8f, -1.0f, 0.74f, 0.93f),
            new RookSwarmStep(0.38f, "Rock Footstep 2",        2.2f,  0.9f, 0.82f, 0.85f),
            new RookSwarmStep(0.56f, "Rock Footstep Reverb 2", 2.0f, -1.1f, 0.86f, 0.82f),
            new RookSwarmStep(0.78f, "Parquet 4",              1.5f,  0.8f, 0.90f, 0.90f),
            new RookSwarmStep(0.98f, "Rock Footstep 4",        1.3f, -0.9f, 0.94f, 0.83f),
            new RookSwarmStep(1.24f, "Rock Footstep Reverb 4", 0.9f,  0.6f, 0.98f, 0.80f),
            new RookSwarmStep(1.54f, "Rock Footstep Reverb 3", 0.7f, -0.5f, 1.00f, 0.77f)
        };

        private void ResetRookShadowState()
        {
            DestroyRookEndScreen();
            StopAlzara3VoiceOver();
            _rookVisitedRoomKeys.Clear();
            _rookVisitedTileKeys.Clear();
            _rookCurrentRoomKey = "";
            _rookCurrentTileCol = -1;
            _rookCurrentTileRank = -1;
            _rookDistinctRoomsEntered = 0;
            _rookHasActiveDoor = false;
            _rookClearedSouthThreshold = false;
            _rookDoorMaxDist = 11.5f;
            _rookDoorEntryPos = Vector3.zero;
            _rookEntryForwardXZ = Vector3.forward;
            _rookEnteredAt = 0f;
            _rookGraceSeconds = 0.75f;
            _rookLookBackHoldSeconds = 0f;
            _rookWarnStepStage = 0;
            _rookLastWarnStepAt = 0f;
            _rookNextFootstepAt = 0f;
            _rookShadowCatchTriggered = false;
            _rookCatchIsLookBack = false;
            _rookCatchPhase = RookCatchPhase.None;
            _rookCatchPhaseStartedAt = 0f;
            _rookCurtainReleaseAt = 0f;
            _rookContinuePromptShown = false;
            _rookSwarmNextIndex = RookCatchFootstepSwarm.Length;
            _rookSwarmStartedAt = 0f;
            _rookSwarmAnchorPos = Vector3.zero;
            _rookSwarmFromDirXZ = Vector3.back;
            _rookSwarmRightXZ = Vector3.right;
            _rookCachedFpc = null;
            _rookCachedDayFsm = null;
            _rookCachedEndOfDayHistoryGo = null;
            _rookCachedVideoCam = null;
        }

        private void DestroyRookEndScreen()
        {
            if (_rookHiddenHudCam != null)
            {
                _rookHiddenHudCam.enabled = true;
                _rookHiddenHudCam = null;
            }
            if (_rookEndScreenGo != null)
            {
                Object.Destroy(_rookEndScreenGo);
                _rookEndScreenGo = null;
            }
            _rookEndScreenPromptGo = null;
            _rookContinuePromptShown = false;
        }

        private static Vector3 GetEntranceHallSouthDoorWorldPos()
        {
            var eh = ExpansionSceneCache.GetEntranceHall();
            Vector3 ehPos = eh != null ? eh.transform.position : new Vector3(35.0f, 0.0f, 15.0f);
            // Entrance Hall center is (35, 0, 15); the arched South entrance doorway (Fog Blacker / front pillars)
            // sits at world Z ≈ 5.85..6.4 (ehPos.z - 8.8f), eye-height Y ≈ 1.5m.
            return new Vector3(ehPos.x, ehPos.y + 1.5f, ehPos.z - 8.8f);
        }

        private static bool TryGetPlayerManorTile(Vector3 pos, float innerMargin, out int col, out int rank)
        {
            col = -1;
            rank = -1;
            if (pos.y <= -2.0f || pos.y >= 5.0f) return false;

            // Entrance Hall (C1 = col 2, rank 0) includes its South foyer vestibule down to the front South Door (Z ≈ 5.8)
            if (pos.x >= 32.8f && pos.x <= 37.2f && pos.z >= 5.6f && pos.z < 10.0f + innerMargin)
            {
                col = 2;
                rank = 0;
                return true;
            }

            if (pos.x < 10.0f || pos.x > 60.0f || pos.z < 10.0f || pos.z > 100.0f)
                return false;

            int c = Mathf.FloorToInt((pos.x - 10.0f) / 10.0f);
            int r = Mathf.FloorToInt((pos.z - 10.0f) / 10.0f);
            if (c < 0 || c > 4 || r < 0 || r > 8) return false;

            if (innerMargin > 0f)
            {
                float minX = 10.0f + 10.0f * c + innerMargin;
                float maxX = 20.0f + 10.0f * c - innerMargin;
                float minZ = (c == 2 && r == 0) ? 5.6f : (10.0f + 10.0f * r + innerMargin);
                float maxZ = 20.0f + 10.0f * r - innerMargin;
                if (pos.x < minX || pos.x > maxX || pos.z < minZ || pos.z > maxZ)
                    return false;
            }

            col = c;
            rank = r;
            return true;
        }

        private static Vector3 SnapToCardinalXZ(Vector3 dir)
        {
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.0001f) return Vector3.forward;
            if (Mathf.Abs(dir.x) >= Mathf.Abs(dir.z))
                return dir.x >= 0f ? Vector3.right : Vector3.left;
            return dir.z >= 0f ? Vector3.forward : Vector3.back;
        }

        private void ArmRookShadowForCurrentRoom(bool isDawnStart)
        {
            ResetRookShadowState();
            float now = Time.unscaledTime;

            string curRoom = NormalizeRoomKey(ExpansionSceneCache.GetCurrentRoomName());
            var player = ExpansionSceneCache.GetPlayerTransform();
            int col = -1;
            int rank = -1;
            bool inTile = player != null && TryGetPlayerManorTile(player.position, 0f, out col, out rank);

            bool isEntranceHall = (inTile && col == 2 && rank == 0) ||
                                  string.Equals(curRoom, "ENTRANCE HALL", StringComparison.OrdinalIgnoreCase);

            if (isEntranceHall)
            {
                _rookCurrentRoomKey = "ENTRANCE HALL";
                _rookVisitedRoomKeys.Add("ENTRANCE HALL");
                _rookCurrentTileCol = 2;
                _rookCurrentTileRank = 0;
                _rookVisitedTileKeys.Add(2);
                _rookDistinctRoomsEntered = 1;
                _rookHasActiveDoor = true;
                _rookClearedSouthThreshold = player != null && player.position.z >= 6.15f;
                _rookDoorEntryPos = GetEntranceHallSouthDoorWorldPos();
                _rookEntryForwardXZ = Vector3.forward; // Looking back = South (toward Entrance Hall South Door)
                _rookDoorMaxDist = 15.5f;
                _rookEnteredAt = now;
                _rookGraceSeconds = isDawnStart ? 0.6f : 1.0f;
                _rookNextFootstepAt = now + 1.35f;
                StartAlzara3VoiceOver();
                ExpansionCore.DebugInfo(
                    $"[ExpandedChess] Red Rook armed in Entrance Hall -> South Door shadow active at {_rookDoorEntryPos} (dawn={isDawnStart}, clearedSouth={_rookClearedSouthThreshold}).");
                return;
            }

            _rookCurrentRoomKey = curRoom;
            if (!string.IsNullOrEmpty(curRoom))
                _rookVisitedRoomKeys.Add(curRoom);
            if (inTile)
            {
                _rookCurrentTileCol = col;
                _rookCurrentTileRank = rank;
                _rookVisitedTileKeys.Add(rank * 10 + col);
                _rookDistinctRoomsEntered = 1;
            }
            StartAlzara3VoiceOver();
        }

        private void HandleRookRoomTransition(string rawRoomName)
        {
            if (_rookShadowCatchTriggered) return;

            string key = NormalizeRoomKey(rawRoomName);
            if (string.IsNullOrEmpty(key)) return;

            // Entering Room 46 wins the trial immediately!
            if (IsRoom46Name(key))
            {
                _rookCurrentRoomKey = key;
                _rookHasActiveDoor = false;
                if (_rookLookBackHoldSeconds > 0f)
                {
                    _rookLookBackHoldSeconds = 0f;
                    NativeBlueprintUi.SetScreenCurtain(0f);
                }
                return;
            }

            // Prefer exact Manor tile transitions so duplicated rooms (Chamber of Mirrors) never false-fail
            // and doorway anchors snap cleanly to the threshold between tiles.
            if (CheckRookManorTileTransition(Time.unscaledTime))
                return;

            _rookCurrentRoomKey = key;
            if (!IsManorRoomPosition())
            {
                // Outside Manor (Grounds / Underground): disarm doorway look-back until back inside Manor
                _rookCurrentTileCol = -1;
                _rookCurrentTileRank = -1;
                _rookHasActiveDoor = false;
                if (_rookLookBackHoldSeconds > 0f)
                {
                    _rookLookBackHoldSeconds = 0f;
                    NativeBlueprintUi.SetScreenCurtain(0f);
                }
            }
        }

        /// <summary>
        /// Tracks exact 5x9 Manor tile crossings each frame (O(1) float math, zero allocations).
        /// Returns true if a catch was triggered or Room 46 was entered.
        /// </summary>
        private bool CheckRookManorTileTransition(float now)
        {
            if (IsPlayerInRoom46())
            {
                _rookHasActiveDoor = false;
                if (_rookLookBackHoldSeconds > 0f)
                {
                    _rookLookBackHoldSeconds = 0f;
                    NativeBlueprintUi.SetScreenCurtain(0f);
                }
                return true;
            }

            var player = ExpansionSceneCache.GetPlayerTransform();
            if (player == null) return false;
            Vector3 pos = player.position;

            // Walking backwards (or forward) out through the Entrance Hall South Door steps directly
            // into the Stalking Shadow waiting at the entrance threshold!
            if (_rookCurrentTileCol == 2 && _rookCurrentTileRank == 0)
            {
                if (pos.z >= 6.15f)
                    _rookClearedSouthThreshold = true;

                if (_rookClearedSouthThreshold &&
                    pos.y > -2.0f && pos.y < 5.0f &&
                    pos.x >= 32.0f && pos.x <= 38.0f &&
                    pos.z < 5.65f)
                {
                    TriggerRookShadowCatch("You exited the Entrance Hall straight into the shadow waiting outside.", isLookBack: false);
                    return true;
                }
            }

            if (!TryGetPlayerManorTile(pos, innerMargin: 0.55f, out int col, out int rank))
            {
                // If completely outside Manor + Entrance Hall vestibule, clear active doorway look-back
                bool inVestibule = pos.y > -2.0f && pos.y < 5.0f &&
                                   pos.x >= 32.5f && pos.x <= 37.5f &&
                                   pos.z >= 5.5f && pos.z <= 10.5f;
                if (!IsManorRoomPosition() && !inVestibule && _rookHasActiveDoor)
                {
                    _rookCurrentTileCol = -1;
                    _rookCurrentTileRank = -1;
                    _rookHasActiveDoor = false;
                    if (_rookLookBackHoldSeconds > 0f)
                    {
                        _rookLookBackHoldSeconds = 0f;
                        NativeBlueprintUi.SetScreenCurtain(0f);
                    }
                }
                return false;
            }

            if (col == _rookCurrentTileCol && rank == _rookCurrentTileRank)
                return false;

            int tileKey = rank * 10 + col;
            if (_rookVisitedTileKeys.Contains(tileKey))
            {
                TriggerRookShadowCatch("You stepped back into a room you already left. Silent footsteps stop behind you.", isLookBack: false);
                return true;
            }

            int prevCol = _rookCurrentTileCol;
            int prevRank = _rookCurrentTileRank;
            _rookCurrentTileCol = col;
            _rookCurrentTileRank = rank;
            _rookVisitedTileKeys.Add(tileKey);
            _rookDistinctRoomsEntered++;

            string curRoom = NormalizeRoomKey(ExpansionSceneCache.GetCurrentRoomName());
            if (!string.IsNullOrEmpty(curRoom))
            {
                _rookCurrentRoomKey = curRoom;
                _rookVisitedRoomKeys.Add(curRoom);
            }

            if (prevCol >= 0 && prevRank >= 0 && Mathf.Abs(col - prevCol) + Mathf.Abs(rank - prevRank) == 1)
            {
                // Exact doorway center between the previous Manor tile and the new Manor tile
                _rookEntryForwardXZ = new Vector3(col - prevCol, 0f, rank - prevRank).normalized;
                float doorX = 15.0f + 10.0f * ((prevCol + col) * 0.5f);
                float doorZ = 15.0f + 10.0f * ((prevRank + rank) * 0.5f);
                _rookDoorEntryPos = new Vector3(doorX, pos.y + 0.5f, doorZ);
                _rookDoorMaxDist = 11.5f;
            }
            else if (col == 2 && rank == 0)
            {
                _rookDoorEntryPos = GetEntranceHallSouthDoorWorldPos();
                _rookEntryForwardXZ = Vector3.forward;
                _rookDoorMaxDist = 15.5f;
            }
            else
            {
                Vector3 cardinal = SnapToCardinalXZ(player.forward);
                _rookEntryForwardXZ = cardinal;
                float centerX = 15.0f + 10.0f * col;
                float centerZ = 15.0f + 10.0f * rank;
                _rookDoorEntryPos = new Vector3(centerX - cardinal.x * 5.0f, pos.y + 0.5f, centerZ - cardinal.z * 5.0f);
                _rookDoorMaxDist = 11.5f;
            }

            _rookHasActiveDoor = true;
            _rookEnteredAt = now;
            _rookGraceSeconds = 0.75f;
            _rookLookBackHoldSeconds = 0f;
            _rookWarnStepStage = 0;
            NativeBlueprintUi.SetScreenCurtain(0f);
            _rookNextFootstepAt = now + 1.35f;
            return false;
        }

        private bool IsRookLookBackPaused()
        {
            if (Time.timeScale <= 0.01f) return true;
            if (_vignetteActive || PermanentUnlockManager.IsSequenceRunning) return true;
            if (NativeChessPopup.IsActiveOrJustClosed || NativeBlueprintUi.HasActiveModal || NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen())
                return true;

            if (_rookCachedFpc == null)
            {
                var p = ExpansionSceneCache.GetPlayerObject();
                if (p != null) _rookCachedFpc = p.GetComponent<FirstPersonController>();
            }
            // Whenever vanilla Pause, Blueprint, Draft UI, Document, Terminal, or intro cutscene is active,
            // FirstPersonController is disabled.
            if (_rookCachedFpc != null && !_rookCachedFpc.enabled) return true;

            return false;
        }

        private bool IsEndOfDayDiaryReady()
        {
            if (_rookCachedEndOfDayHistoryGo != null && _rookCachedEndOfDayHistoryGo.activeInHierarchy)
                return true;

            if (_rookCachedDayFsm != null)
            {
                string st = _rookCachedDayFsm.ActiveStateName ?? "";
                if (string.Equals(st, "Fade In Diary", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(st, "Save to Data Array", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(st, "State 2", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(st, "State 1", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private void TickRedRookStalkingShadow(float now, float dt)
        {
            TickAlzara3VoiceOver(now);

            if (_rookShadowCatchTriggered || _rookCatchPhase != RookCatchPhase.None)
            {
                TickRookCatchSequence(now);
                return;
            }

            if (IsRookLookBackPaused())
            {
                if (_rookLookBackHoldSeconds > 0f)
                {
                    _rookLookBackHoldSeconds = Mathf.Max(0f, _rookLookBackHoldSeconds - dt * 3.0f);
                    NativeBlueprintUi.SetScreenCurtain(0f);
                }
                return;
            }

            if (CheckRookManorTileTransition(now)) return;
            if (!_rookHasActiveDoor) return;

            // Eerie muffled footstep behind doorway shortly after entering a new room (or starting in Entrance Hall)
            if (_rookNextFootstepAt > 0f && now >= _rookNextFootstepAt)
            {
                _rookNextFootstepAt = 0f;
                PlayFootstepCue();
            }

            // Brief doorway grace buffer so stepping across a threshold never triggers a cheap look-back fail
            if (now - _rookEnteredAt < _rookGraceSeconds) return;

            if (_cachedMainCam == null) _cachedMainCam = ExpansionSceneCache.GetFirstPersonCamera();
            if (_cachedMainCam == null || !_cachedMainCam.isActiveAndEnabled) return;

            Vector3 camPos = _cachedMainCam.transform.position;
            Vector3 camFwd3D = _cachedMainCam.transform.forward;
            Vector3 camFwdXZ = new Vector3(camFwd3D.x, 0f, camFwd3D.z);
            if (camFwdXZ.sqrMagnitude < 0.001f)
            {
                DecayRookLookBackWarning(dt);
                return;
            }
            camFwdXZ.Normalize();

            Vector3 toDoor3D = _rookDoorEntryPos - camPos;
            Vector3 toDoorXZ = new Vector3(toDoor3D.x, 0f, toDoor3D.z);
            float distXZ = toDoorXZ.magnitude;

            Vector3 backNormal = -_rookEntryForwardXZ;
            float backAlignXZ = Vector3.Dot(camFwdXZ, backNormal);

            bool lookingBack = false;
            if (distXZ <= _rookDoorMaxDist)
            {
                if (distXZ < 1.8f)
                {
                    // Standing right at the doorway threshold looking back out through it
                    lookingBack = backAlignXZ >= 0.72f && camFwd3D.y > -0.55f;
                }
                else
                {
                    float aimDot3D = Vector3.Dot(camFwd3D.normalized, toDoor3D.normalized);
                    lookingBack = aimDot3D >= 0.86f && backAlignXZ >= 0.55f;
                }
            }

            if (lookingBack)
            {
                _rookLookBackHoldSeconds += dt;
                float t = Mathf.Clamp01(_rookLookBackHoldSeconds / RookLookBackCatchSeconds);
                float smooth = t * t * (3f - 2f * t);
                float warnAlpha = Mathf.Lerp(0.08f, 0.65f, smooth);
                NativeBlueprintUi.SetScreenCurtain(warnAlpha);

                // Play tentative, deliberate approaching footsteps as the shadow creeps in
                if (_rookWarnStepStage < RookPreEndTentativeSteps.Length &&
                    t >= RookPreEndTentativeSteps[_rookWarnStepStage].DelaySec &&
                    now - _rookLastWarnStepAt >= 0.30f)
                {
                    var warnStep = RookPreEndTentativeSteps[_rookWarnStepStage++];
                    _rookLastWarnStepAt = now;
                    PlayTentativeWarningStep(warnStep);
                }

                if (_rookLookBackHoldSeconds >= RookLookBackCatchSeconds)
                {
                    TriggerRookShadowCatch("You looked back. A shadow fills the doorway.", isLookBack: true);
                }
            }
            else
            {
                DecayRookLookBackWarning(dt);
            }
        }

        private void TickRookCatchSequence(float now)
        {
            TickRookSwarmFootsteps(now);
            float elapsed = Mathf.Max(0f, now - _rookCatchPhaseStartedAt);

            switch (_rookCatchPhase)
            {
                case RookCatchPhase.CatchBlackout:
                {
                    float progress = Mathf.Clamp01(elapsed / RookCatchBlackoutSeconds);
                    NativeBlueprintUi.SetScreenCurtain(Mathf.Lerp(0.80f, 1.0f, progress));
                    if (elapsed >= RookCatchBlackoutSeconds)
                    {
                        HideGlobalCursor();
                        if (TryShowRookCallItANightScreen())
                        {
                            _rookCatchPhase = RookCatchPhase.CallItANightScreen;
                            _rookCatchPhaseStartedAt = now;
                        }
                        else
                        {
                            // Defensive fallback: never soft-lock if vanilla template wasn't found
                            _rookCatchPhase = RookCatchPhase.WaitingForDiary;
                            _rookCatchPhaseStartedAt = now;
                            _rookCurtainReleaseAt = now + 4.5f;
                            TriggerEndOfDay();
                        }
                    }
                    break;
                }

                case RookCatchPhase.CallItANightScreen:
                {
                    // Fade black curtain out smoothly to reveal the native "CALL IT A NIGHT" screen
                    if (elapsed < RookEndScreenFadeInSeconds)
                    {
                        float a = 1f - Mathf.Clamp01(elapsed / RookEndScreenFadeInSeconds);
                        NativeBlueprintUi.SetScreenCurtain(a);
                    }
                    else
                    {
                        NativeBlueprintUi.SetScreenCurtain(0f);
                    }

                    if (!_rookContinuePromptShown && elapsed >= RookEndScreenContinueDelay)
                    {
                        _rookContinuePromptShown = true;
                        if (_rookEndScreenPromptGo != null)
                            _rookEndScreenPromptGo.SetActive(true);
                    }

                    if (elapsed >= RookEndScreenContinueDelay &&
                        (Input.anyKeyDown || Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1) ||
                         BluePrinceFramework.Interaction.ExpansionInputService.IsUiConfirmDown() ||
                         BluePrinceFramework.Interaction.ExpansionInputService.IsUiCancelDown()))
                    {
                        BeginRookEndScreenDismiss(now);
                    }
                    break;
                }

                case RookCatchPhase.FadeToEndOfDay:
                {
                    float a = Mathf.Clamp01(elapsed / RookEndScreenFadeOutSeconds);
                    NativeBlueprintUi.SetScreenCurtain(a);
                    if (elapsed >= RookEndScreenFadeOutSeconds)
                    {
                        DestroyRookEndScreen();
                        _rookCatchPhase = RookCatchPhase.WaitingForDiary;
                        _rookCatchPhaseStartedAt = now;
                        _rookCurtainReleaseAt = now + 4.5f;
                        TriggerEndOfDay();
                    }
                    break;
                }

                case RookCatchPhase.WaitingForDiary:
                {
                    if (IsEndOfDayDiaryReady() || (_rookCurtainReleaseAt > 0f && now >= _rookCurtainReleaseAt))
                    {
                        _rookCurtainReleaseAt = 0f;
                        _rookCatchPhase = RookCatchPhase.None;
                        NativeBlueprintUi.SetScreenCurtain(0f);
                        ExpansionCore.DebugInfo("[ExpandedChess] Red Rook end-of-day screen ready -> cleared black curtain.");
                    }
                    break;
                }
            }
        }

        private void BeginRookEndScreenDismiss(float now)
        {
            if (_rookCatchPhase != RookCatchPhase.CallItANightScreen) return;
            _rookCatchPhase = RookCatchPhase.FadeToEndOfDay;
            _rookCatchPhaseStartedAt = now;
            World.ExpansionAudioService.PlayOneShot2D("button_click_01", 0.55f, 0.92f, World.MixerBus.Gameplay);
        }

        /// <summary>
        /// Clones vanilla's native `/UI OVERLAY CAM/ZERO STEP ENDING/FADE IN Text` ("Fall it a day" rig)
        /// directly under `/UI OVERLAY CAM` with exact MoonStars + 1820modern SDF + Rank Font styling,
        /// displaying our Shadow of the Rook pun: "CALL IT A NIGHT".
        /// </summary>
        private bool TryShowRookCallItANightScreen()
        {
            try
            {
                DestroyRookEndScreen();

                var overlayCam = GameObject.Find("/UI OVERLAY CAM");
                if (overlayCam == null) return false;

                var zeroStepTf = overlayCam.transform.Find("ZERO STEP ENDING/FADE IN Text");
                if (zeroStepTf == null) return false;

                var clone = Object.Instantiate(zeroStepTf.gameObject, overlayCam.transform, true);
                clone.name = "CotR_RookShadowEndScreen";
                StripPlayMakerFromClone(clone);

                // Hide zero-step-only elements, keep MoonStars + black backdrop + fall/headline/explanation
                SetChildActive(clone.transform, "Are you sure you want to (1)", false);
                SetChildActive(clone.transform, "Steps Icon (1)", false);
                SetChildActive(clone.transform, "MoonStars (1)", true);
                SetChildActive(clone.transform, "BLACK BACKGROUND (1)", true);
                SetChildActive(clone.transform, "fall text", true);
                SetChildActive(clone.transform, "call it a day (1)", true);
                SetChildActive(clone.transform, "Explanations (1)", true);

                var topTf = clone.transform.Find("fall text");
                var topTmp = topTf != null ? topTf.GetComponent<TMP_Text>() : null;
                if (topTmp != null)
                {
                    topTmp.text = _rookCatchIsLookBack
                        ? "You looked back into the dark and must now"
                        : "The shadow has caught you, and you must now";
                    topTmp.ForceMeshUpdate();
                }

                var titleTf = clone.transform.Find("call it a day (1)");
                var titleTmp = titleTf != null ? titleTf.GetComponent<TMP_Text>() : null;
                if (titleTmp != null)
                {
                    titleTmp.text = "CALL IT A NIGHT";
                    titleTmp.ForceMeshUpdate();
                }

                var explRoot = clone.transform.Find("Explanations (1)");
                if (explRoot != null)
                {
                    SetChildActive(explRoot, "arrow (1)", false);
                    SetChildActive(explRoot, "Explanation text:", true);
                    SetChildActive(explRoot, "Explanation text: (1)", false);

                    var bodyTf = explRoot.Find("Explanation text:");
                    var bodyTmp = bodyTf != null ? bodyTf.GetComponent<TMP_Text>() : null;
                    if (bodyTmp != null)
                    {
                        bodyTmp.text =
                            "The shadow trailing behind you has closed\n" +
                            "the distance, forcing you to hide carefully\n" +
                            "until they leave.\n\n" +
                            "You can challenge the Rook again tomorrow,\n" +
                            "however, the house might be a <i>little bit</i> different.";
                        bodyTmp.ForceMeshUpdate();
                    }

                    var promptTf = explRoot.Find("Explanation text: (1)");
                    if (promptTf != null)
                        _rookEndScreenPromptGo = promptTf.gameObject;
                }

                // Hide the Layer 13 corner HUD camera (Steps/Gems/Room Text) while CALL IT A NIGHT is shown,
                // matching vanilla ZERO STEP ENDING's stark black interstitial screen.
                var hudCamGo = GameObject.Find("/__SYSTEM/HUD/UI OVERLAY CAM - on top Layer 13");
                var hudCam = hudCamGo != null ? hudCamGo.GetComponent<Camera>() : null;
                if (hudCam != null && hudCam.enabled)
                {
                    hudCam.enabled = false;
                    _rookHiddenHudCam = hudCam;
                }

                clone.SetActive(true);
                _rookEndScreenGo = clone;
                _rookContinuePromptShown = false;
                ExpansionCore.DebugInfo("[ExpandedChess] Displayed native 'CALL IT A NIGHT' end-of-day screen.");
                return true;
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[ExpandedChess] TryShowRookCallItANightScreen error: {ex}");
                DestroyRookEndScreen();
                return false;
            }
        }

        private static void HideGlobalCursor()
        {
            var gmGo = GameObject.Find("/Global Manager");
            if (gmGo == null) return;
            var gmFsms = gmGo.GetComponents<PlayMakerFSM>();
            for (int i = 0; i < gmFsms.Length; i++)
            {
                var cursorVar = gmFsms[i]?.FsmVariables?.FindFsmInt("NewCursor");
                if (cursorVar != null) cursorVar.Value = 0;
            }
        }

        private void PlayTentativeWarningStep(RookSwarmStep step)
        {
            var playerTf = ExpansionSceneCache.GetPlayerTransform();
            Vector3 anchor = playerTf != null ? (playerTf.position + Vector3.up * 0.3f) : Vector3.zero;
            Vector3 fromDir = _rookHasActiveDoor
                ? -_rookEntryForwardXZ
                : (playerTf != null ? -playerTf.forward : Vector3.back);
            fromDir.y = 0f;
            fromDir = fromDir.sqrMagnitude > 0.001f ? fromDir.normalized : Vector3.back;
            Vector3 rightDir = new Vector3(fromDir.z, 0f, -fromDir.x);

            Vector3 pos = anchor + fromDir * step.BackDist + rightDir * step.SideOffset;
            World.ExpansionAudioService.PlayOneShot3D(
                step.ClipName,
                pos,
                volume: step.Volume,
                pitch: step.Pitch,
                maxDist: 22f,
                bus: World.MixerBus.Gameplay);
        }

        private void DecayRookLookBackWarning(float dt)
        {
            if (_rookLookBackHoldSeconds <= 0f) return;
            _rookLookBackHoldSeconds = Mathf.Max(0f, _rookLookBackHoldSeconds - dt * 2.4f);
            if (_rookLookBackHoldSeconds <= 0.001f)
            {
                _rookLookBackHoldSeconds = 0f;
                _rookWarnStepStage = 0;
                NativeBlueprintUi.SetScreenCurtain(0f);
            }
            else
            {
                float t = Mathf.Clamp01(_rookLookBackHoldSeconds / RookLookBackCatchSeconds);
                // Re-arm earlier tentative steps if the player looked away long enough for shadow to recede
                while (_rookWarnStepStage > 0 && t < RookPreEndTentativeSteps[_rookWarnStepStage - 1].DelaySec - 0.08f)
                    _rookWarnStepStage--;
                float smooth = t * t * (3f - 2f * t);
                NativeBlueprintUi.SetScreenCurtain(Mathf.Lerp(0.08f, 0.65f, smooth));
            }
        }

        private void TriggerRookShadowCatch(string message, bool isLookBack)
        {
            if (_rookShadowCatchTriggered) return;
            float now = Time.unscaledTime;
            _rookShadowCatchTriggered = true;
            _rookCatchIsLookBack = isLookBack;
            RedTrialFailedToday = true;
            World.BelvedereController.NotifyRedTrialChanged();
            _rookCatchPhase = RookCatchPhase.CatchBlackout;
            _rookCatchPhaseStartedAt = now;
            _rookCurtainReleaseAt = 0f;

            // Freeze player locomotion during the catch sequence so they can't walk out or open menus
            if (_rookCachedFpc == null)
            {
                var p = ExpansionSceneCache.GetPlayerObject();
                if (p != null) _rookCachedFpc = p.GetComponent<FirstPersonController>();
            }
            if (_rookCachedFpc != null) _rookCachedFpc.enabled = false;

            FadeOutAlzara3VoiceOver(now);
            StartRookSwarmFootsteps(now);
            NativeBlueprintUi.TriggerScreenFlash(new Color(0.28f, 0.02f, 0.03f, 0.90f), 1.15f);
            NativeBlueprintUi.SetScreenCurtain(0.80f);
            ExpansionCore.DebugInfo($"[ExpandedChess] Red Rook Stalking Shadow catch (lookBack={isLookBack}) -> 'CALL IT A NIGHT' in {RookCatchBlackoutSeconds:F2}s: {message}");
        }

        private void StartRookSwarmFootsteps(float now)
        {
            var playerTf = ExpansionSceneCache.GetPlayerTransform();
            Vector3 anchor = playerTf != null ? (playerTf.position + Vector3.up * 0.3f) : Vector3.zero;
            Vector3 fromDir = _rookHasActiveDoor
                ? -_rookEntryForwardXZ
                : (playerTf != null ? -playerTf.forward : Vector3.back);
            fromDir.y = 0f;
            fromDir = fromDir.sqrMagnitude > 0.001f ? fromDir.normalized : Vector3.back;

            _rookSwarmAnchorPos = anchor;
            _rookSwarmFromDirXZ = fromDir;
            _rookSwarmRightXZ = new Vector3(fromDir.z, 0f, -fromDir.x);
            _rookSwarmStartedAt = now;
            _rookSwarmNextIndex = 0;

            // Fire the opening step immediately so the catch impact has zero audio latency
            TickRookSwarmFootsteps(now);
        }

        private void TickRookSwarmFootsteps(float now)
        {
            if (_rookSwarmNextIndex >= RookCatchFootstepSwarm.Length) return;

            float elapsed = now - _rookSwarmStartedAt;
            while (_rookSwarmNextIndex < RookCatchFootstepSwarm.Length &&
                   elapsed >= RookCatchFootstepSwarm[_rookSwarmNextIndex].DelaySec)
            {
                var step = RookCatchFootstepSwarm[_rookSwarmNextIndex++];
                Vector3 pos = _rookSwarmAnchorPos
                            + _rookSwarmFromDirXZ * step.BackDist
                            + _rookSwarmRightXZ * step.SideOffset;
                World.ExpansionAudioService.PlayOneShot3D(
                    step.ClipName,
                    pos,
                    volume: step.Volume,
                    pitch: step.Pitch,
                    maxDist: 22f,
                    bus: World.MixerBus.Gameplay);
            }
        }

        private void TriggerEndOfDay()
        {
            try
            {
                HideGlobalCursor();

                // Cache END OF DAY | HISTORY so TickRookCatchSequence can clear the black curtain
                // the instant the vanilla End of Day Diary fades in (zero bright flash, zero stuck curtain!).
                _rookCachedEndOfDayHistoryGo = GameObject.Find("/UI OVERLAY CAM/END OF DAY | HISTORY");
                if (_rookCachedEndOfDayHistoryGo == null)
                {
                    var overlayCam = GameObject.Find("/UI OVERLAY CAM");
                    if (overlayCam != null)
                    {
                        var histTf = overlayCam.transform.Find("END OF DAY | HISTORY");
                        if (histTf != null) _rookCachedEndOfDayHistoryGo = histTf.gameObject;
                    }
                }

                var dayGo = GameObject.Find("/DAY");
                if (dayGo != null)
                {
                    var fsms = dayGo.GetComponents<PlayMakerFSM>();
                    for (int i = 0; i < fsms.Length; i++)
                    {
                        var fsm = fsms[i];
                        if (fsm == null) continue;
                        if (_rookCachedDayFsm == null) _rookCachedDayFsm = fsm;
                        string beforeState = fsm.ActiveStateName ?? "";
                        fsm.SendEvent("despawn");
                        string afterState = fsm.ActiveStateName ?? "";
                        ExpansionCore.DebugInfo(
                            $"[ExpandedChess] Sent 'despawn' to /DAY FSM '{fsm.FsmName}' ({beforeState} -> {afterState}).");
                    }
                }
                else
                {
                    // Fallback: never leave black curtain stuck if /DAY wasn't found
                    _rookCurtainReleaseAt = 0f;
                    _rookCatchPhase = RookCatchPhase.None;
                    NativeBlueprintUi.SetScreenCurtain(0f);
                    ExpansionCore.Log.Warning("[ExpandedChess] TriggerEndOfDay: /DAY not found; cleared screen curtain.");
                }
            }
            catch (Exception ex)
            {
                _rookCurtainReleaseAt = 0f;
                _rookCatchPhase = RookCatchPhase.None;
                NativeBlueprintUi.SetScreenCurtain(0f);
                ExpansionCore.Log.Error($"[ExpandedChess] TriggerEndOfDay error: {ex}");
            }
        }

#if DEBUG
        public static bool DebugDismissRookEndScreen()
        {
            if (_instance == null || _instance._rookCatchPhase != RookCatchPhase.CallItANightScreen)
                return false;
            _instance.BeginRookEndScreenDismiss(Time.unscaledTime);
            return true;
        }
#endif

        // --------------------------------------------------------------------
        // Alzara Prophecy #3 Audio-Only Voice-Over (Vanilla VideoClip, Zero Video Render)
        // --------------------------------------------------------------------
        private const string Alzara3ClipName = "ALZARA 3";
        // Verified against ALZARA 3.m4v waveform:
        //   34.00s = low boom + "I see a shadow in the doorway."
        //   78.75s..81.75s = "but now... afraid." + 82.00s low boom tail
        //   86.75s = "What you have heard here has been foreseen..." (cut cleanly before this!)
        private const double Alzara3StartSeconds = 33.40;
        private const double Alzara3FadeOutStartSeconds = 84.20;
        private const double Alzara3EndSeconds = 85.80;
        private const float Alzara3FadeInSeconds = 0.45f;
        private const float Alzara3VoiceVolume = 0.72f;
        private const float Alzara3CatchFadeOutSeconds = 0.45f;

        private static VideoClip ResolveAlzara3VideoClip()
        {
            if (_cachedAlzara3Clip != null) return _cachedAlzara3Clip;
            if (_alzara3ClipSearched) return null;
            _alzara3ClipSearched = true;

            try
            {
                var dbs = Resources.FindObjectsOfTypeAll<VideosScriptableObject>();
                if (dbs != null && dbs.Length > 0 && dbs[0] != null && dbs[0].videoList != null)
                {
                    var list = dbs[0].videoList;
                    for (int i = 0; i < list.Count; i++)
                    {
                        var entry = list[i];
                        if (entry == null || string.IsNullOrEmpty(entry.name)) continue;
                        if (string.Equals(entry.name, Alzara3ClipName, StringComparison.OrdinalIgnoreCase) && entry.defaultClip != null)
                        {
                            _cachedAlzara3Clip = entry.defaultClip;
                            return _cachedAlzara3Clip;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[ExpandedChess] Alzara 3 DB lookup failed: {ex.Message}");
            }

            try
            {
                var clips = Resources.FindObjectsOfTypeAll<VideoClip>();
                if (clips != null)
                {
                    for (int i = 0; i < clips.Length; i++)
                    {
                        var c = clips[i];
                        if (c != null && string.Equals(c.name, Alzara3ClipName, StringComparison.OrdinalIgnoreCase))
                        {
                            _cachedAlzara3Clip = c;
                            return _cachedAlzara3Clip;
                        }
                    }
                }
            }
            catch { }

            return null;
        }

        private void StartAlzara3VoiceOver()
        {
            try
            {
                StopAlzara3VoiceOver();

                var clip = ResolveAlzara3VideoClip();
                if (clip == null)
                {
                    ExpansionCore.Log.Warning("[ExpandedChess] Could not resolve vanilla VideoClip 'ALZARA 3' for Rook voice-over.");
                    return;
                }

                // Cache /VIDEO CAM camera once so we immediately yield if a real cutscene starts
                if (_rookCachedVideoCam == null)
                {
                    var vcamGo = GameObject.Find("/VIDEO CAM");
                    if (vcamGo != null) _rookCachedVideoCam = vcamGo.GetComponent<Camera>();
                }

                var go = new GameObject("CotR_Alzara3VoiceOver");
                var audioSrc = go.AddComponent<AudioSource>();
                audioSrc.playOnAwake = false;
                audioSrc.loop = false;
                audioSrc.spatialBlend = 0f;
                // Keep muted until VideoPlayer finishes seeking to Alzara3StartSeconds (zero t=0 audio leak)
                audioSrc.volume = 0f;
                World.ExpansionAudioService.BindMixerGroup(audioSrc, World.MixerBus.BackgroundFx);

                var vp = go.AddComponent<VideoPlayer>();
                vp.playOnAwake = false;
                vp.isLooping = false;
                vp.renderMode = VideoRenderMode.APIOnly;
                vp.source = VideoSource.VideoClip;
                vp.clip = clip;
                vp.timeUpdateMode = VideoTimeUpdateMode.UnscaledGameTime;
                vp.audioOutputMode = VideoAudioOutputMode.AudioSource;
                vp.controlledAudioTrackCount = 1;
                vp.EnableAudioTrack(0, true);
                vp.SetTargetAudioSource(0, audioSrc);
                vp.time = Alzara3StartSeconds;
                vp.Prepare();

                _rookAlzaraVoGo = go;
                _rookAlzaraVoPlayer = vp;
                _rookAlzaraVoAudio = audioSrc;
                _rookAlzaraVoStartedPlaying = false;
                _rookAlzaraVoSeekSettled = false;
                _rookAlzaraVoFadeInStartAt = 0f;
                _rookAlzaraVoPausedByTimeScale = false;
                _rookAlzaraVoFadingOut = false;

                ExpansionCore.DebugInfo(
                    $"[ExpandedChess] Preparing audio-only Alzara Prophecy #3 ('{clip.name}', slice {Alzara3StartSeconds:F2}s..{Alzara3EndSeconds:F2}s) for Red Rook start.");
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[ExpandedChess] StartAlzara3VoiceOver error: {ex}");
                StopAlzara3VoiceOver();
            }
        }

        private void FadeOutAlzara3VoiceOver(float now)
        {
            if (_rookAlzaraVoGo == null || _rookAlzaraVoFadingOut) return;
            _rookAlzaraVoFadingOut = true;
            _rookAlzaraVoFadeStartAt = now;
            _rookAlzaraVoFadeStartVol = _rookAlzaraVoAudio != null ? _rookAlzaraVoAudio.volume : Alzara3VoiceVolume;
        }

        private void StopAlzara3VoiceOver()
        {
            try
            {
                if (_rookAlzaraVoPlayer != null)
                {
                    _rookAlzaraVoPlayer.Stop();
                    _rookAlzaraVoPlayer.clip = null;
                }
            }
            catch { }

            if (_rookAlzaraVoGo != null)
            {
                Object.Destroy(_rookAlzaraVoGo);
                _rookAlzaraVoGo = null;
            }
            _rookAlzaraVoPlayer = null;
            _rookAlzaraVoAudio = null;
            _rookAlzaraVoStartedPlaying = false;
            _rookAlzaraVoSeekSettled = false;
            _rookAlzaraVoFadeInStartAt = 0f;
            _rookAlzaraVoPausedByTimeScale = false;
            _rookAlzaraVoFadingOut = false;
        }

        private void TickAlzara3VoiceOver(float now)
        {
            if (_rookAlzaraVoGo == null || _rookAlzaraVoPlayer == null) return;

            // Yield immediately if vanilla /VIDEO CAM begins playing a real cutscene
            if (_rookCachedVideoCam != null && _rookCachedVideoCam.enabled && _rookCachedVideoCam.gameObject.activeInHierarchy)
            {
                StopAlzara3VoiceOver();
                return;
            }

            if (_rookAlzaraVoFadingOut)
            {
                float u = Mathf.Clamp01((now - _rookAlzaraVoFadeStartAt) / Alzara3CatchFadeOutSeconds);
                if (_rookAlzaraVoAudio != null)
                    _rookAlzaraVoAudio.volume = Mathf.Lerp(_rookAlzaraVoFadeStartVol, 0f, u);
                if (u >= 1f)
                    StopAlzara3VoiceOver();
                return;
            }

            // Pause cleanly when the game is paused (Esc menu), resume when unpaused
            bool isPaused = Time.timeScale <= 0.01f;
            if (!_rookAlzaraVoStartedPlaying)
            {
                if (!isPaused && _rookAlzaraVoPlayer.isPrepared)
                {
                    if (_rookAlzaraVoPlayer.time < Alzara3StartSeconds - 0.5)
                        _rookAlzaraVoPlayer.time = Alzara3StartSeconds;
                    _rookAlzaraVoStartedPlaying = true;
                    _rookAlzaraVoPlayer.Play();
                    ExpansionCore.DebugInfo($"[ExpandedChess] Started audio-only Alzara Prophecy #3 voice-over at {_rookAlzaraVoPlayer.time:F2}s.");
                }
                return;
            }

            if (isPaused && !_rookAlzaraVoPausedByTimeScale)
            {
                _rookAlzaraVoPausedByTimeScale = true;
                _rookAlzaraVoPlayer.Pause();
                return;
            }
            if (!isPaused && _rookAlzaraVoPausedByTimeScale)
            {
                _rookAlzaraVoPausedByTimeScale = false;
                _rookAlzaraVoPlayer.Play();
                return;
            }
            if (isPaused) return;

            double curT = _rookAlzaraVoPlayer.time;

            // Wait until the seek actually reaches Alzara3StartSeconds before unmuting & fading in
            if (!_rookAlzaraVoSeekSettled)
            {
                if (curT < Alzara3StartSeconds - 0.45)
                    return;
                _rookAlzaraVoSeekSettled = true;
                _rookAlzaraVoFadeInStartAt = now;
            }

            // Clean stop at Alzara3EndSeconds (right after "but now... afraid." + low boom tail)
            if (curT >= Alzara3EndSeconds || (!_rookAlzaraVoPlayer.isPlaying && curT >= Alzara3StartSeconds + 1.0))
            {
                ExpansionCore.DebugInfo($"[ExpandedChess] Alzara Prophecy #3 voice-over reached end cut ({curT:F2}s) -> stopped.");
                StopAlzara3VoiceOver();
                return;
            }

            // Smooth fade-in at start and smooth fade-out across [Alzara3FadeOutStartSeconds..Alzara3EndSeconds]
            if (_rookAlzaraVoAudio != null)
            {
                float vol = Alzara3VoiceVolume;
                float fadeInElapsed = now - _rookAlzaraVoFadeInStartAt;
                if (fadeInElapsed < Alzara3FadeInSeconds)
                    vol *= Mathf.Clamp01(fadeInElapsed / Alzara3FadeInSeconds);

                if (curT >= Alzara3FadeOutStartSeconds)
                {
                    float outU = Mathf.Clamp01((float)((curT - Alzara3FadeOutStartSeconds) / (Alzara3EndSeconds - Alzara3FadeOutStartSeconds)));
                    vol *= (1f - outU);
                }

                _rookAlzaraVoAudio.volume = vol;
            }
        }

#if DEBUG
        public static bool DebugSeekAlzara3Vo(float sec)
        {
            if (_instance == null || _instance._rookAlzaraVoPlayer == null) return false;
            _instance._rookAlzaraVoPlayer.time = sec;
            return true;
        }

        public static string DebugGetRookShadowStatus()
        {
            if (_instance == null) return "no-instance";
            string dayState = _instance._rookCachedDayFsm != null ? (_instance._rookCachedDayFsm.ActiveStateName ?? "") : "(uncached)";
            string voState = _instance._rookAlzaraVoPlayer != null
                ? $"prep={_instance._rookAlzaraVoPlayer.isPrepared},play={_instance._rookAlzaraVoPlayer.isPlaying},t={_instance._rookAlzaraVoPlayer.time:F2}s,vol={(_instance._rookAlzaraVoAudio != null ? _instance._rookAlzaraVoAudio.volume : 0f):F2}"
                : "off";
            return $"trial={ActiveRedTrialToday} failed={RedTrialFailedToday} activeDoor={_instance._rookHasActiveDoor} " +
                   $"clearedSouth={_instance._rookClearedSouthThreshold} " +
                   $"tile=({_instance._rookCurrentTileCol},{_instance._rookCurrentTileRank}) visited={_instance._rookVisitedTileKeys.Count} " +
                   $"doorPos=({_instance._rookDoorEntryPos.x:F2},{_instance._rookDoorEntryPos.y:F2},{_instance._rookDoorEntryPos.z:F2}) " +
                   $"hold={_instance._rookLookBackHoldSeconds:F2}s warnSteps={_instance._rookWarnStepStage}/{RookPreEndTentativeSteps.Length} " +
                   $"catch={_instance._rookShadowCatchTriggered} " +
                   $"phase={_instance._rookCatchPhase} prompt={_instance._rookContinuePromptShown} " +
                   $"swarm={_instance._rookSwarmNextIndex}/{RookCatchFootstepSwarm.Length} vo=[{voState}] dayState={dayState}";
        }
#endif

        // --------------------------------------------------------------------
        // Part 4: Red Trial Evaluation & Room 46 Shatter Vignette
        // --------------------------------------------------------------------
        private void EvaluateActiveRedTrial()
        {
            if (string.IsNullOrEmpty(ActiveRedTrialToday) || RedTrialFailedToday) return;

            // Live fail checks for strict-house trials
            if (string.Equals(ActiveRedTrialToday, TrialRedPawn, StringComparison.OrdinalIgnoreCase) && _draftedRedRoomToday)
            {
                RedTrialFailedToday = true;
                World.BelvedereController.NotifyRedTrialChanged();
                NativeBlueprintUi.TriggerScreenFlash(new Color(0.55f, 0.08f, 0.08f, 0.55f), 0.9f);
                NativeBlueprintUi.ShowCostTradeoffBanner(
                    "RED PAWN", "VOW BROKEN", "RED ROOM DRAFTED",
                    holdSeconds: 2.6f,
                    titleTint: new Color(0.96f, 0.36f, 0.36f, 1f));
                return;
            }

            if (string.Equals(ActiveRedTrialToday, TrialRedQueen, StringComparison.OrdinalIgnoreCase) && _draftedNonBlueManorRoomToday)
            {
                RedTrialFailedToday = true;
                World.BelvedereController.NotifyRedTrialChanged();
                NativeBlueprintUi.TriggerScreenFlash(new Color(0.55f, 0.08f, 0.08f, 0.55f), 0.9f);
                NativeBlueprintUi.ShowCostTradeoffBanner(
                    "RED QUEEN", "VOW BROKEN", "NON-BLUE ROOM DRAFTED",
                    holdSeconds: 2.6f,
                    titleTint: new Color(0.96f, 0.36f, 0.36f, 1f));
                return;
            }

            // Every Red Resistance Trial culminates upon reaching Room 46!
            if (!IsPlayerInRoom46()) return;

            bool completed = false;
            switch (ActiveRedTrialToday)
            {
                case TrialRedPawn:
                    completed = !_draftedRedRoomToday;
                    break;

                case TrialRedKnight:
                    completed = HasAllRedKnightWeapons();
                    break;

                case TrialRedBishop:
                    if (GameBridge.Count("Gold") >= BishopGoldRequired)
                    {
                        GameBridge.Give("Gold", -BishopGoldRequired, sound: true);
                        completed = true;
                    }
                    break;

                case TrialRedRook:
                    completed = !_rookShadowCatchTriggered;
                    break;

                case TrialRedQueen:
                    completed = !_draftedNonBlueManorRoomToday && CountFullManorTiles() >= QueenFullManorTiles;
                    break;

                case TrialRedKing:
                    if (CountRubiesPickedUpToday() >= KingRubiesRequired &&
                        HasInventoryItemMatching("POWER HAMMER"))
                    {
                        // Rubies picked up during the Red King challenge are withheld from spendable Gems
                        // and tracked in their own Fenn Ruby counter. Only require/deduct Gems for any
                        // rubies somehow collected earlier in the day before Red King was accepted.
                        int extraGemsNeeded = Math.Max(0, KingRubiesRequired - CountRubiesWithheldFromGemsToday());
                        if (extraGemsNeeded == 0)
                        {
                            completed = true;
                        }
                        else if (GameBridge.Count("Gems") >= extraGemsNeeded)
                        {
                            GameBridge.Give("Gems", -extraGemsNeeded, sound: true);
                            completed = true;
                        }
                    }
                    break;
            }

            if (completed)
                CompleteRedTrialWithVignette(ActiveRedTrialToday);
        }

        private void CompleteRedTrialWithVignette(string pieceId)
        {
            EnsureSaveListsValid();
            var list = ExpansionSaveState.Current.ShatteredRedChessPieces;
            bool wasAlreadyDefeated = IsRedPieceShattered(pieceId);
            if (!wasAlreadyDefeated)
            {
                list.Add(pieceId);
                if (string.Equals(pieceId, TrialRedRook, StringComparison.OrdinalIgnoreCase))
                    ExpansionSaveState.Current.RedRookShatteredDay = Math.Max(1, GameBridge.Day());
            }

            if (!ExpansionSaveState.Current.RedChessBoardUnlocked)
                ExpansionSaveState.Current.RedChessBoardUnlocked = true;

            if (string.Equals(ExpansionSaveState.Current.ArmedRedChessTrial, pieceId, StringComparison.OrdinalIgnoreCase))
                ExpansionSaveState.Current.ArmedRedChessTrial = "";

            ActiveRedTrialToday = "";
            RedTrialFailedToday = false;
            _advancedEntranceRedTrialId = "";
            ResetRookShadowState();
            ExpansionSaveState.Save();
            World.BelvedereController.NotifyRedTrialChanged();
            World.TravelMementoDisplay.RefreshAllTableDisplays();

            HideShatteredPieceOnBoard(pieceId);
            RefreshEntranceBoardPieces();

            // Trigger Room 46 Shatter Vignette
            _vignetteActive = true;
            _vignetteTimer = 0f;
            _vignettePieceId = pieceId;
            _vignetteRevealReward = !wasAlreadyDefeated;
            PlayShatterSfx();
            NativeBlueprintUi.TriggerScreenFlash(new Color(0.88f, 0.14f, 0.14f, 0.78f), 1.55f);

            int count = list.Count;
            ExpansionCore.DebugInfo($"[ExpandedChess] {(wasAlreadyDefeated ? "Replayed" : "Shattered")} '{pieceId}' ({count}/{AllRedTrials.Length}) in Room 46.");

            if (string.Equals(pieceId, TrialRedKing, StringComparison.OrdinalIgnoreCase) && !ExpansionSaveState.Current.RedChessCapstoneUnlocked)
            {
                ExpansionSaveState.Current.RedChessCapstoneUnlocked = true;
                ExpansionSaveState.Save();
                ExpansionCore.DebugInfo("[ExpandedChess] Red King shattered -> Mandate of the Realms permanently unlocked.");
            }

            RedChessRewardsController.OnRedPieceShattered(pieceId);
        }

        private void TickShatterVignette(float dt)
        {
            _vignetteTimer += dt;
            // Brief dramatic vignette curtain dip (0.0..0.4s darken, 0.4..1.4s hold, 1.4..2.4s fade out)
            if (_vignetteTimer < 0.35f)
                NativeBlueprintUi.SetScreenCurtain((_vignetteTimer / 0.35f) * 0.42f);
            else if (_vignetteTimer < 1.25f)
                NativeBlueprintUi.SetScreenCurtain(0.42f);
            else if (_vignetteTimer < 2.25f)
                NativeBlueprintUi.SetScreenCurtain((1f - (_vignetteTimer - 1.25f) / 1.0f) * 0.42f);
            else
            {
                NativeBlueprintUi.SetScreenCurtain(0f);
                _vignetteActive = false;
                if (_vignetteRevealReward && !string.IsNullOrEmpty(_vignettePieceId))
                {
                    string revealedId = _vignettePieceId;
                    _vignetteRevealReward = false;
                    ShowRedRewardReadOnlyPopup(revealedId);
                }
            }
        }


        // --------------------------------------------------------------------
        // Procedural Shatter & Distant Footstep Audio Cues (Zero External Files)
        // --------------------------------------------------------------------
        private int _stalkStepIndex;

        private void EnsureAudioSource()
        {
            if (_sfxSource != null) return;
            var player = ExpansionSceneCache.GetPlayerObject();
            if (player == null) return;
            _sfxSource = player.GetComponent<AudioSource>();
            if (_sfxSource == null) _sfxSource = player.AddComponent<AudioSource>();
            World.ExpansionAudioService.BindMixerGroup(_sfxSource, World.MixerBus.Gameplay);
        }

        private void PlayShatterSfx()
        {
            try
            {
                World.ExpansionAudioService.PlayOneShot2D("ice hammer destruction", 0.82f, 0.94f, World.MixerBus.Gameplay);
                World.ExpansionAudioService.PlayOneShot2D("Piggy Crash III", 0.72f, 0.92f, World.MixerBus.Gameplay);
                EnsureAudioSource();
                if (_sfxSource == null) return;
                if (_shatterClip == null)
                {
                    const int sr = 22050;
                    const int len = (int)(sr * 1.15f);
                    var samples = new float[len];
                    var rng = new System.Random(1987);
                    for (int i = 0; i < len; i++)
                    {
                        float t = i / (float)sr;
                        float noise = (float)(rng.NextDouble() * 2.0 - 1.0);
                        // Sharp stone-crack impact + resonant low thud + scattered shard clicks
                        float impact = Mathf.Exp(-t * 22f) * (noise * 0.7f + Mathf.Sin(t * 165f * Mathf.PI * 2f) * 0.55f);
                        float crumble = Mathf.Exp(-t * 4.5f) * noise * 0.25f * (0.5f + 0.5f * Mathf.Sin(t * 42f));
                        samples[i] = Mathf.Clamp((impact + crumble) * 0.75f, -1f, 1f);
                    }
                    _shatterClip = AudioClip.Create("CotR_RedChessShatter", len, 1, sr, false);
                    _shatterClip.hideFlags = HideFlags.DontUnloadUnusedAsset;
                    _shatterClip.SetData(samples, 0);
                }
                _sfxSource.PlayOneShot(_shatterClip, 0.45f);
                World.ExpansionAudioService.RecordOneShot(_shatterClip, _sfxSource.pitch, World.MixerBus.Gameplay, "2D");
            }
            catch { }
        }

        private void PlayFootstepCue()
        {
            try
            {
                var playerTf = ExpansionSceneCache.GetPlayerTransform();
                string clipName = (_stalkStepIndex++ % 4) switch
                {
                    0 => "Rock Footstep Reverb 1",
                    1 => "Rock Footstep Reverb 2",
                    2 => "Rock Footstep Reverb 3",
                    _ => "Rock Footstep Reverb 4"
                };
                var vanClip = World.ExpansionAudioService.GetClip(clipName);
                if (vanClip != null && playerTf != null)
                {
                    Vector3 behind = _rookHasActiveDoor
                        ? (_rookDoorEntryPos - _rookEntryForwardXZ * 2.0f)
                        : (playerTf.position - playerTf.forward * 4.0f);
                    World.ExpansionAudioService.PlayClip3D(vanClip, behind, 0.45f, 0.86f, maxDist: 18f, World.MixerBus.BackgroundFx);
                    return;
                }

                EnsureAudioSource();
                if (_sfxSource == null) return;
                if (_footstepClip == null)
                {
                    const int sr = 22050;
                    const int len = (int)(sr * 0.65f);
                    var samples = new float[len];
                    var rng = new System.Random(303);
                    for (int i = 0; i < len; i++)
                    {
                        float t = i / (float)sr;
                        float noise = (float)(rng.NextDouble() * 2.0 - 1.0);
                        // Two soft muffled distant footsteps (at t=0.04s and t=0.36s)
                        float s1 = t >= 0.04f ? Mathf.Exp(-(t - 0.04f) * 32f) * (Mathf.Sin((t - 0.04f) * 95f * Mathf.PI * 2f) * 0.5f + noise * 0.25f) : 0f;
                        float s2 = t >= 0.36f ? Mathf.Exp(-(t - 0.36f) * 34f) * (Mathf.Sin((t - 0.36f) * 88f * Mathf.PI * 2f) * 0.45f + noise * 0.22f) : 0f;
                        samples[i] = Mathf.Clamp((s1 + s2) * 0.45f, -1f, 1f);
                    }
                    _footstepClip = AudioClip.Create("CotR_StalkingFootstep", len, 1, sr, false);
                    _footstepClip.hideFlags = HideFlags.DontUnloadUnusedAsset;
                    _footstepClip.SetData(samples, 0);
                }
                _sfxSource.PlayOneShot(_footstepClip, 0.65f);
                World.ExpansionAudioService.RecordOneShot(_footstepClip, _sfxSource.pitch, World.MixerBus.Gameplay, "2D");
            }
            catch { }
        }

    }
}
