using System;
using System.Collections.Generic;
using System.Text;
using NUnit.Framework;
using ZeroEngine.Multiplayer.Protocol;
using ZeroEngine.Multiplayer.Recovery;
using ZeroEngine.Multiplayer.Session;

namespace ZeroEngine.Multiplayer.Tests
{
    public sealed class ProtocolAndSessionTests
    {
        [Test]
        public void MultiplayerHash_Utf8FnvAndSha256_AreDeterministicAndDistinguishUnicode()
        {
            ulong cn1 = MultiplayerHash.ComputeFnv1a64("联机测试A");
            ulong cn2 = MultiplayerHash.ComputeFnv1a64("联机测试B");
            Assert.That(cn1, Is.Not.EqualTo(cn2));
            Assert.That(cn1, Is.EqualTo(MultiplayerHash.ComputeFnv1a64(Encoding.UTF8.GetBytes("联机测试A"))));

            var b1 = new Fnv1a64Builder();
            b1.AddInt32(42);
            b1.AddString("room-1");
            b1.AddBool(true);
            var b2 = new Fnv1a64Builder();
            b2.AddInt32(42);
            b2.AddString("room-1");
            b2.AddBool(true);
            Assert.That(b1.Value, Is.EqualTo(b2.Value));

            string sha = MultiplayerHash.ComputeSha256Hex("hello");
            Assert.That(sha, Is.EqualTo("2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824"));
            Assert.That(MultiplayerHash.TryNormalizeSha256Hex(sha.ToUpperInvariant(), out string norm), Is.True);
            Assert.That(norm, Is.EqualTo(sha));
            Assert.That(MultiplayerHash.TryNormalizeSha256Hex("short", out _), Is.False);
        }

        [Test]
        public void StructuredHandshake_ValidatesCapabilitiesAndContentDomainsBidirectionally()
        {
            var server = new StructuredHandshakeDescriptor(
                protocolMajor: 2,
                protocolMinor: 1,
                gameBuild: "1.0.100",
                rulesetId: "coop.standard",
                recoverySchemaVersion: 1,
                requiredCapabilities: 0b0011ul,
                optionalCapabilities: 0b1100ul,
                contentFingerprints: new[]
                {
                    new ContentFingerprintEntry("ze.mods", "aaa", required: true),
                    new ContentFingerprintEntry("ze.cosmetics", "bbb", required: false)
                });

            var matchingClient = new StructuredHandshakeDescriptor(
                protocolMajor: 2,
                protocolMinor: 3,
                gameBuild: "1.0.101",
                rulesetId: "coop.standard",
                recoverySchemaVersion: 1,
                requiredCapabilities: 0b0001ul,
                optionalCapabilities: 0b0110ul,
                contentFingerprints: new[]
                {
                    new ContentFingerprintEntry("ze.mods", "aaa", required: true),
                    new ContentFingerprintEntry("ze.cosmetics", "different-optional", required: false)
                });

            HandshakeEvaluationResult ok = StructuredHandshakeEvaluator.Evaluate(matchingClient, server, HandshakePolicy.Default);
            Assert.That(ok.Accepted, Is.True);
            Assert.That(ok.NegotiatedOptionalCapabilities, Is.EqualTo(0b0110ul));

            // Strict build rejects skew.
            HandshakeEvaluationResult strictFail = StructuredHandshakeEvaluator.Evaluate(matchingClient, server, HandshakePolicy.StrictBuild);
            Assert.That(strictFail.Accepted, Is.False);
            Assert.That(strictFail.RejectionCode, Is.EqualTo(HandshakeRejectionCode.ProtocolMajorMismatch));

            // Missing required capability rejected.
            var missingCapClient = new StructuredHandshakeDescriptor(2, 1, "1.0.100", "coop.standard", 1, 0b0001ul, 0ul,
                new[] { new ContentFingerprintEntry("ze.mods", "aaa", required: true) });
            HandshakeEvaluationResult capFail = StructuredHandshakeEvaluator.Evaluate(missingCapClient, server, HandshakePolicy.Default);
            Assert.That(capFail.Accepted, Is.False);
            Assert.That(capFail.RejectionCode, Is.EqualTo(HandshakeRejectionCode.MissingRequiredCapability));
            Assert.That(capFail.MissingCapabilities, Is.EqualTo(0b0010ul));

            // Mismatched required mod domain rejected with domain reported.
            var modMismatchClient = new StructuredHandshakeDescriptor(2, 1, "1.0.100", "coop.standard", 1, 0b0011ul, 0ul,
                new[] { new ContentFingerprintEntry("ze.mods", "zzz", required: true) });
            HandshakeEvaluationResult modFail = StructuredHandshakeEvaluator.Evaluate(modMismatchClient, server, HandshakePolicy.Default);
            Assert.That(modFail.Accepted, Is.False);
            Assert.That(modFail.RejectionCode, Is.EqualTo(HandshakeRejectionCode.ContentFingerprintMismatch));
            Assert.That(modFail.MismatchDomain, Is.EqualTo("ze.mods"));
        }

