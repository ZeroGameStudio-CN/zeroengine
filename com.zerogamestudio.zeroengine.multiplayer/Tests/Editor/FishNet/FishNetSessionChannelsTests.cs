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

        [Test]
        public void RoomChannelWireBounds_RoundTripsAndRejectsOversizedOrInvalidPayloads()
        {
            var encounter = new EncounterStateSnapshot(
                new EncounterIdentity(4u, "shop-hidden-boss", EncounterScopeKind.NestedSubEncounter),
                EncounterPhase.Active,
                EncounterSettlementOutcome.None,
                eventId: 7ul,
                subPhase: 2,
                opensRoomExits: false,
                grantsClearRewards: false,
                reasonCode: "phase_two");
            EncounterStateWireBroadcast encWire = RoomChannelWireBounds.EncodeEncounter(encounter);
            Assert.That(RoomChannelWireBounds.TryDecodeEncounter(in encWire, out EncounterStateSnapshot decodedEnc), Is.True);
            Assert.That(decodedEnc.Identity.EncounterId, Is.EqualTo("shop-hidden-boss"));
            Assert.That(decodedEnc.SubPhase, Is.EqualTo(2));

            encWire.Phase = 99;
            Assert.That(RoomChannelWireBounds.TryDecodeEncounter(in encWire, out _), Is.False);

            var timer = new SynchronizedTimerSnapshot(4u, "survive", EncounterTimerMode.Countdown, EncounterTimerState.Running, 3ul, 60.0, 12.5, 100.0, 5f);
            EncounterTimerWireBroadcast timerWire = RoomChannelWireBounds.EncodeTimer(in timer);
            Assert.That(RoomChannelWireBounds.TryDecodeTimer(in timerWire, out SynchronizedTimerSnapshot decodedTimer), Is.True);
            Assert.That(decodedTimer.TimeScale, Is.EqualTo(5f));

            timerWire.TimeScale = 0f;
            Assert.That(RoomChannelWireBounds.TryDecodeTimer(in timerWire, out _), Is.False);

            var prop = new ZeroEngine.Multiplayer.Replication.RoomPropState(
                "Boss/BgSpine",
                4u,
                ZeroEngine.Multiplayer.Replication.RoomPropRole.AnimatedScenery,
                revision: 2u,
                phase: 1,
                scalarA: 3.5f);
            RoomPropStateWireBroadcast propWire = RoomChannelWireBounds.EncodeRoomProp(prop);
            Assert.That(RoomChannelWireBounds.TryDecodeRoomProp(in propWire, out ZeroEngine.Multiplayer.Replication.RoomPropState decodedProp), Is.True);
            Assert.That(decodedProp.PropId, Is.EqualTo("Boss/BgSpine"));

            propWire.CustomPayload = new byte[RoomChannelWireBounds.MaxPropPayloadBytes + 1];
            Assert.That(RoomChannelWireBounds.TryDecodeRoomProp(in propWire, out _), Is.False);

            var cue = new ZeroEngine.Multiplayer.Replication.RoomCueEvent(4u, 9ul, "Boss/BgSpine", 1, "slash_cue", paramInt: 3);
            RoomCueWireBroadcast cueWire = RoomChannelWireBounds.EncodeRoomCue(cue);
            Assert.That(RoomChannelWireBounds.TryDecodeRoomCue(in cueWire, out ZeroEngine.Multiplayer.Replication.RoomCueEvent decodedCue), Is.True);
            Assert.That(decodedCue.Channel, Is.EqualTo(1));
            Assert.That(decodedCue.CueKey, Is.EqualTo("slash_cue"));

            // Reject NaN/Infinity floats, Revision==0 timer, and malformed interactive/facility wire structs.
            timerWire = RoomChannelWireBounds.EncodeTimer(in timer);
            timerWire.Revision = 0ul;
            Assert.That(RoomChannelWireBounds.TryDecodeTimer(in timerWire, out _), Is.False);
            timerWire.Revision = 3ul;
            timerWire.AuthoritativeClockSeconds = double.NaN;
            Assert.That(RoomChannelWireBounds.TryDecodeTimer(in timerWire, out _), Is.False);

            propWire = RoomChannelWireBounds.EncodeRoomProp(prop);
            propWire.ScalarA = float.NaN;
            Assert.That(RoomChannelWireBounds.TryDecodeRoomProp(in propWire, out _), Is.False);

            cueWire.ParamFloat = float.PositiveInfinity;
            Assert.That(RoomChannelWireBounds.TryDecodeRoomCue(in cueWire, out _), Is.False);

            var validDelta = new InteractiveObjectDeltaWireBroadcast
            {
                RoomEpoch = 1u,
                ObjectId = "Gift/Item0",
                KindId = "gift",
                Revision = 2u,
                Origin = 1,
                OwnershipPolicy = 1,
                RemainingStock = -1,
                PerSeatCap = 1,
                CooldownSeconds = 0d,
                Price = 0,
                SeatClaimSeats = new[] { 0, 1 },
                SeatClaimCounts = new[] { 1, 1 },
                UnanimousReadySeats = new[] { 0 }
            };
            Assert.That(RoomChannelWireBounds.IsValidInteractiveDelta(in validDelta), Is.True);

            var badDelta = validDelta;
            badDelta.Price = -5;
            Assert.That(RoomChannelWireBounds.IsValidInteractiveDelta(in badDelta), Is.False);

            badDelta = validDelta;
            badDelta.SeatClaimCounts = new[] { 1 }; // length mismatch
            Assert.That(RoomChannelWireBounds.IsValidInteractiveDelta(in badDelta), Is.False);

            var badReceipt = new FacilityTransactionReceiptWireBroadcast
            {
                RoomEpoch = 1u,
                FacilityId = "Forge/Main",
                SeatIndex = -1,
                RequestSeq = 1ul,
                Status = 0
            };
            Assert.That(RoomChannelWireBounds.IsValidTransactionReceipt(in badReceipt), Is.False);
        }
    }
}
#endif
