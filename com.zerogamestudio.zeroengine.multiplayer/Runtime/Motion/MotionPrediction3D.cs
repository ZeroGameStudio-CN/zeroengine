using System;

namespace ZeroEngine.Multiplayer.Motion
{
    public struct MotionPose3D
    {
        public MotionVector3 Position;
        public MotionVector3 Velocity;
        public MotionVector3 Forward;
        public bool AtEndpoint;
    }

    /// <summary>
    /// Authoritative 3D motion snapshot supporting deterministic Flight, Parabola, and FollowAnchor continuation.
    /// </summary>
    public struct MotionSnapshot3D
    {
        public MotionKind Kind;
        public double SampleTime;
        public FlightFeatures Features;
        public MotionVector3 Position;
        public MotionVector3 Velocity;
        public MotionVector3 Forward;
        public float StepSeconds;
        public float PhysicsScale;
        public float DomainScale;
        public float VelocityScale;
        public float BaseSpeed;
        public float CurveAge;
        public float CurveDuration;
        public float LinearDamping;
        public MotionCurve SpeedCurve;
        public MotionVector3 Acceleration;
        public MotionVector3 GravityOrigin;
        public bool GravityActive;
        public float GravityDelay;
        public float GravityDistance;
        public MotionVector3 ParabolaStart;
        public MotionVector3 ParabolaEnd;
        public float ParabolaAge;
        public float ParabolaDuration;
        public float ParabolaHeight;
        public MotionVector3 AnchorPosition;
        public MotionVector3 AnchorVelocity;
        public MotionVector3 FollowOffset;

        public bool Active => Kind != MotionKind.None;

        public bool IsValid
        {
            get
            {
                if (Kind == MotionKind.None) return Features == 0 && SpeedCurve.Keys == null;
                if ((byte)Kind > 3 || (byte)Features > 15 || double.IsNaN(SampleTime) || double.IsInfinity(SampleTime) || SampleTime < 0d)
                    return false;
                if (!BoundedVec(Position, 100000f) || !BoundedVec(Velocity, 10000f) || !Forward.IsFinite)
                    return false;
                if (!float.IsFinite(StepSeconds) || StepSeconds < 0.001f || StepSeconds > 1f) return false;
                if (!NonNegative(PhysicsScale, 100f) || !NonNegative(DomainScale, 100f) || !NonNegative(VelocityScale, 100f))
                    return false;
                if (!NonNegative(LinearDamping, 100f) || !SpeedCurve.IsValid) return false;
                if (!BoundedVec(Acceleration, 100000f) || !BoundedVec(GravityOrigin, 100000f)) return false;
                if (Kind == MotionKind.Flight)
                    return (Features & FlightFeatures.SpeedCurve) == 0 ||
                           ((Features & FlightFeatures.DriveVelocity) != 0 && SpeedCurve.Active && NonNegative(CurveDuration, 86400f) && CurveDuration > 0f);
                if (Features != 0) return false;
                if (Kind == MotionKind.Parabola)
                    return BoundedVec(ParabolaStart, 100000f) && BoundedVec(ParabolaEnd, 100000f) &&
                           NonNegative(ParabolaAge, 86400f) && NonNegative(ParabolaDuration, 86400f) &&
                           ParabolaDuration > 0f && NonNegative(ParabolaHeight, 10000f);
                return BoundedVec(AnchorPosition, 100000f) && BoundedVec(AnchorVelocity, 10000f) && BoundedVec(FollowOffset, 1000f);
            }
        }

        private static bool BoundedVec(MotionVector3 v, float max) =>
            v.IsFinite && Math.Abs(v.X) <= max && Math.Abs(v.Y) <= max && Math.Abs(v.Z) <= max;

        private static bool NonNegative(float v, float max) => float.IsFinite(v) && v >= 0f && v <= max;
    }

    /// <summary>
    /// Deterministic fixed-step + fractional-frame 3D motion evaluator parallel to 2D <see cref="MotionPrediction"/>.
    /// </summary>
    public sealed class MotionPrediction3D
    {
        public const float MaximumContinuationSeconds = 10f;

        private struct State
        {
            public MotionVector3 Position;
            public MotionVector3 Velocity;
            public MotionVector3 Forward;
            public float CurveAge;
            public float GravityDelay;
            public bool GravityActive;
        }

