using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;

namespace ZeroEngine.Core
{
    /// <summary>
    /// Reference-counted per-EventSystem navigation-event lock shared across decoupled packages
    /// (such as ZeroEngine.UI text-input isolation and ZeroEngine.InputHints rebind capture).
    /// Prevents overlapping callers from overwriting each other's saved sendNavigationEvents flag
    /// and restores every tracked EventSystem cleanly on release or domain reload.
    /// </summary>
    public static class UINavigationEventLock
    {
        private sealed class LockState
        {
            public int Depth;
            public bool PreviousSendNavigationEvents;
        }

        private static readonly Dictionary<EventSystem, LockState> ActiveLocks = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            ReleaseAll();
        }

        public static bool IsLocked(EventSystem eventSystem) =>
            eventSystem && ActiveLocks.TryGetValue(eventSystem, out var state) && state.Depth > 0;

        public static IDisposable Acquire(EventSystem eventSystem)
        {
            if (!eventSystem) return EmptyLease.Instance;

            if (!ActiveLocks.TryGetValue(eventSystem, out var state))
            {
                state = new LockState();
                ActiveLocks[eventSystem] = state;
            }

            if (state.Depth++ == 0)
            {
                state.PreviousSendNavigationEvents = eventSystem.sendNavigationEvents;
                eventSystem.sendNavigationEvents = false;
            }

            return new Lease(eventSystem);
        }

        public static void ReleaseAll()
        {
            if (ActiveLocks.Count == 0) return;
            foreach (var pair in ActiveLocks)
            {
                if (pair.Key && pair.Value.Depth > 0)
                    pair.Key.sendNavigationEvents = pair.Value.PreviousSendNavigationEvents;
            }
            ActiveLocks.Clear();
        }

        private static void Release(EventSystem eventSystem)
        {
            if (ReferenceEquals(eventSystem, null)) return;
            if (!ActiveLocks.TryGetValue(eventSystem, out var state)) return;

            if (--state.Depth > 0) return;
            ActiveLocks.Remove(eventSystem);
            if (eventSystem)
                eventSystem.sendNavigationEvents = state.PreviousSendNavigationEvents;
        }

        private sealed class EmptyLease : IDisposable
        {
            public static readonly EmptyLease Instance = new();
            public void Dispose() { }
        }

        private sealed class Lease : IDisposable
        {
            private EventSystem target;

            public Lease(EventSystem target) => this.target = target;

            public void Dispose()
            {
                var es = target;
                target = null;
                if (!ReferenceEquals(es, null))
                    Release(es);
            }
        }
    }
}
