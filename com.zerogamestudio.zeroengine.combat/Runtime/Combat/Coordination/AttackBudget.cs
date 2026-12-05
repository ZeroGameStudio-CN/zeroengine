using System;
using System.Collections.Generic;

namespace ZeroEngine.Combat
{
    public enum AttackBudgetResult
    {
        Reserved,
        InvalidRequest,
        GroupLimit,
        TargetLimit,
        ParticipantBusy
    }

    /// <summary>
    /// Tracks concurrent attacks on the authority's simulation step. A single reservation owns
    /// the cost and every participant in that attack, including a multi-actor cooperation.
    /// </summary>
    public sealed class AttackBudget<TGroup, TTarget, TParticipant>
    {
        public readonly struct Reservation
        {
            internal Reservation(AttackBudget<TGroup, TTarget, TParticipant> owner, long id)
            {
                Owner = owner;
                Id = id;
            }

            internal AttackBudget<TGroup, TTarget, TParticipant> Owner { get; }
            internal long Id { get; }
        }

        private sealed class GroupUsage
        {
            public int Units;
            public readonly Dictionary<TTarget, int> Targets = new();
        }

        private sealed class Claim
        {
            public Claim(TGroup group, TTarget target, int units, TParticipant[] participants)
            {
                Group = group;
                Target = target;
                Units = units;
                Participants = participants;
            }

            public TGroup Group { get; }
            public TTarget Target { get; }
            public int Units { get; }
            public TParticipant[] Participants { get; }
        }

        private readonly Dictionary<TGroup, GroupUsage> usage = new();
        private readonly Dictionary<long, Claim> active = new();
        private readonly HashSet<TParticipant> participants = new();
        private readonly HashSet<TParticipant> requested = new();
        private long nextReservation;
        internal long ResetGeneration { get; private set; }

        internal bool Holds(Reservation reservation) =>
            ReferenceEquals(reservation.Owner, this) && active.ContainsKey(reservation.Id);

        public (int Group, int Target) GetUsage(TGroup group, TTarget target)
        {
            if (!usage.TryGetValue(group, out var entry)) return default;
            entry.Targets.TryGetValue(target, out int targetUsage);
            return (entry.Units, targetUsage);
        }

        public AttackBudgetResult TryReserve(TGroup group, TTarget target, ReadOnlySpan<TParticipant> members,
            int cost, int groupLimit, int targetLimit, out Reservation reservation)
        {
            reservation = default;
            if (group is null || target is null || members.IsEmpty || cost <= 0 || groupLimit < 0 || targetLimit < 0)
                return AttackBudgetResult.InvalidRequest;

            var (groupUsage, targetUsage) = GetUsage(group, target);
            if (cost > groupLimit - groupUsage) return AttackBudgetResult.GroupLimit;
            if (cost > targetLimit - targetUsage) return AttackBudgetResult.TargetLimit;

            try
            {
                foreach (var member in members)
                {
                    if (member is null || !requested.Add(member))
                        return AttackBudgetResult.InvalidRequest;
                    if (participants.Contains(member))
                        return AttackBudgetResult.ParticipantBusy;
                }

                var copy = members.ToArray();
                long id = checked(++nextReservation);
                if (!usage.TryGetValue(group, out var entry))
                {
                    entry = new GroupUsage();
                    usage.Add(group, entry);
                }

                active.Add(id, new Claim(group, target, cost, copy));
                entry.Units = groupUsage + cost;
                entry.Targets[target] = targetUsage + cost;
                foreach (var member in copy)
                    participants.Add(member);
                reservation = new Reservation(this, id);
                return AttackBudgetResult.Reserved;
            }
            finally
            {
                requested.Clear();
            }
        }

        /// <summary>Replace a current claim without briefly freeing its participants or charging both targets.</summary>
        public AttackBudgetResult TryReplace(Reservation reservation, TTarget target, int cost,
            int groupLimit, int targetLimit, out Reservation replacement)
        {
            replacement = default;
            if (!ReferenceEquals(reservation.Owner, this) || !active.TryGetValue(reservation.Id, out var claim) ||
                target is null || cost <= 0 || groupLimit < 0 || targetLimit < 0)
                return AttackBudgetResult.InvalidRequest;

            var entry = usage[claim.Group];
            int usedWithoutClaim = entry.Units - claim.Units;
            if (cost > groupLimit - usedWithoutClaim) return AttackBudgetResult.GroupLimit;
            bool sameTarget = EqualityComparer<TTarget>.Default.Equals(claim.Target, target);
            entry.Targets.TryGetValue(target, out int targetUnits);
            if (sameTarget) targetUnits -= claim.Units;
            if (cost > targetLimit - targetUnits) return AttackBudgetResult.TargetLimit;

            long nextId = checked(++nextReservation);
            active.Add(nextId, new Claim(claim.Group, target, cost, claim.Participants));
            active.Remove(reservation.Id);
            if (!sameTarget)
            {
                int oldTargetUnits = entry.Targets[claim.Target] - claim.Units;
                if (oldTargetUnits == 0) entry.Targets.Remove(claim.Target);
                else entry.Targets[claim.Target] = oldTargetUnits;
            }
            entry.Units = usedWithoutClaim + cost;
            entry.Targets[target] = targetUnits + cost;
            replacement = new Reservation(this, nextId);
            return AttackBudgetResult.Reserved;
        }

        public bool Release(Reservation reservation)
        {
            if (!ReferenceEquals(reservation.Owner, this) || !active.Remove(reservation.Id, out var claim))
                return false;

            var entry = usage[claim.Group];
            entry.Units -= claim.Units;

            int targetUsage = entry.Targets[claim.Target] - claim.Units;
            if (targetUsage == 0)
                entry.Targets.Remove(claim.Target);
            else
                entry.Targets[claim.Target] = targetUsage;

            if (entry.Units == 0) usage.Remove(claim.Group);
            foreach (var member in claim.Participants)
                participants.Remove(member);
            return true;
        }

        public void Reset()
        {
            ResetGeneration = checked(ResetGeneration + 1);
            active.Clear();
            usage.Clear();
            participants.Clear();
        }
    }
}