using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;
using ZeroEngine.PlayerRouting;

namespace ZGS.Analytics
{
    /// <summary>
    /// Unified v2 3-step direct-to-COS artifact upload engine (v13 §5.1):
    ///   - Step 1 (presign, 15s) -> persist attempt/commit_token/bootSessionId
    ///   - Step 2 (PUT via UploadHandlerFile, redirectLimit=0, 45s stall +
    ///     clamp(90 + ceil(bytes / 128KiB), 90, 480)s budget; finally Dispose-only!)
    ///   - Step 3 (commit, 90s; 409 staging_object_missing -> clear ticket & retry
    ///     Step 1 preserving queue; 409 submission_content_conflict -> terminal Failed)
    ///   - Controlled fallback to upgraded streaming legacy POST /upload ONLY for
    ///     <= 15 MiB feedback .zip on 404 or 503 direct_upload_disabled.
    ///   - Direct streaming legacy POST /upload for isLegacyNoId <= 35 MiB (300s cap).
    /// </summary>
    public static class ArtifactUploadService
    {
        public static readonly string CurrentBootSessionId = Guid.NewGuid().ToString("N");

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
            public string FailureCode { get; }
            public string Reason { get; }
            public long HttpStatusCode { get; }
            public bool PartialAttachments { get; }
            public string ParentLinkToken { get; }
            public long ParentLinkExpiresAtUtc { get; }

            public AttemptOutcome(
                bool succeeded,
                bool terminalFailure = false,
                bool shouldRetryFromPresign = false,
                string failureCode = null,
                string reason = null,
                long httpStatusCode = 0,
                bool partialAttachments = false,
                string parentLinkToken = null,
                long parentLinkExpiresAtUtc = 0)
            {
                Succeeded = succeeded;
                TerminalFailure = terminalFailure;
                ShouldRetryFromPresign = shouldRetryFromPresign;
                FailureCode = string.IsNullOrEmpty(failureCode) ? string.Empty : FeedbackFailureCodes.Normalize(failureCode);
                Reason = FeedbackFailureCodes.SafeDiagnosticId(reason);
                HttpStatusCode = httpStatusCode;
                PartialAttachments = partialAttachments;
                ParentLinkToken = parentLinkToken ?? string.Empty;
                ParentLinkExpiresAtUtc = parentLinkExpiresAtUtc;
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
        }

        [Serializable]
        private sealed class CommitRequestBody
        {
            public string commit_token;
            public string version;
        }

        public static IEnumerator ExecuteUploadAttempt(
            ArtifactQueueStore store,
            ArtifactUploadItem item,
            Action<AttemptOutcome> onComplete)
        {
            if (item == null || !AnalyticsConfig.IsUploadConfigured)
            {
                onComplete?.Invoke(new AttemptOutcome(false, terminalFailure: false, failureCode: FeedbackFailureCodes.NotConfigured, reason: "not_configured"));
                yield break;
            }
            if (string.IsNullOrEmpty(item.payloadPath) || !File.Exists(item.payloadPath))
            {
                onComplete?.Invoke(new AttemptOutcome(false, terminalFailure: true, failureCode: FeedbackFailureCodes.FileRead, reason: "file_missing"));
                yield break;
            }

            // Very old migrated items without submissionId route directly to streaming legacy POST /upload
            if (item.isLegacyNoId)
            {
                if (item.fileSize > ArtifactTransportPolicy.MaxLegacyNoIdBytes)
                {
                    onComplete?.Invoke(new AttemptOutcome(false, terminalFailure: true, failureCode: "F413", reason: "legacy_oversize_unmigratable"));
                    yield break;
                }
                yield return ExecuteLegacyStreamingPost(item, onComplete);
                yield break;
            }

            string domain = string.Equals(AnalyticsConfig.ArtifactUploadDomain, "canary", StringComparison.OrdinalIgnoreCase)
                ? "canary"
                : "prod";
            string routePrefix = domain == "canary" ? "/canary" : string.Empty;
            string baseUrl = AnalyticsConfig.ServerUrl.TrimEnd('/');

            // Cross-restart recovery: if a commit_token was persisted in a prior boot session,
            // query receipt first, then try commit ONCE so server authoritatively decides 200 vs 401.
            if (!string.IsNullOrEmpty(item.activeCommitToken) &&
                !string.Equals(item.activeBootSessionId, CurrentBootSessionId, StringComparison.Ordinal))
            {
                ReceiptLookupResult lookup = default;
                yield return QueryReceiptV2(baseUrl + routePrefix + "/upload/v2/receipt", item, r => lookup = r);
                if (lookup.State == ReceiptLookupState.Confirmed)
                {
                    onComplete?.Invoke(new AttemptOutcome(
                        true,
                        partialAttachments: lookup.PartialAttachments,
                        parentLinkToken: lookup.ParentLinkToken,
                        parentLinkExpiresAtUtc: lookup.ParentLinkExpiresAtUtc));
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

                AttemptOutcome resumedOutcome = default;
                yield return ExecuteCommitStep(baseUrl + routePrefix + "/upload/v2/commit", item, r => resumedOutcome = r);
                if (resumedOutcome.Succeeded || resumedOutcome.TerminalFailure)
                {
                    onComplete?.Invoke(resumedOutcome);
                    yield break;
                }
                // 401 commit_token_expired or 409 staging_object_missing -> clear stale ticket & proceed to Step 1
                ClearActiveTicket(store, item);
            }

            // Step 1: Presign (15s) — failure here NEVER marks uncertainDelivery!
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
                parent_link_token = item.parentLinkToken ?? string.Empty
            });

