using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Serialization;

namespace ZeroEngine.Playtest
{
    public static class PlaytestProtocolConstants
    {
        public const int SchemaVersion = 1;
        public const string ProtocolVersionV1 = "1.0";
        public const string ProtocolVersionV11 = "1.1";
        public const string PlayerEvidenceKind = "PlayerEvidence";
        public const string PhaseHandoffKind = "PhaseHandoff";
        public const string RunReportKind = "RunReport";
        public const string DefaultParticipantId = "player-1";
        public const string DefaultParticipantRole = "player";
        public const string RuntimeErrorsFileName = "runtime-errors.jsonl";
        public const string HandoffFileName = "phase-handoff.json";
    }

    public static class PlaytestSuiteKinds
    {
        public const string Smoke = "smoke";
        public const string Functional = "functional";
        public const string CombatSoak = "combat-soak";
        public const string ModeCoverage = "mode-coverage";
        public const string Performance = "performance";
        public const string Endurance = "endurance";
        public const string OnlineValidation = "online-validation";
        public const string Leaderboards = "leaderboards";
    }

    public static class PlaytestTrafficClasses
    {
        public const string Production = "production";
        public const string Validation = "validation";
        public const string Development = "development";
    }

    public static class WitnessCompareModes
    {
        public const string Exact = "exact";
        public const string Ignore = "ignore";
        public const string Tolerance = "tolerance";
    }

    public static class ExecutionFidelities
    {
        public const string Synthetic = "synthetic";
        public const string Real = "real";
        public const string Assisted = "assisted";
    }

    public static class GateSeverities
    {
        public const string Blocking = "blocking";
        public const string Warning = "warning";
        public const string Info = "info";
    }

    public static class IsolationPolicies
    {
        public const string Offline = "offline";
        public const string SandboxOnline = "sandbox-online";
        public const string ExplicitAuthorized = "explicit-authorized";
    }

    public static class PlaytestStepStatuses
    {
        public const string Passed = "passed";
        public const string Failed = "failed";
        public const string Inconclusive = "inconclusive";
        public const string Skipped = "skipped";
    }

    public static class PlaytestVerdicts
    {
        public const string Pass = "PASS";
        public const string Fail = "FAIL";
        public const string Inconclusive = "INCONCLUSIVE";
        public const string Invalid = "INVALID";
    }

    [Serializable]
    public sealed class EngineIdentity
    {
        [JsonProperty("name")] public string Name = "Unity";
        [JsonProperty("version")] public string Version = "unknown";
    }

    [Serializable]
    public sealed class BuildIdentity
    {
        [JsonProperty("buildDigest")] public string BuildDigest = "unknown";
        [JsonProperty("appVersion")] public string AppVersion;
        [JsonProperty("changeset")] public string Changeset;
        [JsonProperty("buildType")] public string BuildType;
    }

    [Serializable]
    public sealed class PlanIdentity
    {
        [JsonProperty("id")] public string Id;
        [JsonProperty("revision")] public int Revision = 1;
        [JsonProperty("planDigest")] public string PlanDigest;
        [JsonProperty("suite")] public string Suite = PlaytestSuiteKinds.CombatSoak;
        [JsonProperty("fidelity")] public string Fidelity = ExecutionFidelities.Real;
    }

    [Serializable]
    public sealed class SessionParticipant
    {
        [JsonProperty("participantId")] public string ParticipantId = PlaytestProtocolConstants.DefaultParticipantId;
        [JsonProperty("role")] public string Role = PlaytestProtocolConstants.DefaultParticipantRole;
        [JsonProperty("required")] public bool Required = true;
        [JsonProperty("launchOrder")] public int LaunchOrder;
    }

    [Serializable]
    public sealed class SessionPlan
    {
        [JsonProperty("participants")] public List<SessionParticipant> Participants = new();
        [JsonProperty("syncBarrier")] public string SyncBarrier;

        public static SessionPlan SinglePlayer(string participantId = PlaytestProtocolConstants.DefaultParticipantId)
        {
            return new SessionPlan
            {
                Participants = new List<SessionParticipant>
                {
                    new()
                    {
                        ParticipantId = string.IsNullOrWhiteSpace(participantId)
                            ? PlaytestProtocolConstants.DefaultParticipantId
                            : participantId,
                        Role = PlaytestProtocolConstants.DefaultParticipantRole,
                        Required = true,
                        LaunchOrder = 0
                    }
                }
            };
        }
    }

