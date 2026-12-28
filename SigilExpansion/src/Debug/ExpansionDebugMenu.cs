using System;
using System.IO;
using System.Text;
using System.Text.Json;
using BluePrinceExpansion.Orindia;
using BluePrinceExpansion.Powers;
using BluePrinceFramework.Hosting;
using BluePrinceRooms;
using Il2Cpp;
using MelonLoader;
using UnityEngine;
using UnityStandardAssets.Characters.FirstPerson;

namespace BluePrinceExpansion.DebugTools
{
    /// <summary>
    /// TEMPORARY DEVELOPER DEBUG MENU (remove this file before release).
    /// Press [F] in-game to open/close. Provides quick testing shortcuts for:
    ///   1. Force-enabling all 8 Sigil rewards (bypassing acquisition & 3-slot cap)
    ///   2. Force-activating any of the 8 Mora-Jai House puzzle rewards
    ///   3. Force-enabling all 4 Orindian Black Flames
    ///   4. Teleporting safely to Entrance Hall, Inner Sanctum, or Room 46
    ///   5. Setting Steps, Gems, Dice, and Keys to 99 and Gold to 999
    /// </summary>
    public sealed partial class ExpansionDebugMenu : IExpansionModule, IGuiOverlay
    {
        public string Name => "ExpansionDebugMenu";
        public int Priority => 999;

        private static readonly MoraJaiColor[] AllMoraJaiColors =
        {
            MoraJaiColor.Blue,
            MoraJaiColor.Red,
            MoraJaiColor.Purple,
            MoraJaiColor.Yellow,
            MoraJaiColor.Green,
            MoraJaiColor.Pink,
            MoraJaiColor.Orange,
            MoraJaiColor.Black
        };

        private static ExpansionDebugMenu _instance;

        private bool _open;
        private bool _playtestLockActive;
        private FirstPersonController _pausedFpc;
        private bool _fpcWasEnabled;
        private CursorLockMode _prevLockMode = CursorLockMode.Locked;
        private bool _prevCursorVisible;
        private string _statusNote = "";

        private Texture2D _panelBgTex;
        private Texture2D _btnBgTex;
        private Texture2D _btnActiveTex;
        private Texture2D _dividerTex;
        private GUIStyle _panelStyle;
        private GUIStyle _titleStyle;
        private GUIStyle _sectionStyle;
        private GUIStyle _btnStyle;
        private GUIStyle _btnActiveStyle;
        private GUIStyle _noteStyle;
        private GUIStyle _footerHintStyle;
        private GUIStyle _audioSubHeaderStyle;
        private GUIStyle _audioMusicHeaderStyle;
        private GUIStyle _audioSfxHeaderStyle;
        private GUIStyle _audioRowNameStyle;
        private GUIStyle _audioRowMetaStyle;
        private GUIStyle _audioRowStatusPlayingStyle;
        private GUIStyle _audioRowStatusEndedStyle;
        private GUIStyle _audioEmptyStyle;
        private float _measuredBodyH = 420f;
        private Vector2 _scrollPos;

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
        }

        public static void DebugSetMenuOpen(bool open)
        {
            if (_instance == null) return;
            if (open && !_instance._open) _instance.OpenMenu();
            else if (!open && _instance._open) _instance.CloseMenu();
        }

        public void OnNewDay(int dayNumber)
        {
            if (_open) CloseMenu();
            EndInspectSession();
            _statusNote = "";
        }

        public void OnUpdate()
        {
            if (GridManager.Instance == null)
            {
                if (_open) CloseMenu();
                return;
            }

            UpdateInspector();

            if (Input.GetKeyDown(KeyCode.F))
            {
                if (_open) CloseMenu();
                else OpenMenu();
                return;
            }

            if (!_open) return;

            if (Input.GetKeyDown(KeyCode.Escape))
            {
                CloseMenu();
                return;
            }

            NativeBlueprintUi.SetCustomCursorLock(false);
            if (Cursor.lockState != CursorLockMode.None)
                Cursor.lockState = CursorLockMode.None;
            if (!Cursor.visible)
                Cursor.visible = true;
        }

        public void OnGui()
        {
            if (GridManager.Instance != null) DrawInspectorBar();
            if (!_open || GridManager.Instance == null) return;

            EnsureStyles();

            const float outerMargin = 20f;
            const float panelGap = 16f;
            const float padX = 16f;
            const float padTop = 14f;
            const float padBottom = 14f;
            const float headerH = 34f;
            const float footerH = 48f;
            const float sectionColGap = 18f;

            bool audioSideBySide = Screen.width >= 1480f;
            float audioW;
            float w;
            if (audioSideBySide)
            {
                audioW = Math.Min(520f, Math.Max(360f, Screen.width - 1320f - outerMargin * 2f - panelGap));
                w = Math.Min(1320f, Screen.width - audioW - outerMargin * 2f - panelGap);
            }
            else
            {
                w = Math.Min(1248f, Math.Max(720f, Screen.width - outerMargin * 2f));
                audioW = Math.Min(520f, w);
            }

            float x = outerMargin;
            float y = 36f;
            float maxPanelH = Math.Max(320f, Screen.height - y - outerMargin);
            float chromeH = padTop + headerH + footerH + padBottom;
            float maxBodyH = Math.Max(180f, maxPanelH - chromeH);
            float bodyH = Math.Min(maxBodyH, Math.Max(220f, _measuredBodyH));
            float h = chromeH + bodyH;

            GUI.Box(new Rect(x, y, w, h), GUIContent.none, _panelStyle);

            float cx = x + padX;
            float cw = w - padX * 2f;
            float cy = y + padTop;

            const float closeBtnW = 64f;
            const float playtestBtnW = 148f;
            const float headerGap = 8f;
            GUI.Label(new Rect(cx, cy, cw - closeBtnW - playtestBtnW - headerGap * 2f, 26f), "EXPANSION DEBUG MENU  [F]", _titleStyle);
            if (GUI.Button(
                    new Rect(cx + cw - closeBtnW - headerGap - playtestBtnW, cy, playtestBtnW, 24f),
                    _playtestLockActive ? "Playtest Lock: ON" : "Playtest Lock: OFF",
                    _playtestLockActive ? _btnActiveStyle : _btnStyle))
            {
                TogglePlaytestLock();
            }
            if (GUI.Button(new Rect(cx + cw - closeBtnW, cy, closeBtnW, 24f), "Close", _btnStyle))
            {
                CloseMenu();
                return;
            }
            cy += headerH;

            float bodyTop = cy;
            bool useScroll = _measuredBodyH > maxBodyH + 1f;
            float innerW = useScroll ? (cw - 18f) : cw;
            float singleColW = (innerW - sectionColGap * 2f) / 3f;

            float col1X = useScroll ? 0f : cx;
            float col2X = col1X + singleColW + sectionColGap;
            float col3X = col2X + singleColW + sectionColGap;
            float colStartY = useScroll ? 0f : bodyTop;

            bool closedDuringDraw = false;
            float col1EndY = colStartY;
            float col2EndY = colStartY;
            float col3EndY = colStartY;

            if (useScroll)
            {
                _scrollPos = GUI.BeginScrollView(
                    new Rect(cx, bodyTop, cw, bodyH),
                    _scrollPos,
                    new Rect(0f, 0f, innerW, _measuredBodyH));
            }
            try
            {
                float dividerH = Math.Max(bodyH - 6f, _measuredBodyH - 6f);
                float div1X = col1X + singleColW + sectionColGap * 0.5f;
                float div2X = col2X + singleColW + sectionColGap * 0.5f;
                GUI.DrawTexture(new Rect(div1X, colStartY, 1f, dividerH), _dividerTex);
                GUI.DrawTexture(new Rect(div2X, colStartY, 1f, dividerH), _dividerTex);

                closedDuringDraw = DrawDebugColumn1(col1X, colStartY, singleColW, out col1EndY);
                if (!closedDuringDraw)
                    closedDuringDraw = DrawDebugColumn2(col2X, colStartY, singleColW, out col2EndY);
                if (!closedDuringDraw)
                    closedDuringDraw = DrawDebugColumn3(col3X, colStartY, singleColW, out col3EndY);
            }
            finally
            {
                if (useScroll)
                    GUI.EndScrollView();
            }

            if (closedDuringDraw)
                return;

            float measured = Math.Max(col1EndY - colStartY, Math.Max(col2EndY - colStartY, col3EndY - colStartY));
            if (measured > 60f)
                _measuredBodyH = measured;

            float footerY = bodyTop + bodyH + 6f;
            GUI.DrawTexture(new Rect(cx, footerY - 4f, cw, 1f), _dividerTex);

            const float hintW = 540f;
            float noteW = Math.Max(180f, cw - hintW - 12f);
            if (!string.IsNullOrEmpty(_statusNote))
                GUI.Label(new Rect(cx, footerY, noteW, 38f), _statusNote, _noteStyle);
            GUI.Label(new Rect(cx + cw - hintW, footerY + 6f, hintW, 24f), "Hotkeys [G] / [B] (docs) / [Z] (z-fighting): Save geotagged screenshot", _footerHintStyle);

            DrawAudioMonitorPanel(audioSideBySide, audioW, x, y, h, outerMargin);
        }

