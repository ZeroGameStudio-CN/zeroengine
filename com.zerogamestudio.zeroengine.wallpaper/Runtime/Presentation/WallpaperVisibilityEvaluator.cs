using System;
using System.Collections.Generic;

namespace ZeroEngine.Wallpaper
{
    /// <summary>
    /// Fail-open visibility and power-saving state machine for Idle/Wallpaper presentation.
    /// Guarantees zero false-positive occlusion: any single visible pixel, uncertain/stale/unreliable
    /// signal, fallback mode, generation mismatch, or topology change immediately resolves to VisibleFullQuality.
    /// </summary>
    public sealed class WallpaperVisibilityEvaluator
    {
        private readonly Dictionary<string, WallpaperOutputEvidence> _outputs = new(StringComparer.Ordinal);
        private WallpaperVisibilityPolicy _policy;
        private WallpaperVisibilitySnapshot _current;
        private bool _isAttached;
        private bool _isFallbackMode;
        private bool _isTransitioning;
        private int _attachGeneration;
        private bool _isSessionLocked;
        private bool _isAllDisplaysOff;
        private bool _isWindowMinimized;
        private double? _occludedSinceSeconds;
        private double _wakeHoldUntilSeconds;

        public WallpaperVisibilityEvaluator(WallpaperVisibilityPolicy? policy = null)
        {
            _policy = policy ?? WallpaperVisibilityPolicy.CreateDefault();
            _current = WallpaperVisibilitySnapshot.CreateDefaultVisible();
        }

        public WallpaperVisibilityPolicy Policy => _policy;
        public WallpaperVisibilitySnapshot Current => _current;
        public int AttachGeneration => _attachGeneration;
        public bool IsAttached => _isAttached;
        public bool IsFallbackMode => _isFallbackMode;
        public bool IsTransitioning => _isTransitioning;
        public int OutputCount => _outputs.Count;

        public event Action<WallpaperVisibilitySnapshot> SnapshotChanged;
        public event Action<WallpaperVisibilityReason> WakeRequested;

        public void SetPolicy(WallpaperVisibilityPolicy policy, double nowSeconds)
        {
            _policy = policy;
            if (!_policy.AllowPlatformOcclusion)
                _occludedSinceSeconds = null;
            Evaluate(nowSeconds);
        }

        public void SetAttachedState(bool isAttached, bool isFallbackMode, int attachGeneration, double nowSeconds)
        {
            bool changed = _isAttached != isAttached
                || _isFallbackMode != isFallbackMode
                || _attachGeneration != attachGeneration;

            _isAttached = isAttached;
            _isFallbackMode = isFallbackMode;
            _attachGeneration = attachGeneration;

            if (changed)
            {
                _outputs.Clear();
                _occludedSinceSeconds = null;
                if (isAttached)
                    _isWindowMinimized = false;
                RequestImmediateWake(nowSeconds, WallpaperVisibilityReason.TransitionOrWakePending);
                return;
            }

            Evaluate(nowSeconds);
        }

        public void SetTransitioning(bool isTransitioning, double nowSeconds)
        {
            if (_isTransitioning == isTransitioning)
            {
                Evaluate(nowSeconds);
                return;
            }

            _isTransitioning = isTransitioning;
            _occludedSinceSeconds = null;
            if (isTransitioning)
                RequestImmediateWake(nowSeconds, WallpaperVisibilityReason.TransitionOrWakePending);
            else
                Evaluate(nowSeconds);
        }

        public void SetSessionLocked(bool isLocked, double nowSeconds)
        {
            if (_isSessionLocked == isLocked)
            {
                Evaluate(nowSeconds);
                return;
            }

            _isSessionLocked = isLocked;
            _occludedSinceSeconds = null;
            if (!isLocked)
                RequestImmediateWake(nowSeconds, WallpaperVisibilityReason.TransitionOrWakePending);
            else
                Evaluate(nowSeconds);
        }

