using System;
using System.Collections.Generic;
using System.Linq;

namespace ZeroEngine.Rooms
{
    public enum OpportunityState { Reserved = 0, Offered = 1, Entered = 2, Declined = 3, Expired = 4 }
    public enum BudgetScope { Run = 0, Cycle = 1 }
    public enum OpportunityTransitionResult { Applied = 0, AlreadyApplied = 1, Rejected = 2 }

    public sealed class SpecialRoomBudget
    {
        public RoomCountRange Count { get; }
        public RoomCountRange ConditionalCount { get; }
        public int TotalLimit => Count.Max;
        public BudgetScope Scope { get; }
        public SpecialRoomBudget(RoomCountRange count, RoomCountRange conditionalCount, BudgetScope scope)
        {
            count.Validate("Special opportunity count"); conditionalCount.Validate("Conditional reservation count");
            if (conditionalCount.Min > count.Max || !Enum.IsDefined(typeof(BudgetScope), scope))
                throw new ArgumentException("Conditional reservations and scope must fit the total special budget.");
            Count = count; ConditionalCount = conditionalCount; Scope = scope;
        }
        public SpecialRoomBudget(int guaranteedCount, int optionalLimit, BudgetScope scope)
            : this(new RoomCountRange(guaranteedCount, checked(guaranteedCount + optionalLimit)), RoomCountRange.UpTo(optionalLimit), scope) { }
        public bool Contains(int regular, int conditional) => regular >= 0 && conditional >= 0 &&
            Count.Contains(checked(regular + conditional)) && ConditionalCount.Contains(conditional);
    }

    public sealed class BudgetGroupLimit
    {
        public BudgetGroupId Id { get; }
        public RoomCountRange Count { get; }
        public BudgetScope Scope { get; }
        public BudgetGroupLimit(BudgetGroupId id, RoomCountRange count, BudgetScope scope)
        {
            count.Validate("Budget group count");
            if (!id.IsValid || !Enum.IsDefined(typeof(BudgetScope), scope)) throw new ArgumentException("Invalid budget group identity/scope.");
            Id = id; Count = count; Scope = scope;
        }
        public BudgetGroupLimit(BudgetGroupId id, int maximum, BudgetScope scope) : this(id, RoomCountRange.UpTo(maximum), scope) { }
    }

    public sealed class RoomOpportunity
    {
        public string Id { get; }
        public PlacementRuleId RuleId { get; }
        public BudgetGroupId GroupId { get; }
        public RoomId RoomId { get; }
        public int CycleIndex { get; }
        public int GlobalStep { get; }
        public bool Optional { get; }
        public OpportunityState State { get; }

        public RoomOpportunity(string id, PlacementRuleId ruleId, BudgetGroupId groupId,
            RoomId roomId, int cycleIndex, int globalStep, bool optional,
            OpportunityState state = OpportunityState.Reserved)
        {
            Id = StableIdentity.Normalize(id);
            if (!ruleId.IsValid || !groupId.IsValid || !roomId.IsValid)
                throw new ArgumentException("Opportunity rule, group and room must be resolved.");
            if (cycleIndex < 0 || globalStep < 1) throw new ArgumentOutOfRangeException(nameof(globalStep));
            if (!Enum.IsDefined(typeof(OpportunityState), state)) throw new ArgumentOutOfRangeException(nameof(state));
            RuleId = ruleId;
            GroupId = groupId;
            RoomId = roomId;
            CycleIndex = cycleIndex;
            GlobalStep = globalStep;
            Optional = optional;
            State = state;
        }

        internal RoomOpportunity WithState(OpportunityState state) =>
            new RoomOpportunity(Id, RuleId, GroupId, RoomId, CycleIndex, GlobalStep, Optional, state);

        internal bool SameBinding(RoomOpportunity other) => other != null && Id == other.Id &&
            RuleId == other.RuleId && GroupId == other.GroupId && RoomId == other.RoomId &&
            CycleIndex == other.CycleIndex && GlobalStep == other.GlobalStep && Optional == other.Optional;
    }

