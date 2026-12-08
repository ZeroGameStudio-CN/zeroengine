using System;

namespace ZeroEngine.FSM
{
    /// <summary>The result of an attempt to apply a resolved transition on the host's simulation step.</summary>
    public enum StateTransitionStatus
    {
        InvalidTarget,
        Blocked,
        Deferred,
        Entered,
        LimitReached
    }

    /// <summary>When a lifecycle callback requests a transition, preserve the host's dispatch contract.</summary>
    public enum NestedTransitionMode { DeferLatest, Immediate }

    public readonly struct StateTransitionReceipt
    {
        internal StateTransitionReceipt(StateTransitionStatus status, long enteredExecutionId, long currentExecutionId)
        {
            Status = status;
            EnteredExecutionId = enteredExecutionId;
            CurrentExecutionId = currentExecutionId;
        }

        public StateTransitionStatus Status { get; }
        /// <summary>The execution started by this call. Zero means this call did not enter a state.</summary>
        public long EnteredExecutionId { get; }
        /// <summary>The entered execution at return time, which can differ after a reentrant transition.</summary>
        public long CurrentExecutionId { get; }
    }

    /// <summary>Domain hooks for a state transition already authorized by the caller's request policy.</summary>
    public interface IStateTransitionHost<TState> where TState : class
    {
        bool IsTransitionBlocked(TState current);
        void ExitState(TState state);
        void EnterState(TState state, bool reentry);
        void OnStateSettled(TState state);
        void OnTransitionLimitReached(int limit);
    }

    /// <summary>Cleans up resources acquired by an entry that threw before its execution was committed.</summary>
    public interface IStateTransitionEntryFailureHost<TState> where TState : class
    {
        void OnStateEntryFailed(TState state);
    }

    /// <summary>
    /// Applies transitions synchronously on the host's simulation thread. Each entered state instance gets a new
    /// execution ID. By default, the last request made inside a lifecycle callback is applied after it returns.
    /// </summary>
    public sealed class StateTransitionPump<TState> where TState : class
    {
        public const int DefaultTransitionLimit = 64;
        private readonly IStateTransitionHost<TState> _host;
        private readonly Func<TState, bool> _authorize;
        private readonly NestedTransitionMode _nestedTransitions;
        private readonly int _transitionLimit;
        private PendingTransition _pending;
        private bool _isChangingState;
        private bool _cleaningFailedEntry;
        private bool _limitReached;
        private int _remainingAttempts;
        private long _lastExecutionId;

        public StateTransitionPump(IStateTransitionHost<TState> host, int transitionLimit = DefaultTransitionLimit)
            : this(host, transitionLimit, null) { }

        public StateTransitionPump(IStateTransitionHost<TState> host, NestedTransitionMode nestedTransitions,
            int transitionLimit = DefaultTransitionLimit, Func<TState, bool> authorize = null)
            : this(host, transitionLimit, authorize)
        {
            if (nestedTransitions != NestedTransitionMode.DeferLatest && nestedTransitions != NestedTransitionMode.Immediate)
                throw new ArgumentOutOfRangeException(nameof(nestedTransitions));
            _nestedTransitions = nestedTransitions;
        }

        public StateTransitionPump(IStateTransitionHost<TState> host, int transitionLimit, Func<TState, bool> authorize)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _authorize = authorize;
            if (transitionLimit < 1) throw new ArgumentOutOfRangeException(nameof(transitionLimit));
            _transitionLimit = transitionLimit;
        }

        public TState CurrentState { get; private set; }
        public bool IsEnteringCurrentState { get; private set; }
        public long CurrentExecutionId { get; private set; }

        public StateTransitionReceipt ChangeState(TState target) => ChangeState(target, null);

