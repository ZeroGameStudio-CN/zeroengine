using System;
using NUnit.Framework;
using City = ZeroEngine.AI.NPCSchedule.SettlementSimulation;
using Path = ZeroEngine.AI.NPCSchedule.SettlementSimulation.Path;
using Point = ZeroEngine.AI.NPCSchedule.SettlementSimulation.Point;
using Site = ZeroEngine.AI.NPCSchedule.SettlementSimulation.Site;

namespace ZeroEngine.AI.Tests {
    public sealed class SettlementSimulationTests {
        private static readonly Point Away = new Point(-200, 80);
        private static readonly Point Forward = new Point(1, 0);
        private static City Street(uint seed = 18) {
            return new City(new[] {
                new Site(new Point(0, 0), Forward, 1, .74f), new Site(new Point(3, 0), Forward, 0),
                new Site(new Point(6, 0), Forward, 2, .96f, 1), new Site(new Point(9, 0), Forward, 0),
                new Site(new Point(12, 0), Forward, 1, .74f), new Site(new Point(4, 3), Forward, 4)
            }, new[] { new Path(0, 1), new Path(1, 2), new Path(2, 3), new Path(3, 4) },
            seed, (x, y) => x >= -1 && x <= 13 && y >= -1.8f && y <= 3.5f);
        }
        private static void Advance(City town, int frames, int mask, float rain = 0f, bool social = false) {
            for (int j = 0; j < frames; j++) town.Tick(.05f, Away, mask, rain, social);
        }

        [Test]
        public void ScheduledVisitCannotStealASeatOrEraseAnEarlierPlan()
        {
            var town = Street();
            var a = town.Add(new Point(0, 0), Forward, 1.54f, .3f, 1, 18f);
            var b = town.Add(new Point(3, 0), Forward, 1.37f, .3f, 2, 18f);
            Assert.True(town.TryAssignVisit(a, 4, 1));
            Assert.True(town.TryAssignVisit(b, 2, 2));
            Assert.False(town.TryAssignVisit(a, 2, 3));
            Assert.False(town.TryAssignVisit(a, 5, 4));
            Assert.False(town.TryAssignVisit(a, 0, 2));
            Assert.AreEqual(a, town.Owner(4));
            Assert.AreEqual(b, town.Owner(2));
            Assert.True(town.TryAssignVisit(b, 0, 1));
            Assert.AreEqual(-1, town.Owner(2));
            Assert.AreEqual(3, town.Appointments);
        }

        [Test]
        public void OnlyTheSpeakerWaitsAndResumesWhenDismissed()
        {
            var town = Street();
            var actor = town.Add(new Point(0, 0), Forward, 1.4f, .3f, 1, 18f);
            var passer = town.Add(new Point(4, 0), Forward, 1.35f, .3f, 1, 18f);
            Assert.True(town.TryAssignVisit(actor, 2, 2));
            Assert.False(town.TryEngage(actor, Away, 2.6f));
            Assert.True(town.TryEngage(actor, new Point(1, 0), 2.6f));
            Assert.AreEqual(-1, town.Owner(2));
            Assert.False(town.TryAssignVisit(actor, 2, 2));
            Advance(town, 132, 3);
            Assert.True(town.IsEngaged(actor));
            Assert.AreEqual(0, town.Sample(actor).Distance);
            Assert.Greater(town.Sample(passer).Distance, 1f);
            town.Disengage(actor);
            town.Disengage(actor);
            Advance(town, 120, 3);
            Assert.Greater(town.Sample(actor).Distance, 1f);
        }

        [Test]
        public void VisitsRespectRangeAndShopkeeperIdentity()
        {
            var town = Street();
            var staff = town.Add(new Point(4, 0), Forward, 0, .3f, 1, 19f);
            var guest = town.Add(new Point(0, 0), Forward, 1, .3f, 1, 4f);
            Assert.False(town.TryAssignVisit(staff, 4, 1));
            Assert.False(town.TryAssignVisit(guest, 4, 1));
            Assert.True(town.TryEngage(staff, new Point(3, 0), 2f));
            Assert.False(town.TryEngage(staff, new Point(3, 0), 2f));
            town.Disengage(staff);
            town.Clear();
            Assert.AreEqual(0, town.Appointments);
            Assert.Throws<ArgumentOutOfRangeException>(() => town.TryAssignVisit(0, 6, 1));
        }

