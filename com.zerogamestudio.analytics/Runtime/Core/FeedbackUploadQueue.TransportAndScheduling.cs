using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;
using ZeroEngine.PlayerRouting;
using ZeroEngine.PlayerRouting.Unity;

namespace ZGS.Analytics
{
    public static partial class FeedbackUploadQueue
    {
        /// <summary>
        /// 执行单次上传
        /// </summary>
        private static IEnumerator DoUpload(
            string zipPath,
            string version,
            Action<FeedbackUploadAttempt> onComplete,
            string submissionId = null,
            string idempotencyKey = null,
            int attempt = 1,
            string fileSha256 = null,
            string project = null)
        {
            if (!AnalyticsConfig.IsEffectiveUploadConfigured)
            {
                const string code = FeedbackFailureCodes.NotConfigured;
                ReportUploadFailure(submissionId, code, "not_configured", attempt: attempt);
                onComplete?.Invoke(new FeedbackUploadAttempt(false, code, reason: "not_configured"));
                yield break;
            }

            TrafficClassContext trafficClass = TrafficClassRegistry.ResolveCurrent();
            if (!ArtifactUploadService.TryResolveUploadRouting(trafficClass, out string domain, out string envOverride, out string routePrefix, out string routingFailure))
            {
                const string code = FeedbackFailureCodes.NotConfigured;
                ReportUploadFailure(submissionId, code, routingFailure, attempt: attempt);
                onComplete?.Invoke(new FeedbackUploadAttempt(false, code, reason: routingFailure));
                yield break;
            }

            string baseUrl = AnalyticsConfig.ServerUrl.TrimEnd('/');
            string uploadUrl = baseUrl + routePrefix + "/upload";
            string fileName = Path.GetFileName(zipPath);
            string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");

            long sourceFileBytes;
            MultipartUploadFileBuilder.PreparedMultipartFile prepared;
            try
            {
                var info = new FileInfo(zipPath);
                if (!info.Exists || info.Length <= 0)
                    throw new FileNotFoundException("Feedback archive missing or empty.", zipPath);
                sourceFileBytes = info.Length;

                var fields = new List<KeyValuePair<string, string>>(3)
                {
                    new KeyValuePair<string, string>("version", version ?? string.Empty),
                    new KeyValuePair<string, string>("timestamp", timestamp)
                };
                if (!string.IsNullOrEmpty(submissionId))
                    fields.Add(new KeyValuePair<string, string>("submission_id", submissionId));

                prepared = MultipartUploadFileBuilder.CreateFromFile(
                    zipPath,
                    "file",
                    fileName,
                    "application/zip",
                    fields);
            }
            catch (Exception e)
            {
                ReportUploadFailure(submissionId, FeedbackFailureCodes.FileRead, e.GetType().Name, attempt: attempt);
                onComplete?.Invoke(new FeedbackUploadAttempt(false, FeedbackFailureCodes.FileRead, reason: e.GetType().Name));
                yield break;
            }

            PlayerRouteHttpResponse response = null;
            try
            {
                PlayerRouteReplayPolicy replayPolicy = (!string.IsNullOrEmpty(submissionId) && !string.IsNullOrEmpty(idempotencyKey))
                    ? PlayerRouteReplayPolicy.WriteWithSharedIdempotency
                    : PlayerRouteReplayPolicy.NonIdempotentOrUnknown;
                TimeSpan totalBudget = TimeSpan.FromSeconds(ArtifactTransportPolicy.ComputeLegacyPostTimeoutSeconds(sourceFileBytes));
                var spec = new PlayerRouteHttpRequestSpec
                {
                    Mode = PlayerRouteMode.Routed,
                    Service = AnalyticsRouteAdapter.UploadLegacyServiceName,
                    Operation = "feedback_upload",
                    EnvironmentOverride = envOverride,
                    LogicalUrl = uploadUrl,
                    ReplayPolicy = replayPolicy,
                    TotalBudget = totalBudget,
                    StallTimeout = TimeSpan.FromSeconds(ArtifactTransportPolicy.StallTimeoutSeconds),
                    MinAttemptTimeoutSeconds = 5,
                    MaxAttemptTimeoutSeconds = 300,
                    RequestFactory = ctx =>
                    {
                        UnityWebRequest req = CreateStreamingUploadRequest(
                            ctx.ResolvedUrl,
                            prepared,
                            submissionId,
                            idempotencyKey,
                            ctx.AttemptTimeoutSeconds,
                            domain,
                            trafficClass);
                        return req;
                    }
                };

                var responseTask = AnalyticsRouteAdapter.StartHttpTask(spec);
                while (!responseTask.IsCompleted)
                    yield return null;
                response = AnalyticsRouteAdapter.ReadCompletedHttpTask(responseTask, uploadUrl);
            }
            finally
            {
                // Delete ONLY the disposable multipart temp file AFTER UnityWebRequest.Dispose().
                // Original zipPath is preserved until server receipt confirmation.
                prepared.Dispose();
            }

            if (response == null || response.RequestCreationFailed)
            {
                string excName = string.IsNullOrEmpty(response?.RequestCreationExceptionType)
                    ? "request_creation_failed"
                    : response.RequestCreationExceptionType;
                ReportUploadFailure(submissionId, FeedbackFailureCodes.Connection, excName, attempt: attempt);
                onComplete?.Invoke(new FeedbackUploadAttempt(false, FeedbackFailureCodes.Connection, reason: "request_creation_failed"));
                yield break;
            }

            bool success = response.IsTransportSuccess;
            bool partial = false;
            if (success && !string.IsNullOrEmpty(submissionId) && !TryReadUploadAcknowledgement(
                    response.BodyText,
                    new PendingUpload { submissionId = submissionId, fileSha256 = fileSha256, project = project },
                    out partial))
            {
                ReportUploadFailure(submissionId, FeedbackFailureCodes.ResponseProcessing,
                    "receipt_unverified", httpStatusCode: response.HttpStatusCode, attempt: attempt);
                onComplete?.Invoke(new FeedbackUploadAttempt(false,
                    FeedbackFailureCodes.ResponseProcessing, reason: "receipt_unverified"));
                yield break;
            }

            if (!success)
            {
                string failureCode = FeedbackFailureCodes.FromTransport(response.WebRequestResult, response.HttpStatusCode, response.Error);
                string requestId = response.GetHeader("X-Request-ID") ?? response.GetHeader("CF-RAY");
                string reason = FeedbackFailureCodes.TransportReason(response.WebRequestResult, response.HttpStatusCode, response.Error);
                ReportUploadFailure(
                    submissionId,
                    failureCode,
                    reason,
                    response.HttpStatusCode,
                    requestId,
                    attempt,
                    response.WebRequestResult,
                    FeedbackFailureCodes.TransportCurlErrorCode(response.Error));
                onComplete?.Invoke(new FeedbackUploadAttempt(
                    false,
                    failureCode,
                    response.HttpStatusCode,
                    requestId,
                    reason));
                yield break;
            }

            string okRequestId = FeedbackFailureCodes.SafeDiagnosticId(response.GetHeader("X-Request-ID") ?? response.GetHeader("CF-RAY"));
            UnityEngine.Debug.Log($"[FeedbackUpload] confirmed submission={FeedbackFailureCodes.SafeDiagnosticId(submissionId)} http={response.HttpStatusCode} request={okRequestId}");
            onComplete?.Invoke(new FeedbackUploadAttempt(true, httpStatusCode: response.HttpStatusCode,
                requestId: okRequestId, partialAttachments: partial));
        }

