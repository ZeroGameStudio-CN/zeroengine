using UnityEngine;

namespace ZGS.Analytics
{
    /// <summary>
    /// 匿名设备 ID 采集策略。隐私合规或受限平台可设为 <see cref="Disabled"/> 彻底禁用（无静默回退哈希）。
    /// </summary>
    public enum DeviceIdPolicy
    {
        DefaultHashed = 0,
        Disabled = 1
    }

    /// <summary>
    /// 设备信息采集 - 工业级标准
    /// 参考 Firebase Analytics / Unity Analytics
    /// </summary>
    public static class DeviceInfo
    {
        #region Device Properties
        
        /// <summary>匿名设备ID (SHA256哈希)</summary>
        public static string DeviceId => GetHashedDeviceId();
        
        /// <summary>设备型号</summary>
        public static string DeviceModel => SystemInfo.deviceModel;
        
        /// <summary>设备类型 (Desktop/Handheld/Console)</summary>
        public static string DeviceType => SystemInfo.deviceType.ToString();
        
        /// <summary>CPU型号</summary>
        public static string Cpu => SystemInfo.processorType;
        
        /// <summary>CPU核心数</summary>
        public static int CpuCores => SystemInfo.processorCount;
        
        /// <summary>CPU频率 (MHz)</summary>
        public static int CpuFrequency => SystemInfo.processorFrequency;
        
        /// <summary>GPU型号</summary>
        public static string Gpu => SystemInfo.graphicsDeviceName;
        
        /// <summary>GPU厂商</summary>
        public static string GpuVendor => SystemInfo.graphicsDeviceVendor;
        
        /// <summary>显存 (MB)</summary>
        public static int GpuMemory => SystemInfo.graphicsMemorySize;
        
        /// <summary>系统内存 (MB)</summary>
        public static int RamMb => SystemInfo.systemMemorySize;
        
        #endregion
        
        #region OS Properties
        
        /// <summary>平台 (WindowsPlayer/OSXPlayer/LinuxPlayer/IPhonePlayer/Android/Switch/PS5/GameCoreXboxSeries 等)</summary>
        public static string Platform => Application.platform.ToString();

        /// <summary>规范 v2 平台家族 (pc/ios/android/switch/ps/xbox/web/other)</summary>
        public static string PlatformFamily => MapPlatformFamily(Application.platform);

        /// <summary>默认分发渠道 (可由 ZGSAnalyticsConfig.storeChannel 覆盖)</summary>
        public static string DefaultStoreChannel => MapDefaultStoreChannel(Application.platform);

        /// <summary>完整操作系统版本</summary>
        public static string Os => SystemInfo.operatingSystem;
        
        /// <summary>操作系统家族</summary>
        public static string OsFamily => SystemInfo.operatingSystemFamily.ToString();
        
        #endregion
        
        #region Display Properties
        
        /// <summary>屏幕宽度</summary>
        public static int ScreenWidth => Screen.width;
        
        /// <summary>屏幕高度</summary>
        public static int ScreenHeight => Screen.height;
        
        /// <summary>屏幕分辨率 (WxH)</summary>
        public static string ScreenResolution => $"{Screen.width}x{Screen.height}";
        
        /// <summary>屏幕DPI</summary>
        public static float ScreenDpi => Screen.dpi;
        
        /// <summary>是否全屏</summary>
        public static bool IsFullscreen => Screen.fullScreen;
        
        /// <summary>画质等级</summary>
        public static int QualityLevel => QualitySettings.GetQualityLevel();
        
        /// <summary>画质名称（防止无画质配置或 headless 构建数组越界）</summary>
        public static string QualityName
        {
            get
            {
                string[] names = QualitySettings.names;
                int level = QualitySettings.GetQualityLevel();
                if (names == null || level < 0 || level >= names.Length)
                    return string.Empty;
                return names[level] ?? string.Empty;
            }
        }
        
        #endregion
        
        #region App Properties
        
        /// <summary>应用版本</summary>
        public static string AppVersion => Application.version;
        
        /// <summary>Unity版本</summary>
        public static string UnityVersion => Application.unityVersion;
        
        /// <summary>构建GUID</summary>
        public static string BuildGuid => Application.buildGUID;
        
        /// <summary>是否编辑器</summary>
        public static bool IsEditor => Application.isEditor;
        
        /// <summary>是否Debug构建</summary>
        public static bool IsDebug => Debug.isDebugBuild;
        
        /// <summary>安装模式</summary>
        public static string InstallMode => Application.installMode.ToString();
        
        #endregion
        
        #region User Properties
        
        /// <summary>系统语言</summary>
        public static string Language => Application.systemLanguage.ToString();
        
        /// <summary>系统区域国家代码 (ISO 3166-1 alpha-2, 如 CN/US/HK)</summary>
        public static string Country => GetCountryCode();
        
        private static string _countryCode;
        private static string GetCountryCode()
        {
            if (!string.IsNullOrEmpty(_countryCode)) return _countryCode;
            try
            {
                _countryCode = System.Globalization.RegionInfo.CurrentRegion.TwoLetterISORegionName;
            }
            catch
            {
                _countryCode = "Unknown";
            }
            return _countryCode;
        }
        
