using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.Playtest
{
    public sealed class PlaytestSessionRunner
    {
        public const string EvidenceFileName = "player-evidence.json";
        private static readonly UTF8Encoding Utf8NoBom = new(false);

        private readonly IIsolationProvider isolationProvider;
        private readonly PlaytestCapabilityRegistry registry;
        private readonly IReadOnlyList<IMetricProvider> metricProviders;
        private readonly Func<double> clockSeconds;
        private readonly Func<int> frameCounter;
        private readonly Func<int> runtimeErrorCounter;
        private readonly Func<Dictionary<string, object>> clientEnvironmentSnapshot;
        private readonly PlaytestRuntimeErrorJournal errorJournal;

        public PlaytestWatchdog ActiveWatchdog { get; private set; }

        public PlaytestSessionRunner(
            IIsolationProvider isolationProvider,
            PlaytestCapabilityRegistry registry,
            IReadOnlyList<IMetricProvider> metricProviders = null,
            Func<double> clockSeconds = null,
            Func<int> frameCounter = null,
            Func<int> runtimeErrorCounter = null,
            Func<Dictionary<string, object>> clientEnvironmentSnapshot = null,
            PlaytestRuntimeErrorJournal errorJournal = null)
        {
            this.isolationProvider = isolationProvider ?? throw new ArgumentNullException(nameof(isolationProvider));
            this.registry = registry ?? throw new ArgumentNullException(nameof(registry));
            this.metricProviders = metricProviders ?? Array.Empty<IMetricProvider>();
            this.clockSeconds = clockSeconds ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000d);
            this.frameCounter = frameCounter ?? (() => 0);
            this.runtimeErrorCounter = runtimeErrorCounter ?? (() => 0);
            this.clientEnvironmentSnapshot = clientEnvironmentSnapshot ?? (() => new Dictionary<string, object>());
            this.errorJournal = errorJournal;
        }

        public Task<PlayerEvidence> ExecuteAsync(
            PlaytestPlanManifest plan,
            string planRawJson,
            string runId,
            string outputRoot,
            EngineIdentity engine,
            BuildIdentity build,
            string participantId = PlaytestProtocolConstants.DefaultParticipantId,
            int attempt = 1,
            CancellationToken cancellationToken = default)
        {
            return ExecuteAsync(
                plan,
                planRawJson,
                runId,
                outputRoot,
                engine,
                build,
                options: null,
                participantId: participantId,
                attempt: attempt,
                cancellationToken: cancellationToken);
        }

        public async Task<PlayerEvidence> ExecuteAsync(
            PlaytestPlanManifest plan,
            string planRawJson,
            string runId,
            string outputRoot,
            EngineIdentity engine,
            BuildIdentity build,
            PlaytestSessionOptions options,
            string participantId = PlaytestProtocolConstants.DefaultParticipantId,
            int attempt = 1,
            CancellationToken cancellationToken = default)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (string.IsNullOrWhiteSpace(runId)) throw new ArgumentException("runId is required.", nameof(runId));
            if (string.IsNullOrWhiteSpace(outputRoot)) throw new ArgumentException("outputRoot is required.", nameof(outputRoot));

            Directory.CreateDirectory(outputRoot);
            string normalizedParticipant = string.IsNullOrWhiteSpace(participantId)
                ? PlaytestProtocolConstants.DefaultParticipantId
                : participantId;

            string startedAtUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            var telemetry = new PlaytestTelemetryRecorder(plan.Fidelity);
            var watchdog = new PlaytestWatchdog(plan.Watchdog, outputRoot, runId, normalizedParticipant);
            var artifacts = new List<ArtifactRef>();
            var steps = new List<StepExecutionRecord>();
            int evidenceSeq = 0;

            errorJournal?.SetActiveContext("bootstrap", "bootstrap", 0);

            PlaytestPhaseSpec activePhase = null;
            int resolvedPhaseIndex = -1;
            IReadOnlyList<PlaytestStepSpec> stepsToExecute = Array.Empty<PlaytestStepSpec>();
            string phaseResolutionError = null;
            try
            {
                stepsToExecute = plan.ResolvePhaseSteps(options?.PhaseId, out activePhase, out resolvedPhaseIndex);
            }
            catch (Exception ex)
            {
                phaseResolutionError = ex.Message;
            }

            string effectivePhaseId = activePhase?.PhaseId ?? options?.PhaseId;
            int? effectivePhaseIndex = options?.PhaseIndex ?? (resolvedPhaseIndex >= 0 ? resolvedPhaseIndex : (int?)null);
            string effectiveProtocolVersion = !string.IsNullOrWhiteSpace(plan.ProtocolVersion)
                ? plan.ProtocolVersion
                : (plan.HasMultiPhase || options != null && (!string.IsNullOrWhiteSpace(options.PhaseId) || !string.IsNullOrWhiteSpace(options.HandoffInPath) || !string.IsNullOrWhiteSpace(options.HandoffOutPath))
                    ? PlaytestProtocolConstants.ProtocolVersionV11
                    : PlaytestProtocolConstants.ProtocolVersionV1);
            string effectiveTrafficClass = !string.IsNullOrWhiteSpace(options?.TrafficClass)
                ? options.TrafficClass
                : plan.TrafficClass;

            IsolationProof isolation = isolationProvider.EstablishAndVerify(plan.IsolationPolicy, outputRoot);
            isolation ??= new IsolationProof { FailureReason = "IsolationProvider returned null." };

            PhaseHandoff inboundHandoff = null;
            if (!string.IsNullOrEmpty(phaseResolutionError) && string.IsNullOrEmpty(isolation.FailureReason))
            {
                isolation.FailureReason = "phase_resolution_failed:" + phaseResolutionError;
            }
            else if (!string.IsNullOrWhiteSpace(options?.HandoffInPath))
            {
                if (!PlaytestWitnessEvaluator.ReadAndVerifyPhaseHandoff(
                        options.HandoffInPath,
                        options.HandoffInExpectedSha256,
                        out inboundHandoff,
                        out string handoffError))
                {
                    if (string.IsNullOrEmpty(isolation.FailureReason))
                        isolation.FailureReason = "phase_handoff_invalid:" + handoffError;
                }
                else if (activePhase != null && activePhase.RequireCleanPriorExit &&
                         (!inboundHandoff.ProcessExitVerifiedByHost ||
                          (inboundHandoff.PreviousExitCode.HasValue && inboundHandoff.PreviousExitCode.Value != 0)))
                {
                    if (string.IsNullOrEmpty(isolation.FailureReason))
                        isolation.FailureReason =
                            $"phase_handoff_unverified_prior_exit:verified={inboundHandoff.ProcessExitVerifiedByHost},exit={inboundHandoff.PreviousExitCode?.ToString(CultureInfo.InvariantCulture) ?? "null"}";
                }
            }

            string canonicalPlanDigest = PlaytestJson.ComputeCanonicalSha256Hex(planRawJson ?? PlaytestJson.Serialize(plan));
            var evidence = new PlayerEvidence
            {
                ProtocolVersion = effectiveProtocolVersion,
                RunId = runId,
                Project = string.IsNullOrWhiteSpace(plan.Project) ? "unknown" : plan.Project,
                ParticipantId = normalizedParticipant,
                Attempt = Math.Max(1, attempt),
                EvidenceSeq = ++evidenceSeq,
                PhaseId = effectivePhaseId,
                PhaseIndex = effectivePhaseIndex,
                TrafficClass = effectiveTrafficClass,
                Engine = engine ?? new EngineIdentity(),
                Build = build ?? new BuildIdentity(),
                Plan = new PlanIdentity
                {
                    Id = string.IsNullOrWhiteSpace(plan.Id) ? "unnamed-plan" : plan.Id,
                    Revision = Math.Max(1, plan.Revision),
                    PlanDigest = canonicalPlanDigest,
                    Suite = string.IsNullOrWhiteSpace(plan.Suite) ? PlaytestSuiteKinds.CombatSoak : plan.Suite,
                    Fidelity = string.IsNullOrWhiteSpace(plan.Fidelity) ? ExecutionFidelities.Real : plan.Fidelity
                },
                Isolation = isolation,
                StartedAtUtc = startedAtUtc,
                UpdatedAtUtc = startedAtUtc,
                Completed = false,
                ClientEnvironment = SafeSnapshotClientEnvironment(),
                Steps = steps,
                Coverage = registry.BuildCoverageSummary(),
                Artifacts = artifacts
            };

            if (!string.IsNullOrWhiteSpace(plan.SaveFixture))
                evidence.Extensions["saveFixture"] = plan.SaveFixture;
            if (!string.IsNullOrWhiteSpace(plan.SaveCorpusManifest))
                evidence.Extensions["saveCorpusManifest"] = plan.SaveCorpusManifest;
            if (!string.IsNullOrWhiteSpace(options?.ValidationRunId))
                evidence.Extensions["validationRunId"] = options.ValidationRunId;

            WriteEvidenceAtomic(outputRoot, evidence);

            // Fail-closed: if code-enforced isolation fails, never execute gameplay steps.
            if (!evidence.Isolation.IsValid)
            {
                evidence.Completed = true;
                RefreshEvidenceSnapshot(outputRoot, evidence, telemetry, ref evidenceSeq, writeReceipt: true);
                return evidence;
            }

            void RegisterArtifact(string artifactId, string kind, string filePath)
            {
                if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;
                byte[] bytes = File.ReadAllBytes(filePath);
                string rel = MakeSafeRelativePath(outputRoot, filePath);
                artifacts.Add(new ArtifactRef
                {
                    ArtifactId = string.IsNullOrWhiteSpace(artifactId) ? Path.GetFileName(filePath) : artifactId,
                    Kind = string.IsNullOrWhiteSpace(kind) ? "attachment" : kind,
                    MediaType = GuessMediaType(filePath),
                    Sha256 = PlaytestJson.ComputeSha256Hex(bytes),
                    Bytes = bytes.LongLength,
                    RelativePath = rel
                });
            }

            foreach (var provider in metricProviders)
                provider.BeginSession(telemetry);

            ActiveWatchdog = watchdog;
            watchdog.MaybeWriteHeartbeat(
                clockSeconds(),
                evidence.Attempt,
                evidenceSeq,
                "bootstrap",
                0,
                "bootstrap",
                frameCounter(),
                force: true);

            bool cancelled = false;
            try
            {
                CollectSteadyState("session_start", 0, telemetry);

                int stepOrdinal = 0;
                foreach (var stepSpec in stepsToExecute ?? Array.Empty<PlaytestStepSpec>())
                {
                    stepOrdinal++;
                    int repeatRuns = Math.Max(1, stepSpec.RepeatRuns);
                    int maxAttempts = Math.Max(1, stepSpec.MaxAttempts);

                    for (int runIndex = 0; runIndex < repeatRuns; runIndex++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        string stepInstance = $"{stepOrdinal:D2}-{stepSpec.ScenarioId}-r{runIndex + 1}";
                        string seed = ResolveSeed(stepSpec, runIndex);
                        bool hadPriorFailure = false;

                        for (int stepAttempt = 1; stepAttempt <= maxAttempts; stepAttempt++)
                        {
                            telemetry.ActiveRunIndex = runIndex;
                            telemetry.ActiveStepInstance = stepInstance;
                            errorJournal?.SetActiveContext(stepInstance, stepSpec.ScenarioId, runIndex);
                            watchdog.ResetProgress(clockSeconds(), "start");
                            watchdog.MaybeWriteHeartbeat(
                                clockSeconds(),
                                evidence.Attempt,
                                evidenceSeq,
                                stepSpec.ScenarioId,
                                runIndex,
                                stepInstance,
                                frameCounter(),
                                force: true);

                            double stepStart = clockSeconds();
                            var record = new StepExecutionRecord
                            {
                                ScenarioId = stepSpec.ScenarioId,
                                RunIndex = runIndex,
                                StepInstance = stepInstance,
                                Attempt = stepAttempt,
                                Fidelity = plan.Fidelity,
                                Seed = seed
                            };

                            if (!registry.TryCreateScenario(stepSpec.ScenarioId, out var scenario))
                            {
                                record.Status = PlaytestStepStatuses.Failed;
                                record.Detail = $"Scenario '{stepSpec.ScenarioId}' is not registered.";
                                record.DurationSeconds = Math.Max(0d, clockSeconds() - stepStart);
                                steps.Add(record);
                                RefreshEvidenceSnapshot(outputRoot, evidence, telemetry, ref evidenceSeq);
                                break;
                            }

                            try
                            {
                                var context = new PlaytestExecutionContext(
                                    plan,
                                    stepSpec,
                                    outputRoot,
                                    runIndex,
                                    stepInstance,
                                    stepAttempt,
                                    seed,
                                    telemetry,
                                    watchdog,
                                    (id, kind, path) =>
                                    {
                                        RegisterArtifact(id, kind, path);
                                        if (!string.IsNullOrWhiteSpace(id))
                                            record.ArtifactIds.Add(id);
                                    },
                                    errorJournal,
                                    phaseId: effectivePhaseId,
                                    phaseIndex: effectivePhaseIndex,
                                    inboundHandoff: inboundHandoff,
                                    isolatedSaveRoot: options?.IsolatedSaveRoot,
                                    trafficClass: effectiveTrafficClass,
                                    validationRunId: options?.ValidationRunId,
                                    witnessProviders: options?.WitnessProviders);

                                PlaytestScenarioOutcome outcome = await scenario.ExecuteAsync(context, cancellationToken);
                                record.Status = outcome?.Status ?? PlaytestStepStatuses.Failed;
                                record.Detail = outcome?.Detail;
                                record.DurationSeconds = Math.Max(0d, clockSeconds() - stepStart);

                                if (!string.IsNullOrWhiteSpace(scenario.CapabilityId))
                                    registry.MarkExecuted(scenario.CapabilityId);
                                else if (!string.IsNullOrWhiteSpace(stepSpec.Capability))
                                    registry.MarkExecuted(stepSpec.Capability);

                                if (record.Status == PlaytestStepStatuses.Passed)
                                {
                                    record.Flaky = hadPriorFailure;
                                    steps.Add(record);
                                    CollectSteadyState($"after_{stepSpec.ScenarioId}", runIndex, telemetry);
                                    break;
                                }

                                hadPriorFailure = true;
                                steps.Add(record);
                                // Deterministic failures cannot be washed away by retries,
                                // while remaining steps in the plan still execute so all errors are collected.
                                if (outcome != null && outcome.DeterministicFailure)
                                    break;
                            }
                            catch (OperationCanceledException)
                            {
                                record.Status = PlaytestStepStatuses.Inconclusive;
                                record.Detail = "Step cancelled or budget expired.";
                                record.DurationSeconds = Math.Max(0d, clockSeconds() - stepStart);
                                steps.Add(record);
                                throw;
                            }
                            catch (Exception ex)
                            {
                                errorJournal?.Record("Exception", $"{ex.GetType().Name}: {ex.Message}", ex.StackTrace, source: "runner");
                                record.Status = PlaytestStepStatuses.Failed;
                                record.Detail = $"{ex.GetType().Name}: {ex.Message}";
                                record.DurationSeconds = Math.Max(0d, clockSeconds() - stepStart);
                                steps.Add(record);
                                break;
                            }
                            finally
                            {
                                RefreshEvidenceSnapshot(outputRoot, evidence, telemetry, ref evidenceSeq);
                            }
                        }
                    }
                }

                errorJournal?.SetActiveContext("session_end", "session_end", 0);
                CollectSteadyState("session_end", Math.Max(0, (stepsToExecute?.Sum(s => Math.Max(1, s.RepeatRuns)) ?? 1) - 1), telemetry);

                CaptureAndEvaluateStateWitnesses(activePhase, effectivePhaseId, effectivePhaseIndex, runId, inboundHandoff, options, evidence, RegisterArtifact);
            }
            catch (OperationCanceledException)
            {
                // Preserve partial evidence cleanly with Completed=false for host adjudication.
                cancelled = true;
            }
            finally
            {
                errorJournal?.SetActiveContext("shutdown", "shutdown", 0);
                telemetry.FlushOpenWindows();

                var witnesses = new List<PositiveWitness>();
                var requiredWitnesses = new HashSet<string>(
                    plan.RequiredWitnessIds ?? new List<string>(),
                    StringComparer.Ordinal);
                foreach (var provider in metricProviders)
                {
                    try { provider.CollectPositiveWitnesses(witnesses, requiredWitnesses); }
                    catch { }
                    try { provider.EndSession(); }
                    catch { }
                }

                // Ensure any required witness omitted by all providers is explicitly reported unsatisfied.
                var observedIds = new HashSet<string>(witnesses.Select(w => w.Id), StringComparer.Ordinal);
                foreach (string reqId in requiredWitnesses)
                {
                    if (!observedIds.Contains(reqId))
                    {
                        witnesses.Add(new PositiveWitness
                        {
                            Id = reqId,
                            Required = true,
                            Satisfied = false,
                            ObservedCount = 0,
                            Detail = "Required witness was not reported by any metric provider."
                        });
                    }
                }

                evidence.Witnesses = witnesses;
                evidence.Completed = !cancelled;
                RefreshEvidenceSnapshot(outputRoot, evidence, telemetry, ref evidenceSeq, writeReceipt: !cancelled);
                watchdog.MaybeWriteHeartbeat(
                    clockSeconds(),
                    evidence.Attempt,
                    evidenceSeq,
                    "completed",
                    telemetry.ActiveRunIndex,
                    "completed",
                    frameCounter(),
                    force: true);
                ActiveWatchdog = null;
            }

            return evidence;
        }

        private static void CaptureAndEvaluateStateWitnesses(
            PlaytestPhaseSpec activePhase,
            string effectivePhaseId,
            int? effectivePhaseIndex,
            string runId,
            PhaseHandoff inboundHandoff,
            PlaytestSessionOptions options,
            PlayerEvidence evidence,
            Action<string, string, string> registerArtifact)
        {
            var requestedFacets = new HashSet<string>(StringComparer.Ordinal);
            if (activePhase?.CaptureWitnessFacets != null)
            {
                foreach (string f in activePhase.CaptureWitnessFacets)
                {
                    if (!string.IsNullOrWhiteSpace(f))
                        requestedFacets.Add(f.Trim());
                }
            }
            if (activePhase?.WitnessExpectations != null)
            {
                foreach (var exp in activePhase.WitnessExpectations)
                {
                    if (exp != null && !string.IsNullOrWhiteSpace(exp.FacetId))
                        requestedFacets.Add(exp.FacetId.Trim());
                }
            }

            List<StateWitnessFacet> capturedFacets = null;
            if (requestedFacets.Count > 0)
            {
                capturedFacets = new List<StateWitnessFacet>();
                var providers = options?.WitnessProviders ?? Array.Empty<IStateWitnessProvider>();
                for (int i = 0; i < providers.Count; i++)
                {
                    var provider = providers[i];
                    if (provider == null) continue;
                    provider.CaptureFacets(requestedFacets, capturedFacets);
                }
                evidence.WitnessFacets = capturedFacets;
            }

            if (activePhase?.WitnessExpectations != null && activePhase.WitnessExpectations.Count > 0)
            {
                if (inboundHandoff == null)
                {
                    evidence.WitnessComparisons = activePhase.WitnessExpectations
                        .Select(exp => new StateWitnessComparisonResult
                        {
                            FacetId = exp?.FacetId ?? "unknown",
                            CompareMode = exp?.CompareMode ?? WitnessCompareModes.Exact,
                            Passed = false,
                            Detail = "Missing inbound PhaseHandoff required for witness comparison."
                        })
                        .ToList();
                }
                else if (!string.IsNullOrWhiteSpace(activePhase.CompareWitnessAgainstPhase) &&
                         !string.Equals(inboundHandoff.PhaseId, activePhase.CompareWitnessAgainstPhase, StringComparison.Ordinal))
                {
                    evidence.WitnessComparisons = activePhase.WitnessExpectations
                        .Select(exp => new StateWitnessComparisonResult
                        {
                            FacetId = exp?.FacetId ?? "unknown",
                            CompareMode = exp?.CompareMode ?? WitnessCompareModes.Exact,
                            Passed = false,
                            Detail = $"Inbound handoff phase '{inboundHandoff.PhaseId}' does not match expected '{activePhase.CompareWitnessAgainstPhase}'."
                        })
                        .ToList();
                }
                else
                {
                    evidence.WitnessComparisons = PlaytestWitnessEvaluator.Compare(
                        inboundHandoff.WitnessFacets,
                        capturedFacets ?? new List<StateWitnessFacet>(),
                        activePhase.WitnessExpectations);
                }
            }

            if (!string.IsNullOrWhiteSpace(options?.HandoffOutPath))
            {
                var handoff = new PhaseHandoff
                {
                    DocumentKind = PlaytestProtocolConstants.PhaseHandoffKind,
                    SchemaVersion = PlaytestProtocolConstants.SchemaVersion,
                    ProtocolVersion = PlaytestProtocolConstants.ProtocolVersionV11,
                    RunId = runId,
                    PhaseId = string.IsNullOrWhiteSpace(effectivePhaseId) ? "phase-0" : effectivePhaseId,
                    PhaseIndex = effectivePhaseIndex ?? 0,
                    WrittenAtUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                    ProcessExitVerifiedByHost = false,
                    PreviousExitCode = null,
                    SaveFiles = PlaytestWitnessEvaluator.CaptureSaveDirectoryDigests(options.IsolatedSaveRoot),
                    WitnessFacets = capturedFacets ?? new List<StateWitnessFacet>()
                };
                string digest = PlaytestWitnessEvaluator.WritePhaseHandoffAtomic(options.HandoffOutPath, handoff);
                evidence.HandoffDigest = digest;
                registerArtifact?.Invoke($"handoff-{handoff.PhaseId}", "phase-handoff", options.HandoffOutPath);
            }
        }

        private void CollectSteadyState(string phaseTag, int runIndex, PlaytestTelemetryRecorder telemetry)
        {
            var sink = new List<MetricSample>();
            foreach (var provider in metricProviders)
            {
                try { provider.CollectSteadyStateMetrics(sink, phaseTag, runIndex); }
                catch { }
            }

            for (int i = 0; i < sink.Count; i++)
            {
                var sample = sink[i];
                telemetry.AddMetric(sample.Id, sample.Unit, sample.Source, sample.Value, sample.Tags);
            }
        }

        private void RefreshEvidenceSnapshot(
            string outputRoot,
            PlayerEvidence evidence,
            PlaytestTelemetryRecorder telemetry,
            ref int evidenceSeq,
            bool writeReceipt = false)
        {
            evidence.EvidenceSeq = ++evidenceSeq;
            evidence.UpdatedAtUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            int counterErrors = runtimeErrorCounter();
            int journalErrors = errorJournal?.TotalErrorCount ?? 0;
            evidence.RuntimeErrorCountInProcess = Math.Max(counterErrors, journalErrors);
            if (errorJournal != null)
            {
                evidence.UniqueRuntimeErrorSignatures = errorJournal.UniqueSignatureCount;
                evidence.ErrorSummaries = errorJournal.SnapshotErrorSummaries();
            }
            evidence.Coverage = registry.BuildCoverageSummary();
            evidence.Shortcuts = telemetry.SnapshotShortcuts();
            evidence.Metrics = telemetry.BuildFinalMetrics();
            evidence.EventWindows = telemetry.SnapshotEventWindows();
            if (writeReceipt)
                evidence.CompletionReceipt = ComputeCompletionReceipt(evidence);
            WriteEvidenceAtomic(outputRoot, evidence);
        }

        private Dictionary<string, object> SafeSnapshotClientEnvironment()
        {
            try { return clientEnvironmentSnapshot() ?? new Dictionary<string, object>(); }
            catch { return new Dictionary<string, object>(); }
        }

        private static string ResolveSeed(PlaytestStepSpec spec, int runIndex)
        {
            if (spec.Seeds != null && spec.Seeds.Count > 0)
                return spec.Seeds[runIndex % spec.Seeds.Count];
            return null;
        }

        private static string ComputeCompletionReceipt(PlayerEvidence evidence)
        {
            string buildDigest = evidence.Build?.BuildDigest ?? string.Empty;
            string planDigest = evidence.Plan?.PlanDigest ?? string.Empty;
            string seed =
                $"{evidence.RunId}|{evidence.ParticipantId}|{evidence.Attempt}|{buildDigest}|{planDigest}|" +
                $"{evidence.EvidenceSeq}|{evidence.Steps.Count}|{evidence.RuntimeErrorCountInProcess}|{(evidence.Completed ? 1 : 0)}";
            return PlaytestJson.ComputeSha256Hex(seed);
        }

        private static void WriteEvidenceAtomic(string outputRoot, PlayerEvidence evidence)
        {
            string path = Path.Combine(outputRoot, EvidenceFileName);
            string tmp = path + ".tmp";
            string json = PlaytestJson.Serialize(evidence);
            File.WriteAllText(tmp, json, Utf8NoBom);
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        private static string MakeSafeRelativePath(string root, string filePath)
        {
            try
            {
                string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                string fullFile = Path.GetFullPath(filePath);
                if (fullFile.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                    return fullFile.Substring(fullRoot.Length).Replace('\\', '/');
            }
            catch { }
            return Path.GetFileName(filePath);
        }

        private static string GuessMediaType(string filePath)
        {
            string ext = Path.GetExtension(filePath)?.ToLowerInvariant();
            return ext switch
            {
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".json" => "application/json",
                ".jsonl" => "application/x-ndjson",
                ".csv" => "text/csv",
                ".txt" or ".log" => "text/plain",
                _ => "application/octet-stream"
            };
        }
    }
}
