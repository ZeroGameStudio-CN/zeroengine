using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Combat.MultiPart;

namespace ZeroEngine.Combat.Tests.MultiPart
{
    public sealed class PartRosterRuntimeTests
    {
        private static PartRosterDefinition CreateTwoHandBossRoster()
        {
            var parts = new[]
            {
                new PartSlotSpec("body", "core", PartRole.Core, "init", "boss_pos"),
                new PartSlotSpec("hand_l", "hands", PartRole.Destructible, "init", "hand_l_pos", +1, new[]
                {
                    new PartAnchorBinding("up", "hand_l_up"),
                    new PartAnchorBinding("create", "hand_l_create"),
                    new PartAnchorBinding("gather", "hand_l_sword"),
                    new PartAnchorBinding("opposite_gather", "hand_r_sword"),
                }),
                new PartSlotSpec("hand_r", "hands", PartRole.Destructible, "init", "hand_r_pos", -1, new[]
                {
                    new PartAnchorBinding("up", "hand_r_up"),
                    new PartAnchorBinding("create", "hand_r_create"),
                    new PartAnchorBinding("gather", "hand_r_sword"),
                    new PartAnchorBinding("opposite_gather", "hand_l_sword"),
                }),
                new PartSlotSpec("sword_1", "swords", PartRole.Weapon, "init", "reset_l"),
                new PartSlotSpec("sword_2", "swords", PartRole.Weapon, "init", "reset_m"),
                new PartSlotSpec("sword_3", "swords", PartRole.Weapon, "init", "reset_r"),
            };

            var rules = new[]
            {
                new PartInterruptRule("dead", "Dead", 0, System.Array.Empty<int>(),
                    PartConditionSpec.AllOf(new PartConditionClause(PartConditionKind.OwnerHealthValue, "", PartComparisonOp.LessOrEqual, 0f)),
                    isDeathRule: true),
                new PartInterruptRule("p1_hp", "P1ToP2_Health", 10, new[] { 0 },
                    PartConditionSpec.AllOf(
                        new PartConditionClause(PartConditionKind.GroupAliveCount, "hands", PartComparisonOp.Equal, 2f),
                        new PartConditionClause(PartConditionKind.OwnerHealthRatio, "", PartComparisonOp.LessOrEqual, 0.8f))),
                new PartInterruptRule("p1_hand", "P1ToP2_HandBroken", 20, new[] { 0 },
                    PartConditionSpec.AllOf(
                        new PartConditionClause(PartConditionKind.GroupBrokenCount, "hands", PartComparisonOp.GreaterOrEqual, 1f)),
                    consumeBreakGroupId: "hands"),
                new PartInterruptRule("p2_hp", "P2ToP3_Health", 10, new[] { 1 },
                    PartConditionSpec.AnyOf(
                        new PartConditionGroup(
                            new PartConditionClause(PartConditionKind.GroupAliveCount, "hands", PartComparisonOp.Equal, 2f),
                            new PartConditionClause(PartConditionKind.OwnerHealthRatio, "", PartComparisonOp.LessOrEqual, 0.5f)),
                        new PartConditionGroup(
                            new PartConditionClause(PartConditionKind.GroupAliveCount, "hands", PartComparisonOp.LessOrEqual, 1f),
                            new PartConditionClause(PartConditionKind.OwnerHealthRatio, "", PartComparisonOp.LessThan, 0.5f)))),
                new PartInterruptRule("p2_hands", "P2ToP3_HandsBroken", 20, new[] { 1 },
                    PartConditionSpec.AllOf(
                        new PartConditionClause(PartConditionKind.GroupAliveCount, "hands", PartComparisonOp.Equal, 0f)),
                    consumeBreakGroupId: "hands")
            };

            return new PartRosterDefinition("test_boss", parts, rules);
        }

        [Test]
        public void InterruptPriority_DeathBeatsPhaseAndBreak_AndBreakConsumesOnlyOnCommit()
        {
            var roster = new PartRosterRuntime(CreateTwoHandBossRoster());
            roster.BeginEncounter(1);
            roster.ReportPartHealth("hand_l", 0f, 100f);

            Assert.That(roster.GetGroupAliveCount("hands"), Is.EqualTo(1));
            Assert.That(roster.GetGroupBrokenCount("hands"), Is.EqualTo(1));
            Assert.That(roster.HasUnconsumedBreakInGroup("hands"), Is.True);

            // Death overrides hand break even in Phase 0.
            Assert.That(roster.TryEvaluateInterrupts(0, 0f, 1000f, includePhaseRules: true, out var deathRule), Is.True);
            Assert.That(deathRule.RuleId, Is.EqualTo("dead"));
            Assert.That(roster.HasUnconsumedBreakInGroup("hands"), Is.True);

            // While alive, P1 hand break matches; break stays unconsumed until CommitInterruptEntered.
            Assert.That(roster.TryEvaluateInterrupts(0, 900f, 1000f, includePhaseRules: true, out var breakRule), Is.True);
            Assert.That(breakRule.RuleId, Is.EqualTo("p1_hand"));
            Assert.That(roster.HasUnconsumedBreakInGroup("hands"), Is.True);

            roster.CommitInterruptEntered(breakRule.RuleId);
            Assert.That(roster.HasUnconsumedBreakInGroup("hands"), Is.False);
        }

        [Test]
        public void Phase2HealthThreshold_DistinguishesStrictLessThanWhenOneHandBroken()
        {
            var roster = new PartRosterRuntime(CreateTwoHandBossRoster());
            roster.BeginEncounter(1);

            // Both hands alive: <= 0.5 triggers p2_hp
            Assert.That(roster.TryEvaluateInterrupts(1, 500f, 1000f, true, out var ruleAtHalf), Is.True);
            Assert.That(ruleAtHalf.RuleId, Is.EqualTo("p2_hp"));

            // One hand broken: exact 0.5 does NOT trigger p2_hp, 0.49 DOES.
            roster.ReportPartHealth("hand_l", 0f, 100f);
            Assert.That(roster.TryEvaluateInterrupts(1, 500f, 1000f, true, out _), Is.False);
            Assert.That(roster.TryEvaluateInterrupts(1, 490f, 1000f, true, out var ruleBelowHalf), Is.True);
            Assert.That(ruleBelowHalf.RuleId, Is.EqualTo("p2_hp"));
        }

        [Test]
        public void AssignShuffledAnchors_IsDeterministicWithSeedAndUnique()
        {
            var roster = new PartRosterRuntime(CreateTwoHandBossRoster());
            roster.BeginEncounter(1);
            var swords = new List<string>();
            roster.GetGroupSlots("swords", swords);

            var outA = new List<(string PartSlotId, string AnchorId)>();
            var outB = new List<(string PartSlotId, string AnchorId)>();
            roster.AssignShuffledAnchors(swords, new[] { "reset_l", "reset_m", "reset_r" }, new SystemMultiPartRandom(42), outA);
            roster.AssignShuffledAnchors(swords, new[] { "reset_l", "reset_m", "reset_r" }, new SystemMultiPartRandom(42), outB);

            Assert.That(outA.Count, Is.EqualTo(3));
            Assert.That(outA, Is.EqualTo(outB));
            var uniqueAnchors = new HashSet<string>();
            for (int i = 0; i < outA.Count; i++) uniqueAnchors.Add(outA[i].AnchorId);
            Assert.That(uniqueAnchors.Count, Is.EqualTo(3));
        }
    }
}