        public void SetAllDisplaysOff(bool allDisplaysOff, double nowSeconds)
        {
            if (_isAllDisplaysOff == allDisplaysOff)
            {
                Evaluate(nowSeconds);
                return;
            }

            _isAllDisplaysOff = allDisplaysOff;
            _occludedSinceSeconds = null;
            if (!allDisplaysOff)
                RequestImmediateWake(nowSeconds, WallpaperVisibilityReason.TransitionOrWakePending);
            else
                Evaluate(nowSeconds);
        }

        public void SetWindowMinimized(bool isMinimized, double nowSeconds)
        {
            // When attached as desktop wallpaper (WorkerW/desktop host), window iconic state does not prove invisibility.
            bool effectiveMinimized = isMinimized && !_isAttached;
            if (_isWindowMinimized == effectiveMinimized)
            {
                Evaluate(nowSeconds);
                return;
            }

            _isWindowMinimized = effectiveMinimized;
            _occludedSinceSeconds = null;
            if (!effectiveMinimized)
                RequestImmediateWake(nowSeconds, WallpaperVisibilityReason.TransitionOrWakePending);
            else
                Evaluate(nowSeconds);
        }

        public void ReportOutput(WallpaperOutputEvidence evidence, double nowSeconds)
        {
            _outputs[evidence.OutputId] = evidence;

            bool breaksOcclusion = !evidence.IsReliable
                || evidence.AttachGeneration != _attachGeneration
                || evidence.State == WallpaperOutputState.Visible
                || evidence.State == WallpaperOutputState.Uncertain;

            if (breaksOcclusion)
            {
                _occludedSinceSeconds = null;
                if (_current.Tier == WallpaperRenderTier.OccludedLowRate)
                {
                    WallpaperVisibilityReason wakeReason = evidence.SourceReason != WallpaperVisibilityReason.VisibleDefault
                        ? evidence.SourceReason
                        : evidence.State == WallpaperOutputState.Visible
                            ? WallpaperVisibilityReason.PartialOrTransparentVisible
                            : WallpaperVisibilityReason.SignalUnavailable;
                    EmitWake(wakeReason);
                }
            }

            Evaluate(nowSeconds);
        }

        public void RemoveOutput(string outputId, double nowSeconds)
        {
            if (string.IsNullOrEmpty(outputId))
                return;
            if (_outputs.Remove(outputId))
            {
                _occludedSinceSeconds = null;
                if (_current.Tier == WallpaperRenderTier.OccludedLowRate)
                    EmitWake(WallpaperVisibilityReason.TopologyChanged);
            }
            Evaluate(nowSeconds);
        }

        public void NotifyTopologyChanged(double nowSeconds)
        {
            _outputs.Clear();
            _occludedSinceSeconds = null;
            RequestImmediateWake(nowSeconds, WallpaperVisibilityReason.TopologyChanged);
        }

        public void ClearOutputs(double nowSeconds, WallpaperVisibilityReason reason = WallpaperVisibilityReason.SignalUnavailable)
        {
            _outputs.Clear();
            _occludedSinceSeconds = null;
            if (_current.Tier == WallpaperRenderTier.OccludedLowRate)
                EmitWake(reason);
            Evaluate(nowSeconds);
        }

        public void RequestImmediateWake(double nowSeconds, WallpaperVisibilityReason reason = WallpaperVisibilityReason.TransitionOrWakePending)
        {
            _occludedSinceSeconds = null;
            double targetHold = nowSeconds + _policy.WakeHoldSeconds;
            if (targetHold > _wakeHoldUntilSeconds)
                _wakeHoldUntilSeconds = targetHold;

            EmitWake(reason);
            Evaluate(nowSeconds);
        }

        public WallpaperVisibilitySnapshot Evaluate(double nowSeconds)
        {
            WallpaperVisibilitySnapshot next = ComputeSnapshot(nowSeconds);
            bool changed = !_current.EqualsEffective(next);
            WallpaperRenderTier previousTier = _current.Tier;
            _current = next;

            if (changed)
            {
                if (previousTier != WallpaperRenderTier.VisibleFullQuality && next.Tier == WallpaperRenderTier.VisibleFullQuality)
                    EmitWake(next.Reason);

                SnapshotChanged?.Invoke(next);
            }

            return next;
        }

