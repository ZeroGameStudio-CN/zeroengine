using System;
using System.Collections.Generic;
using ZeroEngine.Multiplayer.Recovery;

namespace ZeroEngine.Multiplayer.Session
{
    public enum RoomTransitionAbortReason : byte
    {
        None = 0,
        HostCancelled = 1,
        PrepareTimeout = 2,
        CheckpointFailed = 3,
        AllPlayersDisconnected = 4,
        InvalidState = 5
    }

    public sealed class RoomTransitionProposal
    {
        public RoomTransitionProposal(
            RoomTransitionIdentity identity,
            string targetRoomId,
            ulong deterministicSeed = 0ul,
            int choiceIndex = -1,
            byte[] metadataPayload = null)
        {
            if (!identity.IsValid)
                throw new ArgumentException("Room transition identity is invalid.", nameof(identity));
            if (string.IsNullOrWhiteSpace(targetRoomId))
                throw new ArgumentException("Target room id is required.", nameof(targetRoomId));

            Identity = identity;
            TargetRoomId = targetRoomId.Trim();
            DeterministicSeed = deterministicSeed;
            ChoiceIndex = choiceIndex;
            MetadataPayload = metadataPayload == null || metadataPayload.Length == 0
                ? Array.Empty<byte>()
                : (byte[])metadataPayload.Clone();
        }

        public RoomTransitionIdentity Identity { get; }
        public string TargetRoomId { get; }
        public ulong DeterministicSeed { get; }
        public int ChoiceIndex { get; }
        public byte[] MetadataPayload { get; }
    }

    /// <summary>
    /// Complete deadline-aware 2PC room transition + unanimous door/target choice controller.
    /// Composes TwoPhaseTransitionGate and UnanimousChoiceGate with abort/timeout/disconnect decisions
    /// so game coordinators never hand-write transition deadlock recovery.
    /// </summary>
    public sealed class RoomTransitionSessionController
    {
        private readonly TwoPhaseTransitionGate<string, RoomTransitionProposal> _gate;
        private readonly UnanimousChoiceGate<string> _choiceGate;
        private double _prepareDeadlineSeconds = double.PositiveInfinity;

        public RoomTransitionSessionController(int maxPlayers = 8, int maxChoices = 16)
        {
            _gate = new TwoPhaseTransitionGate<string, RoomTransitionProposal>(
                validPlayer: player => !string.IsNullOrWhiteSpace(player),
                identify: proposal => proposal.Identity);
            _choiceGate = new UnanimousChoiceGate<string>(
                validPlayer: player => !string.IsNullOrWhiteSpace(player),
                maximumPlayers: maxPlayers,
                maximumChoices: maxChoices);
        }

        public RoomTransitionPhase Phase => _gate.Phase;
        public RoomTransitionProposal CurrentProposal => _gate.Current;
        public RoomTransitionAbortReason LastAbortReason { get; private set; }
        public int ActiveCount => _gate.ActiveCount;
        public int ReadyCount => _gate.ReadyCount;
        public int DormantCount => _gate.DormantCount;
        public bool CanWriteCheckpoint => _gate.CanWriteCheckpoint;
        public uint ChoiceRevision => _choiceGate.Revision;

        public bool TryBeginChoiceStep(ulong sourceCheckpointSequence, int stepIndex, IReadOnlyList<string> activePlayers) =>
            _choiceGate.TryBeginStep(sourceCheckpointSequence, stepIndex, activePlayers);

        public bool TrySubmitChoice(
            ulong sourceCheckpointSequence,
            int stepIndex,
            string playerId,
            uint intentSequence,
            int choiceIndex,
            int choiceCount,
            out bool reachedConsensus,
            out int consensusChoiceIndex)
        {
            reachedConsensus = false;
            consensusChoiceIndex = -1;
            if (!_choiceGate.TrySelect(sourceCheckpointSequence, stepIndex, playerId, intentSequence, choiceIndex, choiceCount))
                return false;

            reachedConsensus = _choiceGate.TryGetConsensus(out consensusChoiceIndex);
            return true;
        }

        public int GetChoiceForPlayer(string playerId) => _choiceGate.GetChoice(playerId);

        public bool TryBeginPrepare(
            RoomTransitionProposal proposal,
            IReadOnlyList<string> activePlayers,
            double nowSeconds,
            double prepareTimeoutSeconds,
            out RoomTransitionError error)
        {
            if (prepareTimeoutSeconds <= 0d || double.IsNaN(prepareTimeoutSeconds) || double.IsInfinity(prepareTimeoutSeconds))
            {
                error = RoomTransitionError.InvalidDescriptor;
                return false;
            }

            if (!_gate.TryPrepare(proposal, activePlayers, out error))
                return false;

            LastAbortReason = RoomTransitionAbortReason.None;
            _prepareDeadlineSeconds = nowSeconds + prepareTimeoutSeconds;
            return true;
        }

        public bool TryAcknowledgePrepare(uint stateEpoch, string transitionId, string playerId, out RoomTransitionError error) =>
            _gate.TryMarkReady(stateEpoch, transitionId, playerId, out error);

