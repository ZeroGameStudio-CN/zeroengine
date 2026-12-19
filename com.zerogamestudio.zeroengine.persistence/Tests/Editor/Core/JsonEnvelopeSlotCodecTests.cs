using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using NUnit.Framework;

namespace ZeroEngine.Persistence.Core.Tests
{
    public sealed class JsonEnvelopeSlotCodecTests
    {
        private static JsonEnvelopeSlotCodec CreateSimpleCodec(
            int maxSupportedSchema = 1,
            JsonEnvelopeDeltaEncoder deltaEncoderOverride = null,
            JsonEnvelopeMarkerDecoder markerDecoderOverride = null) =>
            new JsonEnvelopeSlotCodec(
                keyDecoder: DecodeSimpleEntry,
                deltaEncoder: deltaEncoderOverride ?? EncodeSimpleDelta,
                markerDecoder: markerDecoderOverride ?? DecodeSimpleMarker,
                formatId: "test-json-v1",
                maxSupportedSchemaVersion: maxSupportedSchema);

        private static object DecodeSimpleEntry(byte[] singleKeyEnvelope, string key, Type targetType)
        {
            string s = Encoding.UTF8.GetString(singleKeyEnvelope);
            int valIdx = s.IndexOf("\"value\":", StringComparison.Ordinal);
            Assert.That(valIdx, Is.GreaterThan(0));
            string rest = s.Substring(valIdx + 8).Trim();
            if (rest.EndsWith("}}")) rest = rest.Substring(0, rest.Length - 2).Trim();
            if (targetType == typeof(int)) return int.Parse(rest, CultureInfo.InvariantCulture);
            if (targetType == typeof(string)) return rest.Trim('"');
            throw new InvalidCastException($"Unsupported test type {targetType.Name}");
        }

        private static SlotTransactionMetadata DecodeSimpleMarker(byte[] singleKeyEnvelope, string key)
        {
            string s = Encoding.UTF8.GetString(singleKeyEnvelope);
            int seqIdx = s.IndexOf("\"SlotTransactionSequence\":", StringComparison.Ordinal);
            if (seqIdx < 0) return null;
            string tail = s.Substring(seqIdx + 26).Trim();
            int end = tail.IndexOfAny(new[] { ',', '}' });
            long seq = long.Parse(end >= 0 ? tail.Substring(0, end) : tail, CultureInfo.InvariantCulture);
            return new SlotTransactionMetadata { SlotTransactionSequence = seq, SaveSchemaVersion = 1 };
        }

        private static byte[] EncodeSimpleDelta(
            IReadOnlyDictionary<string, object> upserts,
            int schemaVersion,
            SlotTransactionMetadata txMeta)
        {
            var parts = new List<string>();
            foreach (var kv in upserts)
            {
                string valJson = kv.Value is string str ? $"\"{str}\"" : Convert.ToString(kv.Value, CultureInfo.InvariantCulture);
                parts.Add($"\"{kv.Key}\":{{\"__type\":\"t\",\"value\":{valJson}}}");
            }
            parts.Add($"\"{JsonEnvelopeSlotCodec.DefaultSchemaVersionKey}\":{{\"__type\":\"int\",\"value\":{schemaVersion}}}");
            if (txMeta != null)
            {
                parts.Add(
                    $"\"{JsonEnvelopeSlotCodec.DefaultTransactionMarkerKey}\":{{\"__type\":\"m\",\"value\":{{\"SlotTransactionSequence\":{txMeta.SlotTransactionSequence},\"SaveSchemaVersion\":{txMeta.SaveSchemaVersion}}}}}");
            }
            return Encoding.UTF8.GetBytes("{" + string.Join(",", parts) + "}");
        }

