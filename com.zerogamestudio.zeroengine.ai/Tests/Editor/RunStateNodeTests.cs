using System;
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.BehaviorTree;
using ZeroEngine.BehaviorTree.Integration;
using ZeroEngine.FSM;

namespace ZeroEngine.AI.Tests
{
    public sealed class RunStateNodeTests
    {
        private static readonly StateRequestHandle Handle = new(7, 2, 10);
        private static readonly BTContext Context = new(null, null, null);

        [Test]
        public void WaitsForTheExactEntryAndIgnoresReceiptsFromAnOlderExecution()
        {
            var endpoint = new Endpoint();
            var node = new RunStateNode<string>("attack", endpoint);
            Assert.That(node.Execute(Context), Is.EqualTo(NodeState.Running));
            Assert.That(endpoint.SubmittedTarget, Is.EqualTo("attack"));
            endpoint.Next = new StateRequestObservation(Handle, StateRequestStatus.Entered, 92);
            Assert.That(node.Execute(Context), Is.EqualTo(NodeState.Running));
            endpoint.Next = new StateRequestObservation(new StateRequestHandle(6, 2, 10), StateRequestStatus.Succeeded, 92);
            Assert.That(node.Execute(Context), Is.EqualTo(NodeState.Running));
            endpoint.Next = new StateRequestObservation(Handle, StateRequestStatus.Succeeded, 91);
            Assert.That(node.Execute(Context), Is.EqualTo(NodeState.Running));
            endpoint.Next = new StateRequestObservation(Handle, StateRequestStatus.Cancelled, 0);
            Assert.That(node.Execute(Context), Is.EqualTo(NodeState.Running));
            endpoint.Next = new StateRequestObservation(Handle, StateRequestStatus.Failed, 0);
            Assert.That(node.Execute(Context), Is.EqualTo(NodeState.Running));
            endpoint.Next = new StateRequestObservation(Handle, StateRequestStatus.Waiting, 0);
            Assert.That(node.Execute(Context), Is.EqualTo(NodeState.Running));
            Assert.That(node.LastObservation.Status, Is.EqualTo(StateRequestStatus.Entered));
            endpoint.Next = new StateRequestObservation(Handle, StateRequestStatus.Succeeded, 92);
            Assert.That(node.Execute(Context), Is.EqualTo(NodeState.Success));
            node.Abort();
            Assert.That(endpoint.Cancelled, Is.Empty);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void HostCancellationStopsTheCurrentSelectorTickWithoutAdvancingItsFallback(bool observedEntry)
        {
            var endpoint = new Endpoint();
            var leaf = new RunStateNode<string>("attack", endpoint);
            var selector = new Selector();
            int fallbackSteps = 0;
            selector.AddChildren(leaf, new ProbeLeaf(() => fallbackSteps++));
            var tree = new ZeroEngine.BehaviorTree.BehaviorTree(this).SetRoot(selector);
            tree.Start();
            tree.Tick(0.1f);
            if (observedEntry)
            {
                endpoint.Next = new StateRequestObservation(Handle, StateRequestStatus.Entered, 92);
                tree.Tick(0.1f);
            }

            endpoint.Next = new StateRequestObservation(Handle, StateRequestStatus.Cancelled, observedEntry ? 92 : 0,
                "control changed");
            tree.Tick(0.1f);

            Assert.That(tree.LastTickCancelled, Is.True);
            Assert.That(tree.CurrentState, Is.EqualTo(NodeState.Running));
            Assert.That(leaf.LastObservation.Status, Is.EqualTo(StateRequestStatus.Cancelled));
            Assert.That(fallbackSteps, Is.Zero);
            Assert.That(endpoint.Cancelled, Is.Empty);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ACancelledParallelChildLeavesItsIndependentSiblingRunning(bool deferred)
        {
            var endpoint = new Endpoint();
            var leaf = new RunStateNode<string>("attack", endpoint);
            int siblingSteps = 0;
            var parallel = deferred ? Parallel.CreateDeferred() : new Parallel();
            parallel.AddChildren(leaf, new ProbeLeaf(() => siblingSteps++));
            var tree = new ZeroEngine.BehaviorTree.BehaviorTree(this).SetRoot(parallel);
            tree.Start();
            tree.Tick(0.1f);

            endpoint.Next = new StateRequestObservation(Handle, StateRequestStatus.Cancelled, 0);
            tree.Tick(0.1f);

            Assert.That(leaf.LastObservation.Status, Is.EqualTo(StateRequestStatus.Cancelled));
            Assert.That(tree.LastTickCancelled, Is.False);
            Assert.That(siblingSteps, Is.EqualTo(2));
            Assert.That(endpoint.Cancelled, Is.Empty);
        }

        [Test]
        public void RejectionPreservesTheAuthoritativeReason()
        {
            var endpoint = new Endpoint { Submission = new StateRequestObservation(Handle, StateRequestStatus.Rejected, 0, "cooldown") };
            var node = new RunStateNode<string>("attack", endpoint);
            Assert.That(node.Execute(Context), Is.EqualTo(NodeState.Failure));
            Assert.That(node.LastObservation.Reason, Is.EqualTo("cooldown"));
            Assert.That(endpoint.Observed, Is.Zero);
            Assert.That(endpoint.Cancelled, Is.Empty);
        }

        [Test]
        public void AbortingOrResettingReleasesOnlyTheOwnedPendingRequestOnce()
        {
            var endpoint = new Endpoint();
            var node = new RunStateNode<string>("move", endpoint);
            Assert.That(node.Execute(Context), Is.EqualTo(NodeState.Running));
            node.Reset();
            node.Abort();
            node.Reset();
            Assert.That(endpoint.Cancelled, Has.Count.EqualTo(1));
            Assert.That(endpoint.Cancelled[0].request, Is.EqualTo(Handle));
            Assert.That(endpoint.Cancelled[0].source, Is.SameAs(node));
            Assert.That(endpoint.SubmittedSource, Is.SameAs(node));
        }

        [Test]
        public void ATerminalSuccessStillRequiresAConfirmedExecutionId()
        {
            var endpoint = new Endpoint { Submission = new StateRequestObservation(Handle, StateRequestStatus.Succeeded, 0) };
            var node = new RunStateNode<string>("attack", endpoint);
            Assert.That(node.Execute(Context), Is.EqualTo(NodeState.Failure));
        }

        private sealed class ProbeLeaf : BTLeaf
        {
            private readonly Action _step;
            internal ProbeLeaf(Action step) => _step = step;
            protected override NodeState OnExecute(BTContext context)
            {
                _step();
                return NodeState.Running;
            }
        }

        private sealed class Endpoint : IStateRequestEndpoint<string>
        {
            public StateRequestObservation Submission = new(Handle, StateRequestStatus.Waiting, 0);
            public StateRequestObservation Next;
            public string SubmittedTarget;
            public object SubmittedSource;
            public int Observed;
            public readonly List<(StateRequestHandle request, object source)> Cancelled = new();

            public StateRequestObservation Submit(string target, object source)
            {
                SubmittedTarget = target;
                SubmittedSource = source;
                return Submission;
            }

            public StateRequestObservation Observe(StateRequestHandle request) { Observed++; return Next; }
            public void Cancel(StateRequestHandle request, object source) => Cancelled.Add((request, source));
        }
    }
}
