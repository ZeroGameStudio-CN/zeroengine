using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using ZeroEngine.Display;
using Debug = UnityEngine.Debug;

namespace ZeroEngine.PlayerSettings
{
    public readonly struct DisplayState
    {
        public DisplayState(
            FullScreenMode windowMode,
            int width,
            int height,
            int refreshRate,
            int vSyncCount,
            int frameRateLimit,
            string qualityName)
            : this(windowMode, width, height, refreshRate, vSyncCount, frameRateLimit, qualityName, false, false)
        {
        }

        public DisplayState(
            FullScreenMode windowMode,
            int width,
            int height,
            int refreshRate,
            int vSyncCount,
            int frameRateLimit,
            string qualityName,
            bool confineCursor,
            bool hasConfineCursor = true)
        {
            WindowMode = windowMode;
            Width = width;
            Height = height;
            RefreshRate = refreshRate;
            VSyncCount = vSyncCount;
            FrameRateLimit = frameRateLimit;
            QualityName = qualityName;
            ConfineCursor = confineCursor;
            HasConfineCursor = hasConfineCursor;
        }

        public FullScreenMode WindowMode { get; }
        public int Width { get; }
        public int Height { get; }
        public int RefreshRate { get; }
        public int VSyncCount { get; }
        public int FrameRateLimit { get; }
        public string QualityName { get; }
        public bool ConfineCursor { get; }
        public bool HasConfineCursor { get; }
    }

    public interface IDisplaySettingsDriver
    {
        DisplayState Capture();
        SettingApplyResult Apply(DisplayState state);
    }

    /// <summary>
    /// Display driver backed by ZeroEngine.Display.IDisplayService.
    /// Avoids redundant Screen.SetResolution calls, applies work-area clamping and DPI guards,
    /// and respects multi-platform capabilities.
    /// </summary>
    public sealed class UnityDisplaySettingsDriver : IDisplaySettingsDriver
    {
        private readonly IDisplayService _displayService;

        public UnityDisplaySettingsDriver()
            : this(null)
        {
        }

        public UnityDisplaySettingsDriver(IDisplayService displayService)
        {
            _displayService = displayService ?? new DisplayService();
        }

        public IDisplayService DisplayService => _displayService;

        public DisplayState Capture()
        {
            DisplayRequest req = _displayService.CaptureCurrent();
            int hz = req.PreferredRefreshRateHz > 0
                ? req.PreferredRefreshRateHz
                : Mathf.RoundToInt((float)RefreshRateEquality.ToHertz(req.RefreshRate));
            return new DisplayState(
                req.FullScreenMode,
                req.Width,
                req.Height,
                hz,
                req.VSyncCount,
                req.FrameRateLimit,
                req.QualityName ?? string.Empty,
                req.ConfineCursor,
                hasConfineCursor: true);
        }

        public SettingApplyResult Apply(DisplayState state)
        {
            var request = new DisplayRequest(
                state.WindowMode,
                state.Width,
                state.Height,
                refreshRate: default,
                preferredRefreshRateHz: state.RefreshRate,
                vSyncCount: state.VSyncCount,
                frameRateLimit: state.FrameRateLimit,
                qualityName: state.QualityName,
                confineCursor: state.HasConfineCursor ? state.ConfineCursor : (bool?)null);

            DisplayApplyResult result = _displayService.Apply(request, DisplayTransitionSource.UserRequest);
            return result.Success
                ? SettingApplyResult.Applied()
                : SettingApplyResult.Failed(result.Error);
        }
    }

    public sealed class DisplaySettingsApplier : ISettingApplier
    {
        private static readonly SettingId[] BaseIds =
        {
            StandardSettingIds.WindowMode, StandardSettingIds.Width, StandardSettingIds.Height,
            StandardSettingIds.RefreshRate, StandardSettingIds.VSyncCount,
            StandardSettingIds.FrameRateLimit, StandardSettingIds.Quality,
            StandardSettingIds.ConfineCursor
        };

        private readonly IDisplaySettingsDriver _driver;
        private readonly IDisplayService _displayService;

        public DisplaySettingsApplier(IDisplaySettingsDriver driver = null)
        {
            _driver = driver ?? new UnityDisplaySettingsDriver();
            if (_driver is UnityDisplaySettingsDriver unityDriver)
                _displayService = unityDriver.DisplayService;
        }

        public DisplaySettingsApplier(IDisplayService displayService)
        {
            _displayService = displayService ?? throw new ArgumentNullException(nameof(displayService));
            _driver = new UnityDisplaySettingsDriver(displayService);
        }

        public IReadOnlyCollection<SettingId> SettingIds => BaseIds;
        public IDisplayService DisplayService => _displayService;
        public DisplayState Capture() => _driver.Capture();
        public SettingApplyResult Restore(DisplayState state) => _driver.Apply(state);

