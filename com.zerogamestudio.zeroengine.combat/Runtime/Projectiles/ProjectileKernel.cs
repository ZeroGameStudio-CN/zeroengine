using System;
using System.Collections.Generic;
using ZeroEngine.Combat.Core;

namespace ZeroEngine.Combat.Projectiles
{
    /// <summary>
    /// Built-in 2D/3D-neutral deterministic projectile motion integrator covering Linear, Accelerated,
    /// Delayed Gravity, Parabola, Homing, and FollowAnchor trajectories.
    /// </summary>
    public sealed class DefaultProjectileMotion : IProjectileMotion
    {
        public static readonly DefaultProjectileMotion Instance = new();

        public ProjectileMotionStepResult Evaluate(
            in ProjectileMotionState state,
            float dt,
            bool hasLiveAnchor,
            in CombatVector3 anchorPos,
            in CombatQuaternion anchorRot)
        {
            if (!CombatVector3.IsFiniteScalar(dt) || dt <= 0f)
                return new ProjectileMotionStepResult(state.Position, state.Velocity, state.Rotation);

            switch (state.Kind)
            {
                case ProjectileMotionKind.FollowAnchor:
                    return EvaluateFollowAnchor(state, dt, hasLiveAnchor, anchorPos, anchorRot);
                case ProjectileMotionKind.Parabola:
                    return EvaluateParabola(state, dt);
                case ProjectileMotionKind.Homing:
                    return EvaluateHoming(state, dt);
                case ProjectileMotionKind.Gravity:
                    return EvaluateGravity(state, dt);
                case ProjectileMotionKind.Accelerated:
                    return EvaluateAccelerated(state, dt);
                default:
                    return EvaluateLinear(state, dt);
            }
        }

        private static ProjectileMotionStepResult EvaluateLinear(in ProjectileMotionState state, float dt)
        {
            CombatVector3 vel = ApplyDamping(state.Velocity, state.LinearDamping, dt);
            if (state.SpaceMode == CombatSpaceMode.Planar2D) vel = vel.ProjectPlanar2D();
            CombatVector3 nextPos = state.Position + vel * dt;
            if (state.SpaceMode == CombatSpaceMode.Planar2D) nextPos = nextPos.ProjectPlanar2D();
            CombatQuaternion rot = vel.SqrMagnitude > 1e-8f
                ? ProjectileMotionState.ComputeFacingRotation(state.SpaceMode, vel)
                : state.Rotation;
            return new ProjectileMotionStepResult(nextPos, vel, rot);
        }

        private static ProjectileMotionStepResult EvaluateAccelerated(in ProjectileMotionState state, float dt)
        {
            CombatVector3 acc = state.SpaceMode == CombatSpaceMode.Planar2D
                ? state.Acceleration.ProjectPlanar2D()
                : state.Acceleration;
            CombatVector3 vel = ApplyDamping(state.Velocity + acc * dt, state.LinearDamping, dt);
            vel = ClampMaxSpeed(vel, state.MaxSpeed);
            CombatVector3 nextPos = state.Position + vel * dt;
            if (state.SpaceMode == CombatSpaceMode.Planar2D) nextPos = nextPos.ProjectPlanar2D();
            CombatQuaternion rot = vel.SqrMagnitude > 1e-8f
                ? ProjectileMotionState.ComputeFacingRotation(state.SpaceMode, vel)
                : state.Rotation;
            return new ProjectileMotionStepResult(nextPos, vel, rot);
        }

