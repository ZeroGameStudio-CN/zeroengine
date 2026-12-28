using System;
using System.Collections;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;
using ZeroEngine.PlayerRouting;
using ZeroEngine.PlayerRouting.Unity;

namespace ZGS.Analytics
{
    /// <summary>
    /// Unified v2 3-step direct-to-COS artifact upload engine (v13 §5.1):
    ///   - Step 1 (presign, 15s, Routed + DeferFailoverToNextRetry) -> persist attempt/commit_token/bootSessionId
    ///   - Step 2 (PUT via UploadHandlerFile, ExactSignedUrl, redirectLimit=0, 45s stall +
    ///     clamp(90 + ceil(bytes / 128KiB), 90, 480)s budget; Dispose-only!)
    ///   - Step 3 (commit, 90s, Routed + DeferFailoverToNextRetry; 409 staging_object_missing -> clear ticket & retry
    ///     Step 1 preserving queue; 409 submission_content_conflict -> terminal Failed)
    ///   - Controlled fallback to legacy POST /upload ONLY for <= 15 MiB feedback .zip
    ///     on 404 or 503 direct_upload_disabled.
    ///   - Direct legacy POST /upload for isLegacyNoId <= 35 MiB (300s cap).
    /// </summary>
    public static class ArtifactUploadService
    {
        public static readonly string CurrentBootSessionId = Guid.NewGuid().ToString("N");

        // Strictly test-only validator hook for loopback HttpListener/TcpListener integration tests.
        // Always null in production builds so TryValidatePresignedPutTarget enforces strict COS HTTPS host/path/headers.
        internal static Func<string, ArtifactUploadItem, bool> _testPutTargetValidatorOverride;
        // Strictly test-only hook invoked after pre-PUT checkpoint persistence succeeds and before PUT is dispatched.
        internal static Action<ArtifactUploadItem> _testBeforePutDispatchHook;

        /// <summary>
        /// Best-effort enqueues decoupled crash_dump artifacts AFTER parent feedback
        /// has already been durably accepted. Failure never impacts parent feedback.
        /// </summary>
        public static int TryEnqueueDecoupledCrashDumps(
            ArtifactQueueStore store,
            string parentSubmissionId,
            string parentOriginalSha256,
            string project,
            string version,
            string[] crashDumpFiles)
        {
            if (store == null || string.IsNullOrWhiteSpace(parentSubmissionId) || crashDumpFiles == null || crashDumpFiles.Length == 0)
                return 0;
            int enqueued = 0;
            for (int i = 0; i < crashDumpFiles.Length; i++)
            {
                string path = crashDumpFiles[i];
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                    continue;
                var dumpItem = new ArtifactUploadItem
                {
                    submissionId = Guid.NewGuid().ToString("N"),
                    idempotencyKey = Guid.NewGuid().ToString("N"),
                    category = ArtifactCategories.CrashDump,
                    project = project ?? string.Empty,
                    version = version ?? string.Empty,
                    contentType = "application/octet-stream",
                    parentSubmissionId = parentSubmissionId,
                    parentOriginalSha256 = parentOriginalSha256 ?? string.Empty
                };
                if (store.TryEnqueueFromFile(path, dumpItem, out _, out _))
                    enqueued++;
            }
            return enqueued;
        }

        public readonly struct AttemptOutcome
        {
            public bool Succeeded { get; }
            public bool TerminalFailure { get; }
            public bool ShouldRetryFromPresign { get; }
            public bool DeliveryUncertain { get; }
            public string FailureCode { get; }
            public string Reason { get; }
            public long HttpStatusCode { get; }
            public string RequestId { get; }
            public bool PartialAttachments { get; }
            public string ParentLinkToken { get; }
            public long ParentLinkExpiresAtUtc { get; }
            public string ReceiptId { get; }

            public AttemptOutcome(
                bool succeeded,
                bool terminalFailure = false,
                bool shouldRetryFromPresign = false,
                string failureCode = null,
                string reason = null,
                long httpStatusCode = 0,
                bool partialAttachments = false,
                string parentLinkToken = null,
                long parentLinkExpiresAtUtc = 0,
                string requestId = null,
                bool deliveryUncertain = false,
                string receiptId = null)
            {
                Succeeded = succeeded;
                TerminalFailure = terminalFailure;
                ShouldRetryFromPresign = shouldRetryFromPresign;
                DeliveryUncertain = deliveryUncertain;
                FailureCode = string.IsNullOrEmpty(failureCode) ? string.Empty : FeedbackFailureCodes.Normalize(failureCode);
                Reason = FeedbackFailureCodes.SafeDiagnosticId(reason);
                HttpStatusCode = httpStatusCode;
                RequestId = FeedbackFailureCodes.SafeDiagnosticId(requestId);
                PartialAttachments = partialAttachments;
                ParentLinkToken = parentLinkToken ?? string.Empty;
                ParentLinkExpiresAtUtc = parentLinkExpiresAtUtc;
                ReceiptId = receiptId ?? string.Empty;
            }
        }

        [Serializable]
        private sealed class PresignRequestBody
        {
            public string project;
            public string category;
            public string submission_id;
            public long content_length;
            public string content_md5;
            public string original_sha256;
            public string content_type;
            public string parent_submission_id;
            public string parent_link_token;
            public string traffic_class;
            public string validation_run_id;
        }

        [Serializable]
        private sealed class CommitRequestBody
        {
            public string commit_token;
            public string version;
            public string traffic_class;
            public string validation_run_id;
        }

