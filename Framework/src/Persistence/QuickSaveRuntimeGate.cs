using System;
using BluePrinceFramework.Hosting;
using Il2Cpp;
using UnityEngine;

namespace BluePrinceFramework.Persistence
{
    /// <summary>
    /// Lightweight cross-assembly coordination gate shared by <c>BluePrinceFramework</c>,
    /// <c>BluePrinceRooms</c>, and <c>BluePrinceExpansion</c> without hard-depending on <c>YggBp-QuickSave.dll</c>.
    ///
    /// Tracks two lifecycle boundaries:
    /// 1. <see cref="IsQuickLoadActive"/>: true continuously from Frame 1 of a pending Main-Menu QuickLoad
    ///    (or the start of an in-place QuickLoad) until <c>OnAfterQuickLoad</c> finishes, preventing dawn timers,
    ///    room-placement hooks, loot spawners, and custom time scales from racing QuickLoad.
    /// 2. <see cref="BeforeDayCommit"/> / <see cref="DayCommitted"/>: driven by <see cref="DayCommitMonitor"/>
    ///    when Blue Prince's native <c>/DAY/SAVE SYSTEM</c> executes a real Call-it-a-Day ES3 commit
    ///    (works identically with or without <c>YggBp-QuickSave</c> installed).
    /// </summary>
    public static class QuickSaveRuntimeGate
    {
        private static Func<bool> _externalQuickLoadProbe;
        private static bool _manualQuickLoadActive;
        private static bool _dayCommittedThisScene;

        public static bool IsQuickLoadActive
        {
            get
            {
                if (_manualQuickLoadActive) return true;
                var probe = _externalQuickLoadProbe;
                if (probe == null) return false;
                try { return probe(); }
                catch { return false; }
            }
        }

        public static bool HasCommittedCurrentDay => _dayCommittedThisScene;

        /// <summary>
        /// Fired right before staged mod saves flush to disk for a real Call-it-a-Day commit.
        /// Subscribers (e.g. Garrison Armory end-of-day check, Moon Pendant carry sync) can record
        /// final day-end flags into <see cref="SlotSaveStore"/> here.
        /// </summary>
        public static event Action BeforeDayCommit;

        /// <summary>Fired right after <see cref="SlotSaveStore.CommitAllToDisk"/> finishes on a real day end.</summary>
        public static event Action DayCommitted;

        public static void RegisterExternalQuickLoadProbe(Func<bool> probe)
        {
            if (probe != null)
                _externalQuickLoadProbe = probe;
        }

        public static void SetQuickLoadInProgress(bool active)
        {
            _manualQuickLoadActive = active;
        }

        internal static void ResetSceneCommitFlag()
        {
            _dayCommittedThisScene = false;
            _manualQuickLoadActive = false;
        }

        /// <summary>
        /// Executes the transactional day-end commit: invokes <see cref="BeforeDayCommit"/>,
        /// flushes all staged <see cref="SlotSaveStore"/> mod envelopes atomically to disk,
        /// and raises <see cref="DayCommitted"/>. Safe to call multiple times (re-flushes if newly dirty).
        /// </summary>
        public static void CommitDayNow(string reason = "CallItADay")
        {
            bool firstCommit = !_dayCommittedThisScene;
            _dayCommittedThisScene = true;

            if (firstCommit)
            {
                try { BeforeDayCommit?.Invoke(); }
                catch (Exception ex) { FrameworkCore.LogError($"[QuickSaveRuntimeGate] BeforeDayCommit error ({reason}): {ex}"); }
            }

            try
            {
                SlotSaveStore.Instance.CommitAllToDisk();
            }
            catch (Exception ex)
            {
                FrameworkCore.LogError($"[QuickSaveRuntimeGate] CommitAllToDisk error ({reason}): {ex}");
            }

            if (firstCommit)
            {
                FrameworkCore.DebugInfo($"[QuickSaveRuntimeGate] Committed staged per-slot mod saves to disk ({reason}).");
                try { DayCommitted?.Invoke(); }
                catch (Exception ex) { FrameworkCore.LogError($"[QuickSaveRuntimeGate] DayCommitted error ({reason}): {ex}"); }
            }
        }
    }

