#if ZE_MULTIPLAYER_HAS_FESTIVAL
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using ZeroEngine.Festival;

namespace ZeroEngine.Multiplayer.Festival
{
    /// <summary>
    /// Immutable wire representation of one active festival entry synchronized across peers.
    /// </summary>
    public sealed class ReplicatedFestivalEntry
    {
        public string Id { get; }
        public string DisplayName { get; }
        public int Priority { get; }
        public bool ExclusivePrimary { get; }
        public int OccurrenceYear { get; }
        public DateTime StartDate { get; }
        public DateTime EndDate { get; }
        public DateTime? PeakDate { get; }
        public bool IsPeakDay { get; }
        public bool IsForced { get; }

        public ReplicatedFestivalEntry(
            string id,
            string displayName,
            int priority,
            bool exclusivePrimary,
            int occurrenceYear,
            DateTime startDate,
            DateTime endDate,
            DateTime? peakDate,
            bool isPeakDay,
            bool isForced)
        {
            Id = id?.Trim() ?? string.Empty;
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? Id : displayName.Trim();
            Priority = priority;
            ExclusivePrimary = exclusivePrimary;
            OccurrenceYear = occurrenceYear;
            StartDate = startDate.Date;
            EndDate = endDate.Date;
            PeakDate = peakDate?.Date;
            IsPeakDay = isPeakDay;
            IsForced = isForced;
        }

        public static ReplicatedFestivalEntry FromActiveEntry(FestivalActiveEntry entry)
        {
            if (entry == null)
                throw new ArgumentNullException(nameof(entry));

            return new ReplicatedFestivalEntry(
                entry.Id,
                entry.DisplayName,
                entry.Priority,
                entry.ExclusivePrimary,
                entry.OccurrenceYear,
                entry.StartDate,
                entry.EndDate,
                entry.PeakDate,
                entry.IsPeakDay,
                entry.IsForced);
        }

        public FestivalActiveEntry ToActiveEntry()
        {
            return new FestivalActiveEntry(
                Id,
                DisplayName,
                Priority,
                ExclusivePrimary,
                OccurrenceYear,
                StartDate,
                EndDate,
                PeakDate,
                IsPeakDay,
                IsForced);
        }

        public bool ContentEquals(ReplicatedFestivalEntry other)
        {
            if (ReferenceEquals(this, other))
                return true;
            if (other == null)
                return false;

            return string.Equals(Id, other.Id, StringComparison.OrdinalIgnoreCase)
                && string.Equals(DisplayName, other.DisplayName, StringComparison.Ordinal)
                && Priority == other.Priority
                && ExclusivePrimary == other.ExclusivePrimary
                && OccurrenceYear == other.OccurrenceYear
                && StartDate == other.StartDate
                && EndDate == other.EndDate
                && PeakDate == other.PeakDate
                && IsPeakDay == other.IsPeakDay
                && IsForced == other.IsForced;
        }
    }

    /// <summary>
    /// Engine-free, deterministic wire representation of a <see cref="FestivalSnapshot"/>
    /// for host-to-client synchronization without reflection or Unity serialization dependencies.
    /// </summary>
    public sealed class ReplicatedFestivalState
    {
        public const int FormatVersion = 1;
        public const int MaximumActiveFestivals = 16;
        public const int MaximumEncodedLength = 8192;
        public const int MaximumTextLength = 128;

        private const string WireHeader = "ZEF1";

        public DateTime EvaluatedDate { get; }
        public FestivalPreferenceMode PreferenceMode { get; }
        public bool IsDebugOverride { get; }
        public bool IsForcedSnapshot { get; }
        public FestivalClockSource ClockSource { get; }
        public FestivalClockTrust ClockTrust { get; }
        public string PrimaryFestivalId { get; }
        public IReadOnlyList<ReplicatedFestivalEntry> ActiveFestivals { get; }

        public bool HasActiveFestival => ActiveFestivals.Count > 0;