            ArtifactPresignResponse presign = null;
            long presignStatus = 0;
            UnityWebRequest.Result presignResult = UnityWebRequest.Result.ConnectionError;
            string presignError = string.Empty;

            string logicalPresignUrl = baseUrl + routePrefix + "/upload/v2/presign";
            var presignTimer = Stopwatch.StartNew();
            TimeSpan presignBudget = TimeSpan.FromSeconds(ArtifactTransportPolicy.PresignTimeoutSeconds);
            string presignUrl = AnalyticsRouteAdapter.SelectAndResolveUrl(
                logicalPresignUrl,
                "upload_presign",
                PlayerRouteReplayPolicy.WriteWithSharedIdempotency,
                out PlayerRouteSelection presignSelection);

            for (int routeAttempt = 0; routeAttempt < PlayerRouteSelector.MaxPhysicalAttemptsPerRound; routeAttempt++)
            {
                int timeoutSec = Math.Max(2, (int)Math.Ceiling(Math.Max(2d, (presignBudget - presignTimer.Elapsed).TotalSeconds)));
                presign = null;
                using (var req = CreateAuthenticatedJsonPost(presignUrl, presignJson, domain, timeoutSec))
                {
                    yield return req.SendWebRequest();
                    presignResult = req.result;
                    presignStatus = req.responseCode;
                    presignError = req.error ?? string.Empty;
                    string bodyText = req.downloadHandler?.text ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(bodyText))
                    {
                        try { presign = JsonUtility.FromJson<ArtifactPresignResponse>(bodyText); }
                        catch (ArgumentException) { presign = null; }
                    }

                    if (presignResult == UnityWebRequest.Result.Success)
                    {
                        AnalyticsRouteAdapter.ReportOutcome(presignSelection, PlayerRouteOutcome.Succeeded((int)presignStatus));
                        break;
                    }

                    PlayerRouteOutcome outcome = AnalyticsRouteAdapter.ClassifyRequest(req);
                    if (AnalyticsRouteAdapter.TryFailover(presignSelection, outcome, presignBudget - presignTimer.Elapsed, out PlayerRouteSelection backupSelection))
                    {
                        presignSelection = backupSelection;
                        presignUrl = AnalyticsRouteAdapter.RewriteForSelection(logicalPresignUrl, presignSelection);
                        continue;
                    }
                    break;
                }
            }

