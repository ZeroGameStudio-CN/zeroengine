using System;

namespace ZeroEngine.Multiplayer.Session
{
    public enum EncounterTimerMode : byte
    {
        Countdown = 0,
        Stopwatch = 1
    }

    public enum EncounterTimerState : byte
    {
        Idle = 0,
        Running = 1,
        Paused = 2,
        Completed = 3,
        Cancelled = 4
    }

    public readonly struct SynchronizedTimerSnapshot : IEquatable<SynchronizedTimerSnapshot>
    {
        public SynchronizedTimerSnapshot(
            uint roomEpoch,
            string timerId,
            EncounterTimerMode mode,
            EncounterTimerState state,
            ulong revision,
            double durationSeconds,
            double elapsedSeconds,
            double authoritativeClockSeconds,
            float timeScale = 1f)
        {
            if (roomEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(roomEpoch));
            if (string.IsNullOrWhiteSpace(timerId))
                throw new ArgumentException("Timer id is required.", nameof(timerId));
            if (durationSeconds < 0d || double.IsNaN(durationSeconds) || double.IsInfinity(durationSeconds))
                throw new ArgumentOutOfRangeException(nameof(durationSeconds));
            if (elapsedSeconds < 0d || double.IsNaN(elapsedSeconds) || double.IsInfinity(elapsedSeconds))
                throw new ArgumentOutOfRangeException(nameof(elapsedSeconds));
            if (double.IsNaN(authoritativeClockSeconds) || double.IsInfinity(authoritativeClockSeconds))
                throw new ArgumentOutOfRangeException(nameof(authoritativeClockSeconds));
            if (float.IsNaN(timeScale) || float.IsInfinity(timeScale) || timeScale <= 0f)
                throw new ArgumentOutOfRangeException(nameof(timeScale));

            RoomEpoch = roomEpoch;
            TimerId = timerId.Trim();
            Mode = mode;
            State = state;
            Revision = revision;
            DurationSeconds = durationSeconds;
            ElapsedSeconds = elapsedSeconds;
            AuthoritativeClockSeconds = authoritativeClockSeconds;
            TimeScale = timeScale;
        }

        public uint RoomEpoch { get; }
        public string TimerId { get; }
        public EncounterTimerMode Mode { get; }
        public EncounterTimerState State { get; }
        public ulong Revision { get; }
        public double DurationSeconds { get; }
        public double ElapsedSeconds { get; }
        public double AuthoritativeClockSeconds { get; }
        public float TimeScale { get; }

        public double RemainingSeconds =>
            Mode == EncounterTimerMode.Countdown
                ? Math.Max(0d, DurationSeconds - ElapsedSeconds)
                : 0d;

        public bool Equals(SynchronizedTimerSnapshot other) =>
            RoomEpoch == other.RoomEpoch &&
            string.Equals(TimerId, other.TimerId, StringComparison.Ordinal) &&
            Mode == other.Mode &&
            State == other.State &&
            Revision == other.Revision &&
            DurationSeconds.Equals(other.DurationSeconds) &&
            ElapsedSeconds.Equals(other.ElapsedSeconds) &&
            AuthoritativeClockSeconds.Equals(other.AuthoritativeClockSeconds) &&
            TimeScale.Equals(other.TimeScale);

        public override bool Equals(object obj) => obj is SynchronizedTimerSnapshot other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = (int)RoomEpoch;
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(TimerId ?? string.Empty);
                hash = (hash * 397) ^ Revision.GetHashCode();
                return hash;
            }
        }

        public static bool operator ==(SynchronizedTimerSnapshot left, SynchronizedTimerSnapshot right) => left.Equals(right);
        public static bool operator !=(SynchronizedTimerSnapshot left, SynchronizedTimerSnapshot right) => !left.Equals(right);
    }

    /// <summary>
    /// Host-authoritative encounter timer synchronized with <see cref="CoopSessionPauseController"/>.
    /// Freezes cleanly during team-wide pause (preventing pause-stall exploits), ignores unrelated
    /// local UI pauses, supports host-synced party time-scale multipliers, and provides drift-bounded
    /// client-side projection between snapshots.
    /// </summary>
    public sealed class SynchronizedEncounterTimer
    {
        public const float MinTimeScale = 0.05f;
        public const float MaxTimeScale = 10f;

        private readonly Func<bool> _isSessionPaused;
        private double _lastSnapshotLocalClock;
        private double _maxClientExtrapolationSeconds;

        public SynchronizedEncounterTimer(
            uint roomEpoch,
            string timerId,
            Func<bool> isSessionPaused = null,
            double maxClientExtrapolationSeconds = 2.0)
        {
            if (roomEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(roomEpoch));
            if (string.IsNullOrWhiteSpace(timerId))
                throw new ArgumentException("Timer id is required.", nameof(timerId));

            RoomEpoch = roomEpoch;
            TimerId = timerId.Trim();
            _isSessionPaused = isSessionPaused;
            _maxClientExtrapolationSeconds =
                !double.IsNaN(maxClientExtrapolationSeconds) &&
                !double.IsInfinity(maxClientExtrapolationSeconds) &&
                maxClientExtrapolationSeconds > 0d
                    ? maxClientExtrapolationSeconds
                    : 2.0;
            TimeScale = 1f;
        }

        public SynchronizedEncounterTimer(
            uint roomEpoch,
            string timerId,
            CoopSessionPauseController pauseController,
            double maxClientExtrapolationSeconds = 2.0)
            : this(roomEpoch, timerId, pauseController == null ? (Func<bool>)null : () => pauseController.IsPaused, maxClientExtrapolationSeconds)
        {
        }

        public uint RoomEpoch { get; private set; }
        public string TimerId { get; }
        public EncounterTimerMode Mode { get; private set; }
        public EncounterTimerState State { get; private set; }
        public ulong Revision { get; private set; }
        public double DurationSeconds { get; private set; }
        public double ElapsedSeconds { get; private set; }
        public double AuthoritativeClockSeconds { get; private set; }
        public float TimeScale { get; private set; }

        public bool IsSessionPaused => _isSessionPaused != null && _isSessionPaused();
        public bool IsRunning => State == EncounterTimerState.Running && !IsSessionPaused;
        public double RemainingSeconds =>
            Mode == EncounterTimerMode.Countdown ? Math.Max(0d, DurationSeconds - ElapsedSeconds) : 0d;

        public event Action<SynchronizedTimerSnapshot> SnapshotPublished;
        public event Action<SynchronizedTimerSnapshot> Completed;

        public void ResetForRoom(uint nextRoomEpoch)
        {
            if (nextRoomEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(nextRoomEpoch));

            RoomEpoch = nextRoomEpoch;
            State = EncounterTimerState.Idle;
            Revision = 0ul;
            DurationSeconds = 0d;
            ElapsedSeconds = 0d;
            AuthoritativeClockSeconds = 0d;
            TimeScale = 1f;
            _lastSnapshotLocalClock = 0d;
        }

        public SynchronizedTimerSnapshot StartHost(
            EncounterTimerMode mode,
            double durationSeconds,
            double clockSeconds,
            float initialTimeScale = 1f)
        {
            if (mode == EncounterTimerMode.Countdown && (durationSeconds <= 0d || double.IsNaN(durationSeconds) || double.IsInfinity(durationSeconds)))
                throw new ArgumentOutOfRangeException(nameof(durationSeconds), "Countdown duration must be positive.");
            if (durationSeconds < 0d || double.IsNaN(durationSeconds) || double.IsInfinity(durationSeconds))
                throw new ArgumentOutOfRangeException(nameof(durationSeconds));

            double safeClock = SanitizeClock(clockSeconds);
            Mode = mode;
            DurationSeconds = durationSeconds;
            ElapsedSeconds = 0d;
            AuthoritativeClockSeconds = safeClock;
            TimeScale = ClampTimeScale(initialTimeScale);
            State = IsSessionPaused ? EncounterTimerState.Paused : EncounterTimerState.Running;
            _lastSnapshotLocalClock = safeClock;
            return BumpAndPublish();
        }

        public bool SetHostTimeScale(float nextTimeScale, double clockSeconds, out SynchronizedTimerSnapshot snapshot)
        {
            float clamped = ClampTimeScale(nextTimeScale);
            if (Math.Abs(clamped - TimeScale) < 1e-4f)
            {
                snapshot = ExportSnapshot();
                return false;
            }

            double safeClock = SanitizeClock(clockSeconds);
            TimeScale = clamped;
            AuthoritativeClockSeconds = safeClock;
            _lastSnapshotLocalClock = safeClock;
            snapshot = BumpAndPublish();
            return true;
        }

        public bool CancelHost(double clockSeconds, out SynchronizedTimerSnapshot snapshot)
        {
            if (State == EncounterTimerState.Completed || State == EncounterTimerState.Cancelled || State == EncounterTimerState.Idle)
            {
                snapshot = ExportSnapshot();
                return false;
            }

            double safeClock = SanitizeClock(clockSeconds);
            State = EncounterTimerState.Cancelled;
            AuthoritativeClockSeconds = safeClock;
            _lastSnapshotLocalClock = safeClock;
            snapshot = BumpAndPublish();
            return true;
        }

        /// <summary>
        /// Advances the timer on the host. Automatically pauses when the session pause gate
        /// is active and resumes when unpaused. Returns true if state changed or completed.
        /// </summary>
        public bool TickHost(double unscaledDeltaSeconds, double clockSeconds, out bool completedThisTick)
        {
            completedThisTick = false;
            if (State != EncounterTimerState.Running && State != EncounterTimerState.Paused)
                return false;

            if (unscaledDeltaSeconds < 0d || double.IsNaN(unscaledDeltaSeconds) || double.IsInfinity(unscaledDeltaSeconds))
                unscaledDeltaSeconds = 0d;

            double safeClock = SanitizeClock(clockSeconds);
            bool paused = IsSessionPaused;
            if (paused)
            {
                if (State != EncounterTimerState.Paused)
                {
                    State = EncounterTimerState.Paused;
                    AuthoritativeClockSeconds = safeClock;
                    _lastSnapshotLocalClock = safeClock;
                    BumpAndPublish();
                    return true;
                }
                return false;
            }

            bool stateChanged = false;
            if (State == EncounterTimerState.Paused)
            {
                State = EncounterTimerState.Running;
                stateChanged = true;
            }

            double scaledDelta = unscaledDeltaSeconds * TimeScale;
            if (!double.IsNaN(scaledDelta) && !double.IsInfinity(scaledDelta) && scaledDelta > 0d)
            {
                double nextElapsed = ElapsedSeconds + scaledDelta;
                ElapsedSeconds = (double.IsNaN(nextElapsed) || double.IsInfinity(nextElapsed))
                    ? double.MaxValue
                    : nextElapsed;
            }
            AuthoritativeClockSeconds = safeClock;
            _lastSnapshotLocalClock = safeClock;

            if (Mode == EncounterTimerMode.Countdown && ElapsedSeconds >= DurationSeconds)
            {
                ElapsedSeconds = DurationSeconds;
                State = EncounterTimerState.Completed;
                completedThisTick = true;
                SynchronizedTimerSnapshot snap = BumpAndPublish();
                Completed?.Invoke(snap);
                return true;
            }

            if (stateChanged)
                BumpAndPublish();

            return stateChanged;
        }

        public SynchronizedTimerSnapshot ExportSnapshot()
        {
            return new SynchronizedTimerSnapshot(
                RoomEpoch,
                TimerId,
                Mode,
                State,
                Revision,
                DurationSeconds,
                ElapsedSeconds,
                AuthoritativeClockSeconds,
                TimeScale);
        }

        /// <summary>
        /// Publishes a monotonic-revision sync heartbeat while the timer is actively running so
        /// remote clients reset their bounded extrapolation window beyond <c>maxClientExtrapolationSeconds</c>.
        /// </summary>
        public bool PublishSyncSnapshot(double clockSeconds, out SynchronizedTimerSnapshot snapshot)
        {
            if (State != EncounterTimerState.Running || IsSessionPaused)
            {
                snapshot = ExportSnapshot();
                return false;
            }

            double safeClock = SanitizeClock(clockSeconds);
            AuthoritativeClockSeconds = safeClock;
            _lastSnapshotLocalClock = safeClock;
            snapshot = BumpAndPublish();
            return true;
        }

        public bool TryApplyRemoteSnapshot(SynchronizedTimerSnapshot snapshot, double localClockSeconds)
        {
            if (snapshot.RoomEpoch != RoomEpoch)
                return false;
            if (!string.Equals(snapshot.TimerId, TimerId, StringComparison.Ordinal))
                return false;
            if (snapshot.Revision == 0ul || snapshot.Revision <= Revision)
                return false;
            if (double.IsNaN(localClockSeconds) || double.IsInfinity(localClockSeconds))
                return false;

            bool wasCompleted = State == EncounterTimerState.Completed;
            Mode = snapshot.Mode;
            State = snapshot.State;
            Revision = snapshot.Revision;
            DurationSeconds = snapshot.DurationSeconds;
            ElapsedSeconds = snapshot.ElapsedSeconds;
            AuthoritativeClockSeconds = snapshot.AuthoritativeClockSeconds;
            TimeScale = ClampTimeScale(snapshot.TimeScale);
            _lastSnapshotLocalClock = localClockSeconds;

            SynchronizedTimerSnapshot normalized = ExportSnapshot();
            SnapshotPublished?.Invoke(normalized);
            if (!wasCompleted && State == EncounterTimerState.Completed)
                Completed?.Invoke(normalized);
            return true;
        }

        private double SanitizeClock(double clockSeconds) =>
            (double.IsNaN(clockSeconds) || double.IsInfinity(clockSeconds)) ? AuthoritativeClockSeconds : clockSeconds;

        public double GetProjectedElapsed(double localClockSeconds)
        {
            if (State != EncounterTimerState.Running || IsSessionPaused)
                return ElapsedSeconds;

            double delta = localClockSeconds - _lastSnapshotLocalClock;
            if (delta < 0d || double.IsNaN(delta) || double.IsInfinity(delta))
                delta = 0d;
            if (delta > _maxClientExtrapolationSeconds)
                delta = _maxClientExtrapolationSeconds;

            double projected = ElapsedSeconds + (delta * TimeScale);
            if (Mode == EncounterTimerMode.Countdown && projected > DurationSeconds)
                projected = DurationSeconds;
            return projected;
        }

        public double GetProjectedRemaining(double localClockSeconds)
        {
            if (Mode != EncounterTimerMode.Countdown)
                return 0d;
            return Math.Max(0d, DurationSeconds - GetProjectedElapsed(localClockSeconds));
        }

        private SynchronizedTimerSnapshot BumpAndPublish()
        {
            Revision = Revision == ulong.MaxValue ? 1ul : Revision + 1ul;
            SynchronizedTimerSnapshot snap = ExportSnapshot();
            SnapshotPublished?.Invoke(snap);
            return snap;
        }

        private static float ClampTimeScale(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value))
                return 1f;
            if (value < MinTimeScale)
                return MinTimeScale;
            if (value > MaxTimeScale)
                return MaxTimeScale;
            return value;
        }
    }
}
