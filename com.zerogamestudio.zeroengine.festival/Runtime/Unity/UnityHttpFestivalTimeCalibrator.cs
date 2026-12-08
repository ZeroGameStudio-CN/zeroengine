using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Networking;

namespace ZeroEngine.Festival.Unity
{
    /// <summary>
    /// Platform-independent asynchronous clock calibrator that reads the standard RFC 1123 "Date"
    /// response header via lightweight HTTP HEAD requests and anchors <see cref="TrustedFestivalClock"/>.
    /// Leaves zero scene objects behind and safely cancels callbacks across Domain Reload / PlayMode transitions.
    /// </summary>
    public static class UnityHttpFestivalTimeCalibrator
    {
        private static int _sessionToken;
        private static bool _inFlight;

        public static bool IsInFlight => _inFlight;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            _sessionToken++;
            _inFlight = false;
        }

        /// <summary>
        /// Cancels any pending calibration callback from applying to the clock.
        /// </summary>
        public static void CancelAll()
        {
            _sessionToken++;
            _inFlight = false;
        }

        /// <summary>
        /// Probes the configured endpoints sequentially until one yields a valid HTTP Date header,
        /// then applies the UTC timestamp to <paramref name="clock"/>.
        /// Fails silently when offline or when no valid endpoints are configured.
        /// </summary>
        public static bool TryStartCalibration(
            TrustedFestivalClock clock,
            IReadOnlyList<string> endpoints,
            int timeoutSeconds = 3,
            Action<bool, DateTime> onCompleted = null)
        {
            if (clock == null || endpoints == null || endpoints.Count == 0)
            {
                onCompleted?.Invoke(false, DateTime.MinValue);
                return false;
            }

            var validUrls = new List<string>(endpoints.Count);
            for (int i = 0; i < endpoints.Count; i++)
            {
                string raw = endpoints[i];
                if (string.IsNullOrWhiteSpace(raw))
                    continue;

                string trimmed = raw.Trim();
                if (trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    || trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                {
                    validUrls.Add(trimmed);
                }
            }

            if (validUrls.Count == 0)
            {
                onCompleted?.Invoke(false, DateTime.MinValue);
                return false;
            }

            int token = ++_sessionToken;
            int clampedTimeout = Mathf.Clamp(timeoutSeconds, 1, 10);
            _inFlight = true;
            SendNext(clock, validUrls, 0, clampedTimeout, token, onCompleted);
            return true;
        }

        private static void SendNext(
            TrustedFestivalClock clock,
            List<string> urls,
            int index,
            int timeoutSeconds,
            int token,
            Action<bool, DateTime> onCompleted)
        {
            if (token != _sessionToken)
                return;

            if (index >= urls.Count)
            {
                _inFlight = false;
                onCompleted?.Invoke(false, DateTime.MinValue);
                return;
            }

            UnityWebRequest request = UnityWebRequest.Head(urls[index]);
            request.timeout = timeoutSeconds;
            request.redirectLimit = 2;

            UnityWebRequestAsyncOperation op = request.SendWebRequest();
            op.completed += _ =>
            {
                DateTime parsedUtc = DateTime.MinValue;
                bool ok = false;

                try
                {
                    if (token == _sessionToken
                        && request.result != UnityWebRequest.Result.ConnectionError
                        && request.result != UnityWebRequest.Result.DataProcessingError
                        && request.responseCode > 0)
                    {
                        string dateHeader = request.GetResponseHeader("Date");
                        ok = TrustedFestivalClock.TryParseHttpDateHeader(dateHeader, out parsedUtc);
                    }
                }
                catch
                {
                    ok = false;
                }
                finally
                {
                    request.Dispose();
                }

                if (token != _sessionToken)
                    return;

                if (ok && clock.ApplyNetworkUtcCalibration(parsedUtc))
                {
                    _inFlight = false;
                    onCompleted?.Invoke(true, parsedUtc);
                    return;
                }

                SendNext(clock, urls, index + 1, timeoutSeconds, token, onCompleted);
            };
        }
    }
}
