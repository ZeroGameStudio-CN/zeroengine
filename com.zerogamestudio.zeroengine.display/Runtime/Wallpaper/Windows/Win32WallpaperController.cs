#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using ZeroEngine.Display;
using static ZeroEngine.Display.Win32WindowInterop;

namespace ZeroEngine.Wallpaper
{
    /// <summary>
    /// Windows desktop wallpaper controller (WorkerW + Win11 24H2+ fallback).
    /// Strictly guarantees 0 Screen.SetResolution calls on restore and notifies IDisplayService via observe-only contract.
    /// </summary>
    public sealed class Win32WallpaperController : IDesktopWallpaperService
    {
        private const int PlacementAttempts = 2;
        private const int GeometryTolerancePixels = 4;
        private const int MaxPostRestoreScreenSyncNudges = 2;

        private readonly IWin32WallpaperBackend _backend;
        private readonly IWallpaperTrayBackend _trayBackend;
        private readonly IWallpaperInputBackend _inputBackend;
        private readonly IWin32VisibilityBackend _visibilityBackend;
        private readonly Win32WallpaperVisibilityMonitor _visibilityMonitor;
        private readonly WallpaperVisibilityEvaluator _visibilityEvaluator;
        private readonly IDisplayService _displayService;
        private readonly Func<double> _clockSeconds;
        private readonly Func<Vector2Int> _screenSizeProvider;
        private readonly Func<int> _frameCountProvider;
        private readonly bool _isEditor;

        private WallpaperOptions _activeOptions = new();
        private IDisposable _exclusiveLease;

        private bool _isAttached;
        private bool _isTransitioning;
        private bool _useFallbackMode;
        private int _attachGeneration;
        private bool _visibilityMonitoringRequested;
        private int _lastTickFrame = -1;
        private IntPtr _progman;
        private IntPtr _workerw;
        private IntPtr _unity;
        private IntPtr _origParent;
        private IntPtr _origStyle;
        private IntPtr _origExStyle;
        private RectInt _origRect;
        private RectInt _origClientRect;
        private RectInt _targetRect;
        private IntPtr _targetMonitor;
        private bool _hasCapturedRunInBackground;
        private bool _originalRunInBackground;
        private RectInt _lastKnownTargetRect;
        private bool _hasKnownTargetRect;
        private double _nextDisplayCheck;
        private bool _preserveOriginalWindowStateOnNextAttach;
        private bool _isDetaching;
        private int _detachGeneration;

        // Post-restore bounded repair state (4s window, max 2 WM_SIZE nudges, 0 Screen.SetResolution)
        private IntPtr _pendingRestoreWindow;
        private RectInt _pendingRestoreRect;
        private RectInt _pendingRestoreClientRect;
        private uint _pendingRestoreFlags;
        private double _pendingRestoreUntil;
        private double _nextRestoreRepairAt;
        private int _restoreRepairAttempts;
        private int _pendingRestoreScreenSyncNudges;

        public Win32WallpaperController(
            IDisplayService displayService = null,
            IWin32WallpaperBackend backend = null,
            IWallpaperTrayBackend trayBackend = null,
            IWallpaperInputBackend inputBackend = null,
            bool? isEditorOverride = null,
            Func<double> clockSeconds = null,
            Func<Vector2Int> screenSizeProvider = null,
            IWin32VisibilityBackend visibilityBackend = null,
            Func<int> frameCountProvider = null,
            WallpaperVisibilityPolicy? visibilityPolicy = null)
        {
            _displayService = displayService;
            _backend = backend ?? new Win32WallpaperBackend();
            _trayBackend = trayBackend ?? new WallpaperTrayBackend();
            _inputBackend = inputBackend ?? new WallpaperInputBackend();
            _visibilityBackend = visibilityBackend ?? new NativeWin32VisibilityBackend();
            _visibilityMonitor = new Win32WallpaperVisibilityMonitor(_visibilityBackend);
            _visibilityEvaluator = new WallpaperVisibilityEvaluator(visibilityPolicy ?? WallpaperVisibilityPolicy.CreateDefault());
            _isEditor = isEditorOverride ?? Application.isEditor;
            _clockSeconds = clockSeconds ?? (() => Time.unscaledTimeAsDouble);
            _screenSizeProvider = screenSizeProvider ?? (() => new Vector2Int(Screen.width, Screen.height));
            _frameCountProvider = frameCountProvider ?? (() => Application.isPlaying ? Time.frameCount : -1);

            _visibilityEvaluator.SnapshotChanged += snapshot =>
            {
                try { VisibilityChanged?.Invoke(snapshot); }
                catch (Exception e) { LogError($"VisibilityChanged subscriber threw: {e.Message}"); }
            };
            _visibilityEvaluator.WakeRequested += reason =>
            {
                try { WakeRequested?.Invoke(reason); }
                catch (Exception e) { LogError($"WakeRequested subscriber threw: {e.Message}"); }
            };
        }

