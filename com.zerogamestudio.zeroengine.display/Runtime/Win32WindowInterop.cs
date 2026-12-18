using System;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

namespace ZeroEngine.Display
{
    /// <summary>
    /// Narrow internal Win32 window interop shared between ZeroEngine.Display and ZeroEngine.Wallpaper.
    /// Not exposed as a stable public P/Invoke API.
    /// </summary>
    internal static class Win32WindowInterop
    {
        internal const int WM_SIZE = 0x0005;
        internal const int SIZE_RESTORED = 0;
        internal const int WM_ACTIVATE = 0x0006;
        internal const int WA_ACTIVE = 1;
        internal const int WM_MOUSEACTIVATE = 0x0021;
        internal const int MA_ACTIVATE = 1;
        internal const int WM_SPAWN_WORKERW = 0x052C;

        internal const int GWL_STYLE = -16;
        internal const int GWL_EXSTYLE = -20;
        internal const int WS_CHILD = 0x40000000;
        internal const int WS_VISIBLE = 0x10000000;
        internal const int WS_POPUP = unchecked((int)0x80000000);
        internal const int WS_OVERLAPPEDWINDOW = 0x00CF0000;
        internal const uint WS_CAPTION = 0x00C00000u;
        internal const uint WS_SYSMENU = 0x00080000u;
        internal const uint WS_MINIMIZEBOX = 0x00020000u;
        internal const uint WS_BORDER = 0x00800000u;
        internal const uint DefaultNonResizableWindowedStyle = WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX | WS_BORDER;

        internal const int WS_EX_TRANSPARENT = 0x00000020;
        internal const int WS_EX_TOOLWINDOW = 0x00000080;
        internal const int WS_EX_APPWINDOW = 0x00040000;
        internal const int WS_EX_LAYERED = 0x00080000;
        internal const int WS_EX_NOACTIVATE = 0x08000000;
        internal const int LWA_ALPHA = 0x00000002;

        internal const int SW_SHOW = 5;
        internal const int SW_RESTORE = 9;

        internal const uint SWP_NOSIZE = 0x0001u;
        internal const uint SWP_NOMOVE = 0x0002u;
        internal const uint SWP_NOZORDER = 0x0004u;
        internal const uint SWP_NOACTIVATE = 0x0010u;
        internal const uint SWP_FRAMECHANGED = 0x0020u;
        internal const uint SWP_SHOWWINDOW = 0x0040u;

        internal static readonly IntPtr HWND_BOTTOM = new IntPtr(1);

        internal const uint GA_PARENT = 1u;
        internal const uint GA_ROOT = 2u;
        internal const uint GW_OWNER = 4u;
        internal const int MONITOR_DEFAULTTONEAREST = 2;

        internal const uint SMTO_ABORTIFHUNG = 0x0002u;
        internal const int VK_LBUTTON = 0x01;

        internal const int FallbackChromeWidthPixels = 16;
        internal const int FallbackChromeHeightPixels = 48;

        internal readonly struct NativeWindowSnapshot
        {
            public NativeWindowSnapshot(
                IntPtr hwnd,
                RectInt windowRect,
                RectInt clientRect,
                Vector2Int clientOrigin,
                RectInt monitorRect,
                RectInt workArea,
                uint dpi,
                long style,
                long exStyle,
                bool isVisible)
            {
                Hwnd = hwnd;
                WindowRect = windowRect;
                ClientRect = clientRect;
                ClientOrigin = clientOrigin;
                MonitorRect = monitorRect;
                WorkArea = workArea;
                Dpi = dpi > 0u ? dpi : 96u;
                Style = style;
                ExStyle = exStyle;
                IsVisible = isVisible;
            }

            public IntPtr Hwnd { get; }
            public RectInt WindowRect { get; }
            public RectInt ClientRect { get; }
            public Vector2Int ClientOrigin { get; }
            public RectInt MonitorRect { get; }
            public RectInt WorkArea { get; }
            public uint Dpi { get; }
            public long Style { get; }
            public long ExStyle { get; }
            public bool IsVisible { get; }
        }

