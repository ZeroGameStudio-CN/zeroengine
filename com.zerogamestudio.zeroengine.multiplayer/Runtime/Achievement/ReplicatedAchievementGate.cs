#if ZE_MULTIPLAYER_HAS_ACHIEVEMENT
using System;
using ZeroEngine.Achievement;
using ZeroEngine.Multiplayer.Protocol;
using ZeroEngine.Multiplayer.Recovery;

namespace ZeroEngine.Multiplayer.Achievement
{
    public sealed class AchievementTriggerReceipt
    {
        public AchievementTriggerReceipt(
            string triggerId,
            string achievementId,
            string targetPlayerKey,
            bool isProgressUpdate = false,
            float progress = 1f)
        {
            if (string.IsNullOrWhiteSpace(triggerId))
                throw new ArgumentException("Trigger id is required.", nameof(triggerId));
            if (string.IsNullOrWhiteSpace(achievementId))
                throw new ArgumentException("Achievement id is required.", nameof(achievementId));

            TriggerId = triggerId.Trim();
            AchievementId = achievementId.Trim();
            TargetPlayerKey = targetPlayerKey?.Trim() ?? string.Empty;
            IsProgressUpdate = isProgressUpdate;
            Progress = progress;

            var hasher = new Fnv1a64Builder();
            hasher.AddString(TriggerId);
            hasher.AddString(AchievementId);
            hasher.AddString(TargetPlayerKey);
            hasher.AddBool(IsProgressUpdate);
            hasher.AddBytes(BitConverter.GetBytes(Progress));
            Fingerprint = hasher.Value == 0ul ? 1ul : hasher.Value;
        }

        public string TriggerId { get; }
        public string AchievementId { get; }
        public string TargetPlayerKey { get; }
        public bool IsProgressUpdate { get; }
        public float Progress { get; }
        public ulong Fingerprint { get; }
    }

    public enum AchievementGateOutcome : byte
    {
        Applied = 0,
        DuplicateIgnored = 1,
        NotAddressedToLocalPlayer = 2,
        RejectedConflictingDuplicate = 3,
        InvalidTrigger = 4
    }

    /// <summary>
    /// Idempotent, player-scoped bridge executing authoritative achievement triggers through
    /// <see cref="IAchievementProvider"/> without double-firing on reconnect or replay.
    /// </summary>
    public sealed class ReplicatedAchievementGate
    {
        private readonly IAchievementProvider _provider;
        private readonly string _localPlayerKey;
        private readonly IdempotentReceiptLedger<AchievementTriggerReceipt> _ledger;

        public ReplicatedAchievementGate(IAchievementProvider provider, string localPlayerKey)
        {
            _provider = provider ?? throw new ArgumentNullException(nameof(provider));
            if (string.IsNullOrWhiteSpace(localPlayerKey))
                throw new ArgumentException("Local player key is required.", nameof(localPlayerKey));

            _localPlayerKey = localPlayerKey.Trim();
            _ledger = new IdempotentReceiptLedger<AchievementTriggerReceipt>(
                getId: r => r.TriggerId,
                getFingerprint: r => r.Fingerprint,
                samePayload: (a, b) => a.Fingerprint == b.Fingerprint &&
                                       string.Equals(a.AchievementId, b.AchievementId, StringComparison.Ordinal) &&
                                       string.Equals(a.TargetPlayerKey, b.TargetPlayerKey, StringComparison.Ordinal),
                validId: id => !string.IsNullOrWhiteSpace(id));
        }

        public int AppliedCount => _ledger.AppliedCount;

        public AchievementGateOutcome ApplyAuthoritativeTrigger(AchievementTriggerReceipt receipt)
        {
            if (receipt == null)
                return AchievementGateOutcome.InvalidTrigger;

            if (!string.IsNullOrEmpty(receipt.TargetPlayerKey) &&
                !string.Equals(receipt.TargetPlayerKey, _localPlayerKey, StringComparison.Ordinal))
            {
                return AchievementGateOutcome.NotAddressedToLocalPlayer;
            }

            if (_ledger.IsApplied(receipt.TriggerId, receipt.Fingerprint))
                return AchievementGateOutcome.DuplicateIgnored;

            ReceiptLedgerError stageErr = _ledger.Stage(receipt);
            if (stageErr == ReceiptLedgerError.ConflictingDuplicate)
                return AchievementGateOutcome.RejectedConflictingDuplicate;
            if (stageErr != ReceiptLedgerError.None)
                return AchievementGateOutcome.InvalidTrigger;

            if (receipt.IsProgressUpdate)
                _provider.SetProgress(receipt.AchievementId, receipt.Progress);
            else
                _provider.Unlock(receipt.AchievementId);

            _ledger.MarkApplied(receipt.TriggerId, receipt.Fingerprint);
            return AchievementGateOutcome.Applied;
        }
    }
}
#endif
