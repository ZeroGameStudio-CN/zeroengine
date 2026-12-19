using System;

namespace ZeroEngine.BuffSystem.Runtime
{
    /// <summary>
    /// Controls how an incoming Buff grant merges its settled duration into an existing single-countdown Buff instance.
    /// <see cref="Default"/> preserves existing host refresh/stack rules and serializes as 0 for backward compatibility.
    /// </summary>
    public enum BuffDurationPolicy
    {
        Default = 0,
        Extend = 1,
        Max = 2,
        Replace = 3,
    }

    /// <summary>
    /// Optional per-grant duration override and merge policy carried into a Buff application entry point.
    /// <see cref="DurationOverride"/> of 0 means use the Buff definition's default duration.
    /// </summary>
    public readonly struct BuffGrantDurationSpec : IEquatable<BuffGrantDurationSpec>
    {
        public static BuffGrantDurationSpec Default => default;

        public float DurationOverride { get; }
        public BuffDurationPolicy Policy { get; }
        public bool HasDurationOverride => DurationOverride > 0f;
        public bool IsDefault => DurationOverride == 0f && Policy == BuffDurationPolicy.Default;

        public BuffGrantDurationSpec(float durationOverride, BuffDurationPolicy policy = BuffDurationPolicy.Default)
        {
            if (!float.IsFinite(durationOverride) || durationOverride < 0f)
                throw new ArgumentOutOfRangeException(nameof(durationOverride), "Duration override must be finite and non-negative.");
            if (!IsValidPolicy(policy))
                throw new ArgumentOutOfRangeException(nameof(policy), "Undefined BuffDurationPolicy.");

            DurationOverride = durationOverride;
            Policy = policy;
        }

        public static bool TryCreate(float durationOverride, BuffDurationPolicy policy, out BuffGrantDurationSpec spec)
        {
            if (!float.IsFinite(durationOverride) || durationOverride < 0f || !IsValidPolicy(policy))
            {
                spec = default;
                return false;
            }

            spec = new BuffGrantDurationSpec(durationOverride, policy);
            return true;
        }

        internal static bool IsValidPolicy(BuffDurationPolicy policy) =>
            policy is BuffDurationPolicy.Default or BuffDurationPolicy.Extend or BuffDurationPolicy.Max or BuffDurationPolicy.Replace;

        public bool Equals(BuffGrantDurationSpec other) =>
            DurationOverride.Equals(other.DurationOverride) && Policy == other.Policy;

        public override bool Equals(object obj) => obj is BuffGrantDurationSpec other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(DurationOverride, (int)Policy);
        public static bool operator ==(BuffGrantDurationSpec left, BuffGrantDurationSpec right) => left.Equals(right);
        public static bool operator !=(BuffGrantDurationSpec left, BuffGrantDurationSpec right) => !left.Equals(right);
    }

    /// <summary>Clock arithmetic only; hosts choose their time source and expiry/tick ordering.</summary>
    public static class BuffClock
    {
        public static float SelectDurationDelta(bool globalGameplay, float ownerDelta, float globalDelta) =>
            globalGameplay ? globalDelta : ownerDelta;

        public static float AdvanceDuration(float remaining, float delta) => remaining - delta;

