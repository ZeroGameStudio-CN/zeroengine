using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Networking;

[assembly: InternalsVisibleTo("ZeroEngine.Clock.Tests.Editor")]

namespace ZeroEngine.Clock.Unity
{
    /// <summary>
    /// A shared Unity-thread UTC source. Normal reads never wait for a network request.
    /// A single caller may opt into waiting for the initial calibration with ReadUtcAsync.
    /// </summary>
    public sealed class UnityUtcSynchronizer : IUtcClock, IDisposable
    {
        private const int RetrySeconds = 30;
        private const int RefreshSeconds = 900;
        private readonly TrustedUtcClock clock;
        private readonly string[] urls;
        private readonly int timeout;
        private readonly Func<double> seconds;
        private readonly bool requireNoStore;
        private readonly ApplicationMonotonicTimer ownedTimer;
        private UnityWebRequest pending;
        private int observedFaultCount;
        private int pendingFaultCount;
        private double due, lastSync = double.NegativeInfinity;
        private double lastPlatformResumeAt = double.NegativeInfinity;
        private int retry = RetrySeconds;
        private bool hasActiveSample;
        private double activeSampleNow;
        private bool activeSampleValid;
        private bool disposed;

        /// <summary>
        /// When enabled, compensates validated HTTP Date samples once by half of the observed round-trip time.
        /// Defaults to false to preserve exact raw Date header semantics.
        /// </summary>
        public bool CompensateHttpDateRtt { get; set; }

        public bool IsInFlight => pending != null;
        public DateTime UtcNow => GetReading().UtcNow;
        public long UnixSeconds => new DateTimeOffset(UtcNow).ToUnixTimeSeconds();
        public event Action Calibrated
        {
            add => clock.Calibrated += value;
            remove => clock.Calibrated -= value;
        }

        /// <summary>Create one application-owned sampler. Dispose on reset if the host skips domain reload.</summary>
        public static UnityUtcSynchronizer ForApplication(
            Func<DateTime?> platformUtc = null, IUtcAnchorStore store = null,
            IReadOnlyList<string> endpoints = null, UtcClockOptions options = null,
            int timeoutSeconds = 3, bool requireNoStore = false)
        {
            var timer = ApplicationMonotonicTimer.CreateDefault();
            Func<double> elapsedSeconds = timer.ReadSeconds;
            var source = new TrustedUtcClock(platformUtc, store, options,
                elapsed: () => TimeSpan.FromSeconds(elapsedSeconds()));
            var sync = new UnityUtcSynchronizer(source, endpoints, timeoutSeconds, requireNoStore,
                realtime: elapsedSeconds, ownedTimer: timer);
            if (Application.isPlaying)
            {
                Application.focusChanged += sync.OnFocus;
                Application.quitting += sync.Dispose;
            }
            return sync;
        }

        public UnityUtcSynchronizer(TrustedUtcClock clock, IReadOnlyList<string> endpoints,
            int timeoutSeconds = 3, bool requireNoStore = false, Func<double> realtime = null)
            : this(clock, endpoints, timeoutSeconds, requireNoStore, realtime, ownedTimer: null)
        {
        }

        private UnityUtcSynchronizer(TrustedUtcClock clock, IReadOnlyList<string> endpoints,
            int timeoutSeconds, bool requireNoStore, Func<double> realtime, ApplicationMonotonicTimer ownedTimer)
        {
            this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
            this.requireNoStore = requireNoStore;
            this.ownedTimer = ownedTimer;
            observedFaultCount = ownedTimer != null ? ownedTimer.FaultCount : 0;
            seconds = realtime ?? (() => Time.realtimeSinceStartupAsDouble);
            var list = new List<string>();
            if (endpoints != null)
                for (int i = 0; i < endpoints.Count; i++)
                    if (UtcHttpDate.IsEndpoint(endpoints[i]) && !list.Contains(endpoints[i]))
                        list.Add(endpoints[i]);
            urls = list.ToArray();
            timeout = Math.Min(5, Math.Max(1, timeoutSeconds));
        }

        internal static UnityUtcSynchronizer CreateForTesting(
            Func<DateTime?> platformUtc, IUtcAnchorStore store, IReadOnlyList<string> endpoints,
            UtcClockOptions options, Func<DateTime> deviceUtc, Func<double> nativeSource,
            Func<double> fallbackSource, int timeoutSeconds = 3, bool requireNoStore = false)
        {
            var timer = new ApplicationMonotonicTimer(nativeSource, fallbackSource);
            Func<double> elapsedSeconds = timer.ReadSeconds;
            var source = new TrustedUtcClock(platformUtc, store, options,
                deviceUtc: deviceUtc, elapsed: () => TimeSpan.FromSeconds(elapsedSeconds()));
            return new UnityUtcSynchronizer(source, endpoints, timeoutSeconds, requireNoStore,
                realtime: elapsedSeconds, ownedTimer: timer);
        }

