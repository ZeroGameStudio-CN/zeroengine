using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityAddressables = UnityEngine.AddressableAssets.Addressables;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace ZeroEngine.Pool.Addressables
{
    /// <summary>
    /// Attaches shared (clone-lifetime) and contextual (active-cycle) Addressables handles to a cloned
    /// <see cref="GameObject"/>. Releases only contextual on <see cref="OnDisable"/>, binds lifetime via
    /// <see cref="MonoBehaviour.destroyCancellationToken"/> wrapped in <see cref="ExecutionContext.SuppressFlow"/>
    /// (plus an unawoken fallback sweep for never-activated prewarmed clones), and drains releases on <c>Update</c>.
    /// </summary>
    public sealed class AddressableCloneLease : MonoBehaviour
    {
        public readonly struct PendingLeaseRelease
        {
            public readonly AsyncOperationHandle Handle;
            public readonly string Key, Owner, Reason;
            public readonly bool IsShared;
            public PendingLeaseRelease(AsyncOperationHandle handle, string key, string owner, bool isShared, string reason)
            { Handle = handle; Key = key; Owner = owner; IsShared = isShared; Reason = reason; }
        }

        private static readonly Dictionary<GameObject, ResourceOwnerHandle> _sharedLeaseOwners = new(UnityObjectReferenceComparer.Instance);
        private static readonly DeferredResourceReleaseQueue<PendingLeaseRelease> _releaseQueue = new(ReleaseSinglePending);
        private static readonly List<AddressableCloneLease> _unawokenLeases = new(32);
        private static readonly Func<bool> IsQuittingGate = static () => _applicationQuitting;
        private static readonly Action<Exception> LogFlushError = static ex => Debug.LogException(ex);
        private static readonly Action UpdateTickDelegate = TickUpdate;
        private static bool _applicationQuitting, _updateTickRegistered;

        public static Action<AsyncOperationHandle> ReleaseHandleOverrideForTests { get; set; }
        public static Action<string, string, AsyncOperationHandle, string, string> RecordHandleCallback { get; set; }
        public static Func<AsyncOperationHandle, string> DiagnosticKeyResolver { get; set; }
        public static bool HasAnySharedLeases => _sharedLeaseOwners.Count > 0;
        public static int PendingReleaseCount => _releaseQueue.PendingCount;
        public static long CurrentReleaseSessionGeneration => _releaseQueue.CurrentGeneration;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void OnSubsystemRegistration() { ResetSessionState(clearSharedLeaseLookup: true);
#if UNITY_EDITOR
            RegisterEditorHooks();
#endif
        }
#if UNITY_EDITOR
        [InitializeOnLoadMethod]
        private static void RegisterEditorHooks() { EditorApplication.playModeStateChanged -= OnPlayModeStateChanged; EditorApplication.playModeStateChanged += OnPlayModeStateChanged; }
        private static void OnPlayModeStateChanged(PlayModeStateChange state) { if (state == PlayModeStateChange.EnteredEditMode) ResetSessionState(clearSharedLeaseLookup: true); }
#endif

        public static void ResetSessionState(bool clearSharedLeaseLookup = false)
        {
            _applicationQuitting = false;
            _releaseQueue.ClearAndAdvanceGeneration();
            _unawokenLeases.Clear();
            if (_updateTickRegistered) { _updateTickRegistered = false; PoolAddressablesPlayerLoop.UnregisterUpdateTick(UpdateTickDelegate); }
            ReleaseHandleOverrideForTests = null;
            if (clearSharedLeaseLookup) _sharedLeaseOwners.Clear();
            Application.quitting -= HandleApplicationQuitting;
            Application.quitting += HandleApplicationQuitting;
        }

        public static void SetApplicationQuittingForTests(bool quitting) => _applicationQuitting = quitting;
        private static void HandleApplicationQuitting() => _applicationQuitting = true;

        public static bool TryGetSharedOwner(GameObject instance, out ResourceOwnerHandle owner)
        {
            owner = null;
            if (_sharedLeaseOwners.Count == 0 || ReferenceEquals(instance, null) || !_sharedLeaseOwners.TryGetValue(instance, out owner)) return false;
            if (!instance) { _sharedLeaseOwners.Remove(instance); owner = null; return false; }
            return owner != null;
        }

        public static ResourceOwnerHandle GetSharedOwner(GameObject instance) => TryGetSharedOwner(instance, out var owner) ? owner : null;

        public static AddressableCloneLease AttachShared(GameObject instance, AsyncOperationHandle handle,
            ResourceOwnerHandle ownerHandle = null, ResourceOwnerRegistry registry = null, ManagedObjectPool pool = null,
            bool trackForPoolRetirement = true, int explicitKeyId = 0, int category = 0)
        {
            if (!instance) return null;
            if (!instance.TryGetComponent<AddressableCloneLease>(out var lease)) lease = instance.AddComponent<AddressableCloneLease>();

            var previousOwner = lease._ownerHandle;
            var resolvedOwner = ownerHandle ?? registry?.RegisterAddressableOwner(instance, handle);
            lease.Init(handle, resolvedOwner, registry, trackForPoolRetirement);
            if (resolvedOwner != null) _sharedLeaseOwners[instance] = resolvedOwner; else _sharedLeaseOwners.Remove(instance);
            registry?.NotifyOwnerRegistryChanged();

            if (!ReferenceEquals(previousOwner, resolvedOwner))
            {
                if (previousOwner != null && registry != null) { registry.UntrackOwnedClone(previousOwner, instance); registry.UnregisterAddressableOwner(instance, previousOwner); }
                if (pool != null && resolvedOwner != null) MigrateSlotOwnership(pool, instance, resolvedOwner.OwnerId, explicitKeyId, category);
            }
            if (registry != null)
            {
                if (resolvedOwner != null)
                {
                    if (trackForPoolRetirement) registry.TrackOwnedClone(resolvedOwner, instance); else registry.UntrackOwnedClone(resolvedOwner, instance);
                    registry.RegisterAddressablePrefab(instance, resolvedOwner);
                }
                else registry.RegisterAddressablePrefab(instance, handle);
            }
            return lease;
        }

        public static void SetContextual(GameObject instance, AsyncOperationHandle handle)
        {
            if (!instance) return;
            if (!instance.TryGetComponent<AddressableCloneLease>(out var lease)) { if (!handle.IsValid()) return; lease = instance.AddComponent<AddressableCloneLease>(); }
            lease.SetContext(handle);
        }

        public static void EnqueuePendingLeaseReleaseForTests(AsyncOperationHandle handle, string key, string owner,
            bool isShared, string reason, int enqueueFrame, bool schedulePump = false)
        {
            var entry = new PendingLeaseRelease(handle, key, owner, isShared, reason);
            if (schedulePump) EnqueuePendingRelease(entry, enqueueFrame); else _releaseQueue.Enqueue(entry, enqueueFrame);
        }

        public static int DrainDuePendingReleasesForTests(int currentFrame, long sessionGeneration) => DrainDuePendingReleases(currentFrame, sessionGeneration);

        private static void MigrateSlotOwnership(ManagedObjectPool pool, GameObject instance, int newOwnerId, int explicitKeyId, int category)
        {
            if (!pool.TryGetSlotIndex(instance, out int slotIndex)) return;
            ref var slot = ref pool.Slots[slotIndex];
            if (slot.OwnerId == newOwnerId) return;
            int oldBucketId = slot.BucketId, resolvedExplicit = explicitKeyId, resolvedCategory = category;
            string bucketName = null;
            if (oldBucketId >= 0 && pool.Buckets.GetState(oldBucketId) != Core.PoolBucketState.Free)
            {
                if (resolvedExplicit == 0) resolvedExplicit = pool.Buckets.GetKey(oldBucketId).ExplicitKeyId;
                if (resolvedCategory == 0) resolvedCategory = pool.Buckets.GetCategory(oldBucketId);
                bucketName = pool.Buckets.GetName(oldBucketId);
            }
            float now = pool.TimeProvider != null ? pool.TimeProvider() : (Application.isPlaying ? Time.time : 0f);
            int targetBucket = pool.Buckets.GetOrCreate(slot.PrefabKey, resolvedExplicit, newOwnerId, resolvedCategory, bucketName ?? instance.name, now, out _);
            pool.Buckets.MigrateSlotBucket(pool.Slots, slotIndex, targetBucket, newOwnerId);
        }

        private AsyncOperationHandle _sharedHandle, _contextHandle;
        private ResourceOwnerHandle _ownerHandle;
        private ResourceOwnerRegistry _registry;
        private GameObject _cachedGameObject;
        private bool _trackedForPoolRetirement, _lifetimeBound, _awakeCalled, _lifetimeEnded;
        private string _diagnosticOwner;
        private Action _onLifetimeEndedDelegate;

        public ResourceOwnerHandle OwnerHandle => _ownerHandle;
        public AsyncOperationHandle SharedHandle => _sharedHandle;
        public AsyncOperationHandle ContextHandle => _contextHandle;
        public bool WasAwoken => _awakeCalled;

        public void Init(AsyncOperationHandle loadedHandle, ResourceOwnerHandle ownerHandle = null,
            ResourceOwnerRegistry registry = null, bool trackForPoolRetirement = true)
        {
            BindLifetime();
            ScheduleRelease(ref _sharedHandle, isShared: true, "replacement");
            _sharedHandle = loadedHandle; _ownerHandle = ownerHandle; _registry = registry;
            _trackedForPoolRetirement = trackForPoolRetirement && ownerHandle != null;
            RecordDiagnostic("lease.shared.attached", _sharedHandle, null);
        }

        public void SetContext(AsyncOperationHandle loadedHandle)
        {
            BindLifetime();
            ScheduleRelease(ref _contextHandle, isShared: false, "replacement");
            _contextHandle = loadedHandle;
            RecordDiagnostic("lease.context.attached", _contextHandle, null);
        }

        private void Awake() => _awakeCalled = true;
        private void OnDisable() => ScheduleRelease(ref _contextHandle, isShared: false, "disable");
        private void OnDestroy() => OnLifetimeEnded();

        private void BindLifetime()
        {
            if (_lifetimeBound) return;
            _lifetimeBound = true; _cachedGameObject = gameObject; _onLifetimeEndedDelegate ??= OnLifetimeEnded;
            var token = destroyCancellationToken;
            if (!ExecutionContext.IsFlowSuppressed())
                using (ExecutionContext.SuppressFlow()) token.Register(_onLifetimeEndedDelegate, useSynchronizationContext: false);
            else token.Register(_onLifetimeEndedDelegate, useSynchronizationContext: false);
            if (!_awakeCalled && Application.isPlaying) { _unawokenLeases.Add(this); EnsureUpdateTickRegistered(); }
        }

        private void OnLifetimeEnded()
        {
            if (_lifetimeEnded) return;
            _lifetimeEnded = true;
            var endedOwner = _ownerHandle; var endedRegistry = _registry; var trackedInstance = _cachedGameObject;
            bool wasTracked = _trackedForPoolRetirement;
            _ownerHandle = null; _registry = null; _trackedForPoolRetirement = false;

            if (!ReferenceEquals(trackedInstance, null) && _sharedLeaseOwners.TryGetValue(trackedInstance, out var current)
                && ReferenceEquals(current, endedOwner)) _sharedLeaseOwners.Remove(trackedInstance);
            try { if (wasTracked && endedOwner != null && endedRegistry != null && !ReferenceEquals(trackedInstance, null)) endedRegistry.UntrackOwnedClone(endedOwner, trackedInstance); }
            finally { ScheduleRelease(ref _contextHandle, isShared: false, "lifetime-ended"); ScheduleRelease(ref _sharedHandle, isShared: true, "lifetime-ended"); }
        }

        private void ScheduleRelease(ref AsyncOperationHandle ownedHandle, bool isShared, string reason)
        {
            var released = ownedHandle; ownedHandle = default;
            if (!released.IsValid()) return;
            string key = DiagnosticKeyResolver != null ? DiagnosticKeyResolver(released) : null;
            string owner = !string.IsNullOrEmpty(key) ? GetDiagnosticOwner() : null;
            if (!string.IsNullOrEmpty(key)) InvokeRecordCallback(isShared ? "lease.shared.release-scheduled" : "lease.context.release-scheduled", key, released, owner, reason);
            if (!_applicationQuitting) EnqueuePendingRelease(new PendingLeaseRelease(released, key, owner, isShared, reason), Time.frameCount);
        }

        private string GetDiagnosticOwner() =>
            _diagnosticOwner ??= (!ReferenceEquals(_cachedGameObject, null) && _cachedGameObject ? PoolObjectIdentity.GetId(_cachedGameObject).ToString() : null);

        private void RecordDiagnostic(string stage, AsyncOperationHandle handle, string reason)
        {
            string key = DiagnosticKeyResolver != null && handle.IsValid() ? DiagnosticKeyResolver(handle) : null;
            if (!string.IsNullOrEmpty(key)) InvokeRecordCallback(stage, key, handle, GetDiagnosticOwner(), reason);
        }

        private static void InvokeRecordCallback(string stage, string key, AsyncOperationHandle handle, string owner, string reason)
        { if (RecordHandleCallback != null) { try { RecordHandleCallback(stage, key, handle, owner, reason); } catch (Exception ex) { Debug.LogException(ex); } } }

        private static void EnsureUpdateTickRegistered()
        { if (!_updateTickRegistered && Application.isPlaying) { _updateTickRegistered = true; PoolAddressablesPlayerLoop.RegisterUpdateTick(UpdateTickDelegate); } }

        private static void EnqueuePendingRelease(PendingLeaseRelease entry, int enqueueFrame) { _releaseQueue.Enqueue(entry, enqueueFrame); EnsureUpdateTickRegistered(); }

        private static int DrainDuePendingReleases(int currentFrame, long sessionGeneration)
        {
            if (sessionGeneration != _releaseQueue.CurrentGeneration) return 0;
            if (_applicationQuitting) { _releaseQueue.ClearAndAdvanceGeneration(); return 0; }
            return _releaseQueue.FlushReady(currentFrame, sessionGeneration, IsQuittingGate, null, LogFlushError);
        }

        private static void ReleaseSinglePending(PendingLeaseRelease item)
        {
            if (!item.Handle.IsValid()) return;
            bool hasKey = !string.IsNullOrEmpty(item.Key);
            if (hasKey) InvokeRecordCallback(item.IsShared ? "lease.shared.release.before" : "lease.context.release.before", item.Key, item.Handle, item.Owner, item.Reason);
            if (ReleaseHandleOverrideForTests != null) ReleaseHandleOverrideForTests(item.Handle); else UnityAddressables.Release(item.Handle);
            if (hasKey) InvokeRecordCallback(item.IsShared ? "lease.shared.release.after" : "lease.context.release.after", item.Key, item.Handle, item.Owner, item.Reason);
        }

        private static void TickUpdate()
        {
            for (int i = _unawokenLeases.Count - 1; i >= 0; i--)
            {
                if (i >= _unawokenLeases.Count) { i = _unawokenLeases.Count; continue; }
                var lease = _unawokenLeases[i];
                if (lease._lifetimeEnded || lease._awakeCalled) { RemoveAtSwapBack(i); continue; }
                if (lease == null) { RemoveAtSwapBack(i); lease.OnLifetimeEnded(); }
            }
            if (_releaseQueue.PendingCount > 0)
            {
                if (_applicationQuitting) _releaseQueue.ClearAndAdvanceGeneration();
                else DrainDuePendingReleases(Time.frameCount, _releaseQueue.CurrentGeneration);
            }
            if (_unawokenLeases.Count == 0 && _releaseQueue.PendingCount == 0)
            { _updateTickRegistered = false; PoolAddressablesPlayerLoop.UnregisterUpdateTick(UpdateTickDelegate); }
        }

        private static void RemoveAtSwapBack(int index)
        { int last = _unawokenLeases.Count - 1; if (index < last) _unawokenLeases[index] = _unawokenLeases[last]; _unawokenLeases.RemoveAt(last); }
    }
}
