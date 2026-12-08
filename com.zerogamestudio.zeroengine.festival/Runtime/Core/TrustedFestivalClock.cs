using System;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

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
        {
            long hw = highWaterUtc > DateTime.MinValue ? DateTime.SpecifyKind(highWaterUtc, DateTimeKind.Utc).Ticks : 0L;
            long lv = lastVerifiedUtc > DateTime.MinValue ? DateTime.SpecifyKind(lastVerifiedUtc, DateTimeKind.Utc).Ticks : 0L;
            string sig = ComputeSignature(hw, lv, salt);
            return new FestivalTimeAnchorRecord(hw, lv, sig);
        }

        public bool VerifySignature(string salt)
        {
            if (string.IsNullOrEmpty(Signature))
                return false;

            string expected = ComputeSignature(HighWaterUtcTicks, LastVerifiedUtcTicks, salt);
            return string.Equals(Signature, expected, StringComparison.OrdinalIgnoreCase);
        }

        private static string ComputeSignature(long highWaterTicks, long lastVerifiedTicks, string salt)
        {
            string payload = $"{highWaterTicks}|{lastVerifiedTicks}|{salt ?? string.Empty}";
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(payload));
                var sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                    sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }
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

    /// <summary>
    /// Cross-platform, anti-tamper festival clock combining:
    /// 1) Optional platform server time (Steam / WeGame / Epic / console SDK),
    /// 2) Generic asynchronous HTTPS Date calibration + monotonic Stopwatch progression,
    /// 3) Signed persistent high-water-mark anti-rollback & in-session OS jump detection.
    /// </summary>
    public sealed class TrustedFestivalClock : IFestivalTrustedClock
    {
        private const int MinSaneYear = 2020;
        private const int MaxSaneYear = 2099;

        private readonly IFestivalPlatformTimeProvider _platformTime;
        private readonly IFestivalTimeAnchorStore _anchorStore;
        private readonly FestivalClockOptions _options;
        private readonly Func<DateTime> _systemUtcProvider;
        private readonly IFestivalMonotonicClock _monotonic;
        private readonly Func<DateTime, DateTime> _localTimeConverter;

        private readonly DateTime _sessionStartSystemUtc;
        private readonly TimeSpan _sessionStartMono;

        private bool _hasVerifiedAnchor;
        private DateTime _verifiedAnchorUtc;
        private TimeSpan _verifiedAnchorMono;
        private FestivalClockSource _verifiedSource;

        private DateTime _highWaterUtc = DateTime.MinValue;
        private DateTime _lastVerifiedUtc = DateTime.MinValue;
        private DateTime _lastPersistedHighWaterUtc = DateTime.MinValue;
        private bool _anchorTampered;

        public FestivalClockOptions Options => _options;
        public bool HasVerifiedAnchor => _hasVerifiedAnchor;

        public event Action OnClockUpdated;

        public TrustedFestivalClock(
            IFestivalPlatformTimeProvider platformTime = null,
            IFestivalTimeAnchorStore anchorStore = null,
            FestivalClockOptions options = null,
            Func<DateTime> systemUtcProvider = null,
            IFestivalMonotonicClock monotonicClock = null,
            Func<DateTime, DateTime> localTimeConverter = null)
        {
            _platformTime = platformTime;
            _anchorStore = anchorStore;
            _options = options != null ? options.Clone() : new FestivalClockOptions();
            _systemUtcProvider = systemUtcProvider ?? (() => DateTime.UtcNow);
            _monotonic = monotonicClock ?? new StopwatchMonotonicClock();
            _localTimeConverter = localTimeConverter ?? (utc => utc.ToLocalTime());

            _sessionStartMono = _monotonic.Elapsed;
            _sessionStartSystemUtc = NormalizeUtc(_systemUtcProvider());

            LoadAnchor();
        }

        public DateTime GetCurrentLocalDate() => GetReading().ResolvedDate;

        public FestivalClockReading GetReading()
        {
            // Tier 1: Synchronous platform server time (e.g. Steam / WeGame / Epic / console SDK).
            if (_platformTime != null && _platformTime.TryGetServerUtcNow(out DateTime platUtc))
            {
                platUtc = NormalizeUtc(platUtc);
                if (IsSaneUtc(platUtc))
                {
                    SetVerifiedAnchor(platUtc, FestivalClockSource.PlatformServer, persistImmediately: false);
                    return new FestivalClockReading(
                        ResolveCalendarDate(platUtc),
                        platUtc,
                        FestivalClockSource.PlatformServer,
                        FestivalClockTrust.Verified,
                        "PlatformServer");
                }
            }

            // Tier 2: Verified monotonic anchor (from HTTPS Date calibration or earlier platform sync).
            // Never reads OS wall clock once verified, so changing OS time mid-session has zero effect.
            if (_hasVerifiedAnchor)
            {
                TimeSpan delta = _monotonic.Elapsed - _verifiedAnchorMono;
                if (delta < TimeSpan.Zero)
                    delta = TimeSpan.Zero;

                DateTime utcNow = _verifiedAnchorUtc + delta;
                AdvanceHighWater(utcNow, isVerified: true, forcePersist: false);
                return new FestivalClockReading(
                    ResolveCalendarDate(utcNow),
                    utcNow,
                    _verifiedSource,
                    FestivalClockTrust.Verified,
                    _verifiedSource == FestivalClockSource.NetworkHttp ? "HttpDateMonotonic" : "PlatformAnchorMonotonic");
            }

            // Tier 3: Offline local fallback with anti-tamper guards.
            DateTime sysUtc = NormalizeUtc(_systemUtcProvider());

            if (_anchorTampered)
            {
                DateTime clamped = _highWaterUtc > DateTime.MinValue ? _highWaterUtc : sysUtc;
                return new FestivalClockReading(
                    ResolveCalendarDate(clamped),
                    clamped,
                    FestivalClockSource.OfflineClamped,
                    FestivalClockTrust.Tampered,
                    "AnchorSignatureTampered");
            }

            if (!IsSaneUtc(sysUtc))
            {
                DateTime clamped = _highWaterUtc > DateTime.MinValue ? _highWaterUtc : new DateTime(MinSaneYear, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                return new FestivalClockReading(
                    ResolveCalendarDate(clamped),
                    clamped,
                    FestivalClockSource.OfflineClamped,
                    FestivalClockTrust.Tampered,
                    "SystemDateOutOfRange");
            }

            // Guard A: Cross-session rollback against persisted high-water mark.
            TimeSpan rollbackTol = _options.RollbackTolerance < TimeSpan.Zero ? TimeSpan.Zero : _options.RollbackTolerance;
            if (_highWaterUtc > DateTime.MinValue && sysUtc + rollbackTol < _highWaterUtc)
            {
                return new FestivalClockReading(
                    ResolveCalendarDate(_highWaterUtc),
                    _highWaterUtc,
                    FestivalClockSource.OfflineClamped,
                    FestivalClockTrust.Tampered,
                    "ClockRollbackDetected");
            }

            // Guard B: In-session wall-clock jump (forward or backward) compared against monotonic Stopwatch.
            TimeSpan monoElapsed = _monotonic.Elapsed - _sessionStartMono;
            if (monoElapsed < TimeSpan.Zero)
                monoElapsed = TimeSpan.Zero;

            DateTime expectedSysUtc = _sessionStartSystemUtc + monoElapsed;
            TimeSpan drift = (sysUtc - expectedSysUtc).Duration();
            TimeSpan driftTol = _options.InSessionDriftTolerance < TimeSpan.Zero ? TimeSpan.Zero : _options.InSessionDriftTolerance;
            if (drift > driftTol)
            {
                return new FestivalClockReading(
                    ResolveCalendarDate(expectedSysUtc),
                    expectedSysUtc,
                    FestivalClockSource.OfflineClamped,
                    FestivalClockTrust.Tampered,
                    "InSessionClockJumpDetected");
            }

            AdvanceHighWater(sysUtc, isVerified: false, forcePersist: false);
            return new FestivalClockReading(
                ResolveCalendarDate(sysUtc),
                sysUtc,
                FestivalClockSource.OfflineLocal,
                FestivalClockTrust.UnverifiedOffline,
                "OfflineLocal");
        }

        /// <summary>
        /// Applies an authoritative UTC timestamp obtained asynchronously from an HTTPS Date header or custom server.
        /// Clears any offline tamper state and fires <see cref="OnClockUpdated"/>.
        /// </summary>
        public bool ApplyNetworkUtcCalibration(DateTime serverUtc)
        {
            serverUtc = NormalizeUtc(serverUtc);
            if (!IsSaneUtc(serverUtc))
                return false;

            SetVerifiedAnchor(serverUtc, FestivalClockSource.NetworkHttp, persistImmediately: true);
            OnClockUpdated?.Invoke();
            return true;
        }

        /// <summary>
        /// Parses a standard HTTP "Date" response header (RFC 1123 / IMF-fixdate) into a UTC <see cref="DateTime"/>.
        /// </summary>
        public static bool TryParseHttpDateHeader(string headerValue, out DateTime utcNow)
        {
            utcNow = DateTime.MinValue;
            if (string.IsNullOrWhiteSpace(headerValue))
                return false;

            if (!DateTimeOffset.TryParse(
                    headerValue.Trim(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out DateTimeOffset dto))
            {
                return false;
            }

            DateTime candidate = DateTime.SpecifyKind(dto.UtcDateTime, DateTimeKind.Utc);
            if (!IsSaneUtc(candidate))
                return false;

            utcNow = candidate;
            return true;
        }

        private void SetVerifiedAnchor(DateTime utcNow, FestivalClockSource source, bool persistImmediately)
        {
            _hasVerifiedAnchor = true;
            _verifiedAnchorUtc = utcNow;
            _verifiedAnchorMono = _monotonic.Elapsed;
            _verifiedSource = source;
            _anchorTampered = false;

            AdvanceHighWater(utcNow, isVerified: true, forcePersist: persistImmediately);
        }

        private void LoadAnchor()
        {
            if (_anchorStore == null)
                return;

            try
            {
                if (!_anchorStore.TryLoad(out FestivalTimeAnchorRecord record))
                    return;

                if (!record.VerifySignature(_options.AnchorSalt))
                {
                    _anchorTampered = true;
                    return;
                }

                if (record.HasHighWater && IsSaneUtc(record.HighWaterUtc))
                {
                    _highWaterUtc = record.HighWaterUtc;
                    _lastPersistedHighWaterUtc = record.HighWaterUtc;
                }

                if (record.HasVerified && IsSaneUtc(record.LastVerifiedUtc))
                    _lastVerifiedUtc = record.LastVerifiedUtc;
            }
            catch
            {
                // Corrupt storage payload is treated conservatively as tampered until online calibration succeeds.
                _anchorTampered = true;
            }
        }

        private void AdvanceHighWater(DateTime utcNow, bool isVerified, bool forcePersist)
        {
            bool changed = false;
            if (utcNow > _highWaterUtc)
            {
                _highWaterUtc = utcNow;
                changed = true;
            }

            if (isVerified && utcNow > _lastVerifiedUtc)
            {
                _lastVerifiedUtc = utcNow;
                changed = true;
            }

            if (_anchorStore == null || (!changed && !forcePersist))
                return;

            TimeSpan interval = _options.AnchorPersistInterval < TimeSpan.Zero ? TimeSpan.Zero : _options.AnchorPersistInterval;
            bool shouldPersist = forcePersist
                || _lastPersistedHighWaterUtc == DateTime.MinValue
                || (_highWaterUtc - _lastPersistedHighWaterUtc) >= interval;

            if (!shouldPersist)
                return;

            try
            {
                var record = FestivalTimeAnchorRecord.CreateSigned(_highWaterUtc, _lastVerifiedUtc, _options.AnchorSalt);
                _anchorStore.Save(record);
                _lastPersistedHighWaterUtc = _highWaterUtc;
            }
            catch
            {
                // Never break gameplay if storage is temporarily write-protected.
            }
        }

        private DateTime ResolveCalendarDate(DateTime utcNow)
        {
            if (_options.TimezonePolicy == FestivalTimezonePolicy.FixedUtcOffset)
                return utcNow.AddMinutes(_options.FixedUtcOffsetMinutes).Date;

            return _localTimeConverter(utcNow).Date;
        }

        private static DateTime NormalizeUtc(DateTime value)
        {
            if (value.Kind == DateTimeKind.Utc)
                return value;
            if (value.Kind == DateTimeKind.Local)
                return value.ToUniversalTime();
            return DateTime.SpecifyKind(value, DateTimeKind.Utc);
        }

        private static bool IsSaneUtc(DateTime utc) => utc.Year >= MinSaneYear && utc.Year <= MaxSaneYear;
    }
}
