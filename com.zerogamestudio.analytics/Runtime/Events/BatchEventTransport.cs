using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;
using ZeroEngine.PlayerRouting;
using ZeroEngine.PlayerRouting.Unity;

namespace ZGS.Analytics
{
    internal readonly struct BatchHttpRequest
    {
        public string LogicalUrl { get; }
        public string Secret { get; }
        public byte[] BodyBytes { get; }
        public bool IsGzipped { get; }
        public int UncompressedUtf8Bytes { get; }
        public string ClientRevision { get; }
        public string ClientVersion { get; }
        public string ClientChannel { get; }
        public string ClientPlatform { get; }
        public string ClientPlatformFamily { get; }
        public string TrafficClassHeader { get; }
        public string ValidationRunIdHeader { get; }

        public BatchHttpRequest(
            string logicalUrl,
            string secret,
            byte[] bodyBytes,
            bool isGzipped,
            int uncompressedUtf8Bytes)
            : this(
                logicalUrl,
                secret,
                bodyBytes,
                isGzipped,
                uncompressedUtf8Bytes,
                clientRevision: null)
        {
        }

        public BatchHttpRequest(
            string logicalUrl,
            string secret,
            byte[] bodyBytes,
            bool isGzipped,
            int uncompressedUtf8Bytes,
            string clientRevision,
            string clientVersion = null,
            string clientChannel = null,
            string clientPlatform = null,
            string clientPlatformFamily = null,
            string trafficClassHeader = null,
            string validationRunIdHeader = null)
        {
            LogicalUrl = logicalUrl;
            Secret = secret;
            BodyBytes = bodyBytes;
            IsGzipped = isGzipped;
            UncompressedUtf8Bytes = uncompressedUtf8Bytes;
            ClientRevision = clientRevision ?? string.Empty;
            ClientVersion = clientVersion ?? string.Empty;
            ClientChannel = clientChannel ?? string.Empty;
            ClientPlatform = clientPlatform ?? string.Empty;
            ClientPlatformFamily = clientPlatformFamily ?? string.Empty;
            TrafficClassHeader = trafficClassHeader ?? string.Empty;
            ValidationRunIdHeader = validationRunIdHeader ?? string.Empty;
        }
    }

    internal readonly struct BatchHttpResult
    {
        public bool IsNetworkError { get; }
        public long HttpStatusCode { get; }
        public string BodyText { get; }
        public string RetryAfterHeader { get; }
        public bool IsHtml { get; }
        public string ExceptionPolicyHeader { get; }

        public BatchHttpResult(
            bool isNetworkError,
            long httpStatusCode,
            string bodyText,
            string retryAfterHeader,
            bool isHtml)
            : this(
                isNetworkError,
                httpStatusCode,
                bodyText,
                retryAfterHeader,
                isHtml,
                exceptionPolicyHeader: null)
        {
        }

        public BatchHttpResult(
            bool isNetworkError,
            long httpStatusCode,
            string bodyText,
            string retryAfterHeader,
            bool isHtml,
            string exceptionPolicyHeader)
        {
            IsNetworkError = isNetworkError;
            HttpStatusCode = httpStatusCode;
            BodyText = bodyText;
            RetryAfterHeader = retryAfterHeader;
            IsHtml = isHtml;
            ExceptionPolicyHeader = exceptionPolicyHeader;
        }
    }

    internal interface IEventBatchHttpClient
    {
        Task<BatchHttpResult> SendAsync(BatchHttpRequest request, CancellationToken cancellationToken = default);
    }

    internal sealed class RoutedUnityBatchHttpClient : IEventBatchHttpClient
    {
        private static PlayerRouteOutcome ClassifyBatchAttempt(PlayerRouteHttpAttemptSnapshot attempt)
        {
            var outcome = UnityPlayerRouteHttpExecutor.ClassifyDefault(attempt);
            if (outcome.Kind == PlayerRouteOutcomeKind.Succeeded &&
                attempt.HttpStatusCode >= 200 && attempt.HttpStatusCode < 300 &&
                AnalyticsRouteAdapter.IsInterceptionPage(
                    attempt.GetHeader("Content-Type"), attempt.BodyText, attempt.GetHeader("cf-mitigated")))
            {
                // The origin may have accepted this batch. Only this idempotent write
                // can replay the same bytes and event IDs on the alternate lane.
                outcome = PlayerRouteOutcome.EdgeFault(attempt.HttpStatusCode, confirmedUnsent: false);
            }

            // Honor a server wait before considering another physical attempt.
            // Use the selector's throttle policy while preserving the wire status.
            if ((outcome.Kind == PlayerRouteOutcomeKind.EdgeFault ||
                 outcome.Kind == PlayerRouteOutcomeKind.EdgeChallenge ||
                 outcome.Kind == PlayerRouteOutcomeKind.Timeout) &&
                BatchEventTransport.ParseRetryAfterSeconds(attempt.GetHeader("Retry-After"), DateTimeOffset.UtcNow) > 0)
                return new PlayerRouteOutcome(PlayerRouteOutcomeKind.RateLimited429, httpStatusCode: attempt.HttpStatusCode);

            return outcome;
        }

