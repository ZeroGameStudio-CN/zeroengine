using System;
using System.Linq;
#if UNITY_EDITOR
using NUnit.Framework;
#endif

namespace ZeroEngine.Rooms.Tests
{
    public sealed class PeriodicRoomWitnessTests
    {
        private static string Id(int n) => n.ToString("x32");
        private static readonly StageId Stage = new StageId(Id(10));
        private static readonly BudgetGroupId Group = new BudgetGroupId(Id(20));
        private static RoomId Room(int n) => new RoomId(Id(n));
        private static RoomPlacementDemand Demand(int id, params RoomPlacementOption[] options) =>
            new RoomPlacementDemand(Id(id), new PlacementRuleId(Id(id + 100)), options, Group);
        private static RoomPlacementOption Option(int step, int room) => new RoomPlacementOption(step, 0, Stage, Room(room));
        private static void Equal<T>(T expected, T actual)
        {
            if (!Equals(expected, actual)) throw new InvalidOperationException($"Expected {expected}, got {actual}.");
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void ClosedPeriodicWitnessExcludesAnUncontinuableTail()
        {
            var prototype = new RoomPlanProblem(3, 0, 10,
                new[] { Demand(1, Option(2, 1)), Demand(2, Option(7, 2), Option(9, 2)) }, 4);
            bool built = PeriodicRoomWitness.TryBuild(prototype, "rules-a",
                new[] { new BudgetGroupLimit(Group, 2, BudgetScope.Cycle) }, 2, out var witness, out var outcome, out _);
            Equal(true, built);
            Equal(RoomPlanOutcome.Success, outcome);
            Equal(7, witness.Placements[1].GlobalStep);
            var next = witness.BoundaryAfter(0, "rules-a");
            Equal(true, next.Any(value => value.GlobalStep == 12));
            var actual = RoomPlanner.Solve(new RoomPlanProblem(99, 0, 10, prototype.Demands, 4, next));
            Equal(RoomPlanOutcome.Success, actual.Outcome);
            Equal(7, actual.Placements[1].GlobalStep);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void LongerRoomCooldownUsesAMultiCycleWitness()
        {
            var prototype = new RoomPlanProblem(4, 0, 10, new[] { Demand(1, Option(2, 1), Option(2, 2)) },
                roomLimits: new[] { new RoomReuseLimit(Room(1), 15, 1), new RoomReuseLimit(Room(2), 15, 1) },
                stageLimits: new[] { new StageOpportunityLimit(Stage, 1, 1) });
            bool built = PeriodicRoomWitness.TryBuild(prototype, "rules-a",
                new[] { new BudgetGroupLimit(Group, 1, BudgetScope.Cycle) }, 2, out var witness, out _, out _);
            Equal(true, built);
            Equal(2, witness.PeriodCycles);
            Equal(2, witness.Placements.Select(value => value.RoomId).Distinct().Count());
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void FiniteRunQuotaCannotBeAnInfiniteGuarantee()
        {
            var prototype = new RoomPlanProblem(4, 0, 10, new[] { Demand(1, Option(2, 1)) });
            bool built = PeriodicRoomWitness.TryBuild(prototype, "rules-a",
                new[] { new BudgetGroupLimit(Group, 8, BudgetScope.Run) }, 2, out _, out _, out _);
            Equal(false, built);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void PeriodSearchBoundDoesNotClaimAnInfiniteProblemIsImpossible()
        {
            var prototype = new RoomPlanProblem(4, 0, 10, new[] { Demand(1, Option(2, 1), Option(2, 2)) },
                roomLimits: new[] { new RoomReuseLimit(Room(1), 15, 1), new RoomReuseLimit(Room(2), 15, 1) });
            bool built = PeriodicRoomWitness.TryBuild(prototype, "rules-a",
                new[] { new BudgetGroupLimit(Group, 1, BudgetScope.Cycle) }, 1, out _, out var outcome, out _);
            Equal(false, built);
            Equal(RoomPlanOutcome.ContinuationUnproven, outcome);
        }
    }
}
