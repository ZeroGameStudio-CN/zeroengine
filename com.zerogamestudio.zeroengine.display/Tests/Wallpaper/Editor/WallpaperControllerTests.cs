using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Display;

namespace ZeroEngine.Wallpaper.Tests
{
    public sealed class WallpaperControllerTests
    {
        [Test]
        public void Win32Controller_SourceNeverCallsScreenSetResolution()
        {
            var pkg = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(WallpaperControllerTests).Assembly);
            string path = pkg != null
                ? Path.Combine(pkg.resolvedPath, "Runtime", "Wallpaper", "Windows", "Win32WallpaperController.cs")
                : Path.GetFullPath("Packages/com.zerogamestudio.zeroengine.display/Runtime/Wallpaper/Windows/Win32WallpaperController.cs");

            string source = File.ReadAllText(path);
            Assert.That(source, Does.Not.Contain("Screen.SetResolution("));
        }

        [Test]
        public void WallpaperMacBundle_ShipsUniversalBinaryWithMinimumMacOs12OrLower()
        {
            var pkg = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(WallpaperControllerTests).Assembly);
            string binaryPath = pkg != null
                ? Path.Combine(pkg.resolvedPath, "Plugins", "macOS", "WallpaperMacOS.bundle", "Contents", "MacOS", "WallpaperMacOS")
                : Path.GetFullPath("Packages/com.zerogamestudio.zeroengine.display/Plugins/macOS/WallpaperMacOS.bundle/Contents/MacOS/WallpaperMacOS");
            Assert.That(File.Exists(binaryPath), Is.True, "Missing compiled universal WallpaperMacOS bundle binary.");

            byte[] data = File.ReadAllBytes(binaryPath);
            Assert.That(data.Length, Is.GreaterThanOrEqualTo(48));
            uint fatMagic = ((uint)data[0] << 24) | ((uint)data[1] << 16) | ((uint)data[2] << 8) | data[3];
            Assert.That(fatMagic, Is.EqualTo(0xCAFEBABEu), "WallpaperMacOS must be a universal fat Mach-O binary.");
            uint archCount = ((uint)data[4] << 24) | ((uint)data[5] << 16) | ((uint)data[6] << 8) | data[7];
            Assert.That(archCount, Is.GreaterThanOrEqualTo(2u));

            var cpuTypes = new HashSet<uint>();
            for (uint i = 0; i < archCount; i++)
            {
                int entry = (int)(8 + i * 20);
                uint cpuType = ((uint)data[entry] << 24) | ((uint)data[entry + 1] << 16) | ((uint)data[entry + 2] << 8) | data[entry + 3];
                int sliceOffset = (int)(((uint)data[entry + 8] << 24) | ((uint)data[entry + 9] << 16) | ((uint)data[entry + 10] << 8) | data[entry + 11]);
                cpuTypes.Add(cpuType);

                uint sliceMagic = BitConverter.ToUInt32(data, sliceOffset);
                Assert.That(sliceMagic, Is.EqualTo(0xFEEDFACFu), $"Slice 0x{cpuType:X} must be 64-bit little-endian Mach-O.");
                uint ncmds = BitConverter.ToUInt32(data, sliceOffset + 16);
                int pos = sliceOffset + 32;
                bool foundMinOs = false;
                for (uint c = 0; c < ncmds; c++)
                {
                    uint cmd = BitConverter.ToUInt32(data, pos);
                    uint cmdSize = BitConverter.ToUInt32(data, pos + 4);
                    if (cmd == 0x32u && BitConverter.ToUInt32(data, pos + 8) == 1u)
                    {
                        uint minos = BitConverter.ToUInt32(data, pos + 12);
                        int major = (int)(minos >> 16);
                        int minor = (int)((minos >> 8) & 0xFF);
                        Assert.That(major < 12 || (major == 12 && minor == 0), Is.True,
                            $"WallpaperMacOS slice 0x{cpuType:X} requires macOS {major}.{minor}, exceeding Unity 6 baseline 12.0.");
                        foundMinOs = true;
                    }
                    else if (cmd == 0x24u)
                    {
                        uint ver = BitConverter.ToUInt32(data, pos + 8);
                        int major = (int)(ver >> 16);
                        int minor = (int)((ver >> 8) & 0xFF);
                        Assert.That(major < 12 || (major == 12 && minor == 0), Is.True,
                            $"WallpaperMacOS slice 0x{cpuType:X} requires macOS {major}.{minor}, exceeding Unity 6 baseline 12.0.");
                        foundMinOs = true;
                    }
                    pos += (int)cmdSize;
                }
                Assert.That(foundMinOs, Is.True, $"WallpaperMacOS slice 0x{cpuType:X} missing macOS min version load command.");
            }

