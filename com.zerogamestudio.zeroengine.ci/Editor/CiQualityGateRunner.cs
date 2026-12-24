using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.TestTools.TestRunner.Api;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace ZeroEngine.CI
{
    /// <summary>
    /// Project-agnostic single-Unity-process CI quality gate orchestrator for Unity 6+.
    /// Projects construct a thin CiQualityGateAdapterConfig and call CiQualityGateRunner.Run(adapter).
    /// </summary>
    public static class CiQualityGateRunner
    {
        public const string PackageVersion = "0.1.8";
        public const int SuccessExitCode = 0;
        public const int GateFailureExitCode = 2;
        public const int ConfigurationExitCode = 3;

        private static CiGateSession activeSession;
        private static bool singletonQuittingFieldResolved;
        private static FieldInfo cachedSingletonQuittingField;

        [InitializeOnLoadMethod]
        private static void RegisterPlayModeStateResetHook()
        {
            EditorApplication.playModeStateChanged -= HandlePlayModeStateChanged;
            EditorApplication.playModeStateChanged += HandlePlayModeStateChanged;
        }

        private static void HandlePlayModeStateChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.EnteredEditMode)
                ResetStaleSingletonQuittingStateIfEditMode();
        }

        public static void ResetStaleSingletonQuittingStateIfEditMode()
        {
            if (Application.isPlaying)
                return;
            try
            {
                if (!singletonQuittingFieldResolved)
                {
                    singletonQuittingFieldResolved = true;
                    Type stateType = Type.GetType("ZeroEngine.Core.SingletonRuntimeState, ZeroEngine.Core", throwOnError: false);
                    FieldInfo field = stateType?.GetField("ApplicationIsQuitting", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                    cachedSingletonQuittingField = (field != null && field.FieldType == typeof(bool)) ? field : null;
                }
                if (cachedSingletonQuittingField != null && cachedSingletonQuittingField.GetValue(null) is bool isQuitting && isQuitting)
                    cachedSingletonQuittingField.SetValue(null, false);
            }
            catch
            {
                // Optional ZeroEngine.Core assembly may not be present in every project.
            }
        }

        private sealed class GateConfigDocument
        {
            [JsonProperty("graphicsAssemblyNames")]
            public string[] GraphicsAssemblyNames { get; set; }

            [JsonProperty("profiles")]
            public Dictionary<string, GateConfigProfileEntry> Profiles { get; set; }
        }

        private sealed class GateConfigProfileEntry
        {
            [JsonProperty("profileName")]
            public string ProfileName { get; set; }

            [JsonProperty("aliases")]
            public string[] Aliases { get; set; }

            [JsonProperty("graphicsMode")]
            public string GraphicsMode { get; set; }

            [JsonProperty("layers")]
            public string[] Layers { get; set; }

            [JsonProperty("testAssemblyPrefixes")]
            public string[] TestAssemblyPrefixes { get; set; }

            [JsonProperty("includeReadiness")]
            public bool IncludeReadiness { get; set; }

            [JsonProperty("allowSharding")]
            public bool AllowSharding { get; set; }

            [JsonProperty("continueOnLayerFailure")]
            public bool ContinueOnLayerFailure { get; set; }
        }

        public static CiQualityGateProfilePlan ResolveProfilePlan(string rawProfile, string configRelativePath = "Tools/CI/quality-gate.config.json")
        {
            string key = (rawProfile ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(key))
                throw new ArgumentException($"Unsupported CI quality gate profile: '{rawProfile}'");

            string configPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", configRelativePath ?? "Tools/CI/quality-gate.config.json"));
            if (File.Exists(configPath))
            {
                GateConfigDocument doc = JsonConvert.DeserializeObject<GateConfigDocument>(File.ReadAllText(configPath, CiQualityGateUtilities.Utf8NoBom));
                if (doc?.Profiles == null || doc.Profiles.Count == 0)
                    throw new InvalidOperationException($"Invalid quality gate config (missing profiles): {configPath}");

                // Enforce global case-insensitive uniqueness of mode keys FIRST, then canonical profileNames & aliases.
                var seenModeKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string modeKey in doc.Profiles.Keys)
                {
                    string trimmed = (modeKey ?? string.Empty).Trim();
                    if (string.IsNullOrEmpty(trimmed))
                        throw new InvalidOperationException($"Empty quality gate profile key in {configPath}");
                    if (seenModeKeys.TryGetValue(trimmed, out string existingKey))
                        throw new InvalidOperationException($"Case-insensitive duplicate quality gate profile key '{existingKey}' and '{modeKey}' in {configPath}");
                    seenModeKeys[trimmed] = modeKey;
                }

                var claimedNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (KeyValuePair<string, GateConfigProfileEntry> kv in doc.Profiles)
                {
                    GateConfigProfileEntry entry = kv.Value;
                    if (entry == null)
                        continue;
                    string canonical = string.IsNullOrWhiteSpace(entry.ProfileName) ? kv.Key : entry.ProfileName.Trim();
                    void Claim(string token)
                    {
                        string t = (token ?? string.Empty).Trim();
                        if (string.IsNullOrEmpty(t))
                            return;
                        if (claimedNames.TryGetValue(t, out string owner) && !string.Equals(owner, kv.Key, StringComparison.Ordinal))
                            throw new InvalidOperationException($"Duplicate quality gate profile name/alias '{t}' across profiles '{owner}' and '{kv.Key}' in {configPath}");
                        claimedNames[t] = kv.Key;
                    }
                    Claim(kv.Key);
                    Claim(canonical);
                    if (entry.Aliases != null)
                    {
                        for (int i = 0; i < entry.Aliases.Length; i++)
                            Claim(entry.Aliases[i]);
                    }
                }

                foreach (KeyValuePair<string, GateConfigProfileEntry> kv in doc.Profiles)
                {
                    GateConfigProfileEntry entry = kv.Value;
                    if (entry == null || entry.Layers == null || entry.Layers.Length == 0)
                        continue;

                    string canonicalName = string.IsNullOrWhiteSpace(entry.ProfileName) ? kv.Key : entry.ProfileName.Trim();
                    bool matched = string.Equals(key, kv.Key, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(key, canonicalName, StringComparison.OrdinalIgnoreCase);
                    if (!matched && entry.Aliases != null)
                    {
                        for (int i = 0; i < entry.Aliases.Length; i++)
                        {
                            if (string.Equals(key, entry.Aliases[i], StringComparison.OrdinalIgnoreCase))
                            {
                                matched = true;
                                break;
                            }
                        }
                    }

                    if (matched)
                    {
                        return new CiQualityGateProfilePlan(
                            canonicalName,
                            entry.Layers,
                            entry.IncludeReadiness,
                            entry.AllowSharding,
                            entry.ContinueOnLayerFailure,
                            entry.GraphicsMode,
                            entry.TestAssemblyPrefixes,
                            doc.GraphicsAssemblyNames);
                    }
                }

                throw new ArgumentException($"Unsupported CI quality gate profile: '{rawProfile}'");
            }

            if (string.Equals(key, "ReleaseCore", StringComparison.OrdinalIgnoreCase))
                return new CiQualityGateProfilePlan("ReleaseCore", new[] { CiLayerPartitioner.CoreLayer }, includeReadiness: true);
            if (string.Equals(key, "Extended", StringComparison.OrdinalIgnoreCase))
                return new CiQualityGateProfilePlan("Extended", new[] { CiLayerPartitioner.ExtendedLayer, CiLayerPartitioner.SourceLayer }, includeReadiness: false, continueOnLayerFailure: true);
            if (string.Equals(key, "ExtendedGpu", StringComparison.OrdinalIgnoreCase))
                return new CiQualityGateProfilePlan("ExtendedGpu", new[] { CiLayerPartitioner.ExtendedGpuLayer }, includeReadiness: false, graphicsMode: "gpu");
            if (string.Equals(key, "Fast", StringComparison.OrdinalIgnoreCase) || string.Equals(key, "LocalFast", StringComparison.OrdinalIgnoreCase))
                return new CiQualityGateProfilePlan("LocalFast", new[] { CiLayerPartitioner.FastLayer }, includeReadiness: true);
            if (string.Equals(key, "Full", StringComparison.OrdinalIgnoreCase) || string.Equals(key, "PreSubmitEditMode", StringComparison.OrdinalIgnoreCase))
                return new CiQualityGateProfilePlan("PreSubmitEditMode", new[] { CiLayerPartitioner.FastLayer, CiLayerPartitioner.SourceLayer, CiLayerPartitioner.SlowLayer }, includeReadiness: true);
            throw new ArgumentException($"Unsupported CI quality gate profile: '{rawProfile}'");
        }

        public static string[] ResolveExpectedEditModeStages(string rawProfile, string configRelativePath = "Tools/CI/quality-gate.config.json")
        {
            if (string.IsNullOrWhiteSpace(rawProfile))
                return Array.Empty<string>();
            try
            {
                CiQualityGateProfilePlan plan = ResolveProfilePlan(rawProfile, configRelativePath);
                if (plan?.Layers == null || plan.Layers.Length == 0)
                    return Array.Empty<string>();
                var stages = new string[plan.Layers.Length];
                for (int i = 0; i < plan.Layers.Length; i++)
                    stages[i] = "editmode-" + plan.Layers[i];
                return stages;
            }
            catch (ArgumentException)
            {
                return Array.Empty<string>();
            }
        }

        public static string CompareLeafIdentityMultisetsForTests(
            Dictionary<string, int> expected,
            Dictionary<string, int> actual)
        {
            return CiGateSession.CompareLeafIdentityMultisets(expected, actual);
        }

        public static void Run(CiQualityGateAdapterConfig adapter)
        {
            CiQualityGateAdapterConfig cfg = adapter ?? new CiQualityGateAdapterConfig();
            try
            {
                CiBatchUvcsGuard.EngageIfConfigured();
                CiReadOnlyAssetHygieneGuard.ClearStartupDirtyQualitySettings(Application.isBatchMode);
                string[] args = Environment.GetCommandLineArgs();
                string legacy = cfg.LegacyCliArgPrefix;
                string profileArg = CiQualityGateUtilities.GetGateArgument(args, "Profile", legacy) ?? "ReleaseCore";
                string outputDir = CiQualityGateUtilities.GetGateArgument(args, "OutputDir", legacy);
                string logPath = CiQualityGateUtilities.GetGateArgument(args, "LogPath", legacy) ?? string.Empty;
                string branch = CiQualityGateUtilities.GetGateArgument(args, "Branch", legacy) ?? "/main";
                string changeset = CiQualityGateUtilities.GetGateArgument(args, "Changeset", legacy) ?? string.Empty;
                string runId = CiQualityGateUtilities.GetGateArgument(args, "RunId", legacy) ?? string.Empty;
                int shardIndex = CiQualityGateUtilities.ParseStrictIntOrDefault(CiQualityGateUtilities.GetGateArgument(args, "ShardIndex", legacy, allowNegativeNumber: true), 0, "-ciGateShardIndex");
                int shardCount = CiQualityGateUtilities.ParseStrictIntOrDefault(CiQualityGateUtilities.GetGateArgument(args, "ShardCount", legacy, allowNegativeNumber: true), 1, "-ciGateShardCount");
                int layerTimeoutSec = CiQualityGateUtilities.ParseStrictIntOrDefault(CiQualityGateUtilities.GetGateArgument(args, "LayerTimeoutSec", legacy, allowNegativeNumber: true), 0, "-ciGateLayerTimeoutSec");
                bool requireGraphicsArg = string.Equals(CiQualityGateUtilities.GetGateArgument(args, "RequireGraphics", legacy), "1", StringComparison.Ordinal);

                if (string.IsNullOrWhiteSpace(outputDir))
                    throw new ArgumentException("Missing required argument: -ciGateOutputDir <directory>");

                CiQualityGateProfilePlan plan = ResolveProfilePlan(profileArg, cfg.ConfigRelativePath);
                bool requireGraphics = requireGraphicsArg || string.Equals(plan.GraphicsMode, "gpu", StringComparison.OrdinalIgnoreCase);
                CiQualityGateUtilities.ValidateShardArguments(plan, shardIndex, shardCount);
                Directory.CreateDirectory(outputDir);

                activeSession = ScriptableObject.CreateInstance<CiGateSession>();
                activeSession.hideFlags = HideFlags.HideAndDontSave;
                activeSession.Begin(cfg, plan, outputDir, logPath, branch, changeset, runId, shardIndex, shardCount, layerTimeoutSec, requireGraphics);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[{cfg.ProjectId}][CIQualityGate] Failed to start CI quality gate: {ex}");
                CiBatchUvcsGuard.Restore();
                EditorApplication.Exit(ConfigurationExitCode);
            }
        }

        private sealed class CiGateSession : ScriptableObject, ICallbacks
        {
            private CiQualityGateAdapterConfig adapter;
            private TestRunnerApi api;
            private CiQualityGateProfilePlan plan;
            private string outputDir;
            private string logPath;
            private string branch;
            private string changeset;
            private string runId;
            private int shardIndex;
            private int shardCount;
            private int layerTimeoutSec;
            private bool requireGraphics;
            private string startedAtUtc;
            private string layerStartedAtUtc;
            private Stopwatch totalWatch;
            private Stopwatch layerWatch;
            private int currentLayerIndex;
            private int expectedTestCount;
            private string currentFilterStrategy = string.Empty;
            private Dictionary<string, int> expectedLeafIdentities;
            private Dictionary<string, Dictionary<string, int>> sessionBaselineLayerIdentities;
            private readonly Dictionary<string, int> actualLeafIdentities = new Dictionary<string, int>(StringComparer.Ordinal);
            private bool hasFailure;
            private bool finalized;
            private int activeTestCaseDepth;
            private Dictionary<string, object> graphicsProbe;
            private Dictionary<string, object> discoveryCoverage;
            private readonly Dictionary<string, int> asmCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            private readonly Dictionary<string, double> asmDurationMs = new Dictionary<string, double>(StringComparer.Ordinal);
            private object startupConsoleSnapshot;
            private readonly List<string> outOfTestConsoleErrors = new List<string>();
            private CiTestProgressRecorder progressRecorder;
            private readonly List<Dictionary<string, object>> stages = new List<Dictionary<string, object>>();

            private string Tag => $"[{adapter?.ProjectId ?? "ZeroEngine"}][CIQualityGate]";

            public void Begin(
                CiQualityGateAdapterConfig adapterConfig,
                CiQualityGateProfilePlan resolvedPlan,
                string outDir,
                string unityLogPath,
                string gitBranch,
                string cs,
                string gateRunId,
                int shardIdx,
                int shardCnt,
                int perLayerTimeoutSec,
                bool requireGpu)
            {
                adapter = adapterConfig;
                plan = resolvedPlan;
                outputDir = outDir;
                logPath = unityLogPath;
                branch = gitBranch;
                changeset = cs;
                runId = gateRunId ?? string.Empty;
                shardIndex = shardIdx;
                shardCount = shardCnt;
                layerTimeoutSec = Math.Max(0, perLayerTimeoutSec);
                requireGraphics = requireGpu;
                startedAtUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
                totalWatch = Stopwatch.StartNew();
                currentLayerIndex = 0;
                hasFailure = false;
                finalized = false;
                activeTestCaseDepth = 0;

                CiReadOnlyAssetHygieneGuard.BeginSession();
                CiReadOnlyAssetHygieneGuard.SetAuditOutputDir(outputDir);

                startupConsoleSnapshot = adapter.ReadinessProvider?.CaptureStartupConsoleSnapshot();
                Application.logMessageReceived += OnOutOfTestLogMessage;
                EditorApplication.update += OnEditorUpdate;

                if (requireGraphics)
                {
                    graphicsProbe = CiGraphicsCapabilityProbe.Run();
                    bool probeOk = graphicsProbe.TryGetValue("verified", out object vo) && vo is bool b && b;
                    if (!probeOk)
                    {
                        string probeErr = graphicsProbe.TryGetValue("error", out object eo) ? Convert.ToString(eo) : "unknown";
                        hasFailure = true;
                        stages.Add(new Dictionary<string, object>
                        {
                            ["id"] = "status",
                            ["status"] = "INFRA_FAIL",
                            ["startedAt"] = startedAtUtc,
                            ["endedAt"] = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                            ["durationMs"] = 1,
                            ["message"] = $"GPU graphics capability probe failed: {probeErr}",
                            ["canContinue"] = false,
                            ["abortReason"] = "graphics_capability_unverified",
                            ["failureReasons"] = new[] { "graphics_capability_unverified" },
                            ["summary"] = graphicsProbe,
                        });
                        FinalizeAndExit(GateFailureExitCode);
                        return;
                    }
                }

                stages.Add(new Dictionary<string, object>
                {
                    ["id"] = "status",
                    ["status"] = "PASS",
                    ["startedAt"] = startedAtUtc,
                    ["endedAt"] = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                    ["durationMs"] = 1,
                    ["message"] = "Single-Unity CI quality gate session initialized.",
                    ["canContinue"] = true,
                    ["summary"] = new Dictionary<string, object>
                    {
                        ["editorOpen"] = false,
                        ["batchMode"] = Application.isBatchMode,
                        ["graphicsMode"] = plan.GraphicsMode,
                        ["shardIndex"] = shardIndex,
                        ["shardCount"] = shardCount,
                        ["layerTimeoutSec"] = layerTimeoutSec
                    }
                });
                WriteReport("RUNNING", "editmode");

                api = ScriptableObject.CreateInstance<TestRunnerApi>();
                api.RegisterCallbacks(this);
                StartCurrentLayer();
            }

            private string CurrentLayer => plan.Layers[currentLayerIndex];

            private void OnOutOfTestLogMessage(string condition, string stackTrace, LogType type)
            {
                if (activeTestCaseDepth > 0 || finalized)
                    return;
                if (type != LogType.Error && type != LogType.Exception && type != LogType.Assert)
                    return;
                if (!string.IsNullOrEmpty(condition)
                    && condition.IndexOf("[Licensing::Module] Error: Access token is unavailable; failed to update", StringComparison.Ordinal) >= 0)
                    return;
                if (outOfTestConsoleErrors.Count < 32)
                    outOfTestConsoleErrors.Add((condition ?? "<empty>").Split('\n')[0].Trim());
            }

            private void OnEditorUpdate()
            {
                if (finalized || layerTimeoutSec <= 0 || layerWatch == null || !layerWatch.IsRunning)
                    return;
                if (layerWatch.Elapsed.TotalSeconds >= layerTimeoutSec)
                {
                    activeTestCaseDepth = 0;
                    hasFailure = true;
                    string msg = $"Layer '{CurrentLayer}' exceeded in-process timeout ({layerTimeoutSec}s).";
                    Debug.LogError($"{Tag} {msg}");
                    RecordLayerStage(CurrentLayer, "INFRA_FAIL", 0, 0, 0, 1, 0, 0, false, msg, string.Empty, false, "layer_timeout", new List<string> { "layer_timeout" }, expectedTestCount);
                    FinalizeAndExit(GateFailureExitCode);
                }
            }

            private void StartCurrentLayer()
            {
                if (finalized)
                    return;
                try
                {
                    CiBatchUvcsGuard.ShutdownUvcsPluginIfEnabled();
                    if (currentLayerIndex > 0)
                        ResetEditorStateBetweenLayers();
                    expectedTestCount = 0;
                    layerStartedAtUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
                    layerWatch = Stopwatch.StartNew();
                    Debug.Log($"{Tag} Retrieving EditMode test tree for layer '{CurrentLayer}' ({currentLayerIndex + 1}/{plan.Layers.Length}).");
                    api.RetrieveTestList(TestMode.EditMode, OnTestListRetrieved);
                }
                catch (Exception ex)
                {
                    Debug.LogError($"{Tag} StartCurrentLayer failed for '{CurrentLayer}': {ex}");
                    RecordLayerStage(CurrentLayer, "INFRA_FAIL", 0, 0, 0, 1, 0, 0, false, ex.Message, string.Empty, false, ex.Message, new List<string> { "layer_start_exception" });
                    hasFailure = true;
                    FinalizeAndExit(ConfigurationExitCode);
                }
            }

            private void OnTestListRetrieved(ITestAdaptor testRoot)
            {
                if (finalized)
                    return;
                try
                {
                    string layer = CurrentLayer;
                    CiQualityGateCategoryConfig effectiveCategories = BuildEffectiveCategories(adapter.Categories, plan.GraphicsAssemblyNames);
                    Dictionary<string, object> currentCoverage = CiLayerPartitioner.CollectDiscoveryCoverageWithIdentities(
                        testRoot, plan.TestAssemblyPrefixes, effectiveCategories, out Dictionary<string, Dictionary<string, int>> currentLayerIdentities);
                    int notRunnable = currentCoverage.TryGetValue("notRunnableCount", out object nro) && nro is int nr ? nr : 0;
                    bool invHolds = currentCoverage.TryGetValue("partitionInvariantHolds", out object pi) && pi is bool pb && pb;
                    if (notRunnable > 0 || !invHolds)
                        throw new InvalidOperationException($"EditMode discovery invariant failed on layer '{layer}' (notRunnableCount={notRunnable}, partitionInvariantHolds={invHolds}).");

                    if (discoveryCoverage == null)
                    {
                        discoveryCoverage = currentCoverage;
                        sessionBaselineLayerIdentities = new Dictionary<string, Dictionary<string, int>>(currentLayerIdentities, StringComparer.Ordinal);
                        // Cache baseline expected identities for any non-canonical layers in plan.Layers
                        // (e.g. Fast / Slow in Full mode) so subsequent re-discoveries cannot silently drift.
                        if (plan.Layers != null)
                        {
                            for (int li = 0; li < plan.Layers.Length; li++)
                            {
                                string plannedLayer = plan.Layers[li];
                                if (string.IsNullOrWhiteSpace(plannedLayer) || sessionBaselineLayerIdentities.ContainsKey(plannedLayer))
                                    continue;
                                CiLayerPartitioner.CreateLayerFiltersWithIdentities(
                                    plannedLayer, testRoot, 0, 1,
                                    out _, out _, out Dictionary<string, int> plannedIds, out _,
                                    plan.TestAssemblyPrefixes, effectiveCategories);
                                sessionBaselineLayerIdentities[plannedLayer] = plannedIds;
                            }
                        }
                    }
                    else
                    {
                        if (sessionBaselineLayerIdentities == null || !sessionBaselineLayerIdentities.TryGetValue(layer, out Dictionary<string, int> baselineForLayer))
                            throw new InvalidOperationException($"EditMode discovery baseline missing for layer '{layer}'.");
                        Dictionary<string, int> currentForLayer;
                        if (!currentLayerIdentities.TryGetValue(layer, out currentForLayer))
                        {
                            CiLayerPartitioner.CreateLayerFiltersWithIdentities(
                                layer, testRoot, 0, 1,
                                out _, out _, out currentForLayer, out _,
                                plan.TestAssemblyPrefixes, effectiveCategories);
                        }
                        string drift = CompareLeafIdentityMultisets(baselineForLayer, currentForLayer);
                        if (!string.IsNullOrEmpty(drift))
                            throw new InvalidOperationException($"EditMode discovery drift detected on layer '{layer}': {drift}");
                    }

                    actualLeafIdentities.Clear();
                    Filter[] filters = CiLayerPartitioner.CreateLayerFiltersWithIdentities(
                        layer, testRoot, shardIndex, shardCount,
                        out int totalLayerTests, out int matchedLeafCount, out expectedLeafIdentities, out currentFilterStrategy,
                        plan.TestAssemblyPrefixes, effectiveCategories);
                    expectedTestCount = matchedLeafCount;

                    if (expectedTestCount == 0 && shardCount > 1 && totalLayerTests > 0 &&
                        string.Equals(plan.ProfileName, "Extended", StringComparison.OrdinalIgnoreCase))
                    {
                        string emptyHash = CiLayerPartitioner.ComputeMultisetSha256(expectedLeafIdentities);
                        RecordLayerStage(
                            layer, "PASS", 0, 0, 0, 0, 0, 0, true,
                            $"Valid empty shard bucket ({shardIndex}/{shardCount}, totalLayerTests={totalLayerTests}).",
                            string.Empty, true, "", null, expectedCount: 0,
                            leafIdentityParityVerified: true, expectedMultisetSha256: emptyHash, actualMultisetSha256: emptyHash, filterStrategy: currentFilterStrategy);
                        AdvanceOrFinalize();
                        return;
                    }

                    if (expectedTestCount <= 0)
                        throw new InvalidOperationException($"No runnable EditMode tests selected for layer '{layer}'.");

                    progressRecorder = new CiTestProgressRecorder(layer, outputDir);
                    activeTestCaseDepth = 0;
                    string jobId = api.Execute(new ExecutionSettings(filters));
                    int totalFilterNames = filters.Sum(f => f.testNames?.Length ?? 0);
                    int totalFilterAsms = filters.Sum(f => f.assemblyNames?.Length ?? 0);
                    Debug.Log($"{Tag} Executing layer '{layer}' ({expectedTestCount} tests, totalLayer={totalLayerTests}, strategy={currentFilterStrategy}, filters={filters.Length}, names={totalFilterNames}, asms={totalFilterAsms}, job={jobId}).");
                }
                catch (Exception ex)
                {
                    activeTestCaseDepth = 0;
                    Debug.LogError($"{Tag} Failed to start layer '{CurrentLayer}': {ex}");
                    RecordLayerStage(CurrentLayer, "INFRA_FAIL", 0, 0, 0, 1, 0, 0, false, ex.Message, string.Empty, false, ex.Message, new List<string> { "layer_execute_exception" });
                    hasFailure = true;
                    FinalizeAndExit(ConfigurationExitCode);
                }
            }

            private static CiQualityGateCategoryConfig BuildEffectiveCategories(
                CiQualityGateCategoryConfig baseCfg,
                string[] planGraphicsAssemblies)
            {
                CiQualityGateCategoryConfig src = baseCfg ?? CiQualityGateCategoryConfig.Default;
                var merged = new List<string>();
                if (src.GraphicsAssemblyNames != null)
                {
                    foreach (string a in src.GraphicsAssemblyNames)
                        if (!string.IsNullOrWhiteSpace(a) && !merged.Contains(a.Trim(), StringComparer.OrdinalIgnoreCase))
                            merged.Add(a.Trim());
                }
                if (planGraphicsAssemblies != null)
                {
                    foreach (string a in planGraphicsAssemblies)
                        if (!string.IsNullOrWhiteSpace(a) && !merged.Contains(a.Trim(), StringComparer.OrdinalIgnoreCase))
                            merged.Add(a.Trim());
                }
                return new CiQualityGateCategoryConfig
                {
                    FastEditModeLayer = src.FastEditModeLayer,
                    AgentDefaultEditModeLayer = src.AgentDefaultEditModeLayer,
                    SourceCheckCategory = src.SourceCheckCategory,
                    SlowEditModeCategory = src.SlowEditModeCategory,
                    ReleaseCoreCategory = src.ReleaseCoreCategory,
                    RequiresGraphicsCategory = src.RequiresGraphicsCategory,
                    DefaultAssemblyPrefixes = src.DefaultAssemblyPrefixes,
                    GraphicsAssemblyNames = merged.ToArray(),
                };
            }

            public void RunStarted(ITestAdaptor testsToRun)
            {
                Debug.Log($"{Tag} Layer '{CurrentLayer}' RunStarted: {testsToRun.TestCaseCount} case(s).");
            }

            public void TestStarted(ITestAdaptor test)
            {
                if (test != null && !test.IsSuite)
                    activeTestCaseDepth++;
                progressRecorder?.RecordStarted(test);
            }

            public void TestFinished(ITestResultAdaptor result)
            {
                progressRecorder?.RecordFinished(result);
                if (result?.Test != null && !result.Test.IsSuite)
                {
                    if (activeTestCaseDepth > 0)
                        activeTestCaseDepth--;
                    string asmName = ResolveTestAssemblyName(result.Test);
                    if (!string.IsNullOrEmpty(asmName))
                    {
                        asmCounts[asmName] = asmCounts.TryGetValue(asmName, out int c) ? c + 1 : 1;
                        asmDurationMs[asmName] = (asmDurationMs.TryGetValue(asmName, out double d) ? d : 0d) + (result.Duration * 1000d);
                    }
                    string leafIdKey = CiLayerPartitioner.BuildLeafIdentityKey(asmName, result.Test.FullName);
                    actualLeafIdentities[leafIdKey] = actualLeafIdentities.TryGetValue(leafIdKey, out int ac) ? ac + 1 : 1;
                    CiReadOnlyAssetHygieneGuard.AuditAndClearCleanProjectSettings(result.Test.FullName);
                    ResetStaleSingletonQuittingStateIfEditMode();
                }
            }

            private static string ResolveTestAssemblyName(ITestAdaptor node)
            {
                ITestAdaptor cur = node;
                while (cur != null)
                {
                    if (cur.IsTestAssembly)
                        return Path.GetFileNameWithoutExtension(cur.Name ?? string.Empty);
                    cur = cur.Parent;
                }
                return string.Empty;
            }

            public void RunFinished(ITestResultAdaptor result)
            {
                activeTestCaseDepth = 0;
                if (finalized)
                    return;
                string layer = CurrentLayer;
                string xmlPath = Path.Combine(outputDir, CiQualityGateUtilities.ResolveLayerXmlName(layer));
                bool layerFailed = false;
                bool canContinue = true;
                string abortReason = string.Empty;
                List<string> failureReasons = new List<string>();
                try
                {
                    progressRecorder?.Complete();
                    CiReadOnlyAssetHygieneGuard.AuditAndClearCleanProjectSettings("layer-end:" + layer);
                    CiReadOnlyAssetHygieneGuard.AuditAndClearCleanDynamicTmpFonts("layer-end:" + layer);
                    CiQualityGateUtilities.WriteAtomicText(xmlPath, result.ToXml().OuterXml);
                    CiLayerOutcome outcome = CiQualityGateUtilities.EvaluateLayerOutcome(
                        expectedTestCount,
                        result.PassCount,
                        result.FailCount,
                        result.SkipCount,
                        result.InconclusiveCount,
                        CiQualityGateUtilities.IsAcceptableRootStatus(
                            result.TestStatus.ToString(),
                            result.PassCount,
                            result.FailCount,
                            result.SkipCount,
                            result.InconclusiveCount),
                        progressRecorder?.Failure);
                    layerFailed = outcome.LayerFailed;
                    canContinue = outcome.CanContinue;
                    abortReason = outcome.AbortReason;
                    failureReasons = outcome.FailureReasons;
                    string stageStatus = outcome.Status;
                    string stageMessage = outcome.Message;

                    string identityMismatch = CompareLeafIdentityMultisets(expectedLeafIdentities, actualLeafIdentities);
                    bool identityParityOk = string.IsNullOrEmpty(identityMismatch);
                    string expectedHash = CiLayerPartitioner.ComputeMultisetSha256(expectedLeafIdentities);
                    string actualHash = CiLayerPartitioner.ComputeMultisetSha256(actualLeafIdentities);
                    if (!identityParityOk)
                    {
                        layerFailed = true;
                        if (!failureReasons.Contains("leaf_identity_mismatch"))
                            failureReasons.Add("leaf_identity_mismatch");
                        if (stageStatus == "PASS")
                            stageStatus = "FAIL";
                        stageMessage = stageMessage == "Completed." ? identityMismatch : (stageMessage + " " + identityMismatch);
                    }

                    int actualTotal = result.PassCount + result.FailCount + result.InconclusiveCount + result.SkipCount;
                    RecordLayerStage(
                        layer,
                        stageStatus,
                        actualTotal,
                        result.PassCount,
                        result.FailCount,
                        0,
                        result.SkipCount,
                        result.InconclusiveCount,
                        false,
                        stageMessage,
                        xmlPath,
                        canContinue,
                        abortReason,
                        failureReasons,
                        expectedTestCount,
                        identityParityOk,
                        expectedHash,
                        actualHash,
                        currentFilterStrategy);
                }
                catch (Exception ex)
                {
                    layerFailed = true;
                    canContinue = false;
                    abortReason = ex.Message;
                    failureReasons = new List<string> { "layer_finalize_exception" };
                    Debug.LogError($"{Tag} Error finalizing layer '{layer}': {ex}");
                    RecordLayerStage(layer, "INFRA_FAIL", 0, 0, 0, 1, 0, 0, false, ex.Message, xmlPath, false, abortReason, failureReasons, expectedTestCount);
                }
                finally
                {
                    try { progressRecorder?.Dispose(); }
                    catch (Exception disposeEx)
                    {
                        layerFailed = true;
                        canContinue = false;
                        abortReason = disposeEx.Message;
                        Debug.LogError($"{Tag} Error disposing progress recorder for '{layer}': {disposeEx}");
                    }
                    progressRecorder = null;
                }

                if (layerFailed)
                {
                    hasFailure = true;
                    if (!plan.ContinueOnLayerFailure || !canContinue || currentLayerIndex >= plan.Layers.Length - 1)
                    {
                        FinalizeAndExit(GateFailureExitCode);
                        return;
                    }
                    Debug.Log($"{Tag} Layer '{layer}' finished with test failures (canContinue=true); continuing to next layer.");
                }

                AdvanceOrFinalize();
            }

            private void AdvanceOrFinalize()
            {
                try
                {
                    WriteReport("RUNNING", "editmode");
                    if (currentLayerIndex < plan.Layers.Length - 1)
                    {
                        currentLayerIndex++;
                        EditorApplication.delayCall += StartCurrentLayer;
                        return;
                    }

                    if (!hasFailure && plan.IncludeReadiness && adapter.ReadinessProvider != null)
                    {
                        EditorApplication.delayCall += RunReadinessAndExit;
                        return;
                    }

                    FinalizeAndExit(hasFailure ? GateFailureExitCode : SuccessExitCode);
                }
                catch (Exception ex)
                {
                    Debug.LogError($"{Tag} AdvanceOrFinalize failed: {ex}");
                    hasFailure = true;
                    FinalizeAndExit(GateFailureExitCode);
                }
            }

            private void RunReadinessAndExit()
            {
                if (finalized)
                    return;
                try
                {
                    ResetEditorStateBetweenLayers();
                    WriteReport("RUNNING", "readiness");
                    Debug.Log($"{Tag} Starting in-process readiness evaluation.");
                    RunInProcessReadiness();
                    FinalizeAndExit(hasFailure ? GateFailureExitCode : SuccessExitCode);
                }
                catch (Exception ex)
                {
                    Debug.LogError($"{Tag} RunReadinessAndExit failed: {ex}");
                    hasFailure = true;
                    FinalizeAndExit(GateFailureExitCode);
                }
            }

            private void RunInProcessReadiness()
            {
                Stopwatch sw = Stopwatch.StartNew();
                string startIso = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
                try
                {
                    string preReadinessPath = Path.Combine(outputDir, "pre-readiness-stages.json");
                    WriteReportToPath(preReadinessPath, "PRE_READINESS_PASS", "readiness");
                    CiReadinessResult report = adapter.ReadinessProvider.Evaluate(
                        outputDir,
                        preReadinessPath,
                        logPath,
                        startupConsoleSnapshot,
                        outOfTestConsoleErrors);
                    bool passed = report != null && report.Passed;
                    if (!passed)
                        hasFailure = true;

                    stages.Add(new Dictionary<string, object>
                    {
                        ["id"] = "release-readiness-summary",
                        ["status"] = passed ? "PASS" : "FAIL",
                        ["startedAt"] = startIso,
                        ["endedAt"] = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                        ["durationMs"] = sw.ElapsedMilliseconds,
                        ["message"] = report?.Message ?? "Readiness evaluation completed.",
                        ["summary"] = new Dictionary<string, object>
                        {
                            ["status"] = report?.Status ?? "Fail",
                            ["summary"] = report?.Summary ?? string.Empty,
                            ["unityExitCode"] = 0
                        }
                    });
                }
                catch (Exception ex)
                {
                    hasFailure = true;
                    Debug.LogError($"{Tag} In-process readiness evaluation failed: {ex}");
                    stages.Add(new Dictionary<string, object>
                    {
                        ["id"] = "release-readiness-summary",
                        ["status"] = "FAIL",
                        ["startedAt"] = startIso,
                        ["endedAt"] = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                        ["durationMs"] = sw.ElapsedMilliseconds,
                        ["message"] = ex.Message,
                        ["summary"] = new Dictionary<string, object>()
                    });
                }
            }

            private void ResetEditorStateBetweenLayers()
            {
                try
                {
                    if (!EditorApplication.isPlaying)
                        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"{Tag} Scene reset warning between layers: {ex.Message}");
                }
                Resources.UnloadUnusedAssets();
                GC.Collect();
            }

            private void RecordLayerStage(
                string layer,
                string status,
                int total,
                int passed,
                int failed,
                int errors,
                int skipped,
                int inconclusive,
                bool emptyShard,
                string message,
                string xmlPath,
                bool canContinue = true,
                string abortReason = "",
                List<string> failureReasons = null,
                int expectedCount = -1,
                bool? leafIdentityParityVerified = null,
                string expectedMultisetSha256 = null,
                string actualMultisetSha256 = null,
                string filterStrategy = null)
            {
                layerWatch?.Stop();
                var summary = new Dictionary<string, object>
                {
                    ["total"] = total,
                    ["passed"] = passed,
                    ["failed"] = failed,
                    ["errors"] = errors,
                    ["skipped"] = skipped,
                    ["inconclusive"] = inconclusive,
                    ["emptyShard"] = emptyShard,
                    ["xml"] = (xmlPath ?? string.Empty).Replace('\\', '/')
                };
                if (expectedCount >= 0)
                    summary["expectedTestCount"] = expectedCount;
                if (leafIdentityParityVerified.HasValue)
                    summary["leafIdentityParityVerified"] = leafIdentityParityVerified.Value;
                if (!string.IsNullOrEmpty(expectedMultisetSha256))
                    summary["expectedLeafMultisetSha256"] = expectedMultisetSha256;
                if (!string.IsNullOrEmpty(actualMultisetSha256))
                    summary["actualLeafMultisetSha256"] = actualMultisetSha256;
                if (!string.IsNullOrEmpty(filterStrategy))
                    summary["filterStrategy"] = filterStrategy;

                stages.Add(new Dictionary<string, object>
                {
                    ["id"] = "editmode-" + layer,
                    ["status"] = status,
                    ["startedAt"] = string.IsNullOrEmpty(layerStartedAtUtc) ? startedAtUtc : layerStartedAtUtc,
                    ["endedAt"] = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                    ["durationMs"] = layerWatch?.ElapsedMilliseconds ?? 0L,
                    ["message"] = message,
                    ["canContinue"] = canContinue,
                    ["abortReason"] = abortReason ?? string.Empty,
                    ["failureReasons"] = failureReasons ?? new List<string>(),
                    ["summary"] = summary
                });
            }

            private void WriteReport(string status, string phase)
            {
                WriteReportToPath(Path.Combine(outputDir, "quality-gate.json"), status, phase);
            }

            private void WriteReportToPath(string path, string status, string phase)
            {
                var doc = new Dictionary<string, object>
                {
                    ["schemaVersion"] = 2,
                    ["packageVersion"] = PackageVersion,
                    ["packageAssembly"] = typeof(CiQualityGateRunner).Assembly.GetName().Name,
                    ["project"] = adapter.ProjectId,
                    ["runId"] = runId,
                    ["profile"] = plan.ProfileName,
                    ["graphicsMode"] = plan.GraphicsMode,
                    ["status"] = status,
                    ["phase"] = phase,
                    ["shardIndex"] = shardIndex,
                    ["shardCount"] = shardCount,
                    ["startedAt"] = startedAtUtc,
                    ["endedAt"] = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                    ["durationMs"] = totalWatch?.ElapsedMilliseconds ?? 0L,
                    ["runDirectory"] = outputDir.Replace('\\', '/'),
                    ["source"] = new Dictionary<string, object>
                    {
                        ["branch"] = branch,
                        ["changesetId"] = changeset,
                        ["unityVersion"] = Application.unityVersion
                    },
                    ["stages"] = stages
                };
                if (graphicsProbe != null)
                    doc["graphicsProbe"] = graphicsProbe;
                if (discoveryCoverage != null)
                    doc["discoveryCoverage"] = discoveryCoverage;
                if (asmCounts.Count > 0)
                {
                    doc["assemblyInventory"] = asmCounts
                        .OrderByDescending(kv => asmDurationMs.TryGetValue(kv.Key, out double d) ? d : 0d)
                        .Select(kv => new Dictionary<string, object>
                        {
                            ["assembly"] = kv.Key,
                            ["count"] = kv.Value,
                            ["durationMs"] = Math.Round(asmDurationMs.TryGetValue(kv.Key, out double d) ? d : 0d, 1),
                        })
                        .ToList();
                }
                doc["hygieneGuardAudit"] = CiReadOnlyAssetHygieneGuard.BuildAuditReport();
                CiQualityGateUtilities.WriteAtomicText(path, JsonConvert.SerializeObject(doc, Formatting.Indented));
            }

            private void FinalizeAndExit(int exitCode)
            {
                if (finalized)
                    return;
                finalized = true;
                int finalExit = exitCode;
                try
                {
                    CiReadOnlyAssetHygieneGuard.AuditAndClearCleanProjectSettings("pre-exit");
                    CiReadOnlyAssetHygieneGuard.AuditAndClearCleanDynamicTmpFonts("pre-exit");
                    bool readOnlyRequired = CiReadOnlyAssetHygieneGuard.ShouldEngage(
                        Application.isBatchMode,
                        Environment.GetEnvironmentVariable(CiReadOnlyAssetHygieneGuard.ReadOnlyEnvVar));
                    if (readOnlyRequired && (!CiReadOnlyAssetHygieneGuard.IsActive || CiReadOnlyAssetHygieneGuard.HasViolations))
                    {
                        hasFailure = true;
                        finalExit = GateFailureExitCode;
                        Debug.LogError($"{Tag} Read-only asset hygiene guard failed (active={CiReadOnlyAssetHygieneGuard.IsActive}, hasViolations={CiReadOnlyAssetHygieneGuard.HasViolations}).");
                    }
                    string finalStatus = (!hasFailure && finalExit == SuccessExitCode) ? "PASS" : "FAIL";
                    WriteReport(finalStatus, "complete");
                    Debug.Log($"QUALITY_GATE_RUN_DIR={outputDir}");
                    Debug.Log($"QUALITY_GATE_STATUS={finalStatus}");
                }
                catch (Exception ex)
                {
                    finalExit = GateFailureExitCode;
                    Debug.LogError($"{Tag} Failed during final report write: {ex}");
                }
                finally
                {
                    try { Cleanup(); }
                    catch (Exception cleanupEx)
                    {
                        finalExit = GateFailureExitCode;
                        Debug.LogError($"{Tag} Cleanup failed: {cleanupEx}");
                    }
                    EditorApplication.Exit(finalExit);
                }
            }

            private void Cleanup()
            {
                EditorApplication.delayCall -= StartCurrentLayer;
                EditorApplication.delayCall -= RunReadinessAndExit;
                EditorApplication.update -= OnEditorUpdate;
                Application.logMessageReceived -= OnOutOfTestLogMessage;
                progressRecorder?.Dispose();
                progressRecorder = null;
                if (api != null)
                {
                    api.UnregisterCallbacks(this);
                    DestroyImmediate(api);
                    api = null;
                }
                activeSession = null;
                // Keep CiReadOnlyAssetHygieneGuard armed through EditorApplication.Exit() so
                // native shutdown / EditorApplication.quitting asset flushes cannot persist
                // unchanged dynamic TMP glyph caches or no-op ProjectSettings dirty bits.
                CiBatchUvcsGuard.Restore();
            }

            internal static string CompareLeafIdentityMultisets(
                Dictionary<string, int> expected,
                Dictionary<string, int> actual)
            {
                if (expected == null)
                    return string.Empty;
                int missingCount = 0;
                int unexpectedCount = 0;
                var samples = new List<string>();
                foreach (KeyValuePair<string, int> kv in expected)
                {
                    int act = actual != null && actual.TryGetValue(kv.Key, out int c) ? c : 0;
                    if (act < kv.Value)
                    {
                        missingCount += (kv.Value - act);
                        if (samples.Count < 6)
                            samples.Add("missing:" + kv.Key.Replace('\u001F', ':'));
                    }
                }
                if (actual != null)
                {
                    foreach (KeyValuePair<string, int> kv in actual)
                    {
                        int exp = expected.TryGetValue(kv.Key, out int c) ? c : 0;
                        if (kv.Value > exp)
                        {
                            unexpectedCount += (kv.Value - exp);
                            if (samples.Count < 6)
                                samples.Add("unexpected:" + kv.Key.Replace('\u001F', ':'));
                        }
                    }
                }
                if (missingCount == 0 && unexpectedCount == 0)
                    return string.Empty;
                return $"Leaf identity mismatch (missing={missingCount}, unexpected={unexpectedCount}, samples=[{string.Join(", ", samples)}]).";
            }
        }
    }
}
