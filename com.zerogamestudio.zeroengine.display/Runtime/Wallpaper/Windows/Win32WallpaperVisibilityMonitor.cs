#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
using System;
using System.Runtime.InteropServices;

namespace ZeroEngine.Wallpaper
{
    public interface IWin32VisibilityBackend
    {
        bool RegisterSessionNotification(IntPtr hwnd);
        void UnregisterSessionNotification(IntPtr hwnd);
        IntPtr RegisterPowerSettingNotification(IntPtr hwnd, Guid settingGuid);
        void UnregisterPowerSettingNotification(IntPtr handle);
        bool AttachWindowMessageListener(IntPtr hwnd, Action<IntPtr, uint, IntPtr, IntPtr> listener);
        void DetachWindowMessageListener(Action<IntPtr, uint, IntPtr, IntPtr> listener);
        bool TryReadPowerSettingDword(IntPtr lParam, out Guid settingGuid, out uint value);
        bool IsIconic(IntPtr hwnd);
        bool IsWindow(IntPtr hwnd);
    }

    public sealed class NativeWin32VisibilityBackend : IWin32VisibilityBackend
    {
        private const uint NOTIFY_FOR_THIS_SESSION = 0;
        private const uint DEVICE_NOTIFY_WINDOW_HANDLE = 0;

        [DllImport("wtsapi32.dll", SetLastError = true)]
        private static extern bool WTSRegisterSessionNotification(IntPtr hWnd, uint dwFlags);