        internal static PlayerRouteHttpRequestSpec CreateRequestSpec(BatchHttpRequest request)
        {
            return new PlayerRouteHttpRequestSpec
            {
                Mode = PlayerRouteMode.Routed,
                Service = AnalyticsRouteAdapter.EventsServiceName,
                Operation = "events_v2_batch",
                LogicalUrl = request.LogicalUrl,
                ReplayPolicy = PlayerRouteReplayPolicy.WriteWithSharedIdempotency,
                TotalBudget = TimeSpan.FromSeconds(15),
                MinAttemptTimeoutSeconds = 2,
                MaxAttemptTimeoutSeconds = 10,
                CaptureResponseHeaders = new[] { "Retry-After", ExceptionPolicyStore.PolicyResponseHeaderName },
                OutcomeClassifier = ClassifyBatchAttempt,
                RequestFactory = ctx =>
                {
                    var req = new UnityWebRequest(ctx.ResolvedUrl, "POST");
                    req.uploadHandler = new UploadHandlerRaw(request.BodyBytes);
                    req.downloadHandler = new DownloadHandlerBuffer();
                    req.SetRequestHeader("Content-Type", "application/json");
                    req.SetRequestHeader("X-Analytics-Secret", request.Secret);
                    req.SetRequestHeader(
                        ExceptionPolicyStore.CapabilityRequestHeaderName,
                        ExceptionPolicyStore.SupportedCapabilityVersion.ToString(CultureInfo.InvariantCulture));
                    if (!string.IsNullOrEmpty(request.ClientRevision))
                        req.SetRequestHeader(ExceptionPolicyStore.ClientRevisionRequestHeaderName, request.ClientRevision);
                    if (!string.IsNullOrEmpty(request.ClientVersion))
                        req.SetRequestHeader(ExceptionPolicyStore.ClientVersionRequestHeaderName, request.ClientVersion);
                    if (!string.IsNullOrEmpty(request.ClientChannel))
                        req.SetRequestHeader(ExceptionPolicyStore.ClientChannelRequestHeaderName, request.ClientChannel);
                    if (!string.IsNullOrEmpty(request.ClientPlatform))
                        req.SetRequestHeader(ExceptionPolicyStore.ClientPlatformRequestHeaderName, request.ClientPlatform);
                    if (!string.IsNullOrEmpty(request.ClientPlatformFamily))
                        req.SetRequestHeader(ExceptionPolicyStore.ClientPlatformFamilyRequestHeaderName, request.ClientPlatformFamily);
                    if (!string.IsNullOrEmpty(request.TrafficClassHeader))
                        req.SetRequestHeader(TrafficClassWire.HeaderName, request.TrafficClassHeader);
                    if (!string.IsNullOrEmpty(request.ValidationRunIdHeader))
                        req.SetRequestHeader(TrafficClassWire.ValidationRunIdHeaderName, request.ValidationRunIdHeader);
                    if (request.IsGzipped)
                        req.SetRequestHeader("Content-Encoding", "gzip");
                    req.timeout = ctx.AttemptTimeoutSeconds;
                    return req;
                }
            };
        }

