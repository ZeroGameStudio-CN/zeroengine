using System;
using System.Collections.Generic;

namespace ZeroEngine.Multiplayer.Replication
{
    /// <summary>
    /// Audience routing filter for replicated audio one-shots and loops.
    /// </summary>
    public enum ReplicatedAudioAudienceKind : byte
    {
        All = 0,
        LocalOwnerOnly = 1,
        RemoteObserversOnly = 2
    }

    /// <summary>
    /// Transport- and audio-backend-neutral session ledger for replicated one-shot deduplication
    /// and entity-scoped ref-counted continuous audio loops. Consumed by both
    /// <c>ZeroEngine.Multiplayer.Audio.ReplicatedAudioGate</c> and games with custom audio engines.
    /// </summary>
    public sealed class ReplicatedAudioSessionLedger<TKey>
    {
        private readonly SlidingWindowEventLedger _oneShotEvents = new();
        private readonly Dictionary<NetworkEntityKey, HashSet<TKey>> _activeLoopsByEntity = new();
        private readonly Dictionary<TKey, int> _loopRefCounts;
        private readonly IEqualityComparer<TKey> _keyComparer;
        private readonly Func<TKey, bool> _isValidKey;
        private uint _sessionEpoch;

        public ReplicatedAudioSessionLedger(
            IEqualityComparer<TKey> keyComparer = null,
            Func<TKey, bool> isValidKey = null)
        {
            _keyComparer = keyComparer ?? EqualityComparer<TKey>.Default;
            _loopRefCounts = new Dictionary<TKey, int>(_keyComparer);
            _isValidKey = isValidKey ?? (static key => key != null);
        }

        public uint SessionEpoch => _sessionEpoch;
        public int ActiveLoopEntityCount => _activeLoopsByEntity.Count;
        public int ActiveUniqueLoopCount => _loopRefCounts.Count;

        public void BeginEpoch(uint stateEpoch, List<TKey> stoppedLoops = null)
        {
            if (stateEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(stateEpoch));

            if (stateEpoch != _sessionEpoch)
            {
                StopAllLoops(stoppedLoops);
                _oneShotEvents.Reset();
                _sessionEpoch = stateEpoch;
            }
        }

        public void Reset(List<TKey> stoppedLoops = null)
        {
            StopAllLoops(stoppedLoops);
            _oneShotEvents.Reset();
            _sessionEpoch = 0u;
        }

        public bool TryAdvanceMonotonicEpoch(uint stateEpoch, List<TKey> stoppedLoops = null)
        {
            if (stateEpoch == 0u || stateEpoch < _sessionEpoch)
                return false;
            if (stateEpoch > _sessionEpoch)
                BeginEpoch(stateEpoch, stoppedLoops);
            return true;
        }

        public bool TryAcceptOneShot(
            uint stateEpoch,
            uint eventId,
            TKey key,
            bool isLocalOwner,
            ReplicatedAudioAudienceKind audience = ReplicatedAudioAudienceKind.All,
            List<TKey> stoppedLoopsOnEpochAdvance = null)
        {
            if (stateEpoch == 0u || eventId == 0u || !_isValidKey(key))
                return false;
            if (audience == ReplicatedAudioAudienceKind.LocalOwnerOnly && !isLocalOwner)
                return false;
            if (audience == ReplicatedAudioAudienceKind.RemoteObserversOnly && isLocalOwner)
                return false;
            if (!TryAdvanceMonotonicEpoch(stateEpoch, stoppedLoopsOnEpochAdvance))
                return false;
            return _oneShotEvents.TryAccept(eventId, out _);
        }

        public bool TryStartLoop(NetworkEntityKey entity, TKey key, out bool becameActive)
        {
            becameActive = false;
            if (!entity.IsValid || !_isValidKey(key))
                return false;

            if (!_activeLoopsByEntity.TryGetValue(entity, out HashSet<TKey> set))
            {
                set = new HashSet<TKey>(_keyComparer);
                _activeLoopsByEntity[entity] = set;
            }

            if (!set.Add(key))
                return false;

            _loopRefCounts.TryGetValue(key, out int count);
            _loopRefCounts[key] = count + 1;
            becameActive = count == 0;
            return true;
        }

        public bool TryStopLoop(NetworkEntityKey entity, TKey key, out bool becameInactive)
        {
            becameInactive = false;
            if (!entity.IsValid || !_isValidKey(key) || !_activeLoopsByEntity.TryGetValue(entity, out HashSet<TKey> set))
                return false;

            if (!set.Remove(key))
                return false;

            if (set.Count == 0)
                _activeLoopsByEntity.Remove(entity);

            becameInactive = ReleaseLoopRef(key);
            return true;
        }

        public int StopEntityLoops(NetworkEntityKey entity, List<TKey> becameInactiveKeys = null)
        {
            if (!entity.IsValid || !_activeLoopsByEntity.TryGetValue(entity, out HashSet<TKey> set))
                return 0;

            _activeLoopsByEntity.Remove(entity);
            int stopped = 0;
            foreach (TKey key in set)
            {
                if (ReleaseLoopRef(key))
                    becameInactiveKeys?.Add(key);
                stopped++;
            }

            return stopped;
        }

        public void StopAllLoops(List<TKey> stoppedKeys = null)
        {
            if (stoppedKeys != null)
            {
                foreach (TKey key in _loopRefCounts.Keys)
                    stoppedKeys.Add(key);
            }

            _activeLoopsByEntity.Clear();
            _loopRefCounts.Clear();
        }

        private bool ReleaseLoopRef(TKey key)
        {
            if (!_loopRefCounts.TryGetValue(key, out int count))
                return false;

            if (count <= 1)
            {
                _loopRefCounts.Remove(key);
                return true;
            }

            _loopRefCounts[key] = count - 1;
            return false;
        }
    }
}
