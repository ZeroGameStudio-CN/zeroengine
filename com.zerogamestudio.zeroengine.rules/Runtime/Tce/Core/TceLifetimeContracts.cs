using System;

namespace ZeroEngine.TCE
{
    /// <summary>
    /// Immutable, self-consistent snapshot of a host-owned installation lifetime (e.g. Buff or temporary grant).
    /// TCE reads this snapshot without advancing host clocks or owning host expiry.
    /// </summary>
    public readonly struct TceLifetimeSnapshot : IEquatable<TceLifetimeSnapshot>
    {
        public static TceLifetimeSnapshot Inactive(int generation = 0, int revision = 0) =>
            new(false, false, 0f, 0f, generation, revision);

        public static TceLifetimeSnapshot Infinite(int generation = 0, int revision = 0) =>
            new(true, false, 0f, 0f, generation, revision);

        public static TceLifetimeSnapshot Finite(
            float remainingDuration,
            float totalDuration,
            int generation = 0,
            int revision = 0)
        {
            if (!float.IsFinite(remainingDuration) || remainingDuration < 0f)
                throw new ArgumentOutOfRangeException(nameof(remainingDuration), "Remaining duration must be finite and non-negative.");
            if (!float.IsFinite(totalDuration) || totalDuration < 0f)
                throw new ArgumentOutOfRangeException(nameof(totalDuration), "Total duration must be finite and non-negative.");

            float normalizedTotal = totalDuration < remainingDuration ? remainingDuration : totalDuration;
            return new(true, true, remainingDuration, normalizedTotal, generation, revision);
        }

        private TceLifetimeSnapshot(
            bool isActive,
            bool hasFiniteDuration,
            float remainingDuration,
            float totalDuration,
            int generation,
            int revision)
        {
            IsActive = isActive;
            HasFiniteDuration = hasFiniteDuration;
            RemainingDuration = remainingDuration;
            TotalDuration = totalDuration;
            Generation = generation;
            Revision = revision;
        }

        public bool IsActive { get; }
        public bool HasFiniteDuration { get; }
        public float RemainingDuration { get; }
        public float TotalDuration { get; }
        public int Generation { get; }
        public int Revision { get; }

        public float NormalizedRemaining =>
            !IsActive || !HasFiniteDuration || TotalDuration <= 0f
                ? 0f
                : Math.Clamp(RemainingDuration / TotalDuration, 0f, 1f);

        public bool Equals(TceLifetimeSnapshot other) =>
            IsActive == other.IsActive
            && HasFiniteDuration == other.HasFiniteDuration
            && RemainingDuration.Equals(other.RemainingDuration)
            && TotalDuration.Equals(other.TotalDuration)
            && Generation == other.Generation
            && Revision == other.Revision;

        public override bool Equals(object obj) => obj is TceLifetimeSnapshot other && Equals(other);

        public override int GetHashCode() =>
            HashCode.Combine(IsActive, HasFiniteDuration, RemainingDuration, TotalDuration, Generation, Revision);

        public static bool operator ==(TceLifetimeSnapshot left, TceLifetimeSnapshot right) => left.Equals(right);
        public static bool operator !=(TceLifetimeSnapshot left, TceLifetimeSnapshot right) => !left.Equals(right);
    }

    /// <summary>
    /// Host-provided read-only lifetime source bound to one specific TCE installation.
    /// Distinguishes missing provider (null), inactive/expired (false or IsActive == false),
    /// infinite (IsActive == true, HasFiniteDuration == false), and finite countdowns.
    /// </summary>
    public interface ITceLifetimeProvider
    {
        bool TryGetSnapshot(out TceLifetimeSnapshot snapshot);
    }
}
