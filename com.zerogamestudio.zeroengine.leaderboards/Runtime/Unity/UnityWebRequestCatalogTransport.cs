using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;
using ZeroEngine.Leaderboards.Catalog;
using ZeroEngine.PlayerRouting;
using ZeroEngine.PlayerRouting.Unity;

namespace ZeroEngine.Leaderboards.Unity
{
    public static class UnityCatalogDefaults
    {
        public static string GetCacheDirectory(string subfolder = "LeaderboardCatalog")
        {
            if (string.IsNullOrWhiteSpace(subfolder))
                throw new ArgumentException("Cache subfolder is required.", nameof(subfolder));
            return Path.Combine(Application.persistentDataPath, subfolder);
        }
    }

    /// <summary>
    /// Unauthenticated, streaming-bounded UnityWebRequest catalog transport backed by the shared
    /// UnityPlayerRouteHttpExecutor and PlayerRoutingHub.
    /// </summary>
    public sealed class UnityWebRequestCatalogTransport : ILeaderboardCatalogTransport, IDisposable
    {
        public const int DefaultTimeoutSeconds = 6;
        public const int MinTimeoutSeconds = 1;
        public const int MaxTimeoutSeconds = 30;
        public const string OriginHeaderName = "X-ZGS-Leaderboard-Origin";

        private static readonly string[] CatalogResponseHeaders =
        {
            "Content-Type",
            "ETag",
            "cf-mitigated",
            OriginHeaderName
        };

        private readonly string endpoint;
        private readonly int timeoutSeconds;
        private readonly int maxResponseBytes;
        private readonly CancellationToken transportLifetime;
        private readonly PlayerRouteSelector routeSelector;
        private int disposed;

        public UnityWebRequestCatalogTransport(
            string endpoint,
            int timeoutSeconds = DefaultTimeoutSeconds,
            int maxResponseBytes = LeaderboardCatalogValidator.MaxCatalogBytes,
            CancellationToken transportLifetime = default,
            PlayerRouteSelector routeSelector = null)
        {
            this.endpoint = LeaderboardCatalogValidator.NormalizeHttpsEndpoint(endpoint);
            if (string.IsNullOrEmpty(this.endpoint))
                throw new ArgumentException("Endpoint must be a valid https:// URL without userinfo, query, or fragment.", nameof(endpoint));
            if (timeoutSeconds < MinTimeoutSeconds || timeoutSeconds > MaxTimeoutSeconds)
                throw new ArgumentOutOfRangeException(nameof(timeoutSeconds), $"Timeout must be in [{MinTimeoutSeconds}, {MaxTimeoutSeconds}] seconds.");
            if (maxResponseBytes < 512 || maxResponseBytes > LeaderboardCatalogValidator.MaxCatalogBytes)
                throw new ArgumentOutOfRangeException(nameof(maxResponseBytes), $"MaxResponseBytes must be in [512, {LeaderboardCatalogValidator.MaxCatalogBytes}].");
            this.timeoutSeconds = timeoutSeconds;
            this.maxResponseBytes = maxResponseBytes;
            this.transportLifetime = transportLifetime;
            this.routeSelector = routeSelector;
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref disposed, 1);
        }

