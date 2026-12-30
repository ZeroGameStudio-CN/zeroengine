using System;
using System.Collections.Generic;

namespace ZeroEngine.Pool.Core
{
    public enum PoolEvictionReason : byte { None = 0, OverLimit = 1, Expired = 2, ExpiredActiveKeyRetained = 3, ExpiredPartialOwned = 4 }

    public struct PoolEvictionPolicy : IEquatable<PoolEvictionPolicy>
    {
        public int MaxTotalIdle;
        public float MinAgeBeforeEviction;
        public float MaxAgeBeforeEviction;
        public int BatchSize;
        public float NoCandidateRetrySeconds;

        public static PoolEvictionPolicy Disabled => new PoolEvictionPolicy
        {
            MaxTotalIdle = int.MaxValue, MinAgeBeforeEviction = 0f, MaxAgeBeforeEviction = float.MaxValue,
            BatchSize = 1, NoCandidateRetrySeconds = 1f,
        };

        public bool IsDisabled => MaxTotalIdle == int.MaxValue && MaxAgeBeforeEviction >= float.MaxValue;

        public bool Equals(PoolEvictionPolicy other) =>
            MaxTotalIdle == other.MaxTotalIdle && MinAgeBeforeEviction.Equals(other.MinAgeBeforeEviction)
            && MaxAgeBeforeEviction.Equals(other.MaxAgeBeforeEviction) && BatchSize == other.BatchSize
            && NoCandidateRetrySeconds.Equals(other.NoCandidateRetrySeconds);
        public override bool Equals(object obj) => obj is PoolEvictionPolicy other && Equals(other);
        public override int GetHashCode() => MaxTotalIdle ^ BatchSize ^ MinAgeBeforeEviction.GetHashCode() ^ MaxAgeBeforeEviction.GetHashCode();
    }

    public interface IPoolEvictionExecutor
    {
        int DestroyDetachedSlots(List<int> slotIndices, int bucketId, int category, PoolEvictionReason reason);
    }

    /// <summary>
    /// Zero-allocation LRU eviction pass over the three-partition <see cref="IntrusiveLruIndex"/>.
    /// Captures bucket category before detach, re-verifies each candidate, and respects <c>BatchSize &lt;= 0</c>.
    /// </summary>
    public sealed class PoolEvictionPlanner
    {
        private readonly PoolBucketTable _buckets;
        private int[] _candidateIds = new int[16];
        private int[] _candidateVersions = new int[16];
        private float[] _candidateTimes = new float[16];
        private List<int> _detachScratch = new List<int>(16);

        private bool _cachedOverLimit;
        private int _cachedBucketCount = -1;
        private PoolEvictionPolicy _cachedPolicy;
        private bool _running;

        public PoolEvictionPlanner(PoolBucketTable buckets) => _buckets = buckets ?? throw new ArgumentNullException(nameof(buckets));

        public long PassCount { get; private set; }
        public long BackoffSkipCount { get; private set; }
        public bool IsRunning => _running;
        public string LastEvictedBucketName { get; private set; }
        public float LastEvictedBucketTouchTime { get; private set; }
        public void InvalidateBackoff() => _buckets.Lru.InvalidateBackoff();

        public int Run<TFilter>(float now, in PoolEvictionPolicy policy, int excludeBucketId, ref TFilter filter,
            IPoolEvictionExecutor executor, string excludeBucketName = null)
            where TFilter : struct, IEvictionOwnershipFilter
        {
            if (executor == null) throw new ArgumentNullException(nameof(executor));
            if (_running || policy.BatchSize <= 0) return 0;
            _running = true;
            try { return RunCore(now, policy, excludeBucketId, excludeBucketName, ref filter, executor); }
            finally { _running = false; }
        }