        #endregion
        
        #region Helpers
        
        private static string _hashedDeviceId;
        private static volatile DeviceStaticSnapshot _cachedSnapshot;

        internal sealed class DeviceStaticSnapshot
        {
            public string AppVersion { get; }
            public string Platform { get; }
            public string PlatformFamily { get; }
            public string DefaultStoreChannel { get; }
            public string Country { get; }
            public string DeviceModel { get; }
            public string BuildGuid { get; }
            public bool IsEditor { get; }

            public DeviceStaticSnapshot(
                string appVersion,
                string platform,
                string platformFamily,
                string defaultStoreChannel,
                string country,
                string deviceModel,
                string buildGuid,
                bool isEditor)
            {
                AppVersion = appVersion ?? "0.0.0";
                Platform = platform ?? "Unknown";
                PlatformFamily = platformFamily ?? "other";
                DefaultStoreChannel = defaultStoreChannel ?? "other";
                Country = country ?? string.Empty;
                DeviceModel = deviceModel ?? string.Empty;
                BuildGuid = buildGuid ?? string.Empty;
                IsEditor = isEditor;
            }
        }

        /// <summary>
        /// Captures Unity main-thread static device/app properties into an immutable snapshot
        /// so background-thread callers can safely serialize v2 envelopes without calling Unity APIs.
        /// </summary>
        internal static DeviceStaticSnapshot CaptureMainThreadSnapshot()
        {
            try
            {
                var snap = new DeviceStaticSnapshot(
                    appVersion: Application.version,
                    platform: Application.platform.ToString(),
                    platformFamily: MapPlatformFamily(Application.platform),
                    defaultStoreChannel: MapDefaultStoreChannel(Application.platform),
                    country: GetCountryCode(),
                    deviceModel: SystemInfo.deviceModel,
                    buildGuid: Application.buildGUID,
                    isEditor: Application.isEditor);
                _cachedSnapshot = snap;
                return snap;
            }
            catch
            {
                return _cachedSnapshot ?? new DeviceStaticSnapshot(
                    "0.0.0", "Unknown", "other", "other", GetCountryCode(), string.Empty, string.Empty, false);
            }
        }

        internal static DeviceStaticSnapshot GetCachedOrCaptureSnapshot()
        {
            DeviceStaticSnapshot snap = _cachedSnapshot;
            if (snap != null) return snap;
            if (CoroutineRunner.IsMainThread())
                return CaptureMainThreadSnapshot();
            return new DeviceStaticSnapshot(
                "0.0.0", "Unknown", "other", "other", GetCountryCode(), string.Empty, string.Empty, false);
        }

        /// <summary>
        /// 设备 ID 采集策略；设为 <see cref="DeviceIdPolicy.Disabled"/> 时始终返回空字符串且不回退系统硬件哈希。
        /// </summary>
        public static DeviceIdPolicy DeviceIdCollectionPolicy { get; set; } = DeviceIdPolicy.DefaultHashed;

        /// <summary>
        /// 可插拔匿名设备 ID 提供者（用于 iOS 隐私规范或主机平台合规覆写；返回 null/空时回退默认哈希；
        /// 若 <see cref="DeviceIdCollectionPolicy"/> 为 <see cref="DeviceIdPolicy.Disabled"/> 则不会调用）。
        /// </summary>
        public static System.Func<string> DeviceIdProvider { get; set; }

        private static readonly System.Collections.Generic.HashSet<string> ValidStoreChannels =
            new System.Collections.Generic.HashSet<string>(System.StringComparer.Ordinal)
            {
                "steam", "epic", "appstore", "googleplay", "taptap",
                "nintendo", "psn", "xbox", "direct", "editor", "other"
            };

        internal static bool IsValidStoreChannel(string value)
        {
            return !string.IsNullOrWhiteSpace(value) &&
                   ValidStoreChannels.Contains(value.Trim().ToLowerInvariant());
        }

        internal static string ResolveEffectiveStoreChannel(string explicitChannel, out string source)
        {
            if (!string.IsNullOrWhiteSpace(explicitChannel))
            {
                string lower = explicitChannel.Trim().ToLowerInvariant();
                if (ValidStoreChannels.Contains(lower))
                {
                    source = "explicit";
                    return lower;
                }
            }

            if (!string.IsNullOrWhiteSpace(AnalyticsConfig.StoreChannel))
            {
                string lower = AnalyticsConfig.StoreChannel.Trim().ToLowerInvariant();
                if (ValidStoreChannels.Contains(lower))
                {
                    source = "config";
                    return lower;
                }
            }

            source = "default";
            return GetCachedOrCaptureSnapshot().DefaultStoreChannel;
        }

        internal static string MapFormFactor(UnityEngine.DeviceType deviceType, RuntimePlatform platform)
        {
            if (deviceType == UnityEngine.DeviceType.Console)
                return "console";
            switch (platform)
            {
                case RuntimePlatform.Switch:
                case RuntimePlatform.PS4:
                case RuntimePlatform.PS5:
                case RuntimePlatform.XboxOne:
                case RuntimePlatform.GameCoreXboxOne:
                case RuntimePlatform.GameCoreXboxSeries:
                    return "console";
            }

            if (deviceType == UnityEngine.DeviceType.Handheld)
                return "handheld";
            if (deviceType == UnityEngine.DeviceType.Desktop)
                return "desktop";
            return "other";
        }