        public async Task<BatchHttpResult> SendAsync(BatchHttpRequest request, CancellationToken cancellationToken = default)
        {
            var spec = CreateRequestSpec(request);
            PlayerRouteHttpResponse response = await AnalyticsRouteAdapter.StartHttpTask(spec, cancellationToken);
            if (response == null)
                return new BatchHttpResult(true, 0, null, null, false);

            long statusCode = response.HttpStatusCode;
            bool isNetworkError = statusCode <= 0;
            bool isHtml = AnalyticsRouteAdapter.IsInterceptionPage(
                response.GetHeader("Content-Type"), response.BodyText, response.GetHeader("cf-mitigated"));
            string retryAfter = response.GetHeader("Retry-After");
            string exceptionPolicy = response.GetHeader(ExceptionPolicyStore.PolicyResponseHeaderName);
            return new BatchHttpResult(isNetworkError, statusCode, response.BodyText, retryAfter, isHtml, exceptionPolicy);
        }
    }

    /// <summary>
    /// Bounded batch + gzip HTTP transport targeting POST /events/v2/batch.
    /// Enforces strict response identity validation, sparse per-item ACK, HTML-safe
    /// 401/403 pause & 413 bisection, Retry-After floored Full Jitter exponential
    /// backoff (honoring Retry-After beyond the 300s local backoff cap), batched
    /// permanent quarantine, main-thread dispatch guard, and disposal cancellation.
    /// </summary>
    internal sealed class BatchEventTransport : IDisposable
    {
        public const int DefaultMaxBatchItems = 25;
        public const int HardMaxBatchItems = 100;
        public const int DefaultMaxBatchUtf8Bytes = 128 * 1024;
        public const int GzipThresholdBytes = 256;
        public const double MaxBackoffSeconds = 300.0;
        public const double MaxServerRetryAfterSeconds = 86400.0;
        public const double AuthFailureMinPauseSeconds = 60.0;
        public const int MaxBatchesPerFlush = 8;

        private readonly string _batchUrl;
        private readonly string _secret;
        private readonly string _canonicalAppId;
        private readonly IAnalyticsEventStore _store;
        private readonly IEventBatchHttpClient _httpClient;
        private readonly Func<double> _nowSeconds;
        private readonly Func<DateTimeOffset> _utcNow;
        private readonly Func<double> _nextRandomUnit;
        private readonly Action<string> _onExceptionPolicyHeader;
        private readonly Func<string> _clientRevisionProvider;
        private readonly Func<string> _clientVersionProvider;
        private readonly Func<string> _clientChannelProvider;
        private readonly Func<string> _clientPlatformProvider;
        private readonly Func<string> _clientPlatformFamilyProvider;
        private readonly Func<TrafficClassContext> _trafficClassProvider;
        private readonly int _maxBatchItems;
        private readonly int _maxBatchUtf8Bytes;
        private readonly object _stateLock = new();
        private readonly CancellationTokenSource _disposeCts = new();

        private int _isFlushing;
        private volatile bool _disposed;
        private int _failures;
        private double _notBefore;
        private int _effectiveBatchCap;
        private bool _authPaused;
        private bool _previousUnauthorized;
        private long _obsoleteExceptionDroppedCount;

        public bool IsAuthPaused { get { lock (_stateLock) return _authPaused; } }
        public double NotBeforeSeconds { get { lock (_stateLock) return _notBefore; } }
        public int ConsecutiveFailures { get { lock (_stateLock) return _failures; } }
        public int EffectiveBatchCap { get { lock (_stateLock) return _effectiveBatchCap; } }
        public long ObsoleteExceptionDroppedCount => Interlocked.Read(ref _obsoleteExceptionDroppedCount);

