using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;

namespace ZeroEngine.Persistence.Core.Tests
{
    public sealed class BinarySlotCodecTests
    {
        private string _tempDir;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "ze-bin-codec-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }

        private sealed class FakeCustomDto { public string Label; public int Score; }
        private sealed class OtherCustomDto { public string Label; public int Score; }

        private sealed class FakeCustomSerializer : ISlotValueSerializer
        {
            public bool CanHandle(Type type) => type == typeof(FakeCustomDto) || type == typeof(OtherCustomDto);

            public byte[] Serialize(object value, Type declaredType)
            {
                if (value is FakeCustomDto a) return Encoding.UTF8.GetBytes($"{a.Label}|{a.Score}");
                var b = (OtherCustomDto)value;
                return Encoding.UTF8.GetBytes($"{b.Label}|{b.Score}");
            }

            public object Deserialize(Type targetType, ReadOnlySpan<byte> payload)
            {
                string[] parts = Encoding.UTF8.GetString(payload).Split('|');
                if (targetType == typeof(FakeCustomDto))
                    return new FakeCustomDto { Label = parts[0], Score = int.Parse(parts[1]) };
                return new OtherCustomDto { Label = parts[0], Score = int.Parse(parts[1]) };
            }
        }

        private enum SampleEnum { Alpha = 1, Beta = 2 }

