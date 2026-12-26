using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace ZeroEngine.HubDecoration.Unity
{
    /// <summary>
    /// Marker attached to every <see cref="HubDecorationSession"/> PoseRoot so parent
    /// variant/highlight traversals never bleed across mounted child boundaries and logical world
    /// transforms remain discoverable independently of visual spring animations.
    /// </summary>
    public sealed class HubDecorationPoseRootMarker : MonoBehaviour
    {
    }

    /// <summary>
    /// Lightweight per-prop visual spring/damping driver mounted on an intermediate MotionPivot under PoseRoot
    /// in PlayMode only. Logical PoseRoot always snaps immediately for deterministic validation, surface baking,
    /// and tests while visible meshes glide smoothly into place with tactile pop-in and collision-reject shake.
    /// </summary>
    internal sealed class HubDecorationVisualMotion : MonoBehaviour
    {
        private Vector3 _posOffset;
        private Quaternion _rotOffset = Quaternion.identity;
        private float _popElapsed = 1f;
        private float _popDuration = 0.20f;
        private float _shakeElapsed = 1f;
        private float _shakeDuration = 0.16f;
        private float _shakeAmplitude = 0.08f;
        private bool _active;
        private Transform _selfPoseRoot;
        private HubDecorationVisualMotion _parentMotion;

        public bool IsLocallyActive => _active;

        public void BindHierarchy(Transform selfPoseRoot, HubDecorationVisualMotion parentMotion)
        {
            _selfPoseRoot = selfPoseRoot;
            _parentMotion = parentMotion;
            if (HasActiveAncestorMotion())
            {
                enabled = true;
                ApplyCurrentTransform();
            }
        }

        public void WakeForAncestorMotion()
        {
            enabled = true;
            ApplyCurrentTransform();
        }

        public void PlayPopIn(float duration = 0.20f)
        {
            _popDuration = Mathf.Max(0.05f, duration);
            _popElapsed = 0f;
            _active = true;
            enabled = true;
            ApplyCurrentTransform();
        }

        public void AddVisualGlideDelta(Vector3 localPosDelta, Quaternion localRotDelta)
        {
            // Rotate any prior residual glide offset into the new local frame so combined move + rotate stays continuous (R-5).
            _posOffset = localRotDelta * _posOffset;
            // Clamp extreme jumps (e.g. preset teleport across the room) to a snappy subtle glide
            if (localPosDelta.sqrMagnitude > 16f)
                localPosDelta = localPosDelta.normalized * 4f;
            _posOffset += localPosDelta;
            _rotOffset = localRotDelta * _rotOffset;
            _active = true;
            enabled = true;
            ApplyCurrentTransform();
        }

        public void TriggerRejectionShake(float amplitude = 0.09f, float duration = 0.16f)
        {
            _shakeAmplitude = Mathf.Clamp(amplitude, 0.02f, 0.25f);
            _shakeDuration = Mathf.Max(0.06f, duration);
            _shakeElapsed = 0f;
            _active = true;
            enabled = true;
            ApplyCurrentTransform();
        }

        public void SnapImmediate()
        {
            _posOffset = Vector3.zero;
            _rotOffset = Quaternion.identity;
            _popElapsed = _popDuration;
            _shakeElapsed = _shakeDuration;
            _active = false;
            transform.localPosition = Vector3.zero;
            transform.localRotation = Quaternion.identity;
            transform.localScale = Vector3.one;
            enabled = HasActiveAncestorMotion();
        }

        internal void StepForTests(float dt)
        {
            AdvanceOwnMotion(dt);
            ApplyCurrentTransform();
            if (!_active && !HasActiveAncestorMotion())
                SnapImmediate();
        }

        private bool HasActiveAncestorMotion(int depth = 0)
        {
            if (_parentMotion == null || depth > 8)
                return false;
            return _parentMotion._active || _parentMotion.HasActiveAncestorMotion(depth + 1);
        }

        private void AdvanceOwnMotion(float rawDt)
        {
            if (!_active)
                return;

            float dt = Mathf.Min(Mathf.Max(0f, rawDt), 0.05f);
            float damp = 1f - Mathf.Exp(-24f * dt);
            _posOffset = Vector3.Lerp(_posOffset, Vector3.zero, damp);
            _rotOffset = Quaternion.Slerp(_rotOffset, Quaternion.identity, damp);

            if (_popElapsed < _popDuration)
                _popElapsed = Mathf.Min(_popDuration, _popElapsed + dt);
            if (_shakeElapsed < _shakeDuration)
                _shakeElapsed = Mathf.Min(_shakeDuration, _shakeElapsed + dt);

            bool posDone = _posOffset.sqrMagnitude < 1e-5f;
            bool rotDone = Quaternion.Angle(_rotOffset, Quaternion.identity) < 0.08f;
            if (posDone && rotDone && _popElapsed >= _popDuration && _shakeElapsed >= _shakeDuration)
            {
                _posOffset = Vector3.zero;
                _rotOffset = Quaternion.identity;
                _popElapsed = _popDuration;
                _shakeElapsed = _shakeDuration;
                _active = false;
            }
        }

        private void Update()
        {
            if (!_active && !HasActiveAncestorMotion())
            {
                SnapImmediate();
                return;
            }

            AdvanceOwnMotion(Time.unscaledDeltaTime);
        }

        private void LateUpdate()
        {
            // F06: Evaluate chained parent->child visual transforms AFTER all Update() springs advance
            // so eccentric AttachedSurface descendants ride parent Slerp/glide/shake with 0.000m error
            // regardless of script execution order while logical PoseRoot/LogicalSurfaceAnchor stay untouched.
            if (!_active && !HasActiveAncestorMotion())
            {
                SnapImmediate();
                return;
            }

            ApplyCurrentTransform();
        }

        private void EvaluateOwnOffset(out Vector3 ownPos, out Quaternion ownRot, out float ownScale)
        {
            Vector3 shakeOffset = Vector3.zero;
            if (_shakeElapsed < _shakeDuration)
            {
                float u = _shakeElapsed / _shakeDuration;
                float decay = 1f - u;
                shakeOffset.x = Mathf.Sin(u * Mathf.PI * 5f) * _shakeAmplitude * decay;
            }

            float scaleMul = 1f;
            if (_popElapsed < _popDuration)
            {
                float u = _popElapsed / _popDuration;
                // Smooth overshoot spring: 0.82 -> 1.055 -> 1.00
                scaleMul = u < 0.65f
                    ? Mathf.Lerp(0.82f, 1.055f, 1f - Mathf.Pow(1f - u / 0.65f, 2.2f))
                    : Mathf.Lerp(1.055f, 1.00f, (u - 0.65f) / 0.35f);
            }

            ownPos = _posOffset + shakeOffset;
            ownRot = _rotOffset;
            ownScale = scaleMul;
        }

        private void MapWorldPoseFromLogicalToVisual(ref Vector3 worldPos, ref Quaternion worldRot, out float totalScaleMul, int depth = 0)
        {
            if (_selfPoseRoot == null || depth > 8)
            {
                totalScaleMul = 1f;
                return;
            }

            EvaluateOwnOffset(out Vector3 ownPos, out Quaternion ownRot, out float ownScale);
            Vector3 lp = _selfPoseRoot.InverseTransformPoint(worldPos);
            Quaternion lr = Quaternion.Inverse(_selfPoseRoot.rotation) * worldRot;
            lp = ownPos + ownRot * (lp * ownScale);
            lr = ownRot * lr;
            worldPos = _selfPoseRoot.TransformPoint(lp);
            worldRot = _selfPoseRoot.rotation * lr;
            totalScaleMul = ownScale;

            if (_parentMotion != null)
            {
                _parentMotion.MapWorldPoseFromLogicalToVisual(ref worldPos, ref worldRot, out float ancestorScale, depth + 1);
                totalScaleMul *= ancestorScale;
            }
        }

        internal void ApplyCurrentTransform()
        {
            EvaluateOwnOffset(out Vector3 ownPos, out Quaternion ownRot, out float ownScale);
            if (_parentMotion == null || _selfPoseRoot == null)
            {
                transform.localPosition = ownPos;
                transform.localRotation = ownRot;
                transform.localScale = Vector3.one * ownScale;
                return;
            }

            Vector3 targetWorldPos = _selfPoseRoot.TransformPoint(ownPos);
            Quaternion targetWorldRot = _selfPoseRoot.rotation * ownRot;
            _parentMotion.MapWorldPoseFromLogicalToVisual(ref targetWorldPos, ref targetWorldRot, out float ancestorScaleMul);
            transform.localPosition = _selfPoseRoot.InverseTransformPoint(targetWorldPos);
            transform.localRotation = Quaternion.Inverse(_selfPoseRoot.rotation) * targetWorldRot;
            transform.localScale = Vector3.one * (ownScale * ancestorScaleMul);
        }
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
            public GameObject LogicalSurfaceAnchor;
            public GameObject MotionPivot;
            public HubDecorationVisualMotion MotionDriver;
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
        private readonly bool _enableVisualMotion;
        private readonly List<IHubPresentationContributor> _contributors = new List<IHubPresentationContributor>();
        private readonly Dictionary<string, MountedRecord> _mountedByKey = new Dictionary<string, MountedRecord>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _mountOrder = new List<string>();
        private readonly Dictionary<string, GameObject> _liveInstancesView = new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<ResolvedDecorationEntry>> _pendingChildrenByParentKey = new Dictionary<string, List<ResolvedDecorationEntry>>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _failedRetryKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _failedSignatureByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _failedMissingParentByChildKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _skippedUnknownIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        internal bool ForceVisualMotionForTests { get; set; }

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
            IHubFestivalEntryAssetResolver festivalAssetResolver = null,
            bool enableVisualMotion = true)
        {
            _sessionToken = _nextSessionToken++;
            _roomBinding = roomBinding ?? throw new ArgumentNullException(nameof(roomBinding));
            _catalog = catalog;
            _assetLoader = assetLoader ?? DefaultPrefabHubDecorationAssetLoader.Instance;
            _festivalAssetResolver = festivalAssetResolver ?? HubDecorationRuntime.FestivalAssetResolver;
            _markDontSavePreview = markDontSavePreview;
            _enableVisualMotion = enableVisualMotion;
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
            string presentationSourceKey = "") =>
            ApplyCompositionInternal(composition, authorityMode, presentationSourceKey, forceRetryFailed: false);

        private void ApplyCompositionInternal(
            ResolvedHubComposition composition,
            HubAuthorityMode authorityMode,
            string presentationSourceKey,
            bool forceRetryFailed)
        {
            if (_disposed || composition == null || _roomBinding.RootTransform == null)
                return;

            string normalizedSource = presentationSourceKey ?? string.Empty;
            bool sameVisual = _currentComposition != null &&
                              _currentVisualHash == composition.ContentHash &&
                              _currentAuthorityMode == authorityMode &&
                              string.Equals(_currentPresentationSourceKey, normalizedSource, StringComparison.Ordinal);

            // Prevent permanent retry thrashing (F9): only retry previously failed mounts when
            // explicitly requested by ReconcilePendingOrFailedMounts() or when composition/source changed.
            if (sameVisual && !forceRetryFailed && _pendingChildrenByParentKey.Count == 0)
            {
                // Always refresh non-visual metadata (e.g. SuspendedPersonalEntries) without triggering remounts.
                if (_currentComposition.MetadataHash != composition.MetadataHash)
                    _currentComposition = composition;
                return;
            }

            bool isInitialRoomPopulate = _currentComposition == null;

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

            // Clear stale pending children; retain previously failed entries ONLY while their structural
            // mount signature (DecorationId + Kind + TargetId + ParentInstanceKey + AssetRefKind) stays unchanged,
            // so repairing a bad target/parent automatically retries while unrelated edits never thrash-retry (F9/I06).
            _pendingChildrenByParentKey.Clear();
            if (forceRetryFailed)
            {
                _failedRetryKeys.Clear();
                _failedSignatureByKey.Clear();
                _failedMissingParentByChildKey.Clear();
            }
            else if (_failedRetryKeys.Count > 0)
            {
                var toPrune = new List<string>();
                foreach (string failedKey in _failedRetryKeys)
                {
                    bool missingParentRecovered =
                        _failedMissingParentByChildKey.TryGetValue(failedKey, out string missingParentKey) &&
                        !string.IsNullOrEmpty(missingParentKey) &&
                        (desiredByKey.ContainsKey(missingParentKey) || _mountedByKey.ContainsKey(missingParentKey));

                    if (missingParentRecovered ||
                        !desiredByKey.TryGetValue(failedKey, out var desiredEntry) ||
                        !_failedSignatureByKey.TryGetValue(failedKey, out string prevSig) ||
                        !string.Equals(prevSig, BuildFailedMountSignature(desiredEntry), StringComparison.OrdinalIgnoreCase))
                    {
                        toPrune.Add(failedKey);
                    }
                }
                for (int i = 0; i < toPrune.Count; i++)
                {
                    _failedRetryKeys.Remove(toPrune[i]);
                    _failedSignatureByKey.Remove(toPrune[i]);
                    _failedMissingParentByChildKey.Remove(toPrune[i]);
                }
            }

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
                        bool poseChanged = !existing.Entry.LocalPose.ApproxEquals(entry.LocalPose, 1e-4f);
                        bool variantChanged = !string.Equals(existing.Entry.VariantId ?? string.Empty, entry.VariantId ?? string.Empty, StringComparison.OrdinalIgnoreCase);

                        // F06: Capture ONLY this entry's own local pose relative to its AnchorParent before snapping
                        // logical PoseRoot; mounted AttachedSurface descendants automatically derive their exact
                        // visual pose through parent's HubDecorationVisualMotion chain (0.000m rotational arc error).
                        bool useMotion = poseChanged && (Application.isPlaying || ForceVisualMotionForTests) && _enableVisualMotion &&
                                         existing.PoseRoot != null && existing.MotionDriver != null;
                        Vector3 prevLocalPos = useMotion ? existing.PoseRoot.transform.localPosition : Vector3.zero;
                        Quaternion prevLocalRot = useMotion ? existing.PoseRoot.transform.localRotation : Quaternion.identity;

                        existing.Entry = entry;
                        if (existing.PoseRoot != null)
                        {
                            GameObject liveGo = existing.Handle?.Instance;
                            if (liveGo != null) OnBeforeInstanceVisualUpdate?.Invoke(liveGo);
                            ApplyEntryPoseAndVariant(existing.PoseRoot, liveGo, entry, existing.BaseLocalOffset, existing.Orientation, forceApplyEmptyVariant: variantChanged);
                            if (useMotion)
                            {
                                Transform parentTf = existing.PoseRoot.transform.parent;
                                Vector3 prevWorldInAnchor = parentTf != null ? parentTf.TransformPoint(prevLocalPos) : prevLocalPos;
                                Quaternion prevRotInAnchor = parentTf != null ? parentTf.rotation * prevLocalRot : prevLocalRot;
                                Vector3 localDelta = existing.PoseRoot.transform.InverseTransformVector(prevWorldInAnchor - existing.PoseRoot.transform.position);
                                Quaternion rotDelta = Quaternion.Inverse(existing.PoseRoot.transform.rotation) * prevRotInAnchor;
                                existing.MotionDriver.AddVisualGlideDelta(localDelta, rotDelta);
                                WakeDescendantMotionDrivers(entry.InstanceKey);
                            }
                            if (liveGo != null) OnAfterInstanceVisualUpdate?.Invoke(liveGo);
                            InPlaceUpdateCount++;
                        }
                    }
                    continue;
                }

                if (!forceRetryFailed && _failedRetryKeys.Contains(entry.InstanceKey))
                    continue;

                TryMountSingleEntry(entry, desiredByKey, playPopIn: !isInitialRoomPopulate && entry.SourceLayer == HubEntrySourceLayer.Personal);
            }

            NotifyContributors();
        }

        /// <summary>
        /// Triggers a subtle tactile rejection shake on a mounted personal decoration when a move/rotate fails.
        /// </summary>
        public void TriggerRejectionShake(string placementId)
        {
            if (_disposed || (!Application.isPlaying && !ForceVisualMotionForTests) || !_enableVisualMotion || string.IsNullOrWhiteSpace(placementId))
                return;

            string trimmed = placementId.Trim();
            string resolvedKey = "personal:" + trimmed;
            if (!_mountedByKey.ContainsKey(resolvedKey))
                resolvedKey = trimmed;
            if (!_mountedByKey.TryGetValue(resolvedKey, out MountedRecord targetRec))
                return;

            targetRec?.MotionDriver?.TriggerRejectionShake();
            WakeDescendantMotionDrivers(resolvedKey);
        }

        private void WakeDescendantMotionDrivers(string rootKey)
        {
            var descKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            CollectMountedDescendants(rootKey, descKeys);
            descKeys.Remove(rootKey);
            foreach (string dk in descKeys)
            {
                if (_mountedByKey.TryGetValue(dk, out MountedRecord dr))
                    dr?.MotionDriver?.WakeForAncestorMotion();
            }
        }

        internal HubDecorationVisualMotion GetMotionDriverForTests(string instanceKey) =>
            !string.IsNullOrEmpty(instanceKey) && _mountedByKey.TryGetValue(instanceKey, out MountedRecord rec)
                ? rec.MotionDriver
                : null;

        /// <summary>
        /// Resolves the logical PoseRoot transform for a mounted instance key (unaffected by transient visual motion).
        /// </summary>
        public bool TryGetLogicalPoseTransform(string instanceKey, out Transform poseRoot)
        {
            poseRoot = null;
            if (_disposed || string.IsNullOrWhiteSpace(instanceKey))
                return false;
            if (_mountedByKey.TryGetValue(instanceKey.Trim(), out MountedRecord rec) && rec.PoseRoot != null)
            {
                poseRoot = rec.PoseRoot.transform;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Resolves the mount parent transform and surface-local offset for <see cref="HubPlacementKind.AttachedSurface"/>
        /// previews and overlays on a mounted personal parent placement.
        /// </summary>
        public bool TryResolveAttachedSurfaceMount(string parentPlacementId, out Transform parentTransform, out Vector3 surfaceLocalOffset)
        {
            parentTransform = null;
            surfaceLocalOffset = Vector3.zero;
            if (_disposed || string.IsNullOrWhiteSpace(parentPlacementId))
                return false;

            string trimmed = parentPlacementId.Trim();
            if (!_mountedByKey.TryGetValue("personal:" + trimmed, out MountedRecord parentRec))
                _mountedByKey.TryGetValue(trimmed, out parentRec);

            if (parentRec == null || parentRec.Handle == null || parentRec.Handle.Instance == null)
                return false;

            // I05: Always return the pure logical anchor under PoseRoot (never under animated MotionPivot)
            // so child poses, Ghost previews, and URP emitters stay 100% immune to parent visual motion.
            if (parentRec.LogicalSurfaceAnchor != null)
            {
                parentTransform = parentRec.LogicalSurfaceAnchor.transform;
                surfaceLocalOffset = Vector3.zero;
                return true;
            }

            parentTransform = parentRec.PoseRoot != null ? parentRec.PoseRoot.transform : parentRec.Handle.Instance.transform;
            surfaceLocalOffset = parentRec.SurfaceLocalOffset;
            return true;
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
            ApplyCompositionInternal(_currentComposition, _currentAuthorityMode, _currentPresentationSourceKey, forceRetryFailed: true);
        }

        private void TryMountSingleEntry(
            ResolvedDecorationEntry entry,
            Dictionary<string, ResolvedDecorationEntry> desiredByKey,
            bool playPopIn = false)
        {
            if (_disposed || entry == null || string.IsNullOrEmpty(entry.InstanceKey))
                return;
            if (_mountedByKey.ContainsKey(entry.InstanceKey))
                return;

            if (!TryResolveEntryAsset(entry, out string assetKey, out GameObject directPrefab, out Vector3 surfaceOffset, out bool normalizeRootTransform, out string resolveErr))
            {
                RecordFailedEntry(entry);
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
                    string missingParent = entry.Kind == HubPlacementKind.AttachedSurface && !string.IsNullOrEmpty(entry.ParentInstanceKey)
                        ? entry.ParentInstanceKey
                        : null;
                    RecordFailedEntry(entry, missingParent);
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

            GameObject motionPivot = null;
            HubDecorationVisualMotion motionDriver = null;
            Transform mountParentTf = poseRoot.transform;
            if ((Application.isPlaying || ForceVisualMotionForTests) && _enableVisualMotion && entry.SourceLayer == HubEntrySourceLayer.Personal)
            {
                motionPivot = new GameObject("MotionPivot");
                motionPivot.transform.SetParent(poseRoot.transform, false);
                motionDriver = motionPivot.AddComponent<HubDecorationVisualMotion>();
                motionDriver.enabled = false;
                HubDecorationVisualMotion parentMotion = null;
                if (entry.Kind == HubPlacementKind.AttachedSurface &&
                    !string.IsNullOrEmpty(entry.ParentInstanceKey) &&
                    _mountedByKey.TryGetValue(entry.ParentInstanceKey, out MountedRecord parentRecForMotion))
                {
                    parentMotion = parentRecForMotion.MotionDriver;
                }
                motionDriver.BindHierarchy(poseRoot.transform, parentMotion);
                if (playPopIn)
                    motionDriver.PlayPopIn();
                mountParentTf = motionPivot.transform;
            }

            var record = new MountedRecord
            {
                Entry = entry,
                PoseRoot = poseRoot,
                MotionPivot = motionPivot,
                MotionDriver = motionDriver,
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
                    mountParentTf,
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
                RecordFailedEntry(record.Entry);
            }
            OnEntryMountFailed?.Invoke(record.Entry, error ?? "Mount failed.");
        }

        private void RecordFailedEntry(ResolvedDecorationEntry entry, string missingParentKey = null)
        {
            if (entry == null || string.IsNullOrEmpty(entry.InstanceKey))
                return;
            _failedRetryKeys.Add(entry.InstanceKey);
            _failedSignatureByKey[entry.InstanceKey] = BuildFailedMountSignature(entry);
            if (!string.IsNullOrEmpty(missingParentKey))
                _failedMissingParentByChildKey[entry.InstanceKey] = missingParentKey;
            else
                _failedMissingParentByChildKey.Remove(entry.InstanceKey);
        }

        private static string BuildFailedMountSignature(ResolvedDecorationEntry entry) =>
            $"{entry.DecorationId ?? string.Empty}|{(byte)entry.Kind}|{entry.TargetId ?? string.Empty}|{entry.ParentInstanceKey ?? string.Empty}|{(byte)entry.AssetRefKind}";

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
            _failedSignatureByKey.Remove(key);
            _failedMissingParentByChildKey.Remove(key);
            // Preserve the prefab's own authored local transform under MotionPivot/PoseRoot unless the asset resolver
            // explicitly requested root normalization (for legacy scene-dressing layers that overwrite prefab TRS).
            Transform targetParentTf = record.MotionPivot != null ? record.MotionPivot.transform : record.PoseRoot.transform;
            if (handle.Instance.transform.parent != targetParentTf)
                handle.Instance.transform.SetParent(targetParentTf, false);
            if (record.NormalizeInstanceRootTransform)
            {
                handle.Instance.transform.localPosition = Vector3.zero;
                handle.Instance.transform.localRotation = Quaternion.identity;
                handle.Instance.transform.localScale = Vector3.one;
            }
            ApplyEntryPoseAndVariant(record.PoseRoot, handle.Instance, record.Entry, record.BaseLocalOffset, record.Orientation, forceApplyEmptyVariant: false);

            // I05 + F07: Capture any authored IHubDecorationSurfaceAnchor rest pose (including static relative
            // scale below MotionPivot, excluding transient MotionPivot pop/glide scale) into a pure logical anchor
            // directly under PoseRoot.
            var surfaceAnchor = handle.Instance.GetComponentInChildren<IHubDecorationSurfaceAnchor>(true);
            if (surfaceAnchor != null && surfaceAnchor.SurfaceAnchorTransform != null && record.PoseRoot != null)
            {
                Transform anchorTf = surfaceAnchor.SurfaceAnchorTransform;
                Vector3 restLocalPos = targetParentTf.InverseTransformPoint(anchorTf.position);
                Quaternion restLocalRot = Quaternion.Inverse(targetParentTf.rotation) * anchorTf.rotation;
                Vector3 restLocalScale = Vector3.one;
                Transform cur = anchorTf;
                while (cur != null && cur != targetParentTf)
                {
                    restLocalScale = Vector3.Scale(restLocalScale, cur.localScale);
                    cur = cur.parent;
                }
                var logicalAnchor = new GameObject("LogicalSurfaceAnchor");
                logicalAnchor.transform.SetParent(record.PoseRoot.transform, false);
                logicalAnchor.transform.localPosition = restLocalPos;
                logicalAnchor.transform.localRotation = restLocalRot;
                logicalAnchor.transform.localScale = restLocalScale;
                record.LogicalSurfaceAnchor = logicalAnchor;
            }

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
                    if (parentRec.LogicalSurfaceAnchor != null)
                    {
                        parentTf = parentRec.LogicalSurfaceAnchor.transform;
                        baseOffset = Vector3.zero;
                        return true;
                    }

                    parentTf = parentRec.PoseRoot != null ? parentRec.PoseRoot.transform : parentRec.Handle.Instance.transform;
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
            HubZoneOrientation orientation,
            bool forceApplyEmptyVariant = false)
        {
            if (poseRoot != null)
                HubUnityMathExtensions.ApplyLocalPose(poseRoot.transform, entry.LocalPose, baseOffset, orientation);
            if (instance != null && (forceApplyEmptyVariant || !string.IsNullOrEmpty(entry.VariantId)))
                ApplyVariantToOwnedSubtree(instance.transform, instance.transform, entry.VariantId ?? string.Empty);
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
            _failedSignatureByKey.Clear();
            _failedMissingParentByChildKey.Clear();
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