        [Test]
        public void PresenceCapabilityNegotiator_AsymmetricRequiredAndOptionalAgreeIdenticallyOnBothEnds()
        {
            // Case A: Server Required + Client Optional (Pointer required by server, optional on client; Focus client-only).
            var serverA = new StructuredHandshakeDescriptor(
                1, 0, "1.0", "coop", 1,
                requiredCapabilities: (ulong)(PresenceCapabilities.V1 | PresenceCapabilities.Pointer),
                optionalCapabilities: (ulong)PresenceCapabilities.Chat);
            var clientA = new StructuredHandshakeDescriptor(
                1, 0, "1.0", "coop", 1,
                requiredCapabilities: (ulong)PresenceCapabilities.V1,
                optionalCapabilities: (ulong)(PresenceCapabilities.Pointer | PresenceCapabilities.Chat | PresenceCapabilities.Focus));

            HandshakeEvaluationResult evalA = StructuredHandshakeEvaluator.Evaluate(clientA, serverA, HandshakePolicy.Default);
            Assert.That(evalA.Accepted, Is.True);
            PresenceCapabilities serverEffectiveA = PresenceCapabilityNegotiator.ResolveEffective(
                (PresenceCapabilities)(serverA.RequiredCapabilities & (ulong)PresenceCapabilities.ReservedMask),
                evalA.NegotiatedOptionalCapabilities);
            PresenceCapabilities clientEffectiveA = PresenceCapabilityNegotiator.ResolveEffective(
                (PresenceCapabilities)(clientA.RequiredCapabilities & (ulong)PresenceCapabilities.ReservedMask),
                evalA.NegotiatedOptionalCapabilities);
            PresenceCapabilities expectedA = PresenceCapabilities.V1 | PresenceCapabilities.Pointer | PresenceCapabilities.Chat;
            Assert.That(serverEffectiveA, Is.EqualTo(expectedA));
            Assert.That(clientEffectiveA, Is.EqualTo(expectedA));

            // Case B: Server Optional + Client Required (Danmaku required by client, optional on server; Moderation server-only).
            var serverB = new StructuredHandshakeDescriptor(
                1, 0, "1.0", "coop", 1,
                requiredCapabilities: (ulong)PresenceCapabilities.V1,
                optionalCapabilities: (ulong)(PresenceCapabilities.Pointer | PresenceCapabilities.Danmaku | PresenceCapabilities.Moderation));
            var clientB = new StructuredHandshakeDescriptor(
                1, 0, "1.0", "coop", 1,
                requiredCapabilities: (ulong)(PresenceCapabilities.V1 | PresenceCapabilities.Danmaku),
                optionalCapabilities: (ulong)PresenceCapabilities.Pointer);

            HandshakeEvaluationResult evalB = StructuredHandshakeEvaluator.Evaluate(clientB, serverB, HandshakePolicy.Default);
            Assert.That(evalB.Accepted, Is.True);
            PresenceCapabilities serverEffectiveB = PresenceCapabilityNegotiator.ResolveEffective(
                (PresenceCapabilities)(serverB.RequiredCapabilities & (ulong)PresenceCapabilities.ReservedMask),
                evalB.NegotiatedOptionalCapabilities);
            PresenceCapabilities clientEffectiveB = PresenceCapabilityNegotiator.ResolveEffective(
                (PresenceCapabilities)(clientB.RequiredCapabilities & (ulong)PresenceCapabilities.ReservedMask),
                evalB.NegotiatedOptionalCapabilities);
            PresenceCapabilities expectedB = PresenceCapabilities.V1 | PresenceCapabilities.Pointer | PresenceCapabilities.Danmaku;
            Assert.That(serverEffectiveB, Is.EqualTo(expectedB));
            Assert.That(clientEffectiveB, Is.EqualTo(expectedB));
        }

