using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ZeroGameStudio.ConfigPipeline.Editor
{
    public sealed class ConfigPipelinePreparedPlan
    {
        internal ConfigPipelinePreparedPlan(
            ConfigPipelinePlan plan,
            IReadOnlyList<ConfigArtifact> artifacts,
            IReadOnlyList<ConfigDiagnostic> diagnostics,
            IReadOnlyList<ConfigValueDiff> valueDiffs,
            IReadOnlyList<ConfigEffectiveValue> effectiveValues)
        {
            Plan = plan;
            Artifacts = artifacts;
            Diagnostics = diagnostics;
            ValueDiffs = valueDiffs;
            EffectiveValues = effectiveValues;
        }

        public ConfigPipelinePlan Plan { get; }
        public IReadOnlyList<ConfigArtifact> Artifacts { get; }
        public IReadOnlyList<ConfigDiagnostic> Diagnostics { get; }
        public IReadOnlyList<ConfigValueDiff> ValueDiffs { get; }
        public IReadOnlyList<ConfigEffectiveValue> EffectiveValues { get; }
    }

    public sealed class ConfigSchemaUpgradeCandidateResult
    {
        internal ConfigSchemaUpgradeCandidateResult(
            int sourceVersion,
            int targetVersion,
            string sourceHash,
            int candidateFileCount)
        {
            SourceVersion = sourceVersion;
            TargetVersion = targetVersion;
            SourceHash = sourceHash;
            CandidateFileCount = candidateFileCount;
        }

        public int SourceVersion { get; }
        public int TargetVersion { get; }
        public string SourceHash { get; }
        public int CandidateFileCount { get; }
    }

    public sealed class ConfigWorkbookRefreshCandidateResult
    {
        internal ConfigWorkbookRefreshCandidateResult(string sourceHash, int candidateFileCount)
        {
            SourceHash = sourceHash;
            CandidateFileCount = candidateFileCount;
        }

        public string SourceHash { get; }
        public int CandidateFileCount { get; }
    }

    public sealed partial class ConfigPipelineService
    {
        public ConfigPipelinePreparedPlan Plan(
            string projectRoot,
            string profileRelativePath,
            string configSetId,
            string packageIdentity)
        {
            return PlanInternal(
                projectRoot,
                profileRelativePath,
                configSetId,
                packageIdentity,
                null);
        }

        private ConfigPipelinePreparedPlan PlanInternal(
            string projectRoot,
            string profileRelativePath,
            string configSetId,
            string packageIdentity,
            IReadOnlyDictionary<string, byte[]> workbookOverrides)
        {
            string root = ConfigPathGuard.NormalizeProjectRoot(projectRoot);
            string profilePath = ConfigPathGuard.NormalizeRelativePath(profileRelativePath);
            ConfigProjectProfile profile = ConfigProjectProfileParser.Parse(
                File.ReadAllBytes(ConfigPathGuard.ResolveInside(root, profilePath)));
            ConfigSetProfile set = profile.GetConfigSet(configSetId);
            string schemaAbsolute = ConfigPathGuard.ResolveInside(root, set.SchemaPath);
            ConfigSchema schema = ConfigSchemaParser.Parse(File.ReadAllBytes(schemaAbsolute));
            XlsxReadResult source = ReadWorkbooks(root, set, schema, workbookOverrides);
            ConfigPresetResolutionResult presetResolution = ConfigPresetResolver.Resolve(
                source.Document,
                schema,
                source.SourceMap);
            var diagnostics = new List<ConfigDiagnostic>(presetResolution.Diagnostics);
            ThrowIfErrors(diagnostics);
            var artifacts = new List<ConfigArtifact>();
            var effectiveValues = new List<ConfigEffectiveValue>();
            bool writeCode = true;
            foreach (ConfigTargetProfile target in set.Targets)
            {
                ConfigNormalizationResult normalized = ConfigSchemaNormalizer.Normalize(
                    presetResolution.Document,
                    schema,
                    target.Scope);
                diagnostics.AddRange(normalized.Diagnostics);
                if (!normalized.IsValid)
                {
                    continue;
                }

                var context = new ConfigValidationContext(target.Scope);
                diagnostics.AddRange(new ConfigReferenceValidator(schema).Validate(normalized.Document, context));
                foreach (IConfigValidator validator in ConfigMaintenanceRegistry.GetValidators(configSetId))
                {
                    diagnostics.AddRange(validator.Validate(normalized.Document, context));
                }

                ValidateAssets(
                    schema.Root,
                    normalized.Document.Root,
                    "$",
                    normalized.Document,
                    ConfigMaintenanceRegistry.GetAssetResolver(configSetId),
                    diagnostics);
                if (diagnostics.Any(value => value.Severity == ConfigDiagnosticSeverity.Error))
                {
                    continue;
                }

                effectiveValues.AddRange(ConfigEffectiveValueBuilder.Build(
                    target.Scope,
                    target.JsonPath,
                    normalized.Document,
                    schema,
                    presetResolution.SourceMap));

                artifacts.AddRange(new ConfigArtifactGenerator(
                    schema,
                    new ConfigArtifactGenerationOptions
                    {
                        ToolVersion = packageIdentity,
                        TargetScope = target.Scope,
                        JsonPath = target.JsonPath,
                        ManifestPath = target.ManifestPath,
                        SourceMapPath = target.SourceMapPath,
                        WorkshopSchemaPath = target.WorkshopSchemaPath,
                        CodePath = writeCode ? set.CodePath : null,
                        GeneratedNamespace = set.GeneratedNamespace,
                        RootClassName = set.RootClassName
                    },
                    presetResolution.SourceMap).Write(
                        normalized.Document,
                        new ConfigWriteContext(target.Scope, root)));
                writeCode = false;
            }

            diagnostics = EnrichErrorDiagnostics(diagnostics, source.SourceMap);
            ThrowIfErrors(diagnostics);
            if (workbookOverrides != null)
            {
                foreach (KeyValuePair<string, byte[]> workbook in workbookOverrides)
                {
                    artifacts.Add(new ConfigArtifact(workbook.Key, workbook.Value));
                }
            }

            AddRequiredUnityMetas(root, configSetId, artifacts);
            EnsureUniqueArtifacts(artifacts);
            var inputs = new List<string> { profilePath, set.SchemaPath };
            inputs.AddRange(set.Workbooks.Select(workbook => workbook.Path));
            inputs.AddRange(artifacts
                .Where(artifact => artifact.RelativePath.StartsWith("Assets/", StringComparison.Ordinal) &&
                                   !artifact.RelativePath.EndsWith(".meta", StringComparison.Ordinal))
                .Select(artifact => artifact.RelativePath + ".meta")
                .Where(meta => File.Exists(ConfigPathGuard.ResolveInside(root, meta))));
            ConfigPipelinePlan plan = new ConfigPipelinePlanBuilder().Build(
                root,
                configSetId,
                packageIdentity,
                inputs,
                artifacts);
            var valueDiffs = new List<ConfigValueDiff>();
            foreach (ConfigTargetProfile target in set.Targets)
            {
                ConfigArtifact artifact = artifacts.Single(value => value.RelativePath == target.JsonPath);
                string absolute = ConfigPathGuard.ResolveInside(root, target.JsonPath);
                ConfigNode before = File.Exists(absolute)
                    ? ConfigJsonParser.Parse(File.ReadAllBytes(absolute))
                    : null;
                ConfigNode after = ConfigJsonParser.Parse(artifact.Content);
                valueDiffs.AddRange(ConfigDocumentDiff.Compare(target.JsonPath, before, after));
            }

            return new ConfigPipelinePreparedPlan(
                plan,
                artifacts,
                diagnostics,
                valueDiffs,
                effectiveValues);
        }

        public bool Check(
            string projectRoot,
            string profileRelativePath,
            string configSetId,
            string packageIdentity)
        {
            return Plan(projectRoot, profileRelativePath, configSetId, packageIdentity).Plan.IsCurrent;
        }

        public ConfigApplyResult Apply(
            string projectRoot,
            string profileRelativePath,
            string configSetId,
            string packageIdentity)
        {
            ConfigPipelinePreparedPlan prepared = Plan(
                projectRoot,
                profileRelativePath,
                configSetId,
                packageIdentity);
            return new ConfigTransactionalApplier().Apply(
                projectRoot,
                prepared.Plan,
                packageIdentity,
                prepared.Artifacts,
                () => Check(projectRoot, profileRelativePath, configSetId, packageIdentity));
        }

        public ConfigApplyResult ApplyExpectedPlan(
            string projectRoot,
            string profileRelativePath,
            string configSetId,
            string packageIdentity,
            string expectedPlanId)
        {
            if (string.IsNullOrWhiteSpace(expectedPlanId))
            {
                throw new ArgumentException("Expected Plan ID is required.", nameof(expectedPlanId));
            }

            ConfigPipelinePreparedPlan prepared = Plan(
                projectRoot,
                profileRelativePath,
                configSetId,
                packageIdentity);
            if (!string.Equals(prepared.Plan.PlanId, expectedPlanId, StringComparison.Ordinal))
            {
                throw new ConfigPlanStaleException("CONFIG_PLAN_CHANGED_REPLAN_REQUIRED");
            }

            return new ConfigTransactionalApplier().Apply(
                projectRoot,
                prepared.Plan,
                packageIdentity,
                prepared.Artifacts,
                () => Check(projectRoot, profileRelativePath, configSetId, packageIdentity));
        }

        private static void RequireMinimalAuthoringPolicy(ConfigSchema schema)
        {
            if (schema.AuthoringPolicyVersion < 2)
                throw new InvalidOperationException("CONFIG_MINIMAL_AUTHORING_POLICY_REQUIRED: New and upgraded authoring templates require policy version 2 with explicit table and field visibility. Existing legacy reads and same-schema refreshes remain supported.");
        }

        public void WriteTemplates(
            string projectRoot,
            string profileRelativePath,
            string configSetId,
            string outputDirectory)
        {
            string root = ConfigPathGuard.NormalizeProjectRoot(projectRoot);
            ConfigProjectProfile profile = ConfigProjectProfileParser.Parse(File.ReadAllBytes(
                ConfigPathGuard.ResolveInside(root, profileRelativePath)));
            ConfigSetProfile set = profile.GetConfigSet(configSetId);
            ConfigSchema schema = ConfigSchemaParser.Parse(File.ReadAllBytes(
                ConfigPathGuard.ResolveInside(root, set.SchemaPath)));
            ValidateWorkbookOwnership(set, schema);
            RequireMinimalAuthoringPolicy(schema);
            Directory.CreateDirectory(outputDirectory);
            foreach (ConfigWorkbookProfile workbook in set.Workbooks)
            {
                string destination = Path.Combine(outputDirectory, Path.GetFileName(workbook.Path));
                using (FileStream stream = File.Create(destination))
                {
                    new XlsxConfigWorkbookWriter().WriteTemplate(
                        stream,
                        schema,
                        configSetId,
                        null,
                        null,
                        workbook.Tables,
                        workbook.AuthoringSheets,
                        set.UsesMacroEnabledWorkbooks,
                        workbook.ProtectedRecordIds,
                        set.UsesAuthoringOperations);
                }
            }
        }

        public ConfigWorkbookRefreshCandidateResult ExportWorkbookRefreshCandidate(
            string projectRoot,
            string profileRelativePath,
            string configSetId,
            string outputDirectory)
        {
            string root = ConfigPathGuard.NormalizeProjectRoot(projectRoot);
            ConfigProjectProfile profile = ConfigProjectProfileParser.Parse(File.ReadAllBytes(
                ConfigPathGuard.ResolveInside(root, profileRelativePath)));
            ConfigSetProfile set = profile.GetConfigSet(configSetId);
            ConfigSchema schema = ConfigSchemaParser.Parse(File.ReadAllBytes(
                ConfigPathGuard.ResolveInside(root, set.SchemaPath)));
            XlsxReadResult source = ReadWorkbooks(root, set, schema);
            byte[] sourceBytes = CanonicalJsonWriter.WriteUtf8(source.Document.Root);
            string sourceHash = ConfigHash.Sha256(sourceBytes);
            if (string.IsNullOrWhiteSpace(outputDirectory))
            {
                throw new ArgumentException("Workbook refresh candidate output directory is required.",
                    nameof(outputDirectory));
            }

            string output = Path.GetFullPath(outputDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (Directory.Exists(output) || File.Exists(output))
            {
                throw new InvalidOperationException(
                    "Workbook refresh candidate output directory must not already exist.");
            }

            string parent = Path.GetDirectoryName(output);
            string outputName = Path.GetFileName(output);
            if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(outputName))
            {
                throw new InvalidOperationException(
                    "Workbook refresh candidate output directory requires a parent directory.");
            }

            Directory.CreateDirectory(parent);
            string staging = Path.Combine(
                parent,
                "." + outputName + ".staging." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            var candidates = new Dictionary<ConfigWorkbookProfile, string>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (ConfigWorkbookProfile workbook in set.Workbooks)
                {
                    string name = CandidateWorkbookName(workbook, set);
                    if (!names.Add(name))
                    {
                        throw new InvalidOperationException("Candidate workbook names must be unique.");
                    }

                    string candidatePath = Path.Combine(staging, name);
                    candidates.Add(workbook, candidatePath);
                    XlsxConfigWorkbookSourcePreservingWriter.WriteCandidate(
                        ConfigPathGuard.ResolveInside(root, workbook.Path),
                        candidatePath,
                        schema,
                        configSetId,
                        source.Document,
                        sourceHash,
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
                    workbook => Path.Combine(output, Path.GetFileName(candidates[workbook])));
                byte[] roundTripBytes = CanonicalJsonWriter.WriteUtf8(roundTrip.Document.Root);
                if (!sourceBytes.SequenceEqual(roundTripBytes))
                {
                    throw new InvalidDataException("CONFIG_WORKBOOK_REFRESH_DATA_MISMATCH");
                }

                Directory.Move(staging, output);

                return new ConfigWorkbookRefreshCandidateResult(sourceHash, candidates.Count);
            }
            catch
            {
                if (Directory.Exists(staging))
                {
                    Directory.Delete(staging, true);
                }

                throw;
            }
        }
    }

    public sealed class ConfigPipelineValidationException : Exception
    {
        public ConfigPipelineValidationException(IReadOnlyList<ConfigDiagnostic> diagnostics)
            : base(string.Join(Environment.NewLine, diagnostics.Select(value => value.Code + ": " + value.Message)))
        {
            Diagnostics = diagnostics;
        }

        public IReadOnlyList<ConfigDiagnostic> Diagnostics { get; }
    }
}
