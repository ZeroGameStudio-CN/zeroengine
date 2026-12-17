#if ZE_MULTIPLAYER_HAS_TCE_PRESENTATION
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Multiplayer.Replication;
using ZeroEngine.Multiplayer.TcePresentation;
using ZeroEngine.TCE.Presentation;

namespace ZeroEngine.Multiplayer.Tests.TcePresentation
{
    public sealed class ReplicatedTceVisualChannelTests
    {
        [Test]
        public void Channel_RoundTripsValidFrameAndRejectsDuplicatesAndStaleEpochs()
        {
            var channel = new ReplicatedTceVisualChannel();
            var entity = new NetworkEntityKey(new NetEntityId(42ul), 1u);
            var frame = new TceVisualFrame
            {
                Velocity = new Vector3(3f, -1f, 0f),
                Trails = new[] { true, false }
            };

            Assert.That(ReplicatedTceVisualChannel.TryEncodeFrame(frame, out byte[] payload), Is.True);
            Assert.That(channel.TryAcceptEncoded(
                entity, epoch: 2u, eventId: 10u, revision: 1u, payload, MirrorStateChange.Update,
                out TceVisualFrame decoded, out ReplicatedTceFrameRejectReason reject), Is.True);
            Assert.That(reject, Is.EqualTo(ReplicatedTceFrameRejectReason.None));
            Assert.That(decoded.Velocity.x, Is.EqualTo(3f).Within(0.001f));
            Assert.That(channel.HasActiveVisual, Is.True);

            Assert.That(channel.TryAcceptEncoded(
                entity, epoch: 2u, eventId: 10u, revision: 2u, payload, MirrorStateChange.Update,
                out _, out reject), Is.False);
            Assert.That(reject, Is.EqualTo(ReplicatedTceFrameRejectReason.DuplicateEvent));

            Assert.That(channel.TryAcceptEncoded(
                entity, epoch: 1u, eventId: 11u, revision: 2u, payload, MirrorStateChange.Update,
                out _, out reject), Is.False);
            Assert.That(reject, Is.EqualTo(ReplicatedTceFrameRejectReason.StaleEpoch));

            Assert.That(channel.TryAcceptEncoded(
                entity, epoch: 2u, eventId: 12u, revision: 3u, new byte[] { 99, 1 }, MirrorStateChange.Update,
                out _, out reject), Is.False);
            Assert.That(reject, Is.EqualTo(ReplicatedTceFrameRejectReason.DecodeFailed));
        }
    }
}
#endif
