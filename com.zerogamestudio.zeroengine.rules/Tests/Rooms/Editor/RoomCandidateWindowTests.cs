using System;
using System.Collections.Generic;
using System.Linq;
#if UNITY_EDITOR
using NUnit.Framework;
#endif

namespace ZeroEngine.Rooms.Tests
{
    public sealed class RoomCandidateWindowTests
    {
        private static string Id(int value) => value.ToString("x32");
        private static RoomId Room(int value) => new RoomId(Id(value));
        private static readonly BudgetGroupId Group = new BudgetGroupId(Id(100));
        private static RoomPlanningProfile Profile(params RoomPlanningRule[] rules) => new RoomPlanningProfile(new GenerationProfileId(Id(500)),
            new SpecialRoomBudget(1, 0, BudgetScope.Run), new[] { new RoomPlanningStage(new StageId(Id(300)), 3, 1,
                new[] { new RoomCandidate(Room(10)) }, 1, 1) }, rules, Array.Empty<RoomReuseLimit>(),
            new[] { new BudgetGroupLimit(Group, 1, BudgetScope.Run) }, new Dictionary<BudgetGroupId, int>());
        private static void Equal<T>(T expected, T actual)
        {
            if (!Equals(expected, actual)) throw new InvalidOperationException($"Expected {expected}, got {actual}.");
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void EachSpecialCandidateKeepsItsOwnEligibilityWindow()
        {
            var profile = Profile(new RoomPlanningRule(new PlacementRuleId(Id(1)), Group, false, true, 1, 3, 1, 1,
                new[] { new RoomCandidate(Room(1), firstStep: 3, lastStep: 3), new RoomCandidate(Room(2), firstStep: 1, lastStep: 1) }));
            for (uint seed = 0; seed < 12; seed++)
            {
                var result = RoomProfilePlanner.Solve(profile, seed);
                Equal(RoomPlanOutcome.Success, result.Outcome);
                var selected = result.Placements.Single(value => value.IsSpecial);
                Equal(selected.RoomId == Room(1) ? 3 : 1, selected.GlobalStep);
            }
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void AnEmptyCandidateIntersectionBacktracksItsCountAllocation()
        {
            var impossible = new RoomPlanningRule(new PlacementRuleId(Id(1)), Group, false, true, 1, 1, 0, 1,
                new[] { new RoomCandidate(Room(1), firstStep: 3, lastStep: 3) });
            var possible = new RoomPlanningRule(new PlacementRuleId(Id(2)), Group, false, true, 2, 2, 0, 1, new[] { new RoomCandidate(Room(2)) });
            for (uint seed = 0; seed < 8; seed++)
            {
                var result = RoomProfilePlanner.Solve(Profile(impossible, possible), seed);
                Equal(RoomPlanOutcome.Success, result.Outcome);
                Equal(Room(2), result.Placements.Single(value => value.IsSpecial).RoomId);
            }
        }
    }
}