        private static UnityWebRequest CreateStreamingUploadRequest(
            string uploadUrl,
            MultipartUploadFileBuilder.PreparedMultipartFile prepared,
            string submissionId,
            string idempotencyKey,
            int timeoutSeconds,
            string domain = "prod",
            TrafficClassContext? trafficClass = null)
        {
            var request = new UnityWebRequest(uploadUrl, UnityWebRequest.kHttpVerbPOST);
            var uploadHandler = new UploadHandlerFile(prepared.TempFilePath);
            uploadHandler.contentType = prepared.ContentTypeHeader;
            request.uploadHandler = uploadHandler;
            request.redirectLimit = 0;
            request.timeout = Math.Max(5, timeoutSeconds);
            request.SetRequestHeader("Content-Type", prepared.ContentTypeHeader);
            ApplyLegacyUploadHeaders(request, submissionId, idempotencyKey, domain, trafficClass);
            return request;
        }

        // Kept for backwards compatibility with header/omitted-form-secret unit tests.
        // Runtime uploads use CreateStreamingUploadRequest + MultipartUploadFileBuilder + UploadHandlerFile.
        private static UnityWebRequest CreateUploadRequest(
            string uploadUrl,
            string version,
            string timestamp,
            string fileName,
            byte[] fileData,
            string submissionId,
            string idempotencyKey)
        {
            var form = new WWWForm();
            form.AddField("version", version);
            form.AddField("timestamp", timestamp);
            if (!string.IsNullOrEmpty(submissionId))
                form.AddField("submission_id", submissionId);
            form.AddBinaryData("file", fileData, fileName, "application/zip");

            UnityWebRequest request = UnityWebRequest.Post(uploadUrl, form);
            request.redirectLimit = 0;
            ApplyLegacyUploadHeaders(request, submissionId, idempotencyKey);
            request.timeout = ArtifactTransportPolicy.ComputeLegacyPostTimeoutSeconds(fileData?.Length ?? 0L);
            return request;
        }

