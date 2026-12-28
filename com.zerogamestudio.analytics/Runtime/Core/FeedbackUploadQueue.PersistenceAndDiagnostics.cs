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
    public static partial class FeedbackUploadQueue
    {
        private static bool TryValidatePendingFile(PendingUpload pending, out string reason)
        {
            reason = string.Empty;
            if (!TryComputeFileFingerprint(pending.zipPath, out long fileSize, out string fileSha256, out reason))
                return false;

            if (pending.fileSize > 0 && pending.fileSize != fileSize)
            {
                reason = "file_size_changed";
                return false;
            }

            if (!string.IsNullOrEmpty(pending.fileSha256) &&
                !string.Equals(pending.fileSha256, fileSha256, StringComparison.OrdinalIgnoreCase))
            {
                reason = "file_checksum_changed";
                return false;
            }

            return true;
        }

        private static bool TryComputeFileFingerprint(
            string path,
            out long fileSize,
            out string fileSha256,
            out string reason)
        {
            return TryComputeFileFingerprint(path, out fileSize, out fileSha256, out _, out reason);
        }

        private static bool TryComputeFileFingerprint(
            string path,
            out long fileSize,
            out string fileSha256,
            out string contentMd5Base64,
            out string reason)
        {
            fileSize = 0;
            fileSha256 = string.Empty;
            contentMd5Base64 = string.Empty;
            reason = string.Empty;

            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var sha = SHA256.Create())
                using (var md5 = MD5.Create())
                {
                    fileSize = stream.Length;
                    if (fileSize <= 0)
                    {
                        reason = "file_empty";
                        return false;
                    }

                    byte[] buffer = new byte[65536];
                    int read;
                    while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        sha.TransformBlock(buffer, 0, read, null, 0);
                        md5.TransformBlock(buffer, 0, read, null, 0);
                    }
                    sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                    md5.TransformFinalBlock(Array.Empty<byte>(), 0, 0);

                    fileSha256 = ToLowerHex(sha.Hash);
                    contentMd5Base64 = Convert.ToBase64String(md5.Hash);
                }

                return true;
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                reason = exception.GetType().Name;
                return false;
            }
        }

        private static string ToLowerHex(byte[] bytes)
        {
            var builder = new StringBuilder(bytes.Length * 2);
            foreach (byte value in bytes)
                builder.Append(value.ToString("x2"));
            return builder.ToString();
        }

        private static string SafeLogValue(string value)
        {
            return FeedbackFailureCodes.SafeDiagnosticId(value) ?? string.Empty;
        }

        private static void DeleteFileBestEffort(string zipPath)
        {
            try
            {
                if (_deleteFileOverride != null)
                {
                    _deleteFileOverride(zipPath);
                    return;
                }

                if (File.Exists(zipPath))
                    File.Delete(zipPath);
            }
            catch (Exception e)
            {
                AnalyticsLog.LogWarning($"[FeedbackQueue] 删除文件失败: {e.GetType().Name}");
            }
        }

        private static void NotifyQueuedUploadSucceeded(string zipPath)
        {
            Action<string> handlers = QueuedUploadSucceeded;
            if (handlers == null)
                return;

            foreach (Action<string> handler in handlers.GetInvocationList())
            {
                try
                {
                    handler(zipPath);
                }
                catch (Exception e)
                {
                    AnalyticsLog.LogWarning($"[FeedbackQueue] 上传成功回调失败: {e.GetType().Name}");
                }
            }
        }

        private static void NotifyQueuedSubmissionSucceeded(string submissionId, string receiptId = null)
        {
            if (string.IsNullOrEmpty(submissionId))
                return;

            Action<FeedbackUploadCompletion> handlers = QueuedSubmissionSucceeded;
            if (handlers == null)
                return;

            var completion = new FeedbackUploadCompletion(submissionId, receiptId);
            foreach (Action<FeedbackUploadCompletion> handler in handlers.GetInvocationList())
            {
                try
                {
                    handler(completion);
                }
                catch (Exception e)
                {
                    AnalyticsLog.LogWarning($"[FeedbackQueue] 提交成功回调失败: {e.GetType().Name}");
                }
            }
        }

        internal static void ReportUploadFailure(
            string submissionId,
            string code,
            string reason,
            long httpStatusCode = 0,
            string requestId = null,
            int attempt = 0,
            UnityWebRequest.Result? transportResult = null,
            int curlErrorCode = 0,
            bool? retryableOverride = null)
        {
            var failure = new FeedbackUploadFailure(
                submissionId,
                code,
                httpStatusCode,
                requestId,
                reason,
                attempt,
                retryableOverride);
            // Always available in release Players; never log URLs, credentials, paths, bodies or player input.
            var diagnostics = FeedbackFailureCodes.FailureEnvironment(transportResult, curlErrorCode);
            Debug.LogWarning($"[FeedbackUpload] failed code={failure.FailureCode} retryable={failure.Retryable} submission={FeedbackFailureCodes.SafeDiagnosticId(submissionId)} http={failure.HttpStatusCode} request={failure.RequestId} reason={failure.Reason} attempt={failure.Attempt} diagnostic_schema={diagnostics["diagnostic_schema"]} observed_utc={diagnostics["observed_utc"]} transport_result={diagnostics["transport_result"]} curl_error={diagnostics["curl_error"]} unity_version={diagnostics["unity_version"]} app_version={diagnostics["app_version"]} platform={diagnostics["platform"]} os_version={diagnostics["os_version"]}");
            LogFailureDiagnostic(failure, diagnostics);
            if (string.IsNullOrEmpty(submissionId))
                return;
            Action<FeedbackUploadFailure> handlers = QueuedSubmissionFailed;
            if (handlers == null)
                return;
            foreach (Action<FeedbackUploadFailure> handler in handlers.GetInvocationList())
            {
                try { handler(failure); }
                catch (Exception exception)
                {
                    Debug.LogWarning($"[FeedbackUpload] failure_callback_failed code={failure.FailureCode} submission={FeedbackFailureCodes.SafeDiagnosticId(submissionId)} reason={exception.GetType().Name}");
                }
            }
        }

        private static void LogFailureDiagnostic(FeedbackUploadFailure failure, Dictionary<string, object> diagnostics)
        {
            if (string.IsNullOrEmpty(failure.SubmissionId))
                return;

            var properties = new Dictionary<string, object>
            {
                ["submission_id"] = failure.SubmissionId,
                ["failure_code"] = failure.FailureCode,
                ["retryable"] = failure.Retryable,
                ["attempt"] = failure.Attempt,
                ["reason"] = failure.Reason
            };
            foreach (var diagnostic in diagnostics)
                properties[diagnostic.Key] = diagnostic.Value;

            if (failure.HttpStatusCode > 0)
                properties["http_status"] = failure.HttpStatusCode;
            if (!string.IsNullOrEmpty(failure.RequestId))
                properties["request_id"] = failure.RequestId;

            bool accepted = AnalyticsService.TryLogEvent(
                "feedback_upload_failure",
                properties,
                new AnalyticsEventOptions(
                    "feedback.upload.failure." + failure.SubmissionId + "." + failure.Attempt,
                    0,
                    true));
            if (!accepted)
            {
                AnalyticsLog.LogWarning(
                    $"[FeedbackUpload] failure diagnostic not accepted code={failure.FailureCode} submission={FeedbackFailureCodes.SafeDiagnosticId(failure.SubmissionId)}");
            }
        }

        /// <summary>
        /// 从 PlayerPrefs 加载队列
        /// </summary>
        private static void LoadQueue()
        {
            _pendingUploads = new List<PendingUpload>();
            _recentSubmissions = new List<PendingUpload>();
            _queueReadFailed = false;

            string json = PlayerPrefs.GetString(QueueStorageKey, "");
            if (TryDeserializeQueue(json, out List<PendingUpload> items, out bool legacy))
            {
                _pendingUploads = items;
                bool unlockedLegacyLock = false;
                foreach (PendingUpload item in items)
                {
                    if (item.updatedAt == 0 && item.retryCount > 0) item.uncertainDelivery = true;
                    if (TryUnlockLegacyTransientTlsLock(item)) unlockedLegacyLock = true;
                }
                _recentSubmissions = ReadRecentSubmissions(json);
                if (legacy || unlockedLegacyLock)
                    TryPersistQueue(_pendingUploads);
                return;
            }

            string backup = PlayerPrefs.GetString(QueueBackupStorageKey, "");
            if (TryDeserializeQueue(backup, out items, out _))
            {
                _pendingUploads = items;
                foreach (PendingUpload item in items)
                {
                    if (item.updatedAt == 0 && item.retryCount > 0) item.uncertainDelivery = true;
                    TryUnlockLegacyTransientTlsLock(item);
                }
                _recentSubmissions = ReadRecentSubmissions(backup);
                AnalyticsLog.LogWarning("[FeedbackQueue] 主队列校验失败，已恢复备份队列");
                return;
            }

            if (!string.IsNullOrEmpty(json) || !string.IsNullOrEmpty(backup))
            {
                _queueReadFailed = true;
                AnalyticsLog.LogWarning("[FeedbackQueue] 主队列和备份队列均无法通过校验，保留原始数据供诊断");
            }
        }

        /// <summary>
        /// 保存队列到 PlayerPrefs
        /// </summary>
        private static bool TryPersistQueue(List<PendingUpload> items)
        {
            string payload;
            string json;
            try
            {
                var wrapper = new QueueWrapper { items = items, recent = _recentSubmissions };
                payload = JsonUtility.ToJson(wrapper);
                json = JsonUtility.ToJson(new QueueEnvelope
                {
                    schemaVersion = QueueSchemaVersion,
                    payload = payload,
                    checksum = ComputeChecksum(payload)
                });
            }
            catch (Exception e)
            {
                AnalyticsLog.LogWarning($"[FeedbackQueue] 序列化队列失败: {e.GetType().Name}");
                return false;
            }

            if (_persistQueueOverride != null)
            {
                try
                {
                    return _persistQueueOverride(json);
                }
                catch (Exception e)
                {
                    AnalyticsLog.LogWarning($"[FeedbackQueue] 保存队列失败: {e.GetType().Name}");
                    return false;
                }
            }

            string storageKey = QueueStorageKey;
            bool hadOriginal = PlayerPrefs.HasKey(storageKey);
            string originalJson = PlayerPrefs.GetString(storageKey, string.Empty);
            bool hadBackup = PlayerPrefs.HasKey(QueueBackupStorageKey);
            string originalBackup = PlayerPrefs.GetString(QueueBackupStorageKey, string.Empty);

            try
            {
                PlayerPrefs.SetString(storageKey, json);
                PlayerPrefs.Save();

                string persisted = PlayerPrefs.GetString(storageKey, string.Empty);
                if (!string.Equals(persisted, json, StringComparison.Ordinal) ||
                    !TryDeserializeQueue(persisted, out _, out _))
                    throw new IOException("queue_readback_mismatch");

                PlayerPrefs.SetString(QueueBackupStorageKey, json);
                PlayerPrefs.Save();
                string persistedBackup = PlayerPrefs.GetString(QueueBackupStorageKey, string.Empty);
                if (!string.Equals(persistedBackup, json, StringComparison.Ordinal) ||
                    !TryDeserializeQueue(persistedBackup, out _, out _))
                    throw new IOException("queue_backup_readback_mismatch");

                return true;
            }
            catch (Exception e)
            {
                try
                {
                    if (hadOriginal)
                        PlayerPrefs.SetString(storageKey, originalJson);
                    else
                        PlayerPrefs.DeleteKey(storageKey);
                    if (hadBackup)
                        PlayerPrefs.SetString(QueueBackupStorageKey, originalBackup);
                    else
                        PlayerPrefs.DeleteKey(QueueBackupStorageKey);
                    PlayerPrefs.Save();
                }
                catch
                {
                    // Keep the original persistence error as the actionable diagnostic.
                }

                AnalyticsLog.LogWarning($"[FeedbackQueue] 保存队列失败: {e.GetType().Name}");
                return false;
            }
        }

        private static bool TryDeserializeQueue(
            string json,
            out List<PendingUpload> items,
            out bool legacy)
        {
            items = null;
            legacy = false;
            if (string.IsNullOrEmpty(json))
                return false;

            try
            {
                QueueEnvelope envelope = JsonUtility.FromJson<QueueEnvelope>(json);
                if (envelope != null && !string.IsNullOrEmpty(envelope.payload))
                {
                    if (envelope.schemaVersion != QueueSchemaVersion ||
                        !string.Equals(envelope.checksum, ComputeChecksum(envelope.payload), StringComparison.OrdinalIgnoreCase))
                        return false;

                    QueueWrapper wrapped = JsonUtility.FromJson<QueueWrapper>(envelope.payload);
                    if (wrapped?.items == null)
                        return false;

                    items = wrapped.items;
                    return true;
                }

                QueueWrapper legacyWrapper = JsonUtility.FromJson<QueueWrapper>(json);
                if (legacyWrapper?.items == null)
                    return false;

                items = legacyWrapper.items;
                legacy = true;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool TryUnlockLegacyTransientTlsLock(PendingUpload item)
        {
            if (item == null || !item.blocked) return false;
            if (!string.Equals(item.lastFailureCode, FeedbackFailureCodes.Certificate, StringComparison.Ordinal))
                return false;
            if (!string.Equals(item.lastFailureReason, "tls_handshake_failed", StringComparison.Ordinal) &&
                !string.Equals(item.lastFailureReason, "certificate_tls", StringComparison.Ordinal))
                return false;
            item.blocked = false;
            item.blockedUntil = 0;
            item.nextAttemptAt = 0;
            item.lastFailureCode = FeedbackFailureCodes.TransientTlsHandshake;
            if (item.deliveryState == FeedbackDeliveryState.NeedsAction)
                item.deliveryState = FeedbackDeliveryState.Retrying;
            return true;
        }

        private static readonly StringComparer QueuePathComparer =
            Path.DirectorySeparatorChar == '\\' ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        private static readonly StringComparison QueuePathComparison =
            Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        internal static string NormalizeQueuePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return string.Empty;
            try
            {
                return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch (Exception)
            {
                return path.Trim();
            }
        }

        internal static bool QueuePathsEqual(string left, string right)
        {
            string normLeft = NormalizeQueuePath(left);
            string normRight = NormalizeQueuePath(right);
            return !string.IsNullOrEmpty(normLeft) && string.Equals(normLeft, normRight, QueuePathComparison);
        }

        internal static bool ContainsQueuedZipPath(string zipPath)
        {
            if (AnalyticsBootstrap.IsAutomationIsolated || string.IsNullOrWhiteSpace(zipPath))
                return false;
            if (_pendingUploads == null)
                LoadQueue();
            return _pendingUploads != null && _pendingUploads.Exists(p => QueuePathsEqual(p.zipPath, zipPath));
        }

        internal static string ComputeCanonicalReceiptId(string project, string submissionId)
        {
            return ComputeChecksum(
                "feedback-submission-v1\0" + (project ?? string.Empty) + "\0" + (submissionId ?? string.Empty));
        }

        private static string ComputeChecksum(string value)
        {
            using (var sha = SHA256.Create())
                return ToLowerHex(sha.ComputeHash(Encoding.UTF8.GetBytes(value ?? string.Empty)));
        }

        /// <summary>
        /// 获取待上传数量
        /// </summary>
        public static int PendingCount
        {
            get
            {
                if (AnalyticsBootstrap.IsAutomationIsolated) return 0;
                if (_pendingUploads == null) LoadQueue();
                return _pendingUploads.Count;
            }
        }

        /// <summary>
        /// 清空队列（调试用）
        /// </summary>
        public static void ClearQueue()
        {
            if (AnalyticsBootstrap.IsAutomationIsolated) return;
            if (_pendingUploads == null) LoadQueue();

            foreach (var item in _pendingUploads)
            {
                try
                {
                    if (File.Exists(item.zipPath))
                        File.Delete(item.zipPath);
                }
                catch { }
            }

            _pendingUploads.Clear();
            _recentSubmissions.Clear();
            _queueReadFailed = false;
            PlayerPrefs.DeleteKey(QueueStorageKey);
            PlayerPrefs.DeleteKey(QueueBackupStorageKey);
            PlayerPrefs.Save();
            _queueMutationVersion++;
            AnalyticsLog.Log("[FeedbackQueue] 队列已清空");
        }
    }
}