            if (presignResult != UnityWebRequest.Result.Success)
            {
                string detail = presign?.detail ?? string.Empty;
                // Child artifact parent_link_token expired -> refresh from parent receipt before 7d cutoff
                if (presignStatus == 403 &&
                    string.Equals(detail, "parent_link_token_expired", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrEmpty(item.parentSubmissionId))
                {
                    bool refreshed = false;
                    yield return TryRefreshParentLinkToken(baseUrl + routePrefix + "/upload/v2/receipt", store, item, ok => refreshed = ok);
                    onComplete?.Invoke(new AttemptOutcome(
                        false,
                        terminalFailure: false,
                        shouldRetryFromPresign: refreshed,
                        failureCode: "F403",
                        reason: refreshed ? "parent_link_refreshed" : "parent_link_refresh_deferred",
                        httpStatusCode: 403));
                    yield break;
                }

                // Controlled v2 -> v1 fallback ONLY on 404 or 503 direct_upload_disabled for <= 15 MiB feedback .zip
                if (ArtifactTransportPolicy.CanFallbackToLegacyV1(item, presignStatus, detail))
                {
                    yield return ExecuteLegacyStreamingPost(item, onComplete);
                    yield break;
                }

                string code = FeedbackFailureCodes.FromTransport(presignResult, presignStatus, presignError);
                bool terminal = presignStatus == 409 && ArtifactTransportPolicy.IsCommit409TerminalConflict(detail);
                onComplete?.Invoke(new AttemptOutcome(
                    false,
                    terminalFailure: terminal,
                    failureCode: code,
                    reason: !string.IsNullOrEmpty(detail) ? detail : FeedbackFailureCodes.TransportReason(presignResult, presignStatus, presignError),
                    httpStatusCode: presignStatus));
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
                    ? new AttemptOutcome(true, partialAttachments: presign.partial, parentLinkToken: presign.parent_link_token, parentLinkExpiresAtUtc: presign.parent_link_expires_at)
                    : new AttemptOutcome(false, failureCode: FeedbackFailureCodes.ResponseProcessing, reason: "unverified_already_committed"));
                yield break;
            }
            if (string.Equals(presign.state, "in_flight", StringComparison.OrdinalIgnoreCase))
            {
                onComplete?.Invoke(new AttemptOutcome(false, failureCode: FeedbackFailureCodes.Connection, reason: "server_commit_in_flight"));
                yield break;
            }

            // Strictly validate COS host, canonical staging path, and signed headers BEFORE sending any bytes!
            if (!ArtifactTransportPolicy.TryValidatePresignedPutTarget(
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
                    out string validationRejection))
            {
                onComplete?.Invoke(new AttemptOutcome(false, failureCode: FeedbackFailureCodes.ResponseProcessing, reason: validationRejection));
                yield break;
            }

            // Persist ticket & bootSessionId BEFORE issuing PUT
            item.activeAttemptId = presign.attempt_id;
            item.activeCommitToken = presign.commit_token;
            item.activeBootSessionId = CurrentBootSessionId;
            item.activePutExpiresAtUtc = presign.put_expires_at;
            item.activeCommitExpiresAtUtc = presign.commit_expires_at;
            store?.TryUpdateItem(item);

            // Step 2: Direct streaming PUT to COS via UploadHandlerFile (zero heap copy, redirectLimit=0)
            int putBudgetSeconds = ArtifactTransportPolicy.ComputeCosPutTimeoutSeconds(item.fileSize);
            UnityWebRequest.Result putResult = UnityWebRequest.Result.ConnectionError;
            long putStatus = 0;
            string putError = string.Empty;
            bool stalled = false;

            UnityWebRequest putReq = null;
            try
            {
                putReq = new UnityWebRequest(presign.put_url, UnityWebRequest.kHttpVerbPUT);
                putReq.uploadHandler = new UploadHandlerFile(item.payloadPath);
                putReq.downloadHandler = new DownloadHandlerBuffer();
                putReq.redirectLimit = 0;
                putReq.timeout = putBudgetSeconds;
                putReq.SetRequestHeader("Content-MD5", item.contentMd5Base64);
                putReq.SetRequestHeader("Content-Type", string.IsNullOrEmpty(item.contentType) ? "application/octet-stream" : item.contentType);

                UnityWebRequestAsyncOperation op = putReq.SendWebRequest();
                float startedRealtime = Time.realtimeSinceStartup;
                float lastProgressRealtime = startedRealtime;
                float lastProgress = -1f;

                while (!op.isDone)
                {
                    float nowRt = Time.realtimeSinceStartup;
                    if (putReq.uploadProgress > lastProgress + 0.0001f)
                    {
                        lastProgress = putReq.uploadProgress;
                        lastProgressRealtime = nowRt;
                    }
                    if (nowRt - lastProgressRealtime >= ArtifactTransportPolicy.StallTimeoutSeconds ||
                        nowRt - startedRealtime >= putBudgetSeconds)
                    {
                        stalled = true;
                        putReq.Abort();
                        break;
                    }
                    yield return null;
                }

                putResult = putReq.result;
                putStatus = putReq.responseCode;
                putError = putReq.error ?? string.Empty;
            }
            finally
            {
                // Iron rule (v13 §5.1): finally ONLY Disposes handles, NEVER deletes payload file!
                putReq?.Dispose();
            }