        [Test]
        public void BinaryCodec_RoundTripsBuiltInTypesCollectionsEnumsAndCustomDtos()
        {
            var codec = new BinarySlotCodec(maxSupportedSchemaVersion: 2, customSerializer: new FakeCustomSerializer());
            var now = new DateTime(2026, 12, 19, 12, 34, 56, DateTimeKind.Utc);
            var id = Guid.NewGuid();
            var builder = new SlotChangeSetBuilder()
                .WithSchemaVersion(2)
                .WithTransactionMetadata(new SlotTransactionMetadata
                {
                    SlotId = "slot-1",
                    LegacySlotIndex = 1,
                    TransactionId = "tx-001",
                    SlotTransactionSequence = 7,
                    BaseLiveSha256 = "<missing>",
                    SaveSchemaVersion = 2,
                    MetadataTag = "run-a"
                })
                .Set("flag", true).Set("byteVal", (byte)200).Set("intVal", -42).Set("longVal", 9876543210123L)
                .Set("floatVal", 3.5f).Set("doubleVal", 123.456789).Set("decVal", 99.95m).Set("text", "你好世界")
                .Set("raw", new byte[] { 1, 2, 3, 255 }).Set("time", now).Set("guid", id)
                .Set("ints", new[] { 10, 20, 30 }).Set("longs", new[] { 1L, 2L }).Set("floats", new[] { 1.25f, -2.5f })
                .Set("strings", new[] { "a", null, "c" })
                .Set("strMap", new Dictionary<string, string> { ["k1"] = "v1", ["k2"] = "v2" })
                .Set("intMap", new Dictionary<string, int> { ["hp"] = 100 })
                .Set("longMap", new Dictionary<string, long> { ["xp"] = 5000L })
                .Set("enumVal", SampleEnum.Beta).Set<string>("nullStr", null)
                .Set("custom", new FakeCustomDto { Label = "hero", Score = 777 });

            byte[] bytes = EncodeToBytes(codec, null, builder.Freeze());
            SlotImage img = SlotImage.FromBytes(bytes);

            Assert.That(codec.CanDecode(img.Span), Is.True);
            SlotValidationResult val = codec.Validate(img);
            Assert.That(val.IsValid, Is.True);
            Assert.That(val.SchemaVersion, Is.EqualTo(2));

            SlotProbeResult probe = codec.Probe(img);
            Assert.That(probe.IsReadable, Is.True);
            Assert.That(probe.SchemaVersion, Is.EqualTo(2));
            Assert.That(probe.HasTransactionMetadata, Is.True);
            Assert.That(probe.TransactionMetadata.TransactionId, Is.EqualTo("tx-001"));
            Assert.That(probe.TransactionMetadata.SlotTransactionSequence, Is.EqualTo(7));

            Assert.That(codec.Read<bool>(img, "flag").Value, Is.True);
            Assert.That(codec.Read<byte>(img, "byteVal").Value, Is.EqualTo((byte)200));
            Assert.That(codec.Read<int>(img, "intVal").Value, Is.EqualTo(-42));
            Assert.That(codec.Read<long>(img, "longVal").Value, Is.EqualTo(9876543210123L));
            Assert.That(codec.Read<float>(img, "floatVal").Value, Is.EqualTo(3.5f));
            Assert.That(codec.Read<double>(img, "doubleVal").Value, Is.EqualTo(123.456789));
            Assert.That(codec.Read<decimal>(img, "decVal").Value, Is.EqualTo(99.95m));
            Assert.That(codec.Read<string>(img, "text").Value, Is.EqualTo("你好世界"));
            CollectionAssert.AreEqual(new byte[] { 1, 2, 3, 255 }, codec.Read<byte[]>(img, "raw").Value);
            Assert.That(codec.Read<DateTime>(img, "time").Value, Is.EqualTo(now));
            Assert.That(codec.Read<Guid>(img, "guid").Value, Is.EqualTo(id));
            CollectionAssert.AreEqual(new[] { 10, 20, 30 }, codec.Read<int[]>(img, "ints").Value);
            CollectionAssert.AreEqual(new[] { 1L, 2L }, codec.Read<long[]>(img, "longs").Value);
            CollectionAssert.AreEqual(new[] { 1.25f, -2.5f }, codec.Read<float[]>(img, "floats").Value);
            CollectionAssert.AreEqual(new[] { "a", null, "c" }, codec.Read<string[]>(img, "strings").Value);
            Assert.That(codec.Read<Dictionary<string, string>>(img, "strMap").Value["k2"], Is.EqualTo("v2"));
            Assert.That(codec.Read<Dictionary<string, int>>(img, "intMap").Value["hp"], Is.EqualTo(100));
            Assert.That(codec.Read<Dictionary<string, long>>(img, "longMap").Value["xp"], Is.EqualTo(5000L));
            Assert.That(codec.Read<SampleEnum>(img, "enumVal").Value, Is.EqualTo(SampleEnum.Beta));
            Assert.That(codec.Read<string>(img, "nullStr").IsFound, Is.True);
            Assert.That(codec.Read<string>(img, "nullStr").Value, Is.Null);
            Assert.That(codec.Read<int>(img, "nullStr").Status, Is.EqualTo(SlotReadStatus.TypeMismatch));
            Assert.That(codec.Read<int?>(img, "nullStr").IsFound, Is.True);
            Assert.That(codec.Read<int?>(img, "nullStr").Value, Is.Null);

            FakeCustomDto dto = codec.Read<FakeCustomDto>(img, "custom").Value;
            Assert.That(dto.Label, Is.EqualTo("hero"));
            Assert.That(dto.Score, Is.EqualTo(777));
            // I9: reading DTO A as DTO B must return TypeMismatch instead of Found!
            Assert.That(codec.Read<OtherCustomDto>(img, "custom").Status, Is.EqualTo(SlotReadStatus.TypeMismatch));

            Assert.That(codec.KeyExists(img, BinarySlotCodec.ReservedTransactionKey).Value, Is.False);
            Assert.That(codec.GetKeys(img).Value, Does.Not.Contain(BinarySlotCodec.ReservedTransactionKey));
            Assert.That(codec.Read<int>(img, "nonexistent").IsMissing, Is.True);
        }

        [Test]
        public void BinaryCodec_PartialUpdatePreservesUntouchedEntriesIncludingUnknownCustomPayloads()
        {
            var writerWithCustom = new BinarySlotCodec(1, new FakeCustomSerializer());
            var baseChanges = new SlotChangeSetBuilder()
                .Set("gold", 100).Set("legacy", "keep-me").Set("dropMe", 1)
                .Set("opaqueCustom", new FakeCustomDto { Label = "preserved", Score = 99 }).Freeze();
            SlotImage baseImg = SlotImage.FromBytes(EncodeToBytes(writerWithCustom, null, baseChanges));

            var plainCodec = new BinarySlotCodec(1);
            SlotImage updatedImg = SlotImage.FromBytes(EncodeToBytes(plainCodec, baseImg,
                new SlotChangeSetBuilder().Set("gold", 250).Remove("dropMe").Freeze()));

            Assert.That(plainCodec.Read<int>(updatedImg, "gold").Value, Is.EqualTo(250));
            Assert.That(plainCodec.Read<string>(updatedImg, "legacy").Value, Is.EqualTo("keep-me"));
            Assert.That(plainCodec.KeyExists(updatedImg, "dropMe").Value, Is.False);
            Assert.That(writerWithCustom.Read<FakeCustomDto>(updatedImg, "opaqueCustom").Value.Label, Is.EqualTo("preserved"));
            Assert.That(writerWithCustom.Read<FakeCustomDto>(updatedImg, "opaqueCustom").Value.Score, Is.EqualTo(99));
        }

