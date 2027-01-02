using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace ZGS.Analytics
{
    /// <summary>
    /// ZGS Server Provider (SDK 3.0 / Canonical Events v2).
    /// Persists events via a pluggable <see cref="IAnalyticsEventStore"/> (defaulting
    /// to single-writer CRC-checked <see cref="FileEventQueueStore"/> under
    /// <c>Application.persistentDataPath</c>, zero PlayerPrefs) and delivers gzipped
    /// batches to <c>POST /events/v2/batch</c> with <c>X-Analytics-Secret</c> header.
    /// </summary>
    public sealed class ZGSServerProvider : IAnalyticsEnqueueProvider, IAnalyticsFlushProvider, IDisposable
    {
        private readonly string _canonicalAppId;
        private readonly string _storeChannel;
        private readonly string _sessionStateDirectory;
        private readonly IAnalyticsEventStore _eventStore;
        private readonly IAnalyticsEventStore _diagnosticStore;
        private readonly BatchEventTransport _eventTransport;
        private readonly BatchEventTransport _diagnosticTransport;
        private readonly bool _ownsStores;
        private volatile bool _disposed;

        public ZGSServerProvider(
            string serverUrl,
            string secret,
            string appId = "DEFAULT",
            string storeChannel = null,
            bool? useMemoryOnlyStore = null)
        {
            ValidateConstructorInputs(serverUrl, appId, out _canonicalAppId);
            bool memoryOnly = useMemoryOnlyStore ?? AnalyticsConfig.UseMemoryOnlyEventStore;
            IAnalyticsEventStore createdEventStore = null;
            IAnalyticsEventStore createdDiagnosticStore = null;
            BatchEventTransport createdEventTransport = null;
            BatchEventTransport createdDiagnosticTransport = null;
            try
            {
                createdEventStore = CreateDefaultStore(_canonicalAppId, "events_v2", FileEventQueueStore.DefaultMaxEvents, FileEventQueueStore.DefaultMaxBytes, memoryOnly);
                createdDiagnosticStore = CreateDefaultStore(_canonicalAppId, "diagnostics_v2", 64, 1024 * 1024, memoryOnly);
                _eventStore = createdEventStore;
                _diagnosticStore = createdDiagnosticStore;
                _ownsStores = true;
                _sessionStateDirectory = memoryOnly ? null : ResolveDefaultSessionStateDirectory(_canonicalAppId);
                CreateTransports(
                    serverUrl, secret, _canonicalAppId, _eventStore, _diagnosticStore,
                    httpClient: null, storeChannel: storeChannel,
                    out _storeChannel, out createdEventTransport, out createdDiagnosticTransport);
                _eventTransport = createdEventTransport;
                _diagnosticTransport = createdDiagnosticTransport;
            }
            catch
            {
                try { createdEventTransport?.Dispose(); } catch { }
                try { if (!ReferenceEquals(createdDiagnosticTransport, createdEventTransport)) createdDiagnosticTransport?.Dispose(); } catch { }
                try { createdEventStore?.Dispose(); } catch { }
                try { if (!ReferenceEquals(createdDiagnosticStore, createdEventStore)) createdDiagnosticStore?.Dispose(); } catch { }
                throw;
            }
        }

        internal ZGSServerProvider(
            string serverUrl,
            string secret,
            string appId,
            IAnalyticsEventStore eventStore,
            IAnalyticsEventStore diagnosticStore = null,
            IEventBatchHttpClient httpClient = null,
            string storeChannel = null,
            bool ownsStores = false)
        {
            BatchEventTransport createdEventTransport = null;
            BatchEventTransport createdDiagnosticTransport = null;
            try
            {
                ValidateConstructorInputs(serverUrl, appId, out _canonicalAppId);
                _eventStore = eventStore ?? throw new ArgumentNullException(nameof(eventStore));
                _diagnosticStore = diagnosticStore ?? eventStore;
                _ownsStores = ownsStores;
                _sessionStateDirectory = null;
                CreateTransports(
                    serverUrl, secret, _canonicalAppId, _eventStore, _diagnosticStore,
                    httpClient: httpClient, storeChannel: storeChannel,
                    out _storeChannel, out createdEventTransport, out createdDiagnosticTransport);
                _eventTransport = createdEventTransport;
                _diagnosticTransport = createdDiagnosticTransport;
            }
            catch
            {
                try { createdEventTransport?.Dispose(); } catch { }
                try { if (!ReferenceEquals(createdDiagnosticTransport, createdEventTransport)) createdDiagnosticTransport?.Dispose(); } catch { }
                if (ownsStores)
                {
                    try { eventStore?.Dispose(); } catch { }
                    try { if (!ReferenceEquals(diagnosticStore, eventStore)) diagnosticStore?.Dispose(); } catch { }
                }
                throw;
            }
        }

        private static void ValidateConstructorInputs(string serverUrl, string appId, out string canonicalAppId)
        {
            if (string.IsNullOrWhiteSpace(serverUrl))
                throw new ArgumentException("serverUrl is required", nameof(serverUrl));
            if (!AnalyticsEventOptions.TryNormalizeCanonicalAppId(appId, out canonicalAppId))
                throw new ArgumentException($"Invalid canonical v2 app_id: '{appId}'", nameof(appId));
        }

        private static void CreateTransports(
            string serverUrl,
            string secret,
            string canonicalAppId,
            IAnalyticsEventStore eventStore,
            IAnalyticsEventStore diagnosticStore,
            IEventBatchHttpClient httpClient,
            string storeChannel,
            out string resolvedStoreChannel,
            out BatchEventTransport eventTransport,
            out BatchEventTransport diagnosticTransport)
        {
            if (CoroutineRunner.IsMainThread())
            {
                CoroutineRunner.RegisterMainThread();
                DeviceInfo.CaptureMainThreadSnapshot();
            }
            resolvedStoreChannel = ResolveStoreChannel(storeChannel);
            string capturedChannel = resolvedStoreChannel;
            Action<string> policyHandler = header =>
                ExceptionPolicyStore.ApplyHeader(header, CaptureBuildIdentity(canonicalAppId, capturedChannel));
            Func<string> revProvider = () => AnalyticsConfig.CodeRevision;
            Func<string> verProvider = () => DeviceInfo.GetCachedOrCaptureSnapshot().AppVersion;
            Func<string> chanProvider = () => capturedChannel;
            Func<string> platProvider = () => DeviceInfo.GetCachedOrCaptureSnapshot().Platform;
            Func<string> famProvider = () => DeviceInfo.GetCachedOrCaptureSnapshot().PlatformFamily;
            Func<TrafficClassContext> trafficClassProvider = TrafficClassRegistry.ResolveCurrent;

            eventTransport = new BatchEventTransport(
                serverUrl,
                secret,
                canonicalAppId,
                eventStore,
                httpClient: httpClient,
                onExceptionPolicyHeader: policyHandler,
                clientRevisionProvider: revProvider,
                clientVersionProvider: verProvider,
                clientChannelProvider: chanProvider,
                clientPlatformProvider: platProvider,
                clientPlatformFamilyProvider: famProvider,
                trafficClassProvider: trafficClassProvider);
            diagnosticTransport = ReferenceEquals(eventStore, diagnosticStore)
                ? eventTransport
                : new BatchEventTransport(
                    serverUrl,
                    secret,
                    canonicalAppId,
                    diagnosticStore,
                    httpClient: httpClient,
                    maxBatchItems: 10,
                    onExceptionPolicyHeader: policyHandler,
                    clientRevisionProvider: revProvider,
                    clientVersionProvider: verProvider,
                    clientChannelProvider: chanProvider,
                    clientPlatformProvider: platProvider,
                    clientPlatformFamilyProvider: famProvider,
                    trafficClassProvider: trafficClassProvider);
        }

        internal static ExceptionBuildIdentity CaptureBuildIdentity(string canonicalAppId, string storeChannel)
        {
            DeviceInfo.DeviceStaticSnapshot snap = DeviceInfo.GetCachedOrCaptureSnapshot();
            return new ExceptionBuildIdentity(
                appId: canonicalAppId,
                appVersion: snap.AppVersion,
                codeRevision: AnalyticsConfig.CodeRevision,
                buildGuid: snap.BuildGuid,
                platform: snap.Platform,
                platformFamily: snap.PlatformFamily,
                storeChannel: storeChannel,
                isEditor: snap.IsEditor);
        }

        internal string CanonicalAppId => _canonicalAppId;
        internal string SessionStateDirectory => _sessionStateDirectory;
        internal bool HasDurableEventStore => !_disposed && !_eventStore.IsLossyMemoryOnly;
        internal int PendingEventCount => _disposed ? 0 : _eventStore.Count;
        internal int PendingDiagnosticCount => _disposed || ReferenceEquals(_eventStore, _diagnosticStore) ? 0 : _diagnosticStore.Count;
        internal BatchEventTransport EventTransport => _eventTransport;
        internal BatchEventTransport DiagnosticTransport => _diagnosticTransport;

        public void Initialize(string userId)
        {
            if (_disposed) return;
            if (CoroutineRunner.IsMainThread())
            {
                CoroutineRunner.RegisterMainThread();
                DeviceInfo.CaptureMainThreadSnapshot();
            }
            SessionInfo.Initialize();
            SessionManager.Instance.TryBackfillPendingBackgroundSessionEnd(this);

            var props = DeviceInfo.ToDictionary();
            foreach (var kv in SessionInfo.ToDictionary())
                props[kv.Key] = kv.Value;

            TryLogEvent(
                "session_start",
                props,
                new AnalyticsEventOptions(durable: true));

            string uidPreview = SessionInfo.UserId.Length >= 8
                ? SessionInfo.UserId.Substring(0, 8)
                : SessionInfo.UserId;
            AnalyticsLog.Log($"[ZGS.Analytics] Initialized v2 ({_canonicalAppId}/{_storeChannel}): user={uidPreview}..., session #{SessionInfo.SessionNumber}");
        }

        public void LogEvent(string eventName, Dictionary<string, object> parameters = null)
        {
            TryLogEvent(eventName, parameters, default);
        }

        public bool TryLogEvent(
            string eventName,
            Dictionary<string, object> parameters,
            AnalyticsEventOptions options)
        {
            return TryLogEvent(eventName, parameters, options, sessionIdOverride: null, sequenceOverride: null);
        }

        internal bool TryLogEvent(
            string eventName,
            Dictionary<string, object> parameters,
            AnalyticsEventOptions options,
            string sessionIdOverride,
            long? sequenceOverride = null)
        {
            if (_disposed)
                return false;

            if (!TryNormalizeEventName(eventName, out string normalizedEvent))
                return false;

            if (!options.TryFreezeV2Envelope(_canonicalAppId, out AnalyticsEventOptions frozen, sequenceOverride))
            {
                AnalyticsLog.LogWarning("[ZGS.Analytics] Event rejected because event_id or app_id is invalid for v2.");
                return false;
            }

            if (!EnsureSessionInitializedForLog())
                return false;

            string effectiveSessionId = ResolveEffectiveSessionId(sessionIdOverride);

            var props = parameters != null
                ? new Dictionary<string, object>(parameters)
                : new Dictionary<string, object>();

            // Envelope-owned fields never leak into props.
            props.Remove("event_id");
            props.Remove("_ingest_meta");
            props.Remove("secret");

            if (normalizedEvent != DiagnosticReporter.EventName &&
                IdentityManager.HasAnyIdentity &&
                !props.ContainsKey("identities"))
            {
                props["identities"] = IdentityManager.ToList();
            }

            bool isWorkerReplay =
                props.TryGetValue("worker_thread_replay", out object replayFlagObj) &&
                replayFlagObj is bool replayFlag &&
                replayFlag;

            bool isExceptionEvent =
                string.Equals(normalizedEvent, "app_exception", StringComparison.Ordinal) ||
                string.Equals(normalizedEvent, "error", StringComparison.Ordinal);

            // Enforce strict app ownership ONLY on worker replays; leave ordinary business props untouched.
            if (isWorkerReplay && props.TryGetValue("app_id", out object targetAppObj))
            {
                props.Remove("app_id");
                if (targetAppObj is string targetAppRaw && !string.IsNullOrWhiteSpace(targetAppRaw))
                {
                    if (!string.Equals(targetAppRaw.Trim(), _canonicalAppId, StringComparison.OrdinalIgnoreCase))
                        return false;
                }
            }

            AnalyticsBootstrap.AddEventProperties(
                normalizedEvent,
                props,
                skipReservedIdentityKeys: isWorkerReplay || isExceptionEvent);
            if (isExceptionEvent)
            {
                props = ExceptionReporter.EnsureExceptionCodeRevision(
                    normalizedEvent, props, AnalyticsConfig.CodeRevision);
            }

            // Use immutable main-thread-captured snapshot so background callers never touch UnityEngine C++ getters.
            DeviceInfo.DeviceStaticSnapshot snap = DeviceInfo.GetCachedOrCaptureSnapshot();
            string appVersion = isWorkerReplay
                ? ExtractOverrideString(props, "app_version", "unknown", "unknown", 64)
                : ExtractOverrideString(props, "app_version", snap.AppVersion, "0.0.0", 64);
            string platform = ExtractOverrideString(props, "platform", snap.Platform, "Unknown", 64);
            // Only worker replays may override canonical v2 platform_family, store_channel, and build_id
            // (with strict v2 enum validation); ordinary business events preserve exact baseline envelope fields.
            string platformFamily = snap.PlatformFamily;
            string storeChannel = _storeChannel;
            string country = ExtractOverrideString(props, "country", snap.Country, string.Empty, 16);
            string deviceModel = ExtractOverrideString(props, "device_model", snap.DeviceModel, string.Empty, 128);
            string buildId = snap.BuildGuid ?? string.Empty;
            bool isEditor = snap.IsEditor;
            if (props.TryGetValue("is_editor", out object isEditorObj) && isEditorObj is bool customEditor)
                isEditor = customEditor;

            if (!isWorkerReplay)
            {
                TrafficClassContext tc = TrafficClassRegistry.ResolveCurrent();
                if (tc.TrafficClass == TrafficClass.Validation && !tc.IsValidForWire(out string tcError))
                {
                    AnalyticsLog.LogWarning($"[ZGS.Analytics] Rejected validation event due to invalid TrafficClassContext ({tcError}).");
                    return false;
                }

                bool writeDiagnosticProps = normalizedEvent != DiagnosticReporter.EventName ||
                                            tc.TrafficClass == TrafficClass.Validation ||
                                            TrafficClassRegistry.HasExplicitConfiguration;
                if (writeDiagnosticProps)
                {
                    props["traffic_class"] = tc.WireValue;
                    if (!string.IsNullOrEmpty(tc.SteamBranch) && !props.ContainsKey("steam_branch"))
                        props["steam_branch"] = tc.SteamBranch;
                }

                if (tc.TrafficClass == TrafficClass.Validation)
                {
                    isEditor = true;
                    props["is_debug_run"] = true;
                    props["validation_run_id"] = tc.ValidationRunId;
                }
                else if (tc.TrafficClass == TrafficClass.Development)
                {
                    if (TrafficClassRegistry.HasExplicitConfiguration)
                    {
                        isEditor = true;
                        props["is_debug_run"] = true;
                    }
                    else if (writeDiagnosticProps && !props.ContainsKey("is_debug_run"))
                    {
                        props["is_debug_run"] = true;
                    }
                }
                else
                {
                    if (writeDiagnosticProps && !props.ContainsKey("is_debug_run"))
                        props["is_debug_run"] = false;
                }
            }

            bool incompleteReplayIdentity = false;
            if (isWorkerReplay)
            {
                bool hasValidReplayVersion =
                    props.TryGetValue("app_version", out object rvObj) &&
                    rvObj is string rvStr &&
                    !string.IsNullOrWhiteSpace(rvStr) &&
                    !string.Equals(rvStr.Trim(), "unknown", StringComparison.OrdinalIgnoreCase);
                bool hasValidReplayPlatform =
                    props.TryGetValue("platform", out object rpObj) &&
                    rpObj is string rpStr &&
                    !string.IsNullOrWhiteSpace(rpStr);
                bool hasValidReplayChannel = false;

                if (props.TryGetValue("platform_family", out object pfObj) &&
                    pfObj is string pfStr &&
                    TryNormalizeValidPlatformFamily(pfStr, out string validFamily))
                {
                    platformFamily = validFamily;
                }
                if (props.TryGetValue("store_channel", out object scObj) &&
                    scObj is string scStr &&
                    !string.IsNullOrWhiteSpace(scStr))
                {
                    string candChan = scStr.Trim().ToLowerInvariant();
                    if (DeviceInfo.IsValidStoreChannel(candChan))
                    {
                        storeChannel = candChan;
                        hasValidReplayChannel = true;
                    }
                }
                if (props.TryGetValue("build_id", out object bidObj) &&
                    bidObj is string bidStr &&
                    !string.IsNullOrWhiteSpace(bidStr))
                {
                    buildId = bidStr.Trim();
                }
                bool upstreamIncomplete =
                    props.TryGetValue("worker_thread_replay_incomplete_identity", out object incObj) &&
                    incObj is bool incFlag &&
                    incFlag;
                incompleteReplayIdentity =
                    upstreamIncomplete ||
                    !hasValidReplayVersion ||
                    !hasValidReplayPlatform ||
                    !hasValidReplayChannel;
                if (incompleteReplayIdentity)
                    props["worker_thread_replay_incomplete_identity"] = true;

                // Strip envelope-owned replay identity keys from props after extracting to top-level envelope.
                props.Remove("app_version");
                props.Remove("platform");
                props.Remove("platform_family");
                props.Remove("store_channel");
                props.Remove("build_id");
                props.Remove("is_editor");
            }
            if (buildId.Length > 128) buildId = buildId.Substring(0, 128);

            if (isExceptionEvent && !incompleteReplayIdentity)
            {
                string eventCodeRevision = props.TryGetValue("code_revision", out object revObj) && revObj != null
                    ? ExceptionVersionNormalizer.NormalizeCodeRevision(revObj.ToString())
                    : string.Empty;
                var eventIdentity = new ExceptionBuildIdentity(
                    appId: _canonicalAppId,
                    appVersion: appVersion,
                    codeRevision: eventCodeRevision,
                    buildGuid: buildId,
                    platform: platform,
                    platformFamily: platformFamily,
                    storeChannel: storeChannel,
                    isEditor: isEditor);
                ExceptionBuildIdentity currentIdentity = CaptureBuildIdentity(_canonicalAppId, _storeChannel);
                if (ExceptionPolicyStore.IsMutedForEvent(eventIdentity, currentIdentity, isWorkerReplay))
                {
                    ExceptionPolicyStore.RecordMutedException();
                    // Clean terminal suppression: never fail-return false so callers do not retry-loop.
                    return true;
                }
            }

            string json;
            try
            {
                json = SerializeV2Event(
                    eventId: frozen.EventId,
                    appId: _canonicalAppId,
                    eventName: normalizedEvent,
                    userId: SessionInfo.UserId,
                    sessionId: effectiveSessionId,
                    ts: frozen.OccurredAtUnixMs,
                    seq: frozen.SessionEventSequence,
                    appVersion: appVersion,
                    platform: platform,
                    platformFamily: platformFamily,
                    storeChannel: storeChannel,
                    isEditor: isEditor,
                    country: country,
                    deviceModel: deviceModel,
                    buildId: buildId,
                    props: props);
            }
            catch (Exception ex)
            {
                AnalyticsLog.LogWarning($"[ZGS.Analytics] Failed to serialize v2 event: {ex.Message}");
                return false;
            }

            if (normalizedEvent == DiagnosticReporter.EventName)
            {
                if (Encoding.UTF8.GetByteCount(json) > 15000)
                    return false;
                return _diagnosticStore.Enqueue(frozen.EventId, json, frozen.Durable);
            }

            return _eventStore.Enqueue(frozen.EventId, json, frozen.Durable);
        }

        public void SetUserProperty(string key, object value)
        {
            if (string.IsNullOrWhiteSpace(key)) return;
            LogEvent("set_user_property", new Dictionary<string, object> { [key] = value });
        }

        public void TrackScreen(string screenName)
        {
            LogEvent("screen_view", new Dictionary<string, object> { ["screen_name"] = screenName });
        }

        public void LogError(string error, string stackTrace)
        {
            var identity = CaptureBuildIdentity(_canonicalAppId, _storeChannel);
            if (ExceptionPolicyStore.IsMuted(identity))
            {
                ExceptionPolicyStore.RecordMutedException();
                return;
            }

            string sanitizedMessage = ExceptionReporter.Sanitize(error ?? string.Empty);
            if (sanitizedMessage.Length > 512)
                sanitizedMessage = sanitizedMessage.Substring(0, 512);
            string stackTop = ExceptionReporter.BuildStackTop(stackTrace ?? string.Empty);
            LogEvent("app_exception", new Dictionary<string, object>
            {
                ["schema_version"] = 1,
                ["fatal"] = false,
                ["exception_type"] = ExceptionReporter.ExtractExceptionType(error),
                ["message"] = sanitizedMessage,
                ["stack_hash"] = ExceptionReporter.ComputeStackHash(stackTrace ?? string.Empty),
                ["stack_top"] = stackTop,
                ["exception_message"] = sanitizedMessage,
                ["exception_stacktrace"] = stackTop
            });
        }

        public void EndSession(int durationSeconds)
        {
            if (_disposed) return;
            TryLogEvent(
                "session_end",
                new Dictionary<string, object>
                {
                    ["duration_seconds"] = durationSeconds,
                    ["session_number"] = SessionInfo.SessionNumber
                },
                new AnalyticsEventOptions(durable: true));

            FlushPersistence(500);
            Flush();
        }

        public void Flush()
        {
            if (_disposed) return;
            _eventTransport.TriggerFlush();
            if (!ReferenceEquals(_eventTransport, _diagnosticTransport))
                _diagnosticTransport.TriggerFlush();
        }

        public void FlushPersistence(int timeoutMs = 500)
        {
            int budget = Math.Max(20, timeoutMs);
            var sw = Stopwatch.StartNew();
            _eventStore.FlushPersistence(budget);
            if (!ReferenceEquals(_eventStore, _diagnosticStore))
            {
                int remaining = budget - (int)sw.ElapsedMilliseconds;
                if (remaining > 10)
                    _diagnosticStore.FlushPersistence(remaining);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            // Cancel in-flight HTTP flushes BEFORE flushing & disposing stores so late
            // HTTP responses can never read or mutate a disposed store.
            _eventTransport.Dispose();
            if (!ReferenceEquals(_eventTransport, _diagnosticTransport))
                _diagnosticTransport.Dispose();

            FlushPersistence(500);
            if (!_ownsStores) return;
            _eventStore.Dispose();
            if (!ReferenceEquals(_eventStore, _diagnosticStore))
                _diagnosticStore.Dispose();
        }

        private static bool EnsureSessionInitializedForLog()
        {
            if (!string.IsNullOrEmpty(SessionInfo.UserId) && !string.IsNullOrEmpty(SessionInfo.SessionId))
                return true;

            if (!CoroutineRunner.IsMainThread())
            {
                AnalyticsLog.LogWarning("[ZGS.Analytics] Event rejected on background thread before main-thread Initialize().");
                return false;
            }

            SessionInfo.Initialize();
            return true;
        }

        private static string ResolveEffectiveSessionId(string sessionIdOverride)
        {
            return !string.IsNullOrWhiteSpace(sessionIdOverride)
                ? sessionIdOverride.Trim()
                : SessionInfo.SessionId;
        }

        private static string ResolveDefaultSessionStateDirectory(string canonicalAppId)
        {
            string partition = AnalyticsBootstrap.QueuePartition(Application.isEditor, UnityEngine.Debug.isDebugBuild);
            return Path.Combine(Application.persistentDataPath, "zgs_analytics", partition, "session_state", canonicalAppId);
        }

        private static IAnalyticsEventStore CreateDefaultStore(
            string canonicalAppId,
            string subdir,
            int maxEvents,
            long maxBytes,
            bool useMemoryOnly)
        {
            if (useMemoryOnly)
                return new MemoryOnlyEventStore(maxEvents, maxBytes);

            string partition = AnalyticsBootstrap.QueuePartition(Application.isEditor, UnityEngine.Debug.isDebugBuild);
            string root = Path.Combine(Application.persistentDataPath, "zgs_analytics", partition, subdir, canonicalAppId);
            return new FileEventQueueStore(root, maxEvents, maxBytes, preserveEditorRows: partition.Length == 0);
        }

        private static string ResolveStoreChannel(string explicitChannel)
        {
            return DeviceInfo.ResolveEffectiveStoreChannel(explicitChannel, out _);
        }

        private static bool TryNormalizeEventName(string rawName, out string normalized)
        {
            normalized = null;
            if (string.IsNullOrWhiteSpace(rawName))
                return false;
            string lower = rawName.Trim().ToLowerInvariant();
            if (lower.Length == 0 || lower.Length > 64)
                return false;
            char first = lower[0];
            if (!((first >= 'a' && first <= 'z') || (first >= '0' && first <= '9')))
                return false;
            for (int i = 1; i < lower.Length; i++)
            {
                char c = lower[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '.' || c == '-';
                if (!ok) return false;
            }
            normalized = lower;
            return true;
        }

        private static bool TryNormalizeValidPlatformFamily(string raw, out string normalized)
        {
            normalized = string.Empty;
            if (string.IsNullOrWhiteSpace(raw))
                return false;
            string cand = raw.Trim().ToLowerInvariant();
            switch (cand)
            {
                case "pc":
                case "ios":
                case "android":
                case "switch":
                case "ps":
                case "xbox":
                case "web":
                case "other":
                    normalized = cand;
                    return true;
                default:
                    return false;
            }
        }

        private static string ExtractOverrideString(
            Dictionary<string, object> props,
            string key,
            string fallback,
            string defaultNonEmpty,
            int maxLen)
        {
            string value = fallback;
            if (props.TryGetValue(key, out object obj) && obj is string s && !string.IsNullOrWhiteSpace(s))
                value = s.Trim();
            if (string.IsNullOrWhiteSpace(value))
                value = defaultNonEmpty;
            if (value.Length > maxLen)
                value = value.Substring(0, maxLen);
            return value;
        }

        private static string SerializeV2Event(
            string eventId,
            string appId,
            string eventName,
            string userId,
            string sessionId,
            long ts,
            long seq,
            string appVersion,
            string platform,
            string platformFamily,
            string storeChannel,
            bool isEditor,
            string country,
            string deviceModel,
            string buildId,
            Dictionary<string, object> props)
        {
            var sb = new StringBuilder(512);
            sb.Append('{');
            AnalyticsJsonWriter.AppendProperty(sb, "event_id", eventId);
            sb.Append(",\"schema_version\":2,");
            AnalyticsJsonWriter.AppendProperty(sb, "app_id", appId);
            sb.Append(',');
            AnalyticsJsonWriter.AppendProperty(sb, "event", eventName);
            sb.Append(',');
            AnalyticsJsonWriter.AppendProperty(sb, "user_id", userId);
            sb.Append(',');
            AnalyticsJsonWriter.AppendProperty(sb, "session_id", sessionId);
            sb.Append(",\"ts\":");
            sb.Append(ts.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"seq\":");
            sb.Append(Math.Max(0, seq).ToString(CultureInfo.InvariantCulture));
            sb.Append(',');
            AnalyticsJsonWriter.AppendProperty(sb, "app_version", appVersion);
            sb.Append(',');
            AnalyticsJsonWriter.AppendProperty(sb, "platform", platform);
            sb.Append(',');
            AnalyticsJsonWriter.AppendProperty(sb, "platform_family", platformFamily);
            sb.Append(',');
            AnalyticsJsonWriter.AppendProperty(sb, "store_channel", storeChannel);
            sb.Append(",\"is_editor\":");
            sb.Append(isEditor ? "true" : "false");
            if (!string.IsNullOrEmpty(country))
            {
                sb.Append(',');
                AnalyticsJsonWriter.AppendProperty(sb, "country", country);
            }
            if (!string.IsNullOrEmpty(deviceModel))
            {
                sb.Append(',');
                AnalyticsJsonWriter.AppendProperty(sb, "device_model", deviceModel);
            }
            if (!string.IsNullOrEmpty(buildId))
            {
                sb.Append(',');
                AnalyticsJsonWriter.AppendProperty(sb, "build_id", buildId);
            }
            sb.Append(",\"props\":");
            AnalyticsJsonWriter.AppendValue(sb, props);
            sb.Append('}');
            return sb.ToString();
        }
    }
}
