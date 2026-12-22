using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace ZeroEngine.UI.Offscreen
{
    /// <summary>
    /// Project-agnostic, zero-allocation pooled UGUI overlay for unified off-screen navigation guidance
    /// and flush screen-bezel directional threat alerts.
    ///
    /// Features:
    /// - 2 curated built-in visual presets (<see cref="OffscreenMarkerPreset"/>) plus full theme and per-kind sprite overrides.
    /// - Aspect-exact ray-edge clamping with optional side-scroller <see cref="OffscreenProjectionMode.ReferenceRay"/>
    ///   projection and horizontal horizon snapping, kept strictly decoupled from visual theme switching.
    /// - Priority-preserving admission queue (high-priority combat alerts never get dropped behind low-priority clutter),
    ///   unified cross-category anti-overlap placement, and host-declared HUD exclusion rects.
    /// - Phase-continuous urgency wave integration, 110ms in-place passive-to-alert upgrade pop, local-neighbor additive
    ///   glow attenuation, and clean lifecycle / standalone isolation.
    /// </summary>
    [DefaultExecutionOrder(10025)]
    public sealed class OffscreenMarkerOverlay : MonoBehaviour
    {
        public const string DefaultEdgeGlowShaderResourcePath = "ZeroEngine/UI/OffscreenEdgeGlow";
        public const string DefaultEdgeGlowShaderName = "ZeroEngine/UI/OffscreenEdgeGlow";

        private const int PoolCapacity = 16;
        private const int MaxQueuedRequests = 2048;
        private const int DefaultSortingOrder = 140;
        private const int TrackedStateCapacity = PoolCapacity * 4;
        private const float ReferenceWidth = 1920f;
        private const float ReferenceHeight = 1080f;
        private const float TrackedStateExpirySeconds = 0.35f;
        private const float UpgradePopDurationSeconds = 0.11f;

        private static readonly int EdgeSideId = Shader.PropertyToID("_EdgeSide");
        private static readonly int PulseId = Shader.PropertyToID("_Pulse");
        private static readonly int UrgencyId = Shader.PropertyToID("_Urgency");
        private static readonly int StyleModeId = Shader.PropertyToID("_StyleMode");
        private static readonly int ArcTightnessId = Shader.PropertyToID("_ArcTightness");
        private static readonly int ScanlineDensityId = Shader.PropertyToID("_ScanlineDensity");
        private static readonly int IntensityId = Shader.PropertyToID("_Intensity");

        private static OffscreenMarkerOverlay host;
        private static Func<bool> globalSuppressedPredicate;
        private static readonly List<Action<OffscreenMarkerOverlay, Camera>> sharedContributors = new(4);
        private static readonly List<Action<OffscreenMarkerOverlay, Camera>> contributorInvocationScratch = new(4);
        private static OffscreenMarkerTheme defaultTheme = OffscreenMarkerTheme.CreatePreset(OffscreenMarkerPreset.SciFiTactical);
        private static readonly OffscreenLayoutContext DefaultLayoutContext = new();
        private static int defaultSortingOrder = DefaultSortingOrder;
        private static Sprite legacyGuidanceArrowOverride;

        private sealed class MarkerSlot
        {
            public RectTransform EdgeGlowRect;
            public Image EdgeGlowImage;
            public Material EdgeGlowMat;

            public RectTransform PointerRoot;
            public CanvasGroup PointerGroup;

            public RectTransform ArrowRoot;
            public Image ArrowShadow;
            public RectTransform ArrowShadowRect;
            public Image ArrowImage;
            public RectTransform ArrowRect;

            public RectTransform IconRoot;
            public Image IconShadow;
            public RectTransform IconShadowRect;
            public Image IconFrame;
            public RectTransform IconFrameRect;
            public Image CenterIcon;
            public RectTransform CenterIconRect;

            public bool Visible;
        }

        private struct TrackedMarkerState
        {
            public Vector2 Position;
            public Vector2 TargetPosition;
            public float AngleDegrees;
            public OffscreenEdge Edge;
            public int OrderRank;
            public float LastSeenClock;
            public float WavePhase;
            public bool WasAlert;
            public float UpgradePopAge;
        }

        private struct QueuedRequest
        {
            public OffscreenMarkerRequest Request;
            public int Sequence;
        }

        private struct FrameCandidate
        {
            public OffscreenMarkerRequest Request;
            public int SubmissionSequence;
            public OffscreenProjectionResult Projection;
            public float EffectiveAlpha;
            public float EdgeMarginPx;
            public float SpacingPx;
            public float HudClearancePx;
            public float HudInwardClearancePx;
            public float HudOutwardClearancePx;
            public float ArrowRadiusPx;
            public float IconInwardOffsetPx;
            public float IconRadiusPx;
            public float Weight;
            public bool IsAlert;
            public bool HasPriorSameEdge;
            public int PriorOrderRank;
            public float PriorTargetCoord;
            public Vector2 ResolvedPosition;
            public int AssignedOrderRank;
            public float SegmentMinCoord;
            public float SegmentMaxCoord;
            public Vector2 SmoothedPosition;
            public float SmoothedAngle;
            public float WavePhase;
            public float UpgradePopProgress;
            public float NextUpgradePopAge;
        }

        private static readonly Comparison<QueuedRequest> RequestSortComparison = (a, b) =>
        {
            bool aAlert = OffscreenMarkerProjector.IsAlertKind(a.Request.Kind);
            bool bAlert = OffscreenMarkerProjector.IsAlertKind(b.Request.Kind);
            if (aAlert != bAlert) return aAlert ? -1 : 1;
            int cmp = b.Request.Priority.CompareTo(a.Request.Priority);
            if (cmp != 0) return cmp;
            cmp = a.Request.TargetId.CompareTo(b.Request.TargetId);
            return cmp != 0 ? cmp : a.Sequence.CompareTo(b.Sequence);
        };

        private struct PreparedRenderItem
        {
            public OffscreenMarkerRequest Request;
            public OffscreenEdge Edge;
            public Vector2 Position;
            public float AngleDegrees;
            public Vector2 InwardNormal;
            public float EffectiveAlpha;
            public float WavePhase;
            public float UpgradePopProgress;
            public float ArcLengthPx;
            public bool IsAlert;
        }

        private readonly List<MarkerSlot> slots = new(PoolCapacity);
        private readonly List<QueuedRequest> pendingRequests = new(64);
        private readonly Dictionary<int, int> pendingIndexByTargetId = new(64);
        private readonly List<FrameCandidate> frameCandidates = new(PoolCapacity);
        private readonly List<int>[] edgeCandidateBuckets =
        {
            new(PoolCapacity),
            new(PoolCapacity),
            new(PoolCapacity),
            new(PoolCapacity),
        };
        private readonly OffscreenEdgeLayoutEntry[] edgeLayoutScratch = new OffscreenEdgeLayoutEntry[PoolCapacity];
        private readonly int[] visualOrderScratch = new int[PoolCapacity];
        private readonly float[] visualRawAxisScratch = new float[PoolCapacity];
        private readonly float[] visualWeightScratch = new float[PoolCapacity];
        private readonly float[] visualSpacingScratch = new float[PoolCapacity];
        private readonly float[] visualSegMinScratch = new float[PoolCapacity];
        private readonly float[] visualSegMaxScratch = new float[PoolCapacity];
        private readonly float[] visualOutAxisScratch = new float[PoolCapacity];
        private readonly uint[] visualLowTouchMaskScratch = new uint[PoolCapacity];
        private readonly uint[] visualHighTouchMaskScratch = new uint[PoolCapacity];
        private readonly List<OffscreenCornerObstacle> verticalCornerObstacles = new(PoolCapacity);
        private readonly List<OffscreenCornerObstacle> verticalVisualCornerObstacles = new(PoolCapacity);
        private readonly List<int> verticalVisualObstacleCandidateIndices = new(PoolCapacity);
        private readonly List<OffscreenCornerObstacle> laggingVerticalObstaclesScratch = new(PoolCapacity);
        private readonly List<int> laggingVerticalCandidateIndicesScratch = new(PoolCapacity);
        private readonly List<PreparedRenderItem> preparedItems = new(PoolCapacity);
        private readonly List<(Vector2 pos, OffscreenEdge edge)> visibleAlertCoords = new(PoolCapacity);
        private readonly Dictionary<int, TrackedMarkerState> trackedStates = new(TrackedStateCapacity + PoolCapacity);
        private readonly List<int> staleTargetIds = new(TrackedStateCapacity + PoolCapacity);
        private readonly OffscreenLayoutContext layoutContext = new();
        private int nextSubmissionSequence;
        private int configuredSortingOrder = DefaultSortingOrder;

        private OffscreenMarkerSprites spriteLibrary;
        private Shader edgeGlowShader;
        private Material activeMaterialTemplate;
        private Canvas overlayCanvas;
        private RectTransform canvasRect;
        private OffscreenMarkerTheme theme;
        private bool isSharedSingleton;
        private int visibleCount;
        private int visibleAlertCount;
        private int visibleGuidanceCount;
        private float overlayClockSeconds;
        private bool sceneHookRegistered;

        /// <summary>Optional deterministic delta-time provider (seconds). Defaults to <see cref="Time.unscaledDeltaTime"/>.</summary>
        public Func<float> DeltaTimeProvider { get; set; }

        /// <summary>Optional per-instance suppression callback (for standalone overlays isolated from the global HUD singleton).</summary>
        public Func<bool> InstanceSuppressedPredicate { get; set; }

        public OffscreenMarkerTheme ActiveTheme => theme;
        public OffscreenMarkerPreset ActivePreset => theme != null ? theme.Preset : OffscreenMarkerPreset.SciFiTactical;
        public OffscreenLayoutContext LayoutContext => layoutContext;
        public int SortingOrder => overlayCanvas ? overlayCanvas.sortingOrder : configuredSortingOrder;
        public int CurrentVisibleCount => overlayCanvas && overlayCanvas.enabled ? visibleCount : 0;
        public int CurrentVisibleAlertCount => overlayCanvas && overlayCanvas.enabled ? visibleAlertCount : 0;
        public int CurrentVisibleGuidanceCount => overlayCanvas && overlayCanvas.enabled ? visibleGuidanceCount : 0;
        public bool IsCanvasEnabled => overlayCanvas && overlayCanvas.enabled;

        /// <summary>Looks up the last rendered anchored position and active edge for a visible <paramref name="targetId"/>.</summary>
        public bool TryGetVisibleMarkerState(int targetId, out Vector2 anchoredPosition, out OffscreenEdge edge)
        {
            if (targetId != 0 && IsCanvasEnabled)
            {
                for (int i = 0; i < preparedItems.Count; i++)
                {
                    if (preparedItems[i].Request.TargetId == targetId)
                    {
                        anchoredPosition = preparedItems[i].Position;
                        edge = preparedItems[i].Edge;
                        return true;
                    }
                }
            }

            anchoredPosition = default;
            edge = OffscreenEdge.Right;
            return false;
        }

        public static bool IsActiveCanvasEnabled => host && host.IsCanvasEnabled;
        public static int VisibleMarkerCount => host ? host.CurrentVisibleCount : 0;
        public static int VisibleAlertMarkerCount => host ? host.CurrentVisibleAlertCount : 0;
        public static int VisibleGuidanceMarkerCount => host ? host.CurrentVisibleGuidanceCount : 0;

        public static void SetSuppressedPredicate(Func<bool> predicate)
        {
            globalSuppressedPredicate = predicate;
        }

        /// <summary>
        /// Registers an optional supplemental marker contributor (for example an off-screen multiplayer teammate bridge)
        /// that runs automatically on the shared singleton overlay before each non-suppressed render pass.
        /// Standalone overlays remain completely isolated from shared contributors.
        /// </summary>
        public static void RegisterSharedContributor(Action<OffscreenMarkerOverlay, Camera> contributor)
        {
            if (contributor == null || sharedContributors.Contains(contributor)) return;
            sharedContributors.Add(contributor);
        }

        public static void UnregisterSharedContributor(Action<OffscreenMarkerOverlay, Camera> contributor)
        {
            if (contributor == null) return;
            sharedContributors.Remove(contributor);
        }

        /// <summary>Configures shared host-level side-scroller projection independent of theme/preset switches.</summary>
        public static void ConfigureDefaultSideScrollerProjection(
            Vector2 referenceViewportPoint,
            float horizontalSnapHalfHeight = 0.035f)
        {
            DefaultLayoutContext.ProjectionMode = OffscreenProjectionMode.ReferenceRay;
            DefaultLayoutContext.ReferenceViewportPoint = referenceViewportPoint;
            DefaultLayoutContext.HorizontalSnapHalfHeight = Mathf.Clamp(horizontalSnapHalfHeight, 0f, 0.2f);
            if (host)
                host.ConfigureSideScrollerProjection(referenceViewportPoint, horizontalSnapHalfHeight);
        }

        /// <summary>Updates the shared reference viewport anchor each frame (e.g. player's ground-stabilized viewport height).</summary>
        public static void SetDefaultReferenceViewportPoint(Vector2 referenceViewportPoint)
        {
            DefaultLayoutContext.ReferenceViewportPoint = referenceViewportPoint;
            if (host)
                host.layoutContext.ReferenceViewportPoint = referenceViewportPoint;
        }

        /// <summary>Declares HUD reserved viewport rectangles (e.g. bottom-left portrait/HP bar) on the shared overlay.</summary>
        public static void SetDefaultReservedViewportRects(params Rect[] rects)
        {
            DefaultLayoutContext.ReservedViewportRects.Clear();
            if (rects != null)
            {
                for (int i = 0; i < rects.Length; i++)
                    DefaultLayoutContext.ReservedViewportRects.Add(rects[i]);
            }
            if (host)
                host.SetReservedViewportRects(rects);
        }

        /// <summary>Declares the safe viewport rectangle (e.g. mobile notch or split-screen bounds) on the shared overlay.</summary>
        public static void SetDefaultSafeViewportRect(Rect safeViewportRect)
        {
            DefaultLayoutContext.SafeViewportRect = safeViewportRect;
            if (host)
                host.SetSafeViewportRect(safeViewportRect);
        }

        /// <summary>Configures whether alert edge-glow arcs align to <see cref="OffscreenLayoutContext.SafeViewportRect"/> on the shared overlay.</summary>
        public static void SetDefaultConstrainEdgeGlowToSafeArea(bool constrain)
        {
            DefaultLayoutContext.ConstrainEdgeGlowToSafeArea = constrain;
            if (host)
                host.SetConstrainEdgeGlowToSafeArea(constrain);
        }

        /// <summary>Configures the Canvas sorting order for the shared overlay singleton (default 140).</summary>
        public static void SetDefaultSortingOrder(int sortingOrder)
        {
            defaultSortingOrder = sortingOrder;
            if (host)
                host.SetSortingOrder(sortingOrder);
        }

        /// <summary>Resets shared layout context back to standard center projection with no reserved rects.</summary>
        public static void ResetDefaultLayoutContext()
        {
            DefaultLayoutContext.Reset();
            if (host)
                host.layoutContext.Reset();
        }

        /// <summary>Sets the default preset for the shared overlay singleton (and applies immediately without resetting layout context).</summary>
        public static void SetDefaultPreset(OffscreenMarkerPreset preset)
        {
            SetDefaultTheme(OffscreenMarkerTheme.CreatePreset(preset));
        }

        /// <summary>Sets the default theme for the shared overlay singleton (and applies immediately if active).</summary>
        public static void SetDefaultTheme(OffscreenMarkerTheme newTheme)
        {
            defaultTheme = newTheme != null
                ? newTheme.Clone()
                : OffscreenMarkerTheme.CreatePreset(OffscreenMarkerPreset.SciFiTactical);

            if (legacyGuidanceArrowOverride && !defaultTheme.GuidanceArrowSpriteOverride)
                defaultTheme.GuidanceArrowSpriteOverride = legacyGuidanceArrowOverride;

            if (host)
                host.ApplyTheme(defaultTheme);
        }

        /// <summary>Applies a ScriptableObject theme asset to the shared overlay singleton.</summary>
        public static void SetDefaultThemeAsset(OffscreenMarkerThemeAsset asset)
        {
            if (!asset) return;
            SetDefaultTheme(asset.BuildRuntimeTheme());
        }

        /// <summary>
        /// Convenience override to inject a project-authored guidance arrow sprite into the active theme.
        /// Pass <c>null</c> to restore the active preset's built-in SDF/pixel arrow.
        /// </summary>
        public static void SetGuidanceArrowSprite(Sprite arrowSprite)
        {
            legacyGuidanceArrowOverride = arrowSprite;
            if (defaultTheme != null)
                defaultTheme.GuidanceArrowSpriteOverride = arrowSprite;
            if (host && host.theme != null)
                host.theme.GuidanceArrowSpriteOverride = arrowSprite;
        }

        public static OffscreenMarkerOverlay EnsureInstance()
        {
            if (host) return host;
            if (!Application.isPlaying) return null;

            var go = new GameObject("ZE_OffscreenMarkerOverlay");
            DontDestroyOnLoad(go);
            host = go.AddComponent<OffscreenMarkerOverlay>();
            host.isSharedSingleton = true;
            host.configuredSortingOrder = defaultSortingOrder;
            host.CopyLayoutContextFrom(DefaultLayoutContext);
            host.InitializeInternal(defaultTheme, registerSceneCleanup: true);
            return host;
        }

        /// <summary>
        /// Creates a standalone overlay instance completely isolated from global singleton suppression &amp; layout defaults.
        /// </summary>
        public static OffscreenMarkerOverlay CreateStandalone(
            OffscreenMarkerTheme initialTheme = null,
            string objectName = "ZE_OffscreenMarkerOverlay_Standalone")
        {
            var go = new GameObject(objectName);
            var instance = go.AddComponent<OffscreenMarkerOverlay>();
            instance.isSharedSingleton = false;
            instance.InitializeInternal(
                initialTheme ?? OffscreenMarkerTheme.CreatePreset(OffscreenMarkerPreset.SciFiTactical),
                registerSceneCleanup: false);
            return instance;
        }

        public static void ClearVisibleMarkers()
        {
            if (!host) return;
            host.ClearFrameAndSlots();
        }

        public void ConfigureSideScrollerProjection(Vector2 referenceViewportPoint, float horizontalSnapHalfHeight = 0.035f)
        {
            layoutContext.ProjectionMode = OffscreenProjectionMode.ReferenceRay;
            layoutContext.ReferenceViewportPoint = referenceViewportPoint;
            layoutContext.HorizontalSnapHalfHeight = Mathf.Clamp(horizontalSnapHalfHeight, 0f, 0.2f);
        }

        public void SetSafeViewportRect(Rect safeViewportRect)
        {
            layoutContext.SafeViewportRect = safeViewportRect;
        }

        public void SetConstrainEdgeGlowToSafeArea(bool constrain)
        {
            layoutContext.ConstrainEdgeGlowToSafeArea = constrain;
        }

        public void SetSortingOrder(int sortingOrder)
        {
            configuredSortingOrder = sortingOrder;
            if (overlayCanvas)
                overlayCanvas.sortingOrder = sortingOrder;
        }

        public void SetReservedViewportRects(params Rect[] rects)
        {
            layoutContext.ReservedViewportRects.Clear();
            if (rects == null) return;
            for (int i = 0; i < rects.Length; i++)
                layoutContext.ReservedViewportRects.Add(rects[i]);
        }

        public void ApplyPreset(OffscreenMarkerPreset preset)
        {
            ApplyTheme(OffscreenMarkerTheme.CreatePreset(preset));
        }

        public void ApplyThemeAsset(OffscreenMarkerThemeAsset asset)
        {
            if (!asset) return;
            ApplyTheme(asset.BuildRuntimeTheme());
        }

        public void ApplyTheme(OffscreenMarkerTheme newTheme)
        {
            theme = newTheme != null
                ? newTheme.Clone()
                : OffscreenMarkerTheme.CreatePreset(OffscreenMarkerPreset.SciFiTactical);

            spriteLibrary?.PrewarmPreset(theme.Preset);
            RebuildSlotMaterialsIfTemplateChanged();
        }

        public void BeginFrame()
        {
            pendingRequests.Clear();
            pendingIndexByTargetId.Clear();
            nextSubmissionSequence = 0;
        }

        /// <summary>
        /// Submits a marker request with O(1) in-place <see cref="OffscreenMarkerRequest.TargetId"/> deduplication
        /// and priority-preserving overflow replacement (queue cap 2048 so dense on-screen crowds do not starve
        /// off-screen targets prior to visibility culling; hosts with &gt;2048 active entities should pre-filter).
        /// </summary>
        public void Submit(in OffscreenMarkerRequest request)
        {
            if (request.Alpha <= 0.001f) return;

            if (request.TargetId != 0 && pendingIndexByTargetId.TryGetValue(request.TargetId, out int existingIndex))
            {
                var existingReq = pendingRequests[existingIndex].Request;
                if (ShouldReplaceSameTarget(in request, in existingReq))
                {
                    pendingRequests[existingIndex] = new QueuedRequest
                    {
                        Request = request,
                        Sequence = pendingRequests[existingIndex].Sequence,
                    };
                }
                return;
            }

            var incoming = new QueuedRequest
            {
                Request = request,
                Sequence = nextSubmissionSequence++,
            };

            if (pendingRequests.Count < MaxQueuedRequests)
            {
                int addedIndex = pendingRequests.Count;
                pendingRequests.Add(incoming);
                if (request.TargetId != 0)
                    pendingIndexByTargetId[request.TargetId] = addedIndex;
                return;
            }

            // Capacity full: evict the strictly worst-ranked queued item under the exact final sort comparator
            // so admission is invariant to submission order.
            int worstIdx = 0;
            for (int i = 1; i < pendingRequests.Count; i++)
            {
                if (RequestSortComparison(pendingRequests[i], pendingRequests[worstIdx]) > 0)
                    worstIdx = i;
            }

            if (RequestSortComparison(incoming, pendingRequests[worstIdx]) < 0)
            {
                int evictedId = pendingRequests[worstIdx].Request.TargetId;
                if (evictedId != 0)
                    pendingIndexByTargetId.Remove(evictedId);
                pendingRequests[worstIdx] = incoming;
                if (request.TargetId != 0)
                    pendingIndexByTargetId[request.TargetId] = worstIdx;
            }
        }

        public void ClearFrameAndSlots()
        {
            pendingRequests.Clear();
            pendingIndexByTargetId.Clear();
            nextSubmissionSequence = 0;
            trackedStates.Clear();
            HideAllSlots();
        }

        public void ResetSmoothing()
        {
            trackedStates.Clear();
        }

        /// <summary>
        /// Projects all submitted requests in a single pass, resolves unified cross-category anti-overlap
        /// and HUD reserved rectangles, computes local-neighbor glow attenuation, and renders pooled UGUI slots.
        /// </summary>
        public void EndFrameAndRender(Camera targetCamera, bool suppressed = false)
        {
            EnsureInitialized();
            if (!overlayCanvas || !canvasRect) return;

            Func<bool> activePredicate = InstanceSuppressedPredicate ?? (isSharedSingleton ? globalSuppressedPredicate : null);
            bool shouldSuppress = suppressed || (activePredicate != null && activePredicate());
            if (shouldSuppress || !targetCamera)
            {
                bool wasEnabled = overlayCanvas.enabled;
                overlayCanvas.enabled = false;
                if (wasEnabled)
                    trackedStates.Clear();
                HideAllSlots();
                pendingRequests.Clear();
                pendingIndexByTargetId.Clear();
                nextSubmissionSequence = 0;
                return;
            }

            overlayCanvas.enabled = true;

            float dt = DeltaTimeProvider != null ? DeltaTimeProvider() : Time.unscaledDeltaTime;
            if (float.IsNaN(dt) || float.IsInfinity(dt) || dt < 0f) dt = 0f;
            dt = Mathf.Min(dt, 0.25f);
            overlayClockSeconds += dt;
            PruneStaleTrackedStates();

            if (isSharedSingleton && sharedContributors.Count > 0)
            {
                contributorInvocationScratch.Clear();
                contributorInvocationScratch.AddRange(sharedContributors);
                for (int i = 0; i < contributorInvocationScratch.Count; i++)
                {
                    try
                    {
                        contributorInvocationScratch[i]?.Invoke(this, targetCamera);
                    }
                    catch (Exception error)
                    {
                        Debug.LogException(error);
                    }
                }
                contributorInvocationScratch.Clear();
            }

            if (pendingRequests.Count == 0)
            {
                HideAllSlots();
                return;
            }

            // Alerts always sort before passive markers; within each tier, highest priority wins with deterministic TargetId and submission-order tie-break.
            pendingRequests.Sort(RequestSortComparison);

            Vector2 canvasSize = canvasRect.rect.size;
            if (canvasSize.x < 64f || canvasSize.y < 64f)
                canvasSize = new Vector2(ReferenceWidth, ReferenceHeight);

            preparedItems.Clear();
            frameCandidates.Clear();
            verticalCornerObstacles.Clear();
            verticalVisualCornerObstacles.Clear();
            visibleAlertCoords.Clear();
            for (int e = 0; e < edgeCandidateBuckets.Length; e++)
                edgeCandidateBuckets[e].Clear();

            int maxAlerts = Mathf.Clamp(theme.AlertProjection.MaxVisibleMarkers, 1, slots.Count);
            int maxGuidance = Mathf.Clamp(theme.GuidanceProjection.MaxVisibleMarkers, 1, slots.Count);
            int shownAlerts = 0;
            int shownGuidance = 0;

            OffscreenProjectionSettings effectiveGuidanceProj = ResolveProjectionSettings(theme.GuidanceProjection);
            OffscreenProjectionSettings effectiveAlertProj = ResolveProjectionSettings(theme.AlertProjection);
            Rect safeVp = layoutContext.SafeViewportRect;

            // Stage 1: Admission & projection (Alerts first; corner hysteresis preserves prior edge across corner creases).
            for (int i = 0; i < pendingRequests.Count && frameCandidates.Count < slots.Count; i++)
            {
                var queued = pendingRequests[i];
                var req = queued.Request;
                bool isAlert = OffscreenMarkerProjector.IsAlertKind(req.Kind);
                if (isAlert && shownAlerts >= maxAlerts) continue;
                if (!isAlert && shownGuidance >= maxGuidance) continue;

                TrackedMarkerState priorState = default;
                bool hasPriorState = req.TargetId != 0
                    && trackedStates.TryGetValue(req.TargetId, out priorState)
                    && (overlayClockSeconds - priorState.LastSeenClock) <= TrackedStateExpirySeconds;

                OffscreenProjectionSettings projSettings = isAlert ? effectiveAlertProj : effectiveGuidanceProj;
                Vector3 vp3 = targetCamera.WorldToViewportPoint(req.WorldPosition);
                if (float.IsNaN(vp3.x) || float.IsInfinity(vp3.x)
                    || float.IsNaN(vp3.y) || float.IsInfinity(vp3.y)
                    || float.IsNaN(vp3.z) || float.IsInfinity(vp3.z))
                {
                    continue;
                }

                bool isBehindCamera = !targetCamera.orthographic && vp3.z < 0f;
                if (!OffscreenMarkerProjector.TryProjectCore(
                    new Vector2(vp3.x, vp3.y),
                    isBehindCamera,
                    canvasSize,
                    in projSettings,
                    out var proj,
                    req.IgnoreViewportOnScreenTest,
                    safeVp,
                    hasPriorState,
                    hasPriorState ? priorState.Edge : OffscreenEdge.Right))
                {
                    continue;
                }

                float entryFade = theme.EnableScreenEntryFade ? proj.EdgeFade : 1f;
                float effectiveAlpha = req.Alpha * entryFade;
                if (effectiveAlpha <= 0.005f)
                    continue;

                float distanceScale = theme.EnableDistanceScale
                    ? OffscreenMarkerProjector.ComputeDistanceScale(req.DistanceNormalized, theme.MinDistanceScale, theme.MaxDistanceScale)
                    : 1f;
                float baseScale = req.ScaleMultiplier * distanceScale;
                float urgencyScale = isAlert ? Mathf.Lerp(1.0f, 1.12f, req.Urgency) : 1f;
                float livePopScale = 1f;
                if (isAlert && req.TargetId != 0)
                {
                    float popProgress;
                    if (!hasPriorState || !priorState.WasAlert)
                    {
                        popProgress = 0f;
                    }
                    else
                    {
                        float popAge = Mathf.Min(UpgradePopDurationSeconds, priorState.UpgradePopAge + dt);
                        popProgress = Mathf.Clamp01(popAge / UpgradePopDurationSeconds);
                    }
                    livePopScale = Mathf.Lerp(1.26f, 1.0f, 1f - Mathf.Pow(1f - popProgress, 3f));
                }

                // Use steady-state scale (+3.5px visual margin) and actual live pop radius (without inflating
                // steady-state 1x alerts beyond their 26px HUD floor) so transient 110ms pops never penetrate HUDs
                // or corner icons and steady-state alerts never trigger spurious full-edge HUD coverage.
                float steadyArrowRadiusPx = theme.ResolveArrowSize(req.Kind) * 0.5f * baseScale * urgencyScale;
                float liveArrowRadiusPx = steadyArrowRadiusPx * livePopScale;

                bool hasIcon = !isAlert && req.Icon != null;
                float iconInwardOffsetPx = hasIcon ? theme.ResolveIconInwardOffsetPx(req.Kind) * baseScale : 0f;
                float iconVisualDiameter = theme.ShowIconFrame
                    ? Mathf.Max(theme.IconFrameSizePx, theme.IconSizePx)
                    : theme.IconSizePx;
                float iconRadiusPx = hasIcon ? iconVisualDiameter * 0.5f * baseScale : 0f;

                float minAlongFloor = isAlert ? 26f : (hasIcon ? 34f : 22f);
                float alongClearance = Mathf.Max(minAlongFloor, Mathf.Max(Mathf.Max(steadyArrowRadiusPx, iconRadiusPx) + 3.5f, liveArrowRadiusPx));
                float outwardClearance = Mathf.Max(isAlert ? 26f : 22f, Mathf.Max(steadyArrowRadiusPx + 3.5f, liveArrowRadiusPx));
                float inwardClearance = hasIcon
                    ? Mathf.Max(alongClearance, iconInwardOffsetPx + iconRadiusPx + 3.5f)
                    : outwardClearance;
                float effectiveSpacing = Mathf.Max(
                    projSettings.SeparationSpacingPx,
                    2f * Mathf.Max(liveArrowRadiusPx, iconRadiusPx) + 8f);

                bool hasPriorSameEdge = hasPriorState && priorState.Edge == proj.Edge;
                bool verticalEdge = proj.Edge == OffscreenEdge.Left || proj.Edge == OffscreenEdge.Right;

                int candidateIndex = frameCandidates.Count;
                frameCandidates.Add(new FrameCandidate
                {
                    Request = req,
                    SubmissionSequence = queued.Sequence,
                    Projection = proj,
                    EffectiveAlpha = effectiveAlpha,
                    EdgeMarginPx = projSettings.EdgeMarginPx,
                    SpacingPx = effectiveSpacing,
                    HudClearancePx = alongClearance,
                    HudInwardClearancePx = inwardClearance,
                    HudOutwardClearancePx = outwardClearance,
                    ArrowRadiusPx = liveArrowRadiusPx,
                    IconInwardOffsetPx = iconInwardOffsetPx,
                    IconRadiusPx = iconRadiusPx,
                    Weight = ResolveLayoutWeight(req.Kind),
                    IsAlert = isAlert,
                    HasPriorSameEdge = hasPriorSameEdge,
                    PriorOrderRank = hasPriorSameEdge ? priorState.OrderRank : 0,
                    PriorTargetCoord = hasPriorSameEdge
                        ? (verticalEdge ? priorState.TargetPosition.y : priorState.TargetPosition.x)
                        : 0f,
                });

                edgeCandidateBuckets[(int)proj.Edge].Add(candidateIndex);
                if (isAlert) shownAlerts++;
                else shownGuidance++;
            }

            // Stage 2: Joint order-preserving weighted PAVA layout per edge (Left/Right first, then Top/Bottom yield at corners).
            SolveEdgeBucket(OffscreenEdge.Left, canvasSize, safeVp, cornerObstacles: null, recordVerticalObstacles: true);
            SolveEdgeBucket(OffscreenEdge.Right, canvasSize, safeVp, cornerObstacles: null, recordVerticalObstacles: true);
            SolveEdgeBucket(OffscreenEdge.Bottom, canvasSize, safeVp, cornerObstacles: verticalCornerObstacles, recordVerticalObstacles: false);
            SolveEdgeBucket(OffscreenEdge.Top, canvasSize, safeVp, cornerObstacles: verticalCornerObstacles, recordVerticalObstacles: false);

            // Stage 3a: Per-marker convex-segment visual damping with strict safe-area clamping (reads prior states).
            for (int i = 0; i < frameCandidates.Count; i++)
            {
                var cand = frameCandidates[i];
                var req = cand.Request;
                var proj = cand.Projection;

                ComputeRawSmoothedState(
                    req.TargetId,
                    cand.IsAlert,
                    req.Urgency,
                    proj.Edge,
                    cand.ResolvedPosition,
                    cand.EdgeMarginPx,
                    cand.SegmentMinCoord,
                    cand.SegmentMaxCoord,
                    proj.PointerAngleDegrees,
                    canvasSize,
                    safeVp,
                    dt,
                    out cand.SmoothedPosition,
                    out cand.SmoothedAngle,
                    out cand.WavePhase,
                    out cand.UpgradePopProgress,
                    out cand.NextUpgradePopAge);

                frameCandidates[i] = cand;
            }

            // Stage 3b: Joint co-edge + cross-edge visual constraint projection onto Stage 2's order, HUD-free segments,
            // spacings, and live rendered vertical-edge corner footprints. Monotone fixpoint loop peels ONLY active
            // tightest conflicting vertical marker(s) first, escalating to the implicated vertical edge only when
            // co-edge vertical coupling prevents an already-tried marker from reaching Stage 2, and always consuming
            // newly exposed secondary conflicts until every edge is jointly feasible.
            ConstrainSingleVerticalVisualBucket(OffscreenEdge.Left);
            ConstrainSingleVerticalVisualBucket(OffscreenEdge.Right);
            RebuildVerticalVisualObstacleList();

            bool bottomConflict = !TryConstrainHorizontalVisualBucket(OffscreenEdge.Bottom, canvasSize, safeVp, verticalVisualCornerObstacles, out uint bottomConflictMask);
            bool topConflict = !TryConstrainHorizontalVisualBucket(OffscreenEdge.Top, canvasSize, safeVp, verticalVisualCornerObstacles, out uint topConflictMask);

            uint snappedVerticalCandidateMask = 0u;
            bool snappedLeftEdge = false;
            bool snappedRightEdge = false;
            const int MaxFixpointIterations = PoolCapacity + 4;
            for (int iter = 0; iter < MaxFixpointIterations && (bottomConflict || topConflict); iter++)
            {
                uint conflictMask = (bottomConflict ? bottomConflictMask : 0u) | (topConflict ? topConflictMask : 0u);
                if (conflictMask == 0u)
                    break;

                bool progressed = SnapNewLaggingVerticalMaskToStage2(
                    conflictMask,
                    ref snappedVerticalCandidateMask,
                    out bool stepLeft,
                    out bool stepRight);

                if (!progressed)
                {
                    bool snapLeftNow = stepLeft && !snappedLeftEdge;
                    bool snapRightNow = stepRight && !snappedRightEdge;
                    if (!snapLeftNow && !snapRightNow)
                        break;

                    snappedLeftEdge |= snapLeftNow;
                    snappedRightEdge |= snapRightNow;
                    progressed = SnapLaggingVerticalEdgesToStage2(snapLeftNow, snapRightNow);
                    stepLeft = snapLeftNow;
                    stepRight = snapRightNow;
                    if (!progressed)
                        break;
                }

                if (stepLeft) ConstrainSingleVerticalVisualBucket(OffscreenEdge.Left);
                if (stepRight) ConstrainSingleVerticalVisualBucket(OffscreenEdge.Right);
                RebuildVerticalVisualObstacleList();
                bottomConflict = !TryConstrainHorizontalVisualBucket(OffscreenEdge.Bottom, canvasSize, safeVp, verticalVisualCornerObstacles, out bottomConflictMask);
                topConflict = !TryConstrainHorizontalVisualBucket(OffscreenEdge.Top, canvasSize, safeVp, verticalVisualCornerObstacles, out topConflictMask);
            }

            if (bottomConflict)
                SnapEdgeBucketToStage2(OffscreenEdge.Bottom);
            if (topConflict)
                SnapEdgeBucketToStage2(OffscreenEdge.Top);

            if (bottomConflict || topConflict)
            {
                EnsureVerticalClearsStage2HorizontalFallbacks(
                    bottomConflict,
                    topConflict,
                    canvasSize,
                    safeVp,
                    ref snappedVerticalCandidateMask,
                    ref snappedLeftEdge,
                    ref snappedRightEdge);
            }

            // Stage 3c: Commit bounded tracked states (keeping Stage 2 TargetPosition/OrderRank pure) & prepare render items.
            int newTrackedIds = 0;
            for (int i = 0; i < frameCandidates.Count; i++)
            {
                int id = frameCandidates[i].Request.TargetId;
                if (id != 0 && !trackedStates.ContainsKey(id))
                    newTrackedIds++;
            }
            EnsureTrackedStateBudget(newTrackedIds);
            for (int i = 0; i < frameCandidates.Count; i++)
            {
                var cand = frameCandidates[i];
                var req = cand.Request;
                var proj = cand.Projection;

                if (req.TargetId != 0)
                {
                    trackedStates[req.TargetId] = new TrackedMarkerState
                    {
                        Position = cand.SmoothedPosition,
                        TargetPosition = cand.ResolvedPosition,
                        AngleDegrees = cand.SmoothedAngle,
                        Edge = proj.Edge,
                        OrderRank = cand.AssignedOrderRank,
                        LastSeenClock = overlayClockSeconds,
                        WavePhase = cand.WavePhase,
                        WasAlert = cand.IsAlert,
                        UpgradePopAge = cand.NextUpgradePopAge,
                    };
                }

                float focusFactor = Mathf.Lerp(1f, 1f - theme.EdgeGlowUrgencyTighten, req.Urgency);
                float arcLengthPx = theme.EdgeGlowLengthPx * focusFactor * req.ScaleMultiplier;

                if (cand.IsAlert)
                    visibleAlertCoords.Add((cand.SmoothedPosition, proj.Edge));

                preparedItems.Add(new PreparedRenderItem
                {
                    Request = req,
                    Edge = proj.Edge,
                    Position = cand.SmoothedPosition,
                    AngleDegrees = cand.SmoothedAngle,
                    InwardNormal = proj.InwardNormal,
                    EffectiveAlpha = cand.EffectiveAlpha,
                    WavePhase = cand.WavePhase,
                    UpgradePopProgress = cand.UpgradePopProgress,
                    ArcLengthPx = arcLengthPx,
                    IsAlert = cand.IsAlert,
                });
            }

            // Render pass: compute exact local-neighbor glow attenuation strictly across actually visible alerts.
            for (int i = 0; i < preparedItems.Count; i++)
            {
                var item = preparedItems[i];
                float localAttenuation = item.IsAlert
                    ? OffscreenMarkerProjector.ComputeLocalOverlapAttenuation(
                        item.Position,
                        item.Edge,
                        item.ArcLengthPx,
                        visibleAlertCoords)
                    : 1f;

                RenderSlot(slots[i], in item, localAttenuation, canvasSize);
            }

            for (int i = preparedItems.Count; i < slots.Count; i++)
                SetSlotVisible(slots[i], false);

            visibleCount = preparedItems.Count;
            visibleAlertCount = shownAlerts;
            visibleGuidanceCount = shownGuidance;
        }

        private OffscreenProjectionSettings ResolveProjectionSettings(OffscreenProjectionSettings themeSettings)
        {
            if (layoutContext.ProjectionMode == OffscreenProjectionMode.ReferenceRay)
            {
                themeSettings.ProjectionMode = OffscreenProjectionMode.ReferenceRay;
                themeSettings.ReferenceViewportPoint = layoutContext.ReferenceViewportPoint;
                themeSettings.HorizontalSnapHalfHeight = layoutContext.HorizontalSnapHalfHeight;
            }
            return themeSettings;
        }

        private void SolveEdgeBucket(
            OffscreenEdge edge,
            Vector2 canvasSize,
            Rect safeVp,
            IReadOnlyList<OffscreenCornerObstacle> cornerObstacles,
            bool recordVerticalObstacles)
        {
            List<int> bucket = edgeCandidateBuckets[(int)edge];
            int count = bucket.Count;
            if (count == 0) return;

            bool verticalEdge = edge == OffscreenEdge.Left || edge == OffscreenEdge.Right;
            Span<OffscreenEdgeLayoutEntry> span = edgeLayoutScratch.AsSpan(0, count);

            for (int i = 0; i < count; i++)
            {
                var cand = frameCandidates[bucket[i]];
                Vector2 rawPos = cand.Projection.CanvasPosition;
                span[i] = new OffscreenEdgeLayoutEntry
                {
                    TargetId = cand.Request.TargetId,
                    SubmissionSequence = cand.SubmissionSequence,
                    FixedCoord = verticalEdge ? rawPos.x : rawPos.y,
                    DesiredCoord = verticalEdge ? rawPos.y : rawPos.x,
                    EdgeMarginPx = cand.EdgeMarginPx,
                    SpacingPx = cand.SpacingPx,
                    HudClearancePx = cand.HudClearancePx,
                    HudInwardClearancePx = cand.HudInwardClearancePx,
                    HudOutwardClearancePx = cand.HudOutwardClearancePx,
                    ArrowRadiusPx = cand.ArrowRadiusPx,
                    IconInwardOffsetPx = cand.IconInwardOffsetPx,
                    IconRadiusPx = cand.IconRadiusPx,
                    Weight = cand.Weight,
                    HasPriorSameEdge = cand.HasPriorSameEdge,
                    PriorOrderRank = cand.PriorOrderRank,
                    PriorTargetCoord = cand.PriorTargetCoord,
                };
            }

            OffscreenMarkerProjector.ResolveCoEdgeLayoutWithFootprints(
                edge,
                canvasSize,
                safeVp,
                layoutContext.ReservedViewportRects,
                span,
                cornerObstacles);

            for (int i = 0; i < count; i++)
            {
                int frameIdx = bucket[i];
                var cand = frameCandidates[frameIdx];
                cand.ResolvedPosition = span[i].ResolvedPosition;
                cand.AssignedOrderRank = span[i].AssignedOrderRank;
                cand.SegmentMinCoord = span[i].SegmentMinCoord;
                cand.SegmentMaxCoord = span[i].SegmentMaxCoord;
                frameCandidates[frameIdx] = cand;

                if (recordVerticalObstacles)
                {
                    verticalCornerObstacles.Add(new OffscreenCornerObstacle(
                        cand.ResolvedPosition,
                        cand.Projection.InwardNormal,
                        cand.SpacingPx,
                        cand.ArrowRadiusPx,
                        cand.IconInwardOffsetPx,
                        cand.IconRadiusPx));
                }
            }
        }

        private static bool ShouldReplaceSameTarget(in OffscreenMarkerRequest incoming, in OffscreenMarkerRequest existing)
        {
            bool incomingAlert = OffscreenMarkerProjector.IsAlertKind(incoming.Kind);
            bool existingAlert = OffscreenMarkerProjector.IsAlertKind(existing.Kind);
            if (incomingAlert != existingAlert)
                return incomingAlert;
            if (incoming.Priority != existing.Priority)
                return incoming.Priority > existing.Priority;
            float incomingWeight = ResolveLayoutWeight(incoming.Kind);
            float existingWeight = ResolveLayoutWeight(existing.Kind);
            if (incomingWeight != existingWeight)
                return incomingWeight > existingWeight;
            return true;
        }

        private static float ResolveLayoutWeight(OffscreenMarkerKind kind)
            => kind switch
            {
                OffscreenMarkerKind.AlertUnparryable => 10000f,
                OffscreenMarkerKind.AlertRanged => 8000f,
                OffscreenMarkerKind.AlertParryable => 6000f,
                OffscreenMarkerKind.TeammateDowned => 1500f,
                OffscreenMarkerKind.Teammate => 40f,
                OffscreenMarkerKind.Door => 10f,
                OffscreenMarkerKind.Guidance => 10f,
                _ => 1f,
            };

        private void ComputeRawSmoothedState(
            int targetId,
            bool isAlert,
            float urgency,
            OffscreenEdge edge,
            Vector2 targetPos,
            float edgeMarginPx,
            float segmentMinCoord,
            float segmentMaxCoord,
            float targetAngle,
            Vector2 canvasSize,
            Rect safeVp,
            float dt,
            out Vector2 smoothedPos,
            out float smoothedAngle,
            out float wavePhase,
            out float upgradePopProgress,
            out float nextUpgradePopAge)
        {
            float waveFreq = theme.EdgeGlowWaveSpeed * Mathf.Lerp(1.0f, 1.85f, urgency);

            if (targetId == 0)
            {
                smoothedPos = targetPos;
                smoothedAngle = targetAngle;
                wavePhase = overlayClockSeconds * waveFreq;
                upgradePopProgress = 1f;
                nextUpgradePopAge = UpgradePopDurationSeconds;
                return;
            }

            if (trackedStates.TryGetValue(targetId, out var prev)
                && (overlayClockSeconds - prev.LastSeenClock) <= TrackedStateExpirySeconds)
            {
                bool sameEdge = prev.Edge == edge;
                bool verticalEdge = edge == OffscreenEdge.Left || edge == OffscreenEdge.Right;
                float prevAxis = verticalEdge ? prev.Position.y : prev.Position.x;
                bool inSameConvexSegment = sameEdge
                    && prevAxis >= segmentMinCoord - 0.5f
                    && prevAxis <= segmentMaxCoord + 0.5f;

                float angLerp = sameEdge && theme.AngleSmoothTime > 0.0001f && dt > 0f
                    ? 1f - Mathf.Exp(-dt / theme.AngleSmoothTime)
                    : 1f;
                smoothedAngle = sameEdge ? Mathf.LerpAngle(prev.AngleDegrees, targetAngle, angLerp) : targetAngle;

                if (inSameConvexSegment && theme.PositionSmoothTime > 0.0001f && dt > 0f)
                {
                    float posLerp = 1f - Mathf.Exp(-dt / theme.PositionSmoothTime);
                    smoothedPos = Vector2.Lerp(prev.Position, targetPos, posLerp);

                    // Enforce safe-area bounds on BOTH axes so dynamic SetSafeViewportRect changes never render out of bounds.
                    OffscreenMarkerProjector.ComputeEdgeBounds(
                        canvasSize,
                        edgeMarginPx,
                        safeVp,
                        out _,
                        out _,
                        out float minX,
                        out float maxX,
                        out float minY,
                        out float maxY);

                    // Lock the perpendicular rail coordinate directly to the current Stage 2 edge rail so dynamic
                    // safe-area inset or margin changes never drift into HUD rects computed at targetPos's fixed axis.
                    if (verticalEdge) smoothedPos.x = targetPos.x;
                    else smoothedPos.y = targetPos.y;

                    smoothedPos.x = Mathf.Clamp(smoothedPos.x, minX, maxX);
                    smoothedPos.y = Mathf.Clamp(smoothedPos.y, minY, maxY);

                    if (verticalEdge)
                        smoothedPos.y = Mathf.Clamp(smoothedPos.y, segmentMinCoord, segmentMaxCoord);
                    else
                        smoothedPos.x = Mathf.Clamp(smoothedPos.x, segmentMinCoord, segmentMaxCoord);
                }
                else
                {
                    // Edge changed or target crossed a disconnected HUD obstacle: snap into the new convex segment
                    // so smoothing never drags across a HUD rect or deadlocks against its old boundary.
                    smoothedPos = targetPos;
                }

                // Trigger crisp 110ms upgrade pop when the exact same target promotes from passive to alert.
                float popAge = prev.UpgradePopAge;
                if (isAlert && !prev.WasAlert)
                    popAge = 0f;
                else if (isAlert)
                    popAge = Mathf.Min(UpgradePopDurationSeconds, popAge + dt);
                else
                    popAge = UpgradePopDurationSeconds;

                wavePhase = isAlert ? prev.WavePhase + dt * waveFreq : 0f;
                upgradePopProgress = isAlert ? Mathf.Clamp01(popAge / UpgradePopDurationSeconds) : 1f;
                nextUpgradePopAge = popAge;
                return;
            }

            smoothedPos = targetPos;
            smoothedAngle = targetAngle;
            wavePhase = 0f;
            upgradePopProgress = isAlert ? 0f : 1f;
            nextUpgradePopAge = isAlert ? 0f : UpgradePopDurationSeconds;
        }

        private void ConstrainSingleVerticalVisualBucket(OffscreenEdge edge)
        {
            List<int> bucket = edgeCandidateBuckets[(int)edge];
            int count = bucket.Count;
            if (count == 0) return;

            PopulateVisualOrderScratch(bucket, count);

            if (count == 1)
            {
                int frameIdx = visualOrderScratch[0];
                var cand = frameCandidates[frameIdx];
                cand.SmoothedPosition.y = Mathf.Clamp(cand.SmoothedPosition.y, cand.SegmentMinCoord, cand.SegmentMaxCoord);
                frameCandidates[frameIdx] = cand;
            }
            else
            {
                for (int k = 0; k < count; k++)
                {
                    var cand = frameCandidates[visualOrderScratch[k]];
                    visualRawAxisScratch[k] = cand.SmoothedPosition.y;
                    visualWeightScratch[k] = cand.Weight;
                    visualSpacingScratch[k] = cand.SpacingPx;
                    visualSegMinScratch[k] = cand.SegmentMinCoord;
                    visualSegMaxScratch[k] = cand.SegmentMaxCoord;
                }

                OffscreenMarkerProjector.ConstrainVisualPositionsAlongEdge(
                    visualRawAxisScratch.AsSpan(0, count),
                    visualWeightScratch.AsSpan(0, count),
                    visualSpacingScratch.AsSpan(0, count),
                    visualSegMinScratch.AsSpan(0, count),
                    visualSegMaxScratch.AsSpan(0, count),
                    visualOutAxisScratch.AsSpan(0, count));

                for (int k = 0; k < count; k++)
                {
                    int frameIdx = visualOrderScratch[k];
                    var cand = frameCandidates[frameIdx];
                    cand.SmoothedPosition.y = visualOutAxisScratch[k];
                    frameCandidates[frameIdx] = cand;
                }
            }
        }

        private void RebuildVerticalVisualObstacleList()
        {
            verticalVisualCornerObstacles.Clear();
            verticalVisualObstacleCandidateIndices.Clear();
            AppendVerticalVisualObstacles(OffscreenEdge.Left);
            AppendVerticalVisualObstacles(OffscreenEdge.Right);
        }

        private void AppendVerticalVisualObstacles(OffscreenEdge edge)
        {
            List<int> bucket = edgeCandidateBuckets[(int)edge];
            int count = bucket.Count;
            if (count == 0) return;

            PopulateVisualOrderScratch(bucket, count);
            for (int k = 0; k < count; k++)
            {
                int frameIdx = visualOrderScratch[k];
                var cand = frameCandidates[frameIdx];
                verticalVisualCornerObstacles.Add(new OffscreenCornerObstacle(
                    cand.SmoothedPosition,
                    cand.Projection.InwardNormal,
                    cand.SpacingPx,
                    cand.ArrowRadiusPx,
                    cand.IconInwardOffsetPx,
                    cand.IconRadiusPx));
                verticalVisualObstacleCandidateIndices.Add(frameIdx);
            }
        }

        private bool TryConstrainHorizontalVisualBucket(
            OffscreenEdge edge,
            Vector2 canvasSize,
            Rect safeVp,
            IReadOnlyList<OffscreenCornerObstacle> cornerObstacles,
            out uint conflictObstacleMask)
        {
            conflictObstacleMask = 0u;
            List<int> bucket = edgeCandidateBuckets[(int)edge];
            int count = bucket.Count;
            if (count == 0) return true;

            PopulateVisualOrderScratch(bucket, count);

            bool hasCornerObstacles = cornerObstacles != null && cornerObstacles.Count > 0;
            bool boundConflict = false;
            float stage2Deficit = 0f;

            for (int k = 0; k < count; k++)
            {
                var cand = frameCandidates[visualOrderScratch[k]];
                visualRawAxisScratch[k] = cand.SmoothedPosition.x;
                visualWeightScratch[k] = cand.Weight;
                visualSpacingScratch[k] = cand.SpacingPx;
                visualLowTouchMaskScratch[k] = 0u;
                visualHighTouchMaskScratch[k] = 0u;

                if (k > 0)
                {
                    var prevCand = frameCandidates[visualOrderScratch[k - 1]];
                    float nomGap = 0.5f * (Mathf.Max(0f, prevCand.SpacingPx) + Mathf.Max(0f, cand.SpacingPx));
                    float stage2Gap = cand.ResolvedPosition.x - prevCand.ResolvedPosition.x;
                    if (nomGap - stage2Gap > 0f)
                        stage2Deficit += nomGap - stage2Gap;
                }

                float segLo = cand.SegmentMinCoord;
                float segHi = cand.SegmentMaxCoord;
                if (hasCornerObstacles)
                {
                    OffscreenMarkerProjector.ComputeEdgeBounds(
                        canvasSize,
                        cand.EdgeMarginPx,
                        safeVp,
                        out _,
                        out _,
                        out float minX,
                        out float maxX,
                        out _,
                        out _);
                    float midC = 0.5f * (minX + maxX);
                    float fixedCoord = cand.SmoothedPosition.y;
                    float obsLo = segLo;
                    float obsHi = segHi;
                    OffscreenMarkerProjector.ApplyCornerObstacleYieldWithMasks(
                        edge,
                        fixedCoord,
                        cand.SpacingPx,
                        cand.ArrowRadiusPx,
                        cand.IconInwardOffsetPx,
                        cand.IconRadiusPx,
                        midC,
                        cornerObstacles,
                        ref obsLo,
                        ref obsHi,
                        out uint lowMask,
                        out uint highMask);
                    visualLowTouchMaskScratch[k] = lowMask;
                    visualHighTouchMaskScratch[k] = highMask;
                    if (obsLo > obsHi + 0.01f)
                    {
                        boundConflict = true;
                        conflictObstacleMask |= lowMask | highMask;
                        float mid = Mathf.Clamp(0.5f * (obsLo + obsHi), cand.SegmentMinCoord, cand.SegmentMaxCoord);
                        segLo = mid;
                        segHi = mid;
                    }
                    else
                    {
                        segLo = obsLo;
                        segHi = Mathf.Max(obsLo, obsHi);
                    }
                }

                visualSegMinScratch[k] = segLo;
                visualSegMaxScratch[k] = segHi;
            }

            if (boundConflict)
                return false;

            if (count >= 2)
            {
                bool chainConflict = false;
                float runningMaxL = float.NegativeInfinity;
                for (int k = 0; k < count; k++)
                {
                    if (visualSegMaxScratch[k] < runningMaxL - 0.01f)
                    {
                        chainConflict = true;
                        conflictObstacleMask |= visualHighTouchMaskScratch[k];
                        for (int a = 0; a < k; a++)
                        {
                            if (visualSegMinScratch[a] > visualSegMaxScratch[k] + 0.01f)
                                conflictObstacleMask |= visualLowTouchMaskScratch[a];
                        }
                    }
                    if (visualSegMinScratch[k] > runningMaxL)
                        runningMaxL = visualSegMinScratch[k];
                }
                if (chainConflict)
                    return false;
            }

            if (count == 1)
            {
                int frameIdx = visualOrderScratch[0];
                var cand = frameCandidates[frameIdx];
                cand.SmoothedPosition.x = Mathf.Clamp(visualRawAxisScratch[0], visualSegMinScratch[0], visualSegMaxScratch[0]);
                frameCandidates[frameIdx] = cand;
                return true;
            }

            OffscreenMarkerProjector.ConstrainVisualPositionsAlongEdge(
                visualRawAxisScratch.AsSpan(0, count),
                visualWeightScratch.AsSpan(0, count),
                visualSpacingScratch.AsSpan(0, count),
                visualSegMinScratch.AsSpan(0, count),
                visualSegMaxScratch.AsSpan(0, count),
                visualOutAxisScratch.AsSpan(0, count));

            float stage3Deficit = 0f;
            for (int k = 1; k < count; k++)
            {
                float nomGap = 0.5f * (Mathf.Max(0f, visualSpacingScratch[k - 1]) + Mathf.Max(0f, visualSpacingScratch[k]));
                float gap = visualOutAxisScratch[k] - visualOutAxisScratch[k - 1];
                if (nomGap - gap > 0f)
                    stage3Deficit += nomGap - gap;
            }

            if (stage3Deficit > stage2Deficit + 0.05f)
            {
                // Attribute compression strictly to sub-spans (a..b) whose available span shrank below nominal spacing
                // due to Stage 3b corner obstacles, never blaming an unrelated vertical edge on another HUD segment.
                for (int a = 0; a < count; a++)
                {
                    var candA = frameCandidates[visualOrderScratch[a]];
                    float neededSpan = 0f;
                    for (int b = a + 1; b < count; b++)
                    {
                        neededSpan += 0.5f * (Mathf.Max(0f, visualSpacingScratch[b - 1]) + Mathf.Max(0f, visualSpacingScratch[b]));
                        var candB = frameCandidates[visualOrderScratch[b]];
                        float s3Avail = visualSegMaxScratch[b] - visualSegMinScratch[a];
                        float s2Avail = candB.SegmentMaxCoord - candA.SegmentMinCoord;
                        if (s3Avail < neededSpan - 0.05f && s3Avail < s2Avail - 0.05f)
                        {
                            if (visualSegMinScratch[a] > candA.SegmentMinCoord + 0.01f)
                                conflictObstacleMask |= visualLowTouchMaskScratch[a];
                            if (visualSegMaxScratch[b] < candB.SegmentMaxCoord - 0.01f)
                                conflictObstacleMask |= visualHighTouchMaskScratch[b];
                        }
                    }
                }

                if (conflictObstacleMask == 0u)
                {
                    for (int k = 1; k < count; k++)
                    {
                        float nomGap = 0.5f * (Mathf.Max(0f, visualSpacingScratch[k - 1]) + Mathf.Max(0f, visualSpacingScratch[k]));
                        float s3Gap = visualOutAxisScratch[k] - visualOutAxisScratch[k - 1];
                        float s2Gap = frameCandidates[visualOrderScratch[k]].ResolvedPosition.x
                            - frameCandidates[visualOrderScratch[k - 1]].ResolvedPosition.x;
                        if (s3Gap < nomGap - 0.05f && s3Gap < s2Gap - 0.05f)
                            conflictObstacleMask |= visualLowTouchMaskScratch[k - 1] | visualHighTouchMaskScratch[k];
                    }
                }

                return false;
            }

            for (int k = 0; k < count; k++)
            {
                int frameIdx = visualOrderScratch[k];
                var cand = frameCandidates[frameIdx];
                cand.SmoothedPosition.x = visualOutAxisScratch[k];
                frameCandidates[frameIdx] = cand;
            }

            return true;
        }

        private static bool ExactPositionEqual(Vector2 a, Vector2 b) => a.x == b.x && a.y == b.y;

        private bool SnapNewLaggingVerticalMaskToStage2(
            uint conflictMask,
            ref uint snappedCandidateMask,
            out bool touchedLeft,
            out bool touchedRight)
        {
            return SnapNewLaggingMaskFromListToStage2(
                conflictMask,
                verticalVisualObstacleCandidateIndices,
                ref snappedCandidateMask,
                out touchedLeft,
                out touchedRight);
        }

        private bool SnapNewLaggingMaskFromListToStage2(
            uint conflictMask,
            List<int> obstacleCandidateIndices,
            ref uint snappedCandidateMask,
            out bool touchedLeft,
            out bool touchedRight)
        {
            touchedLeft = false;
            touchedRight = false;
            if (conflictMask == 0u) return false;

            bool snappedAny = false;
            int obsCount = obstacleCandidateIndices.Count;
            for (int c = 0; c < obsCount && c < 32; c++)
            {
                if ((conflictMask & (1u << c)) == 0u) continue;
                int frameIdx = obstacleCandidateIndices[c];
                var cand = frameCandidates[frameIdx];
                // Use exact IEEE-754 component equality (no 0.05px blind spot): even sub-pixel damping residuals
                // can straddle a discrete AABB box boundary and mask a secondary conflict if skipped.
                if (ExactPositionEqual(cand.SmoothedPosition, cand.ResolvedPosition))
                    continue;

                if (cand.Projection.Edge == OffscreenEdge.Left) touchedLeft = true;
                else if (cand.Projection.Edge == OffscreenEdge.Right) touchedRight = true;

                uint candBit = frameIdx < 32 ? (1u << frameIdx) : 0u;
                if (candBit != 0u && (snappedCandidateMask & candBit) != 0u)
                    continue;

                cand.SmoothedPosition = cand.ResolvedPosition;
                frameCandidates[frameIdx] = cand;
                snappedCandidateMask |= candBit;
                snappedAny = true;
            }
            return snappedAny;
        }

        private void EnsureVerticalClearsStage2HorizontalFallbacks(
            bool checkBottom,
            bool checkTop,
            Vector2 canvasSize,
            Rect safeVp,
            ref uint snappedVerticalCandidateMask,
            ref bool snappedLeftEdge,
            ref bool snappedRightEdge)
        {
            const int MaxFallbackPasses = PoolCapacity + 4;
            for (int pass = 0; pass < MaxFallbackPasses; pass++)
            {
                // Evaluate ONLY vertical obstacles that still differ from their Stage 2 target so an already-settled
                // Stage 2 obstacle can never mask a lagging obstacle during final joint fallback verification.
                laggingVerticalObstaclesScratch.Clear();
                laggingVerticalCandidateIndicesScratch.Clear();
                for (int c = 0; c < verticalVisualCornerObstacles.Count; c++)
                {
                    int frameIdx = verticalVisualObstacleCandidateIndices[c];
                    var cand = frameCandidates[frameIdx];
                    if (ExactPositionEqual(cand.SmoothedPosition, cand.ResolvedPosition))
                        continue;
                    laggingVerticalObstaclesScratch.Add(verticalVisualCornerObstacles[c]);
                    laggingVerticalCandidateIndicesScratch.Add(frameIdx);
                }

                if (laggingVerticalObstaclesScratch.Count == 0)
                    return;

                uint violMask = 0u;
                if (checkBottom)
                    violMask |= CollectVerticalViolationsAgainstStage2Horizontal(OffscreenEdge.Bottom, canvasSize, safeVp, laggingVerticalObstaclesScratch);
                if (checkTop)
                    violMask |= CollectVerticalViolationsAgainstStage2Horizontal(OffscreenEdge.Top, canvasSize, safeVp, laggingVerticalObstaclesScratch);

                if (violMask == 0u)
                    return;

                bool progressed = SnapNewLaggingMaskFromListToStage2(
                    violMask,
                    laggingVerticalCandidateIndicesScratch,
                    ref snappedVerticalCandidateMask,
                    out bool stepLeft,
                    out bool stepRight);
                if (!progressed)
                {
                    bool snapLeftNow = stepLeft && !snappedLeftEdge;
                    bool snapRightNow = stepRight && !snappedRightEdge;
                    if (!snapLeftNow && !snapRightNow)
                        return;
                    snappedLeftEdge |= snapLeftNow;
                    snappedRightEdge |= snapRightNow;
                    progressed = SnapLaggingVerticalEdgesToStage2(snapLeftNow, snapRightNow);
                    stepLeft = snapLeftNow;
                    stepRight = snapRightNow;
                    if (!progressed)
                        return;
                }

                if (stepLeft) ConstrainSingleVerticalVisualBucket(OffscreenEdge.Left);
                if (stepRight) ConstrainSingleVerticalVisualBucket(OffscreenEdge.Right);
                RebuildVerticalVisualObstacleList();
            }
        }

        private uint CollectVerticalViolationsAgainstStage2Horizontal(
            OffscreenEdge edge,
            Vector2 canvasSize,
            Rect safeVp,
            IReadOnlyList<OffscreenCornerObstacle> laggingObstacles)
        {
            List<int> bucket = edgeCandidateBuckets[(int)edge];
            if (bucket.Count == 0 || laggingObstacles.Count == 0)
                return 0u;

            uint violMask = 0u;
            for (int i = 0; i < bucket.Count; i++)
            {
                var cand = frameCandidates[bucket[i]];
                OffscreenMarkerProjector.ComputeEdgeBounds(
                    canvasSize,
                    cand.EdgeMarginPx,
                    safeVp,
                    out _,
                    out _,
                    out float minX,
                    out float maxX,
                    out _,
                    out _);
                float midC = 0.5f * (minX + maxX);
                float obsLo = cand.SegmentMinCoord;
                float obsHi = cand.SegmentMaxCoord;
                OffscreenMarkerProjector.ApplyCornerObstacleYieldWithMasks(
                    edge,
                    cand.ResolvedPosition.y,
                    cand.SpacingPx,
                    cand.ArrowRadiusPx,
                    cand.IconInwardOffsetPx,
                    cand.IconRadiusPx,
                    midC,
                    laggingObstacles,
                    ref obsLo,
                    ref obsHi,
                    out uint lowMask,
                    out uint highMask);

                if (obsLo > cand.ResolvedPosition.x + 1e-4f)
                    violMask |= lowMask;
                if (obsHi < cand.ResolvedPosition.x - 1e-4f)
                    violMask |= highMask;
            }
            return violMask;
        }

        private bool SnapLaggingVerticalEdgesToStage2(bool snapLeft, bool snapRight)
        {
            bool snappedAny = false;
            if (snapLeft) snappedAny |= SnapLaggingEdgeBucketToStage2(OffscreenEdge.Left);
            if (snapRight) snappedAny |= SnapLaggingEdgeBucketToStage2(OffscreenEdge.Right);
            return snappedAny;
        }

        private bool SnapLaggingEdgeBucketToStage2(OffscreenEdge edge)
        {
            List<int> bucket = edgeCandidateBuckets[(int)edge];
            bool snappedAny = false;
            for (int i = 0; i < bucket.Count; i++)
            {
                int frameIdx = bucket[i];
                var cand = frameCandidates[frameIdx];
                if (!ExactPositionEqual(cand.SmoothedPosition, cand.ResolvedPosition))
                {
                    cand.SmoothedPosition = cand.ResolvedPosition;
                    frameCandidates[frameIdx] = cand;
                    snappedAny = true;
                }
            }
            return snappedAny;
        }

        private void SnapEdgeBucketToStage2(OffscreenEdge edge)
        {
            List<int> bucket = edgeCandidateBuckets[(int)edge];
            for (int i = 0; i < bucket.Count; i++)
            {
                int frameIdx = bucket[i];
                var cand = frameCandidates[frameIdx];
                cand.SmoothedPosition = cand.ResolvedPosition;
                frameCandidates[frameIdx] = cand;
            }
        }

        private void PopulateVisualOrderScratch(List<int> bucket, int count)
        {
            for (int i = 0; i < count; i++)
                visualOrderScratch[i] = -1;

            for (int i = 0; i < count; i++)
            {
                int frameIdx = bucket[i];
                int rank = frameCandidates[frameIdx].AssignedOrderRank;
                if (rank >= 0 && rank < count && visualOrderScratch[rank] < 0)
                    visualOrderScratch[rank] = frameIdx;
            }

            for (int i = 0; i < count; i++)
            {
                if (visualOrderScratch[i] < 0)
                    visualOrderScratch[i] = bucket[i];
            }
        }

        private void EnsureTrackedStateBudget(int incomingNewCount)
        {
            int maxBeforeCommit = TrackedStateCapacity - incomingNewCount;
            if (maxBeforeCommit < 0) maxBeforeCommit = 0;
            while (trackedStates.Count > maxBeforeCommit)
            {
                bool found = false;
                int oldestKey = 0;
                float oldestClock = float.PositiveInfinity;
                foreach (var kv in trackedStates)
                {
                    if (IsActiveFrameTargetId(kv.Key))
                        continue;
                    if (!found || kv.Value.LastSeenClock < oldestClock)
                    {
                        found = true;
                        oldestKey = kv.Key;
                        oldestClock = kv.Value.LastSeenClock;
                    }
                }
                if (!found) break;
                trackedStates.Remove(oldestKey);
            }
        }

        private bool IsActiveFrameTargetId(int targetId)
        {
            for (int i = 0; i < frameCandidates.Count; i++)
            {
                if (frameCandidates[i].Request.TargetId == targetId)
                    return true;
            }
            return false;
        }

        private void PruneStaleTrackedStates()
        {
            if (trackedStates.Count == 0) return;
            staleTargetIds.Clear();
            foreach (var kv in trackedStates)
            {
                if (overlayClockSeconds - kv.Value.LastSeenClock > TrackedStateExpirySeconds)
                    staleTargetIds.Add(kv.Key);
            }

            for (int i = 0; i < staleTargetIds.Count; i++)
                trackedStates.Remove(staleTargetIds[i]);
        }

        private void RenderSlot(
            MarkerSlot slot,
            in PreparedRenderItem item,
            float localGlowAttenuation,
            Vector2 canvasSize)
        {
            SetSlotVisible(slot, true);

            var req = item.Request;
            Color accentColor = theme.ResolveColor(req.Kind, req.ColorOverride);
            float distanceScale = theme.EnableDistanceScale
                ? OffscreenMarkerProjector.ComputeDistanceScale(req.DistanceNormalized, theme.MinDistanceScale, theme.MaxDistanceScale)
                : 1f;
            float baseScale = req.ScaleMultiplier * distanceScale;
            float urgency = req.Urgency;

            if (item.IsAlert)
            {
                // 1) Flush screen-bezel directional glow arc (safe fallback: disable if shader missing)
                if (slot.EdgeGlowMat)
                {
                    slot.EdgeGlowImage.enabled = true;
                    float halfW = canvasSize.x * 0.5f;
                    float halfH = canvasSize.y * 0.5f;
                    float bezelMinX = -halfW;
                    float bezelMaxX = halfW;
                    float bezelMinY = -halfH;
                    float bezelMaxY = halfH;
                    if (layoutContext.ConstrainEdgeGlowToSafeArea)
                    {
                        Rect safeVp = layoutContext.SafeViewportRect;
                        float sMinX = (Mathf.Clamp01(safeVp.xMin) - 0.5f) * canvasSize.x;
                        float sMaxX = (Mathf.Clamp01(safeVp.xMax) - 0.5f) * canvasSize.x;
                        float sMinY = (Mathf.Clamp01(safeVp.yMin) - 0.5f) * canvasSize.y;
                        float sMaxY = (Mathf.Clamp01(safeVp.yMax) - 0.5f) * canvasSize.y;
                        if (sMaxX > sMinX + 32f) { bezelMinX = sMinX; bezelMaxX = sMaxX; }
                        if (sMaxY > sMinY + 32f) { bezelMinY = sMinY; bezelMaxY = sMaxY; }
                    }

                    // Crisp 110ms upgrade expansion without distracting continuous whole-arc stretching.
                    float popEase = 1f - Mathf.Pow(1f - item.UpgradePopProgress, 3f);
                    float arcLength = item.ArcLengthPx * Mathf.Lerp(0.82f, 1.0f, popEase);
                    float arcDepth = theme.EdgeGlowDepthPx * Mathf.Lerp(1f, 1.12f, urgency) * req.ScaleMultiplier;

                    bool isVerticalEdge = item.Edge == OffscreenEdge.Left || item.Edge == OffscreenEdge.Right;
                    if (isVerticalEdge)
                    {
                        float posY = item.Position.y;
                        if (layoutContext.ConstrainEdgeGlowToSafeArea)
                        {
                            arcLength = Mathf.Min(arcLength, Mathf.Max(0f, bezelMaxY - bezelMinY));
                            arcDepth = Mathf.Min(arcDepth, Mathf.Max(0f, bezelMaxX - bezelMinX));
                            posY = Mathf.Clamp(posY, bezelMinY + arcLength * 0.5f, bezelMaxY - arcLength * 0.5f);
                        }
                        float posX = item.Edge == OffscreenEdge.Right
                            ? bezelMaxX - arcDepth * 0.5f
                            : bezelMinX + arcDepth * 0.5f;
                        slot.EdgeGlowRect.sizeDelta = new Vector2(arcDepth, arcLength);
                        slot.EdgeGlowRect.anchoredPosition = new Vector2(posX, posY);
                    }
                    else
                    {
                        float posX = item.Position.x;
                        if (layoutContext.ConstrainEdgeGlowToSafeArea)
                        {
                            arcLength = Mathf.Min(arcLength, Mathf.Max(0f, bezelMaxX - bezelMinX));
                            arcDepth = Mathf.Min(arcDepth, Mathf.Max(0f, bezelMaxY - bezelMinY));
                            posX = Mathf.Clamp(posX, bezelMinX + arcLength * 0.5f, bezelMaxX - arcLength * 0.5f);
                        }
                        float posY = item.Edge == OffscreenEdge.Top
                            ? bezelMaxY - arcDepth * 0.5f
                            : bezelMinY + arcDepth * 0.5f;
                        slot.EdgeGlowRect.sizeDelta = new Vector2(arcLength, arcDepth);
                        slot.EdgeGlowRect.anchoredPosition = new Vector2(posX, posY);
                    }

                    // Phase-continuous subtle luminance beat synchronized with wavePhase (zero phase jump).
                    float phaseBeat = Mathf.Lerp(0.88f, 1.0f, 0.5f + 0.5f * Mathf.Sin(item.WavePhase * Mathf.PI * 2f));
                    float glowAlpha = Mathf.Clamp01(item.EffectiveAlpha * accentColor.a * phaseBeat * localGlowAttenuation);
                    slot.EdgeGlowImage.color = new Color(accentColor.r, accentColor.g, accentColor.b, glowAlpha);

                    slot.EdgeGlowMat.SetFloat(EdgeSideId, (float)item.Edge);
                    slot.EdgeGlowMat.SetFloat(PulseId, item.WavePhase);
                    slot.EdgeGlowMat.SetFloat(UrgencyId, urgency);
                    slot.EdgeGlowMat.SetFloat(StyleModeId, (float)theme.EdgeGlowStyle);
                    slot.EdgeGlowMat.SetFloat(ArcTightnessId, theme.EdgeGlowArcTightness);
                    slot.EdgeGlowMat.SetFloat(ScanlineDensityId, theme.EdgeGlowScanlineDensity);
                    slot.EdgeGlowMat.SetFloat(IntensityId, theme.EdgeGlowIntensity);
                }
                else
                {
                    slot.EdgeGlowImage.enabled = false;
                }

                // 2) Per-kind distinguishable border warning chevron (Parryable >>, Unparryable |>, Ranged ->)
                if (theme.ShowAlertBorderArrow)
                {
                    float popScale = Mathf.Lerp(1.26f, 1.0f, 1f - Mathf.Pow(1f - item.UpgradePopProgress, 3f));
                    float urgencyScale = Mathf.Lerp(1.0f, 1.12f, urgency);

                    slot.PointerGroup.alpha = Mathf.Clamp01(item.EffectiveAlpha);
                    slot.PointerRoot.anchoredPosition = item.Position;
                    slot.PointerRoot.localScale = Vector3.one * (baseScale * popScale * urgencyScale);

                    Sprite alertSprite = theme.ResolveAlertSpriteOverride(req.Kind);
                    if (!alertSprite)
                        alertSprite = spriteLibrary.GetOrCreateArrow(theme.Preset, OffscreenArrowVariant.DoubleWingAlert);

                    float arrowSize = theme.ResolveArrowSize(req.Kind);
                    slot.ArrowRoot.anchoredPosition = Vector2.zero;
                    slot.ArrowRoot.localRotation = Quaternion.Euler(0f, 0f, item.AngleDegrees);

                    slot.ArrowShadow.enabled = true;
                    slot.ArrowShadow.sprite = alertSprite;
                    slot.ArrowShadowRect.sizeDelta = new Vector2(arrowSize, arrowSize);
                    slot.ArrowShadowRect.anchoredPosition = new Vector2(1.0f, -1.2f);
                    slot.ArrowShadow.color = new Color(theme.ShadowTint.r, theme.ShadowTint.g, theme.ShadowTint.b, theme.ShadowTint.a * item.EffectiveAlpha);

                    slot.ArrowImage.enabled = true;
                    slot.ArrowImage.sprite = alertSprite;
                    slot.ArrowRect.sizeDelta = new Vector2(arrowSize, arrowSize);
                    // Preserve hue saturation at high urgency so Gold stays warm gold and Crimson stays ruby red.
                    slot.ArrowImage.color = Color.Lerp(accentColor, Color.white, 0.10f + 0.14f * urgency);
                }
                else
                {
                    slot.ArrowShadow.enabled = false;
                    slot.ArrowImage.enabled = false;
                }

                slot.IconShadow.enabled = false;
                slot.IconFrame.enabled = false;
                slot.CenterIcon.enabled = false;
            }
            else
            {
                // Passive Guidance / Door / Idle Enemy / Teammate / TeammateDowned (keeps CenterIcon upright & distinct from enemy attack bezel arcs)
                slot.EdgeGlowImage.enabled = false;

                bool isDownedTeammate = req.Kind == OffscreenMarkerKind.TeammateDowned;
                float alphaBreath;
                float pulseScale = 1f;
                Color arrowColor = accentColor;
                if (isDownedTeammate)
                {
                    float pulseRate = Mathf.Lerp(4.2f, 7.2f, urgency);
                    float pulse = 0.5f + 0.5f * Mathf.Sin(overlayClockSeconds * pulseRate + req.TargetId * 0.5f);
                    alphaBreath = Mathf.Lerp(0.84f, 1.0f, pulse);
                    pulseScale = Mathf.Lerp(1.0f, 1.14f, pulse * Mathf.Max(0.45f, urgency));
                    arrowColor = Color.Lerp(accentColor, Color.white, 0.16f * pulse);
                }
                else
                {
                    // Keep doors rock-steady in scale (whisper-subtle luminance breath only) so alerts command motion attention.
                    alphaBreath = theme.ShowPassiveBreath
                        ? Mathf.Lerp(0.93f, 1.0f, 0.5f + 0.5f * Mathf.Sin(overlayClockSeconds * 2.2f + req.TargetId * 0.37f))
                        : 1f;
                }

                slot.PointerGroup.alpha = Mathf.Clamp01(item.EffectiveAlpha * alphaBreath);
                slot.PointerRoot.anchoredPosition = item.Position;
                slot.PointerRoot.localScale = Vector3.one * (baseScale * pulseScale);

                Sprite guideSprite = req.Kind switch
                {
                    OffscreenMarkerKind.TeammateDowned => theme.TeammateDownedArrowSpriteOverride,
                    OffscreenMarkerKind.Teammate => theme.TeammateArrowSpriteOverride,
                    _ => theme.GuidanceArrowSpriteOverride,
                };
                if (!guideSprite)
                {
                    OffscreenArrowVariant variant;
                    if (isDownedTeammate)
                    {
                        variant = OffscreenArrowVariant.DoubleWingAlert;
                    }
                    else
                    {
                        // Doors/markers carrying an icon and CleanMinimal use the pure single wing so no trailing pip crowds the icon.
                        variant = req.Icon || theme.Preset == OffscreenMarkerPreset.CleanMinimal
                            ? OffscreenArrowVariant.SingleWing
                            : OffscreenArrowVariant.SingleWingWithPip;
                    }
                    guideSprite = spriteLibrary.GetOrCreateArrow(theme.Preset, variant);
                }

                float arrowSize = theme.ResolveArrowSize(req.Kind);
                slot.ArrowRoot.anchoredPosition = Vector2.zero;
                slot.ArrowRoot.localRotation = Quaternion.Euler(0f, 0f, item.AngleDegrees);

                slot.ArrowShadow.enabled = true;
                slot.ArrowShadow.sprite = guideSprite;
                slot.ArrowShadowRect.sizeDelta = new Vector2(arrowSize, arrowSize);
                slot.ArrowShadowRect.anchoredPosition = new Vector2(1.0f, -1.2f);
                slot.ArrowShadow.color = new Color(theme.ShadowTint.r, theme.ShadowTint.g, theme.ShadowTint.b, theme.ShadowTint.a * item.EffectiveAlpha);

                slot.ArrowImage.enabled = true;
                slot.ArrowImage.sprite = guideSprite;
                slot.ArrowRect.sizeDelta = new Vector2(arrowSize, arrowSize);
                slot.ArrowImage.color = arrowColor;

                if (req.Icon)
                {
                    float inwardOffset = theme.ResolveIconInwardOffsetPx(req.Kind);
                    slot.IconRoot.anchoredPosition = item.InwardNormal * inwardOffset;
                    slot.IconRoot.localRotation = Quaternion.identity;

                    float shadowSize = theme.ShowIconFrame ? theme.IconFrameSizePx * 1.14f : theme.IconSizePx * 1.52f;
                    slot.IconShadow.enabled = true;
                    slot.IconShadowRect.sizeDelta = new Vector2(shadowSize, shadowSize);
                    slot.IconShadow.color = new Color(theme.ShadowTint.r, theme.ShadowTint.g, theme.ShadowTint.b, Mathf.Clamp01(theme.ShadowTint.a * 0.94f));

                    if (theme.ShowIconFrame)
                    {
                        Sprite frameSprite = theme.IconFrameSpriteOverride
                            ? theme.IconFrameSpriteOverride
                            : spriteLibrary.GetOrCreateIconFrame(theme.Preset);

                        slot.IconFrame.enabled = true;
                        slot.IconFrame.sprite = frameSprite;
                        slot.IconFrameRect.sizeDelta = new Vector2(theme.IconFrameSizePx, theme.IconFrameSizePx);
                        Color frameColor = Color.Lerp(theme.IconFrameTint, accentColor, 0.30f);
                        frameColor.a = theme.IconFrameTint.a;
                        slot.IconFrame.color = frameColor;
                    }
                    else
                    {
                        slot.IconFrame.enabled = false;
                    }

                    slot.CenterIcon.enabled = true;
                    slot.CenterIcon.sprite = req.Icon;
                    slot.CenterIconRect.sizeDelta = new Vector2(theme.IconSizePx, theme.IconSizePx);
                    slot.CenterIcon.color = Color.white;
                }
                else
                {
                    slot.IconShadow.enabled = false;
                    slot.IconFrame.enabled = false;
                    slot.CenterIcon.enabled = false;
                }
            }
        }

        private void CopyLayoutContextFrom(OffscreenLayoutContext source)
        {
            layoutContext.ProjectionMode = source.ProjectionMode;
            layoutContext.ReferenceViewportPoint = source.ReferenceViewportPoint;
            layoutContext.HorizontalSnapHalfHeight = source.HorizontalSnapHalfHeight;
            layoutContext.SafeViewportRect = source.SafeViewportRect;
            layoutContext.ConstrainEdgeGlowToSafeArea = source.ConstrainEdgeGlowToSafeArea;
            layoutContext.ReservedViewportRects.Clear();
            for (int i = 0; i < source.ReservedViewportRects.Count; i++)
                layoutContext.ReservedViewportRects.Add(source.ReservedViewportRects[i]);
        }

        private void HideAllSlots()
        {
            for (int i = 0; i < slots.Count; i++)
                SetSlotVisible(slots[i], false);
            preparedItems.Clear();
            visibleCount = 0;
            visibleAlertCount = 0;
            visibleGuidanceCount = 0;
        }

        private static void SetSlotVisible(MarkerSlot slot, bool visible)
        {
            if (slot.Visible == visible) return;
            slot.Visible = visible;
            if (slot.EdgeGlowRect) slot.EdgeGlowRect.gameObject.SetActive(visible);
            if (slot.PointerRoot) slot.PointerRoot.gameObject.SetActive(visible);
        }

        private void EnsureInitialized()
        {
            if (!overlayCanvas)
                InitializeInternal(theme ?? defaultTheme, registerSceneCleanup: false);
        }

        private void InitializeInternal(OffscreenMarkerTheme initialTheme, bool registerSceneCleanup)
        {
            if (overlayCanvas) return;

            theme = initialTheme != null
                ? initialTheme.Clone()
                : OffscreenMarkerTheme.CreatePreset(OffscreenMarkerPreset.SciFiTactical);

            spriteLibrary = new OffscreenMarkerSprites();
            spriteLibrary.PrewarmPreset(theme.Preset);

            edgeGlowShader = Resources.Load<Shader>(DefaultEdgeGlowShaderResourcePath)
                ?? Shader.Find(DefaultEdgeGlowShaderName);
            activeMaterialTemplate = theme.EdgeGlowMaterialTemplate;

            overlayCanvas = gameObject.AddComponent<Canvas>();
            overlayCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            overlayCanvas.sortingOrder = configuredSortingOrder;
            overlayCanvas.pixelPerfect = false;

            var scaler = gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(ReferenceWidth, ReferenceHeight);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            canvasRect = overlayCanvas.GetComponent<RectTransform>();

            for (int i = 0; i < PoolCapacity; i++)
                slots.Add(CreateSlot(i));

            if (registerSceneCleanup && !sceneHookRegistered)
            {
                SceneManager.activeSceneChanged += HandleSceneChanged;
                sceneHookRegistered = true;
            }
        }

        private MarkerSlot CreateSlot(int index)
        {
            var slot = new MarkerSlot();

            // 1) Flush screen-bezel directional glow arc
            var glowGo = new GameObject($"OffscreenEdgeGlow_{index}", typeof(RectTransform), typeof(Image));
            glowGo.transform.SetParent(transform, false);
            slot.EdgeGlowRect = (RectTransform)glowGo.transform;
            slot.EdgeGlowRect.anchorMin = new Vector2(0.5f, 0.5f);
            slot.EdgeGlowRect.anchorMax = new Vector2(0.5f, 0.5f);
            slot.EdgeGlowRect.pivot = new Vector2(0.5f, 0.5f);

            slot.EdgeGlowImage = glowGo.GetComponent<Image>();
            slot.EdgeGlowImage.sprite = spriteLibrary.GetOrCreateSolidWhite();
            slot.EdgeGlowImage.raycastTarget = false;
            slot.EdgeGlowMat = CreateEdgeGlowMaterial();
            if (slot.EdgeGlowMat)
                slot.EdgeGlowImage.material = slot.EdgeGlowMat;
            else
                slot.EdgeGlowImage.enabled = false;
            glowGo.SetActive(false);

            // 2) Pointer container
            var rootGo = new GameObject($"OffscreenPointer_{index}", typeof(RectTransform), typeof(CanvasGroup));
            rootGo.transform.SetParent(transform, false);
            slot.PointerRoot = (RectTransform)rootGo.transform;
            slot.PointerRoot.anchorMin = new Vector2(0.5f, 0.5f);
            slot.PointerRoot.anchorMax = new Vector2(0.5f, 0.5f);
            slot.PointerRoot.pivot = new Vector2(0.5f, 0.5f);
            slot.PointerRoot.sizeDelta = new Vector2(96f, 96f);

            slot.PointerGroup = rootGo.GetComponent<CanvasGroup>();
            slot.PointerGroup.interactable = false;
            slot.PointerGroup.blocksRaycasts = false;

            // 2a) Upright icon group (shadow -> recessed frame -> icon)
            var iconRootGo = new GameObject("IconGroup", typeof(RectTransform));
            iconRootGo.transform.SetParent(rootGo.transform, false);
            slot.IconRoot = (RectTransform)iconRootGo.transform;
            slot.IconRoot.anchorMin = new Vector2(0.5f, 0.5f);
            slot.IconRoot.anchorMax = new Vector2(0.5f, 0.5f);
            slot.IconRoot.pivot = new Vector2(0.5f, 0.5f);
            slot.IconRoot.sizeDelta = new Vector2(64f, 64f);

            slot.IconShadow = CreateChildImage(slot.IconRoot, "IconShadow", spriteLibrary.GetOrCreateSoftShadow(), out slot.IconShadowRect);
            slot.IconFrame = CreateChildImage(slot.IconRoot, "IconFrame", spriteLibrary.GetOrCreateIconFrame(theme.Preset), out slot.IconFrameRect);
            slot.CenterIcon = CreateChildImage(slot.IconRoot, "CenterIcon", null, out slot.CenterIconRect);
            slot.CenterIcon.preserveAspect = true;

            // 2b) Rotated arrow group (shadow -> main sculpted arrow)
            var arrowRootGo = new GameObject("ArrowGroup", typeof(RectTransform));
            arrowRootGo.transform.SetParent(rootGo.transform, false);
            slot.ArrowRoot = (RectTransform)arrowRootGo.transform;
            slot.ArrowRoot.anchorMin = new Vector2(0.5f, 0.5f);
            slot.ArrowRoot.anchorMax = new Vector2(0.5f, 0.5f);
            slot.ArrowRoot.pivot = new Vector2(0.5f, 0.5f);
            slot.ArrowRoot.sizeDelta = new Vector2(48f, 48f);

            Sprite defaultArrow = spriteLibrary.GetOrCreateArrow(theme.Preset, OffscreenArrowVariant.SingleWingWithPip);
            slot.ArrowShadow = CreateChildImage(slot.ArrowRoot, "ArrowShadow", defaultArrow, out slot.ArrowShadowRect);
            slot.ArrowShadow.preserveAspect = true;
            slot.ArrowImage = CreateChildImage(slot.ArrowRoot, "Arrow", defaultArrow, out slot.ArrowRect);
            slot.ArrowImage.preserveAspect = true;

            rootGo.SetActive(false);
            slot.Visible = false;
            return slot;
        }

        private Material CreateEdgeGlowMaterial()
        {
            if (theme != null && theme.EdgeGlowMaterialTemplate)
            {
                return new Material(theme.EdgeGlowMaterialTemplate)
                {
                    name = "ZE_OffscreenEdgeGlow_Runtime",
                    hideFlags = HideFlags.HideAndDontSave,
                };
            }

            if (edgeGlowShader)
            {
                return new Material(edgeGlowShader)
                {
                    name = "ZE_OffscreenEdgeGlow_Runtime",
                    hideFlags = HideFlags.HideAndDontSave,
                };
            }

            return null;
        }

        /// <summary>Reuses existing runtime materials across preset switches; only reallocates when template changes.</summary>
        private void RebuildSlotMaterialsIfTemplateChanged()
        {
            if (slots.Count == 0) return;
            Material desiredTemplate = theme != null ? theme.EdgeGlowMaterialTemplate : null;
            if (desiredTemplate == activeMaterialTemplate)
                return;

            activeMaterialTemplate = desiredTemplate;
            for (int i = 0; i < slots.Count; i++)
            {
                var slot = slots[i];
                if (slot.EdgeGlowMat)
                {
                    if (Application.isPlaying) Destroy(slot.EdgeGlowMat);
                    else DestroyImmediate(slot.EdgeGlowMat);
                }

                slot.EdgeGlowMat = CreateEdgeGlowMaterial();
                if (slot.EdgeGlowImage)
                {
                    slot.EdgeGlowImage.material = slot.EdgeGlowMat;
                    if (!slot.EdgeGlowMat) slot.EdgeGlowImage.enabled = false;
                }
            }
        }

        private static Image CreateChildImage(Transform parent, string objectName, Sprite sprite, out RectTransform rect)
        {
            var go = new GameObject(objectName, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            rect = (RectTransform)go.transform;
            rect.anchorMin = new Vector2(0.5f, 0.5f);
            rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            var img = go.GetComponent<Image>();
            img.sprite = sprite;
            img.raycastTarget = false;
            return img;
        }

        private void HandleSceneChanged(Scene _, Scene __)
        {
            ClearFrameAndSlots();
        }

        private void OnDisable()
        {
            HideAllSlots();
            trackedStates.Clear();
        }

        private void OnDestroy()
        {
            if (sceneHookRegistered)
            {
                SceneManager.activeSceneChanged -= HandleSceneChanged;
                sceneHookRegistered = false;
            }

            for (int i = 0; i < slots.Count; i++)
            {
                if (slots[i].EdgeGlowMat)
                {
                    if (Application.isPlaying) Destroy(slots[i].EdgeGlowMat);
                    else DestroyImmediate(slots[i].EdgeGlowMat);
                    slots[i].EdgeGlowMat = null;
                }
            }
            slots.Clear();

            spriteLibrary?.Dispose();
            spriteLibrary = null;

            if (host == this)
                host = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            host = null;
            globalSuppressedPredicate = null;
            sharedContributors.Clear();
            contributorInvocationScratch.Clear();
            legacyGuidanceArrowOverride = null;
            defaultTheme = OffscreenMarkerTheme.CreatePreset(OffscreenMarkerPreset.SciFiTactical);
            defaultSortingOrder = DefaultSortingOrder;
            DefaultLayoutContext.Reset();
        }
    }
}
