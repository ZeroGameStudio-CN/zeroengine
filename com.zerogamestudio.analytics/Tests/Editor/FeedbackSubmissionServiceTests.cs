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
using UnityEngine.TestTools;

namespace ZGS.Analytics.Tests.Editor
{
    [TestFixture]
    public sealed class FeedbackSubmissionServiceTests
    {
        private string _queueKey;
        private string _root;
        private string _previousServerUrl;
        private string _previousSecret;
        private string _previousUploadSecret;
        private string _previousAppId;

        [SetUp]
        public void SetUp()
        {
            _queueKey = "zgs_feedback_submission_tests_" + Guid.NewGuid().ToString("N");
            _root = Path.Combine(Path.GetTempPath(), _queueKey);
            SetQueueField("_feedbackDirectoryOverride", _root);
            _previousServerUrl = AnalyticsConfig.ServerUrl;
            _previousSecret = AnalyticsConfig.Secret;
            _previousUploadSecret = AnalyticsConfig.UploadSecret;
            _previousAppId = AnalyticsConfig.AppId;

            AnalyticsConfig.ServerUrl = string.Empty;
            AnalyticsConfig.Secret = string.Empty;
            AnalyticsConfig.UploadSecret = string.Empty;
            AnalyticsConfig.AppId = "TEST";
            SetQueueField("_queueKeyOverride", _queueKey);
            SetQueueField("_pendingUploads", null);
            SetQueueField("_persistQueueOverride", null);
            SetQueueField("_tryUploadOverride", null);
            SetQueueField("_backgroundRunning", false);
            SetQueueField("QueuedSubmissionSucceeded", null);
            SetQueueField("QueuedSubmissionFailed", null);
            PlayerPrefs.DeleteKey(_queueKey);
            FeedbackUploadQueue.Initialize();
            InvokeSubmissionReset();
        }

        [TearDown]
        public void TearDown()
        {
            InvokeSubmissionReset();
            SetQueueField("_backgroundRunning", true);
            FeedbackUploadQueue.ClearQueue();
            PlayerPrefs.DeleteKey(_queueKey);
            PlayerPrefs.Save();
            SetQueueField("_queueKeyOverride", null);
            SetQueueField("_feedbackDirectoryOverride", null);
            SetQueueField("_pendingUploads", null);
            SetQueueField("_persistQueueOverride", null);
            SetQueueField("_tryUploadOverride", null);
            SetQueueField("QueuedSubmissionSucceeded", null);
            SetQueueField("QueuedSubmissionFailed", null);

            AnalyticsConfig.ServerUrl = _previousServerUrl;
            AnalyticsConfig.Secret = _previousSecret;
            AnalyticsConfig.UploadSecret = _previousUploadSecret;
            AnalyticsConfig.AppId = _previousAppId;
            if (Directory.Exists(_root))
                Directory.Delete(_root, true);
        }

        [Test]
        public void Submit_InvalidRequest_CompletesExactlyOnce()
        {
            int callbackCount = 0;
            FeedbackSubmissionResult observed = default;

            Exhaust(FeedbackSubmissionService.Submit(
                new FeedbackSubmissionRequest { UserMessage = "  " },
                result =>
                {
                    callbackCount++;
                    observed = result;
                }));

            Assert.AreEqual(1, callbackCount);
            Assert.IsFalse(observed.AcceptedLocally);
            Assert.AreEqual(FeedbackSubmissionFailure.InvalidRequest, observed.Failure);
            Assert.AreEqual("F001", observed.FailureCode);
            Assert.AreEqual(0, FeedbackUploadQueue.PendingCount);
        }

        [Test]
        public void Submit_NotConfigured_CompletesExactlyOnce()
        {
            int callbackCount = 0;
            FeedbackSubmissionResult observed = default;

            Exhaust(FeedbackSubmissionService.Submit(
                new FeedbackSubmissionRequest { UserMessage = "Broken" },
                result =>
                {
                    callbackCount++;
                    observed = result;
                }));

            Assert.AreEqual(1, callbackCount);
            Assert.AreEqual(FeedbackSubmissionFailure.NotConfigured, observed.Failure);
            Assert.AreEqual("F002", observed.FailureCode);
        }