        private bool DrawDebugColumn1(float cx, float cy, float cw, out float endY)
        {
            const float colGap = 6f;
            float halfW = (cw - colGap) * 0.5f;

            // 1. Force-enable all 8 Sigil rewards & Evidence Folder quick impound
            GUI.Label(new Rect(cx, cy, cw, 20f), "1. Sigil Rewards & Evidence Folder", _sectionStyle);
            cy += 22f;
            bool allSigils = SigilManager.DebugForceAllSigils;
            string sigilLabel = allSigils
                ? "All 8 Sigils: ON (Disable)"
                : "Force-Enable All 8 Sigils";
            if (GUI.Button(new Rect(cx, cy, halfW, 30f), sigilLabel, allSigils ? _btnActiveStyle : _btnStyle))
            {
                SigilManager.DebugForceAllSigils = !allSigils;
                _statusNote = SigilManager.DebugForceAllSigils
                    ? "All 8 Sigils force-enabled (8/8 active)."
                    : "Sigil debug override disabled.";
                GameBridge.ShowMessage($"[Debug] {_statusNote}", 3.0f);
            }
            bool hasVerandaImpounded = FennAriesEvidenceFolder.HasStoredRoom &&
                string.Equals(FennAriesEvidenceFolder.StoredRoomName, "Veranda", StringComparison.OrdinalIgnoreCase);
            if (GUI.Button(new Rect(cx + halfW + colGap, cy, halfW, 30f), "Impound Veranda", hasVerandaImpounded ? _btnActiveStyle : _btnStyle))
            {
                _statusNote = DebugImpoundVeranda();
                GameBridge.ShowMessage($"[Debug] {_statusNote}", 3.0f);
            }
            cy += 40f;

            // 2. Force-activate any of the 8 Mora-Jai House puzzle rewards
            GUI.Label(new Rect(cx, cy, cw, 20f), $"2. Mora-Jai House Rewards (Active Today: {MoraJaiHouseManager.ActivatedColorToday})", _sectionStyle);
            cy += 22f;
            float colW = (cw - colGap * 3f) / 4f;
            for (int i = 0; i < AllMoraJaiColors.Length; i++)
            {
                int row = i / 4;
                int col = i % 4;
                var c = AllMoraJaiColors[i];
                bool isActive = MoraJaiHouseManager.ActivatedColorToday == c;
                var r = new Rect(cx + col * (colW + colGap), cy + row * 32f, colW, 28f);
                if (GUI.Button(r, c.ToString(), isActive ? _btnActiveStyle : _btnStyle))
                {
                    MoraJaiHouseManager.DebugForceActivateColor(c);
                    _statusNote = $"Triggered Mora-Jai {c} reward.";
                }
            }
            cy += 72f;

            // 3. Set / Reset all 4 Black Flames
            int flameCount = CountBlackFlames();
            GUI.Label(new Rect(cx, cy, cw, 20f), $"3. Orindian Black Flames ({flameCount}/4)", _sectionStyle);
            cy += 22f;
            string setFlamesLabel = flameCount >= 4
                ? "Set All 4 (Re-Sync Tint)"
                : "Set All 4 Black Flames";
            if (GUI.Button(new Rect(cx, cy, halfW, 30f), setFlamesLabel, flameCount >= 4 ? _btnActiveStyle : _btnStyle))
            {
                BlackFlamesController.DebugForceEnableAllBlackFlames();
                _statusNote = "All 4 Black Flames enabled & Orindian Castle unlocked.";
            }
            if (GUI.Button(new Rect(cx + halfW + colGap, cy, halfW, 30f), "Reset All 4 Black Flames", _btnStyle))
            {
                BlackFlamesController.DebugResetAllBlackFlames();
                _statusNote = "All 4 Black Flames reset (0/4) & braziers cleared for re-testing.";
            }
            cy += 40f;

            // 4. Teleport
            GUI.Label(new Rect(cx, cy, cw, 20f), "4. Safe Teleport (Loads Terrain & Colliders)", _sectionStyle);
            cy += 22f;
            float tpW = (cw - colGap * 3f) / 4f;
            if (GUI.Button(new Rect(cx, cy, tpW, 30f), "Entrance", _btnStyle))
            {
                CloseMenu();
                OrindaMinecartPass.DebugWarpToEntranceHall();
                endY = cy + 40f;
                return true;
            }
            if (GUI.Button(new Rect(cx + tpW + colGap, cy, tpW, 30f), "Sanctum", _btnStyle))
            {
                CloseMenu();
                OrindaMinecartPass.DebugWarpToInnerSanctum();
                endY = cy + 40f;
                return true;
            }
            if (GUI.Button(new Rect(cx + (tpW + colGap) * 2f, cy, tpW, 30f), "Room 46", _btnStyle))
            {
                CloseMenu();
                OrindaMinecartPass.DebugWarpToRoom46();
                endY = cy + 40f;
                return true;
            }
            if (GUI.Button(new Rect(cx + (tpW + colGap) * 3f, cy, tpW, 30f), "Castle Gate", _btnStyle))
            {
                CloseMenu();
                OrindianCastleGrid.DebugWarpToCastleGate();
                endY = cy + 40f;
                return true;
            }
            cy += 40f;

            // 5. Resources (Steps/Gems/Dice/Keys -> 99, Gold -> 999)
            GUI.Label(new Rect(cx, cy, cw, 20f), "5. Resources", _sectionStyle);
            cy += 22f;
            if (GUI.Button(new Rect(cx, cy, cw, 32f), "Set Steps/Gems/Dice/Keys to 99 & Gold to 999", _btnStyle))
            {
                SetAllResourcesTo99();
            }
            cy += 42f;

            // 5b. Letter / inventory item inspector
            if (DrawInspectorSection(cx, ref cy, cw))
            {
                endY = cy;
                return true;
            }

            endY = cy;
            return false;
        }

