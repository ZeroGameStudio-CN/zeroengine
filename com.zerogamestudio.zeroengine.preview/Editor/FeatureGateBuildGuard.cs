using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;

namespace ZeroEngine.Preview.Editor
{
    /// <summary>
    /// Read-only Editor build isolation guard that audits active BuildSettings scenes,
    /// Resources assets and caller-supplied shipped paths (e.g. Addressables) against
    /// unreleased feature gates' declared <see cref="FeatureGateDescriptor.DevelopmentAssetRoots"/>.
    /// </summary>
    public static class FeatureGateBuildGuard
    {
        public static IReadOnlyList<string> CollectDefaultShippedPaths(IEnumerable<string> additionalShippedPaths = null)
        {
            var shipped = new List<string>();

            foreach (var scene in EditorBuildSettings.scenes)
            {
                if (scene != null && scene.enabled && !string.IsNullOrWhiteSpace(scene.path))
                    shipped.Add(scene.path);
            }

            foreach (string guid in AssetDatabase.FindAssets(string.Empty, new[] { "Assets" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path)) continue;
                string normalized = FeatureGateDescriptor.NormalizeRelativePath(path);
                if (normalized.IndexOf("/Resources/", StringComparison.OrdinalIgnoreCase) >= 0)
                    shipped.Add(normalized);
            }

            if (additionalShippedPaths != null)
                shipped.AddRange(additionalShippedPaths.Where(p => !string.IsNullOrWhiteSpace(p)));

            return Array.AsReadOnly(shipped
                .Select(FeatureGateDescriptor.NormalizeRelativePath)
                .Where(p => !string.IsNullOrEmpty(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray());
        }

        public static FeatureGateIsolationReport EvaluateCurrentBuild(
            IEnumerable<string> additionalShippedPaths = null,
            IEnumerable<FeatureGateDescriptor> descriptors = null)
        {
            var gates = descriptors ?? FeatureGateDiscovery.DiscoverAll();
            var shipped = CollectDefaultShippedPaths(additionalShippedPaths);
            return FeatureGateIsolationAudit.Evaluate(gates, shipped);
        }

        public static void AssertClean(FeatureGateIsolationReport report)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            if (!report.IsClean)
                throw new BuildFailedException(report.FormatSummary());
        }
    }
}
