using System;

namespace ZeroEngine.Multiplayer.Motion
{
    public enum ActorReconcileKind : byte
    {
        None = 0,
        SoftSmooth = 1,
        HardSnap = 2
    }

    [Serializable]
    public struct ActorReconcileThresholds
    {
        public float IgnorePositionError;
        public float HardSnapPositionError;
        public float VelocityErrorThreshold;

        public static ActorReconcileThresholds Default => new()
        {
            IgnorePositionError = 0.03f,
            HardSnapPositionError = 1.5f,
            VelocityErrorThreshold = 0.5f
        };
    }

    public readonly struct ActorReconcileOutcome
    {
        public ActorReconcileOutcome(
            ActorReconcileKind kind,
            float positionError,
            MotionVector3 positionDelta,
            float velocityError,
            uint replayFromSequence)
        {
            Kind = kind;
            PositionError = positionError;
            PositionDelta = positionDelta;
            VelocityError = velocityError;
            ReplayFromSequence = replayFromSequence;
        }

        public ActorReconcileKind Kind { get; }
        public float PositionError { get; }
        public MotionVector3 PositionDelta { get; }
        public float VelocityError { get; }
        public uint ReplayFromSequence { get; }
        public bool RequiresReplay => Kind != ActorReconcileKind.None;
    }

    /// <summary>
    /// Stateless deterministic reconciliation evaluator shared across 2D and 3D predicted actors.
    /// </summary>
    public static class ActorMotionReconciler
    {
        public static ActorReconcileOutcome Evaluate(
            uint acknowledgedSequence,
            MotionVector3 predictedPosition,
            MotionVector3 predictedVelocity,
            MotionVector3 authoritativePosition,
            MotionVector3 authoritativeVelocity,
            bool epochChanged,
            in ActorReconcileThresholds thresholds)
        {
            uint nextReplay = unchecked(acknowledgedSequence + 1u);
            if (!predictedPosition.IsFinite || !authoritativePosition.IsFinite)
                return new ActorReconcileOutcome(ActorReconcileKind.HardSnap, float.PositiveInfinity, MotionVector3.Zero, 0f, nextReplay);

            MotionVector3 delta = authoritativePosition - predictedPosition;
            float posError = delta.Length;
            float velError = predictedVelocity.IsFinite && authoritativeVelocity.IsFinite
                ? (authoritativeVelocity - predictedVelocity).Length
                : 0f;

            if (epochChanged)
                return new ActorReconcileOutcome(ActorReconcileKind.HardSnap, posError, delta, velError, nextReplay);

            float hardThreshold = float.IsFinite(thresholds.HardSnapPositionError) && thresholds.HardSnapPositionError > 0f
                ? thresholds.HardSnapPositionError
                : 1.5f;
            float ignoreThreshold = float.IsFinite(thresholds.IgnorePositionError) && thresholds.IgnorePositionError >= 0f
                ? Math.Min(thresholds.IgnorePositionError, hardThreshold)
                : 0.03f;
            float velThreshold = float.IsFinite(thresholds.VelocityErrorThreshold) && thresholds.VelocityErrorThreshold >= 0f
                ? thresholds.VelocityErrorThreshold
                : 0.5f;

            if (posError >= hardThreshold)
                return new ActorReconcileOutcome(ActorReconcileKind.HardSnap, posError, delta, velError, nextReplay);

            if (posError <= ignoreThreshold && velError <= velThreshold)
                return new ActorReconcileOutcome(ActorReconcileKind.None, posError, delta, velError, 0u);

            return new ActorReconcileOutcome(ActorReconcileKind.SoftSmooth, posError, delta, velError, nextReplay);
        }
    }
}