        internal static bool ResolveHttpDateResponse(
            long status, string date, string age, string cacheControl,
            bool requireNoStore, bool compensateHttpDateRtt, TimeSpan roundTrip, out DateTime utc)
        {
            bool ok = requireNoStore
                ? UtcHttpDate.TryReadUncached(status, date, age, cacheControl, roundTrip, out utc)
                : UtcHttpDate.TryRead(status, date, age, roundTrip, out utc);
            if (ok && compensateHttpDateRtt)
                ok = UtcHttpDate.TryCompensateHalfRoundTrip(utc, roundTrip, out utc);
            return ok;
        }

        public UtcReading GetReading()
        {
            if (disposed) throw new ObjectDisposedException(nameof(UnityUtcSynchronizer));
            if (ownedTimer != null)
            {
                if (hasActiveSample)
                    return GetReadingWithOwnedTimer(activeSampleNow, activeSampleValid, allowPlatformPoll: true);
                bool timerValid = TryReadSeconds(out double now);
                return GetReadingWithOwnedTimer(now, timerValid, allowPlatformPoll: true);
            }

            var result = clock.GetReading();
            if (urls.Length == 0) return result;
            if (clock.HasRecentPlatformSample)
            {
                if (IsInFlight) Cancel();
            }
            else if (!IsInFlight && ReadLegacySeconds() >= due)
                TryStart();
            return result;
        }

        private UtcReading GetReadingWithOwnedTimer(double now, bool timerValid, bool allowPlatformPoll)
        {
            TimeSpan nowTs = TimeSpan.FromSeconds(now);
            if (!timerValid)
            {
                clock.InvalidateVerifiedAnchor();
                return clock.GetReadingAt(nowTs, allowPlatformPoll: false);
            }

            var result = clock.GetReadingAt(nowTs, allowPlatformPoll: allowPlatformPoll);
            if (urls.Length == 0) return result;
            if (clock.HasRecentPlatformSampleAt(nowTs))
            {
                if (IsInFlight) Cancel();
            }
            else if (!IsInFlight && now >= due)
            {
                SendAt(0, now, timerValid: true, completed: null);
            }
            return result;
        }

        public bool TryGetVerifiedUtc(out DateTime utc)
        {
            utc = default;
            if (disposed) return false;
            var reading = GetReading();
            if (!reading.IsVerified) return false;
            utc = reading.UtcNow;
            return true;
        }

        /// <summary>Wait at most one endpoint timeout, even when multiple endpoints are configured.</summary>
        public async Awaitable<DateTime> ReadUtcAsync()
        {
            var reading = GetReading();
            if (reading.IsVerified || !IsInFlight) return reading.UtcNow;
            if (!TryReadSeconds(out double start)) return reading.UtcNow;
            double deadline = start + timeout;
            while (IsInFlight && TryReadSeconds(out double current) && current < deadline)
                await Awaitable.NextFrameAsync();
            return disposed ? reading.UtcNow : GetReading().UtcNow;
        }

        public void Tick()
        {
            if (!disposed) GetReading();
        }

        private void OnFocus(bool focused)
        {
            if (focused) Resume();
        }

        /// <summary>Forwards mobile host OnApplicationPause(false) notifications to Resume().</summary>
        public void OnApplicationPause(bool paused)
        {
            if (!paused) Resume();
        }

        public void Resume()
        {
            if (disposed) return;
            bool timerValid = TryReadSeconds(out double now);
            if (!timerValid)
            {
                clock.InvalidateVerifiedAnchor();
                return;
            }

            TimeSpan nowTs = TimeSpan.FromSeconds(now);
            if (now - lastPlatformResumeAt >= 1.0)
            {
                lastPlatformResumeAt = now;
                bool refreshed;
                if (ownedTimer != null)
                {
                    bool prevActive = hasActiveSample;
                    double prevNow = activeSampleNow;
                    bool prevValid = activeSampleValid;
                    hasActiveSample = true;
                    activeSampleNow = now;
                    activeSampleValid = true;
                    try { refreshed = clock.RefreshPlatformAt(nowTs); }
                    finally
                    {
                        hasActiveSample = prevActive;
                        activeSampleNow = prevNow;
                        activeSampleValid = prevValid;
                    }
                }
                else
                {
                    refreshed = clock.RefreshPlatform();
                }

                if (refreshed)
                {
                    Cancel();
                    return;
                }
            }
            else if (ownedTimer != null ? clock.HasRecentPlatformSampleAt(nowTs) : clock.HasRecentPlatformSample)
            {
                Cancel();
                return;
            }
            // Preserve failure backoff and an outstanding request across rapid focus/pause changes.
            if (retry == RetrySeconds && now - lastSync >= 60) due = 0;
            if (ownedTimer != null)
                GetReadingWithOwnedTimer(now, timerValid: true, allowPlatformPoll: false);
            else
                TickWithoutPlatformPoll(now);
        }

