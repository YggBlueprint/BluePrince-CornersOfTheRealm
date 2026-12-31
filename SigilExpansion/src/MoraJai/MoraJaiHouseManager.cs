using System;
using System.Collections.Generic;
using BluePrinceRooms;
using HarmonyLib;
using Il2Cpp;
using UnityEngine;

namespace BluePrinceExpansion
{
    /// <summary>
    /// Mora-Jai Realm Sigil Power — Mora-Jai Charm & 4-Corner House Symmetry Detector (Priority 55).
    /// Scans __SYSTEM/Room Spawn Pools/ using 10m tile spacing relative to Entrance Hall (C1) to
    /// identify the 4 Manor corner rooms (A1, E1, A9, E9), resolves each room's MoraJaiColor via
    /// RoomDraftHelper category lists + SigilManager.IsPinkRoom, exposes live corner state, and
    /// triggers the matched Mora-Jai Puzzle House color when activated.
    /// </summary>
    public sealed class MoraJaiHouseManager : IExpansionModule, ISigilPower
    {
        public string Name => "Mora-Jai House Manager";
        public int Priority => 55;

        public RealmId Realm => RealmId.MoraJai;
        public string ShortSummary =>
            "Displays four quiet corner glyphs attuned to the estate. Activate when all four resonate in harmony.";
        public bool HasDirectActivation => true;
        public string ActivationButtonLabel =>
            MatchedCornerColor != MoraJaiColor.None
                ? $"Activate Mora-Jai Charm ({MatchedCornerColor})"
                : "Activate Mora-Jai Charm";

        /// <summary>Live colors of the 4 Manor corners ordered [A1, E1, A9, E9].</summary>
        public static MoraJaiColor[] CurrentCornerColors { get; } = new MoraJaiColor[4];

        /// <summary>Bitmasks of all valid MoraJaiColor values for the 4 Manor corners ordered [A1, E1, A9, E9].</summary>
        public static int[] CurrentCornerColorMasks { get; } = new int[4];

        /// <summary>Live room names at the 4 Manor corners ordered [A1, E1, A9, E9].</summary>
        public static string[] CurrentCornerRooms { get; } = { "", "", "", "" };

        /// <summary>Live room Transforms at the 4 Manor corners ordered [A1, E1, A9, E9].</summary>
        public static Transform[] CurrentCornerTransforms { get; } = new Transform[4];

        /// <summary>Shared non-None color if all 4 corners harmonize, otherwise MoraJaiColor.None.</summary>
        public static MoraJaiColor MatchedCornerColor { get; private set; } = MoraJaiColor.None;

        /// <summary>Color already triggered by the Mora-Jai Charm today (or None).</summary>
        public static MoraJaiColor ActivatedColorToday { get; private set; } = MoraJaiColor.None;

        internal static void CaptureQuickSave(QuickSave.WeatherMoraJaiQuickSaveData dst)
        {
            if (dst == null) return;
            dst.MoraJaiActivatedColor = (int)ActivatedColorToday;
            dst.MoraJaiManualCornerColors = new int[4];
            dst.MoraJaiManualCornerRoomNames = new string[4];
            for (int i = 0; i < 4; i++)
            {
                dst.MoraJaiManualCornerColors[i] = (int)_manualCornerColors[i];
                dst.MoraJaiManualCornerRoomNames[i] = _manualCornerRoomNames[i] ?? "";
            }
        }

        internal static void RestoreQuickSave(QuickSave.WeatherMoraJaiQuickSaveData src)
        {
            if (src == null) return;
            ActivatedColorToday = (MoraJaiColor)src.MoraJaiActivatedColor;
            for (int i = 0; i < 4; i++)
            {
                _manualCornerColors[i] = (src.MoraJaiManualCornerColors != null && i < src.MoraJaiManualCornerColors.Length)
                    ? (MoraJaiColor)src.MoraJaiManualCornerColors[i]
                    : MoraJaiColor.None;
                _manualCornerRoomNames[i] = (src.MoraJaiManualCornerRoomNames != null && i < src.MoraJaiManualCornerRoomNames.Length)
                    ? (src.MoraJaiManualCornerRoomNames[i] ?? "")
                    : "";
            }
            if (_instance != null)
            {
                _instance._roomColorMaskCache.Clear();
                _instance._categoryCacheBuilt = false;
                _instance._lastPoolChildCount = -1;
                _instance._lastInstantiatedCount = -1;
                _instance._nextScanTime = 0f;
            }
        }

