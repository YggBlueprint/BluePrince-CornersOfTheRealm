using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Il2Cpp;
using Il2CppInterop.Runtime.Attributes;
using Il2CppTMPro;
using UnityEngine;

namespace BluePrinceRooms
{
    /// <summary>
    /// Minimal IL2CPP MonoBehaviour trampoline. All state, helpers, and lambdas live in
    /// <see cref="RoomRuntimeController"/> so Il2CppInterop never injects managed-parameter
    /// or compiler-generated local-function methods into the IL2CPP domain.
    /// </summary>
    internal sealed class RoomRuntime : MonoBehaviour
    {
        public RoomRuntime(IntPtr ptr) : base(ptr) { }

        private void OnGUI() => RoomRuntimeController.Instance.OnGUI();
        private void Update() => RoomRuntimeController.Instance.Update();
        private void LateUpdate() => RoomRuntimeController.Instance.LateUpdate();
    }

    /// <summary>
    /// Plain managed controller executing custom room lifecycle events (place, enter, firstEnter,
    /// leave, nextDay, click), native hand cursor updates, native TEXT POP UP messages,
    /// cloned door/light-layer sync, and Upgrade Disk UI ticks.
    /// </summary>
    internal sealed class RoomRuntimeController
    {
        internal static readonly RoomRuntimeController Instance = new RoomRuntimeController();

        private const int CursorDefaultFps = 2;
        private const int CursorHand = 3;
        private const int CursorEye = 20;

        private Transform _inside;
        private int _lastRoomId;
        private int _lastInstantiatedCount = -1;
        private int _lastPoolChildCount = -1;
        private float _nextSlow;
        private IntPtr _gridPtr;
        private bool _stateSynced;
        private bool _monkReconcileDone;
        private float _monkReconcileDeadline;
        private bool _hoveringCustomInteractive;
        private int _appliedHoverCursor;
        private GameObject _standaloneRoomsGo;
        private readonly List<Transform> _trackedCustomRooms = new List<Transform>(8);
        private static PlayMakerFSM _globalManagerFsm;
        private static GameObject _nativeTextPopup;
        private static PlayMakerFSM _nativePopupFsm;
        private static TextMeshPro _nativePopupTmp;
        private static Il2CppHutongGames.PlayMaker.Actions.Wait _nativePopupDelayWait;
        private static float _nativePopupDefaultDelay = 2.0f;
        private static bool _nativePopupOverrideActive;
        private static string _nativePopupOverrideText;
        private static float _nativePopupStartedAt;
        private static float _nativePopupClearAt;
        private readonly HashSet<int> _placed = new HashSet<int>();
        private readonly HashSet<int> _entered = new HashSet<int>();
        private readonly HashSet<int> _grouped = new HashSet<int>();
        private readonly HashSet<int> _doorsSynced = new HashSet<int>();
        private readonly HashSet<(int, EffectSpec)> _onceExecuted = new HashSet<(int, EffectSpec)>();
        private static readonly Dictionary<EffectSpec, Vector3?> _parsedCursorAnchors = new Dictionary<EffectSpec, Vector3?>();

        internal bool WasEntered(Transform roomTf)
        {
            if (roomTf == null) return false;
            var r = roomTf.GetComponent<Il2Cpp.Room>();
            return r != null && _entered.Contains(r.GetInstanceID());
        }

        internal List<int> CaptureOnceExecutedIndices(CustomRoom custom, Transform roomTf)
        {
            var indices = new List<int>();
            if (custom == null || roomTf == null) return indices;
            var effects = custom.ActiveEffects;
            if (effects == null || effects.Count == 0) return indices;
            int instId = roomTf.GetInstanceID();
            for (int i = 0; i < effects.Count; i++)
            {
                if (effects[i] != null && effects[i].Once && _onceExecuted.Contains((instId, effects[i])))
                    indices.Add(i);
            }
            return indices;
        }

        internal void MarkQuickLoadedRoom(CustomRoom custom, Transform roomTf, bool alreadyEntered, List<int> onceExecutedIndices = null)
        {
            if (custom == null || roomTf == null) return;
            var r = roomTf.GetComponent<Il2Cpp.Room>();
            if (r == null) return;
            int roomId = r.GetInstanceID();

            _placed.Add(roomId);
            if (alreadyEntered) _entered.Add(roomId);
            RoomLootSpawner.MarkAlreadyHandled(roomTf);

            if (onceExecutedIndices != null && onceExecutedIndices.Count > 0)
            {
                var effects = custom.ActiveEffects;
                int tfId = roomTf.GetInstanceID();
                if (effects != null)
                {
                    for (int i = 0; i < onceExecutedIndices.Count; i++)
                    {
                        int idx = onceExecutedIndices[i];
                        if (idx >= 0 && idx < effects.Count && effects[idx] != null)
                            _onceExecuted.Add((tfId, effects[idx]));
                    }
                }
            }

            if (DoorBuilder.Sync(roomTf)) _doorsSynced.Add(roomId);
            if (LightGroupHelper.Apply(roomTf)) _grouped.Add(roomId);
            TrackCustomRoomTransform(roomTf);

            AttachBehaviors(custom, roomTf);
            // Note: do NOT call ApplyColorAndCategoryOnPlace() here — QuickSave's SystemStateManager
            // already restored /Global Manager category counters and /__SYSTEM/Spread Engine lists.

            var gm = GridManager.Instance;
            if (gm != null && gm.InstantiatedRoomList != null && !gm.InstantiatedRoomList.Contains(r))
                gm.InstantiatedRoomList.Add(r);
        }

