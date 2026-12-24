using System;
using System.Collections.Generic;

namespace ZeroEngine.Combat.Core
{
    public enum HitboxShapeKind : byte
    {
        Box = 0,
        SphereOrCircle = 1,
        Capsule = 2
    }

    /// <summary>
    /// Dimension-agnostic attack anticipation volume supporting both 2D and 3D telegraphs and AI cues.
    /// </summary>
    [Serializable]
    public struct AttackAnticipationVolume
    {
        public CombatSpaceMode SpaceMode;
        public HitboxShapeKind Shape;
        public CombatVector3 Center;
        public CombatVector3 Size;
        public CombatVector3 Travel;
        public CombatQuaternion Rotation;
        public float WindupSeconds;
        public float TravelSeconds;

        public bool IsValid
        {
            get
            {
                if (SpaceMode != CombatSpaceMode.Planar2D && SpaceMode != CombatSpaceMode.Spatial3D) return false;
                if (Shape != HitboxShapeKind.Box && Shape != HitboxShapeKind.SphereOrCircle && Shape != HitboxShapeKind.Capsule) return false;
                if (!Center.IsFinite || !Size.IsFinite || !Travel.IsFinite) return false;
                if (!CombatVector3.IsFiniteScalar(WindupSeconds) || WindupSeconds < 0f) return false;
                if (!CombatVector3.IsFiniteScalar(TravelSeconds) || TravelSeconds < 0f) return false;
                if (Size.X <= 0f || Size.Y <= 0f) return false;
                if (SpaceMode == CombatSpaceMode.Spatial3D && Size.Z <= 0f) return false;
                bool hasTravel = Travel.SqrMagnitude > 0f;
                if (!hasTravel && TravelSeconds != 0f) return false;
                if (hasTravel && (WindupSeconds != 0f || TravelSeconds <= 0f)) return false;
                return SpaceMode == CombatSpaceMode.Planar2D
                    ? Rotation.IsPlanarZRotation()
                    : Rotation.IsUnitLength();
            }
        }

        public bool TrySampleCenter(float age, out CombatVector3 sampledCenter)
        {
            sampledCenter = Center;
            if (!IsValid || !CombatVector3.IsFiniteScalar(age) || age < 0f) return false;
            if (TravelSeconds > 0f && age > 0f)
            {
                if (age >= TravelSeconds) return false;
                float t = age / TravelSeconds;
                sampledCenter = Center + Travel * t;
            }
            return true;
        }
    }

    /// <summary>
    /// Pure C# hitbox activation window state machine managing lifetime, double-precision bounded continuous
    /// damage cadence (both global and per-target), reentrant-safe Advance queueing, collision-free external
    /// feedback ID promotion, per-pulse target deduplication, and parried-target suppression.
    /// </summary>
    public sealed class HitboxActivationState
    {
        public const float MinContinuousInterval = 0.001f;
        public const int MaxPulsesPerAdvance = 256;
        private const double TimeEpsilon = 1e-6d;

        private readonly HashSet<CombatActorId> admittedTargets = new();
        private readonly Dictionary<CombatActorId, double> targetLastHitTimes = new();
        private readonly HashSet<CombatActorId> parriedTargets = new();
        private readonly CombatFeedbackIdGenerator feedbackGenerator;
        private double elapsed;
        private double duration;
        private double continuousAccumulator;
        private double continuousInterval;
        private bool isContinuous;
        private bool defaultSuspended;
        private HashSet<object> suspendOwners;
        private bool isAdvancing;
        private int advancingWindowVersion;
        private double pendingAdvanceDt;

        public HitboxActivationState(CombatFeedbackIdGenerator sharedFeedbackGenerator = null)
        {
            feedbackGenerator = sharedFeedbackGenerator ?? new CombatFeedbackIdGenerator();
        }