        private void TickWithoutPlatformPoll(double now)
        {
            if (urls.Length == 0) return;
            if (clock.HasRecentPlatformSample)
            {
                if (IsInFlight) Cancel();
            }
            else if (!IsInFlight && now >= due)
            {
                SendAt(0, now, timerValid: true, completed: null);
            }
        }

        public bool TryStart(Action<bool, DateTime> completed = null)
        {
            if (disposed || IsInFlight || urls.Length == 0) return false;
            if (ownedTimer != null)
            {
                bool timerValid = TryReadSeconds(out double now);
                if (!timerValid) return false;
                if (clock.HasRecentPlatformSampleAt(TimeSpan.FromSeconds(now))) return false;
                return SendAt(0, now, timerValid: true, completed);
            }

            if (clock.HasRecentPlatformSample) return false;
            return SendAt(0, ReadLegacySeconds(), timerValid: true, completed);
        }

        private bool SendAt(int start, double now, bool timerValid, Action<bool, DateTime> completed)
        {
            if (!timerValid) return false;
            int faultCount = ownedTimer != null ? ownedTimer.FaultCount : 0;
            for (int i = start; i < urls.Length; i++)
            {
                UnityWebRequest request = null;
                try
                {
                    request = UnityWebRequest.Head(urls[i]);
                    request.redirectLimit = 0;
                    request.timeout = timeout;
                    request.SetRequestHeader("Cache-Control", "no-cache, no-store");
                    pendingFaultCount = faultCount;
                    pending = request;
                    int next = i + 1;
                    var operation = request.SendWebRequest();
                    operation.completed += _ => Finish(request, now, faultCount, next, completed);
                    return true;
                }
                catch (Exception)
                {
                    pending = null;
                    request?.Dispose();
                }
            }
            due = now + retry;
            retry = Math.Min(300, retry * 2);
            return false;
        }

        private void Finish(UnityWebRequest request, double sent, int sentFaultCount, int next, Action<bool, DateTime> completed)
        {
            if (!ReferenceEquals(pending, request)) return;
            pending = null;
            bool succeeded;
            long status = 0;
            string date = null;
            string age = null;
            string cacheControl = null;
            using (request)
            {
                succeeded = request.result == UnityWebRequest.Result.Success;
                if (succeeded)
                {
                    status = request.responseCode;
                    date = request.GetResponseHeader("Date");
                    age = request.GetResponseHeader("Age");
                    cacheControl = request.GetResponseHeader("Cache-Control");
                }
            }

            CompleteHttpSample(sent, sentFaultCount, succeeded, status, date, age, cacheControl, next, completed);
        }

        internal bool CompleteHttpSampleForTesting(
            double sent, int sentFaultCount, long status, string date, string age, string cacheControl,
            Action<bool, DateTime> completed = null)
        {
            bool accepted = false;
            CompleteHttpSample(sent, sentFaultCount, succeeded: true, status, date, age, cacheControl, next: urls.Length,
                (ok, utc) =>
                {
                    accepted = ok;
                    completed?.Invoke(ok, utc);
                });
            return accepted;
        }

        internal double ReadSecondsForTesting()
        {
            TryReadSeconds(out double value);
            return value;
        }
        internal bool TryReadSecondsForTesting(out double value) => TryReadSeconds(out value);
        internal int CurrentTimerFaultCount => ownedTimer != null ? ownedTimer.FaultCount : 0;

