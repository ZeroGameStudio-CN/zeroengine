using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using ZeroEngine.Multiplayer.Local;

namespace ZeroEngine.Multiplayer.Tests
{
    public sealed class LocalDevelopmentRoomServiceTests
    {
        [Test]
        public void HostCreate_ProducesSteamShapedDescriptorWithConnectionAddress()
        {
            LocalDevelopmentRoomOptions options = CreateOptions(LocalMultiplayerRole.Host);
            LocalDevelopmentRoomService service = new LocalDevelopmentRoomService(options);
            RoomCreateOptions create = new RoomCreateOptions(
                RoomVisibility.Private,
                2,
                false,
                options.ProtocolVersion,
                options.Compatibility);

            OperationResult<RoomSnapshot> result = service.CreateAsync(create, CancellationToken.None)
                .GetAwaiter().GetResult();

            Assert.That(result.Succeeded, Is.True);
            Assert.That(result.Value.Id, Is.EqualTo(options.RoomId));
            Assert.That(result.Value.SessionId, Is.EqualTo(options.SessionId));
            Assert.That(result.Value.ConnectionAddress, Is.EqualTo("127.0.0.1"));
            Assert.That(result.Value.Members.Count, Is.EqualTo(1));
            Assert.That(result.Value.Members[0].IsHost, Is.True);
        }

        [Test]
        public void ClientJoin_ProducesHostAndLocalMember()
        {
            LocalDevelopmentRoomOptions options = CreateOptions(LocalMultiplayerRole.Client);
            LocalDevelopmentRoomService service = new LocalDevelopmentRoomService(options);

            OperationResult<RoomSnapshot> result = service.JoinAsync(options.RoomId, CancellationToken.None)
                .GetAwaiter().GetResult();

            Assert.That(result.Succeeded, Is.True);
            Assert.That(result.Value.HostId, Is.EqualTo(options.HostUser.Id));
            Assert.That(result.Value.Members.Count, Is.EqualTo(2));
            Assert.That(result.Value.Members[1].User.Id, Is.EqualTo(options.LocalUser.Id));
        }

        [Test]
        public void ClientJoin_DifferentRoomFailsAsRoomNotFound()
        {
            LocalDevelopmentRoomOptions options = CreateOptions(LocalMultiplayerRole.Client);
            LocalDevelopmentRoomService service = new LocalDevelopmentRoomService(options);

            OperationResult<RoomSnapshot> result = service.JoinAsync(
                    new RoomId("different"),
                    CancellationToken.None)
                .GetAwaiter().GetResult();

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.ErrorCode, Is.EqualTo(MultiplayerErrorCode.RoomNotFound));
        }

        [Test]
        public void AttachedDriver_PeerConnectedAddsMemberAndRaisesEvent()
        {
            LocalDevelopmentRoomOptions options = CreateOptions(LocalMultiplayerRole.Host);
            LocalDevelopmentRoomService service = new LocalDevelopmentRoomService(options);
            FakeConnectionDriver driver = new FakeConnectionDriver();
            service.AttachConnectionDriver(driver);
            service.CreateAsync(
                    new RoomCreateOptions(
                        RoomVisibility.Private,
                        2,
                        false,
                        options.ProtocolVersion,
                        options.Compatibility),
                    CancellationToken.None)
                .GetAwaiter().GetResult();
            List<PlatformRoomEvent> events = new List<PlatformRoomEvent>();
            service.RoomEvent += events.Add;

            driver.Emit(new ConnectionEvent(
                ConnectionEventType.PeerConnected,
                options.ExpectedRemoteUser.Id,
                MultiplayerErrorCode.None,
                string.Empty));

            Assert.That(service.CurrentRoom.Members.Count, Is.EqualTo(2));
            Assert.That(service.CurrentRoom.Members[1].ConnectionPhase, Is.EqualTo(MemberConnectionPhase.Connected));
            Assert.That(events.Exists(item => item.Type == RoomEventType.MemberJoined), Is.True);
        }

        [Test]
        public void HostAuthorization_OnlyAcceptsConfiguredRemoteIdentity()
        {
            LocalDevelopmentRoomOptions options = CreateOptions(LocalMultiplayerRole.Host);
            LocalDevelopmentRoomService service = new LocalDevelopmentRoomService(options);
            service.CreateAsync(
                    new RoomCreateOptions(
                        RoomVisibility.Private,
                        2,
                        false,
                        options.ProtocolVersion,
                        options.Compatibility),
                    CancellationToken.None)
                .GetAwaiter().GetResult();

            OperationResult accepted = service.AuthorizeRemoteUser(options.ExpectedRemoteUser.Id);
            OperationResult rejected = service.AuthorizeRemoteUser(new PlatformUserId("intruder"));

            Assert.That(accepted.Succeeded, Is.True);
            Assert.That(rejected.ErrorCode, Is.EqualTo(MultiplayerErrorCode.UnauthorizedPeer));
        }

        [Test]
        public void Leave_ClearsCurrentRoom()
        {
            LocalDevelopmentRoomOptions options = CreateOptions(LocalMultiplayerRole.Host);
            LocalDevelopmentRoomService service = new LocalDevelopmentRoomService(options);
            service.CreateAsync(
                    new RoomCreateOptions(
                        RoomVisibility.Private,
                        2,
                        false,
                        options.ProtocolVersion,
                        options.Compatibility),
                    CancellationToken.None)
                .GetAwaiter().GetResult();

            OperationResult result = service.LeaveAsync(CancellationToken.None)
                .GetAwaiter().GetResult();

            Assert.That(result.Succeeded, Is.True);
            Assert.That(service.CurrentRoom, Is.Null);
        }

