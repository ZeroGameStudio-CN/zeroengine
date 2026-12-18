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
        private static readonly HashSet<string> ValidStoreChannels = new(StringComparer.Ordinal)
        {
            "steam", "epic", "appstore", "googleplay", "taptap",
            "nintendo", "psn", "xbox", "direct", "editor", "other"
        };

        private readonly string _canonicalAppId;
        private readonly string _storeChannel;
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

            eventTransport = new BatchEventTransport(
                serverUrl,
                secret,
                canonicalAppId,
                eventStore,
                httpClient: httpClient);
            diagnosticTransport = ReferenceEquals(eventStore, diagnosticStore)
                ? eventTransport
                : new BatchEventTransport(
                    serverUrl,
                    secret,
                    canonicalAppId,
                    diagnosticStore,
                    httpClient: httpClient,
                    maxBatchItems: 10);
        }

        internal string CanonicalAppId => _canonicalAppId;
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
            if (_disposed)
                return false;

            if (!TryNormalizeEventName(eventName, out string normalizedEvent))
                return false;

            if (!options.TryFreezeV2Envelope(_canonicalAppId, out AnalyticsEventOptions frozen))
            {
                AnalyticsLog.LogWarning("[ZGS.Analytics] Event rejected because event_id or app_id is invalid for v2.");
                return false;
            }

            if (string.IsNullOrEmpty(SessionInfo.UserId) || string.IsNullOrEmpty(SessionInfo.SessionId))
            {
                if (!CoroutineRunner.IsMainThread())
                {
                    AnalyticsLog.LogWarning("[ZGS.Analytics] Event rejected on background thread before main-thread Initialize().");
                    return false;
                }
                SessionInfo.Initialize();
            }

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

            AnalyticsBootstrap.AddEventProperties(normalizedEvent, props);

            // Use immutable main-thread-captured snapshot so background callers never touch UnityEngine C++ getters.
            DeviceInfo.DeviceStaticSnapshot snap = DeviceInfo.GetCachedOrCaptureSnapshot();
            string appVersion = ExtractOverrideString(props, "app_version", snap.AppVersion, "0.0.0", 64);
            string platform = ExtractOverrideString(props, "platform", snap.Platform, "Unknown", 64);
            string country = ExtractOverrideString(props, "country", snap.Country, string.Empty, 16);
            string deviceModel = ExtractOverrideString(props, "device_model", snap.DeviceModel, string.Empty, 128);
            string buildId = snap.BuildGuid ?? string.Empty;
            if (buildId.Length > 128) buildId = buildId.Substring(0, 128);
            bool isEditor = snap.IsEditor;
            if (props.TryGetValue("is_editor", out object isEditorObj) && isEditorObj is bool customEditor)
                isEditor = customEditor;

            string json;
            try
            {
                json = SerializeV2Event(
                    eventId: frozen.EventId,
                    appId: _canonicalAppId,
                    eventName: normalizedEvent,
                    userId: SessionInfo.UserId,
                    sessionId: SessionInfo.SessionId,
                    ts: frozen.OccurredAtUnixMs,
                    seq: frozen.SessionEventSequence,
                    appVersion: appVersion,
                    platform: platform,
                    platformFamily: snap.PlatformFamily,
                    storeChannel: _storeChannel,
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
            LogEvent("app_exception", new Dictionary<string, object>
            {
                ["exception_message"] = error,
                ["exception_stacktrace"] = stackTrace?.Length > 1000 ? stackTrace.Substring(0, 1000) : stackTrace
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

        private static IAnalyticsEventStore CreateDefaultStore(
            string rawAppId,
            string subdir,
            int maxEvents,
            long maxBytes,
            bool useMemoryOnly)
        {
            if (useMemoryOnly)
                return new MemoryOnlyEventStore(maxEvents, maxBytes);

            string safeApp = AnalyticsEventOptions.TryNormalizeCanonicalAppId(rawAppId, out string canonical)
                ? canonical
                : "DEFAULT";
            string root = Path.Combine(Application.persistentDataPath, "zgs_analytics", subdir, safeApp);
            return new FileEventQueueStore(root, maxEvents: maxEvents, maxBytes: maxBytes);
        }

        private static string ResolveStoreChannel(string explicitChannel)
        {
            string candidate = !string.IsNullOrWhiteSpace(explicitChannel)
                ? explicitChannel
                : AnalyticsConfig.StoreChannel;
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                string lower = candidate.Trim().ToLowerInvariant();
                if (ValidStoreChannels.Contains(lower))
                    return lower;
            }
            return DeviceInfo.GetCachedOrCaptureSnapshot().DefaultStoreChannel;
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