        private static readonly MoraJaiColor[] ColorCycleOrder =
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

        private static readonly MoraJaiColor[] DefaultColorPrecedence =
        {
            MoraJaiColor.Pink,
            MoraJaiColor.Black,
            MoraJaiColor.Red,
            MoraJaiColor.Purple,
            MoraJaiColor.Yellow,
            MoraJaiColor.Green,
            MoraJaiColor.Orange,
            MoraJaiColor.Blue
        };

        private const int AllColorsMask =
            (1 << (int)MoraJaiColor.Blue) |
            (1 << (int)MoraJaiColor.Red) |
            (1 << (int)MoraJaiColor.Purple) |
            (1 << (int)MoraJaiColor.Yellow) |
            (1 << (int)MoraJaiColor.Green) |
            (1 << (int)MoraJaiColor.Pink) |
            (1 << (int)MoraJaiColor.Orange) |
            (1 << (int)MoraJaiColor.Black);

        private static MoraJaiHouseManager _instance;

        // Per-corner player-selected colors for multi-colored rooms (persisted across scans while same room occupies corner)
        private static readonly MoraJaiColor[] _manualCornerColors = new MoraJaiColor[4];
        private static readonly string[] _manualCornerRoomNames = { "", "", "", "" };

        private static readonly Vector3 OuterRoomPos = new Vector3(-33.7815f, -1.328f, 10.1183f);
        public const float OutcomeMessageDuration = 10.0f;
        private static string _pendingOutcomeMessage;

        private readonly Dictionary<string, int> _roomColorMaskCache =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        // Shared 4-corner buffer pushed to SigilUiController in Blueprint order [A9, E9, A1, E1]
        private static readonly MoraJaiColor[] _uiCornerBuffer = new MoraJaiColor[4];

        // Reusable scratch buffers so ScanCornersNow allocates zero arrays per tick
        private readonly string[] _scratchNames = new string[4];
        private readonly MoraJaiColor[] _scratchColors = new MoraJaiColor[4];
        private readonly int[] _scratchMasks = new int[4];
        private readonly Transform[] _scratchTransforms = new Transform[4];

        private bool _categoryCacheBuilt;
        private bool _debugPauseScan;
        private float _nextScanTime;
        private int _lastPoolChildCount = -1;
        private int _lastInstantiatedCount = -1;
        private bool _lastVerraEquipped;
        private float _nextForcedRescanAt;

        public void Initialize(HarmonyLib.Harmony harmony)
        {
            _instance = this;
            ResetCornerState();
            ExpansionRegistry.DraftedRoomChanged += _ => _lastInstantiatedCount = -1;
#if DEBUG
            DebugTools.DebugInspectorRegistry.Register(
                DebugTools.DebugInspectCategory.Misc,
                DebugTools.DebugViewerKind.BlueprintModal,
                "[Messages] Mora-Jai House Outcomes",
                () =>
                {
                    var colors = new[]
                    {
                        MoraJaiColor.Blue, MoraJaiColor.Red, MoraJaiColor.Purple, MoraJaiColor.Yellow,
                        MoraJaiColor.Green, MoraJaiColor.Pink, MoraJaiColor.Orange, MoraJaiColor.Black
                    };
                    var sb = new System.Text.StringBuilder(256);
                    for (int i = 0; i < colors.Length; i++)
                    {
                        string msg = GetOutcomeMessage(colors[i]);
                        if (!string.IsNullOrEmpty(msg))
                        {
                            if (sb.Length > 0) sb.Append('\n');
                            sb.Append(colors[i]).Append(": ").Append(msg);
                        }
                    }
                    return DebugTools.DebugInspectorRegistry.ShowCardOverlay(
                        artResourceName: null,
                        eyebrow: "MORA-JAI HOUSE",
                        title: "Corner Outcome Messages",
                        line1: "BOTTOM-OF-SCREEN POETIC TEXT",
                        line2: "",
                        body: sb.ToString());
                },
                dedupeKey: "Misc::MoraJaiOutcomeMessages",
                order: 150,
                sourceFile: "MoraJaiHouseManager.cs",
                sourceMethod: "GetOutcomeMessage");
#endif
        }

        public void OnNewDay(int dayNumber)
        {
            _instance = this;
            ResetCornerState();
            ActivatedColorToday = MoraJaiColor.None;
            _pendingOutcomeMessage = null;
            _roomColorMaskCache.Clear();
            _categoryCacheBuilt = false;
            _debugPauseScan = false;
            _lastPoolChildCount = -1;
            _lastInstantiatedCount = -1;
            _lastVerraEquipped = false;
            float now = Time.unscaledTime;
            _nextScanTime = now + 0.37f;
            _nextForcedRescanAt = now + 2.5f;
        }

