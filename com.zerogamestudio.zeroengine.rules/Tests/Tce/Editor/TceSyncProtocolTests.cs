using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace ZeroEngine.TCE.Tests.Editor
{
    [TestFixture]
    public sealed class TceSyncProtocolTests
    {
        private sealed class FakeLifetime : ITceObjectLifetime
        {
            public object Identity => this;
            public object NativeObject => this;
            public long Activation { get; set; }
            public long World { get; set; }
            public bool IsValid { get; set; } = true;
            public bool IsActive { get; set; } = true;
        }

        private sealed class FakeClock : ITceClock
        {
            public float Now { get; set; }
        }

        private sealed class FakeActor : ITceActor
        {
            public bool IsAlive { get; set; } = true;
            public float DomainTime { get; set; }
            public object NativeObject => this;
        }

        private sealed class CountingRandom : ITceRandomSource
        {
            public int DrawCount;
            public float ReturnValue = 0.25f;

            public float Next01()
            {
                DrawCount++;
                return ReturnValue;
            }
        }

        private readonly struct SampleFacts
        {
            public readonly float Damage;
            public readonly bool IsCrit;

            public SampleFacts(float damage, bool isCrit)
            {
                Damage = damage;
                IsCrit = isCrit;
            }
        }

        private sealed class NumericManualTriggerData : TceTriggerData<NumericManualTrigger> { }
        private sealed class NumericManualTrigger : TceTrigger<NumericManualTriggerData>
        {
            public static NumericManualTrigger Last;
            public override void OnInstall() => Last = this;
            public void FireNumeric(ITceActor target, float value) => TriggerNumeric(target, value);
            public void FireView(in TceEventView view) => TriggerView(in view);
        }

        private sealed class OrderedSpyTriggerData : TceTriggerData<OrderedSpyTrigger>
        {
            public string Label;
        }

        private sealed class OrderedSpyTrigger : TceTrigger<OrderedSpyTriggerData>
        {
            public static readonly List<string> InstalledOrder = new();
            public override void OnInstall() => InstalledOrder.Add(Data.Label);
        }

        private sealed class RequiresOwnedConditionData : TceConditionData<RequiresOwnedCondition>
        {
            public bool LegacyAccept = true;
        }

        private sealed class RequiresOwnedCondition : TceCondition<RequiresOwnedConditionData>, ITceViewCondition
        {
            public static int ViewChecks;
            public static int LegacyChecks;
            public static object LastLegacySource;

            public TceCheckResult CheckView(in TceEventView view)
            {
                ViewChecks++;
                return TceCheckResult.RequiresOwnedContext;
            }

            public override bool Check(ITceActor target, object source)
            {
                LegacyChecks++;
                LastLegacySource = source;
                return Data.LegacyAccept;
            }
        }

        private sealed class TypedDamageConditionData : TceConditionData<TypedDamageCondition>
        {
            public float MinDamage;
            public bool RequireCrit;
        }

        private sealed class TypedDamageCondition : TceCondition<TypedDamageConditionData>, ITceViewCondition<SampleFacts>
        {
            public static int TypedChecks;
            public static int LegacyChecks;

            public TceCheckResult CheckView(in TceEventView<SampleFacts> view)
            {
                TypedChecks++;
                bool pass = view.Facts.Damage >= Data.MinDamage && (!Data.RequireCrit || view.Facts.IsCrit);
                return pass ? TceCheckResult.Pass : TceCheckResult.Reject;
            }

            public override bool Check(ITceActor target, object source)
            {
                LegacyChecks++;
                return source is SampleFacts f && f.Damage >= Data.MinDamage && (!Data.RequireCrit || f.IsCrit);
            }
        }

        private sealed class SyncCounterEffectData : TceEffectData<SyncCounterEffect> { }
        private sealed class SyncCounterEffect : TceEffect<SyncCounterEffectData>, ITceSyncEffect, ITceSyncEffect<SampleFacts>
        {
            public static int SyncExecutions;
            public static int TypedSyncExecutions;
            public static int LegacyExecutions;
            public static float LastTypedDamage;
            public static long LastScopeId;
            public static long LastEventId;

            public bool CanExecuteSync(in TceEventView view) => true;
            public bool CanExecuteSync(in TceEventView<SampleFacts> view) => true;

            public void ExecuteSync(in TceExecutionScope scope)
            {
                SyncExecutions++;
                LastScopeId = scope.Id;
                LastEventId = scope.Event.Id;
            }

            public void ExecuteSync(in TceExecutionScope<SampleFacts> scope)
            {
                TypedSyncExecutions++;
                LastTypedDamage = scope.Facts.Damage;
                LastScopeId = scope.Id;
                LastEventId = scope.Event.Id;
            }

            public override void Execute(ITceActor target, object source)
            {
                LegacyExecutions++;
            }
        }

        [SetUp]
        public void SetUp()
        {
            NumericManualTrigger.Last = null;
            OrderedSpyTrigger.InstalledOrder.Clear();
            RequiresOwnedCondition.ViewChecks = 0;
            RequiresOwnedCondition.LegacyChecks = 0;
            RequiresOwnedCondition.LastLegacySource = null;
            TypedDamageCondition.TypedChecks = 0;
            TypedDamageCondition.LegacyChecks = 0;
            SyncCounterEffect.SyncExecutions = 0;
            SyncCounterEffect.TypedSyncExecutions = 0;
            SyncCounterEffect.LegacyExecutions = 0;
            SyncCounterEffect.LastTypedDamage = 0f;
            SyncCounterEffect.LastScopeId = 0;
            SyncCounterEffect.LastEventId = 0;
        }

        [Test]
        public void ViewAndScope_Materialize_PreservesExactEventAndExecutionIdentities()
        {
            var lifetime = new FakeLifetime();
            var objRef = new TceObjectRef(lifetime);
            var installation = new TceInstallationContext(this, objRef, objRef, new FakeClock(), null, this);

            var rootView = TceEventView.Create(
                objRef, objRef, objRef, objRef,
                source: "root-payload",
                hasPosition: true, position: new Vector3(1, 2, 3),
                hasDirection: true, direction: Vector2.right);

            var rootCtx = rootView.Materialize();
            Assert.That(rootCtx.Id, Is.EqualTo(rootView.Id));
            Assert.That(rootCtx.RootId, Is.EqualTo(rootView.RootId));
            Assert.That(rootCtx.CauseId, Is.Zero);
            Assert.That(rootCtx.Position, Is.EqualTo(new Vector3(1, 2, 3)));
            Assert.That(rootCtx.Direction, Is.EqualTo(Vector2.right));
            Assert.That(rootCtx.Payload, Is.EqualTo("root-payload"));

            var childView = TceEventView.CreateChild(in rootView, null, "child-payload", objRef, objRef, objRef, objRef);
            var scope = TceExecutionScope.Create(installation, in childView, parentExecutionId: 4242);
            var execCtx = scope.Materialize();

            Assert.That(execCtx.Id, Is.EqualTo(scope.Id));
            Assert.That(execCtx.ParentExecutionId, Is.EqualTo(4242));
            Assert.That(execCtx.Event.Id, Is.EqualTo(childView.Id));
            Assert.That(execCtx.Event.RootId, Is.EqualTo(rootView.Id));
            Assert.That(execCtx.Event.CauseId, Is.EqualTo(rootView.Id));

            // Subsequent materialization from a view wrapping an ExistingContext returns the same immutable object.
            var wrapped = TceEventView.FromContext(rootCtx);
            Assert.That(wrapped.Materialize(), Is.SameAs(rootCtx));
        }

        [Test]
        public void LazyFallbackAtConditionIndexK_DoesNotReevaluateEarlierConditionsOrDoubleDrawRng()
        {
            var actor = new FakeActor();
            var rng = new CountingRandom { ReturnValue = 0.2f };
            var graph = new TceGraph();
            graph.AddTrigger(new NumericManualTriggerData());
            graph.AddCondition(new ChanceConditionData { Chance = 0.5f, LookupTarget = TceRandomLookupTarget.TriggerSource });
            graph.AddCondition(new RequiresOwnedConditionData { LegacyAccept = true });
            graph.AddEffect(new SyncCounterEffectData());

            var runtime = new TceRuntime();
            runtime.Install(null, actor, graph, new FakeClock());

            var view = TceEventView.Create(actor, rng);
            NumericManualTrigger.Last.FireView(in view);

            Assert.That(rng.DrawCount, Is.EqualTo(1), "ChanceCondition before index k must NOT be re-evaluated after lazy fallback.");
            Assert.That(RequiresOwnedCondition.ViewChecks, Is.EqualTo(1));
            Assert.That(RequiresOwnedCondition.LegacyChecks, Is.EqualTo(1));
            Assert.That(RequiresOwnedCondition.LastLegacySource, Is.SameAs(rng));
            Assert.That(SyncCounterEffect.SyncExecutions, Is.EqualTo(1));
        }

        [Test]
        public void DispatchPlan_CompilesCapabilitiesAndInstallPreservesStableTriggerOrder()
        {
            var actor = new FakeActor();
            var graph = new TceGraph();
            graph.AddTrigger(new OrderedSpyTriggerData { Order = 10, Label = "A10" });
            graph.AddTrigger(new OrderedSpyTriggerData { Order = 20, Label = "B20" });
            graph.AddTrigger(new OrderedSpyTriggerData { Order = 10, Label = "C10" });
            graph.AddTrigger(new OrderedSpyTriggerData { Order = 30, Label = "D30" });
            graph.AddCondition(new CooldownConditionData { Duration = 1f });
            graph.AddCondition(new NumericSourceConditionData { RequiredValue = 5f, Comparison = TceComparison.GreaterThanOrEqualTo });
            graph.AddEffect(new SyncCounterEffectData());

            var runtime = new TceRuntime();
            runtime.Install(null, actor, graph, new FakeClock());

            CollectionAssert.AreEqual(new[] { "D30", "B20", "A10", "C10" }, OrderedSpyTrigger.InstalledOrder);
            Assert.That(runtime.CurrentPlan, Is.Not.Null);
            Assert.That(runtime.CurrentPlan.SupportsFullSyncViewPath, Is.True);
            Assert.That(runtime.CurrentPlan.FirstLegacyConditionIndex, Is.EqualTo(-1));
            Assert.That(runtime.CurrentPlan.ConditionCount, Is.EqualTo(2));
            Assert.That(runtime.CurrentPlan.EffectCount, Is.EqualTo(1));
            Assert.That(runtime.CurrentPlan.AcceptedObserverCount, Is.EqualTo(1));
        }

        [Test]
        public void TypedViewDispatch_PassesStructFactsWithoutLegacyFallbackAndHonorsCooldown()
        {
            var actor = new FakeActor();
            var clock = new FakeClock { Now = 10f };
            var graph = new TceGraph();
            graph.AddCondition(new CooldownConditionData { Duration = 2f });
            graph.AddCondition(new TypedDamageConditionData { MinDamage = 50f, RequireCrit = true });
            graph.AddEffect(new SyncCounterEffectData());

            var runtime = new TceRuntime();
            runtime.Install(null, actor, graph, clock);

            // Rejected by typed condition (non-crit) -> cooldown NOT consumed
            var nonCrit = TceEventView<SampleFacts>.Create(actor, new SampleFacts(100f, false));
            runtime.DispatchView(in nonCrit);
            Assert.That(SyncCounterEffect.TypedSyncExecutions, Is.Zero);

            // Accepted -> consumes cooldown and runs typed sync effect
            var crit = TceEventView<SampleFacts>.Create(actor, new SampleFacts(120f, true));
            runtime.DispatchView(in crit);
            Assert.That(SyncCounterEffect.TypedSyncExecutions, Is.EqualTo(1));
            Assert.That(SyncCounterEffect.LastTypedDamage, Is.EqualTo(120f));
            Assert.That(TypedDamageCondition.LegacyChecks, Is.Zero);
            Assert.That(SyncCounterEffect.LegacyExecutions, Is.Zero);

            // Rejected by cooldown while clock < 12f
            clock.Now = 11f;
            var blocked = TceEventView<SampleFacts>.Create(actor, new SampleFacts(150f, true));
            runtime.DispatchView(in blocked);
            Assert.That(SyncCounterEffect.TypedSyncExecutions, Is.EqualTo(1));

            // Accepted again at clock == 12f
            clock.Now = 12f;
            var secondCrit = TceEventView<SampleFacts>.Create(actor, new SampleFacts(200f, true));
            runtime.DispatchView(in secondCrit);
            Assert.That(SyncCounterEffect.TypedSyncExecutions, Is.EqualTo(2));
            Assert.That(SyncCounterEffect.LastTypedDamage, Is.EqualTo(200f));
        }

        [Test]
        public void TriggerNumeric_WorksForBothViewNumericConditionAndLegacyExecutedSubscriber()
        {
            var actor = new FakeActor();
            var graph = new TceGraph();
            graph.AddTrigger(new NumericManualTriggerData());
            graph.AddCondition(new NumericSourceConditionData { RequiredValue = 10f, Comparison = TceComparison.GreaterThanOrEqualTo });
            graph.AddEffect(new SyncCounterEffectData());

            object legacyEventSource = null;
            var runtime = new TceRuntime();
            runtime.Executed += (_, src) => legacyEventSource = src;
            runtime.Install(null, actor, graph, new FakeClock());

            NumericManualTrigger.Last.FireNumeric(actor, 5f);
            Assert.That(SyncCounterEffect.SyncExecutions, Is.Zero);
            Assert.That(legacyEventSource, Is.Null);

            NumericManualTrigger.Last.FireNumeric(actor, 25f);
            Assert.That(SyncCounterEffect.SyncExecutions, Is.EqualTo(1));
            Assert.That(legacyEventSource, Is.InstanceOf<ITceNumericValueSource>());
            Assert.That(((ITceNumericValueSource)legacyEventSource).Value, Is.EqualTo(25f));
        }
    }
}
