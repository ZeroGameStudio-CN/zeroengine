using System;
using System.Globalization;

namespace ZeroEngine.Clock
{
    /// <summary>Validation shared by Unity and hosts with their own HTTPS transport.</summary>
    public static class UtcHttpDate
    {
        private static readonly TimeSpan MaxRoundTrip = TimeSpan.FromSeconds(5);
        private const long MinUnixMilliseconds = -62135596800000L;
        private const long MaxUnixMilliseconds = 253402300799999L;

        public static bool IsEndpoint(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out Uri uri) && uri.Scheme == Uri.UriSchemeHttps &&
            uri.Host.Length > 0 && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0;

        public static bool TryRead(long status, string date, string age, TimeSpan roundTrip, out DateTime utc)
        {
            utc = default;
            if (status < 200 || status >= 300 || roundTrip < TimeSpan.Zero ||
                roundTrip > MaxRoundTrip || (!string.IsNullOrEmpty(age) && age.Trim() != "0"))
                return false;
            return TrustedUtcClock.TryParseHttpDate(date, out utc);
        }

        /// <summary>For servers contracted to return an uncached 200 response.</summary>
        public static bool TryReadUncached(long status, string date, string age, string cacheControl,
            TimeSpan roundTrip, out DateTime utc)
        {
            utc = default;
            if (status != 200 || string.IsNullOrEmpty(cacheControl)) return false;
            foreach (string directive in cacheControl.Split(','))
                if (string.Equals(directive.Trim(), "no-store", StringComparison.OrdinalIgnoreCase))
                    return TryRead(status, date, age, roundTrip, out utc);
            return false;
        }

        /// <summary>
        /// Applies a single half-RTT compensation to a validated UTC timestamp while enforcing
        /// the clock's round-trip ceiling and valid year range.
        /// </summary>
        public static bool TryCompensateHalfRoundTrip(DateTime utc, TimeSpan roundTrip, out DateTime adjusted)
        {
            adjusted = default;
            if (roundTrip < TimeSpan.Zero || roundTrip > MaxRoundTrip)
                return false;

            DateTime normalized = utc.Kind == DateTimeKind.Local
                ? utc.ToUniversalTime()
                : DateTime.SpecifyKind(utc, DateTimeKind.Utc);
            if (!TrustedUtcClock.IsValidUtc(normalized))
                return false;

            long halfTicks = roundTrip.Ticks / 2;
            if (halfTicks > DateTime.MaxValue.Ticks - normalized.Ticks)
                return false;

            DateTime candidate = DateTime.SpecifyKind(normalized.AddTicks(halfTicks), DateTimeKind.Utc);
            if (!TrustedUtcClock.IsValidUtc(candidate))
                return false;

            adjusted = candidate;
            return true;
        }

        /// <summary>
        /// Parses an invariant integer Unix epoch millisecond timestamp and applies one half-RTT compensation.
        /// Transport callers remain responsible for HTTPS, status code, and cache-policy validation.
        /// </summary>
        public static bool TryReadUnixMilliseconds(string headerValue, TimeSpan roundTrip, out DateTime utc)
        {
            utc = default;
            if (string.IsNullOrWhiteSpace(headerValue) || roundTrip < TimeSpan.Zero || roundTrip > MaxRoundTrip)
                return false;

            if (!long.TryParse(headerValue.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long unixMs))
                return false;

            if (unixMs < MinUnixMilliseconds || unixMs > MaxUnixMilliseconds)
                return false;

            DateTime parsed;
            try
            {
                parsed = DateTimeOffset.FromUnixTimeMilliseconds(unixMs).UtcDateTime;
            }
            catch (ArgumentOutOfRangeException)
            {
                return false;
            }

            return TryCompensateHalfRoundTrip(parsed, roundTrip, out utc);
        }
    }
}
