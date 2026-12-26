using System;
using System.Collections.Generic;

namespace ZeroEngine.Multiplayer.Recovery
{
    public enum RoomTransitionPhase
    {
        Idle = 0,
        Preparing = 1,
        WritingCheckpoint = 2,
        Committing = 3,
        Committed = 4,
        Failed = 5
    }

    public enum RoomTransitionError
    {
        None = 0,
        InvalidDescriptor = 1,
        Busy = 2,
        StaleEpoch = 3,
        StaleTransition = 4,
        PlayerNotActive = 5,
        ActivePlayersNotReady = 6,
        CheckpointNotWritten = 7,
        InvalidPhase = 8,
        ContentFingerprintMismatch = 9,
        NegativeAckRejected = 10,
        HostNotReady = 11
    }

    public readonly struct RoomTransitionIdentity
    {
        public RoomTransitionIdentity(SessionId sessionId, uint stateEpoch, string transitionId, ulong checkpointSequence)
        {
            SessionId = sessionId;
            StateEpoch = stateEpoch;
            TransitionId = transitionId;
            CheckpointSequence = checkpointSequence;
        }

        public SessionId SessionId { get; }
        public uint StateEpoch { get; }
        public string TransitionId { get; }
        public ulong CheckpointSequence { get; }
        public bool IsValid => !string.IsNullOrWhiteSpace(SessionId.Value) && StateEpoch != 0 &&
                               !string.IsNullOrWhiteSpace(TransitionId) && CheckpointSequence != 0;
    }

    /// <summary>Guards room readiness and checkpoint-before-commit ordering. Consumers own the descriptor and loading.</summary>
    public sealed class TwoPhaseTransitionGate<TPlayer, TDescriptor> where TDescriptor : class
    {
        private readonly Func<TDescriptor, RoomTransitionIdentity> identify;
        private readonly ActivePlayerWaitSet<TPlayer> activePlayers;
        private readonly HashSet<TPlayer> dormantPlayers = new();
        private RoomTransitionIdentity currentIdentity;
        private uint lastCommittedEpoch;
        private ulong lastCommittedSequence;

        public TwoPhaseTransitionGate(Func<TPlayer, bool> validPlayer, Func<TDescriptor, RoomTransitionIdentity> identify)
        {
            activePlayers = new ActivePlayerWaitSet<TPlayer>(validPlayer);
            this.identify = identify ?? throw new ArgumentNullException(nameof(identify));
        }

        public RoomTransitionPhase Phase { get; private set; }
        public TDescriptor Current { get; private set; }
        public int ActiveCount => activePlayers.RequiredCount;
        public int ReadyCount => activePlayers.CompletedCount;
        public int DormantCount => dormantPlayers.Count;
        public uint LastCommittedEpoch => lastCommittedEpoch;
        public ulong LastCommittedSequence => lastCommittedSequence;
        public string LastNegativeAckReason { get; private set; } = string.Empty;
        public bool CanWriteCheckpoint => Phase == RoomTransitionPhase.Preparing &&
                                          ActiveCount > 0 && activePlayers.IsSatisfied;

        public bool TryPrepare(TDescriptor descriptor, IReadOnlyList<TPlayer> requiredActivePlayers,
            out RoomTransitionError error)
        {
            if (descriptor == null || requiredActivePlayers == null || requiredActivePlayers.Count == 0)
                return Reject(RoomTransitionError.InvalidDescriptor, out error);

            RoomTransitionIdentity next = identify(descriptor);
            if (!next.IsValid)
                return Reject(RoomTransitionError.InvalidDescriptor, out error);

            if (next.SessionId == currentIdentity.SessionId &&
                MatchesIdentity(next.StateEpoch, next.TransitionId, next.CheckpointSequence) &&
                Phase != RoomTransitionPhase.Committed && Phase != RoomTransitionPhase.Failed)
                return Accept(out error);

            if (Phase == RoomTransitionPhase.Preparing || Phase == RoomTransitionPhase.WritingCheckpoint ||
                Phase == RoomTransitionPhase.Committing)
                return Reject(RoomTransitionError.Busy, out error);
            if (next.StateEpoch < lastCommittedEpoch)
                return Reject(RoomTransitionError.StaleEpoch, out error);
            if (next.StateEpoch == lastCommittedEpoch && next.CheckpointSequence <= lastCommittedSequence)
                return Reject(RoomTransitionError.StaleTransition, out error);
            if (!activePlayers.TryReset(requiredActivePlayers))
                return Reject(RoomTransitionError.InvalidDescriptor, out error);

            dormantPlayers.Clear();
            LastNegativeAckReason = string.Empty;
            Current = descriptor;
            currentIdentity = next;
            Phase = RoomTransitionPhase.Preparing;
            return Accept(out error);
        }

