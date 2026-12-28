#if UNITY_INCLUDE_TESTS && UNITY_STANDALONE && (ZEROENGINE_MULTIPLAYER_STEAMWORKS || (STEAMWORKS_NET && !ZEROENGINE_MULTIPLAYER_STEAMWORKS_UPM_PRESENT))
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Steamworks;
using ZeroEngine.Multiplayer.Steam;

namespace ZeroEngine.Multiplayer.Tests.Steam
{
    public sealed class SteamRoomServiceTests
    {
        private const ulong HostId = 76561198000000000UL;
        private const ulong GuestId = HostId + 1;
        private const ulong FirstLobbyId = 109775241012345678UL;
        private static readonly CompatibilityDescriptor Compatibility = new CompatibilityDescriptor(
            "product", "game", "content", "build", "room");
        private static readonly PlatformUserId Guest = new PlatformUserId(GuestId.ToString(CultureInfo.InvariantCulture));

        [Test]
        public async Task FindPublicRooms_RespectsCompatibilityModeCapacityAndLockMarker()
        {
            using var api = new FakeLobbyApi();
            await using var service = new SteamRoomService(new FakeRuntime(), "pob", api);
            Assert.That(RoomPasswordAccess.TryCreate("room-pass", out RoomPasswordAccess access, out _), Is.True);
            api.AddPublishedLobby(FirstLobbyId, Options("coop", access));
            api.AddPublishedLobby(FirstLobbyId + 1, Options("pvp_duel"));
            api.AddPublishedLobby(FirstLobbyId + 2, Options("coop"));
            api.AddMember(FirstLobbyId + 2, GuestId);
            api.AddPublishedLobby(FirstLobbyId + 3, Options("coop"));
            api.SetLobbyData(new CSteamID(FirstLobbyId + 3), "pob_build", "different-build");
            api.AddPublishedLobby(FirstLobbyId + 4, Options("coop"));
            api.SetLobbyData(new CSteamID(FirstLobbyId + 4), "pob_joinable", "0");
            api.AddPublishedLobby(FirstLobbyId + 5, Options("coop"));
            api.SetLobbyData(new CSteamID(FirstLobbyId + 5), "pob_visibility", "private");

            var query = new Dictionary<string, string> { ["pob_mode"] = "coop" };
            Task<OperationResult<IReadOnlyList<RoomListing>>> pending =
                service.FindPublicRoomsAsync(Compatibility, "1", query, CancellationToken.None);
            query["pob_mode"] = "pvp_duel";
            Assert.That(api.SearchFilters["pob_mode"], Is.EqualTo("coop"));
            Assert.That(api.SearchFilters["pob_content"], Is.EqualTo(Compatibility.ContentRevision));
            Assert.That(api.SearchFilters["pob_visibility"], Is.EqualTo("public"));
            Assert.That(api.SearchFilters["pob_joinable"], Is.EqualTo("1"));
            api.CompleteSearch(0);

            OperationResult<IReadOnlyList<RoomListing>> result = await pending;
            Assert.That(result.Succeeded, Is.True, result.MessageKey);
            Assert.That(result.Value, Has.Count.EqualTo(1));
            Assert.That(result.Value[0].RoomId.Value, Is.EqualTo(FirstLobbyId.ToString(CultureInfo.InvariantCulture)));
            Assert.That(result.Value[0].MemberCount, Is.EqualTo(1));
            Assert.That(result.Value[0].MaxMembers, Is.EqualTo(2));
            Assert.That(result.Value[0].IsLocked, Is.True);
        }

        [Test]
        public async Task FindPublicRooms_TimeoutReleasesTheSearchAndLateResultDoesNotCompleteRetry()
        {
            using var api = new FakeLobbyApi();
            var timer = new ManualTimer();
            await using var service = new SteamRoomService(new FakeRuntime(), "pob", api, timer);
            var first = service.FindPublicRoomsAsync(Compatibility, "1", null, CancellationToken.None);
            timer.Expire();
            Assert.That((await first).ErrorCode, Is.EqualTo(MultiplayerErrorCode.Timeout));
            Assert.That(api.ReleasedSearchCalls, Is.EqualTo(1));

            api.AddPublishedLobby(FirstLobbyId, Options("coop"));
            var retry = service.FindPublicRoomsAsync(Compatibility, "1", null, CancellationToken.None);
            api.CompleteSearch(0, ioFailure: true);
            Assert.That(retry.IsCompleted, Is.False);
            api.CompleteSearch(1);
            Assert.That((await retry).Value, Has.Count.EqualTo(1));
            Assert.That(api.ReleasedSearchCalls, Is.EqualTo(2));
        }

        [Test]
        public async Task FindPublicRooms_CancelledSearchCanBeFollowedByAnIndependentSearch()
        {
            using var api = new FakeLobbyApi();
            using var cancel = new CancellationTokenSource();
            await using var service = new SteamRoomService(new FakeRuntime(), "pob", api, new ManualTimer());
            var first = service.FindPublicRoomsAsync(Compatibility, "1", null, cancel.Token);
            cancel.Cancel();
            Assert.That((await first).ErrorCode, Is.EqualTo(MultiplayerErrorCode.Cancelled));

            var next = service.FindPublicRoomsAsync(Compatibility, "1", null, CancellationToken.None);
            api.CompleteSearch(1);
            Assert.That((await next).Succeeded, Is.True);
        }