        private bool DrawDebugColumn2(float cx, float cy, float cw, out float endY)
        {
            const float colGap = 6f;
            float halfW = (cw - colGap) * 0.5f;

            // 6. East Garden Conservatory Pergola (Option C)
            bool eastUnlocked = World.EastGardenPergolaController.IsUnlocked;
            GUI.Label(new Rect(cx, cy, cw, 20f), $"6. East Garden Pergola ({(eastUnlocked ? "UNLOCKED" : "LOCKED")})", _sectionStyle);
            cy += 22f;
            if (GUI.Button(new Rect(cx, cy, halfW, 30f), "TP: East Pergola", _btnStyle))
            {
                CloseMenu();
                World.EastGardenPergolaController.DebugWarpToPergolaApproach();
                endY = cy + 34f;
                return true;
            }
            string toggleLabel = eastUnlocked ? "Set LOCKED (Thorns)" : "Set UNLOCKED (Blooms)";
            if (GUI.Button(new Rect(cx + halfW + colGap, cy, halfW, 30f), toggleLabel, eastUnlocked ? _btnActiveStyle : _btnStyle))
            {
                World.EastGardenPergolaController.SetUnlockedState(!eastUnlocked, persistSave: true);
                _statusNote = $"East Pergola set to {(!eastUnlocked ? "UNLOCKED (Blooms)" : "LOCKED (Thorns)")}.";
            }
            cy += 34f;
            if (GUI.Button(new Rect(cx, cy, halfW, 28f), "TP: East Hedge Maze", _btnStyle))
            {
                CloseMenu();
                World.EastGardenHedgeMazeController.DebugWarpToSouthLawn();
                endY = cy + 32f;
                return true;
            }
            if (GUI.Button(new Rect(cx + halfW + colGap, cy, halfW, 28f), "TP: Maze Statue (ST)", _btnStyle))
            {
                CloseMenu();
                World.EastGardenHedgeMazeController.DebugWarpToStatue();
                endY = cy + 32f;
                return true;
            }
            cy += 32f;
            bool graftUnlocked = World.GardenersGraftController.IsUnlocked;
            if (GUI.Button(new Rect(cx, cy, halfW, 28f), graftUnlocked ? "Replay Graft Cutscene" : "Unlock Gardener's Graft", graftUnlocked ? _btnActiveStyle : _btnStyle))
            {
                CloseMenu();
                World.EastGardenHedgeMazeController.DebugWarpToStatue();
                World.GardenersGraftController.DebugSetUnlocked(true, playCutscene: true);
                endY = cy + 32f;
                return true;
            }
            if (GUI.Button(new Rect(cx + halfW + colGap, cy, halfW, 28f), graftUnlocked ? "Reset Graft Unlock" : "Grant Graft (Instant)", _btnStyle))
            {
                World.GardenersGraftController.DebugSetUnlocked(!graftUnlocked, playCutscene: false);
                _statusNote = !graftUnlocked ? "The Gardener's Graft unlocked (instant)." : "The Gardener's Graft reset to locked.";
            }
            cy += 32f;
            bool maryDone = ExpansionSaveState.Current.EastGardenMaryPathCompleted;
            if (GUI.Button(new Rect(cx, cy, halfW, 28f), maryDone ? "Replay Swan Cutscene" : "Play Swan Cutscene", maryDone ? _btnActiveStyle : _btnStyle))
            {
                CloseMenu();
                World.EastGardenMaryRewardController.DebugWarpAndPlayCutscene();
                endY = cy + 32f;
                return true;
            }
            if (GUI.Button(new Rect(cx + halfW + colGap, cy, halfW, 28f), maryDone ? "Reset Mary Reward" : "Open Mary's Letter", _btnStyle))
            {
                if (maryDone)
                {
                    World.EastGardenMaryRewardController.DebugResetState();
                    _statusNote = "East Garden Mary Path reward reset.";
                }
                else
                {
                    CloseMenu();
                    World.EastGardenMaryRewardController.DebugOpenLetter();
                    endY = cy + 32f;
                    return true;
                }
            }
            cy += 32f;
            bool blueMarigoldUnlocked = World.BlueMarigoldController.IsUnlocked;
            if (GUI.Button(new Rect(cx, cy, halfW, 28f), "TP: Blue Tent 2 (Marigold)", _btnStyle))
            {
                CloseMenu();
                World.BlueMarigoldController.DebugWarpToBlueTent2(forceVisible: true);
                endY = cy + 32f;
                return true;
            }
            if (GUI.Button(new Rect(cx + halfW + colGap, cy, halfW, 28f), blueMarigoldUnlocked ? "Reset Blue Marigold" : "Unlock Blue Marigold", blueMarigoldUnlocked ? _btnActiveStyle : _btnStyle))
            {
                if (blueMarigoldUnlocked)
                {
                    World.BlueMarigoldController.DebugSetUnlocked(false, playCutscene: false);
                    _statusNote = "The Blue Marigold reset to locked.";
                }
                else
                {
                    CloseMenu();
                    World.BlueMarigoldController.DebugWarpToBlueTent2(forceVisible: true);
                    World.BlueMarigoldController.DebugSetUnlocked(true, playCutscene: true);
                    endY = cy + 32f;
                    return true;
                }
            }
            cy += 32f;
            bool rosewaryOpen = ExpansionSaveState.Current.EastGardenRosewaryCompleted;
            bool crestForged = ExpansionSaveState.Current.MountHollyCrestForged;
            bool hewamBlest = VerraSacredChapel.IsBlessingOfTheHewamActive;
            if (GUI.Button(new Rect(cx, cy, halfW, 28f), rosewaryOpen ? "Replay Statue Cavity" : "Open Rosewary Cavity", rosewaryOpen ? _btnActiveStyle : _btnStyle))
            {
                CloseMenu();
                World.EastGardenHedgeMazeController.DebugWarpToStatue();
                World.EastGardenRosewaryRewardController.DebugTriggerStatueReveal();
                endY = cy + 32f;
                return true;
            }
            if (GUI.Button(new Rect(cx + halfW + colGap, cy, halfW, 28f), "Grant Furnace Key", World.EastGardenRosewaryRewardController.HasFurnaceKeyToday ? _btnActiveStyle : _btnStyle))
            {
                World.EastGardenRosewaryRewardController.DebugGrantFurnaceKey();
                _statusNote = "Furnace Key granted to Inventory.";
            }
            cy += 32f;
            if (GUI.Button(new Rect(cx, cy, halfW, 28f), hewamBlest ? "Hewam Blest: ON" : "Toggle Hewam Blest", hewamBlest ? _btnActiveStyle : _btnStyle))
            {
                VerraSacredChapel.DebugSetHewamBlessing(!hewamBlest);
                _statusNote = !hewamBlest ? "Blessing of the Hewam active." : "Blessing of the Hewam cleared.";
            }
            if (GUI.Button(new Rect(cx + halfW + colGap, cy, halfW, 28f), World.FurnaceBaronCrestController.DebugForce40Rooms ? "40+ Rooms Sim: ON" : "Sim 40+ Rooms", World.FurnaceBaronCrestController.DebugForce40Rooms ? _btnActiveStyle : _btnStyle))
            {
                World.FurnaceBaronCrestController.DebugForce40Rooms = !World.FurnaceBaronCrestController.DebugForce40Rooms;
                _statusNote = $"Furnace Among Hewam (40+ rooms) sim = {World.FurnaceBaronCrestController.DebugForce40Rooms}.";
            }
            cy += 32f;
            if (GUI.Button(new Rect(cx, cy, halfW, 28f), "Furnace: Open Panel", _btnStyle))
            {
                CloseMenu();
                World.FurnaceBaronCrestController.DebugOpenPanelInCurrentFurnace();
                endY = cy + 32f;
                return true;
            }
            if (GUI.Button(new Rect(cx + halfW + colGap, cy, halfW, 28f), crestForged ? "Reset Baron Crest" : "Furnace: Forge Cutscene", crestForged ? _btnActiveStyle : _btnStyle))
            {
                if (crestForged)
                {
                    World.FurnaceBaronCrestController.DebugResetCrestForged();
                    _statusNote = "Crest of Mount Holly reset.";
                }
                else
                {
                    CloseMenu();
                    World.FurnaceBaronCrestController.DebugTriggerForgeCutscene();
                    endY = cy + 32f;
                    return true;
                }
            }
            cy += 32f;
            if (GUI.Button(new Rect(cx, cy, halfW, 28f), crestForged ? "Crest Forged: ON" : "Grant Baron Crest", crestForged ? _btnActiveStyle : _btnStyle))
            {
                World.FurnaceBaronCrestController.DebugSetCrestForged(!crestForged);
                _statusNote = !crestForged ? "Crest of Mount Holly placed on Entrance Hall table." : "Crest of Mount Holly cleared.";
            }
            bool crestCarried = SigilManager.IsMountHollyCrestEquipped();
            if (GUI.Button(new Rect(cx + halfW + colGap, cy, halfW, 28f), crestCarried ? "Crest Carried: ON" : "Carry Crest Today", crestCarried ? _btnActiveStyle : _btnStyle))
            {
                SigilManager.DebugSetMountHollyCrestCarried(!crestCarried);
                World.TravelMementoDisplay.RefreshMountHollyCrestDisplay();
                _statusNote = !crestCarried ? "Crest of Mount Holly carried today (+1 slot & Commission)." : "Crest of Mount Holly returned to Entrance Hall table.";
            }
            cy += 32f;
            if (GUI.Button(new Rect(cx, cy, cw, 28f), Powers.BaronCrestCommission.IsUsedToday ? "Reset Commission (Used)" : "Commission Ready", Powers.BaronCrestCommission.IsUsedToday ? _btnStyle : _btnActiveStyle))
            {
                Powers.BaronCrestCommission.DebugResetToday();
                _statusNote = "Baron's Commission daily charge reset.";
            }
            cy += 36f;

            endY = cy;
            return false;
        }

