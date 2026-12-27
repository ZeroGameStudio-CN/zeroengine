using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ZeroGameStudio.ConfigPipeline.Editor
{
    public sealed partial class ConfigPipelineService
    {
        public ConfigImportConflictResult ExportJsonCandidate(
            string projectRoot,
            string profileRelativePath,
            string configSetId,
            string targetScope,
            string outputDirectory)
        {
            string root = ConfigPathGuard.NormalizeProjectRoot(projectRoot);
            ConfigProjectProfile profile = ConfigProjectProfileParser.Parse(File.ReadAllBytes(
                ConfigPathGuard.ResolveInside(root, profileRelativePath)));
            ConfigSetProfile set = profile.GetConfigSet(configSetId);
            ConfigTargetProfile target = set.Targets.Single(value => value.Scope == targetScope);
            ConfigSchema schema = ConfigSchemaParser.Parse(File.ReadAllBytes(
                ConfigPathGuard.ResolveInside(root, set.SchemaPath)));
            XlsxReadResult workbookSource = ReadWorkbooks(root, set, schema);
            ConfigPresetResolutionResult presetResolution = ConfigPresetResolver.Resolve(
                workbookSource.Document,
                schema,
                workbookSource.SourceMap);
            if (!presetResolution.IsValid)
            {
                throw new ConfigPipelineValidationException(presetResolution.Diagnostics);
            }

            ConfigNormalizationResult normalizedWorkbook = ConfigSchemaNormalizer.Normalize(
                presetResolution.Document,
                schema,
                targetScope);
            if (!normalizedWorkbook.IsValid)
            {
                throw new ConfigPipelineValidationException(EnrichErrorDiagnostics(
                    normalizedWorkbook.Diagnostics,
                    workbookSource.SourceMap));
            }

            byte[] json = File.ReadAllBytes(ConfigPathGuard.ResolveInside(root, target.JsonPath));
            string manifestAbsolute = ConfigPathGuard.ResolveInside(root, target.ManifestPath);
            ConfigDocument jsonDocument;
            string baseSourceHash = null;
            string jsonSourceHash;
            if (File.Exists(manifestAbsolute))
            {
                byte[] manifestBytes = File.ReadAllBytes(manifestAbsolute);
                jsonDocument = new ConfigArtifactReader().Read(
                    json,
                    manifestBytes,
                    new ConfigArtifactContract(
                        configSetId,
                        schema.SchemaId,
                        schema.SchemaVersion,
                        schema.SchemaHash,
                        target.Scope),
                    out ConfigManifest manifest);
                baseSourceHash = manifest.BaseSourceHash;
                jsonSourceHash = manifest.SourceHash;
            }
            else
            {
                ConfigNode parsed = ConfigJsonParser.Parse(json);
                if (!(parsed is ConfigObjectNode rootNode))
                {
                    throw new InvalidDataException("Imported JSON root must be an object.");
                }

                jsonDocument = new ConfigDocument(
                    configSetId,
                    schema.SchemaId,
                    schema.SchemaVersion,
                    rootNode);
                jsonSourceHash = ConfigHash.Sha256(CanonicalJsonWriter.WriteUtf8(rootNode));
            }

            ConfigNormalizationResult normalizedJson = ConfigSchemaNormalizer.Normalize(
                jsonDocument,
                schema,
                targetScope);
            if (!normalizedJson.IsValid)
            {
                throw new ConfigPipelineValidationException(normalizedJson.Diagnostics);
            }

            string workbookCurrentHash = ConfigHash.Sha256(
                CanonicalJsonWriter.WriteUtf8(normalizedWorkbook.Document.Root));
            ConfigImportConflictResult conflict = ConfigImportConflictResolver.Resolve(
                baseSourceHash,
                jsonSourceHash,
                workbookCurrentHash);
            if (!conflict.CanCreateCandidate)
            {
                throw new InvalidOperationException(conflict.DiagnosticCode);
            }

            ConfigDocument candidateDocument = new ConfigDocument(
                configSetId,
                schema.SchemaId,
                schema.SchemaVersion,
                (ConfigObjectNode)MergeProjection(
                    schema.Root,
                    workbookSource.Document.Root,
                    normalizedJson.Document.Root,
                    targetScope));

            if (string.IsNullOrWhiteSpace(outputDirectory))
            {
                throw new ArgumentException(
                    "JSON candidate output directory is required.",
                    nameof(outputDirectory));
            }

            string output = Path.GetFullPath(outputDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (Directory.Exists(output) || File.Exists(output))
            {
                throw new InvalidOperationException(
                    "JSON candidate output directory must not already exist.");
            }

            string parent = Path.GetDirectoryName(output);
            string outputName = Path.GetFileName(output);
            if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(outputName))
            {
                throw new InvalidOperationException(
                    "JSON candidate output directory requires a parent directory.");
            }

            Directory.CreateDirectory(parent);
            string staging = Path.Combine(
                parent,
                "." + outputName + ".staging." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var candidates = new Dictionary<ConfigWorkbookProfile, string>();
            try
            {
                foreach (ConfigWorkbookProfile workbook in set.Workbooks)
                {
                    string name = CandidateWorkbookName(workbook, set);
                    if (!names.Add(name))
                    {
                        throw new InvalidOperationException(
                            "Candidate workbook names must be unique.");
                    }

                    string candidatePath = Path.Combine(staging, name);
                    candidates.Add(workbook, candidatePath);
                    XlsxConfigWorkbookSourcePreservingWriter.WriteCandidate(
                        ConfigPathGuard.ResolveInside(root, workbook.Path),
                        candidatePath,
                        schema,
                        configSetId,
                        candidateDocument,
                        jsonSourceHash,
                        workbook.Tables,
                        workbook.AuthoringSheets,
                        set.UsesMacroEnabledWorkbooks,
                        workbook.ProtectedRecordIds,
                        set.UsesAuthoringOperations);
                }

                XlsxReadResult roundTrip = ReadWorkbooks(
                    set,
                    schema,
                    workbook => candidates[workbook],
                    workbook => Path.Combine(
                        output,
                        Path.GetFileName(candidates[workbook])));
                byte[] expectedBytes = CanonicalJsonWriter.WriteUtf8(candidateDocument.Root);
                byte[] roundTripBytes = CanonicalJsonWriter.WriteUtf8(
                    roundTrip.Document.Root);
                if (!expectedBytes.SequenceEqual(roundTripBytes))
                {
                    throw new InvalidDataException(
                        "CONFIG_JSON_CANDIDATE_DATA_MISMATCH");
                }

                Directory.Move(staging, output);
            }
            catch
            {
                if (Directory.Exists(staging))
                {
                    Directory.Delete(staging, true);
                }

                throw;
            }

            return conflict;
        }

        public ConfigSchemaUpgradeCandidateResult ExportSchemaUpgradeCandidate(
            string projectRoot,
            string profileRelativePath,
            string nextProfileRelativePath,
            string configSetId,
            string packageIdentity,
            string outputDirectory)
        {
            string root = ConfigPathGuard.NormalizeProjectRoot(projectRoot);
            string currentProfilePath = ConfigPathGuard.NormalizeRelativePath(profileRelativePath);
            string nextProfilePath = ConfigPathGuard.NormalizeRelativePath(nextProfileRelativePath);
            ConfigProjectProfile currentProfile = ConfigProjectProfileParser.Parse(File.ReadAllBytes(
                ConfigPathGuard.ResolveInside(root, currentProfilePath)));
            ConfigProjectProfile nextProfile = ConfigProjectProfileParser.Parse(File.ReadAllBytes(
                ConfigPathGuard.ResolveInside(root, nextProfilePath)));
            ConfigSetProfile currentSet = currentProfile.GetConfigSet(configSetId);
            ConfigSetProfile nextSet = nextProfile.GetConfigSet(configSetId);
            ConfigSchema currentSchema = ConfigSchemaParser.Parse(File.ReadAllBytes(
                ConfigPathGuard.ResolveInside(root, currentSet.SchemaPath)));
            ConfigSchema nextSchema = ConfigSchemaParser.Parse(File.ReadAllBytes(
                ConfigPathGuard.ResolveInside(root, nextSet.SchemaPath)));
            ValidateWorkbookOwnership(nextSet, nextSchema);
            RequireMinimalAuthoringPolicy(nextSchema);
            if (!string.Equals(currentSchema.SchemaId, nextSchema.SchemaId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Schema upgrade cannot change the schema ID.");
            }

            if (nextSchema.SchemaVersion <= currentSchema.SchemaVersion)
            {
                throw new InvalidOperationException("Next Schema version must be greater than the current version.");
            }

            if (!Check(root, currentProfilePath, configSetId, packageIdentity))
            {
                throw new InvalidOperationException("CONFIG_UPGRADE_BASE_STALE");
            }

            XlsxReadResult sourceRead = ReadWorkbooks(root, currentSet, currentSchema);
            ConfigDocument source = sourceRead.Document;
            IReadOnlyList<IConfigMigration> migrations = ConfigMaintenanceRegistry.GetMigrations(configSetId);
            ConfigDocument upgraded = migrations.Count == 0
                ? new ConfigDocument(
                    source.ConfigSetId,
                    source.SchemaId,
                    nextSchema.SchemaVersion,
                    source.Root)
                : new ConfigMigrationRegistry(migrations).Migrate(source, nextSchema.SchemaVersion);
            var diagnostics = new List<ConfigDiagnostic>();
            ConfigPresetResolutionResult presetResolution = ConfigPresetResolver.Resolve(
                upgraded,
                nextSchema,
                Array.Empty<XlsxSourceMapEntry>());
            diagnostics.AddRange(presetResolution.Diagnostics);
            ThrowIfErrors(diagnostics);
            foreach (ConfigTargetProfile target in nextSet.Targets)
            {
                ConfigNormalizationResult normalized = ConfigSchemaNormalizer.Normalize(
                    presetResolution.Document,
                    nextSchema,
                    target.Scope);
                diagnostics.AddRange(normalized.Diagnostics);
                if (!normalized.IsValid)
                {
                    continue;
                }

                var context = new ConfigValidationContext(target.Scope);
                diagnostics.AddRange(new ConfigReferenceValidator(nextSchema).Validate(
                    normalized.Document,
                    context));
                foreach (IConfigValidator validator in ConfigMaintenanceRegistry.GetValidators(configSetId))
                {
                    diagnostics.AddRange(validator.Validate(normalized.Document, context));
                }

                ValidateAssets(
                    nextSchema.Root,
                    normalized.Document.Root,
                    "$",
                    normalized.Document,
                    ConfigMaintenanceRegistry.GetAssetResolver(configSetId),
                    diagnostics);
            }

            diagnostics = EnrichErrorDiagnostics(diagnostics, sourceRead.SourceMap);
            ThrowIfErrors(diagnostics);
            string sourceHash = ConfigHash.Sha256(CanonicalJsonWriter.WriteUtf8(source.Root));
            if (string.IsNullOrWhiteSpace(outputDirectory))
            {
                throw new ArgumentException(
                    "Schema upgrade candidate output directory is required.",
                    nameof(outputDirectory));
            }

            string output = Path.GetFullPath(outputDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (Directory.Exists(output) || File.Exists(output))
            {
                throw new InvalidOperationException(
                    "Schema upgrade candidate output directory must not already exist.");
            }

            string parent = Path.GetDirectoryName(output);
            string outputName = Path.GetFileName(output);
            if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(outputName))
            {
                throw new InvalidOperationException(
                    "Schema upgrade candidate output directory requires a parent directory.");
            }

            Directory.CreateDirectory(parent);
            string staging = Path.Combine(
                parent,
                "." + outputName + ".staging." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var candidates = new Dictionary<ConfigWorkbookProfile, string>();
            try
            {
                foreach (ConfigWorkbookProfile workbook in nextSet.Workbooks)
                {
                    string name = CandidateWorkbookName(workbook, nextSet);
                    if (!names.Add(name))
                    {
                        throw new InvalidOperationException(
                            "Candidate workbook names must be unique.");
                    }

                    string candidatePath = Path.Combine(staging, name);
                    candidates.Add(workbook, candidatePath);
                    string sourceWorkbook = ResolveUpgradeSourceWorkbook(
                        root,
                        currentSet,
                        workbook);
                    if (!string.IsNullOrEmpty(sourceWorkbook))
                    {
                        XlsxConfigWorkbookSourcePreservingWriter.WriteCandidate(
                            sourceWorkbook,
                            candidatePath,
                            nextSchema,
                            configSetId,
                            upgraded,
                            sourceHash,
                            workbook.Tables,
                            workbook.AuthoringSheets,
                            nextSet.UsesMacroEnabledWorkbooks,
                            workbook.ProtectedRecordIds,
                            nextSet.UsesAuthoringOperations);
                    }
                    else
                    {
                        using (FileStream stream = File.Create(candidatePath))
                        {
                            new XlsxConfigWorkbookWriter().WriteTemplate(
                                stream,
                                nextSchema,
                                configSetId,
                                upgraded,
                                sourceHash,
                                workbook.Tables,
                                workbook.AuthoringSheets,
                                nextSet.UsesMacroEnabledWorkbooks,
                                workbook.ProtectedRecordIds,
                                nextSet.UsesAuthoringOperations);
                        }
                    }
                }

                XlsxReadResult roundTrip = ReadWorkbooks(
                    nextSet,
                    nextSchema,
                    workbook => candidates[workbook],
                    workbook => Path.Combine(
                        output,
                        Path.GetFileName(candidates[workbook])));
                byte[] expectedBytes = CanonicalJsonWriter.WriteUtf8(upgraded.Root);
                byte[] roundTripBytes = CanonicalJsonWriter.WriteUtf8(
                    roundTrip.Document.Root);
                if (!expectedBytes.SequenceEqual(roundTripBytes))
                {
                    throw new InvalidDataException(
                        "CONFIG_UPGRADE_CANDIDATE_DATA_MISMATCH");
                }

                Directory.Move(staging, output);
            }
            catch
            {
                if (Directory.Exists(staging))
                {
                    Directory.Delete(staging, true);
                }

                throw;
            }

            return new ConfigSchemaUpgradeCandidateResult(
                currentSchema.SchemaVersion,
                nextSchema.SchemaVersion,
                sourceHash,
                names.Count);
        }

        private static ConfigNode MergeProjection(
            ConfigSchemaNode schema,
            ConfigNode current,
            ConfigNode projected,
            string targetScope)
        {
            if (schema.AuthoringOnly || !AppliesToTarget(schema.Scope, targetScope))
            {
                return current;
            }

            if (schema.Type == ConfigSchemaType.Object &&
                current is ConfigObjectNode currentObject &&
                projected is ConfigObjectNode projectedObject)
            {
                var properties = new List<ConfigProperty>();
                foreach (ConfigSchemaProperty property in schema.Properties)
                {
                    bool hasCurrent = currentObject.TryGetValue(property.Name, out ConfigNode currentValue);
                    bool hasProjected = projectedObject.TryGetValue(property.Name, out ConfigNode projectedValue);
                    if (property.Schema.AuthoringOnly ||
                        !AppliesToTarget(property.Schema.Scope, targetScope))
                    {
                        if (hasCurrent)
                        {
                            properties.Add(new ConfigProperty(property.Name, currentValue));
                        }
                    }
                    else if (hasProjected)
                    {
                        properties.Add(new ConfigProperty(
                            property.Name,
                            hasCurrent
                                ? MergeProjection(
                                    property.Schema,
                                    currentValue,
                                    projectedValue,
                                    targetScope)
                                : projectedValue));
                    }
                }

                return new ConfigObjectNode(properties);
            }

            if (schema.Type == ConfigSchemaType.Array &&
                current is ConfigArrayNode currentArray &&
                projected is ConfigArrayNode projectedArray &&
                schema.Items?.Type == ConfigSchemaType.Object)
            {
                ConfigSchemaProperty[] primaryKeys = schema.Items.Properties
                    .Where(property => property.Schema.PrimaryKey)
                    .ToArray();
                if (primaryKeys.Length != 0)
                {
                    if (primaryKeys.All(primaryKey => primaryKey.Schema.AuthoringOnly))
                    {
                        if (currentArray.Items.Count != projectedArray.Items.Count)
                        {
                            throw new InvalidDataException(
                                "CONFIG_JSON_CANDIDATE_AUTHORING_IDENTITY_AMBIGUOUS: " +
                                "An array keyed only by authoring data changed length; " +
                                "edit the Excel source or use an explicit migration.");
                        }

                        var mergedByIndex = new List<ConfigNode>();
                        for (int index = 0; index < projectedArray.Items.Count; index++)
                        {
                            if (!(currentArray.Items[index] is ConfigObjectNode currentItem) ||
                                !(projectedArray.Items[index] is ConfigObjectNode projectedItem))
                            {
                                throw new InvalidDataException(
                                    "CONFIG_JSON_CANDIDATE_AUTHORING_IDENTITY_AMBIGUOUS: " +
                                    "An array keyed only by authoring data cannot be matched; " +
                                    "edit the Excel source or use an explicit migration.");
                            }

                            mergedByIndex.Add(MergeProjection(
                                schema.Items,
                                currentItem,
                                projectedItem,
                                targetScope));
                        }

                        return new ConfigArrayNode(mergedByIndex);
                    }

                    var currentById = new Dictionary<string, ConfigNode>(StringComparer.Ordinal);
                    foreach (ConfigObjectNode currentRow in currentArray.Items.OfType<ConfigObjectNode>())
                    {
                        if (TryGetProjectionKey(currentRow, primaryKeys, out string key))
                        {
                            currentById.Add(key, currentRow);
                        }
                    }

                    var merged = new List<ConfigNode>();
                    foreach (ConfigNode projectedItem in projectedArray.Items)
                    {
                        var projectedRow = (ConfigObjectNode)projectedItem;
                        if (!TryGetProjectionKey(projectedRow, primaryKeys, out string key))
                        {
                            throw new InvalidDataException("Candidate row requires every string primary key component.");
                        }

                        merged.Add(currentById.TryGetValue(key, out ConfigNode currentItem)
                            ? MergeProjection(schema.Items, currentItem, projectedItem, targetScope)
                            : projectedItem);
                    }

                    // Workbook reads use declared order, then the complete ordinal key tuple.
                    // Normalize the candidate to that same representation before byte verification.
                    if (!string.IsNullOrEmpty(schema.Sheet))
                    {
                        merged.Sort((left, right) => CompareProjectionRows(
                            (ConfigObjectNode)left,
                            (ConfigObjectNode)right,
                            primaryKeys,
                            schema.OrderField));
                    }

                    return new ConfigArrayNode(merged);
                }
            }

            return projected;
        }

        private static int CompareProjectionRows(
            ConfigObjectNode left,
            ConfigObjectNode right,
            IReadOnlyList<ConfigSchemaProperty> primaryKeys,
            string orderField)
        {
            if (!string.IsNullOrEmpty(orderField))
            {
                left.TryGetValue(orderField, out ConfigNode leftOrder);
                right.TryGetValue(orderField, out ConfigNode rightOrder);
                int order = Nullable.Compare(
                    (leftOrder as ConfigIntegerNode)?.Value,
                    (rightOrder as ConfigIntegerNode)?.Value);
                if (order != 0) return order;
            }

            foreach (ConfigSchemaProperty primary in primaryKeys)
            {
                left.TryGetValue(primary.Name, out ConfigNode leftKey);
                right.TryGetValue(primary.Name, out ConfigNode rightKey);
                int comparison = string.CompareOrdinal(
                    ((ConfigStringNode)leftKey).Value,
                    ((ConfigStringNode)rightKey).Value);
                if (comparison != 0) return comparison;
            }

            return 0;
        }

        private static bool TryGetProjectionKey(
            ConfigObjectNode row,
            IReadOnlyList<ConfigSchemaProperty> primaryKeys,
            out string key)
        {
            var components = new List<ConfigNode>(primaryKeys.Count);
            foreach (ConfigSchemaProperty primary in primaryKeys)
            {
                if (!row.TryGetValue(primary.Name, out ConfigNode value) || !(value is ConfigStringNode))
                {
                    key = null;
                    return false;
                }

                components.Add(value);
            }

            // Canonical tuples preserve ordinal identity without delimiter collisions between components.
            key = CanonicalJsonWriter.WriteText(new ConfigArrayNode(components));
            return true;
        }

        private static bool AppliesToTarget(ConfigFieldScope scope, string targetScope)
        {
            switch (scope)
            {
                case ConfigFieldScope.Shared:
                    return true;
                case ConfigFieldScope.Client:
                    return targetScope == ConfigScopes.Client;
                case ConfigFieldScope.Server:
                    return targetScope == ConfigScopes.Server;
                default:
                    throw new ArgumentOutOfRangeException(nameof(scope));
            }
        }
    }
}
