using System;
using System.Collections.Generic;

namespace ZeroEngine.PlayerRouting
{
    public enum PlayerRouteLane
    {
        Direct = 0,
        Edge = 1
    }

    public enum PlayerRouteMode
    {
        Routed = 0,
        ExactSignedUrl = 1
    }

    public enum PlayerRouteRegionMode
    {
        Auto = 0,
        ForceDirect = 1,
        ForceEdge = 2
    }

    public enum PlayerRouteReplayPolicy
    {
        ReadOnlyIdempotent = 0,
        WriteWithSharedIdempotency = 1,
        NonIdempotentOrUnknown = 2,
        DeferFailoverToNextRetry = 3
    }

    public enum PlayerRouteOutcomeKind
    {
        Succeeded = 0,
        TransportError = 1,
        Timeout = 2,
        EdgeFault = 3,
        EdgeChallenge = 4,
        OriginOrUnknown5xx = 5,
        RateLimited429 = 6,
        PayloadTooLarge413 = 7,
        BusinessRejection = 8,
        Cancelled = 9
    }

    public sealed class PlayerRouteEndpoints
    {
        private readonly string _directOriginText;
        private readonly string _edgeOriginText;
        private readonly HashSet<string> _allowedLogicalHosts;

        public Uri DirectOrigin { get; }
        public Uri EdgeOrigin { get; }

        public PlayerRouteEndpoints(
            string directOrigin,
            string edgeOrigin,
            IEnumerable<string> allowedLogicalOrigins = null)
        {
            DirectOrigin = ValidateOrigin(directOrigin, nameof(directOrigin), out _directOriginText);
            EdgeOrigin = ValidateOrigin(edgeOrigin, nameof(edgeOrigin), out _edgeOriginText);

            if (string.Equals(DirectOrigin.Host, EdgeOrigin.Host, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("DirectOrigin and EdgeOrigin must use distinct hosts.", nameof(edgeOrigin));
            }

            _allowedLogicalHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                DirectOrigin.Host,
                EdgeOrigin.Host
            };

            if (allowedLogicalOrigins != null)
            {
                foreach (string originText in allowedLogicalOrigins)
                {
                    if (string.IsNullOrWhiteSpace(originText))
                    {
                        continue;
                    }

                    Uri allowed = ValidateOrigin(originText, nameof(allowedLogicalOrigins), out _);
                    _allowedLogicalHosts.Add(allowed.Host);
                }
            }
        }

        public Uri GetOrigin(PlayerRouteLane lane)
        {
            return lane == PlayerRouteLane.Direct ? DirectOrigin : EdgeOrigin;
        }

        public IReadOnlyCollection<string> AllowedLogicalHosts => _allowedLogicalHosts;

        public bool IsAllowedLogicalUri(Uri requestUri)
        {
            if (requestUri == null || !requestUri.IsAbsoluteUri)
            {
                return false;
            }

            if (!string.Equals(requestUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!requestUri.IsDefaultPort || !string.IsNullOrEmpty(requestUri.UserInfo))
            {
                return false;
            }

            return _allowedLogicalHosts.Contains(requestUri.Host);
        }

        /// <summary>
        /// Rewrites only the HTTPS authority of an allowlisted logical player-service URI
        /// onto the selected physical lane. External or presigned storage URLs fail closed.
        /// </summary>
        public bool TryRewriteUri(Uri requestUri, PlayerRouteLane lane, out Uri rewrittenUri)
        {
            rewrittenUri = null;
            if (!IsAllowedLogicalUri(requestUri))
            {
                return false;
            }

            string targetOriginText = lane == PlayerRouteLane.Direct ? _directOriginText : _edgeOriginText;
            Uri targetOrigin = GetOrigin(lane);
            string pathAndQuery = requestUri.PathAndQuery;
            if (string.IsNullOrEmpty(pathAndQuery))
            {
                pathAndQuery = "/";
            }
            else if (pathAndQuery[0] != '/')
            {
                pathAndQuery = "/" + pathAndQuery;
            }

            if (!Uri.TryCreate(targetOriginText + pathAndQuery, UriKind.Absolute, out Uri candidate))
            {
                return false;
            }

            if (!string.Equals(candidate.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                || !candidate.IsDefaultPort
                || !string.IsNullOrEmpty(candidate.UserInfo)
                || !string.Equals(candidate.Host, targetOrigin.Host, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            rewrittenUri = candidate;
            return true;
        }

        public Uri RewriteUri(Uri requestUri, PlayerRouteLane lane)
        {
            if (!TryRewriteUri(requestUri, lane, out Uri rewrittenUri))
            {
                throw new InvalidOperationException(
                    "Refused to rewrite URI outside the configured player-routing allowlist.");
            }

            return rewrittenUri;
        }

        private static Uri ValidateOrigin(string value, string paramName, out string normalizedOrigin)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException("Origin must be a non-empty HTTPS URI.", paramName);
            }

            string trimmed = value.Trim();
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri uri))
            {
                throw new ArgumentException($"Invalid origin URI: '{value}'.", paramName);
            }

            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException($"Origin must use HTTPS: '{value}'.", paramName);
            }

