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
        LimitReached,
        Cancelled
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
    /// Supports deterministic <see cref="ResetCurrentState"/> cancellation, single-exit enforcement, and
    /// actual-transition ownership checks across nested callbacks.
    /// </summary>
    public sealed class StateTransitionPump<TState> where TState : class
    {
        private enum ExecutionPhase
        {
            Idle = 0,
            EnteringPreEnter = 1,
            Entering = 2,
            Committed = 3,
            Exiting = 4
        }

        public const int DefaultTransitionLimit = 64;
        private const int MaxNestedBlockCheckDepth = 16;
        private readonly IStateTransitionHost<TState> _host;
        private readonly Func<TState, bool> _authorize;
        private readonly NestedTransitionMode _nestedTransitions;
        private readonly int _transitionLimit;
        private PendingTransition _pending;
        private ulong _pendingWriteSeq;
        private int _pumpDepth;
        private int _blockCheckDepth;
        private bool _cleaningFailedEntry;
        private bool _limitReached;
        private int _remainingAttempts;
        private long _lastExecutionId;
        private long _activeExecutionId;
        private long _exitConsumedExecutionId;
        private long _lastOwnershipId;
        private long _activeOwnershipId;
        private uint _cancellationEpoch;
        private ExecutionPhase _executionPhase;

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

        /// <summary>
        /// Cancels any in-flight transition chain, discards pending deferred requests, clears the active state,
        /// and exits the previous state at most once when <paramref name="exitCurrentState"/> is true and the state
        /// had actually entered.
        /// </summary>
        public bool ResetCurrentState(bool exitCurrentState = true)
        {
            unchecked { _cancellationEpoch++; }
            _activeOwnershipId = checked(++_lastOwnershipId);
            ClearPending();

            if (CurrentState == null)
                return false;

            var oldState = CurrentState;
            long oldExecutionId = _activeExecutionId;
            var oldPhase = _executionPhase;

            CurrentState = null;
            CurrentExecutionId = 0;
            _activeExecutionId = 0;
            IsEnteringCurrentState = false;
            _executionPhase = ExecutionPhase.Idle;

            if (exitCurrentState &&
                oldPhase != ExecutionPhase.EnteringPreEnter &&
                oldPhase != ExecutionPhase.Exiting &&
                _exitConsumedExecutionId != oldExecutionId)
            {
                _exitConsumedExecutionId = oldExecutionId;
                _host.ExitState(oldState);
            }

            return true;
        }

        public StateTransitionReceipt ChangeState(TState target) => ChangeState(target, null);

        /// <summary>Exposes provisional entry and the committed execution of this exact request.</summary>
        public StateTransitionReceipt ChangeState(TState target, Action<TState, long> onEntered,
            Action<TState> onEntering = null)
        {
            if (target == null)
                return new StateTransitionReceipt(StateTransitionStatus.InvalidTarget, 0, CurrentExecutionId);
            if (_cleaningFailedEntry)
                return new StateTransitionReceipt(StateTransitionStatus.Blocked, 0, CurrentExecutionId);

            if (_nestedTransitions == NestedTransitionMode.Immediate)
                return ChangeImmediately(target, onEntered, onEntering);

            if (_pumpDepth > 0)
            {
                if (_remainingAttempts <= 0)
                {
                    _limitReached = true;
                    return new StateTransitionReceipt(StateTransitionStatus.LimitReached, 0, CurrentExecutionId);
                }

                uint nestedCancelEpoch = _cancellationEpoch;
                ulong preCheckPendingSeq = _pendingWriteSeq;
                if (_blockCheckDepth == 0)
                {
                    long preNestedOwnerId = _activeOwnershipId;
                    bool nestedBlocked = EvaluateCurrentStateBlockedGuarded();
                    if (_cancellationEpoch != nestedCancelEpoch)
                        return new StateTransitionReceipt(StateTransitionStatus.Cancelled, 0, CurrentExecutionId);
                    if (_activeOwnershipId != preNestedOwnerId || nestedBlocked || _cleaningFailedEntry)
                        return new StateTransitionReceipt(StateTransitionStatus.Blocked, 0, CurrentExecutionId);
                    if (_remainingAttempts <= 0)
                    {
                        _limitReached = true;
                        return new StateTransitionReceipt(StateTransitionStatus.LimitReached, 0, CurrentExecutionId);
                    }
                }

                // Preserve DeferLatest "last request wins": if a nested call inside IsTransitionBlocked
                // already wrote a newer pending target (or reset it), do not overwrite it with this older target.
                if (_pendingWriteSeq == preCheckPendingSeq)
                    SetPending(new PendingTransition(target, onEntered, onEntering, nestedCancelEpoch));
                return new StateTransitionReceipt(StateTransitionStatus.Deferred, 0, CurrentExecutionId);
            }

            _pumpDepth++;
            _remainingAttempts = _transitionLimit;
            _limitReached = false;
            uint originalCancelEpoch = _cancellationEpoch;
            uint activeCancelEpoch = originalCancelEpoch;
            bool originalCancelled = false;
            bool limitReported = false;

            try
            {
                long firstEntry = 0;
                bool isOriginalRequest = true;
                bool needsSettling = false;
                PendingTransition next;

                long preEntryOwnerId = _activeOwnershipId;
                bool entryBlocked = EvaluateCurrentStateBlockedGuarded();
                if (_cancellationEpoch != activeCancelEpoch)
                {
                    originalCancelled = true;
                    if (!TryResumePostResetPending(ref activeCancelEpoch, ref limitReported, out next))
                    {
                        ReportLimit(ref limitReported);
                        return new StateTransitionReceipt(StateTransitionStatus.Cancelled, 0, CurrentExecutionId);
                    }
                    isOriginalRequest = false;
                }
                else if (_activeOwnershipId != preEntryOwnerId || entryBlocked || _cleaningFailedEntry)
                {
                    return new StateTransitionReceipt(StateTransitionStatus.Blocked, 0, CurrentExecutionId);
                }
                else
                {
                    next = new PendingTransition(target, onEntered, onEntering, originalCancelEpoch);
                }

                do
                {
                    if (_cancellationEpoch != activeCancelEpoch)
                    {
                        if (activeCancelEpoch == originalCancelEpoch) originalCancelled = true;
                        needsSettling = false;
                        isOriginalRequest = false;
                        if (TryResumePostResetPending(ref activeCancelEpoch, ref limitReported, out next))
                            continue;
                        ReportLimit(ref limitReported);
                        break;
                    }

                    if (_remainingAttempts <= 0)
                    {
                        _limitReached = true;
                        ReportLimit(ref limitReported);
                        break;
                    }

                    _remainingAttempts--;

                    long preAuthOwnerId = _activeOwnershipId;
                    bool authorized = _authorize == null || _authorize(next.Target);
                    if (_cancellationEpoch != activeCancelEpoch)
                    {
                        if (activeCancelEpoch == originalCancelEpoch) originalCancelled = true;
                        needsSettling = false;
                        isOriginalRequest = false;
                        if (TryResumePostResetPending(ref activeCancelEpoch, ref limitReported, out next))
                            continue;
                        ReportLimit(ref limitReported);
                        break;
                    }

                    if (authorized && _activeOwnershipId == preAuthOwnerId)
                    {
                        bool blocked = EvaluateCurrentStateBlockedGuarded();
                        if (_cancellationEpoch != activeCancelEpoch)
                        {
                            if (activeCancelEpoch == originalCancelEpoch) originalCancelled = true;
                            needsSettling = false;
                            isOriginalRequest = false;
                            if (TryResumePostResetPending(ref activeCancelEpoch, ref limitReported, out next))
                                continue;
                            ReportLimit(ref limitReported);
                            break;
                        }

                        if (_activeOwnershipId == preAuthOwnerId && !blocked)
                        {
                            // No external calls between final epoch/ownership verification above and acquiring ownership inside Enter.
                            Enter(next, activeCancelEpoch, out var enterStatus, out long executionId);
                            if (enterStatus == StateTransitionStatus.Cancelled || _cancellationEpoch != activeCancelEpoch)
                            {
                                if (activeCancelEpoch == originalCancelEpoch) originalCancelled = true;
                                needsSettling = false;
                                isOriginalRequest = false;
                                if (TryResumePostResetPending(ref activeCancelEpoch, ref limitReported, out next))
                                    continue;
                                ReportLimit(ref limitReported);
                                break;
                            }

                            if (enterStatus == StateTransitionStatus.Entered)
                            {
                                if (isOriginalRequest && firstEntry == 0 && !originalCancelled)
                                    firstEntry = executionId;
                                next.OnEntered?.Invoke(next.Target, executionId);
                                if (_cancellationEpoch != activeCancelEpoch)
                                {
                                    if (activeCancelEpoch == originalCancelEpoch) originalCancelled = true;
                                    needsSettling = false;
                                    isOriginalRequest = false;
                                    if (TryResumePostResetPending(ref activeCancelEpoch, ref limitReported, out next))
                                        continue;
                                    ReportLimit(ref limitReported);
                                    break;
                                }
                                needsSettling = true;
                            }
                        }
                    }

                    isOriginalRequest = false;

                    if (TryTakePending(activeCancelEpoch, out next, out bool pendingCancelled))
                        continue;
                    if (pendingCancelled)
                    {
                        if (activeCancelEpoch == originalCancelEpoch) originalCancelled = true;
                        needsSettling = false;
                        if (TryResumePostResetPending(ref activeCancelEpoch, ref limitReported, out next))
                            continue;
                        ReportLimit(ref limitReported);
                        break;
                    }

                    ReportLimit(ref limitReported);
                    if (_cancellationEpoch != activeCancelEpoch)
                    {
                        if (activeCancelEpoch == originalCancelEpoch) originalCancelled = true;
                        needsSettling = false;
                        if (TryResumePostResetPending(ref activeCancelEpoch, ref limitReported, out next))
                            continue;
                        ReportLimit(ref limitReported);
                        break;
                    }

                    if (needsSettling)
                    {
                        needsSettling = false;
                        if (CurrentState != null)
                            _host.OnStateSettled(CurrentState);

                        if (_cancellationEpoch != activeCancelEpoch)
                        {
                            if (activeCancelEpoch == originalCancelEpoch) originalCancelled = true;
                            if (TryResumePostResetPending(ref activeCancelEpoch, ref limitReported, out next))
                                continue;
                            ReportLimit(ref limitReported);
                            break;
                        }

                        if (TryTakePending(activeCancelEpoch, out next, out pendingCancelled))
                            continue;
                        if (pendingCancelled)
                        {
                            if (activeCancelEpoch == originalCancelEpoch) originalCancelled = true;
                            if (TryResumePostResetPending(ref activeCancelEpoch, ref limitReported, out next))
                                continue;
                            ReportLimit(ref limitReported);
                            break;
                        }

                        ReportLimit(ref limitReported);
                        if (_cancellationEpoch != activeCancelEpoch)
                        {
                            if (activeCancelEpoch == originalCancelEpoch) originalCancelled = true;
                            if (TryResumePostResetPending(ref activeCancelEpoch, ref limitReported, out next))
                                continue;
                            ReportLimit(ref limitReported);
                            break;
                        }
                    }

                    break;
                } while (true);

                if (originalCancelled || _cancellationEpoch != originalCancelEpoch)
                    return new StateTransitionReceipt(StateTransitionStatus.Cancelled, 0, CurrentExecutionId);

                var status = firstEntry > 0
                    ? (_limitReached ? StateTransitionStatus.LimitReached : StateTransitionStatus.Entered)
                    : StateTransitionStatus.Blocked;
                return new StateTransitionReceipt(status, firstEntry, CurrentExecutionId);
            }
            catch (Exception pumpError)
            {
                if (_limitReached && !limitReported)
                {
                    try
                    {
                        ReportLimit(ref limitReported);
                    }
                    catch (Exception limitError)
                    {
                        throw new AggregateException(pumpError, limitError);
                    }
                }
                throw;
            }
            finally
            {
                _pumpDepth--;
                if (_pumpDepth == 0)
                    ClearPending();
            }
        }

        private void SetPending(PendingTransition value)
        {
            _pending = value;
            unchecked { _pendingWriteSeq++; }
        }

        private void ClearPending()
        {
            _pending = default;
            unchecked { _pendingWriteSeq++; }
        }

        private bool IsCurrentStateBlocked() =>
            CurrentState != null && _host.IsTransitionBlocked(CurrentState);

        private bool EvaluateCurrentStateBlockedGuarded()
        {
            _blockCheckDepth++;
            try
            {
                return IsCurrentStateBlocked();
            }
            finally
            {
                _blockCheckDepth--;
            }
        }

        private StateTransitionReceipt ChangeImmediately(
            TState target,
            Action<TState, long> onEntered,
            Action<TState> onEntering)
        {
            bool outermost = _pumpDepth == 0;
            _pumpDepth++;
            if (outermost)
            {
                _remainingAttempts = _transitionLimit;
                _limitReached = false;
            }

            uint cancelEpoch = _cancellationEpoch;
            try
            {
                if (_remainingAttempts <= 0 || _blockCheckDepth >= MaxNestedBlockCheckDepth)
                {
                    if (!_limitReached)
                    {
                        _limitReached = true;
                        _host.OnTransitionLimitReached(_transitionLimit);
                    }
                    if (_cancellationEpoch != cancelEpoch)
                        return new StateTransitionReceipt(StateTransitionStatus.Cancelled, 0, CurrentExecutionId);
                    return new StateTransitionReceipt(StateTransitionStatus.LimitReached, 0, CurrentExecutionId);
                }

                _remainingAttempts--;

                long preEntryOwnerId = _activeOwnershipId;
                bool entryBlocked = EvaluateCurrentStateBlockedGuarded();
                if (_cancellationEpoch != cancelEpoch)
                    return new StateTransitionReceipt(StateTransitionStatus.Cancelled, 0, CurrentExecutionId);
                if (_activeOwnershipId != preEntryOwnerId || entryBlocked || _cleaningFailedEntry)
                    return new StateTransitionReceipt(StateTransitionStatus.Blocked, 0, CurrentExecutionId);

                var next = new PendingTransition(target, onEntered, onEntering, cancelEpoch);

                long preAuthOwnerId = _activeOwnershipId;
                bool authorized = _authorize == null || _authorize(next.Target);
                if (_cancellationEpoch != cancelEpoch)
                    return new StateTransitionReceipt(StateTransitionStatus.Cancelled, 0, CurrentExecutionId);
                if (!authorized || _activeOwnershipId != preAuthOwnerId)
                    return new StateTransitionReceipt(StateTransitionStatus.Blocked, 0, CurrentExecutionId);

                bool blocked = EvaluateCurrentStateBlockedGuarded();
                if (_cancellationEpoch != cancelEpoch)
                    return new StateTransitionReceipt(StateTransitionStatus.Cancelled, 0, CurrentExecutionId);
                if (_activeOwnershipId != preAuthOwnerId || blocked)
                    return new StateTransitionReceipt(StateTransitionStatus.Blocked, 0, CurrentExecutionId);

                // No external calls between final epoch/ownership check above and acquiring ownership inside Enter.
                Enter(next, cancelEpoch, out var enterStatus, out long id);
                if (enterStatus == StateTransitionStatus.Cancelled || _cancellationEpoch != cancelEpoch)
                    return new StateTransitionReceipt(StateTransitionStatus.Cancelled, 0, CurrentExecutionId);
                if (enterStatus != StateTransitionStatus.Entered)
                    return new StateTransitionReceipt(StateTransitionStatus.Blocked, 0, CurrentExecutionId);

                next.OnEntered?.Invoke(next.Target, id);
                if (_cancellationEpoch != cancelEpoch)
                    return new StateTransitionReceipt(StateTransitionStatus.Cancelled, 0, CurrentExecutionId);

                if (_activeExecutionId == id && CurrentExecutionId == id)
                {
                    _host.OnStateSettled(next.Target);
                    if (_cancellationEpoch != cancelEpoch)
                        return new StateTransitionReceipt(StateTransitionStatus.Cancelled, 0, CurrentExecutionId);
                }

                var status = _limitReached ? StateTransitionStatus.LimitReached : StateTransitionStatus.Entered;
                return new StateTransitionReceipt(status, id, CurrentExecutionId);
            }
            finally
            {
                _pumpDepth--;
            }
        }

        private bool TryResumePostResetPending(ref uint activeCancelEpoch, ref bool limitReported, out PendingTransition next)
        {
            next = default;
            if (_pumpDepth != 1 || _pending.Target == null || _pending.CancelEpoch != _cancellationEpoch)
                return false;

            if (_remainingAttempts <= 0)
            {
                ClearPending();
                _limitReached = true;
                ReportLimit(ref limitReported);
                return false;
            }

            activeCancelEpoch = _cancellationEpoch;
            return TryTakePending(activeCancelEpoch, out next, out _);
        }

        private bool TryTakePending(uint expectedCancelEpoch, out PendingTransition next, out bool cancelled)
        {
            cancelled = false;
            next = default;
            if (_pending.Target == null)
                return false;
            if (_pending.CancelEpoch != expectedCancelEpoch || _cancellationEpoch != expectedCancelEpoch)
            {
                if (_cancellationEpoch != expectedCancelEpoch)
                    cancelled = true;
                else
                    ClearPending();
                return false;
            }

            if (_remainingAttempts <= 0)
            {
                ClearPending();
                _limitReached = true;
                return false;
            }

            var candidate = _pending;
            ClearPending();

            long preCheckOwnerId = _activeOwnershipId;
            bool blocked = EvaluateCurrentStateBlockedGuarded();
            if (_cancellationEpoch != expectedCancelEpoch)
            {
                cancelled = true;
                return false;
            }

            if (_activeOwnershipId != preCheckOwnerId || blocked)
                return false;

            if (_remainingAttempts <= 0)
            {
                _limitReached = true;
                return false;
            }

            next = candidate;
            return true;
        }

        private void ReportLimit(ref bool reported)
        {
            if (!_limitReached || reported) return;
            reported = true;
            _host.OnTransitionLimitReached(_transitionLimit);
        }

        private void Enter(
            PendingTransition transition,
            uint cancelEpoch,
            out StateTransitionStatus status,
            out long enteredExecutionId)
        {
            long myOwnerId = checked(++_lastOwnershipId);
            _activeOwnershipId = myOwnerId;

            var target = transition.Target;
            bool reentry = ReferenceEquals(CurrentState, target);

            if (CurrentState != null &&
                _executionPhase != ExecutionPhase.EnteringPreEnter &&
                _executionPhase != ExecutionPhase.Exiting &&
                _exitConsumedExecutionId != _activeExecutionId)
            {
                var oldState = CurrentState;
                long oldExecutionId = _activeExecutionId;
                _executionPhase = ExecutionPhase.Exiting;
                _exitConsumedExecutionId = oldExecutionId;
                try
                {
                    _host.ExitState(oldState);
                }
                catch
                {
                    if (_cancellationEpoch == cancelEpoch &&
                        _activeOwnershipId == myOwnerId &&
                        _activeExecutionId == oldExecutionId)
                    {
                        CurrentState = null;
                        CurrentExecutionId = 0;
                        _activeExecutionId = 0;
                        IsEnteringCurrentState = false;
                        _executionPhase = ExecutionPhase.Idle;
                    }
                    throw;
                }
            }

            if (_cancellationEpoch != cancelEpoch)
            {
                status = StateTransitionStatus.Cancelled;
                enteredExecutionId = 0;
                return;
            }

            if (_activeOwnershipId != myOwnerId)
            {
                status = StateTransitionStatus.Blocked;
                enteredExecutionId = 0;
                return;
            }

            long executionId = checked(++_lastExecutionId);
            CurrentState = target;
            CurrentExecutionId = 0;
            _activeExecutionId = executionId;
            IsEnteringCurrentState = true;
            _executionPhase = ExecutionPhase.EnteringPreEnter;

            try
            {
                transition.OnEntering?.Invoke(target);

                if (_cancellationEpoch != cancelEpoch)
                {
                    status = StateTransitionStatus.Cancelled;
                    enteredExecutionId = 0;
                    return;
                }

                if (_activeOwnershipId != myOwnerId)
                {
                    status = StateTransitionStatus.Blocked;
                    enteredExecutionId = 0;
                    return;
                }

                _executionPhase = ExecutionPhase.Entering;
                _host.EnterState(target, reentry);
            }
            catch (Exception entryError)
            {
                if (_cancellationEpoch != cancelEpoch || _activeOwnershipId != myOwnerId || _activeExecutionId != executionId)
                    throw;

                CurrentState = null;
                CurrentExecutionId = 0;
                _activeExecutionId = 0;
                IsEnteringCurrentState = false;
                _executionPhase = ExecutionPhase.Idle;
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
                if (_cancellationEpoch == cancelEpoch && _activeOwnershipId == myOwnerId && _activeExecutionId == executionId)
                    IsEnteringCurrentState = false;
            }

            if (_cancellationEpoch != cancelEpoch)
            {
                status = StateTransitionStatus.Cancelled;
                enteredExecutionId = 0;
                return;
            }

            if (_activeExecutionId == executionId)
            {
                CurrentExecutionId = executionId;
                _executionPhase = ExecutionPhase.Committed;
            }

            status = StateTransitionStatus.Entered;
            enteredExecutionId = executionId;
        }

        private readonly struct PendingTransition
        {
            internal PendingTransition(TState target, Action<TState, long> onEntered, Action<TState> onEntering, uint cancelEpoch)
            {
                Target = target;
                OnEntered = onEntered;
                OnEntering = onEntering;
                CancelEpoch = cancelEpoch;
            }

            internal TState Target { get; }
            internal Action<TState, long> OnEntered { get; }
            internal Action<TState> OnEntering { get; }
            internal uint CancelEpoch { get; }
        }
    }
}
