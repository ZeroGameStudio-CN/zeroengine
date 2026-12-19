using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;

namespace ZeroEngine.Persistence.Core
{
    /// <summary>
    /// Distinguishes missing keys/files, transient storage unavailability, corruption,
    /// unsupported future schema versions, and value type mismatches.
    /// Callers must initialize defaults ONLY on <see cref="Missing"/>.
    /// </summary>
    public enum SlotReadStatus { Unspecified = 0, Found = 1, Missing = 2, TransientUnavailable = 3, Corrupt = 4, UnsupportedFutureSchema = 5, TypeMismatch = 6 }

    public readonly struct SlotReadResult<T>
    {
        public SlotReadStatus Status { get; }
        public T Value { get; }
        public string Error { get; }
        public Exception Cause { get; }
        public bool IsFound => Status == SlotReadStatus.Found;
        public bool IsMissing => Status == SlotReadStatus.Missing;
        public bool IsTransient => Status == SlotReadStatus.TransientUnavailable;
        public bool IsFutureSchema => Status == SlotReadStatus.UnsupportedFutureSchema;
        public bool IsCorrupt => Status == SlotReadStatus.Corrupt;
        private SlotReadResult(SlotReadStatus status, T value, string error, Exception cause) { Status = status; Value = value; Error = error ?? string.Empty; Cause = cause; }
        public static SlotReadResult<T> Found(T value) => new SlotReadResult<T>(SlotReadStatus.Found, value, null, null);
        public static SlotReadResult<T> Missing(string reason = null) => new SlotReadResult<T>(SlotReadStatus.Missing, default, reason, null);
        public static SlotReadResult<T> Transient(string error, Exception cause = null) => new SlotReadResult<T>(SlotReadStatus.TransientUnavailable, default, error, cause);
        public static SlotReadResult<T> Corrupt(string error, Exception cause = null) => new SlotReadResult<T>(SlotReadStatus.Corrupt, default, error, cause);
        public static SlotReadResult<T> FutureSchema(string error) => new SlotReadResult<T>(SlotReadStatus.UnsupportedFutureSchema, default, error, null);
        public static SlotReadResult<T> TypeMismatch(string error, Exception cause = null) => new SlotReadResult<T>(SlotReadStatus.TypeMismatch, default, error, cause);
        public static SlotReadResult<T> FromFailure(SlotReadStatus status, string error, Exception cause = null) => status switch
        { SlotReadStatus.Missing => Missing(error), SlotReadStatus.TransientUnavailable => Transient(error, cause), SlotReadStatus.UnsupportedFutureSchema => FutureSchema(error), SlotReadStatus.TypeMismatch => TypeMismatch(error, cause), _ => Corrupt(error, cause) };
    }

    public readonly struct SlotProbeResult
    {
        public SlotReadStatus Status { get; }
        public string FormatId { get; }
        public int SchemaVersion { get; }
        public bool HasTransactionMetadata { get; }
        public SlotTransactionMetadata TransactionMetadata { get; }
        public string Error { get; }
        public Exception Cause { get; }
        public bool IsReadable => Status == SlotReadStatus.Found;
        public bool IsMissing => Status == SlotReadStatus.Missing;
        public bool IsTransient => Status == SlotReadStatus.TransientUnavailable;
        public bool IsFutureSchema => Status == SlotReadStatus.UnsupportedFutureSchema;
        public bool IsCorrupt => Status == SlotReadStatus.Corrupt;
        public SlotProbeResult(SlotReadStatus status, string formatId = null, int schemaVersion = 0, SlotTransactionMetadata transactionMetadata = null, string error = null, Exception cause = null)
        { Status = status; FormatId = formatId ?? string.Empty; SchemaVersion = schemaVersion; HasTransactionMetadata = transactionMetadata != null; TransactionMetadata = transactionMetadata; Error = error ?? string.Empty; Cause = cause; }
    }