        private static void ResetCornerState()
        {
            for (int i = 0; i < 4; i++)
            {
                CurrentCornerColors[i] = MoraJaiColor.None;
                CurrentCornerColorMasks[i] = 0;
                CurrentCornerRooms[i] = "";
                CurrentCornerTransforms[i] = null;
                _manualCornerColors[i] = MoraJaiColor.None;
                _manualCornerRoomNames[i] = "";
            }
            MatchedCornerColor = MoraJaiColor.None;
            SyncBlueprintCornerOverride();
        }

        public static void RefreshCornersNow()
        {
            if (_instance == null || _instance._debugPauseScan) return;
            if (!_instance._categoryCacheBuilt) _instance.BuildCategoryColorCache();
            _instance.ScanCornersNow();
        }

        /// <summary>Invalidates cached room color masks (e.g. after a Shop Upgrade changes a room's dual color).</summary>
        public static void InvalidateRoomColorCache()
        {
            if (_instance == null) return;
            _instance._roomColorMaskCache.Clear();
            _instance._categoryCacheBuilt = false;
            _instance._lastPoolChildCount = -1;
            _instance._lastInstantiatedCount = -1;
            _instance._nextScanTime = 0f;
            if (GridManager.Instance != null && !_instance._debugPauseScan)
                RefreshCornersNow();
        }

        /// <summary>Maps Blueprint/UI corner index [0=A9, 1=E9, 2=A1, 3=E1] to Manor corner index [0=A1, 1=E1, 2=A9, 3=E9].</summary>
        public static int UiCornerToManorIndex(int uiCornerIdx)
        {
            return uiCornerIdx switch
            {
                0 => 2, // A9 (Top-Left)
                1 => 3, // E9 (Top-Right)
                2 => 0, // A1 (Bottom-Left)
                3 => 1, // E1 (Bottom-Right)
                _ => -1
            };
        }

        public static bool CanCycleUiCorner(int uiCornerIdx)
        {
            int manorIdx = UiCornerToManorIndex(uiCornerIdx);
            if (manorIdx < 0) return false;
            return CountColorBits(CurrentCornerColorMasks[manorIdx]) >= 2;
        }

        public static bool TryCycleUiCornerColor(int uiCornerIdx, out MoraJaiColor newColor)
        {
            newColor = MoraJaiColor.None;
            int manorIdx = UiCornerToManorIndex(uiCornerIdx);
            if (manorIdx < 0) return false;

            int mask = CurrentCornerColorMasks[manorIdx];
            if (CountColorBits(mask) < 2) return false;

            MoraJaiColor cur = CurrentCornerColors[manorIdx];
            int curPos = -1;
            for (int i = 0; i < ColorCycleOrder.Length; i++)
            {
                if (ColorCycleOrder[i] == cur)
                {
                    curPos = i;
                    break;
                }
            }

            MoraJaiColor next = cur;
            for (int step = 1; step <= ColorCycleOrder.Length; step++)
            {
                var candidate = ColorCycleOrder[(curPos + step) % ColorCycleOrder.Length];
                if ((mask & BitOf(candidate)) != 0)
                {
                    next = candidate;
                    break;
                }
            }

            if (next == cur || next == MoraJaiColor.None)
                return false;

            CurrentCornerColors[manorIdx] = next;
            _manualCornerColors[manorIdx] = next;
            _manualCornerRoomNames[manorIdx] = CurrentCornerRooms[manorIdx];
            RecomputeMatchedCornerColor();
            SyncBlueprintCornerOverride();
            newColor = next;
            return true;
        }

        private static void RecomputeMatchedCornerColor()
        {
            MoraJaiColor first = CurrentCornerColors[0];
            if (first != MoraJaiColor.None &&
                CurrentCornerColors[1] == first &&
                CurrentCornerColors[2] == first &&
                CurrentCornerColors[3] == first)
            {
                MatchedCornerColor = first;
            }
            else
            {
                MatchedCornerColor = MoraJaiColor.None;
            }
        }

#if DEBUG
        public static string DebugGetCornerState()
        {
            return $"A9={CurrentCornerRooms[2]}({CurrentCornerColors[2]},m={CurrentCornerColorMasks[2]:X}) " +
                   $"E9={CurrentCornerRooms[3]}({CurrentCornerColors[3]},m={CurrentCornerColorMasks[3]:X}) " +
                   $"A1={CurrentCornerRooms[0]}({CurrentCornerColors[0]},m={CurrentCornerColorMasks[0]:X}) " +
                   $"E1={CurrentCornerRooms[1]}({CurrentCornerColors[1]},m={CurrentCornerColorMasks[1]:X}) " +
                   $"match={MatchedCornerColor} activeToday={ActivatedColorToday}";
        }

