using System;
using System.Collections.Generic;
using System.Linq;
#if UNITY_EDITOR
using NUnit.Framework;
#endif

namespace ZeroEngine.Rooms.Tests
{
    public sealed class RoomProfilePlannerTests
    {
        private static string Id(int value) => value.ToString("x32");
        private static RoomId Room(int value) => new RoomId(Id(value));
        private static BudgetGroupId Group => new BudgetGroupId(Id(100));
        private static void Equal<T>(T expected, T actual)
        {
            if (!Equals(expected, actual)) throw new InvalidOperationException($"Expected {expected}, got {actual}.");
        }
        private static RoomPlanningStage Stage(int id, int length = 1, int minimum = 0) =>
            new RoomPlanningStage(new StageId(Id(id)), length, 1, new[] { new RoomCandidate(Room(10)) }, minimum, 2);
        private static RoomPlanningRule Rule(int id, int step, bool optional = false) =>
            new RoomPlanningRule(new PlacementRuleId(Id(id)), Group, optional, !optional, step, step, 0, 2,
                new[] { new RoomCandidate(Room(id)) });
        private static RoomPlanningProfile Profile(IEnumerable<RoomPlanningRule> rules, int limit = 10000) =>
            new RoomPlanningProfile(new GenerationProfileId(Id(500)), new SpecialRoomBudget(2, 0, BudgetScope.Run),
                new[] { Stage(200, minimum: 1), Stage(201, minimum: 1) }, rules, Array.Empty<RoomReuseLimit>(),
                new[] { new BudgetGroupLimit(Group, 2, BudgetScope.Run) }, new Dictionary<BudgetGroupId, int>(),
                minimumSpecialDistance: 1, searchLimit: limit);

#if UNITY_EDITOR
        [Test]
#endif
        public void CountAllocationBacktracksAlongWithPositionAllocation()
        {
            var profile = Profile(new[] { Rule(1, 1), Rule(2, 2) });
            for (uint seed = 0; seed < 16; seed++)
            {
                var result = RoomProfilePlanner.Solve(profile, seed);
                Equal(RoomPlanOutcome.Success, result.Outcome);
                Equal(2, result.Placements.Count);
                Equal(1, result.Placements.Count(value => value.RuleId == new PlacementRuleId(Id(1))));
                Equal(1, result.Placements.Count(value => value.RuleId == new PlacementRuleId(Id(2))));
            }
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void IndependentRuleOrderDoesNotChangePublishedChoices()
        {
            var rules = new[] { Rule(1, 1), Rule(2, 2) };
            var a = RoomProfilePlanner.Solve(Profile(rules), 83);
            var b = RoomProfilePlanner.Solve(Profile(rules.Reverse()), 83);
            Equal(RoomPlanOutcome.Success, a.Outcome);
            Equal(RoomPlanOutcome.Success, b.Outcome);
            Equal(string.Join(";", a.Placements.Select(value => value.OpportunityId + "/" + value.RoomId)),
                string.Join(";", b.Placements.Select(value => value.OpportunityId + "/" + value.RoomId)));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void CountAndPlacementSearchShareOneOriginalBudget()
        {
            foreach (uint seed in new[] { 0u, 3u, uint.MaxValue })
            {
                var result = RoomProfilePlanner.Solve(Profile(new[] { Rule(1, 1), Rule(2, 2) }, 1), seed);
                Equal(RoomPlanOutcome.SearchBudgetExceeded, result.Outcome);
                Equal(1, result.EvaluatedCandidates);
                Equal(0, result.Placements.Count);
            }
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void AVerifiedFiniteLayoutCannotFailOnlyBecauseTheSeedChanged()
        {
            var stage = new RoomPlanningStage(new StageId(Id(200)), 32, 1, new[] { new RoomCandidate(Room(10)) }, 0, 12);
            var rule = new RoomPlanningRule(new PlacementRuleId(Id(1)), Group, false, false, 1, 32, 12, 12,
                new[] { new RoomCandidate(Room(101)) }, requiredDoorIndex: 0);
            var profile = new RoomPlanningProfile(new GenerationProfileId(Id(500)), new SpecialRoomBudget(12, 0, BudgetScope.Run),
                new[] { stage }, new[] { rule }, Array.Empty<RoomReuseLimit>(), new[] { new BudgetGroupLimit(Group, 12, BudgetScope.Run) },
                new Dictionary<BudgetGroupId, int>(), minimumSpecialDistance: 1, maximumConsecutiveSpecialSteps: 2,
                distinctRoomsWithinStep: false, searchLimit: 10000);
            for (uint seed = 0; seed < 32; seed++)
            {
                var result = RoomProfilePlanner.Solve(profile, seed);
                Equal(RoomPlanOutcome.Success, result.Outcome);
                Equal(12, result.Placements.Count(row => row.IsSpecial));
                Equal(true, result.EvaluatedCandidates <= profile.SearchLimit);
                Equal(true, result.Placements.Where(row => row.IsSpecial).GroupBy(row => row.GlobalStep).All(group => group.Count() == 1));
                int run = 0, previous = -2;
                foreach (int step in result.Placements.Where(row => row.IsSpecial).Select(row => row.GlobalStep).OrderBy(step => step))
                {
                    run = step == previous + 1 ? run + 1 : 1;
                    Equal(true, run <= 2); previous = step;
                }
                var repeat = RoomProfilePlanner.Solve(profile, seed);
                Equal(string.Join(";", result.Placements.Select(row => row.OpportunityId + "/" + row.GlobalStep + "/" + row.RoomId)),
                    string.Join(";", repeat.Placements.Select(row => row.OpportunityId + "/" + row.GlobalStep + "/" + row.RoomId)));
            }
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void VerificationNeverPublishesAnInfeasibleFiniteLayout()
        {
            var stage = new RoomPlanningStage(new StageId(Id(200)), 1, 2, new[] { new RoomCandidate(Room(10)) }, 0, 2);
            var rule = new RoomPlanningRule(new PlacementRuleId(Id(1)), Group, false, false, 1, 1, 2, 2,
                new[] { new RoomCandidate(Room(101)) });
            var profile = new RoomPlanningProfile(new GenerationProfileId(Id(500)), new SpecialRoomBudget(2, 0, BudgetScope.Run),
                new[] { stage }, new[] { rule }, Array.Empty<RoomReuseLimit>(), new[] { new BudgetGroupLimit(Group, 2, BudgetScope.Run) },
                new Dictionary<BudgetGroupId, int>(), minimumSpecialDistance: 1);
            foreach (uint seed in new[] { 0u, 11u, uint.MaxValue })
            {
                var result = RoomProfilePlanner.Solve(profile, seed);
                Equal(RoomPlanOutcome.Infeasible, result.Outcome);
                Equal(0, result.Placements.Count);
            }
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void FixedDoorCapacityBoundsTotalsBeforeEnumeratingCountVectors()
        {
            var stage = new RoomPlanningStage(new StageId(Id(200)), 40, 2, new[] { new RoomCandidate(Room(10)) }, 0, 40);
            var rules = Enumerable.Range(1, 8).Select(id => new RoomPlanningRule(new PlacementRuleId(Id(id)), Group,
                false, false, 1, 40, 0, 4, new[] { new RoomCandidate(Room(id)) }, requiredDoorIndex: 0)).ToList();
            rules.AddRange(Enumerable.Range(1, 20).Select(index => new RoomPlanningRule(new PlacementRuleId(Id(100 + index)), null,
                false, false, index * 2, index * 2, 1, 1, new[] { new RoomCandidate(Room(100)) }, requiredDoorIndex: 0)));
            var profile = new RoomPlanningProfile(new GenerationProfileId(Id(500)),
                new SpecialRoomBudget(new RoomCountRange(20, 23), RoomCountRange.Exact(0), BudgetScope.Run),
                new[] { stage }, rules, Array.Empty<RoomReuseLimit>(), new[] { new BudgetGroupLimit(Group, 32, BudgetScope.Run) },
                new Dictionary<BudgetGroupId, int>(), minimumSpecialDistance: 1, maximumConsecutiveSpecialSteps: 2, searchLimit: 12000,
                distinctRoomsWithinStep: false);
            for (uint seed = 0; seed < 8; seed++)
            {
                var result = RoomProfilePlanner.Solve(profile, seed);
                Equal(RoomPlanOutcome.Success, result.Outcome);
                Equal(20, result.Placements.Count(row => row.IsSpecial));
            }
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void AHardCountVectorCannotConsumeTheAlternativeLayoutsBudget()
        {
            var stage = new RoomPlanningStage(new StageId(Id(200)), 64, 1, new[] { new RoomCandidate(Room(10)) }, 0, 32);
            var rules = new List<RoomPlanningRule>
            {
                new RoomPlanningRule(new PlacementRuleId(Id(1)), Group, false, false, 1, 29, 7, 8,
                    new[] { new RoomCandidate(Room(101)) }, requiredDoorIndex: 0),
                new RoomPlanningRule(new PlacementRuleId(Id(2)), Group, false, false, 1, 29, 7, 8,
                    new[] { new RoomCandidate(Room(102)) }, requiredDoorIndex: 0),
                new RoomPlanningRule(new PlacementRuleId(Id(3)), Group, false, false, 1, 64, 16, 18,
                    new[] { new RoomCandidate(Room(103)) }, requiredDoorIndex: 0)
            };
            rules.AddRange(Enumerable.Range(1, 32).Select(index => new RoomPlanningRule(new PlacementRuleId(Id(100 + index)), null,
                false, false, index * 2, index * 2, 1, 1, new[] { new RoomCandidate(Room(100)) }, requiredDoorIndex: 0)));
            var profile = new RoomPlanningProfile(new GenerationProfileId(Id(500)), new SpecialRoomBudget(32, 0, BudgetScope.Run),
                new[] { stage }, rules, Array.Empty<RoomReuseLimit>(), new[] { new BudgetGroupLimit(Group, 32, BudgetScope.Run) },
                new Dictionary<BudgetGroupId, int>(), minimumSpecialDistance: 1, maximumConsecutiveSpecialSteps: 2,
                distinctRoomsWithinStep: false, searchLimit: 300000);
            for (uint seed = 0; seed < 8; seed++)
            {
                var result = RoomProfilePlanner.Solve(profile, seed);
                Equal(RoomPlanOutcome.Success, result.Outcome);
                Equal(32, result.Placements.Count(row => row.IsSpecial));
                Equal(true, result.EvaluatedCandidates <= profile.SearchLimit);
            }
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void OneFeasibleCountVectorContinuesWithoutRestartingItsSearch()
        {
            var stage = new RoomPlanningStage(new StageId(Id(200)), 40, 1, new[] { new RoomCandidate(Room(10)) }, 0, 16);
            var rule = new RoomPlanningRule(new PlacementRuleId(Id(1)), Group, false, false, 1, 40, 0, 16,
                new[] { new RoomCandidate(Room(101)) }, requiredDoorIndex: 0);
            var profile = new RoomPlanningProfile(new GenerationProfileId(Id(500)), new SpecialRoomBudget(16, 0, BudgetScope.Run),
                new[] { stage }, new[] { rule }, Array.Empty<RoomReuseLimit>(), new[] { new BudgetGroupLimit(Group, 16, BudgetScope.Run) },
                new Dictionary<BudgetGroupId, int>(), minimumSpecialDistance: 1,
                distinctRoomsWithinStep: false, searchLimit: 10000);
            for (uint seed = 0; seed < 4; seed++)
            {
                var result = RoomProfilePlanner.Solve(profile, seed);
                Equal(RoomPlanOutcome.Success, result.Outcome);
                Equal(16, result.Placements.Count(row => row.IsSpecial));
                Equal(true, result.EvaluatedCandidates <= profile.SearchLimit);
            }
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void FutureGroupReservationsCannotExceedAWholeRunCap()
        {
            var stage = Stage(200);
            var profile = new RoomPlanningProfile(new GenerationProfileId(Id(500)), new SpecialRoomBudget(0, 0, BudgetScope.Cycle),
                new[] { stage }, Array.Empty<RoomPlanningRule>(), Array.Empty<RoomReuseLimit>(),
                new[] { new BudgetGroupLimit(Group, 1, BudgetScope.Run) }, new Dictionary<BudgetGroupId, int>());
            var option = new RoomPlacementOption(3, 0, stage.Id, Room(1));
            var demand = new RoomPlacementDemand(Id(90), new PlacementRuleId(Id(91)), new[] { option }, Group);
            var result = RoomProfilePlanner.Solve(profile, 3, 1, new[] { new RoomPlacement(demand, option) },
                priorGroups: new Dictionary<BudgetGroupId, int> { [Group] = 1 });
            Equal(RoomPlanOutcome.Infeasible, result.Outcome);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void ConditionalReservationsNeverSatisfyGuaranteedCounts()
        {
            bool rejected = false;
            try { Profile(new[] { Rule(1, 1, optional: true), Rule(2, 2, optional: true) }); }
            catch (ArgumentException) { rejected = true; }
            Equal(true, rejected);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void CyclicProfileProducesAClosedContinuationPrototype()
        {
            var profile = new RoomPlanningProfile(new GenerationProfileId(Id(500)), new SpecialRoomBudget(1, 0, BudgetScope.Cycle),
                new[] { Stage(200, length: 4) }, new[] { Rule(1, 2) }, Array.Empty<RoomReuseLimit>(),
                new[] { new BudgetGroupLimit(Group, 1, BudgetScope.Cycle) }, new Dictionary<BudgetGroupId, int>(), minimumSpecialDistance: 2);
            var first = RoomProfilePlanner.Solve(profile, 19);
            Equal(RoomPlanOutcome.Success, first.Outcome);
            var prototype = RoomProfilePlanner.CreateContinuationPrototype(profile, 19, first);
            Equal(true, PeriodicRoomWitness.TryBuild(prototype, "fixture-rules", profile.GroupLimits, 2,
                out var witness, out var outcome, out _));
            Equal(RoomPlanOutcome.Success, outcome);
            Equal(1, witness.Placements.Count(value => value.IsSpecial));
        }
    }
}
