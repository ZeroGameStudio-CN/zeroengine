using System;
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.BehaviorTree;

namespace ZeroEngine.AI.Tests
{
    public sealed class LegacyDecisionNodeTests
    {
        [Test]
        public void UsesChildTreesAndSubmitsOnlyTheSelectedRule()
        {
            var trace = new List<string>();
            var rejected = new Sequence();
            rejected.AddChildren(new ActionNode(_ => { trace.Add("phase:attack"); return NodeState.Failure; }),
                new ActionNode(_ => { trace.Add("invalid:attack"); return NodeState.Success; }));
            var eligible = new Sequence();
            eligible.AddChildren(new ActionNode(_ => { trace.Add("phase:ability"); return NodeState.Success; }),
                new ActionNode(_ => { trace.Add("condition:ability"); return NodeState.Success; }));
            var root = new LegacyDecisionNode<string>(
                new[] { new LegacyDecisionBranch<string>("attack", 0, rejected), new LegacyDecisionBranch<string>("ability", 0, eligible) },
                (_, __) => throw new InvalidOperationException("No weight is read for a sole eligible rule."),
                (_, __, ___) => throw new InvalidOperationException("No random draw for a sole eligible rule."),
                (_, __) => false, (_, rule) => trace.Add("request:" + rule));
            Assert.That(root.Execute(new BTContext(null, null, null)), Is.EqualTo(NodeState.Success));
            Assert.That(root.SelectedOrdinal, Is.EqualTo(1));
            CollectionAssert.AreEqual(new[] { "phase:attack", "phase:ability", "condition:ability", "request:ability" }, trace);
        }

        [Test]
        public void ARunningEligibilityChildIsAbortedBeforeAnyRequest()
        {
            var child = new RunningChild();
            int requests = 0;
            var root = new LegacyDecisionNode<string>(new[] { new LegacyDecisionBranch<string>("attack", 0, child) },
                (_, __) => 1, (_, __, ___) => 0, (_, __) => false, (_, __) => requests++);
            Assert.Throws<InvalidOperationException>(() => root.Execute(new BTContext(null, null, null)));
            Assert.That(requests, Is.Zero);
            Assert.That(child.Aborts, Is.EqualTo(1));
            Assert.That(root.SelectedOrdinal, Is.EqualTo(-1));
        }

        private sealed class RunningChild : BTNode
        {
            public int Aborts { get; private set; }
            protected override NodeState OnExecute(BTContext context) => NodeState.Running;
            protected override void OnAbort() => Aborts++;
        }
    }
}