        [Test]
        public void JsonEnvelopeCodec_PartialUpdatePreservesUnknownEntriesAndComplexPayloadsVerbatim()
        {
            var codec = CreateSimpleCodec(1);
            string legacyJson =
                "{\"unknownComplex\":{\"__type\":\"Custom.Dict\",\"value\":{1:\"one\",2:\"two\"}}," +
                "\"gold\":{\"__type\":\"int\",\"value\":100}," +
                "\"__SLOT_SCHEMA_VERSION__\":{\"__type\":\"int\",\"value\":1}}";
            SlotImage baseImg = SlotImage.FromBytes(Encoding.UTF8.GetBytes(legacyJson));

            Assert.That(codec.Validate(baseImg).IsValid, Is.True);
            Assert.That(codec.Read<int>(baseImg, "gold").Value, Is.EqualTo(100));

            using var ms = new MemoryStream();
            codec.Encode(baseImg, new SlotChangeSetBuilder().Set("gold", 250).Set("hero", "Yue").Freeze(), ms);
            string updatedJson = Encoding.UTF8.GetString(ms.ToArray());

            Assert.That(updatedJson, Does.Contain("\"unknownComplex\":{\"__type\":\"Custom.Dict\",\"value\":{1:\"one\",2:\"two\"}}"));
            SlotImage updatedImg = SlotImage.FromBytes(ms.ToArray());
            Assert.That(codec.Read<int>(updatedImg, "gold").Value, Is.EqualTo(250));
            Assert.That(codec.Read<string>(updatedImg, "hero").Value, Is.EqualTo("Yue"));
        }

        [Test]
        public void JsonEnvelopeCodec_TruncatedEscapedAndNulPaddedFutureSchema_DetectedCleanly()
        {
            var codec = CreateSimpleCodec(maxSupportedSchema: 1);

            string escapedTruncated = "{\"\\u005F_SLOT_SCHEMA_VERSION__\":{\"__type\":\"int\",\"value\":99";
            var nulPadded = new byte[512];
            byte[] raw = Encoding.UTF8.GetBytes(escapedTruncated);
            Buffer.BlockCopy(raw, 0, nulPadded, 0, raw.Length);
            Assert.That(codec.Probe(SlotImage.FromBytes(nulPadded)).IsFutureSchema, Is.True);
            Assert.That(codec.Validate(SlotImage.FromBytes(nulPadded)).IsFutureSchema, Is.True);

            string overflowTruncated = "{\"__SLOT_SCHEMA_VERSION__\":{\"value\":999999999999";
            var overflowPadded = new byte[256];
            byte[] rawOverflow = Encoding.UTF8.GetBytes(overflowTruncated);
            Buffer.BlockCopy(rawOverflow, 0, overflowPadded, 0, rawOverflow.Length);
            Assert.That(codec.Probe(SlotImage.FromBytes(overflowPadded)).IsFutureSchema, Is.True);

            string v1Truncated = "{\"__SLOT_SCHEMA_VERSION__\":{\"value\":1},\"gold\":{\"value\":5";
            var v1Padded = new byte[256];
            byte[] rawV1 = Encoding.UTF8.GetBytes(v1Truncated);
            Buffer.BlockCopy(rawV1, 0, v1Padded, 0, rawV1.Length);
            SlotProbeResult v1Probe = codec.Probe(SlotImage.FromBytes(v1Padded));
            Assert.That(v1Probe.IsCorrupt, Is.True);
            Assert.That(v1Probe.IsFutureSchema, Is.False);

            string futureTxn = "{\"__SLOT_TXN__\":{\"value\":{\"SaveSchemaVersion\":5";
            Assert.That(codec.Probe(SlotImage.FromBytes(Encoding.UTF8.GetBytes(futureTxn))).IsFutureSchema, Is.True);
        }

