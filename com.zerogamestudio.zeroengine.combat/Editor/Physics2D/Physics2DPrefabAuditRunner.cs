using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using UnityEditor;
using UnityEngine;
using ZeroEngine.Combat.MultiPart;

[assembly: InternalsVisibleTo("ZeroEngine.Combat.Tests.Editor")]

namespace ZeroEngine.Combat.Editor
{
    /// <summary>
    /// Marks a test-only or manual <see cref="IPrefabPhysics2DValidationAdapter"/> so
    /// <see cref="Physics2DPrefabAuditRunner.DiscoverAdapters"/> does not auto-register it in project-wide audits.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    public sealed class ExcludeFromPrefabPhysics2DAuditAttribute : Attribute
    {
    }

    /// <summary>
    /// Project-side Editor adapter bridging game-specific entity or multi-part MonoBehaviours
    /// into ZeroEngine.Combat's generic 2D physics and multi-part validators.
    /// Implement with a public parameterless constructor to be discovered automatically via <see cref="TypeCache"/>.
    /// </summary>
    public interface IPrefabPhysics2DValidationAdapter
    {
        string AdapterId { get; }

        bool TryBuildEntity2DRequest(
            GameObject prefabRoot,
            string assetPath,
            out EntityPhysics2DValidationRequest request);

        bool TryBuildMultiPartRigRequest(
            GameObject prefabRoot,
            string assetPath,
            out MultiPartRigValidationRequest request);
    }

    public sealed class PrefabPhysics2DAuditEntry
    {
        public string AssetPath { get; }
        public string AdapterId { get; }
        public string ValidationKind { get; }
        public IReadOnlyList<MultiPartRigValidationIssue> Issues { get; }
        public int ErrorCount { get; }
        public int WarningCount { get; }
        public bool HasErrors => ErrorCount > 0;

        public PrefabPhysics2DAuditEntry(
            string assetPath,
            string adapterId,
            string validationKind,
            IReadOnlyList<MultiPartRigValidationIssue> issues)
        {
            AssetPath = assetPath ?? string.Empty;
            AdapterId = adapterId ?? string.Empty;
            ValidationKind = validationKind ?? string.Empty;
            Issues = issues ?? Array.Empty<MultiPartRigValidationIssue>();

            int errors = 0;
            int warnings = 0;
            for (int i = 0; i < Issues.Count; i++)
            {
                if (Issues[i].Severity == MultiPartValidationSeverity.Error) errors++;
                else warnings++;
            }
            ErrorCount = errors;
            WarningCount = warnings;
        }

        public override string ToString()
        {
            var sb = new StringBuilder(128);
            sb.Append('[').Append(ValidationKind).Append("] ").Append(AssetPath);
            if (!string.IsNullOrEmpty(AdapterId))
                sb.Append(" (adapter=").Append(AdapterId).Append(')');
            sb.Append(": ").Append(ErrorCount).Append(" error(s), ").Append(WarningCount).Append(" warning(s)");
            for (int i = 0; i < Issues.Count; i++)
                sb.Append("\n  - ").Append(Issues[i]);
            return sb.ToString();
        }
    }

    public sealed class PrefabPhysics2DAuditReport
    {
        public IReadOnlyList<string> DiscoveredAdapterIds { get; }
        public int ScannedPrefabCount { get; }
        public int MatchedPrefabCount { get; }
        public int MatchedEntityCount { get; }
        public int MatchedMultiPartRigCount { get; }
        public IReadOnlyList<PrefabPhysics2DAuditEntry> Entries { get; }
        public int ErrorCount { get; }
        public int WarningCount { get; }
        public bool HasErrors => ErrorCount > 0;