    public readonly struct SlotValidationResult
    {
        public bool IsValid { get; }
        public bool IsTransient { get; }
        public bool IsFutureSchema { get; }
        public int SchemaVersion { get; }
        public string FormatId { get; }
        public string Error { get; }
        public Exception Cause { get; }
        private SlotValidationResult(bool isValid, bool isTransient, bool isFutureSchema, int schemaVersion, string formatId, string error, Exception cause)
        { IsValid = isValid; IsTransient = isTransient; IsFutureSchema = isFutureSchema; SchemaVersion = schemaVersion; FormatId = formatId ?? string.Empty; Error = error ?? string.Empty; Cause = cause; }
        public static SlotValidationResult Valid(string formatId, int schemaVersion) => new SlotValidationResult(true, false, false, schemaVersion, formatId, null, null);
        public static SlotValidationResult FutureSchema(string formatId, int schemaVersion, string error) => new SlotValidationResult(false, false, true, schemaVersion, formatId, error, null);
        public static SlotValidationResult Transient(string error, Exception cause = null) => new SlotValidationResult(false, true, false, 0, null, error, cause);
        public static SlotValidationResult Invalid(string formatId, string error, Exception cause = null) => new SlotValidationResult(false, false, false, 0, formatId, error, cause);
    }

    public sealed class SlotTransactionMetadata
    {
        public int MarkerSchemaVersion = 1;
        public string SlotId, TransactionId, BaseLiveSha256, MetadataTag;
        public int LegacySlotIndex, SaveSchemaVersion;
        public long SlotTransactionSequence;
        public SlotTransactionMetadata Copy() => (SlotTransactionMetadata)MemberwiseClone();
    }

    public enum SlotImageLoadStatus { Unspecified = 0, Loaded = 1, Missing = 2, TransientUnavailable = 3, Failed = 4 }

    public readonly struct SlotImageLoadResult
    {
        public SlotImageLoadStatus Status { get; }
        public SlotImage Image { get; }
        public string Error { get; }
        public Exception Cause { get; }
        public bool IsLoaded => Status == SlotImageLoadStatus.Loaded;
        public bool IsMissing => Status == SlotImageLoadStatus.Missing;
        public bool IsTransient => Status == SlotImageLoadStatus.TransientUnavailable;
        private SlotImageLoadResult(SlotImageLoadStatus status, SlotImage image, string error, Exception cause) { Status = status; Image = image; Error = error ?? string.Empty; Cause = cause; }
        public static SlotImageLoadResult Loaded(SlotImage image) => new SlotImageLoadResult(SlotImageLoadStatus.Loaded, image, null, null);
        public static SlotImageLoadResult Missing() => new SlotImageLoadResult(SlotImageLoadStatus.Missing, null, null, null);
        public static SlotImageLoadResult Transient(string error, Exception cause = null) => new SlotImageLoadResult(SlotImageLoadStatus.TransientUnavailable, null, error, cause);
        public static SlotImageLoadResult Failed(string error, Exception cause = null) => new SlotImageLoadResult(SlotImageLoadStatus.Failed, null, error, cause);
    }

    /// <summary>
    /// Immutable in-memory snapshot of an existing slot file payload with lazy SHA-256 and per-codec index cache.
    /// A missing slot is represented by <c>null</c>; a 0-byte <see cref="SlotImage"/> represents an existing
    /// empty (corrupt) file on disk and is never treated as missing.
    /// </summary>
    public sealed class SlotImage
    {
        private readonly byte[] _bytes;
        private readonly object _cacheLock = new object();
        private string _sha256;
        private string _cachedIndexFormatId;
        private object _cachedIndex;