        [Test]
        public void JsonEnvelopeCodec_I6AndM3_StrictScalarsMetadataDeltaCompletenessAndReservedKeys()
        {
            var codec = CreateSimpleCodec(1);

            // C1: 0-byte JSON image is Corrupt, never Missing.
            SlotImage zero = SlotImage.FromBytes(Array.Empty<byte>());
            Assert.That(codec.Probe(zero).IsCorrupt, Is.True);
            Assert.Throws<InvalidDataException>(() => codec.Encode(zero, new SlotChangeSetBuilder().Set("a", 1).Freeze(), new MemoryStream()));

            // I6: invalid top-level primitive scalar must be rejected; valid JSON primitives accepted.
            Assert.That(codec.Validate(SlotImage.FromBytes(Encoding.UTF8.GetBytes("{\"gold\":garbage}"))).IsValid, Is.False);
            Assert.That(codec.Validate(SlotImage.FromBytes(Encoding.UTF8.GetBytes("{\"gold\":01}"))).IsValid, Is.False);
            Assert.That(codec.Validate(SlotImage.FromBytes(Encoding.UTF8.GetBytes("{\"gold\":1.5e+2,\"ok\":true,\"no\":false,\"nil\":null}"))).IsValid, Is.True);

            // I6: present but corrupt schema version or corrupt marker must fail as Corrupt (never fall back to v1 / null).
            Assert.That(codec.Probe(SlotImage.FromBytes(Encoding.UTF8.GetBytes("{\"__SLOT_SCHEMA_VERSION__\":{\"value\":\"broken\"},\"gold\":1}"))).IsCorrupt, Is.True);
            Assert.That(codec.Probe(SlotImage.FromBytes(Encoding.UTF8.GetBytes("{\"__SLOT_SCHEMA_VERSION__\":{\"value\":0},\"gold\":1}"))).IsCorrupt, Is.True);
            Assert.That(codec.Probe(SlotImage.FromBytes(Encoding.UTF8.GetBytes("{\"__SLOT_TXN__\":{\"value\":\"broken\"},\"gold\":1}"))).IsCorrupt, Is.True);

            // I6 + I13: buggy delta encoder returning {}, omitting keys, emitting undeclared keys, or wrong txn marker identity must throw!
            var emptyDeltaCodec = CreateSimpleCodec(1, deltaEncoderOverride: (_, _, _) => Encoding.UTF8.GetBytes("{}"));
            Assert.Throws<InvalidDataException>(() => emptyDeltaCodec.Encode(null, new SlotChangeSetBuilder().Set("gold", 1).Freeze(), new MemoryStream()));

            var dropKeyCodec = CreateSimpleCodec(1, deltaEncoderOverride: (_, ver, _) =>
                Encoding.UTF8.GetBytes($"{{\"{JsonEnvelopeSlotCodec.DefaultSchemaVersionKey}\":{{\"value\":{ver}}}}}"));
            Assert.Throws<InvalidDataException>(() => dropKeyCodec.Encode(null, new SlotChangeSetBuilder().Set("gold", 1).Freeze(), new MemoryStream()));

            var extraKeyCodec = CreateSimpleCodec(1, deltaEncoderOverride: (_, ver, _) =>
                Encoding.UTF8.GetBytes($"{{\"gold\":{{\"value\":1}},\"sneaky\":{{\"value\":9}},\"{JsonEnvelopeSlotCodec.DefaultSchemaVersionKey}\":{{\"value\":{ver}}}}}"));
            Assert.Throws<InvalidDataException>(() => extraKeyCodec.Encode(null, new SlotChangeSetBuilder().Set("gold", 1).Freeze(), new MemoryStream()));

            var wrongMarkerCodec = CreateSimpleCodec(1, deltaEncoderOverride: (_, ver, _) =>
                Encoding.UTF8.GetBytes($"{{\"gold\":{{\"value\":1}},\"{JsonEnvelopeSlotCodec.DefaultSchemaVersionKey}\":{{\"value\":{ver}}},\"{JsonEnvelopeSlotCodec.DefaultTransactionMarkerKey}\":{{\"value\":{{\"SlotTransactionSequence\":999,\"SaveSchemaVersion\":{ver}}}}}}}"));
            Assert.Throws<InvalidDataException>(() => wrongMarkerCodec.Encode(null, new SlotChangeSetBuilder()
                .Set("gold", 1)
                .WithTransactionMetadata(new SlotTransactionMetadata { SlotTransactionSequence = 2, SaveSchemaVersion = 1 })
                .Freeze(), new MemoryStream()));

            // I16: contradictory schema key vs marker SaveSchemaVersion must return Corrupt!
            var v3Codec = CreateSimpleCodec(3);
            SlotImage contradictory = SlotImage.FromBytes(Encoding.UTF8.GetBytes(
                "{\"gold\":{\"value\":1},\"__SLOT_SCHEMA_VERSION__\":{\"value\":1},\"__SLOT_TXN__\":{\"value\":{\"SlotTransactionSequence\":1,\"SaveSchemaVersion\":3}}}"));
            Assert.That(v3Codec.Probe(contradictory).IsCorrupt, Is.True);

            // I13 + Minor 2: no-markerDecoder rejects malformed markers too, and per-instance parse cache isolates distinct markerDecoders on the same SlotImage!
            SlotImage brokenMarkerImg = SlotImage.FromBytes(Encoding.UTF8.GetBytes(
                "{\"gold\":{\"value\":1},\"__SLOT_SCHEMA_VERSION__\":{\"value\":1},\"__SLOT_TXN__\":{\"value\":\"broken\"}}"));
            var noDecoderCodec = new JsonEnvelopeSlotCodec(DecodeSimpleEntry, EncodeSimpleDelta, markerDecoder: null, formatId: "test-json-v1", maxSupportedSchemaVersion: 1);
            Assert.That(noDecoderCodec.Validate(brokenMarkerImg).IsValid, Is.False);
            Assert.That(codec.Validate(brokenMarkerImg).IsValid, Is.False);

            SlotImage taggedMarkerImg = SlotImage.FromBytes(Encoding.UTF8.GetBytes(
                "{\"gold\":{\"value\":1},\"__SLOT_SCHEMA_VERSION__\":{\"value\":1},\"__SLOT_TXN__\":{\"value\":{\"SlotTransactionSequence\":1,\"SaveSchemaVersion\":1,\"MetadataTag\":\"tagA\"}}}"));
            var rejectingDecoderCodec = new JsonEnvelopeSlotCodec(DecodeSimpleEntry, EncodeSimpleDelta,
                markerDecoder: (_, _) => throw new InvalidDataException("rejected-tag"), formatId: "test-json-v1", maxSupportedSchemaVersion: 1);
            Assert.That(noDecoderCodec.Validate(taggedMarkerImg).IsValid, Is.True);
            Assert.That(rejectingDecoderCodec.Validate(taggedMarkerImg).IsValid, Is.False, "Distinct markerDecoder instances must not reuse cached parse results.");

            // M3: reserved keys hidden on read/enumerate and rejected on write/delete.
            using var ms = new MemoryStream();
            codec.Encode(null, new SlotChangeSetBuilder().Set("gold", 5).Freeze(), ms);
            SlotImage img = SlotImage.FromBytes(ms.ToArray());
            Assert.That(codec.KeyExists(img, JsonEnvelopeSlotCodec.DefaultSchemaVersionKey).Value, Is.False);
            Assert.That(codec.GetKeys(img).Value, Does.Not.Contain(JsonEnvelopeSlotCodec.DefaultSchemaVersionKey));
            Assert.Throws<ArgumentException>(() => codec.Encode(img, new SlotChangeSetBuilder().Set(JsonEnvelopeSlotCodec.DefaultSchemaVersionKey, 9).Freeze(), new MemoryStream()));
            Assert.Throws<ArgumentException>(() => codec.Encode(img, new SlotChangeSetBuilder().Remove(JsonEnvelopeSlotCodec.DefaultTransactionMarkerKey).Freeze(), new MemoryStream()));
        }

