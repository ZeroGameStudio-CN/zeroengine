using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.Wallpaper
{
    public readonly struct WallpaperFramePacingConfig
    {
        public WallpaperFramePacingConfig(
            int visibleTargetFrameRate = 30,
            float occludedTargetFrameRate = 1.0f,
            int invisibleLoopFrameRate = 30,
            int invisibleRenderFrameInterval = 30,
            bool forceVSyncOff = true,
            bool keepRunInBackground = true,
            bool useLowCpuSleepWhenThrottled = false,
            int invisibleWakePollMs = 50,
            int occludedWakePollMs = 50)
        {
            VisibleTargetFrameRate = visibleTargetFrameRate < 1 ? 30 : visibleTargetFrameRate;
            OccludedTargetFrameRate = occludedTargetFrameRate < 0.25f ? 0.25f : occludedTargetFrameRate;
            InvisibleLoopFrameRate = invisibleLoopFrameRate < 5 ? 30 : invisibleLoopFrameRate;
            InvisibleRenderFrameInterval = invisibleRenderFrameInterval < 2 ? 30 : invisibleRenderFrameInterval;
            ForceVSyncOff = forceVSyncOff;
            KeepRunInBackground = keepRunInBackground;
            UseLowCpuSleepWhenThrottled = useLowCpuSleepWhenThrottled;
            InvisibleWakePollMs = Math.Clamp(invisibleWakePollMs, 10, 200);
            OccludedWakePollMs = Math.Clamp(occludedWakePollMs, 10, 200);
        }

        public int VisibleTargetFrameRate { get; }
        public float OccludedTargetFrameRate { get; }
        public int InvisibleLoopFrameRate { get; }
        public int InvisibleRenderFrameInterval { get; }
        public bool ForceVSyncOff { get; }
        public bool KeepRunInBackground { get; }
        public bool UseLowCpuSleepWhenThrottled { get; }
        public int InvisibleWakePollMs { get; }
        public int OccludedWakePollMs { get; }

        public static WallpaperFramePacingConfig CreateDefault() => new(
            visibleTargetFrameRate: 30,
            occludedTargetFrameRate: 1.0f,
            invisibleLoopFrameRate: 30,
            invisibleRenderFrameInterval: 30,
            forceVSyncOff: true,
            keepRunInBackground: true,
            useLowCpuSleepWhenThrottled: false);

        public static WallpaperFramePacingConfig CreateLowCpuDefault(
            int visibleTargetFrameRate = 30,
            float occludedTargetFrameRate = 1.0f,
            int invisibleWakePollMs = 50,
            int occludedWakePollMs = 50) => new(
            visibleTargetFrameRate: visibleTargetFrameRate,
            occludedTargetFrameRate: occludedTargetFrameRate,
            invisibleLoopFrameRate: 20,
            invisibleRenderFrameInterval: 60,
            forceVSyncOff: true,
            keepRunInBackground: true,
            useLowCpuSleepWhenThrottled: true,
            invisibleWakePollMs: invisibleWakePollMs,
            occludedWakePollMs: occludedWakePollMs);
    }

    public interface IWallpaperFramePacerBackend
    {
        int TargetFrameRate { get; set; }
        int VSyncCount { get; set; }
        int RenderFrameInterval { get; set; }
        bool RunInBackground { get; set; }
        bool WillCurrentFrameRender { get; }
        double UnscaledTimeSeconds { get; }
        bool AllowOsSleep => false;
        bool WaitInterruptible(int timeoutMs) => false;
        void SignalWake() { }
        void ResetWake() { }
    }

    public sealed class UnityWallpaperFramePacerBackend : IWallpaperFramePacerBackend, IDisposable
    {
        private readonly WallpaperIdleSleepController _sleepController = new();

        public int TargetFrameRate
        {
            get => Application.targetFrameRate;
            set => Application.targetFrameRate = value;
        }

        public int VSyncCount
        {
            get => QualitySettings.vSyncCount;
            set => QualitySettings.vSyncCount = value;
        }

        public int RenderFrameInterval
        {
            get => OnDemandRendering.renderFrameInterval;
            set => OnDemandRendering.renderFrameInterval = value;
        }

        public bool RunInBackground
        {
            get => Application.runInBackground;
            set => Application.runInBackground = value;
        }

        public bool WillCurrentFrameRender => OnDemandRendering.willCurrentFrameRender;
        public double UnscaledTimeSeconds => Time.realtimeSinceStartupAsDouble;
        // Never block the Unity Editor main thread; standalone players get true OS-interruptible sleep.
        public bool AllowOsSleep => !Application.isEditor;
        public bool WaitInterruptible(int timeoutMs) => _sleepController.WaitInterruptible(timeoutMs);
        public void SignalWake() => _sleepController.SignalWake();
        public void ResetWake() => _sleepController.ResetWake();
        public void Dispose() => _sleepController.Dispose();
    }

    /// <summary>
    /// Render-pipeline-agnostic frame pacing and render-suspension coordinator for Idle/Wallpaper sessions.
    /// Guarantees OnDemandRendering.renderFrameInterval is never set to 0 for pause (Unity treats 0 and 1
    /// identically as full-rate rendering), never touches Time.timeScale, captures original state once,
    /// and restores idempotently on exit/cancel/exception/destroy.
    /// </summary>
    public sealed class WallpaperFramePacer
    {
        private readonly IWallpaperFramePacerBackend _backend;

        private WallpaperFramePacingConfig _config = WallpaperFramePacingConfig.CreateDefault();
        private bool _sessionActive;
        private int _origTargetFrameRate;
        private int _origVSyncCount;
        private int _origRenderFrameInterval;
        private bool _origRunInBackground;
        private WallpaperRenderTier _currentTier = WallpaperRenderTier.VisibleFullQuality;
        private bool _sceneRenderSuspended;
        private int _wakeCount;
        private double _lastWakeRequestSeconds;
        private double _nextOccludedRenderSeconds;
        private bool _occludedRenderAllowedThisFrame;
        private bool _ownsBackendDisposal;

        public WallpaperFramePacer(IWallpaperFramePacerBackend backend = null)
        {
            if (backend == null)
            {
                _backend = new UnityWallpaperFramePacerBackend();
                _ownsBackendDisposal = true;
            }
            else
            {
                _backend = backend;
            }
        }

        public bool IsSessionActive => _sessionActive;
        public WallpaperFramePacingConfig Config => _config;
        public WallpaperRenderTier CurrentTier => _currentTier;
        public bool IsSceneRenderSuspended => _sceneRenderSuspended;
        public bool IsLowCpuSleepModeActive => _sessionActive && _config.UseLowCpuSleepWhenThrottled && _backend.AllowOsSleep;
        public int WakeCount => _wakeCount;
        public double LastWakeRequestSeconds => _lastWakeRequestSeconds;
        public int ActiveRenderFrameInterval => _backend.RenderFrameInterval;

        public event Action<WallpaperRenderTier> AppliedTierChanged;
        public event Action<bool> SceneRenderSuspensionChanged;

        public static int ComputeOccludedRenderInterval(int visibleTargetFrameRate, float occludedTargetFrameRate)
        {
            int safeVisible = visibleTargetFrameRate < 2 ? 30 : visibleTargetFrameRate;
            float safeOccluded = occludedTargetFrameRate < 0.25f ? 0.25f : occludedTargetFrameRate;
            int interval = (int)Math.Round(safeVisible / (double)safeOccluded, MidpointRounding.AwayFromZero);
            // Critical Unity contract: OnDemandRendering.renderFrameInterval == 0 or 1 both render every frame.
            return interval < 2 ? 2 : interval;
        }

        public void BeginSession(WallpaperFramePacingConfig? config = null)
        {
            _config = config ?? WallpaperFramePacingConfig.CreateDefault();

            if (!_sessionActive)
            {
                _origTargetFrameRate = _backend.TargetFrameRate;
                _origVSyncCount = _backend.VSyncCount;
                _origRenderFrameInterval = _backend.RenderFrameInterval;
                _origRunInBackground = _backend.RunInBackground;
                _sessionActive = true;
            }

            if (_config.KeepRunInBackground)
                _backend.RunInBackground = true;

            ApplyTierInternal(WallpaperRenderTier.VisibleFullQuality, forceApply: true);
        }

        public void ApplyTier(WallpaperRenderTier tier)
        {
            if (!_sessionActive)
                return;

            ApplyTierInternal(tier, forceApply: false);
        }

        /// <summary>
        /// Immediately clears low-rate throttling and scene render suspension synchronously (in Update or OS event)
        /// so the very next render pass outputs a full native frame without waiting for an end-of-frame callback.
        /// </summary>
        public void RequestImmediateWake()
        {
            _wakeCount++;
            _lastWakeRequestSeconds = _backend.UnscaledTimeSeconds;
            _backend.SignalWake();

            if (!_sessionActive)
                return;

            ApplyTierInternal(WallpaperRenderTier.VisibleFullQuality, forceApply: true);
        }

        /// <summary>
        /// Call from Update() when UseLowCpuSleepWhenThrottled is active so OccludedLowRate renders
        /// exactly once per interval and keeps scene cameras disabled on intermediate wake-poll slices.
        /// </summary>
        public void TickUpdate()
        {
            if (!_sessionActive || !IsLowCpuSleepModeActive)
                return;

            if (_currentTier == WallpaperRenderTier.OccludedLowRate)
            {
                double now = _backend.UnscaledTimeSeconds;
                if (now >= _nextOccludedRenderSeconds)
                {
                    _occludedRenderAllowedThisFrame = true;
                    _nextOccludedRenderSeconds = now + (1.0d / Math.Max(0.25d, _config.OccludedTargetFrameRate));
                    SetSceneRenderSuspended(false);
                }
                else
                {
                    _occludedRenderAllowedThisFrame = false;
                    SetSceneRenderSuspended(true);
                }
            }
        }

        /// <summary>
        /// Call from LateUpdate() when UseLowCpuSleepWhenThrottled is active to park the thread cleanly
        /// via OS-interruptible sleep instead of burning a full CPU core in Unity's frame limiter spin.
        /// </summary>
        public void TickLateUpdate()
        {
            if (!_sessionActive || !IsLowCpuSleepModeActive)
                return;

            if (_currentTier == WallpaperRenderTier.InvisibleZeroScene)
            {
                _backend.ResetWake();
                _backend.WaitInterruptible(_config.InvisibleWakePollMs);
                return;
            }

            if (_currentTier == WallpaperRenderTier.OccludedLowRate)
            {
                if (_occludedRenderAllowedThisFrame)
                {
                    // Let the scheduled 1 Hz frame finish and present cleanly without blocking before render.
                    _occludedRenderAllowedThisFrame = false;
                    return;
                }

                double remainingMs = (_nextOccludedRenderSeconds - _backend.UnscaledTimeSeconds) * 1000.0d;
                if (remainingMs <= 1.0d)
                    return;

                int sliceMs = (int)Math.Min(_config.OccludedWakePollMs, Math.Ceiling(remainingMs));
                if (sliceMs > 0)
                {
                    _backend.ResetWake();
                    _backend.WaitInterruptible(sliceMs);
                }
            }
        }

        public void EndSession()
        {
            if (!_sessionActive)
                return;

            _sessionActive = false;
            _occludedRenderAllowedThisFrame = false;
            _backend.SignalWake();

            try
            {
                SetSceneRenderSuspended(false);
                _backend.RenderFrameInterval = _origRenderFrameInterval <= 0 ? 1 : _origRenderFrameInterval;
                _backend.VSyncCount = _origVSyncCount;
                _backend.TargetFrameRate = _origTargetFrameRate;
                _backend.RunInBackground = _origRunInBackground;
            }
            finally
            {
                WallpaperRenderTier prev = _currentTier;
                _currentTier = WallpaperRenderTier.VisibleFullQuality;
                if (prev != _currentTier)
                    AppliedTierChanged?.Invoke(_currentTier);
            }
        }

        public void DisposeBackendIfOwned()
        {
            if (_ownsBackendDisposal && _backend is IDisposable disposable)
            {
                _ownsBackendDisposal = false;
                disposable.Dispose();
            }
        }

        private void ApplyTierInternal(WallpaperRenderTier tier, bool forceApply)
        {
            bool tierChanged = _currentTier != tier;
            if (!forceApply && !tierChanged)
            {
                // Still verify renderFrameInterval wasn't externally clobbered to 0 when throttled.
                int desired = ResolveRenderInterval(tier);
                if (_backend.RenderFrameInterval != desired)
                    _backend.RenderFrameInterval = desired;
                return;
            }

            _currentTier = tier;

            if (_config.ForceVSyncOff)
                _backend.VSyncCount = 0;

            switch (tier)
            {
                case WallpaperRenderTier.VisibleFullQuality:
                    _occludedRenderAllowedThisFrame = false;
                    // Unsuspend cameras BEFORE clearing interval so the immediately-rendered frame is complete.
                    SetSceneRenderSuspended(false);
                    _backend.TargetFrameRate = _config.VisibleTargetFrameRate;
                    _backend.RenderFrameInterval = 1;
                    break;

                case WallpaperRenderTier.OccludedLowRate:
                    if (IsLowCpuSleepModeActive)
                    {
                        // Kill Unity's busy-spin frame limiter completely; TickUpdate/TickLateUpdate pace exact 1 Hz renders via OS sleep.
                        _backend.TargetFrameRate = -1;
                        _backend.RenderFrameInterval = 1;
                        _nextOccludedRenderSeconds = _backend.UnscaledTimeSeconds;
                        _occludedRenderAllowedThisFrame = true;
                        SetSceneRenderSuspended(false);
                    }
                    else
                    {
                        SetSceneRenderSuspended(false);
                        _backend.TargetFrameRate = _config.VisibleTargetFrameRate;
                        _backend.RenderFrameInterval = ComputeOccludedRenderInterval(
                            _config.VisibleTargetFrameRate,
                            _config.OccludedTargetFrameRate);
                    }
                    break;

                case WallpaperRenderTier.InvisibleZeroScene:
                    _occludedRenderAllowedThisFrame = false;
                    if (IsLowCpuSleepModeActive)
                    {
                        // Kill Unity's busy-spin frame limiter; TickLateUpdate sleeps cleanly on OS event/message wake.
                        _backend.TargetFrameRate = -1;
                        _backend.RenderFrameInterval = Math.Max(2, _config.InvisibleRenderFrameInterval);
                    }
                    else
                    {
                        // Keep main loop ticking at InvisibleLoopFrameRate (e.g. 30 Hz) for fast wakeup, OS messages & UTC rewards,
                        // while suppressing scene camera rendering completely (0 scene frames/sec).
                        _backend.TargetFrameRate = _config.InvisibleLoopFrameRate;
                        _backend.RenderFrameInterval = Math.Max(2, _config.InvisibleRenderFrameInterval);
                    }
                    SetSceneRenderSuspended(true);
                    break;

                default:
                    _occludedRenderAllowedThisFrame = false;
                    SetSceneRenderSuspended(false);
                    _backend.TargetFrameRate = _config.VisibleTargetFrameRate;
                    _backend.RenderFrameInterval = 1;
                    break;
            }

            if (tierChanged)
                AppliedTierChanged?.Invoke(tier);
        }

        private int ResolveRenderInterval(WallpaperRenderTier tier) => tier switch
        {
            WallpaperRenderTier.OccludedLowRate => IsLowCpuSleepModeActive
                ? 1
                : ComputeOccludedRenderInterval(_config.VisibleTargetFrameRate, _config.OccludedTargetFrameRate),
            WallpaperRenderTier.InvisibleZeroScene => Math.Max(2, _config.InvisibleRenderFrameInterval),
            _ => 1
        };

        private void SetSceneRenderSuspended(bool suspended)
        {
            if (_sceneRenderSuspended == suspended)
                return;

            _sceneRenderSuspended = suspended;
            SceneRenderSuspensionChanged?.Invoke(suspended);
        }
    }
}
