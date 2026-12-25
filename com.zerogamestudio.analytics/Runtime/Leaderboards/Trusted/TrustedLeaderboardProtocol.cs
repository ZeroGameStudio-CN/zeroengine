using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.Leaderboards.Trusted
{
    public interface ITrustedLeaderboardRunStore
    {
        void Save(LeaderboardRunJournal journal);
    }

    public interface ITrustedLeaderboardAsyncRunStore : ITrustedLeaderboardRunStore
    {
        Task SaveAsync(LeaderboardRunJournal journal);
        Task WaitForPendingWritesAsync();
    }

    public interface ITrustedLeaderboardRunTransport
    {
        Task<LeaderboardRunReceipt> StartAsync(LeaderboardRunStart start, CancellationToken cancellationToken);
        Task<LeaderboardRunReceipt> SendAsync(string runId, string token, LeaderboardRunEvent progress, CancellationToken cancellationToken);
        Task<LeaderboardRunReceipt> StatusAsync(string runId, string token, CancellationToken cancellationToken);
    }

    public interface ITrustedLeaderboardRunBatchTransport
    {
        Task<LeaderboardRunReceipt> SendBatchAsync(string runId, string token, LeaderboardRunBatch batch, CancellationToken cancellationToken);
    }

    /// <summary>
    /// Authoritative C1 origin/business rejection classification for trusted leaderboard endpoints.
    /// Distinguishes genuine leaderboard origin business rejections (via versioned origin header
    /// and strict known protocol error code allowlist) from proxy/CDN HTML challenges or edge errors.
    /// </summary>
    public sealed class TrustedLeaderboardRequestRejected : Exception
    {
        public const string OriginHeaderName = "X-ZGS-Leaderboard-Origin";
        public const string OriginHeaderVersion = "v1";
        public const int MaxErrorBodyChars = 32768;

        public int Status { get; }
        public string Code { get; }

        /// <summary>True when the HTTP layer supplied <c>X-ZGS-Leaderboard-Origin: v1</c>.</summary>
        public bool HasVerifiedOriginHeader { get; }

        /// <summary>
        /// True when the response carries a known leaderboard protocol error code
        /// (and when Content-Type is present, it is <c>application/json</c>).
        /// </summary>
        public bool HasKnownOriginCode { get; }

        public bool IsPayloadTooLarge => Status == 413;

        /// <summary>
        /// Explicit terminal business rejection allowlist: never revokes a run on unknown/edge JSON
        /// (e.g. proxy {"error":"access_denied"}), HTML challenges, 408 timeouts, or 429 rate limits.
        /// </summary>
        public bool IsTerminalBusinessRejection =>
            HasKnownOriginCode && Status >= 400 && Status < 500 && Status != 408 && Status != 429 && IsTerminalCode(Code);

        public bool ShouldStopRetryingFrozenRequest => IsTerminalBusinessRejection || IsPayloadTooLarge;

        public TrustedLeaderboardRequestRejected(
            int status,
            string code = null,
            bool hasVerifiedOriginHeader = false,
            bool? hasKnownOriginCode = null)
            : base("Leaderboard request rejected (" + status + ").")
        {
            Status = status;
            Code = KnownCode(code);
            HasVerifiedOriginHeader = hasVerifiedOriginHeader;
            HasKnownOriginCode = hasKnownOriginCode ?? !string.Equals(Code, "http_rejected", StringComparison.Ordinal);
        }

        public static TrustedLeaderboardRequestRejected FromResponse(
            int status,
            string response,
            string contentType = null,
            string originHeader = null)
        {
            bool verifiedHeader = string.Equals(originHeader?.Trim(), OriginHeaderVersion, StringComparison.Ordinal);
            bool contentTypeAllowsJson = string.IsNullOrWhiteSpace(contentType) || IsJsonContentType(contentType);
            string rawCode = null;
            if (contentTypeAllowsJson && !string.IsNullOrEmpty(response) && response.Length <= MaxErrorBodyChars)
            {
                TrustedLeaderboardJson.TryExtractErrorCode(response, out rawCode);
            }

            string normalized = KnownCode(rawCode);
            bool knownCode = contentTypeAllowsJson && !string.Equals(normalized, "http_rejected", StringComparison.Ordinal);
            return new TrustedLeaderboardRequestRejected(status, normalized, verifiedHeader, knownCode);
        }

        public static bool IsJsonContentType(string contentType)
        {
            if (string.IsNullOrWhiteSpace(contentType))
                return false;
            int semi = contentType.IndexOf(';');
            string mediaType = (semi >= 0 ? contentType.Substring(0, semi) : contentType).Trim();
            return string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsTerminalCode(string code) => code switch
        {
            "board_unavailable" or "unsupported_build" or "unsupported_rules" or "unsupported_content" or
            "seed_unavailable" or "cycle_unavailable" or "invalid_ticket" or "canary_account_required" or
            "idempotency_conflict" or "ticket_reused" or "invalid_receipt" or "run_closed" or "run_expired" or
            "sequence_mismatch" or "progress_invalid" or "clock_invalid" or "room_sequence_invalid" or
            "room_mismatch" or "clear_invalid" or "completion_invalid" or "invalid_field" or "invalid_fields" or
            "invalid_run_id" or "invalid_event" or "json_required" or "invalid_json" or "body_too_large" or
            "unsupported_room_flow" or "board_binding_conflict" => true,
            _ => false
        };

        public static string KnownCode(string code) => code switch
        {
            "ranked_unavailable" or "board_unavailable" or "unsupported_build" or "unsupported_rules" or
            "unsupported_content" or "seed_unavailable" or "cycle_unavailable" or "invalid_ticket" or
            "steam_unavailable" or "canary_account_required" or "rate_limited" or "idempotency_conflict" or
            "ticket_reused" or "invalid_receipt" or "run_closed" or "run_expired" or "sequence_mismatch" or
            "progress_invalid" or "clock_invalid" or "room_sequence_invalid" or "room_mismatch" or
            "clear_invalid" or "completion_invalid" or "ledger_unavailable" or "invalid_field" or
            "invalid_fields" or "invalid_run_id" or "invalid_event" or "json_required" or "invalid_json" or
            "body_too_large" or "unsupported_room_flow" or "board_binding_conflict" => code,
            _ => "http_rejected"
        };
    }

    public sealed class TrustedLeaderboardTransportFailure : Exception
    {
        public string Code { get; }

        public TrustedLeaderboardTransportFailure(bool timedOut)
            : base("Leaderboard service unavailable.")
        {
            Code = timedOut ? "request_timeout" : "network_error";
        }
    }

    public static class TrustedLeaderboardDiagnostics
    {
        // Never include exception messages, response bodies, tickets, tokens or platform IDs in diagnostics.
        public static string FailureCode(Exception error) => error switch
        {
            TrustedLeaderboardRequestRejected rejected => rejected.Code,
            TrustedLeaderboardTransportFailure unavailable => unavailable.Code,
            OperationCanceledException => "request_cancelled",
            System.IO.IOException or UnauthorizedAccessException => "storage_error",
            _ => "client_error"
        };

        public static string Format(
            string stage,
            string reason,
            string runId,
            string board,
            string build,
            string branch,
            int status = 0,
            LeaderboardRunEvent progress = null) =>
            $"[Leaderboard] stage={Clean(stage)} reason={Clean(reason)} status={status} " +
            $"run={((Guid.TryParseExact(runId, "N", out _)) ? runId : "none")} board={Clean(board)} " +
            $"build=\"{Clean(build)}\" branch={Clean(branch == string.Empty ? "public" : branch)}" +
            (progress == null
                ? string.Empty
                : $" event={Clean(progress.kind)} sequence={progress.sequence} roomIndex={progress.roomIndex} room={Clean(progress.room)} role={Clean(progress.roomKind)} battleMs={progress.battleMs}");

        private static string Clean(string value)
        {
            if (string.IsNullOrEmpty(value))
                return "unknown";
            var result = new StringBuilder(Math.Min(value.Length, 128));
            foreach (char c in value)
            {
                if (result.Length == 128)
                    break;
                if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-' or '.' or ' ')
                    result.Append(c);
            }
            return result.Length == 0 ? "unknown" : result.ToString();
        }
    }
}