        public bool IsActive { get; private set; }
        /// <summary>
        /// Orthogonal suspension state (e.g. time-stop, freeze, cutscene pause).
        /// Preserved independently of window lifecycle so ending a window while suspended never reopens on resume.
        /// </summary>
        public bool IsSuspended => defaultSuspended || (suspendOwners != null && suspendOwners.Count > 0);
        /// <summary>
        /// Single source of truth for whether hit colliders and overlap queries should be active right now.
        /// </summary>
        public bool IsEffectivelyActive => IsActive && !IsSuspended;
        public int WindowVersion { get; private set; }
        public CombatFeedbackId CurrentFeedbackId { get; private set; }
        public float ElapsedSeconds => (float)elapsed;
        public float RemainingSeconds => IsActive && duration > 0d ? (float)Math.Max(0d, duration - elapsed) : 0f;
        public bool IsContinuous => isContinuous;
        public float ContinuousInterval => (float)continuousInterval;

        public void BeginWindow(
            float windowDuration,
            bool continuous = false,
            float continuousTickInterval = 0.25f,
            CombatFeedbackId feedbackId = default)
        {
            WindowVersion++;
            IsActive = true;
            elapsed = 0d;
            pendingAdvanceDt = 0d;
            duration = CombatVector3.IsFiniteScalar(windowDuration) && windowDuration > 0f ? windowDuration : 0d;
            isContinuous = continuous;
            double rawInterval = CombatVector3.IsFiniteScalar(continuousTickInterval) && continuousTickInterval > 0f
                ? continuousTickInterval
                : 0.25d;
            continuousInterval = Math.Max(MinContinuousInterval, rawInterval);
            continuousAccumulator = 0d;
            admittedTargets.Clear();
            targetLastHitTimes.Clear();
            parriedTargets.Clear();

            if (feedbackId.IsValid)
            {
                feedbackGenerator.AdvancePast(feedbackId);
                CurrentFeedbackId = feedbackId;
            }
            else
            {
                CurrentFeedbackId = feedbackGenerator.CreateAttack(continuous);
            }
        }

        public void EndWindow()
        {
            IsActive = false;
            elapsed = 0d;
            pendingAdvanceDt = 0d;
            continuousAccumulator = 0d;
            admittedTargets.Clear();
            targetLastHitTimes.Clear();
            parriedTargets.Clear();
        }

        public void SetSuspended(bool suspended)
        {
            defaultSuspended = suspended;
        }

        /// <summary>
        /// Adds <paramref name="owner"/> to the orthogonal suspension owner set using idempotent per-owner semantics:
        /// distinct owners hold suspension independently, while repeated calls for the same owner return false
        /// and do not reference-count.
        /// </summary>
        public bool Suspend(object owner)
        {
            if (owner == null) return false;
            suspendOwners ??= new HashSet<object>();
            return suspendOwners.Add(owner);
        }

        /// <summary>
        /// Removes <paramref name="owner"/> from the orthogonal suspension owner set (idempotent per-owner semantics).
        /// </summary>
        public bool Resume(object owner)
        {
            if (owner == null || suspendOwners == null) return false;
            return suspendOwners.Remove(owner);
        }

        public void ClearSuspensions()
        {
            defaultSuspended = false;
            suspendOwners?.Clear();
        }

        public void MarkParried(CombatActorId targetActor)
        {
            if (targetActor.IsValid) parriedTargets.Add(targetActor);
        }

        public bool IsParried(CombatActorId targetActor) =>
            targetActor.IsValid && parriedTargets.Contains(targetActor);

        /// <summary>
        /// Attempts to admit a target for damage in the current window/pulse. Returns false if already hit or parried.
        /// </summary>
        public bool TryAdmitTarget(CombatActorId targetActor)
        {
            if (!IsEffectivelyActive || !targetActor.IsValid) return false;
            if (parriedTargets.Contains(targetActor)) return false;
            return admittedTargets.Add(targetActor);
        }

