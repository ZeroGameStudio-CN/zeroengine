#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;
using UnityEngine.EventSystems;
using ZeroEngine.Display;
using static ZeroEngine.Display.Win32WindowInterop;

namespace ZeroEngine.Wallpaper
{
    public static class WallpaperInput
    {
        private const float CheckInterval = 0.05f;
        private const int LVM_HITTEST = 0x1000 + 18;
        private const uint LVHT_ONITEM = 0x0002u | 0x0004u | 0x0008u;
        private const uint PROCESS_VM_OPERATION = 0x0008u;
        private const uint PROCESS_VM_READ = 0x0010u;
        private const uint PROCESS_VM_WRITE = 0x0020u;
        private const uint MEM_COMMIT = 0x1000u;
        private const uint MEM_RELEASE = 0x8000u;
        private const uint PAGE_READWRITE = 0x04u;

        [StructLayout(LayoutKind.Sequential)]
        private struct LVHITTESTINFO
        {
            public POINT pt;
            public uint flags;
            public int iItem;
            public int iSubItem;
            public int iGroup;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr lpAddress, uint dwSize, uint flAllocationType, uint flProtect);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr lpAddress, uint dwSize, uint dwFreeType);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool WriteProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, IntPtr lpBuffer, uint nSize, out IntPtr lpNumberOfBytesWritten);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, IntPtr lpBuffer, uint nSize, out IntPtr lpNumberOfBytesRead);

        private static WallpaperInputMode _mode = WallpaperInputMode.Interactive;
        private static IntPtr _unity;
        private static IntPtr _shellView;
        private static bool _isTransparent;
        private static float _lastCheckTime;
        private static bool _lastMouseDown;
        private static GameObject _pressedClickHandler;
        private static EventSystem _sharedEventSystem;
        private static PointerEventData _sharedPointerData;
        private static readonly List<RaycastResult> _sharedRaycastResults = new();
        private static readonly HashSet<string> _warnedKeys = new();

        public static WallpaperInputMode Mode
        {
            get => _mode;
            set
            {
                if (_mode == value) return;
                _mode = value;
                ApplyMode();
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void ResetStaticStateForDomainReloadDisabled()
        {
            _mode = WallpaperInputMode.Interactive;
            _unity = IntPtr.Zero;
            _shellView = IntPtr.Zero;
            _isTransparent = false;
            _lastCheckTime = 0f;
            _lastMouseDown = false;
            _pressedClickHandler = null;
            _sharedEventSystem = null;
            _sharedPointerData = null;
            _sharedRaycastResults.Clear();
            _warnedKeys.Clear();
        }

        public static void Initialize(IntPtr unityWindow, IntPtr progman)
        {
            _unity = unityWindow;
            _shellView = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (_shellView == IntPtr.Zero)
            {
                EnumWindows((hwnd, _) =>
                {
                    IntPtr defView = FindWindowEx(hwnd, IntPtr.Zero, "SHELLDLL_DefView", null);
                    if (defView != IntPtr.Zero)
                    {
                        _shellView = defView;
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);
            }

            ReadLeftMouseState(out _lastMouseDown, out _);
            _pressedClickHandler = null;
            ApplyMode();
        }

        public static void Tick()
        {
            if (_unity == IntPtr.Zero) return;

            HandleInput();

            if (_mode != WallpaperInputMode.Smart) return;

            float now = Time.unscaledTime;
            if (now - _lastCheckTime < CheckInterval) return;
            _lastCheckTime = now;

            bool overIcon = IsMouseOverDesktopIcon();
            if (overIcon && !_isTransparent)
                SetTransparent(true);
            else if (!overIcon && _isTransparent)
                SetTransparent(false);
        }

        public static void Cleanup()
        {
            if (_unity != IntPtr.Zero && _isTransparent)
                SetTransparent(false);

            _lastMouseDown = false;
            _pressedClickHandler = null;
            _unity = IntPtr.Zero;
            _shellView = IntPtr.Zero;
            _lastCheckTime = 0f;
            _sharedEventSystem = null;
            _sharedPointerData = null;
            _sharedRaycastResults.Clear();
        }

        public static bool IsDesktopForeground()
        {
            IntPtr foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero) return false;
            if (foreground == _unity || foreground == _shellView) return true;

            IntPtr root = GetAncestor(foreground, GA_ROOT);
            if (root == IntPtr.Zero) root = foreground;

            var className = new StringBuilder(64);
            GetClassName(root, className, className.Capacity);
            string cls = className.ToString();
            return cls == "Progman" || cls == "WorkerW";
        }

        private static void ApplyMode()
        {
            switch (_mode)
            {
                case WallpaperInputMode.PassThrough:
                    SetTransparent(true);
                    break;
                case WallpaperInputMode.Interactive:
                case WallpaperInputMode.Smart:
                    SetTransparent(false);
                    break;
            }
        }

        private static void SetTransparent(bool transparent)
        {
            if (_unity == IntPtr.Zero || _isTransparent == transparent) return;

            int exStyle = GetWindowLong(_unity, GWL_EXSTYLE).ToInt32();
            if (transparent)
            {
                exStyle |= WS_EX_TRANSPARENT | WS_EX_LAYERED;
                SetWindowLong(_unity, GWL_EXSTYLE, new IntPtr(exStyle));
                SetLayeredWindowAttributes(_unity, 0, 255, LWA_ALPHA);
            }
            else
            {
                exStyle &= ~(WS_EX_TRANSPARENT | WS_EX_LAYERED);
                SetWindowLong(_unity, GWL_EXSTYLE, new IntPtr(exStyle));
            }
            _isTransparent = transparent;
        }

        private static bool IsMouseOverDesktopIcon()
        {
            if (_shellView == IntPtr.Zero) return false;
            if (!GetCursorPos(out POINT pt)) return false;

            IntPtr hwndUnderCursor = WindowFromPoint(pt);
            if (hwndUnderCursor == IntPtr.Zero) return false;

            IntPtr listView = FindWindowEx(_shellView, IntPtr.Zero, "SysListView32", null);
            if (listView == IntPtr.Zero) return false;

            if (hwndUnderCursor == listView || GetParent(hwndUnderCursor) == listView)
            {
                ScreenToClient(listView, ref pt);
                return SendListViewHitTest(listView, pt.x, pt.y) >= 0;
            }

            return false;
        }

        private static int SendListViewHitTest(IntPtr listView, int x, int y)
        {
            if (listView == IntPtr.Zero) return -1;
            if (GetWindowThreadProcessId(listView, out uint processId) == 0 || processId == 0) return -1;

            IntPtr process = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ | PROCESS_VM_WRITE, false, processId);
            if (process == IntPtr.Zero) return -1;

            IntPtr remoteBuffer = IntPtr.Zero;
            IntPtr localBuffer = IntPtr.Zero;
            int structSize = Marshal.SizeOf<LVHITTESTINFO>();
            try
            {
                remoteBuffer = VirtualAllocEx(process, IntPtr.Zero, (uint)structSize, MEM_COMMIT, PAGE_READWRITE);
                if (remoteBuffer == IntPtr.Zero) return -1;

                localBuffer = Marshal.AllocHGlobal(structSize);
                var hitInfo = new LVHITTESTINFO { pt = new POINT { x = x, y = y }, iItem = -1 };
                Marshal.StructureToPtr(hitInfo, localBuffer, false);

                if (!WriteProcessMemory(process, remoteBuffer, localBuffer, (uint)structSize, out _))
                    return -1;

                SendMessageTimeout(listView, (uint)LVM_HITTEST, IntPtr.Zero, remoteBuffer, SMTO_ABORTIFHUNG, 200, out _);

                if (!ReadProcessMemory(process, remoteBuffer, localBuffer, (uint)structSize, out _))
                    return -1;

                hitInfo = Marshal.PtrToStructure<LVHITTESTINFO>(localBuffer);
                return hitInfo.iItem >= 0 && (hitInfo.flags & LVHT_ONITEM) != 0 ? hitInfo.iItem : -1;
            }
            finally
            {
                if (localBuffer != IntPtr.Zero) Marshal.FreeHGlobal(localBuffer);
                if (remoteBuffer != IntPtr.Zero) VirtualFreeEx(process, remoteBuffer, 0, MEM_RELEASE);
                CloseHandle(process);
            }
        }

        private static short ReadLeftMouseState(out bool isDown, out bool pressedSinceLastPoll)
        {
            short keyState = GetAsyncKeyState(VK_LBUTTON);
            isDown = (keyState & 0x8000) != 0;
            pressedSinceLastPoll = (keyState & 0x0001) != 0;
            return keyState;
        }

        private static void HandleInput()
        {
            if (!IsDesktopForeground()) return;

            ReadLeftMouseState(out bool isDown, out bool pressedSinceLastPoll);
            if (isDown != _lastMouseDown)
            {
                _lastMouseDown = isDown;
                if (_isTransparent)
                {
                    _pressedClickHandler = null;
                    return;
                }
                SimulateInput(isDown);
            }
            else if (pressedSinceLastPoll && !isDown)
            {
                if (_isTransparent)
                {
                    _pressedClickHandler = null;
                    return;
                }
                SimulateInput(true);
                SimulateInput(false);
            }
        }

        private static void SimulateInput(bool down)
        {
            EventSystem eventSystem = EventSystem.current;
            if (eventSystem == null)
            {
                if (_warnedKeys.Add("event_system_null"))
                    Debug.LogWarning("[ZeroEngine.Wallpaper][Input] EventSystem.current is null.");
                return;
            }

            if (!GetCursorPos(out POINT screenPt))
                return;

            POINT clientPt = screenPt;
            ScreenToClient(_unity, ref clientPt);
            Vector2 unityPosition = ConvertClientToUnityScreenPosition(clientPt);

            if (_sharedPointerData == null || _sharedEventSystem != eventSystem)
            {
                _sharedEventSystem = eventSystem;
                _sharedPointerData = new PointerEventData(eventSystem);
            }

            PointerEventData pointerData = _sharedPointerData;
            pointerData.Reset();
            pointerData.position = unityPosition;

            _sharedRaycastResults.Clear();
            eventSystem.RaycastAll(pointerData, _sharedRaycastResults);
            GameObject target = _sharedRaycastResults.Count > 0 ? _sharedRaycastResults[0].gameObject : null;

            if (down)
            {
                if (target == null)
                {
                    _pressedClickHandler = null;
                    return;
                }

                GameObject clickHandler = ExecuteEvents.GetEventHandler<IPointerClickHandler>(target);
                ExecuteEvents.ExecuteHierarchy(target, pointerData, ExecuteEvents.pointerDownHandler);
                _pressedClickHandler = clickHandler;
            }
            else
            {
                GameObject pressed = _pressedClickHandler;
                if (pressed != null)
                    ExecuteEvents.Execute(pressed, pointerData, ExecuteEvents.pointerUpHandler);

                GameObject released = target != null
                    ? ExecuteEvents.GetEventHandler<IPointerClickHandler>(target)
                    : null;
                if (pressed != null && released == pressed)
                    ExecuteEvents.Execute(pressed, pointerData, ExecuteEvents.pointerClickHandler);

                _pressedClickHandler = null;
            }
        }

        private static Vector2 ConvertClientToUnityScreenPosition(POINT clientPt)
        {
            float clientWidth = Screen.width;
            float clientHeight = Screen.height;
            if (_unity != IntPtr.Zero && GetClientRect(_unity, out RECT clientRect) && clientRect.Width > 0 && clientRect.Height > 0)
            {
                clientWidth = clientRect.Width;
                clientHeight = clientRect.Height;
            }

            float screenWidth = Mathf.Max(1f, Screen.width);
            float screenHeight = Mathf.Max(1f, Screen.height);
            clientWidth = Mathf.Max(1f, clientWidth);
            clientHeight = Mathf.Max(1f, clientHeight);

            return new Vector2(
                clientPt.x * screenWidth / clientWidth,
                (clientHeight - clientPt.y) * screenHeight / clientHeight);
        }
    }
}
#endif
