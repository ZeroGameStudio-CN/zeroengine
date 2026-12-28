using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

[assembly: InternalsVisibleTo("ZeroEngine.Render.Tests.Editor")]

namespace ZeroEngine.Render
{
    /// <summary>
    /// Batches small transient dynamic meshes (such as floating damage numbers or world badges)
    /// sharing the same material and sorting state into a single MeshRenderer per batch key,
    /// applying per-instance local-to-world transforms and alpha scaling in one CPU pass.
    /// </summary>
    public static class DynamicMeshBatch
    {
        internal const int MaxIdleFramesBeforePrune = DynamicBatchBucket.MaxIdleFramesBeforePrune;

        private sealed class BatchBucket : DynamicBatchBucket
        {
            public Vector4[] Uv0 = new Vector4[512];
            public Vector2[] Uv1;
            public Vector3[] Normals;
            public bool HasNormals;

            public BatchBucket(Transform parent, DynamicBatchKey key) : base(parent, key, nameof(DynamicMeshBatch), 1024) { }

            protected override void ResizeChannels(int size)
            {
                Array.Resize(ref Uv0, size);
                if (Uv1 != null) Array.Resize(ref Uv1, size);
                if (Normals != null) Array.Resize(ref Normals, size);
            }

            protected override void UploadChannels()
            {
                if (HasNormals)
                    Mesh.SetNormals(Normals, 0, VertexCount, FastMeshFlags);
                HasNormals = false;
                Mesh.SetUVs(0, Uv0, 0, VertexCount, FastMeshFlags);
                if (HasUv1)
                    Mesh.SetUVs(1, Uv1, 0, VertexCount, FastMeshFlags);
            }
        }

        [DefaultExecutionOrder(31860)]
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

        private readonly struct BucketSnapshot
        {
            public readonly BatchBucket Bucket;
            public readonly int VertexCount;
            public readonly int IndexCount;
            public readonly bool HasNormals;
            public readonly bool HasUv1;
            public readonly bool HasBounds;
            public readonly Vector3 BoundsMin;
            public readonly Vector3 BoundsMax;

            public BucketSnapshot(BatchBucket bucket)
            {
                Bucket = bucket;
                VertexCount = bucket.VertexCount;
                IndexCount = bucket.IndexCount;
                HasNormals = bucket.HasNormals;
                HasUv1 = bucket.HasUv1;
                HasBounds = bucket.HasBounds;
                BoundsMin = bucket.BoundsMin;
                BoundsMax = bucket.BoundsMax;
            }

            public void Restore()
            {
                Bucket.VertexCount = VertexCount;
                Bucket.IndexCount = IndexCount;
                Bucket.HasNormals = HasNormals;
                Bucket.HasUv1 = HasUv1;
                Bucket.HasBounds = HasBounds;
                Bucket.BoundsMin = BoundsMin;
                Bucket.BoundsMax = BoundsMax;
            }
        }

        private static readonly DynamicBatchPool<BatchBucket, BatchDriver> Buckets =
            new(nameof(DynamicMeshBatch), 16, (parent, key) => new BatchBucket(parent, key), DisposeAll);
        private static readonly List<BucketSnapshot> GroupSnapshots = new(8);
        private static bool groupActive;

        public static int ActiveBucketCount => Buckets.Count;
        internal static GameObject DriverObject => Buckets.DriverObject;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState() => Buckets.Reset();

        public static void PruneIdleBuckets(int minIdleFrames = 0) => Buckets.Prune(minIdleFrames);

        public static void BeginGroup()
        {
            GroupSnapshots.Clear();
            groupActive = true;
        }

        public static void EndGroup(bool commit)
        {
            if (!groupActive) return;
            if (!commit)
            {
                for (int i = GroupSnapshots.Count - 1; i >= 0; i--)
                    GroupSnapshots[i].Restore();
            }
            GroupSnapshots.Clear();
            groupActive = false;
        }

        public static void RegisterSubmitter(Action callback) => Buckets.Register(callback);
        public static void UnregisterSubmitter(Action callback) => Buckets.Unregister(callback);