        public BatchEventTransport(
            string serverBaseUrl,
            string secret,
            string canonicalAppId,
            IAnalyticsEventStore store,
            IEventBatchHttpClient httpClient = null,
            int maxBatchItems = DefaultMaxBatchItems,
            int maxBatchUtf8Bytes = DefaultMaxBatchUtf8Bytes,
            Func<double> nowSeconds = null,
            Func<DateTimeOffset> utcNow = null,
            Func<double> nextRandomUnit = null,
            Action<string> onExceptionPolicyHeader = null,
            Func<string> clientRevisionProvider = null,
            Func<string> clientVersionProvider = null,
            Func<string> clientChannelProvider = null,
            Func<string> clientPlatformProvider = null,
            Func<string> clientPlatformFamilyProvider = null,
            Func<TrafficClassContext> trafficClassProvider = null)
        {
            if (string.IsNullOrWhiteSpace(serverBaseUrl))
                throw new ArgumentException("serverBaseUrl is required", nameof(serverBaseUrl));
            _batchUrl = serverBaseUrl.TrimEnd('/') + "/events/v2/batch";
            _secret = secret ?? string.Empty;
            _canonicalAppId = canonicalAppId ?? throw new ArgumentNullException(nameof(canonicalAppId));
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _httpClient = httpClient ?? new RoutedUnityBatchHttpClient();
            _maxBatchItems = Math.Max(1, Math.Min(HardMaxBatchItems, maxBatchItems));
            _maxBatchUtf8Bytes = Math.Max(1024, maxBatchUtf8Bytes);
            _effectiveBatchCap = _maxBatchItems;
            _nowSeconds = nowSeconds ?? (() => Time.realtimeSinceStartupAsDouble);
            _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
            var rng = new System.Random();
            _nextRandomUnit = nextRandomUnit ?? (() => { lock (rng) return rng.NextDouble(); });
            _onExceptionPolicyHeader = onExceptionPolicyHeader;
            _clientRevisionProvider = clientRevisionProvider;
            _clientVersionProvider = clientVersionProvider;
            _clientChannelProvider = clientChannelProvider;
            _clientPlatformProvider = clientPlatformProvider;
            _clientPlatformFamilyProvider = clientPlatformFamilyProvider;
            _trafficClassProvider = trafficClassProvider ?? TrafficClassRegistry.ResolveCurrent;
        }

        public void TriggerFlush()
        {
            if (_disposed || Volatile.Read(ref _isFlushing) != 0 || _store.Count == 0)
                return;
            if (!CoroutineRunner.IsMainThread())
            {
                CoroutineRunner.RequestMainThreadFlush();
                return;
            }
            if (_nowSeconds() < NotBeforeSeconds)
                return;

            var runner = CoroutineRunner.Instance;
            if (runner != null)
                runner.StartCoroutine(FlushCoroutine());
        }

        internal IEnumerator FlushCoroutine()
        {
            if (_disposed || _nowSeconds() < NotBeforeSeconds) yield break;
            if (Interlocked.CompareExchange(ref _isFlushing, 1, 0) != 0) yield break;
            CancellationToken token = _disposeCts.Token;
            try
            {
                int batchesRun = 0;
                while (!_disposed && !token.IsCancellationRequested &&
                       batchesRun < MaxBatchesPerFlush && _nowSeconds() >= NotBeforeSeconds)
                {
                    int cap = EffectiveBatchCap;
                    IReadOnlyList<EventQueueRecord> batch = _store.PeekBatch(cap, _maxBatchUtf8Bytes);
                    if (batch.Count == 0)
                        break;

                    BatchHttpRequest request = BuildBatchRequest(batch);
                    Task<BatchHttpResult> task = _httpClient.SendAsync(request, token);
                    while (!task.IsCompleted)
                    {
                        if (_disposed || token.IsCancellationRequested)
                            yield break;
                        yield return null;
                    }

                    if (_disposed || token.IsCancellationRequested)
                        yield break;

                    BatchHttpResult response = task.IsFaulted || task.IsCanceled
                        ? new BatchHttpResult(true, 0, null, null, false)
                        : task.GetAwaiter().GetResult();

                    if (_disposed || token.IsCancellationRequested)
                        yield break;

                    batchesRun++;
                    if (!ProcessBatchResponse(batch, response))
                        break;
                }
            }
            finally
            {
                Volatile.Write(ref _isFlushing, 0);
            }
        }

        internal async Task<int> FlushOnceAsyncForTests(CancellationToken cancellationToken = default)
        {
            if (_disposed || _nowSeconds() < NotBeforeSeconds)
                return 0;
            if (Interlocked.CompareExchange(ref _isFlushing, 1, 0) != 0)
                return 0;

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token, cancellationToken);
            CancellationToken token = linkedCts.Token;
            int batchesRun = 0;
            try
            {
                while (!_disposed && !token.IsCancellationRequested &&
                       batchesRun < MaxBatchesPerFlush && _nowSeconds() >= NotBeforeSeconds)
                {
                    int cap = EffectiveBatchCap;
                    IReadOnlyList<EventQueueRecord> batch = _store.PeekBatch(cap, _maxBatchUtf8Bytes);
                    if (batch.Count == 0)
                        break;

                    BatchHttpRequest request = BuildBatchRequest(batch);
                    BatchHttpResult response;
                    try
                    {
                        response = await _httpClient.SendAsync(request, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }

                    if (_disposed || token.IsCancellationRequested)
                        break;

                    batchesRun++;
                    if (!ProcessBatchResponse(batch, response))
                        break;
                }
                return batchesRun;
            }
            finally
            {
                Volatile.Write(ref _isFlushing, 0);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _disposeCts.Cancel(); } catch { }
            try { _disposeCts.Dispose(); } catch { }
        }