        private static void ApplyLegacyUploadHeaders(
            UnityWebRequest request,
            string submissionId,
            string idempotencyKey,
            string domain = "prod",
            TrafficClassContext? trafficClass = null)
        {
            if (string.Equals(domain, "canary", StringComparison.OrdinalIgnoreCase))
                request.SetRequestHeader("X-Canary-Upload-Secret", AnalyticsConfig.CanaryUploadSecret ?? string.Empty);
            else
                request.SetRequestHeader(UploadSecretHeaderName, AnalyticsConfig.UploadSecret);
            if (trafficClass.HasValue)
                ArtifactUploadService.ApplyTrafficClassHeaders(request, trafficClass.Value);
            if (!string.IsNullOrEmpty(idempotencyKey))
            {
                request.SetRequestHeader(IdempotencyHeaderName, idempotencyKey);
                if (!string.IsNullOrEmpty(submissionId))
                    request.SetRequestHeader(SubmissionIdHeaderName, submissionId);
            }
        }

        internal static bool ShouldUseDirectUploadV2(PendingUpload pending)
        {
            return AnalyticsConfig.EnableDirectUploadV2
                && !string.IsNullOrWhiteSpace(AnalyticsConfig.ExpectedCosBucketAppId)
                && pending != null
                && !string.IsNullOrEmpty(pending.submissionId);
        }

