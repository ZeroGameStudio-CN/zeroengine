using System;
using System.Collections.Generic;

namespace ZeroEngine.ProjectAtlas.Editor
{
    public enum SnapshotCaptureDecision : byte
    {
        SkipUpToDate = 0,
        CaptureNew = 1,
        CaptureStale = 2,
        PruneOrphan = 3
    }

    public readonly struct SnapshotCapturePlanItem
    {
        public SnapshotCapturePlanItem(string key, SnapshotCaptureDecision decision, string expectedHash, string previousHash)
        {
            Key = key ?? string.Empty;
            Decision = decision;
            ExpectedHash = expectedHash ?? string.Empty;
            PreviousHash = previousHash ?? string.Empty;
        }

        public string Key { get; }
        public SnapshotCaptureDecision Decision { get; }
        public string ExpectedHash { get; }
        public string PreviousHash { get; }
    }

    /// <summary>
    /// Deterministic incremental batch snapshot capture planner.
    /// Compares desired (key -> sourceHash) entries against an existing manifest to classify
    /// SkipUpToDate, CaptureNew, CaptureStale, and PruneOrphan work items in sorted key order.
    /// </summary>
    public static class SnapshotCaptureBatchPlanner
    {
        public static List<SnapshotCapturePlanItem> BuildPlan(
            IReadOnlyDictionary<string, string> desiredSourceHashes,
            IReadOnlyDictionary<string, string> existingManifestHashes,
            Func<string, bool> outputArtifactExists = null,
            bool forceRecaptureAll = false)
        {
            if (desiredSourceHashes == null) throw new ArgumentNullException(nameof(desiredSourceHashes));
            var existing = existingManifestHashes ?? new Dictionary<string, string>(StringComparer.Ordinal);
            var plan = new List<SnapshotCapturePlanItem>(desiredSourceHashes.Count + existing.Count);

            var sortedDesiredKeys = new List<string>(desiredSourceHashes.Keys);
            sortedDesiredKeys.Sort(StringComparer.Ordinal);
            for (int i = 0; i < sortedDesiredKeys.Count; i++)
            {
                string key = sortedDesiredKeys[i];
                string desiredHash = desiredSourceHashes[key] ?? string.Empty;
                bool hadPrevious = existing.TryGetValue(key, out string prevHash);
                bool artifactPresent = outputArtifactExists == null || outputArtifactExists(key);

                if (!hadPrevious || !artifactPresent)
                {
                    plan.Add(new SnapshotCapturePlanItem(key, SnapshotCaptureDecision.CaptureNew, desiredHash, prevHash ?? string.Empty));
                }
                else if (forceRecaptureAll || !string.Equals(prevHash, desiredHash, StringComparison.Ordinal))
                {
                    plan.Add(new SnapshotCapturePlanItem(key, SnapshotCaptureDecision.CaptureStale, desiredHash, prevHash ?? string.Empty));
                }
                else
                {
                    plan.Add(new SnapshotCapturePlanItem(key, SnapshotCaptureDecision.SkipUpToDate, desiredHash, prevHash ?? string.Empty));
                }
            }

            var orphanKeys = new List<string>();
            foreach (var kv in existing)
            {
                if (!desiredSourceHashes.ContainsKey(kv.Key))
                    orphanKeys.Add(kv.Key);
            }
            orphanKeys.Sort(StringComparer.Ordinal);
            for (int i = 0; i < orphanKeys.Count; i++)
            {
                string key = orphanKeys[i];
                plan.Add(new SnapshotCapturePlanItem(key, SnapshotCaptureDecision.PruneOrphan, string.Empty, existing[key] ?? string.Empty));
            }

            return plan;
        }
    }

    public enum BuildGuardSeverity : byte
    {
        Info = 0,
        Warning = 1,
        Blocker = 2
    }

    public readonly struct BuildGuardIssue
    {
        public BuildGuardIssue(string ruleId, BuildGuardSeverity severity, string assetPath, string message)
        {
            RuleId = ruleId ?? string.Empty;
            Severity = severity;
            AssetPath = assetPath ?? string.Empty;
            Message = message ?? string.Empty;
        }

        public string RuleId { get; }
        public BuildGuardSeverity Severity { get; }
        public string AssetPath { get; }
        public string Message { get; }
    }

    public interface IBuildGuardRule
    {
        string RuleId { get; }
        void Evaluate(List<BuildGuardIssue> issues);
    }

    public sealed class BuildGuardReport
    {
        public BuildGuardReport(List<BuildGuardIssue> issues)
        {
            Issues = issues ?? new List<BuildGuardIssue>();
            for (int i = 0; i < Issues.Count; i++)
            {
                if (Issues[i].Severity == BuildGuardSeverity.Blocker) BlockerCount++;
                else if (Issues[i].Severity == BuildGuardSeverity.Warning) WarningCount++;
            }
        }

        public IReadOnlyList<BuildGuardIssue> Issues { get; }
        public int BlockerCount { get; }
        public int WarningCount { get; }
        public bool Passed => BlockerCount == 0;
    }

    /// <summary>
    /// Fail-closed pre-build guard pipeline. Any unhandled rule exception is captured as a Blocker issue
    /// so broken audit rules can never silently pass a build gate.
    /// </summary>
    public static class BuildGuardRunner
    {
        public static BuildGuardReport Run(IEnumerable<IBuildGuardRule> rules)
        {
            var issues = new List<BuildGuardIssue>();
            if (rules == null)
                return new BuildGuardReport(issues);

            foreach (var rule in rules)
            {
                if (rule == null) continue;
                try
                {
                    rule.Evaluate(issues);
                }
                catch (Exception ex)
                {
                    issues.Add(new BuildGuardIssue(
                        string.IsNullOrWhiteSpace(rule.RuleId) ? rule.GetType().Name : rule.RuleId,
                        BuildGuardSeverity.Blocker,
                        string.Empty,
                        $"Unhandled guard exception ({ex.GetType().Name}): {ex.Message}"));
                }
            }
            return new BuildGuardReport(issues);
        }
    }
}
