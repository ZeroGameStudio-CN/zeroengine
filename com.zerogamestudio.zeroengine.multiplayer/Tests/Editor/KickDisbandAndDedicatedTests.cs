using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using ZeroEngine.Multiplayer.Presentation;
using ZeroEngine.Multiplayer.Protocol;
using ZeroEngine.Multiplayer.Session;

namespace ZeroEngine.Multiplayer.Tests
{
    public sealed class KickDisbandAndDedicatedTests
    {
        private sealed class RecordingGameAdapter : IMultiplayerGameAdapter
        {
            public List<SessionEndReason> EndedReasons { get; } = new List<SessionEndReason>();
            public List<MultiplayerPeer> DisconnectedPeers { get; } = new List<MultiplayerPeer>();
            public Func<MultiplayerPeer, CancellationToken, Task<OperationResult>> RestoreHandler { get; set; }
            public Func<MultiplayerSessionContext, CancellationToken, Task<OperationResult>> SyncLocalHandler { get; set; }
            public MultiplayerSessionContext LastPrepareContext { get; private set; }

            public CompatibilityDescriptor GetCompatibility() => TestData.Compatibility;
            public CompatibilityDescriptor GetCompatibility(string gameRoomId) => TestData.Compatibility;

            public Task<OperationResult> PrepareSessionAsync(MultiplayerSessionContext context, CancellationToken cancellationToken)
            {
                LastPrepareContext = context;
                return Task.FromResult(OperationResult.Success());
            }

            public Task<OperationResult> SynchronizeLocalAsync(MultiplayerSessionContext context, CancellationToken cancellationToken)
            {
                return SyncLocalHandler != null
                    ? SyncLocalHandler(context, cancellationToken)
                    : Task.FromResult(OperationResult.Success());
            }

            public Task<OperationResult> SynchronizePeerAsync(MultiplayerPeer peer, CancellationToken cancellationToken) =>
                Task.FromResult(OperationResult.Success());

            public Task<OperationResult> RestorePeerAsync(MultiplayerPeer peer, CancellationToken cancellationToken)
            {
                return RestoreHandler != null
                    ? RestoreHandler(peer, cancellationToken)
                    : Task.FromResult(OperationResult.Success());
            }

            public void OnPeerDisconnected(MultiplayerPeer peer, TimeSpan gracePeriod) => DisconnectedPeers.Add(peer);
            public void OnPeerReconnectExpired(MultiplayerPeer peer) { }
            public void OnSessionEnded(SessionEndReason reason) => EndedReasons.Add(reason);
        }

        private sealed class FakeDedicatedDriver : INetworkConnectionDriver, IDedicatedServerConnectionDriver
        {
            public ConnectionPhase Phase { get; private set; } = ConnectionPhase.Stopped;
            public bool IsServer { get; private set; }
            public bool IsClient { get; private set; }
            public int DedicatedStartCalls { get; private set; }
            public int ClientStartCalls { get; private set; }
            public List<DisconnectIntent> StopIntents { get; } = new List<DisconnectIntent>();
            public OperationResult StartClientResult { get; set; } = OperationResult.Success();
            public OperationResult StopResult { get; set; } = OperationResult.Success();
            public Func<ClientConnectionOptions, CancellationToken, Task<OperationResult>> StartClientHandler { get; set; }

            public event Action<ConnectionEvent> ConnectionEvent;

            public Task<OperationResult> StartHostAsync(HostConnectionOptions options, CancellationToken cancellationToken)
            {
                Phase = ConnectionPhase.Hosting;
                IsServer = true;
                IsClient = true;
                return Task.FromResult(OperationResult.Success());
            }

            public Task<OperationResult> StartDedicatedServerAsync(DedicatedServerConnectionOptions options, CancellationToken cancellationToken)
            {
                DedicatedStartCalls++;
                Phase = ConnectionPhase.Hosting;
                IsServer = true;
                IsClient = false;
                return Task.FromResult(OperationResult.Success());
            }

            public Task<OperationResult> StartClientAsync(ClientConnectionOptions options, CancellationToken cancellationToken)
            {
                ClientStartCalls++;
                if (StartClientHandler != null)
                {
                    return StartClientHandler(options, cancellationToken);
                }

                if (StartClientResult.Succeeded)
                {
                    Phase = ConnectionPhase.Connected;
                    IsClient = true;
                    IsServer = false;
                }
                else
                {
                    Phase = ConnectionPhase.Failed;
                }

                return Task.FromResult(StartClientResult);
            }

            public Task<OperationResult> StopAsync(DisconnectIntent intent, CancellationToken cancellationToken)
            {
                StopIntents.Add(intent);
                if (StopResult.Succeeded)
                {
                    Phase = ConnectionPhase.Stopped;
                    IsServer = false;
                    IsClient = false;
                }

                return Task.FromResult(StopResult);
            }

            public void Emit(ConnectionEvent evt) => ConnectionEvent?.Invoke(evt);
        }

        [Test]
        public void HostKickedPeerGuard_EnforcesScopeTrimHostProtectionTtlCapacityAndCompositeFailClosed()
        {
            double now = 100d;
            var guard = new HostKickedPeerGuard(maxEntries: 2, defaultTtlSeconds: 60d, monotonicClockSeconds: () => now);
            var session = new SessionId("sess-1");
            var host = new PlatformUserId("host-1");
            guard.BeginSession(session, host);

            // Cannot kick Host.
            Assert.That(guard.TryBlockUser(session, new PlatformUserId(" host-1 "), out _), Is.False);
            Assert.That(guard.AuthorizeRemoteUser(host).Succeeded, Is.True);

            // Block peer with whitespace trimming.
            Assert.That(guard.TryBlockUser(session, new PlatformUserId("  guest-1  "), out _), Is.True);
            Assert.That(guard.IsUserBlocked(session, new PlatformUserId("guest-1")), Is.True);
            Assert.That(guard.EvaluateHandshakeRejection(new PlatformUserId("guest-1")), Is.EqualTo(HandshakeRejectionCode.KickedByHost));
            Assert.That(guard.AuthorizeRemoteUser(new PlatformUserId("guest-1")).ErrorCode, Is.EqualTo(MultiplayerErrorCode.KickedByHost));

            // Different session unaffected.
            Assert.That(guard.IsUserBlocked(new SessionId("sess-2"), new PlatformUserId("guest-1")), Is.False);

            // Capacity eviction evicts oldest entry.
            Assert.That(guard.TryBlockUser(session, new PlatformUserId("guest-2"), out _), Is.True);
            Assert.That(guard.TryBlockUser(session, new PlatformUserId("guest-3"), out _), Is.True);
            Assert.That(guard.ActiveEntryCount, Is.EqualTo(2));
            Assert.That(guard.IsUserBlocked(session, new PlatformUserId("guest-1")), Is.False);
            Assert.That(guard.IsUserBlocked(session, new PlatformUserId("guest-3")), Is.True);

            // TTL expiration via monotonic clock.
            now += 61d;
            Assert.That(guard.IsUserBlocked(session, new PlatformUserId("guest-3")), Is.False);

            // Disbanded session blocks everyone with RoomDisbanded.
            guard.MarkSessionDisbanded(session);
            Assert.That(guard.EvaluateHandshakeRejection(new PlatformUserId("newcomer")), Is.EqualTo(HandshakeRejectionCode.RoomDisbanded));
            Assert.That(guard.AuthorizeRemoteUser(new PlatformUserId("newcomer")).ErrorCode, Is.EqualTo(MultiplayerErrorCode.RoomDisbanded));

            // CompositeRemoteConnectionAuthorizer fails closed on guard rejection and exceptions.
            var throwing = new ThrowingAuthorizer();
            var composite = new CompositeRemoteConnectionAuthorizer(guard, throwing);
            Assert.That(composite.AuthorizeRemoteUser(new PlatformUserId("x")).ErrorCode, Is.EqualTo(MultiplayerErrorCode.RoomDisbanded));
            guard.BeginSession(new SessionId("sess-3"), host);
            Assert.That(composite.AuthorizeRemoteUser(new PlatformUserId("x")).ErrorCode, Is.EqualTo(MultiplayerErrorCode.UnauthorizedPeer));
        }