        internal void SyncAfterQuickLoad()
        {
            var gm = GridManager.Instance;
            if (gm == null) return;
            var roomsList = gm.InstantiatedRoomList;
            _lastInstantiatedCount = roomsList != null ? roomsList.Count : 0;
            var current = gm.LastRoom;
            _lastRoomId = current != null ? current.GetInstanceID() : 0;
            _inside = (current != null && RoomRegistry.Of(current.transform) != null) ? current.transform : null;
        }

        private static string _toastText;
        private static float _toastUntil;
        private static float _toastDuration = 4f;
        private static GUIStyle _toastTextStyle;
        private static GUIStyle _toastShadowStyle;

        internal static void ShowHudMessage(string text, float durationSeconds)
        {
            if (string.IsNullOrWhiteSpace(text)) return;

            // Prefer Blue Prince's native /UI OVERLAY CAM/TEXT POP UP so font and placement match vanilla 100%,
            // while honoring longer custom durations (e.g., 10s Mora-Jai outcome clues) without early AnyKey dismissal.
            if (TryShowNativeTextPopup(text, durationSeconds))
            {
                _toastText = null;
                return;
            }

            _toastText = text;
            _toastDuration = Mathf.Max(0.5f, durationSeconds);
            _toastUntil = Time.unscaledTime + _toastDuration;
        }

        private static PlayMakerFSM GetGlobalManagerFsm()
        {
            if (_globalManagerFsm != null) return _globalManagerFsm;
            var gmGo = GameObject.Find("/Global Manager") ?? GameBridge.FindSceneObject("Global Manager");
            if (gmGo != null) _globalManagerFsm = gmGo.GetComponent<PlayMakerFSM>();
            return _globalManagerFsm;
        }

        private static void RestoreNativePopupDelay()
        {
            if (_nativePopupDelayWait != null && _nativePopupDelayWait.time != null)
            {
                try { _nativePopupDelayWait.time.Value = _nativePopupDefaultDelay; }
                catch { /* ignore destroyed FSM */ }
            }
            _nativePopupOverrideActive = false;
            _nativePopupOverrideText = null;
            _nativePopupStartedAt = 0f;
            _nativePopupClearAt = 0f;
        }

        private static void ResetNativePopupCache()
        {
            RestoreNativePopupDelay();
            _globalManagerFsm = null;
            _nativeTextPopup = null;
            _nativePopupFsm = null;
            _nativePopupTmp = null;
            _nativePopupDelayWait = null;
            _nativePopupDefaultDelay = 2.0f;
        }

