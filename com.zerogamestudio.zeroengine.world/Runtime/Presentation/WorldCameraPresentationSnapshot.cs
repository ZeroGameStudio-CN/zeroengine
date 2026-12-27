using System;

namespace ZeroEngine.World.Presentation
{
    public readonly struct WorldCameraPresentationSnapshot : IEquatable<WorldCameraPresentationSnapshot>
    {
        // Requests are immutable. Copies of a snapshot only need the request and its token.
        private readonly WorldCameraPresentationRequest _request;

        internal WorldCameraPresentationSnapshot(
            long tokenId,
            WorldCameraPresentationRequest request)
        {
            TokenId = tokenId;
            _request = request;
        }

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

        public bool Equals(WorldCameraPresentationSnapshot other)
        {
            if (TokenId != other.TokenId) return false;
            if (ReferenceEquals(_request, other._request)) return true;
            return IsActive == other.IsActive
                   && string.Equals(ProfileId, other.ProfileId, StringComparison.Ordinal)
                   && string.Equals(FollowTargetId, other.FollowTargetId, StringComparison.Ordinal)
                   && string.Equals(LookTargetId, other.LookTargetId, StringComparison.Ordinal)
                   && string.Equals(BlendInProfileId, other.BlendInProfileId, StringComparison.Ordinal)
                   && string.Equals(BlendOutProfileId, other.BlendOutProfileId, StringComparison.Ordinal)
                   && string.Equals(ScopeId, other.ScopeId, StringComparison.Ordinal)
                   && string.Equals(SourceId, other.SourceId, StringComparison.Ordinal)
                   && string.Equals(Reason, other.Reason, StringComparison.Ordinal)
                   && Priority == other.Priority;
        }

        public override bool Equals(object obj)
        {
            return obj is WorldCameraPresentationSnapshot other && Equals(other);
        }

        public override int GetHashCode()
        {
            var hashCode = new HashCode();
            hashCode.Add(IsActive);
            hashCode.Add(TokenId);
            hashCode.Add(ProfileId, StringComparer.Ordinal);
            hashCode.Add(FollowTargetId, StringComparer.Ordinal);
            hashCode.Add(LookTargetId, StringComparer.Ordinal);
            hashCode.Add(BlendInProfileId, StringComparer.Ordinal);
            hashCode.Add(BlendOutProfileId, StringComparer.Ordinal);
            hashCode.Add(ScopeId, StringComparer.Ordinal);
            hashCode.Add(SourceId, StringComparer.Ordinal);
            hashCode.Add(Reason, StringComparer.Ordinal);
            hashCode.Add(Priority);
            return hashCode.ToHashCode();
        }

        public static bool operator ==(
            WorldCameraPresentationSnapshot left,
            WorldCameraPresentationSnapshot right)
        {
            return left.Equals(right);
        }

        public static bool operator !=(
            WorldCameraPresentationSnapshot left,
            WorldCameraPresentationSnapshot right)
        {
            return !left.Equals(right);
        }
    }
}