        [Test]
        public void RoomModerationAuthority_ValidatesFiveTupleSupportsGraceRevokeAndRollsBackOnStaleOccupancy()
        {
            var registry = new AuthenticatedSeatRegistry(maxSeats: 4, initialEpoch: 1u);
            var guard = new HostKickedPeerGuard();
            var sessionId = new SessionId("sess-mod");
            var hostId = new PlatformUserId("host");
            var guestA = new PlatformUserId("guest-a");
            var guestB = new PlatformUserId("guest-b");

            Assert.That(registry.TryBindSeat(1, hostId, "Host", true, out SeatRecord hostSeat, out _), Is.True);
            Assert.That(registry.TryBindSeat(2, guestA, "GuestA", false, out SeatRecord seatA, out _), Is.True);

            var moderation = new RoomModerationAuthority(registry, guard, sessionId, hostId, SessionTopology.ListenHost);

            // Non-host denied.
            var kickA = new KickTargetDescriptor(sessionId, 1u, seatA.SeatIndex, guestA, seatA.OccupancyGeneration);
            Assert.That(moderation.TryPrepareKick(ModerationActorKind.Host, guestA, kickA, out _, out OperationResult denied), Is.False);
            Assert.That(denied.ErrorCode, Is.EqualTo(MultiplayerErrorCode.ModerationDenied));

            // Cannot kick host.
            var kickHost = new KickTargetDescriptor(sessionId, 1u, hostSeat.SeatIndex, hostId, hostSeat.OccupancyGeneration);
            Assert.That(moderation.TryPrepareKick(ModerationActorKind.Host, hostId, kickHost, out _, out OperationResult hostDenied), Is.False);
            Assert.That(hostDenied.ErrorCode, Is.EqualTo(MultiplayerErrorCode.ModerationDenied));

            // Disconnect GuestA into DisconnectedGrace -> Host can STILL kick during grace!
            Assert.That(registry.TryMarkDisconnected(2, 10d, allowGraceReuse: true, out _), Is.True);
            Assert.That(moderation.TryPrepareKick(ModerationActorKind.Host, hostId, kickA, out SeatRecord revokedA, out OperationResult okKick), Is.True);
            Assert.That(okKick.Succeeded, Is.True);
            Assert.That(revokedA.UserId, Is.EqualTo(guestA));
            Assert.That(guard.IsUserBlocked(sessionId, guestA), Is.True);
            Assert.That(registry.TryResolveBySeat(seatA.SeatIndex, out _), Is.False);

            // Seat index 1 is reused by GuestB; stale kick referencing old OccupancyGeneration MUST fail & NOT block GuestB!
            Assert.That(registry.TryBindSeat(3, guestB, "GuestB", false, out SeatRecord seatB, out _), Is.True);
            Assert.That(seatB.SeatIndex, Is.EqualTo(seatA.SeatIndex));
            Assert.That(seatB.OccupancyGeneration, Is.GreaterThan(seatA.OccupancyGeneration));

            var staleKickForB = new KickTargetDescriptor(sessionId, 1u, seatB.SeatIndex, guestB, seatA.OccupancyGeneration);
            Assert.That(moderation.TryPrepareKick(ModerationActorKind.Host, hostId, staleKickForB, out _, out OperationResult staleRes), Is.False);
            Assert.That(staleRes.ErrorCode, Is.EqualTo(MultiplayerErrorCode.StaleOperation));
            Assert.That(guard.IsUserBlocked(sessionId, guestB), Is.False);
        }

        [Test]
        public async Task Coordinator_ServerKickCancelsOnlyTargetRestoreAndSuppressesLateGraceScheduling()
        {
            var config = new FakeSessionSettings { ReconnectRetryIntervals = new[] { TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero } };
            var guest2 = new PlatformUser(new PlatformUserId("guest-2"), "Guest2");
            var room = new RoomSnapshot(
                new RoomId("room-k"),
                TestData.Host.Id,
                new[]
                {
                    new RoomMember(TestData.Host, MemberConnectionPhase.Ready, true, 0),
                    new RoomMember(TestData.Guest, MemberConnectionPhase.Ready, false, 1),
                    new RoomMember(guest2, MemberConnectionPhase.Ready, false, 2)
                },
                4,
                RoomVisibility.FriendsOnly,
                true,
                "test-product",
                "1",
                "game-1",
                "content-1",
                "build-1",
                "gallery-room",
                new SessionId("sess-k"),
                1,
                SessionPhase.InRoom,
                false);

            var platform = new FakePlatformRoomService
            {
                LocalUser = TestData.Host,
                CreateResult = OperationResult<RoomSnapshot>.Success(room)
            };
            var driver = new FakeDedicatedDriver();
            var game = new RecordingGameAdapter();
            var coordinator = new MultiplayerSessionCoordinator(config, platform, driver, game);

            try
            {
                Assert.That((await coordinator.InitializeAsync(CancellationToken.None)).Succeeded, Is.True);
                Assert.That((await coordinator.CreateRoomAsync(CancellationToken.None)).Succeeded, Is.True);
                Assert.That((await coordinator.SynchronizePeerAsync(new MultiplayerPeer(TestData.Guest, 1), CancellationToken.None)).Succeeded, Is.True);
                Assert.That((await coordinator.StartGameAsync(CancellationToken.None)).Succeeded, Is.True);

                var guest1Cancelled = false;
                var guest1Gate = new TaskCompletionSource<OperationResult>();
                var guest2Gate = new TaskCompletionSource<OperationResult>();
                game.RestoreHandler = (peer, token) =>
                {
                    if (peer.User.Id == TestData.Guest.Id)
                    {
                        token.Register(() =>
                        {
                            guest1Cancelled = true;
                            guest1Gate.TrySetCanceled(token);
                        });
                        return guest1Gate.Task;
                    }

                    return guest2Gate.Task;
                };

                Task<OperationResult> restore1 = coordinator.RestorePeerAsync(new MultiplayerPeer(TestData.Guest, 1), CancellationToken.None);
                Task<OperationResult> restore2 = coordinator.RestorePeerAsync(new MultiplayerPeer(guest2, 2), CancellationToken.None);

                // Kick Guest1 while both restores are in flight.
                coordinator.CancelPeerRecoveryForRevocation(TestData.Guest.Id);

                Assert.That(guest1Cancelled, Is.True);
                OperationResult r1 = await restore1;
                Assert.That(r1.ErrorCode, Is.EqualTo(MultiplayerErrorCode.KickedByHost));

                // Late PeerDisconnected for kicked peer must NOT trigger OnPeerDisconnected or grace timer.
                driver.Emit(new ConnectionEvent(ConnectionEventType.PeerDisconnected, TestData.Guest.Id, MultiplayerErrorCode.TransportFailed, "late"));
                Assert.That(game.DisconnectedPeers.Count, Is.EqualTo(0));

                // Guest2's restore completes cleanly unaffected!
                guest2Gate.SetResult(OperationResult.Success());
                OperationResult r2 = await restore2;
                Assert.That(r2.Succeeded, Is.True);
            }
            finally
            {
                await coordinator.DisposeAsync();
            }
        }