        [Test]
        public void JsonEnvelopeCodec_DuplicateKeysTrailingJunkAndZeroFill_RejectedAsCorrupt()
        {
            var codec = CreateSimpleCodec(1);

            Assert.That(codec.Validate(SlotImage.FromBytes(new byte[4096])).IsValid, Is.False);
            Assert.That(codec.Validate(SlotImage.FromBytes(Encoding.UTF8.GetBytes("{\"a\":1,\"a\":2}"))).IsValid, Is.False);
            Assert.That(codec.Validate(SlotImage.FromBytes(Encoding.UTF8.GetBytes("{\"a\":1}trailing"))).IsValid, Is.False);
        }

        [Test]
        public void JsonEnvelopeCodec_I13AndI16_StructuredNoDecoderMarkerAndSchemaConsistency()
        {
            var meta = new SlotTransactionMetadata
            {
                SlotId = "slot-1",
                TransactionId = "tx-real",
                SlotTransactionSequence = 7,
                BaseLiveSha256 = new string('a', 64),
                SaveSchemaVersion = 2
            };

            // I13: nested object holding matching TransactionId must NOT satisfy top-level marker check when markerDecoder is null.
            var nestedFakeCodec = new JsonEnvelopeSlotCodec(DecodeSimpleEntry,
                deltaEncoder: (_, ver, m) => Encoding.UTF8.GetBytes(
                    $"{{\"gold\":{{\"value\":1}},\"__SLOT_SCHEMA_VERSION__\":{{\"value\":{ver}}}," +
                    $"\"__SLOT_TXN__\":{{\"value\":{{\"nested\":{{\"TransactionId\":\"{m.TransactionId}\"}},\"TransactionId\":\"tx-wrong\",\"SlotId\":\"{m.SlotId}\",\"SlotTransactionSequence\":{m.SlotTransactionSequence},\"BaseLiveSha256\":\"{m.BaseLiveSha256}\",\"SaveSchemaVersion\":{ver}}}}}}}"),
                markerDecoder: null, formatId: "test-json-v1", maxSupportedSchemaVersion: 3);
            Assert.Throws<InvalidDataException>(() => nestedFakeCodec.Encode(null,
                new SlotChangeSetBuilder().WithSchemaVersion(2).WithTransactionMetadata(meta).Set("gold", 1).Freeze(), new MemoryStream()));

            // I13: duplicate TransactionId key in marker must be rejected when markerDecoder is null.
            var dupKeyCodec = new JsonEnvelopeSlotCodec(DecodeSimpleEntry,
                deltaEncoder: (_, ver, m) => Encoding.UTF8.GetBytes(
                    $"{{\"gold\":{{\"value\":1}},\"__SLOT_SCHEMA_VERSION__\":{{\"value\":{ver}}}," +
                    $"\"__SLOT_TXN__\":{{\"value\":{{\"TransactionId\":\"{m.TransactionId}\",\"TransactionId\":\"tx-evil\",\"SlotId\":\"{m.SlotId}\",\"SlotTransactionSequence\":{m.SlotTransactionSequence},\"BaseLiveSha256\":\"{m.BaseLiveSha256}\",\"SaveSchemaVersion\":{ver}}}}}}}"),
                markerDecoder: null, formatId: "test-json-v1", maxSupportedSchemaVersion: 3);
            Assert.Throws<InvalidDataException>(() => dupKeyCodec.Encode(null,
                new SlotChangeSetBuilder().WithSchemaVersion(2).WithTransactionMetadata(meta).Set("gold", 1).Freeze(), new MemoryStream()));

            // I13: valid marker round-trips and Probe() populates real TransactionMetadata even when markerDecoder is null!
            var fullNoDecoderCodec = new JsonEnvelopeSlotCodec(DecodeSimpleEntry,
                deltaEncoder: (_, ver, m) => Encoding.UTF8.GetBytes(
                    $"{{\"gold\":{{\"value\":1}},\"__SLOT_SCHEMA_VERSION__\":{{\"value\":{ver}}}," +
                    $"\"__SLOT_TXN__\":{{\"value\":{{\"SlotId\":\"{m.SlotId}\",\"TransactionId\":\"{m.TransactionId}\",\"SlotTransactionSequence\":{m.SlotTransactionSequence},\"BaseLiveSha256\":\"{m.BaseLiveSha256}\",\"SaveSchemaVersion\":{ver}}}}}}}"),
                markerDecoder: null, formatId: "test-json-v1", maxSupportedSchemaVersion: 3);
            using var ms = new MemoryStream();
            fullNoDecoderCodec.Encode(null, new SlotChangeSetBuilder().WithSchemaVersion(2).WithTransactionMetadata(meta).Set("gold", 1).Freeze(), ms);
            SlotProbeResult probe = fullNoDecoderCodec.Probe(SlotImage.FromBytes(ms.ToArray()));
            Assert.That(probe.IsReadable, Is.True);
            Assert.That(probe.SchemaVersion, Is.EqualTo(2));
            Assert.That(probe.HasTransactionMetadata, Is.True);
            Assert.That(probe.TransactionMetadata.TransactionId, Is.EqualTo("tx-real"));
            Assert.That(probe.TransactionMetadata.SlotTransactionSequence, Is.EqualTo(7L));
            Assert.That(probe.TransactionMetadata.BaseLiveSha256, Is.EqualTo(meta.BaseLiveSha256));

            // I16: non-positive SaveSchemaVersion (0 or negative) in transaction marker must be rejected as Corrupt (both with and without markerDecoder).
            SlotImage zeroMarkerVer = SlotImage.FromBytes(Encoding.UTF8.GetBytes(
                "{\"gold\":{\"value\":1},\"__SLOT_SCHEMA_VERSION__\":{\"value\":1},\"__SLOT_TXN__\":{\"value\":{\"SlotTransactionSequence\":1,\"SaveSchemaVersion\":0}}}"));
            SlotImage negMarkerVer = SlotImage.FromBytes(Encoding.UTF8.GetBytes(
                "{\"gold\":{\"value\":1},\"__SLOT_SCHEMA_VERSION__\":{\"value\":1},\"__SLOT_TXN__\":{\"value\":{\"SlotTransactionSequence\":1,\"SaveSchemaVersion\":-2}}}"));
            var v3WithDecoder = CreateSimpleCodec(3);
            Assert.That(fullNoDecoderCodec.Probe(zeroMarkerVer).IsCorrupt, Is.True);
            Assert.That(fullNoDecoderCodec.Probe(negMarkerVer).IsCorrupt, Is.True);
            Assert.That(v3WithDecoder.Probe(zeroMarkerVer).IsCorrupt, Is.True);
            Assert.That(v3WithDecoder.Probe(negMarkerVer).IsCorrupt, Is.True);

            // I16: save missing explicit schema key but carrying a v3 marker adopts SchemaVersion == 3 (never silently defaults to v1).
            SlotImage markerOnlyV3 = SlotImage.FromBytes(Encoding.UTF8.GetBytes(
                "{\"gold\":{\"value\":1},\"__SLOT_TXN__\":{\"value\":{\"SlotTransactionSequence\":5,\"SaveSchemaVersion\":3}}}"));
            SlotProbeResult adoptedProbe = fullNoDecoderCodec.Probe(markerOnlyV3);
            Assert.That(adoptedProbe.IsReadable, Is.True);
            Assert.That(adoptedProbe.SchemaVersion, Is.EqualTo(3));

            // I13/I16 v5: nested "value":1 inside schema object must NOT hide direct "value":9 future schema!
            SlotImage nestedSchemaFuture = SlotImage.FromBytes(Encoding.UTF8.GetBytes(
                "{\"__SLOT_SCHEMA_VERSION__\":{\"info\":{\"value\":1},\"value\":9},\"gold\":{\"value\":1}}"));
            Assert.That(fullNoDecoderCodec.Probe(nestedSchemaFuture).IsFutureSchema, Is.True);
            Assert.That(v3WithDecoder.Probe(nestedSchemaFuture).IsFutureSchema, Is.True);

            // I13 v5: mixed wrapper ("value" + outer direct TransactionId) must be rejected on both Encode and Probe!
            var mixedWrapperCodec = new JsonEnvelopeSlotCodec(DecodeSimpleEntry,
                deltaEncoder: (_, ver, m) => Encoding.UTF8.GetBytes(
                    $"{{\"gold\":{{\"value\":1}},\"__SLOT_SCHEMA_VERSION__\":{{\"value\":{ver}}}," +
                    $"\"__SLOT_TXN__\":{{\"TransactionId\":\"tx-wrong\",\"value\":{{\"SlotId\":\"{m.SlotId}\",\"TransactionId\":\"{m.TransactionId}\",\"SlotTransactionSequence\":{m.SlotTransactionSequence},\"BaseLiveSha256\":\"{m.BaseLiveSha256}\",\"SaveSchemaVersion\":{ver}}}}}}}"),
                markerDecoder: null, formatId: "test-json-v1", maxSupportedSchemaVersion: 3);
            Assert.Throws<InvalidDataException>(() => mixedWrapperCodec.Encode(null,
                new SlotChangeSetBuilder().WithSchemaVersion(2).WithTransactionMetadata(meta).Set("gold", 1).Freeze(), new MemoryStream()));
            SlotImage mixedWrapperImg = SlotImage.FromBytes(Encoding.UTF8.GetBytes(
                "{\"gold\":{\"value\":1},\"__SLOT_SCHEMA_VERSION__\":{\"value\":1},\"__SLOT_TXN__\":{\"TransactionId\":\"tx-wrong\",\"value\":{\"SlotTransactionSequence\":1,\"SaveSchemaVersion\":1}}}"));
            Assert.That(fullNoDecoderCodec.Probe(mixedWrapperImg).IsCorrupt, Is.True);
            Assert.That(v3WithDecoder.Probe(mixedWrapperImg).IsCorrupt, Is.True);

            // I16 v5: SaveSchemaVersion=0 alongside another malformed field (MetadataTag=123) must NOT be masked by custom markerDecoder!
            SlotImage maskedZeroSchema = SlotImage.FromBytes(Encoding.UTF8.GetBytes(
                "{\"gold\":{\"value\":1},\"__SLOT_SCHEMA_VERSION__\":{\"value\":1},\"__SLOT_TXN__\":{\"value\":{\"SlotTransactionSequence\":1,\"SaveSchemaVersion\":0,\"MetadataTag\":123}}}"));
            Assert.That(v3WithDecoder.Probe(maskedZeroSchema).IsCorrupt, Is.True);
            Assert.That(fullNoDecoderCodec.Probe(maskedZeroSchema).IsCorrupt, Is.True);

            // C5 v6: Truncated or NUL-padded future schema with nested "info":{"value":1} before direct "value":9 must STILL return UnsupportedFutureSchema!
            byte[] nestedFutureRaw = Encoding.UTF8.GetBytes("{\"__SLOT_SCHEMA_VERSION__\":{\"info\":{\"value\":1},\"value\":9},\"gold\":{\"value\":1}}");
            byte[] nestedNulPadded = new byte[nestedFutureRaw.Length + 64];
            Buffer.BlockCopy(nestedFutureRaw, 0, nestedNulPadded, 0, nestedFutureRaw.Length);
            Assert.That(v3WithDecoder.Probe(SlotImage.FromBytes(nestedNulPadded)).IsFutureSchema, Is.True, "NUL-padded nested future schema must NOT degrade to Corrupt/v1.");
            Assert.That(fullNoDecoderCodec.Probe(SlotImage.FromBytes(nestedNulPadded)).IsFutureSchema, Is.True);

            byte[] nestedTruncTail = Encoding.UTF8.GetBytes("{\"__SLOT_SCHEMA_VERSION__\":{\"info\":{\"value\":1},\"value\":9},\"gold\":{\"value\":");
            Assert.That(v3WithDecoder.Probe(SlotImage.FromBytes(nestedTruncTail)).IsFutureSchema, Is.True, "Tail-truncated nested future schema must return UnsupportedFutureSchema.");

            byte[] nestedTruncMidSchema = Encoding.UTF8.GetBytes("{\"__SLOT_SCHEMA_VERSION__\":{\"info\":{\"value\":1},\"value\":9");
            Assert.That(v3WithDecoder.Probe(SlotImage.FromBytes(nestedTruncMidSchema)).IsFutureSchema, Is.True, "Mid-schema truncated nested future schema must return UnsupportedFutureSchema.");

            byte[] nestedTruncMarker = Encoding.UTF8.GetBytes("{\"__SLOT_TXN__\":{\"value\":{\"nested\":{\"SaveSchemaVersion\":1},\"SaveSchemaVersion\":5");
            Assert.That(v3WithDecoder.Probe(SlotImage.FromBytes(nestedTruncMarker)).IsFutureSchema, Is.True, "Truncated marker nested SaveSchemaVersion must not mask direct future SaveSchemaVersion.");

            // C5 v7: Duplicate top-level schema keys (second truncated, or v9 followed by v1 with/without NUL),
            // explicit 0 schema alongside v9 marker, and duplicate inner value keys must ALL return UnsupportedFutureSchema!
            byte[] dupTopTrunc = Encoding.UTF8.GetBytes("{\"__SLOT_SCHEMA_VERSION__\":{\"info\":{\"value\":1},\"value\":9},\"__SLOT_SCHEMA_VERSION__\":{\"value\":");
            Assert.That(v3WithDecoder.Probe(SlotImage.FromBytes(dupTopTrunc)).IsFutureSchema, Is.True, "Duplicate top-level schema with truncated 2nd key must return UnsupportedFutureSchema.");
            Assert.That(fullNoDecoderCodec.Probe(SlotImage.FromBytes(dupTopTrunc)).IsFutureSchema, Is.True);

            byte[] dupTopV9ThenV1 = Encoding.UTF8.GetBytes("{\"__SLOT_SCHEMA_VERSION__\":{\"value\":9},\"__SLOT_SCHEMA_VERSION__\":{\"value\":1}}");
            byte[] dupTopV9ThenV1Nul = new byte[dupTopV9ThenV1.Length + 1];
            Buffer.BlockCopy(dupTopV9ThenV1, 0, dupTopV9ThenV1Nul, 0, dupTopV9ThenV1.Length);
            Assert.That(v3WithDecoder.Probe(SlotImage.FromBytes(dupTopV9ThenV1)).IsFutureSchema, Is.True);
            Assert.That(v3WithDecoder.Probe(SlotImage.FromBytes(dupTopV9ThenV1Nul)).IsFutureSchema, Is.True, "Duplicate top-level v9+v1 with NUL must return UnsupportedFutureSchema.");
            Assert.That(fullNoDecoderCodec.Probe(SlotImage.FromBytes(dupTopV9ThenV1Nul)).IsFutureSchema, Is.True);

            byte[] zeroSchemaWithV9Marker = Encoding.UTF8.GetBytes("{\"__SLOT_SCHEMA_VERSION__\":0,\"__SLOT_TXN__\":{\"value\":{\"SaveSchemaVersion\":9}}}");
            Assert.That(v3WithDecoder.Probe(SlotImage.FromBytes(zeroSchemaWithV9Marker)).IsFutureSchema, Is.True, "Explicit 0 schema with v9 marker must return UnsupportedFutureSchema, not Corrupt/Rollback.");
            Assert.That(fullNoDecoderCodec.Probe(SlotImage.FromBytes(zeroSchemaWithV9Marker)).IsFutureSchema, Is.True);

            byte[] dupInnerSchemaVal = Encoding.UTF8.GetBytes("{\"__SLOT_SCHEMA_VERSION__\":{\"value\":9,\"value\":1},\"gold\":{\"value\":1}}");
            Assert.That(v3WithDecoder.Probe(SlotImage.FromBytes(dupInnerSchemaVal)).IsFutureSchema, Is.True);

            // Encode consistency: custom markerDecoder hardcoding SaveSchemaVersion=1 must NOT allow Encode to emit raw SaveSchemaVersion=0!
            var zeroMarkerEmitterCodec = CreateSimpleCodec(1, deltaEncoderOverride: (_, ver, _) => Encoding.UTF8.GetBytes(
                $"{{\"gold\":{{\"value\":1}},\"__SLOT_SCHEMA_VERSION__\":{{\"value\":{ver}}},\"__SLOT_TXN__\":{{\"value\":{{\"SlotTransactionSequence\":1,\"SaveSchemaVersion\":0}}}}}}"));
            Assert.Throws<InvalidDataException>(() => zeroMarkerEmitterCodec.Encode(null,
                new SlotChangeSetBuilder().Set("gold", 1).WithTransactionMetadata(new SlotTransactionMetadata { SlotTransactionSequence = 1, SaveSchemaVersion = 1 }).Freeze(),
                new MemoryStream()));
        }

