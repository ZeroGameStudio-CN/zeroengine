using System;
using System.Collections.Generic;

namespace ZeroEngine.Pool.Core
{
    public readonly struct PoolBucketKey : IEquatable<PoolBucketKey>
    {
        public readonly int PrefabKey, ExplicitKeyId, OwnerId;
        public PoolBucketKey(int prefabKey, int explicitKeyId, int ownerId) { PrefabKey = prefabKey; ExplicitKeyId = explicitKeyId; OwnerId = ownerId; }
        public bool Equals(PoolBucketKey other) => PrefabKey == other.PrefabKey && ExplicitKeyId == other.ExplicitKeyId && OwnerId == other.OwnerId;
        public override bool Equals(object obj) => obj is PoolBucketKey other && Equals(other);
        public override int GetHashCode() { unchecked { return ((PrefabKey * 397) ^ ExplicitKeyId) * 397 ^ OwnerId; } }
        public override string ToString() => $"({PrefabKey},{ExplicitKeyId},{OwnerId})";
    }

    public enum PoolBucketState : byte { Free = 0, Live = 1, Retired = 2 }

    public interface IEvictionOwnershipFilter { bool CanEvictBucket(int bucketId); bool CanEvictSlot(int bucketId, int slotIndex); }

    /// <summary>Bucket table with O(1) FIFO/LIFO rings, incremental counters, secondary indices, atomic slot migration, and LRU sync.</summary>
    public sealed class PoolBucketTable
    {
        private struct Bucket
        {
            public PoolBucketKey Key;
            public int Category, RingHead, IdleCount, ActiveCount, ReturningRefCount, MaxCapacity, MinIdle, Version;
            public int[] Ring;
            public string Name;
            public PoolBucketState State;
        }

        private static readonly List<int> EmptyList = new List<int>(0);
        private Bucket[] _buckets;
        private int[] _freeIds;
        private int _freeCount, _highWater;
        private bool[] _categoryEvictable = new bool[8];
        private int[] _idleByCategory = new int[8];

        private readonly Dictionary<PoolBucketKey, int> _byKey = new Dictionary<PoolBucketKey, int>();
        private readonly Dictionary<long, List<int>> _byPrefabExplicit = new Dictionary<long, List<int>>();
        private readonly Dictionary<int, List<int>> _byOwner = new Dictionary<int, List<int>>();
        private readonly Dictionary<string, List<int>> _byName = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        private readonly Stack<List<int>> _listPool = new Stack<List<int>>();

        public PoolBucketTable(int initialCapacity = 32, bool lifo = false)
        {
            int capacity = Math.Max(4, initialCapacity);
            _buckets = new Bucket[capacity]; _freeIds = new int[capacity];
            Lru = new IntrusiveLruIndex(capacity); Lifo = lifo;
        }

        public IntrusiveLruIndex Lru { get; }
        public bool Lifo { get; set; }
        public int DefaultMaxCapacity { get; set; } = int.MaxValue;
        public int TotalIdleCount { get; private set; }
        public int TotalActiveCount { get; private set; }
        public int LiveBucketCount { get; private set; }
        public int RetiredBucketCount { get; private set; }
        public int HighWater => _highWater;

        public bool IsCategoryEvictable(int category) => category >= 0 && category < _categoryEvictable.Length && _categoryEvictable[category];
        public int IdleCountByCategory(int category) => category >= 0 && category < _idleByCategory.Length ? _idleByCategory[category] : 0;

        public void SetCategoryEvictable(int category, bool evictable)
        {
            if (category < 0) throw new ArgumentOutOfRangeException(nameof(category));
            EnsureCategory(category);
            if (_categoryEvictable[category] == evictable) return;
            _categoryEvictable[category] = evictable;
            for (int id = 0; id < _highWater; id++)
                if (_buckets[id].State == PoolBucketState.Live && _buckets[id].Category == category) Refresh(id);
        }

