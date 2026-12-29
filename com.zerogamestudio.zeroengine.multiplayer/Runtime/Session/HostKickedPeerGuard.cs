using System;
using System.Collections.Generic;
using System.Diagnostics;
using ZeroEngine.Multiplayer.Protocol;

namespace ZeroEngine.Multiplayer.Session
{
    /// <summary>
    /// Platform-neutral, session-scoped admission guard blocking kicked peers and disbanded rooms.
    /// Designed to be wired into both <see cref="CompositeRemoteConnectionAuthorizer"/> and
    /// handshake admission (<see cref="EvaluateHandshakeRejection"/>) so reconnect probes terminate
    /// immediately with <see cref="MultiplayerErrorCode.KickedByHost"/> or <see cref="MultiplayerErrorCode.RoomDisbanded"/>.
    /// </summary>
    public sealed class HostKickedPeerGuard : IRemoteConnectionAuthorizer
    {
        public const int DefaultMaxEntries = 256;
        public const double DefaultTtlSeconds = 1800d;

        private readonly object _gate = new object();
        private readonly Dictionary<string, BlockedEntry> _entries = new Dictionary<string, BlockedEntry>(StringComparer.Ordinal);
        private readonly Func<double> _monotonicClockSeconds;
        private readonly int _maxEntries;
        private readonly double _defaultTtlSeconds;

        private SessionId _activeSessionId;
        private string _hostUserKey = string.Empty;
        private bool _sessionDisbanded;
        private ulong _insertSequence;

        public HostKickedPeerGuard(
            int maxEntries = DefaultMaxEntries,
            double defaultTtlSeconds = DefaultTtlSeconds,
            Func<double> monotonicClockSeconds = null)
        {
            if (maxEntries < 1 || maxEntries > 4096)
                throw new ArgumentOutOfRangeException(nameof(maxEntries));
            if (defaultTtlSeconds <= 0d || double.IsNaN(defaultTtlSeconds) || double.IsInfinity(defaultTtlSeconds))
                throw new ArgumentOutOfRangeException(nameof(defaultTtlSeconds));

            _maxEntries = maxEntries;
            _defaultTtlSeconds = defaultTtlSeconds;
            _monotonicClockSeconds = monotonicClockSeconds ?? DefaultMonotonicClockSeconds;
        }

        public SessionId ActiveSessionId
        {
            get { lock (_gate) return _activeSessionId; }
        }

        public bool IsSessionDisbanded
        {
            get { lock (_gate) return _sessionDisbanded; }
        }

        public int ActiveEntryCount
        {
            get
            {
                lock (_gate)
                {
                    PurgeExpiredLocked(_monotonicClockSeconds());
                    return _entries.Count;
                }
            }
        }

        public void BeginSession(SessionId sessionId, PlatformUserId hostUserId = default)
        {
            lock (_gate)
            {
                _activeSessionId = sessionId;
                _hostUserKey = NormalizeUserKey(hostUserId);
                _sessionDisbanded = false;
                _entries.Clear();
            }
        }

        public void MarkSessionDisbanded(SessionId sessionId)
        {
            lock (_gate)
            {
                if (!_activeSessionId.IsEmpty && _activeSessionId == sessionId)
                {
                    _sessionDisbanded = true;
                }
            }
        }

        public void ClearSession()
        {
            lock (_gate)
            {
                _activeSessionId = default(SessionId);
                _hostUserKey = string.Empty;
                _sessionDisbanded = false;
                _entries.Clear();
            }
        }

        public bool TryBlockUser(
            SessionId sessionId,
            PlatformUserId userId,
            out string reasonKey,
            double? ttlSecondsOverride = null)
        {
            string normalizedUser = NormalizeUserKey(userId);
            if (sessionId.IsEmpty || string.IsNullOrEmpty(normalizedUser))
            {
                reasonKey = "multiplayer.moderation.invalid_target";
                return false;
            }

            double ttl = ttlSecondsOverride ?? _defaultTtlSeconds;
            if (ttl <= 0d || double.IsNaN(ttl) || double.IsInfinity(ttl))
            {
                reasonKey = "multiplayer.moderation.invalid_ttl";
                return false;
            }

            lock (_gate)
            {
                if (_activeSessionId.IsEmpty)
                {
                    _activeSessionId = sessionId;
                }
                else if (_activeSessionId != sessionId)
                {
                    reasonKey = "multiplayer.error.session_mismatch";
                    return false;
                }

                if (!string.IsNullOrEmpty(_hostUserKey) &&
                    string.Equals(_hostUserKey, normalizedUser, StringComparison.Ordinal))
                {
                    reasonKey = "multiplayer.moderation.cannot_kick_host";
                    return false;
                }

                double now = _monotonicClockSeconds();
                PurgeExpiredLocked(now);

                if (!_entries.ContainsKey(normalizedUser) && _entries.Count >= _maxEntries)
                {
                    EvictOldestLocked();
                }

                _entries[normalizedUser] = new BlockedEntry(now + ttl, ++_insertSequence);
                reasonKey = string.Empty;
                return true;
            }
        }

