using System;

namespace ZeroEngine.Multiplayer.Session
{
    /// <summary>
    /// Pure-C# session authority coordinating authoritative kick and room disband invariants:
    /// verifies actor privilege, matches exact (SessionId, StateEpoch, SeatIndex, TargetUserId, OccupancyGeneration),
    /// blocks re-entry in <see cref="HostKickedPeerGuard"/> BEFORE revoking the seat, and rolls back cleanly on mismatch.
    /// Supports both ListenHost and DedicatedServer (no local host player).
    /// </summary>
    public sealed class RoomModerationAuthority
    {
        private readonly AuthenticatedSeatRegistry _seats;
        private readonly HostKickedPeerGuard _kickedPeerGuard;
        private readonly object _gate = new object();

        private SessionId _sessionId;
        private PlatformUserId _hostUserId;
        private SessionTopology _topology;
        private bool _disbanded;

        public RoomModerationAuthority(
            AuthenticatedSeatRegistry seats,
            HostKickedPeerGuard kickedPeerGuard,
            SessionId sessionId,
            PlatformUserId hostUserId = default,
            SessionTopology topology = SessionTopology.ListenHost)
        {
            _seats = seats ?? throw new ArgumentNullException(nameof(seats));
            _kickedPeerGuard = kickedPeerGuard ?? throw new ArgumentNullException(nameof(kickedPeerGuard));
            ResetSession(sessionId, hostUserId, topology);
        }

        public SessionId SessionId
        {
            get { lock (_gate) return _sessionId; }
        }

        public PlatformUserId HostUserId
        {
            get { lock (_gate) return _hostUserId; }
        }

        public SessionTopology Topology
        {
            get { lock (_gate) return _topology; }
        }

        public bool IsDisbanded
        {
            get { lock (_gate) return _disbanded; }
        }

        public void ResetSession(
            SessionId sessionId,
            PlatformUserId hostUserId = default,
            SessionTopology topology = SessionTopology.ListenHost)
        {
            lock (_gate)
            {
                _sessionId = sessionId;
                _hostUserId = new PlatformUserId(hostUserId.Value == null ? string.Empty : hostUserId.Value.Trim());
                _topology = topology;
                _disbanded = false;
                _kickedPeerGuard.BeginSession(sessionId, _hostUserId);
            }
        }

        public bool TryAuthorizeModerationActor(ModerationActorKind actorKind, PlatformUserId actorUserId)
        {
            lock (_gate)
            {
                return IsAuthorizedActorLocked(actorKind, actorUserId);
            }
        }

        /// <summary>
        /// Atomically validates actor + 5-tuple target, records the kicked peer in
        /// <see cref="HostKickedPeerGuard"/> first, then revokes the seat in <see cref="AuthenticatedSeatRegistry"/>
        /// (works for both Connected and DisconnectedGrace seats).
        /// </summary>
        public bool TryPrepareKick(
            ModerationActorKind actorKind,
            PlatformUserId actorUserId,
            KickTargetDescriptor target,
            out SeatRecord revokedSeat,
            out OperationResult result)
        {
            revokedSeat = default;
            if (!target.IsValid)
            {
                result = OperationResult.Failure(
                    MultiplayerErrorCode.InvalidArgument,
                    "multiplayer.moderation.invalid_target");
                return false;
            }

            lock (_gate)
            {
                if (_disbanded)
                {
                    result = OperationResult.Failure(
                        MultiplayerErrorCode.RoomDisbanded,
                        "multiplayer.error.room_disbanded");
                    return false;
                }

                if (!IsAuthorizedActorLocked(actorKind, actorUserId))
                {
                    result = OperationResult.Failure(
                        MultiplayerErrorCode.ModerationDenied,
                        "multiplayer.moderation.unauthorized_actor");
                    return false;
                }

                if (target.SessionId != _sessionId || target.StateEpoch != _seats.StateEpoch)
                {
                    result = OperationResult.Failure(
                        MultiplayerErrorCode.SessionMismatch,
                        "multiplayer.moderation.session_mismatch");
                    return false;
                }

                if (!_hostUserId.IsEmpty && target.TargetUserId == _hostUserId)
                {
                    result = OperationResult.Failure(
                        MultiplayerErrorCode.ModerationDenied,
                        "multiplayer.moderation.cannot_kick_host");
                    return false;
                }

                // Do not pollute HostKickedPeerGuard's bounded table with synthetic connectionless bot IDs.
                bool targetIsBot = _seats.TryResolveBySeat(target.SeatIndex, out SeatRecord candidate) &&
                                   candidate.IsOccupied &&
                                   candidate.IsBot;

                bool addedGuardEntry = false;
                if (!targetIsBot && !_kickedPeerGuard.IsUserBlocked(_sessionId, target.TargetUserId))
                {
                    if (!_kickedPeerGuard.TryBlockUser(_sessionId, target.TargetUserId, out string blockError))
                    {
                        result = OperationResult.Failure(
                            MultiplayerErrorCode.ModerationDenied,
                            string.IsNullOrEmpty(blockError) ? "multiplayer.moderation.block_failed" : blockError);
                        return false;
                    }

                    addedGuardEntry = true;
                }

                if (!_seats.TryRevokeSeat(
                        target.SeatIndex,
                        target.TargetUserId,
                        target.OccupancyGeneration,
                        out revokedSeat,
                        out SeatRegistryError seatError))
                {
                    if (addedGuardEntry)
                    {
                        _kickedPeerGuard.UnblockUser(_sessionId, target.TargetUserId);
                    }

                    result = MapSeatRevokeError(seatError);
                    return false;
                }

                result = OperationResult.Success();
                return true;
            }
        }

