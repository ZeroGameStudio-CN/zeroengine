using NUnit.Framework;
using ZeroEngine.AI.Life;
using City = ZeroEngine.AI.NPCSchedule.SettlementSimulation;
using P = ZeroEngine.AI.NPCSchedule.SettlementSimulation.Point;

namespace ZeroEngine.AI.Tests
{
    public sealed class SettlementActorTests
    {
        private static City Straight(float end = 30)
        {
            var town = new City(new [] { new City.Site(default, default, 0),
                new City.Site(new P(end, 0), default, 1, 90) }, new [] {new City.Path(0, 1)}, 74129);
            town.Add(default, new P(1, 0), 1.8f, .469f, 1, 80);
            Assert.True(town.TryApproach(0, 1, 1));
            return town;
        }

        [Test]
        public void TwoBodiesDoNotCreateAnObstacleInTheEmptyGap()
        {
            var town = Straight();
            var actors = new [] {
                new StreetBody(4, 1.664f, 0, 0, .48f, .68f),
                new StreetBody(4, -2.336f, 0, 0, .48f, .68f)
            };
            for (int i = 0; i < 100; ++i)
            {
                town.TickWithActors(.05f, new P(4, 0), actors, 1, 0, false);
                Assert.AreEqual(0, town.Sample(0).Position.Y, .0001f);
            }
            Assert.AreEqual(0, town.Detours);
            Assert.Greater(town.Sample(0).Position.X, 8);
        }

        [Test]
        public void CoMovingBodyDoesNotMakeWalkerZigzag()
        {
            var town = Straight();
            var actors = new StreetBody[1];
            for (int i = 0; i < 100; ++i)
            {
                actors[0] = new StreetBody(1.45f + 1.8f * i * .05f, 0, 1.8f, 0, .48f, .68f);
                town.TickWithActors(.05f, default, actors, 1, 0, false);
                Assert.AreEqual(0, town.Sample(0).Position.Y, .0001f);
            }
            Assert.AreEqual(0, town.Detours);
        }

        [TestCase(1, true, false)]
        [TestCase(0, false, false)]
        [TestCase(0, true, true)]
        public void OnlyVisibleIntersectingBodyRequiresPassing(int layer, bool clear, bool detour)
        {
            var town = Straight();
            var actors = new [] { new StreetBody(4, 0, 0, 0, .48f, .68f, layer) };
            float max = 0;
            for (int i = 0; i < 120; i++)
            {
                town.TickWithActors(.05f, default, actors, 1, 0, false, (a, b) => clear);
                max = System.Math.Max(max, System.Math.Abs(town.Sample(0).Position.Y));
            }
            Assert.AreEqual(detour, max > .5f);
            Assert.AreEqual(0, town.Stalls);
            Assert.Greater(town.Sample(0).Position.X, 6);
        }

        [Test]
        public void NearestCanArriveBeforeDistantAndKeepsSeatWhenPlayerPasses()
        {
            var town = Straight();
            Assert.AreEqual(-1, town.Owner(1));
            int near = town.Add(new P(29, 0), new P(1, 0), 1.8f, .469f, 1, 80);
            Assert.True(town.TryApproach(near, 1, 1));
            for (int i = 0; i < 60; i++)
                town.TickWithActors(.05f, new P(29.9f, .75f), System.Array.Empty<StreetBody>(), 1, 0, false);
            Assert.AreEqual(near, town.Owner(1));
            Assert.AreEqual(1, town.Arrivals);
            Assert.AreEqual(City.State.Visiting, town.Sample(near).Motion);
        }
    }
}
