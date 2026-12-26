using System;
using System.Linq;
#if UNITY_EDITOR
using NUnit.Framework;
#endif

namespace ZeroEngine.Rooms.Tests
{
    public sealed class RoomOrdinaryBagTests
    {
        private static string Id(int value) => value.ToString("x32");
        private static RoomId Room(int value) => new RoomId(Id(value));
        private static RoomPlacementDemand Demand(int id, int step, int door, bool filler, params int[] rooms) => new RoomPlacementDemand(
            Id(100 + id), new PlacementRuleId(Id(200 + id)), rooms.Select(room => new RoomPlacementOption(step, door, new StageId(Id(300)), Room(room))),
            fillOnlyIfEmpty: filler);
        private static void Equal<T>(T expected, T actual)
        {
            if (!Equals(expected, actual)) throw new InvalidOperationException($"Expected {expected}, got {actual}.");
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void BothOrdinaryDoorsShareTheSameRefillingBag()
        {
            var demands = Enumerable.Range(0, 8).Select(slot => Demand(slot, slot / 2 + 1, slot % 2, true, 1, 2, 3)).ToArray();
            for (uint seed = 0; seed < 8; seed++)
            {
                var result = RoomPlanner.Solve(new RoomPlanProblem(seed, 0, 4, demands, distinctRoomsWithinStep: false,
                    ordinaryDrawPolicy: OrdinaryRoomDrawPolicy.ShuffleBag));
                Equal(RoomPlanOutcome.Success, result.Outcome);
                Equal(3, result.Placements.Take(3).Select(value => value.RoomId).Distinct().Count());
                Equal(3, result.Placements.Skip(3).Take(3).Select(value => value.RoomId).Distinct().Count());
            }
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void AFixedPrimaryCandidateIsConsumedBeforeItsCompanion()
        {
            var result = RoomPlanner.Solve(new RoomPlanProblem(5, 0, 1,
                new[] { Demand(1, 1, 0, false, 1), Demand(2, 1, 1, true, 1, 2) }, distinctRoomsWithinStep: false,
                ordinaryDrawPolicy: OrdinaryRoomDrawPolicy.ShuffleBag));
            Equal(RoomPlanOutcome.Success, result.Outcome);
            Equal(Room(2), result.Placements.Single(value => value.DoorIndex == 1).RoomId);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void BagResetsAtEachQuotaCycleInAMultiCycleWitness()
        {
            var result = RoomPlanner.Solve(new RoomPlanProblem(5, 0, 2,
                new[] { Demand(1, 1, 0, false, 1), Demand(2, 1, 1, true, 1, 2),
                    Demand(3, 2, 0, false, 2), Demand(4, 2, 1, true, 1, 2) }, distinctRoomsWithinStep: false,
                quotaCycleLength: 1, repeatingPeriod: true, ordinaryDrawPolicy: OrdinaryRoomDrawPolicy.ShuffleBag));
            Equal(RoomPlanOutcome.Success, result.Outcome);
            Equal(Room(2), result.Placements.Single(value => value.GlobalStep == 1 && value.DoorIndex == 1).RoomId);
            Equal(Room(1), result.Placements.Single(value => value.GlobalStep == 2 && value.DoorIndex == 1).RoomId);
        }
    }
}
