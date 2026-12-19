using System;

namespace ZeroEngine.Combat.Core
{
    [Serializable]
    public struct KnockBackConfig
    {
        public CombatSpaceMode SpaceMode;
        public float MinDuration;
        public float StrengthMultiplier;
        public float DecayMultiplier;
        public int AirProtectionCount;
        public float AirborneStallSpeedThreshold;
        public bool IsGiant;
        public bool IsPlayer;
        public byte UnstoppableArmorTier;

        public static KnockBackConfig Default2D => new()
        {
            SpaceMode = CombatSpaceMode.Planar2D,
            MinDuration = 0.1f,
            StrengthMultiplier = 1f,
            DecayMultiplier = 0.8f,
            AirProtectionCount = 3,
            AirborneStallSpeedThreshold = 0.1f,
            IsGiant = false,
            IsPlayer = false,
            UnstoppableArmorTier = (byte)CombatArmorLevel.Unstoppable
        };

        public static KnockBackConfig Default3D => new()
        {
            SpaceMode = CombatSpaceMode.Spatial3D,
            MinDuration = 0.1f,
            StrengthMultiplier = 1f,
            DecayMultiplier = 0.8f,
            AirProtectionCount = 3,
            AirborneStallSpeedThreshold = 0.1f,
            IsGiant = false,
            IsPlayer = false,
            UnstoppableArmorTier = (byte)CombatArmorLevel.Unstoppable
        };
    }

    public struct KnockBackRequest
    {
        public CombatActorId SourceActor;
        public float Strength;
        /// <summary>Direction vector (unit or scaled angle; Planar2D uses X/Y, Spatial3D uses X/Y/Z).</summary>
        public CombatVector3 Direction;
        public float Duration;
        public float AerialGravityScale;
        public byte AttackArmorTier;
        public bool IsAerial;
        public bool IsBlocked;
        public CombatFeedbackId FeedbackId;
    }

    public readonly struct KnockBackStepContext
    {
        public readonly float FixedDeltaTime;
        public readonly float Now;
        public readonly bool IsGrounded;
        public readonly CombatVector3 CurrentVelocity;
        public readonly float EffectiveTimeScale;

        public KnockBackStepContext(
            float fixedDeltaTime,
            float now,
            bool isGrounded,
            CombatVector3 currentVelocity,
            float effectiveTimeScale = 1f)
        {
            FixedDeltaTime = fixedDeltaTime;
            Now = now;
            IsGrounded = isGrounded;
            CurrentVelocity = currentVelocity;
            EffectiveTimeScale = effectiveTimeScale;
        }
    }

    public readonly struct KnockBackApplyResult
    {
        public readonly bool Accepted;
        public readonly CombatVector3 TargetVelocity;
        public readonly bool AcquireAerialGravity;
        public readonly bool ReleaseAerialGravity;
        public readonly float AerialGravityScale;
        public readonly CombatKnockBackReceipt Receipt;

        public KnockBackApplyResult(
            bool accepted,
            CombatVector3 targetVelocity,
            bool acquireAerialGravity,
            bool releaseAerialGravity,
            float aerialGravityScale,
            CombatKnockBackReceipt receipt)
        {
            Accepted = accepted;
            TargetVelocity = targetVelocity;
            AcquireAerialGravity = acquireAerialGravity;
            ReleaseAerialGravity = releaseAerialGravity;
            AerialGravityScale = aerialGravityScale;
            Receipt = receipt;
        }
    }

    public readonly struct KnockBackStepResult
    {
        public readonly bool IsActive;
        public readonly bool ShouldBrake;
        public readonly bool CompletedThisStep;
        public readonly bool ShouldRestoreGravity;
        public readonly bool ShouldZeroHorizontalVelocity;
        public readonly float StartTime;
        public readonly float RemainingTime;

        public KnockBackStepResult(
            bool isActive,
            bool shouldBrake,
            bool completedThisStep,
            bool shouldRestoreGravity,
            bool shouldZeroHorizontalVelocity,
            float startTime,
            float remainingTime)
        {
            IsActive = isActive;
            ShouldBrake = shouldBrake;
            CompletedThisStep = completedThisStep;
            ShouldRestoreGravity = shouldRestoreGravity;
            ShouldZeroHorizontalVelocity = shouldZeroHorizontalVelocity;
            StartTime = startTime;
            RemainingTime = remainingTime;
        }
    }

    [Serializable]
    public struct KnockBackPredictionSnapshot
    {
        public uint Epoch;
        public bool Active;
        public float Remaining;
        public float StartAt;
        public bool OwnsGravity;
        public float ContinuousDecay;
        public int AirProtectCounter;
        public float AirborneStallTime;
        public uint ReceiptSequenceState;
        public CombatKnockBackReceipt LastReceipt;
    }