        private static string SanitizeAsciiHeaderValue(string raw, int maxLength = 64, bool rejectUnknown = false)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return null;
            string trimmed = raw.Trim();
            if (trimmed.Length == 0 || trimmed.Length > maxLength)
                return null;
            if (rejectUnknown && string.Equals(trimmed, "unknown", StringComparison.OrdinalIgnoreCase))
                return null;
            for (int i = 0; i < trimmed.Length; i++)
            {
                char ch = trimmed[i];
                if (ch < 32 || ch > 126)
                    return null;
            }
            return trimmed;
        }

        private BatchHttpRequest BuildBatchRequest(IReadOnlyList<EventQueueRecord> batch)
        {
            string json = AnalyticsJsonWriter.BuildV2BatchPayload(_canonicalAppId, batch);
            byte[] rawUtf8 = Encoding.UTF8.GetBytes(json);
            string clientRev = null;
            if (_clientRevisionProvider != null)
            {
                try { clientRev = SanitizeAsciiHeaderValue(ExceptionVersionNormalizer.NormalizeCodeRevision(_clientRevisionProvider()), 48); }
                catch { clientRev = null; }
            }
            string clientVer = null;
            if (_clientVersionProvider != null)
            {
                try { clientVer = SanitizeAsciiHeaderValue(ExceptionVersionNormalizer.NormalizeAppVersion(_clientVersionProvider()), 64, rejectUnknown: true); }
                catch { clientVer = null; }
            }
            string clientChan = null;
            if (_clientChannelProvider != null)
            {
                try { clientChan = SanitizeAsciiHeaderValue((_clientChannelProvider() ?? string.Empty).Trim().ToLowerInvariant(), 64); }
                catch { clientChan = null; }
            }
            string clientPlat = null;
            if (_clientPlatformProvider != null)
            {
                try { clientPlat = SanitizeAsciiHeaderValue(_clientPlatformProvider(), 64); }
                catch { clientPlat = null; }
            }
            string clientFam = null;
            if (_clientPlatformFamilyProvider != null)
            {
                try { clientFam = SanitizeAsciiHeaderValue((_clientPlatformFamilyProvider() ?? string.Empty).Trim().ToLowerInvariant(), 64); }
                catch { clientFam = null; }
            }
            string trafficClassHeader = null;
            string validationRunIdHeader = null;
            if (_trafficClassProvider != null)
            {
                try
                {
                    TrafficClassContext tc = _trafficClassProvider();
                    trafficClassHeader = SanitizeAsciiHeaderValue(tc.WireValue, 32);
                    if (tc.TrafficClass == TrafficClass.Validation && TrafficClassWire.IsValidValidationRunId(tc.ValidationRunId))
                        validationRunIdHeader = SanitizeAsciiHeaderValue(tc.ValidationRunId, 64);
                }
                catch
                {
                    trafficClassHeader = null;
                    validationRunIdHeader = null;
                }
            }
            if (rawUtf8.Length >= GzipThresholdBytes)
            {
                byte[] gzipped = CompressGzip(rawUtf8);
                if (gzipped.Length < rawUtf8.Length)
                    return new BatchHttpRequest(_batchUrl, _secret, gzipped, true, rawUtf8.Length, clientRev, clientVer, clientChan, clientPlat, clientFam, trafficClassHeader, validationRunIdHeader);
            }
            return new BatchHttpRequest(_batchUrl, _secret, rawUtf8, false, rawUtf8.Length, clientRev, clientVer, clientChan, clientPlat, clientFam, trafficClassHeader, validationRunIdHeader);
        }

