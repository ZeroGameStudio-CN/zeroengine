using System;

namespace ZeroEngine.World.Navigation
{
    public enum TravelStatus { Idle, Searching, Found, NoRoute, CapacityExceeded, Modified }

    [Flags]
    public enum TravelRejection
    {
        None = 0, Closed = 1, Access = 2, TooSmall = 4, LastService = 8, Deadline = 16, Budget = 32
    }

    /// <summary>
    /// Reusable earliest-arrival search with a fare ceiling. Waiting at a node is allowed.
    /// A later but cheaper arrival is retained. Time limits are inclusive for arrival.
    /// Work and storage are explicit; an exhausted search never advertises a partial path.
    /// </summary>
    public sealed class TravelSearch
    {
        private struct Label
        {
            internal long Time, Depart;
            internal int Spent, Node, Parent, Edge, Previous, Count;
            internal bool Obsolete;
        }

        private readonly TravelNetwork _network;
        private readonly Label[] _labels;
        private readonly int[] _heap;
        private readonly int[] _heads;
        private int _count, _size, _active, _next, _target, _budget;
        private long _deadline, _revision;
        private TravelProfile _profile;

        public TravelStatus Status { get; private set; }
        public TravelRejection Rejections { get; private set; }
        public int LabelsUsed => _count;
        public int LegCount => HasAnswer ? _labels[_active].Count : 0;
        public long Arrival => HasAnswer ? _labels[_active].Time : throw new InvalidOperationException();
        public int Fare => HasAnswer ? _labels[_active].Spent : throw new InvalidOperationException();
        private bool HasAnswer => Status == TravelStatus.Found;

        public TravelSearch(TravelNetwork network, int capacity)
        {
            _network = network ?? throw new ArgumentNullException(nameof(network));
            if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
            _labels = new Label[capacity];
            _heap = new int[capacity];
            _heads = new int[network.NodeCount];
        }

        public void Begin(int from, int to, long at, long deadline, int budget, TravelProfile profile)
        {
            if ((uint)from >= _network.NodeCount || (uint)to >= _network.NodeCount ||
                at < 0 || deadline < at || budget < 0 || profile.Width <= 0)
                throw new ArgumentException("Invalid route request.");
            _count = _size = 0;
            _active = -1;
            _target = to;
            _budget = budget;
            _deadline = deadline;
            _profile = profile;
            _revision = _network.Revision;
            Rejections = TravelRejection.None;
            Status = TravelStatus.Searching;
            Array.Clear(_heads, 0, _heads.Length);
            Offer(new Label { Node = from, Time = at, Parent = -1, Edge = -1 });
        }

        /// <summary>One unit is one heap removal or one arc examination, never a whole fan-out.</summary>
        public TravelStatus Step(int units)
        {
            if (units < 1) throw new ArgumentOutOfRangeException(nameof(units));
            if (Status != TravelStatus.Searching) return Status;
            if (_revision != _network.Revision) return Status = TravelStatus.Modified;
            while (units-- > 0)
            {
                if (_active < 0 || _next == _network.End(_labels[_active].Node))
                {
                    if (_size == 0) return Status = TravelStatus.NoRoute;
                    _active = Pop();
                    ref Label head = ref _labels[_active];
                    if (head.Obsolete) { _active = -1; continue; }
                    if (head.Node == _target) return Status = TravelStatus.Found;
                    _next = _network.Start(head.Node);
                    continue;
                }
                Expand(_next++);
                if (Status == TravelStatus.CapacityExceeded) break;
            }
            return Status;
        }

        /// <summary>Callers check the individual quoted legs again before use.</summary>
        public bool TryCopyTo(TravelLeg[] buffer)
        {
            if (!HasAnswer || buffer == null || buffer.Length < LegCount || _revision != _network.Revision) return false;
            int cursor = _active;
            for (int i = LegCount - 1; i >= 0; --i)
            {
                ref Label step = ref _labels[cursor];
                buffer[i] = new TravelLeg(_network, _network.Link(step.Edge), step.Depart, _network.Version(step.Edge));
                cursor = step.Parent;
            }
            return true;
        }

        private void Expand(int index)
        {
            ref Label from = ref _labels[_active];
            TravelLink edge = _network.Link(index);
            if (_network.Closed(index)) { Rejections |= TravelRejection.Closed; return; }
            if (!edge.Admits(_profile))
            {
                Rejections |= (_profile.Permissions & edge.Requires) != edge.Requires
                    ? TravelRejection.Access : TravelRejection.TooSmall;
                return;
            }
            if (edge.Fare > _budget - from.Spent) { Rejections |= TravelRejection.Budget; return; }
            if (!edge.TryDepart(from.Time, out long depart)) { Rejections |= TravelRejection.LastService; return; }
            long arrival = depart + edge.Duration;
            if (arrival > _deadline) { Rejections |= TravelRejection.Deadline; return; }
            Offer(new Label
            {
                Time = arrival, Depart = depart, Node = edge.To, Spent = from.Spent + edge.Fare,
                Edge = index, Parent = _active, Count = from.Count + 1
            });
        }

        private void Offer(Label item)
        {
            int head = _heads[item.Node] - 1;
            for (int i = head; i >= 0; i = _labels[i].Previous)
            {
                ref Label other = ref _labels[i];
                if (other.Obsolete) continue;
                if (other.Time <= item.Time && other.Spent <= item.Spent) return;
                if (other.Time >= item.Time && other.Spent >= item.Spent) other.Obsolete = true;
            }
            if (_count == _labels.Length) { Status = TravelStatus.CapacityExceeded; return; }
            int added = _count++;
            item.Previous = head;
            _labels[added] = item;
            _heads[item.Node] = added + 1;
            int slot = _size++;
            while (slot > 0)
            {
                int parent = (slot - 1) / 2;
                if (!Before(added, _heap[parent])) break;
                _heap[slot] = _heap[parent];
                slot = parent;
            }
            _heap[slot] = added;
        }

        private bool Before(int a, int b)
        {
            ref Label x = ref _labels[a];
            ref Label y = ref _labels[b];
            if (x.Time != y.Time) return x.Time < y.Time;
            return x.Spent != y.Spent ? x.Spent < y.Spent : a < b;
        }

        private int Pop()
        {
            int first = _heap[0], last = _heap[--_size], i = 0;
            while (i < _size / 2)
            {
                int child = i * 2 + 1;
                if (child + 1 < _size && Before(_heap[child + 1], _heap[child])) ++child;
                if (!Before(_heap[child], last)) break;
                _heap[i] = _heap[child];
                i = child;
            }
            _heap[i] = last;
            return first;
        }
    }
}
