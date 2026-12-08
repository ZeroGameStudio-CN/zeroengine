using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Display
{
    public enum DisplayAspectPolicyMode
    {
        Free = 0,
        LockedAspect = 1,
        AspectSet = 2
    }

    public enum DisplayTransitionSource
    {
        UserRequest = 0,
        ExternalWindowChange = 1,
        StartupRepair = 2,
        WallpaperRestore = 3,
        PreviewRollback = 4
    }

    public enum DisplayPlatformFamily
    {
        Windows = 0,
        MacOS = 1,
        Linux = 2,
        Android = 3,
        IOS = 4,
        Other = 5
    }

    public static class RefreshRateEquality
    {
        public static bool IsSpecified(RefreshRate rate) => rate.numerator > 0 && rate.denominator > 0;

        public static bool AreEqual(RefreshRate a, RefreshRate b)
        {
            bool aSpec = IsSpecified(a);
            bool bSpec = IsSpecified(b);
            if (!aSpec && !bSpec) return true;
            if (aSpec != bSpec) return false;
            return (ulong)a.numerator * b.denominator == (ulong)b.numerator * a.denominator;
        }

        public static double ToHertz(RefreshRate rate) =>
            IsSpecified(rate) ? (double)rate.numerator / rate.denominator : 0d;

        public static RefreshRate FromHz(int hz) =>
            hz > 0 ? new RefreshRate { numerator = (uint)hz, denominator = 1u } : default;
    }

    public readonly struct DisplayCapabilities
    {
        public DisplayCapabilities(
            DisplayPlatformFamily platform,
            bool supportsWindowModes,
            bool supportsResolutionSwitching,
            bool supportsExclusiveFullScreen,
            bool supportsRefreshRateSelection,
            bool supportsVSyncToggle,
            bool supportsCursorConfinement,
            bool supportsWindowedWorkArea,
            bool isHandheld,
            IReadOnlyList<FullScreenMode> allowedFullScreenModes)
        {
            Platform = platform;
            SupportsWindowModes = supportsWindowModes;
            SupportsResolutionSwitching = supportsResolutionSwitching;
            SupportsExclusiveFullScreen = supportsExclusiveFullScreen;
            SupportsRefreshRateSelection = supportsRefreshRateSelection;
            SupportsVSyncToggle = supportsVSyncToggle;
            SupportsCursorConfinement = supportsCursorConfinement;
            SupportsWindowedWorkArea = supportsWindowedWorkArea;
            IsHandheld = isHandheld;
            AllowedFullScreenModes = allowedFullScreenModes ?? Array.Empty<FullScreenMode>();
        }

        public DisplayPlatformFamily Platform { get; }
        public bool SupportsWindowModes { get; }
        public bool SupportsResolutionSwitching { get; }
        public bool SupportsExclusiveFullScreen { get; }
        public bool SupportsRefreshRateSelection { get; }
        public bool SupportsVSyncToggle { get; }
        public bool SupportsCursorConfinement { get; }
        public bool SupportsWindowedWorkArea { get; }
        public bool IsHandheld { get; }
        public IReadOnlyList<FullScreenMode> AllowedFullScreenModes { get; }
        public bool IsMobile => Platform == DisplayPlatformFamily.Android || Platform == DisplayPlatformFamily.IOS;
        public bool IsDesktop => Platform == DisplayPlatformFamily.Windows
                              || Platform == DisplayPlatformFamily.MacOS
                              || Platform == DisplayPlatformFamily.Linux;

        public bool IsModeAllowed(FullScreenMode mode)
        {
            for (int i = 0; i < AllowedFullScreenModes.Count; i++)
            {
                if (AllowedFullScreenModes[i] == mode)
                    return true;
            }
            return false;
        }
    }

    public readonly struct DisplayRequest
    {
        public DisplayRequest(
            FullScreenMode fullScreenMode,
            int width,
            int height,
            RefreshRate refreshRate = default,
            int preferredRefreshRateHz = 0,
            int vSyncCount = 1,
            int frameRateLimit = -1,
            string qualityName = null,
            bool? confineCursor = null)
        {
            FullScreenMode = fullScreenMode;
            Width = width;
            Height = height;
            RefreshRate = refreshRate;
            PreferredRefreshRateHz = preferredRefreshRateHz;
            VSyncCount = Mathf.Clamp(vSyncCount, 0, 4);
            FrameRateLimit = frameRateLimit;
            QualityName = qualityName;
            HasQuality = !string.IsNullOrEmpty(qualityName);
            HasConfineCursor = confineCursor.HasValue;
            ConfineCursor = confineCursor ?? false;
        }

        public FullScreenMode FullScreenMode { get; }
        public int Width { get; }
        public int Height { get; }
        public RefreshRate RefreshRate { get; }
        public int PreferredRefreshRateHz { get; }
        public int VSyncCount { get; }
        public int FrameRateLimit { get; }
        public string QualityName { get; }
        public bool HasQuality { get; }
        public bool HasConfineCursor { get; }
        public bool ConfineCursor { get; }

        public DisplayRequest WithFullScreenMode(FullScreenMode mode) =>
            new(mode, Width, Height, RefreshRate, PreferredRefreshRateHz, VSyncCount, FrameRateLimit,
                HasQuality ? QualityName : null, HasConfineCursor ? ConfineCursor : (bool?)null);

        public DisplayRequest WithResolution(int width, int height, RefreshRate refreshRate = default, int preferredRefreshHz = 0) =>
            new(FullScreenMode, width, height, refreshRate, preferredRefreshHz, VSyncCount, FrameRateLimit,
                HasQuality ? QualityName : null, HasConfineCursor ? ConfineCursor : (bool?)null);

        public DisplayRequest WithFramePolicy(int vSyncCount, int frameRateLimit) =>
            new(FullScreenMode, Width, Height, RefreshRate, PreferredRefreshRateHz, vSyncCount, frameRateLimit,
                HasQuality ? QualityName : null, HasConfineCursor ? ConfineCursor : (bool?)null);

        public DisplayRequest WithQuality(string qualityName) =>
            new(FullScreenMode, Width, Height, RefreshRate, PreferredRefreshRateHz, VSyncCount, FrameRateLimit,
                qualityName, HasConfineCursor ? ConfineCursor : (bool?)null);

        public DisplayRequest WithConfineCursor(bool confine) =>
            new(FullScreenMode, Width, Height, RefreshRate, PreferredRefreshRateHz, VSyncCount, FrameRateLimit,
                HasQuality ? QualityName : null, confine);
    }

    public readonly struct DisplayEffectiveState
    {
        public DisplayEffectiveState(
            FullScreenMode fullScreenMode,
            int preferredWidth,
            int preferredHeight,
            int effectiveWidth,
            int effectiveHeight,
            RefreshRate refreshRate,
            int vSyncCount,
            int preferredFrameRateLimit,
            int effectiveFrameRateLimit,
            string qualityName,
            bool confineCursor,
            bool isPendingTransition)
        {
            FullScreenMode = fullScreenMode;
            PreferredWidth = preferredWidth;
            PreferredHeight = preferredHeight;
            EffectiveWidth = effectiveWidth;
            EffectiveHeight = effectiveHeight;
            RefreshRate = refreshRate;
            VSyncCount = vSyncCount;
            PreferredFrameRateLimit = preferredFrameRateLimit;
            EffectiveFrameRateLimit = effectiveFrameRateLimit;
            QualityName = qualityName ?? string.Empty;
            ConfineCursor = confineCursor;
            IsPendingTransition = isPendingTransition;
        }

        public FullScreenMode FullScreenMode { get; }
        public int PreferredWidth { get; }
        public int PreferredHeight { get; }
        public int EffectiveWidth { get; }
        public int EffectiveHeight { get; }
        public RefreshRate RefreshRate { get; }
        public int VSyncCount { get; }
        public int PreferredFrameRateLimit { get; }
        public int EffectiveFrameRateLimit { get; }
        public string QualityName { get; }
        public bool ConfineCursor { get; }
        public bool IsPendingTransition { get; }
    }

    public readonly struct WindowedWorkAreaBounds
    {
        public WindowedWorkAreaBounds(
            RectInt workArea,
            Vector2Int maxClientSize,
            Vector2Int windowChromeOverhead,
            uint dpi = 96u,
            float backingScaleFactor = 1f,
            bool isTrusted = true)
        {
            WorkArea = workArea;
            MaxClientSize = maxClientSize;
            WindowChromeOverhead = windowChromeOverhead;
            Dpi = dpi > 0u ? dpi : 96u;
            BackingScaleFactor = backingScaleFactor > 0f ? backingScaleFactor : 1f;
            IsTrusted = isTrusted && maxClientSize.x > 0 && maxClientSize.y > 0;
        }

        public RectInt WorkArea { get; }
        public Vector2Int MaxClientSize { get; }
        public Vector2Int WindowChromeOverhead { get; }
        public uint Dpi { get; }
        public float BackingScaleFactor { get; }
        public bool IsTrusted { get; }
    }

    public readonly struct DisplayObservedMetrics
    {
        public DisplayObservedMetrics(
            FullScreenMode observedMode,
            int renderWidth,
            int renderHeight,
            RefreshRate refreshRate,
            bool hasNativeWindowMetrics = false,
            RectInt windowRect = default,
            RectInt clientRect = default,
            Vector2Int clientOrigin = default,
            RectInt workArea = default,
            uint dpi = 96u,
            long style = 0,
            long exStyle = 0,
            float backingScaleFactor = 1f)
        {
            ObservedMode = observedMode;
            RenderWidth = renderWidth;
            RenderHeight = renderHeight;
            RefreshRate = refreshRate;
            HasNativeWindowMetrics = hasNativeWindowMetrics;
            WindowRect = windowRect;
            ClientRect = clientRect;
            ClientOrigin = clientOrigin;
            WorkArea = workArea;
            Dpi = dpi > 0u ? dpi : 96u;
            Style = style;
            ExStyle = exStyle;
            BackingScaleFactor = backingScaleFactor > 0f ? backingScaleFactor : 1f;
        }

        public FullScreenMode ObservedMode { get; }
        public int RenderWidth { get; }
        public int RenderHeight { get; }
        public RefreshRate RefreshRate { get; }
        public bool HasNativeWindowMetrics { get; }
        public RectInt WindowRect { get; }
        public RectInt ClientRect { get; }
        public Vector2Int ClientOrigin { get; }
        public RectInt WorkArea { get; }
        public uint Dpi { get; }
        public long Style { get; }
        public long ExStyle { get; }
        public float BackingScaleFactor { get; }
        public Vector2Int TitleBarOffset => HasNativeWindowMetrics
            ? new Vector2Int(ClientOrigin.x - WindowRect.xMin, ClientOrigin.y - WindowRect.yMin)
            : Vector2Int.zero;
    }

    public readonly struct DisplayApplyResult
    {
        private DisplayApplyResult(
            bool success,
            string error,
            int resolutionSetCount,
            bool qualityChanged,
            bool wasNoOp,
            DisplayEffectiveState effectiveState,
            DisplayTransitionSource source)
        {
            Success = success;
            Error = error;
            ResolutionSetCount = resolutionSetCount;
            QualityChanged = qualityChanged;
            WasNoOp = wasNoOp;
            EffectiveState = effectiveState;
            Source = source;
        }

        public bool Success { get; }
        public string Error { get; }
        public int ResolutionSetCount { get; }
        public bool QualityChanged { get; }
        public bool WasNoOp { get; }
        public DisplayEffectiveState EffectiveState { get; }
        public DisplayTransitionSource Source { get; }

        public static DisplayApplyResult Applied(
            DisplayEffectiveState effectiveState,
            int resolutionSetCount,
            bool qualityChanged,
            bool wasNoOp,
            DisplayTransitionSource source) =>
            new(true, null, resolutionSetCount, qualityChanged, wasNoOp, effectiveState, source);

        public static DisplayApplyResult Failed(
            string error,
            DisplayEffectiveState effectiveState,
            DisplayTransitionSource source) =>
            new(false, string.IsNullOrEmpty(error) ? "display-apply-failed" : error, 0, false, false, effectiveState, source);
    }

    public readonly struct DisplayStateChangedEvent
    {
        public DisplayStateChangedEvent(
            DisplayTransitionSource source,
            DisplayEffectiveState effectiveState,
            DisplayObservedMetrics observedMetrics,
            bool wasExternalChange)
        {
            Source = source;
            EffectiveState = effectiveState;
            ObservedMetrics = observedMetrics;
            WasExternalChange = wasExternalChange;
        }

        public DisplayTransitionSource Source { get; }
        public DisplayEffectiveState EffectiveState { get; }
        public DisplayObservedMetrics ObservedMetrics { get; }
        public bool WasExternalChange { get; }
    }
}