        private WallpaperVisibilitySnapshot ComputeSnapshot(double nowSeconds)
        {
            // 1. Hard OS-level provable invisibility (session lock / all displays powered off).
            // These remain valid regardless of fallback mode and take precedence over occlusion dwell,
            // except while an explicit transition is actively unmounting/restoring the window.
            if (!_isTransitioning)
            {
                if (_policy.AllowSessionLockSuspend && _isSessionLocked)
                {
                    _occludedSinceSeconds = null;
                    return new WallpaperVisibilitySnapshot(
                        WallpaperRenderTier.InvisibleZeroScene,
                        WallpaperVisibilityReason.SessionLocked,
                        _attachGeneration,
                        isSessionLocked: true,
                        isAllDisplaysOff: _isAllDisplaysOff,
                        isWindowMinimized: _isWindowMinimized,
                        isAllOutputsOccluded: false,
                        occludedDwellElapsedSeconds: 0d,
                        evaluatedAtSeconds: nowSeconds);
                }

                if (_policy.AllowDisplayOffSuspend && _isAllDisplaysOff)
                {
                    _occludedSinceSeconds = null;
                    return new WallpaperVisibilitySnapshot(
                        WallpaperRenderTier.InvisibleZeroScene,
                        WallpaperVisibilityReason.DisplayPoweredOff,
                        _attachGeneration,
                        isSessionLocked: _isSessionLocked,
                        isAllDisplaysOff: true,
                        isWindowMinimized: _isWindowMinimized,
                        isAllOutputsOccluded: false,
                        occludedDwellElapsedSeconds: 0d,
                        evaluatedAtSeconds: nowSeconds);
                }

                if (_policy.AllowMinimizedSuspend && !_isAttached && _isWindowMinimized && !HasAnyExplicitlyVisibleOutput(nowSeconds))
                {
                    _occludedSinceSeconds = null;
                    return new WallpaperVisibilitySnapshot(
                        WallpaperRenderTier.InvisibleZeroScene,
                        WallpaperVisibilityReason.WindowMinimized,
                        _attachGeneration,
                        isSessionLocked: _isSessionLocked,
                        isAllDisplaysOff: _isAllDisplaysOff,
                        isWindowMinimized: true,
                        isAllOutputsOccluded: false,
                        occludedDwellElapsedSeconds: 0d,
                        evaluatedAtSeconds: nowSeconds);
                }
            }

            // 2. Active transition or post-wake hold window always stays full visible.
            if (_isTransitioning || nowSeconds < _wakeHoldUntilSeconds)
            {
                _occludedSinceSeconds = null;
                return BuildVisible(WallpaperVisibilityReason.TransitionOrWakePending, nowSeconds);
            }

            // 3. Platform occlusion opt-in & fallback guard.
            if (!_policy.AllowPlatformOcclusion)
            {
                _occludedSinceSeconds = null;
                return BuildVisible(WallpaperVisibilityReason.PlatformOcclusionUnverified, nowSeconds);
            }

            if (_isFallbackMode && !_policy.AllowFallbackOcclusion)
            {
                _occludedSinceSeconds = null;
                return BuildVisible(WallpaperVisibilityReason.FallbackModeUncertain, nowSeconds);
            }

            if (_outputs.Count == 0)
            {
                _occludedSinceSeconds = null;
                return BuildVisible(WallpaperVisibilityReason.SignalUnavailable, nowSeconds);
            }

            // 4. Multi-output strict AND gate: EVERY target output must be fresh, reliable, generation-matched, and occluded/off.
            bool multiOutput = _outputs.Count > 1;
            foreach (KeyValuePair<string, WallpaperOutputEvidence> pair in _outputs)
            {
                WallpaperOutputEvidence ev = pair.Value;
                if (ev.AttachGeneration != _attachGeneration)
                {
                    _occludedSinceSeconds = null;
                    return BuildVisible(WallpaperVisibilityReason.GenerationMismatch, nowSeconds);
                }

                double age = nowSeconds - ev.TimestampSeconds;
                if (age > _policy.EvidenceTtlSeconds)
                {
                    _occludedSinceSeconds = null;
                    return BuildVisible(WallpaperVisibilityReason.SignalExpired, nowSeconds);
                }

                if (!ev.IsReliable || ev.State == WallpaperOutputState.Uncertain)
                {
                    _occludedSinceSeconds = null;
                    return BuildVisible(WallpaperVisibilityReason.SignalUnavailable, nowSeconds);
                }

                if (ev.State == WallpaperOutputState.Visible)
                {
                    _occludedSinceSeconds = null;
                    WallpaperVisibilityReason visibleReason = ev.SourceReason != WallpaperVisibilityReason.VisibleDefault
                        ? ev.SourceReason
                        : (multiOutput ? WallpaperVisibilityReason.SecondaryOutputVisible : WallpaperVisibilityReason.PartialOrTransparentVisible);
                    return BuildVisible(visibleReason, nowSeconds);
                }

                if (ev.State != WallpaperOutputState.Occluded && ev.State != WallpaperOutputState.DisplayOff)
                {
                    _occludedSinceSeconds = null;
                    return BuildVisible(WallpaperVisibilityReason.SignalUnavailable, nowSeconds);
                }
            }

            // 5. All target outputs are provably occluded; enforce continuous dwell duration (default >= 2.0s).
            if (!_occludedSinceSeconds.HasValue || nowSeconds < _occludedSinceSeconds.Value)
                _occludedSinceSeconds = nowSeconds;

            double dwell = nowSeconds - _occludedSinceSeconds.Value;
            if (dwell < _policy.OcclusionDwellSeconds)
            {
                return new WallpaperVisibilitySnapshot(
                    WallpaperRenderTier.VisibleFullQuality,
                    WallpaperVisibilityReason.OccludedPendingDwell,
                    _attachGeneration,
                    isSessionLocked: _isSessionLocked,
                    isAllDisplaysOff: _isAllDisplaysOff,
                    isWindowMinimized: _isWindowMinimized,
                    isAllOutputsOccluded: true,
                    occludedDwellElapsedSeconds: dwell,
                    evaluatedAtSeconds: nowSeconds);
            }

            return new WallpaperVisibilitySnapshot(
                WallpaperRenderTier.OccludedLowRate,
                WallpaperVisibilityReason.ProvablyOccluded,
                _attachGeneration,
                isSessionLocked: _isSessionLocked,
                isAllDisplaysOff: _isAllDisplaysOff,
                isWindowMinimized: _isWindowMinimized,
                isAllOutputsOccluded: true,
                occludedDwellElapsedSeconds: dwell,
                evaluatedAtSeconds: nowSeconds);
        }

        private bool HasAnyExplicitlyVisibleOutput(double nowSeconds)
        {
            foreach (KeyValuePair<string, WallpaperOutputEvidence> pair in _outputs)
            {
                WallpaperOutputEvidence ev = pair.Value;
                if (ev.AttachGeneration == _attachGeneration
                    && (nowSeconds - ev.TimestampSeconds) <= _policy.EvidenceTtlSeconds
                    && ev.State == WallpaperOutputState.Visible)
                {
                    return true;
                }
            }
            return false;
        }

        private WallpaperVisibilitySnapshot BuildVisible(WallpaperVisibilityReason reason, double nowSeconds) =>
            new(
                WallpaperRenderTier.VisibleFullQuality,
                reason,
                _attachGeneration,
                isSessionLocked: _isSessionLocked,
                isAllDisplaysOff: _isAllDisplaysOff,
                isWindowMinimized: _isWindowMinimized,
                isAllOutputsOccluded: false,
                occludedDwellElapsedSeconds: 0d,
                evaluatedAtSeconds: nowSeconds);

        private void EmitWake(WallpaperVisibilityReason reason)
        {
            WakeRequested?.Invoke(reason);
        }
    }
}