        public static string DebugSimulateCorners(string a9, string e9, string a1, string e1)
        {
            if (_instance != null && !_instance._categoryCacheBuilt)
                _instance.BuildCategoryColorCache();

            string[] manorRooms = { a1 ?? "", e1 ?? "", a9 ?? "", e9 ?? "" };
            for (int i = 0; i < 4; i++)
            {
                string clean = CleanRoomName(manorRooms[i]);
                CurrentCornerRooms[i] = clean;
                int mask = _instance != null ? _instance.ResolveRoomColorMask(clean) : 0;
                CurrentCornerColorMasks[i] = mask;
                _manualCornerColors[i] = MoraJaiColor.None;
                _manualCornerRoomNames[i] = clean;
                CurrentCornerColors[i] = DefaultColorForRoom(clean, mask);
            }
            RecomputeMatchedCornerColor();
            SyncBlueprintCornerOverride();
            // Pause automatic pool rescan so simulated debug corners stay visible for live inspection
            if (_instance != null)
            {
                _instance._debugPauseScan = true;
                _instance._nextScanTime = Time.unscaledTime + 120f;
                _instance._nextForcedRescanAt = Time.unscaledTime + 120f;
            }
            return DebugGetCornerState();
        }

        public static void DebugResumeLiveCornerScan()
        {
            if (_instance == null) return;
            _instance._debugPauseScan = false;
            _instance._nextScanTime = 0f;
            _instance._nextForcedRescanAt = 0f;
            _instance.ScanCornersNow();
        }
#endif

        private static void SyncBlueprintCornerOverride()
        {
            // SigilUiController expects [0]=A9 (NW), [1]=E9 (NE), [2]=A1 (SW), [3]=E1 (SE)
            _uiCornerBuffer[0] = CurrentCornerColors[2];
            _uiCornerBuffer[1] = CurrentCornerColors[3];
            _uiCornerBuffer[2] = CurrentCornerColors[0];
            _uiCornerBuffer[3] = CurrentCornerColors[1];
            SigilUiController.MoraJaiCornerOverride = _uiCornerBuffer;
        }

        public string GetStatusLine()
        {
            if (!SigilManager.IsEquipped(RealmId.MoraJai))
                return "Unequipped";

            int rules = ExpansionSaveState.Current.MoraJaiDiscoveredRules != null
                ? ExpansionSaveState.Current.MoraJaiDiscoveredRules.Count
                : 0;

            string glyph =
                $"[{CornerGlyph(0)} {CornerGlyph(1)} / {CornerGlyph(2)} {CornerGlyph(3)}]";

            if (ActivatedColorToday != MoraJaiColor.None)
                return $"{glyph} • Resonated ({ActivatedColorToday}) • {rules}/8 discovered";
            if (MatchedCornerColor != MoraJaiColor.None)
                return $"{glyph} • Harmonic ({MatchedCornerColor}) — Ready!";
            return $"{glyph} • {rules}/8 discovered";
        }

        private static string CornerGlyph(int idx)
        {
            var c = CurrentCornerColors[idx];
            return c == MoraJaiColor.None ? "·" : c.ToString().Substring(0, 1);
        }

        public bool CanActivateNow(out string reasonIfNot)
        {
            if (!SigilManager.IsEquipped(RealmId.MoraJai))
            {
                reasonIfNot = "Equip the Mora-Jai Sigil first.";
                return false;
            }
            if (MatchedCornerColor == MoraJaiColor.None)
            {
                reasonIfNot = "The Charm remains still — its four corner glyphs are not in harmony.";
                return false;
            }
            if (ActivatedColorToday == MatchedCornerColor)
            {
                reasonIfNot = $"Mora-Jai Charm has already awakened {MatchedCornerColor} symmetry today.";
                return false;
            }
            reasonIfNot = "";
            return true;
        }