        [Test]
        public void CodecRegistry_SupportsBothBinaryAndJsonEnvelopeSimultaneously()
        {
            var binaryCodec = new BinarySlotCodec(1);
            var jsonCodec = CreateSimpleCodec(1);
            var registry = new SlotCodecRegistry(binaryCodec, jsonCodec);

            using var jsonMs = new MemoryStream();
            jsonCodec.Encode(null, new SlotChangeSetBuilder().Set("gold", 321).Freeze(), jsonMs);
            SlotImage jsonImg = SlotImage.FromBytes(jsonMs.ToArray());

            Assert.That(registry.TryResolveCodec(jsonImg, out ISlotCodec resolved), Is.True);
            Assert.That(resolved.FormatId, Is.EqualTo("test-json-v1"));
            Assert.That(registry.Read<int>(jsonImg, "gold").Value, Is.EqualTo(321));

            using var binMs = new MemoryStream();
            registry.Encode(null, new SlotChangeSetBuilder().Set("gold", 654).Freeze(), binMs);
            SlotImage binImg = SlotImage.FromBytes(binMs.ToArray());
            Assert.That(registry.TryResolveCodec(binImg, out ISlotCodec resolvedBin), Is.True);
            Assert.That(resolvedBin.FormatId, Is.EqualTo(BinarySlotCodec.FormatIdentifier));
            Assert.That(registry.Read<int>(binImg, "gold").Value, Is.EqualTo(654));
        }
    }
}
