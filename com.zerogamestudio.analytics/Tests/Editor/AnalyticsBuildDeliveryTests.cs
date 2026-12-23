using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using NUnit.Framework;
using UnityEditor.Build;
using UnityEngine;
using ZGS.Analytics.Editor;

namespace ZGS.Analytics.Tests.Editor
{
    public sealed class AnalyticsBuildDeliveryTests
    {
        private ZGSAnalyticsConfig config;
        private string tempDir;

        private static void InvokeBootstrap(string method)
        {
            typeof(AnalyticsBootstrap)
                .GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, null);
        }

        [SetUp]
        public void SetUp()
        {
            InvokeBootstrap("ResetStartup");
            config = ScriptableObject.CreateInstance<ZGSAnalyticsConfig>();
            config.EnableAnalytics = true;
            config.appId = "POB";
            config.zgsServerUrl = "https://upload.zerogamestudio.com/";
            config.zgsSecret = "synthetic-legacy";
            config.zgsUploadSecret = "synthetic-upload";
            config.canaryUploadSecret = "synthetic-canary";
            config.debugMode = false;
            tempDir = Path.Combine(Path.GetTempPath(), "ZGSAnalyticsBuildDeliveryTest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
        }

        [TearDown]
        public void TearDown()
        {
            Application.quitting -= AnalyticsService.Shutdown;
            AnalyticsService.Shutdown();
            AnalyticsBuildDelivery.SetActiveBuildEventCredential(null);
            InvokeBootstrap("ResetStartup");
            AnalyticsConfig.ServerUrl = null;
            UnityEngine.Object.DestroyImmediate(config);
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }

        [Test]
        public void AppIdNormalizationAndPaths_RejectTraversalAndNormalizeToLowercase()
        {
            Assert.AreEqual("pob", AnalyticsBuildDelivery.NormalizeAppIdForPath("POB"));
            Assert.AreEqual("pob/analytics-v2.key", AnalyticsBuildDelivery.GetCredentialAssetPath("POB"));
            Assert.AreEqual("lls_game-2/analytics-v2.key", AnalyticsBuildDelivery.GetCredentialAssetPath(" LLS_Game-2 "));
            string hostPath = AnalyticsBuildDelivery.GetDefaultHostCredentialPath("POB", tempDir);
            Assert.AreEqual(Path.Combine(tempDir, ".config", "zerogamestudio", "pob", "analytics-v2.key"), hostPath);

            foreach (string invalid in new[] { null, "", "  ", "../pob", "a/b", "a\\b", "pob.v2", "pob space", new string('a', 65) })
            {
                Assert.IsNull(AnalyticsBuildDelivery.NormalizeAppIdForPath(invalid), invalid ?? "<null>");
                Assert.IsNull(AnalyticsBuildDelivery.GetCredentialAssetPath(invalid), invalid ?? "<null>");
            }
        }

        [Test]
        public void BuildPurposeParsingAndCliResolution_DefaultOffAndFailClosed()
        {
            Assert.IsTrue(AnalyticsBuildDelivery.TryParsePurpose("Off", out var parsed));
            Assert.AreEqual(AnalyticsBuildPurpose.Off, parsed);
            Assert.IsTrue(AnalyticsBuildDelivery.TryParsePurpose("advisoryonly", out parsed));
            Assert.AreEqual(AnalyticsBuildPurpose.AdvisoryOnly, parsed);
            Assert.IsTrue(AnalyticsBuildDelivery.TryParsePurpose(" Release ", out parsed));
            Assert.AreEqual(AnalyticsBuildPurpose.Release, parsed);

            foreach (string invalid in new[] { null, "", "   ", "0", "1", "2", "dev", "prod" })
            {
                Assert.IsFalse(AnalyticsBuildDelivery.TryParsePurpose(invalid, out parsed), invalid ?? "<null>");
                Assert.AreEqual(AnalyticsBuildPurpose.Off, parsed);
                Assert.AreEqual(AnalyticsBuildPurpose.Off, AnalyticsBuildDelivery.ParsePurposeOrDefault(invalid));
            }

            var empty = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Assert.AreEqual(AnalyticsBuildPurpose.Off, AnalyticsBuildDelivery.ResolvePurposeFromArgs(empty, false));
            Assert.AreEqual(AnalyticsBuildPurpose.Off, AnalyticsBuildDelivery.ResolvePurposeFromArgs(empty, true));

            var advisory = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["analyticsPurpose"] = "AdvisoryOnly" };
            Assert.AreEqual(AnalyticsBuildPurpose.AdvisoryOnly, AnalyticsBuildDelivery.ResolvePurposeFromArgs(advisory, false));
            Assert.Throws<ArgumentException>(() => AnalyticsBuildDelivery.ResolvePurposeFromArgs(advisory, true));

            var release = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["analyticsPurpose"] = "release" };
            Assert.AreEqual(AnalyticsBuildPurpose.Release, AnalyticsBuildDelivery.ResolvePurposeFromArgs(release, false));
            Assert.Throws<ArgumentException>(() => AnalyticsBuildDelivery.ResolvePurposeFromArgs(release, true));