        public bool AllowEditorAttachForTests { get; set; }
        public bool IsSupported => !_isEditor || AllowEditorAttachForTests;
        public bool IsAttached => _isAttached;
        public bool IsTransitioning => _isTransitioning;
        public bool IsFallbackMode => _useFallbackMode;
        public int AttachGeneration => _attachGeneration;
        public WallpaperVisibilityPolicy VisibilityPolicy => _visibilityEvaluator.Policy;
        public WallpaperVisibilitySnapshot Visibility => _visibilityEvaluator.Current;
        public bool IsVisibilityMonitoringActive => _visibilityMonitor.IsRunning;
        public bool HasPendingPostRestoreRepair => _pendingRestoreWindow != IntPtr.Zero;
        public int PostRestoreRepairAttempts => _restoreRepairAttempts;
        public int PostRestoreClientSyncNudges => _pendingRestoreScreenSyncNudges;

        public WallpaperInputMode InputMode
        {
            get => _inputBackend.Mode;
            set => _inputBackend.Mode = value;
        }

        public event Action<bool> AttachedChanged;
        public event Action<WallpaperVisibilitySnapshot> VisibilityChanged;
        public event Action<WallpaperVisibilityReason> WakeRequested;

        internal WallpaperVisibilityEvaluator VisibilityEvaluator => _visibilityEvaluator;
        internal Win32WallpaperVisibilityMonitor VisibilityMonitor => _visibilityMonitor;

        public void BeginVisibilityMonitoring()
        {
            _visibilityMonitoringRequested = true;
            if (_isEditor && _visibilityBackend is NativeWin32VisibilityBackend)
                return;

            IntPtr hwnd = _unity != IntPtr.Zero ? _unity : FindUnityWindow();
            if (hwnd != IntPtr.Zero)
                _visibilityMonitor.Start(hwnd);
        }

        public void EndVisibilityMonitoring()
        {
            _visibilityMonitoringRequested = false;
            if (!_isAttached)
                _visibilityMonitor.Stop();

            double now = _clockSeconds();
            _visibilityEvaluator.SetSessionLocked(false, now);
            _visibilityEvaluator.SetAllDisplaysOff(false, now);
            _visibilityEvaluator.SetWindowMinimized(false, now);
            _visibilityEvaluator.RequestImmediateWake(now, WallpaperVisibilityReason.TransitionOrWakePending);
        }

        public void SetVisibilityPolicy(WallpaperVisibilityPolicy policy) =>
            _visibilityEvaluator.SetPolicy(policy, _clockSeconds());

        public void RequestImmediateWake(WallpaperVisibilityReason reason = WallpaperVisibilityReason.TransitionOrWakePending) =>
            _visibilityEvaluator.RequestImmediateWake(_clockSeconds(), reason);

