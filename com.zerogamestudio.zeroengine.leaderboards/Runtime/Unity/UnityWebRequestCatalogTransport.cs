using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;
using ZeroEngine.Leaderboards.Catalog;
using ZeroEngine.PlayerRouting;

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
    /// Unauthenticated, streaming-bounded UnityWebRequest catalog transport with strict Unity main-thread
    /// ownership, single completion gate, single-owner native disposal, and reload/exit teardown.
    /// </summary>
    public sealed class UnityWebRequestCatalogTransport : ILeaderboardCatalogTransport, IDisposable
    {
        public const int DefaultTimeoutSeconds = 6;
        public const int MinTimeoutSeconds = 1;
        public const int MaxTimeoutSeconds = 30;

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
            if (Volatile.Read(ref disposed) != 0 || UnityCatalogMainThreadDispatcher.IsShuttingDown)
                return LeaderboardCatalogFetchResult.Failed("transport_disposed");
            if (cancellationToken.IsCancellationRequested || transportLifetime.IsCancellationRequested)
            {
                cancellationToken.ThrowIfCancellationRequested();
                transportLifetime.ThrowIfCancellationRequested();
            }

            if (routeSelector == null)
            {
                var single = new MainThreadCatalogFetch(this, channel, etag, cancellationToken, null, timeoutSeconds);
                single.Start();
                var singleAttempt = await single.Task.ConfigureAwait(false);
                return singleAttempt.Result;
            }

            var stopwatch = Stopwatch.StartNew();
            TimeSpan totalBudget = TimeSpan.FromSeconds(timeoutSeconds);
            PlayerRouteSelection selection = routeSelector.Select(
                "leaderboards",
                "catalog",
                PlayerRouteReplayPolicy.ReadOnlyIdempotent);

            for (int i = 0; i < PlayerRouteSelector.MaxPhysicalAttemptsPerRound; i++)
            {
                TimeSpan remaining = totalBudget - stopwatch.Elapsed;
                int attemptTimeout = Math.Max(1, (int)Math.Ceiling(Math.Max(1d, remaining.TotalSeconds)));
                string resolvedUrl = ResolveCatalogUrl(channel, selection);

                MainThreadCatalogFetch.FetchAttempt attemptResult;
                try
                {
                    var fetch = new MainThreadCatalogFetch(this, channel, etag, cancellationToken, resolvedUrl, attemptTimeout);
                    fetch.Start();
                    attemptResult = await fetch.Task.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    routeSelector.Report(selection, PlayerRouteOutcome.Cancelled());
                    throw;
                }

                if (attemptResult.Result.Status == LeaderboardCatalogFetchStatus.Updated ||
                    attemptResult.Result.Status == LeaderboardCatalogFetchStatus.NotModified)
                {
                    routeSelector.Report(selection, attemptResult.Outcome);
                    return attemptResult.Result;
                }

                TimeSpan afterAttemptBudget = totalBudget - stopwatch.Elapsed;
                if (routeSelector.TryFailover(selection, attemptResult.Outcome, afterAttemptBudget, out PlayerRouteSelection nextSelection))
                {
                    selection = nextSelection;
                    continue;
                }

                return attemptResult.Result;
            }

            return LeaderboardCatalogFetchResult.Failed("route_attempts_exhausted");
        }

        internal string ResolveCatalogUrl(string channel, PlayerRouteSelection selection)
        {
            string logicalUrl = endpoint + "/v1/catalog/" + channel;
            if (routeSelector != null && selection.IsValid && Uri.TryCreate(logicalUrl, UriKind.Absolute, out Uri uri) &&
                routeSelector.TryRewriteUri(uri, selection, out Uri rewritten))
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
                if (routeSelector != null)
                {
                    var previewSelection = routeSelector.Select("leaderboards", "catalog", PlayerRouteReplayPolicy.ReadOnlyIdempotent);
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

        private sealed class MainThreadCatalogFetch
        {
            internal readonly struct FetchAttempt
            {
                public LeaderboardCatalogFetchResult Result { get; }
                public PlayerRouteOutcome Outcome { get; }

                public FetchAttempt(LeaderboardCatalogFetchResult result, PlayerRouteOutcome outcome)
                {
                    Result = result;
                    Outcome = outcome;
                }
            }

            private readonly UnityWebRequestCatalogTransport owner;
            private readonly string channel;
            private readonly string etag;
            private readonly CancellationToken callerToken;
            private readonly string resolvedUrl;
            private readonly int attemptTimeoutSeconds;
            private readonly TaskCompletionSource<FetchAttempt> tcs =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            private UnityWebRequest request;
            private BoundedUtf8DownloadHandler handler;
            private UnityWebRequestAsyncOperation operation;
            private CancellationTokenRegistration callerReg;
            private CancellationTokenRegistration lifetimeReg;
            private CancellationTokenRegistration exitReg;
            private Action teardownCallback;
            private int cancelRequested;
            private int teardownRequested;
            private int completed;

            public Task<FetchAttempt> Task => tcs.Task;

            public MainThreadCatalogFetch(
                UnityWebRequestCatalogTransport owner,
                string channel,
                string etag,
                CancellationToken callerToken,
                string resolvedUrl,
                int attemptTimeoutSeconds)
            {
                this.owner = owner;
                this.channel = channel;
                this.etag = etag;
                this.callerToken = callerToken;
                this.resolvedUrl = resolvedUrl;
                this.attemptTimeoutSeconds = attemptTimeoutSeconds;
            }

            public void Start()
            {
                if (!UnityCatalogMainThreadDispatcher.TryPostToMainThread(StartOnMainThread))
                {
                    if (Interlocked.Exchange(ref completed, 1) == 0)
                        tcs.TrySetResult(new FetchAttempt(
                            LeaderboardCatalogFetchResult.Failed("main_thread_unavailable"),
                            PlayerRouteOutcome.Cancelled()));
                }
            }

            private void StartOnMainThread()
            {
                if (Volatile.Read(ref completed) != 0)
                    return;

                if (Volatile.Read(ref owner.disposed) != 0 || UnityCatalogMainThreadDispatcher.IsShuttingDown)
                {
                    CompleteOnMainThread(LeaderboardCatalogFetchResult.Failed("transport_disposed"), PlayerRouteOutcome.Cancelled(), cancelled: false);
                    return;
                }
                if (callerToken.IsCancellationRequested || owner.transportLifetime.IsCancellationRequested)
                {
                    CompleteOnMainThread(null, PlayerRouteOutcome.Cancelled(), cancelled: true);
                    return;
                }

                teardownCallback = HandleTeardownOnMainThread;
                if (!UnityCatalogMainThreadDispatcher.RegisterTeardown(teardownCallback))
                {
                    CompleteOnMainThread(LeaderboardCatalogFetchResult.Failed("transport_disposed"), PlayerRouteOutcome.Cancelled(), cancelled: false);
                    return;
                }

                try
                {
                    request = owner.CreateCatalogRequest(channel, etag, resolvedUrl, attemptTimeoutSeconds);
                    handler = (BoundedUtf8DownloadHandler)request.downloadHandler;
                    operation = request.SendWebRequest();
                }
                catch (Exception)
                {
                    CompleteOnMainThread(
                        LeaderboardCatalogFetchResult.Failed("request_start_failed"),
                        PlayerRouteOutcome.TransportError(confirmedUnsent: true),
                        cancelled: false);
                    return;
                }

                // Register cancellation signals that only notify the main-thread owner (never dispose on background threads).
                if (callerToken.CanBeCanceled)
                    callerReg = callerToken.Register(static state => ((MainThreadCatalogFetch)state).RequestCancelFromAnyThread(), this);
                if (owner.transportLifetime.CanBeCanceled)
                    lifetimeReg = owner.transportLifetime.Register(static state => ((MainThreadCatalogFetch)state).RequestCancelFromAnyThread(), this);
                var appExit = Application.exitCancellationToken;
                if (appExit.CanBeCanceled)
                    exitReg = appExit.Register(static state => ((MainThreadCatalogFetch)state).RequestCancelFromAnyThread(), this);

                if (Volatile.Read(ref completed) != 0)
                    return;

                if (operation.isDone)
                {
                    HandleOperationCompletedOnMainThread(operation);
                }
                else
                {
                    operation.completed += HandleOperationCompletedOnMainThread;
                }
            }

            private void RequestCancelFromAnyThread()
            {
                if (Volatile.Read(ref completed) != 0) return;
                if (!UnityCatalogMainThreadDispatcher.TryPostToMainThread(CancelOnMainThread))
                {
                    // If the main loop is already gone, fail-close the task without touching native objects off-thread.
                    if (Interlocked.Exchange(ref completed, 1) == 0)
                        tcs.TrySetCanceled();
                }
            }

            private void CancelOnMainThread()
            {
                if (Volatile.Read(ref completed) != 0) return;
                Interlocked.Exchange(ref cancelRequested, 1);
                try { request?.Abort(); } catch (Exception) { }
                CompleteOnMainThread(null, PlayerRouteOutcome.Cancelled(), cancelled: true);
            }

            private void HandleTeardownOnMainThread()
            {
                if (Volatile.Read(ref completed) != 0) return;
                Interlocked.Exchange(ref teardownRequested, 1);
                try { request?.Abort(); } catch (Exception) { }
                CompleteOnMainThread(LeaderboardCatalogFetchResult.Failed("lifecycle_teardown"), PlayerRouteOutcome.Cancelled(), cancelled: false);
            }

            private void HandleOperationCompletedOnMainThread(AsyncOperation _)
            {
                if (Volatile.Read(ref completed) != 0) return;
                if (Volatile.Read(ref cancelRequested) != 0)
                {
                    CompleteOnMainThread(null, PlayerRouteOutcome.Cancelled(), cancelled: true);
                    return;
                }
                if (Volatile.Read(ref teardownRequested) != 0)
                {
                    CompleteOnMainThread(LeaderboardCatalogFetchResult.Failed("lifecycle_teardown"), PlayerRouteOutcome.Cancelled(), cancelled: false);
                    return;
                }
                var attempt = BuildResultOnMainThread();
                CompleteOnMainThread(attempt.Result, attempt.Outcome, cancelled: false);
            }

            private FetchAttempt BuildResultOnMainThread()
            {
                if (request == null || handler == null)
                    return new FetchAttempt(LeaderboardCatalogFetchResult.Failed("request_missing"), PlayerRouteOutcome.Cancelled());

                int status = (int)request.responseCode;
                string contentType = request.GetResponseHeader("Content-Type");
                string cfMitigated = request.GetResponseHeader("cf-mitigated");
                string originHeader = request.GetResponseHeader("X-ZGS-Leaderboard-Origin");
                bool hasOriginMarker = string.Equals(originHeader?.Trim(), "v1", StringComparison.Ordinal);
                bool timedOut = request.error?.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    request.error?.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0;
                handler.TryDecodeUtf8Strict(out string bodyPreview);

                if (handler.ExceededLimit)
                    return new FetchAttempt(LeaderboardCatalogFetchResult.Failed("body_too_large", status), PlayerRouteOutcome.PayloadTooLarge413());
                if (status == 304)
                {
                    string respETag = request.GetResponseHeader("ETag");
                    return new FetchAttempt(
                        LeaderboardCatalogFetchResult.NotModified(
                            LeaderboardCatalogValidator.IsValidSingleEntityTag(respETag) ? respETag : null,
                            304),
                        PlayerRouteOutcome.Succeeded(304));
                }
                if (status == 429)
                    return new FetchAttempt(LeaderboardCatalogFetchResult.Failed("rate_limited", 429), PlayerRouteOutcome.RateLimited429());
                if (status >= 300 && status < 400)
                    return new FetchAttempt(LeaderboardCatalogFetchResult.Failed("redirect_rejected", status), PlayerRouteOutcome.EdgeFault(status, confirmedUnsent: true));
                if (status >= 400)
                {
                    var outcome = PlayerRouteHttpOutcomeClassifier.Classify(
                        transportFailed: true,
                        timedOut: timedOut,
                        cancelled: false,
                        httpStatusCode: status,
                        contentType: contentType,
                        responseBody: bodyPreview,
                        cfMitigatedHeader: cfMitigated,
                        hasVerifiedOriginMarker: hasOriginMarker,
                        hasKnownOriginCode: false,
                        confirmedUnsent: false);
                    return new FetchAttempt(LeaderboardCatalogFetchResult.Failed("http_" + status, status), outcome);
                }
                if (request.result != UnityWebRequest.Result.Success)
                {
                    var outcome = PlayerRouteHttpOutcomeClassifier.Classify(
                        transportFailed: true,
                        timedOut: timedOut,
                        cancelled: false,
                        httpStatusCode: 0,
                        confirmedUnsent: !timedOut);
                    return new FetchAttempt(LeaderboardCatalogFetchResult.Failed("network_error", status), outcome);
                }
                if (status != 200)
                    return new FetchAttempt(LeaderboardCatalogFetchResult.Failed("unexpected_status_" + status, status), PlayerRouteOutcome.OriginOrUnknown5xx(status));

                if (!handler.TryDecodeUtf8Strict(out string body))
                    return new FetchAttempt(LeaderboardCatalogFetchResult.Failed("invalid_utf8", status), PlayerRouteOutcome.OriginOrUnknown5xx(status));

                string etagHeader = request.GetResponseHeader("ETag");
                string safeETag = LeaderboardCatalogValidator.IsValidSingleEntityTag(etagHeader) ? etagHeader : null;
                return new FetchAttempt(LeaderboardCatalogFetchResult.UpdatedRawJson(body, safeETag, 200), PlayerRouteOutcome.Succeeded(200));
            }

            private void CompleteOnMainThread(LeaderboardCatalogFetchResult result, PlayerRouteOutcome outcome, bool cancelled)
            {
                if (Interlocked.Exchange(ref completed, 1) != 0)
                    return;

                if (operation != null)
                {
                    try { operation.completed -= HandleOperationCompletedOnMainThread; } catch (Exception) { }
                    operation = null;
                }
                if (teardownCallback != null)
                {
                    UnityCatalogMainThreadDispatcher.UnregisterTeardown(teardownCallback);
                    teardownCallback = null;
                }

                try { callerReg.Dispose(); } catch (Exception) { }
                try { lifetimeReg.Dispose(); } catch (Exception) { }
                try { exitReg.Dispose(); } catch (Exception) { }

                if (request != null)
                {
                    try { request.Dispose(); } catch (Exception) { }
                    request = null;
                    handler = null;
                }

                if (cancelled)
                {
                    if (callerToken.IsCancellationRequested)
                        tcs.TrySetCanceled(callerToken);
                    else
                        tcs.TrySetCanceled();
                }
                else
                {
                    tcs.TrySetResult(new FetchAttempt(result ?? LeaderboardCatalogFetchResult.Failed("unknown_failure"), outcome));
                }
            }
        }

        internal sealed class BoundedUtf8DownloadHandler : DownloadHandlerScript
        {
            private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            private readonly int maxBytes;
            private byte[] storage;
            private int written;

            public bool ExceededLimit { get; private set; }

            public BoundedUtf8DownloadHandler(int maxBytes) : base(new byte[4096])
            {
                if (maxBytes <= 0)
                    throw new ArgumentOutOfRangeException(nameof(maxBytes));
                this.maxBytes = maxBytes;
                storage = new byte[Math.Min(4096, maxBytes)];
            }

            protected override bool ReceiveData(byte[] data, int dataLength)
            {
                if (data == null || dataLength <= 0)
                    return true;
                if (ExceededLimit)
                    return false;
                // Check exact remaining capacity before copying; never trust Content-Length or retain Unity's buffer.
                if (dataLength > maxBytes - written)
                {
                    ExceededLimit = true;
                    written = 0;
                    return false;
                }
                int needed = written + dataLength;
                if (needed > storage.Length)
                {
                    int capacity = storage.Length;
                    while (capacity < needed)
                        capacity = (int)Math.Min((long)maxBytes, (long)capacity * 2);
                    Array.Resize(ref storage, capacity);
                }
                Buffer.BlockCopy(data, 0, storage, written, dataLength);
                written = needed;
                return true;
            }

            protected override byte[] GetData()
            {
                if (ExceededLimit || written == 0) return Array.Empty<byte>();
                var copy = new byte[written];
                Buffer.BlockCopy(storage, 0, copy, 0, written);
                return copy;
            }

            protected override string GetText() => TryDecodeUtf8Strict(out string text) ? text : string.Empty;

            internal bool TryDecodeUtf8Strict(out string text)
            {
                text = string.Empty;
                if (ExceededLimit)
                    return false;
                if (written == 0)
                    return true;
                try
                {
                    text = StrictUtf8.GetString(storage, 0, written);
                    return true;
                }
                catch (DecoderFallbackException)
                {
                    return false;
                }
            }
        }
    }
}
