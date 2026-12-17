using System;
using System.Collections.Generic;

namespace ZeroEngine.Multiplayer.Session
{
    public enum SeatLifecycleStatus : byte
    {
        Unassigned = 0,
        Connected = 1,
        InGame = 2,
        Downed = 3,
        Dead = 4,
        DisconnectedGrace = 5,
        Abandoned = 6
    }

    public enum SeatRegistryError : byte
    {
        None = 0,
        InvalidConnection = 1,
        InvalidIdentity = 2,
        SeatOutOfRange = 3,
        SeatOccupied = 4,
        RoomFull = 5,
        ConnectionAlreadyBound = 6,
        UserAlreadyConnected = 7,
        NotFound = 8,
        InvalidEpoch = 9
    }

    public readonly struct SeatRecord
    {
        public SeatRecord(
            int seatIndex,
            int connectionId,
            PlatformUserId userId,
            string playerKey,
            bool isHost,
            bool isReady,
            SeatLifecycleStatus status,
            uint stateEpoch,
            double disconnectedAtSeconds,
            ulong revision)
        {
            SeatIndex = seatIndex;
            ConnectionId = connectionId;
            UserId = userId;
            PlayerKey = playerKey ?? string.Empty;
            IsHost = isHost;
            IsReady = isReady;
            Status = status;
            StateEpoch = stateEpoch;
            DisconnectedAtSeconds = disconnectedAtSeconds;
            Revision = revision;
        }

        public int SeatIndex { get; }
        public int ConnectionId { get; }
        public PlatformUserId UserId { get; }
        public string PlayerKey { get; }
        public bool IsHost { get; }
        public bool IsReady { get; }
        public SeatLifecycleStatus Status { get; }
        public uint StateEpoch { get; }
        public double DisconnectedAtSeconds { get; }
        public ulong Revision { get; }

        public bool IsConnected => ConnectionId >= 0 &&
            Status != SeatLifecycleStatus.Unassigned &&
            Status != SeatLifecycleStatus.DisconnectedGrace &&
            Status != SeatLifecycleStatus.Abandoned;

        public SeatRecord With(
            int? connectionId = null,
            bool? isHost = null,
            bool? isReady = null,
            SeatLifecycleStatus? status = null,
            uint? stateEpoch = null,
            double? disconnectedAtSeconds = null,
            ulong? revision = null) =>
            new(
                SeatIndex,
                connectionId ?? ConnectionId,
                UserId,
                PlayerKey,
                isHost ?? IsHost,
                isReady ?? IsReady,
                status ?? Status,
                stateEpoch ?? StateEpoch,
                disconnectedAtSeconds ?? DisconnectedAtSeconds,
                revision ?? Revision);
    }

    /// <summary>
    /// Fail-closed 1:1 registry binding authenticated transport connections to stable session seats.
    /// Never guesses an unbound seat in 2-player sessions.
    /// </summary>
    public sealed class AuthenticatedSeatRegistry
    {
        private readonly SeatRecord[] _seats;
        private readonly Dictionary<int, int> _connectionToSeat = new();
        private readonly Dictionary<string, int> _userToSeat = new(StringComparer.Ordinal);
        private ulong _revision;

        public AuthenticatedSeatRegistry(int maxSeats, uint initialEpoch = 1u)
        {
            if (maxSeats < 1 || maxSeats > 32)
                throw new ArgumentOutOfRangeException(nameof(maxSeats));
            if (initialEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(initialEpoch));

            MaxSeats = maxSeats;
            StateEpoch = initialEpoch;
            _seats = new SeatRecord[maxSeats];
            ClearSeats();
        }

        public int MaxSeats { get; }
        public uint StateEpoch { get; private set; }
        public ulong Revision => _revision;

        public int ConnectedCount => _connectionToSeat.Count;

