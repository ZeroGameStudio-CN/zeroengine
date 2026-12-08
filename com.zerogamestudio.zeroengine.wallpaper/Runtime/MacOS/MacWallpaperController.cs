using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using ZeroEngine.Display;

namespace ZeroEngine.Wallpaper
{
    public interface IMacWallpaperBackend
    {
        bool IsSupported { get; }
        bool IsAttached { get; }
        bool IsWindowFullScreen();
        bool Attach();
        void Detach();
    }

    public sealed class NativeMacWallpaperBackend : IMacWallpaperBackend
    {
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
        [DllImport("WallpaperMacOS")] private static extern bool WallpaperMac_Attach();
        [DllImport("WallpaperMacOS")] private static extern void WallpaperMac_Detach();
        [DllImport("WallpaperMacOS")] private static extern bool WallpaperMac_IsAttached();
        [DllImport("WallpaperMacOS")] private static extern bool WallpaperMac_IsWindowFullScreen();
#endif

        private bool _pluginUnavailable;
        private bool _loggedUnavailable;

        public bool IsSupported
        {
            get
            {
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
                return !_pluginUnavailable;
#else
                return false;
#endif
            }
        }

        public bool IsAttached
        {
            get
            {
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
                if (_pluginUnavailable) return false;
                try { return WallpaperMac_IsAttached(); }
                catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
                {
                    MarkUnavailable(nameof(WallpaperMac_IsAttached), ex);
                    return false;
                }
#else
                return false;
#endif
            }
        }

        public bool IsWindowFullScreen()
        {
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
            if (_pluginUnavailable) return false;
            try { return WallpaperMac_IsWindowFullScreen(); }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                MarkUnavailable(nameof(WallpaperMac_IsWindowFullScreen), ex);
                return false;
            }
#else
            return false;
#endif
        }

        public bool Attach()
        {
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
            if (_pluginUnavailable) return false;
            try { return WallpaperMac_Attach(); }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                MarkUnavailable(nameof(WallpaperMac_Attach), ex);
                return false;
            }
#else
            return false;
#endif
        }

        public void Detach()
        {
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
            if (_pluginUnavailable) return;
            try { WallpaperMac_Detach(); }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                MarkUnavailable(nameof(WallpaperMac_Detach), ex);
            }
