using System;
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.BehaviorTree;

namespace ZeroEngine.AI.Tests
{
    public sealed class LegacyWeightedSelectionTests
    {
        [Test]
        public void EligibilityIsEvaluatedOnceInAuthoredOrderBeforeAnyWeightRead()
        {
            var selector = new LegacyWeightedSelection<Rule>();
            var rules = new[] { new Rule("first", 1, 8), new Rule("middle", 0, 3), new Rule("last", 0, 2) };
            var trace = new List<string>();
            bool chosen = selector.TrySelect(rules, rule => { trace.Add("guard " + rule.Name); return true; },
                rule => rule.Priority, rule => { trace.Add("weight " + rule.Name); return rule.Weight; },
                (min, max) => { trace.Add($"draw {min} {max}"); return 3; }, _ => false, out int result);
            Assert.That(chosen, Is.True);
            Assert.That(result, Is.EqualTo(2));
            CollectionAssert.AreEqual(new[] {"guard first", "guard middle", "guard last", "weight middle", "weight last",
                "draw 0 5", "weight middle", "weight last"}, trace);
        }

        [Test]
        public void OneEligibleRuleBypassesTheRandomSource()
        {
            var rules = new[] { new Rule("blocked", 0, 10), new Rule("chosen", 1, 0) };
            var selector = new LegacyWeightedSelection<Rule>();
            Assert.That(selector.TrySelect(rules, rule => rule.Name == "chosen",
                _ => throw new InvalidOperationException("unexpected priority read"),
                _ => throw new InvalidOperationException("unexpected weight read"),
                (_, __) => throw new InvalidOperationException("unexpected draw"), _ => false, out int result), Is.True);
            Assert.That(result, Is.EqualTo(1));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void SuppressionReadsTheSingleCandidateAfterAllGuardsFinish(bool useArray)
        {
            var initialRules = new[] { new Rule("first", 0, 1), new Rule("last", 0, 1) };
            IList<Rule> source = useArray ? (IList<Rule>)initialRules : new List<Rule>(initialRules);
            var rules = (IReadOnlyList<Rule>)source;
            var selector = new LegacyWeightedSelection<Rule>();
            var trace = new List<string>();
            bool selected = selector.TrySelect(rules, rule =>
            {
                trace.Add(rule.Name);
                if (rule.Name == "first") return true;
                source[0] = new Rule("replacement", 0, 1);
                return false;
            }, _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException(),
                (_, __) => throw new InvalidOperationException(), rule =>
                {
                    trace.Add(rule.Name);
                    return true;
                }, out int ordinal);

            Assert.That(selected, Is.False);
            Assert.That(ordinal, Is.EqualTo(-1));
            CollectionAssert.AreEqual(new[] { "first", "last", "replacement" }, trace);
        }

        [Test]
        public void ListGrowthDuringEligibilityIsObservedInOrder()
        {
            var rules = new List<Rule> { new Rule("first", 0, 1) };
            var selector = new LegacyWeightedSelection<Rule>();
            bool selected = selector.TrySelect(rules, rule =>
            {
                if (rule.Name == "appended") return true;
                rules.Add(new Rule("appended", 0, 1));
                return false;
            }, _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException(),
                (_, __) => throw new InvalidOperationException(), _ => false, out int ordinal);

            Assert.That(selected, Is.True);
            Assert.That(ordinal, Is.EqualTo(1));
        }

        [Test]
        public void ZeroGroupWeightDrawsAgainstThePriorityGroupSize()
        {
            var rules = new[] { new Rule("first zero", 0, 0), new Rule("other tier", 1, 25), new Rule("second zero", 0, 0) };
            var draws = new List<(int min, int max)>();
            var selector = new LegacyWeightedSelection<Rule>();
            Assert.That(selector.TrySelect(rules, _ => true, rule => rule.Priority, rule => rule.Weight,
                (min, max) => { draws.Add((min, max)); return 1; }, _ => false, out int result), Is.True);
            Assert.That(result, Is.EqualTo(2));
            CollectionAssert.AreEqual(new[] { (0, 2) }, draws);
        }

        [Test]
        public void SuppressionRedrawsEvenWhenOnlyOneRuleRemainsAtTheBestPriority()
        {
            var rules = new[] { new Rule("self", 0, 1), new Rule("move", 0, 1), new Rule("fallback", 1, 8) };
            var draws = new List<(int min, int max)>();
            var selector = new LegacyWeightedSelection<Rule>();
            Assert.That(selector.TrySelect(rules, _ => true, rule => rule.Priority, rule => rule.Weight,
                (min, max) => { draws.Add((min, max)); return 0; }, rule => rule.Name == "self", out int result), Is.True);
            Assert.That(result, Is.EqualTo(1));
            CollectionAssert.AreEqual(new[] { (0, 2), (0, 1) }, draws);
        }

        [Test]
        public void RereadsEffectiveWeightsAndKeepsTheLastRuleFallback()
        {
            var rules = new[] { new Rule("first", 0, 0), new Rule("second", 0, 0) };
            int weightReads = 0;
            var selector = new LegacyWeightedSelection<Rule>();
            Assert.That(selector.TrySelect(rules, _ => true, rule => rule.Priority,
                _ => ++weightReads <= 2 ? 4 : 1,
                (min, max) => { Assert.That(max, Is.EqualTo(8)); return 7; }, _ => false, out int result), Is.True);
            Assert.That(result, Is.EqualTo(1));
            Assert.That(weightReads, Is.EqualTo(4));
        }

        [Test]
        public void AForcedFailureDoesNotLeakEligibleRulesIntoTheNextSelection()
        {
            var selector = new LegacyWeightedSelection<Rule>();
            var rules = new[] { new Rule("first", 0, int.MaxValue), new Rule("second", 0, 1) };
            Assert.Throws<OverflowException>(() => selector.TrySelect(rules, _ => true,
                x => x.Priority, x => x.Weight, (_, __) => 0, _ => false, out _));
            Assert.That(selector.TrySelect(rules, x => x.Name == "second", x => x.Priority, x => x.Weight,
                (_, __) => throw new InvalidOperationException("unexpected draw"), _ => true, out int result), Is.False);
            Assert.That(result, Is.EqualTo(-1));
            Assert.That(selector.TrySelect(rules, _ => true, x => x.Priority, _ => 0,
                (_, max) => max - 1, _ => false, out int retry), Is.True);
            Assert.That(retry, Is.EqualTo(1));
        }

        private readonly struct Rule
        {
            public Rule(string name, int priority, int weight) { Name = name; Priority = priority; Weight = weight; }
            public string Name { get; }
            public int Priority { get; }
            public int Weight { get; }
        }
    }
}