    /// <summary>
    /// Pure C# 2D/3D knockback reaction state machine with monotonic continuous decay (including zero-underflow preservation),
    /// airborne protection, plane-projected wall-corner stall recovery, explicit gravity acquire/release transitions,
    /// and complete deterministic prediction &amp; actor snapshot capture/restore (including Epoch, LastReceipt, and sequence state).
    /// </summary>
    public sealed class KnockBackStateMachine
    {
        private readonly CombatReceiptSequenceGenerator sequenceGenerator;
        private readonly bool ownsSequenceGenerator;
        private KnockBackConfig config;
        private float continuousDecay = 1f;
        private float remainingTime;
        private float startTime;
        private bool isActive;
        private bool ownsGravity;
        private int airProtectCounter;
        private float airborneStallTime;

        public KnockBackStateMachine(
            KnockBackConfig config,
            CombatActorId targetActorId = default,
            CombatReceiptSequenceGenerator sharedSequence = null)
        {
            this.config = SanitizeConfig(config);
            TargetActorId = targetActorId;
            ownsSequenceGenerator = sharedSequence == null;
            sequenceGenerator = sharedSequence ?? new CombatReceiptSequenceGenerator();
            Epoch = 1u;
            airProtectCounter = this.config.AirProtectionCount;
        }

        public CombatActorId TargetActorId { get; set; }
        public uint Epoch { get; set; }
        public KnockBackConfig Config => config;
        public bool IsActive => isActive;
        public float RemainingTime => remainingTime > 0f ? remainingTime : 0f;
        public float StartTime => isActive ? startTime : 0f;
        public bool OwnsGravity => ownsGravity;
        public float ContinuousDecay => continuousDecay;
        public int AirProtectCounter => airProtectCounter;
        public float AirborneStallTime => airborneStallTime;
        public CombatKnockBackReceipt LastReceipt { get; private set; }

        public void Configure(KnockBackConfig next)
        {
            config = SanitizeConfig(next);
            if (!isActive)
                airProtectCounter = config.AirProtectionCount;
        }

        public void Reset(uint nextEpoch = 0u)
        {
            if (nextEpoch != 0u) Epoch = nextEpoch;
            isActive = false;
            ownsGravity = false;
            remainingTime = 0f;
            startTime = 0f;
            continuousDecay = 1f;
            airborneStallTime = 0f;
            airProtectCounter = config.AirProtectionCount;
            LastReceipt = default;
        }

        public KnockBackPredictionSnapshot CapturePredictionSnapshot() => new()
        {
            Epoch = Epoch == 0u ? 1u : Epoch,
            Active = isActive,
            Remaining = RemainingTime,
            StartAt = StartTime,
            OwnsGravity = ownsGravity,
            ContinuousDecay = continuousDecay,
            AirProtectCounter = airProtectCounter,
            AirborneStallTime = airborneStallTime,
            ReceiptSequenceState = sequenceGenerator.CaptureState(),
            LastReceipt = LastReceipt
        };

        /// <summary>
        /// Restores local prediction state. Restores receipt sequence by default only when this instance owns
        /// a private sequence generator; pass <paramref name="restoreReceiptSequence"/> explicitly to override.
        /// </summary>
        public void RestorePredictionSnapshot(in KnockBackPredictionSnapshot snapshot, bool? restoreReceiptSequence = null)
        {
            if (snapshot.Epoch != 0u)
                Epoch = snapshot.Epoch;
            isActive = snapshot.Active;
            remainingTime = CombatVector3.IsFiniteScalar(snapshot.Remaining) && snapshot.Remaining > 0f ? snapshot.Remaining : 0f;
            startTime = CombatVector3.IsFiniteScalar(snapshot.StartAt) ? snapshot.StartAt : 0f;
            ownsGravity = snapshot.OwnsGravity;
            continuousDecay = SanitizeRestoredDecay(snapshot.ContinuousDecay, snapshot.Active);
            airProtectCounter = snapshot.AirProtectCounter < 0 ? 0 : snapshot.AirProtectCounter;
            airborneStallTime = CombatVector3.IsFiniteScalar(snapshot.AirborneStallTime) && snapshot.AirborneStallTime > 0f
                ? snapshot.AirborneStallTime
                : 0f;
            LastReceipt = SanitizeKnockBackReceipt(snapshot.LastReceipt);
            if (restoreReceiptSequence ?? ownsSequenceGenerator)
                sequenceGenerator.RestoreState(snapshot.ReceiptSequenceState);
        }

