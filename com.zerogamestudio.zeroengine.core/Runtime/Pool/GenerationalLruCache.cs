using System;
using System.Collections.Generic;

namespace ZeroEngine.Pool
{
    /// <summary>Generation-fenced O(1) LRU cache with active-pin protection and bounded batch eviction.</summary>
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
        public int GetPinCount(TKey key) => _entries.TryGetValue(key, out var entry) ? entry.PinCount : 0;

        public bool TryGet(TKey key, double nowSeconds, out TValue value)
        {
            if (_entries.TryGetValue(key, out var entry)) { TouchEntry(entry, nowSeconds); value = entry.Value; return true; }
            value = default; return false;
        }

        public bool TryAcquirePin(TKey key, double nowSeconds, out TValue value, out long leaseGeneration)
        {
            if (_entries.TryGetValue(key, out var entry))
            { entry.PinCount++; TouchEntry(entry, nowSeconds); value = entry.Value; leaseGeneration = _generation; return true; }
            value = default; leaseGeneration = 0L; return false;
        }

        public bool TryReleasePin(TKey key, long leaseGeneration, double nowSeconds)
        {
            if (leaseGeneration != _generation || !_entries.TryGetValue(key, out var entry) || entry.PinCount <= 0) return false;
            entry.PinCount--; TouchEntry(entry, nowSeconds); return true;
        }

        public bool Put(TKey key, TValue value, double nowSeconds, out TValue replacedValue, bool pinOnInsert = false)
        {
            if (_entries.TryGetValue(key, out var existing))
            {
                replacedValue = existing.Value; existing.Value = value;
                if (pinOnInsert) existing.PinCount++;
                TouchEntry(existing, nowSeconds);
                return true;
            }
            replacedValue = default;
            var entry = new Entry { Key = key, Value = value, PinCount = pinOnInsert ? 1 : 0, LastTouchSeconds = nowSeconds };
            entry.Node = _lru.AddFirst(entry);
            _entries.Add(key, entry);
            return false;
        }

        public bool TryRemove(TKey key, out TValue removedValue, bool forceWhenPinned = false)
        {
            if (!_entries.TryGetValue(key, out var entry) || (!forceWhenPinned && entry.PinCount > 0)) { removedValue = default; return false; }
            _entries.Remove(key); _lru.Remove(entry.Node); removedValue = entry.Value;
            return true;
        }

        public int EvictOverCapacity(List<KeyValuePair<TKey, TValue>> evicted, int maxEvictions = int.MaxValue) =>
            EvictCore(evicted, maxEvictions, onlyWhileOverCapacity: true, 0d, -1d);

        public int EvictIdleOlderThan(double nowSeconds, double idleSeconds, List<KeyValuePair<TKey, TValue>> evicted, int maxEvictions = int.MaxValue)
        {
            if (idleSeconds < 0d) throw new ArgumentOutOfRangeException(nameof(idleSeconds));
            return EvictCore(evicted, maxEvictions, onlyWhileOverCapacity: false, nowSeconds, idleSeconds);
        }

        public void ClearAndAdvanceGeneration(List<KeyValuePair<TKey, TValue>> cleared = null)
        {
            unchecked { _generation++; }
            if (_generation <= 0L) _generation = 1L;
            if (cleared != null)
                for (var node = _lru.First; node != null; node = node.Next) cleared.Add(new KeyValuePair<TKey, TValue>(node.Value.Key, node.Value.Value));
            _entries.Clear(); _lru.Clear();
        }

        private int EvictCore(List<KeyValuePair<TKey, TValue>> evicted, int maxEvictions, bool onlyWhileOverCapacity, double nowSeconds, double minIdleSeconds)
        {
            if (evicted == null) throw new ArgumentNullException(nameof(evicted));
            int count = 0;
            for (var node = _lru.Last; node != null && count < maxEvictions && (!onlyWhileOverCapacity || _entries.Count > Capacity);)
            {
                var prev = node.Previous;
                var entry = node.Value;
                if (entry.PinCount == 0 && (onlyWhileOverCapacity || (nowSeconds - entry.LastTouchSeconds) >= minIdleSeconds))
                {
                    _entries.Remove(entry.Key); _lru.Remove(node);
                    evicted.Add(new KeyValuePair<TKey, TValue>(entry.Key, entry.Value));
                    count++;
                }
                node = prev;
            }
            return count;
        }

        private void TouchEntry(Entry entry, double nowSeconds)
        {
            entry.LastTouchSeconds = nowSeconds;
            if (entry.Node != _lru.First) { _lru.Remove(entry.Node); _lru.AddFirst(entry.Node); }
        }
    }
}
