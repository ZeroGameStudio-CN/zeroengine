using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace ZeroEngine.CI
{
    public sealed class CiQualityGateCategoryConfig
    {
        public static readonly CiQualityGateCategoryConfig Default = new CiQualityGateCategoryConfig();

        public string FastEditModeLayer { get; set; } = "ZGS.FastEditMode";
        public string AgentDefaultEditModeLayer { get; set; } = "ZGS.AgentDefaultEditMode";
        public string SourceCheckCategory { get; set; } = "ZGS.SourceCheck";
        public string SlowEditModeCategory { get; set; } = "ZGS.SlowEditMode";
        public string ReleaseCoreCategory { get; set; } = "ZGS.ReleaseCore";
        public string RequiresGraphicsCategory { get; set; } = CiLayerPartitioner.DefaultRequiresGraphicsCategory;
        public string[] DefaultAssemblyPrefixes { get; set; } = { "ZeroEngine." };
        public string[] GraphicsAssemblyNames { get; set; } = Array.Empty<string>();
    }

    public sealed class CiReadinessResult
    {
        public bool Passed { get; set; }
        public string Status { get; set; } = "Fail";
        public string Summary { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
    }

    public interface ICiQualityGateReadinessProvider
    {
        object CaptureStartupConsoleSnapshot();
        CiReadinessResult Evaluate(
            string outputDir,
            string preReadinessJsonPath,
            string unityLogPath,
            object startupSnapshot,
            IReadOnlyList<string> outOfTestConsoleErrors);
    }

    public sealed class CiQualityGateAdapterConfig
    {
        public string ProjectId { get; set; } = "UnknownProject";
        public string ConfigRelativePath { get; set; } = "Tools/CI/quality-gate.config.json";
        public string LegacyCliArgPrefix { get; set; } = string.Empty;
        public CiQualityGateCategoryConfig Categories { get; set; } = new CiQualityGateCategoryConfig();
        public ICiQualityGateReadinessProvider ReadinessProvider { get; set; }
    }

    public sealed class CiQualityGateProfilePlan
    {
        public CiQualityGateProfilePlan(
            string profileName,
            string[] layers,
            bool includeReadiness,
            bool allowSharding = false,
            bool continueOnLayerFailure = false,
            string graphicsMode = "none",
            string[] testAssemblyPrefixes = null,
            string[] graphicsAssemblyNames = null)
        {
            ProfileName = profileName;
            Layers = layers;
            IncludeReadiness = includeReadiness;
            AllowSharding = allowSharding;
            ContinueOnLayerFailure = continueOnLayerFailure;
            GraphicsMode = string.IsNullOrWhiteSpace(graphicsMode) ? "none" : graphicsMode.Trim().ToLowerInvariant();
            TestAssemblyPrefixes = testAssemblyPrefixes;
            GraphicsAssemblyNames = graphicsAssemblyNames;
        }

        public string ProfileName { get; }
        public string[] Layers { get; }
        public bool IncludeReadiness { get; }
        public bool AllowSharding { get; }
        public bool ContinueOnLayerFailure { get; }
        public string GraphicsMode { get; }
        public string[] TestAssemblyPrefixes { get; }
        public string[] GraphicsAssemblyNames { get; }
    }

    public sealed class CiLayerOutcome
    {
        public string Status;
        public bool LayerFailed;
        public bool CanContinue;
        public string AbortReason;
        public List<string> FailureReasons;
        public string Message;
    }

    public static class CiQualityGateUtilities
    {
        public static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static bool IsAcceptableRootStatus(
            string rootStatus,
            int passCount,
            int failCount,
            int skipCount,
            int inconclusiveCount)
        {
            if (failCount > 0 || inconclusiveCount > 0 || passCount <= 0)
                return false;
            if (string.Equals(rootStatus, "Passed", StringComparison.OrdinalIgnoreCase))
                return true;
            return string.Equals(rootStatus, "Skipped", StringComparison.OrdinalIgnoreCase) && skipCount > 0;
        }

        public static CiLayerOutcome EvaluateLayerOutcome(
            int expectedTestCount,
            int passCount,
            int failCount,
            int skipCount,
            int inconclusiveCount,
            bool rootPassed,
            string progressFailure)
        {
            int executed = passCount + failCount + inconclusiveCount;
            int actualTotal = executed + skipCount;
            bool countMismatch = expectedTestCount > 0 && actualTotal != expectedTestCount;
            bool progressFailed = !string.IsNullOrEmpty(progressFailure);
            bool zeroExecuted = executed <= 0 || passCount <= 0;

            var reasons = new List<string>();
            if (progressFailed) reasons.Add("progress_recorder_failed");
            if (zeroExecuted) reasons.Add("zero_executed");
            if (failCount > 0) reasons.Add("test_failures");
            if (inconclusiveCount > 0) reasons.Add("inconclusive_tests");
            if (!rootPassed) reasons.Add("root_status_failed");
            if (countMismatch) reasons.Add("count_mismatch");

            bool canContinue = !progressFailed && !zeroExecuted;
            bool layerFailed = reasons.Count > 0;
            string status = !canContinue ? "INFRA_FAIL" : (layerFailed ? "FAIL" : "PASS");
            string abortReason = progressFailed ? $"progress_recorder_failed: {progressFailure}"
                : zeroExecuted ? $"zero_executed (total={actualTotal}, passed={passCount}, skipped={skipCount})"
                : string.Empty;

            var parts = new List<string>();
            if (progressFailed) parts.Add($"Progress recorder failed: {progressFailure}");
            if (zeroExecuted) parts.Add($"Zero executed/passed EditMode tests (total={actualTotal}, passed={passCount}, skipped={skipCount})");
            if (!rootPassed || failCount > 0 || inconclusiveCount > 0)
                parts.Add($"Root test status was {(rootPassed ? "Passed" : "Failed")} (passed={passCount}, failed={failCount}, skipped={skipCount}, inconclusive={inconclusiveCount})");
            if (countMismatch) parts.Add($"Test count mismatch (expected={expectedTestCount}, actual={actualTotal})");

            return new CiLayerOutcome
            {
                Status = status,
                LayerFailed = layerFailed,
                CanContinue = canContinue,
                AbortReason = abortReason,
                FailureReasons = reasons,
                Message = parts.Count > 0 ? string.Join("; ", parts) + "." : "Completed.",
            };
        }

        public static string ResolveLayerXmlName(string layer)
        {
            if (string.Equals(layer, CiLayerPartitioner.SourceLayer, StringComparison.OrdinalIgnoreCase))
                return "SourceCheck.xml";
            if (string.Equals(layer, CiLayerPartitioner.CoreLayer, StringComparison.OrdinalIgnoreCase))
                return "CoreEditMode.xml";
            if (string.Equals(layer, CiLayerPartitioner.ExtendedLayer, StringComparison.OrdinalIgnoreCase))
                return "ExtendedEditMode.xml";
            if (string.Equals(layer, CiLayerPartitioner.ExtendedGpuLayer, StringComparison.OrdinalIgnoreCase))
                return "ExtendedGpuEditMode.xml";
            if (string.Equals(layer, CiLayerPartitioner.SlowLayer, StringComparison.OrdinalIgnoreCase))
                return "SlowEditMode.xml";
            if (string.Equals(layer, CiLayerPartitioner.FastLayer, StringComparison.OrdinalIgnoreCase))
                return "FastEditMode.xml";
            throw new ArgumentException($"Unsupported CI quality gate layer: '{layer}'");
        }

        public static void ValidateShardArguments(CiQualityGateProfilePlan plan, int shardIndex, int shardCount)
        {
            if (plan == null)
                throw new ArgumentNullException(nameof(plan));
            if (shardCount < 1)
                throw new ArgumentOutOfRangeException(nameof(shardCount), $"Invalid shardCount={shardCount}; must be >= 1.");
            if (shardIndex < 0 || shardIndex >= shardCount)
                throw new ArgumentOutOfRangeException(nameof(shardIndex), $"Invalid shardIndex={shardIndex} for shardCount={shardCount}.");
            if (shardCount > 1 && !plan.AllowSharding)
                throw new ArgumentException($"Sharding (shardCount={shardCount}) is not permitted for profile '{plan.ProfileName}'.");
            if (shardCount > 1 && plan.Layers != null)
            {
                for (int i = 0; i < plan.Layers.Length; i++)
                {
                    if (!string.Equals(plan.Layers[i], CiLayerPartitioner.ExtendedLayer, StringComparison.Ordinal))
                        throw new ArgumentException($"Sharding (shardCount={shardCount}) is unsupported for non-Extended layer '{plan.Layers[i]}' in profile '{plan.ProfileName}'.");
                }
            }
        }

        public static string GetGateArgument(string[] args, string suffix, string legacyPrefix = null, bool allowNegativeNumber = false)
        {
            string val = GetArgument(args, "-ciGate" + suffix, allowNegativeNumber);
            if (val != null || string.IsNullOrWhiteSpace(legacyPrefix))
                return val;
            return GetArgument(args, legacyPrefix + suffix, allowNegativeNumber);
        }

        public static string GetArgument(string[] args, string name, bool allowNegativeNumber = false)
        {
            if (args == null)
                return null;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                {
                    string val = args[i + 1];
                    if (string.IsNullOrEmpty(val))
                        return null;
                    if (val.StartsWith("-", StringComparison.Ordinal))
                    {
                        if (allowNegativeNumber && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                            return val;
                        return null;
                    }
                    return val;
                }
            }
            return null;
        }

        public static int ParseStrictIntOrDefault(string raw, int fallback, string argName)
        {
            if (raw == null)
                return fallback;
            if (!int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                throw new ArgumentException($"Invalid integer value '{raw}' for {argName}");
            return parsed;
        }

        public static void WriteAtomicText(string path, string content)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(tmp, content, Utf8NoBom);
            if (File.Exists(path))
                File.Replace(tmp, path, destinationBackupFileName: null, ignoreMetadataErrors: true);
            else
                File.Move(tmp, path);
        }
    }
}
