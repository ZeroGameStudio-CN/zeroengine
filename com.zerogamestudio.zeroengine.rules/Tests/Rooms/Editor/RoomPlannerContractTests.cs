using System;
using System.Linq;
#if UNITY_EDITOR
using NUnit.Framework;
#endif

namespace ZeroEngine.Rooms.Tests
{
    public sealed class RoomPlannerContractTests
    {
        private static string Id(int value) => value.ToString("x32");
        private static RoomId Room(int value) => new RoomId(Id(value));
        private static StageId Stage => new StageId(Id(100));
        private static BudgetGroupId Group => new BudgetGroupId(Id(200));
        private static RoomPlacementOption Option(int step, int room, int door = 0, bool single = false) =>
            new RoomPlacementOption(step, door, Stage, Room(room), singleDoor: single);
        private static RoomPlacementDemand Demand(int id, RoomPlacementOption[] options,
            bool special = false, bool filler = false, bool optional = false) =>
            new RoomPlacementDemand(Id(id), new PlacementRuleId(Id(id + 1000)), options,
                special ? Group : (BudgetGroupId?)null, optional, filler);
        private static void Equal<T>(T expected, T actual)
        {
            if (!Equals(expected, actual)) throw new InvalidOperationException($"Expected {expected}, got {actual}.");
        }
        private static string Describe(RoomPlanResult result) => string.Join(";", result.Placements.Select(value =>
            $"{value.OpportunityId}/{value.GlobalStep}/{value.DoorIndex}/{value.RoomId}/{value.Optional}"));

#if UNITY_EDITOR
        [Test]
#endif
        public void ScarceRoomIsReservedForItsOnlyEligibleSlot()
        {
            var demands = new[] { Demand(1, new[] { Option(1, 1), Option(1, 2) }), Demand(2, new[] { Option(2, 1) }) };
            var result = RoomPlanner.Solve(new RoomPlanProblem(1, 0, 2, demands,
                roomLimits: new[] { new RoomReuseLimit(Room(1), maximumPerCycle: 1), new RoomReuseLimit(Room(2), maximumPerCycle: 1) }));
            Equal(RoomPlanOutcome.Success, result.Outcome);
            Equal(Room(2), result.Placements[0].RoomId);
            Equal(Room(1), result.Placements[1].RoomId);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void FillerFailureBacktracksTheEarlierSpecialRoomChoice()
        {
            for (uint seed = 0; seed < 12; seed++)
            {
                var demands = new[]
                {
                    Demand(1, new[] { Option(1, 1), Option(1, 2) }, special: true),
                    Demand(2, new[] { Option(1, 3) }, filler: true),
                    Demand(3, new[] { Option(2, 1) }, filler: true)
                };
                var result = RoomPlanner.Solve(new RoomPlanProblem(seed, 0, 2, demands,
                    roomLimits: new[] { new RoomReuseLimit(Room(1), maximumPerCycle: 1) }));
                Equal(RoomPlanOutcome.Success, result.Outcome);
                Equal(2, result.Placements.Count);
                Equal(Room(2), result.Placements[0].RoomId);
                Equal(Room(1), result.Placements[1].RoomId);
            }
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void CurrentCycleLeavesRoomForNextMandatorySpecial()
        {
            var next = Demand(90, new[] { Option(12, 1) }, special: true);
            var boundary = new RoomPlacement(next, next.Options[0]);
            var demands = new[]
            {
                Demand(1, new[] { Option(2, 1) }, special: true),
                Demand(2, new[] { Option(7, 2), Option(9, 2) }, special: true)
            };
            for (uint seed = 0; seed < 12; seed++)
            {
                var result = RoomPlanner.Solve(new RoomPlanProblem(seed, 0, 10, demands, 4, new[] { boundary }));
                Equal(RoomPlanOutcome.Success, result.Outcome);
                Equal(7, result.Placements[1].GlobalStep);
            }
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void PastAndFutureReservationsCannotExceedAnUnusedRoomsRunLimit()
        {
            var future = Demand(90, new[] { Option(3, 1) });
            var result = RoomPlanner.Solve(new RoomPlanProblem(3, 1, 1,
                new[] { Demand(1, new[] { Option(2, 2) }) },
                boundaryPlacements: new[] { new RoomPlacement(future, future.Options[0]) },
                roomLimits: new[] { new RoomReuseLimit(Room(1), maximumPerRun: 1) },
                priorRunRoomCounts: new System.Collections.Generic.Dictionary<RoomId, int> { [Room(1)] = 1 }));
            Equal(RoomPlanOutcome.Infeasible, result.Outcome);
            Equal(0, result.Placements.Count);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void PastBoundaryIsNotCountedAgainAgainstTheRunLimit()
        {
            var past = Demand(89, new[] { Option(1, 1) });
            var future = Demand(90, new[] { Option(3, 1) });
            var result = RoomPlanner.Solve(new RoomPlanProblem(3, 1, 1,
                new[] { Demand(1, new[] { Option(2, 2) }) },
                boundaryPlacements: new[] { new RoomPlacement(past, past.Options[0]), new RoomPlacement(future, future.Options[0]) },
                roomLimits: new[] { new RoomReuseLimit(Room(1), maximumPerRun: 2) },
                priorRunRoomCounts: new System.Collections.Generic.Dictionary<RoomId, int> { [Room(1)] = 1 }));
            Equal(RoomPlanOutcome.Success, result.Outcome);
            Equal(1, result.Placements.Count);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void SingleDoorPlacementSuppressesOrdinarySiblingFillers()
        {
            var demands = new[]
            {
                Demand(1, new[] { Option(1, 1, single: true) }, special: true),
                Demand(2, new[] { Option(1, 2) }, filler: true),
                Demand(3, new[] { Option(1, 3, door: 1) }, filler: true)
            };
            var result = RoomPlanner.Solve(new RoomPlanProblem(3, 0, 1, demands));
            Equal(RoomPlanOutcome.Success, result.Outcome);
            Equal(1, result.Placements.Count);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void LaterSingleDoorFillerCanSuppressAnEarlierOrdinaryFiller()
        {
            var demands = new[]
            {
                Demand(1, new[] { Option(1, 1) }, filler: true),
                Demand(2, new[] { Option(1, 2, door: 1, single: true) }, filler: true)
            };
            var result = RoomPlanner.Solve(new RoomPlanProblem(3, 0, 1, demands));
            Equal(RoomPlanOutcome.Success, result.Outcome);
            Equal(1, result.Placements.Count);
            Equal(Room(2), result.Placements[0].RoomId);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void MixedFillerPoolCanBacktrackToItsSuppressingCandidate()
        {
            var demands = new[]
            {
                Demand(1, new[] { Option(1, 1) }, filler: true),
                Demand(2, new[] { Option(1, 2, door: 1, single: true), Option(1, 3, door: 1) }, filler: true)
            };
            for (uint seed = 0; seed < 12; seed++)
            {
                var result = RoomPlanner.Solve(new RoomPlanProblem(seed, 0, 1, demands,
                    roomLimits: new[] { new RoomReuseLimit(Room(3), maximumPerCycle: 0) }));
                Equal(RoomPlanOutcome.Success, result.Outcome);
                Equal(1, result.Placements.Count);
                Equal(Room(2), result.Placements[0].RoomId);
            }
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void DeferredFillerCannotDisappearWithoutAnActualSuppressor()
        {
            var demands = new[]
            {
                Demand(1, new[] { Option(1, 1) }, filler: true),
                Demand(2, new[] { Option(1, 2, single: true) }, filler: true)
            };
            var result = RoomPlanner.Solve(new RoomPlanProblem(3, 0, 1, demands,
                roomLimits: new[]
                {
                    new RoomReuseLimit(Room(1), maximumPerCycle: 0),
                    new RoomReuseLimit(Room(2), maximumPerCycle: 0)
                }));
            Equal(RoomPlanOutcome.Infeasible, result.Outcome);
            Equal(0, result.Placements.Count);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void ConditionalOverlayKeepsItsOrdinaryBaseDoor()
        {
            var demands = new[]
            {
                Demand(1, new[] { Option(1, 1) }, special: true, optional: true),
                Demand(2, new[] { Option(1, 2) }, filler: true)
            };
            var result = RoomPlanner.Solve(new RoomPlanProblem(3, 0, 1, demands));
            Equal(RoomPlanOutcome.Success, result.Outcome);
            Equal(2, result.Placements.Count);
            Equal(1, result.Placements.Count(value => value.Optional));
            var guaranteed = RoomPlanner.Solve(new RoomPlanProblem(3, 0, 1, demands,
                stageLimits: new[] { new StageOpportunityLimit(Stage, 1, 2) }));
            Equal(RoomPlanOutcome.Infeasible, guaranteed.Outcome);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void ConditionalSingleDoorIsRejectedWithoutDroppingTheFallback()
        {
            bool rejected = false;
            try { Demand(1, new[] { Option(1, 1, single: true) }, special: true, optional: true); }
            catch (ArgumentException error)
            {
                rejected = error.Message.Contains("ordinary fallback");
            }
            Equal(true, rejected);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void ReorderingAndDuplicateTagMatchesDoNotChangeThePlan()
        {
            var first = Demand(1, new[] { Option(1, 1), Option(1, 2), Option(1, 1) });
            var second = Demand(2, new[] { Option(2, 1), Option(2, 2) });
            Equal(2, first.Options.Count);
            var a = RoomPlanner.Solve(new RoomPlanProblem(123, 0, 2, new[] { first, second }));
            var b = RoomPlanner.Solve(new RoomPlanProblem(123, 0, 2, new[]
            {
                Demand(2, second.Options.Reverse().ToArray()), Demand(1, first.Options.Reverse().ToArray())
            }));
            Equal(RoomPlanOutcome.Success, a.Outcome);
            Equal(Describe(a), Describe(b));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void SearchLimitIsNotReportedAsProofOfInfeasibility()
        {
            var result = RoomPlanner.Solve(new RoomPlanProblem(1, 0, 1,
                new[] { Demand(1, new[] { Option(1, 1), Option(1, 2) }) }, searchLimit: 1));
            Equal(RoomPlanOutcome.SearchBudgetExceeded, result.Outcome);
            Equal(0, result.Placements.Count);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void LongFiniteRouteDoesNotDependOnRecursiveCallStack()
        {
            var demands = Enumerable.Range(1, 200).Select(step => Demand(step,
                new[] { Option(step, step) })).ToArray();
            var result = RoomPlanner.Solve(new RoomPlanProblem(42, 0, 200, demands));
            Equal(RoomPlanOutcome.Success, result.Outcome);
            Equal(200, result.Placements.Count);
        }
    }
}
