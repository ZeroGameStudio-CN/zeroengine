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

        [Test]
        public async Task FindRoomByCode_UsesServerSideCodeFilterFor51stPrivateFullBuildIgnoreAndAmbiguous()
        {
            using var api = new FakeLobbyApi { ServerSideFiltering = true };
            await using var service = new SteamRoomService(
                new FakeRuntime(GuestId),
                "pob",
                api,
                null,
                null,
                null,
                BuildMatchPolicy.Exact);

            // Seed 52 public lobbies so the target lobby is beyond Steam's 50-result public cap.
            for (int i = 0; i < 52; i++)
            {
                api.AddPublishedLobby(FirstLobbyId + (ulong)i, Options("coop"));
            }

            // Lobby #53 (51st+): private room with room code "PRV234".
            ulong privateLobby = FirstLobbyId + 100;
            api.AddPublishedLobby(privateLobby, new RoomCreateOptions(
                RoomVisibility.Private, 2, false, "1", Compatibility,
                new RoomCreatePolicy(new Dictionary<string, string> { ["pob_mode"] = "coop" })),
                roomCode: "PRV234");

            // Full lobby with code "FULL23".
            ulong fullLobby = FirstLobbyId + 101;
            api.AddPublishedLobby(fullLobby, Options("coop"), roomCode: "FULL23");
            api.AddMember(fullLobby, GuestId);

            // Different-build lobby with code "BLDG23".
            ulong diffBuildLobby = FirstLobbyId + 102;
            var diffCompat = new CompatibilityDescriptor("product", "game", "content", "build-2", "room");
            api.AddPublishedLobby(diffBuildLobby, new RoomCreateOptions(
                RoomVisibility.Private, 2, false, "1", diffCompat,
                new RoomCreatePolicy(new Dictionary<string, string> { ["pob_mode"] = "coop" })),
                roomCode: "BLDG23");

            // Two lobbies sharing code "DUPE23" -> Ambiguous.
            api.AddPublishedLobby(FirstLobbyId + 103, Options("coop"), roomCode: "DUPE23");
            api.AddPublishedLobby(FirstLobbyId + 104, Options("coop"), roomCode: "DUPE23");

            // Non-full started/locked lobby (joinable=0, 1/2) -> RoomClosed (NOT RoomFull).
            ulong startedLobby = FirstLobbyId + 105;
            api.AddPublishedLobby(startedLobby, Options("coop"), roomCode: "STRT23");
            api.SetLobbyData(new CSteamID(startedLobby), "pob_joinable", "0");

            // 1) Private 51st+ room found via server-side pob_code_v1 filter without SlotsAvailable(1).
            var privTask = service.FindRoomByCodeAsync("prv-234", Compatibility, "1", CancellationToken.None);
            Assert.That(api.SearchFilters.Count, Is.EqualTo(1));
            Assert.That(api.SearchFilters["pob_code_v1"], Is.EqualTo("PRV234"));
            Assert.That(api.LastSearchRequireAvailableSlot, Is.False);
            api.CompleteSearch(0);
            OperationResult<RoomCodeLookupResult> privResult = await privTask;
            Assert.That(privResult.Succeeded, Is.True);
            Assert.That(privResult.Value.Status, Is.EqualTo(RoomCodeLookupStatus.Found));
            Assert.That(privResult.Value.Listing.Value.RoomId, Is.EqualTo(LobbyId(privateLobby)));
            Assert.That(privResult.Value.Listing.Value.RoomCode, Is.EqualTo("PRV234"));

            // 2) Full room returns RoomFull instead of NotFound.
            var fullTask = service.FindRoomByCodeAsync("FULL23", Compatibility, "1", CancellationToken.None);
            api.CompleteSearch(1);
            Assert.That((await fullTask).Value.Status, Is.EqualTo(RoomCodeLookupStatus.RoomFull));

            // 2b) Non-full locked/started room (!IsJoinable) returns RoomClosed (NOT RoomFull).
            var startedTask = service.FindRoomByCodeAsync("STRT23", Compatibility, "1", CancellationToken.None);
            api.CompleteSearch(2);
            Assert.That((await startedTask).Value.Status, Is.EqualTo(RoomCodeLookupStatus.RoomClosed));

            // 3) Exact build policy rejects different build as Incompatible.
            var incompatTask = service.FindRoomByCodeAsync("BLDG23", Compatibility, "1", CancellationToken.None);
            api.CompleteSearch(3);
            Assert.That((await incompatTask).Value.Status, Is.EqualTo(RoomCodeLookupStatus.Incompatible));

            // 4) Ambiguous code surfaces Ambiguous with both matches.
            var ambTask = service.FindRoomByCodeAsync("DUPE23", Compatibility, "1", CancellationToken.None);
            api.CompleteSearch(4);
            RoomCodeLookupResult amb = (await ambTask).Value;
            Assert.That(amb.Status, Is.EqualTo(RoomCodeLookupStatus.Ambiguous));
            Assert.That(amb.Matches, Has.Count.EqualTo(2));

            // 5) BuildMatchPolicy.Ignore finds the different-build lobby by code.
            await using var ignoreBuildService = new SteamRoomService(
                new FakeRuntime(GuestId),
                "pob",
                api,
                null,
                null,
                null,
                BuildMatchPolicy.Ignore);
            var ignoreTask = ignoreBuildService.FindRoomByCodeAsync("BLDG23", Compatibility, "1", CancellationToken.None);
            api.CompleteSearch(5);
            RoomCodeLookupResult ignoreResult = (await ignoreTask).Value;
            Assert.That(ignoreResult.Status, Is.EqualTo(RoomCodeLookupStatus.Found));
            Assert.That(ignoreResult.Listing.Value.RoomId, Is.EqualTo(LobbyId(diffBuildLobby)));
        }

        [Test]
        public async Task LobbyDataUpdated_FiltersMemberUpdatesWhileAllowingLobbyAndNilMemberUpdates()
        {
            using var api = new FakeLobbyApi();
            await using var service = new SteamRoomService(new FakeRuntime(), "pob", api);
            var notified = new List<RoomId>();
            service.LobbyMetadataUpdated += notified.Add;

            // Member update (memberId != Nil && memberId != lobbyId) must be filtered out.
            api.RaiseDataUpdate(FirstLobbyId, GuestId);
            Assert.That(notified, Is.Empty);

            // Lobby update (memberId == lobbyId) and Nil memberId (0) notify metadata observers.
            api.RaiseDataUpdate(FirstLobbyId, FirstLobbyId);
            api.RaiseDataUpdate(FirstLobbyId + 1, 0UL);
            Assert.That(notified, Is.EqualTo(new[] { LobbyId(FirstLobbyId), LobbyId(FirstLobbyId + 1) }));
        }

        [Test]
        public async Task PublishRoomState_AllowsPostStartKickAndDisbandWhileRejectingNewcomerSwap()
        {
            using var api = new FakeLobbyApi { MemberLimit = 4 };
            await using var service = new SteamRoomService(
                new FakeRuntime(HostId),
                "pob",
                api,
                null,
                null,
                null,
                BuildMatchPolicy.Exact,
                publishRoomCodeOnCreate: true,
                roomCodeGenerator: () => "KCK888");

            ulong guest2 = GuestId + 1;
            api.AddEmptyLobby(FirstLobbyId);
            api.AddMember(FirstLobbyId, GuestId);
            api.AddMember(FirstLobbyId, guest2);

            var create = service.CreateAsync(Options("coop"), CancellationToken.None);
            api.CompleteCreate(FirstLobbyId);
            RoomSnapshot created = (await create).Value;
            Assert.That(created.RoomCode, Is.EqualTo("KCK888"));
            Assert.That(api.GetLobbyData(new CSteamID(FirstLobbyId), "pob_code_v1"), Is.EqualTo("KCK888"));

            // Transition to locked InGame state.
            RoomSnapshot inGame = created.WithSession(2, SessionPhase.InGame, true, false);
            Assert.That(service.PublishRoomState(inGame).Succeeded, Is.True);

            // Post-start authoritative kick removes GuestId -> MUST succeed (NOT fail with SeatClaimed).
            var afterKickMembers = new List<RoomMember>();
            for (int i = 0; i < service.CurrentRoom.Members.Count; i++)
            {
                if (service.CurrentRoom.Members[i].User.Id != Guest)
                {
                    afterKickMembers.Add(service.CurrentRoom.Members[i]);
                }
            }

            OperationResult kickPublish = service.PublishRoomState(service.CurrentRoom.WithMembers(afterKickMembers));
            Assert.That(kickPublish.Succeeded, Is.True, kickPublish.MessageKey);
            Assert.That(service.CurrentRoom.Members, Has.Count.EqualTo(2));

            // Swapping a newcomer into a locked room STILL fails with SeatClaimed.
            var intruderMembers = new List<RoomMember>(service.CurrentRoom.Members)
            {
                new RoomMember(new PlatformUser(new PlatformUserId((GuestId + 99).ToString(CultureInfo.InvariantCulture)), "Intruder"), MemberConnectionPhase.Connected, false, 1)
            };
            OperationResult intruderPublish = service.PublishRoomState(service.CurrentRoom.WithMembers(intruderMembers));
            Assert.That(intruderPublish.Succeeded, Is.False);
            Assert.That(intruderPublish.ErrorCode, Is.EqualTo(MultiplayerErrorCode.SeatClaimed));

            // Disband writes state="closed", joinable="0", close_reason_v1="disbanded", clears code_v1, bumps generation.
            OperationResult disband = await service.DisbandRoomAsync("multiplayer.moderation.disbanded", CancellationToken.None);
            Assert.That(disband.Succeeded, Is.True, disband.MessageKey);
            var lobby = new CSteamID(FirstLobbyId);
            Assert.That(api.GetLobbyData(lobby, "pob_state"), Is.EqualTo("closed"));
            Assert.That(api.GetLobbyData(lobby, "pob_joinable"), Is.EqualTo("0"));
            Assert.That(api.GetLobbyData(lobby, "pob_close_reason_v1"), Is.EqualTo("disbanded"));
            Assert.That(api.GetLobbyData(lobby, "pob_code_v1"), Is.Empty);
            Assert.That(api.GetLobbyData(lobby, "pob_generation"), Is.EqualTo("3"));
            Assert.That(service.CurrentRoom.IsClosed, Is.True);
            Assert.That(service.CurrentRoom.ClosedReason, Is.EqualTo(RoomClosedReason.HostDisbanded));
        }

        [Test]
        public async Task ProjectSeats_PreservesBotsWithoutFlippingToDisconnectedInOpenAndLockedRooms()
        {
            using var api = new FakeLobbyApi { MemberLimit = 4 };
            await using var service = new SteamRoomService(new FakeRuntime(HostId), "pob", api);
            api.AddEmptyLobby(FirstLobbyId);
            api.AddMember(FirstLobbyId, GuestId);

            var create = service.CreateAsync(Options("coop"), CancellationToken.None);
            api.CompleteCreate(FirstLobbyId);
            RoomSnapshot created = (await create).Value;

            // Publish a Bot seat alongside Host and Guest.
            var bot = new RoomMember(
                new PlatformUser(new PlatformUserId("bot:2:ranger:1"), "Ranger Bot"),
                MemberConnectionPhase.Ready,
                false,
                2,
                RoomSeatKind.Bot,
                "ranger");
            var withBot = new List<RoomMember>(created.Members) { bot };
            Assert.That(service.PublishRoomState(created.WithMembers(withBot)).Succeeded, Is.True);

            // Open-room sync preserves Bot seat kind, profile, and Ready phase.
            OperationResult<RoomSnapshot> openSync = service.SyncCurrentRoomMembers();
            Assert.That(openSync.Succeeded, Is.True);
            RoomMember openBot = FindMemberBySeat(openSync.Value, 2);
            Assert.That(openBot.IsBot, Is.True);
            Assert.That(openBot.BotProfileId, Is.EqualTo("ranger"));
            Assert.That(openBot.ConnectionPhase, Is.EqualTo(MemberConnectionPhase.Ready));

            // Locked-room refresh MUST NOT flip Bot to Disconnected even though bots are not Steam lobby members.
            Assert.That(service.PublishRoomState(service.CurrentRoom.WithSession(2, SessionPhase.Starting, false, false)).Succeeded, Is.True);
            api.RaiseDataUpdate(FirstLobbyId, FirstLobbyId);
            RoomMember lockedBot = FindMemberBySeat(service.CurrentRoom, 2);
            Assert.That(lockedBot.IsBot, Is.True);
            Assert.That(lockedBot.BotProfileId, Is.EqualTo("ranger"));
            Assert.That(lockedBot.ConnectionPhase, Is.EqualTo(MemberConnectionPhase.Ready));
        }

        [Test]
        public async Task SteamPing_MedianFactorOneSelfHostZeroAndRelayReadyRepublish()
        {
            using var api = new FakeLobbyApi();
            using var pingApi = new FakePingApi
            {
                RelayReady = false,
                LocalPingLocation = "pop=sjc:14",
                SamplesToReturn = new Queue<int>(new[] { 80, 30, 50 })
            };
            var hostRuntime = new FakeRuntime(HostId);
            await using var hostService = new SteamRoomService(hostRuntime, "pob", api, null, null, pingApi);

            // Create while relay is Attempting -> ploc_v1 is initially absent, create still succeeds.
            api.AddEmptyLobby(FirstLobbyId);
            var create = hostService.CreateAsync(Options("coop"), CancellationToken.None);
            api.CompleteCreate(FirstLobbyId);
            Assert.That((await create).Succeeded, Is.True);
            Assert.That(api.GetLobbyData(new CSteamID(FirstLobbyId), "pob_ploc_v1"), Is.Empty);

            // Relay transitions Attempting -> Current -> host automatically re-publishes ploc_v1!
            pingApi.SetRelayReady(true);
            Assert.That(api.GetLobbyData(new CSteamID(FirstLobbyId), "pob_ploc_v1"), Is.EqualTo("pop=sjc:14"));

            // Self-hosted room short-circuits to 0ms / Local.
            using var hostEstimator = new SteamPingLocationEstimator(hostRuntime, pingApi);
            Assert.That(hostEstimator.CorrectionFactor, Is.EqualTo(1.0f));
            var selfListing = new RoomListing(LobbyId(FirstLobbyId), hostRuntime.LocalUser, 1, 2, false);
            RoomLatencyEstimate selfLatency = hostEstimator.EstimateImmediate(selfListing, "pop=sjc:14");
            Assert.That(selfLatency.RttMs, Is.EqualTo(0));
            Assert.That(selfLatency.QualityBand, Is.EqualTo(LatencyQualityBand.Local));
            Assert.That(selfLatency.RouteKind, Is.EqualTo(LatencyRouteKind.Loopback));

            // Remote guest estimates median of [80, 30, 50] = 50ms with factor 1.0f (NOT 25ms).
            await using var guestService = new SteamRoomService(new FakeRuntime(GuestId), "pob", api, null, null, pingApi);
            var search = guestService.FindPublicRoomsAsync(Compatibility, "1", null, CancellationToken.None);
            api.CompleteSearch(0);
            OperationResult<IReadOnlyList<RoomListing>> rooms = await search;
            Assert.That(rooms.Succeeded, Is.True);
            Assert.That(rooms.Value, Has.Count.EqualTo(1));
            Assert.That(rooms.Value[0].Latency.HasValidRtt, Is.True);
            Assert.That(rooms.Value[0].Latency.RttMs, Is.EqualTo(50));
            Assert.That(rooms.Value[0].Latency.QualityBand, Is.EqualTo(LatencyQualityBand.Good));
        }

        [Test]
        public async Task SteamPing_OversizedPingLocationDoesNotFailCreateAndDegradesListingToUnknown()
        {
            using var api = new FakeLobbyApi();
            using var pingApi = new FakePingApi
            {
                RelayReady = true,
                LocalPingLocation = new string('z', 256),
                SamplesToReturn = new Queue<int>(new[] { 40 })
            };
            await using var hostService = new SteamRoomService(new FakeRuntime(HostId), "pob", api, null, null, pingApi);
            api.AddEmptyLobby(FirstLobbyId);

            var create = hostService.CreateAsync(Options("coop"), CancellationToken.None);
            api.CompleteCreate(FirstLobbyId);
            Assert.That((await create).Succeeded, Is.True);
            Assert.That(api.GetLobbyData(new CSteamID(FirstLobbyId), "pob_ploc_v1"), Is.Empty);

            await using var guestService = new SteamRoomService(new FakeRuntime(GuestId), "pob", api, null, null, pingApi);
            var search = guestService.FindPublicRoomsAsync(Compatibility, "1", null, CancellationToken.None);
            api.CompleteSearch(0);
            OperationResult<IReadOnlyList<RoomListing>> rooms = await search;
            Assert.That(rooms.Succeeded, Is.True);
            Assert.That(rooms.Value, Has.Count.EqualTo(1));
            Assert.That(rooms.Value[0].Latency.HasValidRtt, Is.False);
            Assert.That(rooms.Value[0].Latency.QualityBand, Is.EqualTo(LatencyQualityBand.Unknown));
        }

        [Test]
        public async Task Disband_ClientDetectsRoomDisbandedEvenAfterHostLeavesLobby()
        {
            using var api = new FakeLobbyApi();
            await using var guest = new SteamRoomService(new FakeRuntime(GuestId), "pob", api);
            api.AddPublishedLobby(FirstLobbyId, Options("coop"), roomCode: "DSB234");
            api.AddMember(FirstLobbyId, GuestId);

            var join = guest.JoinAsync(LobbyId(FirstLobbyId), CancellationToken.None);
            api.CompleteJoin(0, EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess);
            Assert.That((await join).Succeeded, Is.True);

            PlatformRoomEvent? observed = null;
            guest.RoomEvent += evt => observed = evt;

            // Simulate host disbanding (writing closed + disbanded + bumped generation + cleared code) and leaving.
            var lobby = new CSteamID(FirstLobbyId);
            api.SetLobbyData(lobby, "pob_state", "closed");
            api.SetLobbyData(lobby, "pob_joinable", "0");
            api.SetLobbyData(lobby, "pob_close_reason_v1", SteamRoomMetadata.CloseReasonDisbandedValue);
            api.SetLobbyData(lobby, "pob_code_v1", string.Empty);
            api.SetLobbyData(lobby, "pob_generation", "2");
            api.LobbyOwnerOverride = GuestId;

            var refresh = guest.RefreshAsync(CancellationToken.None);
            api.RaiseDataUpdate(FirstLobbyId, FirstLobbyId);
            OperationResult<RoomSnapshot> result = await refresh;
            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.ErrorCode, Is.EqualTo(MultiplayerErrorCode.RoomDisbanded));
            Assert.That(observed.HasValue, Is.True);
            Assert.That(observed.Value.Type, Is.EqualTo(RoomEventType.Closed));
            Assert.That(observed.Value.Snapshot.ClosedReason, Is.EqualTo(RoomClosedReason.HostDisbanded));
        }

        [Test]
        public async Task SteamAvatarProvider_BoundedTimeoutFallsBackOrReturnsTimeoutWithoutPolling()
        {
            var runtime = new FakeRuntime(HostId);
            using var avatarApi = new FakeAvatarApi();
            var timer = new ManualTimer();
            using var provider = new SteamAvatarProvider(runtime, avatarApi, timer, TimeSpan.FromSeconds(3));

            ulong timeoutUser = GuestId + 77;
            avatarApi.SetPending(timeoutUser, AvatarSize.Large);
            var task = provider.GetAvatarAsync(
                new PlatformUserId(timeoutUser.ToString(CultureInfo.InvariantCulture)),
                AvatarSize.Large,
                CancellationToken.None);
            Assert.That(task.IsCompleted, Is.False);

            timer.Expire();
            OperationResult<AvatarImageData> timedOut = await task;
            Assert.That(timedOut.Succeeded, Is.False);
            Assert.That(timedOut.ErrorCode, Is.EqualTo(MultiplayerErrorCode.Timeout));
            Assert.That(provider.ActivePendingCount, Is.Zero);
        }

        [Test]
        public async Task SteamAvatarProvider_SupportsFallbackChainEventDedupAndIsolatedCancellation()
        {
            var runtime = new FakeRuntime(HostId);
            using var avatarApi = new FakeAvatarApi();
            var timer = new ManualTimer();
            using var provider = new SteamAvatarProvider(runtime, avatarApi, timer, TimeSpan.FromSeconds(5));

            // 1) Large missing (0), Medium ready -> immediate fallback with TopDownRowOrder == true.
            byte[] mediumPixels = new byte[4 * 4 * 4];
            mediumPixels[0] = 200;
            avatarApi.SetImmediateAvatar(GuestId, AvatarSize.Medium, 4, 4, mediumPixels);
            OperationResult<AvatarImageData> fallback = await provider.GetAvatarAsync(Guest, AvatarSize.Large, CancellationToken.None);
            Assert.That(fallback.Succeeded, Is.True);
            Assert.That(fallback.Value.Width, Is.EqualTo(4));
            Assert.That(fallback.Value.TopDownRowOrder, Is.True);

            // 2) Pending Large load dedup: Caller A cancels, Caller B stays alive and receives AvatarImageLoaded_t.
            ulong pendingUser = GuestId + 55;
            avatarApi.SetPending(pendingUser, AvatarSize.Large);
            using var cancelA = new CancellationTokenSource();
            var taskA = provider.GetAvatarAsync(new PlatformUserId(pendingUser.ToString(CultureInfo.InvariantCulture)), AvatarSize.Large, cancelA.Token);
            var taskB = provider.GetAvatarAsync(new PlatformUserId(pendingUser.ToString(CultureInfo.InvariantCulture)), AvatarSize.Large, CancellationToken.None);
            Assert.That(provider.ActivePendingCount, Is.EqualTo(1));

            cancelA.Cancel();
            Assert.That((await taskA).ErrorCode, Is.EqualTo(MultiplayerErrorCode.Cancelled));
            Assert.That(provider.ActivePendingCount, Is.EqualTo(1));
            Assert.That(taskB.IsCompleted, Is.False);

            byte[] largePixels = new byte[8 * 8 * 4];
            largePixels[3] = 255;
            avatarApi.CompletePendingAvatar(pendingUser, 77, 8, 8, largePixels);
            OperationResult<AvatarImageData> resultB = await taskB;
            Assert.That(resultB.Succeeded, Is.True);
            Assert.That(resultB.Value.Width, Is.EqualTo(8));
            Assert.That(resultB.Value.TopDownRowOrder, Is.True);
            Assert.That(provider.ActivePendingCount, Is.Zero);
        }

        [Test]
        public async Task SteamTextModerationFilter_FiltersMatchesAndFailsClosedWhenUnavailable()
        {
            var runtime = new FakeRuntime(HostId);
            var filterApi = new FakeTextFilterApi { Initialized = true };
            var strictFilter = new SteamTextModerationFilter(runtime, filterApi, failClosedWhenUnavailable: true);
            var sender = new UserIdentityKey("steam", runtime.LocalUser.Id);

            TextModerationResult clean = await strictFilter.FilterAsync("hello team", sender, CommunicationChannelKind.Room, CancellationToken.None);
            Assert.That(clean.Outcome, Is.EqualTo(TextModerationOutcome.Allowed));
            Assert.That(clean.FilteredText, Is.EqualTo("hello team"));

            filterApi.ReplacementText = "hello ****";
            filterApi.FilteredCharCount = 4;
            TextModerationResult masked = await strictFilter.FilterAsync("hello badw", sender, CommunicationChannelKind.Room, CancellationToken.None);
            Assert.That(masked.Outcome, Is.EqualTo(TextModerationOutcome.Filtered));
            Assert.That(masked.FilteredText, Is.EqualTo("hello ****"));

            // Unavailable dictionary fails closed by default.
            filterApi.Initialized = false;
            TextModerationResult unavailable = await strictFilter.FilterAsync("hello", sender, CommunicationChannelKind.Room, CancellationToken.None);
            Assert.That(unavailable.Outcome, Is.EqualTo(TextModerationOutcome.Unavailable));
            Assert.That(unavailable.IsDeliverable, Is.False);

            // Explicit opt-out allows passthrough when policy permits.
            var permissiveFilter = new SteamTextModerationFilter(runtime, filterApi, failClosedWhenUnavailable: false);
            TextModerationResult passthrough = await permissiveFilter.FilterAsync("hello", sender, CommunicationChannelKind.Room, CancellationToken.None);
            Assert.That(passthrough.Outcome, Is.EqualTo(TextModerationOutcome.Allowed));
        }

        [Test]
        public async Task SteamTextModerationFilter_ColdStartIsAvailableLazilyInitializesWhenOnlineAndSkipsWhenOffline()
        {
            var offlineRuntime = new FakeRuntime(HostId, available: false);
            var offlineApi = new FakeTextFilterApi { Initialized = false, CanInitialize = true };
            var offlineFilter = new SteamTextModerationFilter(offlineRuntime, offlineApi, failClosedWhenUnavailable: true);
            Assert.That(offlineFilter.IsAvailable, Is.False);
            Assert.That(offlineApi.EnsureInitializedCalls, Is.Zero);

            var onlineRuntime = new FakeRuntime(HostId, available: true);
            var coldApi = new FakeTextFilterApi { Initialized = false, CanInitialize = true };
            var coldFilter = new SteamTextModerationFilter(onlineRuntime, coldApi, failClosedWhenUnavailable: true);
            Assert.That(coldFilter.IsAvailable, Is.True);
            Assert.That(coldApi.EnsureInitializedCalls, Is.EqualTo(1));

            TextModerationResult clean = await coldFilter.FilterAsync(
                "cold start chat",
                new UserIdentityKey("steam", onlineRuntime.LocalUser.Id),
                CommunicationChannelKind.Room,
                CancellationToken.None);
            Assert.That(clean.Outcome, Is.EqualTo(TextModerationOutcome.Allowed));
        }

        [TestCase(SteamRoomMetadata.CloseReasonDisbandedValue, RoomClosedReason.HostDisbanded)]
        [TestCase(SteamRoomMetadata.CloseReasonAdminClosedValue, RoomClosedReason.AdminClosed)]
        public async Task Disband_LobbyChatUpdateHostLeftClassifiesAsRoomClosedPreservingReason(
            string closeReasonWire,
            RoomClosedReason expectedReason)
        {
            using var api = new FakeLobbyApi();
            await using var guest = new SteamRoomService(new FakeRuntime(GuestId), "pob", api);
            api.AddPublishedLobby(FirstLobbyId, Options("coop"), roomCode: "DSB777");
            api.AddMember(FirstLobbyId, GuestId);

            var join = guest.JoinAsync(LobbyId(FirstLobbyId), CancellationToken.None);
            api.CompleteJoin(0, EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess);
            Assert.That((await join).Succeeded, Is.True);

            PlatformRoomEvent? observed = null;
            guest.RoomEvent += evt => observed = evt;

            var lobby = new CSteamID(FirstLobbyId);
            api.SetLobbyData(lobby, "pob_state", "closed");
            api.SetLobbyData(lobby, "pob_joinable", "0");
            api.SetLobbyData(lobby, "pob_close_reason_v1", closeReasonWire);
            api.SetLobbyData(lobby, "pob_code_v1", string.Empty);
            api.SetLobbyData(lobby, "pob_generation", "4");

            api.RaiseChatUpdate(FirstLobbyId, HostId, EChatMemberStateChange.k_EChatMemberStateChangeLeft);
            Assert.That(observed.HasValue, Is.True);
            Assert.That(observed.Value.Type, Is.EqualTo(RoomEventType.Closed));
            Assert.That(observed.Value.Snapshot.ClosedReason, Is.EqualTo(expectedReason));
            Assert.That(observed.Value.Snapshot.SessionGeneration, Is.EqualTo(4));
            Assert.That(guest.CurrentRoom.IsClosed, Is.True);
            Assert.That(guest.CurrentRoom.ClosedReason, Is.EqualTo(expectedReason));
        }

        [Test]
        public async Task LeaveRoom_HostExitClearsRoomCodeMetadata()
        {
            using var api = new FakeLobbyApi();
            await using var host = new SteamRoomService(
                new FakeRuntime(HostId),
                "pob",
                api,
                null,
                null,
                null,
                BuildMatchPolicy.Exact,
                publishRoomCodeOnCreate: true,
                roomCodeGenerator: () => "LV8888");

            api.AddEmptyLobby(FirstLobbyId);
            var create = host.CreateAsync(Options("coop"), CancellationToken.None);
            api.CompleteCreate(FirstLobbyId);
            Assert.That((await create).Succeeded, Is.True);
            var lobby = new CSteamID(FirstLobbyId);
            Assert.That(api.GetLobbyData(lobby, "pob_code_v1"), Is.EqualTo("LV8888"));

            Assert.That((await host.LeaveAsync(CancellationToken.None)).Succeeded, Is.True);
            Assert.That(api.GetLobbyData(lobby, "pob_code_v1"), Is.Empty);
            Assert.That(api.GetLobbyData(lobby, "pob_state"), Is.EqualTo("closed"));
            Assert.That(api.GetLobbyData(lobby, "pob_joinable"), Is.EqualTo("0"));
        }

        [Test]
        public async Task SteamAvatarProvider_ConcurrentMultipleSizesMatchSizeBucketWithoutCrossContamination()
        {
            var runtime = new FakeRuntime(HostId);
            using var avatarApi = new FakeAvatarApi();
            var timer = new ManualTimer();
            using var provider = new SteamAvatarProvider(runtime, avatarApi, timer, TimeSpan.FromSeconds(5));

            ulong user = GuestId + 91;
            var userId = new PlatformUserId(user.ToString(CultureInfo.InvariantCulture));
            avatarApi.SetPending(user, AvatarSize.Small);
            avatarApi.SetPending(user, AvatarSize.Large);

            var smallTask = provider.GetAvatarAsync(userId, AvatarSize.Small, CancellationToken.None);
            var largeTask = provider.GetAvatarAsync(userId, AvatarSize.Large, CancellationToken.None);
            Assert.That(provider.ActivePendingCount, Is.EqualTo(2));

            // 32x32 callback must complete ONLY Small, leaving Large pending!
            byte[] smallPixels = new byte[32 * 32 * 4];
            smallPixels[0] = 42;
            avatarApi.CompletePendingAvatar(user, 101, 32, 32, smallPixels);
            OperationResult<AvatarImageData> smallResult = await smallTask;
            Assert.That(smallResult.Succeeded, Is.True);
            Assert.That(smallResult.Value.Width, Is.EqualTo(32));
            Assert.That(largeTask.IsCompleted, Is.False);
            Assert.That(provider.ActivePendingCount, Is.EqualTo(1));

            // 184x184 callback now completes Large with exact high-res pixels.
            byte[] largePixels = new byte[184 * 184 * 4];
            largePixels[0] = 99;
            avatarApi.CompletePendingAvatar(user, 102, 184, 184, largePixels);
            OperationResult<AvatarImageData> largeResult = await largeTask;
            Assert.That(largeResult.Succeeded, Is.True);
            Assert.That(largeResult.Value.Width, Is.EqualTo(184));
            Assert.That(largeResult.Value.AsRgbaSpan()[0], Is.EqualTo(99));
            Assert.That(provider.ActivePendingCount, Is.Zero);
        }

        private static RoomMember FindMemberBySeat(RoomSnapshot room, int seatIndex)
        {
            foreach (RoomMember member in room.Members)
            {
                if (member.SeatIndex == seatIndex)
                {
                    return member;
                }
            }

            Assert.Fail("Seat " + seatIndex + " not found.");
            return default;
        }

        private static RoomCreateOptions Options(string mode, RoomPasswordAccess passwordAccess = default)
        {
            var policy = new RoomCreatePolicy(new Dictionary<string, string> { ["pob_mode"] = mode }, passwordAccess);
            return new RoomCreateOptions(RoomVisibility.Public, 2, false, "1", Compatibility, policy);
        }

        private static RoomId LobbyId(ulong value) => new RoomId(value.ToString(CultureInfo.InvariantCulture));

        private sealed class FakeRuntime : ISteamRuntime
        {
            private readonly bool _available;

            public FakeRuntime(ulong user = HostId, bool available = true)
            {
                _available = available;
                LocalUser = new PlatformUser(
                    new PlatformUserId(user.ToString(CultureInfo.InvariantCulture)), user == HostId ? "Host" : "Guest");
            }

            public bool IsAvailable => _available;
            public string UnavailableReasonKey => _available ? string.Empty : "multiplayer.steam.offline";
            public PlatformUser LocalUser { get; }
            public OperationResult EnsureInitialized() =>
                _available
                    ? OperationResult.Success()
                    : OperationResult.Failure(MultiplayerErrorCode.PlatformUnavailable, UnavailableReasonKey);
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

        private sealed class FakePingApi : ISteamPingApi
        {
            public bool RelayReady { get; set; } = true;
            public string LocalPingLocation { get; set; } = string.Empty;
            public Queue<int> SamplesToReturn { get; set; } = new Queue<int>();

            public event Action<bool> RelayNetworkReadinessChanged;

            public void InitRelayNetworkAccess() { }
            public bool IsRelayNetworkReady() => RelayReady;

            public void SetRelayReady(bool ready)
            {
                RelayReady = ready;
                RelayNetworkReadinessChanged?.Invoke(ready);
            }

            public bool TryGetLocalPingLocationString(out string pingLocation)
            {
                pingLocation = LocalPingLocation ?? string.Empty;
                return RelayReady && !string.IsNullOrEmpty(pingLocation);
            }

            public bool TryEstimatePingMs(string remotePingLoc, out int rttMs)
            {
                if (!RelayReady || string.IsNullOrEmpty(remotePingLoc) || SamplesToReturn.Count == 0)
                {
                    rttMs = -1;
                    return false;
                }

                rttMs = SamplesToReturn.Count > 1 ? SamplesToReturn.Dequeue() : SamplesToReturn.Peek();
                return rttMs >= 0;
            }

            public void Dispose() { }
        }

        private sealed class FakeAvatarApi : ISteamAvatarApi
        {
            private readonly Dictionary<(ulong, AvatarSize), (int W, int H, byte[] Rgba)> _immediate =
                new Dictionary<(ulong, AvatarSize), (int, int, byte[])>();
            private readonly HashSet<(ulong, AvatarSize)> _pending = new HashSet<(ulong, AvatarSize)>();
            private readonly Dictionary<int, (int W, int H, byte[] Rgba)> _handles =
                new Dictionary<int, (int, int, byte[])>();

            public event Action<ulong, int, int, int> AvatarImageLoaded;

            public void SetImmediateAvatar(ulong steamId, AvatarSize size, int w, int h, byte[] rgba)
            {
                _pending.Remove((steamId, size));
                _immediate[(steamId, size)] = (w, h, rgba);
            }

            public void SetPending(ulong steamId, AvatarSize size)
            {
                _immediate.Remove((steamId, size));
                _pending.Add((steamId, size));
            }

            public void CompletePendingAvatar(ulong steamId, int handle, int w, int h, byte[] rgba)
            {
                _handles[handle] = (w, h, rgba);
                _pending.Remove((steamId, AvatarSize.Large));
                _pending.Remove((steamId, AvatarSize.Medium));
                _pending.Remove((steamId, AvatarSize.Small));
                AvatarImageLoaded?.Invoke(steamId, handle, w, h);
            }

            public bool IsAvatarPending(ulong steamId, AvatarSize size) => _pending.Contains((steamId, size));

            public bool TryGetAvatarRgba(ulong steamId, AvatarSize size, out int w, out int h, out byte[] rgba)
            {
                if (_immediate.TryGetValue((steamId, size), out var entry))
                {
                    w = entry.W;
                    h = entry.H;
                    rgba = entry.Rgba;
                    return true;
                }

                w = 0;
                h = 0;
                rgba = null;
                return false;
            }

            public bool TryReadAvatarHandleRgba(int imageHandle, out int w, out int h, out byte[] rgba)
            {
                if (_handles.TryGetValue(imageHandle, out var entry))
                {
                    w = entry.W;
                    h = entry.H;
                    rgba = entry.Rgba;
                    return true;
                }

                w = 0;
                h = 0;
                rgba = null;
                return false;
            }

            public void Dispose() { }
        }

        private sealed class FakeTextFilterApi : ISteamTextFilterApi
        {
            public bool Initialized { get; set; }
            public bool CanInitialize { get; set; }
            public int EnsureInitializedCalls { get; private set; }
            public string ReplacementText { get; set; }
            public int FilteredCharCount { get; set; }
            public bool FailOnFilter { get; set; }

            public bool IsInitialized => Initialized;
            public bool EnsureInitialized()
            {
                EnsureInitializedCalls++;
                if (!Initialized && CanInitialize)
                {
                    Initialized = true;
                }

                return Initialized;
            }

            public bool TryFilterText(
                ETextFilteringContext context,
                ulong sourceSteamId,
                string input,
                out string filteredText,
                out int filteredCharacterCount)
            {
                if (!Initialized || FailOnFilter)
                {
                    filteredText = string.Empty;
                    filteredCharacterCount = 0;
                    return false;
                }

                filteredText = ReplacementText ?? input;
                filteredCharacterCount = FilteredCharCount;
                return true;
            }
        }

        private sealed class FakeLobbyApi : ISteamLobbyApi, ISteamRoomCodeLobbySearchApi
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
            private readonly List<(IReadOnlyDictionary<string, string> Filters, int MaxResults, bool RequireAvailableSlot, Action<LobbyMatchList_t, bool> Completion)> _searches =
                new List<(IReadOnlyDictionary<string, string>, int, bool, Action<LobbyMatchList_t, bool>)>();
            private readonly List<ulong> _activeSearchMatches = new List<ulong>();
            private readonly List<Action<LobbyCreated_t, bool>> _creates = new List<Action<LobbyCreated_t, bool>>();
            private readonly List<(CSteamID Lobby, Action<LobbyEnter_t, bool> Completion)> _joins =
                new List<(CSteamID, Action<LobbyEnter_t, bool>)>();

            public IReadOnlyDictionary<string, string> SearchFilters { get; private set; }
            public bool LastSearchRequireAvailableSlot { get; private set; }
            public bool ServerSideFiltering { get; set; }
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

            public event Action<LobbyChatUpdate_t> LobbyChatUpdated;
            public event Action<LobbyDataUpdate_t> LobbyDataUpdated;

            public void AddEmptyLobby(ulong id)
            {
                _lobbies.Add(id, new Lobby());
                _searchOrder.Add(id);
            }

            public void AddPublishedLobby(ulong id, RoomCreateOptions options, string roomCode = "", string pingLocation = "")
            {
                AddEmptyLobby(id);
                PopulatePublishedMetadata(id, options, roomCode, pingLocation);
            }

            public void PopulatePublishedMetadata(ulong id, RoomCreateOptions options, string roomCode = "", string pingLocation = "")
            {
                IReadOnlyDictionary<string, string> metadata = SteamRoomMetadata.Create(
                    "pob", options, new SessionId("session"), 1,
                    new PlatformUserId(HostId.ToString(CultureInfo.InvariantCulture)),
                    roomCode,
                    pingLocation);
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

            public void RaiseChatUpdate(ulong lobby, ulong userChanged, EChatMemberStateChange change)
            {
                LobbyChatUpdated?.Invoke(new LobbyChatUpdate_t
                {
                    m_ulSteamIDLobby = lobby,
                    m_ulSteamIDUserChanged = userChanged,
                    m_ulSteamIDMakingChange = userChanged,
                    m_rgfChatMemberStateChange = (uint)change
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
                return RequestLobbyListByFilters(filters, maxResults, true, completion);
            }

            public IDisposable RequestLobbyListByFilters(
                IReadOnlyDictionary<string, string> filters,
                int maxResults,
                bool requireAvailableSlot,
                Action<LobbyMatchList_t, bool> completion)
            {
                SearchFilters = filters;
                LastSearchRequireAvailableSlot = requireAvailableSlot;
                _searches.Add((filters, maxResults, requireAvailableSlot, completion));
                return new Search(() => ReleasedSearchCalls++);
            }

            public void CompleteSearch(int index, bool ioFailure = false)
            {
                var search = _searches[index];
                _activeSearchMatches.Clear();
                if (!ServerSideFiltering)
                {
                    _activeSearchMatches.AddRange(_searchOrder);
                }
                else
                {
                    for (int i = 0; i < _searchOrder.Count && _activeSearchMatches.Count < search.MaxResults; i++)
                    {
                        ulong id = _searchOrder[i];
                        Lobby lobby = _lobbies[id];
                        if (search.RequireAvailableSlot && lobby.Members.Count >= MemberLimit)
                        {
                            continue;
                        }

                        bool matches = true;
                        if (search.Filters != null)
                        {
                            foreach (KeyValuePair<string, string> filter in search.Filters)
                            {
                                string actual = lobby.Data.TryGetValue(filter.Key, out string v) ? v : string.Empty;
                                if (!string.Equals(actual, filter.Value, StringComparison.Ordinal))
                                {
                                    matches = false;
                                    break;
                                }
                            }
                        }

                        if (matches)
                        {
                            _activeSearchMatches.Add(id);
                        }
                    }
                }

                search.Completion(new LobbyMatchList_t { m_nLobbiesMatching = (uint)_activeSearchMatches.Count }, ioFailure);
            }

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
            public CSteamID GetLobbyByIndex(int index) =>
                new CSteamID(_activeSearchMatches.Count > 0 ? _activeSearchMatches[index] : _searchOrder[index]);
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
