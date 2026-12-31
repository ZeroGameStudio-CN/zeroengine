using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using UnityEngine;
using UnityEngine.ResourceManagement.AsyncOperations;
using Object = UnityEngine.Object;
using UnityAddressables = UnityEngine.AddressableAssets.Addressables;

namespace ZeroEngine.Pool.Addressables
{
    /// <summary>
    /// Tracks prefab/asset Addressables ownership, ancestor/lease boundaries, multi-owner live fallback,
    /// late-owner lease backfill with atomic slot migration, and O(1) owner retirement.
    /// </summary>
    public sealed class ResourceOwnerRegistry
    {
        private sealed class PrefabDependencyOwners { public readonly List<ResourceOwnerHandle> Owners = new(2); public bool HasExplicitOwner; }
        private sealed class PooledCloneMetadata { public Object SourcePrefab; public bool HasSourcePrefab, LeaseWasInferred; public int OwnerlessCheckedVersion = -1; }

        private ConditionalWeakTable<Object, PrefabDependencyOwners> _prefabOwners = new();
        private readonly Dictionary<ResourceOwnerHandle, HashSet<GameObject>> _ownedClones = new();
        private ConditionalWeakTable<GameObject, PooledCloneMetadata> _cloneMetadata = new();
        private List<GameObject> _destroyedByPoolScratch = new(32), _residualScratch = new(16);
        private ManagedObjectPool _pool;
        private int _registryVersion;
        private bool _hasAnyRegistrations;
        private long _derivedDependencyRegistrationCount;

        public ResourceOwnerRegistry(ManagedObjectPool pool = null) => _pool = pool;
        public ManagedObjectPool Pool => _pool;
        public bool HasAnyRegistrations => _hasAnyRegistrations;
        public int RegistryVersion => _registryVersion;
        public long DerivedDependencyRegistrationCount => Interlocked.Read(ref _derivedDependencyRegistrationCount);
        public Action<AsyncOperationHandle> AcquireHandleOverride { get; set; }
        public Action<AsyncOperationHandle> ReleaseHandleOverride { get; set; }
        public Action<ResourceOwnerHandle> OnOwnerRetired { get; set; }

        public void BindPool(ManagedObjectPool pool) => _pool = pool;
        public void NotifyOwnerRegistryChanged() { unchecked { _registryVersion++; } }
        public void ResetTelemetryCounters() => Interlocked.Exchange(ref _derivedDependencyRegistrationCount, 0);
        public void Clear() { _prefabOwners = new(); _cloneMetadata = new(); _ownedClones.Clear(); _hasAnyRegistrations = false; NotifyOwnerRegistryChanged(); }
        private bool HasAnyTrackedOwners => _hasAnyRegistrations || AddressableCloneLease.HasAnySharedLeases;

        public ResourceOwnerHandle RegisterAddressableOwner(Object source, AsyncOperationHandle handle, string ownerKey = null)
        {
            if (!source || !handle.IsValid()) return null;
            var owner = new ResourceOwnerHandle(handle, ownerKey, PoolObjectIdentity.NormalizeSourcePrefab(source));
            RegisterAddressablePrefab(source, owner, preferAsPrimary: true, markExplicitOwner: true);
            return owner;
        }

        public void RegisterAddressablePrefab(Object source, AsyncOperationHandle handle)
        {
            var asset = source && handle.IsValid() ? PoolObjectIdentity.NormalizeSourcePrefab(source) : null;
            if (!asset) return;
            var reg = BeginRegistration(asset, markExplicitOwner: true, out var stale);
            if (!PromoteExistingHandle(reg.Owners, handle)) reg.Owners.Insert(0, new ResourceOwnerHandle(handle));
            PurgeStaleInferredBuckets(asset, stale);
        }

