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

    public interface IMacWallpaperVisibilityBackend
    {
        /// <summary>Returns 0 = visible, 1 = fully occluded, -1 = unknown/unavailable.</summary>
        int GetOcclusionState();
        bool IsScreenAsleep();
        bool IsSessionInactive();
        bool IsMiniaturized();
    }

    public sealed class NativeMacWallpaperBackend : IMacWallpaperBackend, IMacWallpaperVisibilityBackend
    {
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
        [DllImport("WallpaperMacOS")] private static extern bool WallpaperMac_Attach();
        [DllImport("WallpaperMacOS")] private static extern void WallpaperMac_Detach();
        [DllImport("WallpaperMacOS")] private static extern bool WallpaperMac_IsAttached();
        [DllImport("WallpaperMacOS")] private static extern bool WallpaperMac_IsWindowFullScreen();
        [DllImport("WallpaperMacOS")] private static extern int WallpaperMac_GetOcclusionState();
        [DllImport("WallpaperMacOS")] private static extern bool WallpaperMac_IsScreenAsleep();
        [DllImport("WallpaperMacOS")] private static extern bool WallpaperMac_IsSessionInactive();
        [DllImport("WallpaperMacOS")] private static extern bool WallpaperMac_IsMiniaturized();
#endif

        private bool _pluginUnavailable;
        private bool _visibilityExportsUnavailable;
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

        public int GetOcclusionState()
        {
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
            if (_pluginUnavailable || _visibilityExportsUnavailable) return -1;
            try { return WallpaperMac_GetOcclusionState(); }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                _visibilityExportsUnavailable = true;
                return -1;
            }
#else
            return -1;
#endif
        }

        public bool IsScreenAsleep()
        {
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
            if (_pluginUnavailable || _visibilityExportsUnavailable) return false;
            try { return WallpaperMac_IsScreenAsleep(); }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                _visibilityExportsUnavailable = true;
                return false;
            }
#else
            return false;
#endif
        }

        public bool IsSessionInactive()
        {
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
            if (_pluginUnavailable || _visibilityExportsUnavailable) return false;
            try { return WallpaperMac_IsSessionInactive(); }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                _visibilityExportsUnavailable = true;
                return false;
            }
#else
            return false;
#endif
        }

        public bool IsMiniaturized()
        {
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
            if (_pluginUnavailable || _visibilityExportsUnavailable) return false;
            try { return WallpaperMac_IsMiniaturized(); }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                _visibilityExportsUnavailable = true;
                return false;
            }