        [Test]
        public async Task Coordinator_ClientTerminalKickedOrDisbanded_NeverClobberedByCancelledAndFiresOnSessionEndedOnce()
        {
            var config = new FakeSessionSettings { ReconnectRetryIntervals = new[] { TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero } };
            var platform = new FakePlatformRoomService
            {
                LocalUser = TestData.Guest,
                JoinResult = OperationResult<RoomSnapshot>.Success(TestData.CreateRoom(TestData.Guest))
            };
            var driver = new FakeDedicatedDriver();
            var game = new RecordingGameAdapter();
            var coordinator = new MultiplayerSessionCoordinator(config, platform, driver, game);

            try
            {
                Assert.That((await coordinator.InitializeAsync(CancellationToken.None)).Succeeded, Is.True);
                Assert.That((await coordinator.JoinRoomAsync(new RoomId("room-1"), CancellationToken.None)).Succeeded, Is.True);

                // Transition to InGame and trigger reconnect.
                RoomSnapshot inGame = coordinator.CurrentRoom.WithSession(2, SessionPhase.InGame, true, false);
                platform.EmitRoomEvent(new PlatformRoomEvent(RoomEventType.RoomUpdated, inGame.Id, inGame.SessionGeneration, inGame, default));
                Assert.That(coordinator.Phase, Is.EqualTo(SessionPhase.InGame));

                driver.Emit(new ConnectionEvent(ConnectionEventType.LocalDisconnected, TestData.Guest.Id, MultiplayerErrorCode.TransportFailed, "drop"));
                Assert.That(coordinator.Phase, Is.EqualTo(SessionPhase.Reconnecting));

                // Missed-broadcast probe: first handshake probe rejects with KickedByHost -> terminates in 1 probe (not 3 -> ReconnectExpired!).
                int startBefore = driver.ClientStartCalls;
                driver.StartClientResult = OperationResult.Failure(MultiplayerErrorCode.KickedByHost, "multiplayer.error.kicked_by_host");
                OperationResult reconnectResult = await coordinator.ReconnectClientAsync(CancellationToken.None);

                Assert.That(reconnectResult.ErrorCode, Is.EqualTo(MultiplayerErrorCode.KickedByHost));
                Assert.That(driver.ClientStartCalls - startBefore, Is.EqualTo(1));
                Assert.That(coordinator.Phase, Is.EqualTo(SessionPhase.Recovery));
                Assert.That(coordinator.GetSnapshot().LastResult.ErrorCode, Is.EqualTo(MultiplayerErrorCode.KickedByHost));

                // Cleanup failure keeps retryable state and does NOT fire OnSessionEnded yet.
                driver.StopResult = OperationResult.Failure(MultiplayerErrorCode.LeaveFailed, "stop.fail");
                Assert.That((await coordinator.LeaveAsync(CancellationToken.None)).Succeeded, Is.False);
                Assert.That(game.EndedReasons.Count, Is.EqualTo(0));

                // Retry LeaveAsync succeeds -> fires OnSessionEnded(KickedByHost) exactly ONCE!
                driver.StopResult = OperationResult.Success();
                Assert.That((await coordinator.LeaveAsync(CancellationToken.None)).Succeeded, Is.True);
                Assert.That((await coordinator.LeaveAsync(CancellationToken.None)).Succeeded, Is.True);
                Assert.That(game.EndedReasons.Count, Is.EqualTo(1));
                Assert.That(game.EndedReasons[0], Is.EqualTo(SessionEndReason.KickedByHost));
                Assert.That(driver.StopIntents[driver.StopIntents.Count - 1], Is.EqualTo(DisconnectIntent.KickedByHost));
            }
            finally
            {
                await coordinator.DisposeAsync();
            }
        }

        [Test]
        public async Task Coordinator_RefreshSameGenClosedDisbanded_EntersRoomDisbandedWithoutReconnecting()
        {
            var config = new FakeSessionSettings { ReconnectRetryIntervals = new[] { TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero } };
            var room = TestData.CreateRoom(TestData.Guest).WithRoomCode("K9M4P2");
            var platform = new FakePlatformRoomService
            {
                LocalUser = TestData.Guest,
                JoinResult = OperationResult<RoomSnapshot>.Success(room)
            };
            var driver = new FakeDedicatedDriver();
            var game = new RecordingGameAdapter();
            var coordinator = new MultiplayerSessionCoordinator(config, platform, driver, game);

            try
            {
                Assert.That((await coordinator.InitializeAsync(CancellationToken.None)).Succeeded, Is.True);
                Assert.That((await coordinator.JoinRoomAsync(new RoomId("room-1"), CancellationToken.None)).Succeeded, Is.True);
                RoomSnapshot inGame = coordinator.CurrentRoom.WithSession(2, SessionPhase.InGame, true, false);
                platform.EmitRoomEvent(new PlatformRoomEvent(RoomEventType.RoomUpdated, inGame.Id, 2, inGame, default));

                driver.Emit(new ConnectionEvent(ConnectionEventType.LocalDisconnected, TestData.Guest.Id, MultiplayerErrorCode.TransportFailed, "drop"));
                // Platform now returns same-generation closed/disbanded room.
                platform.PublishRoomState(inGame.WithClosed(RoomClosedReason.HostDisbanded, nextGeneration: 2, clearRoomCode: true));

                int startsBefore = driver.ClientStartCalls;
                OperationResult result = await coordinator.ReconnectClientAsync(CancellationToken.None);
                Assert.That(result.ErrorCode, Is.EqualTo(MultiplayerErrorCode.RoomDisbanded));
                Assert.That(driver.ClientStartCalls, Is.EqualTo(startsBefore));
                Assert.That(coordinator.Phase, Is.EqualTo(SessionPhase.Recovery));
                Assert.That((await coordinator.LeaveAsync(CancellationToken.None)).Succeeded, Is.True);
                Assert.That(game.EndedReasons, Is.EqualTo(new[] { SessionEndReason.RoomDisbanded }));
            }
            finally
            {
                await coordinator.DisposeAsync();
            }
        }

