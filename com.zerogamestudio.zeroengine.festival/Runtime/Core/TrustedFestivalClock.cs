using System;
using System.Diagnostics;
using ZeroEngine.Clock;

namespace ZeroEngine.Festival
{
    /// <summary>
    /// Origin of the timestamp returned by a festival clock.
    /// </summary>
    public enum FestivalClockSource
    {
        /// <summary>Trusted platform server time (e.g. Steam, WeGame, Epic, console SDK).</summary>
        PlatformServer = 0,
        /// <summary>Trusted UTC anchor obtained from an HTTPS Date header and advanced by a monotonic clock.</summary>
        NetworkHttp = 1,
        /// <summary>Local OS clock while offline, with no rollback or in-session jump detected.</summary>
        OfflineLocal = 2,
        /// <summary>Local OS clock rejected because rollback, in-session jump, or anchor tampering was detected.</summary>
        OfflineClamped = 3,
        /// <summary>Deterministic test clock.</summary>
        FixedTest = 4
    }

    /// <summary>
    /// Trust classification for a clock reading.
    /// </summary>
    public enum FestivalClockTrust
    {
        /// <summary>Backed by a server/platform anchor and monotonic progression.</summary>
        Verified = 0,
        /// <summary>Unverified offline local clock that passed rollback and in-session jump checks.</summary>
        UnverifiedOffline = 1,
        /// <summary>Clock tampering detected (rollback below high-water mark, in-session jump, or corrupted anchor).</summary>
        Tampered = 2
    }

    /// <summary>
    /// Controls how UTC timestamps are mapped to calendar dates.
    /// </summary>
    public enum FestivalTimezonePolicy
    {
        /// <summary>Convert UTC to the player's local timezone (natural local midnight transitions).</summary>
        LocalTime = 0,
        /// <summary>Convert UTC using a fixed minute offset (immune to OS timezone tampering).</summary>
        FixedUtcOffset = 1
    }

    /// <summary>
    /// Controls how festivals behave when the device is offline and has not yet obtained a server timestamp.
    /// </summary>
    public enum FestivalOfflinePolicy
    {
        /// <summary>Allow offline activation unless tampering is detected; per-festival RequireVerifiedClock still applies.</summary>
        AllowOfflineWithAntiTamper = 0,
        /// <summary>Require a Verified (PlatformServer or NetworkHttp) reading before activating any festival automatically.</summary>
        RequireVerifiedOnly = 1
    }

    /// <summary>
    /// Rich reading produced by an <see cref="IFestivalTrustedClock"/>.
    /// </summary>
    public readonly struct FestivalClockReading
    {
        public DateTime ResolvedDate { get; }
        public DateTimeOffset ResolvedNow { get; }
        public bool HasResolvedNow { get; }
        public DateTime UtcNow { get; }
        public FestivalClockSource Source { get; }
        public FestivalClockTrust Trust { get; }
        public string DiagnosticNote { get; }

        public bool IsVerified => Trust == FestivalClockTrust.Verified;
        public bool IsTampered => Trust == FestivalClockTrust.Tampered;

        public FestivalClockReading(
            DateTime resolvedDate,
            DateTime utcNow,
            FestivalClockSource source,
            FestivalClockTrust trust,
            string diagnosticNote = null)
        {
            ResolvedDate = resolvedDate.Date;
            ResolvedNow = default;
            HasResolvedNow = false;
            UtcNow = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);
            Source = source;
            Trust = trust;
            DiagnosticNote = diagnosticNote ?? string.Empty;
        }