        /// <summary>
        /// Submits an indexed quad/triangle mesh transformed by localToWorld with per-vertex alpha scaling.
        /// Accepts TMP-style buffers (vertices, Vector4 uv0, optional Vector2 uv1 with Y scale, normals, base colors, and triangles).
        /// </summary>
        public static bool Submit(
            Material material,
            int sortingLayerId,
            int sortingOrder,
            int layer,
            Matrix4x4 localToWorld,
            Vector3[] srcVertices,
            Vector4[] srcUv0,
            Vector2[] srcUv1,
            Vector3[] srcNormals,
            Color32[] srcColors,
            int srcVertexCount,
            int[] srcTriangles,
            int srcIndexCount,
            float alphaMultiplier,
            float uv1YScale = 1f)
            => SubmitMesh(material, sortingLayerId, sortingOrder, layer, localToWorld, srcVertices, srcUv0, null,
                srcUv1, srcNormals, srcColors, srcVertexCount, srcTriangles, srcIndexCount, alphaMultiplier, uv1YScale);

        /// <summary>Convenience overload accepting Vector2[] UV0.</summary>
        public static bool Submit(
            Material material,
            int sortingLayerId,
            int sortingOrder,
            int layer,
            Matrix4x4 localToWorld,
            Vector3[] srcVertices,
            Vector2[] srcUv0,
            Vector2[] srcUv1,
            Vector3[] srcNormals,
            Color32[] srcColors,
            int srcVertexCount,
            int[] srcTriangles,
            int srcIndexCount,
            float alphaMultiplier,
            float uv1YScale = 1f)
            => SubmitMesh(material, sortingLayerId, sortingOrder, layer, localToWorld, srcVertices, null, srcUv0,
                srcUv1, srcNormals, srcColors, srcVertexCount, srcTriangles, srcIndexCount, alphaMultiplier, uv1YScale);