            CollectionAssert.Contains(cpuTypes, 0x01000007u, "Missing x86_64 slice.");
            CollectionAssert.Contains(cpuTypes, 0x0100000Cu, "Missing arm64 slice.");
        }

        [Test]
        public void UnsupportedController_IsAlwaysDisabledAndSafeNoOp()
        {
            var stub = new UnsupportedWallpaperController();
            Assert.That(stub.IsSupported, Is.False);
            Assert.That(stub.IsAttached, Is.False);
            Assert.That(stub.Attach(), Is.False);
            Assert.That(stub.AttachAsync().GetAwaiter().GetResult(), Is.False);
            Assert.DoesNotThrow(() => stub.Tick());
            Assert.DoesNotThrow(() => stub.Detach());
        }

        [Test]
        public async Task MacWallpaperController_ExitsFullscreenSpaceBeforeAttach_AndReappliesDisplayOnDetach()
        {
            var displayBackend = new FakeDisplayBackend(DisplayPlatformFamily.MacOS);
            var display = new DisplayService(DisplayPolicy.CreateDefault(), displayBackend);
            display.Apply(new DisplayRequest(FullScreenMode.FullScreenWindow, 1920, 1080));

            int fullscreenPollsRemaining = 2;
            var macBackend = new FakeMacBackend
            {
                IsSupported = true,
                FullScreenProvider = () => fullscreenPollsRemaining > 0
            };

            double fakeTime = 10d;
            int exitFullscreenCalls = 0;
            var controller = new MacWallpaperController(
                display,
                macBackend,
                requestExitFullScreen: () => exitFullscreenCalls++,
                clockSeconds: () => fakeTime,
                yieldStepAsync: _ =>
                {
                    fullscreenPollsRemaining--;
                    fakeTime += 0.05d;
                    return Task.CompletedTask;
                });

            bool attached = await controller.AttachAsync(new WallpaperOptions { MacFullscreenExitTimeoutSeconds = 2f });
            Assert.That(attached, Is.True);
            Assert.That(exitFullscreenCalls, Is.EqualTo(1));
            Assert.That(controller.IsAttached, Is.True);
            Assert.That(display.IsExclusiveTransitionActive, Is.True);

            int setResBeforeDetach = displayBackend.SetResolutionCalls;
            controller.Detach();
            Assert.That(controller.IsAttached, Is.False);
            Assert.That(display.IsExclusiveTransitionActive, Is.False);
            Assert.That(displayBackend.SetResolutionCalls, Is.EqualTo(setResBeforeDetach + 1));
        }

        [Test]
        public async Task MacWallpaperController_TimesOutWaitingForFullscreenExit_AndRollsBackCleanly()
        {
            var displayBackend = new FakeDisplayBackend(DisplayPlatformFamily.MacOS);
            var display = new DisplayService(DisplayPolicy.CreateDefault(), displayBackend);
            display.Apply(new DisplayRequest(FullScreenMode.FullScreenWindow, 1920, 1080));
            int setsBefore = displayBackend.SetResolutionCalls;

            var macBackend = new FakeMacBackend
            {
                IsSupported = true,
                FullScreenProvider = () => true
            };

            double fakeTime = 0d;
            var controller = new MacWallpaperController(
                display,
                macBackend,
                requestExitFullScreen: () => { },
                clockSeconds: () => fakeTime,
                yieldStepAsync: _ =>
                {
                    fakeTime += 0.5d;
                    return Task.CompletedTask;
                });

            bool attached = await controller.AttachAsync(new WallpaperOptions { MacFullscreenExitTimeoutSeconds = 1.0f });
            Assert.That(attached, Is.False);
            Assert.That(controller.IsAttached, Is.False);
            Assert.That(display.IsExclusiveTransitionActive, Is.False);
            Assert.That(displayBackend.SetResolutionCalls, Is.EqualTo(setsBefore + 1));
        }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        [Test]
        public void Win32Controller_AttachDetach_ZeroSetResolution_SuspendsCursorConfinement_AndNudgesClientMismatch()
        {
            var displayBackend = new FakeDisplayBackend(DisplayPlatformFamily.Windows) { IsFocused = true };
            var display = new DisplayService(DisplayPolicy.CreateDefault(), displayBackend);
            display.Apply(new DisplayRequest(FullScreenMode.Windowed, 1280, 720, confineCursor: true));
            Assert.That(displayBackend.CursorLockState, Is.EqualTo(CursorLockMode.Confined));
            int setResBefore = displayBackend.SetResolutionCalls;

            double fakeTime = 10d;
            var win = new FakeWin32Backend(
                monitorRect: new RectInt(-1920, 0, 1920, 1080),
                initialWindowRect: new RectInt(-1600, 120, 1296, 768),
                initialClientRect: new RectInt(0, 0, 1280, 720));
            var tray = new FakeTrayBackend { ShowResult = true };
            var input = new FakeInputBackend();

            var controller = new Win32WallpaperController(
                display,
                win,
                tray,
                input,
                isEditorOverride: false,
                clockSeconds: () => fakeTime,
                screenSizeProvider: () => new Vector2Int(1280, 680));

            Assert.That(controller.Attach(new WallpaperOptions { TrayTooltip = "Game - Wallpaper" }), Is.True);
            Assert.That(controller.IsAttached, Is.True);
            Assert.That(tray.LastTooltip, Is.EqualTo("Game - Wallpaper"));
            Assert.That(display.IsExclusiveTransitionActive, Is.True);
            Assert.That(displayBackend.CursorLockState, Is.EqualTo(CursorLockMode.None));
            Assert.That(win.UnityWindowRect, Is.EqualTo(new RectInt(-1920, 0, 1920, 1080)));

            controller.Detach();
            Assert.That(controller.IsAttached, Is.False);
            Assert.That(display.IsExclusiveTransitionActive, Is.False);
            Assert.That(displayBackend.CursorLockState, Is.EqualTo(CursorLockMode.Confined));
            // Strictly 0 Screen.SetResolution on Windows wallpaper restore!
            Assert.That(displayBackend.SetResolutionCalls, Is.EqualTo(setResBefore));
            Assert.That(controller.HasPendingPostRestoreRepair, Is.True);

            // Advance past 0.25s settle -> client (1280x720) != Screen (1280x680) triggers bounded WM_SIZE nudge, still 0 SetResolution
            fakeTime += 0.30d;
            controller.Tick();
            Assert.That(controller.PostRestoreClientSyncNudges, Is.EqualTo(1));
            Assert.That(win.WmSizeSendCount, Is.EqualTo(1));
            Assert.That(displayBackend.SetResolutionCalls, Is.EqualTo(setResBefore));
        }

        [Test]
        public void Win32Controller_TrayFailure_RollsBackWindowInputAndExclusiveLease()
        {
            var displayBackend = new FakeDisplayBackend(DisplayPlatformFamily.Windows);
            var display = new DisplayService(DisplayPolicy.CreateDefault(), displayBackend);
            var win = new FakeWin32Backend(
                monitorRect: new RectInt(0, 0, 1920, 1080),
                initialWindowRect: new RectInt(100, 100, 1296, 768),
                initialClientRect: new RectInt(0, 0, 1280, 720));
            var tray = new FakeTrayBackend { ShowResult = false };
            var input = new FakeInputBackend();
            var errors = new List<string>();

            var controller = new Win32WallpaperController(display, win, tray, input, isEditorOverride: false);
            Assert.That(controller.Attach(new WallpaperOptions { LogError = msg => errors.Add(msg) }), Is.False);
            Assert.That(errors.Count, Is.GreaterThanOrEqualTo(1));
            Assert.That(controller.IsAttached, Is.False);
            Assert.That(display.IsExclusiveTransitionActive, Is.False);
            Assert.That(input.CleanupCalls, Is.EqualTo(1));
            Assert.That(tray.HideCalls, Is.EqualTo(1));
            Assert.That(win.UnityParent, Is.EqualTo(IntPtr.Zero));
        }

        [Test]
        public void Win32Controller_FallbackMode_AttachesWithoutWorkerW_AndRestoresOriginalWindowOnDetach()
        {
            var displayBackend = new FakeDisplayBackend(DisplayPlatformFamily.Windows);
            var display = new DisplayService(DisplayPolicy.CreateDefault(), displayBackend);
            var initialOuter = new RectInt(120, 80, 1296, 768);
            var win = new FakeWin32Backend(
                monitorRect: new RectInt(0, 0, 1920, 1080),
                initialWindowRect: initialOuter,
                initialClientRect: new RectInt(0, 0, 1280, 720))
            {
                ProvideWorkerW = false
            };
            var tray = new FakeTrayBackend { ShowResult = true };
            var input = new FakeInputBackend();

            var controller = new Win32WallpaperController(display, win, tray, input, isEditorOverride: false);
            Assert.That(controller.Attach(new WallpaperOptions { FallbackTrayTooltip = "Fallback Tip" }), Is.True);
            Assert.That(controller.IsAttached, Is.True);
            Assert.That(controller.IsFallbackMode, Is.True);
            Assert.That(tray.LastTooltip, Is.EqualTo("Fallback Tip"));
            Assert.That(win.UnityParent, Is.EqualTo(IntPtr.Zero));

            controller.Detach();
            Assert.That(controller.IsAttached, Is.False);
            Assert.That(controller.IsFallbackMode, Is.False);
            Assert.That(win.UnityWindowRect, Is.EqualTo(initialOuter));
            Assert.That(displayBackend.SetResolutionCalls, Is.EqualTo(0));
        }

        [Test]
        public void Win32Controller_RejectsAttachWhenDisplayExclusiveLeaseAlreadyHeld()
        {
            var displayBackend = new FakeDisplayBackend(DisplayPlatformFamily.Windows);
            var display = new DisplayService(DisplayPolicy.CreateDefault(), displayBackend);
            var win = new FakeWin32Backend(
                new RectInt(0, 0, 1920, 1080),
                new RectInt(100, 100, 1296, 768),
                new RectInt(0, 0, 1280, 720));
            var controller = new Win32WallpaperController(display, win, new FakeTrayBackend(), new FakeInputBackend(), isEditorOverride: false);

            using (display.BeginExclusiveTransition("DisplayPreview"))
            {
                Assert.That(controller.Attach(), Is.False);
                Assert.That(controller.IsAttached, Is.False);
            }
        }

        [Test]
        public void Win32Controller_PostRestoreGeometryHelpers_DetectBothOuterAndClientDrift()
        {
            var targetOuter = new RectInt(100, 100, 1296, 768);
            var targetClient = new RectInt(0, 0, 1280, 720);

            Assert.That(Win32WallpaperController.ShouldRepairRestoredWindowGeometry(
                targetOuter, targetOuter, true, targetClient, targetClient), Is.False);
            Assert.That(Win32WallpaperController.ShouldRepairRestoredWindowGeometry(
                targetOuter, targetOuter, true, new RectInt(0, 0, 1280, 680), targetClient), Is.True);
            Assert.That(Win32WallpaperController.HasRestoredClientScreenMismatch(
                true, targetClient, new Vector2Int(1280, 680)), Is.True);
            Assert.That(Win32WallpaperController.HasRestoredClientScreenMismatch(
                true, targetClient, new Vector2Int(1280, 720)), Is.False);
        }

        private sealed class FakeTrayBackend : IWallpaperTrayBackend
        {
            public bool ShowResult = true;
            public string LastTooltip;
            public int HideCalls;
            public bool IsShowing { get; private set; }

            public bool Show(IntPtr unityWindow, string tooltip, Action onLeftClick, Action onDoubleClick)
            {
                LastTooltip = tooltip;
                IsShowing = ShowResult;
                return ShowResult;
            }

            public void Hide()
            {
                HideCalls++;
                IsShowing = false;
            }
        }

        private sealed class FakeInputBackend : IWallpaperInputBackend
        {
            public WallpaperInputMode Mode { get; set; }
            public int CleanupCalls;
            public void Initialize(IntPtr unityWindow, IntPtr progman) { }
            public void Cleanup() => CleanupCalls++;
            public void Tick() { }
        }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        [Test]
        public void WallpaperTray_WndProc_HasMonoPInvokeCallbackForIl2Cpp()
        {
            var wndProc = typeof(WallpaperTray).GetMethod(
                "WndProc",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            Assert.IsNotNull(wndProc, "WallpaperTray.WndProc must exist as a static method.");
            Assert.IsTrue(wndProc.IsStatic);
            Assert.IsTrue(
                System.Attribute.IsDefined(wndProc, typeof(AOT.MonoPInvokeCallbackAttribute)),
                "WallpaperTray.WndProc must carry [AOT.MonoPInvokeCallback] for IL2CPP GetFunctionPointerForDelegate.");
        }
#endif

        private sealed class FakeWin32Backend : IWin32WallpaperBackend
        {
            private static readonly IntPtr ProgmanHandle = new(0x1001);
            private static readonly IntPtr ShellViewHandle = new(0x1002);
            private static readonly IntPtr WorkerWHandle = new(0x1003);
            private static readonly IntPtr UnityHandle = new(0x2001);
            private static readonly IntPtr MonitorHandle = new(0x3001);

            private readonly RectInt _monitorRect;
            public RectInt UnityWindowRect;
            public RectInt UnityClientRect;
            public IntPtr UnityParent = IntPtr.Zero;
            public IntPtr UnityStyle = new(0x14CA0000);
            public IntPtr UnityExStyle = new(0x00000100);
            public bool ProvideWorkerW = true;
            public int WmSizeSendCount;

            public FakeWin32Backend(RectInt monitorRect, RectInt initialWindowRect, RectInt initialClientRect)
            {
                _monitorRect = monitorRect;
                UnityWindowRect = initialWindowRect;
                UnityClientRect = initialClientRect;
            }

            public IntPtr FindWindow(string className, string windowName) => className == "Progman" ? ProgmanHandle : IntPtr.Zero;

            public IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string className, string windowName)
            {
                if (className == "SHELLDLL_DefView" && parent == ProgmanHandle && childAfter == IntPtr.Zero)
                    return ShellViewHandle;
                if (ProvideWorkerW && className == "WorkerW" && parent == ProgmanHandle && childAfter == ShellViewHandle)
                    return WorkerWHandle;
                return IntPtr.Zero;
            }

            public IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result)
            {
                result = IntPtr.Zero;
                return new IntPtr(1);
            }

            public IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
            {
                if (msg == 0x0005) WmSizeSendCount++;
                return IntPtr.Zero;
            }

            public bool EnumWindows(Func<IntPtr, IntPtr, bool> callback, IntPtr lParam)
            {
                callback(UnityHandle, lParam);
                return true;
            }

            public string GetClassName(IntPtr hWnd) => hWnd == WorkerWHandle ? "WorkerW" : "UnityWndClass";
            public IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent) { IntPtr p = UnityParent; UnityParent = hWndNewParent; return p; }
            public IntPtr GetParent(IntPtr hWnd) => hWnd == UnityHandle ? UnityParent : IntPtr.Zero;
            public IntPtr GetAncestor(IntPtr hWnd, uint flags) => UnityParent;
            public IntPtr GetWindow(IntPtr hWnd, uint command) => IntPtr.Zero;
            public IntPtr GetWindowLong(IntPtr hWnd, int nIndex) => nIndex == -16 ? UnityStyle : UnityExStyle;
            public IntPtr SetWindowLong(IntPtr hWnd, int nIndex, IntPtr value)
            {
                if (nIndex == -16) { IntPtr prev = UnityStyle; UnityStyle = value; return prev; }
                IntPtr prevEx = UnityExStyle; UnityExStyle = value; return prevEx;
            }

            public bool MoveWindow(IntPtr hWnd, int x, int y, int width, int height, bool repaint)
            {
                if (hWnd == UnityHandle)
                {
                    int ox = UnityParent == WorkerWHandle ? _monitorRect.xMin : 0;
                    int oy = UnityParent == WorkerWHandle ? _monitorRect.yMin : 0;
                    UnityWindowRect = new RectInt(ox + x, oy + y, width, height);
                }
                return true;
            }

            public bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags)
            {
                if (hWnd == UnityHandle && (flags & 0x0001u) == 0 && (flags & 0x0002u) == 0)
                    UnityWindowRect = new RectInt(x, y, width, height);
                return true;
            }

            public bool ShowWindow(IntPtr hWnd, int showCommand) => true;

            public bool TryGetWindowRect(IntPtr hWnd, out RectInt rect)
            {
                rect = hWnd == UnityHandle ? UnityWindowRect : _monitorRect;
                return true;
            }

            public bool TryGetClientRect(IntPtr hWnd, out RectInt rect)
            {
                rect = hWnd == UnityHandle
                    ? UnityClientRect
                    : new RectInt(0, 0, _monitorRect.width, _monitorRect.height);
                return true;
            }

            public bool TryGetWindowPlacement(IntPtr hWnd, out WindowPlacementDiagnostic placement) { placement = default; return true; }
            public bool AdjustWindowRectEx(ref RectInt rect, int style, bool hasMenu, int exStyle) => true;
            public bool IsWindow(IntPtr hWnd) => hWnd == UnityHandle || hWnd == WorkerWHandle || hWnd == ProgmanHandle;
            public bool IsWindowVisible(IntPtr hWnd) => IsWindow(hWnd);
            public IntPtr MonitorFromWindow(IntPtr hWnd, int flags) => MonitorHandle;
            public bool TryGetMonitorRect(IntPtr monitor, out RectInt rect) { rect = _monitorRect; return monitor == MonitorHandle; }

            public bool ClientToScreen(IntPtr hWnd, ref Vector2Int point)
            {
                if (hWnd == WorkerWHandle)
                    point = new Vector2Int(_monitorRect.xMin + point.x, _monitorRect.yMin + point.y);
                return true;
            }

            public IntPtr GetForegroundWindow() => IntPtr.Zero;
            public uint GetWindowThreadProcessId(IntPtr hWnd) => 1u;
            public uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId)
            {
                processId = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
                return 1u;
            }

            public bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach) => true;
            public bool SetForegroundWindow(IntPtr hWnd) => true;
            public IntPtr SetActiveWindow(IntPtr hWnd) => hWnd;
            public IntPtr SetFocus(IntPtr hWnd) => hWnd;
            public int GetLastError() => 0;
        }
