using System;
using System.IO;
using System.IO.Compression;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.World.WorldGraph;
using ZeroEngine.World.Presentation;

namespace ZeroEngine.World.Tests.Editor
{
    public sealed class RoadChunkDataTests
    {
        private static MemoryStream Write(int vertices = 3, bool extra = false, bool malformed = false, int parts = 1)
        {
            var output = new MemoryStream();
            using (var zip = new GZipStream(output, CompressionMode.Compress, true))
            using (var w = new BinaryWriter(zip))
            {
                w.Write(0x31434D5A);
                w.Write(14);
                w.Write(parts);
                for (int n = 0; n < parts; n++)
                {
                    w.Write((byte)4);
                    w.Write((byte)0);
                    w.Write(vertices);
                    foreach (float value in new[] { 0f, 0, 0, 1, 0, malformed ? -1 : 1 }) w.Write(value);
                    w.Write(new byte[] { 87, 111, 111, 100 });
                    foreach (Vector3 point in new[] { Vector3.zero, Vector3.forward, Vector3.right })
                    {
                        w.Write(point.x); w.Write(point.y); w.Write(point.z);
                        w.Write(0f); w.Write(1f); w.Write(0f); w.Write(uint.MaxValue);
                    }
                }
                if (extra) w.Write((byte)7);
            }
            output.Position = 0;
            return output;
        }

        [Test]
        public void DecodedPartUploadsWithoutHoldingCpuCopy()
        {
            using var stream = Write();
            var data = RoadChunkData.Read(stream, 14, CancellationToken.None);
            Assert.True(stream.CanRead);
            Assert.AreEqual(3, data.VertexCount);
            Assert.AreEqual("Wood", data.Parts[0].Surface);
            Assert.AreEqual(84, data.Parts[0].Data.Count);
            var mesh = RoadMeshUpload.Upload(data.Parts[0]);
            try
            {
                Assert.AreEqual(3, mesh.vertexCount);
                Assert.AreEqual(3u, mesh.GetIndexCount(0));
                Assert.That(mesh.bounds.Contains(Vector3.right));
                Assert.False(mesh.isReadable);
            }
            finally { UnityEngine.Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void BorrowedSlicesShareOneArrayAndUploadUsesTheRightByteRange()
        {
            var buffer = new RoadChunkData.Workspace(9);
            using var input = Write(parts: 2);
            var one = buffer.ReadBorrowed(input, 14, CancellationToken.None);
            Assert.AreEqual(252, buffer.CapacityBytes);
            Assert.AreSame(one.Parts[0].Data.Array, one.Parts[1].Data.Array);
            Assert.AreEqual(0, one.Parts[0].Data.Offset);
            Assert.AreEqual(84, one.Parts[1].Data.Offset);
            Assert.AreEqual(84, one.Parts[1].Data.Count);
            Assert.AreEqual(3, one.Parts[1].Vertices);
            var mesh = RoadMeshUpload.Upload(one.Parts[1]);
            try { Assert.AreEqual(3, mesh.vertexCount); }
            finally { UnityEngine.Object.DestroyImmediate(mesh); }

            input.Position = 0;
            var two = buffer.ReadBorrowed(input, 14, CancellationToken.None);
            Assert.AreSame(one.Parts[0].Data.Array, two.Parts[1].Data.Array);
        }

        [Test]
        public void WorkspaceRejectsOverflowAndCanRecoverAfterCancellation()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new RoadChunkData.Workspace(RoadChunkData.MaxVertices + 1));
            var buffer = new RoadChunkData.Workspace(3);
            using var pair = Write(parts: 2);
            Assert.Throws<InvalidDataException>(() => buffer.ReadBorrowed(pair, 14, CancellationToken.None));
            using var one = Write();
            Assert.Throws<OperationCanceledException>(() => buffer.ReadBorrowed(one, 14, new CancellationToken(true)));
            Assert.AreEqual(3, buffer.ReadBorrowed(one, 14, CancellationToken.None).VertexCount);
        }

        [TestCase(4, false, false)]
        [TestCase(52503, false, false)]
        [TestCase(3, true, false)]
        [TestCase(3, false, true)]
        public void RefuseOffSpecPayloads(int count, bool extra, bool malformed)
        {
            using var stream = Write(count, extra, malformed);
            Assert.Throws<InvalidDataException>(() => RoadChunkData.Read(stream, 14, CancellationToken.None));
        }

        [Test]
        public void ValidateIdentityAndCancellationBeforePublishing()
        {
            using var stream = Write();
            Assert.Throws<OperationCanceledException>(() => RoadChunkData.Read(stream, 14, new CancellationToken(true)));
            Assert.AreEqual(0, stream.Position);
            Assert.Throws<InvalidDataException>(() => RoadChunkData.Read(stream, 13, CancellationToken.None));
        }
    }
}
