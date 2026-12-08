using System;
using System.Collections.Generic;

namespace ZeroEngine.Festival
{
    /// <summary>
    /// Core festival resolver, preference coordinator, debug override manager, and change broadcaster.
    /// Completely independent of UnityEngine.
    /// </summary>
    public sealed class FestivalService
    {
        private readonly List<FestivalRuleDefinition> _definitions = new List<FestivalRuleDefinition>();
        private readonly Dictionary<string, FestivalRuleDefinition> _byId = new Dictionary<string, FestivalRuleDefinition>(StringComparer.OrdinalIgnoreCase);

        private IFestivalClock _clock;
        private IFestivalTrustedClock _subscribedTrustedClock;
        private IFestivalPreferenceStore _preferenceStore;
        private FestivalClaimLedger _claimLedger;

        private FestivalPreferenceState _preference;
        private FestivalOfflinePolicy _offlinePolicy = FestivalOfflinePolicy.AllowOfflineWithAntiTamper;
        private DateTime? _debugDateOverride;
        private string _debugFestivalOverrideId;
        private bool _debugDisableOverride;

        public FestivalSnapshot Current { get; private set; }
        public FestivalClockReading LastClockReading { get; private set; }
        public FestivalOfflinePolicy OfflinePolicy => _offlinePolicy;
        public FestivalClaimLedger Claims => _claimLedger;
        public FestivalPreferenceState Preference => _preference;
        public DateTime? DebugDateOverride => _debugDateOverride;
        public string DebugFestivalOverrideId => _debugFestivalOverrideId;
        public bool IsDebugDisabled => _debugDisableOverride;
        public IReadOnlyList<FestivalRuleDefinition> Definitions => _definitions;

        public event Action<FestivalSnapshot> OnChanged;

        public FestivalService(
            IEnumerable<FestivalRuleDefinition> definitions = null,
            IFestivalClock clock = null,
            IFestivalPreferenceStore preferenceStore = null,
            IFestivalClaimStore claimStore = null,
            FestivalOfflinePolicy offlinePolicy = FestivalOfflinePolicy.AllowOfflineWithAntiTamper)
        {
            _offlinePolicy = offlinePolicy;
            BindClock(clock ?? SystemFestivalClock.Instance);
            _preferenceStore = preferenceStore ?? new InMemoryFestivalPreferenceStore();
            _claimLedger = new FestivalClaimLedger(claimStore);
            _preference = _preferenceStore.Load();

            if (definitions != null)
                ReplaceDefinitions(definitions, notify: false);

            Current = EvaluateNow();
        }

        public void SetClock(IFestivalClock clock, bool refresh = true)
        {
            BindClock(clock ?? SystemFestivalClock.Instance);
            if (refresh)
                Refresh();
        }

        public void SetOfflinePolicy(FestivalOfflinePolicy policy, bool refresh = true)
        {
            _offlinePolicy = policy;
            if (refresh)
                Refresh();
        }

        private void BindClock(IFestivalClock clock)
        {
            if (_subscribedTrustedClock != null)
            {
                _subscribedTrustedClock.OnClockUpdated -= HandleClockUpdated;
                _subscribedTrustedClock = null;
            }

            _clock = clock;
            if (_clock is IFestivalTrustedClock trusted)
            {
                _subscribedTrustedClock = trusted;
                _subscribedTrustedClock.OnClockUpdated += HandleClockUpdated;
            }
        }

        private void HandleClockUpdated()
        {
            Refresh();
        }

        public void SetPreferenceStore(IFestivalPreferenceStore store, bool reload = true)
        {
            _preferenceStore = store ?? new InMemoryFestivalPreferenceStore();
            if (reload)
            {
                _preference = _preferenceStore.Load();
                Refresh();
            }
        }

        public void SetClaimStore(IFestivalClaimStore store, string keyPrefix = "festival.claim")
        {
            _claimLedger = new FestivalClaimLedger(store, keyPrefix);
        }