        public bool TryMarkReady(uint stateEpoch, string transitionId, TPlayer player, out RoomTransitionError error)
        {
            if (!MatchesCurrent(stateEpoch, transitionId, out error))
                return false;
            if (Phase != RoomTransitionPhase.Preparing)
                return Reject(RoomTransitionError.InvalidPhase, out error);
            if (!activePlayers.Contains(player))
                return Reject(RoomTransitionError.PlayerNotActive, out error);

            activePlayers.TryMarkCompleted(player);
            return Accept(out error);
        }

        public bool TryMarkDormant(uint stateEpoch, string transitionId, TPlayer player, out RoomTransitionError error)
        {
            if (!MatchesCurrent(stateEpoch, transitionId, out error))
                return false;
            if (Phase != RoomTransitionPhase.Preparing)
                return Reject(RoomTransitionError.InvalidPhase, out error);
            if (dormantPlayers.Contains(player))
                return Accept(out error);
            if (!activePlayers.MarkDormant(player))
                return Reject(RoomTransitionError.PlayerNotActive, out error);

            dormantPlayers.Add(player);
            return Accept(out error);
        }

        public bool TryBeginCheckpoint(uint stateEpoch, string transitionId, out RoomTransitionError error)
        {
            if (!MatchesCurrent(stateEpoch, transitionId, out error))
                return false;
            if (Phase == RoomTransitionPhase.WritingCheckpoint)
                return Accept(out error);
            if (!CanWriteCheckpoint)
                return Reject(RoomTransitionError.ActivePlayersNotReady, out error);

            Phase = RoomTransitionPhase.WritingCheckpoint;
            return Accept(out error);
        }

        public bool TryMarkCheckpointWritten(uint stateEpoch, string transitionId, ulong checkpointSequence,
            out RoomTransitionError error)
        {
            if (!MatchesCheckpoint(stateEpoch, transitionId, checkpointSequence, out error))
                return false;
            if (Phase == RoomTransitionPhase.Committing)
                return Accept(out error);
            if (Phase != RoomTransitionPhase.WritingCheckpoint)
                return Reject(RoomTransitionError.InvalidPhase, out error);

            Phase = RoomTransitionPhase.Committing;
            return Accept(out error);
        }

        public bool TryCommit(uint stateEpoch, string transitionId, ulong checkpointSequence,
            out RoomTransitionError error)
        {
            if (!MatchesCheckpoint(stateEpoch, transitionId, checkpointSequence, out error))
                return false;
            if (Phase == RoomTransitionPhase.Committed)
                return Accept(out error);
            if (Phase != RoomTransitionPhase.Committing)
                return Reject(RoomTransitionError.CheckpointNotWritten, out error);

            CompleteCommit();
            return Accept(out error);
        }

        public bool TryAcceptRemoteCommit(uint stateEpoch, string transitionId, ulong checkpointSequence,
            out RoomTransitionError error)
        {
            if (!MatchesCheckpoint(stateEpoch, transitionId, checkpointSequence, out error))
                return false;
            if (Phase == RoomTransitionPhase.Committed)
                return Accept(out error);
            if (!CanWriteCheckpoint)
                return Reject(RoomTransitionError.ActivePlayersNotReady, out error);

            CompleteCommit();
            return Accept(out error);
        }