        [Test] public void InvalidLayoutAndTimeRejectedWithoutAdvancing() {
            var sites = new[] { new Site(new Point(0, 0), Forward, 1) };
            Assert.Throws<ArgumentOutOfRangeException>(() => new City(sites, new[] { new Path(0, 1) }, 2));
            Assert.Throws<ArgumentException>(() => new City(new Site[2], Array.Empty<Path>(), 3));
            Assert.Throws<ArgumentOutOfRangeException>(() => new Site(new Point(float.NaN, 0), Forward, 0));
            var town = Street();
            Assert.Throws<ArgumentOutOfRangeException>(() => town.Tick(float.NaN, Away, 1, 0, false));
            Assert.Throws<ArgumentOutOfRangeException>(() => town.Tick(1, Away, 1, -1, false));
            Assert.Throws<ArgumentOutOfRangeException>(() => town.Add(new Point(8, -3), Forward, 1, 1, 1, 5));
            Assert.AreEqual(0, town.Ticks);
        }

        [Test] public void DisconnectedSitesAndTransitNodesCannotBeReserved() {
            var t = Street();
            Assert.IsFalse(t.Connected(0, 5));
            int id = t.Add(new Point(0, 0), Forward, 1.8f, .35f, 4, 30);
            Advance(t, 63, 4);
            Assert.AreEqual(-1, t.Sample(id).Destination); Assert.AreEqual(0, t.Arrivals);
            Advance(t, 80, 2);
            Assert.AreEqual(id, t.Owner(2)); Assert.AreEqual(-1, t.Owner(1)); Assert.AreEqual(-1, t.Owner(5));
        }

        [Test] public void DestinationLeaseIsExclusiveAndReleasesWhenShopCloses() {
            var t = Street();
            int a = t.Add(default, Forward, 1, .39f, 2, 20);
            int b = t.Add(new Point(12, 0), Forward, 1, .39f, 2, 20);
            Advance(t, 37, 2);
            Assert.IsTrue(t.Owner(2) == a || t.Owner(2) == b); Assert.AreNotEqual(t.Sample(a).Destination, t.Sample(b).Destination);
            Advance(t, 18, 0);
            Assert.AreEqual(-1, t.Owner(2)); Assert.AreEqual(-1, t.Sample(a).Destination);
            Assert.AreEqual(-1, t.Sample(b).Destination);
        }

        [Test] public void ShelterIsUsedAndReleasedWithoutWarp() {
            var t = Street();
            int id = t.Add(default, Forward, 2f, .38f, 2, 13);
            Advance(t, 90, 3, 1);
            Assert.AreEqual(1, t.WeatherVisits); Assert.AreEqual(City.State.Visiting, t.Sample(id).Motion);
            Assert.AreEqual(6f, t.Sample(id).Position.X, .38f);
            Advance(t, 65, 3, 1);
            Assert.AreEqual(-1, t.Owner(2)); Assert.IsTrue(t.Sample(id).Distance > 6f);
        }

        [Test] public void FramePartitionsProduceTheSameSequence() {
            var a = Street(344);
            var b = Street(344);
            a.Add(default, Forward, 1.64f, .4f, 1, 14);
            b.Add(default, Forward, 1.64f, .4f, 1, 14);
            for (int j = 0; j < 420; j++) {
                a.Tick(.1f, Away, 3, .2f, true);
                b.Tick(.05f, Away, 3, .2f, true);
                b.Tick(.05f, Away, 3, .2f, true);
                Assert.AreEqual(a.Sample(0).Motion, b.Sample(0).Motion);
                Assert.AreEqual(a.Sample(0).Position.X, b.Sample(0).Position.X, .0001f);
                Assert.AreEqual(a.Sample(0).Destination, b.Sample(0).Destination);
            }
            Assert.Greater(a.Arrivals, 3);
        }