        public bool Attach(WallpaperOptions options = null)
        {
            if (_isAttached) return true;
            if (_isTransitioning) return false;

            ClearPostRestoreRepair();

            if (_isEditor && (!AllowEditorAttachForTests
                || _backend is Win32WallpaperBackend
                || _trayBackend is WallpaperTrayBackend
                || _inputBackend is WallpaperInputBackend))
            {
                LogWarning("[ZeroEngine.Wallpaper] Wallpaper mode is not supported in Editor without injected fakes.");
                return false;
            }

            if (_backend == null || _trayBackend == null || _inputBackend == null)
            {
                LogError("[ZeroEngine.Wallpaper] Wallpaper backend unavailable.");
                return false;
            }

            _activeOptions = (options ?? new WallpaperOptions()).Clone();

            if (_displayService != null && !_preserveOriginalWindowStateOnNextAttach)
            {
                if (!_displayService.TryBeginExclusiveTransition("Wallpaper", out _exclusiveLease, suspendCursorConfinement: true))
                {
                    LogWarning($"[ZeroEngine.Wallpaper] Cannot attach: display exclusive transition active ({_displayService.ExclusiveTransitionOwner}).");
                    return false;
                }
            }

            _isTransitioning = true;
            _visibilityEvaluator.SetTransitioning(true, _clockSeconds());
            bool capturedWindow = false;
            bool inputStarted = false;
            bool trayStarted = false;
            try
            {
                _originalRunInBackground = Application.runInBackground;
                _hasCapturedRunInBackground = true;
                _useFallbackMode = false;

                _progman = _backend.FindWindow("Progman", "Program Manager");
                if (_progman == IntPtr.Zero)
                {
                    LogError("[ZeroEngine.Wallpaper] Progman window not found.");
                    return AbortAttach(false);
                }

                IntPtr spawnRet = _backend.SendMessageTimeout(
                    _progman, WM_SPAWN_WORKERW, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 1000, out _);
                if (spawnRet == IntPtr.Zero)
                    LogWarning("[ZeroEngine.Wallpaper] SendMessageTimeout(WM_SPAWN_WORKERW) failed or timed out; continuing search.");

                if (!_isEditor)
                    Thread.Sleep(100);

                _unity = FindUnityWindow();
                if (_unity == IntPtr.Zero)
                {
                    LogError("[ZeroEngine.Wallpaper] Unity player window not found.");
                    return AbortAttach(false);
                }

                capturedWindow = _preserveOriginalWindowStateOnNextAttach
                    ? HasArea(_origRect) && HasArea(_origClientRect)
                    : CaptureOriginalWindowState();
                if (!capturedWindow)
                    return AbortAttach(false);

                IntPtr monitor = _backend.MonitorFromWindow(_unity, MONITOR_DEFAULTTONEAREST);
                _targetMonitor = monitor;
                if (monitor == IntPtr.Zero || !_backend.TryGetMonitorRect(monitor, out _targetRect) || !HasArea(_targetRect))
                {
                    LogWarning($"[ZeroEngine.Wallpaper] Failed to resolve target monitor rect err={_backend.GetLastError()}");
                    return AbortAttach(true);
                }

                _workerw = FindWorkerWBehindIcons();
                if (_workerw == IntPtr.Zero)
                {
                    LogWarning($"[ZeroEngine.Wallpaper] Covering WorkerW not found; entering fallback mode target={FormatRect(_targetRect)}");
                    return AttachFallback();
                }

                if (!ApplyWindowStyle(WS_CHILD | WS_VISIBLE, 0))
                    return AbortAttach(true);

                _backend.SetParent(_unity, _workerw);
                if (_backend.GetParent(_unity) != _workerw)
                {
                    LogError($"[ZeroEngine.Wallpaper] SetParent(WorkerW) failed err={_backend.GetLastError()}");
                    return AbortAttach(true);
                }

                if (!TryPositionOnTargetMonitor(_workerw))
                    return AbortAttach(true);

                ActivateWindow(_unity, includeMouseActivate: true);

                if (_activeOptions.KeepRunInBackground)
                    Application.runInBackground = true;

                _inputBackend.Mode = _activeOptions.InputMode;
                inputStarted = true;
                _inputBackend.Initialize(_unity, _progman);

                trayStarted = true;
                if (!_trayBackend.Show(_unity, _activeOptions.TrayTooltip, OnTrayLeftClick, OnTrayDoubleClick))
                {
                    LogError("[ZeroEngine.Wallpaper] Tray icon creation failed; rolling back attach.");
                    return AbortAttach(true, inputStarted, trayStarted);
                }

                RememberTargetRect(_targetRect);
                _nextDisplayCheck = _clockSeconds() + 2d;
                _attachGeneration++;
                if (!_isEditor || _visibilityBackend is not NativeWin32VisibilityBackend)
                    _visibilityMonitor.Start(_unity);
                _visibilityEvaluator.SetAttachedState(true, false, _attachGeneration, _clockSeconds());
                SetAttached(true);
                LogInfo($"[ZeroEngine.Wallpaper] Attached (WorkerW) target={FormatRect(_targetRect)}");
                return true;
            }
            catch (Exception exception)
            {
                LogError($"[ZeroEngine.Wallpaper] Attach threw: {exception.Message}");
                return AbortAttach(capturedWindow, inputStarted, trayStarted);
            }
            finally
            {
                _isTransitioning = false;
                _visibilityEvaluator.SetTransitioning(false, _clockSeconds());
            }
        }

        public Task<bool> AttachAsync(WallpaperOptions options = null, CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
                return Task.FromResult(false);
            return Task.FromResult(Attach(options));
        }

        public void Detach() => DetachInternal(activateWindow: true, releaseDisplayLease: true);

        public void Tick()
        {
            int frame = _frameCountProvider != null ? _frameCountProvider() : -1;
            if (frame >= 0 && frame == _lastTickFrame)
                return;
            _lastTickFrame = frame;

            double now = _clockSeconds();
            _visibilityMonitor.Poll(_visibilityEvaluator, now, _isAttached);
            _visibilityEvaluator.Evaluate(now);

            if (!_isAttached)
            {
                ProcessPostRestoreRepair();
                return;
            }

            int detachGen = _detachGeneration;
            _inputBackend.Tick();
            if (detachGen != _detachGeneration || !_isAttached || _isDetaching || _unity == IntPtr.Zero)
                return;

            if (now < _nextDisplayCheck)
                return;
            _nextDisplayCheck = now + 2d;

            if (!CheckDisplayStateLocked())
            {
                LogWarning("[ZeroEngine.Wallpaper] Display/WorkerW state changed; re-attaching wallpaper.");
                _visibilityEvaluator.NotifyTopologyChanged(now);
                bool wasFallback = _useFallbackMode;
                DetachInternal(activateWindow: false, releaseDisplayLease: false);
                if (!AttachPreservingOriginalWindowState())
                {
                    ReleaseExclusiveLease();
                    LogError($"[ZeroEngine.Wallpaper] Re-attach failed after display change (previous={(wasFallback ? "fallback" : "workerw")}).");
                }
            }
        }