        private void EnsureCategory(int category)
        {
            if (category > 4096) throw new ArgumentOutOfRangeException(nameof(category));
            if (category < _categoryEvictable.Length) return;
            int size = _categoryEvictable.Length;
            while (size <= category) size *= 2;
            Array.Resize(ref _categoryEvictable, size);
            Array.Resize(ref _idleByCategory, size);
        }

        public int Find(int prefabKey, int explicitKeyId, int ownerId) =>
            _byKey.TryGetValue(new PoolBucketKey(prefabKey, explicitKeyId, ownerId), out int id) ? id : -1;

        public int GetOrCreate(int prefabKey, int explicitKeyId, int ownerId, int category, string name, float now, out bool created)
        {
            var key = new PoolBucketKey(prefabKey, explicitKeyId, ownerId);
            if (_byKey.TryGetValue(key, out int existing)) { created = false; return existing; }
            created = true;
            return Create(key, category, name, now);
        }

        private int Create(PoolBucketKey key, int category, string name, float now)
        {
            if (category < 0) throw new ArgumentOutOfRangeException(nameof(category));
            EnsureCategory(category);
            int id;
            if (_freeCount > 0) id = _freeIds[--_freeCount];
            else
            {
                if (_highWater == _buckets.Length)
                {
                    Array.Resize(ref _buckets, _buckets.Length * 2);
                    Array.Resize(ref _freeIds, _buckets.Length);
                }
                id = _highWater++;
            }

            ref var b = ref _buckets[id];
            int version = b.Version + 1;
            var ring = b.Ring;
            b = default;
            b.Key = key; b.Category = category; b.Ring = ring ?? new int[4];
            b.MaxCapacity = DefaultMaxCapacity; b.Version = version; b.Name = name; b.State = PoolBucketState.Live;

            _byKey[key] = id;
            AddIndex(_byPrefabExplicit, PrefabExplicitKey(key.PrefabKey, key.ExplicitKeyId), id);
            AddIndex(_byOwner, key.OwnerId, id);
            if (name != null) AddIndex(_byName, name, id);
            LiveBucketCount++;
            Lru.Add(id, now, _categoryEvictable[category], 0, 0, 0);
            return id;
        }

        public IReadOnlyList<int> GetBucketsForPrefab(int prefabKey, int explicitKeyId) =>
            _byPrefabExplicit.TryGetValue(PrefabExplicitKey(prefabKey, explicitKeyId), out var list) ? list : EmptyList;
        public IReadOnlyList<int> GetOwnerBuckets(int ownerId) =>
            _byOwner.TryGetValue(ownerId, out var list) ? list : EmptyList;
        public IReadOnlyList<int> GetBucketsByName(string name) =>
            name != null && _byName.TryGetValue(name, out var list) ? list : EmptyList;

        private static long PrefabExplicitKey(int prefabKey, int explicitKeyId) => ((long)prefabKey << 32) | (uint)explicitKeyId;

        private void AddIndex<TKey>(Dictionary<TKey, List<int>> index, TKey key, int id)
        {
            if (!index.TryGetValue(key, out var list))
                index[key] = list = _listPool.Count > 0 ? _listPool.Pop() : new List<int>(2);
            list.Add(id);
        }

        private void RemoveIndex<TKey>(Dictionary<TKey, List<int>> index, TKey key, int id)
        {
            if (!index.TryGetValue(key, out var list)) return;
            int last = list.Count - 1;
            if (last >= 0 && list[last] == id) list.RemoveAt(last);
            else { int idx = list.IndexOf(id); if (idx >= 0) { list[idx] = list[last]; list.RemoveAt(last); } }
            if (list.Count == 0) { index.Remove(key); _listPool.Push(list); }
        }