        private static IEnumerator DoUploadV2(
            PendingUpload pending,
            Action<FeedbackUploadAttempt> onComplete,
            long? recoveryUpdatedAtAnchor = null)
        {
            int attempt = pending.retryCount + 1;
            if (!AnalyticsConfig.IsEffectiveUploadConfigured)
            {
                const string code = FeedbackFailureCodes.NotConfigured;
                ReportUploadFailure(pending.submissionId, code, "not_configured", attempt: attempt);
                onComplete?.Invoke(new FeedbackUploadAttempt(false, code, reason: "not_configured"));
                yield break;
            }

            if (string.IsNullOrEmpty(pending.activeCommitToken) &&
                (string.IsNullOrEmpty(pending.fileSha256) || string.IsNullOrEmpty(pending.contentMd5Base64) || pending.fileSize <= 0) &&
                !TryComputeFileFingerprint(pending.zipPath, out pending.fileSize, out pending.fileSha256, out pending.contentMd5Base64, out string fpReason))
            {
                ReportUploadFailure(pending.submissionId, FeedbackFailureCodes.FileRead, fpReason, attempt: attempt);
                onComplete?.Invoke(new FeedbackUploadAttempt(false, FeedbackFailureCodes.FileRead, reason: fpReason));
                yield break;
            }

            var v2Item = new ArtifactUploadItem
            {
                submissionId = pending.submissionId,
                idempotencyKey = pending.idempotencyKey,
                category = ArtifactCategories.Feedback,
                project = ProjectIdentity(pending),
                payloadPath = pending.zipPath,
                version = pending.version,
                userName = pending.userName,
                fileSize = pending.fileSize,
                fileSha256 = pending.fileSha256,
                contentMd5Base64 = pending.contentMd5Base64,
                contentType = "application/zip",
                createdAtUtc = pending.createdAt,
                updatedAtUtc = recoveryUpdatedAtAnchor.HasValue ? recoveryUpdatedAtAnchor.Value : pending.updatedAt,
                lastAttemptAt = pending.lastAttemptAt,
                activeAttemptId = pending.activeAttemptId ?? string.Empty,
                activeCommitToken = pending.activeCommitToken ?? string.Empty,
                activeBootSessionId = pending.activeBootSessionId ?? string.Empty,
                activeCommitExpiresAtUtc = pending.activeCommitExpiresAtUtc,
                activePutExpiresAtUtc = pending.activePutExpiresAtUtc,
                parentLinkToken = pending.parentLinkToken ?? string.Empty,
                parentLinkExpiresAtUtc = pending.parentLinkExpiresAtUtc
            };

            bool PersistCheckpoint(ArtifactUploadItem updated)
            {
                PendingUpload target = ResolveLivePendingItem(pending);
                if (target == null)
                    return false;

                string prevAttempt = target.activeAttemptId;
                string prevToken = target.activeCommitToken;
                string prevBoot = target.activeBootSessionId;
                long prevCommitExp = target.activeCommitExpiresAtUtc;
                long prevPutExp = target.activePutExpiresAtUtc;
                string prevParentToken = target.parentLinkToken;
                long prevParentExp = target.parentLinkExpiresAtUtc;
                long prevLastAttemptAt = target.lastAttemptAt;
                long prevUpdatedAt = target.updatedAt;

                void ApplyTo(PendingUpload slot)
                {
                    slot.activeAttemptId = updated.activeAttemptId ?? string.Empty;
                    slot.activeCommitToken = updated.activeCommitToken ?? string.Empty;
                    slot.activeBootSessionId = updated.activeBootSessionId ?? string.Empty;
                    slot.activeCommitExpiresAtUtc = updated.activeCommitExpiresAtUtc;
                    slot.activePutExpiresAtUtc = updated.activePutExpiresAtUtc;
                    slot.parentLinkToken = updated.parentLinkToken ?? string.Empty;
                    slot.parentLinkExpiresAtUtc = updated.parentLinkExpiresAtUtc;
                    if (updated.lastAttemptAt > 0)
                        slot.lastAttemptAt = updated.lastAttemptAt;
                    if (updated.updatedAtUtc > 0)
                        slot.updatedAt = updated.updatedAtUtc;
                }

                ApplyTo(target);
                if (!ReferenceEquals(target, pending))
                    ApplyTo(pending);

                if (!TryPersistQueue(_pendingUploads))
                {
                    void Rollback(PendingUpload slot)
                    {
                        slot.activeAttemptId = prevAttempt;
                        slot.activeCommitToken = prevToken;
                        slot.activeBootSessionId = prevBoot;
                        slot.activeCommitExpiresAtUtc = prevCommitExp;
                        slot.activePutExpiresAtUtc = prevPutExp;
                        slot.parentLinkToken = prevParentToken;
                        slot.parentLinkExpiresAtUtc = prevParentExp;
                        slot.lastAttemptAt = prevLastAttemptAt;
                        slot.updatedAt = prevUpdatedAt;
                    }

                    Rollback(target);
                    if (!ReferenceEquals(target, pending))
                        Rollback(pending);
                    return false;
                }
                return true;
            }

            static PendingUpload ResolveLivePendingItem(PendingUpload original)
            {
                if (_pendingUploads == null || original == null)
                    return null;
                if (_pendingUploads.Contains(original))
                    return original;
                return _pendingUploads.Find(p => MatchesPendingIdentity(p, original));
            }

            bool deferredValidationNeeded = !string.IsNullOrEmpty(pending.activeCommitToken);
            string ValidateLocalPayloadBeforePresign()
            {
                if (!File.Exists(pending.zipPath))
                    return "file_missing";
                if (!TryValidatePendingFile(pending, out string validationReason))
                    return validationReason;
                if ((string.IsNullOrEmpty(pending.fileSha256) || string.IsNullOrEmpty(pending.contentMd5Base64) || pending.fileSize <= 0) &&
                    !TryComputeFileFingerprint(pending.zipPath, out pending.fileSize, out pending.fileSha256, out pending.contentMd5Base64, out string fpReason2))
                    return fpReason2;
                v2Item.fileSize = pending.fileSize;
                v2Item.fileSha256 = pending.fileSha256;
                v2Item.contentMd5Base64 = pending.contentMd5Base64;
                return null;
            }

            ArtifactUploadService.AttemptOutcome outcome = default;
            yield return ArtifactUploadService.ExecuteUploadAttempt(
                v2Item,
                PersistCheckpoint,
                result => outcome = result,
                validatePayloadBeforePresign: deferredValidationNeeded ? (Func<string>)ValidateLocalPayloadBeforePresign : null);

            if (outcome.Succeeded)
            {
                pending.parentLinkToken = outcome.ParentLinkToken ?? string.Empty;
                pending.parentLinkExpiresAtUtc = outcome.ParentLinkExpiresAtUtc;
                string okRequestId = FeedbackFailureCodes.SafeDiagnosticId(outcome.RequestId);
                UnityEngine.Debug.Log($"[FeedbackUpload] confirmed_v2 submission={FeedbackFailureCodes.SafeDiagnosticId(pending.submissionId)} http={outcome.HttpStatusCode} request={okRequestId}");
                onComplete?.Invoke(new FeedbackUploadAttempt(
                    true,
                    httpStatusCode: outcome.HttpStatusCode,
                    requestId: okRequestId,
                    partialAttachments: outcome.PartialAttachments,
                    receiptId: outcome.ReceiptId));
                yield break;
            }

            string failureCode = string.IsNullOrEmpty(outcome.FailureCode)
                ? FeedbackFailureCodes.Unknown
                : outcome.FailureCode;
            string reason = string.IsNullOrEmpty(outcome.Reason) ? "v2_upload_failed" : outcome.Reason;
            bool? retryableOverride = outcome.TerminalFailure
                ? (bool?)false
                : outcome.ShouldRetryFromPresign
                    ? (bool?)true
                    : null;

            ReportUploadFailure(
                pending.submissionId,
                failureCode,
                reason,
                outcome.HttpStatusCode,
                outcome.RequestId,
                attempt,
                retryableOverride: retryableOverride);

            onComplete?.Invoke(new FeedbackUploadAttempt(
                false,
                failureCode,
                outcome.HttpStatusCode,
                outcome.RequestId,
                reason,
                partialAttachments: false,
                retryableOverride: retryableOverride,
                terminalFailure: outcome.TerminalFailure,
                deliveryUncertain: outcome.DeliveryUncertain));
        }

