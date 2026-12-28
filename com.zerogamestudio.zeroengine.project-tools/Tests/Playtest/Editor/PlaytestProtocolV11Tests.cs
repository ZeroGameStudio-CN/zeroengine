using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;
using ZeroEngine.Playtest.Unity;

namespace ZeroEngine.Playtest.Tests.Editor
{
    [TestFixture]
    public sealed class PlaytestProtocolV11Tests
    {
        private string tempDir;

        [SetUp]
        public void SetUp()
        {
            tempDir = Path.Combine(Path.GetTempPath(), "ze-playtest-v11-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            PlaytestControls.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            PlaytestControls.Clear();
            PlaytestEarlyIsolationHost.Detach();
            try
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, true);
            }
            catch { }
        }

        [Test]
        public void MultiPhaseSession_ColdResumeWitnessMatch_PassesAndWritesVerifiedHandoff()
        {
            string saveRoot = Path.Combine(tempDir, "save-slot");
            Directory.CreateDirectory(saveRoot);
            File.WriteAllText(Path.Combine(saveRoot, "Slot_1.es3"), "{\"hp\":88,\"gold\":420}");

            string handoffPath = Path.Combine(tempDir, "phase-0-handoff.json");
            var plan = new PlaytestPlanManifest
            {
                ProtocolVersion = PlaytestProtocolConstants.ProtocolVersionV11,
                Id = "pob-t1-cold-resume",
                Project = "pob",
                Suite = PlaytestSuiteKinds.Functional,
                Fidelity = ExecutionFidelities.Real,
                IsolationPolicy = IsolationPolicies.Offline,
                TrafficClass = PlaytestTrafficClasses.Validation,
                Phases = new List<PlaytestPhaseSpec>
                {
                    new()
                    {
                        PhaseId = "phase-save",
                        Steps = new List<PlaytestStepSpec> { new() { ScenarioId = "save.create", Capability = "Save" } },
                        CaptureWitnessFacets = new List<string> { "player.location", "player.resources" }
                    },
                    new()
                    {
                        PhaseId = "phase-resume",
                        RequireCleanPriorExit = true,
                        Steps = new List<PlaytestStepSpec> { new() { ScenarioId = "save.resume", Capability = "Save" } },
                        CaptureWitnessFacets = new List<string> { "player.location", "player.resources" },
                        CompareWitnessAgainstPhase = "phase-save",
                        WitnessExpectations = new List<WitnessFacetExpectation>
                        {
                            new() { FacetId = "player.location", CompareMode = WitnessCompareModes.Exact, RequiredFields = new List<string> { "roomId" } },
                            new() { FacetId = "player.resources", CompareMode = WitnessCompareModes.Tolerance, Tolerance = 0.01d, RequiredFields = new List<string> { "gold", "hp" } }
                        }
                    }
                }
            };

            var registry = new PlaytestCapabilityRegistry();
            registry.RegisterProvider(new DelegateScenarioProvider("Save", new[] { "save.create", "save.resume" }, _ => PlaytestScenarioOutcome.Pass()));
            var runner = new PlaytestSessionRunner(new ValidIsolationProvider(), registry);

            var witnessP0 = new StubWitnessProvider(new Dictionary<string, Dictionary<string, object>>
            {
                ["player.location"] = new() { ["roomId"] = "Room_02", ["floor"] = 1 },
                ["player.resources"] = new() { ["gold"] = 420, ["hp"] = 88.0 }
            });

            string planJson = PlaytestJson.Serialize(plan);
            var ev0 = runner.ExecuteAsync(
                plan, planJson, "run-mp-1", Path.Combine(tempDir, "p0"),
                new EngineIdentity(), new BuildIdentity(),
                new PlaytestSessionOptions
                {
                    PhaseId = "phase-save",
                    HandoffOutPath = handoffPath,
                    IsolatedSaveRoot = saveRoot,
                    TrafficClass = PlaytestTrafficClasses.Validation,
                    ValidationRunId = "11111111-2222-3333-4444-555555555555",
                    WitnessProviders = new[] { witnessP0 }
                }).GetAwaiter().GetResult();

            Assert.That(PlaytestVerdictEvaluator.Evaluate(ev0).IsPass, Is.True);
            Assert.That(File.Exists(handoffPath), Is.True);
            Assert.That(string.IsNullOrEmpty(ev0.HandoffDigest), Is.False);

            // Simulate host observing clean exitCode=0 and sealing processExitVerifiedByHost=true.
            var handoff = PlaytestJson.Deserialize<PhaseHandoff>(File.ReadAllText(handoffPath));
            Assert.That(handoff.ProcessExitVerifiedByHost, Is.False, "Player must never self-certify OS exit.");
            Assert.That(handoff.SaveFiles.Count, Is.EqualTo(1));
            handoff.ProcessExitVerifiedByHost = true;
            handoff.PreviousExitCode = 0;
            string hostSealedSha = PlaytestWitnessEvaluator.WritePhaseHandoffAtomic(handoffPath, handoff);

            var witnessP1 = new StubWitnessProvider(new Dictionary<string, Dictionary<string, object>>
            {
                ["player.location"] = new() { ["roomId"] = "Room_02", ["floor"] = 1 },
                ["player.resources"] = new() { ["gold"] = 420, ["hp"] = 88.005 }
            });

            var ev1 = runner.ExecuteAsync(
                plan, planJson, "run-mp-1", Path.Combine(tempDir, "p1"),
                new EngineIdentity(), new BuildIdentity(),
                new PlaytestSessionOptions
                {
                    PhaseId = "phase-resume",
                    HandoffInPath = handoffPath,
                    HandoffInExpectedSha256 = hostSealedSha,
                    IsolatedSaveRoot = saveRoot,
                    TrafficClass = PlaytestTrafficClasses.Validation,
                    WitnessProviders = new[] { witnessP1 }
                }).GetAwaiter().GetResult();

            var verdict1 = PlaytestVerdictEvaluator.Evaluate(ev1);
            Assert.That(verdict1.IsPass, Is.True, string.Join(";", verdict1.Reasons));
            Assert.That(ev1.WitnessComparisons.Count, Is.EqualTo(2));
            Assert.That(ev1.WitnessComparisons.All(c => c.Passed), Is.True);

            // Negative regression: mutating a single exact field causes WitnessComparisonFailed.
            var mutatedWitness = new StubWitnessProvider(new Dictionary<string, Dictionary<string, object>>
            {
                ["player.location"] = new() { ["roomId"] = "Room_99_Corrupted", ["floor"] = 1 },
                ["player.resources"] = new() { ["gold"] = 420, ["hp"] = 88.0 }
            });
            var evMutated = runner.ExecuteAsync(
                plan, planJson, "run-mp-1", Path.Combine(tempDir, "p1-mut"),
                new EngineIdentity(), new BuildIdentity(),
                new PlaytestSessionOptions
                {
                    PhaseId = "phase-resume",
                    HandoffInPath = handoffPath,
                    HandoffInExpectedSha256 = hostSealedSha,
                    WitnessProviders = new[] { mutatedWitness }
                }).GetAwaiter().GetResult();

            var verdictMut = PlaytestVerdictEvaluator.Evaluate(evMutated);
            Assert.That(verdictMut.IsPass, Is.False);
            Assert.That(verdictMut.Verdict, Is.EqualTo(PlaytestSessionVerdict.WitnessComparisonFailed));
        }

