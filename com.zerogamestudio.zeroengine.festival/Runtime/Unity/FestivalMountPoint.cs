using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace ZeroEngine.Festival.Unity
{
    /// <summary>
    /// Empty anchor in a room/scene that mounts standalone festival prefabs on demand.
    /// Keeps zero memory footprint outside active festivals and lets standalone decoration prefabs
    /// move freely whenever base layouts change.
    /// </summary>
    public sealed class FestivalMountPoint : MonoBehaviour, IFestivalPreviewTarget
    {
        [Serializable]
        public sealed class MountEntry
        {
            [Tooltip("Target festival ID, e.g. christmas, spring_festival.")]
            public string festivalId;
            [Tooltip("Optional standalone prefab for direct instantiation and zero-setup Editor preview.")]
            public GameObject directPrefab;
            [Tooltip("Optional async loader key (e.g. Addressables key) so off-season prefabs stay unloaded.")]
            public string assetKey;
            public Vector3 localPosition;
            public Vector3 localEulerAngles;
            public Vector3 localScale = Vector3.one;
        }

        [Tooltip("Optional descriptive slot name shown in gizmos and validation reports.")]
        [SerializeField] private string slotId;
        [Tooltip("When true, only mounts for the PrimaryFestival instead of secondary overlapping festivals.")]
        [SerializeField] private bool requirePrimary = true;
        [SerializeField] private List<MountEntry> entries = new List<MountEntry>();

        private IFestivalMountedHandle _runtimeHandle;
        private GameObject _editorPreviewInstance;
        private CancellationTokenSource _loadCts;
        private int _mountGeneration;
        private string _mountedFestivalId;
        private bool _inEditorPreview;

        public string SlotId => string.IsNullOrWhiteSpace(slotId) ? name : slotId.Trim();
        public bool RequirePrimary => requirePrimary;
        public IReadOnlyList<MountEntry> Entries => entries;
        public GameObject MountedInstance => _inEditorPreview ? _editorPreviewInstance : _runtimeHandle?.Instance;
        public string MountedFestivalId => _mountedFestivalId;

        private void OnEnable()
        {
            if (!Application.isPlaying)
                return;

            FestivalRuntime.OnChanged += HandleFestivalChanged;
            FestivalPresentationControl.OnPresentationPolicyChanged += HandlePresentationPolicyChanged;
            ApplySnapshot(FestivalRuntime.Current, FestivalRuntime.CreateRuntimeApplyContext());
        }

        private void OnDisable()
        {
            if (!Application.isPlaying)
                return;

            FestivalRuntime.OnChanged -= HandleFestivalChanged;
            FestivalPresentationControl.OnPresentationPolicyChanged -= HandlePresentationPolicyChanged;
            ReleaseRuntimeMount();
        }

        private void OnDestroy()
        {
            if (Application.isPlaying)
            {
                FestivalRuntime.OnChanged -= HandleFestivalChanged;
                FestivalPresentationControl.OnPresentationPolicyChanged -= HandlePresentationPolicyChanged;
            }

            ReleaseRuntimeMount();
            ReleaseEditorPreviewInstance();
        }

        private void HandleFestivalChanged(FestivalSnapshot snapshot)
        {
            if (!isActiveAndEnabled)
                return;

            ApplySnapshot(snapshot, FestivalRuntime.CreateRuntimeApplyContext());
        }

        private void HandlePresentationPolicyChanged()
        {
            if (!isActiveAndEnabled)
                return;

            ApplySnapshot(FestivalRuntime.Current, FestivalRuntime.CreateRuntimeApplyContext());
        }

        /// <summary>
        /// Explicitly re-evaluates and retries runtime mounting (e.g. after transient async asset errors).
        /// </summary>
        public void RefreshRuntimeMount()
        {
            if (!isActiveAndEnabled)
                return;
            ApplySnapshot(FestivalRuntime.Current, FestivalRuntime.CreateRuntimeApplyContext());
        }

        public void BeginEditorPreview()
        {
            _inEditorPreview = true;
            ReleaseEditorPreviewInstance();
        }

        public void ApplySnapshot(FestivalSnapshot snapshot, FestivalApplyContext context)
        {
            if (context.IsEditorPreview)
            {
                ApplyEditorPreview(FindMatchingEntry(snapshot), context);
                return;
            }

            if (FestivalPresentationControl.IsMountSlotSuppressed(SlotId, transform))
            {
                ReleaseRuntimeMount();
                return;
            }

            FestivalSnapshot effective = FestivalPresentationControl.ResolveEffectiveSnapshot(snapshot, transform);
            MountEntry matched = FindMatchingEntry(effective);
            ApplyRuntimeMount(matched, context.AssetLoader ?? FestivalRuntime.AssetLoader);
        }

        public void EndEditorPreview()
        {
            ReleaseEditorPreviewInstance();
            _inEditorPreview = false;
            _mountedFestivalId = null;
        }

        public void ValidateConfiguration(FestivalCatalogAsset catalog, List<FestivalValidationIssue> issues)
        {
            if (issues == null)
                return;

            if (entries == null || entries.Count == 0)
            {
                issues.Add(new FestivalValidationIssue(this, FestivalValidationSeverity.Warning, $"挂点 {SlotId} 未配置任何节日条目。"));
                return;
            }

            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < entries.Count; i++)
            {
                MountEntry entry = entries[i];
                if (entry == null)
                    continue;

                if (string.IsNullOrWhiteSpace(entry.festivalId))
                {
                    issues.Add(new FestivalValidationIssue(this, FestivalValidationSeverity.Error, $"挂点 {SlotId} 第 {i + 1} 项缺少 festivalId。"));
                    continue;
                }

                if (!seenIds.Add(entry.festivalId.Trim()))
                {
                    issues.Add(new FestivalValidationIssue(this, FestivalValidationSeverity.Warning, $"挂点 {SlotId} 存在重复的 festivalId：{entry.festivalId}。"));
                }

                if (catalog != null && !catalog.ContainsFestivalId(entry.festivalId))
                {
                    issues.Add(new FestivalValidationIssue(this, FestivalValidationSeverity.Warning, $"挂点 {SlotId} 引用了目录中不存在的节日：{entry.festivalId}。"));
                }

                if (entry.directPrefab == null && string.IsNullOrWhiteSpace(entry.assetKey))
                {
                    issues.Add(new FestivalValidationIssue(this, FestivalValidationSeverity.Error, $"挂点 {SlotId} 的节日 {entry.festivalId} 既未配置 directPrefab 也未配置 assetKey。"));
                }
            }
        }

        public void SetEntriesForScript(IEnumerable<MountEntry> mountEntries, bool onlyPrimary = true, string customSlotId = null)
        {
            entries = mountEntries != null ? new List<MountEntry>(mountEntries) : new List<MountEntry>();
            requirePrimary = onlyPrimary;
            if (customSlotId != null)
                slotId = customSlotId;
        }

        private MountEntry FindMatchingEntry(FestivalSnapshot snapshot)
        {
            if (snapshot == null || !snapshot.HasActiveFestival || entries == null || entries.Count == 0)
                return null;

            if (requirePrimary)
                return FindEntryByFestivalId(snapshot.PrimaryFestivalId);

            // Follow priority order inside ActiveFestivals.
            for (int i = 0; i < snapshot.ActiveFestivals.Count; i++)
            {
                MountEntry match = FindEntryByFestivalId(snapshot.ActiveFestivals[i].Id);
                if (match != null)
                    return match;
            }

            return null;
        }

        private MountEntry FindEntryByFestivalId(string festivalId)
        {
            if (string.IsNullOrWhiteSpace(festivalId) || entries == null)
                return null;

            for (int i = 0; i < entries.Count; i++)
            {
                MountEntry entry = entries[i];
                if (entry != null && string.Equals(entry.festivalId?.Trim(), festivalId, StringComparison.OrdinalIgnoreCase))
                    return entry;
            }

            return null;
        }

        private void ApplyRuntimeMount(MountEntry matched, IFestivalAssetLoader loader)
        {
            string nextId = matched?.festivalId?.Trim();
            if (string.Equals(_mountedFestivalId, nextId, StringComparison.OrdinalIgnoreCase) &&
                (matched == null || _runtimeHandle != null || _loadCts != null))
            {
                return;
            }

            ReleaseRuntimeMount();
            if (matched == null || loader == null)
                return;

            int generation = ++_mountGeneration;
            _mountedFestivalId = nextId;
            _loadCts = new CancellationTokenSource();
            CancellationToken token = _loadCts.Token;

            _ = MountAsyncInternal(matched, loader, generation, token);
        }

        private async Task MountAsyncInternal(
            MountEntry entry,
            IFestivalAssetLoader loader,
            int generation,
            CancellationToken token)
        {
            IFestivalMountedHandle handle = null;
            bool succeeded = false;
            try
            {
                handle = await loader.MountAsync(entry.assetKey, entry.directPrefab, transform, token);

                if (handle == null)
                    return;

                // Fence late completions if disabled, destroyed, or switched to another festival.
                if (generation != _mountGeneration || token.IsCancellationRequested || this == null || !isActiveAndEnabled)
                {
                    handle.Release();
                    return;
                }

                if (handle.Instance == null)
                {
                    handle.Release();
                    return;
                }

                _runtimeHandle = handle;
                ApplyLocalTransform(handle.Instance, entry);
                succeeded = true;
            }
            catch (OperationCanceledException)
            {
                // Expected cancellation
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[FestivalMountPoint] Failed to mount '{entry.festivalId}' on '{SlotId}': {ex.Message}", this);
            }
            finally
            {
                if (generation == _mountGeneration)
                {
                    if (_loadCts != null)
                    {
                        _loadCts.Dispose();
                        _loadCts = null;
                    }

                    // Clear mounted festival identity on failure so subsequent refreshes for the same festival can retry cleanly.
                    if (!succeeded && _runtimeHandle == null)
                        _mountedFestivalId = null;
                }
            }
        }

        private void ReleaseRuntimeMount()
        {
            _mountGeneration++;
            if (_loadCts != null)
            {
                _loadCts.Cancel();
                _loadCts.Dispose();
                _loadCts = null;
            }

            if (_runtimeHandle != null)
            {
                _runtimeHandle.Release();
                _runtimeHandle = null;
            }

            _mountedFestivalId = null;
        }

        private void ApplyEditorPreview(MountEntry matched, FestivalApplyContext context)
        {
            ReleaseEditorPreviewInstance();
            _mountedFestivalId = null;

            if (matched == null)
                return;

            GameObject prefab = matched.directPrefab;
            if (prefab == null && !string.IsNullOrWhiteSpace(matched.assetKey) && context.EditorPrefabResolver != null)
                prefab = context.EditorPrefabResolver(matched.assetKey);

            if (prefab == null)
                return;

            GameObject instance = Instantiate(prefab, transform, worldPositionStays: false);
            instance.name = $"[FestivalPreview] {prefab.name}";
            ApplyLocalTransform(instance, matched);
            FestivalHierarchyUtility.SetHideFlagsRecursive(
                instance,
                HideFlags.DontSaveInEditor | HideFlags.DontSaveInBuild | HideFlags.NotEditable);

            _editorPreviewInstance = instance;
            _mountedFestivalId = matched.festivalId?.Trim();
        }

        private void ReleaseEditorPreviewInstance()
        {
            if (_editorPreviewInstance != null)
            {
                FestivalHierarchyUtility.DestroySafe(_editorPreviewInstance);
                _editorPreviewInstance = null;
            }
        }

        private static void ApplyLocalTransform(GameObject instance, MountEntry entry)
        {
            if (instance == null || entry == null)
                return;

            Transform t = instance.transform;
            t.localPosition = entry.localPosition;
            t.localRotation = Quaternion.Euler(entry.localEulerAngles);
            t.localScale = entry.localScale == Vector3.zero ? Vector3.one : entry.localScale;
        }

        private void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(1f, 0.78f, 0.25f, 0.9f);
            Gizmos.DrawWireSphere(transform.position, 0.28f);
            Gizmos.DrawLine(transform.position + Vector3.left * 0.35f, transform.position + Vector3.right * 0.35f);
            Gizmos.DrawLine(transform.position + Vector3.down * 0.35f, transform.position + Vector3.up * 0.35f);
        }
    }
}
