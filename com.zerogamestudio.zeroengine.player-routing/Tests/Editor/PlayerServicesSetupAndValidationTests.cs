using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using ZeroEngine.PlayerRouting.Editor;
using ZeroEngine.PlayerRouting.Unity;

namespace ZeroEngine.PlayerRouting.Tests.Editor
{
    public sealed class PlayerServicesSetupAndValidationTests
    {
        private static string SampleNovaQuestDescriptorJson() => @"{
  ""schemaVersion"": 1,
  ""slug"": ""nova-quest"",
  ""appId"": ""NOVAQUEST"",
  ""displayName"": ""Nova Quest"",
  ""environment"": ""production"",
  ""routing"": {
    ""enabled"": true,
    ""environment"": ""production"",
    ""directOrigin"": ""https://game-direct.zerogamestudio.com"",
    ""edgeOrigin"": ""https://game-edge.zerogamestudio.com"",
    ""allowedLogicalOrigins"": [
      ""https://zerogamestudio.com"",
      ""https://upload.zerogamestudio.com""
    ],
    ""regionMode"": ""Auto""
  },
  ""analytics"": {
    ""enabled"": true,
    ""eventsEnabled"": true,
    ""feedbackEnabled"": true,
    ""crashEnabled"": true,
    ""serverUrl"": ""https://upload.zerogamestudio.com"",
    ""enableDirectUploadV2"": true,
    ""expectedCosBucketAppId"": ""zgs-feedback-prod-1310000001"",
    ""artifactUploadDomain"": ""prod""
  },
  ""leaderboards"": {
    ""enabled"": true,
    ""endpoint"": ""https://zerogamestudio.com/api/nova-quest-leaderboards"",
    ""boardPrefix"": ""NOVA_Trusted_v1_"",
    ""inputBoardPrefix"": """",
    ""collectEvidence"": false,
    ""authProviders"": [""steam""],
    ""testProfile"": {
      ""enabled"": true,
      ""collectEvidence"": false,
      ""boardPrefix"": ""NOVA_TrustedCanary_v1_"",
      ""inputBoardPrefix"": ""NOVA_TestInput_v1_""
    }
  }
}";

        private static PlayerServicesProjectSnapshot CreateValidSnapshot(
            out ZeroEnginePlayerRoutingConfig routingConfig,
            PlayerServicesDescriptor desc = null)
        {
            routingConfig = ScriptableObject.CreateInstance<ZeroEnginePlayerRoutingConfig>();
            routingConfig.enabled = true;
            routingConfig.environment = "production";
            routingConfig.directOrigin = "https://game-direct.zerogamestudio.com";
            routingConfig.edgeOrigin = "https://game-edge.zerogamestudio.com";
            routingConfig.allowedLogicalOrigins = new[]
            {
                "https://zerogamestudio.com",
                "https://upload.zerogamestudio.com"
            };

            return new PlayerServicesProjectSnapshot
            {
                BuildTarget = BuildTarget.StandaloneWindows64,
                ExpectedDescriptor = desc,
                RoutingConfigPaths = new List<string> { "Assets/Resources/ZeroEnginePlayerRoutingConfig.asset" },
                RoutingConfig = routingConfig,
                AnalyticsConfigPaths = new List<string> { "Assets/Resources/ZGSAnalyticsConfig.asset" },
                AnalyticsEnabled = true,
                AnalyticsAppId = "NOVAQUEST",
                AnalyticsServerUrl = "https://upload.zerogamestudio.com",
                AnalyticsSecret = "runtime-ingest-secret-opaque-token-1234",
                AnalyticsEnableDirectUploadV2 = true,
                AnalyticsExpectedCosBucketAppId = "zgs-feedback-prod-1310000001",
                AnalyticsArtifactUploadDomain = "prod",
                LeaderboardConfigPaths = new List<string> { "Assets/Resources/LeaderboardTrust.json" },
                LeaderboardConfigRawJson = @"{""enabled"":true,""endpoint"":""https://zerogamestudio.com/api/nova-quest-leaderboards"",""boardPrefix"":""NOVA_Trusted_v1_""}",
                HasRoutingLinkXml = true,
                HasLeaderboardLinkXml = true,
                HasIdentityAuthProvider = true,
            };
        }

        [Test]
        public void DescriptorParser_AcceptsValidPublicJsonAndRejectsSecretFields()
        {
            Assert.That(PlayerServicesDescriptor.TryParseJson(SampleNovaQuestDescriptorJson(), out var desc, out string err), Is.True, err);
            Assert.That(desc.slug, Is.EqualTo("nova-quest"));
            Assert.That(desc.appId, Is.EqualTo("NOVAQUEST"));
            Assert.That(desc.analytics.expectedCosBucketAppId, Is.EqualTo("zgs-feedback-prod-1310000001"));
            Assert.That(desc.leaderboards.authProviders, Is.EqualTo(new[] { "steam" }));

            string leakyJson = SampleNovaQuestDescriptorJson().Replace("\"schemaVersion\": 1,", "\"schemaVersion\": 1, \"steamPublisherKey\": \"secret\",");
            Assert.That(PlayerServicesDescriptor.TryParseJson(leakyJson, out _, out string leakErr), Is.False);
            StringAssert.Contains("forbidden secret", leakErr);

            string pemJson = SampleNovaQuestDescriptorJson().Replace("Nova Quest", "-----BEGIN " + "PRIVATE KEY-----");
            Assert.That(PlayerServicesDescriptor.TryParseJson(pemJson, out _, out _), Is.False);
        }

        [TestCase(BuildTarget.StandaloneWindows64, true)]
        [TestCase(BuildTarget.StandaloneOSX, true)]
        [TestCase(BuildTarget.StandaloneLinux64, true)]
        [TestCase(BuildTarget.iOS, true)]
        [TestCase(BuildTarget.Android, true)]
        [TestCase(BuildTarget.WebGL, false)]
        public void Validator_EnforcesFiveGraduatedNativePlatformsAndBlocksWebGL(BuildTarget target, bool expectedValid)
        {
            Assert.That(PlayerServicesDescriptor.TryParseJson(SampleNovaQuestDescriptorJson(), out var desc, out _), Is.True);
            var snap = CreateValidSnapshot(out var cfg, desc);
            try
            {
                snap.BuildTarget = target;
                var report = PlayerServicesValidator.ValidateSnapshot(snap);
                Assert.That(!report.HasErrors, Is.EqualTo(expectedValid), report.FormatSummary());
                if (!expectedValid)
                    Assert.That(report.HasErrorCode("unsupported_platform"), Is.True);
            }
            finally { UnityEngine.Object.DestroyImmediate(cfg); }
        }

        [Test]
        public void Validator_CatchesDuplicatesLegacyConflictsPlaceholdersSecretsAndMissingAdapters()
        {
            Assert.That(PlayerServicesDescriptor.TryParseJson(SampleNovaQuestDescriptorJson(), out var desc, out _), Is.True);
            var snap = CreateValidSnapshot(out var cfg, desc);
            try
            {
                // Matching legacy origins pass (smooth POB migration)
                snap.AnalyticsLegacyDirectOrigin = "https://game-direct.zerogamestudio.com";
                snap.AnalyticsLegacyEdgeOrigin = "https://game-edge.zerogamestudio.com";
                Assert.That(PlayerServicesValidator.ValidateSnapshot(snap).HasErrors, Is.False);

                // Conflicting legacy origin, duplicates, placeholders, bad COS bucket, canary secret in prod,
                // missing link.xml, missing identity adapter, and embedded secret all fail cleanly.
                snap.RoutingConfigPaths.Add("Assets/Other/Resources/ZeroEnginePlayerRoutingConfig.asset");
                snap.AnalyticsLegacyDirectOrigin = "https://other.zerogamestudio.com";
                snap.AnalyticsAppId = "YOUR_APP_ID";
                snap.AnalyticsSecret = "CHANGE_ME";
                snap.AnalyticsExpectedCosBucketAppId = "bad_bucket";
                snap.AnalyticsCanaryUploadSecret = "canary-leak";
                snap.LeaderboardConfigRawJson = @"{""enabled"":true,""endpoint"":""https://unlisted.example.org/lb"",""boardPrefix"":""NOVA_"",""steamWebApiKey"":""abc""}";
                snap.HasRoutingLinkXml = false;
                snap.HasIdentityAuthProvider = false;

                var report = PlayerServicesValidator.ValidateSnapshot(snap);
                Assert.That(report.HasErrorCode("duplicate_routing_config"), Is.True);
                Assert.That(report.HasErrorCode("legacy_origin_conflict"), Is.True);
                Assert.That(report.HasErrorCode("invalid_analytics_appid"), Is.True);
                Assert.That(report.HasErrorCode("placeholder_analytics_secret"), Is.True);
                Assert.That(report.HasErrorCode("invalid_cos_bucket_appid"), Is.True);
                Assert.That(report.HasErrorCode("canary_secret_in_prod"), Is.True);
                Assert.That(report.HasErrorCode("secret_in_package"), Is.True);
                Assert.That(report.HasErrorCode("leaderboard_origin_not_allowlisted"), Is.True);
                Assert.That(report.HasErrorCode("missing_il2cpp_link_xml"), Is.True);
                Assert.That(report.HasErrorCode("missing_identity_auth_provider"), Is.True);
            }
            finally { UnityEngine.Object.DestroyImmediate(cfg); }
        }

        [Test]
        public void Validator_DetectsDescriptorDrift()
        {
            Assert.That(PlayerServicesDescriptor.TryParseJson(SampleNovaQuestDescriptorJson(), out var desc, out _), Is.True);
            var snap = CreateValidSnapshot(out var cfg, desc);
            try
            {
                snap.AnalyticsAppId = "OTHERGAME";
                snap.AnalyticsExpectedCosBucketAppId = "zgs-other-bucket-1310000009";
                snap.RoutingConfig.environment = "staging";
                var report = PlayerServicesValidator.ValidateSnapshot(snap);
                Assert.That(report.HasErrorCode("descriptor_appid_mismatch"), Is.True);
                Assert.That(report.HasErrorCode("descriptor_cos_bucket_mismatch"), Is.True);
                Assert.That(report.HasErrorCode("descriptor_environment_mismatch"), Is.True);
            }
            finally { UnityEngine.Object.DestroyImmediate(cfg); }
        }

        [Test]
        public void SetupService_AppliesDescriptorIdempotentlyWithoutCreatingDuplicates()
        {
            Assert.That(PlayerServicesDescriptor.TryParseJson(SampleNovaQuestDescriptorJson(), out var desc, out _), Is.True);
            string tempRoot = "Assets/__Wave3SetupTest_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string tempResources = tempRoot + "/Resources";
            string savedDescPath = Path.GetFullPath(PlayerServicesValidator.ProjectDescriptorRelativePath);
            string previousDesc = File.Exists(savedDescPath) ? File.ReadAllText(savedDescPath) : null;

            try
            {
                // Skip test-project global descriptor pollution; exercise idempotent asset write in temp Resources folder.
                var opts = new PlayerServicesSetupOptions
                {
                    ResourcesRootFolder = tempResources,
                    SaveProjectDescriptor = false,
                    PreferExactTargetFolder = true,
                    ValidationBuildTarget = BuildTarget.StandaloneWindows64,
                };

                var first = PlayerServicesSetupService.ApplyDescriptor(desc, opts);
                Assert.That(string.IsNullOrEmpty(first.Error), Is.True, first.Error);
                Assert.That(first.WrittenPaths, Does.Contain(tempResources + "/ZeroEnginePlayerRoutingConfig.asset"));
                Assert.That(first.WrittenPaths, Does.Contain(tempResources + "/LeaderboardTrust.json"));

                string lbJsonFirst = File.ReadAllText(Path.GetFullPath(tempResources + "/LeaderboardTrust.json"));
                var second = PlayerServicesSetupService.ApplyDescriptor(desc, opts);
                Assert.That(string.IsNullOrEmpty(second.Error), Is.True, second.Error);
                Assert.That(second.WrittenPaths, Is.EqualTo(first.WrittenPaths));
                Assert.That(File.ReadAllText(Path.GetFullPath(tempResources + "/LeaderboardTrust.json")), Is.EqualTo(lbJsonFirst));

                var loadedCfg = AssetDatabase.LoadAssetAtPath<ZeroEnginePlayerRoutingConfig>(tempResources + "/ZeroEnginePlayerRoutingConfig.asset");
                Assert.That(loadedCfg, Is.Not.Null);
                Assert.That(loadedCfg.directOrigin, Is.EqualTo("https://game-direct.zerogamestudio.com"));
                Assert.That(loadedCfg.edgeOrigin, Is.EqualTo("https://game-edge.zerogamestudio.com"));

                var discoveredRouting = PlayerServicesValidator.DiscoverRoutingConfigPaths();
                Assert.That(discoveredRouting, Does.Contain(tempResources + "/ZeroEnginePlayerRoutingConfig.asset"));
                var discoveredLb = PlayerServicesValidator.DiscoverLeaderboardConfigPaths();
                Assert.That(discoveredLb, Does.Contain(tempResources + "/LeaderboardTrust.json"));
            }
            finally
            {
                if (AssetDatabase.IsValidFolder(tempRoot))
                    AssetDatabase.DeleteAsset(tempRoot);
                if (previousDesc != null)
                    File.WriteAllText(savedDescPath, previousDesc);
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            }
        }
    }
}
