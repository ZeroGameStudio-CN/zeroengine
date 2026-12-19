#if ES3
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine.Scripting;
using ZeroEngine.Persistence.Core;

namespace ZeroEngine.Persistence.ES3
{
    /// <summary>
    /// Thin, reflection-free raw-ES3 <see cref="ISlotCodec"/> (<c>es3-json</c>) over
    /// <see cref="JsonEnvelopeSlotCodec"/>. Uses ES3 strictly in memory (<c>ES3.Location.InternalMS</c>)
    /// to encode modified keys and decode requested keys while disabling ES3 auto-cache, ES3 backups,
    /// and direct live file writes. Note: <see cref="PreserveAttribute"/> keeps this codec from managed
    /// stripping; consumer DTO types/fields serialized via ES3 still require <c>link.xml</c> or
    /// <c>[Preserve]</c> under IL2CPP.
    /// </summary>
    [Preserve]
    public sealed class RawEs3SlotCodec : ISlotCodec
    {
        public const string FormatIdentifier = "es3-json";
        public const string DefaultSchemaVersionKey = JsonEnvelopeSlotCodec.DefaultSchemaVersionKey;
        public const string DefaultTransactionMarkerKey = JsonEnvelopeSlotCodec.DefaultTransactionMarkerKey;

        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        private readonly ES3Settings _rawSettings;
        private readonly JsonEnvelopeSlotCodec _inner;

        public RawEs3SlotCodec(int maxSupportedSchemaVersion = 1, string schemaVersionKey = DefaultSchemaVersionKey,
            string transactionMarkerKey = DefaultTransactionMarkerKey, ES3Settings templateSettings = null)
        {
            _rawSettings = CreateOffThreadRawSettings(templateSettings);
            string resolvedSchemaKey = string.IsNullOrEmpty(schemaVersionKey) ? DefaultSchemaVersionKey : schemaVersionKey;
            string resolvedMarkerKey = string.IsNullOrEmpty(transactionMarkerKey) ? DefaultTransactionMarkerKey : transactionMarkerKey;
            _inner = new JsonEnvelopeSlotCodec(null, (u, v, m) => EncodeDeltaWithEs3(u, v, m, resolvedSchemaKey, resolvedMarkerKey),
                DecodeMarkerWithEs3, FormatIdentifier, maxSupportedSchemaVersion, resolvedSchemaKey, resolvedMarkerKey);
        }

        public string FormatId => _inner.FormatId;
        public int MaxSupportedSchemaVersion => _inner.MaxSupportedSchemaVersion;
        public string SchemaVersionKey => _inner.SchemaVersionKey;
        public string TransactionMarkerKey => _inner.TransactionMarkerKey;
        public bool CanDecode(ReadOnlySpan<byte> header) => _inner.CanDecode(header);
        public SlotProbeResult Probe(SlotImage image) => _inner.Probe(image);
        public SlotReadResult<bool> KeyExists(SlotImage image, string key) => _inner.KeyExists(image, key);
        public SlotReadResult<string[]> GetKeys(SlotImage image) => _inner.GetKeys(image);
        public void Encode(SlotImage baseImage, FrozenSlotChangeSet changes, Stream output) => _inner.Encode(baseImage, changes, output);
        public SlotValidationResult Validate(SlotImage candidate) => _inner.Validate(candidate);

        public SlotReadResult<T> Read<T>(SlotImage image, string key)
        {
            if (!_inner.TryGetSingleKeyEnvelope(image, key, out byte[] env, out SlotReadStatus status, out string err, out Exception cause))
                return SlotReadResult<T>.FromFailure(status, err, cause);
            try
            {
                using ES3Reader reader = ES3Reader.Create(env, _rawSettings);
                return reader == null ? SlotReadResult<T>.Corrupt($"ES3Reader returned null for key '{key}'.") : SlotReadResult<T>.Found(reader.Read<T>(key));
            }
            catch (InvalidCastException ex) { return SlotReadResult<T>.TypeMismatch($"Type mismatch reading ES3 key '{key}': {ex.Message}", ex); }
            catch (Exception ex) { return SlotReadResult<T>.Corrupt($"Failed to decode ES3 key '{key}': {ex.Message}", ex); }
        }

        private SlotTransactionMetadata DecodeMarkerWithEs3(byte[] singleKeyEnvelope, string markerKey)
        { using ES3Reader reader = ES3Reader.Create(singleKeyEnvelope, _rawSettings); return reader?.Read<SlotTransactionMarker>(markerKey)?.ToCoreMetadata(); }

        private byte[] EncodeDeltaWithEs3(IReadOnlyDictionary<string, object> upserts, int schemaVersion,
            SlotTransactionMetadata txMeta, string schemaVersionKey, string transactionMarkerKey)
        {
            using var deltaStream = new MemoryStream();
            using (ES3Writer writer = ES3Writer.Create(deltaStream, _rawSettings, overwriteKeys: true, save: false))
            {
                foreach (var kv in upserts) writer.Write(kv.Value == null ? typeof(object) : kv.Value.GetType(), kv.Key, kv.Value);
                writer.Write(typeof(int), schemaVersionKey, schemaVersion);
                if (txMeta != null) writer.Write(typeof(SlotTransactionMarker), transactionMarkerKey, SlotTransactionMarker.FromCoreMetadata(txMeta, schemaVersion));
                writer.Save();
            }
            return deltaStream.ToArray();
        }

        private static ES3Settings CreateOffThreadRawSettings(ES3Settings template)
        {
            var settings = new ES3Settings(applyDefaults: false)
            {
                location = global::ES3.Location.InternalMS, format = global::ES3.Format.JSON, prettyPrint = false,
                encryptionType = global::ES3.EncryptionType.None, compressionType = global::ES3.CompressionType.None,
                encoding = StrictUtf8, bufferSize = 65536
            };
            if (template != null)
            {
                settings.typeChecking = template.typeChecking; settings.safeReflection = template.safeReflection;
                settings.referenceMode = template.referenceMode; settings.memberReferenceMode = template.memberReferenceMode;
                settings.assemblyNames = template.assemblyNames; settings.saveChildren = template.saveChildren;
                settings.serializationDepthLimit = template.serializationDepthLimit;
                settings.postprocessRawCachedData = template.postprocessRawCachedData;
            }
            return settings;
        }
    }
}
#endif
