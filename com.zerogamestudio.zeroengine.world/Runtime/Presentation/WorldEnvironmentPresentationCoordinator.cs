using System;
using System.Collections.Generic;

namespace ZeroEngine.World.Presentation
{
    public sealed class WorldEnvironmentPresentationRequest
    {
        public WorldEnvironmentPresentationRequest(string profileId, string blendInProfileId, string blendOutProfileId,
            string scopeId, string sourceId, string reason, int priority)
        {
            ProfileId = Require(profileId, nameof(profileId));
            BlendInProfileId = Require(blendInProfileId, nameof(blendInProfileId));
            BlendOutProfileId = Require(blendOutProfileId, nameof(blendOutProfileId));
            ScopeId = Require(scopeId, nameof(scopeId));
            SourceId = Require(sourceId, nameof(sourceId));
            Reason = reason?.Trim() ?? string.Empty;
            Priority = priority;
        }

        public string ProfileId { get; }
        public string BlendInProfileId { get; }
        public string BlendOutProfileId { get; }
        public string ScopeId { get; }
        public string SourceId { get; }
        public string Reason { get; }
        public int Priority { get; }

        private static string Require(string value, string name)
        {
            var n = value?.Trim();
            return string.IsNullOrEmpty(n) ? throw new ArgumentException("A non-empty environment presentation identifier is required.", name) : n;
        }
    }

    public readonly struct WorldEnvironmentPresentationSnapshot : IEquatable<WorldEnvironmentPresentationSnapshot>
    {
        private readonly WorldEnvironmentPresentationRequest _request;
        internal WorldEnvironmentPresentationSnapshot(long tokenId, WorldEnvironmentPresentationRequest request) { TokenId = tokenId; _request = request; }

        public bool IsActive => _request != null;
        public long TokenId { get; }
        public string ProfileId => _request?.ProfileId ?? string.Empty;
        public string BlendInProfileId => _request?.BlendInProfileId ?? string.Empty;
        public string BlendOutProfileId => _request?.BlendOutProfileId ?? string.Empty;
        public string ScopeId => _request?.ScopeId ?? string.Empty;
        public string SourceId => _request?.SourceId ?? string.Empty;
        public string Reason => _request?.Reason ?? string.Empty;
        public int Priority => _request?.Priority ?? 0;

        public bool Equals(WorldEnvironmentPresentationSnapshot other) =>
            TokenId == other.TokenId && (ReferenceEquals(_request, other._request) || (IsActive == other.IsActive
                && string.Equals(ProfileId, other.ProfileId, StringComparison.Ordinal)
                && string.Equals(BlendInProfileId, other.BlendInProfileId, StringComparison.Ordinal)
                && string.Equals(BlendOutProfileId, other.BlendOutProfileId, StringComparison.Ordinal)
                && string.Equals(ScopeId, other.ScopeId, StringComparison.Ordinal)
                && string.Equals(SourceId, other.SourceId, StringComparison.Ordinal)
                && string.Equals(Reason, other.Reason, StringComparison.Ordinal)
                && Priority == other.Priority));

        public override bool Equals(object obj) => obj is WorldEnvironmentPresentationSnapshot other && Equals(other);
        public override int GetHashCode()
        {
            var h = new HashCode();
            h.Add(IsActive); h.Add(TokenId); h.Add(ProfileId, StringComparer.Ordinal);
            h.Add(BlendInProfileId, StringComparer.Ordinal); h.Add(BlendOutProfileId, StringComparer.Ordinal);
            h.Add(ScopeId, StringComparer.Ordinal); h.Add(SourceId, StringComparer.Ordinal);
            h.Add(Reason, StringComparer.Ordinal); h.Add(Priority);
            return h.ToHashCode();
        }
        public static bool operator ==(WorldEnvironmentPresentationSnapshot left, WorldEnvironmentPresentationSnapshot right) => left.Equals(right);
        public static bool operator !=(WorldEnvironmentPresentationSnapshot left, WorldEnvironmentPresentationSnapshot right) => !left.Equals(right);
    }

    public sealed class WorldEnvironmentPresentationLease : IDisposable
    {
        private WorldEnvironmentPresentationCoordinator _coordinator;
        internal WorldEnvironmentPresentationLease(WorldEnvironmentPresentationCoordinator coordinator, long tokenId, WorldEnvironmentPresentationRequest request)
        {
            _coordinator = coordinator;
            Snapshot = new WorldEnvironmentPresentationSnapshot(tokenId, request);
        }
        public WorldEnvironmentPresentationSnapshot Snapshot { get; }
        public long TokenId => Snapshot.TokenId;
        public bool IsReleased => _coordinator == null;
        public void Dispose() { var c = _coordinator; if (c == null) return; c.Release(TokenId); _coordinator = null; }
    }

    public sealed class WorldEnvironmentPresentationCoordinator
    {
        private readonly PresentationRequests<WorldEnvironmentPresentationRequest, WorldEnvironmentPresentationSnapshot> _requests =
            new("Environment", static r => r.Priority, static (id, r) => new WorldEnvironmentPresentationSnapshot(id, r));
        private readonly int _ownerThreadId = Environment.CurrentManagedThreadId;
        private long _nextTokenId;

        public event Action<WorldEnvironmentPresentationSnapshot, WorldEnvironmentPresentationSnapshot> EffectiveSnapshotChanged;
        public WorldEnvironmentPresentationSnapshot EffectiveSnapshot { get { CheckThread(); return _requests.Effective; } }
        public int ActiveRequestCount { get { CheckThread(); return _requests.Count; } }

        public WorldEnvironmentPresentationLease Acquire(WorldEnvironmentPresentationRequest request)
        {
            CheckThread();
            _requests.ValidateAcquire(request);
            if (_nextTokenId == long.MaxValue) throw new InvalidOperationException("Environment presentation request tokens have been exhausted.");
            var tokenId = ++_nextTokenId;
            _requests.Add(tokenId, request, EffectiveSnapshotChanged);
            return new WorldEnvironmentPresentationLease(this, tokenId, request);
        }

        public void CopyActiveSnapshots(List<WorldEnvironmentPresentationSnapshot> results)
        {
            CheckThread();
            _requests.CopyTo(results, static (l, r) => l.TokenId.CompareTo(r.TokenId));
        }

        internal void Release(long tokenId) { CheckThread(); _requests.Release(tokenId, EffectiveSnapshotChanged, rollbackOnError: true); }

        private void CheckThread()
        {
            if (Environment.CurrentManagedThreadId != _ownerThreadId)
                throw new InvalidOperationException("Environment presentation coordination must stay on its owning thread.");
        }
    }
}