        public ReplicatedFestivalState(
            DateTime evaluatedDate,
            FestivalPreferenceMode preferenceMode,
            bool isDebugOverride,
            bool isForcedSnapshot,
            FestivalClockSource clockSource,
            FestivalClockTrust clockTrust,
            string primaryFestivalId,
            IReadOnlyList<ReplicatedFestivalEntry> activeFestivals)
        {
            EvaluatedDate = evaluatedDate.Date;
            PreferenceMode = preferenceMode;
            IsDebugOverride = isDebugOverride;
            IsForcedSnapshot = isForcedSnapshot || preferenceMode == FestivalPreferenceMode.Force;
            ClockSource = clockSource;
            ClockTrust = clockTrust;

            if (activeFestivals == null || activeFestivals.Count == 0)
            {
                ActiveFestivals = Array.Empty<ReplicatedFestivalEntry>();
                PrimaryFestivalId = string.Empty;
                return;
            }

            int capped = Math.Min(activeFestivals.Count, MaximumActiveFestivals);
            var copy = new List<ReplicatedFestivalEntry>(capped);
            for (int i = 0; i < capped; i++)
            {
                var item = activeFestivals[i];
                if (item != null && !string.IsNullOrEmpty(item.Id))
                    copy.Add(item);
            }

            ActiveFestivals = copy.Count == 0 ? (IReadOnlyList<ReplicatedFestivalEntry>)Array.Empty<ReplicatedFestivalEntry>() : copy;
            string requestedPrimary = primaryFestivalId?.Trim() ?? string.Empty;
            if (copy.Count == 0)
            {
                PrimaryFestivalId = string.Empty;
            }
            else if (!string.IsNullOrEmpty(requestedPrimary) && ContainsId(copy, requestedPrimary))
            {
                PrimaryFestivalId = requestedPrimary;
            }
            else
            {
                PrimaryFestivalId = copy[0].Id;
            }
        }

        public static ReplicatedFestivalState Empty(DateTime evaluatedDate)
        {
            return new ReplicatedFestivalState(
                evaluatedDate,
                FestivalPreferenceMode.Auto,
                isDebugOverride: false,
                isForcedSnapshot: false,
                FestivalClockSource.OfflineLocal,
                FestivalClockTrust.UnverifiedOffline,
                primaryFestivalId: string.Empty,
                activeFestivals: Array.Empty<ReplicatedFestivalEntry>());
        }

        public static ReplicatedFestivalState FromSnapshot(FestivalSnapshot snapshot)
        {
            if (snapshot == null)
                return Empty(DateTime.MinValue);

            var entries = new List<ReplicatedFestivalEntry>(Math.Min(snapshot.ActiveFestivals.Count, MaximumActiveFestivals));
            for (int i = 0; i < snapshot.ActiveFestivals.Count && entries.Count < MaximumActiveFestivals; i++)
            {
                var entry = snapshot.ActiveFestivals[i];
                if (entry != null && !string.IsNullOrWhiteSpace(entry.Id))
                    entries.Add(ReplicatedFestivalEntry.FromActiveEntry(entry));
            }

            return new ReplicatedFestivalState(
                snapshot.EvaluatedDate,
                snapshot.PreferenceMode,
                snapshot.IsDebugOverride,
                snapshot.IsForcedSnapshot,
                snapshot.ClockSource,
                snapshot.ClockTrust,
                snapshot.PrimaryFestivalId,
                entries);
        }

        /// <summary>
        /// Materializes a <see cref="FestivalSnapshot"/> from this replicated payload.
        /// By default, peer-replicated snapshots downgrade <see cref="FestivalClockTrust.Verified"/>
        /// to <see cref="FestivalClockTrust.UnverifiedOffline"/> so an untrusted peer cannot authorize
        /// strict verified-clock rewards; trusted authoritative servers can pass <paramref name="preserveVerifiedClockTrust"/> = true.
        /// </summary>
        public FestivalSnapshot ToSnapshot(bool preserveVerifiedClockTrust = false)
        {
            FestivalClockTrust effectiveTrust = preserveVerifiedClockTrust
                ? ClockTrust
                : (ClockTrust == FestivalClockTrust.Verified ? FestivalClockTrust.UnverifiedOffline : ClockTrust);

            if (ActiveFestivals.Count == 0)
            {
                return new FestivalSnapshot(
                    EvaluatedDate,
                    PreferenceMode,
                    IsDebugOverride,
                    primaryFestival: null,
                    activeFestivals: Array.Empty<FestivalActiveEntry>(),
                    clockSource: ClockSource,
                    clockTrust: effectiveTrust,
                    isForcedSnapshot: IsForcedSnapshot);
            }

            var active = new FestivalActiveEntry[ActiveFestivals.Count];
            FestivalActiveEntry primary = null;
            for (int i = 0; i < ActiveFestivals.Count; i++)
            {
                var converted = ActiveFestivals[i].ToActiveEntry();
                active[i] = converted;
                if (primary == null
                    && !string.IsNullOrEmpty(PrimaryFestivalId)
                    && string.Equals(converted.Id, PrimaryFestivalId, StringComparison.OrdinalIgnoreCase))
                {
                    primary = converted;
                }
            }

            primary ??= active[0];
            return new FestivalSnapshot(
                EvaluatedDate,
                PreferenceMode,
                IsDebugOverride,
                primary,
                active,
                ClockSource,
                effectiveTrust,
                IsForcedSnapshot);
        }