        internal static IntPtr MakeSizeLParam(int width, int height)
        {
            uint packed = ((uint)(height & 0xFFFF) << 16) | (uint)(width & 0xFFFF);
            return new IntPtr(unchecked((long)packed));
        }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        [StructLayout(LayoutKind.Sequential)]
        internal struct RECT
        {
            public int left;
            public int top;
            public int right;
            public int bottom;
            public int Width => right - left;
            public int Height => bottom - top;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct WINDOWPLACEMENT
        {
            public int length;
            public int flags;
            public int showCmd;
            public POINT ptMinPosition;
            public POINT ptMaxPosition;
            public RECT rcNormalPosition;
        }

        internal delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string lpszClass, string lpszWindow);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern IntPtr SendMessageTimeout(
            IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam,
            uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern IntPtr GetParent(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr", SetLastError = true)]
        private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "GetWindowLong", SetLastError = true)]
        private static extern IntPtr GetWindowLongPtr32(IntPtr hWnd, int nIndex);

        internal static IntPtr GetWindowLong(IntPtr hWnd, int nIndex) =>
            IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : GetWindowLongPtr32(hWnd, nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr", SetLastError = true)]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll", EntryPoint = "SetWindowLong", SetLastError = true)]
        private static extern IntPtr SetWindowLongPtr32(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        internal static IntPtr SetWindowLong(IntPtr hWnd, int nIndex, IntPtr value) =>
            IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, value) : SetWindowLongPtr32(hWnd, nIndex, value);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool MoveWindow(IntPtr hWnd, int X, int Y, int nWidth, int nHeight, bool bRepaint);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool AdjustWindowRectEx(ref RECT lpRect, uint dwStyle, bool bMenu, uint dwExStyle);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool AdjustWindowRectExForDpi(ref RECT lpRect, uint dwStyle, bool bMenu, uint dwExStyle, uint dpi);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", EntryPoint = "EnumWindows", SetLastError = true)]
        private static extern bool EnumWindowsNative(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        private sealed class EnumWindowsState
        {
            public readonly Func<IntPtr, IntPtr, bool> Callback;
            public readonly IntPtr UserParam;
            public Exception Exception;

            public EnumWindowsState(Func<IntPtr, IntPtr, bool> callback, IntPtr userParam)
            {
                Callback = callback;
                UserParam = userParam;
            }
        }

        private static readonly EnumWindowsProc StaticEnumWindowsCallback = EnumWindowsThunk;

        // IL2CPP cannot marshal instance/closure delegates to native code. Route all Win32 EnumWindows
        // calls through a single static [MonoPInvokeCallback] thunk carrying managed state via GCHandle.
        internal static bool EnumWindows(Func<IntPtr, IntPtr, bool> callback, IntPtr lParam)
        {
            if (callback == null)
                return false;

            var state = new EnumWindowsState(callback, lParam);
            var handle = GCHandle.Alloc(state);
            try
            {
                bool result = EnumWindowsNative(StaticEnumWindowsCallback, GCHandle.ToIntPtr(handle));
                if (state.Exception != null)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(state.Exception).Throw();
                return result;
            }
            finally
            {
                if (handle.IsAllocated)
                    handle.Free();
            }
        }

        [AOT.MonoPInvokeCallback(typeof(EnumWindowsProc))]
        private static bool EnumWindowsThunk(IntPtr hWnd, IntPtr lParam)
        {
            if (lParam == IntPtr.Zero)
                return false;

            GCHandle handle = default;
            try
            {
                handle = GCHandle.FromIntPtr(lParam);
                if (!handle.IsAllocated || handle.Target is not EnumWindowsState state)
                    return false;
                return state.Callback(hWnd, state.UserParam);
            }
            catch (Exception ex)
            {
                // Never allow a managed exception to unwind across native Win32 frames.
                try
                {
                    if (handle.IsAllocated && handle.Target is EnumWindowsState state)
                        state.Exception = ex;
                }
                catch { /* best effort */ }
                return false;
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr processId);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        internal static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        internal static extern IntPtr MonitorFromWindow(IntPtr hwnd, int dwFlags);

        [DllImport("user32.dll")]
        internal static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        [DllImport("user32.dll")]
        internal static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

        [DllImport("user32.dll")]
        internal static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);

        [DllImport("user32.dll")]
        internal static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        internal static extern IntPtr WindowFromPoint(POINT point);

        [DllImport("user32.dll")]
        internal static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

        [DllImport("user32.dll")]
        internal static extern IntPtr SetFocus(IntPtr hWnd);

        [DllImport("user32.dll")]
        internal static extern IntPtr SetActiveWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        internal static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        internal static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        internal static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("user32.dll")]
        internal static extern short GetAsyncKeyState(int vKey);