        [Test]
        public void MultiPhaseSession_UnverifiedExitOrTamperedHandoff_FailsClosedAsIsolationFailed()
        {
            string handoffPath = Path.Combine(tempDir, "bad-handoff.json");
            var handoff = new PhaseHandoff
            {
                RunId = "run-bad",
                PhaseId = "phase-0",
                PhaseIndex = 0,
                WrittenAtUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                ProcessExitVerifiedByHost = false,
                PreviousExitCode = null
            };
            string sha = PlaytestWitnessEvaluator.WritePhaseHandoffAtomic(handoffPath, handoff);

            var plan = new PlaytestPlanManifest
            {
                ProtocolVersion = PlaytestProtocolConstants.ProtocolVersionV11,
                Id = "pob-bad-handoff",
                Project = "pob",
                Phases = new List<PlaytestPhaseSpec>
                {
                    new()
                    {
                        PhaseId = "phase-1",
                        RequireCleanPriorExit = true,
                        Steps = new List<PlaytestStepSpec> { new() { ScenarioId = "s1", Capability = "Save" } }
                    }
                }
            };

            bool ran = false;
            var registry = new PlaytestCapabilityRegistry();
            registry.RegisterProvider(new DelegateScenarioProvider("Save", new[] { "s1" }, _ => { ran = true; return PlaytestScenarioOutcome.Pass(); }));
            var runner = new PlaytestSessionRunner(new ValidIsolationProvider(), registry);

            var evUnverified = runner.ExecuteAsync(
                plan, PlaytestJson.Serialize(plan), "run-bad", Path.Combine(tempDir, "unverified"),
                new EngineIdentity(), new BuildIdentity(),
                new PlaytestSessionOptions { PhaseId = "phase-1", HandoffInPath = handoffPath, HandoffInExpectedSha256 = sha })
                .GetAwaiter().GetResult();
            Assert.That(ran, Is.False);
            Assert.That(PlaytestVerdictEvaluator.Evaluate(evUnverified).Verdict, Is.EqualTo(PlaytestSessionVerdict.IsolationFailed));

            // Tampered digest must also fail closed.
            handoff.ProcessExitVerifiedByHost = true;
            handoff.PreviousExitCode = 0;
            PlaytestWitnessEvaluator.WritePhaseHandoffAtomic(handoffPath, handoff);
            var evTampered = runner.ExecuteAsync(
                plan, PlaytestJson.Serialize(plan), "run-bad", Path.Combine(tempDir, "tampered"),
                new EngineIdentity(), new BuildIdentity(),
                new PlaytestSessionOptions { PhaseId = "phase-1", HandoffInPath = handoffPath, HandoffInExpectedSha256 = new string('0', 64) })
                .GetAwaiter().GetResult();
            Assert.That(ran, Is.False);
            Assert.That(PlaytestVerdictEvaluator.Evaluate(evTampered).Verdict, Is.EqualTo(PlaytestSessionVerdict.IsolationFailed));
        }