        private int RunCore<TFilter>(float now, in PoolEvictionPolicy policy, int excludeBucketId, string excludeBucketName,
            ref TFilter filter, IPoolEvictionExecutor executor)
            where TFilter : struct, IEvictionOwnershipFilter
        {
            bool overLimit = _buckets.TotalIdleCount > policy.MaxTotalIdle;
            if (!overLimit && policy.MaxAgeBeforeEviction >= float.MaxValue) return 0;
            if (CanSkipWithBackoff(now, overLimit, policy)) { BackoffSkipCount++; return 0; }

            PassCount++;
            int count = CollectCandidates(now, policy, overLimit, excludeBucketId, excludeBucketName, ref filter, out float nextEligible, out bool skippedExcluded);
            if (count == 0)
            {
                if (!skippedExcluded) RecordBackoff(now, nextEligible, overLimit, policy);
                return 0;
            }

            _buckets.Lru.InvalidateBackoff();
            return ExecuteCandidates(now, policy, count, ref filter, executor);
        }

        private bool CanSkipWithBackoff(float now, bool overLimit, in PoolEvictionPolicy policy) =>
            now < _buckets.Lru.NextEvictScanTime && overLimit == _cachedOverLimit
            && _buckets.LiveBucketCount == _cachedBucketCount && policy.Equals(_cachedPolicy);

        private void RecordBackoff(float now, float nextEligible, bool overLimit, in PoolEvictionPolicy policy)
        {
            float retry = policy.NoCandidateRetrySeconds > 0f ? policy.NoCandidateRetrySeconds : 1f;
            _buckets.Lru.NextEvictScanTime = Math.Min(nextEligible, now + retry);
            _cachedOverLimit = overLimit;
            _cachedBucketCount = _buckets.LiveBucketCount;
            _cachedPolicy = policy;
        }

        private int CollectCandidates<TFilter>(float now, in PoolEvictionPolicy policy, bool overLimit, int excludeBucketId,
            string excludeBucketName, ref TFilter filter, out float nextEligible, out bool skippedExcluded)
            where TFilter : struct, IEvictionOwnershipFilter
        {
            var lru = _buckets.Lru;
            int cap = policy.BatchSize * 4 + 8, count = 0;
            nextEligible = float.PositiveInfinity;
            skippedExcluded = false;
            int nonEmpty = lru.Tail(LruPartition.EvictableNonEmpty);
            int empty = policy.MaxAgeBeforeEviction < float.MaxValue ? lru.Tail(LruPartition.EvictableIdleEmpty) : -1;

            while (count < cap && (nonEmpty >= 0 || empty >= 0))
            {
                bool fromNonEmpty = nonEmpty >= 0 && (empty < 0 || lru.LastTouchTime(nonEmpty) <= lru.LastTouchTime(empty));
                int id = fromNonEmpty ? nonEmpty : empty;
                if (fromNonEmpty) nonEmpty = lru.Newer(nonEmpty); else empty = lru.Newer(empty);

                float ts = lru.LastTouchTime(id), age = now - ts;
                if (age < policy.MinAgeBeforeEviction) { nextEligible = Math.Min(nextEligible, ts + policy.MinAgeBeforeEviction); break; }
                if ((!fromNonEmpty || !overLimit) && age < policy.MaxAgeBeforeEviction)
                {
                    nextEligible = Math.Min(nextEligible, ts + policy.MaxAgeBeforeEviction);
                    if (fromNonEmpty) nonEmpty = -1; else empty = -1;
                    continue;
                }
                if (id == excludeBucketId || (excludeBucketName != null && string.Equals(_buckets.GetName(id), excludeBucketName, StringComparison.Ordinal))) { skippedExcluded = true; continue; }
                if (!filter.CanEvictBucket(id)) continue;
                AppendCandidate(count++, id, ts);
            }
            return count;
        }

        private void AppendCandidate(int index, int id, float ts)
        {
            if (index == _candidateIds.Length)
            {
                int size = _candidateIds.Length * 2;
                Array.Resize(ref _candidateIds, size);
                Array.Resize(ref _candidateVersions, size);
                Array.Resize(ref _candidateTimes, size);
            }
            _candidateIds[index] = id;
            _candidateVersions[index] = _buckets.GetVersion(id);
            _candidateTimes[index] = ts;
        }

