using System;
using NUnit.Framework;
using ZeroEngine.AI.Life;
using City = ZeroEngine.AI.NPCSchedule.SettlementSimulation;
using P = ZeroEngine.AI.NPCSchedule.SettlementSimulation.Point;

namespace ZeroEngine.AI.Tests
{
    public sealed class SettlementMemoryTests
    {
        private const string Layout = "crossing1";
        private static readonly P Listener = new P(50, 10);
        private static readonly StreetBody[] Quiet = Array.Empty<StreetBody>();
        private sealed class Sense : IIncidentConditions
        {
            public WitnessConditions Read(in WitnessProfile profile, in WitnessView view, WorldIncident incident)
                => new WitnessConditions(100, 100, WitnessOptions.HasExit | WitnessOptions.HasCover);
        }

        private static City Make(bool sense = true, int offset = 0)
        {
            var town = new City(new[] {
                new City.Site(default, default, 0),
                new City.Site(new P(8, 0), default, 1, 2),
                new City.Site(new P(-6, 0), default, 2, 1),
                new City.Site(new P(0, -5), default, 4, 2)
            }, new[] { new City.Path(0, 1), new City.Path(0, 2), new City.Path(0, 3) }, 413,
                (x, y) => Math.Abs(x) < 10 && Math.Abs(y) < 10);
            if (sense)
                town.EnableIncidents(new IncidentInbox(77, 4), new Sense(), new ReactionRules(),
                    new[] { City.ResponsePlace.None, City.ResponsePlace.None, City.ResponsePlace.Exit, City.ResponsePlace.Shelter });
            for (int i = 0; i < 4; i++)
            {
                town.Add(new P(0, .96f * i), new P(1, 0), i == 3 ? 0 : 2.3f, .43f, 7, 30);
                if (sense)
                    town.RegisterWitness(i, new WitnessProfile(6 + offset + i, WitnessRole.Civilian,
                        2, 44, 80, 42, 29, 48, 30, 30, -1), 1);
            }
            return town;
        }

        private static void Move(City town, int n = 1)
        {
            for (int i = 0; i < n; i++)
                town.TickWithActors(.05f, Listener, Quiet, 7, 0, true);
        }

        private static void Alarm(City c, long revision, IncidentPhase phase)
        {
            var alert = new WorldIncident(77, 1, revision, c.Ticks, c.Ticks + 1200, 1, 1, phase,
                IncidentTraits.Evacuate, new IncidentPoint(2, 0, 0), 30, 30, 99, null);
            Assert.AreEqual(IncidentReceipt.Accepted, c.Incidents.Observe(alert, c.Ticks));
        }

