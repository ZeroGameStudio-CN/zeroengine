using System;
using System.Linq;
#if UNITY_EDITOR
using NUnit.Framework;
#endif

namespace ZeroEngine.Rooms.Tests
{
    public sealed class RoomSpacingTests
    {
        private static string Id(int value) => value.ToString("x32");
        private static RoomPlacementDemand Special(int id, params int[] steps) => new RoomPlacementDemand(Id(id),
            new PlacementRuleId(Id(100 + id)), steps.Select(step => new RoomPlacementOption(step, 0, new StageId(Id(500)), new RoomId(Id(1000 + id)))),
            new BudgetGroupId(Id(200)));
        private static void Equal<T>(T expected, T actual)
        {
            if (!Equals(expected, actual)) throw new InvalidOperationException($"Expected {expected}, got {actual}.");
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void ExplicitClusterLimitRejectsThreeAdjacentSpecialSteps()
        {
            var demands = new[] { Special(1, 1), Special(2, 2), Special(3, 3) };
            Equal(RoomPlanOutcome.Infeasible, RoomPlanner.Solve(new RoomPlanProblem(3, 0, 4, demands,
                maximumConsecutiveSpecialSteps: 2)).Outcome);
            Equal(RoomPlanOutcome.Success, RoomPlanner.Solve(new RoomPlanProblem(3, 0, 4, demands,
                maximumConsecutiveSpecialSteps: 3)).Outcome);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void ClusterLimitIncludesThePreviouslyPublishedCycleTail()
        {
            var one = Special(1, 1); var two = Special(2, 2);
            var result = RoomPlanner.Solve(new RoomPlanProblem(3, 1, 2, new[] { Special(3, 3, 4) },
                boundaryPlacements: new[] { new RoomPlacement(one, one.Options[0]), new RoomPlacement(two, two.Options[0]) },
                maximumConsecutiveSpecialSteps: 2));
            Equal(RoomPlanOutcome.Success, result.Outcome);
            Equal(4, result.Placements.Single().GlobalStep);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void PeriodicClusterCheckClosesTheSeam()
        {
            var demands = new[] { Special(1, 1), Special(2, 2), Special(3, 4) };
            Equal(RoomPlanOutcome.Infeasible, RoomPlanner.Solve(new RoomPlanProblem(3, 0, 4, demands,
                repeatingPeriod: true, maximumConsecutiveSpecialSteps: 2)).Outcome);
            Equal(RoomPlanOutcome.Success, RoomPlanner.Solve(new RoomPlanProblem(3, 0, 4, demands,
                repeatingPeriod: true, maximumConsecutiveSpecialSteps: 3)).Outcome);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void EntirelySpecialPeriodCannotSatisfyAnyFiniteClusterLimit()
        {
            Equal(RoomPlanOutcome.Infeasible, RoomPlanner.Solve(new RoomPlanProblem(3, 0, 2,
                new[] { Special(1, 1), Special(2, 2) }, repeatingPeriod: true, maximumConsecutiveSpecialSteps: 100)).Outcome);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void ForcedPositionCapacityCanProveAnImpossibleGapBeforeSearch()
        {
            var result = RoomPlanner.Solve(new RoomPlanProblem(3, 0, 3,
                new[] { Special(1, 2), Special(2, 1, 3) }, minimumSpecialStepDistance: 2));
            Equal(RoomPlanOutcome.Infeasible, result.Outcome);
            Equal(0, result.EvaluatedCandidates);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void CapacityCheckKeepsALegalClusterBreakAroundForcedPositions()
        {
            var result = RoomPlanner.Solve(new RoomPlanProblem(3, 0, 5,
                new[] { Special(1, 2), Special(2, 3), Special(3, 1, 4, 5) }, minimumSpecialStepDistance: 1,
                maximumConsecutiveSpecialSteps: 2));
            Equal(RoomPlanOutcome.Success, result.Outcome);
            Equal(5, result.Placements.Single(value => value.OpportunityId == Id(3)).GlobalStep);
        }
    }
}