        [Test]
        public void BinaryCodec_TruncatedFutureSchemaAndFormatVersion_ReturnUnsupportedFutureSchema()
        {
            var futureCodec = new BinarySlotCodec(maxSupportedSchemaVersion: 5);
            byte[] fullFuture = EncodeToBytes(futureCodec, null, new SlotChangeSetBuilder().WithSchemaVersion(5).Set("k", "v").Freeze());
            var currentCodec = new BinarySlotCodec(maxSupportedSchemaVersion: 1);

            Assert.That(currentCodec.Probe(SlotImage.FromBytes(fullFuture)).IsFutureSchema, Is.True);
            Assert.That(currentCodec.Validate(SlotImage.FromBytes(fullFuture)).IsFutureSchema, Is.True);

            var truncated12 = new byte[12];
            Buffer.BlockCopy(fullFuture, 0, truncated12, 0, 12);
            Assert.That(currentCodec.Probe(SlotImage.FromBytes(truncated12)).IsFutureSchema, Is.True);

            var nulPadded = new byte[4096];
            Buffer.BlockCopy(fullFuture, 0, nulPadded, 0, 16);
            Assert.That(currentCodec.Probe(SlotImage.FromBytes(nulPadded)).IsFutureSchema, Is.True);

            var futureFmt = new byte[] { (byte)'Z', (byte)'E', (byte)'S', (byte)'1', 2, 0 };
            Assert.That(currentCodec.Probe(SlotImage.FromBytes(futureFmt)).IsFutureSchema, Is.True);
        }

        [Test]
        public void BinaryCodec_BitFlipTruncationZeroByteAndOversizedCollection_AreRejected()
        {
            var codec = new BinarySlotCodec(1);
            var registry = new SlotCodecRegistry(codec);
            byte[] valid = EncodeToBytes(codec, null, new SlotChangeSetBuilder().Set("hp", 50).Freeze());

            // C1: 0-byte existing file is Corrupt, never Missing; partial encode throws!
            SlotImage zeroByte = SlotImage.FromBytes(Array.Empty<byte>(), "zero.zebin");
            Assert.That(codec.Probe(zeroByte).IsCorrupt, Is.True);
            Assert.That(registry.Probe(zeroByte).IsCorrupt, Is.True);
            Assert.That(registry.Read<int>(zeroByte, "hp").IsCorrupt, Is.True);
            Assert.Throws<InvalidDataException>(() => EncodeToBytes(codec, zeroByte, new SlotChangeSetBuilder().Set("hp", 1).Freeze()));
            Assert.Throws<InvalidDataException>(() => EncodeToBytes(registry, zeroByte, new SlotChangeSetBuilder().Set("hp", 1).Freeze()));

            // M2: default-constructed results must not report Found/Loaded.
            Assert.That(default(SlotReadResult<int>).Status, Is.EqualTo(SlotReadStatus.Unspecified));
            Assert.That(default(SlotReadResult<int>).IsFound, Is.False);
            Assert.That(default(SlotImageLoadResult).Status, Is.EqualTo(SlotImageLoadStatus.Unspecified));
            Assert.That(default(SlotImageLoadResult).IsLoaded, Is.False);

            // Bit flip, trailing junk, truncation, zero-fill
            byte[] flipped = (byte[])valid.Clone();
            flipped[flipped.Length - 1] ^= 0x01;
            Assert.That(codec.Validate(SlotImage.FromBytes(flipped)).IsValid, Is.False);
            Assert.That(codec.Read<int>(SlotImage.FromBytes(flipped), "hp").IsCorrupt, Is.True);

            var withTrailing = new byte[valid.Length + 1];
            Buffer.BlockCopy(valid, 0, withTrailing, 0, valid.Length);
            Assert.That(codec.Validate(SlotImage.FromBytes(withTrailing)).IsValid, Is.False);

            var truncated = new byte[valid.Length - 2];
            Buffer.BlockCopy(valid, 0, truncated, 0, truncated.Length);
            Assert.That(codec.Probe(SlotImage.FromBytes(truncated)).IsCorrupt, Is.True);
            Assert.That(codec.Probe(SlotImage.FromBytes(new byte[4096])).IsCorrupt, Is.True);
            Assert.Throws<InvalidDataException>(() => EncodeToBytes(codec, SlotImage.FromBytes(flipped), new SlotChangeSetBuilder().Set("hp", 60).Freeze()));

            // I10: Encode rejects collections exceeding MaxEntryCount
            var oversized = new int[BinarySlotCodec.MaxEntryCount + 1];
            Assert.Throws<InvalidDataException>(() => EncodeToBytes(codec, null, new SlotChangeSetBuilder().Set("big", oversized).Freeze()));
        }