        public PrefabPhysics2DAuditReport(
            IReadOnlyList<string> discoveredAdapterIds,
            int scannedPrefabCount,
            int matchedPrefabCount,
            int matchedEntityCount,
            int matchedMultiPartRigCount,
            IReadOnlyList<PrefabPhysics2DAuditEntry> entries)
        {
            DiscoveredAdapterIds = discoveredAdapterIds ?? Array.Empty<string>();
            ScannedPrefabCount = scannedPrefabCount;
            MatchedPrefabCount = matchedPrefabCount;
            MatchedEntityCount = matchedEntityCount;
            MatchedMultiPartRigCount = matchedMultiPartRigCount;
            Entries = entries ?? Array.Empty<PrefabPhysics2DAuditEntry>();

            int errors = 0;
            int warnings = 0;
            for (int i = 0; i < Entries.Count; i++)
            {
                errors += Entries[i].ErrorCount;
                warnings += Entries[i].WarningCount;
            }
            ErrorCount = errors;
            WarningCount = warnings;
        }

        public string FormatSummary(int maxEntries = 25)
        {
            var sb = new StringBuilder(256);
            sb.Append("Physics2D Prefab Audit: adapters=[")
              .Append(string.Join(", ", DiscoveredAdapterIds))
              .Append("], scanned=").Append(ScannedPrefabCount)
              .Append(", matchedPrefabs=").Append(MatchedPrefabCount)
              .Append(" (entities=").Append(MatchedEntityCount)
              .Append(", multiPartRigs=").Append(MatchedMultiPartRigCount)
              .Append("), errors=").Append(ErrorCount)
              .Append(", warnings=").Append(WarningCount);

            int shown = Math.Min(Math.Max(0, maxEntries), Entries.Count);
            for (int i = 0; i < shown; i++)
                sb.Append('\n').Append(Entries[i]);

            if (Entries.Count > shown)
                sb.Append("\n... and ").Append(Entries.Count - shown).Append(" more entry(s).");

            return sb.ToString();
        }
    }

    /// <summary>
    /// Discovers project <see cref="IPrefabPhysics2DValidationAdapter"/> implementations via <see cref="TypeCache"/>
    /// and audits 2D entity and multi-part prefabs across the project or specified folders.
    /// </summary>
    public static class Physics2DPrefabAuditRunner
    {
        private readonly struct ResolvedAdapter
        {
            public readonly IPrefabPhysics2DValidationAdapter Instance;
            public readonly string AdapterId;
            public readonly string TypeKey;

            public ResolvedAdapter(IPrefabPhysics2DValidationAdapter instance, string adapterId, string typeKey)
            {
                Instance = instance;
                AdapterId = adapterId;
                TypeKey = typeKey;
            }
        }

        public static List<IPrefabPhysics2DValidationAdapter> DiscoverAdapters()
        {
            return DiscoverAdapters(out _);
        }

        public static List<IPrefabPhysics2DValidationAdapter> DiscoverAdapters(out List<PrefabPhysics2DAuditEntry> discoveryErrors)
        {
            var resolved = InstantiateResolvedAdapters(
                TypeCache.GetTypesDerivedFrom<IPrefabPhysics2DValidationAdapter>(),
                respectExcludeAttribute: true,
                out discoveryErrors);
            return ProjectAdapterInstances(resolved);
        }

        internal static List<IPrefabPhysics2DValidationAdapter> InstantiateAdapters(
            IEnumerable<Type> candidateTypes,
            bool respectExcludeAttribute,
            out List<PrefabPhysics2DAuditEntry> discoveryErrors)
        {
            var resolved = InstantiateResolvedAdapters(candidateTypes, respectExcludeAttribute, out discoveryErrors);
            return ProjectAdapterInstances(resolved);
        }

        private static List<ResolvedAdapter> DiscoverResolvedAdapters(out List<PrefabPhysics2DAuditEntry> discoveryErrors)
        {
            return InstantiateResolvedAdapters(
                TypeCache.GetTypesDerivedFrom<IPrefabPhysics2DValidationAdapter>(),
                respectExcludeAttribute: true,
                out discoveryErrors);
        }

