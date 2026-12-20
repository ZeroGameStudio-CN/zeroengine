using System;

namespace ZeroEngine.Clock
{
    /// <summary>Validation shared by Unity and hosts with their own HTTPS transport.</summary>
    public static class UtcHttpDate
    {
        public static bool IsEndpoint(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out Uri uri) && uri.Scheme == Uri.UriSchemeHttps &&
            uri.Host.Length > 0 && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0;

        public static bool TryRead(long status, string date, string age, TimeSpan roundTrip, out DateTime utc)
        {
            utc = default;
            if (status < 200 || status >= 300 || roundTrip < TimeSpan.Zero ||
                roundTrip > TimeSpan.FromSeconds(5) || (!string.IsNullOrEmpty(age) && age.Trim() != "0"))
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
    }
}