        /// <summary>
        /// 尝试上传单个待处理项
        /// </summary>
        private static IEnumerator TryUpload(
            PendingUpload pending,
            Action<FeedbackUploadAttempt> onComplete,
            long? recoveryUpdatedAtAnchor = null)
        {
            if (_tryUploadDetailedOverride != null)
            {
                yield return _tryUploadDetailedOverride(pending, onComplete);
                yield break;
            }

            if (_tryUploadOverride != null)
            {
                bool success = false;
                yield return _tryUploadOverride(pending, result => success = result);
                onComplete?.Invoke(new FeedbackUploadAttempt(
                    success,
                    success ? null : FeedbackFailureCodes.Unknown,
                    reason: success ? null : "test_or_legacy_override"));
                yield break;
            }

            if (ShouldUseDirectUploadV2(pending))
            {
                yield return DoUploadV2(pending, onComplete, recoveryUpdatedAtAnchor);
                yield break;
            }

            yield return DoUpload(
                pending.zipPath,
                pending.version,
                onComplete,
                pending.submissionId,
                pending.idempotencyKey,
                pending.retryCount + 1,
                pending.fileSha256,
                ProjectIdentity(pending));
        }

        /// <summary>
        /// 后台补传循环：有待传文件时按退避持续尝试，清空后退出，后续 Enqueue 会重新拉起。
        /// </summary>
        private static IEnumerator BackgroundProcessLoop()
        {
            int retryDelayIndex = 0;

            try
            {
                // Let the caller register its local acceptance before a synchronous read/config failure.
                yield return null;
                while (AnalyticsConfig.IsEffectiveUploadConfigured)
                {
                    if (_pendingUploads == null)
                        LoadQueue();

                    if (!_isProcessing) CleanupExpired();

                    if (_pendingUploads.Count == 0)
                        yield break;

                    if (!EvaluateBackgroundSchedule(out float waitDelay))
                    {
                        if (waitDelay < 0f)
                            yield break;

                        int observedMutationVersion = _queueMutationVersion;
                        yield return WaitForRetryOrQueueMutation(waitDelay, observedMutationVersion);
                        continue;
                    }

                    int countBefore = _pendingUploads.Count;
                    if (!_isProcessing)
                        yield return ProcessPendingUploadsInternal(true);

                    if (_pendingUploads == null)
                        LoadQueue();

                    if (_pendingUploads.Count == 0)
                        yield break;

                    if (!EvaluateBackgroundSchedule(out float postWaitDelay))
                    {
                        if (postWaitDelay < 0f)
                            yield break;

                        int observedMutationVersion = _queueMutationVersion;
                        yield return WaitForRetryOrQueueMutation(postWaitDelay, observedMutationVersion);
                        continue;
                    }

                    bool madeProgress = _pendingUploads.Count < countBefore;
                    if (madeProgress)
                        retryDelayIndex = 0;

                    float delay = GetBackgroundRetryDelaySeconds(retryDelayIndex);
                    float nextBlockedDelay = GetNextBlockedDelaySeconds();
                    if (nextBlockedDelay >= 0f)
                        delay = Math.Min(delay, nextBlockedDelay);
                    retryDelayIndex = Math.Min(retryDelayIndex + 1, BackgroundRetryDelays.Length - 1);
                    int retryMutationVersion = _queueMutationVersion;

                    AnalyticsLog.Log($"[FeedbackQueue] 后台补传仍有 {_pendingUploads.Count} 个待上传文件，{delay:0} 秒后重试");
                    yield return WaitForRetryOrQueueMutation(delay, retryMutationVersion);
                }
            }
            finally
            {
                _backgroundRunning = false;
            }
        }