        [Test] public void PlayerGreetingFacesTheNearestResidentAndPauses() {
            var t = Street();
            int id = t.Add(new Point(3, 0), Forward, 1, .39f, 2, 20);
            t.Add(new Point(5, 0), Forward, 0, .39f, 2, 20);
            Assert.AreEqual(-1, t.Greet(Away, 1)); Assert.AreEqual(id, t.Greet(new Point(2, 0), 2));
            Advance(t, 15, 3);
            Assert.AreEqual(-1, t.Sample(id).Facing.X); Assert.AreEqual(City.State.Waiting, t.Sample(id).Motion);
            Assert.IsTrue(t.Sample(id).Attentive);
            Advance(t, 66, 3);
            Assert.Greater(t.Sample(id).Distance, 0); Assert.AreEqual(0, t.Sample(1).Distance);
        }

        [Test] public void CrossingTrafficGivesWayAndRemainsInsideFootprint() {
            var t = Street();
            t.Add(default, Forward, 2, .42f, 1, 16);
            float offset = 0;
            for (int i = 0; i < 250; i++) {
                t.Tick(.05f, new Point(4, 0), 1, 0, false);
                var p = t.Sample(0).Position;
                offset = Math.Max(offset, Math.Abs(p.Y));
                Assert.That(p.Y, Is.InRange(-1.8f, 3.5f));
            }
            Assert.Greater(offset, .54f); Assert.Greater(t.Detours, 0); Assert.Greater(t.Arrivals, 0);
        }

        [Test] public void PairedStopIsMutualAndInterruptedByRain() {
            bool found = false;
            for (uint seed = 1; seed <= 40 && !found; seed++) {
                var t = Street(seed);
                t.Add(default, Forward, 1.7f, .31f, 1, 13);
                t.Add(new Point(12, 0), new Point(-1, 0), 1.7f, .31f, 1, 13);
                for (int i = 0; i < 150 && t.Conversations == 0; i++) t.Tick(.05f, Away, 1, 0, true);
                if (t.Conversations == 0) continue;
                found = true;
                Assert.AreEqual(1, t.Sample(0).Partner); Assert.AreEqual(0, t.Sample(1).Partner);
                Assert.AreEqual(City.State.Chatting, t.Sample(1).Motion);
                t.Tick(.05f, Away, 1, 1, true);
                Assert.AreEqual(-1, t.Sample(0).Partner); Assert.AreEqual(-1, t.Sample(1).Partner);
            }
            Assert.IsTrue(found);
        }

        [Test] public void BlockedPathExpiresWithoutMovingThroughWall() {
            var t = new City(new[] { new Site(default, Forward, 0), new Site(new Point(6, 0), Forward, 1) },
                new[] { new Path(0, 1) }, 46, (x, y) => x < 1 || x > 5);
            t.Add(default, Forward, 1.4f, .4f, 1, 20);
            Advance(t, 170, 1);
            Assert.Greater(t.Stalls, 0); Assert.Less(t.Sample(0).Position.X, 1); Assert.AreEqual(0, t.Arrivals);
        }

        [Test] public void ClearReleasesAllLeasesAndResetsTheClock() {
            var t = Street();
            t.Add(default, Forward, 1.43f, .4f, 2, 9);
            Advance(t, 35, 2);
            Assert.AreEqual(0, t.Owner(2));
            t.Clear();
            Assert.AreEqual(0, t.Ticks); Assert.AreEqual(0, t.Count);
            for (int j = 0; j < t.SiteCount; j++) Assert.AreEqual(-1, t.Owner(j));
            Assert.AreEqual(0, t.Add(default, Forward, 1.43f, .4f, 2, 9)); Assert.IsFalse(t.Connected(0, 5));
        }
    }
}
