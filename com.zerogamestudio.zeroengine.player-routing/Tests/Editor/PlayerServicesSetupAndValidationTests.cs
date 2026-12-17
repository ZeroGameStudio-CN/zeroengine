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

        [Serializable]
        private sealed class LeaderboardTrustFullProbe
        {
            public bool enabled;
            public bool collectEvidence;
            public string endpoint;
            public string directOrigin;
            public string edgeOrigin;
            public string boardPrefix;
            public string inputBoardPrefix;
            public string[] legacyReadBoards;
            public BoardMappingEntry[] boardMappings;
            public TestProfileFullProbe pobtest;
        }

        [Serializable]
        private sealed class BoardMappingEntry
        {
            public string legacy;
            public string trusted;
        }

        [Serializable]
        private sealed class TestProfileFullProbe
        {
            public bool enabled;
            public bool collectEvidence;
            public string boardPrefix;
            public string inputBoardPrefix;
            public BoardMappingEntry[] boardMappings;
        }

        [Test]
        public void SetupService_PreservesLegacyReadBoardsAndCustomFieldsOnReRun_AndFailsClosedOnMalformedJson()
        {
            Assert.That(PlayerServicesDescriptor.TryParseJson(SampleNovaQuestDescriptorJson(), out var desc, out _), Is.True);
            string tempRoot = "Assets/__Wave3LegacyBoardsTest_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string tempResources = tempRoot + "/Resources";

            try
            {
                Directory.CreateDirectory(Path.GetFullPath(tempResources));
                var legacyBoards = new List<string>(46);
                for (int i = 0; i < 46; i++)
                    legacyBoards.Add($"LegacyBoard_{i:D2}");

                string legacyListJson = string.Join(",\n    ", legacyBoards.ConvertAll(b => $"\"{b}\""));
                string initialLbJson = "{\n"
                    + "  \"enabled\": true,\n"
                    + "  \"collectEvidence\": true,\n"
                    + "  \"endpoint\": \"https://old.zerogamestudio.com/api/old-lb\",\n"
                    + "  \"directOrigin\": \"https://game-direct.zerogamestudio.com\",\n"
                    + "  \"edgeOrigin\": \"https://game-edge.zerogamestudio.com\",\n"
                    + "  \"boardPrefix\": \"OLD_Prefix_\",\n"
                    + "  \"inputBoardPrefix\": \"OLD_Input_\",\n"
                    + "  \"boardMappings\": [\n"
                    + "    { \"legacy\": \"SpeedRun\", \"trusted\": \"NOVA_Trusted_v1_SpeedRun\" }\n"
                    + "  ],\n"
                    + "  \"pobtest\": {\n"
                    + "    \"enabled\": true,\n"
                    + "    \"collectEvidence\": true,\n"
                    + "    \"boardPrefix\": \"OLD_Canary_\",\n"
                    + "    \"inputBoardPrefix\": \"OLD_CanaryInput_\",\n"
                    + "    \"boardMappings\": [\n"
                    + "      { \"legacy\": \"TestRun\", \"trusted\": \"NOVA_TrustedCanary_v1_TestRun\" }\n"
                    + "    ]\n"
                    + "  },\n"
                    + "  \"customNumericSetting\": 42,\n"
                    + "  \"legacyReadBoards\": [\n"
                    + "    " + legacyListJson + "\n"
                    + "  ]\n"
                    + "}\n";

                string lbAssetPath = tempResources + "/LeaderboardTrust.json";
                File.WriteAllText(Path.GetFullPath(lbAssetPath), initialLbJson);
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

                // 1. Re-run Setup with ClearLegacyOriginsOnSync = true -> updates managed fields,
                //    clears legacy origins, and preserves ALL 46 legacyReadBoards + boardMappings + custom fields!
                var opts = new PlayerServicesSetupOptions
                {
                    ResourcesRootFolder = tempResources,
                    SaveProjectDescriptor = false,
                    ClearLegacyOriginsOnSync = true,
                    PreferExactTargetFolder = true,
                    ValidationBuildTarget = BuildTarget.StandaloneWindows64,
                };
                var first = PlayerServicesSetupService.ApplyDescriptor(desc, opts);
                Assert.That(string.IsNullOrEmpty(first.Error), Is.True, first.Error);

                string afterFirst = File.ReadAllText(Path.GetFullPath(lbAssetPath));
                var parsed = JsonUtility.FromJson<LeaderboardTrustFullProbe>(afterFirst);
                Assert.That(parsed, Is.Not.Null);
                Assert.That(parsed.endpoint, Is.EqualTo("https://zerogamestudio.com/api/nova-quest-leaderboards"));
                Assert.That(parsed.boardPrefix, Is.EqualTo("NOVA_Trusted_v1_"));
                Assert.That(parsed.collectEvidence, Is.False);
                Assert.That(string.IsNullOrEmpty(parsed.directOrigin), Is.True, "Legacy directOrigin should be cleared.");
                Assert.That(string.IsNullOrEmpty(parsed.edgeOrigin), Is.True, "Legacy edgeOrigin should be cleared.");
                Assert.That(parsed.legacyReadBoards, Is.EqualTo(legacyBoards.ToArray()));
                Assert.That(parsed.boardMappings, Has.Length.EqualTo(1));
                Assert.That(parsed.boardMappings[0].legacy, Is.EqualTo("SpeedRun"));
                Assert.That(parsed.pobtest, Is.Not.Null);
                Assert.That(parsed.pobtest.boardPrefix, Is.EqualTo("NOVA_TrustedCanary_v1_"));
                Assert.That(parsed.pobtest.boardMappings, Has.Length.EqualTo(1));
                Assert.That(parsed.pobtest.boardMappings[0].trusted, Is.EqualTo("NOVA_TrustedCanary_v1_TestRun"));
                StringAssert.Contains("\"customNumericSetting\": 42", afterFirst);

                // 2. Second run is byte-for-byte idempotent.
                var second = PlayerServicesSetupService.ApplyDescriptor(desc, opts);
                Assert.That(string.IsNullOrEmpty(second.Error), Is.True, second.Error);
                Assert.That(File.ReadAllText(Path.GetFullPath(lbAssetPath)), Is.EqualTo(afterFirst));

                // 3. ClearLegacyOriginsOnSync = false preserves existing legacy origins.
                Assert.That(PlayerServicesSetupService.TryMergeLeaderboardTrustJson(
                    initialLbJson, desc.leaderboards, clearLegacyOrigins: false, out string keptJson, out string keepErr), Is.True, keepErr);
                var keptParsed = JsonUtility.FromJson<LeaderboardTrustFullProbe>(keptJson);
                Assert.That(keptParsed.directOrigin, Is.EqualTo("https://game-direct.zerogamestudio.com"));
                Assert.That(keptParsed.edgeOrigin, Is.EqualTo("https://game-edge.zerogamestudio.com"));
                Assert.That(keptParsed.legacyReadBoards, Has.Length.EqualTo(46));

                // 4. Malformed, empty/whitespace, invalid unicode escapes, lone surrogates, duplicate keys,
                //    and wrong-type pobtest ALL fail closed BEFORE mutating Routing, Analytics, or LeaderboardTrust.json!
                string routingFullPath = Path.GetFullPath(tempResources + "/ZeroEnginePlayerRoutingConfig.asset");
                string analyticsFullPath = Path.GetFullPath(tempResources + "/ZGSAnalyticsConfig.asset");
                string routingBeforeFail = File.ReadAllText(routingFullPath);
                string analyticsBeforeFail = File.Exists(analyticsFullPath) ? File.ReadAllText(analyticsFullPath) : null;

                // Modify descriptor so we can prove other assets are NOT mutated on LeaderboardTrust.json failure
                Assert.That(PlayerServicesDescriptor.TryParseJson(
                    SampleNovaQuestDescriptorJson().Replace("\"production\"", "\"staging\""), out var stagingDesc, out _), Is.True);

                string[] invalidCases =
                {
                    "{ \"enabled\": true, \"legacyReadBoards\": [",
                    "",
                    "   \r\n\t  ",
                    "{\"enabled\":true,\"s\":\"\\u 041\"}",
                    "{\"enabled\":true,\"s\":\"\\uD800\"}",
                    "{\"enabled\":true,\"s\":\"\\uDC00\"}",
                    "{\"enabled\":true,\"s\":\"" + "\uD800" + "\"}",
                    "{\"enabled\":true,\"s\":\"" + "\uDC00" + "\"}",
                    "{\"enabled\":true,\"legacyReadBoards\":[\"A\"],\"legacyReadBoards\":[\"B\"]}",
                    "{\"enabled\":true,\"pobtest\":[\"wrong_type\"]}",
                    "{\"enabled\":true,\"pobtest\":null}",
                };

                foreach (string badJson in invalidCases)
                {
                    // Raw lone surrogates cannot be written directly via strict UTF-8 to disk; verify TryMergeLeaderboardTrustJson directly for those.
                    if (badJson.IndexOf('\uD800') >= 0 || badJson.IndexOf('\uDC00') >= 0)
                    {
                        Assert.That(PlayerServicesSetupService.TryMergeLeaderboardTrustJson(
                            badJson, stagingDesc.leaderboards, clearLegacyOrigins: true, out _, out string rawSurrErr), Is.False, rawSurrErr);
                        continue;
                    }
                    File.WriteAllText(Path.GetFullPath(lbAssetPath), badJson);
                    var failed = PlayerServicesSetupService.ApplyDescriptor(stagingDesc, opts);
                    Assert.That(string.IsNullOrEmpty(failed.Error), Is.False, $"Expected fail-closed for input: {badJson}");
                    Assert.That(failed.WrittenPaths, Is.Empty, $"No assets should be written on failure for input: {badJson}");
                    Assert.That(File.ReadAllText(Path.GetFullPath(lbAssetPath)), Is.EqualTo(badJson), $"File must remain untouched for input: {badJson}");
                    Assert.That(File.ReadAllText(routingFullPath), Is.EqualTo(routingBeforeFail), $"Routing asset must not change on failure for input: {badJson}");
                    if (analyticsBeforeFail != null)
                        Assert.That(File.ReadAllText(analyticsFullPath), Is.EqualTo(analyticsBeforeFail), $"Analytics asset must not change on failure for input: {badJson}");
                }

                // Invalid UTF-8 bytes on disk (both WITHOUT BOM and WITH UTF-8 BOM!) MUST fail closed
                // without silent replacement characters or mutating any assets!
                byte[][] invalidUtf8Samples =
                {
                    new byte[] { (byte)'{', (byte)'"', (byte)'s', (byte)'"', (byte)':', (byte)'"', 0xFF, 0xFE, (byte)'"', (byte)'}' },
                    new byte[] { 0xEF, 0xBB, 0xBF, (byte)'{', (byte)'"', (byte)'s', (byte)'"', (byte)':', (byte)'"', 0xFF, 0xFE, (byte)'"', (byte)'}' },
                };
                foreach (byte[] badBytes in invalidUtf8Samples)
                {
                    File.WriteAllBytes(Path.GetFullPath(lbAssetPath), badBytes);
                    var failedUtf8 = PlayerServicesSetupService.ApplyDescriptor(stagingDesc, opts);
                    Assert.That(string.IsNullOrEmpty(failedUtf8.Error), Is.False, "Invalid UTF-8 bytes (with or without BOM) must fail closed.");
                    Assert.That(failedUtf8.WrittenPaths, Is.Empty);
                    CollectionAssert.AreEqual(badBytes, File.ReadAllBytes(Path.GetFullPath(lbAssetPath)));
                    Assert.That(File.ReadAllText(routingFullPath), Is.EqualTo(routingBeforeFail));
                    if (analyticsBeforeFail != null)
                        Assert.That(File.ReadAllText(analyticsFullPath), Is.EqualTo(analyticsBeforeFail));
                }

                // Valid UTF-16 surrogate pair (e.g. \uD83D\uDE80 rocket emoji) round-trips cleanly!
                Assert.That(PlayerServicesSetupService.TryMergeLeaderboardTrustJson(
                    "{\"enabled\":true,\"tag\":\"\\uD83D\\uDE80\"}", desc.leaderboards, clearLegacyOrigins: true, out string emojiMerged, out string emojiErr), Is.True, emojiErr);
                StringAssert.Contains("\uD83D\uDE80", emojiMerged);
            }
            finally
            {
                if (AssetDatabase.IsValidFolder(tempRoot))
                    AssetDatabase.DeleteAsset(tempRoot);
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            }
        }
    }
}