        public bool IsLive(int id) => (uint)id < (uint)_highWater && _buckets[id].State == PoolBucketState.Live;
        public bool IsRetired(int id) => (uint)id < (uint)_highWater && _buckets[id].State == PoolBucketState.Retired;
        public PoolBucketState GetState(int id) => (uint)id < (uint)_highWater ? _buckets[id].State : PoolBucketState.Free;
        public PoolBucketKey GetKey(int id) => _buckets[id].Key;
        public int GetCategory(int id) => _buckets[id].Category;
        public string GetName(int id) => _buckets[id].Name;
        public int GetVersion(int id) => _buckets[id].Version;
        public int GetIdleCount(int id) => _buckets[id].IdleCount;
        public int GetActiveCount(int id) => _buckets[id].ActiveCount;
        public int GetReturningRefCount(int id) => _buckets[id].ReturningRefCount;
        public bool IsProtected(int id) => _buckets[id].ActiveCount > 0 || _buckets[id].ReturningRefCount > 0;
        public int GetMaxCapacity(int id) => _buckets[id].MaxCapacity;
        public void SetMaxCapacity(int id, int max) => _buckets[id].MaxCapacity = Math.Max(0, max);
        public int GetMinIdle(int id) => _buckets[id].MinIdle;
        public void SetMinIdle(int id, int min) => _buckets[id].MinIdle = Math.Max(0, min);
        public float GetLastTouchTime(int id) => Lru.LastTouchTime(id);

        public int PeekIdle(int id, int offset)
        {
            ref var b = ref _buckets[id];
            if ((uint)offset >= (uint)b.IdleCount) throw new ArgumentOutOfRangeException(nameof(offset));
            return b.Ring[(b.RingHead + offset) % b.Ring.Length];
        }

        public void Touch(int id, float now) { if (IsLive(id)) Lru.Touch(id, now); }

        public void SetBucketCategory(int id, int category)
        {
            if (!IsLive(id) || category < 0) return;
            EnsureCategory(category);
            ref var b = ref _buckets[id];
            if (b.Category == category) return;
            _idleByCategory[b.Category] -= b.IdleCount;
            b.Category = category;
            _idleByCategory[category] += b.IdleCount;
            Refresh(id);
        }
        public void IncrementActive(int id) { _buckets[id].ActiveCount++; TotalActiveCount++; Refresh(id); }
        public void DecrementActive(int id) { ref var b = ref _buckets[id]; if (b.ActiveCount <= 0) return; b.ActiveCount--; TotalActiveCount--; Refresh(id); }
        public void BeginReturning(int id) { _buckets[id].ReturningRefCount++; Refresh(id); }
        public void EndReturning(int id) { ref var b = ref _buckets[id]; if (b.ReturningRefCount <= 0) return; b.ReturningRefCount--; Refresh(id); }

        private void Refresh(int id)
        {
            ref var b = ref _buckets[id];
            if (b.State == PoolBucketState.Live)
                Lru.UpdateBucketPartition(id, _categoryEvictable[b.Category], b.IdleCount, b.ActiveCount, b.ReturningRefCount);
            else if (b.State == PoolBucketState.Retired && b.IdleCount == 0 && b.ActiveCount == 0 && b.ReturningRefCount == 0)
            {
                FreeId(id);
                RetiredBucketCount--;
            }
        }

        public void EnqueueIdle(int id, int slotIndex, float now, bool touch = true)
        {
            ref var b = ref _buckets[id];
            if (b.State != PoolBucketState.Live) throw new InvalidOperationException($"Bucket {id} is not live.");
            if (b.IdleCount == b.Ring.Length)
            {
                var grown = new int[b.Ring.Length * 2];
                for (int i = 0; i < b.IdleCount; i++) grown[i] = b.Ring[(b.RingHead + i) % b.Ring.Length];
                b.Ring = grown;
                b.RingHead = 0;
            }
            b.Ring[(b.RingHead + b.IdleCount) % b.Ring.Length] = slotIndex;
            b.IdleCount++; TotalIdleCount++; _idleByCategory[b.Category]++;
            if (touch) Lru.Touch(id, now);
            Refresh(id);
        }

        public bool TryDequeueIdle(int id, out int slotIndex)
        {
            ref var b = ref _buckets[id];
            if (b.IdleCount == 0) { slotIndex = -1; return false; }
            if (Lifo) slotIndex = b.Ring[(b.RingHead + b.IdleCount - 1) % b.Ring.Length];
            else { slotIndex = b.Ring[b.RingHead]; b.RingHead = (b.RingHead + 1) % b.Ring.Length; }
            DecrementIdle(id);
            return true;
        }

