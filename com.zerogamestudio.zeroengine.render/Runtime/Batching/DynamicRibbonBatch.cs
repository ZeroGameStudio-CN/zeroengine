using System;
using UnityEngine;

namespace ZeroEngine.Render
{
    /// <summary>
    /// Batches transient 2D polyline ribbons that share the same material and sorting state
    /// into one dynamic MeshRenderer per batch key, collapsing hundreds of LineRenderers into
    /// a handful of draw calls with zero per-frame allocations after warmup.
    /// </summary>
    public static class DynamicRibbonBatch
    {
        internal const int MaxIdleFramesBeforePrune = DynamicBatchBucket.MaxIdleFramesBeforePrune;

        private sealed class BatchBucket : DynamicBatchBucket
        {
            public Vector2[] Uv0 = new Vector2[512];
            public Vector4[] Uv1;

            public BatchBucket(Transform parent, DynamicBatchKey key) : base(parent, key, nameof(DynamicRibbonBatch), 1536) { }

            protected override void ResizeChannels(int size)
            {
                Array.Resize(ref Uv0, size);
                if (Uv1 != null) Array.Resize(ref Uv1, size);
            }

            protected override void UploadChannels()
            {
                Mesh.SetUVs(0, Uv0, 0, VertexCount, FastMeshFlags);
                if (HasUv1)
                    Mesh.SetUVs(1, Uv1, 0, VertexCount, FastMeshFlags);
            }
        }

        [DefaultExecutionOrder(31850)]
        private sealed class BatchDriver : MonoBehaviour
        {
            private void LateUpdate()
            {
                FlushAll();
            }

            private void OnDestroy()
            {
                if (ReferenceEquals(Buckets.Driver, this))
                    DisposeAll();
            }
        }

        private static readonly DynamicBatchPool<BatchBucket, BatchDriver> Buckets =
            new(nameof(DynamicRibbonBatch), 32, (parent, key) => new BatchBucket(parent, key), DisposeAll);
        private struct RibbonSample
        {
            public float Length, TangentX, TangentY;
        }

        private static RibbonSample[] samples = new RibbonSample[64];

        public static int ActiveBucketCount => Buckets.Count;
        internal static GameObject DriverObject => Buckets.DriverObject;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState() => Buckets.Reset();

        public static void PruneIdleBuckets(int minIdleFrames = 0) => Buckets.Prune(minIdleFrames);

        /// <summary>Registers a callback invoked right before ribbon meshes are built each LateUpdate.</summary>
        public static void RegisterSubmitter(Action callback) => Buckets.Register(callback);
        public static void UnregisterSubmitter(Action callback) => Buckets.Unregister(callback);

        /// <summary>Submits a 2D XY-plane polyline ribbon with linear start/end width, linear start/end color (interpolated by cumulative arc length matching SubmitPolyline), optional per-point alpha multipliers, and optional custom UV1.</summary>
        public static bool SubmitLinearPolyline(
            Material material,
            int sortingLayerId,
            int sortingOrder,
            int layer,
            Vector3[] points,
            int pointCount,
            float startWidth,
            float endWidth,
            Color startColor,
            Color endColor,
            Vector4 customUv1 = default,
            bool writeUv1 = false,
            float[] perPointAlphaScales = null)
        {
            if ((startWidth <= 0f && endWidth <= 0f) || (startColor.a <= 0.0005f && endColor.a <= 0.0005f))
                return false;
            return Append(material, sortingLayerId, sortingOrder, layer, points, pointCount, startWidth, endWidth,
                startColor, endColor, customUv1, writeUv1, true, perPointAlphaScales, null, null);
        }

        /// <summary>Submits a 2D XY-plane polyline ribbon with linear start/end color and optional custom UV1.</summary>
        public static bool SubmitPolyline(
            Material material,
            int sortingLayerId,
            int sortingOrder,
            int layer,
            Vector3[] points,
            int pointCount,
            float width,
            Color startColor,
            Color endColor,
            Vector4 customUv1 = default,
            bool writeUv1 = false)
        {
            return SubmitPolyline(material, sortingLayerId, sortingOrder, layer, points, pointCount, width,
                null, null, startColor, endColor, customUv1, writeUv1);
        }

