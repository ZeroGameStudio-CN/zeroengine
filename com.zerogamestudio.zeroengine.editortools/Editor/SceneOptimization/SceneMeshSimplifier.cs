using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.EditorTools.SceneOptimization
{
    /// <summary>
    /// Options controlling build-time / authoring-time mesh simplification.
    /// </summary>
    public sealed class SceneMeshSimplifyOptions
    {
        /// <summary>
        /// When <c>true</c>, separates clusters by quantized surface normal direction and preserves
        /// vertex colors, normals, and UV0 so architectural corners and material color boundaries stay crisp.
        /// Set to <c>false</c> for silhouette-only shadow proxy generation.
        /// </summary>
        public bool PreserveVisualAttributes { get; set; } = true;

        /// <summary>Minimum triangle count retained after simplification.</summary>
        public int MinOutputTriangles { get; set; } = 12;

        /// <summary>Maximum adaptive cell-size refinement passes to approach the target triangle ratio.</summary>
        public int MaxIterations { get; set; } = 3;

        /// <summary>Deduplicate identical oriented triangles produced by cluster collapse.</summary>
        public bool DeduplicateTriangles { get; set; } = true;
    }

    /// <summary>
    /// Fast, deterministic, zero-dependency pure-C# mesh simplifier based on area-weighted,
    /// normal-preserving spatial vertex clustering. Operates safely on non-manifold meshes
    /// and non-readable imported meshes via <see cref="Mesh.AcquireReadOnlyMeshData(Mesh)"/>.
    /// </summary>
    public static class SceneMeshSimplifier
    {
        private readonly struct ClusterKey : IEquatable<ClusterKey>
        {
            public readonly int X;
            public readonly int Y;
            public readonly int Z;
            public readonly int NormalBucket;

            public ClusterKey(int x, int y, int z, int normalBucket)
            {
                X = x;
                Y = y;
                Z = z;
                NormalBucket = normalBucket;
            }

            public bool Equals(ClusterKey other) =>
                X == other.X && Y == other.Y && Z == other.Z && NormalBucket == other.NormalBucket;

            public override bool Equals(object obj) => obj is ClusterKey other && Equals(other);
            public override int GetHashCode() => HashCode.Combine(X, Y, Z, NormalBucket);
        }

        private readonly struct TriangleKey : IEquatable<TriangleKey>
        {
            public readonly int A;
            public readonly int B;
            public readonly int C;

            public TriangleKey(int a, int b, int c)
            {
                if (a <= b && a <= c) { A = a; B = b; C = c; }
                else if (b <= a && b <= c) { A = b; B = c; C = a; }
                else { A = c; B = a; C = b; }
            }

            public bool Equals(TriangleKey other) => A == other.A && B == other.B && C == other.C;
            public override bool Equals(object obj) => obj is TriangleKey other && Equals(other);
            public override int GetHashCode() => HashCode.Combine(A, B, C);
        }

        private struct ClusterAccumulator
        {
            public Vector3 PositionSum;
            public Vector3 NormalSum;
            public Vector4 ColorSum;
            public Vector2 Uv0Sum;
            public float WeightSum;
        }

        private sealed class SourceGeometry
        {
            public Vector3[] Positions;
            public Vector3[] Normals;
            public Color32[] Colors;
            public Vector2[] Uv0;
            public int[] Indices;
            public float[] VertexWeights;
            public Vector3 MinBounds;
            public float MaxDimension;
            public float AverageEdge;
            public int SourceTriangles;
        }

        /// <summary>
        /// Simplifies a single-submesh triangle mesh toward <paramref name="targetTriangleRatio"/>
        /// (clamped to <c>[0.05, 0.95]</c>). Returns <c>null</c> if the mesh cannot be simplified
        /// further or is not a valid single-submesh triangle mesh. Never mutates <paramref name="source"/>.
        /// </summary>
        public static Mesh Simplify(Mesh source, float targetTriangleRatio, SceneMeshSimplifyOptions options = null)
        {
            if (source == null || source.subMeshCount != 1 || source.vertexCount <= 0)
                return null;
            if (source.GetTopology(0) != MeshTopology.Triangles)
                return null;

            options ??= new SceneMeshSimplifyOptions();
            int minOutputTriangles = Mathf.Max(4, options.MinOutputTriangles);
            int maxIterations = Mathf.Clamp(options.MaxIterations, 1, 6);
            float clampedRatio = Mathf.Clamp(targetTriangleRatio, 0.05f, 0.95f);

            SourceGeometry geom = ReadSourceGeometry(source, options.PreserveVisualAttributes, minOutputTriangles);
            if (geom == null)
                return null;

            int targetTriangles = Mathf.Max(minOutputTriangles, Mathf.RoundToInt(geom.SourceTriangles * clampedRatio));
            float cellSize = EstimateInitialCellSize(geom, clampedRatio, options.PreserveVisualAttributes);

            List<ClusterAccumulator> bestClusters = null;
            List<int> bestIndices = null;
            int bestError = int.MaxValue;

            var vertexMap = new int[geom.Positions.Length];
            var keyToCluster = new Dictionary<ClusterKey, int>(geom.Positions.Length / 2 + 16);
            var seenTriangles = options.DeduplicateTriangles ? new HashSet<TriangleKey>() : null;

            for (int iter = 0; iter < maxIterations; iter++)
            {
                RunClusteringPass(geom, cellSize, options.PreserveVisualAttributes, vertexMap, keyToCluster, seenTriangles, out var clusters, out var outIndices);
                int outTris = outIndices.Count / 3;

                if (outTris >= minOutputTriangles && outTris < geom.SourceTriangles)
                {
                    int err = Mathf.Abs(outTris - targetTriangles);
                    if (err < bestError)
                    {
                        bestError = err;
                        bestClusters = clusters;
                        bestIndices = outIndices;
                    }

                    if (outTris >= targetTriangles * 0.80f && outTris <= targetTriangles * 1.25f)
                        break;
                }

                cellSize = RefineCellSize(cellSize, outTris, minOutputTriangles, targetTriangles, geom.MaxDimension);
            }

            if (bestIndices == null || bestClusters == null || bestIndices.Count < 3)
                return null;

            string meshName = source.name + (options.PreserveVisualAttributes ? "_LOD" : "_ShadowProxy");
            return BuildCompactedMesh(meshName, geom, bestClusters, bestIndices);
        }

        private static SourceGeometry ReadSourceGeometry(Mesh source, bool preserveVisualAttributes, int minOutputTriangles)
        {
            using Mesh.MeshDataArray dataArray = Mesh.AcquireReadOnlyMeshData(source);
            Mesh.MeshData data = dataArray[0];
            int vertCount = data.vertexCount;
            SubMeshDescriptor subMesh = data.GetSubMesh(0);
            if (vertCount <= 0 || subMesh.topology != MeshTopology.Triangles || subMesh.indexCount < 9 || (subMesh.indexCount % 3) != 0)
                return null;

            int sourceTriCount = subMesh.indexCount / 3;
            if (sourceTriCount <= minOutputTriangles)
                return null;

            var geom = new SourceGeometry
            {
                Positions = ReadVector3Attribute(data, vertCount, isNormal: false),
                Normals = data.HasVertexAttribute(VertexAttribute.Normal) ? ReadVector3Attribute(data, vertCount, isNormal: true) : null,
                Colors = preserveVisualAttributes && data.HasVertexAttribute(VertexAttribute.Color) ? ReadColors(data, vertCount) : null,
                Uv0 = preserveVisualAttributes && HasUv0Vec2(data) ? ReadUv0(data, vertCount) : null,
                Indices = ReadIndices(data, subMesh.indexCount),
                SourceTriangles = sourceTriCount
            };

            return PopulateGeometryMetrics(geom) ? geom : null;
        }

        private static Vector3[] ReadVector3Attribute(Mesh.MeshData data, int count, bool isNormal)
        {
            var result = new Vector3[count];
            using var buf = new NativeArray<Vector3>(count, Allocator.Temp);
            if (isNormal) data.GetNormals(buf);
            else data.GetVertices(buf);
            buf.CopyTo(result);
            return result;
        }

        private static Color32[] ReadColors(Mesh.MeshData data, int count)
        {
            var result = new Color32[count];
            using var buf = new NativeArray<Color32>(count, Allocator.Temp);
            data.GetColors(buf);
            buf.CopyTo(result);
            return result;
        }

        private static bool HasUv0Vec2(Mesh.MeshData data) =>
            data.HasVertexAttribute(VertexAttribute.TexCoord0)
            && data.GetVertexAttributeDimension(VertexAttribute.TexCoord0) == 2;

        private static Vector2[] ReadUv0(Mesh.MeshData data, int count)
        {
            var result = new Vector2[count];
            using var buf = new NativeArray<Vector2>(count, Allocator.Temp);
            data.GetUVs(0, buf);
            buf.CopyTo(result);
            return result;
        }

        private static int[] ReadIndices(Mesh.MeshData data, int count)
        {
            var result = new int[count];
            using var buf = new NativeArray<int>(count, Allocator.Temp);
            data.GetIndices(buf, 0);
            buf.CopyTo(result);
            return result;
        }

        private static bool PopulateGeometryMetrics(SourceGeometry geom)
        {
            Vector3[] positions = geom.Positions;
            Vector3 minB = positions[0];
            Vector3 maxB = positions[0];
            for (int i = 1; i < positions.Length; i++)
            {
                minB = Vector3.Min(minB, positions[i]);
                maxB = Vector3.Max(maxB, positions[i]);
            }

            Vector3 extent = maxB - minB;
            if (extent.sqrMagnitude <= 1e-10f)
                return false;

            var weights = new float[positions.Length];
            double edgeSum = 0d;
            int edgeCount = 0;
            int[] indices = geom.Indices;

            for (int t = 0; t < indices.Length; t += 3)
            {
                int i0 = indices[t];
                int i1 = indices[t + 1];
                int i2 = indices[t + 2];
                if ((uint)i0 >= (uint)positions.Length || (uint)i1 >= (uint)positions.Length || (uint)i2 >= (uint)positions.Length)
                    continue;

                Vector3 e0 = positions[i1] - positions[i0];
                Vector3 e1 = positions[i2] - positions[i0];
                Vector3 e2 = positions[i2] - positions[i1];

                float weight = Mathf.Max(0.5f * Vector3.Cross(e0, e1).magnitude, 1e-5f);
                weights[i0] += weight;
                weights[i1] += weight;
                weights[i2] += weight;

                AccumulateEdge(e0.magnitude, ref edgeSum, ref edgeCount);
                AccumulateEdge(e1.magnitude, ref edgeSum, ref edgeCount);
                AccumulateEdge(e2.magnitude, ref edgeSum, ref edgeCount);
            }

            if (edgeCount == 0)
                return false;

            geom.VertexWeights = weights;
            geom.MinBounds = minB;
            geom.MaxDimension = Mathf.Max(extent.x, Mathf.Max(extent.y, extent.z));
            geom.AverageEdge = (float)(edgeSum / edgeCount);
            return true;
        }

        private static void AccumulateEdge(float length, ref double sum, ref int count)
        {
            if (length <= 1e-6f)
                return;
            sum += length;
            count++;
        }

        private static float EstimateInitialCellSize(SourceGeometry geom, float ratio, bool preserveVisualAttributes)
        {
            float scale = preserveVisualAttributes ? 0.95f : 0.85f;
            float raw = geom.AverageEdge * Mathf.Sqrt(1f / ratio) * scale;
            return Mathf.Clamp(raw, 1e-4f, Mathf.Max(geom.MaxDimension * 0.35f, 1e-3f));
        }

        private static float RefineCellSize(float current, int outTris, int minOutputTriangles, int targetTriangles, float maxDim)
        {
            float next = outTris <= minOutputTriangles
                ? current * 0.52f
                : current * Mathf.Clamp(Mathf.Sqrt((float)outTris / Mathf.Max(targetTriangles, 1)), 0.5f, 2.2f);
            return Mathf.Clamp(next, 1e-4f, Mathf.Max(maxDim * 0.5f, 1e-3f));
        }

        private static void RunClusteringPass(
            SourceGeometry geom,
            float cellSize,
            bool preserveVisualAttributes,
            int[] vertexMap,
            Dictionary<ClusterKey, int> keyToCluster,
            HashSet<TriangleKey> seenTriangles,
            out List<ClusterAccumulator> clusters,
            out List<int> outIndices)
        {
            keyToCluster.Clear();
            int vertCount = geom.Positions.Length;
            clusters = new List<ClusterAccumulator>(vertCount / 2 + 16);
            float invCell = 1f / Mathf.Max(cellSize, 1e-5f);

            for (int i = 0; i < vertCount; i++)
            {
                Vector3 p = geom.Positions[i];
                int qx = Mathf.FloorToInt((p.x - geom.MinBounds.x) * invCell);
                int qy = Mathf.FloorToInt((p.y - geom.MinBounds.y) * invCell);
                int qz = Mathf.FloorToInt((p.z - geom.MinBounds.z) * invCell);
                int nBucket = preserveVisualAttributes && geom.Normals != null
                    ? QuantizeNormalBucket(geom.Normals[i])
                    : 0;

                var key = new ClusterKey(qx, qy, qz, nBucket);
                if (!keyToCluster.TryGetValue(key, out int clusterIndex))
                {
                    clusterIndex = clusters.Count;
                    keyToCluster.Add(key, clusterIndex);
                    clusters.Add(default);
                }

                vertexMap[i] = clusterIndex;
                clusters[clusterIndex] = AccumulateVertex(clusters[clusterIndex], geom, i);
            }

            outIndices = RemapTriangles(geom.Indices, vertCount, vertexMap, seenTriangles);
        }

        private static ClusterAccumulator AccumulateVertex(ClusterAccumulator acc, SourceGeometry geom, int i)
        {
            float w = geom.VertexWeights[i] > 0f ? geom.VertexWeights[i] : 1e-5f;
            acc.PositionSum += geom.Positions[i] * w;
            if (geom.Normals != null)
                acc.NormalSum += geom.Normals[i] * w;
            if (geom.Colors != null)
            {
                Color32 c = geom.Colors[i];
                acc.ColorSum += new Vector4(c.r, c.g, c.b, c.a) * w;
            }
            if (geom.Uv0 != null)
                acc.Uv0Sum += geom.Uv0[i] * w;
            acc.WeightSum += w;
            return acc;
        }

        private static List<int> RemapTriangles(int[] indices, int vertCount, int[] vertexMap, HashSet<TriangleKey> seenTriangles)
        {
            var outIndices = new List<int>(indices.Length);
            seenTriangles?.Clear();
            for (int t = 0; t < indices.Length; t += 3)
            {
                int i0 = indices[t];
                int i1 = indices[t + 1];
                int i2 = indices[t + 2];
                if ((uint)i0 >= (uint)vertCount || (uint)i1 >= (uint)vertCount || (uint)i2 >= (uint)vertCount)
                    continue;

                int c0 = vertexMap[i0];
                int c1 = vertexMap[i1];
                int c2 = vertexMap[i2];
                if (c0 == c1 || c1 == c2 || c2 == c0)
                    continue;
                if (seenTriangles != null && !seenTriangles.Add(new TriangleKey(c0, c1, c2)))
                    continue;

                outIndices.Add(c0);
                outIndices.Add(c1);
                outIndices.Add(c2);
            }
            return outIndices;
        }

        private static Mesh BuildCompactedMesh(
            string name,
            SourceGeometry geom,
            List<ClusterAccumulator> clusters,
            List<int> indices)
        {
            var remap = new int[clusters.Count];
            Array.Fill(remap, -1);

            var finalPositions = new List<Vector3>(clusters.Count);
            List<Vector3> finalNormals = geom.Normals != null ? new List<Vector3>(clusters.Count) : null;
            List<Color32> finalColors = geom.Colors != null ? new List<Color32>(clusters.Count) : null;
            List<Vector2> finalUv0 = geom.Uv0 != null ? new List<Vector2>(clusters.Count) : null;

            for (int i = 0; i < indices.Count; i++)
            {
                int oldIdx = indices[i];
                int newIdx = remap[oldIdx];
                if (newIdx < 0)
                {
                    newIdx = finalPositions.Count;
                    remap[oldIdx] = newIdx;
                    AppendClusterVertex(clusters[oldIdx], finalPositions, finalNormals, finalColors, finalUv0);
                }
                indices[i] = newIdx;
            }

            if (finalPositions.Count < 3 || indices.Count < 3)
                return null;

            var simplified = new Mesh
            {
                name = name,
                indexFormat = finalPositions.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16
            };
            simplified.SetVertices(finalPositions);
            if (finalNormals != null) simplified.SetNormals(finalNormals);
            if (finalColors != null) simplified.SetColors(finalColors);
            if (finalUv0 != null) simplified.SetUVs(0, finalUv0);
            simplified.SetTriangles(indices, 0, calculateBounds: true);
            if (finalNormals == null)
                simplified.RecalculateNormals();
            return simplified;
        }

        private static void AppendClusterVertex(
            ClusterAccumulator acc,
            List<Vector3> positions,
            List<Vector3> normals,
            List<Color32> colors,
            List<Vector2> uv0)
        {
            float invW = acc.WeightSum > 1e-12f ? 1f / acc.WeightSum : 1f;
            positions.Add(acc.PositionSum * invW);

            if (normals != null)
            {
                Vector3 n = acc.NormalSum;
                normals.Add(n.sqrMagnitude > 1e-10f ? n.normalized : Vector3.up);
            }

            if (colors != null)
            {
                Vector4 c = acc.ColorSum * invW;
                colors.Add(new Color32(
                    (byte)Mathf.Clamp(Mathf.RoundToInt(c.x), 0, 255),
                    (byte)Mathf.Clamp(Mathf.RoundToInt(c.y), 0, 255),
                    (byte)Mathf.Clamp(Mathf.RoundToInt(c.z), 0, 255),
                    (byte)Mathf.Clamp(Mathf.RoundToInt(c.w), 0, 255)));
            }

            if (uv0 != null)
                uv0.Add(acc.Uv0Sum * invW);
        }

        private static int QuantizeNormalBucket(Vector3 normal)
        {
            if (normal.sqrMagnitude <= 1e-10f)
                return 0;

            Vector3 n = normal.normalized;
            int qx = Mathf.Clamp(Mathf.RoundToInt(n.x * 1.4f), -1, 1) + 1;
            int qy = Mathf.Clamp(Mathf.RoundToInt(n.y * 1.4f), -1, 1) + 1;
            int qz = Mathf.Clamp(Mathf.RoundToInt(n.z * 1.4f), -1, 1) + 1;
            return (qx * 9) + (qy * 3) + qz;
        }
    }
}