        private static List<ResolvedAdapter> InstantiateResolvedAdapters(
            IEnumerable<Type> candidateTypes,
            bool respectExcludeAttribute,
            out List<PrefabPhysics2DAuditEntry> discoveryErrors)
        {
            discoveryErrors = new List<PrefabPhysics2DAuditEntry>();
            var types = new List<Type>();
            if (candidateTypes != null)
            {
                foreach (Type type in candidateTypes)
                {
                    if (type == null || type.IsAbstract || type.IsInterface || type.IsGenericTypeDefinition || type.ContainsGenericParameters)
                        continue;
                    if (!typeof(IPrefabPhysics2DValidationAdapter).IsAssignableFrom(type))
                        continue;
                    if (respectExcludeAttribute && Attribute.IsDefined(type, typeof(ExcludeFromPrefabPhysics2DAuditAttribute), inherit: false))
                        continue;
                    types.Add(type);
                }
            }

            types.Sort((a, b) => string.CompareOrdinal(GetTypeSortKey(a), GetTypeSortKey(b)));

            var rawInstances = new List<IPrefabPhysics2DValidationAdapter>(types.Count);
            for (int i = 0; i < types.Count; i++)
            {
                Type type = types[i];
                try
                {
                    var instance = (IPrefabPhysics2DValidationAdapter)Activator.CreateInstance(type);
                    if (instance != null)
                        rawInstances.Add(instance);
                }
                catch (Exception ex)
                {
                    discoveryErrors.Add(new PrefabPhysics2DAuditEntry(
                        assetPath: string.Empty,
                        adapterId: GetTypeSortKey(type),
                        validationKind: "Adapter",
                        issues: new[]
                        {
                            new MultiPartRigValidationIssue(
                                MultiPartValidationSeverity.Error,
                                "ADAPTER_ACTIVATION_FAILED",
                                $"Failed to instantiate IPrefabPhysics2DValidationAdapter '{type.FullName}': {ex.GetType().Name}: {ex.Message}")
                        }));
                }
            }

            return ResolveAdapters(rawInstances, discoveryErrors, sortDeterministic: true);
        }

        private static List<IPrefabPhysics2DValidationAdapter> ProjectAdapterInstances(List<ResolvedAdapter> resolved)
        {
            var adapters = new List<IPrefabPhysics2DValidationAdapter>(resolved.Count);
            for (int i = 0; i < resolved.Count; i++)
                adapters.Add(resolved[i].Instance);
            return adapters;
        }

        private static List<ResolvedAdapter> ResolveAuditAdapters(
            IReadOnlyList<IPrefabPhysics2DValidationAdapter> explicitAdapters,
            List<PrefabPhysics2DAuditEntry> entries)
        {
            if (explicitAdapters != null)
                return ResolveAdapters(explicitAdapters, entries, sortDeterministic: false);

            var discovered = DiscoverResolvedAdapters(out var discoveryErrors);
            entries.AddRange(discoveryErrors);
            return discovered;
        }

        public static PrefabPhysics2DAuditReport ValidatePrefab(
            GameObject prefabRoot,
            string assetPath = null,
            IReadOnlyList<IPrefabPhysics2DValidationAdapter> adapters = null)
        {
            var entries = new List<PrefabPhysics2DAuditEntry>();
            var resolvedAdapters = ResolveAuditAdapters(adapters, entries);

            var adapterIds = CollectAdapterIds(resolvedAdapters);
            string normalizedPath = NormalizePath(assetPath ?? (prefabRoot ? prefabRoot.name : string.Empty));
            int matchedEntity = 0;
            int matchedRig = 0;
            bool matchedAny = false;

            if (!prefabRoot)
            {
                entries.Add(new PrefabPhysics2DAuditEntry(
                    normalizedPath,
                    string.Empty,
                    "Prefab",
                    new[]
                    {
                        new MultiPartRigValidationIssue(
                            MultiPartValidationSeverity.Error,
                            "PREFAB_NULL",
                            "Prefab root GameObject is null.")
                    }));
                return new PrefabPhysics2DAuditReport(adapterIds, 0, 0, 0, 0, entries);
            }

            ValidateSinglePrefab(prefabRoot, normalizedPath, resolvedAdapters, entries, ref matchedAny, ref matchedEntity, ref matchedRig);
            return new PrefabPhysics2DAuditReport(
                adapterIds,
                scannedPrefabCount: 1,
                matchedPrefabCount: matchedAny ? 1 : 0,
                matchedEntityCount: matchedEntity,
                matchedMultiPartRigCount: matchedRig,
                entries: entries);
        }