        private void CompleteHttpSample(
            double sent, int sentFaultCount, bool succeeded, long status, string date, string age, string cacheControl,
            int next, Action<bool, DateTime> completed)
        {
            bool ok = false;
            DateTime utc = default;
            bool timerValid = TryReadSeconds(out double now);
            bool crossedTimerFault = !timerValid || (ownedTimer != null && ownedTimer.FaultCount != sentFaultCount);
            double duration = now - sent;

            if (!crossedTimerFault && succeeded && duration >= 0 && duration <= timeout)
            {
                var roundTrip = TimeSpan.FromSeconds(duration);
                ok = ResolveHttpDateResponse(status, date, age, cacheControl,
                    requireNoStore, CompensateHttpDateRtt, roundTrip, out utc);
            }

            if (crossedTimerFault)
            {
                if (timerValid) due = 0;
                completed?.Invoke(false, default);
                return;
            }

            TimeSpan nowTs = TimeSpan.FromSeconds(now);
            bool hasRecentPlatform = ownedTimer != null
                ? clock.HasRecentPlatformSampleAt(nowTs)
                : clock.HasRecentPlatformSample;

            if (hasRecentPlatform)
            {
                completed?.Invoke(false, default);
                return;
            }
            if (!ok && SendAt(next, now, timerValid: true, completed)) return;
            if (ok)
            {
                // Subscribers may immediately read the clock from inside the notification.
                lastSync = now;
                due = now + RefreshSeconds;
                retry = RetrySeconds;
                if (ownedTimer != null)
                {
                    bool prevActive = hasActiveSample;
                    double prevNow = activeSampleNow;
                    bool prevValid = activeSampleValid;
                    hasActiveSample = true;
                    activeSampleNow = now;
                    activeSampleValid = true;
                    try { ok = clock.ApplyNetworkUtcCalibrationAt(utc, nowTs); }
                    finally
                    {
                        hasActiveSample = prevActive;
                        activeSampleNow = prevNow;
                        activeSampleValid = prevValid;
                    }
                }
                else
                {
                    ok = clock.ApplyNetworkUtcCalibration(utc);
                }
            }
            completed?.Invoke(ok, ok ? utc : default);
        }

        private double ReadLegacySeconds() => seconds();

        private bool TryReadSeconds(out double value)
        {
            if (ownedTimer == null)
            {
                value = seconds();
                return true;
            }

            bool valid = ownedTimer.TryReadSeconds(out value);
            HandleTimerFaultIfNeeded(valid);
            return valid;
        }

        private bool HandleTimerFaultIfNeeded(bool timerValid)
        {
            if (ownedTimer == null || ownedTimer.FaultCount == observedFaultCount)
                return false;

            observedFaultCount = ownedTimer.FaultCount;
            lastPlatformResumeAt = double.NegativeInfinity;
            Cancel();
            clock.InvalidateVerifiedAnchor();
            if (timerValid)
                due = 0;
            return true;
        }

        private void Cancel()
        {
            var old = pending;
            pending = null;
            if (old == null) return;
            try { old.Abort(); }
            finally { old.Dispose(); }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Application.focusChanged -= OnFocus;
            Application.quitting -= Dispose;
            Cancel();
            ownedTimer?.Dispose();
        }

        internal sealed class ApplicationMonotonicTimer : IDisposable
        {
#if UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR)
            [DllImport("kernel32.dll")]
            private static extern ulong GetTickCount64();
#endif

            private Func<double> nativeSource;
            private readonly Func<double> fallbackSource;
#if UNITY_ANDROID && !UNITY_EDITOR
            private AndroidJavaClass androidSystemClock;
#endif
            private bool usingFallback;
            private bool hasFallbackOrigin;
            private bool inFaultedState;
            private double lastRawNative;
            private double lastRawFallback;
            private double lastReturned;
            private double fallbackBaseSeconds;
            private double fallbackOrigin;
            private bool disposed;

            public int FaultCount { get; private set; }

            public static ApplicationMonotonicTimer CreateDefault()
            {
                Func<double> unityFallback = () => Time.realtimeSinceStartupAsDouble;
#if UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR)
                return new ApplicationMonotonicTimer(() => GetTickCount64() / 1000.0, unityFallback);
#elif UNITY_ANDROID && !UNITY_EDITOR
                AndroidJavaClass systemClock = null;
                try
                {
                    systemClock = new AndroidJavaClass("android.os.SystemClock");
                    long probe = systemClock.CallStatic<long>("elapsedRealtime");
                    if (probe >= 0)
                    {
                        var timer = new ApplicationMonotonicTimer(
                            () => systemClock.CallStatic<long>("elapsedRealtime") / 1000.0,
                            unityFallback);
                        timer.androidSystemClock = systemClock;
                        return timer;
                    }
                }
                catch (Exception)
                {
                    // Fall back permanently to Unity realtime when JNI probing fails.
                }
                systemClock?.Dispose();
                return new ApplicationMonotonicTimer(null, unityFallback);
#else
                return new ApplicationMonotonicTimer(null, unityFallback);
#endif
            }