        [Test]
        public void UploadFailure_ForwardsTypedResultAndIsolatesThrowingObserver()
        {
            typeof(FeedbackSubmissionService).GetMethod("EnsureQueueEventSubscribed", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null);
            int observed = 0;
            FeedbackSubmissionService.UploadFailed += _ => throw new InvalidOperationException();
            FeedbackSubmissionService.UploadFailed += failure =>
            {
                observed++;
                Assert.AreEqual("current-submission", failure.SubmissionId);
                Assert.AreEqual("F403", failure.FailureCode);
                Assert.AreEqual(403, failure.HttpStatusCode);
                Assert.AreEqual("server-request-1", failure.RequestId);
            };
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("\\[FeedbackUpload\\] failed code=F403.*"));
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("\\[FeedbackSubmission\\] status_callback_failed code=F403.*"));
            FeedbackUploadQueue.ReportUploadFailure("current-submission", "F403", "ProtocolError", 403, "server-request-1");
            Assert.AreEqual(1, observed);
        }

        [Test]
        public void Submit_Configured_PersistsQueueBeforeReturningAccepted()
        {
            ConfigureUpload();
            SetQueueField("_backgroundRunning", true);
            int callbackCount = 0;
            FeedbackSubmissionResult observed = default;

            Exhaust(FeedbackSubmissionService.Submit(
                new FeedbackSubmissionRequest { UserMessage = "Broken", UserName = "Tester" },
                result =>
                {
                    callbackCount++;
                    observed = result;
                }));

            Assert.AreEqual(1, callbackCount);
            Assert.IsTrue(observed.AcceptedLocally);
            Assert.AreEqual(32, observed.SubmissionId.Length);
            StringAssert.Contains(observed.SubmissionId, PlayerPrefs.GetString(_queueKey));
            Assert.AreEqual(1, FeedbackUploadQueue.PendingCount);
        }

        [Test]
        public void Submit_ContributorFailure_DoesNotRejectCoreFeedback()
        {
            ConfigureUpload();
            SetQueueField("_backgroundRunning", true);
            FeedbackSubmissionResult observed = default;

            Exhaust(FeedbackSubmissionService.Submit(
                new FeedbackSubmissionRequest
                {
                    UserMessage = "Broken",
                    Contributors = new IFeedbackPackageContributor[] { new ThrowingContributor() }
                },
                result => observed = result));

            Assert.IsTrue(observed.AcceptedLocally);
            StringAssert.Contains("InvalidOperationException", PlayerPrefs.GetString(_queueKey).Length > 0
                ? ReadQueuedManifest()
                : string.Empty);
        }

        [Test]
        public void LegacyDefaultUploader_UsesQueueFirstPathWithoutForegroundUpload()
        {
            ConfigureUpload();
            SetQueueField("_backgroundRunning", true);
            int foregroundUploadCalls = 0;
            SetQueueField(
                "_tryUploadOverride",
                (Func<FeedbackUploadQueue.PendingUpload, Action<bool>, IEnumerator>)
                ((_, callback) =>
                {
                    foregroundUploadCalls++;
                    callback(false);
                    return Empty();
                }));

            Exhaust(new ZipAttachmentUploader().Upload(new AttachmentUploadRequest
            {
                UserMessage = "Broken",
                UserName = "Tester"
            }));

            Assert.AreEqual(0, foregroundUploadCalls);
            Assert.AreEqual(1, FeedbackUploadQueue.PendingCount);
        }

        [Test]
        public void TryCreateFeedbackZip_WritesLogicalContributorDataWithoutPrivateManifestValues()
        {
            string sourcePath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".sav");
            File.WriteAllText(sourcePath, "save");
            string zipPath = null;

            try
            {
                var request = new FeedbackSubmissionRequest
                {
                    UserMessage = "private body",
                    Contact = "private@example.com",
                    UserName = "Tester"
                };
                var collector = new FeedbackPackageCollector();
                collector.AddFile(
                    sourcePath,
                    "SaveData/main.sav",
                    FeedbackAttachmentKind.ProjectState,
                    FeedbackAttachmentPriority.ProjectState);
                collector.AddText("Diagnostics/System.txt", "system", FeedbackAttachmentPriority.Diagnostic);
                collector.AddMetadata("build", "123");
                collector.AddMetadata("auth_token", "secret-value");

                Assert.IsTrue(ZipAttachmentUploader.TryCreateFeedbackZip(
                    request,
                    collector,
                    "0123456789abcdef0123456789abcdef",
                    "{}",
                    out zipPath,
                    out _,
                    out _));

                using ZipArchive zip = ZipFile.OpenRead(zipPath);
                string[] names = zip.Entries.Select(entry => entry.FullName).ToArray();
                Assert.IsTrue(names.Any(name => name.EndsWith("/SaveData/main.sav", StringComparison.Ordinal)));
                Assert.IsTrue(names.Any(name => name.EndsWith("/Diagnostics/System.txt", StringComparison.Ordinal)));
                string manifestName = names.Single(name => name.EndsWith("/UploadManifest.json", StringComparison.Ordinal));
                string manifest = ReadEntry(zip, manifestName);
                StringAssert.Contains("0123456789abcdef0123456789abcdef", manifest);
                StringAssert.Contains("SaveData/main.sav", manifest);
                StringAssert.Contains("<redacted>", manifest);
                StringAssert.DoesNotContain(sourcePath, manifest);
                StringAssert.DoesNotContain("private body", manifest);
                StringAssert.DoesNotContain("private@example.com", manifest);
                StringAssert.DoesNotContain("secret-value", manifest);
            }
            finally
            {
                if (File.Exists(sourcePath))
                    File.Delete(sourcePath);
                if (!string.IsNullOrEmpty(zipPath) && File.Exists(zipPath))
                    File.Delete(zipPath);
            }
        }

        [Test]
        public void ColdStartRestoredQueue_DeliversPublicSuccessAndFailureEvents_WithoutPriorSubmit()
        {
            string zipPath = Path.Combine(Path.GetTempPath(), "ZGS_ColdStart_" + Guid.NewGuid().ToString("N") + ".zip");
            File.WriteAllBytes(zipPath, Encoding.UTF8.GetBytes("PK\x05\x06cold-start-test"));
            const string submissionId = "fedcba9876543210fedcba9876543210";

            FeedbackUploadFailure? observedFailure = null;
            FeedbackUploadCompletion? observedCompletion = null;
            Action<FeedbackUploadFailure> onFailed = f => observedFailure = f;
            Action<FeedbackUploadCompletion> onSucceeded = c => observedCompletion = c;

            try
            {
                // Simulate cold start: runtime state reset, no Submit() called, no reflection hook.
                InvokeSubmissionReset();
                FeedbackSubmissionService.UploadFailed += onFailed;
                FeedbackSubmissionService.UploadSucceeded += onSucceeded;

                Assert.IsTrue(FeedbackUploadQueue.TryEnqueue(submissionId, zipPath, "POB_v1", "Tester"));

                LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("\\[FeedbackUpload\\] failed code=F201.*"));
                SetQueueField("_tryUploadDetailedOverride", new Func<FeedbackUploadQueue.PendingUpload, Action<FeedbackUploadAttempt>, IEnumerator>(
                    (pending, done) =>
                    {
                        FeedbackUploadQueue.ReportUploadFailure(
                            pending.submissionId,
                            FeedbackFailureCodes.Connection,
                            "offline",
                            attempt: pending.retryCount + 1);
                        done?.Invoke(new FeedbackUploadAttempt(false, FeedbackFailureCodes.Connection, reason: "offline"));
                        return Empty();
                    }));
                Exhaust(FeedbackUploadQueue.ProcessPendingUploads());
                Assert.IsTrue(observedFailure.HasValue, "UploadFailed must fire for restored/pending items without prior Submit().");
                Assert.AreEqual(submissionId, observedFailure.Value.SubmissionId);
                Assert.AreEqual(FeedbackFailureCodes.Connection, observedFailure.Value.FailureCode);

                SetQueueField("_tryUploadDetailedOverride", new Func<FeedbackUploadQueue.PendingUpload, Action<FeedbackUploadAttempt>, IEnumerator>(
                    (_, done) =>
                    {
                        done?.Invoke(new FeedbackUploadAttempt(true, string.Empty, httpStatusCode: 200));
                        return Empty();
                    }));
                Exhaust(FeedbackUploadQueue.ProcessPendingUploads());
                Assert.IsTrue(observedCompletion.HasValue, "UploadSucceeded must fire for restored/pending items without prior Submit().");
                Assert.AreEqual(submissionId, observedCompletion.Value.SubmissionId);
            }
            finally
            {
                FeedbackSubmissionService.UploadFailed -= onFailed;
                FeedbackSubmissionService.UploadSucceeded -= onSucceeded;
                SetQueueField("_tryUploadDetailedOverride", null);
                if (File.Exists(zipPath))
                    File.Delete(zipPath);
            }
        }

        private string ReadQueuedManifest()
        {
            var pending = (IList<FeedbackUploadQueue.PendingUpload>)typeof(FeedbackUploadQueue)
                .GetField("_pendingUploads", BindingFlags.NonPublic | BindingFlags.Static)
                .GetValue(null);
            string zipPath = pending.Single().zipPath;
            using ZipArchive zip = ZipFile.OpenRead(zipPath);
            string name = zip.Entries.Single(entry =>
                entry.FullName.EndsWith("/UploadManifest.json", StringComparison.Ordinal)).FullName;
            return ReadEntry(zip, name);
        }

        private static string ReadEntry(ZipArchive zip, string name)
        {
            using Stream stream = zip.GetEntry(name).Open();
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        private static void ConfigureUpload()
        {
            AnalyticsConfig.ServerUrl = "https://example.invalid";
            AnalyticsConfig.UploadSecret = "test-secret";
        }

        private static void Exhaust(IEnumerator coroutine)
        {
            while (coroutine.MoveNext())
            {
                if (coroutine.Current is IEnumerator nested)
                    Exhaust(nested);
            }
        }

        private static IEnumerator Empty()
        {
            yield break;
        }

        private static void InvokeSubmissionReset()
        {
            MethodInfo method = typeof(FeedbackSubmissionService).GetMethod(
                "ResetRuntimeState",
                BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(method);
            method.Invoke(null, null);
        }

        private static void SetQueueField(string name, object value)
        {
            FieldInfo field = typeof(FeedbackUploadQueue).GetField(
                name,
                BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(field, name);
            field.SetValue(null, value);
        }

        private sealed class ThrowingContributor : IFeedbackPackageContributor
        {
            public void Collect(FeedbackPackageContext context, FeedbackPackageCollector collector)
            {
                throw new InvalidOperationException("private contributor message");
            }
        }
    }
}