        private static ProjectileMotionStepResult EvaluateGravity(in ProjectileMotionState state, float dt)
        {
            CombatVector3 baseAcc = state.SpaceMode == CombatSpaceMode.Planar2D
                ? state.Acceleration.ProjectPlanar2D()
                : state.Acceleration;
            CombatVector3 gravityAcc = state.SpaceMode == CombatSpaceMode.Planar2D
                ? state.Gravity.ProjectPlanar2D()
                : state.Gravity;

            // Split integration cleanly at GravityDelaySeconds so pre-delay movement never receives
            // post-delay gravity velocity (preventing early wall hits and skewed bounces).
            double startElapsed = Math.Max(0d, state.ElapsedSeconds);
            double endElapsed = startElapsed + dt;
            double delay = Math.Max(0d, state.GravityDelaySeconds);

            if (gravityAcc.SqrMagnitude > 0f && startElapsed + 1e-7d < delay && endElapsed > delay + 1e-7d)
            {
                float preDt = (float)(delay - startElapsed);
                float postDt = (float)(endElapsed - delay);
                CombatVector3 preVel = ClampMaxSpeed(
                    ApplyDamping(state.Velocity + baseAcc * preDt, state.LinearDamping, preDt),
                    state.MaxSpeed);
                CombatVector3 midPos = state.Position + preVel * preDt;
                if (state.SpaceMode == CombatSpaceMode.Planar2D) midPos = midPos.ProjectPlanar2D();

                CombatVector3 postVel = ClampMaxSpeed(
                    ApplyDamping(preVel + (baseAcc + gravityAcc) * postDt, state.LinearDamping, postDt),
                    state.MaxSpeed);
                CombatVector3 nextPosSplit = midPos + postVel * postDt;
                if (state.SpaceMode == CombatSpaceMode.Planar2D) nextPosSplit = nextPosSplit.ProjectPlanar2D();
                CombatQuaternion rotSplit = postVel.SqrMagnitude > 1e-8f
                    ? ProjectileMotionState.ComputeFacingRotation(state.SpaceMode, postVel)
                    : (preVel.SqrMagnitude > 1e-8f
                        ? ProjectileMotionState.ComputeFacingRotation(state.SpaceMode, preVel)
                        : state.Rotation);
                return new ProjectileMotionStepResult(nextPosSplit, postVel, rotSplit);
            }

            bool gravityActive = startElapsed + 1e-7d >= delay;
            CombatVector3 deltaV = (gravityActive ? (baseAcc + gravityAcc) : baseAcc) * dt;
            CombatVector3 vel = ApplyDamping(state.Velocity + deltaV, state.LinearDamping, dt);
            vel = ClampMaxSpeed(vel, state.MaxSpeed);
            CombatVector3 nextPos = state.Position + vel * dt;
            if (state.SpaceMode == CombatSpaceMode.Planar2D) nextPos = nextPos.ProjectPlanar2D();
            CombatQuaternion rot = vel.SqrMagnitude > 1e-8f
                ? ProjectileMotionState.ComputeFacingRotation(state.SpaceMode, vel)
                : state.Rotation;
            return new ProjectileMotionStepResult(nextPos, vel, rot);
        }

        private static ProjectileMotionStepResult EvaluateParabola(in ProjectileMotionState state, float dt)
        {
            float duration = state.ParabolaDuration > 1e-4f ? state.ParabolaDuration : 1f;
            float nextElapsed = state.ElapsedSeconds + dt;
            float t = Math.Min(1f, Math.Max(0f, nextElapsed / duration));

            CombatVector3 linear = CombatVector3.Lerp(state.ParabolaStart, state.ParabolaEnd, t);
            float arcOffset = 4f * state.ParabolaHeight * t * (1f - t);
            CombatVector3 nextPos = new(linear.X, linear.Y + arcOffset, state.SpaceMode == CombatSpaceMode.Planar2D ? 0f : linear.Z);
            CombatVector3 vel = (nextPos - state.Position) * (1f / dt);
            CombatQuaternion rot = vel.SqrMagnitude > 1e-8f
                ? ProjectileMotionState.ComputeFacingRotation(state.SpaceMode, vel)
                : state.Rotation;
            return new ProjectileMotionStepResult(nextPos, vel, rot, reachedEndpoint: t >= 1f);
        }