    // One authority owns this ledger. Snapshots contain immutable copies, not mutable SO state.
    public sealed class RoomOpportunityLedger
    {
        private readonly SpecialRoomBudget budget;
        private readonly Dictionary<BudgetGroupId, BudgetGroupLimit> limits;
        private readonly Dictionary<string, RoomOpportunity> entries;
        private readonly Dictionary<int, (int Total, int Optional)> budgetCounts;
        private readonly Dictionary<(BudgetGroupId Group, int Cycle), int> groupCounts;
        public string RunId { get; }

        public RoomOpportunityLedger(string runId, SpecialRoomBudget budget, IEnumerable<BudgetGroupLimit> groupLimits)
        {
            if (string.IsNullOrWhiteSpace(runId)) throw new ArgumentException("Run identity is required.", nameof(runId));
            RunId = runId;
            this.budget = budget ?? throw new ArgumentNullException(nameof(budget));
            entries = new Dictionary<string, RoomOpportunity>(StringComparer.Ordinal);
            budgetCounts = new Dictionary<int, (int Total, int Optional)>();
            groupCounts = new Dictionary<(BudgetGroupId Group, int Cycle), int>();
            BudgetGroupLimit[] groups = (groupLimits ?? throw new ArgumentNullException(nameof(groupLimits))).ToArray();
            if (groups.Any(group => group == null) || groups.GroupBy(group => group.Id).Any(group => group.Count() > 1))
                throw new ArgumentException("Budget groups must be non-null and unique.", nameof(groupLimits));
            limits = groups.ToDictionary(group => group.Id);
        }

        // In-memory transactions start from an already validated ledger. Entries
        // are immutable; the fork can replace them without changing the source.
        private RoomOpportunityLedger(RoomOpportunityLedger source)
        {
            RunId = source.RunId;
            budget = source.budget;
            limits = source.limits;
            entries = new Dictionary<string, RoomOpportunity>(source.entries, StringComparer.Ordinal);
            budgetCounts = new Dictionary<int, (int Total, int Optional)>(source.budgetCounts);
            groupCounts = new Dictionary<(BudgetGroupId Group, int Cycle), int>(source.groupCounts);
        }

        internal RoomOpportunityLedger Fork() => new RoomOpportunityLedger(this);
        internal int Count => entries.Count;
        internal bool TryGet(string id, out RoomOpportunity opportunity) => entries.TryGetValue(id, out opportunity);

        public IReadOnlyList<RoomOpportunity> Snapshot() => Array.AsReadOnly(entries.Values
            .OrderBy(value => value.GlobalStep).ThenBy(value => value.Id, StringComparer.Ordinal).ToArray());

        public bool TryReserve(RoomOpportunity opportunity, out string error)
        {
            error = null;
            if (opportunity == null) throw new ArgumentNullException(nameof(opportunity));
            if (entries.TryGetValue(opportunity.Id, out RoomOpportunity existing))
            {
                if (!existing.SameBinding(opportunity)) error = "OpportunityIdentityConflict";
                else if (existing.State == OpportunityState.Expired) error = "OpportunityExpired";
                return error == null;
            }
            if (opportunity.State != OpportunityState.Reserved) { error = "ReservationMustBeUnpublished"; return false; }
            if (!limits.TryGetValue(opportunity.GroupId, out BudgetGroupLimit group)) { error = "UnknownBudgetGroup"; return false; }
            int scope = ScopeIndex(opportunity.CycleIndex, budget.Scope);
            budgetCounts.TryGetValue(scope, out var counts);
            if (counts.Total >= budget.TotalLimit) { error = "TotalBudgetExceeded"; return false; }
            int categoryCount = opportunity.Optional ? counts.Optional : counts.Total - counts.Optional;
            if (categoryCount >= (opportunity.Optional ? budget.ConditionalCount.Max : budget.Count.Max))
            { error = opportunity.Optional ? "OptionalBudgetExceeded" : "GuaranteedBudgetExceeded"; return false; }
            groupCounts.TryGetValue((opportunity.GroupId, ScopeIndex(opportunity.CycleIndex, group.Scope)), out int groupCount);
            if (groupCount >= group.Count.Max)
            { error = "GroupBudgetExceeded"; return false; }
            entries.Add(opportunity.Id, opportunity);
            UpdateBudgetCounts(opportunity, group, 1);
            return true;
        }