        public void RegisterAddressablePrefab(Object source, ResourceOwnerHandle owner, bool preferAsPrimary = true, bool markExplicitOwner = false)
        {
            var asset = source && owner != null && owner.Handle.IsValid() ? PoolObjectIdentity.NormalizeSourcePrefab(source) : null;
            if (!asset) return;
            var reg = BeginRegistration(asset, markExplicitOwner, out var stale);
            int existing = reg.Owners.IndexOf(owner);
            if (preferAsPrimary) { if (existing > 0) reg.Owners.RemoveAt(existing); if (existing != 0) reg.Owners.Insert(0, owner); }
            else if (existing < 0) reg.Owners.Add(owner);
            PurgeStaleInferredBuckets(asset, stale, excludeOwner: owner);
        }

        public void UnregisterAddressableOwner(Object source, ResourceOwnerHandle owner)
        {
            if (ReferenceEquals(source, null) || owner == null) return;
            Object asset = source is Component c && c ? c.gameObject : source;
            if (_prefabOwners.TryGetValue(asset, out var reg) && reg.Owners.Remove(owner)) NotifyOwnerRegistryChanged();
        }

        public void RegisterInferredParentDependencies(Object asset, Object inferredParent)
        {
            if (!asset || !inferredParent || !HasAnyTrackedOwners) return;
            var target = PoolObjectIdentity.NormalizeSourcePrefab(asset);
            if (!target || (_prefabOwners.TryGetValue(target, out var existing) && existing.HasExplicitOwner)) return;
            RegisterDerivedCore(asset, inferredParent, null, markExplicitOwner: false);
        }

        public void RegisterDerivedAssetDependencies(Object asset, Object owner, Object fallbackOwner = null) => RegisterDerivedCore(asset, owner, fallbackOwner, true);

        private void RegisterDerivedCore(Object asset, Object owner, Object fallbackOwner, bool markExplicitOwner)
        {
            if (!asset || !HasAnyTrackedOwners) return;
            var token = FindOwner(owner, allowRetired: true, out bool ownerHasExplicit);
            if (token == null && !ownerHasExplicit) token = FindOwner(fallbackOwner, allowRetired: true, out _);
            var target = token != null ? PoolObjectIdentity.NormalizeSourcePrefab(asset) : null;
            if (!target) return;

            var reg = _prefabOwners.GetValue(target, static _ => new PrefabDependencyOwners());
            var stale = markExplicitOwner && !reg.HasExplicitOwner ? TakeStaleInferredOwners(reg.Owners) : null;
            if (markExplicitOwner) reg.HasExplicitOwner = true;
            PruneInvalidOwners(reg.Owners);
            if (token.IsRetired && HasLiveOwner(reg.Owners)) return;
            if (!reg.Owners.Contains(token)) { reg.Owners.Add(token); _hasAnyRegistrations = true; NotifyOwnerRegistryChanged(); Interlocked.Increment(ref _derivedDependencyRegistrationCount); }
            PurgeStaleInferredBuckets(target, stale, excludeOwner: token);
        }

        public ResourceOwnerHandle FindOwner(Object source, bool allowRetired = true) => FindOwner(source, allowRetired, out _);

        public ResourceOwnerHandle FindOwner(Object source, bool allowRetired, out bool hasExplicitBoundary)
        {
            hasExplicitBoundary = false;
            if (!source || !HasAnyTrackedOwners) return null;

            var prefabGo = source as GameObject ?? (source as Component)?.gameObject;
            if (!prefabGo)
            {
                if (!_prefabOwners.TryGetValue(source, out var nonGoReg)) return null;
                hasExplicitBoundary = nonGoReg.HasExplicitOwner;
                var best = FindBestOwner(nonGoReg.Owners, out bool live);
                return live || allowRetired ? best : null;
            }

            ResourceOwnerHandle firstRetired = null;
            for (var current = prefabGo.transform; current; current = current.parent)
            {
                var currentGo = current.gameObject;
                if (AddressableCloneLease.TryGetSharedOwner(currentGo, out var leaseOwner))
                {
                    hasExplicitBoundary = true;
                    if (leaseOwner.IsLive) return leaseOwner;
                    if (firstRetired == null && leaseOwner.Handle.IsValid()) firstRetired = leaseOwner;
                    return allowRetired ? firstRetired : null;
                }
                if (!_prefabOwners.TryGetValue(currentGo, out var reg)) continue;
                var found = FindBestOwner(reg.Owners, out bool isLive);
                if (found != null) { if (isLive) { hasExplicitBoundary = reg.HasExplicitOwner; return found; } firstRetired ??= found; }
                if (reg.HasExplicitOwner) { hasExplicitBoundary = true; return allowRetired ? firstRetired : null; }
            }
            return allowRetired ? firstRetired : null;
        }

