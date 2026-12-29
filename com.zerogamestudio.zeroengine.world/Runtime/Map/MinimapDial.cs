using UnityEngine;

namespace ZeroEngine.World.Map
{
    /// <summary>Signed, north-up dial coordinates. The inscribed circle maps to the square viewport.</summary>
    public static class MinimapDial
    {
        public static bool TryGetPoint(Rect bounds, Vector2 local, out Vector2 point, float radiusFraction = 1f)
        {
            point = default;
            if (!(bounds.width > 0 && bounds.height > 0 && radiusFraction > 0 && radiusFraction <= 1)) return false;
            float radius = .5f * Mathf.Min(bounds.width, bounds.height) * radiusFraction;
            if (!(radius > 0 && radius < float.PositiveInfinity)) return false;
            var p = (local - bounds.center) / radius;
            if (!(p.sqrMagnitude <= 1f)) return false;
            point = p;
            return true;
        }

        /// <summary>UI adapter. Use the event camera associated with the canvas, or null for screen overlay.</summary>
        public static bool TryScreenPoint(RectTransform surface, Vector2 screen, Camera camera, out Vector2 point,
            float radiusFraction = 1f)
        {
            point = default;
            return surface && RectTransformUtility.ScreenPointToLocalPointInRectangle(surface, screen, camera, out var local)
                && TryGetPoint(surface.rect, local, out point, radiusFraction);
        }

        public static bool TryWorldPoint(WorldMapViewportState viewport, Vector2 point, out Vector3 world)
        {
            world = default;
            if (viewport == null || !(point.sqrMagnitude <= 1f) || !(viewport.Zoom > 0)) return false;
            var offset = new Vector3(point.x, 0, point.y) * viewport.Zoom;
            var result = viewport.CenterWorldPosition + Quaternion.AngleAxis(viewport.RotationDegrees, Vector3.up) * offset;
            if (!(result.sqrMagnitude < float.PositiveInfinity)) return false;
            world = result;
            return true;
        }
    }

    /// <summary>Per-surface, caller-clocked wheel response. Additional notches accumulate at the goal.</summary>
    public struct MinimapZoom
    {
        private float _start, _goal, _elapsed, _last;
        public bool Moving { get; private set; }

        public bool Tick(WorldMapViewportState viewport, float wheel, float step, float duration, float deltaTime)
        {
            if (viewport == null || !(viewport.Zoom > 0 && viewport.Zoom < float.PositiveInfinity))
            {
                Moving = false;
                return false;
            }
            // A direct zoom, including a restore, has priority over unfinished interpolation.
            float before = viewport.Zoom;
            if (Moving && _last != before) Moving = false;
            if (Mathf.Abs(wheel) > .01f && Mathf.Abs(wheel) < float.PositiveInfinity &&
                step > 0 && step < float.PositiveInfinity)
            {
                float from = Moving ? _goal : before;
                float next = Mathf.Clamp(from + (wheel > 0 ? -step : step), viewport.MinZoom, viewport.MaxZoom);
                if (next != from)
                {
                    _start = before;
                    _goal = next;
                    _elapsed = 0;
                    Moving = _goal != before;
                }
            }
            if (!Moving) return false;
            if (deltaTime > 0 && deltaTime < float.PositiveInfinity) _elapsed += deltaTime;
            float t = duration > 0 && duration < float.PositiveInfinity ? Mathf.Clamp01(_elapsed / duration) : 1f;
            float k = 1f - t;
            viewport.SetZoom(t >= 1f ? _goal : Mathf.Lerp(_start, _goal, 1f - k * k * k));
            _last = viewport.Zoom;
            Moving = t < 1f && _last != _goal;
            return before != _last;
        }
    }
}