        [Test]
        public async Task Coordinator_DedicatedServerStartsWithNoLocalHostAndDisbandsCleanly()
        {
            var config = new FakeSessionSettings { MinimumPlayersToStart = 1, MaxPlayers = 8 };
            var dedicatedRoom = new RoomSnapshot(
                new RoomId("dedi-1"),
                default(PlatformUserId), // Empty HostId on DedicatedServer!
                Array.Empty<RoomMember>(),
                8,
                RoomVisibility.Public,
                true,
                "test-product",
                "1",
                "game-1",
                "content-1",
                "build-1",
                "gallery-room",
                new SessionId("sess-dedi"),
                1,
                SessionPhase.InRoom,
                false,
                "0.0.0.0:7770",
                default,
                new RoomSnapshotMetadata("DEDI23", RoomClosedReason.None, SessionTopology.DedicatedServer));

            // Critical regression guard: empty HostId must NEVER match empty PlatformUserId as host!
            Assert.That(dedicatedRoom.IsHost(default(PlatformUserId)), Is.False);
            Assert.That(dedicatedRoom.IsDedicatedServer, Is.True);

            var platform = new FakePlatformRoomService
            {
                LocalUser = default(PlatformUser),
                CreateResult = OperationResult<RoomSnapshot>.Success(dedicatedRoom)
            };
            var driver = new FakeDedicatedDriver();
            var game = new RecordingGameAdapter();
            var coordinator = new MultiplayerSessionCoordinator(config, platform, driver, game);

            try
            {
                Assert.That((await coordinator.InitializeAsync(CancellationToken.None)).Succeeded, Is.True);
                OperationResult<RoomSnapshot> started = await coordinator.StartDedicatedServerAsync(CancellationToken.None);
                Assert.That(started.Succeeded, Is.True);
                Assert.That(driver.DedicatedStartCalls, Is.EqualTo(1));
                Assert.That(driver.IsServer, Is.True);
                Assert.That(driver.IsClient, Is.False);
                Assert.That(coordinator.AuthorityRole, Is.EqualTo(AuthorityRole.DedicatedServer));
                Assert.That(game.LastPrepareContext.IsDedicatedServer, Is.True);
                Assert.That(coordinator.CurrentRoom.Members.Count, Is.EqualTo(0));

                // Disband bumps generation, clears code, publishes closed marker, fires RoomDisbanded once.
                OperationResult disband = await coordinator.DisbandRoomAsync(CancellationToken.None);
                Assert.That(disband.Succeeded, Is.True);
                RoomSnapshot lastPublished = platform.PublishedRooms[platform.PublishedRooms.Count - 1];
                Assert.That(lastPublished.ClosedReason, Is.EqualTo(RoomClosedReason.HostDisbanded));
                Assert.That(lastPublished.SessionGeneration, Is.EqualTo(2));
                Assert.That(lastPublished.RoomCode, Is.EqualTo(string.Empty));
                Assert.That(lastPublished.IsJoinable, Is.False);
                Assert.That(game.EndedReasons, Is.EqualTo(new[] { SessionEndReason.RoomDisbanded }));
            }
            finally
            {
                await coordinator.DisposeAsync();
            }
        }

        [Test]
        public async Task Coordinator_TerminalKickDuringReconnectDelayAndLobbyPhases_NeverClobberedByCancelled()
        {
            // 1) Terminal kick during active ReconnectClientAsync Task.Delay must NOT be clobbered by OperationCanceledException -> Cancelled.
            var config = new FakeSessionSettings
            {
                ReconnectRetryIntervals = new[] { TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5) },
                ReconnectHardDeadline = TimeSpan.FromSeconds(30),
                ReconnectGracePeriod = TimeSpan.FromSeconds(35)
            };
            var platform = new FakePlatformRoomService
            {
                LocalUser = TestData.Guest,
                JoinResult = OperationResult<RoomSnapshot>.Success(TestData.CreateRoom(TestData.Guest))
            };
            var driver = new FakeDedicatedDriver();
            var game = new RecordingGameAdapter();
            var coordinator = new MultiplayerSessionCoordinator(config, platform, driver, game);

            try
            {
                Assert.That((await coordinator.InitializeAsync(CancellationToken.None)).Succeeded, Is.True);
                Assert.That((await coordinator.JoinRoomAsync(new RoomId("room-1"), CancellationToken.None)).Succeeded, Is.True);
                RoomSnapshot inGame = coordinator.CurrentRoom.WithSession(2, SessionPhase.InGame, true, false);
                platform.EmitRoomEvent(new PlatformRoomEvent(RoomEventType.RoomUpdated, inGame.Id, 2, inGame, default));

                driver.Emit(new ConnectionEvent(ConnectionEventType.LocalDisconnected, TestData.Guest.Id, MultiplayerErrorCode.TransportFailed, "drop"));
                Assert.That(coordinator.Phase, Is.EqualTo(SessionPhase.Reconnecting));

                int startsBefore = driver.ClientStartCalls;
                Task<OperationResult> reconnectTask = coordinator.ReconnectClientAsync(CancellationToken.None);

                // Authoritative kick arrives while ReconnectClientAsync is awaiting attempt delay.
                coordinator.NotifyAuthoritativeTerminalState(
                    SessionEndReason.KickedByHost,
                    OperationResult.Failure(MultiplayerErrorCode.KickedByHost, "multiplayer.error.kicked_by_host"));

                OperationResult reconnectResult = await reconnectTask;
                Assert.That(reconnectResult.ErrorCode, Is.EqualTo(MultiplayerErrorCode.KickedByHost));
                Assert.That(coordinator.GetSnapshot().LastResult.ErrorCode, Is.EqualTo(MultiplayerErrorCode.KickedByHost));
                Assert.That(driver.ClientStartCalls, Is.EqualTo(startsBefore));
                Assert.That(coordinator.Phase, Is.EqualTo(SessionPhase.Recovery));

                Assert.That((await coordinator.LeaveAsync(CancellationToken.None)).Succeeded, Is.True);
                Assert.That(game.EndedReasons, Is.EqualTo(new[] { SessionEndReason.KickedByHost }));

                // 2) Lobby disconnect (Ready phase) enters Recovery instead of being ignored.
                Assert.That((await coordinator.JoinRoomAsync(new RoomId("room-1"), CancellationToken.None)).Succeeded, Is.True);
                Assert.That(coordinator.Phase, Is.EqualTo(SessionPhase.Ready));
                driver.Emit(new ConnectionEvent(ConnectionEventType.LocalDisconnected, TestData.Guest.Id, MultiplayerErrorCode.TransportFailed, "lobby.drop"));
                Assert.That(coordinator.Phase, Is.EqualTo(SessionPhase.Recovery));
                Assert.That((await coordinator.LeaveAsync(CancellationToken.None)).Succeeded, Is.True);

                // 3) Authoritative kick during JoiningRoom terminates cleanly into Recovery.
                var joinGate = new TaskCompletionSource<OperationResult<RoomSnapshot>>();
                platform.JoinHandler = (_, _) => joinGate.Task;
                Task<OperationResult<RoomSnapshot>> joiningTask = coordinator.JoinRoomAsync(new RoomId("room-1"), CancellationToken.None);
                Assert.That(coordinator.Phase, Is.EqualTo(SessionPhase.JoiningRoom));
                coordinator.NotifyAuthoritativeTerminalState(
                    SessionEndReason.RoomDisbanded,
                    OperationResult.Failure(MultiplayerErrorCode.RoomDisbanded, "multiplayer.error.room_disbanded"));
                joinGate.SetResult(OperationResult<RoomSnapshot>.Success(TestData.CreateRoom(TestData.Guest)));
                OperationResult<RoomSnapshot> joinResult = await joiningTask;
                Assert.That(joinResult.ErrorCode, Is.EqualTo(MultiplayerErrorCode.RoomDisbanded));
                Assert.That(coordinator.Phase, Is.EqualTo(SessionPhase.Recovery));
            }
            finally
            {
                await coordinator.DisposeAsync();
            }
        }