        public bool HasExplicitOwnerBoundary(Object source)
        {
            if (!source || !HasAnyTrackedOwners) return false;
            var prefabGo = source as GameObject ?? (source as Component)?.gameObject;
            if (!prefabGo) return _prefabOwners.TryGetValue(source, out var reg) && reg.HasExplicitOwner;
            for (var current = prefabGo.transform; current; current = current.parent)
                if (AddressableCloneLease.TryGetSharedOwner(current.gameObject, out _) || (_prefabOwners.TryGetValue(current.gameObject, out var reg) && reg.HasExplicitOwner)) return true;
            return false;
        }

        public bool HasOnlyRetiredOwners(Object source) { if (!source || !HasAnyTrackedOwners) return false; var best = FindOwner(source, true, out _); return best != null && !best.IsLive; }

        public bool IsAssetOwnedByHandle(Object asset, ResourceOwnerHandle owner)
        { var target = asset && owner != null ? PoolObjectIdentity.NormalizeSourcePrefab(asset) : null; return target && _prefabOwners.TryGetValue(target, out var reg) && reg.Owners.Contains(owner); }

        public AsyncOperationHandle AcquirePrefabOwnerDependencies(Object source, out ResourceOwnerHandle ownerHandle)
        {
            ownerHandle = FindOwner(source, allowRetired: true, out _);
            if (ownerHandle != null && ownerHandle.Handle.IsValid()) { AcquireHandle(ownerHandle.Handle); return ownerHandle.Handle; }
            ownerHandle = null; return default;
        }

        public void TrackOwnedClone(ResourceOwnerHandle owner, GameObject instance)
        {
            if (owner == null || !instance) return;
            if (!_ownedClones.TryGetValue(owner, out var clones)) _ownedClones[owner] = clones = new HashSet<GameObject>(UnityObjectReferenceComparer.Instance);
            clones.Add(instance);
        }

        public void UntrackOwnedClone(ResourceOwnerHandle owner, GameObject instance)
        {
            if (owner == null || ReferenceEquals(instance, null) || !_ownedClones.TryGetValue(owner, out var clones)) return;
            clones.Remove(instance); if (clones.Count == 0) _ownedClones.Remove(owner);
        }

        public void RecordPooledCloneSource(GameObject instanceGo, Object sourcePrefab, bool leaseWasInferred = false)
        {
            if (!instanceGo || !sourcePrefab) return;
            var meta = _cloneMetadata.GetValue(instanceGo, static _ => new PooledCloneMetadata());
            var normalized = PoolObjectIdentity.NormalizeSourcePrefab(sourcePrefab);
            if (!ReferenceEquals(meta.SourcePrefab, normalized)) meta.OwnerlessCheckedVersion = -1;
            meta.SourcePrefab = normalized; meta.HasSourcePrefab = true; meta.LeaseWasInferred = leaseWasInferred;
        }

        public bool IsCloneSourceDestroyed(GameObject candidateGo) =>
            candidateGo && _cloneMetadata.TryGetValue(candidateGo, out var meta) && meta.HasSourcePrefab && !meta.SourcePrefab;

        public bool IsCloneSourceCompatible(GameObject candidateGo, Object expectedSource)
        {
            if (!candidateGo || !_cloneMetadata.TryGetValue(candidateGo, out var meta) || !meta.HasSourcePrefab) return true;
            return meta.SourcePrefab && (!expectedSource || ReferenceEquals(meta.SourcePrefab, expectedSource));
        }