        private bool DrawDebugColumn3(float cx, float cy, float cw, out float endY)
        {
            const float colGap = 6f;
            float halfW = (cw - colGap) * 0.5f;
            float qW = (cw - colGap * 3f) / 4f;

            // 7. The Belvedere (2x5 Behind Room 46)
            var belvWeather = World.BelvedereController.CurrentWeather;
            GUI.Label(new Rect(cx, cy, cw, 20f), $"7. The Belvedere Behind Room 46 (Weather: {belvWeather})", _sectionStyle);
            cy += 22f;
            if (GUI.Button(new Rect(cx, cy, qW, 30f), "TP: Belvedere", _btnStyle))
            {
                CloseMenu();
                World.BelvedereController.DebugWarpToBelvedere();
                endY = cy + 34f;
                return true;
            }
            if (GUI.Button(new Rect(cx + (qW + colGap), cy, qW, 30f), "Normal", belvWeather == World.BelvedereWeather.Normal ? _btnActiveStyle : _btnStyle))
            {
                World.BelvedereController.SetWeatherMode(World.BelvedereWeather.Normal);
                _statusNote = "The Belvedere set to Normal (zero snow).";
            }
            if (GUI.Button(new Rect(cx + (qW + colGap) * 2f, cy, qW, 30f), "Snow", belvWeather == World.BelvedereWeather.Snow ? _btnActiveStyle : _btnStyle))
            {
                World.BelvedereController.SetWeatherMode(World.BelvedereWeather.Snow);
                _statusNote = "The Belvedere set to Orange Snow overlay.";
            }
            if (GUI.Button(new Rect(cx + (qW + colGap) * 3f, cy, qW, 30f), "Drought", belvWeather == World.BelvedereWeather.Drought ? _btnActiveStyle : _btnStyle))
            {
                World.BelvedereController.SetWeatherMode(World.BelvedereWeather.Drought);
                _statusNote = "The Belvedere set to Pink Drought.";
            }
            cy += 34f;

            bool rockSmashed = World.BelvedereController.IsEastNorthRockSmashed;
            bool seGateOpen = World.BelvedereController.IsNorthEastGateUnlocked;
            if (GUI.Button(new Rect(cx, cy, qW, 28f), "TP: E Rock", _btnStyle))
            {
                CloseMenu();
                World.BelvedereController.DebugWarpToEastRock();
                endY = cy + 34f;
                return true;
            }
            if (GUI.Button(new Rect(cx + (qW + colGap), cy, qW, 28f), "TP: SE Gate", _btnStyle))
            {
                CloseMenu();
                World.BelvedereController.DebugWarpToNorthSEGate();
                endY = cy + 34f;
                return true;
            }
            if (GUI.Button(new Rect(cx + (qW + colGap) * 2f, cy, qW, 28f), rockSmashed ? "Rock: Open" : "Rock: Intact", rockSmashed ? _btnActiveStyle : _btnStyle))
            {
                World.BelvedereController.SetEastNorthRockSmashed(!rockSmashed, persistSave: true);
                _statusNote = $"East-North Rock set to {(!rockSmashed ? "SMASHED" : "INTACT")}.";
            }
            if (GUI.Button(new Rect(cx + (qW + colGap) * 3f, cy, qW, 28f), seGateOpen ? "Gate: Open" : "Gate: Barred", seGateOpen ? _btnActiveStyle : _btnStyle))
            {
                World.BelvedereController.SetNorthEastGateUnlocked(!seGateOpen, persistSave: true);
                _statusNote = $"Belvedere SE Gate set to {(!seGateOpen ? "OPEN" : "BARRED")}.";
            }
            cy += 34f;

            bool belvPerm = World.PermanentUnlockManager.IsUnlocked(World.BelvedereController.BelvedereUnlockId);
            if (GUI.Button(new Rect(cx, cy, halfW, 28f), belvPerm ? "Replay Belv Unlock" : "Trigger Belv Unlock", belvPerm ? _btnActiveStyle : _btnStyle))
            {
                CloseMenu();
                World.BelvedereController.DebugWarpToRoom46NorthDoor();
                World.BelvedereController.DebugTriggerBelvederePermanentUnlock(replayIfUnlocked: true);
                endY = cy + 36f;
                return true;
            }
            if (GUI.Button(new Rect(cx + halfW + colGap, cy, halfW, 28f), belvPerm ? "Reset Belv Perm" : "TP: R46 North Door", _btnStyle))
            {
                if (belvPerm)
                {
                    World.BelvedereController.DebugResetBelvederePermanentUnlock();
                    _statusNote = "The Belvedere permanent unlock reset.";
                }
                else
                {
                    CloseMenu();
                    World.BelvedereController.DebugWarpToRoom46NorthDoor();
                    endY = cy + 36f;
                    return true;
                }
            }
            cy += 34f;

            // 7b. West Spring Cistern (Drained Outer Room Oasis Prototype)
            bool cisternActive = World.WestSpringCisternController.IsOuterOasisDrained;
            if (GUI.Button(new Rect(cx, cy, halfW, 28f), cisternActive ? "Outer Oasis: DRY" : "Outer Oasis + Drought", cisternActive ? _btnActiveStyle : _btnStyle))
            {
                CloseMenu();
                _statusNote = World.WestSpringCisternController.DebugSetupOuterOasisAndDrought(warpInsideCistern: false);
                endY = cy + 34f;
                return true;
            }
            if (GUI.Button(new Rect(cx + halfW + colGap, cy, halfW, 28f), "TP: Cistern", _btnStyle))
            {
                CloseMenu();
                _statusNote = World.WestSpringCisternController.DebugSetupOuterOasisAndDrought(warpInsideCistern: true);
                endY = cy + 34f;
                return true;
            }
            cy += 36f;

            // 8. Chess (Precipice Puzzle + Entrance Hall Board & 6 Red Trials)
            bool ehBoard = ExpansionSaveState.Current.EntranceHallChessBoardUnlocked;
            bool redBoard = ExpansionSaveState.Current.RedChessBoardUnlocked;
            int defeatedRed = ExpansionSaveState.Current.ShatteredRedChessPieces?.Count ?? 0;
            int rubies = Chess.ExpandedChessManager.CountRubiesPickedUpToday();
            GUI.Label(new Rect(cx, cy, cw, 20f), $"8. Chess (Blue: {(ehBoard ? "ON" : "OFF")}, Red: {(redBoard ? "ON" : "OFF")}, Defeated: {defeatedRed}/6, Rubies: {rubies}/8)", _sectionStyle);
            cy += 22f;
            if (GUI.Button(new Rect(cx, cy, halfW, 28f), "TP: Precipice Chess", _btnStyle))
            {
                CloseMenu();
                OrindaMinecartPass.DebugWarpToPrecipiceChess();
                endY = cy + 34f;
                return true;
            }
            if (GUI.Button(new Rect(cx + halfW + colGap, cy, halfW, 28f), "Reset Precipice Chess", _btnStyle))
            {
                bool ok = Chess.ExpandedChessManager.DebugResetPrecipiceChessPuzzle();
                _statusNote = ok
                    ? "Precipice Chess Puzzle reset to base state (pieces, board, panels & Big Pieces)."
                    : "Precipice Chess Room not found in scene.";
            }
            cy += 34f;
            if (GUI.Button(new Rect(cx, cy, qW, 28f), ehBoard ? "Blue King" : "Unlock Blue", ehBoard ? _btnActiveStyle : _btnStyle))
            {
                if (!ehBoard)
                {
                    Chess.ExpandedChessManager.DebugUnlockEntranceHallChessBoard();
                    _statusNote = "Blue Chess pieces unlocked on the Entrance Hall Chess Board (click any piece directly).";
                }
                else
                {
                    CloseMenu();
                    Chess.ExpandedChessManager.DebugOpenEntranceChessMenu();
                    endY = cy + 36f;
                    return true;
                }
            }
            if (GUI.Button(new Rect(cx + (qW + colGap), cy, qW, 28f), redBoard ? "Red King" : "Unlock Red", redBoard ? _btnActiveStyle : _btnStyle))
            {
                if (!redBoard)
                {
                    Chess.ExpandedChessManager.DebugUnlockRedChessBoard();
                    _statusNote = "Red Chess pieces unlocked on the Entrance Hall Chess Board (click any piece directly).";
                }
                else
                {
                    CloseMenu();
                    Chess.ExpandedChessManager.DebugOpenRedChessMenu();
                    endY = cy + 36f;
                    return true;
                }
            }
            if (GUI.Button(new Rect(cx + (qW + colGap) * 2f, cy, qW, 28f), defeatedRed > 0 ? "Stand Red" : "Fall 2 Red", defeatedRed > 0 ? _btnActiveStyle : _btnStyle))
            {
                Chess.ExpandedChessManager.DebugToggleSampleDefeatedRedPieces();
                _statusNote = $"Defeated Red pieces on Entrance Hall board: {ExpansionSaveState.Current.ShatteredRedChessPieces.Count}/6.";
            }
            if (GUI.Button(new Rect(cx + (qW + colGap) * 3f, cy, qW, 28f), rubies >= 8 ? "Clear Rubies" : "Set 8 Rubies", rubies >= 8 ? _btnActiveStyle : _btnStyle))
            {
                Chess.ExpandedChessManager.DebugToggleAll8RubiesToday();
                _statusNote = $"Today's Crown Rubies now {Chess.ExpandedChessManager.CountRubiesPickedUpToday()}/8.";
            }
            cy += 36f;

            // 9. Village of Reddington
            bool hasLic = ExpansionSaveState.Current.DriversLicenseUnlocked;
            int scratches = World.ReddingtonZoneController.CarScratchesToday;
            GUI.Label(new Rect(cx, cy, cw, 20f), $"9. Reddington (License: {(hasLic ? "YES" : "NO")}, Scratches: {scratches}/2)", _sectionStyle);
            cy += 22f;
            if (GUI.Button(new Rect(cx, cy, qW, 28f), "Glide In", _btnStyle))
            {
                CloseMenu();
                World.ReddingtonZoneController.DebugEnterReddington(byCar: false, forceRain: false);
                endY = cy + 36f;
                return true;
            }
            if (GUI.Button(new Rect(cx + (qW + colGap), cy, qW, 28f), "Drive In", _btnStyle))
            {
                CloseMenu();
                World.ReddingtonZoneController.DebugEnterReddington(byCar: true, forceRain: false);
                endY = cy + 36f;
                return true;
            }
            if (GUI.Button(new Rect(cx + (qW + colGap) * 2f, cy, qW, 28f), "Rainy In", _btnStyle))
            {
                CloseMenu();
                World.ReddingtonZoneController.DebugEnterReddington(byCar: true, forceRain: true);
                endY = cy + 36f;
                return true;
            }
            if (GUI.Button(new Rect(cx + (qW + colGap) * 3f, cy, qW, 28f), "Anne Letter", hasLic ? _btnActiveStyle : _btnStyle))
            {
                World.ReddingtonZoneController.DebugGrantDriversLicenseAndSpawnLetter();
                _statusNote = "Driver's License granted & Anne Babbage letter spawned on Entrance Hall table.";
            }
            cy += 36f;

            // 10. Yellow Mora-Jai Shop Upgrades (7 Shops x 3 Variants)
            int upgradedShopsCount = YellowShopUpgrades.UpgradedShops.Count;
            int totalShopsCount = YellowShopUpgrades.TotalUpgradableShops;
            GUI.Label(new Rect(cx, cy, cw, 20f), $"10. Shop Upgrades ({upgradedShopsCount}/{totalShopsCount} Upgraded)", _sectionStyle);
            cy += 22f;
            if (GUI.Button(new Rect(cx, cy, qW, 28f), "Reset Shops", YellowShopUpgrades.AreAllShopsAtVariant(0) ? _btnActiveStyle : _btnStyle))
            {
                YellowShopUpgrades.ClearShopUpgradesDebug();
                _statusNote = "All 7 shops reset to vanilla (no upgrades).";
                GameBridge.ShowMessage($"[Debug] {_statusNote}", 3.0f);
            }
            if (GUI.Button(new Rect(cx + (qW + colGap), cy, qW, 28f), "All Var 1", YellowShopUpgrades.AreAllShopsAtVariant(1) ? _btnActiveStyle : _btnStyle))
            {
                YellowShopUpgrades.SetAllShopUpgradesDebug(1);
                _statusNote = "All 7 shops upgraded to Variant 1 (Clearance/Breakfast/Apprentice/Independent/Patron's/Squire's/Souvenir).";
                GameBridge.ShowMessage("[Debug] All 7 shops set to Upgrade Variant 1.", 3.0f);
            }
            if (GUI.Button(new Rect(cx + (qW + colGap) * 2f, cy, qW, 28f), "All Var 2", YellowShopUpgrades.AreAllShopsAtVariant(2) ? _btnActiveStyle : _btnStyle))
            {
                YellowShopUpgrades.SetAllShopUpgradesDebug(2);
                _statusNote = "All 7 shops upgraded to Variant 2 (Cornerstore/Herb/Emergency/Scholar's/Duty-Free/Quartermaster's/Botanical).";
                GameBridge.ShowMessage("[Debug] All 7 shops set to Upgrade Variant 2.", 3.0f);
            }
            if (GUI.Button(new Rect(cx + (qW + colGap) * 3f, cy, qW, 28f), "All Var 3", YellowShopUpgrades.AreAllShopsAtVariant(3) ? _btnActiveStyle : _btnStyle))
            {
                YellowShopUpgrades.SetAllShopUpgradesDebug(3);
                _statusNote = "All 7 shops upgraded to Variant 3 (Black-Market/Joya's/Tinker's/Forbidden/Heist/Garrison/Patron's).";
                GameBridge.ShowMessage("[Debug] All 7 shops set to Upgrade Variant 3.", 3.0f);
            }
            cy += 36f;

            // 11. Estate Cat (Mantis) Quest & Permanent Unlock
            bool catUnlocked = World.PermanentUnlockManager.IsUnlocked(World.EstateCatQuestController.EntranceHallCatUnlockId);
            GUI.Label(new Rect(cx, cy, cw, 20f), $"11. Estate Cat / Mantis (Unlocked: {(catUnlocked ? "YES" : "NO")}, Bedroom: {World.EstateCatQuestController.CurrentBedroomPhaseLabel})", _sectionStyle);
            cy += 22f;
            if (GUI.Button(new Rect(cx, cy, qW, 28f), "Arm Bedroom", World.EstateCatQuestController.IsBedroomCatArmedToday ? _btnActiveStyle : _btnStyle))
            {
                CloseMenu();
                World.EstateCatQuestController.DebugArmBedroomCatNow();
                endY = cy + 36f;
                return true;
            }
            if (GUI.Button(new Rect(cx + (qW + colGap), cy, qW, 28f), "Drop Letter", _btnStyle))
            {
                CloseMenu();
                World.EstateCatQuestController.DebugDropBedroomLetterNow();
                endY = cy + 36f;
                return true;
            }
            if (GUI.Button(new Rect(cx + (qW + colGap) * 2f, cy, qW, 28f), "MantC CRT", _btnStyle))
            {
                CloseMenu();
                World.EstateCatQuestController.DebugShowMantCTerminalScreen();
                endY = cy + 36f;
                return true;
            }
            if (GUI.Button(new Rect(cx + (qW + colGap) * 3f, cy, qW, 28f), "Toggle Cat", catUnlocked ? _btnActiveStyle : _btnStyle))
            {
                World.EstateCatQuestController.DebugToggleEntranceHallCatUnlock();
                _statusNote = "Toggled Entrance Hall Cat (Mantis) permanent unlock.";
            }
            cy += 36f;

            // 12. Letztes Jahr Press (Entrance Hall NE Coffee Machine)
            bool pressUnlocked = World.LetztesJahrPressController.IsPressUnlocked();
            float pressSpeed = World.LetztesJahrPressController.CurrentTargetSpeed;
            GUI.Label(new Rect(cx, cy, cw, 20f), $"12. Letztes Jahr Press (Unlocked: {(pressUnlocked ? "YES" : "NO")}, Speed: {pressSpeed:F1}x)", _sectionStyle);
            cy += 22f;
            if (GUI.Button(new Rect(cx, cy, halfW, 28f), "Reset Coffee Unlock", _btnStyle))
            {
                World.LetztesJahrPressController.DebugResetUnlock();
                _statusNote = "Letztes Jahr Press reset to locked (1.0x Decaf).";
            }
            if (GUI.Button(new Rect(cx + halfW + colGap, cy, halfW, 28f), pressUnlocked ? "Set Red Eye (2.0x)" : "Trigger Unlock", pressUnlocked ? _btnActiveStyle : _btnStyle))
            {
                if (pressUnlocked)
                {
                    World.LetztesJahrPressController.DebugSetUnlockedAndNotch(true, 5);
                    _statusNote = "Letztes Jahr Press set to Notch VI (2.0x Red Eye).";
                }
                else
                {
                    CloseMenu();
                    World.LetztesJahrPressController.DebugTriggerLiveUnlockSequence();
                    endY = cy + 36f;
                    return true;
                }
            }
            cy += 36f;

            endY = cy;
            return false;
        }

