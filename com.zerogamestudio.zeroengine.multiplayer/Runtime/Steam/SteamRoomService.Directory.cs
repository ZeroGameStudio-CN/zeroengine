#if UNITY_STANDALONE && (ZEROENGINE_MULTIPLAYER_STEAMWORKS || (STEAMWORKS_NET && !ZEROENGINE_MULTIPLAYER_STEAMWORKS_UPM_PRESENT))
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Steamworks;

namespace ZeroEngine.Multiplayer.Steam
{
    public partial class SteamRoomService
    {
        private const int MaximumSearchResults = 50;

        private OperationClaim<IReadOnlyList<RoomListing>> _searchOperation;
        private OperationClaim<RoomCodeLookupResult> _codeSearchOperation;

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

        /// <summary>
        /// Searches Steam lobbies using a dedicated server-side <c>&lt;prefix&gt;code_v1</c> filter
        /// (without <c>SlotsAvailable(1)</c>, <c>visibility="public"</c>, or exact <c>build</c> filtering)
        /// so private, full, 51st+, and <see cref="BuildMatchPolicy.Ignore"/> rooms are discovered
        /// and classified cleanly into <see cref="RoomCodeLookupStatus"/>.
        /// </summary>
        public async Task<OperationResult<RoomCodeLookupResult>> FindRoomByCodeAsync(
            string roomCode,
            CompatibilityDescriptor compatibility,
            string protocolVersion,
            CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            if (cancellationToken.IsCancellationRequested)
            {
                return CancelledCodeSearch();
            }

            OperationResult available = EnsureAvailable();
            if (!available.Succeeded)
            {
                return OperationResult<RoomCodeLookupResult>.FromFailure(available);
            }

            if (HasPendingOperation())
            {
                return OperationResult<RoomCodeLookupResult>.Failure(
                    MultiplayerErrorCode.Busy, "multiplayer.steam.operation_busy");
            }

            OperationResult descriptorValidation = CompatibilityValidator.ValidateDescriptor(compatibility, protocolVersion);
            if (!descriptorValidation.Succeeded)
            {
                return OperationResult<RoomCodeLookupResult>.FromFailure(descriptorValidation);
            }

            if (!RoomCodeUtility.TryNormalize(roomCode, out string normalizedCode))
            {
                return OperationResult<RoomCodeLookupResult>.Failure(
                    MultiplayerErrorCode.InvalidArgument,
                    "multiplayer.steam.room_code_invalid",
                    roomCode ?? string.Empty);
            }

            OperationResult<IReadOnlyDictionary<string, string>> codeFilters =
                SteamRoomMetadata.CreateRoomCodeSearchFilters(_metadataPrefix, normalizedCode);
            if (!codeFilters.Succeeded)
            {
                return OperationResult<RoomCodeLookupResult>.FromFailure(codeFilters.Result);
            }

            var claim = new OperationClaim<RoomCodeLookupResult>();
            _codeSearchOperation = claim;
            try
            {
                return await RunLobbyOperationAsync(claim, () =>
                {
                    if (_lobbyApi is ISteamRoomCodeLobbySearchApi codeSearchApi)
                    {
                        return codeSearchApi.RequestLobbyListByFilters(
                            codeFilters.Value,
                            MaximumSearchResults,
                            false,
                            (result, ioFailure) => CompleteCodeSearch(
                                claim,
                                normalizedCode,
                                codeFilters.Value,
                                compatibility,
                                protocolVersion,
                                result,
                                ioFailure));
                    }

                    return _lobbyApi.RequestPublicLobbyList(
                        codeFilters.Value,
                        MaximumSearchResults,
                        (result, ioFailure) => CompleteCodeSearch(
                            claim,
                            normalizedCode,
                            codeFilters.Value,
                            compatibility,
                            protocolVersion,
                            result,
                            ioFailure));
                }, _timeouts.Find, "find_by_code", cancellationToken);
            }
            finally
            {
                _codeSearchOperation = null;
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
                        metadata.Value.Visibility != RoomVisibility.Public ||
                        metadata.Value.IsClosed)
                    {
                        continue;
                    }

                    int count = _lobbyApi.GetNumLobbyMembers(lobby);
                    int limit = _lobbyApi.GetLobbyMemberLimit(lobby);
                    var host = new CSteamID(ParseUserId(metadata.Value.HostId));
                    var roomId = new RoomId(lobby.m_SteamID.ToString(CultureInfo.InvariantCulture));
                    if (count < 1 || count >= limit || !host.IsValid() || !seen.Add(roomId))
                    {
                        continue;
                    }

                    rooms.Add(BuildRoomListing(roomId, host, count, limit, metadata.Value));
                }

