using System;
using System.Collections.Generic;
using BluePrinceFramework.Scene;
using Il2Cpp;
using Il2CppHutongGames.PlayMaker;
using UnityEngine;

namespace BluePrinceFramework.UI
{
    /// <summary>
    /// Ref-counted arbitrator for Blue Prince's native <c>/Global Manager</c> <c>NewCursor</c> index
    /// (<c>0</c>=INVIS, <c>1</c>=CURSOR, <c>2</c>=CURSOR_FAINT, <c>3</c>=HAND, <c>5</c>=POINTER, <c>20</c>=eye, <c>24</c>=carkeys)
    /// and <see cref="CustomCursorRenderer.LockCursor"/>.
    /// Prevents competing mods/interactables from fighting over cursor state on the same frame.
    /// </summary>
    public static class CursorArbitrator
    {
        public const int CursorInvisible = 0;
        public const int CursorMenuArrow = 1;
        public const int CursorExplorationReticle = 2;
        public const int CursorWorldHand = 3;
        public const int CursorUiPointer = 5;
        public const int CursorShovel = 12;
        public const int CursorDetectorShovel = 13;
        public const int CursorSledgeHammer = 14;
        public const int CursorPowerHammer = 15;
        public const int CursorInspectEye = 20;
        public const int CursorJackHammer = 23;

        private static readonly Dictionary<string, int> _worldHoverOwners = new Dictionary<string, int>(StringComparer.Ordinal);
        private static readonly HashSet<string> _blueprintHoverOwners = new HashSet<string>(StringComparer.Ordinal);

        private static int _appliedWorldHoverCursorIndex;
        private static bool _appliedBlueprintHandCursor;
        private static int _modalDesiredCursor = CursorUiPointer;

        private static IntPtr _cachedGridPtr = IntPtr.Zero;
        private static FsmInt _cachedNewCursorVar;
        private static float _nextLookupRetryAt;

        /// <summary>Optional external predicate returning true while any modal UI owns the cursor.</summary>
        public static Func<bool> IsModalActiveProvider { get; set; }

        /// <summary>Optional external predicate returning true while the vanilla Tab Blueprint menu is visible.</summary>
        public static Func<bool> IsBlueprintVisibleProvider { get; set; }

        public static int ModalDesiredCursor => _modalDesiredCursor;
        public static int WorldHoverOwnerCount => _worldHoverOwners.Count;

        private static bool IsModalActive() => IsModalActiveProvider != null && IsModalActiveProvider();
        private static bool IsBlueprintVisible() => IsBlueprintVisibleProvider != null && IsBlueprintVisibleProvider();

        public static void Reset()
        {
            _worldHoverOwners.Clear();
            _blueprintHoverOwners.Clear();
            _appliedWorldHoverCursorIndex = 0;
            _appliedBlueprintHandCursor = false;
            _modalDesiredCursor = CursorUiPointer;
            _cachedGridPtr = IntPtr.Zero;
            _cachedNewCursorVar = null;
            _nextLookupRetryAt = 0f;
        }

        public static void SetWorldHoverCursor(string ownerKey, bool hovering, int cursorIndex = CursorWorldHand)
        {
            if (string.IsNullOrEmpty(ownerKey)) return;

            bool changed;
            if (hovering)
            {
                if (_worldHoverOwners.TryGetValue(ownerKey, out int prevIdx) && prevIdx == cursorIndex)
                    changed = false;
                else
                {
                    _worldHoverOwners[ownerKey] = cursorIndex;
                    changed = true;
                }
            }
            else
            {
                changed = _worldHoverOwners.Remove(ownerKey);
            }

            bool canShow = _worldHoverOwners.Count > 0 && !IsModalActive() && !IsBlueprintVisible();
            int targetIdx = 0;
            if (canShow)
            {
                if (hovering)
                {
                    targetIdx = cursorIndex;
                }
                else
                {
                    foreach (var kv in _worldHoverOwners)
                    {
                        targetIdx = kv.Value;
                        break;
                    }
                }
            }

            if (!changed && targetIdx == _appliedWorldHoverCursorIndex)
            {
                if (hovering && _appliedWorldHoverCursorIndex > 0 && canShow)
                {
                    var nc = GetCachedNewCursorVar();
                    if (nc != null && nc.Value != _appliedWorldHoverCursorIndex)
                        nc.Value = _appliedWorldHoverCursorIndex;
                }
                return;
            }

            if (targetIdx == _appliedWorldHoverCursorIndex) return;

            ApplyCursorIndex(targetIdx > 0 ? targetIdx : CursorExplorationReticle);
            _appliedWorldHoverCursorIndex = targetIdx;
        }