        public bool TryMarkPendingGuestsDormant(
            uint stateEpoch,
            string transitionId,
            TPlayer hostPlayer,
            List<TPlayer> markedDormant,
            out RoomTransitionError error)
        {
            markedDormant?.Clear();
            if (!MatchesCurrent(stateEpoch, transitionId, out error))
                return false;
            if (Phase != RoomTransitionPhase.Preparing)
                return Reject(RoomTransitionError.InvalidPhase, out error);
            if (!activePlayers.Contains(hostPlayer) || !activePlayers.IsCompleted(hostPlayer))
                return Reject(RoomTransitionError.HostNotReady, out error);

            var pending = new List<TPlayer>();
            activePlayers.CopyPending(pending);
            var comparer = EqualityComparer<TPlayer>.Default;
            for (int i = 0; i < pending.Count; i++)
            {
                TPlayer guest = pending[i];
                if (comparer.Equals(guest, hostPlayer))
                    continue;
                if (activePlayers.MarkDormant(guest))
                {
                    dormantPlayers.Add(guest);
                    markedDormant?.Add(guest);
                }
            }

            return Accept(out error);
        }

        public bool TryRecordNegativeAck(
            uint stateEpoch,
            string transitionId,
            TPlayer player,
            string reason,
            out RoomTransitionError error)
        {
            if (!MatchesCurrent(stateEpoch, transitionId, out error))
                return false;
            if (Phase != RoomTransitionPhase.Preparing)
                return Reject(RoomTransitionError.InvalidPhase, out error);
            if (!activePlayers.Contains(player) && !dormantPlayers.Contains(player))
                return Reject(RoomTransitionError.PlayerNotActive, out error);

            LastNegativeAckReason = string.IsNullOrWhiteSpace(reason) ? "NegativeAck" : reason.Trim();
            Phase = RoomTransitionPhase.Failed;
            return Accept(out error);
        }

        public bool TryRollbackUncommittedCheckpoint(
            uint stateEpoch,
            string transitionId,
            out RoomTransitionError error)
        {
            if (!MatchesCurrent(stateEpoch, transitionId, out error))
                return false;
            if (Phase != RoomTransitionPhase.WritingCheckpoint && Phase != RoomTransitionPhase.Committing)
                return Reject(RoomTransitionError.InvalidPhase, out error);

            // Preserve lastCommittedEpoch/lastCommittedSequence untouched so uncommitted checkpoints never advance authority.
            Phase = RoomTransitionPhase.Failed;
            return Accept(out error);
        }

        public void Fail()
        {
            if (Current != null && Phase != RoomTransitionPhase.Committed)
                Phase = RoomTransitionPhase.Failed;
        }

        private bool MatchesCurrent(uint stateEpoch, string transitionId, out RoomTransitionError error)
        {
            if (Current == null)
                return Reject(RoomTransitionError.InvalidPhase, out error);
            if (currentIdentity.StateEpoch != stateEpoch)
                return Reject(RoomTransitionError.StaleEpoch, out error);
            if (!string.Equals(currentIdentity.TransitionId, transitionId, StringComparison.Ordinal))
                return Reject(RoomTransitionError.StaleTransition, out error);

            return Accept(out error);
        }

        private bool MatchesCheckpoint(uint stateEpoch, string transitionId, ulong sequence, out RoomTransitionError error)
        {
            if (!MatchesCurrent(stateEpoch, transitionId, out error))
                return false;
            if (currentIdentity.CheckpointSequence != sequence)
                return Reject(RoomTransitionError.StaleTransition, out error);

            return true;
        }

        private bool MatchesIdentity(uint epoch, string id, ulong sequence) => Current != null &&
            currentIdentity.StateEpoch == epoch && currentIdentity.CheckpointSequence == sequence &&
            string.Equals(currentIdentity.TransitionId, id, StringComparison.Ordinal);

        private void CompleteCommit()
        {
            Phase = RoomTransitionPhase.Committed;
            lastCommittedEpoch = currentIdentity.StateEpoch;
            lastCommittedSequence = currentIdentity.CheckpointSequence;
        }

        private static bool Accept(out RoomTransitionError error)
        {
            error = RoomTransitionError.None;
            return true;
        }

        private static bool Reject(RoomTransitionError reason, out RoomTransitionError error)
        {
            error = reason;
            return false;
        }
    }
}