        internal static bool ShouldRepairRestoredWindowGeometry(
            RectInt currentWindowRect,
            RectInt targetWindowRect,
            bool hasClientRect,
            RectInt currentClientRect,
            RectInt targetClientRect,
            int tolerancePixels = GeometryTolerancePixels)
        {
            if (Math.Abs(currentWindowRect.xMin - targetWindowRect.xMin) > tolerancePixels
                || Math.Abs(currentWindowRect.yMin - targetWindowRect.yMin) > tolerancePixels
                || Math.Abs(currentWindowRect.width - targetWindowRect.width) > tolerancePixels
                || Math.Abs(currentWindowRect.height - targetWindowRect.height) > tolerancePixels)
                return true;

            if (hasClientRect && HasArea(targetClientRect)
                && (Math.Abs(currentClientRect.width - targetClientRect.width) > tolerancePixels
                    || Math.Abs(currentClientRect.height - targetClientRect.height) > tolerancePixels))
                return true;

            return false;
        }

        internal static bool HasRestoredClientScreenMismatch(
            bool hasClientRect,
            RectInt currentClientRect,
            Vector2Int screenSize,
            int tolerancePixels = GeometryTolerancePixels)
        {
            if (!hasClientRect || !HasArea(currentClientRect) || screenSize.x <= 0 || screenSize.y <= 0)
                return false;

            return Math.Abs(currentClientRect.width - screenSize.x) > tolerancePixels
                || Math.Abs(currentClientRect.height - screenSize.y) > tolerancePixels;
        }

        private void DetachInternal(bool activateWindow, bool releaseDisplayLease)
        {
            if (!_isAttached || _isDetaching) return;

            _isDetaching = true;
            _detachGeneration++;
            double now = _clockSeconds();
            _visibilityEvaluator.SetTransitioning(true, now);
            try
            {
                if (!_visibilityMonitoringRequested)
                    _visibilityMonitor.Stop();
                CleanupAttachHooks(inputStarted: true, trayStarted: true);
                RestoreWindow(activateWindow);
                _attachGeneration++;
                _visibilityEvaluator.SetAttachedState(false, false, _attachGeneration, _clockSeconds());
                SetAttached(false);
                _useFallbackMode = false;
                _targetMonitor = IntPtr.Zero;
                _hasKnownTargetRect = false;
                _nextDisplayCheck = 0d;

                if (releaseDisplayLease)
                {
                    ReleaseExclusiveLease();
                    // Windows restore contract: observe-only notification, strictly 0 Screen.SetResolution calls!
                    _displayService?.NotifyNativeWindowRestored(observeOnly: true);
                }
            }
            finally
            {
                _isDetaching = false;
                _visibilityEvaluator.SetTransitioning(false, _clockSeconds());
            }
        }

        private bool AttachFallback()
        {
            bool inputStarted = false;
            bool trayStarted = false;
            try
            {
                _useFallbackMode = true;
                _workerw = IntPtr.Zero;

                if (_backend.GetParent(_unity) != IntPtr.Zero)
                {
                    _backend.SetParent(_unity, IntPtr.Zero);
                    if (_backend.GetParent(_unity) != IntPtr.Zero)
                        return AbortAttach(true);
                }

                if (!ApplyWindowStyle(WS_POPUP | WS_VISIBLE, WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE))
                    return AbortAttach(true);

                if (!TryPositionOnTargetMonitor(IntPtr.Zero))
                    return AbortAttach(true);

                if (!_backend.SetWindowPos(
                    _unity, HWND_BOTTOM, 0, 0, 0, 0,
                    SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_FRAMECHANGED))
                {
                    LogWarning($"[ZeroEngine.Wallpaper][Fallback] SetWindowPos(HWND_BOTTOM) failed err={_backend.GetLastError()}");
                    return AbortAttach(true);
                }

                if (!PlacementMatches(_targetRect, IntPtr.Zero))
                {
                    LogWarning("[ZeroEngine.Wallpaper][Fallback] Geometry changed after placement.");
                    return AbortAttach(true);
                }

                if (_activeOptions.KeepRunInBackground)
                    Application.runInBackground = true;

                _inputBackend.Mode = _activeOptions.InputMode;
                inputStarted = true;
                _inputBackend.Initialize(_unity, _progman);

                trayStarted = true;
                if (!_trayBackend.Show(_unity, _activeOptions.FallbackTrayTooltip, OnTrayLeftClick, OnTrayDoubleClick))
                {
                    LogError("[ZeroEngine.Wallpaper][Fallback] Tray icon creation failed; rolling back.");
                    return AbortAttach(true, inputStarted, trayStarted);
                }

                RememberTargetRect(_targetRect);
                _nextDisplayCheck = _clockSeconds() + 2d;
                _attachGeneration++;
                if (!_isEditor || _visibilityBackend is not NativeWin32VisibilityBackend)
                    _visibilityMonitor.Start(_unity);
                _visibilityEvaluator.SetAttachedState(true, true, _attachGeneration, _clockSeconds());
                SetAttached(true);
                LogInfo($"[ZeroEngine.Wallpaper] Attached (Fallback) target={FormatRect(_targetRect)}");
                return true;
            }
            catch (Exception exception)
            {
                LogError($"[ZeroEngine.Wallpaper][Fallback] Attach threw: {exception.Message}");
                return AbortAttach(true, inputStarted, trayStarted);
            }
        }

