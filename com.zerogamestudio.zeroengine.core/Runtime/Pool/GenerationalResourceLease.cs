using System;
using System.Collections.Generic;

namespace ZeroEngine.Pool
{
    /// <summary>
    /// Generation-fenced resource demand lease token.
    /// Idempotent across duplicate releases and immune to cross-generation over-decrement.
    /// </summary>
    public struct ResourceDemandLease<TKey> : IDisposable
    {
        private GenerationalResourceLeaseTable<TKey> owner;
        private TKey key;
        private ulong tokenId;
        private int generation;

        internal ResourceDemandLease(GenerationalResourceLeaseTable<TKey> owner, TKey key, ulong tokenId, int generation)
        {
            this.owner = owner; this.key = key; this.tokenId = tokenId; this.generation = generation;
        }

        public bool IsValid => owner != null && tokenId != 0 && owner.IsLeaseActive(key, tokenId, generation);
        public TKey Key => key;
        public int Generation => generation;

        public void Release()
        {
            if (owner == null || tokenId == 0) return;
            var target = owner; var k = key; ulong id = tokenId; int gen = generation;
            owner = null; tokenId = 0;
            target.ReleaseInternal(k, id, gen);
        }

        public void Dispose() => Release();
    }

    /// <summary>Thread-safe, generation-fenced lease counter per resource key.</summary>
    public sealed class GenerationalResourceLeaseTable<TKey>
    {
        private readonly object gate = new();
        private readonly Dictionary<TKey, HashSet<ulong>> activeByKey;
        private int currentGeneration = 1;
        private ulong nextTokenId;

        public GenerationalResourceLeaseTable(IEqualityComparer<TKey> comparer = null) =>
            activeByKey = new Dictionary<TKey, HashSet<ulong>>(comparer ?? EqualityComparer<TKey>.Default);

        public int CurrentGeneration { get { lock (gate) return currentGeneration; } }

        public ResourceDemandLease<TKey> Acquire(TKey key)
        {
            lock (gate)
            {
                ulong id = ++nextTokenId;
                if (!activeByKey.TryGetValue(key, out var tokens)) activeByKey[key] = tokens = new HashSet<ulong>();
                tokens.Add(id);
                return new ResourceDemandLease<TKey>(this, key, id, currentGeneration);
            }
        }

        public int GetActiveCount(TKey key) { lock (gate) return activeByKey.TryGetValue(key, out var tokens) ? tokens.Count : 0; }
        public bool HasAnyActive(TKey key) => GetActiveCount(key) > 0;

        public int TotalActiveLeases
        {
            get
            {
                lock (gate)
                {
                    int total = 0;
                    foreach (var kvp in activeByKey) total += kvp.Value.Count;
                    return total;
                }
            }
        }

        public int AdvanceGeneration() { lock (gate) { activeByKey.Clear(); return ++currentGeneration; } }

        internal bool IsLeaseActive(TKey key, ulong tokenId, int generation)
        {
            lock (gate) return generation == currentGeneration && activeByKey.TryGetValue(key, out var tokens) && tokens.Contains(tokenId);
        }

        internal void ReleaseInternal(TKey key, ulong tokenId, int generation)
        {
            lock (gate)
            {
                if (generation != currentGeneration || !activeByKey.TryGetValue(key, out var tokens)) return;
                tokens.Remove(tokenId);
                if (tokens.Count == 0) activeByKey.Remove(key);
            }
        }
    }

    /// <summary>
    /// Generation-fenced deferred release queue with O(N) order-preserving two-pointer compaction,
    /// re-entrancy-safe 0-GC steady-state scratch swapping, abort gating, and per-item exception isolation.
    /// </summary>
    public sealed class DeferredResourceReleaseQueue<TResource>
    {
        private readonly object gate = new();
        private readonly List<(TResource Resource, int EnqueuedFrame)> pending = new();
        private readonly Action<TResource> releaseAction;
        private List<TResource> _readyScratch;
        private long _currentGeneration = 1L;

        public DeferredResourceReleaseQueue(Action<TResource> releaseAction) =>
            this.releaseAction = releaseAction ?? throw new ArgumentNullException(nameof(releaseAction));

        public int PendingCount { get { lock (gate) return pending.Count; } }
        public long CurrentGeneration { get { lock (gate) return _currentGeneration; } }

        public void Enqueue(TResource resource, int currentFrame) { lock (gate) pending.Add((resource, currentFrame)); }

        public long ClearAndAdvanceGeneration() => ClearAndAdvanceGeneration(drained: null);

        public long ClearAndAdvanceGeneration(List<TResource> drained)
        {
            lock (gate)
            {
                if (drained != null)
                    for (int i = 0; i < pending.Count; i++) drained.Add(pending[i].Resource);
                pending.Clear();
                unchecked { _currentGeneration++; }
                if (_currentGeneration <= 0L) _currentGeneration = 1L;
                return _currentGeneration;
            }
        }

        public int FlushReady(int currentFrame, bool flushAll = false) =>
            FlushReadyCore(currentFrame, 0L, ignoreGeneration: true, null, null, null, flushAll);

        public int FlushReady(int currentFrame, long expectedGeneration, Func<bool> shouldAbort = null,
            Action<TResource> onReleased = null, Action<Exception> onError = null, bool flushAll = false) =>
            FlushReadyCore(currentFrame, expectedGeneration, ignoreGeneration: false, shouldAbort, onReleased, onError, flushAll);

        private int FlushReadyCore(int currentFrame, long expectedGeneration, bool ignoreGeneration,
            Func<bool> shouldAbort, Action<TResource> onReleased, Action<Exception> onError, bool flushAll)
        {
            if (shouldAbort != null && shouldAbort()) return 0;
            var batch = TakeReadyBatch(currentFrame, expectedGeneration, ignoreGeneration, flushAll);
            if (batch == null) return 0;

            int released = 0;
            try
            {
                for (int i = 0; i < batch.Count; i++)
                {
                    if ((!ignoreGeneration && CurrentGeneration != expectedGeneration) || (shouldAbort != null && shouldAbort()))
                        break;
                    ReleaseSingleItem(batch[i], onReleased, onError);
                    released++;
                }
            }
            finally
            {
                batch.Clear();
                lock (gate) { if (_readyScratch == null) _readyScratch = batch; }
            }
            return released;
        }

        private List<TResource> TakeReadyBatch(int currentFrame, long expectedGeneration, bool ignoreGeneration, bool flushAll)
        {
            List<TResource> batch = null;
            lock (gate)
            {
                if ((!ignoreGeneration && _currentGeneration != expectedGeneration) || pending.Count == 0) return null;
                int write = 0;
                for (int read = 0; read < pending.Count; read++)
                {
                    var entry = pending[read];
                    if (!flushAll && entry.EnqueuedFrame >= currentFrame)
                    {
                        if (write != read) pending[write] = entry;
                        write++;
                        continue;
                    }
                    if (batch == null) { batch = _readyScratch; _readyScratch = null; batch ??= new List<TResource>(pending.Count - read); }
                    batch.Add(entry.Resource);
                }
                if (write < pending.Count) pending.RemoveRange(write, pending.Count - write);
            }
            return batch;
        }

        private void ReleaseSingleItem(TResource item, Action<TResource> onReleased, Action<Exception> onError)
        {
            try { releaseAction(item); }
            catch (Exception ex) { if (onError != null) onError(ex); else { onReleased?.Invoke(item); throw; } }
            if (onReleased == null) return;
            try { onReleased(item); }
            catch (Exception ex) { if (onError != null) onError(ex); else throw; }
        }
    }
}
