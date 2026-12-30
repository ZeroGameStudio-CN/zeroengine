using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.EditorTools.SceneOptimization
{
    /// <summary>
    /// Editor utility for safely reading mesh geometry into a CPU-readable clone via
    /// <see cref="Mesh.AcquireReadOnlyMeshData(Mesh)"/> without mutating imported asset
    /// <c>isReadable</c> settings or <c>.meta</c> files.
    /// </summary>
    public static class EditorMeshReadbackUtility
    {
        /// <summary>
        /// Creates a temporary CPU-readable triangle-mesh clone suitable for build-time combining
        /// or simplification, even when <paramref name="source"/> has <c>isReadable == false</c>.
        /// Returns <c>null</c> if the mesh is empty or contains non-triangle submeshes.
        /// </summary>
        public static Mesh CreateReadableClone(Mesh source, bool flipTriangleWinding = false)
        {
            if (!IsValidTriangleSource(source))
                return null;

            using Mesh.MeshDataArray dataArray = Mesh.AcquireReadOnlyMeshData(source);
            Mesh.MeshData data = dataArray[0];
            if (!ValidateMeshData(data, source.subMeshCount))
                return null;

            int vertCount = data.vertexCount;
            var clone = new Mesh
            {
                name = flipTriangleWinding ? source.name + "_ReadableFlipTmp" : source.name + "_ReadableTmp",
                indexFormat = vertCount > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16,
                subMeshCount = source.subMeshCount
            };

            CopyVertexAttributes(data, clone, vertCount, flipTriangleWinding);
            for (int ch = 0; ch < 4; ch++)
                CopyUvChannel(data, clone, vertCount, ch);
            CopySubMeshIndices(data, clone, source.subMeshCount, flipTriangleWinding);

            clone.bounds = source.bounds;
            return clone;
        }

        private static bool IsValidTriangleSource(Mesh source)
        {
            if (source == null || source.vertexCount <= 0 || source.subMeshCount <= 0)
                return false;

            for (int s = 0; s < source.subMeshCount; s++)
            {
                if (source.GetTopology(s) != MeshTopology.Triangles)
                    return false;
            }
            return true;
        }

        private static bool ValidateMeshData(Mesh.MeshData data, int expectedSubMeshes)
        {
            if (data.vertexCount <= 0 || data.subMeshCount != expectedSubMeshes)
                return false;

            for (int s = 0; s < expectedSubMeshes; s++)
            {
                SubMeshDescriptor descriptor = data.GetSubMesh(s);
                if (descriptor.topology != MeshTopology.Triangles
                    || descriptor.indexCount <= 0
                    || (descriptor.indexCount % 3) != 0)
                {
                    return false;
                }
            }
            return true;
        }

        private static void CopyVertexAttributes(Mesh.MeshData data, Mesh target, int vertCount, bool flipTriangleWinding)
        {
            using (var verts = new NativeArray<Vector3>(vertCount, Allocator.Temp))
            {
                data.GetVertices(verts);
                target.SetVertices(verts);
            }

            if (data.HasVertexAttribute(VertexAttribute.Normal))
            {
                using var normals = new NativeArray<Vector3>(vertCount, Allocator.Temp);
                data.GetNormals(normals);
                target.SetNormals(normals);
            }

            if (data.HasVertexAttribute(VertexAttribute.Tangent))
            {
                using var tangents = new NativeArray<Vector4>(vertCount, Allocator.Temp);
                data.GetTangents(tangents);
                if (flipTriangleWinding)
                    FlipTangentHandedness(tangents);
                target.SetTangents(tangents);
            }

            if (data.HasVertexAttribute(VertexAttribute.Color))
            {
                using var colors = new NativeArray<Color32>(vertCount, Allocator.Temp);
                data.GetColors(colors);
                target.SetColors(colors);
            }
        }

        private static void FlipTangentHandedness(NativeArray<Vector4> tangents)
        {
            for (int i = 0; i < tangents.Length; i++)
            {
                Vector4 t = tangents[i];
                t.w = -t.w;
                tangents[i] = t;
            }
        }

        private static void CopyUvChannel(Mesh.MeshData data, Mesh target, int vertCount, int channel)
        {
            var attr = (VertexAttribute)((int)VertexAttribute.TexCoord0 + channel);
            if (!data.HasVertexAttribute(attr))
                return;

            int dim = data.GetVertexAttributeDimension(attr);
            if (dim == 2)
            {
                using var uv2 = new NativeArray<Vector2>(vertCount, Allocator.Temp);
                data.GetUVs(channel, uv2);
                target.SetUVs(channel, uv2);
            }
            else if (dim == 3)
            {
                using var uv3 = new NativeArray<Vector3>(vertCount, Allocator.Temp);
                data.GetUVs(channel, uv3);
                target.SetUVs(channel, uv3);
            }
            else if (dim == 4)
            {
                using var uv4 = new NativeArray<Vector4>(vertCount, Allocator.Temp);
                data.GetUVs(channel, uv4);
                target.SetUVs(channel, uv4);
            }
        }

        private static void CopySubMeshIndices(Mesh.MeshData data, Mesh target, int subMeshCount, bool flipTriangleWinding)
        {
            for (int s = 0; s < subMeshCount; s++)
            {
                SubMeshDescriptor descriptor = data.GetSubMesh(s);
                using var indices = new NativeArray<int>(descriptor.indexCount, Allocator.Temp);
                data.GetIndices(indices, s);

                if (flipTriangleWinding)
                    FlipTriangleIndices(indices);

                target.SetIndices(indices, MeshTopology.Triangles, s, calculateBounds: false);
            }
        }

        private static void FlipTriangleIndices(NativeArray<int> indices)
        {
            for (int i = 0; i < indices.Length; i += 3)
            {
                int tmp = indices[i + 1];
                indices[i + 1] = indices[i + 2];
                indices[i + 2] = tmp;
            }
        }
    }
}