        private static float GetBackgroundRetryDelaySeconds(int retryDelayIndex)
        {
            int index = Math.Max(0, Math.Min(retryDelayIndex, BackgroundRetryDelays.Length - 1));
            return BackgroundRetryDelays[index];
        }

        private static IEnumerator WaitForRetryOrQueueMutation(float delaySeconds, int observedMutationVersion)
        {
            float remaining = delaySeconds;
            while (remaining > 0f && observedMutationVersion == _queueMutationVersion)
            {
                float slice = Math.Min(1f, remaining);
                yield return new WaitForSecondsRealtime(slice);
                remaining -= slice;
            }
        }

        private static NetworkReachability GetCurrentReachability()
        {
            return _networkReachabilityProvider != null
                ? _networkReachabilityProvider()
                : Application.internetReachability;
        }

        private static bool IsEligibleForQueuePass(PendingUpload item, long now, bool respectBlockedUntil)
        {
            return !respectBlockedUntil || (IsEligibleForAttempt(item, now) && !ShouldDeferForCellular(item, isBackgroundPass: true, GetCurrentReachability()));
        }

        private static long PrepareAttemptStart(PendingUpload pending)
        {
            long preAttemptUpdatedAt = pending.updatedAt;
            pending.allowCellularImmediateAttempt = false;
            SetDeliveryState(pending, FeedbackDeliveryState.Uploading);
            return preAttemptUpdatedAt;
        }

        /// <summary>
        /// Evaluates background upload eligibility and next wait delay in a single atomic pass
        /// using one captured clock timestamp and one captured NetworkReachability snapshot,
        /// preventing cellular-to-Wi-Fi or cooldown-expiry races from permanently exiting the loop.
        /// </summary>
        internal static bool EvaluateBackgroundSchedule(out float waitDelaySeconds)
        {
            waitDelaySeconds = -1f;
            if (_pendingUploads == null || _pendingUploads.Count == 0)
                return false;

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            NetworkReachability reachability = GetCurrentReachability();
            long soonestBlocked = long.MaxValue;
            bool hasCellularDeferred = false;

            foreach (PendingUpload item in _pendingUploads)
            {
                if (item == null ||
                    item.deliveryState == FeedbackDeliveryState.Failed ||
                    item.deliveryState == FeedbackDeliveryState.Stopped)
                {
                    continue;
                }

                if (item.blocked && item.blockedUntil > now)
                {
                    soonestBlocked = Math.Min(soonestBlocked, item.blockedUntil);
                    continue;
                }

                if (ShouldDeferForCellular(item, isBackgroundPass: true, reachability))
                {
                    hasCellularDeferred = true;
                    continue;
                }

                waitDelaySeconds = 0f;
                return true;
            }

            float blockedDelay = soonestBlocked == long.MaxValue ? -1f : Math.Max(0f, soonestBlocked - now);
            float cellularDelay = hasCellularDeferred ? CellularRecheckDelaySeconds : -1f;
            if (blockedDelay < 0f)
                waitDelaySeconds = cellularDelay;
            else if (cellularDelay < 0f)
                waitDelaySeconds = blockedDelay;
            else
                waitDelaySeconds = Math.Min(blockedDelay, cellularDelay);

            return false;
        }