        [Test]
        public async Task Coordinator_CancelReconnectDuringSynchronizing_TransitionsToRecovery()
        {
            var config = new FakeSessionSettings { ReconnectRetryIntervals = new[] { TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero } };
            var platform = new FakePlatformRoomService
            {
                LocalUser = TestData.Guest,
                JoinResult = OperationResult<RoomSnapshot>.Success(TestData.CreateRoom(TestData.Guest))
            };
            var driver = new FakeDedicatedDriver();
            var game = new RecordingGameAdapter();
            var coordinator = new MultiplayerSessionCoordinator(config, platform, driver, game);

            try
            {
                Assert.That((await coordinator.InitializeAsync(CancellationToken.None)).Succeeded, Is.True);
                Assert.That((await coordinator.JoinRoomAsync(new RoomId("room-1"), CancellationToken.None)).Succeeded, Is.True);
                RoomSnapshot inGame = coordinator.CurrentRoom.WithSession(2, SessionPhase.InGame, true, false);
                platform.EmitRoomEvent(new PlatformRoomEvent(RoomEventType.RoomUpdated, inGame.Id, 2, inGame, default));

                driver.Emit(new ConnectionEvent(ConnectionEventType.LocalDisconnected, TestData.Guest.Id, MultiplayerErrorCode.TransportFailed, "drop"));
                var syncEntered = new TaskCompletionSource<bool>();
                var syncGate = new TaskCompletionSource<OperationResult>();
                game.SyncLocalHandler = (_, token) =>
                {
                    syncEntered.TrySetResult(true);
                    token.Register(() => syncGate.TrySetCanceled(token));
                    return syncGate.Task;
                };

                Task<OperationResult> reconnectTask = coordinator.ReconnectClientAsync(CancellationToken.None);
                Task entered = await Task.WhenAny(syncEntered.Task, Task.Delay(TimeSpan.FromSeconds(2)));
                Assert.That(entered, Is.SameAs(syncEntered.Task));
                Assert.That(coordinator.Phase, Is.EqualTo(SessionPhase.Synchronizing));

                OperationResult cancel = coordinator.CancelReconnect();
                Assert.That(cancel.ErrorCode, Is.EqualTo(MultiplayerErrorCode.Cancelled));
                Assert.That(coordinator.Phase, Is.EqualTo(SessionPhase.Recovery));
                OperationResult reconnectResult = await reconnectTask;
                Assert.That(reconnectResult.Succeeded, Is.False);
            }
            finally
            {
                await coordinator.DisposeAsync();
            }
        }

        [Test]
        public async Task Coordinator_IntentionalLeaveWithSynchronousClosedEvent_DoesNotTriggerFalseRoomDisbanded()
        {
            var config = new FakeSessionSettings();
            var platform = new ClosedOnLeavePlatformService
            {
                LocalUser = TestData.Host,
                CreateResult = OperationResult<RoomSnapshot>.Success(TestData.CreateRoom(TestData.Host))
            };
            var driver = new FakeDedicatedDriver();
            var game = new RecordingGameAdapter();
            var coordinator = new MultiplayerSessionCoordinator(config, platform, driver, game);
            var vm = new MultiplayerLobbyViewModel(config);
            var errorNotifications = new List<MultiplayerUiNotification>();
            vm.NotificationRaised += n =>
            {
                if (n.Severity == MultiplayerNotificationSeverity.Error)
                    errorNotifications.Add(n);
            };
            coordinator.Changed += () => vm.ApplySnapshot(coordinator.GetSnapshot());

            try
            {
                Assert.That((await coordinator.InitializeAsync(CancellationToken.None)).Succeeded, Is.True);
                Assert.That((await coordinator.CreateRoomAsync(CancellationToken.None)).Succeeded, Is.True);

                // Even when platform.LeaveAsync synchronously raises RoomEventType.Closed, intentional leave succeeds cleanly.
                OperationResult leaveResult = await coordinator.LeaveAsync(CancellationToken.None);
                Assert.That(leaveResult.Succeeded, Is.True);
                Assert.That(coordinator.Phase, Is.EqualTo(SessionPhase.Idle));
                Assert.That(coordinator.TerminalEndReason.HasValue, Is.False);
                Assert.That(coordinator.GetSnapshot().LastResult.ErrorCode, Is.EqualTo(MultiplayerErrorCode.None));
                Assert.That(game.EndedReasons, Is.EqualTo(new[] { SessionEndReason.IntentionalLeave }));
                Assert.That(errorNotifications.Count, Is.EqualTo(0));
            }
            finally
            {
                await coordinator.DisposeAsync();
            }
        }

        [Test]
        public async Task Coordinator_MergeConnectionPhases_ClearsGraceAndBotCountsToZeroWhenReconnectedOrRemoved()
        {
            var config = new FakeSessionSettings { MaxPlayers = 4, MinimumPlayersToStart = 2 };
            var bot = new RoomMember(new PlatformUser(new PlatformUserId("bot:2"), "Bot"), MemberConnectionPhase.Ready, false, 2, RoomSeatKind.Bot, "ai_1");
            var initialRoom = new RoomSnapshot(
                new RoomId("room-merge"),
                TestData.Host.Id,
                new[]
                {
                    new RoomMember(TestData.Host, MemberConnectionPhase.Ready, true, 0),
                    new RoomMember(TestData.Guest, MemberConnectionPhase.Disconnected, false, 1),
                    bot
                },
                4,
                RoomVisibility.FriendsOnly,
                true,
                "test-product", "1", "game-1", "content-1", "build-1", "gallery-room",
                new SessionId("sess-merge"),
                1,
                SessionPhase.InRoom,
                false,
                string.Empty,
                default,
                new RoomSnapshotMetadata("MRG234", RoomClosedReason.None, SessionTopology.ListenHost, botCount: 1, graceReservedCount: 1));

            var platform = new FakePlatformRoomService
            {
                LocalUser = TestData.Host,
                CreateResult = OperationResult<RoomSnapshot>.Success(initialRoom)
            };
            var driver = new FakeDedicatedDriver();
            var game = new RecordingGameAdapter();
            var coordinator = new MultiplayerSessionCoordinator(config, platform, driver, game);

            try
            {
                Assert.That((await coordinator.InitializeAsync(CancellationToken.None)).Succeeded, Is.True);
                Assert.That((await coordinator.CreateRoomAsync(CancellationToken.None)).Succeeded, Is.True);
                Assert.That(coordinator.CurrentRoom.Metadata.GraceReservedCount, Is.EqualTo(1));
                Assert.That(coordinator.CurrentRoom.Metadata.BotCount, Is.EqualTo(1));

                // Guest reconnects (GraceReservedCount -> 0) and Bot is removed (BotCount -> 0).
                var clearedIncoming = new RoomSnapshot(
                    initialRoom.Id,
                    initialRoom.HostId,
                    new[]
                    {
                        new RoomMember(TestData.Host, MemberConnectionPhase.Ready, true, 0),
                        new RoomMember(TestData.Guest, MemberConnectionPhase.Ready, false, 1)
                    },
                    4,
                    initialRoom.Visibility,
                    true,
                    "test-product", "1", "game-1", "content-1", "build-1", "gallery-room",
                    initialRoom.SessionId,
                    initialRoom.SessionGeneration,
                    SessionPhase.Ready,
                    false,
                    string.Empty,
                    default,
                    new RoomSnapshotMetadata("MRG234", RoomClosedReason.None, SessionTopology.ListenHost, botCount: 0, graceReservedCount: 0));

                platform.EmitRoomEvent(new PlatformRoomEvent(
                    RoomEventType.RoomUpdated, clearedIncoming.Id, clearedIncoming.SessionGeneration, clearedIncoming, default));

                Assert.That(coordinator.CurrentRoom.Metadata.GraceReservedCount, Is.EqualTo(0));
                Assert.That(coordinator.CurrentRoom.Metadata.BotCount, Is.EqualTo(0));
                Assert.That(coordinator.CurrentRoom.GetCapacitySummary().EffectiveOpenSlots, Is.EqualTo(2));

                // Synchronize guest -> transitions to Ready and ViewState.CanStart becomes true (not permanently bricked!).
                Assert.That((await coordinator.SynchronizePeerAsync(TestData.GuestPeer(), CancellationToken.None)).Succeeded, Is.True);
                Assert.That(coordinator.Phase, Is.EqualTo(SessionPhase.Ready));
                MultiplayerViewState viewState = MultiplayerViewState.Create(coordinator.GetSnapshot(), config);
                Assert.That(viewState.CanStart, Is.True);
                Assert.That(viewState.EffectiveOpenSlots, Is.EqualTo(2));
            }
            finally
            {
                await coordinator.DisposeAsync();
            }
        }

