using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using NUnit.Framework;
using UnityEngine;

namespace ZGS.Analytics.Tests.Editor
{
    [TestFixture]
    public sealed class FeedbackContextSnapshotTests
    {
        private string _queueKey;
        private string _root;
        private string _previousServerUrl;
        private string _previousSecret;
        private string _previousUploadSecret;
        private string _previousAppId;
        private string _previousStoreChannel;

        [SetUp]
        public void SetUp()
        {
            _queueKey = "zgs_feedback_context_tests_" + Guid.NewGuid().ToString("N");
            _root = Path.Combine(Path.GetTempPath(), _queueKey);
            SetQueueField("_feedbackDirectoryOverride", _root);
            _previousServerUrl = AnalyticsConfig.ServerUrl;
            _previousSecret = AnalyticsConfig.Secret;
            _previousUploadSecret = AnalyticsConfig.UploadSecret;
            _previousAppId = AnalyticsConfig.AppId;
            _previousStoreChannel = AnalyticsConfig.StoreChannel;

            AnalyticsConfig.ServerUrl = "https://example.invalid";
            AnalyticsConfig.Secret = string.Empty;
            AnalyticsConfig.UploadSecret = "test-upload-secret";
            AnalyticsConfig.AppId = "TESTGAME";
            AnalyticsConfig.StoreChannel = string.Empty;

            DeviceInfo.ResetDeviceIdStateForTests();
            IdentityManager.ClearAll();
            FeedbackSubmissionService.ContextSupplementProvider = null;

            SetQueueField("_queueKeyOverride", _queueKey);
            SetQueueField("_pendingUploads", null);
            SetQueueField("_persistQueueOverride", null);
            SetQueueField("_tryUploadOverride", null);
            SetQueueField("_backgroundRunning", false);
            PlayerPrefs.DeleteKey(_queueKey);
            FeedbackUploadQueue.Initialize();
            SetQueueField("_backgroundRunning", true);
        }

        [TearDown]
        public void TearDown()
        {
            FeedbackSubmissionService.ContextSupplementProvider = null;
            DeviceInfo.ResetDeviceIdStateForTests();
            IdentityManager.ClearAll();
            SessionManager.Instance.StopSession();

            SetQueueField("_backgroundRunning", true);
            FeedbackUploadQueue.ClearQueue();
            PlayerPrefs.DeleteKey(_queueKey);
            PlayerPrefs.Save();
            SetQueueField("_queueKeyOverride", null);
            SetQueueField("_feedbackDirectoryOverride", null);
            SetQueueField("_pendingUploads", null);
            SetQueueField("_persistQueueOverride", null);
            SetQueueField("_tryUploadOverride", null);

            AnalyticsConfig.ServerUrl = _previousServerUrl;
            AnalyticsConfig.Secret = _previousSecret;
            AnalyticsConfig.UploadSecret = _previousUploadSecret;
            AnalyticsConfig.AppId = _previousAppId;
            AnalyticsConfig.StoreChannel = _previousStoreChannel;

            if (Directory.Exists(_root))
                Directory.Delete(_root, true);
        }

        [Test]
        public void DeviceInfo_WhenPolicyDisabled_ReturnsEmptyWithoutInvokingProviderOrFallbackHash()
        {
            bool providerCalled = false;
            DeviceInfo.DeviceIdProvider = () =>
            {
                providerCalled = true;
                return "custom-id";
            };
            DeviceInfo.DeviceIdCollectionPolicy = DeviceIdPolicy.Disabled;

            Assert.AreEqual(string.Empty, DeviceInfo.DeviceId);
            Assert.IsFalse(providerCalled);

            FeedbackContextSnapshot snap = FeedbackContextSnapshot.Capture("0123456789abcdef0123456789abcdef");
            Assert.AreEqual(string.Empty, snap.DeviceId);
            StringAssert.DoesNotContain("\"device_id\"", snap.ToJson());
        }