        private void DrawAudioMonitorPanel(bool sideBySide, float aw, float debugX, float debugY, float debugH, float outerMargin)
        {
            var records = World.ExpansionAudioService.DebugRecords;
            float now = Time.unscaledTime;

            int musicCount = 0;
            int sfxCount = 0;
            for (int i = 0; i < records.Count; i++)
            {
                var r = records[i];
                if (World.ExpansionAudioService.ComputeDebugRecordAlpha(r, now) <= 0.005f) continue;
                if (r.Kind == World.AudioDebugKind.Music) musicCount++;
                else sfxCount++;
            }

            const float rowH = 38f;
            float ax = sideBySide ? (Screen.width - aw - outerMargin) : debugX;
            float ay = sideBySide ? debugY : (debugY + debugH + 12f);
            float maxH = Math.Max(160f, Screen.height - ay - outerMargin);
            if (!sideBySide && Screen.height - ay - outerMargin < 160f)
                return;

            float musicBodyH = musicCount > 0 ? musicCount * rowH : 22f;
            float sfxBodyH = sfxCount > 0 ? sfxCount * rowH : 22f;
            float desiredH = 14f + 24f + 18f + 10f + 22f + musicBodyH + 10f + 22f + sfxBodyH + 14f;
            float ah = Math.Min(maxH, desiredH);

            GUI.Box(new Rect(ax, ay, aw, ah), GUIContent.none, _panelStyle);

            float cx = ax + 14f;
            float cw = aw - 28f;
            float cy = ay + 12f;
            float bottomLimit = ay + ah - 12f;

            GUI.Label(new Rect(cx, cy, cw, 24f), "EXPANSION AUDIO MONITOR", _titleStyle);
            cy += 22f;
            GUI.Label(new Rect(cx, cy, cw, 18f), "Expansion-initiated audio · 3s linger after end · 1s fade", _audioSubHeaderStyle);
            cy += 24f;

            // Section 1: Music
            GUI.Label(new Rect(cx, cy, cw, 20f), $"MUSIC ({musicCount})", _audioMusicHeaderStyle);
            cy += 22f;
            if (musicCount == 0)
            {
                GUI.Label(new Rect(cx + 6f, cy, cw - 6f, 20f), "(no active expansion music)", _audioEmptyStyle);
                cy += 22f;
            }
            else
            {
                cy = DrawAudioRecordSection(records, World.AudioDebugKind.Music, now, cx, cy, cw, rowH, bottomLimit);
            }

            cy += 8f;
            if (cy + 22f > bottomLimit) return;

            // Section 2: Sound Effects
            GUI.Label(new Rect(cx, cy, cw, 20f), $"SOUND EFFECTS ({sfxCount})", _audioSfxHeaderStyle);
            cy += 22f;
            if (sfxCount == 0)
            {
                GUI.Label(new Rect(cx + 6f, cy, cw - 6f, 20f), "(no active expansion sound effects)", _audioEmptyStyle);
            }
            else
            {
                DrawAudioRecordSection(records, World.AudioDebugKind.Sfx, now, cx, cy, cw, rowH, bottomLimit);
            }
        }

