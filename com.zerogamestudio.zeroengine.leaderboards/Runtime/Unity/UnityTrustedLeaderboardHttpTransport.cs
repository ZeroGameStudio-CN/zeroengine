using System;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine.Networking;
using ZeroEngine.Leaderboards.Catalog;
using ZeroEngine.Leaderboards.Trusted;
using ZeroEngine.PlayerRouting;
using ZeroEngine.PlayerRouting.Unity;

namespace ZeroEngine.Leaderboards.Unity
{
    /// <summary>
    /// Unified Unity HTTP transport for trusted leaderboard runs, batches, and status queries.
    /// Built on <see cref="UnityPlayerRouteHttpExecutor"/> and <see cref="PlayerRoutingHub"/>
    /// with zero UniTask dependency, C1 origin/business classification, redirectLimit=0, and
    /// bounded 32 KiB responses.
    /// </summary>
    public sealed class UnityTrustedLeaderboardHttpTransport : ITrustedLeaderboardRunTransport, ITrustedLeaderboardRunBatchTransport, IDisposable
    {
        public const int DefaultRequestTimeoutSeconds = 15;
        public const int MaxRunResponseBytes = 32768;
        public const string DefaultRoomFlowHeaderName = "X-POB-Room-Flow";

        private static readonly string[] RunResponseHeaders =
        {
            "Content-Type",
            "cf-mitigated",
            TrustedLeaderboardRequestRejected.OriginHeaderName
        };

        private readonly string endpoint;
        private readonly string roomFlowHeaderName;
        private readonly int timeoutSeconds;
        private readonly PlayerRouteSelector routeSelectorOverride;
        private readonly UnityWebRequestCatalogTransport catalogTransport;
        private int disposed;

        public string Endpoint => endpoint;
        public UnityWebRequestCatalogTransport CatalogTransport => catalogTransport;
        public PlayerRouteSelector RouteSelector => routeSelectorOverride ?? PlayerRoutingHub.GetSelector();

        public UnityTrustedLeaderboardHttpTransport(
            string endpoint,
            string directOrigin = null,
            string edgeOrigin = null,
            PlayerRouteSelector routeSelector = null,
            string roomFlowHeaderName = DefaultRoomFlowHeaderName,
            int timeoutSeconds = DefaultRequestTimeoutSeconds,
            string legacyRoutingSourceName = "LeaderboardTrust")
        {
            this.endpoint = LeaderboardCatalogValidator.NormalizeHttpsEndpoint(endpoint);
            if (string.IsNullOrEmpty(this.endpoint))
                throw new ArgumentException("Leaderboard endpoint must use HTTPS without userinfo, query, or fragment.", nameof(endpoint));
            if (timeoutSeconds < 1 || timeoutSeconds > 120)
                throw new ArgumentOutOfRangeException(nameof(timeoutSeconds), "Timeout must be in [1, 120] seconds.");

            this.roomFlowHeaderName = string.IsNullOrWhiteSpace(roomFlowHeaderName)
                ? DefaultRoomFlowHeaderName
                : roomFlowHeaderName.Trim();
            this.timeoutSeconds = timeoutSeconds;
            routeSelectorOverride = routeSelector;

            if (routeSelectorOverride == null &&
                !string.IsNullOrWhiteSpace(directOrigin) &&
                !string.IsNullOrWhiteSpace(edgeOrigin) &&
                Uri.TryCreate(this.endpoint, UriKind.Absolute, out Uri logicalUri))
            {
                PlayerRoutingHub.TryConfigureFromLegacyIfUnconfigured(
                    directOrigin,
                    edgeOrigin,
                    new[] { logicalUri.GetLeftPart(UriPartial.Authority) },
                    sourceName: legacyRoutingSourceName);
            }

            catalogTransport = new UnityWebRequestCatalogTransport(this.endpoint, routeSelector: routeSelectorOverride);
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref disposed, 1);
            catalogTransport.Dispose();
        }