        private void OnTrayLeftClick() => HandleTrayExit("left click");
        private void OnTrayDoubleClick() => HandleTrayExit("double click");

        private void HandleTrayExit(string source)
        {
            RequestImmediateWake(WallpaperVisibilityReason.TransitionOrWakePending);
            Func<bool> handler = _activeOptions?.TrayExitRequestHandler;
            if (handler != null)
            {
                try
                {
                    if (handler())
                        return;
                }
                catch (Exception e)
                {
                    LogError($"[ZeroEngine.Wallpaper] Tray {source} exit callback threw: {e.Message}");
                }
            }
            Detach();
        }

        private bool AttachPreservingOriginalWindowState()
        {
            _preserveOriginalWindowStateOnNextAttach = true;
            try
            {
                return Attach(_activeOptions);
            }
            finally
            {
                _preserveOriginalWindowStateOnNextAttach = false;
            }
        }

        private void RestoreWindow(bool activateWindow)
        {
            try
            {
                if (_unity != IntPtr.Zero && _backend.IsWindow(_unity))
                {
                    _backend.SetParent(_unity, activateWindow ? IntPtr.Zero : _origParent);

                    IntPtr restoreExStyle = GetRestoreExStyle(activateWindow);
                    _backend.SetWindowLong(_unity, GWL_STYLE, _origStyle);
                    _backend.SetWindowLong(_unity, GWL_EXSTYLE, restoreExStyle);

                    var adjustedRect = new RectInt(0, 0, _origClientRect.width, _origClientRect.height);
                    _backend.AdjustWindowRectEx(ref adjustedRect, _origStyle.ToInt32(), false, restoreExStyle.ToInt32());

                    int windowWidth = _origRect.width > 0 ? _origRect.width : adjustedRect.width;
                    int windowHeight = _origRect.height > 0 ? _origRect.height : adjustedRect.height;

                    uint restoreFlags = SWP_FRAMECHANGED | SWP_SHOWWINDOW;
                    if (!activateWindow)
                        restoreFlags |= SWP_NOZORDER | SWP_NOACTIVATE;

                    _backend.SetWindowPos(_unity, IntPtr.Zero, _origRect.xMin, _origRect.yMin, windowWidth, windowHeight, restoreFlags);
                    _backend.ShowWindow(_unity, activateWindow ? SW_RESTORE : SW_SHOW);

                    if (activateWindow)
                        ActivateWindow(_unity, includeMouseActivate: false);

                    _backend.SetWindowPos(_unity, IntPtr.Zero, _origRect.xMin, _origRect.yMin, windowWidth, windowHeight, restoreFlags);

                    bool hasRect = _backend.TryGetWindowRect(_unity, out RectInt restoredRect);
                    bool hasClient = _backend.TryGetClientRect(_unity, out RectInt restoredClient);
                    if (hasRect && ShouldRepairRestoredWindowGeometry(restoredRect, _origRect, hasClient, restoredClient, _origClientRect))
                    {
                        _backend.SetWindowPos(_unity, IntPtr.Zero, _origRect.xMin, _origRect.yMin, windowWidth, windowHeight, restoreFlags);
                    }

                    if (activateWindow)
                        SchedulePostRestoreRepair(_unity, _origRect, _origClientRect, restoreFlags);
                }
            }
            catch (Exception e)
            {
                LogError($"[ZeroEngine.Wallpaper] RestoreWindow threw: {e.Message}");
            }
            finally
            {
                if (_hasCapturedRunInBackground)
                {
                    Application.runInBackground = _originalRunInBackground;
                    _hasCapturedRunInBackground = false;
                }

                _progman = IntPtr.Zero;
                _workerw = IntPtr.Zero;
                _unity = IntPtr.Zero;
                _targetMonitor = IntPtr.Zero;
                _hasKnownTargetRect = false;
            }
        }

        private void SchedulePostRestoreRepair(IntPtr hwnd, RectInt rect, RectInt clientRect, uint flags)
        {
            if (hwnd == IntPtr.Zero || rect.width <= 0 || rect.height <= 0)
                return;

            double now = _clockSeconds();
            _pendingRestoreWindow = hwnd;
            _pendingRestoreRect = rect;
            _pendingRestoreClientRect = clientRect;
            _pendingRestoreFlags = flags;
            _pendingRestoreUntil = now + 4d;
            _nextRestoreRepairAt = now + 0.25d;
            _restoreRepairAttempts = 0;
            _pendingRestoreScreenSyncNudges = 0;
        }

