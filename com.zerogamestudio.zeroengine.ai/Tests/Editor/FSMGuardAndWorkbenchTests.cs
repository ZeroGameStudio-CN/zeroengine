using NUnit.Framework;
using UnityEngine.UIElements;
using ZeroEngine.AI.Editor;
using ZeroEngine.FSM;

namespace ZeroEngine.AI.Tests
{
    [TestFixture]
    public sealed class FSMGuardAndWorkbenchTests
    {
        private sealed class FakeDetailPlugin : IStateDetailDrawerPlugin
        {
            public int PluginOrder { get; set; }
            public bool Match { get; set; } = true;
            public bool CanDraw(object target, FSMWorkbenchMode mode) => Match;
            public VisualElement CreateDetailElement(object target, FSMWorkbenchContext context) => new Label("PluginDetail");
        }

        [Test]
        public void StateTransitionGuardProfile_EnforcesPermissiveStrictMinDurationAndForcedBypass()
        {
            var profile = new StateTransitionGuardProfile<string>(strictMode: false, forcedStatePredicate: s => s == "Death");
            profile.SetNode(new StateGuardNode<string>("Idle", "Idle", enabled: true, minDuration: 0.2f));
            profile.SetNode(new StateGuardNode<string>("Attack", "Attack", enabled: true, minDuration: 0f));
            profile.SetNode(new StateGuardNode<string>("Locked", "Locked", enabled: false));
            profile.AddRule(new StateTransitionGuardRule<string>("Attack", "Idle", StateTransitionRuleKind.Cancel, enabled: true, minElapsedSeconds: 0.3f));
            profile.AddRule(new StateTransitionGuardRule<string>("Idle", "Jump", StateTransitionRuleKind.Normal, enabled: false));

            // Source minimum dwell enforced
            Assert.That(profile.EvaluateTransition("Idle", "Attack", 0.1f, out _), Is.False);
            Assert.That(profile.EvaluateTransition("Idle", "Attack", 0.25f, out _), Is.True);

            // Disabled target blocked
            Assert.That(profile.EvaluateTransition("Attack", "Locked", 1f, out _), Is.False);

            // Disabled edge blocked even in permissive mode
            Assert.That(profile.EvaluateTransition("Idle", "Jump", 1f, out _), Is.False);

            // Cancel window min elapsed
            Assert.That(profile.EvaluateTransition("Attack", "Idle", 0.1f, out _), Is.False);
            Assert.That(profile.EvaluateTransition("Attack", "Idle", 0.35f, out _), Is.True);

            // Interrupt rule bypasses source minimum dwell
            profile.AddRule(new StateTransitionGuardRule<string>("Idle", "Dodge", StateTransitionRuleKind.Interrupt, enabled: true, minElapsedSeconds: 0.05f));
            Assert.That(profile.EvaluateTransition("Idle", "Dodge", 0.06f, out _, out var matchedKind, out float req), Is.True);
            Assert.That(matchedKind, Is.EqualTo(StateTransitionRuleKind.Interrupt));
            Assert.That(req, Is.EqualTo(0.05f).Within(0.0001f));

            // Strict mode blocks unlisted transitions except forced states
            profile.StrictTransitionMode = true;
            Assert.That(profile.EvaluateTransition("Idle", "Attack", 1f, out _), Is.False);
            Assert.That(profile.EvaluateTransition("Idle", "Death", 0f, out _), Is.True);
        }

        private enum SampleStateEnum { Idle = 0, Attack = 1, Death = 2 }

        [Test]
        public void StateTransitionGuardProfile_SupportsEnumKeysDirectly()
        {
            var enumProfile = new StateTransitionGuardProfile<SampleStateEnum>(strictMode: true, s => s == SampleStateEnum.Death);
            enumProfile.AddRule(new StateTransitionGuardRule<SampleStateEnum>(SampleStateEnum.Idle, SampleStateEnum.Attack));
            Assert.That(enumProfile.EvaluateTransition(SampleStateEnum.Idle, SampleStateEnum.Attack, 0f, out _), Is.True);
            Assert.That(enumProfile.EvaluateTransition(SampleStateEnum.Attack, SampleStateEnum.Idle, 0f, out _), Is.False);
            Assert.That(enumProfile.EvaluateTransition(SampleStateEnum.Attack, SampleStateEnum.Death, 0f, out _), Is.True);
        }

        [Test]
        public void WorkbenchModel_MergesBidirectionalEdgesValidatesUnreachableSimulatesAndFingerprints()
        {
            var model = new FSMWorkbenchModel { Mode = FSMWorkbenchMode.GuardProfile, StrictTransitionMode = true };
            model.Nodes.Add(new WorkbenchNodeModel { Id = "Idle", DisplayName = "Idle", IsInitial = true });
            model.Nodes.Add(new WorkbenchNodeModel { Id = "Move", DisplayName = "Move", MinDuration = 0.2f });
            model.Nodes.Add(new WorkbenchNodeModel { Id = "Orphan", DisplayName = "Orphan" });
            model.Edges.Add(new WorkbenchEdgeModel { FromId = "Idle", ToId = "Move" });
            model.Edges.Add(new WorkbenchEdgeModel { FromId = "Move", ToId = "Idle" });

            var merged = model.BuildMergedEdges();
            Assert.That(merged, Has.Count.EqualTo(1));
            Assert.That(merged[0].IsBidirectional, Is.True);
            Assert.That(merged[0].ActiveRuleCount, Is.EqualTo(2));

            var diagnostics = model.Validate();
            Assert.That(diagnostics, Has.Count.EqualTo(1));
            Assert.That(diagnostics[0].NodeId, Is.EqualTo("Orphan"));

            model.ResetSimulation();
            Assert.That(model.TrySimulateTransition("Move", out _), Is.True);
            Assert.That(model.TrySimulateTransition("Idle", out _), Is.False); // MinDuration 0.2s not met
            model.AdvanceSimulationTime(0.25f);
            Assert.That(model.TrySimulateTransition("Idle", out _), Is.True);

            int fp1 = model.ComputeFingerprint();
            int fp2 = model.ComputeFingerprint();
            Assert.That(fp1, Is.EqualTo(fp2));
            model.StrictTransitionMode = false;
            Assert.That(model.ComputeFingerprint(), Is.Not.EqualTo(fp1));
        }

        [Test]
        public void WorkbenchPluginRegistry_ResolvesByPriorityAndCleansUp()
        {
            var low = new FakeDetailPlugin { PluginOrder = 100 };
            var high = new FakeDetailPlugin { PluginOrder = 10 };
            FSMWorkbenchPluginRegistry.RegisterDetailDrawer(low);
            FSMWorkbenchPluginRegistry.RegisterDetailDrawer(high);
            try
            {
                var resolved = FSMWorkbenchPluginRegistry.ResolveDetailDrawer(new object(), FSMWorkbenchMode.DataDriven);
                Assert.That(resolved, Is.SameAs(high));
            }
            finally
            {
                FSMWorkbenchPluginRegistry.UnregisterDetailDrawer(low);
                FSMWorkbenchPluginRegistry.UnregisterDetailDrawer(high);
            }
        }
    }
}
