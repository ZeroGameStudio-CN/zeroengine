using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using ZeroEngine.Multiplayer.Recovery;

namespace ZeroEngine.Multiplayer.Tests.Recovery
{
    public sealed class OrderedRecoveryPipelineTests
    {
        private sealed class FakeParticipant : IRecoverySnapshotParticipant
        {
            private readonly List<string> _restoreLog;
            private readonly Func<RecoverySectionEnvelope, RecoveryStageResult> _onRestore;

            public FakeParticipant(
                string sectionId,
                RecoveryPipelineStage stage,
                int orderInStage,
                List<string> restoreLog,
                bool isRequired = true,
                Func<RecoverySectionEnvelope, RecoveryStageResult> onRestore = null)
            {
                SectionId = sectionId;
                Stage = stage;
                OrderInStage = orderInStage;
                IsRequired = isRequired;
                _restoreLog = restoreLog;
                _onRestore = onRestore;
            }

            public string SectionId { get; }
            public RecoveryPipelineStage Stage { get; }
            public int OrderInStage { get; }
            public int SchemaVersion => 1;
            public bool IsRequired { get; }

            public byte[] CaptureSection(RecoveryPipelineContext context) =>
                Encoding.UTF8.GetBytes($"{SectionId}:{context.StateEpoch}:{context.SeatIndex}");

            public Task<RecoveryStageResult> RestoreSectionAsync(
                RecoveryPipelineContext context,
                RecoverySectionEnvelope envelope,
                CancellationToken cancellationToken)
            {
                _restoreLog.Add(SectionId);
                RecoveryStageResult result = _onRestore != null
                    ? _onRestore(envelope)
                    : RecoveryStageResult.Ok();
                return Task.FromResult(result);
            }
        }

        [Test]
        public async Task OrderedRecoveryPipeline_EnforcesStrictStageBarriersEvenWhenRegisteredOutOfOrder()
        {
            var hostPipeline = new OrderedRecoveryPipeline();
            var clientPipeline = new OrderedRecoveryPipeline();
            var restoreOrder = new List<string>();

            // Register deliberately out of order to prove Stage 0 ALWAYS runs before Stage 1, 2, 3, 4.
            var participants = new[]
            {
                new FakeParticipant("player.state", RecoveryPipelineStage.PlayerState, 0, restoreOrder),
                new FakeParticipant("room.commit", RecoveryPipelineStage.RoomCommit, 0, restoreOrder),
                new FakeParticipant("catchup.cues", RecoveryPipelineStage.PostRestoreCatchup, 0, restoreOrder),
                new FakeParticipant("room.shop", RecoveryPipelineStage.RoomStateBaseline, 1, restoreOrder),
                new FakeParticipant("room.props", RecoveryPipelineStage.RoomStateBaseline, 0, restoreOrder),
                new FakeParticipant("session.route", RecoveryPipelineStage.SessionMetaAndRoute, 0, restoreOrder)
            };

            foreach (FakeParticipant p in participants)
            {
                hostPipeline.RegisterParticipant(p);
                clientPipeline.RegisterParticipant(p);
            }

            var ctx = new RecoveryPipelineContext(new SessionId("sess-rec"), 3u, "player-2", seatIndex: 1, barrierSequence: 9ul);
            byte[] encoded = hostPipeline.CaptureEncodedBundle(ctx);

            OrderedRecoveryResult result = await clientPipeline.RestoreEncodedBundleAsync(ctx, encoded);
            Assert.That(result.Succeeded, Is.True);
            Assert.That(restoreOrder, Is.EqualTo(new[]
            {
                "session.route",
                "room.commit",
                "room.props",
                "room.shop",
                "player.state",
                "catchup.cues"
            }));

            // Corrupting a byte triggers SHA-256 fail-closed rejection.
            encoded[encoded.Length - 1] ^= 0xFF;
            OrderedRecoveryResult corrupt = await clientPipeline.RestoreEncodedBundleAsync(ctx, encoded);
            Assert.That(corrupt.Succeeded, Is.False);
            Assert.That(corrupt.Error, Is.EqualTo("recovery_codec.checksum_mismatch"));
        }

        [Test]
        public async Task OrderedRecoveryPipeline_AbortsImmediatelyWhenStage0FailsBeforeStage1Runs()
        {
            var restoreOrder = new List<string>();
            var pipeline = new OrderedRecoveryPipeline();
            pipeline.RegisterParticipant(new FakeParticipant(
                "session.route",
                RecoveryPipelineStage.SessionMetaAndRoute,
                0,
                restoreOrder,
                onRestore: _ => RecoveryStageResult.Fail("route_sync_failed")));
            pipeline.RegisterParticipant(new FakeParticipant(
                "room.commit",
                RecoveryPipelineStage.RoomCommit,
                0,
                restoreOrder));

            var ctx = new RecoveryPipelineContext(new SessionId("sess-rec"), 1u, "player-2", 1, 1ul);
            byte[] bundle = pipeline.CaptureEncodedBundle(ctx);

            OrderedRecoveryResult result = await pipeline.RestoreEncodedBundleAsync(ctx, bundle);
            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.FailedStage, Is.EqualTo(RecoveryPipelineStage.SessionMetaAndRoute));
            Assert.That(result.FailedSectionId, Is.EqualTo("session.route"));
            Assert.That(restoreOrder, Is.EqualTo(new[] { "session.route" }));
        }

