#if UNITY_INCLUDE_TESTS && ZEROENGINE_MULTIPLAYER_FISHNET
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FishNet.Connection;
using FishNet.Managing;
using FishNet.Managing.Client;
using FishNet.Managing.Server;
using FishNet.Managing.Transporting;
using FishNet.Transporting;
using FishNet.Transporting.Tugboat;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Multiplayer.FishNet;
using ZeroEngine.Multiplayer.Presence;
using ZeroEngine.Multiplayer.Protocol;
using ZeroEngine.Multiplayer.Session;
using Object = UnityEngine.Object;

namespace ZeroEngine.Multiplayer.Tests.FishNet
{
    public sealed class FishNetPresenceChannelTests
    {
        [Test]
        public void PresenceWireCodec_PoseBatchRoundTripAndPreDecodeMtuBounds()
        {
            var s1 = new PointerPoseSample(1u, 0, 10ul, 2u, PointerCoordinateSpace.NormalizedContentRect, PointerInputSourceKind.Mouse, 1000, 2000, 0, 42u, 1u);
            var s2 = new PointerPoseSample(2u, 31, 99ul, 2u, PointerCoordinateSpace.World3D, PointerInputSourceKind.Touch, 65000, 12345, 54321, 0u, 7u);
            var batch = new PointerPoseBatch(new SessionId("sess-1"), 3u, 2u, 72, new[] { s1, s2 });

            PointerPoseBatchWireBroadcast wire = PresenceWireCodec.EncodePoseBatch(in batch);
            Assert.That(wire.PackedPoses.Length, Is.EqualTo(2 * PresenceWireCodec.PoseEntryWireBytes));
            Assert.That(wire.PackedPoses.Length, Is.LessThanOrEqualTo(PointerPresenceConstants.MaxMtuBatchBytes));

            Assert.That(PresenceWireCodec.TryDecodePoseBatch(in wire, out PointerPoseBatch decoded), Is.True);
            Assert.That(decoded.SessionId, Is.EqualTo(batch.SessionId));
            Assert.That(decoded.StateEpoch, Is.EqualTo(3u));
            Assert.That(decoded.GateGeneration, Is.EqualTo(2u));
            Assert.That(decoded.Samples.Count, Is.EqualTo(2));
            Assert.That(decoded.Samples[0], Is.EqualTo(s1));
            Assert.That(decoded.Samples[1], Is.EqualTo(s2));

            // Pre-decode rejects oversized (> 1024B) or misaligned buffers.
            var oversized = wire;
            oversized.PackedPoses = new byte[PointerPresenceConstants.MaxMtuBatchBytes + PresenceWireCodec.PoseEntryWireBytes];
            Assert.That(PresenceWireCodec.TryDecodePoseBatch(in oversized, out _), Is.False);

            var misaligned = wire;
            misaligned.PackedPoses = new byte[15];
            Assert.That(PresenceWireCodec.TryDecodePoseBatch(in misaligned, out _), Is.False);

            // ListenHost / origin suppression helper: 1-seat batch for self is skipped; multi-seat or Dedicated (-1) relayed.
            var selfOnlyBatch = new PointerPoseBatch(new SessionId("sess-1"), 3u, 2u, 44, new[] { s1 });
            Assert.That(PresenceWireCodec.ShouldRelayPoseBatchToSeat(in selfOnlyBatch, recipientSeatIndex: 0), Is.False);
            Assert.That(PresenceWireCodec.ShouldRelayPoseBatchToSeat(in selfOnlyBatch, recipientSeatIndex: 1), Is.True);
            Assert.That(PresenceWireCodec.ShouldRelayPoseBatchToSeat(in selfOnlyBatch, recipientSeatIndex: -1), Is.True);
        }

        [Test]
        public void PresenceWireCodec_BaselinesAndChatEnvelopeRoundTripAndValidateBounds()
        {
            var bounds = PointerWorldBounds.Create3D(-100f, 100f, -50f, 50f, -20f, 20f, mapVersion: 5u);
            var pose = new PointerPoseSample(12u, 2, 5ul, 4u, PointerCoordinateSpace.World3D, PointerInputSourceKind.GamepadFocus, 10, 20, 30, 9u, 5u);
            var entry = new PointerBaselineEntry(2, 5ul, 4u, 12u, isHidden: false, hasPose: true, pose, styleVersion: 3u, styleKey: "cursor_gold");
            var baseline = new PointerBaselineSnapshot(new SessionId("sess-b"), 2u, true, 4u, bounds, new[] { entry });

            PointerBaselineWireBroadcast wireBaseline = PresenceWireCodec.EncodePointerBaseline(in baseline);
            Assert.That(PresenceWireCodec.TryDecodePointerBaseline(in wireBaseline, out PointerBaselineSnapshot decodedBaseline), Is.True);
            Assert.That(decodedBaseline.Entries.Count, Is.EqualTo(1));
            Assert.That(decodedBaseline.Entries[0], Is.EqualTo(entry));
            Assert.That(decodedBaseline.WorldBounds, Is.EqualTo(bounds));

            // Focus baseline round-trip.
            var link = new SeatFocusLink(1, 10ul, 2, 20ul, 2u, 7u);
            var focusBaseline = new SeatFocusBaselineSnapshot(new SessionId("sess-b"), 2u, 7u, new[] { link });
            SeatFocusBaselineWireBroadcast wireFocus = PresenceWireCodec.EncodeFocusBaseline(in focusBaseline);
            Assert.That(PresenceWireCodec.TryDecodeFocusBaseline(in wireFocus, out SeatFocusBaselineSnapshot decodedFocus), Is.True);
            Assert.That(decodedFocus.Links.Count, Is.EqualTo(1));
            Assert.That(decodedFocus.Links[0], Is.EqualTo(link));

            // Single authoritative Chat+Danmaku envelope round-trip.
            var env = new ChatEnvelope(42ul, 2u, 1, "Alice", ChatChannelKind.Room, ChatMessageKind.FreeText, "Hello!", new[] { "a1" }, 0, ChatDeliveryFlags.MirrorToDanmaku, 123456L, -1);
            ChatEnvelopeWireBroadcast wireChat = PresenceWireCodec.EncodeChatEnvelope(in env);
            Assert.That(PresenceWireCodec.TryDecodeChatEnvelope(in wireChat, out ChatEnvelope decodedEnv), Is.True);
            Assert.That(decodedEnv, Is.EqualTo(env));
            Assert.That(decodedEnv.ShouldMirrorToDanmaku, Is.True);

            // Oversized inbound ChatSendWireBroadcast rejected before allocation/routing.
            var badSend = new ChatSendWireBroadcast
            {
                ChannelKind = (byte)ChatChannelKind.Room,
                MessageKind = (byte)ChatMessageKind.FreeText,
                ContentOrKey = new string('x', PresenceWireCodec.MaxInboundTextChars + 1)
            };
            Assert.That(PresenceWireCodec.TryDecodeChatSendRequest(in badSend, out _), Is.False);
        }

