using System;
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Multiplayer.Presentation;
using ZeroEngine.Multiplayer.Protocol;
using ZeroEngine.Multiplayer.Session;

namespace ZeroEngine.Multiplayer.Tests
{
    public sealed class BotSeatAndCompatTests
    {
        private sealed class BotPolicySettings : IMultiplayerSessionSettings, IMultiplayerSessionBotSettings
        {
            private readonly FakeSessionSettings _inner = new FakeSessionSettings();
            public int MinimumPlayersToStart { get; set; } = 4;
            public int MinimumHumanPlayersToStart { get; set; } = 2;
            public RoomVisibility DefaultVisibility => _inner.DefaultVisibility;
            public int MaxPlayers => 4;
            public bool AllowJoinInProgress => _inner.AllowJoinInProgress;
            public TimeSpan CreateTimeout => _inner.CreateTimeout;
            public TimeSpan JoinTimeout => _inner.JoinTimeout;
            public TimeSpan ConnectionTimeout => _inner.ConnectionTimeout;
            public TimeSpan InitialSyncTimeout => _inner.InitialSyncTimeout;
            public TimeSpan StartTimeout => _inner.StartTimeout;
            public TimeSpan LeaveTimeout => _inner.LeaveTimeout;
            public bool ReconnectEnabled => _inner.ReconnectEnabled;
            public TimeSpan ReconnectGracePeriod => _inner.ReconnectGracePeriod;
            public int ReconnectMaxAttempts => _inner.ReconnectMaxAttempts;
            public TimeSpan ReconnectAttemptTimeout => _inner.ReconnectAttemptTimeout;
            public IReadOnlyList<TimeSpan> ReconnectRetryIntervals => _inner.ReconnectRetryIntervals;
            public TimeSpan ReconnectHardDeadline => _inner.ReconnectHardDeadline;
            public string ProtocolVersion => _inner.ProtocolVersion;
            public BuildMatchPolicy BuildMatchPolicy => _inner.BuildMatchPolicy;
        }