        /// <summary>
        /// Submits a 2D XY-plane polyline ribbon supporting optional width curve and color gradient
        /// matching Unity's LineRenderer stretch UV layout (u in [0,1] by arc length, v in {0,1}).
        /// </summary>
        public static bool SubmitPolyline(
            Material material,
            int sortingLayerId,
            int sortingOrder,
            int layer,
            Vector3[] points,
            int pointCount,
            float widthMultiplier,
            AnimationCurve widthCurve,
            Gradient colorGradient,
            Color fallbackStartColor,
            Color fallbackEndColor,
            Vector4 customUv1 = default,
            bool writeUv1 = false)
        {
            if (widthMultiplier <= 0f) return false;
            return Append(material, sortingLayerId, sortingOrder, layer, points, pointCount, widthMultiplier, widthMultiplier,
                fallbackStartColor, fallbackEndColor, customUv1, writeUv1, false, null, widthCurve, colorGradient);
        }

        // Linear ribbons inherit the previous segment across a zero-length edge. Curves inherit
        // the last smoothed tangent instead. Compute each direction only once in either mode.
        private static float Measure(Vector3[] points, int count, bool linear)
        {
            if (samples.Length < count)
                samples = new RibbonSample[Mathf.Max(samples.Length * 2, count)];

            float length = 0f, incomingX = 1f, incomingY = 0f;
            for (int i = 1; i < count; i++)
            {
                float dx = points[i].x - points[i - 1].x;
                float dy = points[i].y - points[i - 1].y;
                float dz = points[i].z - points[i - 1].z;
                float xy = dx * dx + dy * dy;
                float xyz = xy + dz * dz;
                float segment = !linear || xyz > 1e-12f ? Mathf.Sqrt(xyz) : 0f;
                length += segment;
                bool directed = xy > 1e-10f;
                float x = incomingX, y = incomingY;
                if (directed)
                {
                    float inv = 1f / (dz == 0f ? segment : Mathf.Sqrt(xy));
                    x = dx * inv;
                    y = dy * inv;
                }

                // With both adjacent directions in registers the previous vertex is complete.
                float tx = x, ty = y;
                if (i > 1)
                {
                    float sx = incomingX + x, sy = incomingY + y;
                    float sqr = sx * sx + sy * sy;
                    if (sqr > 1e-8f)
                    {
                        float inv = 1f / Mathf.Sqrt(sqr);
                        tx = sx * inv;
                        ty = sy * inv;
                    }
                    else
                    {
                        tx = incomingX;
                        ty = incomingY;
                    }
                }
                samples[i - 1].TangentX = tx;
                samples[i - 1].TangentY = ty;
                samples[i].Length = length;
                incomingX = linear || directed ? x : tx;
                incomingY = linear || directed ? y : ty;
            }
            samples[count - 1].TangentX = incomingX;
            samples[count - 1].TangentY = incomingY;
            return length > 1e-6f ? 1f / length : 0f;
        }

