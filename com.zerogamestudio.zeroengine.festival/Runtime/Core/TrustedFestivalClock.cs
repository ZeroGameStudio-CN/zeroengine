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
        // A shared calendar is a read-only view. Only the owner may calibrate its clock.
        public IUtcClock UtcClock { get; }
        public bool UsesSharedClock { get; }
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
            localTime = localTimeConverter ?? (utc => utc.ToLocalTime());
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
            localTime = utc => utc.ToLocalTime();
        }

        public static TrustedFestivalClock FromShared(IUtcClock shared, FestivalClockOptions options = null)
            => new TrustedFestivalClock(shared, options);

        public DateTime GetCurrentLocalDate() => GetReading().ResolvedDate;

        public FestivalClockReading GetReading()
        {
            var reading = UtcClock.GetReading();
            var date = Options.TimezonePolicy == FestivalTimezonePolicy.FixedUtcOffset
                ? reading.UtcNow.AddMinutes(Options.FixedUtcOffsetMinutes)
                : localTime(reading.UtcNow);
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
            return new FestivalClockReading(date, reading.UtcNow, source, trust, reading.Reason);
        }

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
