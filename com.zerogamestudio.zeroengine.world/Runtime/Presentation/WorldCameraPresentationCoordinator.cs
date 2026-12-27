using System;
using System.Collections.Generic;

namespace ZeroEngine.World.Presentation
{
    public sealed class WorldCameraPresentationCoordinator
    {
        private readonly PresentationRequests<WorldCameraPresentationRequest, WorldCameraPresentationSnapshot> _requests =
            new("Camera", static request => request.Priority, static (id, request) => new WorldCameraPresentationSnapshot(id, request));
        private long _nextTokenId;

        public event Action<WorldCameraPresentationSnapshot, WorldCameraPresentationSnapshot>
            EffectiveSnapshotChanged;

        public WorldCameraPresentationSnapshot EffectiveSnapshot => _requests.Effective;
        public int ActiveRequestCount => _requests.Count;

        public bool ContainsToken(long tokenId)
        {
            return tokenId > 0 && _requests.Contains(tokenId);
        }

        public WorldCameraPresentationLease Acquire(WorldCameraPresentationRequest request)
        {
            _requests.ValidateAcquire(request);
            var tokenId = ++_nextTokenId;
            _requests.Add(tokenId, request, EffectiveSnapshotChanged);
            return new WorldCameraPresentationLease(this, tokenId, request);
        }

        public void CopyActiveSnapshots(List<WorldCameraPresentationSnapshot> results)
        {
            _requests.CopyTo(results, static (left, right) => left.TokenId.CompareTo(right.TokenId));
        }

        internal void Release(long tokenId)
        {
            _requests.Release(tokenId, EffectiveSnapshotChanged, rollbackOnError: false);
        }
    }
}