        internal static bool TryResolveUploadRouting(
            TrafficClassContext tc,
            out string domain,
            out string envOverride,
            out string routePrefix,
            out string failureReason)
        {
            domain = "prod";
            envOverride = null;
            routePrefix = string.Empty;
            failureReason = null;

            if (tc.TrafficClass == TrafficClass.Validation)
            {
                if (!tc.IsValidForWire(out string wireErr))
                {
                    failureReason = wireErr ?? "validation_run_id_invalid";
                    return false;
                }
                if (string.IsNullOrWhiteSpace(AnalyticsConfig.CanaryUploadSecret))
                {
                    failureReason = "validation_canary_secret_missing";
                    return false;
                }
                domain = "canary";
                envOverride = "canary";
                routePrefix = "/canary";
                return true;
            }

            domain = string.Equals(AnalyticsConfig.ArtifactUploadDomain, "canary", StringComparison.OrdinalIgnoreCase)
                ? "canary"
                : "prod";
            envOverride = domain == "canary" ? "canary" : null;
            routePrefix = domain == "canary" ? "/canary" : string.Empty;
            return true;
        }

        internal static void ApplyTrafficClassHeaders(UnityWebRequest req, TrafficClassContext tc)
        {
            if (req == null) return;
            req.SetRequestHeader(TrafficClassWire.HeaderName, tc.WireValue);
            if (tc.TrafficClass == TrafficClass.Validation && TrafficClassWire.IsValidValidationRunId(tc.ValidationRunId))
                req.SetRequestHeader(TrafficClassWire.ValidationRunIdHeaderName, tc.ValidationRunId);
        }

        public static IEnumerator ExecuteUploadAttempt(
            ArtifactQueueStore store,
            ArtifactUploadItem item,
            Action<AttemptOutcome> onComplete)
        {
            return ExecuteUploadAttempt(
                item,
                store == null ? (Func<ArtifactUploadItem, bool>)null : updated => store.TryUpdateItem(updated),
                onComplete,
                validatePayloadBeforePresign: null);
        }

        internal static IEnumerator ExecuteUploadAttempt(
            ArtifactUploadItem item,
            Func<ArtifactUploadItem, bool> persistItem,
            Action<AttemptOutcome> onComplete,
            Func<string> validatePayloadBeforePresign = null)
        {
            if (item == null || !AnalyticsConfig.IsEffectiveUploadConfigured)
            {
                onComplete?.Invoke(new AttemptOutcome(false, terminalFailure: false, failureCode: FeedbackFailureCodes.NotConfigured, reason: "not_configured"));
                yield break;
            }

            TrafficClassContext trafficClass = TrafficClassRegistry.ResolveCurrent();
            if (!TryResolveUploadRouting(trafficClass, out string domain, out string envOverride, out string routePrefix, out string routingFailure))
            {
                onComplete?.Invoke(new AttemptOutcome(false, terminalFailure: false, failureCode: FeedbackFailureCodes.NotConfigured, reason: routingFailure));
                yield break;
            }

            // Very old migrated items without submissionId route directly to legacy POST /upload
            if (item.isLegacyNoId)
            {
                if (item.legacyUncertainRetries > ArtifactTransportPolicy.MaxLegacyUncertainRetries)
                {
                    onComplete?.Invoke(new AttemptOutcome(
                        false,
                        terminalFailure: true,
                        failureCode: FeedbackFailureCodes.ResponseProcessing,
                        reason: "legacy_unverifiable"));
                    yield break;
                }
                if (string.IsNullOrEmpty(item.payloadPath) || !File.Exists(item.payloadPath))
                {
                    onComplete?.Invoke(new AttemptOutcome(false, terminalFailure: true, failureCode: FeedbackFailureCodes.FileRead, reason: "file_missing"));
                    yield break;
                }
                if (item.fileSize > ArtifactTransportPolicy.MaxLegacyNoIdBytes)
                {
                    onComplete?.Invoke(new AttemptOutcome(false, terminalFailure: true, failureCode: "F413", reason: "legacy_oversize_unmigratable"));
                    yield break;
                }
                yield return ExecuteLegacyStreamingPost(item, persistItem, onComplete);
                yield break;
            }

            string baseUrl = AnalyticsConfig.ServerUrl.TrimEnd('/');

            // Active ticket recovery (both same-process and cross-restart) runs BEFORE local file checks:
            // if a commit_token was already persisted before/during a prior attempt, query receipt first,
            // then try commit ONCE so server authoritatively confirms success even if the local payload
            // was cleaned up after an earlier lost response, and prevents same-process commit retries from
            // re-presigning/re-PUTting into 429 too_many_active_attempts.
            // Track whether server explicitly disproved receipt; if lookup was Indeterminate (e.g. network
            // failure or grace window), a missing local ZIP MUST NOT mark terminalFailure=true, preserving
            // queue-level uncertainDelivery receipt recovery once connectivity returns.
            bool deliveryConfirmedAbsent = true;
            if (!string.IsNullOrEmpty(item.activeCommitToken))
            {
                ReceiptLookupResult lookup = default;
                yield return QueryReceiptV2(baseUrl + routePrefix + "/upload/v2/receipt", item, r => lookup = r);
                if (lookup.State == ReceiptLookupState.Confirmed)
                {
                    onComplete?.Invoke(new AttemptOutcome(
                        true,
                        partialAttachments: lookup.PartialAttachments,
                        parentLinkToken: lookup.ParentLinkToken,
                        parentLinkExpiresAtUtc: lookup.ParentLinkExpiresAtUtc,
                        receiptId: lookup.ReceiptId));
                    yield break;
                }
                if (lookup.State == ReceiptLookupState.Conflict)
                {
                    onComplete?.Invoke(new AttemptOutcome(false, terminalFailure: true, failureCode: "F409", reason: "submission_content_conflict", httpStatusCode: 409));
                    yield break;
                }
                if (lookup.State == ReceiptLookupState.InFlight)
                {
                    onComplete?.Invoke(new AttemptOutcome(false, terminalFailure: false, failureCode: FeedbackFailureCodes.Connection, reason: "server_commit_in_flight"));
                    yield break;
                }

                deliveryConfirmedAbsent = lookup.State == ReceiptLookupState.DefinitelyNotReceived;

                AttemptOutcome resumedOutcome = default;
                yield return ExecuteCommitStep(baseUrl + routePrefix + "/upload/v2/commit", item, r => resumedOutcome = r);
                if (resumedOutcome.Succeeded || resumedOutcome.TerminalFailure)
                {
                    onComplete?.Invoke(resumedOutcome);
                    yield break;
                }
                if (!resumedOutcome.ShouldRetryFromPresign)
                {
                    // Transient network/5xx error during resumed commit: preserve active ticket for next retry!
                    onComplete?.Invoke(resumedOutcome);
                    yield break;
                }
                // 401 commit_token_expired or 409 staging_object_missing -> clear stale ticket durably before Step 1
                if (!TryClearActiveTicket(persistItem, item))
                {
                    onComplete?.Invoke(new AttemptOutcome(
                        false,
                        terminalFailure: false,
                        failureCode: FeedbackFailureCodes.QueuePersistence,
                        reason: "ticket_clear_persist_failed",
                        requestId: resumedOutcome.RequestId,
                        deliveryUncertain: !deliveryConfirmedAbsent));
                    yield break;
                }
            }

            // Local payload is only required once we must issue a new presign + PUT.
            // Only treat missing/corrupt local payload as terminalFailure when delivery is confirmed absent.
            if (string.IsNullOrEmpty(item.payloadPath) || !File.Exists(item.payloadPath))
            {
                onComplete?.Invoke(new AttemptOutcome(
                    false,
                    terminalFailure: deliveryConfirmedAbsent,
                    failureCode: FeedbackFailureCodes.FileRead,
                    reason: "file_missing",
                    deliveryUncertain: !deliveryConfirmedAbsent));
                yield break;
            }
            if (validatePayloadBeforePresign != null)
            {
                string payloadValidationError = validatePayloadBeforePresign();
                if (!string.IsNullOrEmpty(payloadValidationError))
                {
                    onComplete?.Invoke(new AttemptOutcome(
                        false,
                        terminalFailure: deliveryConfirmedAbsent,
                        failureCode: FeedbackFailureCodes.FileRead,
                        reason: payloadValidationError,
                        deliveryUncertain: !deliveryConfirmedAbsent));
                    yield break;
                }
            }

            // Step 1: Presign (15s) — state machine owns retries (DeferFailoverToNextRetry).
            string presignJson = JsonUtility.ToJson(new PresignRequestBody
            {
                project = item.project,
                category = item.category,
                submission_id = item.submissionId,
                content_length = item.fileSize,
                content_md5 = item.contentMd5Base64,
                original_sha256 = item.fileSha256,
                content_type = string.IsNullOrEmpty(item.contentType) ? "application/octet-stream" : item.contentType,
                parent_submission_id = item.parentSubmissionId ?? string.Empty,
                parent_link_token = item.parentLinkToken ?? string.Empty,
                traffic_class = trafficClass.WireValue,
                validation_run_id = trafficClass.TrafficClass == TrafficClass.Validation ? (trafficClass.ValidationRunId ?? string.Empty) : string.Empty
            });

            string logicalPresignUrl = baseUrl + routePrefix + "/upload/v2/presign";
            var presignSpec = new PlayerRouteHttpRequestSpec
            {
                Mode = PlayerRouteMode.Routed,
                Service = AnalyticsRouteAdapter.UploadControlServiceName,
                Operation = "upload_presign",
                EnvironmentOverride = envOverride,
                LogicalUrl = logicalPresignUrl,
                ReplayPolicy = PlayerRouteReplayPolicy.DeferFailoverToNextRetry,
                TotalBudget = TimeSpan.FromSeconds(ArtifactTransportPolicy.PresignTimeoutSeconds),
                MinAttemptTimeoutSeconds = 2,
                MaxAttemptTimeoutSeconds = ArtifactTransportPolicy.PresignTimeoutSeconds,
                RequestFactory = ctx => CreateAuthenticatedJsonPost(ctx.ResolvedUrl, presignJson, domain, trafficClass, ctx.AttemptTimeoutSeconds)
            };

            var presignTask = AnalyticsRouteAdapter.StartHttpTask(presignSpec);
            while (!presignTask.IsCompleted)
                yield return null;
            PlayerRouteHttpResponse presignResponse = AnalyticsRouteAdapter.ReadCompletedHttpTask(presignTask, logicalPresignUrl);

            ArtifactPresignResponse presign = null;
            string presignBody = presignResponse?.BodyText ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(presignBody))
            {
                try { presign = JsonUtility.FromJson<ArtifactPresignResponse>(presignBody); }
                catch (ArgumentException) { presign = null; }
            }

