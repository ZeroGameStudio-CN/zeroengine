using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using NUnit.Framework.Interfaces;
using UnityEditor;
using UnityEditor.TestTools.TestRunner.Api;
using UnityEngine;

namespace ZeroEngine.CI.Tests
{
    [TestFixture]
    public sealed class CiQualityGateCoreTests
    {
        [Test]
        public void DisjointLayerPartition_CoversAll16CategoryCombinationsExactlyOnce()
        {
            var cfg = new CiQualityGateCategoryConfig
            {
                SourceCheckCategory = "Game.SourceCheck",
                SlowEditModeCategory = "Game.SlowEditMode",
                ReleaseCoreCategory = "Game.ReleaseCore",
                RequiresGraphicsCategory = CiLayerPartitioner.DefaultRequiresGraphicsCategory,
            };

            string[] flags =
            {
                cfg.SourceCheckCategory,
                cfg.SlowEditModeCategory,
                cfg.ReleaseCoreCategory,
                cfg.RequiresGraphicsCategory,
            };

            for (int mask = 0; mask < 16; mask++)
            {
                var cats = new List<string>();
                for (int bit = 0; bit < 4; bit++)
                {
                    if ((mask & (1 << bit)) != 0)
                        cats.Add(flags[bit]);
                }

                bool inSource = CiLayerPartitioner.MatchesLayerCategories(CiLayerPartitioner.SourceLayer, cats, cfg);
                bool inCore = CiLayerPartitioner.MatchesLayerCategories(CiLayerPartitioner.CoreLayer, cats, cfg);
                bool inExt = CiLayerPartitioner.MatchesLayerCategories(CiLayerPartitioner.ExtendedLayer, cats, cfg);
                bool inExtGpu = CiLayerPartitioner.MatchesLayerCategories(CiLayerPartitioner.ExtendedGpuLayer, cats, cfg);

                int count = (inSource ? 1 : 0) + (inCore ? 1 : 0) + (inExt ? 1 : 0) + (inExtGpu ? 1 : 0);
                Assert.That(count, Is.EqualTo(1), $"mask={mask} must map to exactly 1 bucket.");
            }

            // Config-driven graphicsAssemblyNames routes third-party/package render tests into ExtendedGpu while keeping disjoint cover.
            cfg.GraphicsAssemblyNames = new[] { "ZeroEngine.Render.Urp.Tests.Editor" };
            Assert.That(CiLayerPartitioner.MatchesLayerCategories(CiLayerPartitioner.ExtendedGpuLayer, Array.Empty<string>(), cfg, "ZeroEngine.Render.Urp.Tests.Editor"), Is.True);
            Assert.That(CiLayerPartitioner.MatchesLayerCategories(CiLayerPartitioner.ExtendedLayer, Array.Empty<string>(), cfg, "ZeroEngine.Render.Urp.Tests.Editor"), Is.False);
            Assert.That(CiLayerPartitioner.MatchesLayerCategories(CiLayerPartitioner.ExtendedLayer, Array.Empty<string>(), cfg, "ZeroEngine.Formula.Tests.Editor"), Is.True);
        }

        [Test]
        public void EvaluateLayerOutcome_SeparatesTestFailuresFromInfraAborts()
        {
            CiLayerOutcome failOutcome = CiQualityGateUtilities.EvaluateLayerOutcome(100, 95, 3, 1, 0, false, null);
            Assert.That(failOutcome.Status, Is.EqualTo("FAIL"));
            Assert.That(failOutcome.LayerFailed, Is.True);
            Assert.That(failOutcome.CanContinue, Is.True);
            CollectionAssert.Contains(failOutcome.FailureReasons, "test_failures");
            CollectionAssert.Contains(failOutcome.FailureReasons, "count_mismatch");

            CiLayerOutcome zeroOutcome = CiQualityGateUtilities.EvaluateLayerOutcome(10, 0, 0, 10, 0, false, null);
            Assert.That(zeroOutcome.Status, Is.EqualTo("INFRA_FAIL"));
            Assert.That(zeroOutcome.CanContinue, Is.False);
            CollectionAssert.Contains(zeroOutcome.FailureReasons, "zero_executed");

            CiLayerOutcome ioOutcome = CiQualityGateUtilities.EvaluateLayerOutcome(10, 10, 0, 0, 0, true, "disk full");
            Assert.That(ioOutcome.Status, Is.EqualTo("INFRA_FAIL"));
            Assert.That(ioOutcome.CanContinue, Is.False);
            CollectionAssert.Contains(ioOutcome.FailureReasons, "progress_recorder_failed");
        }