        [Test]
        public void SaveCorpusLoader_ValidatesSha256AndRejectsPlayerReportedOrTamperedFixtures()
        {
            string corpusRoot = Path.Combine(tempDir, "SaveCompat");
            string fixtureDir = Path.Combine(corpusRoot, "versioned", "v1_clean");
            Directory.CreateDirectory(fixtureDir);
            string saveFile = Path.Combine(fixtureDir, "Slot_1.es3");
            File.WriteAllText(saveFile, "{\"version\":1}");
            long bytes = new FileInfo(saveFile).Length;
            string sha = PlaytestJson.ComputeFileSha256Hex(saveFile);

            var manifest = new SaveCorpusManifest
            {
                SchemaVersion = 1,
                Project = "pob",
                CorpusRoot = "TestData/SaveCompatibility",
                MaxTotalBytes = 1024 * 1024,
                Entries = new List<SaveCorpusEntry>
                {
                    new()
                    {
                        Id = "v1-clean",
                        Category = "versioned",
                        RelativeDir = "versioned/v1_clean",
                        Slot = 1,
                        Origin = SaveCorpusOrigins.Synthetic,
                        ProducedBy = new SaveCorpusProducedBy { BuildVersion = "1.0.0", Generator = "unit-test" },
                        PrivacyReview = "synthetic-zero-pii",
                        Retention = "permanent_regression",
                        ExpectedBehavior = SaveCorpusExpectedBehaviors.LoadSuccess,
                        Files = new List<SaveCorpusFile> { new() { Name = "Slot_1.es3", Bytes = bytes, Sha256 = sha } }
                    }
                }
            };

            string manifestPath = Path.Combine(corpusRoot, "corpus.json");
            File.WriteAllText(manifestPath, PlaytestJson.Serialize(manifest));
            Assert.That(SaveCorpusLoader.LoadAndVerify(manifestPath, corpusRoot, out var parsed, out var errors), Is.True, string.Join(";", errors));
            Assert.That(parsed.Entries.Count, Is.EqualTo(1));

            // Negative 1: player_reported directory forbidden.
            manifest.Entries[0].RelativeDir = "player_reported/user_123";
            File.WriteAllText(manifestPath, PlaytestJson.Serialize(manifest));
            Assert.That(SaveCorpusLoader.LoadAndVerify(manifestPath, corpusRoot, out _, out var prErrors), Is.False);
            Assert.That(prErrors.Any(e => e.Contains("forbidden", StringComparison.OrdinalIgnoreCase)), Is.True);

            // Negative 2: tampered file bytes fail SHA-256 verification.
            manifest.Entries[0].RelativeDir = "versioned/v1_clean";
            File.WriteAllText(manifestPath, PlaytestJson.Serialize(manifest));
            File.WriteAllText(saveFile, "{\"version\":2}");
            Assert.That(SaveCorpusLoader.LoadAndVerify(manifestPath, corpusRoot, out _, out var shaErrors), Is.False);
            Assert.That(shaErrors.Any(e => e.Contains("sha256 mismatch", StringComparison.OrdinalIgnoreCase)), Is.True);
        }

