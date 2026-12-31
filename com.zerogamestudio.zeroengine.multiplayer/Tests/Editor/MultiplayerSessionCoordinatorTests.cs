using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace ZeroEngine.Multiplayer.Tests
{
    public sealed class MultiplayerSessionCoordinatorTests
    {
        private FakeSessionSettings _config;
        private FakePlatformRoomService _platform;
        private FakeConnectionDriver _driver;
        private FakeGameAdapter _game;
        private MultiplayerSessionCoordinator _coordinator;

        [SetUp]
        public void SetUp()
        {
            _config = new FakeSessionSettings
            {
                ReconnectRetryIntervals = new[] { System.TimeSpan.Zero, System.TimeSpan.Zero, System.TimeSpan.Zero }
            };
            _platform = new FakePlatformRoomService
            {
                LocalUser = TestData.Host,
                CreateResult = OperationResult<RoomSnapshot>.Success(TestData.CreateRoom(TestData.Host)),
                JoinResult = OperationResult<RoomSnapshot>.Success(TestData.CreateRoom(TestData.Guest))
            };
            _driver = new FakeConnectionDriver();
            _game = new FakeGameAdapter();
            _coordinator = new MultiplayerSessionCoordinator(_config, _platform, _driver, _game);
        }

        [TearDown]
        public void TearDown()
        {
            if (_coordinator != null)
            {
                _coordinator.DisposeAsync().GetAwaiter().GetResult();
            }

            _config = null;
        }

        [Test]
        public void CreateRoom_CompletesInStableHostRoom()
        {
            Assert.IsTrue(Complete(_coordinator.InitializeAsync(CancellationToken.None)).Succeeded);

            OperationResult<RoomSnapshot> result = Complete(
                _coordinator.CreateRoomAsync(CancellationToken.None));

            Assert.IsTrue(result.Succeeded);
            Assert.AreEqual(SessionPhase.InRoom, _coordinator.Phase);
            Assert.AreSame(result.Value, _coordinator.CurrentRoom);
            Assert.AreEqual(1, _driver.StartHostCalls);
            Assert.AreEqual(1, _game.PrepareCalls);
            Assert.AreEqual(1, _game.LocalSynchronizeCalls);
            Assert.AreEqual(RetryOperationKind.None, _coordinator.GetSnapshot().RetryOperation);
            Assert.AreEqual(SessionPhase.InRoom, _platform.PublishedRooms[0].Phase);
        }

        [Test]
        public void CreateRoom_RetryUsesTheCapturedPolicyAndNewCreateUsesItsOwnPolicy()
        {
            Assert.IsTrue(Complete(_coordinator.InitializeAsync(CancellationToken.None)).Succeeded);

            var suppliedMetadata = new Dictionary<string, string> { ["sample_mode"] = "coop" };
            Assert.That(RoomPasswordAccess.TryCreate("room-pass", out RoomPasswordAccess access, out _), Is.True);
            var attempts = new List<RoomCreateOptions>();
            _platform.CreateHandler = (options, _) =>
            {
                attempts.Add(options);
                return Task.FromResult(attempts.Count == 1
                    ? OperationResult<RoomSnapshot>.Failure(MultiplayerErrorCode.CreateFailed, "test.create_failed")
                    : _platform.CreateResult);
            };

            OperationResult<RoomSnapshot> failure = Complete(_coordinator.CreateRoomAsync(
                new RoomCreatePolicy(suppliedMetadata, access), CancellationToken.None));
            Assert.That(failure.ErrorCode, Is.EqualTo(MultiplayerErrorCode.CreateFailed));
            Assert.That(attempts, Has.Count.EqualTo(1));
            suppliedMetadata["sample_mode"] = "duel";

            Assert.That(Complete(_coordinator.RetryAsync(CancellationToken.None)).Succeeded, Is.True);
            Assert.That(attempts[0].Policy.CustomMetadata["sample_mode"], Is.EqualTo("coop"));
            Assert.That(attempts[1].Policy.CustomMetadata["sample_mode"], Is.EqualTo("coop"));
            Assert.That(attempts[1].Policy.PasswordAccess.Salt, Is.EqualTo(access.Salt));
            Assert.That(attempts[1].Policy.PasswordAccess.Matches("  room-pass  "), Is.True);
            Assert.That(attempts[1].Policy.PasswordAccess.Matches("wrong-pass"), Is.False);

            Assert.That(Complete(_coordinator.LeaveAsync(CancellationToken.None)).Succeeded, Is.True);
            Assert.That(Complete(_coordinator.CreateRoomAsync(
                new RoomCreatePolicy(suppliedMetadata), CancellationToken.None)).Succeeded, Is.True);
            Assert.That(attempts[2].Policy.CustomMetadata["sample_mode"], Is.EqualTo("duel"));
            Assert.That(attempts[2].Policy.PasswordAccess.IsLocked, Is.False);
        }

        [Test]
        public void CreateRoom_DefaultEntryForwardsTheDefaultVisibilityAndAnOpenPolicy()
        {
            Assert.IsTrue(Complete(_coordinator.InitializeAsync(CancellationToken.None)).Succeeded);

            RoomCreateOptions sent = default;
            _platform.CreateHandler = (options, _) =>
            {
                sent = options;
                return Task.FromResult(_platform.CreateResult);
            };

            Assert.That(Complete(_coordinator.CreateRoomAsync(CancellationToken.None)).Succeeded, Is.True);
            Assert.That(sent.Policy.CustomMetadata, Is.Empty);
            Assert.That(sent.Policy.PasswordAccess.IsLocked, Is.False);
            Assert.That(sent.Visibility, Is.EqualTo(_config.DefaultVisibility));
            Assert.That(sent.MaxMembers, Is.EqualTo(_config.MaxPlayers));
            Assert.That(sent.ProtocolVersion, Is.EqualTo(_config.ProtocolVersion));
        }

        [Test]
        public void CreateRoom_PeerConnectedDuringHostStartupSynchronizesAfterCreateCompletes()
        {
            _platform.CreateResult = OperationResult<RoomSnapshot>.Success(
                TestData.CreateRoom(
                    TestData.Host,
                    guestPhase: MemberConnectionPhase.Connected));
            _driver.StartHostAction = () => _driver.Emit(new ConnectionEvent(
                ConnectionEventType.PeerConnected,
                TestData.Guest.Id,
                MultiplayerErrorCode.None,
                string.Empty));
            Assert.IsTrue(Complete(_coordinator.InitializeAsync(CancellationToken.None)).Succeeded);

            OperationResult<RoomSnapshot> result = Complete(
                _coordinator.CreateRoomAsync(CancellationToken.None));

            Assert.IsTrue(result.Succeeded);
            Assert.AreEqual(1, _game.SynchronizeCalls);
            Assert.AreEqual(SessionPhase.Ready, _coordinator.Phase);
            Assert.AreEqual(
                MemberConnectionPhase.Ready,
                _coordinator.CurrentRoom.Members[1].ConnectionPhase);
        }

        [Test]
        public void CreateRoom_HostSynchronizationFailureCleansTransportAndLobby()
        {
            _game.LocalSynchronizeResult = OperationResult.Failure(
                MultiplayerErrorCode.SynchronizationFailed,
                "test.host_sync_failed");
            Assert.IsTrue(Complete(_coordinator.InitializeAsync(CancellationToken.None)).Succeeded);

            OperationResult<RoomSnapshot> result = Complete(
                _coordinator.CreateRoomAsync(CancellationToken.None));

            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual(MultiplayerErrorCode.SynchronizationFailed, result.ErrorCode);
            Assert.AreEqual(1, _driver.StopCalls);
            Assert.AreEqual(1, _platform.LeaveCalls);
            Assert.IsNull(_coordinator.CurrentRoom);
            Assert.AreEqual(SessionPhase.Failed, _coordinator.Phase);
        }

        [Test]
        public void CreateRoom_CleanupFailureBlocksRetryUntilLeaveSucceeds()
        {
            _game.LocalSynchronizeResult = OperationResult.Failure(
                MultiplayerErrorCode.SynchronizationFailed,
                "test.host_sync_failed");
            _driver.StopResult = OperationResult.Failure(
                MultiplayerErrorCode.LeaveFailed,
                "test.cleanup_stop_failed");
            Assert.IsTrue(Complete(_coordinator.InitializeAsync(CancellationToken.None)).Succeeded);

            OperationResult<RoomSnapshot> result = Complete(
                _coordinator.CreateRoomAsync(CancellationToken.None));
            OperationResult<RoomSnapshot> blocked = Complete(
                _coordinator.CreateRoomAsync(CancellationToken.None));

            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual("test.cleanup_stop_failed", result.MessageKey);
            Assert.AreEqual(MultiplayerErrorCode.InvalidState, blocked.ErrorCode);
            Assert.AreEqual("multiplayer.error.cleanup_required", blocked.MessageKey);

            _driver.StopResult = OperationResult.Success();
            Assert.IsTrue(Complete(_coordinator.LeaveAsync(CancellationToken.None)).Succeeded);
            _game.LocalSynchronizeResult = OperationResult.Success();
            Assert.IsTrue(Complete(_coordinator.CreateRoomAsync(CancellationToken.None)).Succeeded);
        }

        [Test]
        public void ConcurrentHighLevelOperation_ReturnsBusyWithoutChangingActiveFlow()
        {
            Assert.IsTrue(Complete(_coordinator.InitializeAsync(CancellationToken.None)).Succeeded);
            TaskCompletionSource<OperationResult<RoomSnapshot>> completion =
                new TaskCompletionSource<OperationResult<RoomSnapshot>>();
            _platform.CreateHandler = (options, token) => completion.Task;

            Task<OperationResult<RoomSnapshot>> createTask =
                _coordinator.CreateRoomAsync(CancellationToken.None);
            Assert.AreEqual(1, _platform.CreateCalls);

            OperationResult<RoomSnapshot> concurrentJoin =
                Complete(_coordinator.JoinRoomAsync(new RoomId("other-room"), CancellationToken.None));

            Assert.IsFalse(concurrentJoin.Succeeded);
            Assert.AreEqual(MultiplayerErrorCode.Busy, concurrentJoin.ErrorCode);
            Assert.AreEqual(SessionPhase.CreatingRoom, _coordinator.Phase);

            completion.SetResult(OperationResult<RoomSnapshot>.Success(TestData.CreateRoom(TestData.Host)));
            Assert.IsTrue(Complete(createTask).Succeeded);
            Assert.AreEqual(SessionPhase.InRoom, _coordinator.Phase);
        }

        [Test]
        public void CreateFailure_EntersFailedAndRetainsRetryIntent()
        {
            _platform.CreateResult = OperationResult<RoomSnapshot>.Failure(
                MultiplayerErrorCode.CreateFailed,
                "test.create_failed");
            Assert.IsTrue(Complete(_coordinator.InitializeAsync(CancellationToken.None)).Succeeded);

            OperationResult<RoomSnapshot> failed = Complete(
                _coordinator.CreateRoomAsync(CancellationToken.None));

            Assert.IsFalse(failed.Succeeded);
            Assert.AreEqual(SessionPhase.Failed, _coordinator.Phase);
            Assert.AreEqual(RetryOperationKind.CreateRoom, _coordinator.GetSnapshot().RetryOperation);

            _platform.CreateResult = OperationResult<RoomSnapshot>.Success(TestData.CreateRoom(TestData.Host));
            OperationResult<RoomSnapshot> retry = Complete(
                _coordinator.RetryAsync(CancellationToken.None));

            Assert.IsTrue(retry.Succeeded);
            Assert.AreEqual(SessionPhase.InRoom, _coordinator.Phase);
        }

        [Test]
        public void SuccessfulPlatformResultWithoutRoom_EntersFailedInsteadOfThrowing()
        {
            _platform.CreateResult = OperationResult<RoomSnapshot>.Success(null);
            Assert.IsTrue(Complete(_coordinator.InitializeAsync(CancellationToken.None)).Succeeded);

            OperationResult<RoomSnapshot> result =
                Complete(_coordinator.CreateRoomAsync(CancellationToken.None));

            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual(MultiplayerErrorCode.CreateFailed, result.ErrorCode);
            Assert.AreEqual(SessionPhase.Failed, _coordinator.Phase);
            Assert.IsNull(_coordinator.CurrentRoom);
        }

        [Test]
        public void CreateRoom_WithIncompleteGameCompatibilityFailsBeforePlatformCall()
        {
            _game.Compatibility = new CompatibilityDescriptor(
                "test-product",
                string.Empty,
                "content-1",
                "build-1",
                "gallery-room");
            Assert.IsTrue(Complete(_coordinator.InitializeAsync(CancellationToken.None)).Succeeded);

            OperationResult<RoomSnapshot> result = Complete(
                _coordinator.CreateRoomAsync(CancellationToken.None));

            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual(MultiplayerErrorCode.InvalidConfiguration, result.ErrorCode);
            Assert.AreEqual(SessionPhase.Failed, _coordinator.Phase);
            Assert.AreEqual(0, _platform.CreateCalls);
        }

        [Test]
        public void JoinCompatibilityFailure_LeavesPlatformAndEntersFailed()
        {
            _platform.LocalUser = TestData.Guest;
            _platform.JoinResult = OperationResult<RoomSnapshot>.Success(
                TestData.CreateRoom(TestData.Guest, productId: "different-product"));
            Assert.IsTrue(Complete(_coordinator.InitializeAsync(CancellationToken.None)).Succeeded);

            OperationResult<RoomSnapshot> result = Complete(_coordinator.JoinRoomAsync(
                new RoomId("room-1"),
                CancellationToken.None));

            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual(MultiplayerErrorCode.ProductMismatch, result.ErrorCode);
            Assert.AreEqual(SessionPhase.Failed, _coordinator.Phase);
            Assert.AreEqual(1, _platform.LeaveCalls);
        }

        [Test]
        public void JoinNonJoinableRoom_FailsBeforeStartingTransport()
        {
            _platform.LocalUser = TestData.Guest;
            _platform.JoinResult = OperationResult<RoomSnapshot>.Success(
                TestData.CreateRoom(TestData.Guest).WithSession(
                    2,
                    SessionPhase.InGame,
                    true,
                    false));
            Assert.IsTrue(Complete(_coordinator.InitializeAsync(CancellationToken.None)).Succeeded);

            OperationResult<RoomSnapshot> result = Complete(_coordinator.JoinRoomAsync(
                new RoomId("room-1"),
                CancellationToken.None));

            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual(MultiplayerErrorCode.RoomStarted, result.ErrorCode);
            Assert.AreEqual(0, _driver.StartClientCalls);
            Assert.AreEqual(1, _platform.LeaveCalls);
        }

        [Test]
        public void JoinSuccess_PreparesConnectsAndSynchronizesBeforeReady()
        {
            _platform.LocalUser = TestData.Guest;
            Assert.IsTrue(Complete(_coordinator.InitializeAsync(CancellationToken.None)).Succeeded);

            OperationResult<RoomSnapshot> join = Complete(_coordinator.JoinRoomAsync(
                new RoomId("room-1"),
                CancellationToken.None));

            Assert.IsTrue(join.Succeeded);
            Assert.AreEqual(SessionPhase.Ready, _coordinator.Phase);
            Assert.AreEqual(1, _game.PrepareCalls);
            Assert.AreEqual(1, _game.LocalSynchronizeCalls);
        }

        [Test]
        public void ConfirmedInviteFromExistingRoom_LeavesThenJoinsRequestedRoom()
        {
            Assert.IsTrue(Complete(_coordinator.InitializeAsync(CancellationToken.None)).Succeeded);
            Assert.IsTrue(Complete(_coordinator.CreateRoomAsync(CancellationToken.None)).Succeeded);
            _platform.LocalUser = TestData.Guest;
            _platform.EmitJoinRequest(new JoinRequest(new RoomId("invited-room"), TestData.Host));

            OperationResult<RoomSnapshot> result =
                Complete(_coordinator.AcceptJoinRequestAsync(CancellationToken.None));

            Assert.IsTrue(result.Succeeded);
            Assert.AreEqual(1, _platform.LeaveCalls);
            Assert.AreEqual(1, _platform.JoinCalls);
            Assert.AreEqual(SessionPhase.Ready, _coordinator.Phase);
        }

        [Test]
        public void RecoverableStartFailure_ReturnsReadyWithNewGeneration()
        {
            ReachReadyHost();
            long before = _coordinator.CurrentRoom.SessionGeneration;
            int publishCount = _platform.PublishedRooms.Count;
            _game.DefaultPrepareResult = OperationResult.Failure(
                MultiplayerErrorCode.SynchronizationFailed,
                "test.start_failed");

            OperationResult result = Complete(_coordinator.StartGameAsync(CancellationToken.None));

            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual(SessionPhase.Ready, _coordinator.Phase);
            Assert.AreEqual(before + 2, _coordinator.CurrentRoom.SessionGeneration);
            Assert.IsTrue(_coordinator.CurrentRoom.IsJoinable);
            Assert.AreEqual(SessionPhase.Starting, _platform.PublishedRooms[publishCount].Phase);
            Assert.AreEqual(before + 1, _platform.PublishedRooms[publishCount].SessionGeneration);
            Assert.AreEqual(SessionPhase.Ready, _platform.PublishedRooms[publishCount + 1].Phase);
            Assert.AreEqual(before + 2, _platform.PublishedRooms[publishCount + 1].SessionGeneration);
        }

        [Test]
        public void SuccessfulStart_PublishesStartingThenInGame()
        {
            ReachReadyHost();
            long before = _coordinator.CurrentRoom.SessionGeneration;
            int publishCount = _platform.PublishedRooms.Count;

            OperationResult result = Complete(_coordinator.StartGameAsync(CancellationToken.None));

            Assert.IsTrue(result.Succeeded);
            Assert.AreEqual(SessionPhase.Starting, _platform.PublishedRooms[publishCount].Phase);
            Assert.IsFalse(_platform.PublishedRooms[publishCount].IsJoinable);
            Assert.AreEqual(SessionPhase.InGame, _platform.PublishedRooms[publishCount + 1].Phase);
            Assert.AreEqual(before + 1, _platform.PublishedRooms[publishCount + 1].SessionGeneration);
        }

        [Test]
        public void Start_WhenRoomStateCannotBePublished_EntersFailed()
        {
            ReachReadyHost();
            _platform.PublishResult = OperationResult.Failure(
                MultiplayerErrorCode.PlatformUnavailable,
                "test.publish_failed");

            OperationResult result = Complete(_coordinator.StartGameAsync(CancellationToken.None));

            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual(MultiplayerErrorCode.PlatformUnavailable, result.ErrorCode);
            Assert.AreEqual(SessionPhase.Failed, _coordinator.Phase);
            Assert.AreEqual(SessionPhase.Failed, _coordinator.CurrentRoom.Phase);
            Assert.IsFalse(_coordinator.CurrentRoom.IsJoinable);
        }

        [Test]
        public void IntentionalLeave_CleanupFailureRemainsFailedUntilRetrySucceeds()
        {
            ReachInGameHost();
            _driver.EmitDisconnectOnStop = true;
            _driver.StopResult = OperationResult.Failure(
                MultiplayerErrorCode.LeaveFailed,
                "test.stop_failed");

            OperationResult result = Complete(_coordinator.LeaveAsync(CancellationToken.None));

            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual(SessionPhase.Failed, _coordinator.Phase);
            Assert.IsNotNull(_coordinator.CurrentRoom);
            Assert.AreEqual(0, _game.SessionEndedCalls);

            _driver.StopResult = OperationResult.Success();
            Assert.IsTrue(Complete(_coordinator.LeaveAsync(CancellationToken.None)).Succeeded);
            Assert.AreEqual(SessionPhase.Idle, _coordinator.Phase);
            Assert.IsNull(_coordinator.CurrentRoom);
            Assert.AreEqual(1, _game.SessionEndedCalls);
        }

        [Test]
        public void UnexpectedDisconnect_EntersReconnectAndCanBeCancelledToRecovery()
        {
            ReachInGameGuest();

            _driver.Emit(new ConnectionEvent(
                ConnectionEventType.LocalDisconnected,
                TestData.Guest.Id,
                MultiplayerErrorCode.TransportFailed,
                "test.connection_lost"));
            _coordinator.UpdateReconnectElapsed(System.TimeSpan.FromSeconds(3));

            Assert.AreEqual(SessionPhase.Reconnecting, _coordinator.Phase);
            Assert.AreEqual(System.TimeSpan.FromSeconds(15), _coordinator.GetSnapshot().ReconnectRemaining);

            OperationResult cancel = _coordinator.CancelReconnect();
            Assert.AreEqual(MultiplayerErrorCode.Cancelled, cancel.ErrorCode);
            Assert.AreEqual(SessionPhase.Recovery, _coordinator.Phase);
        }

        [Test]
        public void HostLeftDuringReconnect_EndsInRecoveryImmediately()
        {
            ReachInGameGuest();
            _driver.Emit(new ConnectionEvent(
                ConnectionEventType.LocalDisconnected,
                TestData.Guest.Id,
                MultiplayerErrorCode.TransportFailed,
                "test.connection_lost"));

            _driver.Emit(new ConnectionEvent(
                ConnectionEventType.LocalDisconnected,
                TestData.Guest.Id,
                MultiplayerErrorCode.HostLeft,
                "test.host_left"));

            Assert.AreEqual(SessionPhase.Recovery, _coordinator.Phase);
            Assert.AreEqual(MultiplayerErrorCode.HostLeft, _coordinator.GetSnapshot().LastResult.ErrorCode);
        }

        [Test]
        public void HostLeftRoomEvent_WithLaggingGeneration_StillEntersRecovery()
        {
            ReachInGameGuest();
            RoomSnapshot activeRoom = _coordinator.CurrentRoom;
            Assert.That(activeRoom, Is.Not.Null);
            long laggingGen = activeRoom.SessionGeneration > 1 ? activeRoom.SessionGeneration - 1 : 0;
            RoomSnapshot laggingSnapshot = activeRoom.WithSession(laggingGen, SessionPhase.InRoom, false, true);

            _platform.EmitRoomEvent(new PlatformRoomEvent(
                RoomEventType.HostLeft,
                activeRoom.Id,
                laggingGen,
                laggingSnapshot,
                activeRoom.HostId));

            Assert.AreEqual(SessionPhase.Recovery, _coordinator.Phase);
            Assert.AreEqual(MultiplayerErrorCode.HostLeft, _coordinator.GetSnapshot().LastResult.ErrorCode);
        }

        [Test]
        public void ClientReconnect_RestoresSameSessionAndReturnsToInGame()
        {
            ReachInGameGuest();
            _driver.Emit(new ConnectionEvent(
                ConnectionEventType.LocalDisconnected,
                TestData.Guest.Id,
                MultiplayerErrorCode.TransportFailed,
                "test.connection_lost"));

            OperationResult result = Complete(
                _coordinator.ReconnectClientAsync(CancellationToken.None));

            Assert.IsTrue(result.Succeeded);
            Assert.AreEqual(SessionPhase.InGame, _coordinator.Phase);
            Assert.AreEqual(2, _driver.StartClientCalls);
            Assert.AreEqual(2, _game.PrepareCalls);
            Assert.AreEqual(2, _game.LocalSynchronizeCalls);
            Assert.AreEqual(0, _coordinator.GetSnapshot().ReconnectAttempt);
            Assert.AreEqual(System.TimeSpan.Zero, _coordinator.GetSnapshot().ReconnectRemaining);
        }

        [Test]
        public void ClientReconnect_AcceptsStalePlatformDescriptorAfterAuthenticatedStart()
        {
            ReachReadyGuest();
            RoomSnapshot ready = _coordinator.CurrentRoom;
            Assert.IsTrue(_coordinator.ConfirmRemoteSessionStarted(
                ready.SessionId,
                ready.SessionGeneration + 1).Succeeded);
            Assert.Less(
                _platform.CurrentRoom.SessionGeneration,
                _coordinator.CurrentRoom.SessionGeneration);
            _driver.Emit(new ConnectionEvent(
                ConnectionEventType.LocalDisconnected,
                TestData.Guest.Id,
                MultiplayerErrorCode.TransportFailed,
                "test.connection_lost"));

            OperationResult result = Complete(
                _coordinator.ReconnectClientAsync(CancellationToken.None));

            Assert.IsTrue(result.Succeeded);
            Assert.AreEqual(SessionPhase.InGame, _coordinator.Phase);
            Assert.AreEqual(
                ready.SessionGeneration + 1,
                _coordinator.CurrentRoom.SessionGeneration);
        }

        [Test]
        public void ClientReconnect_AttemptsExhaustedReportsReconnectExpired()
        {
            ReachInGameGuest();
            _driver.Emit(new ConnectionEvent(
                ConnectionEventType.LocalDisconnected,
                TestData.Guest.Id,
                MultiplayerErrorCode.TransportFailed,
                "test.connection_lost"));
            _driver.StartClientResult = OperationResult.Failure(
                MultiplayerErrorCode.TransportFailed,
                "test.reconnect_failed");

            OperationResult result = Complete(
                _coordinator.ReconnectClientAsync(CancellationToken.None));

            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual(MultiplayerErrorCode.ReconnectExpired, result.ErrorCode);
            Assert.AreEqual(SessionPhase.Recovery, _coordinator.Phase);
            Assert.AreEqual(
                MultiplayerErrorCode.ReconnectExpired,
                _coordinator.GetSnapshot().LastResult.ErrorCode);
            Assert.AreEqual(4, _driver.StartClientCalls);
        }

        [Test]
        public void HostTransportFailure_EntersRecoveryWithoutClientReconnect()
        {
            ReachInGameHost();

            _driver.Emit(new ConnectionEvent(
                ConnectionEventType.Failed,
                TestData.Host.Id,
                MultiplayerErrorCode.TransportFailed,
                "test.server_failed"));

            Assert.AreEqual(SessionPhase.Recovery, _coordinator.Phase);
            Assert.AreEqual(MultiplayerErrorCode.TransportFailed,
                _coordinator.GetSnapshot().LastResult.ErrorCode);
        }

        [Test]
        public void HostPeerRejected_DoesNotTearDownInGameSession()
        {
            ReachInGameHost();

            _driver.Emit(new ConnectionEvent(
                ConnectionEventType.PeerRejected,
                TestData.Guest.Id,
                MultiplayerErrorCode.RoomStarted,
                "multiplayer.steam.room_not_joinable"));

            Assert.AreEqual(SessionPhase.InGame, _coordinator.Phase);
            Assert.IsNotNull(_coordinator.CurrentRoom);
        }

        [Test]
        public void ClientAcceptsHostStartGenerationAdvance()
        {
            ReachReadyGuest();
            long generation = _coordinator.CurrentRoom.SessionGeneration + 1;
            RoomSnapshot starting = _coordinator.CurrentRoom.WithSession(
                generation,
                SessionPhase.Starting,
                false,
                false);
            _platform.EmitRoomEvent(new PlatformRoomEvent(
                RoomEventType.RoomUpdated,
                starting.Id,
                starting.SessionGeneration,
                starting,
                default(PlatformUserId)));
            Assert.AreEqual(SessionPhase.Starting, _coordinator.Phase);

            RoomSnapshot inGame = starting.WithSession(
                generation,
                SessionPhase.InGame,
                true,
                false);
            _platform.EmitRoomEvent(new PlatformRoomEvent(
                RoomEventType.RoomUpdated,
                inGame.Id,
                inGame.SessionGeneration,
                inGame,
                default(PlatformUserId)));

            Assert.AreEqual(SessionPhase.InGame, _coordinator.Phase);
            Assert.AreEqual(generation, _coordinator.CurrentRoom.SessionGeneration);
        }

        [Test]
        public void ClientAcceptsAuthenticatedGameStartWithoutPlatformRoomUpdate()
        {
            ReachReadyGuest();
            RoomSnapshot ready = _coordinator.CurrentRoom;
            long generation = ready.SessionGeneration + 1;

            OperationResult result = _coordinator.ConfirmRemoteSessionStarted(
                ready.SessionId,
                generation);

            Assert.IsTrue(result.Succeeded);
            Assert.AreEqual(SessionPhase.InGame, _coordinator.Phase);
            Assert.AreEqual(generation, _coordinator.CurrentRoom.SessionGeneration);
            Assert.IsTrue(_coordinator.CurrentRoom.HasStarted);
        }

        [Test]
        public void ClientRejectsAuthenticatedGameStartWithoutGenerationAdvance()
        {
            ReachReadyGuest();
            RoomSnapshot ready = _coordinator.CurrentRoom;

            OperationResult result = _coordinator.ConfirmRemoteSessionStarted(
                ready.SessionId,
                ready.SessionGeneration);

            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual(MultiplayerErrorCode.SessionMismatch, result.ErrorCode);
            Assert.AreEqual(SessionPhase.Ready, _coordinator.Phase);
        }

        [Test]
        public void ClientAcceptsHostFailedGenerationAdvance()
        {
            ReachReadyGuest();
            long generation = _coordinator.CurrentRoom.SessionGeneration + 1;
            RoomSnapshot failed = _coordinator.CurrentRoom.WithSession(
                generation,
                SessionPhase.Failed,
                false,
                false);

            _platform.EmitRoomEvent(new PlatformRoomEvent(
                RoomEventType.RoomUpdated,
                failed.Id,
                failed.SessionGeneration,
                failed,
                default(PlatformUserId)));

            Assert.AreEqual(SessionPhase.Failed, _coordinator.Phase);
            Assert.AreEqual(
                MultiplayerErrorCode.SynchronizationFailed,
                _coordinator.GetSnapshot().LastResult.ErrorCode);
        }

        [Test]
        public void ServerPeerDisconnectAndExpiry_UseGameAdapterHooksWithoutChangingHostPhase()
        {
            ReachInGameHost();

            _driver.Emit(new ConnectionEvent(
                ConnectionEventType.PeerDisconnected,
                TestData.Guest.Id,
                MultiplayerErrorCode.TransportFailed,
                "test.peer_disconnected"));

            Assert.AreEqual(1, _game.PeerDisconnectedCalls);
            Assert.AreEqual(SessionPhase.InGame, _coordinator.Phase);
            Assert.AreEqual(
                MemberConnectionPhase.Disconnected,
                _coordinator.CurrentRoom.Members[1].ConnectionPhase);

            OperationResult expiry = _coordinator.ExpirePeerReconnect(TestData.GuestPeer());
            Assert.IsTrue(expiry.Succeeded);
            Assert.AreEqual(1, _game.ReconnectExpiredCalls);
            Assert.AreEqual(SessionPhase.InGame, _coordinator.Phase);
        }

        [Test]
        public void StaleRoomEvent_DoesNotReplaceCurrentSnapshot()
        {
            Assert.IsTrue(Complete(_coordinator.InitializeAsync(CancellationToken.None)).Succeeded);
            Assert.IsTrue(Complete(_coordinator.CreateRoomAsync(CancellationToken.None)).Succeeded);
            RoomSnapshot current = _coordinator.CurrentRoom;
            RoomSnapshot stale = TestData.CreateRoom(TestData.Host, sessionGeneration: current.SessionGeneration + 1);

            _platform.EmitRoomEvent(new PlatformRoomEvent(
                RoomEventType.RoomUpdated,
                current.Id,
                stale.SessionGeneration,
                stale,
                default(PlatformUserId)));

            Assert.AreSame(current, _coordinator.CurrentRoom);
        }

        [Test]
        public void RestorePeer_AllowsThreePeersToRestoreConcurrentlyWithoutSerialLockCascade()
        {
            var guest2 = new PlatformUser(new PlatformUserId("guest-2"), "Guest2");
            var guest3 = new PlatformUser(new PlatformUserId("guest-3"), "Guest3");
            ReachInGameHost();

            // Expand active in-game room to 4 seats (Host + 3 reconnecting guests).
            var members = new[]
            {
                new RoomMember(TestData.Host, MemberConnectionPhase.Ready, true, 0),
                new RoomMember(TestData.Guest, MemberConnectionPhase.Disconnected, false, 1),
                new RoomMember(guest2, MemberConnectionPhase.Disconnected, false, 2),
                new RoomMember(guest3, MemberConnectionPhase.Disconnected, false, 3),
            };
            RoomSnapshot currentRoom = _coordinator.CurrentRoom;
            var fourPlayerRoom = new RoomSnapshot(
                currentRoom.Id,
                currentRoom.HostId,
                members,
                4,
                currentRoom.Visibility,
                currentRoom.IsJoinable,
                currentRoom.ProductId,
                currentRoom.ProtocolVersion,
                currentRoom.GameProtocolVersion,
                currentRoom.ContentRevision,
                currentRoom.BuildVersion,
                currentRoom.GameRoomId,
                currentRoom.SessionId,
                currentRoom.SessionGeneration,
                SessionPhase.InGame,
                false);
            _platform.EmitRoomEvent(new PlatformRoomEvent(
                RoomEventType.RoomUpdated,
                fourPlayerRoom.Id,
                fourPlayerRoom.SessionGeneration,
                fourPlayerRoom,
                default(PlatformUserId)));

            var gates = new Dictionary<PlatformUserId, TaskCompletionSource<OperationResult>>
            {
                [TestData.Guest.Id] = new TaskCompletionSource<OperationResult>(),
                [guest2.Id] = new TaskCompletionSource<OperationResult>(),
                [guest3.Id] = new TaskCompletionSource<OperationResult>(),
            };
            var started = new HashSet<PlatformUserId>();
            _game.RestoreHandler = (peer, token) =>
            {
                started.Add(peer.User.Id);
                return gates[peer.User.Id].Task;
            };

            Task<OperationResult> t1 = _coordinator.RestorePeerAsync(new MultiplayerPeer(TestData.Guest, 1), CancellationToken.None);
            Task<OperationResult> t2 = _coordinator.RestorePeerAsync(new MultiplayerPeer(guest2, 2), CancellationToken.None);
            Task<OperationResult> t3 = _coordinator.RestorePeerAsync(new MultiplayerPeer(guest3, 3), CancellationToken.None);

            // All 3 restores must be executing concurrently before any of them completes.
            Assert.AreEqual(3, started.Count, "All 3 peers must enter RestorePeerAsync concurrently without blocking each other.");
            Assert.IsFalse(t1.IsCompleted || t2.IsCompleted || t3.IsCompleted);

            // Duplicate restore for the same peer while already in-flight must still return Busy.
            OperationResult duplicate = Complete(_coordinator.RestorePeerAsync(new MultiplayerPeer(TestData.Guest, 1), CancellationToken.None));
            Assert.IsFalse(duplicate.Succeeded);
            Assert.AreEqual(MultiplayerErrorCode.Busy, duplicate.ErrorCode);

            foreach (var gate in gates.Values)
                gate.SetResult(OperationResult.Success());

            Assert.IsTrue(Complete(t1).Succeeded);
            Assert.IsTrue(Complete(t2).Succeeded);
            Assert.IsTrue(Complete(t3).Succeeded);
            Assert.AreEqual(MemberConnectionPhase.Ready, _coordinator.CurrentRoom.Members[1].ConnectionPhase);
            Assert.AreEqual(MemberConnectionPhase.Ready, _coordinator.CurrentRoom.Members[2].ConnectionPhase);
            Assert.AreEqual(MemberConnectionPhase.Ready, _coordinator.CurrentRoom.Members[3].ConnectionPhase);
        }

        [Test]
        public void PlatformMembershipRefresh_DoesNotRegressKnownReadyPhases()
        {
            Assert.IsTrue(Complete(_coordinator.InitializeAsync(CancellationToken.None)).Succeeded);
            Assert.IsTrue(Complete(_coordinator.CreateRoomAsync(CancellationToken.None)).Succeeded);
            RoomSnapshot refresh = TestData.CreateRoom(
                TestData.Host,
                MemberConnectionPhase.LobbyOnly,
                MemberConnectionPhase.Connected);

            _platform.EmitRoomEvent(new PlatformRoomEvent(
                RoomEventType.MemberJoined,
                refresh.Id,
                refresh.SessionGeneration,
                refresh,
                TestData.Guest.Id));
            OperationResult synchronized = Complete(_coordinator.SynchronizePeerAsync(
                TestData.GuestPeer(),
                CancellationToken.None));

            Assert.IsTrue(synchronized.Succeeded);
            Assert.AreEqual(SessionPhase.Ready, _coordinator.Phase);
            Assert.AreEqual(
                MemberConnectionPhase.Ready,
                _coordinator.CurrentRoom.Members[0].ConnectionPhase);
        }

        [Test]
        public void CreateRoom_ForwardsRoomConnectionAddressInHostConnectionOptions()
        {
            const string relayAddress = "relay://game-direct.zerogamestudio.com:17770?alloc=100&epoch=1&node=cn-shanghai-01";
            _platform.CreateResult = OperationResult<RoomSnapshot>.Success(
                TestData.CreateRoom(TestData.Host).WithConnectionAddress(relayAddress));
            Assert.IsTrue(Complete(_coordinator.InitializeAsync(CancellationToken.None)).Succeeded);

            OperationResult<RoomSnapshot> result = Complete(_coordinator.CreateRoomAsync(CancellationToken.None));

            Assert.IsTrue(result.Succeeded);
            Assert.AreEqual(1, _driver.StartHostOptionsHistory.Count);
            Assert.AreEqual(relayAddress, _driver.StartHostOptionsHistory[0].ConnectionAddress);
            Assert.AreEqual(string.Empty, default(HostConnectionOptions).ConnectionAddress);
            Assert.AreEqual(
                string.Empty,
                new HostConnectionOptions(new RoomId("r"), new SessionId("s"), 1).ConnectionAddress);
        }

        [Test]
        public void ClientReconnect_AdoptsRelocatedConnectionAddressFromRefresh()
        {
            const string initialRelay = "relay://game-direct.zerogamestudio.com:17770?alloc=100&epoch=1&node=cn-shanghai-01";
            const string relocatedRelay = "relay://43.162.109.71:17770?alloc=101&epoch=2&node=us-siliconvalley-01";
            _platform.JoinResult = OperationResult<RoomSnapshot>.Success(
                TestData.CreateRoom(TestData.Guest).WithConnectionAddress(initialRelay));

            ReachInGameGuest();
            Assert.AreEqual(initialRelay, _driver.StartClientOptionsHistory[0].ConnectionAddress);

            RoomSnapshot relocatedSnapshot = _coordinator.CurrentRoom.WithConnectionAddress(relocatedRelay);
            _platform.RefreshHandler = _ => Task.FromResult(OperationResult<RoomSnapshot>.Success(relocatedSnapshot));

            _driver.Emit(new ConnectionEvent(
                ConnectionEventType.LocalDisconnected,
                TestData.Guest.Id,
                MultiplayerErrorCode.TransportFailed,
                "test.relay_node_lost"));

            OperationResult result = Complete(_coordinator.ReconnectClientAsync(CancellationToken.None));

            Assert.IsTrue(result.Succeeded);
            Assert.AreEqual(SessionPhase.InGame, _coordinator.Phase);
            Assert.AreEqual(2, _driver.StartClientOptionsHistory.Count);
            Assert.AreEqual(relocatedRelay, _driver.StartClientOptionsHistory[1].ConnectionAddress);
            Assert.AreEqual(relocatedRelay, _game.PreparedContexts[_game.PreparedContexts.Count - 1].Room.ConnectionAddress);
            Assert.AreEqual(relocatedRelay, _coordinator.CurrentRoom.ConnectionAddress);
        }

        [Test]
        public void ClientReconnect_AdoptsRelocatedConnectionAddressAcrossRetriesAndLaggingGeneration()
        {
            const string nodeA = "relay://node-a:17770?alloc=10&epoch=1";
            const string nodeB = "relay://node-b:17770?alloc=11&epoch=2";
            const string nodeC = "relay://node-c:17770?alloc=12&epoch=3";
            _platform.JoinResult = OperationResult<RoomSnapshot>.Success(
                TestData.CreateRoom(TestData.Guest).WithConnectionAddress(nodeA));

            ReachReadyGuest();
            RoomSnapshot ready = _coordinator.CurrentRoom;
            Assert.IsTrue(_coordinator.ConfirmRemoteSessionStarted(
                ready.SessionId,
                ready.SessionGeneration + 1).Succeeded);
            Assert.Less(_platform.CurrentRoom.SessionGeneration, _coordinator.CurrentRoom.SessionGeneration);

            int refreshAttempt = 0;
            _platform.RefreshHandler = _ =>
            {
                refreshAttempt++;
                string nextAddress = refreshAttempt == 1 ? nodeB : nodeC;
                // Platform snapshot still has lagging SessionGeneration (1 < 2), but carries updated relocated address.
                return Task.FromResult(OperationResult<RoomSnapshot>.Success(
                    ready.WithConnectionAddress(nextAddress)));
            };

            int clientAttempt = 0;
            _driver.StartClientHandler = (options, _) =>
            {
                clientAttempt++;
                return Task.FromResult(clientAttempt == 1
                    ? OperationResult.Failure(MultiplayerErrorCode.TransportFailed, "test.node_b_unreachable")
                    : OperationResult.Success());
            };

            _driver.Emit(new ConnectionEvent(
                ConnectionEventType.LocalDisconnected,
                TestData.Guest.Id,
                MultiplayerErrorCode.TransportFailed,
                "test.relay_node_lost"));

            OperationResult result = Complete(_coordinator.ReconnectClientAsync(CancellationToken.None));

            Assert.IsTrue(result.Succeeded);
            Assert.AreEqual(SessionPhase.InGame, _coordinator.Phase);
            Assert.AreEqual(ready.SessionGeneration + 1, _coordinator.CurrentRoom.SessionGeneration);
            Assert.AreEqual(3, _driver.StartClientOptionsHistory.Count);
            Assert.AreEqual(nodeA, _driver.StartClientOptionsHistory[0].ConnectionAddress);
            Assert.AreEqual(nodeB, _driver.StartClientOptionsHistory[1].ConnectionAddress);
            Assert.AreEqual(nodeC, _driver.StartClientOptionsHistory[2].ConnectionAddress);
            Assert.AreEqual(nodeC, _coordinator.CurrentRoom.ConnectionAddress);
        }

        [Test]
        public void RoomSnapshot_WithConnectionAddress_PreservesMetadataAndMergeRetainsNonEmptyAddress()
        {
            const string initialRelay = "relay://node-a:17770?alloc=1&epoch=1";
            const string relocatedRelay = "relay://node-b:17770?alloc=2&epoch=2";
            Assert.IsTrue(RoomPasswordAccess.TryCreate("pass123", out RoomPasswordAccess access, out _));
            RoomSnapshot seeded = TestData.CreateRoom(TestData.Guest)
                .WithRoomCode("K9M4P2")
                .WithConnectionAddress(initialRelay);
            seeded = new RoomSnapshot(
                seeded.Id, seeded.HostId, seeded.Members, seeded.MaxMembers, seeded.Visibility, seeded.IsJoinable,
                seeded.ProductId, seeded.ProtocolVersion, seeded.GameProtocolVersion, seeded.ContentRevision,
                seeded.BuildVersion, seeded.GameRoomId, seeded.SessionId, seeded.SessionGeneration, seeded.Phase,
                seeded.HasStarted, seeded.ConnectionAddress, access, seeded.Metadata);

            RoomSnapshot updated = seeded.WithConnectionAddress(relocatedRelay);
            Assert.AreEqual(relocatedRelay, updated.ConnectionAddress);
            Assert.AreEqual("K9M4P2", updated.RoomCode);
            Assert.IsTrue(updated.PasswordAccess.Matches("pass123"));

            _platform.JoinResult = OperationResult<RoomSnapshot>.Success(seeded);
            ReachReadyGuest();

            // Partial room update omitting ConnectionAddress preserves the active address.
            RoomSnapshot blankAddressUpdate = _coordinator.CurrentRoom.WithConnectionAddress(string.Empty);
            _platform.EmitRoomEvent(new PlatformRoomEvent(
                RoomEventType.RoomUpdated,
                blankAddressUpdate.Id,
                blankAddressUpdate.SessionGeneration,
                blankAddressUpdate,
                default(PlatformUserId)));
            Assert.AreEqual(initialRelay, _coordinator.CurrentRoom.ConnectionAddress);

            // Explicit relocated address replaces it.
            RoomSnapshot relocatedUpdate = _coordinator.CurrentRoom.WithConnectionAddress(relocatedRelay);
            _platform.EmitRoomEvent(new PlatformRoomEvent(
                RoomEventType.RoomUpdated,
                relocatedUpdate.Id,
                relocatedUpdate.SessionGeneration,
                relocatedUpdate,
                default(PlatformUserId)));
            Assert.AreEqual(relocatedRelay, _coordinator.CurrentRoom.ConnectionAddress);
        }

        private void ReachReadyHost()
        {
            Assert.IsTrue(Complete(_coordinator.InitializeAsync(CancellationToken.None)).Succeeded);
            Assert.IsTrue(Complete(_coordinator.CreateRoomAsync(CancellationToken.None)).Succeeded);
            Assert.IsTrue(Complete(_coordinator.SynchronizePeerAsync(
                TestData.GuestPeer(),
                CancellationToken.None)).Succeeded);
            Assert.AreEqual(SessionPhase.Ready, _coordinator.Phase);
        }

        private void ReachInGameHost()
        {
            ReachReadyHost();
            Assert.IsTrue(Complete(_coordinator.StartGameAsync(CancellationToken.None)).Succeeded);
            Assert.AreEqual(SessionPhase.InGame, _coordinator.Phase);
        }

        private void ReachReadyGuest()
        {
            _platform.LocalUser = TestData.Guest;
            Assert.IsTrue(Complete(_coordinator.InitializeAsync(CancellationToken.None)).Succeeded);
            Assert.IsTrue(Complete(_coordinator.JoinRoomAsync(
                new RoomId("room-1"),
                CancellationToken.None)).Succeeded);
            Assert.AreEqual(SessionPhase.Ready, _coordinator.Phase);
        }

        private void ReachInGameGuest()
        {
            ReachReadyGuest();
            long generation = _coordinator.CurrentRoom.SessionGeneration + 1;
            RoomSnapshot inGame = _coordinator.CurrentRoom.WithSession(
                generation,
                SessionPhase.InGame,
                true,
                false);
            _platform.EmitRoomEvent(new PlatformRoomEvent(
                RoomEventType.RoomUpdated,
                inGame.Id,
                inGame.SessionGeneration,
                inGame,
                default(PlatformUserId)));
            Assert.AreEqual(SessionPhase.InGame, _coordinator.Phase);
        }

        private static T Complete<T>(Task<T> task)
        {
            return task.GetAwaiter().GetResult();
        }
    }
}
