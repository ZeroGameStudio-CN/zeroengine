using System;
using UnityEngine;

namespace ZeroEngine.Pathfinding2D
{
    /// <summary>Double-precision 2D vector for exact local-frame C-space geometry.</summary>
    internal readonly struct Vec2D
    {
        public readonly double X;
        public readonly double Y;

        public Vec2D(double x, double y)
        {
            X = x;
            Y = y;
        }

        public Vec2D(Vector2 v)
        {
            X = v.x;
            Y = v.y;
        }

        public double SqrMagnitude => X * X + Y * Y;
        public double Magnitude => Math.Sqrt(X * X + Y * Y);

        public Vector2 ToVector2() => new Vector2((float)X, (float)Y);

        public static Vec2D operator +(Vec2D a, Vec2D b) => new Vec2D(a.X + b.X, a.Y + b.Y);
        public static Vec2D operator -(Vec2D a, Vec2D b) => new Vec2D(a.X - b.X, a.Y - b.Y);
        public static Vec2D operator -(Vec2D a) => new Vec2D(-a.X, -a.Y);
        public static Vec2D operator *(Vec2D a, double s) => new Vec2D(a.X * s, a.Y * s);
        public static Vec2D operator *(double s, Vec2D a) => new Vec2D(a.X * s, a.Y * s);
        public static Vec2D operator /(Vec2D a, double s) => new Vec2D(a.X / s, a.Y / s);

        public static double Dot(Vec2D a, Vec2D b) => a.X * b.X + a.Y * b.Y;
        public static double Cross(Vec2D a, Vec2D b) => a.X * b.Y - a.Y * b.X;
        public static double SqrDistance(Vec2D a, Vec2D b)
        {
            double dx = a.X - b.X;
            double dy = a.Y - b.Y;
            return dx * dx + dy * dy;
        }
    }

    internal readonly struct Aabb2D
    {
        public readonly double MinX;
        public readonly double MinY;
        public readonly double MaxX;
        public readonly double MaxY;

        public Aabb2D(double minX, double minY, double maxX, double maxY)
        {
            MinX = minX;
            MinY = minY;
            MaxX = maxX;
            MaxY = maxY;
        }

        public bool Overlaps(in Aabb2D other, double pad = 0.0) =>
            MaxX + pad >= other.MinX && other.MaxX + pad >= MinX &&
            MaxY + pad >= other.MinY && other.MaxY + pad >= MinY;

        public Aabb2D Expanded(double pad) => new Aabb2D(MinX - pad, MinY - pad, MaxX + pad, MaxY + pad);
    }

    /// <summary>
    /// Exact convex primitive represented as Conv(Vertices) (+) Disk(Radius).
    /// VertexCount == 1: disk/circle.
    /// VertexCount == 2: capsule/rounded segment.
    /// VertexCount >= 3: strictly CCW convex polygon with optional edge radius.
    /// </summary>
    internal struct ConvexPrimitive2D
    {
        public int VertexOffset;
        public int VertexCount;
        public double Radius;
        public Aabb2D Aabb;
    }

    /// <summary>
    /// Pure double-precision 2D Minkowski configuration-space geometry primitives.
    /// Zero allocations; all scratch buffers are caller-owned static arrays.
    /// </summary>
    internal static class TeleportCspaceGeometry2D
    {
        internal const double GeomEps = 1e-9;
        internal const double CoincidentEps = 1e-7;
        internal const double CoincidentSqrEps = CoincidentEps * CoincidentEps;

        // Pre-allocated single-threaded scratch for local convex hull / Minkowski steps.
        internal const int MaxHullInput = 128;
        private static readonly Vec2D[] HullScratchA = new Vec2D[MaxHullInput];
        private static readonly Vec2D[] HullScratchB = new Vec2D[MaxHullInput * 2 + 4];
        private static readonly Vec2D[] SegScratchA0 = new Vec2D[MaxHullInput];
        private static readonly Vec2D[] SegScratchA1 = new Vec2D[MaxHullInput];
        private static readonly Vec2D[] SegScratchB0 = new Vec2D[MaxHullInput];
        private static readonly Vec2D[] SegScratchB1 = new Vec2D[MaxHullInput];

        public static Aabb2D ComputeAabb(Vec2D[] pool, int offset, int count, double radius)
        {
            if (count <= 0) return default;
            double minX = pool[offset].X, maxX = minX;
            double minY = pool[offset].Y, maxY = minY;
            for (int i = 1; i < count; i++)
            {
                Vec2D v = pool[offset + i];
                if (v.X < minX) minX = v.X;
                if (v.X > maxX) maxX = v.X;
                if (v.Y < minY) minY = v.Y;
                if (v.Y > maxY) maxY = v.Y;
            }
            return new Aabb2D(minX - radius, minY - radius, maxX + radius, maxY + radius);
        }

        /// <summary>
        /// Normalizes polygon vertices in-place to strictly CCW with deduplicated / non-collinear vertices.
        /// Returns new vertex count (1 = point, 2 = segment, >=3 = convex polygon), or -1 if count exceeds scratch capacity.
        /// </summary>
        public static int NormalizeConvex(Vec2D[] pool, int offset, int count)
        {
            if (count <= 0) return 0;
            if (count == 1) return 1;
            if (count > HullScratchA.Length) return -1;

            // 1. Copy to scratch and compute convex hull via monotone chain so winding & convexity are guaranteed.
            for (int i = 0; i < count; i++) HullScratchA[i] = pool[offset + i];
            int hullCount = ComputeConvexHullInPlace(HullScratchA, count, HullScratchB);
            if (hullCount < 0 || hullCount > count) return -1;
            for (int i = 0; i < hullCount; i++) pool[offset + i] = HullScratchB[i];
            return hullCount;
        }

        /// <summary>
        /// Andrew's monotone chain convex hull. Output is strictly CCW with no collinear interior vertices.
        /// Returns -1 if dst lacks sufficient capacity (requires dst.Length >= unique + 2, up to 2 * count + 2).
        /// </summary>
        public static int ComputeConvexHullInPlace(Vec2D[] pts, int count, Vec2D[] dst)
        {
            if (count <= 0) return 0;
            if (dst == null || dst.Length < count + 2) return -1;

            // Insertion sort (n <= 64, zero allocation, deterministic lexicographic X then Y).
            for (int i = 1; i < count; i++)
            {
                Vec2D key = pts[i];
                int j = i - 1;
                while (j >= 0 && (pts[j].X > key.X || (pts[j].X == key.X && pts[j].Y > key.Y)))
                {
                    pts[j + 1] = pts[j];
                    j--;
                }
                pts[j + 1] = key;
            }

            // Deduplicate coincident points.
            int unique = 0;
            for (int i = 0; i < count; i++)
            {
                if (unique == 0 || Vec2D.SqrDistance(pts[i], pts[unique - 1]) > CoincidentSqrEps)
                    pts[unique++] = pts[i];
            }

            if (unique <= 2)
            {
                for (int i = 0; i < unique; i++) dst[i] = pts[i];
                return unique;
            }

            int k = 0;
            // Lower hull.
            for (int i = 0; i < unique; i++)
            {
                while (k >= 2 && Vec2D.Cross(dst[k - 1] - dst[k - 2], pts[i] - dst[k - 2]) <= GeomEps)
                    k--;
                dst[k++] = pts[i];
            }

            // Upper hull.
            int lowerSize = k + 1;
            for (int i = unique - 2; i >= 0; i--)
            {
                while (k >= lowerSize && Vec2D.Cross(dst[k - 1] - dst[k - 2], pts[i] - dst[k - 2]) <= GeomEps)
                    k--;
                dst[k++] = pts[i];
            }

            int finalCount = k - 1;
            if (finalCount <= 1) return Math.Max(1, finalCount);
            if (finalCount == 2 && Vec2D.SqrDistance(dst[0], dst[1]) <= CoincidentSqrEps) return 1;
            return finalCount;
        }

