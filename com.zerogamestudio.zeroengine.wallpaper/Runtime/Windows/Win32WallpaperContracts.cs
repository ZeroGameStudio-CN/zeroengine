#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
using System;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;
using ZeroEngine.Display;

namespace ZeroEngine.Wallpaper
{
    public readonly struct WindowPlacementDiagnostic
    {
        public WindowPlacementDiagnostic(
            int flags,
            int showCmd,
            RectInt normalRect,
            Vector2Int minPosition,
            Vector2Int maxPosition)
        {
            Flags = flags;
            ShowCmd = showCmd;
            NormalRect = normalRect;
            MinPosition = minPosition;
            MaxPosition = maxPosition;
        }

        public int Flags { get; }
        public int ShowCmd { get; }
        public RectInt NormalRect { get; }
        public Vector2Int MinPosition { get; }
        public Vector2Int MaxPosition { get; }
    }

    public interface IWin32WallpaperBackend
    {
        IntPtr FindWindow(string className, string windowName);
        IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string className, string windowName);
        IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
        IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        bool EnumWindows(Func<IntPtr, IntPtr, bool> callback, IntPtr lParam);
        string GetClassName(IntPtr hWnd);
        IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);
        IntPtr GetParent(IntPtr hWnd);
        IntPtr GetAncestor(IntPtr hWnd, uint flags);
        IntPtr GetWindow(IntPtr hWnd, uint command);
        IntPtr GetWindowLong(IntPtr hWnd, int nIndex);
        IntPtr SetWindowLong(IntPtr hWnd, int nIndex, IntPtr value);
        bool MoveWindow(IntPtr hWnd, int x, int y, int width, int height, bool repaint);
        bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
        bool ShowWindow(IntPtr hWnd, int showCommand);
        bool TryGetWindowRect(IntPtr hWnd, out RectInt rect);
        bool TryGetClientRect(IntPtr hWnd, out RectInt rect);
        bool TryGetWindowPlacement(IntPtr hWnd, out WindowPlacementDiagnostic placement);
        bool AdjustWindowRectEx(ref RectInt rect, int style, bool hasMenu, int exStyle);
        bool IsWindow(IntPtr hWnd);
        bool IsWindowVisible(IntPtr hWnd);
        IntPtr MonitorFromWindow(IntPtr hWnd, int flags);
        bool TryGetMonitorRect(IntPtr monitor, out RectInt rect);
        bool ClientToScreen(IntPtr hWnd, ref Vector2Int point);
        IntPtr GetForegroundWindow();
        uint GetWindowThreadProcessId(IntPtr hWnd);
        uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
        bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
        bool SetForegroundWindow(IntPtr hWnd);
        IntPtr SetActiveWindow(IntPtr hWnd);
        IntPtr SetFocus(IntPtr hWnd);
        int GetLastError();
    }

    public interface IWallpaperTrayBackend
    {
        bool Show(IntPtr unityWindow, string tooltip, Action onLeftClick, Action onDoubleClick);
        void Hide();
        bool IsShowing { get; }
    }

    public interface IWallpaperInputBackend
    {
        WallpaperInputMode Mode { get; set; }
        void Initialize(IntPtr unityWindow, IntPtr progman);
        void Cleanup();
        void Tick();
    }

    public sealed class Win32WallpaperBackend : IWin32WallpaperBackend
    {
        public IntPtr FindWindow(string className, string windowName) =>
            Win32WindowInterop.FindWindow(className, windowName);

        public IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string className, string windowName) =>
            Win32WindowInterop.FindWindowEx(parent, childAfter, className, windowName);

        public IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result) =>
            Win32WindowInterop.SendMessageTimeout(hWnd, msg, wParam, lParam, flags, timeout, out result);

        public IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam) =>
            Win32WindowInterop.SendMessage(hWnd, unchecked((int)msg), wParam, lParam);

        public bool EnumWindows(Func<IntPtr, IntPtr, bool> callback, IntPtr lParam) =>
            Win32WindowInterop.EnumWindows((hWnd, param) => callback(hWnd, param), lParam);

        public string GetClassName(IntPtr hWnd)
        {
            var sb = new StringBuilder(256);
            Win32WindowInterop.GetClassName(hWnd, sb, sb.Capacity);
            return sb.ToString();
        }

        public IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent) => Win32WindowInterop.SetParent(hWndChild, hWndNewParent);
        public IntPtr GetParent(IntPtr hWnd) => Win32WindowInterop.GetParent(hWnd);
        public IntPtr GetAncestor(IntPtr hWnd, uint flags) => Win32WindowInterop.GetAncestor(hWnd, flags);
        public IntPtr GetWindow(IntPtr hWnd, uint command) => Win32WindowInterop.GetWindow(hWnd, command);
        public IntPtr GetWindowLong(IntPtr hWnd, int nIndex) => Win32WindowInterop.GetWindowLong(hWnd, nIndex);
        public IntPtr SetWindowLong(IntPtr hWnd, int nIndex, IntPtr value) => Win32WindowInterop.SetWindowLong(hWnd, nIndex, value);
        public bool MoveWindow(IntPtr hWnd, int x, int y, int width, int height, bool repaint) => Win32WindowInterop.MoveWindow(hWnd, x, y, width, height, repaint);
        public bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags) => Win32WindowInterop.SetWindowPos(hWnd, insertAfter, x, y, width, height, flags);
        public bool ShowWindow(IntPtr hWnd, int showCommand) => Win32WindowInterop.ShowWindow(hWnd, showCommand);
        public bool IsWindow(IntPtr hWnd) => Win32WindowInterop.IsWindow(hWnd);
        public bool IsWindowVisible(IntPtr hWnd) => Win32WindowInterop.IsWindowVisible(hWnd);
        public IntPtr MonitorFromWindow(IntPtr hWnd, int flags) => Win32WindowInterop.MonitorFromWindow(hWnd, flags);
        public IntPtr GetForegroundWindow() => Win32WindowInterop.GetForegroundWindow();
        public uint GetWindowThreadProcessId(IntPtr hWnd) => Win32WindowInterop.GetWindowThreadProcessId(hWnd, IntPtr.Zero);
        public uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId) => Win32WindowInterop.GetWindowThreadProcessId(hWnd, out processId);
        public bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach) => Win32WindowInterop.AttachThreadInput(idAttach, idAttachTo, attach);
        public bool SetForegroundWindow(IntPtr hWnd) => Win32WindowInterop.SetForegroundWindow(hWnd);
        public IntPtr SetActiveWindow(IntPtr hWnd) => Win32WindowInterop.SetActiveWindow(hWnd);
        public IntPtr SetFocus(IntPtr hWnd) => Win32WindowInterop.SetFocus(hWnd);
        public int GetLastError() => Marshal.GetLastWin32Error();

        public bool TryGetWindowRect(IntPtr hWnd, out RectInt rect)
        {
            if (Win32WindowInterop.GetWindowRect(hWnd, out Win32WindowInterop.RECT native))
            {
                rect = Win32WindowInterop.ToRectInt(native);
                return true;
            }
            rect = default;
            return false;
        }

        public bool TryGetClientRect(IntPtr hWnd, out RectInt rect)
        {
            if (Win32WindowInterop.GetClientRect(hWnd, out Win32WindowInterop.RECT native))
            {
                rect = Win32WindowInterop.ToRectInt(native);
                return true;
            }
            rect = default;
            return false;
        }

        public bool TryGetWindowPlacement(IntPtr hWnd, out WindowPlacementDiagnostic placement)
        {
            var native = new Win32WindowInterop.WINDOWPLACEMENT
            {
                length = Marshal.SizeOf<Win32WindowInterop.WINDOWPLACEMENT>()
            };
            if (Win32WindowInterop.GetWindowPlacement(hWnd, ref native))
            {
                placement = new WindowPlacementDiagnostic(
                    native.flags,
                    native.showCmd,
                    Win32WindowInterop.ToRectInt(native.rcNormalPosition),
                    new Vector2Int(native.ptMinPosition.x, native.ptMinPosition.y),
                    new Vector2Int(native.ptMaxPosition.x, native.ptMaxPosition.y));
                return true;
            }
            placement = default;
            return false;
        }

        public bool AdjustWindowRectEx(ref RectInt rect, int style, bool hasMenu, int exStyle)
        {
            Win32WindowInterop.RECT native = Win32WindowInterop.ToNativeRect(rect);
            bool result = Win32WindowInterop.AdjustWindowRectEx(ref native, unchecked((uint)style), hasMenu, unchecked((uint)exStyle));
            rect = Win32WindowInterop.ToRectInt(native);
            return result;
        }

        public bool TryGetMonitorRect(IntPtr monitor, out RectInt rect)
        {
            var info = new Win32WindowInterop.MONITORINFO
            {
                cbSize = Marshal.SizeOf<Win32WindowInterop.MONITORINFO>()
            };
            if (Win32WindowInterop.GetMonitorInfo(monitor, ref info))
            {
                rect = Win32WindowInterop.ToRectInt(info.rcMonitor);
                return true;
            }
            rect = default;
            return false;
        }

        public bool ClientToScreen(IntPtr hWnd, ref Vector2Int point)
        {
            var native = new Win32WindowInterop.POINT { x = point.x, y = point.y };
            bool result = Win32WindowInterop.ClientToScreen(hWnd, ref native);
            point = new Vector2Int(native.x, native.y);
            return result;
        }
    }

    public sealed class WallpaperTrayBackend : IWallpaperTrayBackend
    {
        public bool Show(IntPtr unityWindow, string tooltip, Action onLeftClick, Action onDoubleClick)
        {
            WallpaperTray.OnLeftClick = onLeftClick;
            WallpaperTray.OnDoubleClick = onDoubleClick;
            return WallpaperTray.Show(unityWindow, tooltip);
        }

        public void Hide() => WallpaperTray.Hide();
        public bool IsShowing => WallpaperTray.IsShowing;
    }

    public sealed class WallpaperInputBackend : IWallpaperInputBackend
    {
        public WallpaperInputMode Mode
        {
            get => WallpaperInput.Mode;
            set => WallpaperInput.Mode = value;
        }

        public void Initialize(IntPtr unityWindow, IntPtr progman) => WallpaperInput.Initialize(unityWindow, progman);
        public void Cleanup() => WallpaperInput.Cleanup();
        public void Tick() => WallpaperInput.Tick();
    }
}
#endif
