using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.Scripting;

namespace ZeroEngine.PlayerRouting.Unity
{
    public readonly struct PlayerRouteHttpAttemptContext
    {
        public string ResolvedUrl { get; }
        public int AttemptTimeoutSeconds { get; }
        public int AttemptNumber { get; }
        public int MaxResponseBytes { get; }
        public PlayerRouteSelection Selection { get; }

        public PlayerRouteHttpAttemptContext(
            string resolvedUrl,
            int attemptTimeoutSeconds,
            int attemptNumber,
            int maxResponseBytes,
            PlayerRouteSelection selection)
        {
            ResolvedUrl = resolvedUrl;
            AttemptTimeoutSeconds = attemptTimeoutSeconds;
            AttemptNumber = attemptNumber;
            MaxResponseBytes = maxResponseBytes;
            Selection = selection;
        }
    }

    public sealed class PlayerRouteHttpAttemptSnapshot
    {
        private static readonly IReadOnlyDictionary<string, string> EmptyHeaders =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public UnityWebRequest.Result WebRequestResult { get; }
        public int HttpStatusCode { get; }
        public string Error { get; }
        public bool TimedOut { get; }
        public bool Stalled { get; }
        public bool ConfirmedUnsent { get; }
        public bool ExceededResponseLimit { get; }
        public bool TeardownAborted { get; }
        public bool RequestCreationFailed { get; }
        public string RequestCreationExceptionType { get; }
        public byte[] BodyBytes { get; }
        public string BodyText { get; }
        public bool BodyIsValidUtf8 { get; }
        public long DownloadedBytes { get; }
        public IReadOnlyDictionary<string, string> Headers { get; }
        public string ResolvedUrl { get; }

        public PlayerRouteHttpAttemptSnapshot(
            UnityWebRequest.Result webRequestResult,
            int httpStatusCode,
            string error = null,
            bool timedOut = false,
            bool stalled = false,
            bool confirmedUnsent = false,
            bool exceededResponseLimit = false,
            bool teardownAborted = false,
            bool requestCreationFailed = false,
            string requestCreationExceptionType = null,
            byte[] bodyBytes = null,
            string bodyText = null,
            bool bodyIsValidUtf8 = true,
            long downloadedBytes = 0,
            IReadOnlyDictionary<string, string> headers = null,
            string resolvedUrl = null)
        {
            WebRequestResult = webRequestResult;
            HttpStatusCode = httpStatusCode;
            Error = error ?? string.Empty;
            TimedOut = timedOut;
            Stalled = stalled;
            ConfirmedUnsent = confirmedUnsent;
            ExceededResponseLimit = exceededResponseLimit;
            TeardownAborted = teardownAborted;
            RequestCreationFailed = requestCreationFailed;
            RequestCreationExceptionType = requestCreationExceptionType ?? string.Empty;
            BodyBytes = bodyBytes ?? Array.Empty<byte>();
            BodyText = bodyText ?? string.Empty;
            BodyIsValidUtf8 = bodyIsValidUtf8;
            DownloadedBytes = downloadedBytes;
            Headers = headers ?? EmptyHeaders;
            ResolvedUrl = resolvedUrl ?? string.Empty;
        }

        public string GetHeader(string name)
        {
            if (string.IsNullOrEmpty(name) || Headers == null)
            {
                return null;
            }

            return Headers.TryGetValue(name, out string value) ? value : null;
        }
    }

    public sealed class PlayerRouteHttpResponse
    {
        public UnityWebRequest.Result WebRequestResult { get; }
        public int HttpStatusCode { get; }
        public string Error { get; }
        public bool TimedOut { get; }
        public bool Stalled { get; }
        public bool ExceededResponseLimit { get; }
        public bool TeardownAborted { get; }
        public bool RequestCreationFailed { get; }
        public string RequestCreationExceptionType { get; }
        public byte[] BodyBytes { get; }
        public string BodyText { get; }
        public bool BodyIsValidUtf8 { get; }
        public long DownloadedBytes { get; }
        public IReadOnlyDictionary<string, string> Headers { get; }
        public PlayerRouteOutcome Outcome { get; }
        public PlayerRouteSelection FinalSelection { get; }
        public string FinalResolvedUrl { get; }
        public int AttemptsMade { get; }

        public bool IsTransportSuccess =>
            WebRequestResult == UnityWebRequest.Result.Success
            && !Stalled
            && !ExceededResponseLimit
            && !TeardownAborted
            && !RequestCreationFailed;