            long presignStatus = presignResponse?.HttpStatusCode ?? 0;
            UnityWebRequest.Result presignResult = presignResponse?.WebRequestResult ?? UnityWebRequest.Result.ConnectionError;
            string presignError = presignResponse?.Error ?? string.Empty;

            if (presignResponse == null || !presignResponse.IsTransportSuccess)
            {
                string detail = presign?.detail ?? string.Empty;
                // Child artifact parent_link_token expired -> refresh from parent receipt before 7d cutoff
                if (presignStatus == 403 &&
                    string.Equals(detail, "parent_link_token_expired", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrEmpty(item.parentSubmissionId))
                {
                    bool refreshed = false;
                    yield return TryRefreshParentLinkToken(baseUrl + routePrefix + "/upload/v2/receipt", persistItem, item, ok => refreshed = ok);
                    onComplete?.Invoke(new AttemptOutcome(
                        false,
                        terminalFailure: false,
                        shouldRetryFromPresign: refreshed,
                        failureCode: "F403",
                        reason: refreshed ? "parent_link_refreshed" : "parent_link_refresh_deferred",
                        httpStatusCode: 403,
                        requestId: presignResponse?.GetHeader("X-Request-ID") ?? presignResponse?.GetHeader("CF-RAY")));
                    yield break;
                }

                // Controlled v2 -> v1 fallback ONLY on 404 or 503 direct_upload_disabled for <= 15 MiB feedback .zip
                if (ArtifactTransportPolicy.CanFallbackToLegacyV1(item, presignStatus, detail))
                {
                    yield return ExecuteLegacyStreamingPost(item, persistItem, onComplete);
                    yield break;
                }

                string code = FeedbackFailureCodes.FromTransport(presignResult, presignStatus, presignError);
                bool terminal = presignStatus == 409 && ArtifactTransportPolicy.IsCommit409TerminalConflict(detail);
                onComplete?.Invoke(new AttemptOutcome(
                    false,
                    terminalFailure: terminal,
                    failureCode: code,
                    reason: !string.IsNullOrEmpty(detail) ? detail : FeedbackFailureCodes.TransportReason(presignResult, presignStatus, presignError),
                    httpStatusCode: presignStatus,
                    requestId: presignResponse?.GetHeader("X-Request-ID") ?? presignResponse?.GetHeader("CF-RAY")));
                yield break;
            }

            if (presign == null)
            {
                onComplete?.Invoke(new AttemptOutcome(false, failureCode: FeedbackFailureCodes.ResponseProcessing, reason: "invalid_presign_response"));
                yield break;
            }
            if (string.Equals(presign.state, "already_committed", StringComparison.OrdinalIgnoreCase))
            {
                bool valid = presign.submission_id == item.submissionId &&
                             string.Equals(presign.original_sha256, item.fileSha256, StringComparison.OrdinalIgnoreCase) &&
                             !string.IsNullOrEmpty(presign.receipt_id);
                onComplete?.Invoke(valid
                    ? new AttemptOutcome(true, partialAttachments: presign.partial, parentLinkToken: presign.parent_link_token, parentLinkExpiresAtUtc: presign.parent_link_expires_at, receiptId: presign.receipt_id)
                    : new AttemptOutcome(false, failureCode: FeedbackFailureCodes.ResponseProcessing, reason: "unverified_already_committed"));
                yield break;
            }
            if (string.Equals(presign.state, "in_flight", StringComparison.OrdinalIgnoreCase))
            {
                onComplete?.Invoke(new AttemptOutcome(false, failureCode: FeedbackFailureCodes.Connection, reason: "server_commit_in_flight"));
                yield break;
            }
            if (!string.Equals(presign.state, "presigned", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrEmpty(presign.commit_token))
            {
                string rejectReason = !string.Equals(presign.state, "presigned", StringComparison.OrdinalIgnoreCase)
                    ? "unexpected_presign_state"
                    : "missing_commit_token";
                onComplete?.Invoke(new AttemptOutcome(false, failureCode: FeedbackFailureCodes.ResponseProcessing, reason: rejectReason));
                yield break;
            }

            // Strictly validate COS host, canonical staging path, and signed headers BEFORE sending any bytes!
            string validationRejection = "test_presigned_url_rejected";
            bool targetValid = _testPutTargetValidatorOverride != null
                ? _testPutTargetValidatorOverride(presign.put_url, item)
                : ArtifactTransportPolicy.TryValidatePresignedPutTarget(
                    presign.put_url,
                    AnalyticsConfig.ExpectedCosBucketAppId,
                    domain,
                    item.category,
                    item.project,
                    item.submissionId,
                    presign.attempt_id,
                    item.fileSize,
                    item.contentMd5Base64,
                    string.IsNullOrEmpty(item.contentType) ? "application/octet-stream" : item.contentType,
                    out validationRejection);
            if (!targetValid)
            {
                onComplete?.Invoke(new AttemptOutcome(false, failureCode: FeedbackFailureCodes.ResponseProcessing, reason: validationRejection));
                yield break;
            }

            // Persist ticket, bootSessionId & attempt timestamp BEFORE issuing PUT; abort if persistence fails!
            long attemptStartedAtUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            item.activeAttemptId = presign.attempt_id;
            item.activeCommitToken = presign.commit_token;
            item.activeBootSessionId = CurrentBootSessionId;
            item.activePutExpiresAtUtc = presign.put_expires_at;
            item.activeCommitExpiresAtUtc = presign.commit_expires_at;
            item.lastAttemptAt = attemptStartedAtUtc;
            item.updatedAtUtc = attemptStartedAtUtc;
            if (persistItem != null && !persistItem(item))
            {
                onComplete?.Invoke(new AttemptOutcome(false, terminalFailure: false, failureCode: FeedbackFailureCodes.QueuePersistence, reason: "ticket_persist_failed"));
                yield break;
            }

            // Step 2: Direct streaming PUT to COS via ExactSignedUrl (zero rewrite, zero selector contamination, UploadHandlerFile)
            int putBudgetSeconds = ArtifactTransportPolicy.ComputeCosPutTimeoutSeconds(item.fileSize);
            string putContentType = string.IsNullOrEmpty(item.contentType) ? "application/octet-stream" : item.contentType;
            var putSpec = new PlayerRouteHttpRequestSpec
            {
                Mode = PlayerRouteMode.ExactSignedUrl,
                Service = AnalyticsRouteAdapter.UploadDataServiceName,
                Operation = "cos_put",
                LogicalUrl = presign.put_url,
                ReplayPolicy = PlayerRouteReplayPolicy.NonIdempotentOrUnknown,
                TotalBudget = TimeSpan.FromSeconds(putBudgetSeconds),
                StallTimeout = TimeSpan.FromSeconds(ArtifactTransportPolicy.StallTimeoutSeconds),
                MinAttemptTimeoutSeconds = 10,
                MaxAttemptTimeoutSeconds = putBudgetSeconds,
                RequestFactory = ctx =>
                {
                    var req = new UnityWebRequest(ctx.ResolvedUrl, UnityWebRequest.kHttpVerbPUT);
                    req.uploadHandler = new UploadHandlerFile(item.payloadPath);
                    req.redirectLimit = 0;
                    req.timeout = ctx.AttemptTimeoutSeconds;
                    req.SetRequestHeader("Content-MD5", item.contentMd5Base64);
                    req.SetRequestHeader("Content-Type", putContentType);
                    return req;
                }
            };

            _testBeforePutDispatchHook?.Invoke(item);
            var putTask = AnalyticsRouteAdapter.StartHttpTask(putSpec);
            while (!putTask.IsCompleted)
                yield return null;
            PlayerRouteHttpResponse putResponse = AnalyticsRouteAdapter.ReadCompletedHttpTask(putTask, presign.put_url);

            if (putResponse == null || !putResponse.IsTransportSuccess)
            {
                bool stalled = putResponse != null && putResponse.Stalled;
                long putStatus = putResponse?.HttpStatusCode ?? 0;
                // Transient PUT outcomes (timeout/stall/network/408/425/429/5xx) KEEP activeCommitToken
                // so the next retry checks receipt/commit first and never burns extra presign attempts.
                bool isTransientPutStatus = stalled || putStatus == 0 || putStatus == 408 || putStatus == 425 || putStatus == 429 || putStatus >= 500;
                bool isExpiredOrRejectedPresignedUrl = putStatus == 403;
                bool isOtherPermanentPut4xx = !isTransientPutStatus && !isExpiredOrRejectedPresignedUrl && putStatus >= 400 && putStatus < 500;
                if (isExpiredOrRejectedPresignedUrl || isOtherPermanentPut4xx)
                {
                    if (!TryClearActiveTicket(persistItem, item))
                    {
                        onComplete?.Invoke(new AttemptOutcome(
                            false,
                            terminalFailure: false,
                            failureCode: FeedbackFailureCodes.QueuePersistence,
                            reason: "ticket_clear_persist_failed"));
                        yield break;
                    }
                }
                UnityWebRequest.Result putResult = putResponse?.WebRequestResult ?? UnityWebRequest.Result.ConnectionError;
                string putError = putResponse?.Error ?? string.Empty;
                string code = stalled
                    ? FeedbackFailureCodes.Timeout
                    : FeedbackFailureCodes.FromTransport(putResult, putStatus, putError);
                string reason = stalled
                    ? "put_stall_timeout"
                    : FeedbackFailureCodes.TransportReason(putResult, putStatus, putError);
                onComplete?.Invoke(new AttemptOutcome(
                    false,
                    terminalFailure: false,
                    shouldRetryFromPresign: isExpiredOrRejectedPresignedUrl,
                    failureCode: code,
                    reason: reason,
                    httpStatusCode: putStatus));
                yield break;
            }

            // Step 3: Commit (90s)
            AttemptOutcome commitOutcome = default;
            yield return ExecuteCommitStep(baseUrl + routePrefix + "/upload/v2/commit", item, r => commitOutcome = r);
            if (commitOutcome.ShouldRetryFromPresign && !TryClearActiveTicket(persistItem, item))
            {
                onComplete?.Invoke(new AttemptOutcome(
                    false,
                    terminalFailure: false,
                    failureCode: FeedbackFailureCodes.QueuePersistence,
                    reason: "ticket_clear_persist_failed",
                    requestId: commitOutcome.RequestId));
                yield break;
            }
            onComplete?.Invoke(commitOutcome);
        }

        private static IEnumerator ExecuteCommitStep(
            string commitUrl,
            ArtifactUploadItem item,
            Action<AttemptOutcome> onComplete)
        {
            TrafficClassContext trafficClass = TrafficClassRegistry.ResolveCurrent();
            if (!TryResolveUploadRouting(trafficClass, out string domain, out string envOverride, out _, out string routingFailure))
            {
                onComplete?.Invoke(new AttemptOutcome(false, terminalFailure: false, failureCode: FeedbackFailureCodes.NotConfigured, reason: routingFailure));
                yield break;
            }
            string json = JsonUtility.ToJson(new CommitRequestBody
            {
                commit_token = item.activeCommitToken,
                version = string.IsNullOrEmpty(item.version) ? "unknown" : item.version,
                traffic_class = trafficClass.WireValue,
                validation_run_id = trafficClass.TrafficClass == TrafficClass.Validation ? (trafficClass.ValidationRunId ?? string.Empty) : string.Empty
            });

            var commitSpec = new PlayerRouteHttpRequestSpec
            {
                Mode = PlayerRouteMode.Routed,
                Service = AnalyticsRouteAdapter.UploadControlServiceName,
                Operation = "upload_commit",
                EnvironmentOverride = envOverride,
                LogicalUrl = commitUrl,
                ReplayPolicy = PlayerRouteReplayPolicy.DeferFailoverToNextRetry,
                TotalBudget = TimeSpan.FromSeconds(ArtifactTransportPolicy.CommitTimeoutSeconds),
                MinAttemptTimeoutSeconds = 2,
                MaxAttemptTimeoutSeconds = ArtifactTransportPolicy.CommitTimeoutSeconds,
                RequestFactory = ctx => CreateAuthenticatedJsonPost(ctx.ResolvedUrl, json, domain, trafficClass, ctx.AttemptTimeoutSeconds)
            };

            var commitTask = AnalyticsRouteAdapter.StartHttpTask(commitSpec);
            while (!commitTask.IsCompleted)
                yield return null;
            PlayerRouteHttpResponse response = AnalyticsRouteAdapter.ReadCompletedHttpTask(commitTask, commitUrl);

            string bodyText = response?.BodyText ?? string.Empty;
            ArtifactReceiptResponse parsed = null;
            if (!string.IsNullOrWhiteSpace(bodyText))
            {
                try { parsed = JsonUtility.FromJson<ArtifactReceiptResponse>(bodyText); }
                catch (ArgumentException) { parsed = null; }
            }

            long statusCode = response?.HttpStatusCode ?? 0;
            string reqId = response?.GetHeader("X-Request-ID") ?? response?.GetHeader("CF-RAY");
            UnityWebRequest.Result result = response?.WebRequestResult ?? UnityWebRequest.Result.ConnectionError;
            string error = response?.Error ?? string.Empty;

            if (response != null && response.IsTransportSuccess && parsed != null)
            {
                if (string.Equals(parsed.status, "ok", StringComparison.OrdinalIgnoreCase) &&
                    parsed.submission_id == item.submissionId &&
                    string.Equals(parsed.original_sha256, item.fileSha256, StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrEmpty(parsed.receipt_id))
                {
                    onComplete?.Invoke(new AttemptOutcome(
                        true,
                        httpStatusCode: statusCode,
                        partialAttachments: parsed.partial,
                        parentLinkToken: parsed.parent_link_token,
                        parentLinkExpiresAtUtc: parsed.parent_link_expires_at,
                        requestId: reqId,
                        receiptId: parsed.receipt_id));
                    yield break;
                }
                onComplete?.Invoke(new AttemptOutcome(false, failureCode: FeedbackFailureCodes.ResponseProcessing, reason: "commit_receipt_unverified", httpStatusCode: statusCode, requestId: reqId));
                yield break;
            }

            string detail = parsed?.detail ?? string.Empty;
            if (statusCode == 409 && ArtifactTransportPolicy.IsCommit409RetryableMissingStaging(detail))
            {
                onComplete?.Invoke(new AttemptOutcome(false, terminalFailure: false, shouldRetryFromPresign: true, failureCode: "F409", reason: "staging_object_missing", httpStatusCode: 409, requestId: reqId));
                yield break;
            }
            if (statusCode == 409 && ArtifactTransportPolicy.IsCommit409TerminalConflict(detail))
            {
                onComplete?.Invoke(new AttemptOutcome(false, terminalFailure: true, failureCode: "F409", reason: "submission_content_conflict", httpStatusCode: 409, requestId: reqId));
                yield break;
            }
            if (statusCode == 401 && string.Equals(detail, "commit_token_expired", StringComparison.OrdinalIgnoreCase))
            {
                onComplete?.Invoke(new AttemptOutcome(false, terminalFailure: false, shouldRetryFromPresign: true, failureCode: "F401", reason: "commit_token_expired", httpStatusCode: 401, requestId: reqId));
                yield break;
            }

            string code = FeedbackFailureCodes.FromTransport(result, statusCode, error);
            onComplete?.Invoke(new AttemptOutcome(
                false,
                failureCode: code,
                reason: !string.IsNullOrEmpty(detail) ? detail : FeedbackFailureCodes.TransportReason(result, statusCode, error),
                httpStatusCode: statusCode,
                requestId: reqId));
        }

        public static IEnumerator QueryReceiptV2(
            string receiptUrl,
            ArtifactUploadItem item,
            Action<ReceiptLookupResult> onComplete)
        {
            TrafficClassContext trafficClass = TrafficClassRegistry.ResolveCurrent();
            if (!TryResolveUploadRouting(trafficClass, out string domain, out string envOverride, out _, out string routingFailure))
            {
                onComplete?.Invoke(new ReceiptLookupResult(ReceiptLookupState.Indeterminate, reason: routingFailure));
                yield break;
            }

            var receiptSpec = new PlayerRouteHttpRequestSpec
            {
                Mode = PlayerRouteMode.Routed,
                Service = AnalyticsRouteAdapter.UploadControlServiceName,
                Operation = "upload_receipt",
                EnvironmentOverride = envOverride,
                LogicalUrl = receiptUrl,
                ReplayPolicy = PlayerRouteReplayPolicy.ReadOnlyIdempotent,
                TotalBudget = TimeSpan.FromSeconds(ArtifactTransportPolicy.ReceiptTimeoutSeconds),
                MinAttemptTimeoutSeconds = 2,
                MaxAttemptTimeoutSeconds = ArtifactTransportPolicy.ReceiptTimeoutSeconds,
                RequestFactory = ctx =>
                {
                    var req = UnityWebRequest.Get(ctx.ResolvedUrl);
                    req.redirectLimit = 0;
                    req.timeout = ctx.AttemptTimeoutSeconds;
                    SetDomainSecretHeader(req, domain);
                    ApplyTrafficClassHeaders(req, trafficClass);
                    req.SetRequestHeader("X-Feedback-Project", item.project ?? string.Empty);
                    req.SetRequestHeader("X-Artifact-Category", item.category ?? ArtifactCategories.Feedback);
                    req.SetRequestHeader("X-Feedback-Submission-Id", item.submissionId ?? string.Empty);
                    req.SetRequestHeader("X-Feedback-Content-Sha256", item.fileSha256 ?? string.Empty);
                    return req;
                }
            };

            var receiptTask = AnalyticsRouteAdapter.StartHttpTask(receiptSpec);
            while (!receiptTask.IsCompleted)
                yield return null;
            PlayerRouteHttpResponse response = AnalyticsRouteAdapter.ReadCompletedHttpTask(receiptTask, receiptUrl);

            if (response == null || !response.IsTransportSuccess)
            {
                onComplete?.Invoke(new ReceiptLookupResult(ReceiptLookupState.Indeterminate, reason: "receipt_query_failed"));
                yield break;
            }

            long nowUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            onComplete?.Invoke(ArtifactTransportPolicy.ParseV2ReceiptResponse(response.BodyText, item, nowUtc));
        }

        private static IEnumerator TryRefreshParentLinkToken(
            string receiptUrl,
            Func<ArtifactUploadItem, bool> persistItem,
            ArtifactUploadItem childItem,
            Action<bool> onComplete)
        {
            var probe = new ArtifactUploadItem
            {
                project = childItem.project,
                category = ArtifactCategories.Feedback,
                submissionId = childItem.parentSubmissionId,
                fileSha256 = childItem.parentOriginalSha256
            };
            ReceiptLookupResult result = default;
            yield return QueryReceiptV2(receiptUrl, probe, r => result = r);
            if (result.State == ReceiptLookupState.Confirmed && !string.IsNullOrEmpty(result.ParentLinkToken))
            {
                childItem.parentLinkToken = result.ParentLinkToken;
                childItem.parentLinkExpiresAtUtc = result.ParentLinkExpiresAtUtc;
                persistItem?.Invoke(childItem);
                onComplete?.Invoke(true);
                yield break;
            }
            onComplete?.Invoke(false);
        }

        private static IEnumerator ExecuteLegacyStreamingPost(
            ArtifactUploadItem item,
            Func<ArtifactUploadItem, bool> persistItem,
            Action<AttemptOutcome> onComplete)
        {
            int budgetSeconds = ArtifactTransportPolicy.ComputeLegacyPostTimeoutSeconds(item.fileSize);
            string baseUrl = AnalyticsConfig.ServerUrl.TrimEnd('/');
            TrafficClassContext trafficClass = TrafficClassRegistry.ResolveCurrent();
            if (!TryResolveUploadRouting(trafficClass, out string domain, out string envOverride, out string routePrefix, out string routingFailure))
            {
                onComplete?.Invoke(new AttemptOutcome(false, terminalFailure: false, failureCode: FeedbackFailureCodes.NotConfigured, reason: routingFailure));
                yield break;
            }
            string uploadUrl = baseUrl + routePrefix + "/upload";

            string version = string.IsNullOrEmpty(item.version) ? "unknown" : item.version;
            string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string fileName = Path.GetFileName(item.payloadPath);

            var fields = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, string>>(3)
            {
                new System.Collections.Generic.KeyValuePair<string, string>("version", version),
                new System.Collections.Generic.KeyValuePair<string, string>("timestamp", timestamp)
            };
            if (!string.IsNullOrEmpty(item.submissionId))
                fields.Add(new System.Collections.Generic.KeyValuePair<string, string>("submission_id", item.submissionId));

            MultipartUploadFileBuilder.PreparedMultipartFile prepared;
            try
            {
                prepared = MultipartUploadFileBuilder.CreateFromFile(
                    item.payloadPath,
                    "file",
                    fileName,
                    string.IsNullOrEmpty(item.contentType) ? "application/zip" : item.contentType,
                    fields);
            }
            catch (Exception exc)
            {
                onComplete?.Invoke(new AttemptOutcome(false, terminalFailure: true, failureCode: FeedbackFailureCodes.FileRead, reason: exc.GetType().Name));
                yield break;
            }

            PlayerRouteHttpResponse response = null;
            try
            {
                PlayerRouteReplayPolicy legacyReplay = item.isLegacyNoId
                    ? PlayerRouteReplayPolicy.NonIdempotentOrUnknown
                    : PlayerRouteReplayPolicy.WriteWithSharedIdempotency;

                var legacySpec = new PlayerRouteHttpRequestSpec
                {
                    Mode = PlayerRouteMode.Routed,
                    Service = AnalyticsRouteAdapter.UploadLegacyServiceName,
                    Operation = "upload_legacy",
                    EnvironmentOverride = envOverride,
                    LogicalUrl = uploadUrl,
                    ReplayPolicy = legacyReplay,
                    TotalBudget = TimeSpan.FromSeconds(budgetSeconds),
                    StallTimeout = TimeSpan.FromSeconds(ArtifactTransportPolicy.StallTimeoutSeconds),
                    MinAttemptTimeoutSeconds = 5,
                    MaxAttemptTimeoutSeconds = budgetSeconds,
                    RequestFactory = ctx =>
                    {
                        var req = new UnityWebRequest(ctx.ResolvedUrl, UnityWebRequest.kHttpVerbPOST);
                        var uploadHandler = new UploadHandlerFile(prepared.TempFilePath);
                        uploadHandler.contentType = prepared.ContentTypeHeader;
                        req.uploadHandler = uploadHandler;
                        req.redirectLimit = 0;
                        req.timeout = ctx.AttemptTimeoutSeconds;
                        req.SetRequestHeader("Content-Type", prepared.ContentTypeHeader);
                        SetDomainSecretHeader(req, domain);
                        ApplyTrafficClassHeaders(req, trafficClass);
                        if (!string.IsNullOrEmpty(item.idempotencyKey))
                            req.SetRequestHeader("Idempotency-Key", item.idempotencyKey);
                        if (!string.IsNullOrEmpty(item.submissionId))
                            req.SetRequestHeader("X-Feedback-Submission-Id", item.submissionId);
                        return req;
                    }
                };

                var legacyTask = AnalyticsRouteAdapter.StartHttpTask(legacySpec);
                while (!legacyTask.IsCompleted)
                    yield return null;
                response = AnalyticsRouteAdapter.ReadCompletedHttpTask(legacyTask, uploadUrl);
            }
            finally
            {
                // Delete ONLY the disposable multipart wrapper strictly AFTER UnityWebRequest.Dispose().
                // Source item.payloadPath is NEVER touched here.
                prepared.Dispose();
            }

            string reqId = response?.GetHeader("X-Request-ID") ?? response?.GetHeader("CF-RAY");
            if (response != null && response.IsTransportSuccess)
            {
                ArtifactReceiptResponse ack = null;
                try { ack = JsonUtility.FromJson<ArtifactReceiptResponse>(response.BodyText ?? string.Empty); }
                catch (ArgumentException) { ack = null; }
                bool validAck = IsValidLegacyFallbackAck(ack, item);
                if (validAck)
                {
                    onComplete?.Invoke(new AttemptOutcome(true, httpStatusCode: response.HttpStatusCode, partialAttachments: ack.partial, requestId: reqId, receiptId: ack.receipt_id));
                    yield break;
                }
                if (item.isLegacyNoId)
                {
                    int prevRetries = item.legacyUncertainRetries;
                    item.legacyUncertainRetries = prevRetries + 1;
                    if (persistItem != null && !persistItem(item))
                    {
                        item.legacyUncertainRetries = prevRetries;
                        onComplete?.Invoke(new AttemptOutcome(false, terminalFailure: false, failureCode: FeedbackFailureCodes.QueuePersistence, reason: "legacy_retry_persist_failed", httpStatusCode: response.HttpStatusCode, requestId: reqId));
                        yield break;
                    }
                    if (item.legacyUncertainRetries > ArtifactTransportPolicy.MaxLegacyUncertainRetries)
                    {
                        onComplete?.Invoke(new AttemptOutcome(false, terminalFailure: true, failureCode: FeedbackFailureCodes.ResponseProcessing, reason: "legacy_unverifiable", httpStatusCode: response.HttpStatusCode, requestId: reqId));
                        yield break;
                    }
                }
                onComplete?.Invoke(new AttemptOutcome(false, failureCode: FeedbackFailureCodes.ResponseProcessing, reason: "legacy_ack_unverified", httpStatusCode: response.HttpStatusCode, requestId: reqId));
                yield break;
            }

            if (item.isLegacyNoId)
            {
                int prevRetries = item.legacyUncertainRetries;
                item.legacyUncertainRetries = prevRetries + 1;
                if (persistItem != null && !persistItem(item))
                {
                    item.legacyUncertainRetries = prevRetries;
                    onComplete?.Invoke(new AttemptOutcome(false, terminalFailure: false, failureCode: FeedbackFailureCodes.QueuePersistence, reason: "legacy_retry_persist_failed", httpStatusCode: response?.HttpStatusCode ?? 0, requestId: reqId));
                    yield break;
                }
                if (item.legacyUncertainRetries > ArtifactTransportPolicy.MaxLegacyUncertainRetries)
                {
                    onComplete?.Invoke(new AttemptOutcome(false, terminalFailure: true, failureCode: FeedbackFailureCodes.ResponseProcessing, reason: "legacy_unverifiable", httpStatusCode: response?.HttpStatusCode ?? 0, requestId: reqId));
                    yield break;
                }
            }

            bool stalled = response != null && response.Stalled;
            long statusCode = response?.HttpStatusCode ?? 0;
            UnityWebRequest.Result res = response?.WebRequestResult ?? UnityWebRequest.Result.ConnectionError;
            string err = response?.Error ?? string.Empty;
            string code = stalled ? FeedbackFailureCodes.Timeout : FeedbackFailureCodes.FromTransport(res, statusCode, err);
            onComplete?.Invoke(new AttemptOutcome(
                false,
                failureCode: code,
                reason: stalled ? "legacy_post_stall_timeout" : FeedbackFailureCodes.TransportReason(res, statusCode, err),
                httpStatusCode: statusCode,
                requestId: reqId));
        }

        private static bool IsValidLegacyFallbackAck(ArtifactReceiptResponse ack, ArtifactUploadItem item)
        {
            if (ack == null || !string.Equals(ack.status, "ok", StringComparison.OrdinalIgnoreCase))
                return false;

            if (ack.receipt_version == 1)
            {
                bool idMatch = string.IsNullOrEmpty(item.submissionId) || ack.submission_id == item.submissionId;
                bool shaMatch = string.IsNullOrEmpty(item.fileSha256) ||
                    string.Equals(ack.original_sha256, item.fileSha256, StringComparison.OrdinalIgnoreCase);
                bool hasReceiptId = !string.IsNullOrEmpty(ack.receipt_id);
                if (!idMatch || !shaMatch || !hasReceiptId)
                    return false;

                if (!string.IsNullOrEmpty(ack.project) && !string.IsNullOrEmpty(item.project) &&
                    !string.Equals(ack.project, item.project, StringComparison.Ordinal))
                    return false;

                if (AnalyticsConfig.RequireFeedbackReceipt && !item.isLegacyNoId && !string.IsNullOrEmpty(item.submissionId))
                {
                    if (string.IsNullOrEmpty(item.project) ||
                        !string.Equals(ack.project, item.project, StringComparison.Ordinal))
                        return false;
                    string expectedReceiptId = FeedbackUploadQueue.ComputeCanonicalReceiptId(item.project, item.submissionId);
                    if (!string.Equals(ack.receipt_id, expectedReceiptId, StringComparison.Ordinal))
                        return false;
                }

                return true;
            }

            if (ack.receipt_version == 0 && !AnalyticsConfig.RequireFeedbackReceipt)
            {
                return Uri.TryCreate(ack.url, UriKind.Absolute, out Uri ackUrl) &&
                    (ackUrl.Scheme == Uri.UriSchemeHttps || ackUrl.Scheme == Uri.UriSchemeHttp) &&
                    ackUrl.AbsolutePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
            }

            return false;
        }

        private static UnityWebRequest CreateAuthenticatedJsonPost(string url, string jsonBody, string domain, TrafficClassContext trafficClass, int timeoutSeconds)
        {
            byte[] raw = Encoding.UTF8.GetBytes(jsonBody);
            var req = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST);
            req.uploadHandler = new UploadHandlerRaw(raw);
            req.redirectLimit = 0;
            req.timeout = timeoutSeconds;
            req.SetRequestHeader("Content-Type", "application/json");
            SetDomainSecretHeader(req, domain);
            ApplyTrafficClassHeaders(req, trafficClass);
            return req;
        }

        private static void SetDomainSecretHeader(UnityWebRequest req, string domain)
        {
            if (domain == "canary")
                req.SetRequestHeader("X-Canary-Upload-Secret", AnalyticsConfig.CanaryUploadSecret ?? string.Empty);
            else
                req.SetRequestHeader("X-Upload-Secret", AnalyticsConfig.UploadSecret ?? string.Empty);
        }

        private static bool TryClearActiveTicket(Func<ArtifactUploadItem, bool> persistItem, ArtifactUploadItem item)
        {
            string prevAttempt = item.activeAttemptId;
            string prevToken = item.activeCommitToken;
            string prevBoot = item.activeBootSessionId;
            long prevCommitExp = item.activeCommitExpiresAtUtc;
            long prevPutExp = item.activePutExpiresAtUtc;

            item.activeAttemptId = string.Empty;
            item.activeCommitToken = string.Empty;
            item.activeBootSessionId = string.Empty;
            item.activeCommitExpiresAtUtc = 0;
            item.activePutExpiresAtUtc = 0;

            if (persistItem != null && !persistItem(item))
            {
                item.activeAttemptId = prevAttempt;
                item.activeCommitToken = prevToken;
                item.activeBootSessionId = prevBoot;
                item.activeCommitExpiresAtUtc = prevCommitExp;
                item.activePutExpiresAtUtc = prevPutExp;
                return false;
            }

            return true;
        }
    }
}