        [Test]
        public void FrozenSlotChangeSet_DeepCopiesBuiltInMutableCollections()
        {
            var ints = new[] { 1, 2, 3 };
            var map = new Dictionary<string, int> { ["hp"] = 100 };
            FrozenSlotChangeSet frozen = new SlotChangeSetBuilder().Set("ints", ints).Set("map", map).Freeze();

            // I5 + I15: mutating source OR mutating values read back from frozen.Upserts / TransactionMetadata must not affect snapshot!
            ints[0] = 999;
            map["hp"] = 0;
            map["extra"] = 1;
            Assert.That(frozen.Upserts is Dictionary<string, object>, Is.False, "Upserts must not expose mutable Dictionary.");
            ((int[])frozen.Upserts["ints"])[1] = 888;
            ((Dictionary<string, int>)frozen.Upserts["map"])["hp"] = 777;
            var frozenWithMeta = frozen.WithTransactionMetadata(new SlotTransactionMetadata { SlotTransactionSequence = 5, SaveSchemaVersion = 1 });
            frozenWithMeta.TransactionMetadata.SlotTransactionSequence = 999;
            Assert.That(frozenWithMeta.TransactionMetadata.SlotTransactionSequence, Is.EqualTo(5L));

            var codec = new BinarySlotCodec(1);
            SlotImage img = SlotImage.FromBytes(EncodeToBytes(codec, null, frozenWithMeta));
            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, codec.Read<int[]>(img, "ints").Value);
            var readMap = codec.Read<Dictionary<string, int>>(img, "map").Value;
            Assert.That(readMap.Count, Is.EqualTo(1));
            Assert.That(readMap["hp"], Is.EqualTo(100));
            Assert.That(codec.Probe(img).TransactionMetadata.SlotTransactionSequence, Is.EqualTo(5L));
        }