        private SlotImage(byte[] bytes, string sourcePath) { _bytes = bytes ?? Array.Empty<byte>(); SourcePath = sourcePath ?? string.Empty; }
        internal byte[] UnsafeBuffer => _bytes;
        public ReadOnlyMemory<byte> Bytes => _bytes;
        public ReadOnlySpan<byte> Span => _bytes;
        public int Length => _bytes.Length;
        public bool IsEmpty => _bytes.Length == 0;
        public string SourcePath { get; }
        public string Sha256
        {
            get
            {
                if (_sha256 != null) return _sha256;
                lock (_cacheLock)
                {
                    if (_sha256 == null) { using var ms = new MemoryStream(_bytes, writable: false); _sha256 = VerifiedFileIO.ComputeSha256(ms); }
                    return _sha256;
                }
            }
        }
        public static SlotImage FromBytes(byte[] bytes, string sourcePath = null)
        {
            if (bytes == null) throw new ArgumentNullException(nameof(bytes));
            if (bytes.Length == 0) return new SlotImage(Array.Empty<byte>(), sourcePath);
            var copy = new byte[bytes.Length]; Buffer.BlockCopy(bytes, 0, copy, 0, bytes.Length);
            return new SlotImage(copy, sourcePath);
        }
        public static SlotImageLoadResult LoadFromFile(string path)
        {
            if (string.IsNullOrEmpty(path)) return SlotImageLoadResult.Missing();
            string accessPath = VerifiedFileIO.ToFileAccessPath(path);
            try { byte[] bytes = null; VerifiedFileIO.ExecuteWindowsTransientRetry(() => bytes = File.ReadAllBytes(accessPath)); return SlotImageLoadResult.Loaded(new SlotImage(bytes, path)); }
            catch (FileNotFoundException) { return SlotImageLoadResult.Missing(); }
            catch (DirectoryNotFoundException) { return SlotImageLoadResult.Missing(); }
            catch (Exception ex) when (VerifiedFileIO.IsTransientStorageIoException(ex)) { return SlotImageLoadResult.Transient(ex.Message, ex); }
            catch (Exception ex) { return SlotImageLoadResult.Failed(ex.Message, ex); }
        }
        public TIndex GetOrAddParsedIndex<TIndex>(string formatId, Func<ReadOnlyMemory<byte>, TIndex> factory) where TIndex : class
        {
            if (string.IsNullOrEmpty(formatId)) throw new ArgumentException("Format id is required.", nameof(formatId));
            if (factory == null) throw new ArgumentNullException(nameof(factory));
            lock (_cacheLock)
            {
                if (_cachedIndex is TIndex existing && StringComparer.Ordinal.Equals(_cachedIndexFormatId, formatId)) return existing;
                TIndex created = factory(_bytes); _cachedIndexFormatId = formatId; _cachedIndex = created; return created;
            }
        }
    }

    internal sealed class ParsedSlotIndex<TEntry>
    {
        public readonly SlotReadStatus Status;
        public readonly int SchemaVersion;
        public readonly Dictionary<string, TEntry> Entries;
        public readonly SlotTransactionMetadata TransactionMetadata;
        public readonly string Error;
        public readonly Exception Cause;
        private ParsedSlotIndex(SlotReadStatus status, int schemaVersion, Dictionary<string, TEntry> entries, SlotTransactionMetadata txMeta, string error, Exception cause)
        { Status = status; SchemaVersion = schemaVersion; Entries = entries; TransactionMetadata = txMeta; Error = error; Cause = cause; }
        public static ParsedSlotIndex<TEntry> Valid(int schemaVersion, Dictionary<string, TEntry> entries, SlotTransactionMetadata txMeta) => new ParsedSlotIndex<TEntry>(SlotReadStatus.Found, schemaVersion, entries, txMeta, null, null);
        public static ParsedSlotIndex<TEntry> FutureSchema(int schemaVersion, string error) => new ParsedSlotIndex<TEntry>(SlotReadStatus.UnsupportedFutureSchema, schemaVersion, null, null, error, null);
        public static ParsedSlotIndex<TEntry> Corrupt(string error, Exception cause = null) => new ParsedSlotIndex<TEntry>(SlotReadStatus.Corrupt, 0, null, null, error, cause);
        public SlotProbeResult ToProbe(string formatId) => new SlotProbeResult(Status, formatId, SchemaVersion, TransactionMetadata?.Copy(), Error, Cause);
        public SlotValidationResult ToValidation(string formatId) => Status == SlotReadStatus.Found ? SlotValidationResult.Valid(formatId, SchemaVersion) : Status == SlotReadStatus.UnsupportedFutureSchema ? SlotValidationResult.FutureSchema(formatId, SchemaVersion, Error) : SlotValidationResult.Invalid(formatId, Error, Cause);
    }

