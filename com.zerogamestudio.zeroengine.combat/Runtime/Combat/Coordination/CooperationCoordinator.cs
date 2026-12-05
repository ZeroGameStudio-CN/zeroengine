using System;
using System.Collections.Generic;

namespace ZeroEngine.Combat
{
    public readonly struct CooperationRole<TParticipant, TState>
    {
        public CooperationRole(TParticipant participant, TState state)
        {
            Participant = participant;
            State = state;
        }

        public TParticipant Participant { get; }
        public TState State { get; }
    }

    public enum CooperationPreparationResult { Prepared, InvalidRequest, InvalidHost, BudgetDenied, StateRequestDenied }

    public readonly struct CooperationSessionSnapshot
    {
        internal CooperationSessionSnapshot(long id, CooperationMode mode, CooperationPhase phase, CooperationCancelReason cancelReason)
        {
            Id = id;
            Mode = mode;
            Phase = phase;
            CancelReason = cancelReason;
        }

        public long Id { get; }
        public CooperationMode Mode { get; }
        public CooperationPhase Phase { get; }
        public CooperationCancelReason CancelReason { get; }
    }

    public interface ICooperationHost<TParticipant, TState, TTarget>
    {
        bool HasAuthority { get; }
        double GameTime { get; }
        bool IsTargetValid(TTarget target);
        bool IsParticipantAvailable(TParticipant participant, bool waitingForRelease);
        bool RequestState(TParticipant participant, TState state, long sessionId, long requestId);
        void ReleaseState(TParticipant participant, long sessionId, long requestId);
        void CancelState(TParticipant participant, long sessionId, long requestId, CooperationCancelReason reason);
    }

    /// <summary>Owns one authoritative encounter's budget and active cooperation sessions.</summary>
    public sealed class CooperationCoordinator<TParticipant, TState, TTarget>
    {
        private sealed class Execution
        {
            public CooperationSession<TParticipant> Session;
            public TTarget Target;
            public CooperationRole<TParticipant, TState>[] Roles;
            public CooperationMember<TParticipant>[] Requests;
            public AttackBudget<ulong, TTarget, TParticipant>.Reservation Reservation;
            public int Issued;
            public bool PreparationSealed;
        }

        private readonly ICooperationHost<TParticipant, TState, TTarget> host;
        private readonly AttackBudget<ulong, TTarget, TParticipant> budget;
        private readonly Dictionary<long, Execution> active = new();
        private readonly List<long> step = new();
        private long nextSession;
        private long nextRequest;
        private long observedBudgetReset;
        private bool advancing;
        private bool reconcilingBudget;

        public CooperationCoordinator(ICooperationHost<TParticipant, TState, TTarget> host,
            AttackBudget<ulong, TTarget, TParticipant> budget)
        {
            this.host = host ?? throw new ArgumentNullException(nameof(host));
            this.budget = budget ?? throw new ArgumentNullException(nameof(budget));
            observedBudgetReset = budget.ResetGeneration;
        }