            if (stalled || putResult != UnityWebRequest.Result.Success)
            {
                string code = stalled
                    ? FeedbackFailureCodes.Timeout
                    : FeedbackFailureCodes.FromTransport(putResult, putStatus, putError);
                string reason = stalled
                    ? "put_stall_timeout"
                    : FeedbackFailureCodes.TransportReason(putResult, putStatus, putError);
                onComplete?.Invoke(new AttemptOutcome(false, failureCode: code, reason: reason, httpStatusCode: putStatus));
                yield break;
            }

            // Step 3: Commit (90s)
            AttemptOutcome commitOutcome = default;
            yield return ExecuteCommitStep(baseUrl + routePrefix + "/upload/v2/commit", item, r => commitOutcome = r);
            if (commitOutcome.ShouldRetryFromPresign)
                ClearActiveTicket(store, item);
            onComplete?.Invoke(commitOutcome);
        }

        private static IEnumerator ExecuteCommitStep(
            string commitUrl,
            ArtifactUploadItem item,
            Action<AttemptOutcome> onComplete)
        {
            string domain = string.Equals(AnalyticsConfig.ArtifactUploadDomain, "canary", StringComparison.OrdinalIgnoreCase)
                ? "canary"
                : "prod";
            string json = JsonUtility.ToJson(new CommitRequestBody
            {
                commit_token = item.activeCommitToken,
                version = string.IsNullOrEmpty(item.version) ? "unknown" : item.version
            });

            var commitTimer = Stopwatch.StartNew();
            TimeSpan commitBudget = TimeSpan.FromSeconds(ArtifactTransportPolicy.CommitTimeoutSeconds);
            string resolvedCommitUrl = AnalyticsRouteAdapter.SelectAndResolveUrl(
                commitUrl,
                "upload_commit",
                PlayerRouteReplayPolicy.WriteWithSharedIdempotency,
                out PlayerRouteSelection commitSelection);

            for (int routeAttempt = 0; routeAttempt < PlayerRouteSelector.MaxPhysicalAttemptsPerRound; routeAttempt++)
            {
                int timeoutSec = Math.Max(2, (int)Math.Ceiling(Math.Max(2d, (commitBudget - commitTimer.Elapsed).TotalSeconds)));
                using (var req = CreateAuthenticatedJsonPost(resolvedCommitUrl, json, domain, timeoutSec))
                {
                    yield return req.SendWebRequest();
                    string bodyText = req.downloadHandler?.text ?? string.Empty;
                    ArtifactReceiptResponse parsed = null;
                    if (!string.IsNullOrWhiteSpace(bodyText))
                    {
                        try { parsed = JsonUtility.FromJson<ArtifactReceiptResponse>(bodyText); }
                        catch (ArgumentException) { parsed = null; }
                    }

                    if (req.result == UnityWebRequest.Result.Success && parsed != null)
                    {
                        AnalyticsRouteAdapter.ReportOutcome(commitSelection, PlayerRouteOutcome.Succeeded((int)req.responseCode));
                        if (string.Equals(parsed.status, "ok", StringComparison.OrdinalIgnoreCase) &&
                            parsed.submission_id == item.submissionId &&
                            string.Equals(parsed.original_sha256, item.fileSha256, StringComparison.OrdinalIgnoreCase) &&
                            !string.IsNullOrEmpty(parsed.receipt_id))
                        {
                            onComplete?.Invoke(new AttemptOutcome(
                                true,
                                partialAttachments: parsed.partial,
                                parentLinkToken: parsed.parent_link_token,
                                parentLinkExpiresAtUtc: parsed.parent_link_expires_at));
                            yield break;
                        }
                        onComplete?.Invoke(new AttemptOutcome(false, failureCode: FeedbackFailureCodes.ResponseProcessing, reason: "commit_receipt_unverified", httpStatusCode: req.responseCode));
                        yield break;
                    }

                    PlayerRouteOutcome routeOutcome = AnalyticsRouteAdapter.ClassifyRequest(req);
                    if (AnalyticsRouteAdapter.TryFailover(commitSelection, routeOutcome, commitBudget - commitTimer.Elapsed, out PlayerRouteSelection backupSelection))
                    {
                        commitSelection = backupSelection;
                        resolvedCommitUrl = AnalyticsRouteAdapter.RewriteForSelection(commitUrl, commitSelection);
                        continue;
                    }

                    string detail = parsed?.detail ?? string.Empty;
                    if (req.responseCode == 409 && ArtifactTransportPolicy.IsCommit409RetryableMissingStaging(detail))
                    {
                        // Preserve queue & re-presign from Step 1!
                        onComplete?.Invoke(new AttemptOutcome(false, terminalFailure: false, shouldRetryFromPresign: true, failureCode: "F409", reason: "staging_object_missing", httpStatusCode: 409));
                        yield break;
                    }
                    if (req.responseCode == 409 && ArtifactTransportPolicy.IsCommit409TerminalConflict(detail))
                    {
                        onComplete?.Invoke(new AttemptOutcome(false, terminalFailure: true, failureCode: "F409", reason: "submission_content_conflict", httpStatusCode: 409));
                        yield break;
                    }
                    if (req.responseCode == 401 && string.Equals(detail, "commit_token_expired", StringComparison.OrdinalIgnoreCase))
                    {
                        onComplete?.Invoke(new AttemptOutcome(false, terminalFailure: false, shouldRetryFromPresign: true, failureCode: "F401", reason: "commit_token_expired", httpStatusCode: 401));
                        yield break;
                    }

                    string code = FeedbackFailureCodes.FromTransport(req.result, req.responseCode, req.error);
                    onComplete?.Invoke(new AttemptOutcome(
                        false,
                        failureCode: code,
                        reason: !string.IsNullOrEmpty(detail) ? detail : FeedbackFailureCodes.TransportReason(req.result, req.responseCode, req.error),
                        httpStatusCode: req.responseCode));
                    yield break;
                }
            }
        }

        public static IEnumerator QueryReceiptV2(
            string receiptUrl,
            ArtifactUploadItem item,
            Action<ReceiptLookupResult> onComplete)
        {
            string domain = string.Equals(AnalyticsConfig.ArtifactUploadDomain, "canary", StringComparison.OrdinalIgnoreCase)
                ? "canary"
                : "prod";
            var receiptTimer = Stopwatch.StartNew();
            TimeSpan receiptBudget = TimeSpan.FromSeconds(ArtifactTransportPolicy.ReceiptTimeoutSeconds);
            string resolvedReceiptUrl = AnalyticsRouteAdapter.SelectAndResolveUrl(
                receiptUrl,
                "upload_receipt",
                PlayerRouteReplayPolicy.ReadOnlyIdempotent,
                out PlayerRouteSelection receiptSelection);

            for (int routeAttempt = 0; routeAttempt < PlayerRouteSelector.MaxPhysicalAttemptsPerRound; routeAttempt++)
            {
                int timeoutSec = Math.Max(2, (int)Math.Ceiling(Math.Max(2d, (receiptBudget - receiptTimer.Elapsed).TotalSeconds)));
                using (var req = UnityWebRequest.Get(resolvedReceiptUrl))
                {
                    req.redirectLimit = 0;
                    req.timeout = timeoutSec;
                    SetDomainSecretHeader(req, domain);
                    req.SetRequestHeader("X-Feedback-Project", item.project ?? string.Empty);
                    req.SetRequestHeader("X-Artifact-Category", item.category ?? ArtifactCategories.Feedback);
                    req.SetRequestHeader("X-Feedback-Submission-Id", item.submissionId ?? string.Empty);
                    req.SetRequestHeader("X-Feedback-Content-Sha256", item.fileSha256 ?? string.Empty);
                    yield return req.SendWebRequest();
                    if (req.result != UnityWebRequest.Result.Success)
                    {
                        PlayerRouteOutcome outcome = AnalyticsRouteAdapter.ClassifyRequest(req);
                        if (AnalyticsRouteAdapter.TryFailover(receiptSelection, outcome, receiptBudget - receiptTimer.Elapsed, out PlayerRouteSelection backupSelection))
                        {
                            receiptSelection = backupSelection;
                            resolvedReceiptUrl = AnalyticsRouteAdapter.RewriteForSelection(receiptUrl, receiptSelection);
                            continue;
                        }
                        onComplete?.Invoke(new ReceiptLookupResult(ReceiptLookupState.Indeterminate, reason: "receipt_query_failed"));
                        yield break;
                    }
                    AnalyticsRouteAdapter.ReportOutcome(receiptSelection, PlayerRouteOutcome.Succeeded((int)req.responseCode));
                    long nowUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    onComplete?.Invoke(ArtifactTransportPolicy.ParseV2ReceiptResponse(req.downloadHandler?.text, item, nowUtc));
                    yield break;
                }
            }
        }

        private static IEnumerator TryRefreshParentLinkToken(
            string receiptUrl,
            ArtifactQueueStore store,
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
                store?.TryUpdateItem(childItem);
                onComplete?.Invoke(true);
                yield break;
            }
            onComplete?.Invoke(false);
        }

        private static IEnumerator ExecuteLegacyStreamingPost(
            ArtifactUploadItem item,
            Action<AttemptOutcome> onComplete)
        {
            int budgetSeconds = ArtifactTransportPolicy.ComputeLegacyPostTimeoutSeconds(item.fileSize);
            string baseUrl = AnalyticsConfig.ServerUrl.TrimEnd('/');
            string domain = string.Equals(AnalyticsConfig.ArtifactUploadDomain, "canary", StringComparison.OrdinalIgnoreCase)
                ? "canary"
                : "prod";
            string uploadUrl = baseUrl + (domain == "canary" ? "/canary/upload" : "/upload");

            byte[] fileBytes;
            try
            {
                fileBytes = File.ReadAllBytes(item.payloadPath);
            }
            catch (Exception exc)
            {
                onComplete?.Invoke(new AttemptOutcome(false, terminalFailure: true, failureCode: FeedbackFailureCodes.FileRead, reason: exc.GetType().Name));
                yield break;
            }

            var form = new WWWForm();
            form.AddField("version", string.IsNullOrEmpty(item.version) ? "unknown" : item.version);
            form.AddField("timestamp", DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            if (!string.IsNullOrEmpty(item.submissionId))
                form.AddField("submission_id", item.submissionId);
            form.AddBinaryData("file", fileBytes, Path.GetFileName(item.payloadPath), "application/zip");

            PlayerRouteReplayPolicy legacyReplay = item.isLegacyNoId
                ? PlayerRouteReplayPolicy.NonIdempotentOrUnknown
                : PlayerRouteReplayPolicy.WriteWithSharedIdempotency;
            var legacyTimer = Stopwatch.StartNew();
            TimeSpan legacyBudget = TimeSpan.FromSeconds(budgetSeconds);
            string resolvedUploadUrl = AnalyticsRouteAdapter.SelectAndResolveUrl(
                uploadUrl,
                "upload_legacy",
                legacyReplay,
                out PlayerRouteSelection legacySelection);

            for (int routeAttempt = 0; routeAttempt < PlayerRouteSelector.MaxPhysicalAttemptsPerRound; routeAttempt++)
            {
                int attemptTimeout = Math.Max(5, (int)Math.Ceiling(Math.Max(5d, (legacyBudget - legacyTimer.Elapsed).TotalSeconds)));
                using (var req = UnityWebRequest.Post(resolvedUploadUrl, form))
                {
                    req.redirectLimit = 0;
                    req.timeout = attemptTimeout;
                    SetDomainSecretHeader(req, domain);
                    if (!string.IsNullOrEmpty(item.idempotencyKey))
                        req.SetRequestHeader("Idempotency-Key", item.idempotencyKey);
                    if (!string.IsNullOrEmpty(item.submissionId))
                        req.SetRequestHeader("X-Feedback-Submission-Id", item.submissionId);

                    UnityWebRequestAsyncOperation op = req.SendWebRequest();
                    float started = Time.realtimeSinceStartup;
                    float lastProgAt = started;
                    float lastProg = -1f;
                    bool stalled = false;
                    while (!op.isDone)
                    {
                        float nowRt = Time.realtimeSinceStartup;
                        if (req.uploadProgress > lastProg + 0.0001f)
                        {
                            lastProg = req.uploadProgress;
                            lastProgAt = nowRt;
                        }
                        if (nowRt - lastProgAt >= ArtifactTransportPolicy.StallTimeoutSeconds || nowRt - started >= attemptTimeout)
                        {
                            stalled = true;
                            req.Abort();
                            break;
                        }
                        yield return null;
                    }

                    if (!stalled && req.result == UnityWebRequest.Result.Success)
                    {
                        AnalyticsRouteAdapter.ReportOutcome(legacySelection, PlayerRouteOutcome.Succeeded((int)req.responseCode));
                        ArtifactReceiptResponse ack = null;
                        try { ack = JsonUtility.FromJson<ArtifactReceiptResponse>(req.downloadHandler?.text ?? string.Empty); }
                        catch (ArgumentException) { ack = null; }
                        if (ack != null && string.Equals(ack.status, "ok", StringComparison.OrdinalIgnoreCase) &&
                            (!string.IsNullOrEmpty(ack.receipt_id) || !string.IsNullOrEmpty(ack.url)))
                        {
                            onComplete?.Invoke(new AttemptOutcome(true, partialAttachments: ack.partial));
                            yield break;
                        }
                        onComplete?.Invoke(new AttemptOutcome(false, failureCode: FeedbackFailureCodes.ResponseProcessing, reason: "legacy_ack_unverified", httpStatusCode: req.responseCode));
                        yield break;
                    }

                    PlayerRouteOutcome routeOutcome = AnalyticsRouteAdapter.ClassifyRequest(
                        req,
                        timedOut: stalled,
                        confirmedUnsent: lastProg <= 0f && req.responseCode == 0 && !stalled);
                    if (AnalyticsRouteAdapter.TryFailover(legacySelection, routeOutcome, legacyBudget - legacyTimer.Elapsed, out PlayerRouteSelection backupSelection))
                    {
                        legacySelection = backupSelection;
                        resolvedUploadUrl = AnalyticsRouteAdapter.RewriteForSelection(uploadUrl, legacySelection);
                        continue;
                    }

                    if (item.isLegacyNoId)
                    {
                        item.legacyUncertainRetries++;
                        if (item.legacyUncertainRetries > ArtifactTransportPolicy.MaxLegacyUncertainRetries)
                        {
                            onComplete?.Invoke(new AttemptOutcome(false, terminalFailure: true, failureCode: FeedbackFailureCodes.ResponseProcessing, reason: "legacy_unverifiable"));
                            yield break;
                        }
                    }
                    string code = stalled ? FeedbackFailureCodes.Timeout : FeedbackFailureCodes.FromTransport(req.result, req.responseCode, req.error);
                    onComplete?.Invoke(new AttemptOutcome(
                        false,
                        failureCode: code,
                        reason: stalled ? "legacy_post_stall_timeout" : FeedbackFailureCodes.TransportReason(req.result, req.responseCode, req.error),
                        httpStatusCode: req.responseCode));
                    yield break;
                }
            }
        }

        private static UnityWebRequest CreateAuthenticatedJsonPost(string url, string jsonBody, string domain, int timeoutSeconds)
        {
            byte[] raw = Encoding.UTF8.GetBytes(jsonBody);
            var req = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST);
            req.uploadHandler = new UploadHandlerRaw(raw);
            req.downloadHandler = new DownloadHandlerBuffer();
            req.redirectLimit = 0;
            req.timeout = timeoutSeconds;
            req.SetRequestHeader("Content-Type", "application/json");
            SetDomainSecretHeader(req, domain);
            return req;
        }

        private static void SetDomainSecretHeader(UnityWebRequest req, string domain)
        {
            if (domain == "canary")
                req.SetRequestHeader("X-Canary-Upload-Secret", AnalyticsConfig.CanaryUploadSecret ?? string.Empty);
            else
                req.SetRequestHeader("X-Upload-Secret", AnalyticsConfig.UploadSecret ?? string.Empty);
        }

        private static void ClearActiveTicket(ArtifactQueueStore store, ArtifactUploadItem item)
        {
            item.activeAttemptId = string.Empty;
            item.activeCommitToken = string.Empty;
            item.activeBootSessionId = string.Empty;
            item.activeCommitExpiresAtUtc = 0;
            item.activePutExpiresAtUtc = 0;
            store?.TryUpdateItem(item);
        }
    }
}
