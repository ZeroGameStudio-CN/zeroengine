using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ZeroEngine.Persistence.Core
{
    /// <summary>
    /// Compact, self-verifying, zero-reflection binary <see cref="ISlotCodec"/> (<c>ze-bin-v1</c>).
    /// Provides fixed 32-byte header future-version detection, IEEE CRC32 integrity, deterministic
    /// key ordering, structural entry validation, and zero-copy passthrough of untouched keys.
    /// </summary>
    public sealed class BinarySlotCodec : ISlotCodec
    {
        public const string FormatIdentifier = "ze-bin-v1";
        public const string ReservedTransactionKey = "__ze_txn__";
        public const int MaxEntryCount = 1_000_000;

        private const byte Magic0 = (byte)'Z', Magic1 = (byte)'E', Magic2 = (byte)'S', Magic3 = (byte)'1';
        private const ushort CurrentFormatVersion = 1, FlagHasTransactionMetadata = 0x0001;
        private const int HeaderSize = 32, MaxKeyUtf8Bytes = 65535;

        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private static readonly uint[] Crc32Table = BuildCrc32Table();

        private readonly int _maxSupportedSchemaVersion;
        private readonly ISlotValueSerializer _customSerializer;

        private delegate bool SpanValueReader<TVal>(ReadOnlySpan<byte> span, ref int cursor, out TVal value);
        private delegate TItem SpanItemReader<out TItem>(ReadOnlySpan<byte> span, int offset);

        public BinarySlotCodec(int maxSupportedSchemaVersion = 1, ISlotValueSerializer customSerializer = null)
        {
            if (maxSupportedSchemaVersion <= 0) throw new ArgumentOutOfRangeException(nameof(maxSupportedSchemaVersion));
            _maxSupportedSchemaVersion = maxSupportedSchemaVersion;
            _customSerializer = customSerializer;
        }

        public string FormatId => FormatIdentifier;
        public int MaxSupportedSchemaVersion => _maxSupportedSchemaVersion;

        public bool CanDecode(ReadOnlySpan<byte> header) =>
            header.Length >= 4 && header[0] == Magic0 && header[1] == Magic1 && header[2] == Magic2 && header[3] == Magic3;

        public SlotProbeResult Probe(SlotImage image) =>
            image == null ? new SlotProbeResult(SlotReadStatus.Missing, FormatIdentifier)
            : image.IsEmpty ? new SlotProbeResult(SlotReadStatus.Corrupt, FormatIdentifier, error: "Binary slot file is empty (0 bytes).")
            : GetParsed(image).ToProbe(FormatIdentifier);

        public SlotValidationResult Validate(SlotImage candidate) =>
            candidate == null || candidate.IsEmpty
                ? SlotValidationResult.Invalid(FormatIdentifier, "Binary slot candidate is empty.")
                : GetParsed(candidate).ToValidation(FormatIdentifier);

        public SlotReadResult<bool> KeyExists(SlotImage image, string key)
        {
            if (string.IsNullOrEmpty(key)) throw new ArgumentException("Key is required.", nameof(key));
            if (!TryGetValidParsed(image, out var parsed, out SlotReadResult<bool> failure)) return failure;
            return SlotReadResult<bool>.Found(!StringComparer.Ordinal.Equals(key, ReservedTransactionKey) && parsed.Entries.ContainsKey(key));
        }

        public SlotReadResult<string[]> GetKeys(SlotImage image)
        {
            if (!TryGetValidParsed(image, out var parsed, out SlotReadResult<string[]> failure)) return failure;
            var keys = new List<string>(parsed.Entries.Count);
            foreach (string key in parsed.Entries.Keys)
                if (!StringComparer.Ordinal.Equals(key, ReservedTransactionKey)) keys.Add(key);
            keys.Sort(StringComparer.Ordinal);
            return SlotReadResult<string[]>.Found(keys.ToArray());
        }

        public SlotReadResult<T> Read<T>(SlotImage image, string key)
        {
            if (string.IsNullOrEmpty(key)) throw new ArgumentException("Key is required.", nameof(key));
            if (!TryGetValidParsed(image, out var parsed, out SlotReadResult<T> failure)) return failure;
            if (StringComparer.Ordinal.Equals(key, ReservedTransactionKey) || !parsed.Entries.TryGetValue(key, out RawBinaryEntry entry))
                return SlotReadResult<T>.Missing();

            try { return DecodeValue<T>(entry.Tag, image.Span.Slice(entry.ValueOffset, entry.ValueLength)); }
            catch (Exception ex) { return SlotReadResult<T>.Corrupt($"Failed to decode binary slot key '{key}': {ex.Message}", ex); }
        }

        public void Encode(SlotImage baseImage, FrozenSlotChangeSet changes, Stream output)
        {
            if (changes == null) throw new ArgumentNullException(nameof(changes));
            if (output == null) throw new ArgumentNullException(nameof(output));
            if (changes.IsDeleted(ReservedTransactionKey))
                throw new ArgumentException($"Key '{ReservedTransactionKey}' is reserved.", nameof(changes));

            var merged = new Dictionary<string, EncodedEntry>(StringComparer.Ordinal);
            if (baseImage != null && !changes.ClearExistingEntries)
            {
                if (baseImage.IsEmpty) throw new InvalidDataException("Cannot encode partial update over an empty (0-byte) corrupt slot.");
                var parsedBase = GetParsed(baseImage);
                if (parsedBase.Status != SlotReadStatus.Found)
                    throw new InvalidDataException($"Cannot encode partial update over unreadable base image ({parsedBase.Status}): {parsedBase.Error}");

                byte[] baseBuffer = baseImage.UnsafeBuffer;
                foreach (var kv in parsedBase.Entries)
                {
                    if (StringComparer.Ordinal.Equals(kv.Key, ReservedTransactionKey) ||
                        changes.IsDeleted(kv.Key) || changes.InternalUpserts.ContainsKey(kv.Key))
                        continue;
                    merged[kv.Key] = new EncodedEntry(kv.Value.Tag, new ArraySegment<byte>(baseBuffer, kv.Value.ValueOffset, kv.Value.ValueLength));
                }
            }

            foreach (var kv in changes.InternalUpserts)
            {
                if (StringComparer.Ordinal.Equals(kv.Key, ReservedTransactionKey))
                    throw new ArgumentException($"Key '{ReservedTransactionKey}' is reserved.", nameof(changes));
                EncodeValue(kv.Value, out BinaryValueTag tag, out byte[] payload);
                merged[kv.Key] = new EncodedEntry(tag, new ArraySegment<byte>(payload));
            }

            ushort flags = 0;
            long txSequence = 0L;
            if (changes.InternalTransactionMetadata != null)
            {
                SlotTransactionMetadata normalizedMeta = changes.InternalTransactionMetadata.Copy();
                if (normalizedMeta.SaveSchemaVersion <= 0) normalizedMeta.SaveSchemaVersion = changes.SchemaVersion;
                else if (normalizedMeta.SaveSchemaVersion != changes.SchemaVersion)
                    throw new ArgumentException($"TransactionMetadata.SaveSchemaVersion ({normalizedMeta.SaveSchemaVersion}) must match FrozenSlotChangeSet.SchemaVersion ({changes.SchemaVersion}).", nameof(changes));

                flags |= FlagHasTransactionMetadata;
                txSequence = normalizedMeta.SlotTransactionSequence;
                merged[ReservedTransactionKey] = new EncodedEntry(BinaryValueTag.Bytes, new ArraySegment<byte>(EncodeTransactionMetadata(normalizedMeta)));
            }

            EnsureCountInRange(merged.Count, "entry");
            var sortedKeys = new List<string>(merged.Keys);
            sortedKeys.Sort(StringComparer.Ordinal);

            using var payloadStream = new MemoryStream(baseImage != null ? Math.Max(256, baseImage.Length) : 256);
            using (var writer = new BinaryWriter(payloadStream, StrictUtf8, leaveOpen: true))
            {
                for (int i = 0; i < sortedKeys.Count; i++)
                {
                    string key = sortedKeys[i];
                    byte[] keyBytes = StrictUtf8.GetBytes(key);
                    if (keyBytes.Length == 0 || keyBytes.Length > MaxKeyUtf8Bytes)
                        throw new InvalidDataException($"Binary slot key '{key}' length out of range.");
                    EncodedEntry entry = merged[key];
                    writer.Write(keyBytes.Length);
                    writer.Write(keyBytes);
                    writer.Write((byte)entry.Tag);
                    writer.Write(entry.Payload.Count);
                    if (entry.Payload.Count > 0) writer.Write(entry.Payload.Array, entry.Payload.Offset, entry.Payload.Count);
                }
            }

            ArraySegment<byte> payloadBuf = payloadStream.TryGetBuffer(out ArraySegment<byte> seg)
                ? seg : new ArraySegment<byte>(payloadStream.ToArray());
            var header = new byte[HeaderSize];
            header[0] = Magic0; header[1] = Magic1; header[2] = Magic2; header[3] = Magic3;
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4, 2), CurrentFormatVersion);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6, 2), flags);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8, 4), changes.SchemaVersion);
            BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(12, 8), txSequence);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(20, 4), sortedKeys.Count);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24, 4), payloadBuf.Count);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(28, 4), ComputeCrc32(payloadBuf.AsSpan()));

            output.Write(header, 0, header.Length);
            if (payloadBuf.Count > 0) output.Write(payloadBuf.Array, payloadBuf.Offset, payloadBuf.Count);
        }

        private bool TryGetValidParsed<T>(SlotImage image, out ParsedSlotIndex<RawBinaryEntry> parsed, out SlotReadResult<T> failure)
        {
            if (image == null) { parsed = null; failure = SlotReadResult<T>.Missing(); return false; }
            if (image.IsEmpty) { parsed = null; failure = SlotReadResult<T>.Corrupt("Binary slot file is empty (0 bytes)."); return false; }
            parsed = GetParsed(image);
            if (parsed.Status == SlotReadStatus.Found) { failure = default; return true; }
            failure = SlotReadResult<T>.FromFailure(parsed.Status, parsed.Error, parsed.Cause);
            return false;
        }

        private ParsedSlotIndex<RawBinaryEntry> GetParsed(SlotImage image) =>
            image.GetOrAddParsedIndex(FormatIdentifier + ":" + _maxSupportedSchemaVersion,
                bytes => ParseImage(bytes.Span, _maxSupportedSchemaVersion));

        private static ParsedSlotIndex<RawBinaryEntry> ParseImage(ReadOnlySpan<byte> span, int maxSupportedSchemaVersion)
        {
            if (span.Length < 4 || span[0] != Magic0 || span[1] != Magic1 || span[2] != Magic2 || span[3] != Magic3)
                return ParsedSlotIndex<RawBinaryEntry>.Corrupt("Invalid binary slot magic header.");

            // Detect future format/schema versions BEFORE requiring full length or CRC.
            if (span.Length >= 6)
            {
                ushort fmt = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(4, 2));
                if (fmt > CurrentFormatVersion) return ParsedSlotIndex<RawBinaryEntry>.FutureSchema(0, $"Binary slot format version {fmt} exceeds supported version {CurrentFormatVersion}.");
                if (fmt == 0) return ParsedSlotIndex<RawBinaryEntry>.Corrupt("Binary slot format version cannot be zero.");
            }
            if (span.Length >= 12)
            {
                int ver = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(8, 4));
                if (ver > maxSupportedSchemaVersion) return ParsedSlotIndex<RawBinaryEntry>.FutureSchema(ver, $"Binary slot schema version {ver} exceeds supported version {maxSupportedSchemaVersion}.");
                if (ver <= 0) return ParsedSlotIndex<RawBinaryEntry>.Corrupt($"Binary slot schema version {ver} is invalid.");
            }
            if (span.Length < HeaderSize) return ParsedSlotIndex<RawBinaryEntry>.Corrupt("Truncated binary slot header.");

            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(6, 2));
            int headerSchema = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(8, 4));
            long headerSeq = BinaryPrimitives.ReadInt64LittleEndian(span.Slice(12, 8));
            int entryCount = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(20, 4));
            int payloadLength = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(24, 4));
            uint expectedCrc = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(28, 4));

            if (entryCount < 0 || entryCount > MaxEntryCount) return ParsedSlotIndex<RawBinaryEntry>.Corrupt($"Invalid binary slot entry count {entryCount}.");
            if (payloadLength < 0 || (long)HeaderSize + payloadLength != span.Length) return ParsedSlotIndex<RawBinaryEntry>.Corrupt("Binary slot payload length does not match file size.");
            if (ComputeCrc32(span.Slice(HeaderSize, payloadLength)) != expectedCrc) return ParsedSlotIndex<RawBinaryEntry>.Corrupt("Binary slot CRC32 checksum mismatch.");

            var entries = new Dictionary<string, RawBinaryEntry>(entryCount, StringComparer.Ordinal);
            int cursor = HeaderSize, end = HeaderSize + payloadLength;
            SlotTransactionMetadata txMeta = null;

            for (int i = 0; i < entryCount; i++)
            {
                if (!TryReadInt32(span, ref cursor, out int keyLen) || keyLen <= 0 || keyLen > MaxKeyUtf8Bytes || keyLen > end - cursor)
                    return ParsedSlotIndex<RawBinaryEntry>.Corrupt("Invalid binary slot key length.");
                string key;
                try { key = StrictUtf8.GetString(span.Slice(cursor, keyLen)); }
                catch (Exception ex) { return ParsedSlotIndex<RawBinaryEntry>.Corrupt("Invalid UTF-8 key in binary slot.", ex); }
                cursor += keyLen;

                if (end - cursor < 5) return ParsedSlotIndex<RawBinaryEntry>.Corrupt("Truncated binary slot value header.");
                var tag = (BinaryValueTag)span[cursor++];
                if ((byte)tag > (byte)BinaryValueTag.Custom) return ParsedSlotIndex<RawBinaryEntry>.Corrupt($"Unknown binary value tag {(byte)tag} for key '{key}'.");

                int valLen = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(cursor, 4));
                cursor += 4;
                if (valLen < 0 || valLen > end - cursor) return ParsedSlotIndex<RawBinaryEntry>.Corrupt($"Invalid value length for binary slot key '{key}'.");
                if (entries.ContainsKey(key)) return ParsedSlotIndex<RawBinaryEntry>.Corrupt($"Duplicate key '{key}' in binary slot.");

                ReadOnlySpan<byte> valSpan = span.Slice(cursor, valLen);
                if (!TryValidateEntryPayload(tag, valSpan, out string payloadErr))
                    return ParsedSlotIndex<RawBinaryEntry>.Corrupt($"Invalid payload for binary slot key '{key}': {payloadErr}");

                entries[key] = new RawBinaryEntry(tag, cursor, valLen);
                if (StringComparer.Ordinal.Equals(key, ReservedTransactionKey))
                {
                    if (tag != BinaryValueTag.Bytes || !TryDecodeTransactionMetadata(valSpan, out txMeta))
                        return ParsedSlotIndex<RawBinaryEntry>.Corrupt("Malformed transaction metadata in binary slot.");
                    if (txMeta.SaveSchemaVersion > maxSupportedSchemaVersion)
                        return ParsedSlotIndex<RawBinaryEntry>.FutureSchema(txMeta.SaveSchemaVersion, $"Transaction marker schema version {txMeta.SaveSchemaVersion} exceeds supported version {maxSupportedSchemaVersion}.");
                }
                cursor += valLen;
            }

            if (cursor != end) return ParsedSlotIndex<RawBinaryEntry>.Corrupt("Unexpected trailing bytes inside binary slot payload.");
            bool hasMetaFlag = (flags & FlagHasTransactionMetadata) != 0;
            if (hasMetaFlag && txMeta == null) return ParsedSlotIndex<RawBinaryEntry>.Corrupt("Binary slot header declares transaction metadata that is missing.");
            if (!hasMetaFlag && txMeta != null) return ParsedSlotIndex<RawBinaryEntry>.Corrupt("Binary slot contains transaction metadata without header flag.");
            if (txMeta != null && txMeta.SlotTransactionSequence != headerSeq) return ParsedSlotIndex<RawBinaryEntry>.Corrupt("Binary slot header sequence disagrees with transaction metadata.");
            if (txMeta != null && txMeta.SaveSchemaVersion != headerSchema) return ParsedSlotIndex<RawBinaryEntry>.Corrupt($"Binary slot header schema ({headerSchema}) disagrees with transaction marker schema ({txMeta.SaveSchemaVersion}).");
            return ParsedSlotIndex<RawBinaryEntry>.Valid(headerSchema, entries, txMeta);
        }

        private static bool TryValidateEntryPayload(BinaryValueTag tag, ReadOnlySpan<byte> p, out string err)
        {
            err = null;
            switch (tag)
            {
                case BinaryValueTag.Null: return p.Length == 0 || Fail("Null payload must be empty.", out err);
                case BinaryValueTag.Bool: return (p.Length == 1 && p[0] <= 1) || Fail("Invalid bool payload.", out err);
                case BinaryValueTag.Byte: case BinaryValueTag.SByte: return p.Length == 1 || Fail("Invalid 1-byte payload.", out err);
                case BinaryValueTag.Int16: case BinaryValueTag.UInt16: return p.Length == 2 || Fail("Invalid 2-byte payload.", out err);
                case BinaryValueTag.Int32: case BinaryValueTag.UInt32: case BinaryValueTag.Single: return p.Length == 4 || Fail("Invalid 4-byte payload.", out err);
                case BinaryValueTag.Int64: case BinaryValueTag.UInt64: case BinaryValueTag.Double: return p.Length == 8 || Fail("Invalid 8-byte payload.", out err);
                case BinaryValueTag.DateTimeUtc:
                    if (p.Length != 8) return Fail("Invalid DateTime payload.", out err);
                    long ticks = BinaryPrimitives.ReadInt64LittleEndian(p);
                    return (ticks >= DateTime.MinValue.Ticks && ticks <= DateTime.MaxValue.Ticks) || Fail("DateTime ticks out of range.", out err);
                case BinaryValueTag.Decimal:
                    if (p.Length != 16) return Fail("Invalid decimal payload.", out err);
                    int decFlags = BinaryPrimitives.ReadInt32LittleEndian(p.Slice(12, 4));
                    return ((decFlags & 0x7F00FFFF) == 0 && ((decFlags >> 16) & 0xFF) <= 28) || Fail("Invalid decimal flags.", out err);
                case BinaryValueTag.Guid: return p.Length == 16 || Fail("Invalid Guid payload.", out err);
                case BinaryValueTag.String:
                    try { _ = StrictUtf8.GetCharCount(p); return true; }
                    catch { return Fail("Invalid UTF-8 string payload.", out err); }
                case BinaryValueTag.Bytes: return true;
                case BinaryValueTag.Int32Array: case BinaryValueTag.SingleArray: return ValidateFixedArray(p, 4, out err);
                case BinaryValueTag.Int64Array: return ValidateFixedArray(p, 8, out err);
                case BinaryValueTag.StringArray: return ValidateStringSequence(p, -1, false, out err);
                case BinaryValueTag.StringMap: return ValidateStringSequence(p, -1, true, out err);
                case BinaryValueTag.StringIntMap: return ValidateStringSequence(p, 4, true, out err);
                case BinaryValueTag.StringLongMap: return ValidateStringSequence(p, 8, true, out err);
                case BinaryValueTag.Custom: return TrySplitCustomPayload(p, out _, out _) || Fail("Malformed custom payload.", out err);
                default: return Fail($"Unsupported tag {(byte)tag}.", out err);
            }
        }

        private static bool Fail(string message, out string err) { err = message; return false; }

        private static bool ValidateFixedArray(ReadOnlySpan<byte> payload, int itemSize, out string err)
        {
            err = null;
            if (payload.Length < 4) return Fail("Truncated array header.", out err);
            int count = BinaryPrimitives.ReadInt32LittleEndian(payload);
            return (count >= 0 && count <= MaxEntryCount && 4L + (long)count * itemSize == payload.Length) || Fail($"Invalid array count {count}.", out err);
        }

        private static bool ValidateStringSequence(ReadOnlySpan<byte> payload, int valueFixedBytes, bool hasKeys, out string err)
        {
            err = null;
            int cursor = 0;
            if (!TryReadInt32(payload, ref cursor, out int count) || count < 0 || count > MaxEntryCount)
                return Fail($"Invalid collection count {count}.", out err);
            for (int i = 0; i < count; i++)
            {
                if (hasKeys && !TrySkipUtf8String(payload, ref cursor, allowNull: false)) return Fail("Malformed map key.", out err);
                if (valueFixedBytes < 0) { if (!TrySkipUtf8String(payload, ref cursor, allowNull: true)) return Fail("Malformed string element.", out err); }
                else { if (valueFixedBytes > payload.Length - cursor) return Fail("Truncated map value.", out err); cursor += valueFixedBytes; }
            }
            return cursor == payload.Length || Fail("Trailing bytes in collection.", out err);
        }

        private static bool TrySkipUtf8String(ReadOnlySpan<byte> span, ref int cursor, bool allowNull)
        {
            if (!TryReadInt32(span, ref cursor, out int len)) return false;
            if (len == -1) return allowNull;
            if (len < 0 || len > span.Length - cursor) return false;
            if (len > 0) { try { _ = StrictUtf8.GetCharCount(span.Slice(cursor, len)); } catch { return false; } cursor += len; }
            return true;
        }

        private void EncodeValue(object value, out BinaryValueTag tag, out byte[] payload)
        {
            if (value == null) { tag = BinaryValueTag.Null; payload = Array.Empty<byte>(); return; }
            Type type = value.GetType();
            if (type.IsEnum) { EncodeValue(Convert.ChangeType(value, Enum.GetUnderlyingType(type)), out tag, out payload); return; }

            switch (value)
            {
                case bool v: tag = BinaryValueTag.Bool; payload = new[] { v ? (byte)1 : (byte)0 }; return;
                case byte v: tag = BinaryValueTag.Byte; payload = new[] { v }; return;
                case sbyte v: tag = BinaryValueTag.SByte; payload = new[] { unchecked((byte)v) }; return;
                case short v: tag = BinaryValueTag.Int16; payload = new byte[2]; BinaryPrimitives.WriteInt16LittleEndian(payload, v); return;
                case ushort v: tag = BinaryValueTag.UInt16; payload = new byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(payload, v); return;
                case int v: tag = BinaryValueTag.Int32; payload = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(payload, v); return;
                case uint v: tag = BinaryValueTag.UInt32; payload = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(payload, v); return;
                case long v: tag = BinaryValueTag.Int64; payload = new byte[8]; BinaryPrimitives.WriteInt64LittleEndian(payload, v); return;
                case ulong v: tag = BinaryValueTag.UInt64; payload = new byte[8]; BinaryPrimitives.WriteUInt64LittleEndian(payload, v); return;
                case float v: tag = BinaryValueTag.Single; payload = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(payload, BitConverter.SingleToInt32Bits(v)); return;
                case double v: tag = BinaryValueTag.Double; payload = new byte[8]; BinaryPrimitives.WriteInt64LittleEndian(payload, BitConverter.DoubleToInt64Bits(v)); return;
                case decimal v:
                    tag = BinaryValueTag.Decimal;
                    int[] bits = decimal.GetBits(v);
                    payload = new byte[16];
                    for (int i = 0; i < 4; i++) BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(i * 4, 4), bits[i]);
                    return;
                case string v: tag = BinaryValueTag.String; payload = StrictUtf8.GetBytes(v); return;
                case byte[] v: tag = BinaryValueTag.Bytes; payload = (byte[])v.Clone(); return;
                case DateTime v: tag = BinaryValueTag.DateTimeUtc; payload = new byte[8]; BinaryPrimitives.WriteInt64LittleEndian(payload, v.ToUniversalTime().Ticks); return;
                case Guid v: tag = BinaryValueTag.Guid; payload = v.ToByteArray(); return;
                case int[] v: tag = BinaryValueTag.Int32Array; payload = EncodePrimitiveArray(v, 4, (b, o, x) => BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(o, 4), x)); return;
                case long[] v: tag = BinaryValueTag.Int64Array; payload = EncodePrimitiveArray(v, 8, (b, o, x) => BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(o, 8), x)); return;
                case float[] v: tag = BinaryValueTag.SingleArray; payload = EncodePrimitiveArray(v, 4, (b, o, x) => BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(o, 4), BitConverter.SingleToInt32Bits(x))); return;
                case string[] v: tag = BinaryValueTag.StringArray; payload = EncodeStringArray(v); return;
                case Dictionary<string, string> v: tag = BinaryValueTag.StringMap; payload = EncodeMap(v, (w, x) => WriteNullableString(w, x)); return;
                case Dictionary<string, int> v: tag = BinaryValueTag.StringIntMap; payload = EncodeMap(v, (w, x) => w.Write(x)); return;
                case Dictionary<string, long> v: tag = BinaryValueTag.StringLongMap; payload = EncodeMap(v, (w, x) => w.Write(x)); return;
                default:
                    if (_customSerializer != null && _customSerializer.CanHandle(type))
                    {
                        tag = BinaryValueTag.Custom;
                        payload = EncodeCustomPayload(type.FullName ?? type.Name, _customSerializer.Serialize(value, type) ?? Array.Empty<byte>());
                        return;
                    }
                    throw new NotSupportedException($"Type '{type.FullName}' is not supported by BinarySlotCodec without an ISlotValueSerializer.");
            }
        }

        private SlotReadResult<T> DecodeValue<T>(BinaryValueTag tag, ReadOnlySpan<byte> payload)
        {
            Type targetType = typeof(T);
            Type nullableUnderlying = Nullable.GetUnderlyingType(targetType);
            Type effectiveType = nullableUnderlying ?? targetType;

            if (tag == BinaryValueTag.Null)
                return (!targetType.IsValueType || nullableUnderlying != null)
                    ? SlotReadResult<T>.Found(default)
                    : SlotReadResult<T>.TypeMismatch($"Null value cannot be assigned to non-nullable '{targetType.Name}'.");

            if (tag == BinaryValueTag.Custom)
            {
                if (_customSerializer == null || !_customSerializer.CanHandle(effectiveType))
                    return SlotReadResult<T>.TypeMismatch($"No ISlotValueSerializer is configured to decode '{effectiveType.FullName}'.");
                if (!TrySplitCustomPayload(payload, out string storedTypeHint, out ReadOnlySpan<byte> customData))
                    return SlotReadResult<T>.Corrupt("Malformed custom binary payload.");

                string expectedTypeHint = effectiveType.FullName ?? effectiveType.Name;
                if (!StringComparer.Ordinal.Equals(storedTypeHint, expectedTypeHint))
                    return SlotReadResult<T>.TypeMismatch($"Stored custom type '{storedTypeHint}' does not match requested '{expectedTypeHint}'.");

                object customObj = _customSerializer.Deserialize(effectiveType, customData);
                if (customObj == null)
                    return (!targetType.IsValueType || nullableUnderlying != null)
                        ? SlotReadResult<T>.Found(default)
                        : SlotReadResult<T>.TypeMismatch($"Deserialized null cannot be assigned to '{targetType.Name}'.");
                return customObj is T typedCustom
                    ? SlotReadResult<T>.Found(typedCustom)
                    : SlotReadResult<T>.TypeMismatch($"Deserialized type '{customObj.GetType().Name}' does not match '{targetType.Name}'.");
            }

            if (!TryDecodeBuiltIn(tag, payload, out object decoded, out string err))
                return SlotReadResult<T>.Corrupt(err);

            if (effectiveType.IsEnum)
            {
                try { return SlotReadResult<T>.Found((T)Enum.ToObject(effectiveType, Convert.ChangeType(decoded, Enum.GetUnderlyingType(effectiveType)))); }
                catch (Exception ex) { return SlotReadResult<T>.TypeMismatch($"Cannot convert '{decoded?.GetType().Name}' to enum '{effectiveType.Name}'.", ex); }
            }

            if (decoded is T typed) return SlotReadResult<T>.Found(typed);
            if (effectiveType == typeof(object)) return SlotReadResult<T>.Found((T)decoded);
            return SlotReadResult<T>.TypeMismatch($"Stored value type '{decoded?.GetType().Name}' does not match requested '{targetType.Name}'.");
        }

        private static bool TryDecodeBuiltIn(BinaryValueTag tag, ReadOnlySpan<byte> p, out object value, out string err)
        {
            value = null; err = null;
            switch (tag)
            {
                case BinaryValueTag.Bool: value = p[0] == 1; return true;
                case BinaryValueTag.Byte: value = p[0]; return true;
                case BinaryValueTag.SByte: value = unchecked((sbyte)p[0]); return true;
                case BinaryValueTag.Int16: value = BinaryPrimitives.ReadInt16LittleEndian(p); return true;
                case BinaryValueTag.UInt16: value = BinaryPrimitives.ReadUInt16LittleEndian(p); return true;
                case BinaryValueTag.Int32: value = BinaryPrimitives.ReadInt32LittleEndian(p); return true;
                case BinaryValueTag.UInt32: value = BinaryPrimitives.ReadUInt32LittleEndian(p); return true;
                case BinaryValueTag.Int64: value = BinaryPrimitives.ReadInt64LittleEndian(p); return true;
                case BinaryValueTag.UInt64: value = BinaryPrimitives.ReadUInt64LittleEndian(p); return true;
                case BinaryValueTag.Single: value = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(p)); return true;
                case BinaryValueTag.Double: value = BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(p)); return true;
                case BinaryValueTag.Decimal:
                    value = new decimal(new[] { BinaryPrimitives.ReadInt32LittleEndian(p.Slice(0, 4)), BinaryPrimitives.ReadInt32LittleEndian(p.Slice(4, 4)),
                        BinaryPrimitives.ReadInt32LittleEndian(p.Slice(8, 4)), BinaryPrimitives.ReadInt32LittleEndian(p.Slice(12, 4)) });
                    return true;
                case BinaryValueTag.String: value = StrictUtf8.GetString(p); return true;
                case BinaryValueTag.Bytes: value = p.ToArray(); return true;
                case BinaryValueTag.DateTimeUtc: value = new DateTime(BinaryPrimitives.ReadInt64LittleEndian(p), DateTimeKind.Utc); return true;
                case BinaryValueTag.Guid: value = new Guid(p); return true;
                case BinaryValueTag.Int32Array: return TryDecodePrimitiveArray(p, 4, (s, o) => BinaryPrimitives.ReadInt32LittleEndian(s.Slice(o, 4)), out value, out err);
                case BinaryValueTag.Int64Array: return TryDecodePrimitiveArray(p, 8, (s, o) => BinaryPrimitives.ReadInt64LittleEndian(s.Slice(o, 8)), out value, out err);
                case BinaryValueTag.SingleArray: return TryDecodePrimitiveArray(p, 4, (s, o) => BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(s.Slice(o, 4))), out value, out err);
                case BinaryValueTag.StringArray: return TryDecodeStringArray(p, out value, out err);
                case BinaryValueTag.StringMap: return TryDecodeMap<string>(p, TryReadNullableString, out value, out err);
                case BinaryValueTag.StringIntMap: return TryDecodeMap<int>(p, TryReadInt32, out value, out err);
                case BinaryValueTag.StringLongMap: return TryDecodeMap<long>(p, TryReadInt64, out value, out err);
                default: err = $"Unsupported binary tag {(byte)tag}."; return false;
            }
        }

        private static byte[] EncodeTransactionMetadata(SlotTransactionMetadata meta)
        {
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, StrictUtf8, leaveOpen: true))
            {
                w.Write(meta.MarkerSchemaVersion); WriteNullableString(w, meta.SlotId); w.Write(meta.LegacySlotIndex);
                WriteNullableString(w, meta.TransactionId); w.Write(meta.SlotTransactionSequence);
                WriteNullableString(w, meta.BaseLiveSha256); w.Write(meta.SaveSchemaVersion); WriteNullableString(w, meta.MetadataTag);
            }
            return ms.ToArray();
        }

        private static bool TryDecodeTransactionMetadata(ReadOnlySpan<byte> payload, out SlotTransactionMetadata meta)
        {
            meta = null;
            try
            {
                int c = 0;
                if (!TryReadInt32(payload, ref c, out int markerVer) || !TryReadNullableString(payload, ref c, out string slotId) ||
                    !TryReadInt32(payload, ref c, out int legacySlot) || !TryReadNullableString(payload, ref c, out string txId) ||
                    !TryReadInt64(payload, ref c, out long seq) || !TryReadNullableString(payload, ref c, out string baseSha) ||
                    !TryReadInt32(payload, ref c, out int saveSchema) || !TryReadNullableString(payload, ref c, out string tag) || c != payload.Length)
                    return false;
                meta = new SlotTransactionMetadata
                {
                    MarkerSchemaVersion = markerVer, SlotId = slotId, LegacySlotIndex = legacySlot, TransactionId = txId,
                    SlotTransactionSequence = seq, BaseLiveSha256 = baseSha, SaveSchemaVersion = saveSchema, MetadataTag = tag
                };
                return true;
            }
            catch { return false; }
        }

        private static void EnsureCountInRange(int count, string kind)
        {
            if (count < 0 || count > MaxEntryCount)
                throw new InvalidDataException($"Binary slot {kind} count {count} exceeds maximum {MaxEntryCount}.");
        }

        private static byte[] EncodePrimitiveArray<TItem>(TItem[] items, int itemSize, Action<byte[], int, TItem> writeItem)
        {
            EnsureCountInRange(items.Length, typeof(TItem).Name + "[]");
            var buf = new byte[4 + items.Length * itemSize];
            BinaryPrimitives.WriteInt32LittleEndian(buf, items.Length);
            for (int i = 0; i < items.Length; i++) writeItem(buf, 4 + i * itemSize, items[i]);
            return buf;
        }

        private static bool TryDecodePrimitiveArray<TItem>(ReadOnlySpan<byte> payload, int itemSize, SpanItemReader<TItem> readItem, out object value, out string err)
        {
            value = null;
            if (!ValidateFixedArray(payload, itemSize, out err)) return false;
            int count = BinaryPrimitives.ReadInt32LittleEndian(payload);
            var arr = new TItem[count];
            for (int i = 0; i < count; i++) arr[i] = readItem(payload, 4 + i * itemSize);
            value = arr;
            return true;
        }

        private static byte[] EncodeStringArray(string[] items)
        {
            EnsureCountInRange(items.Length, "string[]");
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, StrictUtf8, leaveOpen: true))
            {
                w.Write(items.Length);
                for (int i = 0; i < items.Length; i++) WriteNullableString(w, items[i]);
            }
            return ms.ToArray();
        }

        private static bool TryDecodeStringArray(ReadOnlySpan<byte> payload, out object value, out string err)
        {
            value = null; err = null;
            int c = 0;
            if (!TryReadInt32(payload, ref c, out int count) || count < 0 || count > MaxEntryCount) return Fail("Invalid string[] count.", out err);
            var arr = new string[count];
            for (int i = 0; i < count; i++) if (!TryReadNullableString(payload, ref c, out arr[i])) return Fail("Truncated string[] element.", out err);
            if (c != payload.Length) return Fail("Trailing bytes in string[].", out err);
            value = arr;
            return true;
        }

        private static byte[] EncodeMap<TVal>(Dictionary<string, TVal> map, Action<BinaryWriter, TVal> writeValue)
        {
            EnsureCountInRange(map.Count, "map");
            var keys = new List<string>(map.Keys);
            keys.Sort(StringComparer.Ordinal);
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, StrictUtf8, leaveOpen: true))
            {
                w.Write(keys.Count);
                for (int i = 0; i < keys.Count; i++)
                {
                    if (keys[i] == null) throw new InvalidDataException("Binary slot map key cannot be null.");
                    WriteNullableString(w, keys[i]);
                    writeValue(w, map[keys[i]]);
                }
            }
            return ms.ToArray();
        }

        private static bool TryDecodeMap<TVal>(ReadOnlySpan<byte> payload, SpanValueReader<TVal> readValue, out object value, out string err)
        {
            value = null; err = null;
            int c = 0;
            if (!TryReadInt32(payload, ref c, out int count) || count < 0 || count > MaxEntryCount) return Fail("Invalid map count.", out err);
            var dict = new Dictionary<string, TVal>(count, StringComparer.Ordinal);
            for (int i = 0; i < count; i++)
            {
                if (!TryReadNullableString(payload, ref c, out string k) || k == null || !readValue(payload, ref c, out TVal v))
                    return Fail("Malformed map entry.", out err);
                dict[k] = v;
            }
            if (c != payload.Length) return Fail("Trailing bytes in map.", out err);
            value = dict;
            return true;
        }

        private static byte[] EncodeCustomPayload(string typeHint, byte[] raw)
        {
            byte[] hintBytes = StrictUtf8.GetBytes(typeHint ?? string.Empty);
            if (hintBytes.Length > MaxKeyUtf8Bytes) throw new InvalidDataException($"Custom type hint length {hintBytes.Length} exceeds maximum {MaxKeyUtf8Bytes}.");
            var buf = new byte[8 + hintBytes.Length + raw.Length];
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0, 4), hintBytes.Length);
            Buffer.BlockCopy(hintBytes, 0, buf, 4, hintBytes.Length);
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(4 + hintBytes.Length, 4), raw.Length);
            Buffer.BlockCopy(raw, 0, buf, 8 + hintBytes.Length, raw.Length);
            return buf;
        }

        private static bool TrySplitCustomPayload(ReadOnlySpan<byte> payload, out string typeHint, out ReadOnlySpan<byte> data)
        {
            typeHint = null; data = default;
            if (payload.Length < 8) return false;
            int hintLen = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(0, 4));
            if (hintLen < 0 || hintLen > MaxKeyUtf8Bytes || 8L + hintLen > payload.Length) return false;
            try { typeHint = hintLen == 0 ? string.Empty : StrictUtf8.GetString(payload.Slice(4, hintLen)); }
            catch { return false; }
            int dataLen = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(4 + hintLen, 4));
            if (dataLen < 0 || 8L + hintLen + dataLen != payload.Length) return false;
            data = payload.Slice(8 + hintLen, dataLen);
            return true;
        }

        private static void WriteNullableString(BinaryWriter w, string value)
        {
            if (value == null) { w.Write(-1); return; }
            byte[] bytes = StrictUtf8.GetBytes(value);
            w.Write(bytes.Length);
            if (bytes.Length > 0) w.Write(bytes);
        }

        private static bool TryReadNullableString(ReadOnlySpan<byte> span, ref int c, out string value)
        {
            value = null;
            if (!TryReadInt32(span, ref c, out int len)) return false;
            if (len == -1) return true;
            if (len < 0 || len > span.Length - c) return false;
            value = len == 0 ? string.Empty : StrictUtf8.GetString(span.Slice(c, len));
            c += len;
            return true;
        }

        private static bool TryReadInt32(ReadOnlySpan<byte> span, ref int c, out int value)
        {
            value = 0;
            if (span.Length - c < 4) return false;
            value = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(c, 4));
            c += 4;
            return true;
        }

        private static bool TryReadInt64(ReadOnlySpan<byte> span, ref int c, out long value)
        {
            value = 0;
            if (span.Length - c < 8) return false;
            value = BinaryPrimitives.ReadInt64LittleEndian(span.Slice(c, 8));
            c += 8;
            return true;
        }

        private static uint[] BuildCrc32Table()
        {
            var table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int bit = 0; bit < 8; bit++) c = (c & 1) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
                table[i] = c;
            }
            return table;
        }

        private static uint ComputeCrc32(ReadOnlySpan<byte> data)
        {
            uint crc = 0xFFFFFFFFu;
            for (int i = 0; i < data.Length; i++) crc = Crc32Table[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
            return ~crc;
        }

        private enum BinaryValueTag : byte
        {
            Null = 0, Bool = 1, Byte = 2, SByte = 3, Int16 = 4, UInt16 = 5, Int32 = 6, UInt32 = 7,
            Int64 = 8, UInt64 = 9, Single = 10, Double = 11, Decimal = 12, String = 13, Bytes = 14,
            DateTimeUtc = 15, Guid = 16, Int32Array = 17, Int64Array = 18, SingleArray = 19,
            StringArray = 20, StringMap = 21, StringIntMap = 22, StringLongMap = 23, Custom = 24
        }

        private readonly struct RawBinaryEntry
        {
            public readonly BinaryValueTag Tag;
            public readonly int ValueOffset, ValueLength;
            public RawBinaryEntry(BinaryValueTag tag, int valueOffset, int valueLength) { Tag = tag; ValueOffset = valueOffset; ValueLength = valueLength; }
        }

        private readonly struct EncodedEntry
        {
            public readonly BinaryValueTag Tag;
            public readonly ArraySegment<byte> Payload;
            public EncodedEntry(BinaryValueTag tag, ArraySegment<byte> payload) { Tag = tag; Payload = payload; }
        }
    }
}