        [Test]
        public void IdentityManager_SnapshotIsImmutableAndSupportsPerPlatformRemoval()
        {
            IdentityManager.SetIdentity(new UserIdentity
            {
                Platform = "Steam",
                PlatformUserId = "76561198000000001",
                DisplayName = "PII_NICKNAME_SENTINEL"
            });
            IdentityManager.SetIdentity(new UserIdentity
            {
                Platform = "taptap",
                PlatformUserId = "tt-user-42"
            });

            FeedbackContextSnapshot snapBeforeSwitch = FeedbackContextSnapshot.Capture(
                "0123456789abcdef0123456789abcdef",
                new FeedbackContextSupplement
                {
                    StoreChannel = "taptap",
                    FormFactor = "phone",
                    CodeRevision = "cs-1234",
                    CodeRevisionSource = "plastic",
                    BuildTimeUtc = "2026-12-24T04:00:00Z"
                });

            Assert.IsTrue(IdentityManager.RemoveIdentity("steam"));
            Assert.IsNull(IdentityManager.GetIdentity("Steam"));
            Assert.IsNotNull(IdentityManager.GetIdentity("taptap"));

            IdentityManager.SetIdentity(new UserIdentity
            {
                Platform = "taptap",
                PlatformUserId = "tt-user-999"
            });

            string json = snapBeforeSwitch.ToJson();
            StringAssert.Contains("\"schema_version\":1", json);
            StringAssert.Contains("\"submission_id\":\"0123456789abcdef0123456789abcdef\"", json);
            StringAssert.Contains("\"store_channel\":\"taptap\"", json);
            StringAssert.Contains("\"store_channel_source\":\"explicit\"", json);
            StringAssert.Contains("\"form_factor\":\"phone\"", json);
            StringAssert.Contains("\"platform\":\"steam\",\"uid\":\"76561198000000001\"", json);
            StringAssert.Contains("\"platform\":\"taptap\",\"uid\":\"tt-user-42\"", json);
            StringAssert.DoesNotContain("tt-user-999", json);
            StringAssert.DoesNotContain("PII_NICKNAME_SENTINEL", json);
            StringAssert.DoesNotContain("\"is_steam_deck\"", json);
            Assert.LessOrEqual(Encoding.UTF8.GetByteCount(json), FeedbackContextSnapshot.MaxJsonBytes);
        }

        [Test]
        public void TryCreateFeedbackZip_WritesFeedbackContextAndProtectsReservedNamesWithin64KiBManifest()
        {
            IdentityManager.SetIdentity(new UserIdentity
            {
                Platform = "epic",
                PlatformUserId = "epic-account-123",
                DisplayName = "SECRET_DISPLAY_NAME"
            });

            var request = new FeedbackSubmissionRequest
            {
                UserMessage = "Mobile / non-Steam feedback test",
                UserName = "Tester",
                ContextSupplement = new FeedbackContextSupplement
                {
                    StoreChannel = "epic",
                    IsSteamDeck = true,
                    AppBuildId = "98765"
                }
            };
            var collector = new FeedbackPackageCollector();
            collector.AddText("Diagnostics/FeedbackContext.json", "{\"spoofed\":true}", FeedbackAttachmentPriority.Diagnostic);
            collector.AddText("SaveData/UploadManifest.json", "{\"submissionId\":\"deadbeef\"}", FeedbackAttachmentPriority.ProjectState);

            string zipPath = null;
            try
            {
                Assert.IsTrue(ZipAttachmentUploader.TryCreateFeedbackZip(
                    request,
                    collector,
                    "abcdef0123456789abcdef0123456789",
                    "{}",
                    out zipPath,
                    out _,
                    out _));

                using ZipArchive zip = ZipFile.OpenRead(zipPath);
                string[] names = zip.Entries.Select(e => e.FullName).ToArray();

                // Exactly one canonical UploadManifest.json in the entire archive (<= 64 KiB)
                string[] manifests = names.Where(n =>
                    string.Equals(Path.GetFileName(n), "UploadManifest.json", StringComparison.OrdinalIgnoreCase)).ToArray();
                Assert.AreEqual(1, manifests.Length, string.Join("\n", names));
                Assert.LessOrEqual(zip.GetEntry(manifests[0]).Length, 64 * 1024);

                // Canonical Diagnostics/FeedbackContext.json is SDK-generated, not spoofed contributor copy
                string contextEntry = names.Single(n =>
                    n.EndsWith("/Diagnostics/FeedbackContext.json", StringComparison.Ordinal));
                string contextJson = ReadEntry(zip, contextEntry);
                StringAssert.Contains("\"schema_version\":1", contextJson);
                StringAssert.Contains("\"submission_id\":\"abcdef0123456789abcdef0123456789\"", contextJson);
                StringAssert.Contains("\"store_channel\":\"epic\"", contextJson);
                StringAssert.Contains("\"is_steam_deck\":true", contextJson);
                StringAssert.Contains("\"form_factor\":\"handheld\"", contextJson);
                StringAssert.Contains("\"platform\":\"epic\",\"uid\":\"epic-account-123\"", contextJson);
                StringAssert.DoesNotContain("spoofed", contextJson);
                StringAssert.DoesNotContain("SECRET_DISPLAY_NAME", contextJson);

                // Spoofed contributor attachment was renamed safely instead of colliding
                Assert.IsTrue(names.Any(n => n.EndsWith("/Diagnostics/FeedbackContext_2.json", StringComparison.Ordinal)));
                Assert.IsTrue(names.Any(n => n.EndsWith("/SaveData/UploadManifest_attachment.json", StringComparison.Ordinal)));
            }
            finally
            {
                if (!string.IsNullOrEmpty(zipPath) && File.Exists(zipPath))
                    File.Delete(zipPath);
            }
        }

