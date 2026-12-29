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
        private void OnLobbyCreated(
            OperationClaim<RoomSnapshot> claim,
            IReadOnlyDictionary<string, string> metadata,
            LobbyCreated_t callback,
            bool ioFailure)
        {
            var lobby = new CSteamID(callback.m_ulSteamIDLobby);
            bool created = !ioFailure && callback.m_eResult == EResult.k_EResultOK && lobby.IsValid();
            if (!ReferenceEquals(_createOperation, claim) || !claim.TryClaim())
            {
                if (created)
                {
                    LeaveUnadoptedLobby(lobby);
                }

                return;
            }

            if (!created)
            {
                claim.Finish(OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.CreateFailed, "multiplayer.steam.create_failed", callback.m_eResult.ToString()));
                return;
            }

            OperationResult<RoomSnapshot> snapshot;
            try
            {
                snapshot = InitializeCreatedLobby(lobby, metadata);
            }
            catch (Exception exception)
            {
                snapshot = OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.CreateFailed, "multiplayer.steam.create_failed", exception.GetType().Name);
            }

            if (!snapshot.Succeeded)
            {
                snapshot = LeaveAfterFailure(lobby, snapshot);
            }

            FinishLobbyEntry(claim, lobby, snapshot, default, MultiplayerErrorCode.CreateFailed, "multiplayer.steam.create_failed");
        }

        private OperationResult<RoomSnapshot> InitializeCreatedLobby(
            CSteamID lobby, IReadOnlyDictionary<string, string> metadata)
        {
            foreach (KeyValuePair<string, string> pair in metadata)
            {
                if (!_lobbyApi.SetLobbyData(lobby, pair.Key, pair.Value))
                {
                    return OperationResult<RoomSnapshot>.Failure(
                        MultiplayerErrorCode.CreateFailed, "multiplayer.steam.metadata_write_failed", pair.Key);
                }
            }

            if (!_lobbyApi.SetLobbyJoinable(lobby, true))
            {
                return OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.CreateFailed, "multiplayer.steam.joinable_update_failed");
            }

            OperationResult<RoomSnapshot> snapshot = BuildSnapshot(lobby);
            if (snapshot.Succeeded)
            {
                PublishHostSeatsIfChanged(lobby, snapshot.Value);
            }

            return snapshot;
        }

        private void OnLobbyEntered(JoinOperation operation, LobbyEnter_t callback, bool ioFailure)
        {
            var lobby = new CSteamID(callback.m_ulSteamIDLobby);
            var response = (EChatRoomEnterResponse)callback.m_EChatRoomEnterResponse;
            bool entered = !ioFailure && response == EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess &&
                lobby.IsValid();
            if (!ReferenceEquals(_joinOperation, operation) || !operation.Claim.TryClaim())
            {
                if (entered && lobby != _currentLobby)
                {
                    JoinOperation active = _joinOperation;
                    if (active == null || ReferenceEquals(active, operation) ||
                        active.Lobby != lobby || !active.TryInheritMembership())
                    {
                        LeaveUnadoptedLobby(lobby);
                    }
                }

                return;
            }

            OperationResult<RoomSnapshot> snapshot;
            if (!entered || lobby != operation.Lobby)
            {
                snapshot = OperationResult<RoomSnapshot>.Failure(
                    response == EChatRoomEnterResponse.k_EChatRoomEnterResponseFull
                        ? MultiplayerErrorCode.RoomFull : MultiplayerErrorCode.JoinFailed,
                    "multiplayer.steam.join_failed", response.ToString());
            }
            else
            {
                try
                {
                    snapshot = BuildSnapshot(lobby);
                }
                catch (Exception exception)
                {
                    snapshot = OperationResult<RoomSnapshot>.Failure(
                        MultiplayerErrorCode.JoinFailed, "multiplayer.steam.join_failed", exception.GetType().Name);
                }
            }

            if (!snapshot.Succeeded)
            {
                bool inherited = operation.StopInheritingMembership();
                if (entered)
                {
                    snapshot = LeaveAfterFailure(lobby, snapshot);
                }

                if (inherited && (!entered || operation.Lobby != lobby))
                {
                    snapshot = LeaveAfterFailure(operation.Lobby, snapshot);
                }
            }

            FinishLobbyEntry(operation.Claim, lobby, snapshot, LocalUser.Id, MultiplayerErrorCode.JoinFailed, "multiplayer.steam.join_failed");
        }

        private void FinishLobbyEntry(
            OperationClaim<RoomSnapshot> claim,
            CSteamID lobby,
            OperationResult<RoomSnapshot> snapshot,
            PlatformUserId eventMember,
            MultiplayerErrorCode failureCode,
            string failureKey)
        {
            if (snapshot.Succeeded)
            {
                _acceptedLocalReadiness = null;
                _currentLobby = lobby;
                _currentRoom = snapshot.Value;
                try
                {
                    Raise(RoomEventType.RoomUpdated, snapshot.Value, eventMember);
                }
                catch (Exception exception)
                {
                    snapshot = OperationResult<RoomSnapshot>.Failure(failureCode, failureKey, exception.Message);
                    if (_currentLobby == lobby)
                    {
                        ClearCurrentLobby();
                        snapshot = LeaveAfterFailure(lobby, snapshot);
                    }
                }
            }

            claim.Finish(snapshot);
        }

        private OperationResult<RoomSnapshot> LeaveAfterFailure(
            CSteamID lobby, OperationResult<RoomSnapshot> failure)
        {
            try
            {
                LeaveUnadoptedLobby(lobby);
                return failure;
            }
            catch (Exception exception)
            {
                return OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.LeaveFailed, "multiplayer.steam.leave_failed", exception.GetType().Name);
            }
        }

        private void LeaveUnadoptedLobby(CSteamID lobby)
        {
            if (lobby != _currentLobby && _runtime.IsAvailable)
            {
                _lobbyApi.LeaveLobby(lobby);
            }
        }

        private void OnLobbyChatUpdated(LobbyChatUpdate_t callback)
        {
            if (!_currentLobby.IsValid() || callback.m_ulSteamIDLobby != _currentLobby.m_SteamID)
            {
                return;
            }

            PlatformUserId changed = new PlatformUserId(
                callback.m_ulSteamIDUserChanged.ToString(CultureInfo.InvariantCulture));
            EChatMemberStateChange change = (EChatMemberStateChange)callback.m_rgfChatMemberStateChange;
            bool entered = (change & EChatMemberStateChange.k_EChatMemberStateChangeEntered) != 0;
            bool left = (change & (EChatMemberStateChange.k_EChatMemberStateChangeLeft |
                                   EChatMemberStateChange.k_EChatMemberStateChangeDisconnected |
                                   EChatMemberStateChange.k_EChatMemberStateChangeKicked |
                                   EChatMemberStateChange.k_EChatMemberStateChangeBanned)) != 0;

            RoomSnapshot previous = _currentRoom;
            if (left && _acceptedLocalReadiness is { } confirmed && changed == confirmed.Member)
                _acceptedLocalReadiness = null;
            if (left && previous != null && changed == previous.HostId)
            {
                RoomClosedReason disbandReason = ReadCurrentDisbandReason(_currentLobby, previous);
                if (disbandReason != RoomClosedReason.None)
                {
                    ApplyDisbandedRoomAndRaiseClosed(_currentLobby, previous, changed, disbandReason);
                }
                else
                {
                    Raise(RoomEventType.HostLeft, previous, changed);
                }

                return;
            }

            OperationResult<RoomSnapshot> snapshot = BuildSnapshot(_currentLobby);
            if (!snapshot.Succeeded)
            {
                if (snapshot.ErrorCode == MultiplayerErrorCode.RoomDisbanded && previous != null)
                {
                    ApplyDisbandedRoomAndRaiseClosed(_currentLobby, previous, previous.HostId);
                }
                else if (snapshot.ErrorCode == MultiplayerErrorCode.HostLeft && previous != null)
                {
                    Raise(RoomEventType.HostLeft, previous, previous.HostId);
                }

                return;
            }

            PublishHostSeatsIfChanged(_currentLobby, snapshot.Value);
            _currentRoom = snapshot.Value;
            Raise(
                entered ? RoomEventType.MemberJoined : left ? RoomEventType.MemberLeft : RoomEventType.RoomUpdated,
                _currentRoom,
                changed);
        }

        private void OnLobbyDataUpdated(LobbyDataUpdate_t callback)
        {
            // Filter out member-level LobbyDataUpdate_t callbacks (memberId != Nil && memberId != lobbyId)
            // so member data writes (such as ready_v1) never trigger lobby metadata refresh or directory updates.
            bool isMemberDataUpdate = callback.m_ulSteamIDMember != 0 &&
                                      callback.m_ulSteamIDMember != callback.m_ulSteamIDLobby;

            if (!isMemberDataUpdate && callback.m_bSuccess != 0 && callback.m_ulSteamIDLobby != 0)
            {
                LobbyMetadataUpdated?.Invoke(new RoomId(callback.m_ulSteamIDLobby.ToString(CultureInfo.InvariantCulture)));
            }

            if (!_currentLobby.IsValid() || callback.m_ulSteamIDLobby != _currentLobby.m_SteamID)
            {
                return;
            }

            if (isMemberDataUpdate)
            {
                if (callback.m_bSuccess != 0)
                {
                    Raise(RoomEventType.DataChanged, _currentRoom, new PlatformUserId(
                        callback.m_ulSteamIDMember.ToString(CultureInfo.InvariantCulture)));
                }

                return;
            }

            RefreshOperation operation = _refreshOperation;
            if (operation != null && operation.Lobby != _currentLobby)
            {
                operation = null;
            }

            if (callback.m_bSuccess == 0)
            {
                CompleteRefresh(operation, OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.RoomNotFound, "multiplayer.steam.refresh_failed"));
                return;
            }

            OperationResult<RoomSnapshot> snapshot;
            try
            {
                snapshot = BuildSnapshot(_currentLobby);
            }
            catch (Exception exception)
            {
                snapshot = OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.RoomNotFound, "multiplayer.steam.refresh_failed", exception.GetType().Name);
            }

            if (snapshot.Succeeded)
            {
                PublishHostSeatsIfChanged(_currentLobby, snapshot.Value);
                _currentRoom = snapshot.Value;
            }

            CompleteRefresh(operation, snapshot);
            if (snapshot.Succeeded)
            {
                Raise(RoomEventType.DataChanged, snapshot.Value, default);
            }
            else if (snapshot.ErrorCode == MultiplayerErrorCode.RoomDisbanded && _currentRoom != null)
            {
                ApplyDisbandedRoomAndRaiseClosed(_currentLobby, _currentRoom, _currentRoom.HostId);
            }
            else if (snapshot.ErrorCode == MultiplayerErrorCode.HostLeft && _currentRoom != null)
            {
                Raise(RoomEventType.HostLeft, _currentRoom, _currentRoom.HostId);
            }
        }

        private RoomClosedReason ReadCurrentDisbandReason(CSteamID lobby, RoomSnapshot previous)
        {
            if (previous != null &&
                (previous.ClosedReason == RoomClosedReason.HostDisbanded ||
                 previous.ClosedReason == RoomClosedReason.AdminClosed))
            {
                return previous.ClosedReason;
            }

            if (lobby.IsValid())
            {
                try
                {
                    string rawReason = _lobbyApi.GetLobbyData(lobby, Key(SteamRoomMetadata.CloseReasonKeySuffix));
                    if (SteamRoomMetadata.TryReadCloseReason(rawReason, out RoomClosedReason parsed) &&
                        (parsed == RoomClosedReason.HostDisbanded || parsed == RoomClosedReason.AdminClosed))
                    {
                        return parsed;
                    }
                }
                catch (Exception)
                {
                    // Fall back to default handling when lobby metadata cannot be read.
                }
            }

            return RoomClosedReason.None;
        }

        private void ApplyDisbandedRoomAndRaiseClosed(
            CSteamID lobby,
            RoomSnapshot previous,
            PlatformUserId memberId,
            RoomClosedReason? explicitReason = null)
        {
            if (previous == null)
            {
                return;
            }

            RoomClosedReason reason = explicitReason ?? ReadCurrentDisbandReason(lobby, previous);
            if (reason == RoomClosedReason.None)
            {
                reason = RoomClosedReason.HostDisbanded;
            }

            long nextGeneration = previous.SessionGeneration + 1;
            if (lobby.IsValid())
            {
                try
                {
                    string rawGen = _lobbyApi.GetLobbyData(lobby, Key("generation"));
                    if (long.TryParse(rawGen, NumberStyles.None, CultureInfo.InvariantCulture, out long parsedGen) &&
                        parsedGen > previous.SessionGeneration)
                    {
                        nextGeneration = parsedGen;
                    }
                }
                catch (Exception)
                {
                    // Keep incremented generation fallback.
                }
            }

            RoomSnapshot closedSnapshot = previous.WithClosed(reason, nextGeneration, clearRoomCode: true);
            _currentRoom = closedSnapshot;
            Raise(RoomEventType.Closed, closedSnapshot, memberId);
        }

        private OperationResult<RoomSnapshot> BuildSnapshot(CSteamID lobby)
        {
            string Read(string key) => _lobbyApi.GetLobbyData(lobby, key);
            OperationResult<SteamRoomDescriptor> metadata = SteamRoomMetadata.Read(_metadataPrefix, Read);
            if (!metadata.Succeeded)
            {
                return OperationResult<RoomSnapshot>.FromFailure(metadata.Result);
            }

            OperationResult policy = ValidateLobbyMetadata(Read);
            if (!policy.Succeeded)
            {
                return OperationResult<RoomSnapshot>.FromFailure(policy);
            }

            SteamRoomDescriptor descriptor = metadata.Value;
            CSteamID lobbyOwner = _lobbyApi.GetLobbyOwner(lobby);
            if (!lobbyOwner.IsValid() || lobbyOwner.m_SteamID.ToString() != descriptor.HostId.Value)
            {
                if (descriptor.ClosedReason == RoomClosedReason.HostDisbanded ||
                    descriptor.ClosedReason == RoomClosedReason.AdminClosed)
                {
                    return OperationResult<RoomSnapshot>.Failure(
                        MultiplayerErrorCode.RoomDisbanded,
                        "multiplayer.error.room_disbanded");
                }

                return OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.HostLeft,
                    "multiplayer.steam.host_identity_mismatch");
            }

            RoomSnapshot previous = _currentLobby == lobby && _currentRoom?.SessionId == descriptor.SessionId
                ? _currentRoom : null;
            var live = new Dictionary<ulong, PlatformUser>();
            int count = _lobbyApi.GetNumLobbyMembers(lobby);
            for (int i = 0; i < count; i++)
            {
                CSteamID member = _lobbyApi.GetLobbyMemberByIndex(lobby, i);
                if (!member.IsValid() || live.ContainsKey(member.m_SteamID))
                {
                    return OperationResult<RoomSnapshot>.Failure(
                        MultiplayerErrorCode.InvalidState, "multiplayer.steam.invalid_member_list");
                }

                var id = new PlatformUserId(member.m_SteamID.ToString(CultureInfo.InvariantCulture));
                live.Add(member.m_SteamID, new PlatformUser(id, _lobbyApi.GetPersonaName(member)));
            }

            bool isLocalHost = lobbyOwner.m_SteamID == ParseUserId(LocalUser.Id);
            List<RoomMember> members = ProjectSeats(
                live,
                lobbyOwner.m_SteamID,
                previous,
                descriptor.IsJoinable,
                descriptor.PublishedSeats,
                isLocalHost);
            int botCount = 0;
            int graceCount = 0;
            for (int i = 0; i < members.Count; i++)
            {
                if (members[i].IsBot)
                {
                    botCount++;
                }
                else if (members[i].ConnectionPhase == MemberConnectionPhase.Disconnected)
                {
                    graceCount++;
                }
            }

            RoomSnapshotMetadata snapshotMetadata = new RoomSnapshotMetadata(
                descriptor.RoomCode,
                descriptor.ClosedReason,
                previous != null ? previous.Topology : SessionTopology.ListenHost,
                botCount,
                graceCount);
            RoomSnapshot snapshot = new RoomSnapshot(
                new RoomId(lobby.m_SteamID.ToString(CultureInfo.InvariantCulture)),
                descriptor.HostId,
                members,
                _lobbyApi.GetLobbyMemberLimit(lobby),
                descriptor.Visibility,
                descriptor.IsJoinable,
                descriptor.ProductId,
                descriptor.ProtocolVersion,
                descriptor.GameProtocolVersion,
                descriptor.ContentRevision,
                descriptor.BuildVersion,
                descriptor.GameRoomId,
                descriptor.SessionId,
                descriptor.SessionGeneration,
                descriptor.Phase,
                descriptor.HasStarted,
                descriptor.HostId.Value,
                descriptor.PasswordAccess,
                snapshotMetadata);
            return OperationResult<RoomSnapshot>.Success(snapshot);
        }

        private static List<RoomMember> ProjectSeats(
            Dictionary<ulong, PlatformUser> live,
            ulong hostId,
            RoomSnapshot previous,
            bool joinable,
            IReadOnlyDictionary<ulong, int> publishedSeats = null,
            bool isLocalHost = false)
        {
            if (!joinable && previous != null)
            {
                // Every locked update projects live presence onto the last admitted seats.
                // Bot seats have no Steam lobby membership and must keep their SeatKind/BotProfileId/Phase intact.
                var frozen = new List<RoomMember>(previous.Members.Count);
                foreach (RoomMember member in previous.Members)
                {
                    if (member.IsBot)
                    {
                        frozen.Add(member);
                        continue;
                    }

                    frozen.Add(live.TryGetValue(ParseUserId(member.User.Id), out PlatformUser present)
                        ? member.WithUser(present)
                        : member.WithConnectionPhase(MemberConnectionPhase.Disconnected));
                }

                return frozen;
            }

            var seats = new List<RoomMember>(live.Count + (previous != null ? previous.Members.Count : 0));
            var usedSeats = new HashSet<int>();
            var assignedUsers = new HashSet<ulong>();

            MemberConnectionPhase ResolvePriorPhase(PlatformUserId userId)
            {
                if (previous != null)
                {
                    foreach (RoomMember member in previous.Members)
                    {
                        if (member.User.Id == userId)
                            return member.ConnectionPhase;
                    }
                }

                return MemberConnectionPhase.LobbyOnly;
            }

            if (live.TryGetValue(hostId, out PlatformUser hostUser))
            {
                seats.Add(new RoomMember(hostUser, ResolvePriorPhase(hostUser.Id), true, 0));
                usedSeats.Add(0);
                assignedUsers.Add(hostId);
            }

            // Preserve any Bot seats from the previous snapshot (bots are not present in Steam's member list).
            if (previous != null)
            {
                foreach (RoomMember member in previous.Members)
                {
                    if (member.IsBot && member.SeatIndex > 0 && usedSeats.Add(member.SeatIndex))
                    {
                        seats.Add(member);
                    }
                }
            }

            // Host-authoritative seat assignments replicated via Steam lobby metadata guarantee
            // that Host, existing guests, and late-joining guests (with previous == null) converge
            // on the exact same SeatIndex even when smaller SteamIDs join or earlier seats leave.
            // On the Host itself, preserve its own already-seated previous members first so a
            // not-yet-flushed metadata write never regresses locally admitted seats.
            if (isLocalHost && previous != null)
            {
                foreach (RoomMember member in previous.Members)
                {
                    if (member.IsBot)
                    {
                        continue;
                    }

                    ulong id = ParseUserId(member.User.Id);
                    if (id == 0 || id == hostId || assignedUsers.Contains(id) ||
                        !live.TryGetValue(id, out PlatformUser present))
                    {
                        continue;
                    }

                    if (member.SeatIndex > 0 && usedSeats.Add(member.SeatIndex))
                    {
                        seats.Add(member.WithUser(present));
                        assignedUsers.Add(id);
                    }
                }
            }

            if (publishedSeats != null && publishedSeats.Count > 0)
            {
                var orderedPublished = new List<KeyValuePair<ulong, int>>(publishedSeats.Count);
                foreach (KeyValuePair<ulong, int> pair in publishedSeats)
                {
                    orderedPublished.Add(pair);
                }

                orderedPublished.Sort((left, right) =>
                {
                    int seatCmp = left.Value.CompareTo(right.Value);
                    return seatCmp != 0 ? seatCmp : left.Key.CompareTo(right.Key);
                });

                for (int i = 0; i < orderedPublished.Count; i++)
                {
                    ulong id = orderedPublished[i].Key;
                    int seatIndex = orderedPublished[i].Value;
                    if (id == 0 || id == hostId || seatIndex <= 0 || assignedUsers.Contains(id) ||
                        !live.TryGetValue(id, out PlatformUser present))
                    {
                        continue;
                    }

                    if (usedSeats.Add(seatIndex))
                    {
                        seats.Add(new RoomMember(present, ResolvePriorPhase(present.Id), false, seatIndex));
                        assignedUsers.Add(id);
                    }
                }
            }

            // Preserve any locally seated non-host members not yet covered by host metadata.
            if (!isLocalHost && previous != null)
            {
                foreach (RoomMember member in previous.Members)
                {
                    if (member.IsBot)
                    {
                        continue;
                    }

                    ulong id = ParseUserId(member.User.Id);
                    if (id == 0 || id == hostId || assignedUsers.Contains(id) ||
                        !live.TryGetValue(id, out PlatformUser present))
                    {
                        continue;
                    }

                    if (member.SeatIndex > 0 && usedSeats.Add(member.SeatIndex))
                    {
                        seats.Add(member.WithUser(present));
                        assignedUsers.Add(id);
                    }
                }
            }

            var newcomers = new List<ulong>(live.Count);
            foreach (ulong id in live.Keys)
            {
                if (!assignedUsers.Contains(id))
                {
                    newcomers.Add(id);
                }
            }

            newcomers.Sort();
            int nextSeat = 1;
            foreach (ulong id in newcomers)
            {
                while (usedSeats.Contains(nextSeat))
                {
                    nextSeat++;
                }

                PlatformUser user = live[id];
                seats.Add(new RoomMember(user, ResolvePriorPhase(user.Id), false, nextSeat));
                usedSeats.Add(nextSeat);
                assignedUsers.Add(id);
                nextSeat++;
            }

            seats.Sort((left, right) => left.SeatIndex.CompareTo(right.SeatIndex));
            return seats;
        }

        private bool HasCachedLobbyMetadata(CSteamID lobby)
        {
            return !string.IsNullOrEmpty(_lobbyApi.GetLobbyData(lobby, Key("session"))) ||
                   !string.IsNullOrEmpty(_lobbyApi.GetLobbyData(lobby, Key("product")));
        }

        private void PublishHostSeatsIfChanged(CSteamID lobby, RoomSnapshot snapshot)
        {
            if (snapshot == null || !lobby.IsValid() || !snapshot.IsHost(LocalUser.Id))
                return;
            if (_lobbyApi.GetLobbyOwner(lobby).m_SteamID != ParseUserId(LocalUser.Id))
                return;

            string seatsKey = Key(SteamRoomMetadata.SeatsKeySuffix);
            SteamRoomMetadata.TryFormatSeats(snapshot.Members, out string encoded, out _);
            string existing = _lobbyApi.GetLobbyData(lobby, seatsKey) ?? string.Empty;
            if (!string.Equals(existing, encoded, StringComparison.Ordinal))
            {
                try
                {
                    _lobbyApi.SetLobbyData(lobby, seatsKey, encoded);
                }
                catch (Exception)
                {
                    // Best-effort replication; next room sync/publish retries cleanly.
                }
            }
        }

        private static bool IsSubsetOfAdmittedSeats(IReadOnlyList<RoomMember> admitted, IReadOnlyList<RoomMember> proposed)
        {
            if (proposed.Count > admitted.Count)
            {
                return false;
            }

            for (int i = 0; i < proposed.Count; i++)
            {
                RoomMember candidate = proposed[i];
                bool matched = false;
                for (int j = 0; j < admitted.Count; j++)
                {
                    RoomMember existing = admitted[j];
                    if (existing.SeatIndex == candidate.SeatIndex &&
                        existing.User.Id == candidate.User.Id &&
                        existing.IsHost == candidate.IsHost &&
                        existing.SeatKind == candidate.SeatKind)
                    {
                        matched = true;
                        break;
                    }
                }

                if (!matched)
                {
                    return false;
                }
            }

            return true;
        }

        private static bool HasSameSeatsAndPhases(IReadOnlyList<RoomMember> admitted, IReadOnlyList<RoomMember> proposed)
        {
            if (!HasSameSeats(admitted, proposed))
                return false;

            for (int i = 0; i < admitted.Count; i++)
            {
                if (admitted[i].ConnectionPhase != proposed[i].ConnectionPhase)
                    return false;
            }

            return true;
        }

        private static bool HasSameSeats(IReadOnlyList<RoomMember> admitted, IReadOnlyList<RoomMember> proposed)
        {
            if (admitted.Count != proposed.Count)
            {
                return false;
            }

            for (int i = 0; i < admitted.Count; i++)
            {
                if (admitted[i].SeatIndex != proposed[i].SeatIndex || admitted[i].User.Id != proposed[i].User.Id ||
                    admitted[i].IsHost != proposed[i].IsHost || admitted[i].SeatKind != proposed[i].SeatKind)
                {
                    return false;
                }
            }

            return true;
        }

        private void OnJoinRequested(JoinRequest request)
        {
            Action<JoinRequest> handler = JoinRequested;
            if (handler != null)
            {
                handler(request);
            }
        }

        private OperationResult EnsureAvailable()
        {
            if (!_runtime.IsAvailable)
            {
                OperationResult initialized = _runtime.EnsureInitialized();
                if (!initialized.Succeeded)
                {
                    return initialized;
                }
            }

            return OperationResult.Success();
        }

        private bool HasPendingOperation()
        {
            return _searchOperation != null || _codeSearchOperation != null || _createOperation != null ||
                   _joinOperation != null || _refreshOperation != null;
        }

        /// <summary>Optional game-owned admission fields. Called before the platform join and when a snapshot is read.</summary>
        protected virtual OperationResult ValidateLobbyMetadata(Func<string, string> readValue) =>
            OperationResult.Success();

        /// <summary>Read cached lobby fields on the same platform API used for browsing and invitations.</summary>
        protected OperationResult<T> ReadLobbyMetadata<T>(RoomId roomId, Func<Func<string, string>, OperationResult<T>> read)
        {
            ThrowIfDisposed();
            if (!TryParseLobby(roomId, out CSteamID lobby))
            {
                return OperationResult<T>.Failure(
                    MultiplayerErrorCode.InvalidArgument, "multiplayer.steam.room_id_invalid", roomId.Value);
            }

            OperationResult available = EnsureAvailable();
            return available.Succeeded
                ? read(key => _lobbyApi.GetLobbyData(lobby, key))
                : OperationResult<T>.FromFailure(available);
        }

        private static bool TryParseLobby(RoomId roomId, out CSteamID lobby)
        {
            lobby = CSteamID.Nil;
            if (roomId.IsEmpty || !ulong.TryParse(roomId.Value, NumberStyles.None,
                CultureInfo.InvariantCulture, out ulong value))
            {
                return false;
            }

            lobby = new CSteamID(value);
            return lobby.IsValid();
        }

        private string Key(string suffix)
        {
            return _metadataPrefix + suffix;
        }

        private void Raise(RoomEventType type, RoomSnapshot snapshot, PlatformUserId memberId)
        {
            Action<PlatformRoomEvent> handler = RoomEvent;
            if (handler != null && snapshot != null)
            {
                handler(new PlatformRoomEvent(
                    type,
                    snapshot.Id,
                    snapshot.SessionGeneration,
                    snapshot,
                    memberId));
            }
        }

        private OperationResult<RoomSnapshot> CancelledRoom()
        {
            return OperationResult<RoomSnapshot>.Failure(
                MultiplayerErrorCode.Cancelled,
                "multiplayer.error.cancelled");
        }

        private static ELobbyType ToLobbyType(RoomVisibility visibility)
        {
            if (visibility == RoomVisibility.Public)
            {
                return ELobbyType.k_ELobbyTypePublic;
            }

            return visibility == RoomVisibility.FriendsOnly
                ? ELobbyType.k_ELobbyTypeFriendsOnly
                : ELobbyType.k_ELobbyTypePrivate;
        }

        private static string ToMetadataState(SessionPhase phase)
        {
            if (phase == SessionPhase.Connecting || phase == SessionPhase.Synchronizing)
            {
                return "connecting";
            }

            if (phase == SessionPhase.Ready)
            {
                return "ready";
            }

            if (phase == SessionPhase.Starting)
            {
                return "starting";
            }

            if (phase == SessionPhase.InGame)
            {
                return "ingame";
            }

            return phase == SessionPhase.Recovery || phase == SessionPhase.Failed
                ? "closed"
                : "waiting";
        }

        private static ulong ParseUserId(PlatformUserId userId)
        {
            ulong value;
            return ulong.TryParse(userId.Value, out value) ? value : 0;
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(SteamRoomService));
            }
        }
    }
}
#endif