        public static void ClearAllWorldHoverCursors()
        {
            if (_worldHoverOwners.Count == 0 && _appliedWorldHoverCursorIndex == 0) return;
            _worldHoverOwners.Clear();
            if (_appliedWorldHoverCursorIndex != 0)
            {
                if (!IsModalActive())
                    ApplyCursorIndex(CursorExplorationReticle);
                _appliedWorldHoverCursorIndex = 0;
            }
        }

        public static void SetBlueprintHoverCursor(string ownerKey, bool hovering)
        {
            if (string.IsNullOrEmpty(ownerKey)) return;

            bool changed = hovering ? _blueprintHoverOwners.Add(ownerKey) : _blueprintHoverOwners.Remove(ownerKey);
            bool bpVisible = IsBlueprintVisible();
            bool wantHand = _blueprintHoverOwners.Count > 0 && !IsModalActive() && bpVisible;

            if (!changed && !(hovering && !_appliedBlueprintHandCursor))
            {
                if (hovering && _appliedBlueprintHandCursor && wantHand)
                {
                    var nc = GetCachedNewCursorVar();
                    if (nc != null && nc.Value != CursorUiPointer)
                        nc.Value = CursorUiPointer;
                }
                return;
            }

            if (wantHand == _appliedBlueprintHandCursor) return;

            if (wantHand)
                ApplyCursorIndex(CursorUiPointer);
            else if (!IsModalActive() && bpVisible)
                ApplyCursorIndex(CursorMenuArrow);

            _appliedBlueprintHandCursor = wantHand;
        }

        public static void ClearAllBlueprintHoverCursors(bool restoreBlueprintPointer = false)
        {
            if (_blueprintHoverOwners.Count == 0 && !_appliedBlueprintHandCursor) return;
            _blueprintHoverOwners.Clear();
            if (_appliedBlueprintHandCursor)
            {
                if (restoreBlueprintPointer && !IsModalActive() && IsBlueprintVisible())
                    ApplyCursorIndex(CursorMenuArrow);
                _appliedBlueprintHandCursor = false;
            }
        }

        public static void SetGlobalCursorIndex(int cursorIndex) => ApplyCursorIndex(cursorIndex);

        public static void SetModalCursorIndex(int cursorIndex)
        {
            _modalDesiredCursor = cursorIndex;
            ApplyCursorIndex(cursorIndex);
        }

        public static void ResetModalCursorIndex()
        {
            _modalDesiredCursor = CursorUiPointer;
        }

        public static void SetCustomCursorLock(bool locked)
        {
            try
            {
                if (CustomCursorRenderer.LockCursor != locked)
                    CustomCursorRenderer.LockCursor = locked;
                if (!locked && !CustomCursorRenderer.DrawCursor)
                    CustomCursorRenderer.DrawCursor = true;
            }
            catch { /* non-fatal */ }
        }

        public static FsmInt GetCachedNewCursorVar()
        {
            var gm = GridManager.Instance;
            IntPtr ptr = gm != null ? gm.Pointer : IntPtr.Zero;
            if (ptr != _cachedGridPtr)
            {
                _cachedGridPtr = ptr;
                _cachedNewCursorVar = null;
                _nextLookupRetryAt = 0f;
            }

            if (_cachedNewCursorVar != null) return _cachedNewCursorVar;
            if (Time.unscaledTime < _nextLookupRetryAt) return null;
            _nextLookupRetryAt = Time.unscaledTime + 2.0f;

            try
            {
                var fsm = GameSceneCache.GetGlobalManagerFsm();
                if (fsm != null && fsm.FsmVariables != null)
                    _cachedNewCursorVar = fsm.FsmVariables.FindFsmInt("NewCursor");
            }
            catch { /* non-fatal */ }

            return _cachedNewCursorVar;
        }

        public static void ApplyCursorIndex(int cursorIndex)
        {
            try
            {
                var v = GetCachedNewCursorVar();
                if (v != null) v.Value = cursorIndex;
            }
            catch { /* non-fatal */ }
        }
    }
}
