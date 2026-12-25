using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ZeroEngine.Preview
{
    public sealed class FeatureGateIsolationViolation
    {
        public string GateId { get; }
        public FeatureReleaseStage Stage { get; }
        public string DeclaredRoot { get; }
        public string AssetPath { get; }
        public string Reason { get; }

        public FeatureGateIsolationViolation(
            string gateId,
            FeatureReleaseStage stage,
            string declaredRoot,
            string assetPath,
            string reason)
        {
            GateId = gateId ?? string.Empty;
            Stage = stage;
            DeclaredRoot = declaredRoot ?? string.Empty;
            AssetPath = assetPath ?? string.Empty;
            Reason = reason ?? string.Empty;
        }
    }

    public sealed class FeatureGateIsolationReport
    {
        public int CheckedGateCount { get; }
        public int CheckedAssetCount { get; }
        public IReadOnlyList<FeatureGateIsolationViolation> Violations { get; }
        public bool IsClean => Violations.Count == 0;

        public FeatureGateIsolationReport(
            int checkedGateCount,
            int checkedAssetCount,
            IEnumerable<FeatureGateIsolationViolation> violations)
        {
            CheckedGateCount = checkedGateCount;
            CheckedAssetCount = checkedAssetCount;
            Violations = Array.AsReadOnly((violations ?? Array.Empty<FeatureGateIsolationViolation>()).ToArray());
        }

        public string FormatSummary()
        {
            if (IsClean)
                return $"Feature gate isolation PASS: checked {CheckedGateCount} gate(s) against {CheckedAssetCount} shipped asset path(s); 0 leaks.";

            var builder = new StringBuilder();
            builder.AppendLine($"Feature gate isolation FAILED: {Violations.Count} violation(s) across {CheckedGateCount} gate(s) and {CheckedAssetCount} shipped asset path(s):");
            foreach (var violation in Violations)
            {
                builder.Append(" - [").Append(violation.GateId).Append(" / ").Append(violation.Stage).Append("] ");
                if (!string.IsNullOrEmpty(violation.AssetPath))
                    builder.Append(violation.AssetPath).Append(" <= ").Append(violation.DeclaredRoot).Append(": ");
                builder.AppendLine(violation.Reason);
            }
            return builder.ToString().TrimEnd();
        }
    }

    /// <summary>
    /// Pure read-only build isolation audit verifying that unreleased feature gates do not leak
    /// declared development asset roots into formal shipped scenes, Resources, Addressables or build inputs.
    /// </summary>
    public static class FeatureGateIsolationAudit
    {
        public static FeatureGateIsolationReport Evaluate(
            IEnumerable<FeatureGateDescriptor> descriptors,
            IEnumerable<string> shippedAssetPaths)
        {
            if (descriptors == null) throw new ArgumentNullException(nameof(descriptors));
            if (shippedAssetPaths == null) throw new ArgumentNullException(nameof(shippedAssetPaths));

            var gateList = descriptors.ToList();
            var normalizedAssets = shippedAssetPaths
                .Select(FeatureGateDescriptor.NormalizeRelativePath)
                .Where(p => !string.IsNullOrEmpty(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var violations = new List<FeatureGateIsolationViolation>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var gate in gateList)
            {
                if (gate == null)
                {
                    violations.Add(new FeatureGateIsolationViolation(
                        string.Empty,
                        FeatureReleaseStage.InDevelopment,
                        string.Empty,
                        string.Empty,
                        "Null feature gate descriptor cannot be audited."));
                    continue;
                }

                if (!seenIds.Add(gate.Id))
                {
                    violations.Add(new FeatureGateIsolationViolation(
                        gate.Id,
                        gate.Stage,
                        string.Empty,
                        string.Empty,
                        "Duplicate feature gate ID detected during isolation audit."));
                    continue;
                }

                if (!gate.RequiresAssetIsolation) continue;

                foreach (string rawRoot in gate.DevelopmentAssetRoots)
                {
                    if (!FeatureGateDescriptor.IsValidDevelopmentAssetRoot(rawRoot, out string root, out string reason))
                    {
                        violations.Add(new FeatureGateIsolationViolation(gate.Id, gate.Stage, rawRoot, string.Empty, reason));
                        continue;
                    }

                    string rootPrefix = root + "/";
                    foreach (string asset in normalizedAssets)
                    {
                        if (string.Equals(asset, root, StringComparison.OrdinalIgnoreCase)
                            || asset.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                        {
                            violations.Add(new FeatureGateIsolationViolation(
                                gate.Id,
                                gate.Stage,
                                root,
                                asset,
                                "Unreleased feature development asset leaked into formal shipped build inputs."));
                        }
                    }
                }
            }

            return new FeatureGateIsolationReport(gateList.Count, normalizedAssets.Length, violations);
        }
    }
}
