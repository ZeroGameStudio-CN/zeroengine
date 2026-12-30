using System;
using System.Collections.Generic;

namespace ZeroEngine.World.Presentation
{
    public sealed class WorldCameraPresentationRequest
    {
        public WorldCameraPresentationRequest(string profileId, string followTargetId, string lookTargetId,
            string blendInProfileId, string blendOutProfileId, string scopeId, string sourceId, string reason, int priority)
        {
            ProfileId = Require(profileId, nameof(profileId));
            FollowTargetId = Require(followTargetId, nameof(followTargetId));
            LookTargetId = lookTargetId?.Trim() ?? string.Empty;
            BlendInProfileId = Require(blendInProfileId, nameof(blendInProfileId));
            BlendOutProfileId = Require(blendOutProfileId, nameof(blendOutProfileId));
            ScopeId = Require(scopeId, nameof(scopeId));
            SourceId = Require(sourceId, nameof(sourceId));
            Reason = reason?.Trim() ?? string.Empty;
            Priority = priority;
        }

        public string ProfileId { get; }
        public string FollowTargetId { get; }
        public string LookTargetId { get; }
        public string BlendInProfileId { get; }
        public string BlendOutProfileId { get; }
        public string ScopeId { get; }
        public string SourceId { get; }
        public string Reason { get; }
        public int Priority { get; }

        private static string Require(string value, string name)
        {
            var n = value?.Trim();
            return string.IsNullOrEmpty(n) ? throw new ArgumentException("A non-empty presentation identifier is required.", name) : n;
        }
    }

    public readonly struct WorldCameraPresentationSnapshot : IEquatable<WorldCameraPresentationSnapshot>
    {
        private readonly WorldCameraPresentationRequest _request;
        internal WorldCameraPresentationSnapshot(long tokenId, WorldCameraPresentationRequest request) { TokenId = tokenId; _request = request; }

        public bool IsActive => _request != null;
        public long TokenId { get; }
        public string ProfileId => _request?.ProfileId ?? string.Empty;
        public string FollowTargetId => _request?.FollowTargetId ?? string.Empty;
        public string LookTargetId => _request?.LookTargetId ?? string.Empty;
        public string BlendInProfileId => _request?.BlendInProfileId ?? string.Empty;
        public string BlendOutProfileId => _request?.BlendOutProfileId ?? string.Empty;
        public string ScopeId => _request?.ScopeId ?? string.Empty;
        public string SourceId => _request?.SourceId ?? string.Empty;
        public string Reason => _request?.Reason ?? string.Empty;
        public int Priority => _request?.Priority ?? 0;

        public bool Equals(WorldCameraPresentationSnapshot other) =>
            TokenId == other.TokenId && (ReferenceEquals(_request, other._request) || (IsActive == other.IsActive
                && string.Equals(ProfileId, other.ProfileId, StringComparison.Ordinal)
                && string.Equals(FollowTargetId, other.FollowTargetId, StringComparison.Ordinal)
                && string.Equals(LookTargetId, other.LookTargetId, StringComparison.Ordinal)
                && string.Equals(BlendInProfileId, other.BlendInProfileId, StringComparison.Ordinal)
                && string.Equals(BlendOutProfileId, other.BlendOutProfileId, StringComparison.Ordinal)
                && string.Equals(ScopeId, other.ScopeId, StringComparison.Ordinal)
                && string.Equals(SourceId, other.SourceId, StringComparison.Ordinal)
                && string.Equals(Reason, other.Reason, StringComparison.Ordinal)
                && Priority == other.Priority));

        public override bool Equals(object obj) => obj is WorldCameraPresentationSnapshot other && Equals(other);
        public override int GetHashCode()
        {
            var h = new HashCode();
            h.Add(IsActive); h.Add(TokenId); h.Add(ProfileId, StringComparer.Ordinal);
            h.Add(FollowTargetId, StringComparer.Ordinal); h.Add(LookTargetId, StringComparer.Ordinal);
            h.Add(BlendInProfileId, StringComparer.Ordinal); h.Add(BlendOutProfileId, StringComparer.Ordinal);
            h.Add(ScopeId, StringComparer.Ordinal); h.Add(SourceId, StringComparer.Ordinal);
            h.Add(Reason, StringComparer.Ordinal); h.Add(Priority);
            return h.ToHashCode();
        }
        public static bool operator ==(WorldCameraPresentationSnapshot left, WorldCameraPresentationSnapshot right) => left.Equals(right);
        public static bool operator !=(WorldCameraPresentationSnapshot left, WorldCameraPresentationSnapshot right) => !left.Equals(right);
    }

    public sealed class WorldCameraPresentationLease : IDisposable
    {
        private WorldCameraPresentationCoordinator _coordinator;
        internal WorldCameraPresentationLease(WorldCameraPresentationCoordinator coordinator, long tokenId, WorldCameraPresentationRequest request)
        {
            _coordinator = coordinator;
            Snapshot = new WorldCameraPresentationSnapshot(tokenId, request);
        }
        public WorldCameraPresentationSnapshot Snapshot { get; }
        public long TokenId => Snapshot.TokenId;
        public bool IsReleased => _coordinator == null;
        public void Dispose() { var c = _coordinator; if (c == null) return; c.Release(TokenId); _coordinator = null; }
    }

    public sealed class WorldCameraPresentationCoordinator
    {
        private readonly PresentationRequests<WorldCameraPresentationRequest, WorldCameraPresentationSnapshot> _requests =
            new("Camera", static r => r.Priority, static (id, r) => new WorldCameraPresentationSnapshot(id, r));
        private long _nextTokenId;

        public event Action<WorldCameraPresentationSnapshot, WorldCameraPresentationSnapshot> EffectiveSnapshotChanged;
        public WorldCameraPresentationSnapshot EffectiveSnapshot => _requests.Effective;
        public int ActiveRequestCount => _requests.Count;
        public bool ContainsToken(long tokenId) => tokenId > 0 && _requests.Contains(tokenId);

        public WorldCameraPresentationLease Acquire(WorldCameraPresentationRequest request)
        {
            _requests.ValidateAcquire(request);
            var tokenId = ++_nextTokenId;
            _requests.Add(tokenId, request, EffectiveSnapshotChanged);
            return new WorldCameraPresentationLease(this, tokenId, request);
        }

        public void CopyActiveSnapshots(List<WorldCameraPresentationSnapshot> results) =>
            _requests.CopyTo(results, static (l, r) => l.TokenId.CompareTo(r.TokenId));

        internal void Release(long tokenId) => _requests.Release(tokenId, EffectiveSnapshotChanged, rollbackOnError: false);
    }
}