        public static PrefabPhysics2DAuditReport ValidateProjectPrefabs(
            IReadOnlyList<string> searchFolders = null,
            Func<string, bool> assetPathFilter = null,
            IReadOnlyList<IPrefabPhysics2DValidationAdapter> adapters = null)
        {
            var entries = new List<PrefabPhysics2DAuditEntry>();
            var resolvedAdapters = ResolveAuditAdapters(adapters, entries);

            var adapterIds = CollectAdapterIds(resolvedAdapters);
            var validFolders = new List<string>();
            if (searchFolders == null || searchFolders.Count == 0)
            {
                validFolders.Add("Assets");
            }
            else
            {
                var seenFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < searchFolders.Count; i++)
                {
                    string folder = NormalizePath(searchFolders[i]);
                    if (string.IsNullOrEmpty(folder))
                    {
                        entries.Add(new PrefabPhysics2DAuditEntry(
                            searchFolders[i] ?? string.Empty,
                            string.Empty,
                            "Audit",
                            new[]
                            {
                                new MultiPartRigValidationIssue(
                                    MultiPartValidationSeverity.Error,
                                    "SEARCH_FOLDER_NOT_FOUND",
                                    $"Search folder at index {i} is null or whitespace.")
                            }));
                        continue;
                    }
                    if (!seenFolders.Add(folder))
                        continue;
                    if (!AssetDatabase.IsValidFolder(folder))
                    {
                        entries.Add(new PrefabPhysics2DAuditEntry(
                            folder,
                            string.Empty,
                            "Audit",
                            new[]
                            {
                                new MultiPartRigValidationIssue(
                                    MultiPartValidationSeverity.Error,
                                    "SEARCH_FOLDER_NOT_FOUND",
                                    $"Search folder '{folder}' does not exist in AssetDatabase.")
                            }));
                        continue;
                    }
                    validFolders.Add(folder);
                }
            }

            if (validFolders.Count == 0)
            {
                return new PrefabPhysics2DAuditReport(adapterIds, 0, 0, 0, 0, entries);
            }

            string[] guids = AssetDatabase.FindAssets("t:Prefab", validFolders.ToArray());
            var pathSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var paths = new List<string>(guids.Length);
            for (int i = 0; i < guids.Length; i++)
            {
                string path = NormalizePath(AssetDatabase.GUIDToAssetPath(guids[i]));
                if (string.IsNullOrEmpty(path) || !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!pathSet.Add(path))
                    continue;
                if (assetPathFilter != null && !assetPathFilter(path))
                    continue;
                paths.Add(path);
            }

            paths.Sort(StringComparer.Ordinal);
            return ValidatePrefabPaths(paths, AssetDatabase.LoadAssetAtPath<GameObject>, resolvedAdapters, entries);
        }

        internal static PrefabPhysics2DAuditReport ValidatePrefabPaths(
            IReadOnlyList<string> assetPaths,
            Func<string, GameObject> prefabLoader,
            IReadOnlyList<IPrefabPhysics2DValidationAdapter> adapters = null)
        {
            var entries = new List<PrefabPhysics2DAuditEntry>();
            var resolvedAdapters = ResolveAuditAdapters(adapters, entries);
            return ValidatePrefabPaths(assetPaths, prefabLoader, resolvedAdapters, entries);
        }