        public void Activate()
        {
            if (!_debugPauseScan)
                ScanCornersNow();

            if (!CanActivateNow(out _))
                return;

            MoraJaiColor color = MatchedCornerColor;
            TriggerColorOutcome(color);
        }

        /// <summary>Native bottom-of-screen poetic text for each Mora-Jai House reward (null if not yet authored).</summary>
        public static string GetOutcomeMessage(MoraJaiColor color)
        {
            return color switch
            {
                MoraJaiColor.Blue => "Something blue has been hidden in each corner",
                MoraJaiColor.Red => "Something red has been added to the draft pool",
                MoraJaiColor.Purple => "Something furry has appeared in the Bedroom",
                MoraJaiColor.Yellow => "Something golden has been stocked in each shop",
                MoraJaiColor.Green => "Something thorny has blossomed in the driveway",
                MoraJaiColor.Pink => "Something scorching has dried up water outside the manor",
                MoraJaiColor.Orange => "Something orange has tunneled towards the north",
                MoraJaiColor.Black => "Something dreadful has haunted ancient ruins",
                _ => null
            };
        }

        private static void QueueOutcomeMessage(string message)
        {
            if (string.IsNullOrEmpty(message)) return;

            if (NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen() ||
                NativeBlueprintUi.IsMoraJaiOpeningActive ||
                NativeBlueprintUi.HasActiveModal)
                _pendingOutcomeMessage = message;
            else
                GameBridge.ShowMessage(message, OutcomeMessageDuration);
        }

#if DEBUG
        /// <summary>Debug helper: force-triggers any of the 8 Mora-Jai House puzzle outcomes regardless of corner rooms.</summary>
        public static void DebugForceActivateColor(MoraJaiColor color)
        {
            if (color == MoraJaiColor.None) return;
            TriggerColorOutcome(color);
            if (string.IsNullOrEmpty(GetOutcomeMessage(color)))
                GameBridge.ShowMessage($"[Debug] Mora-Jai House triggered: {color}.", 3.5f);
        }
#endif

        private static void TriggerColorOutcome(MoraJaiColor color)
        {
            ActivatedColorToday = color;

            // Persist discovered rule color
            var rules = ExpansionSaveState.Current.MoraJaiDiscoveredRules;
            if (rules != null)
            {
                string key = color.ToString();
                bool exists = false;
                for (int i = 0; i < rules.Count; i++)
                {
                    if (string.Equals(rules[i], key, StringComparison.OrdinalIgnoreCase))
                    {
                        exists = true;
                        break;
                    }
                }
                if (!exists)
                {
                    rules.Add(key);
                    ExpansionSaveState.Save();
                }
            }

            // Invoke any registered IMoraJaiColorHandler
            try
            {
                var handler = ExpansionRegistry.GetMoraJaiHandler(color);
                handler?.OnFourCornersActivated();
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[MoraJaiHouseManager] Handler for {color} failed: {ex}");
            }

            // Broadcast cross-module event (WeatherAndGroundsController, YellowShopUpgrades, ExpandedChess, BlackFlames)
            try
            {
                ExpansionRegistry.RaiseMoraJaiHouseTriggered(color);
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Error($"[MoraJaiHouseManager] MoraJaiHouseTriggered({color}) subscriber error: {ex}");
            }

            QueueOutcomeMessage(GetOutcomeMessage(color));

            ExpansionCore.DebugInfo($"[MoraJaiHouseManager] Triggered Mora-Jai House color: {color} (A1={CurrentCornerRooms[0]}, E1={CurrentCornerRooms[1]}, A9={CurrentCornerRooms[2]}, E9={CurrentCornerRooms[3]}).");
        }

        public void OnUpdate()
        {
            try
            {
                var gm = GridManager.Instance;
                if (gm == null) return;

                if (!string.IsNullOrEmpty(_pendingOutcomeMessage) &&
                    !NativeBlueprintUi.IsBlueprintMenuVisibleOnScreen() &&
                    !NativeBlueprintUi.IsMoraJaiOpeningActive &&
                    !NativeBlueprintUi.HasActiveModal)
                {
                    string pending = _pendingOutcomeMessage;
                    _pendingOutcomeMessage = null;
                    GameBridge.ShowMessage(pending, OutcomeMessageDuration);
                }

                float now = Time.unscaledTime;
                if (now < _nextScanTime) return;
                _nextScanTime = now + 0.65f;

                if (!_categoryCacheBuilt) BuildCategoryColorCache();

                var pool = ExpansionSceneCache.GetRoomSpawnPools();
                int poolCount = pool != null ? pool.transform.childCount : -1;
                int instCount = gm.InstantiatedRoomList != null ? gm.InstantiatedRoomList.Count : -1;
                bool verraEq = SigilManager.IsEquipped(RealmId.Verra);

                bool changed = poolCount != _lastPoolChildCount ||
                               instCount != _lastInstantiatedCount ||
                               verraEq != _lastVerraEquipped ||
                               now >= _nextForcedRescanAt;
                if (!changed) return;

                _lastPoolChildCount = poolCount;
                _lastInstantiatedCount = instCount;
                _lastVerraEquipped = verraEq;
                _nextForcedRescanAt = now + 3.0f;
                ScanCornersNow();
            }
            catch (Exception ex)
            {
                ExpansionCore.Log.Warning($"[MoraJaiHouseManager] OnUpdate error: {ex.Message}");
            }
        }