        [Test]
        public void LegacyConstructorsAndEnumValues_RemainBinaryCompatibleAndPreserveMetadata()
        {
            // Verify tail-append enum stability (no existing value shifted).
            Assert.That((int)TransportMode.SteamP2P, Is.EqualTo(0));
            Assert.That((int)TransportMode.LocalDirect, Is.EqualTo(1));
            Assert.That((int)TransportMode.LanDirect, Is.EqualTo(2));
            Assert.That((int)TransportMode.Relay, Is.EqualTo(3));
            Assert.That((int)DisconnectIntent.Failure, Is.EqualTo(4));
            Assert.That((int)SessionEndReason.Shutdown, Is.EqualTo(4));
            Assert.That((int)MultiplayerErrorCode.Unknown, Is.EqualTo(32));
            Assert.That((int)HandshakeRejectionCode.BuildMismatch, Is.EqualTo(8));
            Assert.That((int)HandshakeRejectionCode.KickedByHost, Is.EqualTo(9));
            Assert.That((int)HandshakeRejectionCode.RoomDisbanded, Is.EqualTo(10));

            // Legacy 4-param RoomMember ctor.
            var human = new RoomMember(TestData.Host, MemberConnectionPhase.LobbyOnly, true, 0);
            Assert.That(human.SeatKind, Is.EqualTo(RoomSeatKind.Human));
            Assert.That(human.BotProfileId, Is.EqualTo(string.Empty));
            Assert.That(human.IsBot, Is.False);

            // Bot 6-param RoomMember preserves SeatKind & BotProfileId across WithConnectionPhase & WithUser.
            var bot = new RoomMember(new PlatformUser(new PlatformUserId("bot:1"), "Bot 1"), MemberConnectionPhase.Ready, false, 1, RoomSeatKind.Bot, "easy_ai");
            RoomMember botUpdated = bot.WithConnectionPhase(MemberConnectionPhase.Ready).WithUser(new PlatformUser(new PlatformUserId("bot:1"), "Bot Alpha"));
            Assert.That(botUpdated.SeatKind, Is.EqualTo(RoomSeatKind.Bot));
            Assert.That(botUpdated.BotProfileId, Is.EqualTo("easy_ai"));
            Assert.That(botUpdated.User.DisplayName, Is.EqualTo("Bot Alpha"));

            // Legacy 5-param RoomListing ctor.
            var legacyListing = new RoomListing(new RoomId("r-1"), TestData.Host, 1, 4, false);
            Assert.That(legacyListing.RoomCode, Is.EqualTo(string.Empty));
            Assert.That(legacyListing.Latency.QualityBand, Is.EqualTo(LatencyQualityBand.Unknown));
            Assert.That(legacyListing.OpenSlots, Is.EqualTo(3));

            // Legacy 17-param & 18-param RoomSnapshot ctors + With* preservation.
            Assert.That(RoomPasswordAccess.TryCreate("secret", out RoomPasswordAccess pwd, out _), Is.True);
            var legacy17 = new RoomSnapshot(
                new RoomId("r-17"), TestData.Host.Id, new[] { human }, 4, RoomVisibility.Public, true,
                "p", "1", "g", "c", "b", "gr", new SessionId("s"), 1, SessionPhase.InRoom, false, "127.0.0.1");
            Assert.That(legacy17.RoomCode, Is.EqualTo(string.Empty));

            var snap19 = new RoomSnapshot(
                new RoomId("r-19"), TestData.Host.Id, new[] { human, bot }, 4, RoomVisibility.Public, true,
                "p", "1", "g", "c", "b", "gr", new SessionId("s"), 1, SessionPhase.InRoom, false, "127.0.0.1",
                pwd, new RoomSnapshotMetadata("K9M4P2", RoomClosedReason.None, SessionTopology.ListenHost, 1, 0));

            RoomSnapshot afterPhase = snap19
                .WithMemberPhase(TestData.Host.Id, MemberConnectionPhase.Ready)
                .WithSession(2, SessionPhase.Ready, false, true);
            Assert.That(afterPhase.PasswordAccess.IsLocked, Is.True);
            Assert.That(afterPhase.RoomCode, Is.EqualTo("K9M4P2"));
            Assert.That(afterPhase.Members[1].IsBot, Is.True);
            Assert.That(afterPhase.Members[1].BotProfileId, Is.EqualTo("easy_ai"));

            // Legacy 10-param SeatRecord ctor & 7-param With(...) preserve OccupancyGeneration & BotProfileId.
            var legacySeat = new SeatRecord(0, 10, TestData.Host.Id, "host", true, false, SeatLifecycleStatus.Connected, 1u, 0d, 1ul);
            Assert.That(legacySeat.OccupancyGeneration, Is.EqualTo(0ul));
            var botSeat = new SeatRecord(1, -1, new PlatformUserId("bot:1"), "Bot1", false, true, SeatLifecycleStatus.Connected, 1u, 0d, 2ul, 7ul, RoomSeatKind.Bot, "hard_ai");
            SeatRecord botSeatWith = botSeat.With(status: SeatLifecycleStatus.InGame);
            Assert.That(botSeatWith.OccupancyGeneration, Is.EqualTo(7ul));
            Assert.That(botSeatWith.SeatKind, Is.EqualTo(RoomSeatKind.Bot));
            Assert.That(botSeatWith.BotProfileId, Is.EqualTo("hard_ai"));

            // Legacy MultiplayerSeatBadgeModel ctor untouched.
            var badge = new MultiplayerSeatBadgeModel(0, "Host", true, MultiplayerPeerLifeState.Alive, 100f, 100f);
            Assert.That(badge.SeatLabel, Is.EqualTo("P1"));
        }

