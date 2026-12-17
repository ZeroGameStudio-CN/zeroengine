#if ZEROENGINE_MULTIPLAYER_FISHNET
using NUnit.Framework;
using ZeroEngine.Multiplayer.FishNet;
using ZeroEngine.Multiplayer.Protocol;
using ZeroEngine.Multiplayer.Session;

namespace ZeroEngine.Multiplayer.Tests.FishNet
{
    public sealed class FishNetSessionChannelsTests
    {
        [Test]
        public void StructuredProtocolCompatibilityValidator_MapsRejectionsAndStoresLastResult()
        {
            var validator = new StructuredProtocolCompatibilityValidator(HandshakePolicy.Default);
            var server = new StructuredHandshakeDescriptor(1, 0, "1.0.0", "coop", 1, 0b11ul, 0ul,
                new[] { new ContentFingerprintEntry("ze.mods", "abc", required: true) });
            var badClient = new StructuredHandshakeDescriptor(1, 0, "1.0.0", "coop", 1, 0b11ul, 0ul,
                new[] { new ContentFingerprintEntry("ze.mods", "xyz", required: true) });

            byte code = validator.Validate(badClient, server);
            Assert.That(code, Is.EqualTo((byte)HandshakeRejectionCode.ContentFingerprintMismatch));
            Assert.That(validator.LastResult.Accepted, Is.False);
            Assert.That(validator.LastResult.MismatchDomain, Is.EqualTo("ze.mods"));

            byte okCode = validator.Validate(server, server);
            Assert.That(okCode, Is.EqualTo(0));
            Assert.That(validator.LastResult.Accepted, Is.True);
        }

        [Test]
        public void SeatSyncSnapshot_RoundTripsSeatRecordEquality()
        {
            var registry = new AuthenticatedSeatRegistry(4, 3u);
            Assert.That(registry.TryBindSeat(5, new PlatformUserId("u1"), "p1", true, out SeatRecord rec, out _), Is.True);
            SeatSyncSnapshot s1 = SeatSyncSnapshot.FromRecord(rec);
            SeatSyncSnapshot s2 = SeatSyncSnapshot.FromRecord(rec);
            Assert.That(s1.Equals(s2), Is.True);
            Assert.That(s1.Status, Is.EqualTo(SeatLifecycleStatus.Connected));
            Assert.That(s1.StateEpoch, Is.EqualTo(3u));
        }

        [Test]
        public void EpochSyncVarBinder_AcceptsMonotonicUpdatesAndRejectsStaleEvents()
        {
            EntityStatusSyncState? accepted = null;
            ZeroEngine.Multiplayer.Replication.EpochMirrorRejection? rejected = null;
            var binder = new EpochSyncVarBinder<EntityStatusSyncState>(
                sameInstance: (a, b) => a.StateEpoch == b.StateEpoch,
                onAccepted: s => accepted = s,
                onRejected: (_, r) => rejected = r);

            var s1 = new EntityStatusSyncState
            {
                StateEpoch = 1u,
                EventId = 10u,
                Revision = 1u,
                ChangeKindValue = (byte)ZeroEngine.Multiplayer.Replication.MirrorStateChange.Create,
                CurrentHealth = 100,
                MaxHealth = 100
            };
            Assert.That(binder.TryAcceptClientState(s1), Is.True);
            Assert.That(accepted.HasValue && accepted.Value.CurrentHealth == 100, Is.True);

            // Duplicate event id is rejected
            var duplicate = s1;
            duplicate.Revision = 2u;
            duplicate.ChangeKindValue = (byte)ZeroEngine.Multiplayer.Replication.MirrorStateChange.Update;
            Assert.That(binder.TryAcceptClientState(duplicate), Is.False);
            Assert.That(rejected, Is.EqualTo(ZeroEngine.Multiplayer.Replication.EpochMirrorRejection.DuplicateEvent));

            // Advance well past 64-event window, then send old event -> rejected as StaleEvent
            var newer = s1;
            newer.EventId = 100u;
            newer.Revision = 3u;
            newer.ChangeKindValue = (byte)ZeroEngine.Multiplayer.Replication.MirrorStateChange.Update;
            newer.CurrentHealth = 75;
            Assert.That(binder.TryAcceptClientState(newer), Is.True);
            Assert.That(accepted.Value.CurrentHealth, Is.EqualTo(75));

            var stale = newer;
            stale.EventId = 20u;
            stale.Revision = 4u;
            Assert.That(binder.TryAcceptClientState(stale), Is.False);
            Assert.That(rejected, Is.EqualTo(ZeroEngine.Multiplayer.Replication.EpochMirrorRejection.StaleEvent));
        }
    }
}
#endif