        private float DrawAudioRecordSection(
            System.Collections.Generic.IReadOnlyList<World.AudioDebugRecord> records,
            World.AudioDebugKind kind,
            float now,
            float cx,
            float cy,
            float cw,
            float rowH,
            float bottomLimit)
        {
            Color prevColor = GUI.color;

            // Pass 1: Actively playing records (newest first)
            for (int i = records.Count - 1; i >= 0; i--)
            {
                var r = records[i];
                if (r.Kind != kind) continue;
                bool isPlaying = r.EndedAt < 0f || now < r.EndedAt;
                if (!isPlaying) continue;
                if (cy + rowH > bottomLimit) break;

                DrawSingleAudioRecordRow(r, now, 1f, isPlaying: true, cx, cy, cw);
                cy += rowH;
            }

            // Pass 2: Lingering & fading records (newest first)
            for (int i = records.Count - 1; i >= 0; i--)
            {
                var r = records[i];
                if (r.Kind != kind) continue;
                bool isPlaying = r.EndedAt < 0f || now < r.EndedAt;
                if (isPlaying) continue;
                float alpha = World.ExpansionAudioService.ComputeDebugRecordAlpha(r, now);
                if (alpha <= 0.005f) continue;
                if (cy + rowH > bottomLimit) break;

                DrawSingleAudioRecordRow(r, now, alpha, isPlaying: false, cx, cy, cw);
                cy += rowH;
            }

            GUI.color = prevColor;
            return cy;
        }