                claim.Finish(OperationResult<IReadOnlyList<RoomListing>>.Success(rooms.AsReadOnly()));
            }
            catch (Exception exception)
            {
                claim.Finish(OperationResult<IReadOnlyList<RoomListing>>.Failure(
                    MultiplayerErrorCode.JoinFailed, "multiplayer.steam.find_failed", exception.GetType().Name));
            }
        }

        private void CompleteCodeSearch(
            OperationClaim<RoomCodeLookupResult> claim,
            string normalizedCode,
            IReadOnlyDictionary<string, string> filters,
            CompatibilityDescriptor compatibility,
            string protocolVersion,
            LobbyMatchList_t result,
            bool ioFailure)
        {
            if (!ReferenceEquals(_codeSearchOperation, claim) || !claim.TryClaim())
            {
                return;
            }

            if (ioFailure)
            {
                claim.Finish(OperationResult<RoomCodeLookupResult>.Failure(
                    MultiplayerErrorCode.JoinFailed, "multiplayer.steam.find_failed"));
                return;
            }

            try
            {
                var seen = new HashSet<RoomId>();
                var joinable = new List<RoomListing>();
                var full = new List<RoomListing>();
                var incompatible = new List<RoomListing>();
                var closed = new List<RoomListing>();

                uint limitCount = Math.Min(result.m_nLobbiesMatching, (uint)MaximumSearchResults);
                for (int i = 0; i < limitCount; i++)
                {
                    CSteamID lobby = _lobbyApi.GetLobbyByIndex(i);
                    if (!lobby.IsValid() || !MatchesFilters(lobby, filters))
                    {
                        continue;
                    }

                    string Read(string key) => _lobbyApi.GetLobbyData(lobby, key);
                    OperationResult<SteamRoomDescriptor> metadata = SteamRoomMetadata.Read(_metadataPrefix, Read);
                    if (!metadata.Succeeded)
                    {
                        continue;
                    }

                    SteamRoomDescriptor descriptor = metadata.Value;
                    var host = new CSteamID(ParseUserId(descriptor.HostId));
                    var roomId = new RoomId(lobby.m_SteamID.ToString(CultureInfo.InvariantCulture));
                    int count = _lobbyApi.GetNumLobbyMembers(lobby);
                    int limit = _lobbyApi.GetLobbyMemberLimit(lobby);
                    if (!host.IsValid() || count < 1 || limit < 1 || !seen.Add(roomId))
                    {
                        continue;
                    }

                    RoomListing listing = BuildRoomListing(roomId, host, count, limit, descriptor);
                    if (descriptor.IsClosed || descriptor.Phase == SessionPhase.Recovery)
                    {
                        closed.Add(listing);
                        continue;
                    }

                    if (!IsDescriptorCompatible(descriptor, compatibility, protocolVersion, _buildMatchPolicy) ||
                        !ValidateLobbyMetadata(Read).Succeeded)
                    {
                        incompatible.Add(listing);
                        continue;
                    }

                    if (count >= limit)
                    {
                        full.Add(listing);
                        continue;
                    }

                    if (!descriptor.IsJoinable)
                    {
                        closed.Add(listing);
                        continue;
                    }

                    joinable.Add(listing);
                }

                if (joinable.Count == 1)
                {
                    claim.Finish(OperationResult<RoomCodeLookupResult>.Success(
                        RoomCodeLookupResult.Found(normalizedCode, joinable[0], joinable[0].Host.Id.Value)));
                    return;
                }

                if (joinable.Count > 1)
                {
                    claim.Finish(OperationResult<RoomCodeLookupResult>.Success(
                        RoomCodeLookupResult.Ambiguous(normalizedCode, joinable.AsReadOnly())));
                    return;
                }

                if (full.Count == 1)
                {
                    claim.Finish(OperationResult<RoomCodeLookupResult>.Success(
                        RoomCodeLookupResult.FailureStatus(RoomCodeLookupStatus.RoomFull, normalizedCode, full[0])));
                    return;
                }

                if (full.Count > 1)
                {
                    claim.Finish(OperationResult<RoomCodeLookupResult>.Success(
                        RoomCodeLookupResult.Ambiguous(normalizedCode, full.AsReadOnly())));
                    return;
                }

                if (incompatible.Count > 0)
                {
                    claim.Finish(OperationResult<RoomCodeLookupResult>.Success(
                        RoomCodeLookupResult.FailureStatus(RoomCodeLookupStatus.Incompatible, normalizedCode, incompatible[0])));
                    return;
                }

                if (closed.Count > 0)
                {
                    claim.Finish(OperationResult<RoomCodeLookupResult>.Success(
                        RoomCodeLookupResult.FailureStatus(RoomCodeLookupStatus.RoomClosed, normalizedCode, closed[0])));
                    return;
                }

                claim.Finish(OperationResult<RoomCodeLookupResult>.Success(
                    RoomCodeLookupResult.NotFound(normalizedCode)));
            }
            catch (Exception exception)
            {
                claim.Finish(OperationResult<RoomCodeLookupResult>.Failure(
                    MultiplayerErrorCode.JoinFailed, "multiplayer.steam.find_failed", exception.GetType().Name));
            }
        }

        private RoomListing BuildRoomListing(
            RoomId roomId,
            CSteamID host,
            int memberCount,
            int maxMembers,
            SteamRoomDescriptor descriptor)
        {
            PlatformUser hostUser = new PlatformUser(descriptor.HostId, _lobbyApi.GetPersonaName(host));
            RoomListing baseListing = new RoomListing(
                roomId,
                hostUser,
                memberCount,
                maxMembers,
                descriptor.PasswordAccess.IsLocked,
                descriptor.RoomCode,
                RoomLatencyEstimate.Unknown(roomId));
            if (_latencyEstimator == null)
            {
                return baseListing;
            }

            RoomLatencyEstimate latency = _latencyEstimator.EstimateImmediate(baseListing, descriptor.PingLocation);
            return new RoomListing(
                roomId,
                hostUser,
                memberCount,
                maxMembers,
                descriptor.PasswordAccess.IsLocked,
                descriptor.RoomCode,
                latency);
        }

        private static bool IsDescriptorCompatible(
            SteamRoomDescriptor descriptor,
            CompatibilityDescriptor local,
            string protocolVersion,
            BuildMatchPolicy buildMatchPolicy)
        {
            if (!string.Equals(descriptor.ProductId, local.ProductId, StringComparison.Ordinal) ||
                !string.Equals(descriptor.ProtocolVersion, protocolVersion, StringComparison.Ordinal) ||
                !string.Equals(descriptor.GameProtocolVersion, local.GameProtocolVersion, StringComparison.Ordinal) ||
                !string.Equals(descriptor.ContentRevision, local.ContentRevision, StringComparison.Ordinal) ||
                !string.Equals(descriptor.GameRoomId, local.GameRoomId, StringComparison.Ordinal))
            {
                return false;
            }

            if (buildMatchPolicy == BuildMatchPolicy.Exact &&
                !string.Equals(descriptor.BuildVersion, local.BuildVersion, StringComparison.Ordinal))
            {
                return false;
            }

            return true;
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

        private static OperationResult<RoomCodeLookupResult> CancelledCodeSearch()
        {
            return OperationResult<RoomCodeLookupResult>.Failure(
                MultiplayerErrorCode.Cancelled, "multiplayer.error.cancelled");
        }
    }
}
#endif