        private int ExecuteCandidates<TFilter>(float now, in PoolEvictionPolicy policy, int count, ref TFilter filter, IPoolEvictionExecutor executor)
            where TFilter : struct, IEvictionOwnershipFilter
        {
            int batch = policy.BatchSize, total = _buckets.TotalIdleCount, processed = 0, destroyed = 0;
            for (int i = 0; i < count && processed < batch; i++)
            {
                int id = _candidateIds[i];
                if (!IsCandidateStillValid(id, _candidateVersions[i], _candidateTimes[i])) continue;
                int removed;
                if (now - _candidateTimes[i] >= policy.MaxAgeBeforeEviction)
                    removed = ExecuteExpiredCandidate(id, ref filter, executor, ref destroyed);
                else
                {
                    int overflow = total - policy.MaxTotalIdle;
                    if (overflow <= 0) break;
                    removed = Trim(id, overflow, PoolEvictionReason.OverLimit, ref filter, executor, ref destroyed);
                }
                if (removed == 0) continue;
                processed++;
                total = _buckets.TotalIdleCount;
            }
            return destroyed;
        }

        private bool IsCandidateStillValid(int id, int version, float touchTime) =>
            _buckets.IsLive(id) && _buckets.GetVersion(id) == version
            && _buckets.Lru.LastTouchTime(id) == touchTime && _buckets.IsCategoryEvictable(_buckets.GetCategory(id));

        private int ExecuteExpiredCandidate<TFilter>(int id, ref TFilter filter, IPoolEvictionExecutor executor, ref int destroyed)
            where TFilter : struct, IEvictionOwnershipFilter
        {
            int idle = _buckets.GetIdleCount(id);
            if (_buckets.IsProtected(id))
                return idle == 0 ? 0 : Trim(id, idle, PoolEvictionReason.ExpiredActiveKeyRetained, ref filter, executor, ref destroyed);
            if (!AllIdleOwned(id, ref filter))
                return Trim(id, idle, PoolEvictionReason.ExpiredPartialOwned, ref filter, executor, ref destroyed);
            int removed = EvictWholeBucket(id, executor, ref destroyed);
            return removed == 0 && idle == 0 ? 1 : removed;
        }

        private bool AllIdleOwned<TFilter>(int id, ref TFilter filter) where TFilter : struct, IEvictionOwnershipFilter
        {
            int idle = _buckets.GetIdleCount(id);
            for (int i = 0; i < idle; i++)
                if (!filter.CanEvictSlot(id, _buckets.PeekIdle(id, i))) return false;
            return true;
        }

        private int Trim<TFilter>(int id, int maxCount, PoolEvictionReason reason, ref TFilter filter,
            IPoolEvictionExecutor executor, ref int destroyed) where TFilter : struct, IEvictionOwnershipFilter
        {
            int category = _buckets.GetCategory(id);
            LastEvictedBucketName = _buckets.GetName(id);
            LastEvictedBucketTouchTime = _buckets.GetLastTouchTime(id);
            var batch = TakeScratch();
            try
            {
                int removed = _buckets.DetachIdleFront(id, maxCount, ref filter, batch);
                if (removed > 0) destroyed += executor.DestroyDetachedSlots(batch, id, category, reason);
                return removed;
            }
            finally { ReturnScratch(batch); }
        }

        private int EvictWholeBucket(int id, IPoolEvictionExecutor executor, ref int destroyed)
        {
            // Capture category/name/touch before RemoveBucket frees the bucket id.
            int category = _buckets.GetCategory(id);
            LastEvictedBucketName = _buckets.GetName(id);
            LastEvictedBucketTouchTime = _buckets.GetLastTouchTime(id);
            var batch = TakeScratch();
            try
            {
                _buckets.RemoveBucket(id, batch);
                destroyed += executor.DestroyDetachedSlots(batch, id, category, PoolEvictionReason.Expired);
                return batch.Count;
            }
            finally { ReturnScratch(batch); }
        }

        private List<int> TakeScratch() { var batch = _detachScratch ?? new List<int>(8); _detachScratch = null; return batch; }
        private void ReturnScratch(List<int> batch) { batch.Clear(); if (_detachScratch == null) _detachScratch = batch; }
    }
}