        /// <summary>
        /// Computes exact Minkowski sum K = (A (+) B) with radius A.Radius + B.Radius.
        /// Assumes both A and B are normalized convex primitives (1/2/3+ vertices).
        /// </summary>
        public static bool TryComputeMinkowskiSum(
            in ConvexPrimitive2D a, Vec2D[] poolA,
            in ConvexPrimitive2D b, Vec2D[] poolB,
            Vec2D[] dstPool, ref int dstVertexCount,
            out ConvexPrimitive2D result)
        {
            result = default;
            int m = a.VertexCount;
            int n = b.VertexCount;
            if (m <= 0 || n <= 0) return false;

            double sumRadius = a.Radius + b.Radius;
            int startOffset = dstVertexCount;

            if (m == 1)
            {
                if (dstVertexCount + n > dstPool.Length) return false;
                Vec2D shift = poolA[a.VertexOffset];
                for (int j = 0; j < n; j++)
                    dstPool[dstVertexCount++] = poolB[b.VertexOffset + j] + shift;
                result = new ConvexPrimitive2D
                {
                    VertexOffset = startOffset,
                    VertexCount = n,
                    Radius = sumRadius,
                    Aabb = ComputeAabb(dstPool, startOffset, n, sumRadius)
                };
                return true;
            }

            if (n == 1)
            {
                if (dstVertexCount + m > dstPool.Length) return false;
                Vec2D shift = poolB[b.VertexOffset];
                for (int i = 0; i < m; i++)
                    dstPool[dstVertexCount++] = poolA[a.VertexOffset + i] + shift;
                result = new ConvexPrimitive2D
                {
                    VertexOffset = startOffset,
                    VertexCount = m,
                    Radius = sumRadius,
                    Aabb = ComputeAabb(dstPool, startOffset, m, sumRadius)
                };
                return true;
            }

            if (m >= 3 && n >= 3)
            {
                // Exact O(m + n) CCW edge-merge Minkowski sum.
                int ia = FindLowestLeftmost(poolA, a.VertexOffset, m);
                int ib = FindLowestLeftmost(poolB, b.VertexOffset, n);
                int rawCount = 0;
                int i = 0, j = 0;
                while (i < m || j < n)
                {
                    if (rawCount >= HullScratchA.Length) return false;
                    Vec2D va = poolA[a.VertexOffset + (ia + i) % m];
                    Vec2D vb = poolB[b.VertexOffset + (ib + j) % n];
                    HullScratchA[rawCount++] = va + vb;

                    if (i == m) { j++; continue; }
                    if (j == n) { i++; continue; }

                    Vec2D ea = poolA[a.VertexOffset + (ia + i + 1) % m] - va;
                    Vec2D eb = poolB[b.VertexOffset + (ib + j + 1) % n] - vb;
                    double cross = Vec2D.Cross(ea, eb);
                    if (cross > GeomEps) i++;
                    else if (cross < -GeomEps) j++;
                    else { i++; j++; }
                }

                int cleanCount = CleanCcwConvex(HullScratchA, rawCount, HullScratchB);
                if (cleanCount <= 0 || dstVertexCount + cleanCount > dstPool.Length) return false;
                for (int k = 0; k < cleanCount; k++) dstPool[dstVertexCount++] = HullScratchB[k];
                result = new ConvexPrimitive2D
                {
                    VertexOffset = startOffset,
                    VertexCount = cleanCount,
                    Radius = sumRadius,
                    Aabb = ComputeAabb(dstPool, startOffset, cleanCount, sumRadius)
                };
                return true;
            }

            // At least one primitive is a 2-vertex segment; pairwise sum <= 2 * 16 = 32 points -> exact monotone chain hull.
            int pairs = m * n;
            if (pairs > HullScratchA.Length) return false;
            int idx = 0;
            for (int i = 0; i < m; i++)
            {
                Vec2D va = poolA[a.VertexOffset + i];
                for (int j = 0; j < n; j++)
                    HullScratchA[idx++] = va + poolB[b.VertexOffset + j];
            }

            int hullCount = ComputeConvexHullInPlace(HullScratchA, idx, HullScratchB);
            if (hullCount <= 0 || dstVertexCount + hullCount > dstPool.Length) return false;
            for (int k = 0; k < hullCount; k++) dstPool[dstVertexCount++] = HullScratchB[k];
            result = new ConvexPrimitive2D
            {
                VertexOffset = startOffset,
                VertexCount = hullCount,
                Radius = sumRadius,
                Aabb = ComputeAabb(dstPool, startOffset, hullCount, sumRadius)
            };
            return true;
        }

        private static int FindLowestLeftmost(Vec2D[] pool, int offset, int count)
        {
            int best = 0;
            Vec2D bestV = pool[offset];
            for (int i = 1; i < count; i++)
            {
                Vec2D v = pool[offset + i];
                if (v.Y < bestV.Y || (v.Y == bestV.Y && v.X < bestV.X))
                {
                    best = i;
                    bestV = v;
                }
            }
            return best;
        }

        private static int CleanCcwConvex(Vec2D[] src, int count, Vec2D[] dst)
        {
            int dedup = 0;
            for (int i = 0; i < count; i++)
            {
                Vec2D v = src[i];
                if (dedup == 0 || Vec2D.SqrDistance(v, dst[dedup - 1]) > CoincidentSqrEps)
                    dst[dedup++] = v;
            }
            while (dedup > 1 && Vec2D.SqrDistance(dst[dedup - 1], dst[0]) <= CoincidentSqrEps)
                dedup--;
            if (dedup <= 2) return dedup;

            // Remove strictly collinear intermediate vertices on the CCW boundary.
            int outCount = 0;
            for (int i = 0; i < dedup; i++)
            {
                Vec2D prev = dst[(i + dedup - 1) % dedup];
                Vec2D curr = dst[i];
                Vec2D next = dst[(i + 1) % dedup];
                if (Vec2D.Cross(curr - prev, next - curr) > GeomEps)
                    src[outCount++] = curr;
            }
            if (outCount <= 2) return ComputeConvexHullInPlace(dst, dedup, dst);
            for (int i = 0; i < outCount; i++) dst[i] = src[i];
            return outCount;
        }