        public bool TryBindSeat(
            int connectionId,
            PlatformUserId userId,
            string playerKey,
            bool isHost,
            out SeatRecord seat,
            out SeatRegistryError error,
            int requestedSeatIndex = -1)
        {
            seat = default;
            if (connectionId < 0)
                return Reject(SeatRegistryError.InvalidConnection, out error);

            string userKey = userId.Value?.Trim();
            string resolvedPlayerKey = string.IsNullOrWhiteSpace(playerKey) ? userKey : playerKey.Trim();
            if (string.IsNullOrWhiteSpace(userKey) || string.IsNullOrWhiteSpace(resolvedPlayerKey))
                return Reject(SeatRegistryError.InvalidIdentity, out error);

            if (_connectionToSeat.TryGetValue(connectionId, out int boundSeat))
            {
                SeatRecord existing = _seats[boundSeat];
                if (string.Equals(existing.UserId.Value, userKey, StringComparison.Ordinal))
                {
                    seat = existing;
                    error = SeatRegistryError.None;
                    return true;
                }

                return Reject(SeatRegistryError.ConnectionAlreadyBound, out error);
            }

            // Reconnect reuse: same authenticated platform user reclaims their grace-window seat.
            if (_userToSeat.TryGetValue(userKey, out int existingSeatIndex))
            {
                SeatRecord existing = _seats[existingSeatIndex];
                if (existing.Status == SeatLifecycleStatus.DisconnectedGrace)
                {
                    SeatRecord rebound = existing.With(
                        connectionId: connectionId,
                        isHost: isHost || existing.IsHost,
                        status: SeatLifecycleStatus.Connected,
                        stateEpoch: StateEpoch,
                        disconnectedAtSeconds: 0d,
                        revision: NextRevision());
                    _seats[existingSeatIndex] = rebound;
                    _connectionToSeat[connectionId] = existingSeatIndex;
                    seat = rebound;
                    error = SeatRegistryError.None;
                    return true;
                }

                if (existing.IsConnected)
                    return Reject(SeatRegistryError.UserAlreadyConnected, out error);

                // Abandoned seat can be freshly reclaimed below.
                _userToSeat.Remove(userKey);
                _seats[existingSeatIndex] = CreateEmptySeat(existingSeatIndex);
            }

            int targetSeat = requestedSeatIndex;
            if (targetSeat >= 0)
            {
                if (targetSeat >= MaxSeats)
                    return Reject(SeatRegistryError.SeatOutOfRange, out error);
                if (_seats[targetSeat].Status != SeatLifecycleStatus.Unassigned &&
                    _seats[targetSeat].Status != SeatLifecycleStatus.Abandoned)
                    return Reject(SeatRegistryError.SeatOccupied, out error);
            }
            else
            {
                targetSeat = FindFirstOpenSeat();
                if (targetSeat < 0)
                    return Reject(SeatRegistryError.RoomFull, out error);
            }

            var created = new SeatRecord(
                targetSeat,
                connectionId,
                new PlatformUserId(userKey),
                resolvedPlayerKey,
                isHost,
                isReady: false,
                status: SeatLifecycleStatus.Connected,
                stateEpoch: StateEpoch,
                disconnectedAtSeconds: 0d,
                revision: NextRevision());
            _seats[targetSeat] = created;
            _connectionToSeat[connectionId] = targetSeat;
            _userToSeat[userKey] = targetSeat;
            seat = created;
            error = SeatRegistryError.None;
            return true;
        }

        public bool TryResolveByConnection(int connectionId, out SeatRecord seat)
        {
            if (connectionId >= 0 && _connectionToSeat.TryGetValue(connectionId, out int index))
            {
                seat = _seats[index];
                return seat.IsConnected && seat.ConnectionId == connectionId;
            }

            seat = default;
            return false;
        }

        public bool TryResolveByUser(PlatformUserId userId, out SeatRecord seat)
        {
            string key = userId.Value?.Trim();
            if (!string.IsNullOrWhiteSpace(key) && _userToSeat.TryGetValue(key, out int index))
            {
                seat = _seats[index];
                return seat.Status != SeatLifecycleStatus.Unassigned;
            }

            seat = default;
            return false;
        }

        public bool TryResolveBySeat(int seatIndex, out SeatRecord seat)
        {
            if (seatIndex >= 0 && seatIndex < MaxSeats && _seats[seatIndex].Status != SeatLifecycleStatus.Unassigned)
            {
                seat = _seats[seatIndex];
                return true;
            }

            seat = default;
            return false;
        }

        public bool TrySetReady(int connectionId, bool ready, out SeatRecord updated)
        {
            if (!TryResolveByConnection(connectionId, out SeatRecord current))
            {
                updated = default;
                return false;
            }

            if (current.IsReady == ready)
            {
                updated = current;
                return true;
            }

            updated = current.With(isReady: ready, revision: NextRevision());
            _seats[current.SeatIndex] = updated;
            return true;
        }