        private sealed class BadRoomParticipant : IRoomStateSnapshotParticipant
        {
            public string SectionId => "bad.room";
            public RecoveryPipelineStage Stage => RecoveryPipelineStage.PlayerState;
            public int OrderInStage => 0;
            public int SchemaVersion => 1;
            public bool IsRequired => true;
            public byte[] CaptureSection(RecoveryPipelineContext context) => Array.Empty<byte>();
            public Task<RecoveryStageResult> RestoreSectionAsync(RecoveryPipelineContext context, RecoverySectionEnvelope envelope, CancellationToken ct) =>
                Task.FromResult(RecoveryStageResult.Ok());
        }

        [Test]
        public async Task OrderedRecoveryPipeline_PreValidatesBeforeStage0_EnforcesRoomStage_AndRejectsWhitespaceDuplicates()
        {
            var restoreOrder = new List<string>();
            var pipeline = new OrderedRecoveryPipeline();
            pipeline.RegisterParticipant(new FakeParticipant("route", RecoveryPipelineStage.SessionMetaAndRoute, 0, restoreOrder));
            pipeline.RegisterParticipant(new FakeParticipant("room", RecoveryPipelineStage.RoomCommit, 0, restoreOrder));
            pipeline.RegisterParticipant(new FakeParticipant("props", RecoveryPipelineStage.RoomStateBaseline, 0, restoreOrder));

            // IRoomStateSnapshotParticipant with non-RoomStateBaseline stage is rejected at registration.
            Assert.Throws<ArgumentException>(() => pipeline.RegisterParticipant(new BadRoomParticipant()));

            // Missing required Stage 2 section must fail BEFORE Stage 0/1 execute.
            var ctx = new RecoveryPipelineContext(new SessionId("sess-pre"), 1u, "p1", 0, 1ul);
            var incomplete = new[]
            {
                new RecoverySectionEnvelope("route", RecoveryPipelineStage.SessionMetaAndRoute, 1, new byte[] { 1 }),
                new RecoverySectionEnvelope("room", RecoveryPipelineStage.RoomCommit, 1, new byte[] { 2 })
            };
            OrderedRecoveryResult res = await pipeline.RestoreSectionsAsync(ctx, incomplete);
            Assert.That(res.Succeeded, Is.False);
            Assert.That(restoreOrder, Is.Empty);

            // Stage mismatch in Stage 2 also fails BEFORE Stage 0/1 execute.
            var mismatched = new[]
            {
                new RecoverySectionEnvelope("route", RecoveryPipelineStage.SessionMetaAndRoute, 1, new byte[] { 1 }),
                new RecoverySectionEnvelope("room", RecoveryPipelineStage.RoomCommit, 1, new byte[] { 2 }),
                new RecoverySectionEnvelope("props", RecoveryPipelineStage.PlayerState, 1, new byte[] { 3 })
            };
            OrderedRecoveryResult res2 = await pipeline.RestoreSectionsAsync(ctx, mismatched);
            Assert.That(res2.Succeeded, Is.False);
            Assert.That(restoreOrder, Is.Empty);

            // Codec must reject whitespace-padded duplicate section IDs ("props" vs " props ").
            byte[] craftedBody;
            using (var ms = new System.IO.MemoryStream())
            using (var w = new System.IO.BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
            {
                w.Write(RecoverySectionEnvelopeCodec.Magic);
                w.Write(RecoverySectionEnvelopeCodec.FormatVersion);
                w.Write((ushort)2);
                foreach (string rawId in new[] { "props", " props " })
                {
                    byte[] idBytes = Encoding.UTF8.GetBytes(rawId);
                    w.Write((ushort)idBytes.Length);
                    w.Write(idBytes);
                    w.Write((byte)RecoveryPipelineStage.RoomStateBaseline);
                    w.Write((byte)1);
                    w.Write(1);
                    w.Write(0);
                }
                w.Flush();
                craftedBody = ms.ToArray();
            }
            byte[] crafted = new byte[craftedBody.Length + 32];
            Buffer.BlockCopy(craftedBody, 0, crafted, 0, craftedBody.Length);
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] digest = sha.ComputeHash(craftedBody);
                Buffer.BlockCopy(digest, 0, crafted, craftedBody.Length, 32);
            }

            Assert.That(RecoverySectionEnvelopeCodec.TryDecode(crafted, out _, out string dupErr), Is.False);
            Assert.That(dupErr, Is.EqualTo("recovery_codec.duplicate_section:props"));
        }
    }
}