        /// <summary>Returns true to continue draining immediately, false to stop and respect backoff.</summary>
        private bool ProcessBatchResponse(IReadOnlyList<EventQueueRecord> batch, BatchHttpResult response)
        {
            if (_disposed)
                return false;

            double headerRetryAfter = ParseRetryAfterSeconds(response.RetryAfterHeader, _utcNow());
            bool confirmed = response.HttpStatusCode == 401 && !response.IsNetworkError && !response.IsHtml
                && headerRetryAfter == 0 && AnalyticsJsonWriter.HasRootField(response.BodyText, "detail", "unauthorized");
            bool stopForCredential = confirmed && _previousUnauthorized;
            _previousUnauthorized = confirmed;

            if (response.IsNetworkError)
            {
                EnterBackoff(headerRetryAfter);
                AnalyticsLog.LogWarning($"[ZGS.Analytics] Batch retained after network error (HTTP {response.HttpStatusCode}).");
                return false;
            }

            long status = response.HttpStatusCode;

            // Check 401/403 and 413 BEFORE HTML check so HTML proxy/CDN auth or size-limit
            // error pages still trigger auth pause and payload bisection properly.
            if (status == 401 || status == 403)
            {
                lock (_stateLock)
                {
                    _authPaused = true;
                    if (stopForCredential) _notBefore = double.PositiveInfinity;
                }
                if (stopForCredential)
                {
                    // Credentials are immutable for this transport. Reinitialization installs a new one.
                    AnalyticsLog.LogWarning("[ZGS.Analytics] Repeated 401. Delivery paused until reinitialization.");
                    return false;
                }
                EnterBackoff(Math.Max(AuthFailureMinPauseSeconds, headerRetryAfter));
                AnalyticsLog.LogWarning(
                    $"[ZGS.Analytics] Analytics auth rejected (HTTP {status}); paused delivery and retained {_store.Count} queued event(s).");
                return false;
            }

            if (status == 413)
            {
                if (batch.Count > 1)
                {
                    lock (_stateLock) _effectiveBatchCap = Math.Max(1, batch.Count / 2);
                    if (headerRetryAfter > 0.0)
                    {
                        EnterBackoff(headerRetryAfter);
                        return false;
                    }
                    return true;
                }
                if (headerRetryAfter > 0.0)
                {
                    EnterBackoff(headerRetryAfter);
                    return false;
                }
                if (_store.TryQuarantine(batch[0].SequenceId, 413, "payload_too_large"))
                {
                    lock (_stateLock) { _failures = 0; _notBefore = 0; }
                    AnalyticsLog.LogWarning("[ZGS.Analytics] Quarantined oversized single event (HTTP 413).");
                    return true;
                }
                EnterBackoff(headerRetryAfter);
                return false;
            }

            if (response.IsHtml)
            {
                EnterBackoff(headerRetryAfter);
                AnalyticsLog.LogWarning($"[ZGS.Analytics] Batch retained after HTML response (HTTP {status}).");
                return false;
            }

            // Parse structured v2 per-item response (200, 400, 409, 422, 429, 503).
            if (status == 200 || status == 400 || status == 409 || status == 422 || status == 429 || status == 503)
            {
                BatchResponseParseStatus parseStatus =
                    AnalyticsJsonWriter.ParseV2BatchResponse(response.BodyText, out BatchResponseEnvelope envelope);

                if (parseStatus == BatchResponseParseStatus.ValidEnvelope)
                {
                    if (!ValidateEnvelopeAgainstBatch(envelope, batch))
                    {
                        // Identity/index mismatch in structured response: NEVER fall through to
                        // unstructured permanent-400 quarantine! Retain and back off.
                        EnterBackoff(headerRetryAfter);
                        AnalyticsLog.LogWarning(
                            $"[ZGS.Analytics] Rejected mismatched v2 batch response (HTTP {status}); retained batch.");
                        return false;
                    }

                    lock (_stateLock) _authPaused = false;
                    long responsePolicyGeneration = 0;
                    if (!string.IsNullOrEmpty(response.ExceptionPolicyHeader))
                    {
                        ExceptionPolicyStore.TryPeekHeaderGeneration(response.ExceptionPolicyHeader, out responsePolicyGeneration);
                        if (_onExceptionPolicyHeader != null)
                        {
                            try { _onExceptionPolicyHeader(response.ExceptionPolicyHeader); }
                            catch { }
                        }
                    }
                    var ackedSeqs = new List<long>(batch.Count);
                    var quarantineReqs = new List<QuarantineRequest>();
                    bool anyRetryable = false;
                    double maxItemRetryAfter = headerRetryAfter;

                    for (int i = 0; i < envelope.Results.Count; i++)
                    {
                        BatchItemOutcome item = envelope.Results[i];
                        EventQueueRecord rec = batch[item.Index];

                        if (item.HttpStatus == 200 &&
                            (string.Equals(item.Status, "accepted", StringComparison.Ordinal) ||
                             string.Equals(item.Status, "duplicate", StringComparison.Ordinal)))
                        {
                            ackedSeqs.Add(rec.SequenceId);
                        }
                        else if (item.HttpStatus == 422 &&
                                 string.Equals(item.Status, "rejected", StringComparison.Ordinal) &&
                                 string.Equals(item.Reason, ExceptionPolicyStore.ObsoleteExceptionRejectionReason, StringComparison.Ordinal))
                        {
                            // Explicit server policy terminal rejection for obsolete app_exception build:
                            // first guard against cross-node stale Edge rollback conflicts where the client
                            // already holds a newer/same-generation Allow for this exact event build.
                            long effectiveGen = item.PolicyGeneration > 0 ? item.PolicyGeneration : responsePolicyGeneration;
                            bool conflictWithNewerAllow =
                                AnalyticsJsonWriter.TryReadEventBuildIdentity(rec.EventJson, _canonicalAppId, out ExceptionBuildIdentity eventBuild) &&
                                ExceptionPolicyStore.HasNewerAllowConflict(eventBuild, effectiveGen);
                            if (conflictWithNewerAllow)
                            {
                                anyRetryable = true;
                            }
                            else
                            {
                                ackedSeqs.Add(rec.SequenceId);
                                Interlocked.Increment(ref _obsoleteExceptionDroppedCount);
                            }
                        }
                        else if (IsPermanentItemFailure(item.HttpStatus))
                        {
                            quarantineReqs.Add(new QuarantineRequest(
                                rec.SequenceId,
                                item.HttpStatus,
                                item.Reason ?? item.Status));
                        }
                        else
                        {
                            anyRetryable = true;
                            if (item.RetryAfterSeconds > maxItemRetryAfter)
                                maxItemRetryAfter = item.RetryAfterSeconds;
                        }
                    }

                    if (ackedSeqs.Count > 0)
                        _store.MarkAcknowledged(ackedSeqs);

                    bool anyQuarantineFailed = false;
                    if (quarantineReqs.Count > 0 && !_store.TryQuarantineBatch(quarantineReqs))
                        anyQuarantineFailed = true;

                    if (anyRetryable || anyQuarantineFailed)
                    {
                        EnterBackoff(maxItemRetryAfter);
                        return false;
                    }

                    lock (_stateLock)
                    {
                        _failures = 0;
                        _notBefore = 0;
                        if (_effectiveBatchCap < _maxBatchItems)
                            _effectiveBatchCap = Math.Min(_maxBatchItems, _effectiveBatchCap * 2);
                    }
                    return true;
                }

                if (parseStatus == BatchResponseParseStatus.MalformedStructured)
                {
                    // Corrupted structured v2 response (duplicate keys, non-string event_id,
                    // leading-zero index, etc.): NEVER quarantine events based on it!
                    EnterBackoff(headerRetryAfter);
                    AnalyticsLog.LogWarning(
                        $"[ZGS.Analytics] Rejected malformed structured v2 batch response (HTTP {status}); retained batch.");
                    return false;
                }
            }

            // Unstructured permanent 400/415/422 (e.g. batch-level JSON/encoding rejection):
            // bisect batch to isolate malformed event, quarantine singleton.
            if (status == 400 || status == 415 || status == 422)
            {
                if (batch.Count > 1)
                {
                    lock (_stateLock) _effectiveBatchCap = Math.Max(1, batch.Count / 2);
                    return true;
                }
                if (_store.TryQuarantine(batch[0].SequenceId, status, "permanent_http_rejection"))
                {
                    lock (_stateLock) { _failures = 0; _notBefore = 0; }
                    AnalyticsLog.LogWarning($"[ZGS.Analytics] Quarantined permanently rejected event (HTTP {status}).");
                    return true;
                }
            }

            // 429, 503, 5xx, or incomplete/malformed 200 body: retain everything and back off.
            EnterBackoff(headerRetryAfter);
            AnalyticsLog.LogWarning($"[ZGS.Analytics] Batch retained after HTTP {status}; backing off.");
            return false;
        }