        private static ProjectileMotionStepResult EvaluateHoming(in ProjectileMotionState state, float dt)
        {
            CombatVector3 vel = state.Velocity;
            if (state.SpaceMode == CombatSpaceMode.Planar2D) vel = vel.ProjectPlanar2D();
            float speed = vel.Magnitude;
            if (speed <= 1e-5f) speed = state.Speed > 0f ? state.Speed : 1f;

            if (state.HasTarget && state.TargetPosition.IsFinite)
            {
                CombatVector3 toTarget = state.TargetPosition - state.Position;
                if (state.SpaceMode == CombatSpaceMode.Planar2D) toTarget = toTarget.ProjectPlanar2D();
                if (toTarget.SqrMagnitude > 1e-6f)
                {
                    CombatVector3 desiredDir = toTarget.Normalized;
                    CombatVector3 currentDir = vel.SqrMagnitude > 1e-6f ? vel.Normalized : desiredDir;
                    float maxStepDeg = state.TurnRateDegreesPerSecond > 0f ? state.TurnRateDegreesPerSecond * dt : 360f;
                    CombatVector3 steeredDir = RotateTowardsDirection(currentDir, desiredDir, maxStepDeg, state.SpaceMode);
                    vel = steeredDir * speed;
                }
            }

            vel = ClampMaxSpeed(vel, state.MaxSpeed);
            CombatVector3 nextPos = state.Position + vel * dt;
            if (state.SpaceMode == CombatSpaceMode.Planar2D) nextPos = nextPos.ProjectPlanar2D();
            CombatQuaternion rot = vel.SqrMagnitude > 1e-8f
                ? ProjectileMotionState.ComputeFacingRotation(state.SpaceMode, vel)
                : state.Rotation;
            return new ProjectileMotionStepResult(nextPos, vel, rot);
        }

        private static ProjectileMotionStepResult EvaluateFollowAnchor(
            in ProjectileMotionState state,
            float dt,
            bool hasLiveAnchor,
            in CombatVector3 anchorPos,
            in CombatQuaternion anchorRot)
        {
            if (!hasLiveAnchor)
                return new ProjectileMotionStepResult(state.Position, CombatVector3.Zero, state.Rotation);

            CombatVector3 offset = state.AnchorLocalOffset;
            if (state.MirrorAnchorWithFacing && state.AnchorFacing < 0)
                offset = new CombatVector3(-offset.X, offset.Y, offset.Z);

            CombatVector3 nextPos = anchorPos + anchorRot.Rotate(offset);
            if (state.SpaceMode == CombatSpaceMode.Planar2D) nextPos = nextPos.ProjectPlanar2D();
            CombatVector3 vel = (nextPos - state.Position) * (1f / dt);
            return new ProjectileMotionStepResult(nextPos, vel, anchorRot.Normalized);
        }

        private static CombatVector3 ApplyDamping(in CombatVector3 vel, float damping, float dt)
        {
            if (damping <= 0f) return vel;
            float factor = Math.Max(0f, 1f - damping * dt);
            return vel * factor;
        }

        private static CombatVector3 ClampMaxSpeed(in CombatVector3 vel, float maxSpeed)
        {
            if (maxSpeed <= 0f) return vel;
            float sqr = vel.SqrMagnitude;
            if (sqr > maxSpeed * maxSpeed)
                return vel.Normalized * maxSpeed;
            return vel;
        }

        private static CombatVector3 RotateTowardsDirection(
            in CombatVector3 current,
            in CombatVector3 target,
            float maxDegrees,
            CombatSpaceMode spaceMode)
        {
            float dot = Math.Max(-1f, Math.Min(1f, CombatVector3.Dot(current, target)));
            float angleDeg = (float)(Math.Acos(dot) * (180d / Math.PI));
            if (angleDeg <= maxDegrees || angleDeg <= 1e-4f)
                return target;

            CombatVector3 axis = CombatVector3.Cross(current, target);
            if (axis.SqrMagnitude <= 1e-8f)
            {
                if (spaceMode == CombatSpaceMode.Planar2D)
                {
                    axis = CombatVector3.Forward;
                }
                else
                {
                    // Pick a guaranteed non-parallel basis so +Y -> -Y anti-parallel homing always turns cleanly.
                    CombatVector3 basis = Math.Abs(current.Y) < 0.9f ? CombatVector3.Up : CombatVector3.Right;
                    axis = CombatVector3.Cross(current, basis).Normalized;
                }
            }
            else
            {
                axis = axis.Normalized;
            }

            return CombatQuaternion.FromAngleAxis(maxDegrees, axis).Rotate(current).Normalized;
        }
    }