        internal static bool ShouldDeferForCellular(PendingUpload item, bool isBackgroundPass)
        {
            return ShouldDeferForCellular(item, isBackgroundPass, GetCurrentReachability());
        }

        internal static bool ShouldDeferForCellular(PendingUpload item, bool isBackgroundPass, NetworkReachability reachability)
        {
            if (!isBackgroundPass || item == null || item.hasServerReceipt || item.allowCellularImmediateAttempt)
                return false;
            if (AnalyticsConfig.AllowLargeBackgroundUploadsOnCellular)
                return false;

            long maxBytes = AnalyticsConfig.CellularBackgroundUploadMaxBytes;
            if (maxBytes <= 0L)
                return false;

            long fileSize = item.fileSize;
            if (fileSize <= 0L && !string.IsNullOrEmpty(item.zipPath))
            {
                try
                {
                    var info = new FileInfo(item.zipPath);
                    if (info.Exists)
                        fileSize = info.Length;
                }
                catch
                {
                    fileSize = 0L;
                }
            }

            if (fileSize <= maxBytes)
                return false;

            return reachability == NetworkReachability.ReachableViaCarrierDataNetwork;
        }

        private static bool IsEligibleForAttempt(PendingUpload item, long now)
        {
            return item != null && item.deliveryState != FeedbackDeliveryState.Failed &&
                item.deliveryState != FeedbackDeliveryState.Stopped && (!item.blocked || item.blockedUntil <= now);
        }

        private static float GetNextBlockedDelaySeconds()
        {
            if (_pendingUploads == null)
                return -1f;

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            long soonest = long.MaxValue;
            foreach (PendingUpload item in _pendingUploads)
            {
                if (item == null || item.deliveryState == FeedbackDeliveryState.Failed ||
                    item.deliveryState == FeedbackDeliveryState.Stopped || !item.blocked || item.blockedUntil <= now)
                    continue;

                soonest = Math.Min(soonest, item.blockedUntil);
            }

            return soonest == long.MaxValue ? -1f : Math.Max(0f, soonest - now);
        }

        /// <summary>
        /// 清理过期文件
        /// </summary>
        private static void CleanupExpired()
        {
            if (_pendingUploads == null) return;

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            long maxAge = MaxPendingAgeDays * 24 * 60 * 60;

            var expired = _pendingUploads.FindAll(p => !p.hasServerReceipt && now - p.createdAt > maxAge);
            if (expired.Count == 0)
                return;

            var candidate = _pendingUploads.FindAll(p => !expired.Contains(p));
            var previousRecent = new List<PendingUpload>(_recentSubmissions);
            foreach (PendingUpload item in expired)
            {
                PendingUpload record = item.Copy();
                record.deliveryState = FeedbackDeliveryState.Stopped;
                record.updatedAt = now;
                record.nextAttemptAt = 0;
                RememberResult(record);
            }
            if (!TryPersistQueue(candidate))
            {
                _recentSubmissions = previousRecent;
                AnalyticsLog.LogWarning("[FeedbackQueue] 过期队列持久化失败，保留原队列");
                return;
            }

            _pendingUploads = candidate;
            foreach (var item in expired)
            {
                item.deliveryState = FeedbackDeliveryState.Stopped;
                item.nextAttemptAt = 0;
                PublishDeliveryState(item);
                if (ContainsQueuedZipPath(item.zipPath))
                {
                    AnalyticsLog.Log($"[FeedbackQueue] 跳过删除已被新提交占用的过期文件: {Path.GetFileName(item.zipPath)}");
                    continue;
                }
                AnalyticsLog.Log($"[FeedbackQueue] 清理过期文件: {Path.GetFileName(item.zipPath)}");
                DeleteFileBestEffort(item.zipPath);
            }
        }