        internal PlayerRouteHttpResponse(
            PlayerRouteHttpAttemptSnapshot snapshot,
            PlayerRouteOutcome outcome,
            PlayerRouteSelection finalSelection,
            int attemptsMade)
        {
            WebRequestResult = snapshot.WebRequestResult;
            HttpStatusCode = snapshot.HttpStatusCode;
            Error = snapshot.Error;
            TimedOut = snapshot.TimedOut;
            Stalled = snapshot.Stalled;
            ExceededResponseLimit = snapshot.ExceededResponseLimit;
            TeardownAborted = snapshot.TeardownAborted;
            RequestCreationFailed = snapshot.RequestCreationFailed;
            RequestCreationExceptionType = snapshot.RequestCreationExceptionType;
            BodyBytes = snapshot.BodyBytes;
            BodyText = snapshot.BodyText;
            BodyIsValidUtf8 = snapshot.BodyIsValidUtf8;
            DownloadedBytes = snapshot.DownloadedBytes;
            Headers = snapshot.Headers;
            Outcome = outcome;
            FinalSelection = finalSelection;
            FinalResolvedUrl = snapshot.ResolvedUrl;
            AttemptsMade = attemptsMade;
        }

        public string GetHeader(string name)
        {
            if (string.IsNullOrEmpty(name) || Headers == null)
            {
                return null;
            }

            return Headers.TryGetValue(name, out string value) ? value : null;
        }
    }

    public sealed class PlayerRouteHttpRequestSpec
    {
        public const int DefaultMaxResponseBytes = 256 * 1024;
        public static readonly TimeSpan DefaultTotalBudget = TimeSpan.FromSeconds(15);

        public PlayerRouteMode Mode { get; set; } = PlayerRouteMode.Routed;
        public string Service { get; set; }
        public string Operation { get; set; }
        public string LogicalUrl { get; set; }
        public PlayerRouteReplayPolicy ReplayPolicy { get; set; } = PlayerRouteReplayPolicy.ReadOnlyIdempotent;
        public TimeSpan TotalBudget { get; set; } = DefaultTotalBudget;
        public TimeSpan StallTimeout { get; set; } = TimeSpan.Zero;
        public int MaxResponseBytes { get; set; } = DefaultMaxResponseBytes;
        public int MinAttemptTimeoutSeconds { get; set; } = 1;
        public int MaxAttemptTimeoutSeconds { get; set; } = 300;
        public PlayerRouteSelector SelectorOverride { get; set; }
        public bool UseHubSelectorWhenOverrideIsNull { get; set; } = true;
        public string EnvironmentOverride { get; set; }
        public CancellationToken LifetimeToken { get; set; }
        public Func<bool> IsDisposedCheck { get; set; }
        public Func<PlayerRouteHttpAttemptContext, UnityWebRequest> RequestFactory { get; set; }
        public Func<PlayerRouteHttpAttemptSnapshot, PlayerRouteOutcome> OutcomeClassifier { get; set; }
        public string[] CaptureResponseHeaders { get; set; }
    }

    /// <summary>
    /// Single unified Unity HTTP execution engine for all ZeroEngine player services.
    /// Owns Routed vs ExactSignedUrl separation, monotonic deadline with second-hop reserve,
    /// bounded streaming download enforcement, redirectLimit=0, strict Unity main-thread
    /// UnityWebRequest ownership, stall watchdog, and cancellation/teardown isolation.
    /// Zero UniTask dependency; callers using UniTask bridge via .AsUniTask().
    /// </summary>
    [Preserve]
    public static class UnityPlayerRouteHttpExecutor
    {
        private static readonly string[] DefaultCapturedHeaders =
        {
            "Content-Type",
            "cf-mitigated",
            "ETag",
            "X-Request-ID",
            "CF-RAY",
            "X-ZGS-Leaderboard-Origin"
        };

        internal delegate Task<PlayerRouteHttpAttemptSnapshot> AttemptTransportDelegate(
            PlayerRouteHttpRequestSpec spec,
            PlayerRouteHttpAttemptContext context,
            CancellationToken cancellationToken);

        public static Task<PlayerRouteHttpResponse> ExecuteAsync(
            PlayerRouteHttpRequestSpec spec,
            CancellationToken cancellationToken = default)
        {
            return ExecuteAsync(spec, cancellationToken, transportOverride: null, elapsedClock: null);
        }