        public bool TryUpdateLifecycle(int connectionId, SeatLifecycleStatus status, out SeatRecord updated)
        {
            if (status == SeatLifecycleStatus.Unassigned ||
                status == SeatLifecycleStatus.DisconnectedGrace ||
                status == SeatLifecycleStatus.Abandoned ||
                !TryResolveByConnection(connectionId, out SeatRecord current))
            {
                updated = default;
                return false;
            }

            if (current.Status == status)
            {
                updated = current;
                return true;
            }

            updated = current.With(status: status, revision: NextRevision());
            _seats[current.SeatIndex] = updated;
            return true;
        }

        public bool TryMarkDisconnected(int connectionId, double nowSeconds, bool allowGraceReuse, out SeatRecord updated)
        {
            if (!TryResolveByConnection(connectionId, out SeatRecord current))
            {
                updated = default;
                return false;
            }

            _connectionToSeat.Remove(connectionId);
            if (!allowGraceReuse)
            {
                _userToSeat.Remove(current.UserId.Value);
                updated = current.With(
                    connectionId: -1,
                    isReady: false,
                    status: SeatLifecycleStatus.Abandoned,
                    disconnectedAtSeconds: nowSeconds,
                    revision: NextRevision());
                _seats[current.SeatIndex] = CreateEmptySeat(current.SeatIndex);
                return true;
            }

            updated = current.With(
                connectionId: -1,
                isReady: false,
                status: SeatLifecycleStatus.DisconnectedGrace,
                disconnectedAtSeconds: nowSeconds,
                revision: NextRevision());
            _seats[current.SeatIndex] = updated;
            return true;
        }

        public int SweepExpiredGraceSeats(double nowSeconds, double graceWindowSeconds, List<SeatRecord> expiredOut = null)
        {
            if (graceWindowSeconds < 0d)
                throw new ArgumentOutOfRangeException(nameof(graceWindowSeconds));

            int swept = 0;
            for (int i = 0; i < MaxSeats; i++)
            {
                SeatRecord seat = _seats[i];
                if (seat.Status != SeatLifecycleStatus.DisconnectedGrace)
                    continue;

                if (nowSeconds - seat.DisconnectedAtSeconds < graceWindowSeconds)
                    continue;

                _userToSeat.Remove(seat.UserId.Value);
                SeatRecord abandoned = seat.With(
                    connectionId: -1,
                    isReady: false,
                    status: SeatLifecycleStatus.Abandoned,
                    revision: NextRevision());
                _seats[i] = CreateEmptySeat(i);
                expiredOut?.Add(abandoned);
                swept++;
            }

            return swept;
        }

        public SeatRecord[] CopyOccupiedSeats()
        {
            var result = new List<SeatRecord>(MaxSeats);
            for (int i = 0; i < MaxSeats; i++)
            {
                if (_seats[i].Status != SeatLifecycleStatus.Unassigned)
                    result.Add(_seats[i]);
            }

            return result.ToArray();
        }

        public string[] CopyConnectedPlayerKeys()
        {
            var result = new List<string>(_connectionToSeat.Count);
            for (int i = 0; i < MaxSeats; i++)
            {
                if (_seats[i].IsConnected)
                    result.Add(_seats[i].PlayerKey);
            }

            return result.ToArray();
        }

        public bool TryAdvanceEpoch(uint nextEpoch, out SeatRegistryError error)
        {
            if (nextEpoch <= StateEpoch)
                return Reject(SeatRegistryError.InvalidEpoch, out error);

            StateEpoch = nextEpoch;
            _connectionToSeat.Clear();
            _userToSeat.Clear();
            ClearSeats();
            NextRevision();
            error = SeatRegistryError.None;
            return true;
        }

        private int FindFirstOpenSeat()
        {
            for (int i = 0; i < MaxSeats; i++)
            {
                if (_seats[i].Status == SeatLifecycleStatus.Unassigned ||
                    _seats[i].Status == SeatLifecycleStatus.Abandoned)
                    return i;
            }

            return -1;
        }

        private void ClearSeats()
        {
            for (int i = 0; i < MaxSeats; i++)
                _seats[i] = CreateEmptySeat(i);
        }

        private SeatRecord CreateEmptySeat(int index) =>
            new(index, -1, default, string.Empty, false, false, SeatLifecycleStatus.Unassigned, StateEpoch, 0d, _revision);

        private ulong NextRevision() => ++_revision;

        private static bool Reject(SeatRegistryError reason, out SeatRegistryError error)
        {
            error = reason;
            return false;
        }
    }
}
