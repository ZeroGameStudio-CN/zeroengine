using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Multiplayer.Replication;

namespace ZeroEngine.Multiplayer.Tests.Replication
{
    public sealed class ReplicatedRoomPropRegistryTests
    {
        [Test]
        public void PropRegistry_EnforcesRevisionsTerminalImmutabilityCuesAndBaseline()
        {
            var host = new ReplicatedRoomPropRegistry(initialRoomEpoch: 2u);
            var client = new ReplicatedRoomPropRegistry(initialRoomEpoch: 2u);

            var draft = new RoomPropState(
                propId: "Destructible/Crate_01",
                roomEpoch: 2u,
                role: RoomPropRole.Destructible,
                revision: 0u,
                phase: 0,
                currentDurability: 50,
                maxDurability: 50,
                stateFlags: 1u,
                scalarA: 12.5f);

            Assert.That(host.TryPublishHostState(draft, out RoomPropState rev1), Is.True);
            Assert.That(rev1.Revision, Is.EqualTo(1u));
            Assert.That(client.TryApplyRemoteState(rev1), Is.EqualTo(RoomPropApplyResult.Accepted));
            Assert.That(client.TryApplyRemoteState(rev1), Is.EqualTo(RoomPropApplyResult.DuplicateIgnored));

            // Mark terminal (destroyed) -> irreversible.
            Assert.That(host.TryMarkHostTerminal("Destructible/Crate_01", stateFlags: 2u, out RoomPropState rev2), Is.True);
            Assert.That(rev2.IsTerminal, Is.True);
            Assert.That(client.TryApplyRemoteState(rev2), Is.EqualTo(RoomPropApplyResult.Accepted));

            var resurrectAttempt = new RoomPropState("Destructible/Crate_01", 2u, RoomPropRole.Destructible, revision: 99u, currentDurability: 50, maxDurability: 50);
            Assert.That(host.TryPublishHostState(resurrectAttempt, out _), Is.False);
            Assert.That(client.TryApplyRemoteState(resurrectAttempt), Is.EqualTo(RoomPropApplyResult.RejectedTerminalImmutable));

            // Cues deduplicate and enforce epoch.
            var cuesObserved = new List<RoomCueEvent>();
            client.CueAccepted += cuesObserved.Add;
            RoomCueEvent cue = host.PublishHostCue("Boss/BackgroundSpine", channel: 1, cueKey: "attack_swipe", paramInt: 2);
            Assert.That(client.TryApplyRemoteCue(cue), Is.True);
            Assert.That(client.TryApplyRemoteCue(cue), Is.False);
            Assert.That(cuesObserved.Count, Is.EqualTo(1));

            // Late-joiner catches up via baseline snapshot.
            var lateJoiner = new ReplicatedRoomPropRegistry(initialRoomEpoch: 1u);
            Assert.That(lateJoiner.TryApplyBaseline(host.RoomEpoch, host.CopySnapshot(), host.LastCueEventId), Is.True);
            Assert.That(lateJoiner.TryGetProp("Destructible/Crate_01", out RoomPropState restored), Is.True);
            Assert.That(restored.IsTerminal, Is.True);
            Assert.That(restored.StateFlags, Is.EqualTo(2u));

            // Pre-baseline cues (EventId <= cueWatermark) must be rejected on late-joiner.
            Assert.That(lateJoiner.TryApplyRemoteCue(cue), Is.False);

            // Overflow-safe cue acceptance near ulong.MaxValue and monotonic revision preventing uint.MaxValue lockout.
            var highProp = new RoomPropState("Prop/HighRev", 2u, RoomPropRole.Generic, revision: uint.MaxValue);
            Assert.That(host.TryPublishHostState(highProp, out RoomPropState firstPub), Is.True);
            Assert.That(firstPub.Revision, Is.EqualTo(1u));
            var nearMaxCue = new RoomCueEvent(2u, ulong.MaxValue, "Prop/HighRev", 0, "ping");
            Assert.That(client.TryApplyRemoteCue(nearMaxCue), Is.True);
        }
    }
}