        public bool IsPooledCloneRetiredOrStale(GameObject candidateGo, out ResourceOwnerHandle cloneOwner)
        {
            cloneOwner = AddressableCloneLease.GetSharedOwner(candidateGo);
            if (cloneOwner != null && !cloneOwner.IsLive) return true;
            if (!candidateGo || !_cloneMetadata.TryGetValue(candidateGo, out var meta) || !meta.HasSourcePrefab) return false;
            if (!meta.SourcePrefab) return true;
            if (cloneOwner != null && _hasAnyRegistrations && _prefabOwners.TryGetValue(meta.SourcePrefab, out var reg) && reg.HasExplicitOwner)
            {
                PruneInvalidOwners(reg.Owners);
                if (!reg.Owners.Contains(cloneOwner) && (meta.LeaseWasInferred || reg.Owners.Count > 0)) return true;
            }
            return false;
        }

        public bool IsOwnerKeyCompatible(GameObject candidateGo, string requiredOwnerKey)
        {
            if (string.IsNullOrEmpty(requiredOwnerKey)) return true;
            var owner = AddressableCloneLease.GetSharedOwner(candidateGo);
            if (owner == null || !owner.IsLive || !string.Equals(owner.OwnerKey, requiredOwnerKey, StringComparison.Ordinal)) return false;
            return candidateGo && _cloneMetadata.TryGetValue(candidateGo, out var meta) && meta.HasSourcePrefab && meta.SourcePrefab && owner.MatchesRootAsset(meta.SourcePrefab);
        }

        public int ResolveReusableBucket(Object source, int explicitKeyId, out ResourceOwnerHandle primaryLiveOwner)
        {
            primaryLiveOwner = FindOwner(source, allowRetired: false, out _);
            int prefabKey = _pool != null && source ? _pool.TryGetPrefabKey(source) : 0;
            if (prefabKey <= 0) return -1;
            if (primaryLiveOwner != null)
            {
                int primaryBucket = _pool.Buckets.Find(prefabKey, explicitKeyId, primaryLiveOwner.OwnerId);
                if (primaryBucket >= 0 && _pool.Buckets.GetIdleCount(primaryBucket) > 0) return primaryBucket;
            }
            var normalized = PoolObjectIdentity.NormalizeSourcePrefab(source);
            PrefabDependencyOwners reg = null; if (normalized) _prefabOwners.TryGetValue(normalized, out reg);

            int unownedFallback = -1;
            var allBuckets = _pool.Buckets.GetBucketsForPrefab(prefabKey, explicitKeyId);
            for (int i = 0; i < allBuckets.Count; i++)
            {
                int id = allBuckets[i];
                if (_pool.Buckets.GetIdleCount(id) <= 0) continue;
                int ownerId = _pool.Buckets.GetKey(id).OwnerId;
                if (ownerId == 0) { if (unownedFallback < 0) unownedFallback = id; continue; }
                if (IsLiveRegisteredOwnerId(reg, ownerId)) return id;
            }
            return unownedFallback;
        }

        public bool BackfillLeaseIfMissing(GameObject go, Object sourceOverride = null, int explicitKeyId = 0, int category = 0)
        {
            if (!go || !HasAnyTrackedOwners || AddressableCloneLease.TryGetSharedOwner(go, out _)) return false;
            _cloneMetadata.TryGetValue(go, out var meta);
            var source = sourceOverride ? sourceOverride : (meta != null && meta.HasSourcePrefab ? meta.SourcePrefab : null);
            if (!source) return false;

            var normalized = PoolObjectIdentity.NormalizeSourcePrefab(source);
            bool noParent = normalized is not GameObject srcGo || !srcGo.transform.parent;
            if (noParent && meta != null && meta.HasSourcePrefab && meta.OwnerlessCheckedVersion == _registryVersion && ReferenceEquals(normalized, meta.SourcePrefab)) return false;

            var lateHandle = AcquirePrefabOwnerDependencies(source, out var lateOwner);
            if (!lateHandle.IsValid())
            {
                if (noParent && meta != null && meta.HasSourcePrefab && ReferenceEquals(normalized, meta.SourcePrefab)) meta.OwnerlessCheckedVersion = _registryVersion;
                return false;
            }
            try
            {
                AddressableCloneLease.AttachShared(go, lateHandle, lateOwner, this, _pool, true, explicitKeyId, category);
                RecordPooledCloneSource(go, source, leaseWasInferred: !HasExplicitOwnerBoundary(source));
                lateHandle = default; return true;
            }
            finally { if (lateHandle.IsValid()) ReleaseHandle(lateHandle); }
        }

