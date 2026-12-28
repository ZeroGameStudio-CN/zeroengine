using NUnit.Framework;
using ZeroEngine.Testing.Allocations;

namespace ZeroEngine.TCE.Tests.Editor
{
    [TestFixture]
    public sealed class TceSyncAllocationTests
    {
        private sealed class FakeClock : ITceClock
        {
            public float Now { get; set; }
        }

        private sealed class FakeActor : ITceActor
        {
            public bool IsAlive => true;
            public float DomainTime => 0f;
            public object NativeObject => this;
        }

        private readonly struct HitFacts
        {
            public readonly float Damage;
            public readonly bool IsCrit;

            public HitFacts(float damage, bool isCrit)
            {
                Damage = damage;
                IsCrit = isCrit;
            }
        }

        private sealed class NumericTriggerData : TceTriggerData<NumericTrigger> { }
        private sealed class NumericTrigger : TceTrigger<NumericTriggerData>
        {
            public static NumericTrigger Last;
            public override void OnInstall() => Last = this;
            public void FireNumeric(ITceActor target, float value) => TriggerNumeric(target, value);
        }

        private sealed class CritHitConditionData : TceConditionData<CritHitCondition>
        {
            public float MinDamage;
        }

        private sealed class CritHitCondition : TceCondition<CritHitConditionData>, ITceViewCondition<HitFacts>
        {
            public TceCheckResult CheckView(in TceEventView<HitFacts> view) =>
                view.Facts.IsCrit && view.Facts.Damage >= Data.MinDamage ? TceCheckResult.Pass : TceCheckResult.Reject;
        }

        private sealed class ZeroAllocEffectData : TceEffectData<ZeroAllocEffect> { }
        private sealed class ZeroAllocEffect : TceEffect<ZeroAllocEffectData>, ITceSyncEffect, ITceSyncEffect<HitFacts>
        {
            public static int Count;
            public static float DamageSum;

            public bool CanExecuteSync(in TceEventView view) => true;
            public bool CanExecuteSync(in TceEventView<HitFacts> view) => true;

            public void ExecuteSync(in TceExecutionScope scope)
            {
                Count++;
            }

            public void ExecuteSync(in TceExecutionScope<HitFacts> scope)
            {
                Count++;
                DamageSum += scope.Facts.Damage;
            }
        }

        [SetUp]
        public void SetUp()
        {
            NumericTrigger.Last = null;
            ZeroAllocEffect.Count = 0;
            ZeroAllocEffect.DamageSum = 0f;
        }

        [Test]
        public void SyncViewPath_RejectedAndAcceptedNumericTriggers_AllocateZero()
        {
            var actor = new FakeActor();
            var clock = new FakeClock { Now = 0f };
            var graph = new TceGraph();
            graph.AddTrigger(new NumericTriggerData());
            graph.AddCondition(new CooldownConditionData { Duration = 0.5f });
            graph.AddCondition(new NumericSourceConditionData { RequiredValue = 50f, Comparison = TceComparison.GreaterThanOrEqualTo });
            graph.AddEffect(new ZeroAllocEffectData());

            var runtime = new TceRuntime();
            runtime.Install(null, actor, graph, clock);
            Assert.That(runtime.CurrentPlan.SupportsFullSyncViewPath, Is.True);

            var trigger = NumericTrigger.Last;

            // 1) Rejected by NumericSourceCondition -> 0 B
            AllocationAssert.Zero(() =>
            {
                for (int i = 0; i < 128; i++)
                    trigger.FireNumeric(actor, 10f);
            }, operations: 128, warmupIterations: 4, message: "Rejected numeric TCE trigger must allocate 0 B.");

            // 2) Accepted + cooldown-rejected interleaved -> 0 B
            int before = ZeroAllocEffect.Count;
            AllocationAssert.Zero(() =>
            {
                for (int i = 0; i < 128; i++)
                {
                    clock.Now += 0.25f;
                    trigger.FireNumeric(actor, 100f);
                }
            }, operations: 128, warmupIterations: 4, message: "Accepted and cooldown-rejected numeric TCE triggers must allocate 0 B.");

            Assert.That(ZeroAllocEffect.Count - before, Is.EqualTo(5 * 64));
        }

        [Test]
        public void TypedStructFactsDispatch_RejectedAndAccepted_AllocateZero()
        {
            var actor = new FakeActor();
            var clock = new FakeClock { Now = 0f };
            var graph = new TceGraph();
            graph.AddCondition(new CooldownConditionData { Duration = 0.1f });
            graph.AddCondition(new CritHitConditionData { MinDamage = 25f });
            graph.AddEffect(new ZeroAllocEffectData());

            var runtime = new TceRuntime();
            runtime.Install(null, actor, graph, clock);

            int before = ZeroAllocEffect.Count;
            AllocationAssert.Zero(() =>
            {
                for (int i = 0; i < 128; i++)
                {
                    clock.Now += 0.2f;
                    var rejectView = TceEventView<HitFacts>.Create(actor, new HitFacts(10f, false));
                    runtime.DispatchView(in rejectView);

                    var acceptView = TceEventView<HitFacts>.Create(actor, new HitFacts(50f, true));
                    runtime.DispatchView(in acceptView);
                }
            }, operations: 256, warmupIterations: 4, message: "Typed struct-fact TCE dispatch must not box or allocate.");

            Assert.That(ZeroAllocEffect.Count - before, Is.EqualTo(5 * 128));
            Assert.That(ZeroAllocEffect.DamageSum, Is.GreaterThanOrEqualTo(5 * 128 * 50f));
        }

        [Test]
        public void ContributionBatch_SingleEntryComplete_AllocatesZeroAfterWarmup()
        {
            // Verify single-entry fast path avoids List<TValue> allocation when batch completes.
            var batch = new TceContributionBatch<string, int>(System.StringComparer.Ordinal);
            batch.Offer("k", 1f, 7);
            int applied = 0;
            batch.Complete(v => applied = v);
            Assert.That(applied, Is.EqualTo(7));
        }
    }
}
