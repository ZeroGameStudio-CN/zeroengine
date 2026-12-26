using System;
using System.Collections.Generic;

namespace ZeroEngine.Multiplayer.Recovery
{
    /// <summary>Tracks completion against the current active roster. Dormant players stop blocking the gate.</summary>
    public sealed class ActivePlayerWaitSet<TPlayer>
    {
        private readonly Func<TPlayer, bool> _isValid;
        private HashSet<TPlayer> _required = new();
        private readonly HashSet<TPlayer> _completed = new();

        public ActivePlayerWaitSet(Func<TPlayer, bool> isValid)
        {
            _isValid = isValid ?? throw new ArgumentNullException(nameof(isValid));
        }

        public int RequiredCount => _required.Count;
        public int CompletedCount => _completed.Count;
        public bool IsSatisfied => _completed.Count == _required.Count;

        public void Reset(IReadOnlyList<TPlayer> activePlayers)
        {
            if (activePlayers == null)
                throw new ArgumentNullException(nameof(activePlayers));
            if (!TryReset(activePlayers))
                throw new ArgumentException("Active players must be valid and unique.", nameof(activePlayers));
        }

        internal bool TryReset(IReadOnlyList<TPlayer> activePlayers)
        {
            var next = new HashSet<TPlayer>();
            for (int i = 0; i < activePlayers.Count; i++)
            {
                TPlayer player = activePlayers[i];
                if (!_isValid(player) || !next.Add(player))
                    return false;
            }

            _required = next;
            _completed.Clear();
            return true;
        }

        public bool Contains(TPlayer player) => _required.Contains(player);

        public bool IsCompleted(TPlayer player) => _completed.Contains(player);

        public int CopyPending(List<TPlayer> destination)
        {
            if (destination == null)
                throw new ArgumentNullException(nameof(destination));
            destination.Clear();
            int added = 0;
            foreach (TPlayer player in _required)
            {
                if (!_completed.Contains(player))
                {
                    destination.Add(player);
                    added++;
                }
            }
            return added;
        }

        public bool TryMarkCompleted(TPlayer player) => _required.Contains(player) && _completed.Add(player);

        public bool MarkDormant(TPlayer player)
        {
            _completed.Remove(player);
            return _required.Remove(player);
        }
    }
}
