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
        private const int MaxQueuedRequests = 32;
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
        private static OffscreenMarkerTheme defaultTheme = OffscreenMarkerTheme.CreatePreset(OffscreenMarkerPreset.SciFiTactical);
        private static readonly OffscreenLayoutContext DefaultLayoutContext = new();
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
            public float AngleDegrees;
            public OffscreenEdge Edge;
            public float LastSeenClock;
            public float WavePhase;
            public bool WasAlert;
            public float UpgradePopAge;
        }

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
        private readonly List<OffscreenMarkerRequest> pendingRequests = new(MaxQueuedRequests);
        private readonly List<PreparedRenderItem> preparedItems = new(PoolCapacity);
        private readonly List<Vector2> unifiedPlacedPositions = new(PoolCapacity);
        private readonly List<(Vector2 pos, OffscreenEdge edge)> visibleAlertCoords = new(PoolCapacity);
        private readonly Dictionary<int, TrackedMarkerState> trackedStates = new(PoolCapacity * 2);
        private readonly List<int> staleTargetIds = new(8);
        private readonly OffscreenLayoutContext layoutContext = new();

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
        public int CurrentVisibleCount => overlayCanvas && overlayCanvas.enabled ? visibleCount : 0;
        public int CurrentVisibleAlertCount => overlayCanvas && overlayCanvas.enabled ? visibleAlertCount : 0;
        public int CurrentVisibleGuidanceCount => overlayCanvas && overlayCanvas.enabled ? visibleGuidanceCount : 0;
        public bool IsCanvasEnabled => overlayCanvas && overlayCanvas.enabled;

        public static bool IsActiveCanvasEnabled => host && host.IsCanvasEnabled;
        public static int VisibleMarkerCount => host ? host.CurrentVisibleCount : 0;
        public static int VisibleAlertMarkerCount => host ? host.CurrentVisibleAlertCount : 0;
        public static int VisibleGuidanceMarkerCount => host ? host.CurrentVisibleGuidanceCount : 0;

        public static void SetSuppressedPredicate(Func<bool> predicate)
        {
            globalSuppressedPredicate = predicate;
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
        }

        /// <summary>
        /// Submits a marker request with in-place <see cref="OffscreenMarkerRequest.TargetId"/> deduplication
        /// and priority-preserving overflow replacement so high-priority combat alerts are never dropped.
        /// </summary>
        public void Submit(in OffscreenMarkerRequest request)
        {
            if (request.Alpha <= 0.001f) return;

            if (request.TargetId != 0)
            {
                for (int i = 0; i < pendingRequests.Count; i++)
                {
                    if (pendingRequests[i].TargetId != request.TargetId) continue;
                    if (request.Priority >= pendingRequests[i].Priority)
                        pendingRequests[i] = request;
                    return;
                }
            }

            if (pendingRequests.Count < MaxQueuedRequests)
            {
                pendingRequests.Add(request);
                return;
            }

            // Capacity full: evict the strictly lowest-priority queued item if the incoming request ranks higher.
            int lowestIdx = -1;
            int lowestPriority = int.MaxValue;
            for (int i = 0; i < pendingRequests.Count; i++)
            {
                if (pendingRequests[i].Priority < lowestPriority)
                {
                    lowestPriority = pendingRequests[i].Priority;
                    lowestIdx = i;
                }
            }

            if (lowestIdx >= 0 && request.Priority > lowestPriority)
                pendingRequests[lowestIdx] = request;
        }

        public void ClearFrameAndSlots()
        {
            pendingRequests.Clear();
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
                return;
            }

            overlayCanvas.enabled = true;

            float dt = DeltaTimeProvider != null ? DeltaTimeProvider() : Time.unscaledDeltaTime;
            if (float.IsNaN(dt) || float.IsInfinity(dt) || dt < 0f) dt = 0f;
            dt = Mathf.Min(dt, 0.25f);
            overlayClockSeconds += dt;

            if (pendingRequests.Count == 0)
            {
                PruneStaleTrackedStates();
                HideAllSlots();
                return;
            }

            // Alerts always sort before passive markers; within each tier, highest priority wins with deterministic TargetId tie-break.
            pendingRequests.Sort((a, b) =>
            {
                bool aAlert = OffscreenMarkerProjector.IsAlertKind(a.Kind);
                bool bAlert = OffscreenMarkerProjector.IsAlertKind(b.Kind);
                if (aAlert != bAlert) return aAlert ? -1 : 1;
                int cmp = b.Priority.CompareTo(a.Priority);
                return cmp != 0 ? cmp : a.TargetId.CompareTo(b.TargetId);
            });

            Vector2 canvasSize = canvasRect.rect.size;
            if (canvasSize.x < 64f || canvasSize.y < 64f)
                canvasSize = new Vector2(ReferenceWidth, ReferenceHeight);

            preparedItems.Clear();
            unifiedPlacedPositions.Clear();
            visibleAlertCoords.Clear();

            int maxAlerts = Mathf.Clamp(theme.AlertProjection.MaxVisibleMarkers, 1, slots.Count);
            int maxGuidance = Mathf.Clamp(theme.GuidanceProjection.MaxVisibleMarkers, 1, slots.Count);
            int shownAlerts = 0;
            int shownGuidance = 0;

            OffscreenProjectionSettings effectiveGuidanceProj = ResolveProjectionSettings(theme.GuidanceProjection);
            OffscreenProjectionSettings effectiveAlertProj = ResolveProjectionSettings(theme.AlertProjection);
            Rect safeVp = layoutContext.SafeViewportRect;

            // Single-pass projection + unified cross-category placement (Alerts place first; Doors & Idle Enemies yield).
            for (int i = 0; i < pendingRequests.Count && preparedItems.Count < slots.Count; i++)
            {
                var req = pendingRequests[i];
                bool isAlert = OffscreenMarkerProjector.IsAlertKind(req.Kind);
                if (isAlert && shownAlerts >= maxAlerts) continue;
                if (!isAlert && shownGuidance >= maxGuidance) continue;

                OffscreenProjectionSettings projSettings = isAlert ? effectiveAlertProj : effectiveGuidanceProj;
                Vector3 vp3 = targetCamera.WorldToViewportPoint(req.WorldPosition);
                if (!OffscreenMarkerProjector.TryProject(
                    new Vector2(vp3.x, vp3.y),
                    vp3.z < 0f,
                    canvasSize,
                    in projSettings,
                    out var proj,
                    req.IgnoreViewportOnScreenTest,
                    safeVp))
                {
                    continue;
                }

                float entryFade = theme.EnableScreenEntryFade ? proj.EdgeFade : 1f;
                float effectiveAlpha = req.Alpha * entryFade;
                if (effectiveAlpha <= 0.005f)
                    continue;

                // 1) Avoid host-declared HUD exclusion rects (portrait, HP bar, top-left HUD counters).
                float hudClearance = isAlert ? 26f : (req.Icon ? 34f : 22f);
                Vector2 safePos = OffscreenMarkerProjector.AvoidReservedViewportRects(
                    proj.CanvasPosition,
                    proj.Edge,
                    canvasSize,
                    projSettings.EdgeMarginPx,
                    hudClearance,
                    layoutContext.ReservedViewportRects);

                // 2) Unified anti-overlap against ALL higher-priority placed markers (Alerts + Doors + Idle Enemies).
                Vector2 separatedPos = OffscreenMarkerProjector.SeparateAlongEdge(
                    safePos,
                    proj.Edge,
                    canvasSize,
                    projSettings.EdgeMarginPx,
                    projSettings.SeparationSpacingPx,
                    unifiedPlacedPositions,
                    layoutContext.ReservedViewportRects,
                    hudClearance);

                // 3) Smooth per-target position, angle, phase-continuous wave accumulation, and 110ms upgrade pop.
                UpdateTrackedState(
                    req.TargetId,
                    isAlert,
                    req.Urgency,
                    proj.Edge,
                    separatedPos,
                    proj.PointerAngleDegrees,
                    dt,
                    out Vector2 smoothedPos,
                    out float smoothedAngle,
                    out float wavePhase,
                    out float upgradePopProgress);

                // Final safety clamp after smoothing so damped positions never drift into HUD reserved rects.
                smoothedPos = OffscreenMarkerProjector.AvoidReservedViewportRects(
                    smoothedPos,
                    proj.Edge,
                    canvasSize,
                    projSettings.EdgeMarginPx,
                    hudClearance,
                    layoutContext.ReservedViewportRects);

                unifiedPlacedPositions.Add(smoothedPos);

                float focusFactor = Mathf.Lerp(1f, 1f - theme.EdgeGlowUrgencyTighten, req.Urgency);
                float arcLengthPx = theme.EdgeGlowLengthPx * focusFactor * req.ScaleMultiplier;

                if (isAlert)
                {
                    visibleAlertCoords.Add((smoothedPos, proj.Edge));
                    shownAlerts++;
                }
                else
                {
                    shownGuidance++;
                }

                preparedItems.Add(new PreparedRenderItem
                {
                    Request = req,
                    Edge = proj.Edge,
                    Position = smoothedPos,
                    AngleDegrees = smoothedAngle,
                    InwardNormal = proj.InwardNormal,
                    EffectiveAlpha = effectiveAlpha,
                    WavePhase = wavePhase,
                    UpgradePopProgress = upgradePopProgress,
                    ArcLengthPx = arcLengthPx,
                    IsAlert = isAlert,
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
            PruneStaleTrackedStates();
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

        private void UpdateTrackedState(
            int targetId,
            bool isAlert,
            float urgency,
            OffscreenEdge edge,
            Vector2 targetPos,
            float targetAngle,
            float dt,
            out Vector2 smoothedPos,
            out float smoothedAngle,
            out float wavePhase,
            out float upgradePopProgress)
        {
            float waveFreq = theme.EdgeGlowWaveSpeed * Mathf.Lerp(1.0f, 1.85f, urgency);

            if (targetId == 0)
            {
                smoothedPos = targetPos;
                smoothedAngle = targetAngle;
                wavePhase = overlayClockSeconds * waveFreq;
                upgradePopProgress = 1f;
                return;
            }

            if (trackedStates.TryGetValue(targetId, out var prev)
                && (overlayClockSeconds - prev.LastSeenClock) <= TrackedStateExpirySeconds)
            {
                bool sameEdge = prev.Edge == edge;
                if (sameEdge && (theme.PositionSmoothTime > 0.0001f || theme.AngleSmoothTime > 0.0001f))
                {
                    float posLerp = theme.PositionSmoothTime > 0.0001f && dt > 0f
                        ? 1f - Mathf.Exp(-dt / theme.PositionSmoothTime)
                        : 1f;
                    float angLerp = theme.AngleSmoothTime > 0.0001f && dt > 0f
                        ? 1f - Mathf.Exp(-dt / theme.AngleSmoothTime)
                        : 1f;

                    smoothedPos = Vector2.Lerp(prev.Position, targetPos, posLerp);
                    smoothedAngle = Mathf.LerpAngle(prev.AngleDegrees, targetAngle, angLerp);
                }
                else
                {
                    smoothedPos = targetPos;
                    smoothedAngle = targetAngle;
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

                trackedStates[targetId] = new TrackedMarkerState
                {
                    Position = smoothedPos,
                    AngleDegrees = smoothedAngle,
                    Edge = edge,
                    LastSeenClock = overlayClockSeconds,
                    WavePhase = wavePhase,
                    WasAlert = isAlert,
                    UpgradePopAge = popAge,
                };
                return;
            }

            smoothedPos = targetPos;
            smoothedAngle = targetAngle;
            wavePhase = 0f;
            upgradePopProgress = isAlert ? 0f : 1f;

            trackedStates[targetId] = new TrackedMarkerState
            {
                Position = smoothedPos,
                AngleDegrees = smoothedAngle,
                Edge = edge,
                LastSeenClock = overlayClockSeconds,
                WavePhase = wavePhase,
                WasAlert = isAlert,
                UpgradePopAge = isAlert ? 0f : UpgradePopDurationSeconds,
            };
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

                    // Crisp 110ms upgrade expansion without distracting continuous whole-arc stretching.
                    float popEase = 1f - Mathf.Pow(1f - item.UpgradePopProgress, 3f);
                    float arcLength = item.ArcLengthPx * Mathf.Lerp(0.82f, 1.0f, popEase);
                    float arcDepth = theme.EdgeGlowDepthPx * Mathf.Lerp(1f, 1.12f, urgency) * req.ScaleMultiplier;

                    bool isVerticalEdge = item.Edge == OffscreenEdge.Left || item.Edge == OffscreenEdge.Right;
                    if (isVerticalEdge)
                    {
                        float signX = item.Edge == OffscreenEdge.Right ? 1f : -1f;
                        slot.EdgeGlowRect.sizeDelta = new Vector2(arcDepth, arcLength);
                        slot.EdgeGlowRect.anchoredPosition = new Vector2(signX * (halfW - arcDepth * 0.5f), item.Position.y);
                    }
                    else
                    {
                        float signY = item.Edge == OffscreenEdge.Top ? 1f : -1f;
                        slot.EdgeGlowRect.sizeDelta = new Vector2(arcLength, arcDepth);
                        slot.EdgeGlowRect.anchoredPosition = new Vector2(item.Position.x, signY * (halfH - arcDepth * 0.5f));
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
                // Passive Guidance / Door / Idle Enemy
                slot.EdgeGlowImage.enabled = false;

                // Keep doors rock-steady in scale (whisper-subtle luminance breath only) so alerts command motion attention.
                float alphaBreath = theme.ShowPassiveBreath
                    ? Mathf.Lerp(0.93f, 1.0f, 0.5f + 0.5f * Mathf.Sin(overlayClockSeconds * 2.2f + req.TargetId * 0.37f))
                    : 1f;

                slot.PointerGroup.alpha = Mathf.Clamp01(item.EffectiveAlpha * alphaBreath);
                slot.PointerRoot.anchoredPosition = item.Position;
                slot.PointerRoot.localScale = Vector3.one * baseScale;

                Sprite guideSprite = theme.GuidanceArrowSpriteOverride;
                if (!guideSprite)
                {
                    // Doors/markers carrying an icon and CleanMinimal use the pure single wing so no trailing pip crowds the icon.
                    OffscreenArrowVariant variant = req.Icon || theme.Preset == OffscreenMarkerPreset.CleanMinimal
                        ? OffscreenArrowVariant.SingleWing
                        : OffscreenArrowVariant.SingleWingWithPip;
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
                slot.ArrowImage.color = accentColor;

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
            layoutContext.ReservedViewportRects.Clear();
            for (int i = 0; i < source.ReservedViewportRects.Count; i++)
                layoutContext.ReservedViewportRects.Add(source.ReservedViewportRects[i]);
        }

        private void HideAllSlots()
        {
            for (int i = 0; i < slots.Count; i++)
                SetSlotVisible(slots[i], false);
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
            overlayCanvas.sortingOrder = 140;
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
            legacyGuidanceArrowOverride = null;
            defaultTheme = OffscreenMarkerTheme.CreatePreset(OffscreenMarkerPreset.SciFiTactical);
            DefaultLayoutContext.Reset();
        }
    }
}
