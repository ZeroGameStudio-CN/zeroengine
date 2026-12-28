using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ZeroEngine.Render.Tests.Editor
{
    public sealed class DynamicBatchingTests
    {
        private Material matA;
        private Material matB;

        [SetUp]
        public void SetUp()
        {
            DynamicRibbonBatch.DisposeAll();
            DynamicMeshBatch.DisposeAll();
            var shader = Shader.Find("Sprites/Default");
            matA = new Material(shader) { name = "BatchTestMatA" };
            matB = new Material(shader) { name = "BatchTestMatB" };
        }

        [TearDown]
        public void TearDown()
        {
            DynamicRibbonBatch.DisposeAll();
            DynamicMeshBatch.DisposeAll();
            if (matA) Object.DestroyImmediate(matA);
            if (matB) Object.DestroyImmediate(matB);
        }

        [Test]
        public void DynamicRibbonBatch_MergesSameBucketAndDisablesWhenEmpty()
        {
            var pts = new[] { Vector3.zero, new Vector3(1f, 0f, 0f), new Vector3(2f, 1f, 0f) };
            DynamicRibbonBatch.SubmitLinearPolyline(matA, 0, 10, 0, pts, pts.Length, 0.2f, 0.1f, Color.white, Color.cyan);
            DynamicRibbonBatch.SubmitLinearPolyline(matA, 0, 10, 0, pts, pts.Length, 0.2f, 0.1f, Color.white, Color.cyan);
            DynamicRibbonBatch.SubmitLinearPolyline(matB, 0, 10, 0, pts, pts.Length, 0.2f, 0.1f, Color.yellow, Color.red);
            DynamicRibbonBatch.FlushAll();

            var driver = DynamicRibbonBatch.DriverObject;
            Assert.That(driver, Is.Not.Null);
            var renderers = driver.GetComponentsInChildren<MeshRenderer>(true);
            Assert.That(renderers.Length, Is.EqualTo(2));
            foreach (var r in renderers) Assert.That(r.enabled, Is.True);

            var filterA = renderers[0].GetComponent<MeshFilter>();
            Assert.That(filterA.sharedMesh.vertexCount, Is.EqualTo(12)); // 2 polylines * 3 points * 2 verts

            // Next empty frame disables all batch renderers.
            DynamicRibbonBatch.FlushAll();
            foreach (var r in renderers) Assert.That(r.enabled, Is.False);
        }

        [Test]
        public void DynamicMeshBatch_TransformsVerticesAppliesAlphaAndPreservesUv1BoldSign()
        {
            var verts = new[]
            {
                new Vector3(0f, 0f, 0f),
                new Vector3(1f, 0f, 0f),
                new Vector3(1f, 1f, 0f),
                new Vector3(0f, 1f, 0f)
            };
            var uv0 = new[] { Vector4.zero, new Vector4(1, 0, 0, 0), new Vector4(1, 1, 0, 0), new Vector4(0, 1, 0, 0) };
            var uv1 = new[] { new Vector2(0f, -2f), new Vector2(0f, -2f), new Vector2(0f, -2f), new Vector2(0f, -2f) };
            var cols = new[] { new Color32(255, 255, 255, 200), new Color32(255, 255, 255, 200), new Color32(255, 255, 255, 200), new Color32(255, 255, 255, 200) };
            var tris = new[] { 0, 1, 2, 0, 2, 3 };

            var matrix = Matrix4x4.TRS(new Vector3(5f, 3f, 0f), Quaternion.identity, new Vector3(2f, 2f, 1f));
            DynamicMeshBatch.Submit(matA, 0, 20, 0, matrix, verts, uv0, uv1, null, cols, 4, tris, 6, 0.5f, 2f);
            DynamicMeshBatch.FlushAll();

            var driver = DynamicMeshBatch.DriverObject;
            Assert.That(driver, Is.Not.Null);
            var mr = driver.GetComponentInChildren<MeshRenderer>(true);
            Assert.That(mr.enabled, Is.True);
            var mesh = mr.GetComponent<MeshFilter>().sharedMesh;
            Assert.That(mesh.vertexCount, Is.EqualTo(4));
            Assert.That(mesh.vertices[0], Is.EqualTo(new Vector3(5f, 3f, 0f)));
            Assert.That(mesh.vertices[2], Is.EqualTo(new Vector3(7f, 5f, 0f)));
            Assert.That(mesh.colors32[0].a, Is.EqualTo(100));
            var outUv1 = new System.Collections.Generic.List<Vector2>();
            mesh.GetUVs(1, outUv1);
            Assert.That(outUv1[0].y, Is.EqualTo(-4f).Within(0.001f)); // bold negative sign preserved
        }

        [Test]
        public void DynamicMeshBatch_RollbackGroupRestoresExactPriorBucketState()
        {
            var verts = new[] { Vector3.zero, Vector3.right, Vector3.one, Vector3.up };
            var uv0 = new[] { Vector4.zero, new Vector4(1, 0, 0, 0), new Vector4(1, 1, 0, 0), new Vector4(0, 1, 0, 0) };
            var cols = new[] { new Color32(255, 255, 255, 255), new Color32(255, 255, 255, 255), new Color32(255, 255, 255, 255), new Color32(255, 255, 255, 255) };
            var tris = new[] { 0, 1, 2, 0, 2, 3 };

            // First committed quad
            Assert.That(DynamicMeshBatch.Submit(matA, 0, 20, 0, Matrix4x4.identity, verts, uv0, null, null, cols, 4, tris, 6, 1f), Is.True);

            // Second group writes two quads across two materials then rolls back
            DynamicMeshBatch.BeginGroup();
            Assert.That(DynamicMeshBatch.Submit(matA, 0, 20, 0, Matrix4x4.identity, verts, uv0, null, null, cols, 4, tris, 6, 1f), Is.True);
            Assert.That(DynamicMeshBatch.Submit(matB, 0, 20, 0, Matrix4x4.identity, verts, uv0, null, null, cols, 4, tris, 6, 1f), Is.True);
            DynamicMeshBatch.EndGroup(commit: false);

            DynamicMeshBatch.FlushAll();
            var renderers = DynamicMeshBatch.DriverObject.GetComponentsInChildren<MeshRenderer>(true);
            int enabledCount = 0;
            foreach (var r in renderers)
            {
                if (r.sharedMaterial == matA)
                {
                    Assert.That(r.enabled, Is.True);
                    Assert.That(r.GetComponent<MeshFilter>().sharedMesh.vertexCount, Is.EqualTo(4));
                    enabledCount++;
                }
                else if (r.sharedMaterial == matB)
                {
                    Assert.That(r.enabled, Is.False);
                }
            }
            Assert.That(enabledCount, Is.EqualTo(1));
        }

        [Test]
        public void DynamicRibbonBatch_MixedSubmitPolylineThenLinearOver64PointsDoesNotThrow()
        {
            var pts = new Vector3[128];
            for (int i = 0; i < pts.Length; i++)
                pts[i] = new Vector3(i * 0.25f, Mathf.Sin(i * 0.1f), 0f);

            Assert.That(DynamicRibbonBatch.SubmitPolyline(matA, 0, 10, 0, pts, pts.Length, 0.2f, Color.white, Color.cyan), Is.True);
            Assert.That(DynamicRibbonBatch.SubmitLinearPolyline(matA, 0, 10, 0, pts, pts.Length, 0.2f, 0.1f, Color.white, Color.cyan), Is.True);
            DynamicRibbonBatch.FlushAll();

            var driver = DynamicRibbonBatch.DriverObject;
            Assert.That(driver, Is.Not.Null);
            var mesh = driver.GetComponentInChildren<MeshFilter>(true).sharedMesh;
            Assert.That(mesh.vertexCount, Is.EqualTo(pts.Length * 4));
        }

        [Test]
        public void DynamicRibbonBatch_LinearAndGeneralPolylineMatchUvOrientationAndArcLengthInterpolation()
        {
            // Non-uniform spacing: segments of length 1 and 9 -> midpoint u = 0.1, NOT 0.5
            var pts = new[] { new Vector3(0f, 0f, 0f), new Vector3(1f, 0f, 0f), new Vector3(10f, 0f, 0f) };
            var startColor = new Color(0f, 0f, 0f, 1f);
            var endColor = new Color(1f, 1f, 1f, 1f);
            var widthCurve = AnimationCurve.Linear(0f, 1f, 1f, 3f);

            DynamicRibbonBatch.SubmitLinearPolyline(matA, 0, 10, 0, pts, 3, 1f, 3f, startColor, endColor);
            DynamicRibbonBatch.SubmitPolyline(matB, 0, 10, 0, pts, 3, 1f, widthCurve, null, startColor, endColor);
            DynamicRibbonBatch.FlushAll();

            var filters = DynamicRibbonBatch.DriverObject.GetComponentsInChildren<MeshFilter>(true);
            Assert.That(filters.Length, Is.EqualTo(2));
            Mesh linMesh = filters[0].GetComponent<MeshRenderer>().sharedMaterial == matA ? filters[0].sharedMesh : filters[1].sharedMesh;
            Mesh genMesh = filters[0].GetComponent<MeshRenderer>().sharedMaterial == matB ? filters[0].sharedMesh : filters[1].sharedMesh;

            // V=0 vertex on +X tangent must be +Y on BOTH interfaces
            Assert.That(linMesh.vertices[0].y, Is.GreaterThan(0f));
            Assert.That(genMesh.vertices[0].y, Is.GreaterThan(0f));
            Assert.That(linMesh.uv[0].y, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(genMesh.uv[0].y, Is.EqualTo(0f).Within(1e-4f));

            // Midpoint (vertex index 2/3) width & color must match arc-length u = 0.1 (width = 1.2 -> halfW = 0.6, color.r ~= 26)
            Assert.That(linMesh.vertices[2].y, Is.EqualTo(genMesh.vertices[2].y).Within(1e-3f));
            Assert.That(linMesh.vertices[2].y, Is.EqualTo(0.6f).Within(1e-3f));
            Assert.That(linMesh.colors32[2].r, Is.EqualTo(genMesh.colors32[2].r).Within(1));
            Assert.That(linMesh.colors32[2].r, Is.InRange((byte)24, (byte)27));
        }

        [Test]
        public void DynamicBatches_SupportOver65535VerticesWith32BitIndexFormat()
        {
            if (!SystemInfo.supports32bitsIndexBuffer)
                Assert.Ignore("Device does not support 32-bit index buffers.");

            // 32769 points -> 65538 vertices (> UInt16.MaxValue)
            var pts = new Vector3[32769];
            for (int i = 0; i < pts.Length; i++)
                pts[i] = new Vector3(i * 0.01f, 0f, 0f);

            Assert.That(DynamicRibbonBatch.SubmitLinearPolyline(matA, 0, 10, 0, pts, pts.Length, 0.2f, 0.2f, Color.white, Color.white), Is.True);
            DynamicRibbonBatch.FlushAll();

            var mesh = DynamicRibbonBatch.DriverObject.GetComponentInChildren<MeshFilter>(true).sharedMesh;
            Assert.That(mesh.indexFormat, Is.EqualTo(UnityEngine.Rendering.IndexFormat.UInt32));
            Assert.That(mesh.vertexCount, Is.EqualTo(65538));
        }

        [Test]
        public void DynamicRibbonBatch_ReusesEmptyBucketIn65001To65535VertexBoundary()
        {
            // 32501 points -> 65002 vertices (between 65000 cap and 65535 UInt16 max)
            var pts = new Vector3[32501];
            for (int i = 0; i < pts.Length; i++)
                pts[i] = new Vector3(i * 0.01f, 0f, 0f);

            for (int frame = 0; frame < 4; frame++)
            {
                Assert.That(DynamicRibbonBatch.SubmitLinearPolyline(matA, 0, 10, 0, pts, pts.Length, 0.2f, 0.2f, Color.white, Color.white), Is.True);
                DynamicRibbonBatch.FlushAll();
                Assert.That(DynamicRibbonBatch.ActiveBucketCount, Is.EqualTo(1));
            }
        }

        [Test]
        public void DynamicBatches_ReviveDriverAfterDisposeAllAndPruneIdleOrDestroyedBuckets()
        {
            var pts = new[] { Vector3.zero, Vector3.right };
            int invokeCount = 0;
            System.Action cb = () =>
            {
                invokeCount++;
                DynamicRibbonBatch.SubmitLinearPolyline(matA, 0, 10, 0, pts, 2, 0.2f, 0.2f, Color.white, Color.white);
            };

            try
            {
                DynamicRibbonBatch.RegisterSubmitter(cb);
                DynamicRibbonBatch.DisposeAll();
                Assert.That(DynamicRibbonBatch.DriverObject, Is.Null);

                // Re-registering the same callback after DisposeAll must recreate the driver.
                DynamicRibbonBatch.RegisterSubmitter(cb);
                Assert.That(DynamicRibbonBatch.DriverObject, Is.Not.Null);
                DynamicRibbonBatch.FlushAll();
                Assert.That(invokeCount, Is.EqualTo(1));
                Assert.That(DynamicRibbonBatch.ActiveBucketCount, Is.EqualTo(1));

                // Destroy the bucket renderer directly; FlushAll must recover cleanly without throwing.
                var mr = DynamicRibbonBatch.DriverObject.GetComponentInChildren<MeshRenderer>(true);
                Object.DestroyImmediate(mr);
                DynamicRibbonBatch.UnregisterSubmitter(cb);
                Assert.DoesNotThrow(() => DynamicRibbonBatch.FlushAll());
                Assert.That(DynamicRibbonBatch.ActiveBucketCount, Is.EqualTo(0));

                // Idle bucket pruning after empty frames.
                DynamicRibbonBatch.SubmitLinearPolyline(matA, 0, 10, 0, pts, 2, 0.2f, 0.2f, Color.white, Color.white);
                DynamicRibbonBatch.FlushAll();
                Assert.That(DynamicRibbonBatch.ActiveBucketCount, Is.EqualTo(1));
                DynamicRibbonBatch.FlushAll(); // empties & increments idle frames
                DynamicRibbonBatch.PruneIdleBuckets(1);
                Assert.That(DynamicRibbonBatch.ActiveBucketCount, Is.EqualTo(0));
            }
            finally
            {
                DynamicRibbonBatch.UnregisterSubmitter(cb);
            }
        }

        [Test]
        public void Mesh_MixedUvFormatsBackfillLateChannelsAndPreserveAlphaRounding()
        {
            var vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
            var uv = new[] { Vector2.one, Vector2.up, Vector2.right };
            var colors = new[] { new Color32(0, 0, 0, 1), default, default };
            var indices = new[] { 0, 1, 2 };
            Assert.IsTrue(DynamicMeshBatch.Submit(matA, 0, 0, 0, Matrix4x4.identity, vertices,
                new Vector4[3], null, null, colors, 3, indices, 3, .5f));
            Assert.IsTrue(DynamicMeshBatch.Submit(matA, 0, 0, 0, Matrix4x4.identity, vertices,
                uv, uv, vertices, colors, 3, indices, 3, .5f, -2f));
            DynamicMeshBatch.FlushAll();
            var mesh = DynamicMeshBatch.DriverObject.GetComponentInChildren<MeshFilter>(true).sharedMesh;
            Assert.AreEqual(Vector3.back, mesh.normals[0]);
            Assert.AreEqual(Vector3.right, mesh.normals[4]);
            Assert.AreEqual(Vector2.zero, mesh.uv2[0]);
            Assert.AreEqual(new Vector2(1f, -2f), mesh.uv2[3]);
            Assert.AreEqual(1, mesh.colors32[0].a);
            Assert.AreEqual(0, mesh.colors32[3].a);
        }

        [Test]
        public void Ribbon_LateUvChannelIsClearedAcrossFramesAndZeroLengthSegments()
        {
            var path = new[] { Vector3.zero, Vector3.right, Vector3.right, Vector3.right + Vector3.up };
            bool Submit(bool extra) => DynamicRibbonBatch.SubmitPolyline(matA, 0, 0, 0, path, 4, 1,
                Color.white, Color.white, Vector4.one, extra);
            Assert.IsTrue(Submit(true));
            DynamicRibbonBatch.FlushAll();
            Assert.IsTrue(Submit(false) && Submit(true) && Submit(false));
            DynamicRibbonBatch.FlushAll();
            var mesh = DynamicRibbonBatch.DriverObject.GetComponentInChildren<MeshFilter>(true).sharedMesh;
            Assert.AreEqual(Vector3.right + Vector3.up * .5f, mesh.vertices[2]);
            Assert.AreEqual(.5f, mesh.uv[4].x);
            var channel = new System.Collections.Generic.List<Vector4>();
            mesh.GetUVs(1, channel);
            for (int i = 0; i < 24; i++)
                Assert.AreEqual(i >= 8 && i < 16 ? Vector4.one : Vector4.zero, channel[i]);
        }

        [TestCase(65535)]
        [TestCase(65536)]
        public void Mesh_OverflowThenSmallSubmissionReusesFirstChunk(int count)
        {
            if (count > 65535 && !SystemInfo.supports32bitsIndexBuffer)
                Assert.Ignore("Device does not support 32-bit index buffers.");

            var positions = new Vector3[count];
            var uv = new Vector4[count];
            var colors = new Color32[count];
            var indices = new[] { 0, 1, 2 };
            bool Submit(int size) => DynamicMeshBatch.Submit(matA, 0, 10, 0, Matrix4x4.identity,
                positions, uv, null, null, colors, size, indices, 3, 1f);

            Assert.That(DynamicMeshBatch.CanSubmit(matA, 0, 10, 0, count), Is.True);
            Assert.That(Submit(count), Is.True);
            var first = DynamicMeshBatch.DriverObject.GetComponentInChildren<MeshFilter>(true);
            Assert.That(Submit(3), Is.True);
            DynamicMeshBatch.FlushAll();
            Assert.That(DynamicMeshBatch.ActiveBucketCount, Is.EqualTo(2));
            Assert.That(first.sharedMesh.indexFormat, Is.EqualTo(count > 65535
                ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16));

            Assert.That(Submit(3), Is.True);
            DynamicMeshBatch.FlushAll();
            Assert.That(first.sharedMesh.vertexCount, Is.EqualTo(3));
            DynamicMeshBatch.PruneIdleBuckets();
            Assert.That(DynamicMeshBatch.ActiveBucketCount, Is.EqualTo(1));
        }

        [Test]
        public void Ribbon_SameMaterialPreservesSortAndLayerAndReplacesDestroyedRenderer()
        {
            var points = new[] { Vector3.zero, Vector3.right };
            bool Submit(int order, int layer) => DynamicRibbonBatch.SubmitLinearPolyline(
                matA, 0, order, layer, points, 2, 0.2f, 0.2f, Color.white, Color.white);

            Assert.That(Submit(1, 0) && Submit(2, 0) && Submit(2, 1), Is.True);
            Assert.That(DynamicRibbonBatch.ActiveBucketCount, Is.EqualTo(3));
            var driver = DynamicRibbonBatch.DriverObject;
            var renderers = driver.GetComponentsInChildren<MeshRenderer>(true);
            var stale = System.Array.Find(renderers, x => x.sortingOrder == 2 && x.gameObject.layer == 1);
            Assert.That(stale, Is.Not.Null);
            Object.DestroyImmediate(stale);
            Assert.That(Submit(2, 1), Is.True);
            DynamicRibbonBatch.FlushAll();
            Assert.That(DynamicRibbonBatch.ActiveBucketCount, Is.EqualTo(3));
            Assert.That(driver.GetComponentsInChildren<MeshRenderer>(true).Length, Is.EqualTo(3));
        }
    }
}