        private static PrefabPhysics2DAuditReport ValidatePrefabPaths(
            IReadOnlyList<string> assetPaths,
            Func<string, GameObject> prefabLoader,
            List<ResolvedAdapter> resolvedAdapters,
            List<PrefabPhysics2DAuditEntry> entries)
        {
            var adapterIds = CollectAdapterIds(resolvedAdapters);
            int scanned = 0;
            int matchedPrefabs = 0;
            int matchedEntities = 0;
            int matchedRigs = 0;

            if (assetPaths != null)
            {
                for (int i = 0; i < assetPaths.Count; i++)
                {
                    string path = NormalizePath(assetPaths[i]);
                    GameObject prefab = prefabLoader != null ? prefabLoader(path) : null;
                    if (!prefab)
                    {
                        entries.Add(new PrefabPhysics2DAuditEntry(
                            path,
                            string.Empty,
                            "Prefab",
                            new[]
                            {
                                new MultiPartRigValidationIssue(
                                    MultiPartValidationSeverity.Error,
                                    "PREFAB_LOAD_FAILED",
                                    $"AssetDatabase failed to load prefab at '{path}'.")
                            }));
                        continue;
                    }

                    scanned++;
                    bool matchedThisPrefab = false;
                    ValidateSinglePrefab(prefab, path, resolvedAdapters, entries, ref matchedThisPrefab, ref matchedEntities, ref matchedRigs);
                    if (matchedThisPrefab)
                        matchedPrefabs++;
                }
            }

            return new PrefabPhysics2DAuditReport(
                adapterIds,
                scanned,
                matchedPrefabs,
                matchedEntities,
                matchedRigs,
                entries);
        }

        [MenuItem("Tools/ZeroEngine/Combat/Validate Project 2D Entity & MultiPart Prefabs")]
        public static void RunProjectAuditFromMenu()
        {
            var report = ValidateProjectPrefabs();
            if (report.DiscoveredAdapterIds.Count == 0 && !report.HasErrors)
            {
                Debug.LogWarning("[ZeroEngine.Combat] No IPrefabPhysics2DValidationAdapter found in Editor assemblies. Implement an adapter to validate project 2D entities and multi-part rigs.");
                return;
            }

            if (report.HasErrors)
            {
                Debug.LogError(report.FormatSummary(maxEntries: 50));
                for (int i = 0; i < report.Entries.Count; i++)
                {
                    var entry = report.Entries[i];
                    if (!entry.HasErrors) continue;
                    var context = !string.IsNullOrEmpty(entry.AssetPath)
                        ? AssetDatabase.LoadAssetAtPath<GameObject>(entry.AssetPath)
                        : null;
                    Debug.LogError(entry.ToString(), context);
                }
                return;
            }

            Debug.Log(report.FormatSummary(maxEntries: 25));
        }

        private static List<ResolvedAdapter> ResolveAdapters(
            IReadOnlyList<IPrefabPhysics2DValidationAdapter> rawAdapters,
            List<PrefabPhysics2DAuditEntry> entries,
            bool sortDeterministic)
        {
            var resolved = new List<ResolvedAdapter>(rawAdapters?.Count ?? 0);
            if (rawAdapters == null)
                return resolved;

            for (int i = 0; i < rawAdapters.Count; i++)
            {
                var adapter = rawAdapters[i];
                if (adapter == null) continue;
                Type adapterType = adapter.GetType();
                string typeKey = GetTypeSortKey(adapterType);

                try
                {
                    string rawId = adapter.AdapterId;
                    string normalizedId = string.IsNullOrWhiteSpace(rawId) ? adapterType.Name : rawId.Trim();
                    resolved.Add(new ResolvedAdapter(adapter, normalizedId, typeKey));
                }
                catch (Exception ex)
                {
                    entries.Add(new PrefabPhysics2DAuditEntry(
                        assetPath: string.Empty,
                        adapterId: typeKey,
                        validationKind: "Adapter",
                        issues: new[]
                        {
                            new MultiPartRigValidationIssue(
                                MultiPartValidationSeverity.Error,
                                "ADAPTER_EXCEPTION",
                                $"Adapter '{adapterType.FullName}' threw while reading AdapterId: {ex.GetType().Name}: {ex.Message}")
                        }));
                }
            }

            if (sortDeterministic)
            {
                resolved.Sort((a, b) =>
                {
                    int cmp = string.CompareOrdinal(a.AdapterId, b.AdapterId);
                    return cmp != 0 ? cmp : string.CompareOrdinal(a.TypeKey, b.TypeKey);
                });
            }

            return resolved;
        }

