using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace ZeroEngine.HubDecoration.Unity
{
    /// <summary>
    /// Internal marker attached to every <see cref="HubDecorationSession"/> PoseRoot so parent
    /// variant/highlight traversals never bleed across mounted child boundaries.
    /// </summary>
    internal sealed class HubDecorationPoseRootMarker : MonoBehaviour
    {
    }

    public readonly struct HubPresentationPreMountContext
    {
        public readonly IHubRoomBinding RoomBinding;
        public readonly ResolvedHubComposition Composition;
        public readonly HubDecorationCatalogAsset Catalog;
        public readonly HubAuthorityMode AuthorityMode;
        public readonly int SessionToken;

        public HubPresentationPreMountContext(
            IHubRoomBinding roomBinding,
            ResolvedHubComposition composition,
            HubDecorationCatalogAsset catalog,
            HubAuthorityMode authorityMode,
            int sessionToken)
        {
            RoomBinding = roomBinding;
            Composition = composition;
            Catalog = catalog;
            AuthorityMode = authorityMode;
            SessionToken = sessionToken;
        }
    }

    public readonly struct HubPresentationApplyContext
    {
        public readonly IHubRoomBinding RoomBinding;
        public readonly ResolvedHubComposition Composition;
        public readonly HubDecorationCatalogAsset Catalog;
        public readonly HubAuthorityMode AuthorityMode;
        public readonly int SessionToken;
        public readonly IReadOnlyDictionary<string, GameObject> MountedInstances;

        public HubPresentationApplyContext(
            IHubRoomBinding roomBinding,
            ResolvedHubComposition composition,
            HubDecorationCatalogAsset catalog,
            HubAuthorityMode authorityMode,
            int sessionToken,
            IReadOnlyDictionary<string, GameObject> mountedInstances)
        {
            RoomBinding = roomBinding;
            Composition = composition;
            Catalog = catalog;
            AuthorityMode = authorityMode;
            SessionToken = sessionToken;
            MountedInstances = mountedInstances;
        }
    }

    /// <summary>
    /// Pluggable atmosphere/surface/audio/NPC presentation contributor synchronized with
    /// <see cref="HubDecorationSession"/>'s monotonic session token and reverse-order disposal.
    /// </summary>
    public interface IHubPresentationContributor : IDisposable
    {
        void Apply(in HubPresentationApplyContext context);
    }

    /// <summary>
    /// Optional extended contributor lifecycle ensuring legacy suppression is claimed BEFORE new unified
    /// spatial objects mount and released AFTER unified spatial objects unmount (zero same-frame overlap).
    /// </summary>
    public interface IHubPresentationLifecycleContributor : IHubPresentationContributor
    {
        void BeforeMount(in HubPresentationPreMountContext context);
        void AfterUnmountAll();
    }

    /// <summary>
    /// Owns the live mounted decoration instances and attached <see cref="IHubPresentationContributor"/>s
    /// for one hub room. Uses incremental Diff updates (unchanged decorations are never recreated)
    /// and reverse-order zero-residue disposal fenced by a monotonic <see cref="SessionToken"/>.
    /// </summary>
    public sealed class HubDecorationSession : IDisposable
    {
        private sealed class MountedRecord
        {
            public ResolvedDecorationEntry Entry;
            public GameObject PoseRoot;
            public IHubDecorationHandle Handle;
            public CancellationTokenSource LoadCts;
            public int MountGeneration;
            public Transform AnchorParent;
            public Vector3 BaseLocalOffset;
            public Vector3 SurfaceLocalOffset;
            public bool NormalizeInstanceRootTransform;
            public HubZoneOrientation Orientation;
        }

        private static int _nextSessionToken = 1;

        private readonly int _sessionToken;
        private readonly IHubRoomBinding _roomBinding;
        private readonly HubDecorationCatalogAsset _catalog;
        private readonly IHubDecorationAssetLoader _assetLoader;
        private readonly IHubFestivalEntryAssetResolver _festivalAssetResolver;
        private readonly bool _markDontSavePreview;
        private readonly List<IHubPresentationContributor> _contributors = new List<IHubPresentationContributor>();
        private readonly Dictionary<string, MountedRecord> _mountedByKey = new Dictionary<string, MountedRecord>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _mountOrder = new List<string>();
        private readonly Dictionary<string, GameObject> _liveInstancesView = new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<ResolvedDecorationEntry>> _pendingChildrenByParentKey = new Dictionary<string, List<ResolvedDecorationEntry>>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _failedRetryKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _skippedUnknownIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private ResolvedHubComposition _currentComposition;
        private ulong _currentVisualHash;
        private HubAuthorityMode _currentAuthorityMode;
        private string _currentPresentationSourceKey = string.Empty;
        private bool _disposed;

        public event Action<ResolvedDecorationEntry, string> OnEntryMountFailed;
        public event Action<GameObject> OnBeforeInstanceVisualUpdate;
        public event Action<GameObject> OnAfterInstanceVisualUpdate;

        public int SessionToken => _sessionToken;
        public IHubRoomBinding RoomBinding => _roomBinding;
        public ResolvedHubComposition CurrentComposition => _currentComposition;
        public HubAuthorityMode AuthorityMode => _currentAuthorityMode;
        public bool IsActive => !_disposed;
        public IReadOnlyDictionary<string, GameObject> MountedInstances => _liveInstancesView;
        public IReadOnlyCollection<string> SkippedUnknownDecorationIds => _skippedUnknownIds;
        public IReadOnlyCollection<string> FailedEntryKeys => _failedRetryKeys;
        public int MountCallCount { get; private set; }
        public int InPlaceUpdateCount { get; private set; }
        public int UnmountCallCount { get; private set; }

        public static void ResetTokenCounter() => _nextSessionToken = 1;

        public HubDecorationSession(
            IHubRoomBinding roomBinding,
            HubDecorationCatalogAsset catalog,
            IHubDecorationAssetLoader assetLoader = null,
            IEnumerable<IHubPresentationContributor> contributors = null,
            bool markDontSavePreview = false,
            IHubFestivalEntryAssetResolver festivalAssetResolver = null)
        {
            _sessionToken = _nextSessionToken++;
            _roomBinding = roomBinding ?? throw new ArgumentNullException(nameof(roomBinding));
            _catalog = catalog;
            _assetLoader = assetLoader ?? DefaultPrefabHubDecorationAssetLoader.Instance;
            _festivalAssetResolver = festivalAssetResolver ?? HubDecorationRuntime.FestivalAssetResolver;
            _markDontSavePreview = markDontSavePreview;
            if (contributors != null)
            {
                foreach (var c in contributors)
                {
                    if (c != null)
                        _contributors.Add(c);
                }
            }
        }

        public void AddContributor(IHubPresentationContributor contributor)
        {
            if (!_disposed && contributor != null && !_contributors.Contains(contributor))
                _contributors.Add(contributor);
        }

        public void ApplyComposition(
            ResolvedHubComposition composition,
            HubAuthorityMode authorityMode = HubAuthorityMode.LocalOwned,
            string presentationSourceKey = "")
        {
            if (_disposed || composition == null || _roomBinding.RootTransform == null)
                return;

            string normalizedSource = presentationSourceKey ?? string.Empty;
            bool sameVisual = _currentComposition != null &&
                              _currentVisualHash == composition.ContentHash &&
                              _currentAuthorityMode == authorityMode &&
                              string.Equals(_currentPresentationSourceKey, normalizedSource, StringComparison.Ordinal);

            if (sameVisual && _failedRetryKeys.Count == 0 && _pendingChildrenByParentKey.Count == 0)
            {
                // Always refresh non-visual metadata (e.g. SuspendedPersonalEntries) without triggering remounts.
                if (_currentComposition.MetadataHash != composition.MetadataHash)
                    _currentComposition = composition;
                return;
            }

            IReadOnlyList<string> previousSuppressed = _currentComposition != null
                ? _currentComposition.SuppressedLegacyLayerIds
                : Array.Empty<string>();

            _currentComposition = composition;
            _currentVisualHash = composition.ContentHash;
            _currentAuthorityMode = authorityMode;
            _currentPresentationSourceKey = normalizedSource;

            // Index desired entries
            var desiredByKey = new Dictionary<string, ResolvedDecorationEntry>(composition.Entries.Count, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < composition.Entries.Count; i++)
            {
                var entry = composition.Entries[i];
                if (!string.IsNullOrEmpty(entry.InstanceKey))
                    desiredByKey[entry.InstanceKey] = entry;
            }

            // Clear stale pending/failed state before reconciling against the new desired set.
            _pendingChildrenByParentKey.Clear();
            _failedRetryKeys.Clear();

            // Notify lifecycle contributors BEFORE unmounting/mounting with the UNION of previous and next
            // suppressed legacy IDs so no old legacy layer re-enables before old unified props unmount!
            ResolvedHubComposition preMountComposition = BuildTransitionPreMountComposition(previousSuppressed, composition);
            NotifyContributorsBeforeMount(preMountComposition);

            // 1. Identify removed or structurally changed entries AND cascade to all mounted descendants
            //    so no child record survives under a rebuilt or destroyed parent PoseRoot.
            var keysToRemove = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < _mountOrder.Count; i++)
            {
                string key = _mountOrder[i];
                if (!_mountedByKey.TryGetValue(key, out MountedRecord rec))
                    continue;
                if (!desiredByKey.TryGetValue(key, out ResolvedDecorationEntry next) ||
                    !IsStructurallySame(rec.Entry, next))
                {
                    CollectMountedDescendants(key, keysToRemove);
                }
            }

            // Unmount in reverse mount order (children before parents)
            for (int i = _mountOrder.Count - 1; i >= 0; i--)
            {
                string key = _mountOrder[i];
                if (!_mountedByKey.TryGetValue(key, out MountedRecord rec))
                {
                    _mountOrder.RemoveAt(i);
                    continue;
                }

                if (keysToRemove.Contains(key))
                {
                    ReleaseRecord(key, rec);
                    _mountedByKey.Remove(key);
                    _liveInstancesView.Remove(key);
                    _mountOrder.RemoveAt(i);
                }
            }

            // 2. Update existing in-place or mount newly added entries (topological order: parents before children)
            for (int i = 0; i < composition.Entries.Count; i++)
            {
                ResolvedDecorationEntry entry = composition.Entries[i];
                if (string.IsNullOrEmpty(entry.InstanceKey))
                    continue;

                if (_mountedByKey.TryGetValue(entry.InstanceKey, out MountedRecord existing))
                {
                    if (existing.Entry.VisualFingerprint != entry.VisualFingerprint)
                    {
                        existing.Entry = entry;
                        if (existing.PoseRoot != null)
                        {
                            GameObject liveGo = existing.Handle?.Instance;
                            if (liveGo != null) OnBeforeInstanceVisualUpdate?.Invoke(liveGo);
                            ApplyEntryPoseAndVariant(existing.PoseRoot, liveGo, entry, existing.BaseLocalOffset, existing.Orientation);
                            if (liveGo != null) OnAfterInstanceVisualUpdate?.Invoke(liveGo);
                            InPlaceUpdateCount++;
                        }
                    }
                    continue;
                }

                TryMountSingleEntry(entry, desiredByKey);
            }

            NotifyContributors();
        }

        /// <summary>
        /// Retries any previously failed or waiting entries against the current composition (e.g. once an
        /// async Addressables catalog finishes loading) without needing to fabricate a fake composition hash.
        /// </summary>
        public void ReconcilePendingOrFailedMounts()
        {
            if (_disposed || _currentComposition == null)
                return;
            if (_failedRetryKeys.Count == 0 && _pendingChildrenByParentKey.Count == 0)
                return;
            ApplyComposition(_currentComposition, _currentAuthorityMode, _currentPresentationSourceKey);
        }

        private void TryMountSingleEntry(
            ResolvedDecorationEntry entry,
            Dictionary<string, ResolvedDecorationEntry> desiredByKey)
        {
            if (_disposed || entry == null || string.IsNullOrEmpty(entry.InstanceKey))
                return;
            if (_mountedByKey.ContainsKey(entry.InstanceKey))
                return;

            if (!TryResolveEntryAsset(entry, out string assetKey, out GameObject directPrefab, out Vector3 surfaceOffset, out bool normalizeRootTransform, out string resolveErr))
            {
                _failedRetryKeys.Add(entry.InstanceKey);
                if (_skippedUnknownIds.Add(entry.DecorationId))
                    Debug.LogWarning($"[HubDecorationSession] {resolveErr} (room={_currentComposition?.RoomBindingId}, key={entry.InstanceKey}).");
                OnEntryMountFailed?.Invoke(entry, resolveErr);
                return;
            }

            if (!TryResolveMountParent(entry, out Transform parentTf, out Vector3 baseOffset))
            {
                // If this is a stacked child whose parent is still loading asynchronously, queue it for auto-mount on parent completion!
                if (entry.Kind == HubPlacementKind.AttachedSurface &&
                    !string.IsNullOrEmpty(entry.ParentInstanceKey) &&
                    desiredByKey != null &&
                    desiredByKey.ContainsKey(entry.ParentInstanceKey))
                {
                    if (!_pendingChildrenByParentKey.TryGetValue(entry.ParentInstanceKey, out var waiting))
                    {
                        waiting = new List<ResolvedDecorationEntry>();
                        _pendingChildrenByParentKey[entry.ParentInstanceKey] = waiting;
                    }
                    bool alreadyQueued = false;
                    for (int i = 0; i < waiting.Count; i++)
                    {
                        if (string.Equals(waiting[i].InstanceKey, entry.InstanceKey, StringComparison.OrdinalIgnoreCase))
                        {
                            alreadyQueued = true;
                            break;
                        }
                    }
                    if (!alreadyQueued)
                        waiting.Add(entry);
                }
                else
                {
                    _failedRetryKeys.Add(entry.InstanceKey);
                }
                return;
            }

            // Dedicated pose pivot preserves prefab authoring scale/hierarchy when FlipX or uniform scale is applied.
            HubZoneOrientation orientation = ResolveEntryOrientation(entry);
            var poseRoot = new GameObject($"[HubDecor:{entry.SourceLayer}] {entry.DecorationId}");
            poseRoot.AddComponent<HubDecorationPoseRootMarker>();
            poseRoot.transform.SetParent(parentTf, false);
            HubUnityMathExtensions.ApplyLocalPose(poseRoot.transform, entry.LocalPose, baseOffset, orientation);
            if (_markDontSavePreview)
                poseRoot.hideFlags = HideFlags.DontSaveInEditor | HideFlags.DontSaveInBuild | HideFlags.NotEditable;

            var record = new MountedRecord
            {
                Entry = entry,
                PoseRoot = poseRoot,
                MountGeneration = 1,
                AnchorParent = parentTf,
                BaseLocalOffset = baseOffset,
                SurfaceLocalOffset = surfaceOffset,
                NormalizeInstanceRootTransform = normalizeRootTransform,
                Orientation = orientation,
                LoadCts = new CancellationTokenSource()
            };
            _mountedByKey[entry.InstanceKey] = record;
            _mountOrder.Add(entry.InstanceKey);
            MountCallCount++;

            Task<IHubDecorationHandle> mountTask;
            try
            {
                mountTask = _assetLoader.MountAsync(
                    assetKey,
                    directPrefab,
                    poseRoot.transform,
                    record.LoadCts.Token);
            }
            catch (Exception ex)
            {
                CleanupFailedRecord(entry.InstanceKey, record, $"MountAsync threw synchronously: {ex.Message}", null);
                return;
            }

            if (mountTask == null)
            {
                CleanupFailedRecord(entry.InstanceKey, record, $"MountAsync returned null task for '{entry.DecorationId}'.", null);
                return;
            }

            if (mountTask.IsCompleted)
            {
                IHubDecorationHandle syncHandle = mountTask.Status == TaskStatus.RanToCompletion ? mountTask.Result : null;
                string syncErr = mountTask.IsFaulted
                    ? mountTask.Exception?.GetBaseException()?.Message
                    : $"Mount returned null handle for '{entry.DecorationId}'.";
                if (syncHandle == null || syncHandle.Instance == null)
                {
                    CleanupFailedRecord(entry.InstanceKey, record, syncErr, syncHandle);
                    return;
                }
                FinalizeMountedHandle(entry.InstanceKey, record, record.MountGeneration, syncHandle, notifyContributors: false);
            }
            else
            {
                _ = AwaitMountAsync(entry.InstanceKey, record, record.MountGeneration, mountTask);
            }
        }

        private async Task AwaitMountAsync(string key, MountedRecord record, int generation, Task<IHubDecorationHandle> mountTask)
        {
            IHubDecorationHandle handle = null;
            try
            {
                handle = await mountTask;
            }
            catch (OperationCanceledException)
            {
                // If the asset loader externally canceled the task while this record is still active
                // (not canceled by Dispose/removal/replacement), clean up and mark it retryable.
                if (!_disposed && generation == record.MountGeneration &&
                    _mountedByKey.TryGetValue(key, out var activeCanceled) && ReferenceEquals(activeCanceled, record) &&
                    (record.LoadCts == null || !record.LoadCts.IsCancellationRequested))
                {
                    CleanupFailedRecord(key, record, $"Async mount canceled externally for '{record.Entry.DecorationId}'.", null);
                }
                return;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[HubDecorationSession] Async mount failed for '{record.Entry.DecorationId}': {ex.Message}");
                if (!_disposed && generation == record.MountGeneration &&
                    _mountedByKey.TryGetValue(key, out var activeErr) && ReferenceEquals(activeErr, record))
                {
                    CleanupFailedRecord(key, record, ex.Message, null);
                }
                return;
            }

            if (handle == null || handle.Instance == null)
            {
                if (!_disposed && generation == record.MountGeneration &&
                    _mountedByKey.TryGetValue(key, out var activeNull) && ReferenceEquals(activeNull, record))
                {
                    CleanupFailedRecord(key, record, $"MountAsync returned null or destroyed instance for '{record.Entry.DecorationId}'.", handle);
                }
                else
                {
                    handle?.Release();
                }
                return;
            }

            FinalizeMountedHandle(key, record, generation, handle, notifyContributors: true);
        }

        private void CleanupFailedRecord(string key, MountedRecord record, string error, IHubDecorationHandle unownedHandle)
        {
            unownedHandle?.Release();
            if (!_disposed && _mountedByKey.TryGetValue(key, out var active) && ReferenceEquals(active, record))
            {
                ReleaseRecord(key, record);
                _mountedByKey.Remove(key);
                _liveInstancesView.Remove(key);
                _mountOrder.Remove(key);
                _failedRetryKeys.Add(key);
            }
            OnEntryMountFailed?.Invoke(record.Entry, error ?? "Mount failed.");
        }

        private void FinalizeMountedHandle(string key, MountedRecord record, int generation, IHubDecorationHandle handle, bool notifyContributors)
        {
            if (handle == null || handle.Instance == null)
            {
                CleanupFailedRecord(key, record, $"Mount returned invalid handle for '{record.Entry.DecorationId}'.", handle);
                return;
            }

            // Fence late completions after Dispose, removal, or replacement
            if (_disposed ||
                generation != record.MountGeneration ||
                !_mountedByKey.TryGetValue(key, out MountedRecord active) ||
                !ReferenceEquals(active, record) ||
                record.AnchorParent == null ||
                record.PoseRoot == null)
            {
                handle.Release();
                return;
            }

            record.Handle = handle;
            _failedRetryKeys.Remove(key);
            // Preserve the prefab's own authored local transform under PoseRoot unless the asset resolver
            // explicitly requested root normalization (for legacy scene-dressing layers that overwrite prefab TRS).
            if (handle.Instance.transform.parent != record.PoseRoot.transform)
                handle.Instance.transform.SetParent(record.PoseRoot.transform, false);
            if (record.NormalizeInstanceRootTransform)
            {
                handle.Instance.transform.localPosition = Vector3.zero;
                handle.Instance.transform.localRotation = Quaternion.identity;
                handle.Instance.transform.localScale = Vector3.one;
            }
            ApplyEntryPoseAndVariant(record.PoseRoot, handle.Instance, record.Entry, record.BaseLocalOffset, record.Orientation);
            if (_markDontSavePreview)
                SetHideFlagsRecursive(record.PoseRoot, HideFlags.DontSaveInEditor | HideFlags.DontSaveInBuild | HideFlags.NotEditable);
            _liveInstancesView[key] = handle.Instance;

            // Mount any stacked AttachedSurface children that were waiting on this parent to finish loading!
            if (_pendingChildrenByParentKey.TryGetValue(key, out var waitingChildren))
            {
                _pendingChildrenByParentKey.Remove(key);
                Dictionary<string, ResolvedDecorationEntry> desiredIndex = BuildCurrentDesiredIndex();
                for (int i = 0; i < waitingChildren.Count; i++)
                {
                    var child = waitingChildren[i];
                    if (desiredIndex != null && desiredIndex.TryGetValue(child.InstanceKey, out var currentChild) &&
                        string.Equals(currentChild.ParentInstanceKey, key, StringComparison.OrdinalIgnoreCase))
                    {
                        TryMountSingleEntry(currentChild, desiredIndex);
                    }
                }
            }

            if (notifyContributors && !_disposed)
                NotifyContributors();
        }

        private Dictionary<string, ResolvedDecorationEntry> BuildCurrentDesiredIndex()
        {
            if (_currentComposition == null || _currentComposition.Entries == null)
                return null;
            var map = new Dictionary<string, ResolvedDecorationEntry>(_currentComposition.Entries.Count, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < _currentComposition.Entries.Count; i++)
            {
                var e = _currentComposition.Entries[i];
                if (!string.IsNullOrEmpty(e.InstanceKey))
                    map[e.InstanceKey] = e;
            }
            return map;
        }

        private void CollectMountedDescendants(string rootKey, HashSet<string> result)
        {
            if (string.IsNullOrEmpty(rootKey) || !result.Add(rootKey))
                return;

            bool added;
            do
            {
                added = false;
                foreach (var kv in _mountedByKey)
                {
                    string parentKey = kv.Value?.Entry?.ParentInstanceKey;
                    if (!string.IsNullOrEmpty(parentKey) && result.Contains(parentKey) && result.Add(kv.Key))
                        added = true;
                }
            } while (added);
        }

        private bool TryResolveEntryAsset(
            ResolvedDecorationEntry entry,
            out string assetKey,
            out GameObject directPrefab,
            out Vector3 surfaceLocalOffset,
            out bool normalizeInstanceRootTransform,
            out string error)
        {
            assetKey = null;
            directPrefab = null;
            surfaceLocalOffset = Vector3.zero;
            normalizeInstanceRootTransform = false;
            error = null;

            if (entry.AssetRefKind == HubAssetRefKind.FestivalPrefab)
            {
                IHubFestivalEntryAssetResolver resolver = _festivalAssetResolver ?? HubDecorationRuntime.FestivalAssetResolver;
                if (resolver != null &&
                    resolver.TryResolveFestivalAsset(entry.DecorationId, out HubFestivalResolvedAsset resolved) &&
                    resolved.IsValid)
                {
                    assetKey = resolved.AssetKey;
                    directPrefab = resolved.DirectPrefab;
                    surfaceLocalOffset = resolved.SurfaceLocalOffset;
                    normalizeInstanceRootTransform = resolved.NormalizeInstanceRootTransform;
                    return true;
                }

                error = $"Unresolved FestivalPrefab asset '{entry.DecorationId}'";
                return false;
            }

            if (_catalog != null && _catalog.TryGetDefinition(entry.DecorationId, out HubDecorationDefinitionAsset def) && def != null)
            {
                assetKey = def.AssetKey;
                directPrefab = def.DirectPrefab;
                surfaceLocalOffset = def.SurfaceLocalOffset;
                return true;
            }

            error = $"Unknown catalog decorationId '{entry.DecorationId}'";
            return false;
        }

        private bool TryResolveMountParent(ResolvedDecorationEntry entry, out Transform parentTf, out Vector3 baseOffset)
        {
            if (entry.Kind == HubPlacementKind.AttachedSurface && !string.IsNullOrEmpty(entry.ParentInstanceKey))
            {
                if (_mountedByKey.TryGetValue(entry.ParentInstanceKey, out MountedRecord parentRec) &&
                    parentRec.Handle != null && parentRec.Handle.Instance != null)
                {
                    GameObject parentGo = parentRec.Handle.Instance;
                    var surfaceAnchor = parentGo.GetComponentInChildren<IHubDecorationSurfaceAnchor>(true);
                    if (surfaceAnchor != null && surfaceAnchor.SurfaceAnchorTransform != null)
                    {
                        parentTf = surfaceAnchor.SurfaceAnchorTransform;
                        baseOffset = Vector3.zero;
                        return true;
                    }

                    parentTf = parentRec.PoseRoot != null ? parentRec.PoseRoot.transform : parentGo.transform;
                    baseOffset = parentRec.SurfaceLocalOffset;
                    return true;
                }

                parentTf = null;
                baseOffset = Vector3.zero;
                return false;
            }

            return _roomBinding.TryResolveTargetAnchor(entry.Kind, entry.TargetId, out parentTf, out baseOffset);
        }

        private HubRoomDescriptor _cachedDescriptor;

        private HubZoneOrientation ResolveEntryOrientation(ResolvedDecorationEntry entry)
        {
            if (entry.Kind != HubPlacementKind.Zone || _roomBinding == null)
                return HubZoneOrientation.FloorXZ;

            _cachedDescriptor ??= _roomBinding.BuildRoomDescriptor();
            if (_cachedDescriptor != null &&
                _cachedDescriptor.TryGetZone(entry.TargetId, out HubZoneDescriptor zone) &&
                zone != null)
            {
                return zone.Orientation;
            }
            return HubZoneOrientation.FloorXZ;
        }

        private static void ApplyEntryPoseAndVariant(
            GameObject poseRoot,
            GameObject instance,
            ResolvedDecorationEntry entry,
            Vector3 baseOffset,
            HubZoneOrientation orientation)
        {
            if (poseRoot != null)
                HubUnityMathExtensions.ApplyLocalPose(poseRoot.transform, entry.LocalPose, baseOffset, orientation);
            if (instance != null && !string.IsNullOrEmpty(entry.VariantId))
                ApplyVariantToOwnedSubtree(instance.transform, instance.transform, entry.VariantId);
        }

        private static void ApplyVariantToOwnedSubtree(Transform root, Transform current, string variantId)
        {
            if (current == null)
                return;
            if (current != root && current.GetComponent<HubDecorationPoseRootMarker>() != null)
                return;

            var localReceivers = current.GetComponents<IHubDecorationVariantReceiver>();
            for (int i = 0; i < localReceivers.Length; i++)
                localReceivers[i]?.ApplyHubDecorationVariant(variantId);

            for (int i = 0; i < current.childCount; i++)
                ApplyVariantToOwnedSubtree(root, current.GetChild(i), variantId);
        }

        private static ResolvedHubComposition BuildTransitionPreMountComposition(
            IReadOnlyList<string> previousSuppressed,
            ResolvedHubComposition nextComposition)
        {
            if (previousSuppressed == null || previousSuppressed.Count == 0 || nextComposition == null)
                return nextComposition;

            var union = new List<string>(nextComposition.SuppressedLegacyLayerIds.Count + previousSuppressed.Count);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < nextComposition.SuppressedLegacyLayerIds.Count; i++)
            {
                string id = nextComposition.SuppressedLegacyLayerIds[i];
                if (!string.IsNullOrEmpty(id) && seen.Add(id))
                    union.Add(id);
            }

            bool addedPrevious = false;
            for (int i = 0; i < previousSuppressed.Count; i++)
            {
                string id = previousSuppressed[i];
                if (!string.IsNullOrEmpty(id) && seen.Add(id))
                {
                    union.Add(id);
                    addedPrevious = true;
                }
            }

            if (!addedPrevious)
                return nextComposition;

            union.Sort(StringComparer.OrdinalIgnoreCase);
            return nextComposition.WithSuppressedLegacyLayerIds(union);
        }

        private void NotifyContributorsBeforeMount(ResolvedHubComposition preMountComposition)
        {
            if (_disposed || _contributors.Count == 0 || preMountComposition == null)
                return;

            var ctx = new HubPresentationPreMountContext(
                _roomBinding,
                preMountComposition,
                _catalog,
                _currentAuthorityMode,
                _sessionToken);

            for (int i = 0; i < _contributors.Count; i++)
            {
                if (_contributors[i] is IHubPresentationLifecycleContributor lc)
                    lc.BeforeMount(ctx);
            }
        }

        private void NotifyContributors()
        {
            if (_disposed || _contributors.Count == 0 || _currentComposition == null)
                return;

            var ctx = new HubPresentationApplyContext(
                _roomBinding,
                _currentComposition,
                _catalog,
                _currentAuthorityMode,
                _sessionToken,
                _liveInstancesView);

            for (int i = 0; i < _contributors.Count; i++)
                _contributors[i]?.Apply(ctx);
        }

        private void ReleaseRecord(string key, MountedRecord record)
        {
            record.MountGeneration++;
            var cts = record.LoadCts;
            record.LoadCts = null;
            var handle = record.Handle;
            record.Handle = null;
            var root = record.PoseRoot;
            record.PoseRoot = null;

            if (cts != null)
            {
                try { cts.Cancel(); }
                catch (Exception ex) { Debug.LogWarning($"[HubDecorationSession] Ignoring exception from cancellation callback on '{key}': {ex.Message}"); }
                try { cts.Dispose(); }
                catch (Exception ex) { Debug.LogWarning($"[HubDecorationSession] Ignoring exception disposing CTS on '{key}': {ex.Message}"); }
            }

            if (handle != null)
            {
                UnmountCallCount++;
                try { handle.Release(); }
                catch (Exception ex) { Debug.LogWarning($"[HubDecorationSession] Ignoring exception releasing handle on '{key}': {ex.Message}"); }
            }

            if (root != null)
            {
                try
                {
                    root.SetActive(false);
                    if (Application.isPlaying) UnityEngine.Object.Destroy(root);
                    else UnityEngine.Object.DestroyImmediate(root);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[HubDecorationSession] Ignoring exception destroying PoseRoot on '{key}': {ex.Message}");
                }
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            // Unmount all unified instances FIRST before releasing legacy suppression leases in contributors
            // so legacy and unified seasonal props never coexist on the same frame.
            for (int i = _mountOrder.Count - 1; i >= 0; i--)
            {
                string key = _mountOrder[i];
                if (_mountedByKey.TryGetValue(key, out MountedRecord rec))
                    ReleaseRecord(key, rec);
            }
            _mountedByKey.Clear();
            _mountOrder.Clear();
            _liveInstancesView.Clear();
            _pendingChildrenByParentKey.Clear();
            _failedRetryKeys.Clear();
            _currentComposition = null;

            for (int i = _contributors.Count - 1; i >= 0; i--)
            {
                var c = _contributors[i];
                if (c == null) continue;
                try
                {
                    if (c is IHubPresentationLifecycleContributor lc)
                        lc.AfterUnmountAll();
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[HubDecorationSession] Contributor AfterUnmountAll failed: {ex.Message}");
                }
                try { c.Dispose(); }
                catch (Exception ex) { Debug.LogWarning($"[HubDecorationSession] Contributor Dispose failed: {ex.Message}"); }
            }
            _contributors.Clear();
        }

        private static bool IsStructurallySame(ResolvedDecorationEntry a, ResolvedDecorationEntry b) =>
            a.Kind == b.Kind &&
            a.SourceLayer == b.SourceLayer &&
            a.AssetRefKind == b.AssetRefKind &&
            string.Equals(a.DecorationId, b.DecorationId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(a.TargetId, b.TargetId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(a.ParentInstanceKey, b.ParentInstanceKey, StringComparison.OrdinalIgnoreCase);

        private static void SetHideFlagsRecursive(GameObject root, HideFlags flags)
        {
            if (root == null) return;
            root.hideFlags = flags;
            Transform t = root.transform;
            for (int i = 0; i < t.childCount; i++)
                SetHideFlagsRecursive(t.GetChild(i).gameObject, flags);
        }
    }
}
