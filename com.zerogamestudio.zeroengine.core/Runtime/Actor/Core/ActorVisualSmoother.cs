using System;

namespace ZeroEngine.Actor
{
    /// <summary>
    /// Pure C# physics/visual decoupling smoother (2D & 3D).
    /// Interpolates between fixed physics ticks on high-refresh displays and smoothly decays reconciliation
    /// position deltas via exponential error absorption instead of visually snapping the character mesh.
    /// </summary>
    public sealed class ActorVisualSmoother
    {
        private const float ZeroOffsetEpsilonSq = 1e-8f;

        private ActorVector3 previousPhysicsPosition;
        private ActorVector3 currentPhysicsPosition;
        private ActorVector3 visualErrorOffset;
        private float decayRate;
        private bool initialized;

        public ActorVisualSmoother(float decayRate = 18f)
        {
            this.decayRate = ActorVector3.IsFiniteScalar(decayRate) && decayRate > 0f ? decayRate : 18f;
        }

        public ActorVector3 PreviousPhysicsPosition => previousPhysicsPosition;
        public ActorVector3 CurrentPhysicsPosition => currentPhysicsPosition;
        public ActorVector3 VisualErrorOffset => visualErrorOffset;
        public bool IsInitialized => initialized;

        public float DecayRate
        {
            get => decayRate;
            set
            {
                if (ActorVector3.IsFiniteScalar(value) && value > 0f)
                    decayRate = value;
            }
        }

        /// <summary>Hard-resets visual and physics endpoints (spawn, teleport, room cut, pool reuse).</summary>
        public void Reset(ActorVector3 position)
        {
            ActorVector3 safe = position.IsFinite ? position : ActorVector3.Zero;
            previousPhysicsPosition = safe;
            currentPhysicsPosition = safe;
            visualErrorOffset = ActorVector3.Zero;
            initialized = true;
        }

        /// <summary>Commits one fixed physics step endpoint for tick interpolation.</summary>
        public void CommitPhysicsStep(ActorVector3 newPhysicsPosition)
        {
            if (!newPhysicsPosition.IsFinite) return;
            if (!initialized)
            {
                Reset(newPhysicsPosition);
                return;
            }
            previousPhysicsPosition = currentPhysicsPosition;
            currentPhysicsPosition = newPhysicsPosition;
        }

        /// <summary>
        /// Absorbs an authoritative reconciliation shift according to <paramref name="policy"/>.
        /// Soft corrections retain visual continuity by folding (oldPos - newPos) into <see cref="VisualErrorOffset"/>;
        /// hard snaps immediately zero error offset.
        /// </summary>
        public ActorReconcileMode ApplyCorrection(
            ActorVector3 oldPhysicsPosition,
            ActorVector3 newPhysicsPosition,
            in ActorReconcilePolicy policy,
            bool forceHardSnap = false)
        {
            if (!newPhysicsPosition.IsFinite)
                return ActorReconcileMode.None;

            if (!initialized || !oldPhysicsPosition.IsFinite)
            {
                Reset(newPhysicsPosition);
                return ActorReconcileMode.HardSnap;
            }

            if (ActorVector3.IsFiniteScalar(policy.VisualSmoothDecayRate) && policy.VisualSmoothDecayRate > 0f)
                decayRate = policy.VisualSmoothDecayRate;

            var decision = policy.Evaluate(oldPhysicsPosition, ActorVector3.Zero, newPhysicsPosition, ActorVector3.Zero, forceHardSnap);
            if (decision.Mode == ActorReconcileMode.HardSnap)
            {
                Reset(newPhysicsPosition);
                return ActorReconcileMode.HardSnap;
            }

            // Preserve visual continuity: visual = newPhysics + (oldVisual - newPhysics).
            ActorVector3 deltaToAbsorb = oldPhysicsPosition - newPhysicsPosition;
            previousPhysicsPosition += newPhysicsPosition - oldPhysicsPosition;
            currentPhysicsPosition = newPhysicsPosition;
            visualErrorOffset += deltaToAbsorb;
            return decision.Mode;
        }

        /// <summary>
        /// Samples the smoothed render position for the current display frame and exponentially decays residual error.
        /// </summary>
        public ActorVector3 SampleVisualPosition(float interpolationAlpha, float renderDeltaTime)
        {
            if (!initialized) return ActorVector3.Zero;

            float alpha = ActorVector3.IsFiniteScalar(interpolationAlpha)
                ? Math.Max(0f, Math.Min(1f, interpolationAlpha))
                : 1f;

            if (visualErrorOffset.SqrMagnitude > 0f && ActorVector3.IsFiniteScalar(renderDeltaTime) && renderDeltaTime > 0f)
            {
                float factor = (float)Math.Exp(-decayRate * renderDeltaTime);
                visualErrorOffset *= factor;
                if (visualErrorOffset.SqrMagnitude <= ZeroOffsetEpsilonSq)
                    visualErrorOffset = ActorVector3.Zero;
            }

            return ActorVector3.Lerp(previousPhysicsPosition, currentPhysicsPosition, alpha) + visualErrorOffset;
        }
    }
}