        [Test]
        public void RebuildSnapshot_PreservesPasswordAccessMetadataAndBotSeatsAcrossMemberEvents()
        {
            LocalDevelopmentRoomOptions options = CreateOptions(LocalMultiplayerRole.Host, maxMembers: 4);
            LocalDevelopmentRoomService service = new LocalDevelopmentRoomService(options);
            FakeConnectionDriver driver = new FakeConnectionDriver();
            service.AttachConnectionDriver(driver);

            Assert.That(RoomPasswordAccess.TryCreate("secret-42", out RoomPasswordAccess access, out _), Is.True);
            RoomCreateOptions create = new RoomCreateOptions(
                RoomVisibility.Private,
                4,
                false,
                options.ProtocolVersion,
                options.Compatibility,
                new RoomCreatePolicy(null, access));

            RoomSnapshot created = service.CreateAsync(create, CancellationToken.None).GetAwaiter().GetResult().Value;
            Assert.That(created.PasswordAccess.IsLocked, Is.True);
            Assert.That(created.PasswordAccess.Matches("secret-42"), Is.True);
            Assert.That(RoomCodeUtility.IsValid(created.RoomCode), Is.True);
            string expectedCode = created.RoomCode;

            OperationResult<RoomMember> botResult = service
                .AddBotSeatAsync("ai_tank", "Iron Bot", -1, CancellationToken.None)
                .GetAwaiter().GetResult();
            Assert.That(botResult.Succeeded, Is.True);
            Assert.That(botResult.Value.IsBot, Is.True);
            Assert.That(botResult.Value.BotProfileId, Is.EqualTo("ai_tank"));

            driver.Emit(new ConnectionEvent(
                ConnectionEventType.PeerConnected,
                options.ExpectedRemoteUser.Id,
                MultiplayerErrorCode.None,
                string.Empty));

            RoomSnapshot afterConnect = service.CurrentRoom;
            Assert.That(afterConnect.PasswordAccess.IsLocked, Is.True);
            Assert.That(afterConnect.PasswordAccess.Matches("secret-42"), Is.True);
            Assert.That(afterConnect.RoomCode, Is.EqualTo(expectedCode));
            Assert.That(afterConnect.Metadata.BotCount, Is.EqualTo(1));
            Assert.That(afterConnect.Members.Count, Is.EqualTo(3));

            RoomMember preservedBot = FindBySeat(afterConnect, botResult.Value.SeatIndex);
            Assert.That(preservedBot.IsBot, Is.True);
            Assert.That(preservedBot.SeatKind, Is.EqualTo(RoomSeatKind.Bot));
            Assert.That(preservedBot.BotProfileId, Is.EqualTo("ai_tank"));
            Assert.That(preservedBot.ConnectionPhase, Is.EqualTo(MemberConnectionPhase.Ready));

            driver.Emit(new ConnectionEvent(
                ConnectionEventType.PeerDisconnected,
                options.ExpectedRemoteUser.Id,
                MultiplayerErrorCode.None,
                string.Empty));

            RoomSnapshot afterDisconnect = service.CurrentRoom;
            Assert.That(afterDisconnect.PasswordAccess.IsLocked, Is.True);
            Assert.That(afterDisconnect.PasswordAccess.Matches("secret-42"), Is.True);
            Assert.That(afterDisconnect.RoomCode, Is.EqualTo(expectedCode));
            Assert.That(afterDisconnect.Metadata.BotCount, Is.EqualTo(1));
            Assert.That(afterDisconnect.Metadata.GraceReservedCount, Is.EqualTo(1));
        }