        [Test]
        public void IsAcceptableRootStatus_AllowsNUnitSkippedOnlyWhenPassedAndSkippedWithoutFailures()
        {
            Assert.That(CiQualityGateUtilities.IsAcceptableRootStatus("Passed", 10, 0, 0, 0), Is.True);
            Assert.That(CiQualityGateUtilities.IsAcceptableRootStatus("Skipped", 17637, 0, 7, 0), Is.True);

            // Fail-closed negatives:
            Assert.That(CiQualityGateUtilities.IsAcceptableRootStatus("Skipped", 0, 0, 10, 0), Is.False);
            Assert.That(CiQualityGateUtilities.IsAcceptableRootStatus("Skipped", 10, 0, 0, 0), Is.False);
            Assert.That(CiQualityGateUtilities.IsAcceptableRootStatus("Skipped", 9, 1, 1, 0), Is.False);
            Assert.That(CiQualityGateUtilities.IsAcceptableRootStatus("Skipped", 9, 0, 1, 1), Is.False);
            Assert.That(CiQualityGateUtilities.IsAcceptableRootStatus("Failed", 10, 0, 0, 0), Is.False);
            Assert.That(CiQualityGateUtilities.IsAcceptableRootStatus("Inconclusive", 10, 0, 0, 0), Is.False);
            Assert.That(CiQualityGateUtilities.IsAcceptableRootStatus("", 10, 0, 1, 0), Is.False);
        }

        [Test]
        public void CiBatchUvcsGuard_EngagesOnlyInBatchModeWithExplicitSignal()
        {
            Assert.That(CiBatchUvcsGuard.ShouldDisableUvcs(false, "1", new[] { "-ciGateProfile", "Extended" }), Is.False);
            Assert.That(CiBatchUvcsGuard.ShouldDisableUvcs(true, "1", Array.Empty<string>()), Is.True);
            Assert.That(CiBatchUvcsGuard.ShouldDisableUvcs(true, null, new[] { "-ciGateProfile", "ReleaseCore" }), Is.True);
            Assert.That(CiBatchUvcsGuard.ShouldDisableUvcs(true, "0", new[] { "-batchmode" }), Is.False);
        }

        [Test]
        public void CliArguments_AndShardValidation_EnforceStrictContracts()
        {
            string[] args = { "-ciGateProfile", "ExtendedGpu", "-ciGateShardCount", "1", "-pobGateOutputDir", "C:/out" };
            Assert.That(CiQualityGateUtilities.GetGateArgument(args, "Profile", "-pobGate"), Is.EqualTo("ExtendedGpu"));
            Assert.That(CiQualityGateUtilities.GetGateArgument(args, "OutputDir", "-pobGate"), Is.EqualTo("C:/out"));
            Assert.That(CiQualityGateUtilities.ParseStrictIntOrDefault("1", 0, "-ciGateShardCount"), Is.EqualTo(1));
            Assert.Throws<ArgumentException>(() => CiQualityGateUtilities.ParseStrictIntOrDefault("abc", 0, "-ciGateShardCount"));

            var noShardPlan = new CiQualityGateProfilePlan("ReleaseCore", new[] { "Core" }, true, allowSharding: false);
            Assert.DoesNotThrow(() => CiQualityGateUtilities.ValidateShardArguments(noShardPlan, 0, 1));
            Assert.Throws<ArgumentException>(() => CiQualityGateUtilities.ValidateShardArguments(noShardPlan, 0, 2));
            Assert.Throws<ArgumentOutOfRangeException>(() => CiQualityGateUtilities.ValidateShardArguments(noShardPlan, 1, 1));
            var multiLayerPlan = new CiQualityGateProfilePlan("Extended", new[] { "Extended", "Source" }, false, allowSharding: true);
            Assert.DoesNotThrow(() => CiQualityGateUtilities.ValidateShardArguments(multiLayerPlan, 0, 1));
            Assert.Throws<ArgumentException>(() => CiQualityGateUtilities.ValidateShardArguments(multiLayerPlan, 0, 2));
        }

