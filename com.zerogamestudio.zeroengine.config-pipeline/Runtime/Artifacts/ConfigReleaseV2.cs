using System;
using System.Collections.Generic;
using System.Threading;

namespace ZeroGameStudio.ConfigPipeline
{
    /// <summary>
    /// A single stream of immutable snapshots, pinned by the consumer to an explicit
    /// schema and scope. Validate the entire data model before publishing its root.
    /// </summary>
    public sealed class ConfigReleaseV2
    {
        public const string ManifestName = "manifest.ze2";
        public const string DataName = "data.ze2";

        private readonly ConfigArtifactContract _contract;
        private readonly Func<ConfigDocument, bool> _validate;
        private readonly int _maxBytes;
        private readonly object _gate = new();
        private int _generation;
        private ConfigDocument _current;

        public ConfigReleaseV2(string configSetId, string schemaId, int schemaVersion, string schemaHash,
            string targetScope, Func<ConfigDocument, bool> validate, int maxBytes)
        {
            _contract = new ConfigArtifactContract(configSetId, schemaId, schemaVersion, schemaHash, targetScope);
            ConfigManifest.RequireHash(schemaHash, nameof(schemaHash));
            if (string.IsNullOrWhiteSpace(configSetId) || string.IsNullOrWhiteSpace(schemaId)
                || maxBytes <= 0)
                throw Error("CONTRACT");
            _maxBytes = maxBytes;
            _validate = validate ?? throw new ArgumentNullException(nameof(validate));
        }

        /// <summary>Null until the first successful install. Capture once per operation.</summary>
        public ConfigDocument Current => Volatile.Read(ref _current);

        /// <summary>The expected generation and manifest hash must come from a trusted deployment catalog.</summary>
        public ConfigDocument Install(IReadOnlyDictionary<string, byte[]> members, int generation, string expectedManifestHash)
        {
            if (generation <= 0) throw Error("CONTRACT");
            if (members == null || members.Count != 2) throw Error("MEMBERS");
            byte[] header = null, data = null;
            foreach (var file in members)
            {
                if (file.Key == ManifestName) header = file.Value;
                if (file.Key == DataName) data = file.Value;
            }
            if (header == null || data == null) throw Error("MEMBERS");
            if (header.Length > _maxBytes - data.Length) throw Error("CAPACITY");
            if (ConfigHash.Sha256(header) != expectedManifestHash) throw Error("PIN");

            var manifest = Parse(header, "MANIFEST");
            if (manifest.Properties.Count != 10 || !Matches(manifest, "generation", generation)
                || Text(manifest, "sourceHash") == null)
                throw Error("MANIFEST");
            if (!Matches(manifest, "formatVersion", 2) || Text(manifest, "artifactPath") != DataName
                || Text(manifest, "configSetId") != _contract.ConfigSetId
                || Text(manifest, "schemaId") != _contract.SchemaId
                || !Matches(manifest, "schemaVersion", _contract.SchemaVersion)
                || Text(manifest, "schemaHash") != _contract.SchemaHash
                || Text(manifest, "targetScope") != _contract.TargetScope)
                throw Error("IDENTITY");
            if (ConfigHash.Sha256(data) != Text(manifest, "artifactHash")) throw Error("ARTIFACT");
            var body = Parse(data, "PAYLOAD");
            if (body.Properties.Count != 2 || !Matches(body, "generation", generation)
                || !body.TryGetValue("data", out var node) || !(node is ConfigObjectNode root))
                throw Error("PAYLOAD");
            if (ConfigHash.Sha256(CanonicalJsonWriter.WriteUtf8(root)) != Text(manifest, "sourceHash"))
                throw Error("SOURCE");

            var candidate = new ConfigDocument(_contract.ConfigSetId, _contract.SchemaId, _contract.SchemaVersion, root);
            if (!_validate(candidate)) throw Error("SCHEMA");
            lock (_gate)
            {
                // Recheck after validation. A newer request may already have won the race.
                if (generation <= _generation) throw Error("STALE");
                _generation = generation;
                Volatile.Write(ref _current, candidate);
            }
            return candidate;
        }

        private static ConfigObjectNode Parse(byte[] content, string code)
        {
            try
            {
                if (ConfigJsonParser.Parse(content) is ConfigObjectNode value
                    && content.AsSpan().SequenceEqual(CanonicalJsonWriter.WriteUtf8(value)))
                    return value;
            }
            catch (Exception ex) when (ex is Newtonsoft.Json.JsonException || ex is ArgumentException
                || ex is FormatException || ex is OverflowException)
            {
                throw new ConfigArtifactException("CONFIG_RELEASE_" + code, ex.Message);
            }
            throw Error(code);
        }

        private static string Text(ConfigObjectNode root, string key) =>
            root.TryGetValue(key, out var node) && node is ConfigStringNode text ? text.Value : null;

        private static bool Matches(ConfigObjectNode root, string key, int expected) =>
            root.TryGetValue(key, out var node) && node is ConfigIntegerNode number && number.Value == expected;

        private static ConfigArtifactException Error(string reason) =>
            new("CONFIG_RELEASE_" + reason, "Rejected configuration release at " + reason + ". No snapshot was published.");
    }
}
