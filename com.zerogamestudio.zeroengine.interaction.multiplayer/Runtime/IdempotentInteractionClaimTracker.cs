using System;
using System.Collections.Generic;
using ZeroEngine.Multiplayer.Replication;

namespace ZeroEngine.Interaction.Multiplayer
{
    public enum InteractionClaimDecision : byte
    {
        Accepted = 0,
        DuplicateAccepted = 1,
        AlreadyClaimedByOther = 2,
        TargetNotRegistered = 3,
        TargetRetired = 4,
        UnauthorizedActor = 5,
        StaleEpoch = 6,
        InvalidRequest = 7
    }

    public readonly struct InteractionClaimOutcome
    {
        public InteractionClaimOutcome(
            InteractionClaimDecision decision,
            NetworkEntityKey target,
            NetworkEntityKey winnerActor,
            ulong requestId,
            string rewardKey)
        {
            Decision = decision;
            Target = target;
            WinnerActor = winnerActor;
            RequestId = requestId;
            RewardKey = rewardKey ?? string.Empty;
        }

        public InteractionClaimDecision Decision { get; }
        public NetworkEntityKey Target { get; }
        public NetworkEntityKey WinnerActor { get; }
        public ulong RequestId { get; }
        public string RewardKey { get; }
        public bool IsSuccess => Decision == InteractionClaimDecision.Accepted || Decision == InteractionClaimDecision.DuplicateAccepted;
    }

    /// <summary>
    /// SDK-neutral, idempotent claim-contention and retry ledger for authoritative world pickups
    /// and single-winner interactables. Replays of the same (actor, requestId) return
    /// <see cref="InteractionClaimDecision.DuplicateAccepted"/> without granting twice.
    /// </summary>
    public sealed class IdempotentInteractionClaimTracker
    {
        private sealed class TargetClaimEntry
        {
            public TargetClaimEntry(NetworkEntityKey restrictedOwner, string rewardKey)
            {
                RestrictedOwner = restrictedOwner;
                RewardKey = rewardKey ?? string.Empty;
            }

            public NetworkEntityKey RestrictedOwner { get; }
            public string RewardKey { get; }
            public bool Claimed { get; set; }
            public bool Retired { get; set; }
            public NetworkEntityKey WinnerActor { get; set; }
            public ulong WinningRequestId { get; set; }
        }

        private readonly Dictionary<NetworkEntityKey, TargetClaimEntry> _targets = new();
        private readonly Dictionary<(NetworkEntityKey Actor, ulong RequestId), InteractionClaimOutcome> _requestHistory = new();
        private readonly Queue<(NetworkEntityKey Actor, ulong RequestId)> _historyOrder = new();
        private readonly int _maxHistoryEntries;

        public IdempotentInteractionClaimTracker(uint stateEpoch, int maxHistoryEntries = 512)
        {
            if (stateEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(stateEpoch));
            if (maxHistoryEntries < 16)
                throw new ArgumentOutOfRangeException(nameof(maxHistoryEntries));

            StateEpoch = stateEpoch;
            _maxHistoryEntries = maxHistoryEntries;
        }

        public uint StateEpoch { get; private set; }
        public int ActiveTargetCount => _targets.Count;

        public void ResetForEpoch(uint nextEpoch)
        {
            if (nextEpoch <= StateEpoch)
                throw new ArgumentOutOfRangeException(nameof(nextEpoch));

            StateEpoch = nextEpoch;
            _targets.Clear();
            _requestHistory.Clear();
            _historyOrder.Clear();
        }

        public bool RegisterTarget(NetworkEntityKey target, string rewardKey = "", NetworkEntityKey restrictedOwner = default)
        {
            if (!target.IsValid || _targets.ContainsKey(target))
                return false;

            _targets.Add(target, new TargetClaimEntry(restrictedOwner, rewardKey));
            return true;
        }

        public bool RetireTarget(NetworkEntityKey target)
        {
            if (!target.IsValid || !_targets.TryGetValue(target, out TargetClaimEntry entry))
                return false;

            entry.Retired = true;
            return true;
        }

        public InteractionClaimOutcome TryClaim(
            uint stateEpoch,
            NetworkEntityKey actor,
            NetworkEntityKey target,
            ulong requestId,
            Func<NetworkEntityKey, NetworkEntityKey, string, bool> commitBusinessEffect = null)
        {
            if (!actor.IsValid || !target.IsValid || requestId == 0ul)
                return new InteractionClaimOutcome(InteractionClaimDecision.InvalidRequest, target, default, requestId, string.Empty);

            if (stateEpoch != StateEpoch)
                return new InteractionClaimOutcome(InteractionClaimDecision.StaleEpoch, target, default, requestId, string.Empty);

            var historyKey = (actor, requestId);
            if (_requestHistory.TryGetValue(historyKey, out InteractionClaimOutcome prior))
            {
                if (prior.Target == target && prior.IsSuccess)
                {
                    return new InteractionClaimOutcome(
                        InteractionClaimDecision.DuplicateAccepted,
                        prior.Target,
                        prior.WinnerActor,
                        prior.RequestId,
                        prior.RewardKey);
                }

                return prior;
            }

            if (!_targets.TryGetValue(target, out TargetClaimEntry entry))
                return RecordOutcome(historyKey, new InteractionClaimOutcome(InteractionClaimDecision.TargetNotRegistered, target, default, requestId, string.Empty));

            if (entry.RestrictedOwner.IsValid && entry.RestrictedOwner != actor)
                return RecordOutcome(historyKey, new InteractionClaimOutcome(InteractionClaimDecision.UnauthorizedActor, target, entry.WinnerActor, requestId, entry.RewardKey));

            if (entry.Claimed)
            {
                InteractionClaimDecision decision = entry.WinnerActor == actor && entry.WinningRequestId == requestId
                    ? InteractionClaimDecision.DuplicateAccepted
                    : InteractionClaimDecision.AlreadyClaimedByOther;
                return RecordOutcome(historyKey, new InteractionClaimOutcome(decision, target, entry.WinnerActor, requestId, entry.RewardKey));
            }

            if (entry.Retired)
                return RecordOutcome(historyKey, new InteractionClaimOutcome(InteractionClaimDecision.TargetRetired, target, default, requestId, entry.RewardKey));

            if (commitBusinessEffect != null && !commitBusinessEffect(actor, target, entry.RewardKey))
                return RecordOutcome(historyKey, new InteractionClaimOutcome(InteractionClaimDecision.InvalidRequest, target, default, requestId, entry.RewardKey));

            entry.Claimed = true;
            entry.WinnerActor = actor;
            entry.WinningRequestId = requestId;
            return RecordOutcome(historyKey, new InteractionClaimOutcome(InteractionClaimDecision.Accepted, target, actor, requestId, entry.RewardKey));
        }

        private InteractionClaimOutcome RecordOutcome((NetworkEntityKey Actor, ulong RequestId) key, InteractionClaimOutcome outcome)
        {
            if (_requestHistory.Count >= _maxHistoryEntries && _historyOrder.Count > 0)
                _requestHistory.Remove(_historyOrder.Dequeue());

            _requestHistory[key] = outcome;
            _historyOrder.Enqueue(key);
            return outcome;
        }
    }
}