    /// <summary>
    /// Immutable delta to apply on top of an existing <see cref="SlotImage"/> (or a fresh slot).
    /// Built-in mutable collections (arrays and dictionaries) and transaction metadata are defensively
    /// deep-copied on both freeze and public read; custom DTO instances must be treated as immutable
    /// snapshots once frozen.
    /// </summary>
    public sealed class FrozenSlotChangeSet
    {
        private readonly Dictionary<string, object> _rawUpserts;
        private readonly CloningReadOnlyDictionary _upsertsView;
        private readonly HashSet<string> _deleteSet;
        private readonly ReadOnlyCollection<string> _deletesView;
        private readonly SlotTransactionMetadata _transactionMetadata;

        internal IReadOnlyDictionary<string, object> InternalUpserts => _rawUpserts;
        internal SlotTransactionMetadata InternalTransactionMetadata => _transactionMetadata;

        public IReadOnlyDictionary<string, object> Upserts => _upsertsView;
        public IReadOnlyCollection<string> Deletes => _deletesView;
        public int SchemaVersion { get; }
        public bool ClearExistingEntries { get; }
        public SlotTransactionMetadata TransactionMetadata => _transactionMetadata?.Copy();

        public bool IsDeleted(string key) => !string.IsNullOrEmpty(key) && _deleteSet.Contains(key);

        public FrozenSlotChangeSet(IReadOnlyDictionary<string, object> upserts, IReadOnlyCollection<string> deletes = null,
            int schemaVersion = 1, bool clearExistingEntries = false, SlotTransactionMetadata transactionMetadata = null)
        {
            if (schemaVersion <= 0) throw new ArgumentOutOfRangeException(nameof(schemaVersion), "SchemaVersion must be positive.");
            _rawUpserts = new Dictionary<string, object>(upserts?.Count ?? 0, StringComparer.Ordinal);
            if (upserts != null)
                foreach (var kv in upserts)
                {
                    if (string.IsNullOrEmpty(kv.Key)) throw new ArgumentException("Slot key cannot be null or empty.", nameof(upserts));
                    _rawUpserts[kv.Key] = CloneSnapshotValue(kv.Value);
                }

            _deleteSet = new HashSet<string>(StringComparer.Ordinal);
            if (deletes != null)
                foreach (string key in deletes)
                    if (!string.IsNullOrEmpty(key) && !_rawUpserts.ContainsKey(key)) _deleteSet.Add(key);

            _upsertsView = new CloningReadOnlyDictionary(_rawUpserts);
            _deletesView = Array.AsReadOnly(_deleteSet.ToArray());
            SchemaVersion = schemaVersion;
            ClearExistingEntries = clearExistingEntries;
            _transactionMetadata = transactionMetadata?.Copy();
        }

        private FrozenSlotChangeSet(FrozenSlotChangeSet source, SlotTransactionMetadata metadata)
        {
            _rawUpserts = source._rawUpserts; _upsertsView = source._upsertsView;
            _deleteSet = source._deleteSet; _deletesView = source._deletesView;
            SchemaVersion = source.SchemaVersion; ClearExistingEntries = source.ClearExistingEntries;
            _transactionMetadata = metadata?.Copy();
        }

        public FrozenSlotChangeSet WithTransactionMetadata(SlotTransactionMetadata metadata) =>
            new FrozenSlotChangeSet(this, metadata);

        private static object CloneSnapshotValue(object value) =>
            value switch
            {
                byte[] a => (byte[])a.Clone(),
                int[] a => (int[])a.Clone(),
                long[] a => (long[])a.Clone(),
                float[] a => (float[])a.Clone(),
                string[] a => (string[])a.Clone(),
                Dictionary<string, string> d => new Dictionary<string, string>(d, StringComparer.Ordinal),
                Dictionary<string, int> d => new Dictionary<string, int>(d, StringComparer.Ordinal),
                Dictionary<string, long> d => new Dictionary<string, long>(d, StringComparer.Ordinal),
                _ => value
            };

