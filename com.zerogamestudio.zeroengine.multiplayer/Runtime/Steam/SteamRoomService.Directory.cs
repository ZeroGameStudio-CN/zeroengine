#if UNITY_STANDALONE && (ZEROENGINE_MULTIPLAYER_STEAMWORKS || (STEAMWORKS_NET && !ZEROENGINE_MULTIPLAYER_STEAMWORKS_UPM_PRESENT))
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Steamworks;

namespace ZeroEngine.Multiplayer.Steam
{
    public partial class SteamRoomService
    {
        private const int MaximumSearchResults = 50;

        private OperationClaim<IReadOnlyList<RoomListing>> _searchOperation;

        public async Task<OperationResult<IReadOnlyList<RoomListing>>> FindPublicRoomsAsync(
            CompatibilityDescriptor compatibility,
            string protocolVersion,
            IReadOnlyDictionary<string, string> filters,
            CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            if (cancellationToken.IsCancellationRequested)
            {
                return CancelledSearch();
            }

            OperationResult available = EnsureAvailable();
            if (!available.Succeeded)
            {
                return OperationResult<IReadOnlyList<RoomListing>>.FromFailure(available);
            }

            if (HasPendingOperation())
            {
                return OperationResult<IReadOnlyList<RoomListing>>.Failure(
                    MultiplayerErrorCode.Busy, "multiplayer.steam.operation_busy");
            }

            var request = SteamRoomMetadata.CreateSearchFilters(_metadataPrefix, compatibility, protocolVersion, filters);
            if (!request.Succeeded)
            {
                return OperationResult<IReadOnlyList<RoomListing>>.FromFailure(request.Result);
            }

            var claim = new OperationClaim<IReadOnlyList<RoomListing>>();
            _searchOperation = claim;
            try
            {
                return await RunLobbyOperationAsync(claim, () =>
                    _lobbyApi.RequestPublicLobbyList(request.Value, MaximumSearchResults,
                        (result, ioFailure) => CompleteSearch(claim, request.Value, result, ioFailure)),
                    _timeouts.Find, "find", cancellationToken);
            }
            finally
            {
                _searchOperation = null;
            }
        }

        public OperationResult SetLocalReady(bool ready)
        {
            ThrowIfDisposed();
            OperationResult available = EnsureAvailable();
            if (!available.Succeeded)
            {
                return available;
            }

            var room = _currentRoom;
            if (room == null || room.HasStarted ||
                (room.Phase != SessionPhase.InRoom && room.Phase != SessionPhase.Ready))
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.InvalidState, "multiplayer.steam.ready_requires_waiting_room");
            }

            try
            {
                var member = LocalUser.Id;
                if (!IsLiveLobbyMember(member))
                {
                    return OperationResult.Failure(
                        MultiplayerErrorCode.InvalidState, "multiplayer.steam.ready_requires_waiting_room");
                }
                var lobby = _currentLobby;
                _lobbyApi.SetLobbyMemberData(lobby, _readinessKey, ready ? "1" : "0");
                _acceptedLocalReadiness = (lobby, room.SessionId, member, ready);
                return OperationResult.Success();
            }
            catch (Exception)
            {
                return OperationResult.Failure(MultiplayerErrorCode.PlatformUnavailable, "multiplayer.steam.ready_write_failed");
            }
        }

        public bool IsMemberReady(PlatformUserId memberId)
        {
            if (!IsAvailable || _currentRoom == null)
                return false;
            try
            {
                if (!IsLiveLobbyMember(memberId))
                    return false;
                if (_acceptedLocalReadiness is { } confirmed && confirmed.Lobby == _currentLobby &&
                    confirmed.Session == _currentRoom.SessionId && confirmed.Member == memberId && memberId == LocalUser.Id)
                    return confirmed.Ready;
                return _lobbyApi.GetLobbyMemberData(_currentLobby, new CSteamID(ParseUserId(memberId)), _readinessKey) == "1";
            }
            catch (Exception)
            {
                // A member with an unreadable platform state cannot satisfy the room's start condition.
                return false;
            }
        }

        private bool IsLiveLobbyMember(PlatformUserId memberId)
        {
            ulong id = ParseUserId(memberId);
            if (id == 0 || !_currentLobby.IsValid())
            {
                return false;
            }

            int count = _lobbyApi.GetNumLobbyMembers(_currentLobby);
            for (int i = 0; i < count; i++)
            {
                if (_lobbyApi.GetLobbyMemberByIndex(_currentLobby, i).m_SteamID == id)
                {
                    return true;
                }
            }

            return false;
        }

        private void CompleteSearch(
            OperationClaim<IReadOnlyList<RoomListing>> claim,
            IReadOnlyDictionary<string, string> filters,
            LobbyMatchList_t result,
            bool ioFailure)
        {
            if (!ReferenceEquals(_searchOperation, claim) || !claim.TryClaim())
            {
                return;
            }

            if (ioFailure)
            {
                claim.Finish(OperationResult<IReadOnlyList<RoomListing>>.Failure(
                    MultiplayerErrorCode.JoinFailed, "multiplayer.steam.find_failed"));
                return;
            }

            try
            {
                var rooms = new List<RoomListing>();
                var seen = new HashSet<RoomId>();
                for (int i = 0; i < Math.Min(result.m_nLobbiesMatching, (uint)MaximumSearchResults); i++)
                {
                    CSteamID lobby = _lobbyApi.GetLobbyByIndex(i);
                    if (!lobby.IsValid() || !MatchesFilters(lobby, filters))
                    {
                        continue;
                    }

                    var metadata = SteamRoomMetadata.Read(_metadataPrefix, key => _lobbyApi.GetLobbyData(lobby, key));
                    if (!metadata.Succeeded || !metadata.Value.IsJoinable ||
                        metadata.Value.Visibility != RoomVisibility.Public)
                    {
                        continue;
                    }

                    int count = _lobbyApi.GetNumLobbyMembers(lobby);
                    int limit = _lobbyApi.GetLobbyMemberLimit(lobby);
                    var host = new CSteamID(ParseUserId(metadata.Value.HostId));
                    var roomId = new RoomId(lobby.m_SteamID.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    if (count < 1 || count >= limit || !host.IsValid() || !seen.Add(roomId))
                    {
                        continue;
                    }

                    rooms.Add(new RoomListing(roomId,
                        new PlatformUser(metadata.Value.HostId, _lobbyApi.GetPersonaName(host)),
                        count, limit, metadata.Value.PasswordAccess.IsLocked));
                }

                claim.Finish(OperationResult<IReadOnlyList<RoomListing>>.Success(rooms.AsReadOnly()));
            }
            catch (Exception exception)
            {
                claim.Finish(OperationResult<IReadOnlyList<RoomListing>>.Failure(
                    MultiplayerErrorCode.JoinFailed, "multiplayer.steam.find_failed", exception.GetType().Name));
            }
        }

        private bool MatchesFilters(CSteamID lobby, IReadOnlyDictionary<string, string> filters)
        {
            foreach (KeyValuePair<string, string> filter in filters)
            {
                if (!string.Equals(_lobbyApi.GetLobbyData(lobby, filter.Key), filter.Value, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        private static OperationResult<IReadOnlyList<RoomListing>> CancelledSearch()
        {
            return OperationResult<IReadOnlyList<RoomListing>>.Failure(
                MultiplayerErrorCode.Cancelled, "multiplayer.error.cancelled");
        }
    }
}
#endif
