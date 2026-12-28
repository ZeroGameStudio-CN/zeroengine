using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ZGS.Analytics
{
    public static class FeedbackSubmissionService
    {
        private const string PreviousPlayerLogFileName = "Player-prev.log";
        private static readonly HashSet<string> ReservedBugReportKeys =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "report_type", "error_type", "message", "submission_id", "timeline",
                "device", "contact", "user_name", "identities", "event_id",
                "_ingest_meta", "secret"
            };
        private static bool _queueEventSubscribed;

        /// <summary>
        /// 可选的反馈上下文补充信号提供者（如 Steam Deck / 发行渠道 / 构建版本），在每次提交时冻结采集。
        /// </summary>
        public static Func<FeedbackContextSupplement> ContextSupplementProvider { get; set; }

        private static readonly object EventSync = new object();
        private static event Action<FeedbackUploadCompletion> _uploadSucceeded;
        private static event Action<FeedbackUploadFailure> _uploadFailed;

        public static event Action<FeedbackUploadCompletion> UploadSucceeded
        {
            add
            {
                lock (EventSync)
                {
                    EnsureQueueEventSubscribedLocked();
                    _uploadSucceeded += value;
                }
            }
            remove
            {
                lock (EventSync)
                {
                    _uploadSucceeded -= value;
                }
            }
        }

        public static event Action<FeedbackUploadFailure> UploadFailed
        {
            add
            {
                lock (EventSync)
                {
                    EnsureQueueEventSubscribedLocked();
                    _uploadFailed += value;
                }
            }
            remove
            {
                lock (EventSync)
                {
                    _uploadFailed -= value;
                }
            }
        }

        public static event Action<FeedbackSubmissionStatus> StatusChanged
        {
            add => FeedbackUploadQueue.SubmissionStateChanged += value;
            remove => FeedbackUploadQueue.SubmissionStateChanged -= value;
        }

        public static IReadOnlyList<FeedbackSubmissionStatus> GetRecentSubmissions() =>
            FeedbackUploadQueue.GetRecentSubmissions();

        public static bool RetrySubmission(string submissionId) =>
            FeedbackUploadQueue.RetrySubmission(submissionId);

        public static void MarkSuccessNotified(string submissionId) =>
            FeedbackUploadQueue.MarkSuccessNotified(submissionId);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetRuntimeState()
        {
            lock (EventSync)
            {
                if (_queueEventSubscribed)
                {
                    FeedbackUploadQueue.QueuedSubmissionSucceeded -= HandleQueuedSubmissionSucceeded;
                    FeedbackUploadQueue.QueuedSubmissionFailed -= HandleQueuedSubmissionFailed;
                }

                _queueEventSubscribed = false;
                _uploadSucceeded = null;
                _uploadFailed = null;
            }

            ContextSupplementProvider = null;
        }

        internal static FeedbackContextSupplement ResolveContextSupplement(FeedbackSubmissionRequest request)
        {
            if (request?.ContextSupplement != null)
                return request.ContextSupplement;

            Func<FeedbackContextSupplement> provider = ContextSupplementProvider;
            if (provider == null)
                return null;

            try
            {
                return provider();
            }
            catch (Exception exception)
            {
                AnalyticsLog.LogWarning(
                    $"[FeedbackSubmission] Context supplement provider failed: {exception.GetType().Name}");
                return null;
            }
        }

        public static IEnumerator Submit(
            FeedbackSubmissionRequest request,
            Action<FeedbackSubmissionResult> completed)
        {
            bool callbackInvoked = false;
            string submissionId = string.Empty;
            bool enteredFeedbackPhase = false;

            try
            {
                if (request == null || string.IsNullOrWhiteSpace(request.UserMessage))
                {
                    Complete(
                        completed,
                        ref callbackInvoked,
                        new FeedbackSubmissionResult(
                            string.Empty,
                            false,
                            FeedbackSubmissionFailure.InvalidRequest));
                }
                else if (!AnalyticsConfig.IsEffectiveUploadConfigured)
                {
                    Complete(
                        completed,
                        ref callbackInvoked,
                        new FeedbackSubmissionResult(
                            string.Empty,
                            false,
                            FeedbackSubmissionFailure.NotConfigured));
                }
                else
                {
                    CrashSentinel.EnterTransientPhase("feedback-submit", persistImmediately: true);
                    enteredFeedbackPhase = true;
                    submissionId = Guid.NewGuid().ToString("N");
                    FeedbackContextSnapshot contextSnapshot = FeedbackContextSnapshot.Capture(
                        submissionId,
                        ResolveContextSupplement(request));
                    byte[] feedbackContextBytes = contextSnapshot.ToUtf8Bytes();
                    TimelineLogger.TimelineEntry[] entries = request.TimelineEntries ?? TimelineLogger.GetSnapshot();
                    FeedbackTimelineSnapshot timeline = FeedbackTimelineSerializer.Create(entries);
                    var collector = new FeedbackPackageCollector();
                    CollectDefaultAttachments(request, collector);
                    CollectProjectAttachments(request, submissionId, collector);

                    if (!ZipAttachmentUploader.TryCreateFeedbackZip(
                            request,
                            collector,
                            submissionId,
                            timeline.Json,
                            out string zipPath,
                            out string version,
                            out string safeUserName,
                            feedbackContextBytes))
                    {
                        Complete(
                            completed,
                            ref callbackInvoked,
                            new FeedbackSubmissionResult(
                                submissionId,
                                false,
                                FeedbackSubmissionFailure.PackageCreationFailed));
                    }
                    else
                    {
                        EnsureQueueEventSubscribed();
                        if (!FeedbackUploadQueue.TryEnqueue(
                                submissionId,
                                zipPath,
                                version,
                                safeUserName))
                        {
                            if (!FeedbackUploadQueue.ContainsQueuedZipPath(zipPath))
                                DeleteIfExists(zipPath);
                            Complete(
                                completed,
                                ref callbackInvoked,
                                new FeedbackSubmissionResult(
                                    submissionId,
                                    false,
                                    FeedbackUploadQueue.IsFull
                                        ? FeedbackSubmissionFailure.QueueFull
                                        : FeedbackSubmissionFailure.QueuePersistenceFailed));
                        }
                        else
                        {
                            Complete(
                                completed,
                                ref callbackInvoked,
                                new FeedbackSubmissionResult(
                                    submissionId,
                                    true,
                                    FeedbackSubmissionFailure.None));
                            LogStructuredBugReport(request, submissionId, timeline.StructuredEvents, contextSnapshot);
                            Debug.Log($"[FeedbackSubmission] queued submission={submissionId}");
                        }
                    }
                }
            }
            catch (Exception exception)
            {
                AnalyticsLog.LogWarning(
                    $"[FeedbackSubmission] Package creation failed for {submissionId}: {exception.GetType().Name}");
                Complete(
                    completed,
                    ref callbackInvoked,
                    new FeedbackSubmissionResult(
                        submissionId,
                        false,
                        FeedbackSubmissionFailure.PackageCreationFailed));
            }
            finally
            {
                if (enteredFeedbackPhase)
                    CrashSentinel.ExitTransientPhase("feedback-submit");
            }

            yield break;
        }

        private static void CollectDefaultAttachments(
            FeedbackSubmissionRequest request,
            FeedbackPackageCollector collector)
        {
            string consoleLogPath = Application.consoleLogPath;
            AddLogIfPresent(collector, consoleLogPath, "Player.log");
            string logDirectory = !string.IsNullOrEmpty(consoleLogPath)
                ? Path.GetDirectoryName(consoleLogPath)
                : null;
            if (!string.IsNullOrEmpty(logDirectory))
            {
                AddLogIfPresent(
                    collector,
                    Path.Combine(logDirectory, PreviousPlayerLogFileName),
                    PreviousPlayerLogFileName);
            }

            if (request.FilesToInclude == null)
                return;

            foreach (string path in request.FilesToInclude)
            {
                if (string.IsNullOrWhiteSpace(path))
                    continue;

                bool screenshot = IsImageFile(path);
                collector.AddFile(
                    path,
                    Path.GetFileName(path),
                    screenshot ? FeedbackAttachmentKind.Screenshot : FeedbackAttachmentKind.Generic,
                    screenshot ? FeedbackAttachmentPriority.Screenshot : FeedbackAttachmentPriority.Generic);
            }
        }

        private static void CollectProjectAttachments(
            FeedbackSubmissionRequest request,
            string submissionId,
            FeedbackPackageCollector collector)
        {
            if (request.Contributors == null)
                return;

            var context = new FeedbackPackageContext(submissionId);
            for (int i = 0; i < request.Contributors.Length; i++)
            {
                IFeedbackPackageContributor contributor = request.Contributors[i];
                if (contributor == null)
                    continue;

                try
                {
                    contributor.Collect(context, collector);
                }
                catch (Exception exception)
                {
                    collector.AddMetadata(
                        "contributor_error_" + i,
                        exception.GetType().Name);
                    AnalyticsLog.LogWarning(
                        $"[FeedbackSubmission] Contributor {i} failed: {exception.GetType().Name}");
                }
            }
        }

        private static void AddLogIfPresent(
            FeedbackPackageCollector collector,
            string path,
            string archiveName)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return;

            collector.AddFile(
                path,
                archiveName,
                FeedbackAttachmentKind.Log,
                FeedbackAttachmentPriority.Diagnostic);
        }

        private static void LogStructuredBugReport(
            FeedbackSubmissionRequest request,
            string submissionId,
            List<Dictionary<string, object>> timeline,
            FeedbackContextSnapshot contextSnapshot)
        {
            var props = new Dictionary<string, object>();
            if (request.ExtraData != null)
            {
                foreach (KeyValuePair<string, object> pair in request.ExtraData)
                {
                    if (string.IsNullOrWhiteSpace(pair.Key) ||
                        ReservedBugReportKeys.Contains(pair.Key) ||
                        FeedbackTimelineSerializer.IsSensitiveKey(pair.Key))
                    {
                        continue;
                    }
                    props[pair.Key] = pair.Value;
                }
            }

            props["report_type"] = "bug";
            props["error_type"] = "UserReport";
            props["message"] = request.UserMessage ?? string.Empty;
            props["submission_id"] = submissionId;
            props["timeline"] = timeline;
            props["device"] = new Dictionary<string, object>
            {
                ["platform"] = contextSnapshot?.RuntimePlatform ?? Application.platform.ToString(),
                ["os"] = contextSnapshot?.OperatingSystem ?? SystemInfo.operatingSystem,
                ["device_model"] = contextSnapshot?.DeviceModel ?? SystemInfo.deviceModel,
                ["ram_mb"] = contextSnapshot?.SystemMemoryMb ?? SystemInfo.systemMemorySize,
                ["gpu"] = contextSnapshot?.GraphicsDeviceName ?? SystemInfo.graphicsDeviceName,
                ["app_version"] = contextSnapshot?.AppVersion ?? Application.version
            };

            if (contextSnapshot != null)
                props["identities"] = contextSnapshot.ToSanitizedIdentityList();

            if (!string.IsNullOrWhiteSpace(request.Contact))
                props["contact"] = request.Contact;
            if (!string.IsNullOrWhiteSpace(request.UserName))
                props["user_name"] = request.UserName;

            bool accepted = AnalyticsService.TryLogEvent(
                "bug_report",
                props,
                new AnalyticsEventOptions("feedback." + submissionId, 0, true));
            if (!accepted)
            {
                AnalyticsLog.LogWarning(
                    $"[FeedbackSubmission] Structured event was not accepted for {submissionId}");
            }
        }

        private static void EnsureQueueEventSubscribed()
        {
            lock (EventSync)
            {
                EnsureQueueEventSubscribedLocked();
            }
        }

        private static void EnsureQueueEventSubscribedLocked()
        {
            if (_queueEventSubscribed)
                return;

            FeedbackUploadQueue.QueuedSubmissionSucceeded += HandleQueuedSubmissionSucceeded;
            FeedbackUploadQueue.QueuedSubmissionFailed += HandleQueuedSubmissionFailed;
            _queueEventSubscribed = true;
        }

        private static void HandleQueuedSubmissionSucceeded(FeedbackUploadCompletion completion)
        {
            Action<FeedbackUploadCompletion> handlers;
            lock (EventSync)
                handlers = _uploadSucceeded;
            if (handlers == null)
                return;

            foreach (Action<FeedbackUploadCompletion> handler in handlers.GetInvocationList())
            {
                try
                {
                    handler(completion);
                }
                catch (Exception exception)
                {
                    Debug.LogWarning(
                        $"[FeedbackSubmission] status_callback_failed code=F299 submission={FeedbackFailureCodes.SafeDiagnosticId(completion.SubmissionId)} stage=success reason={exception.GetType().Name}");
                }
            }
        }

        private static void HandleQueuedSubmissionFailed(FeedbackUploadFailure failure)
        {
            Action<FeedbackUploadFailure> handlers;
            lock (EventSync)
                handlers = _uploadFailed;
            if (handlers == null)
                return;
            foreach (Action<FeedbackUploadFailure> handler in handlers.GetInvocationList())
            {
                try { handler(failure); }
                catch (Exception exception)
                {
                    Debug.LogWarning($"[FeedbackSubmission] status_callback_failed code={failure.FailureCode} submission={FeedbackFailureCodes.SafeDiagnosticId(failure.SubmissionId)} stage=failure reason={exception.GetType().Name}");
                }
            }
        }

        private static void Complete(
            Action<FeedbackSubmissionResult> completed,
            ref bool callbackInvoked,
            FeedbackSubmissionResult result)
        {
            if (callbackInvoked)
                return;

            callbackInvoked = true;
            if (!result.AcceptedLocally)
                Debug.LogWarning($"[FeedbackSubmission] failed code={result.FailureCode} submission={FeedbackFailureCodes.SafeDiagnosticId(result.SubmissionId)} reason={result.Failure}");
            try
            {
                completed?.Invoke(result);
            }
            catch (Exception exception)
            {
                AnalyticsLog.LogWarning(
                    $"[FeedbackSubmission] Completion callback failed: {exception.GetType().Name}");
            }
        }

        private static bool IsImageFile(string path)
        {
            string extension = Path.GetExtension(path);
            return string.Equals(extension, ".png", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(extension, ".jpg", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(extension, ".jpeg", StringComparison.OrdinalIgnoreCase);
        }

        private static void DeleteIfExists(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // Best effort cleanup only.
            }
        }
    }
}