        internal void ProcessPostRestoreRepair()
        {
            if (_pendingRestoreWindow == IntPtr.Zero)
                return;

            double now = _clockSeconds();
            if (now < _nextRestoreRepairAt)
                return;

            if (now > _pendingRestoreUntil)
            {
                ClearPostRestoreRepair();
                return;
            }

            _nextRestoreRepairAt = now + 0.5d;
            _restoreRepairAttempts++;

            if (_isAttached)
            {
                ClearPostRestoreRepair();
                return;
            }

            if (!_backend.IsWindow(_pendingRestoreWindow) || !_backend.TryGetWindowRect(_pendingRestoreWindow, out RectInt currentRect))
            {
                ClearPostRestoreRepair();
                return;
            }

            if ((_backend.GetWindowLong(_pendingRestoreWindow, GWL_STYLE).ToInt64() & WS_CHILD) != 0)
            {
                ClearPostRestoreRepair();
                return;
            }

            bool hasClient = _backend.TryGetClientRect(_pendingRestoreWindow, out RectInt currentClient);
            if (ShouldRepairRestoredWindowGeometry(currentRect, _pendingRestoreRect, hasClient, currentClient, _pendingRestoreClientRect))
            {
                _backend.SetWindowPos(
                    _pendingRestoreWindow,
                    IntPtr.Zero,
                    _pendingRestoreRect.xMin,
                    _pendingRestoreRect.yMin,
                    _pendingRestoreRect.width,
                    _pendingRestoreRect.height,
                    _pendingRestoreFlags);
                return;
            }

            if (!_isEditor
                && _pendingRestoreScreenSyncNudges < MaxPostRestoreScreenSyncNudges
                && HasRestoredClientScreenMismatch(hasClient, currentClient, _screenSizeProvider()))
            {
                _pendingRestoreScreenSyncNudges++;
                _backend.SetWindowPos(
                    _pendingRestoreWindow, IntPtr.Zero, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
                _backend.SendMessage(
                    _pendingRestoreWindow,
                    WM_SIZE,
                    (IntPtr)SIZE_RESTORED,
                    MakeSizeLParam(currentClient.width, currentClient.height));
            }
        }

        private void ClearPostRestoreRepair()
        {
            _pendingRestoreWindow = IntPtr.Zero;
            _pendingRestoreRect = default;
            _pendingRestoreClientRect = default;
            _pendingRestoreFlags = 0;
            _pendingRestoreUntil = 0d;
            _nextRestoreRepairAt = 0d;
            _restoreRepairAttempts = 0;
            _pendingRestoreScreenSyncNudges = 0;
        }

        private bool CheckDisplayStateLocked()
        {
            if (_unity == IntPtr.Zero || !_backend.IsWindow(_unity)) return false;
            if (!_useFallbackMode && (_workerw == IntPtr.Zero || !_backend.IsWindow(_workerw))) return false;
            if (!_useFallbackMode && _backend.GetParent(_unity) != _workerw) return false;
            if (_targetMonitor == IntPtr.Zero || !_backend.TryGetMonitorRect(_targetMonitor, out RectInt rect)) return false;

            if (!_hasKnownTargetRect)
            {
                RememberTargetRect(rect);
                return true;
            }

            if (!RectEquals(rect, _lastKnownTargetRect))
            {
                _lastKnownTargetRect = rect;
                return false;
            }

            return true;
        }

        private bool CaptureOriginalWindowState()
        {
            if (!_backend.TryGetWindowRect(_unity, out RectInt windowRect) || !HasArea(windowRect)
                || !_backend.TryGetClientRect(_unity, out RectInt clientRect) || !HasArea(clientRect))
            {
                LogWarning($"[ZeroEngine.Wallpaper] Unable to capture valid original window bounds err={_backend.GetLastError()}");
                return false;
            }

            _origParent = _backend.GetParent(_unity);
            _origStyle = _backend.GetWindowLong(_unity, GWL_STYLE);
            _origExStyle = _backend.GetWindowLong(_unity, GWL_EXSTYLE);
            _origRect = windowRect;
            _origClientRect = clientRect;
            return true;
        }

        private IntPtr GetRestoreExStyle(bool activateWindow)
        {
            if (!activateWindow)
                return _origExStyle;

            long exStyle = _origExStyle.ToInt64();
            exStyle &= ~(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_LAYERED);
            exStyle |= WS_EX_APPWINDOW;
            return new IntPtr(exStyle);
        }

        private void ActivateWindow(IntPtr hwnd, bool includeMouseActivate)
        {
            uint unityThread = _backend.GetWindowThreadProcessId(hwnd);
            IntPtr foreWindow = _backend.GetForegroundWindow();
            uint foreThread = _backend.GetWindowThreadProcessId(foreWindow);
            bool joined = unityThread != 0 && foreThread != 0 && unityThread != foreThread;
            if (joined) _backend.AttachThreadInput(foreThread, unityThread, true);
            try
            {
                _backend.SetForegroundWindow(hwnd);
                _backend.SetActiveWindow(hwnd);
                _backend.SetFocus(hwnd);
                _backend.SendMessage(hwnd, WM_ACTIVATE, (IntPtr)WA_ACTIVE, IntPtr.Zero);
                if (includeMouseActivate && joined)
                    _backend.SendMessage(hwnd, WM_MOUSEACTIVATE, hwnd, (IntPtr)(MA_ACTIVATE << 16 | 1));
            }
            finally
            {
                if (joined) _backend.AttachThreadInput(foreThread, unityThread, false);
            }
        }

        private IntPtr FindWorkerWBehindIcons()
        {
            IntPtr shellView = _backend.FindWindowEx(_progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (shellView != IntPtr.Zero)
            {
                IntPtr worker = FindCoveringWorkerAfter(_progman, shellView);
                if (worker != IntPtr.Zero) return worker;
                worker = FindCoveringWorkerAfter(IntPtr.Zero, _progman);
                if (worker != IntPtr.Zero) return worker;
            }

            IntPtr result = IntPtr.Zero;
            _backend.EnumWindows((window, _) =>
            {
                if (_backend.GetClassName(window) != "WorkerW") return true;
                if (_backend.FindWindowEx(window, IntPtr.Zero, "SHELLDLL_DefView", null) == IntPtr.Zero)
                    return true;
                result = FindCoveringWorkerAfter(IntPtr.Zero, window);
                return result == IntPtr.Zero;
            }, IntPtr.Zero);
            return result;
        }

        private IntPtr FindCoveringWorkerAfter(IntPtr parent, IntPtr after)
        {
            var visited = new HashSet<IntPtr>();
            while ((after = _backend.FindWindowEx(parent, after, "WorkerW", null)) != IntPtr.Zero)
            {
                if (!visited.Add(after)) break;
                if (_backend.FindWindowEx(after, IntPtr.Zero, "SHELLDLL_DefView", null) == IntPtr.Zero
                    && TryGetWorkerClientBounds(after, out RectInt bounds)
                    && Covers(bounds, _targetRect))
                {
                    return after;
                }
            }
            return IntPtr.Zero;
        }

        private bool TryGetWorkerClientBounds(IntPtr window, out RectInt bounds)
        {
            bounds = default;
            if (window == IntPtr.Zero || !_backend.IsWindow(window) || !_backend.IsWindowVisible(window)
                || _backend.GetClassName(window) != "WorkerW"
                || !_backend.TryGetClientRect(window, out RectInt client) || !HasArea(client))
                return false;

            Vector2Int origin = client.position;
            if (!_backend.ClientToScreen(window, ref origin)) return false;
            bounds = new RectInt(origin, client.size);
            return true;
        }

        private bool ApplyWindowStyle(int style, int exStyle)
        {
            _backend.SetWindowLong(_unity, GWL_STYLE, new IntPtr(style));
            _backend.SetWindowLong(_unity, GWL_EXSTYLE, new IntPtr(exStyle));
            const long styleMask = 0xC0000000L;
            const long exStyleMask = WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT;
            return (_backend.GetWindowLong(_unity, GWL_STYLE).ToInt64() & styleMask) == ((long)style & styleMask)
                && (_backend.GetWindowLong(_unity, GWL_EXSTYLE).ToInt64() & exStyleMask) == (exStyle & exStyleMask);
        }

        private bool TryPositionOnTargetMonitor(IntPtr parent)
        {
            for (int attempt = 0; attempt < PlacementAttempts; attempt++)
            {
                if (!_backend.IsWindow(_unity) || _targetMonitor == IntPtr.Zero
                    || !_backend.TryGetMonitorRect(_targetMonitor, out RectInt target) || !HasArea(target)
                    || _backend.GetParent(_unity) != parent)
                {
                    return false;
                }

                Vector2Int origin = Vector2Int.zero;
                if (parent != IntPtr.Zero)
                {
                    if (!TryGetWorkerClientBounds(parent, out RectInt bounds) || !Covers(bounds, target))
                        return false;
                    origin = bounds.position;
                }

                _targetRect = target;
                if (!_backend.MoveWindow(_unity, target.x - origin.x, target.y - origin.y, target.width, target.height, true))
                    continue;

                _backend.ShowWindow(_unity, SW_SHOW);
                if (PlacementMatches(target, parent))
                    return true;
            }
            return false;
        }

        private bool PlacementMatches(RectInt target, IntPtr parent)
        {
            if (!_backend.IsWindowVisible(_unity) || _backend.GetParent(_unity) != parent
                || !_backend.TryGetWindowRect(_unity, out RectInt actual) || !GeometryMatches(actual, target))
                return false;

            return parent == IntPtr.Zero
                || (TryGetWorkerClientBounds(parent, out RectInt bounds) && Covers(bounds, actual));
        }

        private void CleanupAttachHooks(bool inputStarted, bool trayStarted)
        {
            try { if (trayStarted) _trayBackend.Hide(); } catch (Exception e) { LogWarning($"Tray cleanup failed: {e.Message}"); }
            try { if (inputStarted) _inputBackend.Cleanup(); } catch (Exception e) { LogWarning($"Input cleanup failed: {e.Message}"); }
        }

        private bool AbortAttach(bool restoreWindow, bool inputStarted = false, bool trayStarted = false)
        {
            CleanupAttachHooks(inputStarted, trayStarted);
            SetAttached(false);
            if (restoreWindow)
            {
                RestoreWindow(activateWindow: true);
            }
            else
            {
                if (_hasCapturedRunInBackground)
                    Application.runInBackground = _originalRunInBackground;
                _hasCapturedRunInBackground = false;
                _progman = _workerw = _unity = _targetMonitor = IntPtr.Zero;
                _hasKnownTargetRect = false;
            }

            _useFallbackMode = false;
            _nextDisplayCheck = 0d;
            ReleaseExclusiveLease();
            return false;
        }

        private void ReleaseExclusiveLease()
        {
            IDisposable lease = _exclusiveLease;
            _exclusiveLease = null;
            lease?.Dispose();
        }

        private IntPtr FindUnityWindow()
        {
            try
            {
                using var proc = System.Diagnostics.Process.GetCurrentProcess();
                IntPtr main = proc.MainWindowHandle;
                if (main != IntPtr.Zero && _backend.IsWindow(main) && _backend.IsWindowVisible(main)
                    && _backend.TryGetWindowRect(main, out RectInt rect) && rect.width >= 400 && rect.height >= 300)
                {
                    return main;
                }
            }
            catch
            {
                // Fall back to EnumWindows.
            }

            uint pid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
            IntPtr best = IntPtr.Zero;
            int bestArea = 0;

            _backend.EnumWindows((hwnd, _) =>
            {
                _backend.GetWindowThreadProcessId(hwnd, out uint windowPid);
                if (windowPid != pid || !_backend.IsWindowVisible(hwnd)) return true;
                if ((_backend.GetWindowLong(hwnd, GWL_EXSTYLE).ToInt64() & WS_EX_TOOLWINDOW) != 0) return true;
                if (!_backend.TryGetWindowRect(hwnd, out RectInt rc)) return true;

                int area = rc.width * rc.height;
                if (area >= 400 * 300 && area > bestArea)
                {
                    bestArea = area;
                    best = hwnd;
                }
                return true;
            }, IntPtr.Zero);

            return best;
        }

        private void SetAttached(bool value)
        {
            if (_isAttached == value) return;
            _isAttached = value;
            try { AttachedChanged?.Invoke(value); }
            catch (Exception e) { LogError($"AttachedChanged subscriber threw: {e.Message}"); }
        }

        private void RememberTargetRect(RectInt rect)
        {
            _lastKnownTargetRect = rect;
            _hasKnownTargetRect = true;
        }

        private static bool HasArea(RectInt rect) => rect.width > 0 && rect.height > 0;
        private static bool RectEquals(RectInt a, RectInt b) => a.xMin == b.xMin && a.yMin == b.yMin && a.width == b.width && a.height == b.height;
        private static string FormatRect(RectInt rect) => $"({rect.xMin},{rect.yMin},{rect.width}x{rect.height})";

        private static bool Covers(RectInt outer, RectInt inner) =>
            HasArea(outer) && HasArea(inner)
            && (long)inner.x >= (long)outer.x - GeometryTolerancePixels
            && (long)inner.y >= (long)outer.y - GeometryTolerancePixels
            && (long)inner.x + inner.width <= (long)outer.x + outer.width + GeometryTolerancePixels
            && (long)inner.y + inner.height <= (long)outer.y + outer.height + GeometryTolerancePixels;

        private static bool GeometryMatches(RectInt actual, RectInt target) =>
            HasArea(actual) && HasArea(target)
            && Math.Abs((long)actual.x - target.x) <= GeometryTolerancePixels
            && Math.Abs((long)actual.y - target.y) <= GeometryTolerancePixels
            && Math.Abs((long)actual.width - target.width) <= GeometryTolerancePixels
            && Math.Abs((long)actual.height - target.height) <= GeometryTolerancePixels;

        private void LogInfo(string msg) { if (_activeOptions?.LogInfo != null) _activeOptions.LogInfo(msg); else Debug.Log(msg); }
        private void LogWarning(string msg) { if (_activeOptions?.LogWarning != null) _activeOptions.LogWarning(msg); else Debug.LogWarning(msg); }
        private void LogError(string msg) { if (_activeOptions?.LogError != null) _activeOptions.LogError(msg); else Debug.LogError(msg); }
    }
}
#endif
