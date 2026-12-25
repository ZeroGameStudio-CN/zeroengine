using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("ZeroEngine.Festival.Unity")]

namespace ZeroEngine.Festival
{
    /// <summary>
    /// Core festival resolver, preference coordinator, debug override manager, countdown query facade,
    /// and change broadcaster. Completely independent of UnityEngine.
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
        private DateTimeOffset? _debugTimeOverrideBase;
        private Func<TimeSpan> _debugTimeElapsedProvider;
        private TimeSpan _debugTimeElapsedOrigin;
        private string _debugFestivalOverrideId;
        private bool _debugDisableOverride;
        private FestivalSnapshot _remoteAuthoritySnapshot;
        private bool _remoteRespectLocalOffPreference = true;
        private bool _currentHasCalendarContext;
        private CalendarContext _currentCalendarContext;

        public FestivalSnapshot Current { get; private set; }
        public FestivalClockReading LastClockReading { get; private set; }
        public FestivalOfflinePolicy OfflinePolicy => _offlinePolicy;
        public FestivalClaimLedger Claims => _claimLedger;
        public FestivalPreferenceState Preference => _preference;
        public DateTime? DebugDateOverride => _debugDateOverride;
        public DateTimeOffset? DebugTimeOverride => TryResolveDebugTimeOverride(out var now) ? now : (DateTimeOffset?)null;
        public string DebugFestivalOverrideId => _debugFestivalOverrideId;
        public bool IsDebugDisabled => _debugDisableOverride;
        public bool IsRemoteAuthorityActive => _remoteAuthoritySnapshot != null;
        public FestivalSnapshot RemoteAuthoritySnapshot => _remoteAuthoritySnapshot;
        public IReadOnlyList<FestivalRuleDefinition> Definitions => _definitions;

        public event Action<FestivalSnapshot> OnChanged;
        /// <summary>
        /// Fires whenever clock calibration, debug overrides, preferences, or definitions change,
        /// even if the active calendar date snapshot stayed unchanged (so hosts can reschedule midnight timers).
        /// </summary>
        public event Action OnScheduleInputChanged;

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

