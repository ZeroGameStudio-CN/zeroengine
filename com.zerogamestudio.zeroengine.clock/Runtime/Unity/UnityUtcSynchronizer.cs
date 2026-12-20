using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Networking;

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
        private UnityWebRequest pending;
        private double due, lastSync = double.NegativeInfinity;
        private int retry = RetrySeconds;
        private bool disposed;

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
            var source = new TrustedUtcClock(platformUtc, store, options,
                elapsed: () => TimeSpan.FromSeconds(Time.realtimeSinceStartupAsDouble));
            var sync = new UnityUtcSynchronizer(source, endpoints, timeoutSeconds, requireNoStore);
            if (Application.isPlaying)
            {
                Application.focusChanged += sync.OnFocus;
                Application.quitting += sync.Dispose;
            }
            return sync;
        }

        public UnityUtcSynchronizer(TrustedUtcClock clock, IReadOnlyList<string> endpoints,
            int timeoutSeconds = 3, bool requireNoStore = false, Func<double> realtime = null)
        {
            this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
            this.requireNoStore = requireNoStore;
            seconds = realtime ?? (() => Time.realtimeSinceStartupAsDouble);
            var list = new List<string>();
            if (endpoints != null)
                for (int i = 0; i < endpoints.Count; i++)
                    if (UtcHttpDate.IsEndpoint(endpoints[i]) && !list.Contains(endpoints[i]))
                        list.Add(endpoints[i]);
            urls = list.ToArray();
            timeout = Math.Min(5, Math.Max(1, timeoutSeconds));
        }

        public UtcReading GetReading()
        {
            if (disposed) throw new ObjectDisposedException(nameof(UnityUtcSynchronizer));
            var result = clock.GetReading();
            if (urls.Length == 0) return result;
            if (clock.HasRecentPlatformSample)
            {
                if (IsInFlight) Cancel();
            }
            else if (!IsInFlight && seconds() >= due)
                TryStart();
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
            double deadline = seconds() + timeout;
            while (IsInFlight && seconds() < deadline)
                await Awaitable.NextFrameAsync();
            return disposed ? reading.UtcNow : clock.UtcNow;
        }

        public void Tick()
        {
            if (!disposed) GetReading();
        }

        private void OnFocus(bool focused)
        {
            if (focused) Resume();
        }

        public void Resume()
        {
            if (disposed) return;
            if (clock.RefreshPlatform())
            {
                Cancel();
                return;
            }
            // Preserve failure backoff and an outstanding request across rapid focus changes.
            if (retry == RetrySeconds && seconds() - lastSync >= 60) due = 0;
            Tick();
        }

        public bool TryStart(Action<bool, DateTime> completed = null)
        {
            if (disposed || IsInFlight || urls.Length == 0 || clock.HasRecentPlatformSample) return false;
            return Send(0, completed);
        }

        private bool Send(int start, Action<bool, DateTime> completed)
        {
            for (int i = start; i < urls.Length; i++)
            {
                UnityWebRequest request = null;
                try
                {
                    request = UnityWebRequest.Head(urls[i]);
                    request.redirectLimit = 0;
                    request.timeout = timeout;
                    request.SetRequestHeader("Cache-Control", "no-cache, no-store");
                    double sent = seconds();
                    pending = request;
                    int next = i + 1;
                    var operation = request.SendWebRequest();
                    operation.completed += _ => Finish(request, sent, next, completed);
                    return true;
                }
                catch (Exception)
                {
                    pending = null;
                    request?.Dispose();
                }
            }
            due = seconds() + retry;
            retry = Math.Min(300, retry * 2);
            return false;
        }

        private void Finish(UnityWebRequest request, double sent, int next, Action<bool, DateTime> completed)
        {
            if (!ReferenceEquals(pending, request)) return;
            pending = null;
            bool ok = false;
            DateTime utc = default;
            double now = seconds();
            using (request)
            {
                double duration = now - sent;
                if (request.result == UnityWebRequest.Result.Success && duration >= 0 && duration <= timeout)
                {
                    long status = request.responseCode;
                    string date = request.GetResponseHeader("Date");
                    string age = request.GetResponseHeader("Age");
                    var roundTrip = TimeSpan.FromSeconds(duration);
                    ok = requireNoStore
                        ? UtcHttpDate.TryReadUncached(status, date, age, request.GetResponseHeader("Cache-Control"), roundTrip, out utc)
                        : UtcHttpDate.TryRead(status, date, age, roundTrip, out utc);
                }
            }
            if (clock.HasRecentPlatformSample)
            {
                completed?.Invoke(false, default);
                return;
            }
            if (!ok && Send(next, completed)) return;
            if (ok)
            {
                // Subscribers may immediately read the clock from inside the notification.
                lastSync = now;
                due = now + RefreshSeconds;
                retry = RetrySeconds;
                ok = clock.ApplyNetworkUtcCalibration(utc);
            }
            completed?.Invoke(ok, ok ? utc : default);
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
        }
    }
}