        [Test]
        public void FileLocalRoomDirectoryStore_CrossProcessDiscoveryByCodeWithoutSharedRoomIdOrEndpoint()
        {
            string tempDir = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "ze_local_dir_test_" + Guid.NewGuid().ToString("N"));
            try
            {
                long nowMs = 1_700_000_000_000L;
                FileLocalRoomDirectoryStore hostStore = new FileLocalRoomDirectoryStore(
                    tempDir,
                    TimeSpan.FromMinutes(2),
                    TimeSpan.FromSeconds(5),
                    () => nowMs);
                FileLocalRoomDirectoryStore clientStore = new FileLocalRoomDirectoryStore(
                    tempDir,
                    TimeSpan.FromMinutes(2),
                    TimeSpan.FromSeconds(5),
                    () => nowMs);

                PlatformUser hostUser = new PlatformUser(new PlatformUserId("host-proc-a"), "HostA");
                PlatformUser clientUser = new PlatformUser(new PlatformUserId("client-proc-b"), "ClientB");
                LocalDevelopmentRoomOptions hostOptions = new LocalDevelopmentRoomOptions(
                    LocalMultiplayerRole.Host,
                    "127.0.0.1",
                    7791,
                    new RoomId("proc-a-room-99"),
                    new SessionId("proc-a-session-99"),
                    1,
                    hostUser,
                    hostUser,
                    default(PlatformUser),
                    TestData.Compatibility,
                    "1",
                    4,
                    RoomVisibility.Private);
                LocalDevelopmentRoomService hostService = new LocalDevelopmentRoomService(
                    hostOptions,
                    hostStore,
                    utcNowUnixMsProvider: () => nowMs);

                Assert.That(RoomPasswordAccess.TryCreate("pass99", out RoomPasswordAccess access, out _), Is.True);
                OperationResult<RoomSnapshot> created = hostService.CreateAsync(
                    new RoomCreateOptions(
                        RoomVisibility.Private,
                        4,
                        false,
                        "1",
                        TestData.Compatibility,
                        new RoomCreatePolicy(null, access)),
                    CancellationToken.None).GetAwaiter().GetResult();
                Assert.That(created.Succeeded, Is.True);
                string roomCode = created.Value.RoomCode;
                Assert.That(RoomCodeUtility.IsValid(roomCode), Is.True);

                // Separate client process has NO pre-shared RoomId, SessionId, HostUser, or Port.
                LocalDevelopmentRoomOptions clientOptions = LocalDevelopmentRoomOptions.CreateDiscoveryClient(
                    clientUser,
                    TestData.Compatibility,
                    "1");
                LocalLatencySimulator latencySimulator = new LocalLatencySimulator(
                    LocalLatencySimulationMode.Fixed,
                    baseRttMs: 32,
                    routeKind: LatencyRouteKind.Direct);
                LocalDevelopmentRoomService clientService = new LocalDevelopmentRoomService(
                    clientOptions,
                    clientStore,
                    latencySimulator,
                    utcNowUnixMsProvider: () => nowMs);

                // Private room is NOT returned in public listing.
                OperationResult<IReadOnlyList<RoomListing>> publicList = clientService
                    .FindPublicRoomsAsync(TestData.Compatibility, "1", null, CancellationToken.None)
                    .GetAwaiter().GetResult();
                Assert.That(publicList.Succeeded, Is.True);
                Assert.That(publicList.Value, Is.Empty);

                // Client discovers solely by formatted/lowercased room code.
                string formatted = RoomCodeUtility.FormatForDisplay(roomCode).ToLowerInvariant();
                OperationResult<RoomCodeLookupResult> lookup = clientService
                    .FindRoomByCodeAsync(formatted, TestData.Compatibility, "1", CancellationToken.None)
                    .GetAwaiter().GetResult();
                Assert.That(lookup.Succeeded, Is.True);
                Assert.That(lookup.Value.Status, Is.EqualTo(RoomCodeLookupStatus.Found));
                Assert.That(lookup.Value.Listing.HasValue, Is.True);
                Assert.That(lookup.Value.Listing.Value.RoomId, Is.EqualTo(created.Value.Id));
                Assert.That(lookup.Value.Listing.Value.IsLocked, Is.True);
                Assert.That(lookup.Value.Listing.Value.Latency.RttMs, Is.EqualTo(32));
                Assert.That(lookup.Value.ConnectionAddress, Is.EqualTo("127.0.0.1:7791"));

                // Client joins discovered room without pre-sharing RoomId/endpoint.
                OperationResult<RoomSnapshot> joined = clientService
                    .JoinAsync(lookup.Value.Listing.Value.RoomId, CancellationToken.None)
                    .GetAwaiter().GetResult();
                Assert.That(joined.Succeeded, Is.True);
                Assert.That(joined.Value.Id, Is.EqualTo(created.Value.Id));
                Assert.That(joined.Value.SessionId, Is.EqualTo(created.Value.SessionId));
                Assert.That(joined.Value.ConnectionAddress, Is.EqualTo("127.0.0.1:7791"));
                Assert.That(joined.Value.PasswordAccess.Matches("pass99"), Is.True);
                Assert.That(joined.Value.RoomCode, Is.EqualTo(roomCode));

                // Host without pre-shared ExpectedRemoteUser accepts discovered client.
                Assert.That(hostService.AuthorizeRemoteUser(clientUser.Id).Succeeded, Is.True);

                // Zero lingering .tmp files after atomic writes.
                Assert.That(System.IO.Directory.GetFiles(tempDir, "*.tmp", System.IO.SearchOption.AllDirectories), Is.Empty);

                hostService.DisposeAsync().GetAwaiter().GetResult();
                clientService.DisposeAsync().GetAwaiter().GetResult();
            }
            finally
            {
                if (System.IO.Directory.Exists(tempDir))
                {
                    System.IO.Directory.Delete(tempDir, true);
                }
            }
        }

        [Test]
        public void FileLocalRoomDirectoryStore_HandlesCollisionRetryTtlExpiryAndStaleTempCleanup()
        {
            string tempDir = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "ze_local_dir_ttl_" + Guid.NewGuid().ToString("N"));
            try
            {
                long nowMs = 1_700_000_000_000L;
                FileLocalRoomDirectoryStore store = new FileLocalRoomDirectoryStore(
                    tempDir,
                    TimeSpan.FromSeconds(10),
                    TimeSpan.FromSeconds(5),
                    () => nowMs);

                Queue<string> host2Codes = new Queue<string>(new[] { "ABCD23", "ABCD23", "EFGH45" });
                LocalDevelopmentRoomOptions host1Options = CreateOptions(LocalMultiplayerRole.Host, roomId: "room-1")
                    .WithRoomCode("ABCD23");
                LocalDevelopmentRoomService host1 = new LocalDevelopmentRoomService(
                    host1Options,
                    store,
                    utcNowUnixMsProvider: () => nowMs);
                Assert.That(host1.CreateAsync(
                    new RoomCreateOptions(RoomVisibility.Public, 2, false, "1", TestData.Compatibility),
                    CancellationToken.None).GetAwaiter().GetResult().Succeeded, Is.True);

                // Second host collides twice on ABCD23 and automatically retries until EFGH45 succeeds.
                LocalDevelopmentRoomOptions host2Options = CreateOptions(LocalMultiplayerRole.Host, roomId: "room-2");
                LocalDevelopmentRoomService host2 = new LocalDevelopmentRoomService(
                    host2Options,
                    store,
                    utcNowUnixMsProvider: () => nowMs,
                    roomCodeGenerator: () => host2Codes.Dequeue());
                OperationResult<RoomSnapshot> host2Created = host2.CreateAsync(
                    new RoomCreateOptions(RoomVisibility.Public, 2, false, "1", TestData.Compatibility),
                    CancellationToken.None).GetAwaiter().GetResult();
                Assert.That(host2Created.Succeeded, Is.True);
                Assert.That(host2Created.Value.RoomCode, Is.EqualTo("EFGH45"));
                Assert.That(store.ListPublic(), Has.Count.EqualTo(2));

                // Plant a stale .tmp file in codes/ with an old timestamp.
                string staleTmp = System.IO.Path.Combine(tempDir, "codes", "code_stale.tmp");
                System.IO.File.WriteAllText(staleTmp, "partial");
                System.IO.File.SetLastWriteTimeUtc(staleTmp, DateTimeOffset.FromUnixTimeMilliseconds(nowMs - 60_000L).UtcDateTime);

                // Advance clock past TTL -> PruneExpired removes expired room files + stale .tmp file.
                nowMs += 15_000L;
                int pruned = store.PruneExpired(nowMs);
                Assert.That(pruned, Is.GreaterThanOrEqualTo(3));
                Assert.That(store.TryFindByCode("ABCD23", out _), Is.False);
                Assert.That(store.TryFindByCode("EFGH45", out _), Is.False);
                Assert.That(store.ListPublic(), Is.Empty);
                Assert.That(System.IO.File.Exists(staleTmp), Is.False);

                host1.DisposeAsync().GetAwaiter().GetResult();
                host2.DisposeAsync().GetAwaiter().GetResult();
            }
            finally
            {
                if (System.IO.Directory.Exists(tempDir))
                {
                    System.IO.Directory.Delete(tempDir, true);
                }
            }
        }

        [Test]
        public void CodeDirectory_SurfacesFoundNotFoundAmbiguousRoomFullAndIncompatible()
        {
            long nowMs = 1_700_000_000_000L;
            FakeMultiCodeDirectoryStore store = new FakeMultiCodeDirectoryStore();
            LocalDevelopmentRoomOptions clientOptions = LocalDevelopmentRoomOptions.CreateDiscoveryClient(
                new PlatformUser(new PlatformUserId("client-1"), "Client"),
                TestData.Compatibility,
                "1");
            LocalDevelopmentRoomService client = new LocalDevelopmentRoomService(
                clientOptions,
                store,
                utcNowUnixMsProvider: () => nowMs);

            CompatibilityDescriptor wrongBuild = new CompatibilityDescriptor(
                TestData.Compatibility.ProductId,
                TestData.Compatibility.GameProtocolVersion,
                TestData.Compatibility.ContentRevision,
                "9.9.9-other",
                TestData.Compatibility.GameRoomId);

            store.AddEntry(MakeDirectoryEntry("room-ok", "AAA234", 1, 4, true, false, TestData.Compatibility));
            store.AddEntry(MakeDirectoryEntry("room-full", "BBB234", 4, 4, true, false, TestData.Compatibility));
            store.AddEntry(MakeDirectoryEntry("room-locked-started", "LCK567", 1, 4, false, false, TestData.Compatibility));
            store.AddEntry(MakeDirectoryEntry("room-incompat", "CCC234", 1, 4, true, false, wrongBuild));
            store.AddEntry(MakeDirectoryEntry("room-amb-1", "DDD234", 1, 4, true, false, TestData.Compatibility));
            store.AddEntry(MakeDirectoryEntry("room-amb-2", "DDD234", 2, 4, true, false, TestData.Compatibility));

            Assert.That(client.FindRoomByCodeAsync("AAA234", TestData.Compatibility, "1", CancellationToken.None).GetAwaiter().GetResult().Value.Status,
                Is.EqualTo(RoomCodeLookupStatus.Found));
            Assert.That(client.FindRoomByCodeAsync("ZZZ999", TestData.Compatibility, "1", CancellationToken.None).GetAwaiter().GetResult().Value.Status,
                Is.EqualTo(RoomCodeLookupStatus.NotFound));
            Assert.That(client.FindRoomByCodeAsync("BBB234", TestData.Compatibility, "1", CancellationToken.None).GetAwaiter().GetResult().Value.Status,
                Is.EqualTo(RoomCodeLookupStatus.RoomFull));
            Assert.That(client.FindRoomByCodeAsync("LCK567", TestData.Compatibility, "1", CancellationToken.None).GetAwaiter().GetResult().Value.Status,
                Is.EqualTo(RoomCodeLookupStatus.RoomClosed));
            Assert.That(client.FindRoomByCodeAsync("CCC234", TestData.Compatibility, "1", CancellationToken.None).GetAwaiter().GetResult().Value.Status,
                Is.EqualTo(RoomCodeLookupStatus.Incompatible));

            OperationResult<RoomCodeLookupResult> amb = client
                .FindRoomByCodeAsync("DDD234", TestData.Compatibility, "1", CancellationToken.None)
                .GetAwaiter().GetResult();
            Assert.That(amb.Value.Status, Is.EqualTo(RoomCodeLookupStatus.Ambiguous));
            Assert.That(amb.Value.Matches, Has.Count.EqualTo(2));
        }

        [Test]
        public void LocalLatencySimulator_SupportsFixedJitterUnknownTimeoutSelfHostAndInvalidation()
        {
            PlatformUser host = new PlatformUser(new PlatformUserId("host-1"), "Host");
            PlatformUser remoteHost = new PlatformUser(new PlatformUserId("host-2"), "Remote");
            RoomListing selfRoom = new RoomListing(new RoomId("r-self"), host, 1, 4, false);
            RoomListing remoteRoom = new RoomListing(new RoomId("r-remote"), remoteHost, 1, 4, false);

            long clockMs = 1000L;
            LocalLatencySimulator sim = new LocalLatencySimulator(
                LocalLatencySimulationMode.Fixed,
                baseRttMs: 45,
                localObserver: new UserIdentityKey("local", host.Id),
                monotonicClockMsProvider: () => clockMs);

            RoomLatencyEstimate selfEst = sim.EstimateRoomLatencyAsync(selfRoom, CancellationToken.None).GetAwaiter().GetResult().Value;
            Assert.That(selfEst.RttMs, Is.EqualTo(0));
            Assert.That(selfEst.RouteKind, Is.EqualTo(LatencyRouteKind.Loopback));
            Assert.That(selfEst.QualityBand, Is.EqualTo(LatencyQualityBand.Local));

            RoomLatencyEstimate fixedEst = sim.EstimateRoomLatencyAsync(remoteRoom, CancellationToken.None).GetAwaiter().GetResult().Value;
            Assert.That(fixedEst.RttMs, Is.EqualTo(45));
            Assert.That(fixedEst.QualityBand, Is.EqualTo(LatencyQualityBand.Excellent));

            int callsBeforeCacheHit = sim.EstimationCalls;
            sim.EstimateRoomLatencyAsync(remoteRoom, CancellationToken.None).GetAwaiter().GetResult();
            Assert.That(sim.EstimationCalls, Is.EqualTo(callsBeforeCacheHit));

            sim.Configure(LocalLatencySimulationMode.Jitter, baseRttMs: 80, jitterAmplitudeMs: 15);
            RoomLatencyEstimate jitterEst = sim.EstimateRoomLatencyAsync(remoteRoom, CancellationToken.None).GetAwaiter().GetResult().Value;
            Assert.That(jitterEst.RttMs, Is.InRange(65, 95));

            sim.SetRoomMode(remoteRoom.RoomId, LocalLatencySimulationMode.Unknown);
            RoomLatencyEstimate unknownEst = sim.EstimateRoomLatencyAsync(remoteRoom, CancellationToken.None).GetAwaiter().GetResult().Value;
            Assert.That(unknownEst.HasValidRtt, Is.False);
            Assert.That(unknownEst.QualityBand, Is.EqualTo(LatencyQualityBand.Unknown));

            sim.SetRoomMode(remoteRoom.RoomId, LocalLatencySimulationMode.Timeout);
            OperationResult<RoomLatencyEstimate> timedOut = sim.EstimateRoomLatencyAsync(remoteRoom, CancellationToken.None).GetAwaiter().GetResult();
            Assert.That(timedOut.Succeeded, Is.False);
            Assert.That(timedOut.ErrorCode, Is.EqualTo(MultiplayerErrorCode.Timeout));
        }

        [Test]
        public void BotSeatsAndMaxMembersClampGuard_EnforceCapacityAndOccupancyGeneration()
        {
            LocalDevelopmentRoomOptions options = CreateOptions(LocalMultiplayerRole.Host, maxMembers: 3);
            LocalDevelopmentRoomService service = new LocalDevelopmentRoomService(options);
            service.CreateAsync(
                new RoomCreateOptions(RoomVisibility.Private, 3, false, options.ProtocolVersion, options.Compatibility),
                CancellationToken.None).GetAwaiter().GetResult();

            OperationResult<RoomMember> bot1 = service.AddBotSeatAsync("dps", "Bot1", -1, CancellationToken.None).GetAwaiter().GetResult();
            OperationResult<RoomMember> bot2 = service.AddBotSeatAsync("healer", "Bot2", -1, CancellationToken.None).GetAwaiter().GetResult();
            Assert.That(bot1.Succeeded, Is.True);
            Assert.That(bot2.Succeeded, Is.True);
            Assert.That(service.CurrentRoom.Members.Count, Is.EqualTo(3));
            Assert.That(service.CurrentRoom.Metadata.BotCount, Is.EqualTo(2));

            // Room is full (1 host + 2 bots == MaxMembers 3).
            OperationResult<RoomMember> bot3 = service.AddBotSeatAsync("tank", "Bot3", -1, CancellationToken.None).GetAwaiter().GetResult();
            Assert.That(bot3.Succeeded, Is.False);
            Assert.That(bot3.ErrorCode, Is.EqualTo(MultiplayerErrorCode.RoomFull));

            // Mid-lobby MaxMembers clamp guard prevents shrinking below occupied count (3).
            OperationResult<int> clamped = service.SetMaxMembers(1);
            Assert.That(clamped.Succeeded, Is.True);
            Assert.That(clamped.Value, Is.EqualTo(3));
            Assert.That(service.CurrentRoom.MaxMembers, Is.EqualTo(3));

            // Stale occupancy generation fails; exact occupancy generation removes bot cleanly.
            Assert.That(service.TryGetSeatOccupancyGeneration(bot1.Value.SeatIndex, out ulong occGen), Is.True);
            OperationResult staleRemove = service.RemoveBotSeatAsync(bot1.Value.SeatIndex, occGen + 99, CancellationToken.None).GetAwaiter().GetResult();
            Assert.That(staleRemove.ErrorCode, Is.EqualTo(MultiplayerErrorCode.StaleOperation));

            OperationResult removed = service.RemoveBotSeatAsync(bot1.Value.SeatIndex, occGen, CancellationToken.None).GetAwaiter().GetResult();
            Assert.That(removed.Succeeded, Is.True);
            Assert.That(service.CurrentRoom.Metadata.BotCount, Is.EqualTo(1));
        }

        [Test]
        public void Moderation_KickBlocksPeerAndDisbandRevokesCodeAndBumpsGeneration()
        {
            long nowMs = 1_700_000_000_000L;
            InMemoryLocalRoomDirectoryStore store = new InMemoryLocalRoomDirectoryStore(
                TimeSpan.FromMinutes(5),
                () => nowMs);
            LocalDevelopmentRoomOptions hostOptions = CreateOptions(LocalMultiplayerRole.Host, maxMembers: 4)
                .WithRoomCode("KCK234");
            LocalDevelopmentRoomService host = new LocalDevelopmentRoomService(
                hostOptions,
                store,
                utcNowUnixMsProvider: () => nowMs);
            FakeConnectionDriver driver = new FakeConnectionDriver();
            host.AttachConnectionDriver(driver);

            RoomSnapshot created = host.CreateAsync(
                new RoomCreateOptions(RoomVisibility.Public, 4, false, hostOptions.ProtocolVersion, hostOptions.Compatibility),
                CancellationToken.None).GetAwaiter().GetResult().Value;

            // Client joins via store so it can observe disband on RefreshAsync.
            LocalDevelopmentRoomOptions clientOptions = LocalDevelopmentRoomOptions.CreateDiscoveryClient(
                hostOptions.ExpectedRemoteUser,
                hostOptions.Compatibility,
                hostOptions.ProtocolVersion);
            LocalDevelopmentRoomService client = new LocalDevelopmentRoomService(
                clientOptions,
                store,
                utcNowUnixMsProvider: () => nowMs);
            Assert.That(client.JoinAsync(created.Id, CancellationToken.None).GetAwaiter().GetResult().Succeeded, Is.True);

            driver.Emit(new ConnectionEvent(
                ConnectionEventType.PeerConnected,
                hostOptions.ExpectedRemoteUser.Id,
                MultiplayerErrorCode.None,
                string.Empty));
            Assert.That(host.TryGetSeatOccupancyGeneration(1, out ulong guestOccGen), Is.True);
            Assert.That(host.TryGetSeatOccupancyGeneration(0, out ulong hostOccGen), Is.True);

            // Cannot kick Host.
            OperationResult<ModerationKickOutcome> kickHost = host.KickSeatAsync(
                new KickTargetDescriptor(created.SessionId, host.CurrentStateEpoch, 0, hostOptions.HostUser.Id, hostOccGen),
                "test",
                CancellationToken.None).GetAwaiter().GetResult();
            Assert.That(kickHost.Succeeded, Is.False);
            Assert.That(kickHost.ErrorCode, Is.EqualTo(MultiplayerErrorCode.ModerationDenied));

            // Kick guest succeeds, removes seat, and blocks re-authorization with KickedByHost.
            OperationResult<ModerationKickOutcome> kickGuest = host.KickSeatAsync(
                new KickTargetDescriptor(created.SessionId, host.CurrentStateEpoch, 1, hostOptions.ExpectedRemoteUser.Id, guestOccGen),
                "multiplayer.moderation.kicked",
                CancellationToken.None).GetAwaiter().GetResult();
            Assert.That(kickGuest.Succeeded, Is.True);
            Assert.That(host.CurrentRoom.Members.Count, Is.EqualTo(1));
            Assert.That(host.AuthorizeRemoteUser(hostOptions.ExpectedRemoteUser.Id).ErrorCode,
                Is.EqualTo(MultiplayerErrorCode.KickedByHost));

            // Disband sets HostDisbanded, bumps SessionGeneration, and revokes room code in directory store.
            long genBeforeDisband = host.CurrentRoom.SessionGeneration;
            OperationResult disbanded = host.DisbandRoomAsync("multiplayer.moderation.disbanded", CancellationToken.None)
                .GetAwaiter().GetResult();
            Assert.That(disbanded.Succeeded, Is.True);
            Assert.That(host.CurrentRoom.IsClosed, Is.True);
            Assert.That(host.CurrentRoom.ClosedReason, Is.EqualTo(RoomClosedReason.HostDisbanded));
            Assert.That(host.CurrentRoom.RoomCode, Is.Empty);
            Assert.That(host.CurrentRoom.SessionGeneration, Is.EqualTo(genBeforeDisband + 1));
            Assert.That(store.TryFindByCode("KCK234", out _), Is.False);

            // Client refresh observes HostDisbanded and bumped generation.
            OperationResult<RoomSnapshot> refreshed = client.RefreshAsync(CancellationToken.None).GetAwaiter().GetResult();
            Assert.That(refreshed.Succeeded, Is.True);
            Assert.That(refreshed.Value.IsClosed, Is.True);
            Assert.That(refreshed.Value.ClosedReason, Is.EqualTo(RoomClosedReason.HostDisbanded));
            Assert.That(refreshed.Value.SessionGeneration, Is.EqualTo(genBeforeDisband + 1));
        }

        [Test]
        public void KickedPeer_PeerDisconnectedAndLatePeerConnectedDoNotResurrectSeat()
        {
            long nowMs = 1_700_000_000_000L;
            InMemoryLocalRoomDirectoryStore store = new InMemoryLocalRoomDirectoryStore(
                TimeSpan.FromMinutes(5),
                () => nowMs);
            LocalDevelopmentRoomOptions hostOptions = CreateOptions(LocalMultiplayerRole.Host, maxMembers: 4)
                .WithRoomCode("NRZ234");
            LocalDevelopmentRoomService host = new LocalDevelopmentRoomService(
                hostOptions,
                store,
                utcNowUnixMsProvider: () => nowMs);
            FakeConnectionDriver driver = new FakeConnectionDriver();
            host.AttachConnectionDriver(driver);

            RoomSnapshot created = host.CreateAsync(
                new RoomCreateOptions(RoomVisibility.Public, 4, false, hostOptions.ProtocolVersion, hostOptions.Compatibility),
                CancellationToken.None).GetAwaiter().GetResult().Value;

            driver.Emit(new ConnectionEvent(
                ConnectionEventType.PeerConnected,
                hostOptions.ExpectedRemoteUser.Id,
                MultiplayerErrorCode.None,
                string.Empty));
            Assert.That(host.TryGetSeatOccupancyGeneration(1, out ulong guestOccGen), Is.True);
            Assert.That(host.KickSeatAsync(
                new KickTargetDescriptor(created.SessionId, host.CurrentStateEpoch, 1, hostOptions.ExpectedRemoteUser.Id, guestOccGen),
                "multiplayer.moderation.kicked",
                CancellationToken.None).GetAwaiter().GetResult().Succeeded, Is.True);

            List<PlatformRoomEvent> postKickEvents = new List<PlatformRoomEvent>();
            host.RoomEvent += postKickEvents.Add;

            // Transport PeerDisconnected arriving after kick MUST NOT resurrect the kicked peer.
            driver.Emit(new ConnectionEvent(
                ConnectionEventType.PeerDisconnected,
                hostOptions.ExpectedRemoteUser.Id,
                MultiplayerErrorCode.None,
                string.Empty));
            // Late PeerConnected for the kicked peer MUST also be ignored.
            driver.Emit(new ConnectionEvent(
                ConnectionEventType.PeerConnected,
                hostOptions.ExpectedRemoteUser.Id,
                MultiplayerErrorCode.None,
                string.Empty));

            Assert.That(host.CurrentRoom.Members.Count, Is.EqualTo(1));
            Assert.That(host.CurrentRoom.Metadata.GraceReservedCount, Is.Zero);
            Assert.That(postKickEvents, Is.Empty);
            Assert.That(store.TryFindByRoomId(created.Id, out LocalDirectoryRoomEntry stored), Is.True);
            Assert.That(stored.MemberCount, Is.EqualTo(1));
        }

        [Test]
        public void FileLocalRoomDirectoryStore_LockedFreshCodeFileReturnsCollisionWithoutClobberingCompetitor()
        {
            string tempDir = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "ze_local_dir_lock_" + Guid.NewGuid().ToString("N"));
            try
            {
                long nowMs = 1_700_000_000_000L;
                FileLocalRoomDirectoryStore store = new FileLocalRoomDirectoryStore(
                    tempDir,
                    TimeSpan.FromMinutes(2),
                    TimeSpan.FromSeconds(30),
                    () => nowMs);

                string codePath = System.IO.Path.Combine(tempDir, "codes", "code_LCK234.room");
                byte[] competitorPayload = System.Text.Encoding.UTF8.GetBytes("live-competitor-in-progress");
                using (System.IO.FileStream exclusiveLock = new System.IO.FileStream(
                    codePath,
                    System.IO.FileMode.CreateNew,
                    System.IO.FileAccess.ReadWrite,
                    System.IO.FileShare.None))
                {
                    exclusiveLock.Write(competitorPayload, 0, competitorPayload.Length);
                    exclusiveLock.Flush(true);

                    LocalDirectoryRoomEntry challenger = MakeDirectoryEntry(
                        "room-challenger", "LCK234", 1, 4, true, false, TestData.Compatibility);
                    OperationResult<LocalDirectoryRoomEntry> publish = store.Publish(challenger);
                    Assert.That(publish.Succeeded, Is.False);
                    Assert.That(publish.ErrorCode, Is.EqualTo(MultiplayerErrorCode.RoomCodeAmbiguous));
                }

                // Competitor's bytes were NEVER clobbered.
                Assert.That(System.IO.File.ReadAllText(codePath), Is.EqualTo("live-competitor-in-progress"));

                // Once the corrupt file becomes older than staleTempFileAge, a fresh publish can replace it cleanly.
                System.IO.File.SetLastWriteTimeUtc(
                    codePath,
                    DateTimeOffset.FromUnixTimeMilliseconds(nowMs - 60_000L).UtcDateTime);
                LocalDirectoryRoomEntry replacement = MakeDirectoryEntry(
                    "room-replacement", "LCK234", 1, 4, true, false, TestData.Compatibility);
                OperationResult<LocalDirectoryRoomEntry> replaced = store.Publish(replacement);
                Assert.That(replaced.Succeeded, Is.True);
                Assert.That(store.TryFindByCode("LCK234", out LocalDirectoryRoomEntry found), Is.True);
                Assert.That(found.RoomId, Is.EqualTo(new RoomId("room-replacement")));
            }
            finally
            {
                if (System.IO.Directory.Exists(tempDir))
                {
                    System.IO.Directory.Delete(tempDir, true);
                }
            }
        }

        [Test]
        public async Task DirectoryJoinedClient_RefreshReturnsHostLeftWhenHostRemovesEntry_AndCoordinatorConvergesImmediately()
        {
            long nowMs = 1_700_000_000_000L;
            var store = new InMemoryLocalRoomDirectoryStore(TimeSpan.FromMinutes(5), () => nowMs);
            LocalDevelopmentRoomOptions hostOptions = CreateOptions(LocalMultiplayerRole.Host, maxMembers: 4)
                .WithRoomCode("HLF234");
            var host = new LocalDevelopmentRoomService(hostOptions, store, utcNowUnixMsProvider: () => nowMs);

            RoomSnapshot created = (await host.CreateAsync(
                new RoomCreateOptions(RoomVisibility.Public, 4, false, hostOptions.ProtocolVersion, hostOptions.Compatibility),
                CancellationToken.None)).Value;

            LocalDevelopmentRoomOptions clientOptions = LocalDevelopmentRoomOptions.CreateDiscoveryClient(
                hostOptions.ExpectedRemoteUser,
                hostOptions.Compatibility,
                hostOptions.ProtocolVersion);
            var clientService = new LocalDevelopmentRoomService(clientOptions, store, utcNowUnixMsProvider: () => nowMs);
            var driver = new FakeConnectionDriver();
            var game = new FakeGameAdapter();
            var config = new FakeSessionSettings
            {
                ReconnectRetryIntervals = new[] { TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero }
            };
            var coordinator = new MultiplayerSessionCoordinator(config, clientService, driver, game);

            try
            {
                Assert.That((await coordinator.InitializeAsync(CancellationToken.None)).Succeeded, Is.True);
                Assert.That((await coordinator.JoinRoomAsync(created.Id, CancellationToken.None)).Succeeded, Is.True);

                // Advance client to InGame, then simulate transport drop and host LeaveAsync removing directory entry.
                Assert.That(coordinator.ConfirmRemoteSessionStarted(created.SessionId, created.SessionGeneration + 1).Succeeded, Is.True);
                Assert.That(coordinator.Phase, Is.EqualTo(SessionPhase.InGame));

                Assert.That((await host.LeaveAsync(CancellationToken.None)).Succeeded, Is.True);
                Assert.That(store.TryFindByRoomId(created.Id, out _), Is.False);

                OperationResult<RoomSnapshot> directRefresh = await clientService.RefreshAsync(CancellationToken.None);
                Assert.That(directRefresh.Succeeded, Is.False);
                Assert.That(directRefresh.ErrorCode, Is.EqualTo(MultiplayerErrorCode.HostLeft));

                driver.Emit(new ConnectionEvent(
                    ConnectionEventType.LocalDisconnected,
                    hostOptions.ExpectedRemoteUser.Id,
                    MultiplayerErrorCode.TransportFailed,
                    "drop"));
                Assert.That(coordinator.Phase, Is.EqualTo(SessionPhase.Reconnecting));

                int startsBefore = driver.StartClientCalls;
                OperationResult reconnect = await coordinator.ReconnectClientAsync(CancellationToken.None);
                Assert.That(reconnect.Succeeded, Is.False);
                Assert.That(reconnect.ErrorCode, Is.EqualTo(MultiplayerErrorCode.HostLeft));
                Assert.That(coordinator.Phase, Is.EqualTo(SessionPhase.Recovery));
                Assert.That(driver.StartClientCalls, Is.EqualTo(startsBefore));

                // Non-directory static fallback join without a store entry keeps returning Success on RefreshAsync.
                LocalDevelopmentRoomOptions staticClientOptions = CreateOptions(LocalMultiplayerRole.Client, roomId: "static-only-room");
                var staticClient = new LocalDevelopmentRoomService(staticClientOptions, store, utcNowUnixMsProvider: () => nowMs);
                Assert.That((await staticClient.JoinAsync(new RoomId("static-only-room"), CancellationToken.None)).Succeeded, Is.True);
                OperationResult<RoomSnapshot> staticRefresh = await staticClient.RefreshAsync(CancellationToken.None);
                Assert.That(staticRefresh.Succeeded, Is.True);
                Assert.That(staticRefresh.Value.Id, Is.EqualTo(new RoomId("static-only-room")));
                await staticClient.DisposeAsync();
            }
            finally
            {
                await coordinator.DisposeAsync();
                await host.DisposeAsync();
            }
        }

        [Test]
        public void FileLocalRoomDirectoryStore_RejectsOutOfByteRangeClosedReasonAndTopology()
        {
            string tempDir = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "ze_local_dir_enum_" + Guid.NewGuid().ToString("N"));
            try
            {
                long nowMs = 1_700_000_000_000L;
                var store = new FileLocalRoomDirectoryStore(
                    tempDir,
                    TimeSpan.FromMinutes(2),
                    TimeSpan.FromSeconds(5),
                    () => nowMs);

                // Publish one valid room so we can mutate its serialized file cleanly.
                LocalDirectoryRoomEntry valid = MakeDirectoryEntry(
                    "room-valid", "VLD234", 1, 4, true, false, TestData.Compatibility);
                Assert.That(store.Publish(valid).Succeeded, Is.True);

                string roomsDir = System.IO.Path.Combine(tempDir, "rooms");
                string[] files = System.IO.Directory.GetFiles(roomsDir, "*.room");
                Assert.That(files.Length, Is.EqualTo(1));
                string validText = System.IO.File.ReadAllText(files[0]);

                // Corrupt closed_reason=256 (which previously wrapped (byte)256 -> 0 None!).
                string badClosed = validText
                    .Replace("room_id=room-valid", "room_id=room-bad-closed")
                    .Replace("room_code=VLD234", "room_code=BAD234")
                    .Replace("closed_reason=0", "closed_reason=256");
                string badClosedPath = System.IO.Path.Combine(roomsDir, "room_bad_closed.room");
                System.IO.File.WriteAllText(badClosedPath, badClosed);

                // Corrupt topology=256 (which previously wrapped (byte)256 -> 0 ListenHost!).
                string badTopology = validText
                    .Replace("room_id=room-valid", "room_id=room-bad-topo")
                    .Replace("room_code=VLD234", "room_code=BAD567")
                    .Replace("topology=0", "topology=256");
                string badTopoPath = System.IO.Path.Combine(roomsDir, "room_bad_topo.room");
                System.IO.File.WriteAllText(badTopoPath, badTopology);

                Assert.That(store.TryFindByRoomId(new RoomId("room-valid"), out _), Is.True);
                Assert.That(store.TryFindByRoomId(new RoomId("room-bad-closed"), out _), Is.False);
                Assert.That(store.TryFindByRoomId(new RoomId("room-bad-topo"), out _), Is.False);

                // Ensure ListPublic also ignores both corrupted files.
                string publicBadClosed = badClosed.Replace("visibility=0", "visibility=2");
                string publicBadTopo = badTopology.Replace("visibility=0", "visibility=2");
                System.IO.File.WriteAllText(badClosedPath, publicBadClosed);
                System.IO.File.WriteAllText(badTopoPath, publicBadTopo);
                Assert.That(store.ListPublic().Count, Is.EqualTo(0));
            }
            finally
            {
                if (System.IO.Directory.Exists(tempDir))
                {
                    System.IO.Directory.Delete(tempDir, true);
                }
            }
        }

        private static RoomMember FindBySeat(RoomSnapshot room, int seatIndex)
        {
            for (int i = 0; i < room.Members.Count; i++)
            {
                if (room.Members[i].SeatIndex == seatIndex)
                {
                    return room.Members[i];
                }
            }

            Assert.Fail("Seat " + seatIndex + " not found.");
            return default(RoomMember);
        }

        private static LocalDirectoryRoomEntry MakeDirectoryEntry(
            string roomId,
            string roomCode,
            int members,
            int maxMembers,
            bool joinable,
            bool closed,
            CompatibilityDescriptor compatibility)
        {
            return new LocalDirectoryRoomEntry(
                new RoomId(roomId),
                new SessionId("sess-" + roomId),
                1,
                roomCode,
                new PlatformUser(new PlatformUserId("host-" + roomId), "Host"),
                "127.0.0.1",
                7770,
                members,
                maxMembers,
                0,
                RoomVisibility.Private,
                joinable,
                closed,
                closed ? RoomClosedReason.HostDisbanded : RoomClosedReason.None,
                SessionTopology.ListenHost,
                default(RoomPasswordAccess),
                "1",
                compatibility,
                1_700_000_000_000L,
                1_700_000_000_000L,
                1_700_000_600_000L);
        }

        private sealed class FakeMultiCodeDirectoryStore : ILocalRoomDirectoryStore, ILocalRoomMultiCodeDirectoryStore
        {
            private readonly List<LocalDirectoryRoomEntry> _entries = new List<LocalDirectoryRoomEntry>();

            public void AddEntry(LocalDirectoryRoomEntry entry) => _entries.Add(entry);

            public OperationResult<LocalDirectoryRoomEntry> Publish(LocalDirectoryRoomEntry entry)
            {
                _entries.Add(entry);
                return OperationResult<LocalDirectoryRoomEntry>.Success(entry);
            }

            public OperationResult<LocalDirectoryRoomEntry> Update(LocalDirectoryRoomEntry entry) => Publish(entry);
            public OperationResult Remove(RoomId roomId) => OperationResult.Success();

            public bool TryFindByCode(string roomCode, out LocalDirectoryRoomEntry entry)
            {
                IReadOnlyList<LocalDirectoryRoomEntry> all = FindAllByCode(roomCode);
                if (all.Count > 0)
                {
                    entry = all[0];
                    return true;
                }

                entry = default;
                return false;
            }

            public bool TryFindByRoomId(RoomId roomId, out LocalDirectoryRoomEntry entry)
            {
                for (int i = 0; i < _entries.Count; i++)
                {
                    if (_entries[i].RoomId == roomId)
                    {
                        entry = _entries[i];
                        return true;
                    }
                }

                entry = default;
                return false;
            }

            public IReadOnlyList<LocalDirectoryRoomEntry> FindAllByCode(string roomCode)
            {
                List<LocalDirectoryRoomEntry> found = new List<LocalDirectoryRoomEntry>();
                if (!RoomCodeUtility.TryNormalize(roomCode, out string norm))
                {
                    return found.AsReadOnly();
                }

                for (int i = 0; i < _entries.Count; i++)
                {
                    if (string.Equals(_entries[i].RoomCode, norm, StringComparison.Ordinal))
                    {
                        found.Add(_entries[i]);
                    }
                }

                return found.AsReadOnly();
            }

            public IReadOnlyList<LocalDirectoryRoomEntry> ListPublic() => Array.Empty<LocalDirectoryRoomEntry>();
            public int PruneExpired(long? utcNowUnixMs = null) => 0;
        }

        private static LocalDevelopmentRoomOptions CreateOptions(
            LocalMultiplayerRole role,
            int maxMembers = 2,
            string roomId = "local-room")
        {
            PlatformUser host = new PlatformUser(new PlatformUserId("local-host"), "Host");
            PlatformUser client = new PlatformUser(new PlatformUserId("local-client"), "Client");
            return new LocalDevelopmentRoomOptions(
                role,
                "127.0.0.1",
                7770,
                new RoomId(roomId),
                new SessionId("local-session"),
                1,
                role == LocalMultiplayerRole.Host ? host : client,
                host,
                role == LocalMultiplayerRole.Host ? client : host,
                TestData.Compatibility,
                "1",
                maxMembers,
                RoomVisibility.Private);
        }
    }
}