        private void DecrementIdle(int id)
        {
            ref var b = ref _buckets[id];
            b.IdleCount--;
            if (b.IdleCount == 0) b.RingHead = 0;
            TotalIdleCount--; _idleByCategory[b.Category]--;
            Refresh(id);
        }

        public bool RemoveIdleSlot(int id, int slotIndex)
        {
            if ((uint)id >= (uint)_highWater) return false;
            ref var b = ref _buckets[id];
            int len = b.Ring.Length;
            for (int i = 0; i < b.IdleCount; i++)
            {
                if (b.Ring[(b.RingHead + i) % len] != slotIndex) continue;
                for (int j = i; j < b.IdleCount - 1; j++)
                    b.Ring[(b.RingHead + j) % len] = b.Ring[(b.RingHead + j + 1) % len];
                DecrementIdle(id);
                return true;
            }
            return false;
        }

        public int DetachIdleFront<TFilter>(int id, int maxCount, ref TFilter filter, List<int> detached)
            where TFilter : struct, IEvictionOwnershipFilter
        {
            int removed = 0;
            ref var b = ref _buckets[id];
            while (removed < maxCount && b.IdleCount > 0)
            {
                int slot = b.Ring[b.RingHead];
                if (!filter.CanEvictSlot(id, slot)) break;
                b.RingHead = (b.RingHead + 1) % b.Ring.Length;
                detached.Add(slot);
                removed++;
                DecrementIdle(id);
                b = ref _buckets[id];
            }
            return removed;
        }

        public int DetachAllIdle(int id, List<int> detached) => DetachAllIdleCore(id, detached, updateLru: true);

        private int DetachAllIdleCore(int id, List<int> detached, bool updateLru)
        {
            ref var b = ref _buckets[id];
            int count = b.IdleCount;
            if (count == 0) return 0;
            if (detached != null)
            {
                int head = b.RingHead, len = b.Ring.Length;
                var ring = b.Ring;
                for (int i = 0; i < count; i++) detached.Add(ring[(head + i) % len]);
            }
            b.IdleCount = 0; b.RingHead = 0;
            TotalIdleCount -= count; _idleByCategory[b.Category] -= count;
            if (updateLru) Refresh(id);
            return count;
        }

        public bool RemoveBucket(int id, List<int> detachedIdle) => RemoveBucketCore(id, detachedIdle, removeFromOwnerIndex: true);

        private bool RemoveBucketCore(int id, List<int> detachedIdle, bool removeFromOwnerIndex)
        {
            if (!IsLive(id)) return false;
            DetachAllIdleCore(id, detachedIdle, updateLru: false);
            ref var b = ref _buckets[id];
            _byKey.Remove(b.Key);
            RemoveIndex(_byPrefabExplicit, PrefabExplicitKey(b.Key.PrefabKey, b.Key.ExplicitKeyId), id);
            if (removeFromOwnerIndex) RemoveIndex(_byOwner, b.Key.OwnerId, id);
            if (b.Name != null) RemoveIndex(_byName, b.Name, id);
            Lru.Remove(id);
            LiveBucketCount--;
            if (b.ActiveCount == 0 && b.ReturningRefCount == 0) FreeId(id);
            else { b.State = PoolBucketState.Retired; RetiredBucketCount++; }
            return true;
        }

        public int DetachOwnerBuckets(int ownerId, List<int> detachedIdle, List<int> detachedBuckets = null)
        {
            if (!_byOwner.TryGetValue(ownerId, out var owned) || owned.Count == 0) return 0;
            _byOwner.Remove(ownerId);
            int count = 0;
            for (int i = owned.Count - 1; i >= 0; i--)
            {
                int id = owned[i];
                detachedBuckets?.Add(id);
                RemoveBucketCore(id, detachedIdle, removeFromOwnerIndex: false);
                count++;
            }
            owned.Clear(); _listPool.Push(owned);
            return count;
        }

