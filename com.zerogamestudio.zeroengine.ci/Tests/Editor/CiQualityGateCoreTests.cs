using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEditor;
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
    }
}
