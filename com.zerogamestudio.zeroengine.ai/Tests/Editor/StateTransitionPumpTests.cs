using System;
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.FSM;

namespace ZeroEngine.AI.Tests
{
    public sealed class StateTransitionPumpTests
    {
        [Test]
        public void AssignsAnExecutionOnlyAfterEntryAndPreservesSameStateReentry()
        {
            var host = new Host();
            var pump = new StateTransitionPump<TestState>(host);
            var idle = new TestState("idle");

            host.Entering = (state, _) =>
            {
                Assert.That(pump.CurrentState, Is.SameAs(state));
                Assert.That(pump.IsEnteringCurrentState, Is.True);
                Assert.That(pump.CurrentExecutionId, Is.Zero);
            };

            var first = pump.ChangeState(idle);
            var second = pump.ChangeState(idle);

            Assert.That(first.Status, Is.EqualTo(StateTransitionStatus.Entered));
            Assert.That(first.EnteredExecutionId, Is.EqualTo(1));
            Assert.That(second.EnteredExecutionId, Is.EqualTo(2));
            Assert.That(second.CurrentExecutionId, Is.EqualTo(2));
            Assert.That(pump.IsEnteringCurrentState, Is.False);
            Assert.That(host.Events, Is.EqualTo(new[] { "enter idle", "settle idle", "exit idle", "reenter idle", "settle idle" }));
        }

        [Test]
        public void UsesTheLastDeferredTargetAcrossExitAndEnterAndSettlesOnlyTheFinalState()
        {
            var host = new Host();
            var pump = new StateTransitionPump<TestState>(host);
            var idle = new TestState("idle");
            var attack = new TestState("attack");
            var walk = new TestState("walk");
            var recover = new TestState("recover");
            pump.ChangeState(idle);
            host.Events.Clear();

            host.Exiting = state =>
            {
                if (state == idle)
                    Assert.That(pump.ChangeState(walk).Status, Is.EqualTo(StateTransitionStatus.Deferred));
            };
            host.Entering = (state, _) =>
            {
                if (state == attack)
                {
                    var deferred = pump.ChangeState(recover);
                    Assert.That(deferred.Status, Is.EqualTo(StateTransitionStatus.Deferred));
                    Assert.That(deferred.EnteredExecutionId, Is.Zero);
                }
            };

            var receipt = pump.ChangeState(attack);

            Assert.That(receipt.Status, Is.EqualTo(StateTransitionStatus.Entered));
            Assert.That(receipt.EnteredExecutionId, Is.EqualTo(2));
            Assert.That(receipt.CurrentExecutionId, Is.EqualTo(3));
            Assert.That(pump.CurrentState, Is.SameAs(recover));
            Assert.That(host.Events, Is.EqualTo(new[] { "exit idle", "enter attack", "exit attack", "enter recover", "settle recover" }));
        }

        [Test]
        public void FreezeAfterEntryDiscardsDeferredTargetsAndBlocksNewRequests()
        {
            var host = new Host();
            var pump = new StateTransitionPump<TestState>(host);
            var hit = new TestState("hit");
            var queued = new TestState("queued");
            host.Entering = (state, _) =>
            {
                Assert.That(pump.ChangeState(queued).Status, Is.EqualTo(StateTransitionStatus.Deferred));
                state.Frozen = true;
            };

            Assert.That(pump.ChangeState(hit).Status, Is.EqualTo(StateTransitionStatus.Entered));
            Assert.That(pump.ChangeState(queued).Status, Is.EqualTo(StateTransitionStatus.Blocked));
            Assert.That(pump.ChangeState(null).Status, Is.EqualTo(StateTransitionStatus.InvalidTarget));
            Assert.That(pump.CurrentState, Is.SameAs(hit));
            Assert.That(pump.CurrentExecutionId, Is.EqualTo(1));
            Assert.That(host.Events, Is.EqualTo(new[] { "enter hit", "settle hit" }));
        }

        [Test]
        public void BoundsReentrantTransitionsAndDropsTheRemainingRequest()
        {
            var host = new Host();
            var pump = new StateTransitionPump<TestState>(host);
            var loop = new TestState("loop");
            host.Entering = (state, _) => pump.ChangeState(state);

            var receipt = pump.ChangeState(loop);

            Assert.That(receipt.Status, Is.EqualTo(StateTransitionStatus.LimitReached));
            Assert.That(receipt.EnteredExecutionId, Is.EqualTo(1));
            Assert.That(receipt.CurrentExecutionId, Is.EqualTo(64));
            Assert.That(host.Events.FindAll(entry => entry == "settle loop").Count, Is.EqualTo(1));
            Assert.That(host.Events, Does.Contain("limit 64"));

            host.Entering = null;
            var next = pump.ChangeState(new TestState("next"));
            Assert.That(next.CurrentExecutionId, Is.EqualTo(65));
        }