        [Test]
        public void AuthenticatedSeatRegistry_IsFailClosedAndSupportsGraceReconnectReuse()
        {
            var registry = new AuthenticatedSeatRegistry(maxSeats: 2, initialEpoch: 1u);

            Assert.That(registry.TryBindSeat(10, new PlatformUserId("steam-host"), "host", true, out SeatRecord hostSeat, out _), Is.True);
            Assert.That(hostSeat.SeatIndex, Is.EqualTo(0));
            Assert.That(registry.TryBindSeat(20, new PlatformUserId("steam-guest"), "guest", false, out SeatRecord guestSeat, out _), Is.True);
            Assert.That(guestSeat.SeatIndex, Is.EqualTo(1));

            // Never guess a seat for an unbound connection even in a 2-player session.
            Assert.That(registry.TryResolveByConnection(999, out _), Is.False);

            // Disconnect guest with grace window -> same user reclaims seat 1 on new connection 30.
            Assert.That(registry.TryMarkDisconnected(20, nowSeconds: 100d, allowGraceReuse: true, out SeatRecord dc), Is.True);
            Assert.That(dc.Status, Is.EqualTo(SeatLifecycleStatus.DisconnectedGrace));
            Assert.That(registry.TryResolveByConnection(20, out _), Is.False);

            Assert.That(registry.TryBindSeat(30, new PlatformUserId("steam-guest"), "guest", false, out SeatRecord rejoined, out _), Is.True);
            Assert.That(rejoined.SeatIndex, Is.EqualTo(1));
            Assert.That(rejoined.ConnectionId, Is.EqualTo(30));

            // Expire grace window when disconnected too long.
            Assert.That(registry.TryMarkDisconnected(30, nowSeconds: 200d, allowGraceReuse: true, out _), Is.True);
            var expired = new List<SeatRecord>();
            Assert.That(registry.SweepExpiredGraceSeats(215d, graceWindowSeconds: 20d, expired), Is.EqualTo(0));
            Assert.That(registry.SweepExpiredGraceSeats(225d, graceWindowSeconds: 20d, expired), Is.EqualTo(1));
            Assert.That(expired[0].SeatIndex, Is.EqualTo(1));
            Assert.That(expired[0].Status, Is.EqualTo(SeatLifecycleStatus.Abandoned));
        }

        [Test]
        public void RoomTransitionSessionController_HandlesConsensusTimeoutDisconnectAndCommitLock()
        {
            var ctrl = new RoomTransitionSessionController(maxPlayers: 4, maxChoices: 4);
            var players = new[] { "p1", "p2" };

            Assert.That(ctrl.TryBeginChoiceStep(1ul, 0, players), Is.True);
            Assert.That(ctrl.TrySubmitChoice(1ul, 0, "p1", 1u, 2, 3, out bool c1, out _), Is.True);
            Assert.That(c1, Is.False);
            Assert.That(ctrl.TrySubmitChoice(1ul, 0, "p2", 1u, 2, 3, out bool c2, out int chosen), Is.True);
            Assert.That(c2, Is.True);
            Assert.That(chosen, Is.EqualTo(2));

            var id1 = new RoomTransitionIdentity(new SessionId("sess-1"), 1u, "tr-1", 10ul);
            var prop1 = new RoomTransitionProposal(id1, "Room_Boss", 777ul, chosen);
            Assert.That(ctrl.TryBeginPrepare(prop1, players, nowSeconds: 10d, prepareTimeoutSeconds: 5d, out _), Is.True);

            // Timeout aborts cleanly without deadlock.
            Assert.That(ctrl.Tick(14.9d, out _), Is.False);
            Assert.That(ctrl.Tick(15.0d, out RoomTransitionAbortReason reason), Is.True);
            Assert.That(reason, Is.EqualTo(RoomTransitionAbortReason.PrepareTimeout));
            Assert.That(ctrl.Phase, Is.EqualTo(RoomTransitionPhase.Failed));

            // Second attempt: p1 acks, p2 disconnects -> p1 alone can proceed to checkpoint & commit.
            var id2 = new RoomTransitionIdentity(new SessionId("sess-1"), 1u, "tr-2", 11ul);
            var prop2 = new RoomTransitionProposal(id2, "Room_Boss", 778ul, chosen);
            Assert.That(ctrl.TryBeginPrepare(prop2, players, nowSeconds: 20d, prepareTimeoutSeconds: 5d, out _), Is.True);
            Assert.That(ctrl.TryAcknowledgePrepare(1u, "tr-2", "p1", out _), Is.True);
            Assert.That(ctrl.TryHandlePlayerDisconnected(1u, "tr-2", "p2", out bool canWrite, out bool allDc, out _), Is.True);
            Assert.That(canWrite, Is.True);
            Assert.That(allDc, Is.False);
            Assert.That(ctrl.TryBeginCheckpoint(1u, "tr-2", out _), Is.True);
            Assert.That(ctrl.TryMarkCheckpointWritten(1u, "tr-2", 11ul, out _), Is.True);
            Assert.That(ctrl.TryCommit(1u, "tr-2", 11ul, out _), Is.True);

            // Committed transition cannot be aborted.
            Assert.That(ctrl.TryAbort(RoomTransitionAbortReason.HostCancelled), Is.False);
            Assert.That(ctrl.Phase, Is.EqualTo(RoomTransitionPhase.Committed));
        }

