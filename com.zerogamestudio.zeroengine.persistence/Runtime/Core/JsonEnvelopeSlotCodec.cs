using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace ZeroEngine.Persistence.Core
{
    public delegate object JsonEnvelopeKeyDecoder(byte[] singleKeyEnvelopeUtf8, string key, Type targetType);
    public delegate byte[] JsonEnvelopeDeltaEncoder(IReadOnlyDictionary<string, object> upserts, int schemaVersion, SlotTransactionMetadata transactionMetadata);
    public delegate SlotTransactionMetadata JsonEnvelopeMarkerDecoder(byte[] singleKeyEnvelopeUtf8, string markerKey);

    /// <summary>
    /// Format-agnostic UTF-8 JSON object-envelope <see cref="ISlotCodec"/> providing pure-managed top-level
    /// key indexing, zero-copy passthrough of untouched entries, escaped-key unescaping, NUL-padding
    /// rejection, strict metadata validation, and truncated future-schema prefix detection.
    /// </summary>
    public sealed class JsonEnvelopeSlotCodec : ISlotCodec
    {
        public const string DefaultFormatId = "json-envelope-v1";
        public const string DefaultSchemaVersionKey = "__SLOT_SCHEMA_VERSION__";
        public const string DefaultTransactionMarkerKey = "__SLOT_TXN__";

        private const int MaxJsonNestingDepth = 128;

        private static long _nextCacheInstanceId;
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private static readonly byte[] EnvelopeStart = { (byte)'{' }, EnvelopeEnd = { (byte)'}' }, EntrySeparator = { (byte)',' };

        private readonly long _cacheInstanceId;
        private readonly string _formatId, _schemaVersionKey, _transactionMarkerKey;
        private readonly int _maxSupportedSchemaVersion;
        private readonly JsonEnvelopeKeyDecoder _keyDecoder;
        private readonly JsonEnvelopeDeltaEncoder _deltaEncoder;
        private readonly JsonEnvelopeMarkerDecoder _markerDecoder;

        public JsonEnvelopeSlotCodec(
            JsonEnvelopeKeyDecoder keyDecoder,
            JsonEnvelopeDeltaEncoder deltaEncoder,
            JsonEnvelopeMarkerDecoder markerDecoder = null,
            string formatId = DefaultFormatId,
            int maxSupportedSchemaVersion = 1,
            string schemaVersionKey = DefaultSchemaVersionKey,
            string transactionMarkerKey = DefaultTransactionMarkerKey)
        {
            if (maxSupportedSchemaVersion <= 0) throw new ArgumentOutOfRangeException(nameof(maxSupportedSchemaVersion));
            _cacheInstanceId = System.Threading.Interlocked.Increment(ref _nextCacheInstanceId);
            _keyDecoder = keyDecoder;
            _deltaEncoder = deltaEncoder ?? throw new ArgumentNullException(nameof(deltaEncoder));
            _markerDecoder = markerDecoder;
            _formatId = string.IsNullOrWhiteSpace(formatId) ? DefaultFormatId : formatId;
            _maxSupportedSchemaVersion = maxSupportedSchemaVersion;
            _schemaVersionKey = string.IsNullOrEmpty(schemaVersionKey) ? DefaultSchemaVersionKey : schemaVersionKey;
            _transactionMarkerKey = string.IsNullOrEmpty(transactionMarkerKey) ? DefaultTransactionMarkerKey : transactionMarkerKey;
        }

        public string FormatId => _formatId;
        public int MaxSupportedSchemaVersion => _maxSupportedSchemaVersion;
        public string SchemaVersionKey => _schemaVersionKey;
        public string TransactionMarkerKey => _transactionMarkerKey;

        public bool CanDecode(ReadOnlySpan<byte> header)
        {
            int i = header.Length >= 3 && header[0] == 0xEF && header[1] == 0xBB && header[2] == 0xBF ? 3 : 0;
            while (i < header.Length && IsWhitespace(header[i])) i++;
            return i < header.Length && header[i] == (byte)'{';
        }

        public SlotProbeResult Probe(SlotImage image) =>
            image == null ? new SlotProbeResult(SlotReadStatus.Missing, _formatId)
            : image.IsEmpty ? new SlotProbeResult(SlotReadStatus.Corrupt, _formatId, error: "JSON slot file is empty (0 bytes).")
            : GetParsed(image).ToProbe(_formatId);

        public SlotValidationResult Validate(SlotImage candidate) =>
            candidate == null || candidate.IsEmpty
                ? SlotValidationResult.Invalid(_formatId, "JSON envelope slot candidate is empty.")
                : GetParsed(candidate).ToValidation(_formatId);

        public SlotReadResult<bool> KeyExists(SlotImage image, string key)
        {
            if (string.IsNullOrEmpty(key)) throw new ArgumentException("Key is required.", nameof(key));
            if (!TryGetValidParsed(image, out var parsed, out SlotReadResult<bool> failure)) return failure;
            return SlotReadResult<bool>.Found(!IsReservedKey(key) && parsed.Entries.ContainsKey(key));
        }

        public SlotReadResult<string[]> GetKeys(SlotImage image)
        {
            if (!TryGetValidParsed(image, out var parsed, out SlotReadResult<string[]> failure)) return failure;
            var keys = new List<string>(parsed.Entries.Count);
            foreach (string key in parsed.Entries.Keys)
                if (!IsReservedKey(key)) keys.Add(key);
            keys.Sort(StringComparer.Ordinal);
            return SlotReadResult<string[]>.Found(keys.ToArray());
        }

        public bool TryGetSingleKeyEnvelope(
            SlotImage image,
            string key,
            out byte[] singleKeyEnvelope,
            out SlotReadStatus failureStatus,
            out string error,
            out Exception cause)
        {
            if (string.IsNullOrEmpty(key)) throw new ArgumentException("Key is required.", nameof(key));
            singleKeyEnvelope = null; error = null; cause = null;

            if (image == null) { failureStatus = SlotReadStatus.Missing; return false; }
            if (image.IsEmpty) { failureStatus = SlotReadStatus.Corrupt; error = "JSON slot file is empty (0 bytes)."; return false; }

            var parsed = GetParsed(image);
            if (parsed.Status != SlotReadStatus.Found)
            {
                failureStatus = parsed.Status; error = parsed.Error; cause = parsed.Cause;
                return false;
            }
            if (IsReservedKey(key) || !parsed.Entries.TryGetValue(key, out EntrySlice slice))
            {
                failureStatus = SlotReadStatus.Missing;
                return false;
            }

            singleKeyEnvelope = WrapSingleEntry(image.Span.Slice(slice.Offset, slice.Length));
            failureStatus = SlotReadStatus.Found;
            return true;
        }

        public SlotReadResult<T> Read<T>(SlotImage image, string key)
        {
            if (_keyDecoder == null)
                throw new InvalidOperationException("No keyDecoder delegate was configured; use TryGetSingleKeyEnvelope for direct typed reads.");
            if (!TryGetSingleKeyEnvelope(image, key, out byte[] singleKeyEnvelope, out SlotReadStatus status, out string err, out Exception cause))
                return SlotReadResult<T>.FromFailure(status, err, cause);

            try
            {
                object decoded = _keyDecoder(singleKeyEnvelope, key, typeof(T));
                if (decoded == null)
                    return (!typeof(T).IsValueType || Nullable.GetUnderlyingType(typeof(T)) != null)
                        ? SlotReadResult<T>.Found(default)
                        : SlotReadResult<T>.TypeMismatch($"Decoded null cannot be assigned to '{typeof(T).Name}'.");
                return decoded is T typed
                    ? SlotReadResult<T>.Found(typed)
                    : SlotReadResult<T>.TypeMismatch($"Decoded value type '{decoded.GetType().Name}' does not match '{typeof(T).Name}'.");
            }
            catch (InvalidCastException ex) { return SlotReadResult<T>.TypeMismatch($"Type mismatch reading key '{key}': {ex.Message}", ex); }
            catch (Exception ex) { return SlotReadResult<T>.Corrupt($"Failed to decode key '{key}': {ex.Message}", ex); }
        }

        public void Encode(SlotImage baseImage, FrozenSlotChangeSet changes, Stream output)
        {
            if (changes == null) throw new ArgumentNullException(nameof(changes));
            if (output == null) throw new ArgumentNullException(nameof(output));

            foreach (var kv in changes.InternalUpserts)
                if (IsReservedKey(kv.Key)) throw new ArgumentException($"Key '{kv.Key}' is reserved by JsonEnvelopeSlotCodec.", nameof(changes));
            if (changes.IsDeleted(_schemaVersionKey) || changes.IsDeleted(_transactionMarkerKey))
                throw new ArgumentException("Reserved metadata keys cannot be deleted.", nameof(changes));

            var merged = new Dictionary<string, ArraySegment<byte>>(StringComparer.Ordinal);
            if (baseImage != null && !changes.ClearExistingEntries)
            {
                if (baseImage.IsEmpty) throw new InvalidDataException("Cannot encode partial JSON update over an empty (0-byte) corrupt slot.");
                var parsedBase = GetParsed(baseImage);
                if (parsedBase.Status != SlotReadStatus.Found)
                    throw new InvalidDataException($"Cannot encode partial JSON update over unreadable base image ({parsedBase.Status}): {parsedBase.Error}");

                byte[] baseBuffer = baseImage.UnsafeBuffer;
                foreach (var kv in parsedBase.Entries)
                {
                    if (changes.IsDeleted(kv.Key) || changes.InternalUpserts.ContainsKey(kv.Key) || IsReservedKey(kv.Key)) continue;
                    merged[kv.Key] = new ArraySegment<byte>(baseBuffer, kv.Value.Offset, kv.Value.Length);
                }
            }

            SlotTransactionMetadata normalizedMeta = changes.InternalTransactionMetadata?.Copy();
            if (normalizedMeta != null)
            {
                if (normalizedMeta.SaveSchemaVersion <= 0) normalizedMeta.SaveSchemaVersion = changes.SchemaVersion;
                else if (normalizedMeta.SaveSchemaVersion != changes.SchemaVersion)
                    throw new ArgumentException($"TransactionMetadata.SaveSchemaVersion ({normalizedMeta.SaveSchemaVersion}) must match FrozenSlotChangeSet.SchemaVersion ({changes.SchemaVersion}).", nameof(changes));
            }

            byte[] deltaBytes = _deltaEncoder(changes.Upserts, changes.SchemaVersion, normalizedMeta?.Copy())
                                ?? throw new InvalidDataException("Delta encoder returned null.");
            if (!TryIndexCompleteEnvelope(deltaBytes, out Dictionary<string, EntrySlice> deltaEntries, out string deltaErr))
                throw new InvalidDataException($"Delta encoder emitted malformed JSON envelope: {deltaErr}");

            foreach (string updatedKey in changes.InternalUpserts.Keys)
                if (!deltaEntries.ContainsKey(updatedKey))
                    throw new InvalidDataException($"Delta encoder omitted updated key '{updatedKey}'.");
            foreach (string emittedKey in deltaEntries.Keys)
                if (!changes.InternalUpserts.ContainsKey(emittedKey) && !IsReservedKey(emittedKey))
                    throw new InvalidDataException($"Delta encoder emitted undeclared key '{emittedKey}'.");
            if (!deltaEntries.TryGetValue(_schemaVersionKey, out EntrySlice deltaSchemaSlice) ||
                !TryReadSchemaIntFromEntry(deltaBytes.AsSpan(deltaSchemaSlice.Offset, deltaSchemaSlice.Length), completeEnvelope: true, out int encodedSchema, out bool schemaOverflow) ||
                schemaOverflow || encodedSchema != changes.SchemaVersion)
                throw new InvalidDataException($"Delta encoder omitted or emitted invalid schema key '{_schemaVersionKey}'.");
            if (normalizedMeta == null)
            {
                if (deltaEntries.ContainsKey(_transactionMarkerKey))
                    throw new InvalidDataException($"Delta encoder emitted unexpected transaction marker '{_transactionMarkerKey}'.");
            }
            else
            {
                if (!deltaEntries.TryGetValue(_transactionMarkerKey, out EntrySlice deltaMarkerSlice))
                    throw new InvalidDataException($"Delta encoder omitted required transaction marker '{_transactionMarkerKey}'.");
                ValidateEncodedTransactionMarker(deltaBytes.AsSpan(deltaMarkerSlice.Offset, deltaMarkerSlice.Length), normalizedMeta);
            }

            foreach (var kv in deltaEntries)
                merged[kv.Key] = new ArraySegment<byte>(deltaBytes, kv.Value.Offset, kv.Value.Length);

            var sortedKeys = new List<string>(merged.Keys);
            sortedKeys.Sort(StringComparer.Ordinal);
            output.Write(EnvelopeStart, 0, 1);
            for (int i = 0; i < sortedKeys.Count; i++)
            {
                if (i > 0) output.Write(EntrySeparator, 0, 1);
                ArraySegment<byte> seg = merged[sortedKeys[i]];
                output.Write(seg.Array, seg.Offset, seg.Count);
            }
            output.Write(EnvelopeEnd, 0, 1);
        }

        private bool IsReservedKey(string key) =>
            StringComparer.Ordinal.Equals(key, _schemaVersionKey) || StringComparer.Ordinal.Equals(key, _transactionMarkerKey);

        private bool TryGetValidParsed<T>(SlotImage image, out ParsedSlotIndex<EntrySlice> parsed, out SlotReadResult<T> failure)
        {
            if (image == null) { parsed = null; failure = SlotReadResult<T>.Missing(); return false; }
            if (image.IsEmpty) { parsed = null; failure = SlotReadResult<T>.Corrupt("JSON slot file is empty (0 bytes)."); return false; }
            parsed = GetParsed(image);
            if (parsed.Status == SlotReadStatus.Found) { failure = default; return true; }
            failure = SlotReadResult<T>.FromFailure(parsed.Status, parsed.Error, parsed.Cause);
            return false;
        }

        private ParsedSlotIndex<EntrySlice> GetParsed(SlotImage image) =>
            image.GetOrAddParsedIndex($"{_formatId}:{_maxSupportedSchemaVersion}:{_schemaVersionKey}:{_transactionMarkerKey}:{_cacheInstanceId}",
                bytes => ParseImage(bytes.Span));

        private void ValidateEncodedTransactionMarker(ReadOnlySpan<byte> rawMarkerEntry, SlotTransactionMetadata expected)
        {
            if (!TryUnwrapMarkerObject(rawMarkerEntry, out ReadOnlySpan<byte> markerObj, out var markerProps, out string unwrapErr))
                throw new InvalidDataException($"Delta encoder emitted malformed transaction marker: {unwrapErr}");
            if (TryGetDirectPropValue(markerObj, markerProps, "SaveSchemaVersion", out var rawSchemaSpan) &&
                (!TryParseExactInt(rawSchemaSpan, out int rawSchema, out bool rawOv) || rawOv || rawSchema <= 0 || rawSchema != expected.SaveSchemaVersion))
                throw new InvalidDataException("Delta encoder emitted transaction marker with invalid or mismatched SaveSchemaVersion.");

            SlotTransactionMetadata decoded;
            if (_markerDecoder != null)
            {
                try { decoded = _markerDecoder(WrapSingleEntry(rawMarkerEntry), _transactionMarkerKey); }
                catch (Exception ex) { throw new InvalidDataException($"Delta encoder emitted unreadable transaction marker: {ex.Message}", ex); }
            }
            else if (!TryParseMarkerFields(markerObj, markerProps, out decoded, out _, out bool overflowSchema, out string parseErr) || overflowSchema)
            {
                throw new InvalidDataException($"Delta encoder emitted malformed transaction marker: {parseErr ?? "schema overflow"}");
            }

            if (decoded == null ||
                decoded.SlotTransactionSequence != expected.SlotTransactionSequence ||
                decoded.SaveSchemaVersion != expected.SaveSchemaVersion ||
                (!string.IsNullOrEmpty(expected.TransactionId) && !StringComparer.Ordinal.Equals(decoded.TransactionId, expected.TransactionId)) ||
                (!string.IsNullOrEmpty(expected.SlotId) && !StringComparer.Ordinal.Equals(decoded.SlotId, expected.SlotId)) ||
                (!string.IsNullOrEmpty(expected.BaseLiveSha256) && !VerifiedFileIO.DigestEquals(decoded.BaseLiveSha256, expected.BaseLiveSha256)))
            {
                throw new InvalidDataException("Delta encoder emitted transaction marker that disagrees with transaction identity.");
            }
        }

        private ParsedSlotIndex<EntrySlice> ParseImage(ReadOnlySpan<byte> rawSpan)
        {
            if (rawSpan.Length == 0) return ParsedSlotIndex<EntrySlice>.Corrupt("Truncated zero-byte JSON slot file.");
            int effectiveLength = rawSpan.Length;
            while (effectiveLength > 0 && rawSpan[effectiveLength - 1] == 0) effectiveLength--;
            bool hasTrailingNulls = effectiveLength < rawSpan.Length;
            if (effectiveLength == 0) return ParsedSlotIndex<EntrySlice>.Corrupt("Zero-filled JSON slot file.");

            ReadOnlySpan<byte> trimmed = rawSpan.Slice(0, effectiveLength);
            Dictionary<string, EntrySlice> entries = null;
            string error = null;
            List<EntrySlice> schemaSlices = null, markerSlices = null;
            bool complete = !hasTrailingNulls && ScanEnvelope(trimmed, allowTruncatedPrefix: false, out entries, out error);
            if (!complete)
            {
                schemaSlices = new List<EntrySlice>(); markerSlices = new List<EntrySlice>();
                if (ScanEnvelope(trimmed, allowTruncatedPrefix: true, out Dictionary<string, EntrySlice> prefixEntries, out _, _schemaVersionKey, _transactionMarkerKey, schemaSlices, markerSlices) &&
                    TryInspectMetadata(trimmed, prefixEntries, completeEnvelope: false, schemaSlices, markerSlices, out _, out _, out var prefixFailure) &&
                    prefixFailure.Status == SlotReadStatus.UnsupportedFutureSchema)
                    return prefixFailure;

                return ParsedSlotIndex<EntrySlice>.Corrupt(hasTrailingNulls
                    ? "JSON slot file contains trailing NUL bytes (corrupt/truncated)."
                    : (error ?? "Malformed or truncated JSON slot envelope."));
            }

            if (TryInspectMetadata(trimmed, entries, completeEnvelope: true, null, null, out int schemaVersion, out SlotTransactionMetadata txMeta, out var failure))
                return failure;
            return ParsedSlotIndex<EntrySlice>.Valid(schemaVersion, entries, txMeta);
        }

        private bool TryInspectMetadata(
            ReadOnlySpan<byte> bytes,
            Dictionary<string, EntrySlice> entries,
            bool completeEnvelope,
            List<EntrySlice> allSchemaSlices,
            List<EntrySlice> allMarkerSlices,
            out int schemaVersion,
            out SlotTransactionMetadata txMeta,
            out ParsedSlotIndex<EntrySlice> failure)
        {
            schemaVersion = 1; txMeta = null; failure = null;

            // Pass 1 (C5 future-schema dominance): inspect ALL observed schema and marker slices FIRST
            // so a future version in ANY occurrence (including alongside a duplicate, truncated, or 0/corrupt
            // explicit schema key) ALWAYS returns UnsupportedFutureSchema and can never be masked into Corrupt/Rollback.
            if (TryDetectFutureSchemaAcrossAllSlices(bytes, entries, completeEnvelope, allSchemaSlices, allMarkerSlices, out failure))
                return true;
            if (!completeEnvelope) return false;

            bool hasExplicitSchema = entries.TryGetValue(_schemaVersionKey, out EntrySlice schemaSlice);
            if (hasExplicitSchema)
            {
                if (!TryReadSchemaIntFromEntry(bytes.Slice(schemaSlice.Offset, schemaSlice.Length), completeEnvelope: true, out int parsedSchema, out bool overflow))
                { failure = ParsedSlotIndex<EntrySlice>.Corrupt($"Schema metadata key '{_schemaVersionKey}' is malformed."); return true; }
                if (overflow || parsedSchema > _maxSupportedSchemaVersion)
                { int reported = overflow ? int.MaxValue : parsedSchema; failure = ParsedSlotIndex<EntrySlice>.FutureSchema(reported, $"Slot schema version {reported} exceeds supported version {_maxSupportedSchemaVersion}."); return true; }
                if (parsedSchema <= 0)
                { failure = ParsedSlotIndex<EntrySlice>.Corrupt($"Schema version {parsedSchema} must be positive."); return true; }
                schemaVersion = parsedSchema;
            }

            if (entries.TryGetValue(_transactionMarkerKey, out EntrySlice markerSlice))
            {
                ReadOnlySpan<byte> rawMarker = bytes.Slice(markerSlice.Offset, markerSlice.Length);
                if (!TryUnwrapMarkerObject(rawMarker, out ReadOnlySpan<byte> markerObj, out var markerProps, out string unwrapErr))
                { failure = ParsedSlotIndex<EntrySlice>.Corrupt($"Transaction marker '{_transactionMarkerKey}' is malformed: {unwrapErr}"); return true; }

                bool rawHasMarkerSchema = TryGetDirectPropValue(markerObj, markerProps, "SaveSchemaVersion", out var rawSchemaSpan);
                int rawMarkerSchema = 0;
                if (rawHasMarkerSchema)
                {
                    if (!TryParseExactInt(rawSchemaSpan, out rawMarkerSchema, out bool rawSchemaOv))
                    { failure = ParsedSlotIndex<EntrySlice>.Corrupt("Malformed SaveSchemaVersion in transaction marker."); return true; }
                    if (rawSchemaOv || rawMarkerSchema > _maxSupportedSchemaVersion)
                    { int reported = rawSchemaOv ? int.MaxValue : rawMarkerSchema; failure = ParsedSlotIndex<EntrySlice>.FutureSchema(reported, $"Transaction marker schema version {reported} exceeds supported version {_maxSupportedSchemaVersion}."); return true; }
                    if (rawMarkerSchema <= 0)
                    { failure = ParsedSlotIndex<EntrySlice>.Corrupt($"Transaction marker SaveSchemaVersion ({rawMarkerSchema}) must be positive."); return true; }
                    if (hasExplicitSchema && rawMarkerSchema != schemaVersion)
                    { failure = ParsedSlotIndex<EntrySlice>.Corrupt($"Schema key ({schemaVersion}) disagrees with transaction marker schema ({rawMarkerSchema})."); return true; }
                }

                if (_markerDecoder != null)
                {
                    try { txMeta = _markerDecoder(WrapSingleEntry(rawMarker), _transactionMarkerKey); }
                    catch (Exception ex) { failure = ParsedSlotIndex<EntrySlice>.Corrupt($"Transaction marker '{_transactionMarkerKey}' could not be decoded: {ex.Message}", ex); return true; }
                    if (txMeta == null) { failure = ParsedSlotIndex<EntrySlice>.Corrupt($"Transaction marker '{_transactionMarkerKey}' decoded to null."); return true; }
                    if (rawHasMarkerSchema && txMeta.SaveSchemaVersion != rawMarkerSchema)
                    { failure = ParsedSlotIndex<EntrySlice>.Corrupt($"Decoded transaction marker schema ({txMeta.SaveSchemaVersion}) disagrees with JSON marker schema ({rawMarkerSchema})."); return true; }
                }
                else if (!TryParseMarkerFields(markerObj, markerProps, out txMeta, out _, out _, out string structuredErr))
                { failure = ParsedSlotIndex<EntrySlice>.Corrupt($"Transaction marker '{_transactionMarkerKey}' is malformed: {structuredErr}"); return true; }

                if (txMeta.SaveSchemaVersion > _maxSupportedSchemaVersion)
                { failure = ParsedSlotIndex<EntrySlice>.FutureSchema(txMeta.SaveSchemaVersion, $"Transaction marker schema version {txMeta.SaveSchemaVersion} exceeds supported version {_maxSupportedSchemaVersion}."); return true; }
                if (txMeta.SaveSchemaVersion <= 0)
                { failure = ParsedSlotIndex<EntrySlice>.Corrupt($"Transaction marker SaveSchemaVersion ({txMeta.SaveSchemaVersion}) must be positive."); return true; }
                if (hasExplicitSchema)
                {
                    if (txMeta.SaveSchemaVersion != schemaVersion)
                    { failure = ParsedSlotIndex<EntrySlice>.Corrupt($"Schema key ({schemaVersion}) disagrees with transaction marker schema ({txMeta.SaveSchemaVersion})."); return true; }
                }
                else schemaVersion = txMeta.SaveSchemaVersion;
            }
            return false;
        }

        private bool TryDetectFutureSchemaAcrossAllSlices(
            ReadOnlySpan<byte> bytes, Dictionary<string, EntrySlice> entries, bool completeEnvelope,
            List<EntrySlice> allSchemaSlices, List<EntrySlice> allMarkerSlices, out ParsedSlotIndex<EntrySlice> failure)
        {
            failure = null;
            if (allSchemaSlices != null)
            {
                for (int i = 0; i < allSchemaSlices.Count; i++)
                {
                    EntrySlice s = allSchemaSlices[i];
                    if (TryReadSchemaIntFromEntry(bytes.Slice(s.Offset, s.Length), completeEnvelope: false, out int ver, out bool ov) && (ov || ver > _maxSupportedSchemaVersion))
                    { int rep = ov ? int.MaxValue : ver; failure = ParsedSlotIndex<EntrySlice>.FutureSchema(rep, $"Slot schema version {rep} exceeds supported version {_maxSupportedSchemaVersion}."); return true; }
                }
            }
            else if (entries.TryGetValue(_schemaVersionKey, out EntrySlice singleSchema) &&
                     TryReadSchemaIntFromEntry(bytes.Slice(singleSchema.Offset, singleSchema.Length), completeEnvelope: false, out int sVer, out bool sOv) &&
                     (sOv || sVer > _maxSupportedSchemaVersion))
            { int rep = sOv ? int.MaxValue : sVer; failure = ParsedSlotIndex<EntrySlice>.FutureSchema(rep, $"Slot schema version {rep} exceeds supported version {_maxSupportedSchemaVersion}."); return true; }

            if (allMarkerSlices != null)
            {
                for (int i = 0; i < allMarkerSlices.Count; i++)
                {
                    EntrySlice m = allMarkerSlices[i];
                    if (TryReadTruncatedMarkerSchemaVersion(bytes.Slice(m.Offset, m.Length), out int mVer, out bool mOv) && (mOv || mVer > _maxSupportedSchemaVersion))
                    { int rep = mOv ? int.MaxValue : mVer; failure = ParsedSlotIndex<EntrySlice>.FutureSchema(rep, $"Transaction marker schema version {rep} exceeds supported version {_maxSupportedSchemaVersion}."); return true; }
                }
            }
            else if (entries.TryGetValue(_transactionMarkerKey, out EntrySlice singleMarker) &&
                     TryReadTruncatedMarkerSchemaVersion(bytes.Slice(singleMarker.Offset, singleMarker.Length), out int mVer, out bool mOv) &&
                     (mOv || mVer > _maxSupportedSchemaVersion))
            { int rep = mOv ? int.MaxValue : mVer; failure = ParsedSlotIndex<EntrySlice>.FutureSchema(rep, $"Transaction marker schema version {rep} exceeds supported version {_maxSupportedSchemaVersion}."); return true; }

            return false;
        }

        public static bool TryIndexCompleteEnvelope(ReadOnlySpan<byte> bytes, out Dictionary<string, EntrySlice> entries, out string error) =>
            ScanEnvelope(bytes, allowTruncatedPrefix: false, out entries, out error);

        private static bool ScanEnvelope(ReadOnlySpan<byte> bytes, bool allowTruncatedPrefix, out Dictionary<string, EntrySlice> entries, out string error,
            string schemaKey = null, string markerKey = null, List<EntrySlice> schemaSlices = null, List<EntrySlice> markerSlices = null)
        {
            entries = new Dictionary<string, EntrySlice>(StringComparer.Ordinal);
            error = null;
            int cursor = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            SkipWhitespace(bytes, ref cursor);
            if (cursor >= bytes.Length || bytes[cursor++] != (byte)'{') { error = "Expected '{' at start of JSON envelope."; return false; }

            SkipWhitespace(bytes, ref cursor);
            if (cursor < bytes.Length && bytes[cursor] == (byte)'}')
            {
                if (allowTruncatedPrefix) return false;
                cursor++; SkipWhitespace(bytes, ref cursor);
                if (cursor != bytes.Length) { error = "Unexpected trailing bytes after empty JSON envelope."; return false; }
                return true;
            }

            while (cursor < bytes.Length)
            {
                SkipWhitespace(bytes, ref cursor);
                if (allowTruncatedPrefix && (cursor >= bytes.Length || bytes[cursor] == (byte)'}')) break;

                int entryStart = cursor;
                if (!TryReadJsonString(bytes, ref cursor, out string key)) { if (allowTruncatedPrefix) break; error = "Malformed top-level JSON key."; return false; }
                SkipWhitespace(bytes, ref cursor);
                if (cursor >= bytes.Length || bytes[cursor++] != (byte)':') { if (allowTruncatedPrefix) break; error = $"Missing ':' after JSON key '{key}'."; return false; }
                SkipWhitespace(bytes, ref cursor);
                if (!TrySkipJsonValue(bytes, ref cursor, MaxJsonNestingDepth))
                {
                    if (allowTruncatedPrefix)
                    {
                        var truncSlice = new EntrySlice(entryStart, bytes.Length - entryStart);
                        entries[key] = truncSlice;
                        if (schemaSlices != null && StringComparer.Ordinal.Equals(key, schemaKey)) schemaSlices.Add(truncSlice);
                        if (markerSlices != null && StringComparer.Ordinal.Equals(key, markerKey)) markerSlices.Add(truncSlice);
                        break;
                    }
                    error = $"Malformed or truncated JSON value for key '{key}'.";
                    return false;
                }
                if (!allowTruncatedPrefix && entries.ContainsKey(key)) { error = $"Duplicate top-level JSON key '{key}'."; return false; }
                var slice = new EntrySlice(entryStart, cursor - entryStart);
                entries[key] = slice;
                if (schemaSlices != null && StringComparer.Ordinal.Equals(key, schemaKey)) schemaSlices.Add(slice);
                if (markerSlices != null && StringComparer.Ordinal.Equals(key, markerKey)) markerSlices.Add(slice);

                SkipWhitespace(bytes, ref cursor);
                if (cursor >= bytes.Length) { if (allowTruncatedPrefix) break; error = "Unterminated JSON envelope."; return false; }
                byte delim = bytes[cursor++];
                if (delim == (byte)'}')
                {
                    if (allowTruncatedPrefix) break;
                    SkipWhitespace(bytes, ref cursor);
                    if (cursor != bytes.Length) { error = "Unexpected trailing bytes after JSON envelope."; return false; }
                    return true;
                }
                if (delim != (byte)',') { if (allowTruncatedPrefix) break; error = "Expected ',' or '}' between JSON entries."; return false; }
            }

            if (allowTruncatedPrefix) return entries.Count > 0;
            error = "Unexpected end of JSON envelope.";
            return false;
        }

        private static bool TryReadSchemaIntFromEntry(ReadOnlySpan<byte> entrySlice, bool completeEnvelope, out int value, out bool overflow)
        {
            value = 0; overflow = false;
            // Always try strict direct-property parsing FIRST (even on truncated/NUL-padded files whose
            // schema entry itself is already complete) so nested sub-objects can never mask the direct version.
            if (TryExtractEntryValue(entrySlice, out ReadOnlySpan<byte> valSpan) && valSpan.Length > 0)
            {
                if (valSpan[0] == (byte)'{')
                {
                    if (TryIndexCompleteEnvelope(valSpan, out var props, out _))
                        return TryGetDirectPropValue(valSpan, props, "value", out ReadOnlySpan<byte> innerVal) &&
                               TryParseExactInt(innerVal, out value, out overflow);
                    if (!completeEnvelope)
                        return TryFindDirectJsonIntProperty(DecodeUtf8Lossy(valSpan), 0, "value", allowOneValueWrapper: false, out value, out overflow);
                    return false;
                }
                if (TryParseExactInt(valSpan, out value, out overflow)) return true;
                return !completeEnvelope && TryParseLeadingJsonInt(DecodeUtf8Lossy(valSpan), 0, out value, out overflow);
            }
            return false;
        }

        private static bool TryReadTruncatedMarkerSchemaVersion(ReadOnlySpan<byte> rawMarker, out int value, out bool overflow)
        {
            value = 0; overflow = false;
            if (TryUnwrapMarkerObject(rawMarker, out ReadOnlySpan<byte> markerObj, out var markerProps, out _) &&
                TryGetDirectPropValue(markerObj, markerProps, "SaveSchemaVersion", out var sverSpan) &&
                TryParseExactInt(sverSpan, out value, out overflow))
                return true;
            return TryExtractEntryValue(rawMarker, out ReadOnlySpan<byte> valSpan) &&
                   TryFindDirectJsonIntProperty(DecodeUtf8Lossy(valSpan), 0, "SaveSchemaVersion", allowOneValueWrapper: true, out value, out overflow);
        }

        private static bool TryUnwrapMarkerObject(ReadOnlySpan<byte> rawEntry, out ReadOnlySpan<byte> valueObj,
            out Dictionary<string, EntrySlice> topProps, out string error)
        {
            valueObj = default; topProps = null; error = null;
            if (!TryExtractEntryValue(rawEntry, out valueObj) || !TryIndexCompleteEnvelope(valueObj, out topProps, out error))
            {
                error ??= "Malformed transaction marker entry.";
                return false;
            }
            if (topProps.TryGetValue("value", out EntrySlice wrappedSlice))
            {
                foreach (string key in topProps.Keys)
                {
                    if (!StringComparer.Ordinal.Equals(key, "value") && !StringComparer.Ordinal.Equals(key, "__type"))
                    {
                        error = $"Mixed wrapper property 'value' and direct property '{key}' in transaction marker.";
                        return false;
                    }
                }
                if (!TryExtractEntryValue(valueObj.Slice(wrappedSlice.Offset, wrappedSlice.Length), out valueObj) ||
                    !TryIndexCompleteEnvelope(valueObj, out topProps, out error))
                {
                    error ??= "Malformed wrapped transaction marker.";
                    return false;
                }
            }
            return true;
        }

        private static bool TryParseMarkerFields(ReadOnlySpan<byte> valueObj, Dictionary<string, EntrySlice> topProps,
            out SlotTransactionMetadata meta, out bool hasSaveSchemaVersion, out bool schemaOverflow, out string error)
        {
            meta = null; hasSaveSchemaVersion = false; schemaOverflow = false; error = null;
            var parsed = new SlotTransactionMetadata();
            if (TryGetDirectPropValue(valueObj, topProps, "MarkerSchemaVersion", out var mv))
            { if (!TryParseExactInt(mv, out int mVer, out bool mOv) || mOv) { error = "Malformed MarkerSchemaVersion."; return false; } parsed.MarkerSchemaVersion = mVer; }
            if (TryGetDirectPropValue(valueObj, topProps, "SlotId", out var sid))
            { if (!TryParseDirectStringOrNull(sid, out string slotIdStr)) { error = "Malformed SlotId."; return false; } parsed.SlotId = slotIdStr; }
            if (TryGetDirectPropValue(valueObj, topProps, "SlotIndex", out var sidx))
            { if (!TryParseExactInt(sidx, out int slotIdx, out bool siOv) || siOv) { error = "Malformed SlotIndex."; return false; } parsed.LegacySlotIndex = slotIdx; }
            else if (TryGetDirectPropValue(valueObj, topProps, "LegacySlotIndex", out var lsidx))
            { if (!TryParseExactInt(lsidx, out int lslotIdx, out bool lsiOv) || lsiOv) { error = "Malformed LegacySlotIndex."; return false; } parsed.LegacySlotIndex = lslotIdx; }
            if (TryGetDirectPropValue(valueObj, topProps, "TransactionId", out var tid))
            { if (!TryParseDirectStringOrNull(tid, out string txIdStr)) { error = "Malformed TransactionId."; return false; } parsed.TransactionId = txIdStr; }
            if (TryGetDirectPropValue(valueObj, topProps, "SlotTransactionSequence", out var seqSpan))
            { if (!TryParseExactLong(seqSpan, out long seq)) { error = "Malformed SlotTransactionSequence."; return false; } parsed.SlotTransactionSequence = seq; }
            if (TryGetDirectPropValue(valueObj, topProps, "BaseLiveSha256", out var bsha))
            { if (!TryParseDirectStringOrNull(bsha, out string baseShaStr)) { error = "Malformed BaseLiveSha256."; return false; } parsed.BaseLiveSha256 = baseShaStr; }
            if (TryGetDirectPropValue(valueObj, topProps, "SaveSchemaVersion", out var sverSpan))
            { if (!TryParseExactInt(sverSpan, out int sver, out bool svOv)) { error = "Malformed SaveSchemaVersion."; return false; } hasSaveSchemaVersion = true; schemaOverflow = svOv; parsed.SaveSchemaVersion = svOv ? int.MaxValue : sver; }
            if (TryGetDirectPropValue(valueObj, topProps, "MetadataTag", out var tagSpan))
            { if (!TryParseDirectStringOrNull(tagSpan, out string tagStr)) { error = "Malformed MetadataTag."; return false; } parsed.MetadataTag = tagStr; }

            meta = parsed;
            return true;
        }

        private static bool TryExtractEntryValue(ReadOnlySpan<byte> entry, out ReadOnlySpan<byte> valueSpan)
        {
            valueSpan = default;
            int c = 0;
            SkipWhitespace(entry, ref c);
            if (!TryReadJsonString(entry, ref c, out _)) return false;
            SkipWhitespace(entry, ref c);
            if (c >= entry.Length || entry[c++] != (byte)':') return false;
            SkipWhitespace(entry, ref c);
            valueSpan = entry.Slice(c);
            return true;
        }

        private static bool TryGetDirectPropValue(ReadOnlySpan<byte> obj, Dictionary<string, EntrySlice> props, string name, out ReadOnlySpan<byte> valSpan)
        {
            valSpan = default;
            return props.TryGetValue(name, out EntrySlice slice) && TryExtractEntryValue(obj.Slice(slice.Offset, slice.Length), out valSpan);
        }

        private static bool TryParseDirectStringOrNull(ReadOnlySpan<byte> valSpan, out string result)
        {
            result = null;
            int c = 0;
            SkipWhitespace(valSpan, ref c);
            ReadOnlySpan<byte> trimmed = valSpan.Slice(c);
            if (trimmed.Length == 4 && trimmed[0] == 'n' && trimmed[1] == 'u' && trimmed[2] == 'l' && trimmed[3] == 'l') return true;
            int sc = 0;
            if (!TryReadJsonString(trimmed, ref sc, out result)) return false;
            SkipWhitespace(trimmed, ref sc);
            return sc == trimmed.Length;
        }

        private static bool TryParseExactInt(ReadOnlySpan<byte> valSpan, out int value, out bool overflow)
        {
            value = 0; overflow = false;
            string text = DecodeUtf8Lossy(valSpan).Trim();
            if (string.IsNullOrEmpty(text)) return false;
            int i = text[0] == '-' ? 1 : 0;
            if (i >= text.Length) return false;
            for (; i < text.Length; i++)
                if (text[i] < '0' || text[i] > '9') return false;
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)) return true;
            if (text[0] != '-') { overflow = true; return true; }
            return false;
        }

        private static bool TryParseExactLong(ReadOnlySpan<byte> valSpan, out long value)
        {
            value = 0;
            string text = DecodeUtf8Lossy(valSpan).Trim();
            return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        private static bool TryFindDirectJsonIntProperty(string json, int startIdx, string propertyName, bool allowOneValueWrapper, out int value, out bool overflow)
        {
            value = 0; overflow = false;
            int i = startIdx;
            while (i < json.Length && char.IsWhiteSpace(json[i])) i++;
            if (i >= json.Length || json[i] != '{') return false;
            int depth = 1; i++;
            bool found = false; int bestVal = 0; bool bestOv = false;
            while (i < json.Length && depth > 0)
            {
                char ch = json[i];
                if (ch == '{' || ch == '[') { depth++; i++; continue; }
                if (ch == '}' || ch == ']') { depth--; i++; continue; }
                if (ch != '"') { i++; continue; }
                int next = i;
                if (!TryReadCharJsonString(json, ref next, out string key)) break;
                i = next;
                while (i < json.Length && char.IsWhiteSpace(json[i])) i++;
                if (i >= json.Length || json[i] != ':') continue;
                i++;
                while (i < json.Length && char.IsWhiteSpace(json[i])) i++;
                if (depth == 1)
                {
                    if (StringComparer.Ordinal.Equals(key, propertyName) && TryParseLeadingJsonInt(json, i, out int v, out bool ov))
                    { if (!found || ov || (!bestOv && v > bestVal)) { found = true; bestVal = v; bestOv = ov; } }
                    else if (allowOneValueWrapper && StringComparer.Ordinal.Equals(key, "value") && i < json.Length && json[i] == '{' &&
                             TryFindDirectJsonIntProperty(json, i, propertyName, allowOneValueWrapper: false, out int wv, out bool wov))
                    { if (!found || wov || (!bestOv && wv > bestVal)) { found = true; bestVal = wv; bestOv = wov; } }
                }
            }
            value = bestVal; overflow = bestOv;
            return found;
        }

        private static bool TryParseLeadingJsonInt(string json, int idx, out int value, out bool overflow)
        {
            value = 0; overflow = false;
            while (idx < json.Length && char.IsWhiteSpace(json[idx])) idx++;
            if (idx >= json.Length) return false;
            int start = idx;
            if (json[idx] == '-') idx++;
            int digitStart = idx;
            while (idx < json.Length && json[idx] >= '0' && json[idx] <= '9') idx++;
            if (idx == digitStart) return false;
            if (idx < json.Length && !char.IsWhiteSpace(json[idx]) && json[idx] != ',' && json[idx] != '}' && json[idx] != ']') return false;

            string num = json.Substring(start, idx - start);
            if (int.TryParse(num, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)) return true;
            if (num[0] != '-') { overflow = true; return true; }
            return false;
        }

        private static bool TryReadCharJsonString(string s, ref int cursor, out string decoded)
        {
            decoded = null;
            if (cursor >= s.Length || s[cursor] != '"') return false;
            cursor++;
            var sb = new StringBuilder();
            while (cursor < s.Length)
            {
                char ch = s[cursor++];
                if (ch == '"') { decoded = sb.ToString(); return true; }
                if (ch != '\\') { sb.Append(ch); continue; }
                if (cursor >= s.Length) return false;
                char esc = s[cursor++];
                switch (esc)
                {
                    case '"': case '\\': case '/': sb.Append(esc); break;
                    case 'b': sb.Append('\b'); break; case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break; case 'r': sb.Append('\r'); break; case 't': sb.Append('\t'); break;
                    case 'u':
                        if (cursor + 4 > s.Length || !ushort.TryParse(s.Substring(cursor, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort code)) return false;
                        sb.Append((char)code); cursor += 4; break;
                    default: return false;
                }
            }
            return false;
        }

        private static string DecodeUtf8Lossy(ReadOnlySpan<byte> span)
        { try { return StrictUtf8.GetString(span); } catch { return Encoding.UTF8.GetString(span); } }

        private static bool TryReadJsonString(ReadOnlySpan<byte> bytes, ref int cursor, out string decoded)
        {
            decoded = null;
            if (cursor >= bytes.Length || bytes[cursor] != (byte)'"') return false;
            int start = ++cursor; bool hasEscape = false;
            while (cursor < bytes.Length)
            {
                byte b = bytes[cursor++];
                if (b == (byte)'"')
                {
                    string s;
                    try { s = StrictUtf8.GetString(bytes.Slice(start, cursor - 1 - start)); } catch { return false; }
                    if (!hasEscape) { decoded = s; return true; }
                    int c = 0; return TryReadCharJsonString("\"" + s + "\"", ref c, out decoded) && c == s.Length + 2;
                }
                if (b == (byte)'\\') { hasEscape = true; if (cursor >= bytes.Length) return false; cursor++; }
                else if (b < 0x20) return false;
            }
            return false;
        }

        private static bool TrySkipJsonValue(ReadOnlySpan<byte> bytes, ref int cursor, int maxDepth)
        {
            if (cursor >= bytes.Length || maxDepth < 0) return false;
            byte first = bytes[cursor];
            if (first == (byte)'"') return TryReadJsonString(bytes, ref cursor, out _);
            if (first == (byte)'{' || first == (byte)'[')
            {
                var stack = new Stack<byte>();
                stack.Push(first == (byte)'{' ? (byte)'}' : (byte)']');
                cursor++;
                while (cursor < bytes.Length && stack.Count > 0)
                {
                    if (stack.Count > maxDepth) return false;
                    byte b = bytes[cursor++];
                    if (b == (byte)'"') { cursor--; if (!TryReadJsonString(bytes, ref cursor, out _)) return false; }
                    else if (b == (byte)'{') stack.Push((byte)'}');
                    else if (b == (byte)'[') stack.Push((byte)']');
                    else if (b == (byte)'}' || b == (byte)']') { if (stack.Pop() != b) return false; }
                    else if (b == 0) return false;
                }
                return stack.Count == 0;
            }
            return TrySkipJsonPrimitive(bytes, ref cursor);
        }

        private static bool TrySkipJsonPrimitive(ReadOnlySpan<byte> bytes, ref int cursor)
        {
            int start = cursor;
            while (cursor < bytes.Length)
            {
                byte b = bytes[cursor];
                if (b == (byte)',' || b == (byte)'}' || b == (byte)']' || IsWhitespace(b)) break;
                if (b == 0) return false;
                cursor++;
            }
            ReadOnlySpan<byte> t = bytes.Slice(start, cursor - start);
            if (t.Length == 0) return false;
            if ((t.Length == 4 && ((t[0] == 't' && t[1] == 'r' && t[2] == 'u' && t[3] == 'e') || (t[0] == 'n' && t[1] == 'u' && t[2] == 'l' && t[3] == 'l'))) ||
                (t.Length == 5 && t[0] == 'f' && t[1] == 'a' && t[2] == 'l' && t[3] == 's' && t[4] == 'e'))
                return true;

            int i = 0;
            if (t[i] == (byte)'-' && ++i >= t.Length) return false;
            if (t[i] == (byte)'0') i++;
            else if (t[i] >= (byte)'1' && t[i] <= (byte)'9') { while (i < t.Length && t[i] >= (byte)'0' && t[i] <= (byte)'9') i++; }
            else return false;
            if (i < t.Length && t[i] == (byte)'.')
            { int fracStart = ++i; while (i < t.Length && t[i] >= (byte)'0' && t[i] <= (byte)'9') i++; if (i == fracStart) return false; }
            if (i < t.Length && (t[i] == (byte)'e' || t[i] == (byte)'E'))
            { i++; if (i < t.Length && (t[i] == (byte)'+' || t[i] == (byte)'-')) i++; int expStart = i; while (i < t.Length && t[i] >= (byte)'0' && t[i] <= (byte)'9') i++; if (i == expStart) return false; }
            return i == t.Length;
        }

        private static void SkipWhitespace(ReadOnlySpan<byte> bytes, ref int cursor) { while (cursor < bytes.Length && IsWhitespace(bytes[cursor])) cursor++; }
        private static bool IsWhitespace(byte b) => b == (byte)' ' || b == (byte)'\r' || b == (byte)'\n' || b == (byte)'\t';

        public static byte[] WrapSingleEntry(ReadOnlySpan<byte> entrySlice)
        {
            var wrapped = new byte[entrySlice.Length + 2];
            wrapped[0] = (byte)'{';
            entrySlice.CopyTo(new Span<byte>(wrapped, 1, entrySlice.Length));
            wrapped[wrapped.Length - 1] = (byte)'}';
            return wrapped;
        }

        public readonly struct EntrySlice
        {
            public readonly int Offset, Length;
            public EntrySlice(int offset, int length) { Offset = offset; Length = length; }
        }
    }
}
