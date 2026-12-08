using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Display
{
    public sealed class DisplayService : IDisplayService
    {
        private readonly IPlatformDisplayBackend _backend;
        private readonly DisplayPolicy _policy;
        private readonly DisplayCapabilities _capabilities;
        private readonly CursorConfinementService _cursorConfinement;
        private readonly bool _allowAlternateAspect;

        private bool _hasCommittedDisplay;
        private DisplayRequest _requested;
        private DisplayEffectiveState _effective;
        private DisplayObservedMetrics _observed;

        private bool _hasPendingTransition;
        private double _pendingDeadlineSeconds;
        private bool _startupRepairAttempted;

        private ExclusiveTransitionLease _activeExclusiveLease;

        public DisplayService(
            DisplayPolicy policy = null,
            IPlatformDisplayBackend backend = null,
            IHandheldPlatformDetector handheldDetector = null)
        {
            _policy = (policy ?? DisplayPolicy.CreateDefault()).Clone();
            _backend = backend ?? new UnityPlatformDisplayBackend(_policy);
            bool isHandheld = (handheldDetector ?? new DefaultHandheldPlatformDetector()).IsHandheld;
            _capabilities = DisplayMath.BuildCapabilities(_backend.PlatformFamily, _policy, isHandheld);
            _allowAlternateAspect = _policy.AllowsAlternateAspect(_backend.PlatformFamily, _capabilities.IsHandheld);
            _cursorConfinement = new CursorConfinementService(
                _capabilities.SupportsCursorConfinement && !_backend.IsEditor,
                () => _backend.CursorLockState,
                mode => _backend.CursorLockState = mode,
                initialFocused: _backend.IsFocused);
            _cursorConfinement.SetEnabled(_policy.defaultConfineCursor);

            _observed = CaptureObservedMetrics();
            _requested = CaptureCurrentFromBackend();
            _effective = BuildInitialEffectiveState(_requested);
        }

        public DisplayPolicy Policy => _policy;
        public DisplayCapabilities Capabilities => _capabilities;
        public DisplayRequest Requested => _requested;
        public DisplayEffectiveState Effective => _effective;
        public DisplayObservedMetrics Observed => _observed;
        public bool HasPendingTransition => _hasPendingTransition;
        public bool IsExclusiveTransitionActive => _activeExclusiveLease != null && !_activeExclusiveLease.IsDisposed;
        public string ExclusiveTransitionOwner => IsExclusiveTransitionActive ? _activeExclusiveLease.Owner : null;
        public bool AllowAlternateAspect => _allowAlternateAspect;

        public event Action<DisplayStateChangedEvent> StateChanged;

        public DisplayRequest CaptureCurrent()
        {
            _observed = CaptureObservedMetrics();
            if (_hasCommittedDisplay)
                return _requested;

            return CaptureCurrentFromBackend();
        }

        public DisplayApplyResult Apply(
            DisplayRequest request,
            DisplayTransitionSource source = DisplayTransitionSource.UserRequest)
        {
            return ApplyInternal(request, source, forceResolutionApply: false);
        }

        public DisplayApplyResult ApplyFrameRateAndVSync(
            int vSyncCount,
            int frameRateLimit,
            DisplayTransitionSource source = DisplayTransitionSource.UserRequest)
        {
            DisplayRequest next = (_hasCommittedDisplay ? _requested : CaptureCurrentFromBackend())
                .WithFramePolicy(vSyncCount, frameRateLimit);
            return ApplyInternal(next, source, forceResolutionApply: false);
        }

        public DisplayApplyResult ApplyQuality(
            string qualityName,
            DisplayTransitionSource source = DisplayTransitionSource.UserRequest)
        {
            DisplayRequest next = (_hasCommittedDisplay ? _requested : CaptureCurrentFromBackend())
                .WithQuality(qualityName);
            return ApplyInternal(next, source, forceResolutionApply: false);
        }

        public void SetCursorConfinement(bool enabled)
        {
            _cursorConfinement.SetEnabled(enabled);
            _requested = _requested.WithConfineCursor(enabled);
            _effective = new DisplayEffectiveState(
                _effective.FullScreenMode,
                _effective.PreferredWidth,
                _effective.PreferredHeight,
                _effective.EffectiveWidth,
                _effective.EffectiveHeight,
                _effective.RefreshRate,
                _effective.VSyncCount,
                _effective.PreferredFrameRateLimit,
                _effective.EffectiveFrameRateLimit,
                _effective.QualityName,
                _cursorConfinement.IsEnabled,
                _hasPendingTransition);
        }

        public void NotifyApplicationFocus(bool focused)
        {
            _cursorConfinement.OnApplicationFocus(focused);
            if (focused)
                PollExternalWindowChanges();
        }

        public void NotifyApplicationQuit()
        {
            _cursorConfinement.OnApplicationQuit();
            if (_backend is UnityPlatformDisplayBackend unityBackend)
                unityBackend.RevertAndroidResolutionPrefIfOwned();
        }

        public bool PollExternalWindowChanges()
        {
            _observed = CaptureObservedMetrics();
            if (!_capabilities.IsDesktop)
                return false;

            FullScreenMode observedMode = DisplayMath.NormalizeFullScreenMode(
                _observed.ObservedMode, _capabilities, _policy);

            if (_hasPendingTransition)
            {
                bool modeMatches = observedMode == _effective.FullScreenMode;
                bool sizeMatches = _observed.RenderWidth <= 0 || _observed.RenderHeight <= 0
                    || (Math.Abs(_observed.RenderWidth - _effective.EffectiveWidth) <= _policy.windowGeometryTolerancePixels
                        && Math.Abs(_observed.RenderHeight - _effective.EffectiveHeight) <= _policy.windowGeometryTolerancePixels);
                bool timedOut = _backend.MonotonicSeconds >= _pendingDeadlineSeconds;

                if ((modeMatches && sizeMatches) || timedOut)
                {
                    _hasPendingTransition = false;
                    UpdatePendingFlagOnEffective(false);
                }
                else
                {
                    // Suppress false Alt+Enter detection while our own SetResolution is still settling.
                    return false;
                }
            }

            if (IsExclusiveTransitionActive || !_hasCommittedDisplay)
                return false;

            if (observedMode == _effective.FullScreenMode)
                return false;

            int nextEffW = _observed.RenderWidth > 0 ? _observed.RenderWidth : _effective.EffectiveWidth;
            int nextEffH = _observed.RenderHeight > 0 ? _observed.RenderHeight : _effective.EffectiveHeight;

            _requested = _requested.WithFullScreenMode(observedMode);
            _effective = new DisplayEffectiveState(
                observedMode,
                _effective.PreferredWidth,
                _effective.PreferredHeight,
                nextEffW,
                nextEffH,
                _observed.RefreshRate,
                _effective.VSyncCount,
                _effective.PreferredFrameRateLimit,
                _effective.EffectiveFrameRateLimit,
                _effective.QualityName,
                _effective.ConfineCursor,
                isPendingTransition: false);

            DisplayDiagnostics.LogEvent(
                _policy.emitDiagnosticLogs,
                "ExternalWindowChange",
                DisplayTransitionSource.ExternalWindowChange,
                _effective,
                _observed);
            RaiseStateChanged(DisplayTransitionSource.ExternalWindowChange, wasExternalChange: true);
            return true;
        }

        public bool TryBeginExclusiveTransition(
            string owner,
            out IDisposable lease,
            bool suspendCursorConfinement = false)
        {
            if (string.IsNullOrWhiteSpace(owner))
                owner = "ExclusiveOwner";

            if (IsExclusiveTransitionActive)
            {
                lease = null;
                return false;
            }

            var created = new ExclusiveTransitionLease(this, owner, suspendCursorConfinement);
            _activeExclusiveLease = created;
            if (suspendCursorConfinement)
                _cursorConfinement.SetWallpaperSuspended(true);

            lease = created;
            return true;
        }

        public IDisposable BeginExclusiveTransition(string owner, bool suspendCursorConfinement = false)
        {
            if (!TryBeginExclusiveTransition(owner, out IDisposable lease, suspendCursorConfinement))
            {
                throw new InvalidOperationException(
                    $"Display exclusive transition is already held by '{ExclusiveTransitionOwner}'.");
            }
            return lease;
        }

        public void NotifyNativeWindowRestored(bool observeOnly = true)
        {
            _hasPendingTransition = false;
            _observed = CaptureObservedMetrics();
            UpdatePendingFlagOnEffective(false);

            DisplayDiagnostics.LogEvent(
                _policy.emitDiagnosticLogs,
                observeOnly ? "WallpaperRestoreObserveOnly" : "WallpaperRestoreNotified",
                DisplayTransitionSource.WallpaperRestore,
                _effective,
                _observed);
            RaiseStateChanged(DisplayTransitionSource.WallpaperRestore, wasExternalChange: false);
        }

        public DisplayApplyResult ReapplyDisplayAfterWallpaper()
        {
            DisplayRequest target = _hasCommittedDisplay ? _requested : CaptureCurrentFromBackend();
            return ApplyInternal(target, DisplayTransitionSource.WallpaperRestore, forceResolutionApply: true);
        }

        public DisplayApplyResult TryStartupWindowRepair()
        {
            if (_startupRepairAttempted)
            {
                return DisplayApplyResult.Applied(
                    _effective, resolutionSetCount: 0, qualityChanged: false, wasNoOp: true, DisplayTransitionSource.StartupRepair);
            }

            if (IsExclusiveTransitionActive || !_policy.enableStartupWindowSyncOnWindows || _backend.PlatformFamily != DisplayPlatformFamily.Windows)
            {
                return DisplayApplyResult.Applied(
                    _effective, resolutionSetCount: 0, qualityChanged: false, wasNoOp: true, DisplayTransitionSource.StartupRepair);
            }

            _observed = CaptureObservedMetrics();
            if (_observed.ObservedMode != FullScreenMode.Windowed || !_observed.HasNativeWindowMetrics)
            {
                return DisplayApplyResult.Applied(
                    _effective, resolutionSetCount: 0, qualityChanged: false, wasNoOp: true, DisplayTransitionSource.StartupRepair);
            }

            int tol = _policy.windowGeometryTolerancePixels;
            bool clientMismatch = DisplayMath.HasWindowedClientMismatch(
                _observed.ClientRect, new Vector2Int(_observed.RenderWidth, _observed.RenderHeight), tol);
            bool outsideWorkArea = DisplayMath.IsWindowOutsideWorkArea(
                _observed.WindowRect, _observed.WorkArea, tol);

            if (!clientMismatch && !outsideWorkArea)
            {
                DisplayDiagnostics.LogEvent(
                    _policy.emitDiagnosticLogs,
                    "StartupSettledOk",
                    DisplayTransitionSource.StartupRepair,
                    _effective,
                    _observed);
                return DisplayApplyResult.Applied(
                    _effective, resolutionSetCount: 0, qualityChanged: false, wasNoOp: true, DisplayTransitionSource.StartupRepair);
            }

            _startupRepairAttempted = true;
            DisplayRequest baseRequest = (_hasCommittedDisplay ? _requested : CaptureCurrentFromBackend())
                .WithFullScreenMode(FullScreenMode.Windowed);

            DisplayDiagnostics.LogEvent(
                _policy.emitDiagnosticLogs,
                $"StartupRepairTriggered(clientMismatch={clientMismatch},outsideWorkArea={outsideWorkArea})",
                DisplayTransitionSource.StartupRepair,
                _effective,
                _observed,
                warning: true);

            DisplayApplyResult result = ApplyInternal(baseRequest, DisplayTransitionSource.StartupRepair, forceResolutionApply: true);
            if (outsideWorkArea && _observed.WorkArea.width > 0 && _observed.WorkArea.height > 0)
            {
                Vector2Int clampedPos = DisplayMath.ComputeWorkAreaClampPosition(_observed.WindowRect, _observed.WorkArea);
                _backend.TryMoveWindowToPosition(clampedPos);
            }

            _observed = CaptureObservedMetrics();
            DisplayDiagnostics.LogEvent(
                _policy.emitDiagnosticLogs,
                "StartupRepairCompleted",
                DisplayTransitionSource.StartupRepair,
                _effective,
                _observed);
            return result;
        }

        public IReadOnlyList<Resolution> GetSupportedResolutions(FullScreenMode? targetMode = null)
        {
            FullScreenMode mode = targetMode ?? _effective.FullScreenMode;
            WindowedWorkAreaBounds workArea = default;
            if (mode == FullScreenMode.Windowed && _capabilities.SupportsWindowedWorkArea)
                _backend.TryGetWindowedWorkArea(out workArea);

            return DisplayMath.FilterSupportedResolutions(
                _backend.SupportedResolutions,
                mode,
                workArea,
                _policy,
                _allowAlternateAspect);
        }

        private DisplayApplyResult ApplyInternal(
            DisplayRequest request,
            DisplayTransitionSource source,
            bool forceResolutionApply)
        {
            try
            {
                Resolution[] supportedModes = _backend.SupportedResolutions;
                FullScreenMode normalizedMode = DisplayMath.NormalizeFullScreenMode(request.FullScreenMode, _capabilities, _policy);
                Resolution preferredRes = DisplayMath.NormalizeResolution(
                    request.Width, request.Height, request.RefreshRate, supportedModes, _policy, _allowAlternateAspect);

                Resolution effectiveRes = preferredRes;
                if (normalizedMode == FullScreenMode.Windowed && _capabilities.SupportsWindowedWorkArea)
                {
                    if (_backend.TryGetWindowedWorkArea(out WindowedWorkAreaBounds workArea) && workArea.IsTrusted)
                    {
                        effectiveRes = DisplayMath.ResolveWindowedResolution(
                            preferredRes.width,
                            preferredRes.height,
                            preferredRes.refreshRateRatio,
                            workArea,
                            supportedModes,
                            _policy,
                            _allowAlternateAspect);
                    }
                }

                RefreshRate effectiveRefresh = DisplayMath.ResolveRefreshRate(
                    effectiveRes.width,
                    effectiveRes.height,
                    request.RefreshRate,
                    request.PreferredRefreshRateHz,
                    normalizedMode,
                    request.VSyncCount,
                    request.FrameRateLimit,
                    supportedModes,
                    _backend.CurrentResolution.refreshRateRatio);

                bool qualityChanged = false;
                string effectiveQuality = GetCurrentQualityName();
                if (request.HasQuality)
                {
                    string[] names = _backend.QualityNames;
                    int targetQualityIndex = Array.IndexOf(names, request.QualityName);
                    if (targetQualityIndex >= 0)
                    {
                        effectiveQuality = names[targetQualityIndex];
                        if (targetQualityIndex != _backend.QualityLevel)
                        {
                            _backend.SetQualityLevel(targetQualityIndex, true);
                            qualityChanged = true;
                        }
                    }
                }

                int effectiveVSync = _capabilities.SupportsVSyncToggle ? Mathf.Clamp(request.VSyncCount, 0, 4) : 0;
                double displayRefreshHz = RefreshRateEquality.ToHertz(effectiveRefresh);
                if (displayRefreshHz <= 0d)
                    displayRefreshHz = RefreshRateEquality.ToHertz(_backend.CurrentResolution.refreshRateRatio);

                int effectiveFps = DisplayMath.ResolveEffectiveFrameRate(
                    _backend.PlatformFamily,
                    effectiveVSync,
                    request.FrameRateLimit,
                    displayRefreshHz,
                    _policy);

                // Always enforce final frame policy AFTER any QualitySettings.SetQualityLevel change.
                if (_capabilities.SupportsVSyncToggle)
                    _backend.VSyncCount = effectiveVSync;
                _backend.TargetFrameRate = effectiveFps;

                if (request.HasConfineCursor)
                    _cursorConfinement.SetEnabled(request.ConfineCursor);

                int resolutionSetCount = 0;
                bool canChangeResolution = _capabilities.SupportsResolutionSwitching && _backend.CanApplyScreenResolution;
                bool needSetResolution = canChangeResolution && (
                    forceResolutionApply ||
                    DisplayMath.ShouldCallSetResolution(
                        _hasCommittedDisplay,
                        _effective.EffectiveWidth,
                        _effective.EffectiveHeight,
                        _effective.FullScreenMode,
                        _effective.RefreshRate,
                        effectiveRes.width,
                        effectiveRes.height,
                        normalizedMode,
                        effectiveRefresh));

                if (needSetResolution)
                {
                    _backend.SetResolution(effectiveRes.width, effectiveRes.height, normalizedMode, effectiveRefresh);
                    resolutionSetCount = 1;
                    _hasPendingTransition = true;
                    _pendingDeadlineSeconds = _backend.MonotonicSeconds + _policy.pendingTransitionTimeoutSeconds;
                }

                bool changedAnything = !_hasCommittedDisplay
                    || resolutionSetCount > 0
                    || qualityChanged
                    || _effective.VSyncCount != effectiveVSync
                    || _effective.EffectiveFrameRateLimit != effectiveFps
                    || _effective.PreferredFrameRateLimit != request.FrameRateLimit
                    || _effective.PreferredWidth != preferredRes.width
                    || _effective.PreferredHeight != preferredRes.height
                    || _effective.ConfineCursor != _cursorConfinement.IsEnabled;

                _hasCommittedDisplay = true;
                _requested = new DisplayRequest(
                    normalizedMode,
                    preferredRes.width,
                    preferredRes.height,
                    request.RefreshRate,
                    request.PreferredRefreshRateHz,
                    effectiveVSync,
                    request.FrameRateLimit,
                    effectiveQuality,
                    _cursorConfinement.IsEnabled);

                _effective = new DisplayEffectiveState(
                    normalizedMode,
                    preferredRes.width,
                    preferredRes.height,
                    effectiveRes.width,
                    effectiveRes.height,
                    effectiveRefresh,
                    effectiveVSync,
                    request.FrameRateLimit,
                    effectiveFps,
                    effectiveQuality,
                    _cursorConfinement.IsEnabled,
                    _hasPendingTransition);

                _observed = CaptureObservedMetrics();

                if (changedAnything)
                {
                    DisplayDiagnostics.LogEvent(
                        _policy.emitDiagnosticLogs,
                        "Apply",
                        source,
                        _effective,
                        _observed);
                    RaiseStateChanged(source, wasExternalChange: false);
                }

                return DisplayApplyResult.Applied(
                    _effective,
                    resolutionSetCount,
                    qualityChanged,
                    wasNoOp: !changedAnything,
                    source);
            }
            catch (Exception exception)
            {
                return DisplayApplyResult.Failed(exception.GetType().Name, _effective, source);
            }
        }

        private void ReleaseExclusiveLease(ExclusiveTransitionLease lease)
        {
            if (!ReferenceEquals(_activeExclusiveLease, lease))
                return;

            _activeExclusiveLease = null;
            if (lease.SuspendedCursorConfinement)
                _cursorConfinement.SetWallpaperSuspended(false);
        }

        private DisplayObservedMetrics CaptureObservedMetrics()
        {
            if (_backend.TryInspectNativeWindow(out DisplayObservedMetrics nativeMetrics))
                return nativeMetrics;

            return new DisplayObservedMetrics(
                _backend.ScreenFullScreenMode,
                _backend.ScreenWidth,
                _backend.ScreenHeight,
                _backend.CurrentResolution.refreshRateRatio,
                hasNativeWindowMetrics: false);
        }

        private DisplayRequest CaptureCurrentFromBackend()
        {
            Resolution current = _backend.CurrentResolution;
            int width = _backend.ScreenWidth > 0 ? _backend.ScreenWidth : current.width;
            int height = _backend.ScreenHeight > 0 ? _backend.ScreenHeight : current.height;
            int hz = Mathf.RoundToInt((float)RefreshRateEquality.ToHertz(current.refreshRateRatio));
            FullScreenMode mode = DisplayMath.NormalizeFullScreenMode(_backend.ScreenFullScreenMode, _capabilities, _policy);
            return new DisplayRequest(
                mode,
                width > 0 ? width : _policy.defaultFallbackWidth,
                height > 0 ? height : _policy.defaultFallbackHeight,
                current.refreshRateRatio,
                hz,
                _backend.VSyncCount,
                _backend.TargetFrameRate,
                GetCurrentQualityName(),
                _cursorConfinement.IsEnabled);
        }

        private DisplayEffectiveState BuildInitialEffectiveState(DisplayRequest req)
        {
            return new DisplayEffectiveState(
                req.FullScreenMode,
                req.Width,
                req.Height,
                req.Width,
                req.Height,
                req.RefreshRate,
                req.VSyncCount,
                req.FrameRateLimit,
                req.FrameRateLimit,
                req.QualityName,
                req.ConfineCursor,
                isPendingTransition: false);
        }

        private string GetCurrentQualityName()
        {
            string[] names = _backend.QualityNames;
            int level = _backend.QualityLevel;
            if (names != null && level >= 0 && level < names.Length)
                return names[level];
            return string.Empty;
        }

        private void UpdatePendingFlagOnEffective(bool pending)
        {
            _effective = new DisplayEffectiveState(
                _effective.FullScreenMode,
                _effective.PreferredWidth,
                _effective.PreferredHeight,
                _effective.EffectiveWidth,
                _effective.EffectiveHeight,
                _effective.RefreshRate,
                _effective.VSyncCount,
                _effective.PreferredFrameRateLimit,
                _effective.EffectiveFrameRateLimit,
                _effective.QualityName,
                _effective.ConfineCursor,
                pending);
        }

        private void RaiseStateChanged(DisplayTransitionSource source, bool wasExternalChange)
        {
            StateChanged?.Invoke(new DisplayStateChangedEvent(source, _effective, _observed, wasExternalChange));
        }

        private sealed class ExclusiveTransitionLease : IDisposable
        {
            private readonly DisplayService _ownerService;

            public ExclusiveTransitionLease(DisplayService ownerService, string owner, bool suspendedCursorConfinement)
            {
                _ownerService = ownerService;
                Owner = owner;
                SuspendedCursorConfinement = suspendedCursorConfinement;
            }

            public string Owner { get; }
            public bool SuspendedCursorConfinement { get; }
            public bool IsDisposed { get; private set; }

            public void Dispose()
            {
                if (IsDisposed) return;
                IsDisposed = true;
                _ownerService.ReleaseExclusiveLease(this);
            }
        }
    }
}
