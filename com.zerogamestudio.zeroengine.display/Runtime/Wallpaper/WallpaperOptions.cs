using System;

namespace ZeroEngine.Wallpaper
{
    public enum WallpaperInputMode
    {
        PassThrough = 0,
        Interactive = 1,
        Smart = 2
    }

    public sealed class WallpaperOptions
    {
        public string TrayTooltip { get; set; } = "Wallpaper Mode (Click to exit)";
        public string FallbackTrayTooltip { get; set; } = "Wallpaper Mode (Fallback, Click to exit)";
        public WallpaperInputMode InputMode { get; set; } = WallpaperInputMode.Interactive;
        public bool KeepRunInBackground { get; set; } = true;
        public float MacFullscreenExitTimeoutSeconds { get; set; } = 3.0f;

        /// <summary>
        /// Optional callback invoked when the user clicks the tray icon to exit wallpaper mode.
        /// Return true if the caller takes ownership of exiting wallpaper mode; return false to Detach directly.
        /// </summary>
        public Func<bool> TrayExitRequestHandler { get; set; }

        public Action<string> LogInfo { get; set; }
        public Action<string> LogWarning { get; set; }
        public Action<string> LogError { get; set; }

        public WallpaperOptions Clone()
        {
            return new WallpaperOptions
            {
                TrayTooltip = string.IsNullOrEmpty(TrayTooltip) ? "Wallpaper Mode (Click to exit)" : TrayTooltip,
                FallbackTrayTooltip = string.IsNullOrEmpty(FallbackTrayTooltip) ? "Wallpaper Mode (Fallback, Click to exit)" : FallbackTrayTooltip,
                InputMode = InputMode,
                KeepRunInBackground = KeepRunInBackground,
                MacFullscreenExitTimeoutSeconds = MacFullscreenExitTimeoutSeconds > 0.1f ? MacFullscreenExitTimeoutSeconds : 3.0f,
                TrayExitRequestHandler = TrayExitRequestHandler,
                LogInfo = LogInfo,
                LogWarning = LogWarning,
                LogError = LogError
            };
        }
    }
}
