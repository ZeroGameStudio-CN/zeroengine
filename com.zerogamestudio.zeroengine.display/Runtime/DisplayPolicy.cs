using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Display
{
    [Serializable]
    public struct AspectRatioSpec
    {
        public int width;
        public int height;
        public float tolerance;

        public AspectRatioSpec(int width, int height, float tolerance = 0.015f)
        {
            this.width = Mathf.Max(1, width);
            this.height = Mathf.Max(1, height);
            this.tolerance = Mathf.Max(0.001f, tolerance);
        }

        public float Ratio => height > 0 ? (float)width / height : 16f / 9f;

        public bool Matches(int pixelWidth, int pixelHeight)
        {
            if (pixelWidth <= 0 || pixelHeight <= 0 || width <= 0 || height <= 0)
                return false;

            float aspect = (float)pixelWidth / pixelHeight;
            return Mathf.Abs(aspect - Ratio) <= Mathf.Max(0.001f, tolerance);
        }

        public static AspectRatioSpec Widescreen16By9 => new(16, 9, 0.015f);
        public static AspectRatioSpec Widescreen16By10 => new(16, 10, 0.015f);
    }

    [Serializable]
    public sealed class DisplayPolicy
    {
        public static readonly Vector2Int[] DefaultStandardWindowedResolutions =
        {
            new(3840, 2160),
            new(2560, 1600),
            new(2560, 1440),
            new(1920, 1200),
            new(1920, 1080),
            new(1680, 1050),
            new(1600, 900),
            new(1440, 900),
            new(1366, 768),
            new(1280, 800),
            new(1280, 720),
            new(1024, 576),
            new(960, 540),
            new(640, 360)
        };

        public DisplayAspectPolicyMode aspectMode = DisplayAspectPolicyMode.Free;
        public AspectRatioSpec primaryAspect = AspectRatioSpec.Widescreen16By9;
        public List<AspectRatioSpec> alternateAspects = new() { AspectRatioSpec.Widescreen16By10 };
        public bool allowAlternateAspectOnWindows = true;
        public bool allowAlternateAspectOnMacOS = true;
        public bool allowAlternateAspectOnLinux = true;
        public bool allowAlternateAspectOnHandheld = true;

        public FullScreenMode defaultDesktopMode = FullScreenMode.FullScreenWindow;
        public List<FullScreenMode> allowedDesktopModes = new()
        {
            FullScreenMode.FullScreenWindow,
            FullScreenMode.Windowed,
            FullScreenMode.ExclusiveFullScreen
        };

        public int minResolutionWidth = 640;
        public int minResolutionHeight = 360;
        public int defaultFallbackWidth = 1920;
        public int defaultFallbackHeight = 1080;

        public bool clampWindowedToWorkArea = true;
        public bool enableStartupWindowSyncOnWindows = true;
        public int startupSettleFrames = 2;
        public int windowGeometryTolerancePixels = 4;
        public float pendingTransitionTimeoutSeconds = 2.0f;

        public bool defaultConfineCursor = false;

        public int mobileDefaultFrameRate = 60;
        public List<int> mobileSupportedFrameRates = new() { 30, 60 };
        public bool enableAndroidResolutionPrefGuard = false;
        public bool emitDiagnosticLogs = true;

        public List<Vector2Int> standardWindowedResolutions = new(DefaultStandardWindowedResolutions);

        public static DisplayPolicy CreateDefault() => new();

        public static DisplayPolicy CreateDesktop16By9With16By10()
        {
            return new DisplayPolicy
            {
                aspectMode = DisplayAspectPolicyMode.AspectSet,
                primaryAspect = AspectRatioSpec.Widescreen16By9,
                alternateAspects = new List<AspectRatioSpec> { AspectRatioSpec.Widescreen16By10 },
                allowAlternateAspectOnWindows = true,
                allowAlternateAspectOnMacOS = true,
                allowAlternateAspectOnLinux = true,
                allowAlternateAspectOnHandheld = true,
                defaultDesktopMode = FullScreenMode.FullScreenWindow,
                allowedDesktopModes = new List<FullScreenMode>
                {
                    FullScreenMode.FullScreenWindow,
                    FullScreenMode.Windowed,
                    FullScreenMode.ExclusiveFullScreen
                }
            };
        }

        public bool AllowsAlternateAspect(DisplayPlatformFamily platform, bool isHandheld)
        {
            if (aspectMode != DisplayAspectPolicyMode.AspectSet || alternateAspects == null || alternateAspects.Count == 0)
                return false;

            if (isHandheld && allowAlternateAspectOnHandheld)
                return true;

            return platform switch
            {
                DisplayPlatformFamily.Windows => allowAlternateAspectOnWindows,
                DisplayPlatformFamily.MacOS => allowAlternateAspectOnMacOS,
                DisplayPlatformFamily.Linux => allowAlternateAspectOnLinux,
                _ => false
            };
        }

        public DisplayPolicy Clone()
        {
            return new DisplayPolicy
            {
                aspectMode = aspectMode,
                primaryAspect = primaryAspect,
                alternateAspects = alternateAspects != null ? new List<AspectRatioSpec>(alternateAspects) : new List<AspectRatioSpec>(),
                allowAlternateAspectOnWindows = allowAlternateAspectOnWindows,
                allowAlternateAspectOnMacOS = allowAlternateAspectOnMacOS,
                allowAlternateAspectOnLinux = allowAlternateAspectOnLinux,
                allowAlternateAspectOnHandheld = allowAlternateAspectOnHandheld,
                defaultDesktopMode = defaultDesktopMode,
                allowedDesktopModes = allowedDesktopModes != null ? new List<FullScreenMode>(allowedDesktopModes) : new List<FullScreenMode>(),
                minResolutionWidth = Mathf.Max(320, minResolutionWidth),
                minResolutionHeight = Mathf.Max(200, minResolutionHeight),
                defaultFallbackWidth = Mathf.Max(320, defaultFallbackWidth),
                defaultFallbackHeight = Mathf.Max(200, defaultFallbackHeight),
                clampWindowedToWorkArea = clampWindowedToWorkArea,
                enableStartupWindowSyncOnWindows = enableStartupWindowSyncOnWindows,
                startupSettleFrames = Mathf.Clamp(startupSettleFrames, 1, 30),
                windowGeometryTolerancePixels = Mathf.Clamp(windowGeometryTolerancePixels, 0, 32),
                pendingTransitionTimeoutSeconds = Mathf.Clamp(pendingTransitionTimeoutSeconds, 0.25f, 10f),
                defaultConfineCursor = defaultConfineCursor,
                mobileDefaultFrameRate = Mathf.Clamp(mobileDefaultFrameRate, 15, 240),
                mobileSupportedFrameRates = mobileSupportedFrameRates != null && mobileSupportedFrameRates.Count > 0
                    ? new List<int>(mobileSupportedFrameRates)
                    : new List<int> { 30, 60 },
                enableAndroidResolutionPrefGuard = enableAndroidResolutionPrefGuard,
                emitDiagnosticLogs = emitDiagnosticLogs,
                standardWindowedResolutions = standardWindowedResolutions != null && standardWindowedResolutions.Count > 0
                    ? new List<Vector2Int>(standardWindowedResolutions)
                    : new List<Vector2Int>(DefaultStandardWindowedResolutions)
            };
        }

        public void Validate(List<string> warnings)
        {
            if (warnings == null) return;

            if (minResolutionWidth < 320 || minResolutionHeight < 200)
                warnings.Add("Minimum resolution is smaller than 320x200.");

            if (defaultFallbackWidth < minResolutionWidth || defaultFallbackHeight < minResolutionHeight)
                warnings.Add("Default fallback resolution is smaller than minimum resolution.");

            if (allowedDesktopModes == null || allowedDesktopModes.Count == 0)
                warnings.Add("No allowedDesktopModes configured; default FullScreenWindow will be used.");
            else if (!allowedDesktopModes.Contains(defaultDesktopMode))
                warnings.Add($"defaultDesktopMode '{defaultDesktopMode}' is not present in allowedDesktopModes.");

            if (aspectMode != DisplayAspectPolicyMode.Free && (primaryAspect.width <= 0 || primaryAspect.height <= 0))
                warnings.Add("primaryAspect must have positive width and height.");

            if (mobileDefaultFrameRate < 15 || mobileDefaultFrameRate > 240)
                warnings.Add("mobileDefaultFrameRate should be within [15, 240].");
        }
    }
}
