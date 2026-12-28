using System;
using UnityEngine;
using UnityEngine.Rendering;
using ZeroEngine.World.WorldGraph;
using Object = UnityEngine.Object;

namespace ZeroEngine.World.Presentation
{
    /// <summary>在主线程把一片已校验的 ZMC1 三角形交给 Unity，返回的网格由区块宿主释放。</summary>
    public static class RoadMeshUpload
    {
        private static readonly VertexAttributeDescriptor[] Layout =
        {
            new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
            new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3),
            new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4)
        };
        private static readonly ushort[] Indices = MakeIndices();

        private static ushort[] MakeIndices()
        {
            var indices = new ushort[RoadChunkData.MaxPartVertices];
            for (int i = 0; i < indices.Length; i++) indices[i] = (ushort)i;
            return indices;
        }

        public static Mesh Upload(RoadChunkData.Part part)
        {
            if (part == null) throw new ArgumentNullException(nameof(part));
            var bounds = new Bounds();
            bounds.SetMinMax(new Vector3(part.MinX, part.MinY, part.MinZ), new Vector3(part.MaxX, part.MaxY, part.MaxZ));
            bounds.Expand(.32f);
            int count = part.Vertices;
            var mesh = new Mesh { name = part.Surface, hideFlags = HideFlags.DontSave };
            try
            {
                const MeshUpdateFlags flags = MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices;
                mesh.SetVertexBufferParams(count, Layout);
                mesh.SetVertexBufferData(part.Data.Array, part.Data.Offset, 0, part.Data.Count, 0, flags);
                mesh.SetIndexBufferParams(count, IndexFormat.UInt16);
                mesh.SetIndexBufferData(Indices, 0, 0, count, flags);
                mesh.subMeshCount = 1;
                mesh.SetSubMesh(0, new SubMeshDescriptor(0, count)
                {
                    bounds = bounds, vertexCount = count
                }, flags);
                mesh.bounds = bounds;
                mesh.UploadMeshData(true);
                return mesh;
            }
            catch
            {
                if (Application.isPlaying) Object.Destroy(mesh);
                else Object.DestroyImmediate(mesh);
                throw;
            }
        }
    }
}
