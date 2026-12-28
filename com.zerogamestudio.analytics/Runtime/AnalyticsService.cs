using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

namespace ZGS.Analytics
{
    /// <summary>
    /// 统一埋点服务入口
    /// </summary>
    public static class AnalyticsService
    {
        private static readonly object ProvidersLock = new();
        private static readonly List<IAnalyticsProvider> _providers = new();
        private static volatile bool _initialized;

        internal static bool IsInitialized => _initialized;

        internal static int RegisteredServerProviderCount
        {
            get
            {
                int count = 0;
                foreach (var provider in SnapshotProviders())
                {
                    if (provider is ZGSServerProvider)
                        count++;
                }
                return count;
            }
        }

        internal static bool HasRegisteredServerProviderForApp(string appId)
        {
            string norm = (appId ?? string.Empty).Trim();
            if (norm.Length == 0)
                return false;
            foreach (var provider in SnapshotProviders())
            {
                if (provider is ZGSServerProvider zgs &&
                    string.Equals(zgs.CanonicalAppId, norm, System.StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        internal static bool HasDurableEventStoreForApp(string appId)
        {
            string norm = (appId ?? string.Empty).Trim();
            if (norm.Length == 0)
                return false;
            foreach (var provider in SnapshotProviders())
            {
                if (provider is ZGSServerProvider zgs &&
                    string.Equals(zgs.CanonicalAppId, norm, System.StringComparison.OrdinalIgnoreCase))
                {
                    return zgs.HasDurableEventStore;
                }
            }
            return false;
        }

        internal static bool HasDurableDefaultEventStore =>
            HasDurableEventStoreForApp(AnalyticsConfig.AppId);

        internal static bool TryGetServerQueueCounts(out int pendingEvents, out int pendingDiagnostics)
        {
            pendingEvents = 0;
            pendingDiagnostics = 0;
            bool found = false;
            foreach (var provider in SnapshotProviders())
            {
                if (provider is ZGSServerProvider zgs)
                {
                    found = true;
                    pendingEvents += zgs.PendingEventCount;
                    pendingDiagnostics += zgs.PendingDiagnosticCount;
                }
            }
            return found;
        }

        internal static bool TryFlushServerPersistence(int timeoutMs = 500)
        {
            bool found = false;
            foreach (var provider in SnapshotProviders())
            {
                if (provider is ZGSServerProvider zgs)
                {
                    found = true;
                    zgs.FlushPersistence(timeoutMs);
                }
            }
            return found;
        }

        private static IAnalyticsProvider[] SnapshotProviders()
        {
            lock (ProvidersLock)
                return _providers.Count == 0 ? System.Array.Empty<IAnalyticsProvider>() : _providers.ToArray();
        }

        #region Public API
        
        /// <summary>匿名用户ID</summary>
        public static string UserId => SessionInfo.UserId;
        
        /// <summary>当前会话ID</summary>
        public static string SessionId => SessionInfo.SessionId;
        
        /// <summary>会话次数</summary>
        public static int SessionNumber => SessionInfo.SessionNumber;

        public static void AddProvider(IAnalyticsProvider provider)
        {
            TryAddProvider(provider);
        }

        internal static bool TryAddProvider(IAnalyticsProvider provider)
        {
            if (AnalyticsBootstrap.IsAutomationIsolated || provider == null) return false;
            lock (ProvidersLock)
            {
                if (_providers.Contains(provider))
                    return false;
                if (provider is ZGSServerProvider zgsNew)
                {
                    for (int i = 0; i < _providers.Count; i++)
                    {
                        if (_providers[i] is ZGSServerProvider existing &&
                            string.Equals(existing.CanonicalAppId, zgsNew.CanonicalAppId, System.StringComparison.Ordinal))
                        {
                            AnalyticsLog.LogWarning($"[ZGS.Analytics] Duplicate ZGSServerProvider ignored for app_id '{zgsNew.CanonicalAppId}'.");
                            return false;
                        }
                    }
                }
                _providers.Add(provider);
                return true;
            }
        }

        /// <summary>
        /// 初始化所有 Provider
        /// </summary>
        public static void Initialize()
        {
            if (AnalyticsBootstrap.IsAutomationIsolated) return;
            if (CoroutineRunner.IsMainThread())
            {
                CoroutineRunner.RegisterMainThread();
                DeviceInfo.CaptureMainThreadSnapshot();
            }
            IAnalyticsProvider[] providers;
            lock (ProvidersLock)
            {
                if (_initialized) return;
                _initialized = true;
                providers = _providers.ToArray();
            }

            foreach (var provider in providers)
                provider.Initialize(SessionInfo.UserId);
            
            AnalyticsLog.Log($"[ZGS.Analytics] Initialized with {providers.Length} provider(s).");
        }

        /// <summary>
        /// 关闭服务并释放资源
        /// </summary>
        public static void Shutdown()
        {
            AnalyticsBootstrap.InvalidateDefaultEventDelivery();
            ExceptionReporter.OnDefaultDeliveryShutdown();
            IAnalyticsProvider[] providers;
            lock (ProvidersLock)
            {
                if (!_initialized) return;
                _initialized = false;
                providers = _providers.ToArray();
                _providers.Clear();
            }

            SessionManager.Instance.StopSession();
            CrashReporter.Shutdown();
            foreach (var provider in providers)
            {
                if (provider is System.IDisposable disposable)
                {
                    try { disposable.Dispose(); } catch { }
                }
            }
        }

        /// <summary>
        /// 记录自定义事件
        /// </summary>
        public static void LogEvent(string eventName, Dictionary<string, object> parameters = null)
        {
            TryLogEvent(eventName, parameters, default);
        }

        /// <summary>Persist one explicit project diagnostic and its bounded snapshot as one event.</summary>
        public static DiagnosticSubmissionResult TryReportDiagnostic(DiagnosticReport report) => DiagnosticReporter.TryReport(report);

        /// <summary>
        /// Builds one immutable event envelope and asks all configured providers to enqueue it.
        /// </summary>
        /// <returns>True when at least one upload provider accepted the envelope.</returns>
        public static bool TryLogEvent(
            string eventName,
            Dictionary<string, object> parameters,
            AnalyticsEventOptions options)
        {
            if (AnalyticsBootstrap.IsAutomationIsolated || string.IsNullOrEmpty(eventName))
                return false;

            IAnalyticsProvider[] providers = SnapshotProviders();
            if (providers.Length == 0)
                return false;

            if (!options.TryFreezeEnvelope(out var frozenOptions))
            {
                AnalyticsLog.LogWarning("[ZGS.Analytics] Event rejected because event_id is invalid.");
                return false;
            }

            bool isWorkerReplay =
                parameters != null &&
                parameters.TryGetValue("worker_thread_replay", out object replayFlagObj) &&
                replayFlagObj is bool replayFlag &&
                replayFlag;

            string targetAppId = null;
            int serverProviderCount = 0;
            for (int i = 0; i < providers.Length; i++)
            {
                if (providers[i] is ZGSServerProvider)
                    serverProviderCount++;
            }
            if (isWorkerReplay)
            {
                if (parameters.TryGetValue("app_id", out object appObj) &&
                    appObj is string appStr &&
                    !string.IsNullOrWhiteSpace(appStr))
                {
                    targetAppId = appStr.Trim();
                }
                else
                {
                    // Multi-provider worker replay without explicit app_id cannot prove ownership:
                    // fail closed so neither foreign delivery nor premature source-file deletion occurs.
                    if (serverProviderCount > 1)
                    {
                        AnalyticsLog.LogWarning(
                            "[ZGS.Analytics] Rejected worker_thread_replay missing app_id with multiple ZGSServerProvider instances.");
                        return false;
                    }
                }
            }

            bool accepted = false;
            bool hasTargetServerProvider = false;
            bool targetServerAccepted = false;
            foreach (var provider in providers)
            {
                if (isWorkerReplay && targetAppId != null && provider is ZGSServerProvider zgsProvider &&
                    !string.Equals(zgsProvider.CanonicalAppId, targetAppId, System.StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                try
                {
                    if (provider is IAnalyticsEnqueueProvider enqueueProvider)
                    {
                        bool providerAccepted = enqueueProvider.TryLogEvent(eventName, parameters, frozenOptions);
                        accepted |= providerAccepted;
                        if (isWorkerReplay && provider is ZGSServerProvider)
                        {
                            hasTargetServerProvider = true;
                            targetServerAccepted |= providerAccepted;
                        }
                    }
                    else
                    {
                        provider.LogEvent(eventName, parameters);
                    }
                }
                catch (System.Exception exception)
                {
                    AnalyticsLog.LogWarning(
                        $"[ZGS.Analytics] Provider rejected event with exception: {exception.Message}");
                }
            }

            // For worker_thread_replay targeting a registered ZGSServerProvider, never let an auxiliary
            // custom IAnalyticsEnqueueProvider (e.g. volatile memory sink) mask a durable target failure
            // and trigger premature deletion of the spooled crash file.
            if (isWorkerReplay && serverProviderCount > 0)
                return hasTargetServerProvider && targetServerAccepted;

            return accepted;
        }

        /// <summary>
        /// 设置用户属性
        /// </summary>
        public static void SetUserProperty(string key, object value)
        {
            foreach (var provider in SnapshotProviders())
                provider.SetUserProperty(key, value);
        }

        /// <summary>
        /// 追踪页面
        /// </summary>
        public static void TrackScreen(string screenName)
        {
            foreach (var provider in SnapshotProviders())
                provider.TrackScreen(screenName);
        }

        /// <summary>
        /// 记录异常
        /// </summary>
        public static void LogError(string error, string stackTrace)
        {
            foreach (var provider in SnapshotProviders())
                provider.LogError(error, stackTrace);
        }

        /// <summary>
        /// Starts delivery of events queued by providers that support explicit flushing.
        /// </summary>
        public static void Flush()
        {
            foreach (var provider in SnapshotProviders())
            {
                if (provider is IAnalyticsFlushProvider flushProvider)
                    flushProvider.Flush();
            }
        }

        /// <summary>Ensures buffered local event stores flush pending records to disk within one bounded total budget.</summary>
        public static void FlushPersistence(int timeoutMs = 500)
        {
            int budget = System.Math.Max(20, timeoutMs);
            var sw = Stopwatch.StartNew();
            foreach (var provider in SnapshotProviders())
            {
                int remaining = budget - (int)sw.ElapsedMilliseconds;
                if (remaining <= 10) break;
                if (provider is ZGSServerProvider serverProvider)
                    serverProvider.FlushPersistence(remaining);
            }
        }

        /// <summary>
        /// 设置平台身份 (如 Steam, Epic, 公司UID等)
        /// </summary>
        public static void SetIdentity(UserIdentity identity)
        {
            IdentityManager.SetIdentity(identity);
        }

        /// <summary>
        /// 获取指定平台的身份
        /// </summary>
        public static UserIdentity GetIdentity(string platform)
        {
            return IdentityManager.GetIdentity(platform);
        }

        /// <summary>
        /// 移除单个平台的身份
        /// </summary>
        public static bool RemoveIdentity(string platform)
        {
            return IdentityManager.RemoveIdentity(platform);
        }

        #endregion

        #region Timeline API

        /// <summary>
        /// 记录 Timeline 日志（本地缓存，不立即上传）
        /// </summary>
        public static void LogTimeline(string eventName, Dictionary<string, object> data = null)
        {
            TimelineLogger.Log(eventName, data);
        }

        /// <summary>
        /// 记录 Timeline 日志（便捷方法）
        /// </summary>
        public static void LogTimeline(string eventName, string message)
        {
            // TimelineLogger.Log() 内部会复制 Dictionary，直接创建临时对象即可
            TimelineLogger.Log(eventName, new Dictionary<string, object> { ["msg"] = message });
        }

        /// <summary>
        /// 获取 Timeline JSON
        /// </summary>
        public static string GetTimelineJson() => TimelineLogger.ToJson();

        /// <summary>
        /// 清空 Timeline
        /// </summary>
        public static void ClearTimeline() => TimelineLogger.Clear();

        /// <summary>
        /// 获取 Timeline 条目数
        /// </summary>
        public static int TimelineCount => TimelineLogger.Count;

        /// <summary>
        /// 获取 Timeline 快照 (用于存档)
        /// </summary>
        public static TimelineLogger.TimelineEntry[] GetTimelineSnapshot() => TimelineLogger.GetSnapshot();

        /// <summary>
        /// 还原 Timeline 快照 (用于读档)
        /// </summary>
        public static void RestoreTimelineSnapshot(IEnumerable<TimelineLogger.TimelineEntry> snapshot) => TimelineLogger.RestoreSnapshot(snapshot);

        /// <summary>
        /// 获取所有 Timeline 条目 (只读)
        /// </summary>
        public static IReadOnlyList<TimelineLogger.TimelineEntry> TimelineEvents => TimelineLogger.GetSnapshot();

        #endregion

        #region Crash/Bug Reporting API

        /// <summary>
        /// 报告崩溃
        /// </summary>
        public static void ReportCrash(System.Exception exception, Dictionary<string, object> extraData = null)
        {
            CrashReporter.ReportCrash(exception, extraData);
        }

        /// <summary>
        /// 报告 Bug（用户主动反馈）
        /// </summary>
        public static void ReportBug(string userMessage, Dictionary<string, object> extraData = null)
        {
            CrashReporter.ReportBug(userMessage, extraData);
        }

        /// <summary>
        /// 报告错误
        /// </summary>
        public static void ReportError(string errorType, string message, string stackTrace = null)
        {
            CrashReporter.ReportError(errorType, message, stackTrace);
        }

        /// <summary>
        /// 注册附件上传器（业务项目实现具体的上传逻辑）
        /// </summary>
        public static void RegisterAttachmentUploader(IAttachmentUploader uploader)
        {
            CrashReporter.RegisterAttachmentUploader(uploader);
        }

        /// <summary>
        /// 报告 Bug 并上传附件（截图、存档等）
        /// </summary>
        /// <param name="request">上传请求</param>
        /// <returns>协程（需要 MonoBehaviour 启动）</returns>
        public static System.Collections.IEnumerator ReportBugWithAttachments(AttachmentUploadRequest request)
        {
            return CrashReporter.ReportBugWithAttachments(request);
        }

        /// <summary>
        /// Creates a feedback package and accepts it into the durable local upload queue.
        /// Completion does not mean that the server has received the upload.
        /// </summary>
        public static System.Collections.IEnumerator SubmitFeedback(
            FeedbackSubmissionRequest request,
            System.Action<FeedbackSubmissionResult> completed)
        {
            return FeedbackSubmissionService.Submit(request, completed);
        }

        #endregion

        internal static void ResetForTests()
        {
            IAnalyticsProvider[] providers;
            lock (ProvidersLock)
            {
                providers = _providers.ToArray();
                _providers.Clear();
                _initialized = false;
            }
            foreach (var provider in providers)
            {
                if (provider is System.IDisposable disposable)
                {
                    try { disposable.Dispose(); } catch { }
                }
            }
            DiagnosticReporter.Reset();
            CoroutineRunner.ResetMainThreadForTests();
        }
    }
}