        [Test]
        public void SettledRequestsEnterThroughTheSamePumpWithTheirOwnReceipt()
        {
            var host = new Host();
            var pump = new StateTransitionPump<TestState>(host, 2);
            var first = new TestState("first");
            var next = new TestState("next");
            var excess = new TestState("excess");
            var entries = new List<string>();
            host.Settled = state =>
            {
                if (state == first)
                    Assert.That(pump.ChangeState(next, RecordEntry).Status, Is.EqualTo(StateTransitionStatus.Deferred));
                else
                    Assert.That(pump.ChangeState(excess, RecordEntry).Status, Is.EqualTo(StateTransitionStatus.LimitReached));
            };

            var receipt = pump.ChangeState(first, RecordEntry);

            Assert.That(receipt.Status, Is.EqualTo(StateTransitionStatus.LimitReached));
            Assert.That(receipt.EnteredExecutionId, Is.EqualTo(1));
            Assert.That(receipt.CurrentExecutionId, Is.EqualTo(2));
            Assert.That(pump.CurrentState, Is.SameAs(next));
            Assert.That(entries, Is.EqualTo(new[] { "first 1", "next 2" }));
            Assert.That(host.Events, Is.EqualTo(new[] { "enter first", "settle first", "exit first", "enter next", "settle next", "limit 2" }));

            void RecordEntry(TestState state, long execution) => entries.Add($"{state.Name} {execution}");
        }

        [Test]
        public void ADeferredRequestReplacedByAnotherTargetHasNoEntryCallback()
        {
            var host = new Host();
            var pump = new StateTransitionPump<TestState>(host);
            var first = new TestState("first");
            var replaced = new TestState("replaced");
            var last = new TestState("last");
            long applied = 0;
            host.Entering = (state, _) =>
            {
                if (state != first) return;
                pump.ChangeState(replaced, (_, __) => Assert.Fail("A replaced request reported entry."));
                pump.ChangeState(last, (_, execution) => applied = execution);
            };

            var receipt = pump.ChangeState(first);

            Assert.That(receipt.EnteredExecutionId, Is.EqualTo(1));
            Assert.That(receipt.CurrentExecutionId, Is.EqualTo(2));
            Assert.That(applied, Is.EqualTo(2));
            Assert.That(pump.CurrentState, Is.SameAs(last));
        }

        [Test]
        public void FailedEntryLeavesNoSuccessfulExecutionOrDeferredRequest()
        {
            var host = new Host();
            var pump = new StateTransitionPump<TestState>(host);
            var failed = new TestState("failed");
            host.Entering = (_, _) =>
            {
                pump.ChangeState(new TestState("abandoned"));
                throw new InvalidOperationException("entry failed");
            };

            host.Cleaning = _ => Assert.That(pump.ChangeState(new TestState("during cleanup")).Status,
                Is.EqualTo(StateTransitionStatus.Blocked));
            Assert.Throws<InvalidOperationException>(() => pump.ChangeState(failed,
                (_, __) => Assert.Fail("A failed entry reported success.")));
            Assert.That(pump.IsEnteringCurrentState, Is.False);
            Assert.That(pump.CurrentExecutionId, Is.Zero);
            Assert.That(pump.CurrentState, Is.Null);
            Assert.That(host.Events, Is.EqualTo(new[] { "enter failed", "cleanup failed" }));

            host.Entering = null;
            var next = pump.ChangeState(new TestState("next"));
            Assert.That(next.EnteredExecutionId, Is.EqualTo(2));
            Assert.That(host.Events, Is.EqualTo(new[] { "enter failed", "cleanup failed", "enter next", "settle next" }));
        }

        [TestCase(NestedTransitionMode.DeferLatest, false)]
        [TestCase(NestedTransitionMode.DeferLatest, true)]
        [TestCase(NestedTransitionMode.Immediate, false)]
        [TestCase(NestedTransitionMode.Immediate, true)]
        public void FailedCleanupScopeAllowsSubsequentEntries(NestedTransitionMode mode, bool cleanupThrows)
        {
            var host = new Host();
            var pump = new StateTransitionPump<TestState>(host, mode);
            var idle = new TestState("idle");
            var failed = new TestState("failed");
            var next = new TestState("next");
            var entryError = new InvalidOperationException("entry");
            var cleanupError = new InvalidOperationException("cleanup");
            pump.ChangeState(idle);
            host.Entering = (state, _) => { if (state == failed) throw entryError; };
            host.Cleaning = state =>
            {
                Assert.That(state, Is.SameAs(failed));
                Assert.That(pump.ChangeState(next).Status, Is.EqualTo(StateTransitionStatus.Blocked));
                if (cleanupThrows) throw cleanupError;
            };

            if (cleanupThrows)
            {
                var exception = Assert.Throws<AggregateException>(() => pump.ChangeState(failed));
                CollectionAssert.AreEqual(new[] { entryError, cleanupError }, exception.InnerExceptions);
            }
            else
                Assert.That(Assert.Throws<InvalidOperationException>(() => pump.ChangeState(failed)), Is.SameAs(entryError));

            Assert.That(pump.CurrentState, Is.Null);
            Assert.That(pump.IsEnteringCurrentState, Is.False);
            Assert.That(pump.ChangeState(idle).EnteredExecutionId, Is.EqualTo(3));
            Assert.That(pump.ChangeState(next).EnteredExecutionId, Is.EqualTo(4));
            Assert.That(pump.CurrentState, Is.SameAs(next));
        }

