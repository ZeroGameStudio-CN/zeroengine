using System;
using System.Diagnostics;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace ZeroEngine.Display
{
    public sealed class UnityPlatformDisplayBackend : IPlatformDisplayBackend
    {
        private const string AndroidScreenHeightPrefKey = "Screenmanager Resolution Height";
        private readonly DisplayPolicy _policy;
        private bool _androidPrefGuardCaptured;
        private bool _androidPrefGuardExisted;
        private int _androidPrefGuardOriginalValue;
        private bool _androidPrefGuardWroteSelf;

        public UnityPlatformDisplayBackend(DisplayPolicy policy = null)
        {
            _policy = policy;
        }

        public DisplayPlatformFamily PlatformFamily => ResolveCurrentPlatformFamily();
        public bool IsEditor => Application.isEditor;
        public bool IsBatchMode => Application.isBatchMode;
        public bool IsPlaying => Application.isPlaying;
        public bool IsFocused => Application.isFocused;

        public bool CanApplyScreenResolution
        {
            get
            {
                if (Application.isEditor || Application.isBatchMode)
                    return false;

                DisplayPlatformFamily family = PlatformFamily;
                return family == DisplayPlatformFamily.Windows
                    || family == DisplayPlatformFamily.MacOS
                    || family == DisplayPlatformFamily.Linux;
            }
        }

        public FullScreenMode ScreenFullScreenMode => Screen.fullScreenMode;
        public int ScreenWidth => Screen.width;
        public int ScreenHeight => Screen.height;
        public Resolution CurrentResolution => Screen.currentResolution;
        public Resolution[] SupportedResolutions => Screen.resolutions ?? Array.Empty<Resolution>();

        public int VSyncCount
        {
            get => QualitySettings.vSyncCount;
            set => QualitySettings.vSyncCount = Mathf.Clamp(value, 0, 4);
        }

        public int TargetFrameRate
        {
            get => Application.targetFrameRate;
            set => Application.targetFrameRate = value;
        }

        public string[] QualityNames => QualitySettings.names ?? Array.Empty<string>();
        public int QualityLevel => QualitySettings.GetQualityLevel();

        public CursorLockMode CursorLockState
        {
            get => Cursor.lockState;
            set => Cursor.lockState = value;
        }

        public double MonotonicSeconds => (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;

        public void SetQualityLevel(int index, bool applyExpensiveChanges)
        {
            QualitySettings.SetQualityLevel(index, applyExpensiveChanges);
        }

        public void SetResolution(int width, int height, FullScreenMode mode, RefreshRate refreshRate)
        {
            if (PlatformFamily == DisplayPlatformFamily.Android)
            {
                // Mobile builds do not switch desktop resolutions; keep the optional Android PlayerPrefs guard bounded.
                CaptureAndroidResolutionPrefIfEnabled();
                return;
            }

            if (RefreshRateEquality.IsSpecified(refreshRate))
                Screen.SetResolution(width, height, mode, refreshRate);
            else
                Screen.SetResolution(width, height, mode);
        }

        public bool TryGetWindowedWorkArea(out WindowedWorkAreaBounds bounds)
        {
            bounds = default;
            if (Application.isEditor || Application.isBatchMode)
                return false;

            DisplayPlatformFamily family = PlatformFamily;
            if (family == DisplayPlatformFamily.Windows)
            {
                IntPtr hwnd = Win32WindowInterop.FindCurrentProcessUnityWindow();
                if (hwnd != IntPtr.Zero && Win32WindowInterop.TryGetWindowedWorkAreaBounds(hwnd, out bounds))
                    return true;
            }

            if (family == DisplayPlatformFamily.Windows || family == DisplayPlatformFamily.MacOS || family == DisplayPlatformFamily.Linux)
            {
                try
                {
                    DisplayInfo info = Screen.mainWindowDisplayInfo;
                    RectInt workArea = info.workArea;
                    if (workArea.width <= 0 || workArea.height <= 0)
                        return false;

                    // On Linux Wayland/gamescope, compositors may omit reliable workArea or report full output bounds.
                    // Avoid entering synthetic clamp loops if reported dimensions are clearly untrusted.
                    if (family == DisplayPlatformFamily.Linux && (info.width <= 0 || info.height <= 0))
                        return false;

                    Vector2Int overhead = family == DisplayPlatformFamily.Windows
                        ? new Vector2Int(Win32WindowInterop.FallbackChromeWidthPixels, Win32WindowInterop.FallbackChromeHeightPixels)
                        : Vector2Int.zero;

                    int maxW = workArea.width - overhead.x;
                    int maxH = workArea.height - overhead.y;
                    if (maxW <= 0 || maxH <= 0)
                        return false;

                    float scale = 1f;
                    if (family == DisplayPlatformFamily.MacOS && info.width > 0 && Screen.width > 0)
                    {
                        float candidate = (float)Screen.width / Mathf.Max(1, info.width);
                        if (candidate >= 0.5f && candidate <= 4f)
                            scale = candidate;
                    }

                    bounds = new WindowedWorkAreaBounds(
                        workArea,
                        new Vector2Int(maxW, maxH),
                        overhead,
                        96u,
                        scale,
                        isTrusted: true);
                    return true;
                }
                catch
                {
                    return false;
                }
            }

            return false;
        }

        public bool TryInspectNativeWindow(out DisplayObservedMetrics metrics)
        {
            if (!Application.isEditor && !Application.isBatchMode && PlatformFamily == DisplayPlatformFamily.Windows)
            {
                IntPtr hwnd = Win32WindowInterop.FindCurrentProcessUnityWindow();
                if (hwnd != IntPtr.Zero && Win32WindowInterop.TryInspectWindow(hwnd, out Win32WindowInterop.NativeWindowSnapshot snap))
                {
                    metrics = new DisplayObservedMetrics(
                        Screen.fullScreenMode,
                        Screen.width,
                        Screen.height,
                        Screen.currentResolution.refreshRateRatio,
                        hasNativeWindowMetrics: true,
                        windowRect: snap.WindowRect,
                        clientRect: snap.ClientRect,
                        clientOrigin: snap.ClientOrigin,
                        workArea: snap.WorkArea,
                        dpi: snap.Dpi,
                        style: snap.Style,
                        exStyle: snap.ExStyle,
                        backingScaleFactor: snap.Dpi / 96f);
                    return true;
                }
            }

            metrics = new DisplayObservedMetrics(
                Screen.fullScreenMode,
                Screen.width,
                Screen.height,
                Screen.currentResolution.refreshRateRatio,
                hasNativeWindowMetrics: false);
            return false;
        }

        public bool TryMoveWindowToPosition(Vector2Int position)
        {
            if (Application.isEditor || Application.isBatchMode || PlatformFamily != DisplayPlatformFamily.Windows)
                return false;

            IntPtr hwnd = Win32WindowInterop.FindCurrentProcessUnityWindow();
            return hwnd != IntPtr.Zero && Win32WindowInterop.MoveWindowToPosition(hwnd, position);
        }

        public bool TryNudgeClientSize(int clientWidth, int clientHeight)
        {
            if (Application.isEditor || Application.isBatchMode || PlatformFamily != DisplayPlatformFamily.Windows)
                return false;

            IntPtr hwnd = Win32WindowInterop.FindCurrentProcessUnityWindow();
            return hwnd != IntPtr.Zero && Win32WindowInterop.NudgeClientSize(hwnd, clientWidth, clientHeight);
        }

        public void RevertAndroidResolutionPrefIfOwned()
        {
            if (!_androidPrefGuardWroteSelf)
                return;

            try
            {
                if (_androidPrefGuardExisted)
                    PlayerPrefs.SetInt(AndroidScreenHeightPrefKey, _androidPrefGuardOriginalValue);
                else if (PlayerPrefs.HasKey(AndroidScreenHeightPrefKey))
                    PlayerPrefs.DeleteKey(AndroidScreenHeightPrefKey);
                PlayerPrefs.Save();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[DisplayDiagnostics] Failed to revert Android resolution pref guard: {ex.Message}");
            }
            finally
            {
                _androidPrefGuardWroteSelf = false;
            }
        }

        private void CaptureAndroidResolutionPrefIfEnabled()
        {
            if (_policy == null || !_policy.enableAndroidResolutionPrefGuard || _androidPrefGuardCaptured)
                return;

            _androidPrefGuardCaptured = true;
            _androidPrefGuardExisted = PlayerPrefs.HasKey(AndroidScreenHeightPrefKey);
            if (_androidPrefGuardExisted)
                _androidPrefGuardOriginalValue = PlayerPrefs.GetInt(AndroidScreenHeightPrefKey);
        }

        public static DisplayPlatformFamily ResolveCurrentPlatformFamily()
        {
            return Application.platform switch
            {
                RuntimePlatform.WindowsPlayer or RuntimePlatform.WindowsEditor => DisplayPlatformFamily.Windows,
                RuntimePlatform.OSXPlayer or RuntimePlatform.OSXEditor => DisplayPlatformFamily.MacOS,
                RuntimePlatform.LinuxPlayer or RuntimePlatform.LinuxEditor => DisplayPlatformFamily.Linux,
                RuntimePlatform.Android => DisplayPlatformFamily.Android,
                RuntimePlatform.IPhonePlayer => DisplayPlatformFamily.IOS,
                _ => DisplayPlatformFamily.Other
            };
        }
    }
}
