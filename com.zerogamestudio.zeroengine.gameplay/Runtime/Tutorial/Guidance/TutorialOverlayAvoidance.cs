using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Tutorial.Guidance
{
    /// <summary>Places an overlay around the controls registered by its active guides, in screen pixels.</summary>
    public sealed class TutorialOverlayAvoidance
    {
        private readonly List<TargetScope> scopes = new List<TargetScope>();
        private readonly List<Rect> obstacles = new List<Rect>();
        private readonly Vector3[] corners = new Vector3[4];

        /// <summary>The list is read live. Dispose the registration when its guide ends.</summary>
        public IDisposable RegisterTargets(IReadOnlyList<RectTransform> targets)
        {
            var scope = new TargetScope(this, targets ?? Array.Empty<RectTransform>());
            scopes.Add(scope);
            return scope;
        }

        /// <summary>
        /// Call after sizing the overlay and pass its desired unadjusted anchored position on each layout.
        /// The result preserves its size and returns to the desired position when the controls move or disappear.
        /// </summary>
        public Vector2 GetPosition(RectTransform overlay, Vector2 preferred, float padding = 16f, float screenInset = 16f)
        {
            if (scopes.Count == 0 || !overlay || !(overlay.parent is RectTransform parent)) return preferred;

            obstacles.Clear();
            foreach (var scope in scopes)
            {
                for (int i = 0; i < scope.Targets.Count; i++)
                {
                    var target = scope.Targets[i];
                    if (!target || !target.gameObject.activeInHierarchy || target.IsChildOf(overlay)) continue;
                    var rect = TutorialTargetProjection.ScreenRect(target, TutorialTargetProjection.UICamera(target), corners);
                    if (rect.width > 0 && rect.height > 0) obstacles.Add(rect);
                }
            }
            if (obstacles.Count == 0) return preferred;

            var camera = TutorialTargetProjection.UICamera(overlay);
            var translation = parent.TransformVector((Vector3)(preferred - overlay.anchoredPosition));
            var panel = TutorialTargetProjection.ScreenRect(overlay, camera, corners, translation);
            var bounds = Screen.safeArea;
            if (bounds.width <= 0 || bounds.height <= 0) bounds = new Rect(0, 0, Screen.width, Screen.height);
            float inset = Mathf.Max(0, screenInset);
            float insetX = Mathf.Min(inset, Mathf.Max(0, (bounds.width - panel.width) * .5f));
            float insetY = Mathf.Min(inset, Mathf.Max(0, (bounds.height - panel.height) * .5f));
            bounds = Rect.MinMaxRect(bounds.xMin + insetX, bounds.yMin + insetY, bounds.xMax - insetX, bounds.yMax - insetY);
            if (!TryGetScreenOffset(panel, bounds, obstacles, padding, out var offset) || offset == Vector2.zero) return preferred;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, panel.center, camera, out var from) ||
                !RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, panel.center + offset, camera, out var to))
                return preferred;
            return preferred + (to - from);
        }

        /// <summary>
        /// Prefer vertical movement on the same edge. If that column is full, use the nearest clear position.
        /// Relax padding before accepting failure. No fit leaves the authored rectangle in place.
        /// </summary>
        public static bool TryGetScreenOffset(Rect panel, Rect available, IReadOnlyList<Rect> targets, float padding, out Vector2 offset)
        {
            offset = Vector2.zero;
            if (targets == null || targets.Count == 0 || panel.width <= 0 || panel.height <= 0) return true;
            if (IsClear(panel.position, panel.size, targets, 0)) return true;
            if (panel.width > available.width || panel.height > available.height) return false;

            float gap = Mathf.Max(0, padding);
            return TryPlace(panel, available, targets, gap, out offset) ||
                (gap > 0 && TryPlace(panel, available, targets, 0, out offset));
        }

        private static bool TryPlace(Rect panel, Rect bounds, IReadOnlyList<Rect> targets, float gap, out Vector2 offset)
        {
            var home = panel.position;
            var best = home;
            float bestDistance = float.PositiveInfinity;
            // A nearest clear rectangle either keeps its desired coordinate or touches an obstacle edge.
            int candidates = 1 + 2 * targets.Count;
            for (int i = 0; i < candidates; i++)
            {
                float x = Coordinate(i, home.x, panel.width, bounds.xMin, bounds.xMax, targets, gap, true);
                for (int j = 0; j < candidates; j++)
                {
                    float y = Coordinate(j, home.y, panel.height, bounds.yMin, bounds.yMax, targets, gap, false);
                    var point = new Vector2(x, y);
                    float distance = (point - home).sqrMagnitude;
                    if (distance > bestDistance || !IsClear(point, panel.size, targets, gap)) continue;
                    // Stable ties prefer down, then left, independent of the order of the controls.
                    if (distance == bestDistance && (y > best.y || y == best.y && x >= best.x)) continue;
                    bestDistance = distance;
                    best = point;
                }
                if (i == 0 && !float.IsPositiveInfinity(bestDistance)) break;
            }
            offset = best - home;
            return !float.IsPositiveInfinity(bestDistance);
        }

        private static float Coordinate(int index, float home, float length, float min, float max,
            IReadOnlyList<Rect> targets, float gap, bool horizontal)
        {
            float value = home;
            if (index > 0)
            {
                Rect target = targets[(index - 1) / 2];
                bool before = (index & 1) != 0;
                value = before
                    ? (horizontal ? target.xMin : target.yMin) - gap - length
                    : (horizontal ? target.xMax : target.yMax) + gap;
            }
            return Mathf.Clamp(value, min, max - length);
        }

        private static bool IsClear(Vector2 origin, Vector2 size, IReadOnlyList<Rect> targets, float gap)
        {
            for (int i = 0; i < targets.Count; i++)
            {
                var target = targets[i];
                if (target.width <= 0 || target.height <= 0) continue;
                if (origin.x > target.xMin - gap - size.x && origin.x < target.xMax + gap &&
                    origin.y > target.yMin - gap - size.y && origin.y < target.yMax + gap) return false;
            }
            return true;
        }

        private sealed class TargetScope : IDisposable
        {
            private TutorialOverlayAvoidance owner;
            internal readonly IReadOnlyList<RectTransform> Targets;

            internal TargetScope(TutorialOverlayAvoidance owner, IReadOnlyList<RectTransform> targets)
            {
                this.owner = owner;
                Targets = targets;
            }

            public void Dispose()
            {
                owner?.scopes.Remove(this);
                owner = null;
            }
        }
    }
}
