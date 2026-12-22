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
            config.debugMode = false;
            tempDir = Path.Combine(Path.GetTempPath(), "ZGSAnalyticsBuildDeliveryTest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
        }

        [TearDown]
        public void TearDown()
        {
            Application.quitting -= AnalyticsService.Shutdown;
            AnalyticsService.Shutdown();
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
        public void BuildProcessor_DefaultsOffStampsPurposeAndValidatesDedicatedCredential()
        {
            Assert.AreEqual(AnalyticsBuildPurpose.Off, AnalyticsBuildPurposeBuildProcessor.ActiveBuildPurpose);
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

            string purposeOut = Path.Combine(tempDir, "build-purpose.txt");
            string validKey = Path.Combine(tempDir, "valid.key");
            File.WriteAllBytes(validKey, Encoding.ASCII.GetBytes("synthetic-dedicated-v2"));
            string legacyKey = Path.Combine(tempDir, "legacy.key");
            File.WriteAllBytes(legacyKey, Encoding.ASCII.GetBytes(config.zgsSecret));
            string uploadKey = Path.Combine(tempDir, "upload.key");
            File.WriteAllBytes(uploadKey, Encoding.ASCII.GetBytes(config.zgsUploadSecret));
            string badKey = Path.Combine(tempDir, "bad.key");
            File.WriteAllBytes(badKey, Encoding.ASCII.GetBytes("bad key\n"));
            string missingKey = Path.Combine(tempDir, "missing.key");

            // Off stamps "Off" and skips reading/embedding key even when a valid key exists.
            AnalyticsBuildPurposeBuildProcessor.PrepareBuildInputs(
                config, AnalyticsBuildPurpose.Off, isDevelopmentBuild: false, validKey, purposeOut,
                out string outPurpose, out string outKey, out string outAsset);
            Assert.AreEqual(purposeOut, outPurpose);
            Assert.AreEqual("Off", File.ReadAllText(purposeOut, Encoding.UTF8));
            Assert.IsNull(outKey);
            Assert.IsNull(outAsset);

            // Off succeeds even when key file does not exist.
            AnalyticsBuildPurposeBuildProcessor.PrepareBuildInputs(
                config, AnalyticsBuildPurpose.Off, isDevelopmentBuild: true, missingKey, purposeOut,
                out outPurpose, out outKey, out outAsset);
            Assert.AreEqual("Off", File.ReadAllText(purposeOut, Encoding.UTF8));
            Assert.IsNull(outKey);

            // Development builds fail closed for AdvisoryOnly and Release.
            Assert.Throws<BuildFailedException>(() => AnalyticsBuildPurposeBuildProcessor.PrepareBuildInputs(
                config, AnalyticsBuildPurpose.AdvisoryOnly, isDevelopmentBuild: true, validKey, purposeOut,
                out _, out _, out _));
            Assert.Throws<BuildFailedException>(() => AnalyticsBuildPurposeBuildProcessor.PrepareBuildInputs(
                config, AnalyticsBuildPurpose.Release, isDevelopmentBuild: true, validKey, purposeOut,
                out _, out _, out _));

            // AdvisoryOnly and Release stamp purpose and enforce dedicated key.
            foreach (var active in new[] { AnalyticsBuildPurpose.AdvisoryOnly, AnalyticsBuildPurpose.Release })
            {
                AnalyticsBuildPurposeBuildProcessor.PrepareBuildInputs(
                    config, active, isDevelopmentBuild: false, validKey, purposeOut,
                    out outPurpose, out outKey, out outAsset);
                Assert.AreEqual(active.ToString(), File.ReadAllText(purposeOut, Encoding.UTF8));
                Assert.AreEqual(validKey, outKey);
                Assert.AreEqual("pob/analytics-v2.key", outAsset);

                Assert.Throws<BuildFailedException>(() => AnalyticsBuildPurposeBuildProcessor.PrepareBuildInputs(
                    config, active, isDevelopmentBuild: false, missingKey, purposeOut, out _, out _, out _));
                Assert.Throws<BuildFailedException>(() => AnalyticsBuildPurposeBuildProcessor.PrepareBuildInputs(
                    config, active, isDevelopmentBuild: false, badKey, purposeOut, out _, out _, out _));
                Assert.Throws<BuildFailedException>(() => AnalyticsBuildPurposeBuildProcessor.PrepareBuildInputs(
                    config, active, isDevelopmentBuild: false, legacyKey, purposeOut, out _, out _, out _));
                Assert.Throws<BuildFailedException>(() => AnalyticsBuildPurposeBuildProcessor.PrepareBuildInputs(
                    config, active, isDevelopmentBuild: false, uploadKey, purposeOut, out _, out _, out _));
            }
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

            // Non-HTTPS default server URL fails closed.
            config.zgsServerUrl = "http://upload.zerogamestudio.com";
            Assert.IsNull(AnalyticsBuildDelivery.CreateAdvisoryBatchForPurpose(
                config, AnalyticsBuildPurpose.Release, isAutomationIsolated: true, isDebugBuild: false, reader, body));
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
    }
}
