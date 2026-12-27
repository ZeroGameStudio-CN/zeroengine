using System;
using System.Collections.Generic;

namespace ZeroEngine.World.Presentation
{
    // Each immutable request competes by priority, then by the earliest token.
    internal sealed class PresentationRequests<TRequest, TSnapshot> where TRequest : class
    {
        private readonly Dictionary<long, TRequest> _active = new();
        private readonly string _domain;
        private readonly Func<TRequest, int> _priority;
        private readonly Func<long, TRequest, TSnapshot> _snapshot;
        private KeyValuePair<long, TRequest> _winner;
        private KeyValuePair<long, TRequest> _fallback;
        private bool _dispatching;

        internal PresentationRequests(string domain, Func<TRequest, int> priority, Func<long, TRequest, TSnapshot> snapshot)
        {
            _domain = domain;
            _priority = priority;
            _snapshot = snapshot;
        }

        internal int Count => _active.Count;
        internal bool Contains(long tokenId) => _active.ContainsKey(tokenId);
        internal TSnapshot Effective { get; private set; }

        internal void ValidateAcquire(TRequest request)
        {
            ThrowIfDispatching();
            if (request == null) throw new ArgumentNullException(nameof(request));
        }

        internal void Add(long tokenId, TRequest request, Action<TSnapshot, TSnapshot> changed)
        {
            _active.Add(tokenId, request);
            var candidate = new KeyValuePair<long, TRequest>(tokenId, request);
            if (_winner.Value != null && !Wins(tokenId, _priority(request), _winner.Key, _priority(_winner.Value)))
            {
                // A queued request may outrank the displaced winner.
                _fallback = default;
                return;
            }

            var previous = _winner;
            try
            {
                SetWinner(candidate, changed);
                _fallback = previous;
            }
            catch
            {
                _active.Remove(tokenId);
                SetWinner(previous, null);
                throw;
            }
        }

        internal void Release(long tokenId, Action<TSnapshot, TSnapshot> changed, bool rollbackOnError)
        {
            ThrowIfDispatching();
            if (!_active.Remove(tokenId)) return;
            if (tokenId == _fallback.Key) _fallback = default;
            if (tokenId != _winner.Key) return;

            var previous = _winner;
            var next = _fallback;
            _fallback = default;
            if (next.Value == null && _active.Count > 0) next = FindSuccessor(previous);

            try
            {
                SetWinner(next, changed);
            }
            catch when (rollbackOnError)
            {
                _active.Add(tokenId, previous.Value);
                SetWinner(previous, null);
                throw;
            }
        }

        private KeyValuePair<long, TRequest> FindSuccessor(KeyValuePair<long, TRequest> previous)
        {
            // Tokens increase on acquire. At the same priority the immediate successor
            // is necessarily first in line, even if older lower-priority leases remain.
            if (previous.Key < long.MaxValue && _active.TryGetValue(previous.Key + 1, out var queued)
                && _priority(queued) == _priority(previous.Value))
                return new KeyValuePair<long, TRequest>(previous.Key + 1, queued);

            KeyValuePair<long, TRequest> next = default;
            int bestPriority = int.MinValue;
            foreach (var candidate in _active)
            {
                int priority = _priority(candidate.Value);
                if (next.Value != null && !Wins(candidate.Key, priority, next.Key, bestPriority)) continue;
                next = candidate;
                bestPriority = priority;
            }
            return next;
        }

        internal void CopyTo(List<TSnapshot> results, Comparison<TSnapshot> compareTokens)
        {
            if (results == null) throw new ArgumentNullException(nameof(results));
            results.Clear();
            foreach (var pair in _active) results.Add(_snapshot(pair.Key, pair.Value));
            results.Sort(compareTokens);
        }

        private static bool Wins(long token, int priority, long bestToken, int bestPriority)
        {
            return priority > bestPriority || (priority == bestPriority && token < bestToken);
        }

        private void SetWinner(KeyValuePair<long, TRequest> next, Action<TSnapshot, TSnapshot> changed)
        {
            var previous = Effective;
            _winner = next;
            Effective = next.Value == null ? default : _snapshot(next.Key, next.Value);
            if (changed == null) return;

            _dispatching = true;
            try
            {
                changed(previous, Effective);
            }
            finally
            {
                _dispatching = false;
            }
        }

        private void ThrowIfDispatching()
        {
            if (_dispatching)
            {
                throw new InvalidOperationException(
                    $"{_domain} presentation requests cannot be mutated during change dispatch.");
            }
        }
    }
}