        [Test]
        public async Task CreateRoom_ReservedKeyFailsWithoutCallingSteam()
        {
            using var api = new FakeLobbyApi();
            await using var service = new SteamRoomService(new FakeRuntime(), "pob", api);
            var options = new RoomCreateOptions(RoomVisibility.Public, 2, false, "1", Compatibility,
                new RoomCreatePolicy(new Dictionary<string, string> { ["pob_locked"] = "1" }));

            OperationResult<RoomSnapshot> result = await service.CreateAsync(options, CancellationToken.None);
            Assert.That(result.ErrorCode, Is.EqualTo(MultiplayerErrorCode.InvalidConfiguration));
            Assert.That(result.MessageKey, Is.EqualTo("multiplayer.steam.metadata_key_conflict"));
            Assert.That(api.CreateCalls, Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task CreateRoom_LateSuccessAfterTimeoutOrCancellationOnlyLeavesItsOwnLobby(bool cancel)
        {
            using var api = new FakeLobbyApi();
            using var cancellation = new CancellationTokenSource();
            var timer = new ManualTimer();
            await using var service = new SteamRoomService(new FakeRuntime(), "pob", api, timer);
            api.AddEmptyLobby(FirstLobbyId);
            api.AddEmptyLobby(FirstLobbyId + 1);
            var first = service.CreateAsync(Options("coop"), cancellation.Token);
            if (cancel)
            {
                cancellation.Cancel();
            }
            else
            {
                timer.Expire();
            }

            Assert.That((await first).ErrorCode,
                Is.EqualTo(cancel ? MultiplayerErrorCode.Cancelled : MultiplayerErrorCode.Timeout));
            var retry = service.CreateAsync(Options("pvp_duel"), CancellationToken.None);
            api.CompleteCreate(FirstLobbyId, 0);
            Assert.That(retry.IsCompleted, Is.False);
            Assert.That(api.LeftLobbies, Is.EqualTo(new[] { FirstLobbyId }));
            Assert.That(api.GetLobbyData(new CSteamID(FirstLobbyId), "pob_mode"), Is.Empty);

            api.CompleteCreate(FirstLobbyId + 1, 1);
            Assert.That((await retry).Succeeded, Is.True);
            Assert.That(api.GetLobbyData(new CSteamID(FirstLobbyId + 1), "pob_mode"), Is.EqualTo("pvp_duel"));
        }

        [Test]
        public async Task CreateRoom_SetJoinableFailureLeavesTheNativeLobbyBeforeReportingFailure()
        {
            using var api = new FakeLobbyApi { RejectEnableJoinability = true };
            await using var service = new SteamRoomService(new FakeRuntime(), "pob", api);
            api.AddEmptyLobby(FirstLobbyId);
            var pending = service.CreateAsync(Options("coop"), CancellationToken.None);
            api.CompleteCreate(FirstLobbyId);

            Assert.That((await pending).MessageKey, Is.EqualTo("multiplayer.steam.joinable_update_failed"));
            Assert.That(api.LeftLobbies, Is.EqualTo(new[] { FirstLobbyId }));
            Assert.That(service.CurrentRoom, Is.Null);
        }

        [Test]
        public async Task CreateRoom_ThrowingSubscriberRollsBackTheNativeLobbyAndAllowsRetry()
        {
            using var api = new FakeLobbyApi();
            await using var service = new SteamRoomService(new FakeRuntime(), "pob", api);
            Action<PlatformRoomEvent> broken = _ => throw new InvalidOperationException("room observer failed");
            service.RoomEvent += broken;
            api.AddEmptyLobby(FirstLobbyId);
            var create = service.CreateAsync(Options("coop"), CancellationToken.None);
            Assert.DoesNotThrow(() => api.CompleteCreate(FirstLobbyId));
            var error = await create;
            Assert.That(error.ErrorCode, Is.EqualTo(MultiplayerErrorCode.CreateFailed));
            Assert.That(service.CurrentRoom, Is.Null);
            Assert.That(api.LeftLobbies, Is.EqualTo(new[] { FirstLobbyId }));

            service.RoomEvent -= broken;
            api.AddEmptyLobby(FirstLobbyId + 1);
            var retry = service.CreateAsync(Options("coop"), CancellationToken.None);
            api.CompleteCreate(FirstLobbyId + 1, 1);
            Assert.That((await retry).Succeeded, Is.True);
        }

        [Test]
        public async Task LeaveRoom_CancelledRefreshDoesNotPreventExplicitExit()
        {
            using var api = new FakeLobbyApi();
            await using var service = new SteamRoomService(new FakeRuntime(), "pob", api);
            api.AddEmptyLobby(FirstLobbyId);
            var creating = service.CreateAsync(Options("coop"), CancellationToken.None);
            api.CompleteCreate(FirstLobbyId);
            Assert.That((await creating).Succeeded, Is.True);

            using var cancellation = new CancellationTokenSource();
            var refresh = service.RefreshAsync(cancellation.Token);
            cancellation.Cancel();
            Assert.That((await refresh).ErrorCode, Is.EqualTo(MultiplayerErrorCode.Cancelled));
            Assert.That((await service.LeaveAsync(CancellationToken.None)).Succeeded, Is.True);
            Assert.That(api.LeftLobbies, Is.EqualTo(new[] { FirstLobbyId }));
        }

        [Test]
        public async Task Ready_RejectedWritePreservesLocalConfirmationUntilTheRoomEnds()
        {
            using var api = new FakeLobbyApi();
            var runtime = new FakeRuntime();
            await using var service = new SteamRoomService(runtime, "pob", api);
            api.AddEmptyLobby(FirstLobbyId);
            var creating = service.CreateAsync(Options("coop"), CancellationToken.None);
            api.CompleteCreate(FirstLobbyId);
            Assert.That((await creating).Succeeded, Is.True);
            Assert.That(service.SetLocalReady(true).Succeeded, Is.True);
            api.ClearMemberReadyValues(FirstLobbyId);
            api.RejectReadinessWrites = true;

            var rejected = service.SetLocalReady(false);
            Assert.That(rejected.ErrorCode, Is.EqualTo(MultiplayerErrorCode.PlatformUnavailable));
            Assert.That(rejected.MessageKey, Is.EqualTo("multiplayer.steam.ready_write_failed"));
            Assert.That(service.IsMemberReady(runtime.LocalUser.Id), Is.True);

            Assert.That((await service.LeaveAsync(CancellationToken.None)).Succeeded, Is.True);
            Assert.That(service.IsMemberReady(runtime.LocalUser.Id), Is.False);
            api.AddEmptyLobby(FirstLobbyId + 1);
            var next = service.CreateAsync(Options("coop"), CancellationToken.None);
            api.CompleteCreate(FirstLobbyId + 1, 1);
            Assert.That((await next).Succeeded, Is.True);
            Assert.That(service.SetLocalReady(true).Succeeded, Is.False);
            Assert.That(service.IsMemberReady(runtime.LocalUser.Id), Is.False);
        }

        [Test]
        public async Task Ready_UnreadableRemoteValueCannotCountTowardsStarting()
        {
            using var api = new FakeLobbyApi();
            var runtime = new FakeRuntime();
            await using var service = new SteamRoomService(runtime, "pob", api);
            api.AddEmptyLobby(FirstLobbyId);
            api.AddMember(FirstLobbyId, GuestId);
            var creating = service.CreateAsync(Options("coop"), CancellationToken.None);
            api.CompleteCreate(FirstLobbyId);
            Assert.That((await creating).Succeeded, Is.True);
            Assert.That(service.SetLocalReady(true).Succeeded, Is.True);
            api.SetMemberReady(FirstLobbyId, GuestId);
            Assert.That(service.IsMemberReady(Guest), Is.True);

            api.ThrowReadinessReads = true;
            Assert.That(service.IsMemberReady(runtime.LocalUser.Id), Is.True);
            Assert.That(service.IsMemberReady(Guest), Is.False);
            Assert.That(service.SetLocalReady(false).Succeeded, Is.True);
            Assert.That(service.IsMemberReady(runtime.LocalUser.Id), Is.False);
        }

        [Test]
        public async Task Ready_UnreadableMembershipCannotBeReplacedByCachedReadiness()
        {
            using var api = new FakeLobbyApi();
            var runtime = new FakeRuntime();
            await using var service = new SteamRoomService(runtime, "pob", api);
            api.AddEmptyLobby(FirstLobbyId);
            var creating = service.CreateAsync(Options("coop"), CancellationToken.None);
            api.CompleteCreate(FirstLobbyId);
            Assert.That((await creating).Succeeded, Is.True);
            Assert.That(service.SetLocalReady(true).Succeeded, Is.True);

            api.ThrowMembershipReads = true;
            Assert.That(service.IsMemberReady(runtime.LocalUser.Id), Is.False);
            Assert.That(service.SetLocalReady(false).ErrorCode, Is.EqualTo(MultiplayerErrorCode.PlatformUnavailable));
        }

        [TestCase("set_joinable_false")]
        [TestCase("state_closed")]
        [TestCase("joinable_zero")]
        public async Task LeaveRoom_RejectedCloseStageKeepsTheOriginalRoomForRetry(string stage)
        {
            using var api = new FakeLobbyApi();
            await using var service = new SteamRoomService(new FakeRuntime(), "pob", api);
            api.AddEmptyLobby(FirstLobbyId);
            var creating = service.CreateAsync(Options("coop"), CancellationToken.None);
            api.CompleteCreate(FirstLobbyId);
            var created = await creating;
            Assert.That(created.Succeeded, Is.True);

            api.RejectCloseStage = stage;
            var rejected = await service.LeaveAsync(CancellationToken.None);
            Assert.That(rejected.ErrorCode, Is.EqualTo(MultiplayerErrorCode.LeaveFailed));
            Assert.That(rejected.MessageKey, Is.EqualTo("multiplayer.steam.close_failed"));
            Assert.That(rejected.MessageArguments, Is.EqualTo(new[] { stage }));
            Assert.That(service.CurrentRoom, Is.SameAs(created.Value));
            Assert.That(api.LeftLobbies, Is.Empty);

            api.RejectCloseStage = null;
            Assert.That((await service.LeaveAsync(CancellationToken.None)).Succeeded, Is.True);
            Assert.That(api.LeftLobbies, Is.EqualTo(new[] { FirstLobbyId }));
        }

        [Test]
        public async Task Dispose_LeavesCurrentLobbyAndAnOutstandingPlatformJoin()
        {
            using var api = new FakeLobbyApi();
            await using var service = new SteamRoomService(new FakeRuntime(), "pob", api);
            api.AddEmptyLobby(FirstLobbyId);
            var creating = service.CreateAsync(Options("coop"), CancellationToken.None);
            api.CompleteCreate(FirstLobbyId);
            Assert.That((await creating).Succeeded, Is.True);
            ulong next = FirstLobbyId + 1;
            api.AddPublishedLobby(next, Options("coop"));
            var joining = service.JoinAsync(new RoomId(next.ToString(CultureInfo.InvariantCulture)), CancellationToken.None);
            await service.DisposeAsync();
            Assert.That((await joining).ErrorCode, Is.EqualTo(MultiplayerErrorCode.Cancelled));
            Assert.That(api.LeftLobbies, Is.EquivalentTo(new[] { FirstLobbyId, next }));
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task JoinRoom_OldSuccessfulCallbackPreservesASameLobbyRetryUntilItsOwnResult(bool succeeds)
        {
            using var api = new FakeLobbyApi();
            using var cancellation = new CancellationTokenSource();
            var runtime = new FakeRuntime(GuestId);
            await using var service = new SteamRoomService(runtime, "pob", api, new ManualTimer());
            api.AddPublishedLobby(FirstLobbyId, Options("coop"));
            RoomId id = LobbyId(FirstLobbyId);
            var first = service.JoinAsync(id, cancellation.Token);
            cancellation.Cancel();
            Assert.That((await first).ErrorCode, Is.EqualTo(MultiplayerErrorCode.Cancelled));

            var retry = service.JoinAsync(id, CancellationToken.None);
            api.AddMember(FirstLobbyId, GuestId);
            api.CompleteJoin(0, EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess);
            Assert.That(retry.IsCompleted, Is.False);
            Assert.That(api.LeftLobbies, Is.Empty);

            api.CompleteJoin(1, succeeds
                ? EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess
                : EChatRoomEnterResponse.k_EChatRoomEnterResponseFull);
            OperationResult<RoomSnapshot> result = await retry;
            if (succeeds)
            {
                Assert.That(result.Succeeded, Is.True, result.MessageKey);
                Assert.That(service.CurrentRoom.Id, Is.EqualTo(id));
                Assert.That(api.LeftLobbies, Is.Empty);
            }
            else
            {
                Assert.That(result.ErrorCode, Is.EqualTo(MultiplayerErrorCode.RoomFull));
                Assert.That(api.LeftLobbies, Is.EqualTo(new[] { FirstLobbyId }));
                Assert.That(service.CurrentRoom, Is.Null);
            }
        }

        [Test]
        public async Task JoinRoom_OldSuccessAfterTimeoutLeavesOnlyItsOwnLobby()
        {
            using var api = new FakeLobbyApi();
            var timer = new ManualTimer();
            await using var service = new SteamRoomService(new FakeRuntime(GuestId), "pob", api, timer);
            api.AddPublishedLobby(FirstLobbyId, Options("coop"));
            api.AddPublishedLobby(FirstLobbyId + 1, Options("coop"));
            var first = service.JoinAsync(LobbyId(FirstLobbyId), CancellationToken.None);
            timer.Expire();
            Assert.That((await first).ErrorCode, Is.EqualTo(MultiplayerErrorCode.Timeout));

            var next = service.JoinAsync(LobbyId(FirstLobbyId + 1), CancellationToken.None);
            api.CompleteJoin(0, EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess);
            Assert.That(next.IsCompleted, Is.False);
            Assert.That(api.LeftLobbies, Is.EqualTo(new[] { FirstLobbyId }));
            api.CompleteJoin(1, EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess);
            Assert.That((await next).Value.Id, Is.EqualTo(LobbyId(FirstLobbyId + 1)));
        }

        [Test]
        public async Task CreateRoom_PublishesAccessAndReadyThenUsesLiveMembershipForLockedRoomAdmission()
        {
            using var api = new FakeLobbyApi();
            var runtime = new FakeRuntime();
            await using var service = new SteamRoomService(runtime, "pob", api);
            Assert.That(RoomPasswordAccess.TryCreate("room-pass", out RoomPasswordAccess access, out _), Is.True);
            api.AddEmptyLobby(FirstLobbyId);
            api.AddMember(FirstLobbyId, GuestId);

            var pending = service.CreateAsync(Options("coop", access), CancellationToken.None);
            api.CompleteCreate(FirstLobbyId);
            OperationResult<RoomSnapshot> created = await pending;
            Assert.That(created.Succeeded, Is.True, created.MessageKey);
            Assert.That(created.Value.PasswordAccess.Matches("room-pass"), Is.True);
            Assert.That(created.Value.PasswordAccess.Matches("wrong"), Is.False);
            var lobby = new CSteamID(FirstLobbyId);
            Assert.That(api.GetLobbyData(lobby, "pob_mode"), Is.EqualTo("coop"));
            Assert.That(service.IsMemberReady(runtime.LocalUser.Id), Is.False);
            Assert.That(service.SetLocalReady(true).Succeeded, Is.True);
            Assert.That(api.GetLobbyMemberData(lobby, new CSteamID(HostId), "pob_ready_v1"), Is.EqualTo("1"));
            Assert.That(service.IsMemberReady(runtime.LocalUser.Id), Is.True);
            api.SetMemberReady(FirstLobbyId, GuestId);
            Assert.That(service.IsMemberReady(Guest), Is.True);

            RoomSnapshot locked = service.CurrentRoom.WithMemberPhase(Guest, MemberConnectionPhase.Disconnected)
                .WithSession(2, SessionPhase.Starting, false, false);
            Assert.That(service.PublishRoomState(locked).Succeeded, Is.True);
            Assert.That(api.GetLobbyData(lobby, "pob_joinable"), Is.EqualTo("0"));
            Assert.That(api.IsJoinable, Is.False);
            Assert.That(service.SetLocalReady(false).Succeeded, Is.False);
            Assert.That(service.AuthorizeRemoteUser(Guest).Succeeded, Is.True);

            api.RemoveMember(FirstLobbyId, GuestId);
            Assert.That(service.IsMemberReady(Guest), Is.False);
            OperationResult denied = service.AuthorizeRemoteUser(Guest);
            Assert.That(denied.ErrorCode, Is.EqualTo(MultiplayerErrorCode.UnauthorizedPeer));
            Assert.That(denied.MessageKey, Is.EqualTo("multiplayer.steam.remote_not_in_lobby"));
            Assert.That(service.PublishRoomState(
                service.CurrentRoom.WithSession(2, SessionPhase.InRoom, false, true)).Succeeded, Is.True);
            Assert.That(api.IsJoinable, Is.True);
            Assert.That(service.SetLocalReady(false).Succeeded, Is.True);
            Assert.That(service.IsMemberReady(runtime.LocalUser.Id), Is.False);
        }

        [Test]
        public async Task LockedRoster_RefreshKeepsMissingSeatRejectsReplacementAndReopensAfterRollback()
        {
            using var api = new FakeLobbyApi();
            await using var service = new SteamRoomService(new FakeRuntime(), "pob", api);
            const ulong replacement = GuestId + 1;
            api.AddEmptyLobby(FirstLobbyId);
            api.AddMember(FirstLobbyId, GuestId);

            var create = service.CreateAsync(Options("coop"), CancellationToken.None);
            api.CompleteCreate(FirstLobbyId);
            var open = (await create).Value;
            Assert.That(open.Members[1].User.Id, Is.EqualTo(Guest));
            Assert.That(service.PublishRoomState(open.WithSession(2, SessionPhase.Starting, false, false)).Succeeded, Is.True);

            api.RemoveMember(FirstLobbyId, GuestId);
            api.AddMember(FirstLobbyId, replacement);
            api.RaiseDataUpdate(FirstLobbyId, FirstLobbyId);
            Assert.That(service.CurrentRoom.Members, Has.Count.EqualTo(2));
            RoomMember held = service.CurrentRoom.Members[1];
            Assert.That(held.User.Id, Is.EqualTo(Guest));
            Assert.That(held.SeatIndex, Is.EqualTo(1));
            Assert.That(held.ConnectionPhase, Is.EqualTo(MemberConnectionPhase.Disconnected));
            Assert.That(service.AuthorizeRemoteUser(Guest).MessageKey, Is.EqualTo("multiplayer.steam.remote_not_in_lobby"));
            var newGuest = new PlatformUserId(replacement.ToString(CultureInfo.InvariantCulture));
            Assert.That(service.AuthorizeRemoteUser(newGuest).ErrorCode, Is.EqualTo(MultiplayerErrorCode.UnauthorizedPeer));

            api.RemoveMember(FirstLobbyId, replacement);
            api.AddMember(FirstLobbyId, GuestId);
            Assert.That(service.AuthorizeRemoteUser(Guest).Succeeded, Is.True);
            Assert.That(service.CurrentRoom.Members[1].SeatIndex, Is.EqualTo(1));
            Assert.That(service.PublishRoomState(service.CurrentRoom.WithSession(2, SessionPhase.InRoom, false, true)).Succeeded, Is.True);

            api.RemoveMember(FirstLobbyId, GuestId);
            api.AddMember(FirstLobbyId, replacement);
            api.RaiseDataUpdate(FirstLobbyId, FirstLobbyId);
            Assert.That(service.CurrentRoom.Members[1].User.Id, Is.EqualTo(newGuest));
            Assert.That(service.AuthorizeRemoteUser(newGuest).Succeeded, Is.True);
        }

        [Test]
        public async Task OpenRoster_HostKeepsSeatZeroRegardlessOfPlatformMemberOrder()
        {
            using var api = new FakeLobbyApi();
            await using var service = new SteamRoomService(new FakeRuntime(), "pob", api);
            api.AddEmptyLobby(FirstLobbyId);
            api.RemoveMember(FirstLobbyId, HostId);
            api.AddMember(FirstLobbyId, HostId - 1);
            api.AddMember(FirstLobbyId, HostId);
            var create = service.CreateAsync(Options("coop"), CancellationToken.None);
            api.CompleteCreate(FirstLobbyId);

            var room = (await create).Value;
            Assert.That(room.Members[0].IsHost, Is.True);
            Assert.That(room.Members[0].SeatIndex, Is.Zero);
            Assert.That(room.Members[1].User.Id.Value, Is.EqualTo((HostId - 1).ToString(CultureInfo.InvariantCulture)));
        }

        [Test]
        public async Task OpenRoster_PreservesExistingSeatsWhenSmallerSteamIdJoinsOrEarlierGuestLeaves()
        {
            using var api = new FakeLobbyApi();
            await using var service = new SteamRoomService(new FakeRuntime(), "pob", api);
            api.AddEmptyLobby(FirstLobbyId);
            var create = service.CreateAsync(Options("coop"), CancellationToken.None);
            api.CompleteCreate(FirstLobbyId);
            Assert.That((await create).Succeeded, Is.True);

            ulong highGuest = HostId + 500;
            ulong lowGuest = HostId + 10;
            ulong thirdGuest = HostId + 20;

            // High SteamID joins first -> Seat 1
            api.AddMember(FirstLobbyId, highGuest);
            Assert.That(service.SyncCurrentRoomMembers().Succeeded, Is.True);
            Assert.That(FindSeat(service.CurrentRoom, highGuest), Is.EqualTo(1));

            // Smaller SteamID joins next -> highGuest MUST keep Seat 1, lowGuest gets Seat 2
            api.AddMember(FirstLobbyId, lowGuest);
            Assert.That(service.SyncCurrentRoomMembers().Succeeded, Is.True);
            Assert.That(FindSeat(service.CurrentRoom, highGuest), Is.EqualTo(1));
            Assert.That(FindSeat(service.CurrentRoom, lowGuest), Is.EqualTo(2));

            // Seat 1 leaves -> lowGuest MUST keep Seat 2 (no reshuffle)
            api.RemoveMember(FirstLobbyId, highGuest);
            Assert.That(service.SyncCurrentRoomMembers().Succeeded, Is.True);
            Assert.That(FindSeat(service.CurrentRoom, lowGuest), Is.EqualTo(2));

            // Newcomer fills smallest free positive seat (Seat 1) while lowGuest keeps Seat 2
            api.AddMember(FirstLobbyId, thirdGuest);
            Assert.That(service.SyncCurrentRoomMembers().Succeeded, Is.True);
            Assert.That(FindSeat(service.CurrentRoom, thirdGuest), Is.EqualTo(1));
            Assert.That(FindSeat(service.CurrentRoom, lowGuest), Is.EqualTo(2));
        }

        [Test]
        public async Task MultiInstanceOpenRoster_HostAndLateJoinersConvergeOnIdenticalSeatsAcrossSmallerSteamIdAndDepartures()
        {
            using var api = new FakeLobbyApi { MemberLimit = 4 };
            ulong guestA = HostId + 500;
            ulong guestB = HostId + 10;
            ulong guestC = HostId + 20;

            await using var host = new SteamRoomService(new FakeRuntime(HostId), "pob", api);
            await using var clientA = new SteamRoomService(new FakeRuntime(guestA), "pob", api);
            await using var clientB = new SteamRoomService(new FakeRuntime(guestB), "pob", api);
            await using var clientC = new SteamRoomService(new FakeRuntime(guestC), "pob", api);

            api.AddEmptyLobby(FirstLobbyId);
            var create = host.CreateAsync(Options("coop"), CancellationToken.None);
            api.CompleteCreate(FirstLobbyId);
            Assert.That((await create).Succeeded, Is.True);

            // Guest A (500) joins -> Host and Guest A agree on A=1, Host publishes pob_seats.
            api.AddMember(FirstLobbyId, guestA);
            var joinA = clientA.JoinAsync(LobbyId(FirstLobbyId), CancellationToken.None);
            api.CompleteJoin(0, EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess);
            Assert.That((await joinA).Succeeded, Is.True);
            Assert.That(host.SyncCurrentRoomMembers().Succeeded, Is.True);
            Assert.That(FindSeat(host.CurrentRoom, guestA), Is.EqualTo(1));
            Assert.That(FindSeat(clientA.CurrentRoom, guestA), Is.EqualTo(1));

            // Guest B (10 < 500) joins -> Guest B starts with previous == null, reads host pob_seats,
            // and MUST assign A=1, B=2 matching Host and Guest A (zero split-brain!).
            api.AddMember(FirstLobbyId, guestB);
            var joinB = clientB.JoinAsync(LobbyId(FirstLobbyId), CancellationToken.None);
            api.CompleteJoin(1, EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess);
            Assert.That((await joinB).Succeeded, Is.True);
            Assert.That(host.SyncCurrentRoomMembers().Succeeded, Is.True);
            Assert.That(clientA.SyncCurrentRoomMembers().Succeeded, Is.True);

            Assert.That(FindSeat(host.CurrentRoom, guestA), Is.EqualTo(1));
            Assert.That(FindSeat(host.CurrentRoom, guestB), Is.EqualTo(2));
            Assert.That(FindSeat(clientA.CurrentRoom, guestA), Is.EqualTo(1));
            Assert.That(FindSeat(clientA.CurrentRoom, guestB), Is.EqualTo(2));
            Assert.That(FindSeat(clientB.CurrentRoom, guestA), Is.EqualTo(1));
            Assert.That(FindSeat(clientB.CurrentRoom, guestB), Is.EqualTo(2));

            // Guest A (Seat 1) leaves -> Host keeps B=2 and updates pob_seats.
            // Guest C (20 > 10) joins -> Host, B, and newly joining C MUST all agree on C=1, B=2!
            api.RemoveMember(FirstLobbyId, guestA);
            Assert.That(host.SyncCurrentRoomMembers().Succeeded, Is.True);
            api.AddMember(FirstLobbyId, guestC);
            var joinC = clientC.JoinAsync(LobbyId(FirstLobbyId), CancellationToken.None);
            api.CompleteJoin(2, EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess);
            Assert.That((await joinC).Succeeded, Is.True);
            Assert.That(host.SyncCurrentRoomMembers().Succeeded, Is.True);
            Assert.That(clientB.SyncCurrentRoomMembers().Succeeded, Is.True);

            Assert.That(FindSeat(host.CurrentRoom, guestC), Is.EqualTo(1));
            Assert.That(FindSeat(host.CurrentRoom, guestB), Is.EqualTo(2));
            Assert.That(FindSeat(clientB.CurrentRoom, guestC), Is.EqualTo(1));
            Assert.That(FindSeat(clientB.CurrentRoom, guestB), Is.EqualTo(2));
            Assert.That(FindSeat(clientC.CurrentRoom, guestC), Is.EqualTo(1));
            Assert.That(FindSeat(clientC.CurrentRoom, guestB), Is.EqualTo(2));
        }

        [Test]
        public async Task JoinAsync_UncachedColdInviteDefersCustomMetadataValidationUntilPostEnter()
        {
            using var api = new FakeLobbyApi();
            await using var service = new ModeValidatingSteamRoomService(new FakeRuntime(GuestId), "pob", api);
            api.AddEmptyLobby(FirstLobbyId);

            // Metadata is initially empty (uncached cold invite); JoinAsync MUST still invoke JoinLobby.
            var joining = service.JoinAsync(LobbyId(FirstLobbyId), CancellationToken.None);
            Assert.That(joining.IsCompleted, Is.False);

            // Steam populates lobby metadata on enter -> BuildSnapshot validates and succeeds.
            api.PopulatePublishedMetadata(FirstLobbyId, Options("coop"));
            api.AddMember(FirstLobbyId, GuestId);
            api.CompleteJoin(0, EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess);
            var joined = await joining;
            Assert.That(joined.Succeeded, Is.True, joined.MessageKey);
        }

        [Test]
        public async Task OnLobbyDataUpdated_SilentHostOwnershipMigrationRaisesHostLeft()
        {
            using var api = new FakeLobbyApi();
            await using var guest = new SteamRoomService(new FakeRuntime(GuestId), "pob", api);
            api.AddPublishedLobby(FirstLobbyId, Options("coop"));
            api.AddMember(FirstLobbyId, GuestId);

            var join = guest.JoinAsync(LobbyId(FirstLobbyId), CancellationToken.None);
            api.CompleteJoin(0, EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess);
            Assert.That((await join).Succeeded, Is.True);

            RoomEventType? received = null;
            guest.RoomEvent += evt => received = evt.Type;

            // Steam silently migrates lobby owner to Guest without emitting LobbyChatUpdate_t.
            api.LobbyOwnerOverride = GuestId;
            api.RaiseDataUpdate(FirstLobbyId, FirstLobbyId);
            Assert.That(received, Is.EqualTo(RoomEventType.HostLeft));
        }

        private sealed class ModeValidatingSteamRoomService : SteamRoomService
        {
            public ModeValidatingSteamRoomService(ISteamRuntime runtime, string prefix, ISteamLobbyApi api)
                : base(runtime, prefix, api) { }

            protected override OperationResult ValidateLobbyMetadata(Func<string, string> readValue)
            {
                string mode = readValue("pob_mode");
                return string.Equals(mode, "coop", StringComparison.Ordinal)
                    ? OperationResult.Success()
                    : OperationResult.Failure(MultiplayerErrorCode.JoinFailed, "multiplayer.steam.metadata_mode_invalid");
            }
        }

        [Test]
        public async Task RequestLobbyMetadata_NotifiesOnExternalLobbyDataUpdate()
        {
            using var api = new FakeLobbyApi();
            await using var service = new SteamRoomService(new FakeRuntime(), "pob", api);
            RoomId observed = default;
            service.LobbyMetadataUpdated += id => observed = id;

            ulong invitedLobby = FirstLobbyId + 77;
            Assert.That(service.RequestLobbyMetadata(LobbyId(invitedLobby)), Is.True);
            api.RaiseDataUpdate(invitedLobby, invitedLobby);
            Assert.That(observed, Is.EqualTo(LobbyId(invitedLobby)));
        }

        private static int FindSeat(RoomSnapshot room, ulong steamId)
        {
            string expected = steamId.ToString(CultureInfo.InvariantCulture);
            foreach (RoomMember member in room.Members)
            {
                if (member.User.Id.Value == expected)
                    return member.SeatIndex;
            }

            return -1;
        }

        [Test]
        public async Task RefreshAsync_MemberDataEventUpdatesReadyWithoutCompletingLobbyRefresh()
        {
            using var api = new FakeLobbyApi();
            var runtime = new FakeRuntime();
            await using var service = new SteamRoomService(runtime, "pob", api);
            api.AddEmptyLobby(FirstLobbyId);
            api.AddMember(FirstLobbyId, GuestId);
            var create = service.CreateAsync(Options("coop"), CancellationToken.None);
            api.CompleteCreate(FirstLobbyId);
            Assert.That((await create).Succeeded, Is.True);

            var refresh = service.RefreshAsync(CancellationToken.None);
            api.SetMemberReady(FirstLobbyId, GuestId);
            Assert.That(service.IsMemberReady(Guest), Is.True);
            Assert.That(refresh.IsCompleted, Is.False);
            api.RaiseDataUpdate(FirstLobbyId, FirstLobbyId);
            Assert.That((await refresh).Succeeded, Is.True);
        }

        [Test]
        public async Task RefreshAsync_CancelledCallerKeepsItsOriginalNativeCallbackUntilDrain()
        {
            using var api = new FakeLobbyApi();
            using var cancel = new CancellationTokenSource();
            var timer = new ManualTimer();
            await using var service = new SteamRoomService(new FakeRuntime(), "pob", api, timer);
            api.AddEmptyLobby(FirstLobbyId);
            var create = service.CreateAsync(Options("coop"), CancellationToken.None);
            api.CompleteCreate(FirstLobbyId);
            Assert.That((await create).Succeeded, Is.True);

            var first = service.RefreshAsync(cancel.Token);
            cancel.Cancel();
            Assert.That((await first).ErrorCode, Is.EqualTo(MultiplayerErrorCode.Cancelled));
            Assert.That(api.RefreshCalls, Is.EqualTo(1));
            api.RaiseDataUpdate(FirstLobbyId + 1, FirstLobbyId + 1);
            Assert.That((await service.RefreshAsync(CancellationToken.None)).ErrorCode, Is.EqualTo(MultiplayerErrorCode.Busy));
            Assert.That(api.RefreshCalls, Is.EqualTo(1));

            api.RaiseDataUpdate(FirstLobbyId, FirstLobbyId);
            var retry = service.RefreshAsync(CancellationToken.None);
            Assert.That(api.RefreshCalls, Is.EqualTo(2));
            api.RaiseDataUpdate(FirstLobbyId, FirstLobbyId);
            Assert.That((await retry).Succeeded, Is.True);
        }

        [Test]
        public async Task RefreshAsync_DeadlineReleasesTheOriginalRequestWhenSteamDoesNotNotify()
        {
            using var api = new FakeLobbyApi();
            var timer = new ManualTimer();
            await using var service = new SteamRoomService(new FakeRuntime(), "pob", api, timer);
            api.AddEmptyLobby(FirstLobbyId);
            var create = service.CreateAsync(Options("coop"), CancellationToken.None);
            api.CompleteCreate(FirstLobbyId);
            Assert.That((await create).Succeeded, Is.True);

            var first = service.RefreshAsync(CancellationToken.None);
            timer.Expire();
            Assert.That((await first).ErrorCode, Is.EqualTo(MultiplayerErrorCode.Timeout));

            var retry = service.RefreshAsync(CancellationToken.None);
            Assert.That(api.RefreshCalls, Is.EqualTo(2));
            api.RaiseDataUpdate(FirstLobbyId, FirstLobbyId);
            Assert.That((await retry).Succeeded, Is.True);
        }

        private static RoomCreateOptions Options(string mode, RoomPasswordAccess passwordAccess = default)
        {
            var policy = new RoomCreatePolicy(new Dictionary<string, string> { ["pob_mode"] = mode }, passwordAccess);
            return new RoomCreateOptions(RoomVisibility.Public, 2, false, "1", Compatibility, policy);
        }

        private static RoomId LobbyId(ulong value) => new RoomId(value.ToString(CultureInfo.InvariantCulture));

        private sealed class FakeRuntime : ISteamRuntime
        {
            public FakeRuntime(ulong user = HostId)
            {
                LocalUser = new PlatformUser(
                    new PlatformUserId(user.ToString(CultureInfo.InvariantCulture)), user == HostId ? "Host" : "Guest");
            }

            public bool IsAvailable => true;
            public string UnavailableReasonKey => string.Empty;
            public PlatformUser LocalUser { get; }
            public OperationResult EnsureInitialized() => OperationResult.Success();
        }

        private sealed class ManualTimer : IOperationTimer
        {
            private TaskCompletionSource<bool> _pending;

            public async Task WaitAsync(TimeSpan duration, CancellationToken cancellationToken)
            {
                var wait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _pending = wait;
                using (cancellationToken.Register(() => wait.TrySetCanceled(cancellationToken)))
                {
                    await wait.Task;
                }
            }

            public void Expire() => _pending.SetResult(true);
        }

        private sealed class FakeLobbyApi : ISteamLobbyApi
        {
            private sealed class Lobby
            {
                public readonly List<ulong> Members = new List<ulong> { HostId };
                public readonly Dictionary<string, string> Data = new Dictionary<string, string>();
                public readonly Dictionary<(ulong, string), string> MemberData = new Dictionary<(ulong, string), string>();
            }

            private sealed class Search : IDisposable
            {
                private Action _release;

                public Search(Action release) => _release = release;

                public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
            }

            private readonly Dictionary<ulong, Lobby> _lobbies = new Dictionary<ulong, Lobby>();
            private readonly List<ulong> _searchOrder = new List<ulong>();
            private readonly List<Action<LobbyMatchList_t, bool>> _searches = new List<Action<LobbyMatchList_t, bool>>();
            private readonly List<Action<LobbyCreated_t, bool>> _creates = new List<Action<LobbyCreated_t, bool>>();
            private readonly List<(CSteamID Lobby, Action<LobbyEnter_t, bool> Completion)> _joins =
                new List<(CSteamID, Action<LobbyEnter_t, bool>)>();

            public IReadOnlyDictionary<string, string> SearchFilters { get; private set; }
            public int CreateCalls { get; private set; }
            public int RefreshCalls { get; private set; }
            public int ReleasedSearchCalls { get; private set; }
            public bool IsJoinable { get; private set; }
            public bool RejectEnableJoinability { get; set; }
            public bool RejectReadinessWrites { get; set; }
            public bool ThrowReadinessReads { get; set; }
            public bool ThrowMembershipReads { get; set; }
            public void ClearMemberReadyValues(ulong lobby) => _lobbies[lobby].MemberData.Clear();
            public string RejectCloseStage { get; set; }
            public int MemberLimit { get; set; } = 2;
            public ulong? LobbyOwnerOverride { get; set; }
            public List<ulong> LeftLobbies { get; } = new List<ulong>();

            public event Action<LobbyChatUpdate_t> LobbyChatUpdated { add { } remove { } }
            public event Action<LobbyDataUpdate_t> LobbyDataUpdated;

            public void AddEmptyLobby(ulong id)
            {
                _lobbies.Add(id, new Lobby());
                _searchOrder.Add(id);
            }

            public void AddPublishedLobby(ulong id, RoomCreateOptions options)
            {
                AddEmptyLobby(id);
                PopulatePublishedMetadata(id, options);
            }

            public void PopulatePublishedMetadata(ulong id, RoomCreateOptions options)
            {
                IReadOnlyDictionary<string, string> metadata = SteamRoomMetadata.Create(
                    "pob", options, new SessionId("session"), 1,
                    new PlatformUserId(HostId.ToString(CultureInfo.InvariantCulture)));
                foreach (KeyValuePair<string, string> pair in metadata)
                {
                    _lobbies[id].Data[pair.Key] = pair.Value;
                }
            }

            public void AddMember(ulong lobby, ulong user) => _lobbies[lobby].Members.Add(user);
            public void RemoveMember(ulong lobby, ulong user) => _lobbies[lobby].Members.Remove(user);
            public void SetMemberReady(ulong lobby, ulong user)
            {
                _lobbies[lobby].MemberData[(user, "pob_ready_v1")] = "1";
                RaiseDataUpdate(lobby, user);
            }

            public void RaiseDataUpdate(ulong lobby, ulong member)
            {
                LobbyDataUpdated?.Invoke(new LobbyDataUpdate_t
                {
                    m_ulSteamIDLobby = lobby,
                    m_ulSteamIDMember = member,
                    m_bSuccess = 1
                });
            }

            public void CreateLobby(ELobbyType lobbyType, int maxMembers, Action<LobbyCreated_t, bool> completion)
            {
                CreateCalls++;
                _creates.Add(completion);
            }

            public void CompleteCreate(ulong lobby, int index = 0) => _creates[index](new LobbyCreated_t
            {
                m_eResult = EResult.k_EResultOK,
                m_ulSteamIDLobby = lobby
            }, false);

            public void JoinLobby(CSteamID lobby, Action<LobbyEnter_t, bool> completion) =>
                _joins.Add((lobby, completion));

            public void CompleteJoin(int index, EChatRoomEnterResponse response)
            {
                var pending = _joins[index];
                pending.Completion(new LobbyEnter_t
                {
                    m_ulSteamIDLobby = pending.Lobby.m_SteamID,
                    m_EChatRoomEnterResponse = (uint)response
                }, false);
            }

            public IDisposable RequestPublicLobbyList(
                IReadOnlyDictionary<string, string> filters, int maxResults, Action<LobbyMatchList_t, bool> completion)
            {
                SearchFilters = filters;
                _searches.Add(completion);
                return new Search(() => ReleasedSearchCalls++);
            }

            public void CompleteSearch(int index, bool ioFailure = false) =>
                _searches[index](new LobbyMatchList_t { m_nLobbiesMatching = (uint)_searchOrder.Count }, ioFailure);

            public bool RequestLobbyData(CSteamID lobby)
            {
                RefreshCalls++;
                return true;
            }
            public bool SetLobbyData(CSteamID lobby, string key, string value)
            {
                if ((RejectCloseStage == "state_closed" && key == "pob_state" && value == "closed") ||
                    (RejectCloseStage == "joinable_zero" && key == "pob_joinable" && value == "0"))
                    return false;
                _lobbies[lobby.m_SteamID].Data[key] = value;
                return true;
            }

            public bool SetLobbyJoinable(CSteamID lobby, bool joinable)
            {
                if (!joinable && RejectCloseStage == "set_joinable_false") return false;
                if (joinable && RejectEnableJoinability)
                {
                    return false;
                }

                IsJoinable = joinable;
                return true;
            }

            public void LeaveLobby(CSteamID lobby) => LeftLobbies.Add(lobby.m_SteamID);
            public CSteamID GetLobbyOwner(CSteamID lobby) => new CSteamID(LobbyOwnerOverride ?? HostId);
            public CSteamID GetLobbyByIndex(int index) => new CSteamID(_searchOrder[index]);
            public int GetNumLobbyMembers(CSteamID lobby) =>
                ThrowMembershipReads ? throw new InvalidOperationException("Steam member list unavailable.") : _lobbies[lobby.m_SteamID].Members.Count;
            public int GetLobbyMemberLimit(CSteamID lobby) => MemberLimit;
            public CSteamID GetLobbyMemberByIndex(CSteamID lobby, int index) =>
                new CSteamID(_lobbies[lobby.m_SteamID].Members[index]);
            public string GetLobbyData(CSteamID lobby, string key) =>
                _lobbies[lobby.m_SteamID].Data.TryGetValue(key, out string value) ? value : string.Empty;
            public string GetLobbyMemberData(CSteamID lobby, CSteamID member, string key)
            {
                if (ThrowReadinessReads) throw new InvalidOperationException("Steam member data unavailable.");
                return _lobbies[lobby.m_SteamID].MemberData.TryGetValue((member.m_SteamID, key), out string value)
                    ? value : string.Empty;
            }
            public void SetLobbyMemberData(CSteamID lobby, string key, string value)
            {
                if (RejectReadinessWrites) throw new InvalidOperationException("Steam member data write failed.");
                _lobbies[lobby.m_SteamID].MemberData[(HostId, key)] = value;
                RaiseDataUpdate(lobby.m_SteamID, HostId);
            }

            public string GetPersonaName(CSteamID user) => "Player";
            public void ActivateInviteOverlay(CSteamID lobby) { }
            public void Dispose() { }
        }
    }
}
#endif