        [Test]
        public void AuthenticatedSeatRegistry_OccupancyGenerationAndBotSeatsAreStrictlyIsolated()
        {
            var registry = new AuthenticatedSeatRegistry(maxSeats: 4, initialEpoch: 1u);

            Assert.That(registry.TryBindSeat(10, TestData.Host.Id, "Host", true, out SeatRecord hostSeat, out _), Is.True);
            ulong hostOccGen = hostSeat.OccupancyGeneration;
            Assert.That(hostOccGen, Is.GreaterThan(0ul));

            // Ready & lifecycle changes bump Revision but NEVER bump OccupancyGeneration.
            Assert.That(registry.TrySetReady(10, true, out SeatRecord readyHost), Is.True);
            Assert.That(readyHost.OccupancyGeneration, Is.EqualTo(hostOccGen));
            Assert.That(readyHost.Revision, Is.GreaterThan(hostSeat.Revision));

            Assert.That(registry.TryUpdateLifecycle(10, SeatLifecycleStatus.InGame, out SeatRecord inGameHost), Is.True);
            Assert.That(inGameHost.OccupancyGeneration, Is.EqualTo(hostOccGen));

            // Connectionless Bot seat uses ConnectionId = -1 and shares 1-32 seat table.
            Assert.That(registry.TryBindBotSeat("scout_ai", "Bot Scout", out SeatRecord botSeat, out _), Is.True);
            Assert.That(botSeat.SeatIndex, Is.EqualTo(1));
            Assert.That(botSeat.ConnectionId, Is.EqualTo(-1));
            Assert.That(botSeat.IsBot, Is.True);
            Assert.That(botSeat.IsConnected, Is.False);
            Assert.That(botSeat.IsOccupied, Is.True);
            Assert.That(registry.ConnectedCount, Is.EqualTo(1));
            Assert.That(registry.BotCount, Is.EqualTo(1));

            // Human guest binds into seat 2, then disconnects into grace.
            Assert.That(registry.TryBindSeat(20, TestData.Guest.Id, "Guest", false, out SeatRecord guestSeat, out _), Is.True);
            Assert.That(guestSeat.SeatIndex, Is.EqualTo(2));
            Assert.That(registry.TryMarkDisconnected(20, 50d, allowGraceReuse: true, out SeatRecord graceSeat), Is.True);
            Assert.That(graceSeat.OccupancyGeneration, Is.EqualTo(guestSeat.OccupancyGeneration));

            SeatCapacitySummary summary = registry.GetCapacitySummary();
            Assert.That(summary.MaxSeats, Is.EqualTo(4));
            Assert.That(summary.HumanConnectedCount, Is.EqualTo(1));
            Assert.That(summary.HumanReadyCount, Is.EqualTo(1));
            Assert.That(summary.BotCount, Is.EqualTo(1));
            Assert.That(summary.GraceReservedCount, Is.EqualTo(1));
            Assert.That(summary.EffectiveOpenSlots, Is.EqualTo(1));

            // Grace reconnect increments OccupancyGeneration.
            Assert.That(registry.TryBindSeat(21, TestData.Guest.Id, "Guest", false, out SeatRecord reboundSeat, out _), Is.True);
            Assert.That(reboundSeat.SeatIndex, Is.EqualTo(2));
            Assert.That(reboundSeat.OccupancyGeneration, Is.GreaterThan(guestSeat.OccupancyGeneration));

            // Releasing a human seat via TryReleaseBotSeat fails with SeatKindMismatch.
            Assert.That(registry.TryReleaseBotSeat(0, hostOccGen, out _, out SeatRegistryError kindErr), Is.False);
            Assert.That(kindErr, Is.EqualTo(SeatRegistryError.SeatKindMismatch));

            // Releasing bot with wrong OccupancyGeneration fails, correct succeeds.
            Assert.That(registry.TryReleaseBotSeat(botSeat.SeatIndex, botSeat.OccupancyGeneration + 99, out _, out SeatRegistryError occErr), Is.False);
            Assert.That(occErr, Is.EqualTo(SeatRegistryError.OccupancyMismatch));
            Assert.That(registry.TryReleaseBotSeat(botSeat.SeatIndex, botSeat.OccupancyGeneration, out _, out _), Is.True);
            Assert.That(registry.BotCount, Is.EqualTo(0));
        }

