using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.Multiplayer.Local
{
    public sealed class LocalDevelopmentRoomService :
        IPlatformRoomService,
        IRoomStatePublisher,
        IRemoteConnectionAuthorizer,
        IRoomDirectory,
        IRoomCodeDirectory,
        IBotSeatController,
        IRoomModerationService
    {
        private const int DefaultMaxCodeCollisionAttempts = 16;

        private readonly LocalDevelopmentRoomOptions _options;
        private readonly ILocalRoomDirectoryStore _directoryStore;
        private readonly IRoomLatencyEstimator _latencyEstimator;
        private readonly BuildMatchPolicy _buildMatchPolicy;
        private readonly long _directoryEntryTtlMs;
        private readonly Func<long> _utcNowUnixMs;
        private readonly Func<string> _roomCodeGenerator;

        private readonly List<RoomMember> _members = new List<RoomMember>();
        private readonly Dictionary<int, ulong> _seatOccupancyGenerations = new Dictionary<int, ulong>();
        private readonly HashSet<string> _kickedUsers = new HashSet<string>(StringComparer.Ordinal);

        private INetworkConnectionDriver _driver;
        private RoomSnapshot _currentRoom;
        private ushort _currentPort;
        private long _roomCreatedAtUnixMs;
        private uint _stateEpoch = 1u;
        private ulong _occupancyGeneration;
        private bool _joinedViaDirectoryStore;
        private bool _disposed;

        public LocalDevelopmentRoomService(LocalDevelopmentRoomOptions options)
            : this(options, null, null, BuildMatchPolicy.Exact, null, null, null)
        {
        }

        public LocalDevelopmentRoomService(
            LocalDevelopmentRoomOptions options,
            ILocalRoomDirectoryStore directoryStore,
            IRoomLatencyEstimator latencyEstimator = null,
            BuildMatchPolicy buildMatchPolicy = BuildMatchPolicy.Exact,
            TimeSpan? directoryEntryTtl = null,
            Func<long> utcNowUnixMsProvider = null,
            Func<string> roomCodeGenerator = null)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _directoryStore = directoryStore;
            _latencyEstimator = latencyEstimator;
            _buildMatchPolicy = buildMatchPolicy;
            if (directoryEntryTtl.HasValue && directoryEntryTtl.Value <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(directoryEntryTtl));
            }

            _directoryEntryTtlMs = directoryEntryTtl.HasValue ? (long)directoryEntryTtl.Value.TotalMilliseconds : 0L;
            _utcNowUnixMs = utcNowUnixMsProvider ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            _roomCodeGenerator = roomCodeGenerator ?? (() => RoomCodeUtility.Generate(RoomCodeUtility.DefaultLength));
        }

        public bool IsAvailable => !_disposed && _options.Validate().Succeeded;
        public string UnavailableReasonKey => IsAvailable ? string.Empty : "multiplayer.local.unavailable";
        public PlatformUser LocalUser => _options.LocalUser;
        public RoomSnapshot CurrentRoom => _currentRoom;
        public uint CurrentStateEpoch => _stateEpoch;
        public ushort CurrentPort => _currentPort;
        public string CurrentConnectionEndpoint =>
            _currentRoom == null
                ? string.Empty
                : (_currentPort > 0
                    ? _currentRoom.ConnectionAddress + ":" + _currentPort.ToString(CultureInfo.InvariantCulture)
                    : _currentRoom.ConnectionAddress);

        public event Action<PlatformRoomEvent> RoomEvent;
        public event Action<JoinRequest> JoinRequested;

        public bool TryGetSeatOccupancyGeneration(int seatIndex, out ulong occupancyGeneration)
        {
            ThrowIfDisposed();
            return _seatOccupancyGenerations.TryGetValue(seatIndex, out occupancyGeneration);
        }

        public void AttachConnectionDriver(INetworkConnectionDriver driver)
        {
            ThrowIfDisposed();
            if (ReferenceEquals(_driver, driver))
            {
                return;
            }

            if (_driver != null)
            {
                _driver.ConnectionEvent -= OnConnectionEvent;
            }

            _driver = driver;
            if (_driver != null)
            {
                _driver.ConnectionEvent += OnConnectionEvent;
            }
        }

        public Task<OperationResult<RoomSnapshot>> CreateAsync(
            RoomCreateOptions options,
            CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromResult(CancelledRoom());
            }

            if (_options.Role != LocalMultiplayerRole.Host)
            {
                return Task.FromResult(OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.InvalidState,
                    "multiplayer.local.create_requires_host_role"));
            }

            OperationResult availability = _options.Validate();
            if (!availability.Succeeded)
            {
                return Task.FromResult(OperationResult<RoomSnapshot>.FromFailure(availability));
            }

            if (options.MaxMembers < 1)
            {
                return Task.FromResult(OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.InvalidArgument,
                    "multiplayer.local.room_descriptor_invalid"));
            }

            _members.Clear();
            _seatOccupancyGenerations.Clear();
            _kickedUsers.Clear();
            _joinedViaDirectoryStore = false;
            _stateEpoch = 1u;
            _currentPort = _options.Port;
            _roomCreatedAtUnixMs = _utcNowUnixMs();

            bool isDedicated = _options.Topology == SessionTopology.DedicatedServer;
            if (!isDedicated)
            {
                _members.Add(new RoomMember(
                    _options.LocalUser,
                    MemberConnectionPhase.LobbyOnly,
                    true,
                    0,
                    RoomSeatKind.Human,
                    string.Empty));
                _seatOccupancyGenerations[0] = NextOccupancyGeneration();
            }

            string roomCode;
            if (!string.IsNullOrEmpty(_options.RoomCode))
            {
                if (!RoomCodeUtility.TryNormalize(_options.RoomCode, out roomCode))
                {
                    return Task.FromResult(OperationResult<RoomSnapshot>.Failure(
                        MultiplayerErrorCode.InvalidConfiguration,
                        "multiplayer.local.room_code_invalid",
                        _options.RoomCode));
                }
            }
            else
            {
                roomCode = _roomCodeGenerator();
                if (!string.IsNullOrEmpty(roomCode) && RoomCodeUtility.TryNormalize(roomCode, out string norm))
                {
                    roomCode = norm;
                }
            }

            RoomSnapshotMetadata initialMetadata = new RoomSnapshotMetadata(
                roomCode,
                RoomClosedReason.None,
                _options.Topology,
                0,
                0);
            RoomSnapshot candidate = CreateSnapshot(
                _options.RoomId,
                isDedicated ? default(PlatformUserId) : _options.HostUser.Id,
                options.MaxMembers,
                options.Visibility,
                true,
                options.ProtocolVersion,
                options.Compatibility,
                _options.SessionId,
                _options.SessionGeneration,
                _options.Address,
                options.Policy.PasswordAccess,
                initialMetadata);

            if (_directoryStore != null)
            {
                OperationResult<LocalDirectoryRoomEntry> published = PublishNewRoomToDirectory(
                    candidate,
                    !string.IsNullOrEmpty(_options.RoomCode));
                if (!published.Succeeded)
                {
                    _members.Clear();
                    _seatOccupancyGenerations.Clear();
                    return Task.FromResult(OperationResult<RoomSnapshot>.FromFailure(published.Result));
                }

                candidate = candidate.WithRoomCode(published.Value.RoomCode);
            }

            _currentRoom = candidate;
            Raise(RoomEventType.RoomUpdated, default(PlatformUserId));
            return Task.FromResult(OperationResult<RoomSnapshot>.Success(_currentRoom));
        }

        public Task<OperationResult<RoomSnapshot>> JoinAsync(
            RoomId roomId,
            CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromResult(CancelledRoom());
            }

            if (_options.Role != LocalMultiplayerRole.Client)
            {
                return Task.FromResult(OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.InvalidState,
                    "multiplayer.local.join_requires_client_role"));
            }

            OperationResult availability = _options.Validate();
            if (!availability.Succeeded)
            {
                return Task.FromResult(OperationResult<RoomSnapshot>.FromFailure(availability));
            }

            if (_directoryStore != null && _directoryStore.TryFindByRoomId(roomId, out LocalDirectoryRoomEntry discovered))
            {
                if (discovered.IsClosed)
                {
                    bool disbanded = discovered.ClosedReason == RoomClosedReason.HostDisbanded ||
                                     discovered.ClosedReason == RoomClosedReason.AdminClosed;
                    return Task.FromResult(OperationResult<RoomSnapshot>.Failure(
                        disbanded ? MultiplayerErrorCode.RoomDisbanded : MultiplayerErrorCode.HostLeft,
                        disbanded ? "multiplayer.error.room_disbanded" : "multiplayer.error.host_left"));
                }

                if (!discovered.IsJoinable)
                {
                    return Task.FromResult(OperationResult<RoomSnapshot>.Failure(
                        MultiplayerErrorCode.RoomStarted,
                        "multiplayer.error.room_not_joinable"));
                }

                if (discovered.MemberCount >= discovered.MaxMembers)
                {
                    return Task.FromResult(OperationResult<RoomSnapshot>.Failure(
                        MultiplayerErrorCode.RoomFull,
                        "multiplayer.local.room_full"));
                }

                _members.Clear();
                _seatOccupancyGenerations.Clear();
                _kickedUsers.Clear();
                _stateEpoch = 1u;
                _currentPort = discovered.Port;
                _roomCreatedAtUnixMs = discovered.CreatedAtUnixMs;

                int nextSeat = 0;
                if (discovered.Topology != SessionTopology.DedicatedServer && !discovered.Host.Id.IsEmpty)
                {
                    _members.Add(new RoomMember(
                        discovered.Host,
                        MemberConnectionPhase.LobbyOnly,
                        true,
                        0,
                        RoomSeatKind.Human,
                        string.Empty));
                    _seatOccupancyGenerations[0] = NextOccupancyGeneration();
                    nextSeat = 1;
                }

                if (_options.LocalUser.Id != discovered.Host.Id)
                {
                    _members.Add(new RoomMember(
                        _options.LocalUser,
                        MemberConnectionPhase.LobbyOnly,
                        false,
                        nextSeat,
                        RoomSeatKind.Human,
                        string.Empty));
                    _seatOccupancyGenerations[nextSeat] = NextOccupancyGeneration();
                }

                RoomSnapshotMetadata discoveredMetadata = new RoomSnapshotMetadata(
                    discovered.RoomCode,
                    discovered.ClosedReason,
                    discovered.Topology,
                    discovered.BotCount,
                    0);
                string resolvedAddress = _options.AllowDynamicRoomDiscovery && discovered.Port > 0
                    ? discovered.ConnectionEndpoint
                    : discovered.Address;
                _currentRoom = CreateSnapshot(
                    discovered.RoomId,
                    discovered.Topology == SessionTopology.DedicatedServer ? default(PlatformUserId) : discovered.Host.Id,
                    discovered.MaxMembers,
                    discovered.Visibility,
                    discovered.IsJoinable,
                    discovered.ProtocolVersion,
                    discovered.Compatibility,
                    discovered.SessionId,
                    discovered.SessionGeneration,
                    resolvedAddress,
                    discovered.PasswordAccess,
                    discoveredMetadata);
                _joinedViaDirectoryStore = true;
                Raise(RoomEventType.RoomUpdated, default(PlatformUserId));
                return Task.FromResult(OperationResult<RoomSnapshot>.Success(_currentRoom));
            }

            if (_options.AllowDynamicRoomDiscovery || roomId != _options.RoomId)
            {
                return Task.FromResult(OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.RoomNotFound,
                    "multiplayer.local.room_not_found",
                    roomId.Value));
            }

            _members.Clear();
            _seatOccupancyGenerations.Clear();
            _kickedUsers.Clear();
            _joinedViaDirectoryStore = false;
            _stateEpoch = 1u;
            _currentPort = _options.Port;
            _roomCreatedAtUnixMs = _utcNowUnixMs();

            _members.Add(new RoomMember(_options.HostUser, MemberConnectionPhase.LobbyOnly, true, 0));
            _seatOccupancyGenerations[0] = NextOccupancyGeneration();
            if (_options.LocalUser.Id != _options.HostUser.Id)
            {
                _members.Add(new RoomMember(_options.LocalUser, MemberConnectionPhase.LobbyOnly, false, 1));
                _seatOccupancyGenerations[1] = NextOccupancyGeneration();
            }

            RoomSnapshotMetadata metadata = new RoomSnapshotMetadata(
                _options.RoomCode,
                RoomClosedReason.None,
                _options.Topology,
                0,
                0);
            _currentRoom = CreateSnapshot(
                _options.RoomId,
                _options.HostUser.Id,
                _options.MaxMembers,
                _options.Visibility,
                true,
                _options.ProtocolVersion,
                _options.Compatibility,
                _options.SessionId,
                _options.SessionGeneration,
                _options.Address,
                default(RoomPasswordAccess),
                metadata);
            Raise(RoomEventType.RoomUpdated, default(PlatformUserId));
            return Task.FromResult(OperationResult<RoomSnapshot>.Success(_currentRoom));
        }

        public Task<OperationResult> LeaveAsync(CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult.Failure(
                    MultiplayerErrorCode.Cancelled,
                    "multiplayer.error.cancelled"));
            }

            RoomSnapshot previous = _currentRoom;
            bool wasAuthority = previous != null && IsCurrentAuthority(previous);
            _currentRoom = null;
            _currentPort = 0;
            _joinedViaDirectoryStore = false;
            _members.Clear();
            _seatOccupancyGenerations.Clear();
            _kickedUsers.Clear();

            if (previous != null)
            {
                if (wasAuthority && _directoryStore != null)
                {
                    _directoryStore.Remove(previous.Id);
                }

                Action<PlatformRoomEvent> handler = RoomEvent;
                if (handler != null)
                {
                    handler(new PlatformRoomEvent(
                        RoomEventType.Closed,
                        previous.Id,
                        previous.SessionGeneration,
                        null,
                        default(PlatformUserId)));
                }
            }

            return Task.FromResult(OperationResult.Success());
        }

        public OperationResult OpenInviteOverlay()
        {
            ThrowIfDisposed();
            return OperationResult.Failure(
                MultiplayerErrorCode.PlatformUnavailable,
                "multiplayer.local.invite_overlay_unavailable");
        }

        public Task<OperationResult<RoomSnapshot>> RefreshAsync(CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromResult(CancelledRoom());
            }

            if (_currentRoom == null)
            {
                return Task.FromResult(OperationResult<RoomSnapshot>.Failure(
                    MultiplayerErrorCode.RoomNotFound,
                    "multiplayer.local.no_current_room"));
            }

            if (_directoryStore != null && !IsCurrentAuthority(_currentRoom))
            {
                if (_directoryStore.TryFindByRoomId(_currentRoom.Id, out LocalDirectoryRoomEntry latest))
                {
                    if (latest.IsClosed)
                    {
                        _currentRoom = _currentRoom.WithClosed(
                            latest.ClosedReason == RoomClosedReason.None
                                ? RoomClosedReason.HostLeft
                                : latest.ClosedReason,
                            latest.SessionGeneration,
                            clearRoomCode: true);
                    }
                    else
                    {
                        RoomSnapshotMetadata updatedMeta = new RoomSnapshotMetadata(
                            latest.RoomCode,
                            latest.ClosedReason,
                            latest.Topology,
                            latest.BotCount,
                            _currentRoom.Metadata.GraceReservedCount);
                        _currentRoom = new RoomSnapshot(
                            _currentRoom.Id,
                            _currentRoom.HostId,
                            _members,
                            latest.MaxMembers,
                            latest.Visibility,
                            latest.IsJoinable,
                            latest.Compatibility.ProductId,
                            latest.ProtocolVersion,
                            latest.Compatibility.GameProtocolVersion,
                            latest.Compatibility.ContentRevision,
                            latest.Compatibility.BuildVersion,
                            latest.Compatibility.GameRoomId,
                            latest.SessionId,
                            latest.SessionGeneration,
                            _currentRoom.Phase,
                            _currentRoom.HasStarted,
                            _currentRoom.ConnectionAddress,
                            latest.PasswordAccess,
                            updatedMeta);
                    }
                }
                else if (_joinedViaDirectoryStore)
                {
                    return Task.FromResult(OperationResult<RoomSnapshot>.Failure(
                        MultiplayerErrorCode.HostLeft,
                        "multiplayer.error.host_left"));
                }
            }

            return Task.FromResult(OperationResult<RoomSnapshot>.Success(_currentRoom));
        }

        public async Task<OperationResult<IReadOnlyList<RoomListing>>> FindPublicRoomsAsync(
            CompatibilityDescriptor compatibility,
            string protocolVersion,
            IReadOnlyDictionary<string, string> filters,
            CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            if (cancellationToken.IsCancellationRequested)
            {
                return OperationResult<IReadOnlyList<RoomListing>>.Failure(
                    MultiplayerErrorCode.Cancelled,
                    "multiplayer.error.cancelled");
            }

            OperationResult descriptorValidation = CompatibilityValidator.ValidateDescriptor(compatibility, protocolVersion);
            if (!descriptorValidation.Succeeded)
            {
                return OperationResult<IReadOnlyList<RoomListing>>.FromFailure(descriptorValidation);
            }

            List<LocalDirectoryRoomEntry> candidates = new List<LocalDirectoryRoomEntry>();
            if (_directoryStore != null)
            {
                _directoryStore.PruneExpired();
                IReadOnlyList<LocalDirectoryRoomEntry> publicEntries = _directoryStore.ListPublic();
                for (int i = 0; i < publicEntries.Count; i++)
                {
                    candidates.Add(publicEntries[i]);
                }
            }
            else if (_currentRoom != null &&
                     _currentRoom.Visibility == RoomVisibility.Public &&
                     _currentRoom.IsJoinable &&
                     !_currentRoom.IsClosed)
            {
                candidates.Add(BuildDirectoryEntry(_currentRoom));
            }

            List<RoomListing> results = new List<RoomListing>(candidates.Count);
            for (int i = 0; i < candidates.Count; i++)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return OperationResult<IReadOnlyList<RoomListing>>.Failure(
                        MultiplayerErrorCode.Cancelled,
                        "multiplayer.error.cancelled");
                }

                LocalDirectoryRoomEntry entry = candidates[i];
                if (entry.IsClosed || !entry.IsJoinable || entry.Visibility != RoomVisibility.Public)
                {
                    continue;
                }

                if (entry.MemberCount >= entry.MaxMembers)
                {
                    continue;
                }

                if (!IsCompatible(entry, compatibility, protocolVersion, _buildMatchPolicy))
                {
                    continue;
                }

                RoomLatencyEstimate latency = await ResolveLatencyAsync(entry, cancellationToken).ConfigureAwait(false);
                results.Add(entry.ToRoomListing(latency));
            }

            return OperationResult<IReadOnlyList<RoomListing>>.Success(results.AsReadOnly());
        }

        public async Task<OperationResult<RoomCodeLookupResult>> FindRoomByCodeAsync(
            string roomCode,
            CompatibilityDescriptor compatibility,
            string protocolVersion,
            CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            if (cancellationToken.IsCancellationRequested)
            {
                return OperationResult<RoomCodeLookupResult>.Failure(
                    MultiplayerErrorCode.Cancelled,
                    "multiplayer.error.cancelled");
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
                    "multiplayer.local.room_code_invalid",
                    roomCode ?? string.Empty);
            }

            List<LocalDirectoryRoomEntry> matchedEntries = new List<LocalDirectoryRoomEntry>();
            if (_directoryStore is ILocalRoomMultiCodeDirectoryStore multiStore)
            {
                IReadOnlyList<LocalDirectoryRoomEntry> all = multiStore.FindAllByCode(normalizedCode);
                if (all != null)
                {
                    for (int i = 0; i < all.Count; i++)
                    {
                        matchedEntries.Add(all[i]);
                    }
                }
            }
            else if (_directoryStore != null)
            {
                if (_directoryStore.TryFindByCode(normalizedCode, out LocalDirectoryRoomEntry single))
                {
                    matchedEntries.Add(single);
                }
            }
            else if (_currentRoom != null &&
                     string.Equals(_currentRoom.RoomCode, normalizedCode, StringComparison.Ordinal))
            {
                matchedEntries.Add(BuildDirectoryEntry(_currentRoom));
            }

            if (matchedEntries.Count == 0)
            {
                return OperationResult<RoomCodeLookupResult>.Success(
                    RoomCodeLookupResult.NotFound(normalizedCode));
            }

            List<(LocalDirectoryRoomEntry Entry, RoomListing Listing)> joinable =
                new List<(LocalDirectoryRoomEntry, RoomListing)>();
            List<RoomListing> full = new List<RoomListing>();
            List<RoomListing> incompatible = new List<RoomListing>();
            List<RoomListing> closed = new List<RoomListing>();

            for (int i = 0; i < matchedEntries.Count; i++)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return OperationResult<RoomCodeLookupResult>.Failure(
                        MultiplayerErrorCode.Cancelled,
                        "multiplayer.error.cancelled");
                }

                LocalDirectoryRoomEntry entry = matchedEntries[i];
                RoomLatencyEstimate latency = await ResolveLatencyAsync(entry, cancellationToken).ConfigureAwait(false);
                RoomListing listing = entry.ToRoomListing(latency);

                if (entry.IsClosed)
                {
                    closed.Add(listing);
                    continue;
                }

                if (!IsCompatible(entry, compatibility, protocolVersion, _buildMatchPolicy))
                {
                    incompatible.Add(listing);
                    continue;
                }

                if (entry.MemberCount >= entry.MaxMembers)
                {
                    full.Add(listing);
                    continue;
                }

                if (!entry.IsJoinable)
                {
                    closed.Add(listing);
                    continue;
                }

                joinable.Add((entry, listing));
            }

            if (joinable.Count == 1)
            {
                return OperationResult<RoomCodeLookupResult>.Success(
                    RoomCodeLookupResult.Found(
                        normalizedCode,
                        joinable[0].Listing,
                        joinable[0].Entry.ConnectionEndpoint));
            }

            if (joinable.Count > 1)
            {
                List<RoomListing> listings = new List<RoomListing>(joinable.Count);
                for (int i = 0; i < joinable.Count; i++)
                {
                    listings.Add(joinable[i].Listing);
                }

                return OperationResult<RoomCodeLookupResult>.Success(
                    RoomCodeLookupResult.Ambiguous(normalizedCode, listings.AsReadOnly()));
            }

            if (full.Count == 1)
            {
                return OperationResult<RoomCodeLookupResult>.Success(
                    RoomCodeLookupResult.FailureStatus(RoomCodeLookupStatus.RoomFull, normalizedCode, full[0]));
            }

            if (full.Count > 1)
            {
                return OperationResult<RoomCodeLookupResult>.Success(
                    RoomCodeLookupResult.Ambiguous(normalizedCode, full.AsReadOnly()));
            }

            if (incompatible.Count > 0)
            {
                return OperationResult<RoomCodeLookupResult>.Success(
                    RoomCodeLookupResult.FailureStatus(RoomCodeLookupStatus.Incompatible, normalizedCode, incompatible[0]));
            }

            if (closed.Count > 0)
            {
                return OperationResult<RoomCodeLookupResult>.Success(
                    RoomCodeLookupResult.FailureStatus(RoomCodeLookupStatus.RoomClosed, normalizedCode, closed[0]));
            }

            return OperationResult<RoomCodeLookupResult>.Success(
                RoomCodeLookupResult.NotFound(normalizedCode));
        }

        public OperationResult PublishRoomState(RoomSnapshot room)
        {
            ThrowIfDisposed();
            if (room == null || _currentRoom == null || room.Id != _currentRoom.Id ||
                !IsCurrentAuthority(_currentRoom))
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.InvalidState,
                    "multiplayer.local.state_update_requires_host");
            }

            if (room.MaxMembers < room.Members.Count)
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.InvalidState,
                    "multiplayer.local.max_members_below_occupied");
            }

            Dictionary<int, PlatformUserId> previousOwners = new Dictionary<int, PlatformUserId>(_members.Count);
            for (int i = 0; i < _members.Count; i++)
            {
                previousOwners[_members[i].SeatIndex] = _members[i].User.Id;
            }

            _members.Clear();
            HashSet<int> activeSeats = new HashSet<int>();
            for (int i = 0; i < room.Members.Count; i++)
            {
                RoomMember member = room.Members[i];
                _members.Add(member);
                activeSeats.Add(member.SeatIndex);
                if (!previousOwners.TryGetValue(member.SeatIndex, out PlatformUserId priorOwner) ||
                    priorOwner != member.User.Id ||
                    !_seatOccupancyGenerations.ContainsKey(member.SeatIndex))
                {
                    _seatOccupancyGenerations[member.SeatIndex] = NextOccupancyGeneration();
                }
            }

            List<int> staleSeats = null;
            foreach (int seatIndex in _seatOccupancyGenerations.Keys)
            {
                if (!activeSeats.Contains(seatIndex))
                {
                    if (staleSeats == null)
                    {
                        staleSeats = new List<int>();
                    }

                    staleSeats.Add(seatIndex);
                }
            }

            if (staleSeats != null)
            {
                for (int i = 0; i < staleSeats.Count; i++)
                {
                    _seatOccupancyGenerations.Remove(staleSeats[i]);
                }
            }

            _currentRoom = room;
            SyncDirectoryStoreIfAuthority();
            return OperationResult.Success();
        }

        /// <summary>
        /// Updates room capacity while enforcing the mid-lobby MaxMembers clamp guard so MaxMembers
        /// can never shrink below occupied human + bot + grace seats or active seat indices.
        /// </summary>
        public OperationResult<int> SetMaxMembers(int requestedMaxMembers)
        {
            ThrowIfDisposed();
            if (_currentRoom == null || !IsCurrentAuthority(_currentRoom))
            {
                return OperationResult<int>.Failure(
                    MultiplayerErrorCode.InvalidState,
                    "multiplayer.local.state_update_requires_host");
            }

            if (_currentRoom.IsClosed || _currentRoom.HasStarted)
            {
                return OperationResult<int>.Failure(
                    MultiplayerErrorCode.InvalidState,
                    "multiplayer.local.room_not_modifiable");
            }

            if (requestedMaxMembers < 1)
            {
                return OperationResult<int>.Failure(
                    MultiplayerErrorCode.InvalidArgument,
                    "multiplayer.local.room_descriptor_invalid");
            }

            int minimumAllowed = ComputeMinimumAllowedMaxMembers();
            int effectiveMaxMembers = requestedMaxMembers < minimumAllowed ? minimumAllowed : requestedMaxMembers;

            RoomSnapshot room = _currentRoom;
            _currentRoom = new RoomSnapshot(
                room.Id,
                room.HostId,
                _members,
                effectiveMaxMembers,
                room.Visibility,
                room.IsJoinable,
                room.ProductId,
                room.ProtocolVersion,
                room.GameProtocolVersion,
                room.ContentRevision,
                room.BuildVersion,
                room.GameRoomId,
                room.SessionId,
                room.SessionGeneration,
                room.Phase,
                room.HasStarted,
                room.ConnectionAddress,
                room.PasswordAccess,
                BuildUpdatedMetadata(room.Metadata));
            SyncDirectoryStoreIfAuthority();
            Raise(RoomEventType.RoomUpdated, default(PlatformUserId));
            return OperationResult<int>.Success(effectiveMaxMembers);
        }

        public Task<OperationResult<RoomMember>> AddBotSeatAsync(
            string botProfileId,
            string displayName,
            int requestedSeatIndex,
            CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult<RoomMember>.Failure(
                    MultiplayerErrorCode.Cancelled,
                    "multiplayer.error.cancelled"));
            }

            if (_currentRoom == null || !IsCurrentAuthority(_currentRoom))
            {
                return Task.FromResult(OperationResult<RoomMember>.Failure(
                    MultiplayerErrorCode.ModerationDenied,
                    "multiplayer.local.state_update_requires_host"));
            }

            if (_currentRoom.IsClosed)
            {
                return Task.FromResult(OperationResult<RoomMember>.Failure(
                    MultiplayerErrorCode.RoomDisbanded,
                    "multiplayer.error.room_disbanded"));
            }

            if (_currentRoom.HasStarted)
            {
                return Task.FromResult(OperationResult<RoomMember>.Failure(
                    MultiplayerErrorCode.RoomStarted,
                    "multiplayer.local.room_not_modifiable"));
            }

            string trimmedProfile = botProfileId == null ? string.Empty : botProfileId.Trim();
            if (string.IsNullOrWhiteSpace(trimmedProfile))
            {
                return Task.FromResult(OperationResult<RoomMember>.Failure(
                    MultiplayerErrorCode.InvalidArgument,
                    "multiplayer.local.bot_profile_invalid"));
            }

            if (_members.Count >= _currentRoom.MaxMembers)
            {
                return Task.FromResult(OperationResult<RoomMember>.Failure(
                    MultiplayerErrorCode.RoomFull,
                    "multiplayer.local.room_full"));
            }

            int targetSeat = requestedSeatIndex;
            if (targetSeat >= 0)
            {
                if (targetSeat >= _currentRoom.MaxMembers)
                {
                    return Task.FromResult(OperationResult<RoomMember>.Failure(
                        MultiplayerErrorCode.InvalidArgument,
                        "multiplayer.local.seat_out_of_range"));
                }

                if (FindMemberBySeat(targetSeat) >= 0)
                {
                    return Task.FromResult(OperationResult<RoomMember>.Failure(
                        MultiplayerErrorCode.SeatClaimed,
                        "multiplayer.local.seat_occupied"));
                }
            }
            else
            {
                targetSeat = FindFirstOpenSeat(_currentRoom.MaxMembers);
                if (targetSeat < 0)
                {
                    return Task.FromResult(OperationResult<RoomMember>.Failure(
                        MultiplayerErrorCode.RoomFull,
                        "multiplayer.local.room_full"));
                }
            }

            ulong occGen = NextOccupancyGeneration();
            string botId = "bot:" +
                targetSeat.ToString(CultureInfo.InvariantCulture) + ":" +
                trimmedProfile + ":" +
                occGen.ToString(CultureInfo.InvariantCulture);
            string resolvedName = string.IsNullOrWhiteSpace(displayName) ? trimmedProfile : displayName.Trim();
            RoomMember botMember = new RoomMember(
                new PlatformUser(new PlatformUserId(botId), resolvedName),
                MemberConnectionPhase.Ready,
                false,
                targetSeat,
                RoomSeatKind.Bot,
                trimmedProfile);

            _members.Add(botMember);
            _members.Sort((left, right) => left.SeatIndex.CompareTo(right.SeatIndex));
            _seatOccupancyGenerations[targetSeat] = occGen;

            RebuildSnapshot();
            SyncDirectoryStoreIfAuthority();
            Raise(RoomEventType.MemberJoined, botMember.User.Id);
            return Task.FromResult(OperationResult<RoomMember>.Success(botMember));
        }

        public Task<OperationResult> RemoveBotSeatAsync(
            int seatIndex,
            ulong expectedOccupancyGeneration,
            CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult.Failure(
                    MultiplayerErrorCode.Cancelled,
                    "multiplayer.error.cancelled"));
            }

            if (_currentRoom == null || !IsCurrentAuthority(_currentRoom))
            {
                return Task.FromResult(OperationResult.Failure(
                    MultiplayerErrorCode.ModerationDenied,
                    "multiplayer.local.state_update_requires_host"));
            }

            if (_currentRoom.IsClosed)
            {
                return Task.FromResult(OperationResult.Failure(
                    MultiplayerErrorCode.RoomDisbanded,
                    "multiplayer.error.room_disbanded"));
            }

            int index = FindMemberBySeat(seatIndex);
            if (index < 0)
            {
                return Task.FromResult(OperationResult.Failure(
                    MultiplayerErrorCode.InvalidArgument,
                    "multiplayer.local.seat_not_found"));
            }

            RoomMember member = _members[index];
            if (!member.IsBot)
            {
                return Task.FromResult(OperationResult.Failure(
                    MultiplayerErrorCode.InvalidState,
                    "multiplayer.local.seat_not_bot"));
            }

            if (expectedOccupancyGeneration == 0ul ||
                !_seatOccupancyGenerations.TryGetValue(seatIndex, out ulong currentOccGen) ||
                currentOccGen != expectedOccupancyGeneration)
            {
                return Task.FromResult(OperationResult.Failure(
                    MultiplayerErrorCode.StaleOperation,
                    "multiplayer.moderation.occupancy_mismatch"));
            }

            _members.RemoveAt(index);
            _seatOccupancyGenerations.Remove(seatIndex);
            NextOccupancyGeneration();

            RebuildSnapshot();
            SyncDirectoryStoreIfAuthority();
            Raise(RoomEventType.MemberLeft, member.User.Id);
            return Task.FromResult(OperationResult.Success());
        }

        public Task<OperationResult<ModerationKickOutcome>> KickSeatAsync(
            KickTargetDescriptor target,
            string reasonKey,
            CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult<ModerationKickOutcome>.Failure(
                    MultiplayerErrorCode.Cancelled,
                    "multiplayer.error.cancelled"));
            }

            if (_currentRoom == null || !IsCurrentAuthority(_currentRoom))
            {
                return Task.FromResult(OperationResult<ModerationKickOutcome>.Failure(
                    MultiplayerErrorCode.ModerationDenied,
                    "multiplayer.moderation.unauthorized_actor"));
            }

            if (_currentRoom.IsClosed)
            {
                return Task.FromResult(OperationResult<ModerationKickOutcome>.Failure(
                    MultiplayerErrorCode.RoomDisbanded,
                    "multiplayer.error.room_disbanded"));
            }

            if (!target.IsValid)
            {
                return Task.FromResult(OperationResult<ModerationKickOutcome>.Failure(
                    MultiplayerErrorCode.InvalidArgument,
                    "multiplayer.moderation.invalid_target"));
            }

            if (target.SessionId != _currentRoom.SessionId || target.StateEpoch != _stateEpoch)
            {
                return Task.FromResult(OperationResult<ModerationKickOutcome>.Failure(
                    MultiplayerErrorCode.SessionMismatch,
                    "multiplayer.moderation.session_mismatch"));
            }

            if (!_currentRoom.HostId.IsEmpty && target.TargetUserId == _currentRoom.HostId)
            {
                return Task.FromResult(OperationResult<ModerationKickOutcome>.Failure(
                    MultiplayerErrorCode.ModerationDenied,
                    "multiplayer.moderation.cannot_kick_host"));
            }

            int index = FindMemberBySeat(target.SeatIndex);
            if (index < 0)
            {
                return Task.FromResult(OperationResult<ModerationKickOutcome>.Failure(
                    MultiplayerErrorCode.InvalidArgument,
                    "multiplayer.moderation.target_not_found"));
            }

            RoomMember member = _members[index];
            if (member.IsHost)
            {
                return Task.FromResult(OperationResult<ModerationKickOutcome>.Failure(
                    MultiplayerErrorCode.ModerationDenied,
                    "multiplayer.moderation.cannot_kick_host"));
            }

            string trimmedMemberId = member.User.Id.Value == null ? string.Empty : member.User.Id.Value.Trim();
            if (!string.Equals(trimmedMemberId, target.TargetUserId.Value, StringComparison.Ordinal) ||
                !_seatOccupancyGenerations.TryGetValue(target.SeatIndex, out ulong currentOccGen) ||
                currentOccGen != target.OccupancyGeneration)
            {
                return Task.FromResult(OperationResult<ModerationKickOutcome>.Failure(
                    MultiplayerErrorCode.StaleOperation,
                    "multiplayer.moderation.occupancy_mismatch"));
            }

            if (!member.IsBot)
            {
                _kickedUsers.Add(target.TargetUserId.Value);
            }

            _members.RemoveAt(index);
            _seatOccupancyGenerations.Remove(target.SeatIndex);
            NextOccupancyGeneration();

            RebuildSnapshot();
            SyncDirectoryStoreIfAuthority();
            Raise(RoomEventType.MemberLeft, target.TargetUserId);

            ModerationKickOutcome outcome = new ModerationKickOutcome(
                OperationResult.Success(),
                OperationResult.Success(),
                target.TargetUserId,
                target.SeatIndex,
                target.OccupancyGeneration);
            return Task.FromResult(OperationResult<ModerationKickOutcome>.Success(outcome));
        }

        public Task<OperationResult> DisbandRoomAsync(
            string reasonKey,
            CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromResult(OperationResult.Failure(
                    MultiplayerErrorCode.Cancelled,
                    "multiplayer.error.cancelled"));
            }

            if (_currentRoom == null || !IsCurrentAuthority(_currentRoom))
            {
                return Task.FromResult(OperationResult.Failure(
                    MultiplayerErrorCode.ModerationDenied,
                    "multiplayer.moderation.unauthorized_actor"));
            }

            if (!_currentRoom.IsClosed)
            {
                _currentRoom = _currentRoom.WithClosed(
                    RoomClosedReason.HostDisbanded,
                    _currentRoom.SessionGeneration + 1,
                    clearRoomCode: true);
                SyncDirectoryStoreIfAuthority();
            }

            Raise(RoomEventType.Closed, default(PlatformUserId));
            return Task.FromResult(OperationResult.Success());
        }

        public OperationResult AuthorizeRemoteUser(PlatformUserId userId)
        {
            ThrowIfDisposed();
            if (_options.Role != LocalMultiplayerRole.Host || _currentRoom == null)
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.InvalidState,
                    "multiplayer.local.authorization_requires_host_room");
            }

            if (_currentRoom.IsClosed)
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.RoomDisbanded,
                    "multiplayer.error.room_disbanded");
            }

            string trimmedId = userId.Value == null ? string.Empty : userId.Value.Trim();
            if (string.IsNullOrEmpty(trimmedId))
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.UnauthorizedPeer,
                    "multiplayer.local.remote_identity_rejected");
            }

            if (_kickedUsers.Contains(trimmedId))
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.KickedByHost,
                    "multiplayer.error.kicked_by_host");
            }

            if (!_options.ExpectedRemoteUser.Id.IsEmpty && userId != _options.ExpectedRemoteUser.Id)
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.UnauthorizedPeer,
                    "multiplayer.local.remote_identity_rejected");
            }

            return OperationResult.Success();
        }

        public void SimulateJoinRequest(PlatformUser sender)
        {
            ThrowIfDisposed();
            Action<JoinRequest> handler = JoinRequested;
            if (handler != null)
            {
                handler(new JoinRequest(_currentRoom != null ? _currentRoom.Id : _options.RoomId, sender));
            }
        }

        public ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return default(ValueTask);
            }

            RoomSnapshot previous = _currentRoom;
            bool wasAuthority = previous != null && IsCurrentAuthority(previous);
            _disposed = true;
            if (_driver != null)
            {
                _driver.ConnectionEvent -= OnConnectionEvent;
                _driver = null;
            }

            if (wasAuthority && _directoryStore != null)
            {
                _directoryStore.Remove(previous.Id);
            }

            _currentRoom = null;
            _currentPort = 0;
            _joinedViaDirectoryStore = false;
            _members.Clear();
            _seatOccupancyGenerations.Clear();
            _kickedUsers.Clear();
            return default(ValueTask);
        }

        private OperationResult<LocalDirectoryRoomEntry> PublishNewRoomToDirectory(
            RoomSnapshot snapshot,
            bool explicitRoomCode)
        {
            LocalDirectoryRoomEntry template = BuildDirectoryEntry(snapshot);
            if (explicitRoomCode)
            {
                return _directoryStore.Publish(template);
            }

            OperationResult<LocalDirectoryRoomEntry> lastFailure = OperationResult<LocalDirectoryRoomEntry>.Failure(
                MultiplayerErrorCode.RoomCodeAmbiguous,
                "multiplayer.local.room_code_collision");
            string currentCode = template.RoomCode;
            for (int attempt = 0; attempt < DefaultMaxCodeCollisionAttempts; attempt++)
            {
                if (attempt > 0)
                {
                    currentCode = _roomCodeGenerator();
                }

                OperationResult<LocalDirectoryRoomEntry> published = _directoryStore.Publish(template.WithRoomCode(currentCode));
                if (published.Succeeded)
                {
                    return published;
                }

                lastFailure = published;
                if (published.ErrorCode != MultiplayerErrorCode.RoomCodeAmbiguous)
                {
                    return published;
                }
            }

            return lastFailure;
        }

        private void SyncDirectoryStoreIfAuthority()
        {
            if (_directoryStore == null || _currentRoom == null || !IsCurrentAuthority(_currentRoom))
            {
                return;
            }

            _directoryStore.Update(BuildDirectoryEntry(_currentRoom));
        }

        private LocalDirectoryRoomEntry BuildDirectoryEntry(RoomSnapshot snapshot)
        {
            long now = _utcNowUnixMs();
            long created = _roomCreatedAtUnixMs > 0 ? _roomCreatedAtUnixMs : now;
            PlatformUser hostUser = ResolveHostUser(snapshot);
            int botCount = CountBots(_members);
            return new LocalDirectoryRoomEntry(
                snapshot.Id,
                snapshot.SessionId,
                snapshot.SessionGeneration,
                snapshot.RoomCode,
                hostUser,
                _options.Address,
                _currentPort > 0 ? _currentPort : _options.Port,
                snapshot.Members.Count,
                snapshot.MaxMembers,
                botCount,
                snapshot.Visibility,
                snapshot.IsJoinable,
                snapshot.IsClosed,
                snapshot.ClosedReason,
                snapshot.Topology,
                snapshot.PasswordAccess,
                snapshot.ProtocolVersion,
                new CompatibilityDescriptor(
                    snapshot.ProductId,
                    snapshot.GameProtocolVersion,
                    snapshot.ContentRevision,
                    snapshot.BuildVersion,
                    snapshot.GameRoomId),
                created,
                now,
                _directoryEntryTtlMs > 0 ? now + _directoryEntryTtlMs : 0L);
        }

        private PlatformUser ResolveHostUser(RoomSnapshot snapshot)
        {
            for (int i = 0; i < snapshot.Members.Count; i++)
            {
                if (snapshot.Members[i].IsHost)
                {
                    return snapshot.Members[i].User;
                }
            }

            if (!_options.HostUser.Id.IsEmpty)
            {
                return _options.HostUser;
            }

            return new PlatformUser(snapshot.HostId, snapshot.HostId.Value);
        }

        private async Task<RoomLatencyEstimate> ResolveLatencyAsync(
            LocalDirectoryRoomEntry entry,
            CancellationToken cancellationToken)
        {
            if (_latencyEstimator == null)
            {
                return RoomLatencyEstimate.Unknown(entry.RoomId);
            }

            RoomListing baseListing = entry.ToRoomListing(RoomLatencyEstimate.Unknown(entry.RoomId));
            OperationResult<RoomLatencyEstimate> estimate = await _latencyEstimator.EstimateRoomLatencyAsync(
                baseListing,
                cancellationToken).ConfigureAwait(false);
            return estimate.Succeeded ? estimate.Value : RoomLatencyEstimate.Unknown(entry.RoomId);
        }

        private static bool IsCompatible(
            LocalDirectoryRoomEntry entry,
            CompatibilityDescriptor local,
            string protocolVersion,
            BuildMatchPolicy buildMatchPolicy)
        {
            if (!string.Equals(entry.Compatibility.ProductId, local.ProductId, StringComparison.Ordinal) ||
                !string.Equals(entry.ProtocolVersion, protocolVersion, StringComparison.Ordinal) ||
                !string.Equals(entry.Compatibility.GameProtocolVersion, local.GameProtocolVersion, StringComparison.Ordinal) ||
                !string.Equals(entry.Compatibility.ContentRevision, local.ContentRevision, StringComparison.Ordinal) ||
                !string.Equals(entry.Compatibility.GameRoomId, local.GameRoomId, StringComparison.Ordinal))
            {
                return false;
            }

            if (buildMatchPolicy == BuildMatchPolicy.Exact &&
                !string.Equals(entry.Compatibility.BuildVersion, local.BuildVersion, StringComparison.Ordinal))
            {
                return false;
            }

            return true;
        }

        private RoomSnapshot CreateSnapshot(
            RoomId roomId,
            PlatformUserId hostId,
            int maxMembers,
            RoomVisibility visibility,
            bool joinable,
            string protocolVersion,
            CompatibilityDescriptor compatibility,
            SessionId sessionId,
            long sessionGeneration,
            string connectionAddress,
            RoomPasswordAccess passwordAccess,
            RoomSnapshotMetadata metadata)
        {
            return new RoomSnapshot(
                roomId,
                hostId,
                _members,
                maxMembers,
                visibility,
                joinable,
                compatibility.ProductId,
                protocolVersion,
                compatibility.GameProtocolVersion,
                compatibility.ContentRevision,
                compatibility.BuildVersion,
                compatibility.GameRoomId,
                sessionId,
                sessionGeneration,
                SessionPhase.InRoom,
                false,
                connectionAddress,
                passwordAccess,
                metadata);
        }

        private void OnConnectionEvent(ConnectionEvent connectionEvent)
        {
            if (_currentRoom == null)
            {
                return;
            }

            if (connectionEvent.Type == ConnectionEventType.PeerConnected)
            {
                if (_currentRoom.IsClosed)
                {
                    return;
                }

                string trimmedId = connectionEvent.UserId.Value == null ? string.Empty : connectionEvent.UserId.Value.Trim();
                if (string.IsNullOrEmpty(trimmedId) || _kickedUsers.Contains(trimmedId))
                {
                    return;
                }

                AddOrUpdateRemoteMember(connectionEvent.UserId, MemberConnectionPhase.Connected);
            }
            else if (connectionEvent.Type == ConnectionEventType.PeerDisconnected)
            {
                if (connectionEvent.UserId.IsEmpty)
                {
                    return;
                }

                int index = FindMember(connectionEvent.UserId);
                if (index < 0)
                {
                    return;
                }

                _members[index] = _members[index].WithConnectionPhase(MemberConnectionPhase.Disconnected);
                RebuildSnapshot();
                SyncDirectoryStoreIfAuthority();
                Raise(RoomEventType.MemberLeft, connectionEvent.UserId);
            }
            else if (connectionEvent.Type == ConnectionEventType.ClientConnected)
            {
                SetMemberPhase(_options.LocalUser.Id, MemberConnectionPhase.Connected);
                Raise(RoomEventType.RoomUpdated, _options.LocalUser.Id);
            }
        }

        private void AddOrUpdateRemoteMember(PlatformUserId userId, MemberConnectionPhase phase)
        {
            if (userId.IsEmpty)
            {
                return;
            }

            int index = FindMember(userId);
            bool added = index < 0;
            if (added)
            {
                if (_members.Count >= _currentRoom.MaxMembers)
                {
                    return;
                }

                int seatIndex = FindFirstOpenSeat(_currentRoom.MaxMembers);
                if (seatIndex < 0)
                {
                    return;
                }

                PlatformUser remote = userId == _options.ExpectedRemoteUser.Id
                    ? _options.ExpectedRemoteUser
                    : new PlatformUser(userId, userId.Value);
                _members.Add(new RoomMember(remote, phase, false, seatIndex, RoomSeatKind.Human, string.Empty));
                _members.Sort((left, right) => left.SeatIndex.CompareTo(right.SeatIndex));
                _seatOccupancyGenerations[seatIndex] = NextOccupancyGeneration();
            }
            else
            {
                _members[index] = _members[index].WithConnectionPhase(phase);
            }

            RebuildSnapshot();
            SyncDirectoryStoreIfAuthority();
            Raise(added ? RoomEventType.MemberJoined : RoomEventType.RoomUpdated, userId);
        }

        private void SetMemberPhase(PlatformUserId userId, MemberConnectionPhase phase)
        {
            int index = FindMember(userId);
            if (index >= 0)
            {
                _members[index] = _members[index].WithConnectionPhase(phase);
                RebuildSnapshot();
                SyncDirectoryStoreIfAuthority();
            }
        }

        private int FindMember(PlatformUserId userId)
        {
            for (int i = 0; i < _members.Count; i++)
            {
                if (_members[i].User.Id == userId)
                {
                    return i;
                }
            }

            return -1;
        }

        private int FindMemberBySeat(int seatIndex)
        {
            for (int i = 0; i < _members.Count; i++)
            {
                if (_members[i].SeatIndex == seatIndex)
                {
                    return i;
                }
            }

            return -1;
        }

        private int FindFirstOpenSeat(int maxMembers)
        {
            for (int seat = 0; seat < maxMembers; seat++)
            {
                if (FindMemberBySeat(seat) < 0)
                {
                    return seat;
                }
            }

            return -1;
        }

        private int ComputeMinimumAllowedMaxMembers()
        {
            int minByCount = _members.Count < 1 ? 1 : _members.Count;
            int highestSeatPlusOne = 1;
            for (int i = 0; i < _members.Count; i++)
            {
                int seatPlusOne = _members[i].SeatIndex + 1;
                if (seatPlusOne > highestSeatPlusOne)
                {
                    highestSeatPlusOne = seatPlusOne;
                }
            }

            return minByCount > highestSeatPlusOne ? minByCount : highestSeatPlusOne;
        }

        private void RebuildSnapshot()
        {
            RoomSnapshot room = _currentRoom;
            _currentRoom = new RoomSnapshot(
                room.Id,
                room.HostId,
                _members,
                room.MaxMembers,
                room.Visibility,
                room.IsJoinable,
                room.ProductId,
                room.ProtocolVersion,
                room.GameProtocolVersion,
                room.ContentRevision,
                room.BuildVersion,
                room.GameRoomId,
                room.SessionId,
                room.SessionGeneration,
                room.Phase,
                room.HasStarted,
                room.ConnectionAddress,
                room.PasswordAccess,
                BuildUpdatedMetadata(room.Metadata));
        }

        private RoomSnapshotMetadata BuildUpdatedMetadata(RoomSnapshotMetadata existing)
        {
            int botCount = CountBots(_members);
            int graceCount = CountDisconnectedHumans(_members);
            return existing.WithCounts(botCount, graceCount);
        }

        private static int CountBots(List<RoomMember> members)
        {
            int count = 0;
            for (int i = 0; i < members.Count; i++)
            {
                if (members[i].IsBot)
                {
                    count++;
                }
            }

            return count;
        }

        private static int CountDisconnectedHumans(List<RoomMember> members)
        {
            int count = 0;
            for (int i = 0; i < members.Count; i++)
            {
                if (members[i].IsHuman && members[i].ConnectionPhase == MemberConnectionPhase.Disconnected)
                {
                    count++;
                }
            }

            return count;
        }

        private bool IsCurrentAuthority(RoomSnapshot room)
        {
            return room != null &&
                   (room.IsHost(LocalUser.Id) ||
                    (room.IsDedicatedServer && _options.Role == LocalMultiplayerRole.Host));
        }

        private ulong NextOccupancyGeneration()
        {
            _occupancyGeneration++;
            if (_occupancyGeneration == 0ul)
            {
                _occupancyGeneration = 1ul;
            }

            return _occupancyGeneration;
        }

        private void Raise(RoomEventType type, PlatformUserId memberId)
        {
            Action<PlatformRoomEvent> handler = RoomEvent;
            if (handler != null && _currentRoom != null)
            {
                handler(new PlatformRoomEvent(
                    type,
                    _currentRoom.Id,
                    _currentRoom.SessionGeneration,
                    _currentRoom,
                    memberId));
            }
        }

        private static OperationResult<RoomSnapshot> CancelledRoom()
        {
            return OperationResult<RoomSnapshot>.Failure(
                MultiplayerErrorCode.Cancelled,
                "multiplayer.error.cancelled");
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(LocalDevelopmentRoomService));
            }
        }
    }
}