        /// <summary>
        /// Exact signed distance from point p to K = Conv(Vertices) (+) Disk(Radius).
        /// Negative inside K, zero on boundary, positive outside.
        /// outwardNormal points from K toward free space (unit vector).
        /// </summary>
        public static double SignedDistanceToConvex(
            Vec2D p, in ConvexPrimitive2D k, Vec2D[] pool,
            out Vec2D outwardNormal, out Vec2D closestOnCore)
        {
            int off = k.VertexOffset;
            int n = k.VertexCount;
            if (n <= 0)
            {
                outwardNormal = new Vec2D(0.0, 1.0);
                closestOnCore = p;
                return double.PositiveInfinity;
            }

            if (n == 1)
            {
                Vec2D v0 = pool[off];
                closestOnCore = v0;
                Vec2D delta = p - v0;
                double len = delta.Magnitude;
                outwardNormal = len > GeomEps ? delta / len : new Vec2D(0.0, 1.0);
                return len - k.Radius;
            }

            if (n == 2)
            {
                Vec2D a = pool[off];
                Vec2D b = pool[off + 1];
                closestOnCore = ClosestPointOnSegment(p, a, b);
                Vec2D delta = p - closestOnCore;
                double len = delta.Magnitude;
                if (len > GeomEps)
                {
                    outwardNormal = delta / len;
                }
                else
                {
                    Vec2D e = b - a;
                    double el = e.Magnitude;
                    outwardNormal = el > GeomEps ? new Vec2D(-e.Y / el, e.X / el) : new Vec2D(0.0, 1.0);
                }
                return len - k.Radius;
            }

            // Polygon (n >= 3, strictly CCW): outward edge normal is (e.Y, -e.X) / |e|.
            bool insideAll = true;
            double maxEdgePlane = double.NegativeInfinity;
            Vec2D bestInsideNormal = new Vec2D(0.0, 1.0);
            Vec2D bestInsidePoint = pool[off];

            double bestOutsideSqr = double.PositiveInfinity;
            Vec2D bestOutsidePoint = pool[off];

            for (int i = 0; i < n; i++)
            {
                Vec2D a = pool[off + i];
                Vec2D b = pool[off + (i + 1) % n];
                Vec2D e = b - a;
                double el = e.Magnitude;
                if (el <= GeomEps) continue;
                Vec2D nrm = new Vec2D(e.Y / el, -e.X / el);
                double planeDist = Vec2D.Dot(p - a, nrm);
                if (planeDist > 0.0)
                {
                    insideAll = false;
                }
                else if (planeDist > maxEdgePlane)
                {
                    maxEdgePlane = planeDist;
                    bestInsideNormal = nrm;
                    bestInsidePoint = ClosestPointOnSegment(p, a, b);
                }

                Vec2D q = ClosestPointOnSegment(p, a, b);
                double sqr = Vec2D.SqrDistance(p, q);
                if (sqr < bestOutsideSqr)
                {
                    bestOutsideSqr = sqr;
                    bestOutsidePoint = q;
                }
            }

            if (insideAll)
            {
                outwardNormal = bestInsideNormal;
                closestOnCore = bestInsidePoint;
                return maxEdgePlane - k.Radius;
            }

            double dist = Math.Sqrt(bestOutsideSqr);
            closestOnCore = bestOutsidePoint;
            outwardNormal = dist > GeomEps ? (p - bestOutsidePoint) / dist : bestInsideNormal;
            return dist - k.Radius;
        }

        public static Vec2D ClosestPointOnSegment(Vec2D p, Vec2D a, Vec2D b)
        {
            Vec2D ab = b - a;
            double abSqr = ab.SqrMagnitude;
            if (abSqr <= GeomEps * GeomEps) return a;
            double t = Vec2D.Dot(p - a, ab) / abSqr;
            if (t <= 0.0) return a;
            if (t >= 1.0) return b;
            return a + ab * t;
        }

        /// <summary>
        /// Exact minimum signed distance from closed segment [a, b] to convex primitive K = M (+) D(R).
        /// Strictly negative iff [a, b] penetrates int(K). Zero if tangent to boundary. Positive if separated.
        /// </summary>
        public static double SegmentSignedDistanceToConvex(
            Vec2D a, Vec2D b, in ConvexPrimitive2D k, Vec2D[] pool)
        {
            int off = k.VertexOffset;
            int n = k.VertexCount;
            if (n <= 0) return double.PositiveInfinity;

            // Degenerate zero-length segment reduces identically to exact point signed distance.
            if (Vec2D.SqrDistance(a, b) <= CoincidentSqrEps)
                return SignedDistanceToConvex(a, k, pool, out _, out _);

            if (n == 1)
            {
                Vec2D q = ClosestPointOnSegment(pool[off], a, b);
                return Math.Sqrt(Vec2D.SqrDistance(q, pool[off])) - k.Radius;
            }

            if (n == 2)
            {
                double segDist = SegmentToSegmentDistance(a, b, pool[off], pool[off + 1]);
                return segDist - k.Radius;
            }

            // Polygon (n >= 3): Cyrus-Beck clip of [a, b] against interior of M.
            double tEnter = 0.0;
            double tExit = 1.0;
            bool clipsInterior = true;
            for (int i = 0; i < n; i++)
            {
                Vec2D v0 = pool[off + i];
                Vec2D v1 = pool[off + (i + 1) % n];
                Vec2D e = v1 - v0;
                double el = e.Magnitude;
                if (el <= GeomEps) continue;
                Vec2D nrm = new Vec2D(e.Y / el, -e.X / el);
                double fa = Vec2D.Dot(a - v0, nrm);
                double fb = Vec2D.Dot(b - v0, nrm);
                double denom = fb - fa;
                if (Math.Abs(denom) <= GeomEps)
                {
                    if (fa >= -GeomEps)
                    {
                        clipsInterior = false;
                        break;
                    }
                    continue;
                }
                double t = -fa / denom;
                if (denom < 0.0)
                {
                    if (t > tEnter) tEnter = t;
                }
                else
                {
                    if (t < tExit) tExit = t;
                }
                if (tEnter > tExit)
                {
                    clipsInterior = false;
                    break;
                }
            }

            if (clipsInterior)
            {
                // f(t) = max_i d_i(p(t)) - R is piecewise-linear convex on [tEnter, tExit].
                // Its exact global minimum on [tEnter, tExit] occurs at tEnter, tExit, or a pairwise crossing d_i(t) == d_j(t).
                double bestSd = double.PositiveInfinity;
                double sdEnter = SignedDistanceToConvex(a + (b - a) * tEnter, k, pool, out _, out _);
                if (sdEnter < bestSd) bestSd = sdEnter;
                double sdExit = SignedDistanceToConvex(a + (b - a) * tExit, k, pool, out _, out _);
                if (sdExit < bestSd) bestSd = sdExit;
                double sdMid = SignedDistanceToConvex(a + (b - a) * (0.5 * (tEnter + tExit)), k, pool, out _, out _);
                if (sdMid < bestSd) bestSd = sdMid;

                for (int i = 0; i < n; i++)
                {
                    Vec2D vi0 = pool[off + i];
                    Vec2D vi1 = pool[off + (i + 1) % n];
                    Vec2D ei = vi1 - vi0;
                    double li = ei.Magnitude;
                    if (li <= GeomEps) continue;
                    Vec2D ni = new Vec2D(ei.Y / li, -ei.X / li);
                    double ai = Vec2D.Dot(a - vi0, ni);
                    double bi = Vec2D.Dot(b - a, ni);

                    for (int j = i + 1; j < n; j++)
                    {
                        Vec2D vj0 = pool[off + j];
                        Vec2D vj1 = pool[off + (j + 1) % n];
                        Vec2D ej = vj1 - vj0;
                        double lj = ej.Magnitude;
                        if (lj <= GeomEps) continue;
                        Vec2D nj = new Vec2D(ej.Y / lj, -ej.X / lj);
                        double aj = Vec2D.Dot(a - vj0, nj);
                        double bj = Vec2D.Dot(b - a, nj);

                        double denomSlope = bi - bj;
                        if (Math.Abs(denomSlope) <= GeomEps) continue;
                        double tCross = (aj - ai) / denomSlope;
                        if (tCross > tEnter + GeomEps && tCross < tExit - GeomEps)
                        {
                            double sdCross = SignedDistanceToConvex(a + (b - a) * tCross, k, pool, out _, out _);
                            if (sdCross < bestSd) bestSd = sdCross;
                        }
                    }
                }

                if (bestSd < 0.0) return bestSd;
            }

            // Outside or tangent to M: compute exact minimum Euclidean distance from [a, b] to edges of M.
            double minDist = double.PositiveInfinity;
            for (int i = 0; i < n; i++)
            {
                Vec2D v0 = pool[off + i];
                Vec2D v1 = pool[off + (i + 1) % n];
                double d = SegmentToSegmentDistance(a, b, v0, v1);
                if (d < minDist) minDist = d;
            }
            return minDist - k.Radius;
        }