        [Test]
        public void PlaytestControls_AndCliArgs_WorkWithoutReflection()
        {
            bool clicked = false;
            using (PlaytestControls.RegisterAction("ui.start.new_game", () => true, () => { clicked = true; return true; }))
            {
                Assert.That(PlaytestControls.IsAvailable("ui.start.new_game"), Is.True);
                Assert.That(PlaytestControls.TryInvoke("ui.start.new_game"), Is.True);
                Assert.That(clicked, Is.True);
            }
            Assert.That(PlaytestControls.IsAvailable("ui.start.new_game"), Is.False);

            var cli = PlaytestCliArgs.Parse(new[]
            {
                "--playtest-manifest", "plan.json",
                "--playtest-phase=phase-resume",
                "--playtest-phase-index", "1",
                "--playtest-handoff-in", "in.json",
                "--playtest-handoff-out", "out.json",
                "--playtest-traffic-class", "validation",
                "--playtest-validation-run-id", "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"
            });
            Assert.That(cli.IsActive, Is.True);
            Assert.That(cli.PhaseId, Is.EqualTo("phase-resume"));
            Assert.That(cli.PhaseIndex, Is.EqualTo(1));
            Assert.That(cli.TrafficClass, Is.EqualTo("validation"));
            Assert.That(cli.ValidationRunId, Is.EqualTo("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"));
        }