        /// <summary>Exposes provisional entry and the committed execution of this exact request.</summary>
        public StateTransitionReceipt ChangeState(TState target, Action<TState, long> onEntered,
            Action<TState> onEntering = null)
        {
            if (target == null)
                return new StateTransitionReceipt(StateTransitionStatus.InvalidTarget, 0, CurrentExecutionId);
            if (_cleaningFailedEntry || IsCurrentStateBlocked())
                return new StateTransitionReceipt(StateTransitionStatus.Blocked, 0, CurrentExecutionId);

            var next = new PendingTransition(target, onEntered, onEntering);
            if (_nestedTransitions == NestedTransitionMode.Immediate)
                return ChangeImmediately(next);
            if (_isChangingState)
            {
                if (_remainingAttempts == 0)
                {
                    _limitReached = true;
                    return new StateTransitionReceipt(StateTransitionStatus.LimitReached, 0, CurrentExecutionId);
                }

                _pending = next;
                return new StateTransitionReceipt(StateTransitionStatus.Deferred, 0, CurrentExecutionId);
            }

            _isChangingState = true;
            _remainingAttempts = _transitionLimit;
            _limitReached = false;
            try
            {
                long firstEntry = 0;
                bool needsSettling = false;
                bool limitReported = false;
                do
                {
                    _remainingAttempts--;
                    if (_authorize?.Invoke(next.Target) != false)
                    {
                        long executionId = Enter(next);
                        if (firstEntry == 0) firstEntry = executionId;
                        next.OnEntered?.Invoke(next.Target, executionId);
                        needsSettling = true;
                    }

                    if (TakePending(out next)) continue;
                    ReportLimit(ref limitReported);
                    if (needsSettling)
                    {
                        needsSettling = false;
                        _host.OnStateSettled(CurrentState);
                        if (TakePending(out next)) continue;
                        ReportLimit(ref limitReported);
                    }

                    break;
                } while (true);

                var status = _limitReached ? StateTransitionStatus.LimitReached
                    : firstEntry > 0 ? StateTransitionStatus.Entered : StateTransitionStatus.Blocked;
                return new StateTransitionReceipt(status, firstEntry, CurrentExecutionId);
            }
            finally
            {
                _pending = default;
                _isChangingState = false;
            }
        }

        private bool IsCurrentStateBlocked() =>
            CurrentState != null && _host.IsTransitionBlocked(CurrentState);

        private StateTransitionReceipt ChangeImmediately(PendingTransition next)
        {
            bool outermost = !_isChangingState;
            if (outermost)
            {
                _isChangingState = true;
                _remainingAttempts = _transitionLimit;
                _limitReached = false;
            }
            try
            {
                if (_remainingAttempts == 0)
                {
                    if (!_limitReached)
                    {
                        _limitReached = true;
                        _host.OnTransitionLimitReached(_transitionLimit);
                    }
                    return new StateTransitionReceipt(StateTransitionStatus.LimitReached, 0, CurrentExecutionId);
                }
                _remainingAttempts--;
                if (_authorize?.Invoke(next.Target) == false)
                    return new StateTransitionReceipt(StateTransitionStatus.Blocked, 0, CurrentExecutionId);

                long id = Enter(next);
                next.OnEntered?.Invoke(next.Target, id);
                if (CurrentExecutionId == id) _host.OnStateSettled(next.Target);
                var status = _limitReached ? StateTransitionStatus.LimitReached : StateTransitionStatus.Entered;
                return new StateTransitionReceipt(status, id, CurrentExecutionId);
            }
            finally
            {
                if (outermost) _isChangingState = false;
            }
        }

        private bool TakePending(out PendingTransition next)
        {
            next = _pending;
            _pending = default;
            return next.Target != null && !IsCurrentStateBlocked();
        }

        private void ReportLimit(ref bool reported)
        {
            if (!_limitReached || reported) return;
            reported = true;
            _host.OnTransitionLimitReached(_transitionLimit);
        }

        private long Enter(PendingTransition transition)
        {
            var target = transition.Target;
            bool reentry = ReferenceEquals(CurrentState, target);
            if (CurrentState != null) _host.ExitState(CurrentState);

            long executionId = checked(++_lastExecutionId);
            CurrentState = target;
            CurrentExecutionId = 0;
            IsEnteringCurrentState = true;
            try
            {
                transition.OnEntering?.Invoke(target);
                _host.EnterState(target, reentry);
            }
            catch (Exception entryError)
            {
                // A synchronous nested request may already have exited this state and entered its successor.
                if (_lastExecutionId != executionId) throw;
                CurrentState = null;
                _cleaningFailedEntry = true;
                try
                {
                    if (_host is IStateTransitionEntryFailureHost<TState> cleanup)
                        cleanup.OnStateEntryFailed(target);
                }
                catch (Exception cleanupError)
                {
                    throw new AggregateException(entryError, cleanupError);
                }
                finally
                {
                    _cleaningFailedEntry = false;
                }
                throw;
            }
            finally
            {
                if (_lastExecutionId == executionId) IsEnteringCurrentState = false;
            }

            if (_lastExecutionId == executionId) CurrentExecutionId = executionId;
            return executionId;
        }

        private readonly struct PendingTransition
        {
            internal PendingTransition(TState target, Action<TState, long> onEntered, Action<TState> onEntering)
            {
                Target = target;
                OnEntered = onEntered;
                OnEntering = onEntering;
            }

            internal TState Target { get; }
            internal Action<TState, long> OnEntered { get; }
            internal Action<TState> OnEntering { get; }
        }
    }
}
