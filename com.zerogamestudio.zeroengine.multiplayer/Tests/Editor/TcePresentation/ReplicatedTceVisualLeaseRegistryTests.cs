#if ZE_MULTIPLAYER_HAS_TCE_PRESENTATION
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Multiplayer.Replication;
using ZeroEngine.Multiplayer.TcePresentation;
using ZeroEngine.TCE.Presentation;

namespace ZeroEngine.Multiplayer.Tests.TcePresentation
{
    public sealed class ReplicatedTceVisualLeaseRegistryTests
    {
        [Test]
        public void Registry_MaintainsConcurrentLeasesIndependently_AndDeduplicatesUnchangedEncodes()
        {
            var registry = new ReplicatedTceVisualLeaseRegistry(maxConcurrentLeases: 16);
            var actorEntity = new NetworkEntityKey(new NetEntityId(100ul), 1u);

            var auraFrameA = new TceVisualFrame { Velocity = new Vector3(1f, 0f, 0f), Trails = new[] { true } };
            var auraFrameB = new TceVisualFrame { Velocity = new Vector3(-2f, 4f, 0f), Trails = new[] { false, true } };

            Assert.That(registry.TryEncodeIfChanged(10u, auraFrameA, out byte[] payloadA1, out bool changedA1), Is.True);
            Assert.That(changedA1, Is.True);
            Assert.That(registry.TryEncodeIfChanged(10u, auraFrameA, out byte[] payloadA2, out bool changedA2), Is.True);
            Assert.That(changedA2, Is.False);
            Assert.That(payloadA2, Is.SameAs(payloadA1));

            Assert.That(registry.TryEncodeIfChanged(20u, auraFrameB, out byte[] payloadB, out bool changedB), Is.True);
            Assert.That(changedB, Is.True);

            // Same actorEntity running two concurrent TCE leases (10 and 20) must not clobber each other.
            Assert.That(registry.TryAcceptEncoded(10u, actorEntity, epoch: 2u, eventId: 1u, revision: 1u,
                payloadA1, MirrorStateChange.Update, out TceVisualFrame decodedA, out var rejectA), Is.True);
            Assert.That(rejectA, Is.EqualTo(ReplicatedTceFrameRejectReason.None));

            Assert.That(registry.TryAcceptEncoded(20u, actorEntity, epoch: 2u, eventId: 1u, revision: 1u,
                payloadB, MirrorStateChange.Update, out TceVisualFrame decodedB, out var rejectB), Is.True);
            Assert.That(rejectB, Is.EqualTo(ReplicatedTceFrameRejectReason.None));

            Assert.That(registry.ActiveLeaseCount, Is.EqualTo(2));
            Assert.That(registry.TryGetActive(10u, out var sampleA), Is.True);
            Assert.That(registry.TryGetActive(20u, out var sampleB), Is.True);
            Assert.That(sampleA.Frame.Velocity.x, Is.EqualTo(1f).Within(0.001f));
            Assert.That(sampleB.Frame.Velocity.x, Is.EqualTo(-2f).Within(0.001f));

            // Closing lease 10 removes only lease 10; lease 20 remains active.
            Assert.That(registry.TryAcceptEncoded(10u, actorEntity, epoch: 2u, eventId: 2u, revision: 2u,
                payloadA1, MirrorStateChange.Close, out _, out _), Is.True);
            Assert.That(registry.ActiveLeaseCount, Is.EqualTo(1));
            Assert.That(registry.TryGetActive(10u, out _), Is.False);
            Assert.That(registry.TryGetActive(20u, out _), Is.True);

            // Stale epoch is rejected; newer epoch resets registry cleanly.
            Assert.That(registry.TryAcceptEncoded(20u, actorEntity, epoch: 1u, eventId: 3u, revision: 2u,
                payloadB, MirrorStateChange.Update, out _, out var staleReject), Is.False);
            Assert.That(staleReject, Is.EqualTo(ReplicatedTceFrameRejectReason.StaleEpoch));
        }
    }
}
#endif