    /// <summary>
    /// Pure C# 2D/3D-neutral deterministic projectile simulation kernel built on <c>ZeroEngine.Combat.Core</c>.
    /// Supports fixed-step swept queries, bounded post-bounce/post-reflect sub-stepping, pierce, terrain bounce,
    /// parry (Destroy/Reflect/Survive/Unparryable), lifecycle-qualified continuous damage deduplication,
    /// and wire-friendly snapshots. Zero Unity, Odin, DOTween, or Multiplayer dependencies.
    /// </summary>
    public sealed class ProjectileKernel
    {
        private const int MaxCollisionSubSteps = 4;
        private const float SeparationEpsilon = 0.005f;
        private const double TimeEpsilon = 1e-6d;

        private sealed class SweepHitComparer : IComparer<ProjectileSweepHit>
        {
            public static readonly SweepHitComparer Instance = new();

            public int Compare(ProjectileSweepHit x, ProjectileSweepHit y)
            {
                int fracCmp = x.Fraction.CompareTo(y.Fraction);
                if (fracCmp != 0) return fracCmp;

                int parryCmp = y.IsParryWindow.CompareTo(x.IsParryWindow);
                if (parryCmp != 0) return parryCmp;

                int terrainCmp = x.IsTerrain.CompareTo(y.IsTerrain);
                if (terrainCmp != 0) return terrainCmp;

                return x.Target.ActorId.Value.CompareTo(y.Target.ActorId.Value);
            }
        }

        private readonly CombatFeedbackIdGenerator feedbackGenerator;
        private readonly bool ownsFeedbackGenerator;
        private readonly HashSet<CombatActorLifetime> hitTargets = new();
        private readonly HashSet<CombatActorLifetime> parriedTargets = new();
        private readonly Dictionary<CombatActorLifetime, double> continuousLastHitTimes = new();
        private readonly List<ProjectileSweepHit> scratchHits = new(16);

        private ProjectileSpec spec;
        private ProjectileMotionState motion;
        private AttackAttribution attribution;
        private int piercesRemaining;
        private int bouncesRemaining;
        private int windowVersion;
        private uint epoch = 1u;
        private uint revision = 1u;
        private uint lastSampleTick;
        private double elapsedSecondsExact;
        private CombatFeedbackId currentFeedbackId;

        public ProjectileKernel(CombatFeedbackIdGenerator sharedFeedbackGenerator = null)
        {
            ownsFeedbackGenerator = sharedFeedbackGenerator == null;
            feedbackGenerator = sharedFeedbackGenerator ?? new CombatFeedbackIdGenerator();
        }

        public bool IsAlive { get; private set; }
        public ProjectileTerminalReason TerminalReason { get; private set; }
        public uint ProjectileId => spec.ProjectileId;
        public uint Generation => spec.Generation;
        public AttackAttribution Attribution => attribution;
        public ProjectileMotionState Motion => motion;
        public int PiercesRemaining => piercesRemaining;
        public int BouncesRemaining => bouncesRemaining;

        public void Spawn(in ProjectileSpec spawnSpec, uint startTick = 0u, uint currentEpoch = 1u)
        {
            spec = spawnSpec;
            if (spec.Generation == 0u) spec.Generation = 1u;
            if (spec.BounceRestitution <= 0f) spec.BounceRestitution = 1f;
            if (spec.ReflectedSpeedMultiplier <= 0f) spec.ReflectedSpeedMultiplier = 1f;
            if (spec.ContinuousInterval <= 0f) spec.ContinuousInterval = HitboxActivationState.MinContinuousInterval;

            motion = spec.InitialMotion;
            motion.SpaceMode = spec.SpaceMode;
            motion.ElapsedSeconds = 0f;
            elapsedSecondsExact = 0d;
            attribution = spec.Attribution;
            piercesRemaining = Math.Max(0, spec.MaxPierceCount);
            bouncesRemaining = Math.Max(0, spec.MaxBounceCount);
            epoch = currentEpoch == 0u ? 1u : currentEpoch;
            revision = 1u;
            windowVersion++;
            lastSampleTick = startTick;
            IsAlive = true;
            TerminalReason = ProjectileTerminalReason.None;

            hitTargets.Clear();
            parriedTargets.Clear();
            continuousLastHitTimes.Clear();

            if (ownsFeedbackGenerator)
                feedbackGenerator.ResetToUniqueBlock();
            currentFeedbackId = feedbackGenerator.CreateAttack(spec.IsContinuous);
        }