        [Test]
        public void UiHealthProbe_AndCatalogProbeRunner_DetectDefects()
        {
            var activeScene = UnityEditor.SceneManagement.EditorSceneManager.GetActiveScene();
            bool wasDirty = activeScene.isDirty;
            var root = UnityEditor.EditorUtility.CreateGameObjectWithHideFlags(
                "ProbeUiRoot", HideFlags.HideAndDontSave, typeof(RectTransform), typeof(Canvas));
            try
            {
                var btnGo = UnityEditor.EditorUtility.CreateGameObjectWithHideFlags(
                    "ZeroBtn", HideFlags.HideAndDontSave, typeof(RectTransform), typeof(Button));
                btnGo.transform.SetParent(root.transform, false);
                ((RectTransform)btnGo.transform).sizeDelta = Vector2.zero;

                var report = PlaytestUiHealthProbe.InspectHierarchy(root);
                Assert.That(report.HasErrors, Is.True);
                Assert.That(report.Issues.Any(i => i.Kind == "button_zero_size"), Is.True);

                var goodPrefab = UnityEditor.EditorUtility.CreateGameObjectWithHideFlags(
                    "GoodPrefab", HideFlags.HideAndDontSave);
                try
                {
                    var probeReport = PlaytestCatalogProbeRunner.RunAsync(new[]
                    {
                        new CatalogProbeItem
                        {
                            Id = "good",
                            Category = "prefab",
                            LoadAsync = _ => Task.FromResult<UnityEngine.Object>(goodPrefab)
                        },
                        new CatalogProbeItem
                        {
                            Id = "null-asset",
                            Category = "prefab",
                            LoadAsync = _ => Task.FromResult<UnityEngine.Object>(null)
                        }
                    }).GetAwaiter().GetResult();

                    Assert.That(probeReport.TotalItems, Is.EqualTo(2));
                    Assert.That(probeReport.PassedItems, Is.EqualTo(1));
                    Assert.That(probeReport.FailedItems, Is.EqualTo(1));
                    Assert.That(probeReport.AllPassed, Is.False);
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(goodPrefab);
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
                if (!wasDirty && activeScene.IsValid() && activeScene.isDirty && string.IsNullOrEmpty(activeScene.path))
                {
                    UnityEditor.SceneManagement.EditorSceneManager.NewScene(
                        UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                        UnityEditor.SceneManagement.NewSceneMode.Single);
                }
            }
        }

        private sealed class ValidIsolationProvider : IIsolationProvider
        {
            public IsolationProof EstablishAndVerify(string requestedPolicy, string outputRoot) => new()
            {
                Policy = IsolationPolicies.Offline,
                IsolatedSaveRootVerified = true,
                AllSaveProvidersIsolated = true,
                AnalyticsIsolated = true,
                PlatformWriteBlocked = true
            };
        }

        private sealed class StubWitnessProvider : IStateWitnessProvider
        {
            private readonly Dictionary<string, Dictionary<string, object>> data;
            public string ProviderId => "stub";
            public IReadOnlyList<string> SupportedFacetIds => data.Keys.ToArray();
            public StubWitnessProvider(Dictionary<string, Dictionary<string, object>> data) => this.data = data;

            public void CaptureFacets(IReadOnlyCollection<string> requestedFacetIds, List<StateWitnessFacet> sink)
            {
                foreach (string id in requestedFacetIds)
                {
                    if (data.TryGetValue(id, out var fields))
                    {
                        sink.Add(new StateWitnessFacet
                        {
                            FacetId = id,
                            CapturedAtUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                            Fields = new Dictionary<string, object>(fields)
                        });
                    }
                }
            }
        }

        private sealed class DelegateScenarioProvider : IScenarioProvider
        {
            private readonly Func<PlaytestExecutionContext, PlaytestScenarioOutcome> handler;
            public string CapabilityId { get; }
            public IReadOnlyList<string> ScenarioIds { get; }

            public DelegateScenarioProvider(string capabilityId, IReadOnlyList<string> scenarioIds, Func<PlaytestExecutionContext, PlaytestScenarioOutcome> handler)
            {
                CapabilityId = capabilityId;
                ScenarioIds = scenarioIds;
                this.handler = handler;
            }

            public bool TryCreateScenario(string scenarioId, out IPlaytestScenario scenario)
            {
                if (ScenarioIds.Contains(scenarioId))
                {
                    scenario = new DelegateScenario(CapabilityId, scenarioId, handler);
                    return true;
                }
                scenario = null;
                return false;
            }

            private sealed class DelegateScenario : IPlaytestScenario
            {
                private readonly Func<PlaytestExecutionContext, PlaytestScenarioOutcome> handler;
                public string CapabilityId { get; }
                public string ScenarioId { get; }
                public DelegateScenario(string cap, string id, Func<PlaytestExecutionContext, PlaytestScenarioOutcome> h)
                {
                    CapabilityId = cap;
                    ScenarioId = id;
                    handler = h;
                }
                public Task<PlaytestScenarioOutcome> ExecuteAsync(PlaytestExecutionContext context, CancellationToken cancellationToken) =>
                    Task.FromResult(handler(context));
            }
        }
    }
}