        public void ReplaceDefinitions(IEnumerable<FestivalRuleDefinition> definitions, bool notify = true)
        {
            _definitions.Clear();
            _byId.Clear();

            if (definitions != null)
            {
                foreach (var def in definitions)
                {
                    if (def == null || _byId.ContainsKey(def.Id))
                        continue;
                    _definitions.Add(def);
                    _byId[def.Id] = def;
                }
            }

            if (notify)
                Refresh();
            else
                Current = EvaluateNow();
        }

        public bool TryGetDefinition(string festivalId, out FestivalRuleDefinition definition)
        {
            definition = null;
            return !string.IsNullOrWhiteSpace(festivalId) && _byId.TryGetValue(festivalId.Trim(), out definition);
        }

        public void SetPreference(FestivalPreferenceState preference, bool persist = true)
        {
            _preference = preference;
            if (persist)
                _preferenceStore.Save(_preference);
            Refresh();
        }

        public void SetDebugDateOverride(DateTime date)
        {
            _debugDisableOverride = false;
            _debugFestivalOverrideId = null;
            _debugDateOverride = date.Date;
            Refresh();
        }

        public void SetDebugFestivalOverride(string festivalId)
        {
            if (string.IsNullOrWhiteSpace(festivalId))
            {
                ClearDebugOverride();
                return;
            }

            _debugDisableOverride = false;
            _debugDateOverride = null;
            _debugFestivalOverrideId = festivalId.Trim();
            Refresh();
        }

        public void SetDebugDisableAll()
        {
            _debugDateOverride = null;
            _debugFestivalOverrideId = null;
            _debugDisableOverride = true;
            Refresh();
        }

        public void ClearDebugOverride()
        {
            if (!_debugDateOverride.HasValue && string.IsNullOrEmpty(_debugFestivalOverrideId) && !_debugDisableOverride)
                return;

            _debugDateOverride = null;
            _debugFestivalOverrideId = null;
            _debugDisableOverride = false;
            Refresh();
        }

        /// <summary>
        /// Re-evaluates the active snapshot from clock, preference, and debug overrides.
        /// Broadcasts <see cref="OnChanged"/> whenever the resolved state changes.
        /// </summary>
        public FestivalSnapshot Refresh(bool forceNotify = false)
        {
            FestivalSnapshot next = EvaluateNow();
            bool changed = forceNotify || Current == null || !next.ContentEquals(Current);
            Current = next;
            if (changed)
                OnChanged?.Invoke(next);
            return next;
        }

        public bool IsActive(string festivalId) => Current != null && Current.IsActive(festivalId);
        public bool IsPrimary(string festivalId) => Current != null && Current.IsPrimary(festivalId);
        public bool IsPeakDay(string festivalId) => Current != null && Current.IsPeakDay(festivalId);

        public FestivalSnapshot EvaluateNow()
        {
            FestivalClockReading reading = ReadClock();
            LastClockReading = reading;
            DateTime clockDate = reading.ResolvedDate;

            if (_debugDisableOverride)
            {
                return new FestivalSnapshot(
                    clockDate,
                    _preference.Mode,
                    isDebugOverride: true,
                    primaryFestival: null,
                    activeFestivals: Array.Empty<FestivalActiveEntry>(),
                    clockSource: reading.Source,
                    clockTrust: reading.Trust);
            }

            if (!string.IsNullOrEmpty(_debugFestivalOverrideId))
            {
                return BuildForcedSnapshot(
                    clockDate,
                    _debugFestivalOverrideId,
                    _preference.Mode,
                    isDebugOverride: true,
                    clockSource: reading.Source,
                    clockTrust: reading.Trust);
            }

            if (_debugDateOverride.HasValue)
            {
                return EvaluateDate(
                    _debugDateOverride.Value,
                    _preference.Mode,
                    isDebugOverride: true,
                    clockSource: reading.Source,
                    clockTrust: reading.Trust,
                    enforceVerifiedClock: false);
            }

            switch (_preference.Mode)
            {
                case FestivalPreferenceMode.Off:
                    return FestivalSnapshot.Empty(clockDate, FestivalPreferenceMode.Off, reading.Source, reading.Trust);

                case FestivalPreferenceMode.Force:
                    return BuildForcedSnapshot(
                        clockDate,
                        _preference.ForcedFestivalId,
                        FestivalPreferenceMode.Force,
                        isDebugOverride: false,
                        clockSource: reading.Source,
                        clockTrust: reading.Trust);

                case FestivalPreferenceMode.Auto:
                default:
                    if (reading.Trust == FestivalClockTrust.Tampered)
                        return FestivalSnapshot.Empty(clockDate, FestivalPreferenceMode.Auto, reading.Source, FestivalClockTrust.Tampered);

                    if (_offlinePolicy == FestivalOfflinePolicy.RequireVerifiedOnly && !reading.IsVerified)
                        return FestivalSnapshot.Empty(clockDate, FestivalPreferenceMode.Auto, reading.Source, reading.Trust);

                    return EvaluateDate(
                        clockDate,
                        FestivalPreferenceMode.Auto,
                        isDebugOverride: false,
                        clockSource: reading.Source,
                        clockTrust: reading.Trust,
                        enforceVerifiedClock: true);
            }
        }