        [Test]
        public void PresenceCapabilityGatingAndHandshakeGuard_RejectKickedOrDisbandedAndIsolateLegacyPeers()
        {
            // Legacy 0.17 peer (None) receives ZERO presence broadcasts.
            Assert.That(PresenceWireCodec.ShouldSendToPeer(PresenceCapabilities.None, PresenceCapabilities.Pointer), Is.False);
            Assert.That(PresenceWireCodec.ShouldSendToPeer(PresenceCapabilities.None, PresenceCapabilities.Chat), Is.False);
            Assert.That(PresenceWireCodec.ShouldSendToPeer(PresenceCapabilities.Pointer, PresenceCapabilities.Pointer), Is.False); // missing V1!
            Assert.That(PresenceWireCodec.ShouldSendToPeer(PresenceCapabilities.V1 | PresenceCapabilities.Pointer, PresenceCapabilities.Pointer), Is.True);
            Assert.That(PresenceWireCodec.ShouldSendToPeer(PresenceCapabilities.V1 | PresenceCapabilities.Pointer, PresenceCapabilities.Chat), Is.False);

            // StructuredProtocolCompatibilityValidator preserves mutually-required presence capabilities.
            var validator = new StructuredProtocolCompatibilityValidator(HandshakePolicy.Default);
            ulong req = (ulong)(PresenceCapabilities.V1 | PresenceCapabilities.Moderation);
            var server = new StructuredHandshakeDescriptor(1, 0, "1.0", "coop", 1, req, (ulong)PresenceCapabilities.Pointer);
            var client = new StructuredHandshakeDescriptor(1, 0, "1.0", "coop", 1, req, (ulong)(PresenceCapabilities.Pointer | PresenceCapabilities.Chat));
            Assert.That(validator.Validate(client, server), Is.EqualTo(0));
            PresenceCapabilities effective = validator.ResolveEffectivePresenceCapabilities(server);
            Assert.That(PresenceWireCodec.ShouldSendToPeer(effective, PresenceCapabilities.Moderation), Is.True);
            Assert.That(PresenceWireCodec.ShouldSendToPeer(effective, PresenceCapabilities.Pointer), Is.True);
            Assert.That(PresenceWireCodec.ShouldSendToPeer(effective, PresenceCapabilities.Chat), Is.False);

            // HostKickedPeerGuard wired through ProtocolHandshakeAuthenticator helper surfaces KickedByHost / RoomDisbanded.
            var guard = new HostKickedPeerGuard();
            var session = new SessionId("sess-auth");
            guard.BeginSession(session, new PlatformUserId("host-1"));
            Assert.That(guard.TryBlockUser(session, new PlatformUserId("kicked-peer"), out _), Is.True);

            Assert.That(ProtocolHandshakeAuthenticator.EvaluateGuardAdmission(guard, new PlatformUserId("guest-ok"), out byte okCode), Is.True);
            Assert.That(okCode, Is.EqualTo(0));

            Assert.That(ProtocolHandshakeAuthenticator.EvaluateGuardAdmission(guard, new PlatformUserId("kicked-peer"), out byte kickCode), Is.False);
            Assert.That(kickCode, Is.EqualTo((byte)HandshakeRejectionCode.KickedByHost));
            Assert.That(ProtocolHandshakeAuthenticator.MapRejectionToErrorCode(kickCode), Is.EqualTo(MultiplayerErrorCode.KickedByHost));

            guard.MarkSessionDisbanded(session);
            Assert.That(ProtocolHandshakeAuthenticator.EvaluateGuardAdmission(guard, new PlatformUserId("guest-ok"), out byte disbandCode), Is.False);
            Assert.That(disbandCode, Is.EqualTo((byte)HandshakeRejectionCode.RoomDisbanded));
            Assert.That(ProtocolHandshakeAuthenticator.MapRejectionToErrorCode(disbandCode), Is.EqualTo(MultiplayerErrorCode.RoomDisbanded));
        }

        [Test]
        public void PresenceSupportBundleExtensions_BuildsValidRedactedFieldsWithoutThrowing()
        {
            var diag = new PresenceDiagnostics();
            diag.RecordPointerPoseAccepted();
            diag.RecordPointerRateLimitDrop();
            diag.RecordChatModerationTimeout();
            diag.SetActiveFocusLinks(2);

            PresenceDiagnosticsSnapshot snap = diag.CaptureSnapshot();
            IReadOnlyList<SessionSupportField> fields = PresenceSupportBundleExtensions.BuildFields(
                in snap,
                PresenceCapabilities.V1 | PresenceCapabilities.Pointer | PresenceCapabilities.Chat,
                SessionEndReason.KickedByHost,
                SessionTopology.DedicatedServer,
                botCount: 2,
                avatarCachePeakBytes: 65536L,
                avatarCacheEntries: 4);

            // 7 summary fields (including terminal end reason) + 24 redacted diagnostics counters = 31 fields,
            // every one validated by SessionSupportField's IsSafeName + MustHash guards.
            Assert.That(fields.Count, Is.EqualTo(31));

            // Omitting terminalEndReason yields 30 fields cleanly.
            IReadOnlyList<SessionSupportField> withoutEndReason = PresenceSupportBundleExtensions.BuildFields(
                in snap,
                PresenceCapabilities.V1);
            Assert.That(withoutEndReason.Count, Is.EqualTo(30));
        }