            internal ApplicationMonotonicTimer(Func<double> nativeSource, Func<double> fallbackSource)
            {
                this.fallbackSource = fallbackSource ?? (() => Time.realtimeSinceStartupAsDouble);
                this.nativeSource = nativeSource;

                if (nativeSource != null)
                {
                    try
                    {
                        double initial = nativeSource();
                        if (IsValidSample(initial))
                        {
                            lastRawNative = initial;
                            lastReturned = initial;
                            usingFallback = false;
                            return;
                        }
                    }
                    catch (Exception)
                    {
                        // Choose Unity fallback for the lifetime of this timer when initial probe fails.
                    }
                }

                usingFallback = true;
                this.nativeSource = null;
                if (TryReadFallback(out double fb))
                {
                    hasFallbackOrigin = true;
                    inFaultedState = false;
                    fallbackBaseSeconds = fb;
                    fallbackOrigin = fb;
                    lastRawFallback = fb;
                    lastReturned = fb;
                }
                else
                {
                    hasFallbackOrigin = false;
                    inFaultedState = true;
                    fallbackBaseSeconds = 0d;
                    lastReturned = 0d;
                }
            }

            public double ReadSeconds()
            {
                TryReadSeconds(out double value);
                return value;
            }

            public bool TryReadSeconds(out double value)
            {
                if (usingFallback)
                {
                    if (!TryReadFallback(out double fb))
                    {
                        hasFallbackOrigin = false;
                        if (!inFaultedState)
                        {
                            inFaultedState = true;
                            FaultCount++;
                        }
                        value = lastReturned;
                        return false;
                    }

                    if (!hasFallbackOrigin)
                    {
                        hasFallbackOrigin = true;
                        fallbackBaseSeconds = lastReturned;
                        fallbackOrigin = fb;
                        lastRawFallback = fb;
                        if (inFaultedState)
                        {
                            inFaultedState = false;
                            FaultCount++;
                        }
                        value = lastReturned;
                        return true;
                    }

                    if (fb < lastRawFallback)
                    {
                        fallbackBaseSeconds = lastReturned;
                        fallbackOrigin = fb;
                        lastRawFallback = fb;
                        if (!inFaultedState)
                        {
                            inFaultedState = true;
                            FaultCount++;
                        }
                        value = lastReturned;
                        return false;
                    }

                    if (inFaultedState)
                    {
                        inFaultedState = false;
                        FaultCount++;
                    }

                    lastRawFallback = fb;
                    double continuous = fallbackBaseSeconds + (fb - fallbackOrigin);
                    if (continuous > lastReturned) lastReturned = continuous;
                    value = lastReturned;
                    return true;
                }

                try
                {
                    double raw = nativeSource();
                    if (IsValidSample(raw) && raw >= lastRawNative)
                    {
                        inFaultedState = false;
                        lastRawNative = raw;
                        lastReturned = raw;
                        value = raw;
                        return true;
                    }
                }
                catch (Exception)
                {
                    // Transition below with continuous baseline and incremented fault generation.
                }

                bool fallbackReady = TransitionToContinuousFallback();
                value = lastReturned;
                return fallbackReady;
            }

            private bool TransitionToContinuousFallback()
            {
                usingFallback = true;
                nativeSource = null;
                fallbackBaseSeconds = lastReturned;
                FaultCount++;
                ReleasePlatformHandle();
                if (TryReadFallback(out double fb))
                {
                    hasFallbackOrigin = true;
                    inFaultedState = false;
                    fallbackOrigin = fb;
                    lastRawFallback = fb;
                    return true;
                }

                hasFallbackOrigin = false;
                inFaultedState = true;
                fallbackOrigin = 0d;
                lastRawFallback = 0d;
                return false;
            }

            private bool TryReadFallback(out double value)
            {
                try
                {
                    double sample = fallbackSource();
                    if (IsValidSample(sample))
                    {
                        value = sample;
                        return true;
                    }
                }
                catch (Exception)
                {
                }

                value = 0d;
                return false;
            }

            private static bool IsValidSample(double value) => !double.IsNaN(value) && !double.IsInfinity(value) && value >= 0d;

            private void ReleasePlatformHandle()
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                var handle = androidSystemClock;
                androidSystemClock = null;
                handle?.Dispose();
#endif
            }

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                ReleasePlatformHandle();
            }
        }
    }
}
