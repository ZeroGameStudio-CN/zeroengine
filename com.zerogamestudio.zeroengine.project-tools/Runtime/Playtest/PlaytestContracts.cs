using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.Playtest
{
    public interface IIsolationProvider
    {
        IsolationProof EstablishAndVerify(string requestedPolicy, string outputRoot);
    }

    public interface IScenarioProvider
    {
        string CapabilityId { get; }
        IReadOnlyList<string> ScenarioIds { get; }
        bool TryCreateScenario(string scenarioId, out IPlaytestScenario scenario);
    }

    public interface IScenarioDriver
    {
        string DriverId { get; }
        PlaytestDriverProgress SampleProgress();
        void RequestReplan(string reason);
        void RequestAlternateStrategy(string reason);
        string CollectDiagnostics();
    }

    public interface IMetricProvider
    {
        string ProviderId { get; }
        void BeginSession(PlaytestTelemetryRecorder telemetry);
        void EndSession();
        void CollectSteadyStateMetrics(List<MetricSample> sink, string phaseTag, int runIndex);
        void CollectPositiveWitnesses(List<PositiveWitness> sink, IReadOnlyCollection<string> requiredWitnessIds);
    }

    public interface IPlaytestScenario
    {
        string ScenarioId { get; }
        string CapabilityId { get; }
        Task<PlaytestScenarioOutcome> ExecuteAsync(PlaytestExecutionContext context, CancellationToken cancellationToken);
    }

    public readonly struct PlaytestDriverProgress
    {
        public readonly string ProgressToken;
        public readonly bool IsWaitingForCutsceneOrLoad;
        public readonly string Detail;

        public PlaytestDriverProgress(string progressToken, bool isWaitingForCutsceneOrLoad = false, string detail = null)
        {
            ProgressToken = progressToken ?? string.Empty;
            IsWaitingForCutsceneOrLoad = isWaitingForCutsceneOrLoad;
            Detail = detail;
        }
    }

    public sealed class PlaytestScenarioOutcome
    {
        public string Status { get; }
        public string Detail { get; }
        public bool DeterministicFailure { get; }

        private PlaytestScenarioOutcome(string status, string detail, bool deterministicFailure)
        {
            Status = status;
            Detail = detail;
            DeterministicFailure = deterministicFailure;
        }

        public static PlaytestScenarioOutcome Pass(string detail = null) =>
            new(PlaytestStepStatuses.Passed, detail, false);

        public static PlaytestScenarioOutcome Fail(string detail, bool deterministicFailure = true) =>
            new(PlaytestStepStatuses.Failed, detail, deterministicFailure);

        public static PlaytestScenarioOutcome Inconclusive(string detail) =>
            new(PlaytestStepStatuses.Inconclusive, detail, false);
    }

    public sealed class PlaytestSessionOptions
    {
        public string PhaseId { get; set; }
        public int? PhaseIndex { get; set; }
        public string HandoffInPath { get; set; }
        public string HandoffInExpectedSha256 { get; set; }
        public string HandoffOutPath { get; set; }
        public string IsolatedSaveRoot { get; set; }
        public string TrafficClass { get; set; }
        public string ValidationRunId { get; set; }
        public IReadOnlyList<IStateWitnessProvider> WitnessProviders { get; set; }
    }

    public sealed class PlaytestExecutionContext
    {
        public PlaytestPlanManifest Plan { get; }
        public PlaytestStepSpec StepSpec { get; }
        public string OutputRoot { get; }
        public int RunIndex { get; }
        public string StepInstance { get; }
        public int Attempt { get; }
        public string Seed { get; }
        public string SaveFixture => Plan?.SaveFixture;
        public string SaveCorpusManifest => Plan?.SaveCorpusManifest;
        public string PhaseId { get; }
        public int? PhaseIndex { get; }
        public PhaseHandoff InboundHandoff { get; }
        public string IsolatedSaveRoot { get; }
        public string TrafficClass { get; }
        public string ValidationRunId { get; }
        public IReadOnlyList<IStateWitnessProvider> WitnessProviders { get; }
        public PlaytestTelemetryRecorder Telemetry { get; }
        public PlaytestWatchdog Watchdog { get; }
        public PlaytestRuntimeErrorJournal ErrorJournal { get; }
        public Action<string, string, string> RegisterArtifactFile { get; }

        public PlaytestExecutionContext(
            PlaytestPlanManifest plan,
            PlaytestStepSpec stepSpec,
            string outputRoot,
            int runIndex,
            string stepInstance,
            int attempt,
            string seed,
            PlaytestTelemetryRecorder telemetry,
            PlaytestWatchdog watchdog,
            Action<string, string, string> registerArtifactFile,
            PlaytestRuntimeErrorJournal errorJournal = null,
            string phaseId = null,
            int? phaseIndex = null,
            PhaseHandoff inboundHandoff = null,
            string isolatedSaveRoot = null,
            string trafficClass = null,
            string validationRunId = null,
            IReadOnlyList<IStateWitnessProvider> witnessProviders = null)
        {
            Plan = plan ?? throw new ArgumentNullException(nameof(plan));
            StepSpec = stepSpec ?? throw new ArgumentNullException(nameof(stepSpec));
            OutputRoot = outputRoot;
            RunIndex = runIndex;
            StepInstance = stepInstance;
            Attempt = attempt;
            Seed = seed;
            Telemetry = telemetry ?? throw new ArgumentNullException(nameof(telemetry));
            Watchdog = watchdog ?? throw new ArgumentNullException(nameof(watchdog));
            RegisterArtifactFile = registerArtifactFile;
            ErrorJournal = errorJournal;
            PhaseId = phaseId;
            PhaseIndex = phaseIndex;
            InboundHandoff = inboundHandoff;
            IsolatedSaveRoot = isolatedSaveRoot;
            TrafficClass = trafficClass;
            ValidationRunId = validationRunId;
            WitnessProviders = witnessProviders ?? Array.Empty<IStateWitnessProvider>();
        }

        public T GetParameter<T>(string key, T defaultValue)
        {
            if (StepSpec.Parameters == null || !StepSpec.Parameters.TryGetValue(key, out object raw) || raw == null)
                return defaultValue;
            if (raw is T typed) return typed;
            try
            {
                return (T)Convert.ChangeType(raw, typeof(T));
            }
            catch
            {
                return defaultValue;
            }
        }
    }

    /// <summary>
    /// Maintains an independent formal capability denominator so newly added game modes/features
    /// without registered playtest scenarios automatically surface as coverage_missing.
    /// </summary>
    public sealed class PlaytestCapabilityRegistry
    {
        private readonly HashSet<string> expectedCapabilities = new(StringComparer.Ordinal);
        private readonly Dictionary<string, IScenarioProvider> providersByCapability = new(StringComparer.Ordinal);
        private readonly Dictionary<string, IScenarioProvider> providersByScenario = new(StringComparer.Ordinal);
        private readonly HashSet<string> executedCapabilities = new(StringComparer.Ordinal);

        public void SetExpectedCapabilities(IEnumerable<string> formalCatalogCapabilities)
        {
            expectedCapabilities.Clear();
            if (formalCatalogCapabilities == null) return;
            foreach (string cap in formalCatalogCapabilities)
            {
                if (!string.IsNullOrWhiteSpace(cap))
                    expectedCapabilities.Add(cap.Trim());
            }
        }

        public void RegisterProvider(IScenarioProvider provider)
        {
            if (provider == null) throw new ArgumentNullException(nameof(provider));
            if (string.IsNullOrWhiteSpace(provider.CapabilityId))
                throw new ArgumentException("CapabilityId is required.", nameof(provider));
            providersByCapability[provider.CapabilityId] = provider;
            if (provider.ScenarioIds == null) return;
            foreach (string scenarioId in provider.ScenarioIds)
            {
                if (!string.IsNullOrWhiteSpace(scenarioId))
                    providersByScenario[scenarioId] = provider;
            }
        }

        public bool TryCreateScenario(string scenarioId, out IPlaytestScenario scenario)
        {
            scenario = null;
            if (string.IsNullOrWhiteSpace(scenarioId)) return false;
            return providersByScenario.TryGetValue(scenarioId, out var provider) &&
                   provider.TryCreateScenario(scenarioId, out scenario) &&
                   scenario != null;
        }

        public void MarkExecuted(string capabilityId)
        {
            if (!string.IsNullOrWhiteSpace(capabilityId))
                executedCapabilities.Add(capabilityId);
        }

        public CoverageSummary BuildCoverageSummary()
        {
            var expected = expectedCapabilities.OrderBy(x => x, StringComparer.Ordinal).ToList();
            var registered = providersByCapability.Keys.OrderBy(x => x, StringComparer.Ordinal).ToList();
            var executed = executedCapabilities.OrderBy(x => x, StringComparer.Ordinal).ToList();
            var missing = expected.Where(cap => !providersByCapability.ContainsKey(cap)).ToList();
            return new CoverageSummary
            {
                ExpectedCapabilities = expected,
                RegisteredCapabilities = registered,
                ExecutedCapabilities = executed,
                MissingCapabilities = missing
            };
        }
    }
}