        public async Task<LeaderboardCatalogFetchResult> FetchCatalogAsync(
            string channel,
            string etag,
            CancellationToken cancellationToken = default)
        {
            if (!LeaderboardCatalogChannel.IsValid(channel))
                return LeaderboardCatalogFetchResult.Failed("invalid_channel");
            if (Volatile.Read(ref disposed) != 0 || PlayerRoutingMainThreadDispatcher.IsShuttingDown)
                return LeaderboardCatalogFetchResult.Failed("transport_disposed");
            if (cancellationToken.IsCancellationRequested || transportLifetime.IsCancellationRequested)
            {
                cancellationToken.ThrowIfCancellationRequested();
                transportLifetime.ThrowIfCancellationRequested();
            }

            var spec = new PlayerRouteHttpRequestSpec
            {
                Mode = PlayerRouteMode.Routed,
                Service = "leaderboard_catalog",
                Operation = "catalog",
                LogicalUrl = endpoint + "/v1/catalog/" + channel,
                ReplayPolicy = PlayerRouteReplayPolicy.ReadOnlyIdempotent,
                TotalBudget = TimeSpan.FromSeconds(timeoutSeconds),
                MaxResponseBytes = maxResponseBytes,
                MinAttemptTimeoutSeconds = 1,
                MaxAttemptTimeoutSeconds = MaxTimeoutSeconds,
                SelectorOverride = routeSelector,
                UseHubSelectorWhenOverrideIsNull = true,
                LifetimeToken = transportLifetime,
                IsDisposedCheck = () => Volatile.Read(ref disposed) != 0,
                CaptureResponseHeaders = CatalogResponseHeaders,
                RequestFactory = ctx => CreateCatalogRequest(channel, etag, ctx.ResolvedUrl, ctx.AttemptTimeoutSeconds),
                OutcomeClassifier = ClassifyCatalogAttempt
            };

            PlayerRouteHttpResponse response = await UnityPlayerRouteHttpExecutor
                .ExecuteAsync(spec, cancellationToken)
                .ConfigureAwait(false);

            return MapResponseToCatalogResult(response);
        }

        internal string ResolveCatalogUrl(string channel, PlayerRouteSelection selection)
        {
            string logicalUrl = endpoint + "/v1/catalog/" + channel;
            PlayerRouteSelector activeSelector = routeSelector ?? PlayerRoutingHub.GetSelector();
            if (activeSelector != null && selection.IsValid && Uri.TryCreate(logicalUrl, UriKind.Absolute, out Uri uri) &&
                activeSelector.TryRewriteUri(uri, selection, out Uri rewritten))
            {
                return rewritten.AbsoluteUri;
            }

            return logicalUrl;
        }

        internal UnityWebRequest CreateCatalogRequest(
            string channel,
            string etag,
            string resolvedUrlOverride = null,
            int? timeoutSecondsOverride = null)
        {
            if (!LeaderboardCatalogChannel.IsValid(channel))
                throw new ArgumentException("Catalog channel must be 'production' or 'test'.", nameof(channel));
            string targetUrl = resolvedUrlOverride;
            if (string.IsNullOrEmpty(targetUrl))
            {
                PlayerRouteSelector activeSelector = routeSelector ?? PlayerRoutingHub.GetSelector();
                if (activeSelector != null)
                {
                    var previewSelection = activeSelector.Select(
                        PlayerRoutingHub.BuildServiceKey("leaderboard_catalog"),
                        "catalog",
                        PlayerRouteReplayPolicy.ReadOnlyIdempotent);
                    targetUrl = ResolveCatalogUrl(channel, previewSelection);
                }
                else
                {
                    targetUrl = endpoint + "/v1/catalog/" + channel;
                }
            }
            var request = new UnityWebRequest(targetUrl, UnityWebRequest.kHttpVerbGET);
            request.downloadHandler = new BoundedUtf8DownloadHandler(maxResponseBytes);
            request.timeout = timeoutSecondsOverride ?? timeoutSeconds;
            request.redirectLimit = 0;
            request.SetRequestHeader("Accept", "application/json");
            if (LeaderboardCatalogValidator.IsValidSingleEntityTag(etag))
                request.SetRequestHeader("If-None-Match", etag);
            return request;
        }

