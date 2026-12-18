using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using ZeroEngine.Core;
#if TEXTMESHPRO_ENABLED
using TMPro;
#endif

namespace ZeroEngine.UI
{
    /// <summary>
    /// Automatically pauses EventSystem directional/submit navigation while any editable text input field
    /// (TMP_InputField or legacy InputField) is selected or focused, and provides a single static check
    /// for host keyboard shortcut handlers (including externally hosted canvases).
    /// </summary>
    public static class UITextInputGuard
    {
        private sealed class IsolationState
        {
            public IDisposable NavigationLock;
            public bool RequireFocusForNavigation;
        }

        private static readonly Dictionary<EventSystem, IsolationState> States = new();
        private static bool GlobalRequireFocusForNavigation;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            foreach (var state in States.Values)
            {
                state.NavigationLock?.Dispose();
                state.NavigationLock = null;
            }
            States.Clear();
            GlobalRequireFocusForNavigation = false;
        }

        private static IsolationState GetOrCreateState(EventSystem es)
        {
            if (States.Count > 1)
                PruneDeadEventSystems(es);

            if (!States.TryGetValue(es, out var state))
            {
                state = new IsolationState { RequireFocusForNavigation = GlobalRequireFocusForNavigation };
                States[es] = state;
            }
            return state;
        }

        private static void PruneDeadEventSystems(EventSystem keep)
        {
            using var lease = UnityEngine.Pool.ListPool<EventSystem>.Get(out var dead);
            foreach (var pair in States)
            {
                if (!pair.Key && !ReferenceEquals(pair.Key, keep))
                    dead.Add(pair.Key);
            }
            for (int i = 0; i < dead.Count; i++)
            {
                var key = dead[i];
                if (States.TryGetValue(key, out var stale))
                {
                    stale.NavigationLock?.Dispose();
                    stale.NavigationLock = null;
                    States.Remove(key);
                }
            }
        }

        /// <summary>
        /// When enabled (for example in gamepad navigation mode), highlighting an unfocused input field
        /// preserves EventSystem directional navigation until the field actually enters focused text entry.
        /// </summary>
        public static void SetRequireFocusForNavigation(EventSystem eventSystem, bool requireFocus)
        {
            if (!eventSystem)
                GlobalRequireFocusForNavigation = requireFocus;

            var es = eventSystem ? eventSystem : EventSystem.current;
            if (!es) return;

            var state = GetOrCreateState(es);
            if (state.RequireFocusForNavigation == requireFocus) return;
            state.RequireFocusForNavigation = requireFocus;
            if (state.NavigationLock != null)
                SyncEventSystemNavigation(es);
        }

        /// <summary>Returns whether highlighting an unfocused text field currently preserves directional navigation.</summary>
        public static bool GetRequireFocusForNavigation(EventSystem eventSystem = null)
        {
            var es = eventSystem ? eventSystem : EventSystem.current;
            if (es && States.TryGetValue(es, out var state))
                return state.RequireFocusForNavigation;
            return GlobalRequireFocusForNavigation;
        }

        /// <summary>
        /// Returns true when the EventSystem's currently selected object is an active, interactable,
        /// editable text field (protecting both focused editing and the first IME keystroke on selection).
        /// </summary>
        public static bool IsEditingTextInput(EventSystem eventSystem = null)
        {
            var es = eventSystem ? eventSystem : EventSystem.current;
            if (!es) return false;
            return IsEditableTextInput(es.currentSelectedGameObject);
        }

        public static bool IsEditableTextInput(GameObject target)
        {
            if (!target || !target.activeInHierarchy) return false;

            if (target.TryGetComponent<InputField>(out var legacy) &&
                legacy.isActiveAndEnabled && legacy.IsInteractable() && !legacy.readOnly)
                return true;

#if TEXTMESHPRO_ENABLED
            if (target.TryGetComponent<TMP_InputField>(out var tmp) &&
                tmp.isActiveAndEnabled && tmp.IsInteractable() && !tmp.readOnly)
                return true;
#endif
            return false;
        }

        public static bool IsFocusedTextInput(GameObject target)
        {
            if (!target || !target.activeInHierarchy) return false;

            if (target.TryGetComponent<InputField>(out var legacy) &&
                legacy.isActiveAndEnabled && legacy.IsInteractable() && !legacy.readOnly && legacy.isFocused)
                return true;

#if TEXTMESHPRO_ENABLED
            if (target.TryGetComponent<TMP_InputField>(out var tmp) &&
                tmp.isActiveAndEnabled && tmp.IsInteractable() && !tmp.readOnly && tmp.isFocused)
                return true;
#endif
            return false;
        }

        /// <summary>
        /// Synchronizes EventSystem.sendNavigationEvents with current text editing state.
        /// Never overwrites external navigation holds (such as rebind capture) when not editing text.
        /// </summary>
        public static bool SyncEventSystemNavigation(EventSystem eventSystem = null)
        {
            var es = eventSystem ? eventSystem : EventSystem.current;
            if (!es) return false;

            var state = GetOrCreateState(es);
            bool shouldIsolate = state.RequireFocusForNavigation
                ? IsFocusedTextInput(es.currentSelectedGameObject)
                : IsEditableTextInput(es.currentSelectedGameObject);
            if (shouldIsolate)
            {
                state.NavigationLock ??= UINavigationEventLock.Acquire(es);
                return true;
            }

            if (state.NavigationLock != null)
            {
                var lease = state.NavigationLock;
                state.NavigationLock = null;
                lease.Dispose();
            }
            return false;
        }

        /// <summary>Restores EventSystem.sendNavigationEvents if currently isolated by this guard.</summary>
        public static void Release(EventSystem eventSystem)
        {
            if (ReferenceEquals(eventSystem, null)) return;
            if (States.TryGetValue(eventSystem, out var state))
            {
                var lease = state.NavigationLock;
                state.NavigationLock = null;
                lease?.Dispose();
                if (!eventSystem)
                    States.Remove(eventSystem);
            }
        }
    }
}
