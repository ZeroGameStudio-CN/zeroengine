using System;
using System.Collections.Generic;

namespace ZeroEngine.World.Presentation
{
    public sealed class WorldInteriorOccupancyRequest
    {
        public WorldInteriorOccupancyRequest(string subjectId, string interiorId, string sourceId, string reason, int priority)
        {
            SubjectId = Require(subjectId, nameof(subjectId));
            InteriorId = Require(interiorId, nameof(interiorId));
            SourceId = Require(sourceId, nameof(sourceId));
            Reason = reason?.Trim() ?? string.Empty;
            Priority = priority;
        }

        public string SubjectId { get; }
        public string InteriorId { get; }
        public string SourceId { get; }
        public string Reason { get; }
        public int Priority { get; }

        private static string Require(string value, string name)
        {
            var n = value?.Trim();
            return string.IsNullOrEmpty(n) ? throw new ArgumentException("A non-empty occupancy identifier is required.", name) : n;
        }
    }

    public readonly struct WorldInteriorOccupancySnapshot : IEquatable<WorldInteriorOccupancySnapshot>
    {
        private readonly string _subjectId, _interiorId, _sourceId, _reason;

        internal WorldInteriorOccupancySnapshot(long tokenId, WorldInteriorOccupancyRequest request)
        {
            IsOccupied = true; TokenId = tokenId;
            _subjectId = request.SubjectId; _interiorId = request.InteriorId;
            _sourceId = request.SourceId; _reason = request.Reason; Priority = request.Priority;
        }

        private WorldInteriorOccupancySnapshot(string subjectId)
        {
            IsOccupied = false; TokenId = 0; _subjectId = subjectId;
            _interiorId = _sourceId = _reason = string.Empty; Priority = 0;
        }

        public bool IsOccupied { get; }
        public long TokenId { get; }
        public string SubjectId => _subjectId ?? string.Empty;
        public string InteriorId => _interiorId ?? string.Empty;
        public string SourceId => _sourceId ?? string.Empty;
        public string Reason => _reason ?? string.Empty;
        public int Priority { get; }

        internal static WorldInteriorOccupancySnapshot Inactive(string subjectId) => new(subjectId);

        public bool Equals(WorldInteriorOccupancySnapshot other) =>
            IsOccupied == other.IsOccupied && TokenId == other.TokenId
            && string.Equals(SubjectId, other.SubjectId, StringComparison.Ordinal)
            && string.Equals(InteriorId, other.InteriorId, StringComparison.Ordinal)
            && string.Equals(SourceId, other.SourceId, StringComparison.Ordinal)
            && string.Equals(Reason, other.Reason, StringComparison.Ordinal) && Priority == other.Priority;

        public override bool Equals(object obj) => obj is WorldInteriorOccupancySnapshot other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(IsOccupied, TokenId, SubjectId, InteriorId, SourceId, Reason, Priority);
        public static bool operator ==(WorldInteriorOccupancySnapshot l, WorldInteriorOccupancySnapshot r) => l.Equals(r);
        public static bool operator !=(WorldInteriorOccupancySnapshot l, WorldInteriorOccupancySnapshot r) => !l.Equals(r);
    }

    public sealed class WorldInteriorOccupancyLease : IDisposable
    {
        private WorldInteriorOccupancyCoordinator _coordinator;
        internal WorldInteriorOccupancyLease(WorldInteriorOccupancyCoordinator coordinator, long tokenId, WorldInteriorOccupancyRequest request)
        {
            _coordinator = coordinator;
            Snapshot = new WorldInteriorOccupancySnapshot(tokenId, request);
        }
        public WorldInteriorOccupancySnapshot Snapshot { get; }
        public long TokenId => Snapshot.TokenId;
        public bool IsReleased => _coordinator == null;
        public void Dispose() { var c = _coordinator; if (c == null) return; c.Release(TokenId); _coordinator = null; }
    }

    public sealed class WorldInteriorOccupancyCoordinator
    {
        private readonly Dictionary<long, WorldInteriorOccupancyRequest> _requests = new();
        private readonly Dictionary<string, WorldInteriorOccupancySnapshot> _effectiveBySubject = new(StringComparer.Ordinal);
        private long _nextTokenId;
        private bool _dispatching;

        public event Action<WorldInteriorOccupancySnapshot, WorldInteriorOccupancySnapshot> EffectiveSnapshotChanged;
        public int ActiveRequestCount => _requests.Count;

        public WorldInteriorOccupancyLease Acquire(WorldInteriorOccupancyRequest request)
        {
            CheckDispatching();
            if (request == null) throw new ArgumentNullException(nameof(request));
            var tokenId = ++_nextTokenId;
            _requests.Add(tokenId, request);
            try { RecalculateSubject(request.SubjectId, true); }
            catch { _requests.Remove(tokenId); RecalculateSubject(request.SubjectId, false); throw; }
            return new WorldInteriorOccupancyLease(this, tokenId, request);
        }

        public WorldInteriorOccupancySnapshot GetEffectiveSnapshot(string subjectId)
        {
            var id = NormalizeSubjectId(subjectId);
            return _effectiveBySubject.TryGetValue(id, out var snapshot) ? snapshot : WorldInteriorOccupancySnapshot.Inactive(id);
        }

        public void CopyActiveSnapshots(List<WorldInteriorOccupancySnapshot> results)
        {
            if (results == null) throw new ArgumentNullException(nameof(results));
            results.Clear();
            foreach (var p in _requests) results.Add(new WorldInteriorOccupancySnapshot(p.Key, p.Value));
            results.Sort(static (l, r) => { int c = string.CompareOrdinal(l.SubjectId, r.SubjectId); return c != 0 ? c : l.TokenId.CompareTo(r.TokenId); });
        }

        internal void Release(long tokenId)
        {
            CheckDispatching();
            if (!_requests.Remove(tokenId, out var request)) return;
            RecalculateSubject(request.SubjectId, true);
        }

        private void RecalculateSubject(string subjectId, bool notify)
        {
            long winId = 0; WorldInteriorOccupancyRequest winReq = null;
            foreach (var p in _requests)
            {
                if (!string.Equals(p.Value.SubjectId, subjectId, StringComparison.Ordinal)) continue;
                if (winReq != null && (p.Value.Priority < winReq.Priority || (p.Value.Priority == winReq.Priority && p.Key < winId))) continue;
                winId = p.Key; winReq = p.Value;
            }
            var prev = _effectiveBySubject.TryGetValue(subjectId, out var cur) ? cur : WorldInteriorOccupancySnapshot.Inactive(subjectId);
            var next = winReq == null ? WorldInteriorOccupancySnapshot.Inactive(subjectId) : new WorldInteriorOccupancySnapshot(winId, winReq);
            if (prev == next) return;
            if (next.IsOccupied) _effectiveBySubject[subjectId] = next; else _effectiveBySubject.Remove(subjectId);
            if (!notify || EffectiveSnapshotChanged == null) return;
            _dispatching = true;
            try { EffectiveSnapshotChanged.Invoke(prev, next); }
            finally { _dispatching = false; }
        }

        private void CheckDispatching() { if (_dispatching) throw new InvalidOperationException("Interior occupancy requests cannot be mutated during change dispatch."); }
        private static string NormalizeSubjectId(string subjectId)
        {
            var n = subjectId?.Trim();
            return string.IsNullOrEmpty(n) ? throw new ArgumentException("A non-empty subject identifier is required.", nameof(subjectId)) : n;
        }
    }
}