        /// <summary>
        /// Exact check for whether half-open segment [from, to) intersects solid obstacle O (with radius R).
        /// Permits the endpoint 'to' to sit right on the exterior surface of O, while strictly rejecting
        /// any interior penetration or crossing through O (including thin 0.01 floors right beneath 'to').
        /// </summary>
        public static bool HalfOpenSegmentBlockedByObstacle(
            Vec2D from, Vec2D to, in ConvexPrimitive2D obstacle, Vec2D[] pool, double tol = 1e-6)
        {
            // Fast AABB reject.
            double minX = Math.Min(from.X, to.X), maxX = Math.Max(from.X, to.X);
            double minY = Math.Min(from.Y, to.Y), maxY = Math.Max(from.Y, to.Y);
            if (maxX + tol < obstacle.Aabb.MinX || minX - tol > obstacle.Aabb.MaxX ||
                maxY + tol < obstacle.Aabb.MinY || minY - tol > obstacle.Aabb.MaxY)
                return false;

            int off = obstacle.VertexOffset;
            int n = obstacle.VertexCount;
            if (n <= 0) return false;

            // If 'from' itself is inside or touching obstacle, blocked.
            double sdFrom = SignedDistanceToConvex(from, obstacle, pool, out _, out _);
            if (sdFrom < -tol) return true;

            Vec2D delta = to - from;
            double len = delta.Magnitude;
            if (len <= tol) return false;

            if (n == 2 && obstacle.Radius <= GeomEps)
            {
                // Zero-thickness edge/outline: check if segment [from, to) properly crosses or hits interior of segment.
                Vec2D v0 = pool[off];
                Vec2D v1 = pool[off + 1];
                if (TrySegmentSegmentIntersection(from, to, v0, v1, out double tRay, out _))
                    return tRay < 1.0 - tol / len;
                return false;
            }

            // General convex obstacle O = M (+) D(R): find exact parameter interval of [from, to] inside O.
            // Sample exact closest point on [from, to] to O and check whether any t < 1 - eps is <= 0.
            // If 'to' is strictly outside O (sdTo > tol), then segment distance <= 0 implies intersection strictly before 'to'.
            double sdTo = SignedDistanceToConvex(to, obstacle, pool, out Vec2D nTo, out _);
            if (sdTo < -tol)
            {
                // Target itself is inside the solid; check if segment enters before reaching 'to' (always true if sdFrom >= 0).
                return true;
            }

            if (sdTo > tol)
            {
                double segSd = SegmentSignedDistanceToConvex(from, to, obstacle, pool);
                return segSd <= tol;
            }

            // 'to' lies right on the exterior surface of O (|sdTo| <= tol).
            // Coming from the exterior side along direction delta: if Dot(delta, nTo) < 0 and the segment enters
            // from the outside, the half-open [from, to) stays outside only if no interior point t in [0, 1) enters O.
            // Test slightly before 'to' as well as the clipped segment [from, to - dir * eps].
            double backoff = Math.Min(len * 0.5, Math.Max(tol * 2.0, 1e-5));
            Vec2D nearTo = to - delta * (backoff / len);
            double subSd = SegmentSignedDistanceToConvex(from, nearTo, obstacle, pool);
            return subSd <= 0.0;
        }

        public static double SegmentToSegmentDistance(Vec2D a0, Vec2D a1, Vec2D b0, Vec2D b1)
        {
            if (TrySegmentSegmentIntersection(a0, a1, b0, b1, out _, out _))
                return 0.0;

            double d0 = Vec2D.SqrDistance(a0, ClosestPointOnSegment(a0, b0, b1));
            double d1 = Vec2D.SqrDistance(a1, ClosestPointOnSegment(a1, b0, b1));
            double d2 = Vec2D.SqrDistance(b0, ClosestPointOnSegment(b0, a0, a1));
            double d3 = Vec2D.SqrDistance(b1, ClosestPointOnSegment(b1, a0, a1));
            return Math.Sqrt(Math.Min(Math.Min(d0, d1), Math.Min(d2, d3)));
        }

        public static bool TrySegmentSegmentIntersection(
            Vec2D a0, Vec2D a1, Vec2D b0, Vec2D b1,
            out double tA, out double tB)
        {
            tA = 0.0;
            tB = 0.0;
            Vec2D r = a1 - a0;
            Vec2D s = b1 - b0;
            double denom = Vec2D.Cross(r, s);
            Vec2D qp = b0 - a0;

            if (Math.Abs(denom) <= GeomEps)
            {
                double rSqr = r.SqrMagnitude;
                double sSqr = s.SqrMagnitude;
                if (rSqr <= GeomEps * GeomEps)
                {
                    if (sSqr <= GeomEps * GeomEps) return Vec2D.SqrDistance(a0, b0) <= CoincidentSqrEps;
                    double tb = Clamp01(Vec2D.Dot(a0 - b0, s) / sSqr);
                    if (Vec2D.SqrDistance(a0, b0 + s * tb) <= CoincidentSqrEps)
                    {
                        tA = 0.0;
                        tB = tb;
                        return true;
                    }
                    return false;
                }
                if (sSqr <= GeomEps * GeomEps)
                {
                    double ta = Clamp01(Vec2D.Dot(b0 - a0, r) / rSqr);
                    if (Vec2D.SqrDistance(b0, a0 + r * ta) <= CoincidentSqrEps)
                    {
                        tA = ta;
                        tB = 0.0;
                        return true;
                    }
                    return false;
                }
                // Parallel or collinear non-degenerate segments.
                if (Math.Abs(Vec2D.Cross(qp, r)) > GeomEps * Math.Max(1.0, Math.Sqrt(rSqr)))
                    return false;
                double t0 = Vec2D.Dot(b0 - a0, r) / rSqr;
                double t1 = Vec2D.Dot(b1 - a0, r) / rSqr;
                if (t0 > t1) (t0, t1) = (t1, t0);
                double lo = Math.Max(0.0, t0);
                double hi = Math.Min(1.0, t1);
                if (lo <= hi + GeomEps)
                {
                    tA = Clamp01(lo);
                    tB = Clamp01(Vec2D.Dot((a0 + r * tA) - b0, s) / sSqr);
                    return true;
                }
                return false;
            }

            double u = Vec2D.Cross(qp, s) / denom;
            double v = Vec2D.Cross(qp, r) / denom;
            if (u >= -GeomEps && u <= 1.0 + GeomEps && v >= -GeomEps && v <= 1.0 + GeomEps)
            {
                tA = Clamp01(u);
                tB = Clamp01(v);
                return true;
            }
            return false;
        }

        /// <summary>
        /// Exact intersection of vertical line X = x with convex primitive K = Conv(Vertices) (+) Disk(Radius).
        /// Because K is convex, the intersection is either empty or a single closed interval [minY, maxY].
        /// </summary>
        public static bool TryIntersectVerticalLine(
            in ConvexPrimitive2D k, Vec2D[] pool, double x,
            out double minY, out double maxY)
        {
            minY = double.PositiveInfinity;
            maxY = double.NegativeInfinity;

            if (x < k.Aabb.MinX - GeomEps || x > k.Aabb.MaxX + GeomEps)
                return false;

            int off = k.VertexOffset;
            int n = k.VertexCount;
            double r = k.Radius;
            double rSqr = r * r;
            bool hit = false;

            // 1. Vertex disks (handles circles, capsule caps, rounded polygon corners, and exact vertices when r == 0).
            for (int i = 0; i < n; i++)
            {
                Vec2D v = pool[off + i];
                double dx = x - v.X;
                double absDx = Math.Abs(dx);
                if (absDx <= r + GeomEps)
                {
                    double disc = rSqr - dx * dx;
                    double dy = disc > 0.0 ? Math.Sqrt(disc) : 0.0;
                    double lo = v.Y - dy;
                    double hi = v.Y + dy;
                    if (lo < minY) minY = lo;
                    if (hi > maxY) maxY = hi;
                    hit = true;
                }
            }

            // 2. Offset exterior edges.
            if (n == 2)
            {
                Vec2D a = pool[off];
                Vec2D b = pool[off + 1];
                Vec2D e = b - a;
                double el = e.Magnitude;
                if (el > GeomEps)
                {
                    Vec2D nrm = new Vec2D(e.Y / el, -e.X / el);
                    AccumulateEdgeVerticalIntersection(a + nrm * r, b + nrm * r, x, ref minY, ref maxY, ref hit);
                    AccumulateEdgeVerticalIntersection(a - nrm * r, b - nrm * r, x, ref minY, ref maxY, ref hit);
                }
            }
            else if (n >= 3)
            {
                for (int i = 0; i < n; i++)
                {
                    Vec2D a = pool[off + i];
                    Vec2D b = pool[off + (i + 1) % n];
                    Vec2D e = b - a;
                    double el = e.Magnitude;
                    if (el <= GeomEps) continue;
                    Vec2D nrm = new Vec2D(e.Y / el, -e.X / el);
                    AccumulateEdgeVerticalIntersection(a + nrm * r, b + nrm * r, x, ref minY, ref maxY, ref hit);
                }
            }

            return hit && minY <= maxY + GeomEps;
        }