        private static bool ValidateEnvelopeAgainstBatch(BatchResponseEnvelope envelope, IReadOnlyList<EventQueueRecord> batch)
        {
            if (envelope.SchemaVersion != 2 || envelope.Total != batch.Count || envelope.Results.Count != batch.Count)
                return false;

            var seen = new bool[batch.Count];
            for (int i = 0; i < envelope.Results.Count; i++)
            {
                BatchItemOutcome item = envelope.Results[i];
                if (item.Index < 0 || item.Index >= batch.Count || seen[item.Index])
                    return false;
                seen[item.Index] = true;

                // Accepted/duplicate responses MUST echo the exact sent event_id;
                // obsolete_exception_build 422 terminal ACKs MUST also echo exact event_id,
                // status="rejected", and correspond to an actual app_exception/error event!
                bool isAck = item.HttpStatus == 200 &&
                    (string.Equals(item.Status, "accepted", StringComparison.Ordinal) ||
                     string.Equals(item.Status, "duplicate", StringComparison.Ordinal));
                bool isObsoleteAck = item.HttpStatus == 422 &&
                    string.Equals(item.Reason, ExceptionPolicyStore.ObsoleteExceptionRejectionReason, StringComparison.Ordinal);
                if (isAck)
                {
                    if (!string.Equals(item.EventId, batch[item.Index].EventId, StringComparison.Ordinal))
                        return false;
                }
                else if (isObsoleteAck)
                {
                    if (!string.Equals(item.Status, "rejected", StringComparison.Ordinal))
                        return false;
                    if (!string.Equals(item.EventId, batch[item.Index].EventId, StringComparison.Ordinal))
                        return false;
                    if (!IsExceptionQueueRecord(batch[item.Index]))
                        return false;
                }
                else if (item.EventId != null &&
                         !string.Equals(item.EventId, batch[item.Index].EventId, StringComparison.Ordinal))
                {
                    return false;
                }
            }
            return true;
        }

