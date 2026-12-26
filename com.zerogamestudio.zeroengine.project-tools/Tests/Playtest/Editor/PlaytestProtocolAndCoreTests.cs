using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace ZeroEngine.Playtest.Tests.Editor
{
    [TestFixture]
    public sealed class PlaytestProtocolAndCoreTests
    {
        [Test]
        public void UnavailableMetrics_SerializeAsNull_NeverZeroFilled()
        {
            var telemetry = new PlaytestTelemetryRecorder(ExecutionFidelities.Real);
            var metrics = telemetry.BuildFinalMetrics();
            string json = PlaytestJson.Serialize(metrics);
            var arr = JArray.Parse(json);

            var p99 = arr.Single(tok => (string)tok["id"] == "frame.p99_ms");
            var maxFlush = arr.Single(tok => (string)tok["id"] == "save.sync_flush_max_ms");
            Assert.That(p99["value"].Type, Is.EqualTo(JTokenType.Null), "Missing frame metric must be null, not 0.");
            Assert.That(maxFlush["value"].Type, Is.EqualTo(JTokenType.Null), "Missing flush max must be null, not 0.");
        }

        [Test]
        public void EventHitchWindow_CapturesPreBlockingAndPostFrames_AndSaveFlushes()
        {
            var telemetry = new PlaytestTelemetryRecorder(ExecutionFidelities.Real, preRingFrames: 3, postRingFrames: 2);
            telemetry.ActiveRunIndex = 1;
            telemetry.ActiveStepInstance = "01-basic.real_run-r2";

            telemetry.TickFrame(14.0);
            telemetry.TickFrame(15.0);
            telemetry.TickFrame(16.0);

            using (telemetry.BeginEventWindow("boss_kill", "boss=TestBoss", immediateEventFrameMs: 3200.0))
            {
                telemetry.RecordSyncSaveFlush(1400.0);
                telemetry.RecordSyncSaveFlush(1500.0);
            }

            telemetry.TickFrame(17.0);
            telemetry.TickFrame(15.5);

            var windows = telemetry.SnapshotEventWindows();
            Assert.That(windows.Count, Is.EqualTo(1));
            var w = windows[0];
            Assert.That(w.EventKind, Is.EqualTo("boss_kill"));
            Assert.That(w.PreFramesMs, Is.EqualTo(new[] { 14.0, 15.0, 16.0 }));
            Assert.That(w.EventFramesMs, Is.EqualTo(new[] { 3200.0 }));
            Assert.That(w.PostFramesMs, Is.EqualTo(new[] { 17.0, 15.5 }));
            Assert.That(w.MaxFrameMs, Is.EqualTo(3200.0));
            Assert.That(w.SyncSaveFlushCount, Is.EqualTo(2));
            Assert.That(w.SyncSaveFlushTotalMs, Is.EqualTo(2900.0));
            Assert.That(w.SyncSaveFlushMaxMs, Is.EqualTo(1500.0));
        }

        [Test]
        public void RealFidelity_ShortcutEvent_FlagsCoverageInvalidation()
        {
            var telemetry = new PlaytestTelemetryRecorder(ExecutionFidelities.Real);
            Assert.That(telemetry.HasRealCoverageInvalidation, Is.False);
            telemetry.RecordShortcut("invulnerable", "SetOwnedDodge(true)", invalidatesRealCoverage: true);
            Assert.That(telemetry.HasRealCoverageInvalidation, Is.True);
            Assert.That(telemetry.SnapshotShortcuts().Count, Is.EqualTo(1));
        }

        [Test]
        public void CapabilityRegistry_IndependentDenominator_DetectsMissingCapabilities()
        {
            var registry = new PlaytestCapabilityRegistry();
            registry.SetExpectedCapabilities(new[] { "Basic", "Endless", "IdleMode", "WeeklyNormal" });
            registry.RegisterProvider(new StubScenarioProvider("Basic", "basic.real_run", _ => PlaytestScenarioOutcome.Pass()));
            registry.MarkExecuted("Basic");

            var summary = registry.BuildCoverageSummary();
            Assert.That(summary.ExpectedCapabilities, Is.EqualTo(new[] { "Basic", "Endless", "IdleMode", "WeeklyNormal" }));
            Assert.That(summary.RegisteredCapabilities, Is.EqualTo(new[] { "Basic" }));
            Assert.That(summary.ExecutedCapabilities, Is.EqualTo(new[] { "Basic" }));
            Assert.That(summary.MissingCapabilities, Is.EqualTo(new[] { "Endless", "IdleMode", "WeeklyNormal" }));
        }

        [Test]
        public void Watchdog_EscalatesThroughThresholds_AndPausesDuringCutscene()
        {
            var wd = new PlaytestWatchdog(
                new PlaytestWatchdogPolicy { ReplanAfterSeconds = 15, SwitchStrategyAfterSeconds = 30, AbortAfterSeconds = 60 },
                outputRoot: null,
                runId: "r1",
                participantId: "player-1");

            wd.ResetProgress(0d, "room1|h2");
            Assert.That(wd.Evaluate(10d, new PlaytestDriverProgress("room1|h2")), Is.EqualTo(WatchdogAction.None));
            Assert.That(wd.Evaluate(15d, new PlaytestDriverProgress("room1|h2")), Is.EqualTo(WatchdogAction.Replan));
            Assert.That(wd.Evaluate(20d, new PlaytestDriverProgress("room1|h2")), Is.EqualTo(WatchdogAction.None));
            Assert.That(wd.Evaluate(30d, new PlaytestDriverProgress("room1|h2")), Is.EqualTo(WatchdogAction.SwitchStrategy));
            Assert.That(wd.Evaluate(55d, new PlaytestDriverProgress("room1|h2", isWaitingForCutsceneOrLoad: true)), Is.EqualTo(WatchdogAction.None));
            Assert.That(wd.Evaluate(120d, new PlaytestDriverProgress("room1|h2")), Is.EqualTo(WatchdogAction.AbortStalled));
        }

        [Test]
        public void ErrorJournal_DeduplicatesFlood_PreservesLaterDistinctErrors_AndTracksStepContext()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ze-playtest-err-" + Guid.NewGuid().ToString("N"));
            try
            {
                var journal = new PlaytestRuntimeErrorJournal(tempDir, maxSamplesPerSignature: 2, maxUniqueSignatures: 32);
                journal.SetActiveContext("01-basic.real_run-r1", "basic.real_run", 0, "RoomBattle_01");

                // Simulate a 500x Update-loop NullRef spam flood.
                for (int i = 0; i < 500; i++)
                    journal.Record("Exception", "NullReferenceException: Object reference not set", "Foo.Update() at Foo.cs:42");

                // Switch to a later mode/step and emit a brand-new unique error.
                journal.SetActiveContext("05-endless.real_run-r1", "endless.real_run", 0, "EndlessRoom_03");
                journal.Record("Error", "Shader property missing on BossRenderer", "BossView.OnEnable() at BossView.cs:19");

                Assert.That(journal.TotalErrorCount, Is.EqualTo(501));
                Assert.That(journal.UniqueSignatureCount, Is.EqualTo(2));
                Assert.That(journal.WrittenLineCount, Is.EqualTo(3), "2 samples for flooded signature + 1 for distinct later error.");

                var summaries = journal.SnapshotErrorSummaries();
                Assert.That(summaries.Count, Is.EqualTo(2));
                Assert.That(summaries[0].Count, Is.EqualTo(500));
                Assert.That(summaries[0].FirstStepInstance, Is.EqualTo("01-basic.real_run-r1"));
                Assert.That(summaries[0].FirstLocation, Is.EqualTo("RoomBattle_01"));
                Assert.That(summaries[1].Count, Is.EqualTo(1));
                Assert.That(summaries[1].FirstStepInstance, Is.EqualTo("05-endless.real_run-r1"));
                Assert.That(summaries[1].FirstLocation, Is.EqualTo("EndlessRoom_03"));

                string[] lines = File.ReadAllLines(journal.ErrorLogPath);
                Assert.That(lines.Length, Is.EqualTo(3));
                var parsedLast = PlaytestJson.Deserialize<PlaytestRuntimeErrorRecord>(lines[2]);
                Assert.That(parsedLast.StepInstance, Is.EqualTo("05-endless.real_run-r1"));
                Assert.That(parsedLast.Location, Is.EqualTo("EndlessRoom_03"));
                Assert.That(parsedLast.Message, Does.Contain("BossRenderer"));
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Test]
        public void SessionRunner_FailClosedOnInvalidIsolation_ExecutesZeroSteps()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ze-playtest-iso-" + Guid.NewGuid().ToString("N"));
            try
            {
                bool scenarioRan = false;
                var registry = new PlaytestCapabilityRegistry();
                registry.RegisterProvider(new StubScenarioProvider("Basic", "basic.real_run", _ =>
                {
                    scenarioRan = true;
                    return PlaytestScenarioOutcome.Pass();
                }));

                var runner = new PlaytestSessionRunner(
                    new StubIsolationProvider(valid: false),
                    registry);

                var plan = new PlaytestPlanManifest
                {
                    Id = "iso-test",
                    Project = "pob",
                    Steps = new List<PlaytestStepSpec> { new() { ScenarioId = "basic.real_run", Capability = "Basic" } }
                };

                var ev = runner.ExecuteAsync(
                    plan,
                    PlaytestJson.Serialize(plan),
                    "run-iso",
                    tempDir,
                    new EngineIdentity { Name = "Unity", Version = "6000.7" },
                    new BuildIdentity { BuildDigest = "sha-test" }).GetAwaiter().GetResult();

                Assert.That(scenarioRan, Is.False, "Invalid isolation must block scenario execution fail-closed.");
                Assert.That(ev.Completed, Is.True);
                Assert.That(ev.Steps.Count, Is.EqualTo(0));
                Assert.That(ev.Isolation.IsValid, Is.False);
                Assert.That(File.Exists(Path.Combine(tempDir, PlaytestSessionRunner.EvidenceFileName)), Is.True);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Test]
        public void SessionRunner_ContinuesAcrossRemainingStepsAfterErrors_AndEmbedsSummaries()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ze-playtest-cont-" + Guid.NewGuid().ToString("N"));
            try
            {
                var journal = new PlaytestRuntimeErrorJournal(tempDir);
                bool secondStepRan = false;
                var registry = new PlaytestCapabilityRegistry();
                registry.RegisterProvider(new StubScenarioProvider("Basic", "step.throw", _ => throw new InvalidOperationException("Boom in step 1")));
                registry.RegisterProvider(new StubScenarioProvider("Endless", "step.after", ctx =>
                {
                    secondStepRan = true;
                    ctx.ErrorJournal?.Record("Error", "Non-fatal error in step 2", "Endless.Tick()");
                    return PlaytestScenarioOutcome.Pass("Step 2 completed.");
                }));

                var runner = new PlaytestSessionRunner(
                    new StubIsolationProvider(valid: true),
                    registry,
                    errorJournal: journal);

                var plan = new PlaytestPlanManifest
                {
                    Id = "cont-test",
                    Project = "pob",
                    Steps = new List<PlaytestStepSpec>
                    {
                        new() { ScenarioId = "step.throw", Capability = "Basic" },
                        new() { ScenarioId = "step.after", Capability = "Endless" }
                    }
                };

                var ev = runner.ExecuteAsync(
                    plan,
                    PlaytestJson.Serialize(plan),
                    "run-cont",
                    tempDir,
                    new EngineIdentity { Name = "Unity", Version = "6000.7" },
                    new BuildIdentity { BuildDigest = "sha-test" }).GetAwaiter().GetResult();

                Assert.That(secondStepRan, Is.True, "Runner must continue to remaining steps to collect all errors.");
                Assert.That(ev.RuntimeErrorCountInProcess, Is.EqualTo(2));
                Assert.That(ev.UniqueRuntimeErrorSignatures, Is.EqualTo(2));
                Assert.That(ev.ErrorSummaries.Count, Is.EqualTo(2));
                Assert.That(ev.Steps.Count, Is.EqualTo(2));
                Assert.That(ev.Steps[0].Status, Is.EqualTo(PlaytestStepStatuses.Failed));
                Assert.That(ev.Steps[1].Status, Is.EqualTo(PlaytestStepStatuses.Passed));
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Test]
        public void SessionRunner_MultiRunAndRetries_PreserveAttempts_AndNeverRetryDeterministicFail()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ze-playtest-run-" + Guid.NewGuid().ToString("N"));
            try
            {
                int calls = 0;
                var registry = new PlaytestCapabilityRegistry();
                registry.RegisterProvider(new StubScenarioProvider("Basic", "flaky.step", ctx =>
                {
                    calls++;
                    if (ctx.RunIndex == 0 && ctx.Attempt == 1)
                        return PlaytestScenarioOutcome.Inconclusive("Transient AI stall.");
                    return PlaytestScenarioOutcome.Pass("Cleared.");
                }));
                registry.RegisterProvider(new StubScenarioProvider("Basic", "det.fail", _ =>
                    PlaytestScenarioOutcome.Fail("Deterministic null ref.", deterministicFailure: true)));

                var runner = new PlaytestSessionRunner(new StubIsolationProvider(valid: true), registry);
                var plan = new PlaytestPlanManifest
                {
                    Id = "retry-test",
                    Project = "pob",
                    RequiredWitnessIds = new List<string> { "missing.witness" },
                    Steps = new List<PlaytestStepSpec>
                    {
                        new() { ScenarioId = "flaky.step", Capability = "Basic", RepeatRuns = 2, MaxAttempts = 2 },
                        new() { ScenarioId = "det.fail", Capability = "Basic", RepeatRuns = 1, MaxAttempts = 3 }
                    }
                };

                var ev = runner.ExecuteAsync(
                    plan,
                    PlaytestJson.Serialize(plan),
                    "run-retry",
                    tempDir,
                    new EngineIdentity { Name = "Unity", Version = "6000.7" },
                    new BuildIdentity { BuildDigest = "sha-test" }).GetAwaiter().GetResult();

                Assert.That(calls, Is.EqualTo(3), "Run 0 takes 2 attempts, Run 1 takes 1 attempt.");
                Assert.That(ev.Steps.Count, Is.EqualTo(4), "All attempts including prior failure and single deterministic fail are preserved.");
                Assert.That(ev.Steps[0].Status, Is.EqualTo(PlaytestStepStatuses.Inconclusive));
                Assert.That(ev.Steps[1].Status, Is.EqualTo(PlaytestStepStatuses.Passed));
                Assert.That(ev.Steps[1].Flaky, Is.True, "Retry success must remain flagged flaky.");
                Assert.That(ev.Steps[2].RunIndex, Is.EqualTo(1));
                Assert.That(ev.Steps[2].Flaky, Is.False);
                Assert.That(ev.Steps[3].ScenarioId, Is.EqualTo("det.fail"));
                Assert.That(ev.Steps[3].Attempt, Is.EqualTo(1), "Deterministic failure must not retry.");
                Assert.That(ev.Witnesses.Single(w => w.Id == "missing.witness").Satisfied, Is.False);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Test]
        public void Watchdog_HeartbeatSerialization_WritesConcreteFieldsAndTicksContinuously()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ze-playtest-hb-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var policy = new PlaytestWatchdogPolicy { HeartbeatIntervalSeconds = 1d };
                var wd = new PlaytestWatchdog(policy, tempDir, "run-hb-1", "player-1");
                wd.MaybeWriteHeartbeat(10d, 1, 2, "basic.real_run", 0, "01-basic-r1", 120, force: true);

                string hbPath = Path.Combine(tempDir, "heartbeat.json");
                Assert.That(File.Exists(hbPath), Is.True);
                var parsed = PlaytestJson.Deserialize<PlaytestHeartbeatRecord>(File.ReadAllText(hbPath));
                Assert.That(parsed, Is.Not.Null);
                Assert.That(parsed.RunId, Is.EqualTo("run-hb-1"));
                Assert.That(parsed.ScenarioId, Is.EqualTo("basic.real_run"));
                Assert.That(parsed.StepInstance, Is.EqualTo("01-basic-r1"));
                Assert.That(parsed.FrameCount, Is.EqualTo(120));
                Assert.That(string.IsNullOrWhiteSpace(parsed.UpdatedAtUtc), Is.False);

                wd.TickHeartbeat(12d, 240);
                var ticked = PlaytestJson.Deserialize<PlaytestHeartbeatRecord>(File.ReadAllText(hbPath));
                Assert.That(ticked.FrameCount, Is.EqualTo(240));
                Assert.That(ticked.StepInstance, Is.EqualTo("01-basic-r1"));
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Test]
        public void CanonicalPlanDigest_NormalizesCrlfAndLf_AndReceiptBindsBuildAndPlan()
        {
            string lf = "{\n  \"id\": \"p1\",\n  \"steps\": []\n}\n";
            string crlf = lf.Replace("\n", "\r\n");
            Assert.That(
                PlaytestJson.ComputeCanonicalSha256Hex(crlf),
                Is.EqualTo(PlaytestJson.ComputeCanonicalSha256Hex(lf)));

            string tempDir = Path.Combine(Path.GetTempPath(), "ze-playtest-cancel-" + Guid.NewGuid().ToString("N"));
            try
            {
                var plan = new PlaytestPlanManifest
                {
                    Id = "p-bind",
                    Revision = 1,
                    Fidelity = ExecutionFidelities.Real,
                    IsolationPolicy = IsolationPolicies.Offline,
                    Steps = new List<PlaytestStepSpec>
                    {
                        new() { ScenarioId = "s1", Capability = "c1", RepeatRuns = 1, MaxAttempts = 1 }
                    }
                };
                var reg = new PlaytestCapabilityRegistry();
                reg.SetExpectedCapabilities(new[] { "c1" });
                reg.RegisterProvider(new StubScenarioProvider("c1", "s1", _ => PlaytestScenarioOutcome.Pass()));
                var runner = new PlaytestSessionRunner(new StubIsolationProvider(true), reg, Array.Empty<IMetricProvider>());

                var ev1 = runner.ExecuteAsync(
                    plan, lf, "run-1", tempDir,
                    new EngineIdentity { Name = "Unity", Version = "6000.7.0f1" },
                    new BuildIdentity { BuildDigest = "build-A" },
                    "player-1", 1,
                    CancellationToken.None).GetAwaiter().GetResult();

                Assert.That(ev1.Completed, Is.True);
                Assert.That(ev1.Plan.PlanDigest, Is.EqualTo(PlaytestJson.ComputeCanonicalSha256Hex(crlf)));

                string expectedReceipt = PlaytestJson.ComputeSha256Hex(
                    $"{ev1.RunId}|{ev1.ParticipantId}|{ev1.Attempt}|{ev1.Build.BuildDigest}|{ev1.Plan.PlanDigest}|" +
                    $"{ev1.EvidenceSeq}|{ev1.Steps.Count}|{ev1.RuntimeErrorCountInProcess}|1");
                Assert.That(ev1.CompletionReceipt, Is.EqualTo(expectedReceipt));

                // Cancelled before steps must write Completed=false and empty CompletionReceipt.
                using var cts = new CancellationTokenSource();
                cts.Cancel();
                var evCancelled = runner.ExecuteAsync(
                    plan, lf, "run-2", tempDir,
                    new EngineIdentity { Name = "Unity", Version = "6000.7.0f1" },
                    new BuildIdentity { BuildDigest = "build-A" },
                    "player-1", 1,
                    cts.Token).GetAwaiter().GetResult();
                Assert.That(evCancelled.Completed, Is.False);
                Assert.That(string.IsNullOrEmpty(evCancelled.CompletionReceipt), Is.True);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        private sealed class StubIsolationProvider : IIsolationProvider
        {
            private readonly bool valid;
            public StubIsolationProvider(bool valid) => this.valid = valid;
            public IsolationProof EstablishAndVerify(string requestedPolicy, string outputRoot) => new()
            {
                Policy = IsolationPolicies.Offline,
                IsolatedSaveRootVerified = valid,
                AllSaveProvidersIsolated = valid,
                AnalyticsIsolated = valid,
                PlatformWriteBlocked = valid,
                FailureReason = valid ? null : "Simulated isolation breach."
            };
        }

        private sealed class StubScenarioProvider : IScenarioProvider
        {
            private readonly string scenarioId;
            private readonly Func<PlaytestExecutionContext, PlaytestScenarioOutcome> handler;
            public string CapabilityId { get; }
            public IReadOnlyList<string> ScenarioIds => new[] { scenarioId };

            public StubScenarioProvider(string capabilityId, string scenarioId, Func<PlaytestExecutionContext, PlaytestScenarioOutcome> handler)
            {
                CapabilityId = capabilityId;
                this.scenarioId = scenarioId;
                this.handler = handler;
            }

            public bool TryCreateScenario(string id, out IPlaytestScenario scenario)
            {
                if (id == scenarioId)
                {
                    scenario = new StubScenario(CapabilityId, scenarioId, handler);
                    return true;
                }
                scenario = null;
                return false;
            }
        }

        [Test]
        public void PlaytestVerdictEvaluator_NeverTreatsIsolationFailureAsPass_EvenWhenCompletedIsTrue()
        {
            var isolationFailedEvidence = new PlayerEvidence
            {
                Completed = true,
                Isolation = new IsolationProof { FailureReason = "save_root_not_isolated" },
                Steps = new List<StepExecutionRecord>()
            };

            PlaytestVerdictReport isoReport = PlaytestVerdictEvaluator.Evaluate(isolationFailedEvidence);
            Assert.That(isoReport.IsPass, Is.False);
            Assert.That(isoReport.Verdict, Is.EqualTo(PlaytestSessionVerdict.IsolationFailed));

            var passingEvidence = new PlayerEvidence
            {
                Completed = true,
                Isolation = new IsolationProof
                {
                    Policy = IsolationPolicies.Offline,
                    IsolatedSaveRootVerified = true,
                    AllSaveProvidersIsolated = true,
                    AnalyticsIsolated = true,
                    PlatformWriteBlocked = true
                },
                Plan = new PlanIdentity { Fidelity = ExecutionFidelities.Real },
                Steps = new List<StepExecutionRecord>
                {
                    new() { StepInstance = "01-basic-r1", Attempt = 1, Status = PlaytestStepStatuses.Failed },
                    new() { StepInstance = "01-basic-r1", Attempt = 2, Status = PlaytestStepStatuses.Passed }
                },
                Witnesses = new List<PositiveWitness>
                {
                    new() { Id = "room.cleared", Required = true, Satisfied = true, ObservedCount = 1 }
                },
                RuntimeErrorCountInProcess = 0
            };

            PlaytestVerdictReport passReport = PlaytestVerdictEvaluator.Evaluate(passingEvidence);
            Assert.That(passReport.IsPass, Is.True);
            Assert.That(passReport.Verdict, Is.EqualTo(PlaytestSessionVerdict.Passed));

            passingEvidence.Witnesses[0].Satisfied = false;
            PlaytestVerdictReport witnessFail = PlaytestVerdictEvaluator.Evaluate(passingEvidence);
            Assert.That(witnessFail.IsPass, Is.False);
            Assert.That(witnessFail.Verdict, Is.EqualTo(PlaytestSessionVerdict.WitnessUnsatisfied));
        }

        private sealed class StubScenario : IPlaytestScenario
        {
            private readonly Func<PlaytestExecutionContext, PlaytestScenarioOutcome> handler;
            public string CapabilityId { get; }
            public string ScenarioId { get; }

            public StubScenario(string capabilityId, string scenarioId, Func<PlaytestExecutionContext, PlaytestScenarioOutcome> handler)
            {
                CapabilityId = capabilityId;
                ScenarioId = scenarioId;
                this.handler = handler;
            }

            public Task<PlaytestScenarioOutcome> ExecuteAsync(PlaytestExecutionContext context, CancellationToken cancellationToken) =>
                Task.FromResult(handler(context));
        }
    }
}
