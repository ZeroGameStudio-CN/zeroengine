using System;
using System.Collections.Generic;

namespace ZeroEngine.Combat
{
    public enum CooperationMode { Synchronized, FollowUp }

    public enum CooperationPhase { Preparing, Executing, Completed, Cancelled }

    public enum CooperationResult { Accepted, WrongSession, UnknownMember, WrongRequest, WrongExecution, ObsoleteSequence, WrongPhase }

    public enum CooperationCancelReason { None, ReadinessTimeout, ExecutionTimeout, Interrupted, TargetLost, ParticipantLost, BudgetRevoked, EncounterEnded }

    public readonly struct CooperationMember<TParticipant>
    {
        public CooperationMember(TParticipant participant, long requestId)
        {
            Participant = participant;
            RequestId = requestId;
        }

        public TParticipant Participant { get; }
        public long RequestId { get; }
    }

    /// <summary>
    /// The authority's acknowledgement ledger for one already reserved group of participants.
    /// The coordinator provides game time and owns the reservation and dispatch of effects.
    /// </summary>
    public sealed class CooperationSession<TParticipant>
    {
        private sealed class ParticipantState
        {
            public ParticipantState(long requestId) => RequestId = requestId;
            public long RequestId { get; }
            public long ExecutionId;
            public ulong LastSequence;
            public bool Ready;
            public bool Completed;
        }

        private readonly Dictionary<TParticipant, ParticipantState> participants = new();
        private readonly TParticipant leader;
        private readonly double executeTimeout;
        private double deadline;
        private int readyCount;
        private int completeCount;
        private bool followUpSignalled;

        public CooperationSession(long id, CooperationMode mode, TParticipant leader,
            ReadOnlySpan<CooperationMember<TParticipant>> members, double now, double prepareTimeout, double executeTimeout)
        {
            if (id <= 0 || members.Length < 2 || leader is null || !double.IsFinite(now) ||
                !double.IsFinite(prepareTimeout) || !double.IsFinite(executeTimeout) ||
                !double.IsFinite(now + prepareTimeout) || prepareTimeout <= 0 || executeTimeout <= 0)
                throw new ArgumentException("The cooperation identity, membership and game-time limits must be valid.");
            if (mode != CooperationMode.Synchronized && mode != CooperationMode.FollowUp)
                throw new ArgumentOutOfRangeException(nameof(mode));
            foreach (var member in members)
            {
                if (member.Participant is null || member.RequestId <= 0 || participants.ContainsKey(member.Participant))
                    throw new ArgumentException("Each participant requires one distinct captured request.");
                participants.Add(member.Participant, new ParticipantState(member.RequestId));
            }
            if (!participants.ContainsKey(leader))
                throw new ArgumentException("The lead participant requires a request in this session.", nameof(leader));

            Id = id;
            Mode = mode;
            this.leader = leader;
            this.executeTimeout = executeTimeout;
            deadline = now + prepareTimeout;
        }

        public long Id { get; }
        public CooperationMode Mode { get; }
        public CooperationPhase Phase { get; private set; }
        public CooperationCancelReason CancelReason { get; private set; }

        public CooperationResult Entered(long session, TParticipant participant, long request, long execution, ulong sequence)
        {
            if (Phase != CooperationPhase.Preparing) return CooperationResult.WrongPhase;
            var validity = FindParticipant(session, participant, sequence, out var state);
            if (validity != CooperationResult.Accepted) return validity;
            if (state.RequestId != request) return CooperationResult.WrongRequest;
            if (execution <= 0 || state.ExecutionId != 0)
                return CooperationResult.WrongExecution;

            state.ExecutionId = execution;
            state.LastSequence = sequence;
            return CooperationResult.Accepted;
        }

        public CooperationResult Ready(long session, TParticipant participant, long execution, ulong sequence)
        {
            if (Phase != CooperationPhase.Preparing) return CooperationResult.WrongPhase;
            var validity = FindExecution(session, participant, execution, sequence, out var state);
            if (validity != CooperationResult.Accepted) return validity;
            if (state.Ready) return CooperationResult.WrongPhase;

            state.Ready = true;
            state.LastSequence = sequence;
            readyCount++;
            return CooperationResult.Accepted;
        }

        public CooperationResult LeadEffect(long session, TParticipant participant, long execution, ulong sequence)
        {
            if (Phase != CooperationPhase.Preparing || Mode != CooperationMode.FollowUp || followUpSignalled)
                return CooperationResult.WrongPhase;
            var validity = FindExecution(session, participant, execution, sequence, out var state);
            if (validity != CooperationResult.Accepted) return validity;
            if (!EqualityComparer<TParticipant>.Default.Equals(participant, leader) || !state.Ready)
                return CooperationResult.WrongPhase;

            followUpSignalled = true;
            state.LastSequence = sequence;
            return CooperationResult.Accepted;
        }

        public bool TryRelease(double now)
        {
            if (!double.IsFinite(now) || !double.IsFinite(now + executeTimeout))
                throw new ArgumentOutOfRangeException(nameof(now));
            if (Expire(now) || Phase != CooperationPhase.Preparing || readyCount != participants.Count ||
                (Mode == CooperationMode.FollowUp && !followUpSignalled))
                return false;

            Phase = CooperationPhase.Executing;
            deadline = now + executeTimeout;
            return true;
        }

        public CooperationResult Finished(long session, TParticipant participant, long execution, ulong sequence)
        {
            bool leadPreparation = Phase == CooperationPhase.Preparing && Mode == CooperationMode.FollowUp &&
                followUpSignalled && EqualityComparer<TParticipant>.Default.Equals(participant, leader);
            if (Phase != CooperationPhase.Executing && !leadPreparation) return CooperationResult.WrongPhase;
            var validity = FindExecution(session, participant, execution, sequence, out var state);
            if (validity != CooperationResult.Accepted) return validity;
            if (!state.Ready || state.Completed) return CooperationResult.WrongPhase;

            state.Completed = true;
            state.LastSequence = sequence;
            if (++completeCount == participants.Count) Phase = CooperationPhase.Completed;
            return CooperationResult.Accepted;
        }

        public bool Expire(double now)
        {
            if (!double.IsFinite(now)) throw new ArgumentOutOfRangeException(nameof(now));
            return now >= deadline && (Phase == CooperationPhase.Preparing
                ? Cancel(CooperationCancelReason.ReadinessTimeout)
                : Phase == CooperationPhase.Executing && Cancel(CooperationCancelReason.ExecutionTimeout));
        }

        public bool Cancel(CooperationCancelReason reason)
        {
            if (reason == CooperationCancelReason.None || Phase == CooperationPhase.Completed || Phase == CooperationPhase.Cancelled)
                return false;

            CancelReason = reason;
            Phase = CooperationPhase.Cancelled;
            return true;
        }

        private CooperationResult FindExecution(long session, TParticipant participant, long execution, ulong sequence,
            out ParticipantState state)
        {
            var validity = FindParticipant(session, participant, sequence, out state);
            if (validity != CooperationResult.Accepted) return validity;
            return execution > 0 && state.ExecutionId == execution
                ? CooperationResult.Accepted
                : CooperationResult.WrongExecution;
        }

        private CooperationResult FindParticipant(long session, TParticipant participant, ulong sequence, out ParticipantState state)
        {
            state = null;
            if (session != Id) return CooperationResult.WrongSession;
            if (participant is null || !participants.TryGetValue(participant, out state))
                return CooperationResult.UnknownMember;
            return sequence > state.LastSequence ? CooperationResult.Accepted : CooperationResult.ObsoleteSequence;
        }
    }
}