        public int RetireOwner(ResourceOwnerHandle owner, bool destroyIdleClones = true, Transform ownerRoot = null, bool requireParentOwnership = true)
        {
            if (owner == null) return 0;
            owner.Retire(); NotifyOwnerRegistryChanged(); OnOwnerRetired?.Invoke(owner);
            if (!destroyIdleClones) return 0;

            bool hasTracked = _ownedClones.TryGetValue(owner, out var tracked) && tracked.Count > 0;
            List<GameObject> destroyedByPool = hasTracked && _pool != null ? TakeScratch(ref _destroyedByPoolScratch, tracked.Count) : null;
            try
            {
                int destroyed = _pool != null ? _pool.RetireOwner(owner.OwnerId, true, ownerRoot, destroyedByPool, requireParentOwnership) : 0;
                if (!_ownedClones.TryGetValue(owner, out tracked) || tracked.Count == 0) return destroyed;
                if (RemoveDestroyedFromTracked(tracked, destroyedByPool)) { _ownedClones.Remove(owner); return destroyed; }
                destroyed += DestroyResidualTrackedClones(tracked, ownerRoot, requireParentOwnership);
                tracked.RemoveWhere(static go => !go);
                if (tracked.Count == 0) _ownedClones.Remove(owner);
                return destroyed;
            }
            finally { ReturnScratch(ref _destroyedByPoolScratch, destroyedByPool); }
        }

        private static bool RemoveDestroyedFromTracked(HashSet<GameObject> tracked, List<GameObject> destroyedByPool)
        {
            if (destroyedByPool == null) return false;
            for (int i = 0; i < destroyedByPool.Count; i++) tracked.Remove(destroyedByPool[i]);
            return tracked.Count == 0;
        }

        private int DestroyResidualTrackedClones(HashSet<GameObject> tracked, Transform ownerRoot, bool requireParentOwnership)
        {
            var residual = TakeScratch(ref _residualScratch, 16);
            try
            {
                foreach (var go in tracked) if (go && !go.activeSelf && (_pool == null || !_pool.IsActiveOrReserved(go))) residual.Add(go);
                if (residual.Count == 0) return 0;
                for (int i = 0; i < residual.Count; i++) tracked.Remove(residual[i]);
                return _pool != null ? _pool.DestroyRetiredClones(residual, ownerRoot, null, requireParentOwnership) : DestroyUnpooledClones(residual, requireParentOwnership ? ownerRoot : null);
            }
            finally { ReturnScratch(ref _residualScratch, residual); }
        }

        private static List<GameObject> TakeScratch(ref List<GameObject> slot, int initialCapacity)
        { var list = slot ?? new List<GameObject>(initialCapacity); slot = null; return list; }

        private static void ReturnScratch(ref List<GameObject> slot, List<GameObject> list)
        { if (list == null) return; list.Clear(); if (slot == null) slot = list; }

        private PrefabDependencyOwners BeginRegistration(Object asset, bool markExplicitOwner, out List<ResourceOwnerHandle> stale)
        {
            _hasAnyRegistrations = true; NotifyOwnerRegistryChanged();
            var reg = _prefabOwners.GetValue(asset, static _ => new PrefabDependencyOwners());
            stale = markExplicitOwner && !reg.HasExplicitOwner ? TakeStaleInferredOwners(reg.Owners) : null;
            if (markExplicitOwner) reg.HasExplicitOwner = true;
            PruneInvalidOwners(reg.Owners);
            return reg;
        }

