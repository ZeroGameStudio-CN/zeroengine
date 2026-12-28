using NUnit.Framework;

namespace ZeroEngine.Combat.Tests
{
    public class ThreatTableCompatibilityTests
    {
        private static readonly ThreatDecayPolicy NoDecay = new(ThreatDecayMode.None, 0f, 0.01f);

        [Test]
        public void TargetRanking_DefersEvaluationAndIgnoresNullCandidates()
        {
            var a = new UnityEngine.GameObject("Far");
            var b = new UnityEngine.GameObject("Near");
            try
            {
                a.transform.position = UnityEngine.Vector3.right;
                var far = a.AddComponent<TargetableBase>();
                var near = b.AddComponent<TargetableBase>();
                var targets = new[] { far, null, near };
                int calls = 0;
                var scores = TargetPriority.SortByThreat(targets, x => { calls++; return x.Position.x; });
                Assert.AreEqual(0, calls);
                CollectionAssert.AreEqual(new[] { far, near }, scores);
                Assert.AreEqual(2, calls);
                CollectionAssert.AreEqual(new[] { near, far }, TargetPriority.SortByDistance(targets, default));
                Assert.AreSame(far, TargetPriority.GetFarthest(targets, default));

                var selector = new TargetSelector(new TargetSelectorConfig
                {
                    RelationType = TargetRelationType.Self, MaxRange = 1f
                });
                selector.AddExclude(near);
                var candidates = selector.SelectTargets(targets, 2);
                selector.Config.MaxRange = .25f;
                CollectionAssert.AreEqual(new[] { far }, candidates, "Deferred enumeration uses the filter settings at submission.");
                Assert.IsNull(selector.SelectTarget(targets));
                selector.ClearExcludes();
                near.SetTargetable(false);
                Assert.IsNull(selector.SelectTarget(targets));
                near.SetTargetable(true);
                near.SetTeamId(2);
                Assert.IsNull(selector.SelectTarget(targets));
                selector.SourceTeamId = 2;
                Assert.AreSame(near, selector.SelectTarget(targets));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(a);
                UnityEngine.Object.DestroyImmediate(b);
            }
        }

        [Test]
        public void NonFiniteInputAndOverflowLeaveANumericThreatTable()
        {
            var table = new ThreatTable<int>();
            var policy = new ThreatDecayPolicy(ThreatDecayMode.None, 0, 0);
            table.AddThreat(1, float.MaxValue, 1f);
            table.AddThreat(1, float.MaxValue, 2f);
            table.AddThreat(2, float.NaN, 1f);
            table.AddThreat(3, float.PositiveInfinity, 1f);
            table.AddThreat(4, 10f, float.NaN);
            table.Maintain(float.PositiveInfinity, policy, _ => false);

            Assert.That(table.Count, Is.EqualTo(1));
            Assert.That(table.PeekThreat(1, 2f, policy), Is.EqualTo(float.MaxValue));
            Assert.That(table.TryGetTopThreat(float.NaN, policy, _ => true, _ => true, out _), Is.False);
            Assert.That(table.TryGetTopThreat(2f, policy, _ => true, _ => true, out int target), Is.True);
            Assert.That(target, Is.EqualTo(1));
        }

        [Test]
        public void LegacyTickKeepsValuesEqualToTheThresholdAndBreaksTiesInEncounterOrder()
        {
            var table = new ThreatTable();
            table.AddThreat("first", 4f);
            table.SetThreat("second", 4f);
            table.AddThreat("below", 2f);
            table.Tick(new ThreatModifier { DecayRate = 0.5f, PruneThreshold = 2f });

            Assert.That(table.Count, Is.EqualTo(2));
            Assert.That(table.GetHighestThreat(), Is.EqualTo(("first", 2f)));
            Assert.That(table.GetSorted()[0].Value, Is.EqualTo(2f));
            table.MultiplyAll(0f);
            Assert.That(table.IsEmpty, Is.True);
            Assert.That(table.GetSorted(), Is.Empty);
        }

        [Test]
        public void LegacyTransferKeepsTheSourceAndRefreshesTheReceiversSortedView()
        {
            var source = new ThreatTable();
            source.RecordDamage("attacker", 10f, true, null);
            source.AddThreat("other", 5f);
            var receiver = new ThreatTable();
            receiver.SetThreat("other", 2f);
            Assert.That(receiver.GetSorted()[0].Key, Is.EqualTo("other"));

            source.TransferTo(receiver, 0.5f);

            Assert.That(source.GetThreat("attacker"), Is.EqualTo(15f));
            Assert.That(receiver.GetSorted()[0].Key, Is.EqualTo("attacker"));
            Assert.That(receiver.GetThreat("attacker"), Is.EqualTo(7.5f));
            Assert.That(receiver.GetThreat("other"), Is.EqualTo(4.5f));
        }

        [Test]
        public void TimedPeekLeavesTheStoredThreatAndTimestampAvailableForTheNextEmission()
        {
            var table = new ThreatTable<int>();
            var policy = new ThreatDecayPolicy(ThreatDecayMode.PercentPerSecond, 0.5f, 0.01f);
            table.AddThreat(1, 8f, 100f);

            Assert.That(table.PeekThreat(1, 102f, policy), Is.EqualTo(2f));
            Assert.That(table.PeekThreat(1, 101f, policy), Is.EqualTo(4f));
            table.AddThreat(1, 4f, 102f);
            Assert.That(table.PeekThreat(1, 102f, policy), Is.EqualTo(12f));
            Assert.That(table.PeekThreat(1, 103f, policy), Is.EqualTo(6f));
        }