        [Test]
        public void CiTestProgressRecorder_WritesIncrementalNdjsonAndTimings()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ZeroEngineCiTests", Guid.NewGuid().ToString("N"));
            try
            {
                using (var recorder = new CiTestProgressRecorder("ExtendedGpu", tempDir))
                {
                    recorder.RecordStarted("Game.Tests.A", "Game.Tests.dll", "UnityState", DateTime.UtcNow);
                    recorder.RecordFinished("Game.Tests.A", "Game.Tests.dll", "UnityState", DateTime.UtcNow, 0.25d, "Passed");
                    recorder.Complete();

                    Assert.That(string.IsNullOrEmpty(recorder.Failure), Is.True);
                    Assert.That(File.Exists(recorder.ProgressPath), Is.True);
                    Assert.That(File.Exists(recorder.ReportPath), Is.True);
                    Assert.That(File.Exists(recorder.MarkdownPath), Is.True);
                    string[] lines = File.ReadAllLines(recorder.ProgressPath);
                    Assert.That(lines.Length, Is.EqualTo(2));
                }
            }
            finally
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, true);
            }
        }

        [Test]
        public void CiReadOnlyAssetHygieneGuard_ClearsOnlyUnchangedQualitySettings_AndPreservesRealMutation()
        {
            UnityEngine.Object[] loaded = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/QualitySettings.asset");
            Assert.That(loaded, Is.Not.Null.And.Not.Empty);
            UnityEngine.Object qs = loaded[0];
            bool wasDirty = EditorUtility.IsDirty(qs);
            int prevVSync = QualitySettings.vSyncCount;
            bool outerWasActive = (bool)CiReadOnlyAssetHygieneGuard.BuildAuditReport()["active"];
            using (CiReadOnlyAssetHygieneGuard.PushIsolatedTestSession())
            {
                try
                {
                    CiReadOnlyAssetHygieneGuard.BeginSession(forceForTests: true);

                    // Round-trip mutation restores identical value -> guard clears dirty flag.
                    QualitySettings.vSyncCount = prevVSync == 0 ? 1 : 0;
                    QualitySettings.vSyncCount = prevVSync;
                    EditorUtility.SetDirty(qs);
                    Assert.That(CiReadOnlyAssetHygieneGuard.AuditAndClearCleanQualitySettings("noop-roundtrip"), Is.True);
                    Assert.That(EditorUtility.IsDirty(qs), Is.False);

                    // Real mutation -> fail-closed: stays dirty and records violation.
                    QualitySettings.vSyncCount = prevVSync == 0 ? 1 : 0;
                    EditorUtility.SetDirty(qs);
                    Assert.That(CiReadOnlyAssetHygieneGuard.AuditAndClearCleanQualitySettings("real-mutation"), Is.False);
                    Assert.That(EditorUtility.IsDirty(qs), Is.True);

                    Dictionary<string, object> audit = CiReadOnlyAssetHygieneGuard.BuildAuditReport();
                    var violations = audit["qualitySettingsViolations"] as List<string>;
                    Assert.That(violations, Is.Not.Null.And.Not.Empty);
                }
                finally
                {
                    QualitySettings.vSyncCount = prevVSync;
                    CiReadOnlyAssetHygieneGuard.EndSession();
                    if (!wasDirty)
                        EditorUtility.ClearDirty(qs);
                }
            }

            Assert.That((bool)CiReadOnlyAssetHygieneGuard.BuildAuditReport()["active"], Is.EqualTo(outerWasActive),
                "PushIsolatedTestSession must preserve any active outer CI hygiene session.");
        }

        [Test]
        public void CiReadOnlyAssetHygieneGuard_AuditsProjectSettingsGeneralization_FailClosed()
        {
            UnityEngine.Object[] loaded = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TimeManager.asset");
            if (loaded == null || loaded.Length == 0)
                Assert.Ignore("ProjectSettings/TimeManager.asset not present.");
            UnityEngine.Object tm = loaded[0];
            bool wasDirty = EditorUtility.IsDirty(tm);
            float prevScale = Time.timeScale;
            bool outerWasActive = (bool)CiReadOnlyAssetHygieneGuard.BuildAuditReport()["active"];
            using (CiReadOnlyAssetHygieneGuard.PushIsolatedTestSession())
            {
                try
                {
                    CiReadOnlyAssetHygieneGuard.BeginSession(forceForTests: true);

                    // Round-trip no-op dirty -> cleared.
                    Time.timeScale = prevScale == 1f ? 0.5f : 1f;
                    Time.timeScale = prevScale;
                    EditorUtility.SetDirty(tm);
                    Assert.That(CiReadOnlyAssetHygieneGuard.AuditAndClearCleanProjectSettings("tm-noop"), Is.GreaterThanOrEqualTo(1));
                    Assert.That(EditorUtility.IsDirty(tm), Is.False);

                    // Real mutation -> fail-closed: stays dirty and records projectSettingsViolations.
                    Time.timeScale = prevScale == 1f ? 0.5f : 1f;
                    EditorUtility.SetDirty(tm);
                    Assert.That(CiReadOnlyAssetHygieneGuard.AuditAndClearCleanProjectSettings("tm-mutated"), Is.EqualTo(0));
                    Assert.That(EditorUtility.IsDirty(tm), Is.True);

                    Dictionary<string, object> audit = CiReadOnlyAssetHygieneGuard.BuildAuditReport();
                    var violations = audit["projectSettingsViolations"] as List<string>;
                    Assert.That(violations, Is.Not.Null.And.Not.Empty);
                }
                finally
                {
                    Time.timeScale = prevScale;
                    CiReadOnlyAssetHygieneGuard.EndSession();
                    if (!wasDirty)
                        EditorUtility.ClearDirty(tm);
                }
            }

            Assert.That((bool)CiReadOnlyAssetHygieneGuard.BuildAuditReport()["active"], Is.EqualTo(outerWasActive));
        }

        [Test]
        public void CiGraphicsCapabilityProbe_ResolvesValidOsSessionId()
        {
            int sessionId = CiGraphicsCapabilityProbe.ResolveCurrentSessionId();
            Assert.That(sessionId, Is.GreaterThanOrEqualTo(0));
            if (Environment.UserInteractive && Application.platform == RuntimePlatform.WindowsEditor)
                Assert.That(sessionId, Is.GreaterThan(0), "Interactive Windows Editor must report Win32 SessionId > 0, not Mono's stub 0.");
        }

        [Test]
        public void CreateLayerFilterWithMeta_UsesExactCategoryFilterAndSafeSubtreeCompression()
        {
            var cfg = new CiQualityGateCategoryConfig
            {
                DefaultAssemblyPrefixes = new[] { "Game." },
                GraphicsAssemblyNames = new[] { "Game.Render.Tests.Editor" },
            };

            // 1. Clean tree: Source and Extended must use O(1) categoryNames + assemblyNames (no massive testNames list).
            var cleanRoot = StubTestAdaptor.Suite("root", "root", isAssembly: false,
                StubTestAdaptor.Suite("Game.Core.Tests.Editor.dll", "Game.Core.Tests.Editor.dll", isAssembly: true,
                    StubTestAdaptor.Suite("Game.Tests", "Game.Tests", isAssembly: false,
                        StubTestAdaptor.Suite("SrcFix", "Game.Tests.SrcFix", isAssembly: false,
                            StubTestAdaptor.Leaf("Game.Tests.SrcFix.S1", new[] { cfg.SourceCheckCategory }),
                            StubTestAdaptor.Leaf("Game.Tests.SrcFix.S2", new[] { cfg.SourceCheckCategory })),
                        StubTestAdaptor.Suite("ExtFix", "Game.Tests.ExtFix", isAssembly: false,
                            StubTestAdaptor.Leaf("Game.Tests.ExtFix.E1", Array.Empty<string>()),
                            StubTestAdaptor.Leaf("Game.Tests.ExtFix.E2", Array.Empty<string>())))),
                StubTestAdaptor.Suite("Game.Render.Tests.Editor.dll", "Game.Render.Tests.Editor.dll", isAssembly: true,
                    StubTestAdaptor.Suite("Game.Render.Tests", "Game.Render.Tests", isAssembly: false,
                        StubTestAdaptor.Leaf("Game.Render.Tests.R1", Array.Empty<string>()),
                        StubTestAdaptor.Leaf("Game.Render.Tests.R2", Array.Empty<string>()))));

            Filter srcFilter = CiLayerPartitioner.CreateLayerFilterWithMeta(
                CiLayerPartitioner.SourceLayer, cleanRoot, 0, 1, out int srcTotal, out int srcMatched, new[] { "Game." }, cfg);
            Assert.That(srcTotal, Is.EqualTo(2));
            Assert.That(srcMatched, Is.EqualTo(2));
            Assert.That(srcFilter.testNames, Is.Null);
            CollectionAssert.AreEquivalent(new[] { "Game.Core.Tests.Editor" }, srcFilter.assemblyNames);
            CollectionAssert.Contains(srcFilter.categoryNames, @"^ZGS\.SourceCheck$");
            CollectionAssert.Contains(srcFilter.categoryNames, @"!^ZGS\.SlowEditMode$");

            Filter extFilter = CiLayerPartitioner.CreateLayerFilterWithMeta(
                CiLayerPartitioner.ExtendedLayer, cleanRoot, 0, 1, out int extTotal, out int extMatched, new[] { "Game." }, cfg);
            Assert.That(extTotal, Is.EqualTo(2));
            Assert.That(extMatched, Is.EqualTo(2));
            Assert.That(extFilter.testNames, Is.Null);
            CollectionAssert.AreEquivalent(new[] { "Game.Core.Tests.Editor" }, extFilter.assemblyNames);
            CollectionAssert.Contains(extFilter.categoryNames, @"!^ZGS\.SourceCheck$");
            CollectionAssert.Contains(extFilter.categoryNames, @"!^ZGS\.ReleaseCore$");
            CollectionAssert.Contains(extFilter.categoryNames, @"!^ZGS\.RequiresGraphics$");

            // 2. ExtendedGpu with GraphicsAssemblyNames has no RequiresGraphics category on Game.Render.Tests -> Stage 1 declines,
            // Stage 2 compresses the entire pure assembly to 1 single name ("Game.Render.Tests.Editor.dll").
            Filter gpuFilter = CiLayerPartitioner.CreateLayerFilterWithMeta(
                CiLayerPartitioner.ExtendedGpuLayer, cleanRoot, 0, 1, out int gpuTotal, out int gpuMatched, new[] { "Game." }, cfg);
            Assert.That(gpuTotal, Is.EqualTo(2));
            Assert.That(gpuMatched, Is.EqualTo(2));
            CollectionAssert.AreEquivalent(new[] { "Game.Render.Tests.Editor.dll" }, gpuFilter.testNames);

            // 3. Explicit leaf & duplicate namespace across two assemblies -> Stage 1 declines, Stage 2 refuses to compress
            // duplicate namespace or suite containing Explicit leaf, while cleanly compressing sibling unique fixtures.
            var trickyRoot = StubTestAdaptor.Suite("root", "root", isAssembly: false,
                StubTestAdaptor.Suite("Game.A.Tests.dll", "Game.A.Tests.dll", isAssembly: true,
                    StubTestAdaptor.Suite("Shared.Ns", "Shared.Ns", isAssembly: false,
                        StubTestAdaptor.Suite("PureFixA", "Shared.Ns.PureFixA", isAssembly: false,
                            StubTestAdaptor.Leaf("Shared.Ns.PureFixA.T1", Array.Empty<string>()),
                            StubTestAdaptor.Leaf("Shared.Ns.PureFixA.T2", Array.Empty<string>())))),
                StubTestAdaptor.Suite("Game.B.Tests.dll", "Game.B.Tests.dll", isAssembly: true,
                    StubTestAdaptor.Suite("Shared.Ns", "Shared.Ns", isAssembly: false,
                        StubTestAdaptor.Suite("ExplicitFixB", "Shared.Ns.ExplicitFixB", isAssembly: false,
                            StubTestAdaptor.Leaf("Shared.Ns.ExplicitFixB.Run", Array.Empty<string>()),
                            StubTestAdaptor.Leaf("Shared.Ns.ExplicitFixB.Skip", Array.Empty<string>(), UnityEditor.TestTools.TestRunner.Api.RunState.Explicit)),
                        StubTestAdaptor.Suite("SrcFixB", "Shared.Ns.SrcFixB", isAssembly: false,
                            StubTestAdaptor.Leaf("Shared.Ns.SrcFixB.S1", new[] { cfg.SourceCheckCategory })))));

            Filter trickyExt = CiLayerPartitioner.CreateLayerFilterWithMeta(
                CiLayerPartitioner.ExtendedLayer, trickyRoot, 0, 1, out int tTotal, out int tMatched, new[] { "Game." }, cfg);
            Assert.That(tTotal, Is.EqualTo(3));
            Assert.That(tMatched, Is.EqualTo(3));
            // Game.A.Tests.dll is 100% pure -> compressed to assembly name; Shared.Ns is NOT emitted; ExplicitFixB stays at leaf.
            CollectionAssert.AreEquivalent(
                new[] { "Game.A.Tests.dll", "Shared.Ns.ExplicitFixB.Run" },
                trickyExt.testNames);
            CollectionAssert.DoesNotContain(trickyExt.testNames, "Shared.Ns");
            CollectionAssert.DoesNotContain(trickyExt.testNames, "Shared.Ns.ExplicitFixB");
        }

        [Test]
        public void LayerPartitioner_RejectsCategoryAliasCollision_IsolatesAssemblyLeafIdentities_AndSurfacesNotRunnable()
        {
            // I3: category name colliding with canonical layer name ("Core") or Fast/AgentDefault alias must fail closed.
            var badCfg = new CiQualityGateCategoryConfig { SourceCheckCategory = "Core" };
            Assert.Throws<ArgumentException>(() => CiLayerPartitioner.ValidateCategoryConfig(badCfg));
            Assert.Throws<ArgumentException>(() =>
                CiLayerPartitioner.MatchesLayerCategories(CiLayerPartitioner.CoreLayer, Array.Empty<string>(), badCfg));
            var badAliasCfg = new CiQualityGateCategoryConfig { FastEditModeLayer = "Demo.Source", SourceCheckCategory = "Demo.Source" };
            Assert.Throws<ArgumentException>(() => CiLayerPartitioner.ValidateCategoryConfig(badAliasCfg));
            // R3-F8: Fast/AgentDefault custom alias colliding with a non-Fast canonical layer name ("Core") must fail closed.
            var badCanonicalAliasCfg = new CiQualityGateCategoryConfig { FastEditModeLayer = "Core" };
            Assert.Throws<ArgumentException>(() => CiLayerPartitioner.ValidateCategoryConfig(badCanonicalAliasCfg));
            var badAgentCanonicalAliasCfg = new CiQualityGateCategoryConfig { AgentDefaultEditModeLayer = "Slow" };
            Assert.Throws<ArgumentException>(() => CiLayerPartitioner.ValidateCategoryConfig(badAgentCanonicalAliasCfg));

            // I4: forced per-assembly fallback with cross-selected identical leaf FullNames across two mixed assemblies
            // (A selects X, B selects Y; Explicit leaf disables category fast path) MUST produce separate per-assembly Filters!
            var cfg = new CiQualityGateCategoryConfig { DefaultAssemblyPrefixes = new[] { "Game." } };
            var dupLeafRoot = StubTestAdaptor.Suite("root", "root", isAssembly: false,
                StubTestAdaptor.Suite("Game.A.Tests.dll", "Game.A.Tests.dll", isAssembly: true,
                    StubTestAdaptor.Suite("Shared.F", "Shared.F", isAssembly: false,
                        StubTestAdaptor.Leaf("Shared.F.X", Array.Empty<string>()),
                        StubTestAdaptor.Leaf("Shared.F.Y", new[] { cfg.SourceCheckCategory }),
                        StubTestAdaptor.Leaf("Shared.F.ExpA", Array.Empty<string>(), UnityEditor.TestTools.TestRunner.Api.RunState.Explicit))),
                StubTestAdaptor.Suite("Game.B.Tests.dll", "Game.B.Tests.dll", isAssembly: true,
                    StubTestAdaptor.Suite("Shared.F", "Shared.F", isAssembly: false,
                        StubTestAdaptor.Leaf("Shared.F.X", new[] { cfg.SourceCheckCategory }),
                        StubTestAdaptor.Leaf("Shared.F.Y", Array.Empty<string>()))));

            Filter[] extFilters = CiLayerPartitioner.CreateLayerFiltersWithIdentities(
                CiLayerPartitioner.ExtendedLayer, dupLeafRoot, 0, 1,
                out int extTotal, out int extMatched, out Dictionary<string, int> expectedIds, out string strategy,
                new[] { "Game." }, cfg);
            Assert.That(extTotal, Is.EqualTo(2));
            Assert.That(extMatched, Is.EqualTo(2));
            Assert.That(strategy, Is.EqualTo("per-assembly-fallback"));
            Assert.That(extFilters.Length, Is.EqualTo(2));
            Filter filterA = extFilters.Single(f => f.assemblyNames != null && f.assemblyNames.SequenceEqual(new[] { "Game.A.Tests" }));
            Filter filterB = extFilters.Single(f => f.assemblyNames != null && f.assemblyNames.SequenceEqual(new[] { "Game.B.Tests" }));
            CollectionAssert.AreEquivalent(new[] { "Shared.F.X" }, filterA.testNames);
            CollectionAssert.AreEquivalent(new[] { "Shared.F.Y" }, filterB.testNames);
            Assert.That(expectedIds.ContainsKey(CiLayerPartitioner.BuildLeafIdentityKey("Game.A.Tests", "Shared.F.X")), Is.True);
            Assert.That(expectedIds.ContainsKey(CiLayerPartitioner.BuildLeafIdentityKey("Game.B.Tests", "Shared.F.Y")), Is.True);
            Assert.That(expectedIds.ContainsKey(CiLayerPartitioner.BuildLeafIdentityKey("Game.B.Tests", "Shared.F.X")), Is.False);

            // I4 runtime parity + deterministic SHA-256 multiset digest
            var wrongActual = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                [CiLayerPartitioner.BuildLeafIdentityKey("Game.B.Tests", "Shared.F.X")] = 1,
                [CiLayerPartitioner.BuildLeafIdentityKey("Game.B.Tests", "Shared.F.Y")] = 1,
            };
            string mismatch = CiQualityGateRunner.CompareLeafIdentityMultisetsForTests(expectedIds, wrongActual);
            Assert.That(mismatch, Does.Contain("Leaf identity mismatch"));
            Assert.That(CiQualityGateRunner.CompareLeafIdentityMultisetsForTests(expectedIds, expectedIds), Is.Empty);
            string hExp = CiLayerPartitioner.ComputeMultisetSha256(expectedIds);
            string hWrong = CiLayerPartitioner.ComputeMultisetSha256(wrongActual);
            Assert.That(hExp.Length, Is.EqualTo(64));
            Assert.That(hExp, Is.Not.EqualTo(hWrong));

            // I5: NotRunnable leaf must increment notRunnableCount and break partitionInvariantHolds.
            var nrRoot = StubTestAdaptor.Suite("root", "root", isAssembly: false,
                StubTestAdaptor.Suite("Game.Core.Tests.dll", "Game.Core.Tests.dll", isAssembly: true,
                    StubTestAdaptor.Leaf("Game.Core.Tests.Ok", Array.Empty<string>()),
                    StubTestAdaptor.Leaf("Game.Core.Tests.Bad", Array.Empty<string>(), UnityEditor.TestTools.TestRunner.Api.RunState.NotRunnable)));
            Dictionary<string, object> cov = CiLayerPartitioner.CollectDiscoveryCoverage(nrRoot, new[] { "Game." }, cfg);
            Assert.That(cov["notRunnableCount"], Is.EqualTo(1));
            Assert.That(cov["partitionInvariantHolds"], Is.EqualTo(false));

            // I11b: case-variant duplicate mode keys in config (ExtendedGpu + extendedgpu) must fail closed!
            string tempDir = Path.Combine(Path.GetTempPath(), "ze-ci-case-dup-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string caseDupCfg = Path.Combine(tempDir, "dup.json");
                File.WriteAllText(caseDupCfg,
                    "{\"profiles\":{\"extendedgpu\":{\"profileName\":\"ExtendedGpu\",\"layers\":[\"ExtendedGpu\"]}," +
                    "\"ExtendedGpu\":{\"profileName\":\"ExtendedGpu\",\"layers\":[\"ExtendedGpu\"]}}}");
                Assert.Throws<InvalidOperationException>(() => CiQualityGateRunner.ResolveProfilePlan("ExtendedGpu", caseDupCfg));
            }
            finally
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, true);
            }

            // I14: UVCS crash-recovery journal restores pre-CI EditorPrefs when prior CI process was force-killed!
            string journalPath = Path.Combine(Path.GetTempPath(), "ze-ci-uvcs-journal-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                CiBatchUvcsGuard.WriteJournal(journalPath, new CiBatchUvcsGuard.UvcsPrefsJournal
                {
                    OwnerPid = 999999,
                    OwnerStartTicksUtc = 123456789L,
                    CurrentKey = "test_UVCSPluginIsEnabled",
                    HadCurrentKey = true,
                    PrevCurrentValue = true,
                    MutatedCurrentKey = true,
                    LegacyKey = "test_PlasticPluginIsEnabled",
                    HadLegacyKey = false,
                    PrevLegacyValue = false,
                    MutatedLegacyKey = true,
                });
                var restored = new List<(string key, bool had, bool val)>();
                bool recovered = CiBatchUvcsGuard.RecoverOrphanedJournalIfOwnerDead(
                    journalPath,
                    isAliveProbe: (_, __) => false,
                    restorePrefAction: (k, h, v) => restored.Add((k, h, v)));
                Assert.That(recovered, Is.True);
                Assert.That(File.Exists(journalPath), Is.False);
                Assert.That(restored.Count, Is.EqualTo(2));
                Assert.That(restored[0], Is.EqualTo(("test_UVCSPluginIsEnabled", true, true)));
                Assert.That(restored[1], Is.EqualTo(("test_PlasticPluginIsEnabled", false, false)));

                // R3-F2: Same-PID domain reload must re-attach existing journal baseline; other live PID must be rejected;
                // WriteJournal must return false on unwriteable path.
                var reloadJournal = new CiBatchUvcsGuard.UvcsPrefsJournal
                {
                    OwnerPid = 4242,
                    OwnerStartTicksUtc = 777777L,
                    CurrentKey = "k_cur",
                    HadCurrentKey = true,
                    PrevCurrentValue = true,
                    MutatedCurrentKey = true,
                    LegacyKey = "k_leg",
                    HadLegacyKey = false,
                    PrevLegacyValue = false,
                    MutatedLegacyKey = true,
                };
                bool inheritedSelf = CiBatchUvcsGuard.TryResolveBaselineFromJournal(
                    reloadJournal, 4242, 777777L, "k_cur", "k_leg",
                    isAliveProbe: (_, __) => true,
                    out bool reattachedSelf, out bool otherLive1);
                Assert.That(inheritedSelf, Is.True);
                Assert.That(reattachedSelf, Is.True);
                Assert.That(otherLive1, Is.False);

                bool inheritedOther = CiBatchUvcsGuard.TryResolveBaselineFromJournal(
                    reloadJournal, 9999, 888888L, "k_cur", "k_leg",
                    isAliveProbe: (_, __) => true,
                    out bool reattachedOther, out bool otherLive2);
                Assert.That(inheritedOther, Is.False);
                Assert.That(reattachedOther, Is.False);
                Assert.That(otherLive2, Is.True);

                Assert.That(CiBatchUvcsGuard.WriteJournal(string.Empty, reloadJournal), Is.False);
            }
            finally
            {
                if (File.Exists(journalPath))
                    File.Delete(journalPath);
            }
        }

        [Test]
        public void ProgressRecorder_BufferedStreamWritesExactNdjsonAndFlushesOnComplete()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ze-ci-progress-buf-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var now = DateTime.UtcNow;
                string progressPath;
                using (var recorder = new CiTestProgressRecorder("Extended", tempDir))
                {
                    progressPath = recorder.ProgressPath;
                    for (int i = 0; i < 50; i++)
                    {
                        string name = $"Demo.Tests.FastFixture.Case{i}";
                        recorder.RecordStarted(name, "Demo.Tests.dll", "Unclassified", now);
                        recorder.RecordFinished(name, "Demo.Tests.dll", "Unclassified", now, 0.001d, i == 49 ? "Failed" : "Passed");
                    }
                    recorder.Complete();
                    Assert.That(recorder.Failure, Is.Null.Or.Empty);
                }
                string[] lines = File.ReadAllLines(progressPath);
                Assert.That(lines.Length, Is.EqualTo(100));
                StringAssert.Contains("\"eventType\":\"started\"", lines[0]);
                StringAssert.Contains("\"resultState\":\"Failed\"", lines[99]);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, true);
            }
        }

        [Test]
        public void ProgressRecorder_SupportsCustomStemResolver_AndImmediateAutoFlushForCrashTails()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ze-ci-progress-" + Guid.NewGuid().ToString("N"));
            try
            {
                Func<string, string> resolver = layer =>
                    string.Equals(layer, "POB.AgentDefaultEditMode", StringComparison.OrdinalIgnoreCase)
                        ? "FastEditMode"
                        : null;

                Assert.That(CiTestProgressRecorder.GetArtifactStem("POB.AgentDefaultEditMode", resolver), Is.EqualTo("FastEditMode"));
                Assert.That(CiTestProgressRecorder.GetArtifactStem("Source", resolver), Is.EqualTo("SourceCheck"));

                using var recorder = new CiTestProgressRecorder(
                    "POB.AgentDefaultEditMode",
                    tempDir,
                    customStemResolver: resolver,
                    autoFlushEachEvent: true);

                Assert.That(Path.GetFileName(recorder.ProgressPath), Is.EqualTo("FastEditMode.progress.ndjson"));
                recorder.RecordStarted("Example.Suite.Case1", "Example.Tests.dll", "Unclassified", DateTime.UtcNow);
                recorder.RecordStarted("Example.Suite.Case2", "Example.Tests.dll", "Unclassified", DateTime.UtcNow);

                using var stream = new FileStream(recorder.ProgressPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                string[] lines = reader.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                Assert.That(lines, Has.Length.EqualTo(2));
                StringAssert.Contains("Example.Suite.Case2", lines[1]);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, true);
            }
        }

        private sealed class StubTestAdaptor : ITestAdaptor
        {
            public static StubTestAdaptor Suite(string name, string fullName, bool isAssembly, params StubTestAdaptor[] children)
            {
                var node = new StubTestAdaptor
                {
                    Name = name,
                    FullName = fullName,
                    IsSuite = true,
                    IsTestAssembly = isAssembly,
                    HasChildren = children != null && children.Length > 0,
                    Children = children ?? Array.Empty<ITestAdaptor>(),
                    Categories = Array.Empty<string>(),
                    RunState = UnityEditor.TestTools.TestRunner.Api.RunState.Runnable,
                    ChildIndex = -1,
                };
                foreach (StubTestAdaptor child in children)
                    child.Parent = node;
                return node;
            }

            public static StubTestAdaptor Leaf(
                string fullName,
                string[] categories,
                UnityEditor.TestTools.TestRunner.Api.RunState runState = UnityEditor.TestTools.TestRunner.Api.RunState.Runnable)
            {
                return new StubTestAdaptor
                {
                    Name = fullName.Split('.').Last(),
                    FullName = fullName,
                    IsSuite = false,
                    IsTestAssembly = false,
                    HasChildren = false,
                    Children = Array.Empty<ITestAdaptor>(),
                    Categories = categories ?? Array.Empty<string>(),
                    RunState = runState,
                    ChildIndex = -1,
                };
            }

            public string Id => FullName;
            public string Name { get; set; }
            public string FullName { get; set; }
            public int TestCaseCount => HasChildren ? Children.Sum(c => c.TestCaseCount) : 1;
            public bool HasChildren { get; set; }
            public bool IsSuite { get; set; }
            public IEnumerable<ITestAdaptor> Children { get; set; }
            public ITestAdaptor Parent { get; set; }
            public int TestCaseTimeout => 0;
            public ITypeInfo TypeInfo => null;
            public IMethodInfo Method => null;
            public string[] Categories { get; set; }
            public bool IsTestAssembly { get; set; }
            public UnityEditor.TestTools.TestRunner.Api.RunState RunState { get; set; }
            public string Description => string.Empty;
            public string SkipReason => string.Empty;
            public string ParentId => Parent?.Id;
            public string ParentFullName => Parent?.FullName;
            public string UniqueName => FullName;
            public string ParentUniqueName => Parent?.UniqueName;
            public int ChildIndex { get; set; }
            public TestMode TestMode => TestMode.EditMode;
            public object[] Arguments => Array.Empty<object>();
            public TNode ToXml() => new TNode("test");
        }
    }
}
