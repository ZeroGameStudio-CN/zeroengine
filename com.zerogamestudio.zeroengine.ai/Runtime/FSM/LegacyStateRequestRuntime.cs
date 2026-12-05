using System;
using System.Collections.Generic;

namespace ZeroEngine.FSM
{
    /// <summary>Legacy request policy with newest-on-tie selection, retained deferrals, and bounded repeat requests.</summary>
    public sealed class LegacyStateRequestRuntime<TStateId, TState>
        where TStateId : struct
        where TState : class
    {
        private static readonly EqualityComparer<TStateId> s_idComparer = EqualityComparer<TStateId>.Default;
        private readonly Func<TState, TStateId> _getStateId;

        private readonly struct Request
        {
            public Request(TStateId stateType, int priority, object source, long sequence, int enterCount)
            {
                StateType = stateType;
                Priority = priority;
                Source = source;
                Sequence = sequence;
                EnterCount = Math.Max(1, enterCount);
            }

            public TStateId StateType { get; }
            public int Priority { get; }
            public object Source { get; }
            public long Sequence { get; }
            public int EnterCount { get; }
        }

        public LegacyStateRequestRuntime(Func<TState, TStateId> getStateId) =>
            _getStateId = getStateId ?? throw new ArgumentNullException(nameof(getStateId));

        private readonly List<Request> pendingStateRequests = new();
        private readonly List<Request> stateRequestDrainBuffer = new();
        private long nextStateRequestSequence;
        private bool isDrainingStateRequests;
        private TStateId repeatedStateType;
        private int remainingRepeatedStateEntries;
        private bool hasActiveStateRequestSource;
        private TStateId activeStateRequestType;
        private object activeStateRequestSource;

        public bool Enqueue(TStateId stateType, int priority = 0, object source = null, int enterCount = 1)
        {
            if (source != null)
            {
                for (int i = pendingStateRequests.Count - 1; i >= 0; i--)
                {
                    var pendingRequest = pendingStateRequests[i];
                    if (s_idComparer.Equals(pendingRequest.StateType, stateType) && ReferenceEquals(pendingRequest.Source, source))
                        pendingStateRequests.RemoveAt(i);
                }
            }

            pendingStateRequests.Add(new Request(
                stateType,
                priority,
                source,
                ++nextStateRequestSequence,
                enterCount));
            return true;
        }

        public void ClearPendingStateRequests()
        {
            pendingStateRequests.Clear();
            stateRequestDrainBuffer.Clear();
        }

        public void ConfigureRepeatedState(TStateId stateType, int enterCount, object source)
        {
            repeatedStateType = stateType;
            remainingRepeatedStateEntries = Math.Max(1, enterCount) - 1;
            SetActiveStateRequestSource(stateType, source);
        }

        public void ClearRepeatedState()
        {
            remainingRepeatedStateEntries = 0;
        }

        public void ClearActiveStateRequestSource()
        {
            hasActiveStateRequestSource = false;
            activeStateRequestSource = null;
        }

        public void ClearAll()
        {
            ClearPendingStateRequests();
            ClearRepeatedState();
            ClearActiveStateRequestSource();
        }

        public bool IsCurrentStateRequestFromSource(TStateId stateType, object source, TState currentState)
        {
            return source != null
                   && hasActiveStateRequestSource
                   && s_idComparer.Equals(activeStateRequestType, stateType)
                   && currentState != null
                   && s_idComparer.Equals(_getStateId(currentState), stateType)
                   && ReferenceEquals(activeStateRequestSource, source);
        }

        public bool TryConsumePendingStateRequest(
            Func<TStateId, TState> lookupState,
            out TState queuedState,
            out TStateId? missingStateType,
            Func<TState, bool> canEnterState = null)
        {
            queuedState = null;
            missingStateType = null;

            if (isDrainingStateRequests || pendingStateRequests.Count == 0 || lookupState == null)
                return false;

            isDrainingStateRequests = true;
            try
            {
                stateRequestDrainBuffer.Clear();
                stateRequestDrainBuffer.AddRange(pendingStateRequests);
                var chosenRequest = stateRequestDrainBuffer[0];
                for (int i = 1; i < stateRequestDrainBuffer.Count; i++)
                {
                    var candidate = stateRequestDrainBuffer[i];
                    if (candidate.Priority < chosenRequest.Priority ||
                        candidate.Priority == chosenRequest.Priority && candidate.Sequence > chosenRequest.Sequence)
                    {
                        chosenRequest = candidate;
                    }
                }

                queuedState = lookupState(chosenRequest.StateType);
                if (queuedState != null && canEnterState != null && !canEnterState(queuedState))
                {
                    queuedState = null;
                    return false;
                }
                pendingStateRequests.Clear();
                if (queuedState == null)
                {
                    missingStateType = chosenRequest.StateType;
                    return false;
                }

                ConfigureRepeatedState(chosenRequest.StateType, chosenRequest.EnterCount, chosenRequest.Source);
                return true;
            }
            finally
            {
                stateRequestDrainBuffer.Clear();
                isDrainingStateRequests = false;
            }
        }

        public TState ResolveTransition(
            TState currentState,
            TState requestedState,
            Func<TStateId, TState> lookupState,
            out TStateId? missingQueuedStateType,
            Func<TState, bool> canEnterState = null)
        {
            missingQueuedStateType = null;

            if (remainingRepeatedStateEntries > 0 && currentState != null)
            {
                if (!s_idComparer.Equals(_getStateId(currentState), repeatedStateType))
                {
                    ClearRepeatedState();
                    ClearActiveStateRequestSource();
                }
                else
                {
                    TState repeatedState = lookupState?.Invoke(repeatedStateType);
                    if (repeatedState != null)
                    {
                        if (canEnterState != null && !canEnterState(repeatedState)) return null;
                        remainingRepeatedStateEntries--;
                        if (remainingRepeatedStateEntries <= 0)
                            ClearRepeatedState();

                        return repeatedState;
                    }

                    ClearRepeatedState();
                }
            }

            if (TryConsumePendingStateRequest(lookupState, out TState queuedState, out missingQueuedStateType, canEnterState))
                return queuedState;

            if (ShouldSuppressStateTransitionCandidate(requestedState, currentState))
                return null;

            if (requestedState != null
                && hasActiveStateRequestSource
                && currentState != null
                && s_idComparer.Equals(_getStateId(currentState), activeStateRequestType)
                && !s_idComparer.Equals(_getStateId(requestedState), activeStateRequestType))
            {
                ClearActiveStateRequestSource();
            }

            return requestedState;
        }

        public bool ShouldSuppressStateTransitionCandidate(TState requestedState, TState currentState)
        {
            return requestedState != null
                   && remainingRepeatedStateEntries <= 0
                   && hasActiveStateRequestSource
                   && currentState != null
                   && s_idComparer.Equals(_getStateId(currentState), activeStateRequestType)
                   && s_idComparer.Equals(_getStateId(requestedState), activeStateRequestType);
        }

        private void SetActiveStateRequestSource(TStateId stateType, object source)
        {
            if (source == null)
            {
                ClearActiveStateRequestSource();
                return;
            }

            hasActiveStateRequestSource = true;
            activeStateRequestType = stateType;
            activeStateRequestSource = source;
        }
    }
}