        private readonly MotionSnapshot3D source;
        private State committed;
        private int steps;

        public MotionPrediction3D(MotionSnapshot3D snapshot)
        {
            if (!snapshot.IsValid || !snapshot.Active)
                throw new ArgumentException("Invalid active 3D motion snapshot.", nameof(snapshot));
            source = snapshot;
            committed = Initial();
        }

        public MotionSnapshot3D Source => source;

        public MotionPose3D Sample(float seconds)
        {
            if (!float.IsFinite(seconds) || seconds < 0f)
                throw new ArgumentOutOfRangeException(nameof(seconds));
            seconds = Math.Min(seconds, MaximumContinuationSeconds);

            if (source.Kind == MotionKind.Parabola) return SampleParabola(seconds);
            if (source.Kind == MotionKind.FollowAnchor)
            {
                return new MotionPose3D
                {
                    Position = source.AnchorPosition + source.AnchorVelocity * seconds + source.FollowOffset,
                    Velocity = source.AnchorVelocity,
                    Forward = source.Forward
                };
            }

            int whole = (int)Math.Floor((seconds + 1e-7f) / source.StepSeconds);
            if (whole < steps)
            {
                steps = 0;
                committed = Initial();
            }

            while (steps < whole)
            {
                Step(ref committed, source.StepSeconds);
                steps++;
            }

            var render = committed;
            float remainder = Math.Max(0f, seconds - whole * source.StepSeconds);
            if (remainder > 1e-7f)
                Step(ref render, remainder);

            return new MotionPose3D
            {
                Position = render.Position,
                Velocity = render.Velocity,
                Forward = render.Forward
            };
        }

        private State Initial() => new()
        {
            Position = source.Position,
            Velocity = source.Velocity,
            Forward = source.Forward.LengthSquared > 1e-12f ? source.Forward.Normalized : MotionVector3.Forward,
            CurveAge = source.CurveAge,
            GravityDelay = source.GravityDelay,
            GravityActive = source.GravityActive
        };

        private MotionPose3D SampleParabola(float seconds)
        {
            float t = Math.Min(1f, (source.ParabolaAge + seconds * source.DomainScale) / source.ParabolaDuration);
            MotionVector3 delta = source.ParabolaEnd - source.ParabolaStart;
            MotionVector3 pos = source.ParabolaStart + delta * t;
            pos.Y += 4f * source.ParabolaHeight * t * (1f - t);
            float rate = t >= 1f ? 0f : source.DomainScale / source.ParabolaDuration;
            MotionVector3 vel = (delta + new MotionVector3(0f, 4f * source.ParabolaHeight * (1f - 2f * t), 0f)) * rate;
            return new MotionPose3D
            {
                Position = pos,
                Velocity = vel,
                Forward = vel.LengthSquared > 1e-8f ? vel.Normalized : source.Forward,
                AtEndpoint = t >= 1f
            };
        }

        private void Step(ref State state, float seconds)
        {
            float physics = seconds * source.PhysicsScale;
            float domain = seconds * source.DomainScale;

            if ((source.Features & FlightFeatures.DriveVelocity) != 0)
            {
                float factor = 1f;
                if ((source.Features & FlightFeatures.SpeedCurve) != 0)
                {
                    state.CurveAge += domain;
                    factor = source.SpeedCurve.Evaluate(Math.Min(1f, state.CurveAge / source.CurveDuration));
                }
                state.Velocity = state.Forward * (source.BaseSpeed * source.VelocityScale * factor);
            }

            if ((source.Features & FlightFeatures.Gravity) != 0)
            {
                if (!state.GravityActive &&
                    ((state.GravityDelay >= 0f && state.GravityDelay <= 1e-6f) ||
                     (source.GravityDistance >= 0f &&
                      (state.Position - source.GravityOrigin).LengthSquared >= source.GravityDistance * source.GravityDistance)))
                {
                    state.GravityActive = true;
                }
                if (state.GravityActive)
                    state.Velocity += source.Acceleration * physics;
                if (state.GravityDelay > 0f)
                    state.GravityDelay = Math.Max(0f, state.GravityDelay - domain);
            }

            state.Velocity /= 1f + source.LinearDamping * physics;
            state.Position += state.Velocity * physics;
            if (state.Velocity.LengthSquared > 1e-8f)
                state.Forward = state.Velocity.Normalized;
        }
    }
}