        private void DrawSingleAudioRecordRow(
            World.AudioDebugRecord r,
            float now,
            float alpha,
            bool isPlaying,
            float cx,
            float cy,
            float cw)
        {
            const float statusW = 126f;
            float nameW = cw - statusW - 6f;

            string statusText;
            if (isPlaying)
            {
                if (r.IsLoop && r.TrackedSource != null)
                    statusText = $"[PLAYING v{r.LastVolume:0.00}]";
                else if (!r.IsLoop && r.EndedAt > now)
                    statusText = $"[PLAYING {(r.EndedAt - now):0.0}s]";
                else
                    statusText = "[PLAYING]";
            }
            else
            {
                float sinceEnd = now - r.EndedAt;
                float lingerLeft = World.ExpansionAudioService.DebugRecordLingerSeconds - sinceEnd;
                statusText = lingerLeft > 0f
                    ? $"[ENDED {lingerLeft:0.0}s]"
                    : "[FADING]";
            }

            GUI.color = new Color(1f, 1f, 1f, alpha);
            GUI.Label(new Rect(cx + 4f, cy, nameW, 20f), r.Name ?? "", _audioRowNameStyle);
            GUI.Label(new Rect(cx + cw - statusW, cy, statusW, 20f), statusText, isPlaying ? _audioRowStatusPlayingStyle : _audioRowStatusEndedStyle);
            string metaLine;
            if (!string.IsNullOrEmpty(r.Detail) && !string.IsNullOrEmpty(r.SourceContext))
                metaLine = r.Detail + "  |  " + r.SourceContext;
            else if (!string.IsNullOrEmpty(r.SourceContext))
                metaLine = r.SourceContext;
            else
                metaLine = r.Detail;

            if (!string.IsNullOrEmpty(metaLine))
                GUI.Label(new Rect(cx + 8f, cy + 19f, cw - 12f, 17f), metaLine, _audioRowMetaStyle);
        }

        private void SetAllResourcesTo99()
        {
            string[] counters = { "Steps", "Gold", "Gems", "Bones", "Keys" };
            int[] targets     = { 99,      999,    99,     99,      99     };
            int updated = 0;
            for (int i = 0; i < counters.Length; i++)
            {
                int cur = GameBridge.Count(counters[i]);
                if (cur < 0) continue;
                int delta = targets[i] - cur;
                if (delta != 0)
                    GameBridge.Give(counters[i], delta, sound: false);
                updated++;
            }
            _statusNote = $"Set {updated}/5 resources (Steps, Gems, Dice, Keys -> 99; Gold -> 999).";
            GameBridge.ShowMessage("[Debug] Steps, Gems, Dice & Keys set to 99; Gold set to 999.", 3.0f);
        }

        /// <summary>
        /// Developer testing helper: overwrites Draft Slot 1 (0 gem cost) with any room engine
        /// under `/__SYSTEM/The Room Engines/` while the Draft UI is open.
        /// Callable from debug tooling:
        ///   BluePrinceExpansion.DebugTools.ExpansionDebugMenu.DebugForceDraftRoom("CHAPEL")
        /// </summary>
        public static string DebugForceDraftRoom(string roomName)
        {
            return FennAriesEvidenceFolder.DebugForceDraftRoomInternal(roomName, slot: 1, zeroGemCost: true);
        }

        /// <summary>
        /// Overload allowing explicit Draft Slot selection (1..3).
        /// </summary>
        public static string DebugForceDraftRoom(string roomName, int slot)
        {
            return FennAriesEvidenceFolder.DebugForceDraftRoomInternal(roomName, slot, zeroGemCost: true);
        }

        /// <summary>
        /// Developer debug helper: places Veranda into the Fenn Aries Evidence Folder so it can be
        /// exhibited on the next draft.
        /// </summary>
        public static string DebugImpoundVeranda()
        {
            return FennAriesEvidenceFolder.DebugImpoundRoomInternal("VERANDA");
        }

        public static void DebugWarpToPrecipiceChess()
        {
            OrindaMinecartPass.DebugWarpToPrecipiceChess();
        }

        public static bool DebugResetPrecipiceChessPuzzle()
        {
            return Chess.ExpandedChessManager.DebugResetPrecipiceChessPuzzle();
        }

        private static int CountBlackFlames()
        {
            var arr = ExpansionSaveState.Current.BlackenedFlames;
            if (arr == null) return 0;
            int n = 0;
            for (int i = 0; i < arr.Length; i++)
                if (arr[i]) n++;
            return n;
        }

        private void OpenMenu()
        {
            _open = true;
            RefreshInspectorCatalogCache();
            SyncPlaytestLockFromCoordinator();
            NativeBlueprintUi.SetVanillaMenuLock("ExpansionDebugMenu", true, blockEscape: true, blockTab: true);
            _prevLockMode = Cursor.lockState;
            _prevCursorVisible = Cursor.visible;

            var player = ExpansionSceneCache.GetPlayerObject();
            _pausedFpc = player != null ? player.GetComponent<FirstPersonController>() : null;
            _fpcWasEnabled = _pausedFpc != null && _pausedFpc.enabled;
            if (_pausedFpc != null && _fpcWasEnabled)
                _pausedFpc.enabled = false;

            NativeBlueprintUi.SetCustomCursorLock(false);
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        private void CloseMenu()
        {
            _open = false;
            NativeBlueprintUi.SetVanillaMenuLock("ExpansionDebugMenu", false);
            if (_pausedFpc != null && _fpcWasEnabled)
                _pausedFpc.enabled = true;
            _pausedFpc = null;
            _fpcWasEnabled = false;

            NativeBlueprintUi.SetCustomCursorLock(_prevLockMode == CursorLockMode.Locked);
            Cursor.lockState = _prevLockMode;
            Cursor.visible = _prevCursorVisible;
        }

        private void EnsureStyles()
        {
            if (_panelStyle != null) return;

            _panelBgTex = MakeSolidTex(new Color(0.08f, 0.10f, 0.14f, 0.92f));
            _btnBgTex = MakeSolidTex(new Color(0.18f, 0.22f, 0.30f, 0.96f));
            _btnActiveTex = MakeSolidTex(new Color(0.20f, 0.46f, 0.32f, 0.98f));
            _dividerTex = MakeSolidTex(new Color(0.38f, 0.48f, 0.64f, 0.38f));

            _panelStyle = new GUIStyle(GUI.skin.box);
            _panelStyle.normal.background = _panelBgTex;

            _titleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 15,
                fontStyle = FontStyle.Bold
            };
            _titleStyle.normal.textColor = new Color(0.95f, 0.92f, 0.78f, 1f);

            _sectionStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold
            };
            _sectionStyle.normal.textColor = new Color(0.75f, 0.84f, 0.95f, 1f);