        public void SetHomingTarget(bool hasTarget, in CombatVector3 targetPosition)
        {
            motion.HasTarget = hasTarget && targetPosition.IsFinite;
            if (motion.HasTarget)
                motion.TargetPosition = spec.SpaceMode == CombatSpaceMode.Planar2D
                    ? targetPosition.ProjectPlanar2D()
                    : targetPosition;
        }

        public void Cancel()
        {
            if (!IsAlive) return;
            Terminate(ProjectileTerminalReason.Cancelled);
        }

        public void Step(
            float dt,
            uint currentTick,
            IProjectileQuery query,
            IProjectileMotion motionEvaluator = null,
            bool hasLiveAnchor = false,
            CombatVector3 anchorPos = default,
            CombatQuaternion anchorRot = default,
            List<ProjectileHitEvent> outHits = null,
            List<ProjectileParryEvent> outParries = null,
            List<ProjectileBounceEvent> outBounces = null)
        {
            if (!IsAlive || !CombatVector3.IsFiniteScalar(dt) || dt <= 0f)
                return;

            lastSampleTick = currentTick;
            var evaluator = motionEvaluator ?? DefaultProjectileMotion.Instance;

            // Clamp step to remaining lifetime in double precision so standard fixed-step sequences
            // (e.g. 180 x 1f/60f == 3s) expire on their exact final tick without stretching an extra frame.
            double remainingDtDbl = dt;
            bool expiresAfterStep = false;
            if (spec.MaxLifetimeSeconds > 0f)
            {
                double timeLeft = Math.Max(0d, (double)spec.MaxLifetimeSeconds - elapsedSecondsExact);
                double stepEps = Math.Min(1e-6d, remainingDtDbl * 1e-4d);
                if (remainingDtDbl + stepEps >= timeLeft)
                {
                    remainingDtDbl = timeLeft;
                    expiresAfterStep = true;
                }
            }

            if (remainingDtDbl <= 1e-7d)
            {
                if (expiresAfterStep)
                    Terminate(ProjectileTerminalReason.LifetimeExpired);
                return;
            }

            var truncationStatus = query as IQueryTruncationStatus;
            int collisionSubSteps = 0;
            int totalSubSteps = 0;
            const int maxTotalSubSteps = MaxCollisionSubSteps + 2;
            while (collisionSubSteps < MaxCollisionSubSteps
                   && totalSubSteps < maxTotalSubSteps
                   && IsAlive
                   && remainingDtDbl > 1e-7d)
            {
                totalSubSteps++;
                double subDtDbl = remainingDtDbl;
                bool splitAtGravityDelay = false;
                if (motion.Kind == ProjectileMotionKind.Gravity && motion.GravityDelaySeconds > 0f)
                {
                    CombatVector3 effectiveGravity = motion.SpaceMode == CombatSpaceMode.Planar2D
                        ? motion.Gravity.ProjectPlanar2D()
                        : motion.Gravity;
                    double delay = motion.GravityDelaySeconds;
                    if (effectiveGravity.SqrMagnitude > 0f
                        && elapsedSecondsExact + 1e-7d < delay
                        && elapsedSecondsExact + subDtDbl > delay + 1e-7d)
                    {
                        subDtDbl = delay - elapsedSecondsExact;
                        splitAtGravityDelay = true;
                    }
                }
                float subDt = (float)subDtDbl;
                CombatVector3 startPos = motion.Position;
                ProjectileMotionStepResult stepResult = evaluator.Evaluate(motion, subDt, hasLiveAnchor, anchorPos, anchorRot);
                CombatVector3 endPos = stepResult.NextPosition;
                CombatVector3 displacement = endPos - startPos;
                float distance = displacement.Magnitude;
                CombatVector3 sweepDir = distance > 1e-6f
                    ? displacement * (1f / distance)
                    : (stepResult.NextVelocity.SqrMagnitude > 1e-6f ? stepResult.NextVelocity.Normalized : CombatVector3.Right);

                bool restartedSubStep = false;
                bool sweepTruncated = false;

                if (query != null)
                {
                    scratchHits.Clear();
                    var sweepReq = new ProjectileSweepRequest
                    {
                        SpaceMode = spec.SpaceMode,
                        Start = startPos,
                        End = endPos,
                        Direction = sweepDir,
                        Distance = distance,
                        Radius = Math.Max(0f, spec.Radius),
                        HalfExtents = spec.HalfExtents,
                        Rotation = stepResult.NextRotation,
                        OwnerLifetime = attribution.SourceActor
                    };
                    query.Sweep(sweepReq, scratchHits);
                    sweepTruncated = truncationStatus != null && truncationStatus.LastQueryTruncated;

                    // When the sweep saturated hard buffer capacity, a closer blocking wall or parry along the path
                    // could have been omitted; conservatively skip all unverified hits/bounces/reflects for this step
                    // and hold position at startPos so the projectile can never tunnel past an unseen wall.
                    if (!sweepTruncated)
                    {
                    if (scratchHits.Count > 1)
                        scratchHits.Sort(SweepHitComparer.Instance);

                    for (int i = 0; i < scratchHits.Count && IsAlive; i++)
                    {
                        var hit = scratchHits[i];
                        float clampedFraction = Math.Max(0f, Math.Min(1f, hit.Fraction));
                        CombatVector3 centerAtHit = CombatVector3.Lerp(startPos, endPos, clampedFraction);

                        if (hit.IsTerrain)
                        {
                            double consumedDtDbl = subDtDbl * clampedFraction;
                            float consumedDt = (float)consumedDtDbl;
                            // Evaluate velocity AT impact time (consumedDt), never full remainingDt,
                            // so acceleration/gravity is not double-integrated across the post-bounce sub-step.
                            CombatVector3 incomingVel = consumedDt > 1e-6f
                                ? evaluator.Evaluate(motion, consumedDt, hasLiveAnchor, anchorPos, anchorRot).NextVelocity
                                : motion.Velocity;
                            elapsedSecondsExact += consumedDtDbl;
                            motion.ElapsedSeconds = (float)elapsedSecondsExact;

                            if (bouncesRemaining > 0)
                            {
                                bouncesRemaining--;
                                CombatVector3 normal = hit.Normal.IsFinite && hit.Normal.SqrMagnitude > 1e-6f
                                    ? hit.Normal.Normalized
                                    : -sweepDir;
                                float vn = CombatVector3.Dot(incomingVel, normal);
                                CombatVector3 reflectedVel = (incomingVel - 2f * vn * normal) * spec.BounceRestitution;
                                if (spec.SpaceMode == CombatSpaceMode.Planar2D)
                                    reflectedVel = reflectedVel.ProjectPlanar2D();

                                // Place projectile center at swept center + separation margin (never at surface contact point!).
                                motion.Position = centerAtHit + normal * SeparationEpsilon;
                                motion.Velocity = reflectedVel;
                                motion.Rotation = ProjectileMotionState.ComputeFacingRotation(spec.SpaceMode, reflectedVel);
                                ReleaseConstrainedMotionToFreeFlight();
                                revision++;

                                outBounces?.Add(new ProjectileBounceEvent(
                                    spec.ProjectileId, spec.Generation, hit.Point, normal, reflectedVel, bouncesRemaining));

                                remainingDtDbl -= consumedDtDbl;
                                restartedSubStep = true;
                                break;
                            }

                            motion.Position = centerAtHit;
                            motion.Velocity = CombatVector3.Zero;
                            Terminate(ProjectileTerminalReason.HitTerrain);
                            return;
                        }

                        if (!attribution.CanHit(hit.Target, hit.TargetTeamId, hit.TargetOwner))
                            continue;

                        if (hit.IsParryWindow)
                        {
                            if (spec.ParryBehavior == ProjectileParryBehavior.Unparryable)
                                continue;
                            if (parriedTargets.Contains(hit.Target))
                                continue;

                            parriedTargets.Add(hit.Target);

                            if (spec.ParryBehavior == ProjectileParryBehavior.Reflect)
                            {
                                double consumedDtDbl = subDtDbl * clampedFraction;
                                float consumedDt = (float)consumedDtDbl;
                                CombatVector3 incomingVel = consumedDt > 1e-6f
                                    ? evaluator.Evaluate(motion, consumedDt, hasLiveAnchor, anchorPos, anchorRot).NextVelocity
                                    : motion.Velocity;
                                elapsedSecondsExact += consumedDtDbl;
                                motion.ElapsedSeconds = (float)elapsedSecondsExact;

                                CombatActorLifetime prevAttacker = attribution.SourceActor;
                                attribution = attribution.CreateReflected(hit.Target, hit.TargetTeamId);
                                CombatVector3 reflectedVel = -incomingVel * spec.ReflectedSpeedMultiplier;
                                if (spec.SpaceMode == CombatSpaceMode.Planar2D)
                                    reflectedVel = reflectedVel.ProjectPlanar2D();
                                CombatVector3 sepNormal = reflectedVel.SqrMagnitude > 1e-6f
                                    ? reflectedVel.Normalized
                                    : (hit.Normal.IsFinite && hit.Normal.SqrMagnitude > 1e-6f ? hit.Normal.Normalized : -sweepDir);

                                motion.Position = centerAtHit + sepNormal * SeparationEpsilon;
                                motion.Velocity = reflectedVel;
                                motion.Rotation = ProjectileMotionState.ComputeFacingRotation(spec.SpaceMode, reflectedVel);
                                ReleaseConstrainedMotionToFreeFlight();
                                hitTargets.Clear();
                                parriedTargets.Clear();
                                continuousLastHitTimes.Clear();
                                windowVersion++;
                                currentFeedbackId = feedbackGenerator.CreateAttack(spec.IsContinuous);
                                revision++;

                                outParries?.Add(new ProjectileParryEvent(
                                    spec.ProjectileId, spec.Generation, hit.Target, prevAttacker,
                                    hit.DefenderParryKind, ProjectileParryBehavior.Reflect, hit.Point, reflectedVel));

                                remainingDtDbl -= consumedDtDbl;
                                restartedSubStep = true;
                                break;
                            }

                            outParries?.Add(new ProjectileParryEvent(
                                spec.ProjectileId, spec.Generation, hit.Target, attribution.SourceActor,
                                hit.DefenderParryKind, spec.ParryBehavior, hit.Point, CombatVector3.Zero));

                            if (spec.ParryBehavior == ProjectileParryBehavior.Destroy)
                            {
                                elapsedSecondsExact += subDtDbl * clampedFraction;
                                motion.ElapsedSeconds = (float)elapsedSecondsExact;
                                motion.Position = centerAtHit;
                                Terminate(ProjectileTerminalReason.ParriedDestroyed);
                                return;
                            }
                            continue;
                        }

                        // If the sweep saturated hard buffer capacity, conservatively skip unverified damage hits
                        // because an earlier wall or defender parry window could have been dropped.
                        if (sweepTruncated)
                            continue;

                        // Hurtbox admission (lifecycle-qualified for both single-hit and continuous cadence!)
                        if (parriedTargets.Contains(hit.Target))
                            continue;

                        double hitTime = elapsedSecondsExact + subDtDbl * clampedFraction;
                        if (spec.IsContinuous)
                        {
                            if (!TryAdmitContinuousTarget(hit.Target, hitTime))
                                continue;
                            currentFeedbackId = feedbackGenerator.NextPulse(currentFeedbackId);
                        }
                        else
                        {
                            if (!hitTargets.Add(hit.Target))
                                continue;
                        }

                        var attackGeo = AttackGeometry.Create(
                            spec.SpaceMode,
                            attackOrigin: startPos,
                            approachDirection: sweepDir,
                            hitPoint: hit.Point,
                            hitNormal: hit.Normal);

                        var attackId = new AttackIdentity(
                            currentFeedbackId.AttackId,
                            windowVersion,
                            spec.EmitterId,
                            spec.ProjectileId,
                            0,
                            spec.Generation);

                        outHits?.Add(new ProjectileHitEvent(
                            spec.ProjectileId,
                            spec.Generation,
                            attribution,
                            attackGeo,
                            attackId,
                            hit.Target,
                            currentFeedbackId));

                        if (!spec.IsContinuous)
                        {
                            if (piercesRemaining > 0)
                            {
                                piercesRemaining--;
                            }
                            else
                            {
                                elapsedSecondsExact += subDtDbl * clampedFraction;
                                motion.ElapsedSeconds = (float)elapsedSecondsExact;
                                motion.Position = centerAtHit;
                                Terminate(ProjectileTerminalReason.HitTargetLimit);
                                return;
                            }
                        }
                    }
                    }
                }

                if (!IsAlive)
                    return;

                if (!restartedSubStep)
                {
                    if (!sweepTruncated)
                    {
                        elapsedSecondsExact += subDtDbl;
                        motion.ElapsedSeconds = (float)elapsedSecondsExact;
                        remainingDtDbl -= subDtDbl;
                        if (remainingDtDbl <= 1e-7d)
                            remainingDtDbl = 0d;

                        motion.Position = stepResult.NextPosition;
                        motion.Velocity = stepResult.NextVelocity;
                        motion.Rotation = stepResult.NextRotation;
                        revision++;
                    }
                    else
                    {
                        // If the sweep saturated hard capacity, hold position at startPos so the projectile cannot tunnel
                        // past an unseen wall, while consuming the full remaining step.
                        elapsedSecondsExact += remainingDtDbl;
                        motion.ElapsedSeconds = (float)elapsedSecondsExact;
                        remainingDtDbl = 0d;
                        revision++;
                    }

                    if (stepResult.ReachedEndpoint)
                    {
                        Terminate(ProjectileTerminalReason.LifetimeExpired);
                        return;
                    }
                }

                // Collision-free advancement to the one-time gravity-delay boundary must not consume collision substep budget.
                if (restartedSubStep || !splitAtGravityDelay)
                    collisionSubSteps++;
            }

            // Consume any leftover step tail if MaxCollisionSubSteps was exhausted so lifetime never stretches across ticks.
            if (IsAlive && remainingDtDbl > 1e-7d)
            {
                elapsedSecondsExact += remainingDtDbl;
                motion.ElapsedSeconds = (float)elapsedSecondsExact;
                remainingDtDbl = 0d;
            }

            if (IsAlive && expiresAfterStep)
                Terminate(ProjectileTerminalReason.LifetimeExpired);
        }

