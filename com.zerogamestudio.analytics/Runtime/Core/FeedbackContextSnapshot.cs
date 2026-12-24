using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace ZGS.Analytics
{
    /// <summary>
    /// 游戏适配层可选提供的补充上下文信号（平台/渠道/Steam Deck/构建标识）。
    /// SDK 保持平台中立，不直接依赖 Steamworks 或任何商店 SDK。
    /// </summary>
    public sealed class FeedbackContextSupplement
    {
        public string StoreChannel { get; set; }
        public string FormFactor { get; set; }
        public bool? IsSteamDeck { get; set; }
        public string BuildTimeUtc { get; set; }
        public string CodeRevision { get; set; }
        public string CodeRevisionSource { get; set; }
        public string AppBuildId { get; set; }
    }

    /// <summary>
    /// 不可变的标准反馈上下文快照（对应 ZIP 内 Diagnostics/FeedbackContext.json，schema_version=1）。
    /// 在反馈提交瞬间冻结，离线排队重传或后续切换账号不会改写已采集的上下文。
    /// </summary>
    public sealed class FeedbackContextSnapshot
    {
        public const int SchemaVersion = 1;
        public const string ArchiveEntryRelativePath = "Diagnostics/FeedbackContext.json";
        public const int MaxJsonBytes = 16 * 1024;
        private const int MaxIdentities = 16;

        private static readonly HashSet<string> ValidFormFactors = new HashSet<string>(StringComparer.Ordinal)
        {
            "desktop", "handheld", "phone", "tablet", "console", "other"
        };

        public readonly struct IdentityEntry
        {
            public string Platform { get; }
            public string Uid { get; }

            public IdentityEntry(string platform, string uid)
            {
                Platform = platform;
                Uid = uid;
            }
        }

        public string SubmissionId { get; }
        public string CapturedUtc { get; }
        public string AppId { get; }
        public string ProductName { get; }
        public string AppVersion { get; }
        public string UnityVersion { get; }
        public string BuildGuid { get; }
        public bool IsEditor { get; }
        public bool IsDebug { get; }
        public string BuildTimeUtc { get; }
        public string CodeRevision { get; }
        public string CodeRevisionSource { get; }
        public string AppBuildId { get; }

        public string PlatformFamily { get; }
        public string StoreChannel { get; }
        public string StoreChannelSource { get; }
        public string RuntimePlatform { get; }

        public string DeviceModel { get; }
        public string FormFactor { get; }
        public string OperatingSystem { get; }
        public string ProcessorType { get; }
        public int ProcessorCount { get; }
        public string GraphicsDeviceName { get; }
        public string GraphicsDeviceType { get; }
        public int SystemMemoryMb { get; }
        public int GraphicsMemoryMb { get; }
        public int ScreenWidth { get; }
        public int ScreenHeight { get; }
        public string FullscreenMode { get; }
        public string SystemLanguage { get; }
        public bool? IsSteamDeck { get; }

        public string AnalyticsUserId { get; }
        public string SessionId { get; }
        public string DeviceId { get; }
        public IReadOnlyList<IdentityEntry> Identities { get; }

        internal FeedbackContextSnapshot(
            string submissionId,
            string capturedUtc,
            string appId,
            string productName,
            string appVersion,
            string unityVersion,
            string buildGuid,
            bool isEditor,
            bool isDebug,
            string buildTimeUtc,
            string codeRevision,
            string codeRevisionSource,
            string appBuildId,
            string platformFamily,
            string storeChannel,
            string storeChannelSource,
            string runtimePlatform,
            string deviceModel,
            string formFactor,
            string operatingSystem,
            string processorType,
            int processorCount,
            string graphicsDeviceName,
            string graphicsDeviceType,
            int systemMemoryMb,
            int graphicsMemoryMb,
            int screenWidth,
            int screenHeight,
            string fullscreenMode,
            string systemLanguage,
            bool? isSteamDeck,
            string analyticsUserId,
            string sessionId,
            string deviceId,
            IReadOnlyList<IdentityEntry> identities)
        {
            SubmissionId = SanitizeSingleLine(submissionId, 64);
            CapturedUtc = SanitizeSingleLine(capturedUtc, 64);
            AppId = SanitizeSingleLine(appId, 96);
            ProductName = SanitizeSingleLine(productName, 128);
            AppVersion = SanitizeSingleLine(appVersion, 64);
            UnityVersion = SanitizeSingleLine(unityVersion, 64);
            BuildGuid = SanitizeSingleLine(buildGuid, 64);
            IsEditor = isEditor;
            IsDebug = isDebug;
            BuildTimeUtc = SanitizeSingleLine(buildTimeUtc, 64);
            CodeRevision = SanitizeSingleLine(codeRevision, 64);
            CodeRevisionSource = SanitizeSingleLine(codeRevisionSource, 64);
            AppBuildId = SanitizeSingleLine(appBuildId, 32);

            PlatformFamily = SanitizeSingleLine(platformFamily, 32);
            StoreChannel = SanitizeSingleLine(storeChannel, 32);
            StoreChannelSource = SanitizeSingleLine(storeChannelSource, 32);
            RuntimePlatform = SanitizeSingleLine(runtimePlatform, 64);

            DeviceModel = SanitizeSingleLine(deviceModel, 128);
            FormFactor = NormalizeFormFactor(formFactor);
            OperatingSystem = SanitizeSingleLine(operatingSystem, 128);
            ProcessorType = SanitizeSingleLine(processorType, 128);
            ProcessorCount = processorCount > 0 ? processorCount : 0;
            GraphicsDeviceName = SanitizeSingleLine(graphicsDeviceName, 128);
            GraphicsDeviceType = SanitizeSingleLine(graphicsDeviceType, 64);
            SystemMemoryMb = systemMemoryMb > 0 ? systemMemoryMb : 0;
            GraphicsMemoryMb = graphicsMemoryMb > 0 ? graphicsMemoryMb : 0;
            ScreenWidth = screenWidth > 0 ? screenWidth : 0;
            ScreenHeight = screenHeight > 0 ? screenHeight : 0;
            FullscreenMode = SanitizeSingleLine(fullscreenMode, 64);
            SystemLanguage = SanitizeSingleLine(systemLanguage, 64);
            IsSteamDeck = isSteamDeck;

            AnalyticsUserId = SanitizeSingleLine(analyticsUserId, 128);
            SessionId = SanitizeSingleLine(sessionId, 128);
            DeviceId = SanitizeSingleLine(deviceId, 128);
            Identities = identities ?? Array.Empty<IdentityEntry>();
        }

        /// <summary>
        /// 采集当前运行态并生成冻结快照。若 Analytics 未初始化则绝不主动初始化 SessionInfo。
        /// </summary>
        public static FeedbackContextSnapshot Capture(
            string submissionId,
            FeedbackContextSupplement supplement = null)
        {
            string storeChannel = DeviceInfo.ResolveEffectiveStoreChannel(
                supplement?.StoreChannel,
                out string storeChannelSource);
            string formFactor = !string.IsNullOrWhiteSpace(supplement?.FormFactor)
                ? NormalizeFormFactor(supplement.FormFactor)
                : DeviceInfo.MapFormFactor(SystemInfo.deviceType, Application.platform);
            if (supplement?.IsSteamDeck == true && formFactor == "desktop")
                formFactor = "handheld";

            string analyticsUserId = SessionInfo.IsInitialized ? SessionInfo.UserId : string.Empty;
            string sessionId = SessionInfo.IsInitialized ? SessionInfo.SessionId : string.Empty;
            string deviceId = DeviceInfo.DeviceIdCollectionPolicy == DeviceIdPolicy.Disabled
                ? string.Empty
                : DeviceInfo.DeviceId;

            List<IdentityEntry> frozenIdentities = FreezeIdentities(IdentityManager.SnapshotIdentities());

            return new FeedbackContextSnapshot(
                submissionId: submissionId,
                capturedUtc: DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                appId: AnalyticsConfig.AppId,
                productName: Application.productName,
                appVersion: Application.version,
                unityVersion: Application.unityVersion,
                buildGuid: Application.buildGUID,
                isEditor: Application.isEditor,
                isDebug: Debug.isDebugBuild,
                buildTimeUtc: supplement?.BuildTimeUtc,
                codeRevision: supplement?.CodeRevision,
                codeRevisionSource: supplement?.CodeRevisionSource,
                appBuildId: supplement?.AppBuildId,
                platformFamily: DeviceInfo.PlatformFamily,
                storeChannel: storeChannel,
                storeChannelSource: storeChannelSource,
                runtimePlatform: Application.platform.ToString(),
                deviceModel: SystemInfo.deviceModel,
                formFactor: formFactor,
                operatingSystem: SystemInfo.operatingSystem,
                processorType: SystemInfo.processorType,
                processorCount: SystemInfo.processorCount,
                graphicsDeviceName: SystemInfo.graphicsDeviceName,
                graphicsDeviceType: SystemInfo.graphicsDeviceType.ToString(),
                systemMemoryMb: SystemInfo.systemMemorySize,
                graphicsMemoryMb: SystemInfo.graphicsMemorySize,
                screenWidth: Screen.width,
                screenHeight: Screen.height,
                fullscreenMode: Screen.fullScreenMode.ToString(),
                systemLanguage: Application.systemLanguage.ToString(),
                isSteamDeck: supplement?.IsSteamDeck,
                analyticsUserId: analyticsUserId,
                sessionId: sessionId,
                deviceId: deviceId,
                identities: frozenIdentities);
        }

        internal List<Dictionary<string, object>> ToSanitizedIdentityList()
        {
            var list = new List<Dictionary<string, object>>(Identities.Count);
            for (int i = 0; i < Identities.Count; i++)
            {
                list.Add(new Dictionary<string, object>
                {
                    ["platform"] = Identities[i].Platform,
                    ["uid"] = Identities[i].Uid
                });
            }
            return list;
        }

        public string ToJson()
        {
            return Encoding.UTF8.GetString(ToUtf8Bytes());
        }

        public byte[] ToUtf8Bytes()
        {
            string json = SerializeJson(includeDeviceDetails: true, maxIdentities: Identities.Count);
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            if (bytes.Length <= MaxJsonBytes)
                return bytes;

            int cap = Identities.Count;
            while (bytes.Length > MaxJsonBytes && cap > 0)
            {
                cap--;
                bytes = Encoding.UTF8.GetBytes(SerializeJson(includeDeviceDetails: true, maxIdentities: cap));
            }

            if (bytes.Length > MaxJsonBytes)
                bytes = Encoding.UTF8.GetBytes(SerializeJson(includeDeviceDetails: false, maxIdentities: 0));

            return bytes;
        }

        private string SerializeJson(bool includeDeviceDetails, int maxIdentities)
        {
            var sb = new StringBuilder(1024);
            sb.Append("{\"schema_version\":");
            sb.Append(SchemaVersion.ToString(CultureInfo.InvariantCulture));
            AppendOptionalString(sb, "submission_id", SubmissionId);
            AppendOptionalString(sb, "captured_utc", CapturedUtc);

            sb.Append(",\"app\":{");
            bool firstApp = true;
            AppendObjString(sb, ref firstApp, "app_id", AppId);
            AppendObjString(sb, ref firstApp, "product_name", ProductName);
            AppendObjString(sb, ref firstApp, "app_version", AppVersion);
            AppendObjString(sb, ref firstApp, "unity_version", UnityVersion);
            AppendObjString(sb, ref firstApp, "build_guid", BuildGuid);
            AppendObjBool(sb, ref firstApp, "is_editor", IsEditor);
            AppendObjBool(sb, ref firstApp, "is_debug", IsDebug);
            AppendObjString(sb, ref firstApp, "build_time_utc", BuildTimeUtc);
            AppendObjString(sb, ref firstApp, "code_revision", CodeRevision);
            AppendObjString(sb, ref firstApp, "code_revision_source", CodeRevisionSource);
            AppendObjString(sb, ref firstApp, "app_build_id", AppBuildId);
            sb.Append('}');

            sb.Append(",\"platform\":{");
            bool firstPlatform = true;
            AppendObjString(sb, ref firstPlatform, "platform_family", PlatformFamily);
            AppendObjString(sb, ref firstPlatform, "store_channel", StoreChannel);
            AppendObjString(sb, ref firstPlatform, "store_channel_source", StoreChannelSource);
            AppendObjString(sb, ref firstPlatform, "runtime_platform", RuntimePlatform);
            sb.Append('}');

            sb.Append(",\"device\":{");
            bool firstDevice = true;
            AppendObjString(sb, ref firstDevice, "form_factor", FormFactor);
            if (IsSteamDeck.HasValue)
                AppendObjBool(sb, ref firstDevice, "is_steam_deck", IsSteamDeck.Value);
            if (includeDeviceDetails)
            {
                AppendObjString(sb, ref firstDevice, "device_model", DeviceModel);
                AppendObjString(sb, ref firstDevice, "operating_system", OperatingSystem);
                AppendObjString(sb, ref firstDevice, "processor_type", ProcessorType);
                AppendObjPositiveInt(sb, ref firstDevice, "processor_count", ProcessorCount);
                AppendObjString(sb, ref firstDevice, "graphics_device_name", GraphicsDeviceName);
                AppendObjString(sb, ref firstDevice, "graphics_device_type", GraphicsDeviceType);
                AppendObjPositiveInt(sb, ref firstDevice, "system_memory_mb", SystemMemoryMb);
                AppendObjPositiveInt(sb, ref firstDevice, "graphics_memory_mb", GraphicsMemoryMb);
                AppendObjPositiveInt(sb, ref firstDevice, "screen_width", ScreenWidth);
                AppendObjPositiveInt(sb, ref firstDevice, "screen_height", ScreenHeight);
                AppendObjString(sb, ref firstDevice, "fullscreen_mode", FullscreenMode);
                AppendObjString(sb, ref firstDevice, "system_language", SystemLanguage);
            }
            sb.Append('}');

            sb.Append(",\"analytics\":{");
            bool firstAnalytics = true;
            AppendObjString(sb, ref firstAnalytics, "analytics_user_id", AnalyticsUserId);
            AppendObjString(sb, ref firstAnalytics, "session_id", SessionId);
            AppendObjString(sb, ref firstAnalytics, "device_id", DeviceId);
            if (maxIdentities > 0 && Identities.Count > 0)
            {
                if (!firstAnalytics) sb.Append(',');
                firstAnalytics = false;
                sb.Append("\"identities\":[");
                int limit = Math.Min(maxIdentities, Identities.Count);
                for (int i = 0; i < limit; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append('{');
                    AnalyticsJsonWriter.AppendProperty(sb, "platform", Identities[i].Platform);
                    sb.Append(',');
                    AnalyticsJsonWriter.AppendProperty(sb, "uid", Identities[i].Uid);
                    sb.Append('}');
                }
                sb.Append(']');
            }
            sb.Append("}}");
            return sb.ToString();
        }

        private static List<IdentityEntry> FreezeIdentities(IReadOnlyList<UserIdentity> rawIdentities)
        {
            var result = new List<IdentityEntry>();
            if (rawIdentities == null || rawIdentities.Count == 0)
                return result;

            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < rawIdentities.Count && result.Count < MaxIdentities; i++)
            {
                UserIdentity item = rawIdentities[i];
                if (item == null) continue;
                string platform = SanitizePlatformToken(item.Platform);
                string uid = SanitizeSingleLine(item.PlatformUserId, 128);
                if (string.IsNullOrEmpty(platform) || string.IsNullOrEmpty(uid))
                    continue;

                string dedupKey = platform + "\0" + uid;
                if (seen.Add(dedupKey))
                    result.Add(new IdentityEntry(platform, uid));
            }

            result.Sort((a, b) =>
            {
                int cmp = string.CompareOrdinal(a.Platform, b.Platform);
                return cmp != 0 ? cmp : string.CompareOrdinal(a.Uid, b.Uid);
            });
            return result;
        }

        private static string NormalizeFormFactor(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return "other";
            string lower = value.Trim().ToLowerInvariant();
            return ValidFormFactors.Contains(lower) ? lower : "other";
        }

        private static string SanitizePlatformToken(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;
            string lower = value.Trim().ToLowerInvariant();
            if (lower.Length > 32)
                lower = lower.Substring(0, 32);
            for (int i = 0; i < lower.Length; i++)
            {
                char c = lower[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-';
                if (!ok) return string.Empty;
            }
            return lower;
        }

        private static string SanitizeSingleLine(string value, int maxLength)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;
            string trimmed = value.Trim();
            var sb = new StringBuilder(Math.Min(trimmed.Length, maxLength));
            for (int i = 0; i < trimmed.Length && sb.Length < maxLength; i++)
            {
                char c = trimmed[i];
                if (c < 32 || c == 127)
                    continue;
                sb.Append(c);
            }
            return sb.ToString().Trim();
        }

        private static void AppendOptionalString(StringBuilder sb, string key, string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            sb.Append(',');
            AnalyticsJsonWriter.AppendProperty(sb, key, value);
        }

        private static void AppendObjString(StringBuilder sb, ref bool first, string key, string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            if (!first) sb.Append(',');
            first = false;
            AnalyticsJsonWriter.AppendProperty(sb, key, value);
        }

        private static void AppendObjBool(StringBuilder sb, ref bool first, string key, bool value)
        {
            if (!first) sb.Append(',');
            first = false;
            sb.Append('"');
            AnalyticsJsonWriter.AppendEscaped(sb, key);
            sb.Append("\":");
            sb.Append(value ? "true" : "false");
        }

        private static void AppendObjPositiveInt(StringBuilder sb, ref bool first, string key, int value)
        {
            if (value <= 0) return;
            if (!first) sb.Append(',');
            first = false;
            sb.Append('"');
            AnalyticsJsonWriter.AppendEscaped(sb, key);
            sb.Append("\":");
            sb.Append(value.ToString(CultureInfo.InvariantCulture));
        }
    }
}
