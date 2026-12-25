using UnityEngine;
using ZeroEngine.Render;

namespace ZeroEngine.FloatingText
{
    /// <summary>Destination for animated glyph geometry. The runtime submits to DynamicMeshBatch; previews draw directly.</summary>
    public interface IFloatingTextDrawTarget
    {
        bool Draw(FloatingTextStyle style, FloatingTextGeometry.SubMesh subMesh, in Matrix4x4 localToWorld,
            float alpha, float uv1YScale = 1f);
    }

    /// <summary>Default runtime target: one batched MeshRenderer per material and sorting state.</summary>
    public sealed class DynamicMeshBatchDrawTarget : IFloatingTextDrawTarget
    {
        public static readonly DynamicMeshBatchDrawTarget Instance = new();

        public bool Draw(FloatingTextStyle style, FloatingTextGeometry.SubMesh subMesh, in Matrix4x4 localToWorld,
            float alpha, float uv1YScale = 1f) =>
            DynamicMeshBatch.Submit(subMesh.Material, style.SortingLayerId, style.SortingOrder, style.Layer, localToWorld,
                subMesh.Vertices, subMesh.Uv0, subMesh.Uv1, null, subMesh.Colors, subMesh.VertexCount,
                subMesh.Triangles, subMesh.IndexCount, alpha, uv1YScale);
    }
}
