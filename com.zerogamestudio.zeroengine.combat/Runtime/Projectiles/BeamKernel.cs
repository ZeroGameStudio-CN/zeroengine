using System;
using System.Collections.Generic;
using ZeroEngine.Combat.Core;

namespace ZeroEngine.Combat.Projectiles
{
    /// <summary>
    /// Owner-, cast-, and generation-qualified cross-axis cooldown key ensuring a target standing at a multi-axis
    /// intersection (e.g. CrossLaser) is hit once per cadence interval while concurrent Bosses, independent casts,
    /// or newer generations never collide or pollute each other.
    /// </summary>
    public readonly struct BeamSharedCooldownKey : IEquatable<BeamSharedCooldownKey>
    {
        public readonly CombatActorLifetime OwnerLifetime;
        public readonly uint CastId;
        public readonly uint CastGeneration;
        public readonly int CooldownGroup;
        public readonly int WindowVersion;
        public readonly CombatActorLifetime Target;

        public BeamSharedCooldownKey(
            CombatActorLifetime ownerLifetime,
            uint castId,
            uint castGeneration,
            int cooldownGroup,
            int windowVersion,
            CombatActorLifetime target)
        {
            OwnerLifetime = ownerLifetime;
            CastId = castId;
            CastGeneration = castGeneration;
            CooldownGroup = cooldownGroup;
            WindowVersion = windowVersion;
            Target = target;
        }

        public bool Equals(BeamSharedCooldownKey other) =>
            OwnerLifetime == other.OwnerLifetime &&
            CastId == other.CastId &&
            CastGeneration == other.CastGeneration &&
            CooldownGroup == other.CooldownGroup &&
            WindowVersion == other.WindowVersion &&
            Target == other.Target;

        public override bool Equals(object obj) => obj is BeamSharedCooldownKey other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = OwnerLifetime.GetHashCode();
                hash = (hash * 397) ^ (int)CastId;
                hash = (hash * 397) ^ (int)CastGeneration;
                hash = (hash * 397) ^ CooldownGroup;
                hash = (hash * 397) ^ WindowVersion;
                hash = (hash * 397) ^ Target.GetHashCode();
                return hash;
            }
        }
    }

    /// <summary>
    /// Host-side owner-, cast-, and generation-owned cross-axis arbitration table for continuous beams.
    /// Tracks per-target cadence and parried exclusions across sibling axes of the same owner's cast generation.
    /// </summary>
    public sealed class BeamSharedCooldownArbiter
    {
        private const double TimeEpsilon = 1e-6d;
        private readonly Dictionary<BeamSharedCooldownKey, double> lastHitTimes = new();
        private readonly HashSet<(CombatActorLifetime OwnerLifetime, uint CastId, uint CastGeneration, CombatActorLifetime Target)> parriedTargets = new();
        private readonly List<BeamSharedCooldownKey> scratchCooldownKeys = new(16);
        private readonly List<(CombatActorLifetime OwnerLifetime, uint CastId, uint CastGeneration, CombatActorLifetime Target)> scratchParryKeys = new(8);

        public bool IsParried(in CombatActorLifetime ownerLifetime, uint castId, uint castGeneration, in CombatActorLifetime target) =>
            parriedTargets.Contains((ownerLifetime, castId, castGeneration, target));

        public void MarkParried(in CombatActorLifetime ownerLifetime, uint castId, uint castGeneration, in CombatActorLifetime target)
        {
            if (castId != 0u && castGeneration != 0u && target.IsValid)
                parriedTargets.Add((ownerLifetime, castId, castGeneration, target));
        }

        public bool TryAdmit(
            in CombatActorLifetime ownerLifetime,
            uint castId,
            uint castGeneration,
            int cooldownGroup,
            int windowVersion,
            in CombatActorLifetime target,
            double nowSeconds,
            double intervalSeconds)
        {
            if (castId == 0u || castGeneration == 0u || !target.IsValid || !CombatVector3.IsFiniteScalar(nowSeconds))
                return false;
            if (parriedTargets.Contains((ownerLifetime, castId, castGeneration, target)))
                return false;

            double safeInterval = CombatVector3.IsFiniteScalar(intervalSeconds) && intervalSeconds > 0d
                ? intervalSeconds
                : HitboxActivationState.MinContinuousInterval;

            var key = new BeamSharedCooldownKey(ownerLifetime, castId, castGeneration, cooldownGroup, windowVersion, target);
            if (lastHitTimes.TryGetValue(key, out double previous))
            {
                double delta = nowSeconds - previous;
                if (delta < 0d || delta + TimeEpsilon < safeInterval)
                    return false;
            }

            lastHitTimes[key] = nowSeconds;
            return true;
        }

        public void ClearCast(in CombatActorLifetime ownerLifetime, uint castId, uint castGeneration)
        {
            if (castId == 0u || castGeneration == 0u) return;

            scratchCooldownKeys.Clear();
            foreach (var key in lastHitTimes.Keys)
                if (key.OwnerLifetime == ownerLifetime && key.CastId == castId && key.CastGeneration == castGeneration)
                    scratchCooldownKeys.Add(key);
            for (int i = 0; i < scratchCooldownKeys.Count; i++)
                lastHitTimes.Remove(scratchCooldownKeys[i]);
            scratchCooldownKeys.Clear();

            scratchParryKeys.Clear();
            foreach (var entry in parriedTargets)
                if (entry.OwnerLifetime == ownerLifetime && entry.CastId == castId && entry.CastGeneration == castGeneration)
                    scratchParryKeys.Add(entry);
            for (int i = 0; i < scratchParryKeys.Count; i++)
                parriedTargets.Remove(scratchParryKeys[i]);
            scratchParryKeys.Clear();
        }

        public void ClearOwner(in CombatActorLifetime ownerLifetime)
        {
            if (!ownerLifetime.IsValid) return;

            scratchCooldownKeys.Clear();
            foreach (var key in lastHitTimes.Keys)
                if (key.OwnerLifetime == ownerLifetime)
                    scratchCooldownKeys.Add(key);
            for (int i = 0; i < scratchCooldownKeys.Count; i++)
                lastHitTimes.Remove(scratchCooldownKeys[i]);
            scratchCooldownKeys.Clear();

            scratchParryKeys.Clear();
            foreach (var entry in parriedTargets)
                if (entry.OwnerLifetime == ownerLifetime)
                    scratchParryKeys.Add(entry);
            for (int i = 0; i < scratchParryKeys.Count; i++)
                parriedTargets.Remove(scratchParryKeys[i]);
            scratchParryKeys.Clear();
        }

        public void ClearAll()
        {
            lastHitTimes.Clear();
            parriedTargets.Clear();
        }
    }

    public struct BeamCastSpec
    {
        public uint CastId;
        public uint Generation;
        public CombatSpaceMode SpaceMode;
        public AttackAttribution Attribution;
        public BeamParryBehavior ParryBehavior;
        public BeamPoseBindingMode BindingMode;
        public float AnticipationDuration;
        public float ActiveDuration;
        public float ExtinguishDuration;
        public float MaxLength;
        public float Width;
        public bool RadiateFromCenter;
        public bool ClipToSurface;
        public BeamSurfaceClipPolicy SurfaceClipPolicy;
        public bool IgnoreOwnerSurfaces;
        public float ContinuousInterval;
        public int CooldownGroup;
        public byte AxisCount;
        public float AxisStepDegrees;
        public CombatVector3 LocalOffset;
        public CombatVector3 LocalPlaneNormal;
        public string AnchorSlotId;
        public string VisualRecipe;
        public ulong EmitterId;

        public static BeamCastSpec CreateCrossLaser2D(
            uint castId,
            uint generation,
            AttackAttribution attribution,
            float anticipationDuration,
            float activeDuration,
            float maxLength,
            float width,
            float continuousInterval,
            BeamPoseBindingMode bindingMode = BeamPoseBindingMode.FollowAnchorPose,
            BeamParryBehavior parryBehavior = BeamParryBehavior.Survive,
            string anchorSlotId = "",
            string visualRecipe = "",
            BeamSurfaceClipPolicy surfaceClipPolicy = BeamSurfaceClipPolicy.StaticTerrainOnly,
            bool ignoreOwnerSurfaces = true) => new()
        {
            CastId = castId,
            Generation = generation == 0u ? 1u : generation,
            SpaceMode = CombatSpaceMode.Planar2D,
            Attribution = attribution,
            ParryBehavior = parryBehavior,
            BindingMode = bindingMode,
            AnticipationDuration = Math.Max(0f, anticipationDuration),
            ActiveDuration = Math.Max(0.01f, activeDuration),
            ExtinguishDuration = 0.15f,
            MaxLength = Math.Max(0.5f, maxLength),
            Width = Math.Max(0.05f, width),
            RadiateFromCenter = true,
            ClipToSurface = true,
            SurfaceClipPolicy = surfaceClipPolicy,
            IgnoreOwnerSurfaces = ignoreOwnerSurfaces,
            ContinuousInterval = Math.Max(HitboxActivationState.MinContinuousInterval, continuousInterval),
            CooldownGroup = 0,
            AxisCount = 2,
            AxisStepDegrees = 90f,
            LocalOffset = CombatVector3.Zero,
            LocalPlaneNormal = CombatVector3.Forward,
            AnchorSlotId = anchorSlotId ?? string.Empty,
            VisualRecipe = visualRecipe ?? string.Empty
        };
    }

    /// <summary>
    /// Pure C# 2D/3D-neutral continuous beam kernel supporting single or multi-axis casts (e.g. CrossLaser),
    /// unified telegraph/active pose binding, authoritative terrain clipping, multi-phase step interval resolution,
    /// same-tick cross-axis hit/parry arbitration, and wire-friendly <see cref="BeamStateSnapshot"/> capture.
    /// </summary>
    public sealed class BeamKernel
    {
        private const float MinEffectiveClipLength = 1e-4f;

        private sealed class AxisState
        {
            public byte AxisId;
            public BeamPoseBinding PoseBinding;
            public BeamGeometry Geometry;
            public uint Revision;
        }

        private struct CollectedCandidate
        {
            public byte AxisId;
            public BeamGeometry Geometry;
            public BeamTargetCandidate Candidate;
        }

        private sealed class CandidateComparer : IComparer<CollectedCandidate>
        {
            public static readonly CandidateComparer Instance = new();

            public int Compare(CollectedCandidate x, CollectedCandidate y)
            {
                int parryCmp = y.Candidate.IsParryWindow.CompareTo(x.Candidate.IsParryWindow);
                if (parryCmp != 0) return parryCmp;

                int distCmp = x.Candidate.DistanceAlongBeam.CompareTo(y.Candidate.DistanceAlongBeam);
                if (distCmp != 0) return distCmp;

                int actorCmp = x.Candidate.Target.ActorId.Value.CompareTo(y.Candidate.Target.ActorId.Value);
                if (actorCmp != 0) return actorCmp;

                return x.AxisId.CompareTo(y.AxisId);
            }
        }

        private readonly BeamSharedCooldownArbiter cooldownArbiter;
        private readonly CombatFeedbackIdGenerator feedbackGenerator;
        private readonly bool ownsFeedbackGenerator;
        private readonly List<AxisState> axes = new(4);
        private readonly List<BeamTargetCandidate> scratchAxisCandidates = new(16);
        private readonly List<CollectedCandidate> scratchTickCandidates = new(32);

        private BeamCastSpec spec;
        private double phaseElapsed;
        private double activeTime;
        private uint phaseStartTick;
        private uint epoch = 1u;
        private uint authoritativeSequence;
        private uint castVersion;
        private float lastCapturedClockRate = float.NaN;
        private int windowVersion;
        private CombatFeedbackId currentFeedbackId;

        public BeamKernel(
            BeamSharedCooldownArbiter sharedCooldownArbiter = null,
            CombatFeedbackIdGenerator sharedFeedbackGenerator = null)
        {
            cooldownArbiter = sharedCooldownArbiter ?? new BeamSharedCooldownArbiter();
            ownsFeedbackGenerator = sharedFeedbackGenerator == null;
            feedbackGenerator = sharedFeedbackGenerator ?? new CombatFeedbackIdGenerator();
        }

        public BeamPhase Phase { get; private set; } = BeamPhase.Inactive;
        public uint CastId => spec.CastId;
        public uint Generation => spec.Generation;
        public int AxisCount => axes.Count;
        public bool IsAlive => Phase is BeamPhase.Telegraph or BeamPhase.Active or BeamPhase.Extinguishing;

        public void BeginCast(
            in BeamCastSpec castSpec,
            in CombatVector3 anchorPos,
            in CombatQuaternion anchorRot,
            uint startTick = 0u,
            uint currentEpoch = 1u)
        {
            if (spec.CastId != 0u && spec.Generation != 0u)
                cooldownArbiter.ClearCast(spec.Attribution.SourceActor, spec.CastId, spec.Generation);

            spec = castSpec;
            if (spec.Generation == 0u) spec.Generation = 1u;
            if (spec.AxisCount == 0) spec.AxisCount = 1;
            if (spec.MaxLength <= 0f) spec.MaxLength = 1f;
            if (spec.Width <= 0f) spec.Width = 0.25f;
            if (spec.ContinuousInterval <= 0f) spec.ContinuousInterval = HitboxActivationState.MinContinuousInterval;

            epoch = currentEpoch == 0u ? 1u : currentEpoch;
            authoritativeSequence = startTick != 0u ? startTick : NextSequence(authoritativeSequence);
            lastCapturedClockRate = float.NaN;
            phaseStartTick = startTick;
            phaseElapsed = 0d;
            activeTime = 0d;
            windowVersion++;
            unchecked { castVersion++; }

            // When no domain-shared generator was injected, allocate a block-bounded unique sequence (zero overflow/collision).
            if (ownsFeedbackGenerator)
                feedbackGenerator.ResetToUniqueBlock();
            currentFeedbackId = feedbackGenerator.CreateAttack(isContinuous: true);

            axes.Clear();
            var planeNormal = spec.SpaceMode == CombatSpaceMode.Planar2D
                ? CombatVector3.Forward
                : (spec.LocalPlaneNormal.IsFinite && spec.LocalPlaneNormal.SqrMagnitude > 1e-6f
                    ? spec.LocalPlaneNormal.Normalized
                    : CombatVector3.Up);

            for (byte i = 0; i < spec.AxisCount; i++)
            {
                float angle = i * spec.AxisStepDegrees;
                BeamPoseBinding binding = spec.SpaceMode == CombatSpaceMode.Planar2D
                    ? BeamPoseBinding.Create2D(spec.BindingMode, anchorPos, anchorRot, spec.LocalOffset, angle)
                    : BeamPoseBinding.Create3D(spec.BindingMode, anchorPos, anchorRot, spec.LocalOffset, angle, planeNormal);
                axes.Add(new AxisState
                {
                    AxisId = i,
                    PoseBinding = binding,
                    Revision = 1u
                });
            }

            Phase = spec.AnticipationDuration > 0f ? BeamPhase.Telegraph : BeamPhase.Active;
        }

        public void Cancel(uint currentTick = 0u)
        {
            if (spec.CastId != 0u && spec.Generation != 0u)
                cooldownArbiter.ClearCast(spec.Attribution.SourceActor, spec.CastId, spec.Generation);
            unchecked { castVersion++; }
            Phase = BeamPhase.Ended;
            phaseStartTick = currentTick;
            phaseElapsed = 0d;
            authoritativeSequence = currentTick != 0u ? currentTick : NextSequence(authoritativeSequence);
            BumpAllAxisRevisions();
        }

        /// <summary>
        /// Executes one authoritative fixed step across phase intervals so short Active windows
        /// (including windows shorter than a single dt) always execute geometry + hit/parry arbitration
        /// before transitioning to Extinguishing/Ended, and overflow time settles cleanly.
        /// </summary>
        public void Step(
            float dt,
            uint currentTick,
            bool hasLiveAnchor,
            in CombatVector3 anchorPos,
            in CombatQuaternion anchorRot,
            IBeamQuery query,
            List<BeamHitEvent> outHits = null,
            List<BeamParryEvent> outParries = null)
        {
            if (!IsAlive || !CombatVector3.IsFiniteScalar(dt) || dt < 0f)
                return;

            uint stepCastVersion = castVersion;
            authoritativeSequence = currentTick != 0u ? currentTick : NextSequence(authoritativeSequence);
            double remainingDt = dt;
            bool sampledActiveThisStep = false;

            // 1. Telegraph phase interval
            if (Phase == BeamPhase.Telegraph)
            {
                double timeToActive = Math.Max(0d, spec.AnticipationDuration - phaseElapsed);
                if (remainingDt < timeToActive)
                {
                    phaseElapsed += remainingDt;
                    remainingDt = 0d;
                    UpdateAllAxisGeometry(hasLiveAnchor, anchorPos, anchorRot, query, stepCastVersion);
                    return;
                }

                remainingDt -= timeToActive;
                Phase = BeamPhase.Active;
                phaseStartTick = currentTick;
                phaseElapsed = 0d;
                activeTime = 0d;
                BumpAllAxisRevisions();
            }

            // 2. Active phase interval (evaluate geometry + targets BEFORE expiring even if ActiveDuration <= remainingDt)
            if (Phase == BeamPhase.Active)
            {
                double activeSlice = spec.ActiveDuration > 0f
                    ? Math.Min(remainingDt, Math.Max(0d, spec.ActiveDuration - phaseElapsed))
                    : remainingDt;

                phaseElapsed += activeSlice;
                activeTime += activeSlice;
                remainingDt -= activeSlice;

                if (!UpdateAllAxisGeometry(hasLiveAnchor, anchorPos, anchorRot, query, stepCastVersion)
                    || Phase != BeamPhase.Active
                    || castVersion != stepCastVersion)
                    return;
                sampledActiveThisStep = true;

                if (query != null)
                    EvaluateActiveTargets(currentTick, stepCastVersion, query, outHits, outParries);

                // External query callback (Cancel / BeginCast) or Parry-Destroy may have ended or replaced the cast.
                if (Phase != BeamPhase.Active || castVersion != stepCastVersion)
                    return;

                if (spec.ActiveDuration > 0f && phaseElapsed + 1e-6d >= spec.ActiveDuration)
                {
                    cooldownArbiter.ClearCast(spec.Attribution.SourceActor, spec.CastId, spec.Generation);
                    if (spec.ExtinguishDuration > 0f)
                    {
                        Phase = BeamPhase.Extinguishing;
                        phaseStartTick = currentTick;
                        phaseElapsed = 0d;
                        BumpAllAxisRevisions();
                    }
                    else
                    {
                        Phase = BeamPhase.Ended;
                        phaseStartTick = currentTick;
                        phaseElapsed = 0d;
                        BumpAllAxisRevisions();
                        return;
                    }
                }
            }

            // 3. Extinguishing phase interval (consumes any remaining overflow dt)
            if (Phase == BeamPhase.Extinguishing)
            {
                if (!sampledActiveThisStep)
                    BumpAllAxisRevisions();

                phaseElapsed += remainingDt;
                if (phaseElapsed + 1e-6d >= spec.ExtinguishDuration)
                {
                    Phase = BeamPhase.Ended;
                    phaseStartTick = currentTick;
                    phaseElapsed = 0d;
                    BumpAllAxisRevisions();
                }
            }
        }

        private bool UpdateAllAxisGeometry(
            bool hasLiveAnchor,
            in CombatVector3 anchorPos,
            in CombatQuaternion anchorRot,
            IBeamQuery query,
            uint expectedCastVersion)
        {
            for (int i = 0; i < axes.Count; i++)
            {
                if (castVersion != expectedCastVersion)
                    return false;
                var axis = axes[i];
                axis.PoseBinding.ResolveWorldPose(hasLiveAnchor, anchorPos, anchorRot, spec.SpaceMode,
                    out var origin, out var direction, out var up);

                var castReq = new BeamCastRequest
                {
                    SpaceMode = spec.SpaceMode,
                    Origin = origin,
                    Direction = direction,
                    Up = up,
                    MaxLength = spec.MaxLength,
                    Width = spec.Width,
                    RadiateFromCenter = spec.RadiateFromCenter,
                    ClipToSurface = spec.ClipToSurface,
                    SurfaceClipPolicy = spec.SurfaceClipPolicy,
                    IgnoreOwnerSurfaces = spec.IgnoreOwnerSurfaces,
                    OwnerLifetime = spec.Attribution.SourceActor
                };

                BeamClipResult clip = query != null
                    ? query.Clip(castReq)
                    : ComputeUnclipped(castReq);

                if (castVersion != expectedCastVersion)
                    return false;

                axis.Geometry = new BeamGeometry
                {
                    Origin = origin,
                    Direction = direction,
                    Up = up,
                    SegmentStart = clip.SegmentStart,
                    SegmentEnd = clip.SegmentEnd,
                    MaxLength = spec.MaxLength,
                    ClippedLength = clip.ClippedLength,
                    Width = spec.Width,
                    OriginRatio = clip.OriginRatio,
                    StartHit = clip.StartHit,
                    EndHit = clip.EndHit,
                    StartHitNormal = clip.StartHitNormal,
                    EndHitNormal = clip.EndHitNormal,
                    WasTruncated = clip.WasTruncated
                };
                axis.Revision++;
            }

            return castVersion == expectedCastVersion;
        }

        private void EvaluateActiveTargets(
            uint currentTick,
            uint expectedCastVersion,
            IBeamQuery query,
            List<BeamHitEvent> outHits,
            List<BeamParryEvent> outParries)
        {
            var truncationStatus = query as IQueryTruncationStatus;
            bool anyAxisTruncated = false;
            scratchTickCandidates.Clear();
            for (int i = 0; i < axes.Count; i++)
            {
                if (Phase != BeamPhase.Active || castVersion != expectedCastVersion)
                    return;
                var axis = axes[i];
                if (axis.Geometry.WasTruncated)
                {
                    // Surface-clip saturation means an intervening wall or parry window along this axis could not be verified.
                    anyAxisTruncated = true;
                    continue;
                }
                if (axis.Geometry.ClippedLength <= MinEffectiveClipLength)
                    continue;

                scratchAxisCandidates.Clear();
                query.QueryTargets(axis.Geometry, spec.SpaceMode, scratchAxisCandidates);
                if (Phase != BeamPhase.Active || castVersion != expectedCastVersion)
                    return;
                bool axisQueryTruncated = truncationStatus != null && truncationStatus.LastQueryTruncated;
                if (axisQueryTruncated)
                    anyAxisTruncated = true;

                for (int j = 0; j < scratchAxisCandidates.Count; j++)
                {
                    var candidate = scratchAxisCandidates[j];
                    if (axisQueryTruncated && !candidate.IsParryWindow)
                        continue;

                    scratchTickCandidates.Add(new CollectedCandidate
                    {
                        AxisId = axis.AxisId,
                        Geometry = axis.Geometry,
                        Candidate = candidate
                    });
                }
            }

            if (scratchTickCandidates.Count == 0)
                return;

            scratchTickCandidates.Sort(CandidateComparer.Instance);

            // For parryable multi-axis beams, surface-clip or target-query truncation on ANY axis could have missed
            // a beam-destroying or cross-axis parry window; process confirmed parries first, then suppress unverified damage across all axes.
            bool suppressAllCastDamage = anyAxisTruncated && spec.ParryBehavior != BeamParryBehavior.Unparryable;

            bool pulseAdvancedThisTick = false;
            for (int i = 0; i < scratchTickCandidates.Count; i++)
            {
                var item = scratchTickCandidates[i];
                var cand = item.Candidate;

                if (!spec.Attribution.CanHit(cand.Target, cand.TargetTeamId, cand.TargetOwner))
                    continue;

                if (cand.IsParryWindow)
                {
                    if (spec.ParryBehavior == BeamParryBehavior.Unparryable)
                        continue;
                    if (cooldownArbiter.IsParried(spec.Attribution.SourceActor, spec.CastId, spec.Generation, cand.Target))
                        continue;

                    cooldownArbiter.MarkParried(spec.Attribution.SourceActor, spec.CastId, spec.Generation, cand.Target);
                    bool destroyBeam = spec.ParryBehavior == BeamParryBehavior.Destroy;
                    outParries?.Add(new BeamParryEvent(
                        spec.CastId,
                        item.AxisId,
                        spec.Generation,
                        cand.Target,
                        spec.Attribution.SourceActor,
                        cand.DefenderParryKind,
                        cand.HitPoint,
                        destroyBeam));

                    if (destroyBeam)
                    {
                        Cancel(currentTick);
                        break;
                    }
                    continue;
                }

                if (suppressAllCastDamage)
                    continue;

                if (!cooldownArbiter.TryAdmit(spec.Attribution.SourceActor, spec.CastId, spec.Generation, spec.CooldownGroup, windowVersion, cand.Target, activeTime, spec.ContinuousInterval))
                    continue;

                if (!pulseAdvancedThisTick)
                {
                    currentFeedbackId = feedbackGenerator.NextPulse(currentFeedbackId);
                    pulseAdvancedThisTick = true;
                }

                CombatVector3 approach = (cand.HitPoint - item.Geometry.Origin).Normalized;
                if (approach.SqrMagnitude <= 1e-6f)
                    approach = item.Geometry.Direction;

                var attackGeo = AttackGeometry.Create(
                    spec.SpaceMode,
                    attackOrigin: item.Geometry.Origin,
                    approachDirection: approach,
                    hitPoint: cand.HitPoint,
                    hitNormal: cand.HitNormal);

                var attackId = new AttackIdentity(
                    currentFeedbackId.AttackId,
                    windowVersion,
                    spec.EmitterId,
                    spec.CastId,
                    item.AxisId,
                    spec.Generation);

                outHits?.Add(new BeamHitEvent(
                    spec.CastId,
                    item.AxisId,
                    spec.Generation,
                    spec.Attribution,
                    attackGeo,
                    attackId,
                    cand.Target,
                    currentFeedbackId));
            }
        }

        private void BumpAllAxisRevisions()
        {
            for (int i = 0; i < axes.Count; i++)
                axes[i].Revision++;
        }

        public bool TryGetAxisGeometry(int axisIndex, out BeamGeometry geometry)
        {
            if ((uint)axisIndex < (uint)axes.Count)
            {
                geometry = axes[axisIndex].Geometry;
                return true;
            }
            geometry = default;
            return false;
        }

        public void CaptureSnapshots(List<BeamStateSnapshot> output, float clockRate = 1f, uint overrideSequence = 0u)
        {
            if (output == null) return;
            output.Clear();
            uint seq = overrideSequence != 0u ? overrideSequence : authoritativeSequence;
            float phaseDur = Phase switch
            {
                BeamPhase.Telegraph => spec.AnticipationDuration,
                BeamPhase.Active => spec.ActiveDuration,
                BeamPhase.Extinguishing => spec.ExtinguishDuration,
                _ => 0f
            };
            float safeRate = CombatVector3.IsFiniteScalar(clockRate) && clockRate >= 0f ? clockRate : 1f;
            if (!float.IsNaN(lastCapturedClockRate) && Math.Abs(lastCapturedClockRate - safeRate) > 1e-4f)
                BumpAllAxisRevisions();
            lastCapturedClockRate = safeRate;

            for (int i = 0; i < axes.Count; i++)
            {
                var axis = axes[i];
                output.Add(new BeamStateSnapshot
                {
                    Epoch = epoch,
                    Revision = axis.Revision,
                    AuthoritativeSequence = seq,
                    CastId = spec.CastId,
                    AxisId = axis.AxisId,
                    Generation = spec.Generation,
                    OwnerLifetime = spec.Attribution.SourceActor,
                    AnchorSlotId = spec.AnchorSlotId ?? string.Empty,
                    BindingMode = spec.BindingMode,
                    Origin = axis.Geometry.Origin,
                    Direction = axis.Geometry.Direction,
                    Up = axis.Geometry.Up,
                    SegmentStart = axis.Geometry.SegmentStart,
                    SegmentEnd = axis.Geometry.SegmentEnd,
                    Phase = Phase,
                    PhaseStartTick = phaseStartTick,
                    PhaseDuration = phaseDur,
                    PhaseElapsed = (float)phaseElapsed,
                    ClockRate = safeRate,
                    MaxLength = spec.MaxLength,
                    ClippedLength = axis.Geometry.ClippedLength,
                    Width = spec.Width,
                    OriginRatio = axis.Geometry.OriginRatio,
                    RadiateFromCenter = spec.RadiateFromCenter,
                    StartHit = axis.Geometry.StartHit,
                    EndHit = axis.Geometry.EndHit,
                    VisualRecipe = spec.VisualRecipe ?? string.Empty
                });
            }
        }

        private static uint NextSequence(uint current)
        {
            uint next = unchecked(current + 1u);
            return next == 0u ? 1u : next;
        }

        public static BeamClipResult ComputeUnclipped(in BeamCastRequest request)
        {
            CombatVector3 dir = request.Direction.IsFinite && request.Direction.SqrMagnitude > 1e-6f
                ? request.Direction.Normalized
                : CombatVector3.Right;
            float len = Math.Max(0.01f, request.MaxLength);
            if (request.RadiateFromCenter)
            {
                float half = len * 0.5f;
                return new BeamClipResult
                {
                    SegmentStart = request.Origin - dir * half,
                    SegmentEnd = request.Origin + dir * half,
                    OriginRatio = 0.5f,
                    ClippedLength = len
                };
            }

            return new BeamClipResult
            {
                SegmentStart = request.Origin,
                SegmentEnd = request.Origin + dir * len,
                OriginRatio = 0f,
                ClippedLength = len
            };
        }
    }
}
