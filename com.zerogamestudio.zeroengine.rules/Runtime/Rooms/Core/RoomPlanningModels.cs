using System;
using System.Collections.Generic;
using System.Linq;

namespace ZeroEngine.Rooms
{
    public enum OrdinaryRoomDrawPolicy { Independent = 0, ShuffleBag = 1, VisitedShuffleBag=2 }

    public sealed class RoomPlacementOption
    {
        public int GlobalStep { get; }
        public int DoorIndex { get; }
        public StageId StageId { get; }
        public RoomId RoomId { get; }
        public int Weight { get; }
        public bool SingleDoor { get; }
        public RoomPlacementOption(int globalStep, int doorIndex, StageId stageId, RoomId roomId, int weight = 1, bool singleDoor = false)
        {
            if (globalStep < 1 || doorIndex < 0 || weight <= 0) throw new ArgumentOutOfRangeException(nameof(globalStep));
            if (!stageId.IsValid || !roomId.IsValid) throw new ArgumentException("Placement identities must be resolved.");
            GlobalStep = globalStep;
            DoorIndex = doorIndex;
            StageId = stageId;
            RoomId = roomId;
            Weight = weight;
            SingleDoor = singleDoor;
        }
    }

    public sealed class RoomPlacementDemand
    {
        public string Id { get; }
        public PlacementRuleId RuleId { get; }
        public BudgetGroupId? GroupId { get; }
        public bool IsSpecial => GroupId.HasValue;
        public bool Optional { get; }
        public bool FillOnlyIfEmpty { get; }
        public bool RequiredForContinuation { get; }
        public IReadOnlyList<RoomPlacementOption> Options { get; }

        public RoomPlacementDemand(string id, PlacementRuleId ruleId, IEnumerable<RoomPlacementOption> options,
            BudgetGroupId? groupId = null, bool optional = false, bool fillOnlyIfEmpty = false, bool? requiredForContinuation = null)
            : this(id, ruleId, options, groupId, optional, fillOnlyIfEmpty, requiredForContinuation, orderedOptions: null) { }

        // Compiled profile pools are unique and ordered by room ID. The planner creates
        // their options in step/door order and shares the frozen domain between occurrences.
        internal static RoomPlacementDemand FromOrderedOptions(string id, PlacementRuleId ruleId, IReadOnlyList<RoomPlacementOption> options,
            BudgetGroupId? groupId = null, bool optional = false, bool fillOnlyIfEmpty = false, bool? requiredForContinuation = null) =>
            new RoomPlacementDemand(id, ruleId, null, groupId, optional, fillOnlyIfEmpty, requiredForContinuation, options);

        private RoomPlacementDemand(string id, PlacementRuleId ruleId, IEnumerable<RoomPlacementOption> options,
            BudgetGroupId? groupId, bool optional, bool fillOnlyIfEmpty, bool? requiredForContinuation,
            IReadOnlyList<RoomPlacementOption> orderedOptions)
        {
            Id = StableIdentity.Normalize(id);
            if (!ruleId.IsValid || groupId.HasValue && !groupId.Value.IsValid)
                throw new ArgumentException("Placement rule and budget group must be resolved.");
            if (optional && !groupId.HasValue) throw new ArgumentException("Only special opportunities use optional budget.");
            if (orderedOptions != null)
            {
                if (orderedOptions.Count == 0) throw new ArgumentException("A placement requires candidates.", nameof(orderedOptions));
                Options = orderedOptions;
            }
            else
            {
                RoomPlacementOption[] values = (options ?? throw new ArgumentNullException(nameof(options))).ToArray();
                if (values.Length == 0 || values.Any(value => value == null))
                    throw new ArgumentException("A placement requires non-null candidates.", nameof(options));
                if (optional && values.Any(value => value.SingleDoor))
                    throw new ArgumentException("A conditional door cannot replace an entire step; its ordinary fallback must remain.", nameof(options));
                var groups = values.GroupBy(value => (value.GlobalStep, value.DoorIndex, value.RoomId)).ToArray();
                if (groups.Any(group => group.Select(value => (value.StageId, value.Weight, value.SingleDoor)).Distinct().Count() != 1))
                    throw new ArgumentException("Duplicate room candidates have conflicting stage or weight data.");
                if (fillOnlyIfEmpty && (groupId.HasValue || values.Select(value => (value.GlobalStep, value.DoorIndex)).Distinct().Count() != 1))
                    throw new ArgumentException("A filler is a non-special pool for exactly one base door.");
                Options = Array.AsReadOnly(groups.Select(group => group.First())
                    .OrderBy(value => value.GlobalStep).ThenBy(value => value.DoorIndex).ThenBy(value => value.RoomId).ToArray());
            }
            RuleId = ruleId;
            GroupId = groupId;
            Optional = optional;
            FillOnlyIfEmpty = fillOnlyIfEmpty;
            RequiredForContinuation = requiredForContinuation ?? !optional;
            if (!optional && !RequiredForContinuation) throw new ArgumentException("A guaranteed/base placement cannot be omitted from a continuation proof.");
        }
    }

