using System;

namespace ZeroEngine.World.Navigation
{
    /// <summary>
    /// A bounded, bidirectional passage. Actors remain inside until they physically leave.
    /// Admission policies apply only to new entrants. One queue per doorway or lane.
    /// </summary>
    public sealed class PassageQueue
    {
        private struct Request
        {
            internal int Id, Direction, Priority;
            internal long Since;
            internal bool Fits, Inside;
        }

        private readonly Request[] _requests;
        private readonly int _batchSize;
        private readonly long _maxWait;
        private int _count, _direction, _admitted;
        private long _now;

        public int Capacity { get; }
        public int Inside { get; private set; }
        public int Waiting => _count - Inside;

        public PassageQueue(int queueCapacity, int capacity, int batchSize, long maxWait)
        {
            if (queueCapacity < capacity || capacity < 1 || batchSize < 1 || maxWait < 1)
                throw new ArgumentOutOfRangeException(nameof(queueCapacity));
            _requests = new Request[queueCapacity];
            _batchSize = batchSize;
            _maxWait = maxWait;
            Capacity = capacity;
        }

        public bool IsInside(int id)
        {
            int i = Find(id);
            return i >= 0 && _requests[i].Inside;
        }

        public bool Join(int id, bool reverse, long now, bool fits, bool exiting, bool loaded)
        {
            CheckTime(now);
            if (id < 0 || !fits || _count == _requests.Length || Find(id) >= 0) return false;
            _requests[_count++] = new Request
            {
                Id = id, Direction = reverse ? -1 : 1, Since = now, Fits = true,
                Priority = (exiting ? 2 : 0) + (loaded ? 1 : 0)
            };
            return true;
        }

        public bool SetClearance(int id, bool fits)
        {
            int i = Find(id);
            if (i < 0) return false;
            _requests[i].Fits = fits;
            return true;
        }

        public bool Cancel(int id) => Remove(id, false);
        public bool Leave(int id) => Remove(id, true);

        public bool TryEnter(long now, bool open, out int id)
        {
            CheckTime(now);
            id = -1;
            if (!open || Inside >= Capacity) return false;

            int forward = -1, reverse = -1;
            for (int i = 0; i < _count; ++i)
            {
                ref Request r = ref _requests[i];
                if (r.Inside)
                {
                    if (!r.Fits) return false;
                    continue;
                }
                if (!r.Fits) continue;
                if (r.Direction > 0) forward = Best(forward, i);
                else reverse = Best(reverse, i);
            }
            if (forward < 0 && reverse < 0) return false;
            int same = _direction > 0 ? forward : reverse;
            int opposite = _direction > 0 ? reverse : forward;
            bool yield = opposite >= 0 && (_admitted >= _batchSize ||
                now - _requests[opposite].Since >= _maxWait);
            int chosen;
            if (_direction == 0) chosen = Best(forward, reverse);
            else if (yield || same < 0)
            {
                if (Inside != 0) return false;
                chosen = opposite;
            }
            else chosen = same;
            ref Request accepted = ref _requests[chosen];
            if (accepted.Direction != _direction)
            {
                _direction = accepted.Direction;
                _admitted = 0;
            }
            if (_admitted < _batchSize) ++_admitted;
            accepted.Inside = true;
            ++Inside;
            id = accepted.Id;
            return true;
        }

        private int Best(int a, int b)
        {
            if (a < 0 || b < 0) return a < 0 ? b : a;
            ref Request x = ref _requests[a];
            ref Request y = ref _requests[b];
            bool overdueX = _now - x.Since >= _maxWait;
            bool overdueY = _now - y.Since >= _maxWait;
            if (overdueX != overdueY) return overdueX ? a : b;
            if (!overdueX && x.Priority != y.Priority) return x.Priority > y.Priority ? a : b;
            if (x.Since != y.Since) return x.Since < y.Since ? a : b;
            return x.Id < y.Id ? a : b;
        }

        private void CheckTime(long now)
        {
            if (now < _now) throw new ArgumentOutOfRangeException(nameof(now));
            _now = now;
        }

        private int Find(int id)
        {
            for (int i = 0; i < _count; ++i)
                if (_requests[i].Id == id) return i;
            return -1;
        }

        private bool Remove(int id, bool inside)
        {
            int index = Find(id);
            if (index < 0 || _requests[index].Inside != inside) return false;
            if (inside) --Inside;
            _requests[index] = _requests[--_count];
            return true;
        }
    }
}
