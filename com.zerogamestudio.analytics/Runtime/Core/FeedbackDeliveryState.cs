using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Networking;
using ZeroEngine.PlayerRouting;
using ZeroEngine.PlayerRouting.Unity;

namespace ZGS.Analytics
{
    public enum FeedbackDeliveryState
    {
        Queued, Uploading, Retrying, Received, Failed, NeedsAction, Stopped
    }

    /// <summary>Delivery evidence, independent of an individual upload attempt.</summary>
    public readonly struct FeedbackSubmissionStatus
    {
        public string SubmissionId { get; }
        public FeedbackDeliveryState State { get; }
        public string FailureCode { get; }
        public string Reason { get; }
        public long CreatedAt { get; }
        public long UpdatedAt { get; }
        public long NextAttemptAt { get; }
        public int Attempts { get; }
        public bool PartialAttachments { get; }
        public bool SuccessNotified { get; }
        public bool AutomaticRetryScheduled { get; }
        public string ReceiptId { get; }

        internal FeedbackSubmissionStatus(FeedbackUploadQueue.PendingUpload item)
        {
            SubmissionId = item.submissionId;
            State = item.hasServerReceipt ? FeedbackDeliveryState.Received : item.deliveryState;
            FailureCode = item.lastFailureCode;
            Reason = item.lastFailureReason;
            CreatedAt = item.createdAt;
            UpdatedAt = item.updatedAt;
            NextAttemptAt = item.nextAttemptAt;
            Attempts = Math.Max(item.retryCount, item.attemptCount);
            PartialAttachments = item.partialAttachments;
            SuccessNotified = item.successNotified;
            ReceiptId = item.serverReceiptId ?? string.Empty;
            AutomaticRetryScheduled = AnalyticsConfig.IsEffectiveUploadConfigured && (State == FeedbackDeliveryState.Queued ||
                State == FeedbackDeliveryState.Uploading || State == FeedbackDeliveryState.Retrying ||
                (State == FeedbackDeliveryState.NeedsAction && NextAttemptAt > 0));
        }
    }