        private static void EnsureNativePopupDelayWait(PlayMakerFSM fsm)
        {
            if (_nativePopupDelayWait != null || fsm == null) return;
            try
            {
                var delayState = fsm.Fsm?.GetState("4 second delay");
                if (delayState == null) return;
                try { delayState.LoadActions(); } catch { /* already loaded */ }
                var actions = delayState.Actions;
                if (actions == null) return;
                for (int i = 0; i < actions.Length; i++)
                {
                    var w = actions[i]?.TryCast<Il2CppHutongGames.PlayMaker.Actions.Wait>();
                    if (w != null && w.time != null)
                    {
                        _nativePopupDelayWait = w;
                        _nativePopupDefaultDelay = w.time.Value > 0.05f ? w.time.Value : 2.0f;
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                Core.Log.Warning($"[RoomRuntime] Failed resolving TEXT POP UP delay Wait action: {ex.Message}");
            }
        }

        private static void TickNativePopupOverride()
        {
            if (!_nativePopupOverrideActive) return;
            if (_nativeTextPopup == null || _nativePopupFsm == null || _nativePopupTmp == null)
            {
                RestoreNativePopupDelay();
                return;
            }

            float now = Time.unscaledTime;
            string curText = _nativePopupTmp.text;

            // Yield immediately if another caller (e.g. locked door, Lab experiment) replaced the message.
            if (!string.IsNullOrWhiteSpace(curText) &&
                !string.Equals(curText, _nativePopupOverrideText, StringComparison.Ordinal))
            {
                RestoreNativePopupDelay();
                return;
            }

            if (now >= _nativePopupClearAt)
            {
                string expected = _nativePopupOverrideText;
                RestoreNativePopupDelay();
                if (string.Equals(curText, expected, StringComparison.Ordinal))
                {
                    try { _nativePopupFsm.SendEvent("deactivate"); }
                    catch { /* ignore */ }
                }
                return;
            }

            // If Wait action could not be resolved, prevent early clear until the requested duration elapses;
            // otherwise respect an explicit external deactivate (e.g. permanent unlock cutscene).
            if (string.IsNullOrWhiteSpace(curText) && now > _nativePopupStartedAt + 0.15f)
            {
                if (_nativePopupDelayWait == null)
                    _nativePopupTmp.text = _nativePopupOverrideText;
                else
                    RestoreNativePopupDelay();
            }
        }

        private static bool TryShowNativeTextPopup(string text, float durationSeconds)
        {
            try
            {
                RestoreNativePopupDelay();

                if (_nativeTextPopup == null)
                {
                    var gmFsm = GetGlobalManagerFsm();
                    _nativeTextPopup = gmFsm?.FsmVariables.FindFsmGameObject("TEXT POP UP")?.Value;
                }
                if (_nativeTextPopup == null)
                    _nativeTextPopup = GameObject.Find("/UI OVERLAY CAM/TEXT POP UP");
                if (_nativeTextPopup == null)
                {
                    var t = GameBridge.Find<Transform>(x => x.name == "TEXT POP UP" && x.parent != null && x.parent.name == "UI OVERLAY CAM");
                    if (t != null) _nativeTextPopup = t.gameObject;
                }
                if (_nativeTextPopup == null) return false;

                if (_nativePopupFsm == null)
                    _nativePopupFsm = _nativeTextPopup.GetComponent<PlayMakerFSM>();
                if (_nativePopupFsm == null) return false;

                if (_nativePopupTmp == null)
                    _nativePopupTmp = _nativeTextPopup.GetComponent<TextMeshPro>();

                if (!_nativeTextPopup.activeSelf) _nativeTextPopup.SetActive(true);

                // Vanilla TEXT POP UP runs State 2 (Wait 2.0s) -> "4 second delay" (Wait 2.0s) -> State 9 (AnyKey + Wait 4.0s).
                // For callers requesting >4.0s, extend "4 second delay" so the text stays uninterruptible for the full duration,
                // then restore the default 2.0s delay and clear cleanly once elapsed.
                if (durationSeconds > 4.05f)
                {
                    EnsureNativePopupDelayWait(_nativePopupFsm);
                    if (_nativePopupDelayWait != null && _nativePopupDelayWait.time != null)
                        _nativePopupDelayWait.time.Value = Mathf.Max(_nativePopupDefaultDelay, durationSeconds - 2.0f);

                    float now = Time.unscaledTime;
                    _nativePopupOverrideActive = true;
                    _nativePopupOverrideText = text;
                    _nativePopupStartedAt = now;
                    _nativePopupClearAt = now + durationSeconds;
                }

                var strVar = _nativePopupFsm.FsmVariables.FindFsmString("string");
                if (strVar != null) strVar.Value = text;

                if (_nativePopupTmp != null) _nativePopupTmp.text = text;

                _nativePopupFsm.SendEvent("activate");
                return true;
            }
            catch (Exception ex)
            {
                RestoreNativePopupDelay();
                Core.Log.Warning($"[RoomRuntime] Native TEXT POP UP failed, falling back to overlay: {ex.Message}");
                return false;
            }
        }

        internal void OnGUI()
        {
            // Minimal fallback only when /UI OVERLAY CAM/TEXT POP UP is unavailable
            if (string.IsNullOrEmpty(_toastText) || Time.unscaledTime >= _toastUntil) return;
            float remaining = _toastUntil - Time.unscaledTime;
            float alpha = remaining < 0.6f ? Mathf.Clamp01(remaining / 0.6f) : 1f;

            if (_toastTextStyle == null)
            {
                _toastTextStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 24,
                    fontStyle = FontStyle.Normal,
                    wordWrap = true
                };
                _toastShadowStyle = new GUIStyle(_toastTextStyle);
            }

            float w = Mathf.Min(Screen.width * 0.7f, 760f);
            float h = 60f;
            var rect = new Rect((Screen.width - w) * 0.5f, Screen.height * 0.78f, w, h);
            var shadowRect = new Rect(rect.x + 1.5f, rect.y + 1.5f, rect.width, rect.height);
            _toastShadowStyle.normal.textColor = new Color(0f, 0f, 0f, 0.75f * alpha);
            GUI.Label(shadowRect, _toastText, _toastShadowStyle);
            _toastTextStyle.normal.textColor = new Color(0.96f, 0.96f, 0.96f, alpha);
            GUI.Label(rect, _toastText, _toastTextStyle);
        }

        internal void Update()
        {
            try { Tick(); }
            catch (Exception ex) { Core.Log.Error($"[RoomRuntime] Tick failed: {ex}"); }
            RoomLogicApi.RaiseUpdate();
        }

        internal void LateUpdate()
        {
            try { UpgradeTerminal.Tick(); }
            catch (Exception ex) { Core.Log.Error($"[UpgradeTerminal] Tick failed: {ex}"); }
        }

        private void Tick()
        {
            var gm = GridManager.Instance;
            if (gm == null)
            {
                ClearCustomHoverCursor();
                _placed.Clear();
                _entered.Clear();
                _grouped.Clear();
                _doorsSynced.Clear();
                _onceExecuted.Clear();
                _inside = null;
                _lastRoomId = 0;
                _lastInstantiatedCount = -1;
                _lastPoolChildCount = -1;
                _standaloneRoomsGo = null;
                _trackedCustomRooms.Clear();
                _gridPtr = IntPtr.Zero;
                _stateSynced = false;
                _monkReconcileDone = false;
                _monkReconcileDeadline = 0f;
                ResetNativePopupCache();
                RoomLootSpawner.Reset();
                RoomRegistry.ResetDailySeeding();
                RoomLogicApi.ResetStagedUnlocks();
                UpgradeSystem.ResetDirtyFlags();
                UpgradeTerminal.ResetForNewScene();
                return;
            }

            if (gm.Pointer != _gridPtr)
            {
                ClearCustomHoverCursor();
                _gridPtr = gm.Pointer;
                _stateSynced = false;
                _monkReconcileDone = false;
                _monkReconcileDeadline = Time.unscaledTime + 20f;
                _lastInstantiatedCount = -1;
                _lastPoolChildCount = -1;
                _standaloneRoomsGo = null;
                _trackedCustomRooms.Clear();
                _placed.Clear();
                _entered.Clear();
                _grouped.Clear();
                _doorsSynced.Clear();
                _onceExecuted.Clear();
                ResetNativePopupCache();
                RoomLootSpawner.Reset();
                RoomRegistry.ResetDailySeeding();
                RoomLogicApi.ResetStagedUnlocks();
                UpgradeSystem.ResetDirtyFlags();
                UpgradeTerminal.ResetForNewScene();
            }

            // Pause room-placement tracking, loot spawning, and enter/leave triggers while QuickLoad
            // is restoring rooms so Phase 1-spawned custom rooms never race Phase 3 MarkQuickLoadedRoom.
            if (BluePrinceFramework.Persistence.QuickSaveRuntimeGate.IsQuickLoadActive)
                return;

            TickNativePopupOverride();

            if (!_stateSynced && GameBridge.SaveSlot() > 0)
            {
                _stateSynced = true;
                UpgradeSystem.ReadSlotState();
                RoomRegistry.RefreshDraftAvailability();
            }

            if (_inside != null) CheckInteractions(RoomRegistry.Of(_inside), _inside);
            else if (_hoveringCustomInteractive) ClearCustomHoverCursor();

            RoomLootSpawner.Tick();

            var roomsList = gm.InstantiatedRoomList;
            int curRoomCount = roomsList != null ? roomsList.Count : 0;
            var spawnPoolsGo = BluePrinceFramework.Scene.GameSceneCache.GetRoomSpawnPools();
            int curPoolCount = spawnPoolsGo != null ? spawnPoolsGo.transform.childCount : 0;
            if (curRoomCount != _lastInstantiatedCount || curPoolCount != _lastPoolChildCount || Time.time >= _nextSlow)
            {
                _lastInstantiatedCount = curRoomCount;
                _lastPoolChildCount = curPoolCount;
                _nextSlow = Time.time + 0.5f;

                if (!_monkReconcileDone)
                {
                    if (RoomRegistry.TryReconcileMonkBlessingToday() || Time.unscaledTime > _monkReconcileDeadline)
                        _monkReconcileDone = true;
                }

                var rooms = roomsList;
                int roomCount = curRoomCount;
                UpgradeTerminal.FindDiskSystem(roomCount);

                bool placedAny = false;
                for (int i = 0; i < roomCount; i++)
                {
                    var r = rooms[i];
                    if (r != null && ProcessDiscoveredCustomRoom(r.transform, r))
                        placedAny = true;
                }

                // Also discover Outer Room / standalone custom rooms that may live under Room Spawn Pools
                // or /Standalone Rooms without appearing in GridManager.InstantiatedRoomList.
                if (spawnPoolsGo != null)
                {
                    Transform pt = spawnPoolsGo.transform;
                    for (int i = 0; i < pt.childCount; i++)
                    {
                        Transform ch = pt.GetChild(i);
                        if (ch == null || !ch.gameObject.activeInHierarchy || ch.position.y < -50f) continue;
                        if (ProcessDiscoveredCustomRoom(ch, ch.GetComponent<Il2Cpp.Room>()))
                            placedAny = true;
                    }
                }

                if (_standaloneRoomsGo == null)
                    _standaloneRoomsGo = BluePrinceFramework.Scene.GameSceneCache.FindTopLevelSceneObject("Standalone Rooms");
                if (_standaloneRoomsGo != null)
                {
                    Transform st = _standaloneRoomsGo.transform;
                    for (int i = 0; i < st.childCount; i++)
                    {
                        Transform ch = st.GetChild(i);
                        if (ch == null || !ch.gameObject.activeInHierarchy) continue;
                        if (ProcessDiscoveredCustomRoom(ch, ch.GetComponent<Il2Cpp.Room>()))
                            placedAny = true;
                        for (int j = 0; j < ch.childCount; j++)
                        {
                            Transform sub = ch.GetChild(j);
                            if (sub == null || !sub.gameObject.activeInHierarchy) continue;
                            if (ProcessDiscoveredCustomRoom(sub, sub.GetComponent<Il2Cpp.Room>()))
                                placedAny = true;
                        }
                    }
                }

                if (placedAny) RoomRegistry.RefreshDraftAvailability();
            }

            ResolveActiveCustomRoom(gm, out Transform activeCustomTf, out int id);
            if (id == _lastRoomId) return;
            _lastRoomId = id;

            if (_inside != null)
            {
                ClearCustomHoverCursor();
                var prev = RoomRegistry.Of(_inside);
                if (prev != null) FireTrigger(prev, _inside, "leave", false);
                _inside = null;
            }

            var now = activeCustomTf != null ? RoomRegistry.Of(activeCustomTf) : null;
            if (now == null) return;
            _inside = activeCustomTf;
            bool first = _entered.Add(id);
            if (first) ApplyColorAndCategoryOnFirstEnter(now);
            FireTrigger(now, _inside, first ? "firstEnter" : null, first);
        }

        [HideFromIl2Cpp]
        private bool ProcessDiscoveredCustomRoom(Transform roomTf, Il2Cpp.Room r)
        {
            if (roomTf == null) return false;
            var custom = RoomRegistry.Of(roomTf);
            if (custom == null) return false;

            TrackCustomRoomTransform(roomTf);

            int roomId = r != null ? r.GetInstanceID() : roomTf.GetInstanceID();
            if (!_doorsSynced.Contains(roomId) && DoorBuilder.Sync(roomTf))
                _doorsSynced.Add(roomId);
            if (!_grouped.Contains(roomId) && LightGroupHelper.Apply(roomTf))
                _grouped.Add(roomId);

            if (_placed.Add(roomId))
            {
                UpgradeSystem.IncrementPlaced(custom);
                AttachBehaviors(custom, roomTf);
                ApplyColorAndCategoryOnPlace(custom, roomTf);
                FireTrigger(custom, roomTf, "place", false);
                RoomLootSpawner.Enqueue(custom, roomTf);
                return true;
            }
            return false;
        }

        [HideFromIl2Cpp]
        private void TrackCustomRoomTransform(Transform roomTf)
        {
            if (roomTf == null) return;
            int tfId = roomTf.GetInstanceID();
            for (int i = _trackedCustomRooms.Count - 1; i >= 0; i--)
            {
                var existing = _trackedCustomRooms[i];
                if (existing == null)
                {
                    _trackedCustomRooms.RemoveAt(i);
                }
                else if (existing.GetInstanceID() == tfId)
                {
                    return;
                }
            }
            _trackedCustomRooms.Add(roomTf);
        }

        /// <summary>
        /// Resolves which custom room instance the player is actually inside.
        /// Prioritizes physical room bounds over <see cref="GridManager.LastRoom"/> so Outer Room
        /// custom rooms (which never update <c>LastRoom</c>) and direct room-to-room warps (such as
        /// Manor Oasis &lt;-&gt; Outer Room Oasis) always bind hover/click effects to the room the player
        /// is actually standing in.
        /// </summary>
        [HideFromIl2Cpp]
        private void ResolveActiveCustomRoom(GridManager gm, out Transform activeCustomTf, out int activeRoomId)
        {
            activeCustomTf = null;
            activeRoomId = 0;

            var playerTf = BluePrinceFramework.Scene.GameSceneCache.GetPlayerTransform();
            if (playerTf != null && _trackedCustomRooms.Count > 0)
            {
                Vector3 p = playerTf.position;
                for (int i = _trackedCustomRooms.Count - 1; i >= 0; i--)
                {
                    Transform rt = _trackedCustomRooms[i];
                    if (rt == null)
                    {
                        _trackedCustomRooms.RemoveAt(i);
                        continue;
                    }
                    if (!rt.gameObject.activeInHierarchy || rt.position.y < -50f) continue;

                    // Quick squared-distance reject before InverseTransformPoint
                    Vector3 d = p - rt.position;
                    if (d.x * d.x + d.z * d.z > 64f || d.y < -2.0f || d.y > 7.5f) continue;

                    Vector3 local = rt.InverseTransformPoint(p);
                    if (Mathf.Abs(local.x) <= 5.25f && Mathf.Abs(local.z) <= 5.25f && local.y >= -1.2f && local.y <= 6.5f)
                    {
                        activeCustomTf = rt;
                        var comp = rt.GetComponent<Il2Cpp.Room>();
                        activeRoomId = comp != null ? comp.GetInstanceID() : rt.GetInstanceID();
                        return;
                    }
                }
            }

            var current = gm != null ? gm.LastRoom : null;
            if (current == null) return;

            Transform curTf = current.transform;
            if (RoomRegistry.Of(curTf) == null) return;

            // Reject stale GridManager.LastRoom when the player has walked outdoors or warped far away
            if (playerTf != null)
            {
                Vector3 d = playerTf.position - curTf.position;
                if (d.x * d.x + d.z * d.z > 144f || Mathf.Abs(d.y) > 8.0f)
                    return;
            }

            activeCustomTf = curTf;
            activeRoomId = current.GetInstanceID();
        }

        [HideFromIl2Cpp]
        private static void ApplyColorAndCategoryOnPlace(CustomRoom room, Transform instance)
        {
            try
            {
                var upg = (room.Level > 0 && room.HasUpgrades) ? room.Package.Upgrades[room.Level - 1] : null;
                var tags = room.Package.AllTags(upg);
                var gmFsm = GetGlobalManagerFsm();

                bool HasTag(string t) => tags.Exists(x => string.Equals(x, t, StringComparison.OrdinalIgnoreCase));

                void BumpInt(PlayMakerFSM fsm, string varName)
                {
                    var v = fsm?.FsmVariables.FindFsmInt(varName);
                    if (v != null) v.Value += 1;
                }

                void AddToSpreadList(string listName)
                {
                    var go = GameObject.Find($"/__SYSTEM/Spread Engine/{listName}");
                    var al = go?.GetComponent<PlayMakerArrayListProxy>()?.arrayList;
                    if (al == null || instance == null) return;
                    for (int i = 0; i < al.Count; i++)
                        if (al[i] != null && al[i].Pointer == instance.gameObject.Pointer) return;
                    al.Add(instance.gameObject);
                }

                if (HasTag("Bedroom"))
                {
                    BumpInt(gmFsm, "Bedrooms");
                    AddToSpreadList("BedRooms");
                    var pers = GameBridge.Find<PlayMakerFSM>(f => f.gameObject.name.StartsWith("Global Pers") && f.FsmVariables.FindFsmInt("TotalBedrooms") != null);
                    BumpInt(pers, "TotalBedrooms");
                    var beds = gmFsm?.FsmVariables.FindFsmInt("Bedrooms");
                    if (beds != null && beds.Value >= 5)
                    {
                        var lab = GameObject.Find("/__SYSTEM/LAB Experiments")?.GetComponent<PlayMakerFSM>();
                        lab?.SendEvent("experiment check 6");
                    }
                }
                if (HasTag("Green")) { BumpInt(gmFsm, "Green Rooms"); AddToSpreadList("GreenRooms"); }
                if (HasTag("Hallway")) { BumpInt(gmFsm, "Hallways"); AddToSpreadList("HallRooms"); }
                if (HasTag("Blue")) { BumpInt(gmFsm, "Blue Rooms"); }
                if (HasTag("Gear")) { BumpInt(gmFsm, "Gear Rooms"); }
                if (HasTag("DeadEnds")) { BumpInt(gmFsm, "DeadEnds"); }
            }
            catch (Exception ex)
            {
                Core.Log.Warning($"[RoomRuntime] Category/color place sync failed: {ex.Message}");
            }
        }

        [HideFromIl2Cpp]
        private static void ApplyColorAndCategoryOnFirstEnter(CustomRoom room)
        {
            try
            {
                var upg = (room.Level > 0 && room.HasUpgrades) ? room.Package.Upgrades[room.Level - 1] : null;
                var tags = room.Package.AllTags(upg);
                if (!tags.Exists(x => string.Equals(x, "Bedroom", StringComparison.OrdinalIgnoreCase))) return;

                // Vanilla Sleeping Mask synergy: +5 Steps on first entry to any Bedroom (Purple room)
                var pickedGo = GameObject.Find("/__SYSTEM/Inventory/Inventory (PickedUp)");
                var picked = pickedGo?.GetComponent<PlayMakerArrayListProxy>()?.arrayList;
                if (picked == null) return;
                for (int i = 0; i < picked.Count; i++)
                {
                    var entry = picked[i];
                    if (entry == null) continue;
                    var go = entry.TryCast<GameObject>();
                    string nm = go != null ? go.name : entry.ToString();
                    if (nm.IndexOf("Sleeping Mask", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        GameBridge.Give("Steps", 5, sound: true);
                        Core.DebugInfo($"[RoomRuntime] Sleeping Mask triggered +5 Steps in Bedroom '{room.Package.Name}'.");
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                Core.Log.Warning($"[RoomRuntime] Bedroom Sleeping Mask check failed: {ex.Message}");
            }
        }

        [HideFromIl2Cpp]
        private void AttachBehaviors(CustomRoom room, Transform instance)
        {
            var parts = room.Package.Model?.Parts;
            if (parts == null) return;
            foreach (var p in parts)
            {
                if (string.IsNullOrEmpty(p.Behavior)) continue;
                var partName = ObjModelLoader.CustomPrefix + Path.GetFileNameWithoutExtension(p.Obj);
                var partT = GameBridge.FindDeep(instance, partName);
                if (partT == null) continue;
                RoomLogicApi.AttachBehavior(p.Behavior, new PartContext
                {
                    Room = room,
                    Instance = instance,
                    Part = partT,
                    Collider = GameBridge.FindDeep(instance, partName + " Collider"),
                    Spec = p,
                    Args = p.Args
                });
            }
        }

        [HideFromIl2Cpp]
        private static int ResolveEffectCursor(EffectSpec e)
        {
            if (e == null) return CursorHand;
            string cursor = e.Cursor;
            if (string.IsNullOrEmpty(cursor) && e.Args != null)
                e.Args.TryGetValue("cursor", out cursor);
            if (!string.IsNullOrEmpty(cursor))
            {
                if (string.Equals(cursor, "eye", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(cursor, "inspect", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(cursor, "20", StringComparison.Ordinal))
                    return CursorEye;
                if (int.TryParse(cursor, out int parsed) && parsed > 0)
                    return parsed;
            }
            return CursorHand;
        }

        [HideFromIl2Cpp]
        private static bool TryResolveEffectCursorAnchor(EffectSpec e, Transform instance, out Vector3 worldAnchor)
        {
            worldAnchor = Vector3.zero;
            if (e == null || instance == null) return false;

            if (!_parsedCursorAnchors.TryGetValue(e, out Vector3? localAnchor))
            {
                localAnchor = null;
                if (e.Args != null && e.Args.TryGetValue("cursorAnchor", out string raw) && !string.IsNullOrWhiteSpace(raw))
                {
                    var parts = raw.Split(',');
                    if (parts.Length >= 3 &&
                        float.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float ax) &&
                        float.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float ay) &&
                        float.TryParse(parts[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float az))
                    {
                        localAnchor = new Vector3(ax, ay, az);
                    }
                }
                _parsedCursorAnchors[e] = localAnchor;
            }

            if (!localAnchor.HasValue) return false;
            worldAnchor = instance.TransformPoint(localAnchor.Value);
            return true;
        }

        [HideFromIl2Cpp]
        private void ClearCustomHoverCursor()
        {
            if (!_hoveringCustomInteractive) return;
            _hoveringCustomInteractive = false;
            int prev = _appliedHoverCursor;
            _appliedHoverCursor = 0;
            var newCursor = GetGlobalManagerFsm()?.FsmVariables.FindFsmInt("NewCursor");
            if (newCursor != null && (newCursor.Value == prev || newCursor.Value == CursorHand || newCursor.Value == CursorEye))
                newCursor.Value = CursorDefaultFps;
        }

        [HideFromIl2Cpp]
        private bool IsClickEffectAvailable(EffectSpec e, CustomRoom room, Transform instance)
        {
            if (!string.Equals(e.On, "click", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(e.Object))
                return false;
            if (e.Once && instance != null && _onceExecuted.Contains((instance.GetInstanceID(), e)))
                return false;
            if (e.HasAny != null && !e.HasAny.Exists(r => GameBridge.Count(r) > 0))
                return false;
            if (e.If != null && !RoomLogicApi.EvaluateConditions(e.If, new RoomContext { Room = room, Instance = instance, Args = e.Args }))
                return false;
            return true;
        }

        [HideFromIl2Cpp]
        private void CheckInteractions(CustomRoom room, Transform instance)
        {
            if (room == null)
            {
                ClearCustomHoverCursor();
                return;
            }

            var effects = room.ActiveEffects;
            if (effects == null || effects.Count == 0)
            {
                ClearCustomHoverCursor();
                return;
            }

            // Do not hijack cursor or click handling while in menus, drafting, map, or cutscenes (NewCursor 0 or 1).
            var newCursor = GetGlobalManagerFsm()?.FsmVariables.FindFsmInt("NewCursor");
            if (newCursor != null && newCursor.Value != CursorDefaultFps && newCursor.Value != CursorHand &&
                newCursor.Value != CursorEye && newCursor.Value != _appliedHoverCursor)
            {
                _hoveringCustomInteractive = false;
                _appliedHoverCursor = 0;
                return;
            }

            var cam = Camera.main;
            List<EffectSpec> matched = null;
            Collider matchedCol = null;
            if (cam != null)
            {
                var ray = cam.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
                bool hasHit = Physics.Raycast(ray, out var hit, 3.0f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                if (!hasHit && BluePrinceFramework.Interaction.ExpansionInputService.IsControllerActive())
                    hasHit = Physics.SphereCast(ray, 0.22f, out hit, 3.0f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);

                if (hasHit && hit.transform != null && hit.transform.IsChildOf(instance))
                {
                    foreach (var e in effects)
                    {
                        if (!IsClickEffectAvailable(e, room, instance)) continue;
                        for (var t = hit.transform; t != null && t != instance; t = t.parent)
                        {
                            if (t.name == e.Object || t.name == ObjModelLoader.CustomPrefix + e.Object || t.name == ObjModelLoader.CustomPrefix + e.Object + " Collider")
                            {
                                matched ??= new List<EffectSpec>(2);
                                matched.Add(e);
                                matchedCol = hit.collider;
                                break;
                            }
                        }
                    }
                }
            }

            if (matched != null && matched.Count > 0)
            {
                int targetCursor = ResolveEffectCursor(matched[0]);
                _hoveringCustomInteractive = true;
                _appliedHoverCursor = targetCursor;
                if (newCursor != null && newCursor.Value != targetCursor)
                    newCursor.Value = targetCursor;
                if (TryResolveEffectCursorAnchor(matched[0], instance, out Vector3 worldAnchor))
                    BluePrinceFramework.Interaction.WorldHoverMagnet.SetActiveTarget("RoomRuntime.ClickEffect", matchedCol.gameObject, worldAnchor, matchedCol);
                else
                    BluePrinceFramework.Interaction.WorldHoverMagnet.SetActiveTarget("RoomRuntime.ClickEffect", matchedCol);

                if (Input.GetMouseButtonDown(0) || BluePrinceFramework.Interaction.ExpansionInputService.IsWorldInteractDown())
                {
                    foreach (var e in matched)
                        ExecuteEffect(e, room, instance);

                    // If every matched effect was consumed (e.g., once: true), immediately release hand cursor
                    bool anyLeft = false;
                    foreach (var e in matched)
                        if (IsClickEffectAvailable(e, room, instance)) { anyLeft = true; break; }
                    if (!anyLeft)
                    {
                        BluePrinceFramework.Interaction.WorldHoverMagnet.ClearTarget("RoomRuntime.ClickEffect");
                        ClearCustomHoverCursor();
                    }
                }
            }
            else if (_hoveringCustomInteractive)
            {
                BluePrinceFramework.Interaction.WorldHoverMagnet.ClearTarget("RoomRuntime.ClickEffect");
                ClearCustomHoverCursor();
            }
        }

        [HideFromIl2Cpp]
        internal void FireTrigger(CustomRoom room, Transform instance, string trigger, bool firstEnter)
        {
            bool entering = trigger == null || trigger == "firstEnter";
            var effects = room.ActiveEffects;
            if (effects != null)
            {
                foreach (var e in effects)
                {
                    if (e.On == trigger || (entering && e.On == "enter"))
                        ExecuteEffect(e, room, instance);
                }
            }

            var ctx = new RoomContext { Room = room, Instance = instance };
            if (entering) RoomLogicApi.RaiseEntered(ctx, firstEnter);
            else if (trigger == "leave") RoomLogicApi.RaiseLeft(ctx);
            else if (trigger == "place") RoomLogicApi.RaisePlaced(ctx);
        }

        [HideFromIl2Cpp]
        private void ExecuteEffect(EffectSpec e, CustomRoom room, Transform instance)
        {
            if (e.Once && instance != null && _onceExecuted.Contains((instance.GetInstanceID(), e))) return;
            if (e.HasAny != null && !e.HasAny.Exists(r => GameBridge.Count(r) > 0)) return;
            if (e.If != null && !RoomLogicApi.EvaluateConditions(e.If, new RoomContext { Room = room, Instance = instance, Args = e.Args })) return;
            if (e.Pay != null && !GameBridge.Pay(e.Pay)) return;
            if (e.Once && instance != null) _onceExecuted.Add((instance.GetInstanceID(), e));

            if (!string.IsNullOrEmpty(e.Give))
            {
                GameBridge.Give(e.Give, e.Amount, sound: instance != null);
                return;
            }
            if (e.Halve != null)
            {
                foreach (var r in e.Halve)
                {
                    int cur = GameBridge.Count(r);
                    if (cur > 0) GameBridge.Give(r, -(cur - cur / 2), sound: instance != null);
                }
                return;
            }
            if (e.Empty != null)
            {
                foreach (var r in e.Empty)
                {
                    int cur = GameBridge.Count(r);
                    if (cur > 0) GameBridge.Give(r, -cur, sound: instance != null);
                }
                return;
            }
            if (e.UnlockDoors && instance != null) { GameBridge.UnlockDoors(instance); return; }
            if (!string.IsNullOrEmpty(e.Send) && instance != null) { GameBridge.SendTo(instance, e.To, e.Send); return; }

            if (!string.IsNullOrEmpty(e.Spawn) || (e.SpawnOneOf != null && e.SpawnOneOf.Count > 0))
            {
                var rng = new System.Random();
                var bag = e.SpawnOneOf != null ? new List<string>(e.SpawnOneOf) : null;
                for (int i = 0; i < Math.Max(1, e.Amount); i++)
                {
                    if (bag != null && bag.Count == 0) bag.AddRange(e.SpawnOneOf);
                    string what = e.Spawn;
                    if (bag != null) { int k = rng.Next(bag.Count); what = bag[k]; bag.RemoveAt(k); }
                    Vector3 worldPos = (instance != null && e.Position != null && e.Position.Length >= 3)
                        ? instance.TransformPoint(new Vector3(e.Position[0] + 0.3f * i, e.Position[1], e.Position[2]))
                        : (instance != null ? instance.TransformPoint(new Vector3(0.4f * i, 0.3f, 0f)) : GameBridge.NearPlayer(i));
                    GameBridge.SpawnPickup(what, worldPos);
                }
                return;
            }

            if (!string.IsNullOrEmpty(e.Run))
                RoomLogicApi.RunEffect(e.Run, new RoomContext { Room = room, Instance = instance, Args = e.Args });
        }
    }
}