        private static void Confirm(City a, City b)
        {
            Assert.AreEqual(a.Ticks, b.Ticks);
            Assert.AreEqual(a.Interpolation, b.Interpolation);
            Assert.AreEqual(a.Arrivals, b.Arrivals);
            Assert.AreEqual(a.Conversations, b.Conversations);
            for (int j = 0; j < a.SiteCount; j++) Assert.AreEqual(a.Owner(j), b.Owner(j));
            for (int i = 0; i < a.Count; i++)
            {
                Assert.AreEqual(a.IsPresent(i), b.IsPresent(i));
                Assert.AreEqual(a.Sample(i), b.Sample(i));
                Assert.AreEqual(a.Reaction(i).Action, b.Reaction(i).Action);
                Assert.AreEqual(a.Reaction(i).Incident, b.Reaction(i).Incident);
                Assert.AreEqual(a.Reaction(i).Sequence, b.Reaction(i).Sequence);
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void SubtickMotionReservationsAndRandomDecisionsSurviveReload(bool observing)
        {
            var town = Make(observing);
            Assert.True(town.TryAssignVisit(0, 1, 7));
            town.TickWithActors(.026f, Listener, Quiet, 7, 0, true);
            for (int i = 0; i < 900; i++)
            {
                if (i % 37 == 0)
                {
                    var save = town.CaptureStreet(Layout);
                    var restored = Make(observing);
                    restored.RestoreStreet(Layout, save);
                    save.People[0].At.X = 30;
                    save.Owners[1] = -1;
                    Confirm(town, restored);
                    for (int k = 0; k < 18; k++) { Move(town); Move(restored); Confirm(town, restored); }
                }
                Move(town);
            }
        }

        [Test]
        public void AlarmAndStaggeredRecoveryResumeWithoutReissuingActions()
        {
            var town = Make();
            Assert.True(town.TryApproach(0, 1, 7));
            Alarm(town, 1, IncidentPhase.Began);
            bool fled = false;
            for (int i = 0; i < 280; i++)
            {
                if (i == 23) Alarm(town, 2, IncidentPhase.Changed);
                if (i == 79) Alarm(town, 3, IncidentPhase.Ended);
                Move(town);
                fled |= town.Reaction(0).Action == WitnessAction.Evacuate;
                if (i % 7 != 0) continue;
                var recovered = Make();
                recovered.RestoreStreet(Layout, town.CaptureStreet(Layout));
                Assert.False(recovered.Reaction(0).Changed);
                Move(town); Move(recovered); Confirm(town, recovered);
            }
            Assert.IsTrue(fled);
        }

        [Test]
        public void InvalidLayoutBodyOwnerOrWitnessDoesNotCommitAnyRow()
        {
            var original = Make();
            Assert.True(original.TryAssignVisit(0, 1, 7));
            Move(original, 3);
            var target = Make();
            void Bad(Action<City.StreetRecord> change)
            {
                var doc = original.CaptureStreet(Layout);
                change(doc);
                Assert.Throws<ArgumentException>(() => target.RestoreStreet(Layout, doc));
                Assert.AreEqual(0, target.Ticks);
                Assert.AreEqual(-1, target.Owner(1));
                Assert.AreEqual(0, target.Incidents.Count);
            }
            Bad(x => x.Layout = "other");
            Bad(x => x.People[2].Seed = 0);
            Bad(x => x.People[1].At.X = float.NaN);
            Bad(x => x.People[1].At.Y = 1024);
            Bad(x => x.People[3].Mind.Witness = 12);
            Bad(x => x.People[3].Partner = 1);
            Bad(x => x.Owners[2] = 0);
            Bad(x => x.Incidents.Session++);
            Bad(x => x.Remainder = double.PositiveInfinity);
            Bad(x => x.People[0].Hop = 4);
            Assert.Throws<ArgumentException>(() => Make(true, 1).RestoreStreet(Layout, original.CaptureStreet(Layout)));
            target.RestoreStreet(Layout, original.CaptureStreet(Layout));
            Confirm(original, target);
            Assert.Throws<InvalidOperationException>(() => target.RestoreStreet(Layout, original.CaptureStreet(Layout)));
        }

        [Test]
        public void ADepartedWorkerCannotRetainASeatOrAppearAtAnotherEntrance()
        {
            var a = Make();
            Assert.True(a.TryAssignVisit(0, 1, 7));
            Assert.True(a.TryDepart(0));
            Assert.False(a.TryDepart(0));
            Assert.AreEqual(-1, a.Owner(1));
            Assert.False(a.TryEngage(0, default, 99));
            Assert.False(a.TryApproach(0, 1, 7));
            Assert.False(a.TryAssignVisit(0, 1, 7));
            Alarm(a, 1, IncidentPhase.Began);
            Move(a, 60);
            Assert.False(a.IsPresent(0));
            Assert.False(a.Responding(0));
            var b = Make();
            b.RestoreStreet(Layout, a.CaptureStreet(Layout));
            Assert.False(b.TryReturn(0, new P(3, 0)));
            Assert.True(b.TryReturn(0, default));
            Assert.False(b.TryReturn(0, default));
            Move(b, 60);
            Assert.True(b.Responding(0));
        }

#if UNITY_EDITOR
        [Test]
        public void NativeJsonPreservesClockInFlightClaimsAndWitnessHistory()
        {
            var a = Make();
            Alarm(a, 1, IncidentPhase.Began);
            Move(a, 21);
            a.TickWithActors(.021f, Listener, Quiet, 7, 0, true);
            string json = UnityEngine.JsonUtility.ToJson(a.CaptureStreet(Layout));
            var b = Make();
            b.RestoreStreet(Layout, UnityEngine.JsonUtility.FromJson<City.StreetRecord>(json));
            Assert.AreEqual(json, UnityEngine.JsonUtility.ToJson(b.CaptureStreet(Layout)));
            for (int i = 0; i < 90; i++)
            {
                if (i == 16)
                {
                    Alarm(a, 2, IncidentPhase.Ended);
                    Alarm(b, 2, IncidentPhase.Ended);
                }
                Move(a); Move(b); Confirm(a, b);
            }
        }
#endif

        [Test]
        public void DialogueOwnershipCannotBeSilentlyTransferredThroughSave()
        {
            var a = Make(false);
            Assert.True(a.TryEngage(0, Listener, 80));
            Assert.False(a.TryDepart(0));
            Assert.Throws<InvalidOperationException>(() => a.CaptureStreet(Layout));
            a.Disengage(0);
            Make(false).RestoreStreet(Layout, a.CaptureStreet(Layout));
        }
    }
}