        [Test]
        public void LobbyViewModel_IgnoresBotsForHostLeaveConfirmAndHonorsBotStartRulesAndQueryGeneration()
        {
            var settings = new FakeSessionSettings { MaxPlayers = 4, MinimumPlayersToStart = 2 };
            var vm = new MultiplayerLobbyViewModel(settings);

            var bot1 = new RoomMember(new PlatformUser(new PlatformUserId("bot:1"), "Bot 1"), MemberConnectionPhase.Ready, false, 1, RoomSeatKind.Bot, "ai_1");
            var hostOnlyWithBotRoom = new RoomSnapshot(
                new RoomId("r-bot"),
                TestData.Host.Id,
                new[] { new RoomMember(TestData.Host, MemberConnectionPhase.Ready, true, 0), bot1 },
                4,
                RoomVisibility.FriendsOnly,
                true,
                "p", "1", "g", "c", "b", "gr", new SessionId("s-bot"), 1, SessionPhase.Ready, false,
                string.Empty, default, new RoomSnapshotMetadata("BOT234"));

            vm.ApplySnapshot(new MultiplayerSessionSnapshot(
                SessionPhase.Ready, hostOnlyWithBotRoom, TestData.Host, true, false,
                RetryOperationKind.None, OperationResult.Success(), TimeSpan.Zero));

            Assert.That(vm.MemberCount, Is.EqualTo(2));
            Assert.That(vm.HumanMemberCount, Is.EqualTo(1));
            Assert.That(vm.ReadyHumanCount, Is.EqualTo(1));
            Assert.That(vm.BotCount, Is.EqualTo(1));
            Assert.That(vm.EffectiveOpenSlots, Is.EqualTo(2));
            Assert.That(vm.RoomCode, Is.EqualTo("BOT234"));
            Assert.That(vm.CanStart, Is.True);
            Assert.That(vm.CanAddBot, Is.True);
            Assert.That(vm.CanRemoveBot, Is.True);

            // Host alone with bots leaves immediately without confirmation prompt!
            Assert.That(vm.RequestLeaveOrBack(), Is.EqualTo(LobbyLeaveDecision.LeaveRoom));

            // With an explicit MinimumHumanPlayersToStart == 2 policy, 1 human + 3 bots cannot start!
            var strictBotSettings = new BotPolicySettings { MinimumPlayersToStart = 2, MinimumHumanPlayersToStart = 2 };
            MultiplayerViewState strictState = MultiplayerViewState.Create(
                new MultiplayerSessionSnapshot(
                    SessionPhase.Ready, hostOnlyWithBotRoom, TestData.Host, true, false,
                    RetryOperationKind.None, OperationResult.Success(), TimeSpan.Zero),
                strictBotSettings);
            Assert.That(strictState.CanStart, Is.False);

            // Stale query generation listings are rejected.
            var r1 = new[] { new RoomListing(new RoomId("r-old"), TestData.Host, 1, 4, false) };
            var r2 = new[] { new RoomListing(new RoomId("r-new"), TestData.Host, 1, 4, false) };
            Assert.That(vm.ApplyRoomListings(r2, queryGeneration: 5), Is.True);
            Assert.That(vm.ApplyRoomListings(r1, queryGeneration: 3), Is.False);
            Assert.That(vm.Rooms[0].RoomId.Value, Is.EqualTo("r-new"));
        }

