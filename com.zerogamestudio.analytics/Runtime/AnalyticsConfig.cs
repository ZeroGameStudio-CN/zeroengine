namespace ZGS.Analytics
{
    /// <summary>SDK 全局配置</summary>
    public static class AnalyticsConfig
    {
        private static string _uploadSecret;

        /// <summary>是否启用 Debug 日志</summary>
        public static bool DebugMode { get; set; } = true;

        /// <summary>服务器 URL（事件 + 上传）</summary>
        public static string ServerUrl { get; set; }

        /// <summary>应用/游戏标识（用于事件与反馈上传路由）</summary>
        public static string AppId { get; set; }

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

        /// <summary>反馈上传密钥；未单独配置时兼容使用事件密钥</summary>
        public static string UploadSecret
        {
            get => string.IsNullOrEmpty(_uploadSecret) ? Secret : _uploadSecret;
            set => _uploadSecret = value;
        }

        /// <summary>是否已配置服务器</summary>
        public static bool IsConfigured =>
            !AnalyticsBootstrap.IsAutomationIsolated &&
            !string.IsNullOrEmpty(ServerUrl) && !string.IsNullOrEmpty(Secret);

        /// <summary>是否已配置反馈上传</summary>
        public static bool IsUploadConfigured =>
            !AnalyticsBootstrap.IsAutomationIsolated &&
            !string.IsNullOrEmpty(ServerUrl) && !string.IsNullOrEmpty(UploadSecret);
    }
}