#endif

        private sealed class FakeMacBackend : IMacWallpaperBackend
        {
            public bool IsSupported { get; set; }
            public bool IsAttached { get; private set; }
            public Func<bool> FullScreenProvider = () => false;
            public bool IsWindowFullScreen() => FullScreenProvider();
            public bool Attach() { IsAttached = true; return true; }
            public void Detach() => IsAttached = false;
        }

        private sealed class FakeDisplayBackend : IPlatformDisplayBackend
        {
            public FakeDisplayBackend(DisplayPlatformFamily platform)
            {
                PlatformFamily = platform;
                SupportedResolutions = new[]
                {
                    new Resolution { width = 1920, height = 1080, refreshRateRatio = new RefreshRate { numerator = 60, denominator = 1 } },
                    new Resolution { width = 1280, height = 720, refreshRateRatio = new RefreshRate { numerator = 60, denominator = 1 } }
                };
                CurrentResolution = SupportedResolutions[0];
            }

            public DisplayPlatformFamily PlatformFamily { get; }
            public bool IsEditor => false;
            public bool IsBatchMode => false;
            public bool IsPlaying => true;
            public bool IsFocused { get; set; } = true;
            public bool CanApplyScreenResolution => true;
            public FullScreenMode ScreenFullScreenMode { get; set; } = FullScreenMode.FullScreenWindow;
            public int ScreenWidth { get; set; } = 1920;
            public int ScreenHeight { get; set; } = 1080;
            public Resolution CurrentResolution { get; set; }
            public Resolution[] SupportedResolutions { get; }
            public int VSyncCount { get; set; } = 1;
            public int TargetFrameRate { get; set; } = -1;
            public string[] QualityNames => new[] { "Low", "High" };
            public int QualityLevel { get; set; } = 1;
            public CursorLockMode CursorLockState { get; set; } = CursorLockMode.None;
            public double MonotonicSeconds => 10d;
            public int SetResolutionCalls { get; private set; }

            public void SetQualityLevel(int index, bool applyExpensiveChanges) => QualityLevel = index;
            public void SetResolution(int width, int height, FullScreenMode mode, RefreshRate refreshRate)
            {
                SetResolutionCalls++;
                ScreenWidth = width;
                ScreenHeight = height;
                ScreenFullScreenMode = mode;
            }

            public bool TryGetWindowedWorkArea(out WindowedWorkAreaBounds bounds) { bounds = default; return false; }
            public bool TryInspectNativeWindow(out DisplayObservedMetrics metrics) { metrics = default; return false; }
            public bool TryMoveWindowToPosition(Vector2Int position) => true;
            public bool TryNudgeClientSize(int clientWidth, int clientHeight) => true;
        }
    }
}