        public void WriteToActorSnapshot(ref CombatActorSnapshot snapshot)
        {
            snapshot.Epoch = Epoch == 0u ? 1u : Epoch;
            snapshot.IsKnockedBack = isActive;
            snapshot.KnockBackRemainingSeconds = RemainingTime;
            snapshot.KnockBackStartTime = StartTime;
            snapshot.KnockBackOwnsGravity = ownsGravity;
            snapshot.KnockBackContinuousDecay = continuousDecay;
            snapshot.KnockBackAirProtectCounter = airProtectCounter;
            snapshot.KnockBackAirborneStallTime = airborneStallTime;
            snapshot.KnockBackReceiptSequenceState = sequenceGenerator.CaptureState();
            snapshot.LastKnockBackReceipt = LastReceipt;
        }

        /// <summary>
        /// Restores full knockback state from an authoritative <see cref="CombatActorSnapshot"/>.
        /// Restores receipt sequence by default when this instance owns a private sequence generator;
        /// pass <paramref name="restoreReceiptSequence"/> explicitly when coordinating a shared sequence generator.
        /// </summary>
        public void RestoreFromActorSnapshot(in CombatActorSnapshot snapshot, bool? restoreReceiptSequence = null)
        {
            if (snapshot.Epoch != 0u)
                Epoch = snapshot.Epoch;
            isActive = snapshot.IsKnockedBack;
            remainingTime = CombatVector3.IsFiniteScalar(snapshot.KnockBackRemainingSeconds) && snapshot.KnockBackRemainingSeconds > 0f
                ? snapshot.KnockBackRemainingSeconds
                : 0f;
            startTime = CombatVector3.IsFiniteScalar(snapshot.KnockBackStartTime) ? snapshot.KnockBackStartTime : 0f;
            ownsGravity = snapshot.KnockBackOwnsGravity;
            continuousDecay = SanitizeRestoredDecay(snapshot.KnockBackContinuousDecay, snapshot.IsKnockedBack);
            airProtectCounter = snapshot.KnockBackAirProtectCounter < 0 ? 0 : snapshot.KnockBackAirProtectCounter;
            airborneStallTime = CombatVector3.IsFiniteScalar(snapshot.KnockBackAirborneStallTime) && snapshot.KnockBackAirborneStallTime > 0f
                ? snapshot.KnockBackAirborneStallTime
                : 0f;
            LastReceipt = SanitizeKnockBackReceipt(snapshot.LastKnockBackReceipt);
            if (restoreReceiptSequence ?? ownsSequenceGenerator)
                sequenceGenerator.RestoreState(snapshot.KnockBackReceiptSequenceState);
        }

        public KnockBackApplyResult TryApply(
            in KnockBackRequest request,
            byte currentSuperArmorTier,
            bool isPoiseBroken,
            bool isKinematicBody,
            bool isGrounded,
            float now,
            float effectiveTimeScale = 1f)
        {
            if (effectiveTimeScale <= 0f) return default;
            if (!CombatVector3.IsFiniteScalar(request.Strength) || request.Strength <= 0f) return default;
            if (currentSuperArmorTier >= config.UnstoppableArmorTier) return default;
            if (isKinematicBody || isPoiseBroken) return default;
            if (config.IsGiant && request.AttackArmorTier < config.UnstoppableArmorTier) return default;
            if (request.AttackArmorTier < currentSuperArmorTier) return default;

            bool wasActive = isActive;
            bool hadGravity = ownsGravity;
            isActive = true;
            airborneStallTime = 0f;

            float baseDuration = CombatVector3.IsFiniteScalar(request.Duration) ? request.Duration : 0f;
            float newMaxTime = Math.Max(config.MinDuration, baseDuration) * config.StrengthMultiplier;

            // Once inside a continuous hit chain (either remainingTime > MinDuration or already decayed < 1),
            // keep applying continuousDecay monotonically so long combos never bounce back to full duration.
            if (wasActive && (remainingTime > config.MinDuration || continuousDecay < 1f))
            {
                newMaxTime *= continuousDecay;
                continuousDecay *= config.DecayMultiplier;
            }

            remainingTime = newMaxTime;
            startTime = CombatVector3.IsFiniteScalar(now) ? now : 0f;

            CombatVector3 dir = request.Direction.IsFinite ? request.Direction : CombatVector3.Right;
            if (config.SpaceMode == CombatSpaceMode.Planar2D)
                dir = dir.ProjectPlanar2D();

            bool aerial = request.IsAerial || !isGrounded;
            if (aerial && airProtectCounter > 0)
                airProtectCounter--;

            CombatVector3 targetVelocity;
            bool releaseGravity = false;
            float scaledStrength = request.Strength * config.StrengthMultiplier;
            if (aerial)
            {
                targetVelocity = dir * scaledStrength;
                ownsGravity = true;
            }
            else
            {
                CombatVector3 horiz = dir.ProjectHorizontal(config.SpaceMode);
                targetVelocity = horiz * scaledStrength;
                releaseGravity = hadGravity;
                ownsGravity = false;
            }

            var receipt = new CombatKnockBackReceipt(
                sequenceGenerator.Next(),
                Epoch == 0u ? 1u : Epoch,
                request.SourceActor,
                TargetActorId,
                targetVelocity,
                remainingTime,
                request.AerialGravityScale,
                aerial,
                request.IsBlocked,
                request.FeedbackId);

            LastReceipt = receipt;
            return new KnockBackApplyResult(true, targetVelocity, aerial, releaseGravity, request.AerialGravityScale, receipt);
        }