        [Test]
        public void TimedTauntRefreshUsesOwnerTimeAndExpiresAtTheExactEnd()
        {
            var table = new ThreatTable<int>();
            var policy = new ThreatDecayPolicy(ThreatDecayMode.AbsolutePerSecond, 2f, 0.01f);
            table.AddThreat(0, 40f, 100f);
            table.AddThreat(1, 15f, 100f);
            Assert.That(table.ApplyTaunt(1, 9f, 3f, 100f), Is.True);
            Assert.That(table.ApplyTaunt(1, 1f, 4f, 102f), Is.True);

            Assert.That(table.TryGetTopThreat(103f, policy, IsEligible, IsEligible, out var active), Is.True);
            Assert.That(active, Is.EqualTo(1));
            Assert.That(table.PeekThreat(1, 103f, policy), Is.EqualTo(9f));
            Assert.That(table.TryGetTopThreat(106f, policy, IsEligible, IsEligible, out var expired), Is.True);
            Assert.That(expired, Is.Zero);
            Assert.That(table.PeekThreat(1, 106f, policy), Is.EqualTo(3f));
        }

        [Test]
        public void TimedMaintenanceKeepsTauntOnlyUntilExpiryAndPrunesAtAnInclusiveThreshold()
        {
            var table = new ThreatTable<int>();
            var policy = new ThreatDecayPolicy(ThreatDecayMode.AbsolutePerSecond, 2f, 2f);
            table.AddThreat(0, 4f, 0f);
            table.AddThreat(1, 4f, 0f);
            table.ApplyTaunt(1, 4f, 2f, 0f);

            table.Maintain(1f, policy, IsEligible);
            Assert.That(table.Count, Is.EqualTo(1));
            Assert.That(table.TryGetTauntTarget(1f, IsEligible, out var remaining), Is.True);
            Assert.That(remaining, Is.EqualTo(1));
            table.Maintain(2f, policy, IsEligible);
            Assert.That(table.Count, Is.Zero);
        }

        [Test]
        public void InvalidTauntIsDiscardedAndPoolRemovalClearsTheTargetHistory()
        {
            var table = new ThreatTable<string>();
            table.AddThreat("pooled", 12f, 1f);
            table.AddThreat("other", 12f, 1f);
            table.ApplyTaunt("pooled", 10f, 5f, 1f);
            Assert.That(table.ApplyTaunt("other", float.NaN, 5f, 1f), Is.False);
            Assert.That(table.ApplyTaunt("other", 10f, 5f, float.PositiveInfinity), Is.False);
            Assert.That(table.TryGetTauntTarget(2f, key => key != "pooled", out _), Is.False);
            Assert.That(table.TryGetTauntTarget(3f, IsEligible, out _), Is.False);

            Assert.That(table.TryGetTopThreat(3f, NoDecay, IsEligible, IsEligible, out var tied), Is.True);
            Assert.That(tied, Is.EqualTo("pooled"));
            Assert.That(table.Remove("pooled"), Is.True);
            Assert.That(table.PeekThreat("pooled", 3f, NoDecay), Is.Zero);
            Assert.That(table.TryGetTopThreat(4f, NoDecay, IsEligible, IsEligible, out var remaining), Is.True);
            Assert.That(remaining, Is.EqualTo("other"));
        }

        [Test]
        public void SharedTargetRankingIgnoresInvalidScoresAndKeepsTheFirstEqualCandidate()
        {
            var choice = new HighestScoreTarget<int>(float.MinValue);
            choice.Consider(1, float.NaN);
            choice.Consider(2, float.MinValue);
            Assert.That(choice.HasTarget, Is.False);
            choice.Consider(0, 0f);
            choice.Consider(3, 0f);
            Assert.That(choice.HasTarget, Is.True);
            Assert.That(choice.Target, Is.Zero);
            choice.Consider(4, 1f);
            Assert.That(choice.Target, Is.EqualTo(4));
        }

        [Test]
        public void GetRankedCandidates_PreservesTauntOrderWithoutMutatingTable()
        {
            var table = new ThreatTable<string>();
            var policy = new ThreatDecayPolicy(ThreatDecayMode.AbsolutePerSecond, 1f, 0.5f);
            table.AddThreat("p1", 50f, 10f);
            table.AddThreat("p2", 20f, 10f);
            table.AddThreat("dead", 90f, 10f);
            table.ApplyTaunt("p2", 5f, 4f, 10f);

            var ranked = new System.Collections.Generic.List<(string Target, float Threat, bool IsTaunted, float TauntPriority)>();
            int count = table.GetRankedCandidates(12f, policy, key => key != "dead", key => key != "dead", ranked);

            Assert.That(count, Is.EqualTo(2));
            Assert.That(ranked[0].Target, Is.EqualTo("p2"));
            Assert.That(ranked[0].IsTaunted, Is.True);
            Assert.That(ranked[1].Target, Is.EqualTo("p1"));
            Assert.That(ranked[1].IsTaunted, Is.False);
            Assert.That(table.Count, Is.EqualTo(3), "Read-only candidate query must not prune or mutate stored threat entries.");
        }

        private static bool IsEligible<T>(T _) => true;
    }
}