        private static void ValidateSinglePrefab(
            GameObject prefabRoot,
            string assetPath,
            List<ResolvedAdapter> adapters,
            List<PrefabPhysics2DAuditEntry> entries,
            ref bool matchedPrefab,
            ref int matchedEntities,
            ref int matchedRigs)
        {
            if (adapters == null) return;

            for (int i = 0; i < adapters.Count; i++)
            {
                var resolved = adapters[i];
                var adapter = resolved.Instance;
                string adapterId = resolved.AdapterId;

                try
                {
                    if (adapter.TryBuildEntity2DRequest(prefabRoot, assetPath, out var entityReq))
                    {
                        matchedPrefab = true;
                        matchedEntities++;
                        var issues = EntityPhysics2DValidator.ValidateEntity2D(entityReq);
                        if (issues.Count > 0)
                            entries.Add(new PrefabPhysics2DAuditEntry(assetPath, adapterId, "Entity2D", issues));
                    }
                }
                catch (Exception ex)
                {
                    matchedPrefab = true;
                    entries.Add(new PrefabPhysics2DAuditEntry(
                        assetPath,
                        adapterId,
                        "Entity2D",
                        new[]
                        {
                            new MultiPartRigValidationIssue(
                                MultiPartValidationSeverity.Error,
                                "ADAPTER_EXCEPTION",
                                $"Adapter '{adapterId}' threw during TryBuildEntity2DRequest: {ex.GetType().Name}: {ex.Message}")
                        }));
                }

                try
                {
                    if (adapter.TryBuildMultiPartRigRequest(prefabRoot, assetPath, out var rigReq))
                    {
                        matchedPrefab = true;
                        matchedRigs++;
                        var issues = MultiPartRigValidator.ValidateRig2D(rigReq);
                        if (issues.Count > 0)
                            entries.Add(new PrefabPhysics2DAuditEntry(assetPath, adapterId, "MultiPartRig", issues));
                    }
                }
                catch (Exception ex)
                {
                    matchedPrefab = true;
                    entries.Add(new PrefabPhysics2DAuditEntry(
                        assetPath,
                        adapterId,
                        "MultiPartRig",
                        new[]
                        {
                            new MultiPartRigValidationIssue(
                                MultiPartValidationSeverity.Error,
                                "ADAPTER_EXCEPTION",
                                $"Adapter '{adapterId}' threw during TryBuildMultiPartRigRequest: {ex.GetType().Name}: {ex.Message}")
                        }));
                }
            }
        }

        private static List<string> CollectAdapterIds(List<ResolvedAdapter> adapters)
        {
            var ids = new List<string>(adapters?.Count ?? 0);
            if (adapters == null) return ids;
            for (int i = 0; i < adapters.Count; i++)
                ids.Add(adapters[i].AdapterId);
            return ids;
        }

        private static string GetTypeSortKey(Type type)
        {
            return type?.AssemblyQualifiedName ?? type?.FullName ?? type?.Name ?? string.Empty;
        }

        private static string NormalizePath(string path)
        {
            return string.IsNullOrWhiteSpace(path) ? string.Empty : path.Replace('\\', '/').Trim().TrimEnd('/');
        }
    }
}
