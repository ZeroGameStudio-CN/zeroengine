using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace ZGS.Analytics
{
    /// <summary>
    /// Shared build-version and code-revision normalizers aligned 1:1 with Zero OS canonical_version.py.
    /// </summary>
    public static class ExceptionVersionNormalizer
    {
        private const int MaxAppVersionLength = 64;
        private const int MaxCodeRevisionLength = 48;

        private static readonly string[] DefaultStripPrefixes = { "ea", "ver", "v" };
        private static readonly HashSet<string> MissingSentinels = new(StringComparer.OrdinalIgnoreCase)
        {
            "", "-", "\u2014", "\u2013", "unknown", "unversioned", "none", "null", "n/a", "na", "未知", "版本未知"
        };
        private static readonly HashSet<string> RejectedDevLabels = new(StringComparer.OrdinalIgnoreCase)
        {
            "dev", "debug", "playtest", "demo", "nightly", "canary", "snapshot", "test", "local", "editor", "internal", "staging"
        };
        private static readonly Dictionary<string, string> PrereleaseLabels = new(StringComparer.OrdinalIgnoreCase)
        {
            ["alpha"] = "alpha",
            ["beta"] = "beta",
            ["pre"] = "pre",
            ["preview"] = "preview",
            ["rc"] = "rc"
        };
        private static readonly HashSet<string> HotfixKeywords = new(StringComparer.OrdinalIgnoreCase)
        {
            "hotfix", "hf", "patch", "fix", "rev", "sp"
        };

        private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);
        private static readonly Regex PrefixSepDigit = new(@"^[\s_\-]+(\d.*)$", RegexOptions.Compiled);
        private static readonly Regex CoreVersionPattern = new(@"^(\d+(?:\.\d+){1,7})(.*)$", RegexOptions.Compiled);
        private static readonly Regex BuildMetaSplitPattern = new(@"(?:\+|\s+cs[:\s]*)(.+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex UnitySuffixPattern = new(@"^([abfp])(\d+)(.*)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex PrereleasePattern = new(@"^(dev|debug|playtest|demo|nightly|canary|snapshot|test|local|editor|internal|staging|alpha|beta|preview|pre|rc)(?:[-_.\s]*(.*))?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex HotfixPattern = new(@"^(hotfix|hf|patch|fix|rev|sp)(?:[-_.\s]*(.*))?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex SingleLetterHotfixPattern = new(@"^([a-z])(?:$|[-_.\s]+(.*))$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex TokenSplitPattern = new(@"[^a-z0-9]+", RegexOptions.Compiled);
        private static readonly Regex AlphaNumPiecePattern = new(@"\d+|[a-z]+", RegexOptions.Compiled);

        public static string NormalizeAppVersion(string rawVersion)
        {
            if (string.IsNullOrWhiteSpace(rawVersion))
                return string.Empty;

            var sb = new StringBuilder(Math.Min(rawVersion.Length, MaxAppVersionLength));
            for (int i = 0; i < rawVersion.Length; i++)
            {
                char ch = rawVersion[i];
                if (ch < 32 || ch == 127)
                    continue;
                sb.Append(ch);
            }

            string normalized = Whitespace.Replace(sb.ToString().Trim(), " ");
            if (normalized.Length == 0)
                return string.Empty;
            return normalized.Length <= MaxAppVersionLength
                ? normalized
                : normalized.Substring(0, MaxAppVersionLength);
        }

        public static string NormalizeCodeRevision(string rawRevision)
        {
            if (string.IsNullOrWhiteSpace(rawRevision))
                return string.Empty;

            string candidate = rawRevision.Trim();
            if (candidate.Length > 3 && candidate.StartsWith("cs:", StringComparison.OrdinalIgnoreCase))
                candidate = candidate.Substring(3).Trim();

            if (candidate.Length == 0 || candidate.Length > MaxCodeRevisionLength)
                return string.Empty;
            if (string.Equals(candidate, "unknown", StringComparison.OrdinalIgnoreCase))
                return string.Empty;

            bool allDigits = true;
            for (int i = 0; i < candidate.Length; i++)
            {
                char ch = candidate[i];
                if (ch < '0' || ch > '9')
                {
                    allDigits = false;
                    if (!((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') ||
                          ch == '.' || ch == '_' || ch == '-' || ch == ':'))
                    {
                        return string.Empty;
                    }
                }
            }

            if (allDigits)
            {
                if (!int.TryParse(candidate, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) || parsed <= 0)
                    return string.Empty;
                return parsed.ToString(CultureInfo.InvariantCulture);
            }

            return candidate;
        }

        /// <summary>
        /// Canonicalizes semantic release versions matching Zero OS canonical_version.py
        /// (e.g. "EA 0.8.2", "EA_0.8.2+steam", "v0.8.2.0" -> "0.8.2"; "EA 0.7.9.8-a" / "0.7.9.8_A" -> "0.7.9.8-a").
        /// </summary>
        public static bool TryCanonicalizeSemver(string rawVersion, out string canonical)
        {
            canonical = string.Empty;
            if (string.IsNullOrWhiteSpace(rawVersion))
                return false;

            string trimmed = rawVersion.Trim();
            if (trimmed.Length == 0 || trimmed.Length > 63 || MissingSentinels.Contains(trimmed))
                return false;

            for (int i = 0; i < trimmed.Length; i++)
            {
                char ch = trimmed[i];
                if (ch < 32 || ch > 126)
                    return false;
            }

            string stripped = StripAllowedPrefix(trimmed);
            if (string.IsNullOrEmpty(stripped))
                return false;

            Match coreMatch = CoreVersionPattern.Match(stripped);
            if (!coreMatch.Success)
                return false;

            string[] rawParts = coreMatch.Groups[1].Value.Split('.');
            if (rawParts.Length < 2 || rawParts.Length > 8)
                return false;

            var parts = new string[rawParts.Length];
            for (int i = 0; i < rawParts.Length; i++)
            {
                string part = rawParts[i];
                if (part.Length == 0)
                    return false;
                for (int j = 0; j < part.Length; j++)
                {
                    if (part[j] < '0' || part[j] > '9')
                        return false;
                }
                parts[i] = TrimLeadingDecimalZeros(part);
            }

            if (!TryParseSuffix(coreMatch.Groups[2].Value, out string suffixDisplay))
                return false;

            int effectiveLen = parts.Length;
            while (effectiveLen > 2 && string.Equals(parts[effectiveLen - 1], "0", StringComparison.Ordinal))
                effectiveLen--;

            var sb = new StringBuilder(32);
            for (int i = 0; i < effectiveLen; i++)
            {
                if (i > 0) sb.Append('.');
                sb.Append(parts[i]);
            }
            if (!string.IsNullOrEmpty(suffixDisplay))
                sb.Append(suffixDisplay);

            canonical = sb.ToString();
            return true;
        }

        private static string TrimLeadingDecimalZeros(string digits)
        {
            int idx = 0;
            while (idx < digits.Length - 1 && digits[idx] == '0')
                idx++;
            return idx == 0 ? digits : digits.Substring(idx);
        }

        private static string StripAllowedPrefix(string text)
        {
            if (text.Length > 0 && char.IsDigit(text[0]))
                return text;
            string lowered = text.ToLowerInvariant();
            for (int i = 0; i < DefaultStripPrefixes.Length; i++)
            {
                string prefix = DefaultStripPrefixes[i];
                if (!lowered.StartsWith(prefix, StringComparison.Ordinal))
                    continue;
                string rest = text.Substring(prefix.Length);
                if (rest.Length == 0)
                    return null;
                if (char.IsDigit(rest[0]))
                    return rest;
                Match sep = PrefixSepDigit.Match(rest);
                if (sep.Success)
                    return sep.Groups[1].Value;
            }
            return null;
        }

        private static bool TryParseSuffix(string rawRest, out string suffixDisplay)
        {
            suffixDisplay = string.Empty;
            string suffixPart = rawRest ?? string.Empty;
            Match buildMatch = BuildMetaSplitPattern.Match(suffixPart);
            if (buildMatch.Success)
                suffixPart = suffixPart.Substring(0, buildMatch.Index);

            string directTrimmed = suffixPart.Trim();
            if (directTrimmed.Length == 0)
                return true;

            bool hasLeadingSep = suffixPart.Length > 0 &&
                (suffixPart[0] == '-' || suffixPart[0] == '_' || suffixPart[0] == '.' || char.IsWhiteSpace(suffixPart[0]));
            if (!hasLeadingSep)
            {
                Match unity = UnitySuffixPattern.Match(directTrimmed);
                if (!unity.Success)
                    return false;
                char channel = char.ToLowerInvariant(unity.Groups[1].Value[0]);
                string tail = unity.Groups[3].Success ? "." + unity.Groups[3].Value : string.Empty;
                string tokens = FormatNaturalTokens(unity.Groups[2].Value + tail);
                if (tokens.Length == 0)
                    return false;
                suffixDisplay = channel switch
                {
                    'a' => "-alpha." + tokens,
                    'b' => "-beta." + tokens,
                    'f' => "-f." + tokens,
                    _ => "-hotfix." + tokens
                };
                return true;
            }

            string cleaned = directTrimmed.TrimStart('-', '_', '.', ' ', '\t');
            if (cleaned.Length == 0)
                return true;

            Match pre = PrereleasePattern.Match(cleaned);
            if (pre.Success)
            {
                string kw = pre.Groups[1].Value.ToLowerInvariant();
                if (RejectedDevLabels.Contains(kw))
                    return false;
                if (PrereleaseLabels.TryGetValue(kw, out string label))
                {
                    string tokens = FormatNaturalTokens(pre.Groups[2].Success ? pre.Groups[2].Value : string.Empty);
                    suffixDisplay = tokens.Length > 0 ? "-" + label + "." + tokens : "-" + label;
                    return true;
                }
            }

            Match hf = HotfixPattern.Match(cleaned);
            if (hf.Success && HotfixKeywords.Contains(hf.Groups[1].Value))
            {
                string tokens = FormatNaturalTokens(hf.Groups[2].Success ? hf.Groups[2].Value : string.Empty);
                suffixDisplay = tokens.Length > 0 ? "-hotfix." + tokens : "-hotfix";
                return true;
            }

            Match letter = SingleLetterHotfixPattern.Match(cleaned);
            if (letter.Success)
            {
                string tail = letter.Groups[2].Success ? "." + letter.Groups[2].Value : string.Empty;
                string tokens = FormatNaturalTokens(letter.Groups[1].Value + tail);
                suffixDisplay = "-" + tokens;
                return true;
            }

            return false;
        }

        private static string FormatNaturalTokens(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return string.Empty;
            string[] segments = TokenSplitPattern.Split(raw.Trim().ToLowerInvariant());
            var formatted = new List<string>(segments.Length);
            for (int i = 0; i < segments.Length; i++)
            {
                if (segments[i].Length == 0)
                    continue;
                MatchCollection pieces = AlphaNumPiecePattern.Matches(segments[i]);
                for (int j = 0; j < pieces.Count; j++)
                {
                    string piece = pieces[j].Value;
                    if (char.IsDigit(piece[0]))
                        formatted.Add(TrimLeadingDecimalZeros(piece));
                    else
                        formatted.Add(piece);
                }
            }
            return string.Join(".", formatted);
        }

        public static bool VersionsMatch(string policyVersion, string clientVersion)
        {
            string normPolicy = NormalizeAppVersion(policyVersion);
            string normClient = NormalizeAppVersion(clientVersion);
            if (normPolicy.Length == 0 || normClient.Length == 0)
                return false;
            if (string.Equals(normPolicy, normClient, StringComparison.OrdinalIgnoreCase))
                return true;
            return TryCanonicalizeSemver(normPolicy, out string canonPolicy) &&
                   TryCanonicalizeSemver(normClient, out string canonClient) &&
                   string.Equals(canonPolicy, canonClient, StringComparison.Ordinal);
        }
    }

    /// <summary>Parsed immutable X-ZGS-Exception-Policy directive received from Analytics Edge.</summary>
    public sealed class ExceptionUploadPolicy
    {
        public int Schema { get; }
        public long Generation { get; }
        public string AppId { get; }
        public string Environment { get; }
        public string PlatformGroup { get; }
        public string StoreChannel { get; }
        public string AppVersion { get; }
        public string CodeRevision { get; }
        public ExceptionPolicyAction Action { get; }
        public int TtlSeconds { get; }
        public double ExpiresAtMonotonicSeconds { get; }

        internal ExceptionUploadPolicy(
            int schema,
            long generation,
            string appId,
            string environment,
            string platformGroup,
            string storeChannel,
            string appVersion,
            string codeRevision,
            ExceptionPolicyAction action,
            int ttlSeconds,
            double expiresAtMonotonicSeconds)
        {
            Schema = schema;
            Generation = generation;
            AppId = appId;
            Environment = environment;
            PlatformGroup = platformGroup;
            StoreChannel = storeChannel;
            AppVersion = appVersion;
            CodeRevision = codeRevision;
            Action = action;
            TtlSeconds = ttlSeconds;
            ExpiresAtMonotonicSeconds = expiresAtMonotonicSeconds;
        }
    }

    /// <summary>
    /// Thread-safe, short-TTL store for server-driven X-ZGS-Exception-Policy directives.
    /// Fail-open on parse/identity/expiry mismatch; retains monotonic high-water generation across
    /// TTL expiry; supports instant rollback via explicit "allow".
    /// </summary>
    public static class ExceptionPolicyStore
    {
        public const int SupportedCapabilityVersion = 1;
        public const string CapabilityRequestHeaderName = "X-ZGS-Exception-Policy-Capabilities";
        public const string ClientRevisionRequestHeaderName = "X-ZGS-Client-Revision";
        public const string ClientVersionRequestHeaderName = "X-ZGS-Client-Version";
        public const string ClientChannelRequestHeaderName = "X-ZGS-Client-Channel";
        public const string ClientPlatformRequestHeaderName = "X-ZGS-Client-Platform";
        public const string ClientPlatformFamilyRequestHeaderName = "X-ZGS-Client-Platform-Family";
        public const string PolicyResponseHeaderName = "X-ZGS-Exception-Policy";
        public const string ObsoleteExceptionRejectionReason = "obsolete_exception_build";

        internal const int MinTtlSeconds = 60;
        internal const int MaxTtlSeconds = 3600;
        internal const int MaxHeaderBytes = 2048;
        private const int MaxRecordedAllowsPerApp = 32;

        private sealed class AppPolicyState
        {
            public long HighestGeneration;
            public long OverflowProtectedGeneration;
            public double OverflowProtectedUntilMonotonicSeconds;
            public readonly List<ExceptionUploadPolicy> RecordedAllows = new();
            public ExceptionUploadPolicy ActivePolicy;
        }

        private static readonly object Sync = new();
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static readonly Dictionary<string, AppPolicyState> StateByApp =
            new(StringComparer.OrdinalIgnoreCase);
        private static long mutedExceptionCount;

        public static long MutedExceptionCount => Interlocked.Read(ref mutedExceptionCount);

        internal static double MonotonicSeconds() => Clock.Elapsed.TotalSeconds;

        public static void Reset()
        {
            lock (Sync)
                StateByApp.Clear();
            Interlocked.Exchange(ref mutedExceptionCount, 0);
        }

        internal static void RecordMutedException() => Interlocked.Increment(ref mutedExceptionCount);

        public static ExceptionUploadPolicy GetActivePolicy(string appId) =>
            GetActivePolicy(appId, MonotonicSeconds());

        internal static ExceptionUploadPolicy GetActivePolicy(string appId, double nowSeconds)
        {
            string key = (appId ?? string.Empty).Trim().ToUpperInvariant();
            if (key.Length == 0)
                return null;
            lock (Sync)
            {
                if (!StateByApp.TryGetValue(key, out AppPolicyState state) || state.ActivePolicy == null)
                    return null;
                if (nowSeconds >= state.ActivePolicy.ExpiresAtMonotonicSeconds)
                {
                    state.ActivePolicy = null;
                    return null;
                }
                return state.ActivePolicy;
            }
        }

        public static bool ApplyHeader(string rawHeader, ExceptionBuildIdentity currentBuild) =>
            ApplyHeader(rawHeader, currentBuild, MonotonicSeconds());

        internal static bool ApplyHeader(string rawHeader, ExceptionBuildIdentity currentBuild, double nowSeconds)
        {
            if (!TryParseHeader(rawHeader, nowSeconds, out ExceptionUploadPolicy parsed))
                return false;
            if (!MatchesBuild(parsed, currentBuild))
                return false;

            lock (Sync)
            {
                if (!StateByApp.TryGetValue(parsed.AppId, out AppPolicyState state))
                {
                    state = new AppPolicyState();
                    StateByApp[parsed.AppId] = state;
                }

                // Always enforce monotonic generation + build-scoped same-generation allow precedence
                // across the full process lifetime, independent of whether an earlier TTL expired.
                if (parsed.Generation < state.HighestGeneration)
                    return false;
                if (parsed.Generation == state.HighestGeneration &&
                    parsed.Action == ExceptionPolicyAction.MuteAppException &&
                    HasMatchingAllowAtOrAboveLocked(state, currentBuild, parsed.Generation))
                {
                    return false;
                }

                if (parsed.Generation > state.HighestGeneration)
                    state.HighestGeneration = parsed.Generation;

                if (parsed.Action == ExceptionPolicyAction.Allow)
                    RecordAllowLocked(state, parsed);

                state.ActivePolicy = parsed;
            }

            return true;
        }

        internal static bool TryPeekHeaderGeneration(string rawHeader, out long generation)
        {
            generation = 0;
            if (!TryParseHeader(rawHeader, MonotonicSeconds(), out ExceptionUploadPolicy parsed))
                return false;
            generation = parsed.Generation;
            return generation > 0;
        }

        internal static bool HasNewerAllowConflict(
            ExceptionBuildIdentity eventBuild,
            long rejectingGeneration) =>
            HasNewerAllowConflict(eventBuild, rejectingGeneration, MonotonicSeconds());

        internal static bool HasNewerAllowConflict(
            ExceptionBuildIdentity eventBuild,
            long rejectingGeneration,
            double nowSeconds)
        {
            if (string.IsNullOrEmpty(eventBuild.AppId))
                return false;
            lock (Sync)
            {
                if (!StateByApp.TryGetValue(eventBuild.AppId, out AppPolicyState state))
                    return false;
                if (rejectingGeneration > 0 && state.OverflowProtectedGeneration >= rejectingGeneration)
                    return true;
                if (rejectingGeneration <= 0 && nowSeconds < state.OverflowProtectedUntilMonotonicSeconds)
                    return true;
                for (int i = 0; i < state.RecordedAllows.Count; i++)
                {
                    ExceptionUploadPolicy allow = state.RecordedAllows[i];
                    if (!MatchesBuild(allow, eventBuild))
                        continue;
                    if (rejectingGeneration > 0)
                    {
                        if (allow.Generation >= rejectingGeneration)
                            return true;
                    }
                    else if (nowSeconds < allow.ExpiresAtMonotonicSeconds)
                    {
                        return true;
                    }
                }
                return false;
            }
        }

        private static bool HasMatchingAllowAtOrAboveLocked(
            AppPolicyState state,
            ExceptionBuildIdentity build,
            long generation)
        {
            if (generation > 0 && state.OverflowProtectedGeneration >= generation)
                return true;
            for (int i = 0; i < state.RecordedAllows.Count; i++)
            {
                ExceptionUploadPolicy allow = state.RecordedAllows[i];
                if (allow.Generation >= generation && MatchesBuild(allow, build))
                    return true;
            }
            return false;
        }

        private static void RecordAllowLocked(AppPolicyState state, ExceptionUploadPolicy allow)
        {
            for (int i = 0; i < state.RecordedAllows.Count; i++)
            {
                ExceptionUploadPolicy existing = state.RecordedAllows[i];
                if (SamePolicyScope(existing, allow))
                {
                    if (allow.Generation >= existing.Generation)
                        state.RecordedAllows[i] = allow;
                    return;
                }
            }
            if (state.RecordedAllows.Count >= MaxRecordedAllowsPerApp)
            {
                int oldestIdx = 0;
                for (int i = 1; i < state.RecordedAllows.Count; i++)
                {
                    if (state.RecordedAllows[i].Generation < state.RecordedAllows[oldestIdx].Generation)
                        oldestIdx = i;
                }
                ExceptionUploadPolicy evicted = state.RecordedAllows[oldestIdx];
                if (evicted.Generation > state.OverflowProtectedGeneration)
                    state.OverflowProtectedGeneration = evicted.Generation;
                if (evicted.ExpiresAtMonotonicSeconds > state.OverflowProtectedUntilMonotonicSeconds)
                    state.OverflowProtectedUntilMonotonicSeconds = evicted.ExpiresAtMonotonicSeconds;
                state.RecordedAllows.RemoveAt(oldestIdx);
            }
            state.RecordedAllows.Add(allow);
        }

        private static bool SamePolicyScope(ExceptionUploadPolicy a, ExceptionUploadPolicy b) =>
            string.Equals(a.AppId, b.AppId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(a.Environment, b.Environment, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(a.PlatformGroup, b.PlatformGroup, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(a.StoreChannel, b.StoreChannel, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(a.AppVersion, b.AppVersion, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(a.CodeRevision, b.CodeRevision, StringComparison.OrdinalIgnoreCase);

        public static bool IsMuted(ExceptionBuildIdentity targetBuild) =>
            IsMuted(targetBuild, MonotonicSeconds());

        internal static bool IsMuted(ExceptionBuildIdentity targetBuild, double nowSeconds)
        {
            if (string.IsNullOrEmpty(targetBuild.AppId))
                return false;

            ExceptionUploadPolicy policy = GetActivePolicy(targetBuild.AppId, nowSeconds);
            return policy != null &&
                   policy.Action == ExceptionPolicyAction.MuteAppException &&
                   MatchesBuild(policy, targetBuild);
        }

        /// <summary>
        /// Evaluates mute state with replay safety: a revision-less broad mute directive cached for
        /// the running client MUST NEVER suppress a replayed crash with a concrete code_revision,
        /// because the server may hold a narrower allow_override for that historical revision.
        /// </summary>
        internal static bool IsMutedForEvent(
            ExceptionBuildIdentity targetBuild,
            ExceptionBuildIdentity currentBuild,
            bool isReplay) =>
            IsMutedForEvent(targetBuild, currentBuild, isReplay, MonotonicSeconds());

        internal static bool IsMutedForEvent(
            ExceptionBuildIdentity targetBuild,
            ExceptionBuildIdentity currentBuild,
            bool isReplay,
            double nowSeconds)
        {
            if (string.IsNullOrEmpty(targetBuild.AppId))
                return false;

            ExceptionUploadPolicy policy = GetActivePolicy(targetBuild.AppId, nowSeconds);
            if (policy == null || policy.Action != ExceptionPolicyAction.MuteAppException)
                return false;
            if (!MatchesBuild(policy, targetBuild))
                return false;

            if (isReplay)
            {
                // Conservative replay guard: NEVER locally delete a replayed crash when its original
                // platform/channel is unproven or when a cached policy is broader than the replay's
                // concrete identity (server may hold a narrower allow_override).
                if (string.IsNullOrEmpty(targetBuild.Platform) || string.IsNullOrEmpty(targetBuild.StoreChannel))
                    return false;
                if (!string.Equals(targetBuild.AppVersion, currentBuild.AppVersion, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(policy.AppVersion, targetBuild.AppVersion, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
                if (string.IsNullOrEmpty(policy.CodeRevision))
                {
                    if (!string.IsNullOrEmpty(targetBuild.CodeRevision) ||
                        !string.IsNullOrEmpty(currentBuild.CodeRevision))
                    {
                        return false;
                    }
                }
                if ((string.IsNullOrEmpty(policy.StoreChannel) || string.Equals(policy.StoreChannel, "*", StringComparison.Ordinal)) &&
                    !string.Equals(targetBuild.StoreChannel, currentBuild.StoreChannel, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
                // R3-I2: Whenever the replayed build comes from a different concrete platform (e.g.
                // LinuxPlayer replayed on WindowsPlayer), NEVER let a broad group/family/wildcard
                // platform_group (steam_pc, pc, *) delete it locally — require exact concrete platform.
                if (!string.Equals(targetBuild.Platform, currentBuild.Platform, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(policy.PlatformGroup, targetBuild.Platform, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }

        internal static bool TryParseHeader(string rawHeader, double nowSeconds, out ExceptionUploadPolicy policy)
        {
            policy = null;
            if (string.IsNullOrWhiteSpace(rawHeader))
                return false;
            if (Encoding.UTF8.GetByteCount(rawHeader) > MaxHeaderBytes)
                return false;

            if (!AnalyticsJsonWriter.TryParseJsonObject(rawHeader, out Dictionary<string, object> root) || root == null)
                return false;

            if (!TryReadLong(root, "schema", out long schema) || schema != 1)
                return false;
            if (!TryReadLong(root, "generation", out long generation) || generation < 1)
                return false;

            if (!TryReadRequiredString(root, "app_id", out string appIdRaw))
                return false;
            string appId = appIdRaw.Trim().ToUpperInvariant();
            if (appId.Length == 0 || appId.Length > 64)
                return false;

            if (!TryReadRequiredString(root, "action", out string actionStr))
                return false;
            string actionRaw = actionStr.Trim().ToLowerInvariant();
            ExceptionPolicyAction action;
            if (string.Equals(actionRaw, "mute_app_exception", StringComparison.Ordinal))
                action = ExceptionPolicyAction.MuteAppException;
            else if (string.Equals(actionRaw, "allow", StringComparison.Ordinal))
                action = ExceptionPolicyAction.Allow;
            else
                return false;

            if (!TryReadOptionalString(root, "app_version", out string appVersionRaw))
                return false;
            string appVersion = ExceptionVersionNormalizer.NormalizeAppVersion(appVersionRaw);
            // Fail closed against accidental wildcard mute policies.
            if (action == ExceptionPolicyAction.MuteAppException &&
                (appVersion.Length == 0 || string.Equals(appVersion, "*", StringComparison.Ordinal)))
            {
                return false;
            }

            if (!TryReadOptionalString(root, "code_revision", out string codeRevisionRaw))
                return false;
            codeRevisionRaw = codeRevisionRaw.Trim();
            string codeRevision = string.Empty;
            if (codeRevisionRaw.Length > 0 && !string.Equals(codeRevisionRaw, "*", StringComparison.Ordinal))
            {
                codeRevision = ExceptionVersionNormalizer.NormalizeCodeRevision(codeRevisionRaw);
                if (codeRevision.Length == 0)
                    return false;
            }

            if (!TryReadOptionalString(root, "environment", out string envRaw))
                return false;
            string environment = envRaw.Trim().ToLowerInvariant();
            if (environment.Length > 0 && !IsSupportedEnvironment(environment))
                return false;

            if (!TryReadOptionalString(root, "platform_group", out string platRaw))
                return false;
            string platformGroup = platRaw.Trim().ToLowerInvariant();

            if (!TryReadOptionalString(root, "store_channel", out string chanRaw))
                return false;
            string storeChannel = chanRaw.Trim().ToLowerInvariant();

            if (!TryReadLong(root, "ttl_seconds", out long rawTtl) || rawTtl <= 0)
                return false;
            int ttl = (int)Math.Max(MinTtlSeconds, Math.Min(MaxTtlSeconds, rawTtl));

            policy = new ExceptionUploadPolicy(
                schema: 1,
                generation: generation,
                appId: appId,
                environment: environment,
                platformGroup: platformGroup,
                storeChannel: storeChannel,
                appVersion: appVersion,
                codeRevision: codeRevision,
                action: action,
                ttlSeconds: ttl,
                expiresAtMonotonicSeconds: nowSeconds + ttl);
            return true;
        }

        internal static bool MatchesBuild(ExceptionUploadPolicy policy, ExceptionBuildIdentity build)
        {
            if (policy == null || string.IsNullOrEmpty(build.AppId))
                return false;
            if (!string.Equals(policy.AppId, build.AppId, StringComparison.OrdinalIgnoreCase))
                return false;

            if (!string.IsNullOrEmpty(policy.Environment))
            {
                if (string.Equals(policy.Environment, "*", StringComparison.Ordinal))
                {
                    // Explicit wildcard environment matches both release and editor.
                }
                else if (string.Equals(policy.Environment, "release", StringComparison.Ordinal))
                {
                    if (build.IsEditor) return false;
                }
                else if (string.Equals(policy.Environment, "editor", StringComparison.Ordinal))
                {
                    if (!build.IsEditor) return false;
                }
                else
                {
                    // Unknown environment fails closed (never matches release).
                    return false;
                }
            }

            if (!string.IsNullOrEmpty(policy.StoreChannel) && !string.Equals(policy.StoreChannel, "*", StringComparison.Ordinal))
            {
                if (!string.Equals(policy.StoreChannel, build.StoreChannel, StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            if (!string.IsNullOrEmpty(policy.PlatformGroup) && !string.Equals(policy.PlatformGroup, "*", StringComparison.Ordinal))
            {
                string combined = !string.IsNullOrEmpty(build.StoreChannel) && !string.IsNullOrEmpty(build.PlatformFamily)
                    ? build.StoreChannel + "_" + build.PlatformFamily
                    : string.Empty;
                bool matchedPlatform =
                    string.Equals(policy.PlatformGroup, build.Platform, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(policy.PlatformGroup, build.PlatformFamily, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrEmpty(combined) &&
                     string.Equals(policy.PlatformGroup, combined, StringComparison.OrdinalIgnoreCase));
                if (!matchedPlatform)
                    return false;
            }

            if (!string.IsNullOrEmpty(policy.AppVersion) && !string.Equals(policy.AppVersion, "*", StringComparison.Ordinal))
            {
                if (!ExceptionVersionNormalizer.VersionsMatch(policy.AppVersion, build.AppVersion))
                    return false;
            }
            else if (policy.Action == ExceptionPolicyAction.MuteAppException)
            {
                return false;
            }

            if (!string.IsNullOrEmpty(policy.CodeRevision))
            {
                if (string.IsNullOrEmpty(build.CodeRevision) ||
                    !string.Equals(policy.CodeRevision, build.CodeRevision, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsSupportedEnvironment(string env) =>
            string.Equals(env, "*", StringComparison.Ordinal) ||
            string.Equals(env, "release", StringComparison.Ordinal) ||
            string.Equals(env, "editor", StringComparison.Ordinal);

        private static bool TryReadRequiredString(Dictionary<string, object> dict, string key, out string value)
        {
            value = string.Empty;
            if (!dict.TryGetValue(key, out object val) || !(val is string str))
                return false;
            value = str;
            return true;
        }

        private static bool TryReadOptionalString(Dictionary<string, object> dict, string key, out string value)
        {
            value = string.Empty;
            if (!dict.TryGetValue(key, out object val))
                return true;
            if (val is string str)
            {
                value = str;
                return true;
            }
            // Key is present with wrong JSON type (e.g. int/null/bool/array) -> fail closed!
            return false;
        }

        private static bool TryReadLong(Dictionary<string, object> dict, string key, out long value)
        {
            value = 0;
            if (!dict.TryGetValue(key, out object raw) || raw == null)
                return false;
            if (raw is long l)
            {
                value = l;
                return true;
            }
            if (raw is int i)
            {
                value = i;
                return true;
            }
            return false;
        }
    }
}