        [Test]
        public void RoomSnapshot_WithMemberPhaseAndWithMembers_ReconcileMetadataCountsWithoutDoubleCounting()
        {
            var host = new RoomMember(TestData.Host, MemberConnectionPhase.Ready, true, 0);
            var disconnectedGuest = new RoomMember(TestData.Guest, MemberConnectionPhase.Disconnected, false, 1);
            var bot = new RoomMember(new PlatformUser(new PlatformUserId("bot:2"), "Bot 2"), MemberConnectionPhase.Ready, false, 2, RoomSeatKind.Bot, "ai_2");

            var room = new RoomSnapshot(
                new RoomId("r-counts"),
                TestData.Host.Id,
                new[] { host, disconnectedGuest, bot },
                maxMembers: 4,
                RoomVisibility.FriendsOnly,
                true,
                "p", "1", "g", "c", "b", "gr",
                new SessionId("s-counts"),
                1,
                SessionPhase.InRoom,
                false,
                string.Empty,
                default,
                new RoomSnapshotMetadata("CNT234", RoomClosedReason.None, SessionTopology.ListenHost, botCount: 1, graceReservedCount: 1));

            SeatCapacitySummary before = room.GetCapacitySummary();
            Assert.That(before.GraceReservedCount, Is.EqualTo(1));
            Assert.That(before.BotCount, Is.EqualTo(1));
            Assert.That(before.EffectiveOpenSlots, Is.EqualTo(1));
            Assert.That(before.MeetsStartConditions(minimumTotalPlayers: 2, minimumHumanPlayers: 1), Is.False);

            // (a) Disconnected -> Ready via WithMemberPhase decrements GraceReservedCount, restores slots, meets start conditions.
            RoomSnapshot reconnected = room.WithMemberPhase(TestData.Guest.Id, MemberConnectionPhase.Ready);
            Assert.That(reconnected.Metadata.GraceReservedCount, Is.EqualTo(0));
            Assert.That(reconnected.Metadata.BotCount, Is.EqualTo(1));
            SeatCapacitySummary afterReconnect = reconnected.GetCapacitySummary();
            Assert.That(afterReconnect.GraceReservedCount, Is.EqualTo(0));
            Assert.That(afterReconnect.HumanConnectedCount, Is.EqualTo(2));
            Assert.That(afterReconnect.HumanReadyCount, Is.EqualTo(2));
            Assert.That(afterReconnect.EffectiveOpenSlots, Is.EqualTo(1));
            Assert.That(afterReconnect.MeetsStartConditions(minimumTotalPlayers: 3, minimumHumanPlayers: 2), Is.True);

            // (b) Removing a Disconnected peer via WithMembers decrements GraceReservedCount and restores open slot.
            RoomSnapshot kickedDisconnected = room.WithMembers(new[] { host, bot });
            Assert.That(kickedDisconnected.Metadata.GraceReservedCount, Is.EqualTo(0));
            Assert.That(kickedDisconnected.Metadata.BotCount, Is.EqualTo(1));
            SeatCapacitySummary afterKickDc = kickedDisconnected.GetCapacitySummary();
            Assert.That(afterKickDc.GraceReservedCount, Is.EqualTo(0));
            Assert.That(afterKickDc.EffectiveOpenSlots, Is.EqualTo(2));
            Assert.That(afterKickDc.MeetsStartConditions(minimumTotalPlayers: 2, minimumHumanPlayers: 1), Is.True);

            // (c) Removing a Bot via WithMembers decrements BotCount and restores open slot.
            RoomSnapshot botRemoved = reconnected.WithMembers(new[] { host, new RoomMember(TestData.Guest, MemberConnectionPhase.Ready, false, 1) });
            Assert.That(botRemoved.Metadata.BotCount, Is.EqualTo(0));
            Assert.That(botRemoved.Metadata.GraceReservedCount, Is.EqualTo(0));
            Assert.That(botRemoved.GetCapacitySummary().BotCount, Is.EqualTo(0));
            Assert.That(botRemoved.GetCapacitySummary().EffectiveOpenSlots, Is.EqualTo(2));

            // (d) Client-discovered room with unexpanded Metadata.BotCount > actual preserves unexpanded bot delta on human phase change.
            var discoveredClientRoom = new RoomSnapshot(
                new RoomId("r-unexpanded"),
                TestData.Host.Id,
                new[]
                {
                    new RoomMember(TestData.Host, MemberConnectionPhase.LobbyOnly, true, 0),
                    new RoomMember(TestData.Guest, MemberConnectionPhase.LobbyOnly, false, 1)
                },
                maxMembers: 4,
                RoomVisibility.Public,
                true,
                "p", "1", "g", "c", "b", "gr",
                new SessionId("s-unexp"),
                1,
                SessionPhase.InRoom,
                false,
                string.Empty,
                default,
                new RoomSnapshotMetadata("BOT789", RoomClosedReason.None, SessionTopology.ListenHost, botCount: 2, graceReservedCount: 0));

            RoomSnapshot afterHumanReady = discoveredClientRoom.WithMemberPhase(TestData.Guest.Id, MemberConnectionPhase.Ready);
            Assert.That(afterHumanReady.Metadata.BotCount, Is.EqualTo(2));
            Assert.That(afterHumanReady.GetCapacitySummary().BotCount, Is.EqualTo(2));
            Assert.That(afterHumanReady.GetCapacitySummary().EffectiveOpenSlots, Is.EqualTo(0));
        }
    }
}
