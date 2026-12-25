using System;

namespace ZeroEngine.Multiplayer.Motion
{
    /// <summary>
    /// Canonical session timing contract separating real-time gameplay durations (in seconds)
    /// from tick-rate-dependent simulation and network queue budgets.
    /// Provides a deterministic compatibility fingerprint so mismatched tick rates or wire
    /// schemas fail closed during handshake.
    /// </summary>
    [Serializable]
    public readonly struct SessionTimingProfile : IEquatable<SessionTimingProfile>
    {
        public readonly ushort TickRate;
        public readonly byte StateInterpolationTicks;
        public readonly bool DropExcessiveReplicates;
        public readonly ushort MaxReplayBudgetTicks;
        public readonly ushort WireSchemaVersion;

        public readonly double CountdownSeconds;
        public readonly double ReconnectGraceSeconds;
        public readonly double DeathLingerSeconds;
        public readonly double InputHistorySeconds;
        public readonly double FutureInputLeadSeconds;
        public readonly double SpeculativeHoldSeconds;
        public readonly double MaxLagCompensationSeconds;

        public SessionTimingProfile(
            ushort tickRate,
            byte stateInterpolationTicks,
            bool dropExcessiveReplicates,
            ushort maxReplayBudgetTicks,
            ushort wireSchemaVersion,
            double countdownSeconds = 3.0,
            double reconnectGraceSeconds = 10.0,
            double deathLingerSeconds = 1.5,
            double inputHistorySeconds = 3.0,
            double futureInputLeadSeconds = 0.25,
            double speculativeHoldSeconds = 0.067,
            double maxLagCompensationSeconds = 0.15)
        {
            if (tickRate < 10 || tickRate > 240)
                throw new ArgumentOutOfRangeException(nameof(tickRate), "TickRate must be in 10..240.");
            if (maxReplayBudgetTicks < 1 || maxReplayBudgetTicks > 64)
                throw new ArgumentOutOfRangeException(nameof(maxReplayBudgetTicks), "MaxReplayBudgetTicks must be in 1..64.");
            if (wireSchemaVersion == 0)
                throw new ArgumentOutOfRangeException(nameof(wireSchemaVersion), "WireSchemaVersion must be >= 1.");
            ValidateNonNegativeFinite(countdownSeconds, nameof(countdownSeconds));
            ValidateNonNegativeFinite(reconnectGraceSeconds, nameof(reconnectGraceSeconds));
            ValidateNonNegativeFinite(deathLingerSeconds, nameof(deathLingerSeconds));
            ValidateNonNegativeFinite(inputHistorySeconds, nameof(inputHistorySeconds));
            ValidateNonNegativeFinite(futureInputLeadSeconds, nameof(futureInputLeadSeconds));
            ValidateNonNegativeFinite(speculativeHoldSeconds, nameof(speculativeHoldSeconds));
            if (!double.IsFinite(maxLagCompensationSeconds) || maxLagCompensationSeconds < 0.0 || maxLagCompensationSeconds > 0.25)
                throw new ArgumentOutOfRangeException(nameof(maxLagCompensationSeconds), "MaxLagCompensationSeconds must be in 0..0.25.");

            TickRate = tickRate;
            StateInterpolationTicks = stateInterpolationTicks;
            DropExcessiveReplicates = dropExcessiveReplicates;
            MaxReplayBudgetTicks = maxReplayBudgetTicks;
            WireSchemaVersion = wireSchemaVersion;
            CountdownSeconds = countdownSeconds;
            ReconnectGraceSeconds = reconnectGraceSeconds;
            DeathLingerSeconds = deathLingerSeconds;
            InputHistorySeconds = inputHistorySeconds;
            FutureInputLeadSeconds = futureInputLeadSeconds;
            SpeculativeHoldSeconds = speculativeHoldSeconds;
            MaxLagCompensationSeconds = maxLagCompensationSeconds;
        }

        public double TickDeltaSeconds => 1.0 / TickRate;
        public uint CountdownTicks => SecondsToTicks(CountdownSeconds);
        public uint ReconnectGraceTicks => SecondsToTicks(ReconnectGraceSeconds);
        public uint DeathLingerTicks => SecondsToTicks(DeathLingerSeconds);
        public uint InputHistoryTicks => SecondsToTicks(InputHistorySeconds);
        public uint FutureInputLeadTicks => SecondsToTicks(FutureInputLeadSeconds);
        public uint SpeculativeHoldTicks => SecondsToTicks(SpeculativeHoldSeconds);
        public uint MaxLagCompensationTicks => SecondsToTicks(MaxLagCompensationSeconds);

        public static SessionTimingProfile Create30HzLegacy(ushort wireSchemaVersion = 1) =>
            new SessionTimingProfile(
                tickRate: 30,
                stateInterpolationTicks: 1,
                dropExcessiveReplicates: false,
                maxReplayBudgetTicks: 8,
                wireSchemaVersion: wireSchemaVersion);

        public static SessionTimingProfile Create50HzAction(
            ushort wireSchemaVersion = 2,
            byte stateInterpolationTicks = 2,
            bool dropExcessiveReplicates = true) =>
            new SessionTimingProfile(
                tickRate: 50,
                stateInterpolationTicks: stateInterpolationTicks,
                dropExcessiveReplicates: dropExcessiveReplicates,
                maxReplayBudgetTicks: 8,
                wireSchemaVersion: wireSchemaVersion);

        public uint SecondsToTicks(double seconds)
        {
            if (!double.IsFinite(seconds) || seconds <= 0.0)
                return 0u;
            return checked((uint)Math.Max(1d, Math.Ceiling(seconds * TickRate - 1e-9d)));
        }

        /// <summary>
        /// Computes a stable 64-bit FNV-1a fingerprint over protocol-relevant timing fields so peers
        /// with mismatched tick rates, wire schemas, or round durations fail closed during handshake.
        /// </summary>
        public ulong ComputeCompatibilityFingerprint()
        {
            ulong hash = 14695981039346656037ul;
            Mix(ref hash, TickRate);
            Mix(ref hash, WireSchemaVersion);
            Mix(ref hash, CountdownTicks);
            Mix(ref hash, ReconnectGraceTicks);
            Mix(ref hash, DeathLingerTicks);
            Mix(ref hash, MaxLagCompensationTicks);
            return hash;
        }

        public bool Equals(SessionTimingProfile other) =>
            TickRate == other.TickRate
            && StateInterpolationTicks == other.StateInterpolationTicks
            && DropExcessiveReplicates == other.DropExcessiveReplicates
            && MaxReplayBudgetTicks == other.MaxReplayBudgetTicks
            && WireSchemaVersion == other.WireSchemaVersion
            && Math.Abs(CountdownSeconds - other.CountdownSeconds) <= 1e-6d
            && Math.Abs(ReconnectGraceSeconds - other.ReconnectGraceSeconds) <= 1e-6d
            && Math.Abs(DeathLingerSeconds - other.DeathLingerSeconds) <= 1e-6d
            && Math.Abs(InputHistorySeconds - other.InputHistorySeconds) <= 1e-6d
            && Math.Abs(FutureInputLeadSeconds - other.FutureInputLeadSeconds) <= 1e-6d
            && Math.Abs(SpeculativeHoldSeconds - other.SpeculativeHoldSeconds) <= 1e-6d
            && Math.Abs(MaxLagCompensationSeconds - other.MaxLagCompensationSeconds) <= 1e-6d;

        public override bool Equals(object obj) => obj is SessionTimingProfile other && Equals(other);

        public override int GetHashCode() => ComputeCompatibilityFingerprint().GetHashCode();

        private static void ValidateNonNegativeFinite(double value, string paramName)
        {
            if (!double.IsFinite(value) || value < 0.0 || value > 3600.0)
                throw new ArgumentOutOfRangeException(paramName, "Duration must be finite and in 0..3600 seconds.");
        }

        private static void Mix(ref ulong hash, ulong value)
        {
            for (int i = 0; i < 8; i++)
            {
                hash ^= (byte)((value >> (i * 8)) & 0xFFul);
                hash *= 1099511628211ul;
            }
        }
    }
}
