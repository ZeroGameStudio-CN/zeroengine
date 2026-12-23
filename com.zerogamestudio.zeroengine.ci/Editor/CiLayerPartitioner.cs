using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

        public static bool MatchesLayerCategories(
            string layer,
            IReadOnlyCollection<string> categories,
            CiQualityGateCategoryConfig config,
            string assemblyName = null)
        {
            CiQualityGateCategoryConfig cfg = config ?? CiQualityGateCategoryConfig.Default;
            bool isSourceCheck = HasCategory(categories, cfg.SourceCheckCategory);
            bool isSlow = HasCategory(categories, cfg.SlowEditModeCategory);
            bool isReleaseCore = HasCategory(categories, cfg.ReleaseCoreCategory);
            bool isRequiresGraphics = HasCategory(categories, cfg.RequiresGraphicsCategory)
                || MatchesExactAssemblyName(assemblyName, cfg.GraphicsAssemblyNames);

            bool effectiveSource = isSourceCheck && !isSlow;
            bool effectiveCore = isReleaseCore && !isSourceCheck && !isSlow;

            if (string.Equals(layer, FastLayer, StringComparison.Ordinal)
                || string.Equals(layer, cfg.FastEditModeLayer, StringComparison.Ordinal)
                || string.Equals(layer, cfg.AgentDefaultEditModeLayer, StringComparison.Ordinal))
                return !isSourceCheck && !isSlow;

            if (string.Equals(layer, SourceLayer, StringComparison.Ordinal)
                || string.Equals(layer, cfg.SourceCheckCategory, StringComparison.Ordinal))
                return effectiveSource;

            if (string.Equals(layer, SlowLayer, StringComparison.Ordinal)
                || string.Equals(layer, cfg.SlowEditModeCategory, StringComparison.Ordinal))
                return isSlow;

            if (string.Equals(layer, CoreLayer, StringComparison.Ordinal)
                || string.Equals(layer, cfg.ReleaseCoreCategory, StringComparison.Ordinal))
                return effectiveCore;

            if (string.Equals(layer, ExtendedGpuLayer, StringComparison.Ordinal)
                || string.Equals(layer, cfg.RequiresGraphicsCategory, StringComparison.Ordinal))
                return !effectiveSource && !effectiveCore && isRequiresGraphics;

            if (string.Equals(layer, ExtendedLayer, StringComparison.Ordinal))
                return !effectiveSource && !effectiveCore && !isRequiresGraphics;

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
            if (testRoot == null)
                throw new ArgumentNullException(nameof(testRoot));
            if (shardCount < 1)
                throw new ArgumentOutOfRangeException(nameof(shardCount), "shardCount must be >= 1");
            if (shardIndex < 0 || shardIndex >= shardCount)
                throw new ArgumentOutOfRangeException(nameof(shardIndex), "shardIndex must be in [0, shardCount)");
            if (shardCount > 1 && !string.Equals(layer, ExtendedLayer, StringComparison.Ordinal))
                throw new InvalidOperationException($"Sharding is only supported for layer '{ExtendedLayer}', not '{layer}'.");

            CiQualityGateCategoryConfig cfg = categoryConfig ?? CiQualityGateCategoryConfig.Default;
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
            if (matchedLeafCount == 0)
            {
                return new Filter
                {
                    testMode = TestMode.EditMode,
                    testNames = Array.Empty<string>(),
                };
            }

            var selectedFullNames = new HashSet<string>(selectedEntries.Select(e => e.FullName), StringComparer.Ordinal);
            string[] matchedAssemblies = selectedEntries
                .Select(e => e.AssemblyName)
                .Where(a => !string.IsNullOrWhiteSpace(a))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(a => a, StringComparer.Ordinal)
                .ToArray();

            // Fast path 1 (O(1) filter terms): exact category + assembly filter when mathematically proven
            // 1-to-1 equivalent to selectedFullNames with zero Explicit/NotRunnable leaves in matched assemblies.
            if (shardCount == 1)
            {
                Filter categoryFilter = TryBuildExactCategoryFilter(layer, testRoot, matchedAssemblies, selectedFullNames, matchedLeafCount, cfg);
                if (categoryFilter != null)
                    return categoryFilter;
            }

            // Fast path 2 (universal exact fallback, incl. sharding / GraphicsAssemblyNames / Explicit leaves):
            // bottom-up subtree compression to globally-unique homogeneous suites (assemblies, namespaces, fixtures).
            string[] compressedNames = CompressFilterNames(testRoot, selectedFullNames);
            return new Filter
            {
                testMode = TestMode.EditMode,
                assemblyNames = matchedAssemblies.Length > 0 ? matchedAssemblies : null,
                testNames = compressedNames,
            };
        }

        public static string[] CompressFilterNames(ITestAdaptor testRoot, ISet<string> selectedLeafFullNames)
        {
            if (testRoot == null || selectedLeafFullNames == null || selectedLeafFullNames.Count == 0)
                return Array.Empty<string>();

            var keyCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            CountFilterKeys(testRoot, keyCounts);

            var emitted = new List<string>();
            CompressSubtree(testRoot, isRoot: true, selectedLeafFullNames, keyCounts, emitted);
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
            ISet<string> selectedLeafFullNames,
            Dictionary<string, int> keyCounts,
            List<string> emitted)
        {
            if (node == null)
                return (0, true);

            if (!node.HasChildren || node.Children == null)
            {
                if (string.IsNullOrWhiteSpace(node.FullName)
                    || node.RunState == RunState.NotRunnable
                    || node.RunState == RunState.Explicit)
                    return (0, false);

                if (selectedLeafFullNames.Contains(node.FullName))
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
                var (childSelected, childPure) = CompressSubtree(child, isRoot: false, selectedLeafFullNames, keyCounts, emitted);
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
            ISet<string> selectedFullNames,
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
                bool expected = selectedFullNames.Contains(node.FullName);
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
            CiQualityGateCategoryConfig cfg = categoryConfig ?? CiQualityGateCategoryConfig.Default;
            string[] effectivePrefixes = (assemblyPrefixes != null && assemblyPrefixes.Length > 0)
                ? assemblyPrefixes
                : cfg.DefaultAssemblyPrefixes;
            var perAsm = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
            int total = 0, source = 0, core = 0, extended = 0, extendedGpu = 0;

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
                if (string.IsNullOrWhiteSpace(node.FullName) || node.RunState == RunState.NotRunnable || node.RunState == RunState.Explicit)
                    return;
                if (!MatchesAssemblyPrefixes(nextAsm, effectivePrefixes))
                    return;

                string[] cats = node.Categories ?? Array.Empty<string>();
                string bucket = MatchesLayerCategories(SourceLayer, cats, cfg, nextAsm) ? SourceLayer
                    : MatchesLayerCategories(CoreLayer, cats, cfg, nextAsm) ? CoreLayer
                    : MatchesLayerCategories(ExtendedGpuLayer, cats, cfg, nextAsm) ? ExtendedGpuLayer
                    : ExtendedLayer;
                total++;
                if (bucket == SourceLayer) source++;
                else if (bucket == CoreLayer) core++;
                else if (bucket == ExtendedGpuLayer) extendedGpu++;
                else extended++;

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
            return new Dictionary<string, object>
            {
                ["assemblyPrefixes"] = effectivePrefixes,
                ["totalDiscovered"] = total,
                [SourceLayer] = source,
                [CoreLayer] = core,
                [ExtendedLayer] = extended,
                [ExtendedGpuLayer] = extendedGpu,
                ["partitionInvariantHolds"] = (source + core + extended + extendedGpu) == total,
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
