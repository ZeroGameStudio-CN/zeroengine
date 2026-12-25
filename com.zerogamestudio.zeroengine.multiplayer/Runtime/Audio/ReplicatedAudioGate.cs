#if ZE_MULTIPLAYER_HAS_AUDIO
using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.Audio;
using ZeroEngine.Multiplayer.Replication;

namespace ZeroEngine.Multiplayer.Audio
{
    public enum ReplicatedAudioAudience : byte
    {
        All = 0,
        LocalOwnerOnly = 1,
        RemoteObserversOnly = 2
    }

    /// <summary>
    /// Deduplicates replicated one-shot audio events by session epoch and event ID, and manages
    /// continuous entity-scoped audio leases over <see cref="IAudioEventService"/>.
    /// </summary>
    public sealed class ReplicatedAudioGate
    {
        private readonly IAudioEventService _audio;
        private readonly SlidingWindowEventLedger _oneShotEvents = new();
        private readonly Dictionary<NetworkEntityKey, HashSet<AudioEventId>> _activeLoops = new();
        private readonly Dictionary<AudioEventId, int> _loopRefCounts = new();
        private uint _sessionEpoch;

        public ReplicatedAudioGate(IAudioEventService audio)
        {
            _audio = audio ?? throw new ArgumentNullException(nameof(audio));
        }

        public uint SessionEpoch => _sessionEpoch;
        public int ActiveLoopEntityCount => _activeLoops.Count;

        public void BeginEpoch(uint stateEpoch)
        {
            if (stateEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(stateEpoch));

            if (stateEpoch != _sessionEpoch)
            {
                StopAllLoops();
                _oneShotEvents.Reset();
                _sessionEpoch = stateEpoch;
            }
        }

        public bool TryPlayOneShot(
            uint stateEpoch,
            uint eventId,
            AudioEventId audioEvent,
            Vector3 worldPosition,
            bool isLocalOwner,
            ReplicatedAudioAudience audience = ReplicatedAudioAudience.All)
        {
            if (stateEpoch == 0u || eventId == 0u || string.IsNullOrWhiteSpace(audioEvent.Value))
                return false;

            if (audience == ReplicatedAudioAudience.LocalOwnerOnly && !isLocalOwner)
                return false;
            if (audience == ReplicatedAudioAudience.RemoteObserversOnly && isLocalOwner)
                return false;

            if (stateEpoch < _sessionEpoch)
                return false;
            if (stateEpoch > _sessionEpoch)
                BeginEpoch(stateEpoch);

            if (!_oneShotEvents.TryAccept(eventId, out _))
                return false;

            _audio.Play(audioEvent, worldPosition);
            return true;
        }

        public bool TryStartLoop(NetworkEntityKey entity, AudioEventId audioEvent, Vector3 worldPosition)
        {
            if (!entity.IsValid || string.IsNullOrWhiteSpace(audioEvent.Value))
                return false;

            if (!_activeLoops.TryGetValue(entity, out HashSet<AudioEventId> set))
            {
                set = new HashSet<AudioEventId>();
                _activeLoops[entity] = set;
            }

            if (!set.Add(audioEvent))
                return false;

            _loopRefCounts.TryGetValue(audioEvent, out int count);
            _loopRefCounts[audioEvent] = count + 1;
            if (count == 0)
                _audio.Play(audioEvent, worldPosition);
            return true;
        }

        public bool TryStopLoop(NetworkEntityKey entity, AudioEventId audioEvent)
        {
            if (!entity.IsValid || !_activeLoops.TryGetValue(entity, out HashSet<AudioEventId> set))
                return false;

            if (!set.Remove(audioEvent))
                return false;

            if (set.Count == 0)
                _activeLoops.Remove(entity);

            ReleaseLoopRef(audioEvent);
            return true;
        }

        public int StopEntityLoops(NetworkEntityKey entity)
        {
            if (!entity.IsValid || !_activeLoops.TryGetValue(entity, out HashSet<AudioEventId> set))
                return 0;

            _activeLoops.Remove(entity);
            int stopped = 0;
            foreach (AudioEventId id in set)
            {
                ReleaseLoopRef(id);
                stopped++;
            }

            return stopped;
        }

        public void StopAllLoops()
        {
            foreach (AudioEventId id in _loopRefCounts.Keys)
                _audio.Stop(id);

            _activeLoops.Clear();
            _loopRefCounts.Clear();
        }

        private void ReleaseLoopRef(AudioEventId id)
        {
            if (!_loopRefCounts.TryGetValue(id, out int count))
                return;
            if (count <= 1)
            {
                _loopRefCounts.Remove(id);
                _audio.Stop(id);
            }
            else
            {
                _loopRefCounts[id] = count - 1;
            }
        }
    }
}
#endif