        [Test]
        public void BinaryCodec_I16AndOverflow_RejectsContradictoryHeaderSchemaFlagOrIntOverflowLengths()
        {
            var codec = new BinarySlotCodec(3);
            byte[] v3 = EncodeToBytes(codec, null, new SlotChangeSetBuilder()
                .WithSchemaVersion(3)
                .WithTransactionMetadata(new SlotTransactionMetadata { SlotId = "slot-1", TransactionId = "tx-1", SlotTransactionSequence = 1, SaveSchemaVersion = 3 })
                .Set("k", "v").Freeze());

            // I16: Tamper header schema from 3 down to 1 (CRC only covers payload) -> must be rejected as Corrupt!
            byte[] tamperedSchema = (byte[])v3.Clone();
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(tamperedSchema.AsSpan(8, 4), 1);
            Assert.That(codec.Probe(SlotImage.FromBytes(tamperedSchema)).IsCorrupt, Is.True);
            Assert.That(codec.Validate(SlotImage.FromBytes(tamperedSchema)).IsValid, Is.False);

            // I16: Tamper header flags to clear FlagHasTransactionMetadata while __ze_txn__ exists -> Corrupt!
            byte[] tamperedFlags = (byte[])v3.Clone();
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(tamperedFlags.AsSpan(6, 2), 0);
            Assert.That(codec.Probe(SlotImage.FromBytes(tamperedFlags)).IsCorrupt, Is.True);

            // Minor 1: Real CRC-valid ZES1 payload with valLen = int.MaxValue must pass CRC and hit length guard cleanly -> Corrupt without throwing!
            byte[] payload = new byte[10];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(0, 4), 1); // keyLen = 1
            payload[4] = (byte)'x';                                                               // key = "x"
            payload[5] = 14;                                                                      // BinaryValueTag.Bytes (14)
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(6, 4), int.MaxValue); // overflow valLen
            uint validCrc = ComputeIeeeCrc32(payload);
            byte[] frame = new byte[32 + payload.Length];
            frame[0] = (byte)'Z'; frame[1] = (byte)'E'; frame[2] = (byte)'S'; frame[3] = (byte)'1';
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(4, 2), 1); // formatVersion = 1
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(6, 2), 0); // flags = 0
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(8, 4), 1);  // schemaVersion = 1
            System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(frame.AsSpan(12, 8), 0); // txSeq = 0
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(20, 4), 1); // entryCount = 1
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(24, 4), payload.Length);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(28, 4), validCrc);
            Buffer.BlockCopy(payload, 0, frame, 32, payload.Length);

            SlotProbeResult overflowProbe = codec.Probe(SlotImage.FromBytes(frame));
            Assert.That(overflowProbe.IsCorrupt, Is.True);
            Assert.That(overflowProbe.Error, Does.Contain("Invalid value length"), "CRC must pass so length overflow guard is genuinely exercised.");
            Assert.That(codec.Validate(SlotImage.FromBytes(frame)).IsValid, Is.False);
        }

        private static uint ComputeIeeeCrc32(byte[] data)
        {
            uint crc = 0xFFFFFFFFu;
            for (int i = 0; i < data.Length; i++)
            {
                crc ^= data[i];
                for (int b = 0; b < 8; b++)
                    crc = (crc & 1u) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
            return ~crc;
        }

        [Test]
        public void SlotImage_LoadFromFile_DistinguishesMissingLoadedZeroByteAndTransientLock()
        {
            string missingPath = Path.Combine(_tempDir, "missing.zebin");
            Assert.That(SlotImage.LoadFromFile(missingPath).IsMissing, Is.True);

            string zeroPath = Path.Combine(_tempDir, "zero.zebin");
            File.WriteAllBytes(zeroPath, Array.Empty<byte>());
            SlotImageLoadResult zeroRes = SlotImage.LoadFromFile(zeroPath);
            Assert.That(zeroRes.IsLoaded, Is.True);
            Assert.That(zeroRes.Image.Length, Is.EqualTo(0));

            string existingPath = Path.Combine(_tempDir, "slot.zebin");
            File.WriteAllBytes(existingPath, new byte[] { 1, 2, 3, 4 });
            SlotImageLoadResult ok = SlotImage.LoadFromFile(existingPath);
            Assert.That(ok.IsLoaded, Is.True);
            Assert.That(ok.Image.Length, Is.EqualTo(4));
            Assert.That(VerifiedFileIO.IsSha256Hex(ok.Image.Sha256), Is.True);

            using (var lockStream = new FileStream(existingPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                SlotImageLoadResult locked = SlotImage.LoadFromFile(existingPath);
                if (HandleBoundFileOps.IsWindowsPlatform)
                {
                    Assert.That(locked.IsTransient, Is.True);
                    Assert.That(locked.IsMissing, Is.False);
                }
            }
        }

        [Test]
        public void CodecRegistry_AutoDispatchesByHeaderAndWritesWithPrimaryCodec()
        {
            var primary = new BinarySlotCodec(1);
            var registry = new SlotCodecRegistry(primary);
            byte[] encoded = EncodeToBytes(registry, null, new SlotChangeSetBuilder().Set("level", 9).Freeze());
            SlotImage img = SlotImage.FromBytes(encoded);

            Assert.That(registry.TryResolveCodec(img, out ISlotCodec resolved), Is.True);
            Assert.That(resolved.FormatId, Is.EqualTo(BinarySlotCodec.FormatIdentifier));
            Assert.That(registry.Read<int>(img, "level").Value, Is.EqualTo(9));
            Assert.That(registry.Validate(img).IsValid, Is.True);
        }

        private static byte[] EncodeToBytes(ISlotCodec codec, SlotImage baseImage, FrozenSlotChangeSet changes)
        {
            using var ms = new MemoryStream();
            codec.Encode(baseImage, changes, ms);
            return ms.ToArray();
        }

        private static byte[] EncodeToBytes(SlotCodecRegistry registry, SlotImage baseImage, FrozenSlotChangeSet changes)
        {
            using var ms = new MemoryStream();
            registry.Encode(baseImage, changes, ms);
            return ms.ToArray();
        }
    }
}