        public CooperationPreparationResult TryPrepare(ulong group, TTarget target, CooperationMode mode, TParticipant leader,
            ReadOnlySpan<CooperationRole<TParticipant, TState>> roles, int cost, int groupLimit, int targetLimit,
            double prepareTimeout, double executeTimeout, out long sessionId, out AttackBudgetResult budgetResult)
        {
            sessionId = 0;
            budgetResult = AttackBudgetResult.InvalidRequest;
            if (!host.HasAuthority) return CooperationPreparationResult.InvalidHost;
            var now = host.GameTime;
            if (group == 0 || target is null || leader is null || roles.Length < 2 ||
                (mode != CooperationMode.FollowUp && mode != CooperationMode.Synchronized) ||
                !double.IsFinite(now) || !double.IsFinite(now + prepareTimeout) || !double.IsFinite(now + executeTimeout) ||
                prepareTimeout <= 0 || executeTimeout <= 0)
                return CooperationPreparationResult.InvalidRequest;
            if (!host.IsTargetValid(target)) return CooperationPreparationResult.InvalidHost;
            ReconcileBudgetReset();
            if (!host.HasAuthority) return CooperationPreparationResult.InvalidHost;

            var members = new TParticipant[roles.Length];
            bool foundLeader = false;
            for (int i = 0; i < roles.Length; i++)
            {
                var participant = roles[i].Participant;
                if (participant is null || roles[i].State is null)
                    return CooperationPreparationResult.InvalidRequest;
                if (!host.IsParticipantAvailable(participant, waitingForRelease: true))
                    return CooperationPreparationResult.InvalidHost;
                members[i] = participant;
                foundLeader |= EqualityComparer<TParticipant>.Default.Equals(participant, leader);
            }
            if (!foundLeader) return CooperationPreparationResult.InvalidRequest;

            budgetResult = budget.TryReserve(group, target, members, cost, groupLimit, targetLimit, out var reservation);
            if (budgetResult != AttackBudgetResult.Reserved)
                return CooperationPreparationResult.BudgetDenied;

            Execution execution = null;
            try
            {
                long id = checked(++nextSession);
                var requests = new CooperationMember<TParticipant>[members.Length];
                for (int i = 0; i < requests.Length; i++)
                    requests[i] = new CooperationMember<TParticipant>(members[i], checked(++nextRequest));

                execution = new Execution
                {
                    Session = new CooperationSession<TParticipant>(id, mode, leader, requests, now, prepareTimeout, executeTimeout),
                    Target = target,
                    Roles = roles.ToArray(),
                    Requests = requests,
                    Reservation = reservation
                };
                active.Add(id, execution);

                for (int i = 0; i < execution.Roles.Length; i++)
                {
                    if (!budget.Holds(execution.Reservation))
                    {
                        Revoke(execution);
                        return CooperationPreparationResult.StateRequestDenied;
                    }
                    if (!host.HasAuthority || execution.Session.Phase == CooperationPhase.Cancelled)
                    {
                        Cancel(id, CooperationCancelReason.ParticipantLost);
                        return CooperationPreparationResult.StateRequestDenied;
                    }

                    var role = execution.Roles[i];
                    long request = requests[i].RequestId;
                    execution.Issued = i + 1;
                    if (!host.RequestState(role.Participant, role.State, id, request))
                    {
                        Cancel(id, CooperationCancelReason.Interrupted);
                        return CooperationPreparationResult.StateRequestDenied;
                    }
                }

                if (!active.ContainsKey(id)) return CooperationPreparationResult.StateRequestDenied;
                if (!budget.Holds(execution.Reservation))
                {
                    Revoke(execution);
                    return CooperationPreparationResult.StateRequestDenied;
                }
                execution.PreparationSealed = true;
                sessionId = id;
                return CooperationPreparationResult.Prepared;
            }
            catch
            {
                if (execution != null && active.ContainsKey(execution.Session.Id))
                    Cancel(execution.Session.Id, CooperationCancelReason.Interrupted);
                else
                    budget.Release(reservation);
                throw;
            }
        }

        public bool TryGetSession(long sessionId, out CooperationSessionSnapshot session)
        {
            if (active.TryGetValue(sessionId, out var execution) && budget.Holds(execution.Reservation))
            {
                session = new CooperationSessionSnapshot(execution.Session.Id, execution.Session.Mode,
                    execution.Session.Phase, execution.Session.CancelReason);
                return true;
            }

            session = default;
            return false;
        }

        public CooperationResult ReportEntered(long sessionId, TParticipant participant, long request,
            long execution, ulong sequence) =>
            TryGetFeedbackSession(sessionId, out var session)
                ? session.Entered(sessionId, participant, request, execution, sequence) : CooperationResult.WrongSession;

        public CooperationResult ReportReady(long sessionId, TParticipant participant, long execution, ulong sequence) =>
            TryGetFeedbackSession(sessionId, out var session)
                ? session.Ready(sessionId, participant, execution, sequence) : CooperationResult.WrongSession;

        public CooperationResult ReportLeadEffect(long sessionId, TParticipant participant, long execution, ulong sequence) =>
            TryGetFeedbackSession(sessionId, out var session)
                ? session.LeadEffect(sessionId, participant, execution, sequence) : CooperationResult.WrongSession;