            if (!uri.IsDefaultPort)
            {
                throw new ArgumentException($"Origin must use the default HTTPS port (443): '{value}'.", paramName);
            }

            if (!string.IsNullOrEmpty(uri.UserInfo) || string.IsNullOrEmpty(uri.Host))
            {
                throw new ArgumentException($"Origin must contain only HTTPS scheme and host: '{value}'.", paramName);
            }

            if (!string.IsNullOrEmpty(uri.Query)
                || !string.IsNullOrEmpty(uri.Fragment)
                || (!string.IsNullOrEmpty(uri.AbsolutePath) && !string.Equals(uri.AbsolutePath, "/", StringComparison.Ordinal)))
            {
                throw new ArgumentException($"Origin must not include path, query, or fragment: '{value}'.", paramName);
            }

            string host = uri.IdnHost.ToLowerInvariant();
            normalizedOrigin = "https://" + host;
            return new Uri(normalizedOrigin, UriKind.Absolute);
        }
    }

    public sealed class PlayerRouteSelectorOptions
    {
        public static readonly TimeSpan DefaultCooldownDuration = TimeSpan.FromSeconds(60);
        public static readonly TimeSpan DefaultMinimumFailoverBudget = TimeSpan.FromMilliseconds(500);
        public static readonly TimeSpan DefaultProbeLeaseTimeout = TimeSpan.FromSeconds(60);

        public PlayerRouteEndpoints Endpoints { get; }
        public TimeSpan CooldownDuration { get; set; } = DefaultCooldownDuration;
        public TimeSpan MinimumFailoverBudget { get; set; } = DefaultMinimumFailoverBudget;
        public TimeSpan ProbeLeaseTimeout { get; set; } = DefaultProbeLeaseTimeout;
        public PlayerRouteRegionMode RegionMode { get; set; } = PlayerRouteRegionMode.Auto;
        public Func<string> RegionIsoCodeProvider { get; set; }
        public Func<string> LanguageTagProvider { get; set; }
        public Func<TimeSpan?> UtcOffsetProvider { get; set; }
        public Func<TimeSpan> MonotonicClock { get; set; }

        public PlayerRouteSelectorOptions(PlayerRouteEndpoints endpoints)
        {
            Endpoints = endpoints ?? throw new ArgumentNullException(nameof(endpoints));
        }
    }

    public static class PlayerRouteEnvironment
    {
        public const string DefaultEnvironment = "production";

        public static string Normalize(string environment)
        {
            if (string.IsNullOrWhiteSpace(environment))
            {
                return DefaultEnvironment;
            }

            string trimmed = environment.Trim().ToLowerInvariant();
            for (int i = 0; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                bool valid = (c >= 'a' && c <= 'z')
                    || (c >= '0' && c <= '9')
                    || c == '.'
                    || c == '_'
                    || c == '-';
                if (!valid)
                {
                    throw new ArgumentException($"Invalid player-routing environment '{environment}'.", nameof(environment));
                }
            }

            return trimmed;
        }

        public static string BuildServiceKey(string environment, string service)
        {
            if (string.IsNullOrWhiteSpace(service))
            {
                throw new ArgumentException("Service name cannot be null or whitespace.", nameof(service));
            }

            string normalizedEnv = Normalize(environment);
            string trimmedService = service.Trim();
            if (trimmedService.IndexOf(':') >= 0)
            {
                return trimmedService;
            }

            return normalizedEnv + ":" + trimmedService;
        }
    }

    public static class PlayerRouteBudgetPolicy
    {
        /// <summary>
        /// Computes the integer timeout (in seconds) for a physical HTTP attempt within a monotonic
        /// total budget. On attempt 1 of a failover-capable request, reserves a second-hop slice so a
        /// blackholed primary lane cannot starve the backup lane.
        /// </summary>
        public static int ComputeAttemptTimeoutSeconds(
            TimeSpan remainingBudget,
            int attemptNumber,
            bool canFailover,
            TimeSpan minimumFailoverBudget,
            int minAttemptSeconds = 1,
            int maxAttemptSeconds = 300)
        {
            int effectiveMin = Math.Max(1, minAttemptSeconds);
            int effectiveMax = Math.Max(effectiveMin, maxAttemptSeconds);
            double remainingSeconds = remainingBudget.TotalSeconds;
            if (remainingSeconds <= 0d)
            {
                return effectiveMin;
            }

            if (attemptNumber <= 1 && canFailover)
            {
                double minReserveSeconds = Math.Max(1d, minimumFailoverBudget.TotalSeconds);
                if (remainingSeconds >= effectiveMin + minReserveSeconds)
                {
                    double targetFirstHop = Math.Floor(remainingSeconds * 0.6d);
                    double maxFirstHop = Math.Floor(remainingSeconds - minReserveSeconds);
                    double chosen = Math.Min(targetFirstHop, maxFirstHop);
                    if (chosen < effectiveMin)
                    {
                        chosen = effectiveMin;
                    }

                    return ClampInt((int)chosen, effectiveMin, effectiveMax);
                }
            }

            int fullRemaining = (int)Math.Ceiling(remainingSeconds);
            return ClampInt(fullRemaining, effectiveMin, effectiveMax);
        }

        private static int ClampInt(int value, int min, int max)
        {
            if (value < min)
            {
                return min;
            }

            return value > max ? max : value;
        }
    }

    public readonly struct PlayerRouteOutcome
    {
        public PlayerRouteOutcomeKind Kind { get; }
        public bool ConfirmedUnsent { get; }
        public int HttpStatusCode { get; }

        public PlayerRouteOutcome(
            PlayerRouteOutcomeKind kind,
            bool confirmedUnsent = false,
            int httpStatusCode = 0)
        {
            Kind = kind;
            ConfirmedUnsent = confirmedUnsent;
            HttpStatusCode = httpStatusCode;
        }

        public static PlayerRouteOutcome Succeeded(int httpStatusCode = 200)
        {
            return new PlayerRouteOutcome(PlayerRouteOutcomeKind.Succeeded, false, httpStatusCode);
        }

        public static PlayerRouteOutcome TransportError(bool confirmedUnsent)
        {
            return new PlayerRouteOutcome(PlayerRouteOutcomeKind.TransportError, confirmedUnsent, 0);
        }

        public static PlayerRouteOutcome Timeout(bool confirmedUnsent = false)
        {
            return new PlayerRouteOutcome(PlayerRouteOutcomeKind.Timeout, confirmedUnsent, 0);
        }

        public static PlayerRouteOutcome EdgeFault(int httpStatusCode = 0, bool confirmedUnsent = false)
        {
            return new PlayerRouteOutcome(PlayerRouteOutcomeKind.EdgeFault, confirmedUnsent, httpStatusCode);
        }

        public static PlayerRouteOutcome EdgeChallenge(int httpStatusCode = 403)
        {
            return new PlayerRouteOutcome(PlayerRouteOutcomeKind.EdgeChallenge, true, httpStatusCode);
        }

        public static PlayerRouteOutcome OriginOrUnknown5xx(int httpStatusCode = 500)
        {
            return new PlayerRouteOutcome(PlayerRouteOutcomeKind.OriginOrUnknown5xx, false, httpStatusCode);
        }

        public static PlayerRouteOutcome RateLimited429()
        {
            return new PlayerRouteOutcome(PlayerRouteOutcomeKind.RateLimited429, false, 429);
        }

        public static PlayerRouteOutcome PayloadTooLarge413()
        {
            return new PlayerRouteOutcome(PlayerRouteOutcomeKind.PayloadTooLarge413, false, 413);
        }

        public static PlayerRouteOutcome BusinessRejection(int httpStatusCode = 400)
        {
            return new PlayerRouteOutcome(PlayerRouteOutcomeKind.BusinessRejection, false, httpStatusCode);
        }

        public static PlayerRouteOutcome Cancelled()
        {
            return new PlayerRouteOutcome(PlayerRouteOutcomeKind.Cancelled, false, 0);
        }
    }

    public readonly struct PlayerRouteSelection
    {
        internal long SelectorId { get; }
        internal long AttemptId { get; }

        public string Service { get; }
        public string Operation { get; }
        public PlayerRouteReplayPolicy ReplayPolicy { get; }
        public PlayerRouteLane Lane { get; }
        public PlayerRouteLane PreferredLane { get; }
        public Uri Origin { get; }
        public int AttemptNumber { get; }
        public long NetworkGeneration { get; }
        public bool IsRecoveryProbe { get; }

        public bool IsValid => AttemptId > 0 && Origin != null && !string.IsNullOrEmpty(Service);

        internal PlayerRouteSelection(
            long selectorId,
            long attemptId,
            string service,
            string operation,
            PlayerRouteReplayPolicy replayPolicy,
            PlayerRouteLane lane,
            PlayerRouteLane preferredLane,
            Uri origin,
            int attemptNumber,
            long networkGeneration,
            bool isRecoveryProbe)
        {
            SelectorId = selectorId;
            AttemptId = attemptId;
            Service = service;
            Operation = operation;
            ReplayPolicy = replayPolicy;
            Lane = lane;
            PreferredLane = preferredLane;
            Origin = origin;
            AttemptNumber = attemptNumber;
            NetworkGeneration = networkGeneration;
            IsRecoveryProbe = isRecoveryProbe;
        }
    }
}
