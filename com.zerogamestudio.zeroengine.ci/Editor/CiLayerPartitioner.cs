using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
            public LayerTestEntry(string fullName, string fixtureKey)
            {
                FullName = fullName;
                FixtureKey = fixtureKey;
            }

            public string FullName { get; }
            public string FixtureKey { get; }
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

            return new Filter
            {
                testMode = TestMode.EditMode,
                testNames = selectedEntries
                    .Select(entry => entry.FullName)
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(name => name, StringComparer.Ordinal)
                    .ToArray()
            };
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
            output.Add(new LayerTestEntry(node.FullName, fixtureKey));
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
