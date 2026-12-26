using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.Rooms
{
    public static class RoomCycleContinuation
    {
        // The proof seed is not a run seed. Its canonical identity can be revalidated on
        // restore without regenerating any committed run door, reward or branch decision.
        public static PeriodicRoomWitness Prove(RoomPlanningProfile proofProfile, string rulesFingerprint, int maximumPeriodCycles)
        {
            var first = RoomProfilePlanner.Solve(proofProfile, 0);
            if (first.Outcome != RoomPlanOutcome.Success) throw new InvalidOperationException("Cannot construct the cycle proof: " + first.Diagnostic);
            var prototype = RoomProfilePlanner.CreateContinuationPrototype(proofProfile, 0, first);
            if (!PeriodicRoomWitness.TryBuild(prototype, rulesFingerprint, proofProfile.GroupLimits, maximumPeriodCycles,
                    out var witness, out var outcome, out string diagnostic))
                throw new InvalidOperationException("Unproven endless continuation (" + outcome + "): " + diagnostic);
            if (proofProfile.RelativeRules.Any(rule => rule.CountPerInterval.HasValue))
            {
                var opening = Freeze(proofProfile, 0, 0, witness, rulesFingerprint, Array.Empty<RoomPlacement>(),
                    new Dictionary<BudgetGroupId, int>());
                if (opening.Outcome != RoomPlanOutcome.Success)
                    throw new InvalidOperationException("Cannot construct an opening cycle without past anchors: " + opening.Diagnostic);
            }
            return witness;
        }

        public static void ValidateSharedWitness(RoomPlanningProfile profile, PeriodicRoomWitness witness)
        {
            if (witness == null) throw new ArgumentNullException(nameof(witness));
            string fingerprint = witness.RulesFingerprint;
            var priorGroups = profile.GroupLimits.Where(group => group.Scope == BudgetScope.Run).ToDictionary(group => group.Id, _ => 0);
            var opening = Freeze(profile, 0, 0, witness, fingerprint, Array.Empty<RoomPlacement>(), priorGroups);
            if (opening.Outcome != RoomPlanOutcome.Success)
                throw new InvalidOperationException("Opening cycle: " + opening.Diagnostic);

            var priorRooms = new Dictionary<RoomId, int>();
            for (int phase = 0; phase < witness.PeriodCycles; phase++)
            {
                // Start in the established period so every phase has its actual preceding anchors.
                int cycle = checked(witness.PeriodCycles + phase);
                var past = Enumerable.Range(phase, witness.PeriodCycles)
                    .SelectMany(index => witness.CycleTemplate(index, fingerprint));
                var boundaries = past.Concat(witness.BoundaryAfter(cycle, fingerprint)).ToArray();
                var known = Realize(profile, 0, cycle, witness.CycleTemplate(cycle, fingerprint), boundaries, priorRooms, priorGroups, out _, out _);
                if (known.Outcome != RoomPlanOutcome.Success)
                    throw new InvalidOperationException("Recurring phase " + (phase + 1) + ": " + known.Diagnostic);
            }
        }

        public static RoomPlanResult Freeze(RoomPlanningProfile profile, uint seed, int cycleIndex, PeriodicRoomWitness witness,
            string rulesFingerprint, IEnumerable<RoomPlacement> committedHistory,
            IReadOnlyDictionary<BudgetGroupId, int> priorGroupCounts)
        {
            if (profile == null || witness == null || committedHistory == null || priorGroupCounts == null)
                throw new ArgumentNullException(nameof(profile));
            if (profile.Budget.Scope != BudgetScope.Cycle || cycleIndex < 0 || profile.CycleLength != witness.CycleLength || witness.RulesFingerprint != rulesFingerprint)
                throw new ArgumentException("Cycle proof and requested profile do not agree.");
            int first = checked(cycleIndex * profile.CycleLength + 1);
            var past = committedHistory.ToArray();
            if (past.Any(row => row == null || row.GlobalStep >= first)) throw new ArgumentException("History must precede the current cycle.");
            var priorRooms = profile.RoomLimits.ToDictionary(limit => limit.RoomId, limit => past.Count(row => row.RoomId == limit.RoomId));
            var future = witness.BoundaryAfter(cycleIndex, rulesFingerprint);
            var boundaries = past.Where(row => (long)row.GlobalStep >= (long)first - witness.BoundaryDistance).Concat(future).ToArray();
            var template = witness.CycleTemplate(cycleIndex, rulesFingerprint);
            var known = Realize(profile, seed, cycleIndex, template, boundaries, priorRooms, priorGroupCounts,
                out var witnessCounts, out var witnessDemands);
            bool findOpening = known.Outcome != RoomPlanOutcome.Success && cycleIndex == 0 &&
                profile.RelativeRules.Any(rule => rule.CountPerInterval.HasValue);
            if (known.Outcome != RoomPlanOutcome.Success && !findOpening) return known;
            int remaining = profile.SearchLimit - known.EvaluatedCandidates;
            if (remaining <= 0) return known;
            // A periodic template can rely on a preceding cycle. The run opener
            // uses a deterministic search with no past and the reserved future.
            var alternative = RoomProfilePlanner.ExploreContinuation(profile, findOpening ? 0 : seed, cycleIndex,
                boundaries, priorRooms, priorGroupCounts, remaining, witnessCounts, witnessDemands);
            int evaluated = checked(known.EvaluatedCandidates + alternative.EvaluatedCandidates);
            if (alternative.Outcome == RoomPlanOutcome.Success)
                return new RoomPlanResult(RoomPlanOutcome.Success, alternative.Placements, evaluated, string.Empty);
            if (findOpening)
                return new RoomPlanResult(alternative.Outcome, Array.Empty<RoomPlacement>(), evaluated,
                    "The opening cycle cannot join the verified continuation. " + alternative.Diagnostic);
            return new RoomPlanResult(RoomPlanOutcome.Success, known.Placements, evaluated,
                "The validated continuation witness was selected within the original search budget.");
        }

        // During legacy replay these profiles depend on the preceding layout, not on choices
        // in the historical opportunity ledger. Keep the sequential path for other profiles.
        public static bool TryFreezeReplayWindow(RoomPlanCycle previousCycle, IReadOnlyList<RoomPlanningProfile> profiles,
            uint seed, PeriodicRoomWitness witness, int workers, CancellationToken cancellation, out RoomPlanResult[] plans)
        {
            cancellation.ThrowIfCancellationRequested();
            plans = null;
            if (witness == null || workers < 2 || profiles.Count == 0 || previousCycle.Length != witness.CycleLength ||
                witness.BoundaryDistance > witness.CycleLength ||
                profiles.Any(profile => profile.CycleLength != witness.CycleLength ||
                    profile.Budget.Scope != BudgetScope.Cycle || profile.GroupLimits.Any(group => group.Scope != BudgetScope.Cycle) ||
                    profile.RoomLimits.Count != 0 || profile.RelativeRules.Count != 0 || profile.MinimumSpecialDistance > 1))
                return false;

            int firstIndex = checked(previousCycle.Index + 1);
            IReadOnlyList<RoomPlacement> past = previousCycle.Doors.Select(door => door.Placement).ToArray();
            var noRunCounts = new Dictionary<BudgetGroupId, int>();
            var guesses = new RoomPlanResult[profiles.Count];
            Parallel.For(0, profiles.Count, new ParallelOptions
            {
                MaxDegreeOfParallelism = workers,
                CancellationToken = cancellation
            }, index =>
            {
                try
                {
                    guesses[index] = Freeze(profiles[index], seed, checked(firstIndex + index), witness, witness.RulesFingerprint,
                        index == 0 ? past : Array.Empty<RoomPlacement>(), noRunCounts);
                }
                catch (Exception error) when (error is ArgumentException || error is InvalidOperationException ||
                    error is KeyNotFoundException || error is OverflowException)
                {
                    // An inconclusive prediction is tried with the actual predecessor below.
                }
            });

            for (int index = 0; index < profiles.Count; index++)
            {
                cancellation.ThrowIfCancellationRequested();
                int cycle = checked(firstIndex + index);
                var profile = profiles[index];
                var plan = guesses[index];
                if (plan == null || index != 0 && (plan.Outcome != RoomPlanOutcome.Success || !CanOmitPast(profile, cycle, past)))
                    plan = Freeze(profile, seed, cycle, witness, witness.RulesFingerprint, past, noRunCounts);
                if (plan.Outcome != RoomPlanOutcome.Success) return false;
                guesses[index] = plan;
                past = plan.Placements;
            }
            plans = guesses;
            return true;
        }

        private static bool CanOmitPast(RoomPlanningProfile profile, int cycle, IReadOnlyList<RoomPlacement> past)
        {
            // With a special gap of at most one, only same-group spacing or a
            // consecutive run touching the seam can see a preceding placement.
            long offset = (long)cycle * profile.CycleLength;
            bool adjacentSpecial = profile.MaximumConsecutiveSpecialSteps != int.MaxValue &&
                past.Any(placement => placement.IsSpecial && placement.GlobalStep == offset);
            foreach (var rule in profile.Rules)
            {
                if (!rule.GroupId.HasValue || rule.Count.Max == 0) continue;
                var group = rule.GroupId.Value;
                profile.GroupDistances.TryGetValue(group, out int gap);
                if (!adjacentSpecial && gap <= 1) continue;

                int first = int.MaxValue;
                foreach (var room in rule.Rooms)
                {
                    int step = Math.Max(rule.FirstStep, room.FirstStep);
                    if (step <= Math.Min(rule.LastStep, room.LastStep)) first = Math.Min(first, step);
                }

                if (adjacentSpecial && first == 1) return false;
                if (gap > 1 && past.Any(placement => placement.GroupId == group && offset + first - placement.GlobalStep < gap))
                    return false;
            }
            return true;
        }

        private static RoomPlanResult Realize(RoomPlanningProfile profile, uint seed, int cycleIndex,
            IReadOnlyList<RoomPlacement> template, RoomPlacement[] boundaries, IReadOnlyDictionary<RoomId, int> priorRooms,
            IReadOnlyDictionary<BudgetGroupId, int> priorGroups, out int[] witnessCounts,
            out IReadOnlyList<RoomPlacementDemand> witnessDemands)
        {
            witnessDemands = null;
            RoomPlanResult Reject(string reason) => new RoomPlanResult(RoomPlanOutcome.ContinuationUnproven,
                Array.Empty<RoomPlacement>(), 0, reason);
            int[] counts = profile.Rules.Select(rule => template.Count(row => row.RuleId == rule.Id)).ToArray();
            witnessCounts = counts;
            if (profile.Rules.Where((rule, i) => counts[i] < rule.Count.Min || counts[i] > rule.Count.Max).Any() ||
                !profile.Budget.Contains(template.Count(row => row.IsSpecial && !row.Optional), template.Count(row => row.Optional)))
                return Reject("Witness does not satisfy this profile's declared counts.");
            foreach (var group in profile.GroupLimits)
            {
                long occupied = template.Count(row => row.GroupId == group.Id);
                if (group.Scope == BudgetScope.Run)
                {
                    if (cycleIndex > 0 && !priorGroups.ContainsKey(group.Id)) throw new ArgumentException("Missing run-scoped group count.");
                    priorGroups.TryGetValue(group.Id, out int previous);
                    if (previous < 0) throw new ArgumentException("Negative run-scoped group count.");
                    occupied += (long)previous + boundaries.Count(row => row.GlobalStep > (cycleIndex + 1L) * profile.CycleLength && row.GroupId == group.Id);
                }
                if (occupied > group.Count.Max || group.Scope == BudgetScope.Cycle && occupied < group.Count.Min) return Reject("Witness is outside a persisted group range.");
            }
            var demands = RoomProfilePlanner.BuildDemands(profile, cycleIndex, counts);
            witnessDemands = demands;
            if (demands == null) return Reject("A witness position has no eligible room pool.");
            bool exactIdentity = profile.DistinctRoomsWithinStep || profile.RoomLimits.Count != 0;
            bool stableShuffleFallback = profile.OrdinaryDrawPolicy == OrdinaryRoomDrawPolicy.ShuffleBag &&
                profile.RelativeRules.Any(rule => rule.CountPerInterval.HasValue);
            var fixedChoices = new List<RoomPlacementDemand>();
            var assigned = new List<RoomPlacement>();
            foreach (var group in demands.Where(demand => !demand.FillOnlyIfEmpty).GroupBy(demand => demand.RuleId))
            {
                var targets = template.Where(row => row.RuleId == group.Key).OrderBy(row => row.GlobalStep).ThenBy(row => row.DoorIndex).ToArray();
                var ordered = group.OrderBy(demand => demand.Id, StringComparer.Ordinal).ToArray();
                if (targets.Length != ordered.Length) return Reject("Witness occurrence count changed.");
                for (int i = 0; i < ordered.Length; i++)
                {
                    var demand = ordered[i]; var target = targets[i];
                    if (target.GroupId != demand.GroupId || target.Optional != demand.Optional) return Reject("Witness rule binding changed.");
                    var choices = demand.Options.Where(option => option.GlobalStep == target.GlobalStep && option.DoorIndex == target.DoorIndex &&
                        option.StageId == target.StageId && option.SingleDoor == target.SingleDoor).ToArray();
                    var option = Choose(demand, target, choices, exactIdentity);
                    if (option == null) return Reject("Witness fixed position or room is unavailable.");
                    Commit(demand, option);
                }
            }
            var authoredRules = new HashSet<PlacementRuleId>(profile.Rules.Select(rule => rule.Id));
            var fillerTargets = template.Where(row => !authoredRules.Contains(row.RuleId)).ToDictionary(row => (row.GlobalStep, row.DoorIndex));
            var drawn = new HashSet<RoomId>();
            foreach (var demand in demands.Where(value => value.FillOnlyIfEmpty).OrderBy(value => value.Options[0].GlobalStep).ThenBy(value => value.Options[0].DoorIndex))
            {
                var coordinate = demand.Options[0];
                var direct = assigned.SingleOrDefault(row => !row.Optional && row.GlobalStep == coordinate.GlobalStep && row.DoorIndex == coordinate.DoorIndex);
                if (direct != null) { drawn.Add(direct.RoomId); continue; }
                if (assigned.Any(row => !row.Optional && row.SingleDoor && row.GlobalStep == coordinate.GlobalStep)) continue;
                if (!fillerTargets.TryGetValue((coordinate.GlobalStep, coordinate.DoorIndex), out var target)) return Reject("Witness misses a base door.");
                var eligible = demand.Options.AsEnumerable();
                if (profile.OrdinaryDrawPolicy == OrdinaryRoomDrawPolicy.ShuffleBag)
                {
                    var pool = new HashSet<RoomId>(eligible.Select(option => option.RoomId));
                    if (pool.All(drawn.Contains)) drawn.ExceptWith(pool);
                    eligible = eligible.Where(option => !drawn.Contains(option.RoomId));
                }
                var selected = Choose(demand, target, eligible.ToArray(), exactIdentity);
                if (selected == null) return Reject("Witness ordinary room or refill bag is unavailable.");
                Commit(demand, selected); drawn.Add(selected.RoomId);
            }
            if (assigned.Count != template.Count) return Reject("Witness has an unmatched placement.");
            var fixedProblem = new RoomPlanProblem(seed, cycleIndex, profile.CycleLength, fixedChoices,
                profile.MinimumSpecialDistance, boundaries, profile.RoomLimits, profile.Stages.Select(stage => stage.Limit),
                profile.GroupDistances, priorRooms, profile.DistinctRoomsWithinStep, profile.SearchLimit,
                maximumConsecutiveSpecialSteps: profile.MaximumConsecutiveSpecialSteps, relativeRules: profile.RelativeRules, relativeRepeats: true);
            var verified = RoomPlanner.Solve(fixedProblem);
            return verified.Outcome == RoomPlanOutcome.Success && verified.Placements.Count != assigned.Count
                ? Reject("Fixed witness validation lost a door.") : verified;

            RoomPlacementOption Choose(RoomPlacementDemand demand, RoomPlacement target, RoomPlacementOption[] choices, bool exact)
            {
                var recorded = choices.FirstOrDefault(option => option.RoomId == target.RoomId);
                if (recorded != null || exact || choices.Length == 0) return recorded;
                if (profile.RelativeRules.Count > 0)
                {
                    choices = choices.Where(option =>
                    {
                        var replacement = new RoomPlacement(demand, option);
                        return profile.RelativeRules.All(rule => rule.Target.Matches(target) == rule.Target.Matches(replacement) &&
                            (rule.Start.Selector == null || rule.Start.Selector.Matches(target) == rule.Start.Selector.Matches(replacement)) &&
                            (rule.End.Selector == null || rule.End.Selector.Matches(target) == rule.End.Selector.Matches(replacement)));
                    }).ToArray();
                    if (choices.Length == 0) return null;
                }
                if (stableShuffleFallback)
                {
                    // The recurring fallback must reproduce the validated bag choices,
                    // since a substituted room affects eligibility later in the cycle.
                    int step = (target.GlobalStep - 1) % profile.CycleLength + 1;
                    var localOptions = choices.Select(option => new RoomPlacementOption(step, option.DoorIndex,
                        option.StageId, option.RoomId, option.Weight, option.SingleDoor));
                    var stable = new RoomPlacementDemand(demand.RuleId.Value, demand.RuleId, localOptions, demand.GroupId,
                        demand.Optional, demand.FillOnlyIfEmpty, demand.RequiredForContinuation);
                    var room = RoomPlanRandom.Rank(stable, 0)[0].RoomId;
                    return choices.First(option => option.RoomId == room);
                }
                // Cyclic content variants are admitted only when the inner pool may change
                // without an identity-dependent limit or a change to the seam contract.
                var local = new RoomPlacementDemand(demand.Id, demand.RuleId, choices, demand.GroupId, demand.Optional,
                    demand.FillOnlyIfEmpty, demand.RequiredForContinuation);
                return RoomPlanRandom.Rank(local, seed)[0];
            }
            void Commit(RoomPlacementDemand demand, RoomPlacementOption option)
            {
                assigned.Add(new RoomPlacement(demand, option));
                fixedChoices.Add(new RoomPlacementDemand(demand.Id, demand.RuleId, new[] { option }, demand.GroupId,
                    demand.Optional, requiredForContinuation: demand.RequiredForContinuation));
            }
        }
    }
}
