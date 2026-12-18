using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ZeroEngine.UI
{
    /// <summary>Finds directional neighbors for one uGUI hierarchy using symmetric edge-interval spatial scoring.</summary>
    public sealed class DirectionalFocusNavigation
    {
        private const float BeamOverlapRatio = 0.35f;
        private const float WrapMinWalkerCoverage = 0.15f;
        private const float OffRowOverlapRatio = 0.10f;
        private const float EdgeConeSlope = 2.5f;
        private const float NearBeamOverrideRatio = 4.0f;
        private const float StrongHeaderOverrideRatio = 8.0f;

        private readonly Transform root;
        private readonly Predicate<Selectable> include;
        private readonly bool wrapAround;
        private readonly List<Selectable> selectables = new();
        private readonly List<Entry> entries = new();
        private readonly List<WrapCandidate> wrapPool = new();
        private readonly List<ScrollRect> deadScrolls = new();
        private readonly Dictionary<ScrollRect, Selectable> scrollFocus = new();
        private readonly Dictionary<ScrollRect, Rect> viewportBounds = new();
        private readonly HashSet<Selectable> visited = new();
        private readonly Vector3[] corners = new Vector3[4];

        public DirectionalFocusNavigation(Transform root, bool wrapAround = false, Predicate<Selectable> include = null)
            : this(root, wrapAround, include, true) { }

        /// <summary>
        /// Compatibility constructor. Overlapping wide/narrow rows are now natively prioritized by symmetric interval projection.
        /// </summary>
        public DirectionalFocusNavigation(Transform root, bool wrapAround, Predicate<Selectable> include,
            bool preferOverlappingRows)
        {
            _ = preferOverlappingRows;
            this.root = root ? root : throw new ArgumentNullException(nameof(root));
            this.include = include;
            this.wrapAround = wrapAround;
        }

        public bool CanFocus(Selectable candidate) =>
            root && candidate && candidate.isActiveAndEnabled && candidate.IsInteractable() &&
            (candidate.transform == root || candidate.transform.IsChildOf(root)) &&
            HasNonCollapsedScale(candidate.transform) &&
            (include?.Invoke(candidate) ?? (candidate.navigation.mode != Navigation.Mode.None));

        /// <summary>Handle a resolved navigation intent. Pointer, text editing and analog scrolling stay with the host.</summary>
        public bool TryMove(Selectable current, MoveDirection direction, Selectable preferred = null,
            bool reveal = true)
        {
            var events = EventSystem.current;
            if (!events || events.alreadySelecting || !current || events.currentSelectedGameObject != current.gameObject)
                return false;
            var next = FindNext(current, direction, preferred);
            if (!next) return false;
            next.Select();
            if (!next || !events || EventSystem.current != events ||
                events.currentSelectedGameObject != next.gameObject || !CanFocus(next))
                return false;
            RecordMove(current, next);
            if (reveal) ScrollFocus.RevealSelection(next, root);
            return true;
        }

        public Selectable FindNext(Selectable current, MoveDirection direction, Selectable preferred = null)
        {
            if (!CanFocus(current) || direction == MoveDirection.None)
                return null;
            if (preferred != current && CanFocus(preferred))
                return preferred;

            bool horizontal = direction is MoveDirection.Left or MoveDirection.Right;
            float sign = direction is MoveDirection.Left or MoveDirection.Down ? -1f : 1f;
            Matrix4x4 toLocal = ResolveToLocalMatrix();
            Rect originBounds = GetBounds(current.transform, toLocal);
            ScrollRect originScroll = FindScroll(current);
            var origin = new Entry(current, originBounds, originScroll);

            Selectable result = null;
            root.GetComponentsInChildren(false, selectables);
            try
            {
                for (int i = 0; i < selectables.Count; i++)
                {
                    var target = selectables[i];
                    if (target == current || !CanFocus(target))
                        continue;
                    entries.Add(new Entry(target, GetBounds(target.transform, toLocal), FindScroll(target)));
                }

                result = SelectBestTarget(origin, horizontal, sign, toLocal);
            }
            finally
            {
                selectables.Clear();
                entries.Clear();
                wrapPool.Clear();
                viewportBounds.Clear();
                visited.Clear();
            }

            if (!result)
                return null;

            var destination = FindScroll(result);
            if (destination && destination != originScroll && scrollFocus.TryGetValue(destination, out var remembered))
            {
                if (CanFocus(remembered) && FindScroll(remembered) == destination)
                {
                    Rect rememberedBounds = GetBounds(remembered.transform, toLocal);
                    if (IsForward(Measure(originBounds, rememberedBounds, horizontal, sign)))
                        return remembered;
                    return result;
                }
                scrollFocus.Remove(destination);
            }

            return result;
        }

        /// <summary>Remembers the last selection when the host moves out of a scroll area.</summary>
        public void RecordMove(Selectable from, Selectable to)
        {
            PruneDeadScrollFocus();
            if (from == to || !CanFocus(from) || !CanFocus(to))
                return;

            var scroll = FindScroll(from);
            if (scroll && scroll != FindScroll(to))
                scrollFocus[scroll] = from;
        }

        public void ClearScrollFocus() => scrollFocus.Clear();

        private Selectable SelectBestTarget(Entry origin, bool horizontal, float sign, Matrix4x4 toLocal)
        {
            Entry bestBeam = default;
            SpatialMetrics bestBeamMetrics = default;
            ScoreKey bestBeamKey = default;
            bool hasBeam = false;

            Entry bestOffAxis = default;
            SpatialMetrics bestOffAxisMetrics = default;
            ScoreKey bestOffAxisKey = default;
            bool hasOffAxis = false;

            for (int i = 0; i < entries.Count; i++)
            {
                var candidate = entries[i];
                if (origin.Scroll && candidate.Scroll && origin.Scroll != candidate.Scroll &&
                    AreSiblingScrollsIncompatible(origin.Scroll, candidate.Scroll, horizontal, sign, toLocal))
                    continue;

                var m = Measure(origin.Bounds, candidate.Bounds, horizontal, sign);
                if (!IsForward(m))
                    continue;

                if (IsInBeam(m))
                {
                    var key = ComputeBeamScore(m, m.CrossCenterOffset);
                    if (!hasBeam || key.IsBetterThan(bestBeamKey))
                    {
                        hasBeam = true;
                        bestBeam = candidate;
                        bestBeamMetrics = m;
                        bestBeamKey = key;
                    }
                }
                else if (IsInEdgeCone(m))
                {
                    var key = ComputeOffAxisScore(m);
                    if (!hasOffAxis || key.IsBetterThan(bestOffAxisKey))
                    {
                        hasOffAxis = true;
                        bestOffAxis = candidate;
                        bestOffAxisMetrics = m;
                        bestOffAxisKey = key;
                    }
                }
            }

            if (hasBeam)
            {
                // Bounded beam dominance: protect strongly aligned wide-gap header/footer bars (8x)
                // while preventing a far-away aligned item from beating a right-next-door off-axis neighbor (4x).
                if (hasOffAxis)
                {
                    float ratio = bestBeamMetrics.OverlapRatio >= 0.90f &&
                                  bestOffAxisMetrics.CrossGap > bestBeamMetrics.OriginSpan * 0.25f
                        ? StrongHeaderOverrideRatio
                        : NearBeamOverrideRatio;
                    if (bestBeamMetrics.PrimaryGap > ratio * Mathf.Max(bestOffAxisKey.Score, bestBeamMetrics.OriginLength))
                        return bestOffAxis.Target;
                }

                return bestBeam.Target;
            }

            // On horizontal wrap at the end of a partial grid row (including zero-spacing grids),
            // wrap within the same row only when the off-row candidate belongs to a sibling row of that grid.
            if (wrapAround && horizontal && hasOffAxis &&
                bestOffAxis.Scroll == origin.Scroll && bestOffAxisMetrics.OverlapRatio < OffRowOverlapRatio &&
                IsSiblingGridRowTarget(origin, bestOffAxis, horizontal, sign))
            {
                var wrappedRow = FindWrapTarget(origin, horizontal, sign);
                if (wrappedRow)
                    return wrappedRow;
            }

            if (hasOffAxis)
                return bestOffAxis.Target;

            if (wrapAround)
                return FindWrapTarget(origin, horizontal, sign);

            return null;
        }

        private bool IsSiblingGridRowTarget(Entry origin, Entry target, bool horizontal, float sign)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                var adj = entries[i];
                if (adj.Scroll != origin.Scroll || adj.Target == target.Target)
                    continue;

                var mUp = Measure(origin.Bounds, adj.Bounds, !horizontal, 1f);
                var mDown = Measure(origin.Bounds, adj.Bounds, !horizontal, -1f);
                if (!((IsForward(mUp) && IsInBeam(mUp)) || (IsForward(mDown) && IsInBeam(mDown))))
                    continue;

                var mRow = Measure(adj.Bounds, target.Bounds, horizontal, sign);
                if (IsForward(mRow) && IsInBeam(mRow))
                    return true;
            }
            return false;
        }

        // Walks backward along same-container in-beam neighbors to locate the opposite endpoint,
        // supporting linear lists, 2D grids (preserving column through wide headers), and diagonal/curved menus.
        // Sorts candidates once by leading edge in reverse direction for early-exit pruning on long lists.
        private Selectable FindWrapTarget(Entry origin, bool horizontal, float forwardSign)
        {
            float reverseSign = -forwardSign;
            wrapPool.Clear();
            for (int i = 0; i < entries.Count; i++)
            {
                var candidate = entries[i];
                if (candidate.Scroll != origin.Scroll)
                    continue;
                var mo = Measure(origin.Bounds, candidate.Bounds, horizontal, reverseSign);
                if (mo.CenterDelta > mo.Epsilon)
                    wrapPool.Add(new WrapCandidate(candidate, mo.TargetMin, mo.TargetMax));
            }

            if (wrapPool.Count == 0)
                return null;

            wrapPool.Sort(WrapCandidateComparer.Instance);
            visited.Clear();
            visited.Add(origin.Target);
            Entry walker = origin;
            int scanStart = 0;

            for (int step = 0; step < wrapPool.Count; step++)
            {
                float walkerMin = PrimaryMin(walker.Bounds, horizontal, reverseSign);
                while (scanStart < wrapPool.Count && wrapPool[scanStart].PrimaryMax < walkerMin - 1e-4f)
                    scanStart++;

                Entry bestStep = default;
                ScoreKey bestKey = default;
                bool found = false;

                for (int i = scanStart; i < wrapPool.Count; i++)
                {
                    var candidate = wrapPool[i].Entry;
                    if (visited.Contains(candidate.Target))
                        continue;

                    var m = Measure(walker.Bounds, candidate.Bounds, horizontal, reverseSign);
                    if (found && m.PrimaryGap > bestKey.Score + m.Epsilon)
                        break; // Pool is sorted by PrimaryMin, so all later items have >= PrimaryGap.

                    if (!IsForward(m) || !IsWrapAligned(m, walker.Bounds, origin.Bounds, candidate.Bounds, horizontal))
                        continue;

                    float originCross = CrossCenterOffset(origin.Bounds, candidate.Bounds, horizontal);
                    var key = ComputeBeamScore(m, originCross);
                    if (!found || key.IsBetterThan(bestKey))
                    {
                        found = true;
                        bestStep = candidate;
                        bestKey = key;
                    }
                }

                if (!found)
                    break;

                visited.Add(bestStep.Target);
                walker = bestStep;
            }

            return walker.Target != origin.Target ? walker.Target : null;
        }

        private bool AreSiblingScrollsIncompatible(ScrollRect originScroll, ScrollRect targetScroll,
            bool horizontal, float sign, Matrix4x4 toLocal)
        {
            if (originScroll.transform.IsChildOf(targetScroll.transform) ||
                targetScroll.transform.IsChildOf(originScroll.transform))
                return false;

            Rect originViewport = GetViewportBounds(originScroll, toLocal);
            Rect targetViewport = GetViewportBounds(targetScroll, toLocal);
            if ((originViewport.width <= 1e-6f && originViewport.height <= 1e-6f) ||
                (targetViewport.width <= 1e-6f && targetViewport.height <= 1e-6f))
                return false;

            var vp = Measure(originViewport, targetViewport, horizontal, sign);
            float minLength = Mathf.Min(vp.OriginLength, vp.TargetLength);
            float eps = Mathf.Max(vp.Epsilon, minLength * 1e-3f);

            // Reject a sibling ScrollRect whose entire viewport sits behind the origin viewport along the move axis.
            if (vp.TargetMax <= vp.OriginMin + eps)
                return true;

            // Allow a sibling ScrollRect whose viewport starts strictly ahead along the move axis.
            if (vp.TargetMin >= vp.OriginMax - eps)
                return false;

            // Allow diagonally-offset sibling ScrollRects whose both primary edges advance with bounded overlap,
            // while still blocking parallel side-by-side columns of mismatched heights (100% overlap / aligned top).
            if (vp.TargetMin > vp.OriginMin + eps &&
                vp.TargetMax > vp.OriginMax + eps &&
                vp.PrimaryOverlap <= minLength * 0.65f + eps)
                return false;

            return vp.CrossOverlap <= eps;
        }

        private Rect GetViewportBounds(ScrollRect scroll, Matrix4x4 toLocal)
        {
            if (viewportBounds.TryGetValue(scroll, out var cached))
                return cached;

            Transform viewport = scroll.viewport ? (Transform)scroll.viewport : scroll.transform;
            Rect bounds = GetBounds(viewport, toLocal);
            viewportBounds[scroll] = bounds;
            return bounds;
        }

        private ScrollRect FindScroll(Selectable selectable)
        {
            for (var parent = selectable.transform; parent; parent = parent.parent)
            {
                if (parent.TryGetComponent<ScrollRect>(out var scroll) && scroll.isActiveAndEnabled &&
                    scroll.content && selectable.transform.IsChildOf(scroll.content))
                    return scroll;
                if (parent == root)
                    break;
            }
            return null;
        }

        private void PruneDeadScrollFocus()
        {
            if (scrollFocus.Count == 0)
                return;

            deadScrolls.Clear();
            foreach (var pair in scrollFocus)
            {
                if (!pair.Key || !pair.Value)
                    deadScrolls.Add(pair.Key);
            }
            for (int i = 0; i < deadScrolls.Count; i++)
                scrollFocus.Remove(deadScrolls[i]);
            deadScrolls.Clear();
        }

        private Matrix4x4 ResolveToLocalMatrix()
        {
            Vector3 scale = root.lossyScale;
            if (Mathf.Abs(scale.x) > 1e-6f && Mathf.Abs(scale.y) > 1e-6f)
                return root.worldToLocalMatrix;

            var canvas = root.GetComponentInParent<Canvas>();
            if (canvas)
            {
                Vector3 cs = canvas.transform.lossyScale;
                if (Mathf.Abs(cs.x) > 1e-6f && Mathf.Abs(cs.y) > 1e-6f)
                    return canvas.transform.worldToLocalMatrix;
            }

            return Matrix4x4.identity;
        }

        private static bool HasNonCollapsedScale(Transform target)
        {
            Vector3 scale = target.lossyScale;
            return Mathf.Abs(scale.x) > 1e-6f && Mathf.Abs(scale.y) > 1e-6f;
        }

        private Rect GetBounds(Transform target, Matrix4x4 toLocal)
        {
            if (target is not RectTransform rect)
                return new Rect((Vector2)toLocal.MultiplyPoint3x4(target.position), Vector2.zero);

            rect.GetWorldCorners(corners);
            Vector2 min = toLocal.MultiplyPoint3x4(corners[0]);
            Vector2 max = min;
            for (int i = 1; i < corners.Length; i++)
            {
                Vector2 point = toLocal.MultiplyPoint3x4(corners[i]);
                min = Vector2.Min(min, point);
                max = Vector2.Max(max, point);
            }
            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }

        private static float PrimaryMin(Rect rect, bool horizontal, float sign)
        {
            if (horizontal)
                return sign > 0f ? rect.xMin : -rect.xMax;
            return sign > 0f ? rect.yMin : -rect.yMax;
        }

        private static float CrossCenterOffset(Rect a, Rect b, bool horizontal) =>
            horizontal
                ? Mathf.Abs(((a.yMin + a.yMax) - (b.yMin + b.yMax)) * 0.5f)
                : Mathf.Abs(((a.xMin + a.xMax) - (b.xMin + b.xMax)) * 0.5f);

        private static SpatialMetrics Measure(Rect a, Rect b, bool horizontal, float sign)
        {
            float a0, a1, b0, b1, u0, u1, v0, v1;
            if (horizontal)
            {
                if (sign > 0f) { a0 = a.xMin; a1 = a.xMax; b0 = b.xMin; b1 = b.xMax; }
                else { a0 = -a.xMax; a1 = -a.xMin; b0 = -b.xMax; b1 = -b.xMin; }
                u0 = a.yMin; u1 = a.yMax;
                v0 = b.yMin; v1 = b.yMax;
            }
            else
            {
                if (sign > 0f) { a0 = a.yMin; a1 = a.yMax; b0 = b.yMin; b1 = b.yMax; }
                else { a0 = -a.yMax; a1 = -a.yMin; b0 = -b.yMax; b1 = -b.yMin; }
                u0 = a.xMin; u1 = a.xMax;
                v0 = b.xMin; v1 = b.xMax;
            }

            float ac = (a0 + a1) * 0.5f;
            float bc = (b0 + b1) * 0.5f;
            float aL = Mathf.Max(0f, a1 - a0);
            float bL = Mathf.Max(0f, b1 - b0);
            float uc = (u0 + u1) * 0.5f;
            float vc = (v0 + v1) * 0.5f;
            float uW = Mathf.Max(0f, u1 - u0);
            float vW = Mathf.Max(0f, v1 - v0);
            float dc = bc - ac;
            float p = Mathf.Max(0f, b0 - a1);
            float primaryOverlap = Mathf.Max(0f, a1 - b0);
            float o = Mathf.Max(0f, Mathf.Min(u1, v1) - Mathf.Max(u0, v0));
            float q = Mathf.Max(0f, Mathf.Max(u0, v0) - Mathf.Min(u1, v1));
            float s = Mathf.Min(uW, vW);
            float c = Mathf.Abs(vc - uc);
            float refScale = Mathf.Max(Mathf.Max(aL, bL), Mathf.Max(Mathf.Max(uW, vW), Mathf.Max(Mathf.Abs(dc), Mathf.Max(p, q))));
            float eps = Mathf.Max(1e-7f, refScale * 1e-4f);
            float r = s > eps ? Mathf.Clamp01(o / s) : (q <= eps ? 1f : 0f);

            return new SpatialMetrics(a0, a1, b0, b1, aL, bL, uW, dc, p, primaryOverlap, o, q, s, c, r, eps);
        }

        private static bool IsForward(SpatialMetrics m)
        {
            if (m.CenterDelta <= m.Epsilon)
                return false;

            float minLen = Mathf.Min(m.OriginLength, m.TargetLength);
            float eps = Mathf.Max(m.Epsilon, minLen * 1e-3f);
            if (m.TargetMin >= m.OriginMax - eps)
                return true;

            if (m.TargetMin <= m.OriginMin + eps || m.TargetMax <= m.OriginMax + eps)
                return false;

            // Strongly cross-aligned stacked/rotated cards may exhibit AABB inflation > 50%;
            // allow up to 75% AABB overlap when center advances meaningfully.
            if (m.OverlapRatio >= 0.50f)
                return m.PrimaryOverlap <= minLen * 0.75f + eps && m.CenterDelta >= minLen * 0.25f - eps;

            // Staggered/off-axis partial overlap stays capped at 50% primary overlap and bounded cross angle.
            return m.PrimaryOverlap <= minLen * 0.50f + eps && m.CrossGap <= m.CenterDelta * 1.5f + eps;
        }

        private static bool IsInBeam(SpatialMetrics m) =>
            m.MinSpan > m.Epsilon ? m.CrossOverlap >= m.MinSpan * BeamOverlapRatio - m.Epsilon : m.CrossGap <= m.Epsilon;

        private static bool IsWrapAligned(SpatialMetrics m, Rect walkerBounds, Rect originBounds, Rect candidateBounds, bool horizontal)
        {
            if (!IsInBeam(m))
                return false;

            // Keep wide list rows from wrapping onto a tiny off-center edge icon unless the candidate
            // covers a meaningful share of the walker's cross span or aligns with the walker/origin cross center.
            if (m.OriginSpan > m.Epsilon && m.CrossOverlap < m.OriginSpan * WrapMinWalkerCoverage - m.Epsilon)
            {
                float walkerCenter = horizontal
                    ? (walkerBounds.yMin + walkerBounds.yMax) * 0.5f
                    : (walkerBounds.xMin + walkerBounds.xMax) * 0.5f;
                float originCenter = horizontal
                    ? (originBounds.yMin + originBounds.yMax) * 0.5f
                    : (originBounds.xMin + originBounds.xMax) * 0.5f;
                float candMin = horizontal ? candidateBounds.yMin : candidateBounds.xMin;
                float candMax = horizontal ? candidateBounds.yMax : candidateBounds.xMax;
                bool hitsWalker = walkerCenter >= candMin - m.Epsilon && walkerCenter <= candMax + m.Epsilon;
                bool hitsOrigin = originCenter >= candMin - m.Epsilon && originCenter <= candMax + m.Epsilon;
                if (!hitsWalker && !hitsOrigin)
                    return false;
            }

            return true;
        }

        private static bool IsInEdgeCone(SpatialMetrics m)
        {
            if (m.CrossGap <= m.Epsilon)
                return true;
            float pCone = Mathf.Max(m.PrimaryGap, m.CenterDelta * 0.5f);
            return m.CrossGap <= EdgeConeSlope * pCone + m.Epsilon;
        }

        private static ScoreKey ComputeBeamScore(SpatialMetrics m, float crossPreference)
        {
            float refLen = Mathf.Max(m.OriginLength, m.TargetLength);
            float score = m.PrimaryGap + 0.15f * (1f - m.OverlapRatio) * m.MinSpan + 0.08f * Mathf.Min(crossPreference, refLen);
            return new ScoreKey(score, crossPreference, m.CenterDelta);
        }

        private static ScoreKey ComputeOffAxisScore(SpatialMetrics m)
        {
            float refLen = Mathf.Max(m.OriginLength, m.TargetLength);
            float pfAdj = m.PrimaryGap + 0.08f * Mathf.Min(m.CrossCenterOffset, refLen);
            float missSpan = Mathf.Min(m.OriginSpan, refLen * 3f);
            float miss = (1f - m.OverlapRatio) * missSpan;
            float dist = Mathf.Sqrt(pfAdj * pfAdj + 4f * m.CrossGap * m.CrossGap + 1.5f * miss * miss);
            return new ScoreKey(dist, m.CrossCenterOffset, m.CenterDelta);
        }

        private readonly struct Entry
        {
            public readonly Selectable Target;
            public readonly Rect Bounds;
            public readonly ScrollRect Scroll;

            public Entry(Selectable target, Rect bounds, ScrollRect scroll)
            {
                Target = target;
                Bounds = bounds;
                Scroll = scroll;
            }
        }

        private readonly struct WrapCandidate
        {
            public readonly Entry Entry;
            public readonly float PrimaryMin;
            public readonly float PrimaryMax;

            public WrapCandidate(Entry entry, float primaryMin, float primaryMax)
            {
                Entry = entry;
                PrimaryMin = primaryMin;
                PrimaryMax = primaryMax;
            }
        }

        private sealed class WrapCandidateComparer : IComparer<WrapCandidate>
        {
            public static readonly WrapCandidateComparer Instance = new();

            public int Compare(WrapCandidate x, WrapCandidate y)
            {
                int cmp = x.PrimaryMin.CompareTo(y.PrimaryMin);
                return cmp != 0 ? cmp : x.PrimaryMax.CompareTo(y.PrimaryMax);
            }
        }

        private readonly struct SpatialMetrics
        {
            public readonly float OriginMin, OriginMax, TargetMin, TargetMax;
            public readonly float OriginLength, TargetLength, OriginSpan;
            public readonly float CenterDelta, PrimaryGap, PrimaryOverlap;
            public readonly float CrossOverlap, CrossGap, MinSpan, CrossCenterOffset, OverlapRatio, Epsilon;

            public SpatialMetrics(
                float originMin, float originMax, float targetMin, float targetMax,
                float originLength, float targetLength, float originSpan,
                float centerDelta, float primaryGap, float primaryOverlap,
                float crossOverlap, float crossGap, float minSpan, float crossCenterOffset,
                float overlapRatio, float epsilon)
            {
                OriginMin = originMin;
                OriginMax = originMax;
                TargetMin = targetMin;
                TargetMax = targetMax;
                OriginLength = originLength;
                TargetLength = targetLength;
                OriginSpan = originSpan;
                CenterDelta = centerDelta;
                PrimaryGap = primaryGap;
                PrimaryOverlap = primaryOverlap;
                CrossOverlap = crossOverlap;
                CrossGap = crossGap;
                MinSpan = minSpan;
                CrossCenterOffset = crossCenterOffset;
                OverlapRatio = overlapRatio;
                Epsilon = epsilon;
            }
        }

        private readonly struct ScoreKey
        {
            public readonly float Score;
            public readonly float CrossCenterOffset;
            public readonly float CenterDelta;

            public ScoreKey(float score, float crossCenterOffset, float centerDelta)
            {
                Score = score;
                CrossCenterOffset = crossCenterOffset;
                CenterDelta = centerDelta;
            }

            public bool IsBetterThan(ScoreKey other)
            {
                float tol = Mathf.Max(1e-9f, 1e-5f * Mathf.Max(Mathf.Abs(Score), Mathf.Abs(other.Score)));
                if (Mathf.Abs(Score - other.Score) > tol)
                    return Score < other.Score;
                float crossTol = Mathf.Max(1e-9f, 1e-5f * Mathf.Max(CrossCenterOffset, other.CrossCenterOffset));
                if (Mathf.Abs(CrossCenterOffset - other.CrossCenterOffset) > crossTol)
                    return CrossCenterOffset < other.CrossCenterOffset;
                return CenterDelta < other.CenterDelta;
            }
        }
    }
}
