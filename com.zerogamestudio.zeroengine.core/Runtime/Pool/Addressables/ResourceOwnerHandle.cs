using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using UnityEngine;
using UnityEngine.ResourceManagement.AsyncOperations;
using Object = UnityEngine.Object;

namespace ZeroEngine.Pool.Addressables
{
    /// <summary>Identity comparer for <see cref="GameObject"/> keys that stays stable after native destruction.</summary>
    public sealed class UnityObjectReferenceComparer : IEqualityComparer<GameObject>
    {
        public static readonly UnityObjectReferenceComparer Instance = new();
        private UnityObjectReferenceComparer() { }
        public bool Equals(GameObject x, GameObject y) => ReferenceEquals(x, y);
        public int GetHashCode(GameObject obj) => RuntimeHelpers.GetHashCode(obj);
    }

    /// <summary>Generation-scoped ownership token tying an Addressables handle to a non-zero <see cref="OwnerId"/>.</summary>
    public sealed class ResourceOwnerHandle
    {
        private static int _nextOwnerId;
        private readonly WeakReference<Object> _rootSourceAsset;

        public ResourceOwnerHandle(AsyncOperationHandle handle, string ownerKey = null, Object rootSource = null)
        {
            int id = Interlocked.Increment(ref _nextOwnerId);
            if (id == 0) id = Interlocked.Increment(ref _nextOwnerId);
            OwnerId = id;
            Handle = handle;
            OwnerKey = ownerKey;
            _rootSourceAsset = rootSource ? new WeakReference<Object>(rootSource) : null;
        }

        public int OwnerId { get; }
        public AsyncOperationHandle Handle { get; }
        public string OwnerKey { get; }
        public bool IsRetired { get; private set; }
        public bool IsLive => !IsRetired && Handle.IsValid();

        public bool MatchesRootAsset(Object sourcePrefab) =>
            sourcePrefab && _rootSourceAsset != null
            && _rootSourceAsset.TryGetTarget(out var root) && ReferenceEquals(root, sourcePrefab);

        public void Retire() => IsRetired = true;
    }
}
