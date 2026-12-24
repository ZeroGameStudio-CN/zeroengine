using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("ZeroEngine.Clock.Unity")]
[assembly: InternalsVisibleTo("ZeroEngine.Clock.Tests.Editor")]

namespace ZeroEngine.Clock
{
    public enum UtcSource { Unknown, Platform, Https, Device, Clamped }
    public enum UtcTrust { Unverified, Verified, Suspicious }

    public readonly struct UtcReading
    {
        public DateTime UtcNow { get; }
        public UtcSource Source { get; }
        public UtcTrust Trust { get; }
        public string Reason { get; }
        public bool IsVerified => Trust == UtcTrust.Verified;

        internal UtcReading(DateTime utc, UtcSource source, UtcTrust trust, string reason)
        {
            UtcNow = utc;
            Source = source;
            Trust = trust;
            Reason = reason;
        }
    }

    public interface IUtcClock
    {
        event Action Calibrated;
        UtcReading GetReading();
        bool TryGetVerifiedUtc(out DateTime utc);
    }

    public sealed class UtcClockOptions
    {
        public TimeSpan PlatformPollInterval { get; set; } = TimeSpan.FromMinutes(1);
        public TimeSpan MaxVerifiedAge { get; set; } = TimeSpan.FromHours(24);
        public TimeSpan RollbackTolerance { get; set; } = TimeSpan.FromMinutes(10);
        public TimeSpan InSessionDriftTolerance { get; set; } = TimeSpan.FromMinutes(10);
        public TimeSpan AnchorPersistInterval { get; set; } = TimeSpan.FromMinutes(10);
        public string AnchorSalt { get; set; } = "ZeroEngine.Clock.v1";
        internal UtcClockOptions Copy() => (UtcClockOptions)MemberwiseClone();
    }

    /// <summary>
    /// One instance per application, used on its owning thread. The platform callback
    /// must be a cheap SDK read returning null when unavailable. No network I/O here.
    /// </summary>
    public sealed class TrustedUtcClock : IUtcClock
    {
        private readonly UtcClockOptions options;
        private readonly Func<DateTime?> platform;
        private readonly IUtcAnchorStore store;
        private readonly Func<TimeSpan> elapsed;
        private readonly Func<DateTime> device;
        private readonly DateTime startedUtc;
        private readonly TimeSpan startedAt;
        private TimeSpan nextPoll, nextSave, sampledAt;
        private DateTime sampleUtc, highWater, lastVerified;
        private UtcSource source;
        private bool invalidRecord;

        public TrustedUtcClock(Func<DateTime?> platformUtc = null, IUtcAnchorStore store = null,
            UtcClockOptions options = null, Func<DateTime> deviceUtc = null, Func<TimeSpan> elapsed = null)
        {
            this.options = options?.Copy() ?? new UtcClockOptions();
            this.store = store;
            platform = platformUtc;
            device = deviceUtc ?? (() => DateTime.UtcNow);
            if (elapsed == null)
            {
                var timer = Stopwatch.StartNew();
                elapsed = () => timer.Elapsed;
            }
            this.elapsed = elapsed;
            startedAt = elapsed();
            startedUtc = Utc(device());
            Restore();
        }

        public event Action Calibrated;
        public bool HasAnchor => source != UtcSource.Unknown;
        public bool HasFreshAnchor => HasAnchor && Fresh(elapsed() - sampledAt);
        public bool HasRecentPlatformSample => RecentPlatform(elapsed());
        public DateTime UtcNow => GetReading().UtcNow;

        public bool TryGetVerifiedUtc(out DateTime utc)
        {
            var reading = GetReading();
            utc = reading.IsVerified ? reading.UtcNow : default;
            return reading.IsVerified;
        }

        public UtcReading GetReading() => GetReadingAt(elapsed(), allowPlatformPoll: true);

        internal UtcReading GetReadingAt(TimeSpan now, bool allowPlatformPoll = true)
        {
            if (allowPlatformPoll && platform != null && now >= nextPoll)
                Poll(now);

            if (!HasAnchor) return Offline(now);

            TimeSpan age = NonNegative(now - sampledAt);
            DateTime current = sampleUtc + age;
            bool fresh = Fresh(now - sampledAt);
            Advance(current, fresh, now);
            string note = !fresh ? "AnchorExpired" : source == UtcSource.Https
                ? "HttpDateMonotonic" : age == TimeSpan.Zero ? "PlatformServer" : "PlatformAnchorMonotonic";
            return new UtcReading(current, source, fresh ? UtcTrust.Verified : UtcTrust.Unverified, note);
        }

        internal bool HasRecentPlatformSampleAt(TimeSpan now) => RecentPlatform(now);

        /// <summary>Use on foreground or network change. A failed attempt keeps holdover.</summary>
        public bool RefreshPlatform() => RefreshPlatformAt(elapsed());

        internal bool RefreshPlatformAt(TimeSpan now)
        {
            if (platform == null || !Poll(now)) return false;
            Calibrated?.Invoke();
            return true;
        }