        private FestivalClockReading ReadClock()
        {
            IFestivalClock activeClock = _clock ?? SystemFestivalClock.Instance;
            if (activeClock is IFestivalTrustedClock trusted)
                return trusted.GetReading();

            DateTime localDate = activeClock.GetCurrentLocalDate().Date;
            return new FestivalClockReading(
                localDate,
                DateTime.SpecifyKind(localDate, DateTimeKind.Utc),
                FestivalClockSource.OfflineLocal,
                FestivalClockTrust.UnverifiedOffline,
                "LegacyClock");
        }

        /// <summary>
        /// Pure evaluation for any Gregorian date (ignoring player preference and debug overrides).
        /// Useful for Editor previews and unit tests.
        /// </summary>
        public FestivalSnapshot EvaluateDate(
            DateTime date,
            FestivalPreferenceMode preferenceMode = FestivalPreferenceMode.Auto,
            bool isDebugOverride = false,
            FestivalClockSource clockSource = FestivalClockSource.FixedTest,
            FestivalClockTrust clockTrust = FestivalClockTrust.Verified,
            bool enforceVerifiedClock = false)
        {
            DateTime d = date.Date;
            var matches = new List<FestivalActiveEntry>();

            for (int i = 0; i < _definitions.Count; i++)
            {
                FestivalRuleDefinition def = _definitions[i];
                if (enforceVerifiedClock && def.RequireVerifiedClock && clockTrust != FestivalClockTrust.Verified)
                    continue;

                if (def.TryMatch(d, out var occurrence))
                {
                    matches.Add(new FestivalActiveEntry(
                        def.Id,
                        def.DisplayName,
                        def.Priority,
                        def.ExclusivePrimary,
                        occurrence.OccurrenceYear,
                        occurrence.StartDate,
                        occurrence.EndDate,
                        occurrence.PeakDate,
                        occurrence.IsPeak(d),
                        isForced: false));
                }
            }

            if (matches.Count == 0)
                return new FestivalSnapshot(d, preferenceMode, isDebugOverride, null, Array.Empty<FestivalActiveEntry>(), clockSource, clockTrust);

            matches.Sort(CompareActiveEntries);
            FestivalActiveEntry primary = matches[0];

            // If primary is exclusive, keep only entries at the same priority or explicitly non-blocked;
            // primary always stays first.
            if (primary.ExclusivePrimary && matches.Count > 1)
            {
                var filtered = new List<FestivalActiveEntry>(matches.Count) { primary };
                for (int i = 1; i < matches.Count; i++)
                {
                    if (!matches[i].ExclusivePrimary)
                        filtered.Add(matches[i]);
                }
                matches = filtered;
            }

            return new FestivalSnapshot(d, preferenceMode, isDebugOverride, primary, matches, clockSource, clockTrust);
        }

