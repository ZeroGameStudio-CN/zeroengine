using System;
using NUnit.Framework;
#if UNITY_5_3_OR_NEWER
using UnityEngine.TestTools.Constraints;
using AllocIs = UnityEngine.TestTools.Constraints.Is;
#endif

namespace ZeroEngine.GameFeel.Tests
{
    internal static class GameFeelAllocationAssert
    {
        private static bool calibrated;

        public static void Zero(TestDelegate action, string message = null)
        {
            if (action == null) throw new ArgumentNullException(nameof(action));
#if UNITY_5_3_OR_NEWER
            if (!calibrated)
            {
                Assert.That(static () =>
                {
                    var probe = new byte[256];
                    GC.KeepAlive(probe);
                }, AllocIs.AllocatingGCMemory(),
                    "Unity GC allocation constraint must actively detect managed allocations.");
                calibrated = true;
            }

            Assert.That(action, AllocIs.Not.AllocatingGCMemory(),
                message ?? "Expected 0 managed bytes allocated.");
#else
            if (!calibrated)
            {
                long probeBefore = GC.GetAllocatedBytesForCurrentThread();
                var probe = new byte[256];
                GC.KeepAlive(probe);
                long probeDelta = GC.GetAllocatedBytesForCurrentThread() - probeBefore;
                Assert.That(probeDelta, Is.GreaterThan(0L),
                    ".NET runtime must actively measure per-thread managed allocations.");
                calibrated = true;
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            action();
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(allocated, Is.Zero,
                message ?? $"Expected 0 managed bytes allocated, got {allocated} bytes.");
#endif
        }
    }
}
