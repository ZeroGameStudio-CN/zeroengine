using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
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
            public bool Isolated;
            public bool PreviousSendNavigationEvents;
            public bool RequireFocusForNavigation;
        }

        private static readonly ConditionalWeakTable<EventSystem, IsolationState>.CreateValueCallback CreateState =
            static _ => new IsolationState();

        private static ConditionalWeakTable<EventSystem, IsolationState> states = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            states = new ConditionalWeakTable<EventSystem, IsolationState>();
        }

        /// <summary>
        /// When enabled (for example in gamepad navigation mode), highlighting an unfocused input field
        /// preserves EventSystem directional navigation until the field actually enters focused text entry.
        /// </summary>
        public static void SetRequireFocusForNavigation(EventSystem eventSystem, bool requireFocus)
        {
            var es = eventSystem ? eventSystem : EventSystem.current;
            if (!es) return;
            states.GetValue(es, CreateState).RequireFocusForNavigation = requireFocus;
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

            var state = states.GetValue(es, CreateState);
            bool shouldIsolate = state.RequireFocusForNavigation
                ? IsFocusedTextInput(es.currentSelectedGameObject)
                : IsEditableTextInput(es.currentSelectedGameObject);
            if (shouldIsolate)
            {
                if (!state.Isolated)
                {
                    state.PreviousSendNavigationEvents = es.sendNavigationEvents;
                    state.Isolated = true;
                    es.sendNavigationEvents = false;
                }
                return true;
            }

            if (state.Isolated)
            {
                state.Isolated = false;
                es.sendNavigationEvents = state.PreviousSendNavigationEvents;
            }
            return false;
        }

        /// <summary>Restores EventSystem.sendNavigationEvents if currently isolated by this guard.</summary>
        public static void Release(EventSystem eventSystem)
        {
            if (!eventSystem) return;
            if (states.TryGetValue(eventSystem, out var state) && state.Isolated)
            {
                state.Isolated = false;
                eventSystem.sendNavigationEvents = state.PreviousSendNavigationEvents;
            }
        }
    }
}