        public Task<LeaderboardRunReceipt> StartAsync(LeaderboardRunStart start, CancellationToken cancellationToken)
        {
            return RequestAsync(
                "/v1/runs",
                TrustedLeaderboardJson.SerializeStartWire(start),
                token: null,
                cancellationToken,
                start?.roomFlowVersion ?? 0);
        }

        public Task<LeaderboardRunReceipt> SendAsync(
            string runId,
            string token,
            LeaderboardRunEvent progress,
            CancellationToken cancellationToken)
        {
            return RequestAsync(
                "/v1/runs/" + runId + "/events",
                TrustedLeaderboardJson.SerializeProgressWire(progress),
                token,
                cancellationToken);
        }

        public Task<LeaderboardRunReceipt> StatusAsync(
            string runId,
            string token,
            CancellationToken cancellationToken)
        {
            return RequestAsync(
                "/v1/runs/" + runId,
                body: null,
                token,
                cancellationToken);
        }

        public Task<LeaderboardRunReceipt> SendBatchAsync(
            string runId,
            string token,
            LeaderboardRunBatch batch,
            CancellationToken cancellationToken)
        {
            return RequestAsync(
                "/v1/runs/" + runId + "/batches",
                TrustedLeaderboardJson.SerializeBatchWire(batch),
                token,
                cancellationToken);
        }

        public string ResolveRequestUrl(string path, PlayerRouteSelection selection)
        {
            string logicalUrl = endpoint + path;
            PlayerRouteSelector activeSelector = RouteSelector;
            if (activeSelector != null && selection.IsValid &&
                Uri.TryCreate(logicalUrl, UriKind.Absolute, out Uri uri) &&
                activeSelector.TryRewriteUri(uri, selection, out Uri rewritten))
            {
                return rewritten.AbsoluteUri;
            }
            return logicalUrl;
        }

        public UnityWebRequest CreateRequest(string path, string body, string token, int roomFlowVersion)
        {
            return CreateRequestCore(path, body, token, roomFlowVersion, null, timeoutSeconds);
        }

        public static PlayerRouteOutcome ClassifyRunAttempt(PlayerRouteHttpAttemptSnapshot snapshot)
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
            if (status >= 400)
            {
                string responseBody = snapshot.BodyText;
                string contentType = snapshot.GetHeader("Content-Type");
                string originHeader = snapshot.GetHeader(TrustedLeaderboardRequestRejected.OriginHeaderName);
                var rejected = TrustedLeaderboardRequestRejected.FromResponse(status, responseBody, contentType, originHeader);
                return PlayerRouteHttpOutcomeClassifier.Classify(
                    transportFailed: true,
                    timedOut: snapshot.TimedOut,
                    cancelled: false,
                    httpStatusCode: status,
                    contentType: contentType,
                    responseBody: responseBody,
                    cfMitigatedHeader: snapshot.GetHeader("cf-mitigated"),
                    hasVerifiedOriginMarker: rejected.HasVerifiedOriginHeader,
                    hasKnownOriginCode: rejected.HasKnownOriginCode,
                    confirmedUnsent: false);
            }

            if (status >= 300 && status < 400)
                return PlayerRouteOutcome.EdgeFault(status, confirmedUnsent: true);

            if (snapshot.WebRequestResult != UnityWebRequest.Result.Success)
            {
                return PlayerRouteHttpOutcomeClassifier.Classify(
                    transportFailed: true,
                    timedOut: snapshot.TimedOut,
                    cancelled: false,
                    httpStatusCode: 0,
                    confirmedUnsent: snapshot.ConfirmedUnsent);
            }