    public static partial class FeedbackUploadQueue
    {
        private static List<PendingUpload> _recentSubmissions = new();
        public static event Action<FeedbackSubmissionStatus> SubmissionStateChanged;
        public static bool IsProcessing => _isProcessing;
        public static bool IsFull => PendingCount >= MaxPendingCount;
        public static bool StorageReadable
        {
            get
            {
                if (AnalyticsBootstrap.IsAutomationIsolated) return true;
                if (_pendingUploads == null) LoadQueue();
                return !_queueReadFailed;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetDeliveryObservers()
        {
            SubmissionStateChanged = null;
            _recentSubmissions = new List<PendingUpload>();
            _networkReachabilityProvider = null;
        }

        public static IReadOnlyList<FeedbackSubmissionStatus> GetRecentSubmissions()
        {
            if (AnalyticsBootstrap.IsAutomationIsolated) return Array.Empty<FeedbackSubmissionStatus>();
            if (_pendingUploads == null) LoadQueue();
            var records = new Dictionary<string, PendingUpload>(StringComparer.Ordinal);
            foreach (PendingUpload item in _pendingUploads)
                if (!string.IsNullOrEmpty(item.submissionId)) records[item.submissionId] = item;
            foreach (PendingUpload item in _recentSubmissions)
                if (!string.IsNullOrEmpty(item.submissionId)) records[item.submissionId] = item;
            var sorted = new List<PendingUpload>(records.Values);
            sorted.Sort((left, right) => right.createdAt.CompareTo(left.createdAt));
            var result = new List<FeedbackSubmissionStatus>(sorted.Count);
            foreach (PendingUpload item in sorted) result.Add(new FeedbackSubmissionStatus(item));
            return result;
        }

        /// <summary>Retries the existing identity without constructing another ZIP.</summary>
        public static bool RetrySubmission(string submissionId)
        {
            if (AnalyticsBootstrap.IsAutomationIsolated || _isProcessing) return false;
            if (_pendingUploads == null) LoadQueue();
            PendingUpload item = _pendingUploads.Find(p => p.submissionId == submissionId);
            if (item == null || item.hasServerReceipt) return false;
            item.blocked = false;
            item.blockedUntil = 0;
            item.nextAttemptAt = 0;
            item.allowCellularImmediateAttempt = true;
            SetDeliveryState(item, FeedbackDeliveryState.Retrying);
            TryPersistQueue(_pendingUploads);
            _queueMutationVersion++;
            StartBackgroundProcessing();
            return true;
        }

        public static void MarkSuccessNotified(string submissionId)
        {
            if (AnalyticsBootstrap.IsAutomationIsolated) return;
            if (_pendingUploads == null) LoadQueue();
            if (_queueReadFailed) return;
            bool changed = false;
            foreach (PendingUpload item in _pendingUploads)
                if (item.submissionId == submissionId && item.hasServerReceipt && !item.successNotified)
                { item.successNotified = true; changed = true; }
            foreach (PendingUpload item in _recentSubmissions)
                if (item.submissionId == submissionId && item.hasServerReceipt && !item.successNotified)
                { item.successNotified = true; changed = true; }
            if (changed) TryPersistQueue(_pendingUploads);
        }

        private static void PinLegacyTicketAnchorBeforeStatusUpdate(PendingUpload item)
        {
            if (item == null ||
                string.IsNullOrEmpty(item.activeCommitToken) ||
                item.activeCommitExpiresAtUtc > 0 ||
                item.lastAttemptAt > 0)
                return;

            long anchor = item.updatedAt > 0 ? item.updatedAt : item.createdAt;
            if (anchor > 0)
                item.lastAttemptAt = anchor;
        }

        private static void SetDeliveryState(PendingUpload item, FeedbackDeliveryState state)
        {
            if (item.hasServerReceipt && state != FeedbackDeliveryState.Received) return;
            PinLegacyTicketAnchorBeforeStatusUpdate(item);
            bool changed = item.deliveryState != state || item.updatedAt == 0;
            item.deliveryState = state;
            item.updatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (changed) PublishDeliveryState(item);
        }

        private static void PublishDeliveryState(PendingUpload item)
        {
            if (string.IsNullOrEmpty(item.submissionId)) return;
            var snapshot = new FeedbackSubmissionStatus(item);
            Debug.Log($"[FeedbackSubmission] state={snapshot.State} submission={FeedbackFailureCodes.SafeDiagnosticId(item.submissionId)} attempt={item.retryCount} next_attempt_utc={item.nextAttemptAt}");
            bool failedAttempt = snapshot.State == FeedbackDeliveryState.Retrying ||
                snapshot.State == FeedbackDeliveryState.NeedsAction || snapshot.State == FeedbackDeliveryState.Failed;
            AnalyticsService.TryLogEvent("feedback_submission_state", new Dictionary<string, object>
            {
                ["submission_id"] = item.submissionId,
                ["delivery_state"] = snapshot.State.ToString(),
                ["observed_utc"] = DateTimeOffset.UtcNow.ToString("O"),
                ["upload_attempts"] = snapshot.Attempts,
                ["next_attempt_utc"] = item.nextAttemptAt,
                ["failure_code"] = failedAttempt ? item.lastFailureCode ?? string.Empty : string.Empty,
                ["reason"] = failedAttempt ? item.lastFailureReason ?? string.Empty : string.Empty,
                ["server_confirmed"] = item.hasServerReceipt
            }, new AnalyticsEventOptions("feedback.delivery." + item.submissionId + "." + snapshot.State +
                "." + snapshot.Attempts + "." + item.updatedAt, 0, true));
            var handlers = SubmissionStateChanged;
            if (handlers == null) return;
            foreach (Action<FeedbackSubmissionStatus> handler in handlers.GetInvocationList())
            {
                try { handler(snapshot); }
                catch (Exception exception)
                {
                    AnalyticsLog.LogWarning($"[FeedbackSubmission] state observer failed: {exception.GetType().Name}");
                }
            }
        }

        private static void RememberResult(PendingUpload pending)
        {
            if (string.IsNullOrEmpty(pending.submissionId)) return;
            PendingUpload record = pending.Copy();
            record.zipPath = null;
            record.userName = null;
            record.version = null;
            _recentSubmissions.RemoveAll(item => item.submissionId == record.submissionId);
            _recentSubmissions.Add(record);
            while (_recentSubmissions.Count > MaxPendingCount) _recentSubmissions.RemoveAt(0);
        }

        private static void CompleteReceived(PendingUpload pending, bool partial = false, string receiptId = null)
        {
            bool firstConfirmation = !pending.hasServerReceipt;
            pending.hasServerReceipt = true;
            pending.partialAttachments |= partial;
            if (!string.IsNullOrEmpty(receiptId))
                pending.serverReceiptId = receiptId;
            pending.nextAttemptAt = 0;
            SetDeliveryState(pending, FeedbackDeliveryState.Received);
            RememberResult(pending);
            // Delivery is proven; a local acknowledgement write cannot undo it.
            if (TryRemovePersisted(pending))
            {
                if (!ContainsQueuedZipPath(pending.zipPath))
                    DeleteFileBestEffort(pending.zipPath);
            }
            else AnalyticsLog.LogWarning($"[FeedbackQueue] confirmed cleanup pending code=F102 submission={FeedbackFailureCodes.SafeDiagnosticId(pending.submissionId)}");
            if (firstConfirmation)
            {
                NotifyQueuedUploadSucceeded(pending.zipPath);
                NotifyQueuedSubmissionSucceeded(pending.submissionId, pending.serverReceiptId);
            }
        }

        private static List<PendingUpload> ReadRecentSubmissions(string json)
        {
            QueueEnvelope envelope = JsonUtility.FromJson<QueueEnvelope>(json);
            QueueWrapper wrapper = JsonUtility.FromJson<QueueWrapper>(
                string.IsNullOrEmpty(envelope?.payload) ? json : envelope.payload);
            return wrapper?.recent ?? new List<PendingUpload>();
        }

        private static string ProjectIdentity(PendingUpload item)
        {
            string project = string.IsNullOrEmpty(item.project) ? AnalyticsConfig.AppId : item.project;
            if (string.IsNullOrWhiteSpace(project)) project = (item.version ?? string.Empty).Split('_')[0];
            project = (project ?? string.Empty).Trim().ToUpperInvariant();
            if (project == "LONGEVITYCODEX") return "LC";
            if (project == "IDLEGARDEN") return "IG";
            return FeedbackFailureCodes.SafeDiagnosticId(project);
        }

        [Serializable]
        private sealed class UploadReceipt
        {
            public int receipt_version;
            public string status;
            public string project;
            public string submission_id;
            public string original_sha256;
            public string receipt_id;
            public bool partial;
            public string url;
        }

        private static bool TryReadUploadAcknowledgement(string json, PendingUpload pending, out bool partial)
        {
            partial = false;
            try
            {
                UploadReceipt response = JsonUtility.FromJson<UploadReceipt>(json);
                if (response == null) return false;
                if (response.receipt_version != 0 || AnalyticsConfig.RequireFeedbackReceipt)
                    return TryReadReceipt(json, pending, out partial);
                // Existing receivers acknowledge durable acceptance with status + download URL.
                // An HTTP 200, empty response or intermediary HTML alone is insufficient.
                if (response.status != "ok" || !Uri.TryCreate(response.url, UriKind.Absolute, out Uri url) ||
                    (url.Scheme != Uri.UriSchemeHttps && url.Scheme != Uri.UriSchemeHttp) ||
                    !url.AbsolutePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return false;
                partial = response.partial;
                return true;
            }
            catch (ArgumentException) { return false; }
        }

        private static bool TryReadReceipt(string json, PendingUpload pending, out bool partial)
        {
            partial = false;
            try
            {
                UploadReceipt receipt = JsonUtility.FromJson<UploadReceipt>(json);
                if (receipt == null || receipt.receipt_version != 1 || receipt.status != "ok" ||
                    receipt.submission_id != pending.submissionId || receipt.project != ProjectIdentity(pending) ||
                    !string.Equals(receipt.original_sha256, pending.fileSha256, StringComparison.OrdinalIgnoreCase) ||
                    receipt.receipt_id != ComputeChecksum("feedback-submission-v1\0" +
                        ProjectIdentity(pending) + "\0" + pending.submissionId)) return false;
                partial = receipt.partial;
                return true;
            }
            catch (ArgumentException) { return false; }
        }

        private static IEnumerator QueryReceipt(PendingUpload pending, Action<bool, bool> completed)
        {
            bool useV2 = ShouldUseDirectUploadV2(pending);
            if ((!useV2 && !AnalyticsConfig.RequireFeedbackReceipt) ||
                !AnalyticsConfig.IsEffectiveUploadConfigured ||
                string.IsNullOrEmpty(pending.submissionId) ||
                string.IsNullOrEmpty(pending.fileSha256) ||
                string.IsNullOrEmpty(ProjectIdentity(pending)))
            {
                completed(false, false);
                yield break;
            }

            TrafficClassContext tc = TrafficClassRegistry.ResolveCurrent();
            if (!ArtifactUploadService.TryResolveUploadRouting(tc, out string domain, out string envOverride, out string routePrefix, out _))
            {
                completed(false, false);
                yield break;
            }

            if (useV2)
            {
                string receiptUrl = AnalyticsConfig.ServerUrl.TrimEnd('/') + routePrefix + "/upload/v2/receipt";
                var probe = new ArtifactUploadItem
                {
                    project = ProjectIdentity(pending),
                    category = ArtifactCategories.Feedback,
                    submissionId = pending.submissionId,
                    fileSha256 = pending.fileSha256,
                    lastAttemptAt = pending.lastAttemptAt,
                    activeCommitExpiresAtUtc = pending.activeCommitExpiresAtUtc
                };
                ReceiptLookupResult lookup = default;
                yield return ArtifactUploadService.QueryReceiptV2(receiptUrl, probe, r => lookup = r);
                if (lookup.State == ReceiptLookupState.Confirmed && !string.IsNullOrEmpty(lookup.ReceiptId))
                    pending.serverReceiptId = lookup.ReceiptId;
                completed(lookup.State == ReceiptLookupState.Confirmed, lookup.PartialAttachments);
                yield break;
            }

            string legacyReceiptUrl = AnalyticsConfig.ServerUrl.TrimEnd('/') + routePrefix + "/upload/receipt";
            string project = ProjectIdentity(pending);
            var spec = new PlayerRouteHttpRequestSpec
            {
                Mode = PlayerRouteMode.Routed,
                Service = AnalyticsRouteAdapter.UploadControlServiceName,
                Operation = "upload_receipt_legacy",
                EnvironmentOverride = envOverride,
                LogicalUrl = legacyReceiptUrl,
                ReplayPolicy = PlayerRouteReplayPolicy.ReadOnlyIdempotent,
                TotalBudget = TimeSpan.FromSeconds(10),
                MinAttemptTimeoutSeconds = 2,
                MaxAttemptTimeoutSeconds = 10,
                RequestFactory = ctx =>
                {
                    var req = UnityWebRequest.Get(ctx.ResolvedUrl);
                    req.redirectLimit = 0;
                    if (string.Equals(domain, "canary", StringComparison.OrdinalIgnoreCase))
                        req.SetRequestHeader("X-Canary-Upload-Secret", AnalyticsConfig.CanaryUploadSecret ?? string.Empty);
                    else
                        req.SetRequestHeader(UploadSecretHeaderName, AnalyticsConfig.UploadSecret);
                    ArtifactUploadService.ApplyTrafficClassHeaders(req, tc);
                    req.SetRequestHeader(SubmissionIdHeaderName, pending.submissionId);
                    req.SetRequestHeader("X-Feedback-Project", project);
                    req.SetRequestHeader("X-Feedback-Content-Sha256", pending.fileSha256);
                    req.timeout = ctx.AttemptTimeoutSeconds;
                    return req;
                }
            };

            var task = AnalyticsRouteAdapter.StartHttpTask(spec);
            while (!task.IsCompleted)
                yield return null;
            PlayerRouteHttpResponse response = AnalyticsRouteAdapter.ReadCompletedHttpTask(task, legacyReceiptUrl);

            bool partial = false;
            bool received = response != null && response.IsTransportSuccess &&
                TryReadReceipt(response.BodyText, pending, out partial);
            completed(received, partial);
        }
    }
}
