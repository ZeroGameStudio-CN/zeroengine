using System;
using System.Collections.Generic;
using System.Linq;
#if UNITY_EDITOR
using NUnit.Framework;
#endif

namespace ZeroEngine.Rooms.Tests
{
    public sealed class RoomCountRangeTests
    {
        private static string Id(int n) => n.ToString("x32");
        private static RoomId Room(int n) => new RoomId(Id(n));
        private static BudgetGroupId Group => new BudgetGroupId(Id(100));
        private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        private static RoomPlanningProfile Profile(RoomCountRange count, RoomCountRange? roomCount = null, bool cyclic = false)
        {
            var rules = new[] { 1, 2, 3 }.Select(n => new RoomPlanningRule(new PlacementRuleId(Id(200 + n)), Group,
                false, true, 1, 6, 0, 1, new[] { new RoomCandidate(Room(1)), new RoomCandidate(Room(2)) }));
            return new RoomPlanningProfile(new GenerationProfileId(Id(500)),
                new SpecialRoomBudget(count, RoomCountRange.Exact(0), cyclic ? BudgetScope.Cycle : BudgetScope.Run),
                new[] { new RoomPlanningStage(new StageId(Id(300)), 6, 1, new[] { new RoomCandidate(Room(10)) }, 0, 6) },
                rules, roomCount.HasValue ? new[] { new RoomReuseLimit(Room(1), 0, roomCount.Value) } : Array.Empty<RoomReuseLimit>(),
                new[] { new BudgetGroupLimit(Group, 3, BudgetScope.Cycle) }, new Dictionary<BudgetGroupId, int>(), minimumSpecialDistance: 1);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void TotalRangeUsesDifferentCountsAndRepeatsExactlyForTheSameSeed()
        {
            var profile = Profile(new RoomCountRange(1, 3)); var observed = new HashSet<int>();
            for (uint seed = 0; seed < 64; seed++)
            {
                var a = RoomProfilePlanner.Solve(profile, seed); var b = RoomProfilePlanner.Solve(profile, seed);
                Check(a.Outcome == RoomPlanOutcome.Success && b.Outcome == RoomPlanOutcome.Success, "Range plan failed.");
                int count = a.Placements.Count(p => p.IsSpecial); Check(profile.Budget.Count.Contains(count), "Total outside range."); observed.Add(count);
                Check(string.Join(";", a.Placements.Select(p => p.OpportunityId + p.RoomId.Value)) ==
                      string.Join(";", b.Placements.Select(p => p.OpportunityId + p.RoomId.Value)), "Same seed rerolled.");
            }
            Check(observed.SetEquals(new[] { 1, 2, 3 }), "Range did not cover its legal count choices.");
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void RoomIdentityMinimumAndMaximumAggregateAcrossAllRules()
        {
            var profile = Profile(RoomCountRange.Exact(2), RoomCountRange.Exact(1));
            for (uint seed = 0; seed < 48; seed++)
            {
                var result = RoomProfilePlanner.Solve(profile, seed);
                Check(result.Outcome == RoomPlanOutcome.Success, "Cross-rule room quota failed.");
                Check(result.Placements.Count(p => p.RoomId == Room(1)) == 1, "Room identity quota was applied per rule instead of globally.");
                Check(result.Placements.Count(p => p.IsSpecial) == 2, "Total quota changed.");
            }
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void ZeroRangeDisablesEligibleSpecialPlacements()
        {
            var result = RoomProfilePlanner.Solve(Profile(RoomCountRange.Exact(0)), 17);
            Check(result.Outcome == RoomPlanOutcome.Success && result.Placements.All(p => !p.IsSpecial), "Zero range produced specials.");
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void RoomMinimumCannotBeSilentlyDroppedWhenNoCountCombinationFits()
        {
            var result = RoomProfilePlanner.Solve(Profile(RoomCountRange.Exact(1), RoomCountRange.Exact(2)), 5);
            Check(result.Outcome == RoomPlanOutcome.Infeasible, "Impossible room minimum was not rejected.");
            Check(result.Placements.Count == 0, "A partial plan escaped a failed minimum.");
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void RangedEndlessCyclesRespectRoomQuotasAndTheBoundaryWitness()
        {
            var profile = Profile(new RoomCountRange(1, 3), RoomCountRange.Exact(1), true);
            var witness = RoomCycleContinuation.Prove(profile, "ranges-test", 4); var history = new List<RoomPlacement>();
            for (int cycle = 0; cycle < 8; cycle++)
            {
                var result = RoomCycleContinuation.Freeze(profile, 19, cycle, witness, "ranges-test", history, new Dictionary<BudgetGroupId, int>());
                Check(result.Outcome == RoomPlanOutcome.Success, "Endless range continuation failed.");
                Check(profile.Budget.Count.Contains(result.Placements.Count(p => p.IsSpecial)), "Endless total outside range.");
                Check(result.Placements.Count(p => p.RoomId == Room(1)) == 1, "Endless room quota was lost."); history.AddRange(result.Placements);
            }
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void TotalRangeIncludesConditionalReservationsOnlyOnce()
        {
            var profile = new RoomPlanningProfile(new GenerationProfileId(Id(500)),
                new SpecialRoomBudget(RoomCountRange.Exact(1), RoomCountRange.Exact(1), BudgetScope.Run),
                new[] { new RoomPlanningStage(new StageId(Id(300)), 3, 1, new[] { new RoomCandidate(Room(10)) }, 0, 3) },
                new[] { new RoomPlanningRule(new PlacementRuleId(Id(201)), Group, true, false, 1, 3, 1, 1, new[] { new RoomCandidate(Room(1)) }) },
                Array.Empty<RoomReuseLimit>(), new[] { new BudgetGroupLimit(Group, 1, BudgetScope.Run) }, new Dictionary<BudgetGroupId, int>());
            var result = RoomProfilePlanner.Solve(profile, 2);
            Check(result.Outcome == RoomPlanOutcome.Success && result.Placements.Count(p => p.IsSpecial) == 1 &&
                  result.Placements.Count(p => p.Optional) == 1, "Conditional reservation was counted twice or lost.");
        }
#if UNITY_EDITOR
        [Test]
#endif
        public void ConditionalMinimumHasARepeatableEndlessReservationWitness()
        {
            var stage = new RoomPlanningStage(new StageId(Id(300)), 4, 1, new[] { new RoomCandidate(Room(10)) }, 0, 4);
            var profile = new RoomPlanningProfile(new GenerationProfileId(Id(500)),
                new SpecialRoomBudget(new RoomCountRange(1, 2), RoomCountRange.Exact(1), BudgetScope.Cycle), new[] { stage },
                new[] { new RoomPlanningRule(new PlacementRuleId(Id(201)), Group, true, false, 1, 4, 0, 2, new[] { new RoomCandidate(Room(1)) }) },
                Array.Empty<RoomReuseLimit>(), new[] { new BudgetGroupLimit(Group, 2, BudgetScope.Cycle) }, new Dictionary<BudgetGroupId, int>());
            var witness = RoomCycleContinuation.Prove(profile, "conditional-minimum", 4); var history = new List<RoomPlacement>();
            for (int cycle = 0; cycle < 5; cycle++)
            {
                var plan = RoomCycleContinuation.Freeze(profile, 9, cycle, witness, "conditional-minimum", history, new Dictionary<BudgetGroupId, int>());
                Check(plan.Outcome == RoomPlanOutcome.Success && plan.Placements.Count(p => p.Optional) == 1, "Conditional minimum vanished at the cycle seam.");
                history.AddRange(plan.Placements);
            }
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void LegacyRecordNormalizesToRangesWithoutChangingAnyFrozenDoor()
        {
            var profile = Profile(RoomCountRange.Exact(2)); var plan = RoomProfilePlanner.Solve(profile, 7);
            var identity = new RunGenerationIdentity(new GameModeId(Id(700)), profile.Id, "1", "content", "rules", "bindings");
            var state = new RoomRunState("legacy-range-upgrade", identity, 7, false, profile.Budget, profile.GroupLimits);
            state.AppendCycle(new RoomPlanCycle(0, 6, plan.Placements.Select(p => new RoomDoorPlan(p, "NULL", ""))));
            var record = RoomRunRecordCodec.Capture(state, 0, 0, 0); record.CountSchema = 0; record.SpecialCountMaximum = 0;
            var restored = RoomRunRecordCodec.Restore(record);
            Check(restored.Budget.Count == RoomCountRange.Exact(2), "Legacy exact budget changed.");
            Check(restored.Cycles[0].Fingerprint == state.Cycles[0].Fingerprint, "Legacy route rerolled during data normalization.");
            record.CountSchema = 2;
            Check(RoomRunRecordCodec.Classify(record) == SavedRunFormat.UnknownOrFuture, "Future count records were treated as current.");
        }

    }
}