            CommitEvaluation(EvaluateNowWithContext(out bool hasCtx, out CalendarContext ctx), hasCtx, ctx);
        }

        public void SetClock(IFestivalClock clock, bool refresh = true)
        {
            BindClock(clock ?? SystemFestivalClock.Instance);
            OnScheduleInputChanged?.Invoke();
            if (refresh)
                Refresh();
        }

        public void SetOfflinePolicy(FestivalOfflinePolicy policy, bool refresh = true)
        {
            _offlinePolicy = policy;
            OnScheduleInputChanged?.Invoke();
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
            OnScheduleInputChanged?.Invoke();
            Refresh();
        }

        public void SetPreferenceStore(IFestivalPreferenceStore store, bool reload = true)
        {
            _preferenceStore = store ?? new InMemoryFestivalPreferenceStore();
            if (reload)
            {
                _preference = _preferenceStore.Load();
                OnScheduleInputChanged?.Invoke();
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

            OnScheduleInputChanged?.Invoke();
            if (notify)
                Refresh();
            else
                CommitEvaluation(EvaluateNowWithContext(out bool hasCtx, out CalendarContext ctx), hasCtx, ctx);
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
            OnScheduleInputChanged?.Invoke();
            Refresh();
        }

        public void SetDebugDateOverride(DateTime date)
        {
            _debugDisableOverride = false;
            _debugFestivalOverrideId = null;
            ClearDebugTimeState();
            _debugDateOverride = date.Date;
            OnScheduleInputChanged?.Invoke();
            Refresh();
        }

        /// <summary>
        /// Simulates a second-level calendar timestamp in the supplied offset without touching the shared UTC clock,
        /// anchors, or player preferences. Supply <paramref name="monotonicElapsed"/> to advance time monotonically;
        /// pass null to freeze at <paramref name="simulatedNow"/>.
        /// </summary>
        public void SetDebugTimeOverride(DateTimeOffset simulatedNow, Func<TimeSpan> monotonicElapsed = null)
        {
            _debugDisableOverride = false;
            _debugFestivalOverrideId = null;
            _debugDateOverride = null;
            _debugTimeOverrideBase = simulatedNow;
            _debugTimeElapsedProvider = monotonicElapsed;
            _debugTimeElapsedOrigin = monotonicElapsed != null ? monotonicElapsed() : TimeSpan.Zero;
            OnScheduleInputChanged?.Invoke();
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
            ClearDebugTimeState();
            _debugFestivalOverrideId = festivalId.Trim();
            OnScheduleInputChanged?.Invoke();
            Refresh();
        }

        public void SetDebugDisableAll()
        {
            _debugDateOverride = null;
            ClearDebugTimeState();
            _debugFestivalOverrideId = null;
            _debugDisableOverride = true;
            OnScheduleInputChanged?.Invoke();
            Refresh();
        }

        public void ClearDebugOverride()
        {
            if (!_debugDateOverride.HasValue
                && !_debugTimeOverrideBase.HasValue
                && string.IsNullOrEmpty(_debugFestivalOverrideId)
                && !_debugDisableOverride)
            {
                return;
            }

            _debugDateOverride = null;
            ClearDebugTimeState();
            _debugFestivalOverrideId = null;
            _debugDisableOverride = false;
            OnScheduleInputChanged?.Invoke();
            Refresh();
        }

        /// <summary>
        /// Applies an authoritative remote festival snapshot (for example, synchronized from a multiplayer host).
        /// While active, local clock/date/forced preferences and debug overrides are suspended in favor of the
        /// remote snapshot, except when <paramref name="respectLocalOffPreference"/> is true and the local player
        /// explicitly chose <see cref="FestivalPreferenceMode.Off"/>.
        /// </summary>
        public void SetRemoteAuthoritySnapshot(FestivalSnapshot snapshot, bool respectLocalOffPreference = true)
        {
            if (snapshot == null)
            {
                ClearRemoteAuthoritySnapshot();
                return;
            }

            bool unchanged = _remoteAuthoritySnapshot != null
                && _remoteRespectLocalOffPreference == respectLocalOffPreference
                && _remoteAuthoritySnapshot.ContentEquals(snapshot);

            _remoteAuthoritySnapshot = snapshot;
            _remoteRespectLocalOffPreference = respectLocalOffPreference;

            if (!unchanged)
                OnScheduleInputChanged?.Invoke();

            Refresh();
        }

        /// <summary>
        /// Clears any active remote authority override and restores local evaluation from clock, preferences,
        /// and debug overrides.
        /// </summary>
        public void ClearRemoteAuthoritySnapshot()
        {
            if (_remoteAuthoritySnapshot == null)
                return;

            _remoteAuthoritySnapshot = null;
            _remoteRespectLocalOffPreference = true;
            OnScheduleInputChanged?.Invoke();
            Refresh();
        }

        private void ClearDebugTimeState()
        {
            _debugTimeOverrideBase = null;
            _debugTimeElapsedProvider = null;
            _debugTimeElapsedOrigin = TimeSpan.Zero;
        }

        private bool TryResolveDebugTimeOverride(out DateTimeOffset resolvedNow)
        {
            resolvedNow = default;
            if (!_debugTimeOverrideBase.HasValue)
                return false;

            DateTimeOffset anchor = _debugTimeOverrideBase.Value;
            if (_debugTimeElapsedProvider == null)
            {
                resolvedNow = anchor;
                return true;
            }

            TimeSpan delta = _debugTimeElapsedProvider() - _debugTimeElapsedOrigin;
            if (delta < TimeSpan.Zero)
                delta = TimeSpan.Zero;

            long maxLocalAdd = DateTime.MaxValue.Ticks - anchor.DateTime.Ticks;
            long maxUtcAdd = DateTime.MaxValue.Ticks - anchor.UtcDateTime.Ticks;
            long maxAllowed = Math.Min(maxLocalAdd, maxUtcAdd);
            if (maxAllowed <= 0)
            {
                resolvedNow = anchor;
                return true;
            }

            if (delta.Ticks > maxAllowed)
                delta = TimeSpan.FromTicks(maxAllowed);

            resolvedNow = anchor.AddTicks(delta.Ticks);
            return true;
        }

        /// <summary>
        /// Re-evaluates the active snapshot from clock, preference, and debug overrides.
        /// Broadcasts <see cref="OnChanged"/> whenever the resolved state changes.
        /// </summary>
        public FestivalSnapshot Refresh(bool forceNotify = false)
        {
            FestivalSnapshot next = EvaluateNowWithContext(out bool hasContext, out CalendarContext context);
            bool changed = forceNotify || Current == null || !next.ContentEquals(Current);
            CommitEvaluation(next, hasContext, context);
            if (changed)
                OnChanged?.Invoke(next);
            return Current;
        }

        /// <summary>
        /// Refreshes the service snapshot and resolves the time until the next calendar day boundary
        /// from the same calendar timestamp read, preventing midnight rollover races between refresh and scheduling
        /// even when synchronous <see cref="OnChanged"/> listeners replace <see cref="Current"/>.
        /// </summary>
        internal FestivalSnapshot RefreshWithNextCalendarDayDelay(out TimeSpan? timeUntilNextCalendarDay)
        {
            timeUntilNextCalendarDay = null;
            FestivalSnapshot next = EvaluateNowWithContext(out bool hasContext, out CalendarContext context);
            bool changed = Current == null || !next.ContentEquals(Current);
            CommitEvaluation(next, hasContext, context);
            if (changed)
                OnChanged?.Invoke(next);

            if (_currentHasCalendarContext && TryComputeTimeUntilNextCalendarDay(_currentCalendarContext, out TimeSpan remaining))
                timeUntilNextCalendarDay = remaining;

            return Current;
        }

        private void CommitEvaluation(FestivalSnapshot snapshot, bool hasContext, CalendarContext context)
        {
            Current = snapshot;
            _currentHasCalendarContext = hasContext;
            _currentCalendarContext = context;
        }

        public bool IsActive(string festivalId) => Current != null && Current.IsActive(festivalId);
        public bool IsPrimary(string festivalId) => Current != null && Current.IsPrimary(festivalId);
        public bool IsPeakDay(string festivalId) => Current != null && Current.IsPeakDay(festivalId);

        /// <summary>
        /// Returns the fresh timezone-aware current calendar timestamp for this service (respecting debug time overrides).
        /// Throws <see cref="InvalidOperationException"/> when the bound legacy clock provides only dates without time-of-day.
        /// </summary>
        public DateTimeOffset GetResolvedNow()
        {
            if (!TryResolveCalendarContext(out var context))
                throw new InvalidOperationException("The active festival clock provides calendar dates only and cannot resolve a full timestamp.");
            return context.ResolvedNow;
        }

        /// <summary>
        /// Returns the exact <see cref="TimeSpan"/> until the next calendar day boundary in the active timezone.
        /// Throws <see cref="InvalidOperationException"/> when the bound legacy clock provides only dates without time-of-day.
        /// </summary>
        public TimeSpan GetTimeUntilNextCalendarDay()
        {
            if (!TryGetTimeUntilNextCalendarDay(out TimeSpan remaining))
                throw new InvalidOperationException("The active festival clock provides calendar dates only and cannot resolve the next day boundary.");
            return remaining;
        }

        /// <summary>
        /// Non-throwing variant of <see cref="GetTimeUntilNextCalendarDay"/> for host refresh schedulers.
        /// </summary>
        public bool TryGetTimeUntilNextCalendarDay(out TimeSpan remaining)
        {
            remaining = default;
            if (!TryResolveCalendarContext(out var context))
                return false;

            return TryComputeTimeUntilNextCalendarDay(context, out remaining);
        }

        private static bool TryComputeTimeUntilNextCalendarDay(CalendarContext context, out TimeSpan remaining)
        {
            remaining = default;
            if (context.ResolvedNow.Date >= DateTime.MaxValue.Date)
                return false;

            DateTime nextDate = context.ResolvedNow.Date.AddDays(1);
            DateTimeOffset boundary = ResolveDayStart(context, nextDate);
            if (boundary <= context.ResolvedNow && nextDate < DateTime.MaxValue.Date)
                boundary = ResolveDayStart(context, nextDate.AddDays(1));

            remaining = boundary > context.ResolvedNow ? boundary - context.ResolvedNow : TimeSpan.Zero;
            return true;
        }

        /// <summary>
        /// Resolves a countdown to the end boundary (midnight after inclusive <see cref="FestivalOccurrence.EndDate"/>)
        /// of a currently active festival.
        /// </summary>
        public bool TryGetEndCountdown(string festivalId, out FestivalCountdown countdown)
        {
            countdown = default;
            if (string.IsNullOrWhiteSpace(festivalId) || !TryResolveCountdownEvaluation(out var eval))
                return false;

            FestivalSnapshot fresh = EvaluateDate(
                eval.Context.ResolvedNow.Date,
                eval.PreferenceMode,
                eval.IsDebugOverride,
                eval.ClockSource,
                eval.ClockTrust,
                eval.EnforceVerifiedClock);

            if (!fresh.TryGetActive(festivalId, out var entry) || entry.IsForced)
                return false;

            if (entry.EndDate >= DateTime.MaxValue.Date)
                return false;

            DateTimeOffset target = ResolveDayStart(eval.Context, entry.EndDate.AddDays(1));
            if (target <= eval.Context.ResolvedNow)
                return false;

            countdown = new FestivalCountdown(
                entry.Id,
                entry.DisplayName,
                entry.OccurrenceYear,
                FestivalCountdownTargetKind.End,
                target,
                target - eval.Context.ResolvedNow,
                eval.IsClockVerified,
                eval.IsDebugOverride);
            return true;
        }

        /// <summary>
        /// Resolves a countdown to the peak day boundary (00:00 of <see cref="FestivalOccurrence.PeakDate"/>):
        /// if the festival is currently active and its peak has not yet arrived, returns that peak; if already at or past
        /// peak during the active window, returns false; if not currently active, finds the next upcoming valid peak.
        /// </summary>
        public bool TryGetPeakCountdown(string festivalId, out FestivalCountdown countdown)
        {
            countdown = default;
            if (string.IsNullOrWhiteSpace(festivalId)
                || !TryGetDefinition(festivalId, out var def)
                || !TryResolveCountdownEvaluation(out var eval))
            {
                return false;
            }

            if (eval.EnforceVerifiedClock && def.RequireVerifiedClock && !eval.IsClockVerified)
                return false;

            DateTime currentDate = eval.Context.ResolvedNow.Date;
            FestivalSnapshot fresh = EvaluateDate(
                currentDate,
                eval.PreferenceMode,
                eval.IsDebugOverride,
                eval.ClockSource,
                eval.ClockTrust,
                eval.EnforceVerifiedClock);

            if (fresh.TryGetActive(def.Id, out var activeEntry) && !activeEntry.IsForced)
            {
                if (!activeEntry.PeakDate.HasValue)
                    return false;

                DateTimeOffset activePeak = ResolveDayStart(eval.Context, activeEntry.PeakDate.Value);
                if (activePeak <= eval.Context.ResolvedNow)
                    return false;

                if (!IsFestivalPeakActiveOnDate(def.Id, activePeak.Date, activeEntry.OccurrenceYear, eval))
                    return false;

                countdown = new FestivalCountdown(
                    activeEntry.Id,
                    activeEntry.DisplayName,
                    activeEntry.OccurrenceYear,
                    FestivalCountdownTargetKind.Peak,
                    activePeak,
                    activePeak - eval.Context.ResolvedNow,
                    eval.IsClockVerified,
                    eval.IsDebugOverride);
                return true;
            }

            int endYear = currentDate.Year < 9998 ? currentDate.Year + 1 : currentDate.Year;
            var occurrences = CollectDeduplicatedOccurrences(def, currentDate.Year, endYear);
            bool found = false;
            FestivalOccurrence bestOcc = default;
            DateTimeOffset bestTarget = default;

            for (int i = 0; i < occurrences.Count; i++)
            {
                var occ = occurrences[i];
                if (!occ.PeakDate.HasValue)
                    continue;

                DateTimeOffset candidate = ResolveDayStart(eval.Context, occ.PeakDate.Value);
                if (candidate <= eval.Context.ResolvedNow)
                    continue;

                if (!IsFestivalPeakActiveOnDate(def.Id, candidate.Date, occ.OccurrenceYear, eval))
                    continue;

                if (!found || candidate < bestTarget)
                {
                    found = true;
                    bestOcc = occ;
                    bestTarget = candidate;
                }
            }

            if (!found)
                return false;

            countdown = new FestivalCountdown(
                def.Id,
                def.DisplayName,
                bestOcc.OccurrenceYear,
                FestivalCountdownTargetKind.Peak,
                bestTarget,
                bestTarget - eval.Context.ResolvedNow,
                eval.IsClockVerified,
                eval.IsDebugOverride);
            return true;
        }

        /// <summary>
        /// Resolves a countdown to the earliest upcoming festival start boundary strictly after the current instant
        /// (scanning current and next Gregorian year, respecting priority arbitration and verification policies).
        /// </summary>
        public bool TryGetNextStartCountdown(out FestivalCountdown countdown, string festivalId = null)
        {
            countdown = default;
            if (!TryResolveCountdownEvaluation(out var eval))
                return false;

            DateTime currentDate = eval.Context.ResolvedNow.Date;
            int startYear = currentDate.Year;
            int endYear = startYear < 9998 ? startYear + 1 : startYear;

            bool filterSingle = !string.IsNullOrWhiteSpace(festivalId);
            FestivalRuleDefinition singleDef = null;
            if (filterSingle && !TryGetDefinition(festivalId, out singleDef))
                return false;

            bool found = false;
            FestivalRuleDefinition bestDef = null;
            FestivalOccurrence bestOcc = default;
            DateTimeOffset bestTarget = default;

            int count = filterSingle ? 1 : _definitions.Count;
            for (int i = 0; i < count; i++)
            {
                FestivalRuleDefinition def = filterSingle ? singleDef : _definitions[i];
                if (def == null)
                    continue;
                if (eval.EnforceVerifiedClock && def.RequireVerifiedClock && !eval.IsClockVerified)
                    continue;

                var occurrences = CollectDeduplicatedOccurrences(def, startYear, endYear);
                for (int j = 0; j < occurrences.Count; j++)
                {
                    var occ = occurrences[j];
                    DateTimeOffset candidate = ResolveDayStart(eval.Context, occ.StartDate);
                    if (candidate <= eval.Context.ResolvedNow)
                        continue;

                    if (!IsFestivalActiveOnDate(def.Id, candidate.Date, eval))
                        continue;

                    if (!found || IsEarlierOrHigherPriority(candidate, def, bestTarget, bestDef))
                    {
                        found = true;
                        bestDef = def;
                        bestOcc = occ;
                        bestTarget = candidate;
                    }
                }
            }

            if (!found)
                return false;

            countdown = new FestivalCountdown(
                bestDef.Id,
                bestDef.DisplayName,
                bestOcc.OccurrenceYear,
                FestivalCountdownTargetKind.Start,
                bestTarget,
                bestTarget - eval.Context.ResolvedNow,
                eval.IsClockVerified,
                eval.IsDebugOverride);
            return true;
        }

        public FestivalSnapshot EvaluateNow() => EvaluateNowWithContext(out _, out _);

        private FestivalSnapshot EvaluateNowWithContext(out bool hasContext, out CalendarContext context)
        {
            hasContext = false;
            context = default;

            if (_remoteAuthoritySnapshot != null)
            {
                if (_remoteRespectLocalOffPreference && _preference.Mode == FestivalPreferenceMode.Off)
                {
                    return FestivalSnapshot.Empty(
                        _remoteAuthoritySnapshot.EvaluatedDate,
                        FestivalPreferenceMode.Off,
                        _remoteAuthoritySnapshot.ClockSource,
                        _remoteAuthoritySnapshot.ClockTrust);
                }

                return _remoteAuthoritySnapshot;
            }

            if (!_debugDisableOverride
                && string.IsNullOrEmpty(_debugFestivalOverrideId)
                && TryResolveDebugTimeOverride(out DateTimeOffset simulatedNow))
            {
                var syntheticReading = new FestivalClockReading(
                    simulatedNow,
                    simulatedNow.UtcDateTime,
                    FestivalClockSource.FixedTest,
                    FestivalClockTrust.UnverifiedOffline,
                    "DebugTimeOverride");
                LastClockReading = syntheticReading;
                hasContext = true;
                context = new CalendarContext(
                    simulatedNow,
                    syntheticReading,
                    hasDebugDateOrTime: true,
                    useFixedOffset: true,
                    fixedOffset: simulatedNow.Offset,
                    trustedClock: null,
                    localTimeZone: null);

                return EvaluateDate(
                    simulatedNow.Date,
                    _preference.Mode,
                    isDebugOverride: true,
                    clockSource: FestivalClockSource.FixedTest,
                    clockTrust: FestivalClockTrust.UnverifiedOffline,
                    enforceVerifiedClock: false);
            }

            FestivalClockReading reading = ReadClock();
            LastClockReading = reading;
            DateTime clockDate = reading.ResolvedDate;
            hasContext = TryBuildCalendarContextFromReading(reading, out context);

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
                    clockTrust: FestivalClockTrust.UnverifiedOffline,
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

            if (activeClock is SystemFestivalClock)
            {
                DateTimeOffset localNow = DateTimeOffset.Now;
                return new FestivalClockReading(
                    localNow,
                    localNow.UtcDateTime,
                    FestivalClockSource.OfflineLocal,
                    FestivalClockTrust.UnverifiedOffline,
                    "SystemClock");
            }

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
        /// Prefers an occurrence containing <paramref name="referenceDate"/>, then the occurrence anchored
        /// to <paramref name="referenceDate"/>'s year, before falling back to the first occurrence or a synthetic day.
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
            {
                return new FestivalSnapshot(
                    d, preferenceMode, isDebugOverride, null, Array.Empty<FestivalActiveEntry>(),
                    clockSource, clockTrust, isForcedSnapshot: true);
            }

            var yearOccurrences = new List<FestivalOccurrence>(2);
            def.CollectYearOccurrences(d.Year, yearOccurrences);
            FestivalOccurrence occ = SelectForcedOccurrence(d, yearOccurrences);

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

            return new FestivalSnapshot(
                d, preferenceMode, isDebugOverride, entry, new[] { entry },
                clockSource, clockTrust, isForcedSnapshot: true);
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

        private readonly struct CalendarContext
        {
            public readonly DateTimeOffset ResolvedNow;
            public readonly FestivalClockReading Reading;
            public readonly bool HasDebugDateOrTime;
            public readonly bool UseFixedOffset;
            public readonly TimeSpan FixedOffset;
            public readonly TrustedFestivalClock TrustedClock;
            public readonly TimeZoneInfo LocalTimeZone;

            public CalendarContext(
                DateTimeOffset resolvedNow,
                FestivalClockReading reading,
                bool hasDebugDateOrTime,
                bool useFixedOffset,
                TimeSpan fixedOffset,
                TrustedFestivalClock trustedClock,
                TimeZoneInfo localTimeZone)
            {
                ResolvedNow = resolvedNow;
                Reading = reading;
                HasDebugDateOrTime = hasDebugDateOrTime;
                UseFixedOffset = useFixedOffset;
                FixedOffset = fixedOffset;
                TrustedClock = trustedClock;
                LocalTimeZone = localTimeZone;
            }
        }

        private readonly struct CountdownEvaluation
        {
            public readonly CalendarContext Context;
            public readonly FestivalPreferenceMode PreferenceMode;
            public readonly bool IsDebugOverride;
            public readonly bool IsClockVerified;
            public readonly bool EnforceVerifiedClock;
            public readonly FestivalClockSource ClockSource;
            public readonly FestivalClockTrust ClockTrust;

            public CountdownEvaluation(
                CalendarContext context,
                FestivalPreferenceMode preferenceMode,
                bool isDebugOverride,
                bool isClockVerified,
                bool enforceVerifiedClock,
                FestivalClockSource clockSource,
                FestivalClockTrust clockTrust)
            {
                Context = context;
                PreferenceMode = preferenceMode;
                IsDebugOverride = isDebugOverride;
                IsClockVerified = isClockVerified;
                EnforceVerifiedClock = enforceVerifiedClock;
                ClockSource = clockSource;
                ClockTrust = clockTrust;
            }
        }

        private bool TryResolveCalendarContext(out CalendarContext context)
        {
            context = default;
            if (TryResolveDebugTimeOverride(out DateTimeOffset simulatedNow))
            {
                var syntheticReading = new FestivalClockReading(
                    simulatedNow,
                    simulatedNow.UtcDateTime,
                    FestivalClockSource.FixedTest,
                    FestivalClockTrust.UnverifiedOffline,
                    "DebugTimeOverride");
                context = new CalendarContext(
                    simulatedNow,
                    syntheticReading,
                    hasDebugDateOrTime: true,
                    useFixedOffset: true,
                    fixedOffset: simulatedNow.Offset,
                    trustedClock: null,
                    localTimeZone: null);
                return true;
            }

            FestivalClockReading reading = ReadClock();
            return TryBuildCalendarContextFromReading(reading, out context);
        }

        private bool TryBuildCalendarContextFromReading(FestivalClockReading reading, out CalendarContext context)
        {
            context = default;
            IFestivalClock activeClock = _clock ?? SystemFestivalClock.Instance;
            TrustedFestivalClock trustedClock = activeClock as TrustedFestivalClock;

            if (_debugDateOverride.HasValue)
            {
                DateTime debugDate = _debugDateOverride.Value.Date;
                DateTimeOffset dayStart;
                bool useFixed;
                TimeSpan fixedOffset;
                TimeZoneInfo localTz;

                try
                {
                    if (trustedClock != null)
                    {
                        if (trustedClock.UsesCustomLocalConverter)
                        {
                            fixedOffset = reading.HasResolvedNow ? reading.ResolvedNow.Offset : TimeSpan.Zero;
                            dayStart = TrustedFestivalClock.ResolveDayStartFixedOffset(debugDate, fixedOffset);
                            useFixed = true;
                            localTz = null;
                            trustedClock = null;
                        }
                        else
                        {
                            dayStart = trustedClock.ResolveDayStart(debugDate);
                            useFixed = trustedClock.Options.TimezonePolicy == FestivalTimezonePolicy.FixedUtcOffset;
                            fixedOffset = dayStart.Offset;
                            localTz = trustedClock.Options.LocalTimeZone ?? TimeZoneInfo.Local;
                        }
                    }
                    else if (activeClock is FixedFestivalClock)
                    {
                        dayStart = TrustedFestivalClock.ResolveDayStartFixedOffset(debugDate, TimeSpan.Zero);
                        useFixed = true;
                        fixedOffset = TimeSpan.Zero;
                        localTz = null;
                    }
                    else
                    {
                        dayStart = TrustedFestivalClock.ResolveDayStartInTimeZone(debugDate, TimeZoneInfo.Local);
                        useFixed = false;
                        fixedOffset = dayStart.Offset;
                        localTz = TimeZoneInfo.Local;
                    }
                }
                catch (ArgumentOutOfRangeException)
                {
                    // Date-only override (e.g. DateTime.MinValue in a positive UTC offset) cannot be
                    // represented as a UTC DateTimeOffset; preserve calendar date evaluation without throwing.
                    return false;
                }

                context = new CalendarContext(
                    dayStart,
                    reading,
                    hasDebugDateOrTime: true,
                    useFixedOffset: useFixed,
                    fixedOffset: fixedOffset,
                    trustedClock: trustedClock,
                    localTimeZone: localTz);
                return true;
            }

            if (!reading.HasResolvedNow)
                return false;

            if (trustedClock != null)
            {
                if (trustedClock.UsesCustomLocalConverter)
                {
                    context = new CalendarContext(
                        reading.ResolvedNow,
                        reading,
                        hasDebugDateOrTime: false,
                        useFixedOffset: true,
                        fixedOffset: reading.ResolvedNow.Offset,
                        trustedClock: null,
                        localTimeZone: null);
                    return true;
                }

                bool useFixed = trustedClock.Options.TimezonePolicy == FestivalTimezonePolicy.FixedUtcOffset;
                context = new CalendarContext(
                    reading.ResolvedNow,
                    reading,
                    hasDebugDateOrTime: false,
                    useFixedOffset: useFixed,
                    fixedOffset: reading.ResolvedNow.Offset,
                    trustedClock: trustedClock,
                    localTimeZone: trustedClock.Options.LocalTimeZone ?? TimeZoneInfo.Local);
                return true;
            }

            if (activeClock is SystemFestivalClock)
            {
                context = new CalendarContext(
                    reading.ResolvedNow,
                    reading,
                    hasDebugDateOrTime: false,
                    useFixedOffset: false,
                    fixedOffset: reading.ResolvedNow.Offset,
                    trustedClock: null,
                    localTimeZone: TimeZoneInfo.Local);
                return true;
            }

            // FixedFestivalClock or custom IFestivalTrustedClock with explicit ResolvedNow offset.
            context = new CalendarContext(
                reading.ResolvedNow,
                reading,
                hasDebugDateOrTime: false,
                useFixedOffset: true,
                fixedOffset: reading.ResolvedNow.Offset,
                trustedClock: null,
                localTimeZone: null);
            return true;
        }

        private bool TryResolveCountdownEvaluation(out CountdownEvaluation evaluation)
        {
            evaluation = default;
            if (_remoteAuthoritySnapshot != null || _debugDisableOverride || !string.IsNullOrEmpty(_debugFestivalOverrideId))
                return false;

            if (!TryResolveCalendarContext(out var context))
                return false;

            if (context.HasDebugDateOrTime)
            {
                evaluation = new CountdownEvaluation(
                    context,
                    _preference.Mode,
                    isDebugOverride: true,
                    isClockVerified: false,
                    enforceVerifiedClock: false,
                    clockSource: FestivalClockSource.FixedTest,
                    clockTrust: FestivalClockTrust.UnverifiedOffline);
                return true;
            }

            if (_preference.Mode == FestivalPreferenceMode.Off || _preference.Mode == FestivalPreferenceMode.Force)
                return false;

            if (context.Reading.Trust == FestivalClockTrust.Tampered)
                return false;

            if (_offlinePolicy == FestivalOfflinePolicy.RequireVerifiedOnly && !context.Reading.IsVerified)
                return false;

            evaluation = new CountdownEvaluation(
                context,
                FestivalPreferenceMode.Auto,
                isDebugOverride: false,
                isClockVerified: context.Reading.IsVerified,
                enforceVerifiedClock: true,
                clockSource: context.Reading.Source,
                clockTrust: context.Reading.Trust);
            return true;
        }

        private static DateTimeOffset ResolveDayStart(CalendarContext context, DateTime calendarDate)
        {
            if (context.TrustedClock != null)
                return context.TrustedClock.ResolveDayStart(calendarDate);

            if (context.UseFixedOffset)
                return TrustedFestivalClock.ResolveDayStartFixedOffset(calendarDate, context.FixedOffset);

            return TrustedFestivalClock.ResolveDayStartInTimeZone(calendarDate, context.LocalTimeZone ?? TimeZoneInfo.Local);
        }

        private bool IsFestivalActiveOnDate(string festivalId, DateTime date, CountdownEvaluation eval)
        {
            FestivalSnapshot snapshot = EvaluateDate(
                date,
                eval.PreferenceMode,
                eval.IsDebugOverride,
                eval.ClockSource,
                eval.ClockTrust,
                eval.EnforceVerifiedClock);
            return snapshot.IsActive(festivalId);
        }

        private bool IsFestivalPeakActiveOnDate(string festivalId, DateTime date, int occurrenceYear, CountdownEvaluation eval)
        {
            FestivalSnapshot snapshot = EvaluateDate(
                date,
                eval.PreferenceMode,
                eval.IsDebugOverride,
                eval.ClockSource,
                eval.ClockTrust,
                eval.EnforceVerifiedClock);
            return snapshot.TryGetActive(festivalId, out var entry)
                && entry.IsPeakDay
                && entry.OccurrenceYear == occurrenceYear;
        }

        private static List<FestivalOccurrence> CollectDeduplicatedOccurrences(
            FestivalRuleDefinition def, int startYear, int endYear)
        {
            var results = new List<FestivalOccurrence>(4);
            var seen = new HashSet<(int, DateTime, DateTime)>();
            var buffer = new List<FestivalOccurrence>(4);

            for (int year = startYear; year <= endYear; year++)
            {
                buffer.Clear();
                def.CollectYearOccurrences(year, buffer);
                for (int i = 0; i < buffer.Count; i++)
                {
                    var occ = buffer[i];
                    if (seen.Add((occ.OccurrenceYear, occ.StartDate, occ.EndDate)))
                        results.Add(occ);
                }
            }

            return results;
        }

        private static FestivalOccurrence SelectForcedOccurrence(DateTime referenceDate, List<FestivalOccurrence> yearOccurrences)
        {
            if (yearOccurrences == null || yearOccurrences.Count == 0)
                return new FestivalOccurrence(referenceDate.Year, referenceDate, referenceDate, referenceDate);

            for (int i = 0; i < yearOccurrences.Count; i++)
            {
                if (yearOccurrences[i].Contains(referenceDate))
                    return yearOccurrences[i];
            }

            for (int i = 0; i < yearOccurrences.Count; i++)
            {
                if (yearOccurrences[i].OccurrenceYear == referenceDate.Year)
                    return yearOccurrences[i];
            }

            return yearOccurrences[0];
        }

        private static bool IsEarlierOrHigherPriority(
            DateTimeOffset candidateTarget, FestivalRuleDefinition candidateDef,
            DateTimeOffset bestTarget, FestivalRuleDefinition bestDef)
        {
            if (candidateTarget != bestTarget)
                return candidateTarget < bestTarget;

            int prioCmp = candidateDef.Priority.CompareTo(bestDef.Priority);
            if (prioCmp != 0)
                return prioCmp > 0;

            return string.Compare(candidateDef.Id, bestDef.Id, StringComparison.OrdinalIgnoreCase) < 0;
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
