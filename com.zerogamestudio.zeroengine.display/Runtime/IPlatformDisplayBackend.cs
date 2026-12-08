using UnityEngine;

namespace ZeroEngine.Display
{
    /// <summary>
    /// Platform boundary for DisplayService so all multi-platform logic can be tested deterministically in EditMode.
    /// </summary>
    public interface IPlatformDisplayBackend
    {
        DisplayPlatformFamily PlatformFamily { get; }
        bool IsEditor { get; }
        bool IsBatchMode { get; }
        bool IsPlaying { get; }
        bool IsFocused { get; }
        bool CanApplyScreenResolution { get; }
        FullScreenMode ScreenFullScreenMode { get; }
        int ScreenWidth { get; }
        int ScreenHeight { get; }
        Resolution CurrentResolution { get; }
        Resolution[] SupportedResolutions { get; }
        int VSyncCount { get; set; }
        int TargetFrameRate { get; set; }
        string[] QualityNames { get; }
        int QualityLevel { get; }
        CursorLockMode CursorLockState { get; set; }
        double MonotonicSeconds { get; }

        void SetQualityLevel(int index, bool applyExpensiveChanges);
        void SetResolution(int width, int height, FullScreenMode mode, RefreshRate refreshRate);
        bool TryGetWindowedWorkArea(out WindowedWorkAreaBounds bounds);
        bool TryInspectNativeWindow(out DisplayObservedMetrics metrics);
        bool TryMoveWindowToPosition(Vector2Int position);
        bool TryNudgeClientSize(int clientWidth, int clientHeight);
    }
}
