using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.Clock.Unity;

namespace ZeroEngine.Festival.Unity
{
    /// <summary>Compatibility entry for a standalone festival host with its own HTTPS endpoints.</summary>
    public static class UnityHttpFestivalTimeCalibrator
    {
        private static UnityUtcSynchronizer active;

        public static bool IsInFlight => active?.IsInFlight == true;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void CancelAll()
        {
            active?.Dispose();
            active = null;
        }

        public static bool TryStartCalibration(
            TrustedFestivalClock clock,
            IReadOnlyList<string> endpoints,
            int timeoutSeconds = 3,
            Action<bool, DateTime> onCompleted = null)
        {
            if (clock?.OwnedClock != null && !IsInFlight)
            {
                CancelAll();
                active = new UnityUtcSynchronizer(clock.OwnedClock, endpoints, timeoutSeconds);
                if (active.TryStart(onCompleted)) return true;
            }
            onCompleted?.Invoke(false, default);
            return false;
        }
    }
}
