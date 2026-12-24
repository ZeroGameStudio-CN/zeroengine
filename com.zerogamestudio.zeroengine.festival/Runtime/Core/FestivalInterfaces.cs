using System;
using System.Collections.Generic;

namespace ZeroEngine.Festival
{
    /// <summary>
    /// Supplies the current calendar date used to resolve festivals.
    /// Hosts may bridge this to platform/server UTC time or local player time.
    /// </summary>
    public interface IFestivalClock
    {
        DateTime GetCurrentLocalDate();
    }

    /// <summary>
    /// Default clock using <see cref="DateTime.Now"/> date.
    /// </summary>
    public sealed class SystemFestivalClock : IFestivalClock
    {
        public static readonly SystemFestivalClock Instance = new SystemFestivalClock();

        public DateTime GetCurrentLocalDate() => DateTime.Now.Date;
    }

    /// <summary>
    /// Deterministic fixed-date clock useful for tests and headless verification.
    /// </summary>
    public sealed class FixedFestivalClock : IFestivalTrustedClock
    {
        public DateTime CurrentDate { get; set; }
        public FestivalClockTrust Trust { get; set; } = FestivalClockTrust.Verified;

        public event Action OnClockUpdated;

        public FixedFestivalClock(DateTime date, FestivalClockTrust trust = FestivalClockTrust.Verified)
        {
            CurrentDate = date.Date;
            Trust = trust;
        }

        public DateTime GetCurrentLocalDate() => CurrentDate.Date;

        public FestivalClockReading GetReading()
        {
            DateTime day = DateTime.SpecifyKind(CurrentDate.Date, DateTimeKind.Unspecified);
            return new FestivalClockReading(
                new DateTimeOffset(day, TimeSpan.Zero),
                DateTime.SpecifyKind(day, DateTimeKind.Utc),
                FestivalClockSource.FixedTest,
                Trust,
                "FixedTest");
        }

        public void SetDateAndNotify(DateTime date)
        {
            CurrentDate = date.Date;
            OnClockUpdated?.Invoke();
        }
    }

    /// <summary>
    /// Persisted player preference for festival presentation.
    /// </summary>
    public readonly struct FestivalPreferenceState : IEquatable<FestivalPreferenceState>
    {
        public static readonly FestivalPreferenceState Auto = new FestivalPreferenceState(FestivalPreferenceMode.Auto, string.Empty);
        public static readonly FestivalPreferenceState Off = new FestivalPreferenceState(FestivalPreferenceMode.Off, string.Empty);

        public FestivalPreferenceMode Mode { get; }
        public string ForcedFestivalId { get; }

        public FestivalPreferenceState(FestivalPreferenceMode mode, string forcedFestivalId = null)
        {
            Mode = mode;
            ForcedFestivalId = mode == FestivalPreferenceMode.Force
                ? (forcedFestivalId ?? string.Empty).Trim()
                : string.Empty;
        }

        public static FestivalPreferenceState Force(string festivalId) =>
            new FestivalPreferenceState(FestivalPreferenceMode.Force, festivalId);

        public bool Equals(FestivalPreferenceState other) =>
            Mode == other.Mode &&
            string.Equals(ForcedFestivalId, other.ForcedFestivalId, StringComparison.OrdinalIgnoreCase);

        public override bool Equals(object obj) => obj is FestivalPreferenceState other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                return ((int)Mode * 397) ^ StringComparer.OrdinalIgnoreCase.GetHashCode(ForcedFestivalId ?? string.Empty);
            }
        }
    }

    /// <summary>
    /// Persistence boundary for the player's festival preference (Auto / Off / Force).
    /// </summary>
    public interface IFestivalPreferenceStore
    {
        FestivalPreferenceState Load();
        void Save(FestivalPreferenceState state);
    }

    /// <summary>
    /// Default in-memory preference store for standalone use and tests.
    /// </summary>
    public sealed class InMemoryFestivalPreferenceStore : IFestivalPreferenceStore
    {
        private FestivalPreferenceState _state;

        public InMemoryFestivalPreferenceStore(FestivalPreferenceState initial = default)
        {
            _state = initial;
        }

        public FestivalPreferenceState Load() => _state;
        public void Save(FestivalPreferenceState state) => _state = state;
    }

    /// <summary>
    /// Persistence boundary for festival reward / easter-egg claims.
    /// Hosts map claim keys onto their save slots or global storage.
    /// </summary>
    public interface IFestivalClaimStore
    {
        bool HasClaim(string claimKey);
        void SetClaim(string claimKey);
        void ClearClaim(string claimKey);
    }

    /// <summary>
    /// Optional claim store extension reporting whether a claim write was accepted by storage
    /// (e.g. returning false when the active save slot is write-protected or persistence failed).
    /// Returning true requires the claim to be immediately visible via <see cref="IFestivalClaimStore.HasClaim"/>.
    /// </summary>
    public interface IFestivalCheckedClaimStore : IFestivalClaimStore
    {
        bool TrySetClaim(string claimKey);
    }

    /// <summary>
    /// Default in-memory claim store for standalone use and tests.
    /// </summary>
    public sealed class InMemoryFestivalClaimStore : IFestivalCheckedClaimStore
    {
        private readonly HashSet<string> _claims = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public bool HasClaim(string claimKey) =>
            !string.IsNullOrWhiteSpace(claimKey) && _claims.Contains(claimKey);

        public void SetClaim(string claimKey)
        {
            TrySetClaim(claimKey);
        }

        public bool TrySetClaim(string claimKey)
        {
            if (string.IsNullOrWhiteSpace(claimKey))
                return false;
            _claims.Add(claimKey);
            return true;
        }

        public void ClearClaim(string claimKey)
        {
            if (!string.IsNullOrWhiteSpace(claimKey))
                _claims.Remove(claimKey);
        }

        public void ClearAll() => _claims.Clear();
    }
}