            _btnStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold
            };
            _btnStyle.normal.background = _btnBgTex;
            _btnStyle.normal.textColor = Color.white;
            _btnStyle.hover.background = _btnActiveTex;
            _btnStyle.hover.textColor = Color.white;

            _btnActiveStyle = new GUIStyle(_btnStyle);
            _btnActiveStyle.normal.background = _btnActiveTex;

            _noteStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                wordWrap = true
            };
            _noteStyle.normal.textColor = new Color(0.76f, 0.94f, 0.78f, 1f);

            _footerHintStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.UpperRight
            };
            _footerHintStyle.normal.textColor = new Color(0.75f, 0.84f, 0.95f, 0.90f);

            _audioSubHeaderStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                fontStyle = FontStyle.Normal
            };
            _audioSubHeaderStyle.normal.textColor = new Color(0.68f, 0.74f, 0.84f, 0.92f);

            _audioMusicHeaderStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold
            };
            _audioMusicHeaderStyle.normal.textColor = new Color(0.96f, 0.84f, 0.56f, 1f);

            _audioSfxHeaderStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold
            };
            _audioSfxHeaderStyle.normal.textColor = new Color(0.58f, 0.88f, 0.96f, 1f);

            _audioRowNameStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                clipping = TextClipping.Clip
            };
            _audioRowNameStyle.normal.textColor = new Color(0.96f, 0.97f, 0.99f, 1f);

            _audioRowMetaStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 10,
                fontStyle = FontStyle.Normal,
                clipping = TextClipping.Clip
            };
            _audioRowMetaStyle.normal.textColor = new Color(0.70f, 0.78f, 0.88f, 0.95f);

            _audioRowStatusPlayingStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.UpperRight
            };
            _audioRowStatusPlayingStyle.normal.textColor = new Color(0.52f, 0.95f, 0.66f, 1f);

            _audioRowStatusEndedStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                fontStyle = FontStyle.Normal,
                alignment = TextAnchor.UpperRight
            };
            _audioRowStatusEndedStyle.normal.textColor = new Color(0.95f, 0.78f, 0.54f, 1f);

            _audioEmptyStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                fontStyle = FontStyle.Italic
            };
            _audioEmptyStyle.normal.textColor = new Color(0.55f, 0.60f, 0.68f, 0.85f);
        }

        private static Texture2D MakeSolidTex(Color c) =>
            BluePrinceFramework.Assets.BequestMaterialLibrary.GetSolidTexture(c);

        private static string ResolveTestQueueDir()
        {
            try
            {
                string envDir = Environment.GetEnvironmentVariable("BP_TEST_QUEUE_DIR");
                if (!string.IsNullOrWhiteSpace(envDir))
                    return envDir.Trim();

                string captureRoot = DebugScreenshotCapture.CaptureRootDir;
                if (!string.IsNullOrWhiteSpace(captureRoot))
                {
                    var parent = Directory.GetParent(captureRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    if (parent != null && parent.Exists)
                        return Path.Combine(parent.FullName, ".test_queue");
                }
            }
            catch
            {
            }
            return Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory, "CornersOfTheRealm", ".test_queue");
        }

        private void SyncPlaytestLockFromCoordinator()
        {
            try
            {
                string statePath = Path.Combine(ResolveTestQueueDir(), "state.json");
                if (!File.Exists(statePath))
                {
                    _playtestLockActive = false;
                    return;
                }

                string json;
                using (var fs = new FileStream(statePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var sr = new StreamReader(fs, Encoding.UTF8))
                {
                    json = sr.ReadToEnd();
                }

                if (string.IsNullOrWhiteSpace(json))
                    return;

                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                bool paused = root.TryGetProperty("paused", out var pausedEl) &&
                              pausedEl.ValueKind == JsonValueKind.True;
                int lockPid = root.TryGetProperty("playtest_lock_pid", out var pidEl) &&
                              pidEl.ValueKind == JsonValueKind.Number &&
                              pidEl.TryGetInt32(out int parsedPid)
                    ? parsedPid
                    : -1;

                _playtestLockActive = paused && lockPid == Environment.ProcessId;
            }
            catch
            {
                // Keep last known local toggle state if state.json is mid-write or unavailable.
            }
        }

        /// <summary>
        /// Dynamic debug action dispatch so renamed controllers or new debug actions stay decoupled.
        /// Called by external debug runners for expansion-owned actions and aliases.
        /// Returns a status string (prefix "UNKNOWN:" if action is not handled here, "ERROR:" on bad arg).
        /// </summary>
        public static string ExecuteMcpAction(string action, string arg)
        {
            string key = (action ?? "").Trim().ToLowerInvariant();
            switch (key)
            {
                case "tp_belvedere":
                case "tp_north_garden":
                    World.BelvedereController.DebugWarpToBelvedere();
                    return "Warped to Belvedere.";
                case "tp_east_rock":
                    World.BelvedereController.DebugWarpToEastRock();
                    return "Warped to Belvedere East Rock.";
                case "tp_north_se_gate":
                case "tp_belvedere_se_gate":
                    World.BelvedereController.DebugWarpToNorthSEGate();
                    return "Warped to Belvedere SE Gate.";
                case "tp_east_pergola":
                    World.EastGardenPergolaController.DebugWarpToPergolaApproach();
                    return "Warped to East Garden Pergola.";
                case "reddington_glide":
                    World.ReddingtonZoneController.DebugEnterReddington(byCar: false, forceRain: false);
                    return "Entered Reddington (glider).";
                case "reddington_drive":
                    World.ReddingtonZoneController.DebugEnterReddington(byCar: true, forceRain: false);
                    return "Entered Reddington (car).";
                case "reddington_rain":
                    World.ReddingtonZoneController.DebugEnterReddington(byCar: true, forceRain: true);
                    return "Entered Reddington (rain).";
                case "mora_jai":
                {
                    if (string.IsNullOrWhiteSpace(arg) || !Enum.TryParse<MoraJaiColor>(arg.Trim(), true, out var color))
                        return "ERROR: mora_jai requires color (Blue/Red/Purple/Yellow/Green/Pink/Orange/Black).";
                    MoraJaiHouseManager.DebugForceActivateColor(color);
                    return $"Activated Mora-Jai {color}.";
                }
                case "snapshot_visibility":
                    return World.ExteriorVisibilityCoordinator.SnapshotVisibilityState();
                case "void_safety_status":
                    return BluePrinceFramework.Player.VoidSafetyNet.DebugGetStatus();
                case "list_dynamic_actions":
                    return "tp_belvedere (alias tp_north_garden), tp_east_rock, tp_north_se_gate, tp_east_pergola, " +
                           "reddington_glide, reddington_drive, reddington_rain, mora_jai, snapshot_visibility, void_safety_status";
                default:
                    return $"UNKNOWN:{key}";
            }
        }

        private void TogglePlaytestLock()
        {
            bool enable = !_playtestLockActive;
            try
            {
                string commandsDir = Path.Combine(ResolveTestQueueDir(), "commands");
                Directory.CreateDirectory(commandsDir);

                int pid = Environment.ProcessId;
                string cmdId = $"cmd_playtest_{DateTime.UtcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N").Substring(0, 6)}";
                double nowUnix = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;

                string payload;
                if (enable)
                {
                    payload = JsonSerializer.Serialize(new
                    {
                        cmd_id = cmdId,
                        action = "pause",
                        until_game_exit = true,
                        game_pid = pid,
                        no_response = true,
                        reason = "In-game Playtest Lock",
                        created_at = nowUnix
                    });
                }
                else
                {
                    payload = JsonSerializer.Serialize(new
                    {
                        cmd_id = cmdId,
                        action = "resume",
                        no_response = true,
                        reason = "In-game Playtest Lock disabled",
                        created_at = nowUnix
                    });
                }

                string finalPath = Path.Combine(commandsDir, cmdId + ".json");
                string tmpPath = Path.Combine(commandsDir, "." + cmdId + ".tmp");
                File.WriteAllText(tmpPath, payload, new UTF8Encoding(false));
                File.Move(tmpPath, finalPath);

                _playtestLockActive = enable;
                MelonLogger.Msg(enable
                    ? $"[ExpansionDebugMenu] Playtest Lock enabled (watching PID {pid}; auto-resumes on game exit)."
                    : "[ExpansionDebugMenu] Playtest Lock disabled (coordinator resumed).");
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"[ExpansionDebugMenu] Failed to write Playtest Lock command: {ex.Message}");
            }
        }
    }
}
