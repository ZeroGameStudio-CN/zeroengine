using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace ZeroEngine.Rooms
{
    public sealed class RoomCandidate
    {
        public RoomId RoomId { get; }
        public int Weight { get; }
        public int FirstStep { get; }
        public int LastStep { get; }
        public RoomCandidate(RoomId roomId, int weight = 1, int firstStep = 1, int lastStep = int.MaxValue)
        {
            if (!roomId.IsValid || weight <= 0 || firstStep < 1 || lastStep < firstStep)
                throw new ArgumentException("A room candidate needs a resolved identity, positive weight and ordered window.");
            RoomId = roomId;
            Weight = weight;
            FirstStep = firstStep;
            LastStep = lastStep;
        }

        internal static IReadOnlyList<RoomCandidate> Freeze(IEnumerable<RoomCandidate> source)
        {
            var values = (source ?? throw new ArgumentNullException(nameof(source))).ToArray();
            if (values.Length == 0 || values.Any(value => value == null) || values.GroupBy(value => value.RoomId).Any(group => group.Count() > 1))
                throw new ArgumentException("A resolved room pool must be nonempty and unique.");
            return Array.AsReadOnly(values.OrderBy(value => value.RoomId).ToArray());
        }
    }

    public sealed class RoomPlanningStage
    {
        public StageId Id { get; }
        public int Length { get; }
        public int DoorCount { get; }
        public IReadOnlyList<RoomCandidate> OrdinaryRooms { get; }
        public StageOpportunityLimit Limit { get; }
        public RoomPlanningStage(StageId id, int length, int doorCount, IEnumerable<RoomCandidate> ordinaryRooms,
            int minimumGuaranteed, int maximumTotal)
        {
            if (!id.IsValid || length <= 0 || doorCount <= 0) throw new ArgumentException("Invalid stage identity or dimensions.");
            Id = id;
            Length = length;
            DoorCount = doorCount;
            OrdinaryRooms = RoomCandidate.Freeze(ordinaryRooms);
            Limit = new StageOpportunityLimit(id, minimumGuaranteed, maximumTotal);
        }
    }

    public sealed class RoomPlanningRule
    {
        public PlacementRuleId Id { get; }
        public BudgetGroupId? GroupId { get; }
        public bool Optional { get; }
        public bool SingleDoor { get; }
        public int FirstStep { get; }
        public int LastStep { get; }
        public RoomCountRange Count { get; }
        public IReadOnlyList<RoomCandidate> Rooms { get; }
        public int? RequiredDoorIndex { get; }

        public RoomPlanningRule(PlacementRuleId id, BudgetGroupId? groupId, bool optional, bool singleDoor,
            int firstStep, int lastStep, int minimumCount, int maximumCount, IEnumerable<RoomCandidate> rooms, int? requiredDoorIndex = null)
        {
            if (!id.IsValid || groupId.HasValue && !groupId.Value.IsValid) throw new ArgumentException("Unresolved rule/group identity.");
            if (firstStep < 1 || lastStep < firstStep || minimumCount < 0 || maximumCount < minimumCount)
                throw new ArgumentException("Invalid rule window/count bounds.");
            if (optional && (!groupId.HasValue || singleDoor))
                throw new ArgumentException("Conditional opportunities need a special budget and cannot remove their whole-step fallback.");
            if (!groupId.HasValue && minimumCount != maximumCount)
                throw new ArgumentException("Non-budgeted fixed placements must state an exact count.");
            if (requiredDoorIndex < 0 || singleDoor && requiredDoorIndex.HasValue && requiredDoorIndex.Value != 0)
                throw new ArgumentException("Invalid required door index.");
            RequiredDoorIndex = requiredDoorIndex;
            Id = id;
            GroupId = groupId;
            Optional = optional;
            SingleDoor = singleDoor;
            FirstStep = firstStep;
            LastStep = lastStep;
            Count = new RoomCountRange(minimumCount, maximumCount);
            Rooms = RoomCandidate.Freeze(rooms);
        }
    }

    public sealed class RoomPlanningProfile
    {
        public GenerationProfileId Id { get; }
        public SpecialRoomBudget Budget { get; }
        public int CycleLength { get; }
        public int MinimumSpecialDistance { get; }
        public int MaximumConsecutiveSpecialSteps { get; }
        public int SearchLimit { get; }
        public IReadOnlyList<RoomPlanningStage> Stages { get; }
        public IReadOnlyList<RoomPlanningRule> Rules { get; }
        public IReadOnlyList<RoomReuseLimit> RoomLimits { get; }
        public IReadOnlyList<BudgetGroupLimit> GroupLimits { get; }
        public IReadOnlyDictionary<BudgetGroupId, int> GroupDistances { get; }
        public IReadOnlyList<RoomPoolWindow> OrdinaryOverrides { get; }
        public OrdinaryRoomDrawPolicy OrdinaryDrawPolicy { get; }
        public bool DistinctRoomsWithinStep { get; }
        public IReadOnlyList<RoomRelativePlacementRule> RelativeRules { get; }

        public RoomPlanningProfile(GenerationProfileId id, SpecialRoomBudget budget,
            IEnumerable<RoomPlanningStage> stages, IEnumerable<RoomPlanningRule> rules,
            IEnumerable<RoomReuseLimit> roomLimits, IEnumerable<BudgetGroupLimit> groupLimits,
            IReadOnlyDictionary<BudgetGroupId, int> groupDistances, int minimumSpecialDistance = 0, int searchLimit = 100000,
            int maximumConsecutiveSpecialSteps = int.MaxValue, IEnumerable<RoomPoolWindow> ordinaryOverrides = null,
            OrdinaryRoomDrawPolicy ordinaryDrawPolicy = OrdinaryRoomDrawPolicy.Independent, bool distinctRoomsWithinStep = true,
            IEnumerable<RoomRelativePlacementRule> relativeRules = null, bool contentVariantTemplate = false)
        {
            if (!id.IsValid || minimumSpecialDistance < 0 || searchLimit <= 0 || maximumConsecutiveSpecialSteps < 0)
                throw new ArgumentException("Invalid profile identity or search constraints.");
            Id = id;
            Budget = budget ?? throw new ArgumentNullException(nameof(budget));
            var stageArray = (stages ?? throw new ArgumentNullException(nameof(stages))).ToArray();
            var ruleArray = (rules ?? throw new ArgumentNullException(nameof(rules))).ToArray();
            var groups = (groupLimits ?? throw new ArgumentNullException(nameof(groupLimits))).ToArray();
            var reuse = (roomLimits ?? throw new ArgumentNullException(nameof(roomLimits))).ToArray();
            if (stageArray.Length == 0 || stageArray.Any(value => value == null) || stageArray.Select(value => value.Id).Distinct().Count() != stageArray.Length ||
                ruleArray.Any(value => value == null) || ruleArray.Select(value => value.Id).Distinct().Count() != ruleArray.Length ||
                groups.Any(value => value == null) || groups.Select(value => value.Id).Distinct().Count() != groups.Length ||
                reuse.Any(value => value == null) || reuse.Select(value => value.RoomId).Distinct().Count() != reuse.Length)
                throw new ArgumentException("Profile definitions must be non-null and have unique identities.");
            int length = 0;
            foreach (var stage in stageArray) length = checked(length + stage.Length);
            if (ruleArray.Any(value => value.LastStep > length || value.GroupId.HasValue && !groups.Any(group => group.Id == value.GroupId.Value)))
                throw new ArgumentException("A rule window or budget group is outside this profile.");
            var distances = (groupDistances ?? new Dictionary<BudgetGroupId, int>()).ToDictionary(pair => pair.Key, pair => pair.Value);
            if (distances.Any(pair => pair.Value < 0 || !groups.Any(group => group.Id == pair.Key)))
                throw new ArgumentException("Invalid or undeclared group distance.");
            CycleLength = length;
            MinimumSpecialDistance = minimumSpecialDistance;
            MaximumConsecutiveSpecialSteps = maximumConsecutiveSpecialSteps;
            SearchLimit = searchLimit;
            // Stage order is authored progression, unlike the order of independent rules.
            Stages = Array.AsReadOnly(stageArray);
            Rules = Array.AsReadOnly(ruleArray.OrderBy(value => value.Id).ToArray());
            RoomLimits = Array.AsReadOnly(reuse.OrderBy(value => value.RoomId).ToArray());
            GroupLimits = Array.AsReadOnly(groups.OrderBy(value => value.Id).ToArray());
            GroupDistances = new System.Collections.ObjectModel.ReadOnlyDictionary<BudgetGroupId, int>(distances);
            var windows = (ordinaryOverrides ?? Array.Empty<RoomPoolWindow>()).OrderBy(value => value?.FirstStep).ToArray();
            if (windows.Any(value => value == null || value.LastStep > length) ||
                windows.Skip(1).Select((value, index) => value.FirstStep <= windows[index].LastStep).Any(value => value))
                throw new ArgumentException("Resolved ordinary-room override windows must be disjoint and inside the profile.");
            OrdinaryOverrides = Array.AsReadOnly(windows);
            if (!Enum.IsDefined(typeof(OrdinaryRoomDrawPolicy), ordinaryDrawPolicy)) throw new ArgumentOutOfRangeException(nameof(ordinaryDrawPolicy));
            OrdinaryDrawPolicy = ordinaryDrawPolicy;
            DistinctRoomsWithinStep = distinctRoomsWithinStep;
            RelativeRules = Array.AsReadOnly((relativeRules ?? Array.Empty<RoomRelativePlacementRule>()).ToArray());
            if (RelativeRules.Any(rule => rule == null) || RelativeRules.Select(rule => rule.Id).Distinct(StringComparer.Ordinal).Count() != RelativeRules.Count)
                throw new ArgumentException("Relative placement rules must be non-null and unique.");
            if (RelativeRules.Any(rule => rule.CountPerInterval.HasValue && !rule.CountWindowOnly))
            {
                Rules = RoomProfilePlanner.ResolveIntervalCounts(this, contentVariantTemplate);
                // The base intervals keep the existing fingerprint where calculable.
                // Selecting a variant reconstructs the profile and checks its actual budget.
                if (contentVariantTemplate) return;
            }

            var regular = Rules.Where(value => value.GroupId.HasValue && !value.Optional).ToArray();
            var conditional = Rules.Where(value => value.GroupId.HasValue && value.Optional).ToArray();
            long conditionalMin = Math.Max(budget.ConditionalCount.Min, conditional.Sum(value => (long)value.Count.Min));
            long conditionalMax = Math.Min(budget.ConditionalCount.Max, conditional.Sum(value => (long)value.Count.Max));
            if (conditionalMin > conditionalMax || regular.Sum(value => (long)value.Count.Min) + conditionalMin > budget.Count.Max ||
                regular.Sum(value => (long)value.Count.Max) + conditionalMax < budget.Count.Min)
                throw new ArgumentException("Rule count ranges cannot satisfy special total " + budget.Count + " and conditional range " + budget.ConditionalCount + ".");
        }
    }

    public static class RoomProfilePlanner
    {
        public static RoomPlanProblem CreateContinuationPrototype(RoomPlanningProfile profile, uint seed, RoomPlanResult firstCycle)
        {
            if (profile == null || firstCycle == null) throw new ArgumentNullException(nameof(profile));
            if (profile.Budget.Scope != BudgetScope.Cycle || firstCycle.Outcome != RoomPlanOutcome.Success ||
                firstCycle.Placements.Any(value => value.GlobalStep < 1 || value.GlobalStep > profile.CycleLength))
                throw new ArgumentException("Continuation needs a successful first cycle of a cyclic profile.");
            var ruleIds = new HashSet<PlacementRuleId>(profile.Rules.Select(value => value.Id));
            if (firstCycle.Placements.Any(value => value.IsSpecial && !ruleIds.Contains(value.RuleId)))
                throw new ArgumentException("The first cycle belongs to another rule set.");
            int[] counts = profile.Rules.Select(rule => firstCycle.Placements.Count(value => value.RuleId == rule.Id)).ToArray();
            for (int i = 0; i < counts.Length; i++)
                if (counts[i] < profile.Rules[i].Count.Min || counts[i] > profile.Rules[i].Count.Max)
                    throw new ArgumentException("First-cycle counts are outside the profile rules.");
            int optionalCount = profile.Rules.Select((rule, index) => rule.Optional ? counts[index] : 0).Sum();
            if (!profile.Budget.Contains(counts.Where((n, i) => profile.Rules[i].GroupId.HasValue && !profile.Rules[i].Optional).Sum(), optionalCount) || !CanFinishCounts(profile, counts, counts.Length - 1, new Dictionary<BudgetGroupId, int>(), optionalCount, counts.Where((n, i) => profile.Rules[i].GroupId.HasValue).Sum()))
                throw new ArgumentException("First-cycle counts do not satisfy the declared budgets.");
            return new RoomPlanProblem(seed, 0, profile.CycleLength, BuildDemands(profile, 0, counts),
                profile.MinimumSpecialDistance, roomLimits: profile.RoomLimits, stageLimits: profile.Stages.Select(stage => stage.Limit),
                groupDistances: profile.GroupDistances, searchLimit: profile.SearchLimit,
                maximumConsecutiveSpecialSteps: profile.MaximumConsecutiveSpecialSteps, ordinaryDrawPolicy: profile.OrdinaryDrawPolicy,
                distinctRoomsWithinStep: profile.DistinctRoomsWithinStep, relativeRules: profile.RelativeRules,
                relativeRepeats: profile.Budget.Scope == BudgetScope.Cycle);
        }

        public static RoomPlanResult Solve(RoomPlanningProfile profile, uint seed, int cycleIndex = 0,
            IEnumerable<RoomPlacement> boundaries = null, IReadOnlyDictionary<RoomId, int> priorRooms = null,
            IReadOnlyDictionary<BudgetGroupId, int> priorGroups = null)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            // Cyclic runs already use their independently verified continuation witness.
            if (profile.Budget.Scope == BudgetScope.Cycle)
                return SolveWithinBudget(profile, seed, cycleIndex, boundaries, priorRooms, priorGroups);

            var frozenBoundaries = (boundaries ?? Array.Empty<RoomPlacement>()).ToArray();
            var frozenRooms = priorRooms?.ToDictionary(pair => pair.Key, pair => pair.Value);
            var frozenGroups = priorGroups?.ToDictionary(pair => pair.Key, pair => pair.Value);
            // Prove feasibility independently of the run seed. Random exploration
            // may diversify the result but cannot discard this verified solution.
            var verified = SolveWithinBudget(profile, 0, cycleIndex, frozenBoundaries, frozenRooms, frozenGroups);
            if (verified.Outcome != RoomPlanOutcome.Success)
                return new RoomPlanResult(verified.Outcome, Array.Empty<RoomPlacement>(), verified.EvaluatedCandidates,
                    "Seed-independent feasibility verification did not produce a layout (requested seed=" +
                    seed.ToString(CultureInfo.InvariantCulture) + "). " + verified.Diagnostic);
            if (seed == 0) return verified;

            int remaining = profile.SearchLimit - verified.EvaluatedCandidates;
            if (remaining <= 0) return KeepVerified(verified.EvaluatedCandidates);
            var exploration = new RoomPlanningProfile(profile.Id, profile.Budget, profile.Stages, profile.Rules,
                profile.RoomLimits, profile.GroupLimits, profile.GroupDistances, profile.MinimumSpecialDistance, remaining,
                profile.MaximumConsecutiveSpecialSteps, profile.OrdinaryOverrides, profile.OrdinaryDrawPolicy, profile.DistinctRoomsWithinStep, profile.RelativeRules);
            var alternative = SolveWithinBudget(exploration, seed, cycleIndex, frozenBoundaries, frozenRooms, frozenGroups);
            int evaluated = checked(verified.EvaluatedCandidates + alternative.EvaluatedCandidates);
            return alternative.Outcome == RoomPlanOutcome.Success
                ? new RoomPlanResult(RoomPlanOutcome.Success, alternative.Placements, evaluated, alternative.Diagnostic)
                : KeepVerified(evaluated);

            RoomPlanResult KeepVerified(int used) =>
                new RoomPlanResult(RoomPlanOutcome.Success, verified.Placements, used,
                    "The verified feasible layout was kept within the original search budget. [profile=" + profile.Id +
                    "; seed=" + seed.ToString(CultureInfo.InvariantCulture) + "; evaluated=" + used.ToString(CultureInfo.InvariantCulture) +
                    "/" + profile.SearchLimit.ToString(CultureInfo.InvariantCulture) + "]");
        }

        internal static RoomPlanResult ExploreContinuation(RoomPlanningProfile profile, uint seed, int cycleIndex,
            IEnumerable<RoomPlacement> boundaries, IReadOnlyDictionary<RoomId, int> priorRooms,
            IReadOnlyDictionary<BudgetGroupId, int> priorGroups, int searchLimit, int[] witnessCounts,
            IReadOnlyList<RoomPlacementDemand> witnessDemands) =>
            SolveWithinBudget(profile, seed, cycleIndex, boundaries, priorRooms, priorGroups, searchLimit, witnessCounts, witnessDemands);

        private static RoomPlanResult SolveWithinBudget(RoomPlanningProfile profile, uint seed, int cycleIndex,
            IEnumerable<RoomPlacement> boundaries, IReadOnlyDictionary<RoomId, int> priorRooms,
            IReadOnlyDictionary<BudgetGroupId, int> priorGroups, int? budgetOverride = null, int[] witnessCounts = null,
            IReadOnlyList<RoomPlacementDemand> witnessDemands = null)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (cycleIndex < 0 || profile.Budget.Scope == BudgetScope.Run && cycleIndex != 0)
                throw new ArgumentException("A finite run budget is not a recurring cycle budget.");
            var groupHistory = (priorGroups ?? new Dictionary<BudgetGroupId, int>()).ToDictionary(pair => pair.Key, pair => pair.Value);
            if (groupHistory.Any(pair => !pair.Key.IsValid || pair.Value < 0 || !profile.GroupLimits.Any(group => group.Id == pair.Key)) ||
                cycleIndex > 0 && profile.GroupLimits.Any(group => group.Scope == BudgetScope.Run && !groupHistory.ContainsKey(group.Id)))
                throw new ArgumentException("Run-scoped groups require validated persisted counts.");
            RoomPlacement[] frozenBoundaries = (boundaries ?? Array.Empty<RoomPlacement>()).ToArray();
            if (frozenBoundaries.Any(value => value == null)) throw new ArgumentException("A boundary placement is missing.");
            int lastStep = checked((cycleIndex + 1) * profile.CycleLength);
            foreach (var group in profile.GroupLimits.Where(value => value.Scope == BudgetScope.Run))
            {
                groupHistory.TryGetValue(group.Id, out int previous);
                long occupied = (long)previous + frozenBoundaries.Count(value => value.GlobalStep > lastStep && value.GroupId == group.Id);
                if (occupied > group.Count.Max)
                    return new RoomPlanResult(RoomPlanOutcome.Infeasible, Array.Empty<RoomPlacement>(), 0, "Past and future allocations exceed a run-scoped group limit.");
                groupHistory[group.Id] = (int)occupied;
            }
            var prior = (priorRooms ?? new Dictionary<RoomId, int>()).ToDictionary(pair => pair.Key, pair => pair.Value);
            int count = profile.Rules.Count;
            var chosen = new int[count];
            var next = new long[count];
            var offsets = new long[count];
            for (int i = 0; i < count; i++)
            {
                var rule = profile.Rules[i];
                if (rule.Count.IsExact) continue;
                var rng = RoomPlanRandom.For(seed, "room-rule-count", profile.Id.Value + "/" + cycleIndex.ToString(CultureInfo.InvariantCulture) + "/" + rule.Id.Value);
                offsets[i] = (long)rng.Below((ulong)((long)rule.Count.Max - rule.Count.Min + 1));
            }
            int searchLimit = budgetOverride ?? profile.SearchLimit;
            int remaining = searchLimit;
            string lastFailure = string.Empty;
            long regularMinimum = profile.Rules.Where(rule => rule.GroupId.HasValue && !rule.Optional).Sum(rule => (long)rule.Count.Min);
            long regularMaximum = profile.Rules.Where(rule => rule.GroupId.HasValue && !rule.Optional).Sum(rule => (long)rule.Count.Max);
            long slotCapacity = profile.MinimumSpecialDistance > 0 ? MaximumSpecialPositions(profile) :
                profile.Stages.Sum(stage => (long)stage.Length * stage.DoorCount * 2);
            var specialRooms = profile.Rules.Where(rule => rule.GroupId.HasValue).SelectMany(rule => rule.Rooms).Select(room => room.RoomId).Distinct().ToArray();
            var roomCaps = profile.RoomLimits.ToDictionary(limit => limit.RoomId);
            if (specialRooms.All(roomCaps.ContainsKey))
                slotCapacity = Math.Min(slotCapacity, specialRooms.Sum(room => (long)roomCaps[room].CycleCount.Max));
            long stageCapacity = profile.Stages.Sum(stage => (long)stage.Limit.MaximumTotal);
            long groupCapacity = profile.GroupLimits.Sum(group => (long)group.Count.Max -
                (group.Scope == BudgetScope.Run && groupHistory.TryGetValue(group.Id, out int used) ? used : 0));
            int optionalMinimum = checked((int)Math.Max(profile.Budget.ConditionalCount.Min, profile.Rules.Where(rule => rule.Optional).Sum(rule => (long)rule.Count.Min)));
            int optionalMaximum = checked((int)Math.Min(profile.Budget.ConditionalCount.Max, profile.Rules.Where(rule => rule.Optional).Sum(rule => (long)rule.Count.Max)));
            int totalMinimum = checked((int)Math.Max(profile.Budget.Count.Min, regularMinimum + optionalMinimum));
            int totalMaximum = checked((int)Math.Min(profile.Budget.Count.Max, Math.Min(regularMaximum + optionalMaximum, Math.Min(slotCapacity, Math.Min(stageCapacity, groupCapacity)))));
            bool anyBudgetExceeded = false;
            long totalsLeft = Math.Max(0, (long)totalMaximum - totalMinimum + 1);
            foreach (int totalTarget in CountChoices(totalMinimum, totalMaximum, "room-total-count"))
            {
                if (remaining <= 0) return Finish(RoomPlanOutcome.SearchBudgetExceeded, "The shared count/placement budget was exhausted.");
                int totalFloor = remaining - Math.Max(1, (int)(remaining / totalsLeft--));
                int conditionalMin = Math.Max(optionalMinimum, (int)Math.Max(0, (long)totalTarget - regularMaximum));
                int conditionalMax = Math.Min(optionalMaximum, (int)Math.Max(0, (long)totalTarget - regularMinimum));
                long conditionalsLeft = Math.Max(0, (long)conditionalMax - conditionalMin + 1);
                foreach (int optionalTarget in CountChoices(conditionalMin, conditionalMax, "room-conditional-count"))
                {
                    if (remaining <= totalFloor) break;
                    int attemptFloor = remaining - Math.Max(1, (int)((remaining - totalFloor) / conditionalsLeft--));
                    int slice = profile.Rules.All(rule => rule.Count.IsExact) ? remaining - attemptFloor :
                        Math.Max(1, (remaining - attemptFloor) / 8);
                    var deferred = new Queue<RoomPlanner.Search>();
                    int countDecisions = 0;
                    Array.Clear(next, 0, next.Length);
                    int index = 0;
                    while (index >= 0)
                    {
                        if (remaining <= attemptFloor) { anyBudgetExceeded = true; break; }
                        if (deferred.Count > 0 && countDecisions >= slice)
                        {
                            var paused = deferred.Dequeue();
                            var resumed = Advance(paused);
                            if (resumed.Outcome == RoomPlanOutcome.Success) return Success(resumed);
                            if (!paused.IsComplete) deferred.Enqueue(paused);
                            countDecisions = 0;
                            continue;
                        }
                        if (index == count)
                        {
                            // Let an earlier vector finish before admitting another stack;
                            // short slices must not leave every easy vector half explored.
                            if (deferred.Count > 0)
                            {
                                var paused = deferred.Dequeue();
                                var resumed = Advance(paused);
                                if (resumed.Outcome == RoomPlanOutcome.Success) return Success(resumed);
                                if (!paused.IsComplete) deferred.Enqueue(paused);
                                if (remaining <= attemptFloor) { anyBudgetExceeded = true; break; }
                            }
                            // Witness validation already built these immutable domains for
                            // this profile and cycle when the same counts were selected.
                            var demands = witnessDemands != null && chosen.SequenceEqual(witnessCounts)
                                ? witnessDemands : BuildDemands(profile, cycleIndex, chosen);
                            if (demands == null) { index--; continue; }
                            var problem = new RoomPlanProblem(seed, cycleIndex, profile.CycleLength, demands,
                                profile.MinimumSpecialDistance, frozenBoundaries, profile.RoomLimits, profile.Stages.Select(stage => stage.Limit),
                                profile.GroupDistances, prior, searchLimit: remaining - attemptFloor,
                                maximumConsecutiveSpecialSteps: profile.MaximumConsecutiveSpecialSteps, ordinaryDrawPolicy: profile.OrdinaryDrawPolicy,
                                distinctRoomsWithinStep: profile.DistinctRoomsWithinStep, relativeRules: profile.RelativeRules,
                relativeRepeats: profile.Budget.Scope == BudgetScope.Cycle);
                            var search = new RoomPlanner.Search(problem);
                            var result = Advance(search);
                            if (result.Outcome == RoomPlanOutcome.Success) return Success(result);
                            if (!search.IsComplete) deferred.Enqueue(search);
                            countDecisions = 0;
                            index--; continue;
                        }
                        var current = profile.Rules[index];
                        long width = (long)current.Count.Max - current.Count.Min + 1;
                        if (next[index] == width) { next[index] = 0; index--; continue; }
                        remaining--;
                        countDecisions++;
                        chosen[index] = checked(current.Count.Min + (int)((offsets[index] + next[index]++) % width));
                        if (!CanFinishCounts(profile, chosen, index, groupHistory, optionalTarget, totalTarget)) continue;
                        index++;
                        if (index < count) next[index] = 0;
                    }
                    // Continue the same stacks after count enumeration; even a single
                    // feasible vector can spend the remaining budget without a restart.
                    while (deferred.Count > 0 && remaining > attemptFloor)
                    {
                        var search = deferred.Dequeue();
                        var result = Advance(search);
                        if (result.Outcome == RoomPlanOutcome.Success) return Success(result);
                        if (!search.IsComplete) deferred.Enqueue(search);
                    }
                    if (deferred.Count > 0) anyBudgetExceeded = true;

                    RoomPlanResult Advance(RoomPlanner.Search search)
                    {
                        int before = search.EvaluatedCandidates;
                        var result = search.Advance(slice, remaining - attemptFloor);
                        remaining -= result.EvaluatedCandidates - before;
                        lastFailure = result.Diagnostic;
                        countDecisions = 0;
                        if (result.Outcome == RoomPlanOutcome.SearchBudgetExceeded && search.IsComplete) anyBudgetExceeded = true;
                        return result;
                    }
                }
            }
            return Finish(anyBudgetExceeded ? RoomPlanOutcome.SearchBudgetExceeded : RoomPlanOutcome.Infeasible,
                (anyBudgetExceeded ? "Unresolved count targets reached the shared search budget. " : "No legal count and position allocation. ") + lastFailure);

            IEnumerable<int> CountChoices(int min, int max, string domain)
            {
                if (min > max) yield break;
                if (min == max)
                {
                    yield return min;
                    yield break;
                }
                long width = (long)max - min + 1;
                var rng = RoomPlanRandom.For(seed, domain, profile.Id.Value + "/" + cycleIndex.ToString(CultureInfo.InvariantCulture));
                // Sparse Fisher-Yates: a seeded order of totals, without allocating an unbounded range.
                var swaps = new Dictionary<long, long>();
                for (long left = width; left > 0; left--)
                {
                    long pick = left == 1 ? 0 : (long)rng.Below((ulong)left);
                    long value = swaps.TryGetValue(pick, out long mapped) ? mapped : pick;
                    long last = left - 1;
                    swaps[pick] = swaps.TryGetValue(last, out long tail) ? tail : last;
                    swaps.Remove(last);
                    yield return checked(min + (int)value);
                }
            }

            RoomPlanResult Finish(RoomPlanOutcome outcome, string message) =>
                new RoomPlanResult(outcome, Array.Empty<RoomPlacement>(), searchLimit - remaining,
                    message + " [profile=" + profile.Id + "; seed=" + seed.ToString(CultureInfo.InvariantCulture) +
                    "; cycle=" + cycleIndex.ToString(CultureInfo.InvariantCulture) + "; specialRange=" + profile.Budget.Count +
                    "; evaluated=" + (searchLimit - remaining).ToString(CultureInfo.InvariantCulture) + "/" +
                    searchLimit.ToString(CultureInfo.InvariantCulture) + "]");

            RoomPlanResult Success(RoomPlanResult result) =>
                new RoomPlanResult(RoomPlanOutcome.Success, result.Placements, searchLimit - remaining,
                    anyBudgetExceeded ? "A bounded count attempt exhausted its share; another count inside the declared range was selected." : string.Empty);
        }

        private static long MaximumSpecialPositions(RoomPlanningProfile profile)
        {
            var stages = new RoomPlanningStage[profile.CycleLength];
            int cursor = 0;
            foreach (var stage in profile.Stages)
                for (int step = 0; step < stage.Length; step++) stages[cursor++] = stage;
            var fixedRules = profile.Rules.Where(rule => rule.Count.Min > 0 && rule.FirstStep == rule.LastStep &&
                rule.Rooms.Any(room => room.FirstStep <= rule.FirstStep && room.LastStep >= rule.FirstStep)).ToArray();
            var positions = new SortedSet<int>();
            foreach (var rule in profile.Rules.Where(rule => rule.GroupId.HasValue && rule.Count.Max > 0))
            for (int step = rule.FirstStep; step <= rule.LastStep; step++)
            {
                if (!rule.Rooms.Any(room => room.FirstStep <= step && room.LastStep >= step)) continue;
                var stage = stages[step - 1];
                for (int door = 0; door < (rule.SingleDoor ? 1 : stage.DoorCount); door++)
                {
                    if (rule.RequiredDoorIndex.HasValue && rule.RequiredDoorIndex.Value != door) continue;
                    bool blocked = fixedRules.Any(fixedRule =>
                    {
                        if (fixedRule.Id == rule.Id) return false;
                        long distance = Math.Abs((long)step - fixedRule.FirstStep);
                        if (fixedRule.GroupId.HasValue)
                        {
                            int gap = profile.MinimumSpecialDistance;
                            if (fixedRule.GroupId == rule.GroupId && profile.GroupDistances.TryGetValue(rule.GroupId.Value, out int groupGap))
                                gap = Math.Max(gap, groupGap);
                            if (distance < gap) return true;
                        }
                        if (distance != 0) return false;
                        if (fixedRule.SingleDoor || rule.SingleDoor) return true;
                        int? fixedDoor = fixedRule.RequiredDoorIndex ?? (stage.DoorCount == 1 ? 0 : (int?)null);
                        return fixedRule.Optional == rule.Optional && fixedDoor == door;
                    });
                    if (!blocked) { positions.Add(step); break; }
                }
            }
            // This is an upper bound over all rule pools, including rules that may
            // draw zero. Reject impossible totals before enumerating their count vectors.
            if (profile.MaximumConsecutiveSpecialSteps == 0) return 0;
            if (profile.MinimumSpecialDistance > 1)
            {
                long previous = long.MinValue / 2, capacity = 0;
                foreach (int step in positions)
                    if ((long)step - previous >= profile.MinimumSpecialDistance) { previous = step; capacity++; }
                return capacity;
            }
            long total = 0, run = 0, block = (long)profile.MaximumConsecutiveSpecialSteps + 1;
            int last = -1;
            foreach (int step in positions)
            {
                if ((long)step - last > 1) { total += run / block * (block - 1) + Math.Min(block - 1, run % block); run = 0; }
                run++; last = step;
            }
            return total + run / block * (block - 1) + Math.Min(block - 1, run % block);
        }

        private static bool CanFinishCounts(RoomPlanningProfile profile, int[] chosen, int through,
            IReadOnlyDictionary<BudgetGroupId, int> history, int optionalTarget, int totalTarget)
        {
            foreach (bool optional in new[] { false, true })
            {
                long minimum = 0, maximum = 0;
                for (int i = 0; i < profile.Rules.Count; i++)
                {
                    var rule = profile.Rules[i];
                    if (!rule.GroupId.HasValue || rule.Optional != optional) continue;
                    minimum += i <= through ? chosen[i] : rule.Count.Min;
                    maximum += i <= through ? chosen[i] : rule.Count.Max;
                }
                int target = optional ? optionalTarget : totalTarget - optionalTarget;
                if (minimum > target || maximum < target) return false;
            }
            foreach (var group in profile.GroupLimits)
            {
                history.TryGetValue(group.Id, out int previous);
                long total = group.Scope == BudgetScope.Run ? previous : 0;
                for (int i = 0; i < profile.Rules.Count; i++)
                    if (profile.Rules[i].GroupId == group.Id)
                        total += i <= through ? chosen[i] : profile.Rules[i].Count.Min;
                long maximum = group.Scope == BudgetScope.Run ? previous : 0;
                for (int i = 0; i < profile.Rules.Count; i++)
                    if (profile.Rules[i].GroupId == group.Id) maximum += i <= through ? chosen[i] : profile.Rules[i].Count.Max;
                if (total > group.Count.Max || maximum < group.Count.Min) return false;
            }
            return true;
        }

        // Bound total occurrences for the existing quota solver. The placement check
        // verifies the exact count of every interval once its actual anchors are known.
        internal static IReadOnlyList<RoomPlanningRule> ResolveIntervalCounts(RoomPlanningProfile profile, bool contentVariantTemplate)
        {
            var scoped = profile.RelativeRules.Where(rule => rule.CountPerInterval.HasValue && !rule.CountWindowOnly)
                .ToDictionary(rule => rule.Target.Rules.Single());
            var mandatory = new HashSet<PlacementRuleId>(profile.Rules
                .Where(rule => !scoped.ContainsKey(rule.Id) && rule.Count.Min > 0).Select(rule => rule.Id));
            var representatives = profile.Rules.Select(rule =>
                (scoped.TryGetValue(rule.Id, out var relative) ? relative.CountPerInterval.Value.Max : rule.Count.Max) > 0 ? 1 : 0).ToArray();
            var demands = BuildDemands(profile, 0, representatives, skipUnavailableRules: true);
            if (demands == null)
            {
                if (contentVariantTemplate) return profile.Rules;
                throw new ArgumentException("A room pool has no eligible ordinary room for a planned step.");
            }

            return Array.AsReadOnly(profile.Rules.Select(rule =>
            {
                if (!scoped.TryGetValue(rule.Id, out var relative)) return rule;
                var selector = relative.Start.Selector;
                var possible = new HashSet<int>();
                var guaranteed = new HashSet<int>();
                foreach (var demand in demands)
                {
                    var matches = demand.Options.Where(option => selector.Matches(demand, option)).ToArray();
                    foreach (var option in matches) possible.Add(option.GlobalStep);
                    if (matches.Length == demand.Options.Count && !demand.FillOnlyIfEmpty && mandatory.Contains(demand.RuleId) &&
                        matches.All(option => option.GlobalStep == matches[0].GlobalStep))
                        guaranteed.Add(matches[0].GlobalStep);
                }

                var perInterval = relative.CountPerInterval.Value;
                long minimum = (long)Math.Max(0, guaranteed.Count - 1) * perInterval.Min;
                // An interval can straddle each boundary of a repeating cycle.
                int possibleIntervals = Math.Max(0, possible.Count + (profile.Budget.Scope == BudgetScope.Cycle ? 1 : -1));
                long maximum = Math.Min(profile.Budget.Count.Max, (long)possibleIntervals * perInterval.Max);
                if (minimum > maximum)
                {
                    if (contentVariantTemplate) return rule;
                    throw new ArgumentException("Relative rule '" + relative.DisplayName + "' requires at least " + minimum +
                        " entrances across its intervals, outside the special room budget.");
                }
                return new RoomPlanningRule(rule.Id, rule.GroupId, rule.Optional, rule.SingleDoor, rule.FirstStep, rule.LastStep,
                    (int)minimum, (int)maximum, rule.Rooms, rule.RequiredDoorIndex);
            }).ToArray());
        }

        internal static IReadOnlyList<RoomPlacementDemand> BuildDemands(RoomPlanningProfile profile, int cycleIndex, int[] counts,
            bool skipUnavailableRules = false)
        {
            int offset = checked(cycleIndex * profile.CycleLength);
            var stages = new RoomPlanningStage[profile.CycleLength];
            var demands = new List<RoomPlacementDemand>();
            int cursor = 0;
            foreach (var stage in profile.Stages)
            {
                var baseRule = new PlacementRuleId(Derive(profile.Id, "base-rule", stage.Id.Value));
                for (int local = 0; local < stage.Length; local++)
                {
                    int step = checked(offset + cursor + 1);
                    stages[cursor++] = stage;
                    var ordinaryPool = profile.OrdinaryOverrides.FirstOrDefault(window => window.FirstStep <= cursor && window.LastStep >= cursor)?.Rooms
                        ?? stage.OrdinaryRooms;
                    var eligibleOrdinary = ordinaryPool.Where(room => room.FirstStep <= cursor && room.LastStep >= cursor).ToArray();
                    if (eligibleOrdinary.Length == 0) return null;
                    for (int door = 0; door < stage.DoorCount; door++)
                    {
                        var options = Array.AsReadOnly(eligibleOrdinary.Select(room =>
                            new RoomPlacementOption(step, door, stage.Id, room.RoomId, room.Weight)).ToArray());
                        demands.Add(RoomPlacementDemand.FromOrderedOptions(Derive(profile.Id, "base", step.ToString(CultureInfo.InvariantCulture) + "/" +
                            door.ToString(CultureInfo.InvariantCulture)), baseRule, options, fillOnlyIfEmpty: true));
                    }
                }
            }
            for (int index = 0; index < profile.Rules.Count; index++)
            {
                var rule = profile.Rules[index];
                if (counts[index] == 0) continue;
                var options = new List<RoomPlacementOption>();
                for (int local = rule.FirstStep; local <= rule.LastStep; local++)
                {
                    var stage = stages[local - 1];
                    for (int door = 0; door < (rule.SingleDoor ? 1 : stage.DoorCount); door++)
                    {
                        if (rule.RequiredDoorIndex.HasValue && rule.RequiredDoorIndex.Value != door) continue;
                        options.AddRange(rule.Rooms.Where(room => room.FirstStep <= local && room.LastStep >= local)
                            .Select(room => new RoomPlacementOption(checked(offset + local), door,
                            stage.Id, room.RoomId, room.Weight, rule.SingleDoor)));
                    }
                }
                if (options.Count == 0)
                {
                    if (skipUnavailableRules) continue;
                    return null;
                }
                var frozen = options.AsReadOnly();
                for (int ordinal = 0; ordinal < counts[index]; ordinal++)
                    demands.Add(RoomPlacementDemand.FromOrderedOptions(Derive(profile.Id, "placement", rule.Id.Value + "/" +
                        cycleIndex.ToString(CultureInfo.InvariantCulture) + "/" + ordinal.ToString(CultureInfo.InvariantCulture)),
                        rule.Id, frozen, rule.GroupId, rule.Optional, requiredForContinuation: !rule.Optional || ordinal < rule.Count.Min || profile.Budget.ConditionalCount.Min > 0 ||
                            profile.GroupLimits.Any(group => group.Id == rule.GroupId && group.Count.Min > 0) ||
                            profile.RoomLimits.Any(limit => limit.CycleCount.Min > 0 && rule.Rooms.Any(room => room.RoomId == limit.RoomId))));
            }
            return demands;
        }

        private static string Derive(GenerationProfileId profile, string domain, string coordinate)
        {
            using var sha = SHA256.Create();
            byte[] digest = sha.ComputeHash(Encoding.UTF8.GetBytes("pob.room-profile/v1/" + profile.Value + "/" + domain + "/" + coordinate));
            return string.Concat(digest.Take(16).Select(value => value.ToString("x2", CultureInfo.InvariantCulture)));
        }
    }
}
