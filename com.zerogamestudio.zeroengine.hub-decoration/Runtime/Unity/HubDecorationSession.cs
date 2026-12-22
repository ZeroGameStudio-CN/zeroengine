using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace ZeroEngine.HubDecoration.Unity
{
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
        private readonly HashSet<string> _skippedUnknownIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private ResolvedHubComposition _currentComposition;
        private HubAuthorityMode _currentAuthorityMode;
        private bool _disposed;

        public event Action<ResolvedDecorationEntry, string> OnEntryMountFailed;

        public int SessionToken => _sessionToken;
        public IHubRoomBinding RoomBinding => _roomBinding;
        public ResolvedHubComposition CurrentComposition => _currentComposition;
        public HubAuthorityMode AuthorityMode => _currentAuthorityMode;
        public bool IsActive => !_disposed;
        public IReadOnlyDictionary<string, GameObject> MountedInstances => _liveInstancesView;
        public IReadOnlyCollection<string> SkippedUnknownDecorationIds => _skippedUnknownIds;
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

        public void ApplyComposition(ResolvedHubComposition composition, HubAuthorityMode authorityMode = HubAuthorityMode.LocalOwned)
        {
            if (_disposed || composition == null || _roomBinding.RootTransform == null)
                return;

            if (_currentComposition != null &&
                _currentComposition.ContentHash == composition.ContentHash &&
                _currentAuthorityMode == authorityMode)
            {
                return;
            }

            _currentComposition = composition;
            _currentAuthorityMode = authorityMode;

            // Index desired entries
            var desiredByKey = new Dictionary<string, ResolvedDecorationEntry>(composition.Entries.Count, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < composition.Entries.Count; i++)
            {
                var entry = composition.Entries[i];
                if (!string.IsNullOrEmpty(entry.InstanceKey))
                    desiredByKey[entry.InstanceKey] = entry;
            }

            // 1. Unmount removed entries or entries whose structural identity changed (reverse order: children before parents)
            for (int i = _mountOrder.Count - 1; i >= 0; i--)
            {
                string key = _mountOrder[i];
                if (!_mountedByKey.TryGetValue(key, out MountedRecord rec))
                {
                    _mountOrder.RemoveAt(i);
                    continue;
                }

                if (!desiredByKey.TryGetValue(key, out ResolvedDecorationEntry next) ||
                    !IsStructurallySame(rec.Entry, next))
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
                            ApplyEntryPoseAndVariant(existing.PoseRoot, existing.Handle?.Instance, entry, existing.BaseLocalOffset, existing.Orientation);
                            InPlaceUpdateCount++;
                        }
                    }
                    continue;
                }

                if (!TryResolveEntryAsset(entry, out string assetKey, out GameObject directPrefab, out Vector3 surfaceOffset, out string resolveErr))
                {
                    if (_skippedUnknownIds.Add(entry.DecorationId))
                        Debug.LogWarning($"[HubDecorationSession] {resolveErr} (room={composition.RoomBindingId}, key={entry.InstanceKey}).");
                    OnEntryMountFailed?.Invoke(entry, resolveErr);
                    continue;
                }

                if (!TryResolveMountParent(entry, out Transform parentTf, out Vector3 baseOffset))
                    continue;

                // Dedicated pose pivot preserves prefab authoring scale/hierarchy when FlipX or uniform scale is applied.
                HubZoneOrientation orientation = ResolveEntryOrientation(entry);
                var poseRoot = new GameObject($"[HubDecor:{entry.SourceLayer}] {entry.DecorationId}");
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
                    Orientation = orientation,
                    LoadCts = new CancellationTokenSource()
                };
                _mountedByKey[entry.InstanceKey] = record;
                _mountOrder.Add(entry.InstanceKey);
                MountCallCount++;

                Task<IHubDecorationHandle> mountTask = _assetLoader.MountAsync(
                    assetKey,
                    directPrefab,
                    poseRoot.transform,
                    record.LoadCts.Token);

                if (mountTask.IsCompleted)
                {
                    // Synchronous completion path: immediately finalize so stacked children can parent onto us in the same pass!
                    FinalizeMountedHandle(entry.InstanceKey, record, record.MountGeneration, mountTask.Status == TaskStatus.RanToCompletion ? mountTask.Result : null);
                }
                else
                {
                    _ = AwaitMountAsync(entry.InstanceKey, record, record.MountGeneration, mountTask);
                }
            }

            NotifyContributors();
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
                return;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[HubDecorationSession] Async mount failed for '{record.Entry.DecorationId}': {ex.Message}");
                OnEntryMountFailed?.Invoke(record.Entry, ex.Message);
                return;
            }

            if (handle == null || handle.Instance == null)
            {
                OnEntryMountFailed?.Invoke(record.Entry, $"MountAsync returned null for '{record.Entry.DecorationId}'.");
                return;
            }

            FinalizeMountedHandle(key, record, generation, handle);
            if (!_disposed && handle != null && handle.Instance != null)
                NotifyContributors();
        }

        private void FinalizeMountedHandle(string key, MountedRecord record, int generation, IHubDecorationHandle handle)
        {
            if (handle == null)
            {
                OnEntryMountFailed?.Invoke(record.Entry, $"Mount returned null handle for '{record.Entry.DecorationId}'.");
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
            if (handle.Instance != null)
            {
                // Preserve the prefab's own authored local transform under PoseRoot.
                if (handle.Instance.transform.parent != record.PoseRoot.transform)
                    handle.Instance.transform.SetParent(record.PoseRoot.transform, false);
                ApplyEntryPoseAndVariant(record.PoseRoot, handle.Instance, record.Entry, record.BaseLocalOffset, record.Orientation);
                if (_markDontSavePreview)
                    SetHideFlagsRecursive(record.PoseRoot, HideFlags.DontSaveInEditor | HideFlags.DontSaveInBuild | HideFlags.NotEditable);
                _liveInstancesView[key] = handle.Instance;
            }
        }

        private bool TryResolveEntryAsset(
            ResolvedDecorationEntry entry,
            out string assetKey,
            out GameObject directPrefab,
            out Vector3 surfaceLocalOffset,
            out string error)
        {
            assetKey = null;
            directPrefab = null;
            surfaceLocalOffset = Vector3.zero;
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
            {
                var receivers = instance.GetComponentsInChildren<IHubDecorationVariantReceiver>(true);
                for (int i = 0; i < receivers.Length; i++)
                    receivers[i]?.ApplyHubDecorationVariant(entry.VariantId);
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
            if (record.LoadCts != null)
            {
                record.LoadCts.Cancel();
                record.LoadCts.Dispose();
                record.LoadCts = null;
            }

            if (record.Handle != null)
            {
                record.Handle.Release();
                record.Handle = null;
                UnmountCallCount++;
            }

            if (record.PoseRoot != null)
            {
                GameObject root = record.PoseRoot;
                record.PoseRoot = null;
                root.SetActive(false);
                if (Application.isPlaying) UnityEngine.Object.Destroy(root);
                else UnityEngine.Object.DestroyImmediate(root);
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            for (int i = _contributors.Count - 1; i >= 0; i--)
                _contributors[i]?.Dispose();
            _contributors.Clear();

            for (int i = _mountOrder.Count - 1; i >= 0; i--)
            {
                string key = _mountOrder[i];
                if (_mountedByKey.TryGetValue(key, out MountedRecord rec))
                    ReleaseRecord(key, rec);
            }
            _mountedByKey.Clear();
            _mountOrder.Clear();
            _liveInstancesView.Clear();
            _currentComposition = null;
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