        private static void AccumulateEdgeVerticalIntersection(
            Vec2D a, Vec2D b, double x,
            ref double minY, ref double maxY, ref bool hit)
        {
            double loX = Math.Min(a.X, b.X);
            double hiX = Math.Max(a.X, b.X);
            if (x < loX - GeomEps || x > hiX + GeomEps) return;

            double dx = b.X - a.X;
            if (Math.Abs(dx) <= GeomEps)
            {
                double lo = Math.Min(a.Y, b.Y);
                double hi = Math.Max(a.Y, b.Y);
                if (lo < minY) minY = lo;
                if (hi > maxY) maxY = hi;
                hit = true;
                return;
            }

            double t = Clamp01((x - a.X) / dx);
            double y = a.Y + t * (b.Y - a.Y);
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
            hit = true;
        }

        /// <summary>
        /// Exact intersection of horizontal line Y = y with convex primitive K = Conv(Vertices) (+) Disk(Radius).
        /// Because K is convex, the intersection is either empty or a single closed interval [minX, maxX].
        /// Exact 90-degree twin of TryIntersectVerticalLine.
        /// </summary>
        public static bool TryIntersectHorizontalLine(
            in ConvexPrimitive2D k, Vec2D[] pool, double y,
            out double minX, out double maxX)
        {
            minX = double.PositiveInfinity;
            maxX = double.NegativeInfinity;

            if (y < k.Aabb.MinY - GeomEps || y > k.Aabb.MaxY + GeomEps)
                return false;

            int off = k.VertexOffset;
            int n = k.VertexCount;
            double r = k.Radius;
            double rSqr = r * r;
            bool hit = false;

            // 1. Vertex disks.
            for (int i = 0; i < n; i++)
            {
                Vec2D v = pool[off + i];
                double dy = y - v.Y;
                double absDy = Math.Abs(dy);
                if (absDy <= r + GeomEps)
                {
                    double disc = rSqr - dy * dy;
                    double dx = disc > 0.0 ? Math.Sqrt(disc) : 0.0;
                    double lo = v.X - dx;
                    double hi = v.X + dx;
                    if (lo < minX) minX = lo;
                    if (hi > maxX) maxX = hi;
                    hit = true;
                }
            }

            // 2. Offset exterior edges.
            if (n == 2)
            {
                Vec2D a = pool[off];
                Vec2D b = pool[off + 1];
                Vec2D e = b - a;
                double el = e.Magnitude;
                if (el > GeomEps)
                {
                    Vec2D nrm = new Vec2D(e.Y / el, -e.X / el);
                    AccumulateEdgeHorizontalIntersection(a + nrm * r, b + nrm * r, y, ref minX, ref maxX, ref hit);
                    AccumulateEdgeHorizontalIntersection(a - nrm * r, b - nrm * r, y, ref minX, ref maxX, ref hit);
                }
            }
            else if (n >= 3)
            {
                for (int i = 0; i < n; i++)
                {
                    Vec2D a = pool[off + i];
                    Vec2D b = pool[off + (i + 1) % n];
                    Vec2D e = b - a;
                    double el = e.Magnitude;
                    if (el <= GeomEps) continue;
                    Vec2D nrm = new Vec2D(e.Y / el, -e.X / el);
                    AccumulateEdgeHorizontalIntersection(a + nrm * r, b + nrm * r, y, ref minX, ref maxX, ref hit);
                }
            }

            return hit && minX <= maxX + GeomEps;
        }

        private static void AccumulateEdgeHorizontalIntersection(
            Vec2D a, Vec2D b, double y,
            ref double minX, ref double maxX, ref bool hit)
        {
            double loY = Math.Min(a.Y, b.Y);
            double hiY = Math.Max(a.Y, b.Y);
            if (y < loY - GeomEps || y > hiY + GeomEps) return;

            double dy = b.Y - a.Y;
            if (Math.Abs(dy) <= GeomEps)
            {
                double lo = Math.Min(a.X, b.X);
                double hi = Math.Max(a.X, b.X);
                if (lo < minX) minX = lo;
                if (hi > maxX) maxX = hi;
                hit = true;
                return;
            }

            double t = Clamp01((y - a.Y) / dy);
            double x = a.X + t * (b.X - a.X);
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
            hit = true;
        }

        /// <summary>
        /// Exact boundary X-events for one convex primitive K = M (+) D(R) within [minX, maxX]:
        /// offset edge endpoints, vertex circle extrema (v.X - R, v.X, v.X + R).
        /// </summary>
        public static bool TryCollectSinglePrimitiveEventsX(
            in ConvexPrimitive2D k, Vec2D[] pool, double minX, double maxX,
            double[] eventsX, ref int eventCount)
        {
            int off = k.VertexOffset;
            int n = k.VertexCount;
            double r = k.Radius;

            for (int i = 0; i < n; i++)
            {
                double vx = pool[off + i].X;
                if (!TryAddEventX(vx, minX, maxX, eventsX, ref eventCount)) return false;
                if (r > GeomEps)
                {
                    if (!TryAddEventX(vx - r, minX, maxX, eventsX, ref eventCount)) return false;
                    if (!TryAddEventX(vx + r, minX, maxX, eventsX, ref eventCount)) return false;
                }
            }

            if (!TryExtractOffsetBoundarySegments(k, pool, SegScratchA0, SegScratchA1, out int segCount))
                return false;
            for (int i = 0; i < segCount; i++)
            {
                if (!TryAddEventX(SegScratchA0[i].X, minX, maxX, eventsX, ref eventCount)) return false;
                if (!TryAddEventX(SegScratchA1[i].X, minX, maxX, eventsX, ref eventCount)) return false;
            }
            return true;
        }

