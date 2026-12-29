using System;
using NUnit.Framework;
using ZeroEngine.AI.Life;
using City = ZeroEngine.AI.NPCSchedule.SettlementSimulation;
using P = ZeroEngine.AI.NPCSchedule.SettlementSimulation.Point;

namespace ZeroEngine.AI.Tests
{
    public sealed class SettlementIncidentTests
    {
        private sealed class Street : IIncidentConditions
        {
            public WitnessOptions Options = WitnessOptions.HasExit | WitnessOptions.HasCover | WitnessOptions.WatchingPlace;
            public WitnessConditions Read(in WitnessProfile witness, in WitnessView view, WorldIncident incident) =>
                new WitnessConditions(100, 100, Options);
        }

        private static readonly P Player = new P(100, 80);
        private static readonly StreetBody[] Empty = Array.Empty<StreetBody>();
        private static WitnessProfile Resident(int id = 6) => new WitnessProfile(id, WitnessRole.Civilian,
            2, 44, 80, 42, 29, 48, 30, 30, -1);

        private static WorldIncident Alert(float x, long now, IncidentPhase phase = IncidentPhase.Began,
            IncidentTraits traits = IncidentTraits.Evacuate, int threat = 99, long person = 0) =>
            new WorldIncident(1, 1, now + 1, now, 2000, 1, 1, phase, traits,
                new IncidentPoint(x, 0, 0), 30, 30, threat, person == 0 ? null : new[] { new IncidentParticipant(person) });

        private static City SetUp(IncidentInbox input, out Street street, bool leftExit = true, int count = 1,
            bool rightExit = false)
        {
            var town = new City(
                new[] { new City.Site(default, default, 0), new City.Site(new P(8, 0), default, 1, 60),
                    new City.Site(new P(-6, 0), default, 2, 1), new City.Site(new P(0, -5), default, 4, 2) },
                new[] { new City.Path(0, 1), new City.Path(0, 2), new City.Path(0, 3) }, 413);
            street = new Street();
            town.EnableIncidents(input, street, new ReactionRules(),
                new[] { City.ResponsePlace.None, rightExit ? City.ResponsePlace.Exit : City.ResponsePlace.None,
                    leftExit ? City.ResponsePlace.Exit : City.ResponsePlace.None, City.ResponsePlace.Shelter });
            for (int i = 0; i < count; i++)
            {
                town.Add(new P(0, .96f * i), new P(1, 0), 2.3f, .43f, 1, 30);
                Assert.True(town.TryApproach(i, 1, 7));
                town.RegisterWitness(i, Resident(6 + i), 1);
            }
            return town;
        }

        private static City.Pose Step(City town, int open = 7)
        {
            var before = town.Sample(0);
            town.TickWithActors(.05f, Player, Empty, open, 0, true);
            var after = town.Sample(0);
            var travel = after.Position - before.Position;
            // 2.3 units/s, at most 1.5 times normal pace, with no weather bonus.
            Assert.LessOrEqual(travel.X * travel.X + travel.Y * travel.Y, .174f * .174f);
            return after;
        }

        [Test]
        public void FlightUsesConnectedGroundClaimsOnlyOnArrivalThenResumesFromHere()
        {
            var input = new IncidentInbox(1, 3);
            input.Observe(Alert(2, 0), 0);
            var town = SetUp(input, out _);
            var initial = Step(town);
            Assert.AreEqual(WitnessPhase.Noticing, town.Reaction(0).Phase);
            Assert.AreEqual(1, initial.Destination);
            for (int i = 0; i < 20; i++) Step(town);
            Assert.AreEqual(WitnessAction.Evacuate, town.Reaction(0).Action);
            Assert.AreEqual(2, town.Sample(0).Destination);
            Assert.AreEqual(-1, town.Owner(2));
            Assert.False(town.TryEngage(0, default, 99));
            Assert.AreEqual(-1, town.Greet(default, 99));
            Assert.False(town.TryApproach(0, 1, 7));
            for (int i = 0; i < 110; i++) Step(town);
            Assert.AreEqual(0, town.Owner(2));
            Assert.Less(town.Sample(0).Position.X, -5.5f);
            input.Observe(Alert(2, town.Ticks, IncidentPhase.Ended, threat: 0), town.Ticks);
            Step(town);
            Assert.AreEqual(WitnessPhase.Recovering, town.Reaction(0).Phase);
            Assert.AreEqual(0, town.Owner(2));
            for (int i = 0; i < 320 && town.Responding(0); i++) Step(town);
            Assert.AreEqual(1, town.Sample(0).Destination);
            Assert.AreEqual(-1, town.Owner(2));
            for (int i = 0; i < 200; i++) Step(town);
            Assert.AreEqual(0, town.Owner(1));
        }

