using System;
using System.Collections.Generic;

namespace ZeroEngine.Pool
{
    /// <summary>
    /// Generation-fenced resource demand lease token.
    /// Idempotent across duplicate releases and immune to cross-generation over-decrement
    /// after <see cref="GenerationalResourceLeaseTable{TKey}.AdvanceGeneration"/> resets state.
    /// </summary>
    public struct ResourceDemandLease<TKey> : IDisposable
    {
        private GenerationalResourceLeaseTable<TKey> owner;
        private TKey key;
        private ulong tokenId;
        private int generation;

        internal ResourceDemandLease(GenerationalResourceLeaseTable<TKey> owner, TKey key, ulong tokenId, int generation)
        {
            this.owner = owner;
            this.key = key;
            this.tokenId = tokenId;
            this.generation = generation;
        }

        public bool IsValid => owner != null && tokenId != 0 && owner.IsLeaseActive(key, tokenId, generation);
        public TKey Key => key;
        public int Generation => generation;

        public void Release()
        {
            if (owner == null || tokenId == 0)
                return;

            var target = owner;
            var k = key;
            ulong id = tokenId;
            int gen = generation;
            owner = null;
            tokenId = 0;
            target.ReleaseInternal(k, id, gen);
        }

        public void Dispose() => Release();
    }

    /// <summary>
    /// Thread-safe, generation-fenced lease counter per resource key (e.g. camera copy demand,
    /// rendering pass demand, or Addressables handle retention). Prevents stale handles from
    /// an earlier scene/pool generation from decrementing active counts in the current generation.
    /// </summary>
    public sealed class GenerationalResourceLeaseTable<TKey>
    {
        private readonly object gate = new();
        private readonly Dictionary<TKey, HashSet<ulong>> activeByKey;
        private int currentGeneration = 1;
        private ulong nextTokenId;

        public GenerationalResourceLeaseTable(IEqualityComparer<TKey> comparer = null)
        {
            activeByKey = new Dictionary<TKey, HashSet<ulong>>(comparer ?? EqualityComparer<TKey>.Default);
        }

        public int CurrentGeneration
        {
            get { lock (gate) return currentGeneration; }
        }

        public ResourceDemandLease<TKey> Acquire(TKey key)
        {
            lock (gate)
            {
                ulong id = ++nextTokenId;
                if (!activeByKey.TryGetValue(key, out var tokens))
                {
                    tokens = new HashSet<ulong>();
                    activeByKey[key] = tokens;
                }
                tokens.Add(id);
                return new ResourceDemandLease<TKey>(this, key, id, currentGeneration);
            }
        }

        public int GetActiveCount(TKey key)
        {
            lock (gate)
            {
                return activeByKey.TryGetValue(key, out var tokens) ? tokens.Count : 0;
            }
        }

        public bool HasAnyActive(TKey key) => GetActiveCount(key) > 0;

        public int TotalActiveLeases
        {
            get
            {
                lock (gate)
                {
                    int total = 0;
                    foreach (var kvp in activeByKey)
                        total += kvp.Value.Count;
                    return total;
                }
            }
        }

        /// <summary>
        /// Advances the generation fence and drops all prior leases so stale callers releasing
        /// previous-generation handles become safe no-ops without corrupting new-generation counts.
        /// </summary>
        public int AdvanceGeneration()
        {
            lock (gate)
            {
                activeByKey.Clear();
                currentGeneration++;
                return currentGeneration;
            }
        }

        internal bool IsLeaseActive(TKey key, ulong tokenId, int generation)
        {
            lock (gate)
            {
                return generation == currentGeneration
                    && activeByKey.TryGetValue(key, out var tokens)
                    && tokens.Contains(tokenId);
            }
        }

        internal void ReleaseInternal(TKey key, ulong tokenId, int generation)
        {
            lock (gate)
            {
                if (generation != currentGeneration)
                    return;
                if (!activeByKey.TryGetValue(key, out var tokens))
                    return;
                tokens.Remove(tokenId);
                if (tokens.Count == 0)
                    activeByKey.Remove(key);
            }
        }
    }

    /// <summary>
    /// Generation-fenced deferred release queue for resources (such as Addressables handles or
    /// GPU buffers) whose backing pool instances must be destroyed before the asset handle is released.
    /// Guarantees single-execution release and safe next-frame / end-of-scope flushing.
    /// </summary>
    public sealed class DeferredResourceReleaseQueue<TResource>
    {
        private readonly object gate = new();
        private readonly List<(TResource Resource, int EnqueuedFrame)> pending = new();
        private readonly Action<TResource> releaseAction;

        public DeferredResourceReleaseQueue(Action<TResource> releaseAction)
        {
            this.releaseAction = releaseAction ?? throw new ArgumentNullException(nameof(releaseAction));
        }

        public int PendingCount
        {
            get { lock (gate) return pending.Count; }
        }

        public void Enqueue(TResource resource, int currentFrame)
        {
            lock (gate)
            {
                pending.Add((resource, currentFrame));
            }
        }

        /// <summary>
        /// Releases all entries enqueued strictly before <paramref name="currentFrame"/> (or all entries
        /// when <paramref name="flushAll"/> is true, e.g. on shutdown / scene teardown).
        /// </summary>
        public int FlushReady(int currentFrame, bool flushAll = false)
        {
            List<TResource> ready = null;
            lock (gate)
            {
                for (int i = pending.Count - 1; i >= 0; i--)
                {
                    if (!flushAll && pending[i].EnqueuedFrame >= currentFrame)
                        continue;
                    ready ??= new List<TResource>();
                    ready.Add(pending[i].Resource);
                    pending.RemoveAt(i);
                }
            }

            if (ready == null)
                return 0;

            int released = 0;
            for (int i = 0; i < ready.Count; i++)
            {
                releaseAction(ready[i]);
                released++;
            }
            return released;
        }
    }
}
