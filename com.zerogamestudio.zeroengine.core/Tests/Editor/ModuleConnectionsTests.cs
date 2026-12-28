using System;
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Core;

namespace ZeroEngine.Tests.Core
{
    public sealed class ModuleConnectionsTests
    {
        private sealed class Left { public int Connected; }
        private sealed class Right { }
        private sealed class Third { }
        private sealed class Lease : IDisposable
        {
            private readonly Action _end;
            public Lease(Action end) => _end = end;
            public void Dispose() => _end();
        }

        private static IDisposable Link(Left from, Right to)
        {
            from.Connected++;
            return new Lease(() => from.Connected--);
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void EitherOrderLateRegistrationAndReattach(bool reverse, bool late)
        {
            var left = new Left();
            var right = new Right();
            using var scope = new ModuleConnections(false);
            if (!late) scope.Bind<Left, Right>("pair", Link);
            IDisposable first = reverse ? scope.Offer(right) : scope.Offer(left);
            Assert.AreEqual(0, left.Connected);
            IDisposable second = reverse ? scope.Offer(left) : scope.Offer(right);
            if (late) scope.Bind<Left, Right>("pair", Link);
            scope.Bind<Left, Right>("pair", Link);
            Assert.AreEqual(1, left.Connected);
            Assert.IsTrue(scope.IsConnected("pair"));
            Assert.Throws<InvalidOperationException>(() => scope.Offer(new Right()));
            Assert.AreEqual(1, scope.ActiveCount);
            first.Dispose();
            Assert.AreEqual(0, left.Connected);
            Assert.AreEqual(1, scope.ProviderCount);
            IDisposable next = reverse ? scope.Offer(right) : scope.Offer(left);
            first.Dispose();
            Assert.AreEqual(1, left.Connected);
            scope.Dispose();
            Assert.AreEqual(0, left.Connected);
            Assert.AreEqual(0, scope.ActiveCount);
            Assert.AreEqual(0, scope.ProviderCount);
            second.Dispose();
            next.Dispose();
            Assert.Throws<ObjectDisposedException>(() => scope.Offer(left));
        }

        [Test]
        public void FailedSecondLinkRollsBackOnlyThisOffer()
        {
            using var scope = new ModuleConnections(false);
            var left = new Left();
            bool reject = true;
            scope.Bind<Left, Right>("old", Link);
            scope.Bind<Left, Third>("new", (l, _) => Link(l, new Right()));
            scope.Bind<Right, Third>("last", (_, __) => reject ? null : new Lease(() => { }));
            scope.Offer(left);
            scope.Offer(new Right());
            Assert.Throws<InvalidOperationException>(() => scope.Offer(new Third()));
            Assert.AreEqual(1, left.Connected);
            Assert.IsTrue(scope.IsConnected("old"));
            Assert.AreEqual(2, scope.ProviderCount);
            reject = false;
            scope.Offer(new Third());
            Assert.AreEqual(3, scope.ActiveCount);
            scope.Dispose();
            Assert.AreEqual(0, left.Connected);
        }

        [Test]
        public void FailedBindDoesNotRemainRegistered()
        {
            using var scope = new ModuleConnections(false);
            var left = new Left();
            scope.Offer(left);
            scope.Offer(new Right());
            Assert.Throws<InvalidOperationException>(() =>
                scope.Bind<Left, Right>("late", (_, __) => scope.Offer(new Third())));
            scope.Bind<Left, Right>("late", Link);
            Assert.AreEqual(2, scope.ProviderCount);
            Assert.AreEqual(1, left.Connected);
        }

        [Test]
        public void ReleaseDrainsInReverseEvenWhenOneSubscriberThrows()
        {
            var scope = new ModuleConnections(false);
            var order = new List<int>();
            scope.Bind<Left, Right>("a", (_, __) => new Lease(() => order.Add(1)));
            scope.Bind<Left, Third>("b", (_, __) => new Lease(() =>
            {
                order.Add(2);
                throw new InvalidOperationException();
            }));
            scope.Offer(new Left());
            scope.Offer(new Right());
            scope.Offer(new Third());
            Assert.Throws<AggregateException>(() => scope.Dispose());
            CollectionAssert.AreEqual(new[] { 2, 1 }, order);
            Assert.AreEqual(0, scope.ProviderCount);
            scope.Dispose();
        }

        [Test]
        public void AutomaticDeclarationsCannotCaptureASession()
        {
            var captured = new Left();
            Assert.Throws<ArgumentException>(() =>
                ModuleConnections.Declare<Left, Right>("captured", (_, v) => Link(captured, v)));
        }

        [Test]
        public void DuplicateProviderAndConflictingRuleAreRejected()
        {
            using var scope = new ModuleConnections(false);
            scope.Bind<Left, Right>("pair", Link);
            Assert.Throws<InvalidOperationException>(() => scope.Bind<Left, Third>("pair", (_, __) => null));
            Assert.Throws<ArgumentException>(() => scope.Bind<Left, Left>("self", (_, __) => null));
            Assert.Throws<ArgumentNullException>(() => scope.Offer<Left>(null));
        }
    }
}