        [Test]
        public void ImmediateRecoveryInsideAnOuterEntryKeepsTheNestedSuccessor()
        {
            var host = new Host();
            var pump = new StateTransitionPump<TestState>(host, NestedTransitionMode.Immediate);
            var outer = new TestState("outer");
            var failed = new TestState("failed");
            var successor = new TestState("successor");
            host.Entering = (state, _) =>
            {
                if (state == failed) throw new InvalidOperationException("nested entry");
                if (state != outer) return;
                Assert.Throws<InvalidOperationException>(() => pump.ChangeState(failed));
                Assert.That(pump.ChangeState(successor).EnteredExecutionId, Is.EqualTo(3));
            };

            var result = pump.ChangeState(outer);
            Assert.That(result.CurrentExecutionId, Is.EqualTo(3));
            Assert.That(pump.CurrentState, Is.SameAs(successor));
        }

        [Test]
        public void ImmediateNestedRequestsPreserveCallOrderAndTheSurvivingExecution()
        {
            var host = new Host();
            var pump = new StateTransitionPump<TestState>(host, NestedTransitionMode.Immediate);
            var first = new TestState("first");
            var next = new TestState("next");
            host.Entering = (state, _) =>
            {
                if (state != first) return;
                var inner = pump.ChangeState(next);
                Assert.That(inner.EnteredExecutionId, Is.EqualTo(2));
                Assert.That(pump.CurrentState, Is.SameAs(next));
                Assert.That(pump.IsEnteringCurrentState, Is.False);
                Assert.That(pump.ChangeState(next).EnteredExecutionId, Is.EqualTo(3));
            };
            var outer = pump.ChangeState(first);
            Assert.That(outer.EnteredExecutionId, Is.EqualTo(1));
            Assert.That(outer.CurrentExecutionId, Is.EqualTo(3));
            CollectionAssert.AreEqual(new[] { "enter first", "exit first", "enter next", "settle next",
                "exit next", "reenter next", "settle next" }, host.Events);
        }

        [Test]
        public void ImmediateNestedExitCannotDuplicateOrRewindAnExecutionId()
        {
            var host = new Host();
            var pump = new StateTransitionPump<TestState>(host, NestedTransitionMode.Immediate);
            var first = new TestState("first");
            var middle = new TestState("middle");
            var last = new TestState("last");
            pump.ChangeState(first);
            host.Events.Clear();
            host.Exiting = _ =>
            {
                host.Exiting = null;
                Assert.That(pump.ChangeState(middle).EnteredExecutionId, Is.EqualTo(2));
                Assert.That(pump.CurrentState, Is.SameAs(middle));
            };
            var outer = pump.ChangeState(last);
            Assert.That(outer.Status, Is.EqualTo(StateTransitionStatus.Blocked));
            Assert.That(outer.EnteredExecutionId, Is.Zero);
            Assert.That(outer.CurrentExecutionId, Is.EqualTo(2));
            Assert.That(pump.CurrentState, Is.SameAs(middle));
            CollectionAssert.AreEqual(new[] { "exit first", "enter middle", "settle middle" }, host.Events);
        }

        private sealed class TestState
        {
            public TestState(string name) => Name = name;

            public string Name { get; }
            public bool Frozen { get; set; }
        }

        private sealed class Host : IStateTransitionHost<TestState>, IStateTransitionEntryFailureHost<TestState>
        {
            public readonly List<string> Events = new();
            public Action<TestState> Exiting;
            public Action<TestState, bool> Entering;
            public Action<TestState> Settled;
            public Action<TestState> Cleaning;

            public bool IsTransitionBlocked(TestState state) => state.Frozen;

            public void ExitState(TestState state)
            {
                Events.Add("exit " + state.Name);
                Exiting?.Invoke(state);
            }

            public void EnterState(TestState state, bool reentry)
            {
                Events.Add((reentry ? "reenter " : "enter ") + state.Name);
                Entering?.Invoke(state, reentry);
            }

            public void OnStateSettled(TestState state)
            {
                Events.Add("settle " + state.Name);
                Settled?.Invoke(state);
            }

            public void OnStateEntryFailed(TestState state)
            {
                Events.Add("cleanup " + state.Name);
                Cleaning?.Invoke(state);
            }
            public void OnTransitionLimitReached(int limit) => Events.Add("limit " + limit);
        }
    }
}
