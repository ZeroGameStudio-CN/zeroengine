using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor.TestTools.TestRunner.Api;

namespace ZeroEngine.CI
{
    /// <summary>
    /// Declarative EditMode test layer partitioner enforcing an exact 4-way disjoint partition
    /// across {Source, Core, Extended, ExtendedGpu} (plus Fast/Slow local layers) with
    /// configurable assembly prefixes and deterministic fixture-level FNV-1a sharding.
    /// </summary>
    public static class CiLayerPartitioner
    {
        public const string DefaultRequiresGraphicsCategory = "ZGS.RequiresGraphics";
        public const string FastLayer = "Fast";
        public const string SourceLayer = "Source";
        public const string SlowLayer = "Slow";
        public const string CoreLayer = "Core";
        public const string ExtendedLayer = "Extended";
        public const string ExtendedGpuLayer = "ExtendedGpu";

        private readonly struct LayerTestEntry
        {
            public LayerTestEntry(string fullName, string fixtureKey, string assemblyName)
            {
                FullName = fullName;
                FixtureKey = fixtureKey;
                AssemblyName = assemblyName;
            }

            public string FullName { get; }
            public string FixtureKey { get; }
            public string AssemblyName { get; }
        }

        private static readonly HashSet<string> CanonicalLayerNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            FastLayer, SourceLayer, SlowLayer, CoreLayer, ExtendedLayer, ExtendedGpuLayer
        };

        public static string BuildLeafIdentityKey(string assemblyName, string fullName)
        {
            string asm = (assemblyName ?? string.Empty).Trim().ToLowerInvariant();
            string fn = fullName ?? string.Empty;
            return asm + "\u001F" + fn;
        }