        [Test]
        public void SessionManager_StartAndStopAreIdempotent()
        {
            var manager = SessionManager.Instance;
            manager.StopSession();
            Assert.IsFalse(manager.IsSubscribed);

            manager.StartSession(null);
            Assert.IsFalse(manager.IsSubscribed);

            using var provider = new ZGSServerProvider(
                "https://example.invalid",
                "secret-token-12345678",
                "TESTGAME",
                useMemoryOnlyStore: true);

            manager.StartSession(provider);
            Assert.IsTrue(manager.IsSubscribed);
            manager.StartSession(provider);
            Assert.IsTrue(manager.IsSubscribed);

            manager.StopSession();
            Assert.IsFalse(manager.IsSubscribed);
        }

        [Test]
        public void Submit_ProtectsReservedBugReportKeysFromExtraDataOverwrite()
        {
            var captureProvider = new CapturingProvider();
            AnalyticsService.AddProvider(captureProvider);
            try
            {
                var request = new FeedbackSubmissionRequest
                {
                    UserMessage = "Real user message",
                    UserName = "Tester",
                    ExtraData = new Dictionary<string, object>
                    {
                        ["submission_id"] = "spoofed-submission",
                        ["report_type"] = "spoofed-type",
                        ["message"] = "spoofed-message",
                        ["device"] = "spoofed-device",
                        ["custom_tag"] = "allowed-value"
                    }
                };

                FeedbackSubmissionResult observed = default;
                Exhaust(FeedbackSubmissionService.Submit(request, r => observed = r));

                Assert.IsTrue(observed.AcceptedLocally, $"Unexpected failure: {observed.Failure} ({observed.FailureCode})");
                Assert.IsNotNull(captureProvider.LastBugReportProps);
                Assert.AreEqual(observed.SubmissionId, captureProvider.LastBugReportProps["submission_id"]);
                Assert.AreEqual("bug", captureProvider.LastBugReportProps["report_type"]);
                Assert.AreEqual("Real user message", captureProvider.LastBugReportProps["message"]);
                Assert.IsInstanceOf<Dictionary<string, object>>(captureProvider.LastBugReportProps["device"]);
                Assert.AreEqual("allowed-value", captureProvider.LastBugReportProps["custom_tag"]);
            }
            finally
            {
                RemoveProvider(captureProvider);
            }
        }

