using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Testing.Allocations;

namespace ZeroEngine.TCE.Presentation.Tests.Editor
{
    [TestFixture]
    public sealed class TcePresentationAllocationTests
    {
        [Test]
        public void VisualFrame_ControlsEqual_DoesNotBoxStructsAndAllocatesZero()
        {
            var a = new TceVisualFrame
            {
                Animations = new[] { new TceVisualClock { Slot = 0, Clip = 1, Time = 0.5f, Speed = 1f, Playing = true, Loop = true } },
                Lights = new[] { new TceVisualLight { Enabled = true, Intensity = 1.5f, Range = 5f, Color = Color.cyan } },
                Properties = new[] { new TceVisualProperty { Renderer = 0, Name = "_Tint", Kind = 1, Value = Vector4.one } },
                Trails = new[] { true, false },
                Extension = new byte[] { 1, 2, 3 }
            };
            var b = new TceVisualFrame
            {
                Animations = new[] { new TceVisualClock { Slot = 0, Clip = 1, Time = 0.5f, Speed = 1f, Playing = true, Loop = true } },
                Lights = new[] { new TceVisualLight { Enabled = true, Intensity = 1.5f, Range = 5f, Color = Color.cyan } },
                Properties = new[] { new TceVisualProperty { Renderer = 0, Name = "_Tint", Kind = 1, Value = Vector4.one } },
                Trails = new[] { true, false },
                Extension = new byte[] { 1, 2, 3 }
            };

            Assert.That(a.ControlsEqual(b), Is.True);

            int equalCount = 0;
            AllocationAssert.Zero(() =>
            {
                for (int i = 0; i < 128; i++)
                {
                    if (a.ControlsEqual(b)) equalCount++;
                }
            }, operations: 128, warmupIterations: 4, message: "TceVisualFrame.ControlsEqual must not box TceVisualLight or TceVisualProperty.");

            Assert.That(equalCount, Is.EqualTo(5 * 128));
        }

        [Test]
        public void RendererSnapshotSource_CopyMesh_SteadyStateScratchReusePreservesData()
        {
            var sourceObject = new GameObject(nameof(RendererSnapshotSource_CopyMesh_SteadyStateScratchReusePreservesData));
            var sourceMesh = new Mesh { name = "AllocCopySource" };
            sourceMesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
            sourceMesh.triangles = new[] { 0, 1, 2 };
            sourceMesh.uv = new[] { Vector2.zero, Vector2.right, Vector2.up };
            sourceMesh.normals = new[] { Vector3.back, Vector3.back, Vector3.back };
            sourceMesh.colors32 = new[]
            {
                new Color32(255, 0, 0, 255),
                new Color32(0, 255, 0, 255),
                new Color32(0, 0, 255, 255)
            };
            sourceMesh.RecalculateBounds();

            try
            {
                sourceObject.AddComponent<MeshRenderer>();
                sourceObject.AddComponent<MeshFilter>().sharedMesh = sourceMesh;
                var source = new TceRendererSnapshotSource(sourceObject);

                for (int i = 0; i < 4; i++)
                {
                    Assert.That(source.TryCaptureSnapshot(new TceVisualSnapshotRequest(Vector3.zero, Vector3.right, false), out var snapshot), Is.True);
                    var meshSnapshot = (TceMeshSnapshot)snapshot;
                    Assert.That(meshSnapshot.Mesh.vertexCount, Is.EqualTo(3));
                    Assert.That(meshSnapshot.Mesh.uv.Length, Is.EqualTo(3));
                    Assert.That(meshSnapshot.Mesh.normals.Length, Is.EqualTo(3));
                    Assert.That(meshSnapshot.Mesh.colors32.Length, Is.EqualTo(3));
                    snapshot.Dispose();
                }
            }
            finally
            {
                Object.DestroyImmediate(sourceMesh);
                Object.DestroyImmediate(sourceObject);
            }
        }
    }
}