            return PlayerRouteOutcome.Succeeded(status);
        }

        private UnityWebRequest CreateRequestCore(
            string path,
            string body,
            string token,
            int roomFlowVersion,
            string resolvedUrlOverride,
            int attemptTimeoutSeconds)
        {
            string targetUrl = resolvedUrlOverride;
            if (string.IsNullOrEmpty(targetUrl))
            {
                PlayerRouteSelector activeSelector = RouteSelector;
                if (activeSelector != null)
                {
                    var previewPolicy = body == null
                        ? PlayerRouteReplayPolicy.ReadOnlyIdempotent
                        : PlayerRouteReplayPolicy.WriteWithSharedIdempotency;
                    var previewSelection = activeSelector.Select(
                        PlayerRoutingHub.BuildServiceKey("leaderboard_runs"),
                        ResolveOperationName(path, body),
                        previewPolicy);
                    targetUrl = ResolveRequestUrl(path, previewSelection);
                }
                else
                {
                    targetUrl = endpoint + path;
                }
            }

            var request = new UnityWebRequest(targetUrl, body == null ? UnityWebRequest.kHttpVerbGET : UnityWebRequest.kHttpVerbPOST);
            request.downloadHandler = new BoundedByteDownloadHandler(MaxRunResponseBytes);
            request.timeout = Math.Max(1, attemptTimeoutSeconds);
            request.redirectLimit = 0;
            if (body != null)
            {
                request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body));
                request.SetRequestHeader("Content-Type", "application/json");
            }
            if (token != null)
                request.SetRequestHeader("Authorization", "Bearer " + token);
            if (roomFlowVersion != 0)
                request.SetRequestHeader(roomFlowHeaderName, roomFlowVersion.ToString(CultureInfo.InvariantCulture));
            return request;
        }

        private static string ResolveOperationName(string path, string body)
        {
            if (body == null)
                return "run_status";
            if (string.Equals(path, "/v1/runs", StringComparison.Ordinal))
                return "run_start";
            if (path != null && path.EndsWith("/batches", StringComparison.Ordinal))
                return "run_batch";
            return "run_event";
        }

        private async Task<LeaderboardRunReceipt> RequestAsync(
            string path,
            string body,
            string token,
            CancellationToken cancellationToken,
            int roomFlowVersion = 0)
        {
            var policy = body == null
                ? PlayerRouteReplayPolicy.ReadOnlyIdempotent
                : PlayerRouteReplayPolicy.WriteWithSharedIdempotency;
            var spec = new PlayerRouteHttpRequestSpec
            {
                Mode = PlayerRouteMode.Routed,
                Service = "leaderboard_runs",
                Operation = ResolveOperationName(path, body),
                LogicalUrl = endpoint + path,
                ReplayPolicy = policy,
                TotalBudget = TimeSpan.FromSeconds(timeoutSeconds),
                MaxResponseBytes = MaxRunResponseBytes,
                MinAttemptTimeoutSeconds = 1,
                MaxAttemptTimeoutSeconds = timeoutSeconds,
                SelectorOverride = routeSelectorOverride,
                UseHubSelectorWhenOverrideIsNull = true,
                IsDisposedCheck = () => Volatile.Read(ref disposed) != 0,
                CaptureResponseHeaders = RunResponseHeaders,
                RequestFactory = ctx => CreateRequestCore(path, body, token, roomFlowVersion, ctx.ResolvedUrl, ctx.AttemptTimeoutSeconds),
                OutcomeClassifier = ClassifyRunAttempt
            };

            PlayerRouteHttpResponse response = await UnityPlayerRouteHttpExecutor
                .ExecuteAsync(spec, cancellationToken)
                .ConfigureAwait(false);

            if (response.ExceededResponseLimit)
                throw new InvalidOperationException("Invalid leaderboard response size.");

            if (response.HttpStatusCode >= 400)
                throw TrustedLeaderboardRequestRejected.FromResponse(
                    response.HttpStatusCode,
                    response.BodyText,
                    response.GetHeader("Content-Type"),
                    response.GetHeader(TrustedLeaderboardRequestRejected.OriginHeaderName));

            if (!response.IsTransportSuccess || (response.HttpStatusCode >= 300 && response.HttpStatusCode < 400))
                throw new TrustedLeaderboardTransportFailure(response.TimedOut);

            return TrustedLeaderboardJson.ParseReceipt(response.BodyText);
        }
    }
}