        internal static async Task<PlayerRouteHttpResponse> ExecuteAsync(
            PlayerRouteHttpRequestSpec spec,
            CancellationToken cancellationToken,
            AttemptTransportDelegate transportOverride,
            Func<TimeSpan> elapsedClock = null)
        {
            if (spec == null)
            {
                throw new ArgumentNullException(nameof(spec));
            }

            if (string.IsNullOrWhiteSpace(spec.LogicalUrl))
            {
                throw new ArgumentException("LogicalUrl is required.", nameof(spec));
            }

            if (transportOverride == null && spec.RequestFactory == null)
            {
                throw new ArgumentException("RequestFactory is required.", nameof(spec));
            }

            if (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            if (spec.LifetimeToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(spec.LifetimeToken);
            }

            TimeSpan totalBudget = spec.TotalBudget > TimeSpan.Zero
                ? spec.TotalBudget
                : PlayerRouteHttpRequestSpec.DefaultTotalBudget;
            int maxResponseBytes = spec.MaxResponseBytes > 0
                ? spec.MaxResponseBytes
                : PlayerRouteHttpRequestSpec.DefaultMaxResponseBytes;

            if (IsDisposedOrShuttingDown(spec, transportOverride))
            {
                var aborted = new PlayerRouteHttpAttemptSnapshot(
                    UnityWebRequest.Result.ConnectionError,
                    0,
                    error: "transport_disposed",
                    teardownAborted: true,
                    resolvedUrl: spec.LogicalUrl);
                return new PlayerRouteHttpResponse(aborted, PlayerRouteOutcome.Cancelled(), default, attemptsMade: 0);
            }

            AttemptTransportDelegate transport = transportOverride ?? ExecuteMainThreadAttemptAsync;
            Stopwatch stopwatch = elapsedClock == null ? Stopwatch.StartNew() : null;
            Func<TimeSpan> readElapsed = elapsedClock ?? (() => stopwatch.Elapsed);

            // ExactSignedUrl mode (e.g. COS presigned PUT): never rewrite, never touch selector!
            if (spec.Mode == PlayerRouteMode.ExactSignedUrl)
            {
                int exactTimeout = PlayerRouteBudgetPolicy.ComputeAttemptTimeoutSeconds(
                    totalBudget,
                    attemptNumber: 1,
                    canFailover: false,
                    minimumFailoverBudget: TimeSpan.Zero,
                    minAttemptSeconds: spec.MinAttemptTimeoutSeconds,
                    maxAttemptSeconds: spec.MaxAttemptTimeoutSeconds);
                var exactContext = new PlayerRouteHttpAttemptContext(
                    spec.LogicalUrl,
                    exactTimeout,
                    attemptNumber: 1,
                    maxResponseBytes: maxResponseBytes,
                    selection: default);
                PlayerRouteHttpAttemptSnapshot exactSnapshot = await transport(spec, exactContext, cancellationToken).ConfigureAwait(false);
                PlayerRouteOutcome exactOutcome = ClassifyAttempt(spec, exactSnapshot);
                return new PlayerRouteHttpResponse(exactSnapshot, exactOutcome, default, attemptsMade: 1);
            }

            // Routed mode: check selector and allowlist.
            PlayerRouteSelector selector = spec.SelectorOverride
                ?? (spec.UseHubSelectorWhenOverrideIsNull ? PlayerRoutingHub.GetSelector() : null);
            bool canRoute = selector != null
                && Uri.TryCreate(spec.LogicalUrl, UriKind.Absolute, out Uri logicalUri)
                && selector.Endpoints.IsAllowedLogicalUri(logicalUri);

            if (!canRoute)
            {
                int singleTimeout = PlayerRouteBudgetPolicy.ComputeAttemptTimeoutSeconds(
                    totalBudget,
                    attemptNumber: 1,
                    canFailover: false,
                    minimumFailoverBudget: TimeSpan.Zero,
                    minAttemptSeconds: spec.MinAttemptTimeoutSeconds,
                    maxAttemptSeconds: spec.MaxAttemptTimeoutSeconds);
                var singleContext = new PlayerRouteHttpAttemptContext(
                    spec.LogicalUrl,
                    singleTimeout,
                    attemptNumber: 1,
                    maxResponseBytes: maxResponseBytes,
                    selection: default);
                PlayerRouteHttpAttemptSnapshot singleSnapshot = await transport(spec, singleContext, cancellationToken).ConfigureAwait(false);
                PlayerRouteOutcome singleOutcome = ClassifyAttempt(spec, singleSnapshot);
                return new PlayerRouteHttpResponse(singleSnapshot, singleOutcome, default, attemptsMade: 1);
            }

            string serviceKey = PlayerRoutingHub.BuildServiceKey(
                string.IsNullOrWhiteSpace(spec.Service) ? "default" : spec.Service,
                spec.EnvironmentOverride);
            string operation = string.IsNullOrWhiteSpace(spec.Operation) ? "request" : spec.Operation;

            PlayerRouteSelection selection = selector.Select(serviceKey, operation, spec.ReplayPolicy);
            int attemptsMade = 0;

            for (int i = 0; i < PlayerRouteSelector.MaxPhysicalAttemptsPerRound; i++)
            {
                TimeSpan remaining = totalBudget - readElapsed();
                bool canFailoverThisAttempt = i == 0 && spec.ReplayPolicy != PlayerRouteReplayPolicy.DeferFailoverToNextRetry;
                int attemptTimeout = PlayerRouteBudgetPolicy.ComputeAttemptTimeoutSeconds(
                    remaining,
                    selection.AttemptNumber,
                    canFailoverThisAttempt,
                    selector.MinimumFailoverBudget,
                    spec.MinAttemptTimeoutSeconds,
                    spec.MaxAttemptTimeoutSeconds);

                Uri parsedLogical = new Uri(spec.LogicalUrl, UriKind.Absolute);
                string resolvedUrl = selector.TryRewriteUri(parsedLogical, selection, out Uri rewritten)
                    ? rewritten.AbsoluteUri
                    : spec.LogicalUrl;

                var context = new PlayerRouteHttpAttemptContext(
                    resolvedUrl,
                    attemptTimeout,
                    selection.AttemptNumber,
                    maxResponseBytes,
                    selection);

                attemptsMade++;
                PlayerRouteHttpAttemptSnapshot snapshot;
                try
                {
                    snapshot = await transport(spec, context, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    selector.Report(selection, PlayerRouteOutcome.Cancelled());
                    throw;
                }

                if (snapshot.TeardownAborted)
                {
                    selector.Report(selection, PlayerRouteOutcome.Cancelled());
                    return new PlayerRouteHttpResponse(snapshot, PlayerRouteOutcome.Cancelled(), selection, attemptsMade);
                }

                PlayerRouteOutcome outcome = ClassifyAttempt(spec, snapshot);
                if (outcome.Kind == PlayerRouteOutcomeKind.Succeeded)
                {
                    selector.Report(selection, outcome);
                    return new PlayerRouteHttpResponse(snapshot, outcome, selection, attemptsMade);
                }

                TimeSpan remainingAfter = totalBudget - readElapsed();
                if (selector.TryFailover(selection, outcome, remainingAfter, out PlayerRouteSelection nextSelection))
                {
                    selection = nextSelection;
                    continue;
                }

                return new PlayerRouteHttpResponse(snapshot, outcome, selection, attemptsMade);
            }

            var exhausted = new PlayerRouteHttpAttemptSnapshot(
                UnityWebRequest.Result.ConnectionError,
                0,
                error: "route_attempts_exhausted",
                resolvedUrl: spec.LogicalUrl);
            return new PlayerRouteHttpResponse(exhausted, PlayerRouteOutcome.TransportError(confirmedUnsent: false), selection, attemptsMade);
        }

        public static PlayerRouteOutcome ClassifyDefault(PlayerRouteHttpAttemptSnapshot snapshot)
        {
            if (snapshot == null)
            {
                return PlayerRouteOutcome.TransportError(confirmedUnsent: true);
            }

            if (snapshot.TeardownAborted)
            {
                return PlayerRouteOutcome.Cancelled();
            }

            if (snapshot.RequestCreationFailed)
            {
                return PlayerRouteOutcome.TransportError(confirmedUnsent: true);
            }

            if (snapshot.ExceededResponseLimit)
            {
                return PlayerRouteOutcome.PayloadTooLarge413();
            }

            int status = snapshot.HttpStatusCode;
            if (status == 304)
            {
                return PlayerRouteOutcome.Succeeded(304);
            }

            if (status >= 300 && status < 400)
            {
                return PlayerRouteOutcome.EdgeFault(status, confirmedUnsent: true);
            }

            bool transportFailed = snapshot.WebRequestResult != UnityWebRequest.Result.Success || snapshot.Stalled;
            bool timedOut = snapshot.TimedOut || snapshot.Stalled || IsTimeoutError(snapshot.Error);
            if (!transportFailed && status >= 200 && status < 300)
            {
                return PlayerRouteOutcome.Succeeded(status);
            }

            string bodyPreview = snapshot.BodyText;
            if (bodyPreview != null && bodyPreview.Length > 2048)
            {
                bodyPreview = bodyPreview.Substring(0, 2048);
            }

            return PlayerRouteHttpOutcomeClassifier.Classify(
                transportFailed: transportFailed,
                timedOut: timedOut,
                cancelled: false,
                httpStatusCode: status,
                contentType: snapshot.GetHeader("Content-Type"),
                responseBody: bodyPreview,
                cfMitigatedHeader: snapshot.GetHeader("cf-mitigated"),
                hasVerifiedOriginMarker: false,
                hasKnownOriginCode: false,
                confirmedUnsent: snapshot.ConfirmedUnsent);
        }

        public static bool IsTimeoutError(string error)
        {
            return !string.IsNullOrEmpty(error)
                && (error.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0
                    || error.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static PlayerRouteOutcome ClassifyAttempt(
            PlayerRouteHttpRequestSpec spec,
            PlayerRouteHttpAttemptSnapshot snapshot)
        {
            return spec.OutcomeClassifier != null
                ? spec.OutcomeClassifier(snapshot)
                : ClassifyDefault(snapshot);
        }

        private static bool IsDisposedOrShuttingDown(
            PlayerRouteHttpRequestSpec spec,
            AttemptTransportDelegate transportOverride)
        {
            if (spec.IsDisposedCheck != null && spec.IsDisposedCheck())
            {
                return true;
            }

            return transportOverride == null && PlayerRoutingMainThreadDispatcher.IsShuttingDown;
        }

        private static Task<PlayerRouteHttpAttemptSnapshot> ExecuteMainThreadAttemptAsync(
            PlayerRouteHttpRequestSpec spec,
            PlayerRouteHttpAttemptContext context,
            CancellationToken cancellationToken)
        {
            var attempt = new MainThreadHttpAttempt(spec, context, cancellationToken);
            attempt.Start();
            return attempt.Task;
        }

        private sealed class MainThreadHttpAttempt
        {
            private readonly PlayerRouteHttpRequestSpec _spec;
            private readonly PlayerRouteHttpAttemptContext _context;
            private readonly CancellationToken _callerToken;
            private readonly TaskCompletionSource<PlayerRouteHttpAttemptSnapshot> _tcs =
                new TaskCompletionSource<PlayerRouteHttpAttemptSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);

            private UnityWebRequest _request;
            private BoundedByteDownloadHandler _boundedHandler;
            private UnityWebRequestAsyncOperation _operation;
            private CancellationTokenRegistration _callerReg;
            private CancellationTokenRegistration _lifetimeReg;
            private CancellationTokenRegistration _exitReg;
            private Action _teardownCallback;
            private Action<double> _watchdogCallback;

            private double _startedRealtime;
            private double _lastProgressRealtime;
            private float _lastUploadProgress = -1f;
            private ulong _lastDownloadedBytes;
            private bool _sawAnyUploadProgress;
            private int _stalled;
            private int _cancelRequested;
            private int _teardownRequested;
            private int _completed;

            public Task<PlayerRouteHttpAttemptSnapshot> Task => _tcs.Task;

            public MainThreadHttpAttempt(
                PlayerRouteHttpRequestSpec spec,
                PlayerRouteHttpAttemptContext context,
                CancellationToken callerToken)
            {
                _spec = spec;
                _context = context;
                _callerToken = callerToken;
            }

            public void Start()
            {
                if (!PlayerRoutingMainThreadDispatcher.TryPostToMainThread(StartOnMainThread))
                {
                    if (Interlocked.Exchange(ref _completed, 1) == 0)
                    {
                        _tcs.TrySetResult(new PlayerRouteHttpAttemptSnapshot(
                            UnityWebRequest.Result.ConnectionError,
                            0,
                            error: "main_thread_unavailable",
                            teardownAborted: true,
                            resolvedUrl: _context.ResolvedUrl));
                    }
                }
            }

            private void StartOnMainThread()
            {
                if (Volatile.Read(ref _completed) != 0)
                {
                    return;
                }

                if ((_spec.IsDisposedCheck != null && _spec.IsDisposedCheck()) || PlayerRoutingMainThreadDispatcher.IsShuttingDown)
                {
                    CompleteOnMainThread(
                        new PlayerRouteHttpAttemptSnapshot(
                            UnityWebRequest.Result.ConnectionError,
                            0,
                            error: "transport_disposed",
                            teardownAborted: true,
                            resolvedUrl: _context.ResolvedUrl),
                        cancelled: false);
                    return;
                }

                if (_callerToken.IsCancellationRequested || _spec.LifetimeToken.IsCancellationRequested)
                {
                    CompleteOnMainThread(null, cancelled: true);
                    return;
                }

                _teardownCallback = HandleTeardownOnMainThread;
                if (!PlayerRoutingMainThreadDispatcher.RegisterTeardown(_teardownCallback))
                {
                    CompleteOnMainThread(
                        new PlayerRouteHttpAttemptSnapshot(
                            UnityWebRequest.Result.ConnectionError,
                            0,
                            error: "transport_disposed",
                            teardownAborted: true,
                            resolvedUrl: _context.ResolvedUrl),
                        cancelled: false);
                    return;
                }

                try
                {
                    _request = _spec.RequestFactory(_context);
                    if (_request == null)
                    {
                        throw new InvalidOperationException("RequestFactory returned null.");
                    }

                    _request.redirectLimit = 0;
                    if (_request.timeout <= 0)
                    {
                        _request.timeout = Math.Max(1, _context.AttemptTimeoutSeconds);
                    }

                    if (_request.downloadHandler == null)
                    {
                        _boundedHandler = new BoundedByteDownloadHandler(_context.MaxResponseBytes);
                        _request.downloadHandler = _boundedHandler;
                    }
                    else
                    {
                        _boundedHandler = _request.downloadHandler as BoundedByteDownloadHandler;
                    }

                    _startedRealtime = Time.realtimeSinceStartupAsDouble;
                    _lastProgressRealtime = _startedRealtime;
                    _operation = _request.SendWebRequest();
                }
                catch (Exception exception)
                {
                    CompleteOnMainThread(
                        new PlayerRouteHttpAttemptSnapshot(
                            UnityWebRequest.Result.ConnectionError,
                            0,
                            error: exception.GetType().Name,
                            confirmedUnsent: true,
                            requestCreationFailed: true,
                            requestCreationExceptionType: exception.GetType().Name,
                            resolvedUrl: _context.ResolvedUrl),
                        cancelled: false);
                    return;
                }

                if (_callerToken.CanBeCanceled)
                {
                    _callerReg = _callerToken.Register(static state => ((MainThreadHttpAttempt)state).RequestCancelFromAnyThread(), this);
                }

                if (_spec.LifetimeToken.CanBeCanceled)
                {
                    _lifetimeReg = _spec.LifetimeToken.Register(static state => ((MainThreadHttpAttempt)state).RequestCancelFromAnyThread(), this);
                }

                CancellationToken appExit = Application.exitCancellationToken;
                if (appExit.CanBeCanceled)
                {
                    _exitReg = appExit.Register(static state => ((MainThreadHttpAttempt)state).RequestCancelFromAnyThread(), this);
                }

                if (_spec.StallTimeout > TimeSpan.Zero)
                {
                    _watchdogCallback = CheckStallOnMainThread;
                    PlayerRoutingMainThreadDispatcher.RegisterWatchdogTick(_watchdogCallback);
                }

                if (Volatile.Read(ref _completed) != 0)
                {
                    return;
                }

                if (_operation.isDone)
                {
                    HandleOperationCompletedOnMainThread(_operation);
                }
                else
                {
                    _operation.completed += HandleOperationCompletedOnMainThread;
                }
            }

            private void CheckStallOnMainThread(double nowRealtime)
            {
                if (Volatile.Read(ref _completed) != 0 || _request == null)
                {
                    return;
                }

                float up = _request.uploadProgress;
                ulong down = _request.downloadedBytes;
                if (up > 0.0001f)
                {
                    _sawAnyUploadProgress = true;
                }

                if (up > _lastUploadProgress + 0.0001f || down > _lastDownloadedBytes)
                {
                    _lastUploadProgress = up;
                    _lastDownloadedBytes = down;
                    _lastProgressRealtime = nowRealtime;
                    return;
                }

                if ((nowRealtime - _lastProgressRealtime) >= _spec.StallTimeout.TotalSeconds ||
                    (nowRealtime - _startedRealtime) >= _context.AttemptTimeoutSeconds)
                {
                    if (Interlocked.Exchange(ref _stalled, 1) == 0)
                    {
                        try { _request.Abort(); } catch (Exception) { }
                        CompleteOnMainThread(BuildSnapshotOnMainThread(stalled: true), cancelled: false);
                    }
                }
            }

            private void RequestCancelFromAnyThread()
            {
                if (Volatile.Read(ref _completed) != 0)
                {
                    return;
                }

                if (!PlayerRoutingMainThreadDispatcher.TryPostToMainThread(CancelOnMainThread))
                {
                    if (Interlocked.Exchange(ref _completed, 1) == 0)
                    {
                        _tcs.TrySetCanceled();
                    }
                }
            }

            private void CancelOnMainThread()
            {
                if (Volatile.Read(ref _completed) != 0)
                {
                    return;
                }

                Interlocked.Exchange(ref _cancelRequested, 1);
                try { _request?.Abort(); } catch (Exception) { }
                CompleteOnMainThread(null, cancelled: true);
            }

            private void HandleTeardownOnMainThread()
            {
                if (Volatile.Read(ref _completed) != 0)
                {
                    return;
                }

                Interlocked.Exchange(ref _teardownRequested, 1);
                try { _request?.Abort(); } catch (Exception) { }
                CompleteOnMainThread(
                    new PlayerRouteHttpAttemptSnapshot(
                        UnityWebRequest.Result.ConnectionError,
                        0,
                        error: "lifecycle_teardown",
                        teardownAborted: true,
                        resolvedUrl: _context.ResolvedUrl),
                    cancelled: false);
            }

            private void HandleOperationCompletedOnMainThread(AsyncOperation _)
            {
                if (Volatile.Read(ref _completed) != 0)
                {
                    return;
                }

                if (Volatile.Read(ref _cancelRequested) != 0)
                {
                    CompleteOnMainThread(null, cancelled: true);
                    return;
                }

                if (Volatile.Read(ref _teardownRequested) != 0)
                {
                    CompleteOnMainThread(
                        new PlayerRouteHttpAttemptSnapshot(
                            UnityWebRequest.Result.ConnectionError,
                            0,
                            error: "lifecycle_teardown",
                            teardownAborted: true,
                            resolvedUrl: _context.ResolvedUrl),
                        cancelled: false);
                    return;
                }

                bool stalled = Volatile.Read(ref _stalled) != 0;
                CompleteOnMainThread(BuildSnapshotOnMainThread(stalled), cancelled: false);
            }

            private PlayerRouteHttpAttemptSnapshot BuildSnapshotOnMainThread(bool stalled)
            {
                if (_request == null)
                {
                    return new PlayerRouteHttpAttemptSnapshot(
                        UnityWebRequest.Result.ConnectionError,
                        0,
                        error: "request_missing",
                        teardownAborted: true,
                        resolvedUrl: _context.ResolvedUrl);
                }

                int status = (int)_request.responseCode;
                string error = _request.error ?? string.Empty;
                bool timedOut = stalled || IsTimeoutError(error);
                long downloadedBytes = (long)_request.downloadedBytes;
                bool exceededLimit = _boundedHandler != null && _boundedHandler.ExceededLimit;

                byte[] bodyBytes = Array.Empty<byte>();
                string bodyText = string.Empty;
                bool validUtf8 = true;

                if (!exceededLimit)
                {
                    if (_boundedHandler != null)
                    {
                        bodyBytes = _boundedHandler.CopyBytes();
                        validUtf8 = _boundedHandler.TryDecodeUtf8Strict(out bodyText);
                        if (!validUtf8 && bodyBytes.Length > 0)
                        {
                            // Keep strict UTF-8 flag false while still allowing safe preview for diagnostics.
                            bodyText = string.Empty;
                        }
                    }
                    else if (_request.downloadHandler != null)
                    {
                        try
                        {
                            byte[] raw = _request.downloadHandler.data;
                            if (raw != null && raw.Length > _context.MaxResponseBytes)
                            {
                                exceededLimit = true;
                            }
                            else if (raw != null && raw.Length > 0)
                            {
                                bodyBytes = raw;
                                bodyText = Encoding.UTF8.GetString(raw);
                            }
                            else
                            {
                                bodyText = _request.downloadHandler.text ?? string.Empty;
                            }
                        }
                        catch (Exception)
                        {
                            validUtf8 = false;
                        }
                    }
                }

                var headers = CaptureHeadersOnMainThread(_request, _spec.CaptureResponseHeaders);
                bool confirmedUnsent = !stalled
                    && !timedOut
                    && status == 0
                    && _request.result != UnityWebRequest.Result.Success
                    && !_sawAnyUploadProgress
                    && _request.uploadProgress <= 0f;

                return new PlayerRouteHttpAttemptSnapshot(
                    webRequestResult: _request.result,
                    httpStatusCode: status,
                    error: error,
                    timedOut: timedOut,
                    stalled: stalled,
                    confirmedUnsent: confirmedUnsent,
                    exceededResponseLimit: exceededLimit,
                    teardownAborted: false,
                    requestCreationFailed: false,
                    requestCreationExceptionType: null,
                    bodyBytes: bodyBytes,
                    bodyText: bodyText,
                    bodyIsValidUtf8: validUtf8,
                    downloadedBytes: downloadedBytes,
                    headers: headers,
                    resolvedUrl: _context.ResolvedUrl);
            }

            private static Dictionary<string, string> CaptureHeadersOnMainThread(
                UnityWebRequest request,
                string[] extraHeaders)
            {
                var captured = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                CaptureHeaderList(request, DefaultCapturedHeaders, captured);
                if (extraHeaders != null && extraHeaders.Length > 0)
                {
                    CaptureHeaderList(request, extraHeaders, captured);
                }

                return captured;
            }

            private static void CaptureHeaderList(
                UnityWebRequest request,
                string[] headerNames,
                Dictionary<string, string> destination)
            {
                for (int i = 0; i < headerNames.Length; i++)
                {
                    string name = headerNames[i];
                    if (string.IsNullOrWhiteSpace(name) || destination.ContainsKey(name))
                    {
                        continue;
                    }

                    string value = null;
                    try
                    {
                        value = request.GetResponseHeader(name);
                    }
                    catch (Exception)
                    {
                    }

                    if (value != null)
                    {
                        destination[name] = value;
                    }
                }
            }

            private void CompleteOnMainThread(PlayerRouteHttpAttemptSnapshot snapshot, bool cancelled)
            {
                if (Interlocked.Exchange(ref _completed, 1) != 0)
                {
                    return;
                }

                if (_operation != null)
                {
                    try { _operation.completed -= HandleOperationCompletedOnMainThread; } catch (Exception) { }
                    _operation = null;
                }

                if (_watchdogCallback != null)
                {
                    PlayerRoutingMainThreadDispatcher.UnregisterWatchdogTick(_watchdogCallback);
                    _watchdogCallback = null;
                }

                if (_teardownCallback != null)
                {
                    PlayerRoutingMainThreadDispatcher.UnregisterTeardown(_teardownCallback);
                    _teardownCallback = null;
                }

                try { _callerReg.Dispose(); } catch (Exception) { }
                try { _lifetimeReg.Dispose(); } catch (Exception) { }
                try { _exitReg.Dispose(); } catch (Exception) { }

                if (_request != null)
                {
                    // Iron rule: strictly Dispose UnityWebRequest on main thread; never touch payload files.
                    try { _request.Dispose(); } catch (Exception) { }
                    _request = null;
                    _boundedHandler = null;
                }

                if (cancelled)
                {
                    if (_callerToken.IsCancellationRequested)
                    {
                        _tcs.TrySetCanceled(_callerToken);
                    }
                    else if (_spec.LifetimeToken.IsCancellationRequested)
                    {
                        _tcs.TrySetCanceled(_spec.LifetimeToken);
                    }
                    else
                    {
                        _tcs.TrySetCanceled();
                    }
                }
                else
                {
                    _tcs.TrySetResult(snapshot ?? new PlayerRouteHttpAttemptSnapshot(
                        UnityWebRequest.Result.ConnectionError,
                        0,
                        error: "unknown_failure",
                        resolvedUrl: _context.ResolvedUrl));
                }
            }
        }
    }
}
