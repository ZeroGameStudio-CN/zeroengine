using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ZeroEngine.UI
{
    /// <summary>Per-scroll-view follow state. Only directional navigation or explicit restoration requests a reveal.</summary>
    [DisallowMultipleComponent, RequireComponent(typeof(ScrollRect))]
    public sealed class ScrollFocus : MonoBehaviour, IScrollHandler, IBeginDragHandler
    {
        [SerializeField] private Vector2 padding = new(24f, 24f);
        [SerializeField, Min(0f)] private float duration = .12f;
        private readonly Vector3[] corners = new Vector3[4];
        private ScrollRect view;
        private RectTransform target;
        private Vector2 start, goal;
        private float elapsed;
        private bool moving;
        private bool trackSelection;
        private EventSystem trackedEvents;
        private ScrollFocusHandle horizontalHandle, verticalHandle;
        private Scrollbar syncedHorizontalScrollbar, syncedVerticalScrollbar;
        private bool syncedHorizontalAxis, syncedVerticalAxis, hasSyncedAxes;
        [System.ThreadStatic] private static Vector3[] viewCorners;

        public Vector2 Padding { get => padding; set => padding = value; }
        public float Duration { get => duration; set => duration = Mathf.Max(0f, value); }
        public RectTransform Target => target;

        /// <summary>Reveal through nested lists up to and including scope. No effect on unrelated scroll views.</summary>
        public static void RevealSelection(Selectable selection, Transform scope, bool immediate = false) =>
            RevealSelection(selection, scope, immediate, EventSystem.current);

        public static void RevealSelection(Selectable selection, Transform scope, bool immediate, EventSystem events)
        {
            if (!selection || !scope || !selection.transform.IsChildOf(scope) ||
                selection.transform is not RectTransform rect) return;
            for (var p = rect.parent; p && p.IsChildOf(scope); p = p.parent)
            {
                if (!p.TryGetComponent<ScrollRect>(out var scroll) || !scroll.isActiveAndEnabled ||
                    !scroll.content || !rect.IsChildOf(scroll.content)) continue;
                if (!p.TryGetComponent<ScrollFocus>(out var follow))
                    follow = p.gameObject.AddComponent<ScrollFocus>();
                follow.Reveal(rect, immediate, events);
            }
        }

        public void Reveal(RectTransform item, bool immediate = false) =>
            Reveal(item, immediate, EventSystem.current);

        public void Reveal(RectTransform item, bool immediate, EventSystem events)
        {
            if (!isActiveAndEnabled) return;
            if (!view) view = GetComponent<ScrollRect>();
            Cancel();
            if (!IsValid(item)) return;
            target = item;
            trackedEvents = events;
            trackSelection = events && events.currentSelectedGameObject == item.gameObject;
            BindHandle(ref horizontalHandle, view.horizontalScrollbar);
            BindHandle(ref verticalHandle, view.verticalScrollbar);
            view.StopMovement();
            if (immediate) Advance(0f, true);
        }

        public void Cancel()
        {
            moving = false;
            target = null;
            trackedEvents = null;
            trackSelection = false;
        }

        private void BindHandle(ref ScrollFocusHandle handle, Scrollbar bar)
        {
            if (handle && bar && handle.gameObject == bar.gameObject && handle.Owner == this) return;
            if (handle && handle.Owner == this) handle.Owner = null;
            handle = null;
            if (!bar) return;
            if (!bar.TryGetComponent(out handle)) handle = bar.gameObject.AddComponent<ScrollFocusHandle>();
            handle.Owner = this;
        }

        public void OnBeginDrag(PointerEventData eventData) => TakeOver();
        public void OnScroll(PointerEventData eventData) => TakeOver();

        private void OnEnable() => BindScrollbars();

        internal void BindScrollbars()
        {
            if (!view) view = GetComponent<ScrollRect>();
            if (!view) return;

            bool verticalChanged = !hasSyncedAxes || syncedVerticalAxis != view.vertical ||
                                   syncedVerticalScrollbar != view.verticalScrollbar;
            bool horizontalChanged = !hasSyncedAxes || syncedHorizontalAxis != view.horizontal ||
                                     syncedHorizontalScrollbar != view.horizontalScrollbar;
            if (verticalChanged && view.verticalScrollbar)
                view.verticalScrollbar.interactable = view.vertical;
            if (horizontalChanged && view.horizontalScrollbar)
                view.horizontalScrollbar.interactable = view.horizontal;

            syncedVerticalAxis = view.vertical;
            syncedHorizontalAxis = view.horizontal;
            syncedVerticalScrollbar = view.verticalScrollbar;
            syncedHorizontalScrollbar = view.horizontalScrollbar;
            hasSyncedAxes = true;

            BindHandle(ref horizontalHandle, view.horizontalScrollbar);
            BindHandle(ref verticalHandle, view.verticalScrollbar);
        }

        private void OnDisable()
        {
            Cancel();
            hasSyncedAxes = false;
            syncedHorizontalScrollbar = null;
            syncedVerticalScrollbar = null;
            BindHandle(ref horizontalHandle, null);
            BindHandle(ref verticalHandle, null);
        }

        /// <summary>Yield the current chain to a pointer, scrollbar or analog input, until another reveal.</summary>
        public void TakeOver()
        {
            Cancel();
            var owner = GetComponentInParent<UIFocusScope>();
            if (owner) owner.ManualScroll(GetComponent<ScrollRect>());
            if (owner && transform == owner.transform) return;
            for (var p = transform.parent; p; p = p.parent)
            {
                if (p.TryGetComponent<ScrollFocus>(out var follow)) follow.Cancel();
                if (owner && p == owner.transform) break;
            }
        }

        /// <summary>Returns true when the ScrollRect has scrollable overflow on at least one enabled axis.</summary>
        public static bool HasOverflow(ScrollRect scroll, out bool vertical, out bool horizontal, float epsilon = 0.01f)
        {
            vertical = false;
            horizontal = false;
            if (!scroll || !scroll.isActiveAndEnabled || !scroll.content) return false;
            var viewport = scroll.viewport ? scroll.viewport : (RectTransform)scroll.transform;
            if (viewport.rect.width <= epsilon || viewport.rect.height <= epsilon) return false;
            var bounds = BoundsIn(scroll.content, viewport, viewCorners ??= new Vector3[4]);
            horizontal = scroll.horizontal && bounds.size.x - viewport.rect.width > epsilon;
            vertical = scroll.vertical && bounds.size.y - viewport.rect.height > epsilon;
            return vertical || horizontal;
        }

        /// <summary>Checks active state, scrollable overflow, and CanvasGroup visibility/interactability up to scope.</summary>
        public static bool IsUsable(ScrollRect scroll, Transform scope = null, float epsilon = 0.01f)
        {
            if (!scroll || !scroll.isActiveAndEnabled || !scroll.content) return false;
            if (scope && !scroll.transform.IsChildOf(scope)) return false;
            if (!HasOverflow(scroll, out _, out _, epsilon)) return false;
            for (var current = scroll.transform; current; current = current.parent)
            {
                if (current.TryGetComponent<CanvasGroup>(out var group) && group.isActiveAndEnabled)
                {
                    if (group.alpha <= 0f || !group.interactable) return false;
                    if (group.ignoreParentGroups) break;
                }
                if (scope && current == scope) break;
            }
            return true;
        }

        /// <summary>Scrolls along the view's primary overflowing axis (vertical preferred, else horizontal).</summary>
        public static bool ScrollByAxis(ScrollRect scroll, float distance)
        {
            if (Mathf.Approximately(distance, 0f) || !HasOverflow(scroll, out bool vertical, out bool horizontal))
                return false;
            return ScrollBy(scroll, (vertical ? Vector2.up : Vector2.right) * distance);
        }

        /// <summary>Distance in viewport units, positive right/up. Map the player's input and time in the host.</summary>
        public static bool ScrollBy(ScrollRect scroll, Vector2 distance)
        {
            if (!scroll || !scroll.isActiveAndEnabled || !scroll.content ||
                distance.sqrMagnitude < .000001f) return false;
            var viewport = scroll.viewport ? scroll.viewport : (RectTransform)scroll.transform;
            if (viewport.rect.width <= .01f || viewport.rect.height <= .01f) return false;
            var bounds = BoundsIn(scroll.content, viewport, viewCorners ??= new Vector3[4]);
            float width = bounds.size.x - viewport.rect.width;
            float height = bounds.size.y - viewport.rect.height;
            bool x = scroll.horizontal && width > .01f && !Mathf.Approximately(distance.x, 0);
            bool y = scroll.vertical && height > .01f && !Mathf.Approximately(distance.y, 0);
            if (!x && !y) return false;
            var before = scroll.normalizedPosition;
            float nextX = x ? Mathf.Clamp01(before.x + distance.x / width) : before.x;
            float nextY = y ? Mathf.Clamp01(before.y + distance.y / height) : before.y;
            if (Mathf.Approximately(nextX, before.x) && Mathf.Approximately(nextY, before.y))
                return false;
            if (!scroll.TryGetComponent<ScrollFocus>(out var follow))
                follow = scroll.gameObject.AddComponent<ScrollFocus>();
            follow.TakeOver();
            scroll.StopMovement();
            if (x) scroll.horizontalNormalizedPosition = nextX;
            if (y) scroll.verticalNormalizedPosition = nextY;
            return scroll.normalizedPosition != before;
        }

        public static bool OverlapsViewport(ScrollRect scroll, RectTransform item)
        {
            if (!scroll || !scroll.content || !item || !item.IsChildOf(scroll.content)) return false;
            var viewport = scroll.viewport ? scroll.viewport : (RectTransform)scroll.transform;
            return viewport.rect.Overlaps(BoundsIn(item, viewport, viewCorners ??= new Vector3[4]));
        }

        private bool IsValid(RectTransform item) =>
            view && view.isActiveAndEnabled && view.content && item && item.gameObject.activeInHierarchy &&
            item != view.content && item.IsChildOf(view.content);

        private void LateUpdate()
        {
            BindScrollbars();
            if (!target) { if (!ReferenceEquals(target, null)) Cancel(); return; }
            Advance(Time.unscaledDeltaTime, false);
        }

        private void Advance(float dt, bool immediate)
        {
            if (!IsValid(target) || (trackSelection && (!trackedEvents ||
                trackedEvents.currentSelectedGameObject != target.gameObject)))
            {
                Cancel();
                return;
            }

            var content = view.content;
            var viewport = view.viewport ? view.viewport : (RectTransform)view.transform;
            if (viewport.rect.width <= 0f || viewport.rect.height <= 0f) return;

            var current = content.anchoredPosition;
            var destination = current + CalculateDelta(viewport, content);
            if ((destination - current).sqrMagnitude < .0001f)
            {
                moving = false;
                return;
            }
            if (immediate || duration <= 0f)
            {
                content.anchoredPosition = destination;
                moving = false;
                return;
            }

            if (!moving)
            {
                start = current;
                elapsed = 0f;
                moving = true;
            }
            // Dynamic layout or animated highlights can change the end point without restarting the easing.
            goal = destination;
            elapsed += dt;
            float t = Mathf.Clamp01(elapsed / duration);
            content.anchoredPosition = Vector2.LerpUnclamped(start, goal, Mathf.SmoothStep(0f, 1f, t));
            if (t >= 1f) moving = false;
        }

        private Vector2 CalculateDelta(RectTransform viewport, RectTransform content)
        {
            // Work in the content parent's coordinates. AnchoredPosition is a translation in this space.
            var parent = content.parent;
            var outer = BoundsIn(viewport, parent);
            var list = BoundsIn(content, parent);
            var item = BoundsIn(target, parent);
            bool x = view.horizontal && list.width > outer.width + .01f;
            bool y = view.vertical && list.height > outer.height + .01f;
            if (!x && !y) return Vector2.zero;

            Vector2 delta = new(
                x ? Offset(outer.xMin, outer.xMax, item.xMin, item.xMax, padding.x) : 0f,
                y ? Offset(outer.yMin, outer.yMax, item.yMin, item.yMax, padding.y) : 0f);

            // A rotated / oversized viewport can extend beyond the actual display or its safe area.
            var canvas = view.GetComponentInParent<Canvas>()?.rootCanvas;
            if (canvas && canvas.renderMode != RenderMode.WorldSpace)
            {
                Rect safe = canvas.pixelRect;
                if (canvas.targetDisplay == 0)
                {
                    var device = Screen.safeArea;
                    if (device.width > 0f && device.height > 0f)
                        safe = Rect.MinMaxRect(Mathf.Max(safe.xMin, device.xMin), Mathf.Max(safe.yMin, device.yMin),
                            Mathf.Min(safe.xMax, device.xMax), Mathf.Min(safe.yMax, device.yMax));
                }
                if (safe.width > 0f && safe.height > 0f)
                    delta = FitScreen(canvas, parent, safe, delta, x, y);
            }
            if (x) delta.x = Mathf.Clamp(delta.x, outer.xMax - list.xMax, outer.xMin - list.xMin);
            if (y) delta.y = Mathf.Clamp(delta.y, outer.yMax - list.yMax, outer.yMin - list.yMin);
            return delta;
        }

        private Vector2 FitScreen(Canvas canvas, Transform parent, Rect safe, Vector2 delta, bool x, bool y)
        {
            var camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            target.GetWorldCorners(corners);
            Vector2 origin = RectTransformUtility.WorldToScreenPoint(camera, corners[0]);
            Vector2 right = x ? RectTransformUtility.WorldToScreenPoint(camera,
                corners[0] + parent.TransformVector(Vector3.right)) - origin : Vector2.zero;
            Vector2 up = y ? RectTransformUtility.WorldToScreenPoint(camera,
                corners[0] + parent.TransformVector(Vector3.up)) - origin : Vector2.zero;
            var min = origin;
            var max = origin;
            for (int i = 1; i < corners.Length; ++i)
            {
                var p = RectTransformUtility.WorldToScreenPoint(camera, corners[i]);
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }

            // Intersect the possible translations along a tilted single axis before clamping.
            if (!x || !y)
            {
                Vector2 axis = x ? right : up;
                float lo = float.NegativeInfinity, hi = float.PositiveInfinity;
                Intersect(ref lo, ref hi, axis.x, safe.xMin - min.x, safe.xMax - max.x);
                Intersect(ref lo, ref hi, axis.y, safe.yMin - min.y, safe.yMax - max.y);
                if (lo <= hi)
                {
                    if (x) delta.x = Mathf.Clamp(delta.x, lo, hi);
                    else delta.y = Mathf.Clamp(delta.y, lo, hi);
                }
                return delta;
            }

            var shift = right * delta.x + up * delta.y;
            float dx = Offset(safe.xMin, safe.xMax, min.x + shift.x, max.x + shift.x, 0f);
            float dy = Offset(safe.yMin, safe.yMax, min.y + shift.y, max.y + shift.y, 0f);
            float determinant = right.x * up.y - right.y * up.x;
            if (Mathf.Abs(determinant) > 1e-6f)
                delta += new Vector2(dx * up.y - dy * up.x, dy * right.x - dx * right.y) / determinant;
            return delta;
        }

        private static void Intersect(ref float lo, ref float hi, float axis, float a, float b)
        {
            if (Mathf.Abs(axis) < .0001f) return;
            if (a > b) a = b = (a + b) * .5f;
            if (axis < 0f) (a, b) = (b, a);
            lo = Mathf.Max(lo, a / axis);
            hi = Mathf.Min(hi, b / axis);
        }

        private static float Offset(float min, float max, float start, float end, float inset)
        {
            float spare = max - min - (end - start);
            if (spare <= 0f) return (min + max - start - end) * .5f;
            inset = Mathf.Clamp(inset, 0f, spare * .5f);
            return Mathf.Clamp(0f, min + inset - start, max - inset - end);
        }

        private Rect BoundsIn(RectTransform rect, Transform space) => BoundsIn(rect, space, corners);

        private static Rect BoundsIn(RectTransform rect, Transform space, Vector3[] corners)
        {
            rect.GetWorldCorners(corners);
            var mat = space.worldToLocalMatrix;
            Vector2 min = mat.MultiplyPoint3x4(corners[0]);
            Vector2 max = min;
            for (int i = 1; i < corners.Length; i++)
            {
                Vector2 p = mat.MultiplyPoint3x4(corners[i]);
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }
            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }
    }
}
