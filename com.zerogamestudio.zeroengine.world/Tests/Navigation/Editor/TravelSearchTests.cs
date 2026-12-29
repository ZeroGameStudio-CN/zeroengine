using System;
using NUnit.Framework;

namespace ZeroEngine.World.Navigation.Tests
{
    public sealed class TravelSearchTests
    {
        private static readonly TravelProfile Foot = new TravelProfile(60, 180, 60);

        private static TravelStatus Finish(TravelSearch query, int slice = 1)
        {
            for (int i = 0; i < 100000; i++)
                if (query.Step(slice) != TravelStatus.Searching) return query.Status;
            Assert.Fail("Search did not terminate.");
            return TravelStatus.Idle;
        }

        private static TravelNetwork Town() => new TravelNetwork(5, new[]
        {
            new TravelLink(1, 0, 1, 3),
            new TravelLink(2, 1, 2, 7, 5, 3, 24, 10),
            new TravelLink(3, 1, 2, 11, width: 80, turn: 90),
            new TravelLink(4, 2, 3, 1, 2),
            new TravelLink(5, 1, 3, 1, requires: 4),
            new TravelLink(6, 1, 0, 3)
        });

        [TestCase(2, 15, 2)]
        [TestCase(5, 15, 2)]
        [TestCase(7, 11, 7)]
        public void AffordableLabelSurvivesEarlierArrival(int budget, long arrival, int paid)
        {
            var q = new TravelSearch(Town(), 12);
            q.Begin(0, 3, 0, 20, budget, Foot);
            Assert.AreEqual(TravelStatus.Found, Finish(q));
            Assert.AreEqual(arrival, q.Arrival);
            Assert.AreEqual(paid, q.Fare);
            Assert.AreEqual(3, q.LegCount);
            var legs = new TravelLeg[3];
            Assert.False(q.TryCopyTo(new TravelLeg[2]));
            Assert.True(q.TryCopyTo(legs));
            Assert.AreEqual(paid == 2 ? 3 : 2, legs[1].Link.Id);
            Assert.AreEqual(arrival, legs[2].Arrival);
        }

        [Test]
        public void LoadDoesNotFitTurnAndMustWaitForNextFerry()
        {
            var q = new TravelSearch(Town(), 12);
            var burden = TravelProfile.Rectangular(60, 180, 100);
            q.Begin(0, 3, 1, 21, 7, burden);
            Assert.AreEqual(TravelStatus.Found, Finish(q, 5));
            Assert.AreEqual(21, q.Arrival);
            Assert.True(q.Rejections.HasFlag(TravelRejection.TooSmall));
            var legs = new TravelLeg[3];
            Assert.True(q.TryCopyTo(legs));
            Assert.AreEqual(13, legs[1].Depart);
            q.Begin(0, 3, 1, 20, 7, burden);
            Assert.AreEqual(TravelStatus.NoRoute, Finish(q));
            Assert.True(q.Rejections.HasFlag(TravelRejection.Deadline));
            q.Begin(0, 3, 21, 99, 7, burden);
            Assert.AreEqual(TravelStatus.NoRoute, Finish(q));
            Assert.True(q.Rejections.HasFlag(TravelRejection.LastService));
        }

        [Test]
        public void NoSubstitutionForClosedBridgeAndNoAccess()
        {
            var graph = Town();
            graph.SetOpen(3, false);
            graph.SetOpen(2, false);
            var q = new TravelSearch(graph, 12);
            q.Begin(0, 3, 0, 100, 100, Foot);
            Assert.AreEqual(TravelStatus.NoRoute, Finish(q));
            Assert.True(q.Rejections.HasFlag(TravelRejection.Closed));
            Assert.True(q.Rejections.HasFlag(TravelRejection.Access));
            q.Begin(0, 3, 0, 4, 0, new TravelProfile(60, 180, 60, 4));
            Assert.AreEqual(TravelStatus.Found, Finish(q));
            Assert.AreEqual(4, q.Arrival);
        }

        [Test]
        public void LeasesAreScopedAndOldRevisionNeverRevives()
        {
            var graph = Town();
            var q = new TravelSearch(graph, 12);
            var legs = new TravelLeg[3];
            q.Begin(0, 3, 0, 99, 2, Foot);
            Assert.AreEqual(TravelStatus.Found, Finish(q));
            Assert.True(q.TryCopyTo(legs));
            Assert.False(Town().StillValid(legs[0]));
            graph.SetOpen(2, false);
            Assert.True(graph.StillValid(legs[1]));
            graph.SetOpen(3, false);
            graph.SetOpen(3, true);
            Assert.False(graph.StillValid(legs[1]));
            Assert.False(q.TryCopyTo(legs));
            q.Begin(0, 3, 0, 99, 2, Foot);
            Assert.AreEqual(TravelStatus.Searching, q.Step(1));
            graph.SetOpen(3, false);
            Assert.AreEqual(TravelStatus.Modified, Finish(q));
        }

        [Test]
        public void ExplicitCapacityAndInvalidTimesNeverProducePartialSuccess()
        {
            var q = new TravelSearch(Town(), 2);
            q.Begin(0, 3, 0, 30, 7, Foot);
            Assert.AreEqual(TravelStatus.CapacityExceeded, Finish(q));
            Assert.False(q.TryCopyTo(new TravelLeg[10]));
            Assert.Throws<InvalidOperationException>(() => { var arrival = q.Arrival; });
            Assert.Throws<ArgumentException>(() => q.Begin(0, 1, 10, 4, 3, Foot));
            Assert.Throws<ArgumentException>(() => q.Begin(0, 1, 0, 4, 3, default));
            q.Begin(0, 3, long.MaxValue - 1, long.MaxValue, int.MaxValue, Foot);
            Assert.AreEqual(TravelStatus.NoRoute, Finish(q));
            q.Begin(0, 0, 2, 2, 0, Foot);
            Assert.AreEqual(TravelStatus.Found, Finish(q));
            Assert.AreEqual(0, q.LegCount);
        }

        [Test]
        public void StableTieBreakAndHalfOpenWindows()
        {
            var link = new TravelLink(8, 0, 1, 4, first: 3, close: 13, interval: 5);
            Assert.True(link.TryDepart(8, out long when));
            Assert.AreEqual(8, when);
            Assert.False(link.TryDepart(9, out _));
            Assert.False(link.TryDepart(13, out _));
            var twin = new TravelLink(4, 0, 1, 4, first: 3);
            foreach (var edges in new[] {new[] {link, twin}, new[] {twin, link}})
            {
                var q = new TravelSearch(new TravelNetwork(2, edges), 4);
                q.Begin(0, 1, 0, 7, 0, Foot);
                Assert.AreEqual(TravelStatus.Found, Finish(q));
                var legs = new TravelLeg[1];
                Assert.True(q.TryCopyTo(legs));
                Assert.AreEqual(4, legs[0].Link.Id);
            }
            Assert.Throws<ArgumentException>(() => new TravelNetwork(2, new[] {link,link}));
        }
    }
}