        public bool TryHandlePlayerDisconnected(
            uint stateEpoch,
            string transitionId,
            string playerId,
            out bool canWriteCheckpointNow,
            out bool abortedAllDisconnected,
            out RoomTransitionError error)
        {
            canWriteCheckpointNow = false;
            abortedAllDisconnected = false;

            if (!_gate.TryMarkDormant(stateEpoch, transitionId, playerId, out error))
                return false;

            if (_gate.ActiveCount == 0)
            {
                TryAbort(RoomTransitionAbortReason.AllPlayersDisconnected);
                abortedAllDisconnected = true;
                return true;
            }

            canWriteCheckpointNow = _gate.CanWriteCheckpoint;
            return true;
        }

        public bool Tick(double nowSeconds, out RoomTransitionAbortReason timedOutReason)
        {
            timedOutReason = RoomTransitionAbortReason.None;
            if (_gate.Phase != RoomTransitionPhase.Preparing)
                return false;

            if (nowSeconds < _prepareDeadlineSeconds)
                return false;

            TryAbort(RoomTransitionAbortReason.PrepareTimeout);
            timedOutReason = RoomTransitionAbortReason.PrepareTimeout;
            return true;
        }

        public bool TryBeginCheckpoint(uint stateEpoch, string transitionId, out RoomTransitionError error)
        {
            if (!_gate.TryBeginCheckpoint(stateEpoch, transitionId, out error))
                return false;

            _prepareDeadlineSeconds = double.PositiveInfinity;
            return true;
        }

        public bool TryMarkCheckpointWritten(uint stateEpoch, string transitionId, ulong checkpointSequence, out RoomTransitionError error) =>
            _gate.TryMarkCheckpointWritten(stateEpoch, transitionId, checkpointSequence, out error);

        public bool TryCommit(uint stateEpoch, string transitionId, ulong checkpointSequence, out RoomTransitionError error)
        {
            if (!_gate.TryCommit(stateEpoch, transitionId, checkpointSequence, out error))
                return false;

            _prepareDeadlineSeconds = double.PositiveInfinity;
            return true;
        }

        public bool TryAcceptRemoteCommit(uint stateEpoch, string transitionId, ulong checkpointSequence, out RoomTransitionError error)
        {
            if (!_gate.TryAcceptRemoteCommit(stateEpoch, transitionId, checkpointSequence, out error))
                return false;

            _prepareDeadlineSeconds = double.PositiveInfinity;
            return true;
        }

        public bool TryAbort(RoomTransitionAbortReason reason)
        {
            if (_gate.Current == null || _gate.Phase == RoomTransitionPhase.Committed)
                return false;

            LastAbortReason = reason == RoomTransitionAbortReason.None ? RoomTransitionAbortReason.HostCancelled : reason;
            _prepareDeadlineSeconds = double.PositiveInfinity;
            _gate.Fail();
            return true;
        }

        public void ResetChoices() => _choiceGate.Reset();
    }

    /// <summary>
    /// Host-owned pause reason stack and client-verified pause mirror built over SessionPauseGate.
    /// </summary>
    public sealed class CoopSessionPauseController
    {
        private readonly SessionId _sessionId;
        private readonly uint _stateEpoch;
        private readonly SessionPauseGate _gate;
        private readonly HashSet<string> _activeReasons = new(StringComparer.Ordinal);
        private ulong _hostSequence;

        public CoopSessionPauseController(SessionId sessionId, uint stateEpoch)
        {
            _gate = new SessionPauseGate(sessionId, stateEpoch);
            _sessionId = sessionId;
            _stateEpoch = stateEpoch;
        }

        public bool IsPaused => _gate.IsPaused;
        public ulong LastSequence => _gate.LastSequence;
        public int ActiveReasonCount => _activeReasons.Count;

        public bool TryAcquireHostPauseReason(string reasonKey, out SessionPauseState publishedState)
        {
            publishedState = default;
            if (string.IsNullOrWhiteSpace(reasonKey))
                return false;

            bool wasPaused = _activeReasons.Count > 0;
            if (!_activeReasons.Add(reasonKey.Trim()) || wasPaused)
                return false;

            publishedState = PublishHostState(isPaused: true);
            return true;
        }

        public bool TryReleaseHostPauseReason(string reasonKey, out SessionPauseState publishedState)
        {
            publishedState = default;
            if (string.IsNullOrWhiteSpace(reasonKey))
                return false;

            if (!_activeReasons.Remove(reasonKey.Trim()) || _activeReasons.Count > 0)
                return false;

            publishedState = PublishHostState(isPaused: false);
            return true;
        }

        public bool TryClearAllHostReasons(out SessionPauseState publishedState)
        {
            publishedState = default;
            if (_activeReasons.Count == 0)
                return false;

            _activeReasons.Clear();
            publishedState = PublishHostState(isPaused: false);
            return true;
        }

        public bool TryApplyRemote(SessionPauseState incoming, bool senderIsHost, out SessionPauseError error) =>
            _gate.TryApply(incoming, senderIsHost, out error);

        private SessionPauseState PublishHostState(bool isPaused)
        {
            _hostSequence = _hostSequence == ulong.MaxValue ? 1ul : _hostSequence + 1ul;
            var next = new SessionPauseState(_sessionId, _stateEpoch, _hostSequence, isPaused);
            _gate.TryApply(next, senderIsHost: true, out _);
            return next;
        }
    }
}
