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
        private static void ResolveReferences(
            ProjectAtlasContext context,
            IEnumerable<ProjectAtlasReference> references,
            IEnumerable<Type> resolverTypes,
            IDictionary<string, ProjectAtlasReferenceResolution> resolutions,
            ICollection<ProjectAtlasDiagnostic> diagnostics)
        {
            Dictionary<string, IProjectAtlasReferenceResolver> customResolvers = DiscoverResolvers(
                context.ProjectId,
                resolverTypes,
                diagnostics);
            foreach (ProjectAtlasReference reference in references)
            {
                ProjectAtlasReferenceResolution resolution;
                try
                {
                    resolution = ResolveBuiltIn(context, reference);
                    if (resolution == null && customResolvers.TryGetValue(reference.Kind, out IProjectAtlasReferenceResolver resolver))
                        resolution = resolver.Resolve(context, reference);
                    if (resolution == null)
                        resolution = new ProjectAtlasReferenceResolution(ProjectAtlasResolutionStatus.Missing, reference.Target, reference.Kind, "未注册对应 resolver。");
                }
                catch (Exception exception)
                {
                    resolution = new ProjectAtlasReferenceResolution(ProjectAtlasResolutionStatus.Missing, reference.Target, reference.Kind, exception.Message);
                    diagnostics.Add(Error("resolver-exception", reference.Id + " 解析失败：" + exception.Message, reference.SourcePath));
                }
                resolutions[reference.Id] = resolution;
                if (resolution.Status == ProjectAtlasResolutionStatus.Missing)
                {
                    diagnostics.Add(new ProjectAtlasDiagnostic(
                        reference.Required ? ProjectAtlasDiagnosticSeverity.Error : ProjectAtlasDiagnosticSeverity.Warning,
                        "unresolved-reference",
                        reference.DisplayName + " 未解析：" + (string.IsNullOrEmpty(resolution.Detail) ? reference.Target : resolution.Detail),
                        reference.SourcePath,
                        reference.Id));
                }
            }
        }

        private static Dictionary<string, IProjectAtlasReferenceResolver> DiscoverResolvers(
            string projectId,
            IEnumerable<Type> types,
            ICollection<ProjectAtlasDiagnostic> diagnostics)
        {
            var result = new Dictionary<string, IProjectAtlasReferenceResolver>(StringComparer.Ordinal);
            foreach (Type type in (types ?? Array.Empty<Type>()).Where(type => type != null).OrderBy(type => type.FullName, StringComparer.Ordinal))
            {
                if (type.IsAbstract || type.IsInterface || !typeof(IProjectAtlasReferenceResolver).IsAssignableFrom(type))
                    continue;
                var attribute = (ProjectAtlasReferenceResolverAttribute)Attribute.GetCustomAttribute(
                    type,
                    typeof(ProjectAtlasReferenceResolverAttribute),
                    false);
                if (attribute == null)
                {
                    diagnostics.Add(Error("resolver-missing-attribute", type.FullName + " 缺少 ProjectAtlasReferenceResolverAttribute。"));
                    continue;
                }
                if (!string.Equals(attribute.ProjectId, projectId, StringComparison.Ordinal))
                    continue;
                ValidateStableExtensionId(attribute.ResolverId, "resolverId", type.FullName, diagnostics);
                ValidateStableExtensionId(attribute.Kind, "resolver kind", type.FullName, diagnostics);
                if (IsBuiltInKind(attribute.Kind) || result.ContainsKey(attribute.Kind))
                {
                    diagnostics.Add(Error("duplicate-resolver-kind", "重复 resolver kind：" + attribute.Kind + "（" + type.FullName + "）"));
                    continue;
                }
                try
                {
                    result.Add(attribute.Kind, (IProjectAtlasReferenceResolver)Activator.CreateInstance(type));
                }
                catch (Exception exception)
                {
                    diagnostics.Add(Error("resolver-construction-failed", type.FullName + " 构造失败：" + exception.GetBaseException().Message));
                }
            }
            return result;
        }

        private static ProjectAtlasReferenceResolution ResolveBuiltIn(ProjectAtlasContext context, ProjectAtlasReference reference)
        {
            switch (reference.Kind)
            {
                case "path":
                case "doc":
                    return ResolvePath(context, reference);
                case "assembly":
                    return ResolveAssembly(context, reference);
                case "package":
                    return ResolvePackage(context, reference);
                case "dashboard-panel":
                    return ResolveDashboardPanel(context, reference);
                case "validation-lane":
                    return new ProjectAtlasReferenceResolution(
                        string.IsNullOrWhiteSpace(reference.Target) ? ProjectAtlasResolutionStatus.Missing : ProjectAtlasResolutionStatus.Resolved,
                        reference.Target,
                        "Project Atlas catalog",
                        string.IsNullOrWhiteSpace(reference.Target) ? "validation lane ID 为空。" : string.Empty);
                default:
                    return null;
            }
        }

        private static ProjectAtlasReferenceResolution ResolvePath(ProjectAtlasContext context, ProjectAtlasReference reference)
        {
            string absolutePath = ResolveSafeProjectPath(context.ProjectRoot, reference.Target, false);
            bool exists = File.Exists(absolutePath) || Directory.Exists(absolutePath);
            return new ProjectAtlasReferenceResolution(
                exists ? ProjectAtlasResolutionStatus.Resolved : ProjectAtlasResolutionStatus.Missing,
                reference.Target,
                reference.Target,
                exists ? string.Empty : "项目路径不存在。");
        }

        private static ProjectAtlasReferenceResolution ResolveAssembly(ProjectAtlasContext context, ProjectAtlasReference reference)
        {
            string absolutePath = ResolveSafeProjectPath(context.ProjectRoot, reference.Target, false);
            if (!File.Exists(absolutePath))
                return new ProjectAtlasReferenceResolution(ProjectAtlasResolutionStatus.Missing, reference.Target, reference.Target, "asmdef 不存在。");
            JObject data = ReadJObjectStrict(absolutePath);
            string name = (string)data["name"] ?? Path.GetFileNameWithoutExtension(reference.Target);
            string[] directReferences = data["references"] is JArray array
                ? array.Values<string>().Where(value => !string.IsNullOrWhiteSpace(value)).ToArray()
                : Array.Empty<string>();
            string detail = directReferences.Length == 0 ? "无直接程序集引用" : "直接引用：" + string.Join("、", directReferences);
            return new ProjectAtlasReferenceResolution(ProjectAtlasResolutionStatus.Resolved, name, reference.Target, detail);
        }

        private static ProjectAtlasReferenceResolution ResolvePackage(ProjectAtlasContext context, ProjectAtlasReference reference)
        {
            string manifestPath = ResolveSafeProjectPath(context.ProjectRoot, "Packages/manifest.json", false);
            if (!File.Exists(manifestPath))
                return new ProjectAtlasReferenceResolution(ProjectAtlasResolutionStatus.Missing, reference.Target, "Packages/manifest.json", "manifest.json 不存在。");
            JObject manifest = ReadJObjectStrict(manifestPath);
            JObject dependencies = manifest["dependencies"] as JObject;
            string packageId = (string)dependencies?[reference.Target];
            if (string.IsNullOrWhiteSpace(packageId))
                return new ProjectAtlasReferenceResolution(ProjectAtlasResolutionStatus.Missing, reference.Target, "Packages/manifest.json", "不是直接依赖。");

            string detail = "直接依赖";
            string lockPath = ResolveSafeProjectPath(context.ProjectRoot, "Packages/packages-lock.json", false);
            if (File.Exists(lockPath))
            {
                JObject lockData = ReadJObjectStrict(lockPath);
                JToken locked = lockData["dependencies"]?[reference.Target];
                string version = (string)locked?["version"];
                if (!string.IsNullOrWhiteSpace(version))
                    detail += "；lock=" + version;
            }
            return new ProjectAtlasReferenceResolution(ProjectAtlasResolutionStatus.Resolved, packageId, "Packages/manifest.json", detail);
        }

        private static ProjectAtlasReferenceResolution ResolveDashboardPanel(ProjectAtlasContext context, ProjectAtlasReference reference)
        {
            string[] parts = reference.Target.Split('/');
            if (parts.Length != 2 || parts.Any(string.IsNullOrWhiteSpace))
                return new ProjectAtlasReferenceResolution(ProjectAtlasResolutionStatus.Missing, reference.Target, "Dashboard descriptors", "目标必须是 moduleId/panelId。");
            string assetsPath = Path.Combine(context.ProjectRoot, "Assets");
            if (!Directory.Exists(assetsPath))
                return new ProjectAtlasReferenceResolution(ProjectAtlasResolutionStatus.Missing, reference.Target, "Assets/**/Editor/ZeroEngineDashboardModule.json", "Assets 目录不存在。");

            foreach (string descriptorPath in EnumerateProjectFiles(
                         context.ProjectRoot,
                         "Assets",
                         "ZeroEngineDashboardModule.json",
                         null))
            {
                JObject descriptor;
                try
                {
                    descriptor = ReadJObjectStrict(descriptorPath);
                }
                catch
                {
                    continue;
                }
                if (!string.Equals((string)descriptor["moduleId"], parts[0], StringComparison.Ordinal))
                    continue;
                JToken panel = (descriptor["panels"] as JArray)?.FirstOrDefault(item => string.Equals((string)item?["id"], parts[1], StringComparison.Ordinal));
                if (panel == null)
                    continue;
                string providerId = (string)panel["providerId"] ?? string.Empty;
                string relative = MakeRelativePath(context.ProjectRoot, descriptorPath);
                return new ProjectAtlasReferenceResolution(ProjectAtlasResolutionStatus.Resolved, reference.Target, relative, "provider=" + providerId);
            }
            return new ProjectAtlasReferenceResolution(ProjectAtlasResolutionStatus.Missing, reference.Target, "Assets/**/Editor/ZeroEngineDashboardModule.json", "未找到面板描述符。");
        }

        private static void EvaluateCoverage(
            ProjectAtlasContext context,
            IReadOnlyCollection<ProjectAtlasReference> references,
            IReadOnlyCollection<ProjectAtlasSystem> systems,
            IReadOnlyCollection<ProjectAtlasCoverageExclusion> exclusions,
            IEnumerable<Type> providerTypes,
            List<ProjectAtlasCoverageItem> coverage,
            ICollection<ProjectAtlasDiagnostic> diagnostics)
        {
            coverage.AddRange(ReadDirectZeroEnginePackages(context, diagnostics));
            coverage.AddRange(ReadProjectDashboardPanels(context, diagnostics));

            Dictionary<string, ProjectAtlasCoverageContribution> contributions = DiscoverCoverage(
                context,
                providerTypes,
                diagnostics);
            foreach (string dimension in RequiredProjectCoverageDimensions)
            {
                if (!contributions.TryGetValue(dimension, out ProjectAtlasCoverageContribution contribution))
                {
                    diagnostics.Add(Error("missing-coverage-provider", "项目缺少 coverage dimension：" + dimension));
                    continue;
                }
                if (contribution.NotApplicable)
                {
                    if (string.IsNullOrWhiteSpace(contribution.Reason))
                        diagnostics.Add(Error("invalid-not-applicable", dimension + " 声明 not-applicable 时必须说明原因。"));
                    continue;
                }
                if (contribution.Items.Count == 0)
                    diagnostics.Add(Error("empty-coverage-dimension", dimension + " 没有枚举项，也未声明 not-applicable。"));
            }
            foreach (ProjectAtlasCoverageContribution contribution in contributions.Values.Where(item => !item.NotApplicable))
                coverage.AddRange(contribution.Items);

            var coverageKeys = new HashSet<string>(coverage.Select(CoverageKey), StringComparer.Ordinal);
            foreach (ProjectAtlasReference reference in references.Where(item =>
                         item.Kind == "validation-lane" || !string.IsNullOrEmpty(item.CoverageOwnerSystemId)))
            {
                string key = reference.Kind + "\n" + reference.Target;
                if (!coverageKeys.Contains(key))
                {
                    diagnostics.Add(Error(
                        "reference-not-backed-by-coverage",
                        reference.Id + " 声明了 coverage 引用，但项目 provider 未枚举 " +
                        reference.Kind + "/" + reference.Target + "。",
                        reference.SourcePath,
                        reference.Id));
                }
            }

            foreach (IGrouping<string, ProjectAtlasCoverageItem> group in coverage.GroupBy(CoverageKey, StringComparer.Ordinal))
            {
                if (group.Count() > 1)
                    diagnostics.Add(Error("duplicate-coverage-item", "coverage 重复枚举：" + group.Key.Replace('\n', '/')));
            }

            var usedExclusions = new HashSet<string>(StringComparer.Ordinal);
            foreach (ProjectAtlasCoverageItem item in coverage.GroupBy(CoverageKey, StringComparer.Ordinal).Select(group => group.First()))
            {
                string key = CoverageKey(item);
                ProjectAtlasCoverageExclusion exclusion = exclusions.FirstOrDefault(candidate => CoverageKey(candidate) == key);
                if (exclusion != null)
                {
                    usedExclusions.Add(key);
                    continue;
                }

                ProjectAtlasReference[] owners = references
                    .Where(reference => reference.Kind == item.Kind &&
                                        reference.Target == item.Target &&
                                        !string.IsNullOrEmpty(reference.CoverageOwnerSystemId))
                    .ToArray();
                if (owners.Length == 0)
                {
                    diagnostics.Add(Error("unowned-coverage-item", item.DimensionId + " 未归属：" + item.Kind + "/" + item.Target));
                    continue;
                }
                if (owners.Length > 1)
                    diagnostics.Add(Error("multiple-coverage-owners", item.Kind + "/" + item.Target + " 有多个 primary owner。"));
                foreach (ProjectAtlasReference owner in owners)
                {
                    if (systems.All(system => system.Id != owner.CoverageOwnerSystemId))
                        diagnostics.Add(Error("invalid-coverage-owner", item.Kind + "/" + item.Target + " 的 owner 不存在。", owner.SourcePath));
                }
            }

            foreach (ProjectAtlasCoverageExclusion exclusion in exclusions)
            {
                string key = CoverageKey(exclusion);
                if (!usedExclusions.Contains(key))
                    diagnostics.Add(Error("stale-coverage-exclusion", "coverage exclusion 未匹配权威源实际枚举项：" + exclusion.Kind + "/" + exclusion.Target, RootCatalogPath));
            }
        }

        private static Dictionary<string, ProjectAtlasCoverageContribution> DiscoverCoverage(
            ProjectAtlasContext context,
            IEnumerable<Type> providerTypes,
            ICollection<ProjectAtlasDiagnostic> diagnostics)
        {
            var result = new Dictionary<string, ProjectAtlasCoverageContribution>(StringComparer.Ordinal);
            var providerIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (Type type in (providerTypes ?? Array.Empty<Type>()).Where(type => type != null).OrderBy(type => type.FullName, StringComparer.Ordinal))
            {
                if (type.IsAbstract || type.IsInterface || !typeof(IProjectAtlasCoverageProvider).IsAssignableFrom(type))
                    continue;
                var attribute = (ProjectAtlasCoverageProviderAttribute)Attribute.GetCustomAttribute(
                    type,
                    typeof(ProjectAtlasCoverageProviderAttribute),
                    false);
                if (attribute == null)
                {
                    diagnostics.Add(Error("coverage-provider-missing-attribute", type.FullName + " 缺少 ProjectAtlasCoverageProviderAttribute。"));
                    continue;
                }
                if (!string.Equals(attribute.ProjectId, context.ProjectId, StringComparison.Ordinal))
                    continue;
                ValidateStableExtensionId(attribute.ProviderId, "coverage providerId", type.FullName, diagnostics);
                ValidateStableExtensionId(attribute.DimensionId, "coverage dimensionId", type.FullName, diagnostics);
                if (!providerIds.Add(attribute.ProviderId))
                {
                    diagnostics.Add(Error("duplicate-coverage-provider-id", "重复 coverage providerId：" + attribute.ProviderId));
                    continue;
                }
                if (result.ContainsKey(attribute.DimensionId))
                {
                    diagnostics.Add(Error("duplicate-coverage-dimension", "重复 coverage dimensionId：" + attribute.DimensionId));
                    continue;
                }
                try
                {
                    var provider = (IProjectAtlasCoverageProvider)Activator.CreateInstance(type);
                    ProjectAtlasCoverageContribution contribution = provider.GetCoverage(context);
                    if (contribution == null)
                        throw new InvalidOperationException("provider 返回 null。");
                    foreach (ProjectAtlasCoverageItem item in contribution.Items)
                    {
                        if (item == null || item.DimensionId != attribute.DimensionId ||
                            string.IsNullOrWhiteSpace(item.Kind) || string.IsNullOrWhiteSpace(item.Target))
                        {
                            throw new InvalidOperationException("provider 返回了无效 coverage item。");
                        }
                    }
                    result.Add(attribute.DimensionId, contribution);
                }
                catch (Exception exception)
                {
                    diagnostics.Add(Error("coverage-provider-failed", type.FullName + " 执行失败：" + exception.GetBaseException().Message));
                }
            }
            return result;
        }

        private static IEnumerable<ProjectAtlasCoverageItem> ReadDirectZeroEnginePackages(
            ProjectAtlasContext context,
            ICollection<ProjectAtlasDiagnostic> diagnostics)
        {
            string path = ResolveSafeProjectPath(context.ProjectRoot, "Packages/manifest.json", false);
            if (!File.Exists(path))
            {
                diagnostics.Add(Error("missing-package-manifest", "无法枚举直接 ZE 包：Packages/manifest.json 不存在。"));
                return Array.Empty<ProjectAtlasCoverageItem>();
            }
            try
            {
                JObject dependencies = ReadJObjectStrict(path)["dependencies"] as JObject;
                return (dependencies?.Properties() ?? Enumerable.Empty<JProperty>())
                    .Where(property => property.Name.StartsWith("com.zerogamestudio.zeroengine", StringComparison.Ordinal))
                    .OrderBy(property => property.Name, StringComparer.Ordinal)
                    .Select(property => new ProjectAtlasCoverageItem("ze-packages", "package", property.Name, property.Name))
                    .ToArray();
            }
            catch (Exception exception)
            {
                diagnostics.Add(Error("invalid-package-manifest", exception.Message, "Packages/manifest.json"));
                return Array.Empty<ProjectAtlasCoverageItem>();
            }
        }

        private static IEnumerable<ProjectAtlasCoverageItem> ReadProjectDashboardPanels(
            ProjectAtlasContext context,
            ICollection<ProjectAtlasDiagnostic> diagnostics)
        {
            var result = new List<ProjectAtlasCoverageItem>();
            string assetsPath = Path.Combine(context.ProjectRoot, "Assets");
            if (!Directory.Exists(assetsPath))
                return result;
            foreach (string path in EnumerateProjectFiles(
                         context.ProjectRoot,
                         "Assets",
                         "ZeroEngineDashboardModule.json",
                         diagnostics))
            {
                try
                {
                    JObject descriptor = ReadJObjectStrict(path);
                    if (!string.Equals((string)descriptor["scope"], "project", StringComparison.Ordinal))
                        continue;
                    string moduleId = (string)descriptor["moduleId"] ?? string.Empty;
                    foreach (JToken panel in descriptor["panels"] as JArray ?? new JArray())
                    {
                        string panelId = (string)panel?["id"] ?? string.Empty;
                        if (!string.IsNullOrEmpty(moduleId) && !string.IsNullOrEmpty(panelId))
                            result.Add(new ProjectAtlasCoverageItem("dashboard-panels", "dashboard-panel", moduleId + "/" + panelId, (string)panel?["displayName"]));
                    }
                }
                catch (Exception exception)
                {
                    diagnostics.Add(Error("invalid-dashboard-descriptor", MakeRelativePath(context.ProjectRoot, path) + " 无法用于 Atlas coverage：" + exception.Message));
                }
            }
            return result;
        }

        private static Type[] GetCachedResolverTypes()
        {
            if (_cachedResolverTypes == null)
            {
#if UNITY_EDITOR
                _cachedResolverTypes = TypeCache.GetTypesDerivedFrom<IProjectAtlasReferenceResolver>()
                    .OrderBy(type => type.FullName, StringComparer.Ordinal)
                    .ToArray();
#else
                _cachedResolverTypes = Array.Empty<Type>();
#endif
            }
            return _cachedResolverTypes;
        }

        private static Type[] GetCachedCoverageProviderTypes()
        {
            if (_cachedCoverageProviderTypes == null)
            {
#if UNITY_EDITOR
                _cachedCoverageProviderTypes = TypeCache.GetTypesDerivedFrom<IProjectAtlasCoverageProvider>()
                    .OrderBy(type => type.FullName, StringComparer.Ordinal)
                    .ToArray();
#else
                _cachedCoverageProviderTypes = Array.Empty<Type>();
#endif
            }
            return _cachedCoverageProviderTypes;
        }

        private static IEnumerable<string> EnumerateProjectFiles(
            string projectRoot,
            string relativeRoot,
            string searchPattern,
            ICollection<ProjectAtlasDiagnostic> diagnostics)
        {
            string absoluteRoot = ResolveSafeProjectPath(projectRoot, relativeRoot, false);
            if (!Directory.Exists(absoluteRoot))
                return Array.Empty<string>();

            var files = new List<string>();
            var pending = new Stack<string>();
            pending.Push(absoluteRoot);
            while (pending.Count > 0)
            {
                string directory = pending.Pop();
                try
                {
                    foreach (string file in Directory.GetFiles(directory, searchPattern, SearchOption.TopDirectoryOnly)
                                 .OrderBy(path => path, StringComparer.Ordinal))
                    {
                        if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                        {
                            diagnostics?.Add(Warning(
                                "reparse-path-skipped",
                                "为避免越过项目根，已跳过重解析文件：" + MakeRelativePath(projectRoot, file)));
                            continue;
                        }
                        files.Add(file);
                    }

                    foreach (string child in Directory.GetDirectories(directory, "*", SearchOption.TopDirectoryOnly)
                                 .OrderByDescending(path => path, StringComparer.Ordinal))
                    {
                        if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0)
                        {
                            diagnostics?.Add(Warning(
                                "reparse-path-skipped",
                                "为避免越过项目根，已跳过重解析目录：" + MakeRelativePath(projectRoot, child)));
                            continue;
                        }
                        pending.Push(child);
                    }
                }
                catch (Exception exception)
                {
                    diagnostics?.Add(Error(
                        "project-enumeration-failed",
                        MakeRelativePath(projectRoot, directory) + " 枚举失败：" + exception.Message));
                }
            }
            return files.OrderBy(path => path, StringComparer.Ordinal).ToArray();
        }

        private static bool IsBuiltInKind(string kind)
        {
            return kind == "path" || kind == "doc" || kind == "assembly" || kind == "package" ||
                   kind == "dashboard-panel" || kind == "validation-lane";
        }

        private static string CoverageKey(ProjectAtlasCoverageItem item)
        {
            return item.Kind + "\n" + item.Target;
        }

        private static string CoverageKey(ProjectAtlasCoverageExclusion item)
        {
            return item.Kind + "\n" + item.Target;
        }
    }
}
