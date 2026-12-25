using System;

namespace ZeroEngine.Multiplayer.Motion
{
    /// <summary>
    /// Exponentially-damped visual offset smoother for predicted local owners (Host, Co-op Guest, PvP Guest).
    /// Separates true visible position snaps from benign FSM state mismatches so telemetry reflects
    /// actual player-perceived rubber-banding.
    /// </summary>
    public sealed class OwnerPresentationSmoother
    {
        private MotionVector3 _offset;

        public OwnerPresentationSmoother(
            float ignorePositionError = 0.015f,
            float teleportThreshold = 2.0f,
            float halfLifeSeconds = 0.055f,
            float visibleSnapTelemetryThreshold = 0.35f)
        {
            IgnorePositionError = ignorePositionError >= 0f ? ignorePositionError : 0.015f;
            TeleportThreshold = teleportThreshold > 0f ? teleportThreshold : 2.0f;
            HalfLifeSeconds = halfLifeSeconds > 0.001f ? halfLifeSeconds : 0.055f;
            VisibleSnapTelemetryThreshold = visibleSnapTelemetryThreshold > 0f ? visibleSnapTelemetryThreshold : 0.35f;
        }

        public float IgnorePositionError { get; set; }
        public float TeleportThreshold { get; set; }
        public float HalfLifeSeconds { get; set; }
        public float VisibleSnapTelemetryThreshold { get; set; }

        public MotionVector3 CurrentOffset => _offset;
        public uint VisibleSnapCount { get; private set; }
        public uint SoftCorrectionCount { get; private set; }
        public float MaxObservedCorrectionMagnitude { get; private set; }

        /// <summary>
        /// Records a reconciliation position delta (<c>previousVisualWorld - newPhysicsWorld</c>).
        /// Small errors smooth exponentially; errors exceeding <see cref="TeleportThreshold"/> or
        /// forced hard snaps (room transition / respawn / round reset) snap cleanly to zero offset.
        /// </summary>
        public ActorReconcileKind RecordCorrection(MotionVector3 visualOffsetDelta, bool forceTeleport = false)
        {
            if (!visualOffsetDelta.IsFinite)
            {
                _offset = MotionVector3.Zero;
                return ActorReconcileKind.HardSnap;
            }

            float mag = visualOffsetDelta.Length;
            if (mag > MaxObservedCorrectionMagnitude && !forceTeleport)
                MaxObservedCorrectionMagnitude = mag;

            if (forceTeleport || mag >= TeleportThreshold)
            {
                _offset = MotionVector3.Zero;
                if (!forceTeleport && mag >= VisibleSnapTelemetryThreshold)
                    VisibleSnapCount = unchecked(VisibleSnapCount + 1u);
                return ActorReconcileKind.HardSnap;
            }

            if (mag <= IgnorePositionError)
                return ActorReconcileKind.None;

            _offset = _offset + visualOffsetDelta;
            float totalMag = _offset.Length;
            if (totalMag >= TeleportThreshold)
            {
                _offset = MotionVector3.Zero;
                VisibleSnapCount = unchecked(VisibleSnapCount + 1u);
                return ActorReconcileKind.HardSnap;
            }

            SoftCorrectionCount = unchecked(SoftCorrectionCount + 1u);
            return ActorReconcileKind.SoftSmooth;
        }

        public MotionVector3 Step(float deltaTime)
        {
            if (deltaTime <= 0f || !float.IsFinite(deltaTime) || _offset.LengthSquared <= 1e-8f)
            {
                if (_offset.LengthSquared <= 1e-8f)
                    _offset = MotionVector3.Zero;
                return _offset;
            }

            float decay = (float)Math.Pow(0.5d, deltaTime / Math.Max(0.001f, HalfLifeSeconds));
            _offset = _offset * decay;
            if (_offset.Length <= 0.002f)
                _offset = MotionVector3.Zero;
            return _offset;
        }

        public void Reset(bool resetTelemetry = false)
        {
            _offset = MotionVector3.Zero;
            if (resetTelemetry)
            {
                VisibleSnapCount = 0u;
                SoftCorrectionCount = 0u;
                MaxObservedCorrectionMagnitude = 0f;
            }
        }
    }
}
