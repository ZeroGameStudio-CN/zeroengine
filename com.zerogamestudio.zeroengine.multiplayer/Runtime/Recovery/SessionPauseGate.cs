using System;

namespace ZeroEngine.Multiplayer.Recovery
{
    public readonly struct SessionPauseState
    {
        public SessionPauseState(
            SessionId sessionId,
            uint stateEpoch,
            ulong sequence,
            bool isPaused)
        {
            if (string.IsNullOrWhiteSpace(sessionId.Value))
                throw new ArgumentException("Session id is required.", nameof(sessionId));
            if (stateEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(stateEpoch));
            if (sequence == 0ul)
                throw new ArgumentOutOfRangeException(nameof(sequence));

            SessionId = sessionId;
            StateEpoch = stateEpoch;
            Sequence = sequence;
            IsPaused = isPaused;
        }

        public SessionId SessionId { get; }
        public uint StateEpoch { get; }
        public ulong Sequence { get; }
        public bool IsPaused { get; }
    }

    public enum SessionPauseError
    {
        None = 0,
        NotHost = 1,
        SessionMismatch = 2,
        EpochMismatch = 3,
        StaleSequence = 4,
        ConflictingDuplicate = 5
    }

    public sealed class SessionPauseGate
    {
        private readonly SessionId sessionId;
        private readonly uint stateEpoch;
        private ulong lastSequence;
        private bool isPaused;

        public SessionPauseGate(SessionId sessionId, uint stateEpoch)
        {
            if (string.IsNullOrWhiteSpace(sessionId.Value))
                throw new ArgumentException("Session id is required.", nameof(sessionId));
            if (stateEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(stateEpoch));
            this.sessionId = sessionId;
            this.stateEpoch = stateEpoch;
        }

        public ulong LastSequence => lastSequence;
        public bool IsPaused => isPaused;

        public bool TryApply(
            SessionPauseState next,
            bool senderIsHost,
            out SessionPauseError error)
        {
            if (!senderIsHost)
            {
                error = SessionPauseError.NotHost;
                return false;
            }
            if (next.SessionId != sessionId)
            {
                error = SessionPauseError.SessionMismatch;
                return false;
            }
            if (next.StateEpoch != stateEpoch)
            {
                error = SessionPauseError.EpochMismatch;
                return false;
            }
            if (next.Sequence < lastSequence)
            {
                error = SessionPauseError.StaleSequence;
                return false;
            }
            if (next.Sequence == lastSequence)
            {
                if (lastSequence != 0ul && next.IsPaused == isPaused)
                {
                    error = SessionPauseError.None;
                    return true;
                }
                error = SessionPauseError.ConflictingDuplicate;
                return false;
            }

            lastSequence = next.Sequence;
            isPaused = next.IsPaused;
            error = SessionPauseError.None;
            return true;
        }
    }
}