        [DllImport("wtsapi32.dll", SetLastError = true)]
        private static extern bool WTSUnRegisterSessionNotification(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr RegisterPowerSettingNotification(IntPtr hRecipient, ref Guid powerSettingGuid, uint flags);

        [DllImport("user32.dll", EntryPoint = "UnregisterPowerSettingNotification", SetLastError = true)]
        private static extern bool NativeUnregisterPowerSettingNotification(IntPtr handle);

        [DllImport("user32.dll", EntryPoint = "IsIconic")]
        private static extern bool NativeIsIconic(IntPtr hWnd);

        [DllImport("user32.dll", EntryPoint = "IsWindow")]
        private static extern bool NativeIsWindow(IntPtr hWnd);

        [StructLayout(LayoutKind.Sequential)]
        private struct POWERBROADCAST_SETTING_HEADER
        {
            public Guid PowerSetting;
            public uint DataLength;
        }

        public bool RegisterSessionNotification(IntPtr hwnd) =>
            hwnd != IntPtr.Zero && WTSRegisterSessionNotification(hwnd, NOTIFY_FOR_THIS_SESSION);

        public void UnregisterSessionNotification(IntPtr hwnd)
        {
            if (hwnd != IntPtr.Zero)
                WTSUnRegisterSessionNotification(hwnd);
        }

        public IntPtr RegisterPowerSettingNotification(IntPtr hwnd, Guid settingGuid) =>
            hwnd != IntPtr.Zero ? RegisterPowerSettingNotification(hwnd, ref settingGuid, DEVICE_NOTIFY_WINDOW_HANDLE) : IntPtr.Zero;

        public void UnregisterPowerSettingNotification(IntPtr handle)
        {
            if (handle != IntPtr.Zero)
                NativeUnregisterPowerSettingNotification(handle);
        }

        public bool AttachWindowMessageListener(IntPtr hwnd, Action<IntPtr, uint, IntPtr, IntPtr> listener) =>
            WallpaperTray.AddWindowMessageListener(hwnd, listener);

        public void DetachWindowMessageListener(Action<IntPtr, uint, IntPtr, IntPtr> listener) =>
            WallpaperTray.RemoveWindowMessageListener(listener);

        public bool TryReadPowerSettingDword(IntPtr lParam, out Guid settingGuid, out uint value)
        {
            settingGuid = Guid.Empty;
            value = 1u;
            if (lParam == IntPtr.Zero)
                return false;

            try
            {
                POWERBROADCAST_SETTING_HEADER header = Marshal.PtrToStructure<POWERBROADCAST_SETTING_HEADER>(lParam);
                settingGuid = header.PowerSetting;
                int offset = Marshal.SizeOf<POWERBROADCAST_SETTING_HEADER>();
                if (header.DataLength >= 4)
                    value = unchecked((uint)Marshal.ReadInt32(lParam, offset));
                else if (header.DataLength >= 1)
                    value = Marshal.ReadByte(lParam, offset);
                else
                    return false;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public bool IsIconic(IntPtr hwnd) => hwnd != IntPtr.Zero && NativeIsIconic(hwnd);
        public bool IsWindow(IntPtr hwnd) => hwnd != IntPtr.Zero && NativeIsWindow(hwnd);
    }

    /// <summary>
    /// Windows OS visibility monitor using strictly authoritative kernel/session/power signals:
    /// - WM_WTSSESSION_CHANGE (WTS_SESSION_LOCK / UNLOCK / CONSOLE_DISCONNECT / CONNECT)
    /// - WM_POWERBROADCAST (GUID_CONSOLE_DISPLAY_STATE / GUID_SESSION_DISPLAY_STATUS / APM suspend/resume)
    /// - WM_DISPLAYCHANGE / WM_DPICHANGED (immediate wake &amp; topology reset)
    /// - IsIconic / WM_SIZE SIZE_MINIMIZED (ONLY when not attached to desktop WorkerW)
    /// Never uses window rect geometry, pixel sampling, focus loss, or process-name heuristics.
    /// </summary>
    public sealed class Win32WallpaperVisibilityMonitor
    {
        public const uint WM_SIZE = 0x0005;
        public const uint WM_DISPLAYCHANGE = 0x007E;
        public const uint WM_POWERBROADCAST = 0x0218;
        public const uint WM_WTSSESSION_CHANGE = 0x02B1;
        public const uint WM_DPICHANGED = 0x02E0;

        public const int SIZE_RESTORED = 0;
        public const int SIZE_MINIMIZED = 1;
        public const int SIZE_MAXIMIZED = 2;

        public const int WTS_CONSOLE_CONNECT = 0x1;
        public const int WTS_CONSOLE_DISCONNECT = 0x2;
        public const int WTS_REMOTE_CONNECT = 0x3;
        public const int WTS_REMOTE_DISCONNECT = 0x4;
        public const int WTS_SESSION_LOCK = 0x7;
        public const int WTS_SESSION_UNLOCK = 0x8;

        public const int PBT_APMSUSPEND = 0x0004;
        public const int PBT_APMRESUMESUSPEND = 0x0007;
        public const int PBT_APMRESUMEAUTOMATIC = 0x0012;
        public const int PBT_POWERSETTINGCHANGE = 0x8013;

        public static readonly Guid GUID_CONSOLE_DISPLAY_STATE = new("6FE69556-704A-47A0-8F24-C28D936FDA47");
        public static readonly Guid GUID_SESSION_DISPLAY_STATUS = new("2B84C20E-AD23-4DDF-93DB-05FFBD7EFCA5");

        private readonly IWin32VisibilityBackend _backend;
        private readonly object _gate = new();
        private readonly Action<IntPtr, uint, IntPtr, IntPtr> _messageCallback;

        private IntPtr _hwnd;
        private bool _isRunning;
        private bool _sessionRegistered;
        private IntPtr _consoleDisplayNotifyHandle;
        private IntPtr _sessionDisplayNotifyHandle;

        private bool _hasSessionLockUpdate;
        private bool _pendingSessionLocked;
        private bool _hasDisplayPowerUpdate;
        private bool _pendingAllDisplaysOff;
        private bool _hasMinimizedUpdate;
        private bool _pendingMinimized;
        private bool _pendingTopologyChanged;
        private bool _pendingImmediateWake;

        public Win32WallpaperVisibilityMonitor(IWin32VisibilityBackend backend = null)
        {
            _backend = backend ?? new NativeWin32VisibilityBackend();
            _messageCallback = OnWindowMessage;
        }

        public bool IsRunning => _isRunning;
        public bool IsSessionNotificationActive => _sessionRegistered;
        public bool IsPowerNotificationActive => _consoleDisplayNotifyHandle != IntPtr.Zero || _sessionDisplayNotifyHandle != IntPtr.Zero;

        public bool Start(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !_backend.IsWindow(hwnd))
                return false;

            if (_isRunning)
            {
                if (_hwnd == hwnd)
                    return true;
                Stop();
            }

            if (!_backend.AttachWindowMessageListener(hwnd, _messageCallback))
                return false;

            _hwnd = hwnd;
            _sessionRegistered = _backend.RegisterSessionNotification(hwnd);
            _consoleDisplayNotifyHandle = _backend.RegisterPowerSettingNotification(hwnd, GUID_CONSOLE_DISPLAY_STATE);
            _sessionDisplayNotifyHandle = _backend.RegisterPowerSettingNotification(hwnd, GUID_SESSION_DISPLAY_STATUS);
            _isRunning = true;
            return true;
        }

        public void Stop()
        {
            if (!_isRunning && _hwnd == IntPtr.Zero)
                return;

            IntPtr target = _hwnd;
            _isRunning = false;
            _hwnd = IntPtr.Zero;

            if (_consoleDisplayNotifyHandle != IntPtr.Zero)
            {
                _backend.UnregisterPowerSettingNotification(_consoleDisplayNotifyHandle);
                _consoleDisplayNotifyHandle = IntPtr.Zero;
            }

            if (_sessionDisplayNotifyHandle != IntPtr.Zero)
            {
                _backend.UnregisterPowerSettingNotification(_sessionDisplayNotifyHandle);
                _sessionDisplayNotifyHandle = IntPtr.Zero;
            }

            if (_sessionRegistered && target != IntPtr.Zero)
            {
                _backend.UnregisterSessionNotification(target);
                _sessionRegistered = false;
            }

            _backend.DetachWindowMessageListener(_messageCallback);

            lock (_gate)
            {
                _hasSessionLockUpdate = false;
                _pendingSessionLocked = false;
                _hasDisplayPowerUpdate = false;
                _pendingAllDisplaysOff = false;
                _hasMinimizedUpdate = false;
                _pendingMinimized = false;
                _pendingTopologyChanged = false;
                _pendingImmediateWake = false;
            }
        }

        public void Poll(WallpaperVisibilityEvaluator evaluator, double nowSeconds, bool isAttached)
        {
            if (evaluator == null)
                return;

            bool sessionUpdate, sessionLocked;
            bool powerUpdate, displayOff;
            bool minUpdate, minimized;
            bool topologyChanged, immediateWake;

            lock (_gate)
            {
                sessionUpdate = _hasSessionLockUpdate;
                sessionLocked = _pendingSessionLocked;
                _hasSessionLockUpdate = false;

                powerUpdate = _hasDisplayPowerUpdate;
                displayOff = _pendingAllDisplaysOff;
                _hasDisplayPowerUpdate = false;

                minUpdate = _hasMinimizedUpdate;
                minimized = _pendingMinimized;
                _hasMinimizedUpdate = false;

                topologyChanged = _pendingTopologyChanged;
                _pendingTopologyChanged = false;

                immediateWake = _pendingImmediateWake;
                _pendingImmediateWake = false;
            }

            if (sessionUpdate)
                evaluator.SetSessionLocked(sessionLocked, nowSeconds);

            if (powerUpdate)
                evaluator.SetAllDisplaysOff(displayOff, nowSeconds);

            if (topologyChanged)
                evaluator.NotifyTopologyChanged(nowSeconds);

            if (immediateWake)
                evaluator.RequestImmediateWake(nowSeconds, WallpaperVisibilityReason.TransitionOrWakePending);

            if (_isRunning && _hwnd != IntPtr.Zero && _backend.IsWindow(_hwnd))
            {
                bool iconicNow = !isAttached && _backend.IsIconic(_hwnd);
                if (minUpdate)
                    evaluator.SetWindowMinimized(!isAttached && (minimized || iconicNow), nowSeconds);
                else
                    evaluator.SetWindowMinimized(iconicNow, nowSeconds);
            }
            else if (minUpdate)
            {
                evaluator.SetWindowMinimized(!isAttached && minimized, nowSeconds);
            }
        }

        internal void HandleMessageForTests(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam) =>
            OnWindowMessage(hWnd, msg, wParam, lParam);

        private void OnWindowMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == WM_WTSSESSION_CHANGE)
            {
                int reason = unchecked((int)wParam.ToInt64());
                lock (_gate)
                {
                    switch (reason)
                    {
                        case WTS_SESSION_LOCK:
                        case WTS_CONSOLE_DISCONNECT:
                        case WTS_REMOTE_DISCONNECT:
                            _hasSessionLockUpdate = true;
                            _pendingSessionLocked = true;
                            break;
                        case WTS_SESSION_UNLOCK:
                        case WTS_CONSOLE_CONNECT:
                        case WTS_REMOTE_CONNECT:
                            _hasSessionLockUpdate = true;
                            _pendingSessionLocked = false;
                            _pendingImmediateWake = true;
                            break;
                    }
                }
                return;
            }

            if (msg == WM_POWERBROADCAST)
            {
                int powerEvent = unchecked((int)wParam.ToInt64());
                if (powerEvent == PBT_POWERSETTINGCHANGE)
                {
                    if (_backend.TryReadPowerSettingDword(lParam, out Guid settingGuid, out uint state)
                        && (settingGuid == GUID_CONSOLE_DISPLAY_STATE || settingGuid == GUID_SESSION_DISPLAY_STATUS))
                    {
                        // 0 = Monitor Off; 1 = Monitor On; 2 = Monitor Dimmed (still visible — fail open!).
                        bool isOff = state == 0u;
                        lock (_gate)
                        {
                            _hasDisplayPowerUpdate = true;
                            _pendingAllDisplaysOff = isOff;
                            if (!isOff)
                                _pendingImmediateWake = true;
                        }
                    }
                }
                else if (powerEvent == PBT_APMSUSPEND)
                {
                    lock (_gate)
                    {
                        _hasDisplayPowerUpdate = true;
                        _pendingAllDisplaysOff = true;
                    }
                }
                else if (powerEvent == PBT_APMRESUMEAUTOMATIC || powerEvent == PBT_APMRESUMESUSPEND)
                {
                    lock (_gate)
                    {
                        _hasDisplayPowerUpdate = true;
                        _pendingAllDisplaysOff = false;
                        _pendingImmediateWake = true;
                    }
                }
                return;
            }

            if (msg == WM_DISPLAYCHANGE || msg == WM_DPICHANGED)
            {
                lock (_gate)
                {
                    _pendingTopologyChanged = true;
                }
                return;
            }

            if (msg == WM_SIZE)
            {
                int sizeType = unchecked((int)wParam.ToInt64());
                lock (_gate)
                {
                    if (sizeType == SIZE_MINIMIZED)
                    {
                        _hasMinimizedUpdate = true;
                        _pendingMinimized = true;
                    }
                    else if (sizeType == SIZE_RESTORED || sizeType == SIZE_MAXIMIZED)
                    {
                        _hasMinimizedUpdate = true;
                        _pendingMinimized = false;
                        _pendingImmediateWake = true;
                    }
                }
            }
        }
    }
}
#endif
