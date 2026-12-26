using System;
using System.Collections.Generic;
using System.Linq;
#if UNITY_EDITOR
using NUnit.Framework;
#endif

namespace ZeroEngine.Rooms.Tests
{
    public sealed class RoomSearchPruningTests
    {
        private static string Id(int value) => value.ToString("x32");
        private static readonly StageId Stage = new StageId(Id(900));
        private static RoomPlacementDemand Demand(int id, IEnumerable<RoomPlacementOption> options, bool special = false) =>
            new RoomPlacementDemand(Id(id), new PlacementRuleId(Id(id + 1000)), options,
                special ? new BudgetGroupId(Id(800)) : (BudgetGroupId?)null);
        private static void Equal<T>(T expected, T actual)
        { if (!Equals(expected, actual)) throw new InvalidOperationException($"Expected {expected}, got {actual}."); }

#if UNITY_EDITOR
        [Test]
#endif
        public void ADeepUnconstrainedRoomPoolDoesNotSpendTheLayoutBudgetOnEquivalentNames()
        {
            var demands = Enumerable.Range(1, 10).Select(id => Demand(id, Enumerable.Range(1, 15)
                .SelectMany(step => Enumerable.Range(100, 100).Select(room => new RoomPlacementOption(step, 0, Stage, new RoomId(Id(room))))), true));
            var result = RoomPlanner.Solve(new RoomPlanProblem(8, 0, 15, demands, minimumSpecialStepDistance: 1,
                distinctRoomsWithinStep: false, searchLimit: 2500));
            Equal(RoomPlanOutcome.Success, result.Outcome); Equal(10, result.Placements.Count);
            Equal(10, result.Placements.Select(row => row.GlobalStep).Distinct().Count());
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void IdentityPruningRetainsTheAlternativeNeededByAReuseLimit()
        {
            var a = new RoomId(Id(100)); var b = new RoomId(Id(101));
            var result = RoomPlanner.Solve(new RoomPlanProblem(8, 0, 2, new[]
            {
                Demand(1, new[] { new RoomPlacementOption(1, 0, Stage, a), new RoomPlacementOption(1, 0, Stage, b) }),
                Demand(2, new[] { new RoomPlacementOption(2, 0, Stage, a) })
            }, roomLimits: new[] { new RoomReuseLimit(a, maximumPerCycle: 1) }, distinctRoomsWithinStep: false));
            Equal(RoomPlanOutcome.Success, result.Outcome); Equal(b, result.Placements[0].RoomId);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void IdentityPruningDoesNotRemoveSameStepDistinctRoomChoices()
        {
            var rooms = new[] { new RoomId(Id(100)), new RoomId(Id(101)) };
            var result = RoomPlanner.Solve(new RoomPlanProblem(8, 0, 1, new[]
            {
                Demand(1, rooms.Select(room => new RoomPlacementOption(1, 0, Stage, room))),
                Demand(2, rooms.Select(room => new RoomPlacementOption(1, 1, Stage, room)))
            }, distinctRoomsWithinStep: true));
            Equal(RoomPlanOutcome.Success, result.Outcome); Equal(2, result.Placements.Select(row => row.RoomId).Distinct().Count());
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void SameRuleWithDifferentWindowsIsNotTreatedAsInterchangeable()
        {
            var rule = new PlacementRuleId(Id(700)); var group = new BudgetGroupId(Id(800)); var room = new RoomId(Id(100));
            var demands = new[]
            {
                new RoomPlacementDemand(Id(1), rule, new[] { new RoomPlacementOption(2, 0, Stage, room), new RoomPlacementOption(3, 0, Stage, room) }, group),
                new RoomPlacementDemand(Id(2), rule, new[] { new RoomPlacementOption(1, 0, Stage, room), new RoomPlacementOption(2, 0, Stage, room) }, group),
                Demand(3, new[] { new RoomPlacementOption(2, 0, Stage, new RoomId(Id(101)), singleDoor: true) })
            };
            var result = RoomPlanner.Solve(new RoomPlanProblem(8, 0, 3, demands, minimumSpecialStepDistance: 1,
                distinctRoomsWithinStep: false, searchLimit: 3000));
            Equal(RoomPlanOutcome.Success, result.Outcome);
            Equal(3, result.Placements.Single(row => row.OpportunityId == Id(1)).GlobalStep);
            Equal(1, result.Placements.Single(row => row.OpportunityId == Id(2)).GlobalStep);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void RepeatedQuotaCanFillItsOnlySpacedLayoutAroundAuthoredNodes()
        {
            var rule = new PlacementRuleId(Id(700)); var group = new BudgetGroupId(Id(800));
            var options = Enumerable.Range(1, 5).Select(step => new RoomPlacementOption(step, 0, Stage, new RoomId(Id(100)))).ToArray();
            var demands = Enumerable.Range(1, 3).Select(id => new RoomPlacementDemand(Id(id), rule, options, group)).ToList();
            demands.Add(Demand(4, new[] { new RoomPlacementOption(2, 0, Stage, new RoomId(Id(101)), singleDoor: true) }));
            demands.Add(Demand(5, new[] { new RoomPlacementOption(4, 0, Stage, new RoomId(Id(101)), singleDoor: true) }));
            var result = RoomPlanner.Solve(new RoomPlanProblem(8, 0, 5, demands, minimumSpecialStepDistance: 1,
                groupDistances: new Dictionary<BudgetGroupId, int> { [group] = 2 }, distinctRoomsWithinStep: false, searchLimit: 3000));
            Equal(RoomPlanOutcome.Success, result.Outcome);
            Equal("1,3,5", string.Join(",", result.Placements.Where(row => row.IsSpecial).Select(row => row.GlobalStep)));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void ForcedNodesLeaveTheDeclaredBudgetForFlexiblePlacements()
        {
            var demands = Enumerable.Range(1, 8).Select(id => Demand(id, new[]
                { new RoomPlacementOption(id * 3, 0, Stage, new RoomId(Id(100)), singleDoor: true) })).ToList();
            demands.AddRange(Enumerable.Range(101, 8).Select(id => Demand(id, Enumerable.Range(1, 24)
                .Select(step => new RoomPlacementOption(step, 0, Stage, new RoomId(Id(200)))), special: true)));
            for (uint seed = 0; seed < 8; seed++)
            {
                var result = RoomPlanner.Solve(new RoomPlanProblem(seed, 0, 24, demands, minimumSpecialStepDistance: 1,
                    distinctRoomsWithinStep: false, searchLimit: 1000));
                Equal(RoomPlanOutcome.Success, result.Outcome);
                Equal(16, result.Placements.Count);
                Equal(8, result.Placements.Count(row => row.IsSpecial));
                Equal(false, result.Placements.Any(row => row.IsSpecial && row.GlobalStep % 3 == 0));
            }
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void TightRepeatedQuotaFitsItsBudgetWithoutEnumeratingImpossibleWindows()
        {
            var rule = new PlacementRuleId(Id(700)); var group = new BudgetGroupId(Id(800));
            var options = Enumerable.Range(1, 39).Select(step => new RoomPlacementOption(step, 0, Stage, new RoomId(Id(100)))).ToArray();
            var demands = Enumerable.Range(1, 20).Select(id => new RoomPlacementDemand(Id(id), rule, options, group)).ToArray();
            var result = RoomPlanner.Solve(new RoomPlanProblem(8, 0, 39, demands, minimumSpecialStepDistance: 1,
                groupDistances: new Dictionary<BudgetGroupId, int> { [group] = 2 }, distinctRoomsWithinStep: false, searchLimit: 1000));
            Equal(RoomPlanOutcome.Success, result.Outcome);
            Equal(string.Join(",", Enumerable.Range(0, 20).Select(index => index * 2 + 1)),
                string.Join(",", result.Placements.Select(row => row.GlobalStep)));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void FixedPrimaryDoorsLeaveTheirCompanionsWithoutConsumingTheLayoutBudget()
        {
            var rule = new PlacementRuleId(Id(700)); var group = new BudgetGroupId(Id(800));
            var options = Enumerable.Range(1, 40).Select(step => new RoomPlacementOption(step, 0, Stage, new RoomId(Id(100)))).ToArray();
            var demands = Enumerable.Range(1, 20).Select(id => new RoomPlacementDemand(Id(id), rule, options, group)).ToList();
            demands.AddRange(Enumerable.Range(1, 20).Select(index => Demand(1000 + index,
                new[] { new RoomPlacementOption(index * 2, 0, Stage, new RoomId(Id(101))) })));
            demands.AddRange(Enumerable.Range(1, 20).Select(index => new RoomPlacementDemand(Id(3000 + index),
                new PlacementRuleId(Id(900)), new[] { new RoomPlacementOption(index * 2, 1, Stage, new RoomId(Id(102))) }, fillOnlyIfEmpty: true)));
            for (uint seed = 0; seed < 4; seed++)
            {
                var result = RoomPlanner.Solve(new RoomPlanProblem(seed, 0, 40, demands, minimumSpecialStepDistance: 1,
                    maximumConsecutiveSpecialSteps: 2, distinctRoomsWithinStep: false, searchLimit: 1000));
                Equal(RoomPlanOutcome.Success, result.Outcome);
                Equal(60, result.Placements.Count);
                Equal(string.Join(",", Enumerable.Range(0, 20).Select(index => index * 2 + 1)),
                    string.Join(",", result.Placements.Where(row => row.IsSpecial).Select(row => row.GlobalStep)));
                Equal(20, result.Placements.Count(row => row.DoorIndex == 1));
            }
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void RepeatedQuotaPruningPreservesSmallLayoutsWithFixedNodesAndCycleSeams()
        {
            const int length = 5;
            var rule = new PlacementRuleId(Id(700)); var group = new BudgetGroupId(Id(800));
            var options = Enumerable.Range(1, length).Select(step => new RoomPlacementOption(step, 0, Stage, new RoomId(Id(100)))).ToArray();
            for (int blocked = 0; blocked < 1 << length; blocked++)
            for (int count = 2; count <= 3; count++)
            for (int gap = 1; gap <= 3; gap++)
            for (int streak = 1; streak <= 2; streak++)
            foreach (bool repeating in new[] { false, true })
            {
                bool possible = false;
                for (int selected = 0; selected < 1 << length && !possible; selected++)
                {
                    if ((selected & blocked) != 0) continue;
                    int[] steps = Enumerable.Range(1, length).Where(step => (selected & 1 << (step - 1)) != 0).ToArray();
                    if (steps.Length != count) continue;
                    bool legal = true;
                    for (int i = 0; i < steps.Length; i++)
                    for (int j = i + 1; j < steps.Length; j++)
                    {
                        int distance = steps[j] - steps[i];
                        if (repeating) distance = Math.Min(distance, length - distance);
                        if (distance < gap) legal = false;
                    }
                    for (int start = 1; start <= length; start++)
                    {
                        int run = 0;
                        for (int offset = 0; offset < length; offset++)
                        {
                            int step = start + offset;
                            if (!repeating && step > length) break;
                            if ((selected & 1 << ((step - 1) % length)) == 0) break;
                            run++;
                        }
                        if (run > streak) legal = false;
                    }
                    possible = legal;
                }
                var demands = Enumerable.Range(1, count).Select(id => new RoomPlacementDemand(Id(id), rule, options, group)).ToList();
                demands.AddRange(Enumerable.Range(1, length).Where(step => (blocked & 1 << (step - 1)) != 0)
                    .Select(step => Demand(100 + step, new[] { new RoomPlacementOption(step, 0, Stage, new RoomId(Id(101)), singleDoor: true) })));
                var result = RoomPlanner.Solve(new RoomPlanProblem((uint)blocked, 0, length, demands, minimumSpecialStepDistance: 1,
                    groupDistances: new Dictionary<BudgetGroupId, int> { [group] = gap }, distinctRoomsWithinStep: false,
                    maximumConsecutiveSpecialSteps: streak, repeatingPeriod: repeating));
                if (result.Outcome != (possible ? RoomPlanOutcome.Success : RoomPlanOutcome.Infeasible))
                    throw new InvalidOperationException($"Quota layout mismatch: blocked={blocked}, count={count}, gap={gap}, streak={streak}, repeating={repeating}, outcome={result.Outcome}.");
            }
        }
    }
}