#else
            return false;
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
    /// invokes IDisplayService.ReapplyDisplayAfterWallpaper() on detach, and integrates fail-open visibility reporting.
    /// </summary>
    public sealed class MacWallpaperController : IDesktopWallpaperService
    {
        private readonly IMacWallpaperBackend _backend;
        private readonly IMacWallpaperVisibilityBackend _visibilityBackend;
        private readonly WallpaperVisibilityEvaluator _visibilityEvaluator;
        private readonly IDisplayService _displayService;
        private readonly Action _requestExitFullScreen;
        private readonly Func<double> _clockSeconds;
        private readonly Func<CancellationToken, Task> _yieldStepAsync;
        private readonly Func<int> _frameCountProvider;

        private IDisposable _exclusiveLease;
        private bool _isAttached;
        private bool _isTransitioning;
        private bool _hasCapturedRunInBackground;
        private bool _originalRunInBackground;
        private int _attachGeneration;
        private bool _monitoringVisibility;
        private int _lastTickFrame = -1;

        public MacWallpaperController(
            IDisplayService displayService = null,
            IMacWallpaperBackend backend = null,
            Action requestExitFullScreen = null,
            Func<double> clockSeconds = null,
            Func<CancellationToken, Task> yieldStepAsync = null,
            IMacWallpaperVisibilityBackend visibilityBackend = null,
            Func<int> frameCountProvider = null,
            WallpaperVisibilityPolicy? visibilityPolicy = null)
        {
            _displayService = displayService;
            _backend = backend ?? new NativeMacWallpaperBackend();
            _visibilityBackend = visibilityBackend ?? (_backend as IMacWallpaperVisibilityBackend);
            _visibilityEvaluator = new WallpaperVisibilityEvaluator(visibilityPolicy ?? WallpaperVisibilityPolicy.CreateDefault());
            _requestExitFullScreen = requestExitFullScreen ?? DefaultRequestExitFullScreen;
            _clockSeconds = clockSeconds ?? (() => Time.unscaledTimeAsDouble);
            _yieldStepAsync = yieldStepAsync ?? (ct => Task.Delay(16, ct));
            _frameCountProvider = frameCountProvider ?? (() => Application.isPlaying ? Time.frameCount : -1);

            _visibilityEvaluator.SnapshotChanged += s => VisibilityChanged?.Invoke(s);
            _visibilityEvaluator.WakeRequested += r => WakeRequested?.Invoke(r);
        }

        public bool IsSupported => _backend.IsSupported;
        public bool IsAttached => _isAttached || _backend.IsAttached;
        public bool IsTransitioning => _isTransitioning;
        public bool IsFallbackMode => false;
        public WallpaperInputMode InputMode { get; set; } = WallpaperInputMode.Interactive;
        public int AttachGeneration => _attachGeneration;
        public WallpaperVisibilityPolicy VisibilityPolicy => _visibilityEvaluator.Policy;
        public WallpaperVisibilitySnapshot Visibility => _visibilityEvaluator.Current;

        public event Action<bool> AttachedChanged;
        public event Action<WallpaperVisibilitySnapshot> VisibilityChanged;
        public event Action<WallpaperVisibilityReason> WakeRequested;

        public void BeginVisibilityMonitoring() => _monitoringVisibility = true;

        public void EndVisibilityMonitoring()
        {
            _monitoringVisibility = false;
            double now = _clockSeconds();
            _visibilityEvaluator.SetSessionLocked(false, now);
            _visibilityEvaluator.SetAllDisplaysOff(false, now);
            _visibilityEvaluator.SetWindowMinimized(false, now);
            _visibilityEvaluator.ClearOutputs(now);
            _visibilityEvaluator.RequestImmediateWake(now, WallpaperVisibilityReason.TransitionOrWakePending);
        }

        public void SetVisibilityPolicy(WallpaperVisibilityPolicy policy) =>
            _visibilityEvaluator.SetPolicy(policy, _clockSeconds());

        public void RequestImmediateWake(WallpaperVisibilityReason reason = WallpaperVisibilityReason.TransitionOrWakePending) =>
            _visibilityEvaluator.RequestImmediateWake(_clockSeconds(), reason);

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
            _visibilityEvaluator.SetTransitioning(true, _clockSeconds());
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
                _visibilityEvaluator.SetTransitioning(false, _clockSeconds());
            }
        }

        public void Detach()
        {
            if (!IsAttached && !_hasCapturedRunInBackground && _exclusiveLease == null)
                return;

            _visibilityEvaluator.SetTransitioning(true, _clockSeconds());
            try
            {
                if (IsSupported)
                    _backend.Detach();
            }
            finally
            {
                RestoreRunInBackground();
                _attachGeneration++;
                _visibilityEvaluator.SetAttachedState(false, false, _attachGeneration, _clockSeconds());
                SetAttached(false);
                ReleaseExclusiveLease();
                // macOS restore contract: explicitly reapply committed fullscreen/resolution after Space exit.
                _displayService?.ReapplyDisplayAfterWallpaper();
                _visibilityEvaluator.SetTransitioning(false, _clockSeconds());
            }
        }

        public void Tick()
        {
            int frame = _frameCountProvider != null ? _frameCountProvider() : -1;
            if (frame >= 0 && frame == _lastTickFrame)
                return;
            _lastTickFrame = frame;

            double now = _clockSeconds();
            if ((_monitoringVisibility || IsAttached) && _visibilityBackend != null)
            {
                _visibilityEvaluator.SetSessionLocked(_visibilityBackend.IsSessionInactive(), now);
                _visibilityEvaluator.SetAllDisplaysOff(_visibilityBackend.IsScreenAsleep(), now);
                _visibilityEvaluator.SetWindowMinimized(!IsAttached && _visibilityBackend.IsMiniaturized(), now);

                int occ = _visibilityBackend.GetOcclusionState();
                if (occ == 0)
                {
                    _visibilityEvaluator.ReportOutput(new WallpaperOutputEvidence(
                        "macos-main", WallpaperOutputState.Visible, isReliable: true, now, _attachGeneration), now);
                }
                else if (occ == 1)
                {
                    _visibilityEvaluator.ReportOutput(new WallpaperOutputEvidence(
                        "macos-main", WallpaperOutputState.Occluded, isReliable: true, now, _attachGeneration), now);
                }
                else
                {
                    _visibilityEvaluator.ReportOutput(new WallpaperOutputEvidence(
                        "macos-main", WallpaperOutputState.Uncertain, isReliable: false, now, _attachGeneration), now);
                }
            }

            _visibilityEvaluator.Evaluate(now);
        }

        private bool AttachCore(WallpaperOptions opts)
        {
            if (_displayService != null && !_displayService.TryBeginExclusiveTransition("Wallpaper", out _exclusiveLease, suspendCursorConfinement: true))
                return false;

            _isTransitioning = true;
            _visibilityEvaluator.SetTransitioning(true, _clockSeconds());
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
                _visibilityEvaluator.SetTransitioning(false, _clockSeconds());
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

            _attachGeneration++;
            _visibilityEvaluator.SetAttachedState(true, false, _attachGeneration, _clockSeconds());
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
            if (!_hasCapturedRunInBackground) return;
            Application.runInBackground = _originalRunInBackground;
            _hasCapturedRunInBackground = false;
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
            catch (Exception e) { Debug.LogError($"[ZeroEngine.Wallpaper][MacOS] AttachedChanged subscriber threw: {e.Message}"); }
        }
    }
}