#endif
        }

        private void MarkUnavailable(string apiName, Exception ex)
        {
            _pluginUnavailable = true;
            if (_loggedUnavailable) return;
            _loggedUnavailable = true;
            Debug.LogWarning($"[ZeroEngine.Wallpaper][MacOS] Native plugin unavailable at {apiName}: {ex.Message}");
        }
    }

    /// <summary>
    /// macOS desktop wallpaper controller.
    /// Waits non-blockingly for macOS fullscreen Space exit before attaching, rolls back cleanly on timeout/cancel,
    /// and invokes IDisplayService.ReapplyDisplayAfterWallpaper() on detach.
    /// </summary>
    public sealed class MacWallpaperController : IDesktopWallpaperService
    {
        private readonly IMacWallpaperBackend _backend;
        private readonly IDisplayService _displayService;
        private readonly Action _requestExitFullScreen;
        private readonly Func<double> _clockSeconds;
        private readonly Func<CancellationToken, Task> _yieldStepAsync;

        private IDisposable _exclusiveLease;
        private bool _isAttached;
        private bool _isTransitioning;
        private bool _hasCapturedRunInBackground;
        private bool _originalRunInBackground;

        public MacWallpaperController(
            IDisplayService displayService = null,
            IMacWallpaperBackend backend = null,
            Action requestExitFullScreen = null,
            Func<double> clockSeconds = null,
            Func<CancellationToken, Task> yieldStepAsync = null)
        {
            _displayService = displayService;
            _backend = backend ?? new NativeMacWallpaperBackend();
            _requestExitFullScreen = requestExitFullScreen ?? DefaultRequestExitFullScreen;
            _clockSeconds = clockSeconds ?? (() => Time.unscaledTimeAsDouble);
            _yieldStepAsync = yieldStepAsync ?? (ct => Task.Delay(16, ct));
        }

        public bool IsSupported => _backend.IsSupported;
        public bool IsAttached => _isAttached || _backend.IsAttached;
        public bool IsTransitioning => _isTransitioning;
        public bool IsFallbackMode => false;
        public WallpaperInputMode InputMode { get; set; } = WallpaperInputMode.Interactive;

        public event Action<bool> AttachedChanged;

        public bool Attach(WallpaperOptions options = null)
        {
            if (IsAttached) return true;
            if (!IsSupported || _isTransitioning) return false;

            if (_backend.IsWindowFullScreen())
            {
                Debug.LogWarning("[ZeroEngine.Wallpaper][MacOS] Window is currently in a native fullscreen Space. Use AttachAsync to exit fullscreen before attaching.");
                return false;
            }

            return AttachCore((options ?? new WallpaperOptions()).Clone());
        }

        public async Task<bool> AttachAsync(WallpaperOptions options = null, CancellationToken cancellationToken = default)
        {
            if (IsAttached) return true;
            if (!IsSupported || _isTransitioning) return false;

            WallpaperOptions opts = (options ?? new WallpaperOptions()).Clone();
            if (_displayService != null && !_displayService.TryBeginExclusiveTransition("Wallpaper", out _exclusiveLease, suspendCursorConfinement: true))
            {
                Debug.LogWarning($"[ZeroEngine.Wallpaper][MacOS] Cannot attach: display exclusive transition active ({_displayService.ExclusiveTransitionOwner}).");
                return false;
            }

            _isTransitioning = true;
            bool exitedFullscreenForWallpaper = false;
            try
            {
                if (_backend.IsWindowFullScreen())
                {
                    exitedFullscreenForWallpaper = true;
                    _requestExitFullScreen();
                    double deadline = _clockSeconds() + opts.MacFullscreenExitTimeoutSeconds;
                    while (_backend.IsWindowFullScreen())
                    {
                        if (cancellationToken.IsCancellationRequested || _clockSeconds() >= deadline)
                        {
                            ReleaseExclusiveLease();
                            if (exitedFullscreenForWallpaper)
                                _displayService?.ReapplyDisplayAfterWallpaper();
                            return false;
                        }

                        await _yieldStepAsync(cancellationToken);
                    }
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    ReleaseExclusiveLease();
                    if (exitedFullscreenForWallpaper)
                        _displayService?.ReapplyDisplayAfterWallpaper();
                    return false;
                }

                bool attached = AttachNativeOnly(opts);
                if (!attached)
                {
                    ReleaseExclusiveLease();
                    if (exitedFullscreenForWallpaper)
                        _displayService?.ReapplyDisplayAfterWallpaper();
                }
                return attached;
            }
            catch (OperationCanceledException)
            {
                ReleaseExclusiveLease();
                if (exitedFullscreenForWallpaper)
                    _displayService?.ReapplyDisplayAfterWallpaper();
                return false;
            }
            finally
            {
                _isTransitioning = false;
            }
        }

        public void Detach()
        {
            if (!IsAttached && !_hasCapturedRunInBackground && _exclusiveLease == null)
                return;

            try
            {
                if (IsSupported)
                    _backend.Detach();
            }
            finally
            {
                RestoreRunInBackground();
                SetAttached(false);
                ReleaseExclusiveLease();
                // macOS restore contract: explicitly reapply committed fullscreen/resolution after Space exit.
                _displayService?.ReapplyDisplayAfterWallpaper();
            }
        }

        public void Tick() { }

        private bool AttachCore(WallpaperOptions opts)
        {
            if (_displayService != null && !_displayService.TryBeginExclusiveTransition("Wallpaper", out _exclusiveLease, suspendCursorConfinement: true))
                return false;

            _isTransitioning = true;
            try
            {
                bool attached = AttachNativeOnly(opts);
                if (!attached)
                    ReleaseExclusiveLease();
                return attached;
            }
            finally
            {
                _isTransitioning = false;
            }
        }

        private bool AttachNativeOnly(WallpaperOptions opts)
        {
            _originalRunInBackground = Application.runInBackground;
            _hasCapturedRunInBackground = true;
            if (opts.KeepRunInBackground)
                Application.runInBackground = true;

            bool ok = _backend.Attach();
            if (!ok)
            {
                RestoreRunInBackground();
                return false;
            }

            SetAttached(true);
            return true;
        }

        private void DefaultRequestExitFullScreen()
        {
            if (_displayService != null)
                _displayService.Apply(_displayService.Requested.WithFullScreenMode(FullScreenMode.Windowed), DisplayTransitionSource.WallpaperRestore);
            else
                Screen.fullScreenMode = FullScreenMode.Windowed;
        }

        private void RestoreRunInBackground()
        {
            if (_hasCapturedRunInBackground)
            {
                Application.runInBackground = _originalRunInBackground;
                _hasCapturedRunInBackground = false;
            }
        }

        private void ReleaseExclusiveLease()
        {
            IDisposable lease = _exclusiveLease;
            _exclusiveLease = null;
            lease?.Dispose();
        }

        private void SetAttached(bool value)
        {
            if (_isAttached == value) return;
            _isAttached = value;
            try { AttachedChanged?.Invoke(value); }
            catch (Exception e) { Debug.LogError($"[ZeroEngine.Wallpaper][MacOS] AttachedChanged threw: {e.Message}"); }
        }
    }
}