        internal static RectInt ToRectInt(RECT rect) => new(rect.left, rect.top, rect.Width, rect.Height);

        internal static RECT ToNativeRect(RectInt rect) => new()
        {
            left = rect.xMin,
            top = rect.yMin,
            right = rect.xMax,
            bottom = rect.yMax
        };

        internal static uint SafeGetDpiForWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return 96u;
            try
            {
                uint dpi = GetDpiForWindow(hwnd);
                return dpi > 0u ? dpi : 96u;
            }
            catch (EntryPointNotFoundException)
            {
                return 96u;
            }
        }

        internal static Vector2Int MeasureWindowChromeOverhead(uint style, uint exStyle, uint dpi)
        {
            var rect = new RECT { left = 0, top = 0, right = 1280, bottom = 720 };
            bool adjusted = false;
            if (dpi > 0u)
            {
                try
                {
                    adjusted = AdjustWindowRectExForDpi(ref rect, style, false, exStyle, dpi);
                }
                catch (EntryPointNotFoundException)
                {
                    adjusted = false;
                }
            }

            if (!adjusted)
                adjusted = AdjustWindowRectEx(ref rect, style, false, exStyle);

            if (!adjusted)
                return new Vector2Int(FallbackChromeWidthPixels, FallbackChromeHeightPixels);

            return new Vector2Int(Math.Max(0, rect.Width - 1280), Math.Max(0, rect.Height - 720));
        }

        internal static IntPtr FindCurrentProcessUnityWindow()
        {
            try
            {
                using var proc = System.Diagnostics.Process.GetCurrentProcess();
                IntPtr main = proc.MainWindowHandle;
                if (main != IntPtr.Zero && IsWindow(main) && IsWindowVisible(main))
                {
                    if (GetWindowRect(main, out RECT mainRect) && mainRect.Width >= 320 && mainRect.Height >= 200)
                        return main;
                }
            }
            catch
            {
                // Fall back to EnumWindows.
            }

            uint pid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
            IntPtr best = IntPtr.Zero;
            int bestArea = 0;
            var className = new StringBuilder(64);

            EnumWindows((hwnd, _) =>
            {
                GetWindowThreadProcessId(hwnd, out uint windowPid);
                if (windowPid != pid || !IsWindowVisible(hwnd))
                    return true;

                long exStyle = GetWindowLong(hwnd, GWL_EXSTYLE).ToInt64();
                if ((exStyle & WS_EX_TOOLWINDOW) != 0)
                    return true;

                className.Clear();
                GetClassName(hwnd, className, className.Capacity);
                if (string.Equals(className.ToString(), "UnityWndClass", StringComparison.Ordinal))
                {
                    best = hwnd;
                    return false;
                }

                if (!GetWindowRect(hwnd, out RECT rc))
                    return true;

                int area = rc.Width * rc.Height;
                if (area >= 320 * 200 && area > bestArea)
                {
                    bestArea = area;
                    best = hwnd;
                }
                return true;
            }, IntPtr.Zero);

            return best;
        }

        internal static bool TryInspectWindow(IntPtr hwnd, out NativeWindowSnapshot snapshot)
        {
            snapshot = default;
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
                return false;

            try
            {
                RectInt windowRect = GetWindowRect(hwnd, out RECT wr) ? ToRectInt(wr) : default;
                RectInt clientRect = GetClientRect(hwnd, out RECT cr) ? ToRectInt(cr) : default;
                var origin = new POINT { x = 0, y = 0 };
                Vector2Int clientOrigin = ClientToScreen(hwnd, ref origin)
                    ? new Vector2Int(origin.x, origin.y)
                    : default;

                RectInt monitorRect = default;
                RectInt workArea = default;
                IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                if (monitor != IntPtr.Zero)
                {
                    var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                    if (GetMonitorInfo(monitor, ref info))
                    {
                        monitorRect = ToRectInt(info.rcMonitor);
                        workArea = ToRectInt(info.rcWork);
                    }
                }

                uint dpi = SafeGetDpiForWindow(hwnd);
                long style = GetWindowLong(hwnd, GWL_STYLE).ToInt64();
                long exStyle = GetWindowLong(hwnd, GWL_EXSTYLE).ToInt64();
                bool visible = IsWindowVisible(hwnd);

                snapshot = new NativeWindowSnapshot(
                    hwnd, windowRect, clientRect, clientOrigin, monitorRect, workArea, dpi, style, exStyle, visible);
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static bool TryGetWindowedWorkAreaBounds(IntPtr hwnd, out WindowedWorkAreaBounds bounds)
        {
            bounds = default;
            if (!TryInspectWindow(hwnd, out NativeWindowSnapshot info) || info.WorkArea.width <= 0 || info.WorkArea.height <= 0)
                return false;

            uint style = ((ulong)info.Style & WS_CAPTION) != 0
                ? unchecked((uint)info.Style)
                : DefaultNonResizableWindowedStyle;
            uint exStyle = unchecked((uint)info.ExStyle);
            Vector2Int overhead = MeasureWindowChromeOverhead(style, exStyle, info.Dpi);
            int maxW = info.WorkArea.width - overhead.x;
            int maxH = info.WorkArea.height - overhead.y;
            if (maxW <= 0 || maxH <= 0)
                return false;

            bounds = new WindowedWorkAreaBounds(
                info.WorkArea,
                new Vector2Int(maxW, maxH),
                overhead,
                info.Dpi,
                info.Dpi / 96f,
                isTrusted: true);
            return true;
        }

        internal static bool MoveWindowToPosition(IntPtr hwnd, Vector2Int position)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
                return false;

            return SetWindowPos(
                hwnd,
                IntPtr.Zero,
                position.x,
                position.y,
                0,
                0,
                SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }

        internal static bool NudgeClientSize(IntPtr hwnd, int clientWidth, int clientHeight)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd) || clientWidth <= 0 || clientHeight <= 0)
                return false;

            SetWindowPos(
                hwnd,
                IntPtr.Zero,
                0,
                0,
                0,
                0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
            SendMessage(hwnd, WM_SIZE, (IntPtr)SIZE_RESTORED, MakeSizeLParam(clientWidth, clientHeight));
            return true;
        }
#else
        internal static IntPtr FindCurrentProcessUnityWindow() => IntPtr.Zero;
        internal static bool TryInspectWindow(IntPtr hwnd, out NativeWindowSnapshot snapshot) { snapshot = default; return false; }
        internal static bool TryGetWindowedWorkAreaBounds(IntPtr hwnd, out WindowedWorkAreaBounds bounds) { bounds = default; return false; }
        internal static bool MoveWindowToPosition(IntPtr hwnd, Vector2Int position) => false;
        internal static bool NudgeClientSize(IntPtr hwnd, int clientWidth, int clientHeight) => false;
#endif
    }
}
