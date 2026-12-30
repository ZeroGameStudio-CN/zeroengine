using System;

namespace ZeroEngine.Pool.Core
{
    public enum LruPartition : byte
    {
        Detached = 0,
        EvictableNonEmpty = 1,
        EvictableIdleEmpty = 2,
        NonEvictable = 3,
    }

    /// <summary>
    /// Zero-allocation, array-indexed intrusive doubly-linked LRU with three physical partitions
    /// kept strictly monotonic by <c>lastTouchTime</c> (head = newest, tail = oldest).
    /// </summary>
    public sealed class IntrusiveLruIndex
    {
        private const int PartitionCount = 4;
        private const int None = -1;

        private int[] _prev;
        private int[] _next;
        private float[] _lastTouchTime;
        private LruPartition[] _partition;
        private readonly int[] _head = { None, None, None, None };
        private readonly int[] _tail = { None, None, None, None };
        private readonly int[] _count = new int[PartitionCount];

        public IntrusiveLruIndex(int initialCapacity = 16)
        {
            int capacity = Math.Max(4, initialCapacity);
            _prev = new int[capacity];
            _next = new int[capacity];
            _lastTouchTime = new float[capacity];
            _partition = new LruPartition[capacity];
        }

        public float NextEvictScanTime { get; set; } = float.NegativeInfinity;
        public int Capacity => _prev.Length;
        public int Count(LruPartition partition) => _count[(int)partition];
        public int Head(LruPartition partition) => _head[(int)partition];
        public int Tail(LruPartition partition) => _tail[(int)partition];
        public int Older(int id) => _next[id];
        public int Newer(int id) => _prev[id];
        public float LastTouchTime(int id) => _lastTouchTime[id];
        public LruPartition PartitionOf(int id) => id >= 0 && id < _partition.Length ? _partition[id] : LruPartition.Detached;
        public void InvalidateBackoff() => NextEvictScanTime = float.NegativeInfinity;

        public static LruPartition Classify(bool categoryEvictable, int idleCount, int activeCount, int returningRefCount)
        {
            if (!categoryEvictable) return LruPartition.NonEvictable;
            if (idleCount > 0) return LruPartition.EvictableNonEmpty;
            return activeCount == 0 && returningRefCount == 0 ? LruPartition.EvictableIdleEmpty : LruPartition.NonEvictable;
        }

        public void EnsureCapacity(int capacity)
        {
            if (capacity <= _prev.Length) return;
            int size = _prev.Length;
            while (size < capacity) size *= 2;
            Array.Resize(ref _prev, size);
            Array.Resize(ref _next, size);
            Array.Resize(ref _lastTouchTime, size);
            Array.Resize(ref _partition, size);
        }

        public void Add(int id, float touchTime, bool categoryEvictable, int idleCount, int activeCount, int returningRefCount)
        {
            EnsureCapacity(id + 1);
            if (_partition[id] != LruPartition.Detached) Unlink(id);
            _lastTouchTime[id] = touchTime;
            Link(id, Classify(categoryEvictable, idleCount, activeCount, returningRefCount));
        }

        public void Remove(int id)
        {
            if (id >= 0 && id < _partition.Length && _partition[id] != LruPartition.Detached)
                Unlink(id);
        }

        public LruPartition UpdateBucketPartition(int id, bool categoryEvictable, int idleCount, int activeCount, int returningRefCount)
        {
            if (id < 0 || id >= _partition.Length || _partition[id] == LruPartition.Detached) return LruPartition.Detached;
            var target = Classify(categoryEvictable, idleCount, activeCount, returningRefCount);
            if (_partition[id] == target) return target;
            Unlink(id);
            Link(id, target);
            return target;
        }

        public void Touch(int id, float touchTime)
        {
            if (id < 0 || id >= _partition.Length) return;
            var partition = _partition[id];
            float oldTs = _lastTouchTime[id];
            _lastTouchTime[id] = touchTime;
            if (partition == LruPartition.Detached) return;
            if (touchTime < oldTs && (partition == LruPartition.EvictableNonEmpty || partition == LruPartition.EvictableIdleEmpty))
                InvalidateBackoff();
            int p = (int)partition;
            if (_head[p] == id && (_next[id] == None || _lastTouchTime[_next[id]] <= touchTime)) return;
            UnlinkFrom(id, p);
            InsertOrdered(id, p);
        }

        private void Link(int id, LruPartition partition)
        {
            _partition[id] = partition;
            InsertOrdered(id, (int)partition);
            if (partition == LruPartition.EvictableNonEmpty || partition == LruPartition.EvictableIdleEmpty)
                InvalidateBackoff();
        }

        private void Unlink(int id)
        {
            UnlinkFrom(id, (int)_partition[id]);
            _partition[id] = LruPartition.Detached;
        }

        private void UnlinkFrom(int id, int p)
        {
            int prev = _prev[id], next = _next[id];
            if (prev != None) _next[prev] = next; else _head[p] = next;
            if (next != None) _prev[next] = prev; else _tail[p] = prev;
            _prev[id] = None;
            _next[id] = None;
            _count[p]--;
        }

        private void InsertOrdered(int id, int p)
        {
            float ts = _lastTouchTime[id];
            int head = _head[p], tail = _tail[p];
            _count[p]++;
            if (head == None) { _prev[id] = None; _next[id] = None; _head[p] = id; _tail[p] = id; return; }
            if (ts >= _lastTouchTime[head]) { InsertBefore(id, head, p); return; }
            if (ts < _lastTouchTime[tail])
            {
                _prev[id] = tail; _next[id] = None; _next[tail] = id; _tail[p] = id;
                return;
            }
            if (_lastTouchTime[head] - ts <= ts - _lastTouchTime[tail])
            {
                int cursor = _next[head];
                while (cursor != None && _lastTouchTime[cursor] > ts) cursor = _next[cursor];
                InsertBefore(id, cursor, p);
            }
            else
            {
                int cursor = tail;
                while (_prev[cursor] != None && _lastTouchTime[_prev[cursor]] <= ts) cursor = _prev[cursor];
                InsertBefore(id, cursor, p);
            }
        }

        private void InsertBefore(int id, int anchor, int p)
        {
            int prev = _prev[anchor];
            _prev[id] = prev;
            _next[id] = anchor;
            _prev[anchor] = id;
            if (prev != None) _next[prev] = id; else _head[p] = id;
        }

        public bool ValidateInvariants(out string error)
        {
            for (int p = 1; p < PartitionCount; p++)
            {
                int n = 0, prev = None;
                float prevTs = float.PositiveInfinity;
                for (int cursor = _head[p]; cursor != None; cursor = _next[cursor])
                {
                    if ((int)_partition[cursor] != p) { error = $"node {cursor} partition mismatch"; return false; }
                    if (_prev[cursor] != prev) { error = $"node {cursor} broken prev link"; return false; }
                    if (_lastTouchTime[cursor] > prevTs) { error = $"partition {(LruPartition)p} not monotonic at {cursor}"; return false; }
                    prevTs = _lastTouchTime[cursor];
                    prev = cursor;
                    if (++n > _prev.Length) { error = "cycle"; return false; }
                }
                if (prev != _tail[p]) { error = $"partition {(LruPartition)p} tail mismatch"; return false; }
                if (n != _count[p]) { error = $"partition {(LruPartition)p} count {_count[p]} != {n}"; return false; }
            }
            error = null;
            return true;
        }
    }
}
