using System;
using System.Collections.Generic;

namespace ZeroEngine.World.Navigation
{
    /// <summary>Full swept widths, in the same fixed units as passage clearances.</summary>
    public readonly struct TravelProfile
    {
        public int Width { get; }
        public int Height { get; }
        public int TurningWidth { get; }
        public uint Permissions { get; }

        public TravelProfile(int width, int height, int turningWidth, uint permissions = 0)
        {
            if (width <= 0 || height <= 0 || turningWidth < width)
                throw new ArgumentOutOfRangeException(nameof(width));
            Width = width;
            Height = height;
            TurningWidth = turningWidth;
            Permissions = permissions;
        }

        public static TravelProfile Rectangular(int width, int height, int length, uint permissions = 0)
        {
            if (length <= 0) throw new ArgumentOutOfRangeException(nameof(length));
            // Conservative clearance for a full rotation. Narrower swept turns need authored segments.
            int diameter = checked((int)Math.Ceiling(Math.Sqrt((double)width * width + (double)length * length)));
            return new TravelProfile(width, height, diameter, permissions);
        }
    }

    public readonly struct TravelLink
    {
        public int Id { get; }
        public int From { get; }
        public int To { get; }
        public int Duration { get; }
        public int Fare { get; }
        public int Width { get; }
        public int Height { get; }
        public int Turn { get; }
        public uint Requires { get; }
        public long First { get; }
        public long Close { get; }
        public int Interval { get; }

        /// <summary>One directed, FIFO service. Zero interval means continuous service.
        /// The departure window is [first, close). Distinct services use distinct links.</summary>
        public TravelLink(int id, int from, int to, int duration, int fare = 0,
            long first = 0, long close = long.MaxValue, int interval = 0,
            int width = int.MaxValue, int height = int.MaxValue, int turn = int.MaxValue,
            uint requires = 0)
        {
            if (id < 0 || from < 0 || to < 0 || from == to || duration <= 0 || fare < 0
                || first < 0 || close <= first || interval < 0 || width <= 0 || height <= 0 || turn <= 0)
                throw new ArgumentException("Invalid directed travel link.");
            Id = id;
            From = from;
            To = to;
            Duration = duration;
            Fare = fare;
            Width = width;
            Height = height;
            Turn = turn;
            Requires = requires;
            First = first;
            Close = close;
            Interval = interval;
        }

        public bool Admits(TravelProfile profile) =>
            profile.Width > 0 && profile.Width <= Width && profile.Height <= Height &&
            profile.TurningWidth <= Turn && (profile.Permissions & Requires) == Requires;

        public bool TryDepart(long at, out long departure)
        {
            departure = Math.Max(at, First);
            if (at < 0 || Duration <= 0 || departure >= Close) return false;
            if (Interval > 0)
            {
                long offset = (departure - First) % Interval;
                long wait = offset == 0 ? 0 : Interval - offset;
                if (wait >= Close - departure) return false;
                departure += wait;
            }
            return departure <= long.MaxValue - Duration;
        }
    }

    public readonly struct TravelLeg
    {
        public TravelLink Link { get; }
        public long Depart { get; }
        public long Arrival => Depart + Link.Duration;
        public long Revision { get; }
        internal TravelNetwork Network { get; }

        internal TravelLeg(TravelNetwork network, TravelLink link, long depart, long revision)
        {
            Network = network;
            Link = link;
            Depart = depart;
            Revision = revision;
        }
    }

    /// <summary>Immutable topology with mutable availability. Single-owner updates between slices.
    /// Nodes distinguish floors. A successful query is a quote, never a ticket or an arrival.</summary>
    public sealed class TravelNetwork
    {
        private readonly TravelLink[] _links;
        private readonly int[] _offsets;
        private readonly Dictionary<int, int> _indices;
        private readonly long[] _versions;
        private readonly bool[] _closed;

        public int NodeCount => _offsets.Length - 1;
        public long Revision { get; private set; }

        public TravelNetwork(int nodeCount, IReadOnlyList<TravelLink> links)
        {
            if (nodeCount <= 0 || nodeCount == int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(nodeCount));
            if (links == null) throw new ArgumentNullException(nameof(links));
            _links = new TravelLink[links.Count];
            _versions = new long[links.Count];
            _closed = new bool[links.Count];
            _offsets = new int[nodeCount + 1];
            _indices = new Dictionary<int, int>(links.Count);
            for (int i = 0; i < links.Count; i++)
            {
                TravelLink edge = links[i];
                if (edge.Duration <= 0 || edge.From >= nodeCount || edge.To >= nodeCount)
                    throw new ArgumentException("Invalid node or uninitialized link.", nameof(links));
                _links[i] = edge;
                ++_offsets[edge.From + 1];
            }
            Array.Sort(_links, (a, b) => a.From == b.From ? a.Id.CompareTo(b.Id) : a.From.CompareTo(b.From));
            for (int i = 0; i < _links.Length; i++) _indices.Add(_links[i].Id, i);
            for (int i = 1; i < _offsets.Length; i++) _offsets[i] += _offsets[i - 1];
        }

        public void SetOpen(int linkId, bool open)
        {
            int i = _indices[linkId];
            if (_closed[i] == !open) return;
            Revision = checked(Revision + 1);
            _closed[i] = !open;
            _versions[i] = Revision;
        }

        public bool StillValid(in TravelLeg leg) =>
            ReferenceEquals(leg.Network, this) && _indices.TryGetValue(leg.Link.Id, out int i)
            && !_closed[i] && _versions[i] == leg.Revision;

        internal int Start(int node) => _offsets[node];
        internal int End(int node) => _offsets[node + 1];
        internal bool Closed(int index) => _closed[index];
        internal long Version(int index) => _versions[index];
        internal TravelLink Link(int index) => _links[index];
    }
}
