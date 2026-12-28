using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.TCE.Presentation
{
    public sealed class TceRendererSnapshotSource : ITcePresentationSource
    {
        private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        private static readonly List<Vector3> ScratchVertices = new();
        private static readonly List<int> ScratchTriangles = new();
        private static readonly List<Vector2> ScratchUvs = new();
        private static readonly List<Vector3> ScratchNormals = new();
        private static readonly List<Vector4> ScratchTangents = new();
        private static readonly List<Color32> ScratchColors32 = new();
        private readonly GameObject target;

        public TceRendererSnapshotSource(GameObject target)
        {
            this.target = target;
        }

        public bool TryCaptureSnapshot(TceVisualSnapshotRequest request, out TceVisualSnapshot snapshot) =>
            TryCaptureFromGameObject(target, request, out snapshot);

        internal static bool TryCaptureFromGameObject(GameObject target, TceVisualSnapshotRequest request, out TceVisualSnapshot snapshot)
        {
            snapshot = null;
            if (!target)
                return false;

            if (target.TryGetComponent<SkinnedMeshRenderer>(out var skinnedRenderer))
                return TryCaptureSkinnedMesh(skinnedRenderer, request, out snapshot);

            if (target.TryGetComponent<MeshFilter>(out var filter) &&
                target.TryGetComponent<MeshRenderer>(out var meshRenderer))
            {
                return TryCaptureMesh(filter, meshRenderer, request, out snapshot);
            }

            if (target.TryGetComponent<SpriteRenderer>(out var spriteRenderer))
                return TryCaptureSprite(spriteRenderer, request, out snapshot);

            return false;
        }

        private static bool TryCaptureSkinnedMesh(SkinnedMeshRenderer renderer, TceVisualSnapshotRequest request, out TceVisualSnapshot snapshot)
        {
            snapshot = null;
            if (!renderer || !renderer.sharedMesh)
                return false;

            var mesh = new Mesh { name = "TceSkinnedSnapshotMesh" };
            renderer.BakeMesh(mesh);
            mesh.MarkDynamic();
            snapshot = CreateMeshSnapshot(mesh, renderer, renderer.transform.localToWorldMatrix, renderer.gameObject.layer, request, ownsMesh: true);
            return true;
        }

        private static bool TryCaptureMesh(MeshFilter filter, MeshRenderer renderer, TceVisualSnapshotRequest request, out TceVisualSnapshot snapshot)
        {
            snapshot = null;
            var source = filter ? filter.sharedMesh : null;
            if (!source || !source.isReadable)
                return false;

            var mesh = new Mesh { name = "TceMeshSnapshot" };
            CopyMesh(source, mesh);
            mesh.MarkDynamic();
            snapshot = CreateMeshSnapshot(mesh, renderer, renderer.transform.localToWorldMatrix, renderer.gameObject.layer, request, ownsMesh: true);
            return true;
        }

        private static bool TryCaptureSprite(SpriteRenderer renderer, TceVisualSnapshotRequest request, out TceVisualSnapshot snapshot)
        {
            snapshot = null;
            if (!renderer || !renderer.sprite)
                return false;

            snapshot = new TceSpriteSnapshot(
                ApplyOffset(renderer.transform.localToWorldMatrix, request.Offset),
                renderer.gameObject.layer,
                renderer.sprite,
                renderer.sortingLayerID,
                renderer.sortingOrder);
            return true;
        }

        private static TceMeshSnapshot CreateMeshSnapshot(
            Mesh mesh,
            Renderer renderer,
            Matrix4x4 matrix,
            int layer,
            TceVisualSnapshotRequest request,
            bool ownsMesh)
        {
            matrix = ApplyOffset(matrix, request.Offset);
            var snapshot = new TceMeshSnapshot(matrix, layer, mesh, ownsMesh);
            var material = renderer ? renderer.sharedMaterial : null;
            if (request.CopyMainTexture && material && material.HasProperty(MainTexId))
                snapshot.MainTexture = material.GetTexture(MainTexId);
            return snapshot;
        }

        private static Matrix4x4 ApplyOffset(Matrix4x4 matrix, Vector3 offset)
        {
            if (offset == Vector3.zero)
                return matrix;

            Vector4 column = matrix.GetColumn(3);
            column.x += offset.x;
            column.y += offset.y;
            column.z += offset.z;
            matrix.SetColumn(3, column);
            return matrix;
        }

        private static void CopyMesh(Mesh source, Mesh target)
        {
            try
            {
                target.Clear();
                target.indexFormat = source.indexFormat;

                ScratchVertices.Clear();
                source.GetVertices(ScratchVertices);
                target.SetVertices(ScratchVertices);

                int subMeshCount = source.subMeshCount;
                target.subMeshCount = subMeshCount;
                for (int i = 0; i < subMeshCount; i++)
                {
                    ScratchTriangles.Clear();
                    source.GetTriangles(ScratchTriangles, i);
                    target.SetTriangles(ScratchTriangles, i, calculateBounds: false);
                }

                ScratchUvs.Clear();
                source.GetUVs(0, ScratchUvs);
                if (ScratchUvs.Count > 0)
                    target.SetUVs(0, ScratchUvs);

                ScratchNormals.Clear();
                source.GetNormals(ScratchNormals);
                if (ScratchNormals.Count > 0)
                    target.SetNormals(ScratchNormals);

                ScratchTangents.Clear();
                source.GetTangents(ScratchTangents);
                if (ScratchTangents.Count > 0)
                    target.SetTangents(ScratchTangents);

                ScratchColors32.Clear();
                source.GetColors(ScratchColors32);
                if (ScratchColors32.Count > 0)
                    target.SetColors(ScratchColors32);

                target.RecalculateBounds();
            }
            finally
            {
                ScratchVertices.Clear();
                ScratchTriangles.Clear();
                ScratchUvs.Clear();
                ScratchNormals.Clear();
                ScratchTangents.Clear();
                ScratchColors32.Clear();
            }
        }
    }
}