        /// <summary>
        /// Resolves the next remaining duration for a single-countdown Buff under an explicit merge policy.
        /// <paramref name="incomingDuration"/> must already have had host duration modifiers applied exactly once.
        /// For <see cref="BuffDurationPolicy.Default"/>, an existing instance keeps <paramref name="defaultExistingRemaining"/>
        /// (or <paramref name="currentRemaining"/> if NaN) so host-specific stack/refresh rules remain untouched.
        /// </summary>
        public static bool TryResolveDuration(
            float currentRemaining,
            float incomingDuration,
            bool hasExisting,
            BuffDurationPolicy policy,
            float defaultExistingRemaining,
            out float resolvedDuration)
        {
            resolvedDuration = 0f;
            if (!float.IsFinite(incomingDuration) || incomingDuration < 0f || !BuffGrantDurationSpec.IsValidPolicy(policy))
                return false;

            if (!hasExisting)
            {
                resolvedDuration = incomingDuration;
                return true;
            }

            if (policy == BuffDurationPolicy.Default)
            {
                float candidate = float.IsNaN(defaultExistingRemaining) ? currentRemaining : defaultExistingRemaining;
                if (!float.IsFinite(candidate) || candidate < 0f)
                    return false;
                resolvedDuration = candidate;
                return true;
            }

            if (!float.IsFinite(currentRemaining) || currentRemaining < 0f)
                return false;

            switch (policy)
            {
                case BuffDurationPolicy.Extend:
                {
                    double sum = (double)currentRemaining + (double)incomingDuration;
                    if (!double.IsFinite(sum) || sum > float.MaxValue)
                        return false;
                    resolvedDuration = (float)sum;
                    return true;
                }
                case BuffDurationPolicy.Max:
                    resolvedDuration = currentRemaining >= incomingDuration ? currentRemaining : incomingDuration;
                    return true;
                case BuffDurationPolicy.Replace:
                    resolvedDuration = incomingDuration;
                    return true;
                default:
                    return false;
            }
        }

        public static float ResolveDuration(
            float currentRemaining,
            float incomingDuration,
            bool hasExisting,
            BuffDurationPolicy policy,
            float defaultExistingRemaining = float.NaN)
        {
            if (!float.IsFinite(incomingDuration) || incomingDuration < 0f)
                throw new ArgumentOutOfRangeException(nameof(incomingDuration), "Incoming duration must be finite and non-negative.");
            if (!BuffGrantDurationSpec.IsValidPolicy(policy))
                throw new ArgumentOutOfRangeException(nameof(policy), "Undefined BuffDurationPolicy.");

            if (!hasExisting)
                return incomingDuration;

            if (policy == BuffDurationPolicy.Default)
            {
                float candidate = float.IsNaN(defaultExistingRemaining) ? currentRemaining : defaultExistingRemaining;
                if (!float.IsFinite(candidate) || candidate < 0f)
                    throw new ArgumentOutOfRangeException(nameof(defaultExistingRemaining), "Default remaining duration must be finite and non-negative.");
                return candidate;
            }

            if (!float.IsFinite(currentRemaining) || currentRemaining < 0f)
                throw new ArgumentOutOfRangeException(nameof(currentRemaining), "Current remaining duration must be finite and non-negative for explicit duration policies.");

            if (policy == BuffDurationPolicy.Extend)
            {
                double sum = (double)currentRemaining + (double)incomingDuration;
                if (!double.IsFinite(sum) || sum > float.MaxValue)
                    throw new OverflowException("Extended Buff duration overflows Single.MaxValue.");
                return (float)sum;
            }

            return policy == BuffDurationPolicy.Max
                ? (currentRemaining >= incomingDuration ? currentRemaining : incomingDuration)
                : incomingDuration;
        }

        // Absolute anchors preserve a host's first-tick and pause semantics.
        public static bool TryTickAt(float now, ref float lastTick, float interval)
        {
            if (interval <= 0 || !(now - lastTick >= interval)) return false;
            lastTick = now;
            return true;
        }

        // Legacy aggregate Buffs accumulate deltas, emitting at most one tick and dropping overshoot.
        public static bool TryAdvanceTick(float delta, ref float accumulated, float interval)
        {
            if (!(interval > 0)) return false;
            accumulated += delta;
            if (!(accumulated >= interval)) return false;
            accumulated = 0;
            return true;
        }
    }

    /// <summary>A generation is advanced by the host before resetting or reusing its activation.</summary>
    public sealed class BuffLifecycle
    {
        public int Version { get; private set; }
        public bool IsReleased { get; private set; }
        public void AdvanceGeneration() { unchecked { Version++; } }
        public void Activate() => IsReleased = false;
        public void Release() => IsReleased = true;
        public bool IsCurrent(int version) => Version == version && !IsReleased;
    }
}