        private sealed class CloningReadOnlyDictionary : IReadOnlyDictionary<string, object>
        {
            private readonly Dictionary<string, object> _inner;
            public CloningReadOnlyDictionary(Dictionary<string, object> inner) => _inner = inner;
            public object this[string key] => CloneSnapshotValue(_inner[key]);
            public IEnumerable<string> Keys => _inner.Keys;
            public IEnumerable<object> Values { get { foreach (object v in _inner.Values) yield return CloneSnapshotValue(v); } }
            public int Count => _inner.Count;
            public bool ContainsKey(string key) => _inner.ContainsKey(key);
            public bool TryGetValue(string key, out object value)
            {
                if (_inner.TryGetValue(key, out object raw)) { value = CloneSnapshotValue(raw); return true; }
                value = null; return false;
            }
            public IEnumerator<KeyValuePair<string, object>> GetEnumerator()
            {
                foreach (var kv in _inner) yield return new KeyValuePair<string, object>(kv.Key, CloneSnapshotValue(kv.Value));
            }
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        }
    }

    public sealed class SlotChangeSetBuilder
    {
        private readonly Dictionary<string, object> _upserts = new Dictionary<string, object>(StringComparer.Ordinal);
        private readonly HashSet<string> _deletes = new HashSet<string>(StringComparer.Ordinal);
        private int _schemaVersion = 1;
        private bool _clearExistingEntries;
        private SlotTransactionMetadata _transactionMetadata;

        public SlotChangeSetBuilder Set<T>(string key, T value)
        { if (string.IsNullOrEmpty(key)) throw new ArgumentException("Slot key cannot be null or empty.", nameof(key)); _deletes.Remove(key); _upserts[key] = value; return this; }

        public SlotChangeSetBuilder Remove(string key)
        { if (string.IsNullOrEmpty(key)) throw new ArgumentException("Slot key cannot be null or empty.", nameof(key)); _upserts.Remove(key); _deletes.Add(key); return this; }

        public SlotChangeSetBuilder WithSchemaVersion(int schemaVersion)
        { if (schemaVersion <= 0) throw new ArgumentOutOfRangeException(nameof(schemaVersion)); _schemaVersion = schemaVersion; return this; }

        public SlotChangeSetBuilder ClearExisting(bool clear = true) { _clearExistingEntries = clear; return this; }
        public SlotChangeSetBuilder WithTransactionMetadata(SlotTransactionMetadata metadata) { _transactionMetadata = metadata?.Copy(); return this; }
        public FrozenSlotChangeSet Freeze() => new FrozenSlotChangeSet(_upserts, _deletes, _schemaVersion, _clearExistingEntries, _transactionMetadata);
    }

    public interface ISlotValueSerializer
    {
        bool CanHandle(Type type);
        byte[] Serialize(object value, Type declaredType);
        object Deserialize(Type targetType, ReadOnlySpan<byte> payload);
    }

    public interface ISlotCodec
    {
        string FormatId { get; }
        int MaxSupportedSchemaVersion { get; }
        bool CanDecode(ReadOnlySpan<byte> header);
        SlotProbeResult Probe(SlotImage image);
        SlotReadResult<T> Read<T>(SlotImage image, string key);
        SlotReadResult<bool> KeyExists(SlotImage image, string key);
        SlotReadResult<string[]> GetKeys(SlotImage image);
        void Encode(SlotImage baseImage, FrozenSlotChangeSet changes, Stream output);
        SlotValidationResult Validate(SlotImage candidate);
    }

    /// <summary>
    /// Routes reads, probes, and validations to the matching registered codec by header sniff while
    /// writing same-format updates with <see cref="WriteCodec"/>.
    /// </summary>
    public sealed class SlotCodecRegistry
    {
        private readonly List<ISlotCodec> _readCodecs;

