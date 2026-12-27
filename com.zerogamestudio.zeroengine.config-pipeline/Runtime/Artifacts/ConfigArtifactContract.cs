using System;

namespace ZeroGameStudio.ConfigPipeline
{
    public sealed class ConfigArtifactContract
    {
        /// <summary>Existing client callers accept client artifacts only.</summary>
        public ConfigArtifactContract(
            string configSetId,
            string schemaId,
            int schemaVersion,
            string schemaHash)
            : this(configSetId, schemaId, schemaVersion, schemaHash, ConfigScopes.Client)
        {
        }

        /// <summary>Bind the expected target from the consumer, never from the incoming manifest.</summary>
        public ConfigArtifactContract(
            string configSetId,
            string schemaId,
            int schemaVersion,
            string schemaHash,
            string targetScope)
        {
            ConfigSetId = configSetId ?? throw new ArgumentNullException(nameof(configSetId));
            SchemaId = schemaId ?? throw new ArgumentNullException(nameof(schemaId));
            if (schemaVersion <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(schemaVersion));
            }

            SchemaVersion = schemaVersion;
            SchemaHash = schemaHash ?? throw new ArgumentNullException(nameof(schemaHash));
            TargetScope = ConfigScopes.RequireTarget(targetScope);
        }

        public string ConfigSetId { get; }

        public string SchemaId { get; }

        public int SchemaVersion { get; }

        public string SchemaHash { get; }

        public string TargetScope { get; }
    }
}