        public KnockBackStepResult Step(in KnockBackStepContext context)
        {
            if (context.EffectiveTimeScale <= 0f || !CombatVector3.IsFiniteScalar(context.FixedDeltaTime) || context.FixedDeltaTime <= 0f)
                return new KnockBackStepResult(isActive, false, false, false, false, StartTime, RemainingTime);

            if (!isActive && airProtectCounter == config.AirProtectionCount && airborneStallTime == 0f)
                return new KnockBackStepResult(false, false, false, false, false, 0f, 0f);

            if (context.IsGrounded)
            {
                airProtectCounter = config.AirProtectionCount;
                airborneStallTime = 0f;
            }

            if (!isActive)
                return new KnockBackStepResult(false, false, false, false, false, 0f, 0f);

            bool shouldBrake = context.CurrentVelocity.Y <= 0.01f && context.IsGrounded;
            remainingTime -= context.FixedDeltaTime;
            if (remainingTime > 0f)
                return new KnockBackStepResult(true, shouldBrake, false, false, false, startTime, remainingTime);

            if (!config.IsPlayer && !context.IsGrounded && airProtectCounter > 0)
            {
                CombatVector3 relevantVel = config.SpaceMode == CombatSpaceMode.Planar2D
                    ? context.CurrentVelocity.ProjectPlanar2D()
                    : context.CurrentVelocity;
                float stallThreshSqr = config.AirborneStallSpeedThreshold * config.AirborneStallSpeedThreshold;
                if (relevantVel.SqrMagnitude > stallThreshSqr)
                {
                    airborneStallTime = 0f;
                    return new KnockBackStepResult(true, shouldBrake, false, false, false, startTime, 0f);
                }

                airborneStallTime += context.FixedDeltaTime;
                if (airborneStallTime < config.MinDuration)
                    return new KnockBackStepResult(true, shouldBrake, false, false, false, startTime, 0f);
            }

            bool restoreGravity = ownsGravity;
            ownsGravity = false;
            isActive = false;
            remainingTime = 0f;
            continuousDecay = 1f;
            airborneStallTime = 0f;
            return new KnockBackStepResult(false, false, true, restoreGravity, true, startTime, 0f);
        }

        private static float SanitizeRestoredDecay(float value, bool isActiveState)
        {
            if (!CombatVector3.IsFiniteScalar(value) || value < 0f)
                return 1f;
            // Preserve valid zero underflow during an active continuous knockback chain; idle state resets to 1f.
            if (!isActiveState && value == 0f)
                return 1f;
            return value;
        }

        private static CombatKnockBackReceipt SanitizeKnockBackReceipt(CombatKnockBackReceipt raw)
        {
            if (!raw.IsValid) return default;
            if (!raw.TargetVelocity.IsFinite || !CombatVector3.IsFiniteScalar(raw.Duration) || !CombatVector3.IsFiniteScalar(raw.AerialGravityScale))
                return default;
            return raw;
        }

        private static KnockBackConfig SanitizeConfig(KnockBackConfig raw)
        {
            raw.MinDuration = CombatVector3.IsFiniteScalar(raw.MinDuration) && raw.MinDuration >= 0f ? raw.MinDuration : 0.1f;
            raw.StrengthMultiplier = CombatVector3.IsFiniteScalar(raw.StrengthMultiplier) && raw.StrengthMultiplier >= 0f ? raw.StrengthMultiplier : 1f;
            raw.DecayMultiplier = CombatVector3.IsFiniteScalar(raw.DecayMultiplier) && raw.DecayMultiplier > 0f && raw.DecayMultiplier <= 1f ? raw.DecayMultiplier : 0.8f;
            raw.AirProtectionCount = raw.AirProtectionCount < 0 ? 0 : raw.AirProtectionCount;
            raw.AirborneStallSpeedThreshold = CombatVector3.IsFiniteScalar(raw.AirborneStallSpeedThreshold) && raw.AirborneStallSpeedThreshold >= 0f ? raw.AirborneStallSpeedThreshold : 0.1f;
            if (raw.UnstoppableArmorTier == 0) raw.UnstoppableArmorTier = (byte)CombatArmorLevel.Unstoppable;
            return raw;
        }
    }
}