        public SlotCodecRegistry(ISlotCodec writeCodec, params ISlotCodec[] additionalReadCodecs)
        {
            WriteCodec = writeCodec ?? throw new ArgumentNullException(nameof(writeCodec));
            _readCodecs = new List<ISlotCodec> { writeCodec };
            if (additionalReadCodecs != null)
                for (int i = 0; i < additionalReadCodecs.Length; i++)
                {
                    ISlotCodec codec = additionalReadCodecs[i];
                    if (codec != null && !_readCodecs.Any(c => StringComparer.Ordinal.Equals(c.FormatId, codec.FormatId))) _readCodecs.Add(codec);
                }
        }
        public ISlotCodec WriteCodec { get; }
        public IReadOnlyList<ISlotCodec> ReadCodecs => _readCodecs;
        public bool TryResolveCodec(SlotImage image, out ISlotCodec codec)
        {
            if (image != null && !image.IsEmpty)
            {
                ReadOnlySpan<byte> header = image.Span;
                for (int i = 0; i < _readCodecs.Count; i++) if (_readCodecs[i].CanDecode(header)) { codec = _readCodecs[i]; return true; }
            }
            codec = null; return false;
        }
        private bool TryResolveForRead(SlotImage image, out ISlotCodec codec, out SlotReadStatus failureStatus, out string error)
        {
            codec = null;
            if (image == null) { failureStatus = SlotReadStatus.Missing; error = null; return false; }
            if (image.IsEmpty) { failureStatus = SlotReadStatus.Corrupt; error = "Slot file is empty (0 bytes)."; return false; }
            if (!TryResolveCodec(image, out codec)) { failureStatus = SlotReadStatus.Corrupt; error = "Unrecognized slot file format."; return false; }
            failureStatus = SlotReadStatus.Found; error = null; return true;
        }
        public SlotProbeResult Probe(SlotImage image) => TryResolveForRead(image, out var c, out var s, out var e) ? c.Probe(image) : new SlotProbeResult(s, error: e);
        public SlotReadResult<T> Read<T>(SlotImage image, string key) => TryResolveForRead(image, out var c, out var s, out var e) ? c.Read<T>(image, key) : SlotReadResult<T>.FromFailure(s, e);
        public SlotReadResult<bool> KeyExists(SlotImage image, string key) => TryResolveForRead(image, out var c, out var s, out var e) ? c.KeyExists(image, key) : SlotReadResult<bool>.FromFailure(s, e);
        public SlotReadResult<string[]> GetKeys(SlotImage image) => TryResolveForRead(image, out var c, out var s, out var e) ? c.GetKeys(image) : SlotReadResult<string[]>.FromFailure(s, e);
        public SlotValidationResult Validate(SlotImage candidate) => candidate == null || candidate.IsEmpty ? SlotValidationResult.Invalid(null, "Slot image is empty.") : TryResolveCodec(candidate, out var c) ? c.Validate(candidate) : SlotValidationResult.Invalid(null, "Unrecognized slot file format.");
        public void Encode(SlotImage baseImage, FrozenSlotChangeSet changes, Stream output)
        {
            if (changes == null) throw new ArgumentNullException(nameof(changes));
            if (output == null) throw new ArgumentNullException(nameof(output));
            if (baseImage == null || changes.ClearExistingEntries) { WriteCodec.Encode(null, changes, output); return; }
            if (baseImage.IsEmpty) throw new InvalidDataException("Cannot apply a partial update over an empty (0-byte) corrupt slot file.");
            if (WriteCodec.CanDecode(baseImage.Span)) { WriteCodec.Encode(baseImage, changes, output); return; }
            string sourceFormat = TryResolveCodec(baseImage, out var sourceCodec) ? sourceCodec.FormatId : "unknown";
            throw new InvalidOperationException($"Cannot merge base image of format '{sourceFormat}' into write format '{WriteCodec.FormatId}'; explicit full-snapshot rewrite is required.");
        }
    }
}
