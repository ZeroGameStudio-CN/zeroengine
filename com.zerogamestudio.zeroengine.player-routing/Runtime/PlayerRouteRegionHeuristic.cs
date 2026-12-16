using System;
using System.Globalization;

namespace ZeroEngine.PlayerRouting
{
    /// <summary>
    /// Pure-C# deterministic region heuristic for initial preferred lane selection.
    /// Zero startup probes, zero GeoIP network calls, zero cross-restart LKG persistence.
    /// Priority:
    /// 1. Explicit channel/package override (ForceDirect / ForceEdge).
    /// 2. Reliable 2-letter ISO region code (CN -> Direct, any other known region -> Edge).
    /// 3. Weak fallback hint when region is unknown/invariant (e.g. "IV" on IL2CPP/Linux):
    ///    Simplified Chinese UI language + UTC+8 local offset -> Direct; otherwise Edge.
    /// </summary>
    public static class PlayerRouteRegionHeuristic
    {
        private static readonly TimeSpan UtcPlus8 = TimeSpan.FromHours(8);

        public static PlayerRouteLane ResolvePreferredLane(
            PlayerRouteRegionMode mode = PlayerRouteRegionMode.Auto,
            Func<string> regionIsoCodeProvider = null,
            Func<string> languageTagProvider = null,
            Func<TimeSpan?> utcOffsetProvider = null)
        {
            if (mode == PlayerRouteRegionMode.ForceDirect)
            {
                return PlayerRouteLane.Direct;
            }

            if (mode == PlayerRouteRegionMode.ForceEdge)
            {
                return PlayerRouteLane.Edge;
            }

            string isoCode = ReadRegionCodeSafe(regionIsoCodeProvider);
            if (IsReliableTwoLetterRegionCode(isoCode))
            {
                return string.Equals(isoCode.Trim(), "CN", StringComparison.OrdinalIgnoreCase)
                    ? PlayerRouteLane.Direct
                    : PlayerRouteLane.Edge;
            }

            if (languageTagProvider != null && utcOffsetProvider != null)
            {
                string languageTag = ReadSafe(languageTagProvider);
                TimeSpan? utcOffset = ReadUtcOffsetSafe(utcOffsetProvider);
                if (IsSimplifiedChineseLanguageTag(languageTag) && utcOffset.HasValue && utcOffset.Value == UtcPlus8)
                {
                    return PlayerRouteLane.Direct;
                }
            }

            return PlayerRouteLane.Edge;
        }

        public static bool IsReliableTwoLetterRegionCode(string isoCode)
        {
            if (string.IsNullOrWhiteSpace(isoCode))
            {
                return false;
            }

            string trimmed = isoCode.Trim();
            if (trimmed.Length != 2)
            {
                return false;
            }

            if (!IsAsciiLetter(trimmed[0]) || !IsAsciiLetter(trimmed[1]))
            {
                return false;
            }

            // "IV" is .NET/IL2CPP's InvariantCulture / uninitialized region fallback.
            if (string.Equals(trimmed, "IV", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return true;
        }

        public static bool IsSimplifiedChineseLanguageTag(string languageTag)
        {
            if (string.IsNullOrWhiteSpace(languageTag))
            {
                return false;
            }

            string normalized = languageTag.Trim().Replace('_', '-');
            if (string.Equals(normalized, "ChineseSimplified", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (string.Equals(normalized, "ChineseTraditional", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (normalized.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalized, "zh-TW", StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalized, "zh-HK", StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalized, "zh-MO", StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalized, "zh-CHT", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return normalized.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalized, "zh-CN", StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalized, "zh-SG", StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalized, "zh-CHS", StringComparison.OrdinalIgnoreCase);
        }

        private static string ReadRegionCodeSafe(Func<string> regionIsoCodeProvider)
        {
            try
            {
                return regionIsoCodeProvider != null
                    ? regionIsoCodeProvider()
                    : RegionInfo.CurrentRegion?.TwoLetterISORegionName;
            }
            catch
            {
                return null;
            }
        }

        private static string ReadSafe(Func<string> provider)
        {
            try
            {
                return provider();
            }
            catch
            {
                return null;
            }
        }

        private static TimeSpan? ReadUtcOffsetSafe(Func<TimeSpan?> provider)
        {
            try
            {
                return provider();
            }
            catch
            {
                return null;
            }
        }

        private static bool IsAsciiLetter(char c)
        {
            return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
        }
    }
}