        public FestivalClockReading(
            DateTimeOffset resolvedNow,
            DateTime utcNow,
            FestivalClockSource source,
            FestivalClockTrust trust,
            string diagnosticNote = null)
        {
            ResolvedNow = resolvedNow;
            HasResolvedNow = true;
            ResolvedDate = resolvedNow.Date;
            UtcNow = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);
            Source = source;
            Trust = trust;
            DiagnosticNote = diagnosticNote ?? string.Empty;
        }
    }

    /// <summary>
    /// Extended festival clock exposing trust/source diagnostics and asynchronous calibration notifications.
    /// </summary>
    public interface IFestivalTrustedClock : IFestivalClock
    {
        FestivalClockReading GetReading();
        event Action OnClockUpdated;
    }

    /// <summary>
    /// Host-supplied synchronous server time provider (e.g. SteamUtils.GetServerRealTime, WeGame, Epic, console SDK).
    /// Returns false when the platform is offline or unavailable.
    /// </summary>
    public interface IFestivalPlatformTimeProvider
    {
        bool TryGetServerUtcNow(out DateTime utcNow);
    }

    /// <summary>
    /// Monotonic elapsed clock immune to OS wall-clock changes.
    /// </summary>
    public interface IFestivalMonotonicClock
    {
        TimeSpan Elapsed { get; }
    }

    /// <summary>
    /// Default monotonic clock backed by <see cref="Stopwatch"/>.
    /// </summary>
    public sealed class StopwatchMonotonicClock : IFestivalMonotonicClock
    {
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        public TimeSpan Elapsed => _stopwatch.Elapsed;
    }

    /// <summary>
    /// Signed high-water-mark record persisted across sessions to detect OS clock rollback and file tampering.
    /// </summary>
    public readonly struct FestivalTimeAnchorRecord
    {
        public long HighWaterUtcTicks { get; }
        public long LastVerifiedUtcTicks { get; }
        public string Signature { get; }

        public bool HasHighWater => HighWaterUtcTicks > 0;
        public bool HasVerified => LastVerifiedUtcTicks > 0;

        public DateTime HighWaterUtc => HasHighWater
            ? new DateTime(HighWaterUtcTicks, DateTimeKind.Utc)
            : DateTime.MinValue;

        public DateTime LastVerifiedUtc => HasVerified
            ? new DateTime(LastVerifiedUtcTicks, DateTimeKind.Utc)
            : DateTime.MinValue;

        public FestivalTimeAnchorRecord(long highWaterUtcTicks, long lastVerifiedUtcTicks, string signature)
        {
            HighWaterUtcTicks = highWaterUtcTicks;
            LastVerifiedUtcTicks = lastVerifiedUtcTicks;
            Signature = signature ?? string.Empty;
        }

        public static FestivalTimeAnchorRecord CreateSigned(DateTime highWaterUtc, DateTime lastVerifiedUtc, string salt)
            => From(UtcAnchor.CreateSigned(highWaterUtc, lastVerifiedUtc, salt));

        public bool VerifySignature(string salt) => ToAnchor().VerifySignature(salt);

        internal UtcAnchor ToAnchor() => new UtcAnchor(HighWaterUtcTicks, LastVerifiedUtcTicks, Signature);

        internal static FestivalTimeAnchorRecord From(UtcAnchor record) =>
            new FestivalTimeAnchorRecord(record.HighWaterUtcTicks, record.LastVerifiedUtcTicks, record.Signature);
    }

    /// <summary>
    /// Persistence boundary for the anti-rollback time anchor.
    /// </summary>
    public interface IFestivalTimeAnchorStore
    {
        bool TryLoad(out FestivalTimeAnchorRecord record);
        void Save(FestivalTimeAnchorRecord record);
    }

    /// <summary>
    /// In-memory anchor store for tests and non-persisted hosts.
    /// </summary>
    public sealed class InMemoryFestivalTimeAnchorStore : IFestivalTimeAnchorStore
    {
        private bool _hasRecord;
        private FestivalTimeAnchorRecord _record;

        public bool TryLoad(out FestivalTimeAnchorRecord record)
        {
            record = _record;
            return _hasRecord;
        }

        public void Save(FestivalTimeAnchorRecord record)
        {
            _record = record;
            _hasRecord = true;
        }
    }

    /// <summary>
    /// Configuration for <see cref="TrustedFestivalClock"/>.
    /// </summary>
    public sealed class FestivalClockOptions
    {
        public FestivalTimezonePolicy TimezonePolicy { get; set; } = FestivalTimezonePolicy.LocalTime;
        public int FixedUtcOffsetMinutes { get; set; } = 0;
        /// <summary>
        /// Optional explicit TimeZoneInfo used when <see cref="TimezonePolicy"/> is <see cref="FestivalTimezonePolicy.LocalTime"/>.
        /// Null defaults to <see cref="TimeZoneInfo.Local"/> dynamically.
        /// </summary>
        public TimeZoneInfo LocalTimeZone { get; set; }
        public FestivalOfflinePolicy OfflinePolicy { get; set; } = FestivalOfflinePolicy.AllowOfflineWithAntiTamper;
        public TimeSpan RollbackTolerance { get; set; } = TimeSpan.FromMinutes(10);
        public TimeSpan InSessionDriftTolerance { get; set; } = TimeSpan.FromMinutes(10);
        public TimeSpan AnchorPersistInterval { get; set; } = TimeSpan.FromMinutes(10);
        public string AnchorSalt { get; set; } = "ZeroEngine.Festival.Clock.v1";

        public FestivalClockOptions Clone()
        {
            return new FestivalClockOptions
            {
                TimezonePolicy = TimezonePolicy,
                FixedUtcOffsetMinutes = FixedUtcOffsetMinutes,
                LocalTimeZone = LocalTimeZone,
                OfflinePolicy = OfflinePolicy,
                RollbackTolerance = RollbackTolerance,
                InSessionDriftTolerance = InSessionDriftTolerance,
                AnchorPersistInterval = AnchorPersistInterval,
                AnchorSalt = AnchorSalt
            };
        }
    }

    /// <summary>Calendar view of a shared UTC clock. The legacy constructor owns a private clock.</summary>
    public sealed class TrustedFestivalClock : IFestivalTrustedClock
    {
        private readonly Func<DateTime, DateTime> localTime;
        private readonly bool hasCustomLocalConverter;
        private readonly bool customConverterPreservesTime;
        // A shared calendar is a read-only view. Only the owner may calibrate its clock.
        public IUtcClock UtcClock { get; }
        public bool UsesSharedClock { get; }
        internal bool UsesCustomLocalConverter => hasCustomLocalConverter;
        public TrustedUtcClock OwnedClock => UsesSharedClock ? null : (TrustedUtcClock)UtcClock;
        public FestivalClockOptions Options { get; }
        public bool HasVerifiedAnchor => OwnedClock?.HasFreshAnchor ?? UtcClock.TryGetVerifiedUtc(out _);

        public event Action OnClockUpdated
        {
            add => UtcClock.Calibrated += value;
            remove => UtcClock.Calibrated -= value;
        }

        public TrustedFestivalClock(
            IFestivalPlatformTimeProvider platformTime = null,
            IFestivalTimeAnchorStore anchorStore = null,
            FestivalClockOptions options = null,
            Func<DateTime> systemUtcProvider = null,
            IFestivalMonotonicClock monotonicClock = null,
            Func<DateTime, DateTime> localTimeConverter = null)
        {
            Options = options?.Clone() ?? new FestivalClockOptions();
            hasCustomLocalConverter = localTimeConverter != null;
            customConverterPreservesTime = hasCustomLocalConverter && ProbeConverterPreservesTime(localTimeConverter);
            localTime = localTimeConverter ?? (utc => ConvertUtcToLocalDateTime(utc, Options.LocalTimeZone));
            DateTime? ReadPlatform() => platformTime.TryGetServerUtcNow(out var now) ? now : (DateTime?)null;
            UtcClock = new TrustedUtcClock(platformTime == null ? null : (Func<DateTime?>)ReadPlatform,
                anchorStore == null ? null : new AnchorStore(anchorStore),
                new UtcClockOptions
                {
                    RollbackTolerance = Options.RollbackTolerance,
                    InSessionDriftTolerance = Options.InSessionDriftTolerance,
                    AnchorPersistInterval = Options.AnchorPersistInterval,
                    AnchorSalt = Options.AnchorSalt
                }, systemUtcProvider, monotonicClock == null ? null : (Func<TimeSpan>)(() => monotonicClock.Elapsed));
        }

        private TrustedFestivalClock(IUtcClock shared, FestivalClockOptions options)
        {
            UtcClock = shared ?? throw new ArgumentNullException(nameof(shared));
            UsesSharedClock = true;
            Options = options?.Clone() ?? new FestivalClockOptions();
            hasCustomLocalConverter = false;
            localTime = utc => ConvertUtcToLocalDateTime(utc, Options.LocalTimeZone);
        }

        public static TrustedFestivalClock FromShared(IUtcClock shared, FestivalClockOptions options = null)
            => new TrustedFestivalClock(shared, options);

        public DateTime GetCurrentLocalDate() => GetReading().ResolvedDate;

        public FestivalClockReading GetReading()
        {
            var reading = UtcClock.GetReading();
            DateTime utc = DateTime.SpecifyKind(reading.UtcNow, DateTimeKind.Utc);
            var source = reading.Source switch
            {
                UtcSource.Platform => FestivalClockSource.PlatformServer,
                UtcSource.Https => FestivalClockSource.NetworkHttp,
                UtcSource.Device => FestivalClockSource.OfflineLocal,
                _ => FestivalClockSource.OfflineClamped
            };
            var trust = reading.Trust switch
            {
                UtcTrust.Verified => FestivalClockTrust.Verified,
                UtcTrust.Suspicious => FestivalClockTrust.Tampered,
                _ => FestivalClockTrust.UnverifiedOffline
            };

            if (Options.TimezonePolicy == FestivalTimezonePolicy.FixedUtcOffset)
            {
                var fixedOffset = TimeSpan.FromMinutes(ClampUtcOffsetMinutes(Options.FixedUtcOffsetMinutes));
                var resolvedNow = new DateTimeOffset(utc, TimeSpan.Zero).ToOffset(fixedOffset);
                return new FestivalClockReading(resolvedNow, utc, source, trust, reading.Reason);
            }

            if (hasCustomLocalConverter)
            {
                DateTime converted = localTime(utc);
                if (customConverterPreservesTime)
                {
                    DateTime unspec = DateTime.SpecifyKind(converted, DateTimeKind.Unspecified);
                    TimeSpan inferredOffset = unspec - DateTime.SpecifyKind(utc, DateTimeKind.Unspecified);
                    if (inferredOffset.Ticks % TimeSpan.TicksPerMinute == 0
                        && inferredOffset >= TimeSpan.FromHours(-14)
                        && inferredOffset <= TimeSpan.FromHours(14))
                    {
                        var resolvedNow = new DateTimeOffset(unspec, inferredOffset);
                        return new FestivalClockReading(resolvedNow, utc, source, trust, reading.Reason);
                    }
                }
                return new FestivalClockReading(converted, utc, source, trust, reading.Reason);
            }

            TimeZoneInfo tz = Options.LocalTimeZone ?? TimeZoneInfo.Local;
            DateTimeOffset localNow = TimeZoneInfo.ConvertTime(new DateTimeOffset(utc, TimeSpan.Zero), tz);
            return new FestivalClockReading(localNow, utc, source, trust, reading.Reason);
        }

        internal DateTimeOffset ResolveDayStart(DateTime calendarDate)
        {
            if (Options.TimezonePolicy == FestivalTimezonePolicy.FixedUtcOffset)
                return ResolveDayStartFixedOffset(calendarDate, TimeSpan.FromMinutes(ClampUtcOffsetMinutes(Options.FixedUtcOffsetMinutes)));

            if (hasCustomLocalConverter)
            {
                // Preserve best-effort offset from current reading when a custom converter is injected without a TimeZoneInfo.
                var reading = GetReading();
                TimeSpan offset = reading.HasResolvedNow ? reading.ResolvedNow.Offset : TimeSpan.Zero;
                return ResolveDayStartFixedOffset(calendarDate, offset);
            }

            return ResolveDayStartInTimeZone(calendarDate, Options.LocalTimeZone ?? TimeZoneInfo.Local);
        }

        internal static DateTimeOffset ResolveDayStartFixedOffset(DateTime calendarDate, TimeSpan offset)
        {
            DateTime d = calendarDate.Date;
            return new DateTimeOffset(d.Year, d.Month, d.Day, 0, 0, 0, offset);
        }

        /// <summary>
        /// Resolves the first valid instant of <paramref name="calendarDate"/> in <paramref name="timeZone"/>:
        /// handles normal midnights, ambiguous midnights (earlier instant), nonexistent midnights
        /// (first valid wall time of that day), and whole-day skips (advances to next valid day).
        /// </summary>
        internal static DateTimeOffset ResolveDayStartInTimeZone(DateTime calendarDate, TimeZoneInfo timeZone)
        {
            TimeZoneInfo tz = timeZone ?? TimeZoneInfo.Local;
            DateTime day = calendarDate.Date;

            for (int dayStep = 0; dayStep < 7; dayStep++)
            {
                DateTime midnight = new DateTime(day.Year, day.Month, day.Day, 0, 0, 0, DateTimeKind.Unspecified);
                if (TryResolveValidWallInstant(midnight, tz, out var midnightInstant))
                    return midnightInstant;

                // Midnight does not exist on this day (spring-forward or base-offset jump across 00:00).
                // Scan minute-by-minute across the day for the first reachable wall time, then refine to the exact second.
                for (int minute = 1; minute < 1440; minute++)
                {
                    DateTime probe = midnight.AddMinutes(minute);
                    if (TryResolveValidWallInstant(probe, tz, out _))
                    {
                        DateTime refined = RefineFirstValidSecond(midnight.AddMinutes(minute - 1), probe, tz);
                        if (TryResolveValidWallInstant(refined, tz, out var refinedInstant))
                            return refinedInstant;
                    }
                }

                // Entire calendar date was skipped; advance to the next valid date.
                if (day >= DateTime.MaxValue.Date)
                    break;
                day = day.AddDays(1);
            }

            DateTime fallback = new DateTime(day.Year, day.Month, day.Day, 0, 0, 0, DateTimeKind.Unspecified);
            return new DateTimeOffset(fallback, tz.GetUtcOffset(fallback));
        }

        private static DateTime RefineFirstValidSecond(DateTime invalidLow, DateTime validHigh, TimeZoneInfo tz)
        {
            long lo = invalidLow.Ticks;
            long hi = validHigh.Ticks;
            const long oneSecond = TimeSpan.TicksPerSecond;

            while (hi - lo > oneSecond)
            {
                long mid = lo + ((hi - lo) / 2);
                mid -= mid % oneSecond;
                if (mid <= lo) mid = lo + oneSecond;
                var candidate = new DateTime(mid, DateTimeKind.Unspecified);
                if (!TryResolveValidWallInstant(candidate, tz, out _))
                    lo = mid;
                else
                    hi = mid;
            }

            return new DateTime(hi, DateTimeKind.Unspecified);
        }

        private static bool TryResolveValidWallInstant(DateTime wallTime, TimeZoneInfo tz, out DateTimeOffset instant)
        {
            instant = default;
            if (tz.IsInvalidTime(wallTime))
                return false;

            if (tz.IsAmbiguousTime(wallTime))
            {
                TimeSpan[] offsets = tz.GetAmbiguousTimeOffsets(wallTime);
                if (offsets != null && offsets.Length > 0)
                {
                    // Larger UTC offset represents the earlier UTC instant for the same wall-clock time.
                    Array.Sort(offsets, (a, b) => b.CompareTo(a));
                    for (int i = 0; i < offsets.Length; i++)
                    {
                        var candidate = new DateTimeOffset(wallTime, offsets[i]);
                        if (RoundTripsToWallTime(candidate, wallTime, tz))
                        {
                            instant = candidate;
                            return true;
                        }
                    }
                    return false;
                }
            }

            TimeSpan offset = tz.GetUtcOffset(wallTime);
            var normalCandidate = new DateTimeOffset(wallTime, offset);
            if (!RoundTripsToWallTime(normalCandidate, wallTime, tz))
                return false;

            instant = normalCandidate;
            return true;
        }

        private static bool RoundTripsToWallTime(DateTimeOffset candidate, DateTime expectedWallTime, TimeZoneInfo tz)
        {
            DateTimeOffset roundTrip = TimeZoneInfo.ConvertTime(candidate.ToUniversalTime(), tz);
            return roundTrip.DateTime == expectedWallTime && roundTrip.Offset == candidate.Offset;
        }

        private static bool ProbeConverterPreservesTime(Func<DateTime, DateTime> converter)
        {
            try
            {
                var probeA = new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
                var probeB = new DateTime(2026, 6, 15, 12, 0, 1, DateTimeKind.Utc);
                DateTime a = DateTime.SpecifyKind(converter(probeA), DateTimeKind.Unspecified);
                DateTime b = DateTime.SpecifyKind(converter(probeB), DateTimeKind.Unspecified);
                return b - a == TimeSpan.FromSeconds(1);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static int ClampUtcOffsetMinutes(int minutes) =>
            minutes < -840 ? -840 : (minutes > 840 ? 840 : minutes);

        private static DateTime ConvertUtcToLocalDateTime(DateTime utc, TimeZoneInfo tz) =>
            TimeZoneInfo.ConvertTime(new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc), TimeSpan.Zero), tz ?? TimeZoneInfo.Local).DateTime;

        public bool ApplyNetworkUtcCalibration(DateTime serverUtc) => OwnedClock?.ApplyNetworkUtcCalibration(serverUtc) == true;
        public static bool TryParseHttpDateHeader(string headerValue, out DateTime utcNow)
            => TrustedUtcClock.TryParseHttpDate(headerValue, out utcNow);

        private sealed class AnchorStore : IUtcAnchorStore
        {
            private readonly IFestivalTimeAnchorStore storage;
            internal AnchorStore(IFestivalTimeAnchorStore storage) => this.storage = storage;
            public bool TryLoad(out UtcAnchor record)
            {
                bool loaded = storage.TryLoad(out var value);
                record = value.ToAnchor();
                return loaded;
            }

            public void Save(UtcAnchor record) => storage.Save(FestivalTimeAnchorRecord.From(record));
        }
    }
}