        [Test]
        public void Submit_FrozenIdentities_NeverBackfilledWhenEmptyOrSwitchedInCompletionCallback()
        {
            var captureProvider = new CapturingProvider();
            using var serverProvider = new ZGSServerProvider(
                "https://example.invalid",
                "secret-token-12345678",
                "TESTGAME",
                useMemoryOnlyStore: true);
            AnalyticsService.AddProvider(captureProvider);
            try
            {
                // Case 1: Empty identity at capture time, then Steam login happens inside completion callback.
                IdentityManager.ClearAll();
                FeedbackSubmissionResult emptyResult = default;
                Exhaust(FeedbackSubmissionService.Submit(
                    new FeedbackSubmissionRequest { UserMessage = "empty identity submit" },
                    r =>
                    {
                        emptyResult = r;
                        IdentityManager.SetIdentity(new UserIdentity
                        {
                            Platform = "steam",
                            PlatformUserId = "76561198999999999",
                            DisplayName = "LateLoginPersona"
                        });
                    }));

                Assert.IsTrue(emptyResult.AcceptedLocally);
                Assert.IsNotNull(captureProvider.LastBugReportProps);
                Assert.IsTrue(captureProvider.LastBugReportProps.ContainsKey("identities"),
                    "Frozen snapshot must always populate identities key so ZGSServerProvider cannot backfill live identities.");
                var emptyIdentities = captureProvider.LastBugReportProps["identities"] as List<Dictionary<string, object>>;
                Assert.IsNotNull(emptyIdentities);
                Assert.AreEqual(0, emptyIdentities.Count);

                // Verify ZGSServerProvider itself honors the empty frozen identities list and never backfills LateLoginPersona.
                Assert.IsTrue(serverProvider.TryLogEvent(
                    "bug_report",
                    captureProvider.LastBugReportProps,
                    new AnalyticsEventOptions("feedback." + emptyResult.SubmissionId, 0, true)));
                var store = typeof(ZGSServerProvider)
                    .GetField("_eventStore", BindingFlags.NonPublic | BindingFlags.Instance)
                    .GetValue(serverProvider) as IAnalyticsEventStore;
                var batch = store.PeekBatch(16, 1024 * 1024);
                string serializedEmpty = string.Join("\n", batch.Select(e => e.EventJson));
                StringAssert.Contains("\"identities\":[]", serializedEmpty);
                StringAssert.DoesNotContain("76561198999999999", serializedEmpty);
                StringAssert.DoesNotContain("LateLoginPersona", serializedEmpty);

                // Case 2: Account A at capture time, switched to Account B inside completion callback -> keeps only A.
                IdentityManager.ClearAll();
                IdentityManager.SetIdentity(new UserIdentity
                {
                    Platform = "steam",
                    PlatformUserId = "76561198000000001",
                    DisplayName = "AccountA"
                });
                FeedbackSubmissionResult switchResult = default;
                Exhaust(FeedbackSubmissionService.Submit(
                    new FeedbackSubmissionRequest { UserMessage = "switch identity submit" },
                    r =>
                    {
                        switchResult = r;
                        IdentityManager.SetIdentity(new UserIdentity
                        {
                            Platform = "steam",
                            PlatformUserId = "76561198000000002",
                            DisplayName = "AccountB"
                        });
                    }));

                Assert.IsTrue(switchResult.AcceptedLocally);
                var frozenList = captureProvider.LastBugReportProps["identities"] as List<Dictionary<string, object>>;
                Assert.IsNotNull(frozenList);
                Assert.AreEqual(1, frozenList.Count);
                Assert.AreEqual("steam", frozenList[0]["platform"]);
                Assert.AreEqual("76561198000000001", frozenList[0]["uid"]);
                Assert.IsFalse(frozenList[0].ContainsKey("display_name"));
            }
            finally
            {
                RemoveProvider(captureProvider);
                IdentityManager.ClearAll();
            }
        }

