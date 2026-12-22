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
            public IHubDecorationHandle Handle;
            public CancellationTokenSource LoadCts;
            public int MountGeneration;
            public Transform AnchorParent;
            public Vector3 BaseLocalOffset;
        }

        private static int _nextSessionToken = 1;

        private readonly int _sessionToken;
        private readonly IHubRoomBinding _roomBinding;
        private readonly HubDecorationCatalogAsset _catalog;
        private readonly IHubDecorationAssetLoader _assetLoader;
        private readonly bool _markDontSavePreview;
        private readonly List<IHubPresentationContributor> _contributors = new List<IHubPresentationContributor>();
        private readonly Dictionary<string, MountedRecord> _mountedByKey = new Dictionary<string, MountedRecord>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _mountOrder = new List<string>();
        private readonly Dictionary<string, GameObject> _liveInstancesView = new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _skippedUnknownIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private ResolvedHubComposition _currentComposition;
        private HubAuthorityMode _currentAuthorityMode;
        private bool _disposed;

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
            bool markDontSavePreview = false)
        {
            _sessionToken = _nextSessionToken++;
            _roomBinding = roomBinding ?? throw new ArgumentNullException(nameof(roomBinding));
            _catalog = catalog;
            _assetLoader = assetLoader ?? DefaultPrefabHubDecorationAssetLoader.Instance;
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
                        if (existing.Handle != null && existing.Handle.Instance != null)
                        {
                            ApplyEntryVisuals(existing.Handle.Instance, entry, existing.BaseLocalOffset);
                            InPlaceUpdateCount++;
                        }
                    }
                    continue;
                }

                if (_catalog == null || !_catalog.TryGetDefinition(entry.DecorationId, out HubDecorationDefinitionAsset def) || def == null)
                {
                    if (_skippedUnknownIds.Add(entry.DecorationId))
                        Debug.LogWarning($"[HubDecorationSession] Unknown decorationId '{entry.DecorationId}' skipped cleanly (room={composition.RoomBindingId}).");
                    continue;
                }

                if (!TryResolveMountParent(entry, out Transform parentTf, out Vector3 baseOffset))
                    continue;

                var record = new MountedRecord
                {
                    Entry = entry,
                    MountGeneration = 1,
                    AnchorParent = parentTf,
                    BaseLocalOffset = baseOffset,
                    LoadCts = new CancellationTokenSource()
                };
                _mountedByKey[entry.InstanceKey] = record;
                _mountOrder.Add(entry.InstanceKey);
                MountCallCount++;

                Task<IHubDecorationHandle> mountTask = _assetLoader.MountAsync(
                    def.AssetKey,
                    def.DirectPrefab,
                    parentTf,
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
                return;
            }

            FinalizeMountedHandle(key, record, generation, handle);
            if (!_disposed && handle != null && handle.Instance != null)
                NotifyContributors();
        }

        private void FinalizeMountedHandle(string key, MountedRecord record, int generation, IHubDecorationHandle handle)
        {
            if (handle == null)
                return;

            // Fence late completions after Dispose, removal, or replacement
            if (_disposed ||
                generation != record.MountGeneration ||
                !_mountedByKey.TryGetValue(key, out MountedRecord active) ||
                !ReferenceEquals(active, record) ||
                record.AnchorParent == null)
            {
                handle.Release();
                return;
            }

            record.Handle = handle;
            if (handle.Instance != null)
            {
                handle.Instance.name = $"[HubDecor:{record.Entry.SourceLayer}] {record.Entry.DecorationId}";
                ApplyEntryVisuals(handle.Instance, record.Entry, record.BaseLocalOffset);
                if (_markDontSavePreview)
                    SetHideFlagsRecursive(handle.Instance, HideFlags.DontSaveInEditor | HideFlags.DontSaveInBuild | HideFlags.NotEditable);
                _liveInstancesView[key] = handle.Instance;
            }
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

                    parentTf = parentGo.transform;
                    baseOffset = _catalog != null && _catalog.TryGetDefinition(parentRec.Entry.DecorationId, out var pDef)
                        ? pDef.SurfaceLocalOffset
                        : Vector3.zero;
                    return true;
                }

                parentTf = null;
                baseOffset = Vector3.zero;
                return false;
            }

            return _roomBinding.TryResolveTargetAnchor(entry.Kind, entry.TargetId, out parentTf, out baseOffset);
        }

        private static void ApplyEntryVisuals(GameObject instance, ResolvedDecorationEntry entry, Vector3 baseOffset)
        {
            HubUnityMathExtensions.ApplyLocalPose(instance.transform, entry.LocalPose, baseOffset);
            if (!string.IsNullOrEmpty(entry.VariantId))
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
