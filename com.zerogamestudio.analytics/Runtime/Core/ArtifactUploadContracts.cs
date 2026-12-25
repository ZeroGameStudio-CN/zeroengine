using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace ZGS.Analytics
{
    public static class ArtifactCategories
    {
        public const string Feedback = "feedback";
        public const string CrashDump = "crash_dump";
        public const string Diagnostic = "diagnostic";
        public const string PerfCapture = "perf_capture";
        public const string MultiplayerDesync = "multiplayer_desync";

        public static bool IsValid(string category)
        {
            return category == Feedback ||
                   category == CrashDump ||
                   category == Diagnostic ||
                   category == PerfCapture ||
                   category == MultiplayerDesync;
        }
    }

    public enum ReceiptLookupState
    {
        Confirmed,
        Conflict,
        InFlight,
        DefinitelyNotReceived,
        Indeterminate
    }

    public readonly struct ReceiptLookupResult
    {
        public ReceiptLookupState State { get; }
        public string ReceiptId { get; }
        public bool PartialAttachments { get; }
        public string ParentLinkToken { get; }
        public long ParentLinkExpiresAtUtc { get; }
        public string Reason { get; }

        public ReceiptLookupResult(
            ReceiptLookupState state,
            string receiptId = null,
            bool partialAttachments = false,
            string parentLinkToken = null,
            long parentLinkExpiresAtUtc = 0,
            string reason = null)
        {
            State = state;
            ReceiptId = receiptId ?? string.Empty;
            PartialAttachments = partialAttachments;
            ParentLinkToken = parentLinkToken ?? string.Empty;
            ParentLinkExpiresAtUtc = parentLinkExpiresAtUtc;
            Reason = reason ?? string.Empty;
        }
    }

    [Serializable]
    public sealed class ArtifactUploadItem
    {
        public string submissionId;
        public string idempotencyKey;
        public string category = ArtifactCategories.Feedback;
        public string project;
        public string payloadPath;
        public int slotIndex = -1;
        public string version;
        public string userName;
        public long fileSize;
        public string fileSha256;
        public string contentMd5Base64;
        public string contentType = "application/zip";
        public long createdAtUtc;
        public long updatedAtUtc;
        public long localMaxRetentionUtc;

        // Child-to-parent binding (e.g. crash_dump linked to feedback submission)
        public string parentSubmissionId;
        public string parentLinkToken;
        public long parentLinkExpiresAtUtc;
        public string parentOriginalSha256;

        // Legacy migration support
        public bool isLegacyNoId;
        public int legacyUncertainRetries;

        // Step 1 -> Step 2 -> Step 3 persisted checkpoint
        public string activeAttemptId;
        public string activeCommitToken;
        public string activeBootSessionId;
        public long activeCommitExpiresAtUtc;
        public long activePutExpiresAtUtc;

        // Delivery state & diagnostics
        public FeedbackDeliveryState deliveryState;
        public bool hasServerReceipt;
        public bool uncertainDelivery;
        public bool partialAttachments;
        public bool successNotified;
        public bool blocked;
        public long blockedUntil;
        public long nextAttemptAt;
        public int retryCount;
        public int attemptCount;
        public string lastFailureCode;
        public string lastFailureReason;
        public long lastAttemptAt;

        public ArtifactUploadItem Copy() => (ArtifactUploadItem)MemberwiseClone();
    }

    [Serializable]
    internal sealed class ArtifactPresignResponse
    {
        public string state;
        public string domain;
        public string attempt_id;
        public string staging_key;
        public string put_url;
        public string put_host;
        public string put_path;
        public long put_expires_at;
        public string commit_token;
        public long commit_expires_at;
        public long formal_output_cap_bytes;
        public string receipt_protocol;
        public string receipt_id;
        public string status;
        public string project;
        public string submission_id;
        public string original_sha256;
        public bool partial;
        public string parent_link_token;
        public long parent_link_expires_at;
        public string detail;
    }

    [Serializable]
    internal sealed class ArtifactReceiptResponse
    {
        public int receipt_version;
        public string receipt_protocol;
        public string status;
        public string lookup_state;
        public string domain;
        public string project;
        public string category;
        public string submission_id;
        public string original_sha256;
        public string artifact_sha256;
        public string receipt_id;
        public bool partial;
        public string parent_link_token;
        public long parent_link_expires_at;
        public string url;
        public string detail;
    }

    /// <summary>
    /// Pure, deterministic v13 transport policy helpers (URL/host/header validation,
    /// dynamic timeout budgets, v2->v1 fallback rules, and 5-state receipt parser).
    /// </summary>
    public static class ArtifactTransportPolicy
    {
        public const int PresignTimeoutSeconds = 15;
        public const int CommitTimeoutSeconds = 90;
        public const int ReceiptTimeoutSeconds = 15;
        public const int StallTimeoutSeconds = 45;
        public const int MinTransferBudgetSeconds = 90;
        public const int MaxCosPutBudgetSeconds = 480;
        public const int MaxLegacyPostBudgetSeconds = 300;
        public const long TransferRateFloorBytesPerSec = 128L * 1024L;
        public const long MaxV2ToV1FallbackBytes = 15L * 1024L * 1024L;
        public const long MaxLegacyNoIdBytes = 35L * 1024L * 1024L;
        public const int MaxLegacyUncertainRetries = 2;
        public const long CrashDumpLocalRetentionSeconds = 7L * 24L * 3600L;
        public const long MinReceiptGraceSeconds = 420L; // max(300, ttl) + 120s
        public const long LegacyReceiptGraceSeconds = 360L;
        public const string ExpectedReceiptProtocol = "v2-inflight-aware";

        private static readonly Regex SafeIdRegex = new Regex("^[A-Za-z0-9._-]{8,96}$", RegexOptions.CultureInvariant);
        private static readonly Regex BucketAppIdRegex = new Regex("^[a-z0-9][a-z0-9-]{1,50}-[0-9]{6,20}$", RegexOptions.CultureInvariant);

        private static readonly HashSet<string> NoFallbackErrorCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "upload_budget_circuit_open",
            "category_quota_exceeded",
            "budget_exceeded",
            "upload_maintenance_sanitizing",
            "retire_freeze_active",
            "retire_barrier_active"
        };

        public static int ComputeCosPutTimeoutSeconds(long contentBytes)
        {
            return ComputeBudgetSeconds(contentBytes, MaxCosPutBudgetSeconds);
        }

        public static int ComputeLegacyPostTimeoutSeconds(long contentBytes)
        {
            return ComputeBudgetSeconds(contentBytes, MaxLegacyPostBudgetSeconds);
        }

        private static int ComputeBudgetSeconds(long contentBytes, int maxSeconds)
        {
            long safeBytes = Math.Max(0L, contentBytes);
            long transferSeconds = (safeBytes + TransferRateFloorBytesPerSec - 1L) / TransferRateFloorBytesPerSec;
            long total = MinTransferBudgetSeconds + transferSeconds;
            if (total < MinTransferBudgetSeconds) return MinTransferBudgetSeconds;
            if (total > maxSeconds) return maxSeconds;
            return (int)total;
        }

        public static bool CanFallbackToLegacyV1(
            ArtifactUploadItem item,
            long httpStatusCode,
            string serverErrorDetail)
        {
            if (item == null || item.isLegacyNoId)
                return false;
            if (!string.IsNullOrEmpty(serverErrorDetail) && NoFallbackErrorCodes.Contains(serverErrorDetail.Trim()))
                return false;
            bool fallbackStatus = httpStatusCode == 404 ||
                                  (httpStatusCode == 503 && string.Equals(serverErrorDetail, "direct_upload_disabled", StringComparison.OrdinalIgnoreCase));
            if (!fallbackStatus)
                return false;
            if (!string.Equals(item.category, ArtifactCategories.Feedback, StringComparison.Ordinal))
                return false;
            if (item.fileSize <= 0 || item.fileSize > MaxV2ToV1FallbackBytes)
                return false;
            bool isZip = string.Equals(item.contentType, "application/zip", StringComparison.OrdinalIgnoreCase) ||
                         (!string.IsNullOrEmpty(item.payloadPath) &&
                          item.payloadPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
            return isZip;
        }

        public static bool IsCommit409RetryableMissingStaging(string detail)
        {
            return string.Equals(detail, "staging_object_missing", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsCommit409TerminalConflict(string detail)
        {
            return string.Equals(detail, "submission_content_conflict", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Strictly validates a COS presigned PUT ticket against exact {bucket}-{appid} host,
        /// canonical staging path, and exact signed headers bound to the sealed file.
        /// Never logs the URL or signature.
        /// </summary>
        public static bool TryValidatePresignedPutTarget(
            string putUrl,
            string expectedBucketAppId,
            string expectedDomain,
            string expectedCategory,
            string expectedProject,
            string expectedSubmissionId,
            string expectedAttemptId,
            long expectedFileSize,
            string expectedContentMd5,
            string expectedContentType,
            out string rejectionReason)
        {
            rejectionReason = string.Empty;
            if (string.IsNullOrWhiteSpace(putUrl) || !Uri.TryCreate(putUrl, UriKind.Absolute, out Uri uri))
            {
                rejectionReason = "invalid_presigned_url";
                return false;
            }
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                rejectionReason = "presigned_url_not_https";
                return false;
            }
            if (uri.Port != 443 || !string.IsNullOrEmpty(uri.UserInfo))
            {
                rejectionReason = "presigned_url_invalid_authority";
                return false;
            }
            if (string.IsNullOrWhiteSpace(expectedBucketAppId) || !BucketAppIdRegex.IsMatch(expectedBucketAppId))
            {
                rejectionReason = "expected_bucket_appid_unconfigured";
                return false;
            }
            string host = (uri.Host ?? string.Empty).ToLowerInvariant();
            string expectedHost1 = expectedBucketAppId + ".cos.ap-shanghai.myqcloud.com";
            string expectedHost2 = expectedBucketAppId + ".cos.accelerate.myqcloud.com";
            if (!string.Equals(host, expectedHost1, StringComparison.Ordinal) &&
                !string.Equals(host, expectedHost2, StringComparison.Ordinal))
            {
                rejectionReason = "presigned_host_mismatch";
                return false;
            }
            if (expectedDomain != "prod" && expectedDomain != "canary")
            {
                rejectionReason = "invalid_domain";
                return false;
            }
            if (!ArtifactCategories.IsValid(expectedCategory) ||
                !SafeIdRegex.IsMatch(expectedSubmissionId ?? string.Empty) ||
                !SafeIdRegex.IsMatch(expectedAttemptId ?? string.Empty))
            {
                rejectionReason = "invalid_identity_segment";
                return false;
            }
            string canonicalPath = $"/staging/{expectedDomain}/{expectedCategory}/{expectedProject}/{expectedSubmissionId}/{expectedAttemptId}.bin";
            if (!string.Equals(uri.AbsolutePath, canonicalPath, StringComparison.Ordinal))
            {
                rejectionReason = "presigned_path_mismatch";
                return false;
            }

            // Parse query string and verify q-header-list binds all 4 required headers
            var query = ParseQueryString(uri.Query);
            if (!query.TryGetValue("q-sign-algorithm", out string alg) || alg != "sha1" ||
                !query.TryGetValue("q-signature", out string sig) || sig.Length != 40 ||
                !query.TryGetValue("q-header-list", out string headerListRaw))
            {
                rejectionReason = "presigned_signature_params_invalid";
                return false;
            }
            var signedHeaders = new HashSet<string>(
                headerListRaw.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries),
                StringComparer.OrdinalIgnoreCase);
            if (!signedHeaders.Contains("host") ||
                !signedHeaders.Contains("content-length") ||
                !signedHeaders.Contains("content-md5") ||
                !signedHeaders.Contains("content-type"))
            {
                rejectionReason = "presigned_missing_required_signed_headers";
                return false;
            }
            if (expectedFileSize <= 0 || string.IsNullOrWhiteSpace(expectedContentMd5) || string.IsNullOrWhiteSpace(expectedContentType))
            {
                rejectionReason = "sealed_file_headers_invalid";
                return false;
            }
            return true;
        }

        public static ReceiptLookupResult ParseV2ReceiptResponse(
            string json,
            ArtifactUploadItem item,
            long nowUtcSeconds)
        {
            if (string.IsNullOrWhiteSpace(json) || item == null)
                return new ReceiptLookupResult(ReceiptLookupState.Indeterminate, reason: "empty_response");
            ArtifactReceiptResponse resp;
            try
            {
                resp = UnityEngine.JsonUtility.FromJson<ArtifactReceiptResponse>(json);
            }
            catch (ArgumentException)
            {
                return new ReceiptLookupResult(ReceiptLookupState.Indeterminate, reason: "invalid_json");
            }
            if (resp == null)
                return new ReceiptLookupResult(ReceiptLookupState.Indeterminate, reason: "null_response");

            // Legacy / unversioned protocol can confirm an exact matching receipt,
            // but MUST NEVER return DefinitelyNotReceived (always Indeterminate!).
            bool v2Aware = string.Equals(resp.receipt_protocol, ExpectedReceiptProtocol, StringComparison.Ordinal);
            if (string.Equals(resp.lookup_state, "confirmed", StringComparison.OrdinalIgnoreCase) ||
                (resp.receipt_version == 1 && string.Equals(resp.status, "ok", StringComparison.OrdinalIgnoreCase)))
            {
                if (resp.submission_id == item.submissionId &&
                    string.Equals(resp.original_sha256, item.fileSha256, StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrEmpty(resp.receipt_id))
                {
                    if (!v2Aware && resp.receipt_version == 1)
                    {
                        if (!string.IsNullOrEmpty(resp.project) && !string.IsNullOrEmpty(item.project) &&
                            !string.Equals(resp.project, item.project, StringComparison.Ordinal))
                            return new ReceiptLookupResult(ReceiptLookupState.Indeterminate, reason: "receipt_identity_mismatch");

                        if (AnalyticsConfig.RequireFeedbackReceipt && !item.isLegacyNoId && !string.IsNullOrEmpty(item.submissionId))
                        {
                            if (string.IsNullOrEmpty(item.project) ||
                                !string.Equals(resp.project, item.project, StringComparison.Ordinal))
                                return new ReceiptLookupResult(ReceiptLookupState.Indeterminate, reason: "receipt_identity_mismatch");
                            string expectedReceiptId = FeedbackUploadQueue.ComputeCanonicalReceiptId(item.project, item.submissionId);
                            if (!string.Equals(resp.receipt_id, expectedReceiptId, StringComparison.Ordinal))
                                return new ReceiptLookupResult(ReceiptLookupState.Indeterminate, reason: "receipt_identity_mismatch");
                        }
                    }

                    return new ReceiptLookupResult(
                        ReceiptLookupState.Confirmed,
                        receiptId: resp.receipt_id,
                        partialAttachments: resp.partial,
                        parentLinkToken: resp.parent_link_token,
                        parentLinkExpiresAtUtc: resp.parent_link_expires_at);
                }
                return new ReceiptLookupResult(ReceiptLookupState.Indeterminate, reason: "receipt_identity_mismatch");
            }

            if (!v2Aware)
                return new ReceiptLookupResult(ReceiptLookupState.Indeterminate, reason: "legacy_protocol_unaware");

            if (string.Equals(resp.lookup_state, "conflict", StringComparison.OrdinalIgnoreCase))
                return new ReceiptLookupResult(ReceiptLookupState.Conflict, reason: "submission_content_conflict");

            if (string.Equals(resp.lookup_state, "in_flight", StringComparison.OrdinalIgnoreCase))
                return new ReceiptLookupResult(ReceiptLookupState.InFlight, reason: "server_commit_in_flight");

            if (string.Equals(resp.lookup_state, "definitely_not_received", StringComparison.OrdinalIgnoreCase))
            {
                // Enforce bounded local grace window before accepting DefinitelyNotReceived.
                // Known activeCommitExpiresAtUtc protects first-attempt crashes even while lastAttemptAt == 0;
                // missing expiry falls back to a finite MinReceiptGraceSeconds window anchored at the current attempt.
                if (item.activeCommitExpiresAtUtc > 0)
                {
                    long commitGraceUntil = item.activeCommitExpiresAtUtc + 120L;
                    if (nowUtcSeconds < commitGraceUntil)
                        return new ReceiptLookupResult(ReceiptLookupState.Indeterminate, reason: "within_inflight_grace");
                }
                else
                {
                    long attemptAnchor = item.lastAttemptAt > 0
                        ? item.lastAttemptAt
                        : (!string.IsNullOrEmpty(item.activeCommitToken)
                            ? (item.updatedAtUtc > 0 ? item.updatedAtUtc : item.createdAtUtc)
                            : 0L);
                    if (attemptAnchor > 0 && nowUtcSeconds < attemptAnchor + MinReceiptGraceSeconds)
                        return new ReceiptLookupResult(ReceiptLookupState.Indeterminate, reason: "within_inflight_grace");
                }
                return new ReceiptLookupResult(ReceiptLookupState.DefinitelyNotReceived, reason: "not_received");
            }

            return new ReceiptLookupResult(ReceiptLookupState.Indeterminate, reason: "unknown_state");
        }

        private static Dictionary<string, string> ParseQueryString(string query)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(query))
                return result;
            string trimmed = query[0] == '?' ? query.Substring(1) : query;
            foreach (string pair in trimmed.Split('&'))
            {
                if (string.IsNullOrEmpty(pair)) continue;
                int eq = pair.IndexOf('=');
                if (eq < 0)
                    result[Uri.UnescapeDataString(pair)] = string.Empty;
                else
                    result[Uri.UnescapeDataString(pair.Substring(0, eq))] = Uri.UnescapeDataString(pair.Substring(eq + 1));
            }
            return result;
        }
    }
}