        internal static void ResetDeviceIdStateForTests()
        {
            DeviceIdCollectionPolicy = DeviceIdPolicy.DefaultHashed;
            DeviceIdProvider = null;
            _hashedDeviceId = null;
        }

        private static string GetHashedDeviceId()
        {
            if (DeviceIdCollectionPolicy == DeviceIdPolicy.Disabled)
                return string.Empty;

            if (DeviceIdProvider != null)
            {
                try
                {
                    string custom = DeviceIdProvider();
                    if (!string.IsNullOrWhiteSpace(custom))
                        return custom.Trim();
                }
                catch { }
            }

            if (!string.IsNullOrEmpty(_hashedDeviceId)) return _hashedDeviceId;

            string raw = SystemInfo.deviceUniqueIdentifier ?? string.Empty;
            using (var sha256 = System.Security.Cryptography.SHA256.Create())
            {
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes(raw);
                byte[] hash = sha256.ComputeHash(bytes);
                _hashedDeviceId = System.BitConverter.ToString(hash).Replace("-", "").Substring(0, 16).ToLowerInvariant();
            }
            return _hashedDeviceId;
        }

        internal static string MapPlatformFamily(RuntimePlatform platform)
        {
            switch (platform)
            {
                case RuntimePlatform.WindowsPlayer:
                case RuntimePlatform.WindowsEditor:
                case RuntimePlatform.WindowsServer:
                case RuntimePlatform.OSXPlayer:
                case RuntimePlatform.OSXEditor:
                case RuntimePlatform.OSXServer:
                case RuntimePlatform.LinuxPlayer:
                case RuntimePlatform.LinuxEditor:
                case RuntimePlatform.LinuxServer:
                    return "pc";
                case RuntimePlatform.IPhonePlayer:
                case RuntimePlatform.tvOS:
                case RuntimePlatform.VisionOS:
                    return "ios";
                case RuntimePlatform.Android:
                    return "android";
                case RuntimePlatform.Switch:
                    return "switch";
                case RuntimePlatform.PS4:
                case RuntimePlatform.PS5:
                    return "ps";
                case RuntimePlatform.XboxOne:
                case RuntimePlatform.GameCoreXboxOne:
                case RuntimePlatform.GameCoreXboxSeries:
                    return "xbox";
                case RuntimePlatform.WebGLPlayer:
                    return "web";
                default:
                    return "other";
            }
        }

        internal static string MapDefaultStoreChannel(RuntimePlatform platform)
        {
            if (Application.isEditor)
                return "editor";
            switch (platform)
            {
                case RuntimePlatform.IPhonePlayer:
                case RuntimePlatform.tvOS:
                case RuntimePlatform.VisionOS:
                    return "appstore";
                case RuntimePlatform.Android:
                    return "googleplay";
                case RuntimePlatform.Switch:
                    return "nintendo";
                case RuntimePlatform.PS4:
                case RuntimePlatform.PS5:
                    return "psn";
                case RuntimePlatform.XboxOne:
                case RuntimePlatform.GameCoreXboxOne:
                case RuntimePlatform.GameCoreXboxSeries:
                    return "xbox";
                case RuntimePlatform.WindowsPlayer:
                case RuntimePlatform.OSXPlayer:
                case RuntimePlatform.LinuxPlayer:
                    return "direct";
                default:
                    return "other";
            }
        }
        
        /// <summary>
        /// 获取所有设备属性的字典 (用于事件附加)
        /// </summary>
        public static System.Collections.Generic.Dictionary<string, object> ToDictionary()
        {
            return new System.Collections.Generic.Dictionary<string, object>
            {
                // Device
                ["device_id"] = DeviceId,
                ["device_model"] = DeviceModel,
                ["device_type"] = DeviceType,
                ["cpu"] = Cpu,
                ["cpu_cores"] = CpuCores,
                ["cpu_freq"] = CpuFrequency,
                ["gpu"] = Gpu,
                ["gpu_vendor"] = GpuVendor,
                ["gpu_memory"] = GpuMemory,
                ["ram_mb"] = RamMb,
                
                // OS
                ["platform"] = Platform,
                ["os"] = Os,
                ["os_family"] = OsFamily,
                
                // Display
                ["screen_width"] = ScreenWidth,
                ["screen_height"] = ScreenHeight,
                ["screen_dpi"] = ScreenDpi,
                ["is_fullscreen"] = IsFullscreen,
                ["quality_level"] = QualityLevel,
                
                // App
                ["app_version"] = AppVersion,
                ["unity_version"] = UnityVersion,
                ["build_guid"] = BuildGuid,
                ["is_editor"] = IsEditor,
                ["is_debug"] = IsDebug,
                ["install_mode"] = InstallMode,
                
                // User
                ["language"] = Language,
                ["country"] = Country
            };
        }
        
        #endregion
    }
}