    [Serializable]
    public sealed class IsolationProof
    {
        [JsonProperty("policy")] public string Policy = IsolationPolicies.Offline;
        [JsonProperty("isolatedSaveRootVerified")] public bool IsolatedSaveRootVerified;
        [JsonProperty("allSaveProvidersIsolated")] public bool AllSaveProvidersIsolated;
        [JsonProperty("analyticsIsolated")] public bool AnalyticsIsolated;
        [JsonProperty("platformWriteBlocked")] public bool PlatformWriteBlocked;
        [JsonProperty("onlineEnvironmentVerified")] public bool? OnlineEnvironmentVerified;
        [JsonProperty("onlineTenant")] public string OnlineTenant;
        [JsonProperty("failureReason")] public string FailureReason;

        [JsonIgnore]
        public bool IsValid
        {
            get
            {
                if (!string.IsNullOrEmpty(FailureReason)) return false;
                if (!IsolatedSaveRootVerified || !AllSaveProvidersIsolated || !AnalyticsIsolated) return false;
                return Policy switch
                {
                    IsolationPolicies.Offline => PlatformWriteBlocked,
                    IsolationPolicies.SandboxOnline => OnlineEnvironmentVerified == true && !string.IsNullOrWhiteSpace(OnlineTenant),
                    IsolationPolicies.ExplicitAuthorized => OnlineEnvironmentVerified == true,
                    _ => false
                };
            }
        }
    }

    [Serializable]
    public sealed class MetricSample
    {
        [JsonProperty("id")] public string Id;
        [JsonProperty("unit")] public string Unit;
        [JsonProperty("source")] public string Source;
        [JsonProperty("value", NullValueHandling = NullValueHandling.Include)] public double? Value;
        [JsonProperty("timestampUtc")] public string TimestampUtc;
        [JsonProperty("tags")] public Dictionary<string, string> Tags;
    }

    [Serializable]
    public sealed class EventHitchWindow
    {
        [JsonProperty("eventId")] public string EventId;
        [JsonProperty("eventKind")] public string EventKind;
        [JsonProperty("runIndex")] public int RunIndex;
        [JsonProperty("stepInstance")] public string StepInstance;
        [JsonProperty("timestampUtc")] public string TimestampUtc;
        [JsonProperty("preFramesMs")] public List<double> PreFramesMs = new();
        [JsonProperty("eventFramesMs")] public List<double> EventFramesMs = new();
        [JsonProperty("postFramesMs")] public List<double> PostFramesMs = new();
        [JsonProperty("maxFrameMs")] public double MaxFrameMs;
        [JsonProperty("syncSaveFlushCount")] public int SyncSaveFlushCount;
        [JsonProperty("syncSaveFlushTotalMs")] public double SyncSaveFlushTotalMs;
        [JsonProperty("syncSaveFlushMaxMs")] public double SyncSaveFlushMaxMs;
        [JsonProperty("detail")] public string Detail;
    }

    [Serializable]
    public sealed class StepExecutionRecord
    {
        [JsonProperty("scenarioId")] public string ScenarioId;
        [JsonProperty("runIndex")] public int RunIndex;
        [JsonProperty("stepInstance")] public string StepInstance;
        [JsonProperty("attempt")] public int Attempt = 1;
        [JsonProperty("fidelity")] public string Fidelity = ExecutionFidelities.Real;
        [JsonProperty("status")] public string Status = PlaytestStepStatuses.Skipped;
        [JsonProperty("durationSeconds")] public double DurationSeconds;
        [JsonProperty("flaky")] public bool Flaky;
        [JsonProperty("seed")] public string Seed;
        [JsonProperty("detail")] public string Detail;
        [JsonProperty("artifactIds")] public List<string> ArtifactIds = new();
    }

    [Serializable]
    public sealed class PositiveWitness
    {
        [JsonProperty("id")] public string Id;
        [JsonProperty("required")] public bool Required = true;
        [JsonProperty("satisfied")] public bool Satisfied;
        [JsonProperty("observedCount")] public long ObservedCount;
        [JsonProperty("runIndex")] public int? RunIndex;
        [JsonProperty("stepInstance")] public string StepInstance;
        [JsonProperty("detail")] public string Detail;
    }