        private bool Poll(TimeSpan now)
        {
            nextPoll = now + NonNegative(options.PlatformPollInterval);
            DateTime? value;
            try { value = platform(); }
            catch (Exception) { return false; }
            if (!value.HasValue || !Valid(value.Value)) return false;
            Accept(Utc(value.Value), UtcSource.Platform, now);
            return true;
        }

        /// <summary>Apply a validated response. A recent platform sample wins an HTTP race.</summary>
        public bool ApplyNetworkUtcCalibration(DateTime utc) => ApplyNetworkUtcCalibrationAt(utc, elapsed());

        internal bool ApplyNetworkUtcCalibrationAt(DateTime utc, TimeSpan now)
        {
            if (!Valid(utc)) return false;
            if (RecentPlatform(now)) return false;
            Accept(Utc(utc), UtcSource.Https, now);
            Calibrated?.Invoke();
            return true;
        }

        /// <summary>
        /// Clears any active verified holdover anchor (for example after a monotonic timer fault)
        /// while retaining persisted high-water anti-rollback state.
        /// </summary>
        public void InvalidateVerifiedAnchor()
        {
            source = UtcSource.Unknown;
            sampleUtc = default;
            sampledAt = default;
        }

        private void Accept(DateTime utc, UtcSource origin, TimeSpan now)
        {
            // A genuine correction can move backwards, e.g. after an offline future date.
            bool repair = invalidRecord || highWater - utc > NonNegative(options.RollbackTolerance);
            if (repair) highWater = lastVerified = default;
            if (!HasAnchor || repair) nextSave = now;
            invalidRecord = false;
            source = origin;
            sampleUtc = utc;
            sampledAt = now;
            Advance(utc, true, now);
        }

        private UtcReading Offline(TimeSpan now)
        {
            DateTime utc = Utc(device());
            if (invalidRecord)
                return Suspect(Valid(utc) ? utc : Minimum, "AnchorSignatureTampered");
            if (!Valid(utc))
                return Suspect(highWater == default ? Minimum : highWater, "SystemDateOutOfRange");
            if (highWater - utc > NonNegative(options.RollbackTolerance))
                return Suspect(highWater, "ClockRollbackDetected");
            if (!Valid(startedUtc)) return Suspect(utc, "SystemDateOutOfRange");
            DateTime expected = startedUtc + NonNegative(now - startedAt);
            if ((utc - expected).Duration() > NonNegative(options.InSessionDriftTolerance))
                return Suspect(expected, "InSessionClockJumpDetected");
            Advance(utc, false, now);
            return new UtcReading(utc, UtcSource.Device, UtcTrust.Unverified, "OfflineLocal");
        }

        private static UtcReading Suspect(DateTime utc, string reason) =>
            new UtcReading(utc, UtcSource.Clamped, UtcTrust.Suspicious, reason);

        private void Restore()
        {
            if (store == null) return;
            try
            {
                if (!store.TryLoad(out var record)) return;
                if (record.LastVerifiedUtcTicks < 0 || !record.VerifySignature(options.AnchorSalt) ||
                    !Valid(record.HighWaterUtc) || (record.HasVerified &&
                    (!Valid(record.LastVerifiedUtc) || record.LastVerifiedUtc > record.HighWaterUtc)))
                {
                    invalidRecord = true;
                    return;
                }
                highWater = record.HighWaterUtc;
                lastVerified = record.LastVerifiedUtc;
                // Persisted values only detect rollback. Trust starts afresh each run.
                nextSave = startedAt + NonNegative(options.AnchorPersistInterval);
            }
            catch (Exception) { invalidRecord = true; }
        }

        private void Advance(DateTime utc, bool verified, TimeSpan now)
        {
            if (utc > highWater) highWater = utc;
            if (verified && utc > lastVerified) lastVerified = utc;
            if (store == null || now < nextSave) return;
            nextSave = now + NonNegative(options.AnchorPersistInterval);
            try { store.Save(UtcAnchor.CreateSigned(highWater, lastVerified, options.AnchorSalt)); }
            catch (Exception) { /* Storage failure must not stop gameplay or retry every read. */ }
        }

        public static bool TryParseHttpDate(string header, out DateTime utc)
        {
            if (DateTime.TryParseExact(header, "R", CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out utc) && Valid(utc))
                return true;
            utc = default;
            return false;
        }

        private static readonly DateTime Minimum = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private bool Fresh(TimeSpan age) => age >= TimeSpan.Zero && age <= options.MaxVerifiedAge;
        private bool RecentPlatform(TimeSpan now) => source == UtcSource.Platform &&
            now - sampledAt < options.PlatformPollInterval && Fresh(now - sampledAt);
        internal static bool IsValidUtc(DateTime value) => Valid(value);
        private static bool Valid(DateTime value) => value.Year >= 2020 && value.Year <= 2099;
        private static DateTime Utc(DateTime value) => value.Kind == DateTimeKind.Local ?
            value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);
        private static TimeSpan NonNegative(TimeSpan delta) => delta > TimeSpan.Zero ? delta : TimeSpan.Zero;
    }
}
