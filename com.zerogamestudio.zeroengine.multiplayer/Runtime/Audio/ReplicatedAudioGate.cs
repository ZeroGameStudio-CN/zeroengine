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
    /// Delegates epoch, one-shot sliding window, and ref-counted loop state to
    /// <see cref="ReplicatedAudioSessionLedger{TKey}"/>.
    /// </summary>
    public sealed class ReplicatedAudioGate
    {
        private readonly IAudioEventService _audio;
        private readonly ReplicatedAudioSessionLedger<AudioEventId> _ledger;
        private readonly List<AudioEventId> _stoppedScratch = new();

        public ReplicatedAudioGate(IAudioEventService audio)
        {
            _audio = audio ?? throw new ArgumentNullException(nameof(audio));
            _ledger = new ReplicatedAudioSessionLedger<AudioEventId>(
                isValidKey: static id => !string.IsNullOrWhiteSpace(id.Value));
        }

        public uint SessionEpoch => _ledger.SessionEpoch;
        public int ActiveLoopEntityCount => _ledger.ActiveLoopEntityCount;

        public void BeginEpoch(uint stateEpoch)
        {
            _stoppedScratch.Clear();
            _ledger.BeginEpoch(stateEpoch, _stoppedScratch);
            StopDrainedLoops();
        }

        public bool TryPlayOneShot(
            uint stateEpoch,
            uint eventId,
            AudioEventId audioEvent,
            Vector3 worldPosition,
            bool isLocalOwner,
            ReplicatedAudioAudience audience = ReplicatedAudioAudience.All)
        {
            _stoppedScratch.Clear();
            bool accepted = _ledger.TryAcceptOneShot(
                stateEpoch,
                eventId,
                audioEvent,
                isLocalOwner,
                (ReplicatedAudioAudienceKind)(byte)audience,
                _stoppedScratch);
            StopDrainedLoops();
            if (!accepted)
                return false;

            _audio.Play(audioEvent, worldPosition);
            return true;
        }

        public bool TryStartLoop(NetworkEntityKey entity, AudioEventId audioEvent, Vector3 worldPosition)
        {
            if (!_ledger.TryStartLoop(entity, audioEvent, out bool becameActive))
                return false;

            if (becameActive)
                _audio.Play(audioEvent, worldPosition);
            return true;
        }

        public bool TryStopLoop(NetworkEntityKey entity, AudioEventId audioEvent)
        {
            if (!_ledger.TryStopLoop(entity, audioEvent, out bool becameInactive))
                return false;

            if (becameInactive)
                _audio.Stop(audioEvent);
            return true;
        }

        public int StopEntityLoops(NetworkEntityKey entity)
        {
            _stoppedScratch.Clear();
            int stopped = _ledger.StopEntityLoops(entity, _stoppedScratch);
            StopDrainedLoops();
            return stopped;
        }

        public void StopAllLoops()
        {
            _stoppedScratch.Clear();
            _ledger.StopAllLoops(_stoppedScratch);
            StopDrainedLoops();
        }

        private void StopDrainedLoops()
        {
            for (int i = 0; i < _stoppedScratch.Count; i++)
                _audio.Stop(_stoppedScratch[i]);
            _stoppedScratch.Clear();
        }
    }
}
#endif
