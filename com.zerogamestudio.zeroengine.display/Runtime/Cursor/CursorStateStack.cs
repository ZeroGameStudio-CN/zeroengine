using System;
using System.Collections.Generic;

namespace ZeroEngine.Display
{
    /// <summary>
    /// Deterministic priority stack for semantic cursor states (Default / Hover / Aim / Grab / Pressed / Busy / Hidden)
    /// plus lifecycle suspension flags (focus loss, wallpaper mode, gamepad active).
    /// </summary>
    public sealed class CursorStateStack
    {
        private struct Entry
        {
            public string ScopeKey;
            public CursorSemanticState State;
            public int Priority;
            public int Sequence;
        }

        private readonly List<Entry> _entries = new List<Entry>();
        private int _nextSequence;
        private bool _focused = true;
        private bool _suspendedByWallpaper;
        private bool _hiddenByGamepad;

        public bool IsFocused => _focused;
        public bool IsSuspendedByWallpaper => _suspendedByWallpaper;
        public bool IsHiddenByGamepad => _hiddenByGamepad;
        public int ActiveOverrideCount => _entries.Count;

        public bool ShouldSuspendCustomCursor => !_focused || _suspendedByWallpaper;

        public CursorSemanticState ActiveState
        {
            get
            {
                if (_hiddenByGamepad)
                    return CursorSemanticState.Hidden;

                if (_entries.Count == 0)
                    return CursorSemanticState.Default;

                Entry best = _entries[0];
                for (int i = 1; i < _entries.Count; i++)
                {
                    Entry candidate = _entries[i];
                    if (candidate.Priority > best.Priority ||
                        (candidate.Priority == best.Priority && candidate.Sequence > best.Sequence))
                    {
                        best = candidate;
                    }
                }

                return best.State;
            }
        }

        /// <summary>
        /// Sets or updates a named scope override. Passing <see cref="CursorSemanticState.Default"/> clears the scope.
        /// </summary>
        public bool SetScopeState(string scopeKey, CursorSemanticState state, int priority = 0)
        {
            if (string.IsNullOrWhiteSpace(scopeKey))
                scopeKey = "__default__";

            CursorSemanticState before = ActiveState;
            if (state == CursorSemanticState.Default)
            {
                RemoveScopeInternal(scopeKey);
                return ActiveState != before;
            }

            int seq = ++_nextSequence;
            for (int i = 0; i < _entries.Count; i++)
            {
                if (string.Equals(_entries[i].ScopeKey, scopeKey, StringComparison.Ordinal))
                {
                    _entries[i] = new Entry
                    {
                        ScopeKey = scopeKey,
                        State = state,
                        Priority = priority,
                        Sequence = seq,
                    };
                    return ActiveState != before;
                }
            }

            _entries.Add(new Entry
            {
                ScopeKey = scopeKey,
                State = state,
                Priority = priority,
                Sequence = seq,
            });
            return ActiveState != before;
        }

        public bool ClearScope(string scopeKey)
        {
            if (string.IsNullOrWhiteSpace(scopeKey))
                return false;

            CursorSemanticState before = ActiveState;
            RemoveScopeInternal(scopeKey);
            return ActiveState != before;
        }

        public bool ClearAllScopes()
        {
            if (_entries.Count == 0)
                return false;

            CursorSemanticState before = ActiveState;
            _entries.Clear();
            return ActiveState != before;
        }

        public bool SetFocused(bool focused)
        {
            if (_focused == focused)
                return false;
            _focused = focused;
            return true;
        }

        public bool SetWallpaperSuspended(bool suspended)
        {
            if (_suspendedByWallpaper == suspended)
                return false;
            _suspendedByWallpaper = suspended;
            return true;
        }

        public bool SetHiddenByGamepad(bool hidden)
        {
            if (_hiddenByGamepad == hidden)
                return false;
            _hiddenByGamepad = hidden;
            return true;
        }

        private void RemoveScopeInternal(string scopeKey)
        {
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_entries[i].ScopeKey, scopeKey, StringComparison.Ordinal))
                    _entries.RemoveAt(i);
            }
        }
    }
}