        public void ScanCornersNow()
        {
            var pool = ExpansionSceneCache.GetRoomSpawnPools();
            if (pool == null) return;

            // Anchor 10m tile grid to Entrance Hall (C1 = col 2, rank 0); fallback (15, 15) matching QuickSave/ManorEnums.cs
            float originX = 15f;
            float originZ = 15f;
            var entrance = ExpansionSceneCache.GetEntranceHall();
            if (entrance != null)
            {
                originX = entrance.transform.position.x - 20f;
                originZ = entrance.transform.position.z;
            }

            for (int i = 0; i < 4; i++)
            {
                _scratchNames[i] = "";
                _scratchColors[i] = MoraJaiColor.None;
                _scratchMasks[i] = 0;
                _scratchTransforms[i] = null;
            }
            string[] foundNames = _scratchNames;
            MoraJaiColor[] foundColors = _scratchColors;
            int[] foundMasks = _scratchMasks;
            Transform[] foundTransforms = _scratchTransforms;

            for (int i = 0; i < pool.transform.childCount; i++)
            {
                var ch = pool.transform.GetChild(i);
                if (ch == null || !ch.gameObject.activeInHierarchy) continue;

                Vector3 pos = ch.position;
                if (pos.y < -50f) continue; // Ignore parked/recycled rooms at (-1000, -1000, -1000)
                if (Vector3.Distance(pos, OuterRoomPos) < 2.5f) continue; // Ignore Outer Room

                float gx = (pos.x - originX) / 10f;
                float gz = (pos.z - originZ) / 10f;
                int col = Mathf.RoundToInt(gx);
                int rank = Mathf.RoundToInt(gz);

                if (Mathf.Abs(gx - col) > 0.35f || Mathf.Abs(gz - rank) > 0.35f) continue;

                int cornerIdx = -1;
                if (col == 0 && rank == 0) cornerIdx = 0;      // A1
                else if (col == 4 && rank == 0) cornerIdx = 1; // E1
                else if (col == 0 && rank == 8) cornerIdx = 2; // A9
                else if (col == 4 && rank == 8) cornerIdx = 3; // E9

                if (cornerIdx < 0) continue;

                string cleanName = CleanRoomName(ch.name);
                int mask = ResolveRoomColorMask(cleanName);
                foundNames[cornerIdx] = cleanName;
                foundMasks[cornerIdx] = mask;
                foundTransforms[cornerIdx] = ch;

                if (mask == 0)
                {
                    foundColors[cornerIdx] = MoraJaiColor.None;
                }
                else if (string.Equals(_manualCornerRoomNames[cornerIdx], cleanName, StringComparison.OrdinalIgnoreCase) &&
                         _manualCornerColors[cornerIdx] != MoraJaiColor.None &&
                         (mask & BitOf(_manualCornerColors[cornerIdx])) != 0)
                {
                    foundColors[cornerIdx] = _manualCornerColors[cornerIdx];
                }
                else
                {
                    foundColors[cornerIdx] = DefaultColorForRoom(cleanName, mask);
                }
            }

            for (int i = 0; i < 4; i++)
            {
                if (string.IsNullOrEmpty(foundNames[i]) || foundMasks[i] == 0)
                {
                    _manualCornerColors[i] = MoraJaiColor.None;
                    _manualCornerRoomNames[i] = "";
                }
                else if (!string.Equals(_manualCornerRoomNames[i], foundNames[i], StringComparison.OrdinalIgnoreCase) ||
                         (_manualCornerColors[i] != MoraJaiColor.None && (foundMasks[i] & BitOf(_manualCornerColors[i])) == 0))
                {
                    _manualCornerColors[i] = MoraJaiColor.None;
                    _manualCornerRoomNames[i] = foundNames[i];
                }

                CurrentCornerRooms[i] = foundNames[i];
                CurrentCornerColorMasks[i] = foundMasks[i];
                CurrentCornerColors[i] = foundColors[i];
                CurrentCornerTransforms[i] = foundTransforms[i];
            }

            RecomputeMatchedCornerColor();
            SyncBlueprintCornerOverride();
        }