    [Serializable]
    public sealed class ShortcutEvent
    {
        [JsonProperty("kind")] public string Kind;
        [JsonProperty("reason")] public string Reason;
        [JsonProperty("timestampUtc")] public string TimestampUtc;
        [JsonProperty("invalidatesRealCoverage")] public bool InvalidatesRealCoverage = true;
        [JsonProperty("runIndex")] public int? RunIndex;
        [JsonProperty("stepInstance")] public string StepInstance;
    }

    [Serializable]
    public sealed class CoverageSummary
    {
        [JsonProperty("expectedCapabilities")] public List<string> ExpectedCapabilities = new();
        [JsonProperty("registeredCapabilities")] public List<string> RegisteredCapabilities = new();
        [JsonProperty("executedCapabilities")] public List<string> ExecutedCapabilities = new();
        [JsonProperty("missingCapabilities")] public List<string> MissingCapabilities = new();
    }

    [Serializable]
    public sealed class ArtifactRef
    {
        [JsonProperty("artifactId")] public string ArtifactId;
        [JsonProperty("kind")] public string Kind;
        [JsonProperty("mediaType")] public string MediaType;
        [JsonProperty("sha256")] public string Sha256;
        [JsonProperty("bytes")] public long Bytes;
        [JsonProperty("relativePath")] public string RelativePath;
    }

    /// <summary>
    /// Concrete IL2CPP-safe runtime error journal line (replaces anonymous objects so
    /// managed code stripping can never erase serialized error fields in Release builds).
    /// </summary>
    [Serializable]
    public sealed class PlaytestRuntimeErrorRecord
    {
        [JsonProperty("schemaVersion")] public int SchemaVersion = PlaytestProtocolConstants.SchemaVersion;
        [JsonProperty("seq")] public int Seq;
        [JsonProperty("type")] public string Type = "Error";
        [JsonProperty("source")] public string Source = "managed";
        [JsonProperty("signature")] public string Signature = string.Empty;
        [JsonProperty("occurrenceInSignature")] public int OccurrenceInSignature = 1;
        [JsonProperty("timestampUtc")] public string TimestampUtc = string.Empty;
        [JsonProperty("stepInstance")] public string StepInstance = "bootstrap";
        [JsonProperty("scenarioId")] public string ScenarioId = "bootstrap";
        [JsonProperty("runIndex")] public int RunIndex;
        [JsonProperty("location")] public string Location = string.Empty;
        [JsonProperty("message")] public string Message = string.Empty;
        [JsonProperty("stack")] public string Stack = string.Empty;
    }

    /// <summary>
    /// Deduplicated per-signature summary embedded in PlayerEvidence and RunReport so
    /// engineers can inspect every distinct error across a multi-mode run without spam loss.
    /// </summary>
    [Serializable]
    public sealed class PlaytestErrorSummaryEntry
    {
        [JsonProperty("signature")] public string Signature = string.Empty;
        [JsonProperty("type")] public string Type = "Error";
        [JsonProperty("source")] public string Source = "managed";
        [JsonProperty("count")] public int Count;
        [JsonProperty("firstTimestampUtc")] public string FirstTimestampUtc = string.Empty;
        [JsonProperty("lastTimestampUtc")] public string LastTimestampUtc = string.Empty;
        [JsonProperty("firstStepInstance")] public string FirstStepInstance = "bootstrap";
        [JsonProperty("lastStepInstance")] public string LastStepInstance = "bootstrap";
        [JsonProperty("firstLocation")] public string FirstLocation = string.Empty;
        [JsonProperty("lastLocation")] public string LastLocation = string.Empty;
        [JsonProperty("message")] public string Message = string.Empty;
        [JsonProperty("sampleStack")] public string SampleStack = string.Empty;
    }

    [Serializable]
    public sealed class WitnessFacetExpectation
    {
        [JsonProperty("facetId")] public string FacetId;
        [JsonProperty("compareMode")] public string CompareMode = WitnessCompareModes.Exact;
        [JsonProperty("tolerance", NullValueHandling = NullValueHandling.Ignore)] public double? Tolerance;
        [JsonProperty("requiredFields", NullValueHandling = NullValueHandling.Ignore)] public List<string> RequiredFields;
    }

