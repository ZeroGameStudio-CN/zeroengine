using System;
using System.Collections.Generic;

namespace ZeroEngine.Multiplayer.Presentation
{
    /// <summary>
    /// Bounded, session-scoped set of optimistically pending keys (e.g. optimistic list item hiding
    /// or toggle sets) with monotonic timeouts and token-checked confirmation/rollback.
    /// </summary>
    public sealed class OptimisticPendingSet<TKey>
    {
        public const int DefaultMaxKeys = 64;
        public const int HardMaxKeys = 512;

        private readonly Dictionary<TKey, PendingEntry> _entries;
        private readonly int _maxKeys;
        private SessionId _sessionId;
        private ulong _nextToken;

        public OptimisticPendingSet(
            int maxKeys = DefaultMaxKeys,
            SessionId sessionId = default,
            IEqualityComparer<TKey> comparer = null)
        {
            if (maxKeys < 1 || maxKeys > HardMaxKeys)
                throw new ArgumentOutOfRangeException(nameof(maxKeys));

            _maxKeys = maxKeys;
            _sessionId = sessionId;
            _entries = new Dictionary<TKey, PendingEntry>(comparer ?? EqualityComparer<TKey>.Default);
        }

        public int MaxKeys => _maxKeys;
        public SessionId SessionId => _sessionId;
        public int Count => _entries.Count;

        public bool TryMarkPending(
            TKey key,
            double nowMonotonicSeconds,
            double timeoutSeconds,
            out ulong token)
        {
            token = 0ul;
            if (key == null ||
                double.IsNaN(nowMonotonicSeconds) || double.IsInfinity(nowMonotonicSeconds) ||
                timeoutSeconds <= 0d || double.IsNaN(timeoutSeconds) || double.IsInfinity(timeoutSeconds))
            {
                return false;
            }

            SweepExpired(nowMonotonicSeconds);

            if (!_entries.ContainsKey(key) && _entries.Count >= _maxKeys)
            {
                return false;
            }

            token = ++_nextToken;
            _entries[key] = new PendingEntry(token, nowMonotonicSeconds + timeoutSeconds);
            return true;
        }

        public bool IsPending(TKey key, double nowMonotonicSeconds)
        {
            if (key == null || !_entries.TryGetValue(key, out PendingEntry entry))
            {
                return false;
            }

            if (nowMonotonicSeconds >= entry.DeadlineMonotonicSeconds)
            {
                _entries.Remove(key);
                return false;
            }

            return true;
        }

        public bool Confirm(SessionId sessionId, TKey key, ulong token)
        {
            return RemoveIfTokenMatches(sessionId, key, token);
        }

        public bool Reject(SessionId sessionId, TKey key, ulong token)
        {
            return RemoveIfTokenMatches(sessionId, key, token);
        }

        public int SweepExpired(double nowMonotonicSeconds, List<TKey> expiredOut = null)
        {
            if (_entries.Count == 0 || double.IsNaN(nowMonotonicSeconds) || double.IsInfinity(nowMonotonicSeconds))
            {
                return 0;
            }

            List<TKey> expired = null;
            foreach (KeyValuePair<TKey, PendingEntry> pair in _entries)
            {
                if (nowMonotonicSeconds >= pair.Value.DeadlineMonotonicSeconds)
                {
                    expired ??= new List<TKey>();
                    expired.Add(pair.Key);
                }
            }

            if (expired == null)
            {
                return 0;
            }

            for (int i = 0; i < expired.Count; i++)
            {
                _entries.Remove(expired[i]);
                expiredOut?.Add(expired[i]);
            }

            return expired.Count;
        }

        public void ResetForSession(SessionId nextSessionId)
        {
            _sessionId = nextSessionId;
            _entries.Clear();
            _nextToken = 0ul;
        }

        private bool RemoveIfTokenMatches(SessionId sessionId, TKey key, ulong token)
        {
            if (sessionId != _sessionId || key == null || token == 0ul)
            {
                return false;
            }

            if (!_entries.TryGetValue(key, out PendingEntry entry) || entry.Token != token)
            {
                return false;
            }

            _entries.Remove(key);
            return true;
        }

        private readonly struct PendingEntry
        {
            public PendingEntry(ulong token, double deadlineMonotonicSeconds)
            {
                Token = token;
                DeadlineMonotonicSeconds = deadlineMonotonicSeconds;
            }

            public ulong Token { get; }
            public double DeadlineMonotonicSeconds { get; }
        }
    }
}