    public sealed class RoomPlacement
    {
        public string OpportunityId { get; }
        public PlacementRuleId RuleId { get; }
        public BudgetGroupId? GroupId { get; }
        public bool IsSpecial => GroupId.HasValue;
        public bool Optional { get; }
        public int GlobalStep { get; }
        public int DoorIndex { get; }
        public StageId StageId { get; }
        public RoomId RoomId { get; }
        public bool SingleDoor { get; }

        public RoomPlacement(RoomPlacementDemand demand, RoomPlacementOption option) : this(demand, option, true) { }

        internal static RoomPlacement FromRankedOption(RoomPlacementDemand demand, RoomPlacementOption option) =>
            new RoomPlacement(demand, option, false);

        private RoomPlacement(RoomPlacementDemand demand, RoomPlacementOption option, bool verifyMembership)
        {
            if (demand == null || option == null) throw new ArgumentNullException(nameof(demand));
            if (verifyMembership && !demand.Options.Any(value => value.GlobalStep == option.GlobalStep && value.DoorIndex == option.DoorIndex &&
                                            value.StageId == option.StageId && value.RoomId == option.RoomId && value.Weight == option.Weight &&
                                            value.SingleDoor == option.SingleDoor))
                throw new ArgumentException("The selected room is not a candidate of this demand.");
            OpportunityId = demand.Id;
            RuleId = demand.RuleId;
            GroupId = demand.GroupId;
            Optional = demand.Optional;
            GlobalStep = option.GlobalStep;
            DoorIndex = option.DoorIndex;
            StageId = option.StageId;
            RoomId = option.RoomId;
            SingleDoor = option.SingleDoor;
        }
    }

    public sealed class RoomReuseLimit
    {
        public RoomId RoomId { get; }
        public int MinimumStepDistance { get; }
        public RoomCountRange CycleCount { get; }
        public RoomCountRange? RunCount { get; }
        public RoomReuseLimit(RoomId roomId, int minimumStepDistance, RoomCountRange cycleCount, RoomCountRange? runCount = null)
        {
            cycleCount.Validate("Room cycle count"); runCount?.Validate("Room run count");
            if (!roomId.IsValid || minimumStepDistance < 0) throw new ArgumentException("Invalid room identity/distance.");
            RoomId = roomId; MinimumStepDistance = minimumStepDistance; CycleCount = cycleCount; RunCount = runCount;
        }
        public RoomReuseLimit(RoomId roomId, int minimumStepDistance = 0, int maximumPerCycle = int.MaxValue, int? maximumPerRun = null)
            : this(roomId, minimumStepDistance, RoomCountRange.UpTo(maximumPerCycle), maximumPerRun.HasValue ? RoomCountRange.UpTo(maximumPerRun.Value) : (RoomCountRange?)null) { }
    }

    public sealed class StageOpportunityLimit
    {
        public StageId StageId { get; }
        public int MinimumGuaranteed { get; }
        public int MaximumTotal { get; }
        public StageOpportunityLimit(StageId stageId, int minimumGuaranteed, int maximumTotal)
        {
            if (!stageId.IsValid) throw new ArgumentException("Stage identity is required.", nameof(stageId));
            if (minimumGuaranteed < 0 || maximumTotal < minimumGuaranteed) throw new ArgumentOutOfRangeException(nameof(minimumGuaranteed));
            StageId = stageId;
            MinimumGuaranteed = minimumGuaranteed;
            MaximumTotal = maximumTotal;
        }
    }

