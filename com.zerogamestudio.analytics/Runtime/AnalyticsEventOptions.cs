using System;
using System.Security.Cryptography;
using System.Text;

namespace ZGS.Analytics
{
    /// <summary>
    /// Controls the identity, logical occurrence time, and local durability of an event envelope.
    /// </summary>
    public readonly struct AnalyticsEventOptions
    {
        public string EventId { get; }
        public long OccurredAtUnixMs { get; }
        public bool Durable { get; }

        internal long SessionEventSequence { get; }

        public AnalyticsEventOptions(
            string eventId = null,
            long occurredAtUnixMs = 0,
            bool durable = false)
            : this(eventId, occurredAtUnixMs, durable, 0)
        {
        }

        private AnalyticsEventOptions(
            string eventId,
            long occurredAtUnixMs,
            bool durable,
            long sessionEventSequence)
        {
            EventId = eventId;
            OccurredAtUnixMs = occurredAtUnixMs;
            Durable = durable;
            SessionEventSequence = sessionEventSequence;
        }

        internal bool TryFreezeEnvelope(out AnalyticsEventOptions frozen, long? explicitSequenceOverride = null)
        {
            string eventId = EventId;
            if (!string.IsNullOrEmpty(eventId) && !IsValidEventId(eventId))
            {
                frozen = default;
                return false;
            }

            long occurredAtUnixMs = OccurredAtUnixMs > 0
                ? OccurredAtUnixMs
                : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            long sequence = explicitSequenceOverride.HasValue
                ? Math.Max(0L, explicitSequenceOverride.Value)
                : (SessionEventSequence > 0 ? SessionEventSequence : SessionInfo.NextEventSequence());

            frozen = new AnalyticsEventOptions(eventId, occurredAtUnixMs, Durable, sequence);
            return true;
        }

        /// <summary>
        /// Freeze into canonical Events v2 identity `&lt;CANONICAL_APP_ID&gt;:&lt;32-lower-hex&gt;`.
        /// Preserves valid caller v2 IDs verbatim, deterministically hashes valid custom
        /// correlation keys (such as DiagnosticReporter IDs) so retries stay idempotent,
        /// and rejects invalid characters or oversized app IDs.
        /// </summary>
        internal bool TryFreezeV2Envelope(
            string canonicalAppId,
            out AnalyticsEventOptions frozen,
            long? explicitSequenceOverride = null)
        {
            if (!TryNormalizeCanonicalAppId(canonicalAppId, out string appId))
            {
                frozen = default;
                return false;
            }

            if (!TryFreezeEnvelope(out AnalyticsEventOptions baseFrozen, explicitSequenceOverride))
            {
                frozen = default;
                return false;
            }

            string finalEventId;
            if (string.IsNullOrEmpty(baseFrozen.EventId))
            {
                finalEventId = appId + ":" + Guid.NewGuid().ToString("N");
            }
            else if (IsCanonicalV2EventIdForApp(baseFrozen.EventId, appId))
            {
                finalEventId = baseFrozen.EventId;
            }
            else
            {
                // Deterministic cross-restart derivation for valid caller keys (e.g. diag.<guid>.<rev>).
                using var sha = SHA256.Create();
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes("v2-id\0" + appId + "\0" + baseFrozen.EventId));
                string hex32 = BitConverter.ToString(hash, 0, 16).Replace("-", "").ToLowerInvariant();
                finalEventId = appId + ":" + hex32;
            }

            frozen = new AnalyticsEventOptions(
                finalEventId,
                baseFrozen.OccurredAtUnixMs,
                baseFrozen.Durable,
                baseFrozen.SessionEventSequence);
            return true;
        }

        internal static bool TryNormalizeCanonicalAppId(string rawAppId, out string canonical)
        {
            canonical = null;
            if (string.IsNullOrWhiteSpace(rawAppId))
                return false;
            string upper = rawAppId.Trim().ToUpperInvariant();
            if (upper.Length == 0 || upper.Length > 95)
                return false;
            if (!IsUpperAlphaNumeric(upper[0]))
                return false;
            for (int i = 1; i < upper.Length; i++)
            {
                char c = upper[i];
                if (!IsUpperAlphaNumeric(c) && c != '_' && c != '-')
                    return false;
            }
            canonical = upper;
            return true;
        }

        internal static bool IsCanonicalV2EventIdForApp(string eventId, string canonicalAppId)
        {
            if (string.IsNullOrEmpty(eventId) || string.IsNullOrEmpty(canonicalAppId))
                return false;
            if (eventId.Length != canonicalAppId.Length + 33)
                return false;
            if (!eventId.StartsWith(canonicalAppId, StringComparison.Ordinal) || eventId[canonicalAppId.Length] != ':')
                return false;
            for (int i = canonicalAppId.Length + 1; i < eventId.Length; i++)
            {
                char c = eventId[i];
                bool isLowerHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
                if (!isLowerHex)
                    return false;
            }
            return true;
        }

        internal static bool IsValidEventId(string eventId)
        {
            if (string.IsNullOrEmpty(eventId) || eventId.Length > 128)
                return false;

            if (!IsAlphaNumeric(eventId[0]))
                return false;

            for (int i = 1; i < eventId.Length; i++)
            {
                char c = eventId[i];
                if (!IsAlphaNumeric(c) && c != '.' && c != '_' && c != ':' && c != '-')
                    return false;
            }

            return true;
        }

        private static bool IsUpperAlphaNumeric(char c) =>
            (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9');

        private static bool IsAlphaNumeric(char c) =>
            (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');
    }
}
