using System;
using System.Collections.Generic;

namespace ZeroEngine.Pool
{
    /// <summary>
    /// Generation-fenced O(1) LRU cache with active-pin protection and bounded batch eviction.
    /// Safe for pooled Addressables / async resource handles: pinned entries cannot be evicted,
    /// and generation fencing prevents stale async completions or double-releases from corrupting counts.
    /// </summary>
    public sealed class GenerationalLruCache<TKey, TValue>
    {
        private sealed class Entry
        {
            public TKey Key;
            public TValue Value;
            public int PinCount;
            public double LastTouchSeconds;
            public LinkedListNode<Entry> Node;
        }

        private readonly Dictionary<TKey, Entry> _entries;
        private readonly LinkedList<Entry> _lru = new();
        private long _generation = 1L;

        public GenerationalLruCache(int capacity = 64, IEqualityComparer<TKey> comparer = null)
        {
            if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
            Capacity = capacity;
            _entries = new Dictionary<TKey, Entry>(capacity, comparer);
        }

        public int Capacity { get; set; }
        public int Count => _entries.Count;
        public long Generation => _generation;

        public bool ContainsKey(TKey key) => _entries.ContainsKey(key);

        public bool TryGet(TKey key, double nowSeconds, out TValue value)
        {
            if (_entries.TryGetValue(key, out Entry entry))
            {
                entry.LastTouchSeconds = nowSeconds;
                MoveToMostRecent(entry);
                value = entry.Value;
                return true;
            }
            value = default;
            return false;
        }

        public bool TryAcquirePin(TKey key, double nowSeconds, out TValue value, out long leaseGeneration)
        {
            if (_entries.TryGetValue(key, out Entry entry))
            {
                entry.PinCount++;
                entry.LastTouchSeconds = nowSeconds;
                MoveToMostRecent(entry);
                value = entry.Value;
                leaseGeneration = _generation;
                return true;
            }
            value = default;
            leaseGeneration = 0L;
            return false;
        }

        public bool TryReleasePin(TKey key, long leaseGeneration, double nowSeconds)
        {
            if (leaseGeneration != _generation)
                return false;
            if (!_entries.TryGetValue(key, out Entry entry) || entry.PinCount <= 0)
                return false;

            entry.PinCount--;
            entry.LastTouchSeconds = nowSeconds;
            MoveToMostRecent(entry);
            return true;
        }

        public int GetPinCount(TKey key) => _entries.TryGetValue(key, out Entry entry) ? entry.PinCount : 0;

        public bool Put(TKey key, TValue value, double nowSeconds, out TValue replacedValue, bool pinOnInsert = false)
        {
            if (_entries.TryGetValue(key, out Entry existing))
            {
                replacedValue = existing.Value;
                existing.Value = value;
                existing.LastTouchSeconds = nowSeconds;
                if (pinOnInsert) existing.PinCount++;
                MoveToMostRecent(existing);
                return true;
            }

            replacedValue = default;
            var entry = new Entry
            {
                Key = key,
                Value = value,
                PinCount = pinOnInsert ? 1 : 0,
                LastTouchSeconds = nowSeconds
            };
            entry.Node = _lru.AddFirst(entry);
            _entries.Add(key, entry);
            return false;
        }

        public bool TryRemove(TKey key, out TValue removedValue, bool forceWhenPinned = false)
        {
            if (!_entries.TryGetValue(key, out Entry entry))
            {
                removedValue = default;
                return false;
            }
            if (!forceWhenPinned && entry.PinCount > 0)
            {
                removedValue = default;
                return false;
            }

            _entries.Remove(key);
            _lru.Remove(entry.Node);
            removedValue = entry.Value;
            return true;
        }

        public int EvictOverCapacity(List<KeyValuePair<TKey, TValue>> evicted, int maxEvictions = int.MaxValue)
        {
            if (evicted == null) throw new ArgumentNullException(nameof(evicted));
            int count = 0;
            var node = _lru.Last;
            while (node != null && _entries.Count > Capacity && count < maxEvictions)
            {
                var prev = node.Previous;
                var entry = node.Value;
                if (entry.PinCount == 0)
                {
                    _entries.Remove(entry.Key);
                    _lru.Remove(node);
                    evicted.Add(new KeyValuePair<TKey, TValue>(entry.Key, entry.Value));
                    count++;
                }
                node = prev;
            }
            return count;
        }

        public int EvictIdleOlderThan(double nowSeconds, double idleSeconds, List<KeyValuePair<TKey, TValue>> evicted, int maxEvictions = int.MaxValue)
        {
            if (evicted == null) throw new ArgumentNullException(nameof(evicted));
            if (idleSeconds < 0d) throw new ArgumentOutOfRangeException(nameof(idleSeconds));
            int count = 0;
            var node = _lru.Last;
            while (node != null && count < maxEvictions)
            {
                var prev = node.Previous;
                var entry = node.Value;
                if (entry.PinCount == 0 && (nowSeconds - entry.LastTouchSeconds) >= idleSeconds)
                {
                    _entries.Remove(entry.Key);
                    _lru.Remove(node);
                    evicted.Add(new KeyValuePair<TKey, TValue>(entry.Key, entry.Value));
                    count++;
                }
                node = prev;
            }
            return count;
        }

        public void ClearAndAdvanceGeneration(List<KeyValuePair<TKey, TValue>> cleared = null)
        {
            unchecked { _generation++; }
            if (_generation <= 0L) _generation = 1L;
            if (cleared != null)
            {
                for (var node = _lru.First; node != null; node = node.Next)
                    cleared.Add(new KeyValuePair<TKey, TValue>(node.Value.Key, node.Value.Value));
            }
            _entries.Clear();
            _lru.Clear();
        }

        private void MoveToMostRecent(Entry entry)
        {
            if (entry.Node != _lru.First)
            {
                _lru.Remove(entry.Node);
                _lru.AddFirst(entry.Node);
            }
        }
    }
}