        private void FreeId(int id)
        {
            ref var b = ref _buckets[id];
            b.State = PoolBucketState.Free; b.Category = 0; b.Name = null; b.Version++; b.IdleCount = 0; b.RingHead = 0;
            _freeIds[_freeCount++] = id;
        }

        public void Clear()
        {
            for (int id = 0; id < _highWater; id++)
            {
                Lru.Remove(id);
                ref var b = ref _buckets[id];
                var ring = b.Ring;
                int version = b.Version + 1;
                b = default; b.Ring = ring; b.Version = version;
            }
            foreach (var list in _byPrefabExplicit.Values) { list.Clear(); _listPool.Push(list); }
            foreach (var list in _byOwner.Values) { list.Clear(); _listPool.Push(list); }
            foreach (var list in _byName.Values) { list.Clear(); _listPool.Push(list); }
            _byKey.Clear(); _byPrefabExplicit.Clear(); _byOwner.Clear(); _byName.Clear();
            Array.Clear(_idleByCategory, 0, _idleByCategory.Length);
            _freeCount = 0;
            for (int id = _highWater - 1; id >= 0; id--) _freeIds[_freeCount++] = id;
            TotalIdleCount = TotalActiveCount = LiveBucketCount = RetiredBucketCount = 0;
            Lru.InvalidateBackoff();
        }

        public bool MigrateSlotBucket<TInstance>(PoolSlotTable<TInstance> slots, int slotIndex, int newBucketId, int newOwnerId)
        {
            if (slots == null || !slots.IsAllocated(slotIndex) || !IsLive(newBucketId)) return false;
            ref var slot = ref slots[slotIndex];
            if ((slot.Flags & PoolSlotFlags.Returning) != 0) return false;
            if (_buckets[newBucketId].Key.OwnerId != newOwnerId || _buckets[newBucketId].Key.PrefabKey != slot.PrefabKey)
                return false;

            int oldBucketId = slot.BucketId;
            if (oldBucketId == newBucketId) { slot.OwnerId = newOwnerId; return true; }

            if ((slot.Flags & PoolSlotFlags.Active) != 0)
            {
                if ((uint)oldBucketId < (uint)_highWater && _buckets[oldBucketId].State != PoolBucketState.Free)
                    DecrementActive(oldBucketId);
                slot.BucketId = newBucketId;
                slot.OwnerId = newOwnerId;
                IncrementActive(newBucketId);
                return true;
            }
            if ((slot.Flags & PoolSlotFlags.Idle) != 0)
            {
                if (!RemoveIdleSlot(oldBucketId, slotIndex)) return false;
                slot.BucketId = newBucketId;
                slot.OwnerId = newOwnerId;
                EnqueueIdle(newBucketId, slotIndex, Lru.LastTouchTime(newBucketId), touch: false);
                return true;
            }
            return false;
        }

        public bool ValidateInvariants(out string error)
        {
            int idle = 0, active = 0, live = 0, retired = 0;
            for (int id = 0; id < _highWater; id++)
            {
                ref var b = ref _buckets[id];
                if (b.State == PoolBucketState.Free) continue;
                if (b.State == PoolBucketState.Live)
                {
                    live++;
                    var expected = IntrusiveLruIndex.Classify(_categoryEvictable[b.Category], b.IdleCount, b.ActiveCount, b.ReturningRefCount);
                    if (Lru.PartitionOf(id) != expected) { error = $"bucket {id} in {Lru.PartitionOf(id)} expected {expected}"; return false; }
                }
                else { retired++; if (Lru.PartitionOf(id) != LruPartition.Detached) { error = $"retired bucket {id} still in LRU"; return false; } }
                idle += b.IdleCount; active += b.ActiveCount;
            }
            if (idle != TotalIdleCount || active != TotalActiveCount || live != LiveBucketCount || retired != RetiredBucketCount)
            { error = $"counter drift idle={TotalIdleCount}/{idle} active={TotalActiveCount}/{active}"; return false; }
            return Lru.ValidateInvariants(out error);
        }
    }
}