        [Test]
        public void PresenceSupportBundleExtensions_ProducesRedactedJsonWithZeroPiiOrSchemaErrors()
        {
            var diag = new PresenceDiagnostics();
            diag.RecordPointerPoseAccepted();
            diag.RecordPointerRateLimitDrop();
            diag.RecordChatModerationTimeout();
            diag.SetActiveFocusLinks(2);

            PresenceDiagnosticsSnapshot snap = diag.CaptureSnapshot();
            IReadOnlyList<SessionSupportField> fields = PresenceSupportBundleExtensions.BuildFields(
                in snap,
                PresenceCapabilities.V1 | PresenceCapabilities.Pointer | PresenceCapabilities.Chat,
                SessionEndReason.KickedByHost,
                SessionTopology.DedicatedServer,
                botCount: 2,
                avatarCachePeakBytes: 65536L,
                avatarCacheEntries: 4);

            var supportSnapshot = new SessionSupportSnapshot
            {
                BuildVersion = "1.0.0",
                ProtocolVersion = "1",
                SessionId = "secret-session-id",
                SessionPhase = "Recovery",
                AuthorityRole = "DedicatedServer",
                SeatCount = 4
            };

            bool created = SessionSupportBundleWriter.TryCreateJson(supportSnapshot, out string json, out string error, fields);
            Assert.That(created, Is.True, error);
            Assert.That(json, Does.Contain("\"presence_protocol_version\": 1"));
            Assert.That(json, Does.Contain("\"presence_end_reason\": \"KickedByHost\""));
            Assert.That(json, Does.Contain("\"presence_topology\": \"DedicatedServer\""));
            Assert.That(json, Does.Contain("\"presence_bot_count\": 2"));
            Assert.That(json, Does.Contain("\"presence_avatar_cache_peak_bytes\": 65536"));
            Assert.That(json, Does.Contain("\"presence_pointer_rate_limit_drops\": 1"));
            Assert.That(json, Does.Contain("\"presence_chat_moderation_timeouts\": 1"));
            Assert.That(json, Does.Not.Contain("secret-session-id"));
        }

        [Test]
        public void FishNetLatencyProvider_TracksPerSeatLatenciesAndMapsTransportRoutes()
        {
            Assert.That(FishNetLatencyProvider.MapRouteKind(TransportMode.SteamP2P), Is.EqualTo(LatencyRouteKind.Relay));
            Assert.That(FishNetLatencyProvider.MapRouteKind(TransportMode.LocalDirect), Is.EqualTo(LatencyRouteKind.Direct));
            Assert.That(FishNetLatencyProvider.MapRouteKind(TransportMode.DedicatedServer), Is.EqualTo(LatencyRouteKind.Dedicated));

            using (var provider = new FishNetLatencyProvider(
                networkManager: null,
                transportMode: TransportMode.DedicatedServer,
                observerIdentity: new UserIdentityKey("eos", new PlatformUserId("local-1")),
                serverSeatIndex: -1,
                monotonicMsClock: () => 5000L))
            {
                Assert.That(provider.TryGetPeerLatency(0, out SessionPeerLatency missing), Is.False);
                Assert.That(missing.QualityBand, Is.EqualTo(LatencyQualityBand.Unknown));

                provider.UpdatePeerLatency(1, 32, new UserIdentityKey("eos", new PlatformUserId("peer-1")));
                Assert.That(provider.TryGetPeerLatency(1, out SessionPeerLatency valid), Is.True);
                Assert.That(valid.RttMs, Is.EqualTo(32));
                Assert.That(valid.QualityBand, Is.EqualTo(LatencyQualityBand.Excellent));
                Assert.That(valid.RouteKind, Is.EqualTo(LatencyRouteKind.Dedicated));

                var all = new List<SessionPeerLatency>();
                provider.CopyAllLatencies(all);
                Assert.That(all.Count, Is.EqualTo(1));
            }
        }

        [Test]
        public void PresenceWireCodec_FocusMirrorPreservesMultipleWatchersAndPurgesOnOccupancyRollover()
        {
            var mirror = new SeatFocusRegistry();
            mirror.BeginSession(new SessionId("sess-f"), 2u);
            var boundGens = new ulong[PointerPresenceConstants.MaxSeats];

            // Seat 1 watches Seat 0, then Seat 2 ALSO watches Seat 0: both watchers MUST remain intact!
            Assert.That(PresenceWireCodec.ApplyFocusBroadcastToMirror(mirror, boundGens, new SeatFocusWireBroadcast
            {
                StateEpoch = 2u,
                ObserverSeatIndex = 1,
                ObserverOccupancyGeneration = 10ul,
                TargetSeatIndex = 0,
                TargetOccupancyGeneration = 5ul,
                Revision = 1u,
                IsClearing = false
            }), Is.True);

            Assert.That(PresenceWireCodec.ApplyFocusBroadcastToMirror(mirror, boundGens, new SeatFocusWireBroadcast
            {
                StateEpoch = 2u,
                ObserverSeatIndex = 2,
                ObserverOccupancyGeneration = 20ul,
                TargetSeatIndex = 0,
                TargetOccupancyGeneration = 5ul,
                Revision = 2u,
                IsClearing = false
            }), Is.True);

            Assert.That(mirror.GetWatcherCount(0, 5ul), Is.EqualTo(2));
            Assert.That(mirror.IsWatching(1, 0), Is.True);
            Assert.That(mirror.IsWatching(2, 0), Is.True);

            // Stale epoch and stale occupancy are rejected without disturbing live watchers.
            Assert.That(PresenceWireCodec.ApplyFocusBroadcastToMirror(mirror, boundGens, new SeatFocusWireBroadcast
            {
                StateEpoch = 1u,
                ObserverSeatIndex = 1,
                ObserverOccupancyGeneration = 10ul,
                TargetSeatIndex = -1,
                IsClearing = true
            }), Is.False);
            Assert.That(PresenceWireCodec.ApplyFocusBroadcastToMirror(mirror, boundGens, new SeatFocusWireBroadcast
            {
                StateEpoch = 2u,
                ObserverSeatIndex = 1,
                ObserverOccupancyGeneration = 9ul,
                TargetSeatIndex = -1,
                IsClearing = true
            }), Is.False);
            Assert.That(mirror.GetWatcherCount(0, 5ul), Is.EqualTo(2));

            // Target seat occupancy rollover (5 -> 6) purges all old watchers of Seat 0 cleanly.
            Assert.That(PresenceWireCodec.ApplyFocusBroadcastToMirror(mirror, boundGens, new SeatFocusWireBroadcast
            {
                StateEpoch = 2u,
                ObserverSeatIndex = 3,
                ObserverOccupancyGeneration = 30ul,
                TargetSeatIndex = 0,
                TargetOccupancyGeneration = 6ul,
                Revision = 3u,
                IsClearing = false
            }), Is.True);
            Assert.That(mirror.IsWatching(1, 0), Is.False);
            Assert.That(mirror.IsWatching(2, 0), Is.False);
            Assert.That(mirror.IsWatching(3, 0), Is.True);
            Assert.That(mirror.GetWatcherCount(0, 6ul), Is.EqualTo(1));
        }