        [Test]
        public async Task Coordinator_TerminalDuringJoiningRoomWithNullRoom_AllowsCanLeaveAndCleansUpToIdle()
        {
            var config = new FakeSessionSettings();
            var platform = new FakePlatformRoomService { LocalUser = TestData.Guest };
            var joinGate = new TaskCompletionSource<OperationResult<RoomSnapshot>>();
            platform.JoinHandler = (_, _) => joinGate.Task;
            var driver = new FakeDedicatedDriver();
            var game = new RecordingGameAdapter();
            var coordinator = new MultiplayerSessionCoordinator(config, platform, driver, game);

            try
            {
                Assert.That((await coordinator.InitializeAsync(CancellationToken.None)).Succeeded, Is.True);
                Task<OperationResult<RoomSnapshot>> joiningTask = coordinator.JoinRoomAsync(new RoomId("room-1"), CancellationToken.None);
                Assert.That(coordinator.Phase, Is.EqualTo(SessionPhase.JoiningRoom));

                coordinator.NotifyAuthoritativeTerminalState(
                    SessionEndReason.KickedByHost,
                    OperationResult.Failure(MultiplayerErrorCode.KickedByHost, "multiplayer.error.kicked_by_host"));

                // Case A: JoinAsync fails so _room stays null after OperationInProgress completes -> CanLeave MUST be true (no soft-lock!).
                joinGate.SetResult(OperationResult<RoomSnapshot>.Failure(MultiplayerErrorCode.JoinFailed, "late.join.fail"));
                Assert.That((await joiningTask).ErrorCode, Is.EqualTo(MultiplayerErrorCode.KickedByHost));
                Assert.That(coordinator.Phase, Is.EqualTo(SessionPhase.Recovery));
                Assert.That(coordinator.CurrentRoom, Is.Null);
                Assert.That(MultiplayerViewState.Create(coordinator.GetSnapshot(), config).CanLeave, Is.True);
                Assert.That((await coordinator.LeaveAsync(CancellationToken.None)).Succeeded, Is.True);
                Assert.That(coordinator.Phase, Is.EqualTo(SessionPhase.Idle));
                Assert.That(game.EndedReasons, Is.EqualTo(new[] { SessionEndReason.KickedByHost }));

                // Case B: JoinAsync succeeds right after terminal arrival -> retains join.Value for cleanup and LeaveAsync returns to Idle.
                var joinGate2 = new TaskCompletionSource<OperationResult<RoomSnapshot>>();
                platform.JoinHandler = (_, _) => joinGate2.Task;
                Task<OperationResult<RoomSnapshot>> joiningTask2 = coordinator.JoinRoomAsync(new RoomId("room-1"), CancellationToken.None);
                coordinator.NotifyAuthoritativeTerminalState(
                    SessionEndReason.RoomDisbanded,
                    OperationResult.Failure(MultiplayerErrorCode.RoomDisbanded, "multiplayer.error.room_disbanded"));
                RoomSnapshot joined = TestData.CreateRoom(TestData.Guest);
                joinGate2.SetResult(OperationResult<RoomSnapshot>.Success(joined));
                Assert.That((await joiningTask2).ErrorCode, Is.EqualTo(MultiplayerErrorCode.RoomDisbanded));
                Assert.That(coordinator.CurrentRoom, Is.SameAs(joined));
                Assert.That(MultiplayerViewState.Create(coordinator.GetSnapshot(), config).CanLeave, Is.True);
                Assert.That((await coordinator.LeaveAsync(CancellationToken.None)).Succeeded, Is.True);
                Assert.That(coordinator.Phase, Is.EqualTo(SessionPhase.Idle));
                Assert.That(game.EndedReasons, Is.EqualTo(new[] { SessionEndReason.KickedByHost, SessionEndReason.RoomDisbanded }));
            }
            finally
            {
                await coordinator.DisposeAsync();
            }
        }