        /// <summary>
        /// Builds a pure forced snapshot for a single festival ID without mutating service state.
        /// </summary>
        public FestivalSnapshot BuildForcedSnapshot(
            DateTime referenceDate,
            string festivalId,
            FestivalPreferenceMode preferenceMode = FestivalPreferenceMode.Force,
            bool isDebugOverride = true,
            FestivalClockSource clockSource = FestivalClockSource.FixedTest,
            FestivalClockTrust clockTrust = FestivalClockTrust.Verified)
        {
            DateTime d = referenceDate.Date;
            if (!TryGetDefinition(festivalId, out var def))
                return new FestivalSnapshot(d, preferenceMode, isDebugOverride, null, Array.Empty<FestivalActiveEntry>(), clockSource, clockTrust);

            var yearOccurrences = new List<FestivalOccurrence>(2);
            def.CollectYearOccurrences(d.Year, yearOccurrences);
            FestivalOccurrence occ = yearOccurrences.Count > 0
                ? yearOccurrences[0]
                : new FestivalOccurrence(d.Year, d, d, d);

            var entry = new FestivalActiveEntry(
                def.Id,
                def.DisplayName,
                def.Priority,
                def.ExclusivePrimary,
                occ.OccurrenceYear,
                occ.StartDate,
                occ.EndDate,
                occ.PeakDate,
                isPeakDay: true,
                isForced: true);

            return new FestivalSnapshot(d, preferenceMode, isDebugOverride, entry, new[] { entry }, clockSource, clockTrust);
        }

        /// <summary>
        /// Produces a full calendar schedule and priority overlap report for a given Gregorian year.
        /// </summary>
        public FestivalYearReport InspectYear(int gregorianYear)
        {
            var entries = new List<FestivalYearEntry>();
            var occBuffer = new List<FestivalOccurrence>(4);

            for (int i = 0; i < _definitions.Count; i++)
            {
                var def = _definitions[i];
                occBuffer.Clear();
                def.CollectYearOccurrences(gregorianYear, occBuffer);
                for (int j = 0; j < occBuffer.Count; j++)
                    entries.Add(new FestivalYearEntry(def.Id, def.DisplayName, def.Priority, occBuffer[j]));
            }

            entries.Sort((a, b) =>
            {
                int startCmp = a.Occurrence.StartDate.CompareTo(b.Occurrence.StartDate);
                if (startCmp != 0)
                    return startCmp;
                int prioCmp = b.Priority.CompareTo(a.Priority);
                return prioCmp != 0 ? prioCmp : string.Compare(a.FestivalId, b.FestivalId, StringComparison.OrdinalIgnoreCase);
            });

            var overlaps = new List<FestivalConflictEntry>();
            for (int i = 0; i < entries.Count; i++)
            {
                for (int j = i + 1; j < entries.Count; j++)
                {
                    var a = entries[i];
                    var b = entries[j];
                    if (string.Equals(a.FestivalId, b.FestivalId, StringComparison.OrdinalIgnoreCase))
                        continue;

                    DateTime overlapStart = a.Occurrence.StartDate > b.Occurrence.StartDate
                        ? a.Occurrence.StartDate
                        : b.Occurrence.StartDate;
                    DateTime overlapEnd = a.Occurrence.EndDate < b.Occurrence.EndDate
                        ? a.Occurrence.EndDate
                        : b.Occurrence.EndDate;

                    if (overlapStart <= overlapEnd)
                    {
                        bool aWins = a.Priority > b.Priority ||
                                     (a.Priority == b.Priority &&
                                      string.Compare(a.FestivalId, b.FestivalId, StringComparison.OrdinalIgnoreCase) <= 0);
                        overlaps.Add(new FestivalConflictEntry(
                            aWins ? a.FestivalId : b.FestivalId,
                            aWins ? b.FestivalId : a.FestivalId,
                            overlapStart,
                            overlapEnd));
                    }
                }
            }

            return new FestivalYearReport(gregorianYear, entries, overlaps);
        }

        private static int CompareActiveEntries(FestivalActiveEntry a, FestivalActiveEntry b)
        {
            int prio = b.Priority.CompareTo(a.Priority);
            if (prio != 0)
                return prio;
            return string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase);
        }
    }
}
