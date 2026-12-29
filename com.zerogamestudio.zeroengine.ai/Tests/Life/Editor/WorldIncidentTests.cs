using System;
using NUnit.Framework;

namespace ZeroEngine.AI.Life.Tests
{
    [TestFixture]
    public sealed class WorldIncidentTests
    {
        private static WorldIncident Fact(long id = 1, long rev = 1, long time = 0, long session = 1,
            IncidentPhase phase = IncidentPhase.Began, int threat = 24, long expire = 500,
            IncidentParticipant[] persons = null) =>
            new WorldIncident(session, id, rev, time, expire, 2, 3, phase, IncidentTraits.Exhibition, default,
                15, 20, threat, persons);

        [Test]
        public void SnapshotUsesStableOrderAndCopiesParticipantsAndOutcomes()
        {
            var a = new IncidentParticipant(2, 4, IncidentInjury.Wounded);
            var b = new IncidentParticipant(1, 1, IncidentInjury.Dead, true);
            var list = new[] { a, b };
            var item = Fact(persons: list);
            list[0] = default;
            Assert.AreEqual(1, item.ParticipantAt(0).Id);
            Assert.AreEqual(2, item.ParticipantAt(1).Id);
            Assert.True(item.Involves(1));
            Assert.True(item.Involves(2));
            Assert.False(item.Involves(99));
            Assert.AreEqual(1, item.Wounded);
            Assert.AreEqual(1, item.Deaths);
            var input = new IncidentInbox(1, 1);
            Assert.AreEqual(IncidentReceipt.Accepted, input.Observe(item, 0));
            Assert.AreEqual(IncidentReceipt.Duplicate, input.Observe(Fact(persons: new[] { b, a }), 0));
            Assert.AreEqual(IncidentReceipt.Conflict, input.Observe(Fact(persons: new[] { b }), 0));
            Assert.AreEqual(1, input.Count);
        }

        [Test]
        public void InvalidIdsPeopleDomainsAndNonFiniteDistancesAreRejected()
        {
            var p = new IncidentParticipant(2);
            Assert.Throws<ArgumentException>(() => Fact(persons: new[] { p, p }));
            Assert.Throws<ArgumentException>(() => Fact(persons: new IncidentParticipant[1]));
            Assert.Throws<ArgumentException>(() => Fact(id: 0));
            Assert.Throws<ArgumentException>(() => Fact(session: 0));
            Assert.Throws<ArgumentException>(() => Fact(phase: (IncidentPhase)44));
            Assert.Throws<ArgumentException>(() => Fact(threat: 101));
            Assert.Throws<ArgumentException>(() => Fact(time: 25, expire: 25));
            Assert.Throws<ArgumentOutOfRangeException>(() => new IncidentPoint(2, float.NaN, 1));
            Assert.Throws<ArgumentException>(() => new WorldIncident(1, 1, 1, 0, 1, 0, 1, IncidentPhase.Began,
                IncidentTraits.None, default, float.PositiveInfinity, 1, 1));
            Assert.Throws<ArgumentException>(() => new WitnessConditions(-1, 2, WitnessOptions.HasCover));
            Assert.Throws<ArgumentException>(() => new ReactionRules(0));
            Assert.Throws<ArgumentException>(() => new ReactionRules(panicThreshold: 1));
        }

        [Test]
        public void AcknowledgedFrontierDoesNotEvictOpenFactsOrPermitResurrection()
        {
            var events = new IncidentInbox(1, 2);
            Assert.AreEqual(IncidentReceipt.Accepted, events.Observe(Fact(2), 0));
            Assert.AreEqual(IncidentReceipt.Accepted, events.Observe(Fact(1), 0));
            Assert.AreEqual(IncidentReceipt.Full, events.Observe(Fact(3), 0));
            Assert.False(events.TryRetireThrough(1, 1));
            Assert.AreEqual(IncidentReceipt.Accepted, events.Observe(Fact(1, 4, 1, phase: IncidentPhase.Ended), 1));
            Assert.False(events.TryRetireThrough(2, 2));
            Assert.True(events.TryRetireThrough(1, 2));
            Assert.AreEqual(1, events.Count);
            Assert.AreEqual(2, events[0].Id);
            Assert.AreEqual(IncidentReceipt.Stale, events.Observe(Fact(1, 9, 2), 2));
            Assert.AreEqual(IncidentReceipt.Accepted, events.Observe(Fact(3), 2));
            Assert.True(events.TryRetireThrough(3, 500));
            Assert.AreEqual(0, events.Count);
            Assert.False(events.TryRetireThrough(2, 510));
            Assert.Throws<ArgumentOutOfRangeException>(() => { var unused = events[0]; });
        }

        [TestCase(IncidentPhase.Ended)]
        [TestCase(IncidentPhase.Withdrawn)]
        public void DelayedAndCrossSessionReportsCannotReopenATerminalEvent(IncidentPhase phase)
        {
            var events = new IncidentInbox(1, 1);
            Assert.AreEqual(IncidentReceipt.WrongSession, events.Observe(Fact(session: 2), 0));
            Assert.AreEqual(IncidentReceipt.Future, events.Observe(Fact(time: 5), 0));
            Assert.AreEqual(IncidentReceipt.Expired, events.Observe(Fact(expire: 1), 1));
            Assert.AreEqual(0, events.Count);
            Assert.AreEqual(IncidentReceipt.Accepted, events.Observe(Fact(time: 2), 2));
            Assert.AreEqual(IncidentReceipt.Duplicate, events.Observe(Fact(time: 2), 2));
            Assert.AreEqual(IncidentReceipt.Conflict, events.Observe(Fact(time: 2, threat: 66), 2));
            Assert.AreEqual(IncidentReceipt.Stale, events.Observe(Fact(rev: 2, time: 1, phase: phase), 3));
            Assert.AreEqual(IncidentReceipt.Accepted, events.Observe(Fact(rev: 6, time: 3, phase: phase), 3));
            Assert.AreEqual(IncidentReceipt.Stale, events.Observe(Fact(rev: 2), 3));
            Assert.AreEqual(IncidentReceipt.Closed, events.Observe(Fact(rev: 7, time: 4, phase: IncidentPhase.Changed), 4));
            Assert.Throws<ArgumentOutOfRangeException>(() => events.Observe(Fact(), 1));
            Assert.AreEqual(phase, events[0].Phase);
            Assert.AreEqual(6, events[0].Revision);
        }
    }
}