        /// <summary>
        /// Attempts to admit a target using double-precision per-target continuous cadence tracking
        /// (e.g., sector/area continuous beams where each target ticks independently at <see cref="ContinuousInterval"/>).
        /// </summary>
        public bool TryAdmitTargetAtTime(CombatActorId targetActor, float now)
        {
            if (!IsEffectivelyActive || !targetActor.IsValid || !CombatVector3.IsFiniteScalar(now)) return false;
            if (parriedTargets.Contains(targetActor)) return false;
            if (!isContinuous) return admittedTargets.Add(targetActor);

            double nowD = now;
            if (targetLastHitTimes.TryGetValue(targetActor, out double previous))
            {
                double delta = nowD - previous;
                if (delta <= 0d || delta + TimeEpsilon < continuousInterval)
                    return false;
            }

            targetLastHitTimes[targetActor] = nowD;
            return true;
        }

        public bool Advance(float deltaTime, out bool pulseTicked)
        {
            bool stillActive = Advance(deltaTime, out int pulseCount);
            pulseTicked = pulseCount > 0;
            return stillActive;
        }

        /// <summary>
        /// Advances active window lifetime in double precision using bounded O(1) pulse arithmetic.
        /// Updates elapsed time atomically before invoking <paramref name="onPulse"/> and queues same-window
        /// reentrant Advance calls so time never double-counts and window expiry is never skipped.
        /// </summary>
        public bool Advance(float deltaTime, out int pulseCount, Action<CombatFeedbackId> onPulse = null)
        {
            pulseCount = 0;
            if (!IsEffectivelyActive || !CombatVector3.IsFiniteScalar(deltaTime) || deltaTime <= 0f)
                return IsActive;

            if (isAdvancing && WindowVersion == advancingWindowVersion)
            {
                pendingAdvanceDt += deltaTime;
                return IsActive;
            }

            bool prevAdvancing = isAdvancing;
            int prevVersion = advancingWindowVersion;
            isAdvancing = true;
            advancingWindowVersion = WindowVersion;
            try
            {
                double nextDt = deltaTime;
                while (IsEffectivelyActive && WindowVersion == advancingWindowVersion && nextDt > 0d)
                {
                    int expectedVersion = WindowVersion;
                    bool expiresThisStep = duration > 0d && elapsed + nextDt + TimeEpsilon >= duration;
                    double effectiveDt = expiresThisStep ? Math.Max(0d, duration - elapsed) : nextDt;

                    // Commit elapsed time BEFORE pulse callbacks so reentrant observers see exact live timing.
                    elapsed += nextDt;

                    if (isContinuous && effectiveDt > 0d)
                    {
                        continuousAccumulator += effectiveDt;
                        double rawPulses = Math.Floor((continuousAccumulator + TimeEpsilon) / continuousInterval);
                        if (rawPulses >= 1d)
                        {
                            int pulses = rawPulses >= MaxPulsesPerAdvance ? MaxPulsesPerAdvance : (int)rawPulses;
                            continuousAccumulator -= rawPulses * continuousInterval;
                            if (continuousAccumulator < 0d) continuousAccumulator = 0d;

                            for (int i = 0; i < pulses; i++)
                            {
                                if (!IsEffectivelyActive || WindowVersion != expectedVersion) break;
                                admittedTargets.Clear();
                                CurrentFeedbackId = feedbackGenerator.NextPulse(CurrentFeedbackId);
                                pulseCount++;
                                onPulse?.Invoke(CurrentFeedbackId);
                            }
                        }
                    }

                    if (WindowVersion != expectedVersion)
                        break;

                    if (expiresThisStep)
                    {
                        if (IsActive) EndWindow();
                        break;
                    }

                    if (!IsEffectivelyActive)
                        break;

                    nextDt = pendingAdvanceDt;
                    pendingAdvanceDt = 0d;
                }

                return IsActive;
            }
            finally
            {
                isAdvancing = prevAdvancing;
                advancingWindowVersion = prevVersion;
            }
        }
    }
}