        /// <summary>
        /// Scans /__SYSTEM/Room Spawn Pools/ directly and populates <paramref name="dest"/> with the live
        /// corner room Transforms ordered [0=A1, 1=E1, 2=A9, 3=E9], regardless of debug scan pause state.
        /// </summary>
        public static void FindLiveCornerRoomTransforms(Transform[] dest)
        {
            if (dest == null || dest.Length < 4) return;
            for (int i = 0; i < 4; i++) dest[i] = null;

            var pool = ExpansionSceneCache.GetRoomSpawnPools();
            if (pool == null) return;

            float originX = 15f;
            float originZ = 15f;
            var entrance = ExpansionSceneCache.GetEntranceHall();
            if (entrance != null)
            {
                originX = entrance.transform.position.x - 20f;
                originZ = entrance.transform.position.z;
            }

            for (int i = 0; i < pool.transform.childCount; i++)
            {
                var ch = pool.transform.GetChild(i);
                if (ch == null || !ch.gameObject.activeInHierarchy) continue;

                Vector3 pos = ch.position;
                if (pos.y < -50f) continue;
                if (Vector3.Distance(pos, OuterRoomPos) < 2.5f) continue;

                float gx = (pos.x - originX) / 10f;
                float gz = (pos.z - originZ) / 10f;
                int col = Mathf.RoundToInt(gx);
                int rank = Mathf.RoundToInt(gz);

                if (Mathf.Abs(gx - col) > 0.35f || Mathf.Abs(gz - rank) > 0.35f) continue;

                int cornerIdx = -1;
                if (col == 0 && rank == 0) cornerIdx = 0;      // A1
                else if (col == 4 && rank == 0) cornerIdx = 1; // E1
                else if (col == 0 && rank == 8) cornerIdx = 2; // A9
                else if (col == 4 && rank == 8) cornerIdx = 3; // E9

                if (cornerIdx >= 0) dest[cornerIdx] = ch;
            }
        }

        private void BuildCategoryColorCache()
        {
            _roomColorMaskCache.Clear();
            var helper = GameBridge.Find<RoomDraftHelper>(h => h != null);
            if (helper == null) return;

            CacheCategory(helper, "Blue", MoraJaiColor.Blue);
            CacheCategory(helper, "Hallway", MoraJaiColor.Orange);
            CacheCategory(helper, "Green", MoraJaiColor.Green);
            CacheCategory(helper, "Shop", MoraJaiColor.Yellow);
            CacheCategory(helper, "Bedroom", MoraJaiColor.Purple);
            CacheCategory(helper, "Red", MoraJaiColor.Red);
            CacheCategory(helper, "Black", MoraJaiColor.Black);

            _categoryCacheBuilt = true;
            ExpansionCore.DebugInfo($"[MoraJaiHouseManager] Cached {_roomColorMaskCache.Count} room color masks from RoomDraftHelper.");
        }

        private void CacheCategory(RoomDraftHelper helper, string tag, MoraJaiColor color)
        {
            var list = GameBridge.CategoryList(helper, tag);
            if (list == null) return;

            int colorBit = BitOf(color);
            for (int i = 0; i < list.Count; i++)
            {
                var entry = list[i];
                if (entry == null) continue;
                var go = entry.TryCast<GameObject>();
                if (go == null) continue;

                var fsm = go.GetComponent<PlayMakerFSM>();
                string typeStr = fsm?.FsmVariables.FindFsmString("TYPE")?.Value;
                int extraMask = !string.IsNullOrWhiteSpace(typeStr) ? ParseColorMaskFromTypeString(typeStr) : 0;
                int combined = colorBit | extraMask;

                string engName = go.name.Trim();
                if (!string.IsNullOrEmpty(engName))
                    OrRoomMask(engName, combined);

                string roomName = fsm?.FsmVariables.FindFsmString("ROOM NAME")?.Value;
                if (!string.IsNullOrWhiteSpace(roomName))
                    OrRoomMask(roomName.Trim(), combined);
            }
        }