        private static PlayerRouteOutcome ClassifyCatalogAttempt(PlayerRouteHttpAttemptSnapshot snapshot)
        {
            if (snapshot == null)
                return PlayerRouteOutcome.TransportError(confirmedUnsent: true);
            if (snapshot.TeardownAborted)
                return PlayerRouteOutcome.Cancelled();
            if (snapshot.RequestCreationFailed)
                return PlayerRouteOutcome.TransportError(confirmedUnsent: true);
            if (snapshot.ExceededResponseLimit)
                return PlayerRouteOutcome.PayloadTooLarge413();

            int status = snapshot.HttpStatusCode;
            if (status == 304)
                return PlayerRouteOutcome.Succeeded(304);
            if (status == 429)
                return PlayerRouteOutcome.RateLimited429();
            if (status >= 300 && status < 400)
                return PlayerRouteOutcome.EdgeFault(status, confirmedUnsent: true);

            if (status >= 400)
            {
                string originHeader = snapshot.GetHeader(OriginHeaderName);
                bool hasOriginMarker = string.Equals(originHeader?.Trim(), "v1", StringComparison.Ordinal);
                return PlayerRouteHttpOutcomeClassifier.Classify(
                    transportFailed: true,
                    timedOut: snapshot.TimedOut,
                    cancelled: false,
                    httpStatusCode: status,
                    contentType: snapshot.GetHeader("Content-Type"),
                    responseBody: snapshot.BodyText,
                    cfMitigatedHeader: snapshot.GetHeader("cf-mitigated"),
                    hasVerifiedOriginMarker: hasOriginMarker,
                    hasKnownOriginCode: false,
                    confirmedUnsent: false);
            }

            if (snapshot.WebRequestResult != UnityWebRequest.Result.Success)
            {
                return PlayerRouteHttpOutcomeClassifier.Classify(
                    transportFailed: true,
                    timedOut: snapshot.TimedOut,
                    cancelled: false,
                    httpStatusCode: 0,
                    confirmedUnsent: snapshot.ConfirmedUnsent);
            }

            if (status != 200 || !snapshot.BodyIsValidUtf8)
                return PlayerRouteOutcome.OriginOrUnknown5xx(status);

            return PlayerRouteOutcome.Succeeded(200);
        }

        private static LeaderboardCatalogFetchResult MapResponseToCatalogResult(PlayerRouteHttpResponse response)
        {
            if (response == null)
                return LeaderboardCatalogFetchResult.Failed("request_missing");
            if (response.TeardownAborted)
            {
                string reason = string.IsNullOrEmpty(response.Error) ? "lifecycle_teardown" : response.Error;
                return LeaderboardCatalogFetchResult.Failed(reason);
            }
            if (response.RequestCreationFailed)
                return LeaderboardCatalogFetchResult.Failed("request_start_failed");
            if (response.ExceededResponseLimit)
                return LeaderboardCatalogFetchResult.Failed("body_too_large", response.HttpStatusCode);

            int status = response.HttpStatusCode;
            if (status == 304)
            {
                string respETag = response.GetHeader("ETag");
                return LeaderboardCatalogFetchResult.NotModified(
                    LeaderboardCatalogValidator.IsValidSingleEntityTag(respETag) ? respETag : null,
                    304);
            }
            if (status == 429)
                return LeaderboardCatalogFetchResult.Failed("rate_limited", 429);
            if (status >= 300 && status < 400)
                return LeaderboardCatalogFetchResult.Failed("redirect_rejected", status);
            if (status >= 400)
                return LeaderboardCatalogFetchResult.Failed("http_" + status, status);
            if (!response.IsTransportSuccess)
                return LeaderboardCatalogFetchResult.Failed("network_error", status);
            if (status != 200)
                return LeaderboardCatalogFetchResult.Failed("unexpected_status_" + status, status);
            if (!response.BodyIsValidUtf8)
                return LeaderboardCatalogFetchResult.Failed("invalid_utf8", status);

            string etagHeader = response.GetHeader("ETag");
            string safeETag = LeaderboardCatalogValidator.IsValidSingleEntityTag(etagHeader) ? etagHeader : null;
            return LeaderboardCatalogFetchResult.UpdatedRawJson(response.BodyText, safeETag, 200);
        }

        // Kept as nested type for backwards reflection compatibility in consumer EditMode test suites.
        internal sealed class BoundedUtf8DownloadHandler : BoundedByteDownloadHandler
        {
            public BoundedUtf8DownloadHandler(int maxBytes)
                : base(maxBytes)
            {
            }

            internal new bool TryDecodeUtf8Strict(out string text) => base.TryDecodeUtf8Strict(out text);
        }
    }
}