        /// <summary>
        /// Freezes admission via <see cref="HostKickedPeerGuard.MarkSessionDisbanded"/> and snapshots
        /// all occupied seats so transport/coordinator layers can broadcast disband and disconnect peers.
        /// </summary>
        public bool TryBeginDisband(
            ModerationActorKind actorKind,
            PlatformUserId actorUserId,
            out SeatRecord[] affectedSeats,
            out OperationResult result)
        {
            affectedSeats = Array.Empty<SeatRecord>();
            lock (_gate)
            {
                if (!IsAuthorizedActorLocked(actorKind, actorUserId))
                {
                    result = OperationResult.Failure(
                        MultiplayerErrorCode.ModerationDenied,
                        "multiplayer.moderation.unauthorized_actor");
                    return false;
                }

                if (_disbanded)
                {
                    result = OperationResult.Success();
                    return true;
                }

                _disbanded = true;
                _kickedPeerGuard.MarkSessionDisbanded(_sessionId);
                affectedSeats = _seats.CopyOccupiedSeats();
                result = OperationResult.Success();
                return true;
            }
        }

        private bool IsAuthorizedActorLocked(ModerationActorKind actorKind, PlatformUserId actorUserId)
        {
            if (actorKind == ModerationActorKind.ServerAuthority || actorKind == ModerationActorKind.Admin)
            {
                return true;
            }

            if (actorKind == ModerationActorKind.Host && _topology == SessionTopology.ListenHost)
            {
                string trimmedActor = actorUserId.Value == null ? string.Empty : actorUserId.Value.Trim();
                return !_hostUserId.IsEmpty &&
                       string.Equals(_hostUserId.Value, trimmedActor, StringComparison.Ordinal);
            }

            return false;
        }

        private static OperationResult MapSeatRevokeError(SeatRegistryError error)
        {
            switch (error)
            {
                case SeatRegistryError.CannotKickHost:
                    return OperationResult.Failure(
                        MultiplayerErrorCode.ModerationDenied,
                        "multiplayer.moderation.cannot_kick_host");
                case SeatRegistryError.OccupancyMismatch:
                    return OperationResult.Failure(
                        MultiplayerErrorCode.StaleOperation,
                        "multiplayer.moderation.occupancy_mismatch");
                case SeatRegistryError.NotFound:
                case SeatRegistryError.SeatOutOfRange:
                    return OperationResult.Failure(
                        MultiplayerErrorCode.InvalidArgument,
                        "multiplayer.moderation.target_not_found");
                default:
                    return OperationResult.Failure(
                        MultiplayerErrorCode.InvalidState,
                        "multiplayer.moderation.revoke_failed");
            }
        }
    }
}
