using System;
using UnityEngine;
using UnityEngine.EventSystems;

namespace ZeroEngine.UI.NodeGraph
{
    /// <summary>
    /// Reusable pan/zoom/drag-momentum/animated-flight viewport controller for 2D UGUI node graphs.
    /// Synchronizes content transform plus optional connections, starfield backdrop, and optical click VFX layers.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class NodeGraphViewportController : MonoBehaviour,
        IScrollHandler, IBeginDragHandler, IDragHandler, IEndDragHandler, IPointerClickHandler, ICanvasRaycastFilter
    {
        [SerializeField] private RectTransform content;
        [SerializeField] private NodeGraphConnectionsGraphic connections;
        [SerializeField] private NodeGraphStarfieldBackdrop starfield;
        [SerializeField] private NodeGraphOpticalClickVfx clickVfx;
        [SerializeField, Min(0.05f)] private float minZoom = 0.4f;
        [SerializeField, Min(0.1f)] private float maxZoom = 2.0f;
        [SerializeField, Min(0f)] private float edgePadding = 48f;
        [SerializeField, Range(0.25f, 2f)] private float presentationScale = 1f;
        [SerializeField] private bool smoothMotion = true;

        private Rect bounds = new(-50f, -50f, 100f, 100f);
        private Rect? overviewFrame;
        private Vector2 pan;
        private float zoom = 1f;
        private Vector2 lastPointer;
        private bool hasView;
        private float displayInset;
        private float displayCorner;

        private bool dampingActive;
        private Vector2 targetPan;
        private float targetZoom = 1f;
        private Vector2 dragVelocity;

        private bool flightActive;
        private Vector2 flightStartPan;
        private Vector2 flightEndPan;
        private float flightStartZoom;
        private float flightEndZoom;
        private float flightAge;
        private float flightDuration;

        /// <summary>Optional clock provider returning unscaled delta time in seconds. Defaults to <see cref="Time.unscaledDeltaTime"/>.</summary>
        public Func<float> DeltaTimeProvider { get; set; }

        /// <summary>Raised whenever pan or zoom changes: (pan, effectiveZoom, relativeZoom).</summary>
        public event Action<Vector2, float, float> ViewChanged;

        public RectTransform Content => content;
        public NodeGraphConnectionsGraphic Connections => connections;
        public bool IsDragging { get; private set; }
        public bool IsAnimating => flightActive || dampingActive || dragVelocity.sqrMagnitude > 16f;
        public float CurrentZoom => zoom;
        public float EffectiveZoom => zoom * Mathf.Max(0.001f, presentationScale);
        public Vector2 CurrentPan => pan;
        public Rect CurrentBounds => bounds;
        public float RelativeZoom => zoom / Mathf.Max(0.001f, FittedZoom());

        public float MinZoom
        {
            get => minZoom;
            set => minZoom = Mathf.Max(0.05f, value);
        }

        public float MaxZoom
        {
            get => maxZoom;
            set => maxZoom = Mathf.Max(minZoom, value);
        }

        public float EdgePadding
        {
            get => edgePadding;
            set => edgePadding = Mathf.Max(0f, value);
        }

        public float PresentationScale
        {
            get => presentationScale;
            set => presentationScale = Mathf.Clamp(value, 0.25f, 2f);
        }

        public bool SmoothMotion
        {
            get => smoothMotion;
            set
            {
                smoothMotion = value;
                if (!value) CancelMotion();
            }
        }

        private RectTransform ViewportRectTransform => (RectTransform)transform;

        public void Configure(
            RectTransform contentTransform,
            NodeGraphConnectionsGraphic connectionsGraphic = null,
            NodeGraphStarfieldBackdrop starfieldBackdrop = null,
            NodeGraphOpticalClickVfx opticalClickVfx = null)
        {
            content = contentTransform;
            connections = connectionsGraphic;
            starfield = starfieldBackdrop;
            clickVfx = opticalClickVfx;
        }

        public void SetDisplayClip(float inset, float cornerRadius, float edgeFade = 0f)
        {
            displayInset = Mathf.Max(0f, inset);
            displayCorner = Mathf.Max(0f, cornerRadius);
            if (TryGetComponent<UnityEngine.UI.RectMask2D>(out var mask))
            {
                mask.padding = Vector4.one * displayInset;
                mask.softness = Vector2Int.one * Mathf.RoundToInt(Mathf.Max(0f, edgeFade));
            }
        }

        public void SetBounds(Rect graphBounds, Rect? extraOverviewFrame = null)
        {
            overviewFrame = extraOverviewFrame;
            bounds = graphBounds;
            if (overviewFrame is Rect frame)
            {
                bounds.min = Vector2.Min(bounds.min, frame.min);
                bounds.max = Vector2.Max(bounds.max, frame.max);
            }

            if (!hasView)
            {
                zoom = Mathf.Clamp(1f, minZoom, Mathf.Max(minZoom, maxZoom));
                pan = ViewportRectTransform.rect.center - bounds.center * EffectiveZoom;
                hasView = true;
            }
            ApplyView();
        }

        public void Fit()
        {
            if (!content) return;
            CancelMotion();
            zoom = targetZoom = FittedZoom();
            pan = targetPan = ViewportRectTransform.rect.center - bounds.center * EffectiveZoom;
            hasView = true;
            ApplyView();
        }

        public void FitAnimated(float duration = 0.38f)
        {
            if (!content) return;
            if (!smoothMotion)
            {
                Fit();
                return;
            }
            float goalZoom = FittedZoom();
            Vector2 goalPan = NodeGraphViewportMotion.ClampPan(
                ViewportRectTransform.rect.center - bounds.center * (goalZoom * presentationScale),
                ViewportRectTransform.rect,
                bounds,
                goalZoom * presentationScale,
                edgePadding);
            BeginFlight(goalPan, goalZoom, duration);
        }

        public void FocusBounds(Rect region, float marginMultiplier = 1.24f, bool animated = true, float duration = 0.42f, float maxFocusZoom = 1.55f)
        {
            if (!content) return;
            NodeGraphViewportMotion.ComputeFocusTarget(
                ViewportRectTransform.rect,
                bounds,
                region,
                edgePadding,
                MinimumZoom(),
                Mathf.Max(minZoom, maxZoom),
                presentationScale,
                marginMultiplier,
                maxFocusZoom,
                out var goalPan,
                out var goalZoom);

            if (animated && smoothMotion)
            {
                BeginFlight(goalPan, goalZoom, duration);
            }
            else
            {
                CancelMotion();
                zoom = targetZoom = goalZoom;
                pan = targetPan = goalPan;
                hasView = true;
                ApplyView();
            }
        }

        public void StepZoom(float factor)
        {
            if (!content || !float.IsFinite(factor) || factor <= 0f) return;
            float baseZoom = smoothMotion && dampingActive ? targetZoom : zoom;
            Vector2 basePan = smoothMotion && dampingActive ? targetPan : pan;
            float next = Mathf.Clamp(baseZoom * factor, MinimumZoom(), Mathf.Max(minZoom, maxZoom));
            Vector2 center = ViewportRectTransform.rect.center;
            Vector2 nextPan = NodeGraphViewportMotion.ClampPan(
                NodeGraphViewportMotion.ZoomAround(basePan, center, baseZoom, next),
                ViewportRectTransform.rect,
                bounds,
                next * presentationScale,
                edgePadding);

            if (smoothMotion)
            {
                flightActive = false;
                dragVelocity = Vector2.zero;
                targetZoom = next;
                targetPan = nextPan;
                dampingActive = true;
                hasView = true;
            }
            else
            {
                zoom = targetZoom = next;
                pan = targetPan = nextPan;
                hasView = true;
                ApplyView();
            }
        }

        public void EnsurePointVisible(Vector2 graphPoint, float marginRatio = 0.16f)
        {
            if (!content || !smoothMotion || IsDragging || flightActive) return;
            Rect rect = ViewportRectTransform.rect;
            Vector2 local = pan + graphPoint * EffectiveZoom;
            float padX = rect.width * marginRatio;
            float padY = rect.height * marginRatio;
            Vector2 shift = Vector2.zero;
            if (local.x < rect.xMin + padX) shift.x = rect.xMin + padX - local.x;
            else if (local.x > rect.xMax - padX) shift.x = rect.xMax - padX - local.x;
            if (local.y < rect.yMin + padY) shift.y = rect.yMin + padY - local.y;
            else if (local.y > rect.yMax - padY) shift.y = rect.yMax - padY - local.y;
            if (shift.sqrMagnitude < 4f) return;

            targetZoom = zoom;
            targetPan = NodeGraphViewportMotion.ClampPan(pan + shift, rect, bounds, EffectiveZoom, edgePadding);
            dampingActive = true;
            hasView = true;
        }

        public void Tick(float deltaTime)
        {
            if (!smoothMotion || !content || !hasView) return;
            float dt = Mathf.Min(deltaTime, 0.05f);
            if (!float.IsFinite(dt) || dt <= 0f) return;

            if (flightActive)
            {
                flightAge += dt;
                float t = Mathf.Clamp01(flightAge / flightDuration);
                float inv = 1f - t;
                float eased = 1f - inv * inv * inv;
                zoom = Mathf.Lerp(flightStartZoom, flightEndZoom, eased);
                pan = Vector2.Lerp(flightStartPan, flightEndPan, eased);
                targetZoom = zoom;
                targetPan = pan;
                if (t >= 1f) flightActive = false;
                ApplyView();
                return;
            }

            bool moved = false;
            if (dampingActive)
            {
                float alpha = 1f - Mathf.Exp(-dt * 18f);
                zoom = Mathf.Lerp(zoom, targetZoom, alpha);
                pan = Vector2.Lerp(pan, targetPan, alpha);
                if (Mathf.Abs(zoom - targetZoom) < 0.0008f && (pan - targetPan).sqrMagnitude < 0.08f)
                {
                    zoom = targetZoom;
                    pan = targetPan;
                    dampingActive = false;
                }
                moved = true;
            }
            else if (!IsDragging && dragVelocity.sqrMagnitude > 16f)
            {
                Vector2 previous = pan;
                pan += dragVelocity * dt;
                dragVelocity *= Mathf.Exp(-dt * 10.5f);
                Vector2 clamped = NodeGraphViewportMotion.ClampPan(pan, ViewportRectTransform.rect, bounds, EffectiveZoom, edgePadding);
                if (Mathf.Abs(clamped.x - pan.x) > 0.5f) dragVelocity.x = 0f;
                if (Mathf.Abs(clamped.y - pan.y) > 0.5f) dragVelocity.y = 0f;
                pan = clamped;
                targetPan = pan;
                if ((pan - previous).sqrMagnitude < 0.01f && dragVelocity.sqrMagnitude < 25f) dragVelocity = Vector2.zero;
                moved = true;
            }

            if (moved) ApplyView();
        }

        public void OnScroll(PointerEventData eventData)
        {
            if (!content || !TryPoint(eventData, out var point)) return;
            float minimum = MinimumZoom();
            float maximum = Mathf.Max(minZoom, maxZoom);
            if (smoothMotion)
            {
                flightActive = false;
                dragVelocity = Vector2.zero;
                float baseZoom = dampingActive ? targetZoom : zoom;
                Vector2 basePan = dampingActive ? targetPan : pan;
                float next = Mathf.Clamp(baseZoom * Mathf.Pow(1.14f, eventData.scrollDelta.y), minimum, maximum);
                targetPan = NodeGraphViewportMotion.ClampPan(
                    NodeGraphViewportMotion.ZoomAround(basePan, point, baseZoom, next),
                    ViewportRectTransform.rect,
                    bounds,
                    next * presentationScale,
                    edgePadding);
                targetZoom = next;
                dampingActive = true;
                hasView = true;
                return;
            }

            float snapped = Mathf.Clamp(zoom * Mathf.Pow(1.12f, eventData.scrollDelta.y), minimum, maximum);
            pan = NodeGraphViewportMotion.ZoomAround(pan, point, zoom, snapped);
            zoom = snapped;
            hasView = true;
            ApplyView();
        }

        public void OnBeginDrag(PointerEventData eventData)
        {
            IsDragging = true;
            CancelMotion();
            eventData.eligibleForClick = false;
            TryPoint(eventData, out lastPointer);
        }

        public void OnDrag(PointerEventData eventData)
        {
            if (!content || !TryPoint(eventData, out var point)) return;
            Vector2 delta = point - lastPointer;
            pan += delta;
            lastPointer = point;
            if (smoothMotion)
            {
                float dt = Mathf.Clamp(ReadDeltaTime(), 0.004f, 0.05f);
                Vector2 sample = Vector2.ClampMagnitude(delta / dt, 2600f);
                dragVelocity = Vector2.Lerp(dragVelocity, sample, 0.48f);
                targetPan = pan;
                targetZoom = zoom;
            }
            hasView = true;
            ApplyView();
        }

        public void OnEndDrag(PointerEventData eventData)
        {
            IsDragging = false;
            if (!smoothMotion || dragVelocity.sqrMagnitude < 576f) dragVelocity = Vector2.zero;
        }

        public void OnPointerClick(PointerEventData eventData)
        {
            if (eventData.clickCount == 2 && eventData.pointerPressRaycast.gameObject == gameObject)
            {
                if (smoothMotion) FitAnimated();
                else Fit();
            }
        }

        public bool IsRaycastLocationValid(Vector2 screenPoint, Camera eventCamera)
        {
            if (displayInset <= 0f) return true;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(ViewportRectTransform, screenPoint, eventCamera, out var point))
                return false;
            var rect = ViewportRectTransform.rect;
            var local = point - rect.center;
            var half = rect.size * 0.5f - Vector2.one * displayInset;
            var edge = new Vector2(Mathf.Abs(local.x), Mathf.Abs(local.y)) - half + Vector2.one * displayCorner;
            return Vector2.Max(edge, Vector2.zero).magnitude + Mathf.Min(Mathf.Max(edge.x, edge.y), 0f) <= displayCorner;
        }

