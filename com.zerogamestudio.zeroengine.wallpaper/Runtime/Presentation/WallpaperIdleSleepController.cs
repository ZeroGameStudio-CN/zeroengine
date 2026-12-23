using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace ZeroEngine.Wallpaper
{
    /// <summary>
    /// Interruptible OS wait helper that eliminates Unity's busy-spin CPU burn when a wallpaper/idle
    /// window is provably occluded or invisible (vSyncCount=0 / targetFrameRate limiter spin).
    /// On Windows, uses MsgWaitForMultipleObjects(QS_ALLINPUT) so any Win32 session/power/window/input
    /// message or explicit SignalWake() wakes the main thread in sub-millisecond latency at ~0% CPU.
    /// On non-Windows platforms, uses ManualResetEventSlim.Wait(timeoutMs).
    /// </summary>
    public sealed class WallpaperIdleSleepController : IDisposable
    {
        private const int DefaultMinPumpYieldMs = 1;

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        private const uint QS_ALLINPUT = 0x04FF;
        private const uint WAIT_OBJECT_0 = 0x00000000;
        private const uint WAIT_TIMEOUT = 0x00000102;
        private const uint WAIT_FAILED = 0xFFFFFFFF;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateEvent(IntPtr lpEventAttributes, bool bManualReset, bool bInitialState, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetEvent(IntPtr hEvent);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ResetEvent(IntPtr hEvent);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint MsgWaitForMultipleObjects(
            uint nCount,
            IntPtr[] pHandles,
            bool fWaitAll,
            uint dwMilliseconds,
            uint dwWakeMask);

        private IntPtr _win32WakeEvent;
        private IntPtr[] _win32HandleArray;
        private bool _win32InitAttempted;
#endif

        private readonly ManualResetEventSlim _managedWake = new(false);
        private bool _disposed;

        /// <summary>
        /// Signals any in-flight wait to return immediately (safe from any thread / WndProc).
        /// </summary>
        public void SignalWake()
        {
            if (_disposed)
                return;

            try { _managedWake.Set(); } catch (ObjectDisposedException) { }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            IntPtr evt = _win32WakeEvent;
            if (evt != IntPtr.Zero)
                SetEvent(evt);
#endif
        }

        /// <summary>
        /// Clears the wake signal right before entering a throttled sleep slice.
        /// </summary>
        public void ResetWake()
        {
            if (_disposed)
                return;

            _managedWake.Reset();

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            IntPtr evt = EnsureWin32Event();
            if (evt != IntPtr.Zero)
                ResetEvent(evt);
#endif
        }

        /// <summary>
        /// Waits up to <paramref name="timeoutMs"/> milliseconds, waking early on SignalWake() or
        /// (on Windows) any queued window message. Returns true if woken early by SignalWake().
        /// </summary>
        public bool WaitInterruptible(int timeoutMs)
        {
            if (_disposed || timeoutMs <= 0)
                return false;

            if (_managedWake.IsSet)
                return true;

            int clampedMs = timeoutMs > 200 ? 200 : timeoutMs;

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            IntPtr evt = EnsureWin32Event();
            if (evt != IntPtr.Zero)
            {
                _win32HandleArray[0] = evt;
                uint waitResult = MsgWaitForMultipleObjects(1u, _win32HandleArray, false, (uint)clampedMs, QS_ALLINPUT);
                if (waitResult == WAIT_OBJECT_0)
                    return true;
                if (waitResult == WAIT_OBJECT_0 + 1u)
                {
                    // OS message queued: return promptly so Unity pumps WndProc, with a tiny yield
                    // guard against continuous mouse-move/message storms pinning a core at 100%.
                    Thread.Sleep(DefaultMinPumpYieldMs);
                    return _managedWake.IsSet;
                }
                if (waitResult == WAIT_TIMEOUT || waitResult == WAIT_FAILED)
                    return _managedWake.IsSet;
                return false;
            }
#endif

            return _managedWake.Wait(clampedMs);
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            try { _managedWake.Set(); } catch (ObjectDisposedException) { }
            _managedWake.Dispose();

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            if (_win32WakeEvent != IntPtr.Zero)
            {
                SetEvent(_win32WakeEvent);
                CloseHandle(_win32WakeEvent);
                _win32WakeEvent = IntPtr.Zero;
            }
            _win32HandleArray = null;
#endif
        }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        private IntPtr EnsureWin32Event()
        {
            if (_win32InitAttempted)
                return _win32WakeEvent;

            _win32InitAttempted = true;
            try
            {
                IntPtr evt = CreateEvent(IntPtr.Zero, bManualReset: true, bInitialState: false, lpName: null);
                if (evt != IntPtr.Zero)
                {
                    _win32WakeEvent = evt;
                    _win32HandleArray = new[] { evt };
                }
            }
            catch
            {
                _win32WakeEvent = IntPtr.Zero;
                _win32HandleArray = null;
            }
            return _win32WakeEvent;
        }
#endif
    }
}