    /// <summary>
    /// Core infrastructure module that monitors <c>/DAY/SAVE SYSTEM</c> (cached once per day, zero per-frame Find)
    /// so staged <see cref="SlotSaveStore"/> writes commit atomically alongside vanilla Blue Prince Easy Save 3
    /// on Call-it-a-Day / Save &amp; Continue / Save &amp; Quit / Epilogue, and are discarded cleanly on
    /// Quit-without-saving, Alt+F4, or QuickSave &amp; Quit (which snapshots staged RAM into the QuickSave document).
    /// </summary>
    internal sealed class DayCommitMonitor : IModModule, IDayLifecycle, ITickable
    {
        public static readonly DayCommitMonitor Instance = new DayCommitMonitor();

        public string Id => "bp.framework.day_commit_monitor";
        public ModuleStage Stage => ModuleStage.CoreInfrastructure;
        public int OrderInStage => -90;

        private PlayMakerFSM _saveSystemFsm;
        private float _nextFindAt;
        private bool _realSaveInFlight;
        private string _lastStateName = "";

        private DayCommitMonitor() { }

        public void Initialize(IModContext ctx) { }

        public void OnDayStarted(int dayNumber)
        {
            _saveSystemFsm = null;
            _nextFindAt = 0f;
            _realSaveInFlight = false;
            _lastStateName = "";
            QuickSaveRuntimeGate.ResetSceneCommitFlag();
        }

        public void OnSceneExited()
        {
            // Belt-and-suspenders: if vanilla ES3 save entered Wait for Save and the scene unloaded
            // before observing Restart / Quit to main menu, ensure staged changes are committed.
            if (_realSaveInFlight)
                QuickSaveRuntimeGate.CommitDayNow("SceneExitDuringRealSave");

            _saveSystemFsm = null;
            _nextFindAt = 0f;
            _realSaveInFlight = false;
            _lastStateName = "";
            QuickSaveRuntimeGate.ResetSceneCommitFlag();
        }

        public void OnUpdate(float unscaledDeltaTime)
        {
            if (_saveSystemFsm == null)
            {
                float now = Time.unscaledTime;
                if (now < _nextFindAt) return;
                _nextFindAt = now + 2.0f;
                _saveSystemFsm = ResolveSaveSystemFsm();
                if (_saveSystemFsm == null) return;
            }

            string st = _saveSystemFsm.ActiveStateName ?? "";
            if (string.Equals(st, _lastStateName, StringComparison.Ordinal))
                return;
            _lastStateName = st;

            // Blue Prince's native Call-it-a-Day / Epilogue ES3 save enters "Wait for Save" or "Wait for Save 2"
            // before transitioning to "Restart" or "Quit to main menu".
            // YggBp-QuickSave's "QUICKSAVE & QUIT" jumps directly to "Quit to main menu" WITHOUT entering Wait for Save,
            // so QuickSave & Quit never triggers a premature day-end commit!
            if (string.Equals(st, "Wait for Save", StringComparison.Ordinal) ||
                string.Equals(st, "Wait for Save 2", StringComparison.Ordinal))
            {
                _realSaveInFlight = true;
                QuickSaveRuntimeGate.CommitDayNow("SaveSystem:" + st);
            }
            else if (_realSaveInFlight &&
                     (string.Equals(st, "Restart", StringComparison.Ordinal) ||
                      string.Equals(st, "Quit to main menu", StringComparison.Ordinal)))
            {
                _realSaveInFlight = false;
                QuickSaveRuntimeGate.CommitDayNow("SaveSystemFinished:" + st);
            }
        }

        private static PlayMakerFSM ResolveSaveSystemFsm()
        {
            var dayGo = GameObject.Find("/DAY");
            var saveTf = dayGo != null ? dayGo.transform.Find("SAVE SYSTEM") : null;
            return saveTf != null ? saveTf.GetComponent<PlayMakerFSM>() : null;
        }
    }
}