        [Test]
        public void ConfigureStoreChannel_OverridesConfigForBothEventsAndFeedbackContext()
        {
            MethodInfo resetStartup = typeof(AnalyticsBootstrap).GetMethod(
                "ResetStartup",
                BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(resetStartup);

            var config = ScriptableObject.CreateInstance<ZGSAnalyticsConfig>();
            try
            {
                config.EnableAnalytics = true;
                config.appId = "TESTGAME";
                config.zgsServerUrl = "https://example.invalid";
                config.useMemoryOnlyEventStore = true;

                // Editor explicit override beats config.storeChannel="steam".
                resetStartup.Invoke(null, null);
                config.storeChannel = "steam";
                AnalyticsBootstrap.ConfigureStoreChannel("editor");
                AnalyticsBootstrap.Initialize(config, editor: true);
                Assert.AreEqual("editor", AnalyticsConfig.StoreChannel);
                FeedbackContextSnapshot editorSnap = FeedbackContextSnapshot.Capture("sub-ch-editor");
                Assert.AreEqual("editor", editorSnap.StoreChannel);

                // Steam Player explicit override fills blank config.storeChannel for both Events v2 and FeedbackContext.
                resetStartup.Invoke(null, null);
                config.storeChannel = string.Empty;
                AnalyticsBootstrap.ConfigureStoreChannel("steam");
                AnalyticsBootstrap.Initialize(config, editor: false);
                Assert.AreEqual("steam", AnalyticsConfig.StoreChannel);
                FeedbackContextSnapshot steamSnap = FeedbackContextSnapshot.Capture("sub-ch-steam");
                Assert.AreEqual("steam", steamSnap.StoreChannel);
                using (var provider = new ZGSServerProvider("https://example.invalid", "secret-token-12345678", "TESTGAME", useMemoryOnlyStore: true))
                {
                    Assert.IsTrue(provider.TryLogEvent("session_start", new Dictionary<string, object>(), new AnalyticsEventOptions("evt-ch-steam", 0, true)));
                    var store = typeof(ZGSServerProvider)
                        .GetField("_eventStore", BindingFlags.NonPublic | BindingFlags.Instance)
                        .GetValue(provider) as IAnalyticsEventStore;
                    string v2Json = string.Join("\n", store.PeekBatch(8, 1024 * 1024).Select(e => e.EventJson));
                    StringAssert.Contains("\"store_channel\":\"steam\"", v2Json);
                }
            }
            finally
            {
                resetStartup.Invoke(null, null);
                UnityEngine.Object.DestroyImmediate(config);
            }
        }

        [Test]
        public void ManifestBudget_OmitsNestedFeedbackContextDuplicatesAndEnforces64KiBCap()
        {
            Type manifestType = typeof(ZipAttachmentUploader).GetNestedType(
                "UploadManifest",
                BindingFlags.NonPublic);
            Type attachmentType = typeof(ZipAttachmentUploader).GetNestedType(
                "UploadManifestAttachment",
                BindingFlags.NonPublic);
            MethodInfo buildMethod = typeof(ZipAttachmentUploader).GetMethod(
                "BuildManifestBytesWithinBudgetForEntries",
                BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(manifestType);
            Assert.IsNotNull(attachmentType);
            Assert.IsNotNull(buildMethod);

            object manifest = Activator.CreateInstance(manifestType);
            manifestType.GetField("submissionId").SetValue(manifest, "sub-nested-64k");
            var attachments = (IList)manifestType.GetField("attachments").GetValue(manifest);

            void AddRecord(string path, string entryName, string status)
            {
                object rec = Activator.CreateInstance(attachmentType);
                attachmentType.GetField("path").SetValue(rec, path);
                attachmentType.GetField("entryName").SetValue(rec, entryName);
                attachmentType.GetField("originalBytes").SetValue(rec, 128L);
                attachmentType.GetField("includedBytes").SetValue(rec, status == "included" ? 128L : 0L);
                attachmentType.GetField("status").SetValue(rec, status);
                attachmentType.GetField("reason").SetValue(rec, status == "included" ? "ok" : "entry_budget_exceeded");
                attachments.Add(rec);
            }

            const string canonicalFeedback = "root/Feedback.txt";
            const string canonicalContext = "root/Diagnostics/FeedbackContext.json";
            AddRecord("Feedback.txt", canonicalFeedback, "included");
            AddRecord("Diagnostics/FeedbackContext.json", canonicalContext, "included");
            for (int i = 0; i < 512; i++)
            {
                AddRecord(
                    $"history/run_{i:D4}/Diagnostics/FeedbackContext.json",
                    $"root/history/run_{i:D4}/Diagnostics/FeedbackContext.json",
                    i < 80 ? "included" : "skipped");
            }

            byte[] manifestBytes = (byte[])buildMethod.Invoke(
                null,
                new object[] { manifest, 64L * 1024L, canonicalFeedback, canonicalContext });
            Assert.LessOrEqual(manifestBytes.Length, 64 * 1024, "Manifest must never exceed 64 KiB even with 512 nested same-named entries.");
            Assert.IsTrue((bool)manifestType.GetField("manifestTruncated").GetValue(manifest));
            string json = Encoding.UTF8.GetString(manifestBytes);
            StringAssert.Contains(canonicalFeedback, json);
            StringAssert.Contains(canonicalContext, json);
        }

        private static string ReadEntry(ZipArchive zip, string name)
        {
            using Stream stream = zip.GetEntry(name).Open();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }

        private static void Exhaust(IEnumerator coroutine)
        {
            while (coroutine.MoveNext())
            {
                if (coroutine.Current is IEnumerator nested)
                    Exhaust(nested);
            }
        }

        private static void SetQueueField(string name, object value)
        {
            FieldInfo field = typeof(FeedbackUploadQueue).GetField(
                name,
                BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(field, name);
            field.SetValue(null, value);
        }

        private static void RemoveProvider(IAnalyticsProvider provider)
        {
            FieldInfo field = typeof(AnalyticsService).GetField(
                "_providers",
                BindingFlags.NonPublic | BindingFlags.Static);
            if (field?.GetValue(null) is IList<IAnalyticsProvider> list)
                list.Remove(provider);
        }

        private sealed class CapturingProvider : IAnalyticsEnqueueProvider
        {
            public Dictionary<string, object> LastBugReportProps { get; private set; }

            public void Initialize(string userId) { }
            public void LogEvent(string eventName, Dictionary<string, object> parameters = null) { }
            public void SetUserProperty(string key, object value) { }
            public void TrackScreen(string screenName) { }
            public void LogError(string error, string stackTrace) { }

            public bool TryLogEvent(string eventName, Dictionary<string, object> parameters, AnalyticsEventOptions options)
            {
                if (eventName == "bug_report")
                    LastBugReportProps = parameters != null ? new Dictionary<string, object>(parameters) : null;
                return true;
            }
        }
    }
}