            var bad = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["analyticsPurpose"] = "2" };
            Assert.Throws<ArgumentException>(() => AnalyticsBuildDelivery.ResolvePurposeFromArgs(bad, false));
        }

        [Test]
        public void RuntimePurposePolicies_ForceOffInEditorAndDebugBuilds()
        {
            Assert.AreEqual(AnalyticsBuildPurpose.Off, AnalyticsBuildDelivery.ResolveRuntimePurpose(true, false, AnalyticsBuildPurpose.Release));
            Assert.AreEqual(AnalyticsBuildPurpose.Off, AnalyticsBuildDelivery.ResolveRuntimePurpose(false, true, AnalyticsBuildPurpose.Release));
            Assert.AreEqual(AnalyticsBuildPurpose.Off, AnalyticsBuildDelivery.ResolveRuntimePurpose(false, true, AnalyticsBuildPurpose.AdvisoryOnly));
            Assert.AreEqual(AnalyticsBuildPurpose.Off, AnalyticsBuildDelivery.ResolveRuntimePurpose(false, false, (AnalyticsBuildPurpose)99));
            Assert.AreEqual(AnalyticsBuildPurpose.AdvisoryOnly, AnalyticsBuildDelivery.ResolveRuntimePurpose(false, false, AnalyticsBuildPurpose.AdvisoryOnly));
            Assert.AreEqual(AnalyticsBuildPurpose.Release, AnalyticsBuildDelivery.ResolveRuntimePurpose(false, false, AnalyticsBuildPurpose.Release));

            Assert.IsFalse(AnalyticsBuildDelivery.AllowsNormalEventDelivery(AnalyticsBuildPurpose.Off));
            Assert.IsFalse(AnalyticsBuildDelivery.AllowsNormalEventDelivery(AnalyticsBuildPurpose.AdvisoryOnly));
            Assert.IsTrue(AnalyticsBuildDelivery.AllowsNormalEventDelivery(AnalyticsBuildPurpose.Release));

            Assert.IsFalse(AnalyticsBuildDelivery.AllowsAdvisoryBatch(AnalyticsBuildPurpose.Off));
            Assert.IsTrue(AnalyticsBuildDelivery.AllowsAdvisoryBatch(AnalyticsBuildPurpose.AdvisoryOnly));
            Assert.IsTrue(AnalyticsBuildDelivery.AllowsAdvisoryBatch(AnalyticsBuildPurpose.Release));
        }

        [Test]
        public void BuildProcessor_DefaultsOffStampsIsolatedSnapshotsAndValidatesDedicatedCredential()
        {
            Assert.AreEqual(AnalyticsBuildPurpose.Off, AnalyticsBuildPurposeBuildProcessor.ActiveBuildPurpose);
            Assert.AreEqual(-10, new AnalyticsBuildPurposeBuildProcessor().callbackOrder);

            // Normal LIFO nested scopes restore cleanly.
            using (AnalyticsBuildPurposeBuildProcessor.BeginBuildScope(AnalyticsBuildPurpose.Release))
            {
                Assert.AreEqual(AnalyticsBuildPurpose.Release, AnalyticsBuildPurposeBuildProcessor.ActiveBuildPurpose);
                using (AnalyticsBuildPurposeBuildProcessor.BeginBuildScope(AnalyticsBuildPurpose.AdvisoryOnly))
                {
                    Assert.AreEqual(AnalyticsBuildPurpose.AdvisoryOnly, AnalyticsBuildPurposeBuildProcessor.ActiveBuildPurpose);
                }
                Assert.AreEqual(AnalyticsBuildPurpose.Release, AnalyticsBuildPurposeBuildProcessor.ActiveBuildPurpose);
            }
            Assert.AreEqual(AnalyticsBuildPurpose.Off, AnalyticsBuildPurposeBuildProcessor.ActiveBuildPurpose);

            // Out-of-order disposal must fail closed to Off (never leak Release).
            var outer = AnalyticsBuildPurposeBuildProcessor.BeginBuildScope(AnalyticsBuildPurpose.Release);
            var inner = AnalyticsBuildPurposeBuildProcessor.BeginBuildScope(AnalyticsBuildPurpose.Off);
            outer.Dispose();
            Assert.AreEqual(AnalyticsBuildPurpose.Off, AnalyticsBuildPurposeBuildProcessor.ActiveBuildPurpose);
            inner.Dispose();
            Assert.AreEqual(AnalyticsBuildPurpose.Off, AnalyticsBuildPurposeBuildProcessor.ActiveBuildPurpose);

            // Disposing a nested inner Release scope must immediately scrub its snapshot and clear active credential even while outer Off scope remains open.
            string nestedSnap = Path.Combine(tempDir, "nested-inner-snap");
            Directory.CreateDirectory(nestedSnap);
            File.WriteAllBytes(Path.Combine(nestedSnap, "analytics-v2.key"), Encoding.ASCII.GetBytes("synthetic-nested-secret"));
            using (AnalyticsBuildPurposeBuildProcessor.BeginBuildScope(AnalyticsBuildPurpose.Off))
            {
                using (AnalyticsBuildPurposeBuildProcessor.BeginBuildScope(AnalyticsBuildPurpose.Release))
                {
                    AnalyticsBuildPurposeBuildProcessor.RegisterSnapshotForCurrentScope(nestedSnap, "synthetic-nested-secret");
                    Assert.IsTrue(AnalyticsBuildDelivery.HasActiveBuildEventCredential);
                }
                Assert.IsFalse(AnalyticsBuildDelivery.HasActiveBuildEventCredential);
                Assert.IsFalse(Directory.Exists(nestedSnap));
                Assert.AreEqual(AnalyticsBuildPurpose.Off, AnalyticsBuildPurposeBuildProcessor.ActiveBuildPurpose);
            }

            string streamingAssetsDir = Path.Combine(tempDir, "StreamingAssets");
            string validKey = Path.Combine(tempDir, "valid.key");
            File.WriteAllBytes(validKey, Encoding.ASCII.GetBytes("synthetic-dedicated-v2"));
            string legacyKey = Path.Combine(tempDir, "legacy.key");
            File.WriteAllBytes(legacyKey, Encoding.ASCII.GetBytes(config.zgsSecret));
            string uploadKey = Path.Combine(tempDir, "upload.key");
            File.WriteAllBytes(uploadKey, Encoding.ASCII.GetBytes(config.zgsUploadSecret));
            string canaryKey = Path.Combine(tempDir, "canary.key");
            File.WriteAllBytes(canaryKey, Encoding.ASCII.GetBytes(config.canaryUploadSecret));
            string badKey = Path.Combine(tempDir, "bad.key");
            File.WriteAllBytes(badKey, Encoding.ASCII.GetBytes("bad key\n"));
            string missingKey = Path.Combine(tempDir, "missing.key");

            // Off stamps "Off" into isolated snapshot and skips reading/embedding key even when a valid key exists.
            string offSnap = Path.Combine(tempDir, "snap-off");
            AnalyticsBuildPurposeBuildProcessor.PrepareBuildInputs(
                config, AnalyticsBuildPurpose.Off, isDevelopmentBuild: false, validKey, offSnap, streamingAssetsDir,
                out string outPurpose, out string outKey, out string outAsset, out string validated);
            Assert.AreEqual(Path.Combine(offSnap, "build-purpose.txt"), outPurpose);
            Assert.AreEqual("Off", File.ReadAllText(outPurpose, Encoding.UTF8));
            Assert.IsNull(outKey);
            Assert.IsNull(outAsset);
            Assert.IsNull(validated);

            // Off succeeds even when key file does not exist.
            string devSnap = Path.Combine(tempDir, "snap-dev");
            AnalyticsBuildPurposeBuildProcessor.PrepareBuildInputs(
                config, AnalyticsBuildPurpose.Off, isDevelopmentBuild: true, missingKey, devSnap, streamingAssetsDir,
                out outPurpose, out outKey, out outAsset, out validated);
            Assert.AreEqual("Off", File.ReadAllText(outPurpose, Encoding.UTF8));
            Assert.IsNull(outKey);

            // Checked-in StreamingAssets key is blocked on Off / Development builds even if config is null or appId differs.
            string checkedInKey = Path.Combine(streamingAssetsDir, "old_app", "analytics-v2.key");
            Directory.CreateDirectory(Path.GetDirectoryName(checkedInKey));
            File.WriteAllBytes(checkedInKey, Encoding.ASCII.GetBytes("leaked-key-value"));
            Assert.Throws<BuildFailedException>(() => AnalyticsBuildPurposeBuildProcessor.PrepareBuildInputs(
                null, AnalyticsBuildPurpose.Off, isDevelopmentBuild: false, missingKey, Path.Combine(tempDir, "snap-leak"), streamingAssetsDir,
                out _, out _, out _, out _));
            // Release and AdvisoryOnly must ALSO reject any checked-in analytics-v2.key (including foreign appId).
            Assert.Throws<BuildFailedException>(() => AnalyticsBuildPurposeBuildProcessor.PrepareBuildInputs(
                config, AnalyticsBuildPurpose.Release, isDevelopmentBuild: false, validKey, Path.Combine(tempDir, "snap-leak-rel"), streamingAssetsDir,
                out _, out _, out _, out _));
            Assert.Throws<BuildFailedException>(() => AnalyticsBuildPurposeBuildProcessor.PrepareBuildInputs(
                config, AnalyticsBuildPurpose.AdvisoryOnly, isDevelopmentBuild: false, validKey, Path.Combine(tempDir, "snap-leak-adv"), streamingAssetsDir,
                out _, out _, out _, out _));
            File.Delete(checkedInKey);

            // Development builds fail closed for AdvisoryOnly and Release.
            Assert.Throws<BuildFailedException>(() => AnalyticsBuildPurposeBuildProcessor.PrepareBuildInputs(
                config, AnalyticsBuildPurpose.AdvisoryOnly, isDevelopmentBuild: true, validKey, Path.Combine(tempDir, "snap-dev-adv"), streamingAssetsDir,
                out _, out _, out _, out _));
            Assert.Throws<BuildFailedException>(() => AnalyticsBuildPurposeBuildProcessor.PrepareBuildInputs(
                config, AnalyticsBuildPurpose.Release, isDevelopmentBuild: true, validKey, Path.Combine(tempDir, "snap-dev-rel"), streamingAssetsDir,
                out _, out _, out _, out _));

            // AdvisoryOnly and Release write isolated validated snapshots (immune to host TOCTOU) and reject legacy/upload/canary reuse.
            foreach (var active in new[] { AnalyticsBuildPurpose.AdvisoryOnly, AnalyticsBuildPurpose.Release })
            {
                string activeSnap = Path.Combine(tempDir, "snap-" + active);
                AnalyticsBuildPurposeBuildProcessor.PrepareBuildInputs(
                    config, active, isDevelopmentBuild: false, validKey, activeSnap, streamingAssetsDir,
                    out outPurpose, out outKey, out outAsset, out validated);
                Assert.AreEqual(active.ToString(), File.ReadAllText(outPurpose, Encoding.UTF8));
                Assert.AreEqual(Path.Combine(activeSnap, "analytics-v2.key"), outKey);
                Assert.AreNotEqual(validKey, outKey, "Unity must package the isolated validated snapshot, not the raw host path.");
                Assert.AreEqual("pob/analytics-v2.key", outAsset);
                Assert.AreEqual("synthetic-dedicated-v2", validated);

                // Mutating host file after validation does not alter the snapshotted bytes.
                File.WriteAllBytes(validKey, Encoding.ASCII.GetBytes("mutated-after-validation"));
                Assert.AreEqual("synthetic-dedicated-v2", File.ReadAllText(outKey, Encoding.ASCII));
                File.WriteAllBytes(validKey, Encoding.ASCII.GetBytes("synthetic-dedicated-v2"));

                // Active validated event credential matcher compares without exposing raw secrets.
                AnalyticsBuildDelivery.SetActiveBuildEventCredential(validated);
                Assert.IsTrue(AnalyticsBuildDelivery.HasActiveBuildEventCredential);
                Assert.IsTrue(AnalyticsBuildDelivery.MatchesActiveBuildEventCredential("synthetic-dedicated-v2"));
                Assert.IsFalse(AnalyticsBuildDelivery.MatchesActiveBuildEventCredential("other-upload-secret"));
                AnalyticsBuildDelivery.SetActiveBuildEventCredential(null);
                Assert.IsFalse(AnalyticsBuildDelivery.HasActiveBuildEventCredential);

                Assert.Throws<BuildFailedException>(() => AnalyticsBuildPurposeBuildProcessor.PrepareBuildInputs(
                    config, active, isDevelopmentBuild: false, missingKey, Path.Combine(tempDir, "snap-miss-" + active), streamingAssetsDir, out _, out _, out _, out _));
                Assert.Throws<BuildFailedException>(() => AnalyticsBuildPurposeBuildProcessor.PrepareBuildInputs(
                    config, active, isDevelopmentBuild: false, badKey, Path.Combine(tempDir, "snap-bad-" + active), streamingAssetsDir, out _, out _, out _, out _));
                Assert.Throws<BuildFailedException>(() => AnalyticsBuildPurposeBuildProcessor.PrepareBuildInputs(
                    config, active, isDevelopmentBuild: false, legacyKey, Path.Combine(tempDir, "snap-leg-" + active), streamingAssetsDir, out _, out _, out _, out _));
                Assert.Throws<BuildFailedException>(() => AnalyticsBuildPurposeBuildProcessor.PrepareBuildInputs(
                    config, active, isDevelopmentBuild: false, uploadKey, Path.Combine(tempDir, "snap-up-" + active), streamingAssetsDir, out _, out _, out _, out _));
                Assert.Throws<BuildFailedException>(() => AnalyticsBuildPurposeBuildProcessor.PrepareBuildInputs(
                    config, active, isDevelopmentBuild: false, canaryKey, Path.Combine(tempDir, "snap-can-" + active), streamingAssetsDir, out _, out _, out _, out _));

                // Missing or non-HTTPS zgsServerUrl must fail closed when EnableAnalytics=true.
                string savedUrl = config.zgsServerUrl;
                foreach (string badUrl in new[] { null, "", "   ", "http://upload.zerogamestudio.com", "not-a-url" })
                {
                    config.zgsServerUrl = badUrl;
                    Assert.Throws<BuildFailedException>(() => AnalyticsBuildPurposeBuildProcessor.PrepareBuildInputs(
                        config, active, isDevelopmentBuild: false, validKey, Path.Combine(tempDir, "snap-url-" + active), streamingAssetsDir, out _, out _, out _, out _));
                }
                config.zgsServerUrl = savedUrl;
            }

            // Orphaned snapshot sweep scrubs only exact p<pid>-<32hex> dirs with allowlisted files; skips unrelated/non-hex/unexpected files.
            string orphanRoot = Path.Combine(tempDir, "orphan-root");
            string deadDir = Path.Combine(orphanRoot, "p999991-0123456789abcdef0123456789abcdef");
            string liveDir = Path.Combine(orphanRoot, "p999992-fedcba9876543210fedcba9876543210");
            string badNameDir = Path.Combine(orphanRoot, "p999991-not-a-guid");
            string unexpectedFileDir = Path.Combine(orphanRoot, "p999991-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
            Directory.CreateDirectory(deadDir);
            Directory.CreateDirectory(liveDir);
            Directory.CreateDirectory(badNameDir);
            Directory.CreateDirectory(unexpectedFileDir);
            File.WriteAllBytes(Path.Combine(deadDir, "analytics-v2.key"), Encoding.ASCII.GetBytes("dead-secret-value"));
            File.WriteAllBytes(Path.Combine(liveDir, "analytics-v2.key"), Encoding.ASCII.GetBytes("live-secret-value"));
            File.WriteAllBytes(Path.Combine(badNameDir, "analytics-v2.key"), Encoding.ASCII.GetBytes("keep-non-guid"));
            File.WriteAllBytes(Path.Combine(unexpectedFileDir, "notes.txt"), Encoding.ASCII.GetBytes("keep-unrelated"));
            AnalyticsBuildPurposeBuildProcessor.SweepOrphanedSnapshotDirs(orphanRoot, pid => pid == 999992);
            Assert.IsFalse(Directory.Exists(deadDir));
            Assert.IsTrue(Directory.Exists(liveDir));
            Assert.IsTrue(Directory.Exists(badNameDir));
            Assert.IsTrue(Directory.Exists(unexpectedFileDir));
        }

        [Test]
        public void ApplyPackagedBuildDelivery_EnforcesReleaseOnlyAndPreventsLegacyFallback()
        {
            // Missing or Off or AdvisoryOnly disables event delivery without falling back to config.zgsSecret.
            foreach (string rawPurpose in new[] { null, "", "Off", "AdvisoryOnly", "bogus" })
            {
                InvokeBootstrap("ResetStartup");
                int keyReads = 0;
                AnalyticsBootstrap.ApplyPackagedBuildDelivery(
                    config,
                    isEditor: false,
                    isDebugBuild: false,
                    purposeReader: () => rawPurpose,
                    credentialReader: _ => { keyReads++; return "synthetic-dedicated-v2"; });
                AnalyticsBootstrap.ConfigureServer(config, editor: false);

                Assert.IsFalse(AnalyticsBootstrap.IsEventDeliveryEnabled, rawPurpose ?? "<null>");
                Assert.IsNull(AnalyticsConfig.Secret, rawPurpose ?? "<null>");
                Assert.AreEqual("synthetic-upload", AnalyticsConfig.UploadSecret);
                Assert.AreEqual(0, keyReads, "Non-Release builds must not read packaged key.");
            }

            // Debug build forces Off even if packaged purpose says Release.
            InvokeBootstrap("ResetStartup");
            AnalyticsBootstrap.ApplyPackagedBuildDelivery(
                config,
                isEditor: false,
                isDebugBuild: true,
                purposeReader: () => "Release",
                credentialReader: _ => "synthetic-dedicated-v2");
            AnalyticsBootstrap.ConfigureServer(config, editor: false);
            Assert.AreEqual(AnalyticsBuildPurpose.Off, AnalyticsBootstrap.RuntimeBuildPurpose);
            Assert.IsFalse(AnalyticsBootstrap.IsEventDeliveryEnabled);

            // Release with valid dedicated credential enables event delivery.
            InvokeBootstrap("ResetStartup");
            AnalyticsBootstrap.ApplyPackagedBuildDelivery(
                config,
                isEditor: false,
                isDebugBuild: false,
                purposeReader: () => "Release",
                credentialReader: appId => appId == "POB" ? "synthetic-dedicated-v2" : null);
            AnalyticsBootstrap.ConfigureServer(config, editor: false);
            Assert.AreEqual(AnalyticsBuildPurpose.Release, AnalyticsBootstrap.RuntimeBuildPurpose);
            Assert.IsTrue(AnalyticsBootstrap.IsEventDeliveryEnabled);
            Assert.AreEqual("synthetic-dedicated-v2", AnalyticsConfig.Secret);

            // Release with missing or legacy credential fails closed without falling back to zgsSecret.
            InvokeBootstrap("ResetStartup");
            UnityEngine.TestTools.LogAssert.Expect(LogType.Warning,
                "[ZGS.Analytics] Analytics v2 player credential unavailable for Release build.");
            AnalyticsBootstrap.ApplyPackagedBuildDelivery(
                config,
                isEditor: false,
                isDebugBuild: false,
                purposeReader: () => "Release",
                credentialReader: _ => config.zgsSecret);
            AnalyticsBootstrap.ConfigureServer(config, editor: false);
            Assert.IsFalse(AnalyticsBootstrap.IsEventDeliveryEnabled);
            Assert.IsNull(AnalyticsConfig.Secret);
        }

        [Test]
        public void AdvisoryBatch_AllowsOnlyIsolatedNonDebugAdvisoryOrReleaseWithDedicatedCredential()
        {
            byte[] body = Encoding.UTF8.GetBytes("{}");
            int reads = 0;
            Func<string> reader = () => { reads++; return "synthetic-dedicated-v2"; };

            Assert.IsNull(AnalyticsBuildDelivery.CreateAdvisoryBatch(config, body));
            Assert.IsNull(AnalyticsBuildDelivery.CreateAdvisoryBatchForPurpose(
                config, AnalyticsBuildPurpose.Off, isAutomationIsolated: true, isDebugBuild: false, reader, body,
                expectedOrigin: "https://upload.zerogamestudio.com"));
            Assert.IsNull(AnalyticsBuildDelivery.CreateAdvisoryBatchForPurpose(
                config, AnalyticsBuildPurpose.AdvisoryOnly, isAutomationIsolated: false, isDebugBuild: false, reader, body,
                expectedOrigin: "https://upload.zerogamestudio.com"));
            Assert.IsNull(AnalyticsBuildDelivery.CreateAdvisoryBatchForPurpose(
                config, AnalyticsBuildPurpose.Release, isAutomationIsolated: true, isDebugBuild: true, reader, body,
                expectedOrigin: "https://upload.zerogamestudio.com"));
            Assert.AreEqual(0, reads);

            object advisoryReq = AnalyticsBuildDelivery.CreateAdvisoryBatchForPurpose(
                config, AnalyticsBuildPurpose.AdvisoryOnly, isAutomationIsolated: true, isDebugBuild: false, reader, body,
                expectedOrigin: "https://upload.zerogamestudio.com");
            Assert.IsNotNull(advisoryReq);
            Assert.IsInstanceOf<BatchHttpRequest>(advisoryReq);
            var typed = (BatchHttpRequest)advisoryReq;
            Assert.AreEqual("https://upload.zerogamestudio.com/events/v2/batch", typed.LogicalUrl);
            Assert.AreEqual("synthetic-dedicated-v2", typed.Secret);
            Assert.AreSame(body, typed.BodyBytes);

            Assert.IsNotNull(AnalyticsBuildDelivery.CreateAdvisoryBatchForPurpose(
                config, AnalyticsBuildPurpose.Release, isAutomationIsolated: true, isDebugBuild: false, reader, body,
                expectedOrigin: "https://upload.zerogamestudio.com"));
            Assert.AreEqual(2, reads);

            // Origin mismatch fails closed.
            Assert.IsNull(AnalyticsBuildDelivery.CreateAdvisoryBatchForPurpose(
                config, AnalyticsBuildPurpose.Release, isAutomationIsolated: true, isDebugBuild: false, reader, body,
                expectedOrigin: "https://other.invalid"));

            // Non-HTTPS server URL fails closed both with and without matching expectedOrigin.
            config.zgsServerUrl = "http://upload.zerogamestudio.com";
            Assert.IsNull(AnalyticsBuildDelivery.CreateAdvisoryBatchForPurpose(
                config, AnalyticsBuildPurpose.Release, isAutomationIsolated: true, isDebugBuild: false, reader, body));
            Assert.IsNull(AnalyticsBuildDelivery.CreateAdvisoryBatchForPurpose(
                config, AnalyticsBuildPurpose.Release, isAutomationIsolated: true, isDebugBuild: false, reader, body,
                expectedOrigin: "http://upload.zerogamestudio.com"));

            // Canary upload secret cannot be reused as event credential.
            config.zgsServerUrl = "https://upload.zerogamestudio.com";
            Assert.IsFalse(AnalyticsBuildDelivery.IsDedicatedEventCredential(config, config.canaryUploadSecret));
            Assert.IsNull(AnalyticsBuildDelivery.CreateAdvisoryBatchForPurpose(
                config, AnalyticsBuildPurpose.Release, isAutomationIsolated: true, isDebugBuild: false,
                () => config.canaryUploadSecret, body, expectedOrigin: "https://upload.zerogamestudio.com"));
        }

        [Test]
        public void CrashSentinelAutoInitialize_RequiresConfiguredEventDelivery()
        {
            Assert.IsTrue(CrashSentinel.ShouldAutoInitialize(
                alreadyInitialized: false,
                isEditor: false,
                isAutomationIsolated: false,
                autoInitialize: true,
                serviceInitialized: true,
                analyticsConfigured: true));

            Assert.IsFalse(CrashSentinel.ShouldAutoInitialize(
                alreadyInitialized: false,
                isEditor: false,
                isAutomationIsolated: false,
                autoInitialize: true,
                serviceInitialized: true,
                analyticsConfigured: false),
                "CrashSentinel must stay inactive when event delivery is disabled (Off / AdvisoryOnly / Development).");

            Assert.IsFalse(CrashSentinel.ShouldAutoInitialize(true, false, false, true, true, true));
            Assert.IsFalse(CrashSentinel.ShouldAutoInitialize(false, true, false, true, true, true));
            Assert.IsFalse(CrashSentinel.ShouldAutoInitialize(false, false, true, true, true, true));
            Assert.IsFalse(CrashSentinel.ShouldAutoInitialize(false, false, false, false, true, true));
            Assert.IsFalse(CrashSentinel.ShouldAutoInitialize(false, false, false, true, false, true));
        }

        [Test]
        public void ConfigureServer_EnforcesRuntimeDistinctChannelCredentials()
        {
            // Upload credential colliding with event credential is disabled with redacted reason code.
            InvokeBootstrap("ResetStartup");
            AnalyticsBootstrap.ConfigureEventDelivery("shared-secret-value");
            AnalyticsBootstrap.ConfigureUploadDelivery("shared-secret-value", "distinct-canary-secret");
            UnityEngine.TestTools.LogAssert.Expect(LogType.Warning,
                "[ZGS.Analytics] Upload credential rejected (reason=CRED_REUSE_EVENT). Attachment upload disabled.");
            AnalyticsBootstrap.ConfigureServer(config, editor: false);
            Assert.AreEqual("shared-secret-value", AnalyticsConfig.Secret);
            Assert.IsNull(AnalyticsConfig.UploadSecret);
            Assert.AreEqual("distinct-canary-secret", AnalyticsConfig.CanaryUploadSecret);

            // Canary credential colliding with event or upload credential is disabled.
            InvokeBootstrap("ResetStartup");
            AnalyticsBootstrap.ConfigureEventDelivery("distinct-event-secret");
            AnalyticsBootstrap.ConfigureUploadDelivery("distinct-upload-secret", "distinct-upload-secret");
            UnityEngine.TestTools.LogAssert.Expect(LogType.Warning,
                "[ZGS.Analytics] Canary upload credential rejected (reason=CRED_REUSE_CHANNEL). Canary upload disabled.");
            AnalyticsBootstrap.ConfigureServer(config, editor: false);
            Assert.AreEqual("distinct-event-secret", AnalyticsConfig.Secret);
            Assert.AreEqual("distinct-upload-secret", AnalyticsConfig.UploadSecret);
            Assert.IsNull(AnalyticsConfig.CanaryUploadSecret);

            // Canary credential colliding with event credential even when upload is disabled.
            InvokeBootstrap("ResetStartup");
            AnalyticsBootstrap.ConfigureEventDelivery("event-and-canary-same");
            AnalyticsBootstrap.ConfigureUploadDelivery("", "event-and-canary-same");
            UnityEngine.TestTools.LogAssert.Expect(LogType.Warning,
                "[ZGS.Analytics] Canary upload credential rejected (reason=CRED_REUSE_CHANNEL). Canary upload disabled.");
            AnalyticsBootstrap.ConfigureServer(config, editor: false);
            Assert.AreEqual("event-and-canary-same", AnalyticsConfig.Secret);
            Assert.IsNull(AnalyticsConfig.UploadSecret);
            Assert.IsNull(AnalyticsConfig.CanaryUploadSecret);
        }
    }
}