        /// <summary>
        /// Exact pairwise boundary intersection X-events (segment-segment, segment-circle, circle-circle)
        /// between two overlapping convex primitives Ka and Kb within [minX, maxX].
        /// </summary>
        public static bool TryCollectPairwiseEventsX(
            in ConvexPrimitive2D ka, in ConvexPrimitive2D kb, Vec2D[] pool,
            double minX, double maxX, double[] eventsX, ref int eventCount)
        {
            if (!ka.Aabb.Overlaps(kb.Aabb, GeomEps)) return true;

            if (!TryExtractOffsetBoundarySegments(ka, pool, SegScratchA0, SegScratchA1, out int segA) ||
                !TryExtractOffsetBoundarySegments(kb, pool, SegScratchB0, SegScratchB1, out int segB))
                return false;

            // 1. Segment-Segment intersections.
            for (int i = 0; i < segA; i++)
            {
                Vec2D a0 = SegScratchA0[i], a1 = SegScratchA1[i];
                for (int j = 0; j < segB; j++)
                {
                    if (TrySegmentSegmentIntersection(a0, a1, SegScratchB0[j], SegScratchB1[j], out double tA, out _))
                    {
                        double x = a0.X + tA * (a1.X - a0.X);
                        if (!TryAddEventX(x, minX, maxX, eventsX, ref eventCount)) return false;
                    }
                }
            }

            // 2. Segment A vs Circle B.
            if (kb.Radius > GeomEps)
            {
                for (int i = 0; i < segA; i++)
                {
                    Vec2D a0 = SegScratchA0[i], a1 = SegScratchA1[i];
                    for (int j = 0; j < kb.VertexCount; j++)
                    {
                        Vec2D c = pool[kb.VertexOffset + j];
                        int hits = IntersectSegmentCircleX(a0, a1, c, kb.Radius, out double x0, out double x1);
                        if (hits >= 1 && !TryAddEventX(x0, minX, maxX, eventsX, ref eventCount)) return false;
                        if (hits >= 2 && !TryAddEventX(x1, minX, maxX, eventsX, ref eventCount)) return false;
                    }
                }
            }

            // 3. Segment B vs Circle A.
            if (ka.Radius > GeomEps)
            {
                for (int i = 0; i < segB; i++)
                {
                    Vec2D b0 = SegScratchB0[i], b1 = SegScratchB1[i];
                    for (int j = 0; j < ka.VertexCount; j++)
                    {
                        Vec2D c = pool[ka.VertexOffset + j];
                        int hits = IntersectSegmentCircleX(b0, b1, c, ka.Radius, out double x0, out double x1);
                        if (hits >= 1 && !TryAddEventX(x0, minX, maxX, eventsX, ref eventCount)) return false;
                        if (hits >= 2 && !TryAddEventX(x1, minX, maxX, eventsX, ref eventCount)) return false;
                    }
                }
            }

            // 4. Circle A vs Circle B.
            if (ka.Radius > GeomEps && kb.Radius > GeomEps)
            {
                for (int i = 0; i < ka.VertexCount; i++)
                {
                    Vec2D ca = pool[ka.VertexOffset + i];
                    for (int j = 0; j < kb.VertexCount; j++)
                    {
                        Vec2D cb = pool[kb.VertexOffset + j];
                        int hits = IntersectCircleCircleX(ca, ka.Radius, cb, kb.Radius, out double x0, out double x1);
                        if (hits >= 1 && !TryAddEventX(x0, minX, maxX, eventsX, ref eventCount)) return false;
                        if (hits >= 2 && !TryAddEventX(x1, minX, maxX, eventsX, ref eventCount)) return false;
                    }
                }
            }

            return true;
        }

        public static bool TryExtractOffsetBoundarySegments(
            in ConvexPrimitive2D k, Vec2D[] pool, Vec2D[] dst0, Vec2D[] dst1, out int outCount, double extraClearance = 0.0)
        {
            int off = k.VertexOffset;
            int n = k.VertexCount;
            double r = k.Radius + extraClearance;
            outCount = 0;

            if (n == 2)
            {
                if (dst0.Length < 2) return false;
                Vec2D a = pool[off];
                Vec2D b = pool[off + 1];
                Vec2D e = b - a;
                double el = e.Magnitude;
                if (el > GeomEps)
                {
                    Vec2D nrm = new Vec2D(e.Y / el, -e.X / el);
                    dst0[outCount] = a + nrm * r; dst1[outCount] = b + nrm * r; outCount++;
                    dst0[outCount] = b - nrm * r; dst1[outCount] = a - nrm * r; outCount++;
                }
                return true;
            }

            if (n >= 3)
            {
                if (n > dst0.Length) return false;
                for (int i = 0; i < n; i++)
                {
                    Vec2D a = pool[off + i];
                    Vec2D b = pool[off + (i + 1) % n];
                    Vec2D e = b - a;
                    double el = e.Magnitude;
                    if (el <= GeomEps) continue;
                    Vec2D nrm = new Vec2D(e.Y / el, -e.X / el);
                    dst0[outCount] = a + nrm * r;
                    dst1[outCount] = b + nrm * r;
                    outCount++;
                }
            }
            return true;
        }

        public static int IntersectSegmentCircleX(
            Vec2D p0, Vec2D p1, Vec2D center, double radius,
            out double x0, out double x1)
        {
            x0 = 0.0; x1 = 0.0;
            Vec2D d = p1 - p0;
            Vec2D f = p0 - center;
            double a = Vec2D.Dot(d, d);
            if (a <= GeomEps * GeomEps) return 0;
            double b = 2.0 * Vec2D.Dot(f, d);
            double c = Vec2D.Dot(f, f) - radius * radius;
            double disc = b * b - 4.0 * a * c;
            if (disc < -GeomEps) return 0;
            double sqrtDisc = disc > 0.0 ? Math.Sqrt(disc) : 0.0;
            double inv2A = 0.5 / a;
            double t0 = (-b - sqrtDisc) * inv2A;
            double t1 = (-b + sqrtDisc) * inv2A;
            int hits = 0;
            if (t0 >= -GeomEps && t0 <= 1.0 + GeomEps)
            {
                x0 = p0.X + Clamp01(t0) * d.X;
                hits++;
            }
            if (sqrtDisc > GeomEps && t1 >= -GeomEps && t1 <= 1.0 + GeomEps)
            {
                double x = p0.X + Clamp01(t1) * d.X;
                if (hits == 0) x0 = x; else x1 = x;
                hits++;
            }
            return hits;
        }

        public static int IntersectSegmentCirclePoints(
            Vec2D p0, Vec2D p1, Vec2D center, double radius,
            out Vec2D hit0, out Vec2D hit1)
        {
            hit0 = default; hit1 = default;
            Vec2D d = p1 - p0;
            Vec2D f = p0 - center;
            double a = Vec2D.Dot(d, d);
            if (a <= GeomEps * GeomEps) return 0;
            double b = 2.0 * Vec2D.Dot(f, d);
            double c = Vec2D.Dot(f, f) - radius * radius;
            double disc = b * b - 4.0 * a * c;
            if (disc < -GeomEps) return 0;
            double sqrtDisc = disc > 0.0 ? Math.Sqrt(disc) : 0.0;
            double inv2A = 0.5 / a;
            double t0 = (-b - sqrtDisc) * inv2A;
            double t1 = (-b + sqrtDisc) * inv2A;
            int hits = 0;
            if (t0 >= -GeomEps && t0 <= 1.0 + GeomEps)
            {
                hit0 = p0 + d * Clamp01(t0);
                hits++;
            }
            if (sqrtDisc > GeomEps && t1 >= -GeomEps && t1 <= 1.0 + GeomEps)
            {
                Vec2D pt = p0 + d * Clamp01(t1);
                if (hits == 0) hit0 = pt; else hit1 = pt;
                hits++;
            }
            return hits;
        }

        public static int IntersectCircleCircleX(
            Vec2D c0, double r0, Vec2D c1, double r1,
            out double x0, out double x1)
        {
            int hits = IntersectCircleCirclePoints(c0, r0, c1, r1, out Vec2D p0, out Vec2D p1);
            x0 = p0.X;
            x1 = p1.X;
            return hits;
        }