        [Test]
        public async Task ModerationAndCoordinator_NormalizePaddedUserIdsAndSkipBotGuardPollution()
        {
            // 1) RoomModerationAuthority kicking a Bot seat revokes it WITHOUT adding synthetic bot ID to HostKickedPeerGuard.
            var registry = new AuthenticatedSeatRegistry(maxSeats: 4, initialEpoch: 1u);
            var guard = new HostKickedPeerGuard();
            var sessionId = new SessionId("sess-bot-kick");
            Assert.That(registry.TryBindSeat(1, TestData.Host.Id, "Host", true, out _, out _), Is.True);
            Assert.That(registry.TryBindBotSeat("easy_ai", "Bot1", out SeatRecord botSeat, out _), Is.True);
            var moderation = new RoomModerationAuthority(registry, guard, sessionId, TestData.Host.Id, SessionTopology.ListenHost);

            var botTarget = new KickTargetDescriptor(sessionId, 1u, botSeat.SeatIndex, botSeat.UserId, botSeat.OccupancyGeneration);
            Assert.That(moderation.TryPrepareKick(ModerationActorKind.Host, TestData.Host.Id, botTarget, out SeatRecord revokedBot, out OperationResult kickBotRes), Is.True);
            Assert.That(kickBotRes.Succeeded, Is.True);
            Assert.That(revokedBot.IsBot, Is.True);
            Assert.That(guard.ActiveEntryCount, Is.EqualTo(0));

            // 2) Coordinator CancelPeerRecoveryForRevocation with padded whitespace ID cancels untrimmed peer restore.
            var config = new FakeSessionSettings();
            var platform = new FakePlatformRoomService
            {
                LocalUser = TestData.Host,
                CreateResult = OperationResult<RoomSnapshot>.Success(TestData.CreateRoom(TestData.Host))
            };
            var driver = new FakeDedicatedDriver();
            var game = new RecordingGameAdapter();
            var coordinator = new MultiplayerSessionCoordinator(config, platform, driver, game);
            try
            {
                Assert.That((await coordinator.InitializeAsync(CancellationToken.None)).Succeeded, Is.True);
                Assert.That((await coordinator.CreateRoomAsync(CancellationToken.None)).Succeeded, Is.True);
                Assert.That((await coordinator.SynchronizePeerAsync(TestData.GuestPeer(), CancellationToken.None)).Succeeded, Is.True);
                Assert.That((await coordinator.StartGameAsync(CancellationToken.None)).Succeeded, Is.True);

                bool cancelled = false;
                var gate = new TaskCompletionSource<OperationResult>();
                game.RestoreHandler = (_, token) =>
                {
                    token.Register(() => { cancelled = true; gate.TrySetCanceled(token); });
                    return gate.Task;
                };

                Task<OperationResult> restoreTask = coordinator.RestorePeerAsync(TestData.GuestPeer(), CancellationToken.None);
                coordinator.CancelPeerRecoveryForRevocation(new PlatformUserId("  " + TestData.Guest.Id.Value + "  "));

                Assert.That(cancelled, Is.True);
                Assert.That((await restoreTask).ErrorCode, Is.EqualTo(MultiplayerErrorCode.KickedByHost));
                driver.Emit(new ConnectionEvent(ConnectionEventType.PeerDisconnected, TestData.Guest.Id, MultiplayerErrorCode.TransportFailed, "late"));
                Assert.That(game.DisconnectedPeers.Count, Is.EqualTo(0));
            }
            finally
            {
                await coordinator.DisposeAsync();
            }
        }

        [Test]
        public async Task Coordinator_LobbyKickReEvaluatesInRoomAndReadyTransitionsBidirectionally()
        {
            var config = new FakeSessionSettings { MinimumPlayersToStart = 2, MaxPlayers = 4 };
            var guest2 = new PlatformUser(new PlatformUserId("guest-2"), "Guest2");

            // Case (a): [Host(Ready), Guest(Ready), Guest2(LobbyOnly)] in InRoom -> kicking Guest2 transitions InRoom -> Ready!
            var roomA = new RoomSnapshot(
                new RoomId("room-kick-a"),
                TestData.Host.Id,
                new[]
                {
                    new RoomMember(TestData.Host, MemberConnectionPhase.Ready, true, 0),
                    new RoomMember(TestData.Guest, MemberConnectionPhase.LobbyOnly, false, 1),
                    new RoomMember(guest2, MemberConnectionPhase.LobbyOnly, false, 2)
                },
                4,
                RoomVisibility.FriendsOnly,
                true,
                "test-product", "1", "game-1", "content-1", "build-1", "gallery-room",
                new SessionId("sess-kick-a"),
                1,
                SessionPhase.InRoom,
                false);

            var platform = new FakePlatformRoomService
            {
                LocalUser = TestData.Host,
                CreateResult = OperationResult<RoomSnapshot>.Success(roomA)
            };
            var driver = new FakeDedicatedDriver();
            var game = new RecordingGameAdapter();
            var coordinator = new MultiplayerSessionCoordinator(config, platform, driver, game);

            try
            {
                Assert.That((await coordinator.InitializeAsync(CancellationToken.None)).Succeeded, Is.True);
                Assert.That((await coordinator.CreateRoomAsync(CancellationToken.None)).Succeeded, Is.True);
                // Synchronize Guest1 while Guest2 is still LobbyOnly -> stays InRoom.
                Assert.That((await coordinator.SynchronizePeerAsync(TestData.GuestPeer(), CancellationToken.None)).Succeeded, Is.True);
                Assert.That(coordinator.Phase, Is.EqualTo(SessionPhase.InRoom));

                // Kick last unready member (Guest2) -> immediately transitions InRoom -> Ready!
                coordinator.CancelPeerRecoveryForRevocation(guest2.Id);
                Assert.That(coordinator.Phase, Is.EqualTo(SessionPhase.Ready));
                Assert.That(coordinator.CurrentRoom.Phase, Is.EqualTo(SessionPhase.Ready));
                Assert.That(coordinator.CurrentRoom.Members.Count, Is.EqualTo(2));

                // Case (b): Kick Guest1 while Ready -> drops below MinimumPlayersToStart (2) -> transitions Ready -> InRoom!
                coordinator.CancelPeerRecoveryForRevocation(TestData.Guest.Id);
                Assert.That(coordinator.Phase, Is.EqualTo(SessionPhase.InRoom));
                Assert.That(coordinator.CurrentRoom.Phase, Is.EqualTo(SessionPhase.InRoom));
                Assert.That(coordinator.CurrentRoom.Members.Count, Is.EqualTo(1));
            }
            finally
            {
                await coordinator.DisposeAsync();
            }
        }

        [Test]
        public async Task Coordinator_ConcurrentRestorePeerAndCancelRevocation_NeverResurrectsRevokedPeer()
        {
            var config = new FakeSessionSettings { MinimumPlayersToStart = 2, MaxPlayers = 4 };
            for (int iteration = 0; iteration < 20; iteration++)
            {
                var room = new RoomSnapshot(
                    new RoomId("room-race-" + iteration),
                    TestData.Host.Id,
                    new[]
                    {
                        new RoomMember(TestData.Host, MemberConnectionPhase.Ready, true, 0),
                        new RoomMember(TestData.Guest, MemberConnectionPhase.Ready, false, 1)
                    },
                    4,
                    RoomVisibility.FriendsOnly,
                    true,
                    "test-product", "1", "game-1", "content-1", "build-1", "gallery-room",
                    new SessionId("sess-race-" + iteration),
                    1,
                    SessionPhase.InRoom,
                    false);

                var platform = new FakePlatformRoomService
                {
                    LocalUser = TestData.Host,
                    CreateResult = OperationResult<RoomSnapshot>.Success(room)
                };
                var driver = new FakeDedicatedDriver();
                var game = new RecordingGameAdapter();
                var coordinator = new MultiplayerSessionCoordinator(config, platform, driver, game);

                try
                {
                    Assert.That((await coordinator.InitializeAsync(CancellationToken.None)).Succeeded, Is.True);
                    Assert.That((await coordinator.CreateRoomAsync(CancellationToken.None)).Succeeded, Is.True);
                    Assert.That((await coordinator.SynchronizePeerAsync(TestData.GuestPeer(), CancellationToken.None)).Succeeded, Is.True);
                    Assert.That((await coordinator.StartGameAsync(CancellationToken.None)).Succeeded, Is.True);

                    var barrier = new ManualResetEventSlim(false);
                    var restoreStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    game.RestoreHandler = async (_, __) =>
                    {
                        restoreStarted.TrySetResult(true);
                        await Task.Run(() => barrier.Wait());
                        return OperationResult.Success();
                    };

                    Task<OperationResult> restoreTask = coordinator.RestorePeerAsync(TestData.GuestPeer(), CancellationToken.None);
                    await restoreStarted.Task;

                    Task kickTask = Task.Run(() =>
                    {
                        barrier.Wait();
                        coordinator.CancelPeerRecoveryForRevocation(TestData.Guest.Id);
                    });

                    barrier.Set();
                    await Task.WhenAll(restoreTask, kickTask);

                    // Regardless of interleaving, the revoked peer MUST NEVER remain in coordinator.CurrentRoom!
                    RoomSnapshot finalRoom = coordinator.CurrentRoom;
                    Assert.That(finalRoom, Is.Not.Null);
                    for (int i = 0; i < finalRoom.Members.Count; i++)
                    {
                        Assert.That(finalRoom.Members[i].User.Id, Is.Not.EqualTo(TestData.Guest.Id),
                            "Revoked peer was resurrected on iteration " + iteration);
                    }
                }
                finally
                {
                    await coordinator.DisposeAsync();
                }
            }
        }