        private static bool IsExceptionQueueRecord(EventQueueRecord record)
        {
            if (string.IsNullOrEmpty(record.EventJson))
                return false;
            if (!AnalyticsJsonWriter.TryReadRootStringField(record.EventJson, "event", out string eventName))
                return false;
            return string.Equals(eventName, "app_exception", StringComparison.Ordinal) ||
                   string.Equals(eventName, "error", StringComparison.Ordinal);
        }

        internal static bool IsPermanentItemFailure(int status) =>
            status is 400 or 409 or 413 or 415 or 422;

        internal static double ParseRetryAfterSeconds(string rawHeader, DateTimeOffset utcNow)
        {
            if (string.IsNullOrWhiteSpace(rawHeader))
                return 0.0;
            string trimmed = rawHeader.Trim();
            if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out double numeric))
            {
                if (double.IsNaN(numeric) || double.IsInfinity(numeric) || numeric <= 0.0)
                    return 0.0;
                return Math.Min(MaxServerRetryAfterSeconds, numeric);
            }
            if (DateTimeOffset.TryParse(
                    trimmed,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out DateTimeOffset retryAt))
            {
                double delta = (retryAt - utcNow).TotalSeconds;
                if (delta <= 0.0) return 0.0;
                return Math.Min(MaxServerRetryAfterSeconds, delta);
            }
            return 0.0;
        }

        private void EnterBackoff(double serverRetryAfterFloor)
        {
            lock (_stateLock)
            {
                _failures = Math.Min(_failures + 1, 10);
                double expCap = Math.Min(MaxBackoffSeconds, Math.Pow(2.0, _failures));
                double unit = Math.Max(0.0, Math.Min(1.0, _nextRandomUnit()));
                // Full Jitter in [0, expCap], strictly floored at server Retry-After
                // (local backoff capped at MaxBackoffSeconds=300s, server Retry-After honored up to 86400s).
                double jittered = unit * expCap;
                double floor = Math.Max(0.0, Math.Min(MaxServerRetryAfterSeconds, serverRetryAfterFloor));
                double delay = Math.Max(floor, jittered);
                _notBefore = _nowSeconds() + delay;
            }
        }

        private static byte[] CompressGzip(byte[] rawUtf8)
        {
            using var ms = new MemoryStream(rawUtf8.Length / 2 + 32);
            using (var gz = new GZipStream(ms, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
            {
                gz.Write(rawUtf8, 0, rawUtf8.Length);
            }
            return ms.ToArray();
        }
    }
}