        private static bool SubmitMesh(
            Material material, int sortingLayerId, int sortingOrder, int layer, Matrix4x4 localToWorld,
            Vector3[] srcVertices, Vector4[] uv4, Vector2[] uv2, Vector2[] srcUv1, Vector3[] srcNormals,
            Color32[] srcColors, int srcVertexCount, int[] srcTriangles, int srcIndexCount,
            float alphaMultiplier, float uv1YScale)
        {
            if (!material || srcVertices == null || srcColors == null || srcTriangles == null)
                return false;
            if (srcVertexCount <= 0 || srcIndexCount <= 0 || alphaMultiplier <= 0.0001f)
                return false;
            if (srcVertexCount > srcVertices.Length || srcVertexCount > (uv4?.Length ?? uv2?.Length ?? 0) ||
                srcVertexCount > srcColors.Length || srcIndexCount > srcTriangles.Length)
                return false;

            var bucket = Buckets.GetOrCreate(material, sortingLayerId, sortingOrder, layer, srcVertexCount);
            if (bucket == null)
                return false;

            if (groupActive)
                GroupSnapshots.Add(new BucketSnapshot(bucket));

            bucket.EnsureCapacity(srcVertexCount, srcIndexCount);

            int baseVert = bucket.VertexCount;
            var dstVerts = bucket.Vertices;
            var dstUv0 = bucket.Uv0;
            var dstColors = bucket.Colors;
            var dstIndices = bucket.Indices;

            bool copyNormals = srcNormals != null && srcNormals.Length >= srcVertexCount;
            bool copyUv1 = srcUv1 != null && srcUv1.Length >= srcVertexCount;
            float clampedAlpha = Mathf.Clamp01(alphaMultiplier);
            // TMP uses fixed-point alpha; the Vector2 overload rounds each scaled byte directly.
            int alphaMul256 = uv4 != null ? Mathf.RoundToInt(clampedAlpha * 256f) : 0;

            float m00 = localToWorld.m00, m01 = localToWorld.m01, m02 = localToWorld.m02, m03 = localToWorld.m03;
            float m10 = localToWorld.m10, m11 = localToWorld.m11, m12 = localToWorld.m12, m13 = localToWorld.m13;
            float m20 = localToWorld.m20, m21 = localToWorld.m21, m22 = localToWorld.m22, m23 = localToWorld.m23;

            Vector3 minB, maxB;
            if (bucket.HasBounds)
            {
                minB = bucket.BoundsMin;
                maxB = bucket.BoundsMax;
            }
            else
            {
                Vector3 v0 = srcVertices[0];
                minB = maxB = new Vector3(
                    m00 * v0.x + m01 * v0.y + m02 * v0.z + m03,
                    m10 * v0.x + m11 * v0.y + m12 * v0.z + m13,
                    m20 * v0.x + m21 * v0.y + m22 * v0.z + m23);
            }

            for (int i = 0; i < srcVertexCount; i++)
            {
                Vector3 v = srcVertices[i];
                float wx = m00 * v.x + m01 * v.y + m02 * v.z + m03;
                float wy = m10 * v.x + m11 * v.y + m12 * v.z + m13;
                float wz = m20 * v.x + m21 * v.y + m22 * v.z + m23;
                int di = baseVert + i;
                dstVerts[di].Set(wx, wy, wz);
                Color32 c = srcColors[i];
                if (uv4 != null)
                {
                    dstUv0[di] = uv4[i];
                    if (alphaMul256 < 256)
                        c.a = (byte)((c.a * alphaMul256 + 128) >> 8);
                }
                else
                {
                    var uv = uv2[i];
                    dstUv0[di].Set(uv.x, uv.y, 0f, 0f);
                    if (clampedAlpha != 1f)
                        c.a = (byte)Mathf.Clamp(Mathf.RoundToInt(c.a * clampedAlpha), 0, 255);
                }
                dstColors[di] = c;

                if (wx < minB.x) minB.x = wx; else if (wx > maxB.x) maxB.x = wx;
                if (wy < minB.y) minB.y = wy; else if (wy > maxB.y) maxB.y = wy;
                if (wz < minB.z) minB.z = wz; else if (wz > maxB.z) maxB.z = wz;
            }

            if (copyUv1)
            {
                var dstUv1 = bucket.Uv1 ??= new Vector2[dstVerts.Length];
                if (!bucket.HasUv1 && baseVert > 0)
                    Array.Clear(dstUv1, 0, baseVert);
                if (uv1YScale == 1f)
                {
                    Array.Copy(srcUv1, 0, dstUv1, baseVert, srcVertexCount);
                }
                else
                {
                    for (int i = 0; i < srcVertexCount; i++)
                    {
                        Vector2 u1 = srcUv1[i];
                        u1.y *= uv1YScale;
                        dstUv1[baseVert + i] = u1;
                    }
                }
            }
            else if (bucket.HasUv1)
            {
                Array.Clear(bucket.Uv1, baseVert, srcVertexCount);
            }

            if (copyNormals)
            {
                var dstNormals = bucket.Normals ??= new Vector3[dstVerts.Length];
                if (!bucket.HasNormals && baseVert > 0)
                {
                    for (int i = 0; i < baseVert; i++)
                        dstNormals[i] = Vector3.back;
                }
                for (int i = 0; i < srcVertexCount; i++)
                {
                    Vector3 v = srcNormals[i];
                    ref var normal = ref dstNormals[baseVert + i];
                    normal.Set(m00 * v.x + m01 * v.y + m02 * v.z,
                               m10 * v.x + m11 * v.y + m12 * v.z,
                               m20 * v.x + m21 * v.y + m22 * v.z);
                    normal.Normalize();
                }
            }
            else if (bucket.HasNormals)
            {
                for (int i = 0; i < srcVertexCount; i++)
                    bucket.Normals[baseVert + i] = Vector3.back;
            }

            int ii = bucket.IndexCount;
            for (int i = 0; i < srcIndexCount; i++)
                dstIndices[ii++] = baseVert + srcTriangles[i];

            bucket.VertexCount += srcVertexCount;
            bucket.IndexCount = ii;
            bucket.HasNormals |= copyNormals;
            bucket.HasUv1 |= copyUv1;
            bucket.HasBounds = true;
            bucket.BoundsMin = minB;
            bucket.BoundsMax = maxB;
            return true;
        }

        public static void FlushAll() => Buckets.Flush();

        public static void DisposeAll()
        {
            GroupSnapshots.Clear();
            groupActive = false;
            Buckets.Clear();
        }

        public static bool CanSubmit(Material material, int sortingLayerId, int sortingOrder, int layer, int requiredVertices) =>
            Buckets.CanSubmit(material, sortingLayerId, sortingOrder, layer, requiredVertices);
    }
}