        public CooperationResult ReportFinished(long sessionId, TParticipant participant, long execution, ulong sequence) =>
            TryGetFeedbackSession(sessionId, out var session)
                ? session.Finished(sessionId, participant, execution, sequence) : CooperationResult.WrongSession;

        private bool TryGetFeedbackSession(long id, out CooperationSession<TParticipant> session)
        {
            if (host.HasAuthority && active.TryGetValue(id, out var execution) && budget.Holds(execution.Reservation))
            {
                session = execution.Session;
                return true;
            }
            session = null;
            return false;
        }

        private void ReconcileBudgetReset()
        {
            long generation = budget.ResetGeneration;
            if (observedBudgetReset == generation || reconcilingBudget) return;
            reconcilingBudget = true;
            try
            {
                var pending = new List<long>();
                foreach (var pair in active)
                    if (!budget.Holds(pair.Value.Reservation)) pending.Add(pair.Key);
                foreach (long id in pending)
                    if (active.TryGetValue(id, out var execution)) Revoke(execution);
                observedBudgetReset = generation;
            }
            finally { reconcilingBudget = false; }
        }

        private void Revoke(Execution execution)
        {
            if (execution.Session.Phase != CooperationPhase.Completed)
                execution.Session.Cancel(CooperationCancelReason.BudgetRevoked);
            Settle(execution);
        }

        public bool Cancel(long sessionId, CooperationCancelReason reason)
        {
            if (!active.TryGetValue(sessionId, out var execution) || reason == CooperationCancelReason.None)
                return false;
            if (!execution.Session.Cancel(reason) && execution.Session.Phase != CooperationPhase.Cancelled)
                return false;
            Settle(execution);
            return true;
        }

        public void Advance()
        {
            if (advancing) throw new InvalidOperationException("The encounter authority cannot advance concurrently.");
            advancing = true;
            try
            {
                foreach (long key in active.Keys) step.Add(key);
                foreach (long key in step)
                    if (active.TryGetValue(key, out var execution))
                        Advance(execution);
            }
            finally
            {
                step.Clear();
                advancing = false;
            }
        }

        private void Advance(Execution execution)
        {
            var session = execution.Session;
            if (session.Phase == CooperationPhase.Completed || session.Phase == CooperationPhase.Cancelled)
            {
                Settle(execution);
                return;
            }
            if (!host.HasAuthority)
            {
                Cancel(session.Id, CooperationCancelReason.EncounterEnded);
                return;
            }
            if (!budget.Holds(execution.Reservation))
            {
                Revoke(execution);
                return;
            }
            var now = host.GameTime;
            if (session.Expire(now))
            {
                Settle(execution);
                return;
            }
            if (!host.IsTargetValid(execution.Target))
            {
                Cancel(session.Id, CooperationCancelReason.TargetLost);
                return;
            }
            foreach (var role in execution.Roles)
                if (!host.IsParticipantAvailable(role.Participant, session.Phase == CooperationPhase.Preparing))
                {
                    Cancel(session.Id, CooperationCancelReason.ParticipantLost);
                    return;
                }

            if (execution.PreparationSealed && session.TryRelease(now))
            {
                try
                {
                    foreach (var request in execution.Requests)
                    {
                        if (session.Phase != CooperationPhase.Executing) return;
                        if (!budget.Holds(execution.Reservation))
                        {
                            Revoke(execution);
                            return;
                        }
                        host.ReleaseState(request.Participant, session.Id, request.RequestId);
                    }
                }
                catch
                {
                    Cancel(session.Id, CooperationCancelReason.Interrupted);
                    throw;
                }
            }
        }

        private void Settle(Execution execution)
        {
            if (!active.Remove(execution.Session.Id)) return;
            budget.Release(execution.Reservation);
            if (execution.Session.Phase != CooperationPhase.Cancelled) return;

            Exception firstFailure = null;
            for (int i = 0; i < execution.Issued; i++)
            {
                var request = execution.Requests[i];
                try
                {
                    host.CancelState(request.Participant, execution.Session.Id, request.RequestId, execution.Session.CancelReason);
                }
                catch (Exception failure)
                {
                    firstFailure ??= failure;
                }
            }
            if (firstFailure != null)
                throw new InvalidOperationException("Could not cancel an owned cooperation state.", firstFailure);
        }
    }
}