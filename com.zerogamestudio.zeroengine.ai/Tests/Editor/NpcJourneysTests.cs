using System;
using NUnit.Framework;
using ZeroEngine.AI.NPCSchedule;

namespace ZeroEngine.AI.Tests
{
    public sealed class NpcJourneysTests
    {
        private const string Person = "merchant";
        private static NpcLocation Point(string cell, double x) => new NpcLocation(cell, "path", x);

        private static NpcRoute Path(bool loop = false) => new NpcRoute("route", loop,
            new NpcRoute.Stop(0, Point("town", 4)),
            new NpcRoute.Stop(4, Point("town", 4)),
            new NpcRoute.Stop(10, Point("road", 10)),
            new NpcRoute.Stop(20, Point("road", 20)),
            new NpcRoute.Stop(36, loop ? Point("town", 4) : Point("hill", 36)));

        private static NpcJourneys Start(bool loop = false)
        {
            var residents = new NpcJourneys();
            residents.Register(Path(loop));
            Assert.IsTrue(residents.Seed(Person, Point("town", 4)));
            Assert.IsTrue(residents.Depart(Person, "route"));
            return residents;
        }

        [Test]
        public void InvisibleNpcCrossesWithoutRebirth()
        {
            var people = Start();
            people.AdvanceTo(3);
            Assert.AreEqual(4d, people.Read(Person).Position.Distance);
            people.AdvanceTo(7);
            Assert.AreEqual(7d, people.Read(Person).Position.Distance, 1e-9);
            people.AdvanceTo(10);
            Assert.AreEqual("road", people.Read(Person).Position.Region);
            Assert.IsFalse(people.TryClaimView(Person, "town", out _));
            Assert.IsFalse(people.Seed(Person, Point("town", 4)));
            people.AdvanceTo(300);
            var arrived = people.Read(Person);
            Assert.AreEqual("town", arrived.Home);
            Assert.AreEqual("hill", arrived.Position.Region);
            Assert.AreEqual(NpcTravelMode.Stationary, arrived.Mode);
            Assert.IsFalse(people.Depart(Person, "route"));
            Assert.AreEqual(1, people.Count);
        }

        [Test]
        public void RollForwardIndependentOfFrameCount()
        {
            var longStep = Start(true);
            var shortStep = Start(true);
            for (int i = 0; i < 1001; ++i)
            {
                shortStep.AdvanceTo(i);
                _ = shortStep.Read(Person);
            }
            longStep.AdvanceTo(1000);
            Assert.AreEqual(shortStep.Read(Person), longStep.Read(Person));
            longStep.AdvanceTo(36L * 10000000 + 10);
            Assert.AreEqual(10d, longStep.Read(Person).Position.Distance);
            Assert.Throws<ArgumentOutOfRangeException>(() => longStep.AdvanceTo(1));
        }

        [Test]
        public void OldViewCannotReleaseNewViewOrAnotherSession()
        {
            var people = Start();
            Assert.IsTrue(people.TryClaimView(Person, "town", out var old));
            people.AdvanceTo(17);
            Assert.IsFalse(people.TryClaimView(Person, "road", out _));
            Assert.IsFalse(people.Retire(Person));
            old.Dispose();
            Assert.IsTrue(people.TryClaimView(Person, "road", out var right));
            old.Dispose();
            Assert.IsFalse(people.TryClaimView(Person, "road", out _));
            var restored = NpcJourneys.Restore(people.Now, new[] { Path() }, people.Capture());
            Assert.IsTrue(restored.TryClaimView(Person, "road", out var fresh));
            right.Dispose();
            Assert.IsFalse(restored.TryClaimView(Person, "road", out _));
            fresh.Dispose();
            Assert.IsTrue(restored.Retire(Person));
            Assert.IsFalse(restored.Seed(Person, Point("town", 4)));
            Assert.IsFalse(restored.TryClaimView(Person, "road", out _));
            Assert.IsFalse(restored.Follow(Person, "red"));
        }

        [Test]
        public void ConversationFreezesDistanceAcrossSaveThenResumes()
        {
            var people = Start();
            people.AdvanceTo(8);
            Assert.IsTrue(people.Pause(Person));
            people.AdvanceTo(212);
            var restored = NpcJourneys.Restore(212, new[] { Path() }, people.Capture());
            Assert.AreEqual(8, restored.Read(Person).Position.Distance, 1e-9);
            Assert.IsTrue(restored.Resume(Person));
            Assert.IsFalse(restored.Resume(Person));
            restored.AdvanceTo(214);
            Assert.AreEqual("road", restored.Read(Person).Position.Region);
        }

        [Test]
        public void RecruitAndDismissHaveOneSourceOfMovement()
        {
            var people = Start();
            people.AdvanceTo(12);
            Assert.IsTrue(people.Follow(Person, "blue"));
            Assert.IsFalse(people.Follow(Person, "red"));
            people.AdvanceTo(500);
            Assert.AreEqual(12d, people.Read(Person).Position.Distance, 1e-9);
            Assert.IsFalse(people.PlaceWithParty(Person, "red", Point("road", 7), true));
            Assert.IsTrue(people.PlaceWithParty(Person, "blue", Point("wood", 7), false));
            var restored = NpcJourneys.Restore(500, new[] { Path() }, people.Capture());
            Assert.AreEqual("blue", restored.Read(Person).Party);
            Assert.IsTrue(restored.PlaceWithParty(Person, "blue", Point("inn", 2), true));
            Assert.AreEqual("inn", restored.Read(Person).Position.Region);
            Assert.IsFalse(restored.Depart(Person, "route"));
            Assert.IsNull(restored.Read(Person).Party);
        }

        [Test]
        public void MalformedEntitiesAndRoutesAreNotPartiallyAccepted()
        {
            var people = Start();
            var state = people.Capture();
            Assert.Throws<ArgumentException>(() => NpcJourneys.Restore(0, Array.Empty<NpcRoute>(), state));
            Assert.Throws<ArgumentException>(() => NpcJourneys.Restore(0, new[] { Path() }, new[] { state[0], state[0] }));
            state[0].Position = Point("hill", 15);
            Assert.Throws<ArgumentException>(() => NpcJourneys.Restore(0, new[] { Path() }, state));
            Assert.Throws<ArgumentException>(() => new NpcRoute("x", true, new NpcRoute.Stop(0, Point("x", 0)),
                new NpcRoute.Stop(1, Point("x", 3))));
            Assert.Throws<ArgumentException>(() => new NpcRoute("x", false, new NpcRoute.Stop(0, Point("x", 0)),
                new NpcRoute.Stop(0, Point("x", 0))));
            Assert.Throws<ArgumentException>(() => new NpcLocation("a", "b", double.NaN));
            Assert.IsTrue(people.TryClaimView(Person, "town", out var lease));
            lease.Dispose();
        }
    }
}
