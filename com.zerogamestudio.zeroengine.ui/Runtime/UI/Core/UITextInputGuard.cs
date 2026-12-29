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
    /// Classifies how a text input edit or submission action ended across desktop, IME, and mobile touch keyboards.
    /// </summary>
    public enum TextInputEndReason : byte
    {
        SubmitKey = 0,
        KeyboardDone = 1,
        KeyboardCanceled = 2,
        LostFocus = 3
    }

    /// <summary>
    /// Stateful per-field submission guard that suppresses accidental chat/form submissions during IME candidate
    /// composition (including the IME commit frame) and deduplicates mobile soft-keyboard Done/LostFocus/Canceled
    /// callback bursts. Engine-free frame/time overloads allow deterministic EditMode unit testing.
    /// </summary>
    public sealed class TextInputSubmitGuard
    {
        private readonly double mobileDedupWindowSeconds;
        private bool isComposing;
        private int lastComposingFrame = -1;
        private int lastImeCommitFrame = -1;
        private bool sessionCanceled;
        private bool mobileDoneConsumedInSession;
        private bool hasLastSubmit;
        private int lastSubmitFrame = -1;
        private double lastSubmitTimeSeconds;
        private TextInputEndReason lastSubmitReason;

        public TextInputSubmitGuard(double mobileDedupWindowSeconds = 0.25)
        {
            this.mobileDedupWindowSeconds = mobileDedupWindowSeconds >= 0.0 && !double.IsNaN(mobileDedupWindowSeconds)
                ? mobileDedupWindowSeconds
                : 0.25;
        }

        public bool IsComposing => isComposing;
        public int LastImeCommitFrame => lastImeCommitFrame;
        public bool IsSessionCanceled => sessionCanceled;

        /// <summary>Marks the beginning of a new focus/edit session on the input field.</summary>
        public void BeginEditSession()
        {
            sessionCanceled = false;
            mobileDoneConsumedInSession = false;
        }

        /// <summary>Resets all IME composition and submission deduplication state.</summary>
        public void Reset()
        {
            isComposing = false;
            lastComposingFrame = -1;
            lastImeCommitFrame = -1;
            sessionCanceled = false;
            mobileDoneConsumedInSession = false;
            hasLastSubmit = false;
            lastSubmitFrame = -1;
            lastSubmitTimeSeconds = 0.0;
            lastSubmitReason = TextInputEndReason.SubmitKey;
        }

        /// <summary>Observes the live IME composition string from the active EventSystem/Input source.</summary>
        public void ObserveComposition(EventSystem eventSystem = null)
        {
            ObserveComposition(UITextInputGuard.GetCompositionString(eventSystem), Time.frameCount);
        }

        /// <summary>
        /// Observes <paramref name="compositionString"/> at <paramref name="frameCount"/>.
        /// Transitions from non-empty to empty record <see cref="LastImeCommitFrame"/> so the commit frame's
        /// Enter/Submit event does not prematurely submit the text field.
        /// </summary>
        public void ObserveComposition(string compositionString, int frameCount)
        {
            bool nowComposing = !string.IsNullOrEmpty(compositionString);
            if (isComposing && !nowComposing)
                lastImeCommitFrame = frameCount;

            if (nowComposing)
                lastComposingFrame = frameCount;

            isComposing = nowComposing;
        }

        /// <summary>Returns true if a submit at <paramref name="frameCount"/> must be suppressed due to active or just-committed IME composition.</summary>
        public bool ShouldSuppressSubmitForIme(int frameCount, string currentComposition = null)
        {
            if (currentComposition != null)
                ObserveComposition(currentComposition, frameCount);

            if (isComposing)
                return true;

            if (lastImeCommitFrame >= 0 && frameCount <= lastImeCommitFrame)
                return true;

            if (lastComposingFrame >= 0 && frameCount == lastComposingFrame)
                return true;

            return false;
        }

        /// <summary>Returns true if a submit on the current Unity frame must be suppressed due to IME composition.</summary>
        public bool ShouldSuppressSubmitForIme(EventSystem eventSystem = null)
        {
            return ShouldSuppressSubmitForIme(Time.frameCount, UITextInputGuard.GetCompositionString(eventSystem));
        }

        /// <summary>Maps a Unity <see cref="TouchScreenKeyboard.Status"/> to <see cref="TextInputEndReason"/>.</summary>
        public static TextInputEndReason FromTouchScreenKeyboardStatus(TouchScreenKeyboard.Status status)
        {
            switch (status)
            {
                case TouchScreenKeyboard.Status.Done:
                    return TextInputEndReason.KeyboardDone;
                case TouchScreenKeyboard.Status.Canceled:
                    return TextInputEndReason.KeyboardCanceled;
                case TouchScreenKeyboard.Status.LostFocus:
                default:
                    return TextInputEndReason.LostFocus;
            }
        }

        /// <summary>
        /// Evaluates whether an edit-end/submit event should trigger a single submission using live Unity timing and IME state.
        /// </summary>
        public bool TryConsumeSubmit(TextInputEndReason reason, EventSystem eventSystem = null)
        {
            return TryConsumeSubmit(
                reason,
                Time.frameCount,
                Time.unscaledTimeAsDouble,
                UITextInputGuard.GetCompositionString(eventSystem));
        }

        /// <summary>
        /// Deterministic evaluation of whether a submit should be accepted:
        /// - Suppresses active IME composition and the IME commit frame.
        /// - Suppresses <see cref="TextInputEndReason.KeyboardCanceled"/> and any trailing events in the same canceled session.
        /// - Suppresses <see cref="TextInputEndReason.LostFocus"/>.
        /// - Deduplicates duplicate same-frame callbacks and mobile Done+SubmitKey pairs within the configured dedup window.
        /// </summary>
        public bool TryConsumeSubmit(
            TextInputEndReason reason,
            int frameCount,
            double monotonicSeconds,
            string currentComposition = null)
        {
            if (currentComposition != null)
                ObserveComposition(currentComposition, frameCount);

            if (reason == TextInputEndReason.KeyboardCanceled)
            {
                sessionCanceled = true;
                return false;
            }

            if (sessionCanceled)
                return false;

            if (reason == TextInputEndReason.LostFocus)
                return false;

            if (ShouldSuppressSubmitForIme(frameCount))
                return false;

            if (reason == TextInputEndReason.KeyboardDone && mobileDoneConsumedInSession)
                return false;

            if (hasLastSubmit)
            {
                if (frameCount == lastSubmitFrame)
                    return false;

                if (lastSubmitReason != reason)
                {
                    double elapsed = monotonicSeconds - lastSubmitTimeSeconds;
                    if (frameCount <= lastSubmitFrame + 1 || (elapsed >= 0.0 && elapsed <= mobileDedupWindowSeconds))
                        return false;
                }
            }

            hasLastSubmit = true;
            lastSubmitFrame = frameCount;
            lastSubmitTimeSeconds = monotonicSeconds;
            lastSubmitReason = reason;
            if (reason == TextInputEndReason.KeyboardDone)
                mobileDoneConsumedInSession = true;

            return true;
        }
    }

    /// <summary>
    /// Automatically pauses EventSystem directional/submit navigation while any editable text input field
    /// (TMP_InputField or legacy InputField) is selected or focused, supports ref-counted owner-scoped holds
    /// so coexisting panels (such as lobby + chat) never steal each other's lock, and provides static checks
    /// for host keyboard shortcut handlers and IME composition state.
    /// </summary>
    public static class UITextInputGuard
    {
        private sealed class ScopeLease : IDisposable
        {
            private EventSystem target;
            private readonly object owner;
            private IDisposable navigationLock;
            private bool disposed;

            public ScopeLease(EventSystem target, object owner, IDisposable navigationLock)
            {
                this.target = target;
                this.owner = owner;
                this.navigationLock = navigationLock;
            }

            public object Owner => owner;
            public bool IsDisposed => disposed;

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;

                var es = target;
                target = null;

                var navLock = navigationLock;
                navigationLock = null;

                if (!ReferenceEquals(es, null) && States.TryGetValue(es, out var state))
                {
                    state.Scopes.Remove(this);
                    if (!es && state.NavigationLock == null && state.Scopes.Count == 0)
                        States.Remove(es);
                }

                navLock?.Dispose();
            }

            internal void DisposeWithoutListRemove()
            {
                if (disposed) return;
                disposed = true;
                target = null;
                var navLock = navigationLock;
                navigationLock = null;
                navLock?.Dispose();
            }
        }

        private sealed class EmptyScopeLease : IDisposable
        {
            public static readonly EmptyScopeLease Instance = new EmptyScopeLease();
            public void Dispose() { }
        }

        private sealed class IsolationState
        {
            public IDisposable NavigationLock;
            public bool RequireFocusForNavigation;
            public readonly List<ScopeLease> Scopes = new List<ScopeLease>();

            public void DisposeAllScopes()
            {
                for (int i = Scopes.Count - 1; i >= 0; i--)
                    Scopes[i].DisposeWithoutListRemove();
                Scopes.Clear();
            }

            public void DisposeScopesForOwner(object owner)
            {
                for (int i = Scopes.Count - 1; i >= 0; i--)
                {
                    if (ReferenceEquals(Scopes[i].Owner, owner))
                    {
                        var lease = Scopes[i];
                        Scopes.RemoveAt(i);
                        lease.DisposeWithoutListRemove();
                    }
                }
            }

            public bool HasScopeForOwner(object owner)
            {
                for (int i = 0; i < Scopes.Count; i++)
                {
                    if (ReferenceEquals(Scopes[i].Owner, owner) && !Scopes[i].IsDisposed)
                        return true;
                }
                return false;
            }
        }

        private static readonly Dictionary<EventSystem, IsolationState> States = new Dictionary<EventSystem, IsolationState>();
        private static bool GlobalRequireFocusForNavigation;

        /// <summary>
        /// Optional IME composition-string hook for InputSystem-only projects where legacy <see cref="Input.compositionString"/>
        /// is unavailable. Checked before EventSystem/legacy fallbacks and cleared on domain reload.
        /// </summary>
        public static Func<EventSystem, string> CompositionStringProvider { get; set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            foreach (var state in States.Values)
            {
                state.NavigationLock?.Dispose();
                state.NavigationLock = null;
                state.DisposeAllScopes();
            }
            States.Clear();
            GlobalRequireFocusForNavigation = false;
            CompositionStringProvider = null;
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
            using (UnityEngine.Pool.ListPool<EventSystem>.Get(out var dead))
            {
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
                        stale.DisposeAllScopes();
                        States.Remove(key);
                    }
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
        /// Acquires a reference-counted, owner-scoped text-input navigation hold on <paramref name="eventSystem"/>.
        /// Disposing the returned lease or calling <see cref="Release(EventSystem, object)"/> only releases that owner's
        /// hold and will never unlock navigation while another owner's scope or an active text sync lock remains held.
        /// </summary>
        public static IDisposable AcquireTextInputScope(EventSystem eventSystem = null, object owner = null)
        {
            var es = eventSystem ? eventSystem : EventSystem.current;
            if (!es) return EmptyScopeLease.Instance;

            var state = GetOrCreateState(es);
            object resolvedOwner = owner ?? new object();
            var navLock = UINavigationEventLock.Acquire(es);
            var lease = new ScopeLease(es, resolvedOwner, navLock);
            state.Scopes.Add(lease);
            return lease;
        }

        /// <summary>Returns the number of active owner-scoped text input holds on <paramref name="eventSystem"/>.</summary>
        public static int GetActiveScopeCount(EventSystem eventSystem = null)
        {
            var es = eventSystem ? eventSystem : EventSystem.current;
            if (!es || !States.TryGetValue(es, out var state)) return 0;
            return state.Scopes.Count;
        }

        /// <summary>Returns true if this guard currently holds either the sync lock or any owner-scoped lease on <paramref name="eventSystem"/>.</summary>
        public static bool IsNavigationLockedByGuard(EventSystem eventSystem = null)
        {
            var es = eventSystem ? eventSystem : EventSystem.current;
            if (!es || !States.TryGetValue(es, out var state)) return false;
            return state.NavigationLock != null || state.Scopes.Count > 0;
        }

        /// <summary>
        /// Returns the active IME composition string from <see cref="CompositionStringProvider"/> (if set),
        /// the EventSystem's input module, or legacy <see cref="Input.compositionString"/>, or <see cref="string.Empty"/> if unavailable.
        /// </summary>
        public static string GetCompositionString(EventSystem eventSystem = null)
        {
            var es = eventSystem ? eventSystem : EventSystem.current;
            var provider = CompositionStringProvider;
            if (provider != null)
                return provider(es) ?? string.Empty;

            try
            {
                var module = es ? es.currentInputModule : null;
                if (!module && es) module = es.GetComponent<BaseInputModule>();
                var source = module ? module.input : null;
                if (source && source.isActiveAndEnabled)
                    return source.compositionString ?? string.Empty;

                return Input.compositionString ?? string.Empty;
            }
            catch (InvalidOperationException)
            {
                return string.Empty;
            }
        }

        /// <summary>Returns true while an IME composition string is currently active.</summary>
        public static bool IsComposingIme(EventSystem eventSystem = null)
        {
            return !string.IsNullOrEmpty(GetCompositionString(eventSystem));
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
        /// Never overwrites external navigation holds (such as rebind capture) or owner-scoped holds when not editing text.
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
            return state.Scopes.Count > 0;
        }

        /// <summary>
        /// Owner-scoped variant of <see cref="SyncEventSystemNavigation(EventSystem)"/> for coexisting binders
        /// sharing one <see cref="EventSystem"/>. Acquires at most one scope per <paramref name="owner"/> while
        /// isolating and releases only <paramref name="owner"/>'s hold on blur.
        /// </summary>
        public static bool SyncEventSystemNavigation(EventSystem eventSystem, object owner)
        {
            if (owner == null)
                return SyncEventSystemNavigation(eventSystem);

            var es = eventSystem ? eventSystem : EventSystem.current;
            if (!es) return false;

            var state = GetOrCreateState(es);
            bool shouldIsolate = state.RequireFocusForNavigation
                ? IsFocusedTextInput(es.currentSelectedGameObject)
                : IsEditableTextInput(es.currentSelectedGameObject);
            if (shouldIsolate)
            {
                if (!state.HasScopeForOwner(owner))
                    AcquireTextInputScope(es, owner);
                return true;
            }

            state.DisposeScopesForOwner(owner);
            return state.NavigationLock != null || state.Scopes.Count > 0;
        }

        /// <summary>
        /// Restores the legacy unowned text-sync navigation hold if held on <paramref name="eventSystem"/>.
        /// Active owner-scoped holds acquired via <see cref="AcquireTextInputScope"/> are preserved so unbinding
        /// one panel never steals another active panel's lock.
        /// </summary>
        public static void Release(EventSystem eventSystem)
        {
            if (ReferenceEquals(eventSystem, null)) return;
            if (States.TryGetValue(eventSystem, out var state))
            {
                var lease = state.NavigationLock;
                state.NavigationLock = null;
                lease?.Dispose();
                if (!eventSystem && state.Scopes.Count == 0)
                    States.Remove(eventSystem);
            }
        }

        /// <summary>
        /// Releases all text-input scopes owned by <paramref name="owner"/> on <paramref name="eventSystem"/>
        /// without disturbing holds owned by other binders or the legacy sync lock.
        /// </summary>
        public static void Release(EventSystem eventSystem, object owner)
        {
            if (owner == null)
            {
                Release(eventSystem);
                return;
            }

            if (ReferenceEquals(eventSystem, null)) return;
            if (States.TryGetValue(eventSystem, out var state))
            {
                state.DisposeScopesForOwner(owner);
                if (!eventSystem && state.NavigationLock == null && state.Scopes.Count == 0)
                    States.Remove(eventSystem);
            }
        }
    }
}