        public static string ComputeMultisetSha256(IReadOnlyDictionary<string, int> multiset)
        {
            var sb = new StringBuilder();
            if (multiset != null && multiset.Count > 0)
            {
                foreach (KeyValuePair<string, int> kv in multiset.OrderBy(k => k.Key, StringComparer.Ordinal))
                {
                    if (kv.Value <= 0)
                        continue;
                    sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\n');
                }
            }
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
                var hex = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                    hex.Append(hash[i].ToString("x2"));
                return hex.ToString();
            }
        }

        public static void ValidateCategoryConfig(CiQualityGateCategoryConfig config)
        {
            CiQualityGateCategoryConfig cfg = config ?? CiQualityGateCategoryConfig.Default;
            string[] categoryNames =
            {
                cfg.SourceCheckCategory,
                cfg.SlowEditModeCategory,
                cfg.ReleaseCoreCategory,
                cfg.RequiresGraphicsCategory,
            };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < categoryNames.Length; i++)
            {
                string c = (categoryNames[i] ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(c))
                    throw new ArgumentException("CI quality gate category name cannot be null or whitespace.");
                if (CanonicalLayerNames.Contains(c))
                    throw new ArgumentException($"CI quality gate category name '{c}' collides with a canonical layer name.");
                if (!seen.Add(c))
                    throw new ArgumentException($"Duplicate CI quality gate category name '{c}'.");
            }
            string[] aliasNames = { cfg.FastEditModeLayer, cfg.AgentDefaultEditModeLayer };
            for (int i = 0; i < aliasNames.Length; i++)
            {
                string alias = (aliasNames[i] ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(alias))
                    continue;
                if (seen.Contains(alias))
                    throw new ArgumentException($"CI quality gate layer alias '{alias}' collides with a category name.");
                if (CanonicalLayerNames.Contains(alias) && !string.Equals(alias, FastLayer, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException($"CI quality gate layer alias '{alias}' collides with non-Fast canonical layer name.");
            }
        }

        public static bool MatchesLayerCategories(
            string layer,
            IReadOnlyCollection<string> categories,
            CiQualityGateCategoryConfig config,
            string assemblyName = null)
        {
            CiQualityGateCategoryConfig cfg = config ?? CiQualityGateCategoryConfig.Default;
            ValidateCategoryConfig(cfg);
            bool isSourceCheck = HasCategory(categories, cfg.SourceCheckCategory);
            bool isSlow = HasCategory(categories, cfg.SlowEditModeCategory);
            bool isReleaseCore = HasCategory(categories, cfg.ReleaseCoreCategory);
            bool isRequiresGraphics = HasCategory(categories, cfg.RequiresGraphicsCategory)
                || MatchesExactAssemblyName(assemblyName, cfg.GraphicsAssemblyNames);

            bool effectiveSource = isSourceCheck && !isSlow;
            bool effectiveCore = isReleaseCore && !isSourceCheck && !isSlow;

            // Canonical layer names ALWAYS take precedence over configurable category aliases.
            if (string.Equals(layer, FastLayer, StringComparison.Ordinal))
                return !isSourceCheck && !isSlow;
            if (string.Equals(layer, SourceLayer, StringComparison.Ordinal))
                return effectiveSource;
            if (string.Equals(layer, SlowLayer, StringComparison.Ordinal))
                return isSlow;
            if (string.Equals(layer, CoreLayer, StringComparison.Ordinal))
                return effectiveCore;
            if (string.Equals(layer, ExtendedGpuLayer, StringComparison.Ordinal))
                return !effectiveSource && !effectiveCore && isRequiresGraphics;
            if (string.Equals(layer, ExtendedLayer, StringComparison.Ordinal))
                return !effectiveSource && !effectiveCore && !isRequiresGraphics;

            // Explicit category aliases (guaranteed disjoint from canonical names by ValidateCategoryConfig).
            if (string.Equals(layer, cfg.FastEditModeLayer, StringComparison.Ordinal)
                || string.Equals(layer, cfg.AgentDefaultEditModeLayer, StringComparison.Ordinal))
                return !isSourceCheck && !isSlow;
            if (string.Equals(layer, cfg.SourceCheckCategory, StringComparison.Ordinal))
                return effectiveSource;
            if (string.Equals(layer, cfg.SlowEditModeCategory, StringComparison.Ordinal))
                return isSlow;
            if (string.Equals(layer, cfg.ReleaseCoreCategory, StringComparison.Ordinal))
                return effectiveCore;
            if (string.Equals(layer, cfg.RequiresGraphicsCategory, StringComparison.Ordinal))
                return !effectiveSource && !effectiveCore && isRequiresGraphics;

            throw new ArgumentException($"Unknown EditMode test layer: '{layer}'", nameof(layer));
        }

        public static Filter CreateLayerFilterWithMeta(
            string layer,
            ITestAdaptor testRoot,
            int shardIndex,
            int shardCount,
            out int totalLayerTests,
            string[] assemblyPrefixes,
            CiQualityGateCategoryConfig categoryConfig)
        {
            return CreateLayerFilterWithMeta(
                layer, testRoot, shardIndex, shardCount,
                out totalLayerTests, out _, assemblyPrefixes, categoryConfig);
        }

        public static Filter CreateLayerFilterWithMeta(
            string layer,
            ITestAdaptor testRoot,
            int shardIndex,
            int shardCount,
            out int totalLayerTests,
            out int matchedLeafCount,
            string[] assemblyPrefixes,
            CiQualityGateCategoryConfig categoryConfig)
        {
            return CreateLayerFilterWithIdentities(
                layer, testRoot, shardIndex, shardCount,
                out totalLayerTests, out matchedLeafCount, out _,
                assemblyPrefixes, categoryConfig);
        }

        public static Filter CreateLayerFilterWithIdentities(
            string layer,
            ITestAdaptor testRoot,
            int shardIndex,
            int shardCount,
            out int totalLayerTests,
            out int matchedLeafCount,
            out Dictionary<string, int> expectedLeafIdentities,
            string[] assemblyPrefixes,
            CiQualityGateCategoryConfig categoryConfig)
        {
            Filter[] filters = CreateLayerFiltersWithIdentities(
                layer, testRoot, shardIndex, shardCount,
                out totalLayerTests, out matchedLeafCount, out expectedLeafIdentities, out _,
                assemblyPrefixes, categoryConfig);
            if (filters.Length == 1)
                return filters[0];
            return new Filter
            {
                testMode = TestMode.EditMode,
                assemblyNames = filters.SelectMany(f => f.assemblyNames ?? Array.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(a => a, StringComparer.Ordinal).ToArray(),
                testNames = filters.SelectMany(f => f.testNames ?? Array.Empty<string>()).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToArray(),
            };
        }

        public static Filter[] CreateLayerFiltersWithIdentities(
            string layer,
            ITestAdaptor testRoot,
            int shardIndex,
            int shardCount,
            out int totalLayerTests,
            out int matchedLeafCount,
            out Dictionary<string, int> expectedLeafIdentities,
            out string filterStrategy,
            string[] assemblyPrefixes,
            CiQualityGateCategoryConfig categoryConfig)
        {
            if (testRoot == null)
                throw new ArgumentNullException(nameof(testRoot));
            if (shardCount < 1)
                throw new ArgumentOutOfRangeException(nameof(shardCount), "shardCount must be >= 1");
            if (shardIndex < 0 || shardIndex >= shardCount)
                throw new ArgumentOutOfRangeException(nameof(shardIndex), "shardIndex must be in [0, shardCount)");
            if (shardCount > 1 && !string.Equals(layer, ExtendedLayer, StringComparison.Ordinal))
                throw new InvalidOperationException($"Sharding is only supported for layer '{ExtendedLayer}', not '{layer}'.");

            CiQualityGateCategoryConfig cfg = categoryConfig ?? CiQualityGateCategoryConfig.Default;
            ValidateCategoryConfig(cfg);
            string[] effectivePrefixes = (assemblyPrefixes != null && assemblyPrefixes.Length > 0)
                ? assemblyPrefixes
                : cfg.DefaultAssemblyPrefixes;

            var entries = new List<LayerTestEntry>();
            CollectLayerTestEntries(testRoot, layer, string.Empty, string.Empty, effectivePrefixes, cfg, entries);
            totalLayerTests = entries.Count;
            if (totalLayerTests == 0)
                throw new InvalidOperationException($"No EditMode tests matched layer: {layer}");

            List<LayerTestEntry> selectedEntries = shardCount > 1
                ? entries.Where(entry => ComputeShardBucket(entry.FixtureKey, shardCount) == shardIndex).ToList()
                : entries;
            matchedLeafCount = selectedEntries.Count;
            expectedLeafIdentities = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < selectedEntries.Count; i++)
            {
                string idKey = BuildLeafIdentityKey(selectedEntries[i].AssemblyName, selectedEntries[i].FullName);
                expectedLeafIdentities[idKey] = expectedLeafIdentities.TryGetValue(idKey, out int c) ? c + 1 : 1;
            }
            if (matchedLeafCount == 0)
            {
                filterStrategy = "empty";
                return new[]
                {
                    new Filter
                    {
                        testMode = TestMode.EditMode,
                        testNames = Array.Empty<string>(),
                    }
                };
            }

            var selectedIdentitySet = new HashSet<string>(expectedLeafIdentities.Keys, StringComparer.Ordinal);
            string[] matchedAssemblies = selectedEntries
                .Select(e => e.AssemblyName)
                .Where(a => !string.IsNullOrWhiteSpace(a))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(a => a, StringComparer.Ordinal)
                .ToArray();

            // Fast path 1 (O(1) filter terms): exact category + assembly filter when mathematically proven
            // 1-to-1 equivalent to selectedIdentitySet with zero Explicit/NotRunnable leaves in matched assemblies.
            if (shardCount == 1)
            {
                Filter categoryFilter = TryBuildExactCategoryFilter(layer, testRoot, matchedAssemblies, selectedIdentitySet, matchedLeafCount, cfg);
                if (categoryFilter != null)
                {
                    filterStrategy = "exact-category";
                    return new[] { categoryFilter };
                }
            }

            // Fast path 2 (universal exact fallback, incl. sharding / GraphicsAssemblyNames / Explicit leaves):
            // Per-assembly scoped filters prevent cross-assembly assemblyNames x testNames Cartesian over-matching!
            filterStrategy = "per-assembly-fallback";
            if (matchedAssemblies.Length == 0)
            {
                return new[]
                {
                    new Filter
                    {
                        testMode = TestMode.EditMode,
                        testNames = CompressFilterNamesByIdentity(testRoot, selectedIdentitySet),
                    }
                };
            }

            var perAssemblyFilters = new List<Filter>(matchedAssemblies.Length);
            for (int i = 0; i < matchedAssemblies.Length; i++)
            {
                string asm = matchedAssemblies[i];
                var asmIdentities = new HashSet<string>(StringComparer.Ordinal);
                for (int j = 0; j < selectedEntries.Count; j++)
                {
                    if (string.Equals(selectedEntries[j].AssemblyName, asm, StringComparison.OrdinalIgnoreCase))
                        asmIdentities.Add(BuildLeafIdentityKey(selectedEntries[j].AssemblyName, selectedEntries[j].FullName));
                }
                string[] asmNames = CompressFilterNamesForAssembly(testRoot, asm, asmIdentities);
                perAssemblyFilters.Add(new Filter
                {
                    testMode = TestMode.EditMode,
                    assemblyNames = new[] { asm },
                    testNames = asmNames,
                });
            }
            return perAssemblyFilters.ToArray();
        }

        private static string[] CompressFilterNamesForAssembly(ITestAdaptor testRoot, string targetAssembly, ISet<string> asmSelectedIdentities)
        {
            if (testRoot == null || asmSelectedIdentities == null || asmSelectedIdentities.Count == 0)
                return Array.Empty<string>();
            ITestAdaptor asmNode = FindAssemblyNode(testRoot, targetAssembly);
            if (asmNode == null)
                return CompressFilterNamesByIdentity(testRoot, asmSelectedIdentities);
            var keyCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            CountFilterKeys(asmNode, keyCounts);
            var emitted = new List<string>();
            CompressSubtree(asmNode, isRoot: false, currentAssembly: string.Empty, asmSelectedIdentities, useCompositeIdentity: true, keyCounts, emitted);
            return emitted
                .Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
        }

        private static ITestAdaptor FindAssemblyNode(ITestAdaptor node, string targetAssembly)
        {
            if (node == null)
                return null;
            if (node.IsTestAssembly)
            {
                string asm = Path.GetFileNameWithoutExtension(node.Name ?? string.Empty);
                if (string.Equals(asm, targetAssembly, StringComparison.OrdinalIgnoreCase))
                    return node;
                return null;
            }
            if (node.HasChildren && node.Children != null)
            {
                foreach (ITestAdaptor child in node.Children)
                {
                    ITestAdaptor found = FindAssemblyNode(child, targetAssembly);
                    if (found != null)
                        return found;
                }
            }
            return null;
        }

        public static string[] CompressFilterNames(ITestAdaptor testRoot, ISet<string> selectedLeafFullNames)
        {
            if (testRoot == null || selectedLeafFullNames == null || selectedLeafFullNames.Count == 0)
                return Array.Empty<string>();

            var keyCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            CountFilterKeys(testRoot, keyCounts);

            var emitted = new List<string>();
            CompressSubtree(testRoot, isRoot: true, currentAssembly: string.Empty, selectedLeafFullNames, useCompositeIdentity: false, keyCounts, emitted);
            return emitted
                .Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
        }

        public static string[] CompressFilterNamesByIdentity(ITestAdaptor testRoot, ISet<string> selectedLeafIdentities)
        {
            if (testRoot == null || selectedLeafIdentities == null || selectedLeafIdentities.Count == 0)
                return Array.Empty<string>();

            var keyCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            CountFilterKeys(testRoot, keyCounts);

            var emitted = new List<string>();
            CompressSubtree(testRoot, isRoot: true, currentAssembly: string.Empty, selectedLeafIdentities, useCompositeIdentity: true, keyCounts, emitted);
            return emitted
                .Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
        }

        private static string GetNodeFilterKey(ITestAdaptor node)
        {
            if (node == null)
                return string.Empty;
            if (node.IsTestAssembly && node.TypeInfo == null)
                return node.Name ?? string.Empty;
            return node.FullName ?? string.Empty;
        }

        private static void CountFilterKeys(ITestAdaptor node, Dictionary<string, int> keyCounts)
        {
            if (node == null)
                return;
            string key = GetNodeFilterKey(node);
            if (!string.IsNullOrEmpty(key))
                keyCounts[key] = keyCounts.TryGetValue(key, out int c) ? c + 1 : 1;
            if (node.HasChildren && node.Children != null)
            {
                foreach (ITestAdaptor child in node.Children)
                    CountFilterKeys(child, keyCounts);
            }
        }

        private static (int selected, bool pure) CompressSubtree(
            ITestAdaptor node,
            bool isRoot,
            string currentAssembly,
            ISet<string> selectedKeys,
            bool useCompositeIdentity,
            Dictionary<string, int> keyCounts,
            List<string> emitted)
        {
            if (node == null)
                return (0, true);

            string nextAssembly = node.IsTestAssembly
                ? Path.GetFileNameWithoutExtension(node.Name ?? string.Empty)
                : currentAssembly;

            if (!node.HasChildren || node.Children == null)
            {
                if (string.IsNullOrWhiteSpace(node.FullName)
                    || node.RunState == RunState.NotRunnable
                    || node.RunState == RunState.Explicit)
                    return (0, false);

                string lookupKey = useCompositeIdentity
                    ? BuildLeafIdentityKey(nextAssembly, node.FullName)
                    : node.FullName;
                if (selectedKeys.Contains(lookupKey))
                {
                    emitted.Add(node.FullName);
                    return (1, true);
                }

                return (0, false);
            }

            int startIdx = emitted.Count;
            int totalSelected = 0;
            bool allPure = true;
            foreach (ITestAdaptor child in node.Children)
            {
                var (childSelected, childPure) = CompressSubtree(child, isRoot: false, nextAssembly, selectedKeys, useCompositeIdentity, keyCounts, emitted);
                totalSelected += childSelected;
                if (!childPure)
                    allPure = false;
            }

            if (totalSelected == 0)
                return (0, false);

            string key = GetNodeFilterKey(node);
            bool canCompress = !isRoot
                && allPure
                && node.ChildIndex < 0
                && !string.IsNullOrWhiteSpace(key)
                && keyCounts.TryGetValue(key, out int count)
                && count == 1;

            if (canCompress)
            {
                emitted.RemoveRange(startIdx, emitted.Count - startIdx);
                emitted.Add(key);
            }

            return (totalSelected, allPure);
        }

        private static Filter TryBuildExactCategoryFilter(
            string layer,
            ITestAdaptor testRoot,
            string[] matchedAssemblies,
            ISet<string> selectedIdentitySet,
            int expectedCount,
            CiQualityGateCategoryConfig cfg)
        {
            if (matchedAssemblies == null || matchedAssemblies.Length == 0)
                return null;

            string[] includeCats;
            string[] excludeCats;
            if (string.Equals(layer, SourceLayer, StringComparison.Ordinal)
                || string.Equals(layer, cfg.SourceCheckCategory, StringComparison.Ordinal))
            {
                includeCats = new[] { cfg.SourceCheckCategory };
                excludeCats = new[] { cfg.SlowEditModeCategory };
            }
            else if (string.Equals(layer, CoreLayer, StringComparison.Ordinal)
                || string.Equals(layer, cfg.ReleaseCoreCategory, StringComparison.Ordinal))
            {
                includeCats = new[] { cfg.ReleaseCoreCategory };
                excludeCats = new[] { cfg.SourceCheckCategory, cfg.SlowEditModeCategory };
            }
            else if (string.Equals(layer, ExtendedLayer, StringComparison.Ordinal))
            {
                includeCats = Array.Empty<string>();
                excludeCats = new[] { cfg.SourceCheckCategory, cfg.ReleaseCoreCategory, cfg.RequiresGraphicsCategory };
            }
            else if (string.Equals(layer, ExtendedGpuLayer, StringComparison.Ordinal)
                || string.Equals(layer, cfg.RequiresGraphicsCategory, StringComparison.Ordinal))
            {
                includeCats = new[] { cfg.RequiresGraphicsCategory };
                excludeCats = new[] { cfg.SourceCheckCategory, cfg.ReleaseCoreCategory };
            }
            else if (string.Equals(layer, FastLayer, StringComparison.Ordinal)
                || string.Equals(layer, cfg.FastEditModeLayer, StringComparison.Ordinal)
                || string.Equals(layer, cfg.AgentDefaultEditModeLayer, StringComparison.Ordinal))
            {
                includeCats = Array.Empty<string>();
                excludeCats = new[] { cfg.SourceCheckCategory, cfg.SlowEditModeCategory };
            }
            else if (string.Equals(layer, SlowLayer, StringComparison.Ordinal)
                || string.Equals(layer, cfg.SlowEditModeCategory, StringComparison.Ordinal))
            {
                includeCats = new[] { cfg.SlowEditModeCategory };
                excludeCats = Array.Empty<string>();
            }
            else
            {
                return null;
            }

            var matchedAsmSet = new HashSet<string>(matchedAssemblies, StringComparer.OrdinalIgnoreCase);
            int verifiedSelected = 0;
            bool exact = true;

            void Verify(ITestAdaptor node, string asm)
            {
                if (!exact || node == null)
                    return;
                string nextAsm = node.IsTestAssembly
                    ? Path.GetFileNameWithoutExtension(node.Name ?? string.Empty)
                    : asm;
                if (node.HasChildren && node.Children != null)
                {
                    foreach (ITestAdaptor child in node.Children)
                    {
                        Verify(child, nextAsm);
                        if (!exact)
                            return;
                    }
                    return;
                }

                if (!matchedAsmSet.Contains(nextAsm))
                    return;

                if (string.IsNullOrWhiteSpace(node.FullName)
                    || node.RunState == RunState.NotRunnable
                    || node.RunState == RunState.Explicit)
                {
                    exact = false;
                    return;
                }

                string[] cats = node.Categories ?? Array.Empty<string>();
                bool incOk = includeCats.Length == 0 || HasAnyCategory(cats, includeCats);
                bool excOk = !HasAnyCategory(cats, excludeCats);
                bool predicted = incOk && excOk;
                bool expected = selectedIdentitySet.Contains(BuildLeafIdentityKey(nextAsm, node.FullName));
                if (predicted != expected)
                {
                    exact = false;
                    return;
                }

                if (expected)
                    verifiedSelected++;
            }

            Verify(testRoot, string.Empty);
            if (!exact || verifiedSelected != expectedCount)
                return null;

            var categoryPatterns = new List<string>(includeCats.Length + excludeCats.Length);
            for (int i = 0; i < includeCats.Length; i++)
            {
                if (!string.IsNullOrWhiteSpace(includeCats[i]))
                    categoryPatterns.Add("^" + Regex.Escape(includeCats[i]) + "$");
            }
            for (int i = 0; i < excludeCats.Length; i++)
            {
                if (!string.IsNullOrWhiteSpace(excludeCats[i]))
                    categoryPatterns.Add("!^" + Regex.Escape(excludeCats[i]) + "$");
            }

            return new Filter
            {
                testMode = TestMode.EditMode,
                assemblyNames = matchedAssemblies,
                categoryNames = categoryPatterns.Count > 0 ? categoryPatterns.ToArray() : null,
            };
        }

        private static bool HasAnyCategory(IReadOnlyCollection<string> categories, string[] targets)
        {
            if (targets == null || targets.Length == 0)
                return false;
            for (int i = 0; i < targets.Length; i++)
            {
                if (HasCategory(categories, targets[i]))
                    return true;
            }
            return false;
        }

        public static Dictionary<string, object> CollectDiscoveryCoverage(
            ITestAdaptor testRoot,
            string[] assemblyPrefixes,
            CiQualityGateCategoryConfig categoryConfig)
        {
            return CollectDiscoveryCoverageWithIdentities(testRoot, assemblyPrefixes, categoryConfig, out _);
        }

        public static Dictionary<string, object> CollectDiscoveryCoverageWithIdentities(
            ITestAdaptor testRoot,
            string[] assemblyPrefixes,
            CiQualityGateCategoryConfig categoryConfig,
            out Dictionary<string, Dictionary<string, int>> layerIdentities)
        {
            CiQualityGateCategoryConfig cfg = categoryConfig ?? CiQualityGateCategoryConfig.Default;
            ValidateCategoryConfig(cfg);
            string[] effectivePrefixes = (assemblyPrefixes != null && assemblyPrefixes.Length > 0)
                ? assemblyPrefixes
                : cfg.DefaultAssemblyPrefixes;
            var perAsm = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
            var notRunnableTests = new List<string>();
            layerIdentities = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal)
            {
                [SourceLayer] = new Dictionary<string, int>(StringComparer.Ordinal),
                [CoreLayer] = new Dictionary<string, int>(StringComparer.Ordinal),
                [ExtendedLayer] = new Dictionary<string, int>(StringComparer.Ordinal),
                [ExtendedGpuLayer] = new Dictionary<string, int>(StringComparer.Ordinal),
            };
            int total = 0, source = 0, core = 0, extended = 0, extendedGpu = 0;
            int notRunnableCount = 0, explicitCount = 0, unmatchedCount = 0, multiMatchedCount = 0;
            Dictionary<string, Dictionary<string, int>> localLayerIds = layerIdentities;

            void Walk(ITestAdaptor node, string asm)
            {
                if (node == null)
                    return;
                string nextAsm = node.IsTestAssembly ? Path.GetFileNameWithoutExtension(node.Name ?? string.Empty) : asm;
                if (node.HasChildren && node.Children != null)
                {
                    foreach (ITestAdaptor child in node.Children)
                        Walk(child, nextAsm);
                    return;
                }
                if (!MatchesAssemblyPrefixes(nextAsm, effectivePrefixes))
                    return;
                if (node.RunState == RunState.NotRunnable)
                {
                    notRunnableCount++;
                    if (notRunnableTests.Count < 20)
                        notRunnableTests.Add($"{nextAsm}:{node.FullName ?? node.Name ?? "<unnamed>"}");
                    return;
                }
                if (node.RunState == RunState.Explicit)
                {
                    explicitCount++;
                    return;
                }
                if (string.IsNullOrWhiteSpace(node.FullName))
                    return;

                string[] cats = node.Categories ?? Array.Empty<string>();
                bool inSource = MatchesLayerCategories(SourceLayer, cats, cfg, nextAsm);
                bool inCore = MatchesLayerCategories(CoreLayer, cats, cfg, nextAsm);
                bool inExtGpu = MatchesLayerCategories(ExtendedGpuLayer, cats, cfg, nextAsm);
                bool inExt = MatchesLayerCategories(ExtendedLayer, cats, cfg, nextAsm);
                int matchCount = (inSource ? 1 : 0) + (inCore ? 1 : 0) + (inExtGpu ? 1 : 0) + (inExt ? 1 : 0);
                total++;
                if (matchCount == 0)
                {
                    unmatchedCount++;
                    return;
                }
                if (matchCount > 1)
                {
                    multiMatchedCount++;
                    return;
                }

                string bucket = inSource ? SourceLayer
                    : inCore ? CoreLayer
                    : inExtGpu ? ExtendedGpuLayer
                    : ExtendedLayer;
                if (bucket == SourceLayer) source++;
                else if (bucket == CoreLayer) core++;
                else if (bucket == ExtendedGpuLayer) extendedGpu++;
                else extended++;

                string leafKey = BuildLeafIdentityKey(nextAsm, node.FullName);
                Dictionary<string, int> bucketMap = localLayerIds[bucket];
                bucketMap[leafKey] = bucketMap.TryGetValue(leafKey, out int bc) ? bc + 1 : 1;

                if (!perAsm.TryGetValue(nextAsm, out Dictionary<string, int> counts))
                {
                    counts = new Dictionary<string, int>(StringComparer.Ordinal)
                    {
                        ["total"] = 0, [SourceLayer] = 0, [CoreLayer] = 0, [ExtendedLayer] = 0, [ExtendedGpuLayer] = 0
                    };
                    perAsm[nextAsm] = counts;
                }
                counts["total"]++;
                counts[bucket]++;
            }

            Walk(testRoot, string.Empty);
            var layerDigests = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [SourceLayer] = ComputeMultisetSha256(layerIdentities[SourceLayer]),
                [CoreLayer] = ComputeMultisetSha256(layerIdentities[CoreLayer]),
                [ExtendedLayer] = ComputeMultisetSha256(layerIdentities[ExtendedLayer]),
                [ExtendedGpuLayer] = ComputeMultisetSha256(layerIdentities[ExtendedGpuLayer]),
            };
            return new Dictionary<string, object>
            {
                ["assemblyPrefixes"] = effectivePrefixes,
                ["totalDiscovered"] = total,
                [SourceLayer] = source,
                [CoreLayer] = core,
                [ExtendedLayer] = extended,
                [ExtendedGpuLayer] = extendedGpu,
                ["notRunnableCount"] = notRunnableCount,
                ["notRunnableTests"] = notRunnableTests,
                ["explicitCount"] = explicitCount,
                ["unmatchedCount"] = unmatchedCount,
                ["multiMatchedCount"] = multiMatchedCount,
                ["partitionInvariantHolds"] = unmatchedCount == 0 && multiMatchedCount == 0 && notRunnableCount == 0 && (source + core + extended + extendedGpu) == total,
                ["layerMultisetSha256"] = layerDigests,
                ["perAssembly"] = perAsm.OrderByDescending(kv => kv.Value["total"])
                    .ToDictionary(kv => kv.Key, kv => (object)kv.Value, StringComparer.Ordinal),
            };
        }

        public static bool MatchesAssemblyPrefixes(string assemblyName, string[] prefixes)
        {
            if (string.IsNullOrWhiteSpace(assemblyName))
                return false;
            if (prefixes == null || prefixes.Length == 0)
                return true;
            for (int i = 0; i < prefixes.Length; i++)
            {
                string prefix = prefixes[i];
                if (!string.IsNullOrWhiteSpace(prefix)
                    && assemblyName.StartsWith(prefix.Trim(), StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public static int ComputeShardBucket(string fixtureIdentity, int shardCount)
        {
            if (shardCount <= 1)
                return 0;
            string key = fixtureIdentity ?? string.Empty;
            uint hash = 2166136261u;
            for (int i = 0; i < key.Length; i++)
            {
                hash ^= key[i];
                hash *= 16777619u;
            }
            return (int)(hash % (uint)shardCount);
        }

        private static bool HasCategory(IReadOnlyCollection<string> categories, string target)
        {
            if (categories == null || string.IsNullOrEmpty(target))
                return false;
            foreach (string c in categories)
            {
                if (string.Equals(c, target, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        private static void CollectLayerTestEntries(
            ITestAdaptor node,
            string layer,
            string currentAssembly,
            string currentFixture,
            string[] assemblyPrefixes,
            CiQualityGateCategoryConfig categoryConfig,
            List<LayerTestEntry> output)
        {
            if (node == null)
                return;
            string nextAssembly = node.IsTestAssembly
                ? Path.GetFileNameWithoutExtension(node.Name ?? string.Empty)
                : currentAssembly;
            string nextFixture = (!node.IsTestAssembly && node.IsSuite && !string.IsNullOrWhiteSpace(node.FullName))
                ? node.FullName
                : currentFixture;

            if (node.HasChildren && node.Children != null)
            {
                foreach (ITestAdaptor child in node.Children)
                    CollectLayerTestEntries(child, layer, nextAssembly, nextFixture, assemblyPrefixes, categoryConfig, output);
                return;
            }

            if (string.IsNullOrWhiteSpace(node.FullName) || node.RunState == RunState.NotRunnable || node.RunState == RunState.Explicit)
                return;
            if (!MatchesAssemblyPrefixes(nextAssembly, assemblyPrefixes))
                return;
            if (!MatchesLayerCategories(layer, node.Categories ?? Array.Empty<string>(), categoryConfig, nextAssembly))
                return;

            string fixtureKey = !string.IsNullOrWhiteSpace(nextFixture)
                ? nextFixture
                : ExtractFixtureFromFullName(node.FullName);
            output.Add(new LayerTestEntry(node.FullName, fixtureKey, nextAssembly));
        }

        private static bool MatchesExactAssemblyName(string assemblyName, string[] exactNames)
        {
            if (string.IsNullOrWhiteSpace(assemblyName) || exactNames == null || exactNames.Length == 0)
                return false;
            for (int i = 0; i < exactNames.Length; i++)
            {
                string cand = exactNames[i];
                if (!string.IsNullOrWhiteSpace(cand)
                    && string.Equals(assemblyName.Trim(), cand.Trim(), StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static string ExtractFixtureFromFullName(string fullName)
        {
            int paren = fullName.IndexOf('(');
            string stem = paren >= 0 ? fullName.Substring(0, paren) : fullName;
            int dot = stem.LastIndexOf('.');
            return dot > 0 ? stem.Substring(0, dot) : stem;
        }
    }
}
