using System;
using System.Collections.Generic;

namespace ZeroEngine.World.Presentation
{
    public sealed class WorldVisibilityRequest
    {
        public WorldVisibilityRequest(string targetId, string channelId, string sourceId, string reason, float visibility)
        {
            TargetId = Require(targetId, nameof(targetId));
            ChannelId = Require(channelId, nameof(channelId));
            SourceId = Require(sourceId, nameof(sourceId));
            if (float.IsNaN(visibility) || float.IsInfinity(visibility) || visibility < 0f || visibility > 1f)
                throw new ArgumentOutOfRangeException(nameof(visibility), visibility, "Visibility must be finite and between zero and one.");
            Reason = reason?.Trim() ?? string.Empty;
            Visibility = visibility;
        }

        public string TargetId { get; }
        public string ChannelId { get; }
        public string SourceId { get; }
        public string Reason { get; }
        public float Visibility { get; }

        private static string Require(string value, string name)
        {
            var n = value?.Trim();
            return string.IsNullOrEmpty(n) ? throw new ArgumentException("A non-empty visibility identifier is required.", name) : n;
        }
    }

    public readonly struct WorldVisibilityRequestSnapshot
    {
        private readonly string _targetId, _channelId, _sourceId, _reason;
        internal WorldVisibilityRequestSnapshot(long tokenId, WorldVisibilityRequest r)
        {
            TokenId = tokenId; _targetId = r.TargetId; _channelId = r.ChannelId;
            _sourceId = r.SourceId; _reason = r.Reason; Visibility = r.Visibility;
        }
        public long TokenId { get; }
        public string TargetId => _targetId ?? string.Empty;
        public string ChannelId => _channelId ?? string.Empty;
        public string SourceId => _sourceId ?? string.Empty;
        public string Reason => _reason ?? string.Empty;
        public float Visibility { get; }
    }

    public readonly struct WorldVisibilitySnapshot
    {
        private readonly string _targetId;
        internal WorldVisibilitySnapshot(string targetId, float visibility) { _targetId = targetId; Visibility = visibility; }
        public string TargetId => _targetId ?? string.Empty;
        public float Visibility { get; }
    }

    public sealed class WorldVisibilityLease : IDisposable
    {
        private WorldVisibilityCoordinator _coordinator;
        internal WorldVisibilityLease(WorldVisibilityCoordinator coordinator, long tokenId, WorldVisibilityRequest request)
        {
            _coordinator = coordinator;
            Snapshot = new WorldVisibilityRequestSnapshot(tokenId, request);
        }
        public WorldVisibilityRequestSnapshot Snapshot { get; }
        public long TokenId => Snapshot.TokenId;
        public bool IsReleased => _coordinator == null;
        public void Dispose() { var c = _coordinator; if (c == null) return; c.Release(TokenId); _coordinator = null; }
    }

    public sealed class WorldVisibilityCoordinator
    {
        private readonly Dictionary<long, WorldVisibilityRequest> _requests = new();
        private readonly Dictionary<string, float> _effectiveByTarget = new(StringComparer.Ordinal);
        private long _nextTokenId;
        private bool _dispatching;

        public event Action<WorldVisibilitySnapshot, WorldVisibilitySnapshot> EffectiveVisibilityChanged;
        public int ActiveRequestCount => _requests.Count;

        public WorldVisibilityLease Acquire(WorldVisibilityRequest request)
        {
            CheckDispatching();
            if (request == null) throw new ArgumentNullException(nameof(request));
            var tokenId = ++_nextTokenId;
            _requests.Add(tokenId, request);
            try { RecalculateTarget(request.TargetId, true); }
            catch { _requests.Remove(tokenId); RecalculateTarget(request.TargetId, false); throw; }
            return new WorldVisibilityLease(this, tokenId, request);
        }

        public WorldVisibilitySnapshot GetEffectiveSnapshot(string targetId)
        {
            var id = NormalizeTargetId(targetId);
            return new WorldVisibilitySnapshot(id, _effectiveByTarget.TryGetValue(id, out var v) ? v : 1f);
        }

        public void CopyActiveSnapshots(List<WorldVisibilityRequestSnapshot> results)
        {
            if (results == null) throw new ArgumentNullException(nameof(results));
            results.Clear();
            foreach (var p in _requests) results.Add(new WorldVisibilityRequestSnapshot(p.Key, p.Value));
            results.Sort(static (l, r) =>
            {
                int c = string.CompareOrdinal(l.TargetId, r.TargetId);
                if (c != 0) return c;
                c = string.CompareOrdinal(l.ChannelId, r.ChannelId);
                return c != 0 ? c : l.TokenId.CompareTo(r.TokenId);
            });
        }

        internal void Release(long tokenId)
        {
            CheckDispatching();
            if (!_requests.Remove(tokenId, out var request)) return;
            RecalculateTarget(request.TargetId, true);
        }

        private void RecalculateTarget(string targetId, bool notify)
        {
            var minByChannel = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (var r in _requests.Values)
            {
                if (!string.Equals(r.TargetId, targetId, StringComparison.Ordinal)) continue;
                if (minByChannel.TryGetValue(r.ChannelId, out var curMin) && curMin <= r.Visibility) continue;
                minByChannel[r.ChannelId] = r.Visibility;
            }
            var channels = new List<string>(minByChannel.Keys);
            channels.Sort(StringComparer.Ordinal);
            double product = 1d;
            foreach (var ch in channels) product *= minByChannel[ch];
            float next = (float)Math.Max(0d, Math.Min(1d, product));
            float prev = _effectiveByTarget.TryGetValue(targetId, out var cur) ? cur : 1f;
            if (prev.Equals(next)) return;
            if (next.Equals(1f)) _effectiveByTarget.Remove(targetId); else _effectiveByTarget[targetId] = next;
            if (!notify || EffectiveVisibilityChanged == null) return;
            _dispatching = true;
            try { EffectiveVisibilityChanged.Invoke(new WorldVisibilitySnapshot(targetId, prev), new WorldVisibilitySnapshot(targetId, next)); }
            finally { _dispatching = false; }
        }

        private void CheckDispatching() { if (_dispatching) throw new InvalidOperationException("Visibility requests cannot be mutated during change dispatch."); }
        private static string NormalizeTargetId(string targetId)
        {
            var n = targetId?.Trim();
            return string.IsNullOrEmpty(n) ? throw new ArgumentException("A non-empty target identifier is required.", nameof(targetId)) : n;
        }
    }
}
