using System;
using NUnit.Framework;
using ZeroEngine.FSM;

namespace ZeroEngine.AI.Tests
{
    public sealed class StateTransitionAdmissionTests
    {
        [Test]
        public void ARejectedStateLeavesTheCurrentExecutionAndSubscriptionIntact()
        {
            var host = new Host();
            var machine = new StateTransitionPump<string>(host, 8, state => state != "cost");
            var entered = machine.ChangeState("ready");
            var denied = machine.ChangeState("cost");
            Assert.That(entered.Status, Is.EqualTo(StateTransitionStatus.Entered));
            Assert.That(denied.Status, Is.EqualTo(StateTransitionStatus.Blocked));
            Assert.That(denied.CurrentExecutionId, Is.EqualTo(entered.CurrentExecutionId));
            Assert.That(host.Exits, Is.Zero);
            Assert.That(host.Settled, Is.EqualTo("ready"));
        }

        [Test]
        public void ADeferredRequestIsAuthorizedOnlyWhenItCouldReallyEnter()
        {
            var host = new Host();
            int charged = 0;
            var machine = new StateTransitionPump<string>(host, 8, state =>
            {
                ++charged;
                return state != "cost";
            });
            host.OnEnter = state =>
            {
                Assert.That(state, Is.EqualTo("first"));
                Assert.That(machine.ChangeState("cost").Status, Is.EqualTo(StateTransitionStatus.Deferred));
                Assert.That(charged, Is.EqualTo(1));
            };
            var receipt = machine.ChangeState("first");
            Assert.That(charged, Is.EqualTo(2));
            Assert.That(receipt.Status, Is.EqualTo(StateTransitionStatus.Entered));
            Assert.That(receipt.CurrentExecutionId, Is.EqualTo(receipt.EnteredExecutionId));
            Assert.That(host.Settled, Is.EqualTo("first"));
            Assert.That(host.Exits, Is.Zero);
        }

        private sealed class Host : IStateTransitionHost<string>
        {
            public Action<string> OnEnter;
            public string Settled;
            public int Exits;
            public bool IsTransitionBlocked(string current) => false;
            public void ExitState(string state) => ++Exits;
            public void EnterState(string state, bool reentry) => OnEnter?.Invoke(state);
            public void OnStateSettled(string state) => Settled = state;
            public void OnTransitionLimitReached(int limit) => Assert.Fail("The test did not form an entry cycle.");
        }
    }
}