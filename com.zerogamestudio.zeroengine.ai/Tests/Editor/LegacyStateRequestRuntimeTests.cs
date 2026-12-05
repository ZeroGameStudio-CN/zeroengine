using System;
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.FSM;

namespace ZeroEngine.AI.Tests
{
    public sealed class LegacyStateRequestRuntimeTests
    {
        private LegacyStateRequestRuntime<int, State> _requests;
        private Dictionary<int, State> _states;

        [SetUp]
        public void Initialize()
        {
            _requests = new LegacyStateRequestRuntime<int, State>(state => state.Id);
            _states = new Dictionary<int, State> { { 1, new State(1) }, { 2, new State(2) }, { 3, new State(3) } };
        }

        [Test]
        public void PrefersTheLatestEqualPriorityRequestAndClearsTheOtherRequests()
        {
            object latest = new();
            _requests.Enqueue(1, -2, new object());
            _requests.Enqueue(2, -2, latest);
            _requests.Enqueue(3, 5, new object());
            Assert.That(_requests.TryConsumePendingStateRequest(Find, out var chosen, out var missing), Is.True);
            Assert.That(chosen, Is.SameAs(_states[2]));
            Assert.That(missing, Is.Null);
            Assert.That(_requests.IsCurrentStateRequestFromSource(2, latest, chosen), Is.True);
            Assert.That(_requests.TryConsumePendingStateRequest(Find, out _, out _), Is.False);
        }

        [Test]
        public void DeferringTheBestRequestKeepsItAndDoesNotSelectTheLowerPriority()
        {
            _requests.Enqueue(1, -1);
            _requests.Enqueue(2, 0);
            Assert.That(_requests.TryConsumePendingStateRequest(Find, out var blocked, out _, state => state.Id != 1), Is.False);
            Assert.That(blocked, Is.Null);
            Assert.That(_requests.TryConsumePendingStateRequest(Find, out var accepted, out _), Is.True);
            Assert.That(accepted, Is.SameAs(_states[1]));
        }

        [Test]
        public void RepeatingSourceRetainsItsBudgetAcrossDeferralAndSuppressesTheNaturalSelfLoop()
        {
            var owner = new object();
            var active = _states[1];
            _requests.ConfigureRepeatedState(1, 3, owner);
            Assert.That(_requests.ResolveTransition(active, _states[2], Find, out _, _ => false), Is.Null);
            Assert.That(_requests.ResolveTransition(active, _states[2], Find, out _), Is.SameAs(active));
            Assert.That(_requests.ResolveTransition(active, _states[2], Find, out _), Is.SameAs(active));
            Assert.That(_requests.ResolveTransition(active, active, Find, out _), Is.Null);
            Assert.That(_requests.IsCurrentStateRequestFromSource(1, owner, active), Is.True);
            Assert.That(_requests.ResolveTransition(active, _states[2], Find, out _), Is.SameAs(_states[2]));
            Assert.That(_requests.IsCurrentStateRequestFromSource(1, owner, active), Is.False);
        }

        [Test]
        public void ASelectedMissingStateReportsTheIdAndConsumesTheLegacyQueue()
        {
            _requests.Enqueue(15, -100);
            _requests.Enqueue(2, -10);
            Assert.That(_requests.TryConsumePendingStateRequest(Find, out var resolved, out var missing), Is.False);
            Assert.That(resolved, Is.Null);
            Assert.That(missing, Is.EqualTo(15));
            Assert.That(_requests.TryConsumePendingStateRequest(Find, out _, out _), Is.False);
        }

        [Test]
        public void ReentrantEnqueueAndDrainRespectTheOriginalConsumeBoundary()
        {
            _requests.Enqueue(2, -1);
            Assert.That(_requests.TryConsumePendingStateRequest(Find, out var selected, out _, state =>
            {
                Assert.That(_requests.TryConsumePendingStateRequest(Find, out _, out _), Is.False);
                _requests.Enqueue(3, -100);
                return true;
            }), Is.True);
            Assert.That(selected, Is.SameAs(_states[2]));
            Assert.That(_requests.TryConsumePendingStateRequest(Find, out _, out _), Is.False);
        }

        private State Find(int id) => _states.GetValueOrDefault(id);

        private sealed class State
        {
            public State(int id) => Id = id;
            public int Id { get; }
        }
    }
}
