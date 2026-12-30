using UnityEngine;

namespace ZeroEngine.UI.Hud
{
    /// <summary>Safe rectangle in the coordinate system of a full-screen RectTransform.</summary>
    public readonly struct HudViewport
    {
        public Rect Canvas { get; }
        public Rect Safe { get; }

        public HudViewport(Rect canvas, Rect screenSafeArea, Vector2 screenSize)
        {
            Canvas = canvas;
            if (screenSize.x <= 0 || screenSize.y <= 0 || screenSafeArea.width <= 0 || screenSafeArea.height <= 0)
            {
                Safe = canvas;
                return;
            }
            Vector2 lo = screenSafeArea.min / screenSize;
            Vector2 hi = screenSafeArea.max / screenSize;
            var safe = Rect.MinMaxRect(Mathf.Lerp(canvas.xMin, canvas.xMax, lo.x),
                Mathf.Lerp(canvas.yMin, canvas.yMax, lo.y), Mathf.Lerp(canvas.xMin, canvas.xMax, hi.x),
                Mathf.Lerp(canvas.yMin, canvas.yMax, hi.y));
            Safe = safe.width > 0 && safe.height > 0 ? safe : canvas;
        }

        /// <summary>Place a rectangle by its own pivot relative to an anchor in the safe area.</summary>
        public Rect Place(Vector2 anchor, Vector2 pivot, Vector2 offset, Vector2 size)
        {
            size = Vector2.Min(Safe.size, Vector2.Max(Vector2.zero, size));
            Vector2 desired = Rect.NormalizedToPoint(Safe, anchor) + offset - Vector2.Scale(size, pivot);
            Vector2 min = Vector2.Max(Safe.min, Vector2.Min(desired, Safe.max - size));
            return new Rect(min, size);
        }

        public void Apply(RectTransform target, Rect box)
        {
            if (!target) return;
            // Keep authored anchors and pivots, including stretched children.
            target.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, box.width);
            target.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, box.height);
            Vector2 anchor = target.anchorMin + Vector2.Scale(target.anchorMax - target.anchorMin, target.pivot);
            target.anchoredPosition = Rect.NormalizedToPoint(box, target.pivot) - Rect.NormalizedToPoint(Canvas, anchor);
        }

        /// <summary>Insets in canvas units, in left, bottom, right, top order.</summary>
        public Rect NormalizedInset(Vector4 margins)
        {
            margins = Vector4.Max(Vector4.zero, margins);
            Vector2 lo = Rect.PointToNormalized(Canvas, Safe.min + new Vector2(margins.x, margins.y));
            Vector2 hi = Rect.PointToNormalized(Canvas, Safe.max - new Vector2(margins.z, margins.w));
            return hi.x > lo.x && hi.y > lo.y ? Rect.MinMaxRect(lo.x, lo.y, hi.x, hi.y) : default;
        }

        public static Rect Expand(Rect box, float padding)
        {
            if (box.width <= 0f || box.height <= 0f) return default;
            padding = Mathf.Max(0f, padding);
            return Rect.MinMaxRect(box.xMin - padding, box.yMin - padding, box.xMax + padding, box.yMax + padding);
        }

        public static bool IsObscured(Vector2 point, System.ReadOnlySpan<Rect> avoid)
        {
            foreach (Rect area in avoid)
                if (area.Contains(point)) return true;
            return false;
        }

        /// <summary>Try both sides of an unchanged point against all protected regions. Empty regions are ignored.</summary>
        public bool TrySideLabel(Vector2 point, Vector2 size, float gap, System.ReadOnlySpan<Rect> avoid, out Rect result)
        {
            result = default;
            if (size.x <= 0f || size.y <= 0f || size.y > Safe.height) return false;
            float y = Mathf.Clamp(point.y - .5f * size.y, Safe.yMin, Safe.yMax - size.y);
            gap = Mathf.Max(0f, gap);
            for (int side = 0; side < 2; ++side)
            {
                float left = side == 0 ? point.x + gap : point.x - gap - size.x;
                if (left < Safe.xMin || left + size.x > Safe.xMax) continue;
                var box = new Rect(left, y, size.x, size.y);
                bool blocked = false;
                foreach (Rect area in avoid)
                {
                    if (area.width <= 0 || area.height <= 0 || !box.Overlaps(area)) continue;
                    blocked = true;
                    break;
                }
                if (blocked) continue;
                result = box;
                return true;
            }
            return false;
        }
    }
}
