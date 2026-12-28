using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;

namespace ZeroEngine.World.WorldGraph
{
    /// <summary>
    /// ZMC1 路段的只读解码器。小端三角形列表，每角为位置、法线和 RGBA8。
    /// 无场景、文件路径或图形设备依赖，可在后台线程调用。输入流始终由调用方持有。
    /// </summary>
    public sealed class RoadChunkData
    {
        public const int Stride = 28;
        public const int MaxPartVertices = 52500;
        public const int MaxVertices = 1048576;
        private const int MaxParts = 64;

        public sealed class Part
        {
            public readonly string Surface;
            public readonly bool Movable;
            public readonly float MinX, MinY, MinZ, MaxX, MaxY, MaxZ;
            public readonly ArraySegment<byte> Data;
            public int Vertices => Data.Count / Stride;

            internal Part(string surface, bool movable, float[] box, ArraySegment<byte> data)
            {
                Surface = surface;
                Movable = movable;
                MinX = box[0]; MinY = box[1]; MinZ = box[2];
                MaxX = box[3]; MaxY = box[4]; MaxZ = box[5];
                Data = data;
            }
        }

        public readonly int Id;
        public readonly int VertexCount;
        public readonly Part[] Parts;

        private RoadChunkData(int id, Part[] parts, int total)
        {
            Id = id;
            Parts = parts;
            VertexCount = total;
        }

        private static void Fill(BinaryReader reader, byte[] data, int start, int count, CancellationToken token)
        {
            int limit = start + count;
            for (int offset = start; offset < limit;)
            {
                token.ThrowIfCancellationRequested();
                int read = reader.Read(data, offset, Math.Min(32768, limit - offset));
                if (read == 0) throw new EndOfStreamException();
                offset += read;
            }
        }

        /// <summary>保留独立副本，适合离线验证或需要长期持有 CPU 数据的调用方。</summary>
        public static RoadChunkData Read(Stream input, int expectedId, CancellationToken token) =>
            Decode(input, expectedId, token, null);

        /// <summary>
        /// 容量有界的串行解码区。分片借用同一块内存，完成上一段上传后才能再次调用。
        /// 取消旧请求后，下一次后台解码也会等旧写入结束，不会在主线程等待。
        /// </summary>
        public sealed class Workspace
        {
            private readonly byte[] _storage;
            public int CapacityBytes => _storage.Length;

            public Workspace(int vertices)
            {
                if (vertices <= 0 || vertices > MaxVertices) throw new ArgumentOutOfRangeException(nameof(vertices));
                _storage = new byte[vertices * Stride];
            }

            public RoadChunkData ReadBorrowed(Stream input, int expectedId, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                lock (_storage) return Decode(input, expectedId, token, _storage);
            }
        }

        private static RoadChunkData Decode(Stream input, int expectedId, CancellationToken token, byte[] buffer)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            if (expectedId < 0) throw new ArgumentOutOfRangeException(nameof(expectedId));
            token.ThrowIfCancellationRequested();
            using var gzip = new GZipStream(input, CompressionMode.Decompress, true);
            using var reader = new BinaryReader(gzip, Encoding.ASCII, true);
            if (reader.ReadUInt32() != 0x31434D5A || reader.ReadInt32() != expectedId)
                throw new InvalidDataException("Invalid ZMC1 header or chunk id.");
            int count = reader.ReadInt32();
            if (count < 1 || count > MaxParts) throw new InvalidDataException("Invalid part count.");
            var parts = new Part[count];
            int total = 0;
            var name = new byte[63];
            for (int i = 0; i < count; i++)
            {
                int keyLength = reader.ReadByte();
                int slot = reader.ReadByte();
                int vertices = reader.ReadInt32();
                if (slot > 1 || keyLength < 1 || keyLength > 63 || vertices <= 0 || vertices > MaxPartVertices
                    || vertices % 3 != 0 || (total += vertices) > MaxVertices)
                    throw new InvalidDataException("Invalid triangle stream.");
                var box = new float[6];
                for (int k = 0; k < 6; k++)
                {
                    box[k] = reader.ReadSingle();
                    if (!float.IsFinite(box[k]) || (k >= 3 && box[k] < box[k - 3]))
                        throw new InvalidDataException("Invalid mesh bounds.");
                }
                Fill(reader, name, 0, keyLength, token);
                for (int k = 0; k < keyLength; k++)
                {
                    byte b = name[k];
                    if (!(b >= 'a' && b <= 'z' || b >= 'A' && b <= 'Z' || b >= '0' && b <= '9' || b == '_'))
                        throw new InvalidDataException("Invalid surface key.");
                }
                int length = vertices * Stride;
                int start = buffer == null ? 0 : (total - vertices) * Stride;
                var bytes = buffer ?? new byte[length];
                if (start + length > bytes.Length) throw new InvalidDataException("Chunk exceeds staging capacity.");
                Fill(reader, bytes, start, length, token);
                parts[i] = new Part(Encoding.ASCII.GetString(name, 0, keyLength), slot != 0, box,
                    new ArraySegment<byte>(bytes, start, length));
            }
            if (gzip.ReadByte() != -1) throw new InvalidDataException("Unexpected payload.");
            return new RoadChunkData(expectedId, parts, total);
        }
    }
}