        public static int IntersectCircleCirclePoints(
            Vec2D c0, double r0, Vec2D c1, double r1,
            out Vec2D p0, out Vec2D p1)
        {
            p0 = default; p1 = default;
            Vec2D delta = c1 - c0;
            double d = delta.Magnitude;
            if (d <= GeomEps || d > r0 + r1 + GeomEps || d < Math.Abs(r0 - r1) - GeomEps)
                return 0;

            double a = (r0 * r0 - r1 * r1 + d * d) / (2.0 * d);
            double hSqr = r0 * r0 - a * a;
            double h = hSqr > 0.0 ? Math.Sqrt(hSqr) : 0.0;
            Vec2D mid = c0 + delta * (a / d);
            if (h <= GeomEps)
            {
                p0 = mid;
                return 1;
            }
            Vec2D perp = new Vec2D(-delta.Y / d, delta.X / d) * h;
            p0 = mid + perp;
            p1 = mid - perp;
            return 2;
        }

        /// <summary>
        /// Exact intersections of horizontal line Y = y with boundary of convex primitive K = M (+) D(R) within [minX, maxX].
        /// Ensures vertical decomposition strips never miss slanted boundaries entering/exiting yLo or yHi.
        /// </summary>
        public static bool TryCollectHorizontalLineEventsX(
            in ConvexPrimitive2D k, Vec2D[] pool, double y, double minX, double maxX,
            double[] eventsX, ref int eventCount)
        {
            if (y < k.Aabb.MinY - GeomEps || y > k.Aabb.MaxY + GeomEps)
                return true;

            int off = k.VertexOffset;
            int n = k.VertexCount;
            double r = k.Radius;

            if (r > GeomEps)
            {
                double rSqr = r * r;
                for (int i = 0; i < n; i++)
                {
                    Vec2D v = pool[off + i];
                    double dy = y - v.Y;
                    if (Math.Abs(dy) <= r + GeomEps)
                    {
                        double disc = rSqr - dy * dy;
                        double dx = disc > 0.0 ? Math.Sqrt(disc) : 0.0;
                        if (!TryAddEventX(v.X - dx, minX, maxX, eventsX, ref eventCount)) return false;
                        if (dx > GeomEps && !TryAddEventX(v.X + dx, minX, maxX, eventsX, ref eventCount)) return false;
                    }
                }
            }

            if (!TryExtractOffsetBoundarySegments(k, pool, SegScratchA0, SegScratchA1, out int segCount))
                return false;
            for (int i = 0; i < segCount; i++)
            {
                Vec2D a = SegScratchA0[i];
                Vec2D b = SegScratchA1[i];
                double loY = Math.Min(a.Y, b.Y);
                double hiY = Math.Max(a.Y, b.Y);
                if (y < loY - GeomEps || y > hiY + GeomEps) continue;
                double dy = b.Y - a.Y;
                if (Math.Abs(dy) <= GeomEps)
                {
                    if (!TryAddEventX(a.X, minX, maxX, eventsX, ref eventCount)) return false;
                    if (!TryAddEventX(b.X, minX, maxX, eventsX, ref eventCount)) return false;
                }
                else
                {
                    double t = Clamp01((y - a.Y) / dy);
                    double x = a.X + t * (b.X - a.X);
                    if (!TryAddEventX(x, minX, maxX, eventsX, ref eventCount)) return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Computes the exact analytic minimum vertical gap y_top(x) - y_bot(x) over an event-free strip [xLeft, xRight]
        /// between lower bounding convex primitive botK and upper bounding convex primitive topK.
        /// Checks xLeft, xRight, AND closed-form interior stationary points (line-vs-arc and arc-vs-arc).
        /// </summary>
        public static double ComputeMinimumStripVerticalGap(
            in ConvexPrimitive2D botK, in ConvexPrimitive2D topK, Vec2D[] pool,
            double xLeft, double xRight)
        {
            double loX = Math.Min(xLeft, xRight);
            double hiX = Math.Max(xLeft, xRight);
            double xMid = 0.5 * (loX + hiX);

            double minGap = double.PositiveInfinity;
            double gL = EvaluateVerticalGapAtX(botK, topK, pool, loX);
            if (gL < minGap) minGap = gL;
            double gR = EvaluateVerticalGapAtX(botK, topK, pool, hiX);
            if (gR < minGap) minGap = gR;
            double gM = EvaluateVerticalGapAtX(botK, topK, pool, xMid);
            if (gM < minGap) minGap = gM;

            // Identify exact active upper profile piece of botK and lower profile piece of topK at xMid.
            IdentifyActiveUpperPiece(botK, pool, xMid, out bool botIsArc, out double botSlope, out Vec2D botCenter, out double botRadius);
            IdentifyActiveLowerPiece(topK, pool, xMid, out bool topIsArc, out double topSlope, out Vec2D topCenter, out double topRadius);

            double xStar = double.NaN;
            if (!botIsArc && topIsArc && topRadius > GeomEps)
            {
                // Lower arc y = cy - sqrt(R^2 - (x-cx)^2): y'(x) = (x-cx)/sqrt(R^2-(x-cx)^2) = m => x* = cx + m*R/sqrt(1+m^2).
                xStar = topCenter.X + botSlope * topRadius / Math.Sqrt(1.0 + botSlope * botSlope);
            }
            else if (botIsArc && !topIsArc && botRadius > GeomEps)
            {
                // Upper arc y = cy + sqrt(R^2 - (x-cx)^2): y'(x) = -(x-cx)/sqrt(R^2-(x-cx)^2) = m => x* = cx - m*R/sqrt(1+m^2).
                xStar = botCenter.X - topSlope * botRadius / Math.Sqrt(1.0 + topSlope * topSlope);
            }
            else if (botIsArc && topIsArc && botRadius + topRadius > GeomEps)
            {
                // Upper arc (c1, R1) vs lower arc (c2, R2): stationary point at x* = (R1*c2.X + R2*c1.X) / (R1 + R2).
                xStar = (botRadius * topCenter.X + topRadius * botCenter.X) / (botRadius + topRadius);
            }

            if (!double.IsNaN(xStar) && xStar > loX + 1e-9 && xStar < hiX - 1e-9)
            {
                double gStar = EvaluateVerticalGapAtX(botK, topK, pool, xStar);
                if (gStar < minGap) minGap = gStar;
            }

            return minGap;
        }

        private static double EvaluateVerticalGapAtX(
            in ConvexPrimitive2D botK, in ConvexPrimitive2D topK, Vec2D[] pool, double x)
        {
            double bx = x;
            if (bx < botK.Aabb.MinX && botK.Aabb.MinX - bx <= 2e-6) bx = botK.Aabb.MinX;
            else if (bx > botK.Aabb.MaxX && bx - botK.Aabb.MaxX <= 2e-6) bx = botK.Aabb.MaxX;

            double tx = x;
            if (tx < topK.Aabb.MinX && topK.Aabb.MinX - tx <= 2e-6) tx = topK.Aabb.MinX;
            else if (tx > topK.Aabb.MaxX && tx - topK.Aabb.MaxX <= 2e-6) tx = topK.Aabb.MaxX;

            if (!TryIntersectVerticalLine(botK, pool, bx, out _, out double botMaxY) ||
                !TryIntersectVerticalLine(topK, pool, tx, out double topMinY, out _))
                return double.PositiveInfinity;

            return topMinY - botMaxY;
        }

        private static void IdentifyActiveUpperPiece(
            in ConvexPrimitive2D k, Vec2D[] pool, double x,
            out bool isArc, out double slope, out Vec2D arcCenter, out double arcRadius)
        {
            isArc = false;
            slope = 0.0;
            arcCenter = default;
            arcRadius = 0.0;
            double bestY = double.NegativeInfinity;
            int off = k.VertexOffset;
            int n = k.VertexCount;
            double r = k.Radius;

            if (r > GeomEps)
            {
                double rSqr = r * r;
                for (int i = 0; i < n; i++)
                {
                    Vec2D v = pool[off + i];
                    double dx = x - v.X;
                    if (Math.Abs(dx) <= r + GeomEps)
                    {
                        double dy = Math.Sqrt(Math.Max(0.0, rSqr - dx * dx));
                        double y = v.Y + dy;
                        if (y > bestY + 1e-11)
                        {
                            bestY = y;
                            isArc = true;
                            arcCenter = v;
                            arcRadius = r;
                        }
                    }
                }
            }

            if (TryExtractOffsetBoundarySegments(k, pool, SegScratchA0, SegScratchA1, out int segCount))
            {
                for (int i = 0; i < segCount; i++)
                {
                    Vec2D a = SegScratchA0[i];
                    Vec2D b = SegScratchA1[i];
                    double loX = Math.Min(a.X, b.X);
                    double hiX = Math.Max(a.X, b.X);
                    double dx = b.X - a.X;
                    if (Math.Abs(dx) <= GeomEps || x < loX - GeomEps || x > hiX + GeomEps) continue;
                    double t = Clamp01((x - a.X) / dx);
                    double y = a.Y + t * (b.Y - a.Y);
                    if (y > bestY - 1e-9)
                    {
                        bestY = y;
                        isArc = false;
                        slope = (b.Y - a.Y) / dx;
                    }
                }
            }
        }

        private static void IdentifyActiveLowerPiece(
            in ConvexPrimitive2D k, Vec2D[] pool, double x,
            out bool isArc, out double slope, out Vec2D arcCenter, out double arcRadius)
        {
            isArc = false;
            slope = 0.0;
            arcCenter = default;
            arcRadius = 0.0;
            double bestY = double.PositiveInfinity;
            int off = k.VertexOffset;
            int n = k.VertexCount;
            double r = k.Radius;

            if (r > GeomEps)
            {
                double rSqr = r * r;
                for (int i = 0; i < n; i++)
                {
                    Vec2D v = pool[off + i];
                    double dx = x - v.X;
                    if (Math.Abs(dx) <= r + GeomEps)
                    {
                        double dy = Math.Sqrt(Math.Max(0.0, rSqr - dx * dx));
                        double y = v.Y - dy;
                        if (y < bestY - 1e-11)
                        {
                            bestY = y;
                            isArc = true;
                            arcCenter = v;
                            arcRadius = r;
                        }
                    }
                }
            }

            if (TryExtractOffsetBoundarySegments(k, pool, SegScratchA0, SegScratchA1, out int segCount))
            {
                for (int i = 0; i < segCount; i++)
                {
                    Vec2D a = SegScratchA0[i];
                    Vec2D b = SegScratchA1[i];
                    double loX = Math.Min(a.X, b.X);
                    double hiX = Math.Max(a.X, b.X);
                    double dx = b.X - a.X;
                    if (Math.Abs(dx) <= GeomEps || x < loX - GeomEps || x > hiX + GeomEps) continue;
                    double t = Clamp01((x - a.X) / dx);
                    double y = a.Y + t * (b.Y - a.Y);
                    if (y < bestY + 1e-9)
                    {
                        bestY = y;
                        isArc = false;
                        slope = (b.Y - a.Y) / dx;
                    }
                }
            }
        }

        /// <summary>
        /// Exact analytical one-sided derivatives (left-hand dy/dx as x- and right-hand dy/dx as x+)
        /// of the upper boundary y_top(x) of convex primitive K = M (+) D(R) at x.
        /// Used for exact Danskin/subdifferential slope evaluation on merged C-space unions without finite differences.
        /// </summary>
        public static bool TryGetUpperBoundaryOneSidedSlopesAtX(
            in ConvexPrimitive2D k, Vec2D[] pool, double x,
            out double topY, out bool hasLeft, out double leftSlope, out bool hasRight, out double rightSlope)
        {
            topY = double.NegativeInfinity;
            hasLeft = false;
            leftSlope = double.PositiveInfinity;
            hasRight = false;
            rightSlope = double.NegativeInfinity;

            if (!TryIntersectVerticalLine(k, pool, x, out _, out topY))
                return false;

            const double ActiveYEps = 1e-5;
            const double SideEps = 1e-9;
            int off = k.VertexOffset;
            int n = k.VertexCount;
            double r = k.Radius;

            if (r > GeomEps)
            {
                double rSqr = r * r;
                for (int i = 0; i < n; i++)
                {
                    Vec2D v = pool[off + i];
                    double dx = x - v.X;
                    if (Math.Abs(dx) > r + 1e-7) continue;
                    double disc = Math.Max(0.0, rSqr - dx * dx);
                    double dy = Math.Sqrt(disc);
                    double y = v.Y + dy;
                    if (y < topY - ActiveYEps) continue;

                    double slope = dy > 1e-9 ? (-dx / dy) : (dx < 0.0 ? double.PositiveInfinity : double.NegativeInfinity);
                    if (x > v.X - r + SideEps && x <= v.X + r + SideEps)
                    {
                        if (!hasLeft || slope < leftSlope) leftSlope = slope;
                        hasLeft = true;
                    }
                    if (x >= v.X - r - SideEps && x < v.X + r - SideEps)
                    {
                        if (!hasRight || slope > rightSlope) rightSlope = slope;
                        hasRight = true;
                    }
                }
            }

            if (TryExtractOffsetBoundarySegments(k, pool, SegScratchA0, SegScratchA1, out int segCount))
            {
                for (int i = 0; i < segCount; i++)
                {
                    Vec2D a = SegScratchA0[i];
                    Vec2D b = SegScratchA1[i];
                    double dxSeg = b.X - a.X;
                    if (Math.Abs(dxSeg) <= GeomEps) continue;
                    double loX = Math.Min(a.X, b.X);
                    double hiX = Math.Max(a.X, b.X);
                    if (x < loX - 1e-7 || x > hiX + 1e-7) continue;

                    double t = Clamp01((x - a.X) / dxSeg);
                    double y = a.Y + t * (b.Y - a.Y);
                    if (y < topY - ActiveYEps) continue;

                    double slope = (b.Y - a.Y) / dxSeg;
                    if (x > loX + SideEps)
                    {
                        if (!hasLeft || slope < leftSlope) leftSlope = slope;
                        hasLeft = true;
                    }
                    if (x < hiX - SideEps)
                    {
                        if (!hasRight || slope > rightSlope) rightSlope = slope;
                        hasRight = true;
                    }
                }
            }

            return true;
        }

        public static bool TryAddEventX(double x, double minX, double maxX, double[] eventsX, ref int eventCount)
        {
            if (x < minX - GeomEps || x > maxX + GeomEps) return true;
            double clamped = x < minX ? minX : (x > maxX ? maxX : x);
            if (eventCount >= eventsX.Length)
            {
                eventCount = SortAndDeduplicate(eventsX, eventCount, 1e-7);
                if (eventCount >= eventsX.Length)
                {
                    // Buffer is full of unique events; accept without overflow if clamped already matches an existing event.
                    int idx = Array.BinarySearch(eventsX, 0, eventCount, clamped);
                    if (idx >= 0) return true;
                    int ins = ~idx;
                    if ((ins > 0 && clamped - eventsX[ins - 1] <= 1e-7) ||
                        (ins < eventCount && eventsX[ins] - clamped <= 1e-7))
                        return true;
                    return false;
                }
            }
            eventsX[eventCount++] = clamped;
            return true;
        }

        public static double Clamp01(double value) => value < 0.0 ? 0.0 : (value > 1.0 ? 1.0 : value);

        public static int SortAndDeduplicate(double[] values, int count, double mergeEps = 1e-7)
        {
            if (count <= 1) return count;
            Array.Sort(values, 0, count);
            int unique = 1;
            for (int i = 1; i < count; i++)
            {
                if (values[i] - values[unique - 1] > mergeEps)
                    values[unique++] = values[i];
            }
            return unique;
        }
    }
}