    [Serializable]
    public sealed class PlaytestPhaseSpec
    {
        [JsonProperty("phaseId")] public string PhaseId;
        [JsonProperty("description", NullValueHandling = NullValueHandling.Ignore)] public string Description;
        [JsonProperty("requireCleanPriorExit")] public bool RequireCleanPriorExit = true;
        [JsonProperty("preserveIsolatedSave")] public bool PreserveIsolatedSave = true;
        [JsonProperty("budgetSeconds", NullValueHandling = NullValueHandling.Ignore)] public double? BudgetSeconds;
        [JsonProperty("steps")] public List<PlaytestStepSpec> Steps = new();
        [JsonProperty("captureWitnessFacets", NullValueHandling = NullValueHandling.Ignore)] public List<string> CaptureWitnessFacets;
        [JsonProperty("compareWitnessAgainstPhase", NullValueHandling = NullValueHandling.Ignore)] public string CompareWitnessAgainstPhase;
        [JsonProperty("witnessExpectations", NullValueHandling = NullValueHandling.Ignore)] public List<WitnessFacetExpectation> WitnessExpectations;
    }

    [Serializable]
    public sealed class SaveFileDigest
    {
        [JsonProperty("relativePath")] public string RelativePath;
        [JsonProperty("bytes")] public long Bytes;
        [JsonProperty("sha256")] public string Sha256;
    }

    [Serializable]
    public sealed class StateWitnessFacet
    {
        [JsonProperty("facetId")] public string FacetId;
        [JsonProperty("capturedAtUtc")] public string CapturedAtUtc;
        [JsonProperty("fields")] public Dictionary<string, object> Fields = new();
    }

    [Serializable]
    public sealed class StateWitnessComparisonResult
    {
        [JsonProperty("facetId")] public string FacetId;
        [JsonProperty("compareMode")] public string CompareMode = WitnessCompareModes.Exact;
        [JsonProperty("passed")] public bool Passed;
        [JsonProperty("detail")] public string Detail;
    }

    [Serializable]
    public sealed class PhaseHandoff
    {
        [JsonProperty("documentKind")] public string DocumentKind = PlaytestProtocolConstants.PhaseHandoffKind;
        [JsonProperty("schemaVersion")] public int SchemaVersion = PlaytestProtocolConstants.SchemaVersion;
        [JsonProperty("protocolVersion")] public string ProtocolVersion = PlaytestProtocolConstants.ProtocolVersionV11;
        [JsonProperty("runId")] public string RunId;
        [JsonProperty("phaseId")] public string PhaseId;
        [JsonProperty("phaseIndex")] public int PhaseIndex;
        [JsonProperty("writtenAtUtc")] public string WrittenAtUtc;
        [JsonProperty("processExitVerifiedByHost")] public bool ProcessExitVerifiedByHost;
        [JsonProperty("previousExitCode")] public int? PreviousExitCode;
        [JsonProperty("saveFiles")] public List<SaveFileDigest> SaveFiles = new();
        [JsonProperty("witnessFacets")] public List<StateWitnessFacet> WitnessFacets = new();
    }