        [Test]
        public void FishNetIdentityBridge_SupportsCustomNonSteamRemoteIdentityResolverFailClosed()
        {
            var go = new GameObject(nameof(FishNetIdentityBridge_SupportsCustomNonSteamRemoteIdentityResolverFailClosed));
            try
            {
                var bridge = go.AddComponent<FishNetIdentityBridge>();
                var transport = go.AddComponent<Tugboat>();
                var conn = new NetworkConnection { ClientId = 7 };

                bridge.Configure(TransportMode.DedicatedServer, "dev-fallback");
                Assert.That(bridge.IsPlatformAuthenticated, Is.False);

                // Custom authenticated resolver (e.g., EOS/Relay/DedicatedServer token).
                bridge.SetRemoteIdentityResolver(new FakeIdentityResolver(
                    isPlatformAuthenticated: true,
                    resolver: (_, __) => OperationResult<PlatformUserId>.Success(new PlatformUserId("  eos-user-7  "))));
                Assert.That(bridge.IsPlatformAuthenticated, Is.True);
                OperationResult<PlatformUserId> ok = bridge.ResolveRemoteUser(conn, transport);
                Assert.That(ok.Succeeded, Is.True);
                Assert.That(ok.Value, Is.EqualTo(new PlatformUserId("eos-user-7")));

                // Blank custom identity fails closed.
                bridge.SetRemoteIdentityResolver(new FakeIdentityResolver(
                    isPlatformAuthenticated: true,
                    resolver: (_, __) => OperationResult<PlatformUserId>.Success(new PlatformUserId("   "))));
                OperationResult<PlatformUserId> blank = bridge.ResolveRemoteUser(conn, transport);
                Assert.That(blank.Succeeded, Is.False);
                Assert.That(blank.ErrorCode, Is.EqualTo(MultiplayerErrorCode.IdentityRejected));

                // Throwing resolver fails closed.
                bridge.SetRemoteIdentityResolver(new FakeIdentityResolver(
                    isPlatformAuthenticated: true,
                    resolver: (_, __) => throw new InvalidOperationException("boom")));
                OperationResult<PlatformUserId> boom = bridge.ResolveRemoteUser(conn, transport);
                Assert.That(boom.Succeeded, Is.False);
                Assert.That(boom.ErrorCode, Is.EqualTo(MultiplayerErrorCode.IdentityRejected));

                // Clearing custom resolver restores built-in behavior.
                bridge.SetRemoteIdentityResolver(null);
                Assert.That(bridge.IsPlatformAuthenticated, Is.False);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void PresenceWireCodec_PhaseGateAndModerationNoticeValidateSessionAndEpoch()
        {
            var mirror = new PointerPresenceMirror();
            Assert.That(mirror.BeginSession(new SessionId("sess-2"), stateEpoch: 4u, localSeatIndex: 1, isEnabled: true, gateGeneration: 1u), Is.True);

            // Delayed PhaseGate from prior session or prior epoch (even with higher GateGeneration) is rejected.
            Assert.That(PresenceWireCodec.TryApplyPointerPhaseGateToMirror(mirror, new PointerPhaseGateWireBroadcast
            {
                SessionId = "sess-1",
                StateEpoch = 4u,
                IsEnabled = false,
                GateGeneration = 99u
            }), Is.False);
            Assert.That(PresenceWireCodec.TryApplyPointerPhaseGateToMirror(mirror, new PointerPhaseGateWireBroadcast
            {
                SessionId = "sess-2",
                StateEpoch = 3u,
                IsEnabled = false,
                GateGeneration = 99u
            }), Is.False);
            Assert.That(PresenceWireCodec.TryApplyPointerPhaseGateToMirror(mirror, new PointerPhaseGateWireBroadcast
            {
                SessionId = "sess-2",
                StateEpoch = 0u,
                IsEnabled = false,
                GateGeneration = 99u
            }), Is.False);
            Assert.That(mirror.IsEnabled, Is.True);
            Assert.That(mirror.GateGeneration, Is.EqualTo(1u));

            // Matching session & epoch applies cleanly.
            Assert.That(PresenceWireCodec.TryApplyPointerPhaseGateToMirror(mirror, new PointerPhaseGateWireBroadcast
            {
                SessionId = "sess-2",
                StateEpoch = 4u,
                IsEnabled = false,
                GateGeneration = 2u
            }), Is.True);
            Assert.That(mirror.IsEnabled, Is.False);
            Assert.That(mirror.GateGeneration, Is.EqualTo(2u));

            // Kick / Disband session validation: rejects empty or mismatched SessionId against active room.
            var activeRoom = new RoomSnapshot(
                new RoomId("room-2"),
                new PlatformUserId("host-1"),
                Array.Empty<RoomMember>(),
                4,
                RoomVisibility.FriendsOnly,
                true,
                "prod",
                "1",
                "1",
                "rev",
                "1.0",
                "gr-2",
                new SessionId("sess-2"),
                1L,
                SessionPhase.InRoom,
                false,
                "127.0.0.1");

            Assert.That(PresenceWireCodec.ShouldAcceptModerationNotice(activeRoom, null), Is.False);
            Assert.That(PresenceWireCodec.ShouldAcceptModerationNotice(activeRoom, "   "), Is.False);
            Assert.That(PresenceWireCodec.ShouldAcceptModerationNotice(activeRoom, "sess-1"), Is.False);
            Assert.That(PresenceWireCodec.ShouldAcceptModerationNotice(activeRoom, "sess-2"), Is.True);
            Assert.That(PresenceWireCodec.ShouldAcceptModerationNotice(null, "sess-joining"), Is.True);
        }

        [Test]
        public void PresenceWireCodec_ChatEnvelopeBoundsPerArgLengthAndAllowsDanmakuOnlyFeedback()
        {
            var validWire = new ChatEnvelopeWireBroadcast
            {
                MessageId = 1ul,
                StateEpoch = 1u,
                SenderSeatIndex = 0,
                SenderDisplayName = "Host",
                ChannelKind = (byte)ChatChannelKind.Room,
                MessageKind = (byte)ChatMessageKind.LocalizedKey,
                ContentOrKey = "chat.notice",
                Args = new[] { new string('a', PresenceWireCodec.MaxInboundArgChars) },
                ServerUnixMs = 1000L,
                TargetSeatIndex = -1
            };
            Assert.That(PresenceWireCodec.TryDecodeChatEnvelope(in validWire, out _), Is.True);

            var oversizedArgWire = validWire;
            oversizedArgWire.Args = new[] { new string('a', PresenceWireCodec.MaxInboundArgChars + 1) };
            Assert.That(PresenceWireCodec.TryDecodeChatEnvelope(in oversizedArgWire, out _), Is.False);

            // Sender feedback works for Chat-capable AND Danmaku-only peers, never legacy/pointer-only peers.
            Assert.That(PresenceWireCodec.ShouldDeliverChatFeedbackToPeer(PresenceCapabilities.V1 | PresenceCapabilities.Chat), Is.True);
            Assert.That(PresenceWireCodec.ShouldDeliverChatFeedbackToPeer(PresenceCapabilities.V1 | PresenceCapabilities.Danmaku), Is.True);
            Assert.That(PresenceWireCodec.ShouldDeliverChatFeedbackToPeer(PresenceCapabilities.V1 | PresenceCapabilities.Pointer), Is.False);
            Assert.That(PresenceWireCodec.ShouldDeliverChatFeedbackToPeer(PresenceCapabilities.None), Is.False);
        }

        [Test]
        public void ProtocolHandshakeAuthenticator_DedicatedServerNeverBypassesGuardForUnstartedClient()
        {
            Assert.That(ProtocolHandshakeAuthenticator.ShouldBypassGuardForLocalClient(
                clientManagerStarted: false, localConnectionValid: true, localClientId: 0, candidateClientId: 0), Is.False);
            Assert.That(ProtocolHandshakeAuthenticator.ShouldBypassGuardForLocalClient(
                clientManagerStarted: true, localConnectionValid: false, localClientId: 0, candidateClientId: 0), Is.False);
            Assert.That(ProtocolHandshakeAuthenticator.ShouldBypassGuardForLocalClient(
                clientManagerStarted: true, localConnectionValid: true, localClientId: -1, candidateClientId: -1), Is.False);
            Assert.That(ProtocolHandshakeAuthenticator.ShouldBypassGuardForLocalClient(
                clientManagerStarted: true, localConnectionValid: true, localClientId: 0, candidateClientId: 1), Is.False);
            Assert.That(ProtocolHandshakeAuthenticator.ShouldBypassGuardForLocalClient(
                clientManagerStarted: true, localConnectionValid: true, localClientId: 0, candidateClientId: 0), Is.True);
        }

        [Test]
        public void MultiplayerBootstrap_SyncKickedPeerGuardTracksSessionStartPreservesBlocklistAndClearsOnIdle()
        {
            var guard = new HostKickedPeerGuard();
            var hostId = new PlatformUserId("host-1");
            var kickedId = new PlatformUserId("kicked-1");
            var room1 = new RoomSnapshot(
                new RoomId("r-1"),
                hostId,
                Array.Empty<RoomMember>(),
                4,
                RoomVisibility.FriendsOnly,
                true,
                "prod",
                "1",
                "1",
                "rev",
                "1.0",
                "gr-1",
                new SessionId("sess-1"),
                1L,
                SessionPhase.InRoom,
                false,
                "127.0.0.1");

            // Host session start initializes guard.
            MultiplayerBootstrap.SyncKickedPeerGuard(guard, SessionPhase.InRoom, AuthorityRole.ListenHost, room1, null);
            Assert.That(guard.ActiveSessionId, Is.EqualTo(new SessionId("sess-1")));
            Assert.That(guard.TryBlockUser(new SessionId("sess-1"), kickedId, out _), Is.True);

            // Subsequent Coordinator.Changed updates within the SAME session MUST NOT wipe blocked peers!
            MultiplayerBootstrap.SyncKickedPeerGuard(guard, SessionPhase.InGame, AuthorityRole.ListenHost, room1, null);
            Assert.That(guard.IsUserBlocked(new SessionId("sess-1"), kickedId), Is.True);

            // RoomDisbanded marks guard disbanded.
            MultiplayerBootstrap.SyncKickedPeerGuard(guard, SessionPhase.Leaving, AuthorityRole.ListenHost, room1, SessionEndReason.RoomDisbanded);
            Assert.That(guard.IsSessionDisbanded, Is.True);

            // Returning to Idle clears guard cleanly even if TerminalEndReason still records RoomDisbanded.
            MultiplayerBootstrap.SyncKickedPeerGuard(guard, SessionPhase.Idle, AuthorityRole.None, null, SessionEndReason.RoomDisbanded);
            Assert.That(guard.ActiveSessionId.IsEmpty, Is.True);
            Assert.That(guard.IsSessionDisbanded, Is.False);
            Assert.That(guard.ActiveEntryCount, Is.EqualTo(0));

            // DedicatedServer session also initializes guard cleanly.
            var room2 = new RoomSnapshot(
                new RoomId("r-2"),
                default(PlatformUserId),
                Array.Empty<RoomMember>(),
                8,
                RoomVisibility.Public,
                true,
                "prod",
                "1",
                "1",
                "rev",
                "1.0",
                "gr-2",
                new SessionId("sess-2"),
                1L,
                SessionPhase.InRoom,
                false,
                "0.0.0.0",
                default(RoomPasswordAccess),
                new RoomSnapshotMetadata(string.Empty, RoomClosedReason.None, SessionTopology.DedicatedServer));
            MultiplayerBootstrap.SyncKickedPeerGuard(guard, SessionPhase.InRoom, AuthorityRole.DedicatedServer, room2, null);
            Assert.That(guard.ActiveSessionId, Is.EqualTo(new SessionId("sess-2")));
        }

        [Test]
        public void ProtocolHandshakeAuthenticator_ResetsLocalCapabilitiesOnReconnectOrStop()
        {
            var go = new GameObject(nameof(ProtocolHandshakeAuthenticator_ResetsLocalCapabilitiesOnReconnectOrStop));
            try
            {
                var probe = go.AddComponent<LocalCapsResetProbe>();
                var observed = new List<PresenceCapabilities>();
                probe.LocalPresenceCapabilitiesNegotiated += c => observed.Add(c);

                probe.SimulateNegotiated(PresenceCapabilities.V1 | PresenceCapabilities.Pointer);
                Assert.That(probe.LocalNegotiatedPresenceCapabilities, Is.EqualTo(PresenceCapabilities.V1 | PresenceCapabilities.Pointer));

                probe.TriggerReset();
                Assert.That(probe.LocalNegotiatedPresenceCapabilities, Is.EqualTo(PresenceCapabilities.None));
                Assert.That(observed, Is.EqualTo(new[] { PresenceCapabilities.None }));
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void PresenceWireCodec_TargetSwitchFocusEmitsClearToPriorOnlyRecipientsAndClearsGhostWatcher()
        {
            // Target-dependent visibility filter: each seat sees focus links where they are observer OR target.
            var authority = new SeatFocusRegistry(
                allowSelfFocus: false,
                visibilityFilter: (recipientSeat, link) =>
                    recipientSeat == link.ObserverSeatIndex || recipientSeat == link.TargetSeatIndex);
            var sessionId = new SessionId("sess-switch");
            authority.BeginSession(sessionId, 4u);
            authority.OnSeatBound(0, 10ul); // Observer
            authority.OnSeatBound(1, 20ul); // Target A
            authority.OnSeatBound(2, 30ul); // Target B

            // Step 1: Observer 0 focuses Target 1 (A) -> visible to [0, 1].
            Assert.That(PresenceWireCodec.TryApplyServerSeatFocusTransition(
                authority,
                observerSeatIndex: 0,
                observerOccupancyGeneration: 10ul,
                targetSeatIndex: 1,
                targetOccupancyGeneration: 20ul,
                isClearing: false,
                out SeatFocusWireBroadcast focusA,
                out IReadOnlyList<int> recipientsA,
                out bool hasClearA,
                out _,
                out _), Is.True);
            Assert.That(hasClearA, Is.False);
            Assert.That(recipientsA, Is.EquivalentTo(new[] { 0, 1 }));

            var mirrorTargetA = new SeatFocusRegistry();
            mirrorTargetA.BeginSession(sessionId, 4u);
            var boundGensA = new ulong[PointerPresenceConstants.MaxSeats];
            Assert.That(PresenceWireCodec.ApplyFocusBroadcastToMirror(mirrorTargetA, boundGensA, in focusA), Is.True);
            Assert.That(mirrorTargetA.GetWatcherCount(1, 20ul), Is.EqualTo(1));

            // Step 2: Observer 0 switches directly from Target 1 (A) to Target 2 (B) ->
            // Target B recipients [0, 2] receive update; prior-only recipient [1] MUST receive ClearFocus!
            Assert.That(PresenceWireCodec.TryApplyServerSeatFocusTransition(
                authority,
                observerSeatIndex: 0,
                observerOccupancyGeneration: 10ul,
                targetSeatIndex: 2,
                targetOccupancyGeneration: 30ul,
                isClearing: false,
                out SeatFocusWireBroadcast focusB,
                out IReadOnlyList<int> recipientsB,
                out bool hasClearB,
                out SeatFocusWireBroadcast clearA,
                out IReadOnlyList<int> clearRecipientsA), Is.True);

            Assert.That(recipientsB, Is.EquivalentTo(new[] { 0, 2 }));
            Assert.That(hasClearB, Is.True);
            Assert.That(clearRecipientsA, Is.EquivalentTo(new[] { 1 }));
            Assert.That(clearA.IsClearing, Is.True);
            Assert.That(clearA.TargetSeatIndex, Is.EqualTo(-1));
            Assert.That(clearA.TargetOccupancyGeneration, Is.EqualTo(0ul));
            Assert.That(clearA.Revision, Is.EqualTo(focusB.Revision));
            Assert.That(clearA.StateEpoch, Is.EqualTo(focusB.StateEpoch));
            Assert.That(clearA.ObserverSeatIndex, Is.EqualTo(0));
            Assert.That(clearA.ObserverOccupancyGeneration, Is.EqualTo(10ul));

            // Applying clearA to Target A's mirror clears the ghost watcher and advances revision.
            Assert.That(PresenceWireCodec.ApplyFocusBroadcastToMirror(mirrorTargetA, boundGensA, in clearA), Is.True);
            Assert.That(mirrorTargetA.GetWatcherCount(1, 20ul), Is.EqualTo(0));
            Assert.That(mirrorTargetA.IsWatching(0, 1), Is.False);
            Assert.That(mirrorTargetA.Revision, Is.EqualTo(focusB.Revision));
        }

        [Test]
        public void PresenceWireCodec_ApplyFocusBroadcastToMirror_AdoptsServerRevisionAndRejectsStaleBaselineAndDelta()
        {
            var sessionId = new SessionId("sess-rev");
            var mirror = new SeatFocusRegistry();
            mirror.BeginSession(sessionId, 2u);
            var boundGens = new ulong[PointerPresenceConstants.MaxSeats];

            // Live delta arrives at Revision=51 (Observer 1 -> Target 0).
            Assert.That(PresenceWireCodec.ApplyFocusBroadcastToMirror(mirror, boundGens, new SeatFocusWireBroadcast
            {
                StateEpoch = 2u,
                ObserverSeatIndex = 1,
                ObserverOccupancyGeneration = 10ul,
                TargetSeatIndex = 0,
                TargetOccupancyGeneration = 5ul,
                Revision = 51u,
                IsClearing = false
            }), Is.True);
            Assert.That(mirror.Revision, Is.EqualTo(51u));
            Assert.That(mirror.IsWatching(1, 0), Is.True);

            // (a) Out-of-order stale baseline (Revision=50) MUST be rejected and preserve live focus!
            var staleBaseline = new SeatFocusBaselineSnapshot(
                sessionId,
                stateEpoch: 2u,
                revision: 50u,
                links: new[] { new SeatFocusLink(1, 10ul, 2, 20ul, 2u, 50u) });
            Assert.That(mirror.ApplyBaselineSnapshot(in staleBaseline), Is.False);
            Assert.That(mirror.Revision, Is.EqualTo(51u));
            Assert.That(mirror.IsWatching(1, 0), Is.True);
            Assert.That(mirror.IsWatching(1, 2), Is.False);

            // (b) Stale broadcast (Revision=49) MUST be rejected BEFORE mutating boundGenerations or seat bindings!
            Assert.That(PresenceWireCodec.ApplyFocusBroadcastToMirror(mirror, boundGens, new SeatFocusWireBroadcast
            {
                StateEpoch = 2u,
                ObserverSeatIndex = 1,
                ObserverOccupancyGeneration = 11ul,
                TargetSeatIndex = 2,
                TargetOccupancyGeneration = 25ul,
                Revision = 49u,
                IsClearing = false
            }), Is.False);
            Assert.That(boundGens[1], Is.EqualTo(10ul));
            Assert.That(boundGens[2], Is.EqualTo(0ul));
            Assert.That(mirror.IsWatching(1, 0), Is.True);

            // (c) Newer baseline (Revision=52) IS accepted and updates focus + boundGenerations cleanly.
            var newerBaseline = new SeatFocusBaselineSnapshot(
                sessionId,
                stateEpoch: 2u,
                revision: 52u,
                links: new[] { new SeatFocusLink(1, 10ul, 2, 20ul, 2u, 52u) });
            Assert.That(mirror.ApplyBaselineSnapshot(in newerBaseline), Is.True);
            PresenceWireCodec.SyncFocusMirrorBoundGenerations(in newerBaseline, boundGens);
            Assert.That(mirror.Revision, Is.EqualTo(52u));
            Assert.That(mirror.IsWatching(1, 2), Is.True);
            Assert.That(mirror.IsWatching(1, 0), Is.False);
        }

        [Test]
        public void StructuredProtocolCompatibilityValidator_AsymmetricRequiredAndOptionalAgreeIdenticallyOnBothEnds()
        {
            // Case A: Server Required + Client Optional.
            var serverA = new StructuredHandshakeDescriptor(
                1, 0, "1.0", "coop", 1,
                requiredCapabilities: (ulong)(PresenceCapabilities.V1 | PresenceCapabilities.Pointer),
                optionalCapabilities: (ulong)PresenceCapabilities.Chat);
            var clientA = new StructuredHandshakeDescriptor(
                1, 0, "1.0", "coop", 1,
                requiredCapabilities: (ulong)PresenceCapabilities.V1,
                optionalCapabilities: (ulong)(PresenceCapabilities.Pointer | PresenceCapabilities.Chat | PresenceCapabilities.Focus));

            var serverValidatorA = new StructuredProtocolCompatibilityValidator(HandshakePolicy.Default);
            var clientValidatorA = new StructuredProtocolCompatibilityValidator(HandshakePolicy.Default);
            Assert.That(serverValidatorA.Validate(clientA, serverA), Is.EqualTo(0));
            Assert.That(clientValidatorA.Validate(clientA, serverA), Is.EqualTo(0));

            PresenceCapabilities expectedA = PresenceCapabilities.V1 | PresenceCapabilities.Pointer | PresenceCapabilities.Chat;
            Assert.That(serverValidatorA.ResolveEffectivePresenceCapabilities(serverA), Is.EqualTo(expectedA));
            Assert.That(clientValidatorA.ResolveEffectivePresenceCapabilities(clientA), Is.EqualTo(expectedA));

            // Case B: Server Optional + Client Required.
            var serverB = new StructuredHandshakeDescriptor(
                1, 0, "1.0", "coop", 1,
                requiredCapabilities: (ulong)PresenceCapabilities.V1,
                optionalCapabilities: (ulong)(PresenceCapabilities.Pointer | PresenceCapabilities.Danmaku | PresenceCapabilities.Moderation));
            var clientB = new StructuredHandshakeDescriptor(
                1, 0, "1.0", "coop", 1,
                requiredCapabilities: (ulong)(PresenceCapabilities.V1 | PresenceCapabilities.Danmaku),
                optionalCapabilities: (ulong)PresenceCapabilities.Pointer);

            var serverValidatorB = new StructuredProtocolCompatibilityValidator(HandshakePolicy.Default);
            var clientValidatorB = new StructuredProtocolCompatibilityValidator(HandshakePolicy.Default);
            Assert.That(serverValidatorB.Validate(clientB, serverB), Is.EqualTo(0));
            Assert.That(clientValidatorB.Validate(clientB, serverB), Is.EqualTo(0));

            PresenceCapabilities expectedB = PresenceCapabilities.V1 | PresenceCapabilities.Pointer | PresenceCapabilities.Danmaku;
            Assert.That(serverValidatorB.ResolveEffectivePresenceCapabilities(serverB), Is.EqualTo(expectedB));
            Assert.That(clientValidatorB.ResolveEffectivePresenceCapabilities(clientB), Is.EqualTo(expectedB));
        }

        [Test]
        public void MultiplayerBootstrap_SiblingGameObjects_WiresKickedPeerGuardAndIdentityResolverToAuthenticator()
        {
            var netRoot = new GameObject("NetRoot");
            var bootstrapRoot = new GameObject("BootstrapRoot");
            netRoot.SetActive(false);
            bootstrapRoot.SetActive(false);
            MultiplayerSessionConfig sessionConfig = ScriptableObject.CreateInstance<MultiplayerSessionConfig>();

            try
            {
                NetworkManager networkManager = netRoot.AddComponent<NetworkManager>();
                ServerManager serverManager = netRoot.AddComponent<ServerManager>();
                ClientManager clientManager = netRoot.AddComponent<ClientManager>();
                TransportManager transportManager = netRoot.AddComponent<TransportManager>();
                Tugboat tugboat = netRoot.AddComponent<Tugboat>();
                FishNetIdentityBridge identityBridge = netRoot.AddComponent<FishNetIdentityBridge>();
                LocalCapsResetProbe auth = netRoot.AddComponent<LocalCapsResetProbe>();

                transportManager.Transport = tugboat;
                typeof(NetworkManager).GetProperty(nameof(NetworkManager.ServerManager)).SetValue(networkManager, serverManager);
                typeof(NetworkManager).GetProperty(nameof(NetworkManager.ClientManager)).SetValue(networkManager, clientManager);
                typeof(NetworkManager).GetProperty(nameof(NetworkManager.TransportManager)).SetValue(networkManager, transportManager);
                typeof(ServerManager).GetProperty(nameof(ServerManager.NetworkManager)).SetValue(serverManager, networkManager);
                typeof(ClientManager).GetProperty(nameof(ClientManager.NetworkManager)).SetValue(clientManager, networkManager);
                serverManager.SetAuthenticator(auth);

                identityBridge.Configure(TransportMode.DedicatedServer, "dev-fallback");
                identityBridge.SetRemoteIdentityResolver(new FakeIdentityResolver(
                    isPlatformAuthenticated: true,
                    resolver: (_, __) => OperationResult<PlatformUserId>.Success(new PlatformUserId("kicked-sibling-peer"))));

                // Separate sibling GameObject (NOT child of NetRoot): GetComponentInParent MUST be null!
                FishNetConnectionDriver driver = bootstrapRoot.AddComponent<FishNetConnectionDriver>();
                MultiplayerBootstrap bootstrap = bootstrapRoot.AddComponent<MultiplayerBootstrap>();
                driver.Configure(networkManager, tugboat, identityBridge, TransportMode.DedicatedServer, "127.0.0.1", 7770);

                Assert.That(driver.GetComponentInParent<NetworkManager>(), Is.Null);
                Assert.That(driver.GetComponentInParent<FishNetIdentityBridge>(), Is.Null);
                Assert.That(driver.NetworkManager, Is.SameAs(networkManager));
                Assert.That(driver.IdentityBridge, Is.SameAs(identityBridge));

                bootstrap.Configure(sessionConfig, new NoopRoomService(), driver, new NoopGameAdapter());

                Assert.That(auth.ExposedGuard, Is.SameAs(bootstrap.KickedPeerGuard));
                Assert.That(auth.HasPeerUserResolver, Is.True);

                // Block the sibling-resolved peer and verify ProtocolHandshakeAuthenticator rejects with KickedByHost!
                var sessionId = new SessionId("sess-sibling");
                bootstrap.KickedPeerGuard.BeginSession(sessionId, new PlatformUserId("host-1"));
                Assert.That(bootstrap.KickedPeerGuard.TryBlockUser(sessionId, new PlatformUserId("kicked-sibling-peer"), out _), Is.True);

                var conn = new NetworkConnection { ClientId = 42 };
                byte rejection = auth.InvokeServerGuardRejection(conn);
                Assert.That(rejection, Is.EqualTo((byte)HandshakeRejectionCode.KickedByHost));
            }
            finally
            {
                Object.DestroyImmediate(bootstrapRoot);
                Object.DestroyImmediate(netRoot);
                Object.DestroyImmediate(sessionConfig);
            }
        }

        private sealed class LocalCapsResetProbe : ProtocolHandshakeAuthenticator
        {
            public HostKickedPeerGuard ExposedGuard => KickedPeerGuard;
            public bool HasPeerUserResolver =>
                typeof(ProtocolHandshakeAuthenticator)
                    .GetField("_peerUserResolver", BindingFlags.NonPublic | BindingFlags.Instance)
                    .GetValue(this) != null;

            public byte InvokeServerGuardRejection(NetworkConnection connection)
            {
                MethodInfo method = typeof(ProtocolHandshakeAuthenticator).GetMethod(
                    "EvaluateServerGuardRejection",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                return (byte)method.Invoke(this, new object[] { connection });
            }

            public void SimulateNegotiated(PresenceCapabilities caps)
            {
                typeof(ProtocolHandshakeAuthenticator)
                    .GetProperty(nameof(LocalNegotiatedPresenceCapabilities))
                    .SetValue(this, caps);
            }

            public void TriggerReset() => ResetLocalNegotiatedPresenceCapabilities();
            protected override void BindWire() { }
            protected override void ReportClientResult(bool accepted, byte rejectionCode) { }
        }

        private sealed class NoopRoomService : IPlatformRoomService
        {
            public bool IsAvailable => true;
            public string UnavailableReasonKey => string.Empty;
            public PlatformUser LocalUser => new PlatformUser(new PlatformUserId("host-1"), "Host");
            public RoomSnapshot CurrentRoom => null;
            public event Action<PlatformRoomEvent> RoomEvent { add { } remove { } }
            public event Action<JoinRequest> JoinRequested { add { } remove { } }
            public Task<OperationResult<RoomSnapshot>> CreateAsync(RoomCreateOptions options, CancellationToken ct) =>
                Task.FromResult(OperationResult<RoomSnapshot>.Failure(MultiplayerErrorCode.InvalidState, "unused"));
            public Task<OperationResult<RoomSnapshot>> JoinAsync(RoomId roomId, CancellationToken ct) =>
                Task.FromResult(OperationResult<RoomSnapshot>.Failure(MultiplayerErrorCode.InvalidState, "unused"));
            public Task<OperationResult> LeaveAsync(CancellationToken ct) => Task.FromResult(OperationResult.Success());
            public OperationResult OpenInviteOverlay() => OperationResult.Success();
            public Task<OperationResult<RoomSnapshot>> RefreshAsync(CancellationToken ct) =>
                Task.FromResult(OperationResult<RoomSnapshot>.Failure(MultiplayerErrorCode.InvalidState, "unused"));
            public ValueTask DisposeAsync() => default(ValueTask);
        }

        private sealed class NoopGameAdapter : IMultiplayerGameAdapter
        {
            public CompatibilityDescriptor GetCompatibility() => new CompatibilityDescriptor("p", "1", "c", "1.0", "r");
            public CompatibilityDescriptor GetCompatibility(string gameRoomId) => GetCompatibility();
            public Task<OperationResult> PrepareSessionAsync(MultiplayerSessionContext ctx, CancellationToken ct) => Task.FromResult(OperationResult.Success());
            public Task<OperationResult> SynchronizeLocalAsync(MultiplayerSessionContext ctx, CancellationToken ct) => Task.FromResult(OperationResult.Success());
            public Task<OperationResult> SynchronizePeerAsync(MultiplayerPeer peer, CancellationToken ct) => Task.FromResult(OperationResult.Success());
            public Task<OperationResult> RestorePeerAsync(MultiplayerPeer peer, CancellationToken ct) => Task.FromResult(OperationResult.Success());
            public void OnPeerDisconnected(MultiplayerPeer peer, TimeSpan gracePeriod) { }
            public void OnPeerReconnectExpired(MultiplayerPeer peer) { }
            public void OnSessionEnded(SessionEndReason reason) { }
        }

        private sealed class FakeIdentityResolver : IFishNetRemoteIdentityResolver
        {
            private readonly Func<NetworkConnection, Transport, OperationResult<PlatformUserId>> _resolver;

            public FakeIdentityResolver(
                bool isPlatformAuthenticated,
                Func<NetworkConnection, Transport, OperationResult<PlatformUserId>> resolver)
            {
                IsPlatformAuthenticated = isPlatformAuthenticated;
                _resolver = resolver;
            }

            public bool IsPlatformAuthenticated { get; }

            public OperationResult<PlatformUserId> ResolveRemoteUser(NetworkConnection connection, Transport transport)
            {
                return _resolver(connection, transport);
            }
        }
    }
}
#endif