        [Test]
        public void CoopSessionPauseController_StacksReasonsAndRejectsNonHost()
        {
            var pause = new CoopSessionPauseController(new SessionId("sess-1"), 1u);
            Assert.That(pause.TryAcquireHostPauseReason("menu", out SessionPauseState s1), Is.True);
            Assert.That(s1.IsPaused, Is.True);
            Assert.That(pause.TryAcquireHostPauseReason("recovery", out _), Is.False); // already paused
            Assert.That(pause.TryReleaseHostPauseReason("menu", out _), Is.False); // recovery still held
            Assert.That(pause.IsPaused, Is.True);
            Assert.That(pause.TryReleaseHostPauseReason("recovery", out SessionPauseState s2), Is.True);
            Assert.That(s2.IsPaused, Is.False);

            var clientMirror = new CoopSessionPauseController(new SessionId("sess-1"), 1u);
            Assert.That(clientMirror.TryApplyRemote(s1, senderIsHost: false, out SessionPauseError err), Is.False);
            Assert.That(err, Is.EqualTo(SessionPauseError.NotHost));
            Assert.That(clientMirror.TryApplyRemote(s1, senderIsHost: true, out _), Is.True);
            Assert.That(clientMirror.IsPaused, Is.True);
        }

        [Test]
        public void RateLimitedSnapshotPump_ThrottlesBytesAndReassemblesPayload()
        {
            byte[] payload = new byte[10 * 1024];
            for (int i = 0; i < payload.Length; i++)
                payload[i] = (byte)(i * 31 & 0xFF);

            var pkg = RecoverySnapshotPackage.Create(
                new SessionId("sess-1"),
                stateEpoch: 2u,
                snapshotId: new RecoverySnapshotId("snap-1"),
                playerId: "p2",
                seatIndex: 1,
                snapshotSequence: 5ul,
                barrierSequence: 4ul,
                payload: payload,
                chunkSize: 2048);

            // 4 KiB/s policy -> 0.5s delta allows 2 KiB (1 chunk), not all 5 chunks in one burst!
            var pump = new RateLimitedSnapshotPump(new SnapshotPumpPolicy(maxBytesPerSecond: 4096, maxConcurrentTransfers: 2));
            Assert.That(pump.TryEnqueue(10, pkg), Is.True);

            RecoverySnapshotAssembler assembler = null;
            bool completed = false;
            SnapshotPumpProgress p1 = pump.Pump(
                0.5d,
                (connId, m) => assembler = new RecoverySnapshotAssembler(m),
                (connId, c) => Assert.That(assembler.TryAddChunk(c, out _), Is.True),
                (connId, m) => completed = true);

            Assert.That(p1.ManifestsSent, Is.EqualTo(1));
            Assert.That(p1.ChunksSent, Is.EqualTo(1));
            Assert.That(p1.CompletionsSent, Is.EqualTo(0));
            Assert.That(completed, Is.False);

            // Pump remaining budget until complete.
            for (int step = 0; step < 10 && !completed; step++)
            {
                pump.Pump(
                    0.5d,
                    (connId, m) => Assert.Fail("Manifest should only be sent once."),
                    (connId, c) => Assert.That(assembler.TryAddChunk(c, out _), Is.True),
                    (connId, m) => completed = true);
            }

            Assert.That(completed, Is.True);
            Assert.That(pump.ActiveTransferCount, Is.EqualTo(0));
            Assert.That(assembler.TryBuild(out byte[] rebuilt, out RecoverySnapshotAssemblyError err), Is.True);
            Assert.That(err, Is.EqualTo(RecoverySnapshotAssemblyError.None));
            Assert.That(rebuilt, Is.EqualTo(payload));
        }
    }
}