    [Serializable]
    public sealed class PlayerEvidence
    {
        [JsonProperty("documentKind")] public string DocumentKind = PlaytestProtocolConstants.PlayerEvidenceKind;
        [JsonProperty("schemaVersion")] public int SchemaVersion = PlaytestProtocolConstants.SchemaVersion;
        [JsonProperty("protocolVersion")] public string ProtocolVersion = PlaytestProtocolConstants.ProtocolVersionV1;
        [JsonProperty("runId")] public string RunId;
        [JsonProperty("project")] public string Project;
        [JsonProperty("participantId")] public string ParticipantId = PlaytestProtocolConstants.DefaultParticipantId;
        [JsonProperty("attempt")] public int Attempt = 1;
        [JsonProperty("evidenceSeq")] public int EvidenceSeq = 1;
        [JsonProperty("phaseId", NullValueHandling = NullValueHandling.Ignore)] public string PhaseId;
        [JsonProperty("phaseIndex", NullValueHandling = NullValueHandling.Ignore)] public int? PhaseIndex;
        [JsonProperty("handoffDigest", NullValueHandling = NullValueHandling.Ignore)] public string HandoffDigest;
        [JsonProperty("trafficClass", NullValueHandling = NullValueHandling.Ignore)] public string TrafficClass;
        [JsonProperty("engine")] public EngineIdentity Engine = new();
        [JsonProperty("build")] public BuildIdentity Build = new();
        [JsonProperty("plan")] public PlanIdentity Plan = new();
        [JsonProperty("isolation")] public IsolationProof Isolation = new();
        [JsonProperty("startedAtUtc")] public string StartedAtUtc;
        [JsonProperty("updatedAtUtc")] public string UpdatedAtUtc;
        [JsonProperty("completed")] public bool Completed;
        [JsonProperty("completionReceipt")] public string CompletionReceipt;
        [JsonProperty("runtimeErrorCountInProcess")] public int RuntimeErrorCountInProcess;
        [JsonProperty("uniqueRuntimeErrorSignatures")] public int UniqueRuntimeErrorSignatures;
        [JsonProperty("errorSummaries")] public List<PlaytestErrorSummaryEntry> ErrorSummaries = new();
        [JsonProperty("clientEnvironment")] public Dictionary<string, object> ClientEnvironment = new();
        [JsonProperty("steps")] public List<StepExecutionRecord> Steps = new();
        [JsonProperty("coverage")] public CoverageSummary Coverage = new();
        [JsonProperty("witnesses")] public List<PositiveWitness> Witnesses = new();
        [JsonProperty("witnessFacets", NullValueHandling = NullValueHandling.Ignore)] public List<StateWitnessFacet> WitnessFacets;
        [JsonProperty("witnessComparisons", NullValueHandling = NullValueHandling.Ignore)] public List<StateWitnessComparisonResult> WitnessComparisons;
        [JsonProperty("shortcuts")] public List<ShortcutEvent> Shortcuts = new();
        [JsonProperty("metrics")] public List<MetricSample> Metrics = new();
        [JsonProperty("eventWindows")] public List<EventHitchWindow> EventWindows = new();
        [JsonProperty("artifacts")] public List<ArtifactRef> Artifacts = new();
        [JsonProperty("extensions")] public Dictionary<string, object> Extensions = new();
    }

    [Serializable]
    public sealed class PlaytestWatchdogPolicy
    {
        [JsonProperty("replanAfterSeconds")] public double ReplanAfterSeconds = 15d;
        [JsonProperty("switchStrategyAfterSeconds")] public double SwitchStrategyAfterSeconds = 30d;
        [JsonProperty("abortAfterSeconds")] public double AbortAfterSeconds = 60d;
        [JsonProperty("heartbeatIntervalSeconds")] public double HeartbeatIntervalSeconds = 2d;
    }

    [Serializable]
    public sealed class PlaytestStepSpec
    {
        [JsonProperty("scenarioId")] public string ScenarioId;
        [JsonProperty("capability")] public string Capability;
        [JsonProperty("repeatRuns")] public int RepeatRuns = 1;
        [JsonProperty("maxAttempts")] public int MaxAttempts = 1;
        [JsonProperty("budgetSeconds")] public double BudgetSeconds = 600d;
        [JsonProperty("seeds")] public List<string> Seeds = new();
        [JsonProperty("parameters")] public Dictionary<string, object> Parameters = new();
    }

    [Serializable]
    public sealed class PlaytestPlanManifest
    {
        [JsonProperty("schemaVersion")] public int SchemaVersion = PlaytestProtocolConstants.SchemaVersion;
        [JsonProperty("protocolVersion")] public string ProtocolVersion = PlaytestProtocolConstants.ProtocolVersionV1;
        [JsonProperty("id")] public string Id;
        [JsonProperty("revision")] public int Revision = 1;
        [JsonProperty("project")] public string Project;
        [JsonProperty("suite")] public string Suite = PlaytestSuiteKinds.CombatSoak;
        [JsonProperty("fidelity")] public string Fidelity = ExecutionFidelities.Real;
        [JsonProperty("isolationPolicy")] public string IsolationPolicy = IsolationPolicies.Offline;
        [JsonProperty("trafficClass", NullValueHandling = NullValueHandling.Ignore)] public string TrafficClass;
        [JsonProperty("saveFixture")] public string SaveFixture;
        [JsonProperty("saveCorpusManifest", NullValueHandling = NullValueHandling.Ignore)] public string SaveCorpusManifest;
        [JsonProperty("requireFullCapabilityCoverage")] public bool RequireFullCapabilityCoverage;
        [JsonProperty("budgetSeconds")] public double BudgetSeconds = 2400d;
        [JsonProperty("watchdog")] public PlaytestWatchdogPolicy Watchdog = new();
        [JsonProperty("sessionPlan")] public SessionPlan SessionPlan = SessionPlan.SinglePlayer();
        [JsonProperty("requiredWitnessIds")] public List<string> RequiredWitnessIds = new();
        [JsonProperty("steps")] public List<PlaytestStepSpec> Steps = new();
        [JsonProperty("phases", NullValueHandling = NullValueHandling.Ignore)] public List<PlaytestPhaseSpec> Phases;