        [Test]
        public async Task Coordinator_DedicatedServerSynchronizesPeersStartsGameAndPassesDedicatedContextToPrepare()
        {
            var config = new FakeSessionSettings { MinimumPlayersToStart = 2, MaxPlayers = 8 };
            var player1 = new PlatformUser(new PlatformUserId("dedi-p1"), "Player1");
            var player2 = new PlatformUser(new PlatformUserId("dedi-p2"), "Player2");

            var dedicatedRoom = new RoomSnapshot(
                new RoomId("dedi-full"),
                default(PlatformUserId),
                Array.Empty<RoomMember>(),
                8,
                RoomVisibility.Public,
                true,
                "test-product", "1", "game-1", "content-1", "build-1", "gallery-room",
                new SessionId("sess-dedi-full"),
                1,
                SessionPhase.InRoom,
                false,
                "0.0.0.0:7770",
                default,
                new RoomSnapshotMetadata("DEDI99", RoomClosedReason.None, SessionTopology.DedicatedServer));

            var platform = new FakePlatformRoomService
            {
                LocalUser = default(PlatformUser),
                CreateResult = OperationResult<RoomSnapshot>.Success(dedicatedRoom)
            };
            var driver = new FakeDedicatedDriver();
            var game = new RecordingGameAdapter();
            var coordinator = new MultiplayerSessionCoordinator(config, platform, driver, game);

            try
            {
                Assert.That((await coordinator.InitializeAsync(CancellationToken.None)).Succeeded, Is.True);
                Assert.That((await coordinator.StartDedicatedServerAsync(CancellationToken.None)).Succeeded, Is.True);
                Assert.That(coordinator.Phase, Is.EqualTo(SessionPhase.InRoom));
                Assert.That(coordinator.AuthorityRole, Is.EqualTo(AuthorityRole.DedicatedServer));

                // Two remote human peers join the dedicated room and synchronize -> Ready.
                RoomSnapshot withTwoPeers = coordinator.CurrentRoom.WithMembers(new[]
                {
                    new RoomMember(player1, MemberConnectionPhase.Connected, false, 0),
                    new RoomMember(player2, MemberConnectionPhase.Connected, false, 1)
                });
                platform.EmitRoomEvent(new PlatformRoomEvent(
                    RoomEventType.MemberJoined, withTwoPeers.Id, withTwoPeers.SessionGeneration, withTwoPeers, player2.Id));

                Assert.That((await coordinator.SynchronizePeerAsync(new MultiplayerPeer(player1, 0), CancellationToken.None)).Succeeded, Is.True);
                Assert.That(coordinator.Phase, Is.EqualTo(SessionPhase.InRoom));

                Assert.That((await coordinator.SynchronizePeerAsync(new MultiplayerPeer(player2, 1), CancellationToken.None)).Succeeded, Is.True);
                Assert.That(coordinator.Phase, Is.EqualTo(SessionPhase.Ready));

                // StartGameAsync transitions DedicatedServer to InGame and passes AuthorityRole.DedicatedServer + default(PlatformUser).
                OperationResult startResult = await coordinator.StartGameAsync(CancellationToken.None);
                Assert.That(startResult.Succeeded, Is.True);
                Assert.That(coordinator.Phase, Is.EqualTo(SessionPhase.InGame));
                Assert.That(game.LastPrepareContext.AuthorityRole, Is.EqualTo(AuthorityRole.DedicatedServer));
                Assert.That(game.LastPrepareContext.IsDedicatedServer, Is.True);
                Assert.That(game.LastPrepareContext.IsHost, Is.True);
                Assert.That(game.LastPrepareContext.LocalUser, Is.EqualTo(default(PlatformUser)));
                Assert.That(game.LastPrepareContext.LocalUser.Id.IsEmpty, Is.True);
                Assert.That(string.IsNullOrEmpty(game.LastPrepareContext.LocalUser.DisplayName), Is.True);
            }
            finally
            {
                await coordinator.DisposeAsync();
            }
        }

        private sealed class ClosedOnLeavePlatformService : IPlatformRoomService, IRoomStatePublisher
        {
            public bool IsAvailable => true;
            public string UnavailableReasonKey => string.Empty;
            public PlatformUser LocalUser { get; set; }
            public RoomSnapshot CurrentRoom { get; private set; }
            public OperationResult<RoomSnapshot> CreateResult { get; set; }
            public event Action<PlatformRoomEvent> RoomEvent;
            public event Action<JoinRequest> JoinRequested { add { } remove { } }

            public Task<OperationResult<RoomSnapshot>> CreateAsync(RoomCreateOptions options, CancellationToken cancellationToken)
            {
                if (CreateResult.Succeeded) CurrentRoom = CreateResult.Value;
                return Task.FromResult(CreateResult);
            }

            public Task<OperationResult<RoomSnapshot>> JoinAsync(RoomId roomId, CancellationToken cancellationToken) =>
                Task.FromResult(OperationResult<RoomSnapshot>.Failure(MultiplayerErrorCode.RoomNotFound, "unused"));

            public Task<OperationResult> LeaveAsync(CancellationToken cancellationToken)
            {
                RoomSnapshot closing = CurrentRoom;
                CurrentRoom = null;
                if (closing != null)
                {
                    RoomEvent?.Invoke(new PlatformRoomEvent(
                        RoomEventType.Closed, closing.Id, closing.SessionGeneration, null, default));
                }

                return Task.FromResult(OperationResult.Success());
            }

            public OperationResult OpenInviteOverlay() => OperationResult.Success();
            public Task<OperationResult<RoomSnapshot>> RefreshAsync(CancellationToken cancellationToken) =>
                Task.FromResult(OperationResult<RoomSnapshot>.Failure(MultiplayerErrorCode.InvalidState, "unused"));
            public OperationResult PublishRoomState(RoomSnapshot room) { CurrentRoom = room; return OperationResult.Success(); }
            public ValueTask DisposeAsync() => default(ValueTask);
        }

        private sealed class ThrowingAuthorizer : IRemoteConnectionAuthorizer
        {
            public OperationResult AuthorizeRemoteUser(PlatformUserId userId) =>
                throw new InvalidOperationException("simulated auth failure");
        }
    }
}
