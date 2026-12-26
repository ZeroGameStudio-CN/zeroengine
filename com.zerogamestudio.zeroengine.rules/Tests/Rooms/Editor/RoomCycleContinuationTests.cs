using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
#if UNITY_EDITOR
using NUnit.Framework;
#endif

namespace ZeroEngine.Rooms.Tests
{
    public sealed class RoomCycleContinuationTests
    {
        private static string Id(int value) => value.ToString("x32");
        private static readonly StageId Stage = new StageId(Id(100));
        private static readonly BudgetGroupId Group = new BudgetGroupId(Id(101));
        private static readonly RoomCandidate[] Ordinary = { new RoomCandidate(new RoomId(Id(1))), new RoomCandidate(new RoomId(Id(2))) };
        private static RoomPlanningProfile Profile(int length, int guarantee, int optional, RoomPlanningRule[] rules,
            int globalGap = 0, int groupGap = 0, int limit = 10000) => new RoomPlanningProfile(new GenerationProfileId(Id(102)),
            new SpecialRoomBudget(guarantee, optional, BudgetScope.Cycle),
            new[] { new RoomPlanningStage(Stage, length, 2, Ordinary, guarantee, guarantee + optional) }, rules,
            Array.Empty<RoomReuseLimit>(), new[] { new BudgetGroupLimit(Group, guarantee + optional, BudgetScope.Cycle) },
            new Dictionary<BudgetGroupId, int> { [Group] = groupGap }, globalGap, limit);
        private static RoomPlanningRule Rule(int id, int first, int last, bool optional = false, int? lane = null) =>
            new RoomPlanningRule(new PlacementRuleId(Id(id)), Group, optional, false, first, last, 1, 1,
                new[] { new RoomCandidate(new RoomId(Id(200 + id))) }, lane);
        private static void Equal<T>(T expected, T actual)
        { if (!Equals(expected, actual)) throw new InvalidOperationException($"Expected {expected}, got {actual}."); }

#if UNITY_EDITOR
        [Test]
#endif
        public void AuthoredPrimaryLaneDoesNotSwapAFixedDoorWithItsCompanion()
        {
            var profile = Profile(2, 1, 0, new[] { Rule(10, 1, 1, lane: 0) });
            for (uint seed = 0; seed < 8; seed++)
            {
                var plan = RoomProfilePlanner.Solve(profile, seed);
                Equal(RoomPlanOutcome.Success, plan.Outcome); Equal(0, plan.Placements.Single(row => row.IsSpecial).DoorIndex);
                Equal(true, plan.Placements.Any(row => !row.IsSpecial && row.GlobalStep == 1 && row.DoorIndex == 1));
            }
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void MandatoryConditionalReservationIsIncludedInTheEndlessProof()
        {
            var profile = Profile(2, 0, 1, new[] { Rule(10, 1, 2, optional: true) }, groupGap: 3);
            try { RoomCycleContinuation.Prove(profile, "rules", 2); }
            catch (InvalidOperationException) { return; }
            throw new InvalidOperationException("A required reservation every two steps cannot sustain a three-step group gap.");
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void EachCommittedCycleLeavesItsNextFixedAnchorAvailable()
        {
            var profile = Profile(10, 2, 0, new[] { Rule(10, 2, 2, lane: 0), Rule(11, 7, 9, lane: 0) }, globalGap: 4);
            var witness = RoomCycleContinuation.Prove(profile, "rules", 2);
            Equal(64, witness.Identity.Length);
            var history = new List<RoomPlacement>();
            for (int index = 0; index < 3; index++)
            {
                var result = RoomCycleContinuation.Freeze(profile, 7, index, witness, "rules", history, new Dictionary<BudgetGroupId, int>());
                Equal(RoomPlanOutcome.Success, result.Outcome); history.AddRange(result.Placements);
            }
            var positions = history.Where(row => row.IsSpecial).Select(row => row.GlobalStep).OrderBy(value => value).ToArray();
            Equal(6, positions.Length); Equal(true, positions.Skip(1).Select((step, index) => step - positions[index] >= 4).All(value => value));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void ReplayWindowKeepsTheSerialRouteAcrossAnInfluentialSeam()
        {
            var profile = Profile(12, 1, 0, new[] { Rule(10, 2, 12) }, globalGap: 1, groupGap: 6);
            var witness = RoomCycleContinuation.Prove(profile, "rules", 2);
            var groups = new Dictionary<BudgetGroupId, int>();
            var profiles = Enumerable.Repeat(profile, 5).ToArray();
            bool needsPredecessor = false;
            for (uint seed = 1; seed <= 8; seed++)
            {
                var opening = RoomCycleContinuation.Freeze(profile, seed, 0, witness, "rules", Array.Empty<RoomPlacement>(), groups);
                var first = new RoomPlanCycle(0, profile.CycleLength, opening.Placements.Select(placement => new RoomDoorPlan(placement)));
                Equal(true, RoomCycleContinuation.TryFreezeReplayWindow(first, profiles, seed, witness, 2, CancellationToken.None, out var actual));

                var history = opening.Placements.ToList();
                for (int cycle = 1; cycle <= profiles.Length; cycle++)
                {
                    var expected = RoomCycleContinuation.Freeze(profile, seed, cycle, witness, "rules", history, groups);
                    Equal(expected.Outcome, actual[cycle - 1].Outcome);
                    Equal(expected.EvaluatedCandidates, actual[cycle - 1].EvaluatedCandidates);
                    Equal(expected.Diagnostic, actual[cycle - 1].Diagnostic);
                    Equal(true, expected.Placements.Select(Row).SequenceEqual(actual[cycle - 1].Placements.Select(Row)));
                    if (cycle > 1)
                    {
                        var unbound = RoomCycleContinuation.Freeze(profile, seed, cycle, witness, "rules", Array.Empty<RoomPlacement>(), groups);
                        needsPredecessor |= !expected.Placements.Select(Row).SequenceEqual(unbound.Placements.Select(Row)) ||
                            expected.EvaluatedCandidates != unbound.EvaluatedCandidates;
                    }
                    history.AddRange(expected.Placements);
                }
            }
            Equal(true, needsPredecessor);

            (string Opportunity, RoomId Room, int Step, int Door) Row(RoomPlacement placement) =>
                (placement.OpportunityId, placement.RoomId, placement.GlobalStep, placement.DoorIndex);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void ReplayWindowKeepsLargerGlobalSpacingOnTheSerialPath()
        {
            var profile = Profile(10, 2, 0, new[] { Rule(10, 2, 2), Rule(11, 7, 9) }, globalGap: 4);
            var witness = RoomCycleContinuation.Prove(profile, "rules", 2);
            var opening = RoomCycleContinuation.Freeze(profile, 7, 0, witness, "rules", Array.Empty<RoomPlacement>(),
                new Dictionary<BudgetGroupId, int>());
            var first = new RoomPlanCycle(0, profile.CycleLength, opening.Placements.Select(placement => new RoomDoorPlan(placement)));
            Equal(false, RoomCycleContinuation.TryFreezeReplayWindow(first, new[] { profile }, 7, witness, 2, CancellationToken.None, out var plan));
            Equal<RoomPlanResult[]>(null, plan);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void KnownSuccessorSurvivesExplorationBudgetExhaustion()
        {
            var initial = Profile(3, 0, 0, Array.Empty<RoomPlanningRule>());
            int explored = RoomProfilePlanner.Solve(initial, 0).EvaluatedCandidates;
            var profile = Profile(3, 0, 0, Array.Empty<RoomPlanningRule>(), limit: explored + 1);
            var witness = RoomCycleContinuation.Prove(profile, "rules", 1);
            var result = RoomCycleContinuation.Freeze(profile, 11, 0, witness, "rules", Array.Empty<RoomPlacement>(), new Dictionary<BudgetGroupId, int>());
            Equal(RoomPlanOutcome.Success, result.Outcome); Equal(6, result.Placements.Count);
            Equal(true, result.EvaluatedCandidates <= profile.SearchLimit); Equal(true, result.Diagnostic.Length > 0);
        }
    }
}
