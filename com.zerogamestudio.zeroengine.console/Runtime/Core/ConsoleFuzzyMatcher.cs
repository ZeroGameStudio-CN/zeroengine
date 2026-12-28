using System;

namespace ZeroEngine.Console
{
    /// <summary>
    /// Deterministic ranking helper for command and argument completion.
    /// Lower scores indicate stronger matches; negative scores indicate no match.
    /// </summary>
    public static class ConsoleFuzzyMatcher
    {
        public const int NoMatch = -1;
        public const int TierExact = 0;
        public const int TierPrefix = 1;
        public const int TierSubstring = 2;
        public const int TierAcronym = 3;
        public const int TierSubsequence = 4;
        public const int TierDescription = 5;

        public static int ScoreCommand(string query, string nameOrAlias, string description)
        {
            if (string.IsNullOrEmpty(query)) return TierPrefix;
            if (!string.IsNullOrEmpty(nameOrAlias))
            {
                if (string.Equals(nameOrAlias, query, StringComparison.OrdinalIgnoreCase))
                    return TierExact;
                if (nameOrAlias.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                    return TierPrefix;
                if (nameOrAlias.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                    return TierSubstring;
                if (query.Length >= 2)
                {
                    if (MatchesAcronym(query, nameOrAlias))
                        return TierAcronym;
                    if (MatchesSubsequence(query, nameOrAlias))
                        return TierSubsequence;
                }
            }

            if (!string.IsNullOrEmpty(description) &&
                description.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return TierDescription;
            }

            return NoMatch;
        }

        public static int ScoreArgument(string query, string value, string label, string description = null)
        {
            if (string.IsNullOrEmpty(query)) return TierPrefix;
            if (StartsWithIgnoreCase(value, query) || StartsWithIgnoreCase(label, query))
                return TierPrefix;
            if (ContainsIgnoreCase(value, query) || ContainsIgnoreCase(label, query))
                return TierSubstring;
            if (query.Length >= 2 && (MatchesAcronym(query, value) || MatchesAcronym(query, label)))
                return TierAcronym;
            if (!string.IsNullOrEmpty(description) && ContainsIgnoreCase(description, query))
                return TierDescription;
            return NoMatch;
        }

        private static bool StartsWithIgnoreCase(string text, string query) =>
            !string.IsNullOrEmpty(text) && text.StartsWith(query, StringComparison.OrdinalIgnoreCase);

        private static bool ContainsIgnoreCase(string text, string query) =>
            !string.IsNullOrEmpty(text) && text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>
        /// Matches query characters against segment starts (e.g. "pw" or "paw" for "pob-add-weapon",
        /// "tcr" for "TimeStopCleanTestRoom").
        /// </summary>
        private static bool MatchesAcronym(string query, string candidate)
        {
            if (string.IsNullOrEmpty(candidate) || query.Length > candidate.Length) return false;
            int qi = 0;
            bool previousWasSeparator = true;
            for (int ci = 0; ci < candidate.Length && qi < query.Length; ci++)
            {
                char ch = candidate[ci];
                if (IsSeparator(ch))
                {
                    if (char.ToLowerInvariant(query[qi]) == ch) qi++;
                    previousWasSeparator = true;
                    continue;
                }

                bool isBoundary = previousWasSeparator ||
                    (ci > 0 && char.IsUpper(ch) && char.IsLower(candidate[ci - 1]));
                previousWasSeparator = false;
                if (!isBoundary) continue;

                if (char.ToLowerInvariant(ch) == char.ToLowerInvariant(query[qi]))
                    qi++;
            }

            return qi == query.Length;
        }

        /// <summary>
        /// Ordered character subsequence match for ASCII/Latin tokens (avoids noisy single-char hits).
        /// </summary>
        private static bool MatchesSubsequence(string query, string candidate)
        {
            if (string.IsNullOrEmpty(candidate) || query.Length > candidate.Length) return false;
            // Only apply subsequence matching when the query is compact identifier characters (no whitespace)
            // and does not contain CJK characters (CJK queries should use exact substring on name or description).
            for (int i = 0; i < query.Length; i++)
            {
                char q = query[i];
                if (char.IsWhiteSpace(q) || q > 0x7F) return false;
            }

            int qi = 0;
            int firstMatch = -1;
            int lastMatch = -1;
            for (int ci = 0; ci < candidate.Length && qi < query.Length; ci++)
            {
                if (char.ToLowerInvariant(candidate[ci]) == char.ToLowerInvariant(query[qi]))
                {
                    if (firstMatch < 0) firstMatch = ci;
                    lastMatch = ci;
                    qi++;
                }
            }

            if (qi != query.Length) return false;
            // Require reasonable compactness so random letters across a long name do not spam completions.
            int span = lastMatch - firstMatch + 1;
            return span <= Math.Max(query.Length * 3, query.Length + 6);
        }

        private static bool IsSeparator(char c) => c == '-' || c == '_' || c == '.' || c == '/' || c == ':' || c == ' ';
    }
}
