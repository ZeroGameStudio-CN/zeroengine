using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace ZGS.Analytics
{
    /// <summary>
    /// 反馈上传队列 - 持久化管理未成功上传的 ZIP 文件
    /// </summary>
    public static partial class FeedbackUploadQueue
    {
        private const string QueueKey = "zgs_feedback_queue";
        private const int MaxPendingCount = 10;
        private const int MaxPendingAgeDays = 7;
        private const int MaxRetries = 3;
        private const int QueueSchemaVersion = 1;
        private const long NonRetryableRecheckDelaySeconds = 6 * 60 * 60;
        private const string UploadSecretHeaderName = "X-Upload-Secret";
        private const string IdempotencyHeaderName = "Idempotency-Key";
        private const string SubmissionIdHeaderName = "X-Feedback-Submission-Id";
        private static readonly int[] RetryDelays = { 2, 4, 8 }; // 秒
        private static readonly float[] BackgroundRetryDelays = { 60f, 300f, 900f, 1800f };
        private const float CellularRecheckDelaySeconds = 30f;

        private static List<PendingUpload> _pendingUploads;
        private static bool _queueReadFailed;
        private static bool _isProcessing;
        private static bool _backgroundRunning;
        private static int _queueMutationVersion;
        private static Func<string, bool> _persistQueueOverride;
        private static Action<string> _deleteFileOverride;
        private static Func<PendingUpload, Action<bool>, IEnumerator> _tryUploadOverride;
        private static Func<PendingUpload, Action<FeedbackUploadAttempt>, IEnumerator> _tryUploadDetailedOverride;
        private static Func<NetworkReachability> _networkReachabilityProvider;
        private static string _queueKeyOverride;
        private static string _feedbackDirectoryOverride;

        internal static void SetNetworkReachabilityProviderForTests(Func<NetworkReachability> provider)
        {
            _networkReachabilityProvider = provider;
        }

        private static string QueueStorageKey =>
            string.IsNullOrEmpty(_queueKeyOverride) ? QueueKey : _queueKeyOverride;

        private static string QueueBackupStorageKey => QueueStorageKey + ".backup";

        /// <summary>
        /// 队列项收到可靠的服务器接收回执后触发；本地清理失败不撤销接收成功。
        /// </summary>
        public static event Action<string> QueuedUploadSucceeded;

        /// <summary>
        /// 带提交 ID 的队列项收到可靠的服务器接收回执后触发。
        /// </summary>
        internal static event Action<FeedbackUploadCompletion> QueuedSubmissionSucceeded;

        internal static event Action<FeedbackUploadFailure> QueuedSubmissionFailed;

        /// <summary>
        /// 待上传项
        /// </summary>
        [Serializable]
        public class PendingUpload
        {
            public string submissionId;
            public string idempotencyKey;
            public string zipPath;
            public string version;
            public string userName;
            public long createdAt;
            public int retryCount;
            public long fileSize;
            public string fileSha256;
            public string contentMd5Base64;
            public bool blocked;
            public long blockedUntil;
            public string lastFailureCode;
            public string lastFailureReason;
            public long lastAttemptAt;
            public string project;
            public FeedbackDeliveryState deliveryState;
            public bool hasServerReceipt;
            public bool uncertainDelivery;
            public bool partialAttachments;
            public bool successNotified;
            public long updatedAt;
            public long nextAttemptAt;
            public int attemptCount;
            // COS Upload v2 durable attempt checkpoint (cross-restart recovery)
            public string activeAttemptId;
            public string activeCommitToken;
            public string activeBootSessionId;
            public long activeCommitExpiresAtUtc;
            public long activePutExpiresAtUtc;
            public string parentLinkToken;
            public long parentLinkExpiresAtUtc;
            public string serverReceiptId;
            [NonSerialized] internal bool allowCellularImmediateAttempt;

            internal PendingUpload Copy() => (PendingUpload)MemberwiseClone();
        }

        /// <summary>
        /// 队列包装类（用于 JSON 序列化）
        /// </summary>
        [Serializable]
        private class QueueWrapper
        {
            public List<PendingUpload> items = new();
            public List<PendingUpload> recent = new();
        }

        [Serializable]
        private class QueueEnvelope
        {
            public int schemaVersion;
            public string payload;
            public string checksum;
        }

        /// <summary>
        /// 获取反馈文件存储目录
        /// </summary>
        public static string FeedbackDirectory
        {
            get
            {
                if (AnalyticsBootstrap.IsAutomationIsolated)
                    throw new InvalidOperationException("Feedback storage is unavailable during isolated automation.");
                string dir = _feedbackDirectoryOverride ?? Path.Combine(Application.persistentDataPath, "PendingFeedback");
                if (!Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                return dir;
            }
        }

        /// <summary>
        /// 初始化队列（从 PlayerPrefs 加载）
        /// </summary>
        public static void Initialize()
        {
            if (AnalyticsBootstrap.IsAutomationIsolated) return;
            _isProcessing = false;
            _backgroundRunning = false;
            _queueMutationVersion = 0;
            LoadQueue();
            CleanupExpired();
        }

        /// <summary>
        /// 启动后台补传循环。由包内 Bootstrap/Enqueue 调用，游戏项目无需额外接入。
        /// </summary>
        public static void StartBackgroundProcessing()
        {
            if (_backgroundRunning || !AnalyticsConfig.IsEffectiveUploadConfigured)
                return;

            var runner = CoroutineRunner.Instance;
            if (runner == null)
                return;

            _backgroundRunning = true;
            runner.StartCoroutine(BackgroundProcessLoop());
        }

        /// <summary>
        /// 将上传可靠写入持久队列。
        /// </summary>
        public static bool TryEnqueue(string zipPath, string version, string userName)
        {
            return TryEnqueueCore(string.Empty, string.Empty, zipPath, version, userName);
        }

        /// <summary>
        /// 将带稳定提交 ID 的上传可靠写入持久队列。
        /// </summary>
        public static bool TryEnqueue(
            string submissionId,
            string zipPath,
            string version,
            string userName)
        {
            return TryEnqueueCore(submissionId, submissionId, zipPath, version, userName);
        }

        private static bool TryEnqueueCore(
            string submissionId,
            string idempotencyKey,
            string zipPath,
            string version,
            string userName,
            bool allowCellularImmediateAttempt = true)
        {
            if (AnalyticsBootstrap.IsAutomationIsolated) return false;
            if (_pendingUploads == null)
                LoadQueue();

            if (_queueReadFailed) return false;

            if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            {
                AnalyticsLog.LogWarning("[FeedbackQueue] 入队失败，文件不存在");
                return false;
            }

            string normalizedSubmissionId = submissionId ?? string.Empty;
            PendingUpload existingByPath = _pendingUploads.Find(p => QueuePathsEqual(p.zipPath, zipPath));
            if (existingByPath != null)
            {
                // Idempotent only when the active queued item carries the same submission identity.
                return string.Equals(existingByPath.submissionId ?? string.Empty, normalizedSubmissionId, StringComparison.Ordinal);
            }

            if (!string.IsNullOrEmpty(submissionId) &&
                (_pendingUploads.Exists(p => p.submissionId == submissionId) ||
                 _recentSubmissions.Exists(p => p.submissionId == submissionId)))
                return false; // Existing submissions use RetrySubmission, never another queue item.

            if (!TryComputeFileFingerprint(zipPath, out long fileSize, out string fileSha256, out string contentMd5Base64, out string fingerprintFailure))
            {
                AnalyticsLog.LogWarning($"[FeedbackQueue] 入队失败，文件校验失败: {SafeLogValue(fingerprintFailure)}");
                return false;
            }

            if (string.IsNullOrEmpty(idempotencyKey))
                idempotencyKey = Guid.NewGuid().ToString("N");

            var candidate = new List<PendingUpload>(_pendingUploads);
            if (candidate.Count >= MaxPendingCount)
                return false;

            var pending = new PendingUpload
            {
                submissionId = submissionId ?? string.Empty,
                idempotencyKey = idempotencyKey,
                zipPath = zipPath,
                version = version,
                userName = userName,
                createdAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                retryCount = 0,
                fileSize = fileSize,
                fileSha256 = fileSha256,
                contentMd5Base64 = contentMd5Base64,
                blocked = false,
                blockedUntil = 0,
                lastFailureCode = string.Empty,
                lastFailureReason = string.Empty,
                lastAttemptAt = 0,
                allowCellularImmediateAttempt = allowCellularImmediateAttempt
            };
            pending.project = ProjectIdentity(pending);
            pending.updatedAt = pending.createdAt;

            candidate.Add(pending);
            if (!TryPersistQueue(candidate))
            {
                AnalyticsLog.LogWarning($"[FeedbackQueue] 入队持久化失败: {Path.GetFileName(zipPath)}");
                return false;
            }

            _pendingUploads = candidate;
            _queueMutationVersion++;

            AnalyticsLog.Log($"[FeedbackQueue] 已加入队列: {Path.GetFileName(zipPath)}");
            StartBackgroundProcessing();
            return true;
        }

        /// <summary>
        /// 将失败的上传加入队列。保留旧 API 以兼容现有调用方。
        /// </summary>
        public static void Enqueue(string zipPath, string version, string userName)
        {
            TryEnqueue(zipPath, version, userName);
        }

        /// <summary>
        /// 处理所有待上传的文件（启动时调用）
        /// </summary>
        public static IEnumerator ProcessPendingUploads()
        {
            return ProcessPendingUploadsInternal(false);
        }

        private static IEnumerator ProcessPendingUploadsInternal(bool respectBlockedUntil)
        {
            if (AnalyticsBootstrap.IsAutomationIsolated) yield break;
            if (_isProcessing) yield break;
            if (_pendingUploads == null) LoadQueue();
            if (_pendingUploads.Count == 0) yield break;

            CleanupExpired();

            _isProcessing = true;

            try
            {
                AnalyticsLog.Log($"[FeedbackQueue] 开始处理 {_pendingUploads.Count} 个待上传文件");
                var processedPaths = new HashSet<string>(QueuePathComparer);

                while (true)
                {
                    long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    PendingUpload pending = _pendingUploads.Find(item =>
                        !processedPaths.Contains(NormalizeQueuePath(item.zipPath)) &&
                        IsEligibleForQueuePass(item, now, respectBlockedUntil));
                    if (pending == null)
                        break;

                    processedPaths.Add(NormalizeQueuePath(pending.zipPath));

                    if (pending.hasServerReceipt)
                    {
                        CompleteReceived(pending, pending.partialAttachments);
                        continue;
                    }
                    bool hasResumableV2Ticket = _tryUploadOverride == null &&
                        _tryUploadDetailedOverride == null &&
                        ShouldUseDirectUploadV2(pending) &&
                        !string.IsNullOrEmpty(pending.activeCommitToken);

                    if (!hasResumableV2Ticket &&
                        (string.IsNullOrEmpty(pending.fileSha256) || string.IsNullOrEmpty(pending.contentMd5Base64)) &&
                        File.Exists(pending.zipPath) &&
                        TryComputeFileFingerprint(pending.zipPath, out long upgradedSize, out string upgradedHash, out string upgradedMd5, out _))
                    {
                        if (pending.fileSize <= 0) pending.fileSize = upgradedSize;
                        if (string.IsNullOrEmpty(pending.fileSha256)) pending.fileSha256 = upgradedHash;
                        if (string.IsNullOrEmpty(pending.contentMd5Base64)) pending.contentMd5Base64 = upgradedMd5;
                        pending.project = ProjectIdentity(pending);
                    }

                    if ((pending.retryCount > 0 || pending.uncertainDelivery) &&
                        _tryUploadOverride == null && _tryUploadDetailedOverride == null &&
                        !hasResumableV2Ticket)
                    {
                        bool received = false;
                        bool partial = false;
                        yield return QueryReceipt(pending, (confirmed, incomplete) =>
                        {
                            received = confirmed;
                            partial = incomplete;
                        });
                        if (received)
                        {
                            CompleteReceived(pending, partial);
                            continue;
                        }
                    }

                    // For v2 items with a persisted commit_token, defer local ZIP existence/integrity
                    // validation until AFTER server receipt/commit recovery in ArtifactUploadService so
                    // an already-committed submission still confirms cleanly even if the local file vanished.
                    if (!hasResumableV2Ticket)
                    {
                        if (!File.Exists(pending.zipPath))
                        {
                            ReportUploadFailure(
                                pending.submissionId,
                                FeedbackFailureCodes.FileRead,
                                "file_missing",
                                attempt: pending.retryCount + 1);
                            PersistFailedAttempt(pending, new FeedbackUploadAttempt(false,
                                FeedbackFailureCodes.FileRead, reason: "file_missing"));
                            continue;
                        }

                        if (!TryValidatePendingFile(pending, out string validationReason))
                        {
                            ReportUploadFailure(
                                pending.submissionId,
                                FeedbackFailureCodes.FileRead,
                                validationReason,
                                attempt: pending.retryCount + 1);
                            PersistFailedAttempt(
                                pending,
                                new FeedbackUploadAttempt(
                                    false,
                                    FeedbackFailureCodes.FileRead,
                                    reason: validationReason));
                            continue;
                        }
                    }

                    FeedbackUploadAttempt attempt = new FeedbackUploadAttempt(false, FeedbackFailureCodes.Unknown);
                    bool previouslyUncertain = pending.uncertainDelivery;
                    pending.uncertainDelivery = true;
                    pending.attemptCount++;
                    if (!TryPersistQueue(_pendingUploads))
                    {
                        pending.attemptCount--;
                        pending.uncertainDelivery = previouslyUncertain;
                        pending.lastFailureCode = FeedbackFailureCodes.QueuePersistence;
                        pending.lastFailureReason = "attempt_checkpoint_failed";
                        pending.blocked = true;
                        pending.blockedUntil = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + NonRetryableRecheckDelaySeconds;
                        pending.nextAttemptAt = pending.blockedUntil;
                        SetDeliveryState(pending, FeedbackDeliveryState.NeedsAction);
                        ReportUploadFailure(pending.submissionId, FeedbackFailureCodes.QueuePersistence,
                            "attempt_checkpoint_failed", attempt: pending.retryCount + 1);
                        continue;
                    }
                    long preAttemptUpdatedAt = PrepareAttemptStart(pending);
                    yield return TryUpload(pending, result => attempt = result, preAttemptUpdatedAt);

                    if (attempt.Succeeded)
                    {
                        CompleteReceived(pending, attempt.PartialAttachments, attempt.ReceiptId);
                    }
                    else
                    {
                        pending.uncertainDelivery = previouslyUncertain;
                        int retryCount = PersistFailedAttempt(pending, attempt);
                        AnalyticsLog.LogWarning(
                            $"[FeedbackQueue] 上传失败 code={attempt.FailureCode} retryable={attempt.Retryable} 重试次数: {retryCount}");
                    }
                }
            }
            finally
            {
                _isProcessing = false;
            }
        }

        /// <summary>
        /// 带重试的上传（供 ZipAttachmentUploader 调用）
        /// </summary>
        public static IEnumerator UploadWithRetry(string zipPath, string version, string userName, Action<bool> onComplete)
        {
            if (AnalyticsBootstrap.IsAutomationIsolated)
            {
                onComplete?.Invoke(false);
                yield break;
            }
            string idempotencyKey = Guid.NewGuid().ToString("N");
            FeedbackUploadAttempt lastAttempt = new FeedbackUploadAttempt(false, FeedbackFailureCodes.Unknown);
            int attemptsMade = 0;

            for (int i = 0; i <= MaxRetries; i++)
            {
                if (i > 0)
                {
                    int delay = RetryDelays[Math.Min(i - 1, RetryDelays.Length - 1)];
                    AnalyticsLog.Log($"[FeedbackQueue] 第 {i} 次重试，等待 {delay} 秒...");
                    yield return new WaitForSecondsRealtime(delay);
                }

                attemptsMade++;
                yield return TryUpload(new PendingUpload
                {
                    zipPath = zipPath,
                    version = version,
                    idempotencyKey = idempotencyKey,
                    retryCount = i
                }, result => lastAttempt = result);

                if (lastAttempt.Succeeded)
                {
                    AnalyticsLog.Log($"[FeedbackQueue] 上传成功: {Path.GetFileName(zipPath)}");
                    onComplete?.Invoke(true);
                    yield break;
                }

                if (!lastAttempt.Retryable)
                    break;
            }

            AnalyticsLog.LogWarning($"[FeedbackQueue] 上传尝试 {attemptsMade} 次后失败，加入离线队列");
            if (TryEnqueueCore(string.Empty, idempotencyKey, zipPath, version, userName, allowCellularImmediateAttempt: false))
            {
                PendingUpload queued = _pendingUploads?.Find(item =>
                    string.IsNullOrEmpty(item.submissionId) && QueuePathsEqual(item.zipPath, zipPath));
                if (queued != null)
                    PersistFailedAttempt(queued, lastAttempt, attemptsMade);
            }
            onComplete?.Invoke(false);
        }
    }
}