        public bool UnblockUser(SessionId sessionId, PlatformUserId userId)
        {
            string normalizedUser = NormalizeUserKey(userId);
            if (sessionId.IsEmpty || string.IsNullOrEmpty(normalizedUser))
            {
                return false;
            }

            lock (_gate)
            {
                if (_activeSessionId != sessionId)
                {
                    return false;
                }

                return _entries.Remove(normalizedUser);
            }
        }

        public bool IsUserBlocked(SessionId sessionId, PlatformUserId userId)
        {
            string normalizedUser = NormalizeUserKey(userId);
            if (sessionId.IsEmpty || string.IsNullOrEmpty(normalizedUser))
            {
                return false;
            }

            lock (_gate)
            {
                if (_activeSessionId != sessionId)
                {
                    return false;
                }

                if (_sessionDisbanded)
                {
                    return true;
                }

                double now = _monotonicClockSeconds();
                if (!_entries.TryGetValue(normalizedUser, out BlockedEntry entry))
                {
                    return false;
                }

                if (now >= entry.ExpiresAtSeconds)
                {
                    _entries.Remove(normalizedUser);
                    return false;
                }

                return true;
            }
        }

        public HandshakeRejectionCode EvaluateHandshakeRejection(PlatformUserId userId)
        {
            string normalizedUser = NormalizeUserKey(userId);
            lock (_gate)
            {
                if (_sessionDisbanded)
                {
                    return HandshakeRejectionCode.RoomDisbanded;
                }

                if (string.IsNullOrEmpty(normalizedUser))
                {
                    return HandshakeRejectionCode.None;
                }

                double now = _monotonicClockSeconds();
                if (_entries.TryGetValue(normalizedUser, out BlockedEntry entry))
                {
                    if (now >= entry.ExpiresAtSeconds)
                    {
                        _entries.Remove(normalizedUser);
                        return HandshakeRejectionCode.None;
                    }

                    return HandshakeRejectionCode.KickedByHost;
                }

                return HandshakeRejectionCode.None;
            }
        }

        public OperationResult AuthorizeRemoteUser(PlatformUserId userId)
        {
            HandshakeRejectionCode rejection = EvaluateHandshakeRejection(userId);
            if (rejection == HandshakeRejectionCode.RoomDisbanded)
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.RoomDisbanded,
                    "multiplayer.error.room_disbanded");
            }

            if (rejection == HandshakeRejectionCode.KickedByHost)
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.KickedByHost,
                    "multiplayer.error.kicked_by_host");
            }

            return OperationResult.Success();
        }

        private void PurgeExpiredLocked(double now)
        {
            if (_entries.Count == 0)
            {
                return;
            }

            List<string> expired = null;
            foreach (KeyValuePair<string, BlockedEntry> pair in _entries)
            {
                if (now >= pair.Value.ExpiresAtSeconds)
                {
                    expired ??= new List<string>();
                    expired.Add(pair.Key);
                }
            }

            if (expired != null)
            {
                for (int i = 0; i < expired.Count; i++)
                {
                    _entries.Remove(expired[i]);
                }
            }
        }

        private void EvictOldestLocked()
        {
            string oldestKey = null;
            ulong oldestSeq = ulong.MaxValue;
            foreach (KeyValuePair<string, BlockedEntry> pair in _entries)
            {
                if (pair.Value.Sequence < oldestSeq)
                {
                    oldestSeq = pair.Value.Sequence;
                    oldestKey = pair.Key;
                }
            }

            if (oldestKey != null)
            {
                _entries.Remove(oldestKey);
            }
        }

        private static string NormalizeUserKey(PlatformUserId userId)
        {
            return userId.Value == null ? string.Empty : userId.Value.Trim();
        }

        private static double DefaultMonotonicClockSeconds()
        {
            return Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        }

        private readonly struct BlockedEntry
        {
            public BlockedEntry(double expiresAtSeconds, ulong sequence)
            {
                ExpiresAtSeconds = expiresAtSeconds;
                Sequence = sequence;
            }

            public double ExpiresAtSeconds { get; }
            public ulong Sequence { get; }
        }
    }
}