        private static bool Append(Material material, int sortingLayerId, int sortingOrder, int layer,
            Vector3[] points, int pointCount, float startWidth, float endWidth, Color startColor, Color endColor,
            Vector4 customUv1, bool writeUv1, bool linear, float[] alphaScales, AnimationCurve curve, Gradient gradient)
        {
            if (!material || points == null || pointCount < 2 || pointCount > points.Length)
                return false;
            int addVerts = pointCount * 2;
            int last = pointCount - 1;
            var bucket = Buckets.GetOrCreate(material, sortingLayerId, sortingOrder, layer, addVerts);
            if (bucket == null) return false;
            bucket.EnsureCapacity(addVerts, last * 6);
            float invLength = Measure(points, pointCount, linear);
            float invSteps = 1f / last;
            int baseVert = bucket.VertexCount;
            var verts = bucket.Vertices;
            var uv0 = bucket.Uv0;
            var colors = bucket.Colors;
            var indices = bucket.Indices;
            Vector3 minB = bucket.HasBounds ? bucket.BoundsMin : points[0];
            Vector3 maxB = bucket.HasBounds ? bucket.BoundsMax : points[0];

            if (writeUv1)
            {
                var uv = bucket.Uv1 ??= new Vector4[verts.Length];
                if (!bucket.HasUv1) Array.Clear(uv, 0, baseVert);
            }
            else if (bucket.HasUv1)
                Array.Clear(bucket.Uv1, baseVert, addVerts);

            float sr = startColor.r * 255f, sg = startColor.g * 255f, sb = startColor.b * 255f, sa = startColor.a * 255f;
            float dr = (endColor.r - startColor.r) * 255f;
            float dg = (endColor.g - startColor.g) * 255f;
            float db = (endColor.b - startColor.b) * 255f;
            float da = (endColor.a - startColor.a) * 255f;
            float dw = endWidth - startWidth;
            bool scaleAlpha = alphaScales != null && alphaScales.Length >= pointCount;
            var uv1 = bucket.Uv1;
            for (int i = 0; i < pointCount; i++)
            {
                ref readonly var sample = ref samples[i];
                float u = invLength > 0f ? sample.Length * invLength : (linear ? i * invSteps : (float)i / last);
                float halfW;
                Color32 color;
                if (linear)
                {
                    halfW = 0.5f * (startWidth + dw * u);
                    float rf = sr + dr * u, gf = sg + dg * u, bf = sb + db * u, af = sa + da * u;
                    if (scaleAlpha) af *= alphaScales[i];
                    color = new Color32(
                        (byte)(rf <= 0f ? 0 : rf >= 255f ? 255 : (int)(rf + 0.5f)),
                        (byte)(gf <= 0f ? 0 : gf >= 255f ? 255 : (int)(gf + 0.5f)),
                        (byte)(bf <= 0f ? 0 : bf >= 255f ? 255 : (int)(bf + 0.5f)),
                        (byte)(af <= 0f ? 0 : af >= 255f ? 255 : (int)(af + 0.5f)));
                }
                else
                {
                    halfW = 0.5f * startWidth * (curve != null ? curve.Evaluate(u) : 1f);
                    color = gradient != null ? gradient.Evaluate(u) : Color.LerpUnclamped(startColor, endColor, u);
                }
                Vector3 p = points[i];
                float nx = -sample.TangentY * halfW;
                float ny = sample.TangentX * halfW;
                float lx = p.x + nx, ly = p.y + ny, lz = p.z;
                float rx = p.x - nx, ry = p.y - ny;

                int vi = baseVert + i * 2;
                verts[vi].Set(lx, ly, lz);
                verts[vi + 1].Set(rx, ry, lz);
                uv0[vi].Set(u, 0f);
                uv0[vi + 1].Set(u, 1f);
                if (writeUv1) uv1[vi] = uv1[vi + 1] = customUv1;
                colors[vi] = colors[vi + 1] = color;

                if (lx < minB.x) minB.x = lx; else if (lx > maxB.x) maxB.x = lx;
                if (ly < minB.y) minB.y = ly; else if (ly > maxB.y) maxB.y = ly;
                if (lz < minB.z) minB.z = lz; else if (lz > maxB.z) maxB.z = lz;
                if (rx < minB.x) minB.x = rx; else if (rx > maxB.x) maxB.x = rx;
                if (ry < minB.y) minB.y = ry; else if (ry > maxB.y) maxB.y = ry;
            }

            int ii = bucket.IndexCount;
            for (int i = 0; i < last; i++)
            {
                int v0 = baseVert + (i << 1);
                int v1 = v0 + 1;
                int v2 = v0 + 2;
                int v3 = v0 + 3;
                indices[ii++] = v0;
                indices[ii++] = v2;
                indices[ii++] = v1;
                indices[ii++] = v1;
                indices[ii++] = v2;
                indices[ii++] = v3;
            }

            bucket.VertexCount += addVerts;
            bucket.IndexCount = ii;
            bucket.HasUv1 |= writeUv1;
            bucket.HasBounds = true;
            bucket.BoundsMin = minB;
            bucket.BoundsMax = maxB;
            return true;
        }

        public static void FlushAll() => Buckets.Flush();
        public static void DisposeAll() => Buckets.Clear();
    }
}