        private static List<ResourceOwnerHandle> TakeStaleInferredOwners(List<ResourceOwnerHandle> owners)
        { if (owners.Count == 0) return null; var stale = new List<ResourceOwnerHandle>(owners); owners.Clear(); return stale; }

        private void PurgeStaleInferredBuckets(Object asset, List<ResourceOwnerHandle> staleOwners, ResourceOwnerHandle excludeOwner = null)
        {
            int prefabKey = _pool != null && staleOwners != null ? _pool.TryGetPrefabKey(asset) : 0;
            if (prefabKey <= 0) return;
            List<int> toRetire = null;
            for (int s = 0; s < staleOwners.Count; s++)
            {
                var stale = staleOwners[s];
                if (stale == null || ReferenceEquals(stale, excludeOwner)) continue;
                var owned = _pool.Buckets.GetOwnerBuckets(stale.OwnerId);
                for (int i = 0; i < owned.Count; i++)
                    if (_pool.Buckets.IsLive(owned[i]) && _pool.Buckets.GetKey(owned[i]).PrefabKey == prefabKey) (toRetire ??= new()).Add(owned[i]);
            }
            if (toRetire == null) return;
            var root = _pool.RootTransform;
            for (int i = 0; i < toRetire.Count; i++) _pool.RetireBucket(toRetire[i], root);
        }

        private static bool PromoteExistingHandle(List<ResourceOwnerHandle> owners, AsyncOperationHandle handle)
        {
            for (int i = 0; i < owners.Count; i++)
            {
                if (owners[i].IsRetired || !owners[i].Handle.Equals(handle)) continue;
                if (i > 0) { var existing = owners[i]; owners.RemoveAt(i); owners.Insert(0, existing); }
                return true;
            }
            return false;
        }

        private static void PruneInvalidOwners(List<ResourceOwnerHandle> owners) { for (int i = owners.Count - 1; i >= 0; i--) if (!owners[i].Handle.IsValid()) owners.RemoveAt(i); }
        private static bool HasLiveOwner(List<ResourceOwnerHandle> owners) { for (int i = 0; i < owners.Count; i++) if (owners[i].IsLive) return true; return false; }

        private static bool IsLiveRegisteredOwnerId(PrefabDependencyOwners reg, int ownerId)
        { if (reg == null) return false; for (int i = 0; i < reg.Owners.Count; i++) if (reg.Owners[i].OwnerId == ownerId && reg.Owners[i].IsLive) return true; return false; }

        private static ResourceOwnerHandle FindBestOwner(List<ResourceOwnerHandle> owners, out bool isLive)
        {
            ResourceOwnerHandle firstRetired = null;
            for (int i = 0; i < owners.Count; i++)
            {
                var owner = owners[i];
                if (!owner.Handle.IsValid()) { owners.RemoveAt(i); i--; continue; }
                if (!owner.IsRetired) { isLive = true; return owner; }
                firstRetired ??= owner;
            }
            isLive = false; return firstRetired;
        }

        private void AcquireHandle(AsyncOperationHandle handle) { if (AcquireHandleOverride != null) AcquireHandleOverride(handle); else UnityAddressables.ResourceManager.Acquire(handle); }
        private void ReleaseHandle(AsyncOperationHandle handle) { if (ReleaseHandleOverride != null) ReleaseHandleOverride(handle); else UnityAddressables.Release(handle); }

        private static int DestroyUnpooledClones(List<GameObject> clones, Transform ownerRoot)
        {
            int destroyed = 0;
            for (int i = 0; i < clones.Count; i++)
            {
                var go = clones[i];
                if (!go || go.activeSelf || (ownerRoot && !go.transform.IsChildOf(ownerRoot))) continue;
                if (Application.isPlaying) Object.Destroy(go); else Object.DestroyImmediate(go);
                destroyed++;
            }
            return destroyed;
        }
    }
}