        [Test]
        public void NoCrossingTheDangerToReachAnExitAndNoTeleportOnClosure()
        {
            var input = new IncidentInbox(1, 3);
            input.Observe(Alert(2, 0), 0);
            var town = SetUp(input, out _, false, rightExit: true);
            for (int n = 0; n < 28; n++) Step(town, 3);
            Assert.True(town.AwaitingSafeRoute(0));
            Assert.AreEqual(-1, town.Sample(0).Destination);
            Assert.Less(town.Sample(0).Position.X, 1.6f);
            for (int n = 0; n < 24; n++) Step(town, 7);
            Assert.False(town.AwaitingSafeRoute(0));
            Assert.AreEqual(3, town.Sample(0).Destination);
            Step(town, 3);
            Assert.True(town.AwaitingSafeRoute(0));
            Assert.AreEqual(-1, town.Sample(0).Destination);
            input.Observe(Alert(2, town.Ticks, IncidentPhase.Withdrawn), town.Ticks);
            for (int i = 0; i < 310; i++) Step(town, 2);
            Assert.AreNotEqual(1, town.Sample(0).Destination);
        }

        [Test]
        public void TwoObserversApproachDifferentAvailableSpacesWithoutBookingEitherRemotely()
        {
            var input = new IncidentInbox(1, 3);
            input.Observe(Alert(2, 0), 0);
            var town = SetUp(input, out _, count: 2);
            for (int n = 0; n < 20; n++) Step(town);
            CollectionAssert.AreEquivalent(new[] { 2, 3 }, new[] { town.Sample(0).Destination, town.Sample(1).Destination });
            Assert.AreEqual(-1, town.Owner(2));
            Assert.AreEqual(-1, town.Owner(3));
        }

        [Test]
        public void LookingBackTurnsInStepsEvenAtAStationaryPost()
        {
            var input = new IncidentInbox(1, 3);
            var town = SetUp(input, out _);
            int keeper = town.Add(new P(0, 1), new P(1, 0), 0, .4f, 1, 20);
            town.RegisterWitness(keeper, Resident(9), 1);
            input.Observe(Alert(-6, 0, traits: IncidentTraits.Exhibition, threat: 4), 0);
            bool turned = false;
            for (int n = 0; n < 40; n++)
            {
                var before = town.Sample(keeper);
                Step(town);
                var after = town.Sample(keeper);
                float dot = before.Facing.X * after.Facing.X + before.Facing.Y * after.Facing.Y;
                Assert.Greater(dot, .96f);
                if (after.Facing.X < -.95f) turned = true;
                Assert.AreEqual(0f, after.Distance);
            }
            Assert.True(turned);
            Assert.AreEqual(WitnessAction.Watch, town.Reaction(keeper).Action);
        }

        [Test]
        public void ParticipatingOrEngagedActorsDoNotGetAnotherLocomotionWriter()
        {
            var input = new IncidentInbox(1, 3);
            var town = SetUp(input, out _);
            Assert.True(town.TryEngage(0, Player, 150));
            input.Observe(Alert(2, 0), 0);
            for (int n = 0; n < 20; n++) Step(town);
            Assert.AreEqual(WitnessAction.None, town.Reaction(0).Action);
            town.Disengage(0);
            input.Observe(Alert(2, 20, IncidentPhase.Changed, person: 6), 20);
            for (int n = 0; n < 100; n++) Step(town);
            Assert.AreEqual(0, town.Sample(0).Distance);
            Assert.AreEqual(WitnessAction.None, town.Reaction(0).Action);
            town.Clear();
            Assert.AreEqual(0, town.Count);
            Assert.AreEqual(0, town.Ticks);
        }
    }
}
