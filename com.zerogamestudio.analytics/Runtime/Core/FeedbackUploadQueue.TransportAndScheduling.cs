using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;
using ZeroEngine.PlayerRouting;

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
            if (!AnalyticsConfig.IsUploadConfigured)
            {
                const string code = FeedbackFailureCodes.NotConfigured;
                ReportUploadFailure(submissionId, code, "not_configured", attempt: attempt);
                onComplete?.Invoke(new FeedbackUploadAttempt(false, code, reason: "not_configured"));
                yield break;
            }

            string baseUrl = AnalyticsConfig.ServerUrl.TrimEnd('/');
            string uploadUrl = baseUrl + "/upload";
            string fileName = Path.GetFileName(zipPath);
            string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");

            byte[] fileData;
            try
            {
                fileData = File.ReadAllBytes(zipPath);
            }
            catch (Exception e)
            {
                ReportUploadFailure(submissionId, FeedbackFailureCodes.FileRead, e.GetType().Name, attempt: attempt);
                onComplete?.Invoke(new FeedbackUploadAttempt(false, FeedbackFailureCodes.FileRead, reason: e.GetType().Name));
                yield break;
            }

            PlayerRouteReplayPolicy replayPolicy = (!string.IsNullOrEmpty(submissionId) && !string.IsNullOrEmpty(idempotencyKey))
                ? PlayerRouteReplayPolicy.WriteWithSharedIdempotency
                : PlayerRouteReplayPolicy.NonIdempotentOrUnknown;
            var routeTimer = Stopwatch.StartNew();
            TimeSpan totalBudget = TimeSpan.FromSeconds(ArtifactTransportPolicy.ComputeLegacyPostTimeoutSeconds(fileData?.Length ?? 0L));
            string resolvedUploadUrl = AnalyticsRouteAdapter.SelectAndResolveUrl(
                uploadUrl,
                "feedback_upload",
                replayPolicy,
                out PlayerRouteSelection routeSelection);

            for (int routeAttempt = 0; routeAttempt < PlayerRouteSelector.MaxPhysicalAttemptsPerRound; routeAttempt++)
            {
                UnityWebRequest request = null;
                UnityWebRequestAsyncOperation operation = null;
                try
                {
                    request = CreateUploadRequest(
                        resolvedUploadUrl,
                        version,
                        timestamp,
                        fileName,
                        fileData,
                        submissionId,
                        idempotencyKey);
                    int attemptTimeout = Math.Max(5, (int)Math.Ceiling(Math.Max(5d, (totalBudget - routeTimer.Elapsed).TotalSeconds)));
                    request.timeout = attemptTimeout;
                    operation = request.SendWebRequest();
                }
                catch (Exception exception)
                {
                    request?.Dispose();
                    if (AnalyticsRouteAdapter.TryFailover(
                        routeSelection,
                        PlayerRouteOutcome.TransportError(confirmedUnsent: true),
                        totalBudget - routeTimer.Elapsed,
                        out PlayerRouteSelection backupSelection))
                    {
                        routeSelection = backupSelection;
                        resolvedUploadUrl = AnalyticsRouteAdapter.RewriteForSelection(uploadUrl, routeSelection);
                        continue;
                    }
                    ReportUploadFailure(
                        submissionId,
                        FeedbackFailureCodes.Connection,
                        exception.GetType().Name,
                        attempt: attempt);
                }
                if (operation == null)
                {
                    onComplete?.Invoke(new FeedbackUploadAttempt(
                        false,
                        FeedbackFailureCodes.Connection,
                        reason: "request_creation_failed"));
                    yield break;
                }

                using (request)
                {
                    yield return operation;
                    bool success = request.result == UnityWebRequest.Result.Success;
                    bool partial = false;
                    if (success && !string.IsNullOrEmpty(submissionId) && !TryReadUploadAcknowledgement(
                            request.downloadHandler.text,
                            new PendingUpload { submissionId = submissionId, fileSha256 = fileSha256, project = project },
                            out partial))
                    {
                        AnalyticsRouteAdapter.ReportOutcome(routeSelection, PlayerRouteOutcome.Succeeded((int)request.responseCode));
                        ReportUploadFailure(submissionId, FeedbackFailureCodes.ResponseProcessing,
                            "receipt_unverified", httpStatusCode: request.responseCode, attempt: attempt);
                        onComplete?.Invoke(new FeedbackUploadAttempt(false,
                            FeedbackFailureCodes.ResponseProcessing, reason: "receipt_unverified"));
                        yield break;
                    }
                    if (!success)
                    {
                        PlayerRouteOutcome routeOutcome = AnalyticsRouteAdapter.ClassifyRequest(request);
                        if (AnalyticsRouteAdapter.TryFailover(routeSelection, routeOutcome, totalBudget - routeTimer.Elapsed, out PlayerRouteSelection backupSelection))
                        {
                            routeSelection = backupSelection;
                            resolvedUploadUrl = AnalyticsRouteAdapter.RewriteForSelection(uploadUrl, routeSelection);
                            continue;
                        }
                        string failureCode = FeedbackFailureCodes.FromTransport(request.result, request.responseCode, request.error);
                        string requestId = request.GetResponseHeader("X-Request-ID") ?? request.GetResponseHeader("CF-RAY");
                        string reason = FeedbackFailureCodes.TransportReason(request.result, request.responseCode, request.error);
                        ReportUploadFailure(
                            submissionId,
                            failureCode,
                            reason,
                            request.responseCode,
                            requestId,
                            attempt,
                            request.result,
                            FeedbackFailureCodes.TransportCurlErrorCode(request.error));
                        onComplete?.Invoke(new FeedbackUploadAttempt(
                            false,
                            failureCode,
                            request.responseCode,
                            requestId,
                            reason));
                        yield break;
                    }
                    else
                    {
                        AnalyticsRouteAdapter.ReportOutcome(routeSelection, PlayerRouteOutcome.Succeeded((int)request.responseCode));
                        string requestId = FeedbackFailureCodes.SafeDiagnosticId(request.GetResponseHeader("X-Request-ID") ?? request.GetResponseHeader("CF-RAY"));
                        UnityEngine.Debug.Log($"[FeedbackUpload] confirmed submission={FeedbackFailureCodes.SafeDiagnosticId(submissionId)} http={request.responseCode} request={requestId}");
                        onComplete?.Invoke(new FeedbackUploadAttempt(true, httpStatusCode: request.responseCode,
                            requestId: requestId, partialAttachments: partial));
                        yield break;
                    }
                }
            }
        }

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
            request.SetRequestHeader(UploadSecretHeaderName, AnalyticsConfig.UploadSecret);
            if (!string.IsNullOrEmpty(idempotencyKey))
            {
                request.SetRequestHeader(IdempotencyHeaderName, idempotencyKey);
                if (!string.IsNullOrEmpty(submissionId))
                    request.SetRequestHeader(SubmissionIdHeaderName, submissionId);
            }
            request.timeout = ArtifactTransportPolicy.ComputeLegacyPostTimeoutSeconds(fileData?.Length ?? 0L);
            return request;
        }

        /// <summary>
        /// 尝试上传单个待处理项
        /// </summary>
        private static IEnumerator TryUpload(PendingUpload pending, Action<FeedbackUploadAttempt> onComplete)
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
                while (AnalyticsConfig.IsUploadConfigured)
                {
                    if (_pendingUploads == null)
                        LoadQueue();

                    if (!_isProcessing) CleanupExpired();

                    if (_pendingUploads.Count == 0)
                        yield break;

                    if (!HasEligiblePendingUploads())
                    {
                        float blockedDelay = GetNextBlockedDelaySeconds();
                        if (blockedDelay < 0f)
                            yield break;

                        int observedMutationVersion = _queueMutationVersion;
                        yield return WaitForRetryOrQueueMutation(blockedDelay, observedMutationVersion);
                        continue;
                    }

                    int countBefore = _pendingUploads.Count;
                    if (!_isProcessing)
                        yield return ProcessPendingUploadsInternal(true);

                    if (_pendingUploads == null)
                        LoadQueue();

                    if (_pendingUploads.Count == 0)
                        yield break;

                    if (!HasEligiblePendingUploads())
                    {
                        float blockedDelay = GetNextBlockedDelaySeconds();
                        if (blockedDelay < 0f)
                            yield break;

                        int observedMutationVersion = _queueMutationVersion;
                        yield return WaitForRetryOrQueueMutation(blockedDelay, observedMutationVersion);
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

        private static bool HasEligiblePendingUploads()
        {
            if (_pendingUploads == null || _pendingUploads.Count == 0)
                return false;

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach (PendingUpload item in _pendingUploads)
            {
                if (IsEligibleForAttempt(item, now))
                    return true;
            }

            return false;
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
                AnalyticsLog.Log($"[FeedbackQueue] 清理过期文件: {Path.GetFileName(item.zipPath)}");
                DeleteFileBestEffort(item.zipPath);
            }
        }

        private static bool TryRemovePersisted(PendingUpload item)
        {
            var candidate = new List<PendingUpload>(_pendingUploads);
            int index = candidate.FindIndex(p => p.zipPath == item.zipPath);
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
            var candidate = ClonePendingUploads(_pendingUploads);
            PendingUpload candidateItem = candidate.Find(p => p.zipPath == item.zipPath);
            if (candidateItem == null)
                return item.retryCount;

            candidateItem.retryCount = (int)Math.Min(int.MaxValue, (long)candidateItem.retryCount + attempts);
            candidateItem.lastFailureCode = FeedbackFailureCodes.Normalize(attempt.FailureCode);
            candidateItem.lastFailureReason = FeedbackFailureCodes.SafeDiagnosticId(attempt.Reason);
            candidateItem.lastAttemptAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            candidateItem.blocked = !attempt.Retryable;
            candidateItem.blockedUntil = attempt.Retryable
                ? 0
                : candidateItem.lastAttemptAt + NonRetryableRecheckDelaySeconds;
            // A later rejection cannot disprove an earlier lost acknowledgement.
            bool rejected = !candidateItem.uncertainDelivery &&
                ((attempt.HttpStatusCode >= 400 && attempt.HttpStatusCode <= 499 &&
                  attempt.HttpStatusCode != 409 && !attempt.Retryable) ||
                 attempt.FailureCode == FeedbackFailureCodes.FileRead);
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