        public OpportunityTransitionResult Publish(string id) => Transition(id, OpportunityState.Offered);
        public OpportunityTransitionResult Enter(string id) => Transition(id, OpportunityState.Entered);
        public OpportunityTransitionResult Decline(string id) => Transition(id, OpportunityState.Declined);
        public OpportunityTransitionResult Expire(string id) => Transition(id, OpportunityState.Expired);

        public static RoomOpportunityLedger Restore(string runId, SpecialRoomBudget budget,
            IEnumerable<BudgetGroupLimit> groups, IEnumerable<RoomOpportunity> snapshot)
        {
            var result = new RoomOpportunityLedger(runId, budget, groups);
            RoomOpportunity[] values = (snapshot ?? throw new ArgumentNullException(nameof(snapshot))).ToArray();
            if (values.Any(value => value == null) || values.GroupBy(value => value.Id, StringComparer.Ordinal).Any(group => group.Count() > 1))
                throw new ArgumentException("The ledger snapshot has duplicate or missing opportunities.", nameof(snapshot));
            foreach (RoomOpportunity value in values.Where(value => value.State != OpportunityState.Expired)
                         .OrderBy(value => value.GlobalStep).ThenBy(value => value.Id, StringComparer.Ordinal))
            {
                if (!result.TryReserve(value.WithState(OpportunityState.Reserved), out string error))
                    throw new ArgumentException("Invalid ledger snapshot: " + error, nameof(snapshot));
                result.entries[value.Id] = value;
            }
            foreach (RoomOpportunity value in values.Where(value => value.State == OpportunityState.Expired))
            {
                if (!result.limits.ContainsKey(value.GroupId)) throw new ArgumentException("Unknown expired budget group.", nameof(snapshot));
                result.entries.Add(value.Id, value);
            }
            return result;
        }

        private OpportunityTransitionResult Transition(string id, OpportunityState target)
        {
            if (id == null || !entries.TryGetValue(id, out RoomOpportunity value)) return OpportunityTransitionResult.Rejected;
            if (value.State == target || target == OpportunityState.Offered &&
                (value.State == OpportunityState.Entered || value.State == OpportunityState.Declined))
                return OpportunityTransitionResult.AlreadyApplied;
            bool permitted = value.State == OpportunityState.Reserved &&
                             (target == OpportunityState.Offered || target == OpportunityState.Expired) ||
                             value.State == OpportunityState.Offered &&
                             (target == OpportunityState.Entered || target == OpportunityState.Declined);
            if (!permitted) return OpportunityTransitionResult.Rejected;
            entries[id] = value.WithState(target);
            if (target == OpportunityState.Expired)
                UpdateBudgetCounts(value, limits[value.GroupId], -1);
            return OpportunityTransitionResult.Applied;
        }

        private void UpdateBudgetCounts(RoomOpportunity opportunity, BudgetGroupLimit group, int change)
        {
            int scope = ScopeIndex(opportunity.CycleIndex, budget.Scope);
            budgetCounts.TryGetValue(scope, out var count);
            budgetCounts[scope] = (count.Total + change, count.Optional + (opportunity.Optional ? change : 0));
            var groupKey = (opportunity.GroupId, ScopeIndex(opportunity.CycleIndex, group.Scope));
            groupCounts.TryGetValue(groupKey, out int groupCount);
            groupCounts[groupKey] = groupCount + change;
        }

        private static int ScopeIndex(int cycleIndex, BudgetScope scope) => scope == BudgetScope.Run ? -1 : cycleIndex;
    }
}