    public sealed class RoomPlanProblem
    {
        public uint Seed { get; }
        public int CycleIndex { get; }
        public int CycleLength { get; }
        public int QuotaCycleLength { get; }
        public bool RepeatingPeriod { get; }
        public int FirstStep { get; }
        public int LastStep { get; }
        public int MinimumSpecialStepDistance { get; }
        public int MaximumConsecutiveSpecialSteps { get; }
        public bool DistinctRoomsWithinStep { get; }
        public OrdinaryRoomDrawPolicy OrdinaryDrawPolicy { get; }
        public int SearchLimit { get; }
        public IReadOnlyList<RoomPlacementDemand> Demands { get; }
        public IReadOnlyList<RoomPlacement> BoundaryPlacements { get; }
        public IReadOnlyList<RoomReuseLimit> RoomLimits { get; }
        public IReadOnlyList<StageOpportunityLimit> StageLimits { get; }
        public IReadOnlyDictionary<BudgetGroupId, int> GroupDistances { get; }
        public IReadOnlyDictionary<RoomId, int> PriorRunRoomCounts { get; }
        public IReadOnlyList<RoomRelativePlacementRule> RelativeRules { get; }
        public bool RelativeRepeats { get; }

        public RoomPlanProblem(uint seed, int cycleIndex, int cycleLength, IEnumerable<RoomPlacementDemand> demands,
            int minimumSpecialStepDistance = 0, IEnumerable<RoomPlacement> boundaryPlacements = null,
            IEnumerable<RoomReuseLimit> roomLimits = null, IEnumerable<StageOpportunityLimit> stageLimits = null,
            IReadOnlyDictionary<BudgetGroupId, int> groupDistances = null,
            IReadOnlyDictionary<RoomId, int> priorRunRoomCounts = null,
            bool distinctRoomsWithinStep = true, int searchLimit = 100000,
            int? quotaCycleLength = null, bool repeatingPeriod = false, int maximumConsecutiveSpecialSteps = int.MaxValue,
            OrdinaryRoomDrawPolicy ordinaryDrawPolicy = OrdinaryRoomDrawPolicy.Independent,
            IEnumerable<RoomRelativePlacementRule> relativeRules = null, bool relativeRepeats = false)
        {
            if (cycleIndex < 0 || cycleLength <= 0 || minimumSpecialStepDistance < 0 || searchLimit <= 0 || maximumConsecutiveSpecialSteps < 0)
                throw new ArgumentOutOfRangeException(nameof(cycleLength));
            Seed = seed;
            CycleIndex = cycleIndex;
            CycleLength = cycleLength;
            QuotaCycleLength = quotaCycleLength ?? cycleLength;
            if (QuotaCycleLength <= 0 || cycleLength % QuotaCycleLength != 0 || repeatingPeriod && cycleIndex != 0)
                throw new ArgumentException("A repeating horizon must contain complete quota cycles and start at cycle zero.");
            RepeatingPeriod = repeatingPeriod;
            FirstStep = checked(cycleIndex * cycleLength + 1);
            LastStep = checked(FirstStep + cycleLength - 1);
            MinimumSpecialStepDistance = minimumSpecialStepDistance;
            MaximumConsecutiveSpecialSteps = maximumConsecutiveSpecialSteps;
            DistinctRoomsWithinStep = distinctRoomsWithinStep;
            if (!Enum.IsDefined(typeof(OrdinaryRoomDrawPolicy), ordinaryDrawPolicy)) throw new ArgumentOutOfRangeException(nameof(ordinaryDrawPolicy));
            OrdinaryDrawPolicy = ordinaryDrawPolicy;
            RelativeRules = Array.AsReadOnly((relativeRules ?? Array.Empty<RoomRelativePlacementRule>()).ToArray());
            if (RelativeRules.Any(rule => rule == null) || RelativeRules.Select(rule => rule.Id).Distinct(StringComparer.Ordinal).Count() != RelativeRules.Count)
                throw new ArgumentException("Relative placement rules must be non-null and unique.");
            RelativeRepeats = relativeRepeats;
            SearchLimit = searchLimit;
            RoomPlacementDemand[] requested = (demands ?? throw new ArgumentNullException(nameof(demands))).ToArray();
            if (requested.Length == 0 || requested.Any(value => value == null) ||
                requested.GroupBy(value => value.Id, StringComparer.Ordinal).Any(group => group.Count() > 1))
                throw new ArgumentException("Placement demands must be present, non-null and unique.", nameof(demands));
            if (requested.SelectMany(value => value.Options).Any(value => value.GlobalStep < FirstStep || value.GlobalStep > LastStep))
                throw new ArgumentException("Candidate steps must belong to the requested cycle.", nameof(demands));
            if (requested.SelectMany(value => value.Options).GroupBy(value => value.GlobalStep)
                .Any(group => group.Select(value => value.StageId).Distinct().Count() > 1))
                throw new ArgumentException("One progression coordinate cannot belong to two stages.");
            Demands = Array.AsReadOnly(requested.OrderBy(value => value.Id, StringComparer.Ordinal).ToArray());
            RoomPlacement[] boundaries = (boundaryPlacements ?? Array.Empty<RoomPlacement>()).ToArray();
            if (repeatingPeriod && boundaries.Length > 0)
                throw new ArgumentException("A periodic witness closes against itself, not an external boundary.");
            if (boundaries.Any(value => value == null || value.GlobalStep >= FirstStep && value.GlobalStep <= LastStep))
                throw new ArgumentException("Boundary placements must be outside the cycle.", nameof(boundaryPlacements));
            BoundaryPlacements = Array.AsReadOnly(boundaries.OrderBy(value => value.GlobalStep)
                .ThenBy(value => value.DoorIndex).ThenBy(value => value.OpportunityId, StringComparer.Ordinal).ToArray());
            RoomReuseLimit[] reuse = (roomLimits ?? Array.Empty<RoomReuseLimit>()).ToArray();
            StageOpportunityLimit[] stages = (stageLimits ?? Array.Empty<StageOpportunityLimit>()).ToArray();
            if (reuse.Any(value => value == null) || reuse.GroupBy(value => value.RoomId).Any(group => group.Count() > 1) ||
                stages.Any(value => value == null) || stages.GroupBy(value => value.StageId).Any(group => group.Count() > 1))
                throw new ArgumentException("Room and stage constraints must be non-null and unique.");
            RoomLimits = Array.AsReadOnly(reuse.OrderBy(value => value.RoomId).ToArray());
            StageLimits = Array.AsReadOnly(stages.OrderBy(value => value.StageId).ToArray());
            var distances = (groupDistances ?? new Dictionary<BudgetGroupId, int>()).ToDictionary(pair => pair.Key, pair => pair.Value);
            var counts = (priorRunRoomCounts ?? new Dictionary<RoomId, int>()).ToDictionary(pair => pair.Key, pair => pair.Value);
            if (distances.Any(pair => !pair.Key.IsValid || pair.Value < 0) || counts.Any(pair => !pair.Key.IsValid || pair.Value < 0))
                throw new ArgumentException("Invalid boundary identity or negative count/distance.");
            if (cycleIndex > 0 && reuse.Any(value => value.RunCount.HasValue && !counts.ContainsKey(value.RoomId)))
                throw new ArgumentException("Run-scoped limits require persisted counts at a cycle boundary.");
            GroupDistances = new System.Collections.ObjectModel.ReadOnlyDictionary<BudgetGroupId, int>(distances);
            PriorRunRoomCounts = new System.Collections.ObjectModel.ReadOnlyDictionary<RoomId, int>(counts);
        }
    }

    public enum RoomPlanOutcome { Success = 0, Infeasible = 1, SearchBudgetExceeded = 2, ContinuationUnproven = 3 }

    public sealed class RoomPlanResult
    {
        public RoomPlanOutcome Outcome { get; }
        public IReadOnlyList<RoomPlacement> Placements { get; }
        public int EvaluatedCandidates { get; }
        public string Diagnostic { get; }
        internal RoomPlanResult(RoomPlanOutcome outcome, IEnumerable<RoomPlacement> placements, int evaluated, string diagnostic)
        {
            Outcome = outcome;
            Placements = Array.AsReadOnly(placements.OrderBy(value => value.GlobalStep).ThenBy(value => value.DoorIndex)
                .ThenBy(value => value.OpportunityId, StringComparer.Ordinal).ToArray());
            EvaluatedCandidates = evaluated;
            Diagnostic = diagnostic ?? string.Empty;
        }
    }
}