        public Task<SettingApplyResult> ApplyAsync(SettingsSnapshot snapshot, CancellationToken cancellationToken)
        {
            if (!Enum.TryParse(snapshot[StandardSettingIds.WindowMode].AsString(), out FullScreenMode mode))
            {
                return Task.FromResult(SettingApplyResult.Failed("window-mode-invalid"));
            }

            bool hasConfine = snapshot.TryGet(StandardSettingIds.ConfineCursor, out SettingValue confineVal);
            var state = new DisplayState(
                mode,
                snapshot[StandardSettingIds.Width].AsInt(),
                snapshot[StandardSettingIds.Height].AsInt(),
                snapshot[StandardSettingIds.RefreshRate].AsInt(),
                snapshot[StandardSettingIds.VSyncCount].AsInt(),
                snapshot[StandardSettingIds.FrameRateLimit].AsInt(),
                snapshot[StandardSettingIds.Quality].AsString(),
                hasConfine && confineVal.AsBool(),
                hasConfineCursor: hasConfine);

            return Task.FromResult(_driver.Apply(state));
        }
    }

    /// <summary>
    /// Sole display-change confirmation driver.
    /// Uses a monotonic clock immune to Time.timeScale and system wall-clock jumps,
    /// propagates Restore failure results, re-checks timeouts on focus regain, and coordinates
    /// mutual exclusion with IDisplayService when available.
    /// </summary>
    public sealed class DisplayPreviewConfirmation : IDisposable
    {
        private readonly DisplaySettingsApplier _applier;
        private readonly Func<double> _monotonicClock;
        private DisplayState _previous;
        private double _monotonicDeadline;
        private DateTimeOffset _startWallClock;
        private IDisposable _exclusiveLease;

        public DisplayPreviewConfirmation(
            DisplaySettingsApplier applier,
            TimeSpan? timeout = null,
            Func<double> monotonicClock = null)
        {
            _applier = applier ?? throw new ArgumentNullException(nameof(applier));
            Timeout = timeout ?? TimeSpan.FromSeconds(15);
            _monotonicClock = monotonicClock ?? (() => (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency);
            LastRestoreResult = SettingApplyResult.Applied();
        }

        public TimeSpan Timeout { get; }
        public bool IsPending { get; private set; }
        public DateTimeOffset Deadline { get; private set; }
        public SettingApplyResult LastRestoreResult { get; private set; }

        public double RemainingSeconds =>
            IsPending ? Math.Max(0d, _monotonicDeadline - _monotonicClock()) : 0d;

        public void Begin() => Begin(DateTimeOffset.UtcNow);

        public void Begin(DateTimeOffset now)
        {
            if (!IsPending)
            {
                _previous = _applier.Capture();
                TryAcquireExclusiveLease();
            }

            IsPending = true;
            _startWallClock = now;
            Deadline = now + Timeout;
            _monotonicDeadline = _monotonicClock() + Timeout.TotalSeconds;
            LastRestoreResult = SettingApplyResult.Applied();
        }

        public void Confirm()
        {
            IsPending = false;
            ReleaseExclusiveLease();
        }

        public bool Update() => TryUpdate(out _);

        public bool TryUpdate(out SettingApplyResult restoreResult)
        {
            restoreResult = SettingApplyResult.Applied();
            if (!IsPending || _monotonicClock() < _monotonicDeadline)
                return false;

            restoreResult = RestoreAndClear();
            return true;
        }

        public bool Update(DateTimeOffset now)
        {
            if (!IsPending)
                return false;

            // Immune to system clock jumping backward: if wall-clock moved backwards, rely on monotonic deadline.
            bool monotonicExpired = _monotonicClock() >= _monotonicDeadline;
            bool wallExpired = now >= _startWallClock && now >= Deadline;
            if (!monotonicExpired && !wallExpired)
                return false;

            RestoreAndClear();
            return true;
        }

        public bool OnApplicationFocus(bool focused)
        {
            if (!focused || !IsPending)
                return false;

            return Update();
        }

        public void Cancel() => CancelWithResult();

        public SettingApplyResult CancelWithResult()
        {
            if (!IsPending)
                return SettingApplyResult.Applied();

            return RestoreAndClear();
        }

        public void Dispose()
        {
            if (IsPending)
                CancelWithResult();
            else
                ReleaseExclusiveLease();
        }

        private SettingApplyResult RestoreAndClear()
        {
            SettingApplyResult result = _applier.Restore(_previous);
            LastRestoreResult = result;
            if (!result.Success)
            {
                Debug.LogError($"[DisplayPreviewConfirmation] Failed to restore previous display state: {result.Error}");
            }

            IsPending = false;
            ReleaseExclusiveLease();
            return result;
        }

        private void TryAcquireExclusiveLease()
        {
            IDisplayService service = _applier.DisplayService;
            if (service != null && _exclusiveLease == null)
                service.TryBeginExclusiveTransition("DisplayPreview", out _exclusiveLease);
        }

        private void ReleaseExclusiveLease()
        {
            IDisposable lease = _exclusiveLease;
            _exclusiveLease = null;
            lease?.Dispose();
        }
    }
}
