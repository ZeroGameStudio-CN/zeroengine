#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

namespace ZeroEngine.Wallpaper
{
    public static class WallpaperTray
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA lpData);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr ExtractIcon(IntPtr hInst, string lpszExeFileName, int nIconIndex);

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern uint GetModuleFileName(IntPtr hModule, StringBuilder lpFilename, uint nSize);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr CallWindowProc(IntPtr lpPrevWndFunc, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private const int GWLP_WNDPROC = -4;
        private const uint NIM_ADD = 0x00000000;
        private const uint NIM_MODIFY = 0x00000001;
        private const uint NIM_DELETE = 0x00000002;
        private const uint NIF_MESSAGE = 0x00000001;
        private const uint NIF_ICON = 0x00000002;
        private const uint NIF_TIP = 0x00000004;
        private const uint NIF_INFO = 0x00000010;
        private const uint WM_USER = 0x0400;
        private const uint WM_TRAYICON = WM_USER + 100;
        private const uint WM_LBUTTONUP = 0x0202;
        private const uint WM_RBUTTONUP = 0x0205;
        private const uint WM_LBUTTONDBLCLK = 0x0203;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NOTIFYICONDATA
        {
            public int cbSize;
            public IntPtr hWnd;
            public uint uID;
            public uint uFlags;
            public uint uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
            public uint dwState;
            public uint dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
            public uint uTimeoutOrVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
            public uint dwInfoFlags;
            public Guid guidItem;
            public IntPtr hBalloonIcon;
        }

        private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private static readonly List<Action<IntPtr, uint, IntPtr, IntPtr>> _messageListeners = new();
        private static WndProcDelegate _wndProcDelegate;
        private static IntPtr _wndProcPtr;
        private static IntPtr _oldWndProc;
        private static NOTIFYICONDATA _notifyData;
        private static bool _isShowing;
        private static IntPtr _hwnd;
        private static IntPtr _customIcon;
        private static bool _hooked;

        public static Action OnLeftClick { get; set; }
        public static Action OnRightClick { get; set; }
        public static Action OnDoubleClick { get; set; }
        public static bool IsShowing => _isShowing;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void ResetStaticStateForDomainReloadDisabled()
        {
            _messageListeners.Clear();
            ResetTrayState();
        }

        /// <summary>
        /// Shares the hardened IL2CPP-safe GWLP_WNDPROC hook with OS visibility monitors (WTS/PowerBroadcast/DisplayChange)
        /// so tray and visibility monitoring never fight over the window's subclass chain.
        /// </summary>
        internal static bool AddWindowMessageListener(IntPtr hwnd, Action<IntPtr, uint, IntPtr, IntPtr> listener)
        {
            if (listener == null || hwnd == IntPtr.Zero || !IsWindow(hwnd))
                return false;

            if (!HookWndProc(hwnd))
                return false;

            if (!_messageListeners.Contains(listener))
                _messageListeners.Add(listener);
            return true;
        }

        internal static void RemoveWindowMessageListener(Action<IntPtr, uint, IntPtr, IntPtr> listener)
        {
            if (listener != null)
                _messageListeners.Remove(listener);

            if (!_isShowing && _messageListeners.Count == 0)
            {
                if (UnhookWndProc())
                    _hwnd = IntPtr.Zero;
            }
        }

        public static bool Show(IntPtr unityWindow, string tooltip = "Wallpaper Mode")
        {
            if (_isShowing) return true;

            if (!HookWndProc(unityWindow))
            {
                Debug.LogError("[ZeroEngine.Wallpaper][Tray] Show aborted: WndProc hook failed.");
                ResetTrayState();
                return false;
            }
            _hwnd = unityWindow;

            var sb = new StringBuilder(260);
            GetModuleFileName(IntPtr.Zero, sb, 260);
            _customIcon = ExtractIcon(IntPtr.Zero, sb.ToString(), 0);

            _notifyData = new NOTIFYICONDATA
            {
                cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
                hWnd = unityWindow,
                uID = 1,
                uFlags = NIF_ICON | NIF_TIP | NIF_MESSAGE,
                uCallbackMessage = WM_TRAYICON,
                hIcon = _customIcon,
                szTip = string.IsNullOrEmpty(tooltip) ? "Wallpaper Mode" : tooltip
            };

            if (Shell_NotifyIcon(NIM_ADD, ref _notifyData))
            {
                _isShowing = true;
                return true;
            }

            Debug.LogError("[ZeroEngine.Wallpaper][Tray] Failed to add tray icon.");
            ResetTrayState();
            return false;
        }

        public static void Hide() => ResetTrayState();

        public static void SetTooltip(string tooltip)
        {
            if (!_isShowing) return;
            _notifyData.szTip = tooltip ?? string.Empty;
            _notifyData.uFlags = NIF_TIP;
            Shell_NotifyIcon(NIM_MODIFY, ref _notifyData);
        }

        public static void ShowBalloon(string title, string text, uint timeoutMs = 3000)
        {
            if (!_isShowing) return;
            _notifyData.uFlags = NIF_INFO;
            _notifyData.szInfoTitle = title ?? string.Empty;
            _notifyData.szInfo = text ?? string.Empty;
            _notifyData.uTimeoutOrVersion = timeoutMs;
            _notifyData.dwInfoFlags = 0;
            Shell_NotifyIcon(NIM_MODIFY, ref _notifyData);
        }

        private static bool HookWndProc(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
                return false;

            if (_wndProcDelegate == null)
            {
                _wndProcDelegate = WndProc;
                _wndProcPtr = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate);
            }

            if (_hooked)
                return _hwnd == hwnd && _oldWndProc != IntPtr.Zero && _oldWndProc != _wndProcPtr;

            IntPtr currentProc = GetWindowLongPtr(hwnd, GWLP_WNDPROC);
            if (currentProc == IntPtr.Zero)
                return false;

            if (currentProc == _wndProcPtr)
            {
                if (_oldWndProc != IntPtr.Zero && _oldWndProc != _wndProcPtr)
                {
                    _hwnd = hwnd;
                    _hooked = true;
                    return true;
                }
                return false;
            }

            IntPtr previous = SetWindowLongPtr(hwnd, GWLP_WNDPROC, _wndProcPtr);
            if (previous != IntPtr.Zero && previous != _wndProcPtr)
            {
                _hwnd = hwnd;
                _oldWndProc = previous;
                _hooked = true;
                return true;
            }

            return false;
        }

        private static bool UnhookWndProc()
        {
            if (!_hooked)
                return true;

            if (_hwnd == IntPtr.Zero || !IsWindow(_hwnd))
            {
                _hooked = false;
                _oldWndProc = IntPtr.Zero;
                return true;
            }

            if (_oldWndProc == IntPtr.Zero || _oldWndProc == _wndProcPtr)
                return false;

            IntPtr currentProc = GetWindowLongPtr(_hwnd, GWLP_WNDPROC);
            if (currentProc != _wndProcPtr)
                return false;

            IntPtr replaced = SetWindowLongPtr(_hwnd, GWLP_WNDPROC, _oldWndProc);
            if (replaced == IntPtr.Zero)
                return false;

            _hooked = false;
            _oldWndProc = IntPtr.Zero;
            return true;
        }

        private static void ResetTrayState()
        {
            if (_isShowing)
                Shell_NotifyIcon(NIM_DELETE, ref _notifyData);

            if (_customIcon != IntPtr.Zero)
            {
                DestroyIcon(_customIcon);
                _customIcon = IntPtr.Zero;
            }

            OnLeftClick = null;
            OnRightClick = null;
            OnDoubleClick = null;
            _notifyData = default;
            _isShowing = false;

            // Only unhook WndProc if no visibility listeners still need the shared window hook.
            if (_messageListeners.Count == 0)
            {
                bool unhooked = UnhookWndProc();
                if (unhooked)
                    _hwnd = IntPtr.Zero;
            }
        }

        [AOT.MonoPInvokeCallback(typeof(WndProcDelegate))]
        private static IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            // Outermost guard: managed exceptions must never unwind across native Win32 WndProc frames.
            try
            {
                if (_messageListeners.Count > 0)
                {
                    for (int i = 0; i < _messageListeners.Count; i++)
                    {
                        try
                        {
                            _messageListeners[i]?.Invoke(hWnd, msg, wParam, lParam);
                        }
                        catch
                        {
                            // Keep native message chain safe from managed listener faults.
                        }
                    }
                }

                if (msg == WM_TRAYICON)
                {
                    try
                    {
                        uint mouseMsg = (uint)lParam.ToInt64();
                        switch (mouseMsg)
                        {
                            case WM_LBUTTONUP:
                                OnLeftClick?.Invoke();
                                break;
                            case WM_RBUTTONUP:
                                OnRightClick?.Invoke();
                                break;
                            case WM_LBUTTONDBLCLK:
                                OnDoubleClick?.Invoke();
                                break;
                        }
                    }
                    catch (Exception ex)
                    {
                        try { Debug.LogException(ex); }
                        catch { /* Isolate throwing custom ILogHandler from native callback. */ }
                    }
                    return IntPtr.Zero;
                }

                IntPtr prevProc = _oldWndProc;
                if (prevProc == IntPtr.Zero || prevProc == _wndProcPtr)
                    return DefWindowProc(hWnd, msg, wParam, lParam);

                return CallWindowProc(prevProc, hWnd, msg, wParam, lParam);
            }
            catch
            {
                return IntPtr.Zero;
            }
        }
    }
}
#endif