        [JsonIgnore]
        public bool HasMultiPhase => Phases != null && Phases.Count > 0;

        public IReadOnlyList<PlaytestStepSpec> ResolvePhaseSteps(
            string requestedPhaseId,
            out PlaytestPhaseSpec activePhase,
            out int resolvedPhaseIndex)
        {
            activePhase = null;
            resolvedPhaseIndex = -1;

            if (!HasMultiPhase)
            {
                if (!string.IsNullOrWhiteSpace(requestedPhaseId))
                    throw new InvalidOperationException(
                        $"Manifest '{Id}' does not declare phases[] but phase '{requestedPhaseId}' was requested.");
                return Steps ?? new List<PlaytestStepSpec>();
            }

            if (string.IsNullOrWhiteSpace(requestedPhaseId))
            {
                activePhase = Phases[0];
                resolvedPhaseIndex = 0;
                return activePhase.Steps ?? new List<PlaytestStepSpec>();
            }

            for (int i = 0; i < Phases.Count; i++)
            {
                var candidate = Phases[i];
                if (candidate != null && string.Equals(candidate.PhaseId, requestedPhaseId, StringComparison.Ordinal))
                {
                    activePhase = candidate;
                    resolvedPhaseIndex = i;
                    return candidate.Steps ?? new List<PlaytestStepSpec>();
                }
            }

            throw new InvalidOperationException(
                $"Phase '{requestedPhaseId}' not found in manifest '{Id}'.");
        }
    }

    public static class PlaytestJson
    {
        public static readonly JsonSerializerSettings Settings = new()
        {
            Formatting = Formatting.Indented,
            NullValueHandling = NullValueHandling.Include,
            ContractResolver = new DefaultContractResolver(),
            Converters = { new StringEnumConverter() }
        };

        public static readonly JsonSerializerSettings CompactSettings = new()
        {
            Formatting = Formatting.None,
            NullValueHandling = NullValueHandling.Include,
            ContractResolver = new DefaultContractResolver(),
            Converters = { new StringEnumConverter() }
        };

        public static string Serialize(object value) => JsonConvert.SerializeObject(value, Settings);

        public static string SerializeCompact(object value) => JsonConvert.SerializeObject(value, CompactSettings);

        public static T Deserialize<T>(string json) => JsonConvert.DeserializeObject<T>(json, Settings);

        public static string ComputeCanonicalSha256Hex(string utf8Text)
        {
            string normalized = (utf8Text ?? string.Empty).Replace("\r\n", "\n").Replace("\r", "\n");
            return ComputeSha256Hex(normalized);
        }

        public static string ComputeSha256Hex(string utf8Text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(utf8Text ?? string.Empty);
            return ComputeSha256Hex(bytes);
        }

        public static string ComputeSha256Hex(byte[] bytes)
        {
            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(bytes ?? Array.Empty<byte>());
            var sb = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++)
                sb.Append(hash[i].ToString("x2"));
            return sb.ToString();
        }

        public static string ComputeFileSha256Hex(string filePath)
        {
            using var stream = System.IO.File.OpenRead(filePath);
            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(stream);
            var sb = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++)
                sb.Append(hash[i].ToString("x2"));
            return sb.ToString();
        }

        public static void WriteAtomicUtf8(string filePath, string content)
        {
            string dir = System.IO.Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir))
                System.IO.Directory.CreateDirectory(dir);
            string tmp = filePath + ".tmp";
            System.IO.File.WriteAllText(tmp, content ?? string.Empty, new UTF8Encoding(false));
            if (System.IO.File.Exists(filePath))
                System.IO.File.Delete(filePath);
            System.IO.File.Move(tmp, filePath);
        }
    }
}
