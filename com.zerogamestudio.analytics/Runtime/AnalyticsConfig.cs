using System;
using ZeroEngine.PlayerRouting;
using ZeroEngine.PlayerRouting.Unity;

namespace ZGS.Analytics
{
    /// <summary>SDK 全局配置</summary>
    public static class AnalyticsConfig
    {
        private static PlayerRouteSelector _routeSelectorOverride;

        /// <summary>默认蜂窝网络下静默后台补传的单文件体积上限（5 MiB；超限将推迟至 Wi-Fi 或用户手动重试）。</summary>
        public const long DefaultCellularBackgroundUploadMaxBytes = 5L * 1024L * 1024L;

        /// <summary>蜂窝网络下静默后台补传允许的最大单文件字节数（&lt;= 0 表示不限制）。</summary>
        public static long CellularBackgroundUploadMaxBytes { get; set; } = DefaultCellularBackgroundUploadMaxBytes;

        /// <summary>是否允许在蜂窝网络下静默后台补传超过阈值的大附件（默认 false）。</summary>
        public static bool AllowLargeBackgroundUploadsOnCellular { get; set; }

        /// <summary>是否启用 Debug 日志</summary>
        public static bool DebugMode { get; set; } = true;

        /// <summary>服务器 URL（事件 + 上传）</summary>
        public static string ServerUrl { get; set; }

        internal static PlayerRouteSelector RouteSelectorOverride => _routeSelectorOverride;

        /// <summary>
        /// 双线选路器：默认复用进程级 PlayerRoutingHub（来自 Resources/ZeroEnginePlayerRoutingConfig.asset），
        /// 也支持测试或旧项目通过显式赋值覆盖（保持逻辑 ServerUrl 与 COS 签名 URL 不变）。
        /// </summary>
        public static PlayerRouteSelector RouteSelector
        {
            get => _routeSelectorOverride ?? PlayerRoutingHub.GetSelector();
            set => _routeSelectorOverride = value;
        }

        /// <summary>配置双线玩家入口选路（任一入口为空或非法时安全跳过；优先服从 ZeroEnginePlayerRoutingConfig）</summary>
        public static bool ConfigureDualEntryRouting(
            string directOrigin,
            string edgeOrigin,
            string logicalServerUrl = null,
            Func<string> regionIsoCodeProvider = null)
        {
            if (string.IsNullOrWhiteSpace(directOrigin) || string.IsNullOrWhiteSpace(edgeOrigin))
            {
                _routeSelectorOverride = null;
                return false;
            }

            try
            {
                string[] allowed = null;
                string logical = string.IsNullOrWhiteSpace(logicalServerUrl) ? ServerUrl : logicalServerUrl;
                if (!string.IsNullOrWhiteSpace(logical) &&
                    Uri.TryCreate(logical.Trim(), UriKind.Absolute, out Uri parsed) &&
                    string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
                    parsed.IsDefaultPort &&
                    string.IsNullOrEmpty(parsed.UserInfo))
                {
                    allowed = new[] { "https://" + parsed.IdnHost.ToLowerInvariant() };
                }

                // When no explicit test region provider is supplied, register into the single
                // process-wide PlayerRoutingHub so ZeroEnginePlayerRoutingConfig stays authoritative
                // and legacy conflicts are surfaced instead of spawning a second selector.
                if (regionIsoCodeProvider == null)
                {
                    _routeSelectorOverride = null;
                    return PlayerRoutingHub.TryConfigureFromLegacyIfUnconfigured(
                        directOrigin,
                        edgeOrigin,
                        allowed,
                        regionIsoCodeProvider: null,
                        sourceName: "ZGSAnalyticsConfig");
                }

                var endpoints = new PlayerRouteEndpoints(directOrigin, edgeOrigin, allowed);
                var options = new PlayerRouteSelectorOptions(endpoints)
                {
                    RegionIsoCodeProvider = regionIsoCodeProvider
                };
                _routeSelectorOverride = new PlayerRouteSelector(options);
                return true;
            }
            catch (Exception exception)
            {
                AnalyticsLog.LogWarning($"[ZGS.Analytics] Dual-entry routing disabled: {exception.Message}");
                _routeSelectorOverride = null;
                return false;
            }
        }

        /// <summary>应用/游戏标识（用于事件与反馈上传路由）</summary>
        public static string AppId { get; set; }

        /// <summary>分发渠道（空值自动按平台推导）</summary>
        public static string StoreChannel { get; set; }

        /// <summary>规范化代码修订号（如 Plastic changeset 或构建 revision），由项目启动期配置</summary>
        public static string CodeRevision { get; set; }

        /// <summary>批量上报刷新周期（秒，默认 10s）</summary>
        public static double BatchFlushIntervalSeconds { get; set; } = 10.0;

        /// <summary>显式有损纯内存模式（仅用于受限主机无持久化缓存适配器时；强杀丢未发事件）</summary>
        public static bool UseMemoryOnlyEventStore { get; set; }

        /// <summary>Opt in only after the receiver supports versioned feedback receipts.</summary>
        public static bool RequireFeedbackReceipt { get; set; }

        /// <summary>Exact COS &lt;bucket&gt;-&lt;appid&gt; expected for presigned PUT validation.</summary>
        public static string ExpectedCosBucketAppId { get; set; }

        /// <summary>Target upload domain: "prod" (default) or "canary".</summary>
        public static string ArtifactUploadDomain { get; set; } = "prod";

        /// <summary>Canary-only upload secret (never sent to production domain).</summary>
        public static string CanaryUploadSecret { get; set; }

        /// <summary>Enable v2 direct-to-COS upload engine with controlled v1 fallback.</summary>
        public static bool EnableDirectUploadV2 { get; set; } = true;

        /// <summary>认证密钥</summary>
        public static string Secret { get; set; }

        /// <summary>反馈上传使用独立凭据。</summary>
        public static string UploadSecret { get; set; }

        /// <summary>是否已配置服务器</summary>
        public static bool IsConfigured =>
            !AnalyticsBootstrap.IsAutomationIsolated &&
            !string.IsNullOrWhiteSpace(ServerUrl) && !string.IsNullOrWhiteSpace(Secret);

        /// <summary>是否已配置反馈上传</summary>
        public static bool IsUploadConfigured =>
            !AnalyticsBootstrap.IsAutomationIsolated &&
            !string.IsNullOrWhiteSpace(ServerUrl) && !string.IsNullOrWhiteSpace(UploadSecret);

        /// <summary>是否已配置 Canary/Validation 隔离反馈上传通道</summary>
        public static bool IsCanaryUploadConfigured =>
            !AnalyticsBootstrap.IsAutomationIsolated &&
            !string.IsNullOrWhiteSpace(ServerUrl) && !string.IsNullOrWhiteSpace(CanaryUploadSecret);

        /// <summary>
        /// 当前 TrafficClass 下实际生效的上传配置检查：
        /// Validation 流量强制要求 CanaryUploadSecret 且有效 validation_run_id（fail-closed，绝不回落生产凭据）。
        /// </summary>
        public static bool IsEffectiveUploadConfigured
        {
            get
            {
                TrafficClassContext tc = TrafficClassRegistry.ResolveCurrent();
                if (tc.TrafficClass == TrafficClass.Validation)
                    return IsCanaryUploadConfigured && tc.IsValidForWire(out _);
                return IsUploadConfigured;
            }
        }
    }
}
