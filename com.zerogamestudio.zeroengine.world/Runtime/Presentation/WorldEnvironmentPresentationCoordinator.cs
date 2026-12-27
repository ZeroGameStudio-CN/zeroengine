using System;
using System.Collections.Generic;

namespace ZeroEngine.World.Presentation
{
    public sealed class WorldEnvironmentPresentationCoordinator
    {
        private readonly PresentationRequests<WorldEnvironmentPresentationRequest, WorldEnvironmentPresentationSnapshot> _requests =
            new("Environment", static request => request.Priority, static (id, request) => new WorldEnvironmentPresentationSnapshot(id, request));
        private readonly int _ownerThreadId = Environment.CurrentManagedThreadId;
        private long _nextTokenId;

        public event Action<WorldEnvironmentPresentationSnapshot, WorldEnvironmentPresentationSnapshot>
            EffectiveSnapshotChanged;

        public WorldEnvironmentPresentationSnapshot EffectiveSnapshot
        {
            get
            {
                ThrowIfNotOwnerThread();
                return _requests.Effective;
            }
        }

        public int ActiveRequestCount
        {
            get
            {
                ThrowIfNotOwnerThread();
                return _requests.Count;
            }
        }

        public WorldEnvironmentPresentationLease Acquire(
            WorldEnvironmentPresentationRequest request)
        {
            ThrowIfNotOwnerThread();
            _requests.ValidateAcquire(request);
            var tokenId = NextTokenId();
            _requests.Add(tokenId, request, EffectiveSnapshotChanged);
            return new WorldEnvironmentPresentationLease(this, tokenId, request);
        }

        public void CopyActiveSnapshots(List<WorldEnvironmentPresentationSnapshot> results)
        {
            ThrowIfNotOwnerThread();
            _requests.CopyTo(results, static (left, right) => left.TokenId.CompareTo(right.TokenId));
        }

        internal void Release(long tokenId)
        {
            ThrowIfNotOwnerThread();
            _requests.Release(tokenId, EffectiveSnapshotChanged, rollbackOnError: true);
        }

        private long NextTokenId()
        {
            if (_nextTokenId == long.MaxValue)
            {
                throw new InvalidOperationException(
                    "Environment presentation request tokens have been exhausted.");
            }

            return ++_nextTokenId;
        }

        private void ThrowIfNotOwnerThread()
        {
            if (Environment.CurrentManagedThreadId != _ownerThreadId)
            {
                throw new InvalidOperationException(
                    "Environment presentation coordination must stay on its owning thread.");
            }
        }
    }
}
