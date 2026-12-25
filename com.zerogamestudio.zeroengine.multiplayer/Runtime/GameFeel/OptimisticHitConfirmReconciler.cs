using System;
using System.Collections.Generic;
using ZeroEngine.Multiplayer.Replication;

namespace ZeroEngine.Multiplayer.GameFeel
{
    public enum OptimisticHitConfirmOutcome : byte
    {
        ConfirmedAlreadyPredicted = 0,
        ConfirmedUnpredicted = 1,
        DuplicateIgnored = 2
    }

    /// <summary>
    /// Three-tier causal-ID reconciler for optimistic client-side hit-confirm feedback:
    /// Tier 1 (local contact): registers lightweight non-lethal spark/soft audio by causal key;
    /// Tier 2 (authority hit): matches and deduplicates so full hit-flash/damage/SFX never double-plays;
    /// Tier 3 (authority result): kill/knockback/break/score remains strictly authority-driven.
    /// </summary>
    public sealed class OptimisticHitConfirmReconciler
    {
        private readonly struct CausalTargetKey : IEquatable<CausalTargetKey>
        {
            public readonly uint CausalId;
            public readonly NetworkEntityKey Target;
            public readonly ushort PartId;

            public CausalTargetKey(uint causalId, NetworkEntityKey target, ushort partId)
            {
                CausalId = causalId;
                Target = target;
                PartId = partId;
            }

            public bool Equals(CausalTargetKey other) =>
                CausalId == other.CausalId && Target == other.Target && PartId == other.PartId;

            public override bool Equals(object obj) => obj is CausalTargetKey other && Equals(other);
            public override int GetHashCode() => HashCode.Combine(CausalId, Target, PartId);
        }

        private struct Entry
        {
            public double ExpiresAt;
            public bool AuthorityConfirmed;
        }

        private readonly Dictionary<CausalTargetKey, Entry> _entries = new();
        private readonly List<CausalTargetKey> _pruneBuffer = new();
        private readonly double _retentionSeconds;
        private readonly int _maxEntries;
        private uint _epoch;

        public OptimisticHitConfirmReconciler(double retentionSeconds = 0.6, int maxEntries = 256)
        {
            if (!double.IsFinite(retentionSeconds) || retentionSeconds <= 0.05)
                throw new ArgumentOutOfRangeException(nameof(retentionSeconds));
            if (maxEntries < 8)
                throw new ArgumentOutOfRangeException(nameof(maxEntries));
            _retentionSeconds = retentionSeconds;
            _maxEntries = maxEntries;
        }

        public uint Epoch => _epoch;
        public int ActiveCount => _entries.Count;
        public uint PredictedCount { get; private set; }
        public uint ConfirmedPredictedCount { get; private set; }
        public uint UnpredictedAuthorityCount { get; private set; }
        public uint ExpiredMissCount { get; private set; }

        public void BeginEpoch(uint stateEpoch)
        {
            _epoch = stateEpoch;
            _entries.Clear();
        }

        public void Reset(bool resetTelemetry = false)
        {
            _entries.Clear();
            if (resetTelemetry)
            {
                PredictedCount = 0u;
                ConfirmedPredictedCount = 0u;
                UnpredictedAuthorityCount = 0u;
                ExpiredMissCount = 0u;
            }
        }

        public bool TryRegisterLocalContact(
            uint stateEpoch,
            uint causalId,
            NetworkEntityKey target,
            double nowSeconds,
            ushort partId = 0)
        {
            if (stateEpoch != _epoch || causalId == 0u || !target.IsValid || !double.IsFinite(nowSeconds))
                return false;

            if (_entries.Count >= _maxEntries)
                PruneExpired(nowSeconds);
            if (_entries.Count >= _maxEntries)
                return false;

            var key = new CausalTargetKey(causalId, target, partId);
            if (_entries.ContainsKey(key))
                return false;

            _entries[key] = new Entry
            {
                ExpiresAt = nowSeconds + _retentionSeconds,
                AuthorityConfirmed = false
            };
            PredictedCount = unchecked(PredictedCount + 1u);
            return true;
        }

        public OptimisticHitConfirmOutcome ConfirmAuthorityHit(
            uint stateEpoch,
            uint causalId,
            NetworkEntityKey target,
            double nowSeconds,
            ushort partId = 0)
        {
            if (stateEpoch != _epoch || causalId == 0u || !target.IsValid || !double.IsFinite(nowSeconds))
                return OptimisticHitConfirmOutcome.DuplicateIgnored;

            var key = new CausalTargetKey(causalId, target, partId);
            if (_entries.TryGetValue(key, out Entry existing))
            {
                if (existing.AuthorityConfirmed)
                    return OptimisticHitConfirmOutcome.DuplicateIgnored;

                existing.AuthorityConfirmed = true;
                existing.ExpiresAt = nowSeconds + _retentionSeconds;
                _entries[key] = existing;
                ConfirmedPredictedCount = unchecked(ConfirmedPredictedCount + 1u);
                return OptimisticHitConfirmOutcome.ConfirmedAlreadyPredicted;
            }

            if (_entries.Count >= _maxEntries)
                PruneExpired(nowSeconds);

            if (_entries.Count < _maxEntries)
            {
                _entries[key] = new Entry
                {
                    ExpiresAt = nowSeconds + _retentionSeconds,
                    AuthorityConfirmed = true
                };
            }
            UnpredictedAuthorityCount = unchecked(UnpredictedAuthorityCount + 1u);
            return OptimisticHitConfirmOutcome.ConfirmedUnpredicted;
        }

        public int PruneExpired(double nowSeconds)
        {
            if (!double.IsFinite(nowSeconds) || _entries.Count == 0)
                return 0;

            _pruneBuffer.Clear();
            foreach (var pair in _entries)
            {
                if (nowSeconds >= pair.Value.ExpiresAt)
                {
                    _pruneBuffer.Add(pair.Key);
                    if (!pair.Value.AuthorityConfirmed)
                        ExpiredMissCount = unchecked(ExpiredMissCount + 1u);
                }
            }

            for (int i = 0; i < _pruneBuffer.Count; i++)
                _entries.Remove(_pruneBuffer[i]);
            return _pruneBuffer.Count;
        }
    }
}