        private static bool MatchesPendingIdentity(PendingUpload candidate, PendingUpload target)
        {
            if (candidate == null || target == null)
                return false;
            bool candidateHasId = !string.IsNullOrEmpty(candidate.submissionId);
            bool targetHasId = !string.IsNullOrEmpty(target.submissionId);
            if (candidateHasId || targetHasId)
                return string.Equals(candidate.submissionId, target.submissionId, StringComparison.Ordinal);
            return QueuePathsEqual(candidate.zipPath, target.zipPath);
        }

        private static bool TryRemovePersisted(PendingUpload item)
        {
            var candidate = new List<PendingUpload>(_pendingUploads);
            int index = candidate.FindIndex(p => MatchesPendingIdentity(p, item));
            if (index < 0)
                return false;

            candidate.RemoveAt(index);
            if (!TryPersistQueue(candidate))
                return false;

            _pendingUploads = candidate;
            return true;
        }

        private static int PersistFailedAttempt(PendingUpload item, FeedbackUploadAttempt attempt, int attempts = 1)
        {
            if (item == null || _pendingUploads == null)
                return item?.retryCount ?? 0;

            var candidate = ClonePendingUploads(_pendingUploads);
            PendingUpload candidateItem = candidate.Find(p => MatchesPendingIdentity(p, item));
            if (candidateItem == null)
                return item.retryCount;

            candidateItem.retryCount = (int)Math.Min(int.MaxValue, (long)candidateItem.retryCount + attempts);
            candidateItem.allowCellularImmediateAttempt = false;
            candidateItem.lastFailureCode = FeedbackFailureCodes.Normalize(attempt.FailureCode);
            candidateItem.lastFailureReason = FeedbackFailureCodes.SafeDiagnosticId(attempt.Reason);
            candidateItem.lastAttemptAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            candidateItem.blocked = !attempt.Retryable;
            candidateItem.blockedUntil = attempt.Retryable
                ? 0
                : candidateItem.lastAttemptAt + NonRetryableRecheckDelaySeconds;
            // Preserve receipt recovery whenever this attempt had indeterminate delivery
            // (even if a prior attempt ended in non-retryable F102 QueuePersistence with uncertainDelivery=false).
            candidateItem.uncertainDelivery |= attempt.DeliveryUncertain;
            // A later rejection cannot disprove an earlier lost acknowledgement,
            // except when v2 server proves an authoritative terminal conflict (e.g. 409 submission_content_conflict).
            bool rejected = attempt.TerminalFailure ||
                (!candidateItem.uncertainDelivery &&
                 ((attempt.HttpStatusCode >= 400 && attempt.HttpStatusCode <= 499 &&
                   attempt.HttpStatusCode != 409 && !attempt.Retryable) ||
                  attempt.FailureCode == FeedbackFailureCodes.FileRead));
            candidateItem.uncertainDelivery |= attempt.Retryable;
            candidateItem.nextAttemptAt = rejected ? 0 : (attempt.Retryable
                ? candidateItem.lastAttemptAt + (long)GetBackgroundRetryDelaySeconds(Math.Max(0, candidateItem.retryCount - 1))
                : candidateItem.blockedUntil);
            candidateItem.deliveryState = rejected ? FeedbackDeliveryState.Failed :
                (attempt.Retryable || attempt.FailureCode == FeedbackFailureCodes.Certificate
                    ? FeedbackDeliveryState.Retrying : FeedbackDeliveryState.NeedsAction);
            candidateItem.updatedAt = candidateItem.lastAttemptAt;
            bool persisted = TryPersistQueue(candidate);
            _pendingUploads = candidate;
            PublishDeliveryState(candidateItem);
            if (!persisted)
                AnalyticsLog.LogWarning($"[FeedbackQueue] attempt metadata persistence pending code=F102 submission={FeedbackFailureCodes.SafeDiagnosticId(item.submissionId)}");
            return candidateItem.retryCount;
        }

        private static List<PendingUpload> ClonePendingUploads(List<PendingUpload> source)
        {
            var clone = new List<PendingUpload>(source.Count);
            foreach (var item in source)
            {
                clone.Add(item.Copy());
            }

            return clone;
        }
    }
}