        private void OrRoomMask(string key, int bits)
        {
            if (bits == 0 || string.IsNullOrEmpty(key)) return;
            _roomColorMaskCache.TryGetValue(key, out int prev);
            _roomColorMaskCache[key] = prev | bits;
        }

        public int ResolveRoomColorMask(string roomName)
        {
            if (string.IsNullOrWhiteSpace(roomName)) return 0;
            string clean = CleanRoomName(roomName);
            if (string.IsNullOrEmpty(clean)) return 0;

            // 1. Aquarium (and its upgrades) spans every Mora-Jai color
            if (IsAquariumRoom(clean))
                return AllColorsMask;

            // 2. Pink rooms (Oasis, Sacred Chapel while Verra is equipped, or any registered Pink room)
            if (SigilManager.IsPinkRoom(clean))
                return BitOf(MoraJaiColor.Pink);

            // 3. Cached RoomDraftHelper category lists (accumulating ALL color lists the room belongs to)
            if (_roomColorMaskCache.TryGetValue(clean, out int cached) && cached != 0)
                return cached;

            // 4. Fallback: inspect /__SYSTEM/The Room Engines/<UPPER> FSM TYPE string for ALL matching colors
            var engine = GameObject.Find($"/__SYSTEM/The Room Engines/{clean.ToUpperInvariant()}");
            var fsm = engine != null ? engine.GetComponent<PlayMakerFSM>() : null;
            string typeStr = fsm?.FsmVariables.FindFsmString("TYPE")?.Value ?? "";
            if (!string.IsNullOrEmpty(typeStr))
            {
                int parsed = ParseColorMaskFromTypeString(typeStr);
                if (parsed != 0)
                {
                    _roomColorMaskCache[clean] = parsed;
                    return parsed;
                }
            }

            return 0;
        }

        private static bool IsAquariumRoom(string cleanName)
        {
            return !string.IsNullOrEmpty(cleanName) &&
                   cleanName.IndexOf("AQUARIUM", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static MoraJaiColor DefaultColorForRoom(string cleanName, int mask)
        {
            if (mask == 0) return MoraJaiColor.None;
            if (IsAquariumRoom(cleanName) && (mask & BitOf(MoraJaiColor.Blue)) != 0)
                return MoraJaiColor.Blue;

            for (int i = 0; i < DefaultColorPrecedence.Length; i++)
            {
                var c = DefaultColorPrecedence[i];
                if ((mask & BitOf(c)) != 0)
                    return c;
            }
            return MoraJaiColor.None;
        }

        private static int BitOf(MoraJaiColor color)
        {
            return color == MoraJaiColor.None ? 0 : (1 << (int)color);
        }

        private static int CountColorBits(int mask)
        {
            int count = 0;
            int v = mask & AllColorsMask;
            while (v != 0)
            {
                v &= (v - 1);
                count++;
            }
            return count;
        }

        private static int ParseColorMaskFromTypeString(string typeStr)
        {
            int mask = 0;
            if (typeStr.IndexOf("Pink", StringComparison.OrdinalIgnoreCase) >= 0) mask |= BitOf(MoraJaiColor.Pink);
            if (typeStr.IndexOf("Blackprint", StringComparison.OrdinalIgnoreCase) >= 0) mask |= BitOf(MoraJaiColor.Black);
            if (typeStr.IndexOf("Red Room", StringComparison.OrdinalIgnoreCase) >= 0) mask |= BitOf(MoraJaiColor.Red);
            if (typeStr.IndexOf("Bedroom", StringComparison.OrdinalIgnoreCase) >= 0) mask |= BitOf(MoraJaiColor.Purple);
            if (typeStr.IndexOf("Shop", StringComparison.OrdinalIgnoreCase) >= 0) mask |= BitOf(MoraJaiColor.Yellow);
            if (typeStr.IndexOf("Green Room", StringComparison.OrdinalIgnoreCase) >= 0) mask |= BitOf(MoraJaiColor.Green);
            if (typeStr.IndexOf("Hallway", StringComparison.OrdinalIgnoreCase) >= 0) mask |= BitOf(MoraJaiColor.Orange);
            if (typeStr.IndexOf("Blueprint", StringComparison.OrdinalIgnoreCase) >= 0) mask |= BitOf(MoraJaiColor.Blue);
            return mask;
        }

        internal static string CleanRoomName(string raw) => BluePrinceRooms.CustomRoom.StripTemplatePrefix(raw);
    }
}
