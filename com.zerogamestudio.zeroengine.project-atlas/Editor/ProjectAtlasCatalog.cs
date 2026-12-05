using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace ZeroEngine.ProjectAtlas
{
    public static partial class ProjectAtlasCatalogLoader
    {
        public const int SchemaVersion = 1;
        public const int ModuleSchemaVersion = 2;
        public const string CacheIndexPath = ".zeroengine/project-atlas/system-routing-index.md";
        public const string RootCatalogPath = "docs/architecture/project-atlas.json";
        public const string GeneratedIndexPath = "docs/architecture/system-routing-index.md";

        private const string FragmentDirectory = "docs/architecture/project-atlas/";

        private static Type[] _cachedResolverTypes;
        private static Type[] _cachedCoverageProviderTypes;

        private static readonly Regex StableIdPattern =
            new Regex("^[a-z0-9]+(?:[._-][a-z0-9]+)*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly HashSet<string> Lifecycles =
            new HashSet<string>(new[] { "active", "experimental", "retiring", "retired" }, StringComparer.Ordinal);

        private static readonly HashSet<string> Ownerships =
            new HashSet<string>(new[] { "framework", "project", "mixed", "vendor" }, StringComparer.Ordinal);

        private static readonly HashSet<string> RelationKinds =
            new HashSet<string>(new[] { "depends-on", "feeds", "adapts", "extends", "validates" }, StringComparer.Ordinal);

        private static readonly string[] RequiredProjectCoverageDimensions =
        {
            "runtime-assemblies",
            "config-sets",
            "validation-lanes"
        };

        public static ProjectAtlasGraph LoadProject(string projectRoot)
        {
            return LoadProject(projectRoot, null, null, true);
        }

        public static ProjectAtlasGraph LoadProject(
            string projectRoot,
            IEnumerable<Type> resolverTypes,
            IEnumerable<Type> coverageProviderTypes,
            bool validateCoverage)
        {
            return LoadCore(projectRoot, resolverTypes, coverageProviderTypes, validateCoverage, true);
        }

        // No Editor or project extensions are required to read authored navigation.
        // Full reference resolution and coverage remain the Editor verification gate.
        public static ProjectAtlasGraph LoadAuthoringProject(string projectRoot) =>
            LoadCore(projectRoot, Array.Empty<Type>(), Array.Empty<Type>(), false, false);

        private static ProjectAtlasGraph LoadCore(string projectRoot, IEnumerable<Type> resolverTypes,
            IEnumerable<Type> coverageProviderTypes, bool validateCoverage, bool resolveReferences)
        {
            string normalizedRoot = NormalizeRoot(projectRoot);
            var diagnostics = new List<ProjectAtlasDiagnostic>();
            var references = new List<ProjectAtlasReference>();
            var systems = new List<ProjectAtlasSystem>();
            var exclusions = new List<ProjectAtlasCoverageExclusion>();
            var resolutions = new Dictionary<string, ProjectAtlasReferenceResolution>(StringComparer.Ordinal);
            var coverage = new List<ProjectAtlasCoverageItem>();

            if (string.IsNullOrEmpty(normalizedRoot))
            {
                diagnostics.Add(Error("invalid-project-root", "项目根路径无效。"));
                return EmptyGraph(projectRoot, diagnostics);
            }

            string rootPath;
            try
            {
                rootPath = ResolveSafeProjectPath(normalizedRoot, RootCatalogPath, false);
            }
            catch (Exception exception)
            {
                diagnostics.Add(Error("invalid-root-path", exception.Message, RootCatalogPath));
                return EmptyGraph(normalizedRoot, diagnostics);
            }

            if (!File.Exists(rootPath))
            {
                diagnostics.Add(Warning(
                    "catalog-not-configured",
                    "项目尚未接入 Project Atlas；未找到 " + RootCatalogPath + "。",
                    RootCatalogPath));
                return EmptyGraph(normalizedRoot, diagnostics);
            }

            RootData root;
            try
            {
                root = ReadStrict<RootData>(rootPath);
            }
            catch (Exception exception)
            {
                diagnostics.Add(Error("invalid-root-json", exception.Message, RootCatalogPath));
                return EmptyGraph(normalizedRoot, diagnostics);
            }

            if (root.schemaVersion != SchemaVersion && root.schemaVersion != ModuleSchemaVersion)
            {
                diagnostics.Add(Error(
                    "unsupported-schema-version",
                    "不支持的 Project Atlas schemaVersion：" + root.schemaVersion + "。",
                    RootCatalogPath,
                    "schemaVersion"));
                return EmptyGraph(normalizedRoot, diagnostics);
            }

            ProjectAtlasProject project = ValidateProject(root.project, diagnostics);
            if (project == null)
                return EmptyGraph(normalizedRoot, diagnostics);

            ReadExclusions(root.coverageExclusions, exclusions, diagnostics);
            var sourcePaths = DiscoverSources(normalizedRoot, root, diagnostics);
            string fingerprint = SourceFingerprint(normalizedRoot, sourcePaths, diagnostics);
            ReadFragments(normalizedRoot, sourcePaths, references, systems, diagnostics, root.schemaVersion);
            ValidateCombinedGraph(project, references, systems, diagnostics);

            if (resolveReferences && !diagnostics.Any(item => item.Severity == ProjectAtlasDiagnosticSeverity.Error))
            {
                ProjectAtlasContext context = new ProjectAtlasContext(normalizedRoot, project.Id);
                ResolveReferences(
                    context,
                    references,
                    resolverTypes ?? GetCachedResolverTypes(),
                    resolutions,
                    diagnostics);
                if (validateCoverage)
                {
                    EvaluateCoverage(
                        context,
                        references,
                        systems,
                        exclusions,
                        coverageProviderTypes ?? GetCachedCoverageProviderTypes(),
                        coverage,
                        diagnostics);
                }
            }

            if (fingerprint != SourceFingerprint(normalizedRoot, DiscoverSources(normalizedRoot, root, diagnostics), diagnostics))
                diagnostics.Add(Error("sources-changed-during-read", "Atlas sources changed during read; retry from a stable source snapshot."));
            return new ProjectAtlasGraph(
                normalizedRoot,
                project,
                systems,
                references,
                resolutions,
                coverage,
                diagnostics,
                exclusions,
                root.schemaVersion == ModuleSchemaVersion, fingerprint);
        }

        public static string ResolveSafeProjectPath(string projectRoot, string relativePath, bool mustExist)
        {
            string normalizedRoot = NormalizeRoot(projectRoot);
            if (string.IsNullOrEmpty(normalizedRoot))
                throw new ArgumentException("项目根路径无效。", nameof(projectRoot));
            if (string.IsNullOrWhiteSpace(relativePath))
                throw new ArgumentException("项目相对路径不能为空。", nameof(relativePath));
            if (Path.IsPathRooted(relativePath) ||
                (relativePath.Length >= 2 && char.IsLetter(relativePath[0]) && relativePath[1] == ':'))
                throw new InvalidOperationException("Project Atlas 路径不得是绝对路径：" + relativePath);
            if (relativePath.IndexOf('\\') >= 0)
                throw new InvalidOperationException("Project Atlas 路径必须使用 /：" + relativePath);

            string[] segments = relativePath.Split('/');
            if (segments.Any(segment => string.IsNullOrWhiteSpace(segment) || segment == "." || segment == ".."))
                throw new InvalidOperationException("Project Atlas 路径包含空段、. 或 ..：" + relativePath);

            string candidate = Path.GetFullPath(Path.Combine(normalizedRoot, Path.Combine(segments)));
            string rootPrefix = normalizedRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                                Path.DirectorySeparatorChar;
            if (!candidate.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Project Atlas 路径越过项目根：" + relativePath);

            string current = normalizedRoot;
            foreach (string segment in segments)
            {
                current = Path.Combine(current, segment);
                if (!File.Exists(current) && !Directory.Exists(current))
                    break;
                FileAttributes attributes = File.GetAttributes(current);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("Project Atlas 路径不得经过符号链接或重解析点：" + relativePath);
            }

            if (mustExist && !File.Exists(candidate) && !Directory.Exists(candidate))
                throw new FileNotFoundException("Project Atlas 路径不存在：" + relativePath, candidate);
            return candidate;
        }

        private static ProjectAtlasGraph EmptyGraph(string projectRoot, IEnumerable<ProjectAtlasDiagnostic> diagnostics)
        {
            return new ProjectAtlasGraph(
                projectRoot,
                null,
                Array.Empty<ProjectAtlasSystem>(),
                Array.Empty<ProjectAtlasReference>(),
                new Dictionary<string, ProjectAtlasReferenceResolution>(),
                Array.Empty<ProjectAtlasCoverageItem>(),
                diagnostics,
                Array.Empty<ProjectAtlasCoverageExclusion>());
        }

        private static ProjectAtlasProject ValidateProject(ProjectData data, ICollection<ProjectAtlasDiagnostic> diagnostics)
        {
            if (data == null)
            {
                diagnostics.Add(Error("missing-project", "project 对象必填。", RootCatalogPath, "project"));
                return null;
            }

            ValidateStableId(data.id, "project.id", RootCatalogPath, diagnostics);
            RequireText(data.displayName, "project.displayName", RootCatalogPath, diagnostics);
            RequireText(data.summary, "project.summary", RootCatalogPath, diagnostics);
            ValidateStableId(data.rootAgentRule, "project.rootAgentRule", RootCatalogPath, diagnostics);
            if (diagnostics.Any(item => item.Severity == ProjectAtlasDiagnosticSeverity.Error))
                return null;
            return new ProjectAtlasProject(data.id.Trim(), data.displayName.Trim(), data.summary.Trim(), data.rootAgentRule.Trim());
        }

        private static void ReadExclusions(
            CoverageExclusionData[] data,
            ICollection<ProjectAtlasCoverageExclusion> exclusions,
            ICollection<ProjectAtlasDiagnostic> diagnostics)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (CoverageExclusionData item in data ?? Array.Empty<CoverageExclusionData>())
            {
                if (item == null)
                {
                    diagnostics.Add(Error("invalid-coverage-exclusion", "coverageExclusions 不能包含 null。", RootCatalogPath));
                    continue;
                }
                RequireText(item.kind, "coverageExclusions.kind", RootCatalogPath, diagnostics);
                RequireText(item.target, "coverageExclusions.target", RootCatalogPath, diagnostics);
                RequireText(item.reason, "coverageExclusions.reason", RootCatalogPath, diagnostics);
                string key = (item.kind ?? string.Empty).Trim() + "\n" + (item.target ?? string.Empty).Trim();
                if (!keys.Add(key))
                    diagnostics.Add(Error("duplicate-coverage-exclusion", "重复的 coverage exclusion：" + key.Replace('\n', '/'), RootCatalogPath));
                exclusions.Add(new ProjectAtlasCoverageExclusion(
                    (item.kind ?? string.Empty).Trim(),
                    (item.target ?? string.Empty).Trim(),
                    (item.reason ?? string.Empty).Trim()));
            }
        }

        private static string SourceFingerprint(string root, string[] sources,
            ICollection<ProjectAtlasDiagnostic> diagnostics)
        {
            try
            {
                using (var sha = SHA256.Create())
                using (var stream = new MemoryStream())
                using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
                {
                    foreach (string source in new[] { RootCatalogPath }.Concat(sources ?? Array.Empty<string>()).OrderBy(x => x, StringComparer.Ordinal))
                    {
                        writer.Write(source ?? string.Empty);
                        byte[] bytes = File.ReadAllBytes(ResolveSafeProjectPath(root, source, true));
                        writer.Write(bytes.Length); writer.Write(bytes);
                    }
                    writer.Flush();
                    return BitConverter.ToString(sha.ComputeHash(stream.ToArray())).Replace("-", "").ToLowerInvariant();
                }
            }
            catch (Exception exception)
            {
                diagnostics.Add(Error("invalid-source-snapshot", exception.Message));
                return string.Empty;
            }
        }

        private static string[] DiscoverSources(string projectRoot, RootData root,
            ICollection<ProjectAtlasDiagnostic> diagnostics)
        {
            if (root.schemaVersion == SchemaVersion)
            {
                if (root.sourceDirectories != null)
                    diagnostics.Add(Error("unsupported-source-directories", "sourceDirectories requires schemaVersion 2."));
                return root.sources;
            }
            var sources = new List<string>(root.sources ?? Array.Empty<string>());
            var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string directory in root.sourceDirectories ?? Array.Empty<string>())
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(directory) ||
                        !directory.StartsWith(FragmentDirectory, StringComparison.Ordinal) ||
                        directory.EndsWith("/", StringComparison.Ordinal) || !roots.Add(directory))
                        throw new InvalidOperationException("Directory must be unique and below " + FragmentDirectory);
                    string absolute = ResolveSafeProjectPath(projectRoot, directory, true);
                    var pending = new Stack<string>();
                    pending.Push(absolute);
                    while (pending.Count > 0)
                    {
                        string current = pending.Pop();
                        // Validate before traversal: do not follow linked directories or files.
                        ResolveSafeProjectPath(projectRoot, MakeRelativePath(projectRoot, current), true);
                        foreach (string file in Directory.GetFiles(current, "*.atlas.json", SearchOption.TopDirectoryOnly))
                        {
                            string relative = MakeRelativePath(projectRoot, file);
                            ResolveSafeProjectPath(projectRoot, relative, true);
                            sources.Add(relative);
                        }
                        foreach (string child in Directory.GetDirectories(current)) pending.Push(child);
                    }
                }
                catch (Exception exception)
                {
                    diagnostics.Add(Error("invalid-source-directory", exception.Message, RootCatalogPath, directory));
                }
            }
            return sources.OrderBy(path => path, StringComparer.Ordinal).ToArray();
        }

        private static void ReadFragments(
            string projectRoot,
            string[] sourcePaths,
            ICollection<ProjectAtlasReference> references,
            ICollection<ProjectAtlasSystem> systems,
            ICollection<ProjectAtlasDiagnostic> diagnostics,
            int schemaVersion)
        {
            if (sourcePaths == null || sourcePaths.Length == 0)
            {
                diagnostics.Add(Error("missing-sources", "sources 至少需要一个显式领域碎片。", RootCatalogPath, "sources"));
                return;
            }

            var definitions = new List<KeyValuePair<string, SystemData>>();
            var contributions = new List<KeyValuePair<string, ContributionData>>();
            var ordinalPaths = new HashSet<string>(StringComparer.Ordinal);
            var caseFoldedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int sourceIndex = 0; sourceIndex < sourcePaths.Length; sourceIndex++)
            {
                string sourcePath = (sourcePaths[sourceIndex] ?? string.Empty).Trim();
                if (!ordinalPaths.Add(sourcePath) || !caseFoldedPaths.Add(sourcePath))
                {
                    diagnostics.Add(Error(
                        "duplicate-source",
                        "sources 包含重复或仅大小写不同的路径：" + sourcePath,
                        RootCatalogPath,
                        "sources[" + sourceIndex + "]"));
                    continue;
                }

                string fragmentName = sourcePath.StartsWith(FragmentDirectory, StringComparison.Ordinal)
                    ? sourcePath.Substring(FragmentDirectory.Length)
                    : string.Empty;
                if (string.IsNullOrEmpty(fragmentName) ||
                    (schemaVersion == SchemaVersion && fragmentName.IndexOf('/') >= 0) ||
                    !fragmentName.EndsWith(".json", StringComparison.Ordinal))
                {
                    diagnostics.Add(Error(
                        "invalid-source-location",
                        "sources 只能显式引用 docs/architecture/project-atlas/*.json：" + sourcePath,
                        RootCatalogPath,
                        "sources[" + sourceIndex + "]"));
                    continue;
                }

                string absolutePath;
                try
                {
                    absolutePath = ResolveSafeProjectPath(projectRoot, sourcePath, true);
                }
                catch (Exception exception)
                {
                    diagnostics.Add(Error("invalid-source-path", exception.Message, sourcePath));
                    continue;
                }

                FragmentData fragment;
                try
                {
                    fragment = ReadStrict<FragmentData>(absolutePath);
                }
                catch (Exception exception)
                {
                    diagnostics.Add(Error("invalid-fragment-json", exception.Message, sourcePath));
                    continue;
                }

                if (fragment.schemaVersion != SchemaVersion)
                {
                    diagnostics.Add(Error(
                        "unsupported-fragment-schema-version",
                        "领域碎片 schemaVersion 必须是 1。",
                        sourcePath,
                        "schemaVersion"));
                    continue;
                }

                ReadReferences(fragment.references, sourcePath, references, diagnostics);
                foreach (var definition in fragment.systems ?? Array.Empty<SystemData>())
                    definitions.Add(new KeyValuePair<string, SystemData>(sourcePath, definition));
                if (schemaVersion == SchemaVersion && fragment.contributions != null)
                    diagnostics.Add(Error("unsupported-contributions", "contributions requires root schemaVersion 2.", sourcePath));
                else foreach (var contribution in fragment.contributions ?? Array.Empty<ContributionData>())
                    contributions.Add(new KeyValuePair<string, ContributionData>(sourcePath, contribution));
            }
            var contributionIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in contributions.OrderBy(value => value.Value?.id, StringComparer.Ordinal))
            {
                var contribution = pair.Value;
                if (contribution == null) { diagnostics.Add(Error("invalid-contribution", "null contribution", pair.Key)); continue; }
                ValidateStableId(contribution.id, "contributions.id", pair.Key, diagnostics);
                if (!contributionIds.Add(contribution.id ?? string.Empty))
                    diagnostics.Add(Error("duplicate-contribution-id", contribution.id, pair.Key));
                var targets = definitions.Where(value => value.Value?.id == contribution.systemId).ToArray();
                if (targets.Length != 1 || targets[0].Value?.program == null)
                { diagnostics.Add(Error("invalid-contribution-owner", contribution.systemId, pair.Key)); continue; }
                var program = targets[0].Value.program;
                program.entryRefs = Append(program.entryRefs, contribution.entryRefs);
                program.structureRefs = Append(program.structureRefs, contribution.structureRefs);
                program.verificationRefs = Append(program.verificationRefs, contribution.verificationRefs);
                program.dataFlow = Append(program.dataFlow, contribution.dataFlow);
            }
            foreach (var pair in definitions) ReadSystems(new[] { pair.Value }, pair.Key, systems, diagnostics);
        }

        private static string[] Append(string[] original, string[] contribution) =>
            (original ?? Array.Empty<string>()).Concat(contribution ?? Array.Empty<string>()).Distinct(StringComparer.Ordinal).ToArray();

        private static void ReadReferences(
            ReferenceData[] data,
            string sourcePath,
            ICollection<ProjectAtlasReference> references,
            ICollection<ProjectAtlasDiagnostic> diagnostics)
        {
            foreach (ReferenceData item in data ?? Array.Empty<ReferenceData>())
            {
                if (item == null)
                {
                    diagnostics.Add(Error("invalid-reference", "references 不能包含 null。", sourcePath));
                    continue;
                }
                ValidateStableId(item.id, "references.id", sourcePath, diagnostics);
                ValidateStableId(item.kind, "references.kind", sourcePath, diagnostics);
                RequireText(item.target, "references.target", sourcePath, diagnostics);
                RequireText(item.displayName, "references.displayName", sourcePath, diagnostics);
                if (!string.IsNullOrWhiteSpace(item.coverageOwnerSystemId))
                    ValidateStableId(item.coverageOwnerSystemId, "references.coverageOwnerSystemId", sourcePath, diagnostics);
                references.Add(new ProjectAtlasReference(
                    Trim(item.id),
                    Trim(item.kind),
                    Trim(item.target),
                    Trim(item.displayName),
                    item.required,
                    Trim(item.coverageOwnerSystemId),
                    sourcePath));
            }
        }

        private static void ReadSystems(
            SystemData[] data,
            string sourcePath,
            ICollection<ProjectAtlasSystem> systems,
            ICollection<ProjectAtlasDiagnostic> diagnostics)
        {
            foreach (SystemData item in data ?? Array.Empty<SystemData>())
            {
                if (item == null)
                {
                    diagnostics.Add(Error("invalid-system", "systems 不能包含 null。", sourcePath));
                    continue;
                }

                ValidateStableId(item.id, "systems.id", sourcePath, diagnostics);
                RequireText(item.displayName, "systems.displayName", sourcePath, diagnostics);
                RequireText(item.summary, "systems.summary", sourcePath, diagnostics);
                ValidateStableId(item.category, "systems.category", sourcePath, diagnostics);
                if (!Lifecycles.Contains(Trim(item.lifecycle)))
                    diagnostics.Add(Error("invalid-lifecycle", "未知 lifecycle：" + item.lifecycle, sourcePath, "systems.lifecycle"));
                if (!Ownerships.Contains(Trim(item.ownership)))
                    diagnostics.Add(Error("invalid-ownership", "未知 ownership：" + item.ownership, sourcePath, "systems.ownership"));
                if (item.ownerRoles == null || item.ownerRoles.All(string.IsNullOrWhiteSpace))
                    diagnostics.Add(Error("missing-owner-role", "系统至少需要一个 ownerRoles。", sourcePath, "systems.ownerRoles"));
                if (item.team == null || item.program == null || item.agent == null)
                    diagnostics.Add(Error("missing-projection", "系统必须同时声明 team、program 和 agent。", sourcePath, "systems"));

                ProjectAtlasTeamProjection team = ReadTeam(item, sourcePath, diagnostics);
                ProjectAtlasProgramProjection program = ReadProgram(item, sourcePath, diagnostics);
                ProjectAtlasAgentProjection agent = ReadAgent(item, sourcePath, diagnostics);
                ProjectAtlasRelation[] relations = ReadRelations(item.relations, sourcePath, diagnostics);

                systems.Add(new ProjectAtlasSystem(
                    Trim(item.id),
                    Trim(item.displayName),
                    Trim(item.summary),
                    Trim(item.category),
                    item.order,
                    Clean(item.keywords),
                    Clean(item.ownerRoles),
                    Trim(item.lifecycle),
                    Trim(item.ownership),
                    team,
                    program,
                    agent,
                    relations,
                    sourcePath));
            }
        }

        private static ProjectAtlasTeamProjection ReadTeam(
            SystemData system,
            string sourcePath,
            ICollection<ProjectAtlasDiagnostic> diagnostics)
        {
            TeamData data = system.team;
            if (data == null)
                return new ProjectAtlasTeamProjection(string.Empty, null, null, string.Empty, string.Empty, null, null);
            string purpose = string.IsNullOrWhiteSpace(data.purpose) ? system.summary : data.purpose;
            if (data.audiences == null || data.audiences.All(string.IsNullOrWhiteSpace))
                diagnostics.Add(Error("missing-team-audience", "team.audiences 至少需要一项。", sourcePath));
            if (data.workflows == null || data.workflows.All(string.IsNullOrWhiteSpace))
                diagnostics.Add(Error("missing-team-workflow", "team.workflows 至少需要一项。", sourcePath));
            if (Trim(data.configurationMode) == "none" && string.IsNullOrWhiteSpace(data.configurationReason))
                diagnostics.Add(Error("missing-configuration-reason", "configurationMode=none 时必须说明原因。", sourcePath));
            if (Trim(data.configurationMode) != "none" && Trim(data.configurationMode) != "owned")
                diagnostics.Add(Error("invalid-configuration-mode", "configurationMode 只允许 owned 或 none。", sourcePath));
            return new ProjectAtlasTeamProjection(
                Trim(purpose),
                Clean(data.audiences),
                Clean(data.workflows),
                Trim(data.configurationMode),
                Trim(data.configurationReason),
                Clean(data.configurationRefs),
                Clean(data.diagnosticRefs));
        }

        private static ProjectAtlasProgramProjection ReadProgram(
            SystemData system,
            string sourcePath,
            ICollection<ProjectAtlasDiagnostic> diagnostics)
        {
            ProgramData data = system.program;
            if (data == null)
                return new ProjectAtlasProgramProjection(null, null, null, null);
            string[] entryRefs = Clean(data.entryRefs);
            string[] structureRefs = Clean(data.structureRefs);
            string[] verificationRefs = Clean(data.verificationRefs);
            string lifecycle = Trim(system.lifecycle);
            if ((lifecycle == "active" || lifecycle == "experimental") &&
                entryRefs.Length == 0 && structureRefs.Length == 0)
            {
                diagnostics.Add(Error("missing-program-route", "active/experimental 系统至少需要一个程序入口或结构引用。", sourcePath));
            }
            return new ProjectAtlasProgramProjection(entryRefs, structureRefs, Clean(data.dataFlow), verificationRefs);
        }

        private static ProjectAtlasAgentProjection ReadAgent(
            SystemData system,
            string sourcePath,
            ICollection<ProjectAtlasDiagnostic> diagnostics)
        {
            AgentData data = system.agent;
            if (data == null)
                return new ProjectAtlasAgentProjection(null, string.Empty, null, null);
            string[] readFirst = Clean(data.readFirstRefs);
            string[] verification = Clean(data.verificationRefs);
            string lifecycle = Trim(system.lifecycle);
            if ((lifecycle == "active" || lifecycle == "experimental") && readFirst.Length == 0)
                diagnostics.Add(Error("missing-agent-rule", "active/experimental 系统必须声明 agent.readFirstRefs。", sourcePath));
            if ((lifecycle == "active" || lifecycle == "experimental") && verification.Length == 0)
                diagnostics.Add(Error("missing-agent-verification", "active/experimental 系统必须声明 agent.verificationRefs。", sourcePath));
            RequireText(data.changeBoundary, "agent.changeBoundary", sourcePath, diagnostics);
            if (data.updateTriggers == null || data.updateTriggers.All(string.IsNullOrWhiteSpace))
                diagnostics.Add(Error("missing-update-trigger", "agent.updateTriggers 至少需要一项。", sourcePath));
            return new ProjectAtlasAgentProjection(readFirst, Trim(data.changeBoundary), verification, Clean(data.updateTriggers));
        }

        private static ProjectAtlasRelation[] ReadRelations(
            RelationData[] data,
            string sourcePath,
            ICollection<ProjectAtlasDiagnostic> diagnostics)
        {
            var result = new List<ProjectAtlasRelation>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (RelationData item in data ?? Array.Empty<RelationData>())
            {
                if (item == null)
                {
                    diagnostics.Add(Error("invalid-relation", "relations 不能包含 null。", sourcePath));
                    continue;
                }
                if (!RelationKinds.Contains(Trim(item.kind)))
                    diagnostics.Add(Error("invalid-relation-kind", "未知 relation kind：" + item.kind, sourcePath));
                ValidateStableId(item.targetSystemId, "relations.targetSystemId", sourcePath, diagnostics);
                string key = Trim(item.kind) + "\n" + Trim(item.targetSystemId);
                if (!keys.Add(key))
                    diagnostics.Add(Error("duplicate-relation", "重复关系：" + key.Replace('\n', '/'), sourcePath));
                result.Add(new ProjectAtlasRelation(Trim(item.kind), Trim(item.targetSystemId)));
            }
            return result.ToArray();
        }

        private static void ValidateCombinedGraph(
            ProjectAtlasProject project,
            IReadOnlyCollection<ProjectAtlasReference> references,
            IReadOnlyCollection<ProjectAtlasSystem> systems,
            ICollection<ProjectAtlasDiagnostic> diagnostics)
        {
            foreach (IGrouping<string, ProjectAtlasReference> group in references.GroupBy(item => item.Id, StringComparer.Ordinal))
            {
                if (group.Count() > 1)
                    diagnostics.Add(Error("duplicate-reference-id", "重复 reference id：" + group.Key, group.First().SourcePath));
            }
            foreach (IGrouping<string, ProjectAtlasSystem> group in systems.GroupBy(item => item.Id, StringComparer.Ordinal))
            {
                if (group.Count() > 1)
                    diagnostics.Add(Error("duplicate-system-id", "重复 system id：" + group.Key, group.First().SourcePath));
            }

            var referenceIds = new HashSet<string>(references.Select(item => item.Id), StringComparer.Ordinal);
            var systemIds = new HashSet<string>(systems.Select(item => item.Id), StringComparer.Ordinal);
            if (!referenceIds.Contains(project.RootAgentRule))
                diagnostics.Add(Error("missing-root-agent-rule", "project.rootAgentRule 未指向现有 reference：" + project.RootAgentRule, RootCatalogPath));

            foreach (ProjectAtlasSystem system in systems)
            {
                IEnumerable<string> allRefs = system.Team.ConfigurationRefs
                    .Concat(system.Team.DiagnosticRefs)
                    .Concat(system.Program.AllReferenceIds)
                    .Concat(system.Agent.ReadFirstRefs)
                    .Concat(system.Agent.VerificationRefs);
                foreach (string referenceId in allRefs.Distinct(StringComparer.Ordinal))
                {
                    if (!referenceIds.Contains(referenceId))
                        diagnostics.Add(Error("missing-reference-id", system.Id + " 引用了不存在的 reference：" + referenceId, system.SourcePath));
                }
                foreach (ProjectAtlasRelation relation in system.Relations)
                {
                    if (!systemIds.Contains(relation.TargetSystemId))
                        diagnostics.Add(Error("missing-relation-target", system.Id + " 的关系目标不存在：" + relation.TargetSystemId, system.SourcePath));
                }
            }

            foreach (ProjectAtlasReference reference in references.Where(item => !string.IsNullOrEmpty(item.CoverageOwnerSystemId)))
            {
                ProjectAtlasSystem owner = systems.FirstOrDefault(item => item.Id == reference.CoverageOwnerSystemId);
                if (owner == null)
                {
                    diagnostics.Add(Error("missing-coverage-owner", reference.Id + " 的 coverage owner 不存在：" + reference.CoverageOwnerSystemId, reference.SourcePath));
                    continue;
                }
                if (!owner.Program.AllReferenceIds.Contains(reference.Id, StringComparer.Ordinal))
                    diagnostics.Add(Error("coverage-owner-does-not-reference", owner.Id + " 未在 program 投影引用其负责的 " + reference.Id, reference.SourcePath));
            }
        }
    }
}
