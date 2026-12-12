using UnityEngine;

namespace ZeroEngine.UI.NodeGraph
{
    /// <summary>Pure deterministic pan/zoom/fit camera math for 2D node-graph viewports.</summary>
    public static class NodeGraphViewportMotion
    {
        /// <summary>Adjusts pan so that <paramref name="cursor"/> remains anchored to the same graph coordinate when zooming.</summary>
        public static Vector2 ZoomAround(Vector2 pan, Vector2 cursor, float fromZoom, float toZoom)
        {
            return cursor - (cursor - pan) * (toZoom / Mathf.Max(0.001f, fromZoom));
        }

        /// <summary>Clamps pan inside <paramref name="viewport"/> with <paramref name="padding"/>, centering axes smaller than the viewport.</summary>
        public static Vector2 ClampPan(Vector2 pan, Rect viewport, Rect bounds, float zoom, float padding)
        {
            float x = ClampAxis(pan.x, viewport.xMin, viewport.xMax, bounds.xMin * zoom, bounds.xMax * zoom, padding);
            float y = ClampAxis(pan.y, viewport.yMin, viewport.yMax, bounds.yMin * zoom, bounds.yMax * zoom, padding);
            return new Vector2(x, y);
        }

        /// <summary>Computes the zoom level that fits <paramref name="bounds"/> comfortably inside <paramref name="viewportSize"/>.</summary>
        public static float ComputeFittedZoom(
            Vector2 viewportSize,
            Rect bounds,
            float edgePadding,
            float minZoom,
            float maxZoom,
            float presentationScale = 1f,
            bool allowBelowMinForOverview = false)
        {
            float safeScale = Mathf.Max(0.001f, presentationScale);
            float safeMin = Mathf.Max(0.01f, minZoom);
            float safeMax = Mathf.Max(safeMin, maxZoom);
            Vector2 available = Vector2.Max(viewportSize - Vector2.one * (Mathf.Max(0f, edgePadding) * 2f), Vector2.one);
            float fit = Mathf.Min(available.x / Mathf.Max(1f, bounds.width), available.y / Mathf.Max(1f, bounds.height));
            float lowerBound = allowBelowMinForOverview ? 0.01f : safeMin;
            return Mathf.Clamp(Mathf.Min(1f, fit / safeScale), lowerBound, safeMax);
        }

        /// <summary>Computes target pan and zoom to frame a sub-region inside <paramref name="viewportRect"/>.</summary>
        public static void ComputeFocusTarget(
            Rect viewportRect,
            Rect totalBounds,
            Rect region,
            float edgePadding,
            float minZoom,
            float maxZoom,
            float presentationScale,
            float marginMultiplier,
            float maxFocusZoom,
            out Vector2 goalPan,
            out float goalZoom)
        {
            float safeScale = Mathf.Max(0.001f, presentationScale);
            float safeMin = Mathf.Max(0.01f, minZoom);
            float safeMax = Mathf.Max(safeMin, maxZoom);
            Vector2 available = Vector2.Max(viewportRect.size - Vector2.one * (Mathf.Max(0f, edgePadding) * 2f), Vector2.one);
            float width = Mathf.Max(140f, region.width * Mathf.Max(1f, marginMultiplier));
            float height = Mathf.Max(140f, region.height * Mathf.Max(1f, marginMultiplier));
            float fit = Mathf.Min(available.x / width, available.y / height);
            goalZoom = Mathf.Clamp(fit / safeScale, safeMin, Mathf.Min(safeMax, Mathf.Max(safeMin, maxFocusZoom)));
            goalPan = ClampPan(
                viewportRect.center - region.center * (goalZoom * safeScale),
                viewportRect,
                totalBounds,
                goalZoom * safeScale,
                edgePadding);
        }

        private static float ClampAxis(float value, float viewMin, float viewMax, float min, float max, float padding)
        {
            float low = viewMax - padding - max;
            float high = viewMin + padding - min;
            return low > high ? (viewMin + viewMax - min - max) * 0.5f : Mathf.Clamp(value, low, high);
        }
    }
}