        public bool ContentEquals(ReplicatedFestivalState other)
        {
            if (ReferenceEquals(this, other))
                return true;
            if (other == null)
                return false;

            if (EvaluatedDate != other.EvaluatedDate
                || PreferenceMode != other.PreferenceMode
                || IsDebugOverride != other.IsDebugOverride
                || IsForcedSnapshot != other.IsForcedSnapshot
                || ClockSource != other.ClockSource
                || ClockTrust != other.ClockTrust
                || !string.Equals(PrimaryFestivalId, other.PrimaryFestivalId, StringComparison.OrdinalIgnoreCase)
                || ActiveFestivals.Count != other.ActiveFestivals.Count)
            {
                return false;
            }

            for (int i = 0; i < ActiveFestivals.Count; i++)
            {
                if (!ActiveFestivals[i].ContentEquals(other.ActiveFestivals[i]))
                    return false;
            }

            return true;
        }

        public string Encode()
        {
            var sb = new StringBuilder(128 + ActiveFestivals.Count * 64);
            sb.Append(WireHeader).Append('|')
              .Append(FormatDate(EvaluatedDate)).Append('|')
              .Append((int)PreferenceMode).Append('|')
              .Append(IsDebugOverride ? '1' : '0').Append('|')
              .Append(IsForcedSnapshot ? '1' : '0').Append('|')
              .Append((int)ClockSource).Append('|')
              .Append((int)ClockTrust).Append('|')
              .Append(EscapeText(PrimaryFestivalId)).Append('|')
              .Append(ActiveFestivals.Count.ToString(CultureInfo.InvariantCulture));

            for (int i = 0; i < ActiveFestivals.Count; i++)
            {
                var e = ActiveFestivals[i];
                sb.Append('\n')
                  .Append(EscapeText(e.Id)).Append('|')
                  .Append(EscapeText(e.DisplayName)).Append('|')
                  .Append(e.Priority.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(e.ExclusivePrimary ? '1' : '0').Append('|')
                  .Append(e.OccurrenceYear.ToString(CultureInfo.InvariantCulture)).Append('|')
                  .Append(FormatDate(e.StartDate)).Append('|')
                  .Append(FormatDate(e.EndDate)).Append('|')
                  .Append(e.PeakDate.HasValue ? FormatDate(e.PeakDate.Value) : string.Empty).Append('|')
                  .Append(e.IsPeakDay ? '1' : '0').Append('|')
                  .Append(e.IsForced ? '1' : '0');
            }

            string result = sb.ToString();
            if (result.Length > MaximumEncodedLength)
                throw new InvalidOperationException($"Encoded festival payload exceeded {MaximumEncodedLength} characters.");

            return result;
        }

        public static bool TryDecode(string payload, out ReplicatedFestivalState state)
        {
            state = null;
            if (string.IsNullOrEmpty(payload) || payload.Length > MaximumEncodedLength)
                return false;

            string[] lines = payload.Split('\n');
            if (lines.Length == 0)
                return false;

            string[] header = lines[0].Split('|');
            if (header.Length != 9 || !string.Equals(header[0], WireHeader, StringComparison.Ordinal))
                return false;

            if (!TryParseDate(header[1], out DateTime evaluatedDate))
                return false;

            if (!TryParseEnum(header[2], out FestivalPreferenceMode preferenceMode))
                return false;

            if (!TryParseFlag(header[3], out bool isDebugOverride))
                return false;

            if (!TryParseFlag(header[4], out bool isForcedSnapshot))
                return false;

            if (!TryParseEnum(header[5], out FestivalClockSource clockSource))
                return false;

            if (!TryParseEnum(header[6], out FestivalClockTrust clockTrust))
                return false;

            if (!TryUnescapeText(header[7], out string primaryId))
                return false;

            if (!int.TryParse(header[8], NumberStyles.Integer, CultureInfo.InvariantCulture, out int entryCount)
                || entryCount < 0
                || entryCount > MaximumActiveFestivals
                || lines.Length != entryCount + 1)
            {
                return false;
            }

            if (entryCount == 0)
            {
                if (!string.IsNullOrEmpty(primaryId))
                    return false;

                state = new ReplicatedFestivalState(
                    evaluatedDate,
                    preferenceMode,
                    isDebugOverride,
                    isForcedSnapshot,
                    clockSource,
                    clockTrust,
                    string.Empty,
                    Array.Empty<ReplicatedFestivalEntry>());
                return true;
            }

            var entries = new List<ReplicatedFestivalEntry>(entryCount);
            for (int i = 0; i < entryCount; i++)
            {
                string[] cols = lines[i + 1].Split('|');
                if (cols.Length != 10)
                    return false;

                if (!TryUnescapeText(cols[0], out string id) || string.IsNullOrWhiteSpace(id))
                    return false;

                if (!TryUnescapeText(cols[1], out string displayName))
                    return false;

                if (!int.TryParse(cols[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int priority))
                    return false;

                if (!TryParseFlag(cols[3], out bool exclusivePrimary))
                    return false;

                if (!int.TryParse(cols[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out int occurrenceYear)
                    || occurrenceYear < 1
                    || occurrenceYear > 9999)
                {
                    return false;
                }

                if (!TryParseDate(cols[5], out DateTime startDate)
                    || !TryParseDate(cols[6], out DateTime endDate)
                    || endDate < startDate)
                {
                    return false;
                }

                DateTime? peakDate = null;
                if (!string.IsNullOrEmpty(cols[7]))
                {
                    if (!TryParseDate(cols[7], out DateTime parsedPeak))
                        return false;
                    peakDate = parsedPeak;
                }

                if (!TryParseFlag(cols[8], out bool isPeakDay)
                    || !TryParseFlag(cols[9], out bool isForced))
                {
                    return false;
                }

                entries.Add(new ReplicatedFestivalEntry(
                    id,
                    displayName,
                    priority,
                    exclusivePrimary,
                    occurrenceYear,
                    startDate,
                    endDate,
                    peakDate,
                    isPeakDay,
                    isForced));
            }

            state = new ReplicatedFestivalState(
                evaluatedDate,
                preferenceMode,
                isDebugOverride,
                isForcedSnapshot,
                clockSource,
                clockTrust,
                primaryId,
                entries);
            return true;
        }

        private static bool ContainsId(List<ReplicatedFestivalEntry> entries, string id)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                if (string.Equals(entries[i].Id, id, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private static string FormatDate(DateTime date)
        {
            return date.Date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        }

        private static bool TryParseDate(string raw, out DateTime date)
        {
            date = default;
            if (string.IsNullOrEmpty(raw) || raw.Length != 8)
                return false;

            if (!DateTime.TryParseExact(raw, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed))
                return false;

            date = parsed.Date;
            return true;
        }

        private static bool TryParseFlag(string raw, out bool value)
        {
            if (raw == "1")
            {
                value = true;
                return true;
            }
            if (raw == "0")
            {
                value = false;
                return true;
            }

            value = false;
            return false;
        }

        private static bool TryParseEnum<TEnum>(string raw, out TEnum value) where TEnum : struct
        {
            value = default;
            if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int numeric))
                return false;

            if (!Enum.IsDefined(typeof(TEnum), numeric))
                return false;

            value = (TEnum)Enum.ToObject(typeof(TEnum), numeric);
            return true;
        }

        private static string EscapeText(string value)
        {
            if (string.IsNullOrEmpty(value))
                return string.Empty;

            string trimmed = value.Length > MaximumTextLength ? value.Substring(0, MaximumTextLength) : value;
            var sb = new StringBuilder(trimmed.Length);
            for (int i = 0; i < trimmed.Length; i++)
            {
                char ch = trimmed[i];
                switch (ch)
                {
                    case '%': sb.Append("%25"); break;
                    case '|': sb.Append("%7C"); break;
                    case '\n': sb.Append("%0A"); break;
                    case '\r': sb.Append("%0D"); break;
                    default: sb.Append(ch); break;
                }
            }

            return sb.ToString();
        }

        private static bool TryUnescapeText(string raw, out string value)
        {
            value = string.Empty;
            if (string.IsNullOrEmpty(raw))
                return true;

            var sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char ch = raw[i];
                if (ch != '%')
                {
                    sb.Append(ch);
                    if (sb.Length > MaximumTextLength)
                        return false;
                    continue;
                }

                if (i + 2 >= raw.Length)
                    return false;

                string hex = raw.Substring(i + 1, 2);
                if (!int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
                    return false;

                sb.Append((char)code);
                if (sb.Length > MaximumTextLength)
                    return false;
                i += 2;
            }

            value = sb.ToString();
            return true;
        }
    }
}
#endif
