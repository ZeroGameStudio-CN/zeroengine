using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZGS.Analytics
{
    public static class AnalyticsBootstrap
    {
        public static bool IsAutomationIsolated { get; private set; }
        public static AnalyticsBuildPurpose RuntimeBuildPurpose { get; private set; }
        public static bool IsEventDeliveryEnabled => AnalyticsConfig.IsConfigured;
        private static bool started;
        private static bool defaultEventDeliveryActive;
        private static Func<string, IReadOnlyDictionary<string, object>> eventPropertyProvider;
        private static string eventCredential;
        private static bool explicitEventDeliveryConfigured;
        private static bool forceDevelopment;
        private static string uploadCredential;
        private static string canaryUploadCredential;
        private static string configuredStoreChannel;
        private static string configuredCodeRevision;
        private static ExceptionReportingOptions pendingExceptionReportingOptions;
        private static bool enableExceptionReportingRequested;

        public static string ConfiguredCodeRevision => configuredCodeRevision ?? string.Empty;
        internal static bool IsForceDevelopment => forceDevelopment;

        /// <summary>
        /// Supply the app's v2 credential before BeforeSceneLoad. Pass null or empty to opt out.
        /// Editor sessions require an explicit opt-in. For release-mode test players set development.
        /// </summary>
        public static void ConfigureEventDelivery(string credential, bool development = false)
        {
            if (started)
                throw new InvalidOperationException("Event delivery must be configured before initialization.");
            eventCredential = credential ?? string.Empty;
            explicitEventDeliveryConfigured = true;
            forceDevelopment = development;
        }

        /// <summary>
        /// Supply the app's upload credential(s) after SubsystemRegistration (e.g. AfterAssembliesLoaded
        /// or BeforeSplashScreen) and before BeforeSceneLoad. Pass null or empty to opt out
        /// (overrides the serialized asset value and prevents legacy asset fallback).
        /// </summary>
        public static void ConfigureUploadDelivery(string uploadSecret, string canaryUploadSecret = null)
        {
            if (started)
                throw new InvalidOperationException("Upload delivery must be configured before initialization.");
            uploadCredential = uploadSecret ?? string.Empty;
            canaryUploadCredential = canaryUploadSecret ?? string.Empty;
        }

        internal static string QueuePartition(bool editor, bool debugBuild)
        {
            if (TrafficClassRegistry.HasExplicitConfiguration)
            {
                TrafficClass tc = TrafficClassRegistry.ResolveCurrent().TrafficClass;
                if (tc == TrafficClass.Validation) return "validation";
                if (tc == TrafficClass.Development) return editor ? "editor" : "development";
            }
            return editor ? "editor" : debugBuild || forceDevelopment ? "development" : string.Empty;
        }

        /// <summary>Registers optional event properties before SDK startup.</summary>
        public static void ConfigureEventProperties(Func<string, IReadOnlyDictionary<string, object>> provider)
        {
            if (started)
                throw new InvalidOperationException("Analytics event properties must be configured before initialization.");
            eventPropertyProvider = provider;
        }

        /// <summary>
        /// Supplies the runtime effective store channel (e.g. "steam" on Steam Player builds or
        /// "editor" in Unity Editor) before SDK startup so Events v2 and FeedbackContext.json
        /// always agree on store_channel. Pass null or empty to clear and fall back to config/defaults.
        /// </summary>
        public static void ConfigureStoreChannel(string storeChannel)
        {
            if (started)
                throw new InvalidOperationException("Store channel must be configured before initialization.");
            if (string.IsNullOrWhiteSpace(storeChannel))
            {
                configuredStoreChannel = null;
                return;
            }

            string normalized = storeChannel.Trim().ToLowerInvariant();
            if (!DeviceInfo.IsValidStoreChannel(normalized))
            {
                Debug.LogWarning("[ZGS.Analytics] Ignored invalid store channel override.");
                return;
            }

            configuredStoreChannel = normalized;
            AnalyticsConfig.StoreChannel = normalized;
        }

        /// <summary>
        /// Supplies the build's code revision (e.g. Plastic changeset "20818"/"cs:20818" or Git revision)
        /// so app_exception telemetry and X-ZGS-Client-Revision headers carry exact build provenance.
        /// Invalid or "unknown" values are safely ignored.
        /// </summary>
        public static void ConfigureCodeRevision(string rawRevision)
        {
            string normalized = ExceptionVersionNormalizer.NormalizeCodeRevision(rawRevision);
            configuredCodeRevision = normalized;
            AnalyticsConfig.CodeRevision = normalized;
            ExceptionReporter.ConfigureCodeRevision(normalized);
        }

        /// <summary>
        /// Opts in to the shared managed <see cref="ExceptionReporter"/> pipeline (sanitization, dedup,
        /// recurring escalation, worker fatal disk spool/replay, and server-driven mute enforcement).
        /// </summary>
        public static void EnableExceptionReporting(ExceptionReportingOptions options = null)
        {
            pendingExceptionReportingOptions = options;
            enableExceptionReportingRequested = true;
            if (started && !IsAutomationIsolated && ShouldEnableExceptionReporter(options))
            {
                ExceptionReporter.Enable(options);
                ExceptionReporter.ScheduleStartupReplayOnMainThread();
            }
        }

        internal static bool IsDefaultEventDeliveryActive =>
            defaultEventDeliveryActive &&
            !forceDevelopment &&
            !IsAutomationIsolated &&
            AnalyticsConfig.IsConfigured &&
            AnalyticsBuildDelivery.AllowsNormalEventDelivery(RuntimeBuildPurpose);

        internal static bool IsDefaultDurableEventStoreActiveForApp(string appId) =>
            IsDefaultEventDeliveryActive &&
            !AnalyticsConfig.UseMemoryOnlyEventStore &&
            AnalyticsService.HasDurableEventStoreForApp(appId);

        internal static void InvalidateDefaultEventDelivery() =>
            defaultEventDeliveryActive = false;

        private static bool ShouldEnableExceptionReporter(ExceptionReportingOptions options)
        {
            // Explicit custom EventSink callers own their delivery boundary; default SDK reporting
            // strictly honors active normal event delivery (never spools/replays for Off/AdvisoryOnly/dev builds).
            if (options?.EventSink != null)
                return true;
            return IsDefaultEventDeliveryActive;
        }

        internal static void AddEventProperties(
            string eventName,
            Dictionary<string, object> properties,
            bool skipReservedIdentityKeys = false)
        {
            try
            {
                var additional = eventPropertyProvider?.Invoke(eventName);
                if (additional == null) return;
                foreach (var entry in additional)
                {
                    if (string.IsNullOrEmpty(entry.Key) || entry.Value == null)
                        continue;
                    if (IsAlwaysForbiddenGlobalPropertyKey(entry.Key))
                        continue;
                    if (skipReservedIdentityKeys && IsReservedIdentityKey(entry.Key))
                        continue;
                    properties.TryAdd(entry.Key, entry.Value);
                }
            }
            catch (Exception exception)
            {
                AnalyticsLog.LogWarning("[ZGS.Analytics] Optional event properties unavailable: " + exception.GetType().Name);
            }
        }

        private static bool IsAlwaysForbiddenGlobalPropertyKey(string key) =>
            string.Equals(key, "event_id", StringComparison.Ordinal) ||
            string.Equals(key, "_ingest_meta", StringComparison.Ordinal) ||
            string.Equals(key, "secret", StringComparison.Ordinal) ||
            string.Equals(key, "worker_thread_replay", StringComparison.Ordinal) ||
            string.Equals(key, "worker_thread_replay_incomplete_identity", StringComparison.Ordinal);

        private static bool IsReservedIdentityKey(string key) =>
            string.Equals(key, "app_id", StringComparison.Ordinal) ||
            string.Equals(key, "app_version", StringComparison.Ordinal) ||
            string.Equals(key, "platform", StringComparison.Ordinal) ||
            string.Equals(key, "platform_family", StringComparison.Ordinal) ||
            string.Equals(key, "store_channel", StringComparison.Ordinal) ||
            string.Equals(key, "is_editor", StringComparison.Ordinal) ||
            string.Equals(key, "build_id", StringComparison.Ordinal) ||
            string.Equals(key, "code_revision", StringComparison.Ordinal);

        // Configure from AfterAssembliesLoaded, before any SDK service is used.
        public static void DisableForAutomation()
        {
            if (started)
                throw new System.InvalidOperationException("Analytics isolation must precede initialization.");
            IsAutomationIsolated = true;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStartup()
        {
            IsAutomationIsolated = false;
            RuntimeBuildPurpose = AnalyticsBuildPurpose.Off;
            started = false;
            defaultEventDeliveryActive = false;
            eventPropertyProvider = null;
            eventCredential = null;
            explicitEventDeliveryConfigured = false;
            forceDevelopment = false;
            uploadCredential = null;
            canaryUploadCredential = null;
            configuredStoreChannel = null;
            configuredCodeRevision = null;
            pendingExceptionReportingOptions = null;
            enableExceptionReportingRequested = false;
            AnalyticsConfig.StoreChannel = null;
            AnalyticsConfig.CodeRevision = null;
            AnalyticsConfig.RouteSelector = null;
            AnalyticsConfig.Secret = null;
            AnalyticsConfig.UploadSecret = null;
            AnalyticsConfig.CanaryUploadSecret = null;
            AnalyticsConfig.CellularBackgroundUploadMaxBytes = AnalyticsConfig.DefaultCellularBackgroundUploadMaxBytes;
            AnalyticsConfig.AllowLargeBackgroundUploadsOnCellular = false;
            TrafficClassRegistry.Clear();
            ExceptionPolicyStore.Reset();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void AutoInitialize()
        {
            started = true;
            if (IsAutomationIsolated) return;
            var config = Resources.Load<ZGSAnalyticsConfig>("ZGSAnalyticsConfig");
            if (config == null)
            {
                // Keep unconfigured startup completely silent (zero log/disk/network/GameObject side effects)
                // for consumers installing this package solely for Leaderboards or PlayerRouting.
                return;
            }

            if (!Application.isEditor && eventCredential == null && config.EnableAnalytics)
                ApplyPackagedBuildDelivery(config, isEditor: false, isDebugBuild: Debug.isDebugBuild);

            Initialize(config, Application.isEditor);
        }

        internal static void ApplyPackagedBuildDelivery(
            ZGSAnalyticsConfig config,
            bool isEditor = false,
            bool isDebugBuild = false,
            Func<string> purposeReader = null,
            Func<string, string> credentialReader = null)
        {
            if (isEditor)
            {
                RuntimeBuildPurpose = AnalyticsBuildPurpose.Off;
                return;
            }

            string rawPurpose = null;
            try
            {
                rawPurpose = (purposeReader ?? AnalyticsBuildDelivery.ReadPackagedPurposeText)();
            }
            catch (Exception)
            {
                rawPurpose = null;
            }

            AnalyticsBuildPurpose packagedPurpose =
                AnalyticsBuildDelivery.ParsePurposeOrDefault(rawPurpose, AnalyticsBuildPurpose.Off);
            AnalyticsBuildPurpose effectivePurpose =
                AnalyticsBuildDelivery.ResolveRuntimePurpose(isEditor: false, isDebugBuild, packagedPurpose);
            RuntimeBuildPurpose = effectivePurpose;

            string credential = null;
            if (AnalyticsBuildDelivery.AllowsNormalEventDelivery(effectivePurpose))
            {
                try
                {
                    string candidate = (credentialReader ?? AnalyticsBuildDelivery.ReadPackagedCredential)(config?.appId);
                    if (AnalyticsBuildDelivery.IsDedicatedEventCredential(config, candidate))
                        credential = candidate;
                }
                catch (Exception)
                {
                    credential = null;
                }
            }

            eventCredential = credential ?? string.Empty;
            forceDevelopment = false;

            if (credential == null)
            {
                if (AnalyticsBuildDelivery.AllowsNormalEventDelivery(effectivePurpose))
                    Debug.LogWarning("[ZGS.Analytics] Analytics v2 player credential unavailable for Release build.");
                else
                    AnalyticsLog.Log($"[ZGS.Analytics] Analytics event delivery disabled (purpose={effectivePurpose}).");
            }
        }

        internal static void Initialize(ZGSAnalyticsConfig config, bool editor) =>
            Initialize(config, editor, Debug.isDebugBuild);

        internal static void Initialize(ZGSAnalyticsConfig config, bool editor, bool isDebugBuild)
        {
            if (IsAutomationIsolated || !config.EnableAnalytics) return;
            AnalyticsConfig.DebugMode = config.debugMode;
            AnalyticsConfig.AppId = config.appId;
            AnalyticsConfig.StoreChannel = !string.IsNullOrWhiteSpace(configuredStoreChannel)
                ? configuredStoreChannel
                : config.storeChannel;
            AnalyticsConfig.BatchFlushIntervalSeconds = config.batchFlushIntervalSeconds >= 1f
                ? config.batchFlushIntervalSeconds
                : 10.0;
            AnalyticsConfig.UseMemoryOnlyEventStore = config.useMemoryOnlyEventStore;

            ConfigureServer(config, editor);
            defaultEventDeliveryActive = false;
            if (AnalyticsConfig.IsConfigured)
            {
                ZGSServerProvider provider = null;
                try
                {
                    provider = new ZGSServerProvider(config.zgsServerUrl, AnalyticsConfig.Secret, config.appId);
                    if (AnalyticsService.TryAddProvider(provider))
                    {
                        SessionManager.Instance.StartSession(provider);
                        defaultEventDeliveryActive = true;
                    }
                    else
                    {
                        provider.Dispose();
                        defaultEventDeliveryActive = AnalyticsService.HasRegisteredServerProviderForApp(config.appId);
                    }
                }
                catch (Exception error)
                {
                    // A busy, unwritable or damaged event store must not disable feedback.
                    AnalyticsConfig.Secret = null;
                    provider?.Dispose();
                    Debug.LogWarning("[ZGS.Analytics] Event delivery unavailable: " + error.GetType().Name);
                }
            }

            if (explicitEventDeliveryConfigured &&
                defaultEventDeliveryActive &&
                !editor &&
                !isDebugBuild &&
                !forceDevelopment &&
                RuntimeBuildPurpose == AnalyticsBuildPurpose.Off)
            {
                RuntimeBuildPurpose = AnalyticsBuildPurpose.Release;
            }

            if (editor && config.debugMode)
            {
                AnalyticsService.AddProvider(new DebugProvider());
            }

            // 初始化 CrashReporter (订阅 Unity 日志)
            CrashReporter.Initialize();

            // 配置附件上传
            var uploadConfigured = AnalyticsConfig.IsEffectiveUploadConfigured;
            if (uploadConfigured)
            {
                CrashReporter.RegisterAttachmentUploader(new ZipAttachmentUploader());
            }

            // 加载反馈队列会发出过期记录的状态事件，先初始化 Provider 和会话身份。
            AnalyticsService.Initialize();

            if (enableExceptionReportingRequested && ShouldEnableExceptionReporter(pendingExceptionReportingOptions))
            {
                ExceptionReporter.Enable(pendingExceptionReportingOptions);
                ExceptionReporter.ScheduleStartupReplayOnMainThread();
            }

            if (uploadConfigured)
            {
                FeedbackUploadQueue.Initialize();
                // TryEnqueue starts the sender when a new report arrives.
                if (FeedbackUploadQueue.PendingCount > 0)
                    FeedbackUploadQueue.StartBackgroundProcessing();
            }

            AnalyticsService.Flush();

            // 监听退出事件以释放资源
            Application.quitting += AnalyticsService.Shutdown;
        }

        internal static void ConfigureServer(ZGSAnalyticsConfig config, bool editor)
        {
            AnalyticsConfig.ServerUrl = config.zgsServerUrl;
            string credential = eventCredential ?? (editor ? null : config.zgsSecret);
            AnalyticsConfig.Secret = IsEventCredential(credential) ? credential : null;
            if (AnalyticsConfig.Secret == null && !string.IsNullOrWhiteSpace(credential))
                Debug.LogWarning("[ZGS.Analytics] Invalid event credential format. Event delivery disabled.");
            string resolvedUpload = uploadCredential ?? config.zgsUploadSecret;
            if (uploadCredential != null)
            {
                AnalyticsConfig.UploadSecret = IsEventCredential(resolvedUpload) ? resolvedUpload : null;
                if (AnalyticsConfig.UploadSecret == null && !string.IsNullOrWhiteSpace(resolvedUpload))
                    Debug.LogWarning("[ZGS.Analytics] Invalid upload credential format. Attachment upload disabled.");
            }
            else
            {
                AnalyticsConfig.UploadSecret = resolvedUpload;
            }
            AnalyticsConfig.EnableDirectUploadV2 = config.enableDirectUploadV2;
            AnalyticsConfig.ExpectedCosBucketAppId = config.expectedCosBucketAppId?.Trim();
            AnalyticsConfig.ArtifactUploadDomain = string.IsNullOrWhiteSpace(config.artifactUploadDomain)
                ? "prod" : config.artifactUploadDomain.Trim();
            string resolvedCanary = canaryUploadCredential ?? config.canaryUploadSecret;
            if (canaryUploadCredential != null)
            {
                AnalyticsConfig.CanaryUploadSecret = IsEventCredential(resolvedCanary) ? resolvedCanary : null;
                if (AnalyticsConfig.CanaryUploadSecret == null && !string.IsNullOrWhiteSpace(resolvedCanary))
                    Debug.LogWarning("[ZGS.Analytics] Invalid canary upload credential format. Canary upload disabled.");
            }
            else
            {
                AnalyticsConfig.CanaryUploadSecret = resolvedCanary;
            }
            EnforceDistinctChannelCredentials();
            if (!string.IsNullOrWhiteSpace(config.zgsServerUrl))
                AnalyticsConfig.ConfigureDualEntryRouting(config.zgsDirectOrigin, config.zgsEdgeOrigin, config.zgsServerUrl);
        }

        private static void EnforceDistinctChannelCredentials()
        {
            string evt = AnalyticsConfig.Secret;
            string upload = AnalyticsConfig.UploadSecret;
            string canary = AnalyticsConfig.CanaryUploadSecret;
            if (!string.IsNullOrEmpty(evt) && !string.IsNullOrEmpty(upload) && FixedTimeEquals(evt, upload))
            {
                AnalyticsConfig.UploadSecret = null;
                Debug.LogWarning("[ZGS.Analytics] Upload credential rejected (reason=CRED_REUSE_EVENT). Attachment upload disabled.");
            }
            if (!string.IsNullOrEmpty(canary)
                && ((!string.IsNullOrEmpty(evt) && FixedTimeEquals(evt, canary))
                    || (!string.IsNullOrEmpty(upload) && FixedTimeEquals(upload, canary))))
            {
                AnalyticsConfig.CanaryUploadSecret = null;
                Debug.LogWarning("[ZGS.Analytics] Canary upload credential rejected (reason=CRED_REUSE_CHANNEL). Canary upload disabled.");
            }
        }

        private static bool FixedTimeEquals(string a, string b)
        {
            if (a == null || b == null) return false;
            int diff = a.Length ^ b.Length;
            int max = a.Length > b.Length ? a.Length : b.Length;
            for (int i = 0; i < max; i++)
            {
                char ca = i < a.Length ? a[i] : '\0';
                char cb = i < b.Length ? b[i] : '\0';
                diff |= ca ^ cb;
            }
            return diff == 0;
        }

        private static bool IsEventCredential(string value)
        {
            // Match the receiver's printable ASCII header contract. Never trim or log a key.
            if (string.IsNullOrEmpty(value) || value.Length < 8 || value.Length > 256) return false;
            foreach (char c in value)
                if (c < '!' || c > '~') return false;
            return true;
        }
    }
}
