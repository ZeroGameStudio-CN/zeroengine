using System;
using System.Collections.Generic;
using System.Linq;
#if UNITY_EDITOR
using NUnit.Framework;
#endif

namespace ZeroEngine.Rooms.Tests
{
    public sealed class RoomContentVariantTests
    {
        private static string Id(int value) => value.ToString("x32");
        private static RoomId Room(int value) => new RoomId(Id(value));
        private static RoomCandidate[] Pool(int room) => new[] { new RoomCandidate(Room(room)) };
        private static readonly PlacementRuleId FixedRule = new PlacementRuleId(Id(100));
        private static RoomPlanningProfile Profile() => new RoomPlanningProfile(new GenerationProfileId(Id(500)),
            new SpecialRoomBudget(0, 0, BudgetScope.Run), new[] { new RoomPlanningStage(new StageId(Id(300)), 4, 1, Pool(1), 0, 0) },
            new[] { new RoomPlanningRule(FixedRule, null, false, true, 2, 2, 1, 1, Pool(4)) },
            Array.Empty<RoomReuseLimit>(), Array.Empty<BudgetGroupLimit>(), new Dictionary<BudgetGroupId, int>());
        private static RoomContentVariant Variant(int id, int room, int weight = 1) => new RoomContentVariant(Id(id), weight,
            new RoomPoolWindow(2, 3, Pool(room)), new Dictionary<PlacementRuleId, IReadOnlyList<RoomCandidate>> { [FixedRule] = Pool(room + 10) });
        private static void Equal<T>(T expected, T actual)
        {
            if (!Equals(expected, actual)) throw new InvalidOperationException($"Expected {expected}, got {actual}.");
        }
        private static void Reject(Action action)
        {
            try { action(); } catch (ArgumentException) { return; } catch (InvalidOperationException) { return; }
            throw new InvalidOperationException("Invalid content specialization was accepted.");
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void VariantReplacesOnlyItsWindowAndExplicitFixedTargets()
        {
            var source = Profile();
            var selection = RoomContentVariants.Select(source, new[] { new RoomVariantGroup(Id(600), 0, new[] { Variant(601, 2) }) }, 7, 0);
            var result = RoomProfilePlanner.Solve(selection.Profile, 7);
            Equal(RoomPlanOutcome.Success, result.Outcome);
            Equal(string.Join(",", new[] { Room(1), Room(12), Room(2), Room(1) }), string.Join(",", result.Placements.Select(value => value.RoomId)));
            Equal(Room(1), source.Stages[0].OrdinaryRooms[0].RoomId);
            Equal(Room(4), source.Rules[0].Rooms[0].RoomId);
            Equal(Id(601), selection.Decisions[Id(600)]);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void VariantOrderingCannotChangeASeedDecision()
        {
            var alternatives = new[] { Variant(601, 2), Variant(602, 3, 3) };
            for (uint seed = 0; seed < 12; seed++)
            {
                var a = RoomContentVariants.Select(Profile(), new[] { new RoomVariantGroup(Id(600), 1, alternatives) }, seed, 0);
                var b = RoomContentVariants.Select(Profile(), new[] { new RoomVariantGroup(Id(600), 1, alternatives.Reverse()) }, seed, 0);
                Equal(a.Decisions[Id(600)], b.Decisions[Id(600)]);
            }
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void ContentPolicyCanExcludeABranchWithoutDisablingTheBase()
        {
            var group = new RoomVariantGroup(Id(600), 1, new[] { Variant(601, 2) });
            var selected = RoomContentVariants.Select(Profile(), new[] { group }, 7, 0, Array.Empty<string>());
            Equal(string.Empty, selected.Decisions[Id(600)]);
            Equal(0, selected.Profile.OrdinaryOverrides.Count);
            Reject(() => RoomContentVariants.Select(Profile(), new[] { group }, 7, 0, new[] { Id(999) }));
            Reject(() => RoomContentVariants.Select(Profile(), new[] { new RoomVariantGroup(Id(600), 0, group.Variants) }, 7, 0, Array.Empty<string>()));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void UnselectedInvalidBranchStillBlocksPublication()
        {
            var invalid = new RoomContentVariant(Id(601), 1, new RoomPoolWindow(2, 3, Pool(2)),
                new Dictionary<PlacementRuleId, IReadOnlyList<RoomCandidate>> { [new PlacementRuleId(Id(999))] = Pool(3) });
            Reject(() => RoomContentVariants.Select(Profile(), new[] { new RoomVariantGroup(Id(600), 100, new[] { invalid }) }, 7, 0, Array.Empty<string>()));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void RestoredBranchDecisionIsNotRolledAgain()
        {
            var group = new RoomVariantGroup(Id(600), 100, new[] { Variant(601, 2) });
            var choices = new Dictionary<string, string> { [Id(600)] = Id(601) };
            var selection = RoomContentVariants.Select(Profile(), new[] { group }, 999, 0, fixedDecisions: choices);
            Equal(Id(601), selection.Decisions[Id(600)]);
            Reject(() => RoomContentVariants.Select(Profile(), new[] { group }, 999, 0, fixedDecisions: new Dictionary<string, string>()));
        }
    }
}