        private void Update() => Tick(ReadDeltaTime());

        private float ReadDeltaTime() => DeltaTimeProvider != null ? DeltaTimeProvider() : Time.unscaledDeltaTime;

        private float MinimumZoom() => overviewFrame.HasValue ? Mathf.Min(minZoom, FittedZoom()) : minZoom;

        private float FittedZoom() => NodeGraphViewportMotion.ComputeFittedZoom(
            ViewportRectTransform.rect.size,
            bounds,
            edgePadding,
            minZoom,
            maxZoom,
            presentationScale,
            overviewFrame.HasValue);

        private void BeginFlight(Vector2 goalPan, float goalZoom, float duration)
        {
            dragVelocity = Vector2.zero;
            dampingActive = false;
            flightStartPan = pan;
            flightStartZoom = zoom;
            flightEndPan = goalPan;
            flightEndZoom = goalZoom;
            flightAge = 0f;
            flightDuration = Mathf.Max(0.12f, duration);
            flightActive = true;
            hasView = true;
        }

        private void CancelMotion()
        {
            dampingActive = false;
            flightActive = false;
            dragVelocity = Vector2.zero;
            targetPan = pan;
            targetZoom = zoom;
        }

        private bool TryPoint(PointerEventData data, out Vector2 point)
        {
            Camera cam = data.pressEventCamera ? data.pressEventCamera : data.enterEventCamera;
            return RectTransformUtility.ScreenPointToLocalPointInRectangle(ViewportRectTransform, data.position, cam, out point);
        }

        private void ApplyView()
        {
            if (!content) return;
            pan = NodeGraphViewportMotion.ClampPan(pan, ViewportRectTransform.rect, bounds, EffectiveZoom, edgePadding);
            content.localScale = Vector3.one * EffectiveZoom;
            content.anchoredPosition = pan;
            float relZoom = RelativeZoom;
            if (connections) connections.SetView(pan, EffectiveZoom);
            if (starfield) starfield.SetView(pan, EffectiveZoom, relZoom);
            if (clickVfx) clickVfx.SetView(pan, EffectiveZoom);
            ViewChanged?.Invoke(pan, EffectiveZoom, relZoom);
        }

        private void OnEnable()
        {
            hasView = false;
            IsDragging = false;
            CancelMotion();
        }

        private void OnDisable()
        {
            IsDragging = false;
            CancelMotion();
        }

        private void OnRectTransformDimensionsChange()
        {
            if (content && hasView) ApplyView();
        }
    }
}
