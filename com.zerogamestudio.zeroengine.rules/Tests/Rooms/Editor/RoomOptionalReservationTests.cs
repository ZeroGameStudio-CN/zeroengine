using System;
using System.Collections.Generic;
using System.Linq;
#if UNITY_EDITOR
using NUnit.Framework;
#endif

namespace ZeroEngine.Rooms.Tests
{
    public sealed class RoomOptionalReservationTests
    {
        private static string Id(int value) => value.ToString("x32");
        private static RoomId Room(int value) => new RoomId(Id(value));
        private static readonly BudgetGroupId Group = new BudgetGroupId(Id(100));
        private static RoomPlanningProfile Profile(int cap, int available, BudgetScope groupScope = BudgetScope.Cycle) => new RoomPlanningProfile(
            new GenerationProfileId(Id(500)), new SpecialRoomBudget(0, cap, BudgetScope.Cycle),
            new[] { new RoomPlanningStage(new StageId(Id(300)), 2, 1, new[] { new RoomCandidate(Room(1)) }, 0, 2) },
            new[] { new RoomPlanningRule(new PlacementRuleId(Id(200)), Group, true, false, 1, 2, 0, available, new[] { new RoomCandidate(Room(2)) }) },
            Array.Empty<RoomReuseLimit>(), new[] { new BudgetGroupLimit(Group, 1, groupScope) }, new Dictionary<BudgetGroupId, int>());
        private static void Equal<T>(T expected, T actual)
        {
            if (!Equals(expected, actual)) throw new InvalidOperationException($"Expected {expected}, got {actual}.");
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void OptionalLimitIsAnUpperBoundRatherThanAMandatoryCount()
        {
            var result = RoomProfilePlanner.Solve(Profile(3, 1), 4);
            Equal(RoomPlanOutcome.Success, result.Outcome);
            Equal(1, result.Placements.Count(value => value.Optional));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void ExhaustedRunScopedOptionalGroupDoesNotStopTheNextCycle()
        {
            var result = RoomProfilePlanner.Solve(Profile(1, 1, BudgetScope.Run), 4, 1,
                priorGroups: new Dictionary<BudgetGroupId, int> { [Group] = 1 });
            Equal(RoomPlanOutcome.Success, result.Outcome);
            Equal(0, result.Placements.Count(value => value.Optional));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void OptionalReservationSearchDoesNotChangeGuaranteedRoomCount()
        {
            var group = new BudgetGroupId(Id(101));
            var profile = new RoomPlanningProfile(new GenerationProfileId(Id(500)), new SpecialRoomBudget(1, 1, BudgetScope.Run),
                new[] { new RoomPlanningStage(new StageId(Id(300)), 2, 1, new[] { new RoomCandidate(Room(1)) }, 1, 2) },
                new[]
                {
                    new RoomPlanningRule(new PlacementRuleId(Id(200)), group, false, true, 1, 1, 1, 1, new[] { new RoomCandidate(Room(3)) }),
                    new RoomPlanningRule(new PlacementRuleId(Id(201)), Group, true, false, 1, 1, 0, 1, new[] { new RoomCandidate(Room(2)) })
                }, Array.Empty<RoomReuseLimit>(), new[] { new BudgetGroupLimit(Group, 1, BudgetScope.Run), new BudgetGroupLimit(group, 1, BudgetScope.Run) },
                new Dictionary<BudgetGroupId, int>());
            var result = RoomProfilePlanner.Solve(profile, 4);
            Equal(RoomPlanOutcome.Success, result.Outcome);
            Equal(1, result.Placements.Count(value => value.IsSpecial && !value.Optional));
            Equal(0, result.Placements.Count(value => value.Optional));
        }
    }
}