        private void ReleaseConstrainedMotionToFreeFlight()
        {
            motion.HasTarget = false;
            if (motion.Kind is ProjectileMotionKind.Parabola or ProjectileMotionKind.FollowAnchor or ProjectileMotionKind.Homing)
            {
                motion.Kind = ProjectileMotionKind.Linear;
                motion.Speed = motion.Velocity.Magnitude;
            }
        }

        private bool TryAdmitContinuousTarget(in CombatActorLifetime target, double nowSeconds)
        {
            if (!target.IsValid) return false;
            if (continuousLastHitTimes.TryGetValue(target, out double prev))
            {
                double delta = nowSeconds - prev;
                if (delta < 0d || delta + TimeEpsilon < spec.ContinuousInterval)
                    return false;
            }
            continuousLastHitTimes[target] = nowSeconds;
            return true;
        }

        public ProjectileStateSnapshot CaptureSnapshot() => new()
        {
            Epoch = epoch,
            Revision = revision,
            ProjectileId = spec.ProjectileId,
            Generation = spec.Generation,
            SampleTick = lastSampleTick,
            SpaceMode = spec.SpaceMode,
            Attribution = attribution,
            Motion = motion,
            IsAlive = IsAlive,
            TerminalReason = TerminalReason,
            PiercesRemaining = piercesRemaining,
            BouncesRemaining = bouncesRemaining,
            VisualRecipe = spec.VisualRecipe ?? string.Empty
        };

        private void Terminate(ProjectileTerminalReason reason)
        {
            IsAlive = false;
            TerminalReason = reason;
            revision++;
        }
    }
}
